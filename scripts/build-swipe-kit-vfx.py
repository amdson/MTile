#!/usr/bin/env python3
"""Compose temporary UpSwipe and BackSwipe VFX sheets purely from existing effect sheets.

Builds both visual styles in Aseprite JSON-array format (matching Drawing/SpriteSheet.cs
and burst_wave's conventions: PPU = 4.0 -> PixelSize = 0.25, pivot slice, trimmed/packed):
  - Assets/AnimationEffects/cs_swipe_up.png / .json   (from cs_* sources)
  - Assets/AnimationEffects/fx_swipe_up.png / .json   (from matching fx_* sources)
  - Assets/AnimationEffects/cs_swipe_back.png / .json (from cs_* sources)
  - Assets/AnimationEffects/fx_swipe_back.png / .json (from matching fx_* sources)

Every visible pixel is resampled (premultiplied-alpha bilinear) directly from existing
non-swipe_* hand-drawn sheets — zero procedural shapes are drawn.

Pure Python stdlib (zlib + struct + math + json) — no Pillow required.
"""
import argparse
import json
import math
import os
import struct
import sys
import zlib


# ---------------------------------------------------------------------------
# Pure-stdlib 8-bit RGB/RGBA PNG reader & writer (from scripts/build-burst-vfx.py)
# ---------------------------------------------------------------------------

def read_png(path):
    with open(path, "rb") as fp:
        d = fp.read()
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
        if bpp == 4:
            out += line
        else:
            out += b"".join(bytes(line[k : k + 3]) + b"\xff" for k in range(0, stride, 3))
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
# Premultiplied-alpha RGBA buffer for crisp halo-free resampling & compositing
# ---------------------------------------------------------------------------

class PremulImage:
    """Premultiplied RGBA image (bytes 0..255 for pr, pg, pb, a) for clean resampling."""
    __slots__ = ("w", "h", "px", "ref_ax", "ref_ay", "ref_w", "ref_h")

    def __init__(self, w, h, px=None, ref_ax=None, ref_ay=None, ref_w=None, ref_h=None):
        self.w = w
        self.h = h
        self.px = bytearray(w * h * 4) if px is None else px
        self.ref_ax = (w - 1) * 0.5 if ref_ax is None else ref_ax
        self.ref_ay = (h - 1) * 0.5 if ref_ay is None else ref_ay
        self.ref_w = float(w) if ref_w is None else float(ref_w)
        self.ref_h = float(h) if ref_h is None else float(ref_h)

    def to_straight_rgba(self):
        w, h, src = self.w, self.h, self.px
        out = bytearray(w * h * 4)
        for i in range(0, w * h * 4, 4):
            a = src[i + 3]
            if a == 0:
                continue
            if a == 255:
                out[i] = src[i]
                out[i + 1] = src[i + 1]
                out[i + 2] = src[i + 2]
                out[i + 3] = 255
            else:
                inv = 255.0 / a
                r = int(src[i] * inv + 0.5)
                g = int(src[i + 1] * inv + 0.5)
                b = int(src[i + 2] * inv + 0.5)
                out[i] = 255 if r > 255 else r
                out[i + 1] = 255 if g > 255 else g
                out[i + 2] = 255 if b > 255 else b
                out[i + 3] = a
        return out

    def composite(
        self,
        src,
        cx,
        cy,
        tw,
        th,
        rot_deg=0.0,
        flip_x=False,
        flip_y=False,
        opacity=1.0,
        overlap_counter=None,
    ):
        """Composite `src` scaled so its canonical (ref_w, ref_h) fits (tw, th)."""
        if abs(tw) < 1e-6 or abs(th) < 1e-6 or opacity <= 0.0:
            return
        sw, sh, spx = src.w, src.h, src.px
        dw, dh, dpx = self.w, self.h, self.px
        sx = tw / src.ref_w
        sy = th / src.ref_h
        ax = src.ref_ax
        ay = src.ref_ay

        rad = math.radians(rot_deg)
        c = math.cos(rad)
        s = math.sin(rad)
        fx = -sx if flip_x else sx
        fy = -sy if flip_y else sy

        xs, ys = [], []
        for px_c, py_c in ((0.0, 0.0), (sw - 1.0, 0.0), (sw - 1.0, sh - 1.0), (0.0, sh - 1.0)):
            lx = (px_c - ax) * fx
            ly = (py_c - ay) * fy
            xs.append(cx + lx * c - ly * s)
            ys.append(cy + lx * s + ly * c)
        dx0 = max(0, int(math.floor(min(xs))) - 1)
        dx1 = min(dw, int(math.ceil(max(xs))) + 2)
        dy0 = max(0, int(math.floor(min(ys))) - 1)
        dy1 = min(dh, int(math.ceil(max(ys))) + 2)
        if dx0 >= dx1 or dy0 >= dy1:
            return

        ifx = 1.0 / fx
        ify = 1.0 / fy
        du_dx = c * ifx
        dv_dx = -s * ify
        sw1 = sw - 1
        sh1 = sh - 1
        op = opacity
        s_stride = sw * 4
        d_stride = dw * 4

        for dy in range(dy0, dy1):
            ty = dy - cy
            tx0 = dx0 - cx
            u = (tx0 * c + ty * s) * ifx + ax
            v = (-tx0 * s + ty * c) * ify + ay
            drow = dy * d_stride
            oc_row = dy * dw if overlap_counter is not None else 0
            for dx in range(dx0, dx1):
                if 0.0 <= u <= sw1 and 0.0 <= v <= sh1:
                    iu = int(u)
                    iv = int(v)
                    fu = u - iu
                    fv = v - iv
                    iu1 = iu + 1 if iu < sw1 else sw1
                    iv1 = iv + 1 if iv < sh1 else sh1
                    r0 = iv * s_stride
                    r1 = iv1 * s_stride
                    i00 = r0 + iu * 4
                    i10 = r0 + iu1 * 4
                    i01 = r1 + iu * 4
                    i11 = r1 + iu1 * 4
                    w00 = (1.0 - fu) * (1.0 - fv)
                    w10 = fu * (1.0 - fv)
                    w01 = (1.0 - fu) * fv
                    w11 = fu * fv
                    sa = (
                        spx[i00 + 3] * w00
                        + spx[i10 + 3] * w10
                        + spx[i01 + 3] * w01
                        + spx[i11 + 3] * w11
                    ) * op
                    if sa > 0.5:
                        sr = (
                            spx[i00] * w00
                            + spx[i10] * w10
                            + spx[i01] * w01
                            + spx[i11] * w11
                        ) * op
                        sg = (
                            spx[i00 + 1] * w00
                            + spx[i10 + 1] * w10
                            + spx[i01 + 1] * w01
                            + spx[i11 + 1] * w11
                        ) * op
                        sb = (
                            spx[i00 + 2] * w00
                            + spx[i10 + 2] * w10
                            + spx[i01 + 2] * w01
                            + spx[i11 + 2] * w11
                        ) * op
                        di = drow + dx * 4
                        inv_sa = 1.0 - sa / 255.0
                        nr = int(sr + dpx[di] * inv_sa + 0.5)
                        ng = int(sg + dpx[di + 1] * inv_sa + 0.5)
                        nb = int(sb + dpx[di + 2] * inv_sa + 0.5)
                        na = int(sa + dpx[di + 3] * inv_sa + 0.5)
                        dpx[di] = 255 if nr > 255 else nr
                        dpx[di + 1] = 255 if ng > 255 else ng
                        dpx[di + 2] = 255 if nb > 255 else nb
                        dpx[di + 3] = 255 if na > 255 else na
                        if overlap_counter is not None and sa >= 48.0:
                            overlap_counter[oc_row + dx] += 1
                u += du_dx
                v += dv_dx


# ---------------------------------------------------------------------------
# Source sheet loader with canonical peak-frame bounding box normalization
# ---------------------------------------------------------------------------

def load_sheet_frames(effects_dir, sheet_name, peak_frame_idx, alpha_thresh=24):
    """Load all frames of an existing Aseprite sheet as cropped PremulImage objects,
    sharing a canonical anchor & reference size computed from `peak_frame_idx` so that:
      - Frames 0..N-1 preserve their exact authored motion relative to each other.
      - Matching cs_* and fx_* sheets map to identical layout boxes when composited.
    """
    if "swipe_" in sheet_name:
        sys.exit(f"Refusing to use rejected swipe_ sheet as source: {sheet_name}")
    jpath = os.path.join(effects_dir, f"{sheet_name}.json")
    with open(jpath) as fp:
        doc = json.load(fp)
    ppath = os.path.join(effects_dir, doc["meta"]["image"])
    aw, ah, apx = read_png(ppath)

    raw_frames = []
    peak_bb = None
    for idx, f in enumerate(doc["frames"]):
        fr = f["frame"]
        sss = f["spriteSourceSize"]
        fx, fy, fw, fh = fr["x"], fr["y"], fr["w"], fr["h"]
        ox, oy = sss["x"], sss["y"]

        # Find tight non-transparent bounds inside this frame
        minx, miny, maxx, maxy = fw, fh, -1, -1
        for y in range(fh):
            srow = (fy + y) * aw * 4
            for x in range(fw):
                if apx[srow + (fx + x) * 4 + 3] >= alpha_thresh:
                    if x < minx: minx = x
                    if x > maxx: maxx = x
                    if y < miny: miny = y
                    if y > maxy: maxy = y
        if maxx < minx:
            minx, miny, maxx, maxy = 0, 0, fw - 1, fh - 1

        # Pad by 1 px within frame bounds to preserve edge AA
        cx0 = max(0, minx - 1)
        cy0 = max(0, miny - 1)
        cx1 = min(fw, maxx + 2)
        cy1 = min(fh, maxy + 2)
        cw, ch = cx1 - cx0, cy1 - cy0

        pbuf = bytearray(cw * ch * 4)
        for y in range(ch):
            srow = (fy + cy0 + y) * aw * 4
            drow = y * cw * 4
            for x in range(cw):
                si = srow + (fx + cx0 + x) * 4
                a = apx[si + 3]
                if a:
                    di = drow + x * 4
                    if a == 255:
                        pbuf[di] = apx[si]
                        pbuf[di + 1] = apx[si + 1]
                        pbuf[di + 2] = apx[si + 2]
                        pbuf[di + 3] = 255
                    else:
                        fa = a / 255.0
                        pbuf[di] = int(apx[si] * fa + 0.5)
                        pbuf[di + 1] = int(apx[si + 1] * fa + 0.5)
                        pbuf[di + 2] = int(apx[si + 2] * fa + 0.5)
                        pbuf[di + 3] = a

        # Canvas coordinates of the tight visible bbox and cropped buffer origin
        vis_bb = (ox + minx, oy + miny, ox + maxx + 1, oy + maxy + 1)
        buf_origin = (ox + cx0, oy + cy0)
        if idx == peak_frame_idx:
            peak_bb = vis_bb
        raw_frames.append((cw, ch, pbuf, buf_origin))

    rx0, ry0, rx1, ry1 = peak_bb
    ref_w = float(rx1 - rx0)
    ref_h = float(ry1 - ry0)
    ref_cx = (rx0 + rx1) * 0.5
    ref_cy = (ry0 + ry1) * 0.5

    images = []
    for cw, ch, pbuf, (bx, by) in raw_frames:
        images.append(
            PremulImage(
                cw,
                ch,
                pbuf,
                ref_ax=ref_cx - bx,
                ref_ay=ref_cy - by,
                ref_w=ref_w,
                ref_h=ref_h,
            )
        )
    return images


def load_kit_sources(effects_dir, style):
    """Load matching cs_* or fx_* source sheets for a given style ('cs' or 'fx')."""
    if style == "cs":
        specs = {
            "slash_crescent": ("cs_slash_crescent", 2),
            "slash_heavy":    ("cs_slash_heavy",    2),
            "clank_blunt":    ("cs_clank_blunt",    1),
            "stab_streak":    ("cs_stab_streak",    2),
        }
    else:
        specs = {
            "slash_crescent": ("fx_slash_b",      1),
            "slash_heavy":    ("fx_slash_heavy",  1),
            "clank_blunt":    ("fx_clank_blunt",  1),
            "stab_streak":    ("fx_stab_v4c",     1),
        }
    return {key: load_sheet_frames(effects_dir, name, peak) for key, (name, peak) in specs.items()}


# Map abstract animation stage -> concrete frame index for cs vs fx sheets
STAGE_MAP = {
    "slash_crescent": {
        # 6-stage lifecycle: emerge, expand, peak, thin, erode, wisps
        # Note: fx_slash_b f0 is a thin top-tip only, so stage 0 uses f1 at compact scale for clean silhouette
        "cs": [0, 1, 2, 3, 4, 5],
        "fx": [1, 1, 1, 2, 3, 3],
    },
    "slash_heavy": {
        "cs": [0, 1, 2, 3, 4, 5],
        "fx": [0, 1, 1, 2, 3, 3],
    },
    "clank_blunt": {
        "cs": [0, 1, 2, 3],
        "fx": [0, 1, 2, 3],
    },
    "stab_streak": {
        "cs": [0, 1, 2, 3],
        "fx": [0, 1, 2, 3],
    },
}


# ---------------------------------------------------------------------------
# Shared animation timing & scale conventions (matching burst_wave)
# Working resolution: PPU = 4.0 -> PixelSize = 0.25 world px / art px
# 10 frames = 300 ms (18 ticks @ 60 Hz), fullest peak at frames 3-4 (0-indexed 3..4)
# ---------------------------------------------------------------------------

PPU = 4.0
DURS_MS = [17, 17, 25, 33, 34, 33, 33, 36, 36, 36]  # 10 frames = 300 ms


# ---------------------------------------------------------------------------
# UP-SWIPE (blasting toward -Y, pivot at fists = 10 px above body centre)
# Hit box: X in [-24, +24], Y in [-44, +6] world px relative to pivot.
# Body circle: centre (0, +10), R = 12 world px.
# ---------------------------------------------------------------------------

UP_W, UP_H = 264, 264   # 66 x 66 world px
UP_PX, UP_PY = 132, 212 # 53 world px above pivot, 13 world px below pivot


def swipe_up_plan():
    """Return list of 10 frame recipes; each item is:
    (key, stage, wx, wy, w_tw, w_th, rot_deg, flip_x, flip_y, opacity)
    where wx, wy, w_tw, w_th are in WORLD px relative to pivot (0, 0).
    """
    frames = [[] for _ in range(10)]

    # 1) Fist-snap starburst right at the fists (clank_blunt rotated 90 deg -> wide horizontal snap)
    #    Active frames 0..4, occupies roughly Y in [-6, +6], X in [-13, +13].
    fist_snap = [
        # (frame, stage, wy,  w_tw, w_th, op)  -- rotated 90 deg so w_th=horiz width, w_tw=vert height
        (0, 0, +1.0,  9.2, 19.5, 1.00),
        (1, 1, +0.5, 11.5, 25.0, 1.00),
        (2, 2,  0.0, 12.0, 26.5, 0.96),
        (3, 2, -0.5, 12.5, 27.0, 0.72),
        (4, 3, -1.5, 11.0, 23.0, 0.56),
    ]
    for fi, st, wy, tw, th, op in fist_snap:
        frames[fi].append(("clank_blunt", st, 0.0, wy, tw, th, 90.0, False, False, op))

    # 2) Upward force lance up the open center channel (stab_streak rotated -90 deg)
    #    Active frames 1..6, occupies X in [-4, +4], Y in [-8, -25].
    lance = [
        # (frame, stage, wy,    w_tw, w_th, op)  -- rotated -90 deg so w_tw=vert length, w_th=horiz width
        (1, 0, -12.0, 12.0, 4.4, 0.95),
        (2, 1, -14.8, 15.5, 6.8, 1.00),
        (3, 2, -16.8, 16.5, 7.6, 1.00),
        (4, 2, -18.4, 16.5, 7.2, 0.92),
        (5, 3, -21.2, 15.5, 6.2, 0.72),
        (6, 3, -23.5, 14.5, 5.5, 0.44),
    ]
    for fi, st, wy, tw, th, op in lance:
        frames[fi].append(("stab_streak", st, 0.0, wy, tw, th, -90.0, False, False, op))

    # 3) Twin mirrored side-wing slashes (slash_crescent, sweeping outward-and-up at +/-36..48 deg)
    #    Active frames 1..7, flanks X in [+/-9, +/-24], Y in [-9, -25].
    wings = [
        # (frame, stage, wx,   wy,    w_tw, w_th, angle, op)
        (1, 0, 12.5, -13.0, 10.5,  9.0, 36.0, 0.92),
        (2, 1, 14.5, -15.0, 14.0, 12.0, 38.0, 1.00),
        (3, 2, 16.0, -16.8, 16.5, 14.0, 40.0, 1.00),
        (4, 2, 17.2, -18.4, 17.0, 14.5, 42.0, 0.96),
        (5, 3, 18.2, -20.2, 16.5, 14.0, 44.0, 0.88),
        (6, 4, 19.2, -21.8, 15.6, 13.4, 46.0, 0.74),
        (7, 5, 20.2, -23.4, 14.6, 12.6, 48.0, 0.58),
    ]
    for fi, st, wx, wy, tw, th, ang, op in wings:
        # Right wing: bows up-and-right (-ang)
        frames[fi].append(("slash_crescent", st, +wx, wy, tw, th, -ang, False, False, op))
        # Left wing: exact horizontal mirror (+ang, flip_x=True)
        frames[fi].append(("slash_crescent", st, -wx, wy, tw, th, +ang, True, False, op))

    # 4) Big overarching crown slash across the top (slash_heavy rotated -94 deg, flip_y=True ->
    #    sits level across the top ceiling while leaning its thick crest slightly toward +X facing)
    #    Staggered +1 frame after the wings (frames 2..9), caps X in [-22.5, +22.5], Y in [-27, -44].
    crown = [
        # (frame, stage, wy,    w_tw, w_th, op)  -- rotated ~-90 deg: w_tw=vert depth, w_th=horiz span
        (2, 1, -29.0, 13.2, 33.0, 0.94),
        (3, 2, -33.0, 16.2, 40.5, 1.00),
        (4, 2, -34.8, 17.0, 43.2, 1.00),
        (5, 3, -36.2, 16.5, 44.0, 0.94),
        (6, 3, -37.5, 16.0, 44.2, 0.86),
        (7, 4, -38.6, 15.5, 44.0, 0.78),
        (8, 4, -39.5, 15.0, 43.5, 0.72),
        (9, 5, -40.2, 14.2, 42.5, 0.48),
    ]
    for fi, st, wy, tw, th, op in crown:
        frames[fi].append(("slash_heavy", st, 0.0, wy, tw, th, -82.0, False, True, op))

    return frames


# ---------------------------------------------------------------------------
# BACK-SWIPE (blasting toward +X, pivot at fists = 6 px ahead of body centre)
# Sweet spot: X in [-10, +13], Y in [-14, +14] world px relative to pivot.
# Outer hit box: X in [-6, +41], Y in [-15, +15] world px relative to pivot.
# Body circle: centre (-6, 0), R = 12 world px.
# ---------------------------------------------------------------------------

BACK_W, BACK_H = 264, 192   # 66 x 48 world px
BACK_PX, BACK_PY = 64, 96   # 16 world px behind pivot, 50 world px ahead of pivot


def swipe_back_plan():
    """Return list of 10 frame recipes in pivot-relative WORLD px."""
    frames = [[] for _ in range(10)]

    # 1) Sweet-spot fist snap right at the fists (clank_blunt upright, X in [-4, +7], Y in [-12, +12])
    sweet = [
        # (frame, stage, wx,   w_tw, w_th, op)
        (0, 0, +0.5,  9.5, 19.0, 1.00),
        (1, 1, +1.5, 11.2, 23.5, 1.00),
        (2, 1, +2.0, 11.6, 24.5, 0.96),
        (3, 2, +2.5, 12.0, 25.5, 0.86),
        (4, 2, +3.0, 12.0, 25.5, 0.58),
        (5, 3, +3.5,  9.5, 22.0, 0.50),
    ]
    for fi, st, wx, tw, th, op in sweet:
        frames[fi].append(("clank_blunt", st, wx, 0.0, tw, th, 0.0, False, False, op))

    # 2) Centre-line thrust streak bridging the fist snap into the hollow belly of the mid crescent
    #    Active frames 1..5, compact X in [+7, +18], Y in [-3.5, +3.5].
    streak = [
        # (frame, stage, wx,   w_tw, w_th, op)
        (1, 0, +10.5,  9.5, 3.6, 0.95),
        (2, 1, +12.2, 12.0, 5.6, 1.00),
        (3, 2, +13.2, 13.0, 6.2, 1.00),
        (4, 2, +14.8, 12.8, 5.8, 0.86),
        (5, 3, +16.8, 12.0, 5.0, 0.58),
    ]
    for fi, st, wx, tw, th, op in streak:
        frames[fi].append(("stab_streak", st, wx, 0.0, tw, th, 0.0, False, False, op))

    # 3) Mid stepping crescent (slash_crescent, bowing +X, +1 frame delay -> frames 1..7)
    #    Steps out across X in [+13, +27], Y in [-12, +12].
    mid_arc = [
        # (frame, stage, wx,    w_tw, w_th, op)
        (1, 0, +15.0,  9.0, 16.5, 0.92),
        (2, 1, +17.5, 12.0, 21.5, 1.00),
        (3, 2, +20.0, 13.2, 23.6, 1.00),
        (4, 3, +21.8, 13.2, 24.0, 0.94),
        (5, 3, +23.5, 12.8, 23.6, 0.82),
        (6, 4, +25.0, 12.2, 22.8, 0.68),
        (7, 5, +26.5, 11.6, 21.5, 0.58),
    ]
    for fi, st, wx, tw, th, op in mid_arc:
        frames[fi].append(("slash_crescent", st, wx, 0.0, tw, th, 0.0, False, False, op))

    # 4) Outer large shock crescent (slash_heavy, bowing +X, +2 frames delay -> frames 2..9)
    #    Bigger than mid_arc, eases out cleanly right at X ~ +41 (47 px from body), Y in [-15, +15].
    outer_arc = [
        # (frame, stage, wx,    w_tw, w_th, op)
        (2, 1, +30.0, 13.0, 25.5, 0.92),
        (3, 2, +33.0, 14.8, 28.8, 1.00),
        (4, 2, +35.0, 15.5, 30.0, 1.00),
        (5, 3, +36.6, 15.2, 30.2, 0.94),
        (6, 3, +37.8, 14.8, 30.2, 0.86),
        (7, 4, +38.8, 14.2, 29.8, 0.78),
        (8, 4, +39.6, 13.8, 29.2, 0.72),
        (9, 5, +40.2, 13.2, 28.5, 0.48),
    ]
    for fi, st, wx, tw, th, op in outer_arc:
        frames[fi].append(("slash_heavy", st, wx, 0.0, tw, th, 0.0, False, False, op))

    return frames


# ---------------------------------------------------------------------------
# Rendering, overlap diagnostics, Aseprite JSON export & contact preview
# ---------------------------------------------------------------------------

def render_animation(plan, sources, style, canvas_w, canvas_h, piv_x, piv_y):
    rgba_frames = []
    overlap_stats = []
    for fi, items in enumerate(plan):
        canvas = PremulImage(canvas_w, canvas_h)
        oc = bytearray(canvas_w * canvas_h)
        for key, stage, wx, wy, w_tw, w_th, rot_deg, flip_x, flip_y, op in items:
            src_idx = STAGE_MAP[key][style][stage]
            src_img = sources[key][src_idx]
            canvas.composite(
                src_img,
                cx=piv_x + wx * PPU,
                cy=piv_y + wy * PPU,
                tw=w_tw * PPU,
                th=w_th * PPU,
                rot_deg=rot_deg,
                flip_x=flip_x,
                flip_y=flip_y,
                opacity=op,
                overlap_counter=oc,
            )
        ov_px = sum(1 for v in oc if v >= 2)
        tot_px = sum(1 for v in oc if v >= 1)
        overlap_stats.append((fi, ov_px, tot_px))
        rgba_frames.append(canvas.to_straight_rgba())
    return rgba_frames, overlap_stats


def rgba_bbox(rgba, w, h, thresh=6):
    minx, miny, maxx, maxy = w, h, -1, -1
    for y in range(h):
        row = y * w * 4
        for x in range(w):
            if rgba[row + x * 4 + 3] >= thresh:
                if x < minx: minx = x
                if x > maxx: maxx = x
                if y < miny: miny = y
                if y > maxy: maxy = y
    if maxx < minx:
        return None
    return (minx, miny, maxx + 1, maxy + 1)


def export_sheet(out_dir, sheet_name, rgba_frames, canvas_w, canvas_h, piv_x, piv_y):
    trimmed = []
    for buf in rgba_frames:
        bb = rgba_bbox(buf, canvas_w, canvas_h, thresh=6)
        if bb is None:
            bb = (piv_x - 1, piv_y - 1, piv_x + 1, piv_y + 1)
        x0, y0, x1, y1 = bb
        cw, ch = x1 - x0, y1 - y0
        crop = bytearray(cw * ch * 4)
        for y in range(ch):
            src = ((y0 + y) * canvas_w + x0) * 4
            dst = y * cw * 4
            crop[dst : dst + cw * 4] = buf[src : src + cw * 4]
        trimmed.append((x0, y0, cw, ch, crop))

    pad = 2
    total_w = pad + sum(t[2] + pad for t in trimmed)
    total_h = pad * 2 + max(t[3] for t in trimmed)
    atlas = bytearray(total_w * total_h * 4)

    frame_entries = []
    cur_x = pad
    for i, (ox, oy, tw, th, tbuf) in enumerate(trimmed):
        for y in range(th):
            dst = ((pad + y) * total_w + cur_x) * 4
            src = y * tw * 4
            atlas[dst : dst + tw * 4] = tbuf[src : src + tw * 4]
        frame_entries.append({
            "filename": f"{sheet_name} {i}",
            "frame": {"x": cur_x, "y": pad, "w": tw, "h": th},
            "rotated": False,
            "trimmed": True,
            "spriteSourceSize": {"x": ox, "y": oy, "w": tw, "h": th},
            "sourceSize": {"w": canvas_w, "h": canvas_h},
            "duration": DURS_MS[i],
        })
        cur_x += tw + pad

    png_file = f"{sheet_name}.png"
    json_file = f"{sheet_name}.json"
    write_png(os.path.join(out_dir, png_file), total_w, total_h, atlas)

    doc = {
        "frames": frame_entries,
        "meta": {
            "app": "scripts/build-swipe-kit-vfx.py",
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
                            "bounds": {"x": piv_x, "y": piv_y, "w": 1, "h": 1},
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


def render_contact_sheet(
    rgba_frames,
    canvas_w,
    canvas_h,
    piv_x,
    piv_y,
    body_offset_world,
    hitboxes_world,
    out_path,
    cell_margin_world=(4.0, 4.0, 4.0, 4.0),
):
    """Render all frames in a single row at 4 px/world-px (1:1 nearest-neighbour of PPU=4 art)
    on #2a2f3a with a small pivot cross, body circle (R=12 world px), and faint hitbox outline(s).
    """
    # Compute preview cell bounds in world coords relative to pivot so canvas + body + hitboxes all fit
    min_wx = -piv_x / PPU
    max_wx = (canvas_w - piv_x) / PPU
    min_wy = -piv_y / PPU
    max_wy = (canvas_h - piv_y) / PPU

    bx, by = body_offset_world
    min_wx = min(min_wx, bx - 12.0)
    max_wx = max(max_wx, bx + 12.0)
    min_wy = min(min_wy, by - 12.0)
    max_wy = max(max_wy, by + 12.0)
    for (hx0, hy0, hx1, hy1, _col) in hitboxes_world:
        min_wx = min(min_wx, hx0)
        max_wx = max(max_wx, hx1)
        min_wy = min(min_wy, hy0)
        max_wy = max(max_wy, hy1)

    ml, mt, mr, mb = cell_margin_world
    min_wx -= ml
    min_wy -= mt
    max_wx += mr
    max_wy += mb

    # Scale: 4 preview px per world px (nearest-neighbour 1:1 with PPU=4 art pixels)
    scale_w = 4.0
    cell_w = int(math.ceil((max_wx - min_wx) * scale_w))
    cell_h = int(math.ceil((max_wy - min_wy) * scale_w))
    n = len(rgba_frames)
    gw = n * cell_w
    gh = cell_h
    rgba = bytearray(gw * gh * 4)

    # Background #2a2f3a (42, 47, 58) with subtle cell divider lines
    bg_r, bg_g, bg_b = 0x2A, 0x2F, 0x3A
    for y in range(gh):
        row = y * gw * 4
        for x in range(gw):
            di = row + x * 4
            if x % cell_w == 0:
                rgba[di], rgba[di + 1], rgba[di + 2], rgba[di + 3] = 58, 65, 80, 255
            else:
                rgba[di], rgba[di + 1], rgba[di + 2], rgba[di + 3] = bg_r, bg_g, bg_b, 255

    def blend_px(gx, gy, col, alpha=1.0):
        if 0 <= gx < gw and 0 <= gy < gh:
            di = (gy * gw + gx) * 4
            inv = 1.0 - alpha
            rgba[di] = int(rgba[di] * inv + col[0] * alpha)
            rgba[di + 1] = int(rgba[di + 1] * inv + col[1] * alpha)
            rgba[di + 2] = int(rgba[di + 2] * inv + col[2] * alpha)

    def draw_dashed_rect(x0, y0, x1, y1, col, alpha=0.55):
        ix0, iy0, ix1, iy1 = int(round(x0)), int(round(y0)), int(round(x1)), int(round(y1))
        for px in range(ix0, ix1 + 1):
            if ((px - ix0) // 3) % 2 == 0:
                blend_px(px, iy0, col, alpha)
                blend_px(px, iy1, col, alpha)
        for py in range(iy0, iy1 + 1):
            if ((py - iy0) // 3) % 2 == 0:
                blend_px(ix0, py, col, alpha)
                blend_px(ix1, py, col, alpha)

    for fi, buf in enumerate(rgba_frames):
        ox = fi * cell_w
        pcx = ox + (-min_wx) * scale_w
        pcy = (-min_wy) * scale_w

        # Faint body circle (R = 12 world px)
        bcx = pcx + bx * scale_w
        bcy = pcy + by * scale_w
        br = 12.0 * scale_w
        steps = max(72, int(math.tau * br))
        for k in range(steps):
            a = k / steps * math.tau
            blend_px(int(round(bcx + math.cos(a) * br)), int(round(bcy + math.sin(a) * br)), (120, 130, 150), 0.70)

        # Faint hit box outline(s)
        for (hx0, hy0, hx1, hy1, col) in hitboxes_world:
            draw_dashed_rect(
                pcx + hx0 * scale_w,
                pcy + hy0 * scale_w,
                pcx + hx1 * scale_w,
                pcy + hy1 * scale_w,
                col,
                alpha=0.55,
            )

        # Blit art frame 1:1 (nearest-neighbour at PPU = scale_w = 4.0)
        fx0 = int(round(pcx - piv_x))
        fy0 = int(round(pcy - piv_y))
        for y in range(canvas_h):
            gy = fy0 + y
            if not (0 <= gy < gh):
                continue
            srow = y * canvas_w * 4
            drow = gy * gw * 4
            for x in range(canvas_w):
                gx = fx0 + x
                if not (ox <= gx < ox + cell_w):
                    continue
                si = srow + x * 4
                a = buf[si + 3]
                if a:
                    fa = a / 255.0
                    inv = 1.0 - fa
                    di = drow + gx * 4
                    rgba[di] = int(rgba[di] * inv + buf[si] * fa)
                    rgba[di + 1] = int(rgba[di + 1] * inv + buf[si + 1] * fa)
                    rgba[di + 2] = int(rgba[di + 2] * inv + buf[si + 2] * fa)

        # Small cross at the pivot
        ipc, ipy = int(round(pcx)), int(round(pcy))
        for k in range(-5, 6):
            blend_px(ipc + k, ipy, (255, 85, 85), 0.90)
            blend_px(ipc, ipy + k, (255, 85, 85), 0.90)

    write_png(out_path, gw, gh, rgba)
    return gw, gh


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--out", default="Assets/AnimationEffects", help="Effects directory")
    ap.add_argument(
        "--preview-dir",
        default=".probe/swipe_kit_preview",
        help="Directory for preview contact sheets",
    )
    args = ap.parse_args()

    up_plan = swipe_up_plan()
    back_plan = swipe_back_plan()

    # Up-swipe guide geometry (pivot-relative world px)
    up_body = (0.0, +10.0)
    up_hitboxes = [(-24.0, -44.0, +24.0, +6.0, (95, 200, 130))]

    # Back-swipe guide geometry (pivot-relative world px)
    back_body = (-6.0, 0.0)
    back_hitboxes = [
        (-6.0, -15.0, +41.0, +15.0, (95, 200, 130)),   # outer hit box (~47 px reach from body, 30 px tall)
        (-10.0, -14.0, +13.0, +14.0, (235, 185, 85)),  # close sweet spot (~19 px from body)
    ]

    for style in ("cs", "fx"):
        sources = load_kit_sources(args.out, style)

        # UP-SWIPE
        up_frames, up_ov = render_animation(up_plan, sources, style, UP_W, UP_H, UP_PX, UP_PY)
        uw, uh = export_sheet(args.out, f"{style}_swipe_up", up_frames, UP_W, UP_H, UP_PX, UP_PY)
        ov_str = " ".join(f"f{fi}:{ov}/{tot}" for fi, ov, tot in up_ov)
        print(f"{style}_swipe_up:   atlas={uw}x{uh} canvas={UP_W}x{UP_H} piv=({UP_PX},{UP_PY}) overlap=[{ov_str}]")

        # BACK-SWIPE
        back_frames, back_ov = render_animation(back_plan, sources, style, BACK_W, BACK_H, BACK_PX, BACK_PY)
        bw, bh = export_sheet(args.out, f"{style}_swipe_back", back_frames, BACK_W, BACK_H, BACK_PX, BACK_PY)
        ov_str = " ".join(f"f{fi}:{ov}/{tot}" for fi, ov, tot in back_ov)
        print(f"{style}_swipe_back: atlas={bw}x{bh} canvas={BACK_W}x{BACK_H} piv=({BACK_PX},{BACK_PY}) overlap=[{ov_str}]")

        if args.preview_dir:
            suffix = "" if style == "fx" else "_cs"
            p_up = os.path.join(args.preview_dir, f"preview_up{suffix}.png")
            pw, ph = render_contact_sheet(
                up_frames, UP_W, UP_H, UP_PX, UP_PY, up_body, up_hitboxes, p_up
            )
            print(f"  preview: {p_up} ({pw}x{ph})")
            p_back = os.path.join(args.preview_dir, f"preview_back{suffix}.png")
            pw, ph = render_contact_sheet(
                back_frames, BACK_W, BACK_H, BACK_PX, BACK_PY, back_body, back_hitboxes, p_back
            )
            print(f"  preview: {p_back} ({pw}x{ph})")


if __name__ == "__main__":
    main()
