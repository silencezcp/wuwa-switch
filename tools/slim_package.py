"""精简 pyappify 打包产物，并写入内置 pip 镜像配置。

用法：
    python tools/slim_package.py <pyappify 输出目录>

只保留运行时真正用到的 Qt 模块/插件、Python 标准库和 pip，
并给内置 Python 写入 pip.ini（阿里云 PyPI 镜像），
给启动器写入默认配置（Pip 镜像源 = 阿里云，无需再手动选择）。
"""
from __future__ import annotations

import json
import shutil
import sys
from pathlib import Path

APP_NAME = "WuWa-Switch"
PIP_INDEX_URL = "https://mirrors.aliyun.com/pypi/simple/"

PYSIDE_KEEP_FILES = {
    "__init__.py",
    "_config.py",
    "_git_pyside_version.py",
    "QtCore.pyd",
    "QtGui.pyd",
    "QtWidgets.pyd",
    "pyside6.abi3.dll",
    "Qt6Core.dll",
    "Qt6Gui.dll",
    "Qt6Widgets.dll",
}
PYSIDE_KEEP_DIRS = {"support"}
PYSIDE_KEEP_PLUGINS = {
    "platforms/qwindows.dll",
    "platforms/qoffscreen.dll",
    "styles/qmodernwindowsstyle.dll",
    "imageformats/qgif.dll",
    "imageformats/qicns.dll",
    "imageformats/qico.dll",
    "imageformats/qjpeg.dll",
    "imageformats/qtga.dll",
    "imageformats/qtiff.dll",
    "imageformats/qwbmp.dll",
    "imageformats/qwebp.dll",
}

PY_STDLIB_REMOVE_DIRS = [
    "tcl",
    "Lib/tkinter",
    "Lib/idlelib",
    "Lib/ensurepip",
    "Lib/lib2to3",
    "Lib/pydoc_data",
    "Lib/venv",
    "Lib/sqlite3",
    "Lib/turtledemo",
]
PY_REMOVE_FILES = [
    "DLLs/tcl86t.dll",
    "DLLs/tk86t.dll",
    "DLLs/_tkinter.pyd",
    "DLLs/sqlite3.dll",
    "DLLs/_sqlite3.pyd",
]


def _remove(path: Path) -> None:
    if path.is_symlink() or path.is_file():
        path.unlink(missing_ok=True)
    elif path.is_dir():
        shutil.rmtree(path, ignore_errors=True)


def _slim_pyside6(site_packages: Path) -> None:
    pyside = site_packages / "PySide6"
    if not pyside.is_dir():
        return
    for child in list(pyside.iterdir()):
        name = child.name.lower()
        if child.is_dir():
            if child.name in PYSIDE_KEEP_DIRS:
                continue
            if child.name == "plugins":
                for plugin in list(child.rglob("*")):
                    if plugin.is_file():
                        rel = plugin.relative_to(child).as_posix()
                        if rel not in PYSIDE_KEEP_PLUGINS:
                            _remove(plugin)
                continue
            _remove(child)
        elif child.name not in PYSIDE_KEEP_FILES:
            _remove(child)

    shiboken = site_packages / "shiboken6"
    if shiboken.is_dir():
        for child in list(shiboken.iterdir()):
            if child.is_dir() and child.name not in ("__pycache__",):
                _remove(child)
            elif child.is_file() and child.suffix.lower() in (".pyi", ".lib"):
                _remove(child)


def _slim_stdlib(python_dir: Path) -> None:
    for rel in PY_STDLIB_REMOVE_DIRS:
        _remove(python_dir / rel)
    for rel in PY_REMOVE_FILES:
        _remove(python_dir / rel)
    scripts = python_dir / "Scripts"
    if scripts.is_dir():
        for item in scripts.glob("pyside6-*"):
            _remove(item)
    for cache in python_dir.rglob("__pycache__"):
        if cache.is_dir():
            _remove(cache)


def _write_configs(package_dir: Path, app_dir: Path) -> None:
    python_dir = app_dir / "python"
    python_dir.mkdir(parents=True, exist_ok=True)
    (python_dir / "pip.ini").write_text(
        "[global]\n"
        "index-url = " + PIP_INDEX_URL + "\n"
        "trusted-host = mirrors.aliyun.com\n",
        encoding="utf-8",
    )

    config_dir = package_dir / "data" / "config"
    config_dir.mkdir(parents=True, exist_ok=True)
    (config_dir / "app_config.json").write_text(
        json.dumps(
            {
                "Default Python Version": "3.12",
                "Pip Cache Directory": "App Install Directory",
                "Language": "zh-CN",
                "Pip Index URL": PIP_INDEX_URL,
            },
            ensure_ascii=False,
            indent=2,
        )
        + "\n",
        encoding="utf-8",
    )


def slim(package_dir: Path) -> None:
    package_dir = package_dir.resolve()
    app_dir = package_dir / "data" / "apps" / APP_NAME
    python_dir = app_dir / "python"
    site_packages = python_dir / "Lib" / "site-packages"
    if not (app_dir / "working" / "main.py").is_file():
        raise SystemExit("packaged working/main.py not found: " + str(app_dir))
    if not site_packages.is_dir():
        raise SystemExit("packaged site-packages not found: " + str(site_packages))

    _slim_pyside6(site_packages)
    _slim_stdlib(python_dir)
    _write_configs(package_dir, app_dir)

    total = sum(f.stat().st_size for f in app_dir.rglob("*") if f.is_file())
    print("[slim] %s -> %.1f MB" % (app_dir, total / 1048576))


def main() -> int:
    if len(sys.argv) < 2:
        print("usage: slim_package.py <pyappify-output-dir>")
        return 2
    slim(Path(sys.argv[1]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
