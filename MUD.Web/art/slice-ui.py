#!/usr/bin/env python3
"""Slice recipe for the website's UI artwork (the owner's sheet, MUD.Web/art/ui-slices).

Run:  python3 -I MUD.Web/art/slice-ui.py        (needs Pillow with WebP)
Writes the WebP pieces to MUD.Web/wwwroot/img/ and prints sizes and the text-contrast numbers the CSS decisions rest on.

Names (the owner's, ui-slices/NAMES.md): Stone header, Section bar, Section arrow, Panel (Panel border, Panel fill),
Long teal button, Cream button (gold), Teal button (gold), Cream button (bronze), Teal button (silver).

THE RECIPE. Every piece that varies in width is a 3-SLICE: LEFT END CAP | MIDDLE | RIGHT END CAP.
  * The caps are crops of the cutout, full height: crop rectangle (x0, 0, x1, height), x ranges in PIECES below (SOURCE pixels of
    the 1224 px wide sheet). They carry the pointed ends and the corner ornament.
  * The MIDDLE is a plain stretch of the piece (the x range below) mirrored once next to itself, so the tile is seamless.
  * <name>-caps.webp is [left cap | right cap] side by side: the CSS uses it as a border-image with slice `0 CAP 0 CAP` and a
    border width of CAP/2 on the left and right only (a border-image middle is stretched, never repeated, so it is not used).
  * <name>-m.webp is the middle tile alone: the CSS repeats it (background-repeat: repeat-x, size `auto 100%`, clipped to the
    padding box) as the interior between the caps, so the texture is never stretched sideways.
  * Everything is resampled to a height of 2 x the CSS height, so the CSS draws every piece at half its file size: one image
    pixel per device pixel on a 2x phone (the sheet is 1224 px wide: a piece looks soft when drawn bigger than its pixel size).
Panel: the Panel border is rebuilt compactly (288 x 288): the four 72 px Panel corners and the Panel edge (a 72 px sample mirrored
  next to itself, so it repeats seamlessly), centre transparent; border-image-slice 72. The Panel fill is the owner's 256x256 tile.
Section arrow: points DOWN, converted losslessly; CSS rotates it.
"""
import os
import sys
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(HERE, "ui-slices")
OUT = os.path.join(HERE, "..", "wwwroot", "img")

# name: (source, left cap x0..x1, middle x0..x1, right cap x0..x1, file height px (2 x css height), quality)
PIECES = {
    "section-bar":         ("parts/section-bar-no-arrow.png",     (0, 56), (300, 600), (1149, 1205), 104, 80),   # 52 css px
    "teal-button-gold":    ("cutout/06-button-teal-gold.png",     (0, 66), (120, 270), (328, 394), 88, 80),      # 44 css px
    "cream-button-gold":   ("cutout/05-button-cream-gold.png",    (0, 60), (100, 250), (305, 365), 88, 80),
    "cream-button-bronze": ("cutout/07-button-cream-bronze.png",  (0, 60), (100, 250), (312, 372), 88, 80),
    "teal-button-silver":  ("cutout/08-button-teal-silver.png",   (0, 66), (120, 270), (329, 395), 88, 80),
    "long-teal-button":    ("cutout/04-button-teal-long.png",     (0, 80), (200, 600), (726, 806), 104, 80),     # 52 css px
    "stone-header":        ("cutout/01-header-stone.png",         (0, 80), (100, 300), (1144, 1224), 176, 78),   # 88 css px
}
HEADER_CENTRE = (556, 668)     # the spikes at the top and bottom middle of the Stone header, laid over the middle by the CSS
# Black laid over the middles by the CSS (alpha) where light text sits on them; the numbers printed below are measured after it.
SHADE = {"section-bar": 0.25, "teal-button-gold": 0.25, "teal-button-silver": 0.25, "long-teal-button": 0.25, "stone-header": 0.4}


def rgba(rel):
    return Image.open(os.path.join(SRC, rel)).convert("RGBA")


def scaled(im, height):
    # the width is rounded to an even number of pixels so the piece is a whole number of CSS pixels at half size
    return im.resize((max(2, 2 * round(im.width * height / im.height / 2)), height), Image.Resampling.LANCZOS)


def save(im, name, quality, lossless=False):
    path = os.path.join(OUT, name)
    im.save(path, "WEBP", quality=quality, method=6, lossless=lossless)
    size = os.path.getsize(path)
    print(f"{name:34s} {im.width:4d}x{im.height:<4d} {size:7d} bytes")
    return size


def lin(c):
    c /= 255
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def lum(p):
    return 0.2126 * lin(p[0]) + 0.7152 * lin(p[1]) + 0.0722 * lin(p[2])


def band_extremes(im):
    """(darkest, lightest) relative luminance (0.1 and 99.9 percentile of the opaque pixels): where the text sits."""
    ls = sorted(lum(p) for p in im.get_flattened_data() if p[3] > 200)
    return ls[int(len(ls) * 0.001)], ls[int(len(ls) * 0.999)]


def main():
    os.makedirs(OUT, exist_ok=True)
    total = 0
    for name, (src, left, mid, right, height, q) in PIECES.items():
        im = rgba(src)
        h = im.height
        m = im.crop((mid[0], 0, mid[1], h))
        tile = Image.new("RGBA", (m.width * 2, h))
        tile.paste(m, (0, 0))
        tile.paste(m.transpose(Image.Transpose.FLIP_LEFT_RIGHT), (m.width, 0))
        parts = [scaled(p, height) for p in (im.crop((left[0], 0, left[1], h)), tile, im.crop((right[0], 0, right[1], h)))]
        caps = Image.new("RGBA", (parts[0].width + parts[2].width, height), (0, 0, 0, 0))
        caps.paste(parts[0], (0, 0))
        caps.paste(parts[2], (parts[0].width, 0))
        print(f"  {name}: left cap {parts[0].width}, middle tile {parts[1].width}, right cap {parts[2].width} (file px; CSS draws half)")
        total += save(caps, f"{name}-caps.webp", q)
        total += save(parts[1], f"{name}-m.webp", q)
        shade = SHADE.get(name, 0)
        band = im.crop((mid[0], int(h * 0.3), mid[1], int(h * 0.7))).convert("RGB").point(lambda v: int(v * (1 - shade))).convert("RGBA")
        dark, light = band_extremes(band)   # the text band: the inner 40% of the height, after the CSS shade
        print(f"   {name}: shade {shade:.2f}, text band luminance {dark:.3f} .. {light:.3f}; white on the lightest {1.05 / (light + 0.05):.2f}:1; ink #1B2B2E on the darkest {(dark + 0.05) / 0.0725:.2f}:1")
    c = rgba(PIECES["stone-header"][0])
    total += save(scaled(c.crop((HEADER_CENTRE[0], 0, HEADER_CENTRE[1], c.height)), 176), "stone-header-centre.webp", 80)
    total += save(rgba("parts/section-arrow-down.png"), "section-arrow.webp", 100, lossless=True)
    # Panel border, compact 288 x 288: corners 72, edges 144 (a 72 sample mirrored), centre clear.
    b = rgba("panel/panel-border-9slice.png")
    W, H = b.size
    out = Image.new("RGBA", (288, 288), (0, 0, 0, 0))
    for pos, key in {(0, 0): "tl", (216, 0): "tr", (0, 216): "bl", (216, 216): "br"}.items():
        out.paste(Image.open(os.path.join(SRC, f"panel/panel-corner-{key}.png")).convert("RGBA"), pos)
    cx, cy = W // 2 - 36, H // 2 - 36
    flip_h, flip_v = Image.Transpose.FLIP_LEFT_RIGHT, Image.Transpose.FLIP_TOP_BOTTOM
    for (x0, y0, box, flip) in ((72, 0, (cx, 0, cx + 72, 72), flip_h), (72, 216, (cx, H - 72, cx + 72, H), flip_h),
                                (0, 72, (0, cy, 72, cy + 72), flip_v), (216, 72, (W - 72, cy, W, cy + 72), flip_v)):
        s = b.crop(box)
        out.paste(s, (x0, y0))
        out.paste(s.transpose(flip), (x0 + (72 if flip == flip_h else 0), y0 + (72 if flip == flip_v else 0)))
    total += save(out, "panel-border.webp", 82)
    fill = Image.open(os.path.join(SRC, "panel/panel-fill-tile.png")).convert("RGB")
    total += save(fill, "panel-fill.webp", 80)
    d, l = band_extremes(fill.convert("RGBA"))
    print(f"   panel fill: luminance {d:.3f} .. {l:.3f} (ink #1B2B2E on the darkest {(d + 0.05) / 0.0725:.2f}:1, link #1A3D8F {(d + 0.05) / 0.1125:.2f}:1)")
    print("total", total, "bytes")


if __name__ == "__main__":
    sys.exit(main())
