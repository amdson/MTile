using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// ── Parry + Counter (melee reactions, reads, dash-ins, AND aged spitter shots) ─────────
public sealed class ApexParry : BotManeuver
{
    private readonly ApexSense _s;
    public ApexParry(ApexSense s) => _s = s;

    private enum Phase { Guard, Retaliate }
    private Phase   _phase;
    private int     _t, _hold, _sinceClick, _cooldown = 10;
    private bool    _read, _isSpit;
    private Vector2 _aim;

    public override int  Cooldown       => _cooldown;
    public override bool OwnsLocomotion => true;

    private static int Startup(string a) => a switch
    {
        "StabAction"      => 11,
        "AirHammerAction" => 15,
        "PulseAction"     => 12,
        "DashSlash"       => 8,
        "CrouchSlash"     => 7,
        "GroundSlash3"    => 7,
        "AirWhipKick"     => 6,
        "BurstAction"     => 6,
        "AirSlash1"       => 6,
        _                 => 5,
    };

    public override float Score(BotView v)
    {
        if (!v.Grounded) return 0f;
        var c = v.Self.Combat;
        if (c.GuardBroken || c.GuardOnCooldown(v.SelfFrame) || c.GrabbedActive) return 0f;
        if (c.GuardCharged && v.Dist <= 68f) return 2.2f;   // spend banked counter

        // 1. Incoming opposing projectile (spitter shot OR thrown clod, seen >= 6f, arriving
        //    within the 7f perfect-parry window -> 0 damage, 0 knockback!).
        if (_s.IncomingProj != null && _s.ProjEtaFrames <= 6.5f)
            return 2.05f;

        float dist = v.Dist;
        string a   = _s.Action;

        // 2. Visible melee attack (never guard GrabAction — grabs beat guard).
        if (_s.TargetAttacking && a != "GrabAction")
        {
            int remaining = Startup(a) - (_s.ActionAge + ApexSense.ReactionFrames);
            float reach   = a == "StabAction" ? 105f : a == "PulseAction" ? 82f : a == "AirHammerAction" ? 82f : 66f;
            if (dist <= reach && remaining >= -1 && remaining <= 7) return 2.0f;
            if (a == "PulseAction" && dist < 74f && _s.ActionAge + ApexSense.ReactionFrames < 30) return 2.0f;
            // Follow-up slash in a ground string (S1 -> S2 -> S3).
            if ((a == "GroundSlash1" || a == "GroundSlash2") && dist < 60f && _s.ActionAge < 7) return 1.85f;
        }

        // 3. Opponent dashing straight into melee.
        if (_s.TargetDashing && !_s.TargetHelpless)
        {
            var now = _s.Predicted(v);
            float closing = _s.Closing(v);
            float d = Vector2.Distance(now, v.Me);
            if (closing > 100f && d < 150f && (d - 48f) / closing * 60f <= 7f) return 1.95f;
        }

        // 4. Stuck in our own recovery tail with opponent close and not recovering: hold guard!
        if (!_s.TargetAttacking && !_s.TargetHelpless && !_s.TargetRecovering && _s.TargetGrounded)
        {
            var now = _s.Predicted(v);
            float gapNow  = MathF.Abs(now.X - v.Me.X);
            float closing = _s.Closing(v);
            bool myTail   = v.Self.CurrentActionName == "RecoveryAction"
                            && !v.Self.CurrentActionVars.Charging
                            && v.FramesSinceAttack < 36;
            if (myTail && gapNow < 58f && MathF.Abs(v.Dy) < 28f && (closing > 10f || gapNow < 42f))
                return 1.75f;

            // Aggressive opponent walking into slash range: short read parry.
            if (closing > 25f && gapNow < 54f && gapNow > 34f && MathF.Abs(v.Dy) < 24f && _s.Aggression > 0.7f)
                return 1.15f;
        }
        return 0f;
    }

    public override void Begin(BotView v)
    {
        _t = 0; _sinceClick = 99;
        _phase  = v.Self.Combat.GuardCharged ? Phase.Retaliate : Phase.Guard;
        _isSpit = _s.IncomingProj != null && _s.ProjEtaFrames <= 6.5f && !_s.TargetAttacking;
        _read   = !_s.TargetAttacking && !_isSpit && !_s.TargetDashing;
        _aim    = _isSpit ? _s.ProjOrigin : _s.TargetPos;
        _hold   = _isSpit ? 10 : _read ? 10 : 15;
        _cooldown = _isSpit ? 3 : _read ? 20 : 6;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        var c = v.Self.Combat;
        if (_phase == Phase.Guard)
        {
            if (c.GuardCharged)
            {
                if (v.Dist <= 68f) { _phase = Phase.Retaliate; _t = 0; return Step(v, ref input); }
                return false;   // parried a ranged shot: bank the charge and resume play
            }
            if (_isSpit && _s.IncomingProj != null) _aim = _s.ProjOrigin;
            else if (!_isSpit) _aim = _s.TargetPos;

            input.MouseWorldPosition = _aim;
            input.Shift = true;
            BotInput.Move(ref input, 0);
            _t++;
            if (_t > 3 && !c.GuardActive) return false;
            if (_isSpit && _s.IncomingProj == null && _t > 2) return false;
            if (_read && _s.TargetAttacking && _t < 7) _hold = Math.Max(_hold, _t + 9);
            return _t < _hold;
        }

        // Retaliate: release Shift, close to counter reach and tap LMB (0.60 HP fast slash).
        if (!c.GuardCharged) return false;
        input.MouseWorldPosition = _s.Predicted(v);
        float adx = MathF.Abs(v.Dx);
        if (adx > 46f || v.Facing != v.Toward) BotInput.Move(ref input, v.Toward);
        _sinceClick++;
        if (adx <= 60f && _sinceClick >= 5) { input.LeftClick = true; _sinceClick = 0; }
        _t++;
        return _t < 30 && adx < 85f;
    }
}

// ── CrouchSlash: Apex's primary melee weapon ───────────────────────────────────────────
// 0.40 HP (vs S1's 0.25 HP), 1.45x reach (~75 px centre-to-centre vs S1's ~54 px),
// 7f startup, 6f hit-lag / 9f whiff-lag (virtually unpunishable!), StrikeSpeed 200
// (breaks S3 armor), AND one-shots opposing spikes (0.40 >= TileSpikeWear.Toughness 0.35).
public sealed class ApexCrouchSlash : BotManeuver
{
    public override bool IsAttack => true;
    private readonly ApexSense _s;
    public ApexCrouchSlash(ApexSense s) => _s = s;

    public float MaxReach = 70f;
    private int _t, _phase;   // 0 = face/crouch, 1 = click, 2 = release

    public override int  Cooldown       => 4;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || !ApexSense.CanAttack(v, early: 2)) return 0f;
        var pred = _s.Predicted(v, 5f);
        float adx = MathF.Abs(pred.X - v.Me.X);
        float dy  = pred.Y - v.Me.Y;
        if (adx > MaxReach || dy < -26f || dy > 32f) return 0f;
        // Against a live guard at grab range, let ApexGrab win; outside grab range, Stab beats guard.
        if (_s.TargetGuarding && adx < 38f) return 0.4f;
        if (_s.TargetHelpless || _s.TargetRecovering) return 1.65f;
        // Sweet tip range (46..70 px): outranges every standing slash in the game!
        if (adx >= 44f) return 1.50f;
        return 1.35f;
    }

    public override void Begin(BotView v) { _t = 0; _phase = 0; }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _t++;
        var pred = _s.Predicted(v, 4f);
        int dir = pred.X >= v.Me.X ? 1 : -1;
        input.MouseWorldPosition = pred;

        if (_phase == 0)
        {
            // Face the opponent first if needed (takes 1 frame), then hold Down to enter CrouchedState.
            if (v.Facing != dir && _t == 1)
            {
                BotInput.Move(ref input, dir);
                input.Down = true;
                return true;
            }
            BotInput.Move(ref input, 0);
            input.Down = true;
            if (v.Self.CurrentStateName == "CrouchedState")
            {
                // Fire the Click press right now while crouched!
                input.LeftClick = true;
                _phase = 1;
                return true;
            }
            return _t <= 5;
        }
        if (_phase == 1)
        {
            // Release LMB while STILL crouched -> Click intent fires CrouchSlash!
            BotInput.Move(ref input, 0);
            input.Down = true;
            input.LeftClick = false;
            _phase = 2;
            return true;
        }
        return false;
    }
}

// ── Armored Stab & Sweet-Spot Charged Stab ─────────────────────────────────────────────
// Regular stab: 0.90 HP, armored wind-up, beats held guard, massive launch (380 strike
// speed, 100 decay, 4x wall-break mass -> wall/spike slam bonus!).
// Sweet-spot charged stab (released during RecoveryAction.InSweetSpot, 1.0..1.1s):
// 2.34 HP + 2.5x knockback -> devastating finisher & anti-approach wall!
public sealed class ApexStab : BotManeuver
{
    public override bool IsAttack => true;
    private readonly ApexSense _s;
    public ApexStab(ApexSense s) => _s = s;

    private int  _i;
    private bool _chargeMode;
    private int  _cooldown = 28;

    public override int  Cooldown       => _cooldown;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || !ApexSense.CanAttack(v, early: 1)) return 0f;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me + new Vector2(v.Toward * 40f, 0f))) return 0f;
        var pred  = _s.Predicted(v, 8f);
        float adx = MathF.Abs(pred.X - v.Me.X);
        float dy  = MathF.Abs(pred.Y - v.Me.Y);
        if (dy > 28f) return 0f;

        // 1. Guard breaker at 34..82 px (Stab beats held guard!).
        if (_s.TargetGuarding && adx >= 32f && adx <= 84f) return 1.55f;

        // 2. Quick armored stab at mid-close range (56..92 px): catches approaches, punishes
        //    recoveries, and launches opponent straight across our spike carpet!
        if (adx >= 56f && adx <= 92f)
        {
            if (_s.TargetHelpless || _s.TargetRecovering) return 1.60f;
            if (_s.Closing(v) > 15f || v.TargetHealth <= 1.2f) return 1.48f;
            return 1.25f;
        }

        // 3. Sweet-spot Charged Stab setup (88..145 px): opponent walking in or recovering/ranged!
        //    We charge while walking to keep spacing, and release at 1.00s sweet spot (2.34 HP!).
        if (adx >= 88f && adx <= 148f && v.LineOfSight()
            && (_s.Closing(v) > 20f || _s.TargetRanged || _s.TargetRecovering))
            return 1.32f;

        return 0f;
    }

    public override void Begin(BotView v)
    {
        _i = 0;
        float adx = MathF.Abs(v.Dx);
        _chargeMode = adx >= 86f && !_s.TargetGuarding;
        _cooldown   = _chargeMode ? 35 : 26;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        var pred = _s.Predicted(v, 10f);
        var d    = pred - v.Me;
        var dir  = d.LengthSquared() < 1e-4f ? new Vector2(v.Toward, 0f) : Vector2.Normalize(d);
        if (dir.Y > 0.25f) dir = Vector2.Normalize(new Vector2(dir.X, 0.25f));
        if (dir.Y < -0.35f) dir = Vector2.Normalize(new Vector2(dir.X, -0.35f));

        float adx = MathF.Abs(pred.X - v.Me.X);

        if (!_chargeMode)
        {
            // Standard armored stab (14f hold + swipe release).
            if (v.Facing != v.Toward) BotInput.Move(ref input, v.Toward);
            bool done = StabGesture.Drive(v, ref input, _i, dir);
            _i++;
            return !done;
        }

        // Charged Stab mode: hold LMB while spacing to 60..76 px; release on the white-flash
        // sweet spot (2.34 HP + 2.5x knockback!) or early if opponent enters 58 px and swings.
        if (_i == 0)
        {
            input.LeftClick = true;
            input.MouseWorldPosition = v.Me;
            if (v.Facing != v.Toward) BotInput.Move(ref input, v.Toward);
            _i++;
            return true;
        }

        // Keep swiped cursor aimed at target.
        input.MouseWorldPosition = v.Me + dir * StabGesture.SwipePx;

        // Walk slowly while charging (60% speed) to land in exact stab tip reach (~68 px).
        if (adx > 74f) BotInput.Move(ref input, v.Toward);
        else if (adx < 48f && !_s.WallBehind(v)) BotInput.Move(ref input, -v.Toward);

        bool charging  = v.Self.CurrentActionName == "RecoveryAction" && v.Self.CurrentActionVars.Charging;
        bool sweetSpot = charging && RecoveryAction.InSweetSpot(v.Self.CurrentActionVars.TimeInState);

        // Release on exact sweet spot, OR if they rush inside 58 px once past the 14f stab threshold!
        bool earlyFire = _i >= StabGesture.HoldFrames && adx <= 58f && (_s.TargetAttacking || _s.Closing(v) > 35f);
        bool timeout   = _i >= 76;

        if (sweetSpot || earlyFire || timeout)
        {
            input.LeftClick = false;   // release -> fires StabAction!
            return false;
        }

        input.LeftClick = true;
        _i++;
        return true;
    }
}

// ── 6-Frame Grab + Wall/Spike Throw ────────────────────────────────────────────────────
// Beats GuardAction outright (6f startup since 2026-11-05!). Throws victim into the
// nearest wall (crush damage + slam stun) or onto our own spike carpet (up to 1.5 HP!).
public sealed class ApexGrab : BotManeuver
{
    public override bool IsAttack => true;
    private readonly ApexSense _s;
    public ApexGrab(ApexSense s) => _s = s;

    private enum Phase { Face, Press, Carry, Swipe }
    private Phase   _phase;
    private int     _t;
    private Vector2 _dir, _swipeFrom;

    public override int  Cooldown       => 45;
    public override bool OwnsLocomotion => true;

    private static bool Holding(BotView v)
        => v.Self.CurrentActionName == "GrabAction" && v.Self.CurrentActionVars.GrabVictim != EntityId.None;

    public override float Score(BotView v)
    {
        if (!v.Grounded || !ApexSense.CanAttack(v, early: 1)) return 0f;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me + new Vector2(v.Toward * 40f, 0f))) return 0f;
        if (_s.TargetHelpless) return 0f;   // launched/hitstun victims are ungrabable
        var pred  = _s.Predicted(v, 3f);
        float adx = MathF.Abs(pred.X - v.Me.X);
        if (adx > 36f || MathF.Abs(pred.Y - v.Me.Y) > 22f) return 0f;
        if (_s.TargetGuarding) return 1.85f;   // hard-punish guard!
        if (!_s.TargetAttacking && adx < 26f && _s.GuardRate > 0.08f) return 1.45f;
        return 0f;
    }

    public override void Begin(BotView v) { _phase = Phase.Face; _t = 0; }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _t++;
        if (_phase == Phase.Face)
        {
            if (v.Facing != v.Toward && _t <= 3) { BotInput.Move(ref input, v.Toward); return true; }
            _phase = Phase.Press; _t = 1;
        }
        switch (_phase)
        {
            case Phase.Press:
                input.Shift = true; input.LeftClick = true;
                input.MouseWorldPosition = _s.Predicted(v);
                if (Holding(v)) { _dir = ChooseThrow(v); _phase = Phase.Carry; _t = 0; return true; }
                return _t <= 12;   // 6f startup + 6f margin (don't linger if whiffed)
            case Phase.Carry:
                input.Shift = true; input.LeftClick = true;
                input.MouseWorldPosition = v.Me + _dir * 30f;
                if (_t >= 6) { _phase = Phase.Swipe; _t = 0; _swipeFrom = input.MouseWorldPosition; }
                return Holding(v);
            default:
                input.MouseWorldPosition = _swipeFrom + _dir * (14f * _t);
                if (_t >= 5) return false;
                input.Shift = true; input.LeftClick = true;
                return true;
        }
    }

    private Vector2 ChooseThrow(BotView v)
    {
        var p = v.Me;
        // 1. Throw into nearest wall within 130 px for crush + stun.
        float best = 131f; int wallSide = 0;
        for (int s = -1; s <= 1; s += 2)
        {
            var hit = v.FirstSolidAlong(p, p + new Vector2(s * 130f, 0f));
            if (hit.HasValue)
            {
                float d = MathF.Abs(hit.Value.X - p.X);
                if (d < best) { best = d; wallSide = s; }
            }
        }
        if (wallSide != 0) return Vector2.Normalize(new Vector2(wallSide, -0.1f));

        // 2. Throw onto our own spikes if any exist nearby!
        var me = BarrierPlanner.BodyBox(v, p, 0f);
        if (me.groundRow >= 0)
        {
            int leftSpikes = 0, rightSpikes = 0;
            for (int k = 1; k <= 8; k++)
            {
                if (OurSpike(v, me.minX - k, me.groundRow - 1)) leftSpikes++;
                if (OurSpike(v, me.maxX + k, me.groundRow - 1)) rightSpikes++;
            }
            if (leftSpikes > 0 || rightSpikes > 0)
                return Vector2.Normalize(new Vector2(rightSpikes >= leftSpikes ? 1f : -1f, 0.35f));
        }

        // 3. Slam straight into the floor!
        if (v.FirstSolidAlong(p, p + new Vector2(0f, 3f * Chunk.TileSize)).HasValue)
            return new Vector2(0f, 1f);
        return Vector2.Normalize(new Vector2(v.Toward, -0.1f));
    }

    private static bool OurSpike(BotView v, int gx, int gy)
        => v.Sim.Chunks.GetCellState(gx, gy) == TileState.Spike
        && v.Sim.Chunks.GetCellTeam(gx, gy) == v.Self.Team;
}

// ── Air Slash & Anti-Air ───────────────────────────────────────────────────────────────
public sealed class ApexAirCombat : BotManeuver
{
    public override bool IsAttack => true;
    private readonly ApexSense _s;
    public ApexAirCombat(ApexSense s) => _s = s;

    private int _t, _mode;   // 0 = air slash while airborne, 1 = sidestep overhead dropper
    private int _sideDir;

    public override int  Cooldown       => 8;
    public override bool OwnsLocomotion => _mode == 1;

    public override float Score(BotView v)
    {
        if (v.Self.Combat.BlocksAttack) return 0f;
        // 1. We are in the air and opponent is in air-slash range: swing!
        if (!v.Grounded && v.Dist <= 56f && ApexSense.CanAttack(v, early: 2))
            return 1.45f;
        // 2. Grounded with an airborne attacker dropping onto our head: sidestep out!
        if (v.Grounded && !_s.TargetGrounded && v.Dy < -20f && MathF.Abs(v.Dx) < 36f
            && (_s.TargetVelSmooth.Y > 25f || _s.Action == "DownAirSlash" || _s.Action == "AirHammerAction"))
            return 1.75f;
        return 0f;
    }

    public override void Begin(BotView v)
    {
        _t = 0;
        _mode = v.Grounded ? 1 : 0;
        // Sidestep away from target's horizontal drift, avoiding walls.
        int away = _s.TargetVelSmooth.X >= 0f ? -1 : 1;
        if (v.Solid(v.Me + new Vector2(away * 24f, 0f))) away = -away;
        _sideDir = away;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _t++;
        if (_mode == 0)
        {
            input.MouseWorldPosition = _s.Predicted(v, 3f);
            if (_t == 1) { input.LeftClick = true; return true; }
            return false;
        }
        // Sidestep out from under overhead attack (10f) so we can CrouchSlash their landing.
        BotInput.Move(ref input, _sideDir);
        return _t < 11 && !_s.TargetGrounded;
    }
}

// ── Dash Punish (close a mid gap on long recovery or ranged charge) ────────────────────
public sealed class ApexDashPunish : BotManeuver
{
    public override bool IsAttack => true;
    private readonly ApexSense _s;
    public ApexDashPunish(ApexSense s) => _s = s;

    private int  _t;
    private bool _inDash, _clicked;

    public override int  Cooldown       => 65;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.Self.Combat.BlocksAttack) return 0f;
        float adx = MathF.Abs(v.Dx);
        if (adx < 64f || adx > 145f || MathF.Abs(v.Dy) > 34f) return 0f;
        if (!v.LineOfSight() || _s.EnemyHasSpikesAhead) return 0f;   // don't dash onto enemy spikes!
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me + new Vector2(v.Toward * 60f, 0f))) return 0f;
        bool longTail = _s.Action == "RecoveryAction" && _s.SinceMelee < 24
                        && (_s.LastMelee == "StabAction" || _s.LastMelee == "AirHammerAction"
                            || _s.LastMelee == "PulseAction" || _s.LastMelee == "GroundSlash3");
        if (longTail && adx < 115f) return 1.52f;
        if (_s.TargetHelpless && adx < 120f) return 1.50f;
        return 0f;
    }

    public override void Begin(BotView v) { _t = 0; _inDash = false; _clicked = false; }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        bool dashing = v.Self.CurrentStateName == "DashState";
        if (dashing) _inDash = true;
        if (_t == 0) { input.Space = true; input.Shift = true; BotInput.Move(ref input, 0); }
        else if (_t == 1) { input.Shift = true; BotInput.Move(ref input, v.Toward); }
        else BotInput.Move(ref input, v.Toward);

        if (_inDash)
        {
            if (!dashing) return false;
            var pred = _s.Predicted(v, 3f);
            input.MouseWorldPosition = pred;
            if (!_clicked && Vector2.Distance(pred, v.Me) <= 52f)
            {
                input.LeftClick = true;
                _clicked = true;
            }
        }
        else if (_t > 10) return false;
        _t++;
        return true;
    }
}

// ── Hit-and-run Micro-Retreat ──────────────────────────────────────────────────────────
// After swinging, step back to ~62 px (outside opponent S1 reach, INSIDE our CrouchSlash
// reach!), pulling them onto our own spike carpet if we have one. Interruptible by Parry!
public sealed class ApexRetreat : BotManeuver
{
    private readonly ApexSense _s;
    public ApexRetreat(ApexSense s) => _s = s;

    private int _t, _len;
    public override int  Cooldown       => 8;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || _s.TargetHelpless || _s.WallBehind(v)) return 0f;
        float adx = MathF.Abs(v.Dx);
        if (MathF.Abs(v.Dy) > 30f || adx > 52f) return 0f;
        if (v.FramesSinceAttack < 14) return 1.42f;
        if (adx < 24f) return 0.90f;
        return 0f;
    }

    public override void Begin(BotView v)
    {
        _t   = 0;
        _len = v.Rng.Next(10, 18);
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (_s.TargetHelpless || _s.WallBehind(v)) return false;
        float adx = MathF.Abs(v.Dx);
        if (adx >= 60f) return false;   // reached sweet CrouchSlash tip spacing!
        BotInput.Move(ref input, -v.Toward);
        return ++_t < _len;
    }
}
