"""原版 C# 界面共用的设计坐标、调色板、字体与 QPainter 绘制工具。"""

from __future__ import annotations

import math

from PySide6.QtCore import QPointF, QRectF, Qt
from PySide6.QtGui import (
    QColor,
    QFont,
    QFontMetrics,
    QLinearGradient,
    QPainter,
    QPainterPath,
    QPen,
    QRadialGradient,
)

# --------------------------------------------------------------------------- 设计坐标与调色板
BASE_W = 1280.0
BASE_H = 760.0

RGB = tuple[int, int, int]
BG_TOP: RGB = (11, 15, 29)
BG_BOTTOM: RGB = (6, 9, 19)
TEXT: RGB = (242, 246, 253)
TEXT_SOFT: RGB = (184, 195, 216)
MUTED: RGB = (135, 148, 172)
FAINT: RGB = (78, 92, 119)
AMBER: RGB = (255, 188, 112)
SUCCESS: RGB = (102, 230, 174)
DANGER: RGB = (245, 112, 112)
CN_A: RGB = (255, 132, 112)
CN_B: RGB = (255, 190, 118)
GL_A: RGB = (69, 220, 207)
GL_B: RGB = (100, 166, 255)

TIER_NAMES = ("uhd", "hd", "sd")

CN_RECT = QRectF(44, 268, 584, 336)
GL_RECT = QRectF(652, 268, 584, 336)
PREDownload_RECT = QRectF(780, 624, 76, 74)
PRIMARY_RECT = QRectF(996, 624, 240, 74)
LAUNCHER_RECT = QRectF(866, 634, 120, 54)
STATUS_RECT = QRectF(44, 624, 726, 74)
HOME_ACCOUNT_RECT = QRectF(44, 88, 1192, 116)
HOME_REFRESH_RECT = QRectF(1168, 124, 46, 46)
CLOSE_RECT = QRectF(1224, 25, 40, 40)
MIN_RECT = QRectF(1180, 25, 40, 40)
PURE_RECT = QRectF(1132, 27, 36, 36)
HEADER_RIGHT_EDGE = 1124.0
HEADER_PILL_GAP = 8.0
HEADER_BUTTON_GAP = 8.0

_FONT_CACHE: dict[tuple[int, bool, str], QFont] = {}


def _font(size: float, bold: bool = False, family: str = "Microsoft YaHei UI") -> QFont:
    key = (int(round(size)), bold, family)
    if key not in _FONT_CACHE:
        font = QFont(family)
        font.setPixelSize(key[0])
        font.setBold(bold)
        _FONT_CACHE[key] = font
    return _FONT_CACHE[key]


F_BRAND = _font(23, True)
F_MICRO = _font(9, False, "Bahnschrift")
F_SECTION = _font(22, True)
F_HINT = _font(13)
F_LOCALE = _font(11.5, True)
F_CARD_TITLE = _font(46, True)
F_CARD_SUB = _font(14)
F_BADGE = _font(11, True)
F_STAT_LABEL = _font(12)
F_STAT_VALUE = _font(21, True)
F_INDICATOR = _font(12)
F_STATUS_TITLE = _font(15, True)
F_STATUS_DETAIL = _font(12.2)
F_BUTTON = _font(17, True)
F_SMALL_BUTTON = _font(13.5, True)
F_FOOTER = _font(11)
F_CODE = _font(12, True)
F_CODE_EXPIRY = _font(10.5)


def _col(rgb: RGB | QColor, alpha: int = 255) -> QColor:
    if isinstance(rgb, QColor):
        color = QColor(rgb)
        color.setAlpha(max(0, min(255, int(alpha))))
        return color
    return QColor(int(rgb[0]), int(rgb[1]), int(rgb[2]), max(0, min(255, int(alpha))))


def _mix(c1: RGB, c2: RGB, t: float) -> RGB:
    t = max(0.0, min(1.0, t))
    return (
        int(round(c1[0] + (c2[0] - c1[0]) * t)),
        int(round(c1[1] + (c2[1] - c1[1]) * t)),
        int(round(c1[2] + (c2[2] - c1[2]) * t)),
    )


def _rect(x: float, y: float, w: float, h: float) -> QRectF:
    return QRectF(x, y, w, h)


def _round_path(rect: QRectF, radius: float) -> QPainterPath:
    path = QPainterPath()
    r = min(radius, rect.width() / 2.0, rect.height() / 2.0)
    if r <= 0.01:
        path.addRect(rect)
        return path
    x, y, w, h = rect.x(), rect.y(), rect.width(), rect.height()
    path.moveTo(x + r, y)
    path.lineTo(x + w - r, y)
    path.quadTo(x + w, y, x + w, y + r)
    path.lineTo(x + w, y + h - r)
    path.quadTo(x + w, y + h, x + w - r, y + h)
    path.lineTo(x + r, y + h)
    path.quadTo(x, y + h, x, y + h - r)
    path.lineTo(x, y + r)
    path.quadTo(x, y, x + r, y)
    path.closeSubpath()
    return path


def _grad(rect: QRectF, c1: RGB, c2: RGB, angle: float, a1: int = 255, a2: int = 255) -> QLinearGradient:
    rad = math.radians(angle)
    dx, dy = math.cos(rad), math.sin(rad)
    half = abs(dx) * rect.width() / 2.0 + abs(dy) * rect.height() / 2.0
    cx, cy = rect.center().x(), rect.center().y()
    g = QLinearGradient(cx - dx * half, cy - dy * half, cx + dx * half, cy + dy * half)
    g.setColorAt(0.0, _col(c1, a1))
    g.setColorAt(1.0, _col(c2, a2))
    return g


def _fill_round(p: QPainter, rect: QRectF, radius: float, color: QColor | QLinearGradient | RGB) -> None:
    p.setPen(Qt.PenStyle.NoPen)
    p.setBrush(_col(color) if isinstance(color, tuple) else color)
    p.drawPath(_round_path(rect, radius))


def _stroke_round(p: QPainter, rect: QRectF, radius: float, color: QColor | RGB, width: float = 1.0) -> None:
    p.setBrush(Qt.BrushStyle.NoBrush)
    p.setPen(QPen(_col(color) if isinstance(color, tuple) else color, width))
    p.drawPath(_round_path(rect, radius))


def _glow(p: QPainter, cx: float, cy: float, radius: float, rgb: RGB, alpha: float) -> None:
    if alpha <= 0:
        return
    g = QRadialGradient(cx, cy, 0, cx, cy, max(1.0, radius))
    g.setColorAt(0.0, _col(rgb, int(min(255, alpha))))
    g.setColorAt(1.0, _col(rgb, 0))
    p.setPen(Qt.PenStyle.NoPen)
    p.setBrush(g)
    p.drawEllipse(QPointF(cx, cy), radius, radius)


def _text(
    p: QPainter,
    x: float,
    y: float,
    value: str,
    font: QFont,
    color: RGB | QColor,
    alpha: int = 255,
) -> None:
    if not value:
        return
    p.setFont(font)
    p.setPen(_col(color, alpha) if isinstance(color, tuple) else color)
    fm = QFontMetrics(font)
    p.drawText(int(round(x)), int(round(y + fm.ascent() * 0.92)), value)


def _text_right(
    p: QPainter,
    right: float,
    y: float,
    value: str,
    font: QFont,
    color: RGB | QColor,
    alpha: int = 255,
) -> None:
    p.setFont(font)
    w = QFontMetrics(font).horizontalAdvance(value)
    _text(p, right - w, y, value, font, color, alpha)


def _text_center(
    p: QPainter,
    rect: QRectF,
    value: str,
    font: QFont,
    color: RGB | QColor,
    alpha: int = 255,
) -> None:
    if not value:
        return
    p.setFont(font)
    p.setPen(_col(color, alpha) if isinstance(color, tuple) else color)
    p.drawText(rect, Qt.AlignmentFlag.AlignCenter | Qt.AlignmentFlag.AlignVCenter, value)


def _spaced(p: QPainter, x: float, y: float, value: str, font: QFont, color: RGB, spacing: float = 1.0) -> None:
    p.setFont(font)
    fm = QFontMetrics(font)
    for ch in value:
        _text(p, x, y, ch, font, color)
        x += fm.horizontalAdvance(ch) + spacing


def _elide(p: QPainter, value: str, font: QFont, max_width: float, suffix: str = "…") -> str:
    if max_width <= 0:
        return ""
    fm = QFontMetrics(font)
    if fm.horizontalAdvance(value) <= max_width:
        return value
    out = value
    while out and fm.horizontalAdvance(out + suffix) > max_width:
        out = out[:-1]
    return out.rstrip() + suffix


def _format_size(value: int) -> str:
    if not value:
        return "--"
    gib = value / 1073741824.0
    return "{:.1f} GB".format(gib)


def _format_duration(ms: int) -> str:
    if ms <= 0:
        return "即将"
    seconds = max(1, ms // 1000)
    hours, rem = divmod(seconds, 3600)
    minutes, secs = divmod(rem, 60)
    if hours >= 1:
        return "{}小时{}分".format(hours, minutes)
    if minutes >= 1:
        return "{}分{}秒".format(minutes, secs)
    return "{}秒".format(secs)


def _format_countdown(seconds: float) -> str:
    s = max(0, int(math.ceil(seconds)))
    return "{}分{:02d}秒".format(s // 60, s % 60) if s >= 60 else "{}秒".format(s)


