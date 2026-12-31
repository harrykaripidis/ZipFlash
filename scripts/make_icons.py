#!/usr/bin/env python3
"""Renders the ZipFlash SVG logo assets to PNG/ICO using a headless Chromium browser (Edge/Chrome).

Usage: python scripts/make_icons.py
Requires: Pillow, Microsoft Edge or Google Chrome.
"""
from __future__ import annotations

import io
import os
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "assets"

BROWSER_CANDIDATES = [
    os.environ.get("BROWSER_PATH", ""),
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files\Google\Chrome\Application\chrome.exe",
    shutil.which("msedge") or "",
    shutil.which("chromium") or "",
    shutil.which("chromium-browser") or "",
    shutil.which("google-chrome") or "",
]


def find_browser() -> str:
    for candidate in BROWSER_CANDIDATES:
        if candidate and Path(candidate).exists():
            return candidate
    raise SystemExit("No Chromium-based browser found. Set BROWSER_PATH.")


def render_svg(browser: str, svg_path: Path, png_path: Path, size: int) -> None:
    """Renders an SVG into a transparent square PNG of the given size."""
    with tempfile.TemporaryDirectory() as tmp:
        html = Path(tmp) / "page.html"
        svg_url = svg_path.as_uri()
        html.write_text(
            "<!doctype html><html><head><style>"
            "html,body{margin:0;padding:0;background:transparent;overflow:hidden}"
            f"img{{display:block;width:{size}px;height:{size}px}}"
            "</style></head><body>"
            f'<img src="{svg_url}">'
            "</body></html>",
            encoding="utf-8",
        )
        cmd = [
            browser,
            "--headless=new",
            "--disable-gpu",
            "--hide-scrollbars",
            "--force-device-scale-factor=1",
            "--default-background-color=00000000",
            f"--window-size={size},{size}",
            f"--screenshot={png_path}",
            html.as_uri(),
        ]
        subprocess.run(cmd, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if not png_path.exists():
        raise SystemExit(f"Browser did not produce {png_path}")
    with Image.open(png_path) as im:
        if im.size != (size, size):
            print(f"warning: {png_path.name} is {im.size}, expected {size}x{size}")


def ico_images(blob: bytes) -> list[bytes]:
    """Returns the raw image blobs stored in an ICO file."""
    reserved, kind, count = struct.unpack_from("<HHH", blob, 0)
    assert reserved == 0 and kind == 1
    result = []
    for i in range(count):
        width, height, colors, res, planes, bpp, size, offset = struct.unpack_from("<BBBBHHII", blob, 6 + i * 16)
        result.append(blob[offset:offset + size])
    return result


def save_ico(image: Image.Image, sizes: list[tuple[int, int]]) -> bytes:
    buf = io.BytesIO()
    image.save(buf, format="ICO", sizes=sizes)
    return buf.getvalue()


def merge_ico(blobs: list[bytes], out_path: Path) -> None:
    images: list[bytes] = []
    for blob in blobs:
        images.extend(ico_images(blob))
    count = len(images)

    def dims(blob: bytes) -> tuple[int, int]:
        with Image.open(io.BytesIO(blob)) as im:
            return im.size

    header = struct.pack("<HHH", 0, 1, count)
    entries = b""
    data = b""
    offset = 6 + 16 * count
    for blob in sorted(images, key=lambda b: dims(b)[0]):
        w, h = dims(blob)
        entries += struct.pack("<BBBBHHII", w if w < 256 else 0, h if h < 256 else 0, 0, 0, 1, 32, len(blob), offset)
        data += blob
        offset += len(blob)
    out_path.write_bytes(header + entries + data)


def main() -> None:
    browser = find_browser()
    print("Browser:", browser)

    # Full-detail logo (folder + bolt) for large sizes and the README.
    full_png = ASSETS / "logo-512.png"
    render_svg(browser, ASSETS / "logo.svg", full_png, 512)
    # Simplified bold bolt for small sizes where the folder detail would turn to mush.
    small_png = ASSETS / "logo-small-256.png"
    render_svg(browser, ASSETS / "logo-small.svg", small_png, 256)

    full = Image.open(full_png).convert("RGBA")
    small = Image.open(small_png).convert("RGBA")

    for size in (256, 128, 64, 48, 32, 16):
        full.resize((size, size), Image.Resampling.LANCZOS).save(ASSETS / f"logo-{size}.png")
    small.resize((256, 256), Image.Resampling.LANCZOS).save(ASSETS / "logo-small-256.png")
    small.resize((64, 64), Image.Resampling.LANCZOS).save(ASSETS / "logo-small-64.png")

    # Application icon: small glyph for 16-40 px, detailed logo for 48-256 px.
    small_sizes = [(s, s) for s in (16, 20, 24, 32, 40)]
    full_sizes = [(s, s) for s in (48, 64, 128, 256)]
    merge_ico([save_ico(small, small_sizes), save_ico(full, full_sizes)], ASSETS / "icon.ico")

    ico = ASSETS / "icon.ico"
    with Image.open(ico) as im:
        print("icon.ico sizes:", sorted(im.info.get("sizes", [])))
    print("Done.")


if __name__ == "__main__":
    main()
