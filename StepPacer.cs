using System;

namespace MTile;

// Turns wall-clock frame time into whole sim steps: the accumulator behind Game1's
// decoupled render/sim loop, plus the one thing a bare accumulator gets wrong.
//
// A bare accumulator steps whenever banked time reaches 1.0. On a display that refreshes
// at (about) the sim rate each frame banks ~1.0 +- timing jitter, so whenever the leftover
// happens to sit near 0 the jitter alone decides between zero steps and two: the picture
// holds for a frame, then jumps two. Measured in the browser build (2026-12-19): frame
// callbacks land +-0.7 ms around 16.7 ms, and replaying them through a bare accumulator
// parked on that boundary gave 0 or 2 steps on a third of all frames, at a steady 60 fps.
// The leftover drifts (no display is exactly 60.000 Hz), so the judder came and went.
//
// The fix keeps the accumulator but moves the step threshold away from wherever the
// leftover is sitting. `_offset` shifts the window the leftover lives in, in quarter steps;
// when the leftover comes within Margin of either end of its window, the window slides a
// quarter step away. Quarter steps, not "recentre", so a 120 Hz display (two leftovers half
// a step apart) also finds a spot clear of both ends.
//
// Long-run rate is untouched: every bit of added time is still stepped, the sim just runs
// up to one step ahead of or behind the wall clock. Netplay relies on that - peers must
// agree on 60 steps per wall second whatever their displays do. When the display really is
// faster or slower than the sim, the leftover walks across the window and one frame runs 0
// or 2 steps each time a whole step of drift has built up; that slip is owed, not jitter.
public sealed class StepPacer
{
    // How close (in steps) the leftover may sit to a window end before the window moves.
    // Browser frame-time jitter is ~0.04 steps typical, ~0.06 at p99.
    private const float Margin = 0.12f;
    private const float Nudge  = 0.25f;
    // Frames to leave the window alone after moving it. Refresh rates with no stable spot
    // (144 Hz: twelve leftovers spread over the window) would otherwise move it every frame.
    private const int CooldownFrames = 30;

    private float _accum;
    private float _offset;
    private int   _cooldown;

    public StepPacer() => Reset();

    // Discards banked time and parks the leftover mid-window.
    public void Reset()
    {
        _offset = 0.5f;
        _accum  = 0f;
        _cooldown = 0;
    }

    // Banks `steps` sim steps' worth of time (wall dt / FixedDt, already clamped and scaled).
    public void Add(float steps) => _accum += steps;

    // True if a whole step is due; consumes it. Call in a loop.
    public bool TryTake()
    {
        if (_accum + _offset < 1f) return false;
        _accum -= 1f;
        return true;
    }

    // Once per rendered frame, after the TryTake loop.
    public void EndFrame()
    {
        if (_cooldown > 0) { _cooldown--; return; }
        float phase = _accum + _offset;          // [0,1) when the loop above ran dry
        if (phase < Margin)            _offset += Nudge;
        else if (phase > 1f - Margin)  _offset -= Nudge;
        else return;
        // Wrapping is where an owed slip happens: the leftover is now a whole step outside
        // the window, so the next frame runs one step more or one fewer.
        if (_offset >= 1f) _offset -= 1f;
        if (_offset <  0f) _offset += 1f;
        _cooldown = CooldownFrames;
    }
}
