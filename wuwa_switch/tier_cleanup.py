"""画质档位资源扫描与安全删除（对应 C# TierCleanup.cs）。"""

from __future__ import annotations

import json
import os
import re
import stat
from dataclasses import dataclass, field

from .core import ManagerOptions
from .region import Region

TIERS = ("uhd", "hd", "sd")


@dataclass
class RemovalItem:
    path: str
    kind: str
    is_dir: bool
    is_link: bool = False
    bytes: int = 0
    files: int = 0


@dataclass
class RemovalPlan:
    region: Region
    tier: str
    client_dir: str = ""
    items: list[RemovalItem] = field(default_factory=list)
    game_bytes: int = 0
    cache_bytes: int = 0
    game_files: int = 0
    cache_files: int = 0
    has_registration: bool = False
    has_game_content: bool = False
    scanned: bool = True
    error: str = ""

    @property
    def total_bytes(self) -> int:
        return self.game_bytes + self.cache_bytes

    @property
    def total_files(self) -> int:
        return self.game_files + self.cache_files

    @property
    def anything_to_remove(self) -> bool:
        return bool(self.items) or self.has_registration


@dataclass
class RemovalResult:
    removed_bytes: int = 0
    removed_files: int = 0
    removed_entries: int = 0
    config_updated: bool = False
    errors: list[str] = field(default_factory=list)


def _full(path: str) -> str:
    value = os.path.abspath(path)
    if len(value) > 3:
        value = value.rstrip("\\/")
    return value


def _within(root: str, full: str) -> bool:
    prefix = root if root.endswith(("\\", "/")) else root + os.sep
    return full.lower().startswith(prefix.lower())


def _is_link(path: str) -> bool:
    try:
        return bool(os.lstat(path).st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)
    except (OSError, AttributeError):
        return os.path.islink(path)


def _measure_dir(path: str) -> tuple[int, int]:
    total, files = 0, 0
    stack = [path]
    while stack:
        current = stack.pop()
        try:
            with os.scandir(current) as it:
                entries = list(it)
        except OSError:
            continue
        for entry in entries:
            try:
                if entry.is_dir(follow_symlinks=False):
                    if not entry.is_symlink():
                        stack.append(entry.path)
                elif entry.is_file(follow_symlinks=False):
                    total += entry.stat(follow_symlinks=False).st_size
                    files += 1
            except OSError:
                continue
    return total, files


def _add_dir(plan: RemovalPlan, path: str, kind: str, cache: bool) -> None:
    if not os.path.isdir(path):
        return
    link = _is_link(path)
    size, files = (0, 0) if link else _measure_dir(path)
    plan.items.append(RemovalItem(path, kind, True, link, size, files))
    if cache:
        plan.cache_bytes += size
        plan.cache_files += files
    else:
        plan.game_bytes += size
        plan.game_files += files


def _add_file(plan: RemovalPlan, path: str, kind: str) -> None:
    if not os.path.isfile(path):
        return
    try:
        size = os.path.getsize(path)
    except OSError:
        size = 0
    plan.items.append(RemovalItem(path, kind, False, _is_link(path), size, 1))
    plan.game_bytes += size
    plan.game_files += 1


def _scan_saved_resources(plan: RemovalPlan, saved_root: str, tier: str) -> None:
    upper = tier.upper()
    token = re.compile(r"(^|_)" + re.escape(tier) + r"(_|\.)", re.IGNORECASE)
    stack = [saved_root]
    while stack:
        current = stack.pop()
        try:
            with os.scandir(current) as it:
                entries = list(it)
        except OSError:
            continue
        video_parent = os.path.basename(current).lower() == "video"
        for entry in entries:
            name = entry.name
            try:
                is_dir = entry.is_dir(follow_symlinks=False)
                is_file = entry.is_file(follow_symlinks=False)
            except OSError:
                continue
            if is_dir:
                tier_dir = (
                    name.lower() == tier.lower()
                    if video_parent
                    else name.lower().endswith("_" + upper.lower())
                )
                if tier_dir:
                    _add_dir(plan, entry.path, "视频资源" if video_parent else "可选资源", False)
                    continue
                if not entry.is_symlink():
                    stack.append(entry.path)
            elif is_file and token.search(name):
                _add_file(plan, entry.path, "挂载/清单文件")


def resolve_client_dir(options: ManagerOptions, region: Region) -> str:
    configured = options.snapshot_dir(region)
    if os.path.isfile(os.path.join(configured, "launcherDownloadConfig.json")):
        return configured
    fallback = options.legacy_game_dir(region)
    if os.path.isfile(os.path.join(fallback, "launcherDownloadConfig.json")):
        return fallback
    return configured


def _find_markers(root: str, tier: str) -> list[str]:
    directory = os.path.join(root, "launcherDownloadConfig")
    if not os.path.isdir(directory):
        return []
    try:
        return [
            os.path.join(directory, name)
            for name in os.listdir(directory)
            if name.lower().endswith(".json") and name[:-5].lower() == tier.lower()
        ]
    except OSError:
        return []


def _read_json(path: str) -> dict | None:
    try:
        with open(path, encoding="utf-8-sig") as fh:
            data = json.load(fh)
        return data if isinstance(data, dict) else None
    except (OSError, ValueError):
        return None


def _has_key(mapping: object, tier: str) -> bool:
    return isinstance(mapping, dict) and any(k.lower() == tier.lower() for k in mapping)


def _remove_key(mapping: object, tier: str) -> bool:
    if not isinstance(mapping, dict):
        return False
    keys = [k for k in mapping if k.lower() == tier.lower()]
    for k in keys:
        del mapping[k]
    return bool(keys)


def _has_registration(root: str, tier: str) -> bool:
    root_cfg = _read_json(os.path.join(root, "launcherDownloadConfig.json"))
    if _has_key((root_cfg or {}).get("bundles"), tier):
        return True
    dl_cfg = _read_json(os.path.join(root, "launcherDownload", "launcherDownloadConfig.json"))
    if _has_key((dl_cfg or {}).get("packStates"), tier) or _has_key((dl_cfg or {}).get("bundleStates"), tier):
        return True
    return bool(_find_markers(root, tier))


def plan_for(options: ManagerOptions, region: Region, tier: str) -> RemovalPlan:
    plan = RemovalPlan(region=region, tier=tier.lower() if tier.lower() in TIERS else "")
    if not plan.tier:
        plan.error = "无效的画质档位，只支持 UHD、HD、SD。"
        return plan
    try:
        client_dir = resolve_client_dir(options, region)
        plan.client_dir = client_dir
        if not client_dir or not os.path.isdir(client_dir):
            plan.error = "客户端文件夹不存在：" + client_dir
            return plan
        root = _full(client_dir)
        upper = plan.tier.upper()
        content_dir = os.path.join(root, "Client", "Content", upper)
        plan.has_game_content = os.path.isdir(content_dir)
        _add_dir(plan, content_dir, "游戏资源", False)
        saved_root = os.path.join(root, "Client", "Saved", "Resources")
        if os.path.isdir(saved_root):
            _scan_saved_resources(plan, saved_root, plan.tier)
        _add_dir(plan, os.path.join(root, "launcherDownload", plan.tier), "预下载缓存", True)
        plan.has_registration = _has_registration(root, plan.tier)
        return plan
    except OSError as exc:
        plan.error = str(exc)
        return plan


def _delete_file(path: str) -> None:
    try:
        os.chmod(path, os.stat(path).st_mode | stat.S_IWRITE)
    except OSError:
        pass
    os.remove(path)


def _delete_tree(path: str) -> None:
    if _is_link(path):
        try:
            os.rmdir(path)
        except OSError:
            _delete_file(path)
        return
    for name in os.listdir(path):
        child = os.path.join(path, name)
        if _is_link(child):
            try:
                os.rmdir(child)
            except OSError:
                _delete_file(child)
        elif os.path.isdir(child):
            _delete_tree(child)
        else:
            _delete_file(child)
    os.rmdir(path)


def _write_json(path: str, data: dict) -> None:
    tmp = path + ".wuwa-delete.tmp"
    with open(tmp, "w", encoding="utf-8") as fh:
        json.dump(data, fh, ensure_ascii=False, separators=(",", ":"))
    os.replace(tmp, path)


def execute(plan: RemovalPlan, dry_run: bool = False) -> RemovalResult:
    result = RemovalResult()
    if not plan.scanned or plan.error:
        result.errors.append(plan.error or "未生成删除计划。")
        return result
    if not os.path.isdir(plan.client_dir):
        result.errors.append("客户端文件夹不存在：" + plan.client_dir)
        return result
    root = _full(plan.client_dir)
    for item in plan.items:
        try:
            full = _full(item.path)
        except OSError as exc:
            result.errors.append("无法解析路径 " + item.path + "：" + str(exc))
            continue
        if not _within(root, full):
            result.errors.append("拒绝删除客户端目录之外的路径：" + full)
            continue
        if dry_run:
            result.removed_entries += 1
            result.removed_bytes += item.bytes
            result.removed_files += item.files
            continue
        try:
            if item.is_dir:
                if not os.path.isdir(full):
                    continue
                _delete_tree(full)
            else:
                if not os.path.isfile(full):
                    continue
                _delete_file(full)
            result.removed_entries += 1
            result.removed_bytes += item.bytes
            result.removed_files += item.files
        except OSError as exc:
            rel = os.path.relpath(full, root)
            result.errors.append(rel + "：" + str(exc))

    if not result.errors and not dry_run:
        try:
            changed = False
            root_cfg_file = os.path.join(root, "launcherDownloadConfig.json")
            root_cfg = _read_json(root_cfg_file)
            if root_cfg is not None and _remove_key(root_cfg.get("bundles"), plan.tier):
                _write_json(root_cfg_file, root_cfg)
                changed = True
            dl_cfg_file = os.path.join(root, "launcherDownload", "launcherDownloadConfig.json")
            dl_cfg = _read_json(dl_cfg_file)
            if dl_cfg is not None:
                c1 = _remove_key(dl_cfg.get("packStates"), plan.tier)
                c2 = _remove_key(dl_cfg.get("bundleStates"), plan.tier)
                if c1 or c2:
                    _write_json(dl_cfg_file, dl_cfg)
                    changed = True
            for marker in _find_markers(root, plan.tier):
                try:
                    os.remove(marker)
                    changed = True
                except OSError:
                    pass
            result.config_updated = changed
        except OSError as exc:
            result.errors.append("清除版本登记失败：" + str(exc))
    elif result.errors and plan.has_registration:
        result.errors.append("存在未删除项，已保留 launcherDownloadConfig 中的档位登记；解除占用后可重试。")
    return result


def format_bytes(value: int) -> str:
    num = float(value or 0)
    for unit in ("B", "KB", "MB", "GB", "TB"):
        if num < 1024 or unit == "TB":
            return "{:.0f} {}".format(num, unit) if unit in ("B", "KB") else "{:.1f} {}".format(num, unit)
        num /= 1024
    return "0 B"
