using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Baseline locomotion: standing/walking, crouching, free fall, and the
// platform slip-off. Standing/Crouched/Falling are FOLD states — support,
// walk drive, braking, and the landing catch are all the ambient corrector's
// job (FoldProfile reference shaping + the channel stack); the states keep
// classification and the gravity-hold baseline only.

public class FallingState : MovementState
{
    public override int ActivePriority => MovementPriorities.FallingActive;
    public override int PassivePriority => MovementPriorities.FallingPassive;
    public override MovementResource Uses => MovementResource.Air | MovementResource.Hands;

    // Airborne pose sits slightly lower than the physics polygon (fall.json / apex.json com
    // offset); kept conservative and inside the visual torso/head silhouette.
    public override BoundingBox HurtboxBounds(PhysicsBody body, int facing, in MovementVars vars)
        => FacingBox(body.Position, facing, -5.5f, 5.5f, -10.5f, 10.5f);

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities) => true;
    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars) => true;

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        var force = Vector2.Zero;
        var cfg = MovementConfig.Current;
        var m   = ctx.Modifiers;
        force.X = AirControl.Apply(ctx,
            cfg.AirAccel    * m.AirAccel,
            cfg.MaxAirSpeed * m.MaxAirSpeed,
            cfg.AirDrag     * m.AirDrag);

        if (ctx.Input.Down)
            force.Y += cfg.FastFallForce;

        ctx.Body.AppliedForce = force;

        // Falling's plan is a level line at the body's height (obstacle
        // avoidance only — see FoldProfile.Fall); air control above stays the
        // state's baseline.
        ApplyAmbient(ctx, ref vars, FoldProfile.Fall);
    }
}

public class StandingState : MovementState
{
    public override int ActivePriority => MovementPriorities.StandingActive;
    public override int PassivePriority => MovementPriorities.StandingPassive;
    public override MovementResource Requires => MovementResource.Legs;
    public override MovementResource Uses => MovementResource.Legs | MovementResource.Support;
    public override bool GroundedForActions => true;

    // Standing IS acting with the legs (plan §10 q2): Requires = Legs, the
    // probe the leg channels' masks read, so the state
    // and its channels cannot disagree (at a ledge the old strip probe ended
    // Standing while the channels still had legs — the ledge boost). The rise
    // test is support-relative, so a sprout lifting the body keeps it.
    // (Requires = Legs is checked by the FSM; nothing else defines Standing.)
    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities) => true;

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars) => true;

    // Support within reach and not launching (the Support probe) — StairClimbState's
    // entry. Standing itself is gated on the Legs probe (above).
    internal static bool IsStandingGround(EnvironmentContext ctx)
    {
        return ctx.Support(out _);
    }

    // The stand fold (see AmbientCorrector): no ground FSD, no hover spring —
    // vertical support, walk drive, braking, and the landing catch are all the
    // ambient solve's job (soft envelope rows + the channel stack). Standing
    // keeps classification only. 
    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        // The one baseline Standing applies is the gravity hold — sustained 
        // support is feedforward (mirrored by the predictor's grounded branch);
        // the solver's channels act relative to it. DC demands never belong in
        // the solver's soft rows: without the hold it must win a tug-of-war
        // against gravity at dt² leverage every frame, which it structurally
        // cannot (the post-landing dead-rest bug).
        //
        // The hold engages only while the support anchor binds (floor within
        // SupportReach below the center — same gate as the coast's grounded
        // classification). The ground PROBE reaches ~40px down, and Standing can
        // legitimately be active over that whole band; holding against gravity
        // up there would turn a ballistic pass-by into a zero-g floater and
        // hand the solver a coast the live tick contradicts.
        ctx.Body.AppliedForce = FoldBaseline(ctx);

        // Fold: support, walk drive, braking, and the landing catch are all
        // delegated to the ambient solve (see the class comment above Update).
        ApplyAmbient(ctx, ref vars, FoldProfile.Stand);
    }

    // Shared fold-state baseline: the gravity hold (the Support probe's
    // strength) and, while the feet slip, sliding friction. Braking at zero
    // input is no longer a baseline term: it is the Drive channel's braking
    // side, asked for by a zero-speed row (Plans/MOVEMENT_RESOURCE_MODEL.md §9).
    internal static Vector2 FoldBaseline(EnvironmentContext ctx)
    {
        if (!ctx.Support(out float holdScale) || holdScale <= 0f) return Vector2.Zero;
        var force = new Vector2(0f, -ctx.Gravity.Y * holdScale);
        force.X = SlipFriction(ctx);
        return force;
    }

    // Grip and slip (§9.1): body speed relative to the floor at or below walk
    // speed, the feet grip; above it they slip, and the floor decelerates the
    // body toward walk speed with a weak passive friction, whatever the input.
    // Never reads combat state. Walk speed here is the legs' (config), not the
    // state's request: it is a property of the feet.
    internal static bool Slipping(EnvironmentContext ctx, out float vRel)
    {
        vRel = ctx.Body.Velocity.X - ctx.Floor.SurfaceVelocity.X;
        return ctx.Legs && MathF.Abs(vRel) > MovementConfig.Current.MaxWalkSpeed;
    }

    internal static float SlipFriction(EnvironmentContext ctx)
    {
        if (!Slipping(ctx, out float vRel) || ctx.Dt <= 0f) return 0f;
        float over = MathF.Abs(vRel) - MovementConfig.Current.MaxWalkSpeed;
        return -MathF.Sign(vRel) * MathF.Min(MovementConfig.Current.SlipFriction, over / ctx.Dt);
    }
}

// Crouched is a fold state (CORRECTOR_CONSOLIDATION_PLAN §3.1): same mechanism
// as Standing, lower reference — FoldProfile.Crouch drops the hover target to
// the C-obstacle surface and caps progress at crawl speed. No FSD, no spring,
// no bespoke drive: the crouch IS reference shaping. The state keeps only
// classification (when crouching applies) and the gravity-hold baseline.
public class CrouchedState : MovementState
{
    public override AnimTag AnimationTag => AnimTag.Crouch;
    public override int ActivePriority => MovementPriorities.CrouchedActive;
    public override int PassivePriority => MovementPriorities.CrouchedPassive;
    public override MovementResource Requires => MovementResource.Legs;
    public override MovementResource Uses => MovementResource.Legs | MovementResource.Support;
    public override bool GroundedForActions => true;

    // Compact low crouch with slight forward lean (crouchwalk.json), tucked conservatively
    // inside the lowered crouched body (top ~19.7 px above floor, clear of high dives).
    public override BoundingBox HurtboxBounds(PhysicsBody body, int facing, in MovementVars vars)
    {
        float legDrop = MathF.Max(0f, MovementConfig.Current.CrouchHoverOffset);
        return FacingBox(body.Position, facing, -4.8f, 6.2f, -12.5f, body.Bounds.Bottom - body.Position.Y - 0.7f + legDrop);
    }

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        // Same single-source-of-truth floor probe as StandingState (Requires = Legs):
        // anywhere the legs maintain Standing, holding Down enters Crouched instead of
        // disagreeing with the legacy inset TryGetCrouchGround strip probe.
        if (!ctx.Legs) return false;
        // Down, or the seed-crouch request (RMB on a plantable spot — an input flag set by
        // PlayerCharacter, never action state).
        if (ctx.Input.Down || ctx.SeedCrouch) return true;
        // Auto-crouch: STANDING AT FOLD HOVER doesn't fit here. The fold-era
        // standing envelope is hover offset + body height ≈ 30.8px — lower than
        // the old FSD StandingHeight (32.8, float height + body), which made
        // 2-high/32px corridors auto-crouch even though the hover-held body
        // threads them upright with ~1px to spare (the restricted corridor
        // harness proves it at full walk speed). Crouch only when the gap is
        // genuinely below the hover-standing envelope. BodyHeightTrim backs out
        // the 2026-09-04 polygon shrink: the hover offset grew by exactly the
        // trim, so the physical envelope — and this threshold — is unchanged
        // (without it, 3-high/33px corridors would start auto-crouching).
        float standingClearance = MovementConfig.Current.FoldHoverOffset
            + (PlayerCharacter.StandingHeight - PlayerCharacter.Radius)
            - PlayerCharacter.BodyHeightTrim;
        if (!ctx.TryGetCeiling(out var ceiling)) return false;
        float floorY = ctx.TryGetGround(out var ground)
            ? ground.Position.Y
            : ctx.Floor.Y + (ctx.Body.Bounds.Bottom - ctx.Body.Position.Y);
        return floorY - ceiling.Position.Y < standingClearance + 0.5f;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        return ctx.Legs && (ctx.Input.Down || ctx.SeedCrouch || ctx.TryGetCeiling(out _));
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        // The shared fold baseline (see StandingState.Update).
        ctx.Body.AppliedForce = StandingState.FoldBaseline(ctx);

        // Fold: the crouch IS reference shaping (see the class comment) —
        // support and crawl-speed drive are the ambient solve's job.
        ApplyAmbient(ctx, ref vars, FoldProfile.Crouch);
    }
}

// Hold Down while standing on the edge of a platform → slip off. Removes the float-height ground
// constraint so the body's no longer spring-held above the surface (gravity + tile collision keep
// it on the platform until its center clears the edge), applies a horizontal slide force in the
// chosen direction (so a crouched/sunken body actually gets pushed out from over the platform —
// same idiom as CoveredJumpState's phase 1). The slide FOLLOWS the authored dropdown clip as a
// geometric path (PathTracker), actuated only by the feet on the platform (legs, tuck, a drive
// fading at the clip's pace — CorrectorChannels.BuildSlide). Exits to FallingState the
// instant the body's no longer over any floor — unless Down is RELEASED with the slide committed,
// which offers the lip to LedgeGrab instead (the chain-to-hang, see Exit).
public class DropdownState : MovementState
{
    // DropDir, SlideSpeed, SlideTime, ExitingAirborne now live in MovementVars.

    public override int ActivePriority  => MovementPriorities.DropdownActive;
    public override int PassivePriority => MovementPriorities.DropdownPassive;
    public override AnimTag AnimationTag => AnimTag.Dropdown;

    // Spatial progress along the drop path (RefEntry → RefGate), derived each frame from
    // body position so a restore rebuilds it (same pattern as ClimbManeuverBase._progress).
    private float _progress;
    public override float AnimationProgress => _progress;
    public override void ResetTransient(PhysicsBody body) => _progress = 0f;

    // Same pattern as CoveredJumpState.TryPickOpenDir: honor input direction strictly when held,
    // closer edge from a standstill, never flip to the opposite side. Edge from GroundChecker.
    //
    // The IsHangingOver gate (mirrors CoveredJump's IsStickingOut) keeps Dropdown from firing
    // when the body is fully on the platform — the player should crouch in that case, not slip.
    // Only fires once some portion of the body's bounding box has pushed past the drop edge.
    private static bool TryPickDropDir(EnvironmentContext ctx, out int dir, out Vector2 corner)
    {
        int want = ctx.Intent.CurrentHorizontal;

        if (want != 0)
        {
            if (TryFindDrop(ctx, want, out corner))
            { dir = want; return true; }
            dir = 0; corner = default; return false;
        }
        bool hasR = TryFindDrop(ctx,  1, out var cR);
        bool hasL = TryFindDrop(ctx, -1, out var cL);
        if (!hasR && !hasL) { dir = 0; corner = default; return false; }
        if (!hasL) { dir =  1; corner = cR; return true; }
        if (!hasR) { dir = -1; corner = cL; return true; }
        float distR = cR.X - ctx.Body.Position.X;
        float distL = ctx.Body.Position.X - cL.X;
        if (distR <= distL) { dir =  1; corner = cR; return true; }
        dir = -1; corner = cL; return true;
    }

    // Some portion of the body's bounding box has crossed the drop edge — i.e. is over
    // empty air rather than over the platform. Mirrors CoveredJumpState.IsStickingOut.
    private static bool IsHangingOver(BoundingBox bounds, int dir, float edgeX)
        => dir == 1 ? bounds.Right > edgeX : bounds.Left < edgeX;

    // A dropdown is a slide off a lip INTO a hang, so it only bids at a drop deep enough
    // to hang from (Affordances.Hangable, MovementLadder.HangMinDrop). At a low step Down just crouches —
    // otherwise the body skids off a one-tile ledge and "grabs" it with its feet on the floor.
    private static bool TryFindDrop(EnvironmentContext ctx, int dir, out Vector2 corner)
        => GroundChecker.TryFindDropEdge(ctx.Body, ctx.Chunks, dir, out corner)
           && IsHangingOver(ctx.Body.Bounds, dir, corner.X)
           && Affordances.Hangable(ctx.Chunks, corner, dir);

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        if (!ctx.Input.Down) return false;
        if (!ctx.Legs) return false;
        return TryPickDropDir(ctx, out _, out _);
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        if (!ctx.Input.Down) return false;
        // Airborne = the Legs probe gone, the SAME test Standing is gated on. The old
        // strip probe (TryGetGround) lost the floor while the hull's C-space floor
        // envelope still had the corner in leg reach, so Dropdown ended, Standing
        // (not Falling) took over and its legs pushed the body back up onto the lip.
        if (!ctx.Legs) { vars.ExitingAirborne = true; return false; }   // ⇒ Falling takes over
        return vars.SlideTime < MovementConfig.Current.MaxDropdownTime;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        TryPickDropDir(ctx, out vars.DropDir, out var corner);
        vars.DropCorner = corner;
        // MaxWalkSpeed is the slide target — fast enough to clear the corner within MaxDropdownTime
        // from a standstill. Running entries keep their momentum since Update only applies force when
        // the body's slower than the target.
        vars.SlideSpeed = MovementConfig.Current.MaxWalkSpeed;
        vars.SlideTime = 0f;
        vars.ExitingAirborne = false;
        _progress = 0f;
        // No FloatingSurfaceDistance: the body's leaving the surface, so don't spring it back up.
        // StandingState/CrouchedState's ground constraint was already removed on their Exit.

        // Retarget at Enter: the clip's Entry anchor = where the slide starts; its Gate anchor =
        // past the drop corner and a body-height below it. Only the on-platform stretch plays
        // (going airborne exits to Falling), so the clip shapes the slide-out and the velocity
        // carried into the drop.
        vars.RefEntry = ctx.Body.Position;
        vars.RefGate  = new Vector2(corner.X + vars.DropDir * (PlayerCharacter.Radius + 2f),
                                    corner.Y + 2f * PlayerCharacter.Radius);
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        // Chain-to-hang (QoL): releasing Down once the slide is COMMITTED (body
        // center already past the drop corner) reads as "catch the lip", not
        // "cancel the drop" — offer the corner to LedgeGrab (its path D), the
        // same abilities handoff the pull's re-grab uses (the corner checkers
        // can't see a foot-level corner from this pose). Always rewritten so a
        // stale offer can't survive a non-qualifying exit (held-Down slide-off,
        // timeout, or a steal). An early release stays a plain cancel.
        bool chain = !ctx.Input.Down && vars.DropDir != 0
            && vars.DropDir * (ctx.Body.Position.X - vars.DropCorner.X) > 0f;
        abilities.DropChainDir = chain ? -vars.DropDir : 0;
        if (chain) abilities.GrabbedCorner = vars.DropCorner;

        // Soften the horizontal velocity on the slip-off so the drop lands close to the wall rather
        // than flinging the body forward at the full slide speed. Only apply when we exited via going
        // airborne (not on cancel via !Down or timeout).
        if (vars.ExitingAirborne)
            ctx.Body.Velocity.X *= MovementConfig.Current.DropdownExitVelMult;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.SlideTime += ctx.Dt;
        var cfg = MovementConfig.Current;
        var body = ctx.Body;
        body.AppliedForce = Vector2.Zero;   // the feet are the only actuator

        var clip = ReferenceClipRegistry.Get(ReferenceClipRegistry.Dropdown);
        var s = ctx.Corrector;
        if (clip != null && s != null && ctx.Dt > 0f)
        {
            // Clip-first, C-space lattice fallback: open drop-offs follow the exact
            // authored slip-off clip; when an opposite shaft wall or low overhang
            // obstructs the clip, LatticePathPlanner.Solve threads cleanly down the chute.
            var frame = new ReferenceFrame(clip, vars.RefEntry, vars.RefGate);
            var fallbackDir = Vector2.Normalize(new Vector2(vars.DropDir * 0.4f, 1f));
            int nv = PathTracker.BuildClipOrFallback(ctx.Chunks, body.Polygon, s,
                body.Position, body.Velocity, clip, frame,
                fallbackDir, hover: false, 0f, riseCost: 10f, recoverCost: 0f,
                out float arcLength, out _, out _);
            float pace = arcLength / MathF.Max(clip.Duration, 1e-4f);
            var fp = ctx.Floor;
            float floorY = fp.Y; bool floorFound = fp.Found;
            var slide = new SlidePathPolicy(vars.DropDir, pace);
            PathTracker.FollowPolyline(ctx, s, nv, ref slide,
                floorFound ? floorY : float.PositiveInfinity, grounded: floorFound);
        }
        // Spatial progress for ClipTimeMode.Progress: project body travel onto RefEntry → RefGate.
        var span = vars.RefGate - vars.RefEntry;
        float spanSq = span.LengthSquared();
        _progress = spanSq > 1e-4f
            ? MathHelper.Clamp(Vector2.Dot(body.Position - vars.RefEntry, span) / spanSq, 0f, 1f)
            : MathHelper.Clamp(vars.SlideTime / MathF.Max(cfg.MaxDropdownTime, 1e-4f), 0f, 1f);
        // Ambient Off: the path solve is this state's corrector — the ambient layer must not
        // stack a second correction on top. Still called so cross-frame anchor state clears.
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }
}
