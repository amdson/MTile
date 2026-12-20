#!/usr/bin/env python3
"""Synthesize crisp spike-damage hurt SFX — pure Python stdlib.

    python3 scripts/gen-spike-hurt-sfx.py                 # -> Audio/raw/spike_hurt/
    ./scripts/build-sfx.sh --in Audio/raw/spike_hurt --name spike_hurt --force
    ./scripts/sync-sounds.sh

Three round-robin variants for `spike_hurt`:
  - Sharp initial spike-prick snap + brief low body thump (0–28 ms)
  - Short, expressive vocalized hurt wince ("agh!" / "ow!") with dynamic
    formant glide and subtle throat rasp (10–185 ms)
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


def bandpass(x, f0, q=2.5):
    f0 = max(40.0, min(f0, SR * 0.45))
    q = max(0.4, q)
    w0 = 2.0 * math.pi * f0 / SR
    c = math.cos(w0)
    alpha = math.sin(w0) / (2.0 * q)
    return biquad(x, alpha, 0.0, -alpha, 1.0 + alpha, -2.0 * c, 1.0 - alpha)


def lowpass(x, f0, q=0.707):
    f0 = max(40.0, min(f0, SR * 0.45))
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


def synth_spike_hurt(seed, dur, f0_base, f1_start, f1_end, f2_start, f2_end, f3, prick_hz):
    rng = random.Random(seed)
    n = int(SR * dur)
    noise = [rng.uniform(-1.0, 1.0) for _ in range(n)]

    # ── Layer 1: crisp spike prick transient + light body impact thump ──────────
    prick_raw = [0.0] * n
    thump = [0.0] * n
    thump_phase = 0.0
    for i in range(n):
        t = i / SR
        if t < 0.032:
            # Crisp needle/thorn prick burst (fast 2ms rise, 10ms snap decay)
            atk = min(1.0, t / 0.0018)
            env_p = atk * math.exp(-t / 0.009)
            prick_raw[i] = noise[i] * env_p

            # Physical damage thud (220 -> 80 Hz pitch drop)
            tf = 80.0 + 145.0 * math.exp(-t / 0.011)
            thump_phase += math.tau * tf / SR
            thump[i] = math.sin(thump_phase) * math.exp(-t / 0.013) * min(1.0, t / 0.0015)

    prick_mid = bandpass(prick_raw, prick_hz, q=2.2)
    prick_hi = bandpass(prick_raw, prick_hz * 1.65, q=2.8)

    # ── Layer 2: short vocal hurt wince ("agh!" / "ow!") ────────────────────────
    # Two time-varying formant tracks crossfaded smoothly so the vowel closes naturally.
    vocal_raw = [0.0] * n
    phase = 0.0
    rasp_phase = rng.uniform(0.0, math.tau)
    v_start = 0.008
    v_dur = dur - v_start

    for i in range(n):
        t = i / SR
        if t < v_start:
            continue
        vt = t - v_start
        u = min(1.0, vt / v_dur)

        # Crisp startled attack (10ms), punchy chesty body, natural breathy tail
        if vt < 0.010:
            env = (vt / 0.010) ** 0.75
        elif u < 0.42:
            env = 1.0 - 0.12 * ((u - 0.06) / 0.36)
        else:
            tail = (u - 0.42) / 0.58
            env = 0.88 * ((1.0 - tail) ** 1.8)

        # Pitch contour: startled +15% upward flick in first 18%, then pained drop (-32%)
        if u < 0.18:
            pitch_mult = 1.0 + 0.15 * math.sin((u / 0.18) * math.pi * 0.5)
        else:
            d = (u - 0.18) / 0.82
            pitch_mult = 1.15 - 0.36 * (d ** 1.15)

        # Mild throat tension / vocal fry grit (~42-48 Hz)
        rasp_phase += math.tau * (44.0 * (1.0 - 0.2 * u)) / SR
        rasp_fm = 1.0 + 0.028 * math.sin(rasp_phase)
        rasp_am = 0.86 + 0.14 * math.sin(rasp_phase + 0.6)

        f = f0_base * pitch_mult * rasp_fm
        phase += math.tau * f / SR
        if phase >= math.tau:
            phase -= math.tau

        # Warm glottal pulse (natural vocal harmonic roll-off)
        glottal = 0.0
        for h in range(1, 10):
            amp = 1.0 / (h ** 1.18)
            glottal += amp * math.sin(h * phase + 0.22 * (h - 1))
        glottal = math.tanh(glottal * 1.15)

        vocal_raw[i] = glottal * env * rasp_am

    # Formant bank: crossfade opening vowel -> closing vowel for organic "agh/uh" motion
    f1_a = bandpass(vocal_raw, f1_start, q=4.0)
    f1_b = bandpass(vocal_raw, f1_end, q=4.2)
    f2_a = bandpass(vocal_raw, f2_start, q=4.8)
    f2_b = bandpass(vocal_raw, f2_end, q=4.8)
    f3_b = bandpass(vocal_raw, f3, q=4.5)
    breath = bandpass(noise, f2_start * 1.05, q=1.5)

    out = [0.0] * n
    for i in range(n):
        t = i / SR
        u = max(0.0, min(1.0, (t - v_start) / v_dur))
        morph = u * u * (3.0 - 2.0 * u)

        v1 = (1.0 - morph) * f1_a[i] + morph * f1_b[i]
        v2 = (1.0 - morph) * f2_a[i] + morph * f2_b[i]
        v3 = f3_b[i]

        b_env = 0.0
        if t >= v_start:
            vt = t - v_start
            b_env = min(1.0, vt / 0.008) * ((1.0 - u) ** 1.5)

        vocal = 1.15 * v1 + 0.85 * v2 + 0.32 * v3 + 0.10 * breath[i] * b_env
        prick = 0.80 * prick_mid[i] + 0.45 * prick_hi[i] + 0.42 * thump[i]
        out[i] = vocal + prick

    # Clean vocal bandwidth: cut rumble below 110 Hz, tame harsh hiss above 5.2 kHz
    out = highpass(out, 110.0)
    out = lowpass(out, 5200.0)

    # Peak normalize cleanly to -1 dBFS (build-sfx.sh handles LUFS matching)
    peak = max((abs(v) for v in out), default=1.0)
    if peak > 1e-6:
        scale = 0.89 / peak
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


def main():
    repo = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    out_dir = os.path.join(repo, "Audio", "raw", "spike_hurt")
    variants = [
        # (seed, dur, f0_base, f1_start, f1_end, f2_start, f2_end, f3, prick_hz)
        (411, 0.175, 205.0, 720.0, 520.0, 1360.0, 1120.0, 2650.0, 2550.0),
        (522, 0.190, 188.0, 660.0, 490.0, 1260.0, 1060.0, 2520.0, 2350.0),
        (633, 0.165, 222.0, 760.0, 560.0, 1440.0, 1180.0, 2780.0, 2750.0),
    ]
    for idx, params in enumerate(variants, start=1):
        samples = synth_spike_hurt(*params)
        path = os.path.join(out_dir, f"spike_hurt_{idx:02d}.wav")
        write_wav(path, samples)
        print(f"wrote {path} ({len(samples)} samples)")


if __name__ == "__main__":
    main()
