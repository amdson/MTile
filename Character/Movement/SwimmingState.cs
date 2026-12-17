using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Swimming: active whenever the player is meaningfully submerged (entry/exit
// hysteresis so bobbing at the surface never flickers states).
//
// Feel rules (Plans/TODO_GROUP_D_PLAN.md §3, D7):
//   - Idle: neutral buoyancy hover (PlayerCharacter's gravityScale); at the surface the
//     swimmer floats head-out at WaterNeutralSubmersion.
//   - Up / Down / Left / Right: sluggish directional swimming (high drag, modest thrust);
//     Up still climbs waterfalls and treads calmly at the waterline.
//   - Space never swims: it is a jump, owned by WaterJumpState below.
//   - An underwater floor never walks: Swimming outranks Standing / Crouched.
//   - Water refreshes the double jump; the dash refreshes after WaterDashCooldown.
public class SwimmingState : MovementState
{
    public const float EntrySubmersion = 0.35f;
    public const float ExitSubmersion  = 0.15f;

    public override int ActivePriority  => MovementPriorities.SwimmingActive;
    public override int PassivePriority => MovementPriorities.SwimmingPassive;
    public override MovementResource Uses => MovementResource.Air | MovementResource.Hands;
    public override AnimTag AnimationTag => AnimTag.Swimming;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        var f = ctx.Fluid;
        return f.Submersion >= EntrySubmersion || f.HeadSubmerged;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        var f = ctx.Fluid;
        return f.Submersion >= ExitSubmersion || f.HeadSubmerged;
    }

    public override bool Suppresses(MovementState candidate, EnvironmentContext ctx)
        => SuppressesInWater(candidate, ctx);

    // Shared with WaterJumpState, so the frame a water jump hands back does not open a gap.
    internal static bool SuppressesInWater(MovementState candidate, EnvironmentContext ctx)
    {
        var f = ctx.Fluid;
        if (f.Submersion < ExitSubmersion && !f.HeadSubmerged) return false;

        // WaterJumpState owns every jump while swimming; floors don't walk, walls and
        // edges don't hijack swimming into WallSlide or Dropdown.
        if (candidate is StandingState or CrouchedState or DropdownState or WallSlidingState
                or JumpingState or CoveredJumpState or DoubleJumpingState
                or ZTrunkSlideState or ZTrunkJumpState)
            return true;

        // Head under: no wall jumps or climbs. Head out, they stay available for
        // getting onto a bank, except that a 1-tile bank's Space is the bank hop's.
        if (f.HeadSubmerged
            && candidate is WallJumpingState or LedgeGrabState or ClimbManeuverBase or StairClimbState)
            return true;
        if (candidate is WallJumpingState && WaterJumpState.CanBankHop(ctx))
            return true;

        return false;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState = 0f;
        // Drop any soft floor/wall contact inherited from dry-land states.
        ctx.Body.Constraints.RemoveAll(c => c is FloatingSurfaceDistance);
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState += ctx.Dt;

        var cfg   = MovementConfig.Current;
        var fluid = ctx.Fluid;
        var force = Vector2.Zero;

        bool swimUp   = ctx.Input.Up;
        bool diveDown = ctx.Input.Down && !swimUp;
        // Diagonals share the thrust of one cardinal direction.
        float diag = ctx.Intent.CurrentHorizontal != 0 && (swimUp || diveDown) ? 0.70710677f : 1f;

        // Horizontal: drag is 0 here, FluidForces' viscous drag + currents carry an idle swimmer.
        force.X = SwimHorizontal(ctx, diag);

        if (swimUp)
        {
            // Underwater (or in a waterfall) a full stroke; at the surface the thrust
            // tapers off so holding Up treads at the waterline instead of bobbing out.
            float taper = fluid.HeadSubmerged || fluid.Submersion >= SurfaceTreadSubmersion
                ? 1f
                : Math.Clamp((fluid.Submersion - 0.45f) / (SurfaceTreadSubmersion - 0.45f), 0f, 1f);
            float targetVy = -cfg.WaterMaxSwimUpSpeed * taper;
            if (ctx.Body.Velocity.Y > targetVy && ctx.Dt > 0f)
            {
                float need = (ctx.Body.Velocity.Y - targetVy) / ctx.Dt;
                force.Y = -MathF.Min(cfg.WaterSwimUpAccel * diag * taper, need);
            }
        }
        else if (diveDown)
        {
            float targetVy = cfg.WaterMaxDiveSpeed;
            if (ctx.Body.Velocity.Y < targetVy && ctx.Dt > 0f)
            {
                float need = (targetVy - ctx.Body.Velocity.Y) / ctx.Dt;
                force.Y = MathF.Min(cfg.WaterDiveAccel * diag, need);
            }
        }
        else if (!fluid.HeadSubmerged)
        {
            // Idle at the surface: extra vertical damping so the buoyancy ramp settles the
            // body onto the neutral line (head out) instead of coasting past it. Head-under
            // (deep water, waterfalls) is left to drag and currents.
            force.Y = -ctx.Body.Velocity.Y * IdleSurfaceDamping;
        }

        ctx.Body.AppliedForce = force;
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }

    // 1/s. With water drag this about critically damps the buoyancy ramp at the surface.
    private const float IdleSurfaceDamping = 10f;

    // Submersion below which (head out) Up's thrust tapers to tread at the surface.
    private const float SurfaceTreadSubmersion = 0.72f;

    internal static float SwimHorizontal(EnvironmentContext ctx, float scale = 1f)
    {
        var cfg = MovementConfig.Current;
        var m   = ctx.Modifiers;
        return AirControl.Apply(ctx,
            cfg.WaterSwimAccel    * m.AirAccel * scale,
            cfg.WaterMaxSwimSpeed * m.MaxWalkSpeed,
            drag: 0f);
    }

    // True when a solid bank sits right beside the swimmer in `dir` (-1 or +1) at body/waterline
    // height, with open headroom above it so hopping out lands on top of the bank.
    internal static bool HasShorelineBank(EnvironmentContext ctx, int dir)
    {
        if (ctx.Chunks == null) return false;
        const int T = Chunk.TileSize;
        var b = ctx.Body.Bounds;
        float probeX = dir > 0 ? b.Right + 4f : b.Left - 4f;
        int gx = (int)MathF.Floor(probeX / T);
        int gyMid  = (int)MathF.Floor(ctx.Body.Position.Y / T);
        int gyFeet = (int)MathF.Floor((b.Bottom - 1f) / T);

        for (int gy = gyMid; gy <= gyFeet; gy++)
        {
            if (ctx.Chunks.IsSolidCell(gx, gy) && !ctx.Chunks.IsSolidCell(gx, gy - 1))
                return true;
        }
        return false;
    }
}

// Space while swimming (D7): the jump the water allows, picked once at Enter.
//   1. SurfaceHop  — head out at the surface, pushing into a 1-tile bank: hop onto it.
//   2. FloorPush   — an underwater floor underfoot: push off it. No cooldown.
//   3. DoubleJump  — anywhere else, a weak burst gated by WaterDoubleJumpCooldown
//                    (its own cooldown; HasDoubleJumped is untouched).
// Each is a launch velocity plus a hold force while Space stays held, ended by a fixed
// max hold time: under neutral buoyancy a rising body never falls back, so a vy-based
// exit (the dry JumpingState's) would never fire. Then SwimmingState resumes, or
// FallingState if the jump left the water.
public class WaterJumpState : MovementState
{
    public override int ActivePriority  => MovementPriorities.WaterJumpActive;
    public override int PassivePriority => MovementPriorities.WaterJumpPassive;
    public override MovementResource Uses => MovementResource.Air | MovementResource.Hands;
    public override MovementCapability RequiredCapabilities => MovementCapability.Jump;
    public override AnimTag AnimationTag => AnimTag.DoubleJump;

    public override bool Suppresses(MovementState candidate, EnvironmentContext ctx)
        => SwimmingState.SuppressesInWater(candidate, ctx);

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        if (ctx.Input.Shift) return false;   // Shift+Space is the dash
        // Only out of swimming: a submersion test alone would let this outbid the dry
        // ground jumps while wading.
        if (ctx.PreviousState(0) is not SwimmingState) return false;
        if (!ctx.Intents.Peek(IntentType.Jump, ctx.CurrentFrame, out _, ctx.JumpBufferFrames)) return false;
        return TryPick(ctx, abilities, out _);
    }

    private static bool TryPick(EnvironmentContext ctx, PlayerAbilityState abilities, out WaterJumpKind kind)
    {
        if (CanBankHop(ctx))
        {
            kind = WaterJumpKind.SurfaceHop;
            return true;
        }
        if (HasUnderwaterFloor(ctx))
        {
            kind = WaterJumpKind.FloorPush;
            return true;
        }
        kind = WaterJumpKind.DoubleJump;
        return ctx.CurrentFrame >= abilities.WaterDoubleJumpReadyFrame;
    }

    // Head-out submersion below which a bank hop can fire (the idle float sits under it).
    private const float SurfaceHopSubmersion = 0.78f;

    // Head out at the surface, pushing toward a 1-tile bank.
    internal static bool CanBankHop(EnvironmentContext ctx)
    {
        var f = ctx.Fluid;
        int dir = ctx.Intent.CurrentHorizontal;
        return !f.HeadSubmerged && f.Submersion < SurfaceHopSubmersion && dir != 0
            && SwimmingState.HasShorelineBank(ctx, dir);
    }

    private static bool HasUnderwaterFloor(EnvironmentContext ctx)
        => ctx.Legs || ctx.TryGetGround(out _);

    private static float MaxHoldTime(WaterJumpKind kind)
    {
        var cfg = MovementConfig.Current;
        return kind switch
        {
            WaterJumpKind.SurfaceHop => cfg.WaterSurfaceHopMaxHoldTime,
            WaterJumpKind.FloorPush  => cfg.WaterFloorPushMaxHoldTime,
            _                        => cfg.WaterDoubleJumpMaxHoldTime,
        };
    }

    private static float HoldForce(WaterJumpKind kind)
    {
        var cfg = MovementConfig.Current;
        return kind switch
        {
            WaterJumpKind.SurfaceHop => cfg.WaterSurfaceHopHoldForce,
            WaterJumpKind.FloorPush  => cfg.WaterFloorPushHoldForce,
            _                        => cfg.WaterDoubleJumpHoldForce,
        };
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
        => !abilities.Combat.GuardRecoilJumpLocked
        && !vars.JumpReleased
        && vars.TimeInState < MaxHoldTime(vars.WaterJumpKind);

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        TryPick(ctx, abilities, out var kind);
        vars.WaterJumpKind = kind;
        vars.TimeInState   = 0f;
        vars.JumpReleased  = !ctx.Input.Space;
        ctx.Intents.Consume(IntentType.Jump, ctx.CurrentFrame, ctx.JumpBufferFrames);
        ctx.Body.Constraints.RemoveAll(c => c is FloatingSurfaceDistance);

        var cfg = MovementConfig.Current;
        int dir = ctx.Intent.CurrentHorizontal;
        if (dir != 0) abilities.Facing = dir;
        ref var v = ref ctx.Body.Velocity;
        switch (kind)
        {
            case WaterJumpKind.SurfaceHop:
                v.Y = MathF.Min(v.Y, -cfg.WaterSurfaceHopSpeed);
                break;
            case WaterJumpKind.FloorPush:
                v.Y = MathF.Min(v.Y, -cfg.WaterFloorPushSpeed);
                if (dir != 0) v.X = dir * MathF.Max(dir * v.X, cfg.WaterFloorPushHorizBoost);
                break;
            default:
                v.Y = MathF.Min(v.Y, -cfg.WaterDoubleJumpSpeed);
                if (dir != 0)
                    v.X = dir * MathF.Max(dir * v.X, cfg.WaterDoubleJumpSpeed * cfg.WaterDoubleJumpHorizScale);
                abilities.WaterDoubleJumpReadyFrame =
                    ctx.CurrentFrame + SimFrames.FromSeconds(cfg.WaterDoubleJumpCooldown, ctx.Dt);
                break;
        }
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState += ctx.Dt;
        if (!ctx.Input.Space) vars.JumpReleased = true;

        var force = new Vector2(SwimmingState.SwimHorizontal(ctx), 0f);
        if (!vars.JumpReleased) force.Y = HoldForce(vars.WaterJumpKind);
        ctx.Body.AppliedForce = force;
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }
}
