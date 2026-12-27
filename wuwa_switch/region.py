"""区服定义与名称转换（对应 Core.cs 的 Region / Regions）。"""

from __future__ import annotations

from enum import Enum


class Region(Enum):
    CHINA = "cn"
    GLOBAL = "global"


ALL_REGIONS = (Region.CHINA, Region.GLOBAL)


def region_key(region: Region) -> str:
    return "cn" if region is Region.CHINA else "global"


def parse_region(key: str) -> Region:
    value = (key or "").strip().lower()
    if value in ("cn", "china", "国服"):
        return Region.CHINA
    if value in ("global", "intl", "国际服"):
        return Region.GLOBAL
    raise ValueError("未知的服务器：" + (key or ""))


def display_name(region: Region) -> str:
    return "国服" if region is Region.CHINA else "国际服"


def english_name(region: Region) -> str:
    return "CN" if region is Region.CHINA else "GLOBAL"
