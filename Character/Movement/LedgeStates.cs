using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The ledge family: hang on a corner (LedgeGrab), pull up from the hang
// (LedgePull), and the jump at the top of a pull (LedgeJump). All servo the
// body against a gripped corner, so the ambient corrector is Off throughout.
// The input contract lives in Plans/LEDGE_PULL_INPUT_MATRIX.md.

// Attaches the player to a ledge. Stays active until the player drops (Down/away)
// or pulls up (Up just pressed → transitions to LedgePullState).
public class LedgeGrabState : MovementState
{
    public override AnimTag AnimationTag => AnimTag.LedgeGrab;

    // Hanging slightly back from the ledge wall, conservatively inside the body (hang.json).
    public override BoundingBox HurtboxBounds(PhysicsBody body, int facing, in MovementVars vars)
        => FacingBox(body.Position, _wallDir, -6.0f, 4.5f, -8.5f, 11.5f);

    private readonly int _wallDir;
    private FloatingSurfaceDistance _wall;
    private FloatingSurfaceDistance _floor;
    // Per-side owner tags (see SoftContactOwner): both sides are registered.
    private SoftContactOwner WallOwner  => _wallDir > 0 ? SoftContactOwner.LedgeWallRight  : SoftContactOwner.LedgeWallLeft;
    private SoftContactOwner FloorOwner => _wallDir > 0 ? SoftContactOwner.LedgeFloorRight : SoftContactOwner.LedgeFloorLeft;

    public override void ResetTransient(PhysicsBody body)
    {
        _wall  = Owned(body, WallOwner);
        _floor = Owned(body, FloorOwner);
        _gripCorner = default;
        _hasGrip    = false;
    }

    // The gripped corner for the animation layer's hand pins (HangDriver). Render-only, the
    // ClimbStates idiom: a pure copy of the snapshotted abilities.GrabbedCorner, refreshed in
    // Enter/Update, so a rollback's replay rebuilds it; ResetTransient clears it so a restore
    // can never show a stale pre-rollback corner (worst case one frame with free hands).
    private Vector2 _gripCorner;
    private bool    _hasGrip;
    public override bool TryAnimationGrip(out Vector2 target) { target = _gripCorner; return _hasGrip; }

    // How long a fresh hang holds against away/Down exits (CheckConditions).
    private const float HangSettleSeconds = 0.1f;

    public LedgeGrabState(int wallDir) => _wallDir = wallDir;

    // Read by LedgeJumpState's preconditions to match the side it launches off.
    public int WallDir => _wallDir;

    public override int ActivePriority  => MovementPriorities.LedgeGrabActive;
    public override int PassivePriority => MovementPriorities.LedgeGrabPassive;
    public override MovementResource Uses => MovementResource.Hands;
    // Blocked during combat hitstun/stun (Phase 4) — a launch past a ledge can't be
    // cancelled by catching it. The pull (LedgePullState) is entered FROM a grab, so
    // gating the grab already prevents the pull; it carries the flag too for clarity.
    public override MovementCapability RequiredCapabilities => MovementCapability.LedgeGrab;

    // The hands-on-a-corner rule for wall jumps, shared by the hang and the pull
    // (their Suppresses): only an AWAY press reads as "kick off the wall"; Space +
    // inward means "jump up onto the ledge", which is LedgeJumpState's. WallJump's
    // own precondition accepts an inward press on purpose — on a bare wall face
    // that is the classic wall-slide jump — so the rule belongs to the states
    // that hold a corner, not to WallJump.
    internal static bool IsInwardWallJump(MovementState candidate, EnvironmentContext ctx)
        => candidate is WallJumpingState wj
           && !(wj.WallDir == 1 ? ctx.Input.Left : ctx.Input.Right);

    public override bool Suppresses(MovementState candidate, EnvironmentContext ctx)
        => IsInwardWallJump(candidate, ctx);

    // Up only climbs a lip the body FACES (2026-10-18): a press with your back to a
    // corner — jumping past it, or a wall behind you — must not haul you over it.
    // Gates the Up-driven entries (the side grab here, LedgePull's from-above pull);
    // a hang already faces its wall, and the drop-in grab (Down) is not an Up press.
    internal static bool FacesLip(PlayerAbilityState abilities, int wallDir)
        => (abilities.Facing == 0 ? 1 : abilities.Facing) == wallDir;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        // Path A: approach from side — a buffered Up press (IntentType.UpPress), wall +
        // ledge corner above head detected. Check cheap O(1) gates before spatial probes.
        if (FacesLip(abilities, _wallDir)
            && ctx.Intents.Peek(IntentType.UpPress, ctx.CurrentFrame, out _, ctx.UpBufferFrames)
            && ctx.TryGetWall(_wallDir, out _) && ctx.TryGetLedgeCorner(_wallDir, out var sideLip)
            && Affordances.Hangable(ctx.Chunks, sideLip.InnerEdge, -_wallDir))
            return true;
        // Path B: drop from above — Down just pressed, exposed corner at foot level
        // — and a drop below it deep enough to hang in (not a low step).
        if (abilities.DownJustPressed && ctx.TryGetExposedCorner(_wallDir, out var dropLip)
            && Affordances.Hangable(ctx.Chunks, dropLip.InnerEdge, -_wallDir))
            return true;
        // Path C: re-grab after an abandoned pull — the pull ended (Up released, or
        // MaxLipManeuverTime ran out) before the body made it over the corner, so the hands
        // are still on the lip. Re-entering the hang lets its spring/damper absorb the
        // pull's velocity through the contact, instead of the body exiting airborne
        // with a jump-sized vy (Plans/LEDGE_PULL_INPUT_MATRIX.md rows D-H, N).
        // ...unless the body is already high enough to crawl over (LedgePullState.CrawlsOver):
        // then the pull just ends and the body carries on over the lip instead of being
        // hauled back to the hang.
        // True while the corner's lip tile is still solid terrain (MV-3).
        if (ctx.PreviousState(0) is LedgePullState pull && pull.WallDir == _wallDir
            && LipStillSolid(ctx.Chunks, abilities.GrabbedCorner, _wallDir)
            && !PullCompleted(ctx, abilities)
            && !LedgePullState.CrawlsOver(ctx, abilities))
            return true;
        // Path D: chain from a dropdown — Down released with the slide committed.
        // Dropdown.Exit made the offer (DropChainDir + GrabbedCorner) because the
        // corner checkers can't see the foot-level drop corner from the mid-slide
        // pose; one-frame window, same Exit-before-scan idiom as path C.
        if (ctx.PreviousState(0) is DropdownState && abilities.DropChainDir == _wallDir
            && LipStillSolid(ctx.Chunks, abilities.GrabbedCorner, _wallDir))
            return true;
        return false;
    }

    // Re-verify the lip cell behind GrabbedCorner is still Solid (MV-3: hanging or
    // re-grabbing must end immediately if the lip tile is destroyed).
    internal static bool LipStillSolid(ChunkMap chunks, Vector2 corner, int wallDir)
    {
        if (chunks == null) return true;
        int gx = (int)MathF.Floor((corner.X + wallDir * 0.5f) / Chunk.TileSize);
        int gy = (int)MathF.Floor((corner.Y + 0.5f) / Chunk.TileSize);
        return chunks.IsSolidCell(gx, gy);
    }

    // Same completion geometry as LedgePullState (reads the pull's resolved goal
    // from snapshot-covered abilities). A completed pull must exit onto the platform
    // or into the tunnel, not re-grab.
    private const float ClearsLipSlack = 0.7f * PlayerCharacter.Radius;
    private bool PullCompleted(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        var corner = abilities.GrabbedCorner;
        var (completeY, completeXInset, constrained) =
            LedgePullState.CompletionBounds(corner, abilities);
        float slack = constrained ? 0.5f : ClearsLipSlack;
        bool atStandingHeight = ctx.Body.Position.Y - slack < completeY;
        bool pastCorner       = _wallDir == 1
            ? ctx.Body.Position.X > corner.X + completeXInset
            : ctx.Body.Position.X < corner.X - completeXInset;
        return atStandingHeight && pastCorner;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        // A hang cannot outlive the tile it grips (MV-3), even during entry grace.
        if (!LipStillSolid(ctx.Chunks, abilities.GrabbedCorner, _wallDir)) return false;
        // Entry grace: drop-in enters with Down still held, and a re-grab from an
        // abandoned pull needs the damper a few frames to absorb the pull's velocity
        // before an away/Down exit may carry it out of the state.
        if (vars.TimeInState < HangSettleSeconds) return true;
        bool pressingAway = (_wallDir == 1 && ctx.Input.Left) || (_wallDir == -1 && ctx.Input.Right);
        if (pressingAway) return false;
        // movement_todo #4: an inward/neutral jump press launches OFF the
        // corner — release the hang; LedgeJumpState binds in the same-frame
        // reselection (and preempts outright during the entry grace above;
        // away-presses exited above and go to WallJump, which outbids it).
        if (ctx.Intents.Peek(IntentType.Jump, ctx.CurrentFrame, out _, ctx.JumpBufferFrames))
            return false;
        return !ctx.Input.Down;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState = 0f;
        vars.EntryFrame  = ctx.CurrentFrame;

        // Re-grab (path C) keeps the corner the pull was working on — the checkers
        // can't see it from the risen pose. A dropdown chain (path D) is the same
        // shape: corner came through abilities from Dropdown.Exit. Fresh grabs read
        // the corner from the checkers. Every entry KEEPS the body's velocity: a held
        // Up lets a rising grab carry it into the pull, and a tap zeroes it the frame
        // Up comes up (both in Update); other entries' velocity the hang
        // spring/damper dissipates through the hand contact.
        bool regrab = ctx.PreviousState(0) is LedgePullState;
        bool chain  = ctx.PreviousState(0) is DropdownState && abilities.DropChainDir == _wallDir;
        abilities.DropChainDir = 0;   // offer consumed (or moot) either way
        if (!regrab && !chain)
        {
            // A fresh grab spends the Up press that made it (path A) — the pull needs a
            // press of its own, or the same press held (UpHold).
            ctx.Intents.Consume(IntentType.UpPress, ctx.CurrentFrame, ctx.UpBufferFrames);
            // Prefer above-head corner (approach from side); fall back to foot-level (drop from above)
            Vector2 cornerEdge;
            if (ctx.TryGetLedgeCorner(_wallDir, out var grabCorner))
                cornerEdge = grabCorner.InnerEdge;
            else
            {
                ctx.TryGetExposedCorner(_wallDir, out var dropCorner);
                cornerEdge = dropCorner.InnerEdge;
            }
            abilities.GrabbedCorner = cornerEdge;
        }

        abilities.IsLedgeGrabbing  = true;
        abilities.GrabWallDir      = _wallDir;
        abilities.HasDoubleJumped  = false;
        // Face the ledge for the whole hang, same reason WallSlidingState pins facing: the
        // Hang clip reaches BOTH hands to the corner at +X·Radius, so a drop-in grab (path B,
        // which can enter facing away) would otherwise clutch at empty air behind the body.
        // Facing is snapshot-safe sim state and isn't otherwise refreshed while airborne.
        abilities.Facing           = _wallDir;

        EnsureContacts(ctx, abilities);
        _gripCorner = abilities.GrabbedCorner;
        _hasGrip    = true;
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        if (_wall  != null) ctx.Body.Constraints.Remove(_wall);
        if (_floor != null) ctx.Body.Constraints.Remove(_floor);
        _wall  = null;
        _floor = null;
        abilities.IsLedgeGrabbing = false;
        abilities.GrabWallDir     = 0;
        _hasGrip = false;
    }

    // Idempotent pin acquisition, rebuilt from the (snapshotted) GrabbedCorner.
    // Wall pin: detected wall, or derived from corner X when approaching from above.
    // Floor pin: a horizontal plane two radii below the corner. No-op in normal play.
    private void EnsureContacts(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        var cornerEdge = abilities.GrabbedCorner;
        if (_wall == null)
        {
            if (!ctx.TryGetWall(_wallDir, out _wall))
                _wall = new FloatingSurfaceDistance(
                    new Vector2(cornerEdge.X, ctx.Body.Position.Y),
                    new Vector2(-_wallDir, 0f),
                    PlayerCharacter.Radius);
            Hold(ctx.Body, _wall, WallOwner);
        }
        if (_floor == null)
        {
            _floor = new FloatingSurfaceDistance(
                new Vector2(ctx.Body.Position.X, cornerEdge.Y + 2f * PlayerCharacter.Radius),
                new Vector2(0f, -1f),
                PlayerCharacter.Radius);
            Hold(ctx.Body, _floor, FloorOwner);
        }
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        EnsureContacts(ctx, abilities);
        vars.TimeInState += ctx.Dt;
        var cfg = MovementConfig.Current;
        var corner = abilities.GrabbedCorner;
        _gripCorner = corner;
        _hasGrip    = true;

        // The hang is a 2D anchor — hands gripping a fixed corner — so spring-damp the
        // body toward the hang point on BOTH axes (symmetric: Radius below the corner
        // top, Radius to the body's side of the corner X). The horizontal term is what
        // absorbs a re-grab's retained away-from-wall velocity; without it the body
        // coasts off forever, since the wall pin is one-sided (blocks moving INTO the
        // wall only) and nothing else damps X.
        float hangY = corner.Y + PlayerCharacter.Radius;
        float hangX = corner.X - _wallDir * PlayerCharacter.Radius;

        // A tap resolves: the grabbing press came up before LedgeAutoPullHoldTime
        // (the hold that ended this frame began at or before the grab). The tap is
        // a plain grab, so it catches impulsively — velocity zeroed, the hang
        // spring takes it from wherever the coast left it.
        int sinceEntry = ctx.CurrentFrame - vars.EntryFrame;
        if (sinceEntry > 0 && ctx.UpReleasedHoldFrames >= sinceEntry)
            ctx.Body.Velocity = Vector2.Zero;

        var force = Vector2.Zero;
        force.X = SpringDampForce(ctx.Body.Position.X - hangX, ctx.Body.Velocity.X, cfg, ctx.Dt);
        // Hold-to-climb, undecided: while the press that made the grab is still
        // held (a tap or a climb — LedgePullState decides at LedgeAutoPullHoldTime),
        // a rising body is not caught. It coasts under gravity alone, so the
        // momentum it grabbed with is still there when the pull takes over. A
        // release (a tap) or the top of the rise hands it back to the hang spring.
        // Exception: when terrain obstructs the open-ledge pull clip (e.g. a low
        // tunnel ceiling), catch the rise at the C-space fallback's goal height so
        // fast upward momentum doesn't coast past the tunnel mouth into the wall.
        bool holdingGrabUp = ctx.UpHeldFrames > sinceEntry;
        bool catchAtFallbackGoal = false;
        float targetY = hangY;
        if (ctx.Body.Velocity.Y < 0f && holdingGrabUp
            && LedgePullState.TryPlanFallbackGoal(ctx, corner, _wallDir, out var fallbackGoal)
            && ctx.Body.Position.Y + ctx.Body.Velocity.Y * ctx.Dt <= fallbackGoal.Y)
        {
            catchAtFallbackGoal = true;
            targetY = fallbackGoal.Y;
        }
        bool coastRise = ctx.Body.Velocity.Y < 0f && holdingGrabUp && !catchAtFallbackGoal;
        force.Y = coastRise ? 0f
                : -cfg.GrabGravityCancel
                + SpringDampForce(ctx.Body.Position.Y - targetY, ctx.Body.Velocity.Y, cfg, ctx.Dt);
        ctx.Body.AppliedForce = force;

        // Ambient Off: body is pinned to the corner — an ambient redirect would fight
        // the hang contacts. Still called so cross-frame anchor state is cleared.
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }

    // Spring toward an anchor with a saturated damper. The raw linear damping term
    // (GrabDamping=100 vs 1/dt=30) overshoots per Euler step — harmless while the hang
    // FSDs clamp the body, but a re-grab from an abandoned pull arrives at pull speed
    // and would oscillate divergently. Clamp the damper at the force that exactly zeroes
    // velocity this frame. Same saturated-brake idiom as LedgePull's crest.
    private static float SpringDampForce(float error, float vel, MovementConfig cfg, float dt)
    {
        float damping = -vel * cfg.GrabDamping;
        if (dt > 0f)
        {
            float cancel = -vel / dt;
            if (MathF.Abs(damping) > MathF.Abs(cancel)) damping = cancel;
        }
        return -error * cfg.GrabSpringK + damping;
    }
}

// Executes the pull-up from a ledge grab. Activated by pressing Up while grabbed,
// by holding the press that made the grab (hold-to-climb, LedgeAutoPullHoldTime),
// or by pressing Up from anywhere above the hang the pull would still carry the
// body through (FromAbove).
// Releasing Up during the pull interrupts it. The pull FOLLOWS the authored clip
// as a geometric path (PathTracker — the same bead/band/progress solve the
// lattice walk uses): the retargeted clip is the shape, never a schedule, and
// the only actuator is the hands on the corner (CorrectorChannels.BuildGrip),
// capped and pace-faded. Where along the arc the body is comes from its
// position, so a body that arrives rising keeps its momentum through the pull.
public class LedgePullState : MovementState
{
    public override AnimTag AnimationTag => AnimTag.LedgePull;

    private readonly int _wallDir;

    public LedgePullState(int wallDir) => _wallDir = wallDir;

    // Read by LedgeGrabState's re-grab path and LedgeJumpState's preconditions to
    // match the side they're taking over from.
    public int WallDir => _wallDir;

    public override int ActivePriority  => MovementPriorities.LedgePullActive;
    public override int PassivePriority => MovementPriorities.LedgePullPassive;
    public override MovementResource Uses => MovementResource.Hands;
    public override MovementCapability RequiredCapabilities => MovementCapability.LedgeGrab;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        if (abilities.IsLedgeGrabbing)
        {
            if (abilities.GrabWallDir != _wallDir) return false;
            // A pull that cannot deliver must not start: the body has to fit on top.
            if (!Affordances.Standable(ctx.Chunks, abilities.GrabbedCorner, _wallDir)) return false;
            // Fresh press from the hang: tap-to-grab, tap-again-to-pull.
            if (ctx.Intents.Peek(IntentType.UpPress, ctx.CurrentFrame, out _, ctx.UpBufferFrames)) return true;
            // Hold-to-climb: the press that grabbed, still held at LedgeAutoPullHoldTime
            // (InputParser's one-shot UpHold) rolls straight into the pull; a tap hangs.
            // One-shot per press, and a pull spends any UpHold (Enter/Update), so a held
            // Up can't loop pulls through a timed-out re-grab.
            return ctx.Input.Up
                && ctx.Intents.Peek(IntentType.UpHold, ctx.CurrentFrame, out _, ctx.UpBufferFrames);
        }
        return LedgeGrabState.FacesLip(abilities, _wallDir) && FromAbove(ctx);
    }

    // An abandoned pull (Up released, or timed out) normally re-grabs and sags back to the
    // hang (LedgeGrabState path C). Not when the body has already risen far enough to make
    // it over: its bottom within CrawlOverSlack of the lip top — the pull's remaining
    // upward speed covers that much. Then the pull simply ends and the body carries on
    // over the lip. Height only; no input gate. First-guess threshold (2026-11-24), to be
    // tuned by feel.
    internal const float CrawlOverSlack = 0.8f * PlayerCharacter.Radius;
    internal static bool CrawlsOver(EnvironmentContext ctx, PlayerAbilityState abilities)
        => ctx.Body.Position.Y + PlayerCharacter.Radius <= abilities.GrabbedCorner.Y + CrawlOverSlack;

    // Entry without a hang: the body is already where the pull would carry it —
    // airborne beside a lip, above the hang line, not yet past the corner
    // (ExposedUpperCornerChecker.TryFindPullable's band) — and Up was just pressed
    // (the grab's buffered press). Airborne only: every point of a pull is, and a
    // grounded body at a step is the climb family's (Mantle/ArcJump), as is a
    // maneuver already under way — the pull never steals one.
    private bool FromAbove(EnvironmentContext ctx)
        => ctx.PreviousState(0) is not ClimbManeuverBase
           && !ctx.TryGetGround(out _)
           && ctx.Intents.Peek(IntentType.UpPress, ctx.CurrentFrame, out _, ctx.UpBufferFrames)
           && ExposedUpperCornerChecker.TryFindPullable(ctx.Body, ctx.Chunks, _wallDir, out var lip)
           && Affordances.Standable(ctx.Chunks, lip.InnerEdge, _wallDir);

    // The pull owns the corner while it executes — and for the one frame after it exits,
    // since the selection loop calls Suppresses on PreviousState(0). Both rules below
    // previously lived as `PreviousState(0) is LedgePullState` gates inside the candidate
    // states; centralizing them here makes the pull's contract local and complete.
    public override bool Suppresses(MovementState candidate, EnvironmentContext ctx)
    {
        // Once the body rises beside the lip the ledge top reads as ground, so an inward
        // hold satisfies the climb family's preconditions and its passive (46) would
        // steal the maneuver from the pull (43). The pull completes/exits on its own terms
        // and a queued jump routes to LedgeJumpState (LEDGE_PULL_INPUT_MATRIX.md rows B, K).
        if (candidate is ClimbManeuverBase) return true;
        // Mid-pull, only an *away* press reads as "kick off the wall and bail"; an
        // inward press launches LedgeJumpState off the corner instead (row K).
        return LedgeGrabState.IsInwardWallJump(candidate, ctx);
    }

    // Open-ledge target gate and completion height for the authored Hermite clip.
    private const float DefaultGateHeight  = 2f * PlayerCharacter.Radius + 4f;
    private const float DefaultStandHeight = 2f * PlayerCharacter.Radius;
    // Directional intent for the existing LatticePathPlanner.Solve when the preset
    // ledge-pull clip is C-space obstructed: mostly inward over the lip with a slight
    // upward tilt (~8.5°). Under LatticeConeCos = 0.05 (87° cone), this admits straight-up
    // (0, -1), straight-inward (wallDir, 0), and downward tunnel-mouth entries (1, +3)
    // while keeping inward tunnel/alcove entry strongly preferred over climbing the outer wall.
    private const float FallbackUpTilt   = 0.15f;
    private const float FallbackRiseCost = 2.5f;

    private static Vector2 FallbackIntent(int wallDir)
        => Vector2.Normalize(new Vector2(wallDir, -FallbackUpTilt));

    // Finds the first planned lattice sample that delivers the full body width past
    // `corner` on or above the lip surface (within hand GripReach). False when the
    // planner could not route over the corner (e.g. an impassable 1-high overhang).
    private static bool TryFindLandingSample(CoastSample[] path, int count, Vector2 corner, int wallDir,
        out Vector2 landing)
    {
        landing = default;
        float inset   = MovementLadder.HullHalfWidth;
        float maxY    = corner.Y - MovementLadder.HullBottom;
        float reach2  = CorrectorChannels.GripReach * CorrectorChannels.GripReach;
        for (int i = 0; i < count; i++)
        {
            var p = path[i].Pos;
            if (wallDir * (p.X - corner.X) < inset) continue;
            if (p.Y > maxY) continue;
            if ((p - corner).LengthSquared() > reach2) continue;
            landing = p;
            return true;
        }
        return false;
    }

    // Completion thresholds for the current pull. Open-ledge clips preserve the exact
    // authored standing height and corner-edge exit; C-space fallback pulls complete once
    // the body reaches the planned landing height and its full width is inside the landing.
    internal static (float completeY, float completeXInset, bool constrained)
        CompletionBounds(Vector2 corner, PlayerAbilityState abilities)
    {
        if (!abilities.PullConstrained)
            return (corner.Y - DefaultStandHeight, 0f, false);
        float floorLimitY = corner.Y - MovementLadder.HullBottom;
        float completeY   = MathF.Min(abilities.PullGoal.Y + 4f, floorLimitY + 0.5f);
        return (completeY, MovementLadder.HullHalfWidth, true);
    }

    // Tests whether the open-ledge pull clip from the hang pose is C-space obstructed,
    // and if so returns the existing LatticePathPlanner's landing pose past the lip
    // (used by LedgeGrabState to catch fast rising grabs at a low tunnel mouth).
    internal static bool TryPlanFallbackGoal(EnvironmentContext ctx, Vector2 corner, int wallDir,
        out Vector2 fallbackGoal)
    {
        fallbackGoal = default;
        var clip = ReferenceClipRegistry.Get(ReferenceClipRegistry.LedgePull);
        var s = ctx.Corrector;
        if (clip == null || s == null) return false;
        var entry = new Vector2(corner.X - wallDir * PlayerCharacter.Radius, corner.Y + PlayerCharacter.Radius);
        var gate  = new Vector2(corner.X + wallDir * (PlayerCharacter.Radius + 2f), corner.Y - DefaultGateHeight);
        var frame = new ReferenceFrame(clip, entry, gate);
        PathTracker.BuildClipOrFallback(ctx.Chunks, ctx.Body.Polygon, s, entry, Vector2.Zero, clip, frame,
            FallbackIntent(wallDir), hover: false, 0f, FallbackRiseCost, 0f,
            out _, out int latticeCount, out bool usedFallback, CorrectorChannels.GripReach);
        return usedFallback && TryFindLandingSample(s.LatticePath, latticeCount, corner, wallDir, out fallbackGoal);
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        if (!ctx.Input.Up) return false;
        if (!LedgeGrabState.LipStillSolid(ctx.Chunks, abilities.GrabbedCorner, _wallDir)) return false;
        if (vars.TimeInState >= MovementConfig.Current.MaxLipManeuverTime) return false;

        // Completion is judged against the grabbed corner and the pull's resolved goal
        // (both snapshot-covered in abilities).
        var corner = abilities.GrabbedCorner;
        var (completeY, completeXInset, _) = CompletionBounds(corner, abilities);
        bool atStandingHeight = ctx.Body.Position.Y < completeY;
        bool pastCorner       = _wallDir == 1
            ? ctx.Body.Position.X > corner.X + completeXInset
            : ctx.Body.Position.X < corner.X - completeXInset;
        return !(atStandingHeight && pastCorner);
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState = 0f;
        ctx.Intents.Consume(IntentType.UpPress, ctx.CurrentFrame, ctx.UpBufferFrames);
        ctx.Intents.Consume(IntentType.UpHold,  ctx.CurrentFrame, ctx.UpBufferFrames);
        // From above (no hang first): grip the lip the probe found, as a grab would.
        if (!abilities.IsLedgeGrabbing
            && ExposedUpperCornerChecker.TryFindPullable(ctx.Body, ctx.Chunks, _wallDir, out var lip))
        {
            abilities.GrabbedCorner   = lip.InnerEdge;
            abilities.HasDoubleJumped = false;
            abilities.Facing          = _wallDir;
        }
        // Retarget at Enter (BALLISTIC_CORRECTOR_PLAN §1): the clip's Entry anchor
        // = the hang pose the body holds; its Gate anchor = standing on top just past the
        // corner, placed past the open-ledge completion thresholds. When terrain obstructs
        // the preset clip, BuildClipOrFallback switches to LatticePathPlanner.Solve in
        // C-space and updates PullGoal / PullConstrained.
        var corner = abilities.GrabbedCorner;
        // Anchored at the hang height or below: a body already risen above it
        // (a rising grab carried by hold-to-climb) joins the arc partway up
        // rather than retargeting the clip to start above its own gate.
        vars.RefEntry = new Vector2(ctx.Body.Position.X,
                                    MathF.Max(ctx.Body.Position.Y, corner.Y + PlayerCharacter.Radius));
        vars.RefGate  = new Vector2(corner.X + _wallDir * (PlayerCharacter.Radius + 2f),
                                    corner.Y - DefaultGateHeight);
        abilities.PullGoal        = vars.RefGate;
        abilities.PullConstrained = false;
        var clip = ReferenceClipRegistry.Get(ReferenceClipRegistry.LedgePull);
        var s = ctx.Corrector;
        if (clip != null && s != null)
        {
            var frame = new ReferenceFrame(clip, vars.RefEntry, vars.RefGate);
            PathTracker.BuildClipOrFallback(ctx.Chunks, ctx.Body.Polygon, s, ctx.Body.Position,
                ctx.Body.Velocity, clip, frame,
                FallbackIntent(_wallDir), hover: false, 0f, FallbackRiseCost, 0f,
                out _, out int latticeCount, out bool usedFallback, CorrectorChannels.GripReach);
            if (usedFallback && TryFindLandingSample(s.LatticePath, latticeCount, corner, _wallDir, out var landing))
            {
                abilities.PullGoal        = landing;
                abilities.PullConstrained = true;
            }
        }
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState += ctx.Dt;

        // Keep a queued jump alive while committed to the pull: LedgeJumpState
        // normally consumes it the same frame; the keep-alive covers a frame it
        // can't bid (the corner briefly out of grip reach). It stops when the pull
        // ends, so an unconsumed press expires on its normal window.
        ctx.Intents.Refresh(IntentType.Jump, ctx.CurrentFrame, ctx.JumpBufferFrames);
        // An UpHold issued while this pull runs belongs to this press — spent here,
        // so it can't restart a pull after a timed-out re-grab.
        ctx.Intents.Consume(IntentType.UpHold, ctx.CurrentFrame, ctx.UpBufferFrames);

        ctx.Body.AppliedForce = Vector2.Zero;   // the hands are the only actuator
        var clip = ReferenceClipRegistry.Get(ReferenceClipRegistry.LedgePull);
        var s = ctx.Corrector;
        if (clip != null && s != null && ctx.Dt > 0f)
        {
            // Clip-first, C-space lattice fallback: open ledges follow the exact authored
            // Hermite arc; obstructed ledges (tunnels, overhangs, hanging blocks, alcoves)
            // fall back directly to the existing LatticePathPlanner.Solve.
            var corner = abilities.GrabbedCorner;
            var frame = new ReferenceFrame(clip, vars.RefEntry, vars.RefGate);
            int nv = PathTracker.BuildClipOrFallback(ctx.Chunks, ctx.Body.Polygon, s, ctx.Body.Position,
                ctx.Body.Velocity, clip, frame,
                FallbackIntent(_wallDir), hover: false, 0f, FallbackRiseCost, 0f,
                out float arcLength, out int latticeCount, out bool usedFallback, CorrectorChannels.GripReach);
            if (usedFallback && TryFindLandingSample(s.LatticePath, latticeCount, corner, _wallDir, out var landing))
            {
                abilities.PullGoal        = landing;
                abilities.PullConstrained = true;
            }
            else if (usedFallback)
            {
                // Planner could not route past the corner (e.g. impassable overhang):
                // revert to the clip for an honest bonk until timeout.
                nv = PathTracker.BuildClipPolyline(s, ctx.Body.Position, clip, frame, out arcLength);
                abilities.PullGoal        = vars.RefGate;
                abilities.PullConstrained = false;
            }
            else
            {
                abilities.PullGoal        = vars.RefGate;
                abilities.PullConstrained = false;
            }
            float pace = arcLength / MathF.Max(clip.Duration, 1e-4f);
            var grip = new GripPathPolicy(corner, _wallDir, pace);
            PathTracker.FollowPolyline(ctx, s, nv, ref grip);
        }
        // Ambient Off: the grip solve is this state's corrector — no ambient
        // redirect on top. Still called so cross-frame anchor state is cleared.
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }
}

// Jump off a gripped corner — from the hang (LedgeGrab) or from any point of a
// ledge pull — on an inward or neutral jump press (away + Space is WallJump's,
// which outbids this). The corner is the launch surface: a JumpServo drives vy
// toward LedgeJumpTargetVy relative to the (static) ledge for as long as the
// legs can still push off it, i.e. until they are fully extended above the
// corner (body center at standing height over its top). That push is committed —
// the jump is that powerful from a dead hang. Past it the state is an ordinary
// jump hold: the servo keeps powering while Space is held, up to MaxJumpHoldTime
// — which is all a launch from the top of a pull, already at standing height,
// gets. Two-sided servo: a pull's surplus vy is braked to a normal jump, never
// stacked onto one (Plans/LEDGE_PULL_INPUT_MATRIX.md rows I, J′, K).
public class LedgeJumpState : MovementState
{
    private readonly int _wallDir;

    public LedgeJumpState(int wallDir) => _wallDir = wallDir;

    public override int ActivePriority  => MovementPriorities.LedgeJumpActive;
    public override int PassivePriority => MovementPriorities.LedgeJumpPassive;
    public override MovementCapability RequiredCapabilities => MovementCapability.Jump;
    public override AnimTag AnimationTag => AnimTag.LedgeJump;

    // Upright ledge launch matching airborne com offset (ledgejump.json).
    public override BoundingBox HurtboxBounds(PhysicsBody body, int facing, in MovementVars vars)
        => FacingBox(body.Position, facing, -5.0f, 6.0f, -8.0f, 11.5f);

    // Legs fully extended below the body center: a standing body's floor line.
    private static float LegReach => PlayerCharacter.StandingHeight - PlayerCharacter.Radius;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        bool gripping = ctx.PreviousState(0) switch
        {
            LedgeGrabState grab => grab.WallDir == _wallDir,
            LedgePullState pull => pull.WallDir == _wallDir,
            _ => false,
        };
        if (!gripping) return false;
        if (!ctx.Intents.Peek(IntentType.Jump, ctx.CurrentFrame, out _, ctx.JumpBufferFrames)) return false;
        return CorrectorChannels.InGripReach(ctx.Body.Position, abilities.GrabbedCorner);
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        var cfg = MovementConfig.Current;
        // Push phase: the legs still reach the corner. Liveness-capped like the
        // other lip maneuvers (a ceiling over the lip can stall it).
        bool legsOnCorner = ctx.Body.Position.Y + LegReach > abilities.GrabbedCorner.Y;
        if (legsOnCorner) return vars.TimeInState < cfg.MaxLipManeuverTime;
        // Then an ordinary jump hold.
        return !vars.JumpReleased && vars.TimeInState < cfg.MaxJumpHoldTime;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState  = 0f;
        vars.JumpReleased = !ctx.Input.Space;
        ctx.Intents.Consume(IntentType.Jump, ctx.CurrentFrame, ctx.JumpBufferFrames);
        // No velocity write — the servo in Update IS the launch.
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        vars.TimeInState += ctx.Dt;
        if (!ctx.Input.Space) vars.JumpReleased = true;

        var cfg = MovementConfig.Current;
        var m   = ctx.Modifiers;
        var force = Vector2.Zero;
        // Ledge terrain is static — sourceVy = 0.
        force.Y = JumpServo.Force(ctx.Body.Velocity.Y, 0f,
            cfg.LedgeJumpTargetVy, cfg.LedgeJumpServoAccel, cfg.LedgeJumpGravityCancel, ctx.Dt);
        force.X = AirControl.Apply(ctx,
            cfg.AirAccel    * m.AirAccel,
            cfg.MaxAirSpeed * m.MaxAirSpeed,
            cfg.AirDrag     * m.AirDrag);

        ctx.Body.AppliedForce = force;

        // Ambient Off: the launch off the corner is a committed arc past the very
        // corner an ambient ramp would try to steer around — keep the layer out for
        // the launch frames. Still called so cross-frame anchor state is cleared.
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }
}
