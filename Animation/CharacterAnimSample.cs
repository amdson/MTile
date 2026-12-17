using System;
using Microsoft.Xna.Framework;

namespace MTile;

// A limb pinned to a fixed world point over a window — an EXTERNAL contact (a hand on a ledge
// corner, a hand/foot on a wall during a slide). The solver bends the limb (Δθ) at the HARD
// weight tier to hold `Bone`'s far tip at `Target` on both axes. Render-only, like the rest of
// the animation boundary; the host/movement layer supplies these from surfaces it already
// resolved (see Plans/ANIMATION_SOLVER_PLAN §11.5).
public readonly struct ExternalPin
{
    public readonly string  Bone;    // rig bone whose far tip is pinned (e.g. "arm_l_lower" = the hand)
    public readonly Vector2 Target;  // world point to hold that tip at
    public ExternalPin(string bone, Vector2 target) { Bone = bone; Target = target; }
}

// A no-penetration FACE the solver keeps the rig's limb tips behind-free of: the solid lies
// BEHIND the face (against `Normal`); free space is where `Normal·(q − Point)` is positive.
// A face is a finite SEGMENT centred on `Point`, running ±HalfLength along the tangent
// t = (−Normal.Y, Normal.X); HalfLength = ∞ makes it a whole half-plane (the wall-slide wall,
// hand-built test planes). ExtLo/ExtHi extend the span in which "behind this face" still
// means "inside solid" past the segment's −t / +t end — set at a CONCAVE end, where the
// solid carries on past the face (a floor meeting a wall's foot); 0 at a convex corner.
// NoPenetrationConstraint folds every face masked to a bone into ONE potential (see there).
// Supplied by the host from a surface the movement layer already resolved (the wall-slide
// wall) or extracted from nearby exposed tile faces (TerrainSurfaces). Render-only; `Normal`
// is unit.
public readonly struct SolverSurface
{
    public readonly Vector2 Point;   // the face's centre (world)
    public readonly Vector2 Normal;  // unit outward normal — points into free space
    public readonly float   Margin;  // keep limb points at least this far out along Normal (world px)
    // Which rig bones this surface constrains, as a bitmask over skeleton bone indices
    // (bit b = bone b). -1 = all bones (the wall-slide wall). Terrain surfaces carry only
    // the tip bones they were extracted FOR, so a face near a hand never pushes a foot.
    public readonly int     BoneMask;
    public readonly float   HalfLength;   // segment half-extent along the tangent (∞ = half-plane)
    public readonly float   ExtLo, ExtHi; // "still inside" span extension past the −t / +t end
    public SolverSurface(Vector2 point, Vector2 normal, float margin, int boneMask = -1,
                         float halfLength = float.PositiveInfinity, float extLo = 0f, float extHi = 0f)
    {
        Point = point; Normal = normal; Margin = margin; BoneMask = boneMask;
        HalfLength = halfLength; ExtLo = extLo; ExtHi = extHi;
    }
    public Vector2 Tangent => new(-Normal.Y, Normal.X);
}

// The movement-state categories the animation layer keys behavior on — clip selection,
// movement overlays, grip-pin gating, the wall-slide no-pen surface. A MovementState
// declares its tag via the AnimationTag virtual (default None = "nothing special: pick by
// grounded/velocity"). This replaces substring matching on state CLASS NAMES, which was
// fragile to renames and to future states whose names happen to contain a match (e.g. a
// ParkourRoll would have read as a vault). Add a value here + an override when a new state
// needs distinct animation policy.
// Parkour/Mantle/ArcJump are the three CLIMB states (ClimbStates.cs), split by entry speed and
// rise band; they share the hands overlay and grip machinery but each gets its own clip so the
// speed vault, the flush climb and the two-block arc can be authored apart.
public enum AnimTag { None, Parkour, WallSlide, Crouch, LedgeGrab, LedgePull, Stunned, Tumble, WallJump, WallJumpInward, DoubleJump, LedgeJump, Dropdown, Mantle, ArcJump, StepUp, Stairs, Dash, Grabbed, Swimming, TerrainSurf, StairsDown, ZTrunkSlide }

// A read-only snapshot of everything the animation layer is allowed to look at,
// gathered once per render frame. This is the *one-way* boundary between the sim
// and animation: the animator reads this; movement/action code never produces it
// and is completely unaware it exists. Add fields here as animations need more
// signal (action vars, combat flags, surface normals, …) — always read-only.
public readonly struct CharacterAnimSample
{
    public readonly Vector2 Position;       // body world position
    public readonly Vector2 Velocity;       // body velocity (px/s)
    public readonly int     Facing;         // -1 / +1
    public readonly bool    Grounded;
    public readonly string  MovementState;  // PlayerCharacter.CurrentStateName — DEBUG/display only
    // The state's animation category (MovementState.AnimationTag) — what the animator actually
    // keys on (clip selection, overlays, grip pins, the wall surface). Never string-matched.
    public readonly AnimTag Tag;
    public readonly string  Action;         // PlayerCharacter.CurrentActionName
    public readonly float   Dt;             // render delta time (NOT the sim fixed dt)
    // Seconds since the current action entered (ActionVars.TimeInState). Deterministic
    // sim time — drives the action overlay clip so the slash pose stays frame-synced
    // with the hitbox windows and survives rollback.
    public readonly float   ActionTime;
    // How far through its activation the current action reports itself to be
    // (ActionState.AnimationProgress), normalized [0,1]. The overlay clip is remapped
    // onto it, so the authored pose sweeps once over the action no matter how long the
    // action actually runs or how long the clip's own timeline is.
    // **NEGATIVE = the action has no opinion** → the animator falls back to playing the
    // clip at its own authored seconds (right for held, open-ended actions like Guard,
    // whose clip loops).
    public readonly float   ActionProgress;
    // The action's phase-clip selector (ActionState.AnimationVariant): null = the clip typed
    // with the action's class name; "Hold" = the clip typed "<Action>.Hold" when one is bound.
    public readonly string  ActionVariant;
    // Frames left on the player's OWN recovery countdown (ConditionState's RecoveryActive
    // stamp — the end-lag an attack's Exit priced in), 0 when none is running. Deliberately
    // excludes hit disadvantage: a flinch plays the hitstun clip, not the attack's settle.
    // While `Action` is RecoveryAction and this is > 0, the animator keeps the LAST attack's
    // overlay bound and plays its settle segment (AnimationDocument.SettleShare) down the
    // countdown, so end-lag is drawn as the swing's follow-through.
    public readonly int     RecoveryFramesLeft;
    // Normalized progress [0,1] of a guided maneuver (CurrentState.AnimationProgress) — drives a
    // movement overlay whose clip time is SPATIAL, not a clock (a vault's hands track body-vs-
    // corner). 0 for states with no natural progress. See CharacterAnimator.ResolveMovementOverlays.
    public readonly float   MovementProgress;
    // External limb pins active this frame (null/empty = none) — fixed-point constraints the
    // solver holds at the hard tier. Supplied by the host from surfaces the movement layer
    // resolved (wall-slide grip/foot, ledge corner). Render-only.
    public readonly ExternalPin[] Pins;
    // No-penetration half-planes active this frame (null/empty = none) — the solver keeps the
    // rig's limbs on the free side. Host-supplied from already-resolved surfaces (wall-slide
    // wall) and/or extracted terrain faces; only read by the solver path.
    public readonly SolverSurface[] Surfaces;
    // Logical count of valid entries in Surfaces — the array may be a reused oversized
    // scratch buffer. -1 (default) = use the full array length.
    public readonly int SurfaceCount;
    // Whether any surface is close enough to a limb tip to plausibly engage this frame.
    // Terrain planes exist near-permanently (feet live next to the ground) but at margin 0
    // they are inactive until something penetrates — this flag keeps the off-locomotion
    // STATIC solve from running every idle/flight frame for provably-dormant planes.
    // (The cadence solve carries all surfaces regardless — it runs anyway.)
    public readonly bool SurfacesNear;
    // A world point a limb should grip during a guided maneuver (a vault's ledge corner), from
    // CurrentState.TryAnimationGrip. The animator decides WHICH bone pins to it (naming is
    // animation policy) and WHEN (gated by MovementProgress). HasGrip false ⇒ GripTarget unused.
    public readonly bool    HasGrip;
    public readonly Vector2 GripTarget;
    // World AIM direction of the current input-parametrized action (a stab's StabDir), from
    // CurrentAction.TryAnimationAim. The animator rotates the authored horizontal overlay onto it.
    // HasAim false ⇒ AimDir unused. Render-only.
    public readonly bool    HasAim;
    public readonly Vector2 AimDir;
    // General action aim direction for declarative clip bindings (Driver: "aim" bones and
    // AimSpan): populated from CurrentActionVars.AttackDir when an action is active, else AimDir
    // when HasAim is set, else default. Does NOT trigger legacy hand-IK by itself. Render-only.
    public readonly Vector2 ActionAimDir;
    // A solid ceiling sits right above the body this frame — the SAME signal CrouchedState
    // uses to stay crouched with Down released (CeilingChecker.TryFind: a solid tile within
    // 20px of the body's top for a crouch, within RunHeadroomSlack for any other grounded
    // state — so a 2-high corridor fires it and a 3-high one doesn't). On a still
    // crouch it selects the DuckUnder clip (head tucked, torso flat, free hand braced) so
    // squeezing through a low gap reads as "under something"; on a grounded run it softens
    // the solver's vertical com tie (GroundLocomotionDriver.Contribute → FrameInputs.Solver).
    // Render-only.
    public readonly bool    LowCeiling;
    // PHYSICAL ground gap (world px): how far the body floats ABOVE its supported rest height,
    // from the same GroundChecker probe the movement FSM uses. 0 = at/below rest (physically
    // supported); large (no floor within the probe) = clearly airborne. Distinct from
    // `Grounded`, which is FSM-derived and deliberately PERMISSIVE (StandingState engages with
    // the floor up to ProbeSlack away) — the gap is what lets the animator hold an airborne
    // pose instead of running in air during that window (GroundLocomotionDriver). Defaults to
    // 0 (supported) for hand-built samples/tests.
    public readonly float   GroundGap;
    // AIRBORNE leg room (world px): how far terrain reaches up into the space the dangling
    // legs occupy under the body — the depth from the highest solid tile top beneath the body
    // to the extended-leg foot line (LegLine below the body centre). 0 = the legs hang clear;
    // positive = straight legs would be buried that deep (rising past a lip, sailing into a
    // low corridor mouth, clearing a block's edge). AirborneDriver plays the LegTuck clip on
    // it. Only measured while airborne; defaults to 0 for hand-built samples/tests.
    public readonly float   LegSquash;

    // The body is being SHOVED, not walking itself: a hit's hitstun is muting self-control, or
    // a guard push's slide is running — the exact window in which PlayerCharacter sets
    // MovementModifiers.PreserveExternalVelocity so the ground states stop braking the shove.
    // The movement FSM stays in Standing/Crouched through it, so without this the animator
    // reads the over-cap speed as locomotion and tip-toes the cadence cycle to keep up; with
    // it, SkidMotion picks the Skid / CrouchSkid clips. Render-only.
    public readonly bool    Knockback;

    // Combat hit-recoil signals (todo O [Animation & Hit-Reaction Silhouettes]): true while a
    // real combat hit (excluding throws, armor tanks, blocks, and self-inflicted landing
    // crushes) holds the victim in hitstun/stun. LastHitFrame lets the animator re-snap the
    // recoil clip on consecutive hits in a combo; HitstopFrozen keeps recoil active through
    // impact freeze even when velocity is held at zero or TumbleState will take over on thaw.
    // Render-only.
    public readonly bool    HitRecoil;
    public readonly int     LastHitFrame;
    public readonly bool    HitstopFrozen;

    // Terrain, for the step planner's finite-tread queries (SupportQuery) — render-only
    // read, same one-way direction as every other sim read here. Null in hand-built
    // samples/tests and on hosts that don't wire it: the planner then simply never runs.
    public readonly ChunkMap Chunks;

    // Predicted body position `dtAhead` seconds from now, supplied by the host (the
    // lattice-path adapter, Drawing/LatticePathSampler.cs). Null → the planner falls
    // back to velocity extrapolation. NOT BallisticPredictor (owner's call, 2026-09-05).
    public readonly Func<float, Vector2> PredictAt;

    public CharacterAnimSample(
        Vector2 position, Vector2 velocity, int facing, bool grounded,
        string movementState, string action, float dt, float actionTime = 0f,
        float actionProgress = -1f, float movementProgress = 0f, ExternalPin[] pins = null,
        SolverSurface[] surfaces = null, bool hasGrip = false, Vector2 gripTarget = default,
        bool hasAim = false, Vector2 aimDir = default, AnimTag tag = AnimTag.None,
        int surfaceCount = -1, bool? surfacesNear = null, bool lowCeiling = false,
        float groundGap = 0f, int recoveryFramesLeft = 0, ChunkMap chunks = null,
        Func<float, Vector2> predictAt = null, string actionVariant = null, bool knockback = false,
        float legSquash = 0f, Vector2 actionAimDir = default,
        bool hitRecoil = false, int lastHitFrame = 0, bool hitstopFrozen = false)
    {
        Position = position; Velocity = velocity; Facing = facing; Grounded = grounded;
        MovementState = movementState; Action = action; Dt = dt; ActionTime = actionTime;
        ActionProgress = actionProgress; MovementProgress = movementProgress; Pins = pins;
        RecoveryFramesLeft = recoveryFramesLeft;
        Surfaces = surfaces; SurfaceCount = surfaceCount; HasGrip = hasGrip; GripTarget = gripTarget;
        HasAim = hasAim; AimDir = aimDir;
        ActionAimDir = actionAimDir.LengthSquared() > 1e-6f ? actionAimDir : (hasAim ? aimDir : default);
        Tag = tag; LowCeiling = lowCeiling; GroundGap = groundGap;
        Chunks = chunks; PredictAt = predictAt; ActionVariant = actionVariant;
        Knockback = knockback; LegSquash = legSquash;
        HitRecoil = hitRecoil; LastHitFrame = lastHitFrame; HitstopFrozen = hitstopFrozen;
        // Default (hand-built samples, tests): surfaces present ⇒ near — the pre-terrain behavior.
        SurfacesNear = surfacesNear ?? (surfaces != null && (surfaceCount < 0 ? surfaces.Length : surfaceCount) > 0);
    }

    // This sample as seen in another facing — the animator's DISPLAYED facing, which lags the
    // sim's through a turning clip (AnimationDocument.FlipAt). Everything else is world-space
    // and carries over unchanged.
    public CharacterAnimSample WithFacing(int facing)
        => new(Position, Velocity, facing, Grounded, MovementState, Action, Dt, ActionTime,
               ActionProgress, MovementProgress, Pins, Surfaces, HasGrip, GripTarget, HasAim, AimDir,
               Tag, SurfaceCount, SurfacesNear, LowCeiling, GroundGap, RecoveryFramesLeft, Chunks,
               PredictAt, ActionVariant, Knockback, LegSquash, ActionAimDir,
               HitRecoil, LastHitFrame, HitstopFrozen);

    // How far above the body's top (px) a solid tile counts as "right over the head" for a
    // grounded, non-crouched sample's LowCeiling. Deliberately TIGHTER than the FSM's
    // CeilingChecker.ProbeSlack (20px): Standing at fold hover clears a 2-high/32px corridor
    // by ~1px (fires) but sits ~17px under a 3-high roof (must NOT fire — that's the bumpy
    // corridor's ordinary interior, where the run is fine). Half a tile of slack so the
    // lattice's under-lip dips still register without reaching the next tile row up.
    public const float RunHeadroomSlack = 8f;

    // The airborne leg probe (LegSquash). LegLine: how far below the body centre straight
    // legs end — the standing rest distance, the same ground line RigRoot's fallback uses.
    // LegHalfWidth: half the feet's spread. LegLookahead: seconds of horizontal travel the
    // probe leads by (≈ the LegTuck clip's fold-in time).
    public const float LegLine      = 2f * PlayerCharacter.Radius;
    public const float LegHalfWidth = 5f;
    public const float LegLookahead = 0.10f;

    // Scratch for the wall-slide half-plane, reused every frame instead of allocating a
    // fresh array (render-only + single-threaded: samples are built and consumed one
    // character at a time within the same Update, so reuse is safe).
    private static readonly SolverSurface[] _wallSurfaceScratch = new SolverSurface[1];

    // Pull the sample from a live character through its public surface only. The
    // direction of the dependency is animation -> character, never the reverse.
    // Signals that need WORLD state (terrain surfaces, ceiling queries) are passed IN by
    // the host (`surfaceBuf`, `chunks`) — PlayerCharacter doesn't store the world, and
    // the sample must stay buildable without one (recorder/tests pass null).
    // `surfaceBuf`/`surfaceCount`: optional caller-owned scratch pre-filled with terrain
    // half-planes (TerrainSurfaces.Extract); the wall-slide plane is appended into the
    // same buffer's spare capacity so the sample carries one combined list.
    public static CharacterAnimSample From(PlayerCharacter p, float dt,
                                           SolverSurface[] surfaceBuf = null, int surfaceCount = 0,
                                           bool terrainNear = false, ChunkMap chunks = null,
                                           Func<float, Vector2> predictAt = null)
    {
        var pos = p.Body.Position;
        int facing = p.Facing;
        AnimTag tag = p.CurrentState?.AnimationTag ?? AnimTag.None;
        // StairClimbState engages up to ~4 tiles ahead on a flat approach runway, which would
        // otherwise play the uphill Stairs gait (or airborne LegTuck, since StairClimbState is
        // not a GroundedState) on flat ground. Keep grounded Run/Walk until riser 1 is within
        // natural stride reach (~0.65 tiles ahead of the leading edge).
        bool flatStairRunway = false;
        if (chunks != null && tag == AnimTag.Stairs
            && IsOnFlatStairRunway(pos, p.Body.Velocity, facing, chunks))
        {
            tag = AnimTag.None;
            flatStairRunway = true;
        }
        // The Stairs clip is keyed on the sim: StairClimbState declares AnimTag.Stairs and
        // owns a regular flight from just before its first riser to the landing. The
        // terrain probe below only supplies StepUp — the last riser of a flight (a vault
        // taking it after a release, or an unclimbed final step); with two or more risers
        // still ahead the state's own tag stands, and once StandingState/FallingState has
        // already reached the top plateau (ahead == 0, or no riser above the current foot
        // line), it stays out so flat plateau travel doesn't double-switch Stairs -> StepUp -> Run.
        if (chunks != null
            && p.CurrentState is StandingState or FallingState or ParkourState or MantleState)
        {
            int ahead = AscendingStairRisersAhead(pos, p.Body.Velocity, facing, chunks);
            int minAhead = p.CurrentState is ParkourState or MantleState ? 0 : 1;
            if (ahead >= minAhead && ahead <= StepUpMaxRisersAhead
                && (p.CurrentState is not StandingState
                    || HasRiserAboveFootLine(pos, facing, chunks)))
                tag = AnimTag.StepUp;
        }
        if (chunks != null && tag == AnimTag.None
            && p.CurrentState is StandingState or FallingState
            && DescendingStairStepsAhead(pos, p.Body.Velocity, facing, chunks) >= 1)
        {
            tag = AnimTag.StairsDown;
        }

        // Is there a solid ceiling right overhead? Reuse CeilingChecker.TryFind — the exact
        // query CrouchedState.CheckConditions uses to stay crouched with Down released (a 20px
        // strip above the body: a 2-high/32px corridor fires it, a 3-high one doesn't).
        // Evaluated for a crouch (→ the DuckUnder clip) AND for any grounded state — Standing
        // threads a 2-high corridor upright at fold hover, and the ground locomotion driver
        // softens the run's com tie under a roof (GroundLocomotionDriver.Contribute). Skipped
        // while airborne, where nothing reads it. Render-only read of the public body + chunks;
        // nothing flows back into the sim.
        bool lowCeiling = chunks != null
                          && (tag == AnimTag.Crouch
                                ? CeilingChecker.TryFind(p.Body, chunks, out _)
                                : p.IsGrounded && CeilingChecker.TryFind(p.Body, chunks, out _, RunHeadroomSlack));

        SolverSurface[] surfaces = null;
        int count = 0;
        bool near = terrainNear;
        if (surfaceBuf != null && surfaceCount > 0) { surfaces = surfaceBuf; count = surfaceCount; }

        // While wall-sliding the rig faces the wall (+X = the wall direction). The wall the
        // slide resolved sits at the body's leading edge; its outward normal points back into
        // open space. Hand it to the solver as a no-penetration half-plane (infinite face) (Position/Radius are
        // public, so this is a render-only read — §11.5) so the trailing limbs don't clip into
        // the wall. The braced grip hand/foot rest ON the surface (gap ≈ 0, just inside Margin).
        // Applies to ALL bones (BoneMask -1), unlike per-tip terrain planes.
        if (tag == AnimTag.WallSlide && facing != 0)
        {
            var wallPoint  = new Vector2(pos.X + facing * PlayerCharacter.Radius, pos.Y);
            var wallNormal = new Vector2(-facing, 0f);
            var wall = new SolverSurface(wallPoint, wallNormal, 1.5f);
            if (surfaces == null) { _wallSurfaceScratch[0] = wall; surfaces = _wallSurfaceScratch; count = 1; }
            else if (count < surfaces.Length) surfaces[count++] = wall;
            else surfaces[count - 1] = wall;   // buffer full: the resolved wall outranks a terrain face
            near = true;   // the braced limbs rest on the wall — always engageable
        }

        // A guided maneuver may expose a grip target (the vault ledge corner) — geometry only;
        // the animator turns it into a hand pin. Render-only, same as AnimationProgress.
        bool hasGrip = false; Vector2 gripTarget = default;
        if (p.CurrentState != null) hasGrip = p.CurrentState.TryAnimationGrip(out gripTarget);

        // An input-parametrized action may expose an aim direction (a stab's StabDir) — the
        // animator re-aims the authored horizontal overlay onto it. Render-only.
        bool hasAim = false; Vector2 aimDir = default;
        if (p.CurrentAction != null) hasAim = p.CurrentAction.TryAnimationAim(p.CurrentActionVars, out aimDir);
        Vector2 actionAimDir = default;
        if (p.CurrentAction != null && p.CurrentActionVars.AttackDir.LengthSquared() > 1e-6f)
            actionAimDir = p.CurrentActionVars.AttackDir;
        else if (hasAim && aimDir.LengthSquared() > 1e-6f)
            actionAimDir = aimDir;

        // Physical ground gap: the same probe the FSM's permissive precondition uses
        // (EnvironmentContext.TryGetGround — halfHeight = floatHeight = Radius), reduced to
        // "how far above the supported rest height is the body". 0 when at/below rest.
        // Requires the world (chunks); without one, default 0 keeps the pre-gap behavior.
        float groundGap = 0f;
        if (chunks != null)
        {
            groundGap = 1e6f;   // no floor within the probe — clearly airborne
            if (GroundChecker.TryFind(p.Body, chunks, PlayerCharacter.Radius, PlayerCharacter.Radius,
                                      GroundChecker.StandingProbeSlack, dt, out var g))
                groundGap = MathF.Max(0f, (g.Position.Y - pos.Y) - g.MinDistance);
        }
        bool grounded = p.IsGrounded
                        || (flatStairRunway && groundGap <= GroundLocomotionDriver.PreContactGap + 2f)
                        || (tag == AnimTag.StairsDown && groundGap <= Chunk.TileSize + 5f);
        if (!p.IsGrounded && grounded && chunks != null && tag != AnimTag.Crouch)
            lowCeiling = CeilingChecker.TryFind(p.Body, chunks, out _, RunHeadroomSlack);

        // Airborne leg room: the highest solid top inside the column the legs hang in, from
        // the body centre down to the foot line. The column is the feet's own width, stretched
        // along the horizontal travel by LegLookahead so the tuck starts BEFORE a lip slides
        // under the body rather than on the frame the shins are already through it. Tiles
        // whose top is above the centre are walls beside the body, not something under it.
        // Render-only read, same as the probes above.
        float legSquash = 0f;
        if (chunks != null && !grounded)
        {
            float lead = p.Body.Velocity.X * LegLookahead;
            var legs = new BoundingBox(pos.X - LegHalfWidth + MathF.Min(0f, lead), pos.Y,
                                       pos.X + LegHalfWidth + MathF.Max(0f, lead), pos.Y + LegLine);
            float bestTop = float.MaxValue;
            foreach (var t in TileQuery.SolidTiles(chunks, legs))
                if (t.WorldTop >= pos.Y && t.WorldTop < bestTop) bestTop = t.WorldTop;
            if (bestTop < float.MaxValue) legSquash = MathF.Max(0f, pos.Y + LegLine - bestTop);
        }

        // The self-recovery countdown, read the way EnvironmentContext.RecoveryIndex reads
        // it minus the hit-disadvantage merge. Suppressed outright while a hit's stun/
        // hitstun runs — the flinch owns the body then, not the interrupted swing's tail.
        int recoveryLeft = 0;
        var cond = p.Abilities?.Condition;
        if (cond != null && cond.RecoveryActive
            && p.Combat?.HitstunActive != true && p.Combat?.StunActive != true)
            recoveryLeft = Math.Max(0, cond.RecoveryExpireFrame - p.Frame);

        // Shoved rather than self-propelled — the same condition PlayerCharacter uses to set
        // PreserveExternalVelocity (hitstun muting control, or a guard push's slide).
        var combat = p.Combat;
        bool knockback = combat != null
                         && ((combat.HitstunActive && combat.HitstunMutesControl) || combat.SlideActive(p.Frame));

        // Combat hit recoil: every real combat hit (excluding throws, blocks, armor tanks,
        // and self-inflicted landing crushes) drives the Hitstun recoil pose on ground & air,
        // holding through hitstop so victims never freeze upright in Idle or calmly Fall.
        bool hitRecoil = combat != null
                         && combat.LastHitFrame > 0
                         && combat.LastThrowFrame != combat.LastHitFrame
                         && ((combat.HitstunActive && combat.HitstunMutesControl) || combat.StunActive);
        int lastHitFrame = combat?.LastHitFrame ?? 0;
        bool hitstopFrozen = combat?.HitstopActive == true;

        return new(pos, p.Body.Velocity, facing, grounded,
               p.CurrentStateName, p.CurrentActionName, dt,
               p.CurrentActionVars.TimeInState,
               p.CurrentAction?.AnimationProgress(p.CurrentActionVars) ?? -1f,
               p.CurrentState?.AnimationProgress ?? 0f,
               surfaces: surfaces, surfaceCount: count, surfacesNear: near,
               hasGrip: hasGrip, gripTarget: gripTarget,
               hasAim: hasAim, aimDir: aimDir, tag: tag, lowCeiling: lowCeiling,
               groundGap: groundGap, recoveryFramesLeft: recoveryLeft,
               chunks: chunks, predictAt: predictAt,
               actionVariant: p.CurrentAction?.AnimationVariant(p.CurrentActionVars),
               knockback: knockback, legSquash: legSquash, actionAimDir: actionAimDir,
               hitRecoil: hitRecoil, lastHitFrame: lastHitFrame, hitstopFrozen: hitstopFrozen);
    }

    // The most risers still ahead of the body for which the probe tags StepUp (the last
    // riser, or a vault onto the landing). More is a flight: StairClimbState's tag.
    public const int StepUpMaxRisersAhead = 1;
    // The longest diagonal the probe follows: a base tile plus enough risers to see two
    // ahead from a base two columns behind.
    private const int StairProbeMaxRun = 5;

    private static bool HasRiserAboveFootLine(Vector2 pos, int facing, ChunkMap chunks)
    {
        if (facing is not (1 or -1)) return false;
        const int ts = Chunk.TileSize;
        int nextCol = (int)MathF.Floor(pos.X / ts) + facing;
        float footY = pos.Y + 2f * PlayerCharacter.Radius;
        return TileQuery.IsSolidAt(chunks, (nextCol + 0.5f) * ts, footY - 0.3f * ts);
    }

    // True when StairClimbState has engaged early on a flat approach runway with no upward
    // riser within 0.65 tiles ahead of the body's leading edge and no climbed stair step
    // within 2.2 tiles behind the body.
    private static bool IsOnFlatStairRunway(Vector2 pos, Vector2 vel, int facing, ChunkMap chunks)
    {
        if (facing is not (1 or -1)) return false;
        if (vel.Y < -GroundLocomotionDriver.WalkSpeedThreshold) return false;
        const int ts = Chunk.TileSize;
        int col = (int)MathF.Floor(pos.X / ts);
        int rowTop = (int)MathF.Floor(pos.Y / ts);
        int rowMax = (int)MathF.Floor((pos.Y + 2f * PlayerCharacter.Radius) / ts) + 1;
        int baseRow = -1;
        for (int r = rowTop; r <= rowMax; r++)
        {
            float cx = (col + 0.5f) * ts;
            if (TileQuery.IsSolidAt(chunks, cx, (r + 0.5f) * ts)
                && !TileQuery.IsSolidAt(chunks, cx, (r - 0.5f) * ts))
            {
                baseRow = r;
                break;
            }
        }
        if (baseRow < 0) return false;

        float baseY  = (baseRow + 0.5f) * ts;
        float aboveY = (baseRow - 0.5f) * ts;
        int colAhead = (int)MathF.Floor((pos.X + facing * (PlayerCharacter.Radius + 0.65f * ts)) / ts);
        for (int c = col; (facing == 1 ? c <= colAhead : c >= colAhead); c += facing)
        {
            if (TileQuery.IsSolidAt(chunks, (c + 0.5f) * ts, aboveY))
                return false;
        }

        float below1Y = (baseRow + 1.5f) * ts;
        float below2Y = (baseRow + 2.5f) * ts;
        int colBehind = (int)MathF.Floor((pos.X - facing * 2.2f * ts) / ts);
        for (int c = col - facing; (facing == 1 ? c >= colBehind : c <= colBehind); c -= facing)
        {
            float cx = (c + 0.5f) * ts;
            if (!TileQuery.IsSolidAt(chunks, cx, baseY)
                && (TileQuery.IsSolidAt(chunks, cx, below1Y) || TileQuery.IsSolidAt(chunks, cx, below2Y)))
                return false;
        }
        return true;
    }

    // Stair probe (StepUp only — see From). Returns -1 when the body is not ascending
    // stairs; otherwise how many one-high/one-wide risers lie strictly AHEAD of the body's
    // column along the best diagonal found (0 = the staircase is behind or under the feet,
    // the last riser taken).
    //
    // A staircase is a diagonal run of solid tiles with air above each — at least three,
    // which distinguishes stairs from a single vault or a wall — starting from a base tile
    // beneath/alongside the feet up to two columns behind (the sim chains its climbs, so the
    // body's column trails the riser it is stepping onto). Nothing distant is searched.
    private static int AscendingStairRisersAhead(Vector2 position, Vector2 velocity, int facing, ChunkMap chunks)
    {
        if (facing is not (1 or -1)
            || velocity.X * facing <= GroundLocomotionDriver.WalkSpeedThreshold
            || velocity.Y > GroundLocomotionDriver.WalkSpeedThreshold) return -1;

        const int ts = Chunk.TileSize;
        int col = (int)MathF.Floor(position.X / ts);
        int row = (int)MathF.Floor(position.Y / ts);
        int best = -1;
        for (int back = 0; back <= 2; back++)
        for (int y = row; y <= row + (int)MathF.Ceiling(2 * PlayerCharacter.Radius / ts) + 1; y++)
        {
            int x = col - facing * back;
            int run = 0;
            for (int step = 0; step < StairProbeMaxRun; step++)
            {
                float cx = (x + facing * step + 0.5f) * ts;
                float cy = (y - step + 0.5f) * ts;
                if (!TileQuery.IsSolidAt(chunks, cx, cy)
                    || TileQuery.IsSolidAt(chunks, cx, cy - ts)) break;
                run++;
            }
            if (run < 3) continue;
            // Tiles of the run past the body's column are the risers still ahead.
            best = Math.Max(best, Math.Max(0, run - 1 - back));
        }
        return best;
    }

    // Descending stair probe: detects a genuine descending 1-by-1 (or 2-wide) staircase of at
    // least 3 consecutive steps near the foot line while moving forward and not rising, with at
    // least 1 descending step still ahead (or directly under the active final drop-off).
    private static int DescendingStairStepsAhead(Vector2 position, Vector2 velocity, int facing, ChunkMap chunks)
    {
        if (facing is not (1 or -1)
            || velocity.X * facing <= GroundLocomotionDriver.WalkSpeedThreshold
            || velocity.Y < -8f) return -1;

        const int ts = Chunk.TileSize;
        float footY = position.Y + 2f * PlayerCharacter.Radius;
        int col = (int)MathF.Floor(position.X / ts);
        int footRow = (int)MathF.Floor(footY / ts);
        int best = -1;

        for (int stride = 1; stride <= 2; stride++)
        {
            int maxBackCols = stride == 1 ? 2 : 4;
            for (int backCols = 0; backCols <= maxBackCols; backCols++)
            {
                int stepAtCol = stride == 1 ? backCols : (backCols + 1) / 2;
                int x0 = col - facing * backCols;
                for (int yAtCol = footRow - 1; yAtCol <= footRow + 2; yAtCol++)
                {
                    float surfaceY = yAtCol * ts;
                    if (surfaceY < footY - 0.6f * ts || surfaceY > footY + 1.7f * ts) continue;

                    int y0 = yAtCol - stepAtCol;
                    float x0World = (x0 + 0.5f) * ts;
                    float y0World = (y0 + 0.5f) * ts;
                    if (!TileQuery.IsSolidAt(chunks, x0World, y0World)
                        || TileQuery.IsSolidAt(chunks, x0World, y0World - ts))
                        continue;

                    int run = 1;
                    int lastDropCol = x0;
                    int lastRow = y0;
                    for (int step = 1; step < StairProbeMaxRun; step++)
                    {
                        int cInner = x0 + facing * (stride == 1 ? step : 2 * step - 1);
                        int rStep  = y0 + step;
                        float cx = (cInner + 0.5f) * ts;
                        float cy = (rStep + 0.5f) * ts;
                        if (!TileQuery.IsSolidAt(chunks, cx, cy)
                            || TileQuery.IsSolidAt(chunks, cx, cy - ts))
                            break;

                        run++;
                        lastDropCol = cInner;
                        lastRow = rStep;

                        if (stride == 2)
                        {
                            int cOuter = x0 + facing * (2 * step);
                            float ox = (cOuter + 0.5f) * ts;
                            if (!TileQuery.IsSolidAt(chunks, ox, cy)
                                || TileQuery.IsSolidAt(chunks, ox, cy - ts))
                                break;
                        }
                    }

                    if (run < 3) continue;

                    int colsAhead = facing * (lastDropCol - col);
                    if (colsAhead >= 1)
                    {
                        int stepsAhead = stride == 1 ? colsAhead : (colsAhead + 1) / 2;
                        best = Math.Max(best, stepsAhead);
                    }
                    else if (colsAhead == 0 && lastRow * ts > footY + GroundLocomotionDriver.PreContactGap)
                    {
                        best = Math.Max(best, 1);
                    }
                }
            }
        }
        return best;
    }
}
