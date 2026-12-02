#!/usr/bin/env python3
"""Cuts the website's raster assets out of the owner's mockup (style-mockup-area-editor.png, 1024x1536). Nothing is drawn: every pixel is the mockup's.

    python3 MUD.Web/assets-src/slice.py             # writes MUD.Web/wwwroot/img/*.webp and assets-src/measured.json
    python3 MUD.Web/assets-src/slice.py --preview   # also writes assets-src/preview/*-mag.png and *-lt.png (3x; magenta / light grey behind the alpha)

Needs Pillow with WebP, and numpy. slices.json holds every crop rectangle (absolute pixels of the mockup), the cap widths and the matte settings.

Method, for every shape (bar, save bar, button, field, panel, frame):
  1. cut(): crop the rectangle, treat pixels darker than matte.dark as the shape's outline, close small gaps in it, flood-fill from the crop's border
     through everything that is not outline: that is the background around the shape. It becomes transparent (a 2px halo of light pixels next to
     the outline is removed too, so no grey fringe is left).
  2. The INTERIOR fill (teal of a bar, beige of a button, cream of a field) is knocked out as well, so CSS paints it from the theme colour variables
     plus a tileable texture overlay (tex-*.webp). The carved border, the brackets, the gems and the finials stay as the mockup's pixels.
  3. Nine-slice: the left cap is cut from the mockup; the right cap is its MIRROR (the mockup's two ends differ in noise only, mirroring makes the
     corners symmetrical); the stretchable middle is the average of the clean stretch of rail (the rails are uniform along their length). Buttons and
     fields keep all four real corners (their light comes from the top left; mirroring would turn the highlight around).
  4. Textures are luminance overlays: the deviation of a patch of the mockup from its own mean becomes white (lighter) or black (darker) pixels at an
     alpha, so the same texture rides on any theme colour. Tiles are made seamless by blending the tile with itself shifted by half.
All assets are at the mockup's native resolution, which is the 2x asset: they are shown at 0.38-0.56 css px per source px, i.e. 0.76-1.1 device px per
source px on a 2x phone (no upscaling anywhere; on a 1x screen the browser downsamples).
"""
import json, os, sys
import numpy as np
from collections import deque
from PIL import Image, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "wwwroot", "img")
PREVIEW = os.path.join(HERE, "preview")
R = json.load(open(os.path.join(HERE, "slices.json")))
SRC = Image.open(os.path.join(HERE, R["mockup"])).convert("RGB")
A = np.array(SRC).astype(int)
LUM = A.sum(axis=2) // 3
QUALITY = R["quality"]
MEASURED = {}


def dil(mask, n):
    if n <= 0:
        return mask
    im = Image.fromarray((mask * 255).astype(np.uint8))
    return np.array(im.filter(ImageFilter.MaxFilter(2 * n + 1))) > 0


def ero(mask, n):
    """Erosion that treats the outside of the array as empty (a shape flush with the crop's edge still loses depth there)."""
    p = np.pad(mask, n, constant_values=False)
    return (~dil(~p, n))[n:-n, n:-n]


def flood(free, seeds):
    h, w = free.shape
    seen = np.zeros_like(free)
    dq = deque()
    for (y, x) in seeds:
        if free[y, x] and not seen[y, x]:
            seen[y, x] = True
            dq.append((y, x))
    while dq:
        y, x = dq.popleft()
        for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            yy, xx = y + dy, x + dx
            if 0 <= yy < h and 0 <= xx < w and free[yy, xx] and not seen[yy, xx]:
                seen[yy, xx] = True
                dq.append((yy, xx))
    return seen


def lum_of(rgb):
    return rgb.astype(int).sum(axis=2) // 3


def cut(box, edges=("top", "bottom", "left", "right")):
    """RGBA crop of box with the background outside the shape's outline transparent. `edges` names the sides of the crop the flood may start from:
    a rail that runs out through a side of the crop must not be seeded from that side (its bright metal would be mistaken for background)."""
    m = R["matte"]
    x0, y0, x1, y1 = box
    lum = LUM[y0:y1, x0:x1]
    h, w = lum.shape
    wall = dil(lum < m["dark"], m["close"])
    seeds = []
    if "top" in edges: seeds += [(0, x) for x in range(w)]
    if "bottom" in edges: seeds += [(h - 1, x) for x in range(w)]
    if "left" in edges: seeds += [(y, 0) for y in range(h)]
    if "right" in edges: seeds += [(y, w - 1) for y in range(h)]
    seen = flood(~wall, seeds)
    ext = (dil(seen, m["close"] + m["halo"]) & (lum >= m["dark"])) | seen
    rgb = np.array(SRC.crop(box))
    return np.dstack([rgb, np.where(ext, 0, 255).astype(np.uint8)])


def knock_out(rgba, seed, kind, lum_min=0):
    """Make the interior fill transparent: flood from `seed` (row, col in the crop) through pixels that look like the fill."""
    rgb = rgba[..., :3].astype(int)
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    L = lum_of(rgb)
    if kind == "teal":
        fill = (b - r > 20) & (g - r > 12) & (L >= lum_min)
    else:   # warm or neutral light fill (button, field): bright and not the near-black outline
        fill = L >= lum_min
    fill &= rgba[..., 3] > 0
    inside = flood(fill, [seed])
    out = rgba.copy()
    out[..., 3] = np.where(inside, 0, out[..., 3])
    return out


def depth_ring(rgba, r, feather):
    """Keep the shape's outer band, r px deep (the outline, the bevel and the first pixels of the fill: the mockup's own pixels), fading out over `feather` px;
    everything deeper is transparent, so CSS paints the interior (theme colour plus texture) and the band melts into it."""
    cur = rgba[..., 3] > 0
    depth = np.full(cur.shape, 10 ** 6)
    i = 0
    while cur.any() and i < r + feather:
        nxt = ero(cur, 1)
        depth[cur & ~nxt] = i
        cur = nxt
        i += 1
    ramp = np.clip((r + feather - depth) / float(feather), 0, 1)
    out = rgba.copy()
    out[..., 3] = np.round(np.where(rgba[..., 3] > 0, 255 * ramp, 0)).astype(np.uint8)
    return out


def ring_only(rgba, r):
    """Keep only pixels within r px of the outside of the shape; everything deeper becomes transparent."""
    a = rgba[..., 3] > 0
    keep = ~ero(a, r)
    out = rgba.copy()
    out[..., 3] = np.where(keep, out[..., 3], 0)
    return out


def column_mean(rgba, x0, x1, soft=False):
    """For each row, the mean of the opaque pixels in columns x0:x1 (the rails are uniform along their length). Returns an (h, 4) strip."""
    sub = rgba[:, x0:x1].astype(float)
    a = (sub[..., 3] > 0).astype(float)
    rgb = (sub[..., :3] * a[..., None]).sum(axis=1) / np.maximum(a.sum(axis=1), 1)[:, None]
    al = sub[..., 3].mean(axis=1) if soft else np.where(a.mean(axis=1) > 0.5, 255, 0)
    return np.dstack([rgb[:, None, :], al[:, None, None]])[:, 0, :]


def row_mean(rgba, y0, y1, soft=False):
    sub = rgba[y0:y1].astype(float)
    a = (sub[..., 3] > 0).astype(float)
    rgb = (sub[..., :3] * a[..., None]).sum(axis=0) / np.maximum(a.sum(axis=0), 1)[:, None]
    al = sub[..., 3].mean(axis=0) if soft else np.where(a.mean(axis=0) > 0.5, 255, 0)
    return np.dstack([rgb[None, :, :], al[None, :, None]])[0]


def save(name, arr, note=""):
    im = Image.fromarray(arr.astype(np.uint8), "RGBA")
    p = os.path.join(OUT, name + ".webp")
    im.save(p, "WEBP", quality=QUALITY, method=6, alpha_quality=100)
    kb = os.path.getsize(p) / 1024
    MEASURED.setdefault("files", {})[name + ".webp"] = {"w": im.width, "h": im.height, "kb": round(kb, 1)}
    print("%-16s %4dx%-4d %6.1f KB  %s" % (name, im.width, im.height, kb, note))
    if "--preview" in sys.argv:
        os.makedirs(PREVIEW, exist_ok=True)
        for tag, bg in (("mag", (255, 0, 255)), ("lt", (200, 204, 204))):
            b = Image.new("RGBA", im.size, bg + (255,))
            b.alpha_composite(im)
            b.resize((im.width * 3, im.height * 3), Image.NEAREST).save(os.path.join(PREVIEW, name + "-" + tag + ".png"))


def assemble3(cap, mid, cap2):
    """Left cap | middle | right cap side by side (all the same height)."""
    return np.concatenate([cap, mid, cap2], axis=1)


def mirror(a):
    return a[:, ::-1].copy()


def vflip(a):
    return a[::-1].copy()


# ------------------------------------------------------------------ section bar
def rails_only(ko, x0, d):
    """Stretchable middle of a bar: the two rails (top rows and bottom rows) averaged along their length; everything between them is transparent
    (CSS paints the fill there). `ko` is the knocked-out crop: the first and last runs of opaque rows are the rails."""
    strip = column_mean(ko, d["mid_x"][0] - x0, d["mid_x"][1] - x0)
    opaque = strip[:, 3] > 0
    rows = np.where(opaque)[0]
    t = int(rows.min())
    while t < len(opaque) and opaque[t]:
        t += 1                                   # end of the first run: the top rail
    bt = int(rows.max())
    b = bt
    while b >= 0 and opaque[b]:
        b -= 1                                   # start of the last run: the bottom rail
    strip[t:b + 1, 3] = 0
    return np.repeat(strip[:, None, :], d["mid"], axis=1).astype(np.uint8), t, len(opaque) - 1 - b


def feather(cap, width):
    """The cap's own teal (inside the bracket pockets) fades out over its last `width` columns, so it melts into the CSS fill that continues under the middle."""
    rgb = cap[..., :3].astype(int)
    t = teal_px(rgb) & (cap[..., 3] > 0)
    n = cap.shape[1]
    ramp = np.clip((n - 1 - np.arange(n)) / float(width), 0, 1)
    out = cap.copy()
    out[..., 3] = np.where(t, np.round(cap[..., 3] * ramp[None, :]), cap[..., 3]).astype(np.uint8)
    return out


def teal_px(rgb):
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    return (b - r > 20) & (g - r > 12)


def make_bar():
    d = R["bar"]
    x0, y0, x1, y1 = d["box"]
    full = cut(d["box"])
    ys, xs = np.where(full[..., 3] > 0)
    left = int(xs.min())
    top = int(ys.min())
    bottom = int(ys.max()) + 1
    full = full[top:bottom]
    ko = knock_out(full, (full.shape[0] // 2, d["seed_x"] - x0), "teal", d["lum_min"])
    cap = full[:, left:left + d["cap"]].copy()        # the cap keeps the mockup's own teal: it fills the bracket pockets, outside the CSS fill's box
    mid, rt, rb = rails_only(ko, x0, d)
    cap = feather(cap, d["feather"])
    # between the rails the cap's last columns must be empty, or the fill's dark recess line shows as ticks where the cap meets the middle
    cap[rt + 1:cap.shape[0] - rb - 1, d["cap"] - 6:, 3] = 0
    out = assemble3(cap, mid, mirror(cap))
    # Squeeze: the mockup's bar is 103 px tall because its brackets are tall; a bar of 44-56 css px could only show them at half scale (rails 8 css px). The rows between the
    # upper and the lower bracket hold nothing but the plain vertical stretch of the bracket's edge, so `squeeze` removes them: the bar is shorter in source pixels and
    # every pixel that is left is the mockup's own, shown at 0.75 (rails 13 css px, brackets 48 css px wide) in a 56px bar.
    s0, s1 = d["squeeze"]
    out = np.delete(out, np.arange(s0, s1), axis=0)
    MEASURED["rails"] = {"top": rt, "bottom": rb}
    save("bar", out, "rail top %d bottom %d, height %d (squeezed rows %d-%d)" % (top, bottom, out.shape[0], s0, s1))
    MEASURED["bar"] = {"w": out.shape[1], "h": out.shape[0], "cap": d["cap"], "mid": d["mid"], "squeeze": [s0, s1]}
    return out


def make_quiet(bar):
    """The quiet bar: ONE rail of the same material. Its profile is the top rail of the bar (outer dark line, metal with the highlight, inner dark line),
    mitred at four corners with a small notch: the same stone, none of the brackets."""
    d = R["quiet"]
    r0, r1 = d["rows"]
    mid_x = bar.shape[1] // 2
    prof = bar[r0:r1, mid_x].copy()
    n = prof.shape[0]
    size = 2 * n + 8
    out = np.zeros((size, size, 4), np.uint8)
    for y in range(size):
        for x in range(size):
            k = min(x, y, size - 1 - x, size - 1 - y)
            if k < n:
                out[y, x] = prof[k]
    save("quiet", out, "rail %d px" % n)
    MEASURED["quiet"] = {"w": size, "h": size, "rail": n}


# ------------------------------------------------------------------ Save bar
def make_save():
    """Save bar, same recipe as the section bar: the finials keep the mockup's own teal (pointed tips: a CSS rectangle would show behind them), faded out
    over the last `feather` columns; the stretchable middle is the two rails only, the fill between them is painted by CSS (theme colour + teal texture)."""
    d = R["save"]
    x0, y0, x1, y1 = d["box"]
    full = cut(d["box"])
    ys, xs = np.where(full[..., 3] > 0)
    # stray specks (the mockup's own dust) sit left of the finial's tip: the cap starts at the first column with a real run of pixels, flush at the tip
    left = int(np.where((full[..., 3] > 0).sum(axis=0) >= d.get("tip_run", 6))[0].min())
    top = int(ys.min())
    bottom = int(ys.max()) + 1
    full = full[top:bottom]
    ko = knock_out(full, (full.shape[0] // 2, d["seed_x"] - x0), "teal", d["lum_min"])
    cap = full[:, left:left + d["cap"]].copy()
    mid, rt, rb = rails_only(ko, x0, d)
    cap = feather(cap, d["feather"])
    cap[rt + 1:cap.shape[0] - rb - 1, d["cap"] - 6:, 3] = 0
    out = assemble3(cap, mid, mirror(cap))
    save("save", out, "height %d" % out.shape[0])
    MEASURED["save"] = {"w": out.shape[1], "h": out.shape[0], "cap": d["cap"], "mid": d["mid"]}


def redden(webp_name, out_name):
    """Danger variant: hue-rotate the teal of an asset to the palette red (silver metal has no saturation and stays)."""
    im = Image.open(os.path.join(OUT, webp_name + ".webp")).convert("RGBA")
    hsv = np.array(im.convert("RGB").convert("HSV")).astype(int)
    hue = hsv[..., 0]
    teal = (hue > 105) & (hue < 150) & (hsv[..., 1] > 60)
    hsv[..., 0] = np.where(teal, (hue + 112) % 256, hue)
    rgb = np.array(Image.fromarray(hsv.astype(np.uint8), "HSV").convert("RGB"))
    out = np.dstack([rgb, np.array(im)[..., 3]])
    save(out_name, out, "teal hue-rotated to red")


# ------------------------------------------------------------------ button and field: four real corners
def make_framed(name):
    d = R[name]
    x0, y0, x1, y1 = d["box"]
    full = cut(d["box"])
    ys, xs = np.where(full[..., 3] > 0)
    L, T, Rr, B = int(xs.min()), int(ys.min()), int(xs.max()) + 1, int(ys.max()) + 1
    if "bottom" in d:
        B = d["bottom"] - y0
        full[B:, :, 3] = 0
    shape = full[T:B, L:Rr]
    shape = depth_ring(shape, d["ring"], d["feather"])
    h, w = shape.shape[:2]
    c, m = d["corner"], d["mid"]
    out = np.zeros((2 * c + m, 2 * c + m, 4), np.uint8)
    out[:c, :c] = shape[:c, :c]
    out[:c, c + m:] = shape[:c, w - c:]
    out[c + m:, :c] = shape[h - c:, :c]
    out[c + m:, c + m:] = shape[h - c:, w - c:]
    mx0, mx1 = d["mid_x"][0] - x0 - L, d["mid_x"][1] - x0 - L
    my0, my1 = d["mid_y"][0] - y0 - T, d["mid_y"][1] - y0 - T
    out[:c, c:c + m] = row_mean(shape[:c], 0, c)[mx0:mx0 + 1].repeat(m, 0)[:, :] if False else 0
    top_rows = np.stack([column_mean(shape[:c], mx0, mx1, True)] * m, axis=1)           # (c, m, 4)
    bot_rows = np.stack([column_mean(shape[h - c:], mx0, mx1, True)] * m, axis=1)
    out[:c, c:c + m] = top_rows
    out[c + m:, c:c + m] = bot_rows
    left_cols = np.stack([row_mean(shape[my0:my1], 0, my1 - my0, True)[:c]] * m, axis=0)  # (m, c, 4)
    right_cols = np.stack([row_mean(shape[my0:my1], 0, my1 - my0, True)[w - c:]] * m, axis=0)
    out[c:c + m, :c] = left_cols
    out[c:c + m, c + m:] = right_cols
    save(name, out, "corner %d, ring %d" % (c, d["ring"]))
    MEASURED[name] = {"w": out.shape[1], "h": out.shape[0], "corner": c, "mid": m, "src_w": w, "src_h": h}


# ------------------------------------------------------------------ panel: rails of an open section and its two bottom brackets
def make_panel():
    """The open section's body border: side rails, the bottom rail and a bracket corner at each bottom corner (nine-slice: top row of slices is only rail)."""
    d = R["panel"]
    corner = cut(d["corner_box"], ("left", "bottom", "right"))
    ys, xs = np.where(corner[..., 3] > 0)
    corner = corner[:, int(xs.min()):int(xs.min()) + d["cap"]]
    ys = np.where(corner[..., 3].sum(axis=1) > 0)[0]
    corner = corner[:int(ys.max()) + 1]
    sb = d["side_box"]
    side = cut(sb, ("left", "right"))
    sx = np.where(side[..., 3].sum(axis=0) > 0)[0]
    side = side[:, int(sx.min()):int(sx.min()) + d["cap"]]
    rail = row_mean(side, 0, side.shape[0])[None, :, :]
    bot = cut(d["bottom_box"], ("top", "bottom"))
    brow = column_mean(bot, 0, bot.shape[1])
    ch = corner.shape[0]
    side_rows = d["side"]
    h = d["top"] + side_rows + ch
    out = np.zeros((h, 2 * d["cap"] + d["mid"], 4), np.uint8)
    out[:d["top"] + side_rows, :d["cap"]] = np.repeat(rail, d["top"] + side_rows, axis=0)
    out[d["top"] + side_rows:, :d["cap"]] = corner
    # bottom middle: the bottom rail's rows, bottom-aligned with the corner
    rows = brow[np.where(brow[:, 3] > 0)[0]]
    edge = np.where(corner[:, -1, 3] > 0)[0]            # where the bracket's rail leaves the corner: the bottom rail continues from here
    top_row = d["top"] + side_rows + int(edge.max()) + 1 - len(rows)
    out[top_row:top_row + len(rows), d["cap"]:d["cap"] + d["mid"]] = rows[:, None, :]
    out[:, d["cap"] + d["mid"]:] = mirror(out[:, :d["cap"]])
    save("panel", out, "rail+corner %dx%d" % (d["cap"], h))
    MEASURED["panel"] = {"w": out.shape[1], "h": out.shape[0], "cap": d["cap"], "top": d["top"], "mid": d["mid"]}


# ------------------------------------------------------------------ the mockup's chevrons
def make_chevron(name):
    d = R[name]
    x0, y0, x1, y1 = d["box"]
    rgb = np.array(SRC.crop(d["box"]))
    lum = lum_of(rgb)
    # the chevron is the bright cream shape; everything else (teal) is knocked out
    mask = lum > d["lum"]
    mask = dil(mask, 1) & (lum > d["lum"] - 30)
    ys, xs = np.where(mask)
    out = np.dstack([rgb, (mask * 255).astype(np.uint8)])[ys.min() - 2:ys.max() + 3, xs.min() - 2:xs.max() + 3]
    # dark outline kept: a 2px dark ring around the shape
    save(name, out)


# ------------------------------------------------------------------ tileable luminance-overlay textures
def seamless(rgb):
    h, w = rgb.shape[:2]
    s = np.roll(np.roll(rgb, h // 2, 0), w // 2, 1)
    wy = np.sin(np.pi * (np.arange(h) + 0.5) / h) ** 2
    wx = np.sin(np.pi * (np.arange(w) + 0.5) / w) ** 2
    wgt = (wy[:, None] * wx[None, :])[..., None]
    return rgb * wgt + s * (1 - wgt)


def blur(a, r):
    """Gaussian low-pass of a float plane, wrapping at the edges (the tile repeats)."""
    h, w = a.shape
    fy = np.fft.fftfreq(h)[:, None]
    fx = np.fft.fftfreq(w)[None, :]
    g = np.exp(-2 * (np.pi * r) ** 2 * (fx ** 2 + fy ** 2))
    return np.real(np.fft.ifft2(np.fft.fft2(a) * g))


def make_texture(name):
    d = R["textures"][name]
    x0, y0, x1, y1 = d["box"]
    t = seamless(A[y0:y1, x0:x1].astype(float))
    # the overlay carries the patch's deviation from its smoothed mean: fine detail and veins, not the colour
    base = blur(t.mean(axis=2), d["lowpass"])
    dev = t.mean(axis=2) - base
    sd = dev.std()
    z = np.clip(dev / (d["sigma"] * sd), -1, 1)
    white = np.clip(z, 0, 1) * d["white"]
    black = np.clip(-z, 0, 1) * d["black"]
    is_white = white >= black
    rgbo = np.where(is_white[..., None], np.array(d["tint"]), np.array([0, 0, 0]))
    al = np.where(is_white, white, black)
    out = np.dstack([rgbo, np.round(al * 255)]).astype(np.uint8)
    save(name, out, "alpha max white %.2f black %.2f" % (white.max(), black.max()))
    MEASURED.setdefault("textures", {})[name] = {"w": out.shape[1], "h": out.shape[0], "white_max": round(float(white.max()), 3), "black_max": round(float(black.max()), 3), "white_mean": round(float(white.mean()), 3)}


# ------------------------------------------------------------------ header band, lobe, page frame and the chevron holder (restyle correction 3, round 2)
def smooth(x, lo, hi):
    """0 at or below lo, 1 at or above hi, linear between (used for alpha ramps)."""
    return np.clip((x - lo) / float(hi - lo), 0, 1)


def make_header():
    """The header band as a nine-slice (slice 50 / 48 / 50 / 48 source px). The mockup's own left end is cut `cap` px wide (the carved corner chunks and the rim of the
    oval that holds the menu button; it stops before the menu icon), the right end is its MIRROR (the mockup's right end carries the user name), and the stretchable middle is
    the average of a clean stretch of band. Only the top and bottom rails of the middle are kept; the stone between the rails is transparent so CSS paints it (theme stone
    colour + stone texture), and the cap's own stone fades out over its last `feather` columns to melt into it."""
    d = R["header"]
    h, cap, mid, top, bot = d["h"], d["cap"], d["mid"], d["top"], d["bot"]
    rgb = A[0:h, :, :].astype(float)
    cols = np.arange(cap)
    rows = np.arange(h)
    between = ((rows >= top) & (rows < h - bot))[:, None]
    fade = smooth(cap - 1 - cols, 0, d["feather"])[None, :]
    left_alpha = np.where(between, fade, 1.0) * 255
    left = np.dstack([rgb[:, :cap], left_alpha])
    x0, x1 = d["mid_x"]
    strip = rgb[:, x0:x1].mean(axis=1)                                   # rows are uniform along the rails
    alpha = np.where(rows < top, 1.0, np.where(rows >= h - bot, smooth(rows, h - bot, h - bot + d["rail_bot"]), 0.0))
    mid_img = np.repeat(np.dstack([strip[:, None, :], (alpha * 255)[:, None, None]]), mid, axis=1)
    out = np.concatenate([left, mid_img, mirror(left)], axis=1)
    save("header", out, "cap %d, rails %d / %d" % (cap, top, bot))
    MEASURED["header"] = {"w": out.shape[1], "h": out.shape[0], "cap": cap, "top": top, "bot": bot, "mid": mid}


def make_lobe():
    """The pointed lobe under the logo: the mockup's own pixels from inside the header's bottom rail down to the tip. Parchment around the V is removed (the same outline
    flood as the bars, seeded from the bottom of the crop only: the rail is sealed by its own dark outline)."""
    d = R["lobe"]
    full = cut(d["box"], ("bottom",))
    ys, xs = np.where(full[..., 3] > 0)
    out = full[:int(ys.max()) + 1, :]
    save("lobe", out, "pointed lobe")
    MEASURED["lobe"] = {"w": out.shape[1], "h": out.shape[0], "rail_rows": d["rail_rows"]}


def make_frame():
    """The page frame under the header: ONE mitred rail cut from the mockup's own left strip (x 0-11: the dark carved edge with its light chisel line), enlarged `grow` x
    (Lanczos; the mockup's strip is only 9-12 px), keyed so the parchment next to it is transparent. The same profile runs along all four edges (the mockup's right and
    bottom strips are the same stone). Nine-slice image (2e + m) square; border-image-slice e. The scrollwork corners are a separate overlay: frame-corner.webp."""
    d = R["frame"]
    e, m = d["edge"], d["mid"]
    x0, x1 = d["left_x"]
    y0, y1 = d["left_y"]
    strip = A[y0:y1, x0:x1].astype(float).mean(axis=0)                    # (src_w, 3)
    lum = strip.sum(axis=1) / 3.0
    alpha = smooth(d["light"] - lum, 0, d["soft"])
    prof = np.dstack([strip[None], (alpha * 255)[None, :, None]])[0]      # (src_w, 4)
    im = Image.fromarray(prof[None].astype(np.uint8), "RGBA").resize((e, 1), Image.LANCZOS)
    prof = np.array(im)[0].astype(np.uint8)                               # (e, 4), outer edge first
    size = 2 * e + m
    out = np.zeros((size, size, 4), np.uint8)
    for y in range(size):
        for x in range(size):
            k = min(x, y, size - 1 - x, size - 1 - y)
            if k < e:
                out[y, x] = prof[k]
    save("frame", out, "rail %d px (source %d px, grown %.1fx)" % (e, x1 - x0, e / float(x1 - x0)))
    MEASURED["frame"] = {"w": size, "h": size, "edge": e, "mid": m}


def make_frame_corner():
    """The page frame's corner: the mockup's own bottom-left corner (carved stone, the stud, the first curl of scrollwork) at native size, keyed like the strip so the parchment
    is transparent. CSS mirrors it to the other three corners (the mockup's four differ in noise only)."""
    d = R["frame_corner"]
    x0, y0, x1, y1 = d["box"]
    rgb = A[y0:y1, x0:x1].astype(float)
    lum = rgb.sum(axis=2) / 3.0
    alpha = smooth(d["light"] - lum, 0, d["soft"])
    out = np.dstack([rgb, alpha * 255]).astype(np.uint8)
    save("frame-corner", out, "bottom-left corner %dx%d" % (out.shape[1], out.shape[0]))
    MEASURED["frame-corner"] = {"w": out.shape[1], "h": out.shape[0]}


def make_holder(bar):
    """The chevron holder: a diamond whose rim is the bar's own rail (the mockup's top-rail rows: outer dark line, metal with the highlight, inner dark line) wrapped round
    the diamond, around a recess that is the bar's teal seen through a dark veil (so the texture still shows). The mockup shows the chevron loose on the teal, it has no holder,
    so this one is built from the mockup's rail pixels; the cream chevron stays live in CSS on top of it."""
    d = R["holder"]
    r0, r1 = R["quiet"]["rows"]
    prof = bar[r0:r1, bar.shape[1] // 2].astype(float)
    n = len(prof)
    size, ss = d["size"], 4
    big = size * ss
    yy, xx = np.mgrid[0:big, 0:big]
    c = (big - 1) / 2.0
    dist = (big / 2.0 - 1) - (np.abs(xx - c) + np.abs(yy - c))           # L1 distance to the diamond's edge (supersampled px)
    depth = dist / np.sqrt(2) / ss                                       # px along the normal, from the edge in
    inside = dist >= 0
    idx = np.clip((depth / d["rail"] * n).astype(int), 0, n - 1)
    rim = prof[idx][..., :3]
    in_rim = (depth < d["rail"])[..., None]
    veil = np.array([4.0, 18.0, 22.0])
    rgb = np.where(in_rim, rim, veil[None, None, :])
    alpha = np.where(inside, np.where(in_rim[..., 0], 255.0, d["veil"] * 255), 0.0)
    big_img = Image.fromarray(np.dstack([rgb, alpha]).astype(np.uint8), "RGBA")
    out = np.array(big_img.resize((size, size), Image.LANCZOS))
    save("holder", out, "diamond %d, rail %d px" % (size, d["rail"]))
    MEASURED["holder"] = {"w": size, "h": size}


def fill_stats():
    """Lightest-point numbers for the contrast tests: the mean and the 99.9th percentile luminance colour of the mockup's own fills."""
    out = {}
    for k, box in R["fill_stats"].items():
        x0, y0, x1, y1 = box
        p = A[y0:y1, x0:x1].reshape(-1, 3)
        L = p.sum(axis=1)
        idx = np.argsort(L)[int(len(L) * 0.999)]
        out[k] = {"mean": [round(float(v), 1) for v in p.mean(axis=0)], "p999": [int(v) for v in p[idx]]}
    MEASURED["fills"] = out


def main():
    os.makedirs(OUT, exist_ok=True)
    bar = make_bar()
    make_quiet(bar)
    make_save()
    redden("bar", "bar-red")
    make_framed("btn")
    make_framed("field")
    make_panel()
    make_chevron("chevron-closed")
    make_chevron("chevron-open")
    make_header()
    make_lobe()
    make_frame()
    make_frame_corner()
    make_holder(bar)
    for n in R["textures"]:
        make_texture(n)
    fill_stats()
    json.dump(MEASURED, open(os.path.join(HERE, "measured.json"), "w"), indent=1)
    print("total KB: %.1f" % sum(v["kb"] for v in MEASURED["files"].values()))


if __name__ == "__main__":
    main()
