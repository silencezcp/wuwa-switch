"""官方启动器实时账号读取（移植自 src/Account.cs）。

只读本机 WebView2 Local Storage（LevelDB）中的会话，并通过官方 SDK 接口查询实时角色数据；
不会修改官方启动器文件。
"""

from __future__ import annotations

import json
import math
import os
import re
import struct
import time
import urllib.error
import urllib.request
from dataclasses import dataclass, field
from datetime import datetime

from .region import Region, region_key
from .settings import data_file

GLOBAL_ENDPOINT = "https://pc-launcher-sdk-api.kurogame.net/game/queryRole"
CHINA_ENDPOINT = "https://pc-launcher-sdk-api.kurogame.com/game/queryRole"
TABLE_MAGIC = b"\x57\xfb\x80\x8b\x24\x75\x47\xdb"
ACCOUNT_CACHE_SCHEMA = "wuwa-switch-account-cache"
ACCOUNT_CACHE_NAME = "account-cache.json"


class AccountException(Exception):
    pass


# --------------------------------------------------------------------------- LevelDB 只读解析
def _read_varint(data: bytes, pos: int, end: int) -> tuple[int, int]:
    result = 0
    shift = 0
    while pos < end and shift <= 63:
        b = data[pos]
        pos += 1
        result |= (b & 0x7F) << shift
        if not (b & 0x80):
            return result, pos
        shift += 7
    raise ValueError("无效的 varint")


def _read_file_shared(path: str) -> bytes:
    with open(path, "rb") as handle:
        return handle.read()


def _file_number(path: str) -> int:
    stem = os.path.splitext(os.path.basename(path))[0]
    return int(stem) if stem.isdigit() else 0


def _apply(state: dict[str, tuple[int, bool, bytes | None]], key: bytes, seq: int, deleted: bool, value: bytes | None) -> None:
    ident = key.hex()
    existing = state.get(ident)
    if existing is not None and existing[0] >= seq:
        return
    state[ident] = (seq, deleted, value)


def _apply_write_batch(data: bytes, offset: int, length: int, state: dict) -> None:
    pos, end = offset, offset + length
    if end - pos < 12:
        return
    sequence = struct.unpack_from("<Q", data, pos)[0]
    pos += 8
    count = struct.unpack_from("<i", data, pos)[0]
    pos += 4
    for i in range(count):
        if pos >= end:
            return
        tag = data[pos]
        pos += 1
        key_length, pos = _read_varint(data, pos, end)
        if key_length < 0 or pos + key_length > end:
            return
        key = data[pos:pos + key_length]
        pos += key_length
        value = None
        if tag == 1:
            value_length, pos = _read_varint(data, pos, end)
            if value_length < 0 or pos + value_length > end:
                return
            value = data[pos:pos + value_length]
            pos += value_length
        _apply(state, key, sequence + i, tag == 0, value)


def _read_log(data: bytes, state: dict) -> None:
    block_size = 32768
    pos = 0
    fragments: bytearray | None = None
    while pos + 7 <= len(data):
        block_left = block_size - (pos % block_size)
        if block_left < 7:
            pos += block_left
            continue
        length = data[pos + 4] | (data[pos + 5] << 8)
        rec_type = data[pos + 6]
        pos += 7
        if rec_type == 0 and length == 0:
            pos += max(0, block_left - 7)
            continue
        if length > block_left - 7 or pos + length > len(data):
            break
        chunk = data[pos:pos + length]
        if rec_type == 1:
            _apply_write_batch(chunk, 0, length, state)
        elif rec_type == 2:
            fragments = bytearray(chunk)
        elif rec_type == 3 and fragments is not None:
            fragments.extend(chunk)
        elif rec_type == 4 and fragments is not None:
            fragments.extend(chunk)
            _apply_write_batch(bytes(fragments), 0, len(fragments), state)
            fragments = None
        pos += length


def _snappy_decompress(data: bytes) -> bytes:
    pos = 0
    length, pos = _read_varint(data, pos, len(data))
    output = bytearray()
    while pos < len(data):
        tag = data[pos]
        pos += 1
        kind = tag & 3
        if kind == 0:
            chunk_len = tag >> 2
            if chunk_len < 60:
                chunk_len += 1
            else:
                nbytes = chunk_len - 59
                chunk_len = int.from_bytes(data[pos:pos + nbytes], "little") + 1
                pos += nbytes
            output.extend(data[pos:pos + chunk_len])
            pos += chunk_len
        else:
            if kind == 1:
                if pos >= len(data):
                    raise ValueError("Snappy copy 无效")
                copy_len = 4 + ((tag >> 2) & 7)
                offset = ((tag & 0xE0) << 3) | data[pos]
                pos += 1
            elif kind == 2:
                copy_len = 1 + (tag >> 2)
                offset = data[pos] | (data[pos + 1] << 8)
                pos += 2
            else:
                copy_len = 1 + (tag >> 2)
                offset = int.from_bytes(data[pos:pos + 4], "little")
                pos += 4
            if offset <= 0 or offset > len(output):
                raise ValueError("Snappy 回溯距离无效")
            start = len(output) - offset
            for i in range(copy_len):
                output.append(output[start + i])
    if len(output) != length:
        raise ValueError("Snappy 解压长度不匹配")
    return bytes(output)


def _read_block_entries(raw: bytes) -> list[tuple[bytes, bytes]]:
    if len(raw) < 4:
        raise ValueError("LevelDB block 太短")
    restart_count = struct.unpack_from("<i", raw, len(raw) - 4)[0]
    data_end = len(raw) - 4 - restart_count * 4
    if data_end < 0:
        raise ValueError("LevelDB restart 区无效")
    entries: list[tuple[bytes, bytes]] = []
    pos = 0
    previous = b""
    while pos < data_end:
        shared, pos = _read_varint(raw, pos, data_end)
        nonshared, pos = _read_varint(raw, pos, data_end)
        value_length, pos = _read_varint(raw, pos, data_end)
        if shared > len(previous) or pos + nonshared + value_length > data_end:
            raise ValueError("LevelDB block entry 无效")
        key = previous[:shared] + raw[pos:pos + nonshared]
        pos += nonshared
        value = raw[pos:pos + value_length]
        pos += value_length
        entries.append((key, value))
        previous = key
    return entries


def _read_block(table: bytes, offset: int, size: int) -> bytes:
    if offset < 0 or size < 0 or offset + size + 5 > len(table):
        raise ValueError("LevelDB block 范围无效")
    compression = table[offset + size]
    chunk = table[offset:offset + size]
    if compression == 0:
        return chunk
    if compression == 1:
        return _snappy_decompress(chunk)
    raise ValueError("不支持的 LevelDB 压缩类型")


def _read_table(table: bytes, state: dict) -> None:
    if len(table) < 48 or table[-8:] != TABLE_MAGIC:
        return
    footer = len(table) - 48
    pos = footer
    # LevelDB footer: metaindex handle(offset,size) + index handle(offset,size) + padding
    _, pos = _read_varint(table, pos, footer + 40)
    _, pos = _read_varint(table, pos, footer + 40)
    index_offset, pos = _read_varint(table, pos, footer + 40)
    index_size, _ = _read_varint(table, pos, footer + 40)
    for _, handle in _read_block_entries(_read_block(table, index_offset, index_size)):
        data_offset, n = _read_varint(handle, 0, len(handle))
        data_size, _ = _read_varint(handle, n, len(handle))
        for key, value in _read_block_entries(_read_block(table, data_offset, data_size)):
            if len(key) < 8:
                continue
            trailer = int.from_bytes(key[-8:], "little")
            kind = trailer & 0xFF
            sequence = trailer >> 8
            user_key = key[:-8]
            _apply(state, user_key, sequence, kind == 0, value if kind == 1 else None)


def read_leveldb_latest(directory: str) -> dict[bytes, bytes]:
    if not os.path.isdir(directory):
        return {}
    files = sorted(
        (os.path.join(directory, name) for name in os.listdir(directory)
         if name.lower().endswith((".ldb", ".sst", ".log"))),
        key=lambda p: (_file_number(p), p.lower()),
    )
    state: dict[str, tuple[int, bool, bytes | None]] = {}
    for path in files:
        try:
            data = _read_file_shared(path)
        except OSError:
            continue
        try:
            if path.lower().endswith(".log"):
                _read_log(data, state)
            else:
                _read_table(data, state)
        except Exception:  # noqa: BLE001 - WebView 可能正在追加 WAL
            continue
    return {bytes.fromhex(ident): value for ident, (_, deleted, value) in state.items() if not deleted and value is not None}


# --------------------------------------------------------------------------- 数据模型
@dataclass
class BattlePass:
    level: int = 0
    week_exp: int = 0
    week_max_exp: int = 0
    exp: int = 0
    exp_limit: int = 0


@dataclass
class AccountData:
    name: str = ""
    player_id: int = 0
    level: int = 0
    world_level: int = 0
    energy: int = 0
    max_energy: int = 240
    energy_recover_time: int = 0
    store_energy: int = 0
    max_store_energy: int = 480
    liveness: int = 0
    liveness_max: int = 100
    battle_pass: BattlePass = field(default_factory=BattlePass)
    as_of_unix_ms: int = 0

    @classmethod
    def parse(cls, inner: dict, as_of_ms: int) -> "AccountData":
        b = inner.get("Base") or {}
        bp = inner.get("BattlePass") or {}
        return cls(
            name=str(b.get("Name") or ""),
            player_id=int(b.get("Id") or 0),
            level=int(b.get("Level") or 0),
            world_level=int(b.get("WorldLevel") or 0),
            energy=int(b.get("Energy") or 0),
            max_energy=int(b.get("MaxEnergy") or 240),
            energy_recover_time=int(b.get("EnergyRecoverTime") or 0),
            store_energy=int(b.get("StoreEnergy") or 0),
            max_store_energy=int(b.get("MaxStoreEnergy") or 480),
            liveness=int(b.get("Liveness") or 0),
            liveness_max=int(b.get("LivenessMaxCount") or 100),
            battle_pass=BattlePass(
                level=int(bp.get("Level") or 0),
                week_exp=int(bp.get("WeekExp") or 0),
                week_max_exp=int(bp.get("WeekMaxExp") or 0),
                exp=int(bp.get("Exp") or 0),
                exp_limit=int(bp.get("ExpLimit") or 0),
            ),
            as_of_unix_ms=int(as_of_ms or 0),
        )

    def predicted_energy(self, now_ms: int) -> int:
        if self.energy >= self.max_energy:
            return self.max_energy
        if self.energy_recover_time <= self.as_of_unix_ms or self.as_of_unix_ms <= 0:
            return self.energy
        if now_ms >= self.energy_recover_time:
            return self.max_energy
        fraction = max(0.0, (now_ms - self.as_of_unix_ms) / (self.energy_recover_time - self.as_of_unix_ms))
        gained = math.floor((self.max_energy - self.energy) * fraction)
        return min(self.max_energy, self.energy + max(0, gained))


@dataclass
class AccountSnapshot:
    region: Region
    data: AccountData
    is_live: bool = True
    refreshed_at: str = ""


@dataclass
class LauncherSession:
    launcher_client_id: str
    app_id: str
    oauth_code_encoded: str
    cuid: str
    player_id: str
    region: str
    cached: AccountData | None = None

    @property
    def can_refresh_live(self) -> bool:
        return bool(self.oauth_code_encoded and self.player_id and self.region)

    @property
    def region_enum(self) -> Region:
        return Region.CHINA if self.app_id == "10003" or self.region.upper() in ("CN", "CHINA") else Region.GLOBAL


# --------------------------------------------------------------------------- 会话与实时查询
def _decode_storage_string(value: bytes) -> str:
    if not value:
        return ""
    if value[0] == 0:
        return value[1:].decode("utf-16-le", "replace")
    return value[1:].decode("utf-8", "replace")


def decode_oauth_code(encoded: str) -> str:
    return "".join(chr(ord(ch) ^ 0x05) for ch in (encoded or ""))


def read_candidates() -> list[LauncherSession]:
    appdata = os.environ.get("APPDATA", "")
    clients = ("C50004", "C10003")
    found: list[LauncherSession] = []
    for client in clients:
        directory = os.path.join(
            appdata, "KRLauncher", client, "KRWebViewUserData", "EBWebView",
            "Default", "Local Storage", "leveldb",
        )
        raw = read_leveldb_latest(directory)
        entries: dict[str, str] = {}
        for key, value in raw.items():
            full_key = key.decode("utf-8", "replace")
            index = full_key.find("launcher/")
            if index >= 0:
                entries[full_key[index:]] = _decode_storage_string(value)
        prefix = "launcher/selected-account/"
        for key, value in entries.items():
            if not key.startswith(prefix):
                continue
            try:
                suffix = key[len(prefix):]
                account_obj = json.loads(value)
                character_key = "launcher/selected-character/" + suffix
                base_key = "launcher/character-base/" + suffix
                session = LauncherSession(
                    launcher_client_id=client,
                    app_id="50004" if client == "C50004" else ("10003" if client == "C10003" else suffix),
                    oauth_code_encoded=str(account_obj.get("oauthCode") or ""),
                    cuid=str(account_obj.get("cuid") or ""),
                    player_id="",
                    region="",
                )
                if character_key in entries:
                    char_obj = json.loads(entries[character_key])
                    session.region = str(char_obj.get("region") or "")
                    game = char_obj.get("game") or {}
                    if isinstance(game, dict):
                        session.player_id = str(game.get("roleId") or "")
                cached = None
                if base_key in entries:
                    base_obj = json.loads(entries[base_key])
                    cached = AccountData.parse(base_obj, int(base_obj.get("timestamp") or 0))
                    if not session.player_id:
                        session.player_id = str(cached.player_id)
                if cached is not None and cached.player_id > 0 and cached.name and cached.max_energy > 0:
                    session.cached = cached
                    found.append(session)
            except Exception:  # noqa: BLE001 - 忽略损坏的会话条目
                continue
    found.sort(key=lambda s: s.cached.as_of_unix_ms if s.cached else 0, reverse=True)
    return found


def _post_json(url: str, payload: dict, timeout: int = 12) -> dict:
    body = json.dumps(payload, separators=(",", ":")).encode("utf-8")
    req = urllib.request.Request(
        url, data=body,
        headers={
            "Content-Type": "application/json",
            "Accept": "application/json",
            "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch/1.0",
        },
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return json.loads(resp.read().decode("utf-8"))
    except urllib.error.HTTPError as exc:
        raise AccountException("官方账号接口返回 HTTP {}。".format(exc.code)) from exc
    except urllib.error.URLError as exc:
        raise AccountException("无法连接官方账号接口：" + str(exc.reason)) from exc


def refresh_session(session: LauncherSession) -> AccountSnapshot:
    if not session.can_refresh_live:
        raise AccountException("官方启动器只留下了离线快照，缺少实时查询所需的会话。请重新打开并登录官方启动器。")
    endpoint = CHINA_ENDPOINT if session.app_id == "10003" else GLOBAL_ENDPOINT
    oauth = decode_oauth_code(session.oauth_code_encoded)
    last_error: Exception | None = None
    for attempt in range(6):
        try:
            url = endpoint + "?_t=" + str(int(time.time()))
            root = _post_json(url, {
                "oauthCode": oauth,
                "playerId": session.player_id,
                "region": session.region,
            })
            code = int(root.get("code") or 0)
            message = str(root.get("message") or "")
            if code == 1005:
                time.sleep(0.6 + attempt * 0.5)
                last_error = AccountException("官方数据正在同步，请稍后重试。")
                continue
            if code == 1001:
                raise AccountException("官方登录会话已过期。请重新打开官方启动器并进入账号首页。")
            if code != 0:
                raise AccountException("官方账号接口返回 {}{}。".format(code, "：" + message if message else ""))
            data = root.get("data") or {}
            value = data.get(session.region)
            if value is None:
                raise AccountException("官方接口响应中没有所选区服 " + session.region + " 的数据。")
            inner = json.loads(value) if isinstance(value, str) else value
            timestamp = int(root.get("timestamp") or int(time.time() * 1000))
            return AccountSnapshot(
                region=session.region_enum,
                data=AccountData.parse(inner, timestamp),
                is_live=True,
                refreshed_at=datetime.now().strftime("%H:%M:%S"),
            )
        except AccountException:
            raise
        except Exception as exc:  # noqa: BLE001
            last_error = exc
            break
    raise AccountException(str(last_error or "无法读取实时账号数据。"))


def cache_path(app_root: str | None = None) -> str:
    root = app_root or os.environ.get("WUWA_SWITCH_HOME") or r"E:\WuWa Switch"
    return data_file(root, ACCOUNT_CACHE_NAME)


def _entry_from_snapshot(snapshot: AccountSnapshot) -> dict:
    d = snapshot.data
    bp = d.battle_pass
    return {
        "is_live": bool(snapshot.is_live),
        "refreshed_at": snapshot.refreshed_at,
        "saved_unix_ms": int(time.time() * 1000),
        "data": {
            "name": d.name,
            "player_id": d.player_id,
            "level": d.level,
            "world_level": d.world_level,
            "energy": d.energy,
            "max_energy": d.max_energy,
            "energy_recover_time": d.energy_recover_time,
            "store_energy": d.store_energy,
            "max_store_energy": d.max_store_energy,
            "liveness": d.liveness,
            "liveness_max": d.liveness_max,
            "battle_pass": {
                "level": bp.level,
                "week_exp": bp.week_exp,
                "week_max_exp": bp.week_max_exp,
                "exp": bp.exp,
                "exp_limit": bp.exp_limit,
            },
            "as_of_unix_ms": d.as_of_unix_ms,
        },
    }


def _snapshot_from_entry(region: Region, entry: dict) -> AccountSnapshot | None:
    if not isinstance(entry, dict):
        return None
    raw = entry.get("data")
    if not isinstance(raw, dict):
        return None
    try:
        bp = raw.get("battle_pass") or {}
        data = AccountData(
            name=str(raw.get("name") or ""),
            player_id=int(raw.get("player_id") or 0),
            level=int(raw.get("level") or 0),
            world_level=int(raw.get("world_level") or 0),
            energy=int(raw.get("energy") or 0),
            max_energy=int(raw.get("max_energy") or 240),
            energy_recover_time=int(raw.get("energy_recover_time") or 0),
            store_energy=int(raw.get("store_energy") or 0),
            max_store_energy=int(raw.get("max_store_energy") or 480),
            liveness=int(raw.get("liveness") or 0),
            liveness_max=int(raw.get("liveness_max") or 100),
            battle_pass=BattlePass(
                level=int(bp.get("level") or 0),
                week_exp=int(bp.get("week_exp") or 0),
                week_max_exp=int(bp.get("week_max_exp") or 0),
                exp=int(bp.get("exp") or 0),
                exp_limit=int(bp.get("exp_limit") or 0),
            ),
            as_of_unix_ms=int(raw.get("as_of_unix_ms") or 0),
        )
    except (TypeError, ValueError):
        return None
    if data.player_id <= 0 or not data.name or data.max_energy <= 0:
        return None
    return AccountSnapshot(
        region=region,
        data=data,
        is_live=bool(entry.get("is_live", False)),
        refreshed_at=str(entry.get("refreshed_at") or ""),
    )


def _load_cache_doc(path: str) -> dict:
    try:
        with open(path, "r", encoding="utf-8") as handle:
            doc = json.load(handle)
    except (OSError, ValueError):
        return {}
    if not isinstance(doc, dict) or doc.get("schema") != ACCOUNT_CACHE_SCHEMA:
        return {}
    snapshots = doc.get("snapshots")
    return snapshots if isinstance(snapshots, dict) else {}


def load_cached_snapshot(region: Region, cache_file: str | None = None) -> AccountSnapshot | None:
    """快速读取本地持久化的账号快照（供界面启动时立即显示）。"""
    snapshots = _load_cache_doc(cache_file or cache_path())
    return _snapshot_from_entry(region, snapshots.get(region_key(region), {}))


def save_cached_snapshot(snapshot: AccountSnapshot, cache_file: str | None = None) -> None:
    target = cache_file or cache_path()
    snapshots = _load_cache_doc(target)
    snapshots[region_key(snapshot.region)] = _entry_from_snapshot(snapshot)
    doc = {"schema": ACCOUNT_CACHE_SCHEMA, "snapshots": snapshots}
    try:
        os.makedirs(os.path.dirname(target) or ".", exist_ok=True)
        tmp = target + ".tmp"
        with open(tmp, "w", encoding="utf-8") as handle:
            json.dump(doc, handle, ensure_ascii=False, indent=2)
        os.replace(tmp, target)
    except OSError:
        pass


def snapshot_for(
    region: Region, allow_live: bool = True, cache_file: str | None = None,
) -> AccountSnapshot | None:
    """返回所选区服的账号快照。

    优先实时查询；失败时取官方启动器离线快照与本地持久化快照中较新的一份。
    实时数据与离线回退都会写入本地缓存，供下次启动立即显示。
    """
    candidates = [s for s in read_candidates() if s.region_enum is region]
    session = candidates[0] if candidates else None
    attempted_live = bool(allow_live and session is not None and session.can_refresh_live)
    if attempted_live:
        try:
            snapshot = refresh_session(session)
            save_cached_snapshot(snapshot, cache_file)
            return snapshot
        except Exception:  # noqa: BLE001 - 实时失败时改用离线快照
            pass
    local = load_cached_snapshot(region, cache_file)
    offline: AccountSnapshot | None = None
    if session is not None and session.cached is not None:
        stamp = (
            datetime.fromtimestamp(session.cached.as_of_unix_ms / 1000).strftime("%H:%M:%S")
            if session.cached.as_of_unix_ms > 0 else ""
        )
        offline = AccountSnapshot(region=region, data=session.cached, is_live=False, refreshed_at=stamp)
    if offline is not None and (local is None or offline.data.as_of_unix_ms >= local.data.as_of_unix_ms):
        save_cached_snapshot(offline, cache_file)
        return offline
    if local is not None and attempted_live:
        # 本次实时刷新失败，标记为离线回退而不沿用旧的“实时数据”状态
        return AccountSnapshot(
            region=local.region, data=local.data, is_live=False, refreshed_at=local.refreshed_at,
        )
    return local
