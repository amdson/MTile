using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Air dash: the Shift+Space chord (IntentType.Dash, buffered DashBufferSeconds) while
// airborne — or in any jump state, so the chord on the ground jumps and dashes one frame
// into the take-off — throws the body along body → cursor. For BurstSeconds it holds
// BurstSpeed with gravity cancelled and the ambient corrector off; then it hands the
// body ExitCarry of that speed and runs ordinary air control through the tail, without
// braking the carry down to the air speed cap. Once per airtime: abilities.HasDashed,
// refreshed by PlayerCharacter on ground / wall slide / ledge hang, and in water once
// WaterDashCooldown has passed (a dash started in water stamps it). In water the burst
// aims anywhere and does not end on the lakebed; FluidForces' drag slows it.
//
// A MOVEMENT state, not an action, so the action FSM runs on top of it: DashSlash (a
// click during the dash) and its end-lag never shorten the burst. Like every movement
// state it ignores attack recovery — end-lag never limits movement. Mid-air the chord
// replaces the double jump rather than spending it (DoubleJumpingState declines while
// Shift is held; Enter here consumes the chord's Jump intent).
//
// Ends on: the clock, touching down after the launch, a registered hit, or a grab
// (GrabbedState's 70 outbids the Active). Hitstop pauses the clock, so a connecting
// DashSlash doesn't eat dash length.
public class DashState : MovementState
{
    private const float BurstSpeed   = 220f;   // px/s along the dash — ≈ 40 px over the 11-frame burst (was 270 over 15 frames; x0.6 distance, 2026-11-19)
    private const float BurstSeconds = 0.17f;
    private const float Duration     = 0.26f;  // burst + tail (the Dash clip is 0.36 s and plays out past the state)
    // Fraction of BurstSpeed the body keeps when the burst ends; the tail doesn't
    // brake it to the air cap, so it decays by drag.
    private const float ExitCarry    = 0.5f;
    // Ceiling on the upward speed the dash leaves behind — an up-dash is a reach,
    // not a second double jump.
    private const float MaxExitRise  = 120f;
    // A dash fired with the ground probe still hitting (the take-off frames) can't
    // aim below this much rise (sin 15°), or it would skim along the floor and end.
    private const float MinTakeoffRise = 0.26f;

    public override int ActivePriority  => MovementPriorities.DashActive;
    public override int PassivePriority => MovementPriorities.DashPassive;
    public override MovementResource Uses => MovementResource.Air | MovementResource.Hands;
    // Hitstun / stun / grabbed block entry (CombatState.BlockedCapabilities).
    public override MovementCapability RequiredCapabilities => MovementCapability.Jump;
    public override AnimTag AnimationTag => AnimTag.Dash;

    // Forward-shifted dash hurtbox (dash.json): keeps a conservative, near-body size
    // (~13 x 16..17 px) tucked inside the lunging torso and head, shifted forward along
    // facing (+3..+4 px) and slightly down to follow the visual dive without over-widening.
    public override BoundingBox HurtboxBounds(PhysicsBody body, int facing, in MovementVars vars)
    {
        float u    = Math.Clamp(vars.TimeInState / Duration, 0f, 1f);
        float dive = MathF.Sin(MathF.Min(u / 0.85f, 1f) * MathF.PI);
        float tail = Math.Clamp((u - 0.55f) / 0.45f, 0f, 1f);
        float backX   = MathHelper.Lerp(-3.5f, -2.0f, tail) - 0.5f * dive;
        float frontX  = 9.5f + 1.0f * dive;
        float topY    = -3.5f + 1.5f * dive;
        float bottomY = 14.0f - 0.5f * dive;
        return FacingBox(body.Position, facing, backX, frontX, topY, bottomY);
    }

    // Airborne as the Shift+Space chord sees it: no footing, or a jump state (or the
    // dash itself) is driving the body even if the probe still sees the floor it is
    // leaving. `current` is the movement state in charge — PreviousState(0) during
    // movement selection, ctx.CurrentMovement from the action side (Guard).
    public static bool Airborne(EnvironmentContext ctx, MovementState current)
        => LaunchDriving(current)
        || (current != null ? !current.GroundedForActions : !ctx.TryGetGround(out _));

    private static bool LaunchDriving(MovementState s)
        => s is DashState or JumpingState or RunningJumpState or DoubleJumpingState
                or WallJumpingState or CoveredJumpState or LedgeJumpState;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        if (abilities.HasDashed) return false;
        // A launch can't be dashed out of (Passive 56 would otherwise outbid Tumble's
        // Active 51, and one frame of the burst replaces the launch velocity outright).
        // Ordinary hitstun can: the dash is the escape from a combo in a tight tunnel.
        // A tumble is ridden out (the tech is removed for now, see TumbleState).
        if (TumbleState.Tumbling(ctx.Combat)) return false;
        if (!ctx.Intents.Peek(IntentType.Dash, ctx.CurrentFrame, out _, ctx.DashBufferFrames)) return false;
        return Airborne(ctx, ctx.PreviousState(0));
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        if (vars.TimeInState >= Duration) return false;
        // Ordinary hitstun can be dashed OUT of (CheckPreConditions), so only a fresh
        // hit landing on or after EntryFrame interrupts an in-progress dash. Stun,
        // tumble launch, and guard-recoil lock always abort immediately.
        bool freshHit = abilities.Combat.HitstunActive && abilities.Combat.LastHitFrame >= vars.EntryFrame;
        if (freshHit || abilities.Combat.StunActive || abilities.Combat.GuardRecoilJumpLocked
            || TumbleState.Tumbling(abilities.Combat))
            return false;
        // Touching down after the launch ends it — a down-dash into the floor shouldn't
        // keep pressing the body into it.
        // Not in water: a swimmer dashing along the lakebed keeps going.
        var f = ctx.Fluid;
        bool inWaterEntry = f.Submersion >= SwimmingState.EntrySubmersion || f.HeadSubmerged;
        if (vars.TimeInState > 2f * ctx.Dt && !inWaterEntry
            && ctx.TryGetGround(out _) && ctx.Body.Velocity.Y >= 0f)
            return false;
        return true;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState = 0f;
        vars.EntryFrame  = ctx.CurrentFrame;
        ctx.Intents.Consume(IntentType.Dash, ctx.CurrentFrame, ctx.DashBufferFrames);
        // The chord's Space press belongs to the dash: a ground take-off already spent
        // it on the jump; mid-air it must not linger and double-jump (or wall-jump)
        // once Shift comes up.
        ctx.Intents.Consume(IntentType.Jump, ctx.CurrentFrame, ctx.JumpBufferFrames);
        abilities.HasDashed = true;
        var cfg = MovementConfig.Current;
        var f = ctx.Fluid;
        bool submerged = f.Submersion >= SwimmingState.ExitSubmersion || f.HeadSubmerged;
        if (submerged)
            abilities.WaterDashReadyFrame = ctx.CurrentFrame + SimFrames.FromSeconds(cfg.WaterDashCooldown, ctx.Dt);

        int facing = abilities.Facing == 0 ? 1 : abilities.Facing;
        Vector2 raw = ctx.Input.MouseWorldPosition - ctx.Body.Position;
        Vector2 dir = raw.LengthSquared() > 1e-6f ? Vector2.Normalize(raw) : new Vector2(facing, 0f);
        if (f.Submersion < SwimmingState.EntrySubmersion && !f.HeadSubmerged
            && ctx.TryGetGround(out _) && dir.Y > -MinTakeoffRise)
        {
            float x = MathF.Sqrt(1f - MinTakeoffRise * MinTakeoffRise);
            dir = new Vector2(dir.X >= 0f ? x : -x, -MinTakeoffRise);
        }
        if (MathF.Abs(dir.X) > 0.1f) abilities.Facing = dir.X > 0f ? 1 : -1;
        vars.DashDir = dir;
    }

    private static Vector2 ExitVelocity(Vector2 dir, float speedScale = 1f)
    {
        var v = dir * (BurstSpeed * speedScale * ExitCarry);
        if (v.Y < -MaxExitRise) v.Y = -MaxExitRise;
        return v;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        float t = vars.TimeInState;
        // Hitstop freezes the dash with the body (PreStep parks it); the clock waits too.
        if (!abilities.Combat.HitstopActive) vars.TimeInState += ctx.Dt;

        var cfg = MovementConfig.Current;
        var f = ctx.Fluid;
        bool inWater = f.Submersion >= SwimmingState.ExitSubmersion || f.HeadSubmerged;

        if (t < BurstSeconds)
        {
            // Hold the dash velocity outright and cancel gravity: nothing else steers
            // the body during the burst, the corrector included.
            float speed = inWater ? BurstSpeed * cfg.WaterDashSpeedScale : BurstSpeed;
            ctx.Body.Velocity     = vars.DashDir * speed;
            ctx.Body.AppliedForce = -ctx.Gravity;
            ApplyAmbient(ctx, ref vars, FoldProfile.None);
            return;
        }
        if (t - BurstSeconds < ctx.Dt)
            ctx.Body.Velocity = ExitVelocity(vars.DashDir, inWater ? cfg.WaterDashSpeedScale : 1f);

        if (inWater)
        {
            ctx.Body.AppliedForce = new Vector2(SwimmingState.SwimHorizontal(ctx), 0f);
            ApplyAmbient(ctx, ref vars, FoldProfile.None);
            return;
        }

        // Tail: Falling's air control, with the cap raised to the carry so it isn't
        // braked away in a frame.
        var m   = ctx.Modifiers;
        float cap = MathF.Max(cfg.MaxAirSpeed * m.MaxAirSpeed, MathF.Abs(ctx.Body.Velocity.X));
        ctx.Body.AppliedForce = new Vector2(
            AirControl.Apply(ctx, cfg.AirAccel * m.AirAccel, cap, cfg.AirDrag * m.AirDrag), 0f);
        ApplyAmbient(ctx, ref vars, FoldProfile.Fall);
    }
}
