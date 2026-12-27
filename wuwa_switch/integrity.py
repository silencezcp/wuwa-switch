"""资源校验：后台按官方清单核对各档位完整性，并缓存结果（移植自 C# ResourceIntegrityChecker / FlagStore）。"""

from __future__ import annotations

import datetime as dt
import hashlib
import json
import os
import time
import uuid
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass

from .core import ManagerOptions
from .region import Region, region_key

TIERS = ("uhd", "hd", "sd")
FLAG_VERSION = 1


@dataclass
class TierReport:
    tier: str = ""
    checked: bool = False
    complete: bool = False
    total: int = 0
    existing: int = 0
    missing: int = 0
    size_mismatch: int = 0
    md5_mismatch: int = 0
    missing_bytes: int = 0
    error: str = ""

    @property
    def summary(self) -> str:
        if not self.checked:
            return self.error or "未校验"
        if self.complete:
            return "完整"
        return "缺 {} / 大小不符 {} / MD5 不符 {}".format(
            self.missing, self.size_mismatch, self.md5_mismatch)


def failed_report(tier: str, error: str = "") -> TierReport:
    return TierReport(tier=tier.strip().lower(), checked=False, error=error or "校验失败")


def flag_path(options: ManagerOptions) -> str:
    return os.path.join(options.app_root, "cache", "integrity-verified.json")


def manifest_cache_dir(options: ManagerOptions) -> str:
    return os.path.join(options.app_root, "cache", "manifests")


def _utc_ticks(when: dt.datetime | None = None) -> int:
    when = when or dt.datetime.now(dt.timezone.utc)
    delta = when - dt.datetime(1, 1, 1, tzinfo=dt.timezone.utc)
    return (delta.days * 86400 + delta.seconds) * 10_000_000 + delta.microseconds * 10


def _int(value, default: int = 0) -> int:
    try:
        return int(value)
    except (TypeError, ValueError):
        return default


def load_flag(options: ManagerOptions) -> dict | None:
    """读取校验缓存，返回 {reports, fingerprints, verifiedTicks}；文件缺失或损坏返回 None。"""
    path = flag_path(options)
    if not os.path.isfile(path):
        return None
    try:
        with open(path, "r", encoding="utf-8") as handle:
            root = json.load(handle)
    except Exception:  # noqa: BLE001
        return None
    if not isinstance(root, dict) or _int(root.get("version")) != FLAG_VERSION:
        return None
    reports: dict[tuple[Region, str], TierReport] = {}
    rows = root.get("reports")
    if not isinstance(rows, list):
        return None
    for row in rows:
        if not isinstance(row, dict):
            continue
        key = str(row.get("key") or "")
        if ":" not in key:
            continue
        prefix, tier = key.split(":", 1)
        prefix = prefix.strip().lower()
        tier = tier.strip().lower()
        if prefix not in ("cn", "global") or tier not in TIERS:
            continue
        region = Region.CHINA if prefix == "cn" else Region.GLOBAL
        reports[(region, tier)] = TierReport(
            tier=tier,
            checked=True,
            complete=bool(row.get("complete")),
            total=_int(row.get("total")),
            existing=_int(row.get("existing")),
            missing=_int(row.get("missing")),
            size_mismatch=_int(row.get("sizeMismatch")),
            md5_mismatch=_int(row.get("md5Mismatch")),
            missing_bytes=_int(row.get("missingBytes")),
        )
    if not reports:
        return None
    raw_fp = root.get("fingerprints")
    fingerprints = {}
    if isinstance(raw_fp, dict):
        fingerprints = {str(k): str(v) for k, v in raw_fp.items()}
    return {
        "reports": reports,
        "fingerprints": fingerprints,
        "verifiedTicks": _int(root.get("verifiedUtcTicks")),
    }


def load_reports(options: ManagerOptions) -> dict[tuple[Region, str], TierReport]:
    flag = load_flag(options)
    return dict(flag["reports"]) if flag else {}


def delete_flag(options: ManagerOptions) -> None:
    path = flag_path(options)
    try:
        if os.path.isfile(path):
            os.remove(path)
    except OSError:
        pass


def save_reports(options: ManagerOptions, reports: dict[tuple[Region, str], TierReport],
                 fingerprints: dict[str, str]) -> None:
    path = flag_path(options)
    rows = []
    for (region, tier), report in (reports or {}).items():
        if report is None or not report.checked:
            continue
        rows.append({
            "key": region_key(region) + ":" + tier,
            "tier": tier,
            "complete": bool(report.complete),
            "total": int(report.total),
            "existing": int(report.existing),
            "missing": int(report.missing),
            "sizeMismatch": int(report.size_mismatch),
            "md5Mismatch": int(report.md5_mismatch),
            "missingBytes": int(report.missing_bytes),
            "checkedUtcTicks": _utc_ticks(),
        })
    if not rows:
        return
    root = {
        "version": FLAG_VERSION,
        "verifiedUtcTicks": _utc_ticks(),
        "fingerprints": {str(k): str(v) for k, v in (fingerprints or {}).items()},
        "reports": rows,
    }
    try:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        temp = path + "." + uuid.uuid4().hex + ".tmp"
        with open(temp, "w", encoding="utf-8", newline="") as handle:
            json.dump(root, handle, ensure_ascii=False, separators=(",", ":"))
        os.replace(temp, path)
    except OSError:
        try:
            if "temp" in locals() and os.path.isfile(temp):
                os.remove(temp)
        except OSError:
            pass


def build_fingerprints(options: ManagerOptions, status=None) -> dict[str, str]:
    """与 C# ResourceIntegrityFlagStore.Fingerprint 一致的目录 / 版本指纹。"""
    from .gameupdate import local_bundle_version, resolve_client_dir

    result: dict[str, str] = {}
    for region in (Region.CHINA, Region.GLOBAL):
        client_dir = ""
        try:
            client_dir = resolve_client_dir(options, region, status) or ""
        except Exception:  # noqa: BLE001
            client_dir = ""
        game_version = ""
        if status is not None and getattr(status, "regions", None):
            try:
                info = status.for_region(region)
                game_version = str(getattr(info, "game_version", "") or "")
            except Exception:  # noqa: BLE001
                game_version = ""
        parts = [
            "1" if client_dir and os.path.isdir(client_dir) else "0",
            client_dir.rstrip("\\/").lower(),
            game_version.strip(),
        ]
        for tier in TIERS:
            try:
                parts.append(local_bundle_version(client_dir, tier) or "")
            except Exception:  # noqa: BLE001
                parts.append("")
        result[region_key(region)] = "|".join(parts)
    return result


def flag_matches(flag: dict | None, fingerprints: dict[str, str]) -> bool:
    if not flag or not fingerprints:
        return False
    saved = flag.get("fingerprints") or {}
    if len(saved) != len(fingerprints):
        return False
    for key, value in fingerprints.items():
        if key not in saved:
            return False
        if str(saved.get(key) or "").strip().lower() != str(value or "").strip().lower():
            return False
    return True


def fetch_manifest_cached(cache_dir: str, url: str, expected_md5: str = "") -> bytes:
    """按清单 MD5 缓存官方清单；缓存命中且 MD5 正确时不再访问 CDN。"""
    from . import predownload as pd

    expected = (expected_md5 or "").strip().lower()
    if expected and all(ch in "0123456789abcdef" for ch in expected):
        key = expected
    else:
        key = hashlib.md5((url or "").encode("utf-8")).hexdigest()
    path = os.path.join(cache_dir, key + ".manifest") if cache_dir else ""
    if path and os.path.isfile(path):
        try:
            with open(path, "rb") as handle:
                cached = handle.read()
            if cached and (not expected or hashlib.md5(cached).hexdigest().lower() == expected):
                return cached
        except OSError:
            pass
    last_error: Exception | None = None
    data = b""
    for attempt in range(2):
        try:
            data = pd.http_bytes(url, timeout=15)
            last_error = None
            break
        except Exception as exc:  # noqa: BLE001 - 官方 CDN 偶发连接卡住，重试一次
            last_error = exc
            if attempt == 0:
                time.sleep(0.4)
    if last_error is not None:
        raise last_error
    if path and data:
        try:
            os.makedirs(cache_dir, exist_ok=True)
            temp = path + "." + uuid.uuid4().hex + ".tmp"
            with open(temp, "wb") as handle:
                handle.write(data)
            os.replace(temp, path)
        except OSError:
            try:
                if "temp" in locals() and os.path.isfile(temp):
                    os.remove(temp)
            except OSError:
                pass
    return data


def load_official_index(options: ManagerOptions, region: Region, status=None) -> tuple[str, dict]:
    """读取启动器官方 index.json，返回 (CDN 前缀, 正式资源包表)。"""
    from . import predownload as pd
    from .gameupdate import local_app_id, read_channel, resolve_client_dir

    client_dir = resolve_client_dir(options, region, status)
    app_id = local_app_id(client_dir) or ("10003" if region is Region.CHINA else "50004")
    channel = read_channel(options.launcher_dir(region), app_id)
    cdn, live_packs, _pre_packs, _switch = pd.fetch_index(channel)
    if not cdn:
        raise RuntimeError("官方 index.json 中没有可用的 CDN 节点。")
    return cdn, live_packs


def check_tier(
    options: ManagerOptions,
    region: Region,
    tier: str,
    status=None,
    index_cdn: str = "",
    packs: dict | None = None,
    cache_dir: str = "",
    force_md5: bool = False,
    client_dir: str = "",
) -> TierReport:
    """按官方清单校验单个档位（只读本地文件，不下载）。"""
    from . import predownload as pd
    from .gameupdate import resolve_client_dir

    tier = tier.strip().lower()
    report = TierReport(tier=tier)
    try:
        if not index_cdn or packs is None:
            index_cdn, packs = load_official_index(options, region, status)
        if not client_dir:
            client_dir = resolve_client_dir(options, region, status)
        if not client_dir or not os.path.isdir(client_dir):
            raise RuntimeError("找不到客户端目录：" + (client_dir or "未配置"))
        cache_dir = cache_dir or manifest_cache_dir(options)
        pack = packs.get(tier)
        expected = str(getattr(pack, "index_file_md5", "") or "")

        def manifest_fetch(url: str, _expected: str = "") -> bytes:
            return fetch_manifest_cached(cache_dir, url, expected or _expected)

        plan = pd.build_install_plan(
            index_cdn, packs, region, tier, client_dir,
            force_md5=force_md5, manifest_fetch=manifest_fetch)
        missing = sum(1 for item in plan.items if item.reason == "缺失")
        size_mismatch = sum(1 for item in plan.items if item.reason == "大小不符")
        md5_mismatch = sum(1 for item in plan.items if item.reason in ("MD5 不符", "无法校验"))
        report.checked = True
        report.total = int(plan.file_count)
        report.existing = max(0, report.total - missing - size_mismatch)
        report.missing = missing
        report.size_mismatch = size_mismatch
        report.md5_mismatch = md5_mismatch
        report.missing_bytes = int(plan.total_bytes)
        report.complete = report.total > 0 and len(plan.items) == 0
    except Exception as exc:  # noqa: BLE001
        report.checked = False
        report.error = str(exc) or "校验失败"
    return report


def check_all(options: ManagerOptions, status=None, progress=None) -> dict[tuple[Region, str], TierReport]:
    """并发校验两个服务器全部档位；progress(region, tier, report) 逐档发布结果。"""
    from .gameupdate import resolve_client_dir

    cache_dir = manifest_cache_dir(options)
    reports: dict[tuple[Region, str], TierReport] = {}

    def load_region(region: Region):
        try:
            cdn, packs = load_official_index(options, region, status)
        except Exception as exc:  # noqa: BLE001
            return region, "", {}, "", str(exc) or "无法读取官方 index.json"
        try:
            client_dir = resolve_client_dir(options, region, status)
        except Exception:  # noqa: BLE001
            client_dir = ""
        return region, cdn, packs, client_dir, ""

    with ThreadPoolExecutor(max_workers=2) as pool:
        loaded = list(pool.map(load_region, (Region.CHINA, Region.GLOBAL)))

    tasks = []
    for region, cdn, packs, client_dir, error in loaded:
        if error:
            for tier in TIERS:
                report = failed_report(tier, error)
                reports[(region, tier)] = report
                if progress:
                    progress(region, tier, report)
            continue
        for tier in TIERS:
            tasks.append((region, tier, cdn, packs, client_dir))

    def run_tier(task):
        region, tier, cdn, packs, client_dir = task
        report = check_tier(options, region, tier, status, cdn, packs, cache_dir,
                            force_md5=False, client_dir=client_dir)
        if progress:
            progress(region, tier, report)
        return (region, tier), report

    if tasks:
        with ThreadPoolExecutor(max_workers=min(6, len(tasks))) as pool:
            for key, report in pool.map(run_tier, tasks):
                reports[key] = report
    return reports


def snapshot(status=None) -> dict[tuple[Region, str], TierReport]:
    try:
        options = ManagerOptions.create_unconfigured_defaults()
    except Exception:  # noqa: BLE001
        return {}
    return load_reports(options)
