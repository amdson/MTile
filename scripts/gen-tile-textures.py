#!/usr/bin/env python3
"""Generate the biome block textures in Assets/Tiles/.

Each texture is a 512x512 seamlessly tileable painted swatch: 16 tiles at 32 texels
per tile, the same layout as the ink terrain's wash (Drawing/TerrainInk.cs), so the
renderer samples it continuously in world space. Full colour, authored in the muted
ink-and-wash palette: pigment blotches, tide lines, granulation, and a little sepia
ink detail per material (pebbles, cracks, strata, ripples). Opaque RGB, except leaves,
which is straight-alpha RGBA: the canopy is drawn over the players, so it is see-through
(BiomeSkin premultiplies it on load).

Needs numpy, pillow, scipy:
    python3 -m venv /tmp/tilegen && /tmp/tilegen/bin/pip install numpy pillow scipy
    /tmp/tilegen/bin/python scripts/gen-tile-textures.py [material ...]

Deterministic (fixed seeds). The PNGs are checked in; the game never runs this.
Which biome uses which texture is decided in Drawing/TerrainBiome.cs.
"""
import math
import os
import sys

import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import gaussian_filter, map_coordinates
from scipy.spatial import cKDTree

S = 512          # texture size, texels
TILE = 32        # texels per tile
SS = 3           # supersampling for drawn ink detail
SEPIA = (58, 40, 30)


# ---- periodic noise ------------------------------------------------------------------

def _spectrum(seed):
    rng = np.random.default_rng(seed)
    f = np.fft.fft2(rng.standard_normal((S, S)))
    fy = np.fft.fftfreq(S)[:, None]
    fx = np.fft.fftfreq(S)[None, :]
    return f, fx, fy


def _finish(f):
    n = np.real(np.fft.ifft2(f))
    n -= n.mean()
    n /= n.std() + 1e-9
    return np.clip(n / 2.2, -1.0, 1.0)


def blobs(seed, wl, wly=None):
    """Smooth periodic noise, -1..1, features about `wl` texels across (wly: vertical)."""
    wly = wly or wl
    f, fx, fy = _spectrum(seed)
    return _finish(f * np.exp(-0.5 * ((fx * wl) ** 2 + (fy * wly) ** 2) * 2.2))


def band(seed, wl, wly=None, width=0.45):
    """Band-limited periodic noise: only features near `wl` texels (no broad drift)."""
    wly = wly or wl
    f, fx, fy = _spectrum(seed)
    r = np.sqrt((fx * wl) ** 2 + (fy * wly) ** 2)
    return _finish(f * np.exp(-((r - 1.0) / width) ** 2))


def fbm(seed, wl, octaves=4, gain=0.55, aspect=1.0):
    out = np.zeros((S, S))
    amp, tot = 1.0, 0.0
    for o in range(octaves):
        out += amp * blobs(seed + 17 * o, wl / 2 ** o, wl / 2 ** o / aspect)
        tot += amp
        amp *= gain
    return out / tot


def warp(img, dx, dy, order=1):
    yy, xx = np.mgrid[0:S, 0:S].astype(np.float64)
    coords = [yy + dy, xx + dx]
    if img.ndim == 2:
        return map_coordinates(img, coords, order=order, mode="grid-wrap")
    return np.stack([map_coordinates(img[..., c], coords, order=1, mode="grid-wrap")
                     for c in range(img.shape[2])], axis=-1)


def blur(img, sigma):
    return gaussian_filter(img, sigma, mode="wrap")


def smooth(a, b, x):
    t = np.clip((x - a) / (b - a), 0.0, 1.0)
    return t * t * (3 - 2 * t)


# ---- voronoi -------------------------------------------------------------------------

def voronoi(seed, cell, jitter=0.9, aspect=1.0):
    """Wrapped Voronoi on a jittered grid. `cell` = mean cell width in texels; aspect > 1
    makes cells taller than wide. Returns (edge distance in texels, cell id, cell count)."""
    rng = np.random.default_rng(seed)
    nx = max(2, round(S / cell))
    ny = max(2, round(S / (cell * aspect)))
    gx, gy = np.meshgrid(np.arange(nx), np.arange(ny))
    px = (gx + 0.5 + (rng.random((ny, nx)) - 0.5) * jitter) * (S / nx)
    py = (gy + 0.5 + (rng.random((ny, nx)) - 0.5) * jitter) * (S / ny)
    pts = np.stack([px.ravel(), py.ravel()], axis=1)
    n = len(pts)
    tiled = np.concatenate([pts + np.array([ox * S, oy * S]) for oy in (-1, 0, 1) for ox in (-1, 0, 1)])
    yy, xx = np.mgrid[0:S, 0:S]
    q = np.stack([xx.ravel() + 0.5, yy.ravel() + 0.5], axis=1)
    d, idx = cKDTree(tiled).query(q, k=2)
    p1, p2 = tiled[idx[:, 0]], tiled[idx[:, 1]]
    # Exact distance to the bisector between the two nearest sites.
    edge = (d[:, 1] ** 2 - d[:, 0] ** 2) / (2 * np.linalg.norm(p2 - p1, axis=1) + 1e-9)
    return edge.reshape(S, S), (idx[:, 0] % n).reshape(S, S), n


def cell_values(seed, ids, n):
    return np.random.default_rng(seed).random(n)[ids] * 2 - 1


# ---- drawn ink detail ----------------------------------------------------------------

class Ink:
    """A supersampled RGBA layer; every shape is drawn wrapped so the result tiles."""

    def __init__(self):
        self.img = Image.new("RGBA", (S * SS, S * SS), (0, 0, 0, 0))
        self.d = ImageDraw.Draw(self.img)

    def _each(self, pts):
        xs = [p[0] for p in pts]
        ys = [p[1] for p in pts]
        for oy in (-S, 0, S):
            if max(ys) + oy < -4 or min(ys) + oy > S + 4:
                continue
            for ox in (-S, 0, S):
                if max(xs) + ox < -4 or min(xs) + ox > S + 4:
                    continue
                yield [((x + ox) * SS, (y + oy) * SS) for x, y in pts]

    def line(self, pts, color, alpha, width=1.0):
        fill = (*color, int(255 * alpha))
        for p in self._each(pts):
            self.d.line(p, fill=fill, width=max(1, round(width * SS)), joint="curve")

    def poly(self, pts, color=None, alpha=1.0, outline=None, outline_alpha=1.0, width=1.0):
        for p in self._each(pts):
            if color is not None:
                self.d.polygon(p, fill=(*color, int(255 * alpha)))
            if outline is not None:
                self.d.line(p + [p[0]], fill=(*outline, int(255 * outline_alpha)),
                            width=max(1, round(width * SS)), joint="curve")

    def over(self, rgb):
        a = np.asarray(self.img.resize((S, S), Image.LANCZOS)).astype(np.float64) / 255.0
        return rgb * (1 - a[..., 3:4]) + a[..., :3] * a[..., 3:4]

    def over_rgba(self, rgba):
        """Straight-alpha 'over' onto a translucent base; returns straight-alpha RGBA."""
        a = np.asarray(self.img.resize((S, S), Image.LANCZOS)).astype(np.float64) / 255.0
        ia, ba = np.clip(a[..., 3:4], 0, 1), rgba[..., 3:4]
        out_a = ia + ba * (1 - ia)
        out_rgb = (a[..., :3] * ia + rgba[..., :3] * ba * (1 - ia)) / np.maximum(out_a, 1e-6)
        return np.concatenate([out_rgb, out_a], axis=-1)


def blob_outline(rng, cx, cy, rx, ry, angle=0.0, lumps=0.18, n=14):
    ph = rng.random(3) * math.tau
    pts = []
    for i in range(n):
        t = i / n * math.tau
        r = 1 + lumps * (math.sin(2 * t + ph[0]) * 0.6 + math.sin(3 * t + ph[1]) * 0.4)
        x, y = rx * r * math.cos(t), ry * r * math.sin(t)
        pts.append((cx + x * math.cos(angle) - y * math.sin(angle),
                    cy + x * math.sin(angle) + y * math.cos(angle)))
    return pts


def wobble_line(rng, x0, y0, length, angle, wobble=1.5, step=4.0):
    pts, n = [], max(2, int(length / step))
    off, drift = 0.0, 0.0
    for i in range(n + 1):
        t = i * length / n
        drift += (rng.random() - 0.5) * wobble * 0.5
        off = off * 0.7 + drift * 0.3 + (rng.random() - 0.5) * wobble * 0.4
        pts.append((x0 + t * math.cos(angle) - off * math.sin(angle),
                    y0 + t * math.sin(angle) + off * math.cos(angle)))
    return pts


def scatter(rng, count, min_dist):
    """Wrapped Poisson-ish scatter (dart throwing)."""
    pts = []
    for _ in range(count * 30):
        if len(pts) >= count:
            break
        x, y = rng.random() * S, rng.random() * S
        if all(min(abs(x - a), S - abs(x - a)) ** 2 + min(abs(y - b), S - abs(y - b)) ** 2 >= min_dist ** 2
               for a, b in pts):
            pts.append((x, y))
    return pts


# ---- painting ------------------------------------------------------------------------

def col(c):
    return np.array(c, dtype=np.float64) / 255.0


def mix(a, b, t):
    return a * (1 - t[..., None]) + b * t[..., None]


def pigment(base, seed, light=None, dark=None, hue=None, wl=150, amount=1.0):
    """A wash of `base` drifting toward `light` / `dark` in broad blotches, with an
    optional third pigment `hue` on its own unrelated pattern."""
    base = col(base)
    rgb = np.broadcast_to(base, (S, S, 3)).copy()
    n = fbm(seed, wl, 3)
    if light is not None:
        rgb = mix(rgb, col(light), np.clip(n, 0, 1) * amount)
    if dark is not None:
        rgb = mix(rgb, col(dark), np.clip(-n, 0, 1) * amount)
    if hue is not None:
        rgb = mix(rgb, col(hue), smooth(0.1, 0.9, fbm(seed + 5, wl * 0.7, 3)) * 0.6 * amount)
    return rgb


def watercolour(rgb, seed, blot=0.07, tide=0.07, grain=0.035, paper=0.02):
    """The shared finish: uneven pigment load, darker tide lines where a wash dried
    against another, granulation, a faint brush direction."""
    b = fbm(seed, 120, 3)
    t = np.exp(-(b / 0.09) ** 2) * smooth(-0.1, 0.5, blobs(seed + 1, 90))
    g = 0.6 * blobs(seed + 2, 3.2) + 0.4 * blobs(seed + 3, 1.6)
    streak = blobs(seed + 4, 10, 60)
    f = 1 + blot * b - tide * t + grain * g + paper * streak
    return rgb * f[..., None]


def finish(img):
    """To an 8-bit PNG image: RGB, or straight-alpha RGBA when given 4 channels."""
    return Image.fromarray((np.clip(img, 0, 1) * 255 + 0.5).astype(np.uint8),
                           "RGBA" if img.shape[-1] == 4 else "RGB")


def speckle(rgb, seed, color, density=0.02, size=1.0, alpha=0.5):
    """Sparse soft flecks (grit, sparkle, ash)."""
    n = blobs(seed, 2.2 * size)
    thr = np.quantile(n, 1 - density)
    m = smooth(thr, thr + 0.12, n) * alpha
    return mix(rgb, col(color), m)


def pebbles(ink, rng, count, rmin, rmax, fills, min_dist=None, outline=SEPIA, outline_alpha=0.5, flat=0.75):
    for (x, y) in scatter(rng, count, min_dist or rmax * 2.6):
        r = rmin + (rmax - rmin) * rng.random() ** 1.6
        ang = (rng.random() - 0.5) * 0.9
        pts = blob_outline(rng, x, y, r, r * (flat + 0.2 * rng.random()), ang)
        ink.poly(pts, color=fills[int(rng.integers(len(fills)))], alpha=0.85,
                 outline=outline, outline_alpha=outline_alpha, width=0.8)
        # A dab of light on the upper left, so it reads as a stone and not a hole.
        hl = blob_outline(rng, x - r * 0.25, y - r * 0.25, r * 0.38, r * 0.25, ang, n=8)
        ink.poly(hl, color=(255, 250, 240), alpha=0.22)


def cracks(edge, seed, width=1.0, breaks=0.0, soft=0.8):
    """Line mask 0..1 along Voronoi edges; `breaks` lifts the pen over a share of them."""
    w = width * (1 + 0.5 * blobs(seed, 18))
    m = 1 - smooth(w * 0.5, w * 0.5 + soft, edge)
    if breaks > 0:
        gate = blobs(seed + 1, 46)
        m = m * smooth(np.quantile(gate, breaks) - 0.05, np.quantile(gate, breaks) + 0.2, gate)
    return m


# ---- forest --------------------------------------------------------------------------

def loam():
    """Forest dirt: warm humus with pebbles, dark flecks and the odd root."""
    rng = np.random.default_rng(101)
    rgb = pigment((164, 116, 80), 100, light=(184, 138, 96), dark=(128, 88, 62), hue=(150, 112, 70))
    # Clods: soft darker patches a third of a tile across.
    rgb = rgb * (1 - 0.07 * smooth(0.1, 0.8, band(103, 13))[..., None])
    rgb = speckle(rgb, 104, (84, 56, 40), density=0.035, size=1.1, alpha=0.5)
    rgb = speckle(rgb, 105, (214, 176, 130), density=0.02, size=0.8, alpha=0.45)
    rgb = watercolour(rgb, 106)
    ink = Ink()
    pebbles(ink, rng, 46, 2.2, 5.0, [(176, 160, 138), (150, 138, 122), (196, 178, 150)], min_dist=40)
    for (x, y) in scatter(rng, 18, 90):           # root hairs
        ang = (rng.random() - 0.5) * 1.2 + (math.pi / 2 if rng.random() < 0.5 else 0.3)
        pts = wobble_line(rng, x, y, 14 + 26 * rng.random(), ang, wobble=3.2)
        ink.line(pts, (92, 60, 40), 0.45, 0.9)
    return ink.over(rgb)


def moss_stone():
    """Forest / island rock: cohesive painterly coastal limestone & warm slate — broad
    irregular sedimentary beds, soft terraced rock planes (no Voronoi crack web or
    pillowy cells), gentle muted olive-moss tucked along damp shelves, subtle mineral
    flecks, and sparse hand-inked ledge whispers matching loam's calm finish."""
    rng = np.random.default_rng(201)
    yy = np.mgrid[0:S, 0:S][0].astype(np.float64)

    # 1. Harmonious warm-slate / cool-limestone watercolor wash.
    rgb = pigment(
        (126, 122, 114), 200,
        light=(154, 148, 136),
        dark=(92, 92, 94),
        hue=(136, 124, 108),
        wl=165,
        amount=0.88,
    )

    # 2. Broad irregular sedimentary rock beds across the full 512px height (non-repeating),
    #    softly folded and blurred like wet-on-wet watercolor washes.
    fold = 22.0 * blobs(202, 220, 140) + 6.5 * blobs(203, 78, 48)
    y_bed = (yy + fold) % S
    bed_tones = np.array([
        (146, 140, 128),  # warm sunlit limestone
        (112, 112, 114),  # cool slate recess
        (134, 128, 118),  # mid coastal rock
        (100, 100, 104),  # deep slate seam
        (144, 136, 122),  # pale weathered shelf
        (118, 116, 112),  # calm neutral stone
        (138, 130, 118),  # warm grey-ochre bed
        (106, 106, 108),  # cool lower stratum
    ], dtype=np.float64) / 255.0
    bed_h = np.array([72, 54, 80, 48, 66, 62, 74, 56], dtype=np.float64)
    bed_h = bed_h / bed_h.sum() * S
    bed_bounds = np.cumsum(bed_h)
    bed_idx = np.searchsorted(bed_bounds, y_bed, side="right") % len(bed_tones)
    beds_rgb = np.stack([blur(bed_tones[bed_idx][..., c], (5.5, 2.2)) for c in range(3)], axis=-1)
    rgb = mix(rgb, beds_rgb, np.full((S, S), 0.44))

    # 3. Soft terraced rock masses & subtle upper-left ledge relief (anisotropic fbm, no Voronoi).
    planes = (
        0.54 * fbm(204, 142, 3, aspect=2.6)
        + 0.30 * fbm(205, 58, 3, aspect=2.1)
        + 0.16 * blobs(206, 28, 14)
    )
    terraced = planes + 0.16 * np.sin(planes * 5.2)
    relief = blur(terraced, 2.2)
    slope = (
        np.roll(np.roll(relief, -3, 0), -2, 1)
        - np.roll(np.roll(relief, 3, 0), 2, 1)
    )
    # Catch-light on upper-left rock faces, gentle cool shade beneath ledges.
    rgb = rgb * (1.0 + 0.11 * terraced)[..., None]
    rgb = rgb * (1.0 + 0.30 * np.clip(slope, -0.35, 0.35))[..., None]
    # Cool blue-slate shadow tucked softly into deeper cliff hollows.
    hollow = smooth(0.18, 0.78, -planes)
    rgb = mix(rgb, col((84, 88, 96)), hollow * 0.24)

    # 4. Gentle muted olive-moss undertones tucked softly along damp ledges.
    moss_patch = smooth(0.14, 0.68, fbm(209, 118, 3, aspect=1.6))
    moss_shelf = 0.45 + 0.55 * smooth(-0.25, 0.55, slope * 2.2 + 0.5 * blobs(210, 44, 24))
    moss_grain = 0.60 + 0.40 * smooth(-0.4, 0.5, blobs(211, 9))
    moss = moss_patch * moss_shelf * moss_grain
    rgb = mix(rgb, col((104, 120, 82)), moss * 0.46)
    rgb = mix(rgb, col((126, 138, 92)), smooth(0.42, 0.84, moss) * 0.26)

    # 5. Subtle mineral flecks & shared watercolour wash (matches loam & silt finish).
    rgb = speckle(rgb, 212, (70, 66, 66), density=0.026, size=0.95, alpha=0.36)
    rgb = speckle(rgb, 213, (188, 182, 168), density=0.022, size=0.8, alpha=0.32)
    rgb = watercolour(rgb, 214, blot=0.072, tide=0.062, grain=0.034, paper=0.018)

    # 6. Sparse hand-inked horizontal bedding whispers & flat embedded limestone facets
    #    (same calm level of detail as loam's roots & pebbles — never busy).
    ink = Ink()
    for (x, y) in scatter(rng, 18, 92):
        r = 4.5 + 5.5 * rng.random()
        ang = (rng.random() - 0.5) * 0.28
        fill = [(142, 138, 128), (114, 112, 110), (132, 126, 116)][int(rng.integers(3))]
        ink.poly(blob_outline(rng, x, y, r, r * (0.42 + 0.16 * rng.random()), ang, lumps=0.14, n=12),
                 color=fill, alpha=0.32, outline=(68, 60, 54), outline_alpha=0.18, width=0.7)
    for (x, y) in scatter(rng, 24, 78):
        ang = (rng.random() - 0.5) * 0.22
        pts = wobble_line(rng, x, y, 18 + 28 * rng.random(), ang, wobble=1.4, step=4.0)
        hl_pts = [(px, py - 1.3) for px, py in pts]
        ink.line(hl_pts, (186, 180, 166), 0.18, 0.85)
        ink.line(pts, (62, 54, 48), 0.26, 0.90)
    return ink.over(rgb)


def silt():
    """Forest sand: pale leaf-litter silt, fine grit, scattered leaf flecks."""
    rng = np.random.default_rng(301)
    rgb = pigment((204, 180, 132), 300, light=(220, 200, 152), dark=(176, 150, 106), hue=(190, 176, 122))
    rgb = rgb * (1 + 0.035 * band(302, 6, 3))[..., None]
    rgb = speckle(rgb, 303, (132, 104, 70), density=0.05, size=0.8, alpha=0.5)
    rgb = speckle(rgb, 304, (236, 222, 184), density=0.03, size=0.7, alpha=0.5)
    rgb = watercolour(rgb, 305, grain=0.05)
    ink = Ink()
    for (x, y) in scatter(rng, 70, 34):            # leaf litter
        c = [(150, 112, 62), (126, 132, 70), (172, 128, 70)][int(rng.integers(3))]
        ang = rng.random() * math.pi
        ink.poly(blob_outline(rng, x, y, 3.2 + 1.6 * rng.random(), 1.3, ang, lumps=0.1, n=8), color=c, alpha=0.6,
                 outline=SEPIA, outline_alpha=0.3, width=0.6)
    return ink.over(rgb)


# ---- desert --------------------------------------------------------------------------

def dune_sand():
    """Desert sand: golden, wind-rippled, fine grain."""
    rng = np.random.default_rng(401)
    rgb = pigment((228, 192, 128), 400, light=(240, 212, 152), dark=(206, 164, 104), hue=(232, 186, 118))
    # Ripples: a warped horizontal sine, crests light and troughs a shade deeper.
    yy = np.mgrid[0:S, 0:S][0].astype(np.float64)
    period = TILE * 0.5
    phase = (yy + 9 * blobs(402, 70, 26) + 3 * blobs(403, 22, 10)) / period * math.tau
    ripple = np.sin(phase)
    strength = 0.5 + 0.5 * smooth(-0.5, 0.4, blobs(404, 110))
    rgb = rgb * (1 + 0.045 * ripple * strength)[..., None]
    trough = smooth(0.78, 1.0, -ripple) * strength
    rgb = mix(rgb, col((176, 132, 84)), trough * 0.35)
    rgb = speckle(rgb, 405, (160, 118, 72), density=0.045, size=0.7, alpha=0.4)
    rgb = speckle(rgb, 406, (252, 236, 196), density=0.03, size=0.6, alpha=0.5)
    rgb = watercolour(rgb, 407, tide=0.04, grain=0.045)
    ink = Ink()
    pebbles(ink, rng, 14, 1.6, 3.2, [(196, 160, 116), (170, 138, 104)], min_dist=90, outline_alpha=0.4)
    return ink.over(rgb)


def red_clay():
    """Desert dirt: terracotta, loosely bedded, pebbly."""
    rng = np.random.default_rng(501)
    rgb = pigment((194, 118, 82), 500, light=(214, 144, 100), dark=(160, 90, 66), hue=(204, 128, 76))
    beds = fbm(502, 150, 3, aspect=4.5)
    rgb = rgb * (1 + 0.07 * beds)[..., None]
    rgb = mix(rgb, col((226, 170, 124)), smooth(0.35, 0.8, band(503, 120, 12)) * 0.3)
    rgb = speckle(rgb, 504, (112, 60, 46), density=0.03, size=1.0, alpha=0.45)
    rgb = speckle(rgb, 505, (236, 190, 150), density=0.02, size=0.8, alpha=0.45)
    rgb = watercolour(rgb, 506)
    ink = Ink()
    pebbles(ink, rng, 34, 2.0, 4.6, [(214, 178, 146), (178, 132, 104), (150, 104, 84)], min_dist=48)
    for (x, y) in scatter(rng, 22, 80):            # short bedding ticks
        ink.line(wobble_line(rng, x, y, 16 + 22 * rng.random(), (rng.random() - 0.5) * 0.25, wobble=1.6),
                 (104, 54, 40), 0.4, 0.8)
    return ink.over(rgb)


def sandstone():
    """Desert rock: banded strata in ochre, rust and cream, a few vertical joints."""
    rng = np.random.default_rng(601)
    yy = np.mgrid[0:S, 0:S][0].astype(np.float64)
    # Strata: a 1D stack of bands (periodic over the texture height), gently folded.
    bands = [(214, 160, 104), (196, 128, 84), (228, 188, 138), (178, 108, 74), (206, 148, 96),
             (236, 204, 160), (188, 120, 80), (220, 170, 116)]
    heights = np.array([30, 18, 26, 14, 36, 20, 24, 40], dtype=np.float64)
    reps = 2
    heights = heights / heights.sum() * (S / reps)
    bounds = np.cumsum(heights)
    fold = 11 * blobs(602, 150, 60) + 3.5 * blobs(603, 40, 20)
    y = (yy + fold) % (S / reps)
    idx = np.searchsorted(bounds, y, side="right") % len(bands)
    pal = np.array(bands, dtype=np.float64) / 255.0
    rgb = pal[idx]
    # Soften the band boundaries the way wet washes meet.
    rgb = np.stack([blur(rgb[..., c], (1.6, 0.6)) for c in range(3)], axis=-1)
    dist = np.min(np.abs(y[..., None] - bounds[None, None, :]), axis=-1)
    dist = np.minimum(dist, y)                               # the wrap boundary at y = 0
    line = (1 - smooth(0.4, 1.5, dist)) * smooth(-0.35, 0.25, blobs(604, 60, 8))
    rgb = rgb * (1 + 0.05 * fbm(605, 60, 3, aspect=5))[..., None]
    rgb = speckle(rgb, 606, (120, 70, 48), density=0.03, size=0.8, alpha=0.4)
    rgb = watercolour(rgb, 607, tide=0.05)
    rgb = mix(rgb, col((110, 62, 42)), line * 0.5)
    ink = Ink()
    for (x, y0) in scatter(rng, 20, 84):           # joints
        ink.line(wobble_line(rng, x, y0, 22 + 40 * rng.random(), math.pi / 2 + (rng.random() - 0.5) * 0.3, wobble=2.2),
                 SEPIA, 0.45, 0.9)
    return ink.over(rgb)


# ---- tundra --------------------------------------------------------------------------

def snow():
    """Tundra sand: packed snow, blue in the hollows, drifted, a little sparkle."""
    rgb = pigment((238, 243, 248), 700, light=(250, 252, 254), dark=(206, 220, 236), hue=(226, 236, 246))
    drift = fbm(701, 130, 3, aspect=3.2)
    rgb = mix(rgb, col((190, 208, 230)), smooth(0.15, 0.85, -drift) * 0.45)
    # Wind crust: thin pale-blue wavy lines.
    yy = np.mgrid[0:S, 0:S][0].astype(np.float64)
    phase = (yy + 14 * blobs(702, 90, 30)) / (TILE * 0.9) * math.tau
    crust = smooth(0.93, 1.0, np.sin(phase)) * smooth(-0.2, 0.5, blobs(703, 70, 20))
    rgb = mix(rgb, col((168, 190, 218)), crust * 0.4)
    rgb = speckle(rgb, 704, (255, 255, 255), density=0.03, size=0.6, alpha=0.8)
    rgb = speckle(rgb, 705, (176, 196, 222), density=0.02, size=0.8, alpha=0.4)
    return watercolour(rgb, 706, blot=0.035, tide=0.03, grain=0.02, paper=0.012)


def frozen_earth():
    """Tundra dirt: cold grey-brown soil shot through with frost."""
    rng = np.random.default_rng(801)
    rgb = pigment((128, 116, 114), 800, light=(150, 138, 134), dark=(100, 92, 96), hue=(120, 118, 128))
    rgb = rgb * (1 - 0.06 * smooth(0.1, 0.8, band(802, 13))[..., None])
    # Frost: pale veins along a coarse crack network plus a hoar bloom.
    edge, _, _ = voronoi(803, 52, jitter=1.0)
    edge = warp(edge, 7 * blobs(804, 30), 7 * blobs(805, 30))
    vein = cracks(edge, 806, width=1.3, breaks=0.45, soft=1.6)
    rgb = mix(rgb, col((214, 228, 240)), vein * 0.6)
    bloom = smooth(0.3, 0.85, fbm(807, 70, 4)) * (0.5 + 0.5 * blobs(808, 3))
    rgb = mix(rgb, col((204, 218, 232)), np.clip(bloom, 0, 1) * 0.4)
    rgb = speckle(rgb, 809, (236, 244, 250), density=0.014, size=0.7, alpha=0.55)
    rgb = speckle(rgb, 810, (70, 62, 66), density=0.025, size=1.0, alpha=0.45)
    rgb = watercolour(rgb, 811)
    ink = Ink()
    pebbles(ink, rng, 30, 2.0, 4.4, [(150, 150, 156), (120, 120, 130), (176, 178, 186)], min_dist=52,
            outline=(50, 46, 56), outline_alpha=0.5)
    return ink.over(rgb)


def ice():
    """Tundra rock: glacier ice in angular facets, pale fracture lines, trapped air."""
    rgb = pigment((150, 196, 220), 900, light=(186, 222, 236), dark=(104, 156, 198), hue=(134, 190, 214))
    edge, ids, n = voronoi(901, 60, jitter=1.0, aspect=1.15)
    rgb = rgb * (1 + 0.16 * (np.random.default_rng(902).random(n)[ids] - 0.5))[..., None]
    # Each facet graded across itself, like a plane catching the light.
    yy, xx = np.mgrid[0:S, 0:S].astype(np.float64)
    ang = np.random.default_rng(903).random(n)[ids] * math.tau
    grade = np.sin((xx * np.cos(ang) + yy * np.sin(ang)) / 26.0 + ang * 7)
    rgb = rgb * (1 + 0.05 * grade)[..., None]
    deep = smooth(0.2, 0.9, fbm(904, 140, 3))
    rgb = mix(rgb, col((84, 132, 184)), deep * 0.3)
    line = 1 - smooth(0.3, 1.5, edge)
    glow = 1 - smooth(0.5, 5.0, edge)
    rgb = mix(rgb, col((222, 240, 248)), glow * 0.22)
    rgb = mix(rgb, col((240, 250, 255)), line * 0.75)
    # Hairline internal fractures.
    edge2, _, _ = voronoi(905, 120, jitter=1.0)
    edge2 = warp(edge2, 4 * blobs(906, 24), 4 * blobs(907, 24))
    rgb = mix(rgb, col((226, 242, 250)), cracks(edge2, 908, width=0.7, breaks=0.55, soft=0.7) * 0.5)
    rgb = speckle(rgb, 909, (236, 248, 255), density=0.025, size=0.9, alpha=0.7)      # bubbles
    return watercolour(rgb, 910, blot=0.05, tide=0.04, grain=0.018, paper=0.03)


# ---- wasteland -----------------------------------------------------------------------

def ash():
    """Wasteland sand: grey-beige dust and ash, charcoal flecks."""
    rng = np.random.default_rng(1001)
    rgb = pigment((170, 160, 150), 1000, light=(194, 186, 174), dark=(136, 128, 124), hue=(160, 150, 150))
    rgb = rgb * (1 + 0.05 * fbm(1002, 90, 4, aspect=2.5))[..., None]
    rgb = speckle(rgb, 1003, (62, 56, 56), density=0.05, size=0.9, alpha=0.55)
    rgb = speckle(rgb, 1004, (222, 216, 206), density=0.04, size=0.7, alpha=0.5)
    rgb = watercolour(rgb, 1005, grain=0.05)
    ink = Ink()
    for (x, y) in scatter(rng, 36, 50):            # cinders
        ink.poly(blob_outline(rng, x, y, 1.6 + 1.8 * rng.random(), 1.2 + rng.random(), rng.random() * 3, n=7),
                 color=(52, 46, 46), alpha=0.6)
    return ink.over(rgb)


def hardpan():
    """Wasteland dirt: sun-cracked dry earth, plates curling at the edges."""
    rgb = pigment((176, 146, 118), 1100, light=(198, 170, 138), dark=(146, 118, 98), hue=(170, 150, 128))
    edge, ids, n = voronoi(1101, 26, jitter=0.95)
    dx, dy = 3 * blobs(1102, 20), 3 * blobs(1103, 20)
    edge, ids = warp(edge, dx, dy), np.clip(warp(ids.astype(np.float64), dx, dy).round().astype(int), 0, n - 1)
    rgb = rgb * (1 + 0.10 * (np.random.default_rng(1104).random(n)[ids] - 0.5))[..., None]
    # Plate centres pale and dusty, darkening into the crack.
    rgb = mix(rgb, col((214, 190, 160)), smooth(3, 10, edge) * 0.22)
    rgb = rgb * (1 - 0.16 * (1 - smooth(0.5, 4.0, edge)))[..., None]
    rgb = speckle(rgb, 1105, (110, 84, 68), density=0.03, size=0.8, alpha=0.4)
    rgb = watercolour(rgb, 1106, tide=0.05)
    line = cracks(edge, 1107, width=1.5, breaks=0.08, soft=0.9)
    rgb = mix(rgb, col((62, 42, 32)), line * 0.78)
    return rgb


def basalt():
    """Wasteland rock: dark columnar basalt with rust staining."""
    rgb = pigment((92, 84, 90), 1200, light=(116, 106, 110), dark=(66, 60, 70), hue=(100, 84, 84))
    edge, ids, n = voronoi(1201, 40, jitter=0.6, aspect=3.2)
    dx = 4 * blobs(1202, 30, 90)
    edge, ids = warp(edge, dx, 0 * dx), np.clip(warp(ids.astype(np.float64), dx, 0 * dx).round().astype(int), 0, n - 1)
    rgb = rgb * (1 + 0.16 * (np.random.default_rng(1203).random(n)[ids] - 0.5))[..., None]
    rgb = rgb * (1 + 0.05 * blobs(1204, 6, 44))[..., None]                 # vertical streaking
    rust = smooth(0.25, 0.8, fbm(1205, 100, 4)) * (0.5 + 0.5 * blobs(1206, 5, 30))
    rgb = mix(rgb, col((150, 84, 56)), np.clip(rust, 0, 1) * 0.5)
    rgb = speckle(rgb, 1207, (150, 144, 150), density=0.025, size=0.7, alpha=0.4)
    rgb = watercolour(rgb, 1208)
    line = cracks(edge, 1209, width=1.4, breaks=0.12)
    # Softened interior joints preserve columnar basalt character without mimicking active damage.
    rgb = mix(rgb, col((30, 24, 28)), line * 0.40)
    rgb = mix(rgb, col((134, 124, 128)), (1 - smooth(1.2, 3.2, np.roll(edge, 2, 1))) * (1 - line) * 0.12)
    return rgb


# ---- liquids -------------------------------------------------------------------------
# Body textures only: tileable, meant to be drawn with the renderer's own alpha, fill
# height and scrolling. Both read fine scrolled slowly in world space.

def water():
    """Water body: clear blue, a soft net of caustic light, long horizontal glints."""
    rgb = pigment((70, 138, 196), 1300, light=(104, 176, 220), dark=(44, 100, 168), hue=(64, 150, 190))
    edge, _, _ = voronoi(1301, 58, jitter=1.0, aspect=0.6)
    edge = warp(edge, 14 * blobs(1302, 50), 9 * blobs(1303, 50))
    caustic = blur(1 - smooth(0.2, 7.0, edge), 1.6) * smooth(-0.3, 0.6, blobs(1304, 70))
    rgb = mix(rgb, col((168, 220, 242)), caustic * 0.42)
    glint = smooth(0.55, 0.95, band(1305, 70, 5)) * smooth(-0.2, 0.6, blobs(1306, 90))
    rgb = mix(rgb, col((214, 240, 250)), glint * 0.45)
    rgb = mix(rgb, col((36, 84, 150)), smooth(0.2, 0.9, fbm(1307, 160, 3, aspect=2.5)) * 0.25)
    return watercolour(rgb, 1308, blot=0.04, tide=0.03, grain=0.012, paper=0.02)


def lava():
    """Lava body: molten swirl on a heat ramp, with rafts of dark cooling crust."""
    heat = fbm(1400, 110, 4)
    heat = warp(heat, 26 * blobs(1401, 90), 18 * blobs(1402, 90))
    heat = np.clip(0.5 + 0.62 * heat + 0.1 * blobs(1403, 14, 40), 0, 1)
    ramp = np.array([(96, 26, 18), (176, 44, 20), (232, 96, 24), (250, 160, 44), (255, 222, 120)],
                    dtype=np.float64) / 255.0
    pos = heat * (len(ramp) - 1)
    i0 = np.clip(pos.astype(int), 0, len(ramp) - 2)
    rgb = mix(ramp[i0], ramp[i0 + 1], pos - i0)
    # Crust: plates in the coolest regions, glowing seams between them.
    edge, ids, n = voronoi(1404, 30, jitter=1.0)
    edge = warp(edge, 5 * blobs(1405, 26), 5 * blobs(1406, 26))
    cool = smooth(0.52, 0.30, heat)
    plate = cool * smooth(1.0, 3.2, edge)
    rgb = mix(rgb, col((58, 26, 24)), plate * 0.88)
    rgb = mix(rgb, col((255, 236, 160)), smooth(0.8, 1.0, heat) * 0.5)
    return watercolour(rgb, 1407, blot=0.03, tide=0.0, grain=0.015, paper=0.0)


# ---- wood ----------------------------------------------------------------------------

def wood():
    """Tree trunk: bark in vertical ridges, dark fissures, the odd knot."""
    rng = np.random.default_rng(1501)
    rgb = pigment((124, 90, 62), 1500, light=(150, 114, 80), dark=(94, 66, 48), hue=(116, 92, 70))
    ridge = band(1502, 9, 70, width=0.6)
    rgb = rgb * (1 + 0.13 * ridge)[..., None]
    rgb = rgb * (1 + 0.05 * blobs(1503, 3, 26))[..., None]
    # Fissures: the crests of a wandering vertical wave, each running a while then
    # closing, so they read as furrows in bark and not as a crack network.
    xx = np.mgrid[0:S, 0:S][1].astype(np.float64)
    phase = (xx + 7 * blobs(1504, 16, 110) + 2.5 * blobs(1505, 6, 40)) / (S / 44) * math.tau
    fissure = smooth(0.90, 0.985, np.sin(phase)) * smooth(-0.25, 0.25, blobs(1506, 7, 70))
    rgb = watercolour(rgb, 1507)
    rgb = mix(rgb, col((48, 32, 26)), fissure * 0.7)
    ink = Ink()
    for (x, y) in scatter(rng, 9, 130):            # knots
        r = 4 + 3 * rng.random()
        ink.poly(blob_outline(rng, x, y, r, r * 1.5, lumps=0.12), color=(86, 58, 42), alpha=0.8,
                 outline=SEPIA, outline_alpha=0.7, width=1.0)
        ink.poly(blob_outline(rng, x, y, r * 0.45, r * 0.7, lumps=0.1, n=9), color=(58, 38, 30), alpha=0.8)
    return ink.over(rgb)


def planks():
    """Sawn boards, two to a tile, staggered butt joints, a nail at each joint."""
    rng = np.random.default_rng(1601)
    BOARD = TILE // 2
    rows = S // BOARD
    yy, xx = np.mgrid[0:S, 0:S].astype(np.float64)
    row = (yy // BOARD).astype(int)
    shade = rng.random(rows)
    tone = rng.random(rows)
    base = mix(np.broadcast_to(col((186, 144, 96)), (S, S, 3)), col((160, 118, 78)), tone[row])
    rgb = base * (0.94 + 0.12 * shade[row])[..., None]
    # Grain: long horizontal streaks, shifted per board so boards don't share figure.
    grain = band(1602, 80, 2.6, width=0.7)
    off = (rng.random(rows) * S).astype(int)
    grain = np.stack([np.roll(grain[y], off[y // BOARD]) for y in range(S)])
    rgb = rgb * (1 + 0.07 * grain)[..., None]
    rgb = watercolour(rgb, 1603, tide=0.04)
    # Seams between boards: dark line, a light arris just under it.
    fy = yy % BOARD
    rgb = mix(rgb, col((70, 46, 32)), (1 - smooth(0.0, 1.3, fy)) * 0.8)
    rgb = mix(rgb, col((222, 190, 144)), (smooth(1.2, 1.8, fy) - smooth(2.2, 3.2, fy)) * 0.22)
    ink = Ink()
    for r in range(rows):
        x = rng.random() * 96
        while x < S:
            y0 = r * BOARD
            ink.line([(x, y0 + 1), (x + (rng.random() - 0.5), y0 + BOARD)], (70, 46, 32), 0.75, 1.0)
            for dx in (-2.6, 2.6):
                ink.poly(blob_outline(rng, x + dx, y0 + BOARD * 0.5, 0.9, 0.9, n=6), color=(60, 44, 38), alpha=0.8)
            x += 70 + rng.random() * 90
    return ink.over(rgb)


def leaves():
    """Foreground canopy, RGBA: the player walks BEHIND leaves (z = +1), so the swatch is
    see-through by design. Watercolour clumps of overlapping leaf cells at partial
    opacity, airy sunlit openings between them (nearly clear), and crisp ink leaves on
    top that stay the most opaque thing in it, so the canopy still reads as in front."""
    rng = np.random.default_rng(1701)
    rgb = pigment((74, 112, 62), 1700, light=(96, 136, 72), dark=(48, 82, 52), hue=(66, 116, 78))
    edge, ids, n = voronoi(1702, 17, jitter=1.0)
    dx, dy = 3 * blobs(1703, 16), 3 * blobs(1704, 16)
    # Ids warp nearest-neighbour: interpolating them would invent a third cell along
    # every boundary, which shows as dotted lines once the openings go see-through.
    edge, ids = warp(edge, dx, dy), np.clip(warp(ids.astype(np.float64), dx, dy, order=0).round().astype(int), 0, n - 1)
    v = np.random.default_rng(1705).random(n)[ids]
    rgb = mix(rgb, col((120, 158, 78)), smooth(0.55, 1.0, v) * 0.6)
    rgb = mix(rgb, col((40, 72, 48)), smooth(0.35, 0.0, v) * 0.55)
    cell_line = 1 - smooth(0.3, 3.0, edge)

    # Clumps vs openings: a broad lobed field, warped so the holes are ragged, not round,
    # then decided per leaf cell so a clump's edge is scalloped by whole leaves instead
    # of a smooth blot. The quantile pins the open share of the swatch.
    field = fbm(1710, 76, 3, gain=0.5) + 0.35 * blobs(1711, 26)
    field = warp(field, 6 * blobs(1712, 22), 6 * blobs(1713, 22))
    per_cell = (np.bincount(ids.ravel(), field.ravel(), n) / np.maximum(np.bincount(ids.ravel(), None, n), 1))[ids]
    field = 0.75 * per_cell + 0.25 * field
    thr = np.quantile(field, 0.30)
    clump = blur(smooth(thr - 0.03, thr + 0.06, field), 0.9)  # 0 = opening, 1 = clump
    core = smooth(thr + 0.10, thr + 0.45, field)              # deep inside a clump
    rim = clump * (1 - smooth(thr + 0.02, thr + 0.16, field)) # the clump's outer leaves
    # Opacity: openings are a faint sunlit veil, clumps a translucent wash that thickens
    # toward their cores, along the cell lines, and on the outer leaves (the tide line
    # a wash leaves where it dried).
    a_open = 0.08 + 0.14 * smooth(-0.6, 0.6, blobs(1714, 26))
    a_clump = 0.54 + 0.10 * core + 0.05 * smooth(0.55, 1.0, v)
    alpha = a_open * (1 - clump) + a_clump * clump
    alpha = alpha + 0.12 * cell_line * clump + 0.08 * rim
    alpha = alpha * (1 + 0.04 * blobs(1715, 3))               # granulation in the pigment load
    # Leaf-cell lines belong to the clumps; an opening is a clean sunlit veil, and what
    # pigment there is runs light and warm.
    rgb = rgb * (1 - 0.30 * cell_line * clump)[..., None]
    rgb = watercolour(rgb, 1706, grain=0.03)
    sun = pigment((172, 198, 112), 1716, light=(196, 214, 140), dark=(150, 182, 98), wl=60)
    rgb = mix(rgb, sun, 1 - clump)
    # Outer leaves pool darker, as a wet wash does where it collects.
    rgb = mix(rgb, col((40, 70, 46)), rim * 0.30)
    rgba = np.concatenate([rgb, np.clip(alpha, 0, 1)[..., None]], axis=-1)

    # Ink leaves: crisp and the most opaque marks in the swatch; they cluster on the
    # clumps and only a few stray into the openings.
    ink = Ink()
    for (x, y) in scatter(rng, 420, 14):
        c_here = clump[int(y) % S, int(x) % S]
        if rng.random() > 0.12 + 0.88 * c_here:
            continue
        c = [(132, 170, 84), (104, 148, 76), (150, 180, 96), (84, 128, 70)][int(rng.integers(4))]
        ang = rng.random() * math.tau
        L, Wd = 6 + 3.5 * rng.random(), 2.4 + 1.2 * rng.random()
        pts = []
        for i in range(12):                        # a pointed leaf
            t = i / 12 * math.tau
            px, py = L * math.cos(t), Wd * math.sin(t) * (1 - 0.45 * abs(math.cos(t)))
            pts.append((x + px * math.cos(ang) - py * math.sin(ang), y + px * math.sin(ang) + py * math.cos(ang)))
        ink.poly(pts, color=c, alpha=0.84, outline=(34, 54, 36), outline_alpha=0.85, width=0.7)
        ink.line([(x - L * 0.7 * math.cos(ang), y - L * 0.7 * math.sin(ang)),
                  (x + L * 0.7 * math.cos(ang), y + L * 0.7 * math.sin(ang))], (40, 66, 40), 0.6, 0.5)
    return ink.over_rgba(rgba)


# ---- built and found stone -----------------------------------------------------------

def _stones(seed, cell, palette, mortar, gap, base):
    """Rounded stones packed in a bed: shared by cobblestone and gravel."""
    edge, ids, n = voronoi(seed, cell, jitter=0.95)
    dx, dy = 0.12 * cell * blobs(seed + 1, cell), 0.12 * cell * blobs(seed + 2, cell)
    edge, ids = warp(edge, dx, dy), np.clip(warp(ids.astype(np.float64), dx, dy).round().astype(int), 0, n - 1)
    rng = np.random.default_rng(seed + 3)
    pal = np.array(palette, dtype=np.float64) / 255.0
    rgb = pal[rng.integers(len(pal), size=n)][ids]
    rgb = rgb * (0.92 + 0.16 * rng.random(n)[ids])[..., None]
    # Rounded: light on the upper left, shade on the lower right, from the edge field.
    soft = blur(np.minimum(edge, cell * 0.4), 1.2)
    slope = np.roll(np.roll(soft, 2, 0), 2, 1) - np.roll(np.roll(soft, -2, 0), -2, 1)
    rgb = rgb * (1 - 0.05 * np.clip(slope, -2.5, 2.5))[..., None]
    rgb = rgb * (0.86 + 0.14 * smooth(gap, gap + cell * 0.22, edge))[..., None]
    rgb = watercolour(rgb, seed + 4)
    bed = 1 - smooth(gap * 0.55, gap, edge)
    rgb = mix(rgb, col(mortar), bed * 0.9)
    line = (1 - smooth(gap * 0.9, gap + 0.9, edge)) * (1 - bed)
    return mix(rgb, col(SEPIA), line * 0.45) * base


def cobblestone():
    """Cobble: fist-sized grey stones in a dark bed. (What lava and water leave behind.)"""
    return _stones(1800, 21, [(142, 138, 132), (120, 118, 116), (160, 152, 140), (128, 122, 112)],
                   (58, 52, 50), 2.2, 1.0)


def gravel():
    """Gravel: loose small stones, mixed grey and tan."""
    return _stones(1900, 9.5, [(150, 144, 136), (124, 120, 116), (170, 156, 134), (138, 124, 106), (104, 100, 100)],
                   (70, 62, 56), 1.1, 1.0)


def brick():
    """Fired brick, two courses to a tile, running bond, pale mortar."""
    rng = np.random.default_rng(2001)
    COURSE, LEN = TILE // 2, TILE
    rows, cols = S // COURSE, S // LEN
    yy, xx = np.mgrid[0:S, 0:S].astype(np.float64)
    row = (yy // COURSE).astype(int)
    xs = (xx + (row % 2) * (LEN / 2)) % S
    colm = (xs // LEN).astype(int)
    pal = np.array([(168, 84, 62), (150, 72, 56), (184, 100, 70), (140, 78, 66), (172, 94, 78)], dtype=np.float64) / 255.0
    rgb = pal[rng.integers(len(pal), size=(rows, cols))[row, colm]]
    rgb = rgb * (0.93 + 0.14 * rng.random((rows, cols))[row, colm])[..., None]
    rgb = rgb * (1 + 0.05 * blobs(2002, 4))[..., None]
    rgb = speckle(rgb, 2003, (92, 44, 36), density=0.03, size=0.9, alpha=0.4)
    rgb = watercolour(rgb, 2004)
    fy, fx = yy % COURSE, xs % LEN
    d = np.minimum(np.minimum(fy, COURSE - fy), np.minimum(fx, LEN - fx))
    wob = 1.25 + 0.35 * blobs(2005, 12)
    mortar = 1 - smooth(wob * 0.7, wob + 0.5, d)
    rgb = mix(rgb, col((198, 188, 170)), mortar * 0.92)
    return mix(rgb, col(SEPIA), (smooth(wob, wob + 0.4, d) - smooth(wob + 0.9, wob + 1.6, d)) * 0.3)


def obsidian():
    """Obsidian: near-black violet glass, conchoidal sheen. (Water on a lava source.)"""
    rgb = pigment((42, 34, 54), 2100, light=(64, 52, 82), dark=(24, 20, 32), hue=(48, 36, 66))
    edge, ids, n = voronoi(2101, 50, jitter=1.0)
    rgb = rgb * (1 + 0.22 * (np.random.default_rng(2102).random(n)[ids] - 0.5))[..., None]
    yy, xx = np.mgrid[0:S, 0:S].astype(np.float64)
    ang = np.random.default_rng(2103).random(n)[ids] * math.tau
    ripple = np.sin((xx * np.cos(ang) + yy * np.sin(ang)) / 2.6 + 6 * blobs(2104, 30))
    sheen = smooth(0.82, 1.0, ripple) * smooth(1.5, 9.0, edge) * (0.4 + 0.6 * smooth(-0.3, 0.6, blobs(2105, 40)))
    rgb = mix(rgb, col((150, 132, 190)), sheen * 0.4)
    rgb = mix(rgb, col((196, 184, 226)), (1 - smooth(0.3, 1.3, edge)) * 0.5)
    rgb = speckle(rgb, 2106, (220, 210, 240), density=0.008, size=0.7, alpha=0.7)
    return watercolour(rgb, 2107, blot=0.05, tide=0.03, grain=0.02)


def magma():
    """Magma rock: basalt-dark plates with live orange seams. A hazard block."""
    rgb = pigment((70, 54, 56), 2200, light=(92, 72, 70), dark=(46, 38, 44), hue=(84, 54, 50))
    edge, ids, n = voronoi(2201, 30, jitter=1.0)
    dx, dy = 4 * blobs(2202, 22), 4 * blobs(2203, 22)
    edge, ids = warp(edge, dx, dy), np.clip(warp(ids.astype(np.float64), dx, dy).round().astype(int), 0, n - 1)
    rgb = rgb * (1 + 0.16 * (np.random.default_rng(2204).random(n)[ids] - 0.5))[..., None]
    rgb = watercolour(rgb, 2205)
    live = 0.35 + 0.65 * smooth(-0.5, 0.4, blobs(2206, 60))
    rgb = mix(rgb, col((196, 60, 24)), (1 - smooth(1.0, 6.5, edge)) * live * 0.6)
    rgb = mix(rgb, col((250, 150, 40)), (1 - smooth(0.6, 2.6, edge)) * live * 0.95)
    rgb = mix(rgb, col((255, 232, 150)), (1 - smooth(0.2, 1.1, edge)) * live * 0.9)
    return rgb


def mud():
    """Mud: wet dark earth, smooth, with a slick sheen."""
    rgb = pigment((98, 76, 58), 2300, light=(120, 96, 74), dark=(70, 54, 44), hue=(92, 80, 60))
    rgb = rgb * (1 + 0.06 * fbm(2301, 50, 3, aspect=2.0))[..., None]
    sheen = smooth(0.5, 0.95, band(2302, 34, 9)) * smooth(-0.1, 0.6, blobs(2303, 70))
    rgb = mix(rgb, col((178, 164, 146)), sheen * 0.32)
    puddle = smooth(0.45, 0.8, fbm(2304, 80, 3))
    rgb = mix(rgb, col((60, 48, 42)), puddle * 0.45)
    rgb = speckle(rgb, 2305, (50, 38, 32), density=0.02, size=1.0, alpha=0.4)
    return watercolour(rgb, 2306, tide=0.09, grain=0.02)


def ore():
    """Ore: grey rock seamed with gold. The reason to dig."""
    rng = np.random.default_rng(2401)
    rgb = pigment((122, 116, 112), 2400, light=(146, 140, 132), dark=(96, 92, 94), hue=(128, 112, 104))
    edge, _, _ = voronoi(2402, 80, jitter=0.9)
    edge = warp(edge, 6 * blobs(2403, 40), 6 * blobs(2404, 40))
    rgb = speckle(rgb, 2405, (70, 66, 66), density=0.025, alpha=0.4)
    rgb = watercolour(rgb, 2406)
    rgb = mix(rgb, col(SEPIA), cracks(edge, 2407, width=1.2, breaks=0.4) * 0.5)
    ink = Ink()
    for (x, y) in scatter(rng, 30, 62):            # a cluster of nuggets per site
        for _ in range(int(rng.integers(3, 7))):
            ox, oy = (rng.random() - 0.5) * 20, (rng.random() - 0.5) * 20
            r = 1.6 + 2.6 * rng.random()
            pts = [(x + ox + r * (0.7 + 0.5 * rng.random()) * math.cos(t), y + oy + r * (0.7 + 0.5 * rng.random()) * math.sin(t))
                   for t in np.linspace(0, math.tau, 6, endpoint=False) + rng.random()]
            ink.poly(pts, color=[(232, 184, 64), (250, 212, 96), (206, 150, 48)][int(rng.integers(3))], alpha=0.95,
                     outline=(96, 62, 24), outline_alpha=0.75, width=0.8)
            ink.poly([(x + ox - r * 0.3, y + oy - r * 0.4), (x + ox + r * 0.1, y + oy - r * 0.5), (x + ox - r * 0.2, y + oy)],
                     color=(255, 244, 190), alpha=0.7)
    return ink.over(rgb)


MATERIALS = {
    "water": water, "lava": lava,
    "wood": wood, "planks": planks, "leaves": leaves,
    "cobblestone": cobblestone, "gravel": gravel, "brick": brick,
    "obsidian": obsidian, "magma": magma, "mud": mud, "ore": ore,
    "loam": loam, "moss_stone": moss_stone, "silt": silt,
    "dune_sand": dune_sand, "red_clay": red_clay, "sandstone": sandstone,
    "snow": snow, "frozen_earth": frozen_earth, "ice": ice,
    "ash": ash, "hardpan": hardpan, "basalt": basalt,
}


def main():
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Assets", "Tiles")
    os.makedirs(out, exist_ok=True)
    names = sys.argv[1:] or list(MATERIALS)
    for name in names:
        img = finish(MATERIALS[name]())
        path = os.path.normpath(os.path.join(out, name + ".png"))
        img.save(path, optimize=True)
        print(f"{name:14s} {os.path.getsize(path) // 1024:5d} KB")


if __name__ == "__main__":
    main()
