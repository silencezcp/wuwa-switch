"""图形界面启动入口。"""

from __future__ import annotations

import sys


def run_gui(argv: list[str] | None = None, preview_path: str | None = None) -> int:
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

    window = MainWindow(initial_sizes=preview_path is None)
    window.show()

    if preview_path:
        # 仅用于实机预览/截图：短暂等待首次刷新完成后抓取窗口画面并退出。
        def _grab() -> None:
            try:
                window.grab().save(preview_path)
            finally:
                app.quit()

        QTimer.singleShot(2600, _grab)
    return app.exec()
