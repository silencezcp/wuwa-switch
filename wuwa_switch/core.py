"""受管双服目录的核心逻辑（对应 Core.cs 的 Manager）。"""

from __future__ import annotations

import os
import re
import shutil
import time
import uuid
from dataclasses import dataclass, field
from datetime import datetime
from typing import Callable, Iterable

from . import native
from . import process as proc_util
from .native import ManagerLock
from .region import ALL_REGIONS, Region, display_name, parse_region, region_key
from .settings import (
    AppSettingsStore,
    ResourceTierScanner,
    data_file,
    normalize_tier,
)

GAME_NAMES = proc_util.GAME_NAMES
GAME_SESSION_HELPER_NAMES = proc_util.GAME_SESSION_HELPER_NAMES
LAUNCHER_NAMES = proc_util.LAUNCHER_NAMES
UPDATER_NAMES = proc_util.UPDATER_NAMES


class SwitchException(Exception):
    """切换/整理/修复/启动等操作失败时抛出（对应 C# SwitchException）。"""


@dataclass
class ManagerOptions:
    app_root: str = r"E:\WuWa Switch"
    launcher_china_dir: str = r"E:\KuroGames Launcher"
    launcher_global_dir: str = r"E:\KuroGames Launcher oversea\KuroGames Launcher"
    china_legacy_source_override: str = ""
    global_legacy_source_override: str = ""
    china_snapshot_dir_override: str = ""
    global_snapshot_dir_override: str = ""

    @classmethod
    def create_unconfigured_defaults(cls) -> "ManagerOptions":
        env_root = os.environ.get("WUWA_SWITCH_HOME")
        return cls(
            app_root=env_root or r"E:\WuWa Switch",
            launcher_china_dir=r"E:\KuroGames Launcher",
            launcher_global_dir=r"E:\KuroGames Launcher oversea\KuroGames Launcher",
            china_legacy_source_override=r"E:\Wuthering Waves\Wuthering Waves Game",
        )

    @classmethod
    def defaults(cls) -> "ManagerOptions":
        return cls.create_unconfigured_defaults().with_saved_settings()

    def with_saved_settings(self) -> "ManagerOptions":
        options = ManagerOptions(
            app_root=self.app_root,
            launcher_china_dir=self.launcher_china_dir,
            launcher_global_dir=self.launcher_global_dir,
            china_legacy_source_override=self.china_legacy_source_override,
            global_legacy_source_override=self.global_legacy_source_override,
            china_snapshot_dir_override=self.china_snapshot_dir_override,
            global_snapshot_dir_override=self.global_snapshot_dir_override,
        )
        try:
            settings = AppSettingsStore.try_load(options)
            if settings is not None:
                options.china_snapshot_dir_override = settings.china_client_dir
                options.global_snapshot_dir_override = settings.global_client_dir
                options.launcher_china_dir = settings.china_launcher_dir
                options.launcher_global_dir = settings.global_launcher_dir
        except Exception:
            pass
        return options

    def launcher_dir(self, region: Region) -> str:
        return self.launcher_china_dir if region is Region.CHINA else self.launcher_global_dir

    def launcher_exe(self, region: Region) -> str:
        return os.path.join(self.launcher_dir(region), "launcher.exe")

    def legacy_game_dir(self, region: Region) -> str:
        return os.path.join(self.launcher_dir(region), "Wuthering Waves Game")

    def legacy_source_dir(self, region: Region) -> str:
        if region is Region.CHINA:
            custom = self.china_legacy_source_override
        else:
            custom = self.global_legacy_source_override
        return custom or self.legacy_game_dir(region)

    def snapshot_dir(self, region: Region) -> str:
        if region is Region.CHINA:
            custom = self.china_snapshot_dir_override
        else:
            custom = self.global_snapshot_dir_override
        if custom:
            return custom
        return os.path.join(self.app_root, "library", region_key(region), "game")

    @property
    def active_link(self) -> str:
        return os.path.join(self.app_root, "active", "game")

    @property
    def state_file(self) -> str:
        return data_file(self.app_root, "state.json")

    @property
    def log_file(self) -> str:
        return os.path.join(self.app_root, "logs", "manager.log")


@dataclass
class RegionSnapshotInfo:
    region: Region
    key: str = ""
    name: str = ""
    snapshot_path: str = ""
    legacy_path: str = ""
    launcher_dir: str = ""
    launcher_exe: str = ""
    launcher_game_link: str = ""
    snapshot_exists: bool = False
    legacy_game_exists: bool = False
    legacy_is_real_directory: bool = False
    launcher_installed: bool = False
    launcher_link_exists: bool = False
    launcher_link_is_junction: bool = False
    launcher_link_resolves_to_snapshot: bool = False
    launcher_link_is_own_snapshot: bool = False
    metadata_path: str | None = None
    game_version: str = ""
    resource_tier: str = ""
    installed_tiers: list[str] = field(default_factory=list)
    app_id: str = ""
    launcher_version: str = ""
    game_bytes: int = 0
    game_files: int = 0
    error: str = ""

    @property
    def launcher_link_usable(self) -> bool:
        return self.launcher_link_resolves_to_snapshot or self.launcher_link_is_own_snapshot


@dataclass
class ManagerStatus:
    is_ready: bool = False
    can_migrate: bool = False
    active_key: str | None = None
    heading: str = ""
    detail: str = ""
    options: ManagerOptions | None = None
    regions: list[RegionSnapshotInfo] = field(default_factory=list)
    game_processes: list[str] = field(default_factory=list)
    launcher_processes: list[str] = field(default_factory=list)
    updater_processes: list[str] = field(default_factory=list)

    @property
    def game_running(self) -> bool:
        return bool(self.game_processes)

    @property
    def launcher_running(self) -> bool:
        return bool(self.launcher_processes)

    @property
    def updater_running(self) -> bool:
        return bool(self.updater_processes)

    @property
    def any_process_running(self) -> bool:
        return self.game_running or self.launcher_running or self.updater_running

    def for_region(self, region: Region) -> RegionSnapshotInfo:
        for info in self.regions:
            if info.region is region:
                return info
        raise KeyError(region)


@dataclass
class ActiveLinkBackup:
    path: str
    was_empty: bool


def _in_set(names: Iterable[str], target: frozenset[str]) -> list[str]:
    return sorted(n for n in names if n.lower() in {t.lower() for t in target})


def _stamp() -> str:
    now = datetime.now()
    return now.strftime("%Y%m%d-%H%M%S-") + "%03d" % (now.microsecond // 1000)


class Manager:
    def __init__(self, options: ManagerOptions, process_names: Callable[[], Iterable[str]] | None = None):
        if options is None:
            raise ValueError("options 不能为空")
        self._options = options
        self._process_names = process_names
        self._lock = ManagerLock

    @property
    def options(self) -> ManagerOptions:
        return self._options

    # ------------------------------------------------------------------ 进程/状态
    def _get_process_names(self) -> list[str]:
        try:
            raw = self._process_names() if self._process_names is not None else proc_util.list_process_names()
            seen: set[str] = set()
            names: list[str] = []
            for name in raw:
                if not name:
                    continue
                key = name.lower()
                if key in seen:
                    continue
                seen.add(key)
                names.append(name)
            return names
        except Exception:
            return []

    def inspect(self, include_sizes: bool = False) -> ManagerStatus:
        options = self._options
        status = ManagerStatus(options=options)
        names = self._get_process_names()
        status.game_processes = _in_set(names, GAME_NAMES)
        status.launcher_processes = _in_set(names, LAUNCHER_NAMES)
        status.updater_processes = _in_set(names, UPDATER_NAMES)

        active_final: str | None = None
        active_is_link = False
        try:
            if os.path.isdir(options.active_link):
                active_is_link = native.is_reparse_point(options.active_link)
                active_final = native.resolve_final_path(options.active_link)
        except Exception:
            active_final = None
            active_is_link = False

        all_snapshots = True
        all_launcher_links = True
        legacy_all_available = True
        for region in ALL_REGIONS:
            info = RegionSnapshotInfo(region=region)
            info.key = region_key(region)
            info.name = display_name(region)
            info.snapshot_path = options.snapshot_dir(region)
            info.legacy_path = options.legacy_source_dir(region)
            info.launcher_dir = options.launcher_dir(region)
            info.launcher_exe = options.launcher_exe(region)
            info.launcher_game_link = options.legacy_game_dir(region)
            info.snapshot_exists = os.path.isdir(info.snapshot_path)
            info.legacy_game_exists = os.path.isdir(info.legacy_path)
            if info.legacy_game_exists:
                try:
                    info.legacy_is_real_directory = not native.is_reparse_point(info.legacy_path)
                except Exception:
                    info.legacy_is_real_directory = False
            info.launcher_installed = os.path.isfile(info.launcher_exe)
            info.launcher_link_exists = os.path.isdir(info.launcher_game_link)
            try:
                if info.launcher_link_exists:
                    info.launcher_link_is_junction = native.is_reparse_point(info.launcher_game_link)
                    final = native.resolve_final_path(info.launcher_game_link)
                    info.launcher_link_resolves_to_snapshot = bool(
                        info.snapshot_exists and active_final is not None and native.same_path(final, active_final)
                    )
                    if info.snapshot_exists:
                        try:
                            info.launcher_link_is_own_snapshot = native.same_path(
                                final, native.resolve_final_path(info.snapshot_path)
                            )
                        except Exception:
                            pass
            except Exception:
                pass

            if info.snapshot_exists:
                info.metadata_path = info.snapshot_path
            elif info.legacy_is_real_directory:
                info.metadata_path = info.legacy_path
            if info.metadata_path:
                self._read_game_metadata(info, include_sizes)
            if not info.launcher_version and info.launcher_installed:
                try:
                    info.launcher_version = native.get_file_version(info.launcher_exe)
                except Exception:
                    pass
            self._read_launcher_version(info)

            if not info.snapshot_exists:
                all_snapshots = False
            if not info.launcher_link_usable:
                all_launcher_links = False
            available = info.snapshot_exists or (info.legacy_game_exists and info.legacy_is_real_directory)
            if not available:
                legacy_all_available = False
            status.regions.append(info)

        status.active_key = None
        if active_is_link and active_final is not None:
            for info in status.regions:
                if info.snapshot_exists and native.same_path(active_final, info.snapshot_path):
                    status.active_key = info.key
                    break

        status.is_ready = all_snapshots and all_launcher_links and status.active_key is not None
        no_snapshots_yet = all(not r.snapshot_exists for r in status.regions)
        status.can_migrate = (
            (not status.is_ready)
            and legacy_all_available
            and (no_snapshots_yet or any(r.snapshot_exists for r in status.regions))
        )
        if status.is_ready:
            active_region = parse_region(status.active_key or "")
            status.heading = "环境已就绪"
            status.detail = "唯一的活动入口当前指向" + display_name(active_region) + "。"
        elif legacy_all_available and no_snapshots_yet:
            status.heading = "等待首次整理"
            status.detail = "两套独立目录均已找到。关闭游戏和官方启动器后即可整理为统一的受管布局。"
        elif not legacy_all_available:
            status.heading = "游戏目录不完整"
            status.detail = "未能在受管数据区或原始启动器目录中找到两套完整游戏，请检查目录是否被移动。"
        else:
            status.heading = "目录链接需要修复"
            status.detail = "受管数据存在，但活动入口或启动器链接不完整。可运行修复重新建立链接。"
        return status

    def _read_launcher_version(self, info: RegionSnapshotInfo) -> None:
        if info.launcher_version:
            return
        root_exe = os.path.join(info.launcher_dir, "launcher.exe")
        try:
            if os.path.isfile(root_exe):
                info.launcher_version = native.get_file_version(root_exe)
        except Exception:
            pass

    def _read_game_metadata(self, info: RegionSnapshotInfo, include_sizes: bool) -> None:
        try:
            scan = ResourceTierScanner.scan(info.metadata_path or "")
            info.app_id = scan.app_id
            info.game_version = scan.version
            info.resource_tier = scan.preferred_tier
            info.installed_tiers = list(scan.installed_tiers)
            if scan.error:
                info.error = scan.error
            config_path = os.path.join(info.metadata_path or "", "launcherDownloadConfig.json")
            if not info.resource_tier and os.path.isfile(config_path):
                try:
                    with open(config_path, "r", encoding="utf-8", errors="replace") as handle:
                        text = handle.read()
                    match = re.search(r'"bundles"\s*:\s*\{\s*"([^"]+)"', text)
                    if match:
                        info.resource_tier = match.group(1)
                except OSError:
                    pass
            if include_sizes and os.path.isdir(info.metadata_path or ""):
                total_bytes = 0
                total_files = 0
                for root_dir, _dirs, files in os.walk(info.metadata_path or ""):
                    for name in files:
                        try:
                            total_bytes += os.path.getsize(os.path.join(root_dir, name))
                            total_files += 1
                        except OSError:
                            pass
                info.game_bytes = total_bytes
                info.game_files = total_files
        except Exception as exc:  # noqa: BLE001
            info.error = str(exc)

    def _check_not_running(self, status: ManagerStatus) -> None:
        if status.game_running:
            raise SwitchException("检测到游戏正在运行。请先保存并退出游戏，再切换或整理目录。")
        if status.updater_running:
            raise SwitchException("检测到官方启动器或更新程序正在运行。请等待更新完成并退出后再继续。")
        if status.launcher_running:
            raise SwitchException("检测到官方启动器仍在运行。请先退出官方启动器，再切换或整理目录。")

    # ------------------------------------------------------------------ 联接辅助
    @staticmethod
    def _is_harmless_launcher_residue(path: str) -> bool:
        try:
            for entry in os.listdir(path):
                full = os.path.join(path, entry)
                if os.path.isfile(full):
                    return False
                if os.path.isdir(full):
                    if entry.lower() != "launcherdownload":
                        return False
                    if native.is_reparse_point(full):
                        return False
                else:
                    return False
            return True
        except Exception:
            return False

    def _find_latest_alias_backup(self, region: Region) -> str | None:
        try:
            backup_root = os.path.join(self._options.app_root, "backup")
            if not os.path.isdir(backup_root):
                return None
            prefix = ("launcher-residue-" + region_key(region) + "-").lower()
            candidates = [
                os.path.join(backup_root, name)
                for name in os.listdir(backup_root)
                if name.lower().startswith(prefix) and os.path.isdir(os.path.join(backup_root, name))
            ]
            candidates.sort(key=lambda p: os.path.basename(p).lower(), reverse=True)
            return candidates[0] if candidates else None
        except Exception:
            return None

    def _prepare_active_link(self) -> ActiveLinkBackup | None:
        link = self._options.active_link
        if not os.path.isdir(link) or native.is_reparse_point(link):
            return None
        empty = self._is_empty_directory(link)
        if not empty:
            final = None
            try:
                final = native.resolve_final_path(link)
            except Exception:
                final = None
            for region in ALL_REGIONS:
                snapshot = self._options.snapshot_dir(region)
                if not os.path.isdir(snapshot) or final is None:
                    continue
                try:
                    snapshot_final = native.resolve_final_path(snapshot)
                except Exception:
                    snapshot_final = None
                if snapshot_final is not None and native.same_path(final, snapshot_final):
                    raise SwitchException(
                        "活动入口位置被配置为"
                        + display_name(region)
                        + "客户端数据目录，不能重建为联接；请先在设置中更换其中一个客户端路径。"
                    )
        backup = os.path.join(
            self._options.app_root, "backup", "active-game-" + _stamp() + "-" + uuid.uuid4().hex[:6]
        )
        os.makedirs(os.path.dirname(backup), exist_ok=True)
        os.rename(link, backup)
        self.log("REPAIR preserved occupied active directory " + link + " -> " + backup)
        return ActiveLinkBackup(path=backup, was_empty=empty)

    @staticmethod
    def _is_empty_directory(path: str) -> bool:
        try:
            return not os.listdir(path)
        except OSError:
            return False

    def _try_read_state_active(self) -> Region | None:
        try:
            if not os.path.isfile(self._options.state_file):
                return None
            with open(self._options.state_file, "r", encoding="utf-8", errors="replace") as handle:
                text = handle.read()
            match = re.search(r'"active"\s*:\s*"([^"]+)"', text)
            if not match:
                return None
            return parse_region(match.group(1))
        except Exception:
            return None

    @staticmethod
    def _create_junction(link: str, target: str) -> None:
        try:
            parent = os.path.dirname(link)
            if parent:
                os.makedirs(parent, exist_ok=True)
            native.create_junction(link, target)
        except SwitchException:
            raise
        except Exception as exc:  # noqa: BLE001
            raise SwitchException(str(exc)) from exc

    def _replace_junction(self, link: str, target: str) -> None:
        parent = os.path.dirname(link)
        if parent and not os.path.isdir(parent):
            os.makedirs(parent, exist_ok=True)
        if not os.path.isdir(target):
            raise SwitchException("链接目标不存在：" + target)
        link_exists = os.path.lexists(link)
        if link_exists and not native.is_reparse_point(link):
            raise SwitchException("拒绝覆盖实体目录：" + link)
        ident = uuid.uuid4().hex
        incoming = os.path.join(parent, "." + os.path.basename(link) + ".next-" + ident)
        outgoing = os.path.join(parent, "." + os.path.basename(link) + ".previous-" + ident)
        if os.path.lexists(incoming) or os.path.lexists(outgoing):
            raise SwitchException("链接暂存路径已被占用。")
        self._create_junction(incoming, target)
        moved_old = False
        try:
            if os.path.lexists(link):
                os.rename(link, outgoing)
                moved_old = True
            try:
                os.rename(incoming, link)
            except Exception:
                if moved_old and not os.path.lexists(link) and os.path.lexists(outgoing):
                    os.rename(outgoing, link)
                raise
            if moved_old:
                native.remove_junction(outgoing)
        finally:
            if os.path.lexists(incoming) and native.is_reparse_point(incoming):
                try:
                    native.remove_junction(incoming)
                except Exception:
                    pass

    # ------------------------------------------------------------------ 状态读写/日志
    def write_state(self, active_key: str) -> None:
        os.makedirs(self._options.app_root, exist_ok=True)
        stamp = datetime.now().astimezone().isoformat(timespec="seconds")
        content = (
            "{\r\n"
            '  "schema": 1,\r\n'
            '  "active": "' + active_key + '",\r\n'
            '  "updatedAt": "' + stamp + '",\r\n'
            '  "note": "Managed by WuWa Switch. This file is informational; links are verified from disk."\r\n'
            "}\r\n"
        )
        temp = self._options.state_file + ".tmp"
        with open(temp, "w", encoding="utf-8", newline="") as handle:
            handle.write(content)
        os.replace(temp, self._options.state_file)

    _LOG_ROTATE_BYTES = 2 * 1024 * 1024

    def log(self, message: str) -> None:
        try:
            log_file = self._options.log_file
            os.makedirs(os.path.dirname(log_file), exist_ok=True)
            try:
                if os.path.getsize(log_file) >= self._LOG_ROTATE_BYTES:
                    os.replace(log_file, log_file + ".1")
            except OSError:
                pass
            line = datetime.now().strftime("%Y-%m-%d %H:%M:%S") + "  " + message + "\r\n"
            for _ in range(4):
                try:
                    with open(log_file, "a", encoding="utf-8", newline="") as handle:
                        handle.write(line)
                    return
                except OSError:
                    time.sleep(0.03)
        except Exception:
            pass

    # ------------------------------------------------------------------ 切换
    def _lock_ctx(self):
        try:
            return ManagerLock()
        except TimeoutError as exc:
            raise SwitchException(str(exc)) from exc
        except Exception as exc:  # noqa: BLE001
            raise SwitchException(str(exc)) from exc

    def switch_to(self, target: Region) -> ManagerStatus:
        with self._lock_ctx():
            status = self.inspect(False)
            if not status.is_ready:
                raise SwitchException("受管目录尚未就绪，不能切换。请先完成首次整理或修复目录链接。")
            self._check_not_running(status)
            target_info = status.for_region(target)
            if not target_info.snapshot_exists:
                raise SwitchException("找不到" + target_info.name + "的独立数据区：" + target_info.snapshot_path)
            old_key = status.active_key
            try:
                self._replace_junction(self._options.active_link, target_info.snapshot_path)
                for region in ALL_REGIONS:
                    self._ensure_launcher_alias(region)
                self.write_state(target_info.key)
                after = self._verify_ready(target)
                self.log("SWITCH " + str(old_key) + " -> " + target_info.key + "; verified=" + after)
                return self.inspect(False)
            except Exception as exc:
                self.log("ERROR switch to " + target_info.key + ": " + repr(exc))
                if isinstance(exc, SwitchException):
                    raise
                raise SwitchException("切换未完成：" + str(exc)) from exc

    def _verify_ready(self, expected: Region) -> str:
        status = self.inspect(False)
        if not status.is_ready:
            diagnostics = "active=" + str(status.active_key)
            for item in status.regions:
                diagnostics += (
                    "; " + item.key + ": snapshot=" + str(item.snapshot_exists)
                    + ", link=" + str(item.launcher_link_exists)
                    + ", junction=" + str(item.launcher_link_is_junction)
                    + ", resolves=" + str(item.launcher_link_resolves_to_snapshot)
                    + ", ownSnapshot=" + str(item.launcher_link_is_own_snapshot)
                    + ", legacy=" + item.legacy_path
                    + ", snapshotPath=" + item.snapshot_path
                )
                try:
                    diagnostics += ", final=" + (
                        native.resolve_final_path(item.launcher_game_link) if item.launcher_link_exists else "n/a"
                    )
                except Exception:
                    pass
            try:
                diagnostics += "; activeFinal=" + (
                    native.resolve_final_path(self._options.active_link)
                    if os.path.isdir(self._options.active_link) else "n/a"
                )
            except Exception:
                pass
            raise SwitchException("链接校验失败：受管入口未同时指向同一个版本。" + diagnostics)
        if (status.active_key or "").lower() != region_key(expected).lower():
            raise SwitchException("链接校验失败：活动入口没有指向预期版本。")
        for info in status.regions:
            if not info.launcher_link_usable:
                raise SwitchException("链接校验失败：" + info.name + "启动器入口未正确解析。")
        return status.active_key or ""

    def _ensure_launcher_alias(self, region: Region) -> None:
        link = self._options.legacy_game_dir(region)
        launcher_dir = self._options.launcher_dir(region)
        if not os.path.isdir(launcher_dir):
            raise SwitchException("启动器目录不存在：" + launcher_dir)
        if not os.path.isdir(self._options.active_link):
            raise SwitchException("活动入口不存在：" + self._options.active_link)
        info = self.inspect(False).for_region(region)
        if info.launcher_link_exists:
            if info.launcher_link_is_own_snapshot:
                return
            if not info.launcher_link_is_junction:
                raise SwitchException("拒绝覆盖非链接目录：" + link + "。它不是本工具创建的入口。")
            if info.launcher_link_resolves_to_snapshot and info.snapshot_exists:
                final = native.resolve_final_path(link)
                expected = native.resolve_final_path(self._options.active_link)
                if native.same_path(final, expected):
                    return
        self._replace_junction(link, self._options.active_link)

    # ------------------------------------------------------------------ 首次整理
    def migrate(self, initial_active: Region = Region.GLOBAL) -> ManagerStatus:
        with self._lock_ctx():
            before = self.inspect(False)
            if before.is_ready:
                return before
            self._check_not_running(before)
            moved_regions: list[Region] = []
            created_links: list[str] = []
            alias_backups: dict[Region, str] = {}
            stable_created = False
            state_written = False
            previous_state: str | None = None
            active_backup: ActiveLinkBackup | None = None
            try:
                os.makedirs(self._options.app_root, exist_ok=True)
                os.makedirs(os.path.join(self._options.app_root, "library"), exist_ok=True)
                os.makedirs(os.path.dirname(self._options.active_link), exist_ok=True)
                os.makedirs(os.path.dirname(self._options.log_file), exist_ok=True)
                if os.path.isfile(self._options.state_file):
                    with open(self._options.state_file, "r", encoding="utf-8", errors="replace") as handle:
                        previous_state = handle.read()

                root_legacy = os.path.splitdrive(self._options.app_root)[0].lower()
                for region in ALL_REGIONS:
                    info = before.for_region(region)
                    if not info.launcher_installed:
                        raise SwitchException("未找到" + info.name + "官方启动器：" + info.launcher_exe)
                    if info.snapshot_exists:
                        if info.legacy_is_real_directory:
                            raise SwitchException(
                                info.name + "同时存在数据区和原始实体目录，无法判断哪一份有效，已停止且未改动任何文件。"
                            )
                        continue
                    if not info.legacy_is_real_directory:
                        raise SwitchException(
                            "找不到" + info.name + "的原始游戏目录（或它已经是链接，但没有对应的受管数据）：" + info.legacy_path
                        )
                    if not os.path.isfile(os.path.join(info.legacy_path, "Wuthering Waves.exe")):
                        raise SwitchException(info.name + "原始目录缺少 Wuthering Waves.exe，已停止。")
                    if os.path.splitdrive(info.legacy_path)[0].lower() != root_legacy:
                        raise SwitchException("游戏目录与管理中心不在同一个磁盘卷，无法进行原子移动：" + info.legacy_path)
                    if not os.path.isfile(info.launcher_exe):
                        raise SwitchException("未找到官方启动器：" + info.launcher_exe)
                    existing_alias = self._options.legacy_game_dir(region)
                    if (
                        os.path.isdir(existing_alias)
                        and not native.is_reparse_point(existing_alias)
                        and not native.same_path(existing_alias, info.legacy_path)
                    ):
                        if not self._is_harmless_launcher_residue(existing_alias):
                            raise SwitchException(
                                "官方启动器的游戏位置有一个非空的独立目录，无法安全接管：" + existing_alias
                            )

                for region in ALL_REGIONS:
                    info = before.for_region(region)
                    existing_alias = self._options.legacy_game_dir(region)
                    if (
                        os.path.isdir(existing_alias)
                        and not native.is_reparse_point(existing_alias)
                        and not native.same_path(existing_alias, info.legacy_path)
                    ):
                        backup = os.path.join(
                            self._options.app_root, "backup", "launcher-residue-" + info.key + "-" + _stamp()
                        )
                        os.makedirs(os.path.dirname(backup), exist_ok=True)
                        os.rename(existing_alias, backup)
                        alias_backups[region] = backup
                        self.log("MIGRATE preserved launcher residue " + existing_alias + " -> " + backup)

                for region in ALL_REGIONS:
                    info = before.for_region(region)
                    if not info.snapshot_exists:
                        os.makedirs(os.path.dirname(info.snapshot_path), exist_ok=True)
                        os.rename(info.legacy_path, info.snapshot_path)
                        moved_regions.append(region)
                        self.log("MIGRATE moved " + info.legacy_path + " -> " + info.snapshot_path)

                initial_target = self._options.snapshot_dir(initial_active)
                if not os.path.isdir(initial_target):
                    raise SwitchException("初始版本数据区不存在：" + initial_target)
                active_backup = self._prepare_active_link()
                if os.path.isdir(self._options.active_link):
                    self._replace_junction(self._options.active_link, initial_target)
                else:
                    self._create_junction(self._options.active_link, initial_target)
                    stable_created = True
                    self.log("MIGRATE active -> " + initial_target)

                for region in ALL_REGIONS:
                    launcher_link = self._options.legacy_game_dir(region)
                    if os.path.isdir(launcher_link):
                        if not native.is_reparse_point(launcher_link):
                            raise SwitchException("启动器目录中出现实体目录，无法安全创建入口：" + launcher_link)
                        self._replace_junction(launcher_link, self._options.active_link)
                    else:
                        self._create_junction(launcher_link, self._options.active_link)
                        created_links.append(launcher_link)
                    self.log("MIGRATE launcher alias " + launcher_link + " -> " + self._options.active_link)

                self._verify_ready(initial_active)
                self.write_state(region_key(initial_active))
                state_written = True
                if active_backup is not None and active_backup.was_empty:
                    try:
                        os.rmdir(active_backup.path)
                    except OSError:
                        pass
                self.log("MIGRATE complete; initial=" + region_key(initial_active))
                return self.inspect(False)
            except Exception as exc:
                self.log("ERROR migrate: " + repr(exc))
                try:
                    for link in created_links:
                        if os.path.isdir(link) and native.is_reparse_point(link):
                            native.remove_junction(link)
                    if stable_created and os.path.isdir(self._options.active_link) and native.is_reparse_point(self._options.active_link):
                        native.remove_junction(self._options.active_link)
                    if previous_state is not None:
                        with open(self._options.state_file, "w", encoding="utf-8", newline="") as handle:
                            handle.write(previous_state)
                    elif not state_written and os.path.isfile(self._options.state_file):
                        os.remove(self._options.state_file)
                    for region in reversed(moved_regions):
                        old_path = self._options.legacy_source_dir(region)
                        new_path = self._options.snapshot_dir(region)
                        if os.path.isdir(new_path) and not os.path.exists(old_path):
                            os.rename(new_path, old_path)
                    for region, backup in alias_backups.items():
                        alias = self._options.legacy_game_dir(region)
                        if os.path.isdir(backup) and not os.path.exists(alias):
                            os.rename(backup, alias)
                    if active_backup is not None and os.path.isdir(active_backup.path) and not os.path.exists(self._options.active_link):
                        os.rename(active_backup.path, self._options.active_link)
                    self.log("MIGRATE rolled back")
                except Exception as rollback_error:  # noqa: BLE001
                    self.log("FATAL rollback error: " + repr(rollback_error))
                    raise SwitchException(
                        "整理失败，且自动回滚遇到问题：" + str(rollback_error) + "；原始错误：" + str(exc)
                    ) from exc
                raise SwitchException("整理失败，已回滚：" + str(exc)) from exc

    # ------------------------------------------------------------------ 修复/还原
    def repair(self) -> ManagerStatus:
        return self.repair_to(None)

    def repair_to(self, preferred_region: Region | None = None) -> ManagerStatus:
        with self._lock_ctx():
            status = self.inspect(False)
            if status.is_ready:
                return status
            if not all(info.snapshot_exists for info in status.regions):
                raise SwitchException("尚有两个版本的数据区，不能仅靠修复链接恢复。可先还原再重新整理。")
            self._check_not_running(status)
            preferred = preferred_region if preferred_region is not None else self._try_read_state_active()
            if status.active_key is not None:
                target = parse_region(status.active_key)
            elif preferred is not None:
                target = preferred
            else:
                target = Region.GLOBAL if os.path.isdir(self._options.snapshot_dir(Region.GLOBAL)) else Region.CHINA
            if not os.path.isdir(self._options.snapshot_dir(target)):
                target = Region.CHINA if target is Region.GLOBAL else Region.GLOBAL
            active_backup: ActiveLinkBackup | None = None
            created_active = False
            try:
                active_target = self._options.snapshot_dir(target)
                active_backup = self._prepare_active_link()
                if os.path.isdir(self._options.active_link):
                    self._replace_junction(self._options.active_link, active_target)
                else:
                    self._create_junction(self._options.active_link, active_target)
                    created_active = True
                for region in ALL_REGIONS:
                    self._ensure_launcher_alias(region)
                self._verify_ready(target)
                self.write_state(region_key(target))
                if active_backup is not None and active_backup.was_empty:
                    try:
                        os.rmdir(active_backup.path)
                    except OSError:
                        pass
                self.log("REPAIR complete; active=" + region_key(target))
                return self.inspect(False)
            except Exception as exc:
                self.log("ERROR repair: " + repr(exc))
                try:
                    if created_active and os.path.isdir(self._options.active_link) and native.is_reparse_point(self._options.active_link):
                        native.remove_junction(self._options.active_link)
                    if active_backup is not None and os.path.isdir(active_backup.path) and not os.path.exists(self._options.active_link):
                        os.rename(active_backup.path, self._options.active_link)
                except Exception as rollback_error:  # noqa: BLE001
                    self.log("FATAL repair rollback error: " + repr(rollback_error))
                if isinstance(exc, SwitchException):
                    raise
                raise SwitchException("修复未完成：" + str(exc)) from exc

    def restore_legacy(self) -> ManagerStatus:
        with self._lock_ctx():
            status = self.inspect(False)
            self._check_not_running(status)
            if not all(info.snapshot_exists for info in status.regions):
                raise SwitchException("受管数据区不完整，不能自动还原。请查阅使用说明。")
            for region in ALL_REGIONS:
                source = self._options.legacy_source_dir(region)
                if os.path.isdir(source) and not native.is_reparse_point(source):
                    raise SwitchException("原始位置已有实体目录，拒绝覆盖：" + source)
            moved_back: list[Region] = []
            try:
                for region in ALL_REGIONS:
                    legacy = self._options.legacy_game_dir(region)
                    if os.path.isdir(legacy) and native.is_reparse_point(legacy):
                        native.remove_junction(legacy)
                if os.path.isdir(self._options.active_link) and native.is_reparse_point(self._options.active_link):
                    native.remove_junction(self._options.active_link)
                if os.path.isdir(self._options.active_link) and not native.is_reparse_point(self._options.active_link):
                    raise SwitchException("活动入口被实体目录占用，停止还原。")
                for region in ALL_REGIONS:
                    legacy = self._options.legacy_source_dir(region)
                    snapshot = self._options.snapshot_dir(region)
                    os.rename(snapshot, legacy)
                    moved_back.append(region)
                    self.log("RESTORE moved " + snapshot + " -> " + legacy)
                if os.path.isfile(self._options.state_file):
                    os.remove(self._options.state_file)
                for region in ALL_REGIONS:
                    backup = self._find_latest_alias_backup(region)
                    alias = self._options.legacy_game_dir(region)
                    if backup is not None and not os.path.exists(alias):
                        os.rename(backup, alias)
                self.log("RESTORE complete")
                return self.inspect(False)
            except Exception as exc:
                self.log("ERROR restore: " + repr(exc))
                try:
                    for region in reversed(moved_back):
                        legacy = self._options.legacy_source_dir(region)
                        snapshot = self._options.snapshot_dir(region)
                        if os.path.isdir(legacy) and not os.path.isdir(snapshot):
                            os.rename(legacy, snapshot)
                    if not os.path.isdir(self._options.active_link):
                        preferred = parse_region(status.active_key) if status.active_key else Region.GLOBAL
                        self._create_junction(self._options.active_link, self._options.snapshot_dir(preferred))
                    for region in ALL_REGIONS:
                        legacy = self._options.legacy_game_dir(region)
                        if not os.path.isdir(legacy):
                            self._create_junction(legacy, self._options.active_link)
                    if status.active_key:
                        self.write_state(status.active_key)
                except Exception as rollback_error:  # noqa: BLE001
                    self.log("FATAL restore rollback error: " + repr(rollback_error))
                if isinstance(exc, SwitchException):
                    raise
                raise SwitchException("还原失败：" + str(exc)) from exc

    # ------------------------------------------------------------------ 启动
    def launch_official(self, region: Region):
        status = self.inspect(False)
        if not status.is_ready:
            raise SwitchException("环境尚未就绪，不能启动官方启动器。")
        if (status.active_key or "").lower() != region_key(region).lower():
            raise SwitchException("当前活动版本不是" + display_name(region) + "，已拒绝启动以避免启动到错误服务器。")
        exe = self._options.launcher_exe(region)
        if not os.path.isfile(exe):
            raise SwitchException("找不到官方启动器：" + exe)
        self.log("LAUNCH " + region_key(region) + " -> " + exe)
        try:
            proc_util.launch_detached(exe, cwd=self._options.launcher_dir(region))
        except Exception as exc:  # noqa: BLE001
            raise SwitchException("无法启动官方启动器：" + str(exc)) from exc

    def launch_game_direct(self, region: Region, requested_tier: str | None = None):
        status = self.inspect(False)
        if not status.is_ready:
            raise SwitchException("环境尚未就绪，不能直接启动游戏。")
        if (status.active_key or "").lower() != region_key(region).lower():
            raise SwitchException("当前活动版本不是" + display_name(region) + "，已拒绝启动以避免启动到错误服务器。")
        info = status.for_region(region)
        tier = ResourceTierScanner.choose_launch_tier(info, requested_tier)
        directory = os.path.join(self._options.legacy_game_dir(region), "Client", "Binaries", "Win64")
        exe = os.path.join(directory, "Client-Win64-Shipping.exe")
        if not os.path.isfile(exe):
            raise SwitchException("找不到游戏主程序：" + exe)
        from .toolbox import ToolboxSettings, build_launch_arguments

        settings = ToolboxSettings.load(self._options.app_root)
        arguments = build_launch_arguments(tier, settings)
        custom = settings.custom_launch_exe
        if custom:
            candidate = custom if os.path.isabs(custom) else os.path.join(directory, custom)
            if not os.path.isfile(candidate):
                raise SwitchException("找不到自定义启动文件：" + candidate)
            exe = candidate
        self.log("LAUNCH-DIRECT " + region_key(region) + " -> " + exe + " " + arguments)
        try:
            proc_util.launch_detached(exe, arguments, cwd=directory)
        except Exception as exc:  # noqa: BLE001
            raise SwitchException("无法启动游戏：" + str(exc)) from exc

    # ------------------------------------------------------------------ 关闭游戏/启动器
    def terminate_game_processes(self, grace_ms: int = 0) -> proc_util.KillResult:
        with self._lock_ctx():
            targets = proc_util.snapshot_targets(GAME_NAMES | GAME_SESSION_HELPER_NAMES)
            has_main = any(name.lower() in {n.lower() for n in GAME_NAMES} for _, name in targets)
            if not has_main:
                raise SwitchException("当前没有检测到正在运行的游戏客户端进程。")
            self.log(
                "KILL-GAME requested; processes="
                + ",".join(f"{pid}:{name}" for pid, name in targets)
            )
            result = proc_util.terminate_named_processes(
                GAME_NAMES | GAME_SESSION_HELPER_NAMES, GAME_NAMES, grace_ms, 5000
            )
            self.log(
                "KILL-GAME result; gameClosed=" + str(result.game_closed).lower()
                + "; stopped=" + str(result.stopped)
                + "; accessDenied=" + str(result.access_denied).lower()
                + "; remainingMain=" + ",".join(result.remaining_main)
                + "; remainingHelpers=" + ",".join(result.remaining_helpers)
            )
            return result

    def terminate_launcher_processes(self, grace_ms: int = 0) -> proc_util.KillResult:
        with self._lock_ctx():
            targets = proc_util.snapshot_targets(LAUNCHER_NAMES)
            if not targets:
                raise SwitchException("当前没有检测到正在运行的官方启动器进程。")
            self.log(
                "KILL-LAUNCHER requested; processes="
                + ",".join(f"{pid}:{name}" for pid, name in targets)
            )
            result = proc_util.terminate_named_processes(LAUNCHER_NAMES, LAUNCHER_NAMES, grace_ms, 4000)
            self.log(
                "KILL-LAUNCHER result; stopped=" + str(result.stopped)
                + "; accessDenied=" + str(result.access_denied).lower()
                + "; remaining=" + ",".join(result.remaining_main)
            )
            return result


# 供外部直接使用的辅助（对应 Settings.cs 中 scanner 的便捷调用）
def normalize_launch_tier(value: str | None) -> str:
    return normalize_tier(value) or ""
