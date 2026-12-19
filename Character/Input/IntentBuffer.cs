using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Kinds of player input gestures we track. Each input edge (LMB press, release, ...)
// produces at most one intent; the action FSM consumes them when its precondition
// fires. Adding a new gesture means adding a value here + a detector in InputParser.
public enum IntentType
{
    PressEdge,   // LMB went from up → down this frame (starts a Ready)
    Click,       // short press-and-release within ClickMaxHoldFrames (starts a Slash)
    Stab,        // long press + swipe (starts a Stab; Direction = swipe vector)
    Circle,      // long press + roughly-circular drag (starts a Pulse)
    Jump,        // Space went from up → down this frame (movement-side; short window)
    UpPress,     // Up went from up → down (movement-side; UpBufferSeconds window) — grabs a ledge / starts a pull
    UpHold,      // the same Up press, still held at LedgeAutoPullHoldTime (one-shot per press) — hold-to-climb
    Dash,        // Shift+Space chord completed (DashState; DashBufferSeconds window)
    LongClick,   // bare long press-and-release (> ClickMaxHoldFrames) with no Stab/Circle/claimed move (fallback Slash)
}

public struct ActionIntent
{
    public IntentType Type;
    public int        IssuedFrame;
    public Vector2    Direction;     // gesture-specific; unused for PressEdge / Click
    public bool       Consumed;      // set by Consume(); pruned next frame
    public bool       OpenedWithShift; // true when LMB went down while Shift was held (shared only with GuardRetaliate / DashSlash)
}

// Frame-scoped ring of recent intents. Lifecycle:
//   InputParser.Detect issues new intents each frame.
//   Action preconditions Peek (non-mutating).
//   The winning action's Enter calls Consume to mark its intent used.
//   PlayerCharacter.Update calls Prune at the end to drop Consumed + aged-out entries.
//
// One global age cap (MaxAgeFrames) — matches the 2-second buffer in the plan —
// bounds how long an intent is KEPT. How far back a read LOOKS is separate:
// Peek/Consume/Refresh default to DefaultLookbackFrames, and movement states pass
// their own narrower jump/up windows.
public class IntentBuffer
{
    // Loose upper bound on gesture replay (~2 s at 60 fps). Deliberately a frame
    // count, not seconds-derived: it's a safety cap, not a feel knob, and Peek's
    // default parameter must be a compile-time constant.
    private const int MaxAgeFrames = 120;

    // Default read window for Peek/Consume/Refresh — the effective action-input
    // buffer. A press made during another move's recovery still fires when the
    // move ends, but one older than this never resurfaces long after the fact.
    // Compile-time constant because it's a default parameter value.
    public const int DefaultLookbackFrames = 20;
    // Window for an attack OPENER's click (todo J, 2026-11-05): short, so a mashed click
    // does not auto-fire on the first actionable frame - timing matters again. The
    // ground string's combo steps (S2, S3) use this window too since 2026-12-15
    // (SlashLikeAction.GroundComboClickLookbackFrames: a click from S1's startup on still
    // reaches S2 at ~17f, an earlier stray one no longer does); other combo steps keep
    // DefaultLookbackFrames. The swipe / circle gestures are classified at the release
    // edge regardless of this window.
    public const int OpenerLookbackFrames  = 12;

    // Jump presses use a much shorter window than the global gesture cap: a
    // slightly-early press should buffer onto the next landing/launch, not replay
    // half a second later. Authored in seconds (≈4 frames at the original 30 fps);
    // jump states read the frame count via ctx.JumpBufferFrames, which converts at
    // the actual step rate. Guided states (LedgePull) extend a pending jump's life
    // via Refresh so it fires at the maneuver's natural jump point.
    public const float JumpBufferSeconds = 4f / 30f;

    // Up gestures (UpPress, UpHold) live this long: a slightly-early press still
    // catches a ledge the body is about to reach. The old per-state history walk's
    // 6 frames at the game's 60 Hz. Movement states read ctx.UpBufferFrames.
    public const float UpBufferSeconds = 6f / 60f;

    // Dash chords live this long, so one completed a hair before DashState can
    // fire (the tail of a recovery) still lands.
    public const float DashBufferSeconds = 6f / 60f;

    private readonly List<ActionIntent> _intents = new();
    public IReadOnlyList<ActionIntent> All => _intents;

    public void Issue(in ActionIntent intent) => _intents.Add(intent);
    public void Clear() => _intents.Clear();

    // First non-consumed, non-expired intent of `type`. Pure peek — no side effect.
    // maxAgeFrames sets the acceptance window (default DefaultLookbackFrames; jump
    // states pass JumpBufferFrames).
    public bool Peek(IntentType type, int currentFrame, out ActionIntent intent,
                     int maxAgeFrames = DefaultLookbackFrames, bool allowShiftOpened = true)
    {
        for (int i = 0; i < _intents.Count; i++)
        {
            var it = _intents[i];
            if (it.Consumed) continue;
            if (it.Type != type) continue;
            if (!allowShiftOpened && it.OpenedWithShift) continue;
            if (currentFrame - it.IssuedFrame > maxAgeFrames) continue;
            intent = it;
            return true;
        }
        intent = default;
        return false;
    }

    // Mark the first matching intent as Consumed. Pruned on the next Prune call.
    public bool Consume(IntentType type, int currentFrame,
                        int maxAgeFrames = DefaultLookbackFrames, bool allowShiftOpened = true)
    {
        for (int i = 0; i < _intents.Count; i++)
        {
            var it = _intents[i];
            if (it.Consumed) continue;
            if (it.Type != type) continue;
            if (!allowShiftOpened && it.OpenedWithShift) continue;
            if (currentFrame - it.IssuedFrame > maxAgeFrames) continue;
            it.Consumed = true;
            _intents[i] = it;
            return true;
        }
        return false;
    }

    // Bump the IssuedFrame of the first matching live intent to `currentFrame` so it
    // survives past its age window. Guided movement states call this each frame while
    // the body is committed to a maneuver that will honor the input at its natural
    // exit point; the keep-alive stops when the state ends, so the intent then expires
    // on its normal window. Only refreshes intents still inside maxAgeFrames — a
    // long-dead press can't be resurrected.
    public bool Refresh(IntentType type, int currentFrame, int maxAgeFrames = DefaultLookbackFrames)
    {
        for (int i = 0; i < _intents.Count; i++)
        {
            var it = _intents[i];
            if (it.Consumed) continue;
            if (it.Type != type) continue;
            if (currentFrame - it.IssuedFrame > maxAgeFrames) continue;
            it.IssuedFrame = currentFrame;
            _intents[i] = it;
            return true;
        }
        return false;
    }

    // `jumpBufferFrames` is the rate-converted jump window (the caller owns dt).
    public void Prune(int currentFrame, int jumpBufferFrames, int upBufferFrames, int dashBufferFrames)
    {
        int write = 0;
        for (int idx = 0; idx < _intents.Count; idx++)
        {
            var i = _intents[idx];
            int age = currentFrame - i.IssuedFrame;
            if (i.Consumed
                || age > MaxAgeFrames
                || (i.Type == IntentType.Jump && age > jumpBufferFrames)
                || (i.Type is IntentType.UpPress or IntentType.UpHold && age > upBufferFrames)
                || (i.Type == IntentType.Dash && age > dashBufferFrames))
                continue;
            _intents[write++] = i;
        }
        if (write < _intents.Count) _intents.RemoveRange(write, _intents.Count - write);
    }

    // Snapshot/restore (roadmap goal 4 §E). ActionIntent is a struct, so the array
    // copy is a deep copy; restore replaces the live list contents in place.
    public ActionIntent[] Capture() => _intents.ToArray();

    public void Restore(ActionIntent[] intents)
    {
        _intents.Clear();
        if (intents != null) _intents.AddRange(intents);
    }
}
