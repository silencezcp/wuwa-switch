"""Build the embedded character / weapon icon pack for the gacha archive UI.

Icons come from the public Wuthering Waves wiki on KuroBBS
(https://wiki.kurobbs.com/mc/home).  The script fetches the live catalogue
lists, resizes the transparent PNG artwork, and writes a compact single-file
pack (assets/gacha/gacha-icons.bin) that WuWaSwitch embeds as a resource.

Pack layout (little endian):
  4 bytes  magic "WWGI"
  int32    version (1)
  int32    entry count
  entries:
    uint16 name UTF-8 byte length
    bytes  name (UTF-8)
    uint8  kind (0 = character, 1 = weapon)
    uint16 width
    uint16 height
    uint32 png byte length
    bytes  png data

Run:  python tools/make_gacha_icons.py
"""

import io
import json
import os
import ssl
import struct
import sys
import time
import urllib.parse
import urllib.request

from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "assets", "gacha", "gacha-icons.bin")
API_BASE = "https://api.kurobbs.com"
HEADERS = {
    "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) WuWaSwitch asset builder",
    "wiki_type": "9",
    "source": "h5",
    "devcode": "0123456789abcdef0123456789abcdef",
    "Content-Type": "application/x-www-form-urlencoded",
}
CATEGORIES = [
    (0, "character", 1105, (144, 192)),  # 共鸣者
    (1, "weapon", 1106, (128, 128)),     # 武器
]


def post_json(path, data):
    body = urllib.parse.urlencode(data).encode("utf-8")
    last = None
    for attempt in range(3):
        try:
            req = urllib.request.Request(API_BASE + path, data=body, headers=HEADERS, method="POST")
            ctx = ssl.create_default_context()
            ctx.check_hostname = False
            ctx.verify_mode = ssl.CERT_NONE
            with urllib.request.urlopen(req, timeout=40, context=ctx) as resp:
                payload = json.loads(resp.read().decode("utf-8"))
            if payload.get("code") != 200:
                raise RuntimeError("wiki API error: %s" % (payload.get("msg"),))
            return payload["data"]
        except Exception as exc:  # retry transient network failures
            last = exc
            time.sleep(1.2 * (attempt + 1))
    raise RuntimeError("wiki API request failed: %s" % (last,))


def download(url):
    last = None
    for attempt in range(3):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": HEADERS["User-Agent"]})
            ctx = ssl.create_default_context()
            ctx.check_hostname = False
            ctx.verify_mode = ssl.CERT_NONE
            with urllib.request.urlopen(req, timeout=40, context=ctx) as resp:
                return resp.read()
        except Exception as exc:
            last = exc
            time.sleep(1.0 * (attempt + 1))
    raise RuntimeError("image download failed (%s): %s" % (url, last))


def render_icon(raw, size):
    image = Image.open(io.BytesIO(raw)).convert("RGBA")
    # Keep the official artwork's aspect ratio and full canvas; the UI frames it.
    image.thumbnail(size, Image.Resampling.LANCZOS)
    canvas = Image.new("RGBA", size, (0, 0, 0, 0))
    canvas.paste(image, ((size[0] - image.width) // 2, (size[1] - image.height) // 2), image)
    out = io.BytesIO()
    canvas.save(out, "PNG", optimize=True)
    return out.getvalue()


def main():
    entries = []
    for kind, kind_name, catalogue_id, size in CATEGORIES:
        data = post_json("/wiki/core/catalogue/item/getPage", {
            "catalogueId": catalogue_id, "page": 1, "limit": 500,
        })
        records = data["results"]["records"]
        print("%s: %d wiki entries" % (kind_name, len(records)))
        for index, record in enumerate(records):
            name = (record.get("name") or "").strip()
            url = ((record.get("content") or {}).get("contentUrl") or "").strip()
            if not name or not url:
                print("  skip missing name/image:", record.get("id"))
                continue
            try:
                png = render_icon(download(url), size)
            except Exception as exc:
                print("  FAILED %s: %s" % (name, exc))
                sys.exit(1)
            if kind_name == "character":
                width, height = size
            else:
                width, height = size
            entries.append((kind, name, width, height, png))
            if (index + 1) % 25 == 0:
                print("  downloaded %d / %d" % (index + 1, len(records)))
            time.sleep(0.04)
        time.sleep(0.2)

    entries.sort(key=lambda e: (e[0], e[1]))
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "wb") as handle:
        handle.write(b"WWGI")
        handle.write(struct.pack("<ii", 1, len(entries)))
        for kind, name, width, height, png in entries:
            encoded = name.encode("utf-8")
            handle.write(struct.pack("<H", len(encoded)))
            handle.write(encoded)
            handle.write(struct.pack("<BHH I", kind, width, height, len(png)))
            handle.write(png)
    total = os.path.getsize(OUT)
    print("wrote %s: %d icons, %.2f MiB" % (OUT, len(entries), total / 1048576.0))


if __name__ == "__main__":
    main()
