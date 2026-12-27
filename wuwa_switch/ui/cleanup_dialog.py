"""删除画质资源对话框：按原版 C# TierCleanupForm 自绘复刻。"""

from __future__ import annotations

import math

from PySide6.QtCore import QPoint, QPointF, QRectF, Qt, QThread, QTimer, Signal
from PySide6.QtGui import QColor, QFont, QPainter, QPen
from PySide6.QtWidgets import QApplication, QDialog, QMessageBox

from ..core import Manager, ManagerOptions
from ..region import Region
from ..tier_cleanup import (
    TIERS,
    RemovalPlan,
    execute,
    format_bytes,
    plan_for,
)
from .painter import (
    BG_BOTTOM,
    BG_TOP,
    CN_A,
    CN_B,
    DANGER,
    GL_A,
    GL_B,
    MUTED,
    SUCCESS,
    TEXT,
    TEXT_SOFT,
    AMBER,
    FAINT,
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
    _text,
    _text_center,
    _text_right,
)

BASE_W = 1280.0
BASE_H = 760.0
TIER_UPPER = ("UHD", "HD", "SD")
TIER_COLORS = ((255, 186, 118), (118, 186, 255), (102, 230, 174))
F_TITLE = _font(23, True)
F_CARD_TITLE = _font(18, True)
F_TIER = _font(13, True)
F_ROW_TITLE = _font(14, True)
F_SMALL = _font(12)
F_TINY = _font(10.8)
F_BUTTON = _font(13.5, True)
F_MICRO = _font(9, False, "Bahnschrift")


def _card_rect(slot: int) -> QRectF:
    return _rect(40 + slot * 608, 108, 592, 430)


def _row_rect(slot: int, tier: int) -> QRectF:
    card = _card_rect(slot)
    return _rect(card.x() + 14, card.y() + 64 + tier * 118, card.width() - 28, 110)


def _delete_rect(slot: int, tier: int) -> QRectF:
    row = _row_rect(slot, tier)
    return _rect(row.right() - 14 - 86, row.y() + 37, 86, 36)


CLOSE_RECT = _rect(BASE_W - 58, 24, 38, 38)
REFRESH_RECT = _rect(BASE_W - 40 - 92 * 2 - 10, 634, 92, 40)
BOTTOM_CLOSE_RECT = _rect(BASE_W - 40 - 92, 634, 92, 40)


class _DeleteWorker(QThread):
    finished_ok = Signal(object)
    failed = Signal(str)

    def __init__(self, plan: RemovalPlan):
        super().__init__()
        self._plan = plan

    def run(self) -> None:
        try:
            self.finished_ok.emit(execute(self._plan, dry_run=False))
        except Exception as exc:  # noqa: BLE001 - 线程异常回传主线程显示
            self.failed.emit(str(exc))


class CleanupDialog(QDialog):
    def __init__(self, region: Region = Region.CHINA, parent=None):
        super().__init__(parent)
        self.setWindowTitle("鸣潮 · 删除画质资源")
        self.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setMouseTracking(True)
        self.setFixedSize(int(BASE_W), int(BASE_H))
        self._options = ManagerOptions.defaults()
        self._manager = Manager(self._options)
        self._slots = [
            {"region": Region.CHINA, "name": "国服", "key": "cn", "code": "CN", "a": CN_A, "b": CN_B, "plans": [None, None, None]},
            {"region": Region.GLOBAL, "name": "国际服", "key": "global", "code": "GLOBAL", "a": GL_A, "b": GL_B, "plans": [None, None, None]},
        ]
        self._deleted_keys: list[str] = []
        self._busy = False
        self._busy_key = ""
        self._status_message = "选择要删除的服务器与画质档位；删除前会再次确认并检查进程。"
        self._status_error = False
        self._status_success = False
        self._hover_action = ""
        self._hover_anim: dict[str, float] = {}
        self._close_hover = 0.0
        self._refresh_hover = 0.0
        self._bottom_close_hover = 0.0
        self._delete_hover = [[0.0] * 3 for _ in range(2)]
        self._drag_offset: QPoint | None = None
        self._clock_start = __import__("time").monotonic()
        self._worker: _DeleteWorker | None = None

        self._anim = QTimer(self)
        self._anim.setInterval(40)
        self._anim.timeout.connect(self._tick)
        self._anim.start()
        self.rescan()

    # ------------------------------------------------------------------ 数据
    def rescan(self) -> None:
        for slot in self._slots:
            for i, tier in enumerate(TIERS):
                slot["plans"][i] = plan_for(self._options, slot["region"], tier)
        self.update()

    def _plan(self, slot_index: int, tier_index: int) -> RemovalPlan | None:
        return self._slots[slot_index]["plans"][tier_index]

    def _removable(self, slot_index: int, tier_index: int) -> bool:
        plan = self._plan(slot_index, tier_index)
        return bool(plan and not plan.error and plan.anything_to_remove)

    def _hit(self, pt: QPointF) -> str:
        if CLOSE_RECT.contains(pt):
            return "closeX"
        if not self._busy:
            if REFRESH_RECT.contains(pt):
                return "refresh"
            if BOTTOM_CLOSE_RECT.contains(pt):
                return "closeBtn"
            for s in range(2):
                for t in range(3):
                    if _delete_rect(s, t).contains(pt) and self._removable(s, t):
                        return f"del:{s}:{t}"
        return ""

    def mouseMoveEvent(self, event) -> None:
        pt = QPointF(event.position())
        self._hover_action = self._hit(pt)
        if self._drag_offset is not None:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
        shape = Qt.CursorShape.PointingHandCursor if self._hover_action else (
            Qt.CursorShape.SizeAllCursor if pt.y() < 86 else Qt.CursorShape.ArrowCursor
        )
        self.setCursor(shape)

    def leaveEvent(self, event) -> None:  # noqa: N802
        self._hover_action = ""
        self._drag_offset = None
        self.setCursor(Qt.CursorShape.ArrowCursor)
        super().leaveEvent(event)

    def mousePressEvent(self, event) -> None:
        if event.button() != Qt.MouseButton.LeftButton:
            return
        pt = QPointF(event.position())
        hit = self._hit(pt)
        if hit == "closeX":
            self.close()
            return
        if self._busy:
            return
        if hit == "closeBtn":
            self.close()
            return
        if hit == "refresh":
            self.rescan()
            self._status_message = "已重新扫描两服 UHD / HD / SD 资源占用。"
            self._status_error = False
            self._status_success = False
            self.update()
            return
        if hit.startswith("del:"):
            _, s, t = hit.split(":")
            self._delete_tier(int(s), int(t))
            return
        if pt.y() < 86:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()

    def mouseReleaseEvent(self, _event) -> None:
        self._drag_offset = None

    def keyPressEvent(self, event) -> None:
        if event.key() == Qt.Key.Key_Escape and not self._busy:
            self.close()
        elif event.key() == Qt.Key.Key_F5 and not self._busy:
            self.rescan()
            self._status_message = "已重新扫描两服 UHD / HD / SD 资源占用。"
            self._status_error = False
            self._status_success = False
            self.update()
        else:
            super().keyPressEvent(event)

    def _delete_tier(self, slot_index: int, tier_index: int) -> None:
        if self._busy:
            return
        slot = self._slots[slot_index]
        plan = self._plan(slot_index, tier_index)
        if not plan or plan.error or not plan.anything_to_remove:
            return
        status = self._manager.inspect(False)
        running = len(status.game_processes) + len(status.launcher_processes) + len(status.updater_processes)
        if running > 0:
            self._status_error = True
            self._status_message = "检测到游戏 / 官方启动器 / 更新器仍在运行，已阻止删除。"
            self.update()
            QMessageBox.warning(
                self, "无法删除 " + TIER_UPPER[tier_index] + " 资源",
                "检测到游戏 / 官方启动器 / 更新器仍在运行，无法删除画质资源。\n\n请先完全退出游戏与官方启动器后再试。",
            )
            return

        last_tier = plan.has_game_content and not any(
            i != tier_index and self._plan(slot_index, i) is not None and self._plan(slot_index, i).has_game_content
            for i in range(3)
        )
        upper = TIER_UPPER[tier_index]
        detail = (
            "确认永久删除 {} 的 {} 画质资源？\n\n"
            "游戏资源 {}（{} 个文件） · 预下载缓存 {}（{} 个文件） · 合计 {}\n\n"
            "将删除：\n"
            "· Client\\Content\\{}\n"
            "· Client\\Saved\\Resources 中 {} 专属的可选资源 / 视频 / 挂载清单\n"
            "· launcherDownload\\{} 预下载缓存{}"
            "\n\n此操作不可恢复，需要该档位时必须重新下载。"
        ).format(
            slot["name"], upper,
            format_bytes(plan.game_bytes), plan.game_files,
            format_bytes(plan.cache_bytes), plan.cache_files,
            format_bytes(plan.total_bytes),
            upper, upper, plan.tier,
            ("\n· 清除 launcherDownloadConfig 中的 " + upper + " 版本登记") if plan.has_registration else "",
        )
        if last_tier:
            detail += "\n\n注意：{} 是{}当前唯一已安装的档位，删除后将无法启动游戏，直到重新下载任一档位。".format(
                upper, slot["name"]
            )
        answer = QMessageBox.warning(
            self, "删除 {} {} 资源".format(slot["name"], upper), detail,
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
            QMessageBox.StandardButton.No,
        )
        if answer != QMessageBox.StandardButton.Yes:
            return

        self._busy = True
        self._busy_key = "{}:{}".format(slot["key"], plan.tier)
        self._status_error = False
        self._status_success = False
        self._status_message = "正在删除 {} {}…".format(slot["name"], upper)
        self.update()
        self._worker = _DeleteWorker(plan)
        self._worker.finished_ok.connect(lambda result, s=slot_index, t=tier_index, sl=slot: self._delete_done(s, t, sl, result, None))
        self._worker.failed.connect(lambda msg, s=slot_index, t=tier_index, sl=slot: self._delete_done(s, t, sl, None, msg))
        self._worker.start()

    def _delete_done(self, slot_index: int, tier_index: int, slot: dict, result, failure: str | None) -> None:
        self._busy = False
        key = self._busy_key
        self._busy_key = ""
        plan = self._plan(slot_index, tier_index)
        if plan is not None:
            slot["plans"][tier_index] = plan_for(self._options, slot["region"], plan.tier)
        upper = TIER_UPPER[tier_index]
        errors = list(result.errors) if result is not None else []
        if not failure and result is not None and not errors:
            if key not in self._deleted_keys:
                self._deleted_keys.append(key)
            self._status_success = True
            self._status_error = False
            self._status_message = "已删除 {} {}：释放 {}（{} 个文件）{}。".format(
                slot["name"], upper, format_bytes(result.removed_bytes), result.removed_files,
                "，已清除版本登记" if result.config_updated else "",
            )
            self.update()
        else:
            self._status_success = False
            self._status_error = True
            self._status_message = "删除 {} {} 未完全成功。".format(slot["name"], upper)
            self.update()
            message = failure or ("\n".join(errors) if errors else "未知错误")
            QMessageBox.warning(self, "删除未完成", "删除未完全成功：\n\n" + message + "\n\n未删除的部分保留原样，可排除占用后重试。")

    # ------------------------------------------------------------------ 动画与绘制
    def _tick(self) -> None:
        now = __import__("time").monotonic() - self._clock_start
        ease = 0.42
        dirty = False
        for name, target in (
            ("closeX", 1.0 if self._hover_action == "closeX" else 0.0),
            ("refresh", 1.0 if self._hover_action == "refresh" else 0.0),
            ("closeBtn", 1.0 if self._hover_action == "closeBtn" else 0.0),
        ):
            cur = self._hover_anim.get(name, 0.0)
            if abs(target - cur) > 0.003:
                self._hover_anim[name] = cur + (target - cur) * ease
                dirty = True
        for s in range(2):
            for t in range(3):
                target = 1.0 if self._hover_action == f"del:{s}:{t}" else 0.0
                cur = self._delete_hover[s][t]
                if abs(target - cur) > 0.003:
                    self._delete_hover[s][t] = cur + (target - cur) * ease
                    dirty = True
        if self._busy or dirty:
            _ = now
            self.update()

    def paintEvent(self, _event) -> None:
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing)
        p.setRenderHint(QPainter.RenderHint.TextAntialiasing)
        full = _rect(0, 0, BASE_W, BASE_H)
        _fill_round(p, full, 24, _grad(full, (10, 15, 29), (6, 10, 20), 112))
        _glow(p, 120, 160, 440, CN_A, 22)
        _glow(p, 1160, 170, 470, GL_A, 22)
        _glow(p, 640, 720, 480, AMBER, 11)
        self._draw_header(p)
        for s in range(2):
            self._draw_slot_card(p, s)
        self._draw_footer(p)
        _stroke_round(p, _rect(0.8, 0.8, BASE_W - 1.6, BASE_H - 1.6), 24.5,
                      _col((124, 112, 146), 165), 1.2)

    def _draw_header(self, p: QPainter) -> None:
        icon = _rect(38, 25, 42, 42)
        _fill_round(p, icon, 12, (27, 36, 55))
        _stroke_round(p, icon, 12, _col(AMBER, 120), 1.1)
        cx, cy = 59.0, 47.0
        pen = QPen(_col(_mix(AMBER, (255, 255, 255), 0.25)), 1.8)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        p.setPen(pen)
        for x1, y1, x2, y2 in (
            (cx - 8, cy - 5, cx + 8, cy - 5),
            (cx - 3, cy - 5, cx - 2.6, cy - 8.5),
            (cx + 3, cy - 5, cx + 2.6, cy - 8.5),
            (cx - 2.6, cy - 8.5, cx + 2.6, cy - 8.5),
            (cx - 6, cy - 5, cx - 5, cy + 8.5),
            (cx + 6, cy - 5, cx + 5, cy + 8.5),
            (cx - 5, cy + 8.5, cx + 5, cy + 8.5),
            (cx - 2, cy - 1.5, cx - 2, cy + 5),
            (cx + 2, cy - 1.5, cx + 2, cy + 5),
        ):
            p.drawLine(QPointF(x1, y1), QPointF(x2, y2))
        _text(p, 94, 20, "删除画质资源", F_TITLE, TEXT)
        _spaced(p, 95, 56, "DELETE RESOURCE TIERS  /  UHD · HD · SD", F_MICRO, MUTED, 1.0)

        h = self._hover_anim.get("closeX", 0.0)
        if h > 0.01:
            _fill_round(p, CLOSE_RECT, 11, _col(DANGER, int(h * 220)))
        cpen = QPen(_col(_mix(MUTED, (255, 255, 255), h)), 1.55)
        cpen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(cpen)
        ccx, ccy = CLOSE_RECT.x() + 19, CLOSE_RECT.y() + 19
        p.drawLine(QPointF(ccx - 5, ccy - 5), QPointF(ccx + 5, ccy + 5))
        p.drawLine(QPointF(ccx + 5, ccy - 5), QPointF(ccx - 5, ccy + 5))
        line = _rect(38, 86, BASE_W - 76, 1)
        _fill_round(p, line, 0, _grad(line, (116, 126, 159), (116, 126, 159), 0, 64, 8))

    def _draw_slot_card(self, p: QPainter, slot_index: int) -> None:
        slot = self._slots[slot_index]
        r = _card_rect(slot_index)
        top = _mix((22, 30, 49), slot["a"], 0.045)
        p.save()
        p.setClipPath(_round_path(r, 23))
        _fill_round(p, r, 23, _grad(r, top, (14, 21, 37), 100))
        _glow(p, r.x() + 70, r.y() + 10, 170, slot["a"], 21)
        _glow(p, r.right() - 80, r.y() + 20, 220, slot["b"], 13)
        p.restore()
        _stroke_round(p, r, 23, _grad(r, slot["a"], (39, 51, 77), 20, 93, 255), 1.15)
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_col(slot["a"]))
        p.drawEllipse(QPointF(r.x() + 28, r.y() + 25), 4, 4)
        _text(p, r.x() + 40, r.y() + 13, slot["name"], F_CARD_TITLE, TEXT)
        _text_right(p, r.right() - 22, r.y() + 21, "{}  ·  档位资源与缓存".format(slot["code"]), F_TINY, MUTED)
        for t in range(3):
            self._draw_row(p, slot, slot_index, t)

    def _draw_row(self, p: QPainter, slot: dict, slot_index: int, tier_index: int) -> None:
        row = _row_rect(slot_index, tier_index)
        plan = self._plan(slot_index, tier_index)
        tier_color = TIER_COLORS[tier_index]
        has_error = bool(plan and plan.error)
        removable = self._removable(slot_index, tier_index)
        busy_here = self._busy and self._busy_key == "{}:{}".format(slot["key"], TIERS[tier_index])

        top = _mix((26, 35, 55), tier_color, 0.035) if removable else (20, 27, 44)
        bottom = (16, 23, 40) if removable else (15, 21, 36)
        _fill_round(p, row, 15, _grad(row, top, bottom, 92))
        _stroke_round(p, row, 15, _col(tier_color, 68) if removable else (38, 49, 73), 1.0)

        badge = _rect(row.x() + 16, row.y() + 16, 44, 44)
        _fill_round(p, badge, 12, _col(tier_color, 32 if removable else 16))
        _stroke_round(p, badge, 12, _col(tier_color, 150 if removable else 70), 1.05)
        _text_center(p, badge, TIER_UPPER[tier_index], F_TIER,
                     _mix(tier_color, (255, 255, 255), 0.24) if removable else MUTED)

        tx = row.x() + 72
        if has_error:
            status, status_color = "扫描失败", DANGER
        elif plan is None:
            status, status_color = "未扫描", MUTED
        elif plan.has_game_content:
            status, status_color = "已安装", SUCCESS
        elif removable:
            status, status_color = "仅缓存 / 登记", AMBER
        else:
            status, status_color = "未安装", MUTED
        _text(p, tx, row.y() + 12, "{} · {}".format(TIER_UPPER[tier_index], status),
              F_ROW_TITLE, TEXT if removable else TEXT_SOFT)
        if has_error:
            _text(p, tx, row.y() + 37, "无法读取目录", F_SMALL, DANGER)
            _text(p, tx, row.y() + 59, _elide(p, plan.error, F_TINY, 330), F_TINY, MUTED)
        elif plan is not None and removable:
            _text(p, tx, row.y() + 35,
                  "游戏 {} · 缓存 {}".format(format_bytes(plan.game_bytes), format_bytes(plan.cache_bytes)),
                  F_SMALL, TEXT_SOFT)
            total = "可释放 " + format_bytes(plan.total_bytes)
            if plan.total_files > 0:
                total += " · {} 文件".format(format(plan.total_files, ","))
            elif plan.has_registration:
                total += " · 含版本登记"
            _text(p, tx, row.y() + 59, total, F_TINY, _mix(tier_color, (255, 255, 255), 0.25))
        else:
            _text(p, tx, row.y() + 38, "没有该档位的游戏资源或下载缓存", F_SMALL, MUTED)
            _text(p, tx, row.y() + 59, "无需清理", F_TINY, FAINT)

        button = _delete_rect(slot_index, tier_index)
        enabled = removable and not self._busy
        hover = self._delete_hover[slot_index][tier_index] if enabled else 0.0
        if enabled:
            c1 = _mix((44, 30, 40), DANGER, 0.08 + hover * 0.28)
            c2 = _mix((30, 23, 38), DANGER, 0.04 + hover * 0.18)
            _fill_round(p, button, 17, _grad(button, c1, c2, 90))
            _stroke_round(p, button, 17, _col(DANGER, int(108 + hover * 105)), 1.1)
            _text_center(p, button, "删除中…" if busy_here else "删除", F_BUTTON,
                         _mix(DANGER, (255, 255, 255), 0.35 + hover * 0.35))
        else:
            _fill_round(p, button, 17, _grad(button, (24, 31, 49), (19, 25, 42), 90))
            _stroke_round(p, button, 17, (45, 56, 82), 1.05)
            _text_center(p, button, "删除中…" if busy_here else ("删除" if removable else "无资源"),
                         F_BUTTON, (104, 119, 146))
        if busy_here:
            spin = QPen(_col(AMBER, 200), 1.6)
            spin.setCapStyle(Qt.PenCapStyle.RoundCap)
            p.setPen(spin)
            angle = (math.ceil((__import__("time").monotonic() - self._clock_start) * 220) % 360) * 16
            p.drawArc(_rect(badge.x() + 34, badge.y() - 5, 16, 16), angle, 100 * 16)

    def _draw_footer(self, p: QPainter) -> None:
        status_color = DANGER if self._status_error else (SUCCESS if self._status_success else MUTED)
        _text(p, 40, 638, _elide(p, self._status_message, F_SMALL, 900), F_SMALL, status_color)
        _text(p, 40, 666, "删除不可恢复，需重新下载  ·  必须先退出游戏 / 官方启动器 / 更新器  ·  F5 刷新",
              F_TINY, MUTED)

        rh = 0.0 if self._busy else self._hover_anim.get("refresh", 0.0)
        top = _mix((24, 33, 53), GL_A, 0.05 + rh * 0.1)
        _fill_round(p, REFRESH_RECT, 16, _grad(REFRESH_RECT, top, (17, 25, 43), 90))
        _stroke_round(p, REFRESH_RECT, 16, _col(GL_A, int(82 + rh * 105)), 1.1)
        _text_center(p, REFRESH_RECT, "刷新", F_BUTTON,
                     (104, 119, 146) if self._busy else _mix(TEXT_SOFT, (255, 255, 255), rh * 0.5))

        bh = 0.0 if self._busy else self._hover_anim.get("closeBtn", 0.0)
        close = BOTTOM_CLOSE_RECT
        c1 = _mix((88, 227, 210), (255, 255, 255), bh * 0.16)
        c2 = _mix((81, 163, 242), (255, 255, 255), bh * 0.11)
        _fill_round(p, close, 16, _grad(close, (40, 60, 78) if self._busy else c1,
                                        (31, 48, 66) if self._busy else c2, 15))
        _text_center(p, close, "关闭", F_BUTTON, (135, 157, 172) if self._busy else (12, 25, 37))
