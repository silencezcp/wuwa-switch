"""WuWa Switch 统一入口。

用法：
    python main.py                 打开图形界面
    python main.py status          命令行模式（见 wuwa_switch.cli）
    python main.py --selftest      无窗口自检
    python main.py --ui-preview x.png   抓取主窗口截图后退出（调试）
"""

from __future__ import annotations

import sys

_CLI_COMMANDS = {
    "status", "inspect", "switch", "migrate", "repair", "restore",
    "launch", "launcher", "kill-game", "kill-launcher",
    "version", "--version", "-v", "help", "--help", "-h",
}


def selftest() -> int:
    """不打开窗口，验证打包环境中的 Python 与关键依赖是否可用。"""
    import platform

    import wuwa_switch
    from wuwa_switch.core import ManagerOptions
    from wuwa_switch.settings import ResourceTierScanner

    print("WuWa Switch {} selftest".format(wuwa_switch.__version__))
    print("python=" + platform.python_version())
    try:
        import PySide6

        print("PySide6=" + PySide6.__version__)
    except Exception as exc:  # noqa: BLE001
        print("PySide6 missing: " + repr(exc))
        return 1
    try:
        import psutil

        print("psutil=" + psutil.__version__)
    except Exception as exc:  # noqa: BLE001
        print("psutil missing: " + repr(exc))
        return 1
    options = ManagerOptions.create_unconfigured_defaults()
    print("app_root=" + options.app_root)
    info = ResourceTierScanner.scan(options.app_root)
    print("scanner_ok=" + str(bool(info is not None)))
    return 0


def main(argv: list[str] | None = None) -> int:
    args = list(sys.argv[1:] if argv is None else argv)
    if args and args[0] == "--selftest":
        return selftest()
    preview_path = None
    if "--ui-preview" in args:
        index = args.index("--ui-preview")
        if index + 1 < len(args):
            preview_path = args[index + 1]
        args = args[:index] + args[index + 2:]
    if args:
        command = args[0].lower()
        if command == "--cli":
            from wuwa_switch.cli import main as cli_main

            return cli_main(args[1:])
        if command in _CLI_COMMANDS:
            from wuwa_switch.cli import main as cli_main

            return cli_main(args)
    from wuwa_switch.ui.app import run_gui

    return run_gui([sys.argv[0]] + args, preview_path=preview_path)


if __name__ == "__main__":
    raise SystemExit(main())
