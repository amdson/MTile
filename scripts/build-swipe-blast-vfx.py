#!/usr/bin/env python3
"""Generate directional two-fisted force-blast VFX sprite sheets (swipe_blast).

Produces both visual styles in Aseprite JSON array format (matching Drawing/SpriteSheet.cs
and the exact conventions of cs_burst_wave / fx_burst_wave):
  - cs_swipe_blast.png / .json : White hand-drawn clipsheet style (VfxRenderStyle.Clipsheet)
  - fx_swipe_blast.png / .json : Two-tone cel style #FFFFFF + #B8CDE0 (VfxRenderStyle.Sprites)

Animation design (pointing along +X from pivot (64, 132) at PPU=4.0 -> PixelSize=0.25):
  - Canvas: 288 x 264 art px (72 x 66 world px), 13 frames x 17 ms = 221 ms
  - Frames 1-2  : Tight bright air-compression flash / blunt bar at the pivot
  - Frames 3-4  : Peak punch — chunky blunt convex bow-wave surging outward with echo arcs
                  and straight +X speed-streaks forming a cone of displaced air
  - Frames 5-10 : Shock-front eases out to ~50 world px from pivot (~48 world px across)
                  with 2-3 concentric echo arcs and trailing +X speed-streaks
  - Frames 11-13: Front breaks into fading arc fragments / wisps and dissolves cleanly

Pure Python stdlib (zlib + struct + math) — no Pillow required.
"""
import argparse
import json
import math
import os
import struct
import zlib

# ---------------------------------------------------------------------------
# Output geometry & timing (matching cs_burst_wave / fx_burst_wave conventions)
# ---------------------------------------------------------------------------

PPU = 4.0                     # art px per world px (PixelSize = 0.25 in vfx.json)
W, H = 288, 264               # 72 x 66 world px canvas
PX, PY = 64, 132              # pivot: 16 world px from left, vertically centered
FRAME_DUR_MS = 17             # 60 Hz tick matching burst_wave
FRAME_COUNT = 13              # 13 * 17 ms = 221 ms total
DURS_MS = [FRAME_DUR_MS] * FRAME_COUNT


# ---------------------------------------------------------------------------
# Minimal PNG writer (pure stdlib, 8-bit RGBA)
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


def clamp(v, lo=0.0, hi=1.0):
    return lo if v < lo else hi if v > hi else v


def hash1(n):
    x = math.sin(n * 127.1 + 311.7) * 43758.5453123
    return x - math.floor(x)


# ---------------------------------------------------------------------------
# Anti-aliased alpha Mask (2x2 supersampled polygon rasterizer + dilation)
# ---------------------------------------------------------------------------

class Mask:
    __slots__ = ("w", "h", "a")

    def __init__(self, w, h, a=None):
        self.w = w
        self.h = h
        self.a = bytearray(w * h) if a is None else a

    def copy(self):
        return Mask(self.w, self.h, bytearray(self.a))

    def fill_poly(self, pts, opacity=1.0, aa=True):
        """Fill a simple polygon with 2x2 supersampled anti-aliasing (porter-duff over)."""
        if len(pts) < 3 or opacity <= 0.0:
            return
        xs = [p[0] for p in pts]
        ys = [p[1] for p in pts]
        x0 = max(0, int(math.floor(min(xs))) - 1)
        x1 = min(self.w - 1, int(math.ceil(max(xs))) + 1)
        y0 = max(0, int(math.floor(min(ys))) - 1)
        y1 = min(self.h - 1, int(math.ceil(max(ys))) + 1)
        if x1 < x0 or y1 < y0:
            return

        n = len(pts)
        edges = []
        for k in range(n):
            ax, ay = pts[k]
            bx, by = pts[(k + 1) % n]
            if ay == by:
                continue
            if ay > by:
                ax, ay, bx, by = bx, by, ax, ay
            edges.append((ay, by, ax, (bx - ax) / (by - ay)))

        sub = (0.25, 0.75) if aa else (0.5,)
        sub_count = float(len(sub) * len(sub))
        dw, da = self.w, self.a
        op = clamp(opacity, 0.0, 1.0)

        for py in range(y0, y1 + 1):
            cov = {}
            for sy in sub:
                y = py + sy
                xs_hit = []
                for ay, by, ax, slope in edges:
                    if ay <= y < by:
                        xs_hit.append(ax + (y - ay) * slope)
                if len(xs_hit) < 2:
                    continue
                xs_hit.sort()
                for k in range(0, len(xs_hit) - 1, 2):
                    lx, rx = xs_hit[k], xs_hit[k + 1]
                    ix0 = max(x0, int(math.floor(lx)))
                    ix1 = min(x1, int(math.ceil(rx)))
                    for px in range(ix0, ix1 + 1):
                        for sx in sub:
                            if lx <= px + sx <= rx:
                                cov[px] = cov.get(px, 0) + 1
            if not cov:
                continue
            row = py * dw
            for px, c in cov.items():
                sa = op * (c / sub_count)
                if sa > 0.0:
                    dst = da[row + px] / 255.0
                    out = sa + dst * (1.0 - sa)
                    iv = int(out * 255.0 + 0.5)
                    da[row + px] = 255 if iv > 255 else iv

    def dilate(self, radius=3, shift_x=0):
        """Dilated mask (optionally shifted along X) for crisp cel-shaded rim/wake."""
        w, h, src = self.w, self.h, self.a
        out = bytearray(w * h)
        r2 = radius * radius
        offsets = [
            (dx - shift_x, dy)
            for dy in range(-radius, radius + 1)
            for dx in range(-radius, radius + 1)
            if dx * dx + dy * dy <= r2
        ]
        for y in range(h):
            row = y * w
            for x in range(w):
                best = 0
                for dx, dy in offsets:
                    nx, ny = x + dx, y + dy
                    if 0 <= nx < w and 0 <= ny < h:
                        v = src[ny * w + nx]
                        if v > best:
                            best = v
                            if best == 255:
                                break
                out[row + x] = best
        return Mask(w, h, out)


# ---------------------------------------------------------------------------
# Graphic force-blast drawing primitives (all coordinates in world px from pivot)
# ---------------------------------------------------------------------------

def w2a(wx, wy):
    """World px relative to pivot -> art px."""
    return (PX + wx * PPU, PY + wy * PPU)


def draw_compression_disc(mask, cx, half_x, half_y, opacity=1.0, phase=0.0, steps=44):
    """Squashed kinetic compression flash / blunt impact bar at the pivot."""
    pts = []
    for i in range(steps):
        ang = (i / steps) * math.tau
        ca, sa = math.cos(ang), math.sin(ang)
        # Tight pinched-bar superellipse (flatter front/back, crisp vertical shoulders)
        sx = math.copysign(abs(ca) ** 0.72, ca)
        sy = math.copysign(abs(sa) ** 0.90, sa)
        # Forward punch bulge on +X, flatter braced rear on -X
        bulge = 1.24 if sx > 0.0 else 0.72
        wob = 1.0 + 0.05 * math.sin(ang * 3.0 + phase)
        pts.append(w2a(cx + sx * half_x * bulge * wob, sy * half_y * wob))
    mask.fill_poly(pts, opacity=opacity)


def draw_bow_wave(
    mask,
    x_nose,
    half_h,
    bow_depth,
    thick_nose,
    u_min=-1.0,
    u_max=1.0,
    opacity=1.0,
    end_taper=0.22,
    bow_pow=1.75,
    wobble=0.32,
    notches=0,
    notch_depth=0.0,
    phase=0.0,
    steps=48,
):
    """Draw a chunky, blunt convex bow-wave (or curved arc fragment on [u_min, u_max]).

    Thickest at the center nose (u=0), sweeping gently back along +/-Y like a pressure
    bow-wave rather than a semicircular razor crescent, with clean blunt shoulders.
    """
    if u_max <= u_min or thick_nose <= 0.1 or opacity <= 0.0:
        return

    front_pts = []
    back_pts = []
    span = u_max - u_min
    is_fragment = (u_min > -0.98) or (u_max < 0.98)

    for i in range(steps + 1):
        f = i / steps
        u = u_min + f * span
        y = u * half_h

        # Convex bow curve: blunt nose near u=0, sweeping back smoothly toward shoulders
        au = abs(u)
        curve = au ** bow_pow
        # Subtle organic hand-inked ripple
        wob_f = (
            0.55 * math.sin(u * 4.0 + phase)
            + 0.45 * math.cos(u * 6.5 - phase * 1.1)
        ) * wobble * (0.30 + 0.70 * (1.0 - 0.5 * au))
        xf = x_nose - bow_depth * curve + wob_f

        # Chunky thickness profile: thickest in the middle, sturdy blunt shoulders
        base_prof = max(0.0, 1.0 - au * au) ** 0.56
        prof = end_taper + (1.0 - end_taper) * base_prof

        # Clean rounded end caps
        cap = math.sin(math.pi * f) ** 0.34 if is_fragment else math.sin(math.pi * f) ** 0.25
        thick = thick_nose * prof * cap

        # Crisp asymmetric wind-shear cuts on the trailing back face (not bumpy scallops)
        if notches > 0 and notch_depth > 0.0 and 0.12 < f < 0.88:
            nu = f * notches + phase * 0.23
            frac = nu % 1.0
            # Narrow sharp notch bite rather than wide scallop
            dist = min(frac, 1.0 - frac)
            bite = (max(0.0, 1.0 - dist * 5.2) ** 1.6) * notch_depth * (0.35 + 0.65 * base_prof)
            thick = max(0.45, thick - bite)

        xb = xf - thick
        front_pts.append(w2a(xf, y))
        back_pts.append(w2a(xb, y))

    mask.fill_poly(front_pts + list(reversed(back_pts)), opacity=opacity)


def draw_speed_streak(mask, x0, y0, length, half_w, tilt_deg=0.0, opacity=1.0):
    """Draw a crisp kinetic straight speed-streak along +X (sharp tapered tail, firm dart head)."""
    if length <= 0.4 or half_w <= 0.1 or opacity <= 0.0:
        return
    rad = math.radians(tilt_deg)
    ca, sa = math.cos(rad), math.sin(rad)
    px, py = -sa, ca

    # Sleek kinetic air-streak: crisp leading lance nose, widest at 78%, clean straight taper to tail
    local = [
        (length,          0.0),
        (length * 0.80,   half_w),
        (length * 0.30,   half_w * 0.42),
        (0.0,             0.0),
        (length * 0.30,  -half_w * 0.42),
        (length * 0.80,  -half_w),
    ]
    pts = [w2a(x0 + lx * ca + ly * px, y0 + lx * sa + ly * py) for lx, ly in local]
    mask.fill_poly(pts, opacity=opacity)


def draw_pressure_mote(mask, cx, cy, len_x, half_y, tilt_deg=0.0, opacity=1.0):
    """Small curved/chunky air wisp mote for final breakup frames."""
    if len_x <= 0.2 or half_y <= 0.1 or opacity <= 0.0:
        return
    rad = math.radians(tilt_deg)
    ca, sa = math.cos(rad), math.sin(rad)
    px, py = -sa, ca
    local = [
        ( len_x * 0.50,  0.0),
        ( len_x * 0.12,  half_y),
        (-len_x * 0.50,  half_y * 0.22),
        (-len_x * 0.50, -half_y * 0.22),
        ( len_x * 0.12, -half_y),
    ]
    pts = [w2a(cx + lx * ca + ly * px, cy + lx * sa + ly * py) for lx, ly in local]
    mask.fill_poly(pts, opacity=opacity)


# ---------------------------------------------------------------------------
# Compose all 13 frames into (hot_mask, wake_mask) pairs
# ---------------------------------------------------------------------------

def build_swipe_blast_layers():
    """Return 13 (hot_mask, wake_mask) frames for the directional two-fisted force blast."""
    layers = []

    # Hand-tuned ease-out schedule (world px) for frames 0..12 (1-indexed: frames 1..13):
    #   F1-2  (i=0,1)  : compression flash at pivot
    #   F3-4  (i=2,3)  : peak readable shock-front + echo arcs + speed-streaks
    #   F5-10 (i=4..9) : eases out to ~50 world px from pivot, ~48 world px full width
    #   F11-13(i=10..12): front breaks into fading arc fragments / wisps

    # Main shock-front table for frames i=2..9 (F3..F10):
    # (x_nose, half_h, bow_depth, thick_nose, opacity)
    front_schedule = {
        2: (28.5, 20.8,  9.2, 11.4, 1.00),  # F3: explosive snap — thickest, punchiest front
        3: (36.5, 23.2, 10.6, 10.4, 1.00),  # F4: peak readable blast — near full width, bold echoes
        4: (41.8, 24.0, 11.4,  8.8, 0.98),  # F5: full ~48 world px width across
        5: (45.4, 24.2, 11.8,  7.4, 0.96),  # F6: cruising outward, easing
        6: (47.8, 24.2, 12.0,  6.2, 0.94),  # F7: decelerating
        7: (49.3, 24.0, 12.1,  5.2, 0.90),  # F8: approaching ~50 world px reach
        8: (50.2, 23.8, 12.2,  4.3, 0.85),  # F9: full ~50 world px reach, thinning
        9: (50.8, 23.4, 12.3,  3.6, 0.78),  # F10: rear shearing before breakup
    }

    # Staggered kinetic speed-streak tracks along +X:
    # (y_base, tilt_deg, start_x, speed, length_base, half_w, min_f, max_f)
    streak_defs = [
        (  0.6,   0.5,  1.5, 1.02, 16.5, 1.45, 2, 9),   # strong central shove jet
        ( -6.8,  -4.5,  5.5, 0.92, 12.5, 1.05, 2, 8),   # upper inner streak (staggered ahead)
        (  7.6,   5.0,  2.5, 0.98, 14.0, 1.10, 2, 9),   # lower inner streak (staggered behind)
        (-13.8,  -8.5,  8.0, 0.88, 10.5, 0.90, 3, 7),   # upper outer cone streak
        ( 13.0,   8.0,  4.5, 0.90, 11.2, 0.92, 2, 8),   # lower outer cone streak
    ]

    for i in range(FRAME_COUNT):
        hot = Mask(W, H)
        wake = Mask(W, H)
        ph = i * 0.65

        # ------------------------------------------------------------------
        # F1 (i=0): Tight bright compression flash at the pivot (squashed disc / short thick bar)
        # ------------------------------------------------------------------
        if i == 0:
            # Squashed kinetic compression bar right where the fists meet the air
            draw_compression_disc(wake, 1.8, 3.8, 10.2, opacity=0.92, phase=0.2)
            draw_compression_disc(hot,  2.6, 2.8,  8.8, opacity=1.00, phase=0.2)
            # Crisp forward pressure cap + vertical compression pinch flares
            draw_bow_wave(
                hot, x_nose=6.8, half_h=9.6, bow_depth=2.0, thick_nose=3.4,
                opacity=0.98, end_taper=0.26, bow_pow=1.65, wobble=0.20, phase=0.3,
            )
            # Short snapping horizontal force kicks at center & flanks
            draw_speed_streak(hot,  -1.5,  0.0,  9.5, 1.35, tilt_deg=  0.0, opacity=0.95)
            draw_speed_streak(wake, -2.0, -7.2,  7.5, 1.00, tilt_deg=-14.0, opacity=0.80)
            draw_speed_streak(wake, -2.0,  7.2,  7.5, 1.00, tilt_deg= 14.0, opacity=0.80)

        # ------------------------------------------------------------------
        # F2 (i=1): Compression bar snaps and punches forward into a bulging blast core
        # ------------------------------------------------------------------
        elif i == 1:
            # Intense core flash contracting at pivot as the wave launches
            draw_compression_disc(wake, 2.2, 4.2, 11.4, opacity=0.84, phase=0.8)
            draw_compression_disc(hot,  3.0, 3.0,  9.4, opacity=0.96, phase=0.8)
            # Thick blunt shock-nose punching straight out of the flash
            draw_bow_wave(
                wake, x_nose=14.8, half_h=15.0, bow_depth=5.4, thick_nose=10.2,
                opacity=0.94, end_taper=0.26, bow_pow=1.72, wobble=0.28,
                notches=3, notch_depth=1.4, phase=0.9,
            )
            draw_bow_wave(
                hot, x_nose=16.6, half_h=14.4, bow_depth=5.2, thick_nose=7.8,
                opacity=1.00, end_taper=0.26, bow_pow=1.72, wobble=0.24,
                phase=0.9,
            )
            # First kinetic speed-streaks erupting from the pivot into the front
            draw_speed_streak(hot,  0.5,  0.0, 14.0, 1.55, tilt_deg= 0.0, opacity=0.96)
            draw_speed_streak(hot,  2.0, -6.4, 10.5, 1.05, tilt_deg=-6.0, opacity=0.86)
            draw_speed_streak(hot,  0.8,  6.8, 11.2, 1.08, tilt_deg= 6.0, opacity=0.86)

        # ------------------------------------------------------------------
        # F3..F10 (i=2..9): Main blunt bow-wave + 2-3 concentric echo arcs + +X speed-streaks
        # ------------------------------------------------------------------
        elif i <= 9:
            x_nose, half_h, bow_depth, thick_nose, f_op = front_schedule[i]
            u_prog = (i - 2) / 7.0  # 0.0 at F3 .. 1.0 at F10

            # 1) Concentric echo arcs trailing inside the displaced-air cone (2-3 thinner arcs)
            # Echo 1 (primary trailing pressure ripple)
            e1_x = x_nose - (12.2 - 3.6 * u_prog)
            e1_h = half_h * (0.72 + 0.07 * u_prog)
            e1_bow = bow_depth * 0.70
            e1_th = max(1.4, 3.8 * (1.0 - 0.56 * u_prog))
            e1_op = clamp(0.86 * (1.0 - 0.52 * u_prog), 0.24, 0.90)
            draw_bow_wave(
                wake, e1_x - 0.7, e1_h * 1.01, e1_bow, e1_th * 1.22,
                opacity=e1_op, end_taper=0.16, bow_pow=1.75, wobble=0.26,
                phase=ph + 1.1,
            )
            if i <= 7:
                draw_bow_wave(
                    hot, e1_x, e1_h * 0.96, e1_bow * 0.96, e1_th * 0.68,
                    opacity=e1_op * 0.85, end_taper=0.16, bow_pow=1.75, wobble=0.20,
                    phase=ph + 1.1,
                )

            # Echo 2 (mid-cone pressure arc)
            e2_x = x_nose - (21.5 - 6.8 * u_prog)
            e2_h = half_h * (0.50 + 0.09 * u_prog)
            e2_bow = bow_depth * 0.48
            e2_th = max(1.1, 2.8 * (1.0 - 0.60 * u_prog))
            e2_op = clamp(0.72 * (1.0 - 0.66 * u_prog), 0.16, 0.76)
            if e2_x > 4.5 and e2_op > 0.18:
                draw_bow_wave(
                    wake, e2_x - 0.5, e2_h * 1.01, e2_bow, e2_th * 1.20,
                    opacity=e2_op, end_taper=0.14, bow_pow=1.72, wobble=0.22,
                    phase=ph + 2.3,
                )
                if i <= 5:
                    draw_bow_wave(
                        hot, e2_x, e2_h * 0.94, e2_bow * 0.95, e2_th * 0.55,
                        opacity=e2_op * 0.70, end_taper=0.14, bow_pow=1.72, wobble=0.18,
                        phase=ph + 2.3,
                    )

            # Echo 3 (compact inner ripple near pivot on F4..F7 for 3-echo cone depth)
            if 3 <= i <= 7:
                u3 = (i - 3) / 4.0
                e3_x = 9.5 + 14.5 * (1.0 - (1.0 - u3) ** 1.7)
                e3_h = half_h * (0.31 + 0.12 * u3)
                e3_th = max(1.0, 2.2 * (1.0 - 0.55 * u3))
                e3_op = clamp(0.62 * (1.0 - 0.65 * u3), 0.16, 0.65)
                draw_bow_wave(
                    wake, e3_x, e3_h, bow_depth * 0.34, e3_th,
                    opacity=e3_op, end_taper=0.14, bow_pow=1.70, wobble=0.20,
                    phase=ph + 3.5,
                )

            # 2) Tight residual pivot flash on F3 only (bridges F2 -> F3 cleanly)
            if i == 2:
                draw_compression_disc(wake, 2.8, 2.4, 6.2, opacity=0.55, phase=1.4)
                draw_compression_disc(hot,  3.2, 1.6, 4.8, opacity=0.68, phase=1.4)

            # 3) Straight kinetic +X speed-streaks staggered inside the displaced-air cone
            for idx, (yb, tilt, sx0, spd, l_base, hw_base, f_lo, f_hi) in enumerate(streak_defs):
                if i < f_lo or i > f_hi:
                    continue
                travel = (x_nose - 14.0) * (0.24 + 0.62 * u_prog) * spd
                x_tail = sx0 + travel
                y_cur = yb * (0.84 + 0.22 * u_prog)
                au_y = min(0.95, abs(y_cur) / max(1.0, half_h))
                x_front_at_y = x_nose - bow_depth * (au_y ** 1.75) - thick_nose * 0.45
                max_len = x_front_at_y - x_tail
                if max_len < 3.2:
                    continue
                s_len = min(max_len, l_base * (1.06 - 0.42 * u_prog))
                s_hw = hw_base * (1.0 - 0.46 * u_prog)
                s_op = clamp((0.92 if idx == 0 else 0.78) * (1.0 - 0.64 * u_prog), 0.22, 0.94)
                draw_speed_streak(wake, x_tail - 1.0, y_cur, s_len + 1.4, s_hw * 1.22, tilt_deg=tilt, opacity=s_op * 0.88)
                if i <= 6 or idx == 0:
                    draw_speed_streak(hot, x_tail, y_cur, s_len, s_hw * 0.76, tilt_deg=tilt, opacity=s_op)

            # 4) Main thick blunt bowed shock-front (proportional wake + bold blazing hot front)
            wake_shift = 2.0 - 0.8 * u_prog
            wake_thick = thick_nose * 1.12 + 1.0 * (1.0 - 0.5 * u_prog)
            hot_thick = thick_nose * (0.78 - 0.04 * u_prog)
            # Crisp wind-shear tear notches only moderately on mid/late frames
            notch_n = 3 if i <= 5 else 4
            notch_d = (1.1 + 1.4 * u_prog) * (thick_nose / 10.0)
            draw_bow_wave(
                wake,
                x_nose=x_nose - wake_shift,
                half_h=half_h * 1.01,
                bow_depth=bow_depth * 1.01,
                thick_nose=wake_thick,
                opacity=f_op * 0.95,
                end_taper=0.22,
                bow_pow=1.75,
                wobble=0.32,
                notches=notch_n,
                notch_depth=notch_d * 1.35,
                phase=ph,
            )
            draw_bow_wave(
                hot,
                x_nose=x_nose,
                half_h=half_h,
                bow_depth=bow_depth,
                thick_nose=hot_thick,
                opacity=f_op,
                end_taper=0.22,
                bow_pow=1.75,
                wobble=0.26,
                notches=notch_n,
                notch_depth=notch_d * 0.55,
                phase=ph,
            )

        # ------------------------------------------------------------------
        # F11 (i=10): Front breaks into 3 bold curved arc fragments + fading echo/streak wisps
        # ------------------------------------------------------------------
        elif i == 10:
            x_nose = 51.3
            half_h = 23.6
            bow_depth = 12.4
            # Three separated convex arc fragments (center cap + upper/lower shoulders)
            frags = [
                (-0.34,  0.34, 3.4, 0.84),  # center cap
                (-0.96, -0.46, 3.0, 0.78),  # upper shoulder
                ( 0.46,  0.96, 3.0, 0.78),  # lower shoulder
            ]
            for u0, u1, th, op in frags:
                draw_bow_wave(
                    wake, x_nose - 1.4, half_h * 1.01, bow_depth, th * 1.30,
                    u_min=u0, u_max=u1, opacity=op * 0.90, end_taper=0.28,
                    bow_pow=1.75, wobble=0.45, notches=2, notch_depth=0.9, phase=ph + u0 * 2.0,
                )
                draw_bow_wave(
                    hot, x_nose, half_h, bow_depth, th * 0.76,
                    u_min=u0 + 0.03, u_max=u1 - 0.03, opacity=op, end_taper=0.28,
                    bow_pow=1.75, wobble=0.35, phase=ph + u0 * 2.0,
                )
            # Two broken inner echo wisps
            draw_bow_wave(
                wake, 41.2, 16.5, 8.2, 2.2, u_min=-0.78, u_max=-0.16,
                opacity=0.52, end_taper=0.25, bow_pow=1.75, wobble=0.35, phase=ph + 1.3,
            )
            draw_bow_wave(
                wake, 41.4, 16.5, 8.2, 2.2, u_min=0.16, u_max=0.78,
                opacity=0.52, end_taper=0.25, bow_pow=1.75, wobble=0.35, phase=ph + 2.1,
            )
            # Fading short +X air streaks
            draw_speed_streak(wake, 28.5,  0.0, 10.5, 1.10, tilt_deg= 0.0, opacity=0.55)
            draw_speed_streak(hot,  30.0,  0.0,  8.0, 0.72, tilt_deg= 0.0, opacity=0.50)
            draw_speed_streak(wake, 26.5, -9.0,  8.5, 0.90, tilt_deg=-5.0, opacity=0.48)
            draw_speed_streak(wake, 26.5,  9.0,  8.5, 0.90, tilt_deg= 5.0, opacity=0.48)

        # ------------------------------------------------------------------
        # F12 (i=11): Fragments split & shrink into 5 drifting wisps
        # ------------------------------------------------------------------
        elif i == 11:
            x_nose = 52.2
            half_h = 24.0
            bow_depth = 12.6
            frags = [
                (-0.22,  0.18, 2.5, 0.58),
                (-0.62, -0.34, 2.2, 0.54),
                ( 0.34,  0.62, 2.2, 0.54),
                (-0.98, -0.74, 2.0, 0.48),
                ( 0.74,  0.98, 2.0, 0.48),
            ]
            for idx, (u0, u1, th, op) in enumerate(frags):
                x_jit = (hash1(idx + 31) - 0.5) * 1.4
                draw_bow_wave(
                    wake, x_nose - 0.9 + x_jit, half_h, bow_depth, th * 1.25,
                    u_min=u0, u_max=u1, opacity=op * 0.92, end_taper=0.25,
                    bow_pow=1.75, wobble=0.35, phase=ph + idx * 1.1,
                )
                if idx < 3:
                    draw_bow_wave(
                        hot, x_nose + x_jit, half_h, bow_depth, th * 0.68,
                        u_min=u0 + 0.03, u_max=u1 - 0.03, opacity=op * 0.85, end_taper=0.25,
                        bow_pow=1.75, wobble=0.28, phase=ph + idx * 1.1,
                    )
            # Soft trailing horizontal air motes
            draw_pressure_mote(wake, 39.5,  0.5, 7.2, 0.95, tilt_deg= 0.0, opacity=0.40)
            draw_pressure_mote(wake, 36.5, -10.5, 6.2, 0.80, tilt_deg=-6.0, opacity=0.36)
            draw_pressure_mote(wake, 36.5,  10.5, 6.2, 0.80, tilt_deg= 6.0, opacity=0.36)

        # ------------------------------------------------------------------
        # F13 (i=12): Final faint fading wisps dissolving cleanly
        # ------------------------------------------------------------------
        else:
            x_nose = 53.0
            half_h = 24.4
            bow_depth = 12.8
            wisps = [
                (-0.14,  0.10, 1.8, 0.34),
                (-0.56, -0.38, 1.6, 0.30),
                ( 0.38,  0.56, 1.6, 0.30),
                (-0.94, -0.78, 1.5, 0.26),
                ( 0.78,  0.94, 1.5, 0.26),
            ]
            for idx, (u0, u1, th, op) in enumerate(wisps):
                x_jit = (hash1(idx + 53) - 0.5) * 1.6
                draw_bow_wave(
                    wake, x_nose + x_jit, half_h, bow_depth, th * 1.15,
                    u_min=u0, u_max=u1, opacity=op, end_taper=0.22,
                    bow_pow=1.75, wobble=0.28, phase=ph + idx * 1.4,
                )
            draw_pressure_mote(wake, 43.0, -0.4, 5.2, 0.70, tilt_deg= 0.0, opacity=0.24)
            draw_pressure_mote(wake, 40.5, -11.5, 4.6, 0.62, tilt_deg=-5.0, opacity=0.22)
            draw_pressure_mote(wake, 40.5,  11.5, 4.6, 0.62, tilt_deg= 5.0, opacity=0.22)

        layers.append((hot, wake))

    return layers


# ---------------------------------------------------------------------------
# Style compositing & Aseprite-JSON-array sheet export
# ---------------------------------------------------------------------------

def compose_rgba_frame(hot, wake, style):
    """Turn (hot, wake) masks into straight-alpha RGBA matching cs_* or fx_* style."""
    rgba = bytearray(W * H * 4)
    if style == "cs":
        # Hand-drawn clipsheet: pure white ink (#FFFFFF) with soft silver-white wake
        w_col = (224, 230, 238)
        h_col = (255, 255, 255)
        wake_alpha_scale = 0.78
        wake_final = wake
    else:
        # Two-tone cel style: pure #FFFFFF hot front over #B8CDE0 cel-shaded wake + rim
        w_col = (184, 205, 224)  # exact #B8CDE0
        h_col = (255, 255, 255)  # exact #FFFFFF
        wake_alpha_scale = 0.98
        # Dilate hot slightly into wake (biased 1 px back along -X) so every cel silhouette
        # carries a crisp #B8CDE0 rim/shadow matching fx_burst_wave
        wake_final = wake.copy()
        hot_rim = hot.dilate(radius=3, shift_x=-1)
        for i in range(W * H):
            va = int(hot_rim.a[i] * 0.94)
            if va > wake_final.a[i]:
                wake_final.a[i] = va

    ha = hot.a
    wa = wake_final.a
    for i in range(W * H):
        a_h = ha[i] / 255.0
        a_w = (wa[i] / 255.0) * wake_alpha_scale
        if a_h == 0.0 and a_w == 0.0:
            continue
        out_a = a_h + a_w * (1.0 - a_h)
        if out_a <= 1e-6:
            continue
        inv = 1.0 / out_a
        w_term = a_w * (1.0 - a_h)
        di = i * 4
        rgba[di]     = min(255, int((h_col[0] * a_h + w_col[0] * w_term) * inv + 0.5))
        rgba[di + 1] = min(255, int((h_col[1] * a_h + w_col[1] * w_term) * inv + 0.5))
        rgba[di + 2] = min(255, int((h_col[2] * a_h + w_col[2] * w_term) * inv + 0.5))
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


def export_sheet(out_dir, sheet_name, layers, style):
    rgba_frames = [compose_rgba_frame(hot, wake, style) for hot, wake in layers]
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
            "duration": DURS_MS[i],
        })
        cur_x += tw + pad

    png_file = f"{sheet_name}.png"
    json_file = f"{sheet_name}.json"
    write_png(os.path.join(out_dir, png_file), total_w, total_h, atlas)

    doc = {
        "frames": frame_entries,
        "meta": {
            "app": "scripts/build-swipe-blast-vfx.py",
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
    return total_w, total_h


def main():
    repo = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument(
        "--out",
        default=os.path.join(repo, "Assets", "AnimationEffects"),
        help="Output directory for swipe_blast sheets",
    )
    args = ap.parse_args()

    layers = build_swipe_blast_layers()

    cw, ch = export_sheet(args.out, "cs_swipe_blast", layers, "cs")
    fw, fh = export_sheet(args.out, "fx_swipe_blast", layers, "fx")
    total_ms = sum(DURS_MS)

    print(
        f"cs_swipe_blast: frames={FRAME_COUNT} ({FRAME_DUR_MS} ms/frame, {total_ms} ms total), "
        f"frame_size={W}x{H} ({W/PPU:.1f}x{H/PPU:.1f} world px @ PPU={PPU:.1f}), "
        f"pivot=({PX}, {PY}), atlas={cw}x{ch}"
    )
    print(
        f"fx_swipe_blast: frames={FRAME_COUNT} ({FRAME_DUR_MS} ms/frame, {total_ms} ms total), "
        f"frame_size={W}x{H} ({W/PPU:.1f}x{H/PPU:.1f} world px @ PPU={PPU:.1f}), "
        f"pivot=({PX}, {PY}), atlas={fw}x{fh}"
    )


if __name__ == "__main__":
    main()
