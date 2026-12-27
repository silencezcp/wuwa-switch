"""进程枚举、启动与定向结束（对应 Core.cs 的进程相关逻辑）。"""

from __future__ import annotations

import ctypes
import os
import subprocess
import sys
import time
from dataclasses import dataclass, field

import psutil

from .native import IS_WINDOWS

GAME_NAMES = frozenset({"Wuthering Waves", "Client-Win64-Shipping"})
GAME_SESSION_HELPER_NAMES = frozenset({"KRSDKExternal", "KRWebClient", "KRWebRender"})
LAUNCHER_NAMES = frozenset({"launcher_main", "KRInstallExternal", "launcher"})
UPDATER_NAMES = frozenset({"launcher_updater", "KRLauncherUpdater", "uninst"})

_WM_CLOSE = 0x0010


@dataclass
class KillResult:
    stopped: int = 0
    access_denied: bool = False
    remaining_main: list[str] = field(default_factory=list)
    remaining_helpers: list[str] = field(default_factory=list)
    errors: list[str] = field(default_factory=list)

    @property
    def game_closed(self) -> bool:
        return not self.remaining_main


def _strip_exe(name: str | None) -> str:
    if not name:
        return ""
    base = os.path.basename(str(name))
    if base.lower().endswith(".exe"):
        base = base[:-4]
    return base


def list_process_names() -> list[str]:
    """列出当前进程名（去掉 .exe 后缀，忽略大小写去重）。"""
    names: list[str] = []
    seen: set[str] = set()
    try:
        for proc in psutil.process_iter(["name"]):
            name = _strip_exe(proc.info.get("name"))
            key = name.lower()
            if name and key not in seen:
                seen.add(key)
                names.append(name)
    except Exception:
        pass
    return names


def snapshot_targets(names: set[str] | frozenset[str]) -> list[tuple[int, str]]:
    wanted = {n.lower() for n in names}
    found: list[tuple[int, str]] = []
    for proc in psutil.process_iter(["pid", "name"]):
        try:
            name = _strip_exe(proc.info.get("name"))
            if name and name.lower() in wanted:
                found.append((proc.info["pid"], name))
        except Exception:
            continue
    return found


_snapshot_targets = snapshot_targets


def _is_alive(pid: int) -> bool:
    try:
        proc = psutil.Process(pid)
        return proc.is_running() and proc.status() != psutil.STATUS_ZOMBIE
    except (psutil.NoSuchProcess, psutil.AccessDenied):
        return False


def _close_main_window(pid: int) -> None:
    """向指定进程的可见顶层窗口发送 WM_CLOSE（等价 C# Process.CloseMainWindow）。"""
    if not IS_WINDOWS:
        return
    try:
        user32 = ctypes.WinDLL("user32", use_last_error=True)
        enum_proc = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
        user32.GetWindowThreadProcessId.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_uint32)]
        user32.GetWindow.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
        user32.GetWindow.restype = ctypes.c_void_p
        user32.IsWindowVisible.argtypes = [ctypes.c_void_p]
        user32.PostMessageW.argtypes = [ctypes.c_void_p, ctypes.c_uint32, ctypes.c_void_p, ctypes.c_void_p]
        found: list[int] = []

        def _callback(hwnd, _lparam):
            window_pid = ctypes.c_uint32()
            user32.GetWindowThreadProcessId(hwnd, ctypes.byref(window_pid))
            if window_pid.value == pid and user32.IsWindowVisible(hwnd):
                if not user32.GetWindow(hwnd, 4):  # GW_OWNER == 0 → 主窗口
                    found.append(hwnd)
            return True

        user32.EnumWindows(enum_proc(_callback), None)
        for hwnd in found:
            user32.PostMessageW(hwnd, _WM_CLOSE, None, None)
    except Exception:
        pass


def terminate_named_processes(
    names: frozenset[str],
    main_names: frozenset[str],
    grace_ms: int,
    wait_ms: int,
) -> KillResult:
    """结束指定名称的进程：先礼貌关闭主窗口，grace 后强制结束，再等待退出。

    main_names 中的进程若仍存活会记入 remaining_main（并视为需要管理员权限），
    其余记入 remaining_helpers。不触碰集合之外的任何进程。
    """
    result = KillResult()
    targets = _snapshot_targets(set(names))
    if not targets:
        return result
    main_lower = {n.lower() for n in main_names}
    target_names = {pid: name for pid, name in targets}

    for pid, name in targets:
        if name.lower() in main_lower and _is_alive(pid):
            _close_main_window(pid)

    deadline = time.monotonic() + max(0, grace_ms) / 1000.0
    while grace_ms > 0 and time.monotonic() < deadline:
        if not any(_is_alive(pid) for pid, _ in targets if target_names[pid].lower() in main_lower):
            break
        time.sleep(0.07)

    for pid, name in targets:
        if not _is_alive(pid):
            continue
        try:
            proc = psutil.Process(pid)
            proc.terminate()
            result.stopped += 1
        except psutil.NoSuchProcess:
            pass
        except psutil.AccessDenied:
            result.access_denied = True
        except Exception as exc:  # noqa: BLE001 - 与 C# 一致收集错误
            result.errors.append(f"{name}: {exc}")

    deadline = time.monotonic() + max(0, wait_ms) / 1000.0
    while time.monotonic() < deadline:
        if not any(_is_alive(pid) for pid, _ in targets):
            break
        time.sleep(0.08)

    for pid, name in targets:
        if not _is_alive(pid):
            continue
        label = f"{name} ({pid})"
        if name.lower() in main_lower:
            result.remaining_main.append(label)
            result.access_denied = True
        else:
            result.remaining_helpers.append(label)
    return result


def find_running(names: frozenset[str]) -> list[str]:
    """返回当前正在运行、且名称属于给定集合的进程名（排序后）。"""
    wanted = {n.lower() for n in names}
    found = {name for _, name in _snapshot_targets(wanted)}
    if not found:
        # 保留原始大小写
        for proc in psutil.process_iter(["name"]):
            try:
                name = _strip_exe(proc.info.get("name"))
                if name and name.lower() in wanted:
                    found.add(name)
            except Exception:
                continue
    return sorted(found)


def launch_detached(exe: str, arguments: str | None = None, cwd: str | None = None) -> None:
    """通过 ShellExecute 启动外部程序（等价 C# UseShellExecute=true），不等待退出。"""
    if IS_WINDOWS:
        if arguments:
            os.startfile(exe, arguments=arguments, cwd=cwd)
        elif cwd:
            os.startfile(exe, cwd=cwd)
        else:
            os.startfile(exe)
        return
    args = [exe] + (arguments.split() if arguments else [])
    subprocess.Popen(args, cwd=cwd, start_new_session=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


if __name__ == "__main__":  # pragma: no cover
    sys.stdout.write("\n".join(list_process_names()))
