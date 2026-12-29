"""抽卡档案：本地存储、统计洞察、官方同步、日志扫描与 JSON 导入导出。"""

from __future__ import annotations

import datetime as dt
import hashlib
import json
import os
import re
import shutil
import time
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass, field

from .core import ManagerOptions
from .gacha_icons import is_weapon
from .region import Region

ARCHIVE_SCHEMA = "wuwa-switch-gacha-archive"
BUNDLE_SCHEMA = "wuwa-switch-gacha-bundle"
CN_API_URL = "https://gmserver-api.aki-game2.com/gacha/record/query"
GLOBAL_API_URL = "https://gmserver-api.aki-game2.net/gacha/record/query"
MAX_BACKUPS = 15
# 抽卡记录链接从游戏内打开「唤取记录」起约 30 分钟内有效（官方未公开固定值，用于失效预估）
LINK_VALID_SECONDS = 30 * 60

API_NAMES = {
    1: "角色精准调谐", 2: "武器精准调谐", 3: "角色常驻调谐", 4: "武器常驻调谐",
    5: "新手调谐", 6: "新手自选调谐", 7: "新手自选调谐（感恩定向调谐）",
    8: "角色新旅调谐", 9: "武器新旅调谐", 10: "角色联动调谐", 11: "武器联动调谐",
    12: "角色忆旅调谐", 13: "武器忆旅调谐",
}
DISPLAY_NAMES = {
    1: "角色活动唤取", 2: "武器活动唤取", 3: "角色常驻唤取", 4: "武器常驻唤取",
    5: "新手唤取", 6: "新手自选唤取", 7: "新手自选唤取",
    8: "角色新旅唤取", 9: "武器新旅唤取", 10: "角色联动唤取", 11: "武器联动唤取",
    12: "角色忆旅唤取", 13: "武器忆旅唤取",
}
_NAME_TO_ID: dict[str, int] = {}
for _pid, _name in API_NAMES.items():
    _NAME_TO_ID[_name] = _pid
    _NAME_TO_ID[DISPLAY_NAMES[_pid]] = _pid
_NAME_TO_ID.update({
    "角色调谐（常驻池）": 3, "武器调谐（常驻池）": 4,
    "角色精准调谐（活动池）": 1, "武器精准调谐（活动池）": 2,
})

STANDARD_CHARACTERS = {"卡卡罗", "鉴心", "安可", "维里奈", "凌阳"}
STANDARD_WEAPONS = {"千古洑流", "停驻之烟", "浩境粼光", "擎渊怒涛", "漪澜浮录"}
_NAME_TRAD = {"羅": "罗", "鑒": "鉴", "維": "维", "淵": "渊", "濤": "涛",
              "錄": "录", "駐": "驻", "煙": "烟"}
_NAME_IGNORE = set("·•・-_「」『』")


class GachaException(Exception):
    pass


class GachaApiException(GachaException):
    def __init__(self, code: int, message: str):
        super().__init__(message)
        self.code = code
        self.message = message


class GachaLinkExpired(GachaException):
    """抽卡记录链接已失效，携带区服信息用于精确提示与多区服回退。"""

    def __init__(self, region: str, uid: str = ""):
        label = region_name(region)
        suffix = "（UID {}）".format(mask_uid(uid)) if uid else ""
        super().__init__(
            "{}抽卡记录链接已失效{}。请先在游戏内重新打开「唤取 → 唤取记录」，再回来扫描同步。".format(label, suffix)
        )
        self.region = region


def _name_key(name: str) -> str:
    return "".join(
        ch for raw in (name or "").strip()
        for ch in (_NAME_TRAD.get(raw, raw),)
        if not ch.isspace() and ch not in _NAME_IGNORE
    )


def is_standard_name(name: str) -> bool:
    key = _name_key(name)
    return key in STANDARD_CHARACTERS or key in STANDARD_WEAPONS


def category_of(pool_id: int) -> int:
    if pool_id in (1, 8, 10, 12):
        return 1  # 角色活动
    if pool_id in (2, 9, 11, 13):
        return 2  # 武器活动
    if pool_id in (3, 4):
        return 3  # 常驻
    return 4      # 其他


def region_from_uid(uid: str) -> str:
    return "cn" if uid and uid[0] == "1" else "global"


def region_name(region: str) -> str:
    return "国服" if region == "cn" else "国际服"


def mask_uid(uid: str) -> str:
    return "***" + uid[-3:] if uid and len(uid) > 3 else (uid or "")


_LOG_TS_PATTERN = re.compile(r"\[(\d{4})\.(\d{2})\.(\d{2})-(\d{2})\.(\d{2})\.(\d{2}):(\d{3})\]")


def _log_link_time(text: str, pos: int) -> float:
    """从日志中链接前最近的 `[YYYY.MM.DD-HH.MM.SS:mmm]` 时间戳解析链接生成时间。"""
    window = (text or "")[max(0, pos - 4000):pos]
    last = None
    for last in _LOG_TS_PATTERN.finditer(window):
        pass
    if last is None:
        return 0.0
    year, month, day, hour, minute, second, millis = (int(g) for g in last.groups())
    try:
        return dt.datetime(year, month, day, hour, minute, second, millis * 1000).timestamp()
    except ValueError:
        return 0.0


def _parse_sync_time(value: str) -> float:
    text = (value or "").strip()
    if not text:
        return 0.0
    for fmt in ("%Y-%m-%d %H:%M:%S %z", "%Y-%m-%d %H:%M:%S"):
        try:
            parsed = dt.datetime.strptime(text, fmt)
            if parsed.tzinfo is None:
                parsed = parsed.replace(tzinfo=dt.datetime.now().astimezone().tzinfo)
            return parsed.timestamp()
        except ValueError:
            continue
    return 0.0


def link_expiry_state(account: "GachaAccount", now: float | None = None) -> tuple[str, str]:
    """估算当前账号抽卡链接的失效时间，返回 (文本, 状态: valid / expired / unknown)。"""
    created = float(getattr(account, "link_created_at", 0.0) or 0.0)
    if created <= 0:
        created = _parse_sync_time(getattr(account, "last_sync_at", ""))
    if created <= 0:
        return "", "unknown"
    expires = created + LINK_VALID_SECONDS
    current = time.time() if now is None else float(now)
    if current >= expires:
        return "已失效", "expired"
    return "预计 {} 失效".format(dt.datetime.fromtimestamp(expires).strftime("%H:%M")), "valid"


def display_pool_name(pool_id: int) -> str:
    return DISPLAY_NAMES.get(pool_id, "未知卡池")


def api_pool_name(pool_id: int) -> str:
    return API_NAMES.get(pool_id, "未知卡池")


def resolve_pool_name(raw: str, fallback: int) -> int:
    key = (raw or "").strip()
    return _NAME_TO_ID.get(key, fallback if 1 <= fallback <= 13 else 0)


@dataclass
class GachaRecord:
    pool_id: str
    pool_name: str = ""
    resource_id: int = 0
    quality: int = 0
    resource_type: str = ""
    name: str = ""
    count: int = 1
    time: str = ""
    occurrence: int = 0
    fingerprint: str = ""


@dataclass
class GachaAccount:
    uid: str
    region: str = ""
    records: list[GachaRecord] = field(default_factory=list)
    last_sync_at: str = ""
    last_attempt_at: str = ""
    last_sync_status: str = ""
    last_error: str = ""
    link_created_at: float = 0.0


@dataclass
class GachaArchive:
    accounts: list[GachaAccount] = field(default_factory=list)

    def find(self, uid: str) -> GachaAccount | None:
        return next((a for a in self.accounts if a.uid == uid), None)

    def get_or_create(self, uid: str) -> GachaAccount:
        account = self.find(uid)
        if account is None:
            account = GachaAccount(uid=uid, region=region_from_uid(uid))
            self.accounts.append(account)
        return account


@dataclass
class OwnedFiveStar:
    name: str
    resource_type: str
    resource_id: int
    count: int
    first_time: str
    last_time: str
    order: int = 0

    @property
    def is_weapon(self) -> bool:
        return is_weapon(self.resource_type)


@dataclass
class FiveStarPull:
    record: GachaRecord
    pool_id: int
    pity: int
    category: int
    is_loss: bool = False
    is_up: bool = False

    @property
    def is_weapon(self) -> bool:
        return is_weapon(self.record.resource_type)


@dataclass
class PoolPad:
    pool_id: int
    pulls: int
    last_time: str


@dataclass
class BasicStats:
    total_pulls: int = 0
    five_stars: int = 0
    four_stars: int = 0
    by_pool: dict[int, int] = field(default_factory=dict)

    @property
    def five_star_percent(self) -> float:
        return self.five_stars * 100.0 / self.total_pulls if self.total_pulls else 0.0


@dataclass
class Insights:
    basic: BasicStats = field(default_factory=BasicStats)
    five_star_pulls: list[FiveStarPull] = field(default_factory=list)
    owned: list[OwnedFiveStar] = field(default_factory=list)
    current_pity: dict[int, int] = field(default_factory=dict)
    pool_pads: list[PoolPad] = field(default_factory=list)
    latest_pool_id: int = 0
    latest_pity: int = 0
    average_pity: float = 0.0
    min_pity: int = 0
    max_pity: int = 0
    up_count: int = 0
    loss_count: int = 0
    up_5050_count: int = 0
    up_rate_percent: float = -1.0
    average_up_character_pulls: float = -1.0
    average_up_weapon_pulls: float = -1.0
    rank_title: str = "尚未出金"

    @property
    def latest(self) -> FiveStarPull | None:
        return self.five_star_pulls[-1] if self.five_star_pulls else None

    @property
    def owned_characters(self) -> int:
        return sum(1 for o in self.owned if not o.is_weapon)

    @property
    def owned_weapons(self) -> int:
        return sum(1 for o in self.owned if o.is_weapon)

    def pad_for_category(self, category: int) -> PoolPad | None:
        fallback = None
        for pad in self.pool_pads:
            if category != 0 and category_of(pad.pool_id) != category:
                continue
            if fallback is None:
                fallback = pad
            if pad.pulls > 0:
                return pad
        return fallback


def fingerprint(uid: str, rec: GachaRecord) -> str:
    source = "|".join((uid, rec.pool_id, rec.time, str(rec.resource_id), str(rec.quality), str(rec.count)))
    return hashlib.sha1(source.encode("utf-8")).hexdigest()


def _validate(rec: GachaRecord) -> None:
    try:
        pool = int(rec.pool_id)
    except (TypeError, ValueError):
        raise GachaException("记录包含未知卡池：" + str(rec.pool_id))
    if not (1 <= pool <= 13):
        raise GachaException("记录包含未知卡池：" + str(rec.pool_id))
    if rec.resource_id <= 0:
        raise GachaException("记录缺少有效资源 ID。")
    if not (1 <= rec.quality <= 5):
        raise GachaException("记录星级不在 1–5 范围内。")
    if rec.count <= 0:
        raise GachaException("记录数量必须大于 0。")
    if not (rec.name or "").strip():
        raise GachaException("记录缺少名称。")
    try:
        dt.datetime.strptime(rec.time, "%Y-%m-%d %H:%M:%S")
    except (TypeError, ValueError):
        raise GachaException("记录时间格式无效：" + str(rec.time))
    if rec.pool_name is None:
        rec.pool_name = api_pool_name(pool)
    if rec.resource_type is None:
        rec.resource_type = ""


def prepare(uid: str, records: list[GachaRecord]) -> list[GachaRecord]:
    result = []
    seen: dict[str, int] = {}
    for rec in records:
        _validate(rec)
        rec.fingerprint = fingerprint(uid, rec)
        rec.occurrence = seen.get(rec.fingerprint, 0)
        seen[rec.fingerprint] = rec.occurrence + 1
        result.append(rec)
    return result


def sort_records(records: list[GachaRecord]) -> None:
    def key(r: GachaRecord):
        try:
            pool = int(r.pool_id)
        except (TypeError, ValueError):
            pool = 99
        return (r.time, pool, r.resource_id, r.occurrence)
    records.sort(key=key)


def merge(account: GachaAccount, incoming: list[GachaRecord]) -> int:
    prepared = prepare(account.uid, incoming)
    existing: dict[str, int] = {}
    for rec in account.records:
        if not rec.fingerprint:
            rec.fingerprint = fingerprint(account.uid, rec)
        existing[rec.fingerprint] = max(existing.get(rec.fingerprint, 0), rec.occurrence + 1)
    groups: dict[str, list[GachaRecord]] = {}
    for rec in prepared:
        groups.setdefault(rec.fingerprint, []).append(rec)
    added = 0
    for fp, group in groups.items():
        have = existing.get(fp, 0)
        wanted = max(r.occurrence for r in group) + 1
        if wanted > have:
            for rec in group:
                if rec.occurrence >= have:
                    account.records.append(rec)
                    added += 1
            existing[fp] = wanted
    sort_records(account.records)
    return added


def compute_insights(account: GachaAccount | None) -> Insights:
    ins = Insights()
    if account is None:
        return ins
    basic = BasicStats()
    for rec in account.records:
        basic.total_pulls += rec.count
        if rec.quality == 5:
            basic.five_stars += rec.count
        if rec.quality == 4:
            basic.four_stars += rec.count
        try:
            pool = int(rec.pool_id)
            basic.by_pool[pool] = basic.by_pool.get(pool, 0) + rec.count
        except (TypeError, ValueError):
            pass
    ins.basic = basic

    pity: dict[int, int] = {}
    last_time: dict[int, str] = {}
    guaranteed: dict[int, bool] = {}
    owned: dict[tuple[str, str], OwnedFiveStar] = {}
    ordered = sorted(account.records, key=lambda r: (r.time, int(r.pool_id) if r.pool_id.isdigit() else 99, r.occurrence, r.resource_id))
    latest_pool = 0
    order = 0
    for rec in ordered:
        try:
            pool = int(rec.pool_id)
        except ValueError:
            pool = 0
        count = max(1, rec.count)
        pity[pool] = pity.get(pool, 0) + count
        last_time[pool] = rec.time or ""
        latest_pool = pool
        if rec.quality != 5:
            continue
        category = category_of(pool)
        standard = is_standard_name(rec.name)
        event_pool = category in (1, 2)
        is_loss = category == 1 and standard
        is_up = event_pool and not standard
        if event_pool:
            if category == 1:
                was_guaranteed = guaranteed.get(pool, False)
                if was_guaranteed:
                    guaranteed[pool] = False
                elif standard:
                    guaranteed[pool] = True
                    ins.loss_count += 1
                else:
                    guaranteed[pool] = False
                    ins.up_5050_count += 1
            if not standard:
                ins.up_count += 1
        ins.five_star_pulls.append(FiveStarPull(rec, pool, pity[pool], category, is_loss, is_up))
        pity[pool] = 0

        key = (rec.name or "", rec.resource_type or "")
        item = owned.get(key)
        if item is None:
            item = OwnedFiveStar(rec.name, rec.resource_type or "", rec.resource_id, 0,
                                 rec.time, rec.time, order)
            order += 1
            owned[key] = item
        item.count += rec.count
        if rec.time < item.first_time:
            item.first_time = rec.time
        if rec.time > item.last_time:
            item.last_time = rec.time

    ins.owned = sorted(owned.values(), key=lambda o: (-_ts(o.last_time), o.order))
    ins.latest_pool_id = latest_pool
    ins.latest_pity = pity.get(latest_pool, 0)
    for pool, pulls in pity.items():
        if pulls > 0:
            ins.current_pity[pool] = pulls
        ins.pool_pads.append(PoolPad(pool, pulls, last_time.get(pool, "")))
    ins.pool_pads.sort(key=lambda p: (-_ts(p.last_time), -p.pulls, p.pool_id))

    if ins.five_star_pulls:
        pities = [p.pity for p in ins.five_star_pulls]
        ins.average_pity = sum(pities) / len(pities)
        ins.min_pity = min(pities)
        ins.max_pity = max(pities)
        up_chars = [p.pity for p in ins.five_star_pulls if p.is_up and p.category == 1]
        up_weaps = [p.pity for p in ins.five_star_pulls if p.is_up and p.category == 2]
        if up_chars:
            ins.average_up_character_pulls = sum(up_chars) / len(up_chars)
        if up_weaps:
            ins.average_up_weapon_pulls = sum(up_weaps) / len(up_weaps)
        avg = ins.average_pity
        if avg <= 45:
            ins.rank_title = "万里挑一至尊欧皇"
        elif avg <= 52:
            ins.rank_title = "天选欧皇"
        elif avg <= 60:
            ins.rank_title = "小欧皇"
        elif avg <= 68:
            ins.rank_title = "平稳漂泊者"
        elif avg <= 75:
            ins.rank_title = "小非酋"
        else:
            ins.rank_title = "非酋本酋"
    attempts = ins.up_5050_count + ins.loss_count
    if attempts > 0:
        ins.up_rate_percent = ins.up_5050_count * 100.0 / attempts
    return ins


def _ts(value: str) -> int:
    """把 'yyyy-MM-dd HH:mm:ss' 映射为可比较的整数（避免负号 Unicode 反转）。"""
    try:
        t = dt.datetime.strptime(value, "%Y-%m-%d %H:%M:%S")
        return int(t.timestamp())
    except (TypeError, ValueError):
        return 0


# ------------------------------------------------------------------ 档案存储
class GachaStore:
    def __init__(self, root_dir: str):
        self.root_dir = root_dir
        self.data_file = os.path.join(root_dir, "gacha-data.json")
        self.backup_dir = os.path.join(root_dir, "backups")

    def load(self) -> GachaArchive:
        archive = GachaArchive()
        if not os.path.isfile(self.data_file):
            return archive
        try:
            with open(self.data_file, encoding="utf-8") as fh:
                root = json.load(fh)
        except (OSError, ValueError) as exc:
            raise GachaException("抽卡档案已损坏或不是有效 JSON。请保留 gacha-data.json 并从 backups 恢复。") from exc
        if not isinstance(root, dict) or root.get("schema") != ARCHIVE_SCHEMA:
            raise GachaException("文件不是本工具的抽卡档案。普通导出 JSON 请使用“导入 JSON”。")
        for obj in root.get("accounts") or []:
            uid = str(obj.get("uid", ""))
            if not uid:
                raise GachaException("抽卡档案中存在缺少 UID 的账号。")
            account = GachaAccount(
                uid=uid,
                region=str(obj.get("region") or region_from_uid(uid)),
                last_sync_at=str(obj.get("lastSyncAt") or ""),
                last_attempt_at=str(obj.get("lastAttemptAt") or ""),
                last_sync_status=str(obj.get("lastSyncStatus") or ""),
                last_error=str(obj.get("lastError") or ""),
                link_created_at=float(obj.get("linkCreatedAt") or 0.0),
            )
            for row in obj.get("records") or []:
                account.records.append(GachaRecord(
                    pool_id=str(row.get("poolId", "")),
                    pool_name=str(row.get("poolName") or ""),
                    resource_id=int(row.get("resourceId", 0)),
                    quality=int(row.get("qualityLevel", 0)),
                    resource_type=str(row.get("resourceType") or ""),
                    name=str(row.get("name") or ""),
                    count=int(row.get("count", 1)),
                    time=str(row.get("time") or ""),
                ))
            prepare(uid, account.records)
            sort_records(account.records)
            archive.accounts.append(account)
        return archive

    def save(self, archive: GachaArchive) -> None:
        os.makedirs(self.root_dir, exist_ok=True)
        if os.path.isfile(self.data_file):
            self._backup()
        accounts = []
        for account in sorted(archive.accounts, key=lambda a: a.uid):
            rows = [{
                "poolId": rec.pool_id,
                "poolName": rec.pool_name or "",
                "resourceId": rec.resource_id,
                "qualityLevel": rec.quality,
                "resourceType": rec.resource_type or "",
                "name": rec.name or "",
                "count": rec.count,
                "time": rec.time,
            } for rec in sorted(account.records, key=lambda r: (r.time, r.pool_id, r.resource_id, r.occurrence))]
            accounts.append({
                "uid": account.uid,
                "region": account.region or region_from_uid(account.uid),
                "lastSyncAt": account.last_sync_at or "",
                "lastAttemptAt": account.last_attempt_at or "",
                "lastSyncStatus": account.last_sync_status or "",
                "lastError": account.last_error or "",
                "linkCreatedAt": float(account.link_created_at or 0.0),
                "records": rows,
            })
        root = {
            "schema": ARCHIVE_SCHEMA,
            "version": 1,
            "updatedAt": dt.datetime.now().astimezone().isoformat(timespec="seconds"),
            "accounts": accounts,
        }
        tmp = self.data_file + ".wuwa-gacha.tmp"
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump(root, fh, ensure_ascii=False, separators=(",", ":"))
        os.replace(tmp, self.data_file)

    def _backup(self) -> None:
        os.makedirs(self.backup_dir, exist_ok=True)
        stamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S-%f")[:23]
        shutil.copy2(self.data_file, os.path.join(self.backup_dir, "gacha-data-{}.json".format(stamp)))
        backups = sorted(os.listdir(self.backup_dir))
        for name in backups[:-MAX_BACKUPS]:
            try:
                os.remove(os.path.join(self.backup_dir, name))
            except OSError:
                pass


def store_default() -> GachaStore:
    return GachaStore(os.path.join(ManagerOptions.defaults().app_root, "gacha"))


# ------------------------------------------------------------------ 官方同步
@dataclass
class GachaLink:
    player_id: str
    record_id: str
    server_id: str
    card_pool_id: str
    language: str
    raw_url: str = ""
    created_at: float = 0.0

    @property
    def region(self) -> str:
        return region_from_uid(self.player_id)

    @property
    def api_url(self) -> str:
        return CN_API_URL if self.region == "cn" else GLOBAL_API_URL


def parse_link(text: str) -> GachaLink:
    match = re.search(r"https?://[^\s\"'<>]+", text or "", re.IGNORECASE)
    if not match:
        raise GachaException("没有找到有效的抽卡链接。请粘贴官方唤取记录网页的完整 URL。")
    raw = match.group(0).rstrip(")]},;。，")
    parsed = urllib.parse.urlparse(raw)
    values: dict[str, str] = {}

    def add_pairs(query: str) -> None:
        for piece in query.lstrip("?").split("&"):
            if not piece:
                continue
            k, _, v = piece.partition("=")
            values[urllib.parse.unquote_plus(k)] = urllib.parse.unquote_plus(v)

    add_pairs(parsed.query)
    frag = parsed.fragment or ""
    if "?" in frag:
        add_pairs(frag.split("?", 1)[1])
    link = GachaLink(
        player_id=values.get("player_id", "").strip(),
        record_id=values.get("record_id", "").strip(),
        server_id=values.get("svr_id", "").strip(),
        card_pool_id=values.get("resources_id", "").strip(),
        language=values.get("lang", "").strip() or "zh-Hans",
        raw_url=raw,
    )
    if not (link.player_id and link.record_id and link.server_id and link.card_pool_id):
        raise GachaException("链接缺少必要参数（player_id、record_id、svr_id、resources_id）。请重新复制完整链接。")
    return link


def _post(url: str, body: dict, timeout: float = 15.0) -> str:
    data = json.dumps(body, separators=(",", ":")).encode("utf-8")
    req = urllib.request.Request(url, data=data, headers={
        "Content-Type": "application/json",
        "Accept": "application/json",
        "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch/1.0",
    }, method="POST")
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return resp.read().decode("utf-8")
    except urllib.error.HTTPError as exc:
        raise GachaException("官方抽卡接口返回 HTTP {}。请稍后重试。".format(exc.code)) from exc
    except urllib.error.URLError as exc:
        raise GachaException("无法连接官方抽卡接口：" + str(exc.reason)) from exc


def parse_api_response(raw: str, requested_pool: int) -> list[GachaRecord]:
    try:
        root = json.loads(raw)
    except ValueError as exc:
        raise GachaException("官方接口返回了无法解析的数据。") from exc
    if not isinstance(root, dict) or "code" not in root:
        raise GachaException("官方接口响应缺少 code。")
    code = int(root["code"])
    message = str(root.get("message") or "")
    if code != 0:
        if code == -1:
            raise GachaApiException(-1, "抽卡记录链接已失效。请先在游戏内重新打开「唤取 → 唤取记录」，再回来扫描同步。")
        raise GachaApiException(code, "官方抽卡接口错误 {}{}。".format(code, "：" + message if message else ""))
    rows = []
    for item in root.get("data") or []:
        if not isinstance(item, dict):
            continue
        pool_name = str(item.get("cardPoolType") or "")
        pool_id = resolve_pool_name(pool_name, requested_pool)
        rows.append(GachaRecord(
            pool_id=str(pool_id),
            pool_name=pool_name or api_pool_name(requested_pool),
            resource_id=int(item.get("resourceId", 0)),
            quality=int(item.get("qualityLevel", 0)),
            resource_type=str(item.get("resourceType") or ""),
            name=str(item.get("name") or ""),
            count=int(item.get("count", 1)),
            time=str(item.get("time") or ""),
        ))
    return rows


@dataclass
class SyncResult:
    uid: str
    region: str
    received: int
    added: int
    total: int
    partial: bool
    warnings: list[str] = field(default_factory=list)


def sync_from_url(store: GachaStore, url_text: str, progress=None,
                  link_time: float = 0.0) -> SyncResult:
    link = parse_link(url_text)
    all_rows: list[GachaRecord] = []
    errors: list[str] = []
    for pool in range(1, 14):
        if progress:
            progress(pool, 13)
        body = {
            "playerId": link.player_id,
            "recordId": link.record_id,
            "cardPoolId": link.card_pool_id,
            "serverId": link.server_id,
            "languageCode": link.language,
            "cardPoolType": str(pool),
        }
        try:
            raw = _post(link.api_url, body)
            all_rows.extend(parse_api_response(raw, pool))
        except GachaApiException as exc:
            if exc.code == -1:
                raise GachaLinkExpired(link.region, link.player_id) from exc
            errors.append("{} · {}：{}".format(region_name(link.region), display_pool_name(pool), exc))
        except GachaException as exc:
            errors.append("{} · {}：{}".format(region_name(link.region), display_pool_name(pool), exc))
        if pool < 13:
            time.sleep(0.07)
    if not all_rows and errors:
        raise GachaException("{}抽卡记录同步失败：未能获取任何抽卡记录。\n{}".format(
            region_name(link.region), errors[0]))
    archive = store.load()
    account = archive.get_or_create(link.player_id)
    account.region = link.region
    account.link_created_at = float(link_time or link.created_at or time.time())
    added = merge(account, all_rows)
    now = dt.datetime.now().astimezone().strftime("%Y-%m-%d %H:%M:%S %z")
    account.last_attempt_at = now
    if not errors:
        account.last_sync_at = now
        account.last_sync_status = "complete"
        account.last_error = ""
    else:
        account.last_sync_status = "partial"
        account.last_error = "；".join(errors[:4])
    store.save(archive)
    return SyncResult(link.player_id, link.region, len(all_rows), added, len(account.records), bool(errors), errors)


_URL_PATTERN = re.compile(r"https?://[^\s\"'<>]+", re.IGNORECASE)


def _looks_plain(data: bytes) -> bool:
    if not data:
        return True
    start = 3 if data[:3] == b"\xef\xbb\xbf" else 0
    if data[start:start + 2] == b"[2":
        return True
    return data[start:start + 13] == b"Log file open"


def decrypt_log(data: bytes) -> bytes:
    if len(data) < 3 or _looks_plain(data):
        return data
    return bytes(b ^ (0xA5 if (b & 1) else 0xEF) for b in data[3:])


def extract_log_links(text: str) -> list[GachaLink]:
    result = []
    for match in _URL_PATTERN.finditer(text or ""):
        candidate = match.group(0).rstrip(")]},;")
        if "/aki/gacha/index.html" not in candidate.lower() and "record_id=" not in candidate.lower():
            continue
        try:
            link = parse_link(candidate)
            link.created_at = _log_link_time(text, match.start())
            result.append(link)
        except GachaException:
            continue
    return result


def scan_game_logs() -> list[tuple[str, dt.datetime, str, GachaLink]]:
    options = ManagerOptions.defaults()
    found = []
    for region in (Region.CHINA, Region.GLOBAL):
        root = os.path.join(options.snapshot_dir(region), "Client", "Saved", "Logs")
        if not os.path.isdir(root):
            root = os.path.join(options.legacy_source_dir(region), "Client", "Saved", "Logs")
        if not os.path.isdir(root):
            continue
        try:
            logs = sorted((os.path.join(root, n) for n in os.listdir(root) if n.lower().endswith(".log")),
                          key=os.path.getmtime, reverse=True)[:12]
        except OSError:
            continue
        for path in logs:
            try:
                with open(path, "rb") as fh:
                    data = fh.read()
                text = decrypt_log(data).decode("utf-8", errors="replace")
                mtime = dt.datetime.fromtimestamp(os.path.getmtime(path))
            except OSError:
                continue
            for link in reversed(extract_log_links(text)):
                if any(f[3].player_id == link.player_id and f[3].record_id == link.record_id for f in found):
                    continue
                found.append((path, mtime, "cn" if region is Region.CHINA else "global", link))
    found.sort(key=lambda item: item[1], reverse=True)
    return found


def _latest_links_by_region(candidates: list) -> list:
    """每个区服只保留日志中最新的一个抽卡链接，按日志时间排序。"""
    seen: set[str] = set()
    ordered = []
    for item in candidates:
        region = item[3].region
        if region in seen:
            continue
        seen.add(region)
        ordered.append(item)
    return ordered


def sync_latest_from_logs(store: GachaStore, progress=None) -> SyncResult:
    candidates = scan_game_logs()
    if not candidates:
        raise GachaException(
            "未在游戏日志中找到抽卡记录链接。\n\n请先进入游戏，打开「唤取 → 唤取记录」并等页面加载一次，"
            "再点击同步（游戏可以保持运行）；如果刚打开过仍失败，可尝试直接粘贴链接同步。"
        )
    attempts = _latest_links_by_region(candidates)
    expired: list[str] = []
    failures: list[str] = []
    for _path, _mtime, _log_region, link in attempts:
        try:
            return sync_from_url(store, link.raw_url, progress, link_time=link.created_at)
        except GachaLinkExpired as exc:
            expired.append(exc.region)
        except GachaException as exc:
            first_line = str(exc).splitlines()[0] if str(exc) else "同步失败"
            failures.append("{}：{}".format(region_name(link.region), first_line))
    if len(expired) >= 2:
        raise GachaException(
            "国服和国际服的抽卡记录链接均已失效。请在游戏内分别重新打开对应区服的"
            "「唤取 → 唤取记录」，再回来扫描同步。"
        )
    if len(expired) == 1 and not failures:
        region = expired[0]
        raise GachaException(
            "{}抽卡记录链接已失效。请先在游戏内重新打开「唤取 → 唤取记录」，再回来扫描同步。".format(
                region_name(region)
            )
        )
    details = ["{}抽卡记录链接已失效".format(region_name(region)) for region in expired]
    details.extend(failures)
    raise GachaException("抽卡记录同步失败：\n" + "\n".join(details))


# ------------------------------------------------------------------ 导入导出
def _validate_uid(uid: str) -> None:
    if not re.fullmatch(r"\d{5,20}", uid or ""):
        raise GachaException("导入文件缺少有效 uid。")


def _record_from_dict(row: dict, pool_override: int | None = None) -> GachaRecord:
    if pool_override is None:
        pool_id = str(row.get("poolId", ""))
        pool_name = str(row.get("poolName") or "")
    else:
        pool_name = str(row.get("cardPoolType") or "")
        pool_id = str(resolve_pool_name(pool_name, pool_override))
    return GachaRecord(
        pool_id=pool_id, pool_name=pool_name,
        resource_id=int(row.get("resourceId", 0)),
        quality=int(row.get("qualityLevel", 0)),
        resource_type=str(row.get("resourceType") or ""),
        name=str(row.get("name") or ""),
        count=int(row.get("count", 1)),
        time=str(row.get("time") or ""),
    )


def parse_import(json_text: str) -> list[tuple[str, str, list[GachaRecord]]]:
    if not (json_text or "").strip():
        raise GachaException("导入内容为空。")
    try:
        root = json.loads(json_text)
    except ValueError as exc:
        raise GachaException("导入 JSON 格式无效。") from exc
    if not isinstance(root, dict):
        raise GachaException("无法识别的 JSON 格式。")
    schema = str(root.get("schema") or "")
    result: list[tuple[str, str, list[GachaRecord]]] = []
    if schema in (ARCHIVE_SCHEMA, BUNDLE_SCHEMA):
        for obj in root.get("accounts") or []:
            uid = str(obj.get("uid") or "")
            _validate_uid(uid)
            region = str(obj.get("region") or region_from_uid(uid))
            rows = [_record_from_dict(r) for r in (obj.get("records") or [])]
            result.append((uid, region, rows))
        return result
    if "info" in root and "list" in root:
        info = root["info"] or {}
        uid = str(info.get("uid") or "")
        _validate_uid(uid)
        rows = []
        for item in root["list"] or []:
            try:
                pool = int(str(item.get("gacha_id", "")))
            except ValueError as exc:
                raise GachaException("WaveTools 记录包含未知 gacha_id：" + str(item.get("gacha_id"))) from exc
            if not (1 <= pool <= 13):
                raise GachaException("WaveTools 记录包含未知 gacha_id：" + str(pool))
            rows.append(GachaRecord(
                pool_id=str(pool),
                pool_name=str(item.get("gacha_type") or api_pool_name(pool)),
                resource_id=int(item.get("item_id", 0)),
                quality=int(item.get("rank_type", 0)),
                resource_type=str(item.get("item_type") or ""),
                name=str(item.get("name") or ""),
                count=int(item.get("count", 1)),
                time=str(item.get("time") or ""),
            ))
        return [(uid, region_from_uid(uid), rows)]
    if "uid" in root:
        uid = str(root["uid"] or "")
        _validate_uid(uid)
        region = str(root.get("region") or "").strip()
        if region not in ("cn", "global"):
            region = region_from_uid(uid)
        rows = []
        for key, value in root.items():
            if key.lower() in ("uid", "region"):
                continue
            try:
                pool = int(key)
            except ValueError as exc:
                raise GachaException("原生导出中包含未知卡池键：" + key) from exc
            if not (1 <= pool <= 13):
                raise GachaException("原生导出中包含未知卡池键：" + key)
            for item in value or []:
                rows.append(_record_from_dict(item, pool))
        return [(uid, region, rows)]
    raise GachaException("无法识别的 JSON 格式。支持本工具导出、wuwa-gacha-tool 原生格式 {uid,\"1\":[...]}、WaveTools {info:{uid},list:[...]}。")


def import_json(store: GachaStore, json_text: str) -> tuple[int, int, list[str]]:
    parsed = parse_import(json_text)
    if not parsed:
        raise GachaException("文件中没有可导入的抽卡记录。")
    archive = store.load()
    received = added = 0
    accounts = []
    for uid, region, rows in parsed:
        account = archive.get_or_create(uid)
        if region:
            account.region = region
        added += merge(account, rows)
        received += len(rows)
        accounts.append(uid)
    store.save(archive)
    return received, added, accounts


def export_account(archive: GachaArchive, uid: str, path: str) -> int:
    account = archive.find(uid)
    if account is None:
        raise GachaException("档案中没有该 UID。")
    rows = [{
        "poolId": r.pool_id, "poolName": r.pool_name or "", "resourceId": r.resource_id,
        "qualityLevel": r.quality, "resourceType": r.resource_type or "",
        "name": r.name or "", "count": r.count, "time": r.time,
    } for r in account.records]
    parent = os.path.dirname(os.path.abspath(path))
    os.makedirs(parent, exist_ok=True)
    rows_by_pool: dict[int, list[dict]] = {}
    for r in rows:
        try:
            pool = int(r["poolId"])
        except ValueError:
            continue
        rows_by_pool.setdefault(pool, []).append(r)
    payload = {"uid": uid, "region": account.region}
    for pool in sorted(rows_by_pool):
        payload[str(pool)] = rows_by_pool[pool]
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(payload, fh, ensure_ascii=False, separators=(",", ":"))
    return len(account.records)


def export_all(archive: GachaArchive, path: str) -> int:
    if not archive.accounts:
        raise GachaException("还没有可导出的抽卡记录。")
    parent = os.path.dirname(os.path.abspath(path))
    os.makedirs(parent, exist_ok=True)
    payload = {
        "schema": BUNDLE_SCHEMA,
        "version": 1,
        "exportedAt": dt.datetime.now().astimezone().isoformat(timespec="seconds"),
        "note": "Portable pull records. Contains UID and pull data only; never contains login tokens or gacha URLs.",
        "accounts": [],
    }
    for account in sorted(archive.accounts, key=lambda a: a.uid):
        payload["accounts"].append({
            "uid": account.uid,
            "region": account.region or region_from_uid(account.uid),
            "records": [{
                "poolId": r.pool_id, "poolName": r.pool_name or "", "resourceId": r.resource_id,
                "qualityLevel": r.quality, "resourceType": r.resource_type or "",
                "name": r.name or "", "count": r.count, "time": r.time,
            } for r in account.records],
        })
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(payload, fh, ensure_ascii=False, separators=(",", ":"))
    return sum(len(a.records) for a in archive.accounts)
