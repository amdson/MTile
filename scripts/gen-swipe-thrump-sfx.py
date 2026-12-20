#!/usr/bin/env python3
"""Synthesize powerful chesty two-fisted force-blast "THRUMP" SFX — pure Python stdlib.

    python3 scripts/gen-swipe-thrump-sfx.py                # -> Audio/raw/swipe_thrump/

Three round-robin variants (`swipe_thrump_a.wav`, `_b.wav`, `_c.wav`):
  1. Very short air-compression "whup" lead-in (16–20 ms downward-swept band-passed noise)
  2. Heavy sub/low thump body with fast pitch drop (~150–170 Hz -> ~48–56 Hz over ~95–130 ms)
     and a slightly saturated impact punch peaking within ~12 ms of body onset
  3. Low-mid "pressure" noise burst (200–500 Hz, 50–70 ms) for the "thr-" texture
  4. Soft dull air-settling tail (low-passed noise, ~175–225 ms decay)
"""
import math
import os
import random
import struct
import wave

SR = 44100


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


def bandpass(x, f0, q=2.0):
    f0 = max(40.0, min(f0, SR * 0.45))
    q = max(0.4, q)
    w0 = math.tau * f0 / SR
    c = math.cos(w0)
    alpha = math.sin(w0) / (2.0 * q)
    return biquad(x, alpha, 0.0, -alpha, 1.0 + alpha, -2.0 * c, 1.0 - alpha)


def lowpass(x, f0, q=0.707):
    f0 = max(40.0, min(f0, SR * 0.45))
    w0 = math.tau * f0 / SR
    c = math.cos(w0)
    alpha = math.sin(w0) / (2.0 * q)
    return biquad(x, (1.0 - c) * 0.5, 1.0 - c, (1.0 - c) * 0.5, 1.0 + alpha, -2.0 * c, 1.0 - alpha)


def highpass(x, f0, q=0.707):
    f0 = max(20.0, min(f0, SR * 0.45))
    w0 = math.tau * f0 / SR
    c = math.cos(w0)
    alpha = math.sin(w0) / (2.0 * q)
    return biquad(x, (1.0 + c) * 0.5, -(1.0 + c), (1.0 + c) * 0.5, 1.0 + alpha, -2.0 * c, 1.0 - alpha)


def swept_bandpass(x, f_start, f_end, sweep_dur, q=1.8):
    """Time-varying biquad bandpass sweeping exponentially from f_start to f_end."""
    x1 = x2 = y1 = y2 = 0.0
    out = [0.0] * len(x)
    ratio = f_end / f_start
    for i, v in enumerate(x):
        t = i / SR
        u = min(1.0, t / sweep_dur)
        f0 = max(40.0, min(f_start * (ratio ** u), SR * 0.45))
        w0 = math.tau * f0 / SR
        c = math.cos(w0)
        alpha = math.sin(w0) / (2.0 * q)
        a0 = 1.0 + alpha
        ib0 = alpha / a0
        ib2 = -alpha / a0
        ia1 = (-2.0 * c) / a0
        ia2 = (1.0 - alpha) / a0
        y = ib0 * v + ib2 * x2 - ia1 * y1 - ia2 * y2
        x2, x1 = x1, v
        y2, y1 = y1, y
        out[i] = y
    return out


def synth_swipe_thrump(
    seed,
    dur,
    lead_in,
    f_start,
    f_end,
    drop_dur,
    press_dur,
    tail_dur,
    whup_f0,
    whup_f1,
):
    rng = random.Random(seed)
    n = int(round(SR * dur))
    noise_whup = [rng.uniform(-1.0, 1.0) for _ in range(n)]
    noise_press = [rng.uniform(-1.0, 1.0) for _ in range(n)]
    noise_tail = [rng.uniform(-1.0, 1.0) for _ in range(n)]

    # ── Layer 1: Air-compression "whup" lead-in (10–25 ms swept band-passed noise) ──
    whup_filt = swept_bandpass(noise_whup, whup_f0, whup_f1, lead_in + 0.010, q=1.6)
    whup = [0.0] * n
    whup_fade = 0.014
    for i in range(n):
        t = i / SR
        if t < lead_in:
            u = t / lead_in
            env = (u ** 1.35)
        elif t < lead_in + whup_fade:
            u = (t - lead_in) / whup_fade
            env = (1.0 - u) ** 1.6
        else:
            break
        whup[i] = whup_filt[i] * env

    # ── Layer 2: Heavy chesty sub/low thump body + slightly saturated onset punch ──
    body = [0.0] * n
    sub_phase = 0.0
    punch_phase = 0.0
    body_tau = 0.085 + 0.20 * (drop_dur - 0.11)  # ~78–92 ms decay
    drop_tau = drop_dur * 0.36

    for i in range(n):
        t = i / SR
        if t < lead_in:
            continue
        bt = t - lead_in

        # Fast downward pitch sweep: 150–170 Hz -> 45–60 Hz over drop_dur
        f_sub = f_end + (f_start - f_end) * math.exp(-bt / drop_tau)
        sub_phase += math.tau * f_sub / SR

        # Sharp 2.0 ms attack + short impact surge so peak lands within ~5–10 ms of body onset
        atk = min(1.0, bt / 0.0020) ** 0.80
        surge = 1.0 + 0.32 * math.exp(-bt / 0.009)
        env_sub = atk * surge * math.exp(-bt / body_tau)

        # Warm chesty fundamental + subtle 2nd harmonic
        tone = math.sin(sub_phase) + 0.24 * math.sin(2.0 * sub_phase + 0.35) * math.exp(-bt / 0.030)

        # Hard, slightly saturated onset transient ("thwack" of fists shoving air)
        if bt < 0.032:
            f_punch = 95.0 + 250.0 * math.exp(-bt / 0.0065)
            punch_phase += math.tau * f_punch / SR
            p_atk = min(1.0, bt / 0.0012)
            p_env = p_atk * math.exp(-bt / 0.0070)
            punch = math.sin(punch_phase) * p_env
        else:
            punch = 0.0

        # Drive the onset slightly into tanh for dense physical punch without harshness
        raw_body = tone * env_sub + 0.88 * punch
        body[i] = math.tanh(raw_body * 1.70) / math.tanh(1.70)

    # ── Layer 3: Low-mid "pressure" noise burst (200–500 Hz, 40–80 ms) for "thr-" ──
    press_band = lowpass(highpass(noise_press, 200.0, q=0.8), 500.0, q=0.8)
    press_core = bandpass(noise_press, 320.0, q=1.15)
    press = [0.0] * n
    press_tau = press_dur * 0.42
    for i in range(n):
        t = i / SR
        if t < lead_in:
            continue
        bt = t - lead_in
        if bt > press_dur * 2.2:
            break
        atk = min(1.0, bt / 0.0030)
        env = atk * math.exp(-bt / press_tau)
        # Gate smoothly to zero near the end of the burst window
        if bt > press_dur:
            u = min(1.0, (bt - press_dur) / (press_dur * 1.2))
            env *= (1.0 - u) ** 1.5
        press[i] = (0.70 * press_band[i] + 0.45 * press_core[i]) * env

    # ── Layer 4: Soft dull air-settling tail (low-passed noise, ~150–250 ms decay) ──
    # Double low-pass removes all hiss so it sounds like heavy displaced air settling
    tail_lp = lowpass(lowpass(noise_tail, 290.0, q=0.707), 340.0, q=0.707)
    tail = [0.0] * n
    tail_start = lead_in + 0.008
    tail_tau = tail_dur * 0.42
    for i in range(n):
        t = i / SR
        if t < tail_start:
            continue
        tt = t - tail_start
        atk = min(1.0, tt / 0.022)
        env = atk * math.exp(-tt / tail_tau)
        tail[i] = tail_lp[i] * env

    # ── Mix & master shaping ──
    out = [0.0] * n
    for i in range(n):
        mix = (
            0.34 * whup[i]
            + 0.92 * body[i]
            + 0.62 * press[i]
            + 0.48 * tail[i]
        )
        # Gentle master soft-clip for cohesive weight
        out[i] = math.tanh(mix * 1.35) / math.tanh(1.35)

    # Bandwidth control: no high sizzle above ~5 kHz (cascaded 3.4 kHz LP), remove sub-DC rumble
    out = lowpass(out, 3400.0, q=0.707)
    out = lowpass(out, 4200.0, q=0.707)
    out = highpass(out, 24.0, q=0.707)

    # Remove any residual DC offset
    mean = sum(out) / n
    out = [v - mean for v in out]

    # Short click-free fade-in (2 ms) and end fade-out (16 ms cosine)
    n_in = min(n, int(SR * 0.002))
    for i in range(n_in):
        out[i] *= i / n_in
    n_fade = min(n, int(SR * 0.016))
    for i in range(n_fade):
        u = i / n_fade
        out[n - n_fade + i] *= 0.5 * (1.0 + math.cos(math.pi * u))

    # Re-zero tiny mean introduced by asymmetric fade, then normalize peak to -1.0 dBFS
    mean2 = sum(out) / n
    # Only subtract DC inside non-zero interior so endpoints stay at 0
    for i in range(n_in, n - n_fade):
        out[i] -= mean2

    peak = max((abs(v) for v in out), default=1.0)
    target_peak = 10.0 ** (-1.0 / 20.0)  # ~0.89125 (-1.0 dBFS)
    if peak > 1e-6:
        scale = target_peak / peak
        out = [v * scale for v in out]
    return out


def write_wav(path, samples):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with wave.open(path, "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(SR)
        frames = bytearray()
        for v in samples:
            iv = max(-32767, min(32767, int(round(v * 32767.0))))
            frames.extend(struct.pack("<h", iv))
        wf.writeframes(frames)


def analyze(samples, lead_in):
    n = len(samples)
    dur_ms = (n / SR) * 1000.0
    peak_idx = max(range(n), key=lambda i: abs(samples[i]))
    peak_val = abs(samples[peak_idx])
    peak_db = 20.0 * math.log10(max(peak_val, 1e-12))
    peak_ms = (peak_idx / SR) * 1000.0
    rel_ms = peak_ms - lead_in * 1000.0
    rms = math.sqrt(sum(v * v for v in samples) / n)
    rms_db = 20.0 * math.log10(max(rms, 1e-12))
    dc = sum(samples) / n
    return dur_ms, peak_val, peak_db, peak_ms, rel_ms, rms_db, dc


def main():
    repo = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    out_dir = os.path.join(repo, "Audio", "raw", "swipe_thrump")

    # Three round-robin variants differing subtly in pitch (+/- ~5.5%), drop time,
    # noise seed, pressure burst, and tail length, tuned to similar loudness.
    variants = [
        # (suffix, seed, dur, lead_in, f_start, f_end, drop_dur, press_dur, tail_dur, whup_f0, whup_f1)
        ("a", 7101, 0.370, 0.018, 160.0, 52.0, 0.115, 0.060, 0.195, 960.0, 300.0),
        ("b", 8202, 0.400, 0.020, 151.0, 49.0, 0.130, 0.068, 0.220, 900.0, 280.0),
        ("c", 9303, 0.345, 0.016, 169.0, 55.0, 0.098, 0.052, 0.175, 1020.0, 325.0),
    ]

    for suffix, seed, dur, lead_in, f_start, f_end, drop_dur, press_dur, tail_dur, whup_f0, whup_f1 in variants:
        samples = synth_swipe_thrump(
            seed, dur, lead_in, f_start, f_end, drop_dur, press_dur, tail_dur, whup_f0, whup_f1
        )
        path = os.path.join(out_dir, f"swipe_thrump_{suffix}.wav")
        write_wav(path, samples)
        dur_ms, peak_val, peak_db, peak_ms, rel_ms, rms_db, dc = analyze(samples, lead_in)
        print(
            f"{os.path.relpath(path, repo)}: "
            f"duration={dur_ms:.1f} ms, "
            f"peak={peak_val:.4f} ({peak_db:.2f} dBFS), "
            f"peak_time={peak_ms:.2f} ms (onset+{rel_ms:.2f} ms), "
            f"rms={rms_db:.2f} dBFS, dc={dc:+.2e}"
        )


if __name__ == "__main__":
    main()
