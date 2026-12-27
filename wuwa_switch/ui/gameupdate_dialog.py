"""游戏更新进度窗口：按原版 C# GameUpdateForm 自绘复刻。"""

from __future__ import annotations

import os
import time

from PySide6.QtCore import QPoint, QPointF, QRectF, Qt, QThread, QTimer, Signal
from PySide6.QtGui import QFontMetrics, QLinearGradient, QPainter, QPen, QPolygonF
from PySide6.QtWidgets import QDialog, QMessageBox

from .. import incremental_apply as ia
from .. import predownload as pd
from ..core import ManagerOptions
from ..gameupdate import (
    bundle_packs,
    local_bundle_version,
    read_channel,
    resolve_client_dir,
)
from ..region import Region, display_name
from .painter import (
    DANGER, FAINT, MUTED, SUCCESS, TEXT, TEXT_SOFT,
    _col, _elide, _fill_round, _font, _grad, _glow, _mix,
    _rect, _round_path, _stroke_round, _text as _painter_text, _text_center,
)
from .predownload_dialog import _format_eta, _format_size, _format_speed

DESIGN_W = 1280.0
DESIGN_H = 760.0
WIN_W, WIN_H = 1080, 640
SCALE = WIN_W / DESIGN_W

BG_A = (21, 29, 50)
BG_B = (7, 11, 23)
TRACK = (34, 44, 66)
PANEL = (12, 18, 33)
ACCENT = (86, 214, 240)
ACCENT2 = (116, 150, 255)

F_STATE = _font(24, True)
F_PERCENT = _font(40, True)
F_META = _font(15)
F_SMALL = _font(13)
F_BUTTON = _font(14, True)
F_LOG = _font(13.5)

CLOSE_RECT = _rect(DESIGN_W - 60, 24, 34, 34)
TRACK_RECT = _rect(56, 120, DESIGN_W - 112, 12)
PANEL_RECT = _rect(56, 250, DESIGN_W - 112, DESIGN_H - 250 - 104)
BUTTON_RECT = _rect(DESIGN_W - 56 - 130, DESIGN_H - 76, 130, 44)


def _text(p: QPainter, value: str, font, color, x: float, y: float, alpha: int = 255) -> None:
    _painter_text(p, x, y, value, font, color, alpha)


def _source_line(region: Region, tier: str, detail: str) -> str:
    return "游戏更新 · {} / {}  ·  {}".format(display_name(region), tier.upper(), detail)


class _UpdateWorker(QThread):
    stage = Signal(str)
    source = Signal(str)
    footer = Signal(str)
    log = Signal(str)
    progress = Signal(int, int, int, int)
    finished_ok = Signal(bool, str)

    def __init__(self, options: ManagerOptions, region: Region, tier: str):
        super().__init__()
        self._options = options
        self._region = region
        self._tier = tier

    def run(self) -> None:
        try:
            blocked = ia.blocking_processes()
            if blocked:
                raise RuntimeError("请先完全退出游戏、官方启动器与更新程序（" + "、".join(blocked) + "），避免更新时写入冲突。")
            self.stage.emit("正在核对官方版本…")
            self.footer.emit("正在比对官方 index.json 与本地版本…")
            client_dir = resolve_client_dir(self._options, self._region)
            cfg = os.path.join(client_dir, "launcherDownloadConfig.json")
            local_app_id = ""
            if os.path.isfile(cfg):
                try:
                    import json
                    with open(cfg, encoding="utf-8-sig") as fh:
                        local_app_id = str(json.load(fh).get("appId") or "")
                except (OSError, ValueError):
                    pass
            app_id = local_app_id or ("10003" if self._region is Region.CHINA else "50004")
            channel = read_channel(self._options.launcher_dir(self._region), app_id)
            index_cdn, live_packs, pre_packs, _switch = fetch_index(channel)
            live = live_packs.get(self._tier.lower())
            target = live.version if live else ""
            local = local_bundle_version(client_dir, self._tier)
            if not target:
                raise RuntimeError("官方 index.json 中没有当前档位的目标版本。")
            if local.lower() == target.lower():
                self.finished_ok.emit(True, "本地版本已是官方正式版 " + target + "，无需更新。")
                return
            self.log.emit("官方正式版：" + target + "，本地登记：" + (local or "未登记"))

            packs = bundle_packs(client_dir, self._tier)
            from_version = local or ""
            if not from_version and self._tier.lower() in pre_packs:
                from_version = infer_patch_source(client_dir, self._tier, pre_packs[self._tier.lower()])
            if not from_version:
                self.log.emit("无法确定增量起点版本，将直接使用官方资源包更新。")
            hpatchz = ia.find_hpatchz(self._options.launcher_dir(self._region))
            applied = ia.applied_packs(client_dir, self._tier, target)
            pending = [p for p in packs if p.lower() not in applied]
            if applied and not pending:
                ia.register_bundle_version(client_dir, self._tier, target)
                ia.clear_applied_packs(client_dir, self._tier)
                self.finished_ok.emit(True, "本地预下载更新已完成。\n版本 {} → {} 的 {} 资源已在之前更新完毕，无需重复处理。".format(
                    from_version or "?", target, self._tier.upper()))
                return

            # Path A: complete local predownload cache wins.
            plans: list[ia.ApplyPackPlan] = []
            if from_version and pending:
                for name in pending:
                    plan = None
                    pre = pre_packs.get(name.lower())
                    if pre and pre.version.lower() == target.lower():
                        try:
                            plan = ia.build_pack(index_cdn, live_packs, pre_packs, name, client_dir,
                                                 from_version, hpatchz)
                        except Exception as exc:  # noqa: BLE001 - 在线增量不可用时回退本地缓存
                            self.log.emit("{} 在线增量计划不可用：{}".format(name, exc))
                    if plan is None:
                        plan = ia.build_local_pack(client_dir, name, target, from_version, hpatchz)
                    if plan is None or plan.missing:
                        if plan:
                            self.log.emit("{} 本地预下载不完整（{} 项），改用官方资源包。".format(name, len(plan.missing)))
                        plans.clear()
                        break
                    plans.append(plan)

            if plans and len(plans) == len(pending):
                self.source.emit(_source_line(self._region, self._tier, "本地预下载缓存 · {} → {}".format(from_version, target)))
                self.stage.emit("正在应用本地预下载…")
                self.footer.emit("不重新下载官方包，直接应用到游戏目录")
                total_work = 0
                total_steps = 0
                for plan in plans:
                    work = plan.apply_work_bytes()
                    total_work += work if work > 0 else max(1, plan.apply_step_count())
                    total_steps += plan.apply_step_count()
                migrated = deleted = fallback = failed = 0
                cleanup = ia.CacheCleanupResult()
                stopped = False
                base_work = base_steps = 0
                for plan in plans:
                    work = plan.apply_work_bytes()
                    steps = plan.apply_step_count()
                    plan_work = work if work > 0 else max(1, steps)
                    local_base, local_steps = base_work, base_steps
                    self.footer.emit("正在应用 {} 差分组与文件 · {} → {}".format(plan.name.upper(), from_version, target))
                    self.progress.emit(local_base, total_work, local_steps, total_steps)
                    result = ia.apply(
                        plan, False, self.log.emit,
                        lambda done, _t, items, _all, lb=local_base, ls=local_steps, pw=plan_work: self.progress.emit(
                            lb + min(pw, done), total_work, ls + items, total_steps),
                        False,
                    )
                    base_work += plan_work
                    base_steps += steps
                    self.progress.emit(base_work, total_work, base_steps, total_steps)
                    migrated += result.migrated
                    deleted += result.deleted
                    fallback += result.fallback_files
                    failed += result.failed
                    for error in result.errors:
                        self.log.emit("  失败：" + error)
                    if result.failed > 0:
                        stopped = True
                        break
                    self.footer.emit("已应用 {}，正在删除其已下载缓存…".format(plan.name.upper()))
                    item = ia.cleanup_downloaded_cache(plan, self.log.emit)
                    cleanup.deleted_files += item.deleted_files
                    cleanup.freed_bytes += item.freed_bytes
                    cleanup.failed_files += item.failed_files
                    cleanup.errors.extend(item.errors)
                    for error in item.errors[:4]:
                        self.log.emit("  清理失败：" + error)
                    try:
                        ia.record_applied_pack(client_dir, self._tier, plan.name, target)
                    except Exception as exc:  # noqa: BLE001
                        self.log.emit("  记录已应用分包失败：" + str(exc))
                if not stopped:
                    try:
                        ia.register_bundle_version(client_dir, self._tier, target)
                        ia.clear_applied_packs(client_dir, self._tier)
                    except Exception as exc:  # noqa: BLE001
                        failed += 1
                        self.log.emit("  登记版本失败：" + str(exc))
                message = "本地预下载更新完成。" if failed == 0 else "本地预下载更新部分未完成。"
                message += "\n版本 {} → {}；迁移 {} 个文件，删除 {} 个旧文件，回退下载 {}，失败 {}。".format(
                    from_version or "?", target, migrated, deleted, fallback, failed)
                if failed == 0:
                    message += "\n已逐个清理本次下载的缓存 {} 个文件，释放 {}。".format(
                        cleanup.deleted_files, ia.format_bytes(cleanup.freed_bytes))
                    if cleanup.failed_files > 0:
                        message += "\n另有 {} 个缓存文件未能删除（可能被占用），可关闭官方启动器后手动删除 launcherDownload 下的对应版本目录。".format(
                            cleanup.failed_files)
                elif cleanup.deleted_files > 0 or cleanup.freed_bytes > 0:
                    message += "\n已成功应用的包缓存已清理 {} 个文件，释放 {}；未完成包的缓存已保留，重试时只需应用剩余分包。".format(
                        cleanup.deleted_files, ia.format_bytes(cleanup.freed_bytes))
                self.finished_ok.emit(failed == 0, message)
                return

            # Path B: pull the official resource pack directly.
            self.source.emit(_source_line(self._region, self._tier, "官方 CDN 资源包 · 正式版 " + target))
            self.stage.emit("正在从官方拉取资源包…")
            self.footer.emit("本地预下载不完整，改为直接下载官方资源包")
            install = pd.build_install_plan(index_cdn, live_packs, self._region, self._tier,
                                            client_dir, True, self.footer.emit)
            self.log.emit("官方资源包 {}：清单 {} 项，待下载 {} 项 / {}。".format(
                install.version, install.file_count, len(install.items), _format_size(install.total_bytes)))
            self.footer.emit("可关闭窗口让更新在后台继续，完成后会提示")
            result = pd.execute_plan(install, self.progress.emit)
            if result.failed > 0:
                for error in result.errors:
                    self.log.emit("  失败：" + error)
                self.finished_ok.emit(False, "官方资源包拉取失败 {} 项，游戏文件未改写完整。可再次点击「更新」续做。".format(result.failed))
                return
            ia.register_bundle_version(client_dir, self._tier, target)
            self.finished_ok.emit(True, "已从官方资源包更新到 {}：下载 {} 项 / {}，版本已登记。".format(
                target, result.downloaded, _format_size(result.bytes)))
        except Exception as exc:  # noqa: BLE001 - 统一回传状态面板
            self.finished_ok.emit(False, str(exc))


class GameUpdateDialog(QDialog):
    def __init__(self, options: ManagerOptions, region: Region, tier: str, parent=None):
        super().__init__(parent)
        self.setWindowTitle("鸣潮 · 游戏更新")
        self.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setMouseTracking(True)
        self.setFixedSize(WIN_W, WIN_H)
        self._options, self._region, self._tier = options, region, tier
        self._working = False
        self._finished = False
        self._success = False
        self._has_progress = False
        self._stage = "正在准备更新…"
        self._source = _source_line(region, tier, "正在检测本地预下载缓存…")
        self._footer = "正在读取官方版本信息…"
        self._log_lines = ["正在核对官方 index.json 与本地版本…"]
        self._total_bytes = 0
        self._done_bytes = 0
        self._items_done = 0
        self._items_all = 0
        self._target_fraction = 0.0
        self._display_fraction = 0.0
        self._speed = 0.0
        self._samples: list[tuple[float, int]] = []
        self._started = time.monotonic()
        self._hover_close = self._hover_button = False
        self._close_hover = self._button_hover = 0.0
        self._drag_offset: QPoint | None = None
        self._worker: _UpdateWorker | None = None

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
        self._worker = _UpdateWorker(self._options, self._region, self._tier)
        self._worker.stage.connect(self._set_stage)
        self._worker.source.connect(self._set_source)
        self._worker.footer.connect(self._set_footer)
        self._worker.log.connect(self._append_log)
        self._worker.progress.connect(self._on_progress)
        self._worker.finished_ok.connect(self._on_finished)
        self._worker.start()

    def _set_stage(self, text: str) -> None:
        self._stage = text
        self.update()

    def _set_source(self, text: str) -> None:
        self._source = text
        self.update()

    def _set_footer(self, text: str) -> None:
        self._footer = text
        self.update()

    def _append_log(self, line: str) -> None:
        self._log_lines.append(line)
        if len(self._log_lines) > 400:
            self._log_lines = self._log_lines[-400:]
        self.update()

    def _on_progress(self, done: int, total: int, items_done: int, items_all: int) -> None:
        self._has_progress = True
        self._total_bytes = total
        self._done_bytes = max(self._done_bytes, done)
        self._items_done, self._items_all = items_done, items_all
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
        self._success = success
        self._stage = "更新完成" if success else "更新未完成"
        self._target_fraction = 1.0 if success else self._target_fraction
        self._footer = message.replace("\r\n", " · ")
        self._speed = 0.0
        for line in message.splitlines():
            self._log_lines.append(line)
        self.update()

    def _hit(self, pt: QPointF) -> str:
        if CLOSE_RECT.contains(pt) or BUTTON_RECT.contains(pt):
            return "close"
        return ""

    def mouseMoveEvent(self, event) -> None:
        pt = QPointF(event.position()) / SCALE
        hit = self._hit(pt)
        self._hover_close = self._hover_button = bool(hit)
        if self._drag_offset is not None:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
        self.setCursor(Qt.CursorShape.PointingHandCursor if hit else (
            Qt.CursorShape.SizeAllCursor if pt.y() < 88 else Qt.CursorShape.ArrowCursor))

    def leaveEvent(self, event) -> None:  # noqa: N802
        self._hover_close = self._hover_button = False
        self.setCursor(Qt.CursorShape.ArrowCursor)
        super().leaveEvent(event)

    def mousePressEvent(self, event) -> None:
        if event.button() != Qt.MouseButton.LeftButton:
            return
        pt = QPointF(event.position()) / SCALE
        if self._hit(pt):
            self.close()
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

    def closeEvent(self, event) -> None:
        if self._working:
            answer = QMessageBox.warning(
                self, "任务进行中",
                "游戏更新仍在后台进行，关闭窗口不会中断更新，但不再显示进度。",
                QMessageBox.StandardButton.Ok | QMessageBox.StandardButton.Cancel,
                QMessageBox.StandardButton.Ok,
            )
            if answer != QMessageBox.StandardButton.Ok:
                event.ignore()
                return
        if self._worker is not None and self._worker.isRunning():
            for sig, slot in ((self._worker.finished_ok, self._on_finished), (self._worker.progress, self._on_progress),
                              (self._worker.log, self._append_log)):
                try:
                    sig.disconnect(slot)
                except (RuntimeError, TypeError):
                    pass
        event.accept()

    def _tick(self) -> None:
        if abs(self._target_fraction - self._display_fraction) > 0.0002:
            self._display_fraction += (self._target_fraction - self._display_fraction) * 0.18
            self.update()
        for attr, target in (("_close_hover", 1.0 if self._hover_close else 0.0),
                             ("_button_hover", 1.0 if self._hover_button else 0.0)):
            cur = getattr(self, attr)
            if abs(target - cur) > 0.003:
                setattr(self, attr, cur + (target - cur) * 0.35)
                self.update()
        if self._working:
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

        badge = _rect(56, 30, 48, 48)
        bx, by = badge.x() + 24, badge.y() + 24
        now = time.monotonic() - self._started
        _glow(p, bx, by, 42, accent, 48)
        _fill_round(p, badge, 24, _col(accent, 30))
        _stroke_round(p, badge, 24, _col(accent, 150), 1.15)
        if self._working:
            spin = QPen(_col(accent, 165), 1.8)
            spin.setCapStyle(Qt.PenCapStyle.RoundCap)
            p.setPen(spin)
            p.drawArc(_rect(badge.x() - 4, badge.y() - 4, badge.width() + 8, badge.height() + 8),
                      int((now * 170) % 360 * 16), 92 * 16)
            self._draw_download_glyph(p, bx, by, 1.25, _mix(accent, (255, 255, 255), 0.35))
        elif self._success:
            check = QPen(_col(SUCCESS), 3.0)
            check.setCapStyle(Qt.PenCapStyle.RoundCap)
            check.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
            p.setPen(check)
            p.drawPolyline(QPolygonF([QPointF(bx - 10, by + 1), QPointF(bx - 3, by + 8), QPointF(bx + 10.5, by - 7)]))
        else:
            cross = QPen(_col(DANGER), 2.8)
            cross.setCapStyle(Qt.PenCapStyle.RoundCap)
            p.setPen(cross)
            p.drawLine(QPointF(bx - 7.5, by - 7.5), QPointF(bx + 7.5, by + 7.5))
            p.drawLine(QPointF(bx + 7.5, by - 7.5), QPointF(bx - 7.5, by + 7.5))

        state_color = TEXT if self._working else (SUCCESS if self._success else DANGER)
        _text(p, self._stage, F_STATE, state_color, 120, 28)
        percent_text = "{:.2f}%".format(self._display_fraction * 100) if self._has_progress else "--"
        p.setFont(F_PERCENT)
        p.setPen(_col(accent))
        p.drawText(_rect(0, 20, DESIGN_W - 68, 62), Qt.AlignmentFlag.AlignRight | Qt.AlignmentFlag.AlignVCenter,
                   percent_text)

        h = self._close_hover
        if h > 0.01:
            _fill_round(p, CLOSE_RECT, 14, _col(DANGER, int(34 + h * 70)))
        cpen = QPen(_col(_mix(MUTED, DANGER, h * 0.85)), 1.55)
        cpen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(cpen)
        cx, cy = CLOSE_RECT.x() + 17, CLOSE_RECT.y() + 17
        p.drawLine(QPointF(cx - 5.4, cy - 5.4), QPointF(cx + 5.4, cy + 5.4))
        p.drawLine(QPointF(cx + 5.4, cy - 5.4), QPointF(cx - 5.4, cy + 5.4))

        _text(p, _elide(p, self._source, F_SMALL, DESIGN_W - 176), F_SMALL, MUTED, 120, 68)

        _fill_round(p, TRACK_RECT, 6, TRACK)
        fraction = max(0.0, min(1.0, self._display_fraction)) if self._has_progress else 0.0
        fill_w = TRACK_RECT.width() * fraction
        p.save()
        p.setClipPath(_round_path(TRACK_RECT, 6))
        if self._has_progress and fill_w > 0.5:
            _fill_round(p, _rect(TRACK_RECT.x(), TRACK_RECT.y(), fill_w, TRACK_RECT.height()), 0,
                        _grad(_rect(TRACK_RECT.x(), TRACK_RECT.y(), max(fill_w, 8), TRACK_RECT.height()),
                              accent, ACCENT2, 0))
            _fill_round(p, _rect(TRACK_RECT.x(), TRACK_RECT.y() + TRACK_RECT.height() * 0.45,
                                 fill_w, TRACK_RECT.height() * 0.55), 0,
                        _grad(TRACK_RECT, (255, 255, 255), (255, 255, 255), 90, 80, 0))
            if self._working:
                sheen_w = 180.0
                sx = TRACK_RECT.x() + (now * 0.42 % 1.0) * (TRACK_RECT.width() + sheen_w) - sheen_w
                band = _rect(sx, TRACK_RECT.y(), min(sheen_w, fill_w), TRACK_RECT.height())
                if band.width() > 0.5:
                    sheen = QLinearGradient(sx, band.y(), sx + sheen_w, band.y())
                    sheen.setColorAt(0.0, _col((255, 255, 255), 0))
                    sheen.setColorAt(0.5, _col((255, 255, 255), 85))
                    sheen.setColorAt(1.0, _col((255, 255, 255), 0))
                    _fill_round(p, band, 0, sheen)
        elif self._working:
            band_w = TRACK_RECT.width() * 0.32
            sx = TRACK_RECT.x() + (now * 0.55 % 1.0) * (TRACK_RECT.width() + band_w) - band_w
            _fill_round(p, _rect(sx, TRACK_RECT.y(), band_w, TRACK_RECT.height()), 6, _col(accent, 150))
        p.restore()
        _stroke_round(p, TRACK_RECT, 6, (28, 36, 56), 1.0)

        row_y = 164.0
        cpen = QPen(_col(MUTED), 1.7)
        cpen.setBrush(Qt.BrushStyle.NoBrush)
        p.setPen(cpen)
        p.drawEllipse(QPointF(66, row_y + 9), 10, 10)
        p.drawLine(QPointF(66, row_y + 3.6), QPointF(66, row_y + 9))
        p.drawLine(QPointF(66, row_y + 9), QPointF(70.4, row_y + 11.4))
        if self._finished:
            eta = "预计剩余 00:00:00" if self._success else "更新未完成"
        elif self._has_progress and self._total_bytes > 0:
            eta = _format_eta(max(0, self._total_bytes - self._done_bytes), self._speed)
        else:
            eta = "预计剩余 --:--:--"
        _text(p, eta, F_META, TEXT_SOFT, 92, row_y - 3)

        speed_y = 206.0
        self._draw_download_glyph_small(p, 65, speed_y + 10, 1.4, accent)
        speed_text = _format_speed(self._speed)
        _text(p, speed_text, F_META, TEXT_SOFT, 92, speed_y)
        speed_w = QFontMetrics(F_META).horizontalAdvance(speed_text)
        if self._total_bytes > 0:
            detail = "({} / {})".format(_format_size(self._done_bytes), _format_size(self._total_bytes))
            if self._items_all > 0:
                detail += "  ·  {} / {} 项".format(self._items_done, self._items_all)
        elif self._finished and self._success:
            detail = "(本地预下载缓存已应用到游戏目录)"
        else:
            detail = ""
        if detail:
            _text(p, detail, F_META, MUTED, 92 + speed_w + 8, speed_y)

        _fill_round(p, PANEL_RECT, 16, PANEL)
        _stroke_round(p, PANEL_RECT, 16, _col(FAINT, 72), 1.0)
        pad, line_h = 18.0, 24.0
        log_w = PANEL_RECT.width() - pad * 2
        max_lines = max(1, int((PANEL_RECT.height() - pad * 2) // line_h))
        visible = self._log_lines[-max_lines:] if self._log_lines else ["正在准备更新…"]
        p.save()
        p.setClipPath(_round_path(PANEL_RECT, 16))
        for i, line in enumerate(visible):
            _text(p, _elide(p, line, F_LOG, log_w), F_LOG,
                  FAINT if not self._log_lines else _mix(MUTED, TEXT, 0.55),
                  PANEL_RECT.x() + pad, PANEL_RECT.y() + pad + i * line_h)
        p.restore()

        divider_y = DESIGN_H - 86
        p.setPen(QPen(_col(FAINT, 110), 1.0))
        p.drawLine(QPointF(56, divider_y), QPointF(DESIGN_W - 56, divider_y))
        _text(p, _elide(p, self._footer, F_SMALL, DESIGN_W - 56 - 240), F_SMALL,
              _mix(MUTED, TEXT, 0.12), 56, DESIGN_H - 72)

        btn_accent = SUCCESS if (self._finished and self._success) else accent
        bh = self._button_hover
        _fill_round(p, BUTTON_RECT, 22, _grad(BUTTON_RECT,
                                              _mix(btn_accent, (255, 255, 255), 0.12), btn_accent, 90,
                                              int(44 + bh * 34), int(22 + bh * 26)))
        _stroke_round(p, BUTTON_RECT, 22, _col(btn_accent, int(120 + bh * 90)), 1.1)
        label = ("完成" if self._success else "关闭") if self._finished else "关闭"
        _text_center(p, BUTTON_RECT, label, F_BUTTON, _mix(btn_accent, (255, 255, 255), 0.55 + bh * 0.25))

    @staticmethod
    def _draw_download_glyph(p: QPainter, cx: float, cy: float, s: float, color) -> None:
        pen = QPen(_col(color), 2.2 * s)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        p.setPen(pen)
        p.drawLine(QPointF(cx, cy - 8 * s), QPointF(cx, cy + 3 * s))
        p.drawPolyline(QPolygonF([QPointF(cx - 4.6 * s, cy - 1.2 * s), QPointF(cx, cy + 3.4 * s),
                                  QPointF(cx + 4.6 * s, cy - 1.2 * s)]))
        p.drawLine(QPointF(cx - 6.5 * s, cy + 7.4 * s), QPointF(cx + 6.5 * s, cy + 7.4 * s))

    @staticmethod
    def _draw_download_glyph_small(p: QPainter, cx: float, cy: float, s: float, color) -> None:
        pen = QPen(_col(color), 1.5 * s)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        p.setPen(pen)
        p.drawLine(QPointF(cx, cy - 5 * s), QPointF(cx, cy + 2.4 * s))
        p.drawPolyline(QPolygonF([QPointF(cx - 2.9 * s, cy - 0.2 * s), QPointF(cx, cy + 2.7 * s),
                                  QPointF(cx + 2.9 * s, cy - 0.2 * s)]))
        p.drawLine(QPointF(cx - 4.2 * s, cy + 5.2 * s), QPointF(cx + 4.2 * s, cy + 5.2 * s))
