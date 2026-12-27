"""命令行入口（对应 Cli.cs 的区服切换与维护命令）。"""

from __future__ import annotations

import sys

from . import __version__
from .core import Manager, ManagerOptions, SwitchException
from .region import Region, parse_region

USAGE = """用法: python main.py status | switch cn|global | migrate [--initial cn|global] | repair | restore
      python main.py launch <cn|global> [--tier uhd|hd|sd]   直接启动指定区服游戏
      python main.py launcher <cn|global>                    启动指定区服官方启动器
      python main.py kill-game [--grace <毫秒>]              关闭游戏会话进程
      python main.py kill-launcher [--grace <毫秒>]          关闭官方启动器进程
      python main.py version"""


def _fmt_gib(value: int) -> str:
    return "{:.2f}".format(value / 1073741824.0)


def print_status(status) -> None:
    print(status.heading + ("（受管布局已启用）" if status.is_ready else ""))
    print(status.detail)
    print("活动版本: " + (status.active_key or "无"))
    print(
        "正在运行: 游戏=[" + ", ".join(status.game_processes)
        + "] 启动器=[" + ", ".join(status.launcher_processes)
        + "] 更新器=[" + ", ".join(status.updater_processes) + "]"
    )
    for info in status.regions:
        print()
        print(
            "[" + info.name + "] " + info.key + "  AppID=" + info.app_id
            + "  版本=" + info.game_version + "  画质包=" + info.resource_tier
            + "  启动器=" + info.launcher_version
        )
        print("  数据区: " + info.snapshot_path + "  存在=" + str(info.snapshot_exists))
        print("  原始数据: " + info.legacy_path + "  实体存在=" + str(info.legacy_is_real_directory))
        print("  原入口: " + info.launcher_game_link + "  解析正确=" + str(info.launcher_link_resolves_to_snapshot))
        print(
            "  文件数=" + str(info.game_files) + "  字节=" + str(info.game_bytes)
            + "  (" + _fmt_gib(info.game_bytes) + " GiB)"
        )
        if info.error:
            print("  提示: " + info.error)


def _parse_int(value: str, default: int) -> int:
    try:
        return int(value)
    except (TypeError, ValueError):
        return default


def main(argv: list[str] | None = None) -> int:
    args = list(sys.argv[1:] if argv is None else argv)
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")  # type: ignore[attr-defined]
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")  # type: ignore[attr-defined]
    except Exception:
        pass
    try:
        manager = Manager(ManagerOptions.defaults())
        command = (args[0] if args else "status").lower()
        if command in ("status", "inspect"):
            print_status(manager.inspect(True))
            return 0
        if command == "switch" and len(args) >= 2:
            print_status(manager.switch_to(parse_region(args[1])))
            return 0
        if command == "migrate":
            initial = Region.GLOBAL
            rest = args[1:]
            if len(rest) >= 2 and rest[0].lower() == "--initial":
                initial = parse_region(rest[1])
            print_status(manager.migrate(initial))
            return 0
        if command == "repair":
            print_status(manager.repair())
            return 0
        if command == "restore":
            print_status(manager.restore_legacy())
            return 0
        if command == "launch" and len(args) >= 2:
            region = parse_region(args[1])
            tier = None
            if "--tier" in args:
                index = args.index("--tier")
                if index + 1 < len(args):
                    tier = args[index + 1]
            manager.launch_game_direct(region, tier)
            print("已请求直接启动 " + region.value)
            return 0
        if command == "launcher" and len(args) >= 2:
            manager.launch_official(parse_region(args[1]))
            print("已请求启动官方启动器 " + args[1])
            return 0
        if command == "kill-game":
            grace = 0
            if "--grace" in args:
                index = args.index("--grace")
                grace = _parse_int(args[index + 1] if index + 1 < len(args) else "", 0)
            result = manager.terminate_game_processes(grace)
            print(
                "游戏已关闭=" + str(result.game_closed).lower()
                + " 结束=" + str(result.stopped)
                + " 需要管理员=" + str(result.access_denied).lower()
                + (" 剩余主进程=" + ", ".join(result.remaining_main) if result.remaining_main else "")
            )
            return 0 if result.game_closed else 3
        if command == "kill-launcher":
            grace = 0
            if "--grace" in args:
                index = args.index("--grace")
                grace = _parse_int(args[index + 1] if index + 1 < len(args) else "", 0)
            result = manager.terminate_launcher_processes(grace)
            print(
                "启动器已关闭=" + str(not result.remaining_main).lower()
                + " 结束=" + str(result.stopped)
                + " 需要管理员=" + str(result.access_denied).lower()
            )
            return 0 if not result.remaining_main else 3
        if command in ("version", "--version", "-v"):
            print(__version__)
            return 0
        sys.stderr.write(USAGE + "\n")
        return 64
    except SwitchException as exc:
        sys.stderr.write("操作被阻止: " + str(exc) + "\n")
        return 2
    except Exception as exc:  # noqa: BLE001
        sys.stderr.write("发生错误: " + repr(exc) + "\n")
        return 1


if __name__ == "__main__":  # pragma: no cover
    raise SystemExit(main())
