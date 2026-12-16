using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Minecraft-analogue swimming state (Character/Movement/SwimmingState.cs).
// Active whenever the player is meaningfully submerged (with entry/exit hysteresis so
// bobbing at the surface never flickers states).
//
// Feel rules:
//   - Idle in water: gentle sink (buoyancy < 1 in PlayerCharacter's ambient bucket,
//     damped by viscous drag in FluidForces) — resting on the lake bed is stable.
//   - Left / Right: responsive horizontal swimming against or with water currents.
//   - Space / Up: swim upward (including climbing waterfalls); at the surface in open
//     water, tread smoothly near the waterline; beside a 1-block shoreline bank, Space
//     delivers a clean hop-out onto the ledge.
//   - Down: dive downward actively.
//   - Entering water refreshes air resources (HasDoubleJumped / HasDashed in PlayerCharacter).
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
    {
        var f = ctx.Fluid;
        if (f.Submersion < ExitSubmersion && !f.HeadSubmerged) return false;

        // Underwater / swimming: Space swims instead of burning DoubleJump, and walls/edges
        // don't hijack swimming into WallSlide or Dropdown.
        if (candidate is DoubleJumpingState or WallSlidingState or DropdownState)
            return true;

        // While head is submerged (deep water), keep Space as smooth upward swimming and
        // suppress dry-land jump/climb steals. Once the head breaks the surface, ground
        // jumps, wall-jumps, climbs, and ledge grabs are allowed to exit onto a bank.
        if (f.HeadSubmerged
            && candidate is JumpingState or RunningJumpState or CoveredJumpState
                or WallJumpingState or ClimbManeuverBase or StairClimbState)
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
        var m     = ctx.Modifiers;
        var fluid = ctx.Fluid;
        var force = Vector2.Zero;

        // Horizontal swimming: responsive accel toward swim speed cap; drag is 0 here so
        // FluidForces' viscous drag + water currents naturally carry an idle swimmer.
        force.X = AirControl.Apply(ctx,
            cfg.WaterSwimAccel    * m.AirAccel,
            cfg.WaterMaxSwimSpeed * m.MaxWalkSpeed,
            drag: 0f);

        bool swimUp   = ctx.Input.Space || ctx.Input.Up;
        bool diveDown = ctx.Input.Down && !swimUp;

        if (swimUp)
        {
            int dir = ctx.Intent.CurrentHorizontal;
            bool atSurface = !fluid.HeadSubmerged && fluid.Submersion < 0.78f;

            // Shoreline hop-out: holding Space at the water surface while pushing into a
            // climbable bank pops the player cleanly up onto the 1-tile ledge (classic
            // Minecraft water-exit feel).
            if (atSurface && ctx.Input.Space && dir != 0 && HasShorelineBank(ctx, dir)
                && ctx.Body.Velocity.Y > -cfg.WaterSurfaceHopSpeed * 0.75f)
            {
                ctx.Body.Velocity.Y = MathF.Min(ctx.Body.Velocity.Y, -cfg.WaterSurfaceHopSpeed);
                ctx.Intents.Consume(IntentType.Jump, ctx.CurrentFrame, ctx.JumpBufferFrames);
            }
            else if (fluid.HeadSubmerged || fluid.Submersion >= 0.65f)
            {
                // Fully submerged (or climbing a waterfall): strong upward swim stroke.
                float targetVy = -cfg.WaterMaxSwimUpSpeed;
                if (ctx.Body.Velocity.Y > targetVy && ctx.Dt > 0f)
                {
                    float need = (ctx.Body.Velocity.Y - targetVy) / ctx.Dt;
                    force.Y = -MathF.Min(cfg.WaterSwimUpAccel, need);
                }
            }
            else
            {
                // Treading water at the surface in open water: smoothly taper upward
                // thrust as submersion drops below ~0.65 so the head stays right above
                // the waterline without rocketing into the sky.
                float treadFactor = Math.Clamp((fluid.Submersion - 0.28f) / 0.37f, 0f, 1f);
                float maxRise     = cfg.WaterMaxSwimUpSpeed * 0.45f * treadFactor;
                float targetVy    = -maxRise;
                if (ctx.Body.Velocity.Y > targetVy && ctx.Dt > 0f)
                {
                    float need = (ctx.Body.Velocity.Y - targetVy) / ctx.Dt;
                    force.Y = -MathF.Min(cfg.WaterSwimUpAccel * treadFactor, need);
                }
            }
        }
        else if (diveDown)
        {
            float targetVy = cfg.WaterMaxDiveSpeed;
            if (ctx.Body.Velocity.Y < targetVy && ctx.Dt > 0f)
            {
                float need = (targetVy - ctx.Body.Velocity.Y) / ctx.Dt;
                force.Y = MathF.Min(cfg.WaterDiveAccel, need);
            }
        }

        ctx.Body.AppliedForce = force;
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }

    // True when a solid bank sits right beside the swimmer in `dir` (-1 or +1) at body/waterline
    // height, with open headroom above it so hopping out lands on top of the bank.
    private static bool HasShorelineBank(EnvironmentContext ctx, int dir)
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
