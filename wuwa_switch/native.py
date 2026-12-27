"""Windows 原生辅助函数（对应 Core.cs 的 Native / ManagerLock）。"""

from __future__ import annotations

import ctypes
import os
import re
import subprocess
import sys
import time

IS_WINDOWS = os.name == "nt"

_FILE_ATTRIBUTE_REPARSE_POINT = 0x400
_INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value
_OPEN_EXISTING = 3
_FILE_FLAG_BACKUP_SEMANTICS = 0x02000000
_MUTEX_NAME = "Local\\WuWaSwitch.Manager.v1"


class NativeError(OSError):
    pass


if IS_WINDOWS:
    _kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

    _kernel32.GetFileAttributesW.argtypes = [ctypes.c_wchar_p]
    _kernel32.GetFileAttributesW.restype = ctypes.c_uint32

    _kernel32.CreateFileW.argtypes = [
        ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
        ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
    ]
    _kernel32.CreateFileW.restype = ctypes.c_void_p

    _kernel32.GetFinalPathNameByHandleW.argtypes = [
        ctypes.c_void_p, ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32,
    ]
    _kernel32.GetFinalPathNameByHandleW.restype = ctypes.c_uint32

    _kernel32.CloseHandle.argtypes = [ctypes.c_void_p]
    _kernel32.CloseHandle.restype = ctypes.c_int

    _kernel32.CreateMutexW.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_wchar_p]
    _kernel32.CreateMutexW.restype = ctypes.c_void_p
    _kernel32.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
    _kernel32.WaitForSingleObject.restype = ctypes.c_uint32
    _kernel32.ReleaseMutex.argtypes = [ctypes.c_void_p]
    _kernel32.ReleaseMutex.restype = ctypes.c_int

    _version = ctypes.WinDLL("version", use_last_error=True)
    _version.GetFileVersionInfoSizeW.argtypes = [ctypes.c_wchar_p, ctypes.c_void_p]
    _version.GetFileVersionInfoSizeW.restype = ctypes.c_uint32
    _version.GetFileVersionInfoW.argtypes = [
        ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
    ]
    _version.GetFileVersionInfoW.restype = ctypes.c_int
    _version.VerQueryValueW.argtypes = [
        ctypes.c_void_p, ctypes.c_wchar_p, ctypes.POINTER(ctypes.c_void_p),
        ctypes.POINTER(ctypes.c_uint32),
    ]
    _version.VerQueryValueW.restype = ctypes.c_int


def is_reparse_point(path: str) -> bool:
    """判断路径是否为重解析点（目录联接 / 符号链接）。"""
    if not IS_WINDOWS:
        return os.path.islink(path)
    attrs = _kernel32.GetFileAttributesW(path)
    if attrs == 0xFFFFFFFF:
        raise NativeError("无法读取路径属性：" + path)
    return bool(attrs & _FILE_ATTRIBUTE_REPARSE_POINT)


def resolve_final_path(path: str) -> str:
    """解析路径最终指向（跟随目录联接 / 符号链接）。"""
    if not IS_WINDOWS:
        return os.path.realpath(path)
    handle = _kernel32.CreateFileW(
        path, 0, 7, None, _OPEN_EXISTING, _FILE_FLAG_BACKUP_SEMANTICS, None
    )
    if handle == _INVALID_HANDLE_VALUE or handle is None:
        raise NativeError("无法解析目录入口：" + path + " (Win32 %d)" % ctypes.get_last_error())
    try:
        size = 1024
        while True:
            buffer = ctypes.create_unicode_buffer(size)
            length = _kernel32.GetFinalPathNameByHandleW(handle, buffer, size, 0)
            if length == 0:
                raise NativeError("无法解析最终路径：" + path)
            if length < size:
                value = buffer.value
                break
            size = length + 1
        if value.upper().startswith("\\\\?\\UNC\\"):
            value = "\\\\" + value[8:]
        elif value.startswith("\\\\?\\"):
            value = value[4:]
        return os.path.abspath(value)
    finally:
        _kernel32.CloseHandle(handle)


def _normalize_for_compare(value: str) -> str:
    return os.path.normcase(os.path.abspath(value)).rstrip("\\/")


def same_path(a: str | None, b: str | None) -> bool:
    if not a or not b:
        return False
    try:
        return _normalize_for_compare(a) == _normalize_for_compare(b)
    except (OSError, ValueError):
        return False


def create_junction(link: str, target: str) -> None:
    """创建 NTFS 目录联接（mklink /J），并校验解析结果。"""
    if os.path.lexists(link):
        raise OSError("创建链接的位置已存在：" + link)
    if not os.path.isdir(target):
        raise OSError("链接目标不存在：" + target)
    if not IS_WINDOWS:
        os.symlink(os.path.abspath(target), link, target_is_directory=True)
        return
    for value in (link, target):
        if '"' in value:
            raise OSError("路径中不支持双引号：" + value)
    command = 'cmd.exe /d /c mklink /J "{}" "{}"'.format(link, target)
    try:
        proc = subprocess.run(
            command,
            shell=False,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            timeout=30,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
        output = (proc.stderr or proc.stdout or b"").decode("mbcs", errors="replace")
    except subprocess.TimeoutExpired as exc:
        raise OSError("创建目录入口超时：" + link) from exc
    if proc.returncode != 0 or not os.path.isdir(link):
        raise OSError("无法创建目录入口 {}：{}".format(link, output.strip()))
    if not is_reparse_point(link):
        raise OSError("系统没有把入口创建为目录链接：" + link)
    actual = resolve_final_path(link)
    expected = resolve_final_path(target)
    if not same_path(actual, expected):
        raise OSError("新目录入口解析结果不正确：{} -> {}".format(link, actual))


def remove_junction(link: str) -> None:
    """仅删除链接目录项，不删除其指向的目标内容。"""
    if not os.path.lexists(link):
        return
    if not is_reparse_point(link):
        raise OSError("拒绝删除非链接目录：" + link)
    os.rmdir(link)


class ManagerLock:
    """跨进程互斥锁，与 C# 版共用同一命名互斥量 Local\\WuWaSwitch.Manager.v1。"""

    def __init__(self, name: str = _MUTEX_NAME, timeout_ms: int = 4000):
        self._handle = None
        self._held = False
        if not IS_WINDOWS:
            return
        self._handle = _kernel32.CreateMutexW(None, 0, name)
        if not self._handle:
            raise OSError("无法创建管理互斥量")
        result = _kernel32.WaitForSingleObject(self._handle, timeout_ms)
        if result in (0x00000000, 0x00000080):  # WAIT_OBJECT_0 / WAIT_ABANDONED
            self._held = True
        else:
            _kernel32.CloseHandle(self._handle)
            self._handle = None
            raise TimeoutError("另一个目录管理操作正在进行，请稍后重试。")

    def release(self) -> None:
        if IS_WINDOWS and self._handle:
            if self._held:
                try:
                    _kernel32.ReleaseMutex(self._handle)
                except Exception:
                    pass
                self._held = False
            _kernel32.CloseHandle(self._handle)
            self._handle = None

    def __enter__(self) -> "ManagerLock":
        return self

    def __exit__(self, exc_type, exc, tb) -> None:
        self.release()


def get_file_version(path: str) -> str:
    """读取 PE 文件的 FileVersion（如 3.2.0.2）；失败返回空字符串。"""
    if not IS_WINDOWS or not os.path.isfile(path):
        return ""
    try:
        size = _version.GetFileVersionInfoSizeW(path, None)
        if not size:
            return ""
        buffer = ctypes.create_string_buffer(size)
        if not _version.GetFileVersionInfoW(path, 0, size, buffer):
            return ""
        pointer = ctypes.c_void_p()
        length = ctypes.c_uint32()
        if not _version.VerQueryValueW(buffer, "\\", ctypes.byref(pointer), ctypes.byref(length)):
            return ""
        if not pointer.value or length.value < 52:
            return ""
        # VS_FIXEDFILEINFO: dwSignature, dwStrucVersion, dwFileVersionMS, dwFileVersionLS ...
        raw = ctypes.string_at(pointer.value, 52)
        import struct

        signature, _, ms, ls = struct.unpack_from("<IIII", raw, 0)
        if signature != 0xFEEF04BD:
            return ""
        return "{}.{}.{}.{}".format(
            (ms >> 16) & 0xFFFF, ms & 0xFFFF, (ls >> 16) & 0xFFFF, ls & 0xFFFF
        )
    except Exception:
        return ""


if __name__ == "__main__":  # pragma: no cover - 手动自检
    sys.stdout.write(str(is_reparse_point(sys.executable)))
