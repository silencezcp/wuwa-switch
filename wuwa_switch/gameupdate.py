"""官方版本与预下载窗口检查（移植自 src/ResourcePacks.cs、Program.cs 的 StartUpdateCheck）。"""

from __future__ import annotations

import base64
import gzip
import json
import os
import urllib.request
from dataclasses import dataclass

from .core import ManagerOptions, ManagerStatus
from .region import Region

USER_AGENT = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch/1.0"


@dataclass
class OfficialChannel:
    app_id: str
    config_url: str
    backup_config_url: str = ""
    source: str = ""


@dataclass
class OfficialIndex:
    cdn_url: str = ""
    packs: dict[str, dict] = None  # type: ignore[assignment]
    predownload_packs: dict[str, dict] = None  # type: ignore[assignment]
    predownload_switch: bool = False
    config_url: str = ""
    background_function_code: str = ""

    def __post_init__(self):
        self.packs = self.packs or {}
        self.predownload_packs = self.predownload_packs or {}

    @property
    def has_predownload(self) -> bool:
        return self.predownload_switch and bool(self.predownload_packs)


@dataclass
class UpdateInfo:
    local_version: str = ""
    live_version: str = ""
    predownload_visible: bool = False
    predownload_complete: bool = False
    hint: str = "正在核对官方版本…"
    badge: bool = False
    index: OfficialIndex | None = None


def _http_text(url: str, timeout: int = 12) -> str:
    req = urllib.request.Request(url, headers={"Accept": "*/*", "User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        raw = resp.read()
    if raw[:2] == b"\x1f\x8b":
        raw = gzip.decompress(raw)
    return raw.decode("utf-8", "replace")


def decode_krapp(raw: bytes) -> str:
    text = "".join(chr(b) for b in raw if chr(b) not in "\r\n ")
    text += "=" * ((4 - len(text) % 4) % 4)
    decoded = base64.b64decode(text)
    return bytes(b ^ 0x63 for b in decoded).decode("utf-8", "replace")


def read_channel(launcher_dir: str, app_id: str) -> OfficialChannel:
    if not launcher_dir or not os.path.isdir(launcher_dir):
        raise RuntimeError("找不到启动器目录：" + launcher_dir)
    candidates = []
    try:
        for name in sorted(os.listdir(launcher_dir), reverse=True):
            path = os.path.join(launcher_dir, name, "Assets", "KRApp.conf")
            if os.path.isfile(path):
                candidates.append(path)
    except OSError as exc:
        raise RuntimeError("无法扫描启动器配置：" + str(exc)) from exc
    for path in candidates:
        try:
            root = json.loads(decode_krapp(open(path, "rb").read()))
            for game in root.get("games") or []:
                if str(game.get("resId") or "").lower() != app_id.lower():
                    continue
                url = str(game.get("configUrl") or "")
                if url:
                    return OfficialChannel(
                        app_id=app_id,
                        config_url=url,
                        backup_config_url=str(game.get("backUpConfigUrl") or ""),
                        source=path,
                    )
        except Exception:  # noqa: BLE001
            continue
    raise RuntimeError("KRApp.conf 中没有找到 AppID " + app_id + " 对应的官方 index 地址。")


def _parse_packs(value) -> dict[str, dict]:
    if not isinstance(value, dict):
        return {}
    return {str(k): v for k, v in value.items() if isinstance(v, dict)}


def parse_index(text: str, url: str = "") -> OfficialIndex:
    root = json.loads(text)
    cdn = ""
    best = float("-inf")
    for node in root.get("cdnList") or []:
        if not isinstance(node, dict):
            continue
        if node.get("K1") != 1 or node.get("K2") != 1:
            continue
        link = str(node.get("url") or "")
        try:
            priority = float(node.get("P") or 0)
        except (TypeError, ValueError):
            priority = 0
        if link and priority > best:
            best = priority
            cdn = link.rstrip("/") + "/"
    config = root.get("config") or {}
    switch = str(config.get("predownloadSwitch") if isinstance(config, dict) else root.get("predownloadSwitch") or "")
    function_code = config.get("functionCode") if isinstance(config, dict) else None
    background_code = ""
    if isinstance(function_code, dict):
        background_code = str(function_code.get("background") or "").strip()
    pre = root.get("predownload") or {}
    predown_packs: dict[str, dict] = {}
    if isinstance(pre, dict):
        predown_packs = _parse_packs(pre.get("resourcePacks"))
    return OfficialIndex(
        cdn_url=cdn,
        packs=_parse_packs(root.get("resourcePacks")),
        predownload_packs=predown_packs,
        predownload_switch=switch.strip().lower() in ("1", "true", "yes", "on"),
        config_url=url,
        background_function_code=background_code,
    )


def fetch_index(channel: OfficialChannel) -> OfficialIndex:
    last = ""
    for url in (channel.config_url, channel.backup_config_url):
        if not url:
            continue
        try:
            return parse_index(_http_text(url), url)
        except Exception as exc:  # noqa: BLE001
            last = str(exc)
    raise RuntimeError("无法读取官方 index.json：" + last)


def resolve_client_dir(options: ManagerOptions, region: Region, status: ManagerStatus | None = None) -> str:
    info = None
    if status is not None and status.regions:
        try:
            info = status.for_region(region)
        except Exception:  # noqa: BLE001
            info = None
    configured = (info.snapshot_path if info else None) or options.snapshot_dir(region)
    if os.path.isfile(os.path.join(configured, "launcherDownloadConfig.json")):
        return configured
    fallback = (info.legacy_path if info else None) or options.legacy_game_dir(region)
    if os.path.isfile(os.path.join(fallback, "launcherDownloadConfig.json")):
        return fallback
    return configured


def local_bundle_version(client_dir: str, tier: str) -> str:
    path = os.path.join(client_dir, "launcherDownloadConfig.json")
    try:
        with open(path, "r", encoding="utf-8") as handle:
            root = json.load(handle)
        bundles = root.get("bundles") or {}
        if isinstance(bundles, dict):
            for key, bundle in bundles.items():
                if str(key).lower() == tier.lower() and isinstance(bundle, dict):
                    return str(bundle.get("version") or "")
    except Exception:  # noqa: BLE001
        pass
    marker = os.path.join(client_dir, "launcherDownloadConfig", tier + ".json")
    try:
        with open(marker, "r", encoding="utf-8") as handle:
            return str(json.load(handle).get("version") or "")
    except Exception:  # noqa: BLE001
        return ""
    return ""


def local_app_id(client_dir: str) -> str:
    try:
        with open(os.path.join(client_dir, "launcherDownloadConfig.json"), "r", encoding="utf-8") as handle:
            return str(json.load(handle).get("appId") or "")
    except Exception:  # noqa: BLE001
        return ""


def official_predownload_root(client_dir: str) -> str:
    return os.path.join(client_dir, "launcherDownload")


def bundle_packs(client_dir: str, tier: str) -> list[str]:
    """读取本地缓存清单中的资源包名（对应 IncrementalApplyPlanner.BundlePacks）。"""
    config_dir = os.path.join(client_dir, "launcherDownloadConfig")
    result: list[str] = []
    for name in ("resourcePacks", "bundles", "predownload"):
        try:
            with open(os.path.join(client_dir, "launcherDownloadConfig.json"), "r", encoding="utf-8") as handle:
                root = json.load(handle)
            value = root.get(name)
            if isinstance(value, dict):
                result.extend(str(k) for k in value.keys())
        except Exception:  # noqa: BLE001
            pass
    if not result and os.path.isdir(config_dir):
        result = [os.path.splitext(n)[0] for n in os.listdir(config_dir) if n.endswith(".json")]
    return sorted(set(result))


def check(region: Region, status: ManagerStatus | None = None, options: ManagerOptions | None = None,
          last_visible: bool = False) -> UpdateInfo:
    options = options or ManagerOptions.create_unconfigured_defaults()
    info = status.for_region(region) if status and status.regions else None
    tier = str((getattr(info, "resource_tier", "") or "uhd")).lower()
    client_dir = resolve_client_dir(options, region, status)
    app_id = local_app_id(client_dir) or ("10003" if region is Region.CHINA else "50004")
    launcher_dir = options.launcher_china_dir if region is Region.CHINA else options.launcher_global_dir
    channel = read_channel(launcher_dir, app_id)
    index = fetch_index(channel)
    pre = index.predownload_packs.get(tier)
    live_pack = index.packs.get(tier) or {}
    local = local_bundle_version(client_dir, tier)
    live = str(live_pack.get("version") or "")
    need_update = bool(live) and local.lower() != live.lower()
    visible = bool(
        index.has_predownload and pre and live
        and str(pre.get("version") or "").lower() != live.lower()
    )
    pre_complete = False
    if visible:
        packs = bundle_packs(client_dir, tier)
        pre_complete = bool(packs)
        for pack in packs:
            version = str((index.predownload_packs.get(pack) or pre).get("version") or "")
            marker = os.path.join(official_predownload_root(client_dir), pack, version, "wuwa-switch-complete.json")
            if not os.path.isfile(marker):
                pre_complete = False
                break
    if need_update:
        hint = "本地 {} → 官方正式版 {}  ·  点主按钮「更新」直接升级".format(local or "未登记", live)
        badge = True
    elif visible:
        hint = "发现 {} 预下载  ·  正式版 {}  ·  点右侧「预下载」备资源".format(pre.get("version") or "", live)
        badge = True
    else:
        hint = "已是最新正式版本 {}  ·  预下载入口已自动收起".format(live)
        badge = False
    return UpdateInfo(
        local_version=local,
        live_version=live,
        predownload_visible=visible or last_visible,
        predownload_complete=pre_complete,
        hint=hint,
        badge=badge or (not live and last_visible),
        index=index,
    )
