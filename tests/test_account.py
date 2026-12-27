"""账号读取回归测试：Snappy 重叠回溯拷贝与 LevelDB 表 footer 解析。"""

from __future__ import annotations

import struct

from wuwa_switch import account


def test_snappy_overlapping_copy():
    # 字面量 "ab" + copy(offset=2, len=6) => "abababab"
    data = b"\x08\x04ab\x16\x02\x00"
    assert account._snappy_decompress(data) == b"abababab"
    # 字面量 "a" + copy1(offset=1, len=5) => "aaaaaa"
    data = b"\x06\x00a\x05\x01"
    assert account._snappy_decompress(data) == b"aaaaaa"


def _block(entries: list[tuple[bytes, bytes]]) -> bytes:
    raw = bytearray()
    previous = b""
    for key, value in entries:
        shared = 0
        while shared < min(len(previous), len(key)) and previous[shared] == key[shared]:
            shared += 1
        raw.append(shared)
        raw.append(len(key) - shared)
        raw.append(len(value))
        raw += key[shared:]
        raw += value
        previous = key
    raw += struct.pack("<ii", 0, 1)  # restart offset 0，restart count 1
    return bytes(raw) + b"\x00" + b"\x00\x00\x00\x00"


def test_read_table_footer_handles():
    user_key = b"_file://\x00\x01launcher/selected-account/demo"
    value = b"session"
    internal_key = user_key + struct.pack("<Q", (7 << 8) | 1)
    data_block = _block([(internal_key, value)])
    data_size = len(data_block) - 5
    index_block = _block([(b"last", bytes([0, data_size]))])
    index_offset = len(data_block)
    index_size = len(index_block) - 5
    footer = bytearray()
    footer += bytes([0, 0])  # metaindex handle（未使用）
    footer += bytes([index_offset, index_size])
    footer += b"\x00" * (40 - len(footer))
    footer += account.TABLE_MAGIC
    table = data_block + index_block + footer

    state: dict = {}
    account._read_table(table, state)
    assert state[user_key.hex()][2] == value


def _sample_snapshot(region, *, stamp_ms=1_798_000_000_000, is_live=True, name="silence"):
    data = account.AccountData(
        name=name,
        player_id=105047899,
        level=80,
        world_level=8,
        energy=8,
        max_energy=240,
        energy_recover_time=stamp_ms + 3600_000,
        store_energy=0,
        max_store_energy=480,
        liveness=100,
        liveness_max=100,
        battle_pass=account.BattlePass(level=11, week_exp=9700, week_max_exp=12000, exp=100, exp_limit=1000),
        as_of_unix_ms=stamp_ms,
    )
    return account.AccountSnapshot(region=region, data=data, is_live=is_live, refreshed_at="01:32:35")


def test_snapshot_cache_roundtrip(tmp_path):
    cache_file = str(tmp_path / "account-cache.json")
    assert account.load_cached_snapshot(account.Region.CHINA, cache_file) is None

    snap = _sample_snapshot(account.Region.CHINA)
    account.save_cached_snapshot(snap, cache_file)
    loaded = account.load_cached_snapshot(account.Region.CHINA, cache_file)
    assert loaded is not None
    assert loaded.is_live is True
    assert loaded.refreshed_at == "01:32:35"
    assert loaded.data == snap.data
    assert account.load_cached_snapshot(account.Region.GLOBAL, cache_file) is None

    # 另一区服独立保存，不互相覆盖
    global_snap = _sample_snapshot(account.Region.GLOBAL, name="other")
    account.save_cached_snapshot(global_snap, cache_file)
    assert account.load_cached_snapshot(account.Region.CHINA, cache_file).data.name == "silence"
    assert account.load_cached_snapshot(account.Region.GLOBAL, cache_file).data.name == "other"

    # 损坏文件按无缓存处理
    with open(cache_file, "w", encoding="utf-8") as handle:
        handle.write("{broken")
    assert account.load_cached_snapshot(account.Region.CHINA, cache_file) is None


def test_snapshot_for_uses_local_cache_without_launcher(tmp_path, monkeypatch):
    cache_file = str(tmp_path / "account-cache.json")
    snap = _sample_snapshot(account.Region.CHINA)
    account.save_cached_snapshot(snap, cache_file)
    monkeypatch.setattr(account, "read_candidates", lambda: [])

    loaded = account.snapshot_for(account.Region.CHINA, allow_live=True, cache_file=cache_file)
    assert loaded is not None
    assert loaded.data == snap.data
    assert loaded.is_live is True  # 尚未尝试实时刷新


def test_snapshot_for_prefers_newer_source_and_falls_back_offline(tmp_path, monkeypatch):
    cache_file = str(tmp_path / "account-cache.json")
    local = _sample_snapshot(account.Region.CHINA, stamp_ms=2_000_000_000_000, is_live=True)
    account.save_cached_snapshot(local, cache_file)
    older = account.AccountData(name="old", player_id=1, max_energy=240, as_of_unix_ms=1_000_000_000_000)
    session = account.LauncherSession(
        launcher_client_id="C10003", app_id="10003", oauth_code_encoded="abc",
        cuid="c", player_id="105047899", region="China", cached=older,
    )
    monkeypatch.setattr(account, "read_candidates", lambda: [session])

    def _fail(_session):
        raise account.AccountException("网络不可用")

    monkeypatch.setattr(account, "refresh_session", _fail)
    loaded = account.snapshot_for(account.Region.CHINA, allow_live=True, cache_file=cache_file)
    assert loaded is not None
    assert loaded.data.name == "silence"  # 本地缓存比官方启动器快照新
    assert loaded.is_live is False  # 缺少会话无法实时刷新，回退为离线缓存状态


def test_snapshot_for_saves_live_result(tmp_path, monkeypatch):
    cache_file = str(tmp_path / "account-cache.json")
    session = account.LauncherSession(
        launcher_client_id="C10003", app_id="10003", oauth_code_encoded="abc",
        cuid="c", player_id="105047899", region="China",
    )
    monkeypatch.setattr(account, "read_candidates", lambda: [session])
    live = _sample_snapshot(account.Region.CHINA, stamp_ms=3_000_000_000_000)
    monkeypatch.setattr(account, "refresh_session", lambda _s: live)

    result = account.snapshot_for(account.Region.CHINA, allow_live=True, cache_file=cache_file)
    assert result is live
    saved = account.load_cached_snapshot(account.Region.CHINA, cache_file)
    assert saved is not None and saved.is_live is True and saved.data == live.data
