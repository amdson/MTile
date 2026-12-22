using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The block-grab pulling point (Plans/BLOCK_THROW_PLAN.md §4.3). Spawned by
// BlockGrabAction on the Shift+LMB press; the action DRIVES it while the button is
// held (writes TargetPos/OwnerPos each frame, reads a summary back) and HANDS IT OFF
// on release with the cursor's velocity. Everything that must outlive the button — the
// peel group, the pull contest — lives here rather than in the action, so a follow-up
// action pressed right after the release can neither be eaten by the grab's priority
// lock nor kill a result the player already perceives as committed.
//
// Its Body IS the point: IgnoreTiles, weightless, no hurtbox (nobody can slash the
// cursor, and force fields act on the hurtbox set). While driven the action sets
// Body.Position outright; after hand-off Body.Velocity carries the swipe and physics
// integrates the straight line for free — no drag (§4.4), so a ball that had to chase
// from the crater detaches at the same speed as one that was already in hand.
//
// The BALL is not modelled here (§4.7): at break-out the point spawns a
// LobbedAreaProjectile in its Tracking phase — a body of its own that follows this
// point with a velocity-matching tracker — and keeps only its id (LinkedId). The ball
// owns its dissipation and the detach decision; the point dies once the ball reports
// detached (or is gone), or at GrabPointMaxSeconds after hand-off.
//
// PEEL MECHANICS (ported verbatim from BlockGrabAction; BlockPeelEnabled). Paint and
// pull are ONE phase, and the gaussian paint kernel is itself the mode switch. While
// the target sweeps over terrain it deposits "tether" onto nearby solid cells (they
// join the group, cap PeelMemberBuffer.Capacity); because the target is near the
// group, the target→group spring — force superlinear in |target − group COM| — is
// slack. Sweep AWAY and the kernel stops reaching terrain while the spring ramps: the
// pull. Each frame the spring force is divided among members by tether share; that
// share erodes both the group→block tether (at zero the block drops from the group,
// staying in the world) and the block→world glue (weight(material) × (core + outward
// solid edges)). When the force beats the group's aggregate remaining glue, every
// member is broken out at once and collapses into the ball. Pull harder than
// PeelSpringMax and the spring just holds at that force; nothing cancels the attempt.
// After hand-off the spring endpoint is the flying point and nothing paints.
//
// The group is a sparse snapshotted component (PeelGroupComp) marshalled in the
// CaptureState/RestoreState overrides; the scalars ride EntityData like any entity.
public sealed class PullPointEntity : Entity, ITelegraphSource
{
    // Reach from the owner's body center, in px — hot-reloadable via MovementConfig.
    // BlockGrabAction/GrabAction gate the press on it too.
    public static float GrabReach => MovementConfig.Current.GrabReach;
    // Harvest radius around the press site for the legacy drag-rip, in px and likewise
    // tile-size independent (1.6 tiles at the old 16px grid ⇒ the pressed cell plus its
    // immediate neighbours, ~9 blocks on open ground).
    // px scale the peel spring normalizes against (the old 16 px tile width).
    private const float SpringDistanceScale = 16f;
    private const float LegacyRipRadiusPx = 25.6f;
    // Perpendicular lift-off component (~14.5°) at which a 1-tile surface crater lip
    // ceases to count as direct push-blocking in ComputePushBlocking.
    private const float LipReliefPerpFull = 0.25f;
    // Width of the material tally, from the enum's own cardinality.
    private const int TileTypeCount = TileTypes.Count;

    public override EntityKind Kind => EntityKind.PullPoint;

    // ── Driven-phase inputs, written by the owning action every held frame ──────────
    public bool    Driven = true;
    public Vector2 TargetPos;   // kernel center / spring endpoint (the cursor, or the held rest position)
    public Vector2 OwnerPos;    // reach origin
    public Vector2 SwipeVel;    // live EMA of cursor world velocity (used by auto-throw on break-out)

    public TileType OrbType;    // material seed for the ball (press-time block type; dominant harvest after)
    public int      HarvestBlocks;  // blocks taken at break-out — >0 ⇔ this grab took something (recovery gate)
    public EntityId BallId;     // the ball spawned at break-out, EntityId.None until then
    public EntityId ThrowerId;  // entity that initiated the grab (forwarded to the spawned clod)
    public float    HandoffTime;   // seconds since the action released the point

    private PeelGroupComp _group;

    // Read-only summary for the action / tests.
    public int   PeelCount  => _group.Count;
    public float PeelStrain => _group.Strain;
    public float PeelGive   => _group.Give;     // 0..1 slide toward break-out; > 0 ⇔ the pull is winning
    public bool  HasBall    => BallId.Index > 0;
    public PeelGroupComp Group => _group;   // struct copy — for test probes

    public PullPointEntity(Vector2 pos, Faction owner, TileType blockType, EntityId throwerId = default)
        : base(new PhysicsBody(Polygon.CreateRegular(2f, 4), pos), health: 1f)
    {
        Faction          = owner;
        OrbType          = blockType;
        ThrowerId        = throwerId;
        TargetPos        = pos;
        OwnerPos         = pos;
        Body.IgnoreTiles = true;
        GravityScale     = 0f;
        Mass             = 0f;                       // immovable to knockback (never hit anyway)
        Color            = Color.Transparent;
        Sprite           = new Sprite { Visible = false };   // no polygon-outline fallback either
    }

    // Not a target: no hurtbox, so neither hits nor force fields ever find it.
    public override void PublishHurtboxes(HurtboxWorld world) { }


    // Hand-off: the action lets go. The point flies on at the cursor's velocity; any
    // ball in hand is already an entity chasing it, and any unresolved contest keeps
    // running against the flying endpoint.
    public void Release(Vector2 swipeVel)
    {
        Driven        = false;
        SwipeVel      = swipeVel;
        Body.Velocity = swipeVel;
        HandoffTime   = 0f;
    }

    // Superseded by the owner's next grab (GrabSinglePull): die now. An unresolved
    // contest simply stops (the group is dropped with the point, its blocks untouched);
    // a ball still tracking this point sees it dead next update and detaches ballistic.
    public void Cancel() => Health = 0f;

    // Legacy drag-rip (BlockPeelEnabled false): destroy every solid cell within
    // LegacyRipRadiusPx of the press site and bank the count. BreakCell (not
    // DamageCell) because a grab takes the whole block. The dominant material becomes
    // the ball's type, so a dig through mixed ground throws back whatever it was mostly
    // made of. Returns false when nothing solid was left at the site.
    public bool RipBlocks(IEntitySpawner spawner, Vector2 site)
    {
        var chunks = (spawner as IChunkProvider)?.Chunks;
        if (chunks == null) return false;
        int  cx   = (int)MathF.Floor(site.X / Chunk.TileSize);
        int  cy   = (int)MathF.Floor(site.Y / Chunk.TileSize);
        float rt  = LegacyRipRadiusPx / Chunk.TileSize;
        int  span = (int)MathF.Ceiling(rt);
        float r2  = rt * rt;

        // Fixed array indexed by TileType rather than a Dictionary: no per-frame
        // allocation on the sim path, and a fixed winner-scan order.
        Span<int> counts = stackalloc int[TileTypeCount];
        Span<(int Gtx, int Gty)> harvested = stackalloc (int, int)[64];
        int taken = 0;
        for (int dy = -span; dy <= span; dy++)
        for (int dx = -span; dx <= span; dx++)
        {
            if (dx * dx + dy * dy > r2) continue;
            int gtx = cx + dx, gty = cy + dy;
            if (chunks.GetCellState(gtx, gty) != TileState.Solid) continue;
            var type = chunks.GetCellType(gtx, gty);
            if (!TileTypes.IsGrabbable(type)) continue;   // hardened rock isn't harvestable
            if (!chunks.BreakCell(gtx, gty)) continue;
            counts[(int)type]++;
            if (taken < harvested.Length) harvested[taken] = (gtx, gty);
            taken++;
        }
        if (taken == 0) return false;
        var shape = ClodShape.Build(harvested[..Math.Min(taken, harvested.Length)]);
        SpawnBall(spawner, site, taken, DominantType(counts), shape);
        return true;
    }

    private TileType DominantType(Span<int> counts)
    {
        var best = OrbType;
        int bestN = 0;
        for (int t = 0; t < TileTypeCount; t++)
            if (counts[t] > bestN) { bestN = counts[t]; best = (TileType)t; }
        return best;
    }

    // Number of 60 Hz sim frames shown by the launch-arc streak while pulling
    // under GrabAutoThrowOnBreakout (20f = 0.33 s: clearly shows launch direction,
    // speed, and parabolic gravity drop at a glance).
    public const int ArcPreviewFrames = 20;

    // Predicted ballistic launch velocity if the peel group broke out right now under
    // GrabAutoThrowOnBreakout (using the live mouse swipe velocity).
    // The speed (not the direction) is floored at the fastest swipe seen while the
    // group was working loose: break-out now lands PeelBreakoutSeconds after the yank,
    // and a cursor that has since come to rest must not turn that yank into a dribble.
    public Vector2 ComputeAutoThrowVelocity(Vector2 origin, int blocks, TileType type, MovementConfig cfg)
        => ComputeAutoThrowVelocityForSwipe(origin, blocks, type, cfg, Driven ? SwipeVel : Body.Velocity, _group.PeakSwipe);

    // Predicted ballistic launch velocity if the player swept the mouse away from the
    // clod along the current pull angle (origin → TargetPos) at full sweep speed.
    // Used by EmitPullArcStreak so the guide arc always shows the intuitive trajectory
    // produced by actually yanking the clod out at the current aim angle.
    public Vector2 ComputeGuideArcVelocity(Vector2 origin, int blocks, TileType type, MovementConfig cfg)
    {
        var pullDir = ResolvePullDirection(origin);
        float fullSwipeSpeed = MathF.Max(1f, cfg.GrabAutoThrowSwipeMaxSpeed);
        return ComputeAutoThrowVelocityForSwipe(origin, blocks, type, cfg, pullDir * fullSwipeSpeed);
    }

    private Vector2 ResolvePullDirection(Vector2 origin)
    {
        var pullVec = TargetPos - origin;
        if (pullVec.LengthSquared() < 1e-4f) pullVec = TargetPos - OwnerPos;
        return pullVec.LengthSquared() >= 1e-4f ? Vector2.Normalize(pullVec) : new Vector2(0f, -1f);
    }

    private Vector2 ComputeAutoThrowVelocityForSwipe(Vector2 origin, int blocks, TileType type, MovementConfig cfg, Vector2 mouseVel, float speedFloor = 0f)
    {
        // Static pull line: crater COM → mouse (fallback: player → mouse, or up).
        var pullDir = ResolvePullDirection(origin);

        // Mouse velocity at break-out (live EMA / point velocity on actual breakout, or
        // a full-speed outward sweep along pullDir for the guide arc). Speed saturates
        // cleanly at 1.0 once mouse speed reaches GrabAutoThrowSwipeMaxSpeed, so reasonable
        // yanks reliably hit the full mass-scaled arc without needing extreme flicks.
        float mouseSpeed    = mouseVel.Length();
        float maxMouseSpeed = MathF.Max(1f, cfg.GrabAutoThrowSwipeMaxSpeed);
        float speedFrac     = Math.Clamp(MathF.Max(mouseSpeed, speedFloor) / maxMouseSpeed, 0f, 1f);

        var dir = pullDir;
        if (mouseSpeed > 1e-2f && cfg.GrabAutoThrowVelDirWeight > 0f)
        {
            var   mouseDir = mouseVel / mouseSpeed;
            float dirMix   = Math.Clamp(cfg.GrabAutoThrowVelDirWeight, 0f, 1f)
                           * Math.Clamp(mouseSpeed / (maxMouseSpeed * 0.4f), 0f, 1f);
            var   blended  = pullDir * (1f - dirMix) + mouseDir * dirMix;
            dir = blended.LengthSquared() >= 1e-4f
                ? Vector2.Normalize(blended)
                : (dirMix >= 0.5f ? mouseDir : pullDir);
        }
        if (cfg.GrabAutoThrowUpBias != 0f)
        {
            dir.Y -= cfg.GrabAutoThrowUpBias;
            if (dir.LengthSquared() >= 1e-4f) dir = Vector2.Normalize(dir);
        }

        float mass     = LobbedAreaProjectile.ComputeClodMass(blocks, type, cfg);
        float maxSpeed = LobbedAreaProjectile.MaxSpeedForMass(mass, cfg) * cfg.GrabAutoThrowSpeedScale;
        float minFrac  = Math.Clamp(cfg.GrabAutoThrowMinSpeedFrac, 0f, 1f);
        float speed    = maxSpeed * MathHelper.Lerp(minFrac, 1f, speedFrac);
        return dir * speed;
    }

    // The harvest becomes a ball: either launched straight toward the mouse on break-out
    // (GrabAutoThrowOnBreakout) or born at rest tracking this point for carry-and-swipe.
    private void SpawnBall(IEntitySpawner spawner, Vector2 at, int blocks, TileType type, ClodShapeMask shape = default)
    {
        OrbType       = type;
        HarvestBlocks = blocks;
        var cfg = MovementConfig.Current;
        LobbedAreaProjectile ball;
        if (cfg.GrabAutoThrowOnBreakout)
        {
            var launchVel = ComputeAutoThrowVelocity(at, blocks, type, cfg);
            ball = LobbedAreaProjectile.MakeAutoThrown(at, launchVel, blocks, type, spawner.HitIds.Next(), Faction, shape, ThrowerId);
            LobbedAreaProjectile.TellThrower(spawner, ThrowerId, ball.HitId);
        }
        else
        {
            ball = LobbedAreaProjectile.MakeTracking(at, blocks, type, spawner.HitIds.Next(), Faction, Id, shape, ThrowerId);
        }
        ball.Team = Team;      // the ball fights for whoever pulled it
        spawner.SpawnEntity(ball);
        BallId = ball.Id;
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (IsDead) return;
        var cfg = MovementConfig.Current;

        if (HasBall)
        {
            // The ball owns its life from here: it bleeds while held, chases after
            // hand-off, and detaches. This point exists only as its target.
            var ball = spawner.Resolve(BallId) as LobbedAreaProjectile;
            if (ball == null || ball.IsDead || !ball.Tracking) Health = 0f;
            return;
        }

        var chunks = (spawner as IChunkProvider)?.Chunks;

        if (!Driven)
        {
            // Released with the blocks still in the ground: the contest finishes
            // against the flying point (T5 — "drag and release in one motion"). No
            // painting; the spring endpoint is wherever the point has flown to, so the
            // force ramps as it recedes and the group either comes free — spawning the
            // same tracking ball — or doesn't. A hard cap bounds the wait.
            HandoffTime += dt;
            // A group already working loose (Give > 0) is allowed to finish: the
            // receding point only pulls harder, so that is bounded by PeelBreakoutSeconds.
            if ((HandoffTime >= cfg.GrabPointMaxSeconds && _group.Give <= 0f) || _group.Count == 0
                || !cfg.BlockPeelEnabled || chunks == null)
            {
                Health = 0f;
                return;
            }
            TargetPos = Body.Position;
            UpdatePeel(chunks, spawner, dt, paint: false);
            return;
        }

        if (!cfg.BlockPeelEnabled) return;   // legacy: the action rips
        if (chunks == null) return;
        UpdatePeel(chunks, spawner, dt, paint: true);
    }

    // One frame of the paint/pull phase. Order is fixed and load-bearing for
    // determinism: prune → paint → spring → wear → compact → break-out, with every scan
    // in ascending index / row-major cell order. `paint` is off after hand-off: the
    // flying point pulls but admits nothing.
    private void UpdatePeel(ChunkMap chunks, IEntitySpawner spawner, float dt, bool paint)
    {
        var cfg = MovementConfig.Current;

        // 1. Cells broken out from under us (another player, decay) leave the group.
        for (int i = _group.Count - 1; i >= 0; i--)
            if (chunks.GetCellState(_group.Members[i].Gtx, _group.Members[i].Gty) != TileState.Solid)
                RemoveMember(i);

        // 2. Paint: deposit tether on solid cells under the kernel.
        if (paint) PaintTether(chunks, cfg, dt);

        if (_group.Count == 0) { _group.Strain = 0f; _group.Give = 0f; _group.PeakSwipe = 0f; return; }

        // 2b. Held, the cursor pulls only from open air. While it is inside the earth it
        // is still gathering, and a spring stretched across the cells it sweeps would
        // break out the first, easy blocks of a group the player is still painting
        // further in. Slack: no force, no wear. After hand-off the flying point
        // is not the cursor, so it pulls wherever it is.
        if (paint && chunks.GetCellState((int)MathF.Floor(TargetPos.X / Chunk.TileSize),
                                         (int)MathF.Floor(TargetPos.Y / Chunk.TileSize)) == TileState.Solid)
        {
            _group.Strain = 0f;
            SettleGive(cfg, dt);
            return;
        }

        // 3. The target→group spring, superlinear in target distance from the COM.
        var com = Vector2.Zero;
        for (int i = 0; i < _group.Count; i++)
            com += CellCenter(_group.Members[i].Gtx, _group.Members[i].Gty);
        com /= _group.Count;

        var   pullVec = TargetPos - com;
        float dist    = pullVec.Length();
        var   pullDir = dist > 1e-4f ? pullVec / dist : Vector2.Zero;
        // Normalize the (physical, px) cursor->COM distance by a FIXED px length, not
        // Chunk.TileSize: PeelSpringCoeff/Power/Max are calibrated against this scale,
        // so letting it track tile size would silently stiffen the spring (~1.75x at
        // the 11 px grid, at Power 1.5) for the same real drag.
        // Capped, never snapped: a yank past the cap is simply the hardest pull there is.
        float force = MathF.Min(cfg.PeelSpringMax,
                                cfg.PeelSpringCoeff * MathF.Pow(dist / SpringDistanceScale, cfg.PeelSpringPower));
        _group.Strain = Math.Clamp(force / MathF.Max(1e-3f, cfg.PeelSpringMax), 0f, 1f);

        // 4. Divide the force among members by tether share; each share erodes that
        // member's tether AND its world glue. When pushing directly into solid blocks,
        // glue erosion is strongly damped (shoving rock into rock doesn't peel mortar).
        float tetherSum = 0f;
        for (int i = 0; i < _group.Count; i++) tetherSum += _group.Members[i].Tether;
        if (tetherSum <= 1e-6f) return;

        ComputePushBlocking(chunks, pullDir, cfg, out float blockedFrac, out float pushResistance);
        float glueWearScale = MathF.Max(0.15f, 1f - blockedFrac * blockedFrac);

        for (int i = 0; i < _group.Count; i++)
        {
            ref var m = ref _group.Members[i];
            float share = force * m.Tether / tetherSum;
            m.Tether   -= cfg.PeelTetherWear * share * dt;
            m.GlueWear += cfg.PeelGlueWear * glueWearScale * share * dt;
        }

        // 5. Members whose tether wore through drop off — the block stays in the world.
        bool removedAny = false;
        for (int i = _group.Count - 1; i >= 0; i--)
        {
            if (_group.Members[i].Tether <= 0f)
            {
                RemoveMember(i);
                removedAny = true;
            }
        }
        if (_group.Count == 0) return;
        if (removedAny)
            ComputePushBlocking(chunks, pullDir, cfg, out blockedFrac, out pushResistance);

        // 6. Aggregate remaining glue of the survivors vs the pull. Glue base is
        // recomputed live (neighbors join the group / get broken), floored so an
        // oversized group stays unliftable no matter how long it's worked. Push-into-
        // blocks resistance is added on top without erosion or ownership discount:
        // even a freshly built own block cannot be shoved straight through solid rock.
        // Also track the group's live dominant material so the pull-arc preview uses
        // the exact mass/speed the clod will launch with.
        Span<int> counts = stackalloc int[TileTypeCount];
        float glueTotal = pushResistance;
        for (int i = 0; i < _group.Count; i++)
        {
            ref var m = ref _group.Members[i];
            counts[(int)chunks.GetCellType(m.Gtx, m.Gty)]++;
            float baseGlue = BaseGlue(chunks, m.Gtx, m.Gty, cfg);
            glueTotal += OwnedResistance(chunks, m.Gtx, m.Gty)
                       * MathF.Max(baseGlue * cfg.PeelGlueFloor, baseGlue - m.GlueWear);
        }
        OrbType = DominantType(counts);

        // 7. The viscous term. Beating the glue does not free the group on the spot: it
        // starts it SLIDING, and it comes free once it has slid for PeelBreakoutSeconds
        // of winning pull. That is the floor on a throw's execution time, and it is a
        // clock rather than a distance, so no flick is fast enough to beat it. Losing
        // the contest lets the group settle back at the same rate.
        if (force < glueTotal) { SettleGive(cfg, dt); return; }

        _group.PeakSwipe = MathF.Max(_group.PeakSwipe, (Driven ? SwipeVel : Body.Velocity).Length());
        _group.Give = cfg.PeelBreakoutSeconds > 0f
            ? MathF.Min(1f, _group.Give + dt / cfg.PeelBreakoutSeconds)
            : 1f;
        if (_group.Give >= 1f)
            BreakOutGroup(chunks, spawner, com);
    }

    // The group is not being out-pulled this frame: it slides back into its bed.
    private void SettleGive(MovementConfig cfg, float dt)
    {
        _group.Give = cfg.PeelBreakoutSeconds > 0f
            ? MathF.Max(0f, _group.Give - dt / cfg.PeelBreakoutSeconds)
            : 0f;
        if (_group.Give <= 0f) _group.PeakSwipe = 0f;
    }

    // Gaussian deposit around the target. Admission and accumulation share the kernel:
    // a cell is admitted when the kernel weight over it reaches PeelJoinThreshold (a
    // real pass, not a graze at the skirt), and every member under the kernel keeps
    // accumulating — "time spent over the block, weighted by a fast-die-off kernel".
    // Cells beyond GrabReach of the owner never join (same arm's-reach rule as the
    // press gate), and a full buffer admits nobody: paint deliberately.
    private void PaintTether(ChunkMap chunks, MovementConfig cfg, float dt)
    {
        var   cursor = TargetPos;
        float sigma  = MathF.Max(1f, cfg.PeelKernelSigma);
        float extent = 2.5f * sigma;
        float inv2s2 = 1f / (2f * sigma * sigma);

        int cx   = (int)MathF.Floor(cursor.X / Chunk.TileSize);
        int cy   = (int)MathF.Floor(cursor.Y / Chunk.TileSize);
        int span = (int)MathF.Ceiling(extent / Chunk.TileSize);

        for (int dy = -span; dy <= span; dy++)
        for (int dx = -span; dx <= span; dx++)
        {
            int gtx = cx + dx, gty = cy + dy;
            if (chunks.GetCellState(gtx, gty) != TileState.Solid) continue;
            // Hardened rock takes no tether at all, so it can neither join the group nor
            // be dragged along inside one. Rejecting it here (rather than giving it a
            // huge glue) is what makes the kernel paint straight over a hardened seam
            // and lift only the soft material around it.
            if (!TileTypes.IsGrabbable(chunks.GetCellType(gtx, gty))) continue;

            var center = CellCenter(gtx, gty);
            float r2 = (center - cursor).LengthSquared();
            if (r2 > extent * extent) continue;
            if ((center - OwnerPos).LengthSquared() > GrabReach * GrabReach) continue;

            float weight = MathF.Exp(-r2 * inv2s2);
            int idx = FindMember(gtx, gty);
            if (idx < 0)
            {
                if (weight < cfg.PeelJoinThreshold) continue;        // skirt graze — no admission
                if (_group.Count >= PeelMemberBuffer.Capacity) continue;
                idx = _group.Count++;
                _group.Members[idx] = new PeelMember { Gtx = gtx, Gty = gty };
            }
            _group.Members[idx].Tether += cfg.PeelTetherRate * weight * dt;
        }
    }

    // Block→world attachment: weight(material) × (core + Σ outward edges), where an
    // outward edge is a solid neighbor OUTSIDE the group — 1 for same material,
    // PeelCrossMaterialEdge for different. Edges into the group don't anchor (the
    // group moves as one), which is what makes painting a block's neighbors loosen it.
    private float BaseGlue(ChunkMap chunks, int gtx, int gty, MovementConfig cfg)
    {
        var  myType = chunks.GetCellType(gtx, gty);
        float edges = 0f;
        Span<int> nx = stackalloc int[4] { gtx, gtx + 1, gtx, gtx - 1 };
        Span<int> ny = stackalloc int[4] { gty - 1, gty, gty + 1, gty };
        for (int k = 0; k < 4; k++)
        {
            if (chunks.GetCellState(nx[k], ny[k]) != TileState.Solid) continue;
            if (FindMember(nx[k], ny[k]) >= 0) continue;
            edges += chunks.GetCellType(nx[k], ny[k]) == myType ? 1f : cfg.PeelCrossMaterialEdge;
        }
        return cfg.PeelWeight(myType) * (cfg.PeelGlueCore + edges);
    }

    // Directional pushing-into-blocks resistance: projects the group's external leading
    // cross-section along `pullDir`. `blockedFrac` is the fraction of that leading front
    // obstructed by solid non-member tiles (0 = pulling into open air, 1 = 100% pushed
    // directly into solid rock). A 1-tile crater rim on an exposed surface being lifted
    // away from (both the cell and the adjacent rim tile are open in the perpendicular
    // pull direction) is smoothly relieved so shallow surface peels break away cleanly.
    private void ComputePushBlocking(ChunkMap chunks, Vector2 pullDir, MovementConfig cfg,
                                     out float blockedFrac, out float pushResistance)
    {
        blockedFrac    = 0f;
        pushResistance = 0f;
        if (pullDir.LengthSquared() < 1e-6f || _group.Count == 0) return;

        Span<int> dx = stackalloc int[4] { 0, 1, 0, -1 };
        Span<int> dy = stackalloc int[4] { -1, 0, 1, 0 };

        float frontTotal      = 0f;
        float frontBlocked    = 0f;
        float weightedBlocked = 0f;

        for (int i = 0; i < _group.Count; i++)
        {
            int gtx = _group.Members[i].Gtx;
            int gty = _group.Members[i].Gty;

            for (int k = 0; k < 4; k++)
            {
                float into = dx[k] * pullDir.X + dy[k] * pullDir.Y;
                if (into <= 0f) continue;

                int nx = gtx + dx[k], ny = gty + dy[k];
                if (FindMember(nx, ny) >= 0) continue;   // internal edge moves with the group

                frontTotal += into;
                if (chunks.GetCellState(nx, ny) != TileState.Solid) continue;

                // Solid non-member tile directly ahead in the pull direction. Relieve a
                // 1-tile surface crater rim when actively lifting out toward open air.
                float blockFactor = 1f;
                int px = 0, py = 0;
                float perpDot = 0f;
                if (dx[k] != 0)
                {
                    perpDot = MathF.Abs(pullDir.Y);
                    if (perpDot > 1e-4f) py = pullDir.Y < 0f ? -1 : 1;
                }
                else
                {
                    perpDot = MathF.Abs(pullDir.X);
                    if (perpDot > 1e-4f) px = pullDir.X < 0f ? -1 : 1;
                }

                if (perpDot > 0.05f)
                {
                    bool selfSideClear = chunks.GetCellState(gtx + px, gty + py) != TileState.Solid
                                      || FindMember(gtx + px, gty + py) >= 0;
                    bool neighborSideClear = chunks.GetCellState(nx + px, ny + py) != TileState.Solid
                                          || FindMember(nx + px, ny + py) >= 0;
                    if (selfSideClear && neighborSideClear)
                    {
                        float relief = Math.Clamp(perpDot / LipReliefPerpFull, 0f, 1f);
                        blockFactor = 1f - relief;
                    }
                }

                if (blockFactor <= 0f) continue;
                float blocked = into * blockFactor;
                frontBlocked    += blocked;
                weightedBlocked += blocked * cfg.PeelWeight(chunks.GetCellType(nx, ny));
            }
        }

        if (frontTotal <= 1e-4f || frontBlocked <= 1e-4f) return;

        blockedFrac = Math.Clamp(frontBlocked / frontTotal, 0f, 1f);
        float avgWeight = weightedBlocked / frontBlocked;
        float matFactor = MathF.Sqrt(avgWeight / MathF.Max(0.1f, cfg.PeelWeightDirt));
        float fracCurve = blockedFrac * MathF.Sqrt(blockedFrac);
        pushResistance  = cfg.PeelPushResistance * fracCurve * matFactor
                        + cfg.PeelPushPerFace    * weightedBlocked * blockedFrac;
    }

    // The pull beat the glue: every member breaks out at once and collapses into the
    // ball, born at the group's COM — count is the throw budget, dominant material the
    // ball's type.
    private void BreakOutGroup(ChunkMap chunks, IEntitySpawner spawner, Vector2 com)
    {
        Span<int> counts = stackalloc int[TileTypeCount];
        Span<(int Gtx, int Gty)> harvested = stackalloc (int, int)[PeelMemberBuffer.Capacity];
        int taken = 0;
        for (int i = 0; i < _group.Count; i++)
        {
            ref var m = ref _group.Members[i];
            var type = chunks.GetCellType(m.Gtx, m.Gty);
            if (!chunks.BreakCell(m.Gtx, m.Gty)) continue;
            counts[(int)type]++;
            if (taken < harvested.Length) harvested[taken] = (m.Gtx, m.Gty);
            taken++;
        }
        _group.Count  = 0;
        _group.Strain = 0f;
        float peak = _group.PeakSwipe;      // read by SpawnBall's launch, then cleared
        _group.Give = 0f;
        if (taken == 0) { _group.PeakSwipe = 0f; return; }
        var shape = ClodShape.Build(harvested[..Math.Min(taken, harvested.Length)]);
        _group.PeakSwipe = peak;
        SpawnBall(spawner, com, taken, DominantType(counts), shape);
        _group.PeakSwipe = 0f;
    }

    // Block ownership (Plans/BLOCK_OWNERSHIP_SPIKES.md §1): a cell the grabbing player
    // built doesn't resist its owner's drag. Its glue is scaled by (1 - s), s being the
    // claim's fading strength, so a fresh own wall rips out almost at once and an old
    // one resists nearly as stone does. Enemy-owned and unowned cells return 1 — they
    // resist exactly as before. Per cell, so a mixed clod scales cell by cell.
    private float OwnedResistance(ChunkMap chunks, int gtx, int gty)
    {
        byte me = BlockOwnership.OwnerFor(Faction);
        return 1f - chunks.Ownership.StrengthFor(gtx, gty, me, chunks.TerrainFrame);
    }

    private int FindMember(int gtx, int gty)
    {
        for (int i = 0; i < _group.Count; i++)
            if (_group.Members[i].Gtx == gtx && _group.Members[i].Gty == gty) return i;
        return -1;
    }

    // Order-preserving removal (shift the tail down), so member iteration order is
    // identical before and after a rollback restore.
    private void RemoveMember(int index)
    {
        for (int i = index; i < _group.Count - 1; i++)
            _group.Members[i] = _group.Members[i + 1];
        _group.Count--;
    }

    private static Vector2 CellCenter(int gtx, int gty) => new(
        gtx * Chunk.TileSize + Chunk.TileSize * 0.5f,
        gty * Chunk.TileSize + Chunk.TileSize * 0.5f);

    // ── Snapshot ────────────────────────────────────────────────────────────────────
    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.Driven        = Driven;
        s.TargetPos     = TargetPos;
        s.OwnerPos      = OwnerPos;
        s.SwipeVel      = SwipeVel;
        s.TileType      = OrbType;
        s.HarvestBlocks = HarvestBlocks;
        s.LinkedId      = BallId;
        s.HandoffTime   = HandoffTime;
        s.ThrowerId     = ThrowerId;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        Driven        = s.Driven;
        TargetPos     = s.TargetPos;
        OwnerPos      = s.OwnerPos;
        SwipeVel      = s.SwipeVel;
        OrbType       = s.TileType;
        HarvestBlocks = s.HarvestBlocks;
        BallId        = s.LinkedId;
        HandoffTime   = s.HandoffTime;
        ThrowerId     = s.ThrowerId;
    }

    // The group rides its own sparse store. Added lazily at first capture so a point
    // that never reaches a snapshot boundary costs the World nothing.
    public override void CaptureState(World world)
    {
        base.CaptureState(world);
        if (!world.Has<PeelGroupComp>(Id)) world.Add<PeelGroupComp>(Id);
        world.Get<PeelGroupComp>(Id) = _group;
    }

    public override void RestoreState(World world)
    {
        base.RestoreState(world);
        _group = world.Has<PeelGroupComp>(Id) ? world.Get<PeelGroupComp>(Id) : default;
    }

    // ── Render ──────────────────────────────────────────────────────────────────────
    // Peel-phase feedback (BACKLOG 3.10): tethered cells darken with tether strength, shift
    // red with strain, and visibly pull/jitter toward TargetPos proportional to their force
    // share so the "sticker peel" tension reads clearly before break-out. Pure render.
    public void Telegraph(TelegraphList t)
    {
        if (IsDead || _group.Count == 0) return;
        var tint = Color.Lerp(Color.Black, Color.DarkRed, _group.Strain);

        var com = Vector2.Zero;
        float tetherSum = 0f;
        for (int i = 0; i < _group.Count; i++)
        {
            com += CellCenter(_group.Members[i].Gtx, _group.Members[i].Gty);
            tetherSum += _group.Members[i].Tether;
        }
        com /= _group.Count;
        var pullVec = TargetPos - com;
        float pullLen = pullVec.Length();
        var pullDir = pullLen > 1e-3f ? pullVec / pullLen : Vector2.Zero;
        var pullPerp = new Vector2(-pullDir.Y, pullDir.X);
        // Strain nudges the cells; Give slides them bodily out of their bed (most of a
        // tile by break-out), so the pull visibly lands on the frame it starts winning.
        float give     = _group.Give * (2f - _group.Give);          // ease-out: fast first, then hangs
        float maxShift = 2.6f * _group.Strain + 0.7f * Chunk.TileSize * give;

        for (int i = 0; i < _group.Count; i++)
        {
            var m = _group.Members[i];
            float a = MathHelper.Clamp(0.14f + 0.36f * (m.Tether / 1.5f), 0f, 0.58f);
            a = MathHelper.Lerp(a, 0.85f, give);
            float share = tetherSum > 1e-4f
                ? MathHelper.Clamp((m.Tether / tetherSum) * _group.Count, 0.35f, 1.6f)
                : 1f;
            float shift = maxShift * MathHelper.Clamp(share * 0.7f, 0f, 1.2f);
            // Subtle deterministic micro-jitter near the hardest pull.
            float jitter = 0f;
            if (_group.Strain > 0.45f)
            {
                float phase = (m.Gtx * 73 + m.Gty * 37 + (int)(_group.Strain * 60f)) * 1.7f;
                jitter = MathF.Sin(phase) * 0.9f * ((_group.Strain - 0.45f) / 0.55f);
            }
            var off = pullDir * shift + pullPerp * jitter;
            t.Box(m.Gtx * Chunk.TileSize + off.X, m.Gty * Chunk.TileSize + off.Y,
                  Chunk.TileSize, Chunk.TileSize, tint * a);
        }

        // High-contrast launch-arc streak while actively pulling: previews the next
        // ArcPreviewFrames of ballistic flight from group COM under the exact auto-throw
        // velocity & gravity so trajectory reads unmistakably over any background.
        var cfg = MovementConfig.Current;
        if (cfg.GrabAutoThrowOnBreakout && !HasBall && _group.Strain > 0.005f && pullLen > 2f)
            EmitPullArcStreak(t, com, cfg);

        // Taut pull tether from group COM to cursor while actively straining.
        if (_group.Strain > 0.05f && pullLen > 3f)
        {
            var lineCol = Color.Lerp(new Color(235, 210, 160), new Color(255, 95, 70), _group.Strain)
                        * (0.35f + 0.55f * _group.Strain);
            t.Line(com, TargetPos, lineCol, 1f + 1.5f * _group.Strain);
        }
    }

    // High-visibility multi-pass trajectory ribbon along the next ArcPreviewFrames of
    // ballistic flight: dark backing fringe -> luminous warm-gold/cream core -> spaced
    // directional trajectory beads & tip ring. Uses the exact semi-implicit Euler step
    // PhysicsWorld.StepSwept runs for terrain-transparent bodies (LobbedAreaProjectile).
    // Pure render — reads sim state only.
    private void EmitPullArcStreak(TelegraphList t, Vector2 com, MovementConfig cfg)
    {
        var   vel   = ComputeGuideArcVelocity(com, _group.Count, OrbType, cfg);
        float gravY = Simulation.WorldGravityY * cfg.GrabClodGravityScale;
        float dt    = Simulation.FixedDt;

        Span<Vector2> pts = stackalloc Vector2[ArcPreviewFrames + 1];
        var p = com;
        pts[0] = p;
        for (int i = 1; i <= ArcPreviewFrames; i++)
        {
            vel.Y += gravY * dt;
            p     += vel * dt;
            pts[i] = p;
        }

        float strainVis = MathHelper.Lerp(0.84f, 1.0f, MathHelper.Clamp(_group.Strain / 0.25f, 0f, 1f));
        var   fringeCol = new Color(18, 14, 10);
        var   coreCol   = Color.Lerp(new Color(255, 250, 212), new Color(255, 190, 75), _group.Strain);

        // Pass 1: bold dark outline/backing fringe so the arc stays crisp over bright sky,
        // sand, foam, stone, and green turf alike.
        for (int i = 0; i < ArcPreviewFrames; i++)
        {
            float u      = (i + 0.5f) / ArcPreviewFrames;
            float leadIn = MathHelper.Clamp((i + 0.5f) / 1.2f, 0.55f, 1f);
            float tail   = MathF.Pow(1f - u * u, 1.15f);
            float env    = leadIn * tail * strainVis;
            t.Line(pts[i], pts[i + 1], fringeCol * (0.80f * env), MathHelper.Lerp(5.4f, 2.4f, u));
        }

        // Pass 2: vivid luminous warm-gold/white core ribbon tapering cleanly along the arc.
        for (int i = 0; i < ArcPreviewFrames; i++)
        {
            float u      = (i + 0.5f) / ArcPreviewFrames;
            float leadIn = MathHelper.Clamp((i + 0.5f) / 1.2f, 0.55f, 1f);
            float tail   = MathF.Pow(1f - u * u, 1.15f);
            float env    = leadIn * tail * strainVis;
            t.Line(pts[i], pts[i + 1], coreCol * (0.98f * env), MathHelper.Lerp(3.0f, 1.4f, u));
        }

        // Pass 3: spaced diamond trajectory beads along the parabola (emitted after the two
        // line passes as RotatedRect/Ring so line indexing remains unchanged) so launch speed
        // and curvature pop at a glance.
        for (int i = 4; i < ArcPreviewFrames; i += 4)
        {
            float u    = i / (float)ArcPreviewFrames;
            float fade = MathF.Pow(1f - u * u, 0.9f) * strainVis;
            var   seg  = pts[i] - pts[i - 1];
            float ang  = seg.LengthSquared() > 1e-6f ? MathF.Atan2(seg.Y, seg.X) + MathHelper.PiOver4 : MathHelper.PiOver4;
            float sz   = MathHelper.Lerp(4.2f, 2.8f, u);
            t.RotatedRect(pts[i], new Vector2(sz + 2.0f, sz + 2.0f), ang, fringeCol * (0.85f * fade));
            t.RotatedRect(pts[i], new Vector2(sz, sz),               ang, Color.White * (0.95f * fade));
        }

        // Subtle leading aim ring near the arc's end so the forward trajectory terminus reads clearly.
        int tipIdx = Math.Max(1, ArcPreviewFrames - 2);
        t.Ring(pts[tipIdx], 4.2f, fringeCol * (0.65f * strainVis), segments: 10, thickness: 2.0f);
        t.Ring(pts[tipIdx], 3.4f, coreCol   * (0.85f * strainVis), segments: 10, thickness: 1.3f);
    }
}
