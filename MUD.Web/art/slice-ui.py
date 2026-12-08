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
Panel parchment: the corner art carries a darker, greyer parchment square than the Panel fill (measured (147,141,128) against (215,205,191)), so the
  parchment is knocked out of the border sprite (knock_out_parchment): the Panel fill shows through the corners and the edges, one colour.
Shade: none. Nothing is darkened, in the CSS or in the files: the middle shows the artwork as cut, the same as the caps.
Stone header centre: only the two silver spikes and their trim are kept (header_centre_spikes); the stone around them is transparent so the middle shows through.
Section arrow: points DOWN, converted losslessly; CSS rotates it.
Section plus: drawn here (section_plus), not cut from the sheet: a plus in the Section arrow's colours (cream face, brown lower bevel, black outline, soft shadow below),
  52 x 52 lossless, drawn by the CSS at 26 x 26 like the arrow.
Stone tile (tex-stone.webp, 512 x 768, the drawer's stone): there is NO source texture on the sheet; it is generated here from seeded noise (SEED) that is PERIODIC by
  construction (filtered in the Fourier domain, so the right edge continues into the left edge and the bottom into the top: no seam, no cross-fade needed) plus three short
  cracks drawn with wrap-around. It is an overlay: white (200,222,232) and black, each at an alpha capped at STONE_WHITE_MAX / STONE_BLACK_MAX, softer than the 170 x 116 tile it
  replaces (white 18%, black 45%). The script prints the measured maxima, the seam check and the lightest colour (--mud-stone-fleck).
"""
import os
import sys
from collections import deque

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter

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
# The two spikes inside HEADER_CENTRE, as polygons in SOURCE pixels of the cutout (x, y): the silver diamond with its trim and the dark under-shadow. Everything outside
# them (the stone, and the rail pieces that the middle carries as well) is made transparent, with FEATHER source px of soft edge, so the middle shows through.
SPIKE_POLYGONS = (
    ((573, 16), (610, 0), (651, 16), (613, 47), (608, 47)),        # top spike (tip pointing down): rail join, diamond and under-shadow
    ((579, 178), (611, 149), (643, 178), (614, 204), (608, 204)),  # bottom spike (tip pointing up)
)
FEATHER = 1.6
# Parchment knock-out of the Panel border: a pixel is parchment when it is warm (red well above blue) and light after a small blur, and is reached from the transparent
# side without crossing metal (flood fill); the knocked-out edge is feathered and its halo is removed by eroding the opaque edge by one pixel.
PARCHMENT_WARM, PARCHMENT_LIGHT, PARCHMENT_BLUR = 9, 95, 1.2
STONE_SIZE = (512, 768)
SEED = 20261208
STONE_WHITE, STONE_BLACK = (200, 222, 232), (0, 0, 0)
STONE_WHITE_MAX, STONE_BLACK_MAX = 0.07, 0.16
# (x, y, dx per step, dy per step, steps): three short hairline cracks, each a gently wandering line; drawn with wrap-around so the tile stays seamless
CRACKS = ((90, 150, 0.35, 1.0, 120), (330, 430, -0.3, 1.0, 150), (180, 640, 0.5, 1.0, 90))
CRACK_DARK, CRACK_LIGHT = 0.20, 0.04   # alpha of the dark line and of the faint chisel edge beside it


def rgba(rel):
    return Image.open(os.path.join(SRC, rel)).convert("RGBA")


def scaled(im, height):
    # the width is rounded to an even number of pixels so the piece is a whole number of CSS pixels at half size
    return im.resize((max(2, 2 * round(im.width * height / im.height / 2)), height), Image.Resampling.LANCZOS)


def save(im, name, quality, lossless=False, alpha_quality=100):
    path = os.path.join(OUT, name)
    im.save(path, "WEBP", quality=quality, method=6, lossless=lossless, alpha_quality=alpha_quality)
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


def header_centre_spikes(c, height):
    """The Stone header centre piece with only the spikes kept: stone and rails transparent, feathered edge."""
    w = HEADER_CENTRE[1] - HEADER_CENTRE[0]
    crop = c.crop((HEADER_CENTRE[0], 0, HEADER_CENTRE[1], c.height))
    mask = Image.new("L", (w * 4, c.height * 4), 0)
    d = ImageDraw.Draw(mask)
    for poly in SPIKE_POLYGONS:
        d.polygon([((x - HEADER_CENTRE[0]) * 4, y * 4) for x, y in poly], fill=255)
    mask = mask.filter(ImageFilter.GaussianBlur(FEATHER * 4 / 2)).resize(crop.size, Image.Resampling.LANCZOS)
    alpha = ImageChops.multiply(crop.getchannel("A"), mask)
    crop.putalpha(alpha)
    return scaled(crop, height)


def knock_out_parchment(im):
    """Make the parchment inside the Panel border transparent (the Panel fill shows there instead), keeping the metal and the ornament."""
    a = np.array(im).astype(float)
    bl = np.array(im.filter(ImageFilter.GaussianBlur(PARCHMENT_BLUR))).astype(float)
    cand = ((bl[..., 0] - bl[..., 2]) >= PARCHMENT_WARM) & (bl[..., :3].mean(-1) > PARCHMENT_LIGHT)
    h, w = cand.shape
    seen = np.zeros_like(cand)
    q = deque()
    for y in range(h):
        for x in range(w):
            if a[y, x, 3] < 10:
                seen[y, x] = True
                q.append((y, x))
    while q:
        y, x = q.popleft()
        for yy, xx in ((y + 1, x), (y - 1, x), (y, x + 1), (y, x - 1)):
            if 0 <= yy < h and 0 <= xx < w and not seen[yy, xx] and cand[yy, xx]:
                seen[yy, xx] = True
                q.append((yy, xx))
    parch = Image.fromarray((seen * 255).astype("uint8"), "L")
    parch = parch.filter(ImageFilter.MaxFilter(3))                       # grow one pixel: swallows the light halo along the metal
    keep = ImageChops.invert(parch.filter(ImageFilter.GaussianBlur(0.8)))   # feathered edge against the metal
    out = im.copy()
    out.putalpha(ImageChops.multiply(im.getchannel("A"), keep))
    return out


def periodic_noise(rng, size, sigma):
    """Gaussian-smoothed white noise on a torus (filtered in the Fourier domain): it tiles seamlessly in both directions. Scaled to a standard deviation of 1."""
    w, h = size
    fx = np.fft.fftfreq(w)[None, :]
    fy = np.fft.fftfreq(h)[:, None]
    spectrum = np.exp(-2 * (np.pi * sigma) ** 2 * (fx ** 2 + fy ** 2))
    field = np.fft.ifft2(np.fft.fft2(rng.standard_normal((h, w))) * spectrum).real
    return field / field.std()


def stone_tile():
    """The drawer's stone as a seamless RGBA overlay (see the docstring): soft mottle in three scales, three short cracks."""
    w, h = STONE_SIZE
    rng = np.random.default_rng(SEED)
    v = 0.35 * periodic_noise(rng, STONE_SIZE, 2.5) + 0.8 * periodic_noise(rng, STONE_SIZE, 7) + 0.9 * periodic_noise(rng, STONE_SIZE, 26)   # the page's 160 px grain adds the fine flecks
    v /= v.std()
    white = np.minimum(np.clip(v, 0, None) / np.percentile(v, 99.9) * STONE_WHITE_MAX, STONE_WHITE_MAX)
    black = np.minimum(np.clip(-v, 0, None) / -np.percentile(v, 0.1) * STONE_BLACK_MAX, STONE_BLACK_MAX)
    # cracks: a dark line and a faint light edge one pixel beside it, drawn 4x, wrapped by drawing the nine shifted copies, then reduced
    dark = Image.new("L", (w * 4, h * 4), 0)
    light = Image.new("L", (w * 4, h * 4), 0)
    for x, y, dx, dy, steps in CRACKS:
        pts = [(x + dx * i + 6 * np.sin(i / 17.0), y + dy * i) for i in range(steps)]
        for ox in (-w, 0, w):
            for oy in (-h, 0, h):
                line = [((px + ox) * 4, (py + oy) * 4) for px, py in pts]
                ImageDraw.Draw(dark).line(line, fill=255, width=5)
                ImageDraw.Draw(light).line([(a + 4, b) for a, b in line], fill=255, width=3)
    dark = np.array(dark.filter(ImageFilter.GaussianBlur(2)).resize((w, h), Image.Resampling.LANCZOS)) / 255.0
    light = np.array(light.filter(ImageFilter.GaussianBlur(2)).resize((w, h), Image.Resampling.LANCZOS)) / 255.0
    black = np.maximum(black, dark * CRACK_DARK)
    white = np.where(dark > 0.2, 0, np.maximum(white, light * CRACK_LIGHT))
    is_white = white > black
    out = np.zeros((h, w, 4))
    out[..., :3] = np.where(is_white[..., None], STONE_WHITE, STONE_BLACK)
    out[..., 3] = np.where(is_white, white, black) * 255
    return Image.fromarray(np.round(out).astype("uint8"), "RGBA")


def seam_report(im):
    """Signed alpha (white positive, black negative): the jump across the wrap-around edge against the ordinary jump between neighbouring columns / rows."""
    a = np.array(im).astype(float)
    signed = np.where(a[..., 0] > 100, 1, -1) * a[..., 3]
    print(f"   stone tile seam (mean abs step, alpha 0-255): wrap x {np.abs(signed[:, 0] - signed[:, -1]).mean():.2f} vs inner {np.abs(np.diff(signed, axis=1)).mean():.2f}; "
          f"wrap y {np.abs(signed[0, :] - signed[-1, :]).mean():.2f} vs inner {np.abs(np.diff(signed, axis=0)).mean():.2f}")


def section_plus():
    """A plus in the Section arrow's look, 52 x 52: cream face shading to tan, brown lower bevel, black outline (3 px), soft shadow below. Drawn at 4x and reduced."""
    n, k = 52, 4
    arm, half = 12, 19
    c = n * k // 2
    shape = Image.new("L", (n * k, n * k), 0)
    d = ImageDraw.Draw(shape)
    d.rectangle((c - half * k, c - arm * k // 2, c + half * k, c + arm * k // 2), fill=255)
    d.rectangle((c - arm * k // 2, c - half * k, c + arm * k // 2, c + half * k), fill=255)
    shape = ImageChops.offset(shape, 0, -2 * k)
    shape = shape.filter(ImageFilter.GaussianBlur(k * 0.6)).point(lambda p: 255 if p > 127 else 0)   # soften the corners a little
    s = np.array(shape) > 127
    f = np.array(shape.filter(ImageFilter.MinFilter(2 * 3 * k + 1))) > 127   # the face: the outline is 3 px wide
    h, w = s.shape
    down = np.zeros_like(f)
    down[: h - 4 * k] = f[4 * k:]
    bevel = f & ~down                 # the face pixels with no face 4 px below them: the darker lower edge
    up = np.zeros_like(f)
    up[k:] = f[:-k]
    top = f & ~up                     # the first pixel row of the face: the highlight
    ys = np.arange(h)[:, None] * np.ones((1, w))
    t = np.clip((ys - ys[f].min()) / (ys[f].max() - ys[f].min()), 0, 1)
    colour = np.stack([255 - 40 * t, 251 - 52 * t, 230 - 70 * t], -1)
    colour[bevel] = (150, 126, 76)
    colour[top] = (255, 255, 241)
    ink = np.zeros((h, w, 4))
    ink[s & ~f] = (8, 8, 6, 255)
    ink[f, :3] = colour[f]
    ink[f, 3] = 255
    shadow = np.array(ImageChops.offset(Image.fromarray((s * 255).astype("uint8"), "L"), 0, 2 * k).filter(ImageFilter.GaussianBlur(1.5 * k))) / 255.0 * 0.6
    a = ink[..., 3] / 255
    total = a + shadow * (1 - a)
    res = np.zeros((h, w, 4))
    res[..., :3] = ink[..., :3] * (a / np.maximum(total, 1e-6))[..., None]
    res[..., 3] = total * 255
    return Image.fromarray(np.clip(np.round(res), 0, 255).astype("uint8"), "RGBA").resize((n, n), Image.Resampling.LANCZOS)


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
        band = im.crop((mid[0], int(h * 0.3), mid[1], int(h * 0.7))).convert("RGB").convert("RGBA")
        dark, light = band_extremes(band)   # the text band: the inner 40% of the height
        print(f"   {name}: text band luminance {dark:.3f} .. {light:.3f}; white on the lightest {1.05 / (light + 0.05):.2f}:1; ink #1B2B2E on the darkest {(dark + 0.05) / 0.0725:.2f}:1")
    c = rgba(PIECES["stone-header"][0])
    total += save(header_centre_spikes(c, 176), "stone-header-centre.webp", 80)
    total += save(rgba("parts/section-arrow-down.png"), "section-arrow.webp", 100, lossless=True)
    total += save(section_plus(), "section-plus.webp", 100, lossless=True)
    total += save(stone_tile(), "tex-stone.webp", 70, alpha_quality=25)
    stone = Image.open(os.path.join(OUT, "tex-stone.webp")).convert("RGBA")   # measured on the decoded file
    seam_report(stone)
    st = np.array(stone).astype(float)
    is_w = st[..., 0] > 100
    print(f"   stone tile: white max {st[..., 3][is_w].max() / 255:.3f}, black max {st[..., 3][~is_w].max() / 255:.3f}, white mean {(st[..., 3] * is_w).mean() / 255:.4f}")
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
    out = knock_out_parchment(out)
    total += save(out, "panel-border.webp", 82)
    fill = Image.open(os.path.join(SRC, "panel/panel-fill-tile.png")).convert("RGB")
    total += save(fill, "panel-fill.webp", 80)
    d, l = band_extremes(fill.convert("RGBA"))
    print(f"   panel fill: luminance {d:.3f} .. {l:.3f} (ink #1B2B2E on the darkest {(d + 0.05) / 0.0725:.2f}:1, link #1A3D8F {(d + 0.05) / 0.1125:.2f}:1)")
    print("total", total, "bytes")


if __name__ == "__main__":
    sys.exit(main())
