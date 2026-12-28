"""官方预下载：清单解析、增量计划、多线程下载与完成标记（移植自 ResourcePacks.cs / PredownloadUi.cs）。"""

from __future__ import annotations

import datetime as dt
import hashlib
import json
import os
import threading
import time
import urllib.request
from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import dataclass, field

from .core import ManagerOptions
from .gameupdate import (
    USER_AGENT,
    bundle_packs,
    decode_krapp,
    local_bundle_version,
    official_predownload_root,
    read_channel,
    resolve_client_dir,
)
from .region import Region
from .toolbox import DownloadControl, RateLimiter, ToolboxSettings

MAX_FILE_WORKERS = 8


@dataclass
class PackPatchInfo:
    version: str = ""
    index_file: str = ""
    index_file_md5: str = ""
    base_url: str = ""
    size: int = 0


@dataclass
class PackInfo:
    name: str = ""
    version: str = ""
    index_file: str = ""
    index_file_md5: str = ""
    base_url: str = ""
    patches: list[PackPatchInfo] = field(default_factory=list)

    def find_patch(self, from_version: str) -> PackPatchInfo | None:
        return next((p for p in self.patches if p.version.lower() == from_version.lower()), None)


@dataclass
class ManifestEntry:
    dest: str
    md5: str
    size: int
    from_folder: str = ""


@dataclass
class DownloadItem:
    entry: ManifestEntry
    url: str
    local_path: str
    reason: str


@dataclass
class ResourcePlan:
    region: Region
    tier: str
    version: str
    from_version: str
    root_dir: str
    client_dir: str
    cdn_url: str
    patch_index_md5: str = ""
    items: list[DownloadItem] = field(default_factory=list)
    total_bytes: int = 0
    file_count: int = 0
    warning: str = ""


@dataclass
class DownloadResult:
    downloaded: int = 0
    skipped: int = 0
    failed: int = 0
    bytes: int = 0
    errors: list[str] = field(default_factory=list)


def http_bytes(url: str, timeout: int = 30) -> bytes:
    req = urllib.request.Request(url, headers={"Accept": "*/*", "User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return resp.read()


def parse_index_full(text: str, url: str = "") -> tuple[str, dict[str, PackInfo], dict[str, PackInfo], bool]:
    """解析完整官方 index.json，返回 (cdn, packs, predownload_packs, switch)。"""
    root = json.loads(text)
    cdn = ""
    best = float("-inf")
    for node in root.get("cdnList") or []:
        if not isinstance(node, dict) or node.get("K1") != 1 or node.get("K2") != 1:
            continue
        link = str(node.get("url") or "")
        try:
            priority = float(node.get("P") or 0)
        except (TypeError, ValueError):
            priority = 0.0
        if link and priority > best:
            best, cdn = priority, link.rstrip("/") + "/"

    def packs_of(value) -> dict[str, PackInfo]:
        out: dict[str, PackInfo] = {}
        if not isinstance(value, dict):
            return out
        for name, obj in value.items():
            if not isinstance(obj, dict):
                continue
            info = PackInfo(
                name=str(name),
                version=str(obj.get("version") or ""),
                index_file=str(obj.get("indexFile") or ""),
                index_file_md5=str(obj.get("indexFileMd5") or ""),
                base_url=str(obj.get("baseUrl") or ""),
            )
            for patch in obj.get("patchConfig") or []:
                if not isinstance(patch, dict):
                    continue
                info.patches.append(PackPatchInfo(
                    version=str(patch.get("version") or ""),
                    index_file=str(patch.get("indexFile") or ""),
                    index_file_md5=str(patch.get("indexFileMd5") or ""),
                    base_url=str(patch.get("baseUrl") or ""),
                    size=int(patch.get("size") or 0),
                ))
            out[str(name).lower()] = info
        return out

    config = root.get("config") or {}
    switch = str(config.get("predownloadSwitch") if isinstance(config, dict) else root.get("predownloadSwitch") or "")
    pre = root.get("predownload") or {}
    pre_packs = packs_of(pre.get("resourcePacks")) if isinstance(pre, dict) else {}
    return cdn, packs_of(root.get("resourcePacks")), pre_packs, switch.strip().lower() in ("1", "true", "yes", "on")


def fetch_index(channel) -> tuple[str, dict[str, PackInfo], dict[str, PackInfo], bool]:
    last = ""
    for url in (channel.config_url, channel.backup_config_url):
        if not url:
            continue
        try:
            raw = http_bytes(url)
            try:
                text = raw.decode("utf-8")
            except UnicodeDecodeError:
                text = decode_krapp(raw)
            return parse_index_full(text, url)
        except Exception as exc:  # noqa: BLE001 - 尝试备用地址
            last = str(exc)
    raise RuntimeError("无法读取官方 index.json：" + last)


def join_url(prefix: str, relative: str) -> str:
    return prefix.rstrip("/") + "/" + relative.lstrip("/") if relative.lstrip("/") else prefix.rstrip("/")


def normalize_dest(dest: str) -> str:
    value = (dest or "").replace("\\", "/").strip()
    if not value or value.startswith("/") or ":" in value or "\0" in value:
        raise RuntimeError("清单路径非法：" + str(dest))
    if any(part in ("..", ".") for part in value.split("/")):
        raise RuntimeError("清单路径越界：" + str(dest))
    return value


def is_game_managed_video(dest: str) -> bool:
    return dest.lower().startswith("client/saved/resources/video/")


def parse_manifest(raw: bytes) -> list[ManifestEntry]:
    try:
        root = json.loads(raw.decode("utf-8"))
    except (ValueError, UnicodeDecodeError) as exc:
        raise RuntimeError("资源清单无法解析：" + str(exc)) from exc
    entries = []
    for item in root.get("resource") or []:
        if not isinstance(item, dict):
            continue
        dest = str(item.get("dest") or "")
        md5 = str(item.get("md5") or "")
        try:
            size = int(item.get("size") or 0)
        except (TypeError, ValueError):
            size = 0
        if dest and md5 and size > 0:
            entries.append(ManifestEntry(dest, md5, size, str(item.get("fromFolder") or "")))
    return entries


def infer_patch_source(client_dir: str, pack_name: str, pack: PackInfo) -> str:
    directory = os.path.join(client_dir, "launcherDownload", pack_name)
    if not os.path.isdir(directory):
        return ""
    try:
        versions = sorted(os.listdir(directory), reverse=True)
    except OSError:
        return ""
    for version in versions:
        if version.lower() == pack.version.lower() or pack.find_patch(version) is None:
            continue
        vdir = os.path.join(directory, version)
        if os.path.isfile(os.path.join(vdir, "gameResources.json")) or os.path.isfile(os.path.join(vdir, "OriginResource.json")):
            return version
    return ""


def build_pack_plan(index_cdn: str, predownload_packs: dict[str, PackInfo], region: Region,
                    pack_name: str, client_dir: str, progress=None) -> ResourcePlan:
    pack_name = pack_name.strip().lower()
    pack = predownload_packs.get(pack_name)
    if pack is None:
        raise RuntimeError("预下载配置中没有 " + pack_name.upper() + " 分包。")
    from_version = local_bundle_version(client_dir, pack_name) or infer_patch_source(client_dir, pack_name, pack)
    if not from_version:
        raise RuntimeError("无法确定当前 " + pack_name.upper() + " 版本，不能确定增量起点。")
    patch = pack.find_patch(from_version)
    if patch is None:
        raise RuntimeError("官方没有提供 {} → {} 的 {} 增量补丁。".format(from_version, pack.version, pack_name.upper()))
    root_dir = os.path.abspath(os.path.join(official_predownload_root(client_dir), pack_name, pack.version))
    plan = ResourcePlan(region, pack_name, pack.version, from_version, root_dir,
                        os.path.abspath(client_dir), index_cdn, patch.index_file_md5,
                        warning="官方同款预下载目录：<游戏目录>\\launcherDownload\\" + pack_name + "\\" + pack.version)
    if progress:
        progress("正在读取" + pack_name.upper() + "资源清单…")
    local_manifest = os.path.join(root_dir, "gameResources.json")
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
        raw = http_bytes(url)
        if patch.index_file_md5 and hashlib.md5(raw).hexdigest().lower() != patch.index_file_md5.lower():
            raise RuntimeError("清单 MD5 与官方 index 不一致：" + url)
    entries = parse_manifest(raw)
    base_url = join_url(index_cdn, patch.base_url)
    total = len(entries)
    for i, entry in enumerate(entries):
        if i % 12 == 0 or i + 1 == total:
            if progress:
                progress("正在校验本地缓存 {}/{} 项…".format(i + 1, total))
        normalized = normalize_dest(entry.dest)
        if is_game_managed_video(normalized):
            continue
        local = os.path.abspath(os.path.join(root_dir, *normalized.split("/")))
        prefix = root_dir.rstrip("\\/") + os.sep
        if not local.lower().startswith(prefix.lower()):
            raise RuntimeError("清单路径越出目标目录：" + entry.dest)
        url = join_url(index_cdn + entry.from_folder, normalized) if entry.from_folder else join_url(base_url, normalized)
        reason = ""
        if not os.path.isfile(local):
            reason = "缺失"
        elif os.path.getsize(local) != entry.size:
            reason = "大小不符"
        plan.file_count += 1
        if reason:
            plan.items.append(DownloadItem(entry, url, local, reason))
            plan.total_bytes += entry.size
    return plan


def is_allowed_install_dest(normalized: str, tier: str, version: str) -> bool:
    """正式安装计划只允许写入当前档位的 Client 子目录，防止跨档位/越界覆盖。"""
    if not normalized.lower().startswith("client/"):
        return False
    segments = normalized[len("client/"):].split("/")
    if len(segments) < 3:
        return False
    saved_resources = segments[0].lower() == "saved" and segments[1].lower() == "resources"
    if saved_resources and version and segments[2].lower() == version.lower():
        return True
    token = tier.upper()
    suffix_underscore, suffix_dash = "_" + token, "-" + token
    for i in range(len(segments) - 1):
        segment = segments[i]
        if segment.upper() == token:
            return True
        if saved_resources and i >= 2 and (segment.lower().endswith(suffix_underscore.lower())
                                           or segment.lower().endswith(suffix_dash.lower())):
            return True
    return False


def build_install_plan(index_cdn: str, live_packs: dict[str, PackInfo], region: Region, tier: str,
                       client_dir: str, force_md5: bool = True, progress=None,
                       manifest_fetch=None) -> ResourcePlan:
    """构建直接把官方正式资源包写入游戏目录的安装计划（更新窗口 Path B）。

    manifest_fetch 可选，签名为 (url, expected_md5) -> bytes，用于复用本地清单缓存。
    """
    tier = tier.strip().lower()
    pack = live_packs.get(tier)
    if pack is None:
        raise RuntimeError("官方 index.json 中没有 " + tier.upper() + " 分包。")
    client_dir = os.path.abspath(client_dir)
    plan = ResourcePlan(region, tier, pack.version, "", client_dir, client_dir, index_cdn,
                        warning="国际服非 HD 档为实验性档位" if region is Region.GLOBAL and tier != "hd" else "")
    url = join_url(index_cdn, pack.index_file)
    if progress:
        progress("正在读取官方 {} 正式资源清单…".format(tier.upper()))
    if manifest_fetch is not None:
        raw = manifest_fetch(url, pack.index_file_md5)
    else:
        raw = http_bytes(url)
    if not raw:
        raise RuntimeError("官方资源清单为空：" + url)
    if pack.index_file_md5 and hashlib.md5(raw).hexdigest().lower() != pack.index_file_md5.lower():
        raise RuntimeError("官方资源清单 MD5 不符：" + url)
    try:
        root = json.loads(raw.decode("utf-8"))
    except (ValueError, UnicodeDecodeError) as exc:
        raise RuntimeError("官方资源清单无法解析：" + str(exc)) from exc
    base_url = join_url(index_cdn, pack.base_url)
    items_raw = root.get("resource") or []
    total = len(items_raw)
    for i, entry in enumerate(items_raw):
        if i % 12 == 0 or i + 1 == total:
            if progress:
                progress("正在校验游戏目录 {}/{} 项…".format(i + 1, total))
        if not isinstance(entry, dict):
            continue
        dest = str(entry.get("dest") or "")
        md5 = str(entry.get("md5") or "").lower()
        try:
            size = int(entry.get("size") or 0)
        except (TypeError, ValueError):
            size = 0
        if not dest or not md5 or size <= 0:
            continue
        try:
            dest = normalize_dest(dest)
        except RuntimeError:
            continue
        # 过场视频由游戏 / 官方启动器的视频清单维护，质量包清单可能更旧，不纳入安装或校验
        if is_game_managed_video(dest):
            continue
        if not is_allowed_install_dest(dest, tier, pack.version):
            continue
        local = os.path.abspath(os.path.join(client_dir, *dest.split("/")))
        prefix = client_dir.rstrip("\\/") + os.sep
        if not local.lower().startswith(prefix.lower()):
            continue
        item_url = join_url(index_cdn + str(entry.get("fromFolder") or ""), dest) if entry.get("fromFolder") else join_url(base_url, dest)
        plan.file_count += 1
        reason = ""
        if not os.path.isfile(local):
            reason = "缺失"
        elif os.path.getsize(local) != size:
            reason = "大小不符"
        elif force_md5 and md5_file(local) != md5:
            reason = "MD5 不符"
        if reason:
            plan.items.append(DownloadItem(ManifestEntry(dest, md5, size, str(entry.get("fromFolder") or "")),
                                           item_url, local, reason))
            plan.total_bytes += size
    return plan


def md5_file(path: str) -> str:
    digest = hashlib.md5()
    with open(path, "rb") as fh:
        while True:
            chunk = fh.read(1024 * 1024)
            if not chunk:
                break
            digest.update(chunk)
    return digest.hexdigest().lower()


def build_plans(options: ManagerOptions, region: Region, tier: str, progress=None) -> tuple[str, list[ResourcePlan], str]:
    client_dir = resolve_client_dir(options, region)
    local_app_id = ""
    cfg = os.path.join(client_dir, "launcherDownloadConfig.json")
    if os.path.isfile(cfg):
        try:
            local_app_id = str(json.load(open(cfg, encoding="utf-8-sig")).get("appId") or "")
        except (OSError, ValueError):
            pass
    app_id = local_app_id or ("10003" if region is Region.CHINA else "50004")
    channel = read_channel(options.launcher_dir(region), app_id)
    cdn, _packs, pre_packs, switch = fetch_index(channel)
    if not (switch and pre_packs):
        raise RuntimeError("官方当前没有开放预下载，正式版本已是最新。")
    names = bundle_packs(client_dir, tier)
    plans = [build_pack_plan(cdn, pre_packs, region, name, client_dir, progress) for name in names]
    target_version = plans[0].version if plans else ""
    return client_dir, plans, target_version


def write_plan_file(plan: ResourcePlan, path: str) -> None:
    """写出与官方启动器兼容的预下载计划文件，供更新与回退下载恢复 CDN 地址。"""
    os.makedirs(os.path.dirname(path), exist_ok=True)
    data = {
        "schema": "wuwa-switch-resource-plan",
        "region": region_key(plan.region),
        "tier": plan.tier,
        "version": plan.version,
        "fromVersion": plan.from_version,
        "isPredownload": True,
        "officialLayout": True,
        "cdnUrl": plan.cdn_url,
        "rootDir": plan.root_dir,
        "createdAt": dt.datetime.now().astimezone().isoformat(timespec="seconds"),
        "files": [{"dest": item.entry.dest, "size": item.entry.size,
                   "md5": item.entry.md5, "url": item.url} for item in plan.items],
    }
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(data, fh, ensure_ascii=False)


def write_marker(plan: ResourcePlan, complete: bool) -> None:
    marker = os.path.join(plan.root_dir, "wuwa-switch-complete.json")
    try:
        if complete:
            os.makedirs(plan.root_dir, exist_ok=True)
            data = {
                "schema": "wuwa-switch-predownload-complete",
                "version": plan.version,
                "pack": plan.tier,
                "finishedAt": dt.datetime.now().astimezone().isoformat(timespec="seconds"),
            }
            with open(marker, "w", encoding="utf-8") as fh:
                json.dump(data, fh, ensure_ascii=False)
        elif os.path.isfile(marker):
            os.remove(marker)
    except OSError:
        pass


def mark_predownload_complete(client_dir: str, tier: str, target_version: str) -> bool:
    """按官方启动器字段标记预下载完成（含固定 UHD 视频包键）。"""
    file = os.path.join(client_dir, "launcherDownload", "launcherDownloadConfig.json")
    if not os.path.isfile(file):
        return False
    try:
        with open(file, encoding="utf-8") as fh:
            root = json.load(fh)
        if str(root.get("version") or "") != target_version:
            return False
        if str(root.get("isPreDownload") or "").lower() not in ("true", "1"):
            return False
        root["state"] = "download_completed"
        bundles = root.get("bundleStates")
        if isinstance(bundles, dict):
            marked = False
            for key, bundle in bundles.items():
                if not (key.lower() == tier.lower() or key.lower() == "uhd"):
                    continue
                if isinstance(bundle, dict):
                    bundle["state"] = "download_completed"
                    bundle["isPreDownload"] = True
                    bundle["isPreDownloadComplete"] = True
                    marked = True
            if not marked:
                for bundle in bundles.values():
                    if isinstance(bundle, dict):
                        bundle["state"] = "download_completed"
                        bundle["isPreDownload"] = True
                        bundle["isPreDownloadComplete"] = True
                        marked = True
        tmp = file + ".wuwa-pre.tmp"
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(root, fh, ensure_ascii=False, separators=(",", ":"))
        os.replace(tmp, file)
        return True
    except (OSError, ValueError):
        return False


def _download_one(item: DownloadItem, slots: list[int], slot_map: dict[int, int],
                  next_slot: list[int], completed: list[int], result: DownloadResult,
                  lock: threading.Lock, progress, limiter: RateLimiter | None = None,
                  control: DownloadControl | None = None) -> None:
    with lock:
        tid = threading.get_ident()
        if tid not in slot_map:
            slot_map[tid] = next_slot[0] % len(slots)
            next_slot[0] += 1
        slot = slot_map[tid]
    last = ""
    tmp = item.local_path + ".temp"
    for _attempt in range(3):
        try:
            os.makedirs(os.path.dirname(item.local_path), exist_ok=True)
            existing = 0
            md5 = hashlib.md5()
            if os.path.isfile(tmp):
                existing = os.path.getsize(tmp)
                if existing > item.entry.size:
                    os.remove(tmp)
                    existing = 0
                elif existing > 0:
                    # 上次留下的临时文件：先补齐已有部分的 MD5，便于续传后整文件校验
                    with open(tmp, "rb") as fh:
                        while True:
                            chunk = fh.read(1024 * 1024)
                            if not chunk:
                                break
                            md5.update(chunk)
            if existing == item.entry.size and existing > 0:
                if md5.hexdigest().lower() == item.entry.md5.lower():
                    os.replace(tmp, item.local_path)
                    with lock:
                        completed[0] += 1
                        result.downloaded += 1
                        result.bytes += item.entry.size
                        slots[slot] = 0
                    return
                os.remove(tmp)
                existing = 0
                md5 = hashlib.md5()
            headers = {"Accept": "*/*", "User-Agent": USER_AGENT}
            if existing > 0:
                # 断点续传：只请求缺失区间；服务端不支持 Range 时自动回退为完整下载
                headers["Range"] = "bytes={}-".format(existing)
            req = urllib.request.Request(item.url, headers=headers)
            done = existing
            with lock:
                slots[slot] = existing
            with urllib.request.urlopen(req, timeout=60) as resp:
                status = getattr(resp, "status", None) or resp.getcode()
                if existing and status != 206:
                    done = 0
                    md5 = hashlib.md5()
                    mode = "wb"
                elif existing:
                    mode = "r+b"
                else:
                    mode = "wb"
                with open(tmp, mode) as fh:
                    if mode == "r+b":
                        fh.seek(existing)
                    while True:
                        if control is not None:
                            control.wait_if_paused()
                        chunk = resp.read(256 * 1024)
                        if not chunk:
                            break
                        fh.write(chunk)
                        md5.update(chunk)
                        done += len(chunk)
                        if limiter is not None:
                            limiter.consume(len(chunk), control)
                        with lock:
                            slots[slot] = done
                            if progress:
                                progress(result.bytes + sum(slots), 0, 0, 0)
            if done != item.entry.size:
                raise RuntimeError("文件大小不符：{} != {}".format(done, item.entry.size))
            if md5.hexdigest().lower() != item.entry.md5.lower():
                raise RuntimeError("MD5 校验失败：" + item.entry.dest)
            os.replace(tmp, item.local_path)
            with lock:
                completed[0] += 1
                result.downloaded += 1
                result.bytes += item.entry.size
                slots[slot] = 0
            return
        except Exception as exc:  # noqa: BLE001 - 重试三次
            last = str(exc)
            try:
                # 临时文件保留已下载前缀，重试或下次下载可继续续传；超出预期大小时丢弃
                if os.path.isfile(tmp) and os.path.getsize(tmp) > item.entry.size:
                    os.remove(tmp)
            except OSError:
                pass
            with lock:
                slots[slot] = 0
    with lock:
        result.failed += 1
        result.errors.append(item.entry.dest + "：" + last)
        completed[0] += 1


def execute_plan(plan: ResourcePlan, progress=None) -> DownloadResult:
    result = DownloadResult()
    items = plan.items
    if not items:
        return result
    workers = min(MAX_FILE_WORKERS, len(items))
    slots = [0] * workers
    slot_map: dict[int, int] = {}
    next_slot = [0]
    completed = [0]
    lock = threading.Lock()
    total = plan.total_bytes
    last_report = [0.0]

    def report(done: int, _t: int, _di: int, _ti: int, force: bool = False) -> None:
        now = time.monotonic()
        if not progress or (not force and now - last_report[0] < 0.08):
            return
        last_report[0] = now
        progress(done, total, completed[0], len(items))

    with ThreadPoolExecutor(max_workers=workers) as pool:
        futures = [pool.submit(_download_one, item, slots, slot_map, next_slot,
                               completed, result, lock, report, limiter, control)
                   for item in items]
        for fut in as_completed(futures):
            fut.result()
    report(total, total, len(items), len(items), True)
    return result
