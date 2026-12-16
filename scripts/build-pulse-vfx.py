#!/usr/bin/env python3
"""Generate the expanding force-wave VFX sprite sheets for PulseAction.

Produces both visual styles in Aseprite JSON array format (matching Drawing/SpriteSheet.cs):
  - cs_pulse_wave.png / .json : Bold hand-inked white/silver clipsheet style (VfxRenderStyle.Clipsheet)
  - fx_pulse_wave.png / .json : Crisp two-tone cel style #FFFFFF + #B8CDE0 (VfxRenderStyle.Sprites)

Geometry is calibrated directly to PulseAction's hitbox expansion:
  StartRadius = 14.4 world px, EndRadius = 60.0 world px (outer edge ~68.4 world px)
  1f lead-in + 18f active expansion + 3f shattering fade = 22 frames (366 ms).

Pure Python stdlib (zlib + struct + math) — no Pillow required.
"""
import argparse
import json
import math
import os
import struct
import zlib

TWO_PI = math.pi * 2.0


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


def smoothstep(e0, e1, x):
    if e1 == e0:
        return 1.0 if x >= e1 else 0.0
    t = clamp((x - e0) / (e1 - e0))
    return t * t * (3.0 - 2.0 * t)


def angle_diff(a, b):
    d = (a - b + math.pi) % TWO_PI - math.pi
    return d


def hash1(n):
    x = math.sin(n * 127.1 + 311.7) * 43758.5453123
    return x - math.floor(x)


class Canvas:
    """Straight-alpha RGBA canvas with crisp graphic drawing primitives."""

    def __init__(self, w, h):
        self.w = w
        self.h = h
        self.buf = bytearray(w * h * 4)

    def blend_px(self, x, y, r, g, b, a):
        if a <= 0 or x < 0 or y < 0 or x >= self.w or y >= self.h:
            return
        i = (y * self.w + x) * 4
        sa = a / 255.0
        da = self.buf[i + 3] / 255.0
        out_a = sa + da * (1.0 - sa)
        if out_a <= 1e-6:
            return
        inv = 1.0 / out_a
        self.buf[i] = int(clamp((r * sa + self.buf[i] * da * (1.0 - sa)) * inv, 0, 255))
        self.buf[i + 1] = int(clamp((g * sa + self.buf[i + 1] * da * (1.0 - sa)) * inv, 0, 255))
        self.buf[i + 2] = int(clamp((b * sa + self.buf[i + 2] * da * (1.0 - sa)) * inv, 0, 255))
        self.buf[i + 3] = int(clamp(out_a * 255.0, 0, 255))

    def bbox(self, thresh=8):
        w, h, b = self.w, self.h, self.buf
        minx, miny, maxx, maxy = w, h, -1, -1
        for y in range(h):
            row = y * w * 4
            for x in range(w):
                if b[row + x * 4 + 3] >= thresh:
                    if x < minx: minx = x
                    if x > maxx: maxx = x
                    if y < miny: miny = y
                    if y > maxy: maxy = y
        if maxx < minx:
            return None
        return (minx, miny, maxx + 1, maxy + 1)

    def crop(self, x0, y0, x1, y1):
        cw, ch = x1 - x0, y1 - y0
        out = bytearray(cw * ch * 4)
        for y in range(ch):
            src = ((y0 + y) * self.w + x0) * 4
            dst = y * cw * 4
            out[dst : dst + cw * 4] = self.buf[src : src + cw * 4]
        return cw, ch, out

    def fill_poly(self, pts, color, aa=True):
        """Fill a simple polygon with optional 2x2 supersampled anti-aliasing."""
        if len(pts) < 3:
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

        r, g, b, a = color
        sub = (0.25, 0.75) if aa else (0.5,)
        sub_count = len(sub) * len(sub)

        for py in range(y0, y1 + 1):
            # Gather scanline spans for each sub-y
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
            for px, c in cov.items():
                eff_a = int(a * (c / sub_count))
                if eff_a > 0:
                    self.blend_px(px, py, r, g, b, eff_a)


def draw_crescent_arc(
    canvas,
    cx,
    cy,
    radius,
    center_ang,
    half_span,
    max_thick,
    color,
    outer_wobble=0.0,
    inner_notches=0,
    notch_depth=0.0,
    phase=0.0,
    skew=0.0,
    steps=40,
):
    """Draw a razor-tapered graphic crescent wave arc (thick crest, needle tips)."""
    outer_pts = []
    inner_pts = []
    for i in range(steps + 1):
        t = i / steps  # 0..1 along arc
        ang = center_ang + (t * 2.0 - 1.0) * half_span
        # Asymmetric crest profile: sin(pi*t)^p shifted by skew
        t_skew = clamp(t ** (1.0 + skew))
        profile = math.sin(math.pi * t_skew) ** 1.15
        # Organic hand-drawn outer wobble
        wob = (
            math.sin(ang * 3.0 + phase) * 0.55
            + math.cos(ang * 5.0 - phase * 1.3) * 0.45
        ) * outer_wobble * (0.35 + 0.65 * profile)
        r_out = radius + wob
        thick = max_thick * profile
        if inner_notches > 0 and profile > 0.18:
            # Sharp kinetic wind-shear notches biting into the trailing inner edge
            u = t * inner_notches + phase * 0.37
            saw = abs(((u % 1.0) * 2.0) - 1.0)
            bite = (1.0 - saw) ** 1.8 * notch_depth * profile
            thick = max(0.8, thick - bite)
        r_in = max(1.0, r_out - thick)
        ca, sa = math.cos(ang), math.sin(ang)
        outer_pts.append((cx + ca * r_out, cy + sa * r_out))
        inner_pts.append((cx + ca * r_in, cy + sa * r_in))

    poly = outer_pts + list(reversed(inner_pts))
    canvas.fill_poly(poly, color)


def draw_closed_shock_ring(
    canvas,
    cx,
    cy,
    radius,
    base_thick,
    color,
    phase=0.0,
    wobble=3.0,
    thick_var=0.45,
    notches=7,
    notch_depth=0.0,
    steps=96,
):
    """Draw a full 360-degree ragged, hand-inked pressure ring with varying wall thickness."""
    # Split into 2 overlapping closed halves so polygon rasterizer never self-intersects
    # and can render cleanly with a hole in the center.
    half_steps = steps // 2
    for side in range(2):
        outer_pts = []
        inner_pts = []
        for i in range(half_steps + 1):
            ang = (side * half_steps + i) / steps * TWO_PI
            wob = (
                math.sin(ang * 2.0 + phase) * 0.45
                + math.cos(ang * 3.0 - phase * 1.1) * 0.35
                + math.sin(ang * 5.0 + phase * 1.7) * 0.20
            ) * wobble
            r_out = radius + wob
            # Vary wall thickness organically around the perimeter
            tmod = (
                1.0
                + thick_var * 0.60 * math.sin(ang * 2.0 - phase * 0.8)
                + thick_var * 0.40 * math.cos(ang * 3.0 + phase * 1.4)
            )
            thick = max(1.8, base_thick * tmod)
            if notches > 0 and notch_depth > 0.0:
                u = (ang / TWO_PI) * notches + phase * 0.21
                tooth = abs(((u % 1.0) * 2.0) - 1.0)
                thick = max(1.4, thick - ((1.0 - tooth) ** 2.2) * notch_depth)
            r_in = max(1.0, r_out - thick)
            ca, sa = math.cos(ang), math.sin(ang)
            outer_pts.append((cx + ca * r_out, cy + sa * r_out))
            inner_pts.append((cx + ca * r_in, cy + sa * r_in))
        canvas.fill_poly(outer_pts + list(reversed(inner_pts)), color)


def draw_spike(canvas, cx, cy, ang, r_inner, r_outer, half_w, color, bend=0.0):
    """Draw a sharp tapered radial force needle/spike (4-point kite)."""
    ca, sa = math.cos(ang), math.sin(ang)
    px, py = -sa, ca
    r_mid = r_inner + (r_outer - r_inner) * 0.34
    p_tip = (cx + ca * r_outer + px * bend, cy + sa * r_outer + py * bend)
    p_tail = (cx + ca * r_inner, cy + sa * r_inner)
    p_l = (cx + ca * r_mid + px * half_w, cy + sa * r_mid + py * half_w)
    p_r = (cx + ca * r_mid - px * half_w, cy + sa * r_mid - py * half_w)
    canvas.fill_poly([p_tip, p_l, p_tail, p_r], color)


def draw_diamond(canvas, cx, cy, size_x, size_y, ang, color):
    ca, sa = math.cos(ang), math.sin(ang)
    pts = [
        (cx + ca * size_x, cy + sa * size_x),
        (cx - sa * size_y, cy + ca * size_y),
        (cx - ca * size_x, cy - sa * size_x),
        (cx + sa * size_y, cy - ca * size_y),
    ]
    canvas.fill_poly(pts, color)


def draw_star_core(canvas, cx, cy, r_core, r_rays, num_rays, rot, color):
    """Crisp jagged starburst core flash."""
    pts = []
    for k in range(num_rays * 2):
        ang = rot + (k / (num_rays * 2)) * TWO_PI
        if k % 2 == 0:
            rr = r_rays * (0.78 + 0.32 * hash1(k * 3.1 + rot))
        else:
            rr = r_core * (0.85 + 0.25 * hash1(k * 7.3 + rot))
        pts.append((cx + math.cos(ang) * rr, cy + math.sin(ang) * rr))
    canvas.fill_poly(pts, color)


def palette_for(style):
    """Colors matching each MTile VFX style."""
    if style == "cs":
        # Hand-drawn clipsheet: pure white + cool silver-gray shades (like cs_slash_crescent/cs_air_hammer)
        return {
            "hot": (255, 255, 255, 255),
            "mid": (232, 236, 242, 245),
            "shade": (195, 202, 214, 215),
            "faint": (175, 182, 196, 150),
            "ghost": (165, 172, 186, 95),
        }
    else:
        # Cel-shaded sprite sheets: opaque two-tone #FFFFFF + #B8CDE0 + #7D98B8 (like fx_air_hammer/fx_slash_b)
        return {
            "hot": (255, 255, 255, 255),
            "mid": (236, 245, 252, 255),
            "shade": (184, 205, 224, 248),
            "faint": (152, 180, 208, 205),
            "ghost": (132, 162, 194, 130),
        }


def render_pulse_frame(frame_idx, style, canvas_px=520, px_per_world=3.5):
    """Render one frame (0..8) of the expanding wave of force.

    px_per_world = 3.5 -> PixelSize = 0.2857 world px/art px (~1:1 native screen px at 3.5x zoom).
    520 art px = 148.6 world px diameter (74.3 world px radius, covering full 68.4 px reach + shatter).
    """
    c = Canvas(canvas_px, canvas_px)
    cx = cy = canvas_px * 0.5
    s = px_per_world
    pal = palette_for(style)
    hot, mid, shade, faint, ghost = pal["hot"], pal["mid"], pal["shade"], pal["faint"], pal["ghost"]

    # Deterministic slight angular offset so the wave feels alive, never cardinal-locked
    rot0 = 0.27

    if frame_idx == 0:
        # Frame 0 (1f lead-in before hitbox opens): tight compressed core + crackling tension shell
        draw_star_core(c, cx, cy, 5.2 * s, 16.5 * s, 8, rot0 + 0.15, shade)
        draw_closed_shock_ring(
            c, cx, cy, 14.0 * s, 4.4 * s, hot, phase=0.4, wobble=1.6 * s, thick_var=0.42, notches=6, notch_depth=1.5 * s
        )
        draw_star_core(c, cx, cy, 3.2 * s, 11.5 * s, 6, rot0 + 0.65, hot)
        # 6 razor tension spikes ready to burst outward
        for k in range(6):
            a = rot0 + k * (TWO_PI / 6.0) + (0.12 if k % 2 else -0.09)
            draw_spike(c, cx, cy, a, 6.5 * s, (22.0 if k % 2 == 0 else 18.5) * s, (1.8 if k % 2 == 0 else 1.2) * s, hot)

    elif frame_idx == 1:
        # Frame 1 (eruption onset, hitbox r ~ 15..19 px): blazing thick pressure blast + long kinetic spikes
        r_main = 23.0 * s
        # Cel/shadow trailing layer slightly behind the hot shell
        draw_closed_shock_ring(
            c, cx, cy, r_main - 2.4 * s, 9.6 * s, shade, phase=0.9, wobble=2.2 * s, thick_var=0.38, notches=8, notch_depth=3.2 * s
        )
        # Main blazing outer pressure wall
        draw_closed_shock_ring(
            c, cx, cy, r_main, 6.8 * s, hot, phase=0.9, wobble=2.4 * s, thick_var=0.46, notches=8, notch_depth=2.4 * s
        )
        # Sharp radial force spikes punching dramatically through the shell
        for k in range(10):
            a = rot0 + k * (TWO_PI / 10.0) + (hash1(k + 11) - 0.5) * 0.22
            primary = (k % 2 == 0)
            r0 = (7.5 if primary else 12.0) * s
            r1 = (35.0 if primary else 29.0) * s
            hw = (2.3 if primary else 1.45) * s
            draw_spike(c, cx, cy, a, r0, r1, hw, hot if primary else mid)
        # Inner core flash burst
        draw_star_core(c, cx, cy, 4.2 * s, 12.5 * s, 6, rot0 + 0.4, mid)

    elif frame_idx == 2:
        # Frame 2 (surge, hitbox r ~ 20..27 px): powerful double shockwave + radial slipstreams
        r_main = 33.0 * s
        # Secondary trailing echo ring inside
        draw_closed_shock_ring(
            c, cx, cy, 19.5 * s, 3.8 * s, faint, phase=1.8, wobble=1.8 * s, thick_var=0.55, notches=6, notch_depth=1.5 * s
        )
        # Kinetic radial slipstream lines ripped back toward center
        for k in range(12):
            a = rot0 + k * (TWO_PI / 12.0) + (hash1(k + 19) - 0.5) * 0.18
            draw_spike(c, cx, cy, a, 12.0 * s, 29.0 * s, 1.15 * s, faint)
        # Trailing shaded wake of main wave
        draw_closed_shock_ring(
            c, cx, cy, r_main - 2.6 * s, 10.8 * s, shade, phase=1.4, wobble=3.0 * s, thick_var=0.42, notches=9, notch_depth=4.6 * s
        )
        # Bright razor leading wall
        draw_closed_shock_ring(
            c, cx, cy, r_main, 6.0 * s, hot, phase=1.4, wobble=2.8 * s, thick_var=0.48, notches=9, notch_depth=2.8 * s
        )
        # Sweeping overlapping crescent highlights riding the rim
        for k in range(4):
            a = rot0 + k * (TWO_PI / 4.0) + 0.25
            draw_crescent_arc(
                c, cx, cy, r_main + 1.3 * s, a, 0.62, 5.2 * s, hot, outer_wobble=1.8 * s, inner_notches=3, notch_depth=2.0 * s, phase=k * 1.7
            )
        # Radial pressure spikes blasting out past the rim
        for k in range(10):
            a = rot0 + k * (TWO_PI / 10.0) + (hash1(k + 21) - 0.5) * 0.22
            primary = (k % 2 == 0)
            r0 = (20.0 if primary else 24.5) * s
            r1 = (45.0 if primary else 39.5) * s
            draw_spike(c, cx, cy, a, r0, r1, (2.0 if primary else 1.25) * s, hot if primary else mid)

    elif frame_idx == 3:
        # Frame 3 (peak expansion, hitbox r ~ 28..35 px): iconic layered wave-of-force front
        r_main = 43.0 * s
        # Inner trailing pressure arcs (broken concentric ripple)
        for k in range(4):
            a = rot0 + k * (TWO_PI / 4.0) + 0.72
            draw_crescent_arc(
                c, cx, cy, 27.5 * s, a, 0.60, 4.2 * s, faint, outer_wobble=1.6 * s, inner_notches=2, notch_depth=1.4 * s, phase=k * 2.1
            )
        # Radial slipstream wake needles streaming behind the shockwall
        for k in range(14):
            a = rot0 + k * (TWO_PI / 14.0) + (hash1(k + 29) - 0.5) * 0.16
            draw_spike(c, cx, cy, a, 18.0 * s, 38.5 * s, 1.1 * s, faint if k % 2 else shade)
        # Shaded billowing force-wave body
        draw_closed_shock_ring(
            c, cx, cy, r_main - 2.6 * s, 10.2 * s, shade, phase=2.1, wobble=3.4 * s, thick_var=0.50, notches=11, notch_depth=5.2 * s
        )
        # Crisp bright wave front composed of 5 overlapping razor crescents
        for k in range(5):
            a = rot0 + k * (TWO_PI / 5.0) + 0.15
            draw_crescent_arc(
                c, cx, cy, r_main + 0.9 * s, a, 0.70, 6.8 * s, hot, outer_wobble=2.2 * s, inner_notches=3, notch_depth=2.8 * s, phase=k * 1.9 + 0.5, skew=0.12
            )
        # Sharp forward pressure needles punching past the rim
        for k in range(10):
            a = rot0 + k * (TWO_PI / 10.0) + (hash1(k + 33) - 0.5) * 0.20
            primary = (k % 2 == 0)
            draw_spike(c, cx, cy, a, 32.0 * s, (53.5 if primary else 49.0) * s, (1.75 if primary else 1.2) * s, hot if primary else mid)

    elif frame_idx == 4:
        # Frame 4 (wide expansion, hitbox r ~ 37..44 px): shell starts fracturing into sweeping wave crescents
        r_main = 52.0 * s
        # Inner echo arcs thinning
        for k in range(5):
            a = rot0 + k * (TWO_PI / 5.0) + 0.45
            draw_crescent_arc(
                c, cx, cy, 36.5 * s, a, 0.46, 3.2 * s, faint, outer_wobble=1.5 * s, phase=k * 1.5
            )
        # Trailing slipstream streaks
        for k in range(12):
            a = rot0 + k * (TWO_PI / 12.0) + (hash1(k + 39) - 0.5) * 0.18
            draw_spike(c, cx, cy, a, 28.0 * s, 46.5 * s, 1.05 * s, faint)
        # Thin continuous tension ring underneath to tie the wave together
        draw_closed_shock_ring(
            c, cx, cy, r_main - 1.3 * s, 3.2 * s, shade, phase=2.9, wobble=2.8 * s, thick_var=0.55, notches=10, notch_depth=1.5 * s
        )
        # 5 bold sweeping wave-crescents with shaded inner wake + blazing white leading ridge
        for k in range(5):
            a = rot0 + k * (TWO_PI / 5.0) + 0.35 + (hash1(k + 41) - 0.5) * 0.14
            span = 0.58 + 0.08 * hash1(k + 47)
            draw_crescent_arc(
                c, cx, cy, r_main - 2.0 * s, a, span * 0.96, 8.6 * s, shade, outer_wobble=2.6 * s, inner_notches=3, notch_depth=4.0 * s, phase=k * 2.3, skew=-0.10
            )
            draw_crescent_arc(
                c, cx, cy, r_main + 0.6 * s, a + 0.04, span, 5.2 * s, hot, outer_wobble=2.2 * s, inner_notches=2, notch_depth=2.0 * s, phase=k * 2.3, skew=0.08
            )
        # Radial needles & flying diamond chips
        for k in range(14):
            a = rot0 + k * (TWO_PI / 14.0) + (hash1(k + 51) - 0.5) * 0.24
            if k % 2 == 0:
                draw_spike(c, cx, cy, a, 41.5 * s, 61.0 * s, 1.55 * s, hot if k % 4 == 0 else mid)
            else:
                rr = (38.0 + 19.0 * hash1(k + 55)) * s
                draw_diamond(c, cx + math.cos(a) * rr, cy + math.sin(a) * rr, 3.2 * s, 1.25 * s, a, mid)

    elif frame_idx == 5:
        # Frame 5 (approaching max reach, hitbox r ~ 46..54 px): wide fractured sweeping crescents
        r_main = 60.0 * s
        # Subtle inner wispy arcs
        for k in range(5):
            a = rot0 + k * (TWO_PI / 5.0) + 0.95
            draw_crescent_arc(
                c, cx, cy, 45.5 * s, a, 0.36, 2.5 * s, faint, outer_wobble=1.3 * s, phase=k * 2.0
            )
        # 6 fractured crescent wave fronts with trailing wind wakes
        for k in range(6):
            a = rot0 + k * (TWO_PI / 6.0) + 0.18 + (hash1(k + 61) - 0.5) * 0.16
            span = 0.45 + 0.09 * hash1(k + 67)
            draw_crescent_arc(
                c, cx, cy, r_main - 2.2 * s, a - 0.03, span * 0.92, 6.8 * s, shade, outer_wobble=2.4 * s, inner_notches=3, notch_depth=3.2 * s, phase=k * 2.7
            )
            draw_crescent_arc(
                c, cx, cy, r_main + 0.5 * s, a + 0.02, span * 0.96, 4.0 * s, hot if k % 2 == 0 else mid, outer_wobble=2.0 * s, inner_notches=2, notch_depth=1.6 * s, phase=k * 2.7
            )
        # Outer piercing needles + trailing streaks & diamond flecks
        for k in range(16):
            a = rot0 + k * (TWO_PI / 16.0) + (hash1(k + 71) - 0.5) * 0.22
            if k % 3 == 0:
                draw_spike(c, cx, cy, a, 49.0 * s, 68.0 * s, 1.45 * s, hot)
            elif k % 3 == 1:
                draw_spike(c, cx, cy, a, 40.0 * s, 55.5 * s, 1.1 * s, faint)
            else:
                rr = (50.0 + 15.0 * hash1(k + 77)) * s
                draw_diamond(c, cx + math.cos(a) * rr, cy + math.sin(a) * rr, 2.9 * s, 1.15 * s, a, mid)

    elif frame_idx == 6:
        # Frame 6 (full perimeter crest, hitbox r ~ 56..64 px): crisp wave remnants skimming outer reach
        r_main = 65.5 * s
        for k in range(6):
            a = rot0 + k * (TWO_PI / 6.0) + 0.34 + (hash1(k + 81) - 0.5) * 0.16
            span = 0.36 + 0.08 * hash1(k + 85)
            draw_crescent_arc(
                c, cx, cy, r_main - 1.8 * s, a, span * 0.92, 5.2 * s, shade, outer_wobble=2.0 * s, inner_notches=2, notch_depth=2.2 * s, phase=k * 3.1
            )
            draw_crescent_arc(
                c, cx, cy, r_main + 0.4 * s, a + 0.03, span * 0.88, 3.0 * s, hot if k % 2 == 0 else mid, outer_wobble=1.6 * s, phase=k * 3.1
            )
        for k in range(16):
            a = rot0 + k * (TWO_PI / 16.0) + (hash1(k + 91) - 0.5) * 0.22
            if k % 2 == 0:
                draw_spike(c, cx, cy, a, 53.0 * s, 70.5 * s, 1.25 * s, mid if k % 4 == 0 else shade)
            else:
                rr = (54.0 + 15.0 * hash1(k + 97)) * s
                draw_diamond(c, cx + math.cos(a) * rr, cy + math.sin(a) * rr, 2.7 * s, 1.05 * s, a, mid)

    elif frame_idx == 7:
        # Frame 7 (post-active shatter): fragmented wispy wind arcs & flying shards
        r_main = 68.5 * s
        for k in range(7):
            a = rot0 + k * (TWO_PI / 7.0) + 0.52 + (hash1(k + 101) - 0.5) * 0.20
            span = 0.24 + 0.07 * hash1(k + 107)
            draw_crescent_arc(
                c, cx, cy, r_main + (hash1(k + 109) - 0.5) * 3.0 * s, a, span, 3.2 * s, shade if k % 2 == 0 else faint, outer_wobble=1.4 * s, phase=k * 2.5
            )
        for k in range(16):
            a = rot0 + k * (TWO_PI / 16.0) + (hash1(k + 113) - 0.5) * 0.26
            rr = (57.0 + 14.0 * hash1(k + 119)) * s
            if k % 2 == 0:
                draw_spike(c, cx, cy, a, rr - 5.5 * s, rr + 4.5 * s, 1.05 * s, shade)
            else:
                draw_diamond(c, cx + math.cos(a) * rr, cy + math.sin(a) * rr, 2.5 * s, 1.0 * s, a, mid)

    else:
        # Frame 8 (final dissipation): crisp trailing slivers & diamond motes vanishing cleanly
        r_main = 70.0 * s
        for k in range(7):
            a = rot0 + k * (TWO_PI / 7.0) + 0.78 + (hash1(k + 127) - 0.5) * 0.22
            draw_crescent_arc(
                c, cx, cy, r_main + (hash1(k + 131) - 0.5) * 4.0 * s, a, 0.16, 2.0 * s, faint if k % 2 == 0 else ghost, phase=k * 1.9
            )
        for k in range(12):
            a = rot0 + k * (TWO_PI / 12.0) + (hash1(k + 137) - 0.5) * 0.30
            rr = (58.0 + 13.0 * hash1(k + 141)) * s
            draw_diamond(c, cx + math.cos(a) * rr, cy + math.sin(a) * rr, 2.0 * s, 0.85 * s, a, faint)

    return c


def export_pulse_sheet(out_dir, sheet_name, style, canvas_px=520, px_per_world=3.5):
    durations_ms = [17, 33, 50, 50, 50, 50, 50, 33, 33]
    frames = [render_pulse_frame(i, style, canvas_px, px_per_world) for i in range(len(durations_ms))]
    px = py = canvas_px // 2

    trimmed = []
    for c in frames:
        bb = c.bbox(thresh=6)
        if bb is None:
            bb = (px - 1, py - 1, px + 1, py + 1)
        x0, y0, x1, y1 = bb
        trimmed.append((x0, y0, c.crop(x0, y0, x1, y1)))

    pad = 2
    total_w = pad + sum(t[2][0] + pad for t in trimmed)
    total_h = pad * 2 + max(t[2][1] for t in trimmed)
    rgba = bytearray(total_w * total_h * 4)

    frame_entries = []
    cur_x = pad
    for i, (ox, oy, (tw, th, tbuf)) in enumerate(trimmed):
        for y in range(th):
            dst = ((pad + y) * total_w + cur_x) * 4
            src = y * tw * 4
            rgba[dst : dst + tw * 4] = tbuf[src : src + tw * 4]
        frame_entries.append({
            "filename": f"{sheet_name} {i}",
            "frame": {"x": cur_x, "y": pad, "w": tw, "h": th},
            "rotated": False,
            "trimmed": True,
            "spriteSourceSize": {"x": ox, "y": oy, "w": tw, "h": th},
            "sourceSize": {"w": canvas_px, "h": canvas_px},
            "duration": durations_ms[i],
        })
        cur_x += tw + pad

    png_file = f"{sheet_name}.png"
    json_file = f"{sheet_name}.json"
    write_png(os.path.join(out_dir, png_file), total_w, total_h, rgba)

    doc = {
        "frames": frame_entries,
        "meta": {
            "app": "scripts/build-pulse-vfx.py",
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
    return frames, total_w, total_h


def render_preview(rows, out_path, canvas_px=520, px_per_world=3.5):
    """Dark-background contact sheet comparing cs_pulse_wave and fx_pulse_wave with hitbox circles."""
    cell = 220
    cols = max(len(frames) for _, frames in rows)
    gw = cols * cell
    gh = len(rows) * cell
    rgba = bytearray(gw * gh * 4)

    # Dark inked-slate background
    for y in range(gh):
        r_idx = y // cell
        bg = (22, 26, 34) if r_idx == 0 else (28, 32, 42)
        for x in range(gw):
            i = (y * gw + x) * 4
            is_grid = (x % cell == 0) or (y % cell == 0)
            if is_grid:
                rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3] = 54, 62, 78, 255
            else:
                rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3] = bg[0], bg[1], bg[2], 255

    # Expected hitbox radius per frame (world px) for visual calibration overlay
    hb_radii = [14.4, 16.5, 24.0, 33.0, 42.0, 51.0, 58.0, 60.0, 60.0]
    scale = (cell - 12) / canvas_px
    dw = int(canvas_px * scale)
    pad = (cell - dw) // 2

    for r_idx, (_, frames) in enumerate(rows):
        for f_idx, c in enumerate(frames):
            x0 = f_idx * cell + pad
            y0 = r_idx * cell + pad
            # Draw subtle green hitbox ring guide + faint body circle
            cx_s = x0 + dw * 0.5
            cy_s = y0 + dw * 0.5
            for world_r, col in [(12.0, (90, 95, 110)), (hb_radii[f_idx], (55, 165, 95))]:
                rad_s = world_r * px_per_world * scale
                steps = 72
                for k in range(steps):
                    a = (k / steps) * TWO_PI
                    px = int(round(cx_s + math.cos(a) * rad_s))
                    py = int(round(cy_s + math.sin(a) * rad_s))
                    if 0 <= px < gw and 0 <= py < gh:
                        gi = (py * gw + px) * 4
                        rgba[gi], rgba[gi + 1], rgba[gi + 2] = col

            # Blit frame
            for dy in range(dw):
                sy = min(canvas_px - 1, int(dy / scale))
                srow = sy * canvas_px * 4
                drow = (y0 + dy) * gw * 4
                for dx in range(dw):
                    sx = min(canvas_px - 1, int(dx / scale))
                    si = srow + sx * 4
                    a = c.buf[si + 3]
                    if a:
                        fa = a / 255.0
                        di = drow + (x0 + dx) * 4
                        rgba[di] = int(rgba[di] * (1.0 - fa) + c.buf[si] * fa)
                        rgba[di + 1] = int(rgba[di + 1] * (1.0 - fa) + c.buf[si + 1] * fa)
                        rgba[di + 2] = int(rgba[di + 2] * (1.0 - fa) + c.buf[si + 2] * fa)

    write_png(out_path, gw, gh, rgba)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--out", default="Assets/AnimationEffects", help="Output directory")
    ap.add_argument("--preview", default=None, help="Optional contact sheet preview PNG path")
    args = ap.parse_args()

    cs_frames, cw, ch = export_pulse_sheet(args.out, "cs_pulse_wave", "cs")
    print(f"Wrote cs_pulse_wave: atlas={cw}x{ch}")
    fx_frames, fw, fh = export_pulse_sheet(args.out, "fx_pulse_wave", "fx")
    print(f"Wrote fx_pulse_wave: atlas={fw}x{fh}")

    if args.preview:
        render_preview([("cs", cs_frames), ("fx", fx_frames)], args.preview)
        print(f"Wrote preview: {args.preview}")


if __name__ == "__main__":
    main()
