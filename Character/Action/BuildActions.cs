using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// ---------- Block Paint — plain RMB: paint outside terrain, charge inside ---------

// Plain RMB does two jobs, and which one depends entirely on where the cursor is:
//   cursor OUTSIDE solid — paint. A ball trails the cursor with inertia, leaking mass
//     into the cell underneath; TileMassField's cascade turns it into sprouts. Because
//     the ball lags and mass spills, a stroke lays down a mound that thickens where you
//     slow down instead of a 1-cell ribbon.
//   cursor INSIDE solid  — charge. Nothing is placed; BuildMeters converts reservoir into
//     eruption charge (see BuildMeters.StepCharging).
//
// That in-solid/out-of-solid split is doing more work than it looks. It's what keeps the
// two gestures from colliding: painting only happens in open space, charging only inside
// terrain, so they're mutually exclusive by construction rather than by a modifier key.
//
// The ERUPTION is a release-time upgrade of this same stroke, not a separate state:
// when a charged hold leaves the ground it simply starts painting (nothing is lost by
// waiting — banked charge decays back into paintable budget), and if RMB is released
// while the ball is moving fast enough, Exit detaches the live paint ball as a
// free-flying MassBall carrying the banked charge. The discriminator is the conjunction
//   (a) real charge banked      — you spent time biting into terrain (EruptMinToFire),
//   (b) a fast release          — the ball is genuinely moving when the button comes up.
// Ordinary painting satisfies neither by default: no time in solid means no charge, so
// a release is just a release. That's the answer to "don't erupt every time I let go
// while painting." (An earlier design put the eruption in its own action armed at the
// solid→air crossing; it stole the stroke for its arming window and a lapsed window
// forfeited the mound, which playtested as pure annoyance.)
//
// Critically damped, so the ball never crosses the cursor — overshoot would deposit on
// the wrong side of the stroke, which reads as the build fighting your aim.
public class BlockPaintAction : ActionState
{
    // Ball lag time constant. Long enough to see the trail bend behind a fast stroke,
    // short enough that the deposit still lands where you're pointing.
    private const float SmoothTime    = 0.12f;
    // Baseline demand, in tiles/sec — what a parked cursor pours into one cell. The METER
    // is the real limiter for expensive material (stone lands ~4/sec); this caps how fast
    // cheap material can spray, and is what the painter's feel was tuned against before
    // costs existed.
    private const float TilesPerSecond = 8f;
    // Mass laid down per cell of ball travel, in tile-equivalents. Demand scales with
    // ball speed so a stroke's line density is speed-invariant — a fast flick spends
    // more per second instead of smearing mass too thin for any cell to reach the
    // sprout threshold (1.0). Above threshold so painted cells solidify with spill to
    // spare.
    private const float MassPerCell    = 6f;
    // Painted spike mass lands at this multiple of the meter it costs (Paint), so a spike
    // stroke can lay several spikes and reach a surface a few cells away. Shift+RMB
    // placement stays at the full SpikeBuildCost per spike.
    internal const float SpikeMassBoost = 4f;
    // Build reach (px) from the player center. Same number the old drag paint used,
    // carried over from Simulation.HandleBuildInput before it. A target cell that
    // borders a still-growing sprout of YOUR OWN has no reach limit (todo #5): chaining
    // off a live build front extends it as far as the stroke goes — the meter is the
    // limit. Someone else's sprout (an enemy's build, a rival's avalanche ghosts strung
    // across the map) only extends reach by ChainReachMul, as before. See InBuildReach.
    internal const float BuildReach    = 64f;
    internal const float ChainReachMul = 2f;
    // Minimum ball speed at RELEASE for the stroke to upgrade into an eruption. Measured
    // on the ball (not the raw cursor) at the moment the button comes up — after even a
    // short sustained sweep the damped ball genuinely carries this speed, unlike at the
    // solid→air crossing where it always lags near zero.
    private const float EruptReleaseSpeed = 220f;
    // Grace before a press inside terrain starts charging. A paint stroke often begins
    // with the cursor just inside the ground; sweeping out within this window demotes the
    // hold to an ordinary stroke without banking any charge first. Skipped when a banked
    // charge already locks the hold into charging (ChargeLocksPaint).
    internal const float ChargeDelay = 0.1f;

    public override int ActivePriority  => 10;
    public override int PassivePriority => 10;
    // Freely interruptible hold — entrants fire over it as if from neutral (an
    // attack can always cancel a build), reading the countdown straight through.
    public override bool NeutralForEntry => true;

    // Unbounded hold → no meaningful progress fraction, so the clip must loop.
    public override float AnimationProgress(in ActionVars vars) => -1f;

    // Lead sculpting hand tracks the RMB cursor within the character's facing hemisphere. Render-only.
    public override bool TryAnimationAim(in ActionVars vars, out Vector2 dir)
    {
        if (vars.AttackDir.LengthSquared() <= 1e-6f) { dir = default; return false; }
        dir = ClampAimToFacing(vars.AttackDir, vars.Facing);
        return true;
    }

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        // Plain RMB, no press-edge requirement: this is the resting state of a held right
        // button, so it also resumes after an attack interrupted a stroke.
        if (!ctx.Input.RightClick || ctx.Input.Shift) return false;
        // On the seed bar plain RMB plants (BlockPlaceAction's seed mode): no paint stroke,
        // no eruption charge.
        if (ctx.SeedBarActive) return false;
        // With spikes selected plain RMB still lands here, in SPIKE MODE (see below): the
        // same gesture, with spikes for mass and a crystal wave for the eruption.
        return ctx.Combat?.HitstunActive != true;
    }

    // Alive while RMB is held. Deliberately not gated on Shift: tapping Shift midway
    // through a stroke shouldn't tear the ball away. Toggling spikes mid-hold does end
    // it (the mode was latched at the press); the still-held button re-enters fresh in
    // the other mode.
    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => ctx.Input.RightClick && ctx.SpikesSelected == vars.SpikeMode && !ctx.SeedBarActive;

    // ── Spike mode (todo.txt #7) ───────────────────────────────────────────────────
    //
    // Spike is a material (picker key 5, TileType.Spike), so a stroke with it selected
    // is ordinary painting: the ball deposits spike mass into TileMassField, which seeks
    // a surface and lays spike tiles on any solid face (ChunkMap.TryRequestSpike) —
    // skimming near a floor or wall spikes it, and holding longer spreads more. The one
    // remaining substitution is the release: a charged fast release out of the ground
    // launches a crystal MassBall (the crystal wave, World/CrystalWave.cs) instead of a
    // build one. The press rule is the painter's — cursor in solid at the press means
    // charge, open air means stroke. An earlier cut (2026-10 → 2026-11-06) told a spike
    // tap from a charge by whether the cursor stayed on the press CELL for 0.15 s; a 2 px
    // hand drift across an 11 px cell edge turned a charge into a stroke that could never
    // charge. SpikeMode is latched at the press so toggling the material ends the hold.

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState = 0f;
        vars.BallPos     = ctx.Input.MouseWorldPosition;   // seeded under the cursor
        vars.BallVel     = Vector2.Zero;
        vars.SpikeMode   = ctx.SpikesSelected;
        vars.SpikeWaveId = EntityId.None;
        BlockEruptionHelpers.UpdateBuildAim(ctx, ab, ref vars);
        // The mode is decided HERE and does not get re-derived per frame: cursor buried at
        // the press means this hold is a charge, open air means it's a paint stroke —
        // UNLESS there's already a charge banked, in which case the hold is a charge
        // wherever the cursor is. Painting draws from EruptMove once the working pool is
        // dry, so a press in open air with a live charge used to spend it by accident.
        vars.ChargeGesture = BlockEruptionHelpers.IsCursorInSolid(ctx)
                          || ab.Meters.ChargeLocksPaint;

        // Second click of a double-click, on a block, with a full meter banked: spend the
        // whole charge to mark that block instead. Rides this action's Enter rather than
        // living in an ActionState of its own because it is instantaneous — no duration to
        // animate, no slot to hold — and the hold it arrives on is already this action's.
        // A charged block still starts a charging hold from here, so a player who keeps
        // the button down after the second click begins refilling immediately.
        BlockEruptionHelpers.TryChargeBlock(ctx, ab);
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        BlockEruptionHelpers.UpdateBuildAim(ctx, ab, ref vars);
        var ballFrom = vars.BallPos;
        SmoothPen.CriticallyDampedStep(ref vars.BallPos, ref vars.BallVel,
                                       ctx.Input.MouseWorldPosition, SmoothTime, ctx.Dt);

        if (!vars.ChargeGesture)
        {
            Paint(ctx, ab, ref vars, ballFrom, vars.BallPos, vars.BallVel.Length());
            return;
        }

        bool locked = ab.Meters.ChargeLocksPaint;
        if (BlockEruptionHelpers.IsCursorInSolid(ctx) || locked)
        {
            // Charging: BuildMeters converts reservoir into eruption charge this frame.
            // Out in open air too, once there's a charge worth protecting — the meter
            // keeps filling instead of the hold demoting into a stroke that spends it.
            // Inside the ChargeDelay grace nothing is banked yet, so leaving the ground
            // still falls through to the demotion below.
            if (locked || vars.TimeInState >= ChargeDelay - 1e-4f)
                ab.Meters.ChargingRequested = true;
        }
        else
        {
            // The cursor left the ground with nothing banked: the same hold simply becomes
            // a paint stroke, keeping the ball it already has. Whether this stroke ends as
            // an eruption is decided at RELEASE (see Exit), not here — so nothing is
            // forfeited by sweeping around first. The demotion is deliberately one-way; a
            // per-frame mode test would flip back to charging the instant the first
            // painted tile under the cursor finalizes.
            vars.ChargeGesture = false;
        }
    }

    // A natural release (RMB up) upgrades a charged, fast-moving stroke into the
    // eruption: the live paint ball detaches as a free-flying MassBall carrying the
    // banked charge. A preempt (attack stealing the slot) leaves RMB held and skips the
    // upgrade — the stroke resumes via CheckPreConditions and the charge stays banked.
    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        if (ctx.Input.RightClick) return;
        // Released while still buried mid-charge: bank the charge for a later stroke
        // (it decays in BuildMeters) rather than erupting from inside the ground.
        //
        // Tested on the CURSOR rather than vars.ChargeGesture, which used to be the same
        // question: a charged hold no longer demotes on leaving the ground (see Update),
        // so ChargeGesture now stays true through exactly the airborne release that ought
        // to erupt. The cursor is what the check always meant — "am I still in the wall?"
        if (BlockEruptionHelpers.IsCursorInSolid(ctx)) return;
        if (!ab.Meters.CanFireEruption) return;
        if (vars.BallVel.Length() < EruptReleaseSpeed) return;
        if (ctx.Spawner == null) return;

        // The lagging paint ball often trails inside the solid ground the player charged in
        // even after the cursor has already emerged into open air. Snap the launch point to
        // the first open cell along BallPos -> Cursor so the MassBall never spawns trapped
        // underground burning mass into solid rock.
        var launchPos = BlockEruptionHelpers.EmergeFromSolid(ctx.Chunks, vars.BallPos, ctx.Input.MouseWorldPosition);

        if (vars.SpikeMode)
        {
            // The crystal wave: the same release, a crystal ball. Priced in meter units
            // (CrystalWave.UnitsPerCrystal), not by material, and charged blocks are not
            // recruited — the wave is a sweep, not a mound.
            if (!ab.Meters.CrystalWaveReady) return;
            float crystals = ab.Meters.ConsumeCrystalMass();
            if (crystals <= 0f) return;
            ctx.Spawner.SpawnEntity(new MassBall(
                launchPos, vars.BallVel, crystals, ctx.ActiveBlockType, ctx.Faction, crystal: true) { Team = ctx.Team });
            return;
        }

        // Charged blocks around the launch site cash themselves into this eruption. Done
        // only once every other gate has passed, so a release that doesn't erupt never
        // silently discharges the wall the player was saving.
        int   recruited = BlockEruptionHelpers.RecruitChargedBlocks(ctx.Chunks, launchPos);
        float mass = ab.Meters.ConsumeEruptionMass(ctx.ActiveBlockType,
                                                   recruited * BuildMeters.EruptMax);
        if (mass <= 0f) return;
        ctx.Spawner.SpawnEntity(new MassBall(
            launchPos, vars.BallVel, mass, ctx.ActiveBlockType, ctx.Faction) { Team = ctx.Team });
    }

    // Deposits along the ball's path this frame, `from` → `to`: every cell it crossed
    // (BlockEruptionHelpers.CellWalk), not just the one it ended in. A fast ball moves
    // several cells per frame; depositing only at the endpoint left the cells between
    // with no mass, so the next deposit had no sprout to chain support or reach off and
    // the stroke died mid-arc. The start cell was last frame's endpoint and already got
    // its share, so it is skipped unless the ball never left it.
    private static void Paint(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars, Vector2 from, Vector2 to, float ballSpeed)
    {
        // Ask for the demand rate, get back what the meters could actually fund, and emit
        // exactly that. Paying at emission (rather than on commit) means mass that flows
        // into unsupported air and dies is still charged for — which is visible to the
        // player, since nothing appears. The frame's demand is split evenly over the
        // cells crossed, so the walk changes WHERE mass lands, never how much is spent.
        float rate = MathF.Max(TilesPerSecond, MassPerCell * ballSpeed / Chunk.TileSize);
        float want = rate * ctx.Dt;

        var walk  = new BlockEruptionHelpers.CellWalk(from, to);
        int cells = walk.Count == 1 ? 1 : walk.Count - 1;
        float wantPerCell = want / cells;
        bool skipFirst = walk.Count > 1;
        while (walk.Next(out int gtx, out int gty))
        {
            if (skipFirst) { skipFirst = false; continue; }
            var cell = BlockEruptionHelpers.CellCenter(gtx, gty);

            // Reach is measured to the ball's cell, not the cursor — the ball is what's
            // actually depositing, so a stroke flicked out of range stops where it lags to.
            if (!InBuildReach(ctx, gtx, gty, cell)) continue;

            float paid = ab.Meters.SpendForTiles(wantPerCell, ctx.ActiveBlockType);
            if (paid <= 0f) return;

            // Spike mode uses the exact same crystal-wave pipeline as spike avalanche: mass
            // commits into CrystalWaveField (chaining through air just like normal block
            // painting), rippling out as a wave of spike crystals that then fade and leave
            // rooting ground thorns on every terrain-adjacent cell.
            bool isSpike = ctx.ActiveBlockType == TileType.Spike;
            EntityId wave = EntityId.None;
            if (isSpike)
            {
                if (vars.SpikeWaveId.IsNone)
                    vars.SpikeWaveId = ctx.Chunks.Crystals.AllocManualWave();
                wave = vars.SpikeWaveId;
                ctx.Chunks.Crystals.TouchWave(wave, new CrystalWaveField.Side(ctx.Faction, ctx.Team), ctx.Chunks.TerrainFrame);
            }
            float mass = isSpike ? paid * SpikeMassBoost : paid;
            ctx.Chunks.Mass.Deposit(ctx.Chunks, gtx, gty, mass, ctx.ActiveBlockType,
                                    wave: wave, owner: BlockOwnership.OwnerFor(ctx.Faction), team: ctx.Team);
        }
    }

    // The build-reach rule shared by painting and placement (see BuildReach).
    internal static bool InBuildReach(EnvironmentContext ctx, int gtx, int gty, Vector2 cell)
    {
        byte me = BlockOwnership.OwnerFor(ctx.Faction);
        if (me != BlockOwnership.None && HasSproutNeighbour(ctx.Chunks, gtx, gty, me)) return true;
        if (HasOwnCrystalNeighbour(ctx.Chunks, gtx, gty, ctx.Faction, ctx.Team)) return true;
        float reach = HasSproutNeighbour(ctx.Chunks, gtx, gty) ? BuildReach * ChainReachMul : BuildReach;
        return Vector2.DistanceSquared(ctx.Body.Position, cell) <= reach * reach;
    }

    // Any 4-neighbour pending or live crystal belonging to this player's side — lets a
    // manual spike stroke chain out past BuildReach identically to HasSproutNeighbour.
    private static bool HasOwnCrystalNeighbour(ChunkMap chunks, int gtx, int gty, Faction faction, int team)
    {
        if (chunks.Crystals.Count == 0) return false;
        int now = chunks.TerrainFrame;
        return IsOwnLiveCrystal(chunks, gtx,     gty + 1, faction, team, now)
            || IsOwnLiveCrystal(chunks, gtx - 1, gty,     faction, team, now)
            || IsOwnLiveCrystal(chunks, gtx + 1, gty,     faction, team, now)
            || IsOwnLiveCrystal(chunks, gtx,     gty - 1, faction, team, now);
    }

    private static bool IsOwnLiveCrystal(ChunkMap chunks, int gtx, int gty, Faction faction, int team, int now)
        => chunks.Crystals.TryGet(gtx, gty, out var c)
        && !c.Broken
        && (c.Pending || c.PhaseAt(now) != CrystalPhase.Gone)
        && c.Side.Faction == faction
        && c.Side.Team == team;

    // Any 4-neighbour sprout node owned by `owner`.
    private static bool HasSproutNeighbour(ChunkMap chunks, int gtx, int gty, byte owner)
    {
        TileSproutNode n;
        return (chunks.Graph.TryGet(gtx,     gty + 1, out n) && n.Owner == owner)
            || (chunks.Graph.TryGet(gtx - 1, gty,     out n) && n.Owner == owner)
            || (chunks.Graph.TryGet(gtx + 1, gty,     out n) && n.Owner == owner)
            || (chunks.Graph.TryGet(gtx,     gty - 1, out n) && n.Owner == owner);
    }

    internal static bool HasSproutNeighbour(ChunkMap chunks, int gtx, int gty) =>
        chunks.Graph.TryGet(gtx,     gty + 1, out _) ||
        chunks.Graph.TryGet(gtx - 1, gty,     out _) ||
        chunks.Graph.TryGet(gtx + 1, gty,     out _) ||
        chunks.Graph.TryGet(gtx,     gty - 1, out _);

    // Ordinary building stays nimble — no stance penalty. The heavy stance belongs to the
    // charge, which is the committed half of the gesture.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        m.MaxWalkSpeed *= 0.85f;
        m.MaxAirSpeed  *= 0.85f;
    }

    // §6 palette swatches for the world-space build brush (Plans/GAMEPLAY_VISUAL_POLISH.md §6C.2).
    private static readonly Color BrushInk       = new(0x38, 0x2C, 0x24);  // Warm ink backing
    private static readonly Color BrushLinen     = new(0xE5, 0xD6, 0xAE);  // Linen highlight
    private static readonly Color BrushHoney     = new(0xD9, 0x9E, 0x39);  // Honey stored/paint accent
    private static readonly Color BrushHoneyDim  = new(168, 132, 76);      // Pre-threshold charge accent
    private static readonly Color BrushSpike     = new(186, 224, 242);     // Cool thorn/crystal-mode accent
    private static readonly Color BrushSpikeDim  = new(134, 166, 186);     // Pre-threshold spike charge accent

    private const float BrushCornerInset  = 0.5f;
    private const float BrushCornerArm    = 2.4f;
    private const float BrushRingRadius   = 2.4f;
    private const float BrushChargeRadius = 2.1f;
    private const float BrushArmedRadius  = 2.9f;
    private const float BrushInkThickness = 1.6f;
    private const int   BrushRingSegments = 12;

    // Hold duration inside terrain at which BuildMeters.EruptMove crosses EruptMinToFire.
    internal const float EruptThresholdSeconds =
        ChargeDelay + BuildMeters.ChargeRampSeconds * (BuildMeters.EruptMinToFire / BuildMeters.EruptMax);

    internal static (int gtx, int gty) TargetCell(Vector2 ballPos)
        => ((int)MathF.Floor(ballPos.X / Chunk.TileSize),
            (int)MathF.Floor(ballPos.Y / Chunk.TileSize));

    internal static bool IsChargePastThreshold(in ActionVars vars)
        => vars.ChargeGesture && vars.TimeInState >= EruptThresholdSeconds;

    // Emit four short open L-brackets hugging the discrete tile cell's corners so the
    // affected tile reads cleanly without obscuring the material inside it.
    private static void EmitOpenCellCorners(TelegraphList t, int gtx, int gty,
                                            Color color, float thickness)
    {
        float left   = gtx * Chunk.TileSize + BrushCornerInset;
        float top    = gty * Chunk.TileSize + BrushCornerInset;
        float right  = (gtx + 1) * Chunk.TileSize - BrushCornerInset;
        float bottom = (gty + 1) * Chunk.TileSize - BrushCornerInset;
        float ext    = thickness * 0.5f;   // miter corner overlap so both arms meet cleanly

        // Top-left
        t.Line(new Vector2(left - ext, top), new Vector2(left + BrushCornerArm, top), color, thickness);
        t.Line(new Vector2(left, top - ext), new Vector2(left, top + BrushCornerArm), color, thickness);
        // Top-right
        t.Line(new Vector2(right + ext, top), new Vector2(right - BrushCornerArm, top), color, thickness);
        t.Line(new Vector2(right, top - ext), new Vector2(right, top + BrushCornerArm), color, thickness);
        // Bottom-left
        t.Line(new Vector2(left - ext, bottom), new Vector2(left + BrushCornerArm, bottom), color, thickness);
        t.Line(new Vector2(left, bottom + ext), new Vector2(left, bottom - BrushCornerArm), color, thickness);
        // Bottom-right
        t.Line(new Vector2(right + ext, bottom), new Vector2(right - BrushCornerArm, bottom), color, thickness);
        t.Line(new Vector2(right, bottom + ext), new Vector2(right, bottom - BrushCornerArm), color, thickness);
    }

    // Four tiny outward cardinal ticks around the hollow brush ring — distinguishes spike
    // mode and release-armed eruption holds even in grayscale without filling the center.
    private static void EmitCardinalTicks(TelegraphList t, Vector2 center, float innerR, float outerR,
                                          Color color, float thickness)
    {
        t.Line(new Vector2(center.X, center.Y - innerR), new Vector2(center.X, center.Y - outerR), color, thickness);
        t.Line(new Vector2(center.X, center.Y + innerR), new Vector2(center.X, center.Y + outerR), color, thickness);
        t.Line(new Vector2(center.X - innerR, center.Y), new Vector2(center.X - outerR, center.Y), color, thickness);
        t.Line(new Vector2(center.X + innerR, center.Y), new Vector2(center.X + outerR, center.Y), color, thickness);
    }

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        bool spike       = vars.SpikeMode;
        bool charging    = vars.ChargeGesture;
        bool armed       = IsChargePastThreshold(in vars);
        bool fastRelease = armed && vars.BallVel.LengthSquared() >= EruptReleaseSpeed * EruptReleaseSpeed;

        Color inkBack = BrushInk * 0.88f;
        Color cornerAccent = spike
            ? (charging && !armed ? BrushSpikeDim : BrushSpike)
            : (armed ? BrushHoney : BrushLinen);
        Color ringAccent = spike
            ? (fastRelease ? Color.Lerp(BrushSpike, Color.White, 0.65f)
               : charging && !armed ? BrushSpikeDim : BrushSpike)
            : (fastRelease ? Color.Lerp(BrushHoney, Color.White, 0.72f)
               : armed ? Color.Lerp(BrushHoney, BrushLinen, 0.55f)
               : charging ? BrushHoneyDim : BrushHoney);

        // 1. Open tile-aligned corner brackets around the discrete cell beneath the lagging
        //    brush so players see which tile will change without covering its material.
        var (gtx, gty) = TargetCell(vars.BallPos);
        EmitOpenCellCorners(t, gtx, gty, inkBack, BrushInkThickness);
        EmitOpenCellCorners(t, gtx, gty, cornerAccent, 1.0f);

        // 2. Small hollow ring at vars.BallPos (continuously smoothed — never snapped to the
        //    raw pointer), backed in warm ink so it reads across both dark bark and bright sky.
        float radius = armed ? BrushArmedRadius : (charging ? BrushChargeRadius : BrushRingRadius);
        t.Ring(vars.BallPos, radius, inkBack, BrushRingSegments, BrushInkThickness);
        t.Ring(vars.BallPos, radius, ringAccent, BrushRingSegments, 1.0f);

        // Short outward cardinal barbs mark spike/thorn mode and release-armed eruption holds.
        if (spike || armed)
        {
            float tickOut = radius + (fastRelease ? 1.5f : 1.1f);
            EmitCardinalTicks(t, vars.BallPos, radius + 0.25f, tickOut, inkBack, BrushInkThickness);
            EmitCardinalTicks(t, vars.BallPos, radius + 0.25f, tickOut,
                              fastRelease ? Color.White : ringAccent, 1.0f);
        }
    }
}

// ---------- Block Place — Shift+RMB, one deliberate block at a time --------------

// The precise counterpart to the painter: no ball, no cascade, no partial mass. One tile
// per cell, paid for in full, placed the moment the cursor enters a new cell. Use it to
// finish an edge the mound rounded off, or to spend the reservoir carefully instead of
// spraying it.
//
// Deliberately bypasses TileMassField entirely. Accumulating fractional mass is what
// gives the painter its organic shape; for single placement that same behaviour would be
// a bug (a tile that appears one frame after you clicked, one cell off where you aimed).
public class BlockPlaceAction : ActionState
{
    public override int ActivePriority  => 10;
    public override int PassivePriority => 10;
    // Same as BlockPaintAction: an interruptible hold, transparent to entrants.
    public override bool NeutralForEntry => true;

    public override float AnimationProgress(in ActionVars vars)
        => vars.SeedMode && vars.SeedArmed && vars.SeedStarted
            ? Math.Clamp(vars.SeedChannelFrames / (float)Math.Max(1, PlantTuning.SeedChannelFrames), 0f, 1f)
            : -1f;

    public override string AnimationVariant(in ActionVars vars)
        => vars.SeedMode && vars.SeedArmed && vars.SeedStarted ? "Seed" : null;

    // Lead placing hand tracks the RMB cursor during Shift+RMB block placement; seed channeling
    // keeps its own crouched planting pose untouched. Render-only.
    public override bool TryAnimationAim(in ActionVars vars, out Vector2 dir)
    {
        if (vars.SeedMode || vars.AttackDir.LengthSquared() <= 1e-6f) { dir = default; return false; }
        dir = ClampAimToFacing(vars.AttackDir, vars.Facing);
        return true;
    }

    // Shift+RMB places one block per cell — spikes included: Spike is just the selected
    // material, placed as a spike tile on an empty cell touching solid on any face.
    // On the seed bar plain RMB lands here too (seed mode): planting is a CROUCHED CHANNEL.
    // An RMB press on the ground latches the cursor cell if it is legal from a crouch
    // (SeedPlanting.LegalFromCrouch); the same answer makes PlayerCharacter request the
    // crouch itself (EnvironmentContext.SeedCrouch), so one right-click crouches. The channel
    // starts on the first crouched frame of the hold and plants + pays after
    // PlantTuning.SeedChannelFrames crouched frames, once per hold. Anything that ends the
    // crouch (standing, jumping, falling, dashing), a hit / stun / grab, releasing, swapping
    // bars, or the site turning illegal (re-asked every frame — that covers crouch-walking
    // out of reach) cancels it with nothing planted and nothing spent.
    private static bool Held(EnvironmentContext ctx)
        => ctx.Input.RightClick && (ctx.Input.Shift || ctx.SeedBarActive);

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!Held(ctx)) return false;
        return ctx.Combat?.HitstunActive != true;
    }

    // Swapping bars mid-hold ends it (the mode was latched at the press).
    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => Held(ctx) && ctx.SeedBarActive == vars.SeedMode;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState = 0f;
        // Sentinel so the press frame itself places: no cell has been placed yet.
        vars.OriginCell        = new Vector2(float.NaN, float.NaN);
        vars.PrevCursor        = ctx.Input.MouseWorldPosition;   // the stroke starts here
        vars.SeedMode          = ctx.SeedBarActive;
        vars.SeedArmed         = false;
        vars.SeedStarted       = false;
        vars.SeedChannelFrames = 0;
        vars.SpikeWaveId       = EntityId.None;
        if (!vars.SeedMode)
        {
            BlockEruptionHelpers.UpdateBuildAim(ctx, ab, ref vars);
            return;
        }
        vars.AttackDir = default;

        // Seed mode: ONE channel per RMB press. Only a hold that starts on the press edge,
        // on the ground (standing or crouched), on a cell legal from a crouch arms one; a
        // hold resumed after an attack preempted it, or pressed in the air, plants nothing.
        bool pressEdge = ctx.Controller == null || !ctx.Controller.GetPrevious(1).RightClick;
        if (!pressEdge || !OnFeet(ctx)) return;
        var (gtx, gty) = BlockEruptionHelpers.CursorCell(ctx);
        vars.OriginCell = new Vector2(gtx, gty);              // the channel's target cell
        if (!SeedSiteLegal(ctx, ab, in vars)) return;
        vars.SeedArmed  = true;
    }

    // Actions may read movement: the crouch is the movement FSM's CrouchedState.
    internal static bool Crouched(EnvironmentContext ctx) => ctx.CurrentMovement is CrouchedState;
    private static bool OnFeet(EnvironmentContext ctx) => ctx.CurrentMovement is StandingState or CrouchedState;

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        if (vars.SeedMode) { UpdateSeedChannel(ctx, ab, ref vars); return; }
        BlockEruptionHelpers.UpdateBuildAim(ctx, ab, ref vars);

        // Every cell the cursor crossed since last frame, in order (CellWalk), so a fast
        // drag lays the same unbroken line a slow one does. Each placement needs a solid
        // or sprouting face-neighbour (TryRequestTile) and, past BuildReach, a live sprout
        // of ours beside it (InBuildReach) — sampling only the endpoint skipped cells and
        // cut corners, and the first skipped cell ended the line. The start cell was last
        // frame's endpoint, so it is only (re)tried while the cursor stays in it.
        var cursor = ctx.Input.MouseWorldPosition;
        var walk   = new BlockEruptionHelpers.CellWalk(vars.PrevCursor, cursor);
        bool skipFirst = walk.Count > 1;
        vars.PrevCursor = cursor;
        while (walk.Next(out int gtx, out int gty))
        {
            if (skipFirst) { skipFirst = false; continue; }
            var cell = BlockEruptionHelpers.CellCenter(gtx, gty);
            // One placement per cell entered, so holding the button and dragging lays a
            // single-tile line rather than re-requesting the same cell every frame.
            if (cell == vars.OriginCell) continue;

            if (!BlockPaintAction.InBuildReach(ctx, gtx, gty, cell)) continue;

            if (!ab.Meters.CanAfford(ctx.ActiveBlockType)) return;
            bool isSpike = ctx.ActiveBlockType == TileType.Spike;
            bool placed;
            if (isSpike)
            {
                if (vars.SpikeWaveId.IsNone)
                    vars.SpikeWaveId = ctx.Chunks.Crystals.AllocManualWave();
                ctx.Chunks.Crystals.TouchWave(vars.SpikeWaveId, new CrystalWaveField.Side(ctx.Faction, ctx.Team), ctx.Chunks.TerrainFrame);
                placed = ctx.Chunks.TryRequestCrystal(gtx, gty, vars.SpikeWaveId);
            }
            else
            {
                placed = ctx.Chunks.TryRequestTile(gtx, gty, ctx.ActiveBlockType,
                                                   owner: BlockOwnership.OwnerFor(ctx.Faction),
                                                   source: SproutSource.Place) != null;
            }
            if (!placed) continue;

            // Charge only for a placement that actually took.
            ab.Meters.SpendForTiles(1f, ctx.ActiveBlockType);
            vars.OriginCell = cell;
        }
    }

    // Leaving the action (release, bar swap, preempt) mid-channel forfeits it: nothing is
    // planted or spent before completion, so there is nothing to undo.
    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.SeedArmed = false;

    // One channel frame. Runs after this frame's movement selection, so a crouch that ended
    // this frame (stood, jumped, fell, dashed) is already visible.
    private static void UpdateSeedChannel(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        if (!vars.SeedArmed) return;
        if (Interrupted(ctx, in vars) || !SeedSiteLegal(ctx, ab, in vars))
        {
            vars.SeedArmed = false;           // cancelled: nothing planted, nothing spent
            return;
        }
        if (!vars.SeedStarted)
        {
            // Armed at the press, waiting for the crouch (the seed-crouch request usually
            // lands it the same frame). The first crouched frame starts — and counts.
            if (Crouched(ctx)) vars.SeedStarted = true;
            else { if (!OnFeet(ctx)) vars.SeedArmed = false; return; }
        }
        else if (!Crouched(ctx))
        {
            vars.SeedArmed = false;
            return;
        }
        if (++vars.SeedChannelFrames < PlantTuning.SeedChannelFrames) return;

        // Complete: plant through the one entry point, which re-asks PlantRules.Evaluate.
        vars.SeedArmed = false;
        var req = SeedRequest(ctx, in vars);
        SeedPlanting.TryPlant(in req, ab.Meters, ctx.Chunks, ctx.Spawner);
    }

    // Hit, stunned, launched or grabbed since the channel began.
    private static bool Interrupted(EnvironmentContext ctx, in ActionVars vars)
    {
        var c = ctx.Combat;
        if (c == null) return false;
        if (c.HitstunActive || c.StunActive || c.GrabbedActive || c.Helpless) return true;
        // The channel's first frame is CurrentFrame - SeedChannelFrames; any hit after it.
        return c.LastHitFrame > ctx.CurrentFrame - vars.SeedChannelFrames;
    }

    // The request this channel would plant: the latched cell, the body as crouched, and (for the
    // siege pod) the aim from the cell centre to the cursor — so the aim follows the cursor
    // while channelling and locks at completion.
    private static PlantRequest SeedRequest(EnvironmentContext ctx, in ActionVars vars)
    {
        int cx = (int)vars.OriginCell.X, cy = (int)vars.OriginCell.Y;
        return SeedPlanting.RequestFrom(ctx, ctx.SelectedSeed, cx, cy,
                                        SeedPlanting.AimFrom(cx, cy, ctx.Input.MouseWorldPosition));
    }

    private static bool SeedSiteLegal(EnvironmentContext ctx, PlayerAbilityState ab, in ActionVars vars)
    {
        if (ctx.Chunks == null || ctx.Spawner == null) return false;
        var req = SeedRequest(ctx, in vars);
        return SeedPlanting.LegalFromCrouch(in req, ctx.Chunks, ctx.Spawner.LiveEntities, ab.Meters);
    }

    // Channel progress 0..1 (render + tests); -1 when no channel is running (incl. armed
    // but not yet crouched).
    public static float SeedChannelProgress(in ActionVars vars)
        => vars.SeedMode && vars.SeedArmed && vars.SeedStarted
            ? MathHelper.Clamp(vars.SeedChannelFrames / (float)PlantTuning.SeedChannelFrames, 0f, 1f)
            : -1f;

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        // Blocks: nothing — the placed tile is the feedback. A live seed channel: a ring at
        // the target cell filling clockwise from the top over the channel, so both players can
        // read that a seed is going down (the local cursor ghost, Drawing/Plants/PlantGhost.cs,
        // adds the silhouette and the siege pod's aim, which need the terrain and cursor).
        float p = SeedChannelProgress(in vars);
        if (p < 0f) return;
        var c = BlockEruptionHelpers.CellCenter((int)vars.OriginCell.X, (int)vars.OriginCell.Y);
        float r = Chunk.TileSize * 0.95f;
        t.Ring(c, r, new Color(140, 220, 120) * 0.3f, 20, 1f);
        if (p <= 0f) return;
        float half = MathHelper.Pi * p;   // a 2π·p sweep starting straight up
        t.Arc(c, r, -MathHelper.PiOver2 + half, half, new Color(170, 255, 140) * 0.9f,
              System.Math.Max(2, (int)(24f * p)), 2f);
    }
}

// (BlockBurstAction — LMB while RMB painted over dead air conjured a plus of foam out of
// nothing — was removed 2026-11-13: a free mid-air platform on demand made air travel
// unlimited. ChunkMap.ForceSprout, its unsupported-sprout path, stays for the enemy builders.)

// ---------- Block Eruption — the primed window between flick and release ---------

// Priority arrangement:
//   BlockPaint     Active 8,  Passive 10
//   BlockPlace     Active 8,  Passive 10
// Both sit with Passive ≤ 10 so an attack (Passive 15) can always cancel out of a build
// or a charge. (BlockEruptionAction is gone — the eruption is BlockPaintAction's
// release-time upgrade, see its Exit — so there is no arming window for an attack to
// race anymore.)

internal static class BlockEruptionHelpers
{
    // Update the render-only build aim vector (body → cursor, clamped to the character's current
    // facing hemisphere without mutating ab.Facing) for BlockPaintAction and BlockPlaceAction.
    public static void UpdateBuildAim(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        int facing = ab != null && ab.Facing != 0 ? ab.Facing : 1;
        vars.Facing = facing;
        Vector2 raw = ctx.Body != null
            ? ctx.Input.MouseWorldPosition - ctx.Body.Position
            : new Vector2(facing, 0f);
        vars.AttackDir = ActionState.ClampAimToFacing(raw, facing);
    }

    // True if the cell under the cursor is currently solid on the layer the selected
    // material builds on (TileTypes.DefaultZLayer). Sprouting cells do NOT count — the
    // move is for shoving *out of* committed terrain, not for chaining off your own
    // growing sprouts. Layered: a trunk (-1) or a leaf (+1) is not "in solid" for a mid
    // material, so a dirt stroke over a tree paints mid blocks instead of charging.
    public static bool IsCursorInSolid(EnvironmentContext ctx)
    {
        var (gtx, gty) = CursorCell(ctx);
        return ctx.Chunks.GetCellState(gtx, gty, TileTypes.DefaultZLayer(ctx.ActiveBlockType)) == TileState.Solid;
    }

    // If `ballPos` is still buried in solid terrain while `cursorPos` has emerged into open
    // air, walk the segment to the first open cell so a launched MassBall emerges cleanly at
    // the surface instead of burning its mass underground.
    internal static Vector2 EmergeFromSolid(ChunkMap chunks, Vector2 ballPos, Vector2 cursorPos)
    {
        if (chunks == null) return ballPos;
        int bx = (int)MathF.Floor(ballPos.X / Chunk.TileSize);
        int by = (int)MathF.Floor(ballPos.Y / Chunk.TileSize);
        if (chunks.GetCellState(bx, by).IsOpen()) return ballPos;

        var walk = new CellWalk(ballPos, cursorPos);
        while (walk.Next(out int gx, out int gy))
        {
            if (chunks.GetCellState(gx, gy).IsOpen())
                return CellCenter(gx, gy);
        }
        return cursorPos;
    }

    public static (int gtx, int gty) CursorCell(EnvironmentContext ctx)
    {
        var p = ctx.Input.MouseWorldPosition;
        return ((int)MathF.Floor(p.X / Chunk.TileSize),
                (int)MathF.Floor(p.Y / Chunk.TileSize));
    }

    public static Vector2 CellCenter(int gtx, int gty)
        => new Vector2(
            gtx * Chunk.TileSize + Chunk.TileSize * 0.5f,
            gty * Chunk.TileSize + Chunk.TileSize * 0.5f);

    // Every cell a build stroke crossed this frame, in travel order, 4-connected — so
    // each cell after the first shares a FACE with the one before it. A stroke samples
    // its point once per frame, and a fast sweep moves several cells per frame (or cuts a
    // grid corner diagonally even when slow); both build rules a stroke chains on are
    // face rules (TryRequestTile's support and InBuildReach's live-sprout reach), so a
    // single skipped or diagonal cell orphaned everything after it and the stroke ended
    // there. Walking the segment instead of reading only its endpoint is what keeps a
    // fast sweep laying the same cells a slow one does.
    //
    // A value-type walker (no buffer, no cap): exactly |dx|+|dy| steps, picking the axis
    // whose next grid line the segment reaches first, x on a tie. The step count is
    // integral, so float drift can't stop it short of — or carry it past — the end cell.
    internal struct CellWalk
    {
        private int _x, _y, _stepX, _stepY, _leftX, _leftY;
        private float _tMaxX, _tMaxY, _tDeltaX, _tDeltaY;
        private bool _started;

        public CellWalk(Vector2 from, Vector2 to)
        {
            float s = Chunk.TileSize;
            _x = (int)MathF.Floor(from.X / s);
            _y = (int)MathF.Floor(from.Y / s);
            int ex = (int)MathF.Floor(to.X / s), ey = (int)MathF.Floor(to.Y / s);
            _stepX = Math.Sign(ex - _x);
            _stepY = Math.Sign(ey - _y);
            _leftX = Math.Abs(ex - _x);
            _leftY = Math.Abs(ey - _y);
            var d = to - from;
            _tDeltaX = d.X != 0f ? s / MathF.Abs(d.X) : float.PositiveInfinity;
            _tDeltaY = d.Y != 0f ? s / MathF.Abs(d.Y) : float.PositiveInfinity;
            float nextX = (_stepX > 0 ? _x + 1 : _x) * s;
            float nextY = (_stepY > 0 ? _y + 1 : _y) * s;
            _tMaxX = d.X != 0f ? (nextX - from.X) / d.X : float.PositiveInfinity;
            _tMaxY = d.Y != 0f ? (nextY - from.Y) / d.Y : float.PositiveInfinity;
            _started = false;
        }

        // Number of cells the walk yields (the start cell included).
        public int Count => _leftX + _leftY + 1;

        public bool Next(out int gtx, out int gty)
        {
            if (_started)
            {
                if (_leftX == 0 && _leftY == 0) { gtx = _x; gty = _y; return false; }
                bool stepX = _leftY == 0 || (_leftX > 0 && _tMaxX <= _tMaxY);
                if (stepX) { _x += _stepX; _tMaxX += _tDeltaX; _leftX--; }
                else       { _y += _stepY; _tMaxY += _tDeltaY; _leftY--; }
            }
            _started = true;
            gtx = _x; gty = _y;
            return true;
        }
    }

    // ── Block charge (double-RMB on a block, paid for with the whole meter) ──────
    //
    // The second spend for a banked avalanche charge. The first is the eruption (release
    // a fast stroke); this one is the opposite gesture in every way — stationary, aimed
    // at one cell, and all-or-nothing — so it is worth the whole meter and a gate well
    // above the eruption's.
    //
    // Detected off the Controller ring rather than a latched timer, for the same reason
    // everything else in the sim is: a rollback that rewinds the input rewinds the
    // gesture with it, and there is no half-armed double-click left stranded across a
    // reconcile. The ring is 32 frames, so the whole window has to fit inside that.

    // Max frames the first click may be held. A double-click is two CLICKS: this is what
    // rejects the far more common sequence of a long charging hold, a release, and one
    // ordinary press — which is otherwise indistinguishable from click-release-click.
    private const int DoubleClickHoldFrames = 12;   // 0.2s
    // Max release gap between the two clicks.
    private const int DoubleClickGapFrames  = 12;   // 0.2s

    // True on the exact frame RMB goes down for the second time in a double-click.
    public static bool IsRightDoubleClick(EnvironmentContext ctx)
    {
        var ctrl = ctx.Controller;
        if (ctrl == null) return false;
        if (!ctx.Input.RightClick) return false;
        if (ctrl.GetPrevious(1).RightClick) return false;      // not a press edge

        // Walk back through the gap, then through the first click's hold. Running off
        // either budget means this press isn't the second half of a double-click.
        int i = 1;
        for (; i <= DoubleClickGapFrames; i++)
            if (ctrl.GetPrevious(i).RightClick) break;
        if (i > DoubleClickGapFrames) return false;            // gap too long / no prior press

        // i is now the newest down-frame of the first click; look for where that press
        // began. Finding its rising edge inside the budget means it was a click.
        int end = i + DoubleClickHoldFrames;
        for (i++; i <= end; i++)
            if (!ctrl.GetPrevious(i).RightClick) return true;  // first click ended in time
        return false;                                          // it was a hold, not a click
    }

    // Spend the full avalanche meter to charge the solid cell under the cursor. No-op
    // (and no spend) if the gesture isn't a double-click, the cell isn't solid, the cell
    // is already charged, or the meter is short. Returns true if a block was charged.
    //
    // No reach gate, deliberately: building the charge has none either — you can bury the
    // cursor in any wall on screen and hold — so gating the spend would make the meter
    // fillable at range and spendable only up close.
    public static bool TryChargeBlock(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (ctx.Chunks == null || ab?.Meters == null) return false;
        if (!IsRightDoubleClick(ctx)) return false;

        var (gtx, gty) = CursorCell(ctx);
        if (ctx.Chunks.GetCellState(gtx, gty) != TileState.Solid) return false;
        if (ctx.Chunks.Charge.IsCharged(gtx, gty)) return false;   // don't pay twice
        if (!ab.Meters.TrySpendForBlockCharge()) return false;

        ctx.Chunks.Charge.Set(gtx, gty);
        return true;
    }

    // ── Charged-block recruitment (the eruption's side of the bargain) ───────────
    //
    // An eruption fired near charged blocks pulls their charge into itself. This is the
    // second use for a charge and the only way an eruption gets bigger than the meter:
    // each recruited block throws a WHOLE EruptMax into the pot on top of whatever was
    // banked, so a wall staged with two charges erupts three meters wide.
    //
    // The blocks DISCHARGE but are not broken. An eruption is a building verb — having
    // it eat the wall the player spent four seconds charging would fight the thing it
    // is for — and the tint going out is the feedback that the charge was spent.
    //
    // Scanned row-major over the bounding square in ascending cell order, so the count
    // (and therefore the ball's mass) is identical on both peers and across a rollback
    // replay.
    // Px, deliberately independent of tile size (4.5 tiles at the old 16px grid).
    private const float EruptRecruitRadiusPx = 72f;

    // Discharge every charged cell within the recruit radius of `at`; returns how many.
    // Callers multiply by BuildMeters.EruptMax to get the charge units contributed.
    public static int RecruitChargedBlocks(ChunkMap chunks, Vector2 at)
    {
        if (chunks == null) return 0;

        int   cx     = (int)MathF.Floor(at.X / Chunk.TileSize);
        int   cy     = (int)MathF.Floor(at.Y / Chunk.TileSize);
        int   span   = (int)MathF.Ceiling(EruptRecruitRadiusPx / Chunk.TileSize);
        float r2     = EruptRecruitRadiusPx * EruptRecruitRadiusPx;

        int taken = 0;
        for (int dy = -span; dy <= span; dy++)
        for (int dx = -span; dx <= span; dx++)
        {
            int gtx = cx + dx, gty = cy + dy;
            if (!chunks.Charge.IsCharged(gtx, gty)) continue;
            if (Vector2.DistanceSquared(CellCenter(gtx, gty), at) > r2) continue;
            chunks.Charge.Clear(gtx, gty);
            taken++;
        }
        return taken;
    }
}


// (BlockEruptionAction lived here — a 0.35 s armed window entered at the solid→air
// crossing, firing on release. Retired: it stole the stroke from the painter for its
// window and a lapsed window forfeited the mound. The eruption is now BlockPaintAction's
// release-time upgrade — banked charge + fast ball at RMB-up detaches the live paint
// ball as the MassBall.)

// (EnergyBallAction — the Shift+LMB tap projectile — was removed 2026-09-01. It was
// an early-commit move with zero startup and no identity next to the beam; the
// EnergyBallProjectile entity itself survives, fired by enemies in EnemyActions.)

// ---------- Ranged: LobbedArea (Shift + RMB charge) -----------------------------

// Roadmap §4.3 — ranged eruption. Hold Shift+RMB to charge a budget like
// BlockReadyAction does; on release, launch a LobbedAreaProjectile on a
// ballistic arc toward the cursor that detonates at landing into a mass-ball
// eruption + radial AOE.
//
// Why this collides with BlockReadyAction's RMB-anywhere charge: BlockReady
// doesn't gate on Shift. LobbedArea adds the Shift requirement, and its
// higher priority (45 passive) wins press-edge selection when Shift is held.
// Non-Shift RMB still routes to BlockReady as before. Once LobbedAreaAction
// is current, RMB-held keeps it active even if the player releases Shift —
// the gesture is committed at press-edge.
public class LobbedAreaAction : ActionState
{
    private const float MinChargeToFire = FrameData.LobbedAreaAction.Startup;
    private const float SaturationTime  = 1.8f;
    private const float DipFactor       = 0.7f;
    private const float BudgetMin       = 0f;
    private const float BudgetMax       = 50f;
    private const float RecoverySeconds = FrameData.LobbedAreaAction.EndLag;
    // Ballistic arc: vertical speed at launch lifts the ball over a tunable apex
    // height; horizontal speed is derived from cursor-distance / time-of-flight
    // so the ball lands AT the cursor under standard MovementConfig gravity.
    // We don't actually integrate gravity ourselves — PhysicsBody handles that;
    // we just pick (vx, vy) such that the parabola hits the cursor.
    // Charge-tracking pose, same shape as BlockReadyAction: holds at full once saturated.
    // (Dormant — the registration is commented out in PlayerCharacter — but kept correct so
    // re-enabling the binding doesn't reintroduce an unpaced overlay.)
    public override float AnimationProgress(in ActionVars vars) => vars.ChargeTime / SaturationTime;

    private const float LaunchApexBoost = 180f;       // upward velocity at launch (px/s)
    private const float SpawnOffset     = PlayerCharacter.Radius * 1.2f;

    public override int ActivePriority  => 40;
    public override int PassivePriority => 45;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!ctx.Input.Shift) return false;
        if (!ctx.Input.RightClick) return false;
        var prev = ctx.Controller.GetPrevious(1);
        if (prev.RightClick) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;
        if (ab.Condition.RecoveryActive)    return false;
        return true;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => ctx.Input.RightClick;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.ChargeTime    = 0f;
        vars.CursorAtPress = ctx.Input.MouseWorldPosition;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.ChargeTime += ctx.Dt;
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        // Recovery regardless — short-charge release still locks out a follow-up
        // throw for a moment so spamming low-budget lobs is throttled.
        ab.Condition.StampRecoveryForSeconds(RecoverySeconds, ctx.CurrentFrame, ctx.Dt);

        // RMB still held = forced exit (preemption) — don't fire.
        if (ctx.Input.RightClick) return;
        if (vars.ChargeTime < MinChargeToFire) return;
        if (ctx.Spawner == null) return;

        int budget = ComputeBudget(vars.ChargeTime);
        if (budget <= 0) return;

        // Capture cursor at release (player may have re-aimed during the charge).
        var target = ctx.Input.MouseWorldPosition;
        var spawnPos = ctx.Body.Position + Vector2.Normalize(target - ctx.Body.Position + new Vector2(1e-3f, 0f)) * SpawnOffset;
        var launchVel = ComputeBallisticLaunch(spawnPos, target);

        // Pick up the player's active block type for the eruption shape — same
        // material the BlockReady charge would have used.
        ctx.Spawner.SpawnEntity(new LobbedAreaProjectile(spawnPos, launchVel, budget, ctx.ActiveBlockType, ctx.HitIds.Next(), ctx.Faction) { Team = ctx.Team });
    }

    // Ballistic solve: given gravity g (from MovementConfig.Current.Gravity),
    // pick vy = -LaunchApexBoost (upward), then time-of-flight to reach the
    // target's Y under gravity, then vx = dx / t. Clamps t to a minimum so a
    // target right on top of the player doesn't divide by zero.
    private static Vector2 ComputeBallisticLaunch(Vector2 from, Vector2 to)
    {
        float g = Simulation.WorldGravityY * MovementConfig.Current.GrabClodGravityScale;
        if (g <= 0f) g = 1f;
        Vector2 d = to - from;
        // Solve d.y = vy * t + 0.5 * g * t^2  with vy = -LaunchApexBoost.
        // → 0.5 g t^2 + (-LaunchApexBoost) t - d.y = 0.
        float a = 0.5f * g;
        float b = -LaunchApexBoost;
        float c = -d.Y;
        float disc = b * b - 4f * a * c;
        float t;
        if (disc < 0f)
        {
            // Target above max apex — fall back to a fixed time.
            t = 0.8f;
        }
        else
        {
            float sqrtDisc = MathF.Sqrt(disc);
            // Both roots positive when target below apex; pick the LATER one
            // (descending arc into target). When target above launch point,
            // there's one positive root — Max picks it.
            float t1 = (-b - sqrtDisc) / (2f * a);
            float t2 = (-b + sqrtDisc) / (2f * a);
            t = MathF.Max(t1, t2);
            if (t < 0.1f) t = 0.1f;
        }
        return new Vector2(d.X / t, -LaunchApexBoost);
    }

    private static int ComputeBudget(float chargeTime)
    {
        float raw;
        if (chargeTime < SaturationTime)
            raw = MathHelper.Lerp(BudgetMin, BudgetMax, chargeTime / SaturationTime);
        else
            raw = BudgetMax * DipFactor;
        return (int)MathF.Round(raw);
    }

    // Heavy stance while charging — same shape as BlockReady's.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        m.MaxWalkSpeed *= 0.4f;
        m.WalkAccel    *= 0.5f;
        m.MaxAirSpeed  *= 0.5f;
        m.AirAccel     *= 0.6f;
        m.GravityScale *= 0.5f;
    }

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        // Charge ring at the player. Color ramps from olive → goldenrod as the
        // budget grows; past saturation it dims to indicate the budget dip.
        bool saturated = vars.ChargeTime >= SaturationTime;
        float frac = saturated ? 1f : (vars.ChargeTime / SaturationTime);
        int r = (int)(2 + 8f * frac);
        Color col = saturated
            ? new Color(160, 120, 40)
            : Color.Lerp(new Color(80, 60, 20), Color.Goldenrod, frac);
        t.Rect(body.Position, r * 2f, col * 0.55f);
    }
}
