#!/usr/bin/env python3
"""Generate the hand-drawn clipsheet VFX sprite sheets from clipsheet.png.

Reads black-on-white hand-drawn clip elements from clipsheet.png, inverts them to
crisp white-on-transparent straight-alpha sprites, and composes all 15 combat
VFX 4-frame animations in Aseprite JSON array format (matching Drawing/SpriteSheet.cs).

Usage:
    python3 scripts/build-clipsheet-vfx.py [path/to/clipsheet.png] [--preview out.png]

Pure Python stdlib (zlib + struct + math) — no Pillow required.
"""
import argparse
import json
import math
import os
import struct
import sys
import zlib


# ---------------------------------------------------------------------------
# Minimal PNG read/write (pure stdlib, 8-bit RGB/RGBA)
# ---------------------------------------------------------------------------

def read_png(path):
    d = open(path, "rb").read()
    if d[:8] != b"\x89PNG\r\n\x1a\n":
        sys.exit(f"{path}: not a PNG")
    i, idat = 8, b""
    w = h = bpp = 0
    while i < len(d):
        (n,) = struct.unpack(">I", d[i : i + 4])
        t = d[i + 4 : i + 8]
        c = d[i + 8 : i + 8 + n]
        i += 12 + n
        if t == b"IHDR":
            w, h, bd, ct, _, _, il = struct.unpack(">IIBBBBB", c)
            if bd != 8 or ct not in (2, 6) or il != 0:
                sys.exit(f"{path}: need 8-bit RGB/RGBA non-interlaced")
            bpp = 4 if ct == 6 else 3
        elif t == b"IDAT":
            idat += c
    raw = zlib.decompress(idat)
    stride, p, prev, out = w * bpp, 0, bytearray(w * bpp), bytearray()
    for _ in range(h):
        f = raw[p]
        line = bytearray(raw[p + 1 : p + 1 + stride])
        p += 1 + stride
        if f == 1:
            for x in range(bpp, stride):
                line[x] = (line[x] + line[x - bpp]) & 255
        elif f == 2:
            for x in range(stride):
                line[x] = (line[x] + prev[x]) & 255
        elif f == 3:
            for x in range(stride):
                a = line[x - bpp] if x >= bpp else 0
                line[x] = (line[x] + ((a + prev[x]) >> 1)) & 255
        elif f == 4:
            for x in range(stride):
                a = line[x - bpp] if x >= bpp else 0
                b = prev[x]
                c = prev[x - bpp] if x >= bpp else 0
                pa, pb, pc = abs(b - c), abs(a - c), abs(a + b - 2 * c)
                line[x] = (line[x] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        out += line if bpp == 4 else b"".join(bytes(line[k : k + 3]) + b"\xff" for k in range(0, stride, 3))
        prev = line
    return w, h, out


def write_png(path, w, h, rgba):
    raw = bytearray()
    stride = w * 4
    for y in range(h):
        raw.append(0)
        raw += rgba[y * stride : (y + 1) * stride]

    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    with open(path, "wb") as f:
        f.write(
            b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", ihdr)
            + chunk(b"IDAT", zlib.compress(bytes(raw), 6))
            + chunk(b"IEND", b"")
        )


# ---------------------------------------------------------------------------
# Alpha-mask image representation (pure white ink, single-channel alpha 0..255)
# ---------------------------------------------------------------------------

class Mask:
    __slots__ = ("w", "h", "a")

    def __init__(self, w, h, a=None):
        self.w = w
        self.h = h
        self.a = bytearray(w * h) if a is None else a

    def copy(self):
        return Mask(self.w, self.h, bytearray(self.a))

    def bbox(self, thresh=8):
        w, h, a = self.w, self.h, self.a
        minx, miny, maxx, maxy = w, h, -1, -1
        for y in range(h):
            row = y * w
            for x in range(w):
                if a[row + x] >= thresh:
                    if x < minx: minx = x
                    if x > maxx: maxx = x
                    if y < miny: miny = y
                    if y > maxy: maxy = y
        if maxx < minx:
            return None
        return (minx, miny, maxx + 1, maxy + 1)

    def crop(self, x0, y0, x1, y1):
        nw, nh = x1 - x0, y1 - y0
        out = bytearray(nw * nh)
        w, a = self.w, self.a
        for y in range(nh):
            s = (y0 + y) * w + x0
            d = y * nw
            out[d : d + nw] = a[s : s + nw]
        return Mask(nw, nh, out)

    def downsample2(self):
        nw, nh = max(1, self.w // 2), max(1, self.h // 2)
        out = bytearray(nw * nh)
        w, a = self.w, self.a
        for y in range(nh):
            r0 = (y * 2) * w
            r1 = min(self.h - 1, y * 2 + 1) * w
            d = y * nw
            for x in range(nw):
                x0 = x * 2
                x1 = min(w - 1, x0 + 1)
                out[d + x] = (a[r0 + x0] + a[r0 + x1] + a[r1 + x0] + a[r1 + x1] + 2) >> 2
        return Mask(nw, nh, out)

    def composite(
        self,
        src,
        cx,
        cy,
        sx=1.0,
        sy=1.0,
        rot_deg=0.0,
        flip_x=False,
        flip_y=False,
        opacity=1.0,
        anchor=(0.5, 0.5),
    ):
        """Draw `src` onto `self` with bilinear filtering.

        `anchor` is normalized (ax, ay) in [0, 1] on `src` placed at `(cx, cy)` on `self`.
        Transform order: center at anchor -> flip -> scale -> rotate -> translate to (cx, cy).
        """
        sw, sh, sa = src.w, src.h, src.a
        dw, dh, da = self.w, self.h, self.a
        ax = anchor[0] * (sw - 1)
        ay = anchor[1] * (sh - 1)
        if abs(sx) < 1e-6 or abs(sy) < 1e-6 or opacity <= 0.0:
            return
        rad = math.radians(rot_deg)
        c = math.cos(rad)
        s = math.sin(rad)
        fx = -sx if flip_x else sx
        fy = -sy if flip_y else sy

        # Project the 4 corners of src into dst space to get tight dst bbox
        xs, ys = [], []
        for px, py in ((0.0, 0.0), (sw - 1.0, 0.0), (sw - 1.0, sh - 1.0), (0.0, sh - 1.0)):
            lx = (px - ax) * fx
            ly = (py - ay) * fy
            xs.append(cx + lx * c - ly * s)
            ys.append(cy + lx * s + ly * c)
        dx0 = max(0, int(math.floor(min(xs))) - 1)
        dx1 = min(dw, int(math.ceil(max(xs))) + 2)
        dy0 = max(0, int(math.floor(min(ys))) - 1)
        dy1 = min(dh, int(math.ceil(max(ys))) + 2)
        if dx0 >= dx1 or dy0 >= dy1:
            return

        # Inverse transform: (dx - cx, dy - cy) -> rotate(-rad) -> divide by (fx, fy) -> + (ax, ay)
        ifx = 1.0 / fx
        ify = 1.0 / fy
        # Incremental step per pixel in x:
        # u = ((dx-cx)*c + (dy-cy)*s) * ifx + ax
        # v = (-(dx-cx)*s + (dy-cy)*c) * ify + ay
        du_dx = c * ifx
        dv_dx = -s * ify
        sw1 = sw - 1
        sh1 = sh - 1
        op = opacity

        for dy in range(dy0, dy1):
            ty = dy - cy
            tx0 = dx0 - cx
            u = (tx0 * c + ty * s) * ifx + ax
            v = (-tx0 * s + ty * c) * ify + ay
            drow = dy * dw
            for dx in range(dx0, dx1):
                if 0.0 <= u <= sw1 and 0.0 <= v <= sh1:
                    iu = int(u)
                    iv = int(v)
                    fu = u - iu
                    fv = v - iv
                    iu1 = iu + 1 if iu < sw1 else sw1
                    iv1 = iv + 1 if iv < sh1 else sh1
                    r0 = iv * sw
                    r1 = iv1 * sw
                    val = (
                        (sa[r0 + iu] * (1.0 - fu) + sa[r0 + iu1] * fu) * (1.0 - fv)
                        + (sa[r1 + iu] * (1.0 - fu) + sa[r1 + iu1] * fu) * fv
                    ) * op
                    if val > 0.5:
                        dst_a = da[drow + dx]
                        # Porter-Duff over for identical white color: a_out = a_s + a_d * (1 - a_s)
                        out_a = int(val + dst_a * (1.0 - val / 255.0) + 0.5)
                        da[drow + dx] = 255 if out_a > 255 else out_a
                u += du_dx
                v += dv_dx

    def clear_circle(self, cx, cy, r_inner, r_outer):
        """Softly erase pixels inside radius [r_inner, r_outer] around (cx, cy) — detaches flying shards."""
        dw, dh, da = self.w, self.h, self.a
        x0 = max(0, int(cx - r_outer) - 1)
        x1 = min(dw, int(cx + r_outer) + 2)
        y0 = max(0, int(cy - r_outer) - 1)
        y1 = min(dh, int(cy + r_outer) + 2)
        span = max(1e-3, r_outer - r_inner)
        r_out2 = r_outer * r_outer
        r_in2 = r_inner * r_inner
        for y in range(y0, y1):
            dy = y - cy
            dy2 = dy * dy
            row = y * dw
            for x in range(x0, x1):
                dx = x - cx
                d2 = dx * dx + dy2
                if d2 <= r_in2:
                    da[row + x] = 0
                elif d2 < r_out2:
                    t = (math.sqrt(d2) - r_inner) / span
                    da[row + x] = int(da[row + x] * t)

    def clear_halfplane(self, px, py, nx, ny, feather=8.0):
        """Erase pixels on the negative side of line through (px, py) with outward keep-normal (nx, ny)."""
        dw, dh, da = self.w, self.h, self.a
        for y in range(dh):
            row = y * dw
            ty = (y - py) * ny
            for x in range(dw):
                v = da[row + x]
                if not v:
                    continue
                d = (x - px) * nx + ty
                if d <= 0.0:
                    da[row + x] = 0
                elif d < feather:
                    da[row + x] = int(v * (d / feather))

    def scale_alpha(self, factor):
        da = self.a
        for i in range(len(da)):
            if da[i]:
                v = int(da[i] * factor + 0.5)
                da[i] = 255 if v > 255 else v


# ---------------------------------------------------------------------------
# Clip extraction from clipsheet.png
# ---------------------------------------------------------------------------

# Clean non-overlapping bounding regions on the 2480x3508 source clipsheet
CLIP_REGIONS = {
    "flow_0":    (   0,  120,  360,  240),
    "flow_1":    ( 400,  140,  945,  280),   # cut cleanly at x=945 to avoid flow_2's tail
    "flow_2":    ( 947,   90, 1535,  350),
    "flow_3":    (1600,  150, 2300,  370),

    "low_arc":   ( 490,  540, 1220,  700),

    "star_thin": (1080,  770, 1600, 1215),
    "star_bold": (1670,  830, 1990, 1260),

    "u_arc_0":   ( 105, 1105,  475, 1740),
    "u_arc_1":   ( 585, 1215, 1085, 1720),

    "c_arc_0":   (  80, 2020,  320, 2245),
    "c_arc_1":   ( 330, 1825,  705, 2285),
    "c_arc_2":   ( 740, 1815, 1230, 2295),

    "line_0":    (  50, 2520,  570, 2595),
    "line_1":    ( 580, 2455, 1395, 2595),
    "line_2":    (1435, 2345, 2420, 2615),

    "spray_0":   (  50, 2825,  290, 3290),
    "spray_1":   ( 490, 2790, 1020, 3400),
}


def extract_clips(src_path):
    w, h, px = read_png(src_path)
    clips = {}
    for name, (rx0, ry0, rx1, ry1) in CLIP_REGIONS.items():
        rx0, ry0 = max(0, rx0), max(0, ry0)
        rx1, ry1 = min(w, rx1), min(h, ry1)
        cw, ch = rx1 - rx0, ry1 - ry0
        alpha = bytearray(cw * ch)
        minx, miny, maxx, maxy = cw, ch, -1, -1
        # flow_3 is drawn in softer mid-gray ink on the sheet; boost it gently so wisps stay readable
        dark_floor = 95.0 if name == "flow_3" else 35.0
        for y in range(ch):
            srow = (ry0 + y) * w * 4
            drow = y * cw
            for x in range(cw):
                si = srow + (rx0 + x) * 4
                lum = (px[si] + px[si + 1] + px[si + 2]) / 3.0
                if lum < 246.0:
                    a = int(max(0.0, min(255.0, (246.0 - lum) / (246.0 - dark_floor) * 255.0)))
                    if a >= 6:
                        alpha[drow + x] = a
                        if x < minx: minx = x
                        if x > maxx: maxx = x
                        if y < miny: miny = y
                        if y > maxy: maxy = y
        if maxx < minx:
            sys.exit(f"Empty clip: {name}")
        pad = 2
        x0 = max(0, minx - pad)
        y0 = max(0, miny - pad)
        x1 = min(cw, maxx + 1 + pad)
        y1 = min(ch, maxy + 1 + pad)
        m = Mask(cw, ch, alpha).crop(x0, y0, x1, y1)
        # 2x box-filter downsample for crisp anti-aliased working masters
        clips[name] = m.downsample2()
    return clips


# ---------------------------------------------------------------------------
# Animation builders (all 15 combat VFX effects, 4 frames each)
# Working resolution: PixelSize = 0.25 (4 sheet px per world px, meta.scale = 1.0)
# ---------------------------------------------------------------------------

PPU = 4.0  # sheet pixels per world pixel -> PixelSize = 0.25


def fit_scale(mask, target_w=None, target_h=None):
    if target_w is not None and target_h is not None:
        return target_w / mask.w, target_h / mask.h
    if target_w is not None:
        s = target_w / mask.w
        return s, s
    s = target_h / mask.h
    return s, s


def build_all_animations(c):
    """Returns dict[effect_name] -> spec with canvas (w,h), pivot (px,py), durations, frames[4], catalog metadata."""
    specs = {}

    # -----------------------------------------------------------------------
    # 1. slash_crescent (44 x 31 world px -> 176 x 124 px, pivot (38, 62))
    #    Hitbox in sprite-local world px (at S=1.0, pivot at +14.175 ahead of body):
    #      X in [-9.4, +33.1] (canvas x in [1, 170]), Y in [-15.75, +15.75] (31.5 tall).
    #    Real hand-drawn c_arc_1 / c_arc_2 crescent sized strictly inside the hitbox,
    #    expanding FORWARD along +X (centered vertically on PY) so both S1 (flipY)
    #    and S2 (unflipped) read as crisp sideways sword slashes — distinct from
    #    crouch_slash's low_arc and never reading as vertical up/down.
    # -----------------------------------------------------------------------
    W, H, PX, PY = 176, 124, 38, 62
    frames = [Mask(W, H) for _ in range(6)]
    # F0 (onset): compact crescent emerging right near the body, centered on PY
    sx, sy = fit_scale(c["c_arc_1"], target_w=72, target_h=76)
    frames[0].composite(c["c_arc_1"], PX + 26, PY, sx=sx, sy=sy, rot_deg=0)
    # F1 (rapid outward expand): crescent surging forward along +X
    sx, sy = fit_scale(c["c_arc_1"], target_w=108, target_h=104)
    frames[1].composite(c["c_arc_1"], PX + 48, PY, sx=sx, sy=sy, rot_deg=-2)
    # F2 (FULL PEAK on active hitbox): bold c_arc_2 crescent filling the hitbox arc
    #    (outer tip right at PX + 131 = +32.75 world px, height ~29 world px inside 31.5)
    sx, sy = fit_scale(c["c_arc_2"], target_w=134, target_h=118)
    frames[2].composite(c["c_arc_2"], PX + 64, PY, sx=sx, sy=sy, rot_deg=-2)
    # F3 (forward follow-through): slimmer c_arc_1 pushed further forward (+X)
    sx, sy = fit_scale(c["c_arc_1"], target_w=118, target_h=110)
    frames[3].composite(c["c_arc_1"], PX + 72, PY, sx=sx, sy=sy, rot_deg=2, opacity=0.92)
    # F4 (shearing outer rim — lingers into recovery): rear erased along +X so the leading crescent edge peels free
    sx, sy = fit_scale(c["c_arc_1"], target_w=114, target_h=104)
    frames[4].composite(c["c_arc_1"], PX + 76, PY, sx=sx, sy=sy, rot_deg=3, opacity=0.84)
    frames[4].clear_halfplane(PX + 66, PY, 1.0, 0.0, feather=24.0)
    sx, sy = fit_scale(c["flow_3"], target_w=86, target_h=30)
    frames[4].composite(c["flow_3"], PX + 90, PY, sx=sx, sy=sy, rot_deg=86, opacity=0.72)
    # F5 (dissipating wisps): light fading shreds drifting off the forward rim
    sx, sy = fit_scale(c["flow_3"], target_w=88, target_h=28)
    frames[5].composite(c["flow_3"], PX + 96, PY, sx=sx, sy=sy, rot_deg=88, opacity=0.58)
    specs["slash_crescent"] = dict(
        sheet="cs_slash_crescent", w=W, h=H, pivot=(PX, PY), durs=[15, 17, 50, 34, 34, 33],
        frames=frames, pixel_size=1.0 / PPU, align="Direction", seconds=0.21,
        hitbox_rect=(PX - 37, PY - 63, PX + 132, PY + 63),
    )

    # -----------------------------------------------------------------------
    # 2. slash_heavy (46 x 34 world px -> 184 x 136 px, pivot (38, 68))
    #    Used by GroundSlash3 (S=1.30 -> 59.8 x 44.2 world px) and DashSlash (S=1.15).
    #    Hitbox in sprite-local world px (at S=1.0): X in [-9.4, +33.1], Y in [-15.75, +15.75].
    #    NOTE: Both GroundSlash3 and DashSlash have SweepDirection = +1, which flips Y
    #    in Telegraph (sheet +Y -> world TOP, sheet -Y -> world BOTTOM). Authoring with
    #    flip_y=True cancels that flip so the heavy double crescent cuts cleanly forward
    #    and slightly across-downward in world space — NEVER an uppercut!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 184, 136, 38, 68
    frames = [Mask(W, H) for _ in range(6)]
    # F0 (heavy onset): compact crescent emerging near upper-front (sheet +Y = world TOP)
    sx, sy = fit_scale(c["c_arc_1"], target_w=80, target_h=82)
    frames[0].composite(c["c_arc_1"], PX + 28, PY + 10, sx=sx, sy=sy, rot_deg=-4, flip_y=True)
    # F1 (surging heavy crescent): bold crescent + tight inner echo expanding forward along +X
    sx, sy = fit_scale(c["c_arc_1"], target_w=116, target_h=112)
    frames[1].composite(c["c_arc_1"], PX + 52, PY + 4, sx=sx, sy=sy, rot_deg=-2, flip_y=True)
    sx, sy = fit_scale(c["c_arc_0"], target_w=72, target_h=70)
    frames[1].composite(c["c_arc_0"], PX + 32, PY + 10, sx=sx, sy=sy, rot_deg=-6, flip_y=True, opacity=0.80)
    # F2 (FULL HEAVY PEAK): thick double-layered c_arc_2 + nested c_arc_1 echo filling the
    #    hitbox width to PX + 134 (+33.5 world px) while staying compact vertically (~31.5 world px)
    sx, sy = fit_scale(c["c_arc_2"], target_w=142, target_h=126)
    frames[2].composite(c["c_arc_2"], PX + 64, PY, sx=sx, sy=sy, rot_deg=2, flip_y=True)
    sx, sy = fit_scale(c["c_arc_1"], target_w=112, target_h=106)
    frames[2].composite(c["c_arc_1"], PX + 38, PY + 2, sx=sx, sy=sy, rot_deg=6, flip_y=True, opacity=0.90)
    # F3 (sweeping forward follow-through): slimmer double crescent gliding forward & slightly down (world +Y = sheet -Y)
    sx, sy = fit_scale(c["c_arc_1"], target_w=128, target_h=116)
    frames[3].composite(c["c_arc_1"], PX + 72, PY - 4, sx=sx, sy=sy, rot_deg=-4, flip_y=True, opacity=0.92)
    sx, sy = fit_scale(c["c_arc_0"], target_w=78, target_h=74)
    frames[3].composite(c["c_arc_0"], PX + 54, PY - 10, sx=sx, sy=sy, rot_deg=-8, flip_y=True, opacity=0.76)
    # F4 (shearing outer rim — lingers into recovery): rear erased so leading blade arc peels free
    sx, sy = fit_scale(c["c_arc_1"], target_w=124, target_h=112)
    frames[4].composite(c["c_arc_1"], PX + 78, PY - 6, sx=sx, sy=sy, rot_deg=-6, flip_y=True, opacity=0.84)
    frames[4].clear_halfplane(PX + 68, PY, 1.0, 0.0, feather=26.0)
    sx, sy = fit_scale(c["flow_3"], target_w=96, target_h=34)
    frames[4].composite(c["flow_3"], PX + 94, PY - 4, sx=sx, sy=sy, rot_deg=-86, opacity=0.76)
    # F5 (dissipating wisps): fading shreds drifting forward off the outer arc
    sx, sy = fit_scale(c["flow_3"], target_w=98, target_h=32)
    frames[5].composite(c["flow_3"], PX + 100, PY - 6, sx=sx, sy=sy, rot_deg=-88, opacity=0.58)
    specs["slash_heavy"] = dict(
        sheet="cs_slash_heavy", w=W, h=H, pivot=(PX, PY), durs=[15, 17, 67, 34, 34, 33],
        frames=frames, pixel_size=1.0 / PPU, align="Direction", seconds=0.24,
        hitbox_rect=(PX - 37, PY - 63, PX + 132, PY + 63),
    )

    # -----------------------------------------------------------------------
    # 3. crouch_slash (50 x 18 world px -> 200 x 72 px, pivot (12, 36))
    #    Hitbox in sprite-local world px (at S=1.0, pivot at body X=0, Y=+5.4):
    #      X in [+4.2, +47.25] (canvas x in [29, 201]), Y in [-8.7, +8.7] (canvas y in [1, 71]).
    #    Low ground-skimming horizontal sweep (6 frames, 210 ms).
    # -----------------------------------------------------------------------
    W, H, PX, PY = 204, 72, 12, 36
    frames = [Mask(W, H) for _ in range(6)]
    # F0 (onset): crisp low streak skimming forward
    sx, sy = fit_scale(c["line_0"], target_w=108, target_h=8)
    frames[0].composite(c["line_0"], PX + 62, PY + 3, sx=sx, sy=sy, rot_deg=2)
    sx, sy = fit_scale(c["low_arc"], target_w=96, target_h=16)
    frames[0].composite(c["low_arc"], PX + 60, PY + 4, sx=sx, sy=sy, rot_deg=2, opacity=0.80)
    # F1 (expanding low sweep): low_arc surging out toward hitbox tip
    sx, sy = fit_scale(c["low_arc"], target_w=156, target_h=32)
    frames[1].composite(c["low_arc"], PX + 92, PY + 3, sx=sx, sy=sy, rot_deg=1)
    sx, sy = fit_scale(c["line_0"], target_w=134, target_h=7)
    frames[1].composite(c["line_0"], PX + 82, PY - 5, sx=sx, sy=sy, rot_deg=-1, opacity=0.80)
    # F2 (FULL PEAK): bold horizontal low_arc reaching right to PX+184 (+46 world px)
    sx, sy = fit_scale(c["low_arc"], target_w=180, target_h=44)
    frames[2].composite(c["low_arc"], PX + 98, PY + 2, sx=sx, sy=sy, rot_deg=0)
    sx, sy = fit_scale(c["line_1"], target_w=158, target_h=16)
    frames[2].composite(c["line_1"], PX + 98, PY - 4, sx=sx, sy=sy, rot_deg=-1, opacity=0.86)
    # F3 (forward glide follow-through): slimmer ribbon gliding to the outer edge
    sx, sy = fit_scale(c["low_arc"], target_w=166, target_h=28)
    frames[3].composite(c["low_arc"], PX + 106, PY + 3, sx=sx, sy=sy, rot_deg=-2, opacity=0.90)
    sx, sy = fit_scale(c["line_1"], target_w=142, target_h=14)
    frames[3].composite(c["line_1"], PX + 108, PY + 6, sx=sx, sy=sy, rot_deg=-1, opacity=0.76)
    # F4 (shearing low tip): rear cleared + horizontal flow_3 shreds
    sx, sy = fit_scale(c["low_arc"], target_w=156, target_h=24)
    frames[4].composite(c["low_arc"], PX + 110, PY + 3, sx=sx, sy=sy, rot_deg=-2, opacity=0.82)
    frames[4].clear_halfplane(PX + 86, PY, 1.0, 0.0, feather=26.0)
    sx, sy = fit_scale(c["flow_3"], target_w=132, target_h=28)
    frames[4].composite(c["flow_3"], PX + 118, PY + 2, sx=sx, sy=sy, rot_deg=-1, opacity=0.80)
    # F5 (dissipating low wisps)
    sx, sy = fit_scale(c["flow_3"], target_w=124, target_h=26)
    frames[5].composite(c["flow_3"], PX + 124, PY + 1, sx=sx, sy=sy, rot_deg=-1, opacity=0.62)
    specs["crouch_slash"] = dict(
        sheet="cs_crouch_slash", w=W, h=H, pivot=(PX, PY), durs=[15, 17, 50, 34, 34, 33],
        frames=frames, pixel_size=1.0 / PPU, align="Direction", seconds=0.21,
        hitbox_rect=(PX + 17, PY - 35, PX + 189, PY + 35),
    )

    # -----------------------------------------------------------------------
    # 4. down_air_slash (32 x 45 world px -> 128 x 180 px, pivot (64, 14))
    #    ArtForward = 90 -> drawn upright scooping DOWN toward +Y.
    #    Hitbox in sprite-local world px (at S=1.0, pivot at +6.3 down):
    #      X in [-15.75, +15.75] (canvas x in [1, 127]), Y in [+1.4, +40.95] (canvas y in [20, 178]).
    #    Compact downward pogo chop matching the S=0.625 hitbox (6 frames, 210 ms).
    # -----------------------------------------------------------------------
    W, H, PX, PY = 128, 180, 64, 14
    frames = [Mask(W, H) for _ in range(6)]
    # F0 (onset): crisp descending left-side hook starting downward
    sx, sy = fit_scale(c["u_arc_0"], target_w=54, target_h=102)
    frames[0].composite(c["u_arc_0"], PX - 14, PY + 56, sx=sx, sy=sy, rot_deg=8)
    # F1 (rapid plunge): longer J-hook diving toward bottom apex
    sx, sy = fit_scale(c["u_arc_0"], target_w=74, target_h=136)
    frames[1].composite(c["u_arc_0"], PX - 10, PY + 78, sx=sx, sy=sy, rot_deg=4)
    # F2 (FULL PEAK): compact bold U-crescent scoop reaching right to PY+158 (+39.5 world px)
    sx, sy = fit_scale(c["u_arc_1"], target_w=112, target_h=118)
    frames[2].composite(c["u_arc_1"], PX + 2, PY + 100, sx=sx, sy=sy, rot_deg=-4)
    sx, sy = fit_scale(c["u_arc_0"], target_w=64, target_h=126)
    frames[2].composite(c["u_arc_0"], PX - 18, PY + 78, sx=sx, sy=sy, rot_deg=6, opacity=0.86)
    # F3 (scooping exit follow-through): rotated slightly toward the exit side
    sx, sy = fit_scale(c["u_arc_1"], target_w=104, target_h=104)
    frames[3].composite(c["u_arc_1"], PX + 8, PY + 98, sx=sx, sy=sy, rot_deg=-18, opacity=0.90)
    # F4 (trailing exit curl + wisps)
    sx, sy = fit_scale(c["c_arc_0"], target_w=56, target_h=60)
    frames[4].composite(c["c_arc_0"], PX + 18, PY + 108, sx=sx, sy=sy, rot_deg=-24, opacity=0.78)
    sx, sy = fit_scale(c["flow_3"], target_w=76, target_h=28)
    frames[4].composite(c["flow_3"], PX + 28, PY + 82, sx=sx, sy=sy, rot_deg=-72, opacity=0.78)
    # F5 (dissipating exit wisps)
    sx, sy = fit_scale(c["flow_3"], target_w=72, target_h=26)
    frames[5].composite(c["flow_3"], PX + 32, PY + 68, sx=sx, sy=sy, rot_deg=-76, opacity=0.60)
    specs["down_air_slash"] = dict(
        sheet="cs_down_air_slash", w=W, h=H, pivot=(PX, PY), durs=[15, 17, 50, 34, 34, 33],
        frames=frames, pixel_size=1.0 / PPU, align="Direction", art_forward=90, seconds=0.21,
        hitbox_rect=(PX - 63, PY + 6, PX + 63, PY + 164),
    )

    # -----------------------------------------------------------------------
    # 5. air_hammer (~52 x 80 world px -> 208 x 320 px, pivot (104, 266))
    #    Align: None. Twin vertical plunge streaks slamming into a bottom shock crescent!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 208, 320, 104, 266
    frames = [Mask(W, H) for _ in range(4)]
    # F0: twin downward plunge streaks diving toward the impact floor
    sx, sy = fit_scale(c["line_1"], target_w=210, target_h=36)
    frames[0].composite(c["line_1"], PX - 14, PY - 128, sx=sx, sy=sy, rot_deg=86)
    frames[0].composite(c["line_1"], PX + 14, PY - 128, sx=sx, sy=sy, rot_deg=94, flip_y=True)
    # F1: FULL SLAM! Downward thrust cone (line_2 rotated 90) + booming bottom U-shockwave (u_arc_1)
    sx, sy = fit_scale(c["line_2"], target_w=228, target_h=72)
    frames[1].composite(c["line_2"], PX, PY - 122, sx=sx, sy=sy, rot_deg=90)
    sx, sy = fit_scale(c["u_arc_1"], target_w=168, target_h=116)
    frames[1].composite(c["u_arc_1"], PX, PY - 24, sx=sx, sy=sy, rot_deg=0)
    # F2: expanding ground shock crescent + twin side backsprays bursting out left & right
    sx, sy = fit_scale(c["u_arc_1"], target_w=190, target_h=88)
    frames[2].composite(c["u_arc_1"], PX, PY - 10, sx=sx, sy=sy, rot_deg=0, opacity=0.88)
    sx, sy = fit_scale(c["spray_0"], target_w=64, target_h=104)
    frames[2].composite(c["spray_0"], PX - 56, PY - 26, sx=sx, sy=sy, rot_deg=24, opacity=0.85)
    frames[2].composite(c["spray_0"], PX + 56, PY - 26, sx=sx, sy=sy, rot_deg=-24, flip_x=True, opacity=0.85)
    # F3: dissipating outward wisps along the impact floor
    sx, sy = fit_scale(c["flow_3"], target_w=104, target_h=40)
    frames[3].composite(c["flow_3"], PX - 50, PY - 8, sx=sx, sy=sy, rot_deg=158, opacity=0.82)
    frames[3].composite(c["flow_3"], PX + 50, PY - 8, sx=sx, sy=sy, rot_deg=22, flip_y=True, opacity=0.82)
    specs["air_hammer"] = dict(
        sheet="cs_air_hammer", w=W, h=H, pivot=(PX, PY), durs=[17, 67, 50, 33],
        frames=frames, pixel_size=1.0 / PPU, align="None",
    )

    # -----------------------------------------------------------------------
    # 6. stab_streak (~68 x 35 world px -> 272 x 140 px, pivot (16, 70))
    #    Clip-attached to knife_tip, pointing +X.
    #    Exact Row 1 left-to-right order (flow_0 -> flow_1 -> flow_2 -> flow_3)
    #    at a single uniform scale so the proportions match clipsheet.png verbatim.
    # -----------------------------------------------------------------------
    W, H, PX, PY = 272, 140, 16, 70
    frames = [Mask(W, H) for _ in range(4)]
    s = 244.0 / max(c["flow_0"].w, c["flow_1"].w, c["flow_2"].w, c["flow_3"].w)
    # Align each frame's main thrust shaft onto PY and grow forward from PX
    frames[0].composite(c["flow_0"], PX, PY, sx=s, sy=s, anchor=(0.0, 0.5))
    frames[1].composite(c["flow_1"], PX, PY, sx=s, sy=s, anchor=(0.0, 0.5))
    frames[2].composite(c["flow_2"], PX, PY, sx=s, sy=s, anchor=(0.0, 0.5))
    frames[3].composite(c["flow_3"], PX, PY, sx=s, sy=s, anchor=(0.0, 0.5))
    specs["stab_streak"] = dict(
        sheet="cs_stab_streak", w=W, h=H, pivot=(PX, PY), durs=[20, 35, 65, 35],
        frames=frames, pixel_size=1.0 / PPU, align="Direction",
    )

    # -----------------------------------------------------------------------
    # 7. back_kick (~62 x 36 world px -> 248 x 144 px, pivot (8, 76))
    #    Linear speed-lines from hip (LineOrigin) to foot sweet spot (+X).
    #    Exact Row 6 left-to-right order (line_0 -> line_1 -> line_2) at a single
    #    uniform scale, preserving relative shaft height from clipsheet.png verbatim.
    # -----------------------------------------------------------------------
    W, H, PX, PY = 248, 144, 8, 76
    frames = [Mask(W, H) for _ in range(3)]
    s = 232.0 / c["line_2"].w
    # Keep the main horizontal thrust shaft aligned on PY across all 3 frames
    frames[0].composite(c["line_0"], PX, PY, sx=s, sy=s, anchor=(0.0, 0.5))
    frames[1].composite(c["line_1"], PX, PY + 2, sx=s, sy=s, anchor=(0.0, 0.80))
    frames[2].composite(c["line_2"], PX, PY, sx=s, sy=s, anchor=(0.0, 0.64))
    specs["back_kick"] = dict(
        sheet="cs_back_kick", w=W, h=H, pivot=(PX, PY), durs=[25, 45, 95],
        frames=frames, pixel_size=1.0 / PPU, align="Direction",
    )

    # -----------------------------------------------------------------------
    # 8. body_hit (~48 x 54 world px -> 192 x 216 px, pivot (156, 114))
    #    Align: AgainstDirection -> sprays toward -X from right-side pivot!
    #    Uses Row 7 (spray_0 -> spray_1 -> detached spray_1 -> outer shreds)!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 192, 216, 156, 114
    frames = [Mask(W, H) for _ in range(4)]
    # F0: tight initial 3-spike splash right at contact
    sx, sy = fit_scale(c["spray_0"], target_w=74, target_h=142)
    frames[0].composite(c["spray_0"], PX + 4, PY, sx=sx, sy=sy, anchor=(1.0, 0.5))
    # F1: BOLD explosive 4-spike backspray fan (spray_1)!
    sx, sy = fit_scale(c["spray_1"], target_w=148, target_h=186)
    frames[1].composite(c["spray_1"], PX + 6, PY, sx=sx, sy=sy, anchor=(1.0, 0.5))
    # F2: expanded spray_1 shifted outward (-X) with inner base cleared so spikes fly free!
    sx, sy = fit_scale(c["spray_1"], target_w=160, target_h=200)
    frames[2].composite(c["spray_1"], PX - 4, PY, sx=sx, sy=sy, anchor=(1.0, 0.5), opacity=0.92)
    frames[2].clear_circle(PX + 4, PY, 48, 72)
    # F3: fading outer tip shreds traveling away along -X
    sx, sy = fit_scale(c["flow_3"], target_w=110, target_h=54)
    frames[3].composite(c["flow_3"], PX - 88, PY - 22, sx=sx, sy=sy, rot_deg=162, opacity=0.80)
    frames[3].composite(c["flow_3"], PX - 82, PY + 28, sx=sx * 0.85, sy=sy * 0.85, rot_deg=-152, opacity=0.72)
    specs["body_hit"] = dict(
        sheet="cs_body_hit", w=W, h=H, pivot=(PX, PY), durs=[20, 55, 50, 40],
        frames=frames, pixel_size=1.0 / PPU, align="AgainstDirection",
        seconds=0.165, random_mirror=True, scale_jitter=0.1,
    )

    # -----------------------------------------------------------------------
    # 9. body_hit_heavy (~62 x 78 world px -> 248 x 312 px, pivot (94, 156))
    #    Align: Direction -> blasts toward +X along knockback!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 248, 312, 94, 156
    frames = [Mask(W, H) for _ in range(4)]
    # F0: crisp impact cross + tight forward splash
    sx, sy = fit_scale(c["star_thin"], target_w=96, target_h=112)
    frames[0].composite(c["star_thin"], PX, PY, sx=sx, sy=sy, rot_deg=12)
    sx, sy = fit_scale(c["spray_0"], target_w=78, target_h=156)
    frames[0].composite(c["spray_0"], PX - 4, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5))
    # F1: MASSIVE heavy burst — bold star core + huge spray_1 (+X) + piercing jet
    sx, sy = fit_scale(c["spray_1"], target_w=156, target_h=246)
    frames[1].composite(c["spray_1"], PX - 6, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5))
    sx, sy = fit_scale(c["star_bold"], target_w=84, target_h=118)
    frames[1].composite(c["star_bold"], PX, PY, sx=sx, sy=sy, rot_deg=8)
    sx, sy = fit_scale(c["line_2"], target_w=148, target_h=64)
    frames[1].composite(c["line_2"], PX - 2, PY, sx=sx, sy=sy, anchor=(0.0, 0.5), opacity=0.9)
    # F2: detached expanded spray_1 blasting out +X + small back-spatter behind pivot
    sx, sy = fit_scale(c["spray_1"], target_w=166, target_h=270)
    frames[2].composite(c["spray_1"], PX + 4, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5), opacity=0.92)
    frames[2].clear_circle(PX, PY, 56, 86)
    sx, sy = fit_scale(c["spray_0"], target_w=54, target_h=108)
    frames[2].composite(c["spray_0"], PX - 14, PY, sx=sx, sy=sy, anchor=(1.0, 0.5), opacity=0.75)
    # F3: scattered outer shreds flying +X
    sx, sy = fit_scale(c["flow_3"], target_w=132, target_h=64)
    frames[3].composite(c["flow_3"], PX + 82, PY - 38, sx=sx, sy=sy, rot_deg=-18, opacity=0.82)
    frames[3].composite(c["flow_3"], PX + 84, PY + 42, sx=sx * 0.9, sy=sy * 0.9, rot_deg=20, opacity=0.76)
    specs["body_hit_heavy"] = dict(
        sheet="cs_body_hit_heavy", w=W, h=H, pivot=(PX, PY), durs=[25, 75, 65, 50],
        frames=frames, pixel_size=1.0 / PPU, align="Direction",
        seconds=0.215, random_mirror=True, scale_jitter=0.08,
    )

    # -----------------------------------------------------------------------
    # 10. terrain_strike (~48 x 48 world px -> 192 x 192 px, pivot (164, 96))
    #     Align: Direction -> +X into wall, sparks kick BACK OUT toward -X!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 192, 192, 164, 96
    frames = [Mask(W, H) for _ in range(4)]
    # F0: wall-face vertical flash + tight rebound spray_0 (-X)
    sx, sy = fit_scale(c["star_thin"], target_w=42, target_h=118)
    frames[0].composite(c["star_thin"], PX, PY, sx=sx, sy=sy, rot_deg=0)
    sx, sy = fit_scale(c["spray_0"], target_w=70, target_h=132)
    frames[0].composite(c["spray_0"], PX + 2, PY, sx=sx, sy=sy, anchor=(1.0, 0.5))
    # F1: wide forceful spray_1 kicking back out (-X) + wall-graze vertical streak
    sx, sy = fit_scale(c["spray_1"], target_w=152, target_h=178)
    frames[1].composite(c["spray_1"], PX + 4, PY, sx=sx, sy=sy, anchor=(1.0, 0.5))
    sx, sy = fit_scale(c["line_0"], target_w=122, target_h=14)
    frames[1].composite(c["line_0"], PX - 4, PY, sx=sx, sy=sy, rot_deg=90, opacity=0.85)
    # F2: detached spray_1 sparks rebounding away from wall
    sx, sy = fit_scale(c["spray_1"], target_w=162, target_h=186)
    frames[2].composite(c["spray_1"], PX - 4, PY, sx=sx, sy=sy, anchor=(1.0, 0.5), opacity=0.90)
    frames[2].clear_circle(PX + 4, PY, 52, 80)
    # F3: fading dust/spark flecks drifting back out (-X)
    sx, sy = fit_scale(c["flow_3"], target_w=112, target_h=56)
    frames[3].composite(c["flow_3"], PX - 90, PY - 18, sx=sx, sy=sy, rot_deg=164, opacity=0.80)
    frames[3].composite(c["flow_3"], PX - 84, PY + 28, sx=sx * 0.8, sy=sy * 0.8, rot_deg=-156, opacity=0.72)
    specs["terrain_strike"] = dict(
        sheet="cs_terrain_strike", w=W, h=H, pivot=(PX, PY), durs=[25, 65, 60, 50],
        frames=frames, pixel_size=1.0 / PPU, align="Direction",
        seconds=0.20, random_mirror=True,
    )

    # -----------------------------------------------------------------------
    # 11. guard_block (~58 x 74 world px -> 232 x 296 px, pivot (34, 148))
    #     Align: Direction -> deflection plume kicks toward attacker (+X)!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 232, 296, 34, 148
    frames = [Mask(W, H) for _ in range(4)]
    # F0: shield-hugging arc + tight forward deflection
    sx, sy = fit_scale(c["c_arc_0"], target_w=64, target_h=104)
    frames[0].composite(c["c_arc_0"], PX + 14, PY - 24, sx=sx, sy=sy, rot_deg=-22, flip_y=True)
    sx, sy = fit_scale(c["spray_0"], target_w=82, target_h=168)
    frames[0].composite(c["spray_0"], PX - 2, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5))
    # F1: bold deflection plume (spray_1 flipped +X) + crisp shield arc (c_arc_1)
    sx, sy = fit_scale(c["spray_1"], target_w=172, target_h=246)
    frames[1].composite(c["spray_1"], PX - 4, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5))
    sx, sy = fit_scale(c["c_arc_1"], target_w=72, target_h=180)
    frames[1].composite(c["c_arc_1"], PX + 16, PY, sx=sx, sy=sy, rot_deg=0, opacity=0.90)
    # F2: detached deflection spikes flying toward attacker
    sx, sy = fit_scale(c["spray_1"], target_w=186, target_h=268)
    frames[2].composite(c["spray_1"], PX + 8, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5), opacity=0.90)
    frames[2].clear_circle(PX, PY, 58, 92)
    # F3: fading outer wisps streaming +X
    sx, sy = fit_scale(c["flow_3"], target_w=136, target_h=64)
    frames[3].composite(c["flow_3"], PX + 114, PY - 32, sx=sx, sy=sy, rot_deg=-16, opacity=0.80)
    frames[3].composite(c["flow_3"], PX + 112, PY + 38, sx=sx * 0.85, sy=sy * 0.85, rot_deg=18, opacity=0.72)
    specs["guard_block"] = dict(
        sheet="cs_guard_block", w=W, h=H, pivot=(PX, PY), durs=[20, 60, 55, 45],
        frames=frames, pixel_size=1.0 / PPU, align="Direction",
        seconds=0.18, random_mirror=True,
    )

    # -----------------------------------------------------------------------
    # 12. parry (~46 x 60 world px -> 184 x 240 px, pivot (62, 120))
    #     Align: Direction, Glow: 0.35 (tinted Cyan by HitFeelSystem).
    #     Uses Row 3 (star_thin + star_bold) + forward deflection plume!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 184, 240, 62, 120
    frames = [Mask(W, H) for _ in range(4)]
    # F0: razor-sharp initial star_thin cross-flash
    sx, sy = fit_scale(c["star_thin"], target_w=114, target_h=146)
    frames[0].composite(c["star_thin"], PX, PY, sx=sx, sy=sy, rot_deg=0)
    # F1: iconic bold parry star (star_bold tall) + gleaming star_thin + forward deflection plume!
    sx, sy = fit_scale(c["star_bold"], target_w=108, target_h=196)
    frames[1].composite(c["star_bold"], PX, PY, sx=sx, sy=sy, rot_deg=0)
    sx, sy = fit_scale(c["star_thin"], target_w=146, target_h=224)
    frames[1].composite(c["star_thin"], PX + 4, PY, sx=sx, sy=sy, rot_deg=2, opacity=0.92)
    sx, sy = fit_scale(c["spray_0"], target_w=88, target_h=142)
    frames[1].composite(c["spray_0"], PX + 8, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5), opacity=0.92)
    # F2: stretched fading cross-flash + detached forward deflection tips
    sx, sy = fit_scale(c["star_thin"], target_w=148, target_h=210)
    frames[2].composite(c["star_thin"], PX, PY, sx=sx, sy=sy, rot_deg=0, opacity=0.82)
    sx, sy = fit_scale(c["spray_0"], target_w=96, target_h=156)
    frames[2].composite(c["spray_0"], PX + 16, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5), opacity=0.84)
    frames[2].clear_circle(PX, PY, 36, 56)
    # F3: fine lingering horizontal & vertical cross-glint needles
    sx, sy = fit_scale(c["line_0"], target_w=112, target_h=10)
    frames[3].composite(c["line_0"], PX + 12, PY, sx=sx, sy=sy, rot_deg=0, opacity=0.72)
    frames[3].composite(c["line_0"], PX, PY, sx=sx * 1.1, sy=sy, rot_deg=90, opacity=0.72)
    specs["parry"] = dict(
        sheet="cs_parry", w=W, h=H, pivot=(PX, PY), durs=[25, 65, 60, 50],
        frames=frames, pixel_size=1.0 / PPU, align="Direction",
        seconds=0.20, random_mirror=True, glow=0.35,
    )

    # -----------------------------------------------------------------------
    # 13. guard_break (~66 x 76 world px -> 264 x 304 px, pivot (132, 152))
    #     Align: Random. Explosive radial shatter burst around center!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 264, 304, 132, 152
    frames = [Mask(W, H) for _ in range(4)]
    # F0: core star flash + tight 3-way outward splash
    sx, sy = fit_scale(c["star_bold"], target_w=86, target_h=110)
    frames[0].composite(c["star_bold"], PX, PY, sx=sx, sy=sy, rot_deg=15)
    sx, sy = fit_scale(c["spray_0"], target_w=62, target_h=112)
    for ang in (0, 120, 240):
        frames[0].composite(c["spray_0"], PX, PY, sx=sx, sy=sy, rot_deg=ang, anchor=(1.0, 0.5), opacity=0.88)
    # F1: FULL radial shatter burst — 3 spray_1 fans + fractured shield crescents!
    sx, sy = fit_scale(c["spray_1"], target_w=122, target_h=156)
    for ang in (15, 135, 255):
        frames[1].composite(c["spray_1"], PX, PY, sx=sx, sy=sy, rot_deg=ang, anchor=(1.0, 0.5))
    sx, sy = fit_scale(c["c_arc_1"], target_w=82, target_h=134)
    frames[1].composite(c["c_arc_1"], PX + 46, PY - 28, sx=sx, sy=sy, rot_deg=-26, opacity=0.85)
    frames[1].composite(c["c_arc_1"], PX - 48, PY + 26, sx=sx, sy=sy, rot_deg=154, opacity=0.85)
    # F2: hollow expanded shatter ring flying outward
    sx, sy = fit_scale(c["spray_1"], target_w=134, target_h=172)
    for ang in (15, 135, 255):
        frames[2].composite(c["spray_1"], PX, PY, sx=sx, sy=sy, rot_deg=ang, anchor=(1.0, 0.5), opacity=0.90)
    frames[2].clear_circle(PX, PY, 56, 88)
    # F3: outer scattering shreds in a wide ring
    sx, sy = fit_scale(c["flow_3"], target_w=108, target_h=48)
    for ang in (20, 110, 200, 290):
        rad = math.radians(ang)
        frames[3].composite(
            c["flow_3"], PX + math.cos(rad) * 74, PY + math.sin(rad) * 74,
            sx=sx, sy=sy, rot_deg=ang, opacity=0.76,
        )
    specs["guard_break"] = dict(
        sheet="cs_guard_break", w=W, h=H, pivot=(PX, PY), durs=[25, 70, 60, 50],
        frames=frames, pixel_size=1.0 / PPU, align="Random",
        seconds=0.205, random_mirror=True,
    )

    # -----------------------------------------------------------------------
    # 14. clank_blade (~58 x 68 world px -> 232 x 272 px, pivot (116, 136))
    #     Align: Random. Sharp diagonal metallic blade clash!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 232, 272, 116, 136
    frames = [Mask(W, H) for _ in range(4)]
    # F0: crisp diagonal star_thin flash
    sx, sy = fit_scale(c["star_thin"], target_w=132, target_h=142)
    frames[0].composite(c["star_thin"], PX, PY, sx=sx, sy=sy, rot_deg=36)
    # F1: dramatic asymmetric blade clash — tall diagonal star_bold + razor star_thin + opposing sparks
    sx, sy = fit_scale(c["star_bold"], target_w=118, target_h=168)
    frames[1].composite(c["star_bold"], PX, PY, sx=sx, sy=sy, rot_deg=34)
    sx, sy = fit_scale(c["star_thin"], target_w=210, target_h=236)
    frames[1].composite(c["star_thin"], PX, PY, sx=sx, sy=sy, rot_deg=38)
    sx, sy = fit_scale(c["spray_0"], target_w=72, target_h=118)
    frames[1].composite(c["spray_0"], PX, PY, sx=sx, sy=sy, rot_deg=35, anchor=(1.0, 0.5), opacity=0.88)
    frames[1].composite(c["spray_0"], PX, PY, sx=sx, sy=sy, rot_deg=215, anchor=(1.0, 0.5), opacity=0.88)
    # F2: detached spark needles radiating out along the diagonal clash line
    sx, sy = fit_scale(c["star_thin"], target_w=216, target_h=242)
    frames[2].composite(c["star_thin"], PX, PY, sx=sx, sy=sy, rot_deg=38, opacity=0.88)
    sx, sy = fit_scale(c["spray_0"], target_w=84, target_h=136)
    frames[2].composite(c["spray_0"], PX, PY, sx=sx, sy=sy, rot_deg=35, anchor=(1.0, 0.5), opacity=0.82)
    frames[2].composite(c["spray_0"], PX, PY, sx=sx, sy=sy, rot_deg=215, anchor=(1.0, 0.5), opacity=0.82)
    frames[2].clear_circle(PX, PY, 36, 62)
    # F3: fading diagonal spark flecks
    sx, sy = fit_scale(c["flow_3"], target_w=108, target_h=44)
    frames[3].composite(c["flow_3"], PX + 46, PY - 56, sx=sx, sy=sy, rot_deg=-52, opacity=0.76)
    frames[3].composite(c["flow_3"], PX - 46, PY + 56, sx=sx, sy=sy, rot_deg=128, opacity=0.76)
    specs["clank_blade"] = dict(
        sheet="cs_clank_blade", w=W, h=H, pivot=(PX, PY), durs=[25, 60, 55, 40],
        frames=frames, pixel_size=1.0 / PPU, align="Random",
        seconds=0.18, random_mirror=True,
    )

    # -----------------------------------------------------------------------
    # 15. clank_blunt (~42 x 66 world px -> 168 x 264 px, pivot (84, 132))
    #     Align: None. Chunky vertical-biased blunt shock burst!
    # -----------------------------------------------------------------------
    W, H, PX, PY = 168, 264, 84, 132
    frames = [Mask(W, H) for _ in range(4)]
    # F0: chunky vertical star_bold onset
    sx, sy = fit_scale(c["star_bold"], target_w=86, target_h=142)
    frames[0].composite(c["star_bold"], PX, PY, sx=sx, sy=sy, rot_deg=0)
    # F1: BIG vertical shock burst — bold star_bold + twin spray_1 firing UP and DOWN!
    sx, sy = fit_scale(c["spray_1"], target_w=122, target_h=148)
    frames[1].composite(c["spray_1"], PX, PY + 6, sx=sx, sy=sy, rot_deg=90, anchor=(1.0, 0.5))
    frames[1].composite(c["spray_1"], PX, PY - 6, sx=sx, sy=sy, rot_deg=-90, anchor=(1.0, 0.5))
    sx, sy = fit_scale(c["star_bold"], target_w=102, target_h=196)
    frames[1].composite(c["star_bold"], PX, PY, sx=sx, sy=sy, rot_deg=0)
    # F2: expanded vertical spikes detached from center
    sx, sy = fit_scale(c["spray_1"], target_w=132, target_h=156)
    frames[2].composite(c["spray_1"], PX, PY, sx=sx, sy=sy, rot_deg=90, anchor=(1.0, 0.5), opacity=0.90)
    frames[2].composite(c["spray_1"], PX, PY, sx=sx, sy=sy, rot_deg=-90, anchor=(1.0, 0.5), opacity=0.90)
    frames[2].clear_circle(PX, PY, 36, 62)
    # F3: fading vertical remnant shreds
    sx, sy = fit_scale(c["flow_3"], target_w=96, target_h=44)
    frames[3].composite(c["flow_3"], PX, PY - 74, sx=sx, sy=sy, rot_deg=-90, opacity=0.78)
    frames[3].composite(c["flow_3"], PX, PY + 74, sx=sx, sy=sy, rot_deg=90, opacity=0.78)
    specs["clank_blunt"] = dict(
        sheet="cs_clank_blunt", w=W, h=H, pivot=(PX, PY), durs=[25, 65, 60, 50],
        frames=frames, pixel_size=1.0 / PPU, align="None",
        seconds=0.20, random_mirror=True,
    )

    return specs


# ---------------------------------------------------------------------------
# Pack trimmed frames into Aseprite JSON array + straight-alpha white PNG
# ---------------------------------------------------------------------------

def export_sheet(out_dir, spec):
    sheet_name = spec["sheet"]
    cw, ch = spec["w"], spec["h"]
    px, py = spec["pivot"]
    durs = spec["durs"]
    frames = spec["frames"]

    trimmed = []
    for i, m in enumerate(frames):
        bb = m.bbox(thresh=6)
        if bb is None:
            bb = (max(0, px - 1), max(0, py - 1), min(cw, px + 1), min(ch, py + 1))
        x0, y0, x1, y1 = bb
        trimmed.append((x0, y0, m.crop(x0, y0, x1, y1)))

    pad = 1
    total_w = pad + sum(t[2].w + pad for t in trimmed)
    total_h = pad * 2 + max(t[2].h for t in trimmed)
    rgba = bytearray(total_w * total_h * 4)

    frame_entries = []
    cur_x = pad
    for i, (ox, oy, tm) in enumerate(trimmed):
        tw, th, ta = tm.w, tm.h, tm.a
        for y in range(th):
            drow = (pad + y) * total_w * 4
            srow = y * tw
            for x in range(tw):
                a = ta[srow + x]
                if a:
                    di = drow + (cur_x + x) * 4
                    rgba[di] = 255
                    rgba[di + 1] = 255
                    rgba[di + 2] = 255
                    rgba[di + 3] = a
        frame_entries.append({
            "filename": f"{sheet_name} {i}",
            "frame": {"x": cur_x, "y": pad, "w": tw, "h": th},
            "rotated": False,
            "trimmed": True,
            "spriteSourceSize": {"x": ox, "y": oy, "w": tw, "h": th},
            "sourceSize": {"w": cw, "h": ch},
            "duration": durs[i],
        })
        cur_x += tw + pad

    png_file = f"{sheet_name}.png"
    json_file = f"{sheet_name}.json"
    write_png(os.path.join(out_dir, png_file), total_w, total_h, rgba)

    doc = {
        "frames": frame_entries,
        "meta": {
            "app": "scripts/build-clipsheet-vfx.py",
            "image": png_file,
            "format": "RGBA8888",
            "size": {"w": total_w, "h": total_h},
            "scale": "1",
            "frameTags": [
                {"name": sheet_name, "from": 0, "to": len(frame_entries) - 1, "direction": "forward"}
            ],
            "slices": [
                {
                    "name": "pivot",
                    "color": "#0000ffff",
                    "keys": [
                        {
                            "frame": 0,
                            "bounds": {"x": px, "y": py, "w": 1, "h": 1},
                            "pivot": {"x": 0, "y": 0},
                        }
                    ],
                }
            ],
        },
    }
    with open(os.path.join(out_dir, json_file), "w") as f:
        json.dump(doc, f, indent=1)
        f.write("\n")
    return total_w, total_h


FONT_5X7 = {
    "a": ["01110","10001","10001","11111","10001","10001","10001"],
    "b": ["11110","10001","10001","11110","10001","10001","11110"],
    "c": ["01110","10001","10000","10000","10000","10001","01110"],
    "d": ["11110","10001","10001","10001","10001","10001","11110"],
    "e": ["11111","10000","10000","11110","10000","10000","11111"],
    "f": ["11111","10000","10000","11110","10000","10000","10000"],
    "g": ["01110","10001","10000","10111","10001","10001","01110"],
    "h": ["10001","10001","10001","11111","10001","10001","10001"],
    "i": ["01110","00100","00100","00100","00100","00100","01110"],
    "j": ["00111","00010","00010","00010","00010","10010","01100"],
    "k": ["10001","10010","10100","11000","10100","10010","10001"],
    "l": ["10000","10000","10000","10000","10000","10000","11111"],
    "m": ["10001","11011","10101","10101","10001","10001","10001"],
    "n": ["10001","11001","10101","10011","10001","10001","10001"],
    "o": ["01110","10001","10001","10001","10001","10001","01110"],
    "p": ["11110","10001","10001","11110","10000","10000","10000"],
    "q": ["01110","10001","10001","10001","10101","10010","01101"],
    "r": ["11110","10001","10001","11110","10100","10010","10001"],
    "s": ["01111","10000","10000","01110","00001","00001","11110"],
    "t": ["11111","00100","00100","00100","00100","00100","00100"],
    "u": ["10001","10001","10001","10001","10001","10001","01110"],
    "v": ["10001","10001","10001","10001","10001","01010","00100"],
    "w": ["10001","10001","10001","10101","10101","11011","10001"],
    "x": ["10001","10001","01010","00100","01010","10001","10001"],
    "y": ["10001","10001","01010","00100","00100","00100","00100"],
    "z": ["11111","00001","00010","00100","01000","10000","11111"],
    "_": ["00000","00000","00000","00000","00000","00000","11111"],
    "0": ["01110","10011","10101","10101","11001","10001","01110"],
    "1": ["00100","01100","00100","00100","00100","00100","01110"],
    "2": ["01110","10001","00001","00110","01000","10000","11111"],
    "3": ["11110","00001","00001","01110","00001","00001","11110"],
    " ": ["00000","00000","00000","00000","00000","00000","00000"],
}


def draw_text(rgba, gw, gh, x0, y0, text, scale=2, color=(215, 225, 240)):
    cx = x0
    for ch in text.lower():
        glyph = FONT_5X7.get(ch, FONT_5X7[" "])
        for gy, row in enumerate(glyph):
            for gx, bit in enumerate(row):
                if bit == "1":
                    for sy in range(scale):
                        py = y0 + gy * scale + sy
                        if not (0 <= py < gh):
                            continue
                        for sx in range(scale):
                            px = cx + gx * scale + sx
                            if 0 <= px < gw:
                                gi = (py * gw + px) * 4
                                rgba[gi], rgba[gi + 1], rgba[gi + 2] = color
        cx += 6 * scale


def render_contact_sheet(specs, out_path):
    """Render all animations (dark bg, row labels, green hitbox guides, red pivot crosshairs)."""
    names = list(specs.keys())
    max_cols = max(len(sp["frames"]) for sp in specs.values())
    label_w = 210
    cell_w, cell_h = 190, 140
    gw = label_w + max_cols * cell_w
    gh = len(names) * cell_h
    rgba = bytearray(gw * gh * 4)

    for y in range(gh):
        row_band = (y // cell_h) % 2
        bg = (22, 26, 36) if row_band == 0 else (30, 35, 48)
        is_hb = (y % cell_h) == 0
        r0 = y * gw * 4
        for x in range(gw):
            is_vb = (x == label_w) or (x > label_w and (x - label_w) % cell_w == 0)
            i = r0 + x * 4
            if is_hb or is_vb:
                rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3] = 58, 66, 86, 255
            elif x < label_w:
                rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3] = 18, 21, 30, 255
            else:
                rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3] = bg[0], bg[1], bg[2], 255

    for r_idx, name in enumerate(names):
        sp = specs[name]
        cw, ch = sp["w"], sp["h"]
        px, py = sp["pivot"]
        scale = min((cell_w - 16) / cw, (cell_h - 16) / ch)
        dw = max(1, int(cw * scale))
        dh = max(1, int(ch * scale))
        ox_pad = (cell_w - dw) // 2
        oy_pad = (cell_h - dh) // 2
        piv_dx = int(px * scale)
        piv_dy = int(py * scale)
        hb = sp.get("hitbox_rect")

        draw_text(rgba, gw, gh, 14, r_idx * cell_h + cell_h // 2 - 7, name, scale=2)

        for f_idx, m in enumerate(sp["frames"]):
            x0 = label_w + f_idx * cell_w + ox_pad
            y0 = r_idx * cell_h + oy_pad
            # Draw subtle canvas box outline
            for bx in range(dw):
                for by in (0, dh - 1):
                    gi = ((y0 + by) * gw + (x0 + bx)) * 4
                    rgba[gi], rgba[gi + 1], rgba[gi + 2] = 48, 56, 74
            for by in range(dh):
                for bx in (0, dw - 1):
                    gi = ((y0 + by) * gw + (x0 + bx)) * 4
                    rgba[gi], rgba[gi + 1], rgba[gi + 2] = 48, 56, 74

            # Draw optional green hitbox reference outline
            if hb is not None:
                hx0 = max(label_w + f_idx * cell_w + 1, min(label_w + (f_idx + 1) * cell_w - 2, x0 + int(hb[0] * scale)))
                hy0 = max(r_idx * cell_h + 1, min((r_idx + 1) * cell_h - 2, y0 + int(hb[1] * scale)))
                hx1 = max(label_w + f_idx * cell_w + 1, min(label_w + (f_idx + 1) * cell_w - 2, x0 + int(hb[2] * scale)))
                hy1 = max(r_idx * cell_h + 1, min((r_idx + 1) * cell_h - 2, y0 + int(hb[3] * scale)))
                for bx in range(hx0, hx1 + 1, 2):
                    for by in (hy0, hy1):
                        gi = (by * gw + bx) * 4
                        rgba[gi], rgba[gi + 1], rgba[gi + 2] = 60, 180, 95
                for by in range(hy0, hy1 + 1, 2):
                    for bx in (hx0, hx1):
                        gi = (by * gw + bx) * 4
                        rgba[gi], rgba[gi + 1], rgba[gi + 2] = 60, 180, 95

            # Blit white sprite
            ma = m.a
            for dy in range(dh):
                sy = min(ch - 1, int(dy / scale))
                srow = sy * cw
                drow = (y0 + dy) * gw * 4
                for dx in range(dw):
                    sx = min(cw - 1, int(dx / scale))
                    a = ma[srow + sx]
                    if a:
                        gi = drow + (x0 + dx) * 4
                        fa = a / 255.0
                        rgba[gi]     = int(rgba[gi]     * (1.0 - fa) + 255.0 * fa)
                        rgba[gi + 1] = int(rgba[gi + 1] * (1.0 - fa) + 255.0 * fa)
                        rgba[gi + 2] = int(rgba[gi + 2] * (1.0 - fa) + 255.0 * fa)

            # Draw red pivot crosshair
            pcx, pcy = x0 + piv_dx, y0 + piv_dy
            for k in range(-6, 7):
                if 0 <= pcx + k < gw and 0 <= pcy < gh:
                    gi = (pcy * gw + pcx + k) * 4
                    rgba[gi], rgba[gi + 1], rgba[gi + 2] = 255, 70, 70
                if 0 <= pcx < gw and 0 <= pcy + k < gh:
                    gi = ((pcy + k) * gw + pcx) * 4
                    rgba[gi], rgba[gi + 1], rgba[gi + 2] = 255, 70, 70

    write_png(out_path, gw, gh, rgba)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("clipsheet", nargs="?", default="../clipsheet.png", help="Path to source clipsheet.png")
    ap.add_argument("--out", default="Assets/AnimationEffects", help="Output directory for cs_*.png/json")
    ap.add_argument("--preview", default=None, help="Optional contact sheet preview PNG path")
    args = ap.parse_args()

    print(f"Reading {args.clipsheet}...")
    clips = extract_clips(args.clipsheet)
    print(f"Extracted {len(clips)} hand-drawn clip elements.")

    specs = build_all_animations(clips)
    for name, sp in specs.items():
        tw, th = export_sheet(args.out, sp)
        ww, wh = sp["w"] * sp["pixel_size"], sp["h"] * sp["pixel_size"]
        print(f"  {sp['sheet']:20s} ({name:15s}): atlas={tw:4d}x{th:3d}  world={ww:4.1f}x{wh:4.1f}  piv={sp['pivot']}")

    if args.preview:
        render_contact_sheet(specs, args.preview)
        print(f"Wrote contact sheet preview: {args.preview}")


if __name__ == "__main__":
    main()
