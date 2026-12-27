"""原版内嵌抽卡图标包（WWGI）读取与 QPixmap 缓存。"""

from __future__ import annotations

import os
import struct

from PySide6.QtGui import QPixmap

_SIMPLIFY = {
    "婭": "娅", "羅": "罗", "爾": "尔", "維": "维", "萊": "莱", "澤": "泽",
    "諾": "诺", "貝": "贝", "薩": "萨", "緹": "缇", "賽": "赛", "麗": "丽",
    "絲": "丝", "蘭": "兰", "瑪": "玛", "倫": "伦", "馮": "冯", "蓋": "盖",
}
_IGNORE = set("·•・-—–_「」『』\"'“”")


def _normalize(name: str) -> str:
    out = []
    for ch in (name or "").strip():
        ch = _SIMPLIFY.get(ch, ch)
        if ch.isspace() or ch in _IGNORE:
            continue
        out.append(ch)
    return "".join(out)


def is_weapon(resource_type: str) -> bool:
    value = resource_type or ""
    return "武器" in value or "weapon" in value.lower()


class GachaIcons:
    def __init__(self, pack_path: str):
        self._by_name: dict[str, tuple[str, bool, bytes]] = {}
        self._by_normalized: dict[str, str] = {}
        self._cache: dict[str, QPixmap] = {}
        self.load_error = ""
        self._load(pack_path)

    def _load(self, path: str) -> None:
        if not os.path.isfile(path):
            self.load_error = "缺少内嵌图标资源 " + path
            return
        try:
            with open(path, "rb") as fh:
                data = fh.read()
            if data[:4] != b"WWGI":
                raise ValueError("图标资源标记无效")
            magic, version, count = struct.unpack_from("<4sii", data, 0)
            if version != 1 or not (0 <= count <= 1024):
                raise ValueError("图标资源版本或数量异常")
            pos = 12
            for _ in range(count):
                (name_len,) = struct.unpack_from("<H", data, pos)
                pos += 2
                if not (0 < name_len <= 512):
                    raise ValueError("图标名称长度异常")
                name = data[pos:pos + name_len].decode("utf-8").strip()
                pos += name_len
                weapon = data[pos] == 1
                pos += 1
                width, height, length = struct.unpack_from("<HHI", data, pos)
                pos += 8
                png = data[pos:pos + length]
                pos += length
                if not name or not (0 < length <= 4 * 1024 * 1024) or len(png) != length:
                    raise ValueError("图标条目异常")
                self._by_name[name] = (name, weapon, png)
                key = _normalize(name)
                if key and key not in self._by_normalized:
                    self._by_normalized[key] = name
        except Exception as exc:  # noqa: BLE001 - 资源损坏时降级为文字占位
            self._by_name.clear()
            self._by_normalized.clear()
            self.load_error = str(exc)

    def resolve(self, name: str, resource_type: str = "") -> str | None:
        if not name or not name.strip() or not self._by_name:
            return None
        trimmed = name.strip()
        if trimmed in self._by_name:
            return trimmed
        key = _normalize(trimmed)
        canonical = self._by_normalized.get(key)
        if canonical:
            return canonical
        if key.startswith("漂泊者"):
            suffix = key[3:]
            for gender in ("女", "男"):
                candidate = "漂泊者" + gender + (suffix or "衍射")
                canonical = self._by_normalized.get(candidate)
                if canonical:
                    return canonical
            for item in self._by_name:
                if _normalize(item).startswith("漂泊者"):
                    return item
        return None

    def get(self, name: str, resource_type: str = "") -> QPixmap | None:
        canonical = self.resolve(name, resource_type)
        if canonical is None:
            return None
        pix = self._cache.get(canonical)
        if pix is not None:
            return pix if not pix.isNull() else None
        png = self._by_name[canonical][2]
        pix = QPixmap()
        if pix.loadFromData(png, "PNG"):
            self._cache[canonical] = pix
            return pix
        return None


_icons: GachaIcons | None = None


def get_icons() -> GachaIcons:
    global _icons
    if _icons is None:
        root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
        _icons = GachaIcons(os.path.join(root, "assets", "gacha", "gacha-icons.bin"))
    return _icons
