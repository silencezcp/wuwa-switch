"""二级窗口的公共摆放逻辑：与主窗口对齐，避免 Qt 默认的对话框偏移。"""

from __future__ import annotations

from PySide6.QtWidgets import QWidget


def align_to_parent(dialog: QWidget) -> None:
    """把二级窗口居中叠放到父窗口（通常是主界面）正上方。

    Qt 在 Windows 上显示带父窗口的无边框 QDialog 时会按不可见窗框计算位置，
    导致窗口相对父窗口向左上偏移；显式 move 后 Qt 不再应用该默认偏移。
    与主窗口同尺寸时即完全重合，不再上移。
    """
    parent = dialog.parentWidget()
    if parent is None:
        return
    target = parent.window().frameGeometry()
    x = target.x() + (target.width() - dialog.width()) // 2
    y = target.y() + (target.height() - dialog.height()) // 2
    dialog.move(x, y)
