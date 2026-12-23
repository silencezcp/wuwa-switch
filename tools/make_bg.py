"""Rebuild assets/bg/official-bg.bin from an official background video.

The runtime copies the newest official background automatically (see
src/BackgroundMedia.cs); this script only refreshes the built-in fallback
that ships inside the exe. Requires ffmpeg (set FFMPEG or put it on PATH).

Example:
    python tools/make_bg.py --video 20261218.mp4
    python tools/make_bg.py --url https://.../background.mp4
"""
from __future__ import annotations

import argparse
import hashlib
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_OUT = ROOT / "assets" / "bg" / "official-bg.bin"
WIDTH, HEIGHT, FPS, QUALITY = 2048, 1216, 12, 3


def find_ffmpeg() -> str:
    env = os.environ.get("FFMPEG")
    if env and Path(env).exists():
        return env
    found = shutil.which("ffmpeg")
    if found:
        return found
    local = Path.home() / ".dsh-wallpaper-engine" / "ffmpeg" / "ffmpeg.exe"
    if local.exists():
        return str(local)
    raise SystemExit("ffmpeg not found; set the FFMPEG environment variable")


def download(url: str, dest: Path) -> Path:
    req = urllib.request.Request(url, headers={"User-Agent": "WuWaSwitch/1.0"})
    with urllib.request.urlopen(req, timeout=120) as response, dest.open("wb") as output:
        shutil.copyfileobj(response, output)
    return dest


def main() -> int:
    parser = argparse.ArgumentParser(description="Build the embedded WWBG background frame pack")
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--video", help="local official background mp4")
    source.add_argument("--url", help="official background mp4 URL to download")
    parser.add_argument("--ffmpeg", default=None, help="path to ffmpeg")
    parser.add_argument("--out", default=str(DEFAULT_OUT), help="output WWBG file")
    args = parser.parse_args()

    ffmpeg = args.ffmpeg or find_ffmpeg()
    with tempfile.TemporaryDirectory(prefix="wuwa-bg-") as tmp:
        tmp_dir = Path(tmp)
        video = Path(args.video) if args.video else download(args.url, tmp_dir / "background.mp4")
        if not video.exists():
            raise SystemExit(f"video not found: {video}")
        frames_dir = tmp_dir / "frames"
        frames_dir.mkdir()
        subprocess.run(
            [
                ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-i", str(video),
                "-vf", f"fps={FPS},scale={WIDTH}:{HEIGHT}:flags=lanczos",
                "-q:v", str(QUALITY), "-start_number", "0", str(frames_dir / "f%03d.jpg"),
            ],
            check=True,
        )
        files = sorted(frames_dir.glob("f*.jpg"))
        if not files:
            raise SystemExit("ffmpeg produced no frames")
        frames = [f.read_bytes() for f in files]
        count = len(frames)
        data_start = 28 + count * 12
        offsets, lengths, cursor = [], [], data_start
        for frame in frames:
            offsets.append(cursor)
            lengths.append(len(frame))
            cursor += len(frame)
        pack = bytearray(b"WWBG" + struct.pack("<iiiii", 1, count, WIDTH, HEIGHT, FPS) + b"\0\0\0\0")
        pack += b"".join(struct.pack("<q", value) for value in offsets)
        pack += b"".join(struct.pack("<i", value) for value in lengths)
        pack += b"".join(frames)
        digest = hashlib.md5(video.read_bytes()).hexdigest()

    out = Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_bytes(pack)
    print(f"wrote {out} ({len(pack)} bytes, {count} frames, {WIDTH}x{HEIGHT} @ {FPS} fps)")
    print(f"source video md5: {digest}")
    print("If this embeds a newer official clip, update BackgroundMedia.EmbeddedSourceMd5 in src/BackgroundMedia.cs")
    return 0


if __name__ == "__main__":
    sys.exit(main())
