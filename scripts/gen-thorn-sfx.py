#!/usr/bin/env python3
"""Synthesize thorn growth & crumbling SFX sources — no sample library involved.

    python3 scripts/gen-thorn-sfx.py                       # -> Audio/raw/thorn_grow/, Audio/raw/thorn_crumble/
    ./scripts/build-sfx.sh --in Audio/raw/thorn_grow --name thorn_grow --force
    ./scripts/build-sfx.sh --in Audio/raw/thorn_crumble --name thorn_crumble --force
    ./scripts/sync-sounds.sh

Two sounds, four round-robin variants each (Audio/raw is gitignored; this script is the
source of truth, the .ogg files in Assets/Sounds are the game-ready artifacts):

  thorn_grow     organic woody/fibrous thorny creep & prickly bramble sprout:
                 stick-slip woody creak impulses with subtle upward pitch drift,
                 fibrous bark/stem rustle bed, prickly barb-pop snaps, and a light
                 root-grip low-mid onset. Subtle and textural so a spreading patch
                 or rotting tower feels alive rather than noisy.

  thorn_crumble  dry brittle stone/earth flaking & crumbling under creeping roots:
                 brief root-tension creak into staggered dry fissure cracks, followed
                 by a granular cascade of tumbling stone/earth chips and a dusty
                 slough bed — deliberately light on sub-bass punch so it reads as
                 internal rot crumbling rather than a weapon TileBreak slam.

Everything is deterministic (seeded per variant) and pure Python stdlib.
Output is 44.1 kHz 16-bit mono WAV; build-sfx.sh handles LUFS normalization + Ogg.
"""
import math
import os
import random
import struct
import sys
import wave

SR = 44100


def buf(seconds):
    return [0.0] * int(SR * seconds)


def pink_noise(n, rng):
    """Voss/Kellet-style pink noise — warmer and more organic than white noise."""
    b0 = b1 = b2 = b3 = b4 = b5 = b6 = 0.0
    out = [0.0] * n
    for i in range(n):
        w = rng.uniform(-1.0, 1.0)
        b0 = 0.99886 * b0 + w * 0.0555179
        b1 = 0.99332 * b1 + w * 0.0750759
        b2 = 0.96900 * b2 + w * 0.1538520
        b3 = 0.86650 * b3 + w * 0.3104856
        b4 = 0.55000 * b4 + w * 0.5329522
        b5 = -0.7616 * b5 - w * 0.0168980
        out[i] = (b0 + b1 + b2 + b3 + b4 + b5 + b6 + w * 0.5362) * 0.16
        b6 = w * 0.115926
    return out


def white_noise(n, rng):
    return [rng.uniform(-1.0, 1.0) for _ in range(n)]


def biquad(x, b0, b1, b2, a0, a1, a2):
    ib0, ib1, ib2 = b0 / a0, b1 / a0, b2 / a0
    ia1, ia2 = a1 / a0, a2 / a0
    x1 = x2 = y1 = y2 = 0.0
    out = [0.0] * len(x)
    for i, v in enumerate(x):
        y = ib0 * v + ib1 * x1 + ib2 * x2 - ia1 * y1 - ia2 * y2
        x2, x1 = x1, v
        y2, y1 = y1, y
        out[i] = y
    return out


def bandpass(x, f0, q=1.5):
    f0 = max(30.0, min(f0, SR * 0.45))
    q = max(0.35, q)
    w0 = 2.0 * math.pi * f0 / SR
    c = math.cos(w0)
    alpha = math.sin(w0) / (2.0 * q)
    # Constant 0 dB peak gain bandpass
    return biquad(x, alpha, 0.0, -alpha, 1.0 + alpha, -2.0 * c, 1.0 - alpha)


def lowpass(x, f0, q=0.707):
    f0 = max(30.0, min(f0, SR * 0.45))
    w0 = 2.0 * math.pi * f0 / SR
    c = math.cos(w0)
    alpha = math.sin(w0) / (2.0 * q)
    return biquad(x, (1.0 - c) * 0.5, 1.0 - c, (1.0 - c) * 0.5, 1.0 + alpha, -2.0 * c, 1.0 - alpha)


def highpass(x, f0, q=0.707):
    f0 = max(30.0, min(f0, SR * 0.45))
    w0 = 2.0 * math.pi * f0 / SR
    c = math.cos(w0)
    alpha = math.sin(w0) / (2.0 * q)
    return biquad(x, (1.0 + c) * 0.5, -(1.0 + c), (1.0 + c) * 0.5, 1.0 + alpha, -2.0 * c, 1.0 - alpha)


def add_modal_hit(out, delay, modes, amp, rng, attack=0.0006, noise_mix=0.35):
    """Short physical modal impulse (wood click, twig snap, or stone chip)."""
    n0 = int(delay * SR)
    if n0 >= len(out):
        return
    max_tau = max(tau for _, _, tau in modes)
    dur_n = min(len(out) - n0, int((max_tau * 6.5 + 0.008) * SR))
    if dur_n <= 4:
        return

    # Tiny exciter transient so the attack sounds physical rather than tonal.
    if noise_mix > 0.0:
        exc_n = min(dur_n, int(0.005 * SR))
        for i in range(exc_n):
            t = i / SR
            env = math.exp(-t / 0.0012)
            out[n0 + i] += amp * noise_mix * env * rng.uniform(-1.0, 1.0)

    for freq, weight, tau in modes:
        phase = rng.uniform(0.0, 2.0 * math.pi)
        w = 2.0 * math.pi * freq / SR
        decay = math.exp(-1.0 / (tau * SR))
        e = 1.0
        n_att = max(1, int(attack * SR))
        gain = amp * weight
        for i in range(dur_n):
            ramp = i / n_att if i < n_att else 1.0
            out[n0 + i] += gain * ramp * e * math.sin(phase)
            phase += w
            e *= decay


def add_band_burst(out, delay, dur, amp, f_center, q, attack, tau, rng, pink=True):
    """Filtered noise transient burst."""
    n0 = int(delay * SR)
    n = int(dur * SR)
    if n0 >= len(out) or n <= 4:
        return
    src = pink_noise(n, rng) if pink else white_noise(n, rng)
    filt = bandpass(src, f_center, q)
    end = min(len(out), n0 + n)
    for i in range(n0, end):
        t = (i - n0) / SR
        env = min(t / max(attack, 1e-4), 1.0) * math.exp(-max(t - attack, 0.0) / tau)
        out[i] += amp * env * filt[i - n0]


def finish(out, fade_out=0.025, target_rms=0.14, max_peak=0.88):
    # Subtle soft-saturation to glue transients warmly without harsh digital clipping.
    out = [math.tanh(v * 1.15) for v in out]
    # Remove any DC offset / sub-rumble.
    out = highpass(out, 75.0, q=0.707)
    # Gentle air rolloff so 22.05 kHz resampling stays silky.
    out = lowpass(out, 7600.0, q=0.707)

    n = len(out)
    # Tiny 1.5 ms head ramp prevents start clicks while keeping onset immediate.
    nh = max(1, int(0.0015 * SR))
    for i in range(min(nh, n)):
        out[i] *= i / nh

    nf = max(1, int(fade_out * SR))
    for i in range(max(0, n - nf), n):
        out[i] *= (n - i) / nf

    # RMS-match variants closely before peak ceiling so round-robin loudness is uniform.
    rms = math.sqrt(sum(v * v for v in out) / max(1, n)) or 1.0
    s = target_rms / rms
    peak = max((abs(v) for v in out), default=1.0) or 1.0
    if peak * s > max_peak:
        s = max_peak / peak
    return [v * s for v in out]


def write_wav(path, samples):
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(
            b"".join(struct.pack("<h", int(max(-1.0, min(1.0, v)) * 32767)) for v in samples)
        )


# ── thorn_grow: woody stick-slip bramble stretch + fibrous rustle + barb snaps ──
def thorn_grow(variant):
    rng = random.Random(7100 + variant * 37)
    dur = rng.uniform(0.27, 0.33)
    out = buf(dur)
    pitch_scale = rng.uniform(0.90, 1.12)

    # 1. Warm earthy root-grip onset (very subtle low-mid woody push).
    add_band_burst(
        out, delay=0.0, dur=0.075, amp=0.32,
        f_center=190.0 * pitch_scale, q=1.3,
        attack=0.008, tau=0.024, rng=rng, pink=True,
    )

    # 2. Stick-slip woody fibre creak — 12..16 closely spaced micro-slips that rise
    #    slightly in resonance as the shoot extends, reading as bending/growing briar.
    n_slips = rng.randint(12, 16)
    t_cur = 0.006
    span = dur * rng.uniform(0.60, 0.72)
    for k in range(n_slips):
        frac = k / max(1, n_slips - 1)
        # Organic swell: strongest through the middle of the shoot extension.
        swell = math.sin(math.pi * (0.12 + 0.78 * frac)) ** 0.85
        rise = 1.0 + 0.24 * frac
        f_base = 270.0 * pitch_scale * rise * rng.uniform(0.92, 1.08)
        modes = (
            (f_base * 1.00, 0.55, 0.011),
            (f_base * 1.88, 0.48, 0.008),
            (f_base * 3.17, 0.32, 0.0055),
            (f_base * 5.25, 0.16, 0.0035),
        )
        slip_amp = (0.20 + 0.28 * swell) * rng.uniform(0.70, 1.25)
        add_modal_hit(out, t_cur, modes, slip_amp, rng, attack=0.0005, noise_mix=0.22)

        # Irregular organic spacing — slightly denser in the middle, relaxing at the tip.
        step = (span / n_slips) * rng.uniform(0.55, 1.45) * (0.80 + 0.45 * abs(frac - 0.45))
        t_cur += max(0.006, step)
        if t_cur > dur - 0.045:
            break

    # 3. Fibrous bark/stem sliding rustle bed with organic flutter modulation.
    bed_n = len(out)
    rustle_lo = bandpass(pink_noise(bed_n, rng), 1150.0 * pitch_scale, q=1.0)
    rustle_hi = bandpass(pink_noise(bed_n, rng), 2750.0 * pitch_scale, q=1.4)
    f_flut1 = rng.uniform(21.0, 32.0)
    f_flut2 = rng.uniform(43.0, 62.0)
    ph1 = rng.uniform(0.0, 2.0 * math.pi)
    ph2 = rng.uniform(0.0, 2.0 * math.pi)
    peak_t = dur * rng.uniform(0.28, 0.38)
    for i in range(bed_n):
        t = i / SR
        if t < peak_t:
            env = (t / max(peak_t, 1e-4)) ** 1.15
        else:
            env = math.exp(-(t - peak_t) / (dur * 0.28))
        flutter = 0.68 + 0.22 * math.sin(2.0 * math.pi * f_flut1 * t + ph1) \
                       + 0.10 * math.sin(2.0 * math.pi * f_flut2 * t + ph2)
        out[i] += env * flutter * (0.48 * rustle_lo[i] + 0.34 * rustle_hi[i])

    # 4. Crisp prickly barb-pop / thorn-tip snaps (2..4 dry wooden ticks).
    n_snaps = rng.randint(3, 4)
    for s in range(n_snaps):
        st = dur * (0.10 + 0.58 * (s / max(1, n_snaps - 1))) + rng.uniform(-0.012, 0.015)
        st = max(0.004, min(st, dur - 0.04))
        fc = rng.uniform(2000.0, 3900.0) * pitch_scale
        add_band_burst(out, st, 0.028, amp=rng.uniform(0.28, 0.44),
                       f_center=fc, q=2.2, attack=0.0005, tau=0.0055, rng=rng, pink=False)
        add_modal_hit(
            out, st,
            modes=((fc * 0.58, 0.45, 0.0055), (fc * 0.94, 0.30, 0.0038)),
            amp=rng.uniform(0.18, 0.30), rng=rng, attack=0.0003, noise_mix=0.25,
        )

    return finish(out, fade_out=0.030, target_rms=0.16, max_peak=0.86)


# ── thorn_crumble: dry brittle stone/earth cracks + granular flaking cascade ───
def thorn_crumble(variant):
    rng = random.Random(8200 + variant * 53)
    dur = rng.uniform(0.35, 0.42)
    out = buf(dur)
    pitch_scale = rng.uniform(0.90, 1.12)

    # 1. Brief dry root-stress micro-tick right at onset.
    add_modal_hit(
        out, 0.001,
        modes=((420.0 * pitch_scale, 0.42, 0.008), (890.0 * pitch_scale, 0.30, 0.005)),
        amp=0.22, rng=rng, attack=0.0004, noise_mix=0.30,
    )

    # 2. Staggered brittle fissure cracks (2..3 dry stony snaps, NO heavy sub-bass boom).
    crack_times = [0.004, rng.uniform(0.030, 0.055), rng.uniform(0.080, 0.118)]
    crack_amps = [1.0, rng.uniform(0.62, 0.85), rng.uniform(0.40, 0.65)]
    for idx, (ct, ca) in enumerate(zip(crack_times, crack_amps)):
        s = pitch_scale * rng.uniform(0.92, 1.10) * (1.0 + 0.06 * idx)
        # Sharp brittle crack noise burst (upper-mid + crisp treble).
        add_band_burst(
            out, ct, dur=0.048, amp=0.58 * ca,
            f_center=2300.0 * s, q=1.1,
            attack=0.0004, tau=0.0095, rng=rng, pink=False,
        )
        add_band_burst(
            out, ct, dur=0.065, amp=0.42 * ca,
            f_center=760.0 * s, q=1.4,
            attack=0.0006, tau=0.015, rng=rng, pink=True,
        )
        # Inharmonic dry rock-fracture resonances (fast damping -> dry stone snap).
        modes = (
            (340.0 * s, 0.36, 0.014),
            (725.0 * s, 0.42, 0.010),
            (1340.0 * s, 0.34, 0.007),
            (2480.0 * s, 0.24, 0.0045),
            (3950.0 * s, 0.14, 0.0030),
        )
        add_modal_hit(out, ct, modes, amp=0.40 * ca, rng=rng, attack=0.0003, noise_mix=0.38)

    # 3. Granular crumbling pebble/grit cascade (26..34 individual flaking chips).
    n_grains = rng.randint(26, 34)
    for g in range(n_grains):
        # Concentrate grains early after fractures, tapering into sparse settling chips.
        u = rng.random() ** 1.45
        gt = 0.018 + u * (dur - 0.060)
        fade = (1.0 - u * 0.72) * rng.uniform(0.45, 1.25)
        fc = rng.uniform(820.0, 4900.0) * pitch_scale
        tau = rng.uniform(0.0025, 0.0095)
        grain_amp = 0.24 * fade
        add_band_burst(
            out, gt, dur=0.025, amp=grain_amp * 0.85,
            f_center=fc, q=rng.uniform(2.2, 5.5),
            attack=0.0003, tau=tau, rng=rng, pink=False,
        )
        if g % 2 == 0:
            add_modal_hit(
                out, gt,
                modes=((fc * 0.65, 0.45, tau * 1.1), (fc * 1.13, 0.28, tau * 0.7)),
                amp=grain_amp * 0.45, rng=rng, attack=0.0002, noise_mix=0.20,
            )

    # 4. Dry dusty earth/rubble slough bed (lumpy granular envelope over mid-band noise).
    bed_n = len(out)
    grit_lo = bandpass(pink_noise(bed_n, rng), 520.0 * pitch_scale, q=0.95)
    grit_mid = bandpass(pink_noise(bed_n, rng), 1450.0 * pitch_scale, q=1.15)
    # Sum a handful of random smooth humps to sound like cascading clods/grit.
    humps = [
        (rng.uniform(0.02, dur * 0.72), rng.uniform(0.022, 0.055), rng.uniform(0.35, 0.85))
        for _ in range(7)
    ]
    for i in range(bed_n):
        t = i / SR
        base_env = min(t / 0.012, 1.0) * math.exp(-max(t - 0.015, 0.0) / (dur * 0.34))
        lump = 0.0
        for tc, w, a in humps:
            d = (t - tc) / w
            if abs(d) < 3.0:
                lump += a * math.exp(-0.5 * d * d)
        env = base_env * (0.35 + 0.55 * min(lump, 1.4))
        out[i] += env * (0.44 * grit_lo[i] + 0.38 * grit_mid[i])

    return finish(out, fade_out=0.032, target_rms=0.11, max_peak=0.86)


def main(argv):
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    raw = os.path.join(root, "Audio", "raw")
    for name, fn in (("thorn_grow", thorn_grow), ("thorn_crumble", thorn_crumble)):
        d = os.path.join(raw, name)
        os.makedirs(d, exist_ok=True)
        for v in range(1, 5):
            p = os.path.join(d, f"{name}_{v:02d}.wav")
            write_wav(p, fn(v))
            print("wrote", os.path.relpath(p, root))


if __name__ == "__main__":
    main(sys.argv[1:])
