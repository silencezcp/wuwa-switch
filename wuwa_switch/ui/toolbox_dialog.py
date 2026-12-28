"""独立工具箱窗口：启动与提醒、下载设置、游玩统计、库街区签到、角色数据、深塔海墟、活动资讯。"""

from __future__ import annotations

import datetime as dt
import time

from PySide6.QtCore import QPoint, QRectF, Qt, QThread, QTimer, QUrl, Signal
from PySide6.QtGui import QColor, QDesktopServices, QFont, QPainter, QPen
from PySide6.QtWidgets import (
    QAbstractItemView,
    QCheckBox,
    QComboBox,
    QDialog,
    QDoubleSpinBox,
    QFrame,
    QHBoxLayout,
    QHeaderView,
    QLabel,
    QLineEdit,
    QListWidget,
    QPlainTextEdit,
    QPushButton,
    QSpinBox,
    QStackedWidget,
    QTableWidget,
    QTableWidgetItem,
    QTextBrowser,
    QVBoxLayout,
    QWidget,
)

from ..toolbox import (
    KujiequClient,
    KuroException,
    KuroStore,
    PlayTimeTracker,
    ToolboxSettings,
    fetch_official_events,
    format_tower_report,
    kuro_refresh_account,
    kuro_sign_account,
)

_QSS = """
QDialog#toolbox { background: #0c1220; }
QLabel { color: #dce6f5; }
QLabel#title { color: #f2f7ff; font-size: 18px; font-weight: bold; }
QLabel#caption { color: #8fa3c2; font-size: 12px; }
QLabel#sectionTitle { color: #cfe0f6; font-size: 14px; font-weight: bold; }
QListWidget#nav { background: #111a2b; border: 1px solid #1f2f48; border-radius: 14px; outline: 0; padding: 8px 4px; color: #9db0cc; font-size: 14px; }
QListWidget#nav::item { height: 44px; padding-left: 14px; border-radius: 10px; margin: 3px 4px; }
QListWidget#nav::item:selected { background: #1f3a57; color: #f2f7ff; }
QListWidget#nav::item:hover:!selected { background: #17263c; color: #d5e3f8; }
QFrame#card { background: #131d30; border: 1px solid #22344f; border-radius: 14px; }
QPushButton { background: #1d3c4e; color: #eaf3ff; border: 1px solid #2d5c70; border-radius: 8px; padding: 7px 16px; font-size: 13px; }
QPushButton:hover { background: #27556d; }
QPushButton:pressed { background: #183545; }
QPushButton:disabled { color: #61738c; background: #162334; border-color: #21324a; }
QPushButton#closeBtn { background: transparent; border: none; color: #9db0cc; font-size: 20px; padding: 2px 10px; }
QPushButton#closeBtn:hover { color: #f2f7ff; background: #26364f; border-radius: 8px; }
QLineEdit, QPlainTextEdit, QTextBrowser, QTableWidget, QComboBox, QSpinBox, QDoubleSpinBox {
    background: #0f1829; color: #e6eefb; border: 1px solid #263a58; border-radius: 8px; padding: 5px 8px;
    selection-background-color: #2c5a78; selection-color: #ffffff;
}
QComboBox QAbstractItemView { background: #0f1829; color: #e6eefb; selection-background-color: #23425c; border: 1px solid #263a58; }
QHeaderView::section { background: #16243a; color: #9db0cc; border: none; padding: 6px; font-weight: bold; }
QTableWidget { gridline-color: #1c2c45; }
QTableWidget::item:selected { background: #23425c; }
QCheckBox { color: #dce6f5; spacing: 8px; }
QScrollBar:vertical { background: #0f1829; width: 10px; border-radius: 5px; }
QScrollBar::handle:vertical { background: #2b405e; border-radius: 5px; min-height: 30px; }
"""


class _Task(QThread):
    ok = Signal(object)
    fail = Signal(str)

    def __init__(self, fn, parent=None):
        super().__init__(parent)
        self._fn = fn

    def run(self) -> None:
        try:
            self.ok.emit(self._fn())
        except Exception as exc:  # noqa: BLE001
            self.fail.emit(str(exc))


_ACTIVE_TASKS: set["_Task"] = set()


class _BarChart(QWidget):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.items: list[tuple[str, int]] = []
        self.setMinimumHeight(180)

    def set_data(self, items: list[tuple[str, int]]) -> None:
        self.items = list(items)
        self.update()

    def paintEvent(self, _event):  # noqa: N802
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing)
        w, h = self.width(), self.height()
        p.fillRect(self.rect(), QColor("#0f1829"))
        if not self.items:
            p.setPen(QColor("#8fa3c2"))
            p.drawText(self.rect(), Qt.AlignmentFlag.AlignCenter, "暂无游玩记录")
            return
        top = 24.0
        bottom = h - 34.0
        left = 44.0
        right = w - 16.0
        p.setPen(QPen(QColor("#24344f"), 1))
        p.drawLine(int(left), int(bottom), int(right), int(bottom))
        maximum = max(v for _, v in self.items) or 1
        count = len(self.items)
        gap = 16.0
        bar_w = max(10.0, (right - left - gap * (count + 1)) / count)
        p.setFont(QFont("Microsoft YaHei UI", 9))
        for i, (label, value) in enumerate(self.items):
            x = left + gap + i * (bar_w + gap)
            bh = (bottom - top) * (value / maximum) if value > 0 else 0.0
            bar = QRectF(x, bottom - bh, bar_w, bh)
            p.setPen(Qt.PenStyle.NoPen)
            p.setBrush(QColor("#35b7a4") if value > 0 else QColor("#1c2c45"))
            p.drawRoundedRect(bar, 4, 4)
            p.setPen(QColor("#a9bcd8"))
            mins = int(round(value / 60.0))
            p.drawText(QRectF(x - 12, bottom - bh - 20, bar_w + 24, 18), Qt.AlignmentFlag.AlignCenter, "{}m".format(mins))
            p.setPen(QColor("#8fa3c2"))
            p.drawText(QRectF(x - 12, bottom + 6, bar_w + 24, 20), Qt.AlignmentFlag.AlignCenter, label)
        p.setPen(QColor("#8fa3c2"))
        p.end()


class _Heatmap(QWidget):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.dates: list[str] = []
        self.heat: list[list[int]] = []
        self.setMinimumHeight(200)

    def set_data(self, dates: list[str], heat: list[list[int]]) -> None:
        self.dates = list(dates)
        self.heat = [list(row) for row in heat]
        self.update()

    def paintEvent(self, _event):  # noqa: N802
        p = QPainter(self)
        p.fillRect(self.rect(), QColor("#0f1829"))
        if not self.heat or len(self.heat) != 7:
            p.setPen(QColor("#8fa3c2"))
            p.drawText(self.rect(), Qt.AlignmentFlag.AlignCenter, "暂无时段数据")
            return
        p.setFont(QFont("Microsoft YaHei UI", 8))
        left = 76.0
        top = 22.0
        cell_w = max(8.0, (self.width() - left - 12.0) / 24.0)
        cell_h = max(10.0, (self.height() - top - 14.0) / 7.0)
        maximum = max(max(row) for row in self.heat) or 1
        for hour in range(24):
            if hour % 3 == 0:
                p.setPen(QColor("#8fa3c2"))
                p.drawText(QRectF(left + hour * cell_w, 2, cell_w * 3, 16), Qt.AlignmentFlag.AlignLeft, "{}h".format(hour))
        for row in range(7):
            if row < len(self.dates):
                p.setPen(QColor("#a9bcd8"))
                p.drawText(QRectF(6, top + row * cell_h, left - 10, cell_h), Qt.AlignmentFlag.AlignVCenter, self.dates[row][5:])
            for hour in range(24):
                value = self.heat[row][hour]
                ratio = value / maximum
                if value <= 0:
                    color = QColor("#18253a")
                else:
                    alpha = int(60 + 195 * min(1.0, ratio))
                    color = QColor(53, 183, 164, alpha)
                p.fillRect(QRectF(left + hour * cell_w, top + row * cell_h, cell_w - 1.5, cell_h - 2.0), color)
        p.end()


class ToolboxDialog(QDialog):
    def __init__(self, manager=None, parent=None):
        super().__init__(parent)
        self.setObjectName("toolbox")
        self.setWindowTitle("鸣潮 · 工具箱")
        self.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog)
        self.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setFixedSize(1200, 740)
        self.setStyleSheet(_QSS)
        self.setFont(QFont("Microsoft YaHei UI", 10))
        self._manager = manager
        self.app_root = manager.options.app_root if manager is not None else None
        if self.app_root is None:
            from ..toolbox import default_app_root

            self.app_root = default_app_root()
        self.settings = ToolboxSettings.load(self.app_root)
        self.store = KuroStore(self.app_root)
        self._tasks: set[_Task] = set()
        self._drag_offset: QPoint | None = None

        outer = QVBoxLayout(self)
        outer.setContentsMargins(20, 14, 20, 14)
        outer.setSpacing(10)

        header = QHBoxLayout()
        title_box = QVBoxLayout()
        title_box.setSpacing(2)
        title = QLabel("工具箱")
        title.setObjectName("title")
        caption = QLabel("启动与提醒 · 下载设置 · 游玩统计 · 库街区签到 · 角色数据 · 深塔海墟 · 活动资讯")
        caption.setObjectName("caption")
        title_box.addWidget(title)
        title_box.addWidget(caption)
        header.addLayout(title_box)
        header.addStretch(1)
        close_btn = QPushButton("✕")
        close_btn.setObjectName("closeBtn")
        close_btn.setFixedSize(38, 34)
        close_btn.setCursor(Qt.CursorShape.PointingHandCursor)
        close_btn.clicked.connect(self.reject)
        header.addWidget(close_btn)
        outer.addLayout(header)

        body = QHBoxLayout()
        body.setSpacing(14)
        self.nav = QListWidget()
        self.nav.setObjectName("nav")
        self.nav.setFixedWidth(176)
        self.nav.setFocusPolicy(Qt.FocusPolicy.NoFocus)
        self.stack = QStackedWidget()
        pages = [
            ("启动与提醒", self._build_launch_page()),
            ("下载设置", self._build_download_page()),
            ("游玩统计", self._build_playtime_page()),
            ("库街区签到", self._build_sign_page()),
            ("角色数据", self._build_role_page()),
            ("深塔海墟", self._build_tower_page()),
            ("活动资讯", self._build_news_page()),
        ]
        for name, page in pages:
            self.nav.addItem(name)
            self.stack.addWidget(page)
        self.nav.currentRowChanged.connect(self._on_nav_changed)
        body.addWidget(self.nav)
        body.addWidget(self.stack, 1)
        outer.addLayout(body, 1)

        footer = QLabel("所有数据仅保存在本机应用目录；库街区接口需要用户自己的登录 token，不会上传到任何第三方服务器。")
        footer.setObjectName("caption")
        outer.addWidget(footer)

        self.nav.setCurrentRow(0)

    # ------------------------------------------------------------------ 通用
    def _card(self) -> tuple[QFrame, QVBoxLayout]:
        frame = QFrame()
        frame.setObjectName("card")
        layout = QVBoxLayout(frame)
        layout.setContentsMargins(18, 16, 18, 16)
        layout.setSpacing(10)
        return frame, layout

    @staticmethod
    def _section(text: str) -> QLabel:
        label = QLabel(text)
        label.setObjectName("sectionTitle")
        return label

    @staticmethod
    def _caption(text: str) -> QLabel:
        label = QLabel(text)
        label.setObjectName("caption")
        label.setWordWrap(True)
        return label

    def _run_task(self, fn, on_ok, on_fail, buttons=()) -> None:
        for btn in buttons:
            btn.setEnabled(False)
        task = _Task(fn)
        _ACTIVE_TASKS.add(task)

        def cleanup():
            for btn in buttons:
                btn.setEnabled(True)
            _ACTIVE_TASKS.discard(task)

        def handle_ok(result):
            cleanup()
            on_ok(result)

        def handle_fail(message):
            cleanup()
            on_fail(message)

        task.ok.connect(handle_ok)
        task.fail.connect(handle_fail)
        task.finished.connect(task.deleteLater)
        task.start()

    def _on_nav_changed(self, index: int) -> None:
        if index < 0:
            return
        self.stack.setCurrentIndex(index)
        page = self.stack.currentWidget()
        if hasattr(page, "on_show"):
            page.on_show()

    def keyPressEvent(self, event):  # noqa: N802
        if event.key() == Qt.Key.Key_Escape:
            self.reject()
            return
        super().keyPressEvent(event)

    def mousePressEvent(self, event):  # noqa: N802
        if event.button() == Qt.MouseButton.LeftButton and event.position().y() < 64:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()
        super().mousePressEvent(event)

    def mouseMoveEvent(self, event):  # noqa: N802
        if self._drag_offset is not None and event.buttons() & Qt.MouseButton.LeftButton:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event):  # noqa: N802
        self._drag_offset = None
        super().mouseReleaseEvent(event)

    # ------------------------------------------------------------------ 启动与提醒
    def _build_launch_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(12)

        card, box = self._card()
        box.addWidget(self._section("游戏启动参数"))
        self.dx11_box = QCheckBox("以 DX11 方式启动游戏（追加 -dx11）")
        self.dx11_box.setChecked(self.settings.use_dx11)
        box.addWidget(self.dx11_box)
        box.addWidget(self._caption("画质档位仍由主界面的启动档位设置决定（-krqlv=uhd/hd/sd），自定义参数里的 -krqlv 会被自动移除，避免冲突。"))
        self.extra_edit = QLineEdit(self.settings.extra_launch_args)
        self.extra_edit.setPlaceholderText("自定义附加参数，例如 -console -fullscreen（可留空）")
        box.addWidget(self.extra_edit)
        row = QHBoxLayout()
        save_launch = QPushButton("保存启动设置")
        save_launch.clicked.connect(self._save_launch)
        row.addWidget(save_launch)
        self.launch_status = self._caption("")
        row.addWidget(self.launch_status, 1)
        box.addLayout(row)
        layout.addWidget(card)

        card2, box2 = self._card()
        box2.addWidget(self._section("消息提醒"))
        self.notify_start = QCheckBox("游戏启动时弹出托盘提醒")
        self.notify_start.setChecked(self.settings.notify_game_start)
        self.notify_stop = QCheckBox("游戏退出时弹出托盘提醒（附本次游玩时长）")
        self.notify_stop.setChecked(self.settings.notify_game_stop)
        self.notify_season = QCheckBox("深塔 / 海墟 / 终焉矩阵赛季剩余不足 3 天时提醒")
        self.notify_season.setChecked(self.settings.notify_season)
        box2.addWidget(self.notify_start)
        box2.addWidget(self.notify_stop)
        box2.addWidget(self.notify_season)
        row2 = QHBoxLayout()
        save_notify = QPushButton("保存提醒设置")
        save_notify.clicked.connect(self._save_notify)
        row2.addWidget(save_notify)
        self.notify_status = self._caption("")
        row2.addWidget(self.notify_status, 1)
        box2.addLayout(row2)
        layout.addWidget(card2)
        layout.addStretch(1)
        return page

    def _save_launch(self) -> None:
        self.settings.use_dx11 = self.dx11_box.isChecked()
        self.settings.extra_launch_args = self.extra_edit.text().strip()
        self.settings.save(self.app_root)
        self.launch_status.setText("已保存，下次直接启动游戏时生效")

    def _save_notify(self) -> None:
        self.settings.notify_game_start = self.notify_start.isChecked()
        self.settings.notify_game_stop = self.notify_stop.isChecked()
        self.settings.notify_season = self.notify_season.isChecked()
        self.settings.save(self.app_root)
        self.notify_status.setText("已保存")

    # ------------------------------------------------------------------ 下载设置
    def _build_download_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        card, box = self._card()
        box.addWidget(self._section("资源下载设置"))
        box.addWidget(self._caption("对档位补全下载与预下载同时生效（需重新开始一次下载任务）。"))
        row = QHBoxLayout()
        row.addWidget(QLabel("并发文件数"))
        self.workers_spin = QSpinBox()
        self.workers_spin.setRange(1, 8)
        self.workers_spin.setValue(self.settings.download_workers)
        row.addWidget(self.workers_spin)
        row.addSpacing(24)
        row.addWidget(QLabel("下载限速"))
        self.limit_spin = QDoubleSpinBox()
        self.limit_spin.setRange(0.0, 200.0)
        self.limit_spin.setDecimals(1)
        self.limit_spin.setSingleStep(0.5)
        self.limit_spin.setSuffix(" MB/s")
        self.limit_spin.setSpecialValueText("不限速")
        self.limit_spin.setValue(self.settings.download_limit_mbps)
        row.addWidget(self.limit_spin)
        row.addStretch(1)
        box.addLayout(row)
        row2 = QHBoxLayout()
        save_dl = QPushButton("保存下载设置")
        save_dl.clicked.connect(self._save_download)
        row2.addWidget(save_dl)
        self.dl_status = self._caption("")
        row2.addWidget(self.dl_status, 1)
        box.addLayout(row2)
        layout.addWidget(card)
        layout.addStretch(1)
        return page

    def _save_download(self) -> None:
        self.settings.download_workers = self.workers_spin.value()
        self.settings.download_limit_mbps = float(self.limit_spin.value())
        self.settings.save(self.app_root)
        self.dl_status.setText("已保存（并发 {}，限速 {}）".format(
            self.settings.download_workers,
            "不限速" if self.settings.download_limit_mbps <= 0 else "{:.1f} MB/s".format(self.settings.download_limit_mbps),
        ))

    # ------------------------------------------------------------------ 游玩统计
    def _build_playtime_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)

        card, box = self._card()
        top = QHBoxLayout()
        box.addWidget(self._section("游玩统计"))
        self.pt_summary = self._caption("")
        box.addWidget(self.pt_summary)
        top.addStretch(1)
        refresh = QPushButton("刷新")
        refresh.clicked.connect(self._refresh_playtime)
        top.addWidget(refresh)
        box.addLayout(top)
        box.addWidget(QLabel("最近 7 天每日游玩时长（分钟）"))
        self.bar_chart = _BarChart()
        box.addWidget(self.bar_chart)
        box.addWidget(QLabel("最近 7 天 × 24 小时时段热力图（颜色越亮游玩越久）"))
        self.heatmap = _Heatmap()
        box.addWidget(self.heatmap)
        layout.addWidget(card, 1)
        page.on_show = self._refresh_playtime
        return page

    def _refresh_playtime(self) -> None:
        try:
            tracker = PlayTimeTracker(self.app_root)
            stats = tracker.stats()
        except Exception as exc:  # noqa: BLE001
            self.pt_summary.setText("读取游玩统计失败：" + str(exc))
            return
        week = sum(stats.last7_seconds)
        self.pt_summary.setText(
            "今日 {} · 最近 7 天 {} · 累计 {}".format(self._fmt_duration(stats.today_seconds), self._fmt_duration(week), self._fmt_duration(stats.total_seconds))
        )
        labels = [d[5:] for d in stats.dates]
        self.bar_chart.set_data(list(zip(labels, stats.last7_seconds)))
        self.heatmap.set_data(stats.dates, stats.heat_seconds)

    @staticmethod
    def _fmt_duration(seconds: int) -> str:
        seconds = int(seconds or 0)
        hours, rem = divmod(seconds, 3600)
        minutes = rem // 60
        if hours:
            return "{} 小时 {} 分钟".format(hours, minutes)
        return "{} 分钟".format(minutes if minutes or seconds <= 0 else 1)

    # ------------------------------------------------------------------ 库街区签到
    def _build_sign_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)

        card, box = self._card()
        box.addWidget(self._section("库街区账号（token 仅保存在本机）"))
        box.addWidget(self._caption("在库街区 App / 网页登录后复制请求头里的 token 粘贴到下方即可；无需密码，也不会保存账号密码。"))
        row = QHBoxLayout()
        self.token_edit = QLineEdit()
        self.token_edit.setPlaceholderText("粘贴库街区 token")
        self.token_edit.setEchoMode(QLineEdit.EchoMode.Password)
        row.addWidget(self.token_edit, 3)
        self.label_edit = QLineEdit()
        self.label_edit.setPlaceholderText("备注（可选，例如 主号）")
        row.addWidget(self.label_edit, 1)
        self.add_btn = QPushButton("添加账号")
        self.add_btn.clicked.connect(self._add_account)
        row.addWidget(self.add_btn)
        box.addLayout(row)

        self.accounts_table = QTableWidget(0, 3)
        self.accounts_table.setHorizontalHeaderLabels(["账号", "鸣潮角色", "Token"])
        self.accounts_table.horizontalHeader().setSectionResizeMode(0, QHeaderView.ResizeMode.ResizeToContents)
        self.accounts_table.horizontalHeader().setSectionResizeMode(1, QHeaderView.ResizeMode.Stretch)
        self.accounts_table.horizontalHeader().setSectionResizeMode(2, QHeaderView.ResizeMode.ResizeToContents)
        self.accounts_table.verticalHeader().setVisible(False)
        self.accounts_table.setSelectionBehavior(QAbstractItemView.SelectionBehavior.SelectRows)
        self.accounts_table.setSelectionMode(QAbstractItemView.SelectionMode.SingleSelection)
        self.accounts_table.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
        self.accounts_table.setMinimumHeight(130)
        box.addWidget(self.accounts_table)

        row2 = QHBoxLayout()
        self.sign_all_btn = QPushButton("一键签到全部角色")
        self.sign_all_btn.clicked.connect(self._sign_all)
        row2.addWidget(self.sign_all_btn)
        self.refresh_roles_btn = QPushButton("刷新选中账号角色")
        self.refresh_roles_btn.clicked.connect(self._refresh_selected_account)
        row2.addWidget(self.refresh_roles_btn)
        self.remove_account_btn = QPushButton("删除选中账号")
        self.remove_account_btn.clicked.connect(self._remove_account)
        row2.addWidget(self.remove_account_btn)
        row2.addStretch(1)
        box.addLayout(row2)

        row3 = QHBoxLayout()
        self.auto_sign_box = QCheckBox("每日 8:00 自动签到（应用运行时）")
        self.auto_sign_box.setChecked(self.settings.auto_sign_enabled)
        self.auto_sign_box.toggled.connect(self._toggle_auto_sign)
        row3.addWidget(self.auto_sign_box)
        self.sign_status = self._caption("")
        row3.addWidget(self.sign_status, 1)
        box.addLayout(row3)
        layout.addWidget(card)

        log_card, log_box = self._card()
        log_box.addWidget(self._section("签到日志"))
        self.sign_log = QPlainTextEdit()
        self.sign_log.setReadOnly(True)
        self.sign_log.setPlaceholderText("签到结果会显示在这里")
        log_box.addWidget(self.sign_log)
        layout.addWidget(log_card, 1)
        self._reload_accounts_table()
        page.on_show = self._reload_accounts_table
        return page

    def _reload_accounts_table(self) -> None:
        accounts = self.store.accounts
        self.accounts_table.setRowCount(len(accounts))
        for row, account in enumerate(accounts):
            roles = account.get("roles") or []
            names = []
            for role in roles:
                level = role.get("gameLevel") or ""
                names.append("{}{}".format(role.get("roleName") or "?", " Lv." + str(level) if level else ""))
            token = str(account.get("token") or "")
            masked = token[:6] + "…" + token[-4:] if len(token) > 12 else "******"
            values = [account.get("label") or account.get("id") or "", " / ".join(names) or "（未刷新）", masked]
            for col, value in enumerate(values):
                self.accounts_table.setItem(row, col, QTableWidgetItem(value))

    def _selected_account(self) -> dict | None:
        row = self.accounts_table.currentRow()
        if row < 0 or row >= len(self.store.accounts):
            return None
        return self.store.accounts[row]

    def _add_account(self) -> None:
        token = self.token_edit.text().strip()
        label = self.label_edit.text().strip()
        if not token:
            self.sign_status.setText("请先粘贴库街区 token")
            return
        from ..toolbox import KuroStore as _KS, kuro_fetch_roles
        import uuid as _uuid

        probe = {"id": _KS.token_id(token), "token": token, "deviceId": _uuid.uuid4().hex, "label": label}
        existing = self.store.find(probe["id"])
        if existing is not None and existing.get("deviceId"):
            probe["deviceId"] = existing["deviceId"]

        def work():
            roles = kuro_fetch_roles(probe)
            return roles

        def done(roles):
            account = self.store.add(token, label)
            account["deviceId"] = probe["deviceId"]
            account["roles"] = roles
            account["userId"] = str(roles[0].get("userId") or "")
            if not account.get("label"):
                names = [str(r.get("roleName") or "") for r in roles if r.get("roleName")]
                account["label"] = "/".join(names[:2]) or "库街区账号"
            self.store.save()
            self.token_edit.clear()
            self.label_edit.clear()
            self._reload_accounts_table()
            self.sign_status.setText("账号已添加，共 {} 个角色".format(len(roles)))
            self.sign_log.appendPlainText("已添加账号：{}（{} 个角色）".format(account["label"], len(roles)))

        def fail(message):
            self.sign_status.setText("添加失败：" + message)
            self.sign_log.appendPlainText("添加账号失败：" + message)

        self._run_task(work, done, fail, (self.add_btn,))

    def _refresh_selected_account(self) -> None:
        account = self._selected_account()
        if account is None:
            self.sign_status.setText("请先选择一个账号")
            return

        def work():
            refreshed = kuro_refresh_account(self.store, account)
            return list(refreshed.get("roles") or [])

        def done(roles):
            self._reload_accounts_table()
            self.sign_status.setText("已刷新：{} 个角色".format(len(roles)))

        def fail(message):
            self.sign_status.setText("刷新失败：" + message)

        self._run_task(work, done, fail, (self.refresh_roles_btn, self.add_btn))

    def _remove_account(self) -> None:
        account = self._selected_account()
        if account is None:
            self.sign_status.setText("请先选择一个账号")
            return
        self.store.remove(account.get("id") or "")
        self._reload_accounts_table()
        self.sign_status.setText("已删除账号")

    def _sign_all(self) -> None:
        if not self.store.accounts:
            self.sign_status.setText("还没有添加库街区账号")
            return
        accounts = [dict(a) for a in self.store.accounts]

        def work():
            lines: list[str] = []
            for account in accounts:
                label = account.get("label") or "账号"
                lines.append("【{}】".format(label))
                try:
                    if not account.get("roles"):
                        kuro_refresh_account(self.store, account)
                    lines.extend(kuro_sign_account(account))
                except Exception as exc:  # noqa: BLE001
                    lines.append("{}：{}".format(label, exc))
            return lines

        def done(lines):
            self.sign_log.appendPlainText("\n".join(lines))
            ok = sum(1 for line in lines if "签到成功" in line or "今日已签到" in line)
            self.sign_status.setText("签到完成：{} 条成功/已签".format(ok))
            self._reload_accounts_table()

        def fail(message):
            self.sign_status.setText("签到失败：" + message)

        self._run_task(work, done, fail, (self.sign_all_btn, self.add_btn))

    def _toggle_auto_sign(self, checked: bool) -> None:
        self.settings.auto_sign_enabled = bool(checked)
        self.settings.save(self.app_root)
        self.sign_status.setText("已开启每日 8:00 自动签到" if checked else "已关闭自动签到")

    # ------------------------------------------------------------------ 账号/角色选择器复用
    def _fill_account_roles(self, account_combo: QComboBox, role_combo: QComboBox, keep: bool = False) -> None:
        current_id = account_combo.currentData() if keep else None
        account_combo.blockSignals(True)
        account_combo.clear()
        for account in self.store.accounts:
            account_combo.addItem(account.get("label") or account.get("id") or "账号", account.get("id"))
        if current_id:
            idx = account_combo.findData(current_id)
            if idx >= 0:
                account_combo.setCurrentIndex(idx)
        account_combo.blockSignals(False)
        self._sync_role_combo(account_combo, role_combo)

    def _sync_role_combo(self, account_combo: QComboBox, role_combo: QComboBox) -> None:
        role_combo.clear()
        account = self.store.find(account_combo.currentData() or "")
        if account is None:
            return
        for role in account.get("roles") or []:
            text = "{} Lv.{}".format(role.get("roleName") or "角色", role.get("gameLevel") or "-")
            role_combo.addItem(text, role)

    def _selected_role(self, account_combo: QComboBox, role_combo: QComboBox):
        account = self.store.find(account_combo.currentData() or "")
        role = role_combo.currentData()
        if account is None or not isinstance(role, dict):
            return None, None
        return account, role

    # ------------------------------------------------------------------ 角色数据
    def _build_role_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)
        card, box = self._card()
        box.addWidget(self._section("角色养成数据（库街区数据中心）"))
        row = QHBoxLayout()
        row.addWidget(QLabel("账号"))
        self.role_account_combo = QComboBox()
        self.role_account_combo.setMinimumWidth(180)
        self.role_account_combo.currentIndexChanged.connect(lambda _i: self._sync_role_combo(self.role_account_combo, self.role_role_combo))
        row.addWidget(self.role_account_combo)
        row.addWidget(QLabel("角色"))
        self.role_role_combo = QComboBox()
        self.role_role_combo.setMinimumWidth(160)
        row.addWidget(self.role_role_combo)
        self.sync_role_btn = QPushButton("同步角色数据")
        self.sync_role_btn.clicked.connect(self._sync_role_data)
        row.addWidget(self.sync_role_btn)
        row.addStretch(1)
        box.addLayout(row)
        self.role_summary = self._caption("先在上方选择账号与角色，再点击同步。")
        box.addWidget(self.role_summary)
        layout.addWidget(card)

        table_card, table_box = self._card()
        self.role_table = QTableWidget(0, 7)
        self.role_table.setHorizontalHeaderLabels(["角色", "等级", "星级", "属性", "武器", "共鸣链", "突破"])
        self.role_table.verticalHeader().setVisible(False)
        self.role_table.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
        self.role_table.horizontalHeader().setSectionResizeMode(0, QHeaderView.ResizeMode.Stretch)
        table_box.addWidget(self.role_table)
        layout.addWidget(table_card, 1)
        page.on_show = self._refresh_role_page
        return page

    def _refresh_role_page(self) -> None:
        self._fill_account_roles(self.role_account_combo, self.role_role_combo, keep=True)

    def _sync_role_data(self) -> None:
        account, role = self._selected_role(self.role_account_combo, self.role_role_combo)
        if account is None or role is None:
            self.role_summary.setText("请先添加库街区账号并选择角色")
            return
        account = dict(account)
        role = dict(role)

        def work():
            client = KujiequClient(account, role)
            client.request_access()
            rows = client.role_list()
            return rows

        def done(rows):
            self.role_table.setRowCount(len(rows))
            star5 = 0
            for r, item in enumerate(rows):
                star = int(item.get("starLevel") or 0)
                if star >= 5:
                    star5 += 1
                values = [
                    str(item.get("roleName") or ""),
                    str(item.get("level") or ""),
                    "★" * star if star else str(item.get("starLevel") or ""),
                    str(item.get("attributeName") or ""),
                    str(item.get("weaponTypeName") or ""),
                    str(item.get("chainUnlockNum") or 0),
                    str(item.get("breach") or ""),
                ]
                for col, value in enumerate(values):
                    self.role_table.setItem(r, col, QTableWidgetItem(value))
            self.role_summary.setText("共 {} 名角色，其中五星 {} 名".format(len(rows), star5))

        def fail(message):
            self.role_summary.setText("同步失败：" + message)

        self._run_task(work, done, fail, (self.sync_role_btn,))

    # ------------------------------------------------------------------ 深塔海墟
    def _build_tower_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)
        card, box = self._card()
        box.addWidget(self._section("深塔 / 终焉矩阵 / 再生海域 / 全息战略 / 地图探索度"))
        row = QHBoxLayout()
        row.addWidget(QLabel("账号"))
        self.tower_account_combo = QComboBox()
        self.tower_account_combo.setMinimumWidth(180)
        self.tower_account_combo.currentIndexChanged.connect(lambda _i: self._sync_role_combo(self.tower_account_combo, self.tower_role_combo))
        row.addWidget(self.tower_account_combo)
        row.addWidget(QLabel("角色"))
        self.tower_role_combo = QComboBox()
        self.tower_role_combo.setMinimumWidth(160)
        row.addWidget(self.tower_role_combo)
        self.tower_btn = QPushButton("获取深塔海墟数据")
        self.tower_btn.clicked.connect(self._fetch_tower)
        row.addWidget(self.tower_btn)
        row.addStretch(1)
        box.addLayout(row)
        self.tower_status = self._caption("数据来自库街区数据中心，接口调用间隔约 0.5 秒以降低风控概率。")
        box.addWidget(self.tower_status)
        layout.addWidget(card)

        result_card, result_box = self._card()
        self.tower_text = QTextBrowser()
        self.tower_text.setPlaceholderText("点击「获取深塔海墟数据」后在此展示")
        result_box.addWidget(self.tower_text)
        layout.addWidget(result_card, 1)
        page.on_show = self._refresh_tower_page
        return page

    def _refresh_tower_page(self) -> None:
        self._fill_account_roles(self.tower_account_combo, self.tower_role_combo, keep=True)

    def _fetch_tower(self) -> None:
        account, role = self._selected_role(self.tower_account_combo, self.tower_role_combo)
        if account is None or role is None:
            self.tower_status.setText("请先添加库街区账号并选择角色")
            return
        account = dict(account)
        role = dict(role)

        def work():
            client = KujiequClient(account, role)
            client.request_access()
            errors: list[str] = []

            def safe(label, fn):
                try:
                    return fn()
                except Exception as exc:  # noqa: BLE001
                    errors.append("{}：{}".format(label, exc))
                    return None

            tower = safe("逆境深塔", client.tower)
            time.sleep(0.4)
            new_tower = safe("终焉矩阵", client.new_tower)
            time.sleep(0.4)
            slash = safe("再生海域", client.slash)
            time.sleep(0.4)
            hologram = safe("全息战略", client.challenge_index)
            time.sleep(0.4)
            explore = safe("地图探索度", client.explore_index)
            text, warning = format_tower_report(tower, new_tower, slash, hologram, explore)
            if errors:
                text += "\n\n【部分接口获取失败】\n" + "\n".join(errors)
            return text, warning

        def done(result):
            text, warning = result
            self.tower_text.setPlainText(text)
            self.tower_status.setText("获取完成")
            if warning:
                self._maybe_notify_season(warning)

        def fail(message):
            self.tower_status.setText("获取失败：" + message)
            self.tower_text.setPlainText("获取失败：" + message)

        self._run_task(work, done, fail, (self.tower_btn,))

    def _maybe_notify_season(self, warning: str) -> None:
        self.settings = ToolboxSettings.load(self.app_root)
        if not self.settings.notify_season:
            return
        today = dt.date.today().isoformat()
        if getattr(self.settings, "last_season_notify", "") == today:
            return
        tray = getattr(self.parent(), "_tray", None)
        if tray is not None:
            try:
                from PySide6.QtWidgets import QSystemTrayIcon

                tray.showMessage("鸣潮 · 赛季提醒", warning, QSystemTrayIcon.MessageIcon.Information, 5000)
            except Exception:
                pass
        try:
            setattr(self.settings, "last_season_notify", today)
        except Exception:
            pass
        self.settings.save(self.app_root)

    # ------------------------------------------------------------------ 活动资讯
    def _build_news_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)
        card, box = self._card()
        box.addWidget(self._section("库街区官方活动 / 资讯 / 公告（免登录）"))
        row = QHBoxLayout()
        self.news_type = QComboBox()
        self.news_type.addItem("活动", 1)
        self.news_type.addItem("资讯", 2)
        self.news_type.addItem("公告", 3)
        row.addWidget(self.news_type)
        self.news_btn = QPushButton("刷新列表")
        self.news_btn.clicked.connect(self._fetch_news)
        row.addWidget(self.news_btn)
        self.news_status = self._caption("双击条目可在浏览器中打开库街区帖子")
        row.addWidget(self.news_status, 1)
        box.addLayout(row)
        layout.addWidget(card)

        table_card, table_box = self._card()
        self.news_table = QTableWidget(0, 2)
        self.news_table.setHorizontalHeaderLabels(["标题", "发布时间"])
        self.news_table.verticalHeader().setVisible(False)
        self.news_table.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
        self.news_table.setSelectionBehavior(QAbstractItemView.SelectionBehavior.SelectRows)
        self.news_table.horizontalHeader().setSectionResizeMode(0, QHeaderView.ResizeMode.Stretch)
        self.news_table.horizontalHeader().setSectionResizeMode(1, QHeaderView.ResizeMode.ResizeToContents)
        self.news_table.cellDoubleClicked.connect(self._open_news_row)
        table_box.addWidget(self.news_table)
        layout.addWidget(table_card, 1)
        self._news_items: list[dict] = []
        page.on_show = lambda: self._fetch_news() if not self._news_items else None
        return page

    def _fetch_news(self) -> None:
        event_type = int(self.news_type.currentData() or 1)

        def work():
            return fetch_official_events(event_type, 15)

        def done(items):
            self._news_items = list(items)
            self.news_table.setRowCount(len(items))
            for row, item in enumerate(items):
                self.news_table.setItem(row, 0, QTableWidgetItem(item.get("title") or ""))
                self.news_table.setItem(row, 1, QTableWidgetItem(item.get("time") or ""))
            self.news_status.setText("共 {} 条，双击可在浏览器打开".format(len(items)))

        def fail(message):
            self.news_status.setText("获取失败：" + message)

        self._run_task(work, done, fail, (self.news_btn,))

    def _open_news_row(self, row: int, _col: int) -> None:
        if 0 <= row < len(self._news_items):
            url = self._news_items[row].get("url") or ""
            if url:
                QDesktopServices.openUrl(QUrl(url))
