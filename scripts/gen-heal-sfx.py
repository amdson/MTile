#!/usr/bin/env python3
"""Synthesize a seamless underground healing loop — Python 3 stdlib + numpy.

Written by Gemini (2026-12-22), a placeholder for a real recording. Needs numpy.

    .probe/venv/bin/python scripts/gen-heal-sfx.py Audio/raw/absorb_hum/absorb_hum.wav
    ./scripts/build-sfx.sh --in Audio/raw/absorb_hum --name absorb_hum --loop --force
    ./scripts/sync-sounds.sh

Audio/GameAudio.cs AbsorbHum plays it, rising in pitch and volume, so nothing rises in here.

Three seamless, integer-cycle / frequency-domain-periodic layers (mono, 22050 Hz, 16-bit):
  1. Low underground thrum (fundamental + warm 120–400 Hz harmonics for laptop speakers)
     with a slow, soft periodic throb and subtle organic drift
  2. Subterranean earth rumble (periodic low-band noise breathing softly with the throb)
  3. Faint sustained background pitch sitting far behind the thrum, with a soft breathy halo
"""
import os
import sys
import wave

import numpy as np

SR = 22050
DUR = 3.0                  # Loop length in seconds (2–4 s)
SEED = 4201                # Fixed seed for deterministic output
TARGET_PEAK_DB = -3.0      # Output peak ceiling in dBFS

# ── Primary tuning constants ──
BASE_HZ = 66.0             # Fundamental of the underground thrum (lower = deeper)
THROB_HZ = 1.67            # Slow pulse rate in Hz (snapped to integer cycles over DUR)
THROB_DEPTH = 0.62         # Pulse modulation depth, 0.0–0.8 (lower = softer throb)
EARTH_LEVEL = 0.22         # Subterranean noise bed relative to thrum
PITCH_HZ = 396.0           # Faint sustained background tone (6th harmonic / open fifth)
PITCH_LEVEL = 0.065        # Background pitch level (lower = fainter pitch)


def snap_cycles(hz, dur):
    """Return the nearest positive integer cycle count for exact loop periodicity."""
    return max(1, int(round(hz * dur)))


def periodic_band_noise(rng, n, sr, f_lo, f_hi, lo_order=2.0, hi_order=3.0, pink=True):
    """Build an N-sample seamlessly periodic band-shaped noise signal in the FFT domain."""
    freqs = np.fft.rfftfreq(n, d=1.0 / sr)
    spec = np.zeros_like(freqs, dtype=np.complex128)
    phases = rng.uniform(0.0, 2.0 * np.pi, size=len(freqs) - 2)
    spec[1:-1] = np.exp(1j * phases)

    f = np.maximum(freqs, 1e-6)
    hp = 1.0 / np.sqrt(1.0 + (f_lo / f) ** (2.0 * lo_order))
    lp = 1.0 / np.sqrt(1.0 + (f / f_hi) ** (2.0 * hi_order))
    gain = hp * lp
    if pink:
        gain /= np.sqrt(f)
    gain[0] = 0.0

    sig = np.fft.irfft(spec * gain, n=n)
    rms = float(np.sqrt(np.mean(sig * sig)))
    if rms > 1e-12:
        sig /= rms
    return sig


def periodic_shape(sig, sr, hp_hz=28.0, lp_hz=1400.0):
    """Zero-phase periodic high-pass and low-pass shaping via FFT (no boundary click)."""
    n = len(sig)
    freqs = np.fft.rfftfreq(n, d=1.0 / sr)
    f = np.maximum(freqs, 1e-6)
    hp = 1.0 / np.sqrt(1.0 + (hp_hz / f) ** 4.0)
    lp = 1.0 / np.sqrt(1.0 + (f / lp_hz) ** 4.0)
    gain = hp * lp
    gain[0] = 0.0
    return np.fft.irfft(np.fft.rfft(sig) * gain, n=n)


def synth_heal_loop():
    rng = np.random.default_rng(SEED)
    n = int(round(SR * DUR))
    dur = n / SR
    u = np.arange(n, dtype=np.float64) / n
    tau = 2.0 * np.pi

    base_k = snap_cycles(BASE_HZ, dur)
    throb_k = snap_cycles(THROB_HZ, dur)
    pitch_k = snap_cycles(PITCH_HZ, dur)

    # ── Layer 1: Warm underground thrum with slow soft throb ──
    pulse = 0.5 * (1.0 - np.cos(tau * throb_k * u))
    slow_drift = 0.5 * (1.0 + np.sin(tau * 1 * u + 0.4))
    wave_env = 0.85 * pulse + 0.15 * slow_drift
    wobble = 0.14 * np.sin(tau * 1 * u) + 0.06 * np.sin(tau * 2 * u + 1.1)

    # Fundamental plus warm 120–400 Hz harmonics so laptop speakers carry the throb
    partials = [
        # (harmonic, weight, throb_sensitivity, phase)
        (1, 1.00, 0.45, 0.00),
        (2, 0.62, 0.85, 0.35),
        (3, 0.44, 1.00, 1.10),
        (4, 0.24, 1.10, 2.05),
        (5, 0.11, 1.15, 0.70),
        (6, 0.04, 1.20, 2.60),
    ]
    thrum = np.zeros(n, dtype=np.float64)
    for h, weight, sens, phi in partials:
        depth = min(0.95, THROB_DEPTH * sens)
        mod = (1.0 - depth) + depth * wave_env
        phase = tau * (h * base_k) * u + h * wobble + phi
        thrum += weight * mod * np.sin(phase)

    thrum = np.tanh(thrum * 0.75) / np.tanh(0.75)

    # ── Layer 2: Subterranean earth rumble (periodic low-band noise) ──
    earth_noise = periodic_band_noise(rng, n, SR, f_lo=60.0, f_hi=280.0, lo_order=2.0, hi_order=3.0)
    earth_pulse = 0.5 * (1.0 - np.cos(tau * throb_k * u - 0.55))
    earth_depth = min(0.95, 0.5 * THROB_DEPTH)
    earth = earth_noise * ((1.0 - earth_depth) + earth_depth * earth_pulse)

    # ── Layer 3: Faint sustained background pitch with soft organic halo ──
    pitch_wobble = 0.08 * np.sin(tau * 1 * u + 1.7) + 0.04 * np.sin(tau * 2 * u + 0.3)
    pitch_breath = 0.86 + 0.14 * np.sin(tau * 1 * u + 2.2)
    p1 = np.sin(tau * pitch_k * u + pitch_wobble)
    p2 = np.sin(tau * (2 * pitch_k) * u + 2.0 * pitch_wobble + 0.5)
    halo = periodic_band_noise(
        rng, n, SR, f_lo=PITCH_HZ * 0.88, f_hi=PITCH_HZ * 1.12, lo_order=3.0, hi_order=3.0, pink=False
    )
    pitch = (p1 + 0.10 * p2 + 0.08 * halo) * pitch_breath

    # ── Mix, periodic bandwidth control, DC removal, and -3 dBFS peak normalization ──
    mix = thrum + EARTH_LEVEL * earth + PITCH_LEVEL * pitch
    mix = periodic_shape(mix, SR, hp_hz=28.0, lp_hz=1400.0)
    mix -= float(np.mean(mix))

    peak = float(np.max(np.abs(mix)))
    target_peak = 10.0 ** (TARGET_PEAK_DB / 20.0)
    if peak > 1e-12:
        mix *= target_peak / peak
    return mix


def write_wav(path, samples):
    parent = os.path.dirname(path)
    if parent:
        os.makedirs(parent, exist_ok=True)
    pcm = np.clip(np.rint(samples * 32767.0), -32767, 32767).astype("<i2")
    with wave.open(path, "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(SR)
        wf.writeframes(pcm.tobytes())


def main():
    if len(sys.argv) != 2:
        sys.stderr.write("Usage: gen-heal-sfx.py <out.wav>\n")
        sys.exit(2)
    write_wav(sys.argv[1], synth_heal_loop())


if __name__ == "__main__":
    main()
