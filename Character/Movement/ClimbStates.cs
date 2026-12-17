using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The climb family (BALLISTIC_CORRECTOR_PLAN steps 4 + 6): the at-speed 1-block
// vault (ParkourState), the slow/flush 1-block climb (MantleState), and the
// taller arc-jump band (ArcJumpState) share ClimbManeuverBase; each subclass
// owns only its rise band and entry-speed gate. Behind
// MovementConfig.CorrectorClimbEnabled for A/B; class names match the
// vault-family sim fixtures ("Parkour" / "Mantle" / "ArcJump").
//
// Shape: Enter launches a one-shot ballistic hop (ApexHopVy capped by ceiling
// clearance and MaxAssistRiseSpeed), and Update tracks the authored Hermite clip
// (or its C-space lattice fallback under low ceilings) through PathTracker +
// GripPathPolicy. CheckPreConditions runs the same C-space clip-or-lattice-fallback
// feasibility check so entry and execution agree on one planner without running
// the legacy 128-iteration ManeuverCorrector.
//
// Split between the vault and the mantle is the entry-speed gate
// (MantleMaxEntrySpeed); cancel-on-release and MaxLipManeuverTime liveness as
// everywhere in the climb family. Update passes FoldProfile.None — the
// ambient layer must never fight an owned maneuver.
public abstract class ClimbManeuverBase : MovementState
{
    protected readonly int _dir;
    protected ClimbManeuverBase(int dir) => _dir = dir;

    // The rise band this maneuver claims (px) and whether the body must arrive
    // at speed (the running/flush split between the vault and the mantle).
    protected abstract float RiseBandMin { get; }
    protected abstract float RiseBandMax { get; }
    protected abstract bool  RequiresRunningEntry { get; }
    // The authored arc this climb follows (ReferenceClips/<name>.json, baked in
    // ReferenceClipRegistry) — the same arc the animation's body path maps from.
    protected abstract string ClipName { get; }
    // Per-maneuver off switch (MovementConfig), checked with CorrectorClimbEnabled.
    protected virtual bool Enabled => true;
    // Only MantleState may climb out of surface swimming onto a dry 1-tile shoreline bank.
    protected virtual bool AllowWaterExit => false;

    protected bool IsWaterExitContext(EnvironmentContext ctx)
        => AllowWaterExit
        && ctx.PreviousState(0) is SwimmingState
        && ctx.Fluid.Submersion >= SwimmingState.ExitSubmersion
        && !ctx.Fluid.HeadSubmerged;

    // Each subclass names its own clip family. They shared AnimTag.Parkour (and so one clip)
    // until 2026-08-04 — a speed vault, a flush climb and a two-block arc all reading as the
    // same animation. The sim split has always been real (entry speed + rise band).

    public override int ActivePriority  => MovementPriorities.ClimbActive;
    public override int PassivePriority => MovementPriorities.ClimbPassive;
    public override MovementCapability RequiredCapabilities => MovementCapability.LedgeGrab;
    // A vault/mantle/arc-jump is footwork, not a jump: a slash out of it is a ground slash.
    public override bool GroundedForActions => true;

    // Height-fraction progress + lip grip for the hands overlay — pure functions
    // of MovementVars/body, so a restore rebuilds them (LedgeStates idiom).
    private float   _progress;
    private Vector2 _gripCorner;
    private bool    _hasGrip;
    public override float AnimationProgress => _progress;
    public override bool TryAnimationGrip(out Vector2 target) { target = _gripCorner; return _hasGrip; }
    public override void ResetTransient(PhysicsBody body) { _progress = 0f; _gripCorner = default; _hasGrip = false; }

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
    {
        var cfg = MovementConfig.Current;
        if (!cfg.CorrectorClimbEnabled || !Enabled) return false;
        if (ctx.Intent.HeldHorizontal != _dir) return false;
        // Launch gate (StandingState's entry rule): a body rising faster than
        // support could ever push it is ballistic — the ground probe merely
        // SEEING a floor doesn't make it standable. Without this the vault
        // re-triggers off a jump's ascent (the probe reaches ~SupportReach)
        // and re-injects hop energy mid-launch.
        if (-ctx.Body.Velocity.Y > cfg.SpringMaxRiseSpeed) return false;
        // Running/flush split: the 1-block vault leaves at-or-below-gate entries to
        // MantleState; the taller band has no mantle partner and fires at any speed.
        if (RequiresRunningEntry && _dir * ctx.Body.Velocity.X <= cfg.MantleMaxEntrySpeed) return false;

        if (!TryResolveClimbTarget(ctx, out var corner, out float targetY, out float gateY,
                                   out float ceilY, out bool waterExit))
            return false;
        // Bid only on a lip that has not just beaten a climb with this direction held.
        if (abilities.FailedLipDir == _dir && abilities.FailedLip == corner) return false;

        // Trigger-by-feasibility aligned with PathTracker execution: test the exact
        // authored Hermite clip in C-space first (24 point queries, zero solver cost
        // on open steps); only when an obstacle clips the authored crest, ask
        // LatticePathPlanner.Solve — the same fallback Update will follow — whether
        // a clear C-space route delivers past the lip at gate height.
        var s = ctx.Corrector;
        if (s == null) return true;   // hand-built test contexts: cheap gates only
        var clip = ReferenceClipRegistry.Get(ClipName);
        if (clip == null) return true;

        var refEntry  = ctx.Body.Position;
        var refGate   = new Vector2(corner.X + _dir * (0.5f * PlayerCharacter.Radius + 2f),
                                    gateY);
        var frame     = new ReferenceFrame(clip, refEntry, refGate);
        int clipNv    = PathTracker.BuildClipPolyline(s, refEntry, clip, frame, out _);
        if (PathTracker.IsPolylineClear(ctx.Chunks, ctx.Body.Polygon, s.BeadVerts, clipNv))
            return true;

        float vy0 = LaunchHopVy(ctx, targetY, ceilY, waterExit);
        var postHopVel  = new Vector2(ctx.Body.Velocity.X, MathF.Min(ctx.Body.Velocity.Y, -vy0));
        var toGate      = refGate - refEntry;
        var fallbackDir = toGate.LengthSquared() > 1e-6f
            ? Vector2.Normalize(toGate)
            : Vector2.Normalize(new Vector2(_dir, -0.5f));
        float lookahead = MathF.Max(CorrectorChannels.GripReach,
                                    toGate.Length() + Chunk.TileSize);
        int latticeCount = s.Lattice.Solve(ctx.Chunks, ctx.Body.Polygon, refEntry, postHopVel,
            fallbackDir, hover: false, 0f, riseCost: 0f, recoverCost: 0f,
            s.LatticePath, out _, out _, lookahead);
        if (latticeCount < 2) return false;

        for (int k = 0; k < latticeCount; k++)
        {
            var pt = s.LatticePath[k].Pos;
            if (pt.Y <= targetY + cfg.CorrectorRefusalResidual
                && _dir * (pt.X - corner.X) > 0f)
                return true;
        }
        return false;
    }

    // Resolves the climb lip, landing target Y, clip gate Y, and overhead ceiling.
    // On dry land this reads CorridorProbe (rejecting underwater landings so submerged
    // steps stay pure swimming). For MantleState swimming head-out at the surface, it
    // reads the dry shoreline bank directly so deep-water banks auto-mantle cleanly.
    private bool TryResolveClimbTarget(EnvironmentContext ctx, out Vector2 corner,
        out float targetY, out float gateY, out float ceilY, out bool waterExit)
    {
        corner = default; targetY = 0f; gateY = 0f; ceilY = float.NegativeInfinity; waterExit = false;
        var cfg = MovementConfig.Current;

        if (IsWaterExitContext(ctx))
        {
            if (!SwimmingState.TryFindShorelineBank(ctx, _dir, out corner, out ceilY))
                return false;
            if (ctx.TryGetCeiling(out var overhead) && overhead.Position.Y > ceilY)
                ceilY = overhead.Position.Y;
            // Water-exit climb lands just above the dry bank top (inside StandingState's
            // leg-reach window) so the arc clears the lip cleanly within MaxLipManeuverTime
            // and StandingState smoothly lifts the body the remaining px to hover.
            float maxGateY = corner.Y - MovementLadder.HullBottom - 0.5f;
            targetY = corner.Y - MovementLadder.HullBottom - 8f;
            if (!float.IsNegativeInfinity(ceilY))
                targetY = MathF.Max(targetY, ceilY + PlayerCharacter.Radius + 1f);
            targetY = MathF.Min(targetY, maxGateY - 1f);
            gateY   = MathF.Min(targetY + 2f, maxGateY);
            waterExit = true;
            return true;
        }

        if (!ctx.TryGetGround(out _)) return false;

        var corridor = ctx.GetCorridor(_dir);
        if (!corridor.TryFirstRise(out var rise)) return false;
        if (rise.Delta < RiseBandMin || rise.Delta > RiseBandMax) return false;

        // Never climb onto an underwater landing: submerged steps stay pure swimming.
        if (ctx.Chunks != null)
        {
            int landGx = (int)MathF.Floor((rise.Pos.X + _dir * 2f) / Chunk.TileSize);
            int landGy = (int)MathF.Floor((rise.Pos.Y - 2f) / Chunk.TileSize);
            if (ctx.Chunks.GetCellFluid(landGx, landGy) != Fluid.None)
                return false;
        }

        // A climb lands to STAY. A landing under a low ceiling is fine when it
        // is a PLATEAU (the corridor's crouch-raised gate exists for exactly
        // that — the flattened tunnel vault), but a narrow PEDESTAL under a
        // ceiling — the tunnel floor bump — is terrain to CROSS: delivering on
        // top parks the body head-high a stride away from the next ceiling
        // feature, and the exit carry eats the bonk. Crossing bumps is the
        // ambient fold's job; refuse and stay out of its way.
        if (rise.Column < corridor.ColumnCount
            && !float.IsNegativeInfinity(corridor.CeilY[rise.Column])
            && corridor.FloorY[rise.Column] - corridor.CeilY[rise.Column]
               < PlayerCharacter.StandingHeight)
        {
            int look = Math.Min(rise.Column + 2, corridor.ColumnCount - 1);
            for (int i = rise.Column + 1; i <= look; i++)
                if (corridor.FloorY[i] > corridor.FloorY[rise.Column] + rise.Delta * 0.5f)
                    return false;   // floor drops back off: a bump, not a landing
        }

        float dist = _dir * (rise.Pos.X - ctx.Body.Bounds.Side(_dir));
        if (dist > cfg.CorrectorClimbTriggerDistance) return false;

        corner  = rise.Pos;
        targetY = corridor.ClimbTargetY(rise.Column);
        gateY   = targetY + 2f;
        int lastCol = Math.Min(rise.Column + 2, corridor.ColumnCount - 1);
        for (int i = 0; i <= lastCol; i++)
            if (!float.IsNegativeInfinity(corridor.CeilY[i]) && corridor.CeilY[i] > ceilY)
                ceilY = corridor.CeilY[i];
        return true;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        if (ctx.Intent.CurrentHorizontal != _dir) return false;                    // release cancels
        if (vars.TimeInState >= MovementConfig.Current.MaxLipManeuverTime) return false; // stuck → bail
        // Delivered: past the lip and in StandingState's hands — the ground probe
        // sees the step and the body is not rising faster than a support could
        // push (StandingState's own entry rule) — so normal arbitration claims it
        // the next frame. Past the lip with the step under the probe already means
        // "on top"; a height test on top of that kept a body that had settled onto
        // the step (below the hover line — nothing holds hover in a climb) stuck
        // to the timeout. A climb that crests high stays in the climb until it is
        // standable: completing in mid-air left Falling hovering it there.
        bool past = _dir == 1
            ? ctx.Body.Position.X > vars.MantleCorner.X + PlayerCharacter.Radius * 0.5f
            : ctx.Body.Position.X < vars.MantleCorner.X - PlayerCharacter.Radius * 0.5f;
        bool standable = ctx.TryGetGround(out _)
                         && -ctx.Body.Velocity.Y <= MovementConfig.Current.SpringMaxRiseSpeed;
        return !(past && standable);
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        var cfg = MovementConfig.Current;
        vars.TimeInState = 0f;
        TryResolveClimbTarget(ctx, out var corner, out float targetY, out float gateY,
                              out float ceilY, out bool waterExit);   // precondition just verified it exists
        vars.MantleCorner    = corner;
        vars.MantleTargetY   = targetY;
        vars.MantleEntryY    = ctx.Body.Position.Y;
        vars.EntrySpeed      = MathF.Max(_dir * ctx.Body.Velocity.X, cfg.MaxWalkSpeed);
        // The climb's clip, retargeted: Entry = where the climb starts; Gate = just
        // past the completion line (half a radius past the lip) and a couple of px
        // BELOW the standing line, so the arc ends inside StandingState's ground-
        // probe window — the completion test hands the body to Standing there, and
        // Standing's legs lift it the last px to hover. An arc ending above the
        // window held the body hovering just out of the hand-off's reach.
        vars.RefEntry = ctx.Body.Position;
        vars.RefGate  = new Vector2(corner.X + _dir * (0.5f * PlayerCharacter.Radius + 2f),
                                    gateY);
        abilities.Facing = _dir;
        abilities.HasDoubleJumped = false;
        // The lip the hands go for, as sim state: JumpingState.TryCornerLaunch reads
        // it (a jump mid-climb pushes off the lip) — never the animation's grip.
        abilities.GrabbedCorner = corner;

        // One-shot entry hop — the launch, a velocity write (jumps are hybrid):
        // the honest ballistic hop to the gate height + ArcJumpApexMargin, no more.
        // Nothing brakes a rise below the lip (the grip only lifts and pulls
        // there), so HopVy's lip-timing term — which over-launched and relied on
        // the old feedforward's uncapped envelope brake — is not used; the grip
        // channels carry the arc over the lip. Capped by the deliberate-jump
        // ceiling and by head clearance under any ceiling over the arc.
        float vy0 = LaunchHopVy(ctx, vars.MantleTargetY, ceilY, waterExit);
        ctx.Body.Velocity.Y = MathF.Min(ctx.Body.Velocity.Y, -vy0);

        // Reference capture (render-only): the authored arc as planned from the
        // post-hop entry state, uncorrected — frozen for the maneuver's duration.
        if (ctx.Corrector is { CaptureTrajectories: true } cap)
            cap.ReferenceCount = BallisticPredictor.PredictGuided(
                ctx.Body, ctx.Chunks, _dir, vars.EntrySpeed, startGrounded: false,
                ctx.Gravity, ctx.Dt,
                Math.Min(cfg.CorrectorHorizon, BallisticPredictor.MaxHorizon),
                cap.ReferenceTrajectory);
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        // Drop captured trajectories with the maneuver — the overlay must not keep
        // drawing a stale plan after the state hands the body off.
        if (ctx.Corrector is { } s) { s.ReferenceCount = 0; s.BeginFrame(); }

        // Left without getting past the lip while the direction is still held: the climb
        // did not deliver (bonked, timed out, slid back). Remember the lip so the family
        // does not fire on it again every frame; releasing the direction clears it.
        bool past = _dir * (ctx.Body.Position.X - vars.MantleCorner.X) > 0f;
        if (!past && ctx.Intent.CurrentHorizontal == _dir)
        {
            abilities.FailedLip    = vars.MantleCorner;
            abilities.FailedLipDir = _dir;
        }
    }

    // The ballistic hop that just reaches the gate height + ArcJumpApexMargin.
    private static float ApexHopVy(EnvironmentContext ctx, float targetY)
        => BallisticPredictor.BallisticVy(MathF.Max(0f, ctx.Body.Position.Y - targetY)
                                          + MovementConfig.Current.ArcJumpApexMargin);

    // Entry hop velocity shared by CheckPreConditions (lattice fallback) and Enter.
    // Water-exit mantles compensate for viscous water drag while clearing the waterline,
    // still capped by overhead ceiling clearance and MaxAssistRiseSpeed.
    private static float LaunchHopVy(EnvironmentContext ctx, float targetY, float ceilY, bool waterExit)
    {
        var cfg = MovementConfig.Current;
        float ceilCap = CeilingCapVyForCeil(ctx, ceilY);
        float vy0 = ApexHopVy(ctx, targetY);
        if (waterExit)
            vy0 = MathF.Max(vy0 * 1.25f, cfg.WaterSurfaceHopSpeed);
        return MathF.Min(MathF.Min(vy0, ceilCap), cfg.MaxAssistRiseSpeed);
    }

    private static float CeilingCapVyForCeil(EnvironmentContext ctx, float ceil)
    {
        if (float.IsNegativeInfinity(ceil)) return float.PositiveInfinity;
        float halfHeight = (PlayerCharacter.StandingHeight - PlayerCharacter.Radius) * 0.5f;
        float apexCenterMin = ceil + halfHeight + CeilingClearMargin;
        return BallisticPredictor.BallisticVy(MathF.Max(0f, ctx.Body.Position.Y - apexCenterMin));
    }

    // Head-clearance cap on a hop: the apex keeps the head under the LOWEST
    // ceiling across the arc's columns (see HopVy).
    private float CeilingCapVy(EnvironmentContext ctx, in CorridorCorner rise)
    {
        var corridor = ctx.GetCorridor(_dir);
        float ceil = float.NegativeInfinity;   // y-down: larger = lower = more restrictive
        int lastCol = Math.Min(rise.Column + 2, corridor.ColumnCount - 1);
        for (int i = 0; i <= lastCol; i++)
            if (!float.IsNegativeInfinity(corridor.CeilY[i]) && corridor.CeilY[i] > ceil)
                ceil = corridor.CeilY[i];
        return CeilingCapVyForCeil(ctx, ceil);
    }

    // Hop sizing: vy so the arc clears the gate + margin BOTH at apex (the
    // pure-ballistic floor) and at the moment the body's face reaches the lip at
    // current speed. The lip term only applies to running entries — for flush/slow
    // starts tLip blows up and the pure apex hop is the honest arc.
    //
    // CEILING CAP: the hop is sized for open sky, but the corridor scan knows
    // the ceiling over the whole approach — an arc whose apex would put the
    // head into it is a head-bonk, not a climb. Cap vy so the apex keeps head
    // clearance under the LOWEST ceiling across the arc's columns; if the
    // capped arc can't deliver, the feasibility gate refuses and the ambient
    // fold (which hops tunnel bumps within its own ceiling budget) keeps the
    // body. This is what keeps the climb family out of tight tunnels.
    protected float HopVy(EnvironmentContext ctx, in CorridorCorner rise, float targetY)
    {
        var cfg = MovementConfig.Current;
        float needH = MathF.Max(0f, ctx.Body.Position.Y - targetY) + cfg.ArcJumpApexMargin;
        float vyApex = BallisticPredictor.BallisticVy(needH);
        float vy0    = vyApex;
        float vx     = _dir * ctx.Body.Velocity.X;
        float dist   = _dir * (rise.Pos.X - ctx.Body.Bounds.Side(_dir));
        // The lip term is a TIMING model — "clear the gate by the time the face
        // arrives" — and only means something while the face is genuinely
        // ahead. At dist → 0 it degenerates (tLip → 0, vyLip → ∞): a face
        // already at the leading edge can't be beaten by any launch, so the
        // apex hop is the honest arc there.
        if (vx > cfg.MantleMaxEntrySpeed && dist > 2f)
        {
            float tLip  = dist / vx;
            float vyLip = needH / tLip + 0.5f * Simulation.WorldGravityY * tLip;
            vy0 = MathF.Max(vyApex, vyLip);
            // Assist cap (movement_todo #3): the lip term is a demand, not an
            // entitlement — an automatic hop never exceeds what a deliberate
            // ground jump could author. If the capped arc can't make the
            // timing, the feasibility gate (which plans with this same
            // sizing) refuses and the player jumps it themselves.
            vy0 = MathF.Min(vy0, cfg.MaxAssistRiseSpeed);
        }

        return MathF.Min(vy0, CeilingCapVy(ctx, rise));
    }

    private const float CeilingClearMargin = 2f;   // px of head clearance the hop must keep
    // Vertical haul pace while pulling out of water below the bank top (well under
    // MaxAssistRiseSpeed; reverts to MaxWalkSpeed once the body clears the lip).
    private const float WaterExitHaulPace  = 125f;

    // Pure snapshot-safe check: did this mantle start from water (so Update keeps
    // vertical haul pace until the feet clear the bank top)?
    private bool IsWaterExitArc(EnvironmentContext ctx, in MovementVars vars)
    {
        if (!AllowWaterExit || ctx.Chunks == null) return false;
        if (ctx.Fluid.InWater) return true;
        int gx = (int)MathF.Floor(vars.RefEntry.X / Chunk.TileSize);
        int gy = (int)MathF.Floor(vars.RefEntry.Y / Chunk.TileSize);
        return ctx.Chunks.GetCellFluid(gx, gy) != Fluid.None
            || ctx.Chunks.GetCellFluid(gx, gy + 1) != Fluid.None;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref MovementVars vars)
    {
        var cfg = MovementConfig.Current;
        vars.TimeInState += ctx.Dt;

        _gripCorner = vars.MantleCorner;
        _hasGrip = true;
        float span = vars.MantleEntryY - vars.MantleTargetY;
        _progress = span > 1f
            ? Math.Clamp((vars.MantleEntryY - ctx.Body.Position.Y) / span, 0f, 1f)
            : 0f;

        // ── The climb FOLLOWS its authored arc as a path (PathTracker) ──
        // The entry hop (Enter) is the launch — a jump, so a velocity write. From
        // there the only actuator is the hands on the lip (the grip channels on
        // MantleCorner: lift, pull over, hold toward it, brace off the face), as
        // for the ledge pull; nothing is a clock. Pace: running speed — the climb
        // family's speed-cap principle (BACKLOG 1.21, SpeedInvariantTests): the
        // arms may carry the body at a run but never add speed past it; a faster
        // entry keeps its own momentum (the fades never brake).
        // Clip-first, C-space lattice fallback: open steps follow the exact authored
        // clip; when a low ceiling, overhang, or hanging block intersects the clip's
        // crest, LatticePathPlanner.Solve routes around it within GripReach.
        ctx.Body.AppliedForce = Vector2.Zero;
        var clip = ReferenceClipRegistry.Get(ClipName);
        var s = ctx.Corrector;
        if (clip != null && s != null && ctx.Dt > 0f)
        {
            var frame = new ReferenceFrame(clip, vars.RefEntry, vars.RefGate);
            var fallbackDir = Vector2.Normalize(new Vector2(_dir, -0.15f));
            int nv = PathTracker.BuildClipOrFallback(ctx.Chunks, ctx.Body.Polygon, s,
                ctx.Body.Position, ctx.Body.Velocity, clip, frame,
                fallbackDir, hover: false, 0f, riseCost: 2.5f, recoverCost: 0f,
                out _, out _, out _, CorrectorChannels.GripReach);
            bool waterExit = IsWaterExitArc(ctx, in vars);
            float pace = waterExit && ctx.Body.Position.Y >= vars.MantleCorner.Y - MovementLadder.HullBottom
                ? WaterExitHaulPace
                : cfg.MaxWalkSpeed;
            var grip = new GripPathPolicy(vars.MantleCorner, _dir, pace);
            PathTracker.FollowPolyline(ctx, s, nv, ref grip);
        }

        // Ambient stays Off: the path solve owns correction, and an ambient
        // assist would fight the owned arc. The call still runs every frame so
        // Apply's early-out clears the cross-frame anchor state.
        ApplyAmbient(ctx, ref vars, FoldProfile.None);
    }
}

// The at-speed 1-block vault (build step 4). Slow/flush 1-block entries belong
// to MantleState.
public class ParkourState : ClimbManeuverBase
{
    public ParkourState(int dir) : base(dir) { }
    protected override string ClipName => ReferenceClipRegistry.Parkour;
    public override AnimTag AnimationTag => AnimTag.Parkour;
    protected override bool Enabled => MovementConfig.Current.ParkourEnabled;
    protected override float RiseBandMin => MovementConfig.Current.MantleMinRise;
    protected override float RiseBandMax => MovementConfig.Current.MantleMaxRise;
    protected override bool  RequiresRunningEntry => true;
}

// The slow/flush 1-block climb: same band as the Parkour vault, claiming the
// entries AT or below the speed gate — the deliberate walk-up/stalled case.
// Same hop-plus-envelope motion; from near-rest the hop is the pure-apex
// ballistic, which reads as the old servo climb without the bespoke shepherd.
public class MantleState : ClimbManeuverBase
{
    public MantleState(int dir) : base(dir) { }
    protected override string ClipName => ReferenceClipRegistry.Mantle;
    public override AnimTag AnimationTag => AnimTag.Mantle;
    protected override float RiseBandMin => MovementConfig.Current.MantleMinRise;
    protected override float RiseBandMax => MovementConfig.Current.MantleMaxRise;
    protected override bool  RequiresRunningEntry => false;
    protected override bool  AllowWaterExit => true;

    // Complement of the Parkour gate on dry land so exactly one of the pair bids per frame.
    // In water ParkourState is suppressed, so a surface swimmer mantles at any swim speed.
    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
        => (_dir * ctx.Body.Velocity.X <= MovementConfig.Current.MantleMaxEntrySpeed
            || IsWaterExitContext(ctx))
           && base.CheckPreConditions(ctx, abilities);
}

// The taller climb band (build step 6): rises above the mantle band up to the
// corridor's maneuver envelope (~2 blocks). No mantle partner ⇒ fires at any
// entry speed, including flush-from-rest against the step.
public class ArcJumpState : ClimbManeuverBase
{
    public ArcJumpState(int dir) : base(dir) { }
    protected override string ClipName => ReferenceClipRegistry.ArcJump;
    public override AnimTag AnimationTag => AnimTag.ArcJump;
    protected override float RiseBandMin => MovementConfig.Current.MantleMaxRise;
    protected override float RiseBandMax => MovementConfig.Current.CorridorMaxRise;
    protected override bool  RequiresRunningEntry => false;

    // movement_todo #6: the 2-block arc is a DELIBERATE move — Up held, and
    // either genuinely running in (≥ ArcJumpRunSpeed) or facing a lip there is
    // no other way up.
    //
    // The run gate exists only to hand the standstill to LedgeGrab (Passive 42),
    // and that hand-off is real only when there is something to HANG from: the
    // grab probes at head height, so a rise shorter than StandingHeight has no
    // graspable corner and refusing there just leaves the player standing at the
    // wall with Up held and nothing bidding. That gap is not hypothetical — the
    // band between MantleMaxRise and StandingHeight is exactly where a 2-block
    // step lands once TileSize is small enough (22 px at TileSize 11), so the
    // whole hold-Up-to-climb-a-2-block-ledge case fell into it.
    //
    // Speed still decides whenever both moves are genuinely available: run at a
    // hangable ledge and you arc it, walk up to one and you hang.
    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities)
        => ctx.Input.Up
           && (_dir * ctx.Body.Velocity.X >= MovementConfig.Current.ArcJumpRunSpeed
               || !ctx.TryGetLedgeCorner(_dir, out _))
           && base.CheckPreConditions(ctx, abilities);
}
