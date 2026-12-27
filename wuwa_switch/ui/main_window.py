"""主窗口：双服卡片、状态面板与启动/关闭动作。"""

from __future__ import annotations

import os
import threading

from PySide6.QtCore import QObject, QPoint, Qt, QTimer, Signal
from PySide6.QtGui import QIcon, QPixmap
from PySide6.QtWidgets import (
    QApplication,
    QFrame,
    QHBoxLayout,
    QLabel,
    QMessageBox,
    QPushButton,
    QSizePolicy,
    QSystemTrayIcon,
    QMenu,
    QVBoxLayout,
    QWidget,
)

from .. import APP_TITLE, __version__
from ..core import Manager, ManagerOptions, ManagerStatus, RegionSnapshotInfo, SwitchException
from ..region import Region, display_name, region_key
from ..settings import AppSettings, AppSettingsStore, SettingsApplier, detect_client_beside_launcher
from .settings_dialog import SettingsDialog
from .theme import DANGER_COLOR, app_icon_path, app_qss


def _restyle(widget: QWidget) -> None:
    widget.style().unpolish(widget)
    widget.style().polish(widget)
    widget.update()


def _format_size(value: int) -> str:
    if not value:
        return "—"
    gib = value / 1073741824.0
    if gib >= 100:
        return "{:.0f} GB".format(gib)
    if gib >= 1:
        return "{:.1f} GB".format(gib)
    mib = value / 1048576.0
    if mib >= 1:
        return "{:.0f} MB".format(mib)
    return "{:.0f} KB".format(value / 1024.0) if value >= 1024 else "{} B".format(value)


class _Worker(QObject):
    ok = Signal(object)
    err = Signal(str)


class ServerCard(QFrame):
    clicked = Signal(object)

    def __init__(self, region: Region, parent=None):
        super().__init__(parent)
        self.region = region
        self.setObjectName("serverCard")
        self.setProperty("region", region.value)
        self.setProperty("selected", "false")
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setSizePolicy(QSizePolicy.Policy.Expanding, QSizePolicy.Policy.Expanding)
        self.setMinimumHeight(300)

        root = QVBoxLayout(self)
        root.setContentsMargins(26, 22, 26, 20)
        root.setSpacing(4)

        top = QHBoxLayout()
        self.region_label = QLabel("CN  /  官方服务器" if region is Region.CHINA else "GLOBAL  /  海外官方服务器")
        self.region_label.setObjectName("cardRegion")
        self.region_label.setProperty("region", region.value)
        top.addWidget(self.region_label)
        top.addStretch(1)
        self.active_badge = QLabel("●  当前生效")
        self.active_badge.setObjectName("activeBadge")
        self.active_badge.setProperty("region", region.value)
        self.active_badge.setVisible(False)
        top.addWidget(self.active_badge)
        root.addLayout(top)

        self.name_label = QLabel(display_name(region))
        self.name_label.setObjectName("cardName")
        root.addWidget(self.name_label)

        self.subtitle_label = QLabel(
            "国服官方启动器 · 中国大陆区" if region is Region.CHINA else "国际服官方启动器 · 海外区"
        )
        self.subtitle_label.setObjectName("cardSubtitle")
        root.addWidget(self.subtitle_label)

        root.addStretch(1)

        metrics = QHBoxLayout()
        metrics.setSpacing(24)
        self.version_value = self._metric(metrics, "游戏版本")
        self.tier_value = self._metric(metrics, "画质资源")
        self.size_value = self._metric(metrics, "占用空间")
        metrics.addStretch(1)
        root.addLayout(metrics)

        root.addSpacing(14)

        self.state_label = QLabel("○  点击选择此版本")
        self.state_label.setObjectName("cardState")
        root.addWidget(self.state_label)

    @staticmethod
    def _metric(parent_layout: QHBoxLayout, title: str) -> QLabel:
        box = QVBoxLayout()
        box.setSpacing(2)
        caption = QLabel(title)
        caption.setObjectName("metricLabel")
        value = QLabel("—")
        value.setObjectName("metricValue")
        box.addWidget(caption)
        box.addWidget(value)
        parent_layout.addLayout(box)
        return value

    def mousePressEvent(self, event):  # noqa: N802 - Qt 命名
        if event.button() == Qt.MouseButton.LeftButton:
            self.clicked.emit(self.region)
        super().mousePressEvent(event)

    def set_selected(self, selected: bool) -> None:
        self.setProperty("selected", "true" if selected else "false")
        self.state_label.setProperty("selected", "true" if selected else "false")
        _restyle(self)
        _restyle(self.state_label)

    def update_info(self, info: RegionSnapshotInfo | None, selected: bool, active: bool, loading: bool = False) -> None:
        self.set_selected(selected)
        self.active_badge.setVisible(active)
        if loading and info is None:
            self.version_value.setText("…")
            self.tier_value.setText("…")
            self.size_value.setText("…")
        else:
            if info is None:
                self.version_value.setText("—")
                self.tier_value.setText("—")
                self.size_value.setText("—")
            else:
                self.version_value.setText(info.game_version or "—")
                self.tier_value.setText((info.resource_tier or "未检测").upper())
                self.size_value.setText(_format_size(info.game_bytes))
        if active and selected:
            state = "●  当前生效 · 已选择"
        elif active:
            state = "●  当前生效"
        elif selected:
            state = "○  已选择，启动时自动切换"
        else:
            state = "○  点击选择此版本"
        self.state_label.setText(state)


class MainWindow(QWidget):
    def __init__(self, manager: Manager | None = None, initial_sizes: bool = True):
        super().__init__()
        self._manager = manager or Manager(ManagerOptions.defaults())
        self._status: ManagerStatus | None = None
        self._settings: AppSettings | None = None
        self._selected = Region.CHINA
        self._user_selected = False
        self._refreshing = False
        self._workers: set[_Worker] = set()
        self._drag_offset: QPoint | None = None
        self._allow_close = False
        self._tray: QSystemTrayIcon | None = None
        self._toast_timer = QTimer(self)
        self._toast_timer.setSingleShot(True)
        self._toast_timer.timeout.connect(self._clear_toast)

        self.setWindowTitle(APP_TITLE)
        self.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Window)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.resize(1280, 760)
        self.setMinimumSize(1120, 680)
        icon_path = app_icon_path()
        if icon_path:
            self.setWindowIcon(QIcon(icon_path))

        self._build_ui(icon_path)
        self._setup_tray()
        self._apply_placeholder()

        self._poll = QTimer(self)
        self._poll.setInterval(2000)
        self._poll.timeout.connect(lambda: self._refresh(include_sizes=False))
        self._poll.start()
        QTimer.singleShot(60, lambda: self._refresh(include_sizes=initial_sizes))

    # ------------------------------------------------------------------ 构建界面
    def _build_ui(self, icon_path: str) -> None:
        outer = QVBoxLayout(self)
        outer.setContentsMargins(16, 16, 16, 16)
        self._root = QFrame()
        self._root.setObjectName("root")
        outer.addWidget(self._root)

        layout = QVBoxLayout(self._root)
        layout.setContentsMargins(30, 22, 30, 18)
        layout.setSpacing(14)

        # 顶部栏
        header = QHBoxLayout()
        header.setSpacing(14)
        icon_label = QLabel()
        if icon_path and os.path.isfile(icon_path):
            pixmap = QPixmap(icon_path)
            if not pixmap.isNull():
                icon_label.setPixmap(
                    pixmap.scaled(48, 48, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation)
                )
        icon_label.setFixedSize(48, 48)
        header.addWidget(icon_label)

        title_box = QVBoxLayout()
        title_box.setSpacing(1)
        title = QLabel(APP_TITLE)
        title.setObjectName("titleLabel")
        subtitle = QLabel("WUTHERING WAVES  /  DUAL-SERVER DESK")
        subtitle.setObjectName("subtitleLabel")
        title_box.addWidget(title)
        title_box.addWidget(subtitle)
        header.addLayout(title_box)
        header.addStretch(1)

        self.top_badge = QLabel("●  正在读取…")
        self.top_badge.setObjectName("topBadge")
        header.addWidget(self.top_badge, 0, Qt.AlignmentFlag.AlignVCenter)

        self.settings_button = QPushButton("设置")
        self.settings_button.setObjectName("ghostButton")
        self.settings_button.setCursor(Qt.CursorShape.PointingHandCursor)
        self.settings_button.clicked.connect(self._open_settings)
        header.addWidget(self.settings_button, 0, Qt.AlignmentFlag.AlignVCenter)

        self.min_button = QPushButton("—")
        self.min_button.setObjectName("winButton")
        self.min_button.setToolTip("最小化")
        self.min_button.clicked.connect(self.showMinimized)
        header.addWidget(self.min_button, 0, Qt.AlignmentFlag.AlignVCenter)

        self.close_button = QPushButton("✕")
        self.close_button.setObjectName("closeButton")
        self.close_button.setToolTip("最小化到托盘")
        self.close_button.clicked.connect(self.close)
        header.addWidget(self.close_button, 0, Qt.AlignmentFlag.AlignVCenter)
        layout.addLayout(header)

        # 选择提示
        section = QHBoxLayout()
        section_title = QLabel("选择要启动的服务器")
        section_title.setObjectName("sectionTitle")
        section.addWidget(section_title)
        section.addStretch(1)
        hint = QLabel("点击卡片选择 · 启动时自动切换当前目录入口")
        hint.setObjectName("sectionHint")
        section.addWidget(hint, 0, Qt.AlignmentFlag.AlignBottom)
        layout.addLayout(section)

        # 服务器卡片
        cards = QHBoxLayout()
        cards.setSpacing(20)
        self.card_cn = ServerCard(Region.CHINA)
        self.card_global = ServerCard(Region.GLOBAL)
        self.card_cn.clicked.connect(self._select)
        self.card_global.clicked.connect(self._select)
        cards.addWidget(self.card_cn, 1)
        cards.addWidget(self.card_global, 1)
        layout.addLayout(cards, 1)

        # 状态面板 + 操作区
        bottom = QHBoxLayout()
        bottom.setSpacing(18)

        self.status_panel = QFrame()
        self.status_panel.setObjectName("statusPanel")
        status_layout = QVBoxLayout(self.status_panel)
        status_layout.setContentsMargins(22, 16, 22, 16)
        status_layout.setSpacing(6)
        self.status_heading = QLabel("正在读取环境状态…")
        self.status_heading.setObjectName("statusHeading")
        self.status_detail = QLabel("请稍候。")
        self.status_detail.setObjectName("statusDetail")
        self.status_toast = QLabel("")
        self.status_toast.setObjectName("statusToast")
        self.status_toast.setVisible(False)
        status_layout.addWidget(self.status_heading)
        status_layout.addWidget(self.status_detail)
        status_layout.addWidget(self.status_toast)
        bottom.addWidget(self.status_panel, 1, Qt.AlignmentFlag.AlignVCenter)

        action_box = QVBoxLayout()
        action_box.setSpacing(6)
        action_row = QHBoxLayout()
        action_row.setSpacing(12)
        self.primary_button = QPushButton("启动游戏 →")
        self.primary_button.setObjectName("primaryButton")
        self.primary_button.setProperty("kind", "primary")
        self.primary_button.setMinimumWidth(330)
        self.primary_button.setMinimumHeight(64)
        self.primary_button.setCursor(Qt.CursorShape.PointingHandCursor)
        self.primary_button.clicked.connect(self._on_primary)
        action_row.addWidget(self.primary_button)

        self.launcher_button = QPushButton("官方启动器")
        self.launcher_button.setObjectName("launcherButton")
        self.launcher_button.setProperty("kind", "normal")
        self.launcher_button.setMinimumWidth(128)
        self.launcher_button.setMinimumHeight(64)
        self.launcher_button.setCursor(Qt.CursorShape.PointingHandCursor)
        self.launcher_button.clicked.connect(self._on_launcher)
        action_row.addWidget(self.launcher_button)
        action_box.addLayout(action_row)

        self.action_caption = QLabel("直启 · -krqlv=自动 · 更新请用官方启动器")
        self.action_caption.setObjectName("footerHint")
        self.action_caption.setAlignment(Qt.AlignmentFlag.AlignRight)
        action_box.addWidget(self.action_caption)
        bottom.addLayout(action_box)
        layout.addLayout(bottom)

        # 底部说明
        footer = QHBoxLayout()
        left = QLabel("●  非官方本地管理工具 · 不修改官方启动器文件")
        left.setObjectName("footerHint")
        footer.addWidget(left)
        footer.addStretch(1)
        right = QLabel("← →  选择      Enter  启动      F5  刷新")
        right.setObjectName("footerHint")
        footer.addWidget(right)
        layout.addLayout(footer)

    def _setup_tray(self) -> None:
        if not QSystemTrayIcon.isSystemTrayAvailable():
            return
        icon_path = app_icon_path()
        icon = QIcon(icon_path) if icon_path else self.windowIcon()
        tray = QSystemTrayIcon(icon, self)
        tray.setToolTip(APP_TITLE)
        menu = QMenu()
        show_action = menu.addAction("显示主界面")
        show_action.triggered.connect(self._restore_window)
        quit_action = menu.addAction("退出")
        quit_action.triggered.connect(self._quit_app)
        tray.setContextMenu(menu)
        tray.activated.connect(self._on_tray_activated)
        tray.show()
        self._tray = tray

    # ------------------------------------------------------------------ 状态渲染
    def _apply_placeholder(self) -> None:
        loading = ManagerStatus(heading="正在读取环境状态…", detail="正在扫描两套客户端与活动入口，请稍候。")
        self._render(loading, loading=True)

    def _active_region(self) -> Region | None:
        if self._status and self._status.is_ready and self._status.active_key:
            try:
                from ..region import parse_region

                return parse_region(self._status.active_key)
            except Exception:
                return None
        return None

    def _card(self, region: Region) -> ServerCard:
        return self.card_cn if region is Region.CHINA else self.card_global

    def _render(self, status: ManagerStatus, loading: bool = False) -> None:
        active = self._active_region()
        for region in (Region.CHINA, Region.GLOBAL):
            info = None
            if status.regions:
                try:
                    info = status.for_region(region)
                except KeyError:
                    info = None
            self._card(region).update_info(
                info,
                selected=(region is self._selected),
                active=(active is region),
                loading=loading,
            )

        # 顶部徽章
        if status.is_ready and active is not None:
            self.top_badge.setText("●  当前生效 · " + display_name(active))
            self.top_badge.setProperty("region", active.value)
        elif loading:
            self.top_badge.setText("●  正在读取…")
            self.top_badge.setProperty("region", "")
        else:
            self.top_badge.setText("●  " + (status.heading or "未就绪"))
            self.top_badge.setProperty("region", "")
        _restyle(self.top_badge)

        # 状态面板
        self.status_heading.setText(status.heading or "")
        detail = status.detail or ""
        if status.is_ready and active is not None and status.regions:
            info = status.for_region(active)
            tier = (info.resource_tier or "auto").lower()
            detail = (
                "直接运行 Client-Win64-Shipping.exe -krqlv=" + tier
                + "，跳过官方启动器；更新请用右侧按钮。"
            )
        self.status_detail.setText(detail)

        # 主按钮
        btn = self.primary_button
        launcher_btn = self.launcher_button
        if status.game_running:
            btn.setText("关闭游戏")
            btn.setProperty("kind", "danger")
            btn.setEnabled(True)
        elif not status.is_ready:
            if status.can_migrate:
                btn.setText("整理并启动" + display_name(self._selected) + "游戏 →")
                btn.setProperty("kind", "primary")
                btn.setEnabled(True)
            else:
                btn.setText("目录未就绪")
                btn.setProperty("kind", "primary")
                btn.setEnabled(False)
        else:
            if active is self._selected:
                btn.setText("启动" + display_name(self._selected) + "游戏 →")
            else:
                btn.setText("切换并启动" + display_name(self._selected) + "游戏 →")
            btn.setProperty("kind", "primary")
            btn.setEnabled(True)
        _restyle(btn)

        # 官方启动器按钮
        if status.launcher_running:
            launcher_btn.setText("关闭官方启动器")
            launcher_btn.setProperty("kind", "danger")
            launcher_btn.setEnabled(True)
        elif not status.is_ready:
            launcher_btn.setText("官方启动器")
            launcher_btn.setProperty("kind", "normal")
            launcher_btn.setEnabled(False)
        else:
            launcher_btn.setText("官方启动器")
            launcher_btn.setProperty("kind", "normal")
            launcher_btn.setEnabled(True)
        _restyle(launcher_btn)

        # 底部小字：显示当前生效版本与档位
        tier_text = "自动"
        if status.is_ready and active is not None and status.regions:
            info = status.for_region(active)
            tier_text = (info.resource_tier or "自动").lower()
        self.action_caption.setText("直启 · -krqlv=" + tier_text + " · 更新请用官方启动器")

    # ------------------------------------------------------------------ 后台任务
    def _run_bg(self, fn, on_ok, on_err=None) -> None:
        worker = _Worker()
        self._workers.add(worker)

        def _ok(result):
            self._workers.discard(worker)
            on_ok(result)

        def _err(message):
            self._workers.discard(worker)
            if on_err is not None:
                on_err(message)
            else:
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

    def _refresh(self, include_sizes: bool = False) -> None:
        if self._refreshing:
            return
        self._refreshing = True

        def work():
            status = self._manager.inspect(include_sizes)
            try:
                settings = AppSettingsStore.try_load(ManagerOptions.create_unconfigured_defaults())
            except Exception:
                settings = None
            return status, settings

        def done(result):
            self._refreshing = False
            status, settings = result
            self._status = status
            self._settings = settings
            if not self._user_selected and status.is_ready and status.active_key:
                active = self._active_region()
                if active is not None:
                    self._selected = active
            self._render(status)

        def failed(message):
            self._refreshing = False
            self._flash("刷新失败：" + message, error=True)

        self._run_bg(work, done, failed)

    # ------------------------------------------------------------------ 交互
    def _select(self, region: Region) -> None:
        self._selected = region
        self._user_selected = True
        if self._status is not None:
            self._render(self._status)

    def _flash(self, message: str, error: bool = False, seconds: int = 5) -> None:
        self.status_toast.setText(message)
        self.status_toast.setStyleSheet("color: #ff9d8f;" if error else "color: #7ce8ff;")
        self.status_toast.setVisible(True)
        self._toast_timer.start(seconds * 1000)

    def _clear_toast(self) -> None:
        self.status_toast.setVisible(False)

    def _show_error(self, message: str) -> None:
        box = QMessageBox(self)
        box.setIcon(QMessageBox.Icon.Critical)
        box.setWindowTitle("鸣潮 · 双服切换台")
        box.setText("操作未完成")
        box.setInformativeText(message)
        box.setStandardButtons(QMessageBox.StandardButton.Ok)
        box.exec()

    def _tier_for(self, region: Region) -> str | None:
        if self._settings is None:
            return None
        value = self._settings.china_launch_tier if region is Region.CHINA else self._settings.global_launch_tier
        return value or None

    def _on_primary(self) -> None:
        status = self._status
        if status is None:
            return
        if status.game_running:
            self._confirm_close_game()
            return
        region = self._selected
        if not status.is_ready:
            if status.can_migrate:
                tier = self._tier_for(region)

                def work():
                    self._manager.migrate(region)
                    self._manager.launch_game_direct(region, tier)
                    return self._manager.inspect(False)

                self._run_bg(work, self._action_done, self._action_failed)
            else:
                self._show_error(status.detail or "当前目录未就绪，无法启动。")
            return
        tier = self._tier_for(region)

        def work():
            fresh = self._manager.inspect(False)
            if (fresh.active_key or "").lower() != region_key(region):
                self._manager.switch_to(region)
            self._manager.launch_game_direct(region, tier)
            return self._manager.inspect(False)

        self._run_bg(work, self._action_done, self._action_failed)

    def _action_done(self, status: ManagerStatus) -> None:
        self._status = status
        self._render(status)
        self._flash("已请求启动：" + display_name(self._selected) + "（直启）")

    def _action_failed(self, message: str) -> None:
        if self._status is not None:
            self._render(self._status)
        self._show_error(message)

    def _on_launcher(self) -> None:
        status = self._status
        if status is None:
            return
        if status.launcher_running:
            self._run_bg(
                lambda: self._manager.terminate_launcher_processes(1000),
                self._launcher_closed,
                self._action_failed,
            )
            return
        region = self._selected

        def work():
            fresh = self._manager.inspect(False)
            if (fresh.active_key or "").lower() != region_key(region):
                self._manager.switch_to(region)
            self._manager.launch_official(region)
            return self._manager.inspect(False)

        self._run_bg(work, self._launcher_started, self._action_failed)

    def _launcher_started(self, status: ManagerStatus) -> None:
        self._status = status
        self._render(status)
        self._flash("已请求启动" + display_name(self._selected) + "官方启动器")

    def _launcher_closed(self, _result) -> None:
        self._flash("官方启动器已关闭")
        self._refresh(False)

    def _confirm_close_game(self) -> None:
        box = QMessageBox(self)
        box.setIcon(QMessageBox.Icon.Warning)
        box.setWindowTitle("关闭游戏")
        box.setText("确定要关闭正在运行的游戏吗？")
        box.setInformativeText("未保存的游戏进度可能丢失。只会结束游戏会话进程，不会关闭官方启动器。")
        yes = box.addButton("关闭游戏", QMessageBox.ButtonRole.DestructiveRole)
        no = box.addButton("取消", QMessageBox.ButtonRole.RejectRole)
        box.setDefaultButton(no)
        box.exec()
        if box.clickedButton() is not yes:
            return
        self._run_bg(
            lambda: self._manager.terminate_game_processes(1500),
            self._game_closed,
            self._action_failed,
        )

    def _game_closed(self, result) -> None:
        if result.access_denied and result.remaining_main:
            self._show_error(
                "部分游戏进程未能结束（可能需要管理员权限）：" + "、".join(result.remaining_main)
            )
        else:
            self._flash("游戏已关闭（结束进程 {} 个）".format(result.stopped))
        self._refresh(False)

    def _open_settings(self) -> None:
        initial = self._settings
        if initial is None:
            base = ManagerOptions.defaults()
            initial = AppSettings.from_options(base)
            initial.china_launch_tier = ""
            initial.global_launch_tier = ""
        dialog = SettingsDialog(initial, self)
        if dialog.exec() == SettingsDialog.DialogCode.Accepted:
            self._flash("设置已保存")
            self._refresh(True)

    # ------------------------------------------------------------------ 窗口行为
    def _on_tray_activated(self, reason) -> None:
        if reason in (QSystemTrayIcon.ActivationReason.Trigger, QSystemTrayIcon.ActivationReason.DoubleClick):
            self._restore_window()

    def _restore_window(self) -> None:
        self.showNormal()
        self.raise_()
        self.activateWindow()

    def _quit_app(self) -> None:
        self._allow_close = True
        if self._tray is not None:
            self._tray.hide()
        self.close()
        QApplication.quit()

    def closeEvent(self, event):  # noqa: N802 - Qt 命名
        if not self._allow_close and self._tray is not None and self._tray.isVisible():
            event.ignore()
            self.hide()
            return
        if self._tray is not None:
            self._tray.hide()
        event.accept()

    def mousePressEvent(self, event):  # noqa: N802
        if event.button() == Qt.MouseButton.LeftButton and event.position().y() <= 110:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()
            event.accept()
            return
        super().mousePressEvent(event)

    def mouseMoveEvent(self, event):  # noqa: N802
        if self._drag_offset is not None and event.buttons() & Qt.MouseButton.LeftButton:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
            event.accept()
            return
        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event):  # noqa: N802
        self._drag_offset = None
        super().mouseReleaseEvent(event)

    def keyPressEvent(self, event):  # noqa: N802
        key = event.key()
        if key == Qt.Key.Key_Left:
            self._select(Region.CHINA)
        elif key == Qt.Key.Key_Right:
            self._select(Region.GLOBAL)
        elif key in (Qt.Key.Key_Return, Qt.Key.Key_Enter, Qt.Key.Key_Space):
            self._on_primary()
        elif key == Qt.Key.Key_F5:
            self._refresh(True)
        else:
            super().keyPressEvent(event)
