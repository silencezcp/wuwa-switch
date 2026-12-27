"""Increment the project patch version by 0.0.1 and sync AssemblyInfo.cs."""
from __future__ import annotations

import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VERSION_FILE = ROOT / "VERSION"
ASSEMBLY_FILE = ROOT / "src" / "AssemblyInfo.cs"


def read_version() -> tuple[int, int, int]:
    text = VERSION_FILE.read_text(encoding="utf-8").strip()
    parts = [int(x) for x in text.split(".")]
    while len(parts) < 3:
        parts.append(0)
    return parts[0], parts[1], parts[2]


def write_version(version: tuple[int, int, int]) -> str:
    text = ".".join(str(x) for x in version)
    VERSION_FILE.write_text(text + "\n", encoding="utf-8")
    content = ASSEMBLY_FILE.read_text(encoding="utf-8-sig")
    full = text + ".0"
    content = re.sub(r'AssemblyVersion\("[^"]+"\)', 'AssemblyVersion("' + full + '")', content)
    content = re.sub(r'AssemblyFileVersion\("[^"]+"\)', 'AssemblyFileVersion("' + full + '")', content)
    ASSEMBLY_FILE.write_text(content, encoding="utf-8-sig")
    return text


def main() -> None:
    major, minor, patch = read_version()
    if "--sync-only" in sys.argv:
        print(write_version((major, minor, patch)))
        return
    print(write_version((major, minor, patch + 1)))


if __name__ == "__main__":
    main()
