"""缩短 pyappify 启动器「自动启动客户端」前的固定等待时间。

pyappify 启动器在自动启动已安装的应用前会硬编码等待 10 秒
（日志：Scheduling auto-start for '...' in 10 seconds.）。
实际等待由自动启动异步任务里的下面几条指令构造「当前时间 + 10 秒」：

    lea rsi, [rsp + 0x60]          ; 48 8d 74 24 60
    mov edx, 0xa                   ; ba 0a 00 00 00   <-- 秒数
    mov rcx, rsi                   ; 48 89 f1
    xor r8d, r8d                   ; 45 31 c0

打包时对 dist 中的 WuWa-Switch.exe 调用，把等待缩短为 1 秒，
避免每次自动启动客户端都多等 10 秒。

用法：
    python tools/patch_launcher.py <launcher.exe> [seconds]
"""

from __future__ import annotations

import struct
import sys

_PREFIX = bytes.fromhex("488d742460ba")  # lea rsi, [rsp+0x60]; mov edx, imm32
_SUFFIX = bytes.fromhex("4889f14531c0")  # mov rcx, rsi; xor r8d, r8d
_IMM_OFFSET = len(_PREFIX)
_MAX_SECONDS = 0x7FFFFFFF


def patch_launcher(path: str, seconds: int = 1) -> bool:
    if not 0 <= seconds <= _MAX_SECONDS:
        raise ValueError(f"seconds 必须在 0..{_MAX_SECONDS} 之间")
    with open(path, "rb") as fh:
        data = bytearray(fh.read())
    hits = []
    start = 0
    while True:
        idx = data.find(_PREFIX, start)
        if idx < 0:
            break
        start = idx + 1
        if data[idx + _IMM_OFFSET + 4:idx + _IMM_OFFSET + 4 + len(_SUFFIX)] == _SUFFIX:
            hits.append(idx)
    if len(hits) != 1:
        raise RuntimeError(f"未能在 {path} 中唯一定位自动启动延迟指令（匹配 {len(hits)} 处）")
    imm = hits[0] + _IMM_OFFSET
    new_bytes = struct.pack("<I", seconds)
    if bytes(data[imm:imm + 4]) == new_bytes:
        return False
    data[imm:imm + 4] = new_bytes
    with open(path, "wb") as fh:
        fh.write(data)
    return True


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print(__doc__)
        return 2
    path = argv[1]
    seconds = int(argv[2]) if len(argv) >= 3 else 1
    try:
        changed = patch_launcher(path, seconds)
    except Exception as exc:  # noqa: BLE001
        print(f"patch_launcher failed: {exc}", file=sys.stderr)
        return 1
    print(f"launcher auto-start delay = {seconds}s ({'patched' if changed else 'already patched'}): {path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
