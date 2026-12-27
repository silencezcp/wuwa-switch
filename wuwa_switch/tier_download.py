"""把主界面档位按钮作为官方资源包下载入口（移植自 src/Program.cs 的 OfferTierDownload / DownloadTierWorker）。"""

from __future__ import annotations

import os

from . import predownload as pd
from .core import ManagerOptions, ManagerStatus
from .gameupdate import local_app_id, read_channel, resolve_client_dir
from .incremental_apply import format_bytes
from .region import Region, display_name


def format_speed(value: float) -> str:
    if value <= 0:
        return "测速中"
    if value >= 1048576:
        return "{:.1f} MB/s".format(value / 1048576.0)
    return "{:.0f} KB/s".format(value / 1024.0)


def plan_tier_download(
    options: ManagerOptions,
    region: Region,
    tier: str,
    status: ManagerStatus | None = None,
    force_md5: bool = False,
) -> pd.ResourcePlan:
    """读取官方 index.json 与档位清单，算出该档位还需下载哪些文件及总量。"""
    tier = tier.strip().lower()
    if tier not in ("uhd", "hd", "sd"):
        raise RuntimeError("未知的画质档位：" + tier)
    client_dir = resolve_client_dir(options, region, status)
    if not client_dir or not os.path.isdir(client_dir):
        raise RuntimeError("找不到客户端目录：" + (client_dir or "未配置"))
    app_id = local_app_id(client_dir) or ("10003" if region is Region.CHINA else "50004")
    launcher_dir = options.launcher_china_dir if region is Region.CHINA else options.launcher_global_dir
    channel = read_channel(launcher_dir, app_id)
    index_cdn, live_packs, _predownload_packs, _has_predownload = pd.fetch_index(channel)
    from . import integrity

    cache_dir = integrity.manifest_cache_dir(options)
    return pd.build_install_plan(
        index_cdn, live_packs, region, tier, client_dir, force_md5,
        manifest_fetch=lambda url, expected: integrity.fetch_manifest_cached(cache_dir, url, expected))


def download_amount(plan: pd.ResourcePlan) -> str:
    return "{} 项 / {}".format(len(plan.items), format_bytes(plan.total_bytes))


def describe_offer(
    region: Region,
    tier: str,
    plan: pd.ResourcePlan,
    installed_tiers: list[str] | None = None,
    report=None,
) -> str:
    """生成包含下载资源量的下载确认说明。"""
    upper = tier.upper()
    installed = " / ".join(str(t).upper() for t in (installed_tiers or [])) or "无"
    partial = bool(
        report is not None and getattr(report, "checked", False) and not getattr(report, "complete", False)
    )
    if partial:
        parts = []
        if getattr(report, "missing", 0):
            parts.append("缺 {} 项".format(report.missing))
        if getattr(report, "size_mismatch", 0):
            parts.append("大小不符 {} 项".format(report.size_mismatch))
        if getattr(report, "md5_mismatch", 0):
            parts.append("MD5 不符 {} 项".format(report.md5_mismatch))
        header = "{}的 {} 资源已下载一部分，但未通过官方清单完整性校验：{}。".format(
            display_name(region), upper, " / ".join(parts) or "校验未通过")
    else:
        header = "{}客户端当前只扫描到 {} 资源，尚未安装 {} 资源。".format(display_name(region), installed, upper)
    amount = "需要下载：{}（版本 {}）".format(download_amount(plan), plan.version or "未知")
    experimental = ""
    if region is Region.GLOBAL and tier != "hd":
        experimental = "\n\n注意：国际服官方仅验证 HD，{} 属于实验性档位（复用官方清单，不保证兼容）。".format(upper)
    action = "补全" if partial else "下载"
    return (
        header + "\n" + amount + "\n\n"
        + "是否现在用本工具内置的官方资源通道{} {} 资源包？\n".format(action, upper)
        + "· 按官方 index.json 清单逐项校验，只补缺失/大小不符的文件\n"
        + "· 数据来源：官方启动器 KRApp.conf → index.json → 官方清单，逐文件校验 MD5\n"
        + "· 只写入 {} 自己的资源目录，不改动已安装的其它档位与游戏文件\n".format(upper)
        + "· 可能需要数十 GB 磁盘空间和较长时间，期间请勿关闭工具或启动游戏\n"
        + "· 请完全退出游戏与官方启动器后再开始" + experimental
    )


def execute_tier_download(plan: pd.ResourcePlan, progress=None) -> pd.DownloadResult:
    return pd.execute_plan(plan, progress)
