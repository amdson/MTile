#!/usr/bin/env python3
"""Art exploration generator for Up-Swipe and Back-Swipe force-blast VFX.

Generates 6 distinct candidate animations (3 up-swipe, 3 back-swipe), each in:
  - fx_<name>.png / .json   : Two-tone cel style (#FFFFFF + #B8CDE0)
  - cs_<name>.png / .json   : Hand-drawn white clipsheet style (#FFFFFF ink)
  - preview_<name>.png      : Contact sheet of all fx_ frames on #2a2f3a with pivot & hitbox

Conventions match Assets/AnimationEffects/fx_burst_wave.* and cs_burst_wave.*:
  - Working resolution: PPU = 4.0 (4 art px = 1 world px -> PixelSize = 0.25, meta.scale = "1")
  - Aseprite JSON array format compatible with Drawing/SpriteSheet.cs
  - Pure Python stdlib (zlib + struct + math) — no Pillow required.
"""
import argparse
import json
import math
import os
import struct
import zlib

TWO_PI = math.pi * 2.0
PPU = 4.0  # matches build-burst-vfx.py (PixelSize = 0.25 world px / art px)

# Attack geometry in world px relative to pivot (pivot = fists' release point = body + R * dir, R = 12):
#   UP-SWIPE:   blasts toward -Y. Body centre at (0, +12).
#               Hit box: 48 px wide (x in [-24, +24]), 4..54 px above body -> y in [-42, +8] from pivot.
#   BACK-SWIPE: blasts toward +X. Body centre at (-12, 0).
#               Outer hit box: x in [-12, +35.25], y in [-15.75, +15.75] (reaches 47.25 px from body).
#               Sweet spot:    x in [-15.6, +7.2],  y in [-14.4, +14.4]  (reaches 19.2 px from body).

UP_W, UP_H = 288, 304       # 72 x 76 world px
UP_PX, UP_PY = 144, 208     # pivot at (36, 52) world px

BACK_W, BACK_H = 288, 224   # 72 x 56 world px
BACK_PX, BACK_PY = 96, 112  # pivot at (24, 28) world px


# ---------------------------------------------------------------------------
# Pure-stdlib PNG writer
# ---------------------------------------------------------------------------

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
# Math helpers
# ---------------------------------------------------------------------------

def clamp(v, lo=0.0, hi=1.0):
    return lo if v < lo else hi if v > hi else v


def lerp(a, b, t):
    return a + (b - a) * t


def smoothstep(e0, e1, x):
    if e1 == e0:
        return 1.0 if x >= e1 else 0.0
    t = clamp((x - e0) / (e1 - e0))
    return t * t * (3.0 - 2.0 * t)


def ease_out_quad(t):
    t = clamp(t)
    return 1.0 - (1.0 - t) ** 2


def ease_out_cubic(t):
    t = clamp(t)
    return 1.0 - (1.0 - t) ** 3


def hash1(n):
    x = math.sin(n * 127.1 + 311.7) * 43758.5453123
    return x - math.floor(x)


def eval_cubic(p0, p1, p2, p3, t):
    u = 1.0 - t
    u2 = u * u
    t2 = t * t
    return (
        u2 * u * p0[0] + 3.0 * u2 * t * p1[0] + 3.0 * u * t2 * p2[0] + t2 * t * p3[0],
        u2 * u * p0[1] + 3.0 * u2 * t * p1[1] + 3.0 * u * t2 * p2[1] + t2 * t * p3[1],
    )


# ---------------------------------------------------------------------------
# Fast 2x2 supersampled anti-aliased alpha Mask
# ---------------------------------------------------------------------------

class Mask:
    __slots__ = ("w", "h", "a")

    def __init__(self, w, h, a=None):
        self.w = w
        self.h = h
        self.a = bytearray(w * h) if a is None else a

    def copy(self):
        return Mask(self.w, self.h, bytearray(self.a))

    def fill_poly(self, pts, alpha=255, mode="over"):
        """Rasterize polygon with 2x2 supersampled AA.
        mode: 'over' (porter-duff source-over), 'max', or 'erase' (subtract alpha).
        """
        n = len(pts)
        if n < 3 or alpha <= 0:
            return
        xs = [p[0] for p in pts]
        ys = [p[1] for p in pts]
        x0 = max(0, int(math.floor(min(xs))))
        x1 = min(self.w - 1, int(math.ceil(max(xs))))
        y0 = max(0, int(math.floor(min(ys))))
        y1 = min(self.h - 1, int(math.ceil(max(ys))))
        if x1 < x0 or y1 < y0:
            return

        edges = []
        for k in range(n):
            ax, ay = pts[k]
            bx, by = pts[(k + 1) % n]
            if ay == by:
                continue
            if ay > by:
                ax, ay, bx, by = bx, by, ax, ay
            edges.append((ay, by, ax, (bx - ax) / (by - ay)))
        if not edges:
            return

        w = self.w
        da = self.a
        op = int(min(255, max(0, alpha)))
        op_f = op / 255.0

        for py in range(y0, y1 + 1):
            row = py * w
            span_len = x1 - x0 + 1
            cov = [0] * span_len
            for sy in (0.25, 0.75):
                y = py + sy
                hits = []
                for ay, by, ax, slope in edges:
                    if ay <= y < by:
                        hits.append(ax + (y - ay) * slope)
                nh = len(hits)
                if nh < 2:
                    continue
                if nh > 2:
                    hits.sort()
                elif hits[0] > hits[1]:
                    hits[0], hits[1] = hits[1], hits[0]
                for k in range(0, nh - 1, 2):
                    lx, rx = hits[k], hits[k + 1]
                    a0 = max(x0, int(math.ceil(lx - 0.25)))
                    a1 = min(x1, int(math.floor(rx - 0.25)))
                    for px in range(a0, a1 + 1):
                        cov[px - x0] += 1
                    b0 = max(x0, int(math.ceil(lx - 0.75)))
                    b1 = min(x1, int(math.floor(rx - 0.75)))
                    for px in range(b0, b1 + 1):
                        cov[px - x0] += 1

            if mode == "over":
                for idx, c in enumerate(cov):
                    if c == 0:
                        continue
                    i = row + x0 + idx
                    if c == 4 and op == 255:
                        da[i] = 255
                    else:
                        sa = (c * 0.25) * op_f
                        cur = da[i]
                        out = int((sa + (cur / 255.0) * (1.0 - sa)) * 255.0 + 0.5)
                        da[i] = 255 if out > 255 else out
            elif mode == "max":
                for idx, c in enumerate(cov):
                    if c == 0:
                        continue
                    val = (op * c) >> 2
                    i = row + x0 + idx
                    if val > da[i]:
                        da[i] = val
            elif mode == "erase":
                for idx, c in enumerate(cov):
                    if c == 0:
                        continue
                    i = row + x0 + idx
                    cur = da[i]
                    if cur == 0:
                        continue
                    ea = (c * 0.25) * op_f
                    da[i] = int(cur * (1.0 - ea) + 0.5)

    def erase_ellipse_w(self, px, py, cx, cy, rx, ry, rot_rad=0.0, alpha=255, steps=32):
        pts = ellipse_pts(cx, cy, rx, ry, rot_rad, steps=steps)
        self.fill_poly(to_art(pts, px, py), alpha=alpha, mode="erase")

    def erase_lobe_w(self, px, py, cx, cy, rx, ry, lobes=5, amp=0.10, phase=0.0, rot_rad=0.0, alpha=255):
        pts = lobed_puff_pts(cx, cy, rx, ry, lobes=lobes, amp=amp, phase=phase, rot_rad=rot_rad)
        self.fill_poly(to_art(pts, px, py), alpha=alpha, mode="erase")

    def dilate_shifted(self, radius=3, dx_shift=0, dy_shift=0):
        """Directional cel-rim dilation: shifts and expands mask by disk of radius."""
        w, h, src = self.w, self.h, self.a
        out = bytearray(w * h)
        r2 = radius * radius
        offsets = [
            (dx + dx_shift, dy + dy_shift)
            for dy in range(-radius, radius + 1)
            for dx in range(-radius, radius + 1)
            if dx * dx + dy * dy <= r2
        ]
        for y in range(h):
            srow = y * w
            for x in range(w):
                v = src[srow + x]
                if v < 16:
                    continue
                for ox, oy in offsets:
                    nx, ny = x + ox, y + oy
                    if 0 <= nx < w and 0 <= ny < h:
                        di = ny * w + nx
                        if v > out[di]:
                            out[di] = v
        return Mask(w, h, out)


# ---------------------------------------------------------------------------
# Graphic cel-VFX vector shape generators (coordinates in world px -> * PPU)
# ---------------------------------------------------------------------------

def to_art(pts, px, py):
    return [(px + x * PPU, py + y * PPU) for x, y in pts]


def ellipse_pts(cx, cy, rx, ry, rot_rad=0.0, steps=36):
    ca, sa = math.cos(rot_rad), math.sin(rot_rad)
    pts = []
    for i in range(steps):
        a = (i / steps) * TWO_PI
        lx = math.cos(a) * rx
        ly = math.sin(a) * ry
        pts.append((cx + lx * ca - ly * sa, cy + lx * sa + ly * ca))
    return pts


def lobed_puff_pts(cx, cy, rx, ry, lobes=5, amp=0.14, phase=0.0, rot_rad=0.0, steps=48):
    """Billowing compressed-air puff (smooth rounded cloud lobes, not spiky fire)."""
    ca, sa = math.cos(rot_rad), math.sin(rot_rad)
    pts = []
    for i in range(steps):
        a = (i / steps) * TWO_PI
        w = 1.0 + amp * (0.62 * math.sin(a * lobes + phase) + 0.38 * math.cos(a * (lobes + 2) - phase * 1.17))
        lx = math.cos(a) * rx * w
        ly = math.sin(a) * ry * w
        pts.append((cx + lx * ca - ly * sa, cy + lx * sa + ly * ca))
    return pts


def chunky_star_pts(cx, cy, r_in_x, r_in_y, r_out_x, r_out_y, rays=6, rot_rad=0.0, jitter=0.16):
    """Squat, heavy concussive compression flash star (chunky, not thin lightning)."""
    pts = []
    for k in range(rays * 2):
        a = rot_rad + (k / (rays * 2)) * TWO_PI
        ca, sa = math.cos(a), math.sin(a)
        j = 1.0 + jitter * (hash1(k * 5.7 + rot_rad * 3.1) * 2.0 - 1.0)
        if k % 2 == 0:
            pts.append((cx + ca * r_out_x * j, cy + sa * r_out_y * j))
        else:
            pts.append((cx + ca * r_in_x * j, cy + sa * r_in_y * j))
    return pts


def poly_ribbon(center_pts, half_widths_l, half_widths_r=None):
    """Build a closed polygon from a centerline and left/right half-widths."""
    if half_widths_r is None:
        half_widths_r = half_widths_l
    n = len(center_pts)
    left_pts = []
    right_pts = []
    for i in range(n):
        if i == 0:
            dx = center_pts[1][0] - center_pts[0][0]
            dy = center_pts[1][1] - center_pts[0][1]
        elif i == n - 1:
            dx = center_pts[n - 1][0] - center_pts[n - 2][0]
            dy = center_pts[n - 1][1] - center_pts[n - 2][1]
        else:
            dx = center_pts[i + 1][0] - center_pts[i - 1][0]
            dy = center_pts[i + 1][1] - center_pts[i - 1][1]
        ln = math.hypot(dx, dy)
        if ln < 1e-6:
            nx, ny = 0.0, -1.0
        else:
            nx, ny = -dy / ln, dx / ln
        cx, cy = center_pts[i]
        left_pts.append((cx + nx * half_widths_l[i], cy + ny * half_widths_l[i]))
        right_pts.append((cx - nx * half_widths_r[i], cy - ny * half_widths_r[i]))
    return left_pts + list(reversed(right_pts))


def draw_bezier_plume(mask, px, py, p0, p1, p2, p3, w_start, w_mid, w_end, alpha=255,
                      t0=0.0, t1=1.0, steps=24, mode="over"):
    """Draw a smooth, chunky curved air-plume ribbon along a cubic Bezier sub-interval [t0, t1]."""
    if t1 <= t0 + 1e-3:
        return
    pts = []
    hw = []
    for i in range(steps + 1):
        u = i / steps
        t = lerp(t0, t1, u)
        pts.append(eval_cubic(p0, p1, p2, p3, t))
        base_w = lerp(w_start, w_mid, u * 2.0) if u < 0.5 else lerp(w_mid, w_end, (u - 0.5) * 2.0)
        # Smooth organic taper at both ends (no needle hairlines, chunky rounded tips)
        tip = math.sin(math.pi * clamp(u, 0.03, 0.97)) ** 0.38
        hw.append(max(0.7, base_w * tip))
    mask.fill_poly(to_art(poly_ribbon(pts, hw), px, py), alpha=alpha, mode=mode)


def draw_curved_band(mask, px, py, cx, cy, rx, ry, ang0, ang1, thick_max, alpha=255,
                     profile_pow=0.7, notches=0, notch_depth=0.0, phase=0.0,
                     outer_wob=0.0, rot_rad=0.0, steps=36, mode="over"):
    """Draw a thick, chunky curved pressure arch/band along an elliptical arc."""
    ca_r, sa_r = math.cos(rot_rad), math.sin(rot_rad)
    outer = []
    inner = []
    for i in range(steps + 1):
        t = i / steps
        ang = lerp(ang0, ang1, t)
        prof = math.sin(math.pi * t) ** profile_pow
        thick = thick_max * prof
        if notches > 0 and prof > 0.22:
            u = t * notches + phase
            saw = abs(((u % 1.0) * 2.0) - 1.0)
            thick = max(1.2, thick - ((1.0 - saw) ** 1.9) * notch_depth * prof)
        wob = outer_wob * (0.6 * math.sin(ang * 5.0 + phase) + 0.4 * math.cos(ang * 7.0 - phase)) * prof
        ca, sa = math.cos(ang), math.sin(ang)
        ox = ca * (rx + wob)
        oy = sa * (ry + wob)
        nx, ny = ca / max(1e-3, rx), sa / max(1e-3, ry)
        nl = math.hypot(nx, ny)
        nx, ny = nx / nl, ny / nl
        ix = ox - nx * thick
        iy = oy - ny * thick
        outer.append((cx + ox * ca_r - oy * sa_r, cy + ox * sa_r + oy * ca_r))
        inner.append((cx + ix * ca_r - iy * sa_r, cy + ix * sa_r + iy * ca_r))
    poly = outer + list(reversed(inner))
    mask.fill_poly(to_art(poly, px, py), alpha=alpha, mode=mode)


def draw_persp_ring(mask, px, py, cx, cy, rx, ry, thick_x, thick_y, alpha=255,
                    rot_rad=0.0, front_bias=0.22, wob=0.0, phase=0.0, gaps=None, steps=52, mode="over"):
    """Draw a 3/4-perspective elliptical shock ring (closed or fractured into arc segments)."""
    if gaps is None:
        segs = [(0.0, math.pi + 0.06), (math.pi - 0.06, TWO_PI)]
    else:
        segs = gaps

    ca_r, sa_r = math.cos(rot_rad), math.sin(rot_rad)
    is_closed = (gaps is None)
    for a0, a1 in segs:
        if a1 <= a0 + 0.04:
            continue
        n_st = max(12, int(steps * abs(a1 - a0) / TWO_PI))
        outer = []
        inner = []
        for i in range(n_st + 1):
            t = i / n_st
            ang = lerp(a0, a1, t)
            ca, sa = math.cos(ang), math.sin(ang)
            taper = 1.0 if is_closed else (math.sin(math.pi * t) ** 0.5)
            bias = 1.0 + front_bias * ca
            dw = wob * (0.6 * math.sin(ang * 4.0 + phase) + 0.4 * math.cos(ang * 6.0 - phase))
            tx = max(0.8, thick_x * taper * bias)
            ty = max(0.8, thick_y * taper * bias)
            ox = ca * (rx + dw)
            oy = sa * (ry + dw)
            ix = ca * max(0.5, rx + dw - tx)
            iy = sa * max(0.5, ry + dw - ty)
            outer.append((cx + ox * ca_r - oy * sa_r, cy + ox * sa_r + oy * ca_r))
            inner.append((cx + ix * ca_r - iy * sa_r, cy + ix * sa_r + iy * ca_r))
        mask.fill_poly(to_art(outer + list(reversed(inner)), px, py), alpha=alpha, mode=mode)


def draw_chunky_bar(mask, px, py, x0, y0, x1, y1, w0, w1, alpha=255, bend=0.0, mode="over"):
    """Stout tapered kinetic speed-plume (slightly curved via bend, never hairline)."""
    dx, dy = x1 - x0, y1 - y0
    ln = math.hypot(dx, dy)
    if ln < 1e-4:
        return
    ux, uy = dx / ln, dy / ln
    nx, ny = -uy, ux
    p0 = (x0, y0)
    p3 = (x1, y1)
    p1 = (lerp(x0, x1, 0.33) + nx * bend, lerp(y0, y1, 0.33) + ny * bend)
    p2 = (lerp(x0, x1, 0.67) + nx * bend * 0.7, lerp(y0, y1, 0.67) + ny * bend * 0.7)
    draw_bezier_plume(mask, px, py, p0, p1, p2, p3, w0 * 0.85, max(w0, w1), w1 * 0.75, alpha=alpha, steps=14, mode=mode)


def draw_blunt_chevron_up(mask, px, py, cx, cy, half_w, arch_h, thick_nose, thick_wing,
                          alpha=255, skew=0.0, wob=0.0, phase=0.0, mode="over"):
    """Wide, blunt-nosed upward pressure dome/chevron (heavy air-wave, NOT a sharp blade)."""
    steps = 32
    outer = []
    inner = []
    for i in range(steps + 1):
        u = (i / steps) * 2.0 - 1.0  # -1..+1
        au = abs(u)
        crest = max(0.0, 1.0 - (au ** 2.35))
        dw = wob * math.sin(u * 5.0 + phase) * crest
        ox = cx + u * half_w + skew * crest
        oy = cy - crest * arch_h + dw
        t_prof = max(0.0, 1.0 - (au ** 2.6))
        thick = lerp(thick_wing, thick_nose, t_prof) * (math.sin(math.pi * (i / steps)) ** 0.42)
        ix = cx + u * (half_w * 0.94) + skew * crest * 0.7
        iy = oy + thick
        outer.append((ox, oy))
        inner.append((ix, iy))
    mask.fill_poly(to_art(outer + list(reversed(inner)), px, py), alpha=alpha, mode=mode)


def draw_blunt_chevron_right(mask, px, py, cx, cy, nose_reach, half_h, thick_nose, thick_wing,
                             alpha=255, skew_y=0.0, wob=0.0, phase=0.0, mode="over"):
    """Blunt-nosed rightward pressure bow-wave / anvil wall."""
    steps = 32
    outer = []
    inner = []
    for i in range(steps + 1):
        u = (i / steps) * 2.0 - 1.0
        au = abs(u)
        crest = max(0.0, 1.0 - (au ** 2.25))
        dw = wob * math.sin(u * 5.0 + phase) * crest
        ox = cx + crest * nose_reach + dw
        oy = cy + u * half_h + skew_y * crest
        t_prof = max(0.0, 1.0 - (au ** 2.4))
        thick = lerp(thick_wing, thick_nose, t_prof) * (math.sin(math.pi * (i / steps)) ** 0.42)
        ix = ox - thick
        iy = cy + u * (half_h * 0.94) + skew_y * crest * 0.7
        outer.append((ox, oy))
        inner.append((ix, iy))
    mask.fill_poly(to_art(outer + list(reversed(inner)), px, py), alpha=alpha, mode=mode)


def draw_wisp_curl(mask, px, py, cx, cy, rx, ry, ang0, ang1, thick, alpha=255, rot_rad=0.0):
    """Chunky curved air wisp / smoke curl (always >= 2 world px thick)."""
    draw_curved_band(mask, px, py, cx, cy, rx, ry, ang0, ang1, thick, alpha=alpha,
                     profile_pow=0.6, rot_rad=rot_rad, steps=20)


# ===========================================================================
# UP-SWIPE CANDIDATE A: "Pressure Geyser & Mushroom Cap" (12 frames)
# ===========================================================================

def build_up_a():
    """Rising column/geyser of compressed air that erupts vertically off the fists
    and blooms into a billowing, cel-shaded mushrooming pressure cap across the 48 px width.
    Continuous progressive hollowing & curl break-up with zero frame pops.
    """
    W, H, PX, PY = UP_W, UP_H, UP_PX, UP_PY
    durs = [17, 17, 33, 33, 33, 33, 33, 33, 33, 33, 33, 50]
    layers = []

    for f in range(12):
        hot = Mask(W, H)
        wake = Mask(W, H)

        if f == 0:
            # Compression flash 1: squashed bright white pressure pillow coiled at the fists
            wake.fill_poly(to_art(lobed_puff_pts(0, -1, 17.5, 9.0, lobes=6, amp=0.11, phase=0.35), PX, PY), 248)
            hot.fill_poly(to_art(lobed_puff_pts(0.5, -3, 14.5, 7.5, lobes=5, amp=0.11, phase=0.85), PX, PY), 255)
            hot.fill_poly(to_art(chunky_star_pts(0, -2, 6.5, 4.5, 16.5, 10.5, rays=6, rot_rad=0.22), PX, PY), 255)
            draw_chunky_bar(hot, PX, PY, -6.5, 6, -5.0, -12.5, 2.8, 2.0, 235, bend=-1.2)
            draw_chunky_bar(hot, PX, PY, 6.5, 6, 5.5, -11.5, 2.8, 2.0, 235, bend=1.2)

        elif f == 1:
            # Compression flash 2: pressurized eruption launching upward into squat billowing dome
            stem = [(-11, 7), (-14, -5), (-18, -17), (18, -17), (14, -5), (11, 7)]
            wake.fill_poly(to_art(stem, PX, PY), 245)
            wake.fill_poly(to_art(lobed_puff_pts(-0.5, -13, 21.5, 13.5, lobes=7, amp=0.11, phase=0.55), PX, PY), 252)
            hot.fill_poly(to_art(lobed_puff_pts(0.5, -16.5, 19.5, 12.0, lobes=6, amp=0.11, phase=1.15), PX, PY), 255)
            hot.fill_poly(to_art(chunky_star_pts(0, -12, 7.5, 8.0, 15.5, 19.0, rays=6, rot_rad=0.48), PX, PY), 255)
            draw_chunky_bar(hot, PX, PY, 0, 7, 0.5, -23, 6.0, 4.8, 255, bend=0.6)
            # Shoulder exhaust puffs
            wake.fill_poly(to_art(lobed_puff_pts(-16.5, 1.5, 7.5, 5.0, lobes=4, amp=0.12, phase=0.2), PX, PY), 238)
            wake.fill_poly(to_art(lobed_puff_pts(17.0, 2.5, 7.2, 4.8, lobes=4, amp=0.12, phase=1.7), PX, PY), 238)

        elif f in (2, 3, 4, 5, 6):
            # Continuous fluid progression from PEAK (F2-F3) through hollowing & curling (F4-F6)!
            u = (f - 2) / 4.0  # 0.0, 0.25, 0.50, 0.75, 1.0
            eu = ease_out_quad(u)
            op_w = int(lerp(252, 195, u))
            op_h = int(lerp(255, 205, u))

            cap_y = lerp(-28.0, -39.0, eu)
            cap_rx = lerp(24.0, 29.0, eu)
            cap_ry = lerp(12.2, 10.5, u)

            # 1) Vertical rising air-stem: muscular & solid on F2-F3, pinching & curving into fluid ribbons on F4-F6
            stem_bot = lerp(7.0, -14.0, eu)
            stem_top = cap_y + lerp(5.0, 10.0, u)
            if f <= 3:
                sw_b = lerp(11.5, 9.5, u * 4.0)
                sw_m = lerp(9.0, 7.2, u * 4.0)
                stem_pts = [(-sw_b, stem_bot), (-sw_m, -10), (-15.5, stem_top),
                            (15.5, stem_top), (sw_m, -10), (sw_b, stem_bot)]
                wake.fill_poly(to_art(stem_pts, PX, PY), op_w)
                # Curved rising hot flutes inside stem
                draw_bezier_plume(hot, PX, PY, (-1.0, stem_bot - 1), (-2.0, -8), (1.0, -18), (0.0, cap_y - 1),
                                  5.2 - u * 4, 5.8 - u * 3, 6.8, op_h)
                draw_bezier_plume(hot, PX, PY, (-7.0, stem_bot - 2), (-8.5, -9), (-11.0, -18), (-10.0, cap_y + 4),
                                  2.8, 3.2, 2.8, int(op_h * 0.92))
                draw_bezier_plume(hot, PX, PY, (7.0, stem_bot - 2), (8.5, -9), (10.5, -18), (9.5, cap_y + 4),
                                  2.6, 3.0, 2.6, int(op_h * 0.92))
                # Subtle organic air-cutouts flanking stem
                wake.erase_ellipse_w(PX, PY, -13.5, -6.5, 4.2, 7.5, 0.15)
                wake.erase_ellipse_w(PX, PY, 13.5, -5.5, 4.2, 7.5, -0.15)
            else:
                # Smoothly pinched turbulent vertical air-ribbons rising off the fists (NOT stiff diamonds!)
                t_s = (f - 4) / 2.0  # 0..1
                draw_bezier_plume(wake, PX, PY, (-1.0, stem_bot + 3), (-3.0, lerp(stem_bot, stem_top, 0.45)),
                                  (2.0, lerp(stem_bot, stem_top, 0.78)), (0.5, stem_top),
                                  lerp(4.6, 2.4, t_s), lerp(5.0, 2.8, t_s), lerp(3.8, 2.0, t_s), int(op_w * 0.88))
                if f == 4:
                    draw_bezier_plume(hot, PX, PY, (-0.5, stem_bot + 1), (-2.0, lerp(stem_bot, stem_top, 0.5)),
                                      (1.5, lerp(stem_bot, stem_top, 0.8)), (0.5, stem_top + 1),
                                      2.8, 3.0, 2.4, 225)
                # Flanking curling slip-ribbons drifting out & up
                for sgn, phase_o in ((-1.0, 0.0), (1.0, 2.2)):
                    x_b = sgn * lerp(8.5, 13.5, t_s)
                    x_t = sgn * lerp(12.5, 17.0, t_s)
                    draw_bezier_plume(wake, PX, PY, (x_b, stem_bot + phase_o), (x_b + sgn * 3.5, lerp(stem_bot, stem_top, 0.5)),
                                      (x_t, lerp(stem_bot, stem_top, 0.85)), (x_t - sgn * 1.5, stem_top + 4),
                                      lerp(3.0, 2.0, t_s), lerp(3.2, 2.1, t_s), 2.0, int(op_w * 0.78))

            # 2) Billowing mushroom pressure cap (same underlying geometry F2->F6, hollowed smoothly from below!)
            # Wake dome + twin rolled anvil scroll-ears (slightly asymmetric for hand-drawn feel)
            wake.fill_poly(to_art(lobed_puff_pts(0.0, cap_y + 2.5, cap_rx + 1.5, cap_ry + 2.2, lobes=7, amp=0.09, phase=0.25 + u * 1.1), PX, PY), op_w)
            scroll_x = lerp(17.0, 24.0, eu)
            scroll_y = cap_y + lerp(7.5, 9.5, eu)
            scroll_r = lerp(10.5, 8.0, u)
            wake.fill_poly(to_art(lobed_puff_pts(-scroll_x, scroll_y - 0.6, scroll_r, scroll_r * 0.82, lobes=5, amp=0.12, phase=0.4 + u), PX, PY), op_w)
            wake.fill_poly(to_art(lobed_puff_pts(scroll_x, scroll_y + 0.8, scroll_r * 0.96, scroll_r * 0.80, lobes=5, amp=0.12, phase=2.1 + u), PX, PY), op_w)

            # Hot billowing crown riding atop the cap
            hot.fill_poly(to_art(lobed_puff_pts(0.4, cap_y - 0.8, cap_rx * 0.95, cap_ry * 0.92, lobes=6, amp=0.09, phase=0.75 + u * 1.1), PX, PY), op_h)
            hot.fill_poly(to_art(ellipse_pts(-cap_rx * 0.52, cap_y - 1.5, lerp(11.5, 9.5, u), lerp(7.2, 5.2, u), -0.18), PX, PY), op_h)
            hot.fill_poly(to_art(ellipse_pts(cap_rx * 0.52, cap_y - 0.8, lerp(11.2, 9.2, u), lerp(7.0, 5.0, u), 0.18), PX, PY), op_h)

            # Progressive concave under-cap hollowing (carves out the inside smoothly from F2 -> F6!)
            # Side scroll-eyes deepen smoothly across all 5 frames
            eye_rx = lerp(5.2, 8.8, eu)
            eye_ry = lerp(4.0, 6.2, eu)
            hot.erase_ellipse_w(PX, PY, -scroll_x + 3.0, scroll_y + 0.5, eye_rx, eye_ry, 0.2)
            hot.erase_ellipse_w(PX, PY, scroll_x - 3.0, scroll_y + 1.5, eye_rx, eye_ry, -0.2)
            if f >= 3:
                # Carve wake scroll-eyes starting gently at F3, deepening into crisp curls by F5-F6
                ut = (f - 3) / 3.0  # 0.0, 0.33, 0.67, 1.0
                w_erx = lerp(3.6, 6.5, ut)
                w_ery = lerp(2.8, 5.0, ut)
                wake.erase_ellipse_w(PX, PY, -scroll_x + 3.2, scroll_y + 2.5, w_erx, w_ery, 0.2)
                wake.erase_ellipse_w(PX, PY, scroll_x - 3.2, scroll_y + 3.2, w_erx, w_ery, -0.2)
                # Central under-arch hollowing grows smoothly from F3 -> F6
                arch_rx = lerp(5.5, 19.5, ease_out_quad(ut))
                arch_ry = lerp(3.5, 9.2, ease_out_quad(ut))
                hot.erase_ellipse_w(PX, PY, 0.0, cap_y + lerp(6.0, 8.0, ut), arch_rx, arch_ry)
                if f >= 4:
                    ut2 = (f - 4) / 2.0
                    wake.erase_ellipse_w(PX, PY, 0.0, cap_y + lerp(9.5, 9.5, ut2), lerp(11.0, 18.5, ut2), lerp(5.5, 8.2, ut2))
                if f == 6:
                    # Split crown cleanly from the top edge down into 3 billowing lobes (no "eye" holes)
                    hot.erase_ellipse_w(PX, PY, -11.0, cap_y - 6.8, 4.8, 7.2)
                    hot.erase_ellipse_w(PX, PY, 11.0, cap_y - 6.2, 4.8, 7.2)
                    wake.erase_ellipse_w(PX, PY, -11.0, cap_y - 5.2, 3.8, 6.8)
                    wake.erase_ellipse_w(PX, PY, 11.0, cap_y - 4.6, 3.8, 6.8)

            # 3) Shoulder exhaust puffs drifting out and rising gently
            bx = lerp(16.0, 26.5, eu)
            by = lerp(4.5, -5.5, eu)
            brx = lerp(7.8, 3.8, u)
            bry = lerp(4.6, 2.4, u)
            wake.fill_poly(to_art(lobed_puff_pts(-bx, by, brx, bry, lobes=4, amp=0.12, phase=0.3 + u), PX, PY), int(op_w * (0.85 - 0.35 * u)))
            wake.fill_poly(to_art(lobed_puff_pts(bx, by + 1.0, brx, bry, lobes=4, amp=0.12, phase=1.8 + u), PX, PY), int(op_w * (0.85 - 0.35 * u)))

        else:
            # Smooth continuous break-up into wisps (f = 7..11) picking up directly from F6's 3-lobe split!
            t = (f - 7) / 4.0
            et = ease_out_quad(t)
            op_w = int(lerp(182, 62, t))
            op_h = int(lerp(175, 42, t))
            cap_y = lerp(-40.2, -45.2, et)
            spread = lerp(21.5, 28.5, et)
            th = lerp(4.8, 2.3, t)

            # Left & right curling anvil wisps continuing directly from F6's scroll-ears
            draw_wisp_curl(wake, PX, PY, -spread, cap_y + 4.5, lerp(9.5, 6.5, t), lerp(6.8, 4.2, t),
                           math.pi * 0.72, math.pi * 1.82, th, alpha=op_w)
            draw_wisp_curl(wake, PX, PY, spread, cap_y + 5.2, lerp(9.5, 6.5, t), lerp(6.8, 4.2, t),
                           math.pi * 1.18, math.pi * 2.28, th, alpha=op_w)
            if f <= 9:
                draw_wisp_curl(hot, PX, PY, -spread * 0.96, cap_y + 3.0, lerp(7.8, 5.2, t), lerp(5.2, 3.2, t),
                               math.pi * 0.95, math.pi * 1.70, th * 0.68, alpha=op_h)
                draw_wisp_curl(hot, PX, PY, spread * 0.96, cap_y + 3.8, lerp(7.8, 5.2, t), lerp(5.2, 3.2, t),
                               math.pi * 1.30, math.pi * 2.05, th * 0.68, alpha=op_h)

            # Central top crown puff drifting up & flattening
            if f <= 10:
                draw_curved_band(wake, PX, PY, 0.5, cap_y + 5.0, lerp(11.0, 13.5, et), 6.5,
                                 math.pi * 1.28, math.pi * 1.72, lerp(4.2, 2.1, t), alpha=int(op_w * 0.88))
                if f <= 8:
                    draw_curved_band(hot, PX, PY, 0.5, cap_y + 4.2, 10.5, 6.0,
                                     math.pi * 1.34, math.pi * 1.66, lerp(2.8, 1.9, t), alpha=int(op_h * 0.85))

            # Rising curved stem wisp trails fading out smoothly
            if f <= 9:
                sy = lerp(-19.0, -28.0, et)
                draw_bezier_plume(wake, PX, PY, (-10.0 - t * 4, sy + 6), (-12.0 - t * 5, sy),
                                  (-11.0 - t * 5, sy - 5), (-9.0 - t * 4, sy - 8), 2.2, 2.4, 1.8, int(op_w * 0.72))
                draw_bezier_plume(wake, PX, PY, (10.0 + t * 4, sy + 7), (12.0 + t * 5, sy + 1),
                                  (11.5 + t * 5, sy - 4), (9.5 + t * 4, sy - 7), 2.2, 2.4, 1.8, int(op_w * 0.72))

        layers.append((hot, wake))
    return layers, durs, (W, H, PX, PY)


# ===========================================================================
# UP-SWIPE CANDIDATE B: "Bow-Wave Dome + Side-Kicked Dust Rings" (12 frames)
# ===========================================================================

def build_up_b():
    """Wide, heavy blunt bow-wave shock dome lifting off the fists across the full 48 px width,
    backed by a scalloped concussive air-curtain (no shark teeth!) while displaced air slams
    sideways into a billowing base exhaust torus ring that splits smoothly into curling puffs.
    """
    W, H, PX, PY = UP_W, UP_H, UP_PX, UP_PY
    durs = [17, 17, 33, 33, 33, 33, 33, 33, 33, 33, 33, 50]
    layers = []

    for f in range(12):
        hot = Mask(W, H)
        wake = Mask(W, H)

        if f == 0:
            # Compression flash 1: wide pressurized piston-slab coiled across the fists
            wake.fill_poly(to_art(lobed_puff_pts(0, 0.5, 19.5, 6.8, lobes=6, amp=0.07, phase=0.2), PX, PY), 248)
            hot.fill_poly(to_art(lobed_puff_pts(0, -1.2, 17.0, 5.2, lobes=6, amp=0.06, phase=0.6), PX, PY), 255)
            # Side cheek cuffs igniting
            wake.fill_poly(to_art(lobed_puff_pts(-17.5, 2.5, 6.2, 4.2, lobes=4, amp=0.12, phase=0.1), PX, PY), 242)
            wake.fill_poly(to_art(lobed_puff_pts(17.5, 2.5, 6.2, 4.2, lobes=4, amp=0.12, phase=1.4), PX, PY), 242)

        elif f == 1:
            # Compression flash 2: blunt bow-wave dome punching up + base exhaust ring snapping out
            draw_blunt_chevron_up(wake, PX, PY, 0, -4.0, 24.5, 21.5, 13.5, 6.5, 252, wob=0.8, phase=0.3)
            draw_blunt_chevron_up(hot, PX, PY, 0, -6.0, 22.5, 20.0, 9.8, 4.8, 255, wob=0.6, phase=0.5)
            # Base lateral backwash torus
            draw_persp_ring(wake, PX, PY, 0, 4.2, 22.0, 6.2, 6.0, 3.8, 248, front_bias=0.0, wob=0.5)
            draw_persp_ring(hot, PX, PY, 0, 3.5, 19.5, 5.0, 3.8, 2.5, 250, front_bias=0.0)
            wake.fill_poly(to_art(lobed_puff_pts(-21.0, 3.5, 6.8, 4.8, lobes=5, amp=0.13, phase=0.4), PX, PY), 245)
            wake.fill_poly(to_art(lobed_puff_pts(21.0, 3.5, 6.8, 4.8, lobes=5, amp=0.13, phase=1.9), PX, PY), 245)

        elif f in (2, 3, 4, 5, 6):
            # Continuous fluid evolution from PEAK (F2-F3) through progressive dome thinning & ring split (F4-F6)
            u = (f - 2) / 4.0  # 0.0, 0.25, 0.50, 0.75, 1.0
            eu = ease_out_quad(u)
            op_w = int(lerp(252, 195, u))
            op_h = int(lerp(255, 205, u))

            dome_base_y = lerp(-12.5, -26.5, eu)
            dome_arch_h = lerp(27.5, 19.5, eu)
            dome_hw = lerp(25.2, 29.8, eu)

            # 1) Broad cel-shaded pressure drag curtain behind dome (scalloped vapor wake, NOT teeth!)
            draw_blunt_chevron_up(wake, PX, PY, 0, dome_base_y + 4.5, dome_hw + 1.5, dome_arch_h + 2.0,
                                  lerp(17.5, 7.2, u), lerp(8.5, 3.6, u), op_w, wob=0.9, phase=0.4 + u)
            # Soft concave vapor-pockets carved into the trailing skirt for crisp cel air-curtain look
            if f <= 4:
                for nx_off, ny_bias, erx in ((-11.5, 1.0, 5.5), (0.5, -1.0, 6.8), (12.0, 1.2, 5.2)):
                    ny_c = dome_base_y - dome_arch_h * (1.0 - (abs(nx_off) / dome_hw) ** 2.2) + lerp(17.5, 12.0, u * 2.0) + ny_bias
                    wake.erase_ellipse_w(PX, PY, nx_off, ny_c, erx, lerp(5.2, 4.0, u * 2.0))
                # Two dynamic swept flanking slipstream plumes trailing off the outer dome cheeks
                for sgn in (-1.0, 1.0):
                    draw_bezier_plume(wake, PX, PY,
                                      (sgn * (dome_hw - 6.0), dome_base_y - 4.0),
                                      (sgn * (dome_hw - 4.5), dome_base_y + 3.0),
                                      (sgn * (dome_hw - 7.5), dome_base_y + 10.0),
                                      (sgn * (dome_hw - 10.5), dome_base_y + 14.0),
                                      2.4, 3.0 * (1.0 - u), 1.6, int(op_w * (0.85 - u)))

            # 2) Thick bright white blunt bow-wave dome crest
            draw_blunt_chevron_up(hot, PX, PY, 0, dome_base_y + 0.5, dome_hw, dome_arch_h,
                                  lerp(11.2, 4.4, u), lerp(5.4, 2.2, u), op_h, wob=0.7, phase=0.6 + u)
            # Rhythmic wind-shear notches biting upward from the underside (clean open bays, never "eye" holes!)
            for nx_off, r_scale in ((-11.5, 1.0), (1.0, 0.85), (12.0, 1.05)):
                ny_c = dome_base_y - dome_arch_h * (1.0 - (abs(nx_off) / dome_hw) ** 2.3) + lerp(11.5, 6.2, u)
                hot.erase_ellipse_w(PX, PY, nx_off, ny_c, lerp(3.0, 5.2, u) * r_scale, lerp(2.8, 6.4, u))
                if f >= 5 and abs(nx_off) > 5.0:
                    ut = (f - 5)  # 0 or 1
                    wake.erase_ellipse_w(PX, PY, nx_off, ny_c + lerp(2.8, 0.8, ut), lerp(3.4, 4.6, ut), lerp(4.2, 6.0, ut))

            # 3) Ground/shoulder-hugging exhaust dust ring — continuous thinning & smooth split (kept cleanly inside canvas!)
            ring_rx = lerp(25.5, 29.8, eu)
            ring_ry = lerp(6.8, 8.0, eu)
            ring_y = lerp(4.5, -2.5, eu)

            if f <= 3:
                # Full billowing base torus ring
                draw_persp_ring(wake, PX, PY, 0, ring_y + 1.0, ring_rx, ring_ry, lerp(7.6, 6.4, u * 4), lerp(4.6, 3.8, u * 4), op_w, front_bias=0.0, wob=0.6)
                draw_curved_band(hot, PX, PY, 0, ring_y, ring_rx * 0.94, ring_ry * 0.86, 0.14, math.pi - 0.14, lerp(3.4, 2.6, u * 4), alpha=235)
                for sgn, ph in ((-1.0, 0.2), (1.0, 1.9)):
                    wake.fill_poly(to_art(lobed_puff_pts(sgn * (ring_rx - 2.0), ring_y - 0.5, 8.4, 5.8, lobes=5, amp=0.14, phase=ph + u), PX, PY), op_w)
                    hot.fill_poly(to_art(lobed_puff_pts(sgn * (ring_rx - 3.0), ring_y - 1.5, 5.8, 3.6, lobes=4, amp=0.12, phase=ph + 0.5), PX, PY), 245)
            else:
                # Smooth progressive split of the base ring from center outward (F4: thin bridge -> F5-6: rolling side cuffs!)
                t_r = (f - 4) / 2.0  # 0.0, 0.5, 1.0
                # Left & right wide sweeping dust arcs separating from center
                gap = lerp(0.45, 1.05, t_r)
                segs = [(-math.pi * 0.5 + gap, math.pi * 0.5 - gap), (math.pi * 0.5 + gap, math.pi * 1.5 - gap)]
                draw_persp_ring(wake, PX, PY, 0, ring_y + 0.8, ring_rx, ring_ry, lerp(5.8, 3.6, t_r), lerp(3.6, 2.4, t_r), int(op_w * 0.92), gaps=segs)
                # Rolling side exhaust cuffs curling smoothly upward
                for sgn, ph in ((-1.0, 0.4), (1.0, 2.1)):
                    cx_c = sgn * (ring_rx - 2.5)
                    if sgn < 0:
                        draw_wisp_curl(wake, PX, PY, cx_c, ring_y - 0.8, lerp(7.8, 6.2, t_r), lerp(5.4, 4.2, t_r),
                                       math.pi * 0.25, math.pi * 1.50, lerp(5.5, 3.4, t_r), alpha=int(op_w * 0.92))
                        if f <= 5:
                            draw_wisp_curl(hot, PX, PY, cx_c + 1.0, ring_y - 1.6, 5.6, 3.8, math.pi * 0.45, math.pi * 1.32, lerp(3.4, 2.2, t_r), alpha=int(op_h * 0.88))
                    else:
                        draw_wisp_curl(wake, PX, PY, cx_c, ring_y - 0.8, lerp(7.8, 6.2, t_r), lerp(5.4, 4.2, t_r),
                                       -math.pi * 0.50, math.pi * 0.75, lerp(5.5, 3.4, t_r), alpha=int(op_w * 0.92))
                        if f <= 5:
                            draw_wisp_curl(hot, PX, PY, cx_c - 1.0, ring_y - 1.6, 5.6, 3.8, -math.pi * 0.32, math.pi * 0.55, lerp(3.4, 2.2, t_r), alpha=int(op_h * 0.88))

        else:
            # Break-up into wisps (f = 7..11): dome splits into 3 bold arching plates + fading side dust curls
            t = (f - 7) / 4.0
            et = ease_out_quad(t)
            op_w = int(lerp(185, 62, t))
            op_h = int(lerp(172, 38, t))
            cy = lerp(-29.0, -34.0, et)
            rx = lerp(30.2, 33.8, et)
            ry = 17.5
            th = lerp(5.2, 2.3, t)

            segs = [
                (math.pi + 0.14 + t * 0.08, math.pi + 0.74 - t * 0.05),
                (math.pi * 1.37 + t * 0.05, math.pi * 1.64 - t * 0.05),
                (TWO_PI - 0.72 + t * 0.05, TWO_PI - 0.14 - t * 0.08),
            ]
            for a0, a1 in segs:
                draw_curved_band(wake, PX, PY, 0, cy, rx, ry, a0, a1, th, alpha=op_w, profile_pow=0.6)
                if f <= 9:
                    draw_curved_band(hot, PX, PY, 0, cy - 1.0, rx * 0.98, ry * 0.97, a0 + 0.04, a1 - 0.04, th * 0.64, alpha=op_h, profile_pow=0.65)

            # Fading lateral dust curls continuing directly from F6 (staying well inside frame bounds)
            if f <= 10:
                cx_c = lerp(28.5, 30.8, et)
                cy_c = lerp(-4.5, -10.5, et)
                draw_wisp_curl(wake, PX, PY, -cx_c, cy_c, lerp(5.8, 4.2, t), lerp(4.0, 2.8, t),
                               math.pi * 0.45, math.pi * 1.38, lerp(3.2, 2.0, t), alpha=int(op_w * 0.78))
                draw_wisp_curl(wake, PX, PY, cx_c, cy_c, lerp(5.8, 4.2, t), lerp(4.0, 2.8, t),
                               -math.pi * 0.38, math.pi * 0.55, lerp(3.2, 2.0, t), alpha=int(op_w * 0.78))

        layers.append((hot, wake))
    return layers, durs, (W, H, PX, PY)


# ===========================================================================
# UP-SWIPE CANDIDATE C: "Twin Fist-Jets & Overhead Clap-Ring + Stacked Chevrons" (11 frames)
# ===========================================================================

def build_up_c():
    """Twin curved fist-plumes drive straight up and slam together overhead into a tilted,
    notched starburst 'clap' perspective shock ring, launching stacked acoustic chevrons upward.
    """
    W, H, PX, PY = UP_W, UP_H, UP_PX, UP_PY
    durs = [17, 17, 33, 33, 33, 33, 33, 33, 33, 33, 50]
    layers = []

    for f in range(11):
        hot = Mask(W, H)
        wake = Mask(W, H)

        if f == 0:
            # Compression flash 1: twin chunky swept fist-plumes driving upward from left & right
            for sgn in (-1.0, 1.0):
                draw_bezier_plume(wake, PX, PY, (sgn * 13.0, 7.5), (sgn * 13.5, 0.0), (sgn * 10.5, -7.5), (sgn * 7.5, -13.5),
                                  4.8, 6.2, 3.8, 248)
                draw_bezier_plume(hot, PX, PY, (sgn * 12.0, 6.5), (sgn * 12.2, 0.0), (sgn * 9.5, -7.5), (sgn * 7.0, -13.0),
                                  3.4, 4.6, 2.8, 255)

        elif f == 1:
            # Compression flash 2: twin fist trails SLAM together overhead into a blazing clap starburst!
            for sgn in (-1.0, 1.0):
                draw_bezier_plume(wake, PX, PY, (sgn * 12.5, 7.5), (sgn * 11.5, -1.0), (sgn * 6.5, -11.0), (sgn * 2.0, -19.5),
                                  4.6, 5.5, 5.2, 245)
                draw_bezier_plume(hot, PX, PY, (sgn * 11.5, 6.5), (sgn * 10.5, -1.0), (sgn * 5.8, -11.0), (sgn * 1.8, -19.5),
                                  3.2, 4.0, 3.8, 255)
            # Explosive clap starburst + nascent shock ring at y = -20
            wake.fill_poly(to_art(chunky_star_pts(0, -20, 10.5, 8.2, 22.0, 16.5, rays=8, rot_rad=0.22), PX, PY), 252)
            hot.fill_poly(to_art(chunky_star_pts(0, -20, 8.2, 6.5, 18.0, 13.5, rays=8, rot_rad=0.22), PX, PY), 255)
            draw_persp_ring(wake, PX, PY, 0, -20.0, 18.5, 6.8, 5.2, 3.6, 248, rot_rad=-0.05, wob=0.6)
            draw_persp_ring(hot, PX, PY, 0, -20.0, 17.0, 5.8, 3.6, 2.5, 255, rot_rad=-0.05)

        elif f in (2, 3, 4, 5, 6):
            # Continuous evolution from PEAK (F2-F3) through climb & ring-split (F4-F6)
            u = (f - 2) / 4.0  # 0.0, 0.25, 0.50, 0.75, 1.0
            eu = ease_out_quad(u)
            op_w = int(lerp(252, 192, u))
            op_h = int(lerp(255, 200, u))

            clap_y = lerp(-20.5, -28.0, eu)
            clap_rx = lerp(24.5, 31.8, eu)
            clap_ry = lerp(8.5, 10.6, eu)
            tilt = -0.055  # subtle dynamic tilt (~3 deg) kills robotic symmetry

            # 1) Twin curved fist-jets sliding upward and tapering out smoothly across F2->F5
            if f <= 5:
                tf = (f - 2) / 3.0  # 0..1
                for sgn in (-1.0, 1.0):
                    p0 = (sgn * 12.0, 7.0)
                    p1 = (sgn * 11.0, -2.0)
                    p2 = (sgn * 7.5, -12.0)
                    p3 = (sgn * 4.5, clap_y + 1.0)
                    # Window [t0, t1] slides upward along the fist trail smoothly!
                    t0 = lerp(0.0, 0.48, ease_out_quad(tf))
                    t1 = lerp(1.0, 0.96, tf)
                    draw_bezier_plume(wake, PX, PY, p0, p1, p2, p3,
                                      lerp(4.2, 2.4, tf), lerp(4.6, 2.6, tf), lerp(3.8, 2.0, tf),
                                      int(op_w * (0.95 - 0.35 * tf)), t0=t0, t1=t1)
                    if f <= 4:
                        draw_bezier_plume(hot, PX, PY, p0, p1, p2, p3,
                                          lerp(2.8, 1.8, tf), lerp(3.2, 2.0, tf), lerp(2.5, 1.6, tf),
                                          int(op_h * (0.95 - 0.45 * tf)), t0=t0 + 0.04, t1=t1 - 0.02)

            # 2) Stacked upward acoustic chevrons climbing above the clap-ring to -43!
            top_y = lerp(-31.5, -41.0, eu)
            draw_blunt_chevron_up(wake, PX, PY, 0.5, top_y + 2.4, lerp(20.5, 26.5, eu), lerp(11.5, 7.2, eu),
                                  lerp(8.0, 4.4, u), lerp(4.2, 2.4, u), op_w, skew=0.8, wob=0.7, phase=0.3 + u)
            draw_blunt_chevron_up(hot, PX, PY, 0.5, top_y + 0.4, lerp(19.0, 25.0, eu), lerp(11.0, 6.8, eu),
                                  lerp(5.5, 2.8, u), lerp(2.8, 1.8, u), op_h, skew=0.8, wob=0.5, phase=0.5 + u)
            # Mid stacked chevron
            mid_y = lerp(-23.5, -34.0, eu)
            draw_blunt_chevron_up(wake, PX, PY, -0.5, mid_y + 1.8, lerp(16.5, 22.0, eu), lerp(8.8, 5.8, eu),
                                  lerp(6.0, 3.2, u), lerp(3.2, 1.9, u), int(op_w * 0.90), skew=-0.6, wob=0.5, phase=1.4 + u)
            if f <= 5:
                draw_blunt_chevron_up(hot, PX, PY, -0.5, mid_y + 0.4, lerp(15.2, 20.5, eu), lerp(8.2, 5.4, eu),
                                      lerp(4.0, 2.2, u), lerp(2.2, 1.5, u), int(op_h * 0.90), skew=-0.6)
            if f == 6:
                # Start cracking top chevron cleanly at center to bridge seamlessly into F7
                hot.erase_ellipse_w(PX, PY, 0.5, top_y - 6.0, 5.5, 5.0)
                wake.erase_ellipse_w(PX, PY, 0.5, top_y - 5.0, 4.2, 4.5)

            # 3) Horizontal 3D clap-shock ring: solid explosive hoop on F2-F4 -> cracks cleanly on F5-F6!
            if f <= 4:
                draw_persp_ring(wake, PX, PY, 0, clap_y + 1.0, clap_rx + 1.0, clap_ry + 0.8,
                                lerp(7.0, 5.2, u * 2), lerp(4.4, 3.2, u * 2), op_w, rot_rad=tilt, front_bias=0.0, wob=0.8, phase=0.4 * f)
                draw_persp_ring(hot, PX, PY, 0, clap_y, clap_rx, clap_ry,
                                lerp(4.8, 3.2, u * 2), lerp(3.0, 2.1, u * 2), op_h, rot_rad=tilt, front_bias=0.0, wob=0.6, phase=0.4 * f)
                # Explosive side-knock spikes bursting off the clap ring's left/right rims on F2-F3
                if f <= 3:
                    for sgn in (-1.0, 1.0):
                        draw_chunky_bar(hot, PX, PY, sgn * (clap_rx - 4.0), clap_y, sgn * (clap_rx + 4.5), clap_y - sgn * 1.5, 3.0, 1.8, 250)
            else:
                # Splits cleanly at front & back into bold left/right C-brackets
                t_g = (f - 5)  # 0 or 1
                span = lerp(0.95, 0.72, t_g)
                segs = [(-span, span), (math.pi - span, math.pi + span)]
                draw_persp_ring(wake, PX, PY, 0, clap_y + 0.8, clap_rx, clap_ry, lerp(5.0, 3.8, t_g), lerp(3.2, 2.5, t_g), op_w, rot_rad=tilt, gaps=segs)
                draw_persp_ring(hot, PX, PY, 0, clap_y, clap_rx - 0.4, clap_ry - 0.2, lerp(3.2, 2.4, t_g), lerp(2.2, 1.7, t_g), int(op_h * 0.95), rot_rad=tilt, gaps=segs)

            # 4) Residual clap starburst inside ring on F2, hollowing cleanly on F3
            if f == 2:
                hot.fill_poly(to_art(chunky_star_pts(0, clap_y, 5.5, 4.0, 14.5, 9.2, rays=6, rot_rad=0.18), PX, PY), 252)

        else:
            # Break-up into wisps (f = 7..10)
            t = (f - 7) / 3.0
            et = ease_out_quad(t)
            op_w = int(lerp(180, 62, t))
            op_h = int(lerp(165, 38, t))

            clap_y = lerp(-29.0, -32.2, et)
            clap_rx = lerp(32.5, 34.8, et)
            span = lerp(0.60, 0.36, t)
            segs = [(-span, span), (math.pi - span, math.pi + span)]
            draw_persp_ring(wake, PX, PY, 0, clap_y, clap_rx, 10.8, lerp(3.5, 2.1, t), lerp(2.5, 1.8, t), op_w, rot_rad=-0.055, gaps=segs)
            if f <= 8:
                draw_persp_ring(hot, PX, PY, 0, clap_y - 0.5, clap_rx - 0.4, 10.2, 2.3, 1.7, op_h, rot_rad=-0.055, gaps=segs)

            # Broken upper chevron wings floating upward cleanly from F6's center split
            cy = lerp(-36.5, -42.0, et)
            draw_curved_band(wake, PX, PY, 0, cy, 27.5, 11.2, math.pi + 0.24, math.pi + 0.92 - t * 0.12, lerp(4.0, 2.2, t), alpha=op_w)
            draw_curved_band(wake, PX, PY, 0, cy, 27.5, 11.2, TWO_PI - 0.92 + t * 0.12, TWO_PI - 0.24, lerp(4.0, 2.2, t), alpha=op_w)
            if f <= 9:
                draw_curved_band(hot, PX, PY, 0, cy - 0.8, 26.5, 10.6, math.pi + 0.32, math.pi + 0.82 - t * 0.1, lerp(2.6, 1.8, t), alpha=op_h)
                draw_curved_band(hot, PX, PY, 0, cy - 0.8, 26.5, 10.6, TWO_PI - 0.82 + t * 0.1, TWO_PI - 0.32, lerp(2.6, 1.8, t), alpha=op_h)

        layers.append((hot, wake))
    return layers, durs, (W, H, PX, PY)


# ===========================================================================
# BACK-SWIPE CANDIDATE A: "Sonic-Boom Cannon Cone & Concentric Mach Rings" (12 frames)
# ===========================================================================

def build_back_a():
    """Horizontal air-cannon blast cone along +X with 3 cleanly-separated 3/4-perspective
    Mach pressure rings expanding along the blast barrel like a sonic boom.
    Clean cel depth separation between rings (no white-waffle clutter) and staggered ring break-up.
    """
    W, H, PX, PY = BACK_W, BACK_H, BACK_PX, BACK_PY
    durs = [17, 17, 33, 33, 33, 33, 33, 33, 33, 33, 33, 50]
    layers = []

    for f in range(12):
        hot = Mask(W, H)
        wake = Mask(W, H)

        if f == 0:
            # Compression flash 1: pressurized breech plug coiled at fists
            wake.fill_poly(to_art(lobed_puff_pts(-0.5, 0, 9.0, 13.2, lobes=6, amp=0.08, phase=0.2), PX, PY), 248)
            hot.fill_poly(to_art(lobed_puff_pts(1.0, 0, 7.2, 11.0, lobes=6, amp=0.07, phase=0.6), PX, PY), 255)
            draw_persp_ring(hot, PX, PY, -2.0, 0, 4.5, 12.8, 3.0, 3.8, 245, front_bias=0.18)

        elif f == 1:
            # Compression flash 2: cannon muzzle flash + first tight Mach ring launching
            draw_blunt_chevron_right(wake, PX, PY, 3.0, 0, 19.5, 14.5, 11.5, 5.5, 250)
            draw_blunt_chevron_right(hot, PX, PY, 4.5, 0, 18.0, 13.0, 8.2, 4.0, 255)
            hot.fill_poly(to_art(chunky_star_pts(-2.5, 0, 5.5, 6.5, 12.0, 14.8, rays=6, rot_rad=0.12), PX, PY), 255)
            draw_persp_ring(wake, PX, PY, 4.5, 0, 5.5, 15.2, 4.2, 4.6, 250, front_bias=0.22)
            draw_persp_ring(hot, PX, PY, 5.2, 0, 5.0, 14.2, 2.8, 3.2, 255, front_bias=0.25)

        elif f in (2, 3, 4, 5, 6):
            # Continuous fluid sonic-boom expansion from PEAK (F2-F3) through ring drift & staggered cracking (F4-F6)
            u = (f - 2) / 4.0  # 0.0, 0.25, 0.50, 0.75, 1.0
            eu = ease_out_quad(u)
            op_w = int(lerp(252, 195, u))
            op_h = int(lerp(255, 205, u))

            # 1) Sleek central cannon core-jet (strong in F2-F3, cleanly fading behind rings in F4-F5)
            if f <= 5:
                tj = (f - 2) / 3.0
                draw_chunky_bar(wake, PX, PY, lerp(-7.0, 10.0, tj), 0, lerp(31.0, 36.0, tj), 0,
                                lerp(5.2, 2.2, tj), lerp(3.4, 1.8, tj), int(op_w * (0.88 - 0.45 * tj)))
                if f <= 3:
                    draw_chunky_bar(hot, PX, PY, lerp(-5.0, -1.0, tj * 3), 0, lerp(30.0, 33.0, tj * 3), 0,
                                    3.2, 2.2, int(op_h * 0.92))

            # 2) Leading blunt Mach bow-cone nose cleanly ahead of the rings (reaches +35..+41.5!)
            nose_x = lerp(19.5, 26.5, eu)
            nose_reach = lerp(15.5, 14.5, eu)
            cone_hh = lerp(15.8, 19.5, eu)
            draw_blunt_chevron_right(wake, PX, PY, nose_x - 2.8, 0, nose_reach + 1.8, cone_hh + 0.8,
                                     lerp(11.0, 5.8, u), lerp(5.4, 2.8, u), op_w, wob=0.6, phase=0.3 + u)
            draw_blunt_chevron_right(hot, PX, PY, nose_x, 0, nose_reach, cone_hh * 0.95,
                                     lerp(7.6, 3.6, u), lerp(3.6, 1.8, u), op_h, wob=0.4, phase=0.5 + u)

            # 3) Three cleanly-spaced 3/4-perspective Mach pressure rings along the blast barrel!
            #    Crucially: draw rear wake FIRST and carve crisp cel separation so rings NEVER mush into a grid!
            #    Also stagger cracking: Ring 1 cracks at F5, Ring 2 cracks at F6, Ring 3 stays intact until F7!
            ring_specs = [
                # (x_pos, rx, ry, thick, crack_frame, alpha_mult)
                (lerp(-2.5, 9.5, eu),   lerp(4.6, 5.8, eu), lerp(12.2, 17.5, eu), lerp(3.8, 2.2, u), 5, lerp(1.0, 0.55, u)),
                (lerp(9.5, 22.5, eu),   lerp(5.8, 7.2, eu), lerp(16.2, 22.0, eu), lerp(4.2, 2.6, u), 6, lerp(1.0, 0.92, u)),
                (lerp(21.5, 33.5, eu),  lerp(6.4, 7.4, eu), lerp(14.5, 20.5, eu), lerp(3.8, 2.5, u), 7, lerp(0.98, 0.96, u)),
            ]
            for r_idx, (rx_pos, rx_r, ry_r, thick, crack_f, amul) in enumerate(ring_specs):
                rop_w = int(op_w * amul)
                rop_h = int(op_h * amul)
                if f < crack_f:
                    segs = None
                elif f == crack_f:
                    # Clean top/bottom hoop crack (front/back edges break first)
                    segs = [(math.pi * 0.14, math.pi * 0.86), (math.pi * 1.14, math.pi * 1.86)]
                else:
                    segs = [(math.pi * 0.24, math.pi * 0.76), (math.pi * 1.24, math.pi * 1.76)]
                # Clear a subtle cel-gap right behind each ring in hot mask so rings pop in 3D depth!
                if r_idx > 0 and f <= 4:
                    hot.erase_ellipse_w(PX, PY, rx_pos - 1.8, 0, rx_r + 1.0, ry_r + 1.0, alpha=200)
                draw_persp_ring(wake, PX, PY, rx_pos - 1.4, 0, rx_r + 0.7, ry_r + 0.7,
                                thick + 1.3, thick + 1.5, rop_w, front_bias=0.22, gaps=segs)
                draw_persp_ring(hot, PX, PY, rx_pos, 0, rx_r, ry_r,
                                thick * 0.72, thick * 0.76, rop_h, front_bias=0.28, gaps=segs)

            # Breech recoil pressure nub behind Ring 1 on F2
            if f == 2:
                hot.fill_poly(to_art(ellipse_pts(-7.5, 0, 4.8, 7.5), PX, PY), 235)

        else:
            # Smooth staggered break-up into wisps (f = 7..11)
            t = (f - 7) / 4.0
            et = ease_out_quad(t)
            op_w = int(lerp(182, 60, t))
            op_h = int(lerp(168, 36, t))

            # Ring 2 & Ring 3 drift forward as graceful top/bottom curved hoop arcs (NEVER clunky 'M' shapes!)
            for rx0, rx1, ry0, ry1, r_scale in ((24.0, 29.5, 22.5, 24.5, 0.85), (34.8, 40.5, 21.0, 23.8, 1.0)):
                rx_pos = lerp(rx0, rx1, et)
                ry_r = lerp(ry0, ry1, et)
                # Separate top/bottom curved hoop segments that open gracefully as t increases
                a_pad = lerp(0.24, 0.36, t)
                segs = [(math.pi * a_pad, math.pi * (1.0 - a_pad)),
                        (math.pi * (1.0 + a_pad), math.pi * (2.0 - a_pad))]
                draw_persp_ring(wake, PX, PY, rx_pos, 0, 7.4, ry_r,
                                lerp(3.4, 2.0, t), lerp(3.6, 2.1, t), int(op_w * r_scale), gaps=segs)
                if f <= 9:
                    draw_persp_ring(hot, PX, PY, rx_pos + 0.6, 0, 7.0, ry_r - 0.4,
                                    lerp(2.4, 1.6, t), lerp(2.5, 1.7, t), int(op_h * r_scale), gaps=segs)

            # Leading bow-cone nose breaks into 2 sleek forward-sailing wave caps
            nx = lerp(41.5, 46.0, et)
            draw_curved_band(wake, PX, PY, nx - 13.0, 0, 14.5, 17.5, -0.70, -0.18, lerp(3.8, 2.1, t), alpha=op_w)
            draw_curved_band(wake, PX, PY, nx - 13.0, 0, 14.5, 17.5, 0.18, 0.70, lerp(3.8, 2.1, t), alpha=op_w)
            if f <= 9:
                draw_curved_band(hot, PX, PY, nx - 12.4, 0, 14.0, 17.0, -0.62, -0.24, lerp(2.5, 1.7, t), alpha=op_h)
                draw_curved_band(hot, PX, PY, nx - 12.4, 0, 14.0, 17.0, 0.24, 0.62, lerp(2.5, 1.7, t), alpha=op_h)

        layers.append((hot, wake))
    return layers, durs, (W, H, PX, PY)


# ===========================================================================
# BACK-SWIPE CANDIDATE B: "Sweet-Spot Core Burst + Outer Shock Front" (12 frames)
# ===========================================================================

def build_back_b():
    """Explicitly communicates the sweet-spot mechanic: a dense, blazing white concussive
    core burst detonates right at the fists (x in [-12, +8]), while a thinner, faster
    curved shock front detaches off its nose and runs out to full 47 px reach.
    Progressive sweet-spot ring cracking (F4->F10) with zero abrupt frame pops.
    """
    W, H, PX, PY = BACK_W, BACK_H, BACK_PX, BACK_PY
    durs = [17, 17, 33, 33, 33, 33, 33, 33, 33, 33, 33, 50]
    layers = []

    for f in range(12):
        hot = Mask(W, H)
        wake = Mask(W, H)

        if f == 0:
            # Compression flash 1: super-dense white pressure sphere compressed right in the sweet spot!
            wake.fill_poly(to_art(lobed_puff_pts(-2.0, 0, 11.8, 13.2, lobes=6, amp=0.11, phase=0.25), PX, PY), 252)
            hot.fill_poly(to_art(lobed_puff_pts(-1.0, 0, 9.8, 11.2, lobes=6, amp=0.10, phase=0.65), PX, PY), 255)
            hot.fill_poly(to_art(chunky_star_pts(-1.0, 0, 6.2, 6.8, 13.8, 14.2, rays=7, rot_rad=0.22), PX, PY), 255)

        elif f == 1:
            # Compression flash 2: violent sweet-spot detonation filling [-13..+11, +/-15] + nascent outer front
            wake.fill_poly(to_art(lobed_puff_pts(-2.5, 0, 14.8, 16.5, lobes=7, amp=0.12, phase=0.5), PX, PY), 255)
            hot.fill_poly(to_art(lobed_puff_pts(-1.0, 0, 12.6, 14.5, lobes=7, amp=0.11, phase=0.9), PX, PY), 255)
            hot.fill_poly(to_art(chunky_star_pts(-1.0, 0, 8.8, 9.2, 16.8, 17.5, rays=8, rot_rad=0.18), PX, PY), 255)
            draw_curved_band(wake, PX, PY, 3.0, 0, 19.5, 15.8, -1.08, 1.08, 6.4, alpha=248, profile_pow=0.62)
            draw_curved_band(hot, PX, PY, 4.2, 0, 18.8, 14.8, -0.96, 0.96, 4.0, alpha=255, profile_pow=0.65)

        elif f in (2, 3, 4, 5, 6):
            # Continuous two-zone evolution from PEAK (F2-F3) through sweet-spot hollowing & cracking (F4-F6)
            u = (f - 2) / 4.0  # 0.0, 0.25, 0.50, 0.75, 1.0
            eu = ease_out_quad(u)
            op_w = int(lerp(252, 190, u))
            op_h = int(lerp(255, 195, u))

            # --- ZONE 1: Sweet-spot concussive core right over the fists ([-13..+10, +/-15]) ---
            core_cx = lerp(-1.5, -0.8, eu)
            core_rx = lerp(12.2, 15.2, eu)
            core_ry = lerp(14.5, 17.5, eu)

            wake.fill_poly(to_art(lobed_puff_pts(core_cx - 2.0, 0, core_rx + 1.8, core_ry + 1.5, lobes=7, amp=0.12, phase=0.35 + u * 1.1), PX, PY), op_w)
            hot.fill_poly(to_art(lobed_puff_pts(core_cx, 0, core_rx, core_ry, lobes=6, amp=0.11, phase=0.85 + u * 1.1), PX, PY), op_h)

            # Stout asymmetric knock-spikes radiating off the sweet-spot detonation on F2-F3
            if f <= 3:
                for ang, r_s in ((-2.35, 13.5), (-1.55, 14.8), (-0.70, 15.2), (0.68, 15.8), (1.62, 14.2), (2.40, 13.2)):
                    r_len = lerp(r_s, r_s - 2.2, (f - 2))
                    draw_chunky_bar(hot, PX, PY, core_cx + math.cos(ang) * 5.0, math.sin(ang) * 5.0,
                                    core_cx + math.cos(ang) * r_len, math.sin(ang) * r_len, 3.0, 2.0, 248)

            # Smoothly growing central hollow inside the sweet-spot core (F3: tiny eye -> F4: fat ring -> F5-6: cracking ring!)
            if f >= 3:
                ut = (f - 3) / 3.0  # 0.0, 0.33, 0.67, 1.0
                hole_rx = lerp(3.6, 11.8, ease_out_quad(ut))
                hole_ry = lerp(4.4, 13.8, ease_out_quad(ut))
                hot.erase_lobe_w(PX, PY, core_cx - 1.2, 0, hole_rx, hole_ry, lobes=5, amp=0.08, phase=0.4 + ut)
                if f >= 4:
                    ut2 = (f - 4) / 2.0
                    wake.erase_lobe_w(PX, PY, core_cx - 1.8, 0, lerp(6.8, 11.0, ut2), lerp(8.2, 12.8, ut2), lobes=5, amp=0.08, phase=0.4 + ut)
            # Progressive cracking of the sweet-spot ring from the outside edge inward on F5-F6 (no punch-holes!)
            if f >= 5:
                tc = (f - 5)  # 0.0 on F5, 1.0 on F6
                for crack_ang in (-2.55, -0.52, 0.62, 2.55):
                    cr_x = core_cx + math.cos(crack_ang) * (core_rx + lerp(1.5, 0.0, tc))
                    cr_y = math.sin(crack_ang) * (core_ry + lerp(1.5, 0.0, tc))
                    rad_c = lerp(4.8, 6.2, tc)
                    hot.erase_ellipse_w(PX, PY, cr_x, cr_y, rad_c, rad_c)
                    wake.erase_ellipse_w(PX, PY, cr_x - 0.5, cr_y, rad_c * 0.90, rad_c * 0.90)

            # --- Asymmetric wind-shear slipstream shreds (clean negative space, NOT a stiff trident!) ---
            front_x = lerp(32.5, 41.8, eu)
            if f <= 4:
                ts = (f - 2) / 2.0
                # Offset short curved pressure shreds trailing just off the outer wave's back
                draw_bezier_plume(wake, PX, PY, (lerp(13.0, 19.0, ts), -9.5), (lerp(18.0, 24.0, ts), -11.5),
                                  (lerp(22.0, 27.5, ts), -12.0), (front_x - 7.5, -11.5),
                                  2.2, 2.6 * (1.0 - 0.25 * ts), 1.8, int(op_w * (0.80 - 0.25 * ts)))
                draw_bezier_plume(wake, PX, PY, (lerp(11.5, 17.5, ts), 8.5), (lerp(17.0, 23.0, ts), 11.0),
                                  (lerp(21.5, 27.0, ts), 11.8), (front_x - 7.5, 11.2),
                                  2.2, 2.6 * (1.0 - 0.25 * ts), 1.8, int(op_w * (0.80 - 0.25 * ts)))
                if f <= 3:
                    # Single punchy central pressure jet connecting core toward nose on F2-F3 only
                    draw_chunky_bar(hot, PX, PY, 10.5 + ts * 4, -0.5, front_x - 6.0, 0.0, 2.5, 1.8, 220, bend=-1.0)

            # --- ZONE 2: Distinct, sleeker outer pressure-front wave racing to full 47 px reach ---
            arc_cx = front_x - 21.0
            arc_ry = lerp(16.0, 21.0, eu)
            draw_curved_band(wake, PX, PY, arc_cx - 1.6, 0, 22.5, arc_ry + 0.6,
                             -1.18, 1.18, lerp(7.4, 4.4, u), alpha=op_w, profile_pow=0.62,
                             notches=3, notch_depth=lerp(1.5, 2.6, u), outer_wob=0.5, phase=0.45 + u)
            draw_curved_band(hot, PX, PY, arc_cx, 0, 21.5, arc_ry,
                             -1.08, 1.08, lerp(4.8, 2.5, u), alpha=op_h, profile_pow=0.65, outer_wob=0.4, phase=0.45 + u)
            if f == 6:
                # Start cracking outer wave cleanly at +/-0.40 rad to bridge directly into F7's 3 shards
                for ca_n in (-0.42, 0.42):
                    nx_c = arc_cx + math.cos(ca_n) * 21.2
                    ny_c = math.sin(ca_n) * arc_ry
                    hot.erase_ellipse_w(PX, PY, nx_c, ny_c, 3.4, 3.6)
                    wake.erase_ellipse_w(PX, PY, nx_c - 0.8, ny_c, 2.8, 3.0)

        else:
            # Smooth continuous break-up into wisps (f = 7..11) picking up directly from F6's cracks!
            t = (f - 7) / 4.0
            et = ease_out_quad(t)
            op_w = int(lerp(180, 58, t))
            op_h = int(lerp(165, 34, t))

            # Sweet-spot ring's 4 cracked arcs continue expanding outward & thinning smoothly!
            if f <= 10:
                srx = lerp(15.8, 19.2, et)
                sry = lerp(18.0, 21.2, et)
                arc_len = lerp(0.58, 0.28, t)
                for mid_a in (-1.55, 0.04, 1.58, math.pi):
                    a0, a1 = mid_a - arc_len * 0.5, mid_a + arc_len * 0.5
                    draw_curved_band(wake, PX, PY, -1.0, 0, srx, sry, a0, a1, lerp(4.2, 2.0, t), alpha=int(op_w * 0.86), profile_pow=0.6)
                    if f <= 8:
                        draw_curved_band(hot, PX, PY, -0.5, 0, srx - 0.6, sry - 0.6, a0 + 0.06, a1 - 0.06, lerp(2.6, 1.7, t), alpha=int(op_h * 0.82), profile_pow=0.65)

            # Outer shock front's 3 cracked wave shards sail forward & fade smoothly
            front_x = lerp(42.8, 46.5, et)
            arc_cx = front_x - 22.5
            for a0, a1 in ((-1.05 + t * 0.10, -0.52), (-0.26 + t * 0.06, 0.26 - t * 0.06), (0.52, 1.05 - t * 0.10)):
                draw_curved_band(wake, PX, PY, arc_cx, 0, 23.0, 21.5, a0, a1, lerp(4.0, 2.1, t), alpha=op_w, profile_pow=0.62)
                if f <= 9:
                    draw_curved_band(hot, PX, PY, arc_cx + 0.6, 0, 22.5, 21.0, a0 + 0.04, a1 - 0.04, lerp(2.6, 1.7, t), alpha=op_h, profile_pow=0.68)

        layers.append((hot, wake))
    return layers, durs, (W, H, PX, PY)


# ===========================================================================
# BACK-SWIPE CANDIDATE C: "Turn-Around Spin-Whip Vortex into Blunt Blast" (13 frames)
# ===========================================================================

def build_back_c():
    """Celebrates the 180-degree whip-around turn: an ASYMMETRIC rotational air-whip vortex
    sweeps over the turning shoulders from behind the body, coils through the fists' sweet spot,
    and snaps straight forward into a heavy, curling blunt ram-blast wall at full reach!
    """
    W, H, PX, PY = BACK_W, BACK_H, BACK_PX, BACK_PY
    durs = [17, 17, 33, 33, 33, 33, 33, 33, 33, 33, 33, 33, 50]
    layers = []

    # Primary rotational over-the-shoulder whip trajectory (from behind torso -> through pivot -> up-forward nose)
    # and secondary lower counter-eddy (sweeping under hip -> through lower fists -> forward-down)
    for f in range(13):
        hot = Mask(W, H)
        wake = Mask(W, H)

        if f == 0:
            # Compression flash 1: rotational spin-whip coiling tightly around body into fist compression knot!
            # Big sweeping upper turn-ribbon coming from behind the body (-20, -10) curving over into (+6, +2)
            draw_bezier_plume(wake, PX, PY, (-21.0, -7.0), (-15.0, -17.5), (-3.0, -12.0), (7.5, -1.0), 2.8, 5.8, 4.8, 248)
            draw_bezier_plume(hot, PX, PY, (-17.5, -8.5), (-13.0, -15.5), (-2.0, -10.5), (7.0, -1.0), 2.0, 4.0, 3.6, 255)
            # Tighter lower counter-swirl whipping under the hip
            draw_bezier_plume(wake, PX, PY, (-16.0, 12.5), (-8.0, 15.0), (0.0, 9.0), (7.0, 2.0), 2.2, 4.2, 3.6, 240)
            draw_bezier_plume(hot, PX, PY, (-12.5, 11.5), (-6.5, 13.0), (0.0, 8.0), (6.5, 1.8), 1.6, 2.8, 2.6, 248)
            # Compressed white pressure knot at the fists
            hot.fill_poly(to_art(lobed_puff_pts(2.5, 0.0, 7.5, 9.2, lobes=5, amp=0.10, phase=0.3), PX, PY), 255)

        elif f == 1:
            # Compression flash 2: whip cracks open past the fists, launching the blunt pressure hammer-head!
            draw_bezier_plume(wake, PX, PY, (-20.0, -8.5), (-11.0, -17.5), (3.0, -7.0), (20.5, -9.5), 2.8, 6.2, 6.0, 250)
            draw_bezier_plume(hot, PX, PY, (-15.5, -10.0), (-9.0, -15.5), (3.5, -5.8), (19.5, -9.0), 2.0, 4.2, 4.2, 255)
            draw_bezier_plume(wake, PX, PY, (-15.0, 13.0), (-5.0, 14.5), (4.5, 5.5), (19.5, 9.5), 2.4, 4.8, 5.0, 245)
            draw_bezier_plume(hot, PX, PY, (-11.0, 11.8), (-4.0, 12.5), (4.5, 4.8), (18.5, 9.0), 1.8, 3.2, 3.4, 252)
            # Blunt pressure nose surging out to +24
            draw_blunt_chevron_right(wake, PX, PY, 9.0, 0, 16.0, 15.0, 11.5, 5.8, 255, skew_y=-1.2)
            draw_blunt_chevron_right(hot, PX, PY, 10.5, 0, 14.8, 13.6, 8.8, 4.4, 255, skew_y=-1.2)
            # Sweet-spot vortex flash right at pivot
            hot.fill_poly(to_art(lobed_puff_pts(0.5, 0.5, 8.2, 9.5, lobes=6, amp=0.11, phase=0.8), PX, PY), 255)

        elif f in (2, 3, 4, 5, 6, 7):
            # Continuous fluid unspooling of the rotational whip vortex from PEAK (F2-F3) through ease-out (F4-F7)!
            u = (f - 2) / 5.0  # 0.0, 0.2, 0.4, 0.6, 0.8, 1.0
            eu = ease_out_quad(u)
            op_w = int(lerp(252, 185, u))
            op_h = int(lerp(255, 190, u))

            wall_x = lerp(21.5, 32.5, eu)
            wall_reach = lerp(13.5, 9.5, eu)  # reaches +35.0 on F2 -> +42.0 on F7!
            wall_hh = lerp(16.2, 20.5, eu)

            # 1) Unwinding primary upper S-vortex ribbon (unspools smoothly from behind body -> forward!)
            #    Window [t0, t1] slides forward continuously along the S-whip curve!
            t0_u = lerp(0.0, 0.56, eu)
            t1_u = lerp(1.0, 0.98, u)
            p0_u = (-19.5, -9.5)
            p1_u = (-8.0, -18.5)
            p2_u = (5.0, lerp(-3.5, -10.0, eu))
            p3_u = (wall_x + 2.5, -wall_hh + 1.5)
            draw_bezier_plume(wake, PX, PY, p0_u, p1_u, p2_u, p3_u,
                              lerp(3.0, 2.2, u), lerp(6.2, 3.0, u), lerp(5.4, 2.8, u),
                              int(op_w * (0.98 - 0.18 * u)), t0=t0_u, t1=t1_u)
            if f <= 5:
                draw_bezier_plume(hot, PX, PY, p0_u, p1_u, p2_u, p3_u,
                                  lerp(2.2, 1.6, u), lerp(4.0, 2.0, u), lerp(3.6, 2.0, u),
                                  int(op_h * (0.98 - 0.35 * u)), t0=t0_u + 0.06, t1=t1_u - 0.02)

            # 2) Secondary lower counter-whip ribbon (asymmetric tighter curl sweeping under the sweet spot)
            t0_l = lerp(0.0, 0.60, eu)
            p0_l = (-14.5, 12.5)
            p1_l = (-3.5, 15.5)
            p2_l = (7.5, lerp(4.0, 10.5, eu))
            p3_l = (wall_x + 1.0, wall_hh - 1.5)
            draw_bezier_plume(wake, PX, PY, p0_l, p1_l, p2_l, p3_l,
                              lerp(2.4, 2.0, u), lerp(4.8, 2.6, u), lerp(4.6, 2.4, u),
                              int(op_w * (0.92 - 0.22 * u)), t0=t0_l, t1=0.98)
            if f <= 5:
                draw_bezier_plume(hot, PX, PY, p0_l, p1_l, p2_l, p3_l,
                                  lerp(1.8, 1.5, u), lerp(3.0, 1.8, u), lerp(3.0, 1.8, u),
                                  int(op_h * (0.90 - 0.40 * u)), t0=t0_l + 0.06, t1=0.96)

            # 3) Sweet-spot rotational torque knot (dense bright swirl at fists on F2-F3, uncoiling into spiral puff on F4)
            if f <= 4:
                tk = (f - 2) / 2.0
                kx = lerp(1.0, 5.5, tk)
                draw_wisp_curl(wake, PX, PY, kx, 0.5, lerp(9.5, 8.5, tk), lerp(10.5, 9.0, tk),
                               -math.pi * 0.75 + tk * 0.5, math.pi * 0.85 + tk * 0.4, lerp(6.8, 3.6, tk), alpha=int(op_w * (1.0 - 0.25 * tk)))
                if f <= 3:
                    hot.fill_poly(to_art(lobed_puff_pts(kx + 0.5, 0.0, lerp(7.8, 5.8, tk * 2), lerp(8.8, 6.6, tk * 2), lobes=5, amp=0.11, phase=0.5 + tk), PX, PY), int(op_h * (1.0 - 0.15 * tk)))
                    # Spiral eye opening inside torque knot on F3
                    if f == 3:
                        hot.erase_ellipse_w(PX, PY, kx - 0.5, 0.0, 3.2, 3.6)

            # 4) Heavy blunt anvil pressure wall at the nose (slight upward skew matching the upper whip's torque!)
            draw_blunt_chevron_right(wake, PX, PY, wall_x - 3.0, 0, wall_reach + 2.2, wall_hh + 1.0,
                                     lerp(13.5, 5.6, u), lerp(7.2, 3.0, u), op_w, skew_y=-1.4, wob=0.8, phase=0.4 + u)
            draw_blunt_chevron_right(hot, PX, PY, wall_x, 0, wall_reach, wall_hh * 0.96,
                                     lerp(9.6, 3.4, u), lerp(5.0, 1.9, u), op_h, skew_y=-1.4, wob=0.6, phase=0.6 + u)

            # Carve clean center notch starting on F6-F7 so wall splits smoothly into F8!
            if f >= 6:
                tc = (f - 6)  # 0 or 1
                hot.erase_ellipse_w(PX, PY, wall_x + wall_reach - 2.5, -0.5, lerp(3.4, 5.2, tc), lerp(3.0, 4.8, tc))
                if f == 7:
                    wake.erase_ellipse_w(PX, PY, wall_x + wall_reach - 3.0, -0.5, 4.2, 4.2)

            # 5) Rolling Kelvin-Helmholtz vortex scroll-ears curling backward off the anvil wall corners!
            #    Upper scroll is slightly larger & further ahead (asymmetric spin energy!)
            for sgn, r_mult, x_bias in ((-1.0, 1.12, 1.2), (1.0, 0.94, -0.8)):
                ex = wall_x + x_bias - lerp(0.0, 4.5, eu)
                ey = sgn * lerp(wall_hh - 0.5, wall_hh + 1.5, eu)
                rx_e = lerp(7.8, 6.2, u) * r_mult
                ry_e = lerp(5.8, 4.5, u) * r_mult
                if sgn < 0:
                    draw_wisp_curl(wake, PX, PY, ex, ey, rx_e, ry_e, math.pi * 0.55, math.pi * 1.95, lerp(5.6, 3.3, u), alpha=op_w)
                    draw_wisp_curl(hot, PX, PY, ex + 0.8, ey + 0.4, rx_e * 0.78, ry_e * 0.76, math.pi * 0.80, math.pi * 1.80, lerp(3.6, 2.1, u), alpha=int(op_h * 0.95))
                else:
                    draw_wisp_curl(wake, PX, PY, ex, ey, rx_e, ry_e, math.pi * 0.05, math.pi * 1.45, lerp(5.4, 3.2, u), alpha=op_w)
                    draw_wisp_curl(hot, PX, PY, ex + 0.8, ey - 0.4, rx_e * 0.78, ry_e * 0.76, math.pi * 0.20, math.pi * 1.20, lerp(3.4, 2.0, u), alpha=int(op_h * 0.95))

            # Central ram-streak inside the blast channel on F2-F3
            if f <= 3:
                draw_chunky_bar(hot, PX, PY, lerp(4.0, 8.0, (f - 2)), -0.5, wall_x + wall_reach - 4.0, -1.0, 3.8, 2.8, 245, bend=-1.0)

        else:
            # Break-up into wisps (f = 8..12): anvil wall splits + asymmetric scroll-ears unwind into S-wisps
            t = (f - 8) / 4.0
            et = ease_out_quad(t)
            op_w = int(lerp(178, 56, t))
            op_h = int(lerp(160, 34, t))
            wall_x = lerp(34.0, 39.0, et)

            # Upper & lower split anvil caps drifting forward
            draw_curved_band(wake, PX, PY, wall_x - 7.5, -0.5, 14.5, 20.5, -0.96, -0.24, lerp(4.2, 2.1, t), alpha=op_w)
            draw_curved_band(wake, PX, PY, wall_x - 7.5, 0.5, 14.0, 19.5, 0.24, 0.94, lerp(4.0, 2.0, t), alpha=op_w)
            if f <= 10:
                draw_curved_band(hot, PX, PY, wall_x - 6.8, -0.5, 14.0, 20.0, -0.86, -0.32, lerp(2.7, 1.7, t), alpha=op_h)
                draw_curved_band(hot, PX, PY, wall_x - 6.8, 0.5, 13.5, 19.0, 0.32, 0.84, lerp(2.5, 1.7, t), alpha=op_h)

            # Unwinding asymmetric scroll-ear curls
            draw_wisp_curl(wake, PX, PY, lerp(28.5, 24.5, et), lerp(-22.0, -24.0, et),
                           lerp(6.8, 4.8, t), lerp(4.8, 3.2, t), math.pi * 0.65, math.pi * 1.65, lerp(3.4, 2.0, t), alpha=int(op_w * 0.88))
            draw_wisp_curl(wake, PX, PY, lerp(26.5, 22.5, et), lerp(21.5, 23.5, et),
                           lerp(5.8, 4.2, t), lerp(4.2, 2.8, t), math.pi * 0.35, math.pi * 1.35, lerp(3.1, 1.9, t), alpha=int(op_w * 0.85))

            # Trailing curved whip-ribbon wisps drifting forward across channel
            if f <= 10:
                draw_bezier_plume(wake, PX, PY, (lerp(12.0, 19.0, et), -12.5), (lerp(16.0, 22.5, et), -14.5),
                                  (lerp(20.0, 26.0, et), -15.5), (lerp(23.5, 29.0, et), -15.0),
                                  2.2, 2.4, 1.8, int(op_w * 0.72))
                draw_bezier_plume(wake, PX, PY, (lerp(11.0, 17.5, et), 12.0), (lerp(15.0, 21.5, et), 14.0),
                                  (lerp(18.5, 24.5, et), 14.5), (lerp(22.0, 27.5, et), 14.0),
                                  2.0, 2.2, 1.7, int(op_w * 0.68))

        layers.append((hot, wake))
    return layers, durs, (W, H, PX, PY)


# ---------------------------------------------------------------------------
# Style compositing (strict palettes for fx_* and cs_*)
# ---------------------------------------------------------------------------

def compose_rgba_frame(hot, wake, style, shift_dir=(0, 0)):
    """Turn (hot, wake) masks into straight-alpha RGBA strictly within each style's palette:
      - fx: two-tone cel #FFFFFF (255,255,255) + #B8CDE0 (184,205,224)
      - cs: hand-drawn white clipsheet #FFFFFF (255,255,255) with crisp alpha hierarchy
    """
    w, h = hot.w, hot.h
    rgba = bytearray(w * h * 4)

    if style == "cs":
        # Pure white clipsheet ink: hot = 100% #FFFFFF, wake = clean 65% #FFFFFF (zero moire!)
        hot_use = hot
        wake_use = wake
        wake_alpha_scale = 0.65
    else:
        # Two-tone cel: crisp #FFFFFF hot over #B8CDE0 trailing cel wake (strictly 2 colors!)
        hot_use = hot
        wake_use = wake.copy()
        hot_pad = hot.dilate_shifted(radius=3, dx_shift=shift_dir[0], dy_shift=shift_dir[1])
        wa = wake_use.a
        pa = hot_pad.a
        for i in range(w * h):
            v = pa[i]
            if v > wa[i]:
                wa[i] = v
        wake_alpha_scale = 0.98

    ha = hot_use.a
    wa = wake_use.a
    for i in range(w * h):
        ah_raw = ha[i]
        aw_raw = wa[i]
        if ah_raw == 0 and aw_raw == 0:
            continue
        a_h = ah_raw / 255.0
        a_w = (aw_raw / 255.0) * wake_alpha_scale
        out_a = a_h + a_w * (1.0 - a_h)
        if out_a <= 1e-6:
            continue
        di = i * 4
        if style == "cs":
            rgba[di] = 255
            rgba[di + 1] = 255
            rgba[di + 2] = 255
            rgba[di + 3] = min(255, int(out_a * 255.0 + 0.5))
        else:
            # Strictly #FFFFFF or #B8CDE0 (crisp two-tone cel!)
            if a_h >= 0.5:
                rgba[di], rgba[di + 1], rgba[di + 2] = 255, 255, 255
            else:
                rgba[di], rgba[di + 1], rgba[di + 2] = 184, 205, 224
            rgba[di + 3] = min(255, int(out_a * 255.0 + 0.5))
    return rgba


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


def export_sheet(out_dir, sheet_name, layers, durs, geom, style, shift_dir):
    W, H, PX, PY = geom
    rgba_frames = [
        compose_rgba_frame(hot, wake, style, shift_dir=shift_dir)
        for hot, wake in layers
    ]

    trimmed = []
    for buf in rgba_frames:
        bb = rgba_bbox(buf, W, H, thresh=6)
        if bb is None:
            bb = (PX - 1, PY - 1, PX + 1, PY + 1)
        x0, y0, x1, y1 = bb
        cw, ch = x1 - x0, y1 - y0
        crop = bytearray(cw * ch * 4)
        for y in range(ch):
            src = ((y0 + y) * W + x0) * 4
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
            "sourceSize": {"w": W, "h": H},
            "duration": durs[i],
        })
        cur_x += tw + pad

    png_file = f"{sheet_name}.png"
    json_file = f"{sheet_name}.json"
    write_png(os.path.join(out_dir, png_file), total_w, total_h, atlas)

    doc = {
        "frames": frame_entries,
        "meta": {
            "app": "scripts/build-swipe-fx-explore.py",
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
                            "bounds": {"x": PX, "y": PY, "w": 1, "h": 1},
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
    return rgba_frames, total_w, total_h


# ---------------------------------------------------------------------------
# Contact-sheet preview renderer (all fx_ frames in a row on #2a2f3a)
# Since PPU = 4.0 (4 art px = 1 world px), displaying frames at 1x art px = 4x world scale!
# ---------------------------------------------------------------------------

DIGITS_3X5 = {
    "0": ["111", "101", "101", "101", "111"],
    "1": ["010", "110", "010", "010", "111"],
    "2": ["111", "001", "111", "100", "111"],
    "3": ["111", "001", "111", "001", "111"],
    "4": ["101", "101", "111", "001", "001"],
    "5": ["111", "100", "111", "001", "111"],
    "6": ["111", "100", "111", "101", "111"],
    "7": ["111", "001", "001", "010", "010"],
    "8": ["111", "101", "111", "101", "111"],
    "9": ["111", "101", "111", "001", "111"],
}


def render_preview(out_path, fx_frames, geom, attack_kind):
    W, H, PX, PY = geom
    n = len(fx_frames)
    gw = n * W
    gh = H
    rgba = bytearray(gw * gh * 4)

    # Background #2a2f3a = (42, 47, 58) with subtle vertical cell divider
    bg_row = bytearray([42, 47, 58, 255] * gw)
    for f_idx in range(1, n):
        di = (f_idx * W) * 4
        bg_row[di : di + 4] = bytes((58, 65, 80, 255))
    for y in range(gh):
        rgba[y * gw * 4 : (y + 1) * gw * 4] = bg_row

    def set_px(x, y, col, alpha=1.0):
        if 0 <= x < gw and 0 <= y < gh:
            i = (y * gw + x) * 4
            if alpha >= 1.0:
                rgba[i], rgba[i + 1], rgba[i + 2] = col
            else:
                rgba[i]     = int(rgba[i]     * (1.0 - alpha) + col[0] * alpha)
                rgba[i + 1] = int(rgba[i + 1] * (1.0 - alpha) + col[1] * alpha)
                rgba[i + 2] = int(rgba[i + 2] * (1.0 - alpha) + col[2] * alpha)

    def draw_dashed_rect(x0, y0, x1, y1, col, dash=6, thick=2):
        ix0, iy0, ix1, iy1 = int(round(x0)), int(round(y0)), int(round(x1)), int(round(y1))
        for bx in range(ix0, ix1 + 1):
            if ((bx - ix0) // dash) % 2 == 0:
                for t in range(thick):
                    set_px(bx, iy0 + t, col, 0.55)
                    set_px(bx, iy1 - t, col, 0.55)
        for by in range(iy0, iy1 + 1):
            if ((by - iy0) // dash) % 2 == 0:
                for t in range(thick):
                    set_px(ix0 + t, by, col, 0.55)
                    set_px(ix1 - t, by, col, 0.55)

    def draw_circle_outline(cx, cy, r, col):
        steps = int(r * 6)
        for k in range(steps):
            a = (k / steps) * TWO_PI
            set_px(int(round(cx + math.cos(a) * r)), int(round(cy + math.sin(a) * r)), col, 0.45)

    def draw_label(x0, y0, text, col):
        cx = x0
        for ch in text:
            pat = DIGITS_3X5.get(ch)
            if pat:
                for ry, row_s in enumerate(pat):
                    for rx, bit in enumerate(row_s):
                        if bit == "1":
                            for dy in range(2):
                                for dx in range(2):
                                    set_px(cx + rx * 2 + dx, y0 + ry * 2 + dy, col, 0.75)
                cx += 8

    for f_idx, buf in enumerate(fx_frames):
        ox = f_idx * W
        pcx = ox + PX
        pcy = PY

        # 1) Faint player body circle (R = 12 world px) & faint hitbox outlines
        if attack_kind == "up":
            draw_circle_outline(pcx, pcy + 12.0 * PPU, 12.0 * PPU, (115, 130, 155))
            # Up-swipe hit box: 48 px wide ([-24, +24]), 4..54 px above body -> [-42, +8] from pivot
            draw_dashed_rect(pcx - 24.0 * PPU, pcy - 42.0 * PPU, pcx + 24.0 * PPU, pcy + 8.0 * PPU, (92, 185, 145))
        else:
            draw_circle_outline(pcx - 12.0 * PPU, pcy, 12.0 * PPU, (115, 130, 155))
            # Back-swipe outer hit box: x in [-12, +35.25], y in [-15.75, +15.75] from pivot
            draw_dashed_rect(pcx - 12.0 * PPU, pcy - 15.75 * PPU, pcx + 35.25 * PPU, pcy + 15.75 * PPU, (92, 185, 145))
            # Back-swipe sweet spot: x in [-15.6, +7.2], y in [-14.4, +14.4] from pivot
            draw_dashed_rect(pcx - 15.6 * PPU, pcy - 14.4 * PPU, pcx + 7.2 * PPU, pcy + 14.4 * PPU, (215, 165, 88), dash=4, thick=2)

        # 2) Alpha-composite the fx_ frame
        for y in range(H):
            srow = y * W * 4
            drow = y * gw * 4 + ox * 4
            for x in range(W):
                si = srow + x * 4
                a = buf[si + 3]
                if a:
                    di = drow + x * 4
                    if a == 255:
                        rgba[di]     = buf[si]
                        rgba[di + 1] = buf[si + 1]
                        rgba[di + 2] = buf[si + 2]
                    else:
                        fa = a / 255.0
                        inv = 1.0 - fa
                        rgba[di]     = int(rgba[di]     * inv + buf[si]     * fa + 0.5)
                        rgba[di + 1] = int(rgba[di + 1] * inv + buf[si + 1] * fa + 0.5)
                        rgba[di + 2] = int(rgba[di + 2] * inv + buf[si + 2] * fa + 0.5)

        # 3) Small pivot cross on top
        for k in range(-7, 8):
            set_px(pcx + k, pcy, (235, 85, 85), 0.95)
            set_px(pcx, pcy + k, (235, 85, 85), 0.95)
            set_px(pcx + k, pcy + 1, (235, 85, 85), 0.65)
            set_px(pcx + 1, pcy + k, (235, 85, 85), 0.65)

        # 4) Subtle frame index in top-left corner
        draw_label(ox + 8, 8, str(f_idx), (125, 138, 162))

    write_png(out_path, gw, gh, rgba)


# ---------------------------------------------------------------------------
# Entry point
# ---------------------------------------------------------------------------

CANDIDATES = [
    ("up_a",   "up",   build_up_a,   (0, 2)),
    ("up_b",   "up",   build_up_b,   (0, 2)),
    ("up_c",   "up",   build_up_c,   (0, 2)),
    ("back_a", "back", build_back_a, (-2, 0)),
    ("back_b", "back", build_back_b, (-2, 0)),
    ("back_c", "back", build_back_c, (-2, 0)),
]


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument(
        "--out",
        default=".probe/swipe_fx_explore",
        help="Output directory for generated candidate sheets and previews",
    )
    ap.add_argument("--prefix", default="", help="Sheet name prefix, e.g. swipe_ -> fx_swipe_up_a")
    ap.add_argument("--no-preview", action="store_true", help="Skip the preview contact sheets")
    args = ap.parse_args()
    os.makedirs(args.out, exist_ok=True)

    for name, kind, builder, shift_dir in CANDIDATES:
        layers, durs, geom = builder()
        W, H, PX, PY = geom
        cs_frames, cw, ch = export_sheet(args.out, f"cs_{args.prefix}{name}", layers, durs, geom, "cs", shift_dir)
        fx_frames, fw, fh = export_sheet(args.out, f"fx_{args.prefix}{name}", layers, durs, geom, "fx", shift_dir)
        prev_path = os.path.join(args.out, f"preview_{name}.png")
        if not args.no_preview:
            render_preview(prev_path, fx_frames, geom, kind)
        print(
            f"{name:6s}: frames={len(layers):2d} canvas={W}x{H} ({W/PPU:.0f}x{H/PPU:.0f}w) "
            f"piv=({PX},{PY}) cs={cw}x{ch} fx={fw}x{fh} dur={sum(durs)}ms"
        )


if __name__ == "__main__":
    main()
