"""配置读写、资源档位扫描与设置应用（对应 Settings.cs）。"""

from __future__ import annotations

import json
import os
import re
import shutil
from dataclasses import dataclass, field
from datetime import datetime

from .region import Region, display_name, parse_region

SETTINGS_SCHEMA = "wuwa-switch-settings"
USER_DATA_DIR = os.path.join("data", "userdata")


def data_file(app_root: str, filename: str) -> str:
    """返回用户数据 JSON 路径（`<app_root>/data/userdata/<filename>`）。

    旧版本把用户数据 JSON 直接放在 `<app_root>` 根目录；首次访问时自动迁移到
    `data/userdata`，保证从旧版升级及后续版本更新时数据不丢失。
    """
    target_dir = os.path.join(app_root, USER_DATA_DIR)
    target = os.path.join(target_dir, filename)
    legacy = os.path.join(app_root, filename)
    try:
        os.makedirs(target_dir, exist_ok=True)
    except OSError:
        return legacy if os.path.isfile(legacy) else target
    if filename.lower().endswith(".json") and os.path.isfile(legacy) and not os.path.exists(target):
        try:
            os.replace(legacy, target)
        except OSError:
            try:
                shutil.copy2(legacy, target)
            except OSError:
                return legacy
            try:
                os.remove(legacy)
            except OSError:
                pass
    return target
_TIER_PRIORITY = ("UHD", "HD", "SD")


class ResourceScanError(Exception):
    pass


@dataclass
class ResourceScanInfo:
    installed_tiers: list[str] = field(default_factory=list)
    preferred_tier: str = ""
    version: str = ""
    app_id: str = ""
    looks_like_game: bool = False
    exists: bool = False
    error: str = ""

    @property
    def tier_summary(self) -> str:
        return "未检测到" if not self.installed_tiers else " / ".join(self.installed_tiers)


def normalize_tier(value: str | None) -> str | None:
    tier = (value or "").strip().lower()
    return tier if tier in ("uhd", "hd", "sd") else None


def _same_fold(a: str, b: str) -> bool:
    return os.path.normcase(a) == os.path.normcase(b)


class ResourceTierScanner:
    """扫描客户端目录：官方启动器配置（launcherDownloadConfig.json）与实体资源包。"""

    @staticmethod
    def scan(client_dir: str) -> ResourceScanInfo:
        info = ResourceScanInfo()
        if not (client_dir or "").strip():
            info.error = "客户端文件夹为空。"
            return info
        try:
            if not os.path.isdir(client_dir):
                info.error = "客户端文件夹不存在。"
                return info
            info.exists = True
            info.looks_like_game = os.path.isfile(
                os.path.join(client_dir, "Wuthering Waves.exe")
            ) and os.path.isfile(
                os.path.join(client_dir, "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe")
            )
            if not info.looks_like_game:
                info.error = "目录中缺少 Wuthering Waves.exe 或 Client\\Binaries\\Win64\\Client-Win64-Shipping.exe。"

            configured: list[str] = []
            config_path = os.path.join(client_dir, "launcherDownloadConfig.json")
            if os.path.isfile(config_path):
                try:
                    with open(config_path, "r", encoding="utf-8", errors="replace") as handle:
                        text = handle.read()
                except OSError:
                    text = ""
                app = re.search(r'"appId"\s*:\s*"([^"]+)"', text)
                if app:
                    info.app_id = app.group(1)
                bundles = re.search(r'"bundles"\s*:\s*\{([^}]*\})', text)
                if bundles:
                    for match in re.finditer(
                        r'"(UHD|HD|SD)"\s*:\s*\{\s*"version"\s*:\s*"([^"]*)"',
                        bundles.group(1),
                    ):
                        tier = match.group(1)
                        if tier not in configured:
                            configured.append(tier)
                        if not info.version:
                            info.version = match.group(2)

            evidence: list[str] = []
            for tier in _TIER_PRIORITY:
                tier_dir = os.path.join(client_dir, "Client", "Content", tier)
                if not os.path.isdir(tier_dir):
                    continue
                try:
                    has_pak = any(
                        name.lower().endswith(".pak")
                        for name in os.listdir(tier_dir)
                        if os.path.isfile(os.path.join(tier_dir, name))
                    )
                except OSError:
                    has_pak = False
                if has_pak:
                    evidence.append(tier)

            configured_keys = {t.upper() for t in configured}
            evidence_keys = {t.upper() for t in evidence}
            for tier in _TIER_PRIORITY:
                if tier in evidence_keys or tier in configured_keys:
                    info.installed_tiers.append(tier)

            preferred = ""
            for tier in _TIER_PRIORITY:
                if tier in configured_keys and tier in evidence_keys:
                    preferred = tier
                    break
            if not preferred:
                for tier in _TIER_PRIORITY:
                    if tier in evidence_keys:
                        preferred = tier
                        break
            if not preferred:
                for tier in _TIER_PRIORITY:
                    if tier in configured_keys:
                        preferred = tier
                        break
            info.preferred_tier = preferred
            if info.looks_like_game and not info.installed_tiers:
                info.error = "目录有效，但未在 Client\\Content 或 launcherDownloadConfig.json 中扫描到 UHD / HD / SD。"
        except Exception as exc:  # noqa: BLE001
            info.error = str(exc)
        return info

    @staticmethod
    def choose_launch_tier(info, requested_tier: str | None) -> str:
        """只返回该客户端确实安装/声明的档位；不可用时抛出 ResourceScanError。"""
        from .core import SwitchException

        if info is None:
            raise SwitchException("无法读取客户端资源档位。")
        preferred = normalize_tier(getattr(info, "resource_tier", ""))
        available: list[str] = []
        for value in getattr(info, "installed_tiers", None) or []:
            tier = normalize_tier(value)
            if tier and tier not in available:
                available.append(tier)
        if not (requested_tier or "").strip():
            if preferred:
                return preferred
            if available:
                return available[0]
            raise SwitchException(
                "客户端没有检测到可用的 UHD / HD / SD 资源档位，不能安全生成 -krqlv 参数。"
            )
        requested = normalize_tier(requested_tier)
        if requested is None:
            raise SwitchException("无效的画质档位，只支持 UHD、HD 或 SD。")
        allowed = requested in available if available else preferred == requested
        if not allowed:
            raise SwitchException(
                "当前客户端未安装 " + requested.upper() + " 画质资源，不能以 -krqlv=" + requested
                + " 启动。请先在官方启动器安装该档位，或改选已检测到的档位。"
            )
        return requested


@dataclass
class AppSettings:
    china_client_dir: str = ""
    global_client_dir: str = ""
    china_launcher_dir: str = ""
    global_launcher_dir: str = ""
    china_launch_tier: str = ""
    global_launch_tier: str = ""

    def clone(self) -> "AppSettings":
        return AppSettings(
            self.china_client_dir,
            self.global_client_dir,
            self.china_launcher_dir,
            self.global_launcher_dir,
            self.china_launch_tier,
            self.global_launch_tier,
        )

    @classmethod
    def from_options(cls, options) -> "AppSettings":
        return cls(
            china_client_dir=options.china_snapshot_dir_override or options.snapshot_dir(Region.CHINA),
            global_client_dir=options.global_snapshot_dir_override or options.snapshot_dir(Region.GLOBAL),
            china_launcher_dir=options.launcher_china_dir,
            global_launcher_dir=options.launcher_global_dir,
        )

    def to_options(self):
        from .core import ManagerOptions

        options = ManagerOptions.create_unconfigured_defaults()
        options.china_snapshot_dir_override = self.china_client_dir
        options.global_snapshot_dir_override = self.global_client_dir
        options.launcher_china_dir = self.china_launcher_dir
        options.launcher_global_dir = self.global_launcher_dir
        return options


class AppSettingsStore:
    @staticmethod
    def settings_file(options) -> str:
        return data_file(options.app_root, "settings.json")

    @classmethod
    def try_load(cls, options) -> AppSettings | None:
        path = cls.settings_file(options)
        if not os.path.isfile(path):
            return None
        try:
            with open(path, "r", encoding="utf-8") as handle:
                root = json.load(handle)
            if not isinstance(root, dict) or root.get("schema") != SETTINGS_SCHEMA:
                return None
            settings = AppSettings(
                china_client_dir=str(root.get("chinaClientDir") or ""),
                global_client_dir=str(root.get("globalClientDir") or ""),
                china_launcher_dir=str(root.get("chinaLauncherDir") or ""),
                global_launcher_dir=str(root.get("globalLauncherDir") or ""),
                china_launch_tier=str(root.get("chinaLaunchTier") or ""),
                global_launch_tier=str(root.get("globalLaunchTier") or ""),
            )
            if not all(
                (
                    settings.china_client_dir,
                    settings.global_client_dir,
                    settings.china_launcher_dir,
                    settings.global_launcher_dir,
                )
            ):
                return None
            return settings
        except Exception:
            return None

    @classmethod
    def write_file(cls, options, settings: AppSettings) -> None:
        os.makedirs(options.app_root, exist_ok=True)
        root = {
            "schema": SETTINGS_SCHEMA,
            "version": 1,
            "updatedAt": datetime.now().astimezone().isoformat(timespec="seconds"),
            "chinaClientDir": settings.china_client_dir,
            "globalClientDir": settings.global_client_dir,
            "chinaLauncherDir": settings.china_launcher_dir,
            "globalLauncherDir": settings.global_launcher_dir,
            "chinaLaunchTier": normalize_tier(settings.china_launch_tier) or "",
            "globalLaunchTier": normalize_tier(settings.global_launch_tier) or "",
        }
        path = cls.settings_file(options)
        temp = path + ".tmp"
        with open(temp, "w", encoding="utf-8", newline="") as handle:
            handle.write(json.dumps(root, ensure_ascii=False, separators=(",", ":")))
        os.replace(temp, path)

    @classmethod
    def delete_file(cls, options) -> None:
        path = cls.settings_file(options)
        if os.path.isfile(path):
            os.remove(path)


class SettingsPathResolver:
    @staticmethod
    def clean_input(text: str | None) -> str:
        value = os.path.expandvars((text or "").strip())
        if len(value) >= 2 and value.startswith('"') and value.endswith('"'):
            value = value[1:-1]
        return value

    @classmethod
    def canonical_launcher(cls, text: str | None) -> str:
        return os.path.abspath(cls.clean_input(text))

    @classmethod
    def canonical_client(cls, text: str | None) -> str:
        return os.path.abspath(cls.clean_input(text))


def apply_settings(desired: AppSettings, process_names=None):
    """保存设置并重建目录入口（对应 SettingsApplier.Apply）。返回 (status, links_repaired)。"""
    from .core import Manager, ManagerOptions, SwitchException

    base_options = ManagerOptions.create_unconfigured_defaults()
    previous_manager = Manager(base_options.with_saved_settings(), process_names)
    previous_status = previous_manager.inspect(False)
    previous_active = previous_status.active_key
    settings_file = AppSettingsStore.settings_file(base_options)
    previous_bytes = None
    if os.path.isfile(settings_file):
        with open(settings_file, "rb") as handle:
            previous_bytes = handle.read()
    try:
        AppSettingsStore.write_file(base_options, desired)
        manager = Manager(desired.to_options(), process_names)
        status = manager.inspect(False)
        repaired = False
        if not status.is_ready:
            if not all(region_info.snapshot_exists for region_info in status.regions):
                raise SwitchException("两套客户端文件夹都必须存在，且不能与当前活动入口形成循环。")
            if status.game_running or status.updater_running or status.launcher_running:
                raise SwitchException("路径已验证，但当前有游戏或官方启动器在运行。请先完全退出它们，再保存设置以重新连接目录入口。")
            preferred = parse_region(previous_active) if previous_active else None
            manager.repair_to(preferred)
            status = manager.inspect(False)
            if not status.is_ready:
                raise SwitchException("目录入口未能解析到新路径。")
            repaired = True
        if previous_active and (status.active_key or "").lower() != previous_active.lower():
            manager.switch_to(parse_region(previous_active))
            status = manager.inspect(False)
        try:
            previous_manager.log(
                "SETTINGS applied cnClient="
                + desired.china_client_dir
                + " globalClient="
                + desired.global_client_dir
                + " active="
                + str(status.active_key)
            )
        except Exception:
            pass
        return status, repaired
    except Exception:
        try:
            if previous_bytes is None:
                AppSettingsStore.delete_file(base_options)
            else:
                with open(settings_file, "wb") as handle:
                    handle.write(previous_bytes)
        except Exception:
            pass
        raise


class SettingsApplier:
    @staticmethod
    def apply(desired: AppSettings, process_names=None):
        return apply_settings(desired, process_names)


def detect_client_beside_launcher(launcher_dir: str) -> str:
    """按用户在设置页的约定：客户端位于启动器旁的 Wuthering Waves Game。"""
    if not launcher_dir:
        return ""
    candidate = os.path.join(launcher_dir, "Wuthering Waves Game")
    return candidate if os.path.isdir(candidate) else ""
