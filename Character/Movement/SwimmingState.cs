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

    // Conservative leaning swim hurtbox inside the visual body (swim_stroke.json).
    public override BoundingBox HurtboxBounds(PhysicsBody body, int facing, in MovementVars vars)
        => FacingBox(body.Position, facing, -6.5f, 6.0f, -9.5f, 10.0f);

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
        // edges don't hijack swimming into WallSlide or Dropdown, and underwater terrain
        // never triggers dry-land stair climbs, vaults, or 2-block arcs.
        if (candidate is StandingState or CrouchedState or DropdownState or WallSlidingState
                or JumpingState or CoveredJumpState or DoubleJumpingState
                or ZTrunkSlideState or ZTrunkJumpState
                or StairClimbState or (ClimbManeuverBase and not MantleState))
            return true;

        // Head under: no ledge grabs or mantles. Wall jumps stay open on climbable wet
        // walls (waterfalls and tall submerged faces) so players can wall-climb up
        // waterfalls; a 1-tile dry shoreline bank keeps Space for SurfaceHop instead.
        if (f.HeadSubmerged && candidate is LedgeGrabState or MantleState)
            return true;
        if (candidate is WallJumpingState wj
            && (WaterJumpState.CanBankHop(ctx)
                || (f.HeadSubmerged && !WaterWallSlideState.CanWallClimbInWater(ctx, wj.WallDir))))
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
        else if (!fluid.HeadSubmerged && ctx.Body.Velocity.Y > 0f)
        {
            // Idle at the surface: extra vertical damping on downward motion so the buoyancy
            // ramp settles the body onto the neutral line (head out) instead of coasting past
            // it, without braking upward surface hops, water double jumps, or floor push-offs.
            // Head-under (deep water, waterfalls) is left to drag and currents.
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

    // Locates a dry 1-tile shoreline bank lip right beside the swimmer in `dir` (-1 or +1)
    // at or within MantleMaxRise above the waterline, with dry open headroom on top so
    // hopping or auto-mantling out lands standing on the bank (never an underwater step).
    internal static bool TryFindShorelineBank(EnvironmentContext ctx, int dir, out Vector2 corner, out float ceilY)
    {
        corner = default;
        ceilY = float.NegativeInfinity;
        if (ctx.Chunks == null || (dir != 1 && dir != -1)) return false;
        var f = ctx.Fluid;
        if (!f.InWater) return false;

        const int T = Chunk.TileSize;
        var cfg = MovementConfig.Current;
        var b = ctx.Body.Bounds;
        float probeX = dir > 0 ? b.Right + 4f : b.Left - 4f;
        int gx = (int)MathF.Floor(probeX / T);
        float waterY = float.IsFinite(f.SurfaceY) ? f.SurfaceY : b.Top;
        int gyTop  = (int)MathF.Floor((waterY - cfg.MantleMaxRise) / T);
        int gyFeet = (int)MathF.Floor((b.Bottom - 1f) / T);

        for (int gy = gyTop; gy <= gyFeet; gy++)
        {
            if (!ctx.Chunks.IsSolidCell(gx, gy)) continue;
            if (ctx.Chunks.IsSolidCell(gx, gy - 1)) continue;
            if (ctx.Chunks.GetCellFluid(gx, gy - 1) != Fluid.None) continue;
            if (ctx.Chunks.IsSolidCell(gx - dir, gy) || ctx.Chunks.IsSolidCell(gx - dir, gy - 1)) continue;

            float bankTopY = gy * (float)T;
            float riseAboveWater = waterY - bankTopY;
            if (riseAboveWater < -1f || riseAboveWater > cfg.MantleMaxRise) continue;

            float edgeX = dir > 0 ? gx * (float)T : (gx + 1) * (float)T;
            var lip = new Vector2(edgeX, bankTopY);
            if (!CorrectorChannels.InGripReach(ctx.Body.Position, lip)) continue;
            if (!Affordances.Standable(ctx.Chunks, lip, dir)) continue;

            float ceil = float.NegativeInfinity;
            int scanTop = gy - 1 - (int)MathF.Ceiling(cfg.CorridorWindowUp / T);
            for (int cy = gy - 1; cy >= scanTop; cy--)
            {
                if (ctx.Chunks.IsSolidCell(gx, cy))
                {
                    ceil = (cy + 1) * (float)T;
                    break;
                }
            }
            corner = lip;
            ceilY = ceil;
            return true;
        }
        return false;
    }

    // True when a dry solid bank sits right beside the swimmer in `dir` (-1 or +1) at
    // waterline height, with dry open headroom above it so hopping/mantling out lands on top.
    internal static bool HasShorelineBank(EnvironmentContext ctx, int dir)
        => TryFindShorelineBank(ctx, dir, out _, out _);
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

    public override BoundingBox HurtboxBounds(PhysicsBody body, int facing, in MovementVars vars)
        => FacingBox(body.Position, facing, -5.5f, 5.5f, -8.5f, 11.0f);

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
        => ctx.TryGetGround(out var g)
        && (g.Position.Y - ctx.Body.Bounds.Bottom) <= 5f
        && ctx.Body.Velocity.Y >= -30f;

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

// Wet wall-slide (waterfalls & tall submerged walls): pressing into a solid cliff face
// while in water grips the slick wall, slides smoothly down against the cascade with
// WallSlidingState's drag curve (or creeps up when holding Up), and lets Space fire
// WallJumpingState straight up the waterfall even while head-submerged.
public class WaterWallSlideState : MovementState
{
    private readonly int _wallDir;
    public int WallDir => _wallDir;
    private FloatingSurfaceDistance _wall;
    private readonly SoftContactOwner _wallOwner;

    public WaterWallSlideState(int wallDir)
    {
        _wallDir   = wallDir;
        _wallOwner = wallDir > 0 ? SoftContactOwner.WaterWallSlideWallRight
                                 : SoftContactOwner.WaterWallSlideWallLeft;
    }

    public override void ResetTransient(PhysicsBody body)
        => _wall = Owned(body, _wallOwner);

    public override int ActivePriority  => MovementPriorities.WaterWallSlideActive;
    public override int PassivePriority => MovementPriorities.WaterWallSlidePassive;
    public override MovementResource Uses => MovementResource.Air | MovementResource.Hands;
    public override MovementCapability RequiredCapabilities => MovementCapability.WallCling;
    public override AnimTag AnimationTag => AnimTag.WallSlide;

    // True when a climbable wet vertical wall sits in `wallDir`:
    //   - inside a waterfall (downward flow > 0.2), any solid wall face up to the cliff lip;
    //   - in calm water while head-out, only a wall rising at least 2 tiles above the
    //     waterline (never intercepting a 1-tile dry shoreline bank that MantleState or
    //     SurfaceHop should exit onto);
    //   - in calm deep water while head-under, a vertical face extending at least one tile
    //     above the contact row (so 1-tile underwater steps stay pure swimming).
    internal static bool CanWallClimbInWater(EnvironmentContext ctx, int wallDir)
    {
        if (ctx.Chunks == null) return false;
        if (!ctx.TryGetWall(wallDir, out var wall)) return false;
        if (ctx.Fluid.Flow.Y > 0.2f) return true;
        if (SwimmingState.HasShorelineBank(ctx, wallDir)) return false;

        const int T = Chunk.TileSize;
        int gx = (int)MathF.Floor((wall.Position.X + wallDir * 2f) / T);
        if (!ctx.Fluid.HeadSubmerged && float.IsFinite(ctx.Fluid.SurfaceY))
        {
            int waterRow = (int)MathF.Floor(ctx.Fluid.SurfaceY / T);
            return ctx.Chunks.IsSolidCell(gx, waterRow)
                && ctx.Chunks.IsSolidCell(gx, waterRow - 1)
                && ctx.Chunks.IsSolidCell(gx, waterRow - 2);
        }

        int gy = (int)MathF.Floor(wall.Position.Y / T);
        return ctx.Chunks.IsSolidCell(gx, gy) && ctx.Chunks.IsSolidCell(gx, gy - 1);
    }

    private static bool IsOnUnderwaterFloor(EnvironmentContext ctx)
        => ctx.TryGetGround(out var g) && (g.Position.Y - ctx.Body.Bounds.Bottom) <= 5f;

    private bool PressingIntoWall(EnvironmentContext ctx)
        => (_wallDir == 1 && ctx.Input.Right) || (_wallDir == -1 && ctx.Input.Left);

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        var f = ctx.Fluid;
        if (f.Submersion < SwimmingState.EntrySubmersion && !f.HeadSubmerged) return false;
        return PressingIntoWall(ctx)
            && !ctx.TryGetCeiling(out _)
            && !IsOnUnderwaterFloor(ctx)
            && CanWallClimbInWater(ctx, _wallDir);
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        var f = ctx.Fluid;
        if (f.Submersion < SwimmingState.ExitSubmersion && !f.HeadSubmerged) return false;
        return PressingIntoWall(ctx)
            && !ctx.TryGetCeiling(out _)
            && !IsOnUnderwaterFloor(ctx)
            && CanWallClimbInWater(ctx, _wallDir);
    }

    public override bool Suppresses(MovementState candidate, EnvironmentContext ctx)
    {
        // Space on a wet wall belongs to WallJumpingState, not WaterJumpState or dry jumps.
        if (candidate is WaterJumpState) return true;
        return SwimmingState.SuppressesInWater(candidate, ctx);
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState = 0f;
        ctx.Body.Constraints.RemoveAll(c => c is FloatingSurfaceDistance);
        EnsureWall(ctx);
        abilities.Facing = _wallDir;
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        if (_wall != null) ctx.Body.Constraints.Remove(_wall);
        _wall = null;
    }

    private void EnsureWall(EnvironmentContext ctx)
    {
        if (_wall == null && ctx.TryGetWall(_wallDir, out var contact))
        {
            _wall = contact;
            Hold(ctx.Body, _wall, _wallOwner);
        }
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState += ctx.Dt;
        EnsureWall(ctx);
        abilities.Facing = _wallDir;
        abilities.HasDoubleJumped = false;

        if (ctx.TryGetWall(_wallDir, out var refreshed) && _wall != null)
        {
            _wall.Position    = refreshed.Position;
            _wall.Normal      = refreshed.Normal;
            _wall.MinDistance = refreshed.MinDistance;
        }

        var cfg   = MovementConfig.Current;
        float vy  = ctx.Body.Velocity.Y;
        var force = Vector2.Zero;

        if (ctx.Input.Up && !ctx.Input.Down)
        {
            // Holding Up against a waterfall face still ascends smoothly like swimming,
            // while tapping Space fires WallJumpingState straight up the cliff.
            float targetVy = -cfg.WaterMaxSwimUpSpeed;
            if (vy > targetVy && ctx.Dt > 0f)
            {
                float need = (vy - targetVy) / ctx.Dt;
                force.Y = -MathF.Min(cfg.WaterSwimUpAccel, need);
            }
        }
        else if (vy > 0f)
        {
            float terminalSpeed = ctx.Input.Down
                ? cfg.FastSlideTerminalSpeed
                : cfg.SlideTerminalSpeed;
            force.Y = -(vy / terminalSpeed) * cfg.SlideDrag;
        }

        ctx.Body.AppliedForce = force;
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }
}
