#!/usr/bin/env python3
"""Generate masked ink-and-watercolor interior vine-crack atlases for MTile.

Outputs (straight-alpha RGBA PNGs, premultiplied on load by the game):
  Assets/thorn_cracks_base.png    - 640x384 (10 stages x 6 variants @ 64x64):
                                    Minecraft-style progressive dark rock fractures
                                    with slender gnarled woody briar vines inside
  Assets/thorn_cracks_accent.png  - 640x384 pixel-aligned mask (white + alpha):
                                    sharp curved thorn barbs + delicate inner vein
                                    tinted by owning team at draw time

Run with:
  uv run --offline --with pillow --with numpy --with scipy python scripts/gen-thorn-art.py

Deterministic (fixed seeds). Matches TerrainInk's 64-texel/tile ink resolution and
18-texel rounded-corner envelope so cracks connect across straight block seams without
ever spilling past rounded outer corners.
"""
import math
import os
import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import gaussian_filter

CELL = 64            # output texels per tile (matches TerrainInk.InkTexels)
SS = 4               # 4x supersampling (256x256 -> Lanczos down to 64x64)
S = CELL * SS        # 256
STAGES = 10          # Minecraft-style 0..9 progressive fracture stages
EDGE_VARIANTS = 4    # rows 0..3: directional entry from bottom edge (y = 64)
RADIAL_VARIANTS = 2  # rows 4..5: radial center-burst (BlockEater heart / omni)
TOTAL_VARIANTS = EDGE_VARIANTS + RADIAL_VARIANTS

# Palette harmonised with TerrainInk / Assets/Tiles / grass_tufts.png
CRACK_CORE  = (18, 12, 9)      # deep carved fracture shadow (near-black warm sepia)
CRACK_EDGE  = (42, 28, 20)     # warm sepia ink crack walls
VINE_DARK   = (58, 42, 30)     # gnarled woody briar inside the wider crack
VINE_MID    = (94, 72, 50)     # weathered bark ridge catching light
VINE_HIGH   = (136, 108, 78)   # crisp upper highlight on barbs & vine spine


def rounded_corner_mask_cell(size=CELL, corner_r=17.5, feather=1.1):
    """1.0 inside the tile except outside the 4 TerrainInk rounded corners (r=18/64).
    Straight central edge bands [18..46] stay 1.0 all the way to the boundary."""
    yy, xx = np.mgrid[0:size, 0:size].astype(np.float64) + 0.5
    mask = np.ones((size, size), dtype=np.float64)
    corners = [
        (corner_r, corner_r, xx < corner_r, yy < corner_r),
        (size - corner_r, corner_r, xx > size - corner_r, yy < corner_r),
        (size - corner_r, size - corner_r, xx > size - corner_r, yy > size - corner_r),
        (corner_r, size - corner_r, xx < corner_r, yy > size - corner_r),
    ]
    for cx, cy, cond_x, cond_y in corners:
        in_quad = cond_x & cond_y
        dist = np.sqrt((xx - cx) ** 2 + (yy - cy) ** 2)
        t = np.clip((corner_r - dist) / feather + 0.5, 0.0, 1.0)
        t = t * t * (3.0 - 2.0 * t)
        mask = np.where(in_quad, np.minimum(mask, t), mask)
    return mask


def inside_rounded_envelope(x, y, margin=1.2):
    if x < margin or x > CELL - margin or y < margin or y > CELL - margin:
        return False
    r = 17.5 - margin
    for cx, cy, qx, qy in (
        (17.5, 17.5, x < 17.5, y < 17.5),
        (CELL - 17.5, 17.5, x > CELL - 17.5, y < 17.5),
        (CELL - 17.5, CELL - 17.5, x > CELL - 17.5, y > CELL - 17.5),
        (17.5, CELL - 17.5, x < 17.5, y > CELL - 17.5),
    ):
        if qx and qy and (x - cx) ** 2 + (y - cy) ** 2 > r * r:
            return False
    return True


class CrackBranch:
    def __init__(self, pts, ts, crack_w0, crack_w1, has_vine=True, kind="primary"):
        self.pts = pts
        self.ts = ts
        self.crack_w0 = crack_w0
        self.crack_w1 = crack_w1
        self.has_vine = has_vine
        self.kind = kind   # "primary", "secondary", "splinter"
        self.barbs = []    # (t, x, y, angle, length, width, side)

    def sample_at(self, t_limit):
        if t_limit <= self.ts[0]:
            return [], []
        out_pts = [self.pts[0]]
        out_ts = [self.ts[0]]
        for i in range(1, len(self.pts)):
            t0, t1 = self.ts[i - 1], self.ts[i]
            if t1 <= t_limit:
                out_pts.append(self.pts[i])
                out_ts.append(t1)
            else:
                frac = max(0.0, min(1.0, (t_limit - t0) / max(t1 - t0, 1e-6)))
                x = self.pts[i - 1][0] + (self.pts[i][0] - self.pts[i - 1][0]) * frac
                y = self.pts[i - 1][1] + (self.pts[i][1] - self.pts[i - 1][1]) * frac
                out_pts.append((x, y))
                out_ts.append(t_limit)
                break
        return out_pts, out_ts


def jagged_path_between(rng, p0, p1, t0, t1, n_segs=7, jitter=3.2, crack_w0=2.4, crack_w1=0.75,
                        has_vine=True, kind="primary", keep_inside=True):
    """Build a crisp mineral-fracture jagged polyline from p0 to p1 using midpoint-like
    angular displacement (looks like shattered stone cracks, NOT wavy noodles!)."""
    dx, dy = p1[0] - p0[0], p1[1] - p0[1]
    L = math.hypot(dx, dy) + 1e-6
    nx, ny = -dy / L, dx / L
    pts = [p0]
    ts = [t0]
    prev_off = 0.0
    for i in range(1, n_segs):
        u = i / n_segs
        # Taper displacement to 0 at endpoints; alternate crisp angular kinks
        env = math.sin(u * math.pi)
        sign = 1.0 if (i % 2 == 0) else -1.0
        off = (sign * (0.35 + 0.65 * rng.random()) + 0.35 * (rng.random() - 0.5)) * jitter * env
        # Keep slight fracture sharpness (avoid smooth sine)
        off = 0.72 * off - 0.18 * prev_off
        prev_off = off
        x = p0[0] + dx * u + nx * off
        y = p0[1] + dy * u + ny * off
        if keep_inside and not inside_rounded_envelope(x, y, margin=1.4):
            x = p0[0] + dx * u
            y = p0[1] + dy * u
        pts.append((x, y))
        ts.append(t0 + (t1 - t0) * u)
    pts.append(p1)
    ts.append(t1)
    return CrackBranch(pts, ts, crack_w0, crack_w1, has_vine=has_vine, kind=kind)


def attach_barbs(rng, branch, spacing=8.8, size_scale=1.0, early_barb=False):
    """Place sharp hooked rose-thorn barbs along primary/secondary crack-vines."""
    if not branch.has_vine or len(branch.pts) < 3:
        return
    side = 1 if rng.random() < 0.5 else -1
    accum = spacing * (0.72 if early_barb else 0.32)
    for i in range(1, len(branch.pts)):
        x0, y0 = branch.pts[i - 1]
        x1, y1 = branch.pts[i]
        seg_l = math.hypot(x1 - x0, y1 - y0)
        if seg_l < 1e-4:
            continue
        seg_ang = math.atan2(y1 - y0, x1 - x0)
        d = spacing - accum
        while d < seg_l:
            u = d / seg_l
            bx = x0 + (x1 - x0) * u
            by = y0 + (y1 - y0) * u
            bt = branch.ts[i - 1] + (branch.ts[i] - branch.ts[i - 1]) * u
            if inside_rounded_envelope(bx, by, margin=3.5):
                b_ang = seg_ang + side * (0.76 + 0.36 * rng.random())
                pos_u = i / len(branch.pts)
                sc = size_scale * (1.08 - 0.28 * pos_u)
                # Bold razor-sharp curved thorns clearly legible at 3.5x-4x gameplay zoom
                b_len = (6.6 + 2.8 * rng.random()) * sc
                b_w = (2.35 + 0.70 * rng.random()) * sc
                branch.barbs.append((bt, bx, by, b_ang, b_len, b_w, side))
                side = -side
            d += spacing * (0.82 + 0.36 * rng.random())
        accum = seg_l - (d - spacing)


def build_edge_crack_network(variant_idx):
    """Build one clean, well-balanced Minecraft-style fracture + spiky vine network
    entering from the bottom straight edge band [18..46] and fanning across all quadrants
    of the block interior so stone facets remain crisp and readable between cracks."""
    rng = np.random.default_rng(8101 + variant_idx * 113)
    branches = []

    # Preset well-spaced fracture skeletons (4 distinct organic layouts that fan cleanly
    # across left, center, and right without clumping into a blob!)
    # Each tuple: entry_x, mid_target, top_exit_x, side_target_y_left, side_target_y_right
    presets = [
        # Variant 0: twin roots splitting cleanly toward upper-left & upper-right + cross-fracture
        ((23.0, 64.0), (20.0, 32.0), (26.0, 0.0),  (41.0, 64.0), (46.0, 34.0), (43.0, 0.0)),
        # Variant 1: central V-split piercing from center-bottom and radiating to top + both sides
        ((31.0, 64.0), (26.0, 38.0), (21.0, 0.0),  (35.0, 64.0), (44.0, 32.0), (45.0, 0.0)),
        # Variant 2: diagonal sweep from bottom-left to top-right + counter-branch to left
        ((24.0, 64.0), (34.0, 36.0), (42.0, 0.0),  (43.0, 64.0), (48.0, 42.0), (64.0, 26.0)),
        # Variant 3: asymmetric trident — strong central spire + flanking fissures to both walls
        ((33.0, 64.0), (31.0, 28.0), (34.0, 0.0),  (21.0, 64.0), (16.0, 40.0), (0.0, 24.0)),
    ]
    a0, a_mid, a_end, b0, b_mid, b_end = presets[variant_idx]

    # Slight organic jitter on interior junctions (keep entry/exit points in safe straight band)
    def jpt(p, amt=2.6):
        if p[0] <= 0.5 or p[0] >= CELL - 0.5 or p[1] <= 0.5 or p[1] >= CELL - 0.5:
            return p
        return (p[0] + (rng.random() - 0.5) * amt * 2, p[1] + (rng.random() - 0.5) * amt * 2)

    a_mid = jpt(a_mid, 3.0)
    b_mid = jpt(b_mid, 3.0)

    # Primary fracture trunk A (entry -> mid -> exit, split cleanly in 2 segments for sharp elbow!)
    t_a_mid = 0.42 + 0.05 * rng.random()
    pA1 = jagged_path_between(rng, a0, a_mid, 0.0, t_a_mid, n_segs=5, jitter=3.2,
                              crack_w0=3.5, crack_w1=2.4, has_vine=True, kind="primary")
    pA2 = jagged_path_between(rng, a_mid, a_end, t_a_mid, 0.86, n_segs=5, jitter=3.5,
                              crack_w0=2.4, crack_w1=1.15, has_vine=True, kind="primary")
    branches.extend([pA1, pA2])

    # Primary fracture trunk B
    t_b_mid = 0.45 + 0.05 * rng.random()
    pB1 = jagged_path_between(rng, b0, b_mid, 0.04, t_b_mid, n_segs=5, jitter=3.2,
                              crack_w0=3.2, crack_w1=2.2, has_vine=True, kind="primary")
    pB2 = jagged_path_between(rng, b_mid, b_end, t_b_mid, 0.90, n_segs=5, jitter=3.4,
                              crack_w0=2.2, crack_w1=1.05, has_vine=True, kind="primary")
    branches.extend([pB1, pB2])

    # Secondary thorny forks reaching cleanly into open quadrants & straight side edges
    # Left-side reach
    left_src = pA1.pts[len(pA1.pts) // 2] if variant_idx != 3 else pB1.pts[len(pB1.pts) // 2]
    left_t0  = pA1.ts[len(pA1.ts) // 2]   if variant_idx != 3 else pB1.ts[len(pB1.ts) // 2]
    left_dst = (0.0, 26.0 + 16.0 * rng.random())
    if variant_idx != 3:
        branches.append(jagged_path_between(rng, left_src, left_dst, left_t0 + 0.04, 0.78,
                                            n_segs=4, jitter=2.8, crack_w0=2.3, crack_w1=1.0,
                                            has_vine=True, kind="secondary"))
    else:
        # Variant 3 already sends B2 to left edge; send secondary to upper-left & right edge
        branches.append(jagged_path_between(rng, pA1.pts[-1], (64.0, 24.0 + 14.0 * rng.random()),
                                            t_a_mid + 0.03, 0.84, n_segs=5, jitter=3.0,
                                            crack_w0=2.35, crack_w1=1.0, has_vine=True, kind="secondary"))
        branches.append(jagged_path_between(rng, (45.0, 64.0), (50.0, 42.0), 0.14, 0.56,
                                            n_segs=4, jitter=2.6, crack_w0=2.4, crack_w1=1.05,
                                            has_vine=True, kind="secondary"))

    # Right-side reach (when B2 goes to top instead of right)
    if variant_idx in (0, 1):
        r_src = pB1.pts[-2]
        r_t0 = pB1.ts[-2]
        branches.append(jagged_path_between(rng, r_src, (64.0, 28.0 + 16.0 * rng.random()),
                                            r_t0 + 0.04, 0.80, n_segs=4, jitter=2.6,
                                            crack_w0=2.2, crack_w1=0.95, has_vine=True, kind="secondary"))

    # Cross-fracture bridging between trunk A and trunk B (creates real polygonal stone facets!)
    bridge_p0 = pA1.pts[-1]
    bridge_p1 = pB2.pts[len(pB2.pts) // 2] if variant_idx % 2 == 0 else pB1.pts[-1]
    bridge_t0 = max(pA1.ts[-1], 0.42)
    branches.append(jagged_path_between(rng, bridge_p0, bridge_p1, bridge_t0, min(0.86, bridge_t0 + 0.30),
                                        n_segs=4, jitter=2.8, crack_w0=2.1, crack_w1=1.15,
                                        has_vine=True, kind="secondary"))

    # Upper splinter reaching toward opposite top band (for variant 2 where B2 goes right)
    if variant_idx == 2:
        branches.append(jagged_path_between(rng, pA1.pts[-1], (20.0, 0.0), t_a_mid + 0.05, 0.88,
                                            n_segs=5, jitter=3.0, crack_w0=2.15, crack_w1=0.95,
                                            has_vine=True, kind="secondary"))

    # Crisp dark hairline rock fracture splinters (NO woody vine inside — pure Minecraft stone cracking!)
    # Appear progressively across stages 3..9, with a final shatter burst in stages 7..9.
    vine_branches = list(branches)
    for bi, parent in enumerate(vine_branches):
        n_pts = len(parent.pts)
        if n_pts < 4:
            continue
        n_sp = 3 if parent.kind == "primary" else 1
        for s in range(n_sp):
            idx = max(1, min(n_pts - 2, int((0.24 + 0.62 * (s + 0.35) / n_sp) * (n_pts - 1))))
            px, py = parent.pts[idx]
            pt = parent.ts[idx]
            p_ang = math.atan2(parent.pts[idx + 1][1] - parent.pts[idx - 1][1],
                               parent.pts[idx + 1][0] - parent.pts[idx - 1][0])
            side = 1 if (bi + s) % 2 == 0 else -1
            s_ang = p_ang + side * (0.72 + 0.48 * rng.random())
            s_len = 12.0 + 11.0 * rng.random()
            ex = px + math.cos(s_ang) * s_len
            ey = py + math.sin(s_ang) * s_len
            for shrink in (1.0, 0.75, 0.55):
                tx = px + math.cos(s_ang) * s_len * shrink
                ty = py + math.sin(s_ang) * s_len * shrink
                if inside_rounded_envelope(tx, ty, margin=2.0):
                    ex, ey = tx, ty
                    break
            else:
                continue
            # Third splinter on primary trunks is a late shatter crack (stages 7..9!)
            if s == 2:
                st0 = 0.72 + 0.10 * rng.random()
                st1 = min(1.00, st0 + 0.16)
            else:
                st0 = min(0.82, pt + 0.10 + 0.12 * rng.random())
                st1 = min(0.98, st0 + 0.16 + 0.10 * rng.random())
            branches.append(jagged_path_between(rng, (px, py), (ex, ey), st0, st1,
                                                n_segs=3, jitter=2.4, crack_w0=1.85, crack_w1=0.55,
                                                has_vine=False, kind="splinter"))

    # Attach crisp well-spaced thorn barbs (early_barb on entry trunks so Stage 0-1 already reads team color!)
    for bi, b in enumerate(branches):
        if b.kind == "primary":
            attach_barbs(rng, b, spacing=9.6, size_scale=1.0, early_barb=(bi in (0, 2)))
        elif b.kind == "secondary":
            attach_barbs(rng, b, spacing=11.0, size_scale=0.84, early_barb=False)

    return branches


def build_radial_crack_network(variant_idx):
    """Center-burst fracture + spiky vine web radiating cleanly from (32, 32)."""
    rng = np.random.default_rng(9307 + variant_idx * 149)
    branches = []
    cx, cy = CELL * 0.5, CELL * 0.5
    # 5 evenly spaced main fractures reaching straight central edge bands
    targets = [
        (30.0 + variant_idx * 4.0, 0.0),
        (64.0, 24.0 + variant_idx * 8.0),
        (46.0 - variant_idx * 6.0, 64.0),
        (19.0 + variant_idx * 5.0, 64.0),
        (0.0, 34.0 - variant_idx * 9.0),
    ]
    for i, dst in enumerate(targets):
        arm = jagged_path_between(rng, (cx, cy), dst, 0.0 + 0.03 * (i % 2), 0.84 + 0.08 * (i % 2),
                                  n_segs=6, jitter=3.2, crack_w0=3.1, crack_w1=1.05,
                                  has_vine=True, kind="primary")
        branches.append(arm)
        # One clean diagonal fracture fork off each arm
        idx = 2 + (i % 2)
        px, py = arm.pts[idx]
        pt = arm.ts[idx]
        p_ang = math.atan2(dst[1] - cy, dst[0] - cx)
        f_ang = p_ang + (0.68 if i % 2 == 0 else -0.68)
        f_len = 15.0 + 6.0 * rng.random()
        ex, ey = px + math.cos(f_ang) * f_len, py + math.sin(f_ang) * f_len
        if inside_rounded_envelope(ex, ey, margin=2.2):
            branches.append(jagged_path_between(rng, (px, py), (ex, ey), pt + 0.08, min(0.98, pt + 0.36),
                                                n_segs=3, jitter=2.2, crack_w0=1.85, crack_w1=0.60,
                                                has_vine=(i % 2 == 0), kind="secondary" if i % 2 == 0 else "splinter"))
    for bi, b in enumerate(branches):
        if b.kind == "primary":
            attach_barbs(rng, b, spacing=9.4, size_scale=0.95, early_barb=(bi < 3))
        elif b.kind == "secondary":
            attach_barbs(rng, b, spacing=11.0, size_scale=0.78)
    return branches


# ── Supersampled Drawing ───────────────────────────────────────────────────────

def draw_tapered_ribbon(draw, pts, widths, color):
    if len(pts) < 2:
        return
    for i in range(len(pts) - 1):
        x0, y0 = pts[i]
        x1, y1 = pts[i + 1]
        w0, w1 = widths[i] * 0.5, widths[i + 1] * 0.5
        dx, dy = x1 - x0, y1 - y0
        l = math.hypot(dx, dy)
        if l < 1e-4:
            continue
        nx, ny = -dy / l, dx / l
        draw.polygon([
            ((x0 + nx * w0) * SS, (y0 + ny * w0) * SS),
            ((x1 + nx * w1) * SS, (y1 + ny * w1) * SS),
            ((x1 - nx * w1) * SS, (y1 - ny * w1) * SS),
            ((x0 - nx * w0) * SS, (y0 - ny * w0) * SS),
        ], fill=color)
        r = w0 * SS
        if r >= 0.6:
            draw.ellipse((x0 * SS - r, y0 * SS - r, x0 * SS + r, y0 * SS + r), fill=color)
    xf, yf = pts[-1]
    rf = widths[-1] * 0.5 * SS
    if rf >= 0.45:
        draw.ellipse((xf * SS - rf, yf * SS - rf, xf * SS + rf, yf * SS + rf), fill=color)


def curved_barb_poly(bx, by, angle, length, base_w, curve_sign, grow=1.0):
    L = length * grow
    W = base_w * grow
    ca, sa = math.cos(angle), math.sin(angle)
    px, py = -sa, ca
    tip_x = bx + ca * L + px * curve_sign * L * 0.22
    tip_y = by + sa * L + py * curve_sign * L * 0.22
    m1_x = bx + ca * L * 0.42 + px * (W * 0.38 + curve_sign * L * 0.06)
    m1_y = by + sa * L * 0.42 + py * (W * 0.38 + curve_sign * L * 0.06)
    m2_x = bx + ca * L * 0.35 - px * (W * 0.30 - curve_sign * L * 0.05)
    m2_y = by + sa * L * 0.35 - py * (W * 0.30 - curve_sign * L * 0.05)
    b1_x = bx - ca * W * 0.38 + px * W * 0.82
    b1_y = by - sa * W * 0.38 + py * W * 0.82
    b2_x = bx - ca * W * 0.32 - px * W * 0.72
    b2_y = by - sa * W * 0.32 - py * W * 0.72
    return [(p[0] * SS, p[1] * SS) for p in ((b1_x, b1_y), (m1_x, m1_y), (tip_x, tip_y), (m2_x, m2_y), (b2_x, b2_y))]


def render_crack_stage(branches, stage_idx, corner_mask):
    sf = stage_idx / (STAGES - 1)   # 0.0 .. 1.0
    frontier = 0.22 + 0.78 * sf
    # Cracks start crisp and widen dramatically into bold Minecraft-style chasms in stages 6..9!
    widen = 0.68 + 1.02 * (sf ** 1.05)

    ao_img     = Image.new("L", (S, S), 0)
    crev_img   = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    vine_img   = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    accent_img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    d_ao   = ImageDraw.Draw(ao_img)
    d_crev = ImageDraw.Draw(crev_img)
    d_vine = ImageDraw.Draw(vine_img)
    d_acc  = ImageDraw.Draw(accent_img)

    # 1. Fractures + slender dark woody vines tucked INSIDE the cracks
    for b in branches:
        pts, ts = b.sample_at(frontier)
        if len(pts) < 2:
            continue
        n = len(pts)
        crev_w, ao_w, vine_w, vein_w = [], [], [], []
        for i, t in enumerate(ts):
            age = max(0.0, min(1.0, (frontier - t) / 0.38))
            u = i / max(1, n - 1)
            taper = (1.0 - u) * b.crack_w0 + u * b.crack_w1
            if i == n - 1:
                taper *= 0.25   # razor-sharp crack tip!
            cw = taper * widen * (0.50 + 0.50 * (age ** 0.65))
            crev_w.append(max(0.65, cw * 1.38))
            ao_w.append(max(1.4, cw * 2.4))
            # Vine is SLENDER — sits cleanly INSIDE the dark crack walls!
            vine_w.append(max(0.35, cw * 0.56))
            vein_w.append(max(0.25, cw * 0.26))

        # Soft carved AO shadow around the fracture
        draw_tapered_ribbon(d_ao, pts, ao_w, int(120 + 85 * sf))

        # Faint chipped-rock light lip on top-left edge (gives carved 3D crack feel!)
        if sf >= 0.10:
            lip_pts = [(p[0] - 0.75, p[1] - 0.75) for p in pts]
            draw_tapered_ribbon(d_vine, lip_pts, [max(0.45, w * 0.48) for w in crev_w],
                                (236, 222, 198, int(48 + 40 * sf)))

        # Crisp dark carved rock fissure (the star of the Minecraft-breaking look!)
        draw_tapered_ribbon(d_crev, pts, crev_w, (*CRACK_CORE, 252))

        # Slender gnarled woody vine wedged tightly inside the dark fissure
        if b.has_vine:
            draw_tapered_ribbon(d_vine, pts, vine_w, (*VINE_DARK, 242))
            hl_pts = [(p[0] - 0.20, p[1] - 0.20) for p in pts]
            draw_tapered_ribbon(d_vine, hl_pts, [w * 0.56 for w in vine_w], (*VINE_MID, 224))
            # Crisp team-colored sap filament along primary cracks (barbs carry main team pop,
            # while the vein keeps dark blocks unmistakably readable at gameplay zoom!)
            if b.kind == "primary":
                draw_tapered_ribbon(d_acc, pts, [w * 0.95 for w in vein_w], (240, 246, 255, int(115 + 95 * sf)))

    # 2. Razor-sharp curved thorn barbs poking out along the cracks!
    for b in branches:
        for (bt, bx, by, b_ang, b_len, b_w, side) in b.barbs:
            if bt > frontier - 0.02:
                continue
            grow = min(1.0, (frontier - bt - 0.02) / 0.16)
            grow = 0.52 + 0.48 * (grow * grow * (3 - 2 * grow))
            grow *= (0.76 + 0.30 * sf)

            # Deep sepia-black ink silhouette so barb cuts sharply against light & dark rock
            d_crev.polygon(curved_barb_poly(bx, by, b_ang, b_len * 1.15, b_w * 1.38, side, grow),
                           fill=(*CRACK_CORE, 250))
            # Slender woody base
            d_vine.polygon(curved_barb_poly(bx, by, b_ang, b_len * 0.94, b_w * 0.88, side, grow),
                           fill=(*VINE_HIGH, 240))
            # Gleaming team-colored thorn tip in ACCENT layer
            ca, sa = math.cos(b_ang), math.sin(b_ang)
            tx = bx + ca * b_len * grow * 0.14
            ty = by + sa * b_len * grow * 0.14
            d_acc.polygon(curved_barb_poly(tx, ty, b_ang, b_len * 0.86, b_w * 0.80, side, grow),
                          fill=(255, 255, 255, int(225 + 30 * sf)))

    # 3. Downsample & composite into crisp 64x64 RGBA
    ao_arr = gaussian_filter(np.asarray(ao_img, dtype=np.float64) / 255.0, sigma=2.2 * SS)
    ao_64 = np.asarray(
        Image.fromarray((np.clip(ao_arr, 0, 1) * 255).astype(np.uint8), "L")
        .resize((CELL, CELL), Image.LANCZOS),
        dtype=np.float64
    ) / 255.0

    crev_64 = np.asarray(crev_img.resize((CELL, CELL), Image.LANCZOS), dtype=np.float64) / 255.0
    vine_64 = np.asarray(vine_img.resize((CELL, CELL), Image.LANCZOS), dtype=np.float64) / 255.0
    acc_64  = np.asarray(accent_img.resize((CELL, CELL), Image.LANCZOS), dtype=np.float64) / 255.0

    rng_n = np.random.default_rng(777 + stage_idx * 17)
    grain = gaussian_filter(rng_n.standard_normal((CELL, CELL)), sigma=0.65) * 0.07

    base_rgb = np.zeros((CELL, CELL, 3), dtype=np.float64)
    base_rgb[..., 0] = CRACK_CORE[0] / 255.0
    base_rgb[..., 1] = CRACK_CORE[1] / 255.0
    base_rgb[..., 2] = CRACK_CORE[2] / 255.0
    # Soft fracture shadow hugging the cracks — keeps rock facets clean & readable!
    base_a = np.clip(ao_64 * (0.28 + 0.24 * sf) * (1.0 + grain), 0.0, 0.65)

    def over(dst_rgb, dst_a, src_rgb, src_a):
        out_a = src_a + dst_a * (1.0 - src_a)
        safe_a = np.maximum(out_a, 1e-6)
        out_rgb = (src_rgb * src_a[..., None] + dst_rgb * dst_a[..., None] * (1.0 - src_a[..., None])) / safe_a[..., None]
        return np.clip(out_rgb, 0.0, 1.0), np.clip(out_a, 0.0, 1.0)

    # Note: vine_img holds the faint upper-left rock lip, so put crevice OVER the lip, then woody vine OVER crevice?
    # Actually vine_64 holds both lip and vine body — composite crevice first, then vine_64 on top cleanly:
    base_rgb, base_a = over(base_rgb, base_a, crev_64[..., :3], crev_64[..., 3])
    v_rgb = np.clip(vine_64[..., :3] * (1.0 + grain[..., None] * 1.2), 0.0, 1.0)
    base_rgb, base_a = over(base_rgb, base_a, v_rgb, vine_64[..., 3])

    base_a *= corner_mask
    acc_a = np.clip(acc_64[..., 3] * corner_mask, 0.0, 1.0)
    acc_rgb = np.clip(acc_64[..., :3], 0.0, 1.0)

    base_out = np.zeros((CELL, CELL, 4), dtype=np.uint8)
    base_out[..., :3] = (base_rgb * 255 + 0.5).astype(np.uint8)
    base_out[..., 3]  = (base_a * 255 + 0.5).astype(np.uint8)

    acc_out = np.zeros((CELL, CELL, 4), dtype=np.uint8)
    acc_out[..., :3] = (acc_rgb * 255 + 0.5).astype(np.uint8)
    acc_out[..., 3]  = (acc_a * 255 + 0.5).astype(np.uint8)

    return base_out, acc_out


def generate_crack_atlases(out_dir):
    corner_mask = rounded_corner_mask_cell()
    base_atlas = np.zeros((TOTAL_VARIANTS * CELL, STAGES * CELL, 4), dtype=np.uint8)
    acc_atlas  = np.zeros((TOTAL_VARIANTS * CELL, STAGES * CELL, 4), dtype=np.uint8)

    for v in range(TOTAL_VARIANTS):
        branches = build_edge_crack_network(v) if v < EDGE_VARIANTS else build_radial_crack_network(v - EDGE_VARIANTS)
        for st in range(STAGES):
            b_cell, a_cell = render_crack_stage(branches, st, corner_mask)
            y0, y1 = v * CELL, (v + 1) * CELL
            x0, x1 = st * CELL, (st + 1) * CELL
            base_atlas[y0:y1, x0:x1] = b_cell
            acc_atlas[y0:y1, x0:x1]  = a_cell

    Image.fromarray(base_atlas, "RGBA").save(os.path.join(out_dir, "thorn_cracks_base.png"))
    Image.fromarray(acc_atlas, "RGBA").save(os.path.join(out_dir, "thorn_cracks_accent.png"))
    print(f"Wrote thorn_cracks_{{base,accent}}.png ({STAGES * CELL}x{TOTAL_VARIANTS * CELL})")


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    out_dir = os.path.join(root, "Assets")
    os.makedirs(out_dir, exist_ok=True)
    generate_crack_atlases(out_dir)


if __name__ == "__main__":
    main()
