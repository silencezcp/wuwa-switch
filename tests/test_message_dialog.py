"""统一弹窗组件测试。"""

from __future__ import annotations

import os

import pytest

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")


@pytest.fixture(scope="module")
def qt_app():
    pytest.importorskip("PySide6")
    from PySide6.QtWidgets import QApplication

    return QApplication.instance() or QApplication([])


def test_confirm_dialog_buttons_and_result(qt_app):
    from PySide6.QtWidgets import QDialog

    from wuwa_switch.ui.message_dialog import MessageDialog

    dialog = MessageDialog(
        None, kind="question", title="下载 HD 画质资源",
        body="需要下载：110 项 / 50.07 GB（版本 4.0.0）", ok_text="开始下载", cancel_text="取消",
    )
    assert dialog.width() == 660
    assert dialog.height() > 150
    assert dialog._ok.text() == "开始下载"
    assert dialog._cancel is not None and dialog._cancel.text() == "取消"
    assert dialog._cancel.isDefault() is True
    assert dialog.confirmed is False

    dialog._ok.click()
    assert dialog.confirmed is True
    assert dialog.result() == QDialog.DialogCode.Accepted

    other = MessageDialog(None, title="确认", body="继续？", cancel_text="取消")
    other._cancel.click()
    assert other.confirmed is False
    assert other.result() == QDialog.DialogCode.Rejected


def test_danger_confirm_uses_danger_style(qt_app):
    from wuwa_switch.ui.message_dialog import MessageDialog

    dialog = MessageDialog(
        None, title="删除 HD 资源", body="此操作不可恢复。",
        ok_text="永久删除", cancel_text="取消", danger=True,
    )
    assert dialog._ok.property("kind") == "danger"
    assert dialog._ok.text() == "永久删除"


def test_alert_dialog_has_only_ok_button(qt_app):
    from wuwa_switch.ui.message_dialog import MessageDialog

    dialog = MessageDialog(None, kind="warning", title="删除未完成", body="文件被占用。", ok_text="确定")
    assert dialog._cancel is None
    assert dialog._ok.isDefault() is True


def test_input_dialog_exposes_line_edit(qt_app):
    from wuwa_switch.ui.message_dialog import MessageDialog

    dialog = MessageDialog(
        None, title="粘贴链接同步", body="请粘贴完整链接：", ok_text="确定",
        cancel_text="取消", input_default="", input_placeholder="https://...",
    )
    assert dialog._edit is not None
    assert dialog.text_value == ""
    dialog._edit.setText("https://example.test/log")
    dialog._ok.click()
    assert dialog.confirmed is True
    assert dialog.text_value == "https://example.test/log"
