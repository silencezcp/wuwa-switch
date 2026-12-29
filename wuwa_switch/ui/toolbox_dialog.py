"""独立「工具箱」窗口：卡片式半透明面板，整合启动器增强、下载、游玩统计、国服账号/签到/角色/深塔/资讯。"""

from __future__ import annotations

import datetime as dt
import time

from PySide6.QtCore import QPoint, QRectF, QSize, Qt, QThread, QTimer, QUrl, Signal
from PySide6.QtGui import QBrush, QColor, QDesktopServices, QFont, QIcon, QLinearGradient, QPainter, QPen, QPixmap
from PySide6.QtWidgets import (
    QAbstractItemView,
    QCheckBox,
    QComboBox,
    QDialog,
    QDoubleSpinBox,
    QFrame,
    QGridLayout,
    QHBoxLayout,
    QHeaderView,
    QLabel,
    QLineEdit,
    QListView,
    QPlainTextEdit,
    QProgressBar,
    QPushButton,
    QScrollArea,
    QSpinBox,
    QStackedWidget,
    QStyledItemDelegate,
    QTableWidget,
    QTableWidgetItem,
    QTextBrowser,
    QVBoxLayout,
    QWidget,
)

from ..core import ManagerOptions
from ..gacha_icons import get_icons
from ..region import Region
from ..toolbox import (
    KujiequClient,
    KuroStore,
    PlayTimeTracker,
    ToolboxSettings,
    detect_upscalers,
    fetch_official_events,
    format_tower_report,
    kuro_login_complete,
    kuro_refresh_account,
    kuro_sign_account,
    kuro_web_login,
    save_tower_history,
)

_QSS = """
QDialog#toolbox { background: transparent; }
QDialog#kuroLogin { background-color: #101a2c; }
QLabel { color: #dce6f5; background: transparent; }
QLabel#title { color: #f4f8ff; font-size: 20px; font-weight: bold; }
QLabel#caption { color: #93a8c7; font-size: 12px; }
QLabel#sectionTitle { color: #dbe8fa; font-size: 14px; font-weight: bold; }
QLabel#backBtn { color: #bfe6ff; font-size: 13px; }
QFrame#glassPanel { background-color: rgba(15, 24, 42, 0.55); border: 1px solid rgba(130, 175, 240, 0.22); border-radius: 18px; }
QFrame#card { background-color: rgba(18, 29, 50, 0.52); border: 1px solid rgba(122, 168, 230, 0.22); border-radius: 14px; }
QFrame#featureCard { background-color: rgba(21, 34, 58, 0.50); border: 1px solid rgba(122, 172, 235, 0.24); border-radius: 16px; }
QFrame#featureCard:hover { background-color: rgba(38, 62, 96, 0.66); border-color: rgba(120, 212, 238, 0.62); }
QLabel#cardTitle { color: #f2f7ff; font-size: 16px; font-weight: bold; }
QLabel#cardDesc { color: #9db2d0; font-size: 12px; }
QLabel#cardStatus { color: #6fd8c6; font-size: 12px; }
QLabel#cardTag { color: #a9def2; font-size: 11px; background-color: rgba(54, 108, 138, 0.42); border: 1px solid rgba(110, 190, 220, 0.35); border-radius: 10px; padding: 2px 9px; }
QLabel#cardArrow { color: rgba(190, 218, 248, 0.7); font-size: 18px; }
QPushButton { background-color: rgba(28, 62, 82, 0.72); color: #eaf3ff; border: 1px solid rgba(78, 150, 180, 0.7); border-radius: 8px; padding: 7px 16px; font-size: 13px; }
QPushButton:hover { background-color: rgba(42, 94, 118, 0.85); }
QPushButton:pressed { background-color: rgba(24, 54, 72, 0.9); }
QPushButton:disabled { color: #64768f; background-color: rgba(22, 36, 54, 0.55); border-color: rgba(52, 74, 104, 0.6); }
QPushButton#closeBtn { background-color: transparent; border: none; color: #9db0cc; font-size: 20px; padding: 2px 10px; }
QPushButton#closeBtn:hover { color: #f2f7ff; background-color: rgba(50, 70, 100, 0.6); border-radius: 8px; }
QPushButton#backBtn { background-color: transparent; border: none; color: #bfe6ff; padding: 4px 8px; }
QPushButton#backBtn:hover { color: #ffffff; background-color: rgba(50, 80, 110, 0.45); border-radius: 8px; }
QLineEdit, QPlainTextEdit, QTextBrowser, QTableWidget, QSpinBox, QDoubleSpinBox {
    background-color: rgba(9, 16, 29, 0.62); color: #e6eefb; border: 1px solid rgba(84, 124, 174, 0.55); border-radius: 8px; padding: 5px 8px;
    selection-background-color: #2c5a78; selection-color: #ffffff;
}
QComboBox { background-color: rgba(9, 16, 29, 0.78); color: #e6eefb; border: 1px solid rgba(84, 124, 174, 0.62); border-radius: 10px; padding: 6px 38px 6px 14px; min-height: 26px; font-size: 13px; }
QComboBox:hover { border-color: rgba(120, 200, 255, 0.78); background-color: rgba(16, 28, 48, 0.88); }
QComboBox:focus { border-color: rgba(120, 210, 255, 0.95); }
QComboBox::drop-down { border: none; width: 36px; background: transparent; }
QComboBox::down-arrow { image: none; width: 0; height: 0; }
QHeaderView::section { background-color: rgba(24, 40, 64, 0.72); color: #a7bad6; border: none; padding: 6px; font-weight: bold; }
QTableWidget { gridline-color: rgba(50, 74, 108, 0.6); }
QTableWidget::item:selected { background-color: rgba(44, 84, 118, 0.75); }
QTableWidget::item { background: transparent; padding: 4px 8px; }
QCheckBox { color: #dce6f5; spacing: 8px; }
QScrollArea { background: transparent; border: none; }
QScrollBar:vertical { background: rgba(12, 20, 34, 0.5); width: 10px; border-radius: 5px; }
QScrollBar::handle:vertical { background-color: rgba(70, 104, 148, 0.8); border-radius: 5px; min-height: 30px; }
QScrollArea > QWidget > QWidget { background: transparent; }
"""

CARD_DEFS = [
    ("launch", "启动与提醒", "DX11 / 自定义启动参数 / 游戏启停托盘提醒 / 深塔赛季临期提醒", "国服"),
    ("launcher", "启动器增强", "启动文件、启动后最小化与结束恢复、DLSS / XeSS 版本检测、预下载与资源校验快捷入口", "国服"),
    ("download", "下载设置", "并发文件数、下载限速、当前下载任务暂停 / 继续", "下载"),
    ("playtime", "游玩统计", "今日 / 近 7 天 / 累计时长、7×24 时段热力格、时段偏好与最近游玩记录", ""),
    ("account", "国服实时账号", "官方启动器实时数据：结晶波片 / 结晶单质 / 活跃度 / 先约电台，带恢复倒计时", "国服"),
    ("sign", "库街区签到", "官方网页手机验证码登录、鸣潮角色一键签到、每日 8:00 自动签到", "国服"),
    ("roles", "角色数据", "库街区数据中心同步角色等级、星级、属性、武器、共鸣链与突破", "国服"),
    ("tower", "深塔海墟", "逆境深塔 / 终焉矩阵 / 再生海域 / 全息战略 / 地图探索度与往期记录", "国服"),
    ("news", "活动资讯", "库街区官方活动 / 资讯 / 公告，双击在浏览器打开", "国服"),
]


class _Task(QThread):
    ok = Signal(object)
    fail = Signal(str)

    def __init__(self, fn):
        super().__init__()
        self._fn = fn

    def run(self) -> None:
        try:
            self.ok.emit(self._fn())
        except Exception as exc:  # noqa: BLE001
            self.fail.emit(str(exc))


_ACTIVE_TASKS: set["_Task"] = set()


class _ComboItemDelegate(QStyledItemDelegate):
    """下拉列表选项：统一大行高，便于点击。"""

    def sizeHint(self, option, index):  # noqa: N802
        size = super().sizeHint(option, index)
        size.setHeight(40)
        return size


class GlassComboBox(QComboBox):
    """统一风格的大尺寸下拉框：深色圆角弹出列表、更高选项行、清晰悬停与选中态。"""

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setMinimumHeight(40)
        self.setMaxVisibleItems(9)
        self.setSizeAdjustPolicy(QComboBox.SizeAdjustPolicy.AdjustToMinimumContentsLengthWithIcon)
        self.setMinimumContentsLength(8)
        view = QListView(self)
        view.setItemDelegate(_ComboItemDelegate(view))
        view.setSpacing(2)
        view.setMouseTracking(True)
        view.setUniformItemSizes(True)
        view.setStyleSheet(
            "QListView { background-color: #0f1c30; border: 1px solid rgba(110, 165, 230, 0.55); border-radius: 10px;"
            " padding: 6px; outline: 0; color: #e6eefb; font-size: 13px; }"
            "QListView::item { min-height: 38px; padding: 4px 12px; border-radius: 7px; }"
            "QListView::item:hover { background-color: rgba(44, 94, 126, 0.72); }"
            "QListView::item:selected { background-color: rgba(49, 122, 156, 0.88); color: #ffffff; }"
        )
        self.setView(view)
        self._style_popup()

    def _style_popup(self) -> None:
        view = self.view()
        if view is None:
            return
        popup = view.window()
        try:
            popup.setWindowFlag(Qt.WindowType.FramelessWindowHint, True)
            popup.setWindowFlag(Qt.WindowType.NoDropShadowWindowHint, True)
            popup.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground, True)
            popup.setStyleSheet("background: transparent; border: none;")
        except Exception:
            pass

    def showPopup(self) -> None:  # noqa: N802
        self._style_popup()
        view = self.view()
        width = max(self.width(), 180)
        if view is not None:
            view.setMinimumWidth(width)
        super().showPopup()
        if view is not None:
            try:
                popup = view.window()
                popup.resize(max(popup.width(), width), popup.height())
            except Exception:
                pass

    def paintEvent(self, event):  # noqa: N802
        super().paintEvent(event)
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing)
        pen = QPen(QColor("#bfe6ff"), 1.8)
        pen.setCapStyle(Qt.PenCapStyle.RoundCap)
        pen.setJoinStyle(Qt.PenJoinStyle.RoundJoin)
        p.setPen(pen)
        cx = self.width() - 19
        cy = self.height() // 2 + 1
        p.drawLine(cx - 4, cy - 2, cx, cy + 2)
        p.drawLine(cx, cy + 2, cx + 4, cy - 2)
        p.end()


class _SortItem(QTableWidgetItem):
    """表格排序项：按传入数值/文本键排序，显示内容不变。"""

    def __init__(self, text: str, sort_key=None, align=None):
        super().__init__(str(text))
        self._sort_key = sort_key if sort_key is not None else str(text)
        if align is not None:
            self.setTextAlignment(align)

    def __lt__(self, other):
        left = self._sort_key
        right = getattr(other, "_sort_key", other.text())
        try:
            return left < right
        except TypeError:
            return str(left) < str(right)


_TOWER_PANEL_QSS = """
QFrame#towerSection { background-color: rgba(14, 25, 44, 0.74); border: 1px solid rgba(105, 150, 215, 0.24); border-radius: 14px; }
QFrame#towerRow { background-color: rgba(255, 255, 255, 0.035); border: 1px solid rgba(120, 160, 220, 0.12); border-radius: 9px; }
QProgressBar { background-color: rgba(255, 255, 255, 0.07); border: none; border-radius: 4px; }
QProgressBar::chunk { border-radius: 4px; background-color: #4fd1c5; }
QLabel#towerMuted { color: #8fa4c4; font-size: 12px; }
QLabel#towerChip { color: #cfe3ff; background-color: rgba(55, 95, 140, 0.24); border: 1px solid rgba(110, 160, 220, 0.22); border-radius: 8px; padding: 2px 8px; font-size: 11px; }
"""


def _to_float(value, default: float = 0.0) -> float:
    try:
        return float(value)
    except (TypeError, ValueError):
        return default


def _to_int(value, default: int = 0) -> int:
    try:
        return int(value)
    except (TypeError, ValueError):
        return default


class TowerReportPanel(QScrollArea):
    """深塔海墟可视化面板：分区卡片 + 进度条 + 徽章，替代大段纯文本。"""

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setWidgetResizable(True)
        self.setFrameShape(QFrame.Shape.NoFrame)
        self.setStyleSheet(_TOWER_PANEL_QSS)
        self._has_report = False
        self._content = QWidget()
        self._content.setObjectName("towerContent")
        self._layout = QVBoxLayout(self._content)
        self._layout.setContentsMargins(4, 4, 10, 6)
        self._layout.setSpacing(12)
        self._layout.setAlignment(Qt.AlignmentFlag.AlignTop)
        self.setWidget(self._content)
        self.show_placeholder("点击「获取深塔海墟数据」后在此展示")

    def has_report(self) -> bool:
        return self._has_report

    def _clear(self) -> None:
        while self._layout.count():
            item = self._layout.takeAt(0)
            widget = item.widget()
            if widget is not None:
                widget.hide()
                widget.setParent(None)
                widget.deleteLater()

    @staticmethod
    def _muted(text: str, wrap: bool = True) -> QLabel:
        label = QLabel(text)
        label.setObjectName("towerMuted")
        label.setWordWrap(wrap)
        return label

    def _section(self, title: str, accent: str, subtitle: str = "", badge: str = ""):
        frame = QFrame()
        frame.setObjectName("towerSection")
        body = QVBoxLayout(frame)
        body.setContentsMargins(16, 14, 16, 14)
        body.setSpacing(10)
        head = QHBoxLayout()
        head.setSpacing(9)
        bar = QFrame()
        bar.setFixedSize(4, 18)
        bar.setStyleSheet("background-color: {}; border-radius: 2px;".format(accent))
        head.addWidget(bar)
        title_label = QLabel(title)
        title_label.setStyleSheet("color: {}; font-size: 15px; font-weight: bold; background: transparent;".format(accent))
        head.addWidget(title_label)
        if badge:
            badge_label = QLabel(badge)
            badge_label.setStyleSheet(
                "color: #e7f1ff; background-color: rgba(62, 108, 152, 0.34);"
                " border: 1px solid rgba(112, 168, 230, 0.28); border-radius: 10px;"
                " padding: 2px 9px; font-size: 11px;"
            )
            head.addWidget(badge_label)
        head.addStretch(1)
        if subtitle:
            sub = QLabel(subtitle)
            sub.setStyleSheet("color: #93a8c7; font-size: 12px; background: transparent;")
            head.addWidget(sub)
        body.addLayout(head)
        return frame, body

    @staticmethod
    def _top_row() -> QFrame:
        row = QFrame()
        row.setObjectName("towerRow")
        return row

    def _bar(self, value: float, maximum: float, color: str, height: int = 8) -> QProgressBar:
        bar = QProgressBar()
        bar.setTextVisible(False)
        top = max(1, int(round(maximum)))
        bar.setRange(0, top)
        bar.setValue(max(0, min(top, int(round(value)))))
        bar.setFixedHeight(height)
        bar.setStyleSheet(
            "QProgressBar {{ background-color: rgba(255, 255, 255, 0.07); border: none; border-radius: {}px; }}"
            "QProgressBar::chunk {{ border-radius: {}px; background-color: {}; }}".format(height // 2, height // 2, color)
        )
        return bar

    def show_placeholder(self, text: str, history=None) -> None:
        self._has_report = False
        self._clear()
        tip = self._muted(text)
        tip.setStyleSheet("color: #8fa4c4; font-size: 13px; padding: 8px 4px;")
        self._layout.addWidget(tip)
        if history:
            self._layout.addWidget(self._build_history(history))

    def show_error(self, message: str) -> None:
        self._has_report = False
        self._clear()
        label = QLabel("获取失败：" + message)
        label.setWordWrap(True)
        label.setStyleSheet(
            "color: #ffb3a6; background-color: rgba(160, 56, 48, 0.22);"
            " border: 1px solid rgba(255, 120, 100, 0.35); border-radius: 10px; padding: 10px 12px;"
        )
        self._layout.addWidget(label)

    def set_data(self, tower, new_tower, slash, hologram, explore, errors=(), warning: str = "", history=None) -> None:
        self._has_report = True
        self._clear()
        if warning:
            warn = QLabel("⏳ " + warning)
            warn.setWordWrap(True)
            warn.setStyleSheet(
                "color: #ffe0a3; background-color: rgba(160, 112, 32, 0.22);"
                " border: 1px solid rgba(255, 190, 90, 0.35); border-radius: 10px; padding: 8px 12px;"
            )
            self._layout.addWidget(warn)
        if errors:
            err = QLabel("部分数据获取失败：\n" + "\n".join(errors))
            err.setWordWrap(True)
            err.setStyleSheet(
                "color: #ffc0b5; background-color: rgba(150, 55, 48, 0.18);"
                " border: 1px solid rgba(255, 120, 100, 0.28); border-radius: 10px; padding: 8px 12px;"
            )
            self._layout.addWidget(err)
        self._layout.addWidget(self._build_tower(tower))
        self._layout.addWidget(self._build_new_tower(new_tower))
        self._layout.addWidget(self._build_slash(slash))
        self._layout.addWidget(self._build_hologram(hologram))
        self._layout.addWidget(self._build_explore(explore))
        if history:
            self._layout.addWidget(self._build_history(history))

    @staticmethod
    def _remaining(millis) -> str:
        from ..toolbox import format_remaining

        return format_remaining(millis)

    def _build_tower(self, tower) -> QFrame:
        accent = "#f2c56b"
        locked = not isinstance(tower, dict) or (tower.get("isUnlock") is False and not tower.get("difficultyList"))
        diffs = []
        total_star = total_max = 0
        if isinstance(tower, dict):
            diffs = [d for d in (tower.get("difficultyList") or []) if isinstance(d, dict)]
            diffs.sort(key=lambda d: (0 if _to_int(d.get("difficulty")) == 3 else 1, -_to_int(d.get("difficulty"))))
            for diff in diffs:
                for area in diff.get("towerAreaList") or []:
                    if isinstance(area, dict):
                        total_star += _to_int(area.get("star"))
                        total_max += _to_int(area.get("maxStar"))
        subtitle = self._remaining(tower.get("seasonEndTime")) if isinstance(tower, dict) else ""
        badge = "{} / {} ★".format(total_star, total_max) if total_max else ""
        frame, body = self._section("逆境深塔", accent, subtitle=subtitle, badge=badge)
        if locked or not diffs:
            body.addWidget(self._muted("未解锁或本期暂无记录"))
            return frame
        for diff in diffs:
            diff_label = QLabel(str(diff.get("difficultyName") or "难度 {}".format(diff.get("difficulty"))))
            diff_label.setStyleSheet("color: #a9c7ef; font-size: 12px; font-weight: bold; background: transparent; padding-top: 2px;")
            body.addWidget(diff_label)
            for area in diff.get("towerAreaList") or []:
                if not isinstance(area, dict):
                    continue
                star = _to_int(area.get("star"))
                max_star = _to_int(area.get("maxStar"))
                row = self._top_row()
                row_layout = QVBoxLayout(row)
                row_layout.setContentsMargins(11, 8, 11, 8)
                row_layout.setSpacing(6)
                top = QHBoxLayout()
                name = QLabel(str(area.get("areaName") or "区域"))
                name.setStyleSheet("color: #e9f2ff; font-size: 13px; font-weight: bold; background: transparent;")
                top.addWidget(name)
                top.addStretch(1)
                full = max_star > 0 and star >= max_star
                star_label = QLabel("{} / {} ★".format(star, max_star))
                star_label.setStyleSheet(
                    "color: {}; font-size: 12px; font-weight: bold; background: transparent;".format(accent if full else "#9fb8d8")
                )
                top.addWidget(star_label)
                row_layout.addLayout(top)
                row_layout.addWidget(self._bar(star, max_star, accent if full else "#5b9bd5"))
                floors = sorted(
                    [f for f in (area.get("floorList") or []) if isinstance(f, dict)],
                    key=lambda f: _to_int(f.get("floor")),
                )
                if floors:
                    chips = QHBoxLayout()
                    chips.setSpacing(6)
                    for floor in floors:
                        floor_star = _to_int(floor.get("star"))
                        chip = QLabel("第{}层 ★{}".format(floor.get("floor", 0), floor_star))
                        chip.setStyleSheet(
                            "color: {}; background-color: rgba({}); border: 1px solid rgba(120, 170, 230, 0.2);"
                            " border-radius: 7px; padding: 2px 8px; font-size: 11px;".format(
                                "#ffe2a3" if floor_star >= 3 else "#b6c8e3",
                                "150, 112, 40, 0.30" if floor_star >= 3 else "55, 95, 140, 0.22",
                            )
                        )
                        chips.addWidget(chip)
                    chips.addStretch(1)
                    row_layout.addLayout(chips)
                body.addWidget(row)
        return frame

    def _build_new_tower(self, new_tower) -> QFrame:
        accent = "#a78bfa"
        locked = not isinstance(new_tower, dict) or new_tower.get("isUnlock") is False
        modes = []
        if isinstance(new_tower, dict):
            modes = [m for m in (new_tower.get("modeDetails") or []) if isinstance(m, dict)]
        subtitle = self._remaining(new_tower.get("endTime")) if isinstance(new_tower, dict) else ""
        frame, body = self._section("终焉矩阵", accent, subtitle=subtitle)
        if locked:
            body.addWidget(self._muted("未解锁或本期暂无记录"))
            return frame
        if not modes:
            body.addWidget(self._muted("暂无通关记录"))
            return frame
        for mode in modes:
            mode_id = _to_int(mode.get("modeId"))
            name = {0: "稳态", 1: "奇点"}.get(mode_id, "模式 {}".format(mode.get("modeId")))
            score = _to_int(mode.get("score"))
            passed = _to_int(mode.get("passBoss"))
            total = _to_int(mode.get("bossCount"))
            block = self._top_row()
            block_layout = QVBoxLayout(block)
            block_layout.setContentsMargins(12, 10, 12, 10)
            block_layout.setSpacing(7)
            top = QHBoxLayout()
            name_label = QLabel(name)
            name_label.setStyleSheet("color: #d9ccff; font-size: 13px; font-weight: bold; background: transparent;")
            top.addWidget(name_label)
            top.addStretch(1)
            score_label = QLabel("{:,} 分".format(score))
            score_label.setStyleSheet("color: {}; font-size: 17px; font-weight: bold; background: transparent;".format(accent))
            top.addWidget(score_label)
            pass_label = QLabel("已通过 {}/{}".format(passed, total))
            pass_label.setStyleSheet("color: #9fb8d8; font-size: 12px; background: transparent; padding-left: 8px;")
            top.addWidget(pass_label)
            block_layout.addLayout(top)
            block_layout.addWidget(self._bar(passed, total, accent))
            teams = [t for t in (mode.get("teams") or []) if isinstance(t, dict)]
            if teams:
                chips = QHBoxLayout()
                chips.setSpacing(6)
                for team in teams:
                    chip = QLabel("第{}轮 · {} 分（{}/{}）".format(
                        team.get("round", 0), team.get("score", 0), team.get("passBoss", 0), team.get("bossCount", 0)))
                    chip.setObjectName("towerChip")
                    chips.addWidget(chip)
                chips.addStretch(1)
                block_layout.addLayout(chips)
            body.addWidget(block)
        return frame

    def _build_slash(self, slash) -> QFrame:
        accent = "#56cfe1"
        subtitle = self._remaining(slash.get("seasonEndTime")) if isinstance(slash, dict) else ""
        frame, body = self._section("再生海域（海墟）", accent, subtitle=subtitle)
        if not isinstance(slash, dict):
            body.addWidget(self._muted("未解锁或本期暂无记录"))
            return frame
        diffs = [d for d in (slash.get("difficultyList") or []) if isinstance(d, dict)]
        diffs = [d for d in diffs if _to_int(d.get("difficulty")) in (1, 2)]
        diffs.sort(key=lambda d: -_to_int(d.get("difficulty")))
        if not diffs:
            body.addWidget(self._muted("暂无通关记录"))
            return frame
        rank_colors = {"S": "#ffd76a", "A": "#c4a7ff", "B": "#7fc8ff", "C": "#93a8c7", "D": "#93a8c7"}
        for diff in diffs:
            level = _to_int(diff.get("difficulty"))
            title = "无尽湍渊" if level == 2 else "再生海域"
            all_score = _to_int(diff.get("allScore"))
            max_score = _to_int(diff.get("maxScore"))
            block = self._top_row()
            block_layout = QVBoxLayout(block)
            block_layout.setContentsMargins(12, 10, 12, 10)
            block_layout.setSpacing(7)
            top = QHBoxLayout()
            title_label = QLabel(title)
            title_label.setStyleSheet("color: #a9f0fa; font-size: 13px; font-weight: bold; background: transparent;")
            top.addWidget(title_label)
            top.addStretch(1)
            score_label = QLabel("{:,} / {:,} 分".format(all_score, max_score))
            score_label.setStyleSheet("color: {}; font-size: 15px; font-weight: bold; background: transparent;".format(accent))
            top.addWidget(score_label)
            block_layout.addLayout(top)
            block_layout.addWidget(self._bar(all_score, max_score, accent))
            challenges = sorted(
                [c for c in (diff.get("challengeList") or []) if isinstance(c, dict)],
                key=lambda c: _to_int(c.get("challengeId")),
            )
            for challenge in challenges:
                line = QHBoxLayout()
                line.setSpacing(8)
                rank = str(challenge.get("rank") or "—").upper()
                rank_label = QLabel(rank)
                rank_label.setFixedWidth(26)
                rank_label.setAlignment(Qt.AlignmentFlag.AlignCenter)
                color = rank_colors.get(rank, "#93a8c7")
                rank_label.setStyleSheet(
                    "color: {}; background-color: rgba(255, 255, 255, 0.06); border: 1px solid rgba(140, 175, 230, 0.22);"
                    " border-radius: 6px; padding: 1px 0; font-size: 11px; font-weight: bold;".format(color)
                )
                line.addWidget(rank_label)
                name_label = QLabel("第{}关 · {}".format(challenge.get("challengeId", 0), challenge.get("challengeName") or ""))
                name_label.setStyleSheet("color: #e3eeff; font-size: 12px; background: transparent;")
                line.addWidget(name_label)
                line.addStretch(1)
                halves = [_to_int(h.get("score")) for h in (challenge.get("halfList") or []) if isinstance(h, dict)]
                if halves:
                    half_label = QLabel("上/下半 " + "/".join(str(x) for x in halves))
                    half_label.setStyleSheet("color: #8fa4c4; font-size: 11px; background: transparent;")
                    line.addWidget(half_label)
                score_label = QLabel("{} 分".format(_to_int(challenge.get("score"))))
                score_label.setStyleSheet("color: #d7ecff; font-size: 12px; font-weight: bold; background: transparent;")
                line.addWidget(score_label)
                block_layout.addLayout(line)
            body.addWidget(block)
        return frame

    def _build_hologram(self, hologram) -> QFrame:
        accent = "#ff9a76"
        frame, body = self._section("全息战略", accent)
        if not isinstance(hologram, dict):
            body.addWidget(self._muted("暂无数据"))
            return frame
        groups = [g for g in (hologram.get("challengeList") or []) if isinstance(g, dict)]
        groups.sort(key=lambda g: -_to_int(g.get("sort")))
        seen_boss = set()
        shown = False
        for group in groups:
            country = group.get("country") or {}
            bosses = [b for b in (group.get("indexList") or []) if isinstance(b, dict)]
            bosses.sort(key=lambda b: -_to_int(b.get("sort")))
            bosses = [b for b in bosses if b.get("bossId") not in seen_boss]
            if not bosses:
                continue
            seen_boss.update(b.get("bossId") for b in bosses)
            shown = True
            title = QLabel(str(country.get("countryName") or "地区"))
            title.setStyleSheet("color: #ffc4ae; font-size: 12px; font-weight: bold; background: transparent; padding-top: 2px;")
            body.addWidget(title)
            grid = QGridLayout()
            grid.setHorizontalSpacing(8)
            grid.setVerticalSpacing(7)
            for index, boss in enumerate(bosses):
                level = _to_int(boss.get("difficulty"))
                row = self._top_row()
                row_layout = QHBoxLayout(row)
                row_layout.setContentsMargins(10, 6, 10, 6)
                row_layout.setSpacing(8)
                boss_label = QLabel(str(boss.get("bossName") or "BOSS"))
                boss_label.setStyleSheet("color: #eaf2ff; font-size: 12px; background: transparent;")
                row_layout.addWidget(boss_label)
                row_layout.addStretch(1)
                full = level >= 6
                badge_label = QLabel("通关 {}/6".format(level))
                badge_label.setStyleSheet(
                    "color: {}; font-size: 11px; font-weight: bold; background-color: rgba({});"
                    " border-radius: 7px; padding: 2px 7px;".format(
                        "#ffe2a3" if full else "#b6c8e3",
                        "150, 112, 40, 0.32" if full else "55, 95, 140, 0.22",
                    )
                )
                row_layout.addWidget(badge_label)
                grid.addWidget(row, index // 2, index % 2)
            grid.setColumnStretch(0, 1)
            grid.setColumnStretch(1, 1)
            body.addLayout(grid)
        if not shown:
            body.addWidget(self._muted("暂无数据"))
        return frame

    def _build_explore(self, explore) -> QFrame:
        accent = "#7dd3a8"
        frame, body = self._section("地图探索度", accent)
        if not isinstance(explore, dict):
            body.addWidget(self._muted("暂无数据"))
            return frame
        countries = [c for c in (explore.get("exploreList") or []) if isinstance(c, dict)]
        if not countries:
            body.addWidget(self._muted("暂无数据"))
            return frame
        for entry in countries:
            country = entry.get("country") or {}
            progress = _to_float(entry.get("countryProgress"))
            top = QHBoxLayout()
            name = QLabel(str(country.get("countryName") or "地区"))
            name.setStyleSheet("color: #c8f5df; font-size: 13px; font-weight: bold; background: transparent;")
            top.addWidget(name)
            top.addStretch(1)
            pct = QLabel("{:.1f}%".format(progress))
            pct.setStyleSheet("color: {}; font-size: 14px; font-weight: bold; background: transparent;".format(accent))
            top.addWidget(pct)
            body.addLayout(top)
            body.addWidget(self._bar(progress, 100.0, accent, height=6))
            areas = [a for a in (entry.get("areaInfoList") or []) if isinstance(a, dict)]
            if not areas:
                continue
            grid = QGridLayout()
            grid.setHorizontalSpacing(8)
            grid.setVerticalSpacing(8)
            for index, area in enumerate(areas):
                area_pct = _to_float(area.get("areaProgress"))
                card = self._top_row()
                card_layout = QVBoxLayout(card)
                card_layout.setContentsMargins(10, 7, 10, 7)
                card_layout.setSpacing(4)
                card_top = QHBoxLayout()
                area_name = QLabel(str(area.get("areaName") or "区域"))
                area_name.setStyleSheet("color: #e2efff; font-size: 12px; font-weight: bold; background: transparent;")
                card_top.addWidget(area_name)
                card_top.addStretch(1)
                area_pct_label = QLabel("{:.1f}%".format(area_pct))
                color = "#6fd8c6" if area_pct >= 100 else accent if area_pct >= 80 else "#f0b86b"
                area_pct_label.setStyleSheet("color: {}; font-size: 12px; font-weight: bold; background: transparent;".format(color))
                card_top.addWidget(area_pct_label)
                card_layout.addLayout(card_top)
                card_layout.addWidget(self._bar(area_pct, 100.0, color, height=5))
                items = []
                min_item = 100.0
                for item in area.get("itemList") or []:
                    if isinstance(item, dict):
                        item_pct = _to_float(item.get("progress"))
                        min_item = min(min_item, item_pct)
                        items.append("{} {:.0f}%".format(item.get("name") or "探索物", item_pct))
                if items:
                    item_label = QLabel(" · ".join(items))
                    item_label.setWordWrap(True)
                    item_color = "#7fcbb8" if min_item >= 100 else "#8fa4c4"
                    item_label.setStyleSheet("color: {}; font-size: 10px; background: transparent;".format(item_color))
                    card_layout.addWidget(item_label)
                grid.addWidget(card, index // 2, index % 2)
            grid.setColumnStretch(0, 1)
            grid.setColumnStretch(1, 1)
            body.addLayout(grid)
        return frame

    def _build_history(self, history) -> QFrame:
        frame, body = self._section("往期记录", "#9db8e0", subtitle="共 {} 条（本机保存）".format(len(history)))
        for item in sorted(history, key=lambda x: float(x.get("endAt") or 0), reverse=True)[:12]:
            try:
                end_text = dt.datetime.fromtimestamp(float(item.get("endAt") or 0)).strftime("%Y-%m-%d")
            except (TypeError, ValueError, OSError):
                end_text = "--"
            row = self._top_row()
            row_layout = QHBoxLayout(row)
            row_layout.setContentsMargins(11, 7, 11, 7)
            row_layout.setSpacing(10)
            mode = QLabel(str(item.get("mode") or "玩法"))
            mode.setStyleSheet("color: #d7e6ff; font-size: 12px; font-weight: bold; background: transparent;")
            mode.setMinimumWidth(76)
            row_layout.addWidget(mode)
            date = QLabel(end_text)
            date.setStyleSheet("color: #8fa4c4; font-size: 11px; background: transparent;")
            row_layout.addWidget(date)
            summary = QLabel(str(item.get("summary") or ""))
            summary.setStyleSheet("color: #cfe0f7; font-size: 12px; background: transparent;")
            row_layout.addWidget(summary, 1)
            updated = QLabel(str(item.get("updated") or ""))
            updated.setStyleSheet("color: #7f94b3; font-size: 11px; background: transparent;")
            row_layout.addWidget(updated)
            body.addWidget(row)
        return frame


class FeatureCard(QFrame):
    clicked = Signal()

    def __init__(self, title: str, desc: str, tag: str = "", parent=None):
        super().__init__(parent)
        self.setObjectName("featureCard")
        self.setAttribute(Qt.WidgetAttribute.WA_Hover, True)
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setFixedHeight(132)
        self.setMinimumWidth(300)
        layout = QVBoxLayout(self)
        layout.setContentsMargins(16, 13, 16, 12)
        layout.setSpacing(6)

        top = QHBoxLayout()
        top.setSpacing(8)
        title_label = QLabel(title)
        title_label.setObjectName("cardTitle")
        top.addWidget(title_label)
        top.addStretch(1)
        if tag:
            tag_label = QLabel(tag)
            tag_label.setObjectName("cardTag")
            top.addWidget(tag_label)
        layout.addLayout(top)

        desc_label = QLabel(desc)
        desc_label.setObjectName("cardDesc")
        desc_label.setWordWrap(True)
        layout.addWidget(desc_label, 1)

        bottom = QHBoxLayout()
        self.status_label = QLabel("")
        self.status_label.setObjectName("cardStatus")
        bottom.addWidget(self.status_label, 1)
        arrow = QLabel("›")
        arrow.setObjectName("cardArrow")
        bottom.addWidget(arrow)
        layout.addLayout(bottom)

    def set_status(self, text: str) -> None:
        self.status_label.setText(text)

    def mousePressEvent(self, event):  # noqa: N802
        if event.button() == Qt.MouseButton.LeftButton:
            self.clicked.emit()
        super().mousePressEvent(event)


class _BarChart(QWidget):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.items: list[tuple[str, int]] = []
        self.setMinimumHeight(170)

    def set_data(self, items: list[tuple[str, int]]) -> None:
        self.items = list(items)
        self.update()

    def paintEvent(self, _event):  # noqa: N802
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing)
        w, h = self.width(), self.height()
        p.fillRect(self.rect(), QColor(10, 19, 34, 150))
        if not self.items:
            p.setPen(QColor("#8fa3c2"))
            p.drawText(self.rect(), Qt.AlignmentFlag.AlignCenter, "暂无游玩记录")
            return
        top = 24.0
        bottom = h - 32.0
        left = 44.0
        right = w - 16.0
        p.setPen(QPen(QColor(50, 74, 108, 180), 1))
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
        p.end()


class _Heatmap(QWidget):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.dates: list[str] = []
        self.heat: list[list[int]] = []
        self.setMinimumHeight(190)

    def set_data(self, dates: list[str], heat: list[list[int]]) -> None:
        self.dates = list(dates)
        self.heat = [list(row) for row in heat]
        self.update()

    def paintEvent(self, _event):  # noqa: N802
        p = QPainter(self)
        p.fillRect(self.rect(), QColor(10, 19, 34, 150))
        if not self.heat or len(self.heat) != 7:
            p.setPen(QColor("#8fa3c2"))
            p.drawText(self.rect(), Qt.AlignmentFlag.AlignCenter, "暂无时段数据")
            return
        p.setFont(QFont("Microsoft YaHei UI", 8))
        left = 72.0
        top = 22.0
        cell_w = max(8.0, (self.width() - left - 12.0) / 24.0)
        cell_h = max(10.0, (self.height() - top - 12.0) / 7.0)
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
                    color = QColor(24, 37, 58, 200)
                else:
                    alpha = int(70 + 185 * min(1.0, ratio))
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
        self.setFixedSize(1280, 760)
        self.setStyleSheet(_QSS)
        self.setFont(QFont("Microsoft YaHei UI", 10))
        self._manager = manager
        self.app_root = manager.options.app_root if manager is not None else None
        if self.app_root is None:
            from ..toolbox import default_app_root

            self.app_root = default_app_root()
        self.settings = ToolboxSettings.load(self.app_root)
        self.store = KuroStore(self.app_root)
        self._drag_offset: QPoint | None = None
        self._cards: dict[str, FeatureCard] = {}
        self._pages: dict[str, QWidget] = {}

        outer = QVBoxLayout(self)
        outer.setContentsMargins(24, 18, 24, 18)
        outer.setSpacing(12)

        header = QHBoxLayout()
        header.setSpacing(10)
        self.back_btn = QPushButton("← 返回卡片")
        self.back_btn.setObjectName("backBtn")
        self.back_btn.setCursor(Qt.CursorShape.PointingHandCursor)
        self.back_btn.clicked.connect(self._go_home)
        self.back_btn.hide()
        header.addWidget(self.back_btn)
        title_box = QVBoxLayout()
        title_box.setSpacing(1)
        self.header_title = QLabel("工具箱 · 国服")
        self.header_title.setObjectName("title")
        self.header_caption = QLabel("以国服为主：启动器增强 / 下载 / 游玩统计 / 库街区数据 · 所有数据仅保存在本机")
        self.header_caption.setObjectName("caption")
        title_box.addWidget(self.header_title)
        title_box.addWidget(self.header_caption)
        header.addLayout(title_box)
        header.addStretch(1)
        self.close_btn = QPushButton("✕")
        self.close_btn.setObjectName("closeBtn")
        self.close_btn.setFixedSize(38, 34)
        self.close_btn.setCursor(Qt.CursorShape.PointingHandCursor)
        self.close_btn.clicked.connect(self.reject)
        header.addWidget(self.close_btn)
        outer.addLayout(header)

        self.body_stack = QStackedWidget()
        self.body_stack.addWidget(self._build_home())
        self.body_stack.addWidget(self._build_detail_view())
        outer.addWidget(self.body_stack, 1)
        self.body_stack.setCurrentIndex(0)

    # ------------------------------------------------------------------ 外观
    def paintEvent(self, _event):  # noqa: N802
        p = QPainter(self)
        p.setRenderHint(QPainter.RenderHint.Antialiasing)
        rect = QRectF(self.rect()).adjusted(1, 1, -1, -1)
        grad = QLinearGradient(rect.topLeft(), rect.bottomRight())
        grad.setColorAt(0.0, QColor(18, 28, 50, 208))
        grad.setColorAt(0.55, QColor(11, 18, 34, 214))
        grad.setColorAt(1.0, QColor(8, 13, 26, 224))
        p.setPen(Qt.PenStyle.NoPen)
        p.setBrush(grad)
        p.drawRoundedRect(rect, 22, 22)
        p.setBrush(Qt.BrushStyle.NoBrush)
        p.setPen(QPen(QColor(130, 176, 240, 76), 1.1))
        p.drawRoundedRect(rect.adjusted(0.5, 0.5, -0.5, -0.5), 22, 22)
        p.end()

    # ------------------------------------------------------------------ 卡片首页
    def _build_home(self) -> QWidget:
        scroll = QScrollArea()
        scroll.setWidgetResizable(True)
        scroll.setFrameShape(QFrame.Shape.NoFrame)
        scroll.viewport().setAutoFillBackground(False)
        container = QWidget()
        container.setStyleSheet("background: transparent;")
        grid = QGridLayout(container)
        grid.setContentsMargins(4, 4, 4, 8)
        grid.setHorizontalSpacing(14)
        grid.setVerticalSpacing(14)
        columns = 3
        for index, (key, title, desc, tag) in enumerate(CARD_DEFS):
            card = FeatureCard(title, desc, tag)
            card.clicked.connect(lambda k=key: self._open_card(k))
            self._cards[key] = card
            grid.addWidget(card, index // columns, index % columns)
        for col in range(columns):
            grid.setColumnStretch(col, 1)
        scroll.setWidget(container)
        self._refresh_dashboard_status()
        return scroll

    def _refresh_dashboard_status(self) -> None:
        try:
            self.settings = ToolboxSettings.load(self.app_root)
        except Exception:
            pass
        launch_parts = ["DX11 开" if self.settings.use_dx11 else "默认渲染"]
        launch_parts.append("提醒 开" if (self.settings.notify_game_start or self.settings.notify_game_stop) else "提醒 关")
        self._cards["launch"].set_status(" · ".join(launch_parts))

        exe = self.settings.custom_launch_exe
        self._cards["launcher"].set_status("自定义启动文件：" + exe if exe else "默认 Client-Win64-Shipping.exe")

        limit = "不限速" if self.settings.download_limit_mbps <= 0 else "{:.1f} MB/s".format(self.settings.download_limit_mbps)
        self._cards["download"].set_status("并发 {} · 限速 {}".format(self.settings.download_workers, limit))

        try:
            stats = PlayTimeTracker(self.app_root).stats()
            self._cards["playtime"].set_status("今日 {} · 累计 {}".format(self._fmt_duration(stats.today_seconds), self._fmt_duration(stats.total_seconds)))
        except Exception:
            self._cards["playtime"].set_status("点击查看游玩统计")

        try:
            from ..account import load_cached_snapshot

            snap = load_cached_snapshot(Region.CHINA)
            if snap is not None and snap.data.name:
                self._cards["account"].set_status("{} · 结晶波片 {}/{}".format(snap.data.name, snap.data.energy, snap.data.max_energy))
            else:
                self._cards["account"].set_status("点击查看国服实时数据")
        except Exception:
            self._cards["account"].set_status("点击查看国服实时数据")

        count = len(self.store.accounts)
        self._cards["sign"].set_status("已添加 {} 个账号 · 自动签到{}".format(count, "开" if self.settings.auto_sign_enabled else "关"))
        self._cards["roles"].set_status("点击同步角色数据" if count else "需要先登录库街区账号")
        self._cards["tower"].set_status("点击获取深塔 / 海墟数据")
        self._cards["news"].set_status("官方接口 · 免登录")

    def _build_detail_view(self) -> QWidget:
        view = QWidget()
        layout = QVBoxLayout(view)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)
        self.detail_stack = QStackedWidget()
        layout.addWidget(self.detail_stack, 1)
        builders = {
            "launch": self._build_launch_page,
            "launcher": self._build_launcher_page,
            "download": self._build_download_page,
            "playtime": self._build_playtime_page,
            "account": self._build_account_page,
            "sign": self._build_sign_page,
            "roles": self._build_role_page,
            "tower": self._build_tower_page,
            "news": self._build_news_page,
        }
        for key, _title, _desc, _tag in CARD_DEFS:
            page = builders[key]()
            self._pages[key] = page
            self.detail_stack.addWidget(page)
        return view

    def _open_card(self, key: str) -> None:
        page = self._pages.get(key)
        if page is None:
            return
        title = next((t for k, t, _d, _tag in CARD_DEFS if k == key), key)
        self.detail_stack.setCurrentWidget(page)
        self.body_stack.setCurrentIndex(1)
        self.back_btn.show()
        self.close_btn.hide()
        self.header_title.setText("工具箱 · " + title)
        if hasattr(page, "on_show"):
            page.on_show()

    def _go_home(self) -> None:
        self.body_stack.setCurrentIndex(0)
        self.back_btn.hide()
        self.close_btn.show()
        self.header_title.setText("工具箱 · 国服")
        self._refresh_dashboard_status()

    # ------------------------------------------------------------------ 通用
    def _card(self) -> tuple[QFrame, QVBoxLayout]:
        frame = QFrame()
        frame.setObjectName("card")
        layout = QVBoxLayout(frame)
        layout.setContentsMargins(18, 15, 18, 15)
        layout.setSpacing(9)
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

    def keyPressEvent(self, event):  # noqa: N802
        if event.key() == Qt.Key.Key_Escape:
            if self.body_stack.currentIndex() == 1:
                self._go_home()
            else:
                self.reject()
            return
        super().keyPressEvent(event)

    def mousePressEvent(self, event):  # noqa: N802
        if event.button() == Qt.MouseButton.LeftButton and event.position().y() < 66:
            self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()
        super().mousePressEvent(event)

    def mouseMoveEvent(self, event):  # noqa: N802
        if self._drag_offset is not None and event.buttons() & Qt.MouseButton.LeftButton:
            self.move(event.globalPosition().toPoint() - self._drag_offset)
        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event):  # noqa: N802
        self._drag_offset = None
        super().mouseReleaseEvent(event)

    def _parent_method(self, name: str):
        parent = self.parent()
        if parent is None:
            return None
        method = getattr(parent, name, None)
        return method if callable(method) else None

    def _china_game_dir(self) -> str:
        try:
            from .. import gameupdate

            options = self._manager.options if self._manager is not None else ManagerOptions.defaults()
            status = getattr(self.parent(), "_status", None) if self.parent() is not None else None
            return gameupdate.resolve_client_dir(options, Region.CHINA, status)
        except Exception:
            return ""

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
        box.addWidget(self._caption("画质档位仍由主界面的启动档位设置决定（-krqlv=uhd/hd/sd），自定义参数里的 -krqlv 会被自动移除。"))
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
        page.on_show = self._reload_launch_page
        return page

    def _reload_launch_page(self) -> None:
        self.settings = ToolboxSettings.load(self.app_root)
        self.dx11_box.setChecked(self.settings.use_dx11)
        self.extra_edit.setText(self.settings.extra_launch_args)
        self.notify_start.setChecked(self.settings.notify_game_start)
        self.notify_stop.setChecked(self.settings.notify_game_stop)
        self.notify_season.setChecked(self.settings.notify_season)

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

    # ------------------------------------------------------------------ 启动器增强
    def _build_launcher_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)

        card, box = self._card()
        box.addWidget(self._section("启动行为"))
        row = QHBoxLayout()
        row.addWidget(QLabel("启动游戏后主界面"))
        self.minimize_combo = GlassComboBox()
        self.minimize_combo.addItem("不处理", "none")
        self.minimize_combo.addItem("最小化到任务栏", "taskbar")
        self.minimize_combo.addItem("最小化到系统托盘", "tray")
        row.addWidget(self.minimize_combo)
        self.restore_box = QCheckBox("游戏退出后恢复显示主界面")
        row.addWidget(self.restore_box)
        row.addStretch(1)
        box.addLayout(row)
        row_exe = QHBoxLayout()
        row_exe.addWidget(QLabel("自定义启动文件"))
        self.custom_exe_edit = QLineEdit()
        self.custom_exe_edit.setPlaceholderText("留空使用默认 Client-Win64-Shipping.exe；可填相对 Client/Binaries/Win64 的文件名或绝对路径")
        row_exe.addWidget(self.custom_exe_edit, 1)
        box.addLayout(row_exe)
        row_save = QHBoxLayout()
        save_btn = QPushButton("保存启动器设置")
        save_btn.clicked.connect(self._save_launcher_settings)
        row_save.addWidget(save_btn)
        self.launcher_status = self._caption("")
        row_save.addWidget(self.launcher_status, 1)
        box.addLayout(row_save)
        layout.addWidget(card)

        card2, box2 = self._card()
        box2.addWidget(self._section("DLSS / XeSS 组件检测"))
        row_detect = QHBoxLayout()
        self.detect_btn = QPushButton("检测加速组件")
        self.detect_btn.clicked.connect(self._detect_upscalers)
        row_detect.addWidget(self.detect_btn)
        open_dir_btn = QPushButton("打开国服游戏目录")
        open_dir_btn.clicked.connect(self._open_game_dir)
        row_detect.addWidget(open_dir_btn)
        self.upscaler_status = self._caption("扫描国服客户端目录中的 DLSS / XeSS 运行库及版本。")
        row_detect.addWidget(self.upscaler_status, 1)
        box2.addLayout(row_detect)
        self.upscaler_table = QTableWidget(0, 4)
        self.upscaler_table.setHorizontalHeaderLabels(["组件", "文件", "版本", "路径"])
        self.upscaler_table.verticalHeader().setVisible(False)
        self.upscaler_table.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
        self.upscaler_table.horizontalHeader().setSectionResizeMode(0, QHeaderView.ResizeMode.ResizeToContents)
        self.upscaler_table.horizontalHeader().setSectionResizeMode(1, QHeaderView.ResizeMode.ResizeToContents)
        self.upscaler_table.horizontalHeader().setSectionResizeMode(2, QHeaderView.ResizeMode.ResizeToContents)
        self.upscaler_table.horizontalHeader().setSectionResizeMode(3, QHeaderView.ResizeMode.Stretch)
        self.upscaler_table.setMinimumHeight(130)
        box2.addWidget(self.upscaler_table)
        layout.addWidget(card2)

        card3, box3 = self._card()
        box3.addWidget(self._section("与现有下载 / 预下载 / 校验联动"))
        row_link = QHBoxLayout()
        for text, method, note in (
            ("打开预下载", "_on_predownload", "使用现有预下载窗口（支持暂停 / 继续）"),
            ("资源清理", "_on_cleanup", "打开现有资源清理窗口"),
            ("校验国服档位", "_start_integrity_check", "触发主界面国服资源档位校验"),
        ):
            btn = QPushButton(text)
            btn.clicked.connect(lambda _checked=False, m=method, n=note: self._invoke_parent(m, n))
            row_link.addWidget(btn)
        row_link.addStretch(1)
        box3.addLayout(row_link)
        self.link_status = self._caption("预下载与档位下载均已接入并发 / 限速设置，并支持暂停 / 继续；修复下载保留已下载 .temp，可断点续传。")
        box3.addWidget(self.link_status)
        layout.addWidget(card3)
        layout.addStretch(1)
        page.on_show = self._reload_launcher_page
        return page

    def _reload_launcher_page(self) -> None:
        self.settings = ToolboxSettings.load(self.app_root)
        idx = self.minimize_combo.findData(self.settings.minimize_after_launch)
        self.minimize_combo.setCurrentIndex(max(0, idx))
        self.restore_box.setChecked(self.settings.restore_on_game_exit)
        self.custom_exe_edit.setText(self.settings.custom_launch_exe)

    def _save_launcher_settings(self) -> None:
        self.settings.minimize_after_launch = self.minimize_combo.currentData() or "none"
        self.settings.restore_on_game_exit = self.restore_box.isChecked()
        self.settings.custom_launch_exe = self.custom_exe_edit.text().strip()
        self.settings.save(self.app_root)
        self.launcher_status.setText("已保存，下次启动游戏生效")

    def _invoke_parent(self, method_name: str, note: str) -> None:
        method = self._parent_method(method_name)
        if method is None:
            self.link_status.setText("请在主界面中打开工具箱后使用该快捷入口")
            return
        try:
            method()
            self.link_status.setText(note)
        except Exception as exc:  # noqa: BLE001
            self.link_status.setText("操作失败：" + str(exc))

    def _open_game_dir(self) -> None:
        game_dir = self._china_game_dir()
        if not game_dir:
            self.launcher_status.setText("未找到国服客户端目录，请先在主界面「设置」中配置路径")
            return
        QDesktopServices.openUrl(QUrl.fromLocalFile(game_dir))

    def _detect_upscalers(self) -> None:
        game_dir = self._china_game_dir()
        if not game_dir:
            self.upscaler_status.setText("未找到国服客户端目录")
            return

        def work():
            return detect_upscalers(game_dir)

        def done(rows):
            self.upscaler_table.setRowCount(len(rows))
            for r, item in enumerate(rows):
                for c, value in enumerate((item["name"], item["file"], item["version"], item["path"])):
                    self.upscaler_table.setItem(r, c, QTableWidgetItem(str(value)))
            if rows:
                names = " / ".join(item["name"] for item in rows)
                self.upscaler_status.setText("检测到 {} 个组件：{}".format(len(rows), names))
            else:
                self.upscaler_status.setText("未检测到 DLSS / XeSS 运行库（游戏可能未启用或位于其它目录）")

        def fail(message):
            self.upscaler_status.setText("检测失败：" + message)

        self._run_task(work, done, fail, (self.detect_btn,))

    # ------------------------------------------------------------------ 下载设置
    def _build_download_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)
        card, box = self._card()
        box.addWidget(self._section("资源下载设置"))
        box.addWidget(self._caption("对档位补全下载与预下载同时生效（修改后新开始的任务使用新设置）。"))
        row = QHBoxLayout()
        row.addWidget(QLabel("并发文件数"))
        self.workers_spin = QSpinBox()
        self.workers_spin.setRange(1, 8)
        row.addWidget(self.workers_spin)
        row.addSpacing(24)
        row.addWidget(QLabel("下载限速"))
        self.limit_spin = QDoubleSpinBox()
        self.limit_spin.setRange(0.0, 200.0)
        self.limit_spin.setDecimals(1)
        self.limit_spin.setSingleStep(0.5)
        self.limit_spin.setSuffix(" MB/s")
        self.limit_spin.setSpecialValueText("不限速")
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

        card2, box2 = self._card()
        box2.addWidget(self._section("当前下载任务"))
        row3 = QHBoxLayout()
        self.dl_task_status = self._caption("")
        row3.addWidget(self.dl_task_status, 1)
        self.dl_pause_btn = QPushButton("暂停下载")
        self.dl_pause_btn.clicked.connect(self._toggle_download_task)
        row3.addWidget(self.dl_pause_btn)
        box2.addLayout(row3)
        box2.addWidget(self._caption("预下载窗口内有独立的「暂停下载 / 继续下载」按钮；档位下载（主界面点击未安装档位）可在此暂停 / 继续。暂停时下载线程停住，不计速、不占网速。"))
        layout.addWidget(card2)
        layout.addStretch(1)
        page.on_show = self._reload_download_page
        return page

    def _reload_download_page(self) -> None:
        self.settings = ToolboxSettings.load(self.app_root)
        self.workers_spin.setValue(self.settings.download_workers)
        self.limit_spin.setValue(self.settings.download_limit_mbps)
        self._refresh_download_task()

    def _refresh_download_task(self) -> None:
        parent = self.parent()
        control = getattr(parent, "_tier_dl_control", None) if parent is not None else None
        active = bool(getattr(parent, "_tier_dl_active", False)) and control is not None
        if active:
            self.dl_task_status.setText("档位下载进行中：" + ("已暂停" if control.paused else "下载中"))
            self.dl_pause_btn.setEnabled(True)
            self.dl_pause_btn.setText("继续下载" if control.paused else "暂停下载")
        else:
            self.dl_task_status.setText("当前没有正在进行的档位下载任务")
            self.dl_pause_btn.setEnabled(False)
            self.dl_pause_btn.setText("暂停下载")

    def _toggle_download_task(self) -> None:
        parent = self.parent()
        control = getattr(parent, "_tier_dl_control", None) if parent is not None else None
        if control is not None:
            control.toggle()
        self._refresh_download_task()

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
        self.pt_insights = self._caption("")
        box.addWidget(self.pt_insights)
        box.addWidget(QLabel("最近 7 天每日游玩时长（分钟）"))
        self.bar_chart = _BarChart()
        box.addWidget(self.bar_chart)
        box.addWidget(QLabel("最近 7 天 × 24 小时时段热力图（颜色越亮游玩越久）"))
        self.heatmap = _Heatmap()
        box.addWidget(self.heatmap)
        box.addWidget(self._section("最近游玩记录"))
        self.pt_recent = self._caption("")
        box.addWidget(self.pt_recent)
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
            "今日 {} · 最近 7 天 {} · 累计 {}".format(
                self._fmt_duration(stats.today_seconds), self._fmt_duration(week), self._fmt_duration(stats.total_seconds))
        )
        week_days = sum(1 for v in stats.last7_seconds if v > 0)
        avg = week / week_days if week_days else 0
        peak = "{}:00 - {}:00".format(stats.peak_hour, stats.peak_hour + 1) if stats.peak_hour >= 0 else "暂无"
        self.pt_insights.setText(
            "时段偏好 {} · 最长单次 {} · 近 7 天有记录 {} 天 · 有记录日均 {} · 累计活跃 {} 天".format(
                peak, self._fmt_duration(stats.longest_seconds), week_days, self._fmt_duration(avg), stats.active_days)
        )
        labels = [d[5:] for d in stats.dates]
        self.bar_chart.set_data(list(zip(labels, stats.last7_seconds)))
        self.heatmap.set_data(stats.dates, stats.heat_seconds)
        if stats.recent:
            rows = []
            for start, end, seconds in stats.recent[:6]:
                start_dt = dt.datetime.fromtimestamp(start)
                end_dt = dt.datetime.fromtimestamp(end)
                rows.append("{}  {}-{}  {}".format(
                    start_dt.strftime("%m-%d %H:%M"), start_dt.strftime("%H:%M"),
                    end_dt.strftime("%H:%M"), self._fmt_duration(seconds)))
            self.pt_recent.setText("\n".join(rows))
        else:
            self.pt_recent.setText("暂无游玩记录（启动游戏后自动记录）")

    @staticmethod
    def _fmt_duration(seconds: float) -> str:
        seconds = int(seconds or 0)
        hours, rem = divmod(seconds, 3600)
        minutes = rem // 60
        if hours:
            return "{} 小时 {} 分钟".format(hours, minutes)
        return "{} 分钟".format(minutes if minutes or seconds <= 0 else 1)

    # ------------------------------------------------------------------ 国服实时账号
    def _build_account_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)
        card, box = self._card()
        box.addWidget(self._section("国服实时账号数据"))
        self.acc_summary = self._caption("")
        box.addWidget(self.acc_summary)
        grid = QGridLayout()
        grid.setHorizontalSpacing(10)
        grid.setVerticalSpacing(10)
        self._acc_tiles: dict[str, tuple[QLabel, QLabel]] = {}
        for idx, key in enumerate(("energy", "store", "liveness", "battlepass")):
            tile = QFrame()
            tile.setObjectName("glassPanel")
            tile_layout = QVBoxLayout(tile)
            tile_layout.setContentsMargins(12, 10, 12, 10)
            title = QLabel("")
            title.setObjectName("caption")
            value = QLabel("--")
            value.setStyleSheet("font-size: 17px; font-weight: bold; color: #eaf6ff;")
            sub = QLabel("")
            sub.setObjectName("caption")
            tile_layout.addWidget(title)
            tile_layout.addWidget(value)
            tile_layout.addWidget(sub)
            grid.addWidget(tile, idx // 2, idx % 2)
            self._acc_tiles[key] = (title, value)
            self._acc_subs = getattr(self, "_acc_subs", {})
            self._acc_subs[key] = sub
        box.addLayout(grid)
        row = QHBoxLayout()
        self.acc_refresh_btn = QPushButton("刷新国服实时数据")
        self.acc_refresh_btn.clicked.connect(self._refresh_account_live)
        row.addWidget(self.acc_refresh_btn)
        box.addLayout(row)
        layout.addWidget(card)
        layout.addStretch(1)
        page.on_show = self._show_cached_account
        return page

    def _show_cached_account(self) -> None:
        try:
            from ..account import load_cached_snapshot

            snap = load_cached_snapshot(Region.CHINA)
        except Exception:
            snap = None
        if snap is None:
            self.acc_summary.setText("暂无国服账号缓存：请先运行官方启动器并登录国服账号，然后点击「刷新国服实时数据」。")
            for key, (title, value) in self._acc_tiles.items():
                value.setText("--")
                self._acc_subs[key].setText("")
            return
        self._render_account(snap.data, snap.is_live, snap.refreshed_at)

    def _render_account(self, d, is_live: bool, refreshed: str = "") -> None:
        now_ms = int(time.time() * 1000)
        self.acc_summary.setText(
            "{} · UID {} · 等级 {} · 世界等级 {}{}".format(
                d.name or "未命名", d.player_id, d.level, d.world_level,
                " · 实时" if is_live else " · 缓存")
        )
        self._acc_tiles["energy"][0].setText("结晶波片")
        predicted = d.predicted_energy(now_ms)
        self._acc_tiles["energy"][1].setText("{}/{}".format(predicted, d.max_energy))
        if predicted >= d.max_energy:
            recover = "已回满"
        elif d.energy_recover_time <= now_ms:
            recover = "即将回满"
        else:
            remain = int((d.energy_recover_time - now_ms) / 1000)
            recover = "回满还需 {} 小时 {} 分".format(remain // 3600, remain % 3600 // 60)
        self._acc_subs["energy"].setText(recover)

        self._acc_tiles["store"][0].setText("结晶单质")
        self._acc_tiles["store"][1].setText("{}/{}".format(d.store_energy, d.max_store_energy))
        self._acc_subs["store"].setText("超相转化存储")

        self._acc_tiles["liveness"][0].setText("每日活跃度")
        self._acc_tiles["liveness"][1].setText("{}/{}".format(d.liveness, d.liveness_max))
        self._acc_subs["liveness"].setText("今日活跃进度")

        bp = d.battle_pass
        self._acc_tiles["battlepass"][0].setText("先约电台")
        self._acc_tiles["battlepass"][1].setText("{} 级".format(bp.level))
        self._acc_subs["battlepass"].setText("本周经验 {}/{} · 经验 {}/{}".format(bp.week_exp, bp.week_max_exp, bp.exp, bp.exp_limit))

    def _refresh_account_live(self) -> None:
        def work():
            from ..account import snapshot_for

            return snapshot_for(Region.CHINA, allow_live=True)

        def done(snap):
            if snap is None:
                self.acc_summary.setText("未读取到国服账号，请确认官方启动器已登录国服账号。")
                return
            self._render_account(snap.data, snap.is_live, snap.refreshed_at)

        def fail(message):
            self.acc_summary.setText("刷新失败：" + message)

        self._run_task(work, done, fail, (self.acc_refresh_btn,))

    # ------------------------------------------------------------------ 库街区签到
    def _build_sign_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)
        card, box = self._card()
        box.addWidget(self._section("库街区账号（国服 · 手机验证码登录）"))
        box.addWidget(self._caption("使用库街区官方手机验证码登录，无需填写 token；点击「网页验证码登录」会打开官方网页登录窗口，完成人机验证与短信验证码登录后自动保存可访问角色/深塔的完整登录态。登录态仅保存在本机，不保存手机号、验证码或密码。库街区为单设备登录，登录后手机 App 可能需要重新登录。"))
        row = QHBoxLayout()
        self.label_edit = QLineEdit()
        self.label_edit.setPlaceholderText("备注（可选，例如 主号）")
        row.addWidget(self.label_edit, 1)
        self.web_login_btn = QPushButton("网页验证码登录")
        self.web_login_btn.setToolTip("通过库街区官方网页完成人机验证和手机验证码登录")
        self.web_login_btn.clicked.connect(self._web_login)
        row.addWidget(self.web_login_btn)
        box.addLayout(row)

        self.accounts_table = QTableWidget(0, 3)
        self.accounts_table.setHorizontalHeaderLabels(["账号", "鸣潮角色", "登录方式"])
        self.accounts_table.horizontalHeader().setSectionResizeMode(0, QHeaderView.ResizeMode.ResizeToContents)
        self.accounts_table.horizontalHeader().setSectionResizeMode(1, QHeaderView.ResizeMode.Stretch)
        self.accounts_table.horizontalHeader().setSectionResizeMode(2, QHeaderView.ResizeMode.ResizeToContents)
        self.accounts_table.verticalHeader().setVisible(False)
        self.accounts_table.setSelectionBehavior(QAbstractItemView.SelectionBehavior.SelectRows)
        self.accounts_table.setSelectionMode(QAbstractItemView.SelectionMode.SingleSelection)
        self.accounts_table.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
        self.accounts_table.setMinimumHeight(120)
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
        self.sign_log.setPlaceholderText("登录与签到结果会显示在这里")
        log_box.addWidget(self.sign_log)
        layout.addWidget(log_card, 1)
        self._reload_accounts_table()
        page.on_show = self._reload_accounts_table
        return page

    _SOURCE_LABELS = {"android": "APP 登录态", "h5": "网页登录"}

    def _reload_accounts_table(self) -> None:
        self.store = KuroStore(self.app_root)
        accounts = self.store.accounts
        self.accounts_table.setRowCount(len(accounts))
        for row, account in enumerate(accounts):
            roles = account.get("roles") or []
            names = []
            for role in roles:
                level = role.get("gameLevel") or ""
                names.append("{}{}".format(role.get("roleName") or "?", " Lv." + str(level) if level else ""))
            source = str(account.get("source") or "")
            values = [
                account.get("label") or account.get("id") or "",
                " / ".join(names) or "（未刷新）",
                self._SOURCE_LABELS.get(source, "已登录"),
            ]
            for col, value in enumerate(values):
                self.accounts_table.setItem(row, col, QTableWidgetItem(value))

    def _selected_account(self) -> dict | None:
        row = self.accounts_table.currentRow()
        if row < 0 or row >= len(self.store.accounts):
            return None
        return self.store.accounts[row]

    def _web_login(self) -> None:
        if getattr(self, "_web_login_running", False):
            self.sign_status.setText("官方登录页已打开，请在弹出窗口完成手机验证码登录")
            return
        self._web_login_running = True
        label = self.label_edit.text().strip()
        self.sign_status.setText("正在打开库街区官方登录页，请在弹出窗口完成手机验证码登录...")
        self.sign_log.appendPlainText("正在打开库街区官方登录页（完成手机验证码登录后会自动保存账号）...")
        buttons = (self.web_login_btn, self.refresh_roles_btn, self.sign_all_btn)

        def work():
            auth = kuro_web_login()
            store = KuroStore(self.app_root)
            return kuro_login_complete(
                store,
                auth["token"],
                source=auth.get("source") or "android",
                device_id=auth.get("deviceId") or "",
                label=label,
            )

        def done(account):
            self._web_login_running = False
            self.label_edit.clear()
            self._reload_accounts_table()
            count = len(account.get("roles") or [])
            name = account.get("label") or "库街区账号"
            self.sign_status.setText("网页登录成功：{}（{} 个角色）".format(name, count))
            self.sign_log.appendPlainText("已通过官方网页登录库街区账号：{}（{} 个角色）".format(name, count))

        def fail(message):
            self._web_login_running = False
            self.sign_status.setText("网页登录失败：" + message)
            self.sign_log.appendPlainText("网页验证码登录失败：" + message)

        self._run_task(work, done, fail, buttons)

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

        self._run_task(work, done, fail, (self.refresh_roles_btn, self.web_login_btn))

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
            self.sign_status.setText("签到完成：{} 条成功 / 已签".format(ok))
            self._reload_accounts_table()

        def fail(message):
            self.sign_status.setText("签到失败：" + message)

        self._run_task(work, done, fail, (self.sign_all_btn, self.web_login_btn))

    def _toggle_auto_sign(self, checked: bool) -> None:
        self.settings.auto_sign_enabled = bool(checked)
        self.settings.save(self.app_root)
        self.sign_status.setText("已开启每日 8:00 自动签到" if checked else "已关闭自动签到")

    # ------------------------------------------------------------------ 账号/角色选择器
    def _fill_account_roles(self, account_combo: QComboBox, role_combo: QComboBox, keep: bool = False) -> None:
        self.store = KuroStore(self.app_root)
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
        box.addWidget(self._section("角色养成数据（库街区数据中心 · 国服）"))
        row = QHBoxLayout()
        row.addWidget(QLabel("账号"))
        self.role_account_combo = GlassComboBox()
        self.role_account_combo.setMinimumWidth(180)
        self.role_account_combo.currentIndexChanged.connect(
            lambda _i: self._sync_role_combo(self.role_account_combo, self.role_role_combo))
        row.addWidget(self.role_account_combo)
        row.addWidget(QLabel("角色"))
        self.role_role_combo = GlassComboBox()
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
        self.role_table.verticalHeader().setDefaultSectionSize(62)
        self.role_table.setIconSize(QSize(46, 46))
        self.role_table.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
        self.role_table.setSelectionBehavior(QAbstractItemView.SelectionBehavior.SelectRows)
        self.role_table.setSelectionMode(QAbstractItemView.SelectionMode.SingleSelection)
        self.role_table.setSortingEnabled(True)
        header = self.role_table.horizontalHeader()
        header.setSortIndicatorShown(True)
        header.setSectionResizeMode(0, QHeaderView.ResizeMode.Stretch)
        for col in range(1, 7):
            header.setSectionResizeMode(col, QHeaderView.ResizeMode.ResizeToContents)
        table_box.addWidget(self.role_table)
        layout.addWidget(table_card, 1)
        self._role_sorted_once = False
        page.on_show = self._refresh_role_page
        return page

    def _refresh_role_page(self) -> None:
        self._fill_account_roles(self.role_account_combo, self.role_role_combo, keep=True)

    def _populate_role_table(self, rows: list[dict]) -> int:
        """填充角色表格：复用抽卡图标、加高行高，并为每列提供可排序键。"""
        icons = get_icons()
        table = self.role_table
        header = table.horizontalHeader()
        if self._role_sorted_once:
            sort_col = header.sortIndicatorSection()
            sort_order = header.sortIndicatorOrder()
        else:
            sort_col, sort_order = 1, Qt.SortOrder.DescendingOrder
        table.setSortingEnabled(False)
        table.clearContents()
        table.setRowCount(len(rows))
        star5 = 0
        center = Qt.AlignmentFlag.AlignCenter
        left = Qt.AlignmentFlag.AlignVCenter | Qt.AlignmentFlag.AlignLeft
        for r, item in enumerate(rows):
            name = str(item.get("roleName") or "")
            star = _to_int(item.get("starLevel"))
            if star >= 5:
                star5 += 1
            role_item = _SortItem(name, sort_key=name, align=left)
            role_item.setToolTip(name)
            pix = icons.get(name)
            if pix is not None and not pix.isNull():
                scaled = pix.scaled(46, 46, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation)
                role_item.setIcon(QIcon(scaled))
            table.setItem(r, 0, role_item)
            table.setItem(r, 1, _SortItem(str(item.get("level") or ""), sort_key=_to_int(item.get("level")), align=center))
            star_item = _SortItem("★" * star if star else str(item.get("starLevel") or ""), sort_key=star, align=center)
            if star >= 5:
                star_item.setForeground(QBrush(QColor("#f4c96b")))
            elif star == 4:
                star_item.setForeground(QBrush(QColor("#b9a2ff")))
            table.setItem(r, 2, star_item)
            attribute = str(item.get("attributeName") or "")
            weapon = str(item.get("weaponTypeName") or "")
            table.setItem(r, 3, _SortItem(attribute, sort_key=attribute, align=center))
            table.setItem(r, 4, _SortItem(weapon, sort_key=weapon, align=center))
            table.setItem(r, 5, _SortItem(str(item.get("chainUnlockNum") or 0), sort_key=_to_int(item.get("chainUnlockNum")), align=center))
            table.setItem(r, 6, _SortItem(str(item.get("breach") or ""), sort_key=_to_int(item.get("breach")), align=center))
            table.setRowHeight(r, 62)
        table.setSortingEnabled(True)
        table.sortItems(sort_col, sort_order)
        self._role_sorted_once = True
        return star5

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
            return client.role_list()

        def done(rows):
            star5 = self._populate_role_table(rows)
            self.role_summary.setText("共 {} 名角色，其中五星 {} 名 · 点击表头可排序".format(len(rows), star5))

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
        box.addWidget(self._section("深塔 / 终焉矩阵 / 再生海域 / 全息战略 / 地图探索度（国服）"))
        row = QHBoxLayout()
        row.addWidget(QLabel("账号"))
        self.tower_account_combo = GlassComboBox()
        self.tower_account_combo.setMinimumWidth(180)
        self.tower_account_combo.currentIndexChanged.connect(
            lambda _i: self._sync_role_combo(self.tower_account_combo, self.tower_role_combo))
        row.addWidget(self.tower_account_combo)
        row.addWidget(QLabel("角色"))
        self.tower_role_combo = GlassComboBox()
        self.tower_role_combo.setMinimumWidth(160)
        row.addWidget(self.tower_role_combo)
        self.tower_btn = QPushButton("获取深塔海墟数据")
        self.tower_btn.clicked.connect(self._fetch_tower)
        row.addWidget(self.tower_btn)
        row.addStretch(1)
        box.addLayout(row)
        self.tower_status = self._caption("数据来自库街区数据中心，接口调用间隔约 0.4 秒以降低风控概率；每次获取会自动合并往期记录。")
        box.addWidget(self.tower_status)
        layout.addWidget(card)

        result_card, result_box = self._card()
        self.tower_panel = TowerReportPanel()
        result_box.addWidget(self.tower_panel)
        layout.addWidget(result_card, 1)
        page.on_show = self._refresh_tower_page
        return page

    def _refresh_tower_page(self) -> None:
        self._fill_account_roles(self.tower_account_combo, self.tower_role_combo, keep=True)
        if not self.tower_panel.has_report():
            from ..toolbox import load_tower_history

            history = load_tower_history(self.app_root)
            self.tower_panel.show_placeholder("点击「获取深塔海墟数据」后在此展示", history=history)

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
            _, warning = format_tower_report(tower, new_tower, slash, hologram, explore)
            return tower, new_tower, slash, hologram, explore, errors, warning

        def done(result):
            tower, new_tower, slash, hologram, explore, errors, warning = result
            history = save_tower_history(self.app_root, tower, new_tower, slash)
            self.tower_panel.set_data(
                tower, new_tower, slash, hologram, explore,
                errors=errors, warning=warning, history=history,
            )
            if errors:
                self.tower_status.setText("获取完成（{} 个接口部分失败）".format(len(errors)))
            else:
                self.tower_status.setText("获取完成")
            if warning:
                self._maybe_notify_season(warning)

        def fail(message):
            self.tower_status.setText("获取失败：" + message)
            self.tower_panel.show_error(message)

        self._run_task(work, done, fail, (self.tower_btn,))

    def _maybe_notify_season(self, warning: str) -> None:
        self.settings = ToolboxSettings.load(self.app_root)
        if not self.settings.notify_season:
            return
        today = dt.date.today().isoformat()
        if self.settings.last_season_notify == today:
            return
        tray = getattr(self.parent(), "_tray", None)
        if tray is not None:
            try:
                from PySide6.QtWidgets import QSystemTrayIcon

                tray.showMessage("鸣潮 · 赛季提醒", warning, QSystemTrayIcon.MessageIcon.Information, 5000)
            except Exception:
                pass
        self.settings.last_season_notify = today
        self.settings.save(self.app_root)

    # ------------------------------------------------------------------ 活动资讯
    def _build_news_page(self) -> QWidget:
        page = QWidget()
        layout = QVBoxLayout(page)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.setSpacing(10)
        card, box = self._card()
        box.addWidget(self._section("库街区官方活动 / 资讯 / 公告（国服 · 免登录）"))
        row = QHBoxLayout()
        self.news_type = GlassComboBox()
        self.news_type.addItem("活动", 1)
        self.news_type.addItem("资讯", 2)
        self.news_type.addItem("公告", 3)
        row.addWidget(self.news_type)
        self.news_btn = QPushButton("刷新列表")
        self.news_btn.clicked.connect(self._fetch_news)
        row.addWidget(self.news_btn)
        self.news_status = self._caption("刷新后点击任意条目可在浏览器中打开库街区帖子")
        row.addWidget(self.news_status, 1)
        box.addLayout(row)
        layout.addWidget(card)

        table_card, table_box = self._card()
        self.news_table = QTableWidget(0, 2)
        self.news_table.setHorizontalHeaderLabels(["标题", "发布时间"])
        self.news_table.verticalHeader().setVisible(False)
        self.news_table.verticalHeader().setDefaultSectionSize(42)
        self.news_table.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
        self.news_table.setSelectionBehavior(QAbstractItemView.SelectionBehavior.SelectRows)
        self.news_table.setSelectionMode(QAbstractItemView.SelectionMode.SingleSelection)
        self.news_table.setCursor(Qt.CursorShape.PointingHandCursor)
        self.news_table.horizontalHeader().setSectionResizeMode(0, QHeaderView.ResizeMode.Stretch)
        self.news_table.horizontalHeader().setSectionResizeMode(1, QHeaderView.ResizeMode.ResizeToContents)
        self.news_table.cellClicked.connect(self._open_news_row)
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
                url = str(item.get("url") or "")
                title_item = QTableWidgetItem(item.get("title") or "")
                title_item.setData(Qt.ItemDataRole.UserRole, url)
                title_item.setToolTip("点击在浏览器打开：" + url if url else "点击在浏览器打开")
                self.news_table.setItem(row, 0, title_item)
                self.news_table.setItem(row, 1, QTableWidgetItem(item.get("time") or ""))
                self.news_table.setRowHeight(row, 42)
            self.news_status.setText("共 {} 条，点击条目可在浏览器打开".format(len(items)))

        def fail(message):
            self.news_status.setText("获取失败：" + message)

        self._run_task(work, done, fail, (self.news_btn,))

    def _open_news_row(self, row: int, _col: int) -> None:
        url = ""
        item = self.news_table.item(row, 0)
        if item is not None:
            url = str(item.data(Qt.ItemDataRole.UserRole) or "")
        if not url and 0 <= row < len(self._news_items):
            url = str(self._news_items[row].get("url") or "")
        if url:
            QDesktopServices.openUrl(QUrl(url))
