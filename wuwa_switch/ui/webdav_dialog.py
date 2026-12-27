"""抽卡云同步（WebDAV）对话框：按原版 C# WebDavForm 自绘复刻。"""

from __future__ import annotations

import math

from PySide6.QtCore import QPoint, QPointF, QRectF, Qt, QThread, QTimer, Signal
from PySide6.QtGui import QPainter, QPen, QPolygonF
from PySide6.QtWidgets import QDialog, QLineEdit

from .. import webdav as wd
from ..gacha_data import GachaStore
from .painter import (
    DANGER, FAINT, MUTED, SUCCESS, TEXT, TEXT_SOFT,
    _col, _elide, _fill_round, _font, _grad, _glow, _mix, _rect,
    _round_path, _stroke_round, _text as _painter_text, _text_center,
)


def _text(p: QPainter, value: str, font, color, x: float, y: float, alpha: int = 255) -> None:
    _painter_text(p, x, y, value, font, color, alpha)

DESIGN_W = 1280.0
DESIGN_H = 760.0
WIN_W, WIN_H = 1280, 760
SCALE = WIN_W / DESIGN_W

BG_A = (21, 29, 50)
BG_B = (7, 11, 23)
FIELD = (14, 21, 38)
PANEL = (11, 17, 31)
ACCENT = (86, 214, 240)
ACCENT2 = (116, 150, 255)

FIELD_LABELS = ("服务器地址", "远端目录", "账号（邮箱）", "应用密码")
BUTTON_LABELS = ("测试连接", "立即同步", "从远端恢复", "关闭")
BUTTON_X = (56.0, 228.0, 400.0, 592.0)
BUTTON_W = (160.0, 160.0, 180.0, 120.0)
BUTTON_ACCENTS = ((255, 188, 112), SUCCESS, (100, 166, 255), MUTED)

F_TITLE = _font(24, True)
F_SUB = _font(11.5)
F_LABEL = _font(13)
F_INPUT = _font(14)
F_BUTTON = _font(13.5, True)
F_NOTE = _font(11.5)
F_STATUS = _font(13.5)


def _field_rect(i: int) -> QRectF:
    return _rect(56, 140 + i * 90, 1168, 44)


def _button_rect(i: int) -> QRectF:
    return _rect(BUTTON_X[i], 568, BUTTON_W[i], 46)


CLOSE_RECT = _rect(DESIGN_W - 60, 24, 34, 34)
CHECK_RECT = _rect(56, 486, 20, 20)
CHECK_ROW_RECT = _rect(52, 478, 420, 34)
NOTE_RECT = _rect(56, 522, 1168, 28)
STATUS_RECT = _rect(56, 644, 1168, 72)


class _Worker(QThread):
    done = Signal(object)

    def __init__(self, fn):
        super().__init__()
        self._fn = fn

    def run(self) -> None:
        try:
            self.done.emit(self._fn())
        except Exception as exc:  # noqa: BLE001 - 统一回传状态面板
            self.done.emit(wd.SyncResult(False, message="操作失败：" + str(exc)))


class WebDavForm(QDialog):
    def __init__(self, parent=None):
        super().__init__(parent)
        from ..core import ManagerOptions
        self._gacha_root = __import__("os").path.join(ManagerOptions.defaults().app_root, "gacha")
        self._store = GachaStore(self._gacha_root)
        self._settings = wd.load_settings(self._gacha_root)
        self.setWindowTitle("鸣潮 · 抽卡云同步")
        self.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setMouseTracking(True)
        self.setFixedSize(WIN_W, WIN_H)
        self._busy = False
        self._worker: _Worker | None = None
        self._status_text = wd.DEFAULT_STATUS
        self._status_kind = 0  # 0 idle, 1 busy, 2 success, 3 error
        self._close_hover = 0.0
        self._btn_hover = [0.0] * 4
        self._check_hover = False
        self._hover_close = False
        self._hover_button = -1
        self._drag_offset: QPoint | None = None
        self._clock_start = __import__("time").monotonic()

        self._edits: list[QLineEdit] = []
        values = (self._settings.url or wd.DEFAULT_URL, self._settings.remote_dir,
                  self._settings.username, self._settings.password)
        hints = (wd.DEFAULT_URL, "wuwa-gacha", "注册邮箱", "第三方应用密码（不是登录密码）")
        for i, (val, hint) in enumerate(zip(values, hints)):
            edit = QLineEdit(val, self)
            r = _field_rect(i)
            edit.setGeometry(int(r.x() * SCALE), int(r.y() * SCALE), int(r.width() * SCALE), int(r.height() * SCALE))
            edit.setPlaceholderText(hint)
            edit.setFont(F_INPUT)
            edit.setTextMargins(10, 0, 10, 0)
            edit.setStyleSheet(
                "QLineEdit { background: transparent; border: none; color: #f2f6fd; "
                "selection-background-color: #2d6b88; }"
                "QLineEdit::placeholder { color: #586884; }"
            )
            if i == 3:
                edit.setEchoMode(QLineEdit.EchoMode.Password)
            self._edits.append(edit)

        self._auto_sync = bool(self._settings.auto_sync)

        self._anim = QTimer(self)
        self._anim.setInterval(40)
        self._anim.timeout.connect(self._tick)
        self._anim.start()

    def _hit(self, pt: QPointF) -> str:
        if CLOSE_RECT.contains(pt):
            return "close"
        for i in range(4):
            if _button_rect(i).contains(pt):
                return "btn:{}".format(i)
        return ""

    def mouseMoveEvent(self, event) -> None:
        pt = QPointF(event.position()) / SCALE
        hit = self._hit(pt)
        hover_close = hit == "close"
        hover_button = int(hit.split(":")[1]) if hit.startswith("btn:") else -1
        check_hover = CHECK_ROW_RECT.contains(pt)
        if (hover_close, hover_button, check_hover) != (
            self._hover_close, self._hover_button, self._check_hover
        ):
            self.update()
        self._hover_close = hover_close
        self._hover_button = hover_button
        self._check_hover = check_hover
        if self._drag_offset is not None:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
        self.setCursor(Qt.CursorShape.PointingHandCursor if (hit or check_hover) else (
            Qt.CursorShape.SizeAllCursor if pt.y() < 88 else Qt.CursorShape.ArrowCursor))

    def leaveEvent(self, event) -> None:  # noqa: N802
        self._hover_close = False
        self._hover_button = -1
        self._check_hover = False
        self._drag_offset = None
        self.setCursor(Qt.CursorShape.ArrowCursor)
        super().leaveEvent(event)

    def mousePressEvent(self, event) -> None:
        if event.button() != Qt.MouseButton.LeftButton:
            return
        pt = QPointF(event.position()) / SCALE
        hit = self._hit(pt)
        if hit == "close":
            self.close()
            return
        if hit.startswith("btn:"):
            idx = int(hit.split(":")[1])
            if idx == 3:
                self.close()
            elif not self._busy:
                self._run_action(idx)
            return
        if CHECK_ROW_RECT.contains(pt):
            self._auto_sync = not self._auto_sync
            self.update()
            return
        if pt.y() < 88:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()

    def mouseReleaseEvent(self, _event) -> None:
        self._drag_offset = None

    def keyPressEvent(self, event) -> None:
        if event.key() == Qt.Key.Key_Escape:
            self.close()
        else:
            super().keyPressEvent(event)

    def _current_settings(self) -> wd.WebDavSettings:
        s = wd.WebDavSettings(
            self._edits[0].text().strip(),
            self._edits[1].text().strip() or "wuwa-gacha",
            self._edits[2].text().strip(),
            self._edits[3].text(),
            self._auto_sync,
            self._settings.last_sync_at,
        )
        self._settings = s.clone()
        return s

    def _run_action(self, index: int) -> None:
        s = self._current_settings()
        if index in (1, 2) and not s.is_configured:
            self._set_status("请先填写服务器地址、账号与应用密码。", 3)
            return
        wd.save_settings(self._gacha_root, s)
        self._busy = True
        self._set_status("正在连接 WebDAV 服务器…" if index == 0 else ("正在同步抽卡档案…" if index == 1 else "正在从远端恢复…"), 1)
        sync = wd.WebDavSync(s, self._store)
        fn = (sync.test_connection, sync.sync, sync.restore)[index]
        self._worker = _Worker(fn)
        self._worker.done.connect(self._action_done)
        self._worker.start()

    def _action_done(self, result: wd.SyncResult) -> None:
        self._busy = False
        self._worker = None
        self._set_status(result.message, 2 if result.success else 3)

    def _set_status(self, text: str, kind: int) -> None:
        self._status_text = text or ""
        self._status_kind = kind
        self.update()

    def _tick(self) -> None:
        ease = 0.35
        dirty = False
        ct = 1.0 if self._hover_close else 0.0
        if abs(ct - self._close_hover) > 0.003:
            self._close_hover += (ct - self._close_hover) * ease
            dirty = True
        for i in range(4):
            target = 1.0 if self._hover_button == i else 0.0
            if abs(target - self._btn_hover[i]) > 0.003:
                self._btn_hover[i] += (target - self._btn_hover[i]) * ease
                dirty = True
        if dirty or self._busy:
            self.update()

    def paintEvent(self, _event) -> None:
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing)
        p.setRenderHint(QPainter.RenderHint.TextAntialiasing)
        p.scale(SCALE, SCALE)
        frame = _rect(0, 0, DESIGN_W, DESIGN_H)
        _fill_round(p, frame, 0, _grad(frame, BG_A, BG_B, 102))
        _glow(p, DESIGN_W * 0.76, -DESIGN_H * 0.10, DESIGN_W * 0.56, ACCENT, 44)
        _glow(p, DESIGN_W * 0.05, DESIGN_H * 1.02, DESIGN_W * 0.40, ACCENT2, 16)
        top = _rect(0, 0, DESIGN_W, 3)
        _fill_round(p, top, 0, _grad(top, ACCENT, ACCENT2, 0, 238, 46))
        _stroke_round(p, _rect(0.6, 0.6, DESIGN_W - 1.2, DESIGN_H - 1.2), 20, _col(ACCENT, 96), 1.1)

        badge = _rect(56, 28, 46, 46)
        bx, by = badge.x() + 23, badge.y() + 23
        _glow(p, bx, by, 42, ACCENT, 48)
        _fill_round(p, badge, 23, _col(ACCENT, 30))
        _stroke_round(p, badge, 23, _col(ACCENT, 150), 1.15)
        self._draw_sync_glyph(p, bx, by, 1.15, _mix(ACCENT, (255, 255, 255), 0.35))

        _text(p, "抽卡云同步", F_TITLE, TEXT, 118, 23)
        _text(p, "GACHA CLOUD SYNC  /  WEBDAV  ·  与你自己的网盘同步", F_SUB, MUTED, 120, 62)

        h = self._close_hover
        if h > 0.01:
            _fill_round(p, CLOSE_RECT, 14, _col(DANGER, int(34 + h * 70)))
        cpen = QPen(_col(_mix(MUTED, DANGER, h * 0.85)), 1.55)
        cpen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(cpen)
        cx, cy = CLOSE_RECT.x() + 17, CLOSE_RECT.y() + 17
        p.drawLine(QPointF(cx - 5.4, cy - 5.4), QPointF(cx + 5.4, cy + 5.4))
        p.drawLine(QPointF(cx + 5.4, cy - 5.4), QPointF(cx - 5.4, cy + 5.4))

        for i in range(4):
            _text(p, FIELD_LABELS[i], F_LABEL, _mix(MUTED, TEXT, 0.35), 56, 112 + i * 90)
            r = _field_rect(i)
            _fill_round(p, r, 12, FIELD)
            focused = self._edits[i].hasFocus()
            _stroke_round(p, r, 12, _col(ACCENT, 175) if focused else _col(FAINT, 86), 1.3 if focused else 1.0)

        if self._check_hover:
            _fill_round(p, CHECK_ROW_RECT, 9, _col(ACCENT, 18))
            _stroke_round(p, CHECK_ROW_RECT, 9, _col(ACCENT, 78), 1.0)
        if self._auto_sync:
            chk = CHECK_RECT
            _fill_round(p, chk, 6, _grad(chk, _mix(ACCENT, (255, 255, 255), 0.10 + 0.12 * self._check_hover),
                                         ACCENT2, 45, 92, 66))
            _stroke_round(p, chk, 6, _col(_mix(ACCENT, (255, 255, 255), 0.20 + 0.25 * self._check_hover),
                                          int(205 + self._check_hover * 40)), 1.2)
            tpen = QPen(_col(_mix(ACCENT, (255, 255, 255), 0.62)), 2.3)
            tpen.setCapStyle(Qt.PenCapStyle.RoundCap)
            tpen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
            p.setPen(tpen)
            p.drawPolyline(QPolygonF([
                QPointF(chk.x() + 4.7, chk.y() + 10.2),
                QPointF(chk.x() + 8.4, chk.y() + 14.0),
                QPointF(chk.x() + 15.3, chk.y() + 6.0),
            ]))
        else:
            _fill_round(p, CHECK_RECT, 6, FIELD)
            _stroke_round(p, CHECK_RECT, 6,
                          _col(_mix(FAINT, ACCENT, 0.55) if self._check_hover else FAINT,
                               180 if self._check_hover else 130),
                          1.2 if self._check_hover else 1.15)

        _text(p, "启用自动同步（抽卡数据更新后提示并同步）", F_LABEL,
              _mix(MUTED, TEXT, 0.38 + self._check_hover * 0.22), 86, 488)
        _text(p, wd.CREDENTIAL_NOTE, F_NOTE, MUTED, NOTE_RECT.x(), NOTE_RECT.y() + 4)
        for i in range(4):
            self._draw_button(p, i)
        self._draw_status(p)

    def _draw_button(self, p: QPainter, index: int) -> None:
        rect = _button_rect(index)
        accent = BUTTON_ACCENTS[index]
        if self._busy:
            enabled = False
        elif index in (1, 2):
            enabled = self._settings.is_configured
        else:
            enabled = True
        hover = self._btn_hover[index] if enabled else 0.0
        fill_alpha = int(28 + hover * 30) if enabled else 14
        border_alpha = int(92 + hover * 85) if enabled else 48
        _fill_round(p, rect, 14, _grad(rect,
                                       _mix(accent, (255, 255, 255), 0.12), accent, 90,
                                       min(255, fill_alpha + 10), max(8, fill_alpha - 8)))
        _stroke_round(p, rect, 14, _col(accent, border_alpha), 1.1)
        label_color = _mix(accent, TEXT, 0.62 + hover * 0.16) if enabled else (135, 148, 172)
        _text_center(p, rect, BUTTON_LABELS[index], F_BUTTON, _col(label_color, 255 if enabled else 155))

    def _draw_status(self, p: QPainter) -> None:
        r = STATUS_RECT
        _fill_round(p, r, 14, PANEL)
        _stroke_round(p, r, 14, _col(FAINT, 72), 1.0)
        kind = self._status_kind
        status_color = DANGER if kind == 3 else (SUCCESS if kind == 2 else (ACCENT if kind == 1 else MUTED))
        ix, iy, ir = r.x() + 24, r.y() + r.height() / 2, 7.5
        if kind == 1 and self._busy:
            p.setPen(QPen(_col(status_color, 55), 1.8))
            p.setBrush(Qt.BrushStyle.NoBrush)
            p.drawEllipse(QPointF(ix, iy), ir, ir)
            a = ((__import__("time").monotonic() - self._clock_start) * 300) % 360
            spin = QPen(_col(status_color, 235), 1.9)
            spin.setCapStyle(Qt.PenCapStyle.RoundCap)
            p.setPen(spin)
            p.drawArc(_rect(ix - ir, iy - ir, ir * 2, ir * 2), int(a * 16), 110 * 16)
        else:
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_col(status_color, 36))
            p.drawEllipse(QPointF(ix, iy), 8, 8)
            if kind == 2:
                tick = QPen(_col(SUCCESS), 1.7)
                tick.setCapStyle(Qt.PenCapStyle.RoundCap)
                tick.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
                p.setPen(tick)
                p.drawPolyline(QPolygonF([
                    QPointF(ix - 3.6, iy + 0.3), QPointF(ix - 0.9, iy + 3.1), QPointF(ix + 4.0, iy - 2.8),
                ]))
            elif kind == 3:
                cross = QPen(_col(DANGER), 1.7)
                cross.setCapStyle(Qt.PenCapStyle.RoundCap)
                p.setPen(cross)
                p.drawLine(QPointF(ix - 3.2, iy - 3.2), QPointF(ix + 3.2, iy + 3.2))
                p.drawLine(QPointF(ix + 3.2, iy - 3.2), QPointF(ix - 3.2, iy + 3.2))
            else:
                p.setBrush(_col(_mix(MUTED, TEXT, 0.25)))
                p.drawEllipse(QPointF(ix, iy), 2.6, 2.6)
        text_color = _mix(DANGER, TEXT, 0.36) if kind == 3 else (
            _mix(SUCCESS, TEXT, 0.36) if kind == 2 else TEXT_SOFT)
        _text(p, _elide(p, self._status_text, F_STATUS, r.width() - 66), F_STATUS, text_color,
              r.x() + 46, r.y() + 26)

    @staticmethod
    def _draw_arrow_head(p: QPainter, cx: float, cy: float, radius: float, angle_deg: float,
                         color, s: float) -> None:
        rad = math.radians(angle_deg)
        px, py = cx + math.cos(rad) * radius, cy + math.sin(rad) * radius
        tx, ty = -math.sin(rad), math.cos(rad)
        nx, ny = math.cos(rad), math.sin(rad)
        length, half = 4.8 * s, 3.1 * s
        pts = QPolygonF([
            QPointF(px + tx * length, py + ty * length),
            QPointF(px + nx * half, py + ny * half),
            QPointF(px - nx * half, py - ny * half),
        ])
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_col(color) if isinstance(color, tuple) else color)
        p.drawPolygon(pts)

    def _draw_sync_glyph(self, p: QPainter, cx: float, cy: float, s: float, color) -> None:
        radius = 9.2 * s
        p.setBrush(Qt.BrushStyle.NoBrush)
        pen = QPen(_col(color) if isinstance(color, tuple) else color, 2.0 * s)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(pen)
        p.drawArc(_rect(cx - radius, cy - radius, radius * 2, radius * 2), 68 * 16, 118 * 16)
        p.drawArc(_rect(cx - radius, cy - radius, radius * 2, radius * 2), 248 * 16, 118 * 16)
        self._draw_arrow_head(p, cx, cy, radius, 50, color, s)
        self._draw_arrow_head(p, cx, cy, radius, 230, color, s)


# 兼容导出名
WebDavDialog = WebDavForm
