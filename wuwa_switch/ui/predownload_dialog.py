"""预下载进度窗口：按原版 C# PredownloadForm 自绘复刻。"""

from __future__ import annotations

import math
import os
import time

from PySide6.QtCore import QPoint, QPointF, QRectF, Qt, QThread, QTimer, Signal
from PySide6.QtGui import QLinearGradient, QPainter, QPen, QPolygonF
from PySide6.QtWidgets import QDialog

from .. import predownload as pd
from ..core import ManagerOptions
from ..region import Region
from ..toolbox import DownloadControl
from . import message_dialog as md
from .painter import (
    DANGER, FAINT, MUTED, SUCCESS, TEXT, TEXT_SOFT,
    _col, _elide, _fill_round, _font, _grad, _glow, _mix,
    _rect, _round_path, _stroke_round, _text as _painter_text, _text_center,
)


def _text(p: QPainter, value: str, font, color, x: float, y: float, alpha: int = 255) -> None:
    _painter_text(p, x, y, value, font, color, alpha)

DESIGN_W = 1280.0
DESIGN_H = 760.0
WIN_W, WIN_H = 1280, 760
SCALE = WIN_W / DESIGN_W

BG_A = (21, 29, 50)
BG_B = (7, 11, 23)
TRACK = (34, 44, 66)
ACCENT = (86, 214, 240)
ACCENT2 = (116, 150, 255)

F_STATE = _font(26, True)
F_PERCENT = _font(42, True)
F_META = _font(15)
F_SMALL = _font(13.5)
F_BUTTON = _font(14.5, True)

CLOSE_RECT = _rect(DESIGN_W - 60, 24, 34, 34)
TRACK_RECT = _rect(56, 268, DESIGN_W - 112, 14)
BUTTON_RECT = _rect(DESIGN_W - 56 - 140, DESIGN_H - 80, 140, 46)
PAUSE_RECT = _rect(DESIGN_W - 56 - 140 - 16 - 132, DESIGN_H - 80, 132, 46)


def _format_size(value: int) -> str:
    num = float(value or 0)
    for unit in ("B", "KB", "MB", "GB", "TB"):
        if num < 1024 or unit == "TB":
            return "{:.0f} {}".format(num, unit) if unit in ("B", "KB") else "{:.2f} {}".format(num, unit)
        num /= 1024
    return "0 B"


def _format_speed(value: float) -> str:
    if value <= 0:
        return "--"
    return "{:.1f} MB/s".format(value / 1048576.0) if value >= 1048576 else "{:.0f} KB/s".format(value / 1024.0)


def _format_eta(remaining: int, speed: float) -> str:
    if speed <= 0:
        return "预计剩余 --:--:--"
    seconds = max(0, int(remaining / speed))
    hours, rem = divmod(seconds, 3600)
    minutes, secs = divmod(rem, 60)
    return "预计剩余 {:02d}:{:02d}:{:02d}".format(hours, minutes, secs)


class _DownloadWorker(QThread):
    status = Signal(str)
    footer = Signal(str)
    progress = Signal(int, int, int, int)
    finished_ok = Signal(bool, str)

    def __init__(self, options: ManagerOptions, region: Region, tier: str, control: DownloadControl | None = None):
        super().__init__()
        self._options = options
        self._region = region
        self._tier = tier
        self._control = control or DownloadControl()

    def run(self) -> None:
        try:
            self.status.emit("准备中")
            self.footer.emit("正在读取官方清单并校验本地缓存…")
            client_dir, plans, target_version = pd.build_plans(
                self._options, self._region, self._tier,
                lambda line: self.footer.emit(line),
            )
            total_bytes = sum(p.total_bytes for p in plans)
            total_items = sum(len(p.items) for p in plans)
            if total_items == 0:
                for plan in plans:
                    pd.write_marker(plan, True)
                pd.mark_predownload_complete(client_dir, self._tier, target_version)
                self.progress.emit(1, 1, 1, 1)
                self.finished_ok.emit(True, "预下载已备齐，版本更新时直接使用本地缓存")
                return
            self.status.emit("下载中")
            self.footer.emit("正在下载 {} 项 / {}".format(total_items, _format_size(total_bytes)))
            base_done = 0
            base_items = 0
            failed = 0
            for plan in plans:
                if plan.items:
                    pd.write_marker(plan, False)
                    pd.write_plan_file(plan, os.path.join(plan.root_dir, "wuwa-switch-plan.json"))
                    result = pd.execute_plan(
                        plan,
                        lambda done, _t, di, ti, b=base_done, i=base_items: self.progress.emit(
                            b + done, total_bytes, i + di, total_items),
                        control=self._control,
                    )
                    pd.write_marker(plan, result.failed == 0)
                    base_done += plan.total_bytes
                    base_items += len(plan.items)
                    failed += result.failed
                else:
                    pd.write_marker(plan, True)
            if failed == 0:
                pd.mark_predownload_complete(client_dir, self._tier, target_version)
                self.finished_ok.emit(True, "预下载已备齐，版本更新时直接使用本地缓存")
            else:
                self.finished_ok.emit(False, "预下载存在失败项（{} 项），可重新打开预下载窗口续传。".format(failed))
        except Exception as exc:  # noqa: BLE001 - 统一回传状态面板
            self.finished_ok.emit(False, "预下载未完成：" + str(exc))


class PredownloadDialog(QDialog):
    def __init__(self, options: ManagerOptions, region: Region, tier: str, parent=None):
        super().__init__(parent)
        self.setWindowTitle("鸣潮 · 预下载")
        self.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setMouseTracking(True)
        self.setFixedSize(WIN_W, WIN_H)
        self._options, self._region, self._tier = options, region, tier
        self._working = False
        self._finished = False
        self._success = False
        self._state_text = "准备中"
        self._footer_text = "正在读取官方清单…"
        self._total_bytes = 0
        self._done_bytes = 0
        self._target_fraction = 0.0
        self._display_fraction = 0.0
        self._speed = 0.0
        self._samples: list[tuple[float, int]] = []
        self._started = time.monotonic()
        self._hover_close = False
        self._hover_button = False
        self._hover_pause = False
        self._paused = False
        self._control: DownloadControl | None = None
        self._close_hover = 0.0
        self._button_hover = 0.0
        self._pause_hover = 0.0
        self._drag_offset: QPoint | None = None
        self._worker: _DownloadWorker | None = None

        self._anim = QTimer(self)
        self._anim.setInterval(33)
        self._anim.timeout.connect(self._tick)
        self._anim.start()

    def start(self) -> None:
        if self._working:
            return
        self._working = True
        self._started = time.monotonic()
        self._samples.clear()
        self._paused = False
        self._control = DownloadControl()
        self._worker = _DownloadWorker(self._options, self._region, self._tier, self._control)
        self._worker.status.connect(self._set_state)
        self._worker.footer.connect(self._set_footer)
        self._worker.progress.connect(self._on_progress)
        self._worker.finished_ok.connect(self._on_finished)
        self._worker.start()

    def _set_state(self, text: str) -> None:
        self._state_text = text
        self.update()

    def _set_footer(self, text: str) -> None:
        self._footer_text = text
        self.update()

    def _on_progress(self, done: int, total: int, _di: int, _ti: int) -> None:
        self._total_bytes = total
        self._done_bytes = max(self._done_bytes, done)
        self._target_fraction = min(1.0, done / total) if total > 0 else 0.0
        now = time.monotonic()
        self._samples.append((now, self._done_bytes))
        while len(self._samples) > 2 and now - self._samples[0][0] > 1.8:
            self._samples.pop(0)
        if len(self._samples) >= 2:
            span = now - self._samples[0][0]
            if span >= 0.45:
                instant = max(0.0, (self._done_bytes - self._samples[0][1]) / span)
                self._speed = instant if self._speed <= 0 else self._speed * 0.7 + instant * 0.3
        self.update()

    def _on_finished(self, success: bool, message: str) -> None:
        self._working = False
        self._finished = True
        self._paused = False
        self._success = success
        self._state_text = "下载完成" if success else "下载未完成"
        self._target_fraction = 1.0 if success else self._target_fraction
        self._footer_text = message
        self._speed = 0.0
        self.update()

    def _hit(self, pt: QPointF) -> str:
        if CLOSE_RECT.contains(pt):
            return "close"
        if BUTTON_RECT.contains(pt):
            return "button"
        if self._working and not self._finished and PAUSE_RECT.contains(pt):
            return "pause"
        return ""

    def _toggle_pause(self) -> None:
        control = self._control
        if control is None or not self._working or self._finished:
            return
        if control.paused:
            control.resume()
            self._paused = False
            self._state_text = "下载中"
        else:
            control.pause()
            self._paused = True
            self._state_text = "已暂停"
        self.update()

    def mouseMoveEvent(self, event) -> None:
        pt = QPointF(event.position()) / SCALE
        hit = self._hit(pt)
        self._hover_close = hit == "close"
        self._hover_button = hit == "button"
        self._hover_pause = hit == "pause"
        if self._drag_offset is not None:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
        self.setCursor(Qt.CursorShape.PointingHandCursor if hit else (
            Qt.CursorShape.SizeAllCursor if pt.y() < 88 else Qt.CursorShape.ArrowCursor))

    def leaveEvent(self, event) -> None:  # noqa: N802
        self._hover_close = self._hover_button = self._hover_pause = False
        self.setCursor(Qt.CursorShape.ArrowCursor)
        super().leaveEvent(event)

    def mousePressEvent(self, event) -> None:
        if event.button() != Qt.MouseButton.LeftButton:
            return
        pt = QPointF(event.position()) / SCALE
        hit = self._hit(pt)
        if hit == "pause":
            self._toggle_pause()
            return
        if hit in ("close", "button"):
            self._request_close()
            return
        if pt.y() < 88:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()

    def mouseReleaseEvent(self, _event) -> None:
        self._drag_offset = None

    def keyPressEvent(self, event) -> None:
        if event.key() == Qt.Key.Key_Escape:
            self._request_close()
        else:
            super().keyPressEvent(event)

    def closeEvent(self, event) -> None:
        if self._working:
            if not md.confirm(
                self, "任务进行中",
                "预下载仍在后台进行，关闭窗口不会中断下载，但不再显示进度。",
                ok_text="仍然关闭", cancel_text="继续查看", default_ok=True,
            ):
                event.ignore()
                return
        if self._worker is not None and self._worker.isRunning():
            self._worker.finished_ok.disconnect(self._on_finished)
            self._worker.progress.disconnect(self._on_progress)
        event.accept()

    def _request_close(self) -> None:
        self.close()

    def _tick(self) -> None:
        now = time.monotonic() - self._started
        ease = 0.18
        if abs(self._target_fraction - self._display_fraction) > 0.0002:
            self._display_fraction += (self._target_fraction - self._display_fraction) * ease
            self.update()
        for attr, target in (("_close_hover", 1.0 if self._hover_close else 0.0),
                             ("_button_hover", 1.0 if self._hover_button else 0.0),
                             ("_pause_hover", 1.0 if self._hover_pause else 0.0)):
            cur = getattr(self, attr)
            if abs(target - cur) > 0.003:
                setattr(self, attr, cur + (target - cur) * 0.35)
                self.update()
        if self._working and int(now * 30) != int((now - 0.033) * 30):
            self.update()

    def paintEvent(self, _event) -> None:
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing)
        p.setRenderHint(QPainter.RenderHint.TextAntialiasing)
        p.scale(SCALE, SCALE)
        accent = SUCCESS if (self._finished and self._success) else (DANGER if self._finished else ACCENT)
        frame = _rect(0, 0, DESIGN_W, DESIGN_H)
        _fill_round(p, frame, 0, _grad(frame, BG_A, BG_B, 102))
        _glow(p, DESIGN_W * 0.72, -DESIGN_H * 0.14, DESIGN_W * 0.58, accent, 44)
        _glow(p, DESIGN_W * 0.06, DESIGN_H * 1.02, DESIGN_W * 0.42, ACCENT2, 16)
        top = _rect(0, 0, DESIGN_W, 3)
        _fill_round(p, top, 0, _grad(top, accent, ACCENT2, 0, 238, 46))
        _stroke_round(p, _rect(0.6, 0.6, DESIGN_W - 1.2, DESIGN_H - 1.2), 20, _col(accent, 96), 1.1)

        badge = _rect(56, 62, 54, 54)
        bx, by = badge.x() + 27, badge.y() + 27
        _glow(p, bx, by, 46, accent, 48)
        _fill_round(p, badge, 27, _col(accent, 30))
        _stroke_round(p, badge, 27, _col(accent, 150), 1.15)
        now = time.monotonic() - self._started
        if self._working:
            spin = QPen(_col(accent, 165), 1.8)
            spin.setCapStyle(Qt.PenCapStyle.RoundCap)
            p.setPen(spin)
            p.drawArc(_rect(badge.x() - 4.5, badge.y() - 4.5, badge.width() + 9, badge.height() + 9),
                      int((now * 170) % 360 * 16), 92 * 16)
            self._draw_download_glyph(p, bx, by, 1.4, _mix(accent, (255, 255, 255), 0.35))
        elif self._success:
            check = QPen(_col(SUCCESS), 3.2)
            check.setCapStyle(Qt.PenCapStyle.RoundCap)
            check.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
            p.setPen(check)
            p.drawPolyline(QPolygonF([
                QPointF(bx - 11, by + 1.5), QPointF(bx - 3.5, by + 9), QPointF(bx + 12, by - 8),
            ]))
        else:
            cross = QPen(_col(DANGER), 3.0)
            cross.setCapStyle(Qt.PenCapStyle.RoundCap)
            p.setPen(cross)
            p.drawLine(QPointF(bx - 8.5, by - 8.5), QPointF(bx + 8.5, by + 8.5))
            p.drawLine(QPointF(bx + 8.5, by - 8.5), QPointF(bx - 8.5, by + 8.5))

        _text(p, self._state_text, F_STATE, SUCCESS if self._finished and self._success else TEXT, 128, 70)
        p.setFont(F_PERCENT)
        p.setPen(_col(accent))
        p.drawText(_rect(0, 52, DESIGN_W - 68, 64), Qt.AlignmentFlag.AlignRight | Qt.AlignmentFlag.AlignVCenter,
                   "{:.2f}%".format(self._display_fraction * 100))

        h = self._close_hover
        if h > 0.01:
            _fill_round(p, CLOSE_RECT, 14, _col(DANGER, int(34 + h * 70)))
        cpen = QPen(_col(_mix(MUTED, DANGER, h * 0.85)), 1.55)
        cpen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(cpen)
        cx, cy = CLOSE_RECT.x() + 17, CLOSE_RECT.y() + 17
        p.drawLine(QPointF(cx - 5.4, cy - 5.4), QPointF(cx + 5.4, cy + 5.4))
        p.drawLine(QPointF(cx + 5.4, cy - 5.4), QPointF(cx - 5.4, cy + 5.4))

        _fill_round(p, TRACK_RECT, 7, TRACK)
        fill_w = TRACK_RECT.width() * max(0.0, min(1.0, self._display_fraction))
        p.save()
        p.setClipPath(_round_path(TRACK_RECT, 7))
        if fill_w > 0.5:
            _fill_round(p, _rect(TRACK_RECT.x(), TRACK_RECT.y(), fill_w, TRACK_RECT.height()), 0,
                        _grad(_rect(TRACK_RECT.x(), TRACK_RECT.y(), max(fill_w, 8), TRACK_RECT.height()),
                              accent, ACCENT2, 0))
            _fill_round(p, _rect(TRACK_RECT.x(), TRACK_RECT.y() + TRACK_RECT.height() * 0.45,
                                 fill_w, TRACK_RECT.height() * 0.55), 0,
                        _grad(TRACK_RECT, (255, 255, 255), (255, 255, 255), 90, 80, 0))
        if self._working and fill_w > 0:
            sheen_w = 190.0
            sx = TRACK_RECT.x() + (now * 0.42 % 1.0) * (TRACK_RECT.width() + sheen_w) - sheen_w
            band = _rect(sx, TRACK_RECT.y(), min(sheen_w, fill_w), TRACK_RECT.height())
            sheen = QLinearGradient(band.x(), band.y(), band.x() + band.width(), band.y())
            sheen.setColorAt(0.0, _col((255, 255, 255), 0))
            sheen.setColorAt(0.5, _col((255, 255, 255), 85))
            sheen.setColorAt(1.0, _col((255, 255, 255), 0))
            _fill_round(p, band, 0, sheen)
        p.restore()
        _stroke_round(p, TRACK_RECT, 7, (28, 36, 56), 1.0)

        row_y = 342.0
        cpen = QPen(_col(MUTED), 1.7)
        cpen.setBrush(Qt.BrushStyle.NoBrush)
        p.setPen(cpen)
        p.drawEllipse(QPointF(66, row_y + 9), 10, 10)
        p.drawLine(QPointF(66, row_y + 3.6), QPointF(66, row_y + 9))
        p.drawLine(QPointF(66, row_y + 9), QPointF(70.4, row_y + 11.4))
        if self._finished:
            eta = "预计剩余 00:00:00" if self._success else "下载未完成"
        else:
            eta = _format_eta(max(0, self._total_bytes - self._done_bytes), self._speed) if self._total_bytes > 0 else "预计剩余 --:--:--"
        _text(p, eta, F_META, TEXT_SOFT, 92, row_y - 3)

        speed_y = 402.0
        self._draw_download_glyph_small(p, 65, speed_y + 10, 1.4, accent)
        speed_text = _format_speed(self._speed)
        _text(p, speed_text, F_META, TEXT_SOFT, 92, speed_y)
        speed_w = p.fontMetrics().horizontalAdvance(speed_text)
        size_text = ("({} / {})".format(_format_size(self._done_bytes), _format_size(self._total_bytes))
                     if self._total_bytes > 0 else ("(缓存已完整)" if self._finished and self._success else "(0 B)"))
        _text(p, size_text, F_META, MUTED, 92 + speed_w + 6, speed_y)

        divider_y = DESIGN_H - 92
        p.setPen(QPen(_col(FAINT, 110), 1.0))
        p.drawLine(QPointF(56, divider_y), QPointF(DESIGN_W - 56, divider_y))
        _text(p, _elide(p, self._footer_text, F_SMALL, DESIGN_W - 56 - 250), F_SMALL,
              _mix(MUTED, TEXT, 0.12), 56, DESIGN_H - 74)

        if self._working and not self._finished:
            ph = self._pause_hover
            pause_accent = SUCCESS if self._paused else ACCENT2
            _fill_round(p, PAUSE_RECT, 23, _grad(PAUSE_RECT,
                                                 _mix(pause_accent, (255, 255, 255), 0.08),
                                                 _mix(pause_accent, (10, 16, 30), 0.55), 90,
                                                 int(36 + ph * 34), int(24 + ph * 26)))
            _stroke_round(p, PAUSE_RECT, 23, _col(pause_accent, int(120 + ph * 100)), 1.1)
            _text_center(p, PAUSE_RECT, "继续下载" if self._paused else "暂停下载", F_BUTTON,
                         _mix(pause_accent, (255, 255, 255), 0.6 + ph * 0.25))

        btn_accent = SUCCESS if (self._finished and self._success) else accent
        bh = self._button_hover
        _fill_round(p, BUTTON_RECT, 23, _grad(BUTTON_RECT,
                                              _mix(btn_accent, (255, 255, 255), 0.12), btn_accent, 90,
                                              int(44 + bh * 34), int(22 + bh * 26)))
        _stroke_round(p, BUTTON_RECT, 23, _col(btn_accent, int(120 + bh * 90)), 1.1)
        label = ("完成" if self._success else "关闭") if self._finished else "关闭"
        _text_center(p, BUTTON_RECT, label, F_BUTTON, _mix(btn_accent, (255, 255, 255), 0.55 + bh * 0.25))

    @staticmethod
    def _draw_download_glyph(p: QPainter, cx: float, cy: float, s: float, color) -> None:
        pen = QPen(_col(color), 2.2 * s)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        p.setPen(pen)
        p.drawLine(QPointF(cx, cy - 10 * s), QPointF(cx, cy + 6 * s))
        p.drawLine(QPointF(cx - 6 * s, cy), QPointF(cx, cy + 6 * s))
        p.drawLine(QPointF(cx + 6 * s, cy), QPointF(cx, cy + 6 * s))
        p.drawLine(QPointF(cx - 10 * s, cy + 11 * s), QPointF(cx + 10 * s, cy + 11 * s))

    @staticmethod
    def _draw_download_glyph_small(p: QPainter, cx: float, cy: float, s: float, color) -> None:
        pen = QPen(_col(color), 1.9 * s)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        p.setPen(pen)
        p.drawLine(QPointF(cx, cy - 8 * s), QPointF(cx, cy + 4 * s))
        p.drawLine(QPointF(cx - 5 * s, cy - 1 * s), QPointF(cx, cy + 4 * s))
        p.drawLine(QPointF(cx + 5 * s, cy - 1 * s), QPointF(cx, cy + 4 * s))
        p.drawLine(QPointF(cx - 8 * s, cy + 8 * s), QPointF(cx + 8 * s, cy + 8 * s))
