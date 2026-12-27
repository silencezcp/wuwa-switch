"""Build the application icon from the official Wuthering Waves game icon."""
from __future__ import annotations

from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "assets"
SIZE = 1024


def make_icon() -> Image.Image:
    src = Image.open(ASSETS / "wuwa-logo.png").convert("RGBA")
    src = src.resize((SIZE, SIZE), Image.Resampling.LANCZOS)
    mask = Image.new("L", (SIZE, SIZE), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, SIZE - 1, SIZE - 1), radius=228, fill=255)
    src.putalpha(mask)
    return src


def main() -> None:
    icon = make_icon()
    icon.save(ASSETS / "app-icon.png")
    icon.save(
        ASSETS / "app.ico",
        format="ICO",
        sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)],
    )
    print("icon:", ASSETS / "app.ico")


if __name__ == "__main__":
    main()
