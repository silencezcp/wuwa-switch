"""将启动器与 pyappify.yml 合并为单文件自解压 Setup exe。

用法：
    python tools/make_setup_exe.py

生成 dist/WuWa-Switch-Setup.exe：双击后自动把 WuWa-Switch.exe 与
pyappify.yml 解压到自身所在目录（覆盖旧文件），并启动 WuWa-Switch.exe。
使用 7-Zip 官方安装型模块 tools/7zSD.sfx（随仓库提供，无需外部依赖）。
"""
from __future__ import annotations

import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SEVENZIP = Path(r"C:\Program Files\7-Zip")
EXE_7Z = SEVENZIP / "7z.exe"
SFX_SD = ROOT / "tools" / "7zSD.sfx"

APP_EXE = ROOT / "dist" / "WuWa-Switch.exe"
APP_YML = ROOT / "pyappify.yml"
OUTPUT = ROOT / "dist" / "WuWa-Switch-Setup.exe"

# 7zSD.sfx 解压到临时目录后执行 install.cmd（RunProgram 仅支持直接可执行文件名）；
# cmd 再调用 install.ps1，通过进程链 cmd -> setup.exe 定位自身所在目录。
INSTALL_CMD = (
    "@echo off\r\n"
    'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"\r\n'
)

INSTALL_PS1 = """$ErrorActionPreference = 'Stop'
$log = Join-Path $env:TEMP 'wuwa-setup-debug.txt'
try {
  $self = Get-CimInstance Win32_Process -Filter "ProcessId=$PID"
  $cmd = Get-CimInstance Win32_Process -Filter "ProcessId=$($self.ParentProcessId)"
  $setup = Get-CimInstance Win32_Process -Filter "ProcessId=$($cmd.ParentProcessId)"
  $setupPath = $setup.ExecutablePath
  "self=$($self.ProcessId) cmd=$($cmd.ProcessId) setup=$setupPath root=$PSScriptRoot" | Set-Content -LiteralPath $log
  if (-not $setupPath) { exit 1 }
  $target = Split-Path -Parent $setupPath
  Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'WuWa-Switch.exe') -Destination (Join-Path $target 'WuWa-Switch.exe') -Force
  Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'pyappify.yml') -Destination (Join-Path $target 'pyappify.yml') -Force
  Start-Process -FilePath (Join-Path $target 'WuWa-Switch.exe') -WorkingDirectory $target
  "OK target=$target" | Add-Content -LiteralPath $log
} catch {
  "ERR $_" | Add-Content -LiteralPath $log
  exit 1
}
"""


def build() -> Path:
    for item in (EXE_7Z, SFX_SD, APP_EXE, APP_YML):
        if not item.is_file():
            raise FileNotFoundError(item)
    version = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    config = (
        ";!@Install@!UTF-8!\r\n"
        f'Title="WuWa Switch {version} Setup"\r\n'
        'Progress="no"\r\n'
        'RunProgram="install.cmd"\r\n'
        ";!@InstallEnd@!\r\n"
    ).encode("utf-8")

    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        payload = Path(tmp) / "payload"
        payload.mkdir()
        (payload / "WuWa-Switch.exe").write_bytes(APP_EXE.read_bytes())
        (payload / "pyappify.yml").write_bytes(APP_YML.read_bytes())
        (payload / "install.cmd").write_text(INSTALL_CMD, encoding="ascii")
        (payload / "install.ps1").write_text(INSTALL_PS1, encoding="ascii")
        archive = Path(tmp) / "payload.7z"
        cfg = Path(tmp) / "config.txt"
        cfg.write_bytes(config)
        subprocess.run(
            [str(EXE_7Z), "a", "-t7z", "-mx=5", "-y", str(archive),
             "WuWa-Switch.exe", "pyappify.yml", "install.cmd", "install.ps1"],
            cwd=payload,
            check=True,
            stdout=subprocess.DEVNULL,
        )
        with open(OUTPUT, "wb") as out:
            out.write(SFX_SD.read_bytes())
            out.write(cfg.read_bytes())
            out.write(archive.read_bytes())
    return OUTPUT


if __name__ == "__main__":
    try:
        result = build()
        print("[setup] built", result, result.stat().st_size, "bytes")
    except Exception as exc:  # noqa: BLE001
        print("[setup] error:", exc)
        sys.exit(1)
