#!/usr/bin/env python3
"""Generate the directional force-burst VFX sprite sheets for BurstAction.

Composes both visual styles in Aseprite JSON array format (matching Drawing/SpriteSheet.cs)
by reusing the existing hand-drawn clip elements already shipped in Assets/AnimationEffects/cs_*.png:
  - cs_burst_wave.png / .json : Hand-drawn white clipsheet style (VfxRenderStyle.Clipsheet)
  - fx_burst_wave.png / .json : Two-tone cel style #FFFFFF + #B8CDE0 (VfxRenderStyle.Sprites)

Geometry is calibrated directly to BurstAction's hitbox envelope (pivot at NearCenter = body + 12*aim):
  - Near box (frames 1-2): X in [-12, +12], Y in [-12, +12] world px
  - 5-segment fan (frames 3-10): radiates across +/-25.2 deg, eased-out r = 13.8 -> 30.0 world px
    (box half-size 12 px -> leading edge reaches +42 world px, lateral +/-24.8 world px at charge=0;
     BurstAction.Telegraph scales up to 1.43x at full charge to match EndDist * MaxChargeReach).
  - 1f lead-in + 2f near detonation + 8f fan expansion + 3f shattering wisps = 14 frames (233 ms).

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
# Alpha-mask compositing (same engine as scripts/build-clipsheet-vfx.py)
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

        ifx = 1.0 / fx
        ify = 1.0 / fy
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
                        out_a = int(val + dst_a * (1.0 - val / 255.0) + 0.5)
                        da[drow + dx] = 255 if out_a > 255 else out_a
                u += du_dx
                v += dv_dx

    def clear_circle(self, cx, cy, r_inner, r_outer):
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

    def dilate(self, radius=2):
        """Return a mildly dilated mask (used to form the cel-shaded wake behind the hot core)."""
        w, h, src = self.w, self.h, self.a
        out = bytearray(w * h)
        r2 = radius * radius
        offsets = [
            (dx, dy)
            for dy in range(-radius, radius + 1)
            for dx in range(-radius, radius + 1)
            if dx * dx + dy * dy <= r2
        ]
        for y in range(h):
            row = y * w
            for x in range(w):
                best = src[row + x]
                if best == 255:
                    out[row + x] = 255
                    continue
                for dx, dy in offsets:
                    nx, ny = x + dx, y + dy
                    if 0 <= nx < w and 0 <= ny < h:
                        v = src[ny * w + nx]
                        if v > best:
                            best = v
                out[row + x] = best
        return Mask(w, h, out)


# ---------------------------------------------------------------------------
# Extract the existing hand-drawn clipsheet primitives from Assets/AnimationEffects/cs_*.png
# ---------------------------------------------------------------------------

def extract_frame_mask(effects_dir, sheet_name, frame_index):
    jpath = os.path.join(effects_dir, f"{sheet_name}.json")
    doc = json.load(open(jpath))
    f = doc["frames"][frame_index]["frame"]
    ppath = os.path.join(effects_dir, doc["meta"]["image"])
    w, h, px = read_png(ppath)
    fx, fy, fw, fh = f["x"], f["y"], f["w"], f["h"]
    alpha = bytearray(fw * fh)
    for y in range(fh):
        srow = (fy + y) * w * 4
        drow = y * fw
        for x in range(fw):
            alpha[drow + x] = px[srow + (fx + x) * 4 + 3]
    return Mask(fw, fh, alpha)


def load_existing_clips(effects_dir):
    """Pull untouched single-primitive frames from the shipped cs_*.png sheets."""
    return {
        "c_arc_1":   extract_frame_mask(effects_dir, "cs_slash_crescent", 1),
        "c_arc_2":   extract_frame_mask(effects_dir, "cs_slash_crescent", 2),
        "u_arc_1":   extract_frame_mask(effects_dir, "cs_down_air_slash", 3),
        "spray_0":   extract_frame_mask(effects_dir, "cs_body_hit", 0),
        "spray_1":   extract_frame_mask(effects_dir, "cs_body_hit", 1),
        "line_0":    extract_frame_mask(effects_dir, "cs_back_kick", 0),
        "line_1":    extract_frame_mask(effects_dir, "cs_back_kick", 1),
        "line_2":    extract_frame_mask(effects_dir, "cs_back_kick", 2),
        "flow_1":    extract_frame_mask(effects_dir, "cs_stab_streak", 1),
        "flow_3":    extract_frame_mask(effects_dir, "cs_stab_streak", 3),
        "star_thin": extract_frame_mask(effects_dir, "cs_parry", 0),
        "star_bold": extract_frame_mask(effects_dir, "cs_clank_blunt", 0),
    }


def fit_scale(mask, target_w=None, target_h=None):
    if target_w is not None and target_h is not None:
        return target_w / mask.w, target_h / mask.h
    if target_w is not None:
        s = target_w / mask.w
        return s, s
    s = target_h / mask.h
    return s, s


# ---------------------------------------------------------------------------
# Compose the 7-frame directional force-burst animation (hot layer + wake layer)
# Working resolution: PPU = 4.0 -> PixelSize = 0.25 world px / art px
# Canvas: 288 x 264 art px (72 x 66 world px), pivot at (64, 132) = NearCenter
# ---------------------------------------------------------------------------

PPU = 4.0
W, H = 288, 264
PX, PY = 64, 132
DURS_MS = [17, 33, 33, 33, 34, 33, 50]  # 233 ms = 14f (1f lead + 2f near + 8f fan + 3f wisps)


def build_burst_layers(c):
    """Returns list of (hot_mask, wake_mask) per frame.

    Composes a symmetric explosive directional shove wave (distinct from asymmetric
    sword crescents): both upper and lower shock-wings expand out from NearCenter
    along +X across +/-38 deg, backed by radial force spikes and streaming wind shreds.
    - Clipsheet style (cs_burst_wave) renders crisp white ink (hot over soft silver wake).
    - Cel style (fx_burst_wave) renders #FFFFFF hot over #B8CDE0 trailing cel wake.
    """
    layers = []

    def add_shock_dome(dst, clip, cx, cy, tw, th, rot=-26.0, opacity=1.0):
        """Place a single forward-bowing shockwave dome centered cleanly along +X."""
        sx, sy = fit_scale(clip, target_w=tw, target_h=th)
        dst.composite(clip, cx, cy, sx=sx, sy=sy, rot_deg=rot, opacity=opacity)

    # ------------------------------------------------------------------
    # F0 (1f lead-in before hitbox opens): tight compressed pressure core + coiled brace wall
    # ------------------------------------------------------------------
    hot = Mask(W, H)
    wake = Mask(W, H)
    sx, sy = fit_scale(c["star_bold"], target_w=54, target_h=72)
    hot.composite(c["star_bold"], PX + 4, PY, sx=sx, sy=sy, rot_deg=0)
    add_shock_dome(wake, c["u_arc_1"], PX + 8, PY, tw=66, th=82, rot=-46, opacity=0.84)
    add_shock_dome(hot, c["u_arc_1"], PX + 14, PY, tw=56, th=72, rot=-46, opacity=0.92)
    layers.append((hot, wake))

    # ------------------------------------------------------------------
    # F1 (2f point-blank near detonation): explosive core flash hugging the near box
    #    ([-12..+12, +/-12] world px -> [PX-48..PX+48, PY-48..PY+48]) + tight forward spray
    # ------------------------------------------------------------------
    hot = Mask(W, H)
    wake = Mask(W, H)
    # Bold central detonation star
    sx, sy = fit_scale(c["star_bold"], target_w=82, target_h=108)
    hot.composite(c["star_bold"], PX + 2, PY, sx=sx, sy=sy, rot_deg=0)
    sx, sy = fit_scale(c["star_thin"], target_w=104, target_h=126)
    wake.composite(c["star_thin"], PX, PY, sx=sx, sy=sy, rot_deg=0, opacity=0.88)
    # Thick leading shock dome surging across the near box front (+10..+24 world px)
    add_shock_dome(wake, c["u_arc_1"], PX + 28, PY, tw=112, th=128, rot=-44, opacity=0.92)
    add_shock_dome(hot, c["u_arc_1"], PX + 38, PY, tw=100, th=116, rot=-44, opacity=1.0)
    # Forward blast spray punching out of the core
    sx, sy = fit_scale(c["spray_0"], target_w=80, target_h=130)
    hot.composite(c["spray_0"], PX + 10, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5), opacity=0.95)
    layers.append((hot, wake))

    # ------------------------------------------------------------------
    # F2 (fan launch, eased r ~ 18 px, outer edge ~ 30 world px = PX + 120):
    #    Heavy curved shock-dome blasting forward + wide spray_1 fan + center thrust lance
    # ------------------------------------------------------------------
    hot = Mask(W, H)
    wake = Mask(W, H)
    # Trailing cel wake behind the curved shock wall
    add_shock_dome(wake, c["u_arc_1"], PX + 54, PY, tw=144, th=164, rot=-44, opacity=0.94)
    sx, sy = fit_scale(c["spray_1"], target_w=142, target_h=180)
    wake.composite(c["spray_1"], PX, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5), opacity=0.88)
    # Crisp bright leading shock dome (outer edge right at PX + 128 = +32 world px)
    add_shock_dome(hot, c["u_arc_1"], PX + 68, PY, tw=132, th=152, rot=-44, opacity=1.0)
    # Forward force needles blasting through the front
    sx, sy = fit_scale(c["spray_1"], target_w=140, target_h=170)
    hot.composite(c["spray_1"], PX + 12, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5), opacity=0.95)
    # Central shove impulse jet
    sx, sy = fit_scale(c["line_2"], target_w=134, target_h=34)
    hot.composite(c["line_2"], PX + 6, PY, sx=sx, sy=sy, anchor=(0.0, 0.5), opacity=0.92)
    # Residual compact core flash
    sx, sy = fit_scale(c["star_bold"], target_w=46, target_h=68)
    hot.composite(c["star_bold"], PX + 6, PY, sx=sx, sy=sy, rot_deg=0, opacity=0.80)
    layers.append((hot, wake))

    # ------------------------------------------------------------------
    # F3 (mid-fan expansion, eased r ~ 24 px, outer edge ~ 36 world px = PX + 144):
    #    Wide booming shockwave fan + nested inner pressure ripple + detached blast spikes
    # ------------------------------------------------------------------
    hot = Mask(W, H)
    wake = Mask(W, H)
    # Inner trailing pressure arc echo
    add_shock_dome(wake, c["u_arc_1"], PX + 44, PY, tw=110, th=126, rot=-44, opacity=0.72)
    # Bold trailing wake behind outer shock wall
    add_shock_dome(wake, c["u_arc_1"], PX + 76, PY, tw=166, th=186, rot=-44, opacity=0.94)
    # Main crisp leading shock dome (outer edge ~ PX + 158 = +39.5 world px)
    add_shock_dome(hot, c["u_arc_1"], PX + 90, PY, tw=154, th=176, rot=-44, opacity=1.0)
    # Detached high-velocity spray_1 spikes punching out past the wall
    sp = Mask(W, H)
    sx, sy = fit_scale(c["spray_1"], target_w=166, target_h=208)
    sp.composite(c["spray_1"], PX + 16, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5), opacity=0.95)
    sp.clear_circle(PX + 8, PY, 56, 90)
    hot.composite(sp, W * 0.5, H * 0.5)
    # Center force streak
    sx, sy = fit_scale(c["line_1"], target_w=122, target_h=18)
    hot.composite(c["line_1"], PX + 46, PY, sx=sx, sy=sy, anchor=(0.0, 0.5), opacity=0.86)
    layers.append((hot, wake))

    # ------------------------------------------------------------------
    # F4 (max reach deceleration, eased r ~ 29 px, outer edge ~ 41 world px = PX + 164):
    #    Leading rim peels free at max reach, rear sheared off + flying spike tips
    # ------------------------------------------------------------------
    hot = Mask(W, H)
    wake = Mask(W, H)
    # Sheared outer wake rim
    add_shock_dome(wake, c["u_arc_1"], PX + 94, PY, tw=170, th=194, rot=-44, opacity=0.88)
    wake.clear_halfplane(PX + 104, PY, 1.0, 0.0, feather=28.0)
    # Crisp leading shock edge peeling off at PX + 168 (+42 world px)
    add_shock_dome(hot, c["u_arc_1"], PX + 104, PY, tw=158, th=184, rot=-44, opacity=0.92)
    hot.clear_halfplane(PX + 116, PY, 1.0, 0.0, feather=26.0)
    # Detached outer blast tips rocketing past the rim
    sp = Mask(W, H)
    sx, sy = fit_scale(c["spray_1"], target_w=180, target_h=224)
    sp.composite(c["spray_1"], PX + 22, PY, sx=sx, sy=sy, flip_x=True, anchor=(1.0, 0.5), opacity=0.90)
    sp.clear_circle(PX + 14, PY, 86, 122)
    hot.composite(sp, W * 0.5, H * 0.5)
    # Upper & lower shearing wind shreds
    sx, sy = fit_scale(c["flow_3"], target_w=96, target_h=34)
    wake.composite(c["flow_3"], PX + 130, PY - 66, sx=sx, sy=sy, rot_deg=-26, opacity=0.78)
    wake.composite(c["flow_3"], PX + 130, PY + 66, sx=sx, sy=sy, rot_deg=26, flip_y=True, opacity=0.78)
    layers.append((hot, wake))

    # ------------------------------------------------------------------
    # F5 (post-active shatter): thin broken rim + streaming wind shreds
    # ------------------------------------------------------------------
    hot = Mask(W, H)
    wake = Mask(W, H)
    add_shock_dome(wake, c["u_arc_1"], PX + 110, PY, tw=160, th=186, rot=-44, opacity=0.74)
    wake.clear_halfplane(PX + 134, PY, 1.0, 0.0, feather=22.0)
    sx, sy = fit_scale(c["flow_3"], target_w=112, target_h=40)
    hot.composite(c["flow_3"], PX + 150, PY - 56, sx=sx, sy=sy, rot_deg=-22, opacity=0.84)
    hot.composite(c["flow_3"], PX + 156, PY, sx=sx * 0.92, sy=sy * 0.85, rot_deg=0, opacity=0.80)
    hot.composite(c["flow_3"], PX + 150, PY + 56, sx=sx, sy=sy, rot_deg=22, flip_y=True, opacity=0.84)
    layers.append((hot, wake))

    # ------------------------------------------------------------------
    # F6 (final dissipation): light fading wisps drifting off the forward rim
    # ------------------------------------------------------------------
    hot = Mask(W, H)
    wake = Mask(W, H)
    sx, sy = fit_scale(c["flow_3"], target_w=108, target_h=34)
    wake.composite(c["flow_3"], PX + 164, PY - 62, sx=sx, sy=sy, rot_deg=-24, opacity=0.68)
    wake.composite(c["flow_3"], PX + 172, PY, sx=sx * 0.85, sy=sy * 0.80, rot_deg=0, opacity=0.62)
    wake.composite(c["flow_3"], PX + 164, PY + 62, sx=sx, sy=sy, rot_deg=24, flip_y=True, opacity=0.68)
    hot.composite(c["flow_3"], PX + 170, PY - 52, sx=sx * 0.72, sy=sy * 0.72, rot_deg=-22, opacity=0.52)
    hot.composite(c["flow_3"], PX + 170, PY + 52, sx=sx * 0.72, sy=sy * 0.72, rot_deg=22, flip_y=True, opacity=0.52)
    layers.append((hot, wake))

    return layers


def compose_rgba_frame(hot, wake, style):
    """Turn (hot, wake) masks into straight-alpha RGBA matching cs_* or fx_* style."""
    rgba = bytearray(W * H * 4)
    if style == "cs":
        # Hand-drawn clipsheet: pure white ink (#FFFFFF) with soft silver-white wake
        w_col = (224, 230, 238)
        h_col = (255, 255, 255)
        wake_alpha_scale = 0.78
        wake_dil = wake
    else:
        # Two-tone cel sprite sheet: #FFFFFF hot front over crisp #B8CDE0 cel-shaded wake
        w_col = (168, 198, 224)
        h_col = (255, 255, 255)
        wake_alpha_scale = 0.98
        # Dilate hot slightly into wake so every cel silhouette carries a clean #B8CDE0 rim
        wake_dil = wake.copy()
        hot_pad = hot.dilate(radius=3)
        for i in range(W * H):
            va = int(hot_pad.a[i] * 0.94)
            if va > wake_dil.a[i]:
                wake_dil.a[i] = va

    ha = hot.a
    wa = wake_dil.a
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


def export_burst_sheet(out_dir, sheet_name, layers, style):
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
            "app": "scripts/build-burst-vfx.py",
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


def render_preview(rows, out_path):
    """Dark-background contact sheet showing both cs_burst_wave and fx_burst_wave with hitbox guides."""
    cell_w, cell_h = 240, 220
    cols = max(len(frames) for _, frames in rows)
    gw = cols * cell_w
    gh = len(rows) * cell_h
    rgba = bytearray(gw * gh * 4)

    for y in range(gh):
        r_idx = y // cell_h
        bg = (22, 26, 34) if r_idx == 0 else (28, 32, 42)
        for x in range(gw):
            i = (y * gw + x) * 4
            if x % cell_w == 0 or y % cell_h == 0:
                rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3] = 54, 62, 78, 255
            else:
                rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3] = bg[0], bg[1], bg[2], 255

    scale = min((cell_w - 12) / W, (cell_h - 12) / H)
    dw, dh = int(W * scale), int(H * scale)
    pad_x, pad_y = (cell_w - dw) // 2, (cell_h - dh) // 2

    def draw_rect(x0, y0, x1, y1, col):
        ix0, iy0, ix1, iy1 = int(round(x0)), int(round(y0)), int(round(x1)), int(round(y1))
        for bx in range(ix0, ix1 + 1, 2):
            for by in (iy0, iy1):
                if 0 <= bx < gw and 0 <= by < gh:
                    gi = (by * gw + bx) * 4
                    rgba[gi], rgba[gi + 1], rgba[gi + 2] = col
        for by in range(iy0, iy1 + 1, 2):
            for bx in (ix0, ix1):
                if 0 <= bx < gw and 0 <= by < gh:
                    gi = (by * gw + bx) * 4
                    rgba[gi], rgba[gi + 1], rgba[gi + 2] = col

    # Expected fan radius r (world px from NearCenter) at each frame's center time (charge = 0)
    fan_r = [None, 0.0, 18.0, 24.0, 29.0, 30.0, None]
    fan_half = 0.07 * math.tau  # ~25.2 deg

    for r_idx, (_, frames) in enumerate(rows):
        for f_idx, buf in enumerate(frames):
            x0 = f_idx * cell_w + pad_x
            y0 = r_idx * cell_h + pad_y
            pcx = x0 + PX * scale
            pcy = y0 + PY * scale

            # Draw body circle at -12 world px behind NearCenter
            bcx = pcx - 12.0 * PPU * scale
            br = 12.0 * PPU * scale
            for k in range(36):
                a = k / 36.0 * math.tau
                gx = int(round(bcx + math.cos(a) * br))
                gy = int(round(pcy + math.sin(a) * br))
                if 0 <= gx < gw and 0 <= gy < gh:
                    gi = (gy * gw + gx) * 4
                    rgba[gi], rgba[gi + 1], rgba[gi + 2] = 90, 95, 110

            # Draw active hitbox boxes in green
            rr = fan_r[f_idx]
            hs = 12.0 * PPU * scale
            if rr == 0.0:
                draw_rect(pcx - hs, pcy - hs, pcx + hs, pcy + hs, (55, 175, 95))
            elif rr is not None:
                for seg in range(5):
                    ang = (2.0 * seg / 4.0 - 1.0) * fan_half
                    scx = pcx + math.cos(ang) * rr * PPU * scale
                    scy = pcy + math.sin(ang) * rr * PPU * scale
                    draw_rect(scx - hs, scy - hs, scx + hs, scy + hs, (55, 175, 95))

            # Blit frame
            for dy in range(dh):
                sy = min(H - 1, int(dy / scale))
                srow = sy * W * 4
                drow = (y0 + dy) * gw * 4
                for dx in range(dw):
                    sx = min(W - 1, int(dx / scale))
                    si = srow + sx * 4
                    a = buf[si + 3]
                    if a:
                        fa = a / 255.0
                        di = drow + (x0 + dx) * 4
                        rgba[di]     = int(rgba[di]     * (1.0 - fa) + buf[si]     * fa)
                        rgba[di + 1] = int(rgba[di + 1] * (1.0 - fa) + buf[si + 1] * fa)
                        rgba[di + 2] = int(rgba[di + 2] * (1.0 - fa) + buf[si + 2] * fa)

            # Red pivot crosshair
            ipc, ipy = int(round(pcx)), int(round(pcy))
            for k in range(-5, 6):
                if 0 <= ipc + k < gw and 0 <= ipy < gh:
                    gi = (ipy * gw + ipc + k) * 4
                    rgba[gi], rgba[gi + 1], rgba[gi + 2] = 255, 70, 70
                if 0 <= ipc < gw and 0 <= ipy + k < gh:
                    gi = ((ipy + k) * gw + ipc) * 4
                    rgba[gi], rgba[gi + 1], rgba[gi + 2] = 255, 70, 70

    write_png(out_path, gw, gh, rgba)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--out", default="Assets/AnimationEffects", help="Effects directory (reads cs_*.png, writes outputs)")
    ap.add_argument("--preview", default=None, help="Optional contact sheet preview PNG path")
    args = ap.parse_args()

    clips = load_existing_clips(args.out)
    layers = build_burst_layers(clips)

    cs_frames, cw, ch = export_burst_sheet(args.out, "cs_burst_wave", layers, "cs")
    print(f"Wrote cs_burst_wave: atlas={cw}x{ch} world={W/PPU:.1f}x{H/PPU:.1f} piv=({PX},{PY})")
    fx_frames, fw, fh = export_burst_sheet(args.out, "fx_burst_wave", layers, "fx")
    print(f"Wrote fx_burst_wave: atlas={fw}x{fh} world={W/PPU:.1f}x{H/PPU:.1f} piv=({PX},{PY})")

    if args.preview:
        render_preview([("cs", cs_frames), ("fx", fx_frames)], args.preview)
        print(f"Wrote preview: {args.preview}")


if __name__ == "__main__":
    main()
