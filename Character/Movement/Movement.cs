using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The movement-state contract. Concrete states are grouped by move type:
//   LocomotionStates.cs — Standing, Crouched, Falling, Dropdown
//   JumpStates.cs       — Jumping, RunningJump, DoubleJumping, CoveredJump
//   WallStates.cs       — WallSliding, WallJumping
//   LedgeStates.cs      — LedgeGrab, LedgePull, LedgeJump
//   ClimbStates.cs      — Parkour (vault), Mantle, ArcJump (ClimbManeuverBase)
//   StairClimbState.cs  — StairClimb (a fold state: Standing's drive, free-climb profile)
//   ReactionStates.cs   — Stunned, Tumble
//
// The corrector solve is SHARED INFRASTRUCTURE, not a class of state — any
// state opts into as much of it as fits its physics:
//   - ApplyAmbient (every Update ends with one, on every return path): the
//     state hands the ambient layer a FoldProfile. A fold profile delegates
//     support/walk/brake/landing-catch to the lattice tracker and shapes its
//     plan (hover height, speed, rise); FoldProfile.None means the state owns
//     its own forces (it servos against fixed contacts, or is under someone
//     else's control) and the ambient layer does nothing.
//   - ManeuverCorrector.Apply: a committed maneuver whose future is PHYSICS
//     (a launch arc) predicts its guided coast and solves body-force
//     corrections around it, per-tick and as a trigger-by-feasibility probe
//     (the climb family — moving to the path tracker, see
//     Plans/PATH_TRACKER_UNIFICATION_PLAN.md phase 3).
//   - PathTracker.FollowPolyline: a GUIDED move follows an AUTHORED arc (a
//     retargeted clip) as a geometric path — beads, band, progress — with its
//     own capped channel set as the only actuator (LedgePull: the grip;
//     Dropdown: the feet).
// Whatever path a state uses, the applied solve's output is bookkept in
// CorrectorLedger (per-channel forces + per-contact tile attribution).
// Which movement-state field a soft contact belongs to (PhysicsContact.Owner) — how a
// state finds its own contact again in a restored constraint list. One value per
// field OF EACH REGISTERED INSTANCE: ResetTransient runs on every registry state, so
// a tag two instances share is adopted by both. The direction flyweights (one
// WallSliding / LedgeGrab per side) therefore get a tag per side — with a shared tag
// the off side kept a ref to the on side's contact after a restore, its idempotent
// Ensure… then skipped acquiring a contact of its own, and the replay diverged.
// CoveredJump encodes the float height it acquired at in the tag, since that height
// is part of what the contact means.
public enum SoftContactOwner : byte
{
    None = 0,
    CoveredGroundStand, CoveredGroundCrouch,
    LedgeWallLeft, LedgeFloorLeft, LedgeWallRight, LedgeFloorRight,
    WallSlideWallLeft, WallSlideGroundLeft, WallSlideWallRight, WallSlideGroundRight,
    WaterWallSlideWallLeft, WaterWallSlideWallRight,
}

public abstract class MovementState
{
    public abstract int ActivePriority { get; }
    public abstract int PassivePriority { get; }

    // Capabilities this state needs to be ENTERED. The selection loop skips this state
    // as a candidate while any required capability is in the frame's blocked mask
    // (currently: combat hitstun/stun blocks Jump). Does NOT gate continuation — a
    // running state keeps running via CheckConditions regardless. See MovementCapability.
    public virtual MovementCapability RequiredCapabilities => MovementCapability.None;

    // Resource declarations (Plans/MOVEMENT_RESOURCE_MODEL.md §3.3). Requires:
    // resources that must be available to enter and to continue (checked by
    // the FSM before CheckPreConditions / CheckConditions) — empty where
    // channel access is not what defines the state. Uses: what the state asks
    // the solver for; the fold's channel masks are (available ∧ Uses).
    public virtual MovementResource Requires => MovementResource.None;
    public virtual MovementResource Uses     => MovementResource.None;

    // Lets the currently-active state (and, for one frame after it exits, the
    // just-departed state — the loop queries PreviousState(0)) veto specific candidates
    // that priority alone would let win. Used to keep an owned maneuver (e.g. an
    // in-progress ledge pull) from being stolen by a higher-passive bystander. Default:
    // suppress nothing.
    public virtual bool Suppresses(MovementState candidate, EnvironmentContext ctx) => false;

    // CheckPreConditions (candidate selection) reads only ctx + abilities, never the
    // current activation's vars — so it keeps the lean signature. The lifecycle
    // methods below run on the active/transitioning state and carry MovementVars,
    // the plain-data per-activation state (see MovementVars).
    public abstract bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities);
    public abstract bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars);

    public virtual void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars) {}
    public virtual void Exit(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars) {}

    public abstract void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars);

    // Snapshot/restore hook (roadmap goal 4). The only per-player instance data left
    // on a movement state is its transient soft-contact ref cache(s) (_ground,
    // _source, _wall, …). A restore replaces Body.Constraints with clones of every
    // contact in captured order (see BodyState), so these caches would point at the
    // pre-restore objects. PlayerCharacter.RestoreState calls this on every registry
    // state to re-take its own clone by Owner tag (Owned) — null when it held none,
    // and the idempotent Ensure… then acquires as in normal play. Re-querying instead
    // is not equivalent: a held contact keeps its last pose when a refresh misses.
    // No-op for stateless states (Falling, Stunned, jumps without a source cache).
    public virtual void ResetTransient(PhysicsBody body) { }

    // The restored body's soft contact tagged `owner`, or null.
    protected static FloatingSurfaceDistance Owned(PhysicsBody body, SoftContactOwner owner)
    {
        foreach (var c in body.Constraints)
            if (c.Owner == (byte)owner && c is FloatingSurfaceDistance f) return f;
        return null;
    }

    // Tag a soft contact as `owner`'s and add it to the body.
    protected static void Hold(PhysicsBody body, FloatingSurfaceDistance c, SoftContactOwner owner)
    {
        c.Owner = (byte)owner;
        body.Constraints.Add(c);
    }

    protected void ApplyAmbient(EnvironmentContext ctx, ref MovementVars vars, in FoldProfile fold)
        => AmbientCorrector.Apply(ctx, fold, Uses, ref vars);
    protected static void ApplyAmbient(EnvironmentContext ctx, ref MovementVars vars, in FoldProfile fold, MovementResource uses)
        => AmbientCorrector.Apply(ctx, fold, uses, ref vars);

    // The animation-facing CATEGORY of this state (AnimTag.None = generic: the animator picks
    // by grounded/velocity). Replaces substring matching on state class names, which silently
    // broke on renames and false-matched future states. Same render-only contract as the
    // virtuals below: the sim never reads it.
    public virtual AnimTag AnimationTag => AnimTag.None;

    // True for states that are on their feet even when the ground probe misses: a vault
    // or stair climb lifts the body off the floor for a few frames, but an attack
    // started there should still be a GROUND attack (EnvironmentContext.GroundedForActions).
    // Sim-affecting, unlike the render-only virtuals around it.
    public virtual bool GroundedForActions => false;

    // Normalized progress [0,1] of a guided maneuver, exposed to the animation layer for
    // overlays whose clip time is driven by SPATIAL progress rather than a clock — a vault
    // advances by body position vs. the ledge corner, not elapsed time, so its hand overlay
    // can't be timed off ActionTime. Default 0 (states with no natural progress). Render-only:
    // the sim never reads it; it is derived from deterministic body/world data each Update.
    public virtual float AnimationProgress => 0f;

    // A world point a limb should GRIP during a guided maneuver — the ledge corner a vault hand
    // reaches for. The animation layer turns this into a FixedPoint pin (which bone is animation
    // policy, see CharacterAnimator) so the hand lands exactly on the feature instead of just
    // playing an approximate canned reach. Default none. Render-only, same contract as
    // AnimationProgress: derived from deterministic body/world data, the sim never reads it.
    public virtual bool TryAnimationGrip(out Vector2 target) { target = default; return false; }

    // Build a world-space AABB around `pos` with horizontal extents measured in the
    // player's facing frame (`backX` behind, `frontX` ahead; both signed along +facing)
    // and vertical extents in world Y-down (`topY` above, `bottomY` below).
    protected static BoundingBox FacingBox(Vector2 pos, int facing, float backX, float frontX, float topY, float bottomY)
    {
        int dir = facing == 0 ? 1 : facing;
        float x0 = pos.X + dir * backX;
        float x1 = pos.X + dir * frontX;
        return new BoundingBox(MathF.Min(x0, x1), pos.Y + topY, MathF.Max(x0, x1), pos.Y + bottomY);
    }

    // Upright standing visual hurtbox: conservatively tucked inside the player's visual
    // torso/head/hips (slightly narrower than Body.Bounds, extending modestly into the hips).
    public static BoundingBox DefaultHurtboxBounds(PhysicsBody body)
    {
        float hipDrop = MathF.Min(1.8f, MathF.Max(0f, MovementConfig.Current.FoldHoverOffset));
        return new BoundingBox(body.Position.X - 5.5f, body.Position.Y - 10.5f,
                               body.Position.X + 5.5f, body.Bounds.Bottom + hipDrop);
    }

    // Defensive hurtbox region for this movement state (world-space AABB).
    // States whose visual pose shifts or reshapes relative to the physics polygon
    // (jumps, shift-dash forward dive, crouch, wall slide, ledge hang, swim, tumble)
    // override this so hits match what the player sees on screen. Deterministic and
    // sim-only (never reads Animation/), so rollback stays exact.
    public virtual BoundingBox HurtboxBounds(PhysicsBody body, int facing, in MovementVars vars)
        => DefaultHurtboxBounds(body);
}
