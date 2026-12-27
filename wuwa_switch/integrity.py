"""资源校验报告读取（兼容原版 C# cache/integrity-verified.json）。"""

from __future__ import annotations

import json
import os
from dataclasses import dataclass

from .core import ManagerOptions
from .region import Region


@dataclass
class TierReport:
    checked: bool = False
    complete: bool = False
    missing: int = 0
    size_mismatch: int = 0
    md5_mismatch: int = 0
    error: str = ""


def load_reports(options: ManagerOptions) -> dict[tuple[Region, str], TierReport]:
    path = os.path.join(options.app_root, "cache", "integrity-verified.json")
    if not os.path.isfile(path):
        return {}
    try:
        with open(path, "r", encoding="utf-8") as handle:
            root = json.load(handle)
    except Exception:  # noqa: BLE001
        return {}
    result: dict[tuple[Region, str], TierReport] = {}
    for row in root.get("reports") or []:
        key = str(row.get("key") or "")
        if ":" not in key:
            continue
        prefix, tier = key.split(":", 1)
        prefix = prefix.lower()
        tier = tier.lower()
        if prefix not in ("cn", "global") or tier not in ("uhd", "hd", "sd"):
            continue
        region = Region.CHINA if prefix == "cn" else Region.GLOBAL
        result[(region, tier)] = TierReport(
            checked=True,
            complete=bool(row.get("complete")),
            missing=int(row.get("missing") or 0),
            size_mismatch=int(row.get("sizeMismatch") or 0),
            md5_mismatch=int(row.get("md5Mismatch") or 0),
        )
    return result


def snapshot(status=None) -> dict[tuple[Region, str], TierReport]:
    try:
        options = ManagerOptions.create_unconfigured_defaults()
    except Exception:  # noqa: BLE001
        return {}
    return load_reports(options)
