"""抽卡档案对话框：按原版 C# GachaForm 自绘复刻。"""

from __future__ import annotations

import math
import os
import subprocess

from PySide6.QtCore import QPoint, QPointF, QRectF, Qt, QThread, QTimer, Signal
from PySide6.QtGui import QColor, QFont, QFontMetricsF, QPainter, QPen, QPolygonF
from PySide6.QtWidgets import (
    QApplication, QDialog, QFileDialog,
)

from .. import gacha_data as gd
from ..gacha_icons import get_icons, is_weapon
from . import message_dialog as md
from .painter import (
    AMBER,
    BASE_H,
    BASE_W,
    DANGER,
    FAINT,
    GL_A,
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
    _spaced,
    _stroke_round,
    _text as _painter_text,
    _text_center,
    _text_right,
)


def _text(p: QPainter, value: str, font: QFont, color, x: float, y: float, alpha: int = 255) -> None:
    """与 C# Draw.Text 保持一致的参数顺序。"""
    _painter_text(p, x, y, value, font, color, alpha)

GOLD = AMBER
GOLD_BRIGHT = (255, 220, 150)
VIOLET = (172, 154, 255)
TEAL = (82, 220, 206)
GALLERY_COLUMNS = 5
GALLERY_ROWS = 2
HISTORY_ROWS = 3

HERO_RECT = _rect(40, 148, 500, 168)
SUMMARY_STATS_RECT = _rect(552, 148, 350, 168)
POOL_RECT = _rect(914, 148, 326, 168)
GALLERY_RECT = _rect(40, 328, 630, 294)
HISTORY_RECT = _rect(684, 328, 556, 294)
CLOSE_RECT = _rect(BASE_W - 55, 24, 36, 36)

F_TITLE = _font(25, True)
F_CARD_TITLE = _font(30, True)
F_PANEL_TITLE = _font(18, True)
F_BODY = _font(15)
F_BODY_BOLD = _font(15, True)
F_SMALL = _font(12.5)
F_TINY = _font(11)
F_STAT_NUMBER = _font(34, True)
F_CHIP = _font(13, True)
F_BUTTON = _font(13.5, True)
F_STAR = _font(12, True)
F_SUB_TITLE = _font(17, True)
F_BIG_NUMBER = _font(22, True)
F_RANK = _font(25, True)
F_SMALL_BOLD = _font(13, True)
F_MICRO = _font(10)
F_MICRO_BOLD = _font(10, True)
F_MICRO_LATIN = _font(9, False, "Bahnschrift")
F_TAG = _font(9)

ACTION_LABELS = (
    "扫描日志并同步", "粘贴链接同步", "导入 JSON", "导出当前账号",
    "导出全部", "档案目录", "云同步 WebDAV",
)
ACTION_IDS = ("scan-log", "sync-link", "import", "export-one", "export-all", "open-dir", "webdav")
ACTION_WIDTHS = (200, 175, 132, 152, 132, 102, 235)


TAB_GAP = 6.0


def _tab_rects(count: int = 5) -> list[QRectF]:
    count = max(1, min(5, int(count or 1)))
    available = BASE_W - 80.0
    width = min(260.0, (available - TAB_GAP * (count - 1)) / count)
    return [_rect(40 + i * (width + TAB_GAP), 98, width, 36) for i in range(count)]


def _gallery_chip_rects() -> list[QRectF]:
    widths = (48.0, 48.0, 48.0)
    gap = 6.0
    x = GALLERY_RECT.right() - 22 - (48 * 3 + gap * 2)
    y = GALLERY_RECT.y() + 14
    out = []
    for w in widths:
        out.append(_rect(x, y, w, 25))
        x += w + gap
    return out


def _history_tab_rects() -> list[QRectF]:
    widths = (46.0, 78.0, 78.0, 46.0, 46.0)
    gap = 6.0
    x = HISTORY_RECT.x() + 22
    y = HISTORY_RECT.y() + 39
    out = []
    for w in widths:
        out.append(_rect(x, y, w, 26))
        x += w + gap
    return out


def _action_rects() -> list[QRectF]:
    out, x = [], 40.0
    for w in ACTION_WIDTHS:
        out.append(_rect(x, 642, w, 54))
        x += w + 12
    return out


def _text_width(p: QPainter, value: str, font: QFont) -> float:
    if not value:
        return 0.0
    return QFontMetricsF(font).horizontalAdvance(value)


def _fit_text(p: QPainter, value: str, font: QFont, max_width: float) -> str:
    if not value or max_width <= 0:
        return ""
    if _text_width(p, value, font) <= max_width:
        return value
    out = value
    while len(out) > 1 and _text_width(p, out + "…", font) > max_width:
        out = out[:-1]
    return out + "…"


def _fit_rect(bounds: QRectF, aspect: float) -> QRectF:
    if aspect <= 0:
        return bounds
    w, h = bounds.width(), bounds.height()
    if w / h > aspect:
        w = h * aspect
    else:
        h = w / aspect
    return _rect(bounds.x() + (bounds.width() - w) / 2, bounds.y() + (bounds.height() - h) / 2, w, h)


class _Worker(QThread):
    done = Signal(object)
    failed = Signal(str)
    status = Signal(str)

    def __init__(self, fn, *args):
        super().__init__()
        self._fn = fn
        self._args = args

    def run(self) -> None:
        try:
            self.done.emit(self._fn(*self._args))
        except Exception as exc:  # noqa: BLE001 - 后台异常回传主线程显示
            self.failed.emit(str(exc))


class GachaDialog(QDialog):
    def __init__(self, region=None, parent=None):
        super().__init__(parent)
        self.setWindowTitle("鸣潮 · 抽卡档案")
        self.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setMouseTracking(True)
        self.setFixedSize(int(BASE_W), int(BASE_H))
        self._store = gd.store_default()
        self._archive = gd.GachaArchive()
        self._archive_error: str | None = None
        self._selected_uid: str | None = None
        self._busy = False
        self._worker: _Worker | None = None
        self._status_message = "抽卡档案仅保存在本机，可随时导出 JSON 备份。"
        self._status_error = False
        self._hover_action = -1
        self._press_action = -1
        self._hover_tab = -1
        self._hover_gallery_chip = -1
        self._hover_history_tab = -1
        self._hover_close = False
        self._hover_anim = [0.0] * 7
        self._close_hover_anim = 0.0
        self._gallery_filter = 0
        self._history_filter = 0
        self._gallery_page = 0
        self._history_page = 0
        self._drag_offset: QPoint | None = None
        self._action_rects = _action_rects()
        self._icons = get_icons()

        self._anim = QTimer(self)
        self._anim.setInterval(40)
        self._anim.timeout.connect(self._tick)
        self._anim.start()
        self.reload_archive()

    # ------------------------------------------------------------------ 数据
    def reload_archive(self) -> None:
        try:
            self._archive = self._store.load()
            self._archive_error = None
        except gd.GachaException as exc:
            self._archive_error = str(exc)
            self._archive = gd.GachaArchive()
        ordered = self._ordered_accounts()
        if not any(a.uid == self._selected_uid for a in ordered):
            self._selected_uid = ordered[0].uid if ordered else None
        self._gallery_page = 0
        self._history_page = 0
        self.update()

    def _ordered_accounts(self) -> list[gd.GachaAccount]:
        return sorted(self._archive.accounts, key=lambda a: (-gd._ts(a.last_attempt_at), a.uid))

    def _selected_account(self) -> gd.GachaAccount | None:
        return self._archive.find(self._selected_uid or "")

    def _action_enabled(self, action: str) -> bool:
        if self._busy:
            return False
        if action in ("open-dir", "webdav"):
            return True
        if self._archive_error is not None:
            return False
        if action in ("scan-log", "sync-link", "import"):
            return True
        if action == "export-one":
            return self._selected_account() is not None
        if action == "export-all":
            return bool(self._archive.accounts)
        return False

    def _gallery_items(self, ins: gd.Insights) -> list[gd.OwnedFiveStar]:
        if self._gallery_filter == 1:
            return [o for o in ins.owned if not o.is_weapon]
        if self._gallery_filter == 2:
            return [o for o in ins.owned if o.is_weapon]
        return list(ins.owned)

    def _history_items(self, ins: gd.Insights) -> list[gd.FiveStarPull]:
        pulls = ins.five_star_pulls
        if self._history_filter != 0:
            pulls = [p for p in pulls if p.category == self._history_filter]
        return sorted(
            pulls,
            key=lambda p: (gd._ts(p.record.time), p.pool_id, p.record.resource_id, p.record.occurrence),
            reverse=True,
        )

    def _run_async(self, fn, *args) -> None:
        if self._busy:
            return
        self._busy = True
        self._status_error = False
        self.update()

        def on_done(result):
            self._busy = False
            self._worker = None
            self.reload_archive()
            if isinstance(result, gd.SyncResult):
                region_label = gd.region_name(result.region)
                self._status_message = (
                    "同步完成（{} · UID {}）：收到 {} 条，新增 {} 条，现有 {} 条{}。"
                ).format(region_label, gd.mask_uid(result.uid), result.received, result.added, result.total,
                         "（部分卡池失败）" if result.partial else "")
                self._status_error = result.partial
                if result.partial:
                    md.warning(self, "同步未完成（{}）".format(region_label), "\n".join(result.warnings[:6]))
                self._maybe_auto_sync(result.added, result.region)
            elif isinstance(result, tuple) and len(result) == 3 and isinstance(result[0], int):
                received, added, accounts = result
                regions: list[str] = []
                for uid in accounts:
                    account = self._archive.find(uid)
                    region = account.region if account is not None else gd.region_from_uid(uid)
                    label = gd.region_name(region)
                    if label not in regions:
                        regions.append(label)
                server_text = "、".join(regions) or "未知区服"
                self._status_message = "导入完成（{}）：读取 {} 条，新增 {} 条，涉及 {} 个账号。".format(
                    server_text, received, added, len(accounts))
            elif hasattr(result, "success") and hasattr(result, "message"):
                self._status_message = result.message or "云同步完成。"
                self._status_error = not result.success
            self.update()

        def on_fail(message):
            self._busy = False
            self._worker = None
            self._status_error = True
            self._status_message = message.splitlines()[0] if message else "操作失败。"
            self.update()
            md.warning(self, "抽卡档案", message)

        self._worker = _Worker(fn, *args)
        self._worker.done.connect(on_done)
        self._worker.failed.connect(on_fail)
        self._worker.start()

    def _maybe_auto_sync(self, new_records: int, region: str = "") -> None:
        try:
            from ..webdav import WebDavSettings, WebDavSync, load_settings
        except ImportError:
            return
        settings = load_settings(self._store.root_dir)
        if not settings.should_auto_sync(new_records) or not settings.password:
            return
        label = gd.region_name(region) if region in ("cn", "global") else ""
        title = "抽卡云同步（{}）".format(label) if label else "抽卡云同步"
        message = (
            "本次{}新增 {} 条抽卡记录，是否立即同步到 WebDAV？".format(label, new_records)
            if label else "本次新增 {} 条抽卡记录，是否立即同步到 WebDAV？".format(new_records)
        )
        if not md.confirm(
            self, title, message,
            ok_text="立即同步", cancel_text="暂不同步",
        ):
            return
        self._run_async(lambda: WebDavSync(settings, self._store).sync())

    def _execute_action(self, index: int) -> None:
        action = ACTION_IDS[index]
        if action == "scan-log":
            self._status_message = "正在读取并解密游戏日志（国服 / 国际服）…"
            self.update()
            self._run_async(gd.sync_latest_from_logs, self._store)
        elif action == "sync-link":
            url, ok = md.ask_text(
                self, "粘贴链接同步", "请粘贴游戏内「唤取 → 唤取记录」页面的完整链接：",
                placeholder="https://...")
            if ok and url.strip():
                try:
                    parsed_link = gd.parse_link(url.strip())
                    start_label = "正在从{}官方接口同步卡池…".format(gd.region_name(parsed_link.region))
                except gd.GachaException:
                    start_label = "正在解析抽卡链接并同步卡池…"
                self._status_message = start_label
                self.update()
                self._run_async(gd.sync_from_url, self._store, url.strip())
        elif action == "import":
            path, _ = QFileDialog.getOpenFileName(self, "导入抽卡 JSON", "", "JSON 文件 (*.json)")
            if path:
                try:
                    with open(path, encoding="utf-8-sig") as fh:
                        text = fh.read()
                except OSError as exc:
                    md.warning(self, "导入失败", str(exc))
                    return
                self._run_async(gd.import_json, self._store, text)
        elif action == "export-one":
            account = self._selected_account()
            if account is None:
                return
            path, _ = QFileDialog.getSaveFileName(
                self, "导出当前账号", "wuwa-gacha-{}.json".format(account.uid), "JSON 文件 (*.json)")
            if path:
                try:
                    n = gd.export_account(self._archive, account.uid, path)
                    self._status_message = "已导出{}（UID {}）的 {} 条抽卡记录。".format(
                        gd.region_name(account.region or gd.region_from_uid(account.uid)),
                        gd.mask_uid(account.uid), n)
                    self.update()
                except gd.GachaException as exc:
                    md.warning(self, "导出失败", str(exc))
        elif action == "export-all":
            path, _ = QFileDialog.getSaveFileName(self, "导出全部账号", "wuwa-gacha-bundle.json", "JSON 文件 (*.json)")
            if path:
                try:
                    n = gd.export_all(self._archive, path)
                    counts = {"国服": 0, "国际服": 0}
                    for item in self._archive.accounts:
                        counts[gd.region_name(item.region or gd.region_from_uid(item.uid))] += len(item.records)
                    parts = ["{} {} 条".format(name, counts[name]) for name in ("国服", "国际服") if counts[name]]
                    suffix = "（{}）".format("、".join(parts)) if parts else ""
                    self._status_message = "已导出全部 {} 条抽卡记录{}。".format(n, suffix)
                    self.update()
                except gd.GachaException as exc:
                    md.warning(self, "导出失败", str(exc))
        elif action == "open-dir":
            os.makedirs(self._store.root_dir, exist_ok=True)
            try:
                os.startfile(self._store.root_dir)  # type: ignore[attr-defined]
            except OSError:
                subprocess.Popen(["explorer", self._store.root_dir])
        elif action == "webdav":
            try:
                from .webdav_dialog import WebDavForm
            except ImportError:
                self._status_message = "WebDAV 云同步模块加载失败。"
                self.update()
                return
            from .windowing import align_to_parent

            dialog = WebDavForm(self)
            align_to_parent(dialog)
            dialog.exec()
            self.reload_archive()
            self._status_message = "WebDAV 云同步窗口已关闭。"
            self.update()

    # ------------------------------------------------------------------ 交互
    def _hit(self, pt: QPointF) -> tuple[str, int]:
        if CLOSE_RECT.contains(pt):
            return "close", -1
        for i, r in enumerate(self._action_rects):
            if r.contains(pt) and self._action_enabled(ACTION_IDS[i]):
                return "action", i
        has_dashboard = self._archive_error is None and bool(self._archive.accounts)
        if has_dashboard:
            for i, r in enumerate(_gallery_chip_rects()):
                if r.contains(pt):
                    return "gallery", i
            for i, r in enumerate(_history_tab_rects()):
                if r.contains(pt):
                    return "history", i
            tabs = self._ordered_accounts()[:5]
            for i, r in enumerate(_tab_rects(len(tabs))):
                if r.contains(pt):
                    return "tab", i
        return "", -1

    def mouseMoveEvent(self, event) -> None:
        pt = QPointF(event.position())
        kind, idx = self._hit(pt)
        previous = (self._hover_close, self._hover_action, self._hover_gallery_chip,
                    self._hover_history_tab, self._hover_tab)
        self._hover_close = kind == "close"
        self._hover_action = idx if kind == "action" else -1
        self._hover_gallery_chip = idx if kind == "gallery" else -1
        self._hover_history_tab = idx if kind == "history" else -1
        self._hover_tab = idx if kind == "tab" else -1
        if previous != (self._hover_close, self._hover_action, self._hover_gallery_chip,
                        self._hover_history_tab, self._hover_tab):
            self.update()
        if self._drag_offset is not None:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
        clickable = bool(kind)
        self.setCursor(Qt.CursorShape.PointingHandCursor if clickable else (
            Qt.CursorShape.SizeAllCursor if pt.y() < 84 else Qt.CursorShape.ArrowCursor))

    def leaveEvent(self, event) -> None:  # noqa: N802
        self._hover_close = False
        self._hover_action = self._hover_tab = self._hover_gallery_chip = self._hover_history_tab = -1
        self._drag_offset = None
        self.setCursor(Qt.CursorShape.ArrowCursor)
        self.update()
        super().leaveEvent(event)

    def mousePressEvent(self, event) -> None:
        if event.button() != Qt.MouseButton.LeftButton or self._busy:
            return
        pt = QPointF(event.position())
        kind, idx = self._hit(pt)
        if kind == "close":
            self.close()
            return
        if kind == "gallery":
            self._gallery_filter = idx
            self._gallery_page = 0
            self.update()
            return
        if kind == "history":
            self._history_filter = idx
            self._history_page = 0
            self.update()
            return
        if kind == "action":
            self._press_action = idx
            return
        if kind == "tab":
            accounts = self._ordered_accounts()[:5]
            if 0 <= idx < len(accounts):
                self._selected_uid = accounts[idx].uid
                self._gallery_page = self._history_page = 0
                self.update()
            return
        if pt.y() < 84:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()

    def mouseReleaseEvent(self, event) -> None:
        pressed = self._press_action
        self._press_action = -1
        self._drag_offset = None
        if pressed >= 0 and not self._busy and self._action_rects[pressed].contains(QPointF(event.position())):
            self._execute_action(pressed)

    def wheelEvent(self, event) -> None:
        if self._busy or self._archive_error or not self._archive.accounts:
            return
        account = self._selected_account()
        if account is None:
            return
        pt = QPointF(event.position())
        direction = -1 if event.angleDelta().y() > 0 else 1
        ins = gd.compute_insights(account)
        if GALLERY_RECT.contains(pt):
            pages = max(1, (len(self._gallery_items(ins)) + GALLERY_COLUMNS * GALLERY_ROWS - 1) // (GALLERY_COLUMNS * GALLERY_ROWS))
            nxt = max(0, min(pages - 1, self._gallery_page + direction))
            if nxt != self._gallery_page:
                self._gallery_page = nxt
                self.update()
        elif HISTORY_RECT.contains(pt):
            pages = max(1, (len(self._history_items(ins)) + HISTORY_ROWS - 1) // HISTORY_ROWS)
            nxt = max(0, min(pages - 1, self._history_page + direction))
            if nxt != self._history_page:
                self._history_page = nxt
                self.update()

    def keyPressEvent(self, event) -> None:
        if self._busy:
            return
        if event.key() == Qt.Key.Key_Escape:
            self.close()
        elif event.key() == Qt.Key.Key_F5:
            self.reload_archive()
        elif event.key() == Qt.Key.Key_Return and self._action_enabled("scan-log"):
            self._execute_action(0)
        else:
            super().keyPressEvent(event)

    def _tick(self) -> None:
        ease = 0.42
        dirty = False
        for i in range(7):
            target = 1.0 if self._hover_action == i else 0.0
            cur = self._hover_anim[i]
            if abs(target - cur) > 0.003:
                self._hover_anim[i] = cur + (target - cur) * ease
                dirty = True
        target = 1.0 if self._hover_close else 0.0
        if abs(target - self._close_hover_anim) > 0.003:
            self._close_hover_anim += (target - self._close_hover_anim) * ease
            dirty = True
        if dirty or self._busy:
            self.update()

    # ------------------------------------------------------------------ 绘制
    def paintEvent(self, _event) -> None:
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing)
        p.setRenderHint(QPainter.RenderHint.TextAntialiasing)
        p.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform)
        full = _rect(0, 0, BASE_W, BASE_H)
        _fill_round(p, full, 24, _grad(full, (11, 15, 29), (6, 9, 19), 112))
        _glow(p, 1180, 70, 430, GOLD, 29)
        _glow(p, 80, 690, 450, GL_A, 19)
        self._draw_header(p)
        if self._archive_error is not None:
            self._draw_archive_error(p)
        elif not self._archive.accounts:
            self._draw_empty(p)
        else:
            self._draw_dashboard(p)
        self._draw_actions(p)
        self._draw_footer(p)
        _stroke_round(p, _rect(0.8, 0.8, BASE_W - 1.6, BASE_H - 1.6), 24.5,
                      _grad(full, (102, 133, 102), (47, 76, 35), 125, 165, 55), 1.2)

    @staticmethod
    def _draw_star(p: QPainter, cx: float, cy: float, outer: float, inner: float, color) -> None:
        pts = QPolygonF([
            QPointF(cx + math.cos(-math.pi / 2 + i * math.pi / 4) * (outer if i % 2 == 0 else inner),
                    cy + math.sin(-math.pi / 2 + i * math.pi / 4) * (outer if i % 2 == 0 else inner))
            for i in range(8)
        ])
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_col(color) if isinstance(color, tuple) else color)
        p.drawPolygon(pts)

    def _draw_header(self, p: QPainter) -> None:
        icon = _rect(40, 27, 40, 40)
        _fill_round(p, icon, 12, (38, 42, 54))
        _stroke_round(p, icon, 12, _col(GOLD, 145), 1.1)
        self._draw_star(p, 60, 47, 9.5, 3.7, GOLD_BRIGHT)
        _text(p, "抽卡档案", F_TITLE, TEXT, 94, 22)
        _spaced(p, 95, 57, "CONVENE ARCHIVE  /  LOCAL · PERMANENT", F_MICRO_LATIN, MUTED, 1.0)
        h = self._close_hover_anim
        if h > 0.01:
            _fill_round(p, CLOSE_RECT, 11, _col(DANGER, int(h * 220)))
        cpen = QPen(_col(_mix(MUTED, TEXT, h)), 1.55)
        cpen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(cpen)
        cx, cy = CLOSE_RECT.x() + 18, CLOSE_RECT.y() + 18
        p.drawLine(QPointF(cx - 5, cy - 5), QPointF(cx + 5, cy + 5))
        p.drawLine(QPointF(cx + 5, cy - 5), QPointF(cx - 5, cy + 5))
        line = _rect(40, 86, 1200, 1)
        _fill_round(p, line, 0, _grad(line, (116, 126, 159), (116, 126, 159), 0, 64, 8))
        if self._busy:
            label = "正在同步 · 请稍候"
            w = _text_width(p, label, F_SMALL) + 30
            pill = _rect(BASE_W - 70 - w, 31, w, 32)
            _fill_round(p, pill, 16, _col(GOLD, 23))
            _stroke_round(p, pill, 16, _col(GOLD, 92), 1.0)
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_col(GOLD))
            p.drawEllipse(QPointF(pill.x() + 16.5, pill.y() + 15.5), 3.5, 3.5)
            _text(p, label, F_SMALL, GOLD_BRIGHT, pill.x() + 26, pill.y() + 7.2)

    def _draw_archive_error(self, p: QPainter) -> None:
        card = _rect(40, 100, 1200, 522)
        _fill_round(p, card, 25, (25, 24, 35))
        _stroke_round(p, card, 25, _col(DANGER, 120), 1.3)
        _text(p, "抽卡档案需要处理", F_CARD_TITLE, DANGER, 82, 150)
        _text(p, self._archive_error or "", F_BODY, TEXT_SOFT, 84, 215)
        _text(p, "已有档案不会被覆盖。请先打开「档案目录」，备份 gacha-data.json 与 backups 文件夹。", F_BODY, TEXT_SOFT, 84, 265)
        _text(p, "可从 backups 中挑选最近的正常备份改名为 gacha-data.json 后重开本窗口；如需协助请保留原文件。", F_SMALL, MUTED, 84, 305)

    def _draw_empty(self, p: QPainter) -> None:
        card = _rect(40, 100, 1200, 522)
        p.save()
        p.setClipPath(_round_path(card, 25))
        _fill_round(p, card, 25, _grad(card, (23, 30, 49), (14, 20, 36), 100))
        _glow(p, 1090, 340, 250, GOLD, 32)
        _glow(p, 1180, 470, 190, GL_A, 18)
        self._draw_archive_emblem(p, 1082, 352)
        p.restore()
        _stroke_round(p, card, 25, _grad(card, GOLD, GL_A, 20, 108, 72), 1.25)
        _text(p, "L O C A L   ·   P E R M A N E N T   ·   P R I V A T E", F_TINY, GOLD, 84, 138)
        _text(p, "把每一次唤取，留在本机。", F_CARD_TITLE, TEXT, 82, 178)
        _text(p, "官方记录会滚动过期；保存到这里的记录由你掌握。", F_BODY, TEXT_SOFT, 84, 234)
        for y, num, text in (
            (306, "01", "在游戏内打开「唤取 → 唤取记录」，让日志写入最新链接。"),
            (360, "02", "回到这里点击「扫描日志并同步」，13 个卡池的结果自动去重归档。"),
            (414, "03", "随时导出 JSON 备份；重装、换电脑或迁移后导入即可恢复。"),
        ):
            _fill_round(p, _rect(84, y, 39, 27), 9, _col(GOLD, 25))
            _text_center(p, _rect(84, y + 0.5, 39, 26), num, F_STAR, GOLD_BRIGHT)
            _text(p, text, F_BODY, TEXT_SOFT, 136, y)
        sep = _rect(84, 472, 700, 1)
        _fill_round(p, sep, 0, _grad(sep, GOLD, GOLD, 0, 70, 0))
        _text(p, "官方接口通常只保留近期约 6 个月；同步到本机后，旧记录会一直保留。", F_SMALL, TEXT_SOFT, 84, 492)
        _text(p, "档案只保存 UID、卡池与抽卡结果，不保存抽卡链接、临时令牌或账号密码。", F_SMALL, MUTED, 84, 522)
        _text(p, "已使用 ww-manager / wuwa-gacha-tool / WaveTools？点「导入 JSON」即可合并历史。", F_SMALL, MUTED, 84, 552)

    def _draw_archive_emblem(self, p: QPainter, cx: float, cy: float) -> None:
        p.setPen(QPen(_col(GOLD, 68), 1.2))
        p.setBrush(Qt.BrushStyle.NoBrush)
        p.drawEllipse(QPointF(cx, cy), 111, 111)
        p.setPen(QPen(_col(GL_A, 45), 1.0))
        p.drawEllipse(QPointF(cx, cy), 88, 88)
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_col(GOLD, 22))
        p.drawEllipse(QPointF(cx, cy), 66, 66)
        self._draw_star(p, cx, cy, 52, 17, _col(GOLD_BRIGHT, 222))
        self._draw_star(p, cx + 83, cy - 64, 9, 3.3, _col(GL_A, 190))
        self._draw_star(p, cx - 89, cy + 60, 7, 2.5, _col(GOLD, 185))
        p.setBrush(_col(TEXT, 160))
        p.drawEllipse(QPointF(cx + 78.5, cy + 88.5), 2.5, 2.5)

    def _draw_dashboard(self, p: QPainter) -> None:
        accounts = self._ordered_accounts()[:5]
        rects = _tab_rects(len(accounts))
        for i, account in enumerate(accounts):
            sel = account.uid == self._selected_uid
            hovered = self._hover_tab == i
            r = rects[i]
            tint = GOLD if sel else ((205, 180, 130) if hovered else (125, 141, 168))
            _fill_round(p, r, 13, _col(GOLD, 27) if sel else (
                (28, 39, 62) if hovered else (17, 24, 41)))
            _stroke_round(p, r, 13, _col(GOLD, 170) if sel else (
                _col(GOLD, 120) if hovered else _col((43, 55, 81))), 1.25 if sel else (1.15 if hovered else 1.0))
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_col(tint))
            p.drawEllipse(QPointF(r.x() + 18, r.y() + 19), 4, 4)
            primary = "{} · UID {}".format(gd.region_name(account.region), gd.mask_uid(account.uid))
            _text(p, primary, F_CHIP, GOLD_BRIGHT if sel else (TEXT if hovered else TEXT_SOFT), r.x() + 30, r.y() + 9.2)
            suffix, state = gd.link_expiry_state(account)
            if suffix:
                sx = r.x() + 30 + _text_width(p, primary, F_CHIP) + 4
                tag = "· " + suffix
                tag_width = _text_width(p, tag, F_TAG)
                if sx + tag_width <= r.right() - 8:
                    if state == "expired":
                        tag_color = (255, 165, 150) if sel else (255, 138, 124)
                    else:
                        tag_color = (232, 208, 162) if sel else (112, 205, 196)
                    _text_center(p, _rect(sx, r.y(), tag_width + 2, r.height()),
                                 tag, F_TAG, tag_color, 235 if sel else 215)
        if not rects or rects[-1].right() < BASE_W - 210:
            _text_right(p, BASE_W - 40, 112, "多账号按 UID 分库保存，互不混合", F_TINY, MUTED)
        account = self._selected_account()
        if account is None:
            return
        ins = gd.compute_insights(account)
        self._draw_hero(p, HERO_RECT, account, ins)
        self._draw_summary_stats(p, SUMMARY_STATS_RECT, ins)
        self._draw_pool_panel(p, POOL_RECT, ins.basic)
        self._draw_gallery(p, GALLERY_RECT, ins)
        self._draw_history(p, HISTORY_RECT, ins)

    def _draw_card_base(self, p: QPainter, r: QRectF, accent, glow_alpha: int) -> None:
        p.save()
        p.setClipPath(_round_path(r, 21))
        _fill_round(p, r, 21, _grad(r, (22, 30, 50), (12, 18, 34), 118))
        _glow(p, r.right() - 70, r.y() + 20, 160, accent, glow_alpha)
        _glow(p, r.x() + 30, r.bottom() - 10, 150, accent, max(6, glow_alpha // 2))
        p.restore()
        _stroke_round(p, r, 21, (38, 49, 75), 1.05)

    def _draw_tag(self, p: QPainter, x: float, y: float, text: str, color) -> float:
        w = _text_width(p, text, F_TINY) + 18
        r = _rect(x, y, w, 23)
        _fill_round(p, r, 11.5, _col(color, 24))
        _stroke_round(p, r, 11.5, _col(color, 95), 1.0)
        _text_center(p, _rect(x, y - 0.5, w, 23), text, F_TINY, color)
        return x + w + 6

    def _draw_artwork_tile(self, p: QPainter, tile: QRectF, name: str, resource_type: str,
                           radius: float, weapon: bool, inset: float) -> None:
        p.save()
        p.setClipPath(_round_path(tile, radius))
        _fill_round(p, tile, radius, _grad(tile, (76, 43, 45), (24, 23, 39), 118))
        _glow(p, tile.x() + tile.width() * 0.5, tile.y() + tile.height() * 0.78,
              tile.width() * 0.85, GL_A if weapon else GOLD, 26)
        art = self._icons.get(name, resource_type)
        if art is not None:
            pad = min(inset, min(tile.width(), tile.height()) * 0.2)
            bounds = _rect(tile.x() + pad, tile.y() + pad,
                           max(1.0, tile.width() - pad * 2), max(1.0, tile.height() - pad * 2))
            dest = _fit_rect(bounds, art.width() / float(art.height()))
            p.drawPixmap(dest.toRect(), art, art.rect())
        else:
            _text_center(p, tile, "?", F_BIG_NUMBER, _col(TEXT_SOFT, 155))
        p.restore()
        _stroke_round(p, tile, radius, _col(GL_A if weapon else GOLD, 105 if weapon else 140), 1.1)

    def _draw_hero(self, p: QPainter, r: QRectF, account: gd.GachaAccount, ins: gd.Insights) -> None:
        self._draw_card_base(p, r, GOLD, 18)
        _fill_round(p, _rect(r.x() + 22, r.y() + 17, 3.5, 15), 1.7, GOLD)
        _text(p, "抽卡总结", F_SUB_TITLE, TEXT, r.x() + 33, r.y() + 13)
        _text(p, "{} · UID {}".format(gd.region_name(account.region), gd.mask_uid(account.uid)),
              F_MICRO, MUTED, r.x() + 112, r.y() + 20)
        _text(p, _fit_text(p, ins.rank_title, F_RANK, 300), F_RANK, GOLD_BRIGHT, r.x() + 22, r.y() + 39)
        basic = "总抽数 {}  ·  五星 {}  ·  出率 {}".format(
            format(ins.basic.total_pulls, ","), ins.basic.five_stars,
            "{:.2f}%".format(ins.basic.five_star_percent) if ins.basic.total_pulls else "—")
        _text(p, _fit_text(p, basic, F_TINY, 304), F_TINY, TEXT_SOFT, r.x() + 23, r.y() + 75)
        if ins.five_star_pulls:
            px = r.x() + 22
            py = r.y() + 98
            px = self._draw_tag(p, px, py, "最欧 {} 抽".format(ins.min_pity), GOLD_BRIGHT)
            px = self._draw_tag(p, px, py, "最非 {} 抽".format(ins.max_pity), AMBER)
            rate = "小保底不歪 {}%".format(round(ins.up_rate_percent)) if ins.up_rate_percent >= 0 else "小保底不歪 —"
            self._draw_tag(p, px, py, rate, TEAL)
        else:
            _text(p, "还没有五星记录，出金后展示欧皇评价。", F_TINY, MUTED, r.x() + 22, r.y() + 101)
        avg = "{:.1f} 抽".format(ins.average_pity) if ins.five_star_pulls else "—"
        _text(p, "平均出金 {}  ·  四星 {}".format(avg, ins.basic.four_stars), F_TINY, MUTED, r.x() + 22, r.y() + 138)

        tile = _rect(r.right() - 22 - 86, r.y() + 13, 86, 104)
        latest = ins.latest
        name = latest.record.name if latest else ""
        rtype = latest.record.resource_type if latest else ""
        weapon = latest.is_weapon if latest else False
        self._draw_artwork_tile(p, tile, name, rtype, 16, weapon, 3 if weapon else 4)
        if latest:
            _text_center(p, _rect(tile.x() - 10, tile.bottom() + 4, tile.width() + 20, 18),
                         _fit_text(p, name, F_SMALL_BOLD, tile.width() + 12), F_SMALL_BOLD, GOLD_BRIGHT)
        else:
            _text_center(p, _rect(tile.x(), tile.bottom() + 4, tile.width(), 18), "暂无五星", F_TINY, MUTED)
        if ins.latest_pool_id > 0:
            pool_label = gd.display_pool_name(ins.latest_pool_id).replace("唤取", "")
            pad_color = DANGER if ins.latest_pity >= 65 else (AMBER if ins.latest_pity >= 50 else GOLD_BRIGHT)
            pad_rect = _rect(tile.x() - 16, tile.bottom() + 23, tile.width() + 32, 15)
            _text_center(p, pad_rect, _fit_text(p, "{} 已垫 {} 抽".format(pool_label, ins.latest_pity), F_TINY, pad_rect.width()),
                         F_TINY, pad_color)

    def _draw_summary_stats(self, p: QPainter, r: QRectF, ins: gd.Insights) -> None:
        self._draw_card_base(p, r, TEAL, 14)
        pad, gap = 16.0, 10.0
        tw = (r.width() - pad * 2 - gap) / 2
        th = (r.height() - pad * 2 - gap) / 2
        up_rate = "{}%".format(round(ins.up_rate_percent)) if ins.up_rate_percent >= 0 else "—"
        self._draw_metric_tile(p, _rect(r.x() + pad, r.y() + pad, tw, th), "小保底不歪", up_rate, TEAL, "50/50 胜率")
        self._draw_metric_tile(p, _rect(r.x() + pad + tw + gap, r.y() + pad, tw, th), "五星数",
                               format(ins.basic.five_stars, ","), GOLD_BRIGHT,
                               "角色 {} · 武器 {} 种".format(ins.owned_characters, ins.owned_weapons))
        self._draw_metric_tile(p, _rect(r.x() + pad, r.y() + pad + th + gap, tw, th), "每UP角色需",
                               "{:.1f} 抽".format(ins.average_up_character_pulls) if ins.average_up_character_pulls >= 0 else "—",
                               GOLD_BRIGHT, "活动角色 UP")
        self._draw_metric_tile(p, _rect(r.x() + pad + tw + gap, r.y() + pad + th + gap, tw, th), "每UP武器需",
                               "{:.1f} 抽".format(ins.average_up_weapon_pulls) if ins.average_up_weapon_pulls >= 0 else "—",
                               VIOLET, "活动武器 UP")

    def _draw_metric_tile(self, p: QPainter, r: QRectF, label: str, value: str, color, sub: str) -> None:
        _fill_round(p, r, 14, (20, 28, 47))
        _stroke_round(p, r, 14, (37, 48, 72), 1.0)
        _fill_round(p, _rect(r.x() + 11, r.y() + 10, 3, 12), 1.5, _col(color, 220))
        _text(p, label, F_TINY, MUTED, r.x() + 19, r.y() + 7)
        _text(p, _fit_text(p, value, F_BIG_NUMBER, r.width() - 22), F_BIG_NUMBER, color, r.x() + 12, r.y() + 20)
        _text(p, _fit_text(p, sub, F_MICRO, r.width() - 24), F_MICRO, MUTED, r.x() + 12, r.y() + 47)

    def _draw_pool_panel(self, p: QPainter, r: QRectF, stats: gd.BasicStats) -> None:
        self._draw_card_base(p, r, GL_A, 14)
        _text(p, "卡池分布", F_SUB_TITLE, TEXT, r.x() + 22, r.y() + 12)
        _text_right(p, r.right() - 22, r.y() + 19, "{} 抽".format(format(stats.total_pulls, ",")), F_TINY, MUTED)
        pools = sorted(stats.by_pool.items(), key=lambda kv: (-kv[1], kv[0]))[:6]
        if not pools:
            _text(p, "还没有抽卡记录", F_SMALL, MUTED, r.x() + 22, r.y() + 68)
            return
        maximum = max(v for _, v in pools)
        tints = (GOLD, GL_A, VIOLET, (129, 163, 222))
        for i, (pool, count) in enumerate(pools):
            y = r.y() + 40 + i * 19
            tint = tints[min(i, 3)]
            _text(p, _fit_text(p, gd.display_pool_name(pool), F_MICRO, 82), F_MICRO, TEXT_SOFT, r.x() + 22, y + 1)
            back = _rect(r.x() + 112, y + 6, 136, 6)
            _fill_round(p, back, 3, (30, 41, 63))
            w = max(5.0, 136.0 * count / max(1, maximum))
            _fill_round(p, _rect(back.x(), back.y(), w, 6), 3, _col(tint, 230))
            _text_right(p, r.right() - 22, y - 1, format(count, ","), F_MICRO, TEXT)

    def _draw_filter_chip(self, p: QPainter, r: QRectF, text: str, selected: bool, hover: bool) -> None:
        fill = _col(GOLD, 40) if selected else ((27, 37, 59) if hover else (19, 26, 44))
        border = _col(GOLD, 175) if selected else (_col(GOLD, 100) if hover else (43, 55, 81))
        _fill_round(p, r, r.height() / 2, fill)
        _stroke_round(p, r, r.height() / 2, border, 1.0)
        _text_center(p, r, text, F_CHIP, GOLD_BRIGHT if selected else (TEXT if hover else TEXT_SOFT))

    def _draw_gallery(self, p: QPainter, r: QRectF, ins: gd.Insights) -> None:
        self._draw_card_base(p, r, GOLD, 16)
        _text(p, "五星收获", F_SUB_TITLE, TEXT, r.x() + 22, r.y() + 12)
        _text(p, "角色 {} 种 · 武器 {} 种".format(ins.owned_characters, ins.owned_weapons),
              F_TINY, MUTED, r.x() + 112, r.y() + 19)
        chips = _gallery_chip_rects()
        for i, rect in enumerate(chips):
            self._draw_filter_chip(p, rect, ("全部", "角色", "武器")[i],
                                   self._gallery_filter == i, self._hover_gallery_chip == i)
        items = self._gallery_items(ins)
        per_page = GALLERY_COLUMNS * GALLERY_ROWS
        pages = max(1, (len(items) + per_page - 1) // per_page)
        if self._gallery_page >= pages:
            self._gallery_page = pages - 1
        if not items:
            _text_center(p, _rect(r.x() + 22, r.y() + 100, r.width() - 44, 60),
                         "该分类还没有五星记录", F_BODY, MUTED)
            return
        left, top, gap_x, gap_y = r.x() + 22, r.y() + 48, 9.0, 8.0
        cell_w = (r.width() - 44 - gap_x * (GALLERY_COLUMNS - 1)) / GALLERY_COLUMNS
        cell_h = (r.height() - 48 - 14 - gap_y * (GALLERY_ROWS - 1)) / GALLERY_ROWS
        start = self._gallery_page * per_page
        for slot in range(per_page):
            index = start + slot
            if index >= len(items):
                break
            item = items[index]
            col, row = slot % GALLERY_COLUMNS, slot // GALLERY_COLUMNS
            cell = _rect(left + col * (cell_w + gap_x), top + row * (cell_h + gap_y), cell_w, cell_h)
            tile = _rect(cell.x() + (cell.width() - 70) / 2, cell.y() + 3, 70, 84)
            self._draw_artwork_tile(p, tile, item.name, item.resource_type, 14, item.is_weapon,
                                    3 if item.is_weapon else 4)
            badge = "×" + str(item.count)
            bw = max(24.0, _text_width(p, badge, F_MICRO_BOLD) + 14)
            br = _rect(tile.right() - bw + 5, tile.y() + 4, bw, 17)
            _fill_round(p, br, 8.5, _col((9, 13, 24), 205))
            _stroke_round(p, br, 8.5, _col(GOLD, 120), 1.0)
            _text_center(p, _rect(br.x(), br.y() - 0.5, br.width(), br.height()), badge, F_MICRO_BOLD, GOLD_BRIGHT)
            _text_center(p, _rect(cell.x(), tile.bottom() + 5, cell.width(), 17),
                         _fit_text(p, item.name, F_SMALL, cell.width()), F_SMALL, TEXT)
        if pages > 1:
            _text_right(p, r.right() - 22, r.bottom() - 17,
                        "第 {} / {} 页 · 滚轮翻页".format(self._gallery_page + 1, pages), F_MICRO, MUTED)

    def _draw_history(self, p: QPainter, r: QRectF, ins: gd.Insights) -> None:
        self._draw_card_base(p, r, GL_A, 14)
        _text(p, "出金记录", F_SUB_TITLE, TEXT, r.x() + 22, r.y() + 12)
        _text(p, "按卡池独立计算垫抽", F_TINY, MUTED, r.x() + 112, r.y() + 19)
        tabs = _history_tab_rects()
        for i, rect in enumerate(tabs):
            self._draw_filter_chip(p, rect, ("全部", "角色活动", "武器活动", "常驻", "其他")[i],
                                   self._history_filter == i, self._hover_history_tab == i)
        pad = ins.pad_for_category(self._history_filter)
        if pad is not None:
            self._draw_pad_row(p, r, r.y() + 74, pad)
            p.setPen(QPen(_col((62, 75, 102), 24), 1.0))
            p.drawLine(QPointF(r.x() + 22, r.y() + 120), QPointF(r.right() - 22, r.y() + 120))
            top = r.y() + 122
        else:
            top = r.y() + 76
        pulls = self._history_items(ins)
        pages = max(1, (len(pulls) + HISTORY_ROWS - 1) // HISTORY_ROWS)
        if self._history_page >= pages:
            self._history_page = pages - 1
        if not pulls:
            _text_center(p, _rect(r.x() + 22, top + 18, r.width() - 44, 60),
                         "该分类还没有五星出金记录", F_BODY, MUTED)
            return
        start = self._history_page * HISTORY_ROWS
        for row in range(HISTORY_ROWS):
            index = start + row
            if index >= len(pulls):
                break
            y = top + row * 50
            self._draw_history_row(p, r, y, pulls[index])
            if row < HISTORY_ROWS - 1 and index + 1 < len(pulls):
                p.setPen(QPen(_col((62, 75, 102), 24), 1.0))
                p.drawLine(QPointF(r.x() + 22, y + 47), QPointF(r.right() - 22, y + 47))
        if pages > 1:
            _text_right(p, r.right() - 22, r.bottom() - 17,
                        "第 {} / {} 页 · 滚轮翻页".format(self._history_page + 1, pages), F_MICRO, MUTED)

    def _draw_pad_row(self, p: QPainter, card: QRectF, y: float, pad: gd.PoolPad) -> None:
        tile = _rect(card.x() + 22, y + 2, 40, 40)
        p.save()
        p.setClipPath(_round_path(tile, 10))
        _fill_round(p, tile, 10, _grad(tile, (141, 101, 74), (84, 60, 50), 118))
        p.restore()
        _stroke_round(p, tile, 10, _col(GOLD, 130), 1.1)
        _text_center(p, _rect(tile.x(), tile.y() - 1, tile.width(), tile.height()), "?", F_BODY_BOLD, (235, 215, 196))
        name_x, right_limit = card.x() + 70, card.right() - 22
        pool_name = gd.display_pool_name(pad.pool_id).replace("唤取", "")
        name_w = max(42.0, _text_width(p, pool_name, F_MICRO))
        bar_max = max(120.0, right_limit - name_x - name_w - 12)
        label = "已垫 {} 抽".format(pad.pulls)
        text_w = _text_width(p, label, F_SMALL_BOLD)
        bar_w = min(bar_max, max(text_w + 30, bar_max * min(80, pad.pulls) / 80.0))
        bar = _rect(name_x, y + 9, bar_w, 26)
        p.save()
        p.setClipPath(_round_path(bar, 8))
        _fill_round(p, bar, 8, _grad(bar, (89, 220, 122), (47, 175, 84), 90))
        stripe = QPen(_col((255, 255, 255), 26), 7.0)
        p.setPen(stripe)
        for sx in range(int(bar.x() - bar.height()), int(bar.right() + bar.height()), 16):
            p.drawLine(QPointF(sx, bar.bottom()), QPointF(sx + bar.height(), bar.y()))
        p.restore()
        _stroke_round(p, bar, 8, _col((190, 255, 220), 95), 1.0)
        _text_center(p, bar, label, F_SMALL_BOLD, (10, 38, 20))
        _text(p, pool_name, F_MICRO, MUTED, bar.right() + 10, y + 15)

    def _draw_history_row(self, p: QPainter, card: QRectF, y: float, pull: gd.FiveStarPull) -> None:
        pity_color = SUCCESS if pull.pity <= 50 else (GOLD_BRIGHT if pull.pity <= 68 else DANGER)
        tile = _rect(card.x() + 22, y + 2, 40, 40)
        self._draw_artwork_tile(p, tile, pull.record.name, pull.record.resource_type,
                                10, pull.is_weapon, 2.5 if pull.is_weapon else 1.5)
        name_x, right_limit = card.x() + 70, card.right() - 22
        name_max = right_limit - 64 - name_x - (32 if (pull.is_loss or pull.is_up) else 0)
        name = _fit_text(p, pull.record.name, F_SMALL_BOLD, max(40.0, name_max))
        _text(p, name, F_SMALL_BOLD, TEXT, name_x, y)
        if pull.is_loss or pull.is_up:
            tag = "歪" if pull.is_loss else "UP"
            tag_color = DANGER if pull.is_loss else GOLD_BRIGHT
            tw = max(22.0, _text_width(p, tag, F_MICRO_BOLD) + 12)
            tr = _rect(name_x + _text_width(p, name, F_SMALL_BOLD) + 6, y + 2, tw, 16)
            _fill_round(p, tr, 8, _col(tag_color, 32))
            _stroke_round(p, tr, 8, _col(tag_color, 120), 1.0)
            _text_center(p, _rect(tr.x(), tr.y() - 0.5, tr.width(), tr.height()), tag, F_MICRO_BOLD, tag_color)
        date = pull.record.time[:10] if len(pull.record.time) >= 10 else pull.record.time
        sub = "{} · {}".format(gd.display_pool_name(pull.pool_id), date)
        _text(p, _fit_text(p, sub, F_MICRO, right_limit - 62 - name_x), F_MICRO, MUTED, name_x, y + 19)
        _text_right(p, right_limit, y + 1, "{} 抽".format(pull.pity), F_SMALL_BOLD, pity_color)
        track = _rect(name_x, y + 37, right_limit - name_x, 5)
        _fill_round(p, track, 2.5, (29, 39, 60))
        ratio = max(0.03, min(1.0, pull.pity / 80.0))
        _fill_round(p, _rect(track.x(), track.y(), track.width() * ratio, track.height()),
                    2.5, _col(pity_color, 230))

    def _draw_actions(self, p: QPainter) -> None:
        for i, rect in enumerate(self._action_rects):
            enabled = self._action_enabled(ACTION_IDS[i])
            hover = self._hover_anim[i] if enabled else 0.0
            if hover > 0.02:
                _glow(p, rect.center().x(), rect.center().y() + 6, rect.width() * 0.68,
                      GOLD_BRIGHT if i == 0 else GOLD, int(18 + hover * 32))
            if enabled and i == 0:
                c1 = _mix((255, 209, 132), (255, 255, 255), hover * 0.22)
                c2 = _mix((245, 167, 104), (255, 255, 255), hover * 0.15)
                _fill_round(p, rect, 17, _grad(rect, c1, c2, 15))
                _text_center(p, rect, ACTION_LABELS[i], F_BUTTON, (37, 28, 20))
            elif enabled:
                top = _mix((24, 32, 53), GOLD, 0.07 + hover * 0.16)
                bottom = _mix((17, 24, 42), GL_A, 0.035 + hover * 0.08)
                _fill_round(p, rect, 17, _grad(rect, top, bottom, 90))
                _stroke_round(p, rect, 17,
                              _col(_mix(GOLD, (255, 255, 255), hover * 0.35), int(90 + hover * 130)),
                              1.1 + hover * 0.5)
                _text_center(p, rect, ACTION_LABELS[i], F_BUTTON,
                             _mix(TEXT_SOFT, (255, 255, 255), hover * 0.72))
            else:
                _fill_round(p, rect, 17, _grad(rect, (23, 31, 50), (17, 24, 41), 90))
                _stroke_round(p, rect, 17, (38, 49, 75), 1.05)
                _text_center(p, rect, ACTION_LABELS[i], F_BUTTON, (93, 106, 132))

    def _draw_footer(self, p: QPainter) -> None:
        c = DANGER if (self._archive_error or self._status_error) else (GOLD_BRIGHT if self._busy else TEXT_SOFT)
        shown = (self._status_message or "").replace("\r", " ").replace("\n", " ")
        shown = _elide(p, shown, F_SMALL, 840)
        _text(p, shown, F_SMALL, c, 42, 718)
        _text_right(p, BASE_W - 40, 720, "仅本机保存  ·  不保存链接或令牌  ·  自动备份最近 15 份", F_TINY, MUTED)
