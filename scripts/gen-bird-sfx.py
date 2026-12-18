#!/usr/bin/env python3
"""Synthesize stylized bird dive-telegraph caw SFX — pure Python stdlib.

    python3 scripts/gen-bird-sfx.py                       # -> Audio/raw/bird_caw/
    ./scripts/build-sfx.sh --in Audio/raw/bird_caw --name bird_caw --force
    ./scripts/sync-sounds.sh

Three round-robin variants for `bird_caw` (corvid/hawk dive warning cry):
  - Glottal pulse train with subharmonic throat rasp (~52-64 Hz AM/FM grit)
  - Sharp brief onset pitch flick followed by raspy downward crow-caw contour
  - Three vocal-tract nasal/beak formants (F1 ~1.2 kHz, F2 ~2.4 kHz, F3 ~3.7 kHz)
  - Breathy bandpass noise burst at onset for organic avian edge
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


def highpass(x, f0, q=0.707):
    f0 = max(30.0, min(f0, SR * 0.45))
    w0 = 2.0 * math.pi * f0 / SR
    c = math.cos(w0)
    alpha = math.sin(w0) / (2.0 * q)
    return biquad(x, (1.0 + c) * 0.5, -(1.0 + c), (1.0 + c) * 0.5, 1.0 + alpha, -2.0 * c, 1.0 - alpha)


def synth_caw(seed, dur, f0_base, f1, f2, f3, rasp_hz):
    rng = random.Random(seed)
    n = int(SR * dur)
    raw = [0.0] * n
    noise = [rng.uniform(-1.0, 1.0) for _ in range(n)]

    phase = 0.0
    rasp_phase = rng.uniform(0.0, math.tau)
    for i in range(n):
        t = i / SR
        u = t / dur

        # Envelope: crisp 10ms attack, full chesty hold, tapered raspy release
        if t < 0.012:
            env = (t / 0.012) ** 0.7
        elif u < 0.62:
            env = 1.0 - 0.14 * ((u - 0.05) / 0.57)
        else:
            tail = (u - 0.62) / 0.38
            env = 0.86 * ((1.0 - tail) ** 1.65)

        # Pitch contour: quick +10% sharp onset flick, then crow-like downward bend
        if u < 0.14:
            pitch_mult = 1.0 + 0.11 * math.sin((u / 0.14) * math.pi * 0.5)
        else:
            d = (u - 0.14) / 0.86
            pitch_mult = 1.11 - 0.30 * (d ** 1.3)

        # Corvid syrinx subharmonic rasp (FM + AM throat rattle)
        rasp_phase += math.tau * (rasp_hz * (1.0 - 0.18 * u)) / SR
        rasp_fm = 1.0 + 0.055 * math.sin(rasp_phase) + 0.025 * math.sin(2.0 * rasp_phase + 0.7)
        rasp_am = 0.74 + 0.26 * math.sin(rasp_phase + 0.4)

        f = f0_base * pitch_mult * rasp_fm
        phase += math.tau * f / SR
        if phase >= math.tau:
            phase -= math.tau

        # Asymmetric rich glottal saw/pulse waveshape (strong odd & even harmonics)
        s1 = math.sin(phase)
        s2 = math.sin(2.0 * phase + 0.35)
        s3 = math.sin(3.0 * phase + 0.80)
        s4 = math.sin(4.0 * phase + 1.15)
        s5 = math.sin(5.0 * phase + 1.60)
        s6 = math.sin(6.0 * phase + 2.00)
        glottal = (0.50 * s1 + 0.42 * s2 + 0.36 * s3 + 0.28 * s4 + 0.22 * s5 + 0.16 * s6)
        # Soft saturation adds crisp avian reed harmonics
        glottal = math.tanh(glottal * 1.45)

        raw[i] = glottal * env * rasp_am

    # Shape through 3 vocal-tract formants (nasal crow resonance + sharp beak ring)
    b1 = bandpass(raw, f1, q=3.2)
    b2 = bandpass(raw, f2, q=3.8)
    b3 = bandpass(raw, f3, q=3.4)
    air = bandpass(noise, f2 * 0.95, q=1.6)

    out = [0.0] * n
    for i in range(n):
        u = i / n
        air_env = (1.0 - u) ** 1.2 * (min(1.0, (i / SR) / 0.008))
        out[i] = 0.95 * b1[i] + 1.15 * b2[i] + 0.58 * b3[i] + 0.16 * air[i] * air_env

    out = highpass(out, 260.0)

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
    out_dir = os.path.join(repo, "Audio", "raw", "bird_caw")
    variants = [
        (101, 0.25, 395.0, 1240.0, 2460.0, 3780.0, 58.0),
        (202, 0.28, 365.0, 1140.0, 2290.0, 3550.0, 53.0),
        (303, 0.23, 425.0, 1320.0, 2620.0, 3980.0, 62.0),
    ]
    for idx, params in enumerate(variants, start=1):
        samples = synth_caw(*params)
        path = os.path.join(out_dir, f"bird_caw_{idx:02d}.wav")
        write_wav(path, samples)
        print(f"wrote {path} ({len(samples)} samples)")


if __name__ == "__main__":
    main()
