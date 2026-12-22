using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Edge-triggered gesture detector. Walks the controller's most recent frames and
// emits ActionIntents into the buffer. Edge-triggered means each detector fires at
// most once per discrete event (press, release) — never re-fires by re-pattern-matching
// the buffer. This is what makes the action FSM safe to consume intents without
// worrying about duplicates.
//
// Click vs Stab disambiguate by hold duration + swipe distance, computed at release:
//   bare loop (≥ CircleAngleThreshold) → Circle
//   short hold (≤ ClickMaxHoldFrames) → Click
//   long bare hold + swipe (≥ StabSwipeThreshold) → Stab
//   long bare hold without swipe/circle (unclaimed, no Shift) → LongClick (fallback Slash)
//   Shift-owned long hold / claimed hold → dropped (no intent)
//
// All cursor geometry is measured in PLAYER-RELATIVE space (PlayerInput.MouseGesturePosition,
// the cursor's world position at canonical zoom, minus the player's body position). The camera follows the player, so a cursor
// that sits still on screen drifts through world space whenever the player moves —
// measuring swipes in world space made a plain run-and-hold register as a stab in
// the direction of travel, and made the circle accumulator spin without the cursor
// moving. Subtracting the body position each frame keeps the gesture about what the
// hand actually did.
public class InputParser
{
    // Authored in seconds (0.2 s ≈ the original 6 frames at 30 fps); converted to
    // frames per-call at the actual step rate in Detect.
    public const float ClickMaxHoldSeconds    = 0.2f;
    public const float StabSwipeThreshold     = 12f;
    private const float StabSwipeThresholdSq  = StabSwipeThreshold * StabSwipeThreshold;
    // Circle gesture tuning. Circle detection tracks the cumulative signed turning angle
    // of the cursor's own travel tangent (in player-relative world px), so a loop counts
    // regardless of whether the player pressed on the rim, at the centre, or off to the
    // side of their character. MinCircleRadius is kept for tutorial diagram sizing.
    public const float MinCircleRadius        = 16f;
    // 240° (2/3 of a full turn): forgiving for rough or quick mouse circles, yet well
    // past a curved stab swipe or 180° U-turn.
    public const float CircleAngleThreshold   = MathF.PI * 4f / 3f;
    // Minimum cursor travel between tangent samples (filters sub-pixel hand noise).
    public const float MinCircleStep          = 2.5f;
    // Ignore near-180° hairpin reversals (~140° cap) so shaking the mouse straight back
    // and forth never accumulates bogus ±π flips into a fake circle.
    public const float MaxCircleStepTurn      = 2.45f;
    // Minimum total path length and 2D bounding span (world px) so tiny click tremors or
    // 1D wiggles cannot register as a circle.
    public const float MinCirclePathLength    = 34f;
    public const float MinCircleSpan          = 9f;

    // Track the active press so we can measure hold-duration and swipe-distance on release.
    // _activePressMouse is player-relative (mouse world pos − body pos at the press).
    private int     _activePressFrame   = -1;
    private Vector2 _activePressMouse;
    // Was Shift down when this press STARTED? Shift+LMB belongs to the ranged/grab
    // family (Grab, BlockGrab), so a press that opened under Shift
    // must not also emit the bare-LMB drag gestures — see the release-edge comment.
    //
    // Sampled at the press edge, not read at release, because the two differ in the
    // case this exists for: a block throw ends with the player letting go of Shift and
    // LMB together, in whichever order their hand happens to manage. Ownership of a
    // gesture is decided by how it BEGAN.
    private bool    _activePressShift;
    // Set when an action (Burst, TNT, Grab, BlockGrab, DashSlash, Guard) claims the
    // currently-held LMB press so its eventual release emits no Slash/Stab/Circle.
    private bool    _activePressClaimed;

    // Circle accumulators — reset on each press edge; consumed on release.
    private float   _cumAngle;
    private Vector2 _lastDir;
    private bool    _hasLastDir;
    private Vector2 _lastCirclePos;
    private float   _circlePathLen;
    private Vector2 _circleBoundsMin;
    private Vector2 _circleBoundsMax;

    // Idempotency guards. Each release edge happens at most once per frame
    // transition (current up, previous down), but the guard makes the invariant
    // explicit and survives weird transitions like a buffer re-seed.
    private int _lastPressEdgeEmitted = int.MinValue;
    private int _lastClickEmitted     = int.MinValue;
    private int _lastLongClickEmitted = int.MinValue;
    private int _lastStabEmitted      = int.MinValue;
    private int _lastCircleEmitted    = int.MinValue;
    private int _lastJumpEmitted      = int.MinValue;
    private int _lastDashEmitted      = int.MinValue;
    // Shift may land this many frames after Space and still complete the dash chord —
    // pressed "together" by hand is rarely the same frame.
    private const int DashChordGraceFrames = 3;
    // Up hold tracking (movement-side gestures UpPress / UpHold): the frame the
    // current continuous hold began (MinValue when Up is up), whether this hold has
    // emitted its UpHold, and the length + frame of the last hold to end.
    private int  _upHeldSince         = int.MinValue;
    private bool _upHoldEmitted;
    private int  _lastUpHoldFrames;
    private int  _lastUpReleaseFrame  = int.MinValue;

    // Frames Up has been held continuously, counting this one (0 when up).
    public int UpHeldFrames(int currentFrame)
        => _upHeldSince == int.MinValue ? 0 : currentFrame - _upHeldSince + 1;

    // On the frame Up comes up: how many frames that hold lasted. 0 otherwise.
    public int UpReleasedHoldFrames(int currentFrame)
        => _lastUpReleaseFrame == currentFrame ? _lastUpHoldFrames : 0;

    // Mark the currently-held LMB press as already owned by an action (Burst, TNT,
    // Grab, BlockGrab, DashSlash) so releasing LMB later emits no Click/LongClick/Stab/Circle.
    public void ClaimActivePress()
    {
        if (_activePressFrame >= 0) _activePressClaimed = true;
    }

    // Claim only a bare (non-Shift-opened) held LMB press. Used by GuardAction.Enter so
    // cancelling a wind-up charge into Guard suppresses that hold's release without
    // swallowing a Shift+LMB counter tap on a parry-refund re-guard frame.
    public void ClaimBareActivePress()
    {
        if (_activePressFrame >= 0 && !_activePressShift) _activePressClaimed = true;
    }

    // The live LMB press began under Shift, no action owns it, and it has been down too long
    // for its release to be a Click: a hold, not a tap still in progress.
    public bool ShiftPressIsHold(int currentFrame, float dt)
        => _activePressFrame >= 0 && _activePressShift && !_activePressClaimed
        && currentFrame - _activePressFrame > SimFrames.FromSeconds(ClickMaxHoldSeconds, dt);

    // The frame the live Shift+LMB press began, if no action has taken it; -1 otherwise.
    public int UnclaimedShiftPressFrame
        => _activePressFrame >= 0 && _activePressShift && !_activePressClaimed ? _activePressFrame : -1;

    // playerPosition: the player's body position this frame; all cursor geometry is
    // taken relative to it (see class comment).
    public void Detect(Controller controller, IntentBuffer buffer, int currentFrame, float dt,
                       Vector2 playerPosition)
    {
        int clickMaxHoldFrames = SimFrames.FromSeconds(ClickMaxHoldSeconds, dt);
        var cur  = controller.Current;
        var prev = controller.GetPrevious(1);
        // The gesture position, not the aim: a swipe is hand travel, and must not depend on zoom.
        Vector2 mouseRel = cur.MouseGesturePosition - playerPosition;

        // Jump edge — Space just went down. Movement-side intent: jump states Peek
        // this within IntentBuffer.JumpBufferFrames (so a slightly-early press still
        // fires on landing), and guided states (LedgePull) keep it alive until their
        // natural jump point.
        if (cur.Space && !prev.Space && currentFrame > _lastJumpEmitted)
        {
            buffer.Issue(new ActionIntent { Type = IntentType.Jump, IssuedFrame = currentFrame });
            _lastJumpEmitted = currentFrame;
        }

        // Dash chord — Space pressed with Shift held, or Shift pressed just after
        // Space (within DashChordGraceFrames, Space still down). Runs after the Jump
        // edge above so _lastJumpEmitted is this frame's. Space still issues its Jump
        // intent: on the ground the chord is a jump that dashes off the take-off.
        bool spaceEdgeUnderShift = cur.Space && !prev.Space && cur.Shift;
        bool shiftAfterSpace     = cur.Shift && !prev.Shift && cur.Space
                                   && currentFrame - _lastJumpEmitted <= DashChordGraceFrames;
        // Not while a Shift-opened LMB press is still down: that Shift belongs to the
        // grab / block grab being held (GrabAction holds while LMB is down), so Space
        // there is a jump, not a dash. Gated at emission, like the Shift-owned drag
        // gestures below, because movement may not read the action that owns the hold.
        bool shiftOwnedByHold    = _activePressFrame >= 0 && _activePressShift && cur.LeftClick;
        if ((spaceEdgeUnderShift || shiftAfterSpace) && !shiftOwnedByHold
            && currentFrame > _lastDashEmitted)
        {
            buffer.Issue(new ActionIntent { Type = IntentType.Dash, IssuedFrame = currentFrame });
            _lastDashEmitted = currentFrame;
        }

        // Up gestures — movement-side, like Jump. UpPress on the down edge; UpHold
        // once per press when it has been held LedgeAutoPullHoldTime (hold-to-climb);
        // and the hold's length for states that ask "is the press that started me
        // still down?" (UpHeldFrames / UpReleasedHoldFrames).
        if (cur.Up && !prev.Up)
        {
            buffer.Issue(new ActionIntent { Type = IntentType.UpPress, IssuedFrame = currentFrame });
            _upHeldSince   = currentFrame;
            _upHoldEmitted = false;
        }
        else if (!cur.Up && prev.Up && _upHeldSince != int.MinValue)
        {
            _lastUpHoldFrames   = currentFrame - _upHeldSince;
            _lastUpReleaseFrame = currentFrame;
            _upHeldSince        = int.MinValue;
        }
        if (cur.Up && _upHeldSince != int.MinValue && !_upHoldEmitted)
        {
            float holdTime = MovementConfig.Current.LedgeAutoPullHoldTime;
            if (holdTime > 0f && UpHeldFrames(currentFrame) * dt >= holdTime)
            {
                buffer.Issue(new ActionIntent { Type = IntentType.UpHold, IssuedFrame = currentFrame });
                _upHoldEmitted = true;
            }
        }

        // Press edge — LMB just went down. Start tracking the press.
        if (cur.LeftClick && !prev.LeftClick && currentFrame > _lastPressEdgeEmitted)
        {
            buffer.Issue(new ActionIntent { Type = IntentType.PressEdge, IssuedFrame = currentFrame });
            _lastPressEdgeEmitted = currentFrame;
            _activePressFrame     = currentFrame;
            _activePressMouse     = mouseRel;
            _activePressShift     = cur.Shift;
            _activePressClaimed   = false;
            _cumAngle             = 0f;
            _hasLastDir           = false;
            _lastCirclePos        = mouseRel;
            _circlePathLen        = 0f;
            _circleBoundsMin      = mouseRel;
            _circleBoundsMax      = mouseRel;
        }

        // Continuous accumulation while LMB held (or just released this frame).
        // Tracks cumulative signed turning angle of the cursor's travel tangent in
        // player-relative space, plus path length and 2D bounding extent. Works whether
        // the player starts on the circle's rim, orbits the character, or drags out from
        // the centre.
        if (_activePressFrame >= 0 && !_activePressClaimed)
        {
            _circleBoundsMin = Vector2.Min(_circleBoundsMin, mouseRel);
            _circleBoundsMax = Vector2.Max(_circleBoundsMax, mouseRel);
            var step = mouseRel - _lastCirclePos;
            float stepLen = step.Length();
            if (stepLen >= MinCircleStep)
            {
                Vector2 dir = step / stepLen;
                if (_hasLastDir)
                {
                    float cross = _lastDir.X * dir.Y - _lastDir.Y * dir.X;
                    float dot   = _lastDir.X * dir.X + _lastDir.Y * dir.Y;
                    float turn  = MathF.Atan2(cross, dot);
                    if (MathF.Abs(turn) <= MaxCircleStepTurn)
                        _cumAngle += turn;
                }
                _lastDir        = dir;
                _hasLastDir     = true;
                _lastCirclePos  = mouseRel;
                _circlePathLen += stepLen;
            }
        }

        // Release edge — LMB just went up. Classify the gesture and emit one of
        // Circle / Click / Stab / LongClick / nothing.
        if (!cur.LeftClick && prev.LeftClick && _activePressFrame >= 0)
        {
            if (!_activePressClaimed)
            {
                int     holdFrames    = currentFrame - _activePressFrame;
                Vector2 swipe         = mouseRel - _activePressMouse;
                // A Shift-owned press emits Click (short tap) but never Stab, Circle, or
                // LongClick. Short Click is shared (GuardRetaliate on a charged parry),
                // while bare long drags belong to Stab/Circle/Slash and a Shift+LMB hold
                // belongs to the Grab/BlockGrab/Guard family.
                //
                // This has to be suppressed at emission rather than gated in the consuming
                // action, which is what StabAction's `if (ctx.Input.Shift) return false`
                // tried. That check reads Shift at CONSUMPTION time, but intents live in
                // IntentBuffer for MaxAgeFrames (120 ≈ 2 s). So a block throw emitted a Stab
                // on the LMB release, StabAction correctly declined it while Shift was still
                // down — and then the player let go of Shift a few frames later and the
                // still-live intent fired a stab out of nowhere. PulseAction had the same
                // latent bug with Circle and no guard at all.
                bool    bareDrag      = !_activePressShift;
                Vector2 span          = _circleBoundsMax - _circleBoundsMin;
                // Circle wins over Click AND Stab whenever a genuine 2D loop was traced,
                // even on a quick sub-0.2s wrist whip — nobody traces 240°+ on a plain tap.
                bool    holdIsCircle  = bareDrag
                                      && MathF.Abs(_cumAngle) >= CircleAngleThreshold
                                      && _circlePathLen >= MinCirclePathLength
                                      && span.X >= MinCircleSpan
                                      && span.Y >= MinCircleSpan;
                bool    holdIsClick   = holdFrames <= clickMaxHoldFrames && !holdIsCircle;
                bool    holdIsStab    = bareDrag
                                      && holdFrames >  clickMaxHoldFrames
                                      && swipe.LengthSquared() >= StabSwipeThresholdSq
                                      && !holdIsCircle;
                // Long bare press released without tracing a Circle or Stab (and not
                // cancelled into Shift/Guard on the release frame): fall back to a Slash
                // via LongClick so holding slightly too long doesn't drop the attack.
                bool    holdIsLongClick = bareDrag
                                        && !cur.Shift
                                        && holdFrames > clickMaxHoldFrames
                                        && !holdIsCircle
                                        && !holdIsStab;

                if (holdIsCircle && currentFrame > _lastCircleEmitted)
                {
                    buffer.Issue(new ActionIntent
                    {
                        Type        = IntentType.Circle,
                        IssuedFrame = currentFrame,
                    });
                    _lastCircleEmitted = currentFrame;
                }
                else if (holdIsClick && currentFrame > _lastClickEmitted)
                {
                    buffer.Issue(new ActionIntent
                    {
                        Type            = IntentType.Click,
                        IssuedFrame     = currentFrame,
                        OpenedWithShift = _activePressShift,
                    });
                    _lastClickEmitted = currentFrame;
                }
                else if (holdIsStab && currentFrame > _lastStabEmitted)
                {
                    buffer.Issue(new ActionIntent
                    {
                        Type        = IntentType.Stab,
                        IssuedFrame = currentFrame,
                        Direction   = Vector2.Normalize(swipe),
                    });
                    _lastStabEmitted = currentFrame;
                }
                else if (holdIsLongClick && currentFrame > _lastLongClickEmitted)
                {
                    buffer.Issue(new ActionIntent { Type = IntentType.LongClick, IssuedFrame = currentFrame });
                    _lastLongClickEmitted = currentFrame;
                }
            }

            _activePressFrame   = -1;
            _activePressShift   = false;
            _activePressClaimed = false;
        }
    }

    // ── Snapshot/restore (roadmap goal 4 §E) ────────────────────────────────────
    // The parser's whole mutable state is the press-tracking + circle accumulators +
    // idempotency guards. All value types, captured into a flat struct.
    public InputParserState Capture() => new()
    {
        ActivePressFrame     = _activePressFrame,
        ActivePressMouse     = _activePressMouse,
        ActivePressShift     = _activePressShift,
        ActivePressClaimed   = _activePressClaimed,
        CumAngle             = _cumAngle,
        LastDir              = _lastDir,
        HasLastDir           = _hasLastDir,
        LastCirclePos        = _lastCirclePos,
        CirclePathLen        = _circlePathLen,
        CircleBoundsMin      = _circleBoundsMin,
        CircleBoundsMax      = _circleBoundsMax,
        LastPressEdgeEmitted = _lastPressEdgeEmitted,
        LastClickEmitted     = _lastClickEmitted,
        LastLongClickEmitted = _lastLongClickEmitted,
        LastStabEmitted      = _lastStabEmitted,
        LastCircleEmitted    = _lastCircleEmitted,
        LastJumpEmitted      = _lastJumpEmitted,
        LastDashEmitted      = _lastDashEmitted,
        UpHeldSince          = _upHeldSince,
        UpHoldEmitted        = _upHoldEmitted,
        LastUpHoldFrames     = _lastUpHoldFrames,
        LastUpReleaseFrame   = _lastUpReleaseFrame,
    };

    public void Restore(in InputParserState s)
    {
        _activePressFrame     = s.ActivePressFrame;
        _activePressMouse     = s.ActivePressMouse;
        _activePressShift     = s.ActivePressShift;
        _activePressClaimed   = s.ActivePressClaimed;
        _cumAngle             = s.CumAngle;
        _lastDir              = s.LastDir;
        _hasLastDir           = s.HasLastDir;
        _lastCirclePos        = s.LastCirclePos;
        _circlePathLen        = s.CirclePathLen;
        _circleBoundsMin      = s.CircleBoundsMin;
        _circleBoundsMax      = s.CircleBoundsMax;
        _lastPressEdgeEmitted = s.LastPressEdgeEmitted;
        _lastClickEmitted     = s.LastClickEmitted;
        _lastLongClickEmitted = s.LastLongClickEmitted;
        _lastStabEmitted      = s.LastStabEmitted;
        _lastCircleEmitted    = s.LastCircleEmitted;
        _lastJumpEmitted      = s.LastJumpEmitted;
        _lastDashEmitted      = s.LastDashEmitted;
        _upHeldSince          = s.UpHeldSince;
        _upHoldEmitted        = s.UpHoldEmitted;
        _lastUpHoldFrames     = s.LastUpHoldFrames;
        _lastUpReleaseFrame   = s.LastUpReleaseFrame;
    }
}

// Flat snapshot of InputParser's mutable fields (roadmap goal 4 §E).
public struct InputParserState
{
    public int     ActivePressFrame;
    public Vector2 ActivePressMouse;
    public bool    ActivePressShift;
    public bool    ActivePressClaimed;
    public float   CumAngle;
    public Vector2 LastDir;
    public bool    HasLastDir;
    public Vector2 LastCirclePos;
    public float   CirclePathLen;
    public Vector2 CircleBoundsMin;
    public Vector2 CircleBoundsMax;
    public int     LastPressEdgeEmitted;
    public int     LastClickEmitted;
    public int     LastLongClickEmitted;
    public int     LastStabEmitted;
    public int     LastCircleEmitted;
    public int     LastJumpEmitted;
    public int     LastDashEmitted;
    public int     UpHeldSince;
    public bool    UpHoldEmitted;
    public int     LastUpHoldFrames;
    public int     LastUpReleaseFrame;
}
