"""WuWa Switch —— 鸣潮双服切换台（Python 版）。

本包为原 C#「鸣潮 · 双服切换台」的 Python 迁移版本：
- 保留原有数据目录（E:\\WuWa Switch）与 settings.json / state.json 格式，用户数据 JSON 统一收拢到 `data/userdata/` 并自动迁移旧文件；
- 通过 pyappify 打包发布并从 Gitee 仓库自动更新。
"""

from __future__ import annotations

import os
from pathlib import Path

APP_NAME = "WuWa Switch"
APP_TITLE = "鸣潮 · 双服切换台"


def _read_version() -> str:
    """从仓库根目录 VERSION 文件读取版本号，缺失时回退到内置版本。"""
    candidates = [
        Path(__file__).resolve().parent.parent / "VERSION",
        Path(getattr(__import__("sys"), "_MEIPASS", "")) / "VERSION",
    ]
    for path in candidates:
        try:
            if path.is_file():
                text = path.read_text(encoding="utf-8").strip()
                if text:
                    return text
        except OSError:
            pass
    return "1.1.0"


__version__ = _read_version()
