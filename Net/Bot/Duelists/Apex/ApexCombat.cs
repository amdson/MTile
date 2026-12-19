using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// ── Parry + Counter (melee reactions, reads, dash-ins, AND aged spitter shots) ─────────
public sealed class ApexParry : BotManeuver
{
    private readonly ApexSense _s;
    public ApexParry(ApexSense s) => _s = s;

    internal bool TrackCore;
    internal float ProjectileLead = 6.8f;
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

        // 1. Aged projectile. Time the 7f perfect-parry window to include detonation.
        if (_s.IncomingProj != null && _s.ProjEtaFrames <= ProjectileLead)
            return 2.18f;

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
        _isSpit = _s.IncomingProj != null && _s.ProjEtaFrames <= ProjectileLead && !_s.TargetAttacking;
        _read   = !_s.TargetAttacking && !_isSpit && !_s.TargetDashing;
        _aim    = _isSpit ? _s.ProjOrigin : _s.TargetPos;
        _hold   = _isSpit ? 9 : _read ? 10 : 15;
        _cooldown = _isSpit ? 2 : _read ? 20 : 6;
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
            // Heavy clod (> 1.0 HP) perfect-parry sets LastParryFrame without GuardCharged:
            // exit guard immediately after hitstop instead of standing idle in shield.
            if (_isSpit && c.LastParryFrame > 0 && v.SelfFrame - c.LastParryFrame <= 2 && !c.HitstopActive)
                return false;
            // Blocked a close melee swing without parrying: exit once block hitstop thaws
            // so ApexGrab can immediately shield-grab with its step-forward lunge.
            if (c.LastBlockFrame > 0 && v.SelfFrame - c.LastBlockFrame <= 4
                && !c.HitstopActive
                && MathF.Abs(v.Dx) <= 56f && MathF.Abs(v.Dy) <= 24f
                && !_s.TargetHelpless)
            {
                _cooldown = 4;
                return false;
            }
            if (_isSpit && _s.IncomingProj != null)
            {
                _aim = _s.ProjOrigin;
                // On a direct hit the shield must face the incoming velocity.
                // A point almost on top of us can be on the wrong side of the body.
                if (TrackCore && _s.IncomingProj is LobbedAreaProjectile { ContactPending: true } ball
                    && Vector2.DistanceSquared(ball.Body.Position, v.Me) < 20f * 20f
                    && ball.Body.Velocity.LengthSquared() > 900f)
                    _aim = v.Me - Vector2.Normalize(ball.Body.Velocity) * 60f;
            }
            else if (!_isSpit) _aim = _s.TargetPos;

            // Guard locks facing on entry — if facing away from the threat on frame 0 and
            // we have at least 1 frame before impact, turn first before raising Shift.
            if (_t == 0 && !c.GuardActive)
            {
                float aimDx = _aim.X - v.Me.X;
                int wantDir = aimDx > 2f ? 1 : aimDx < -2f ? -1 : 0;
                if (wantDir != 0 && v.Facing != wantDir && (!_isSpit || _s.ProjEtaFrames > 1.5f))
                {
                    input.MouseWorldPosition = _aim;
                    BotInput.Move(ref input, wantDir);
                    _t++;
                    return true;
                }
            }

            input.MouseWorldPosition = _aim;
            input.Shift = true;
            // Moving-while-shielding: backpedal slightly if opponent is walking into grab range!
            if (!_isSpit && MathF.Abs(v.Dx) < 42f && !_s.WallBehind(v))
                BotInput.Move(ref input, -v.Toward);
            else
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

// ── CrouchSlash: Apex's primary melee poke ─────────────────────────────────────────────
// 0.25 HP, 1.15x reach (~60.3 px centre-to-centre vs GroundSlash1's ~53.3 px),
// 7f startup, quick tail, AND one-shots opposing spikes.
public sealed class ApexCrouchSlash : BotManeuver
{
    public override bool IsAttack => true;
    private readonly ApexSense _s;
    public ApexCrouchSlash(ApexSense s) => _s = s;

    public float MaxReach = 59f;
    private int _t, _phase;   // 0 = face/crouch, 1 = click, 2 = release

    public override int  Cooldown       => 4;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || !ApexSense.CanAttack(v, early: 2)) return 0f;
        var pred = _s.Predicted(v, 5f);
        float adx = MathF.Abs(pred.X - v.Me.X);
        float dy  = pred.Y - v.Me.Y;
        if (adx > MaxReach || dy < -24f || dy > 28f) return 0f;
        // Standing in a pit (a clod crater, usually) the swing only carves the wall.
        if (!v.LineOfSight()) return 0f;
        // Against a live guard at lunge-grab range, let ApexGrab win; outside grab range, Stab beats guard.
        if (_s.TargetGuarding && adx < 54f) return 0.4f;
        if (_s.TargetHelpless || _s.TargetRecovering) return 1.68f;
        // Sweet tip range (48..59 px): outranges standing GroundSlash1 (~53 px)!
        if (adx >= 48f) return 1.54f;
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
        if (ApexSense.IsImminentTntDanger(v, v.Me + new Vector2(v.Toward * 24f, 0f))) return 0f;
        var pred  = _s.Predicted(v, 8f);
        float adx = MathF.Abs(pred.X - v.Me.X);
        float dy  = MathF.Abs(pred.Y - v.Me.Y);
        if (dy > 28f) return 0f;

        // 1. Guard breaker at 32..78 px (Stab beats held guard!).
        if (_s.TargetGuarding && adx >= 32f && adx <= 78f) return 1.55f;

        // 2. Quick armored stab at mid-close range (52..78 px): catches approaches, punishes
        //    recoveries, and launches opponent straight across our spike carpet!
        if (adx >= 52f && adx <= 78f)
        {
            if (_s.TargetHelpless || _s.TargetRecovering) return 1.62f;
            if (_s.TargetPinned) return 1.58f;   // back to the rim: the launch is a ring-out
            if (_s.Closing(v) > 15f || v.TargetHealth <= 1.2f) return 1.48f;
            return 1.25f;
        }

        // 3. Sweet-spot Charged Stab setup (78..140 px): opponent walking in or recovering/ranged!
        //    We charge while walking to keep spacing, and release at 1.00s sweet spot (2.34 HP!).
        if (adx >= 78f && adx <= 140f && v.LineOfSight()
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

        // Walk slowly while charging (60% speed) to land in exact stab tip reach (~64 px).
        if (adx > 70f) BotInput.Move(ref input, v.Toward);
        else if (adx < 46f && !_s.WallBehind(v)) BotInput.Move(ref input, -v.Toward);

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

// ── 6-Frame Lunge Grab + Wall/Spike Throw ──────────────────────────────────────────────
// Beats GuardAction outright and steps forward ~20-22 px through its 6f startup + 6f
// latch window. Used for guard-breaks (including short step-in from up to ~72 px),
// shield-grab punishes after blocking a close swing, close whiff punishes, and
// close-range neutral mixups (its 24f cooldown naturally alternates with CrouchSlash).
public sealed class ApexGrab : BotManeuver
{
    public override bool IsAttack => true;
    private readonly ApexSense _s;
    public ApexGrab(ApexSense s) => _s = s;

    internal float NeutralReach; // optional point-blank grab even without a wall or spike
    private const float LungeReachX    = 52f;
    private const float ApproachReachX = 56f;   // avoid long neutral walk-ins into CrouchSlash pokes

    private enum Phase { Approach, Face, Press, Carry, Swipe }
    private Phase   _phase;
    private int     _t;
    private Vector2 _dir, _swipeFrom;

    public override int  Cooldown       => 32;
    public override bool OwnsLocomotion => true;

    private static bool Holding(BotView v)
        => v.Self.CurrentActionName == "GrabAction" && v.Self.CurrentActionVars.GrabVictim != EntityId.None;

    private static bool CanGrab(BotView v)
        => ApexSense.CanAttack(v, early: 2)
        || (v.Self.CurrentActionName == "GuardAction"
            && !v.Self.Combat.BlocksAttack && !v.Self.Combat.HitstunActive);

    public override float Score(BotView v)
    {
        if (!v.Grounded || !CanGrab(v)) return 0f;
        if (v.Self.Combat.GuardCharged) return 0f;   // GuardRetaliate owns Shift+LMB while charged
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me + new Vector2(v.Toward * 40f, 0f))) return 0f;
        if (ApexSense.IsImminentTntDanger(v, v.Me + new Vector2(v.Toward * 24f, 0f))) return 0f;
        if (_s.TargetUngrabbable) return 0f;         // launched/stunned/thrown victims are ungrabbable
        var pred  = _s.Predicted(v, 3f);
        float adx = MathF.Abs(pred.X - v.Me.X);
        if (MathF.Abs(pred.Y - v.Me.Y) > 24f) return 0f;

        // 1. Hard-punish a live guard (immediate inside lunge reach, short step-in up to 74 px).
        if (_s.TargetGuarding && adx <= ApproachReachX && !_s.EnemyHasSpikesAhead)
            return 1.95f;

        // 2. Shield-grab punish right after blocking a close swing.
        var c = v.Self.Combat;
        if (adx <= LungeReachX + 4f && c.LastBlockFrame > 0 && v.SelfFrame - c.LastBlockFrame <= 18)
            return 1.90f;

        // 3. Slash-hitstun follow-up or close whiff punish: step in and throw into wall/spikes/floor.
        if ((_s.TargetRecovering || _s.TargetHelpless) && adx <= 60f && !_s.EnemyHasSpikesAhead)
            return 1.78f;

        // 4. Point-blank mixup. Stock Apex requires a wall, spikes or rim.
        if (!_s.TargetAttacking && !_s.EnemyHasSpikesAhead && (adx < NeutralReach || (adx <= 44f && HasThrowHazard(v))))
            return 1.60f;
        return 0f;
    }

    public override void Begin(BotView v)
    {
        float adx = MathF.Abs(_s.Predicted(v, 2f).X - v.Me.X);
        _phase = adx > LungeReachX ? Phase.Approach : Phase.Face;
        _t = 0;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _t++;
        if (_phase == Phase.Approach)
        {
            // Abort step-in if opponent starts swinging or becomes ungrabbable/airborne so Parry/Air can react.
            if (_s.TargetAttacking || _s.TargetUngrabbable || MathF.Abs(v.Dy) > 26f || _t > 16)
                return false;
            float adx = MathF.Abs(_s.Predicted(v, 2f).X - v.Me.X);
            if (adx > LungeReachX)
            {
                BotInput.Move(ref input, v.Toward);
                return true;
            }
            _phase = Phase.Face; _t = 1;
        }
        if (_phase == Phase.Face)
        {
            if (v.Facing != v.Toward && _t <= 3) { BotInput.Move(ref input, v.Toward); return true; }
            if (v.Self.Abilities.Condition.RecoveryActive && _t <= 4) return true;
            _phase = Phase.Press; _t = 1;
        }
        switch (_phase)
        {
            case Phase.Press:
                input.Shift = true; input.LeftClick = true;
                var aim = _s.Predicted(v, 2f);
                // Keep cursor off the floor tiles so BlockGrabAction doesn't steal Shift+LMB.
                if (_s.TargetGrounded && aim.Y > v.Me.Y) aim.Y = v.Me.Y;
                input.MouseWorldPosition = aim;
                if (Holding(v)) { _dir = ChooseThrow(v); _phase = Phase.Carry; _t = 0; return true; }
                if (_t > 2 && v.Self.CurrentActionName != "GrabAction") return false;
                return _t <= 14;   // 6f startup + 6f active latch window + small slack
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

    private bool HasThrowHazard(BotView v)
    {
        if (_s.ThrowRimSide != 0) return true;
        var p = v.Me;
        for (int s = -1; s <= 1; s += 2)
            if (v.FirstSolidAlong(p, p + new Vector2(s * 130f, 0f)).HasValue) return true;
        var me = BarrierPlanner.BodyBox(v, p, 0f);
        if (me.groundRow >= 0)
            for (int k = 1; k <= 8; k++)
                if (OurSpike(v, me.minX - k, me.groundRow - 1) || OurSpike(v, me.maxX + k, me.groundRow - 1))
                    return true;
        return false;
    }

    private Vector2 ChooseThrow(BotView v)
    {
        var p = v.Me;
        // 0. A rim in reach: throw them off the stage.
        int rim = _s.ThrowRimSide;
        if (rim != 0) return Vector2.Normalize(new Vector2(rim, -0.45f));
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
            var pred = _s.Predicted(v, 3f);
            // Directly above the opponent: aim straight down to trigger DownAirSlash (pogo chop!).
            if (pred.Y - v.Me.Y > 14f && MathF.Abs(pred.X - v.Me.X) < 34f)
                input.MouseWorldPosition = v.Me + new Vector2((pred.X - v.Me.X) * 0.25f, 80f);
            else
                input.MouseWorldPosition = pred;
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
        if (ApexSense.IsImminentTntDanger(v, v.Me + new Vector2(v.Toward * 60f, 0f))) return 0f;
        if (_s.IncomingProj != null && _s.ProjEtaFrames <= 12f) return 0f;
        bool longTail = _s.Action == "RecoveryAction" && _s.SinceMelee < 24
                        && (_s.LastMelee == "StabAction" || _s.LastMelee == "AirHammerAction"
                            || _s.LastMelee == "PulseAction" || _s.LastMelee == "GroundSlash3");
        if (longTail && adx < 115f) return 1.52f;
        // Rush down an opponent stuck peeling a clod at mid-range before they can whip it!
        if (_s.Action == "BlockGrabAction" && adx >= 68f && adx <= 135f) return 1.62f;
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
            float hitRange = v.Self.Combat.GuardCharged ? 58f : 52f;
            if (!_clicked && Vector2.Distance(pred, v.Me) <= hitRange)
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

// ── Hit-and-run Micro-Retreat, Back-Dash Spacing & Corner Cross-Up ────────────────────
// Steps back cleanly outside opponent jab/crouch reach (~66 px) after swinging or when
// crowded, uses a crisp back-dash to make close grabs and heavy attacks whiff completely
// when there's room behind us, and hops over a crowding opponent if backed into a wall.
public sealed class ApexRetreat : BotManeuver
{
    private readonly ApexSense _s;
    public ApexRetreat(ApexSense s) => _s = s;

    private enum Mode { WalkBack, BackDash, CornerHop }
    private Mode _mode;
    private int  _t, _len;
    private float _goalDist;
    public override int  Cooldown       => _mode == Mode.BackDash ? 22 : 8;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || _s.TargetHelpless || _s.TargetGuarding) return 0f;
        if (MathF.Abs(v.Dy) > 32f) return 0f;

        float predGap = _s.PredictedGap(v, 3f);
        float adx     = MathF.Abs(v.Dx);
        bool  wallBehind = _s.WallBehind(v) || _s.MyBack < 4f * Chunk.TileSize;

        // 1. Back-dash out of unguardable grabs or close heavy/charged threats when we have safe space behind.
        bool unguardableThreat = _s.SpacingEnabled && (_s.Action == "GrabAction"
            || ((_s.Action == "StabAction" || _s.Action == "GroundSlash3" || _s.TargetCharging) && predGap < 62f));
        if (unguardableThreat && !wallBehind && !v.Self.Abilities.HasDashed
            && (_s.MyBack > 7f * Chunk.TileSize)
            && !v.Solid(v.Me + new Vector2(-v.Toward * 40f, -12f))
            && !ApexSiegeDodge.IsImminentDanger(v, v.Me + new Vector2(-v.Toward * 44f, 0f))
            && !ApexSense.IsImminentTntDanger(v, v.Me + new Vector2(-v.Toward * 44f, 0f)))
            return _s.Action == "GrabAction" ? 1.88f : 1.66f;

        // 2. Cornered and crowded: jump/cross-up over the opponent if overhead is clear.
        if (_s.SpacingEnabled && wallBehind && adx < 38f && (_s.TargetAttacking || _s.Closing(v) > 20f || adx < 24f)
            && !v.Solid(v.Me + new Vector2(0f, -3f * Chunk.TileSize))
            && !v.Solid(v.Me + new Vector2(v.Toward * 2f * Chunk.TileSize, -3f * Chunk.TileSize)))
            return 1.56f;

        if (wallBehind) return 0f;

        // 3. Post-attack micro-retreat: step cleanly outside counter-slash reach (~66 px).
        if (adx <= 56f && v.FramesSinceAttack < 16 && !_s.TargetRecovering) return 1.46f;

        // 4. Crowded / opponent walking into our face while not recovering.
        if (predGap < 34f && !_s.TargetRecovering) return 1.20f;
        return 0f;
    }

    public override void Begin(BotView v)
    {
        _t = 0;
        float predGap = _s.PredictedGap(v, 3f);
        bool wallBehind = _s.WallBehind(v) || _s.MyBack < 4f * Chunk.TileSize;
        bool unguardableThreat = _s.SpacingEnabled && (_s.Action == "GrabAction"
            || ((_s.Action == "StabAction" || _s.Action == "GroundSlash3" || _s.TargetCharging) && predGap < 62f));

        if (unguardableThreat && !wallBehind && !v.Self.Abilities.HasDashed && _s.MyBack > 7f * Chunk.TileSize)
        {
            _mode = Mode.BackDash;
            _len  = 12;
            _goalDist = 76f;
        }
        else if (wallBehind)
        {
            _mode = Mode.CornerHop;
            _len  = 18;
            _goalDist = 0f;
        }
        else
        {
            _mode = Mode.WalkBack;
            _len  = v.Rng.Next(10, 18);
            _goalDist = 66f;
        }
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (_s.TargetHelpless || _s.TargetRecovering) return false;
        _t++;

        if (_mode == Mode.BackDash)
        {
            if (_s.WallBehind(v)) return false;
            // Aim cursor slightly upward-away so Shift+Space fires a clean back-dash away from the threat.
            input.MouseWorldPosition = v.Me + new Vector2(-v.Toward * 90f, -24f);
            BotInput.Move(ref input, -v.Toward);
            if (_t == 1) { input.Shift = true; input.Space = true; return true; }
            if (_t == 2) { input.Shift = true; return true; }
            if (MathF.Abs(v.Dx) >= _goalDist && _t >= 5) return false;
            return _t < _len && (_t <= 4 || v.Self.CurrentStateName == "DashState");
        }

        if (_mode == Mode.CornerHop)
        {
            // Jump up and cross over the crowding opponent to escape the corner.
            BotInput.Move(ref input, v.Toward);
            if (_t <= 10) input.Space = true;
            return _t < _len && !(_t > 5 && v.Grounded);
        }

        if (_s.WallBehind(v) || _s.MyBack < 4f * Chunk.TileSize) return false;
        if (MathF.Abs(v.Dx) >= _goalDist) return false;   // reached clean footsies spacing outside jab/crouch!
        BotInput.Move(ref input, -v.Toward);
        return _t < _len;
    }
}

// ── Clod Throw (Shift + LMB on terrain → paint → yank toward the target) ──────────────
// Paints a few exposed surface cells (preferring charged tiles, soft dirt/sand, or
// opposing cover walls — never under our own feet or allied plant roots), then yanks the
// cursor out of the ground ALONG THE THROW LINE. The clod auto-throws the moment it
// breaks out (GrabAutoThrowOnBreakout): its direction is the crater→cursor pull line
// blended with the cursor's velocity, its speed scales with cursor speed. So the yank is
// the aim: a straight swipe from the crater at >= GrabAutoThrowSwipeMaxSpeed along the
// low ballistic arc to the led target launches at full speed on that arc. If the group
// has not come free by the time the spring is near its snap length, the button is
// released mid-swipe and the flying point finishes the pull ("drag and release").
// 0.2 HP per block, 48 px splash, core launch, zero build meter.
public sealed class ApexClodThrow : BotManeuver
{
    public override bool IsAttack => true;
    private readonly ApexSense _s;
    public ApexClodThrow(ApexSense s) => _s = s;

    internal bool FinishDrag;
    internal int RepeatFrames;
    internal bool? DigBehind; // optional approach-specific choice of crater side
    public float MinRange  = 70f;
    public float MaxRange  = 285f;     // just inside the flat ballistic range at clod speed (Ballistic() has the last word)
    public float UpReach   = 110f;
    public float DownReach = 90f;

    private const float ChargedLobSlack  = 45f;    // px past MaxRange a charged clod is still lobbed from
    private const int   SoftPaintFrames  = 9;
    private const int   StonePaintFrames = 9;
    private const int   MaxYankFrames    = 16;
    private const float YankStep         = 8f;     // px/frame = 480 px/s, over the 400 px/s full-speed swipe
    private const float YankMax          = 86f;    // crater→cursor length to release at (spring snaps at ~97 px)
    // Strictly above PullPointEntity.LipReliefPerpFull (0.25) so floor peels receive full
    // crater-lip relief against push-blocking resistance and cleanly clear the tighter 0.085 s
    // shallow-angle terrain grace without snagging.
    private const float MinRise          = 0.26f;

    // Diagnostics.
    public int Thrown, BailRush, BailNoGrab, BailPull, BailProj, BailLost;

    private enum Phase { Paint, Yank }
    private Phase   _phase;
    private int     _t, _paintLen, _cooldown = 44;
    private Vector2 _blockA, _blockB, _blockC, _from;
    private Vector2 _dir;
    private bool    _snipePlant, _peelingStone;
    private Vector2 _plantPos;
    private TileType _siteType;

    public override int  Cooldown       => _cooldown;
    public override bool OwnsLocomotion => true;
    public override MoveClaim Move      => MoveClaim.Still;

    public override float Score(BotView v)
    {
        if (!v.Grounded || !ApexSense.CanAttack(v, early: 0)) return 0f;
        if (v.Self.Combat.BlocksAttack || v.Self.Combat.GuardCharged) return 0f;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me)) return 0f;
        if (ApexSense.IsImminentTntDanger(v, v.Me)) return 0f;
        if (_s.IncomingProj != null && _s.ProjEtaFrames <= 10f) return 0f;
        float adx = MathF.Abs(v.Dx);
        bool hasPlantTarget = TryFindPlantTarget(v, out var plantPos, out bool isSiege);
        if (!hasPlantTarget && (adx < MinRange || adx > MaxRange + ChargedLobSlack || v.Dy < -UpReach || v.Dy > DownReach))
            return 0f;
        // Never start peeling if the opponent is already right in melee range.
        if (adx < 72f && MathF.Abs(v.Dy) < 34f) return 0f;
        if (!FindSite(v, out var siteA, out var siteB, out _, out _, out bool hasCharged, out bool isStone)) return 0f;

        // The throw line from the crater must exist (in ballistic range) and the cursor
        // must find open air along it, or the yank never pulls.
        float speed = ClodSpeed(4, isStone ? TileType.Stone : TileType.Dirt);
        var aimAt = hasPlantTarget && (adx < MinRange || adx > MaxRange) ? plantPos : _s.TargetPos;
        if (!Ballistic(siteB, aimAt, speed, out var launchDir, out _) || (!hasPlantTarget && adx > MaxRange))
        {
            // Just out of reach: only a charged clod is worth a full 45-degree lob that
            // lands short, because its blast still covers the gap.
            if (!hasCharged || hasPlantTarget) return 0f;
            launchDir = new Vector2(v.Toward * 0.7071f, -0.7071f);
        }
        if (!ThrowLineClear(v, siteB, launchDir)) return 0f;

        // Ring-out pressure: the core hit launches, so a clod at someone off stage or with
        // their back to the rim is the strongest thing we can throw.
        if (_s.TargetOffStage && _s.EdgePin) return 1.80f;
        if (hasCharged) return 1.72f;   // charged tile nearby -> huge burst nuke!
        if (_s.EdgePin && _s.TargetBack < ApexSense.PinnedPx) return 1.66f;
        // Let ApexGarden plant its first SiegePod/Spitter when safe at range (unless fighting a
        // clod-thrower on a fast/soft terrain site where immediate mega-clods dominate tempo).
        if (_s.Planting && adx >= 8f * Chunk.TileSize && !HasOwnPlant(v) && !_s.OpponentUsesClods) return 1.05f;
        // Snipe opposing SiegePod before its 6s lance finishes growing (buries it + splashes foe!).
        if (hasPlantTarget && isSiege) return 1.66f;
        // Soft/owned multi-block terrain (Dirt/Sand/Foam) peels fast into 1.8-3.0+ HP cannonballs!
        if (!isStone) return 1.62f;
        // Strongest against camping, fort-building, guarding, or recovering mid/long-range foes.
        if (_s.TargetRanged || _s.TargetGuarding || _s.TargetRecovering || _s.CampScore > 0.45f)
            return 1.54f;
        if (hasPlantTarget) return 1.50f;
        // Mid/long-range neutral pressure (beats Garden 1.15 and SpikeMoat, yields to melee < 80 px).
        if (adx >= 90f) return 1.48f;
        return 1.40f;
    }

    private static bool TryFindPlantTarget(BotView v, out Vector2 pos, out bool isSiege)
    {
        pos = default; isSiege = false;
        float bestScore = float.NegativeInfinity;
        foreach (var p in v.OpposingPlants)
        {
            if (p.Dormant) continue;
            if (p.Seed != SeedKind.SiegePod && p.Seed != SeedKind.Spitter) continue;
            float d = Vector2.Distance(v.Me, p.Body.Position);
            if (d < 78f || d > 380f) continue;
            float dy = p.Body.Position.Y - v.Me.Y;
            if (dy < -130f || dy > 90f) continue;
            float s = (p.Seed == SeedKind.SiegePod ? 100f : 40f) - d * 0.1f;
            if (s > bestScore)
            {
                bestScore = s;
                pos       = p.Body.Position;
                isSiege   = p.Seed == SeedKind.SiegePod;
            }
        }
        return bestScore > float.NegativeInfinity;
    }

    private static bool HasOwnPlant(BotView v)
    {
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && !p.IsDead && p.Owner == v.Self.Id) return true;
        return false;
    }

    public override void Begin(BotView v)
    {
        _phase = Phase.Paint;
        _t = 0;
        _snipePlant = TryFindPlantTarget(v, out _plantPos, out bool isSiege)
                   && (isSiege || MathF.Abs(v.Dx) > MaxRange || MathF.Abs(v.Dx) < MinRange);
        if (!FindSite(v, out _blockA, out _blockB, out _blockC, out _, out _, out bool isStone))
        {
            _blockA = _blockB = _blockC = v.Me;
            _paintLen = SoftPaintFrames;
            _peelingStone = false;
            _siteType = TileType.Dirt;
            _cooldown = 36;
            return;
        }
        _peelingStone = isStone;
        _siteType = v.Sim.Chunks.GetCellType(BotView.Cell(_blockA).X, BotView.Cell(_blockA).Y);
        _paintLen = isStone ? StonePaintFrames : SoftPaintFrames;
        _cooldown = RepeatFrames > 0 ? RepeatFrames : MathF.Abs(v.Dx) > 160f ? 36 : 46;
    }

    public override void Abort(BotView v, ref PlayerInput input)
    {
        input.LeftClick = false;
        input.Shift     = false;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        // Yield immediately to ApexParry/ApexClodDodge if an incoming projectile is about to hit!
        if (_s.IncomingProj != null && _s.ProjEtaFrames <= 6.8f && _phase != Phase.Yank)
        {
            input.LeftClick = false;
            input.Shift     = false;
            _cooldown = 16;
            BailProj++;
            return false;
        }
        _t++;
        var vars   = v.Self.CurrentActionVars;
        bool inGrab = v.Self.CurrentActionName == "BlockGrabAction";

        switch (_phase)
        {
            case Phase.Paint:
            {
                // If an opponent rushes into melee while we're still painting, bail out.
                if (MathF.Abs(v.Dx) < 62f && MathF.Abs(v.Dy) < 32f && _t > 2)
                { _cooldown = 30; BailRush++; return false; }
                if (_t > 2 && !inGrab) { _cooldown = 40; BailNoGrab++; return false; }
                Hold(ref input);
                TryBackpedalWhilePeeling(v, ref input);
                // 3-waypoint sweep across surface cells; the kernel also admits the row below.
                float u = _paintLen <= 1 ? 0f : Math.Clamp((_t - 1f) / (_paintLen - 1f), 0f, 1f);
                input.MouseWorldPosition = u <= 0.5f
                    ? Vector2.Lerp(_blockA, _blockB, u * 2f)
                    : Vector2.Lerp(_blockB, _blockC, (u - 0.5f) * 2f);
                int peelCap = _peelingStone ? 7 : 12;
                if (_t >= _paintLen || (vars.PeelCount >= peelCap && _t >= 5))
                {
                    _phase = Phase.Yank; _t = 0;
                    _from  = (_blockA + _blockB + _blockC) / 3f;
                }
                return true;
            }

            default: // Yank: swipe the cursor out of the crater along the throw line.
            {
                // The action ends by itself the frame the clod breaks out and flies.
                if (!inGrab)
                {
                    // The action can end before LMB is released. A short release then
                    // queues an unintended slash right as the throw's recovery expires.
                    if (FinishDrag && _t > 1 && v.Previous.LeftClick
                        && v.FramesSinceAttack <= SimFrames.FromSeconds(InputParser.ClickMaxHoldSeconds, Simulation.FixedDt))
                    {
                        input.LeftClick = true;
                        return true;
                    }
                    input.LeftClick = false; input.Shift = false;
                    if (_t > 1) Thrown++; else BailLost++;
                    return false;
                }
                float speed = ClodSpeed(Math.Max(1, vars.PeelCount), _siteType);
                Vector2 target = _snipePlant ? _plantPos : Lead(v, _from, speed);
                if (!Ballistic(_from, target, speed, out _dir, out _))
                    _dir = Vector2.Normalize(new Vector2(target.X >= _from.X ? 1f : -1f, -1f));
                // Group A push-blocking peel resistance: never yank straight into solid backing!
                // If terrain sits immediately along _dir out of the crater, lift the pull upward
                // into open air so the group breaks cleanly instead of jamming and snapping.
                if (v.Solid(_from + _dir * 16f) || v.Solid(_from + _dir * 28f))
                {
                    var lifted = Vector2.Normalize(new Vector2(_dir.X * 0.45f, -0.89f));
                    if (!v.Solid(_from + lifted * 16f) && !v.Solid(_from + lifted * 28f))
                        _dir = lifted;
                    else
                        _dir = new Vector2(0f, -1f);
                }
                float len = YankStep * _t;
                input.MouseWorldPosition = _from + _dir * MathF.Min(len, YankMax + YankStep);
                if (len > YankMax || _t > MaxYankFrames)
                {
                    // Near the snap length: let go mid-swipe; the flying point finishes the pull.
                    input.LeftClick = false; input.Shift = false;
                    BailPull++;
                    return false;
                }
                Hold(ref input);
                TryBackpedalWhilePeeling(v, ref input);
                return true;
            }
        }
    }

    private static void Hold(ref PlayerInput input) { input.Shift = true; input.LeftClick = true; }

    // Launch speed of an auto-thrown clod of this size at a full-speed swipe.
    private static float ClodSpeed(int blocks, TileType type)
    {
        var cfg = MovementConfig.Current;
        return LobbedAreaProjectile.MaxSpeedForMass(LobbedAreaProjectile.ComputeClodMass(blocks, type, cfg), cfg)
             * cfg.GrabAutoThrowSpeedScale;
    }

    // Low-arc ballistic launch direction from `from` to `target` at `speed` (Y-down), and
    // the flight time. False when the target is out of range. Never flatter than MinRise:
    // the yank's cursor has to clear the ground to pull at all.
    private static bool Ballistic(Vector2 from, Vector2 target, float speed, out Vector2 dir, out float time)
    {
        float g  = Simulation.WorldGravityY * MovementConfig.Current.GrabClodGravityScale;
        float dx = MathF.Abs(target.X - from.X), h = from.Y - target.Y;   // h > 0: target above
        int   sx = target.X >= from.X ? 1 : -1;
        dir = new Vector2(sx * 0.7071f, -0.7071f); time = 0.5f;
        if (dx < 1f) return false;
        float s2 = speed * speed;
        float disc = s2 * s2 - g * (g * dx * dx + 2f * h * s2);
        if (disc < 0f) return false;
        float tan = g > 1e-3f ? (s2 - MathF.Sqrt(disc)) / (g * dx) : h / dx;
        float cos = 1f / MathF.Sqrt(1f + tan * tan), sin = tan * cos;
        if (sin < MinRise) { sin = MinRise; cos = MathF.Sqrt(1f - sin * sin); }
        dir  = new Vector2(sx * cos, -sin);
        time = dx / MathF.Max(1f, speed * cos);
        return true;
    }

    // Where the (6f-delayed, smoothed) target will be when a clod launched now arrives.
    private Vector2 Lead(BotView v, Vector2 from, float speed)
    {
        var tPos = _s.TargetPos; var tVel = _s.TargetVelSmooth;
        var aim = tPos;
        for (int i = 0; i < 2; i++)
        {
            Ballistic(from, aim, speed, out _, out float t);
            t = MathF.Min(t, 0.9f) + 0.08f;                 // + the frames left in the yank
            aim = new Vector2(tPos.X + tVel.X * t, _s.TargetGrounded ? tPos.Y : tPos.Y + tVel.Y * t * 0.5f);
        }
        return aim;
    }

    // BlockGrabAction does not restrict movement during Paint/Yank, so backpedal away from
    // an approaching mid-range opponent as long as _blockA stays comfortably inside GrabReach.
    private void TryBackpedalWhilePeeling(BotView v, ref PlayerInput input)
    {
        float adx = MathF.Abs(v.Dx);
        if (adx >= 125f || _s.Closing(v) <= 15f || _s.WallBehind(v)) return;
        var nextPos = v.Me + new Vector2(-v.Toward * 12f, 0f);
        if (Vector2.DistanceSquared(nextPos, _blockA) <= (PullPointEntity.GrabReach - 14f) * (PullPointEntity.GrabReach - 14f))
            BotInput.Move(ref input, -v.Toward);
    }

    // Pick a grabbable terrain site within PullPointEntity.GrabReach that isn't directly
    // beneath our own feet or an allied plant root, with an open-air pull anchor ~86 px away
    // and up to 3 surface waypoints for multi-block peeling.
    private bool FindSite(BotView v, out Vector2 blockA, out Vector2 blockB, out Vector2 blockC,
                                 out Vector2 pullPos, out bool isCharged, out bool isStone)
    {
        blockA = blockB = blockC = pullPos = default;
        isCharged = false; isStone = false;

        var chunks = v.Sim.Chunks;
        var meCell = BotView.Cell(v.Me);
        int floorY = BarrierPlanner.GroundRow(v, meCell.X, meCell.Y, 6);
        if (floorY < 0) floorY = meCell.Y + 2;

        float bestScore = float.NegativeInfinity;
        int bestGx = 0, bestGy = 0;
        Vector2 bestPull = default;
        bool bestCharged = false, bestStone = false;
        float maxReachSq = (PullPointEntity.GrabReach - 10f) * (PullPointEntity.GrabReach - 10f);

        for (int dx = -6; dx <= 6; dx++)
        {
            int gx = meCell.X + dx;
            for (int gy = floorY - 4; gy <= floorY + 1; gy++)
            {
                // Never dig directly under our own standing footprint.
                if (Math.Abs(dx) <= 1 && gy >= floorY) continue;
                if (!v.Solid(gx, gy)) continue;
                var type = chunks.GetCellType(gx, gy);
                if (!TileTypes.IsGrabbable(type)) continue;
                // Surface cells only (at least one exposed neighbor) so peel glue stays low.
                bool exposedAbove = !v.Solid(gx, gy - 1);
                bool exposedLeft  = !v.Solid(gx - 1, gy);
                bool exposedRight = !v.Solid(gx + 1, gy);
                bool exposedSide  = exposedLeft || exposedRight;
                if (!exposedAbove && !exposedSide) continue;
                // Directional push-blocking resistance: never pick a side-only wall block whose
                // solid backing sits directly along the throw toward the opponent!
                if (!exposedAbove && (v.Toward > 0 ? !exposedRight : !exposedLeft)) continue;
                if (HasAlliedPlantOn(v, gx, gy)) continue;

                var center = BotView.CellCenter(new Point(gx, gy));
                if (Vector2.DistanceSquared(center, v.Me) > maxReachSq) continue;
                if (!TryFindPullAnchor(v, center, gx, gy, out var anchor)) continue;

                bool charged = chunks.Charge.IsCharged(gx, gy);
                byte meOwner = BlockOwnership.OwnerFor(v.Self.Faction);
                float ownStr = chunks.Ownership.StrengthFor(gx, gy, meOwner, chunks.TerrainFrame);
                float score = type switch
                {
                    TileType.Sand => 30f,
                    TileType.Foam => 28f,
                    TileType.Dirt => 24f,
                    _             => 10f,   // Stone is heavier/slower to peel, still solid if nothing softer
                };
                if (charged) score += 100f;
                score += 30f * ownStr;                                // own-built tiles peel almost instantly!
                if (gy < floorY) score += 18f;                        // rip down raised walls / cover
                // Prefer cells whose forward-up diagonal is open air (clean peel, zero push-blocking).
                if (v.Solid(gx + v.Toward, gy - 1)) score -= 24f;
                if (!exposedAbove) score -= 10f;
                // Apex keeps the approach clear on void stages. Pivot chooses
                // the crater side according to its plan on any terrain.
                bool behind = DigBehind ?? (_s.CraterBehind && _s.OnVoidStage);
                if (Math.Sign(dx) == (behind ? -v.Toward : v.Toward)) score += 6f;
                score -= Math.Abs(dx) * 0.8f;

                if (score > bestScore)
                {
                    bestScore   = score;
                    bestGx      = gx;
                    bestGy      = gy;
                    bestPull    = anchor;
                    bestCharged = charged;
                    bestStone   = type == TileType.Stone;
                }
            }
        }

        if (bestScore == float.NegativeInfinity) return false;

        blockA    = BotView.CellCenter(new Point(bestGx, bestGy));
        blockB    = blockA;
        blockC    = blockA;
        pullPos   = bestPull;
        isCharged = bestCharged;
        isStone   = bestStone;

        // Pick up to 2 adjacent exposed grabbable neighbors for a 3-waypoint paint sweep
        // (gathers 6-7 blocks on heavy Stone, 10-15 blocks on Dirt/Sand/Foam/owned mounds).
        int prefDir = bestGx >= meCell.X ? 1 : -1;
        int foundExtras = 0;
        foreach (int step in new[] { prefDir, -prefDir, prefDir * 2, -prefDir * 2 })
        {
            int nx = bestGx + step;
            if (Math.Abs(nx - meCell.X) <= 1 && bestGy >= floorY) continue;
            if (!v.Solid(nx, bestGy)) continue;
            var nt = chunks.GetCellType(nx, bestGy);
            if (!TileTypes.IsGrabbable(nt) || HasAlliedPlantOn(v, nx, bestGy)) continue;
            var nc = BotView.CellCenter(new Point(nx, bestGy));
            if (Vector2.DistanceSquared(nc, v.Me) <= maxReachSq)
            {
                if (foundExtras == 0) { blockB = nc; blockC = nc; foundExtras = 1; }
                else { blockC = nc; break; }
            }
        }
        // Re-center pull anchor on sweep center (blockB) so a 3-cell sweep's COM never exceeds 97 px snap!
        if (TryFindPullAnchor(v, blockB, bestGx, bestGy, out var centeredPull))
            pullPos = centeredPull;
        return true;
    }

    // Find an open-air cursor point ~PullDist away from `center` so PullPointEntity applies
    // strong peel force (never stuck inside solid terrain, never past the 97 px snap cap).
    private static bool TryFindPullAnchor(BotView v, Vector2 center, int gx, int gy, out Vector2 anchor)
    {
        var dirs = new[]
        {
            new Vector2( 0f,    -1f),
            new Vector2(-0.5f,  -0.866f),
            new Vector2( 0.5f,  -0.866f),
            new Vector2(-0.866f,-0.5f),
            new Vector2( 0.866f,-0.5f),
        };
        foreach (var d in dirs)
        {
            var p = center + d * 48f;
            if (!v.Solid(p)) { anchor = p; return true; }
        }
        // Tight ceiling fallback: shorter pull in open air (~56 px still peels well).
        foreach (var d in dirs)
        {
            var p = center + d * 56f;
            if (!v.Solid(p)) { anchor = p; return true; }
        }
        anchor = default;
        return false;
    }

    // Verify the launch corridor leaving the crater is genuinely open (no wall blocking
    // breakout or immediately detonating the clod under the tightened 0.085 s terrain grace).
    private static bool ThrowLineClear(BotView v, Vector2 from, Vector2 launchDir)
    {
        float t = Chunk.TileSize;
        if (v.Solid(from + launchDir * (1.5f * t))) return false;
        if (v.Solid(from + launchDir * (2.6f * t))) return false;
        if (v.Solid(from + launchDir * 48f))        return false;
        if (v.Solid(from + launchDir * 80f))        return false;
        return true;
    }

    private static bool HasAlliedPlantOn(BotView v, int gx, int gy)
    {
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && !p.IsDead && p.Owner == v.Self.Id
                && Math.Abs(p.CellX - gx) <= 1 && (p.CellY == gy - 1 || p.CellY == gy))
                return true;
        return false;
    }
}

// ── Clod Dodge (jump + air-dash clear of incoming clod blast when parry can't run) ─────
// Fires when an opposing flying clod (aged >= 6f) is about to hit or splash us AND either
// we're airborne, guard is broken/on cooldown, or it's a lethal charged clod. Dashes up
// and away from the predicted blast center to clear the 48 px explosion radius.
public sealed class ApexClodDodge : BotManeuver
{
    private readonly ApexSense _s;
    public ApexClodDodge(ApexSense s) => _s = s;
    internal bool ParryCharged;

    private int     _t;
    private Vector2 _dashAim;
    private int     _moveDir;

    public override int  Cooldown       => 14;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (_s.IncomingProj == null || _s.IncomingProjIsSpit) return 0f;
        if (_s.ProjEtaFrames > 10f) return 0f;
        var c = v.Self.Combat;
        if (c.GrabbedActive || c.StunActive) return 0f;
        // Prefer ApexParry when grounded with guard available (unless it's a lethal charged
        // clod where evading outside the blast is even safer than risking a 1f parry miss).
        bool canParry = v.Grounded && !c.GuardBroken && !c.GuardOnCooldown(v.SelfFrame);
        if (canParry && (ParryCharged || !_s.IncomingClodCharged)) return 0f;
        if (!v.Grounded && v.Self.Abilities.HasDashed) return 0f;
        return 2.18f;
    }

    public override void Begin(BotView v)
    {
        _t = 0;
        var away = v.Me - _s.ProjOrigin;
        int dir  = away.X >= 0f ? 1 : -1;
        if (v.Solid(v.Me + new Vector2(dir * 36f, -12f))) dir = -dir;
        _moveDir = dir;
        // Dash diagonally up-and-away (flatter if a low ceiling is right overhead).
        float upY = v.Solid(v.Me + new Vector2(0f, -38f)) ? -0.25f : -0.75f;
        _dashAim  = v.Me + Vector2.Normalize(new Vector2(dir, upY)) * 120f;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _t++;
        input.MouseWorldPosition = _dashAim;
        BotInput.Move(ref input, _moveDir);
        if (_t == 1)
        {
            input.Space = true;
            input.Shift = true;   // jump + air-dash chord off takeoff (or immediate dash if airborne)
            return true;
        }
        if (_t == 2 && !v.Self.Abilities.HasDashed)
        {
            input.Space = true;
            input.Shift = true;
            return true;
        }
        if (_s.IncomingProj == null && _t >= 5) return false;
        return _t < 10;
    }
}

// ── Block Charge (hold RMB in terrain → retire → double-RMB to charge a surface tile) ──
// Turns surplus Build reservoir at safe mid/long range into a charged surface block right
// beside us; on the very next frame ApexClodThrow sees the charged tile (score 1.62) and
// whips a 2.56–3.52+ HP, 65 px-radius demolition clod. Interruptible by every defensive
// maneuver and respects the <= 12 presses/s cap (>= 5f between RMB rising edges).
public sealed class ApexBlockCharge : BotManeuver
{
    private readonly ApexSense  _s;
    private readonly ApexGarden _garden;
    public ApexBlockCharge(ApexSense s, ApexGarden garden) { _s = s; _garden = garden; }

    private enum Phase { Prep, Charge, Release, Click1, Gap, Click2 }
    private Phase   _phase;
    private int     _t;
    private Point   _cell;
    private Vector2 _center;

    public override int  Cooldown       => 180;
    public override bool OwnsLocomotion => false;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.Self.SeedBarActive) return 0f;
        var c = v.Self.Combat;
        if (c.BlocksAttack || c.GuardCharged || c.HitstunActive || c.StunActive || c.GrabbedActive) return 0f;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me)) return 0f;
        if (ApexSense.IsImminentTntDanger(v, v.Me)) return 0f;
        if (_s.IncomingProj != null && _s.ProjEtaFrames <= 18f) return 0f;
        float adx = MathF.Abs(v.Dx);
        // Only spend 1.5s charging a tile at true long range (>= 180 px) where fast uncharged
        // clods can't punish the charge tempo!
        if (adx > 270f || adx < 180f) return 0f;   // inside ApexClodThrow's reach, or the charge is never thrown
        if (_s.TargetOffStage) return 0f;          // they are recovering: guard the rim, don't set up
        if (_s.Closing(v) > 55f) return 0f;
        if (v.Self.Abilities.Meters.Build < 115f || _garden.SavingForPriorityPlant(v)) return 0f;
        if (_s.Planting && !HasOwnPlant(v)) return 0f;   // with a garden on, it comes first
        if (HasChargedTileInReach(v)) return 0f;
        return TryFindChargeCell(v, out _, out _) ? 1.47f : 0f;
    }

    public override void Begin(BotView v)
    {
        _t = 0;
        if (!TryFindChargeCell(v, out _cell, out _center))
        {
            _phase = Phase.Click2;
            _t = 99;
            return;
        }
        _phase = v.Self.SpikesSelected ? Phase.Prep : Phase.Charge;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (MathF.Abs(v.Dx) < 92f || v.Self.SeedBarActive
            || v.Self.Combat.HitstunActive || v.Self.Combat.StunActive)
        {
            input.RightClick = false;
            return false;
        }
        _t++;
        switch (_phase)
        {
            case Phase.Prep:
                input.Num1 = true;
                input.RightClick = false;
                if (!v.Self.SpikesSelected || _t >= 2) { _phase = Phase.Charge; _t = 0; }
                return true;

            case Phase.Charge:
                if (v.Self.Abilities.Meters.EruptMove >= BuildMeters.BlockChargeMin + 4f)
                {
                    input.RightClick = false;
                    _phase = Phase.Release;
                    _t = 0;
                    return true;
                }
                if (_t > 125 || v.Self.Abilities.Meters.Build < 20f)
                {
                    input.RightClick = false;
                    return false;
                }
                if (!v.Solid(_cell))
                {
                    if (!TryFindChargeCell(v, out _cell, out _center)) { input.RightClick = false; return false; }
                }
                input.Shift = false;
                input.LeftClick = false;
                input.RightClick = true;
                input.MouseWorldPosition = _center;
                return true;

            case Phase.Release:
                input.RightClick = false;
                input.MouseWorldPosition = _center;
                if (_t >= 5)
                {
                    if (!v.Solid(_cell) || Vector2.Distance(_center, v.Me) > PullPointEntity.GrabReach - 10f)
                    {
                        if (!TryFindChargeCell(v, out _cell, out _center)) return false;
                    }
                    if (v.Self.Abilities.Meters.BankedCharge < BuildMeters.BlockChargeMin) return false;
                    _phase = Phase.Click1;
                    _t = 0;
                }
                return true;

            case Phase.Click1:
                input.Shift = false;
                input.RightClick = true;
                input.MouseWorldPosition = _center;
                if (_t >= 2) { _phase = Phase.Gap; _t = 0; }
                return true;

            case Phase.Gap:
                input.RightClick = false;
                input.MouseWorldPosition = _center;
                if (_t >= 3) { _phase = Phase.Click2; _t = 0; }
                return true;

            default: // Click2
                if (_t > 2) { input.RightClick = false; return false; }
                input.Shift = false;
                input.RightClick = true;
                input.MouseWorldPosition = _center;
                if (v.Sim.Chunks.Charge.IsCharged(_cell.X, _cell.Y)) { input.RightClick = false; return false; }
                return _t < 2;
        }
    }

    public override void Abort(BotView v, ref PlayerInput input) => input.RightClick = false;

    private static bool HasOwnPlant(BotView v)
    {
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && !p.IsDead && p.Owner == v.Self.Id) return true;
        return false;
    }

    private static bool HasChargedTileInReach(BotView v)
    {
        var chunks = v.Sim.Chunks;
        var meCell = BotView.Cell(v.Me);
        float maxR2 = (PullPointEntity.GrabReach - 10f) * (PullPointEntity.GrabReach - 10f);
        for (int dx = -6; dx <= 6; dx++)
        for (int dy = -5; dy <= 5; dy++)
        {
            int gx = meCell.X + dx, gy = meCell.Y + dy;
            if (!chunks.Charge.IsCharged(gx, gy)) continue;
            if (!v.Solid(gx, gy)) continue;
            if (Vector2.DistanceSquared(BotView.CellCenter(new Point(gx, gy)), v.Me) <= maxR2)
                return true;
        }
        return false;
    }

    private static bool TryFindChargeCell(BotView v, out Point cell, out Vector2 center)
    {
        cell = default; center = default;
        var chunks = v.Sim.Chunks;
        var meCell = BotView.Cell(v.Me);
        int floorY = BarrierPlanner.GroundRow(v, meCell.X, meCell.Y, 6);
        if (floorY < 0) floorY = meCell.Y + 2;
        float maxR2 = (PullPointEntity.GrabReach - 14f) * (PullPointEntity.GrabReach - 14f);
        float best = float.NegativeInfinity;

        for (int dx = -5; dx <= 5; dx++)
        {
            int gx = meCell.X + dx;
            for (int gy = floorY - 3; gy <= floorY; gy++)
            {
                if (Math.Abs(dx) <= 1 && gy >= floorY) continue;
                if (!v.Solid(gx, gy)) continue;
                var type = chunks.GetCellType(gx, gy);
                if (!TileTypes.IsGrabbable(type) || chunks.Charge.IsCharged(gx, gy)) continue;
                if (v.Solid(gx, gy - 1) && v.Solid(gx - 1, gy) && v.Solid(gx + 1, gy)) continue;
                var c = BotView.CellCenter(new Point(gx, gy));
                if (Vector2.DistanceSquared(c, v.Me) > maxR2) continue;
                float s = type switch
                {
                    TileType.Sand => 30f,
                    TileType.Foam => 26f,
                    TileType.Dirt => 24f,
                    _             => 10f,
                };
                if (Math.Sign(dx) == v.Toward) s += 8f;
                s -= Math.Abs(dx);
                if (s > best) { best = s; cell = new Point(gx, gy); center = c; }
            }
        }
        return best > float.NegativeInfinity;
    }
}
