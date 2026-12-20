"""Build the original WuWa Switch application icon (no third-party artwork)."""
from __future__ import annotations

import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter


ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "assets"
ASSETS.mkdir(exist_ok=True)
SIZE = 1024


def vertical_gradient(top: tuple[int, int, int], bottom: tuple[int, int, int]) -> Image.Image:
    t = np.linspace(0.0, 1.0, SIZE, dtype=np.float32)[:, None, None]
    top_arr = np.array(top, dtype=np.float32)[None, None, :]
    bottom_arr = np.array(bottom, dtype=np.float32)[None, None, :]
    rgb = np.repeat(top_arr * (1 - t) + bottom_arr * t, SIZE, axis=1)
    return Image.fromarray(np.clip(rgb, 0, 255).astype(np.uint8), "RGB").convert("RGBA")


def rounded_mask(inset: int, radius: int) -> Image.Image:
    mask = Image.new("L", (SIZE, SIZE), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (inset, inset, SIZE - inset - 1, SIZE - inset - 1), radius=radius, fill=255
    )
    return mask


YY, XX = np.mgrid[0:SIZE, 0:SIZE].astype(np.float32)


def arc_mask(center: tuple[float, float], radius: float, start: float, end: float, width: int) -> Image.Image:
    """Analytic round-capped arc, clean at every icon size."""
    dx, dy = XX - center[0], YY - center[1]
    dist = np.sqrt(dx * dx + dy * dy)
    angle = np.degrees(np.arctan2(dy, dx))
    angle = np.where(angle < 0, angle + 360.0, angle)
    if end > 360:
        in_angle = (angle >= start) | (angle <= end - 360.0)
    else:
        in_angle = (angle >= start) & (angle <= end)
    coverage = np.clip(width / 2.0 + 0.5 - np.abs(dist - radius), 0, 1) * in_angle
    for endpoint in (start, end):
        a = math.radians(endpoint)
        px, py = center[0] + radius * math.cos(a), center[1] + radius * math.sin(a)
        cap = np.clip(width / 2.0 + 0.5 - np.sqrt((XX - px) ** 2 + (YY - py) ** 2), 0, 1)
        coverage = np.maximum(coverage, cap)
    return Image.fromarray((coverage * 255).astype(np.uint8), "L")


def dot_mask(bounds: tuple[float, float, float, float]) -> Image.Image:
    cx, cy = (bounds[0] + bounds[2]) / 2.0, (bounds[1] + bounds[3]) / 2.0
    radius = (bounds[2] - bounds[0]) / 2.0
    dist = np.sqrt((XX - cx) ** 2 + (YY - cy) ** 2)
    return Image.fromarray((np.clip(radius + 0.5 - dist, 0, 1) * 255).astype(np.uint8), "L")


def gradient_color(mask: Image.Image, c1: tuple[int, int, int], c2: tuple[int, int, int], angle: float) -> Image.Image:
    yy, xx = np.mgrid[0:SIZE, 0:SIZE].astype(np.float32) / SIZE
    t = np.clip((xx - 0.5) * math.cos(angle) + (yy - 0.5) * math.sin(angle) + 0.5, 0, 1)
    arr = np.empty((SIZE, SIZE, 4), dtype=np.uint8)
    for ch in range(3):
        arr[..., ch] = (c1[ch] * (1 - t) + c2[ch] * t).astype(np.uint8)
    arr[..., 3] = np.array(mask)
    return Image.fromarray(arr, "RGBA")


def make_icon() -> Image.Image:
    canvas = vertical_gradient((18, 25, 47), (7, 10, 22))
    tile_mask = rounded_mask(26, 228)

    # Soft coral and teal glows behind each half of the mark.
    glow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.ellipse((120, 280, 620, 820), fill=(255, 118, 98, 88))
    gd.ellipse((410, 230, 900, 770), fill=(64, 211, 204, 82))
    glow = glow.filter(ImageFilter.GaussianBlur(145))
    canvas = Image.alpha_composite(canvas, Image.composite(glow, Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0)), tile_mask))
    canvas.putalpha(tile_mask)

    overlay = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    od = ImageDraw.Draw(overlay)

    # A thin orbit hints at one shared, switchable portal.
    od.ellipse((176, 176, 848, 848), outline=(156, 179, 221, 43), width=9)
    for deg in (308, 128):
        a = math.radians(deg)
        x, y = 512 + 336 * math.cos(a), 512 + 336 * math.sin(a)
        od.ellipse((x - 11, y - 11, x + 11, y + 11), fill=(225, 235, 252, 166))

    # Two waves curl around the same centre: warm = CN, cool = Global.
    warm_mask = arc_mask((579, 512), 238, 112, 248, 96)
    cool_mask = arc_mask((445, 512), 238, 292, 428, 96)

    warm = gradient_color(warm_mask, (255, 123, 102), (255, 198, 116), math.radians(35))
    cool = gradient_color(cool_mask, (63, 226, 207), (94, 151, 255), math.radians(38))
    overlay = Image.alpha_composite(overlay, warm)
    overlay = Image.alpha_composite(overlay, cool)
    canvas = Image.alpha_composite(canvas, overlay)

    # A fine rim keeps the tile crisp on both light and dark taskbars.
    rim_mask = rounded_mask(30, 226)
    inner_mask = rounded_mask(40, 217)
    rim = Image.new("RGBA", (SIZE, SIZE), (128, 153, 205, 102))
    rim.putalpha(Image.fromarray(np.clip(np.array(rim_mask, dtype=np.int16) - np.array(inner_mask, dtype=np.int16), 0, 255).astype(np.uint8)))
    canvas = Image.alpha_composite(canvas, rim)
    canvas.putalpha(tile_mask)
    return canvas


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
