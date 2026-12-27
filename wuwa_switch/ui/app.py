"""图形界面启动入口。"""

from __future__ import annotations

import sys

# 显式 AppUserModelID：否则 pythonw 启动时任务栏会使用 Python 默认图标，而不是鸣潮图标。
WINDOWS_APP_ID = "WuWaSwitch.Desktop"


def _set_windows_app_id() -> None:
    if sys.platform != "win32":
        return
    try:
        import ctypes

        ctypes.windll.shell32.SetCurrentProcessExplicitAppUserModelID(WINDOWS_APP_ID)
    except Exception:  # noqa: BLE001 - 非 Windows 或旧系统忽略
        pass


def run_gui(argv: list[str] | None = None, preview_path: str | None = None) -> int:
    # 必须在创建 QApplication / 任何窗口之前设置，任务栏图标才会使用应用自身图标
    _set_windows_app_id()
    from PySide6.QtCore import QTimer
    from PySide6.QtGui import QFont, QIcon
    from PySide6.QtWidgets import QApplication, QSystemTrayIcon

    from .main_window import MainWindow
    from .theme import app_icon_path, app_qss

    app = QApplication(argv if argv is not None else sys.argv)
    app.setApplicationName("WuWa Switch")
    app.setOrganizationName("WuWaSwitch")
    app.setStyle("Fusion")
    app.setFont(QFont("Microsoft YaHei UI", 10))
    app.setStyleSheet(app_qss())
    icon_path = app_icon_path()
    if icon_path:
        app.setWindowIcon(QIcon(icon_path))
    tray_available = QSystemTrayIcon.isSystemTrayAvailable()
    app.setQuitOnLastWindowClosed(not tray_available)

    window = MainWindow(initial_sizes=True)
    window.show()

    if preview_path:
        # 仅用于实机预览/截图：短暂等待首次刷新完成后抓取窗口画面并退出。
        def _grab() -> None:
            try:
                window.grab().save(preview_path)
            finally:
                app.quit()

        QTimer.singleShot(4500, _grab)
    return app.exec()
