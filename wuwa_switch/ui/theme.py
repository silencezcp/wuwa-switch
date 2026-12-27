"""主题配色与全局样式表。"""

from __future__ import annotations

import os

from .. import APP_TITLE

# 颜色
TEXT = "#e8f1fb"
MUTED = "#8ba3bd"
DIM = "#6f88a3"
CN_COLOR = "#ffab6b"
GLOBAL_COLOR = "#45d6ff"
DANGER_COLOR = "#ff7a6b"

APP_QSS = """
* {
    font-family: "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", sans-serif;
    color: %(text)s;
    font-size: 13px;
}
/* 系统原生控件：默认浅色背景会与全局浅色文字冲突（白底白字），统一深色 */
QPushButton {
    background: #1c3048;
    border: 1px solid rgba(140, 175, 210, 0.40);
    border-radius: 9px;
    padding: 7px 18px;
    color: #e8f1fb;
}
QPushButton:hover { background: #284464; border-color: rgba(120, 200, 255, 0.65); }
QPushButton:pressed { background: #15263b; }
QPushButton:disabled { background: #17283c; color: #6f88a3; border-color: rgba(140, 175, 210, 0.18); }
QMenu {
    background: #14253a;
    border: 1px solid rgba(120, 160, 200, 0.35);
    padding: 4px;
    color: #e8f1fb;
}
QMenu::item {
    background: transparent;
    color: #e8f1fb;
    padding: 7px 26px;
    border-radius: 6px;
}
QMenu::item:selected { background: #0078d7; color: #ffffff; }
QMenu::item:disabled { color: #6f88a3; }
QMenu::separator { height: 1px; background: rgba(130, 170, 210, 0.25); margin: 4px 8px; }
QAbstractItemView, QTreeView, QListView, QTableView, QColumnView {
    background: #102033;
    alternate-background-color: #14263c;
    border: 1px solid rgba(130, 165, 200, 0.30);
    color: #e8f1fb;
    selection-background-color: #1f4d76;
    selection-color: #ffffff;
}
QHeaderView::section {
    background: #172b43;
    color: #dce9f7;
    border: 1px solid rgba(130, 165, 200, 0.22);
    padding: 4px 8px;
}
QTextEdit, QPlainTextEdit, QTextBrowser {
    background: #102033;
    border: 1px solid rgba(130, 165, 200, 0.30);
    border-radius: 8px;
    color: #e8f1fb;
    selection-background-color: #2e7fb8;
}
QCheckBox, QRadioButton { background: transparent; color: #e8f1fb; spacing: 6px; }
QCheckBox::indicator, QRadioButton::indicator {
    background: #14263c;
    border: 1px solid rgba(140, 175, 210, 0.55);
    border-radius: 3px;
    width: 14px;
    height: 14px;
}
QCheckBox::indicator:checked, QRadioButton::indicator:checked { background: #45d6ff; border-color: #45d6ff; }
QScrollBar:vertical { background: #0d1a2a; width: 10px; margin: 0; }
QScrollBar::handle:vertical { background: #2b4562; border-radius: 5px; min-height: 24px; }
QScrollBar:horizontal { background: #0d1a2a; height: 10px; margin: 0; }
QScrollBar::handle:horizontal { background: #2b4562; border-radius: 5px; min-width: 24px; }
QScrollBar::add-line, QScrollBar::sub-line { width: 0; height: 0; }
QToolTip { background: #14253a; color: #e8f1fb; border: 1px solid rgba(120, 160, 200, 0.35); padding: 4px 8px; }
#root {
    background: qlineargradient(x1:0, y1:0, x2:1, y2:1,
        stop:0 #07111d, stop:0.5 #0b1828, stop:1 #0f2136);
    border: 1px solid rgba(110, 150, 190, 0.28);
    border-radius: 18px;
}
#titleLabel { font-size: 24px; font-weight: 700; letter-spacing: 1px; }
#subtitleLabel { font-size: 11px; color: #7f97b3; letter-spacing: 2px; }
#sectionTitle { font-size: 22px; font-weight: 700; }
#sectionHint { color: %(muted)s; font-size: 13px; }
#footerHint { color: #6f88a3; font-size: 11px; }

QPushButton#ghostButton {
    background: rgba(255, 255, 255, 0.05);
    border: 1px solid rgba(140, 170, 200, 0.30);
    border-radius: 16px;
    padding: 7px 16px;
    color: #d6e4f5;
    font-size: 13px;
}
QPushButton#ghostButton:hover {
    background: rgba(120, 190, 255, 0.14);
    border-color: rgba(120, 200, 255, 0.6);
}
QPushButton#ghostButton:pressed { background: rgba(120, 190, 255, 0.22); }
QPushButton#ghostButton:disabled { color: #5f748a; border-color: rgba(140, 170, 200, 0.15); }

QPushButton#winButton {
    background: transparent;
    border: none;
    color: #9db4cc;
    font-size: 16px;
    padding: 6px 11px;
    border-radius: 9px;
}
QPushButton#winButton:hover { background: rgba(255, 255, 255, 0.09); color: #ffffff; }
QPushButton#closeButton {
    background: transparent;
    border: none;
    color: #9db4cc;
    font-size: 15px;
    padding: 6px 11px;
    border-radius: 9px;
}
QPushButton#closeButton:hover { background: rgba(232, 80, 72, 0.85); color: #ffffff; }

QFrame#serverCard {
    background: rgba(15, 28, 44, 0.80);
    border: 1px solid rgba(110, 150, 190, 0.24);
    border-radius: 20px;
}
QFrame#serverCard[selected="true"] {
    border: 2px solid #45d6ff;
    background: rgba(14, 34, 52, 0.92);
}
QFrame#serverCard[region="cn"][selected="true"] {
    border: 2px solid %(cn)s;
    background: rgba(40, 28, 22, 0.88);
}
QFrame#serverCard[region="global"][selected="true"] {
    border: 2px solid %(gl)s;
    background: rgba(13, 35, 54, 0.92);
}
QLabel#cardRegion { font-size: 12px; font-weight: 700; letter-spacing: 1px; color: %(cn)s; }
QLabel#cardRegion[region="global"] { color: %(gl)s; }
QLabel#cardName { font-size: 38px; font-weight: 800; color: #f4f9ff; }
QLabel#cardSubtitle { font-size: 13px; color: %(muted)s; }
QLabel#metricLabel { font-size: 11px; color: #6f88a3; }
QLabel#metricValue { font-size: 20px; font-weight: 700; color: #eef6ff; }
QLabel#cardState { font-size: 12px; color: #9db4cc; }
QLabel#cardState[selected="true"] { color: #7ce8ff; }
QFrame#cardDivider { background: rgba(120, 155, 190, 0.22); max-height: 1px; min-height: 1px; border: none; }

QLabel#activeBadge {
    font-size: 12px;
    font-weight: 600;
    color: #ffb37a;
    background: rgba(255, 160, 100, 0.16);
    border: 1px solid rgba(255, 170, 110, 0.45);
    border-radius: 11px;
    padding: 3px 11px;
}
QLabel#activeBadge[region="global"] {
    color: #7ce8ff;
    background: rgba(69, 214, 255, 0.14);
    border: 1px solid rgba(69, 214, 255, 0.45);
}
QLabel#topBadge {
    font-size: 12px;
    color: #ffb37a;
    background: rgba(255, 160, 100, 0.12);
    border: 1px solid rgba(255, 170, 110, 0.35);
    border-radius: 14px;
    padding: 6px 14px;
}
QLabel#topBadge[region="global"] {
    color: #7ce8ff;
    background: rgba(69, 214, 255, 0.10);
    border: 1px solid rgba(69, 214, 255, 0.38);
}

QFrame#statusPanel {
    background: rgba(12, 24, 38, 0.78);
    border: 1px solid rgba(100, 140, 180, 0.22);
    border-radius: 16px;
}
QLabel#statusHeading { font-size: 15px; font-weight: 700; color: #f0f7ff; }
QLabel#statusDetail { font-size: 12px; color: #9db4cc; }
QLabel#statusToast { font-size: 12px; color: #7ce8ff; }

QPushButton#primaryButton {
    border-radius: 24px;
    padding: 15px 30px;
    font-size: 19px;
    font-weight: 800;
    color: #08131f;
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0,
        stop:0 #6fe3ff, stop:0.52 #6fa8ff, stop:1 #b28dff);
    border: none;
}
QPushButton#primaryButton:hover {
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0,
        stop:0 #8debff, stop:0.52 #8cbaff, stop:1 #c5a6ff);
}
QPushButton#primaryButton:pressed { padding-top: 17px; padding-bottom: 13px; }
QPushButton#primaryButton:disabled {
    background: rgba(120, 145, 170, 0.22);
    color: #6c8299;
}
QPushButton#primaryButton[kind="danger"] {
    color: #ffffff;
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0,
        stop:0 #ff8a6b, stop:0.55 #f0605a, stop:1 #e24d6a);
}
QPushButton#primaryButton[kind="danger"]:hover {
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0,
        stop:0 #ff9f85, stop:0.55 #f87a72, stop:1 #ec6480);
}
QPushButton#launcherButton {
    border-radius: 20px;
    padding: 14px 22px;
    font-size: 14px;
    font-weight: 600;
    color: #d9e8f8;
    background: rgba(255, 255, 255, 0.04);
    border: 1px solid rgba(150, 180, 210, 0.35);
}
QPushButton#launcherButton:hover {
    background: rgba(120, 190, 255, 0.12);
    border-color: rgba(120, 200, 255, 0.6);
}
QPushButton#launcherButton[kind="danger"] {
    color: #ffb0a8;
    border: 1px solid rgba(255, 130, 120, 0.55);
    background: rgba(255, 110, 100, 0.10);
}
QPushButton#launcherButton[kind="danger"]:hover { background: rgba(255, 110, 100, 0.2); }
QPushButton#launcherButton:disabled { color: #5f748a; border-color: rgba(140, 170, 200, 0.15); }

/* 设置对话框 */
QDialog { background: #0d1a2a; }
QDialog QLabel#dialogTitle { font-size: 19px; font-weight: 700; }
QDialog QLabel#dialogHint { color: %(muted)s; font-size: 12px; }
QDialog QLabel#fieldLabel { color: #b7c9dc; font-size: 12px; }
QGroupBox {
    border: 1px solid rgba(110, 150, 190, 0.25);
    border-radius: 14px;
    margin-top: 16px;
    padding: 14px 12px 12px 12px;
    font-weight: 700;
    color: #dce9f7;
}
QGroupBox::title { subcontrol-origin: margin; left: 14px; padding: 0 6px; }
QLineEdit, QComboBox {
    background: rgba(255, 255, 255, 0.05);
    border: 1px solid rgba(130, 165, 200, 0.32);
    border-radius: 9px;
    padding: 7px 10px;
    color: #eaf3fd;
    selection-background-color: #2e7fb8;
}
QLineEdit:read-only { color: #86a0b8; background: rgba(255, 255, 255, 0.025); }
QLineEdit:disabled { color: #6a8199; }
QComboBox::drop-down { border: none; width: 22px; }
QComboBox QAbstractItemView {
    background: #12233a;
    border: 1px solid rgba(130, 170, 210, 0.35);
    selection-background-color: #1f4d76;
    color: #e8f1fb;
    outline: 0;
}
QPushButton#dialogButton {
    background: rgba(255, 255, 255, 0.06);
    border: 1px solid rgba(140, 175, 210, 0.35);
    border-radius: 10px;
    padding: 8px 18px;
    color: #dceaf8;
}
QPushButton#dialogButton:hover { background: rgba(120, 190, 255, 0.14); }
QPushButton#dialogButton:disabled { color: #5f748a; border-color: rgba(140, 170, 200, 0.15); }
QPushButton#dialogPrimary {
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 #6fe3ff, stop:1 #7f9bff);
    border: none;
    border-radius: 10px;
    padding: 8px 22px;
    color: #08131f;
    font-weight: 700;
}
QPushButton#dialogPrimary:hover { background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 #8debff, stop:1 #9cb2ff); }
QPushButton#dialogPrimary:disabled { background: rgba(120, 145, 170, 0.25); color: #6c8299; }
QPushButton#dialogPrimary[kind="danger"] {
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 #ff9a7c, stop:1 #f0605a);
    color: #ffffff;
}
QPushButton#dialogPrimary[kind="danger"]:hover {
    background: qlineargradient(x1:0, y1:0, x2:1, y2:0, stop:0 #ffb097, stop:1 #f87a72);
}
QPushButton#dialogPrimary[kind="danger"]:disabled { background: rgba(140, 110, 105, 0.25); color: #8a7a78; }
QLineEdit:focus, QComboBox:focus { border: 1px solid rgba(120, 200, 255, 0.75); }
""" % {"text": TEXT, "muted": MUTED, "cn": CN_COLOR, "gl": GLOBAL_COLOR}


def app_qss() -> str:
    return APP_QSS


def resource_path(relative: str) -> str:
    """返回仓库/打包目录内的资源绝对路径（兼容 pyappify working 目录与源码目录）。"""
    base = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    return os.path.join(base, relative)


def app_icon_path() -> str:
    for name in ("assets/app-icon.png", "assets/app.ico", "assets/wuwa-logo.png"):
        path = resource_path(name)
        if os.path.isfile(path):
            return path
    return ""


def app_title() -> str:
    return APP_TITLE
