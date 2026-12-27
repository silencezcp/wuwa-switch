"""官方预下载缓存的增量应用（移植自 IncrementalApply.cs）。

完整校验每个缓存文件后，用官方 hpatchz.exe 应用 .krpdiff 差分组，
再把完整文件与差分输出逐项校验并替换到游戏目录；支持中断续做与缓存清理。
"""

from __future__ import annotations

import datetime as dt
import hashlib
import json
import os
import shutil
import subprocess
import threading
import time
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field

from .core import ManagerOptions
from .gameupdate import (
    USER_AGENT,
    bundle_packs,
    local_bundle_version,
    official_predownload_root,
    read_channel,
    resolve_client_dir,
)
from .predownload import (
    PackInfo,
    fetch_index,
    http_bytes,
    infer_patch_source,
    join_url,
    normalize_dest,
    parse_index_full,
)
from .region import Region, region_key

BLOCKED_PROCESSES = {
    "client-win64-shipping", "wuthering waves", "launcher",
    "krllauncher", "krllauncherupdater", "krinstallexternal",
}


def md5_file(path: str) -> str:
    md5 = hashlib.md5()
    with open(path, "rb") as fh:
        while True:
            chunk = fh.read(1024 * 1024)
            if not chunk:
                break
            md5.update(chunk)
    return md5.hexdigest().lower()


def format_bytes(value: int) -> str:
    num = float(value or 0)
    for unit in ("B", "KB", "MB", "GB", "TB"):
        if num < 1024 or unit == "TB":
            return "{:.0f} {}".format(num, unit) if unit in ("B", "KB") else "{:.2f} {}".format(num, unit)
        num /= 1024
    return "0 B"


@dataclass
class ApplyFileEntry:
    dest: str
    md5: str
    size: int
    from_folder: str = ""

    @property
    def is_diff(self) -> bool:
        return self.dest.lower().endswith((".krpdiff", ".krdiff"))


@dataclass
class ApplyGroup:
    diff: str
    src_files: list[ApplyFileEntry] = field(default_factory=list)
    dst_files: list[ApplyFileEntry] = field(default_factory=list)


@dataclass
class ApplyManifest:
    resources: list[ApplyFileEntry] = field(default_factory=list)
    groups: list[ApplyGroup] = field(default_factory=list)
    delete_files: list[str] = field(default_factory=list)
    apply_types: list[str] = field(default_factory=list)
    total_bytes: int = 0

    @staticmethod
    def parse(text: str) -> ApplyManifest:
        try:
            root = json.loads(text)
        except ValueError as exc:
            raise RuntimeError("增量清单无法解析：" + str(exc)) from exc
        if not isinstance(root, dict):
            raise RuntimeError("增量清单根节点不是对象。")
        manifest = ApplyManifest()

        def read_file(obj) -> ApplyFileEntry | None:
            if not isinstance(obj, dict):
                return None
            dest = str(obj.get("dest") or "")
            md5 = str(obj.get("md5") or "")
            try:
                size = int(obj.get("size") or 0)
            except (TypeError, ValueError):
                size = 0
            if not dest or not md5 or size <= 0:
                return None
            try:
                dest = normalize_dest(dest)
            except RuntimeError:
                return None
            return ApplyFileEntry(dest, md5.lower(), size, str(obj.get("fromFolder") or ""))

        def read_list(obj, key: str) -> list[ApplyFileEntry]:
            value = obj.get(key) if isinstance(obj, dict) else None
            out: list[ApplyFileEntry] = []
            if isinstance(value, list):
                for item in value:
                    entry = read_file(item)
                    if entry is not None:
                        out.append(entry)
            return out

        for item in root.get("resource") or []:
            entry = read_file(item)
            if entry is not None:
                manifest.resources.append(entry)
                manifest.total_bytes += entry.size
        if not manifest.resources:
            raise RuntimeError("增量清单中没有 resource 条目。")

        for item in root.get("groupInfos") or []:
            if not isinstance(item, dict):
                continue
            diff = str(item.get("dest") or "")
            if not diff:
                continue
            group = ApplyGroup(diff, read_list(item, "srcFiles"), read_list(item, "dstFiles"))
            if not group.dst_files:
                continue
            manifest.groups.append(group)

        for item in root.get("deleteFiles") or []:
            if not isinstance(item, str) or not item:
                continue
            try:
                manifest.delete_files.append(normalize_dest(item))
            except RuntimeError:
                pass
        for item in root.get("applyTypes") or []:
            if isinstance(item, str) and item:
                manifest.apply_types.append(item)
        return manifest


@dataclass
class ApplyPackPlan:
    name: str
    version: str
    from_version: str
    client_dir: str
    cache_dir: str
    staging_dir: str
    cdn_url: str = ""
    patch_base_url: str = ""
    hpatchz_path: str = ""
    manifest: ApplyManifest | None = None
    full_files: list[ApplyFileEntry] = field(default_factory=list)
    groups: list[ApplyGroup] = field(default_factory=list)
    missing: list[str] = field(default_factory=list)
    official_open: bool = False
    warning: str = ""
    total_bytes: int = 0

    @property
    def state_path(self) -> str:
        return os.path.join(self.cache_dir, "wuwa-switch-apply-state.json")

    @property
    def done_path(self) -> str:
        return os.path.join(self.cache_dir, "wuwa-switch-apply.json")

    def output_dir(self, dest: str) -> str:
        return os.path.join(self.staging_dir, "files", *dest.split("/"))

    def migration_targets(self) -> list[ApplyFileEntry]:
        targets = list(self.full_files)
        seen = {f.dest.lower() for f in self.full_files}
        for group in self.groups:
            for file in group.dst_files:
                if file.dest.lower() not in seen:
                    seen.add(file.dest.lower())
                    targets.append(file)
        return targets

    def apply_work_bytes(self) -> int:
        bytes_ = sum(f.size for f in self.migration_targets())
        for group in self.groups:
            bytes_ += sum(f.size for f in group.src_files) + sum(f.size for f in group.dst_files)
        return bytes_

    def apply_step_count(self) -> int:
        return len(self.groups) + len(self.migration_targets())

    def cache_path(self, file: ApplyFileEntry | str) -> str:
        dest = file.dest if isinstance(file, ApplyFileEntry) else file
        return os.path.join(self.cache_dir, *normalize_dest(dest).split("/"))

    def game_path(self, dest: str) -> str:
        normalized = normalize_dest(dest)
        path = os.path.abspath(os.path.join(self.client_dir, *normalized.split("/")))
        root = self.client_dir.rstrip("\\/") + os.sep
        if not path.lower().startswith(root.lower()):
            raise RuntimeError("清单路径越出游戏目录：" + dest)
        return path

    def resource_url(self, file: ApplyFileEntry) -> str:
        base = (self.cdn_url + file.from_folder.rstrip("/") + "/") if file.from_folder else self.patch_base_url
        return base.rstrip("/") + "/" + file.dest


@dataclass
class ApplyPackResult:
    patched_groups: int = 0
    fallback_files: int = 0
    migrated: int = 0
    deleted: int = 0
    failed: int = 0
    errors: list[str] = field(default_factory=list)


@dataclass
class CacheCleanupResult:
    deleted_files: int = 0
    freed_bytes: int = 0
    failed_files: int = 0
    errors: list[str] = field(default_factory=list)


def normal_tier(tier: str) -> str:
    value = (tier or "").strip().lower()
    return value if value in ("uhd", "hd", "sd", "common") else "uhd"


def applied_packs_path(client_dir: str, tier: str) -> str:
    return os.path.join(client_dir, "wuwa-switch-applied-" + normal_tier(tier) + ".json")


def applied_packs(client_dir: str, tier: str, version: str) -> set[str]:
    try:
        with open(applied_packs_path(client_dir, tier), encoding="utf-8") as fh:
            root = json.load(fh)
        if str(root.get("version") or "").lower() != str(version).lower():
            return set()
        return {str(p).lower() for p in (root.get("packs") or []) if isinstance(p, str) and p}
    except (OSError, ValueError, AttributeError):
        return set()


def record_applied_pack(client_dir: str, tier: str, pack: str, version: str) -> None:
    name = (pack or "").strip().lower()
    if not name:
        return
    names = applied_packs(client_dir, tier, version)
    names.add(name)
    path = applied_packs_path(client_dir, tier)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as fh:
        json.dump({"version": version or "", "packs": sorted(names)}, fh)
    os.replace(tmp, path)


def clear_applied_packs(client_dir: str, tier: str) -> None:
    try:
        os.remove(applied_packs_path(client_dir, tier))
    except OSError:
        pass


def mark_predownload_complete(client_dir: str, tier: str, target_version: str) -> bool:
    """按官方字段标记 launcherDownloadConfig.json 的预下载完成状态（含 UHD 视频包键）。"""
    from .predownload import mark_predownload_complete as _mark

    return _mark(client_dir, normal_tier(tier), target_version)


def find_hpatchz(launcher_dir: str) -> str:
    """优先使用随工具附带的 hpatchz.exe，其次在官方启动器目录中查找。"""
    base = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    for candidate in (os.path.join(base, "hpatchz.exe"), os.path.join(base, "tools", "hpatchz.exe"),
                      os.path.join(os.getcwd(), "hpatchz.exe")):
        if os.path.isfile(candidate):
            return candidate
    if launcher_dir and os.path.isdir(launcher_dir):
        for root, _dirs, files in os.walk(launcher_dir):
            for name in files:
                if name.lower() == "hpatchz.exe":
                    return os.path.join(root, name)
    return ""


def _recover_cached_urls(plan: ApplyPackPlan) -> None:
    file = os.path.join(plan.cache_dir, "wuwa-switch-plan.json")
    try:
        with open(file, encoding="utf-8") as fh:
            root = json.load(fh)
        plan.cdn_url = str(root.get("cdnUrl") or "")
        for entry in root.get("files") or []:
            if not isinstance(entry, dict):
                continue
            url = str(entry.get("url") or "")
            dest = str(entry.get("dest") or "").replace("\\", "/")
            if url and dest and url.lower().endswith(dest.lower()):
                plan.patch_base_url = url[:len(url) - len(dest)]
                break
    except (OSError, ValueError, AttributeError):
        pass
    if not plan.patch_base_url:
        plan.patch_base_url = plan.cdn_url


def _fill_apply_plan(plan: ApplyPackPlan) -> None:
    manifest = plan.manifest
    if manifest is None:
        return
    full_dests: set[str] = set()
    for file in manifest.resources:
        if file.is_diff:
            continue
        full_dests.add(file.dest.lower())
        plan.full_files.append(file)
        plan.total_bytes += file.size
        local = plan.cache_path(file)
        if not os.path.isfile(local):
            plan.missing.append(file.dest + "（缺失）")
        elif os.path.getsize(local) != file.size:
            plan.missing.append(file.dest + "（大小不符）")
        else:
            try:
                if md5_file(local) != file.md5.lower():
                    plan.missing.append(file.dest + "（MD5 不符）")
            except OSError:
                plan.missing.append(file.dest + "（无法校验）")
    by_dest = {f.dest.lower(): f for f in manifest.resources}
    for group in plan.groups:
        diff = by_dest.get(group.diff.lower())
        if diff is None:
            plan.missing.append(group.diff + "（清单缺差分条目）")
        else:
            local = plan.cache_path(diff)
            if not os.path.isfile(local):
                plan.missing.append(group.diff + "（缺失）")
            elif os.path.getsize(local) != diff.size:
                plan.missing.append(group.diff + "（大小不符）")
            else:
                try:
                    if md5_file(local) != diff.md5.lower():
                        plan.missing.append(group.diff + "（MD5 不符）")
                except OSError:
                    plan.missing.append(group.diff + "（无法校验）")
        group.dst_files = [f for f in group.dst_files if f.dest.lower() not in full_dests]
    if plan.groups and not plan.hpatchz_path:
        plan.warning = "未找到官方 hpatchz.exe，差分组将回退为下载完整文件。"
    elif not plan.official_open:
        plan.warning = "官方正式版本尚未切到 " + plan.version + "，请在维护结束后再应用。"


def build_pack(index_cdn: str, live_packs: dict[str, PackInfo], predownload_packs: dict[str, PackInfo],
               name: str, client_dir: str, from_version: str, hpatchz_path: str,
               fetch_bytes=None, progress=None) -> ApplyPackPlan:
    name = (name or "").strip().lower()
    pack = predownload_packs.get(name)
    if pack is None:
        raise RuntimeError("官方预下载配置中没有 " + name.upper() + " 分包。")
    if not pack.version:
        raise RuntimeError(name + " 分包缺少目标版本。")
    if not from_version:
        raise RuntimeError("无法确定 " + name + " 的增量起点版本。")
    patch = pack.find_patch(from_version)
    if patch is None:
        raise RuntimeError("官方没有提供 {} → {} 的 {} 增量补丁。".format(from_version, pack.version, name.upper()))
    cache_dir = os.path.abspath(os.path.join(official_predownload_root(client_dir), name, pack.version))
    live = live_packs.get(name)
    plan = ApplyPackPlan(
        name=name, version=pack.version, from_version=from_version,
        client_dir=os.path.abspath(client_dir), cache_dir=cache_dir,
        staging_dir=os.path.join(cache_dir, "wuwa-switch-staging"),
        cdn_url=index_cdn, patch_base_url=join_url(index_cdn, patch.base_url),
        hpatchz_path=hpatchz_path or "",
        official_open=live is not None and live.version.lower() == pack.version.lower(),
    )
    local_manifest = os.path.join(cache_dir, "gameResources.json")
    raw = None
    if os.path.isfile(local_manifest):
        try:
            cached = open(local_manifest, "rb").read()
            if not patch.index_file_md5 or hashlib.md5(cached).hexdigest().lower() == patch.index_file_md5.lower():
                raw = cached
        except OSError:
            pass
    if raw is None:
        url = join_url(index_cdn, patch.index_file)
        if progress:
            progress("正在读取" + name.upper() + "增量清单…")
        raw = fetch_bytes(url) if fetch_bytes else http_bytes(url)
        if not raw:
            raise RuntimeError("增量清单为空：" + url)
        if patch.index_file_md5 and hashlib.md5(raw).hexdigest().lower() != patch.index_file_md5.lower():
            raise RuntimeError("增量清单 MD5 与官方 index 不一致：" + url)
    plan.manifest = ApplyManifest.parse(raw.decode("utf-8"))
    plan.groups = plan.manifest.groups
    _fill_apply_plan(plan)
    return plan


def build_local_pack(client_dir: str, name: str, version: str, from_version: str, hpatchz_path: str) -> ApplyPackPlan | None:
    name, version = (name or "").strip().lower(), (version or "").strip()
    if not name or not version:
        return None
    cache_dir = os.path.abspath(os.path.join(official_predownload_root(client_dir), name, version))
    manifest_path = os.path.join(cache_dir, "gameResources.json")
    if not os.path.isfile(manifest_path):
        return None
    try:
        with open(manifest_path, encoding="utf-8") as fh:
            manifest = ApplyManifest.parse(fh.read())
    except (OSError, ValueError, RuntimeError):
        return None
    plan = ApplyPackPlan(
        name=name, version=version, from_version=from_version or "",
        client_dir=os.path.abspath(client_dir), cache_dir=cache_dir,
        staging_dir=os.path.join(cache_dir, "wuwa-switch-staging"),
        hpatchz_path=hpatchz_path or "", official_open=True, manifest=manifest,
        groups=manifest.groups,
    )
    _recover_cached_urls(plan)
    _fill_apply_plan(plan)
    return plan


def blocking_processes() -> list[str]:
    import psutil

    found: list[str] = []
    self_pid = os.getpid()
    try:
        for proc in psutil.process_iter(["pid", "name"]):
            info = proc.info
            if info.get("pid") == self_pid:
                continue
            name = str(info.get("name") or "")
            stem = os.path.splitext(name)[0]
            low = stem.lower()
            if low in BLOCKED_PROCESSES or "kuro" in low or "launcher" in low:
                if stem not in found:
                    found.append(stem)
    except Exception:  # noqa: BLE001 - 进程枚举失败时跳过冲突检查
        pass
    return found


def _group_work_bytes(group: ApplyGroup) -> int:
    return sum(f.size for f in group.src_files) + sum(f.size for f in group.dst_files)


def _file_matches(path: str, file: ApplyFileEntry) -> bool:
    try:
        return os.path.isfile(path) and os.path.getsize(path) == file.size and md5_file(path) == file.md5.lower()
    except OSError:
        return False


def _read_state(plan: ApplyPackPlan) -> dict:
    try:
        if os.path.isfile(plan.state_path):
            with open(plan.state_path, encoding="utf-8") as fh:
                state = json.load(fh)
            if isinstance(state, dict) and str(state.get("version") or "").lower() == plan.version.lower():
                return state
    except (OSError, ValueError):
        pass
    return {}


def _save_state(plan: ApplyPackPlan, groups: set[str], dests: set[str]) -> None:
    try:
        os.makedirs(plan.cache_dir, exist_ok=True)
        state = {
            "schema": "wuwa-switch-apply-state", "pack": plan.name, "version": plan.version,
            "fromVersion": plan.from_version, "completedGroups": sorted(groups), "completedDests": sorted(dests),
            "updatedAt": dt.datetime.now().astimezone().isoformat(timespec="seconds"),
        }
        tmp = plan.state_path + ".tmp"
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(state, fh, ensure_ascii=False)
        os.replace(tmp, plan.state_path)
    except OSError:
        pass


def _link_or_copy(source: str, dest: str) -> None:
    if os.path.exists(dest):
        os.remove(dest)
    try:
        os.link(source, dest)
        return
    except OSError:
        pass
    shutil.copy2(source, dest)


def _download_full(plan: ApplyPackPlan, file: ApplyFileEntry, output: str, log=None, progress=None) -> bool:
    try:
        os.makedirs(os.path.dirname(output), exist_ok=True)
        if log:
            log("    回退下载完整文件 " + file.dest)
        req = urllib.request.Request(plan.resource_url(file), headers={"Accept": "*/*", "User-Agent": USER_AGENT})
        tmp = output + ".temp"
        md5 = hashlib.md5()
        done = 0
        with urllib.request.urlopen(req, timeout=60) as resp, open(tmp, "wb") as fh:
            while True:
                chunk = resp.read(256 * 1024)
                if not chunk:
                    break
                fh.write(chunk)
                md5.update(chunk)
                done += len(chunk)
                if progress:
                    progress(done, file.size)
        if done != file.size or md5.hexdigest().lower() != file.md5.lower():
            raise RuntimeError("回退下载校验失败：" + file.dest)
        os.replace(tmp, output)
        return _file_matches(output, file)
    except Exception as exc:  # noqa: BLE001 - 逐文件回退记录失败
        if log:
            log("    回退下载失败：" + str(exc))
        try:
            if os.path.isfile(output + ".temp"):
                os.remove(output + ".temp")
        except OSError:
            pass
        return False


def _try_patch_group(plan: ApplyPackPlan, group: ApplyGroup, log=None, progress=None) -> bool:
    staging = plan.staging_dir
    old_dir = os.path.join(staging, "olddir")
    out_dir = os.path.join(staging, "outdir")
    src_bytes = sum(f.size for f in group.src_files)
    dst_bytes = sum(f.size for f in group.dst_files)
    group_work = src_bytes + dst_bytes
    stop = threading.Event()

    def report_produced(produced: int) -> None:
        if progress:
            progress(min(group_work, src_bytes + min(dst_bytes, max(0, produced))))

    def monitor() -> None:
        while not stop.is_set():
            produced = 0
            if os.path.isdir(out_dir):
                for root, _dirs, files in os.walk(out_dir):
                    for name in files:
                        try:
                            produced += os.path.getsize(os.path.join(root, name))
                        except OSError:
                            pass
            report_produced(produced)
            stop.wait(0.26)

    thread = None
    try:
        for directory in (old_dir, out_dir):
            if os.path.isdir(directory):
                shutil.rmtree(directory, ignore_errors=True)
            os.makedirs(directory, exist_ok=True)
        for src in group.src_files:
            live = plan.game_path(src.dest)
            if not os.path.isfile(live) or os.path.getsize(live) != src.size:
                if log:
                    log("    源文件缺失或大小不符，跳过差分：" + src.dest)
                return False
            copy = os.path.join(old_dir, *normalize_dest(src.dest).split("/"))
            os.makedirs(os.path.dirname(copy), exist_ok=True)
            _link_or_copy(live, copy)
        report_produced(0)
        diff_path = plan.cache_path(group.diff)
        if not os.path.isfile(diff_path):
            return False
        if progress:
            thread = threading.Thread(target=monitor, daemon=True)
            thread.start()
        cmd = [plan.hpatchz_path, "-f", old_dir.rstrip("\\/") + "/", diff_path, out_dir.rstrip("\\/") + "/"]
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=3600)
        if proc.returncode != 0:
            if log:
                log("    hpatchz 失败({})：{}".format(proc.returncode, (proc.stderr + " " + proc.stdout).strip()))
            return False
        stop.set()
        if thread is not None:
            thread.join(0.9)
        for file in group.dst_files:
            produced = os.path.join(out_dir, *normalize_dest(file.dest).split("/"))
            if not _file_matches(produced, file):
                return False
            staged = plan.output_dir(file.dest)
            os.makedirs(os.path.dirname(staged), exist_ok=True)
            if os.path.exists(staged):
                os.remove(staged)
            os.replace(produced, staged)
        if progress:
            progress(group_work)
        return True
    except Exception as exc:  # noqa: BLE001 - 差分组失败时由调用方回退完整文件
        if log:
            log("    差分应用异常：" + str(exc))
        return False
    finally:
        stop.set()
        if thread is not None:
            thread.join(0.9)
        shutil.rmtree(old_dir, ignore_errors=True)
        shutil.rmtree(out_dir, ignore_errors=True)


def _commit_file(plan: ApplyPackPlan, source: str, file: ApplyFileEntry, progress=None) -> None:
    target = plan.game_path(file.dest)
    os.makedirs(os.path.dirname(target), exist_ok=True)
    tmp = target + ".wuwa-apply.tmp"
    copied = 0
    md5 = hashlib.md5()
    try:
        with open(source, "rb") as src, open(tmp, "wb") as dst:
            while True:
                chunk = src.read(1024 * 1024)
                if not chunk:
                    break
                dst.write(chunk)
                md5.update(chunk)
                copied += len(chunk)
                if progress and copied % (4 * 1024 * 1024) < 1024 * 1024:
                    progress(copied)
    except Exception:
        try:
            if os.path.isfile(tmp):
                os.remove(tmp)
        except OSError:
            pass
        raise
    if copied != file.size or md5.hexdigest().lower() != file.md5.lower():
        try:
            os.remove(tmp)
        except OSError:
            pass
        raise RuntimeError("临时文件校验失败：" + file.dest)
    os.replace(tmp, target)


def register_bundle_version(client_dir: str, pack_name: str, version: str) -> None:
    file = os.path.join(client_dir, "launcherDownloadConfig.json")
    if not os.path.isfile(file):
        return
    try:
        with open(file, encoding="utf-8") as fh:
            root = json.load(fh)
        bundles = root.get("bundles")
        if not isinstance(bundles, dict):
            return
        for bundle in bundles.values():
            if not isinstance(bundle, dict):
                continue
            packs = bundle.get("resourcePacks")
            if isinstance(packs, list) and any(str(p).lower() == pack_name.lower() for p in packs):
                bundle["version"] = version
        tmp = file + ".wuwa-apply.tmp"
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(root, fh, ensure_ascii=False, separators=(",", ":"))
        os.replace(tmp, file)
    except (OSError, ValueError, AttributeError):
        pass


def apply(plan: ApplyPackPlan, dry_run: bool = False, log=None, progress=None,
          register_version: bool = True) -> ApplyPackResult:
    result = ApplyPackResult()
    if dry_run:
        if log:
            log("  [dry-run] {} {} → {}；完整文件 {}，差分组 {}，待删 {}，共 {}".format(
                plan.name, plan.from_version, plan.version, len(plan.full_files), len(plan.groups),
                len(plan.manifest.delete_files) if plan.manifest else 0, format_bytes(plan.total_bytes)))
            for item in plan.missing[:8]:
                log("    缓存未就绪: " + item)
        return result
    if plan.missing:
        raise RuntimeError("预下载缓存未通过校验（{} 项），请先完成预下载：{}".format(len(plan.missing), plan.missing[0]))
    state = _read_state(plan)
    done_groups = {str(x).lower() for x in (state.get("completedGroups") or [])}
    done_dests = {str(x).lower() for x in (state.get("completedDests") or [])}
    os.makedirs(os.path.join(plan.staging_dir, "files"), exist_ok=True)

    targets = plan.migration_targets()
    total_work = plan.apply_work_bytes() or 1
    total_steps = plan.apply_step_count() or 1
    done_work = sum(_group_work_bytes(g) for g in plan.groups if g.diff.lower() in done_groups)
    done_steps = sum(1 for g in plan.groups if g.diff.lower() in done_groups)
    done_work += sum(f.size for f in targets if f.dest.lower() in done_dests)
    done_steps += sum(1 for f in targets if f.dest.lower() in done_dests)
    done_work, done_steps = min(done_work, total_work), min(done_steps, total_steps)

    def emit(work: int, steps: int) -> None:
        if progress:
            try:
                progress(min(total_work, max(0, work)), total_work, min(total_steps, max(0, steps)), total_steps)
            except Exception:  # noqa: BLE001 - 进度回调不应中断应用
                pass

    emit(done_work, done_steps)

    for group in plan.groups:
        if group.diff.lower() in done_groups:
            continue
        if log:
            log("  应用差分组 {}（{} 个输出）".format(group.diff, len(group.dst_files)))
        group_base, group_work = done_work, _group_work_bytes(group)
        src_bytes = sum(f.size for f in group.src_files)
        dst_bytes = sum(f.size for f in group.dst_files)

        def group_partial(value: int, gb=group_base, gw=group_work) -> None:
            emit(gb + min(gw, max(0, value)), done_steps)

        patched = False
        if plan.hpatchz_path and os.path.isfile(plan.hpatchz_path):
            patched = _try_patch_group(plan, group, log, group_partial)
        if not patched:
            handled = 0
            for file in group.dst_files:
                output = plan.output_dir(file.dest)
                if _file_matches(output, file):
                    handled += file.size
                    group_partial(src_bytes + min(dst_bytes, handled))
                    continue
                file_base = handled

                def fallback_progress(done_bytes: int, _total: int, fb=file_base) -> None:
                    group_partial(src_bytes + min(dst_bytes, fb + done_bytes))

                if _download_full(plan, file, output, log, fallback_progress):
                    result.fallback_files += 1
                    handled += file.size
                    group_partial(src_bytes + min(dst_bytes, handled))
                else:
                    result.failed += 1
                    result.errors.append(file.dest + "：完整文件下载失败")
        group_ok = True
        for file in group.dst_files:
            if not _file_matches(plan.output_dir(file.dest), file):
                group_ok = False
                result.errors.append(file.dest + "：输出校验失败")
        if not group_ok:
            result.failed += 1
            _save_state(plan, done_groups, done_dests)
            return result
        done_groups.add(group.diff.lower())
        _save_state(plan, done_groups, done_dests)
        done_work = min(total_work, group_base + group_work)
        done_steps += 1
        emit(done_work, done_steps)

    group_output_dests = {f.dest.lower() for g in plan.groups for f in g.dst_files}
    pending_saves = 0
    last_save = 0.0
    for file in targets:
        if file.dest.lower() in done_dests:
            continue
        source = plan.output_dir(file.dest) if file.dest.lower() in group_output_dests else plan.cache_path(file)
        if not os.path.isfile(source):
            result.failed += 1
            result.errors.append(file.dest + "：迁移前校验失败")
            continue
        target_base = done_work

        def copy_progress(copied: int, tb=target_base) -> None:
            emit(tb + min(file.size, max(0, copied)), done_steps)

        try:
            _commit_file(plan, source, file, copy_progress)
            result.migrated += 1
            done_dests.add(file.dest.lower())
            done_work = min(total_work, target_base + file.size)
            done_steps += 1
            emit(done_work, done_steps)
            pending_saves += 1
            now = time.monotonic()
            if pending_saves >= 20 or (last_save and now - last_save >= 2.0):
                _save_state(plan, done_groups, done_dests)
                pending_saves, last_save = 0, now
        except Exception as exc:  # noqa: BLE001 - 单文件失败继续统计
            result.failed += 1
            result.errors.append(file.dest + "：" + str(exc))
    _save_state(plan, done_groups, done_dests)
    if result.failed > 0:
        return result

    for dest in (plan.manifest.delete_files if plan.manifest else []):
        try:
            path = plan.game_path(dest)
            if os.path.isfile(path):
                os.remove(path)
                result.deleted += 1
        except OSError as exc:
            result.errors.append("删除 " + dest + "：" + str(exc))
    if register_version:
        try:
            register_bundle_version(plan.client_dir, plan.name, plan.version)
        except Exception as exc:  # noqa: BLE001
            result.errors.append("登记版本失败：" + str(exc))
            result.failed += 1
    try:
        with open(plan.done_path, "w", encoding="utf-8") as fh:
            json.dump({
                "schema": "wuwa-switch-apply", "pack": plan.name, "version": plan.version,
                "fromVersion": plan.from_version, "migrated": result.migrated, "deleted": result.deleted,
                "finishedAt": dt.datetime.now().astimezone().isoformat(timespec="seconds"),
            }, fh, ensure_ascii=False)
    except OSError:
        pass
    return result


def _delete_tree(dir_path: str, result: CacheCleanupResult) -> None:
    try:
        entries = os.listdir(dir_path)
    except OSError as exc:
        result.failed_files += 1
        result.errors.append(dir_path + "：" + str(exc))
        return
    for name in entries:
        path = os.path.join(dir_path, name)
        try:
            if os.path.islink(path) or os.path.isfile(path):
                try:
                    size = os.path.getsize(path)
                except OSError:
                    size = 0
                os.remove(path)
                result.deleted_files += 1
                result.freed_bytes += size
            elif os.path.isdir(path):
                _delete_tree(path, result)
                if not os.listdir(path):
                    os.rmdir(path)
        except OSError as exc:
            result.failed_files += 1
            result.errors.append(path + "：" + str(exc))


def cleanup_downloaded_cache(plan: ApplyPackPlan, log=None) -> CacheCleanupResult:
    result = CacheCleanupResult()
    if plan is None:
        return result
    try:
        client_dir = os.path.abspath(plan.client_dir).rstrip("\\/")
        cache_dir = os.path.abspath(plan.cache_dir).rstrip("\\/")
        if not cache_dir or os.path.normcase(cache_dir) == os.path.normcase(os.path.splitdrive(cache_dir)[0] + os.sep):
            return result
        if os.path.normcase(cache_dir) == os.path.normcase(client_dir) or \
                os.path.normcase(client_dir).startswith(os.path.normcase(cache_dir) + os.sep):
            return result
        if not os.path.isdir(cache_dir):
            return result
        markers = ("gameResources.json", "wuwa-switch-plan.json", "wuwa-switch-complete.json",
                   "wuwa-switch-apply-state.json", "wuwa-switch-apply.json")
        if not any(os.path.isfile(os.path.join(cache_dir, m)) for m in markers):
            return result
        if log:
            log("  清理已下载的缓存：" + cache_dir)
        _delete_tree(cache_dir, result)
        try:
            if os.path.isdir(cache_dir) and not os.listdir(cache_dir):
                os.rmdir(cache_dir)
            pack_dir = os.path.dirname(cache_dir)
            if os.path.isdir(pack_dir) and not os.listdir(pack_dir):
                os.rmdir(pack_dir)
        except OSError:
            pass
        return result
    except Exception as exc:  # noqa: BLE001
        result.failed_files += 1
        result.errors.append(str(exc))
        return result
