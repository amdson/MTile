using System;

namespace MTile.Net.Tactical;

[Flags]
public enum ButtonMask : ushort
{
    None       = 0,
    Left       = 1 << 0,
    Right      = 1 << 1,
    Up         = 1 << 2,
    Down       = 1 << 3,
    Shift      = 1 << 4,
    Space      = 1 << 5,
    LeftClick  = 1 << 6,
    RightClick = 1 << 7,
    F          = 1 << 8,
    Num1       = 1 << 9,
    Num2       = 1 << 10,
    Num3       = 1 << 11,
    Num4       = 1 << 12,
    Num5       = 1 << 13,
}

// Single source of truth for 14-button human rate-cap availability (<= 12 press edges/s, >= 5f spacing).
// Persists across player respawns so a respawn never causes a 5-frame spacing violation, and allows
// proposers & executors to check exact chord legality (e.g., Grab's fresh LMB + Shift) BEFORE committing.
public sealed class InputScheduler
{
    public int MinSpacingFrames = 5;

    private readonly int[] _next = new int[14];
    private PlayerInput _prevEmitted;

    public PlayerInput PreviousEmitted => _prevEmitted;
    public int LastLeftClickEdge  { get; private set; } = -100;
    public int LastRightClickEdge { get; private set; } = -100;
    public int LastShiftEdge      { get; private set; } = -100;
    public int LastSpaceEdge      { get; private set; } = -100;

    // True when every button in `mask` can produce a FRESH rising edge on `frame`
    // (currently released AND outside its 5-frame rate-cap cooldown).
    public bool CanPressFresh(ButtonMask mask, int frame)
    {
        ushort bits = (ushort)mask;
        for (int i = 0; i < 14; i++)
        {
            if ((bits & (1 << i)) == 0) continue;
            if (IsHeld(_prevEmitted, i) || frame < _next[i]) return false;
        }
        return true;
    }

    // True when every button in `mask` can be DOWN on `frame` (either already held, or legal to press fresh).
    public bool CanBeDown(ButtonMask mask, int frame)
    {
        ushort bits = (ushort)mask;
        for (int i = 0; i < 14; i++)
        {
            if ((bits & (1 << i)) == 0) continue;
            if (!IsHeld(_prevEmitted, i) && frame < _next[i]) return false;
        }
        return true;
    }

    // Exact GrabAction precondition check: fresh LeftClick rising edge while Shift is down (held or legal fresh).
    public bool CanStartGrabChord(int frame)
        => CanPressFresh(ButtonMask.LeftClick, frame) && CanBeDown(ButtonMask.Shift, frame);

    // Exact GuardAction precondition check: Shift can be down on `frame`.
    public bool CanGuard(int frame)
        => CanBeDown(ButtonMask.Shift, frame);

    // Earliest frame >= `frame` when every button in `freshMask` can emit a rising edge
    // and every button in `downMask` can be down.
    public int EarliestLegalFrame(ButtonMask freshMask, ButtonMask downMask, int frame)
    {
        int earliest = frame;
        ushort fBits = (ushort)freshMask;
        ushort dBits = (ushort)downMask;
        for (int i = 0; i < 14; i++)
        {
            bool needFresh = (fBits & (1 << i)) != 0;
            bool needDown  = (dBits & (1 << i)) != 0;
            if (!needFresh && !needDown) continue;

            bool held = IsHeld(_prevEmitted, i);
            if (needFresh)
            {
                int ready = Math.Max(_next[i], held ? frame + 1 : frame);
                if (ready > earliest) earliest = ready;
            }
            else if (!held && _next[i] > earliest)
            {
                earliest = _next[i];
            }
        }
        return earliest;
    }

    // Applies the unconditional 14-button human rate cap to `input` and commits the actual emitted state.
    public int EnforceAndCommit(ref PlayerInput input, int frame)
    {
        int spacing = Math.Max(1, MinSpacingFrames);
        int suppressed = 0;

        suppressed += Limit(0,  ref input.Left,       _prevEmitted.Left,       frame, spacing);
        suppressed += Limit(1,  ref input.Right,      _prevEmitted.Right,      frame, spacing);
        suppressed += Limit(2,  ref input.Up,         _prevEmitted.Up,         frame, spacing);
        suppressed += Limit(3,  ref input.Down,       _prevEmitted.Down,       frame, spacing);
        suppressed += Limit(4,  ref input.Shift,      _prevEmitted.Shift,      frame, spacing);
        suppressed += Limit(5,  ref input.Space,      _prevEmitted.Space,      frame, spacing);
        suppressed += Limit(6,  ref input.LeftClick,  _prevEmitted.LeftClick,  frame, spacing);
        suppressed += Limit(7,  ref input.RightClick, _prevEmitted.RightClick, frame, spacing);
        suppressed += Limit(8,  ref input.F,          _prevEmitted.F,          frame, spacing);
        suppressed += Limit(9,  ref input.Num1,       _prevEmitted.Num1,       frame, spacing);
        suppressed += Limit(10, ref input.Num2,       _prevEmitted.Num2,       frame, spacing);
        suppressed += Limit(11, ref input.Num3,       _prevEmitted.Num3,       frame, spacing);
        suppressed += Limit(12, ref input.Num4,       _prevEmitted.Num4,       frame, spacing);
        suppressed += Limit(13, ref input.Num5,       _prevEmitted.Num5,       frame, spacing);

        if (input.LeftClick  && !_prevEmitted.LeftClick)  LastLeftClickEdge  = frame;
        if (input.RightClick && !_prevEmitted.RightClick) LastRightClickEdge = frame;
        if (input.Shift      && !_prevEmitted.Shift)      LastShiftEdge      = frame;
        if (input.Space      && !_prevEmitted.Space)      LastSpaceEdge      = frame;

        _prevEmitted = input;
        return suppressed;
    }

    // Only call when resetting a brand-new simulation, NEVER across player respawns!
    public void ResetAll()
    {
        Array.Clear(_next);
        _prevEmitted       = default;
        LastLeftClickEdge  = -100;
        LastRightClickEdge = -100;
        LastShiftEdge      = -100;
        LastSpaceEdge      = -100;
    }

    private int Limit(int idx, ref bool down, bool held, int frame, int spacing)
    {
        if (!down || held) return 0;
        if (frame < _next[idx])
        {
            down = false;
            return 1;
        }
        _next[idx] = frame + spacing;
        return 0;
    }

    private static bool IsHeld(in PlayerInput p, int idx) => idx switch
    {
        0  => p.Left,
        1  => p.Right,
        2  => p.Up,
        3  => p.Down,
        4  => p.Shift,
        5  => p.Space,
        6  => p.LeftClick,
        7  => p.RightClick,
        8  => p.F,
        9  => p.Num1,
        10 => p.Num2,
        11 => p.Num3,
        12 => p.Num4,
        13 => p.Num5,
        _  => false,
    };
}
