using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Tree trunks on z = -1 (Plans/TODO_GROUP_D_PLAN.md §2.6 B, D5). The body passes in front
// of a trunk, so there is no wall to push against: both states steer with forces and
// read the trunk from EnvironmentContext.ZOverlap. No continuous climbing: the slide
// only clings or slides, and height is gained by repeated jump-climbs.

// Cling to or slide down a trunk.
//   Up      cling: vy braked to 0, gravity cancelled, pulled to the trunk's center.
//   neutral / toward the trunk: slow slide (ZTrunkSlideTerminalSpeed).
//   Down    fast slide (FastSlideTerminalSpeed).
//   any other direction (away, or sideways while centered) without Up: let go.
// Entered while not rising (vy >= 0) on an airborne dry trunk when holding Up (cling),
// Down (fast slide), or horizontally toward the trunk center (within 1 tile, past
// TowardMargin). Grounded runners and bodies already past the trunk's center never snag;
// the velocity gate keeps the slide from catching a jump-climb on the way up.
public class ZTrunkSlideState : MovementState
{
    public override int ActivePriority  => MovementPriorities.ZTrunkSlideActive;
    public override int PassivePriority => MovementPriorities.ZTrunkSlidePassive;
    public override MovementResource Uses => MovementResource.Air | MovementResource.Hands;
    public override MovementCapability RequiredCapabilities => MovementCapability.WallCling;
    public override AnimTag AnimationTag => AnimTag.ZTrunkSlide;

    // px: the trunk's center must lie at least this far in the held direction for the
    // press to count as "toward" it. Centered, a sideways press lets go (and never snags).
    private const float TowardMargin = 2f;

    // A trunk the body can hold onto right now: overlapped, airborne, no ceiling, not
    // swimming. Swimming (18) cannot preempt the slide, so the slide lets go itself.
    internal static bool OnTrunk(EnvironmentContext ctx)
        => ctx.ZOverlap.HasClimbSurface
        && Dry(ctx)
        && !IsGrounded(ctx)
        && !ctx.TryGetCeiling(out _);

    internal static bool Dry(EnvironmentContext ctx)
        => ctx.Fluid.Submersion < SwimmingState.EntrySubmersion && !ctx.Fluid.HeadSubmerged;

    // The player asks for the trunk: Up held, not rising.
    internal static bool WantsCling(EnvironmentContext ctx)
        => ctx.Input.Up && ctx.Body.Velocity.Y >= 0f && OnTrunk(ctx);

    // Holding horizontally toward the overlapped trunk center (within 1 tile), clear of
    // TowardMargin so centered or moving-away passes never snag or thrash with CheckConditions.
    internal static bool PressingTowardTrunk(EnvironmentContext ctx)
    {
        int dir = ctx.Intent.CurrentHorizontal;
        if (dir == 0) return false;
        float dx = ctx.ZOverlap.ClimbCenterX - ctx.Body.Position.X;
        return dir * dx > TowardMargin && MathF.Abs(dx) <= Chunk.TileSize;
    }

    // Enter a cling or slide while not rising on an airborne trunk: Up (cling), Down
    // (fast slide), or pressing horizontally toward the trunk center.
    internal static bool WantsSlide(EnvironmentContext ctx)
        => ctx.Body.Velocity.Y >= 0f
        && OnTrunk(ctx)
        && (ctx.Input.Up || ctx.Input.Down || PressingTowardTrunk(ctx));

    // Grounded guard combining WallSlidingState's tight ground-probe check with the
    // C-space floor probes (Support / Legs) so walking or crouching past a trunk never snags.
    private static bool IsGrounded(EnvironmentContext ctx)
        => IsActuallyGrounded(ctx) || StandingState.IsStandingGround(ctx) || ctx.Legs;

    // WallSlidingState's tight test: the slide's own ground probe has slack.
    private static bool IsActuallyGrounded(EnvironmentContext ctx)
    {
        if (!ctx.TryGetGround(out var ground)) return false;
        return ground.Position.Y - ctx.Body.Position.Y <= 2f * PlayerCharacter.Radius + 2f;
    }

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
        => WantsSlide(ctx);

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        if (!OnTrunk(ctx)) return false;
        if (ctx.Input.Up || ctx.Input.Down) return true;
        int dir = ctx.Intent.CurrentHorizontal;
        return dir == 0 || dir * (ctx.ZOverlap.ClimbCenterX - ctx.Body.Position.X) > TowardMargin;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState = 0f;
        ctx.Body.Constraints.RemoveAll(c => c is FloatingSurfaceDistance);
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState += ctx.Dt;
        abilities.ZTrunkSlideFrame = ctx.CurrentFrame;
        abilities.HasDoubleJumped  = false;

        var cfg = MovementConfig.Current;
        var z   = ctx.ZOverlap;
        var v   = ctx.Body.Velocity;
        bool cling = ctx.Input.Up;

        float targetVy, rate;
        if (cling)               { targetVy = 0f;                           rate = cfg.ZTrunkClingDrag; }
        else if (ctx.Input.Down) { targetVy = cfg.FastSlideTerminalSpeed;   rate = cfg.ZTrunkSlideResponse; }
        else                     { targetVy = cfg.ZTrunkSlideTerminalSpeed; rate = cfg.ZTrunkSlideResponse; }
        // Net vertical acceleration toward the target speed, never pulling down harder
        // than gravity would. Gravity and fall drag are added after this, so cancel them.
        float ay = MathF.Min((targetVy - v.Y) * rate, ctx.Gravity.Y);
        float fy = ay - ctx.Gravity.Y - ctx.ExternalAccel.Y;

        // Damp sideways momentum so a narrow trunk isn't overshot; center while clinging.
        float fx = -v.X * cfg.ZTrunkHorizontalDrag;
        if (cling && !float.IsNaN(z.ClimbCenterX))
            fx += (z.ClimbCenterX - ctx.Body.Position.X) * cfg.ZTrunkCenteringStiffness;

        ctx.Body.AppliedForce = new Vector2(fx, fy);
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }
}

// Space off a trunk. Picked at Enter:
//   Left / Right held (with or without Up): a sideways kick in that direction (either way:
//     the trunk is behind the body, it has no "away" side).
//   No horizontal input (while clinging/sliding or holding Up): a vertical jump-climb,
//     steered toward the trunk above so it follows a leaning one unless the player steers
//     Left / Right mid-jump.
// Both hold like WallJumpingState (hold force until release or WallJumpMaxHoldTime).
// Fires off the slide, within SlideGraceFrames of letting go, while holding Up on a trunk
// (even mid-rise once rise speed decays, so rhythmic climbs aren't stolen by DoubleJump),
// or airborne with Left / Right held across a trunk for instant tree-to-tree wall-jumps.
// Neutral Space without Up or a slide still falls through to DoubleJumpingState. Never
// from the ground (the ground jump's) or out of another jump (Passive 44 is under every
// launch's Active).
public class ZTrunkJumpState : MovementState
{
    // Frames after letting go of the slide that Space still kicks off the trunk
    // (pressing away a frame or two before Space releases the slide first).
    private const int SlideGraceFrames = 6;

    // Fraction of vertical climb launch speed below which a mid-rise Up + Space tap may
    // re-enter ZTrunkJumpState. Keeps rhythmic jump-climbing responsive (claims the press
    // before DoubleJumpingState can steal it) while preventing 30 Hz velocity compounding.
    private const float MidRiseRejumpVelRatio = 0.75f;

    // Render-only cache synced from MovementVars.ZTrunkJumpVertical in Enter and Update
    // so rollback restores never get stuck reporting the wrong clip tag.
    private bool _vertical;
    public override void ResetTransient(PhysicsBody body) => _vertical = false;

    public override int ActivePriority  => MovementPriorities.ZTrunkJumpActive;
    public override int PassivePriority => MovementPriorities.ZTrunkJumpPassive;
    public override MovementResource Uses => MovementResource.Air | MovementResource.Hands;
    public override MovementCapability RequiredCapabilities => MovementCapability.Jump;
    public override AnimTag AnimationTag => _vertical ? AnimTag.WallJumpInward : AnimTag.WallJump;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        if (ctx.Input.Shift) return false;   // Shift+Space is the dash
        if (ctx.CurrentFrame < abilities.ZTrunkJumpReadyFrame) return false;
        if (!ctx.Intents.Peek(IntentType.Jump, ctx.CurrentFrame, out _, ctx.JumpBufferFrames)) return false;
        if (JumpingState.HasGroundSource(ctx)) return false;
        if (!ctx.ZOverlap.HasClimbSurface || !ZTrunkSlideState.Dry(ctx)) return false;

        var prev = ctx.PreviousState(0);
        if (prev is ZTrunkSlideState || ctx.CurrentFrame - abilities.ZTrunkSlideFrame <= SlideGraceFrames)
            return true;

        if (StandingState.IsStandingGround(ctx)) return false;

        // Rhythmic Up + Space climbing on a trunk: allow re-entry once upward speed has
        // decayed below MidRiseRejumpVelRatio of ZTrunkClimbJumpVelY (negative).
        if (ctx.Input.Up
            && ctx.Body.Velocity.Y >= MovementConfig.Current.ZTrunkClimbJumpVelY * MidRiseRejumpVelRatio)
            return true;

        // Airborne across a trunk with a horizontal direction held: instant lateral wall-jump.
        return ctx.Intent.CurrentHorizontal != 0;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
        => !abilities.Combat.GuardRecoilJumpLocked
        && !vars.JumpReleased
        && vars.TimeInState < MovementConfig.Current.WallJumpMaxHoldTime;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        var cfg = MovementConfig.Current;
        vars.TimeInState  = 0f;
        vars.JumpReleased = !ctx.Input.Space;
        ctx.Intents.Consume(IntentType.Jump, ctx.CurrentFrame, ctx.JumpBufferFrames);
        ctx.Body.Constraints.RemoveAll(c => c is FloatingSurfaceDistance);
        abilities.ZTrunkJumpReadyFrame = ctx.CurrentFrame + SimFrames.FromSeconds(cfg.ZTrunkJumpCooldown, ctx.Dt);
        abilities.ZTrunkSlideFrame     = int.MinValue / 2;   // the grace is spent

        int dir = ctx.Intent.CurrentHorizontal;
        bool vertical = dir == 0;
        vars.ZTrunkJumpVertical = vertical;
        _vertical = vertical;

        ref var v = ref ctx.Body.Velocity;
        if (vertical)
        {
            v.Y = MathF.Min(v.Y, cfg.ZTrunkClimbJumpVelY);
            v.X = FollowSpeed(ctx);
        }
        else
        {
            v = new Vector2(dir * cfg.ZTrunkWallJumpVelX, MathF.Min(v.Y, cfg.ZTrunkWallJumpVelY));
            abilities.Facing = dir;
        }
    }

    // Sideways speed that carries the body onto the trunk above (a leaning trunk) or
    // keeps it on this one.
    private static float FollowSpeed(EnvironmentContext ctx)
    {
        var z = ctx.ZOverlap;
        float target = z.HasClimbAbove ? z.ClimbAboveX : z.ClimbCenterX;
        if (float.IsNaN(target)) return ctx.Body.Velocity.X;
        float cap = MovementConfig.Current.ZTrunkWallJumpVelX;
        return Math.Clamp((target - ctx.Body.Position.X) * MovementConfig.Current.ZTrunkClimbFollowGain, -cap, cap);
    }

    // 1/s: how fast a jump-climb's sideways speed follows FollowSpeed.
    private const float FollowResponse = 12f;

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        _vertical = vars.ZTrunkJumpVertical;
        vars.TimeInState += ctx.Dt;
        if (!ctx.Input.Space) vars.JumpReleased = true;

        var cfg = MovementConfig.Current;
        var m   = ctx.Modifiers;
        var force = new Vector2(0f, cfg.WallJumpHoldForce);
        if (vars.ZTrunkJumpVertical && ctx.Intent.CurrentHorizontal == 0)
            force.X = (FollowSpeed(ctx) - ctx.Body.Velocity.X) * FollowResponse;
        else
            force.X = AirControl.Apply(ctx,
                cfg.WallJumpAirAccel    * m.AirAccel,
                cfg.WallJumpMaxAirSpeed * m.MaxAirSpeed,
                cfg.WallJumpAirDrag     * m.AirDrag);

        ctx.Body.AppliedForce = force;
        ApplyAmbient(ctx, ref vars, FoldProfile.Jump);
    }
}
