"""兑换码列表读取与展示规则（移植自 src/RedeemCodes.cs）。"""

from __future__ import annotations

import html
import json
import os
import re
import urllib.request
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone

from .region import Region
from .settings import data_file

SOURCE_URL = "https://wuwawiki.com/codes/"
SCHEMA = "wuwa-switch-redeem-codes"
HIDE_AFTER_EXPIRY = timedelta(days=3)
STATUS_ATTR = re.compile(r'data-codes-status="([^"]+)"', re.IGNORECASE)
CODE_TAG = re.compile(r"<code\s+class=\"cd-code\"[^>]*>([^<]*)</code>", re.IGNORECASE)
VALID_CODE = re.compile(r"^[A-Z0-9_-]{4,40}$")


@dataclass
class CodeRow:
    code: str
    servers: str = "all"
    expires_utc_ms: int | None = None
    published_date: str = ""
    expiry_text: str = ""
    order: int = 0

    def applies_to(self, region: Region) -> bool:
        s = (self.servers or "all").lower()
        return s == "all" or (s == "cn" if region is Region.CHINA else s == "global")

    @property
    def expires_utc(self) -> datetime | None:
        if self.expires_utc_ms is None:
            return None
        return datetime.fromtimestamp(self.expires_utc_ms / 1000, timezone.utc)

    def visible(self, now_utc: datetime) -> bool:
        if self.expires_utc is None:
            return False
        return (now_utc - self.expires_utc) < HIDE_AFTER_EXPIRY

    def format_expiry(self, now_local: datetime) -> str:
        deadline = self.expires_utc
        if deadline is None:
            return "长期有效"
        deadline_local = deadline.astimezone()
        when = deadline_local.strftime("%m-%d %H:%M")
        remaining = deadline_local - now_local
        if remaining.total_seconds() > 0:
            if remaining.days >= 1:
                return "至 {} · 剩{}天".format(when, remaining.days)
            return "至 {} · 剩{}小时".format(when, max(1, int(-(-remaining.total_seconds() // 3600))))
        days = (now_local - deadline_local).days
        return "已过期{}天 · {}".format(days, when)


def parse_page(page: str) -> list[CodeRow]:
    match = STATUS_ATTR.search(page or "")
    if not match:
        return []
    try:
        statuses = json.loads(html.unescape(match.group(1)))
    except Exception:  # noqa: BLE001
        return []
    codes = [html.unescape(m.group(1)).strip().upper() for m in CODE_TAG.finditer(page or "")]
    rows: list[CodeRow] = []
    for i, code in enumerate(codes[:len(statuses)]):
        if not VALID_CODE.match(code) or not isinstance(statuses[i], dict):
            continue
        raw = statuses[i]
        servers = "all"
        if isinstance(raw.get("servers"), list):
            vals = [str(v).strip().lower() for v in raw["servers"]]
            vals = [v for v in vals if v in ("cn", "global")]
            if vals:
                servers = "all" if ("cn" in vals and "global" in vals) else vals[0]
        expires = raw.get("expires")
        ms = None
        try:
            value = int(expires) if expires not in (None, "") else 0
            if value > 0:
                ms = value
        except (TypeError, ValueError):
            pass
        rows.append(CodeRow(
            code=code,
            servers=servers,
            expires_utc_ms=ms,
            published_date=str(raw.get("date") or ""),
            expiry_text=str(raw.get("noZone") or ""),
            order=i,
        ))
    return rows


def fetch_latest(timeout: int = 12) -> list[CodeRow]:
    req = urllib.request.Request(SOURCE_URL, headers={
        "Accept": "text/html,application/xhtml+xml",
        "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch/1.0",
    })
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        page = resp.read().decode("utf-8", "replace")
    return parse_page(page)


def save_cache(path: str, rows: list[CodeRow]) -> None:
    if not rows:
        return
    os.makedirs(os.path.dirname(path), exist_ok=True)
    payload = {
        "schema": SCHEMA,
        "fetchedUtc": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "source": SOURCE_URL,
        "codes": [
            {
                "code": r.code,
                "servers": r.servers,
                "expiresUtcMs": r.expires_utc_ms,
                "date": r.published_date,
                "url": "",
                "noZone": r.expiry_text,
            }
            for r in rows
        ],
    }
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as handle:
        json.dump(payload, handle, ensure_ascii=False, separators=(",", ":"))
    os.replace(tmp, path)


def load_cache(path: str) -> list[CodeRow]:
    if not os.path.isfile(path):
        return []
    try:
        with open(path, "r", encoding="utf-8") as handle:
            root = json.load(handle)
        if root.get("schema") != SCHEMA:
            return []
        rows: list[CodeRow] = []
        for i, item in enumerate(root.get("codes") or []):
            code = str(item.get("code") or "").strip().upper()
            if not VALID_CODE.match(code):
                continue
            expires = item.get("expiresUtcMs")
            try:
                ms = int(expires) if expires not in (None, "") else None
            except (TypeError, ValueError):
                ms = None
            rows.append(CodeRow(
                code=code,
                servers=str(item.get("servers") or "all"),
                expires_utc_ms=ms if ms and ms > 0 else None,
                published_date=str(item.get("date") or ""),
                expiry_text=str(item.get("noZone") or ""),
                order=i,
            ))
        return rows
    except Exception:  # noqa: BLE001
        return []


def _visible_map(rows: list[CodeRow]) -> dict[Region, object]:
    now_utc = datetime.now(timezone.utc)
    now_local = datetime.now().astimezone()
    result = {}
    for region in (Region.CHINA, Region.GLOBAL):
        visible = [r for r in rows if r.applies_to(region) and r.visible(now_utc)]
        visible.sort(key=lambda r: (r.published_date, r.expires_utc_ms or 0, -r.order), reverse=True)
        if visible:
            row = visible[0]
            expired = bool(row.expires_utc and row.expires_utc < now_utc)
            from .ui.main_window import RedeemEntry
            result[region] = RedeemEntry(
                code=row.code,
                region=region,
                expires_text=row.format_expiry(now_local),
                expired=expired,
            )
    return result


def load_cached(options) -> dict[Region, object]:
    """立即从本地缓存展示兑换码。"""
    return _visible_map(load_cache(data_file(options.app_root, "redeem-codes.json")))


def load_or_fetch(options) -> dict[Region, object]:
    """联网刷新兑换码并写缓存，失败时沿用本地缓存。"""
    path = data_file(options.app_root, "redeem-codes.json")
    try:
        fresh = fetch_latest()
        if fresh:
            save_cache(path, fresh)
            return _visible_map(fresh)
    except Exception:  # noqa: BLE001 - 离线时沿用缓存
        pass
    return _visible_map(load_cache(path))
