"""二级窗口摆放逻辑测试。"""

from __future__ import annotations

import os

import pytest

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")


@pytest.fixture(scope="module")
def qt_app():
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    return QApplication.instance() or QApplication([])


def test_align_to_parent_overlaps_same_size_window(qt_app):
    from PySide6.QtCore import Qt
    from PySide6.QtWidgets import QDialog, QWidget

    from wuwa_switch.ui.windowing import align_to_parent

    parent = QWidget()
    parent.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Window)
    parent.setFixedSize(1280, 760)
    parent.move(300, 150)
    parent.show()
    qt_app.processEvents()

    dialog = QDialog(parent)
    dialog.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog)
    dialog.setFixedSize(1280, 760)
    align_to_parent(dialog)
    dialog.show()
    qt_app.processEvents()

    assert dialog.frameGeometry() == parent.frameGeometry()

    dialog.close()
    parent.close()


def test_align_to_parent_centers_smaller_window(qt_app):
    from PySide6.QtCore import Qt
    from PySide6.QtWidgets import QDialog, QWidget

    from wuwa_switch.ui.windowing import align_to_parent

    parent = QWidget()
    parent.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Window)
    parent.setFixedSize(1280, 760)
    parent.move(300, 150)
    parent.show()
    qt_app.processEvents()

    dialog = QDialog(parent)
    dialog.setWindowFlags(Qt.WindowType.FramelessWindowHint | Qt.WindowType.Dialog)
    dialog.setFixedSize(1080, 640)
    align_to_parent(dialog)
    dialog.show()
    qt_app.processEvents()

    assert (dialog.x(), dialog.y()) == (400, 210)

    dialog.close()
    parent.close()
