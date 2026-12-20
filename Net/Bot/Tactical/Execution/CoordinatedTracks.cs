using System;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// ── Synchronized Move Tracks ─────────────────────────────────────────────────

// Reverse Aerial Rush (RAR): brief 2-frame tap away (-toward) on the ground to flip Facing
// so our back faces the opponent, jumps without flipping facing back, then holds toward in
// mid-air to drift right into AirWhipKick's tipper band (32..50 px, |dy| <= 28 px).
public sealed class RarHopMoveTrack : IMoveTrack
{
    public string Name => nameof(RarHopMoveTrack);

    public float TipperMinPx    = 26f;
    public float TipperMaxPx    = 52f;
    public float IdealGapPx     = 42f;
    public float MaxDyPx        = 24f;
    public int   JumpHoldFrames = 7;   // Short hop keeps hip aligned with AirWhipKick's 3-4.2 px capsule!
    public int   MaxFrames      = 45;

    private int  _t;
    private int  _turnFrames;
    private int  _jumpHold;
    private bool _tookOff;

    public void Begin(BotContext ctx)
    {
        _t          = 0;
        _turnFrames = 0;
        _tookOff    = !ctx.View.Grounded;
        // If already airborne on entry, mark jump hold complete so we NEVER burn double jump!
        _jumpHold   = _tookOff ? JumpHoldFrames : 0;
    }

    public bool InEnvelope(BotContext ctx)
    {
        var v = ctx.View;
        if (v.Grounded || v.Facing == v.Toward) return false;
        // Lead AirWhipKick's 5-frame startup to verify future active-capsule overlap (including TipperMinPx!).
        float tLead = 5f * Simulation.FixedDt;
        var selfAtActive = v.Me + v.MyVel * tLead + new Vector2(0f, 0.5f * 600f * tLead * tLead);
        var oppAtActive  = ctx.Sense.Predicted(v, 5f);
        float predAdx    = MathF.Abs(oppAtActive.X - selfAtActive.X);
        float predHipDy  = MathF.Abs(oppAtActive.Y - (selfAtActive.Y + 10f));
        return predAdx >= TipperMinPx && predAdx <= TipperMaxPx && predHipDy <= MaxDyPx;
    }

    public int FramesToEnvelope(BotContext ctx)
    {
        var v = ctx.View;
        if (InEnvelope(ctx)) return 0;
        if (MathF.Abs(v.Dy) > 68f) return -1;

        float adx = MathF.Abs(v.Dx);
        float closing = Math.Clamp(ctx.Sense.Closing(v), -45f, 80f);

        if (!v.Grounded)
        {
            if (v.Facing == v.Toward)
            {
                // Airborne facing toward them: only recoverable if we're actively crossing past them.
                float forwardSpd = v.MyVel.X * v.Toward;
                if (adx > 30f || forwardSpd < 15f) return -1;
                return Math.Clamp((int)MathF.Ceiling(adx / MathF.Max(20f, forwardSpd) * 60f), 1, 20);
            }

            // Back is already turned to the opponent.
            if (adx <= TipperMaxPx)
            {
                // Waiting on vertical alignment (don't chase if already falling past them).
                if (v.Dy < -MaxDyPx && v.MyVel.Y > 0f) return -1;
                float dyGap = MathF.Max(0f, MathF.Abs(v.Dy) - MaxDyPx);
                return Math.Clamp((int)MathF.Ceiling(dyGap / 60f * 60f), 1, 16);
            }

            float gap = adx - IdealGapPx;
            float airClose = MathF.Max(30f, v.MyVel.X * v.Toward * 0.5f + 42f + closing);
            int eta = (int)MathF.Ceiling(gap / airClose * 60f);
            return eta <= 24 ? eta : -1;
        }

        // Grounded: turnaround (0..2f) + jump takeoff (~3f) + horizontal drift to tipper.
        int turn    = v.Facing == v.Toward ? 2 : 0;
        int takeoff = 3;
        float gapG  = MathF.Max(0f, adx - IdealGapPx);
        float speed = 52f + closing;
        if (speed <= 12f && gapG > 10f) return -1;
        int close = gapG <= 0f ? 0 : (int)MathF.Ceiling(gapG / MathF.Max(20f, speed) * 60f);
        int total = turn + takeoff + close;
        return total <= 32 ? total : -1;
    }

    public bool Step(BotContext ctx, ref PlayerInput input)
    {
        var v = ctx.View;
        _t++;
        if (_t > MaxFrames) return false;

        if (!_tookOff)
        {
            if (!v.Grounded)
            {
                _tookOff = true;
            }
            else
            {
                // Step 1: brief away-tap on the ground and CONFIRM Facing flipped to -v.Toward before jumping!
                if (v.Facing == v.Toward)
                {
                    if (_turnFrames >= 4) return false; // couldn't flip facing cleanly
                    BotInput.Move(ref input, -v.Toward);
                    _turnFrames++;
                    return true;
                }

                // Step 2: take off with neutral horizontal so ground Facing stays flipped (-v.Toward)
                // until IsGrounded clears (PlayerCharacter updates Facing whenever IsGrounded && horiz != 0).
                input.Space = true;
                _jumpHold++;
                return _jumpHold <= 8;
            }
        }

        // Airborne: landed -> end track.
        if (v.Grounded && _t > 6) return false;

        if (_jumpHold < JumpHoldFrames)
        {
            input.Space = true;
            _jumpHold++;
        }

        // Drift horizontally into the sweet-spot tipper band with back turned.
        float adx = MathF.Abs(v.Dx);
        if (adx > IdealGapPx - 4f)
            BotInput.Move(ref input, v.Toward);
        else if (adx < TipperMinPx - 14f)
            BotInput.Move(ref input, -v.Toward);

        return true;
    }
}

// Reaches AirHammerAction height (v.Dy >= 30 px above target, |v.Dx| <= 24 px) even from flat
// ground using a full hop + 2-frame release + double jump while steering over TargetPos.X
// (or a single hop when already on elevated terrain).
public sealed class DoubleJumpApexMoveTrack : IMoveTrack
{
    public string Name => nameof(DoubleJumpApexMoveTrack);

    public float MinAbovePx       = 30f;
    public float MaxAbovePx       = 108f;
    public float AlignXPx         = 24f;
    public int   FirstJumpFrames  = 16;
    public int   ReleaseFrames    = 2;
    public int   DoubleJumpFrames = 14;
    public int   MaxFrames        = 60;

    private enum Phase : byte { FirstJump, Release, DoubleJump, Glide }

    private Phase _phase;
    private int   _t;
    private int   _phaseT;
    private bool  _needDoubleJump;
    private bool  _leftGround;

    public void Begin(BotContext ctx)
    {
        var v = ctx.View;
        _t              = 0;
        _phaseT         = 0;
        _leftGround     = !v.Grounded;
        _needDoubleJump = v.Dy < 18f;

        if (v.Grounded && v.Dy >= 30f)
            // Already well above opponent on a cliff/ledge: walk off into Glide instead of jumping way too high!
            _phase = Phase.Glide;
        else if (v.Grounded)
            _phase = Phase.FirstJump;
        else if (v.Dy >= MinAbovePx - 2f || v.Self.Abilities.HasDoubleJumped)
            _phase = Phase.Glide;
        else
            _phase = v.Previous.Space ? Phase.Release : Phase.DoubleJump;
    }

    public bool InEnvelope(BotContext ctx)
    {
        var v = ctx.View;
        return !v.Grounded
            && v.Dy >= MinAbovePx
            && v.Dy <= MaxAbovePx
            && MathF.Abs(v.Dx) <= AlignXPx;
    }

    public int FramesToEnvelope(BotContext ctx)
    {
        var v = ctx.View;
        if (InEnvelope(ctx)) return 0;

        float hGap   = MathF.Max(0f, MathF.Abs(v.Dx) - (AlignXPx - 4f));
        int hFrames  = (int)MathF.Ceiling(hGap / 52f * 60f);
        int vFrames;

        if (v.Dy >= MinAbovePx)
        {
            if (!v.Grounded && v.Dy < MinAbovePx + 4f && v.MyVel.Y > 85f)
                return -1; // falling out of height window before horizontal align
            vFrames = v.Grounded ? 3 : 0;
        }
        else
        {
            float climb = MinAbovePx + 2f - v.Dy;
            if (!v.Grounded)
            {
                if (v.Self.Abilities.HasDoubleJumped)
                {
                    float maxRise = v.MyVel.Y < 0f ? (v.MyVel.Y * v.MyVel.Y) / (2f * Simulation.WorldGravityY) : 0f;
                    if (climb > maxRise + 4f) return -1;
                    vFrames = (int)MathF.Ceiling(climb / MathF.Max(45f, -v.MyVel.Y) * 60f);
                }
                else
                {
                    int remFirst = _phase == Phase.FirstJump ? Math.Max(0, FirstJumpFrames - _phaseT) : 0;
                    int rel      = _phase == Phase.FirstJump ? ReleaseFrames : (_phase == Phase.Release ? Math.Max(0, ReleaseFrames - _phaseT) : 0);
                    int djRise   = Math.Clamp((int)MathF.Ceiling(climb / 145f * 60f), 4, DoubleJumpFrames);
                    vFrames      = remFirst + rel + djRise;
                }
            }
            else
            {
                // Flat ground needs hop + release + double jump (~22f to reach Dy >= 30);
                // elevated ledge needs only a single hop (~10f).
                vFrames = v.Dy < 18f ? 22 : 10;
            }
        }

        int eta = Math.Max(hFrames, vFrames);
        // When a double jump is required, keep ETA above StabGesture.HoldFrames until HasDoubleJumped
        // is confirmed so the double jump never interrupts/consumes the AirHammer charge!
        if (_needDoubleJump && !v.Self.Abilities.HasDoubleJumped)
            eta = Math.Max(eta, StabGesture.HoldFrames + 2);
        return eta <= 44 ? eta : -1;
    }

    public bool Step(BotContext ctx, ref PlayerInput input)
    {
        var v = ctx.View;
        _t++;
        _phaseT++;
        if (_t > MaxFrames) return false;

        if (!v.Grounded) _leftGround = true;

        // Always steer horizontally over the target.
        if (MathF.Abs(v.Dx) > 4f)
            BotInput.Move(ref input, v.Toward);

        switch (_phase)
        {
            case Phase.FirstJump:
                input.Space = true;
                if (v.Grounded && _t > 8) return false; // failed takeoff
                if (_needDoubleJump && _leftGround && _phaseT >= FirstJumpFrames)
                {
                    _phase  = Phase.Release;
                    _phaseT = 0;
                }
                else if (!_needDoubleJump && _leftGround && (_phaseT >= FirstJumpFrames || v.Dy >= MinAbovePx + 8f))
                {
                    _phase  = Phase.Glide;
                    _phaseT = 0;
                }
                return true;

            case Phase.Release:
                input.Space = false;
                if (v.Grounded && _t > 8) return false;
                if (_phaseT >= ReleaseFrames)
                {
                    _phase  = Phase.DoubleJump;
                    _phaseT = 0;
                }
                return true;

            case Phase.DoubleJump:
                if (v.Grounded && _t > 8) return false;
                if (v.Self.Abilities.HasDoubleJumped && _phaseT == 1)
                {
                    _phase  = Phase.Glide;
                    _phaseT = 0;
                    return true;
                }
                input.Space = true;
                if (_phaseT >= DoubleJumpFrames || v.Dy >= MaxAbovePx - 12f)
                {
                    _phase  = Phase.Glide;
                    _phaseT = 0;
                }
                return true;

            case Phase.Glide:
            default:
                if (_leftGround && v.Grounded && _t > 8) return false;
                if (v.Dy < 10f && v.MyVel.Y > 45f) return false; // fell below slam envelope
                return true;
        }
    }
}

// Jumps toward and past a guarding/cornering opponent (using double jump or air dash if needed
// to clear their head), flipping sides to reclaim center stage or set up a cross-up AirWhipKick
// or DownAir.
public sealed class CrossUpMoveTrack : IMoveTrack
{
    public string Name => nameof(CrossUpMoveTrack);

    public bool UseAirDash      = true;
    public bool TargetOverhead; // false = cross past them (AirWhipKick / escape), true = overhead cone (DownAir)
    public int  JumpHoldFrames  = 14;
    public int  MaxFrames       = 48;

    private int  _crossDir;
    private int  _t;
    private int  _jumpHold;
    private int  _releaseT;
    private bool _leftGround;
    private bool _didDoubleJump;
    private bool _didAirDash;

    public CrossUpMoveTrack(bool targetOverhead = false, bool useAirDash = true)
    {
        TargetOverhead = targetOverhead;
        UseAirDash     = useAirDash;
    }

    public void Begin(BotContext ctx)
    {
        _crossDir      = ctx.View.Toward;
        _t             = 0;
        _jumpHold      = 0;
        _releaseT      = 0;
        _leftGround    = !ctx.View.Grounded;
        _didDoubleJump = false;
        _didAirDash    = false;
    }

    public bool InEnvelope(BotContext ctx)
    {
        var v = ctx.View;
        if (v.Grounded) return false;

        if (TargetOverhead)
            return DownAirActTrack.InDownAirCone(v);

        // Crossed to the far side of the opponent with our back turned to them (Facing == _crossDir != v.Toward).
        float past = (v.Me.X - v.TargetPos.X) * _crossDir;
        return past >= 8f && past <= 52f && v.Facing != v.Toward && MathF.Abs(v.Dy) <= 34f;
    }

    public int FramesToEnvelope(BotContext ctx)
    {
        var v = ctx.View;
        if (InEnvelope(ctx)) return 0;

        float past = (v.Me.X - v.TargetPos.X) * _crossDir;
        if (!TargetOverhead && past > 56f) return -1;
        if (TargetOverhead && past > 28f)  return -1;

        float targetPast = TargetOverhead ? 0f : 22f;
        float remX = MathF.Max(0f, targetPast - past);
        float spd  = MathF.Max(46f, v.MyVel.X * _crossDir);
        int frames = (int)MathF.Ceiling(remX / spd * 60f) + (v.Grounded ? 3 : 0);
        // Allow up to 54f so resting 18..40 px cross-ups aren't rejected immediately after jumping!
        return frames <= 54 ? frames : -1;
    }

    public bool Step(BotContext ctx, ref PlayerInput input)
    {
        var v = ctx.View;
        _t++;
        if (_t > MaxFrames) return false;
        // Verify reachability BEFORE emitting Space on frame 1 so rejected cross-ups never jump!
        if (_t == 1 && FramesToEnvelope(ctx) < 0) return false;

        BotInput.Move(ref input, _crossDir);

        if (!_leftGround)
        {
            if (!v.Grounded)
            {
                _leftGround = true;
            }
            else
            {
                input.Space = true;
                _jumpHold++;
                return _jumpHold <= 8;
            }
        }

        if (v.Grounded && _t > 6) return false;

        if (_jumpHold < JumpHoldFrames)
        {
            input.Space = true;
            _jumpHold++;
            return true;
        }

        float past = (v.Me.X - v.TargetPos.X) * _crossDir;
        bool stillClearing = past < 6f && v.Dy < 20f;
        if (!stillClearing) return true;

        if (_releaseT < 2)
        {
            _releaseT++;
            return true;
        }

        if (!_didDoubleJump && !v.Self.Abilities.HasDoubleJumped && !v.Previous.Space)
        {
            input.Space    = true;
            _didDoubleJump = true;
            _jumpHold      = JumpHoldFrames - 10;
            return true;
        }

        if (UseAirDash && !_didAirDash && !v.Self.Abilities.HasDashed && !v.Previous.Space && v.MyVel.Y > -15f)
        {
            var aimDir = Vector2.Normalize(new Vector2(_crossDir, -0.35f));
            input.MouseWorldPosition = v.Me + aimDir * 100f;
            input.Space  = true;
            input.Shift  = true;
            _didAirDash  = true;
        }

        return true;
    }
}

// ── Synchronized Act Tracks ──────────────────────────────────────────────────

// Shared silent bailout helper for StabGesture-based air tracks: parks the cursor back at
// v.Me on LMB release so swipe distance < 12 px (no Stab intent), and suppresses LongClick
// when airborne without Space so the bot cancels with zero whiff-lag.
internal static class AirStabBailout
{
    public static void ReleaseCleanly(BotView v, ref PlayerInput input, int heldFrames)
    {
        input.LeftClick          = false;
        input.MouseWorldPosition = v.Me;
        if (heldFrames > 12 && !v.Grounded && !input.Space)
            input.Shift = true;
    }
}

// Synchronized AirWhipKick track: overlaps 14-frame StabGesture hold during jump ascent and
// releases a strictly backward horizontal swipe (intent.Direction.X * facing < 0) at the
// tipper envelope, or bails out cleanly by recentering the cursor on release.
public sealed class AirWhipKickActTrack : IActTrack
{
    public string Name => nameof(AirWhipKickActTrack);
    public bool IsAttack => true;
    public int ChargeLeadFrames => StabGesture.HoldFrames;
    public bool CompletedSuccessfully { get; private set; }

    public int MaxExtraHoldFrames = 8;

    private int _gi;
    private int _extraHold;
    private int _facing;

    public bool CanStillConnect(BotContext ctx)
    {
        var v = ctx.View;
        var c = v.Self.Combat;
        if (c.HitstunActive || c.StunActive || c.GrabbedActive) return false;
        if (MathF.Abs(v.Dx) > 84f || MathF.Abs(v.Dy) > 58f) return false;
        if (_gi > 4 && v.Grounded) return false;
        return true;
    }

    public void Begin(BotContext ctx)
    {
        _gi        = 0;
        _extraHold = 0;
        _facing    = ctx.View.Facing == 0 ? 1 : ctx.View.Facing;
        CompletedSuccessfully = false;
    }

    public bool Step(BotContext ctx, bool releaseNow, ref PlayerInput input)
    {
        var v = ctx.View;
        int facing = v.Facing == 0 ? _facing : v.Facing;
        _facing = facing;

        // Aim strictly backward from predicted hip origin (+10 px Y) toward predicted hurtbox at
        // active frame (~5f), clamped to ±0.40 slope (inside AirWhipKick's ±0.44 rad cone).
        var oppAtActive = ctx.Sense.Predicted(v, 5f);
        float tLead     = 5f * Simulation.FixedDt;
        var hipAtActive = v.Me + v.MyVel * tLead + new Vector2(0f, 10f + 0.5f * 600f * tLead * tLead);
        float slope     = Math.Clamp((oppAtActive.Y - hipAtActive.Y) / MathF.Max(28f, MathF.Abs(oppAtActive.X - hipAtActive.X)), -0.38f, 0.38f);
        var dir         = Vector2.Normalize(new Vector2(-facing, slope));

        // Never release before HoldFrames (14f), or InputParser will emit a plain Click/Slash.
        if (_gi < StabGesture.HoldFrames)
        {
            StabGesture.Drive(v, ref input, _gi, dir);
            _gi++;
            return true;
        }

        // Wait up to MaxExtraHoldFrames for MoveTrack to enter the envelope.
        if (!releaseNow && _extraHold < MaxExtraHoldFrames)
        {
            input.LeftClick          = true;
            input.MouseWorldPosition = v.Me + dir * StabGesture.SwipePx;
            _extraHold++;
            return true;
        }

        // Release if airborne with back turned and still able to connect; otherwise bail cleanly.
        if (!v.Grounded && v.Facing != v.Toward && CanStillConnect(ctx))
        {
            StabGesture.Drive(v, ref input, StabGesture.HoldFrames, dir);
            CompletedSuccessfully = true;
            return false;
        }

        AirStabBailout.ReleaseCleanly(v, ref input, _gi + _extraHold);
        CompletedSuccessfully = false;
        return false;
    }

    public void Abort(BotContext ctx, ref PlayerInput input)
    {
        CompletedSuccessfully = false;
        AirStabBailout.ReleaseCleanly(ctx.View, ref input, _gi + _extraHold);
    }
}

// Synchronized AirHammerAction track: overlaps 14-frame downward StabGesture hold during
// double-jump ascent and releases straight down (Vector2.UnitY, within ±30°) at apex, or
// bails out cleanly by recentering the cursor on release.
public sealed class AirHammerActTrack : IActTrack
{
    public string Name => nameof(AirHammerActTrack);
    public bool IsAttack => true;
    public int ChargeLeadFrames => StabGesture.HoldFrames;
    public bool CompletedSuccessfully { get; private set; }

    public int MaxExtraHoldFrames = 8;

    private int _gi;
    private int _extraHold;

    public bool CanStillConnect(BotContext ctx)
    {
        var v = ctx.View;
        var c = v.Self.Combat;
        if (c.HitstunActive || c.StunActive || c.GrabbedActive) return false;
        if (MathF.Abs(v.Dx) > 58f || v.Dy < -52f || v.Dy > 120f) return false;
        if (_gi > 4 && v.Grounded) return false;
        return true;
    }

    public void Begin(BotContext ctx)
    {
        _gi        = 0;
        _extraHold = 0;
        CompletedSuccessfully = false;
    }

    public bool Step(BotContext ctx, bool releaseNow, ref PlayerInput input)
    {
        var v = ctx.View;

        if (_gi < StabGesture.HoldFrames)
        {
            StabGesture.Drive(v, ref input, _gi, Vector2.UnitY);
            _gi++;
            return true;
        }

        if (!releaseNow && _extraHold < MaxExtraHoldFrames)
        {
            input.LeftClick          = true;
            input.MouseWorldPosition = v.Me + Vector2.UnitY * StabGesture.SwipePx;
            _extraHold++;
            return true;
        }

        if (!v.Grounded && v.Dy >= 20f && MathF.Abs(v.Dx) <= 34f && CanStillConnect(ctx))
        {
            StabGesture.Drive(v, ref input, StabGesture.HoldFrames, Vector2.UnitY);
            CompletedSuccessfully = true;
            return false;
        }

        AirStabBailout.ReleaseCleanly(v, ref input, _gi + _extraHold);
        CompletedSuccessfully = false;
        return false;
    }

    public void Abort(BotContext ctx, ref PlayerInput input)
    {
        CompletedSuccessfully = false;
        AirStabBailout.ReleaseCleanly(ctx.View, ref input, _gi + _extraHold);
    }
}

// Synchronized DownAirSlash track: zero charge lead; clicks LMB with cursor straight down
// (v.Me + (0, 100)) as soon as the opponent enters DownAirSlash's cone.
public sealed class DownAirActTrack : IActTrack
{
    public string Name => nameof(DownAirActTrack);
    public bool IsAttack => true;
    public int ChargeLeadFrames => 0;
    public bool CompletedSuccessfully { get; private set; }

    private bool _clicked;
    private int  _waitFrames;

    public static bool InDownAirCone(BotView v)
        => !v.Grounded
        && v.Dy >= 12f
        && v.Dy <= 46f
        && MathF.Abs(v.Dx) <= 0.5f * v.Dy + 6f;

    // Leads DownAirSlash's 10-frame startup (active frames 10..13) using predicted relative position 8f ahead.
    public static bool InPredictedDownAirCone(BotView v, ApexSense s)
    {
        if (v.Grounded) return false;
        if (InDownAirCone(v)) return true;
        float tLead = 8f * Simulation.FixedDt;
        var selfPred = v.Me + v.MyVel * tLead + new Vector2(0f, 0.5f * 600f * tLead * tLead);
        var oppPred  = s.Predicted(v, 8f);
        float dy = oppPred.Y - selfPred.Y;
        float dx = MathF.Abs(oppPred.X - selfPred.X);
        return dy >= 12f && dy <= 44f && dx <= 0.45f * dy + 6f;
    }

    public bool CanStillConnect(BotContext ctx)
    {
        var v = ctx.View;
        var c = v.Self.Combat;
        if (c.HitstunActive || c.StunActive || c.GrabbedActive) return false;
        return MathF.Abs(v.Dx) <= 52f && v.Dy >= -24f && v.Dy <= 68f;
    }

    public void Begin(BotContext ctx)
    {
        _clicked    = false;
        _waitFrames = 0;
        CompletedSuccessfully = false;
    }

    public bool Step(BotContext ctx, bool releaseNow, ref PlayerInput input)
    {
        var v = ctx.View;

        if (_clicked)
        {
            // Release frame completes the short Click intent with downward aim.
            input.LeftClick          = false;
            input.MouseWorldPosition = v.Me + new Vector2(0f, 100f);
            CompletedSuccessfully    = true;
            return false;
        }

        if (InPredictedDownAirCone(v, ctx.Sense))
        {
            input.MouseWorldPosition = v.Me + new Vector2(0f, 100f);
            input.LeftClick          = true;
            _clicked                 = true;
            return true;
        }

        if (v.Grounded || (releaseNow && ++_waitFrames > 6))
        {
            CompletedSuccessfully = false;
            return false;
        }

        return true;
    }

    public void Abort(BotContext ctx, ref PlayerInput input)
    {
        input.LeftClick       = false;
        CompletedSuccessfully = false;
    }
}
