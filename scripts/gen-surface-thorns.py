#!/usr/bin/env python3
"""Generate stylized, boldly spiky surface thorn atlases for MTile.

Pure Python stdlib only (no PIL / numpy / scipy required). Deterministic.

Outputs (1408x128 straight-alpha RGBA PNGs, 11 slots of 128x128, SurfaceBaseY = 121;
ThornArt premultiplies on load):
  Assets/thorns_base.png   - sepia/charcoal hand-inked outlines + chunky faceted briar
                             wood shanks + neutralized light base under spike blades
  Assets/thorns_accent.png - pixel-aligned shaded white + alpha mask covering the bold
                             spiky blade tips, sharp ridges, and Seed Crown core so
                             TilePalette.SpikeColor(team) makes hazards pop at 11px tiles

Slot layout (matches Drawing/ThornArt.cs):
  0..4  : Armed clump variants (3-5 bold curved shark-fin thorn blades per clump)
  5..6  : Runner bridges (low arched spiny ridge with bold upward-jutting spikes)
  7..8  : Sprouts (compact emerging stubby spike buds for unarmed Seed phase)
  9..10 : Seed Crowns (bold radiating thorn blades framing a spiky geometric crown bud)
"""
import math
import os
import struct
import zlib

SLOT = 128
NUM_SLOTS = 11
ATLAS_W = SLOT * NUM_SLOTS  # 1408
ATLAS_H = SLOT              # 128
BASE_Y = 121.0              # ThornArt.SurfaceBaseY
SS = 3                      # 3x supersampling (384x384 -> box-filter down to 128x128)
SW = SLOT * SS
SH = SLOT * SS

# Palette harmonized with MTile's hand-inked sepia-and-wash terrain aesthetic.
INK_DARK    = (28, 19, 14, 255)      # bold dark sepia-charcoal ink border
WOOD_DEEP   = (48, 34, 24, 255)      # grounded root shadow
WOOD_DARK   = (72, 52, 38, 255)      # shadowed wood facet
WOOD_MID    = (104, 77, 56, 255)     # mid warm weathered briar wood
WOOD_LIGHT  = (136, 105, 76, 255)    # lit wood bevel
NEUTRAL_LIT = (206, 202, 196, 255)   # neutral base beneath bright team-tinted blades
NEUTRAL_SHD = (162, 158, 154, 255)   # neutral base beneath shaded half of blade

ACC_LIT     = (255, 255, 255, 255)   # gleaming lit spike facet
ACC_SHADE   = (208, 212, 222, 255)   # crisp 3D-beveled shadow spike facet
ACC_CORE    = (255, 255, 255, 255)   # Seed Crown central jewel/spine

# Light comes from upper-left to match TilePalette / terrain shading.
LIGHT_X, LIGHT_Y = -0.62, -0.78


# ── Minimal Pure-Python PNG Writer ────────────────────────────────────────────

def _png_chunk(tag, data):
    crc = zlib.crc32(tag + data) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)


def write_rgba_png(path, width, height, rgba_bytes):
    raw = bytearray((width * 4 + 1) * height)
    stride = width * 4
    for y in range(height):
        dst = y * (stride + 1)
        raw[dst] = 0
        src = y * stride
        raw[dst + 1 : dst + 1 + stride] = rgba_bytes[src : src + stride]
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    idat = zlib.compress(bytes(raw), level=9)
    png = (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", ihdr)
        + _png_chunk(b"IDAT", idat)
        + _png_chunk(b"IEND", b"")
    )
    with open(path, "wb") as f:
        f.write(png)


# ── Supersampled Scanline Rasterizer ──────────────────────────────────────────

class SlotCanvas:
    """Paired (base, accent) 3x-supersampled canvas for one 128x128 slot."""

    __slots__ = ("base", "accent")

    def __init__(self):
        n = SW * SH * 4
        self.base = bytearray(n)
        self.accent = bytearray(n)

    @staticmethod
    def _fill_poly_buf(buf, pts_slot, rgba):
        """Fast C-speed scanline fill of a polygon (coords in 128px slot space)."""
        n = len(pts_slot)
        if n < 3:
            return
        pts = [(x * SS, y * SS) for x, y in pts_slot]
        edges = []
        min_y = SH
        max_y = -1
        for i in range(n):
            x0, y0 = pts[i]
            x1, y1 = pts[(i + 1) % n]
            if y0 == y1:
                continue
            if y0 > y1:
                x0, y0, x1, y1 = x1, y1, x0, y0
            edges.append((y0, y1, x0, (x1 - x0) / (y1 - y0)))
            if y0 < min_y:
                min_y = y0
            if y1 > max_y:
                max_y = y1
        if not edges:
            return
        y_start = max(0, int(math.floor(min_y)))
        y_end = min(SH - 1, int(math.ceil(max_y)))
        pat = bytes(rgba)
        opaque = rgba[3] == 255
        clear = rgba[3] == 0

        for y in range(y_start, y_end + 1):
            yc = y + 0.5
            xs = []
            for y0, y1, x0, inv_m in edges:
                if y0 <= yc < y1:
                    xs.append(x0 + (yc - y0) * inv_m)
            if len(xs) < 2:
                continue
            xs.sort()
            row_off = y * SW * 4
            for k in range(0, len(xs) - 1, 2):
                x0 = max(0, int(math.floor(xs[k] + 0.5)))
                x1 = min(SW, int(math.floor(xs[k + 1] + 0.5)))
                cnt = x1 - x0
                if cnt <= 0:
                    continue
                i0 = row_off + x0 * 4
                i1 = i0 + cnt * 4
                if opaque or clear:
                    buf[i0:i1] = pat * cnt
                else:
                    sa = rgba[3] / 255.0
                    sr, sg, sb = rgba[0], rgba[1], rgba[2]
                    for p in range(i0, i1, 4):
                        da = buf[p + 3] / 255.0
                        oa = sa + da * (1.0 - sa)
                        if oa > 1e-6:
                            inv = 1.0 / oa
                            buf[p]     = int((sr * sa + buf[p]     * da * (1.0 - sa)) * inv + 0.5)
                            buf[p + 1] = int((sg * sa + buf[p + 1] * da * (1.0 - sa)) * inv + 0.5)
                            buf[p + 2] = int((sb * sa + buf[p + 2] * da * (1.0 - sa)) * inv + 0.5)
                            buf[p + 3] = int(oa * 255.0 + 0.5)

    def fill_base(self, pts, rgba, clear_accent=False):
        self._fill_poly_buf(self.base, pts, rgba)
        if clear_accent:
            self._fill_poly_buf(self.accent, pts, (0, 0, 0, 0))

    def fill_accent(self, pts, rgba):
        self._fill_poly_buf(self.accent, pts, rgba)

    def clip_below_ground(self, max_y=124.5):
        """Cleanly trim any sub-root overflow below max_y so sprites anchor neatly."""
        y0 = max(0, int(round(max_y * SS)))
        if y0 < SH:
            zero = bytes((SH - y0) * SW * 4)
            off = y0 * SW * 4
            self.base[off:] = zero
            self.accent[off:] = zero

    @staticmethod
    def _downsample(buf):
        """3x3 premultiplied-alpha box filter -> halo-free straight-alpha 128x128."""
        out = bytearray(SLOT * SLOT * 4)
        row_stride = SW * 4
        for y in range(SLOT):
            sy0 = y * SS
            out_row = y * SLOT * 4
            for x in range(SLOT):
                sx0 = x * SS
                ra = ga = ba = aa = 0
                for dy in range(SS):
                    p = (sy0 + dy) * row_stride + sx0 * 4
                    for _ in range(SS):
                        a = buf[p + 3]
                        if a:
                            ra += buf[p] * a
                            ga += buf[p + 1] * a
                            ba += buf[p + 2] * a
                            aa += a
                        p += 4
                dst = out_row + x * 4
                if aa:
                    out[dst]     = (ra + (aa >> 1)) // aa
                    out[dst + 1] = (ga + (aa >> 1)) // aa
                    out[dst + 2] = (ba + (aa >> 1)) // aa
                    out[dst + 3] = (aa + 4) // 9
        return out

    def finalize(self):
        self.clip_below_ground(124.5)
        return self._downsample(self.base), self._downsample(self.accent)


# ── Stylized Geometry Builders ────────────────────────────────────────────────

def sample_curved_spine(bx, by, angle_deg, length, curve_deg, steps=22):
    """Sample centerline (x, y, tx, ty, u) along a sweeping curved shark-fin blade."""
    ang0 = math.radians(angle_deg)
    d_ang = math.radians(curve_deg)
    pts = []
    x, y = bx, by
    ds = length / steps
    for i in range(steps + 1):
        u = i / steps
        # Accelerating hook curve toward the tip like a rose thorn / shark fin.
        a = ang0 + d_ang * (u ** 1.35)
        tx, ty = math.cos(a), math.sin(a)
        pts.append((x, y, tx, ty, u))
        if i < steps:
            a_mid = ang0 + d_ang * (((i + 0.5) / steps) ** 1.35)
            x += math.cos(a_mid) * ds
            y += math.sin(a_mid) * ds
    return pts


def blade_half_width(u, base_w, taper_pow=0.76):
    """Stylized rose-thorn / shark-fin profile: flared stout base tapering smoothly to a razor point."""
    flare = 1.0 + 0.22 * ((1.0 - min(1.0, u / 0.30)) ** 2)
    return base_w * flare * ((max(0.0, 1.0 - u)) ** taper_pow)


def build_blade_outline_poly(spine, base_w, taper_pow, outline_w):
    """Outer ink silhouette polygon with a razor-sharp extended point (no blunt cap)."""
    left = []
    right = []
    x0, y0, tx0, ty0, _ = spine[0]
    nx0, ny0 = -ty0, tx0
    w0 = blade_half_width(0.0, base_w, taper_pow) + outline_w
    bx_ext = x0 - tx0 * (outline_w * 0.45)
    by_ext = y0 - ty0 * (outline_w * 0.45)
    left.append((bx_ext + nx0 * w0, by_ext + ny0 * w0))
    right.append((bx_ext - nx0 * w0, by_ext - ny0 * w0))

    for x, y, tx, ty, u in spine:
        nx, ny = -ty, tx
        ow = outline_w * (1.0 - 0.22 * (u ** 2))
        w = blade_half_width(u, base_w, taper_pow) + ow
        if u < 0.999:
            left.append((x + nx * w, y + ny * w))
            right.append((x - nx * w, y - ny * w))

    xt, yt, txt, tyt, _ = spine[-1]
    tip_ext = outline_w * 1.60
    tip = (xt + txt * tip_ext, yt + tyt * tip_ext)
    return left + [tip] + list(reversed(right))


def build_blade_half_polys(spine, base_w, taper_pow, u_start=0.0, u_end=1.0, inset=0.0, v_notch=0.0):
    """Build (left_half_poly, right_half_poly) split along the curved centerline spine.

    `v_notch` pushes the centerline start down (negative) or up (positive) relative to the edges
    to give a stylized chevron/sheath transition where the woody collar meets the gleaming spike.
    """
    n = len(spine) - 1

    def interp(u):
        u = max(0.0, min(1.0, u))
        f = u * n
        i = min(n - 1, int(f))
        frac = f - i
        a, b = spine[i], spine[i + 1]
        x = a[0] + (b[0] - a[0]) * frac
        y = a[1] + (b[1] - a[1]) * frac
        tx = a[2] + (b[2] - a[2]) * frac
        ty = a[3] + (b[3] - a[3]) * frac
        l = math.hypot(tx, ty) + 1e-9
        return x, y, tx / l, ty / l

    steps = 16
    l_outer = []
    l_spine = []
    r_outer = []
    r_spine = []
    u_edge = max(0.0, min(u_end, u_start + v_notch))
    u_mid = max(0.0, min(u_end, u_start))
    for k in range(steps + 1):
        t = k / steps
        ue = u_edge * (1.0 - t) + u_end * t
        uc = u_mid * (1.0 - t) + u_end * t

        xe, ye, txe, tye = interp(ue)
        xc, yc, txc, tyc = interp(uc)

        we = max(0.0, blade_half_width(ue, base_w, taper_pow) - inset)
        l_outer.append((xe - tye * we, ye + txe * we))
        l_spine.append((xc, yc))
        r_outer.append((xe + tye * we, ye - txe * we))
        r_spine.append((xc, yc))

    left_poly = l_outer + list(reversed(l_spine))
    right_poly = r_spine + list(reversed(r_outer))
    return left_poly, right_poly


def draw_thorn_blade(canvas, bx, by, angle_deg, length, base_w, curve_deg,
                     taper_pow=0.76, accent_start=0.28, outline_w=5.0,
                     has_accent=True, accent_alpha=255):
    """Draw one chunky, hand-inked, faceted curved thorn blade.

    Painter's order safe: erases any prior accent underneath its full dark outline so
    overlapping blades always keep crisp dark ink separations.
    """
    spine = sample_curved_spine(bx, by, angle_deg, length, curve_deg, steps=22)

    mid = spine[len(spine) // 2]
    nx, ny = -mid[3], mid[2]  # left normal
    left_is_lit = (nx * LIGHT_X + ny * LIGHT_Y) >= 0.0

    # 1. Bold dark sepia-charcoal ink silhouette (erases underlying accent cleanly!).
    outline_poly = build_blade_outline_poly(spine, base_w, taper_pow, outline_w)
    canvas.fill_base(outline_poly, INK_DARK, clear_accent=True)

    # 2. Chunky woody body across full blade (lit vs shadow facet along curved spine).
    l_full, r_full = build_blade_half_polys(spine, base_w, taper_pow, 0.0, 1.0)
    canvas.fill_base(l_full, WOOD_LIGHT if left_is_lit else WOOD_DARK)
    canvas.fill_base(r_full, WOOD_DARK if left_is_lit else WOOD_LIGHT)

    # Grounded deep shadow collar at the root of the shank.
    l_root, r_root = build_blade_half_polys(spine, base_w, taper_pow, 0.0, min(0.28, accent_start + 0.04))
    canvas.fill_base(l_root, WOOD_MID if left_is_lit else WOOD_DEEP)
    canvas.fill_base(r_root, WOOD_DEEP if left_is_lit else WOOD_MID)

    # 3. Bold gleaming team-tinted spike blade!
    if has_accent:
        # Chevron sheath cut (center spine starts slightly lower than outer edges -> spear-like gleam!).
        l_acc, r_acc = build_blade_half_polys(spine, base_w, taper_pow, accent_start, 1.0, inset=0.0, v_notch=0.07)

        # Neutralize base directly beneath accent so any team color stays pure & vibrant.
        canvas.fill_base(l_acc, NEUTRAL_LIT if left_is_lit else NEUTRAL_SHD)
        canvas.fill_base(r_acc, NEUTRAL_SHD if left_is_lit else NEUTRAL_LIT)

        lit_c = (ACC_LIT[0], ACC_LIT[1], ACC_LIT[2], accent_alpha)
        shd_c = (ACC_SHADE[0], ACC_SHADE[1], ACC_SHADE[2], accent_alpha)
        canvas.fill_accent(l_acc, lit_c if left_is_lit else shd_c)
        canvas.fill_accent(r_acc, shd_c if left_is_lit else lit_c)


def draw_wood_collar(canvas, pts_top, base_y=123.5, outline_w=4.8):
    """Draw a stout, rugged faceted briar-wood base collar hugging the ground line."""
    x0 = pts_top[0][0]
    x1 = pts_top[-1][0]

    # Expand outward along vertex normals for clean ink outline.
    ink_top = []
    for i, (x, y) in enumerate(pts_top):
        if i == 0:
            ink_top.append((x - outline_w * 0.85, y - outline_w * 0.55))
        elif i == len(pts_top) - 1:
            ink_top.append((x + outline_w * 0.85, y - outline_w * 0.55))
        else:
            ink_top.append((x, y - outline_w))

    ink_poly = [(x0 - outline_w, base_y + 1.0)] + ink_top + [(x1 + outline_w, base_y + 1.0)]
    canvas.fill_base(ink_poly, INK_DARK, clear_accent=True)

    body_poly = [(x0, base_y + 1.0)] + list(pts_top) + [(x1, base_y + 1.0)]
    canvas.fill_base(body_poly, WOOD_DARK)

    # Faceted upper-left lit bark bevel.
    cut = max(2, int(len(pts_top) * 0.65))
    hl_top = pts_top[:cut]
    hl_bot = [(x, min(base_y - 2.0, y + 6.5)) for x, y in reversed(hl_top)]
    canvas.fill_base(list(hl_top) + hl_bot, WOOD_MID)

    # Crisp dark base shadow anchoring onto the tile face.
    sh_pts = [
        (x0 + 2.0, base_y - 4.2),
        (x1 - 2.0, base_y - 4.2),
        (x1, base_y + 1.0),
        (x0, base_y + 1.0),
    ]
    canvas.fill_base(sh_pts, WOOD_DEEP)


def draw_crown_bud(canvas, cx, cy, scale=1.0, five_point=False, outline_w=4.9):
    """Draw the iconic spiky geometric Seed Crown jewel/bud at the top center."""
    root_y = cy + 12.0 * scale

    def draw_petal(ang_deg, length, half_w, curve_deg=0.0):
        spine = sample_curved_spine(cx, root_y, ang_deg, length * scale, curve_deg, steps=14)

        def p_width(u):
            if u < 0.32:
                t = u / 0.32
                return half_w * scale * (0.42 + 0.58 * math.sin(t * math.pi * 0.5))
            t = (u - 0.32) / 0.68
            return half_w * scale * ((max(0.0, 1.0 - t)) ** 0.85)

        left_o, right_o = [], []
        left_i, right_i = [], []
        center = []
        for x, y, tx, ty, u in spine:
            nx, ny = -ty, tx
            w = p_width(u)
            ow = outline_w * (1.0 - 0.16 * (u ** 2))
            if u < 0.999:
                left_o.append((x + nx * (w + ow), y + ny * (w + ow)))
                right_o.append((x - nx * (w + ow), y - ny * (w + ow)))
            left_i.append((x + nx * w, y + ny * w))
            right_i.append((x - nx * w, y - ny * w))
            center.append((x, y))

        xt, yt, txt, tyt, _ = spine[-1]
        tip_o = (xt + txt * outline_w * 1.45, yt + tyt * outline_w * 1.45)
        x0, y0, tx0, ty0, _ = spine[0]
        base_o = (x0 - tx0 * outline_w * 0.6, y0 - ty0 * outline_w * 0.6)

        canvas.fill_base([base_o] + left_o + [tip_o] + list(reversed(right_o)), INK_DARK, clear_accent=True)
        canvas.fill_base(left_i + list(reversed(center)), NEUTRAL_LIT)
        canvas.fill_base(center + list(reversed(right_i)), NEUTRAL_SHD)
        canvas.fill_accent(left_i + list(reversed(center)), ACC_LIT)
        canvas.fill_accent(center + list(reversed(right_i)), ACC_SHADE)

    if five_point:
        draw_petal(-140, 32, 8.2, curve_deg=-10)
        draw_petal(-40,  32, 8.2, curve_deg=10)
        draw_petal(-116, 39, 9.5, curve_deg=-6)
        draw_petal(-64,  39, 9.5, curve_deg=6)
        draw_petal(-90,  46, 12.0, curve_deg=0)
    else:
        draw_petal(-126, 38, 10.5, curve_deg=-8)
        draw_petal(-54,  38, 10.5, curve_deg=8)
        draw_petal(-90,  48, 13.5, curve_deg=0)

    # Crisp bright faceted central eye-gem at the heart of the crown.
    r = 6.5 * scale
    eye_y = cy - 4.0 * scale
    diamond_o = [
        (cx, eye_y - r * 1.55 - 2.6),
        (cx + r * 1.05 + 2.6, eye_y),
        (cx, eye_y + r * 1.35 + 2.6),
        (cx - r * 1.05 - 2.6, eye_y),
    ]
    diamond_i = [
        (cx, eye_y - r * 1.45),
        (cx + r * 0.95, eye_y),
        (cx, eye_y + r * 1.25),
        (cx - r * 0.95, eye_y),
    ]
    canvas.fill_base(diamond_o, INK_DARK, clear_accent=True)
    canvas.fill_base(diamond_i, NEUTRAL_LIT)
    canvas.fill_accent(diamond_i, ACC_CORE)


# ── Slot Definitions (0..10) ──────────────────────────────────────────────────

def build_slot(slot_idx):
    c = SlotCanvas()

    if slot_idx == 0:
        # Clump 0: Classic Asymmetric Rose-Thorn Fan — 4 bold hooked shark-fin blades.
        draw_thorn_blade(c, 44, 117, -142, 42, 10.2,  26, accent_start=0.28, outline_w=4.9)
        draw_thorn_blade(c, 84, 117, -38,  40,  9.8, -24, accent_start=0.28, outline_w=4.9)
        draw_thorn_blade(c, 53, 118, -112, 78, 12.8,  26, accent_start=0.28, outline_w=5.1)
        draw_thorn_blade(c, 73, 118, -72,  92, 14.0, -30, accent_start=0.27, outline_w=5.2)
        draw_wood_collar(c, [(32, 120), (42, 110), (57, 105), (72, 108), (85, 111), (96, 120)])

    elif slot_idx == 1:
        # Clump 1: Twin Scythe Horns + Center Fang — punchy 3-blade silhouette.
        draw_thorn_blade(c, 45, 118, -128, 86, 13.6,  34, accent_start=0.27, outline_w=5.2)
        draw_thorn_blade(c, 83, 118, -52,  84, 13.4, -34, accent_start=0.27, outline_w=5.2)
        draw_thorn_blade(c, 64, 119, -92,  74, 13.8,  14, accent_start=0.28, outline_w=5.1)
        draw_wood_collar(c, [(34, 120), (46, 108), (64, 104), (82, 109), (94, 120)])

    elif slot_idx == 2:
        # Clump 2: Tall Hooked Spire — dominant curving center blade + flared flanks.
        draw_thorn_blade(c, 42, 117, -142, 38,  9.8,  20, accent_start=0.28, outline_w=4.8)
        draw_thorn_blade(c, 50, 117, -114, 68, 12.0,  16, accent_start=0.27, outline_w=5.0)
        draw_thorn_blade(c, 80, 117, -60,  68, 12.0, -16, accent_start=0.27, outline_w=5.0)
        draw_thorn_blade(c, 65, 119, -82,  96, 14.5, -22, accent_start=0.26, outline_w=5.2)
        draw_wood_collar(c, [(31, 120), (44, 111), (62, 104), (77, 108), (95, 120)])

    elif slot_idx == 3:
        # Clump 3: Wide Bristling Briar Hedge — 5 chunky splayed curved spikes.
        draw_thorn_blade(c, 42, 117, -144, 38,  9.8,  22, accent_start=0.28, outline_w=4.8)
        draw_thorn_blade(c, 86, 117, -36,  38,  9.8, -22, accent_start=0.28, outline_w=4.8)
        draw_thorn_blade(c, 51, 117, -118, 70, 11.8,  14, accent_start=0.27, outline_w=5.0)
        draw_thorn_blade(c, 77, 117, -62,  70, 11.8, -14, accent_start=0.27, outline_w=5.0)
        draw_thorn_blade(c, 64, 119, -90,  82, 13.4,  14, accent_start=0.26, outline_w=5.1)
        draw_wood_collar(c, [(28, 120), (40, 111), (56, 107), (72, 107), (88, 111), (100, 120)])

    elif slot_idx == 4:
        # Clump 4: Swept Leaning Briar — asymmetric crest leaning dynamically to the right.
        draw_thorn_blade(c, 38, 117, -130, 56, 11.0,  28, accent_start=0.27, outline_w=5.0)
        draw_thorn_blade(c, 84, 117, -40,  42, 10.6, -20, accent_start=0.27, outline_w=4.9)
        draw_thorn_blade(c, 52, 118, -94,  88, 14.0,  34, accent_start=0.26, outline_w=5.2)
        draw_thorn_blade(c, 70, 118, -66,  66, 12.6,  18, accent_start=0.27, outline_w=5.1)
        draw_wood_collar(c, [(29, 120), (42, 109), (60, 106), (78, 108), (95, 120)])

    elif slot_idx == 5:
        # Runner 0: Low sweeping spiny arch bridge with 3 bold hooked upward spikes.
        draw_thorn_blade(c, 37, 115, -122, 46, 10.6,  22, accent_start=0.27, outline_w=4.8)
        draw_thorn_blade(c, 91, 115, -58,  46, 10.6, -22, accent_start=0.27, outline_w=4.8)
        draw_thorn_blade(c, 64, 113, -90,  58, 12.4,  18, accent_start=0.25, outline_w=5.0)
        draw_wood_collar(c, [(13, 121), (28, 111), (48, 105), (64, 103), (80, 105), (100, 111), (115, 121)])

    elif slot_idx == 6:
        # Runner 1: Low creeping thorny ridge with 4 staggered bold spikes.
        draw_thorn_blade(c, 32, 116, -122, 40,  9.8,  18, accent_start=0.28, outline_w=4.7)
        draw_thorn_blade(c, 96, 116, -58,  40,  9.8, -18, accent_start=0.28, outline_w=4.7)
        draw_thorn_blade(c, 53, 113, -104, 54, 11.2,  14, accent_start=0.26, outline_w=4.9)
        draw_thorn_blade(c, 76, 113, -76,  52, 11.0, -16, accent_start=0.26, outline_w=4.9)
        draw_wood_collar(c, [(12, 121), (26, 112), (46, 106), (64, 105), (82, 106), (102, 112), (116, 121)])

    elif slot_idx == 7:
        # Sprout 0 (unarmed Seed phase): compact pair of emerging stubby curved buds.
        draw_thorn_blade(c, 74, 118, -68,  38, 10.4,  18, taper_pow=0.72, accent_start=0.46, outline_w=4.8)
        draw_thorn_blade(c, 54, 118, -104, 46, 11.4, -14, taper_pow=0.72, accent_start=0.44, outline_w=4.9)
        draw_wood_collar(c, [(36, 121), (48, 113), (64, 110), (80, 113), (92, 121)])

    elif slot_idx == 8:
        # Sprout 1 (unarmed Seed phase): compact trio of stubby emerging spike shoots.
        draw_thorn_blade(c, 46, 118, -122, 34,  9.4,  14, taper_pow=0.70, accent_start=0.47, outline_w=4.7)
        draw_thorn_blade(c, 82, 118, -58,  34,  9.4, -14, taper_pow=0.70, accent_start=0.47, outline_w=4.7)
        draw_thorn_blade(c, 64, 118, -88,  45, 11.4,  10, taper_pow=0.72, accent_start=0.44, outline_w=4.9)
        draw_wood_collar(c, [(34, 121), (47, 113), (64, 110), (81, 113), (94, 121)])

    elif slot_idx == 9:
        # SeedCrown 0: Bold 3-point geometric crown bud cradled by 4 radiating thorn blades + 2 base fangs.
        draw_thorn_blade(c, 42, 117, -142, 42, 10.4,  24, accent_start=0.28, outline_w=4.9)
        draw_thorn_blade(c, 86, 117, -38,  42, 10.4, -24, accent_start=0.28, outline_w=4.9)
        draw_thorn_blade(c, 47, 115, -118, 86, 12.8,  26, accent_start=0.27, outline_w=5.1)
        draw_thorn_blade(c, 81, 115, -62,  86, 12.8, -26, accent_start=0.27, outline_w=5.1)
        # Stout tapered briar pedestal lifting the Seed Crown bud.
        draw_thorn_blade(c, 64, 118, -90,  64, 12.6,   0, taper_pow=0.38, has_accent=False, outline_w=5.1)
        draw_wood_collar(c, [(26, 121), (38, 110), (54, 104), (64, 101), (74, 104), (90, 110), (102, 121)])
        draw_crown_bud(c, 64, 52, scale=0.96, five_point=False, outline_w=4.9)

    elif slot_idx == 10:
        # SeedCrown 1: Bold 5-point spiky star-crown bud cradled by dramatic arched blades.
        draw_thorn_blade(c, 41, 117, -144, 40, 10.2,  22, accent_start=0.28, outline_w=4.9)
        draw_thorn_blade(c, 87, 117, -36,  40, 10.2, -22, accent_start=0.28, outline_w=4.9)
        draw_thorn_blade(c, 45, 116, -124, 86, 12.6,  32, accent_start=0.27, outline_w=5.1)
        draw_thorn_blade(c, 83, 116, -56,  86, 12.6, -32, accent_start=0.27, outline_w=5.1)
        draw_thorn_blade(c, 64, 118, -90,  62, 13.0,   0, taper_pow=0.38, has_accent=False, outline_w=5.1)
        draw_wood_collar(c, [(26, 121), (39, 110), (54, 103), (64, 100), (74, 103), (89, 110), (102, 121)])
        draw_crown_bud(c, 64, 52, scale=0.96, five_point=True, outline_w=4.8)

    else:
        raise ValueError(f"Unknown slot {slot_idx}")

    return c.finalize()


def verify_slot_margins(slot_idx, buf, label, margin=3):
    """Ensure every slot keeps a clean transparent margin on left/right/top for atlas safety."""
    for y in range(SLOT):
        row = y * SLOT * 4
        for x in range(SLOT):
            if x < margin or x >= SLOT - margin or y < margin:
                a = buf[row + x * 4 + 3]
                if a != 0:
                    raise AssertionError(
                        f"Slot {slot_idx} ({label}) bled into {margin}px atlas margin at ({x}, {y}) alpha={a}"
                    )


def generate_atlases(out_dir):
    base_atlas = bytearray(ATLAS_W * ATLAS_H * 4)
    acc_atlas = bytearray(ATLAS_W * ATLAS_H * 4)

    for s in range(NUM_SLOTS):
        b_slot, a_slot = build_slot(s)
        verify_slot_margins(s, b_slot, "base", margin=3)
        verify_slot_margins(s, a_slot, "accent", margin=3)
        slot_stride = SLOT * 4
        atlas_stride = ATLAS_W * 4
        x_off = s * slot_stride
        b_cov = a_cov = 0
        for y in range(SLOT):
            src0 = y * slot_stride
            dst0 = y * atlas_stride + x_off
            base_atlas[dst0 : dst0 + slot_stride] = b_slot[src0 : src0 + slot_stride]
            acc_atlas[dst0 : dst0 + slot_stride] = a_slot[src0 : src0 + slot_stride]
            for x in range(SLOT):
                if b_slot[src0 + x * 4 + 3] >= 128:
                    b_cov += 1
                if a_slot[src0 + x * 4 + 3] >= 128:
                    a_cov += 1
        print(f"slot {s:2d}: base={b_cov:5d} px ({100.0 * b_cov / (SLOT * SLOT):4.1f}%), "
              f"accent={a_cov:5d} px ({100.0 * a_cov / (SLOT * SLOT):4.1f}%)")

    base_path = os.path.join(out_dir, "thorns_base.png")
    acc_path = os.path.join(out_dir, "thorns_accent.png")
    write_rgba_png(base_path, ATLAS_W, ATLAS_H, base_atlas)
    write_rgba_png(acc_path, ATLAS_W, ATLAS_H, acc_atlas)
    print(f"Wrote {base_path} ({os.path.getsize(base_path) // 1024} KB)")
    print(f"Wrote {acc_path} ({os.path.getsize(acc_path) // 1024} KB)")


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    out_dir = os.path.join(root, "Assets")
    os.makedirs(out_dir, exist_ok=True)
    generate_atlases(out_dir)


if __name__ == "__main__":
    main()
