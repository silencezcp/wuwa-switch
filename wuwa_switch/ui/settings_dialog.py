"""路径与资源设置对话框：按原版 C# SettingsForm 自绘复刻。"""

from __future__ import annotations

import os

import math

from PySide6.QtCore import QPoint, QPointF, QRectF, Qt, QTimer
from PySide6.QtGui import QColor, QFont, QPainter, QPen
from PySide6.QtWidgets import (
    QApplication,
    QDialog,
    QFileDialog,
    QLineEdit,
    QMessageBox,
)

from ..core import ManagerOptions, SwitchException
from ..region import Region
from ..settings import (
    AppSettings,
    AppSettingsStore,
    ResourceTierScanner,
    SettingsApplier,
    SettingsPathResolver,
    detect_client_beside_launcher,
)
from .painter import (
    BG_BOTTOM,
    CN_A,
    CN_B,
    DANGER,
    FAINT,
    AMBER,
    GL_A,
    GL_B,
    MUTED,
    SUCCESS,
    TEXT,
    TEXT_SOFT,
    _col,
    _elide,
    _fill_round,
    _font,
    _glow,
    _grad,
    _mix,
    _rect,
    _round_path,
    _stroke_round,
    _text,
    _text_center,
    _text_right,
    _spaced,
)

GOLD = AMBER
TEAL = GL_A
BASE_W = 1280.0
BASE_H = 760.0
F_TITLE = _font(25, True)
F_CARD_TITLE = _font(19, True)
F_LABEL = _font(12.5)
F_CHIP = _font(12, True)
F_SMALL = _font(12)
F_TINY = _font(11)
F_BUTTON = _font(14, True)
F_INPUT = _font(13.5)


class SettingsDialog(QDialog):
    def __init__(self, settings: AppSettings, parent=None):
        super().__init__(parent)
        self.setWindowTitle("鸣潮 · 路径与资源设置")
        self.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setMouseTracking(True)
        self.setFixedSize(int(BASE_W), int(BASE_H))
        self._initial = settings.clone()
        self.result_status = None
        self._busy = False
        self._status_message = "先选启动器文件夹，客户端目录将自动识别并置灰；未识别时可手动添加。"
        self._status_error = False
        self._hover_close = False
        self._hover_button = -1
        self._hover_input = -1
        self._hover_anim = [0.0] * 7
        self._close_hover_anim = 0.0
        self._drag_offset: QPoint | None = None
        self._client_auto = [False, False]
        self._scans = [ResourceTierScanner.scan(""), ResourceTierScanner.scan("")]

        self._close_rect = _rect(BASE_W - 55, 24, 36, 36)
        self._button_rects = [
            _rect(40, 632, 170, 54),
            _rect(888, 632, 118, 54),
            _rect(1018, 632, 222, 54),
        ]
        self._input_rects = []
        self._browse_rects = []
        for index in range(4):
            card_y = 108.0 if index < 2 else 368.0
            y = card_y + (148.0 if index in (1, 3) else 76.0)
            self._input_rects.append(_rect(66, y, 1032, 42))
            self._browse_rects.append(_rect(1110, y, 104, 42))

        self._edits: list[QLineEdit] = []
        values = [
            settings.china_launcher_dir,
            settings.china_client_dir,
            settings.global_launcher_dir,
            settings.global_client_dir,
        ]
        for index, value in enumerate(values):
            edit = QLineEdit(value, self)
            box = self._input_rects[index]
            edit.setGeometry(int(box.x()), int(box.y()), int(box.width()), int(box.height()))
            edit.setAlignment(Qt.AlignmentFlag.AlignVCenter)
            edit.setContentsMargins(12, 0, 12, 0)
            edit.setFont(F_INPUT)
            edit.setStyleSheet(
                "QLineEdit { background: transparent; border: none; color: #f2f6fd; "
                "selection-background-color: #3c6b8a; }"
                "QLineEdit:disabled { color: #4e5c77; }"
            )
            edit.textChanged.connect(lambda _t, i=index: self._on_path_changed(i))
            self._edits.append(edit)

        self._anim = QTimer(self)
        self._anim.setInterval(40)
        self._anim.timeout.connect(self._tick)
        self._anim.start()

        self.sync_auto_clients()
        self.rescan()
        self._status_message = "先选启动器文件夹，客户端目录将自动识别并置灰；未识别时可手动添加。"

    # ------------------------------------------------------------------ 数据与扫描
    def _locked(self, index: int) -> bool:
        return index in (1, 3) and self._client_auto[(index - 1) // 2]

    def _on_path_changed(self, index: int) -> None:
        if index in (0, 2):
            self._sync_auto_client(index // 2)
        else:
            self.rescan()
        self.update()

    def sync_auto_clients(self) -> None:
        self._sync_auto_client(0)
        self._sync_auto_client(1)

    def _sync_auto_client(self, region_index: int) -> None:
        launcher = SettingsPathResolver.clean_input(self._edits[region_index * 2].text())
        detected = detect_client_beside_launcher(launcher)
        client_edit = self._edits[region_index * 2 + 1]
        if detected:
            self._client_auto[region_index] = True
            client_edit.blockSignals(True)
            client_edit.setText(detected)
            client_edit.blockSignals(False)
            client_edit.setEnabled(False)
        else:
            self._client_auto[region_index] = False
            client_edit.setEnabled(True)
        self.rescan()

    def rescan(self) -> None:
        self._scans = [
            ResourceTierScanner.scan(SettingsPathResolver.clean_input(self._edits[1].text())),
            ResourceTierScanner.scan(SettingsPathResolver.clean_input(self._edits[3].text())),
        ]
        self.update()

    def _tick(self) -> None:
        step = 0.24
        self._close_hover_anim += ((1.0 if self._hover_close else 0.0) - self._close_hover_anim) * step
        for i in range(7):
            target = 1.0 if self._hover_button == i else 0.0
            self._hover_anim[i] += (target - self._hover_anim[i]) * step
        self.update()

    # ------------------------------------------------------------------ 绘制
    def paintEvent(self, event):  # noqa: N802
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        p.setRenderHint(QPainter.RenderHint.TextAntialiasing, True)
        p.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform, True)
        p.setClipPath(_round_path(_rect(0.8, 0.8, BASE_W - 1.6, BASE_H - 1.6), 24.5))
        full = _rect(0, 0, BASE_W, BASE_H)
        p.fillRect(full, _grad(full, (10, 15, 29), (6, 10, 20), 112))
        _glow(p, 112, 150, 400, CN_A, 23)
        _glow(p, 1165, 155, 430, TEAL, 23)
        _glow(p, 70, 690, 390, GOLD, 13)

        self._draw_header(p)
        self._draw_region_card(p, _rect(40, 108, 1200, 244), "国服", "CN", CN_A, CN_B, self._scans[0], 0)
        self._draw_region_card(p, _rect(40, 368, 1200, 244), "国际服", "GLOBAL", GL_A, GL_B, self._scans[1], 2)
        self._draw_buttons(p)

        status_color = DANGER if self._status_error else MUTED
        shown = _elide(p, self._status_message.replace("\r", " ").replace("\n", " "), F_SMALL, 880)
        _text(p, 42, 706, shown, F_SMALL, status_color)
        _text_right(p, BASE_W - 40, 708, "保存到 settings.json · 不移动或复制游戏文件", F_TINY, MUTED)
        p.setClipping(False)
        _stroke_round(p, _rect(0.8, 0.8, BASE_W - 1.6, BASE_H - 1.6), 24.5,
                      _grad(full, (124, 112, 146), (35, 47, 76), 125, 165, 55), 1.2)
        p.end()

    def _draw_header(self, p: QPainter) -> None:
        icon = _rect(40, 27, 40, 40)
        _fill_round(p, icon, 12, QColor(27, 36, 55))
        _stroke_round(p, icon, 12, _col(TEAL, 118), 1.1)
        cx, cy = 60, 47
        pen = QPen(_col(_mix(TEAL, TEXT, 0.2)), 1.9)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(pen)
        p.setBrush(Qt.BrushStyle.NoBrush)
        p.drawEllipse(QPointF(cx, cy), 8.2, 8.2)
        p.drawEllipse(QPointF(cx, cy), 3, 3)
        for i in range(8):
            a = i * math.pi / 4
            p.drawLine(QPointF(cx + math.cos(a) * 8.5, cy + math.sin(a) * 8.5),
                       QPointF(cx + math.cos(a) * 11.7, cy + math.sin(a) * 11.7))
        _text(p, 94, 22, "路径与资源设置", F_TITLE, TEXT)
        _spaced(p, 95, 57, "PATHS & RESOURCE TIERS  /  UHD · HD · SD", _font(9, False, "Bahnschrift"), MUTED, 1.0)
        if self._close_hover_anim > 0.01:
            _fill_round(p, self._close_rect, 11, _col(DANGER, int(self._close_hover_anim * 220)))
        cpen = QPen(_col(_mix(MUTED, TEXT, self._close_hover_anim)), 1.55)
        cpen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(cpen)
        ccx, ccy = self._close_rect.x() + 18, self._close_rect.y() + 18
        p.drawLine(QPointF(ccx - 5, ccy - 5), QPointF(ccx + 5, ccy + 5))
        p.drawLine(QPointF(ccx + 5, ccy - 5), QPointF(ccx - 5, ccy + 5))
        line = _rect(40, 86, 1200, 1)
        p.fillRect(line, _grad(line, (116, 126, 159), (116, 126, 159), 0, 64, 8))

    def _draw_region_card(self, p: QPainter, r: QRectF, name: str, lang: str,
                          a1: tuple, a2: tuple, scan, base: int) -> None:
        path = _round_path(r, 23)
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_grad(r, _mix((22, 30, 49), a1, 0.04), (14, 21, 37), 100))
        p.drawPath(path)
        p.save()
        p.setClipPath(path)
        _glow(p, r.x() + 70, r.y() + 10, 170, a1, 21)
        _glow(p, r.right() - 80, r.y() + 20, 220, a2, 13)
        p.restore()
        _stroke_round(p, r, 23, _grad(r, a1, (39, 51, 77), 20, 93, 255), 1.15)
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_col(a1))
        p.drawEllipse(QPointF(r.x() + 29, r.y() + 27), 4, 4)
        _text(p, r.x() + 42, r.y() + 15, name + "  ·  启动器与客户端路径", F_CARD_TITLE, TEXT)
        app_id = getattr(scan, "app_id", "") or "AppID 未识别"
        version = getattr(scan, "version", "") or "版本未识别"
        info = "{}  /  {}  /  {}".format(lang, app_id if getattr(scan, "app_id", "") else "AppID 未识别",
                                         version if getattr(scan, "version", "") else "版本未识别")
        _text(p, r.right() - 340, r.y() + 23, info, F_TINY, MUTED)
        _text(p, r.x() + 27, r.y() + 54, "启动器文件夹", F_LABEL, TEXT_SOFT)
        _text(p, r.x() + 27, r.y() + 126,
              "客户端文件夹（自动识别）" if self._client_auto[base // 2] else "客户端文件夹（手动指定）",
              F_LABEL, FAINT if self._client_auto[base // 2] else TEXT_SOFT)
        for i in range(2):
            idx = base + i
            locked = self._locked(idx)
            box = self._input_rects[idx]
            _fill_round(p, box, 12, QColor(16, 22, 34) if locked else QColor(14, 23, 39))
            _stroke_round(p, box, 12, _col(a1, 155) if (not locked and self._hover_input == idx) else QColor(46, 61, 91), 1.1)
            br = self._browse_rects[idx]
            hover = 0.0 if locked else self._hover_anim[3 + idx]
            top = QColor(19, 25, 38) if locked else _mix((24, 34, 54), a1, 0.07 + hover * 0.1)
            _fill_round(p, br, 12, top)
            _stroke_round(p, br, 12,
                          QColor(42, 52, 72) if locked else _col(a1, int(100 + hover * 110)), 1.05)
            _text_center(p, br, "自动识别" if locked else "浏览…", F_CHIP,
                         FAINT if locked else _mix(TEXT_SOFT, TEXT, hover * 0.5))
        sy = r.y() + 202
        _text(p, r.x() + 27, sy + 3, "自动扫描", F_TINY, MUTED)
        x = r.x() + 105
        installed = list(getattr(scan, "installed_tiers", []) or [])
        for tier in ("UHD", "HD", "SD"):
            found = tier in installed
            chip = _rect(x, sy, 73, 24)
            _fill_round(p, chip, 12, _col(a1, 34) if found else QColor(22, 29, 46))
            _stroke_round(p, chip, 12, _col(a1, 155) if found else QColor(48, 59, 83), 1.0)
            _text_center(p, chip, ("✓ " if found else "") + tier, F_CHIP,
                         _mix(a1, TEXT, 0.22) if found else FAINT)
            x += 81
        if getattr(scan, "looks_like_game", False) and getattr(scan, "preferred_tier", ""):
            preferred = scan.preferred_tier
            _text(p, x + 10, sy + 2,
                  "检测到 {} 档，启动时优先使用 {}（-krqlv={}）".format(len(installed), preferred, preferred.lower()),
                  F_SMALL, SUCCESS)
        else:
            msg = getattr(scan, "error", "") or "选择有效的游戏客户端文件夹后将自动识别档位。"
            _text(p, x + 10, sy + 3, msg, F_TINY, AMBER if getattr(scan, "exists", False) else MUTED)

    def _draw_buttons(self, p: QPainter) -> None:
        labels = ("恢复默认路径", "取消", "保存并应用")
        for i, r in enumerate(self._button_rects):
            hover = 0.0 if self._busy else self._hover_anim[i]
            path = _round_path(r, 17)
            if hover > 0.02:
                _glow(p, r.center().x(), r.center().y() + 6, r.width() * 0.56,
                      (88, 227, 210) if i == 2 else (GOLD if i == 0 else TEAL),
                      int((20 if i == 2 else 32) * hover))
            if i == 2:
                c1 = _mix((88, 227, 210), TEXT, hover * 0.22)
                c2 = _mix((81, 163, 242), TEXT, hover * 0.16)
                p.setPen(Qt.PenStyle.NoPen)
                p.setBrush(_grad(r, (40, 64, 82) if self._busy else c1,
                                 (31, 51, 70) if self._busy else c2, 15))
                p.drawPath(path)
                _stroke_round(p, r, 17, _col((196, 255, 246), int(hover * 140)), 1.1 * hover)
                _text_center(p, r, "正在应用…" if self._busy else labels[i], F_BUTTON,
                             (135, 157, 172) if self._busy else (12, 25, 37))
            else:
                top = _mix((24, 33, 53), GOLD if i == 0 else TEAL, 0.045 + hover * 0.14)
                p.setPen(Qt.PenStyle.NoPen)
                p.setBrush(_grad(r, top, (17, 25, 43), 90))
                p.drawPath(path)
                _stroke_round(p, r, 17, _col(GOLD if i == 0 else (130, 150, 180), int(80 + hover * 130)),
                              1.1 + hover * 0.45)
                _text_center(p, r, labels[i], F_BUTTON, _mix(TEXT_SOFT, (255, 255, 255), hover * 0.7))
        _text(p, 228, 649, "自动扫描的是客户端目录内实际存在的画质资源；保存后主页卡片与直启参数会同步更新。",
              F_SMALL, MUTED)

    # ------------------------------------------------------------------ 交互
    def _hit(self, x: float, y: float) -> str:
        pt = QPointF(x, y)
        if self._close_rect.contains(pt):
            return "close"
        for i, r in enumerate(self._button_rects):
            if r.contains(pt):
                return "button:" + str(i)
        for i, r in enumerate(self._browse_rects):
            if r.contains(pt) and not self._locked(i):
                return "browse:" + str(i)
        for i, r in enumerate(self._input_rects):
            if r.contains(pt) and not self._locked(i):
                return "input:" + str(i)
        return "drag" if y < 84 else "none"

    def mouseMoveEvent(self, event):  # noqa: N802
        pos = event.position()
        hit = self._hit(pos.x(), pos.y())
        self._hover_close = hit == "close"
        if hit.startswith("button:"):
            self._hover_button = int(hit.split(":")[1])
        elif hit.startswith("browse:"):
            self._hover_button = 3 + int(hit.split(":")[1])
        else:
            self._hover_button = -1
        self._hover_input = int(hit.split(":")[1]) if hit.startswith("input:") else -1
        if hit.startswith(("close", "button:", "browse:", "input:")):
            self.setCursor(Qt.CursorShape.PointingHandCursor)
        elif pos.y() < 84:
            self.setCursor(Qt.CursorShape.SizeAllCursor)
        else:
            self.setCursor(Qt.CursorShape.ArrowCursor)
        if self._drag_offset is not None and event.buttons() & Qt.MouseButton.LeftButton:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
        event.accept()

    def leaveEvent(self, event):  # noqa: N802
        self._hover_close = False
        self._hover_button = -1
        self._hover_input = -1
        self._drag_offset = None
        self.setCursor(Qt.CursorShape.ArrowCursor)
        super().leaveEvent(event)

    def mousePressEvent(self, event):  # noqa: N802
        if event.button() != Qt.MouseButton.LeftButton:
            return
        pos = event.position()
        hit = self._hit(pos.x(), pos.y())
        if pos.y() < 84 and hit == "drag":
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()
        event.accept()

    def mouseReleaseEvent(self, event):  # noqa: N802
        if event.button() != Qt.MouseButton.LeftButton:
            return
        self._drag_offset = None
        hit = self._hit(event.position().x(), event.position().y())
        if hit == "close":
            self.reject()
        elif hit.startswith("browse:"):
            self._browse(int(hit.split(":")[1]))
        elif hit.startswith("button:"):
            idx = int(hit.split(":")[1])
            if idx == 0:
                self._reset_defaults()
            elif idx == 1:
                self.reject()
            elif idx == 2:
                self._save_and_apply()
        event.accept()

    def keyPressEvent(self, event):  # noqa: N802
        if event.key() == Qt.Key.Key_Escape and not self._busy:
            self.reject()
        elif event.key() == Qt.Key.Key_F5 and not self._busy:
            self.rescan()
        else:
            super().keyPressEvent(event)

    def _browse(self, index: int) -> None:
        if self._locked(index):
            return
        descriptions = (
            "选择国服官方启动器文件夹（包含 launcher.exe）",
            "选择国服客户端文件夹（包含 Wuthering Waves.exe）",
            "选择国际服官方启动器文件夹（包含 launcher.exe）",
            "选择国际服客户端文件夹（包含 Wuthering Waves.exe）",
        )
        current = SettingsPathResolver.clean_input(self._edits[index].text())
        chosen = QFileDialog.getExistingDirectory(self, descriptions[index], current if os.path.isdir(current) else "")
        if chosen:
            self._edits[index].setText(os.path.normpath(chosen))

    def _reset_defaults(self) -> None:
        defaults = AppSettings.from_options(ManagerOptions.create_unconfigured_defaults())
        self._edits[0].setText(defaults.china_launcher_dir)
        self._edits[2].setText(defaults.global_launcher_dir)
        self.sync_auto_clients()
        self._status_error = False
        self._status_message = "已填入工具默认启动器路径；确认客户端识别与扫描结果后点「保存并应用」。"
        self.update()

    def _save_and_apply(self) -> None:
        if self._busy:
            return
        desired = AppSettings(
            china_launch_tier=self._initial.china_launch_tier,
            global_launch_tier=self._initial.global_launch_tier,
            china_launcher_dir=SettingsPathResolver.canonical_launcher(self._edits[0].text()),
            global_launcher_dir=SettingsPathResolver.canonical_launcher(self._edits[2].text()),
            china_client_dir=SettingsPathResolver.canonical_client(self._edits[1].text()),
            global_client_dir=SettingsPathResolver.canonical_client(self._edits[3].text()),
        )
        try:
            for path, label in ((desired.china_launcher_dir, "国服"), (desired.global_launcher_dir, "国际服")):
                if not os.path.isdir(path) or not os.path.isfile(os.path.join(path, "launcher.exe")):
                    raise SwitchException("{}启动器文件夹无效：目录中缺少 launcher.exe。\n{}".format(label, path))
            if os.path.normcase(os.path.abspath(desired.china_client_dir)) == os.path.normcase(os.path.abspath(desired.global_client_dir)):
                raise SwitchException("国服客户端文件夹与国际服客户端文件夹不能填写同一个路径。")
            for path, label in ((desired.china_client_dir, "国服"), (desired.global_client_dir, "国际服")):
                scan = ResourceTierScanner.scan(path)
                if not scan.looks_like_game:
                    raise SwitchException("{}客户端文件夹无效：{}".format(label, scan.error or path))
                if not scan.preferred_tier:
                    raise SwitchException("{}客户端未检测到可用的 UHD / HD / SD 资源档位。".format(label))
        except Exception as exc:  # noqa: BLE001
            self._status_error = True
            self._status_message = "路径验证失败：" + str(exc)
            self.update()
            QMessageBox.warning(self, "路径设置无效", str(exc))
            return

        self._busy = True
        self._status_message = "正在验证路径、连接目录入口并保存设置…"
        self._status_error = False
        self.update()
        QApplication.processEvents()
        try:
            status, _repaired = SettingsApplier.apply(desired)
            self.result_status = status
            self._busy = False
            self.accept()
        except Exception as exc:  # noqa: BLE001
            self._busy = False
            self._status_error = True
            self._status_message = "设置未应用：" + str(exc)
            self.update()
            QMessageBox.warning(self, "设置未应用", str(exc) + "\n\n原设置与现有入口保持不变。")
