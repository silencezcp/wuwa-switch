"""主窗口：按原版 C# GDI+ 界面的 1280x760 设计坐标用 QPainter 完整复刻。"""

from __future__ import annotations

import math
import os
import random
import sys
import threading
import time
from dataclasses import dataclass, field

from PySide6.QtCore import QEvent, QObject, QPoint, QPointF, QRectF, Qt, QTimer, Signal
from PySide6.QtGui import (
    QClipboard,
    QColor,
    QFont,
    QFontMetrics,
    QIcon,
    QLinearGradient,
    QPainter,
    QPainterPath,
    QPen,
    QPixmap,
    QRadialGradient,
)
from PySide6.QtWidgets import (
    QApplication,
    QMenu,
    QSystemTrayIcon,
    QWidget,
)

from .. import APP_TITLE
from .. import background as bg_media
from .. import process as proc_util
from .. import tier_download as td
from ..toolbox import DownloadControl, PlayTimeTracker, ToolboxSettings
from ..account import AccountData, AccountSnapshot, load_cached_snapshot, snapshot_for
from ..integrity import TierReport
from ..core import Manager, ManagerOptions, ManagerStatus, RegionSnapshotInfo
from ..region import Region, display_name, parse_region, region_key
from ..settings import AppSettings, AppSettingsStore, SettingsApplier
from . import message_dialog as md
from .settings_dialog import SettingsDialog
from .theme import app_icon_path
from .windowing import align_to_parent

from .painter import (
    BASE_W,
    BASE_H,
    RGB,
    BG_TOP,
    BG_BOTTOM,
    TEXT,
    TEXT_SOFT,
    MUTED,
    FAINT,
    AMBER,
    SUCCESS,
    DANGER,
    CN_A,
    CN_B,
    GL_A,
    GL_B,
    TIER_NAMES,
    CN_RECT,
    GL_RECT,
    PREDownload_RECT,
    PRIMARY_RECT,
    LAUNCHER_RECT,
    STATUS_RECT,
    HOME_ACCOUNT_RECT,
    HOME_REFRESH_RECT,
    CLOSE_RECT,
    MIN_RECT,
    PURE_RECT,
    HEADER_RIGHT_EDGE,
    HEADER_PILL_GAP,
    HEADER_BUTTON_GAP,
    F_BRAND,
    F_MICRO,
    F_SECTION,
    F_HINT,
    F_LOCALE,
    F_CARD_TITLE,
    F_CARD_SUB,
    F_BADGE,
    F_STAT_LABEL,
    F_STAT_VALUE,
    F_INDICATOR,
    F_STATUS_TITLE,
    F_STATUS_DETAIL,
    F_BUTTON,
    F_SMALL_BUTTON,
    F_FOOTER,
    F_CODE,
    F_CODE_EXPIRY,
    _font,
    _col,
    _mix,
    _rect,
    _round_path,
    _grad,
    _fill_round,
    _stroke_round,
    _glow,
    _text,
    _text_right,
    _text_center,
    _spaced,
    _elide,
    _format_size,
    _format_duration,
    _format_countdown,
)
# --------------------------------------------------------------------------- 数据模型
@dataclass
class Presentation:
    enabled: bool = True
    update_enabled: bool = False
    predownload_enabled: bool = False
    update_mode: bool = False
    button_text: str = "正在读取状态…"
    status_title: str = "正在读取状态"
    status_detail: str = "正在核对目录入口与官方启动器。"
    accent: RGB = MUTED
    button_a: RGB = CN_A
    button_b: RGB = CN_B
    pulse: bool = False
    kill_mode: bool = False


@dataclass
class RedeemEntry:
    code: str
    region: Region
    expires_text: str = ""
    expired: bool = False


@dataclass
class _Stars:
    x: float
    y: float
    radius: float
    alpha: float
    phase: float
    speed: float
    tint: int


class _Worker(QObject):
    ok = Signal(object)
    err = Signal(str)


def _hover_fx(p: QPainter, rect: QRectF, radius: float, accent: RGB, hover: float) -> None:
    """自绘按钮统一的 hover 外发光、整体提亮与顶部高光反馈。"""
    if hover <= 0.01:
        return
    p.save()
    halo = _rect(rect.x() - 16, rect.y() - 16, rect.width() + 32, rect.height() + 32)
    p.setClipPath(_round_path(halo, radius + 16))
    _glow(p, rect.center().x(), rect.center().y(), max(rect.width(), rect.height()) * 0.68,
          accent, hover * 34)
    p.setClipPath(_round_path(rect, radius))
    p.fillRect(rect, _col(TEXT, int(hover * 26)))
    sheen = _rect(rect.x(), rect.y(), rect.width(), rect.height() * 0.46)
    p.fillRect(sheen, _grad(sheen, TEXT, TEXT, 90, int(hover * 48), 0))
    p.restore()


def _minimize_launcher_window() -> bool:
    """把 pyappify 启动器窗口最小化到后台，不影响本客户端窗口。

    仅匹配可执行文件名为 WuWa-Switch.exe 且不属于当前进程的可见顶层窗口。
    返回是否成功最小化了一个窗口。
    """
    if sys.platform != "win32":
        return False
    import ctypes
    from ctypes import wintypes

    try:
        user32 = ctypes.WinDLL("user32", use_last_error=True)
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        enum_proc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        user32.EnumWindows.argtypes = [enum_proc, wintypes.LPARAM]
        user32.IsWindowVisible.argtypes = [wintypes.HWND]
        user32.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
        user32.ShowWindow.argtypes = [wintypes.HWND, ctypes.c_int]
        kernel32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        kernel32.OpenProcess.restype = wintypes.HANDLE
        kernel32.QueryFullProcessImageNameW.argtypes = [
            wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)
        ]
        kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
        current_pid = os.getpid()
        found = False

        def _visit(hwnd, _lparam):
            nonlocal found
            if not user32.IsWindowVisible(hwnd):
                return True
            pid = wintypes.DWORD()
            user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
            if not pid.value or pid.value == current_pid:
                return True
            handle = kernel32.OpenProcess(0x1000, False, pid.value)
            if not handle:
                return True
            try:
                name = ctypes.create_unicode_buffer(260)
                size = wintypes.DWORD(260)
                if not kernel32.QueryFullProcessImageNameW(handle, 0, name, ctypes.byref(size)):
                    return True
                if os.path.basename(name.value).lower() != "wuwa-switch.exe":
                    return True
            finally:
                kernel32.CloseHandle(handle)
            user32.ShowWindow(hwnd, 6)  # SW_MINIMIZE
            found = True
            return False

        user32.EnumWindows(enum_proc(_visit), 0)
        return found
    except Exception:  # noqa: BLE001
        return False


# --------------------------------------------------------------------------- 主窗口
class MainWindow(QWidget):
    integrity_tier = Signal(object)

    def __init__(self, manager: Manager | None = None, initial_sizes: bool = True):
        super().__init__()
        self._manager = manager or Manager(ManagerOptions.defaults())
        self._status: ManagerStatus | None = None
        self._settings: AppSettings | None = None
        self._selected = Region.GLOBAL
        self._user_selected = False
        self._refreshing = False
        self._refresh_sizes_pending = False
        self._workers: set[_Worker] = set()
        self._allow_close = False
        self._tray: QSystemTrayIcon | None = None

        # 原版交互与动画状态
        self._t0 = time.monotonic()
        self._now = 0.0
        self._cards_hidden = False
        self._busy = False
        self._busy_text = ""
        self._busy_detail = ""
        self._notice = ""
        self._notice_until = 0.0
        self._update_hint = "启动即自动核对官方版本  ·  更新由本软件完成"
        self._update_badge = False
        self._predownload_visible = False
        self._predownload_complete = False
        self._local_version = ""
        self._live_version = ""
        self._update_check_done = False
        self._hover_card = -1
        self._hover_close = False
        self._hover_min = False
        self._hover_pure = False
        self._hover_gacha = False
        self._hover_settings = False
        self._hover_cleanup = False
        self._hover_toolbox = False
        self._hover_launcher = False
        self._hover_account_refresh = False
        self._hover_redeem = -1
        self._hover_tier = -1
        self._hover_button = False
        self._press_button = False
        self._hover_predownload = False
        self._press_predownload = False
        self._hover_anim = [0.0, 0.0]
        self._select_anim = [0.0, 0.0]
        self._button_hover = 0.0
        self._button_press = 0.0
        self._predownload_hover = 0.0
        self._predownload_press = 0.0
        self._gacha_hover = 0.0
        self._settings_hover = 0.0
        self._cleanup_hover = 0.0
        self._toolbox_hover = 0.0
        self._launcher_hover = 0.0
        self._pure_hover = 0.0
        self._account_refresh_hover = 0.0
        self._close_hover = 0.0
        self._min_hover = 0.0
        self._tier_hover = [0.0] * 6
        self._account_refresh_hover_anim = 0.0
        self._copied_redeem = -1
        self._copied_redeem_until = 0.0
        self._hover_hint = ""
        self._launch_tiers: dict[Region, str] = {}
        self._integrity: dict[tuple[Region, str], TierReport] = {}
        self._integrity_busy = False
        self._integrity_restart = False
        self._integrity_generation = 0
        self._integrity_last_attempt = 0.0
        self.integrity_tier.connect(self._on_integrity_tier)
        self._tier_dl_active = False
        self._tier_dl_label = ""
        self._tier_dl_state: dict = {}
        self._tier_dl_prev = (0.0, 0)
        self._tier_dl_speed = 0.0
        self._redeems: dict[Region, RedeemEntry] = {}
        self._account_snapshots: dict[Region, AccountSnapshot] = {}
        self._account_errors: dict[Region, str] = {}
        self._account_busy = False
        self._account_busy_region: Region | None = None
        self._account_last_attempt: dict[Region, float] = {}
        self._drag_offset: QPoint | None = None
        self._pill_width = 190.0

        rng = random.Random(20261227)
        self._stars = [
            _Stars(
                rng.uniform(10, BASE_W - 10),
                rng.uniform(80, BASE_H - 30),
                rng.uniform(0.6, 1.7),
                rng.uniform(0.18, 0.62),
                rng.uniform(0, math.tau),
                rng.uniform(1.1, 3.2),
                rng.randint(0, 2),
            )
            for _ in range(64)
        ]

        root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
        self._icon_path = app_icon_path()
        self._app_pixmap = self._load_pixmap(self._icon_path, 42, 42)
        self._bg_pixmap = self._load_pixmap(os.path.join(root, "assets", "bg-home.jpg"), int(BASE_W), int(BASE_H), expand=True)
        # 原版官方启动器高清动态背景：优先加载已缓存的帧包；首次运行由内置官方视频后台生成
        self._bg_anim = bg_media.load_default_animation()
        self._bg_refresh_running = False
        self._bg_refresh_pending = None
        self._metric_icons = {
            name: self._load_pixmap(os.path.join(root, "assets", "account-icons", name + ".png"), 40, 40)
            for name in ("energy", "stored", "liveness", "battlepass")
        }

        self.setWindowTitle(APP_TITLE)
        self.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Window)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        # 必须开启鼠标跟踪，否则未按下按键时 Qt 不会派发 mouseMoveEvent，悬停反馈无法触发
        self.setMouseTracking(True)
        self.setFixedSize(int(BASE_W), int(BASE_H))
        if self._icon_path:
            self.setWindowIcon(QIcon(self._icon_path))

        self._setup_tray()
        self._apply_placeholder()

        self._anim = QTimer(self)
        self._anim.setInterval(33)
        self._anim.timeout.connect(self._tick)
        self._anim.start()

        # pyappify 启动器窗口在客户端启动阶段自动最小化到后台（避免遮挡主界面）
        self._launcher_bg_tries = 0
        self._launcher_bg_hits = 0
        self._launcher_bg = QTimer(self)
        self._launcher_bg.setInterval(350)
        self._launcher_bg.timeout.connect(self._background_launcher)
        self._launcher_bg.start()

        self._poll = QTimer(self)
        self._poll.setInterval(2000)
        self._poll.timeout.connect(lambda: self._refresh(include_sizes=False))
        self._poll.start()
        QTimer.singleShot(60, lambda: self._refresh(include_sizes=initial_sizes))
        QTimer.singleShot(500, self._load_optional_data)
        if self._bg_anim is None:
            QTimer.singleShot(120, self._prepare_builtin_background)

        # 游玩时长统计与库街区每日自动签到（独立于窗口可见性的后台定时器）
        try:
            self._playtime = PlayTimeTracker(self._manager.options.app_root)
        except Exception:
            self._playtime = None
        self._play_timer = QTimer(self)
        self._play_timer.setInterval(5000)
        self._play_timer.timeout.connect(self._poll_playtime)
        self._play_timer.start()
        self._auto_sign_timer = QTimer(self)
        self._auto_sign_timer.setInterval(60000)
        self._auto_sign_timer.timeout.connect(self._auto_sign_tick)
        self._auto_sign_timer.start()
        self._auto_sign_running = False
        QTimer.singleShot(2500, self._poll_playtime)
        QTimer.singleShot(6000, self._auto_sign_tick)

    @staticmethod
    def _load_pixmap(path: str, w: int, h: int, expand: bool = False) -> QPixmap | None:
        if not path or not os.path.isfile(path):
            return None
        pix = QPixmap(path)
        if pix.isNull():
            return None
        mode = Qt.AspectRatioMode.KeepAspectRatioByExpanding if expand else Qt.AspectRatioMode.KeepAspectRatio
        scaled = pix.scaled(w, h, mode, Qt.TransformationMode.SmoothTransformation)
        if expand:
            x = max(0, (scaled.width() - w) // 2)
            y = max(0, (scaled.height() - h) // 2)
            scaled = scaled.copy(x, y, min(w, scaled.width() - x), min(h, scaled.height() - y))
            if scaled.width() < w or scaled.height() < h:
                canvas = QPixmap(w, h)
                canvas.fill(Qt.GlobalColor.transparent)
                p = QPainter(canvas)
                p.drawPixmap((w - scaled.width()) // 2, (h - scaled.height()) // 2, scaled)
                p.end()
                return canvas
        return scaled

    # ------------------------------------------------------------------ 可选数据模块
    def _load_optional_data(self) -> None:
        """兑换码、实时账号与资源校验：先显示缓存，再后台刷新。"""
        self._refresh_integrity()
        self._refresh_accounts()
        try:
            from ..redeem import load_cached, load_or_fetch

            opts = ManagerOptions.create_unconfigured_defaults()
            self._redeems = dict(load_cached(opts) or {})
            self._run_bg(
                lambda: load_or_fetch(opts),
                self._redeem_loaded,
                lambda _msg: None,
            )
        except ImportError:
            pass
        self._start_update_check()

    def _start_update_check(self) -> None:
        try:
            from .. import gameupdate
        except ImportError:
            return
        self._update_seq = getattr(self, "_update_seq", 0) + 1
        seq = self._update_seq
        region = self._selected
        last_visible = self._predownload_visible

        def work():
            return gameupdate.check(region, self._status, ManagerOptions.defaults(), last_visible)

        def done(info):
            if seq != getattr(self, "_update_seq", 0):
                return
            self._update_hint = info.hint
            self._update_badge = info.badge
            self._local_version = info.local_version
            self._live_version = info.live_version
            self._update_check_done = True
            self._predownload_visible = info.predownload_visible
            self._predownload_complete = info.predownload_complete
            # 跟随官方背景 feed：大版本换背景后自动获取
            self._refresh_background(getattr(info, "index", None))
            self.update()

        self._run_bg(work, done, lambda _msg: None, show_error=False)

    def _apply_background_animation(self, animation) -> None:
        if animation is None:
            return
        old = self._bg_anim
        if old is animation:
            return
        self._bg_anim = animation
        if old is not None:
            old.dispose()
        self.update()

    def _drain_background_pending(self) -> None:
        pending = self._bg_refresh_pending
        if pending is not None:
            self._bg_refresh_pending = None
            self._refresh_background(pending)

    def _prepare_builtin_background(self) -> None:
        """首次运行没有缓存帧包时，用内置官方背景视频在后台生成高清动画。"""
        if self._bg_anim is not None or self._bg_refresh_running:
            return
        if not os.path.isfile(bg_media.builtin_video_path()):
            return
        self._bg_refresh_running = True
        options = ManagerOptions.defaults()

        def work():
            return bg_media.prepare_builtin(options)

        def done(result):
            self._bg_refresh_running = False
            if result is not None and result.changed:
                self._apply_background_animation(bg_media.load_default_animation(options))
            self._drain_background_pending()

        def failed(_message):
            self._bg_refresh_running = False
            self._drain_background_pending()

        self._run_bg(work, done, failed, show_error=False)

    def _refresh_background(self, index) -> None:
        """官方启动器背景 feed 自动更新：大版本换背景后下载新版视频、转帧包并热切换。"""
        if index is None:
            return
        if not getattr(index, "background_function_code", "") or not getattr(index, "config_url", ""):
            return
        if self._bg_refresh_running:
            self._bg_refresh_pending = index
            return
        self._bg_refresh_running = True
        options = ManagerOptions.defaults()

        def work():
            return bg_media.refresh(options, index)

        def done(result):
            self._bg_refresh_running = False
            if result is not None and result.changed:
                animation = bg_media.load_default_animation(options)
                if animation is not None:
                    self._apply_background_animation(animation)
                    self._flash("已自动切换新版官方背景动画")
            self._drain_background_pending()

        def failed(_message):
            self._bg_refresh_running = False
            self._drain_background_pending()

        self._run_bg(work, done, failed, show_error=False)

    def _redeem_loaded(self, entries) -> None:
        self._redeems = dict(entries or {})
        self.update()

    def _refresh_integrity(self, start_check: bool = True) -> None:
        """先显示上次校验缓存；缓存与当前目录/版本不匹配时后台重扫（对应 C# TryApplyIntegrityFlag）。"""
        reused = False
        try:
            from .. import integrity

            options = self._manager.options
            flag = integrity.load_flag(options)
            if flag:
                self._integrity = dict(flag["reports"])
                if (
                    self._status is not None
                    and getattr(self._status, "regions", None)
                    and integrity.flag_matches(flag, integrity.build_fingerprints(options, self._status))
                ):
                    reused = True
        except ImportError:
            pass
        self.update()
        if start_check and not reused:
            self._start_integrity_check()

    def _start_integrity_check(self) -> None:
        if self._integrity_busy:
            self._integrity_restart = True
            return
        self._integrity_busy = True
        self._integrity_restart = False
        self._integrity_last_attempt = time.time()
        self._integrity_generation += 1
        generation = self._integrity_generation
        options = self._manager.options
        status = self._status

        def progress(region, tier, report) -> None:
            self.integrity_tier.emit((generation, (region, tier), report))

        def work():
            from .. import integrity

            reports = integrity.check_all(options, status, progress=progress)
            fingerprints = integrity.build_fingerprints(options, status)
            any_error = any(not report.checked for report in reports.values())
            return reports, fingerprints, any_error

        def done(outcome) -> None:
            reports, fingerprints, any_error = outcome
            self._integrity_busy = False
            if generation != self._integrity_generation:
                if self._integrity_restart:
                    self._integrity_restart = False
                    self._start_integrity_check()
                return
            if self._integrity_restart:
                self._integrity_restart = False
                self._start_integrity_check()
                return
            from .. import integrity

            for region in (Region.CHINA, Region.GLOBAL):
                for tier in TIER_NAMES:
                    if (region, tier) not in reports or reports[(region, tier)] is None:
                        reports[(region, tier)] = integrity.failed_report(
                            tier, "校验失败" if any_error else "校验未完成")
            self._integrity = dict(reports)
            if any_error:
                integrity.delete_flag(options)
            else:
                integrity.save_reports(options, reports, fingerprints)
            self.update()

        def failed(_message) -> None:
            self._integrity_busy = False
            from .. import integrity

            for region in (Region.CHINA, Region.GLOBAL):
                for tier in TIER_NAMES:
                    current = self._integrity.get((region, tier))
                    if current is None or not current.checked:
                        self._integrity[(region, tier)] = integrity.failed_report(tier, "校验失败")
            self.update()

        self._run_bg(work, done, failed, show_error=False)

    def _on_integrity_tier(self, payload) -> None:
        generation, key, report = payload
        if generation != self._integrity_generation:
            return
        self._integrity[key] = report
        self.update()

    def _invalidate_integrity(self, clear: bool = False) -> None:
        try:
            from .. import integrity

            integrity.delete_flag(self._manager.options)
        except Exception:  # noqa: BLE001
            pass
        self._integrity_generation += 1
        if clear:
            self._integrity.clear()
        if self._integrity_busy:
            self._integrity_restart = True
        self.update()

    def _show_cached_account(self, region: Region) -> None:
        if region in self._account_snapshots:
            return
        cached = load_cached_snapshot(region)
        if cached is not None:
            self._account_snapshots[region] = cached
            self.update()

    def _account_due(self, region: Region, now: float) -> bool:
        last = self._account_last_attempt.get(region)
        return last is None or now - last >= 300

    def _refresh_due_account(self) -> None:
        """按 5 分钟周期补刷到期的区服（当前所选区优先）。"""
        if self._account_busy:
            return
        now = time.time()
        for region in (self._selected, Region.CHINA, Region.GLOBAL):
            if self._account_due(region, now):
                self._refresh_accounts(region)
                return

    def _refresh_accounts(self, region: Region | None = None, force: bool = False) -> None:
        region = region or self._selected
        self._show_cached_account(region)
        if self._account_busy:
            return
        now = time.time()
        if not force and not self._account_due(region, now):
            return
        self._account_busy = True
        self._account_busy_region = region
        self._account_last_attempt[region] = now

        def work():
            return region, snapshot_for(region, allow_live=True)

        def done(result):
            reg, snap = result
            self._account_busy = False
            self._account_busy_region = None
            self._account_errors.pop(reg, None)
            if snap is not None:
                self._account_snapshots[reg] = snap
            self.update()
            self._refresh_due_account()

        def err(message):
            self._account_busy = False
            self._account_busy_region = None
            self._account_errors[region] = message
            self.update()
            self._refresh_due_account()

        self._run_bg(work, done, err, show_error=False)

    # ------------------------------------------------------------------ 托盘
    def _setup_tray(self) -> None:
        if not QSystemTrayIcon.isSystemTrayAvailable():
            return
        icon = QIcon(self._icon_path) if self._icon_path else self.windowIcon()
        tray = QSystemTrayIcon(icon, self)
        tray.setToolTip("WuWa Switch · 双击恢复 · 右键退出")
        menu = QMenu()
        menu.addAction("恢复主界面").triggered.connect(self._restore_window)
        menu.addSeparator()
        menu.addAction("退出 WuWa Switch").triggered.connect(self._quit_app)
        tray.setContextMenu(menu)
        tray.activated.connect(self._on_tray_activated)
        tray.show()
        self._tray = tray

    def _on_tray_activated(self, reason) -> None:
        if reason in (QSystemTrayIcon.ActivationReason.Trigger, QSystemTrayIcon.ActivationReason.DoubleClick):
            self._restore_window()

    def _restore_window(self) -> None:
        self.showNormal()
        self.raise_()
        self.activateWindow()
        for attr in ("_predownload_dialog", "_game_update_dialog"):
            dialog = getattr(self, attr, None)
            if dialog is not None and not dialog.isVisible() and getattr(dialog, "_working", False):
                dialog.show()

    def _quit_app(self) -> None:
        self._allow_close = True
        if self._tray is not None:
            self._tray.hide()
        self.close()
        QApplication.quit()

    # ------------------------------------------------------------------ 后台任务
    def _run_bg(self, fn, on_ok, on_err=None, show_error: bool = True) -> None:
        worker = _Worker()
        self._workers.add(worker)

        def _ok(result):
            self._workers.discard(worker)
            on_ok(result)

        def _err(message):
            self._workers.discard(worker)
            if on_err is not None:
                on_err(message)
            elif show_error:
                self._show_error(message)

        worker.ok.connect(_ok)
        worker.err.connect(_err)

        def _work():
            try:
                result = fn()
            except Exception as exc:  # noqa: BLE001
                worker.err.emit(str(exc))
            else:
                worker.ok.emit(result)

        threading.Thread(target=_work, daemon=True).start()

    def _apply_placeholder(self) -> None:
        self._status = ManagerStatus(heading="正在读取状态", detail="正在核对目录入口与官方启动器。")
        self.update()

    def _active_region(self) -> Region | None:
        if self._status and self._status.is_ready and self._status.active_key:
            try:
                return parse_region(self._status.active_key)
            except Exception:
                return None
        return None

    def _accent(self, region: Region) -> tuple[RGB, RGB]:
        return (CN_A, CN_B) if region is Region.CHINA else (GL_A, GL_B)

    def _card_rect(self, region: Region) -> QRectF:
        return CN_RECT if region is Region.CHINA else GL_RECT

    def _index(self, region: Region) -> int:
        return 0 if region is Region.CHINA else 1

    def _redeem_rect(self, region: Region) -> QRectF:
        card = self._card_rect(region)
        return _rect(card.right() - 24 - 224, card.top() + 62, 224, 42)

    def _tier_rects(self, region: Region) -> list[QRectF]:
        card = self._card_rect(region)
        x = card.right() - 24 - 156
        y = card.top() + 272
        return [_rect(x + i * 54, y, 48, 24) for i in range(3)]

    def _gacha_rect(self) -> QRectF:
        right = HEADER_RIGHT_EDGE - self._pill_width - HEADER_PILL_GAP
        return _rect(right - 118, 30, 118, 36)

    def _settings_rect(self) -> QRectF:
        g = self._gacha_rect()
        return _rect(g.x() - HEADER_BUTTON_GAP - 96, 30, 96, 36)

    def _cleanup_rect(self) -> QRectF:
        s = self._settings_rect()
        return _rect(s.x() - HEADER_BUTTON_GAP - 104, 30, 104, 36)

    def _toolbox_rect(self) -> QRectF:
        c = self._cleanup_rect()
        return _rect(c.x() - HEADER_BUTTON_GAP - 96, 30, 96, 36)

    def _pill_rect(self) -> QRectF:
        return _rect(HEADER_RIGHT_EDGE - self._pill_width, 32, self._pill_width, 34)

    def _tier_available(self, region: Region, tier: str) -> bool:
        info = self._status.for_region(region) if self._status and self._status.regions else None
        if info is None:
            return False
        report = self._integrity.get((region, tier))
        if report is not None and report.checked and not report.complete:
            return False
        installed = getattr(info, "installed_tiers", None) or []
        if installed:
            return any(str(t).lower() == tier for t in installed)
        return str(getattr(info, "resource_tier", "") or "").lower() == tier

    def _get_launch_tier(self, region: Region) -> str:
        info = self._status.for_region(region) if self._status and self._status.regions else None
        preferred = str(getattr(info, "resource_tier", "") or "").lower() if info else ""
        chosen = self._launch_tiers.get(region, "")
        if chosen and self._tier_available(region, chosen):
            return chosen
        if preferred and self._tier_available(region, preferred):
            return preferred
        for value in (getattr(info, "installed_tiers", None) or []) if info else []:
            t = str(value).lower()
            if t in TIER_NAMES and self._tier_available(region, t):
                return t
        return chosen or preferred or "uhd"

    def _build_presentation(self) -> Presentation:
        p = Presentation()
        a1, a2 = self._accent(self._selected)
        p.accent, p.button_a, p.button_b = a1, a1, a2
        status = self._status
        if status is None:
            p.enabled = False
            return p
        if self._busy:
            p.enabled = False
            p.button_text = self._busy_text
            p.status_title = self._busy_text
            p.status_detail = self._busy_detail or "请稍候，不要关闭工具或运行中的程序。"
            p.accent = AMBER
            p.pulse = True
            return p
        if not status.is_ready:
            p.enabled = status.can_migrate and not status.game_running and not status.updater_running and not status.launcher_running
            p.button_text = (
                "请先退出官方启动器" if status.launcher_running
                else ("整理目录并启用切换  →" if status.can_migrate else "目录需要检查")
            )
            p.status_title = status.heading or "目录需要检查"
            p.status_detail = (
                "请从任务栏或系统托盘完全退出官方启动器后再整理；工具不会强制结束官方进程。"
                if status.launcher_running else (status.detail or "")
            )
            p.accent = AMBER
            p.button_a = (255, 197, 116)
            p.button_b = (246, 161, 102)
            p.pulse = True
            return p
        active = self._active_region()
        active_name = display_name(active) if active else ""
        selected_name = display_name(self._selected)
        tier = self._get_launch_tier(self._selected)
        if status.game_running:
            p.enabled = True
            p.kill_mode = True
            p.predownload_enabled = True
            p.button_text = "关闭游戏"
            p.status_title = active_name + "游戏正在运行"
            p.status_detail = "可结束游戏及其子进程；不会关闭官方启动器。未保存的游戏进度可能丢失。"
            p.accent = DANGER
            p.button_a = (255, 129, 112)
            p.button_b = (231, 76, 104)
            return p
        if status.updater_running:
            p.enabled = False
            p.button_text = "官方启动器正在更新"
            p.status_title = "检测到更新程序正在运行"
            p.status_detail = "请等待官方更新或校验完成，工具不会中断官方进程。"
            p.accent = AMBER
            p.button_a = p.button_b = AMBER
            p.pulse = True
            return p
        selected_is_active = active is self._selected
        update_mode = self._update_check_done and bool(self._live_version) and (
            not self._local_version or self._local_version.lower() != self._live_version.lower()
        )
        p.update_mode = update_mode
        if selected_is_active:
            if status.launcher_running:
                p.enabled = False
                p.button_text = "请先退出官方启动器"
                p.status_title = "官方启动器正在运行"
                p.status_detail = "请先关闭官方启动器，再从这里直接启动游戏，避免官方校验与游戏同时访问文件。"
                p.accent = AMBER
            else:
                p.enabled = True
                p.update_enabled = True
                p.predownload_enabled = True
                p.button_text = "更新到 " + self._live_version + "  →" if update_mode else "启动" + selected_name + "游戏  →"
                p.status_title = "本地版本与官方不符 · 点击即更新" if update_mode else "一切就绪 · 当前为" + active_name
                p.status_detail = (
                    "本地 " + (self._local_version or "未登记") + "，官方正式版 " + self._live_version +
                    "；已有预下载内容直接用本地缓存更新，否则拉取官方资源包。"
                    if update_mode else
                    "直接运行 Client-Win64-Shipping.exe -krqlv=" + tier + "；资源下载与版本更新全部由本软件完成。"
                )
            return p
        p.enabled = not status.launcher_running
        p.button_text = "更新到 " + self._live_version + "  →" if update_mode else "切换并启动" + selected_name + "游戏  →"
        if status.launcher_running:
            p.button_text = "请先退出官方启动器"
            p.status_title = "切换前请先退出官方启动器"
            p.status_detail = "请从任务栏或系统托盘完全退出官方启动器；工具不会强制结束正在运行或更新的官方进程。"
            p.accent = AMBER
        else:
            p.update_enabled = True
            p.predownload_enabled = True
            p.status_title = "所选服务器版本落后 · 先更新再启动" if update_mode else (
                "准备从" + active_name + "切换到" + selected_name
            )
            p.status_detail = (
                "本地与官方正式版 " + self._live_version + " 不符；点主按钮即更新，完成后再切换启动。"
                if update_mode else
                "启动时自动切换唯一活动入口，再以 -krqlv=" + tier + " 直接运行" + selected_name + "客户端；另一版本保持不变。"
            )
        p.accent = a1
        return p

    # ------------------------------------------------------------------ 动画与刷新
    def _background_launcher(self) -> None:
        self._launcher_bg_tries += 1
        if _minimize_launcher_window():
            self._launcher_bg_hits += 1
        if self._launcher_bg_tries >= 40 or self._launcher_bg_hits >= 4:
            self._launcher_bg.stop()

    def _tick(self) -> None:
        self._now = time.monotonic() - self._t0
        step = 0.24
        targets = (
            (self._hover_anim, 0, 1.0 if self._hover_card == 0 else 0.0),
            (self._hover_anim, 1, 1.0 if self._hover_card == 1 else 0.0),
            (self._select_anim, 0, 1.0 if self._selected is Region.CHINA else 0.0),
            (self._select_anim, 1, 1.0 if self._selected is Region.GLOBAL else 0.0),
        )
        for arr, idx, target in targets:
            arr[idx] += (target - arr[idx]) * step
        pairs = (
            ("_button_hover", 1.0 if self._hover_button else 0.0),
            ("_button_press", 1.0 if self._press_button else 0.0),
            ("_predownload_hover", 1.0 if self._hover_predownload else 0.0),
            ("_predownload_press", 1.0 if self._press_predownload else 0.0),
            ("_gacha_hover", 1.0 if self._hover_gacha else 0.0),
            ("_settings_hover", 1.0 if self._hover_settings else 0.0),
            ("_cleanup_hover", 1.0 if self._hover_cleanup else 0.0),
            ("_toolbox_hover", 1.0 if self._hover_toolbox else 0.0),
            ("_launcher_hover", 1.0 if self._hover_launcher else 0.0),
            ("_pure_hover", 1.0 if self._hover_pure else 0.0),
            ("_account_refresh_hover", 1.0 if self._hover_account_refresh else 0.0),
            ("_account_refresh_hover_anim", 1.0 if self._hover_account_refresh else 0.0),
            ("_close_hover", 1.0 if self._hover_close else 0.0),
            ("_min_hover", 1.0 if self._hover_min else 0.0),
        )
        for attr, target in pairs:
            setattr(self, attr, getattr(self, attr) + (target - getattr(self, attr)) * step)
        for i in range(6):
            self._tier_hover[i] += ((1.0 if self._hover_tier == i else 0.0) - self._tier_hover[i]) * step
        if self._tier_dl_active:
            self._update_tier_download_busy()
        if not self._account_busy and self.isVisible():
            self._refresh_due_account()
        if (
            hasattr(self, "_integrity_busy")
            and not self._integrity_busy
            and time.time() - self._integrity_last_attempt >= 300
        ):
            self._refresh_integrity()
        self.update()

    def _preserve_status_sizes(self, status: ManagerStatus) -> ManagerStatus:
        """不重新扫描占用空间时，沿用上一次统计到的各服占用字节数与文件数。"""
        current = getattr(self, "_status", None)
        regions = getattr(status, "regions", None)
        previous_regions = getattr(current, "regions", None)
        if regions and previous_regions:
            previous = {r.region: (r.game_bytes, r.game_files) for r in previous_regions}
            for r in regions:
                if not r.game_bytes and r.region in previous:
                    r.game_bytes, r.game_files = previous[r.region]
        return status

    def _refresh(self, include_sizes: bool = False) -> None:
        if self._refreshing:
            if include_sizes:
                self._refresh_sizes_pending = True
            return
        self._refreshing = True
        self._refresh_sizes_pending = False

        def work():
            status = self._manager.inspect(include_sizes)
            try:
                settings = AppSettingsStore.try_load(ManagerOptions.create_unconfigured_defaults())
            except Exception:
                settings = None
            return status, settings

        def run_pending_sizes() -> bool:
            if not self._refresh_sizes_pending:
                return False
            self._refresh_sizes_pending = False
            self._refresh(True)
            return True

        def done(result):
            self._refreshing = False
            status, settings = result
            if not include_sizes:
                status = self._preserve_status_sizes(status)
            self._status = status
            self._settings = settings
            if not self._user_selected and status.is_ready and status.active_key:
                try:
                    active = parse_region(status.active_key)
                    if active is not self._selected:
                        self._selected = active
                        self._refresh_accounts()
                except Exception:
                    pass
            if settings is not None:
                if settings.china_launch_tier:
                    self._launch_tiers[Region.CHINA] = settings.china_launch_tier.lower()
                if settings.global_launch_tier:
                    self._launch_tiers[Region.GLOBAL] = settings.global_launch_tier.lower()
            self.update()
            run_pending_sizes()

        def failed(message):
            self._refreshing = False
            self._flash("刷新失败：" + message, error=True)
            run_pending_sizes()

        self._run_bg(work, done, failed)

    def _flash(self, message: str, error: bool = False, seconds: float = 5.0) -> None:
        self._notice = message
        self._notice_until = self._now + seconds
        self._notice_error = error
        self.update()

    def _show_error(self, message: str) -> None:
        md.error(self, "操作未完成", message)

    def _show_warning(self, title: str, message: str) -> None:
        md.warning(self, title, message)

    # ------------------------------------------------------------------ 绘制主流程
    def paintEvent(self, event):  # noqa: N802
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing, True)
        p.setRenderHint(QPainter.RenderHint.TextAntialiasing, True)
        p.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform, True)
        p.setClipPath(_round_path(QRectF(0.8, 0.8, BASE_W - 1.6, BASE_H - 1.6), 25.5))
        self._render_scene(p)
        p.setClipping(False)
        outline = _rect(0.8, 0.8, BASE_W - 1.6, BASE_H - 1.6)
        _stroke_round(p, outline, 25.5, QColor(158, 77, 98, 148), 1.2)
        p.end()

    def _render_scene(self, p: QPainter) -> None:
        now = self._now
        full = _rect(0, 0, BASE_W, BASE_H)
        if self._bg_anim is not None:
            # 与 C# 原版一致：纯净模式展示未压暗的高清动画，普通模式加渐变暗幕保证卡片可读
            self._bg_anim.draw(p, QRectF(0, 0, BASE_W, BASE_H), now)
            if not self._cards_hidden:
                p.fillRect(full, _grad(full, (9, 14, 30), (6, 10, 22), 118, 158, 204))
        elif self._bg_pixmap is not None:
            p.drawPixmap(0, 0, self._bg_pixmap)
            if not self._cards_hidden:
                p.fillRect(full, _grad(full, (9, 14, 30), (6, 10, 22), 118, 158, 204))
        else:
            p.fillRect(full, _grad(full, BG_TOP, BG_BOTTOM, 118))

        if self._cards_hidden:
            self._draw_header(p, now, self._build_presentation())
            return

        cn_energy = 0.30 + self._select_anim[0] * 0.32 + self._hover_anim[0] * 0.12 + (0.06 if self._hover_card == 0 else 0)
        gl_energy = 0.30 + self._select_anim[1] * 0.32 + self._hover_anim[1] * 0.12 + (0.06 if self._hover_card == 1 else 0)
        _glow(p, 120, 205, 520, CN_A, 42 * cn_energy)
        _glow(p, 1045, 230, 550, GL_A, 48 * gl_energy)
        _glow(p, 580, 690, 520, (92, 106, 224), 19)
        if self._bg_anim is None and self._bg_pixmap is None:
            self._draw_animated_backdrop(p, now)

        for star in self._stars:
            twinkle = 0.68 + 0.32 * math.sin(now * star.speed + star.phase)
            alpha = int(star.alpha * twinkle * 255)
            if alpha <= 0:
                continue
            tint = ((255, 205, 170), (170, 225, 255), (222, 232, 255))[star.tint]
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_col(tint, alpha))
            p.drawEllipse(QPointF(star.x, star.y), star.radius, star.radius)

        pres = self._build_presentation()
        self._draw_header(p, now, pres)
        self._draw_home_account_strip(p, now)
        _text(p, 44, 216, "选择要启动的服务器", F_SECTION, TEXT)
        _text_right(p, BASE_W - 44, 225, "点击卡片选择  ·  启动时自动切换当前目录入口", F_HINT, MUTED)
        self._draw_card(p, Region.CHINA, CN_RECT, now)
        self._draw_card(p, Region.GLOBAL, GL_RECT, now)
        self._draw_status_panel(p, pres, now)
        self._draw_primary_button(p, pres, now)
        self._draw_predownload_button(p, pres, now)
        self._draw_launcher_button(p)
        self._draw_footer(p)

    def _draw_animated_backdrop(self, p: QPainter, now: float) -> None:
        for i in range(3):
            phase = now * (0.045 + i * 0.012) + i * 2.1
            cx = BASE_W * (0.5 + 0.42 * math.sin(phase))
            cy = BASE_H * (0.34 + 0.20 * math.cos(phase * 0.73 + i))
            radius = 280 + 80 * math.sin(phase * 0.6 + i)
            tint = (CN_A, GL_A, (92, 106, 224))[i]
            alpha = 9 + int(8 * (0.5 + 0.5 * math.sin(phase)))
            _glow(p, cx, cy, radius, tint, alpha)
        sweep_x = (now * 24.0) % (BASE_W + 520.0) - 260.0
        band = _rect(sweep_x - 170, 0, 340, BASE_H)
        g = QLinearGradient(band.left(), 0, band.right(), 0)
        g.setColorAt(0.0, QColor(120, 190, 255, 0))
        g.setColorAt(0.5, QColor(120, 190, 255, 13))
        g.setColorAt(1.0, QColor(120, 190, 255, 0))
        p.fillRect(band, g)

    # ------------------------------------------------------------------ Header
    def _draw_header(self, p: QPainter, now: float, pres: Presentation) -> None:
        if self._cards_hidden:
            self._draw_pure_button(p)
            self._draw_window_button(p, CLOSE_RECT, True, self._close_hover)
            self._draw_window_button(p, MIN_RECT, False, self._min_hover)
            return
        icon_rect = _rect(42, 29, 42, 42)
        if self._app_pixmap is not None:
            p.drawPixmap(icon_rect.toRect(), self._app_pixmap)
        else:
            _fill_round(p, icon_rect, 12, _grad(icon_rect, CN_A, GL_A, 30))
        _text(p, 98, 26, "鸣潮 · 双服切换台", F_BRAND, TEXT)
        _spaced(p, 100, 64, "WUTHERING WAVES   /   DUAL-SERVER DESK", F_MICRO, MUTED, 1.03)

        label = None
        accent = AMBER
        status = self._status
        if status is not None:
            if status.is_ready and self._active_region() is not None:
                active = self._active_region()
                label = "当前生效  ·  " + display_name(active)
                accent, _ = self._accent(active)
            else:
                label = status.heading or "正在读取状态"
                accent = AMBER
            p.setFont(F_LOCALE)
            fm = QFontMetrics(F_LOCALE)
            stable = max(fm.horizontalAdvance(label), fm.horizontalAdvance("当前生效  ·  国际服")) + 39
            self._pill_width = stable

        self._draw_toolbox_button(p)
        self._draw_cleanup_button(p)
        self._draw_settings_button(p)
        self._draw_gacha_button(p)
        self._draw_pure_button(p)

        if label is not None:
            pill = self._pill_rect()
            _fill_round(p, pill, 17, _col(accent, 23 if status.is_ready else 20))
            _stroke_round(p, pill, 17, _col(accent, 85 if status.is_ready else 72), 1.05)
            pulse = 0.78 + 0.22 * math.sin(now * 2.6)
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_col(accent, int(255 * pulse)))
            p.drawEllipse(QPointF(pill.x() + 15 + 3.8, pill.y() + 13.2 + 3.8), 3.8, 3.8)
            _text(p, pill.x() + 29, pill.y() + 9.2, label, F_LOCALE, _mix(accent, TEXT, 0.22))

        self._draw_window_button(p, MIN_RECT, False, self._min_hover)
        self._draw_window_button(p, CLOSE_RECT, True, self._close_hover)

    def _draw_pure_button(self, p: QPainter) -> None:
        r = PURE_RECT
        hover = self._pure_hover
        accent = GL_A if self._cards_hidden else GL_B
        top = _mix((24, 31, 51), (36, 52, 58), 0.35 + hover * 0.45)
        bottom = _mix((16, 23, 40), (24, 36, 44), 0.25 + hover * 0.4)
        _fill_round(p, r, 18, _grad(r, top, bottom, 90))
        _stroke_round(p, r, 18, _col(accent, int(95 + hover * 155)), 1.15 + hover * 0.8)
        cx, cy = r.center().x(), r.center().y() + 0.5
        glyph = _col(_mix(accent, TEXT, 0.2 + hover * 0.45))
        pen = QPen(glyph, 1.6)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(pen)
        p.setBrush(Qt.BrushStyle.NoBrush)
        p.drawArc(QRectF(cx - 8, cy - 5.5, 16, 11), 20 * 16, 140 * 16)
        p.drawArc(QRectF(cx - 8, cy - 5.5, 16, 11), 200 * 16, 140 * 16)
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(glyph)
        p.drawEllipse(QPointF(cx, cy), 2.2, 2.2)
        if self._cards_hidden:
            p.setPen(pen)
            p.drawLine(QPointF(cx - 9, cy + 7.5), QPointF(cx + 9, cy - 7.5))
        _hover_fx(p, r, 18, accent, hover)

    def _draw_gacha_button(self, p: QPainter) -> None:
        r = self._gacha_rect()
        hover = self._gacha_hover
        top = _mix((24, 31, 51), (54, 47, 50), 0.35 + hover * 0.4)
        bottom = _mix((16, 23, 40), (39, 37, 48), 0.25 + hover * 0.4)
        _fill_round(p, r, 18, _grad(r, top, bottom, 90))
        _stroke_round(p, r, 18, _col(CN_B, int(92 + hover * 155)), 1.05 + hover * 0.8)
        cx, cy = r.x() + 20, r.center().y() + 1
        star = QPainterPath()
        points = [
            (cx, cy - 7), (cx + 2.2, cy - 2.2), (cx + 7, cy), (cx + 2.2, cy + 2.2),
            (cx, cy + 7), (cx - 2.2, cy + 2.2), (cx - 7, cy), (cx - 2.2, cy - 2.2),
        ]
        star.moveTo(*points[0])
        for pt in points[1:]:
            star.lineTo(*pt)
        star.closeSubpath()
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_col(_mix(CN_B, TEXT, hover * 0.35)))
        p.drawPath(star)
        _text(p, r.x() + 35, r.y() + 8.2, "抽卡档案", F_SMALL_BUTTON, _mix(CN_B, TEXT, hover * 0.85))
        _hover_fx(p, r, 18, CN_B, hover)

    def _draw_toolbox_button(self, p: QPainter) -> None:
        r = self._toolbox_rect()
        hover = self._toolbox_hover
        accent = SUCCESS
        top = _mix((24, 31, 51), (34, 52, 50), 0.35 + hover * 0.45)
        bottom = _mix((16, 23, 40), (24, 39, 40), 0.25 + hover * 0.4)
        _fill_round(p, r, 18, _grad(r, top, bottom, 90))
        _stroke_round(p, r, 18, _col(accent, int(86 + hover * 155)), 1.05 + hover * 0.8)
        cx, cy = r.x() + 20, r.center().y() + 0.5
        glyph = _col(_mix(accent, TEXT, hover * 0.4))
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(glyph)
        for dx in (-5.2, 1.2):
            for dy in (-5.2, 1.2):
                p.drawRoundedRect(QRectF(cx + dx, cy + dy, 4.0, 4.0), 1.2, 1.2)
        _text(p, r.x() + 34, r.y() + 8.2, "工具箱", F_SMALL_BUTTON, _mix(accent, TEXT, hover * 0.85))
        _hover_fx(p, r, 18, accent, hover)

    def _draw_cleanup_button(self, p: QPainter) -> None:
        r = self._cleanup_rect()
        hover = self._cleanup_hover
        accent = AMBER
        top = _mix((24, 31, 51), (54, 44, 40), 0.35 + hover * 0.45)
        bottom = _mix((16, 23, 40), (38, 31, 34), 0.25 + hover * 0.4)
        _fill_round(p, r, 18, _grad(r, top, bottom, 90))
        _stroke_round(p, r, 18, _col(accent, int(86 + hover * 155)), 1.05 + hover * 0.8)
        cx, cy = r.x() + 19, r.center().y() + 1
        glyph = _col(_mix(accent, TEXT, hover * 0.4))
        pen = QPen(glyph, 1.45)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        p.setPen(pen)
        lines = [
            (-5.2, -2.6, 5.2, -2.6), (-2.2, -2.6, -1.9, -5.3), (2.2, -2.6, 1.9, -5.3),
            (-1.9, -5.3, 1.9, -5.3), (-4, -2.6, -3.4, 5.4), (4, -2.6, 3.4, 5.4),
            (-3.4, 5.4, 3.4, 5.4), (-1.5, -0.2, -1.5, 3), (1.5, -0.2, 1.5, 3),
        ]
        for x1, y1, x2, y2 in lines:
            p.drawLine(QPointF(cx + x1, cy + y1), QPointF(cx + x2, cy + y2))
        _text(p, r.x() + 34, r.y() + 8.2, "清理资源", F_SMALL_BUTTON, _mix(accent, TEXT, hover * 0.85))
        _hover_fx(p, r, 18, accent, hover)

    def _draw_settings_button(self, p: QPainter) -> None:
        r = self._settings_rect()
        hover = self._settings_hover
        accent = (157, 184, 235)
        top = _mix((24, 31, 51), (37, 48, 70), 0.35 + hover * 0.45)
        bottom = _mix((16, 23, 40), (25, 35, 54), 0.25 + hover * 0.4)
        _fill_round(p, r, 18, _grad(r, top, bottom, 90))
        _stroke_round(p, r, 18, _col(accent, int(84 + hover * 155)), 1.05 + hover * 0.8)
        cx, cy = r.x() + 19, r.center().y() + 0.5
        pen = QPen(_col(_mix(accent, TEXT, hover * 0.4)), 1.45)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(pen)
        p.setBrush(Qt.BrushStyle.NoBrush)
        p.drawEllipse(QPointF(cx, cy), 4.7, 4.7)
        for i in range(8):
            a = i * math.pi / 4.0
            p.drawLine(QPointF(cx + math.cos(a) * 5.0, cy + math.sin(a) * 5.0),
                       QPointF(cx + math.cos(a) * 7.0, cy + math.sin(a) * 7.0))
        _text(p, r.x() + 34, r.y() + 8.2, "设置", F_SMALL_BUTTON, _mix(accent, TEXT, hover * 0.85))
        _hover_fx(p, r, 18, accent, hover)

    def _draw_window_button(self, p: QPainter, rect: QRectF, close: bool, hover: float) -> None:
        if hover > 0.01:
            base = DANGER if close else (42, 52, 76)
            _fill_round(p, rect, 11, _col(base, int(hover * (225 if close else 205))))
        glyph = _mix(MUTED, TEXT if (close and hover > 0.5) else TEXT, hover * 0.92)
        if close and hover > 0.5:
            glyph = TEXT
        pen = QPen(_col(glyph), 1.55)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(pen)
        cx, cy = rect.center().x(), rect.center().y()
        if close:
            p.drawLine(QPointF(cx - 5.2, cy - 5.2), QPointF(cx + 5.2, cy + 5.2))
            p.drawLine(QPointF(cx + 5.2, cy - 5.2), QPointF(cx - 5.2, cy + 5.2))
        else:
            p.drawLine(QPointF(cx - 5.4, cy + 0.5), QPointF(cx + 5.4, cy + 0.5))
        _hover_fx(p, rect, 11, DANGER if close else GL_B, hover)

    # ------------------------------------------------------------------ 实时账号条
    def _draw_home_account_strip(self, p: QPainter, now: float) -> None:
        rect = HOME_ACCOUNT_RECT
        a1, a2 = self._accent(self._selected)
        snapshot = self._account_snapshots.get(self._selected)
        error = self._account_errors.get(self._selected, "")
        busy_here = self._account_busy and self._account_busy_region is self._selected
        _fill_round(p, rect, 22, _grad(rect,
            _mix((23, 31, 51), a1, 0.055 if snapshot else 0.025),
            _mix((15, 23, 41), a2, 0.04), 95))
        p.save()
        p.setClipPath(_round_path(rect, 22))
        _glow(p, rect.x() + 74, rect.y() + 62, 180, a1, 34 if snapshot else 14)
        _glow(p, rect.right() - 295, rect.y() + 118, 220, a2, 17 if snapshot else 7)
        p.restore()
        _stroke_round(p, rect, 22, _grad(rect, a1, (38, 49, 75), 10, 126 if snapshot else 67, 255), 1.15)

        cy = rect.y() + 58
        if snapshot is None:
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_col(a1, 230))
            p.drawEllipse(QPointF(rect.x() + 29, cy), 4, 4)
            _text(p, rect.x() + 44, rect.y() + 20, "实时账号 · " + display_name(self._selected), F_STATUS_TITLE, TEXT)
            detail = (
                "打开并登录" + display_name(self._selected) + "官方启动器并进入首页，账号数据会自动显示在这里。"
                if not error else "暂未取得实时数据：" + error + "  可在官方启动器首页加载后点右侧刷新。"
            )
            _text(p, rect.x() + 44, rect.y() + 50, detail, F_STATUS_DETAIL, TEXT_SOFT)
            foot = "正在连接官方 SDK 接口…" if busy_here else (
                "自动刷新周期：每 5 分钟 · 仅只读本机官方启动器会话"
            )
            _text(p, rect.x() + 44, rect.y() + 73, foot, F_INDICATOR, MUTED)
            self._draw_home_refresh_button(p, a1)
            return

        d = snapshot.data
        now_ms = int(time.time() * 1000)
        energy = d.predicted_energy(now_ms)
        cx = rect.x() + 39
        circle = _rect(cx - 25, cy - 25, 50, 50)
        _fill_round(p, circle, 25, _grad(circle, _mix(a1, (25, 36, 56), 0.42), (20, 29, 48), 60))
        _stroke_round(p, circle, 25, _col(a1, 205), 1.6)
        initial = (d.name or "?")[:1].upper()
        _text_center(p, _rect(cx - 24, cy - 23, 48, 47), initial, F_BRAND, TEXT)
        _text(p, rect.x() + 78, rect.y() + 13, d.name, F_BRAND, TEXT)
        _text(p, rect.x() + 79, rect.y() + 50, "联觉等级 {}  ·  索拉等级 {}".format(d.level, d.world_level), F_LOCALE, _mix(a1, TEXT, 0.15))
        _text(p, rect.x() + 79, rect.y() + 75, "特征码 " + str(d.player_id), F_STATUS_DETAIL, TEXT_SOFT)
        p.setPen(QPen(QColor(54, 91, 112, 144), 1))
        p.drawLine(QPointF(rect.x() + 286, rect.y() + 21), QPointF(rect.x() + 286, rect.bottom() - 21))

        start_x = rect.x() + 302
        col_w = (rect.width() - 396) / 4.0
        self._draw_home_metric(p, start_x, rect.y() + 16, "energy", "结晶波片", format(energy, ","),
                               "/ " + format(d.max_energy, ","),
                               "波片已回满" if energy >= d.max_energy else (
                                   _format_duration(d.energy_recover_time - now_ms) + "后回满"
                                   if d.energy_recover_time > now_ms else "每 6 分钟恢复 1 点"),
                               a1, 0)
        self._draw_home_metric(p, start_x + col_w, rect.y() + 16, "stored", "结晶波频", format(d.store_energy, ","),
                               "/ " + format(d.max_store_energy, ","), "溢出波片存储", (129, 224, 137), 1)
        self._draw_home_metric(p, start_x + col_w * 2, rect.y() + 16, "liveness", "活跃度", format(d.liveness, ","),
                               "/ " + format(d.liveness_max, ","),
                               "今日活跃度已满" if d.liveness >= d.liveness_max else "每日活跃任务", (255, 211, 142), 2)
        self._draw_home_metric(p, start_x + col_w * 3, rect.y() + 16, "battlepass",
                               "先遣电台 · Lv." + str(d.battle_pass.level), format(d.battle_pass.week_exp, ","),
                               "/ " + format(d.battle_pass.week_max_exp, ","), "本周经验", (244, 200, 143), 3)

        if busy_here:
            status, status_color = "● 正在向官方接口刷新实时数据…", a1
        elif error:
            status, status_color = "● 缓存快照 · 实时刷新失败：" + error, AMBER
        elif snapshot.is_live:
            last = self._account_last_attempt.get(self._selected)
            next_sec = 300 - (time.time() - last) if last else 300.0
            status = "● 实时数据 · {} 更新 · 每 5 分钟自动刷新（下次约 {}）".format(snapshot.refreshed_at, _format_countdown(next_sec))
            status_color = (118, 224, 188)
        else:
            status, status_color = "● 官方启动器缓存快照 · 等待实时刷新（每 5 分钟自动重试）", AMBER
        status = _elide(p, status, F_BADGE, rect.width() - 422)
        _text(p, start_x + 2, rect.y() + 86, status, F_BADGE, status_color)
        self._draw_home_refresh_button(p, a1)

    def _draw_home_metric(
        self, p: QPainter, x: float, y: float, icon: str, label: str,
        main: str, max_value: str, sub: str, accent: RGB, index: int,
    ) -> None:
        icon_rect = _rect(x, y + 17, 40, 40)
        pix = self._metric_icons.get(icon)
        if pix is not None:
            p.drawPixmap(icon_rect.toRect(), pix)
        else:
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_col(accent, 220))
            p.drawEllipse(QPointF(x + 20, y + 37), 16, 16)
        _text(p, x + 47, y + 2, label, F_LOCALE, _mix(accent, TEXT, 0.18))
        _text(p, x + 46, y + 23, main, F_STAT_VALUE, _mix(accent, TEXT, 0.24) if index == 0 else TEXT)
        p.setFont(F_STAT_VALUE)
        mw = QFontMetrics(F_STAT_VALUE).horizontalAdvance(main)
        _text(p, x + 51 + mw, y + 31, max_value, F_INDICATOR, MUTED)
        _text(p, x + 47, y + 53, sub, F_INDICATOR, TEXT_SOFT)

    def _draw_home_refresh_button(self, p: QPainter, accent: RGB) -> None:
        r = HOME_REFRESH_RECT
        hover = self._account_refresh_hover_anim
        _fill_round(p, r, 23, _grad(r, _mix((24, 34, 54), accent, 0.12 + hover * 0.19), (17, 27, 44), 90))
        _stroke_round(p, r, 23,
                      _col(_mix(accent, TEXT, hover * 0.4), 70 if self._account_busy else int(122 + hover * 130)),
                      1.15 + hover * 0.8)
        cx, cy = r.center().x(), r.center().y()
        pen = QPen(_col(_mix(accent, TEXT, 0.24 + hover * 0.25)), 1.9)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(pen)
        p.setBrush(Qt.BrushStyle.NoBrush)
        if self._account_busy:
            angle = (self._now * 260.0) % 360.0
            p.drawArc(QRectF(cx - 9, cy - 9, 18, 18), int(angle * 16), int(235 * 16))
        else:
            p.drawArc(QRectF(cx - 9, cy - 9, 18, 18), 42 * 16, 285 * 16)
            a = math.radians(42)
            px, py = cx + 9 * math.cos(a), cy + 9 * math.sin(a)
            p.drawLine(QPointF(px - 5.5, py - 0.8), QPointF(px, py + 0.2))
            p.drawLine(QPointF(px, py + 0.2), QPointF(px + 0.6, py - 5.4))
        _text_center(p, _rect(r.x() - 2, r.bottom() + 2, r.width() + 4, 17),
                     "刷新中" if self._account_busy else "刷新", F_BADGE,
                     _mix(MUTED, TEXT, hover * 0.6))
        _hover_fx(p, r, 23, accent, hover)

    # ------------------------------------------------------------------ 服务器卡片
    def _draw_card(self, p: QPainter, region: Region, rect: QRectF, now: float) -> None:
        idx = self._index(region)
        active = self._status is not None and self._status.is_ready and self._active_region() is region
        selected = self._selected is region
        hover = self._hover_anim[idx]
        sel = self._select_anim[idx]
        a1, a2 = self._accent(region)
        info = self._status.for_region(region) if self._status and self._status.regions else None

        top = _mix((23, 30, 49), (32, 41, 65), hover * 0.64)
        bottom = _mix((15, 21, 36), (19, 27, 46), hover * 0.52)
        top = _mix(top, a1, 0.035 + sel * 0.035 + (0.018 if active else 0))
        bottom = _mix(bottom, a2, 0.022 + sel * 0.024)
        path = _round_path(rect, 25)
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_grad(rect, top, bottom, 90))
        p.drawPath(path)

        p.save()
        p.setClipPath(path)
        right_glow = int(14 + hover * 11 + sel * 32 + (20 if active else 0) + 6 * math.sin(now * 1.8 + idx))
        _glow(p, rect.right() - 100, rect.top() + 150, 185, a1, right_glow)
        _glow(p, rect.right() - 136, rect.top() + 80, 130, a2, int(sel * 22 + (15 if active else 0) + hover * 5))
        sheen = _rect(rect.x() + 24, rect.y() + 1, rect.width() - 48, 2)
        sg = QLinearGradient(sheen.left(), 0, sheen.right(), 0)
        sheen_alpha = int(65 * (0.25 + sel * 0.5 + (0.3 if active else 0)))
        sg.setColorAt(0.0, _col(a1, 0))
        sg.setColorAt(0.5, _col(a1, sheen_alpha))
        sg.setColorAt(1.0, _col(a1, 0))
        p.fillRect(sheen, sg)
        self._draw_emblem(p, rect.right() - 98, rect.top() + 176, a1, a2, active, selected, hover)
        p.restore()

        locale = "CN   /   官方服务器" if region is Region.CHINA else "GLOBAL   /   海外官方服务器"
        title = display_name(region)
        sub = "国服官方启动器  ·  中国大陆区" if region is Region.CHINA else "国际服官方启动器  ·  海外区"
        _text(p, rect.x() + 30, rect.top() + 26, locale, F_LOCALE, _mix(a1, TEXT, 0.12 if selected else 0.28))
        _text(p, rect.x() + 29, rect.top() + 52, title, F_CARD_TITLE, TEXT)
        _text(p, rect.x() + 30, rect.top() + 126, sub, F_CARD_SUB, TEXT_SOFT)

        self._draw_badge(p, rect, active, selected, a1, a2)
        self._draw_redeem_pill(p, region, a1)

        divider = _rect(rect.x() + 30, rect.top() + 170, rect.width() - 60, 1)
        p.fillRect(divider, _grad(divider, (91, 117, 158), (91, 117, 158), 0, 72, 14))

        version = (getattr(info, "game_version", "") or "--") if info else "--"
        tier = self._get_launch_tier(region).upper() if info else "--"
        size = _format_size(getattr(info, "game_bytes", 0) or 0) if info else "--"
        stat_y = rect.top() + 182
        self._draw_stat(p, rect.x() + 30, stat_y, "游戏版本", version, a1, selected)
        self._draw_stat(p, rect.x() + rect.width() * 0.326, stat_y, "画质资源", tier, a1, selected)
        self._draw_stat(p, rect.x() + rect.width() * 0.574, stat_y, "占用空间", size, a1, selected)
        self._draw_integrity_summary(p, rect, region, a1)
        self._draw_indicator(p, rect, active, selected, a1)
        self._draw_launch_tier_selector(p, region, rect, info, a1, a2)

        if active:
            p.setBrush(Qt.BrushStyle.NoBrush)
            p.setPen(QPen(_col(a1, 20), 9))
            p.drawPath(path)
            p.setPen(QPen(_col(a1, 35), 4.8))
            p.drawPath(path)
            p.setPen(QPen(_grad(rect, _mix(a1, TEXT, 0.08), _mix(a2, TEXT, 0.06), 24), 2.15))
            p.drawPath(path)
        elif selected:
            p.setBrush(Qt.BrushStyle.NoBrush)
            p.setPen(QPen(_col(a1, 15), 6))
            p.drawPath(path)
            p.setPen(QPen(_grad(rect, a1, a2, 24, 238, 225), 1.9))
            p.drawPath(path)
        else:
            p.setBrush(Qt.BrushStyle.NoBrush)
            p.setPen(QPen(_col(_mix((38, 48, 72), a1, hover * 0.85)), 1.15 + hover * 1.15))
            p.drawPath(path)
        if hover > 0.01:
            p.setBrush(Qt.BrushStyle.NoBrush)
            p.setPen(QPen(_col(a1, int(hover * 46)), 8))
            p.drawPath(path)

    def _draw_emblem(self, p: QPainter, cx: float, cy: float, a1: RGB, a2: RGB,
                     active: bool, selected: bool, hover: float) -> None:
        energy = 1.0 if active else (0.88 if selected else 0.52 + hover * 0.25)
        p.setBrush(Qt.BrushStyle.NoBrush)
        p.setPen(QPen(_col(a1, int(55 + 60 * energy)), 1.15))
        p.drawEllipse(QPointF(cx, cy), 70, 70)
        p.setPen(QPen(_col(a2, int(30 + 38 * energy)), 1.0))
        p.drawEllipse(QPointF(cx, cy), 57, 57)
        arc_pen = QPen(_col(_mix(a1, a2, 0.3), int(150 + 95 * energy)), 5.0)
        arc_pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(arc_pen)
        p.drawArc(QRectF(cx - 44, cy - 44, 88, 88), 130 * 16, 224 * 16)
        inner = QPen(_col(a2, int(112 + 110 * energy)), 2.8)
        inner.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(inner)
        p.drawArc(QRectF(cx - 27, cy - 27, 54, 54), -71 * 16, 135 * 16)
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_col(_mix(a2, TEXT, 0.22), int(160 + 85 * energy)))
        p.drawEllipse(QPointF(cx, cy), 4.3, 4.3)
        p.setBrush(_col(_mix(a2, TEXT, 0.2), int(130 + 110 * energy)))
        p.drawEllipse(QPointF(cx + 64.1, cy - 31.9), 3.1, 3.1)
        p.setBrush(_col(a1, int(100 + 105 * energy)))
        p.drawEllipse(QPointF(cx - 65.5, cy + 35), 2, 2)
        spark = QPen(_col(_mix(a2, TEXT, 0.3), int(190 * energy + 40)), 1.2)
        spark.setCapStyle(Qt.PenCapStyle.RoundCap)
        p.setPen(spark)
        p.drawLine(QPointF(cx + 46, cy - 59), QPointF(cx + 46, cy - 49))
        p.drawLine(QPointF(cx + 41, cy - 54), QPointF(cx + 51, cy - 54))

    def _draw_badge(self, p: QPainter, rect: QRectF, active: bool, selected: bool, a1: RGB, a2: RGB) -> None:
        if not active and not selected:
            return
        label = "当前生效" if active else "已选择"
        p.setFont(F_BADGE)
        text_w = QFontMetrics(F_BADGE).horizontalAdvance(label)
        dot_allowance = 16 if active else 0
        w = text_w + 26 + dot_allowance
        badge = _rect(rect.right() - 25 - w, rect.top() + 24, w, 29)
        if active:
            _fill_round(p, badge, 14.5, _grad(badge, a1, a2, 12))
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(QColor(218, 14, 21, 35))
            p.drawEllipse(QPointF(badge.x() + 17, badge.y() + 14.5), 3.75, 3.75)
            _text(p, badge.x() + 27 + dot_allowance - 4, badge.y() + 7.1, label, F_BADGE, (19, 23, 36))
        else:
            _fill_round(p, badge, 14.5, _col(a1, 28))
            _stroke_round(p, badge, 14.5, _col(a1, 135), 1.0)
            _text(p, badge.x() + 13, badge.y() + 7.1, label, F_BADGE, _mix(a1, TEXT, 0.25))

    def _draw_redeem_pill(self, p: QPainter, region: Region, accent: RGB) -> None:
        entry = self._redeems.get(region)
        if entry is None:
            return
        r = self._redeem_rect(region)
        idx = self._index(region)
        hover = self._hover_redeem == idx
        copied = self._copied_redeem == idx and self._now < self._copied_redeem_until
        pill_accent = SUCCESS if copied else (AMBER if entry.expired else accent)
        top = _mix((22, 29, 47), (38, 46, 66), 0.65 if hover else 0.28)
        bottom = _mix((14, 20, 34), (25, 31, 48), 0.55 if hover else 0.2)
        _fill_round(p, r, 12, _grad(r, top, bottom, 90))
        _stroke_round(p, r, 12, _col(pill_accent, 235 if hover else 105), 1.0 + (0.9 if hover else 0.0))
        label = ("已复制 " if copied else "兑换码 ") + entry.code
        sub = "已复制到剪贴板 · 游戏内粘贴兑换" if copied else entry.expires_text
        _text(p, r.x() + 11, r.y() + 5.5, label, F_CODE, _mix(pill_accent, TEXT, 0.85 if hover else 0.55))
        _text(p, r.x() + 11, r.y() + 23.5, sub, F_CODE_EXPIRY, AMBER if entry.expired else TEXT_SOFT)
        ix, iy = r.right() - 19, r.y() + 13
        pen = QPen(_col(pill_accent, 235 if hover else 165), 1.3)
        p.setPen(pen)
        p.setBrush(Qt.BrushStyle.NoBrush)
        p.drawRect(QRectF(ix - 5.5, iy - 5.5, 8, 8))
        p.drawRect(QRectF(ix - 2.5, iy - 2.5, 8, 8))
        if hover:
            _hover_fx(p, r, 12, pill_accent, 1.0)

    @staticmethod
    def _draw_stat(p: QPainter, x: float, y: float, label: str, value: str, accent: RGB, selected: bool) -> None:
        _text(p, x, y, label, F_STAT_LABEL, MUTED)
        _text(p, x, y + 20, value, F_STAT_VALUE, _mix(TEXT, accent, 0.12 if selected else 0.02))

    @staticmethod
    def _integrity_state(report: TierReport | None) -> str:
        if report is None:
            return "校验中"
        if not report.checked:
            return "未校验" if not report.error else "校验失败"
        if report.complete:
            return "✓完整"
        parts = []
        if report.missing:
            parts.append("缺{}项".format(report.missing))
        if report.size_mismatch:
            parts.append("大小不符{}项".format(report.size_mismatch))
        if report.md5_mismatch:
            parts.append("MD5不符{}项".format(report.md5_mismatch))
        return " / ".join(parts) if parts else "不完整"

    def _draw_integrity_summary(self, p: QPainter, rect: QRectF, region: Region, accent: RGB) -> None:
        parts = [
            tier.upper() + " " + self._integrity_state(self._integrity.get((region, tier)))
            for tier in TIER_NAMES
        ]
        _text(p, rect.x() + 30, rect.top() + 238, "资源校验  ·  " + "    ".join(parts),
              F_INDICATOR, _mix(accent, TEXT_SOFT, 0.45))

    def _draw_indicator(self, p: QPainter, rect: QRectF, active: bool, selected: bool, accent: RGB) -> None:
        cx, cy = rect.x() + 35, rect.top() + 284
        if active and selected:
            label, color = "当前生效  ·  已选择", _mix(accent, TEXT, 0.18)
        elif active:
            label, color = "当前生效  ·  未选择", _mix(accent, TEXT_SOFT, 0.35)
        elif selected:
            label, color = "已选择  ·  启动时自动切换到此版本", TEXT_SOFT
        else:
            label, color = "点击选择此版本", MUTED
        p.setBrush(Qt.BrushStyle.NoBrush)
        p.setPen(QPen(_col(accent if active else FAINT), 1.3))
        p.drawEllipse(QPointF(cx, cy), 4.3, 4.3)
        if selected:
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_col(accent))
            p.drawEllipse(QPointF(cx, cy), 4.6, 4.6)
            tick = QPen(QColor(215, 12, 18, 30), 1.35)
            tick.setCapStyle(Qt.PenCapStyle.RoundCap)
            p.setPen(tick)
            p.drawLine(QPointF(cx - 2.1, cy + 0.05), QPointF(cx - 0.45, cy + 1.7))
            p.drawLine(QPointF(cx - 0.45, cy + 1.7), QPointF(cx + 2.4, cy - 1.5))
        _text(p, rect.x() + 49, cy - 9.2, label, F_INDICATOR, color)

    def _draw_launch_tier_selector(
        self, p: QPainter, region: Region, rect: QRectF, info: RegionSnapshotInfo | None, a1: RGB, a2: RGB,
    ) -> None:
        if info is None:
            return
        rects = self._tier_rects(region)
        offset = self._index(region) * 3
        chosen = self._get_launch_tier(region)
        _text(p, rects[0].x() - 57, rects[0].y() + 5.4, "启动档位", F_BADGE, MUTED)
        for i, r in enumerate(rects):
            tier = TIER_NAMES[i]
            available = self._tier_available(region, tier)
            report = self._integrity.get((region, tier))
            incomplete = report is not None and report.checked and not report.complete
            selected = available and chosen == tier
            hover = self._tier_hover[offset + i]
            if selected:
                _fill_round(p, r, 9, _grad(r, _mix(a1, TEXT, 0.08 + hover * 0.12),
                                           _mix(a2, TEXT, 0.04 + hover * 0.08), 12))
                _text_center(p, _rect(r.x(), r.y(), r.width() - 15, r.height()), tier.upper(), F_BADGE, (13, 22, 35))
                tx, ty = r.right() - 10.5, r.center().y()
                for pen in (QPen(QColor(150, 10, 18, 30), 3.4), QPen(_col(SUCCESS), 1.9)):
                    pen.setCapStyle(Qt.PenCapStyle.RoundCap)
                    p.setPen(pen)
                    p.drawLine(QPointF(tx - 2.6, ty + 0.1), QPointF(tx - 0.8, ty + 1.9))
                    p.drawLine(QPointF(tx - 0.8, ty + 1.9), QPointF(tx + 2.7, ty - 2.1))
            elif available:
                c = _mix((22, 31, 51), a1, 0.10 + hover * 0.24)
                _fill_round(p, r, 9, _col(c, int(210 + hover * 45)))
                _stroke_round(p, r, 9, _col(a1, int(105 + hover * 150)), 1.0 + hover * 0.8)
                _text_center(p, r, tier.upper(), F_BADGE, _mix(a1, TEXT, 0.2 + hover * 0.65))
            else:
                c = _mix((18, 25, 42), (40, 36, 42), hover * 0.6)
                _fill_round(p, r, 9, _col(c))
                border = _col(AMBER, int(120 + hover * 135)) if incomplete else _col(_mix((48, 59, 83), AMBER, hover * 0.65))
                _stroke_round(p, r, 9, border, 1.0 + hover * 0.8)
                _text_center(p, r, tier.upper(), F_BADGE,
                             _mix((150, 166, 190), TEXT, hover) if hover > 0.1 else (83, 99, 127))
                if incomplete:
                    _text(p, r.right() - 10, r.y() + 4.5, "!", F_BADGE, AMBER)
            _hover_fx(p, r, 9, a1 if available else (AMBER if incomplete else GL_B), hover)

    # ------------------------------------------------------------------ 底部区域
    def _draw_status_panel(self, p: QPainter, pres: Presentation, now: float) -> None:
        rect = STATUS_RECT
        _fill_round(p, rect, 20, _grad(rect, (19, 27, 46), (13, 20, 36), 90))
        _stroke_round(p, rect, 20, QColor(38, 49, 75), 1.1)
        cx, cy = rect.x() + 30, rect.y() + 29
        if pres.pulse:
            wave = (now * 1.1) % 1.0
            p.setBrush(Qt.BrushStyle.NoBrush)
            p.setPen(QPen(_col(pres.accent, int(90 * (1 - wave))), 1.3))
            p.drawEllipse(QPointF(cx, cy), 7 + wave * 9, 7 + wave * 9)
        _glow(p, cx, cy, 21, pres.accent, 78 if pres.pulse else 48)
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(_col(pres.accent))
        p.drawEllipse(QPointF(cx, cy), 4.3, 4.3)
        text_x = rect.x() + 51
        _text(p, text_x, rect.y() + 13, pres.status_title, F_STATUS_TITLE, TEXT)
        detail = _elide(p, pres.status_detail or "", F_STATUS_DETAIL, rect.width() - 51 - 14)
        _text(p, text_x, rect.y() + 40, detail, F_STATUS_DETAIL, TEXT_SOFT)

    def _draw_primary_button(self, p: QPainter, pres: Presentation, now: float) -> None:
        rect = PRIMARY_RECT
        enabled = pres.enabled and not self._busy
        hover = self._button_hover if enabled else 0.0
        press = self._button_press if self._press_button else 0.0
        if enabled:
            _glow(p, rect.center().x(), rect.center().y() + 8, 218, pres.accent,
                  45 + hover * 65 + 7 * math.sin(now * 2.0))
        draw_rect = _rect(rect.x(), rect.y() - hover * 1.5 + press * 3.0, rect.width(), rect.height())
        path = _round_path(draw_rect, 19)
        if enabled:
            c1 = _mix(pres.button_a, TEXT, hover * 0.28)
            c2 = _mix(pres.button_b, TEXT, hover * 0.20)
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_grad(draw_rect, c1, c2, 12))
            p.drawPath(path)
            p.save()
            p.setClipPath(path)
            gloss = _rect(draw_rect.x(), draw_rect.y(), draw_rect.width(), draw_rect.height() * 0.52)
            p.fillRect(gloss, _grad(gloss, TEXT, TEXT, 90, 52 + int(hover * 36), 0))
            p.restore()
            if hover > 0.01:
                _stroke_round(p, draw_rect, 19, _col(TEXT, int(hover * 155)), 1.5)
            _text_center(p, draw_rect, pres.button_text, F_BUTTON, (15, 22, 36))
            _hover_fx(p, draw_rect, 19, pres.accent, hover)
        else:
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_grad(draw_rect, (25, 33, 53), (18, 25, 42), 90))
            p.drawPath(path)
            _stroke_round(p, draw_rect, 19, QColor(43, 55, 81), 1.1)
            _text_center(p, draw_rect, pres.button_text, F_BUTTON, (113, 127, 153))
        tier = self._get_launch_tier(self._selected) if self._status else "uhd"
        hint = "直启 -krqlv=" + tier + "  ·  左起：预下载 / 启动器（绿勾=已备齐）"
        _text_center(p, _rect(BASE_W - 500, rect.bottom() + 8, 456, 20), hint, F_FOOTER, MUTED)

    def _draw_predownload_button(self, p: QPainter, pres: Presentation, now: float) -> None:
        if not self._predownload_visible:
            return
        enabled = pres.predownload_enabled and not self._busy
        hover = self._predownload_hover if enabled else 0.0
        press = self._predownload_press if self._press_predownload else 0.0
        r = PREDownload_RECT
        cx, cy = r.center().x(), r.center().y() - hover * 1.2 + press * 2.8
        radius = 27.0 + hover * 1.8
        _glow(p, cx, cy, radius + 18, pres.accent, 34 + hover * 52)
        top = _mix((24, 32, 53), pres.button_a, 0.18 + hover * 0.26)
        bottom = _mix((17, 24, 42), pres.button_b, 0.12 + hover * 0.18)
        circle = _rect(cx - radius, cy - radius, radius * 2, radius * 2)
        _fill_round(p, circle, radius, _grad(circle, top, bottom, 90))
        _stroke_round(p, circle, radius,
                      _col(_mix(pres.button_a, TEXT, hover * 0.35), int(150 + hover * 105)), 1.4 + hover * 0.8)
        icon_color = _mix(pres.button_a, TEXT, 0.5 + hover * 0.25) if enabled else (104, 119, 146)
        pen = QPen(_col(icon_color), 2.6)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        p.setPen(pen)
        p.drawLine(QPointF(cx, cy - 12), QPointF(cx, cy + 4))
        p.drawLine(QPointF(cx - 8, cy - 4), QPointF(cx, cy + 4))
        p.drawLine(QPointF(cx + 8, cy - 4), QPointF(cx, cy + 4))
        pen.setWidthF(2.2)
        p.setPen(pen)
        p.drawLine(QPointF(cx - 10, cy + 11), QPointF(cx + 10, cy + 11))
        if self._predownload_complete:
            bx, by, br = cx + 19, cy + 18, 10
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(_col(SUCCESS))
            p.drawEllipse(QPointF(bx, by), br, br)
            p.setPen(QPen(QColor(18, 24, 40), 1.6))
            p.drawEllipse(QPointF(bx, by), br, br)
            tick = QPen(TEXT, 2.4)
            tick.setCapStyle(Qt.PenCapStyle.RoundCap)
            p.setPen(tick)
            p.drawLine(QPointF(bx - 4.5, by), QPointF(bx - 1, by + 3.6))
            p.drawLine(QPointF(bx - 1, by + 3.6), QPointF(bx + 5, by - 3.6))
        _hover_fx(p, circle, radius, pres.accent, hover)

    def _draw_launcher_button(self, p: QPainter) -> None:
        r = LAUNCHER_RECT
        hover = self._launcher_hover
        running = self._status is not None and self._status.launcher_running
        accent = DANGER if running else SUCCESS
        top = _mix((24, 31, 51), (70, 42, 50) if running else (36, 58, 50), 0.35 + hover * 0.45)
        bottom = _mix((16, 23, 40), (48, 30, 38) if running else (24, 40, 36), 0.25 + hover * 0.4)
        _fill_round(p, r, r.height() / 2, _grad(r, top, bottom, 90))
        _stroke_round(p, r, r.height() / 2, _col(accent, int(92 + hover * 158)), 1.05 + hover * 0.85)
        cx, cy = r.x() + 23, r.center().y() + 1
        glyph = _col(_mix(accent, TEXT, hover * 0.35))
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(glyph)
        if running:
            p.drawRect(QRectF(cx - 5.5, cy - 5.5, 11, 11))
        else:
            poly = [QPointF(cx - 5, cy - 6.5), QPointF(cx - 5, cy + 6.5), QPointF(cx + 6.5, cy)]
            p.drawPolygon(poly)
        _text(p, r.x() + 42, r.y() + 17.2, "关闭启动器" if running else "启动启动器",
              F_SMALL_BUTTON, _mix(accent, TEXT, hover * 0.75))
        _hover_fx(p, r, r.height() / 2, accent, hover)

    def _draw_footer(self, p: QPainter) -> None:
        dot_color = SUCCESS if self._update_badge else AMBER
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(QColor(*dot_color, 220 if self._update_badge else 156))
        p.drawEllipse(QPointF(47.5, 738.5), 2.5, 2.5)
        showing_notice = bool(self._notice) and self._now < self._notice_until
        hint = getattr(self, "_hover_hint", "")
        if showing_notice:
            footer = self._notice
        elif hint:
            footer = hint
        else:
            footer = self._update_hint or "启动即自动核对官方版本  ·  更新由本软件完成"
        footer = _elide(p, footer, F_FOOTER, 900)
        footer_color = (
            _mix(SUCCESS, TEXT_SOFT, 0.25) if showing_notice and not getattr(self, "_notice_error", False)
            else (DANGER if showing_notice else (TEXT_SOFT if hint else
                  (_mix(SUCCESS, TEXT_SOFT, 0.35) if self._update_badge else MUTED)))
        )
        _text(p, 58, 730, footer, F_FOOTER, footer_color)
        _text_right(p, BASE_W - 44, 730, "←  →  选择      Enter  启动      F5  刷新状态与账号", F_FOOTER, MUTED)

    # ------------------------------------------------------------------ 命中测试与交互
    def _hit(self, x: float, y: float) -> str:
        pt = QPointF(x, y)
        if CLOSE_RECT.contains(pt):
            return "close"
        if MIN_RECT.contains(pt):
            return "min"
        if PURE_RECT.contains(pt):
            return "pure"
        if self._cards_hidden:
            return "drag" if y < 104 else "none"
        if self._pill_rect().contains(pt):
            return "pill"
        if self._gacha_rect().contains(pt) and not self._busy:
            return "gacha"
        if self._settings_rect().contains(pt) and not self._busy:
            return "settings"
        if self._cleanup_rect().contains(pt) and not self._busy:
            return "cleanup"
        if self._toolbox_rect().contains(pt) and not self._busy:
            return "toolbox"
        if HOME_REFRESH_RECT.contains(pt) and not self._account_busy:
            return "account_refresh"
        pres = self._build_presentation()
        if PRIMARY_RECT.contains(pt) and pres.enabled:
            return "primary"
        if self._predownload_visible and PREDownload_RECT.contains(pt) and pres.predownload_enabled:
            return "predownload"
        if LAUNCHER_RECT.contains(pt) and not self._busy:
            return "launcher"
        for region in (Region.CHINA, Region.GLOBAL):
            if self._redeems.get(region) is not None and self._redeem_rect(region).contains(pt) and not self._busy:
                return "redeem:" + region.value
            for i, r in enumerate(self._tier_rects(region)):
                if r.contains(pt):
                    return "tier:{}:{}".format(region.value, TIER_NAMES[i])
        if CN_RECT.contains(pt):
            return "card:cn"
        if GL_RECT.contains(pt):
            return "card:global"
        return "drag" if y < 104 else "none"

    def mouseMoveEvent(self, event):  # noqa: N802
        pos = event.position()
        self._hover_card = -1 if self._cards_hidden else (0 if CN_RECT.contains(pos) else (1 if GL_RECT.contains(pos) else -1))
        self._hover_close = CLOSE_RECT.contains(pos)
        self._hover_min = MIN_RECT.contains(pos)
        self._hover_pure = PURE_RECT.contains(pos)
        self._hover_gacha = not self._cards_hidden and self._gacha_rect().contains(pos) and not self._busy
        self._hover_settings = not self._cards_hidden and self._settings_rect().contains(pos) and not self._busy
        self._hover_cleanup = not self._cards_hidden and self._cleanup_rect().contains(pos) and not self._busy
        self._hover_toolbox = not self._cards_hidden and self._toolbox_rect().contains(pos) and not self._busy
        self._hover_launcher = not self._cards_hidden and LAUNCHER_RECT.contains(pos) and not self._busy
        self._hover_account_refresh = HOME_REFRESH_RECT.contains(pos) and not self._account_busy
        self._hover_redeem = -1
        if not self._cards_hidden and not self._busy:
            for idx, region in enumerate((Region.CHINA, Region.GLOBAL)):
                if self._redeems.get(region) is not None and self._redeem_rect(region).contains(pos):
                    self._hover_redeem = idx
                    break
        self._hover_tier = -1
        if not self._cards_hidden and not self._busy:
            for reg_idx, region in enumerate((Region.CHINA, Region.GLOBAL)):
                for i, r in enumerate(self._tier_rects(region)):
                    if r.contains(pos):
                        self._hover_tier = reg_idx * 3 + i
                        break
        pres = self._build_presentation()
        self._hover_button = PRIMARY_RECT.contains(pos) and pres.enabled
        self._hover_predownload = self._predownload_visible and PREDownload_RECT.contains(pos) and pres.predownload_enabled
        if not self._hover_button:
            self._press_button = False
        if not self._hover_predownload:
            self._press_predownload = False
        hints = (
            (self._hover_button, "点击启动所选服务器（按当前启动档位直启）"),
            (self._hover_predownload, "点击检查并预下载官方更新资源"),
            (self._hover_launcher, "点击启动 / 关闭所选服务器的官方启动器"),
            (self._hover_redeem >= 0, "点击复制当前有效兑换码"),
            (self._hover_tier >= 0, "点击切换该画质档位的直启参数"),
            (self._hover_gacha, "查看抽卡档案与统计"),
            (self._hover_cleanup, "清理资源缓存与冗余文件"),
            (self._hover_toolbox, "打开工具箱（启动参数 / 下载设置 / 游玩统计 / 签到 / 角色数据 / 深塔海墟 / 活动资讯）"),
            (self._hover_settings, "打开软件设置"),
            (self._hover_account_refresh, "刷新官方启动器实时账号数据"),
            (self._hover_pure, "切换纯净模式（隐藏 / 显示服务器卡片）"),
            (self._hover_close, "隐藏到系统托盘"),
            (self._hover_min, "最小化窗口"),
            (self._hover_card >= 0, "点击选择" + display_name(Region.CHINA if self._hover_card == 0 else Region.GLOBAL)),
        )
        self._hover_hint = next((text for active, text in hints if active), "")
        interactive = bool(self._hover_hint)
        if interactive:
            self.setCursor(Qt.CursorShape.PointingHandCursor)
        elif pos.y() < 104:
            self.setCursor(Qt.CursorShape.SizeAllCursor)
        else:
            self.setCursor(Qt.CursorShape.ArrowCursor)

        if self._drag_offset is not None and event.buttons() & Qt.MouseButton.LeftButton:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
        event.accept()

    def leaveEvent(self, event):  # noqa: N802
        self._hover_card = -1
        self._hover_redeem = -1
        self._hover_tier = -1
        self._hover_button = self._hover_predownload = False
        self._hover_gacha = self._hover_settings = self._hover_cleanup = self._hover_toolbox = False
        self._hover_launcher = self._hover_pure = self._hover_account_refresh = False
        self._hover_close = self._hover_min = False
        self._press_button = self._press_predownload = False
        self._hover_hint = ""
        self.unsetCursor()
        super().leaveEvent(event)

    def mousePressEvent(self, event):  # noqa: N802
        if event.button() != Qt.MouseButton.LeftButton:
            return
        pos = event.position()
        hit = self._hit(pos.x(), pos.y())
        if hit == "primary":
            self._press_button = True
        elif hit == "predownload":
            self._press_predownload = True
        elif pos.y() < 104 and hit not in ("close", "min", "pure", "gacha", "settings", "cleanup", "toolbox", "pill"):
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()
        event.accept()

    def mouseReleaseEvent(self, event):  # noqa: N802
        if event.button() != Qt.MouseButton.LeftButton:
            return
        pos = event.position()
        self._drag_offset = None
        self._press_button = False
        self._press_predownload = False
        hit = self._hit(pos.x(), pos.y())
        if hit == "close":
            self.hide()
        elif hit == "min":
            self.showMinimized()
        elif hit == "pure":
            self._cards_hidden = not self._cards_hidden
            self.update()
        elif hit == "gacha":
            self._on_gacha()
        elif hit == "settings":
            self._open_settings()
        elif hit == "cleanup":
            self._on_cleanup()
        elif hit == "toolbox":
            self._on_toolbox()
        elif hit == "account_refresh":
            self._refresh_accounts(force=True)
            self._flash("正在刷新实时账号数据…")
        elif hit == "primary" and PRIMARY_RECT.contains(pos):
            self._on_primary()
        elif hit == "predownload" and PREDownload_RECT.contains(pos):
            self._on_predownload()
        elif hit == "launcher":
            self._on_launcher()
        elif hit.startswith("redeem:"):
            region = Region.CHINA if hit.endswith("cn") else Region.GLOBAL
            self._copy_redeem(region)
        elif hit.startswith("tier:"):
            _, key, tier = hit.split(":")
            self._select_launch_tier(Region.CHINA if key == "cn" else Region.GLOBAL, tier)
        elif hit.startswith("card:"):
            self._select(Region.CHINA if hit.endswith("cn") else Region.GLOBAL)
        event.accept()

    def keyPressEvent(self, event):  # noqa: N802
        key = event.key()
        if key == Qt.Key.Key_F5:
            self._refresh(True)
            self._refresh_accounts(force=True)
            self._load_optional_data()
        elif key == Qt.Key.Key_Comma and event.modifiers() & Qt.KeyboardModifier.ControlModifier:
            self._open_settings()
        elif key in (Qt.Key.Key_Left, Qt.Key.Key_A, Qt.Key.Key_Tab):
            self._select(Region.CHINA)
        elif key in (Qt.Key.Key_Right, Qt.Key.Key_D):
            self._select(Region.GLOBAL)
        elif key in (Qt.Key.Key_Return, Qt.Key.Key_Enter, Qt.Key.Key_Space):
            if self._build_presentation().enabled:
                self._on_primary()
        elif key == Qt.Key.Key_H:
            self._cards_hidden = not self._cards_hidden
            self.update()
        elif key == Qt.Key.Key_G:
            self._on_gacha()
        elif key == Qt.Key.Key_Escape:
            if self._cards_hidden:
                self._cards_hidden = False
                self.update()
            else:
                self.showMinimized()
        else:
            super().keyPressEvent(event)

    def _sync_anim_timer(self) -> None:
        """窗口最小化、隐藏到托盘或游戏遮挡时暂停动画与轮询，恢复显示后再继续，减少后台占用。"""
        anim = getattr(self, "_anim", None)
        if anim is None:
            return
        active = self.isVisible() and not self.isMinimized()
        poll = getattr(self, "_poll", None)
        if active:
            if not anim.isActive():
                anim.start()
            if poll is not None and not poll.isActive():
                poll.start()
                if getattr(self, "_status", None) is not None:
                    QTimer.singleShot(0, lambda: self._refresh(include_sizes=False))
        else:
            if anim.isActive():
                anim.stop()
            if poll is not None and poll.isActive():
                poll.stop()

    def showEvent(self, event):  # noqa: N802
        super().showEvent(event)
        self._sync_anim_timer()

    def hideEvent(self, event):  # noqa: N802
        super().hideEvent(event)
        self._sync_anim_timer()

    def changeEvent(self, event):  # noqa: N802
        super().changeEvent(event)
        if event.type() == QEvent.Type.WindowStateChange:
            self._sync_anim_timer()

    def closeEvent(self, event):  # noqa: N802
        if not self._allow_close and self._tray is not None and self._tray.isVisible():
            event.ignore()
            for attr in ("_predownload_dialog", "_game_update_dialog"):
                dialog = getattr(self, attr, None)
                if dialog is not None and dialog.isVisible():
                    dialog.hide()
            self.hide()
            return
        if self._tray is not None:
            self._tray.hide()
        try:
            tracker = getattr(self, "_playtime", None)
            if tracker is not None:
                tracker.update(False)
        except Exception:
            pass
        event.accept()

    # ------------------------------------------------------------------ 业务动作
    def _select(self, region: Region) -> None:
        self._selected = region
        self._user_selected = True
        self._show_cached_account(region)
        if self._status is not None:
            self.update()
        self._start_update_check()

    def _copy_redeem(self, region: Region) -> None:
        entry = self._redeems.get(region)
        if entry is None:
            return
        QApplication.clipboard().setText(entry.code, QClipboard.Mode.Clipboard)
        self._copied_redeem = self._index(region)
        self._copied_redeem_until = self._now + 2.5
        self._flash("已复制兑换码：" + entry.code)
        self.update()

    def _select_launch_tier(self, region: Region, tier: str) -> None:
        if tier not in TIER_NAMES:
            return
        integrity_map = getattr(self, "_integrity", None)
        if isinstance(integrity_map, dict) and hasattr(self, "_integrity_busy"):
            report = integrity_map.get((region, tier))
            if report is None or not getattr(report, "checked", False):
                self._verify_tier_and_select(region, tier)
                return
        if not self._tier_available(region, tier):
            self._offer_tier_download(region, tier)
            return
        self._apply_launch_tier(region, tier)

    def _verify_tier_and_select(self, region: Region, tier: str) -> None:
        """点击时该档位尚未校验：先按官方清单核对，再决定补全下载或切换档位。"""
        if self._busy:
            return
        upper = tier.upper()
        self._flash("正在校验 {} 资源…".format(upper), seconds=30.0)
        options = self._manager.options
        status = self._status

        def work():
            from .. import integrity

            return integrity.check_tier(options, region, tier, status)

        def done(report) -> None:
            self._integrity[(region, tier)] = report
            self.update()
            if report.checked:
                self._select_launch_tier(region, tier)
            elif not self._tier_available(region, tier):
                self._offer_tier_download(region, tier)
            else:
                self._apply_launch_tier(region, tier)

        def failed(message) -> None:
            self._flash("{} 资源校验失败：{}".format(upper, message), error=True)

        self._run_bg(work, done, failed, show_error=False)

    def _apply_launch_tier(self, region: Region, tier: str) -> None:
        self._launch_tiers[region] = tier
        if self._settings is None:
            self._settings = AppSettings.from_options(ManagerOptions.defaults())
        if region is Region.CHINA:
            self._settings.china_launch_tier = tier
        else:
            self._settings.global_launch_tier = tier
        try:
            AppSettingsStore.write_file(ManagerOptions.create_unconfigured_defaults(), self._settings)
        except Exception as exc:  # noqa: BLE001
            self._flash("保存启动档位失败：" + str(exc), error=True)
        self._flash(display_name(region) + "启动档位已设为 " + tier.upper())
        self.update()
        self._start_update_check()

    def _offer_tier_download(self, region: Region, tier: str) -> None:
        """档位按钮兼作下载入口：先核对官方清单算出资源量，再确认是否下载。"""
        if self._busy:
            return
        upper = tier.upper()
        self._busy = True
        self._busy_text = "正在核对 {} 资源…".format(upper)
        self._busy_detail = "正在读取官方 index.json 与资源清单，计算需要下载的资源量…"
        self.update()

        def work():
            return td.plan_tier_download(
                self._manager.options, region, tier, self._status, force_md5=False)

        def done(plan):
            self._busy = False
            self.update()
            if not plan.items:
                if plan.file_count > 0:
                    self._integrity.pop((region, tier), None)
                    self._apply_launch_tier(region, tier)
                    self._flash(upper + " 资源已完整，无需下载。")
                else:
                    self._show_warning(
                        upper + " 资源核对失败",
                        "官方资源清单中没有 {} 档位可写入客户端目录的文件。".format(upper))
                return
            self._confirm_tier_download(region, tier, plan)

        def failed(message):
            self._busy = False
            self.update()
            self._show_warning(upper + " 资源核对失败", "无法读取官方资源清单：" + message)

        self._run_bg(work, done, failed, show_error=False)

    def _confirm_tier_download(self, region: Region, tier: str, plan) -> None:
        upper = tier.upper()
        info = self._status.for_region(region) if self._status and self._status.regions else None
        message = td.describe_offer(
            region, tier, plan, getattr(info, "installed_tiers", None), self._integrity.get((region, tier)))
        if not md.confirm(self, "下载 {} 画质资源".format(upper), message,
                          ok_text="开始下载", cancel_text="取消"):
            self._flash("已取消下载 " + upper + " 资源")
            return
        self._start_tier_download(region, tier, plan)

    def _start_tier_download(self, region: Region, tier: str, plan) -> None:
        upper = tier.upper()
        self._busy = True
        self._busy_text = "正在准备下载 {} 资源…".format(upper)
        self._busy_detail = "共 {}，目标 {}".format(td.download_amount(plan), plan.root_dir)
        self._tier_dl_active = True
        self._tier_dl_label = upper
        self._tier_dl_state = {
            "done": 0, "total": plan.total_bytes, "items": 0, "all": len(plan.items)}
        self._tier_dl_prev = (self._now, 0)
        self._tier_dl_speed = 0.0
        self._tier_dl_control = DownloadControl()
        self.update()

        def progress(done_bytes, total_bytes, items_done, items_all):
            self._tier_dl_state = {
                "done": done_bytes, "total": total_bytes,
                "items": items_done, "all": items_all}

        control = self._tier_dl_control

        def work():
            result = td.execute_tier_download(plan, progress, control)
            try:
                status = self._manager.inspect(False)
            except Exception:  # noqa: BLE001 - 刷新状态失败不影响已完成的下载
                status = self._status
            return result, status

        def done(outcome):
            result, status = outcome
            self._tier_dl_active = False
            self._busy = False
            self._tier_dl_control = None
            if status is not None:
                self._status = self._preserve_status_sizes(status)
            if hasattr(self, "_integrity_busy"):
                self._invalidate_integrity()
                self._start_integrity_check()
            if result.failed == 0:
                self._integrity.pop((region, tier), None)
                self._apply_launch_tier(region, tier)
                self._flash("{} 资源下载完成（{} 项 / {}），已切换{}启动档位为 {}".format(
                    upper, result.downloaded, td.format_bytes(result.bytes),
                    display_name(region), upper), seconds=8.0)
            else:
                self.update()
                errors = "\n".join(result.errors[:6])
                self._show_warning(
                    upper + " 资源部分下载失败",
                    "成功 {} 项，失败 {} 项。\n{}\n\n可再次点击 {} 按钮续传（已下载的文件会自动跳过）。".format(
                        result.downloaded, result.failed, errors, upper))

        def failed(message):
            self._tier_dl_active = False
            self._busy = False
            self._tier_dl_control = None
            if hasattr(self, "_integrity_busy"):
                self._invalidate_integrity()
                self._start_integrity_check()
            self._refresh(False)
            self._show_warning(upper + " 资源下载未完成", message + "\n\n可再次点击 " + upper + " 按钮续传。")

        self._run_bg(work, done, failed, show_error=False)

    def _update_tier_download_busy(self) -> None:
        state = self._tier_dl_state
        total = int(state.get("total", 0) or 0)
        done = int(state.get("done", 0) or 0)
        items = int(state.get("items", 0) or 0)
        all_items = int(state.get("all", 0) or 0)
        now = self._now
        prev_t, prev_done = self._tier_dl_prev
        dt = now - prev_t
        if dt >= 0.2:
            instant = max(0.0, (done - prev_done) / dt)
            self._tier_dl_speed = instant if self._tier_dl_speed <= 0 else self._tier_dl_speed * 0.55 + instant * 0.45
            self._tier_dl_prev = (now, done)
        self._busy_text = "正在下载 {} 资源…".format(self._tier_dl_label)
        detail = "已下载 {} / {}".format(td.format_bytes(done), td.format_bytes(total))
        if self._tier_dl_speed > 0:
            detail += " · " + td.format_speed(self._tier_dl_speed)
        if items and all_items:
            detail += " · {}/{} 项".format(items, all_items)
        else:
            detail += " · 共 {} 项".format(all_items)
        self._busy_detail = detail

    def _on_primary(self) -> None:
        status = self._status
        if status is None:
            return
        if self._build_presentation().update_mode:
            self._on_game_update()
            return
        launch_tier = self._get_launch_tier(self._selected)
        report = self._integrity.get((self._selected, launch_tier))
        if report is not None and report.checked and not report.complete:
            self._show_warning(
                "资源不完整，已拒绝启动游戏",
                "{} 的 {} 资源未通过官方清单校验：{}，待补 {}。\n\n"
                "已阻止以 -krqlv={} 启动。请点击卡片上该档位按钮补全下载，或改选校验完整的档位。".format(
                    display_name(self._selected), launch_tier.upper(), report.summary,
                    _format_size(report.missing_bytes), launch_tier))
            return
        self._busy = True
        self._busy_text = "正在处理…"
        self._busy_detail = "请稍候，不要关闭工具或运行中的程序。"
        self.update()

        def done(result):
            self._busy = False
            self._status = self._preserve_status_sizes(result)
            self.update()
            self._flash("已请求启动：" + display_name(self._selected))

        def failed(message):
            self._busy = False
            self._refresh(False)
            self._show_error(message)

        def work():
            if status.game_running:
                self._manager.terminate_game_processes(1500)
                return self._manager.inspect(False)
            region = self._selected
            tier = self._get_launch_tier(region)
            if not status.is_ready:
                if not status.can_migrate:
                    raise RuntimeError(status.detail or "当前目录未就绪，无法启动。")
                self._manager.migrate(region)
                self._manager.launch_game_direct(region, tier)
                return self._manager.inspect(False)
            fresh = self._manager.inspect(False)
            if (fresh.active_key or "").lower() != region_key(region):
                self._manager.switch_to(region)
            self._manager.launch_game_direct(region, tier)
            return self._manager.inspect(False)

        self._run_bg(work, done, failed)

    def _on_launcher(self) -> None:
        status = self._status
        if status is None:
            return
        if status.launcher_running:
            self._run_bg(
                lambda: self._manager.terminate_launcher_processes(1000),
                lambda _r: (self._flash("官方启动器已关闭"), self._refresh(False)),
                self._show_error,
            )
            return
        region = self._selected

        def work():
            fresh = self._manager.inspect(False)
            if (fresh.active_key or "").lower() != region_key(region):
                self._manager.switch_to(region)
            self._manager.launch_official(region)
            return self._manager.inspect(False)

        self._run_bg(work, lambda s: (setattr(self, "_status", self._preserve_status_sizes(s)), self.update(), self._flash("已请求启动官方启动器")), self._show_error)

    def _on_game_update(self) -> None:
        try:
            from .gameupdate_dialog import GameUpdateDialog
        except ImportError as exc:
            self._show_error("无法打开更新窗口：" + str(exc))
            return
        dialog = getattr(self, "_game_update_dialog", None)
        if dialog is not None and dialog.isVisible():
            dialog.raise_()
            dialog.activateWindow()
            return
        dialog = GameUpdateDialog(self._manager.options, self._selected,
                                  self._get_launch_tier(self._selected), self)
        self._game_update_dialog = dialog
        dialog.finished.connect(self._on_game_update_finished)
        align_to_parent(dialog)
        dialog.show()
        dialog.start()

    def _on_game_update_finished(self, _code: int = 0) -> None:
        if hasattr(self, "_integrity_busy"):
            self._invalidate_integrity(clear=True)
        self._refresh(True)
        self._start_update_check()
        if hasattr(self, "_integrity_busy"):
            self._start_integrity_check()

    def _on_predownload(self) -> None:
        try:
            from .predownload_dialog import PredownloadDialog
        except ImportError:
            self._flash("预下载模块正在复刻中")
            return
        dialog = getattr(self, "_predownload_dialog", None)
        if dialog is not None and dialog.isVisible():
            dialog.raise_()
            dialog.activateWindow()
            return
        dialog = PredownloadDialog(self._manager.options,
                                   self._selected, self._get_launch_tier(self._selected), self)
        self._predownload_dialog = dialog
        align_to_parent(dialog)
        dialog.show()
        dialog.start()

    def _on_toolbox(self) -> None:
        try:
            from .toolbox_dialog import ToolboxDialog
        except ImportError as exc:
            self._flash("工具箱模块加载失败：" + str(exc), error=True)
            return
        dialog = ToolboxDialog(self._manager, self)
        align_to_parent(dialog)
        dialog.exec()

    def _poll_playtime(self) -> None:
        tracker = getattr(self, "_playtime", None)
        if tracker is None:
            return
        try:
            running = bool(proc_util.find_running(proc_util.GAME_NAMES))
            started, stopped = tracker.update(running)
            settings = ToolboxSettings.load(self._manager.options.app_root)
        except Exception:
            return
        tray = getattr(self, "_tray", None)
        if tray is None or not (started or stopped):
            return
        try:
            if started and settings.notify_game_start:
                tray.showMessage("鸣潮", "游戏已启动，正在记录游玩时长", QSystemTrayIcon.MessageIcon.Information, 2500)
            elif stopped and settings.notify_game_stop:
                tray.showMessage("鸣潮", "游戏已退出，游玩时长已记录", QSystemTrayIcon.MessageIcon.Information, 2500)
        except Exception:
            pass
        try:
            if started:
                if settings.minimize_after_launch == "taskbar":
                    self.showMinimized()
                elif settings.minimize_after_launch == "tray":
                    self.hide()
            elif stopped and settings.restore_on_game_exit:
                self.showNormal()
                self.raise_()
                self.activateWindow()
        except Exception:
            pass

    def _auto_sign_tick(self) -> None:
        if getattr(self, "_auto_sign_running", False):
            return
        try:
            import datetime as _dt

            app_root = self._manager.options.app_root
            settings = ToolboxSettings.load(app_root)
            if not settings.auto_sign_enabled:
                return
            now = _dt.datetime.now()
            today = now.date().isoformat()
            if now.hour < int(settings.auto_sign_hour) or settings.last_auto_sign == today:
                return
            from ..toolbox import KuroStore, kuro_refresh_account, kuro_sign_account

            store = KuroStore(app_root)
            if not store.accounts:
                return
        except Exception:
            return
        self._auto_sign_running = True

        def work():
            results: list[str] = []
            for account in list(store.accounts):
                try:
                    if not account.get("roles"):
                        kuro_refresh_account(store, account)
                    results.extend(kuro_sign_account(account))
                except Exception as exc:  # noqa: BLE001
                    results.append("{}：{}".format(account.get("label") or "账号", exc))
            settings.last_auto_sign = today
            settings.save(app_root)
            return results

        def done(results) -> None:
            self._auto_sign_running = False
            tray = getattr(self, "_tray", None)
            if tray is not None:
                ok = sum(1 for r in results if "签到成功" in r or "今日已签到" in r)
                try:
                    tray.showMessage(
                        "库街区自动签到",
                        "已处理 {} 条：成功/已签 {} 条".format(len(results), ok),
                        QSystemTrayIcon.MessageIcon.Information,
                        4000,
                    )
                except Exception:
                    pass

        def failed(_message: str) -> None:
            self._auto_sign_running = False

        self._run_bg(work, done, failed, show_error=False)

    def _on_gacha(self) -> None:
        try:
            from .gacha_dialog import GachaDialog
        except ImportError:
            self._flash("抽卡档案模块正在复刻中")
            return
        dialog = GachaDialog(self._selected, self)
        align_to_parent(dialog)
        dialog.exec()

    def _on_cleanup(self) -> None:
        try:
            from .cleanup_dialog import CleanupDialog
        except ImportError:
            self._flash("资源清理模块正在复刻中")
            return
        dialog = CleanupDialog(self._selected, self)
        align_to_parent(dialog)
        dialog.exec()
        removed = list(getattr(dialog, "_deleted_keys", None) or [])
        if removed and hasattr(self, "_integrity_busy"):
            for key in removed:
                parts = str(key).split(":")
                if len(parts) != 2:
                    continue
                region = Region.CHINA if parts[0].lower() == "cn" else Region.GLOBAL
                tier = parts[1].lower()
                if str(self._launch_tiers.get(region, "")).lower() == tier:
                    self._launch_tiers.pop(region, None)
            self._invalidate_integrity(clear=True)
            self._refresh(True)
            self._start_integrity_check()

    def _open_settings(self) -> None:
        initial = self._settings
        if initial is None:
            initial = AppSettings.from_options(ManagerOptions.defaults())
            initial.china_launch_tier = ""
            initial.global_launch_tier = ""
        dialog = SettingsDialog(initial, self)
        align_to_parent(dialog)
        if dialog.exec() == SettingsDialog.DialogCode.Accepted:
            self._flash("设置已保存")
            self._manager = Manager(ManagerOptions.defaults())
            self._status = None
            if hasattr(self, "_integrity_busy"):
                self._invalidate_integrity(clear=True)
            self._apply_placeholder()
            self._refresh(True)
            if hasattr(self, "_integrity_busy"):
                self._start_integrity_check()
