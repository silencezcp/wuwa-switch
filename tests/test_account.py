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
