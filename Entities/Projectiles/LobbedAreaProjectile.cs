using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Roadmap §4.3 — ballistic projectile launched by LobbedAreaAction with a
// charge-time-derived budget, and (Plans/BLOCK_THROW_PLAN.md) the thrown clod of a
// block grab. It bursts on either of two fuses — touching a body it can hurt, or
// touching terrain — and the burst is the same either way.
//
// NO TERRAIN PHYSICS (2026-11-16). The clod is a sensor, not a collider: Body.IgnoreTiles
// is always on, and every frame it publishes a SENSOR hitbox shaped like the drawn orb (a 12-gon),
// swept over the travel it is about to make (Hitbox.Sensor). CombatSystem reports the
// first terrain or body it touches back through IContactSensor during Apply; a terrain
// touch pins the clod at the contact (before physics moves it on), and the next update
// bursts. A body touch leaves it flying, so it bursts inside the body it reached — the
// core hit's center. It used to collide through the solver on a 5 px disc and burst on the
// contact impulse, which had two visible faults: the drawn orb (up to ~11 px, a whole
// tile) sank half a tile into the face before the disc touched, and only the
// face-normal component of the hit counted, so a glancing throw skidded along a floor
// and burst wherever it slowed down. The burst itself:
//   1. Its whole budget is injected into TileMassField at the burst cell, and the
//      spill cascade grows the "splash" mound outward from there. This used to call
//      EruptionPlanner.Plan with a single zero-velocity sample; the mass field reaches
//      the same shape by flowing instead of by scoring cells and top-K'ing them.
//      In mid-air there is nothing to support a sprout, so the mass seeks terrain or
//      dies out — a clod that bursts on a player leaves no mound hanging in the sky.
//   2. One-shot damage is published — a core hit at the center (the body actually
//      struck). The charge-lob adds radial segments around it, similar to StickyGrenade,
//      so anything caught in its splash takes a hit too; a grabbed clod does not (no
//      splash since 2026-12-15 — it hurts only what it touches).
//
// TRACKING PHASE (block grab, §4.7). A grab's ball is born at rest where the blocks
// were, following its PullPointEntity with a critically damped, speed-capped tracker —
// the same code whether the point is still in the player's hand or already flying
// after release. While tracking: gravity off, no hurtbox, and the budget bleeds while
// the point is held. Terrain contact never bursts a HELD clod (it passes through what
// it is dragged across), but touching a body it can hurt does — the same burst a
// thrown one makes (the held fuse in Track). The tracker
// writes only Body.Velocity; PhysicsWorld integrates the position. Once the point has
// been released the ball DETACHES when its velocity has converged to the point's (or
// after GrabChaseMaxSeconds, or if the point is gone): gravity on, and the ordinary
// burst-on-contact life above takes over with whatever budget survived the carry. The contact fuse is live through the chase as well, so a point-blank throw
// bursts on its target instead of phasing through it while still catching up.
// Detach velocity ≈ the point's hand-off velocity, capped — the same number whether
// the clod was in hand or in the ground when the button came up.
//
// The deposit needs a ChunkMap reference, which Entity.Update doesn't normally surface.
// We grab it through ctx.Spawner.Chunks via an extra hook on IEntitySpawner — adding
// the property keeps the entity sandbox clean (no static ChunkMap reach-arounds).
public class LobbedAreaProjectile : Projectile, IContactSensor
{
    private const float LifeSeconds       = 5.0f;
    // Below this speed the core hit pops upward instead of along the (meaningless)
    // direction of travel.
    private const float StillSpeed        = 30f;
    private const float ExplosionRadius   = 48f;   // px, tile-size independent
    private const int   ExplosionSegments = 10;
    private const float SegmentHalfSize   = 9f;
    private const float ExplosionKnockback = 320f;
    // The core (the body actually struck) gets a real shove — 700 impulse is Δv 280 on
    // a player, vs the ring's 128 — and every burst hit a short fixed freeze (4f).
    // Derived hitstop has no small setting: zero under BigHitStrength, ≥ 8f over it.
    private const float CoreKnockback      = 700f;
    private const float BurstHitstopSeconds = CombatState.MinHitstopSeconds;
    // The core LAUNCHES (tumble, no dash-out, tech to escape) — GroundSlash3's decay:
    // Δv 280 bleeds out over ~112 px. The ring stays a plain shove.
    private const float CoreLaunchDecay    = 350f;
    // ── Grabbed clods (HarvestBlocks > 0) ────────────────────────────────────────
    // A clod hits with its core only — no splash ring (2026-12-15: the 48 px ring tagged
    // players who had jumped clear of the clod's path). How hard the core lands depends
    // on the clod's size (ClodSize vs MovementConfig.GrabClodLaunchMinBlocks):
    //   big   — launches. Stun lengths cut ~40% (2026-12-15): hitstun was the derived
    //           0.70 s cap (Δv 280 · HitstunSecondsPerDv = 0.82, capped) and is now an
    //           authored 0.42 s; the launch decays at CoreLaunchDecay / 0.6, so its
    //           helpless tumble is 60% as long (Δv 280 at LaunchDecayScale 0.5: 1.6 s → 0.96 s).
    //   small — a plain shove at SmallClodKnockbackScale of the core's, poke hitstun,
    //           no launch.
    private const float BigClodHitstunSeconds   = 0.42f;
    private const float BigClodLaunchDecay      = CoreLaunchDecay / 0.6f;
    private const float SmallClodHitstunSeconds = 0.25f;
    private const float SmallClodKnockbackScale = 0.5f;
    // TILE damage of the burst (what it chips off terrain). Flat: a clod's terrain bite
    // doesn't grow with its size — the mound it deposits does.
    private const float ExplosionDamage   = TileDamage.TileMaxHP * 0.8f;
    // BODY damage scales with what's in the clod, and charge counts twice:
    //   (BodyDamagePerBlock · (plain + ChargedBlockWeight · charged)) · (1 + ChargedBodyMul · charged)
    // Additive — a charged block is worth ChargedBlockWeight plain ones in the sum —
    // and multiplicative — each one also scales the whole clod. The carry bleed eats
    // plain blocks, never charged ones. With the player's 5 HP:
    //   4 plain 0.8 · 9 plain 1.8 · 1c+4p 2.56 · 2c+4p 5.28 · 3c alone 6.72 ·
    //   3c+2p 7.84 · 3c+4p 8.96 · 4c+5p 14.3 · 6c+3p 25.0   (uncapped)
    // No guard special case: a perfect parry still absorbs it, but a held guard leaks
    // up to 75% (CombatState.ResolveGuard), so anything over ~6.7 kills through one —
    // which three charged blocks always clear.
    private const float BodyDamagePerBlock = 0.2f;
    private const float ChargedBlockWeight = 4f;
    private const float ChargedBodyMul     = 0.6f;
    // The core hit, at the blast's center — the radial segments ring the center at
    // ExplosionRadius, so without this the body actually struck (which sits AT the
    // center) is the one thing the explosion misses. Half-size tracks the drawn orb so
    // the contact fuse and the damage it deals cover the same region, floored so a
    // nearly-crumbled clod still connects.
    private const float CoreMinHalfSize   = 10f;
    // ── Charged clods (World/TileCharge.cs) ──────────────────────────────────────
    // A charged tile costs a whole avalanche meter — two seconds of committed holding —
    // so a clod with even one in it is a deliberately expensive object and the payoff
    // has to read as such. Damage leads, knockback and reach follow more gently: the
    // point is that a charged clod BREAKS things, not that it launches them to orbit.
    private const float ChargedDamagePerBlock    = 1.5f;   // TILE damage: ×2.5 at one, ×4 at two
    private const float ChargedKnockbackPerBlock = 0.6f;
    private const float ChargedRadiusPerBlock    = 0.35f;
    // How far a charged clod's orb is pulled toward white. Same language as the tile
    // tint in ChunkRenderer, so "this thing is charged" reads identically on the ground
    // and in the air.
    private const float ChargedTint              = 0.7f;
    private const float BodyRadius        = 5f;
    // Drawn radius at full charge; scales with √(blocks remaining) like the old held orb.
    private const float OrbMaxRadius      = PlayerCharacter.Radius * 0.9f;
    private const float OrbMaxBlocks      = 9f;
    // Shallow-angle crater-exit grace bounds: no-clip is strictly limited to skimming an
    // exposed crater rim near _spawnPos at a shallow escape angle, never tunnelling through
    // a wall, floor, or ceiling.
    private const float CraterGraceMaxDistTiles = 3.0f;
    private const float ShallowGrazeMinOutCos   = 0.12f;   // sin(~7°) toward exposed surface
    private const float ShallowGrazeMaxOutCos   = 0.82f;   // sin(~55°) cap when starting inside solid
    private const float ShallowGrazeMaxDepth    = 0.65f;   // max tile depth below open edge
    private const float ShallowGrazeThinDepth   = 0.45f;   // tighter depth cap for 1-tile-thick slabs
    // Post-throw self-harm arming ("following the initial throw"): once ballistic for at
    // least SelfHarmMinAge seconds AND separated from the thrower's body by at least
    // SelfHarmClearMargin px beyond DrawRadius, the clod arms against its own thrower.
    private const float SelfHarmMinAge          = 0.12f;
    private const float SelfHarmClearMargin     = 6f;

    private readonly int _hitId;

    private int      _budget;
    private readonly TileType _tileType;
    private bool _detonated;

    // Tracking phase (block grab).
    private bool     _tracking;
    private EntityId _pointId;
    private int      _harvest;
    // Charged tiles that went into this clod (grab path only). Fixed at break-out —
    // the bleed eats Budget, never this, so a clod carried until it is nearly gone
    // still detonates like the charge it was packed with.
    private int      _charged;
    private float    _carryTime;
    private float    _chaseTime;
    private Vector2  _spawnPos;
    private bool     _craterGrace;
    // Smoothed CA silhouette built from the pulled terrain cells (empty = default round orb)
    // and deterministic roll angle shared between sensor collision and rendered sprite.
    private ClodShapeMask _shapeMask;
    private float         _spinAngle;
    // Sensor contact (OnSensorContact) awaiting its burst on the next update.
    private bool     _contactPending;
    private bool     _contactBody;
    private Vector2  _contactVel;
    // Post-throw self-harm targeting (snapshotted via EntityData.ThrowerId / SelfHarmArmed).
    private EntityId _throwerId;
    private bool     _selfHarmArmed;

    public override EntityKind Kind => EntityKind.LobbedArea;

    public bool          Tracking       => _tracking;
    public EntityId      PointId        => _pointId;
    public int           Budget         => _budget;
    public int           HarvestBlocks  => _harvest;
    public int           ChargedBlocks  => _charged;
    public TileType      TileType       => _tileType;
    public ClodShapeMask ShapeMask      => _shapeMask;
    public float         SpinAngle      => _spinAngle;
    // Has this clod burst? Read-only, for tests and probes.
    public bool     Detonated     => _detonated;
    // Touched something and bursts on the next update (pinned at the face if terrain).
    public bool     ContactPending => _contactPending;
    public Vector2  SpawnPos       => _spawnPos;
    public EntityId ThrowerId      => _throwerId;
    public bool     SelfHarmArmed  => _selfHarmArmed;

    // hitId/tileType are immutable (ctor) — recorded so Rehydrate can reconstruct via
    // the ctor. Budget bleeds during a carry; the tracking fields are per-frame state.
    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.HitId         = _hitId;
        s.Budget        = _budget;
        s.TileType      = _tileType;
        s.Detonated     = _detonated;
        s.Tracking      = _tracking;
        s.LinkedId      = _pointId;
        s.HarvestBlocks = _harvest;
        s.ChargedBlocks = _charged;
        s.CarryTime     = _carryTime;
        s.ChaseTime     = _chaseTime;
        s.SpawnPos      = _spawnPos;
        s.CraterGrace   = _craterGrace;
        s.ClodShape     = _shapeMask;
        s.ClodSpinAngle = _spinAngle;
        s.ContactPending  = _contactPending;
        s.ContactBody     = _contactBody;
        s.ContactVelocity = _contactVel;
        s.ThrowerId       = _throwerId;
        s.SelfHarmArmed   = _selfHarmArmed;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _budget    = s.Budget;
        _detonated = s.Detonated;
        _tracking  = s.Tracking;
        _pointId   = s.LinkedId;
        _harvest   = s.HarvestBlocks;
        _charged   = s.ChargedBlocks;
        _carryTime   = s.CarryTime;
        _chaseTime   = s.ChaseTime;
        _spawnPos    = s.SpawnPos;
        _craterGrace = s.CraterGrace;
        if (_shapeMask != s.ClodShape) { _shapeMask = s.ClodShape; _sensorShape = null; }
        _spinAngle   = s.ClodSpinAngle;
        _contactPending = s.ContactPending;
        _contactBody    = s.ContactBody;
        _contactVel     = s.ContactVelocity;
        _throwerId      = s.ThrowerId;
        _selfHarmArmed  = s.SelfHarmArmed;
    }

    public LobbedAreaProjectile(Vector2 pos, Vector2 launchVelocity, int budget, TileType tileType, int hitId, Faction owner, int charged = 0, ClodShapeMask shape = default, EntityId throwerId = default)
        : base(new PhysicsBody(Polygon.CreateRegular(BodyRadius, 6), pos), health: 0.1f, lifetime: LifeSeconds, owner: owner)
    {
        var cfg          = MovementConfig.Current;
        Body.IgnoreTiles = true;   // sensor-only from frame 0 so StepSwept never deflects a freshly spawned clod off its crater floor
        Body.Velocity    = launchVelocity;
        GravityScale  = cfg.GrabClodGravityScale;
        Color         = Color.Sienna;
        Sprite        = new MassOrbSprite(tileType, Sprites.Ball(BodyRadius).Pose, BodyRadius);
        _budget       = budget;
        _harvest      = budget;
        _charged      = charged;
        _tileType     = tileType;
        _hitId        = hitId;
        _spawnPos     = pos;
        _shapeMask    = shape;
        _throwerId    = throwerId;
        Mass          = EntityMassFor(ComputeClodMass(_budget, _tileType, cfg));
    }

    // An auto-thrown clod: launched ballistically straight from the break-out crater
    // toward the mouse, with a brief terrain-sensor grace so it clears the crater backing
    // behind _spawnPos without self-detonating on frame 1 (entities still detonate it).
    public static LobbedAreaProjectile MakeAutoThrown(
        Vector2 pos, Vector2 launchVelocity, int blocks, TileType tileType,
        int hitId, Faction owner, int charged = 0, ClodShapeMask shape = default, EntityId throwerId = default)
    {
        return new LobbedAreaProjectile(pos, launchVelocity, blocks, tileType, hitId, owner, charged, shape, throwerId)
        {
            _craterGrace = true,
        };
    }

    // A block grab's ball: born at rest, weightless, following `point` until detach.
    // `charged` is how many of the harvested tiles were charged — the peel counts them
    // before it breaks the cells, since BreakCell clears the flag.
    public static LobbedAreaProjectile MakeTracking(Vector2 pos, int blocks, TileType tileType, int hitId, Faction owner, EntityId point, int charged = 0, ClodShapeMask shape = default, EntityId throwerId = default)
    {
        var ball = new LobbedAreaProjectile(pos, Vector2.Zero, blocks, tileType, hitId, owner, charged, shape, throwerId)
        {
            _tracking    = true,
            _pointId     = point,
            GravityScale = 0f,
        };
        return ball;
    }

    // Tracking balls aren't targets — whether an opponent can slash the clod out of
    // your hand is a design question, default no (plan §4.7).
    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (!_tracking) base.PublishHurtboxes(world);
    }

    protected override void ProjectileUpdate(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        // Never a terrain collider (see the header). Set every frame rather than once so
        // no rehydrate or body-reset path can quietly hand the solver back.
        Body.IgnoreTiles = true;
        if (_detonated) { Health = 0f; return; }

        ResolveFallbackThrower(player, spawner);

        // Last frame's sensor touched something: burst here. A terrain touch already
        // pinned the body at the face; the velocity it arrived with aims the core hit.
        // A tracking clod detaches first, so the point and the action see it leave the
        // hand this frame (the point dies, the action ends and hands off).
        if (_contactPending)
        {
            _contactPending = false;
            if (_tracking) Detach();
            Body.Velocity = _contactVel;
            Detonate(hitboxes, spawner, bodyHit: _contactBody);
            Body.Velocity = Vector2.Zero;
            return;
        }

        bool held = false;
        if (_tracking)
        {
            held = Track(dt, spawner);
            if (Health <= 0f) return;
        }

        // Arm self-harm once ballistic, past the initial throw grace, and clear of the
        // thrower's body. Never arms while tracking (held or post-release chasing).
        if (!_tracking && !_selfHarmArmed && !_throwerId.IsNone
            && Age >= SelfHarmMinAge && IsClearOfThrower(spawner))
        {
            _selfHarmArmed = true;
        }

        var chunks = (spawner as IChunkProvider)?.Chunks;
        float maxGraceDist = CraterGraceMaxDistTiles * Chunk.TileSize;
        if (_craterGrace
            && (Age >= MovementConfig.Current.GrabClodTerrainGraceSeconds
                || (Body.Position - _spawnPos).LengthSquared() > maxGraceDist * maxGraceDist))
        {
            _craterGrace = false;
        }

        if (!held && !_tracking)
        {
            if (_craterGrace)
            {
                // Brief shallow-angle crater-exit grace: check the actual swept ray from
                // the previous position (catching the skipped spawn-frame step too) through
                // the upcoming step + leading radius. Only shallow-angle surface-lip grazes
                // are forgiven; driving into any 1-, 2-, or 3-tile wall/floor/ceiling stops
                // immediately on the near face.
                if (chunks != null && CheckGraceTerrainHit(chunks, dt, out var stopPos, out bool immediate))
                {
                    if (immediate)
                    {
                        Body.Position = stopPos;
                        Detonate(hitboxes, spawner, bodyHit: false);
                        Body.Velocity = Vector2.Zero;
                        return;
                    }
                    // Still sense enemy bodies along the pre-wall portion of this frame's
                    // travel so a target standing flush against the wall gets hit first.
                    _spinAngle = MathHelper.WrapAngle(_spinAngle + (Body.Velocity.X / MathF.Max(2f, DrawRadius)) * dt);
                    PublishSensor(dt, hitboxes, held: true, sweepOverride: stopPos - Body.Position);
                    _contactPending = true;
                    _contactBody    = false;
                    _contactVel     = Body.Velocity;
                    Body.Position   = stopPos;
                    Body.Velocity   = Vector2.Zero;
                    return;
                }
            }
            else if (LandIfBuried(spawner))
            {
                // Outside crater grace, a free clod whose center is inside rock lands NOW
                // (no age blind spot). CombatSystem.Sense skips touches while buried, so
                // catching buried centers every frame prevents tunnelling through thin walls
                // or solidifying terrain.
                Detonate(hitboxes, spawner, bodyHit: false);
                Body.Velocity = Vector2.Zero;
                return;
            }
        }
        _spinAngle = MathHelper.WrapAngle(_spinAngle + (Body.Velocity.X / MathF.Max(2f, DrawRadius)) * dt);
        PublishSensor(dt, hitboxes, held || _craterGrace);
    }

    // Swept 2D grid DDA during shallow-angle crater grace: marches from `prev` (the clod's
    // center before last step, or _spawnPos on its first update after the skipped spawn-frame
    // integration) through `cur + vel * dt + vHat * DrawRadius`. Any solid tile crossed that
    // does NOT qualify as a shallow surface-lip graze stops the clod flush on its near face.
    private bool CheckGraceTerrainHit(ChunkMap chunks, float dt, out Vector2 stopPos, out bool immediate)
    {
        stopPos   = Body.Position;
        immediate = false;

        var   cur   = Body.Position;
        var   vel   = Body.Velocity;
        float speed = vel.Length();
        if (speed < 1e-3f)
        {
            if (!IsSolidAt(chunks, cur)) return false;
            stopPos   = FindBackoutPos(chunks, cur, Vector2.Zero);
            immediate = true;
            return true;
        }

        var   vHat    = vel / speed;
        float r       = DrawRadius;
        var   prev    = Age <= dt * 1.5f ? _spawnPos : cur - vel * dt;
        float curDist = MathF.Max(0f, Vector2.Dot(cur - prev, vHat));
        float totalLen = curDist + speed * dt + r;

        float ts = Chunk.TileSize;
        int   gx = (int)MathF.Floor(prev.X / ts);
        int   gy = (int)MathF.Floor(prev.Y / ts);

        int stepX = vHat.X > 1e-6f ? 1 : (vHat.X < -1e-6f ? -1 : 0);
        int stepY = vHat.Y > 1e-6f ? 1 : (vHat.Y < -1e-6f ? -1 : 0);

        float tDeltaX = stepX != 0 ? ts / MathF.Abs(vHat.X) : float.PositiveInfinity;
        float tDeltaY = stepY != 0 ? ts / MathF.Abs(vHat.Y) : float.PositiveInfinity;

        float nextBoundX = stepX > 0 ? (gx + 1) * ts : gx * ts;
        float nextBoundY = stepY > 0 ? (gy + 1) * ts : gy * ts;

        float tMaxX = stepX != 0 ? (nextBoundX - prev.X) / vHat.X : float.PositiveInfinity;
        float tMaxY = stepY != 0 ? (nextBoundY - prev.Y) / vHat.Y : float.PositiveInfinity;
        if (tMaxX < 0f) tMaxX = 0f;
        if (tMaxY < 0f) tMaxY = 0f;

        if (chunks.GetCellState(gx, gy) == TileState.Solid
            && !IsShallowSurfaceGraze(chunks, gx, gy, 0, 0, prev, vHat))
        {
            stopPos   = FindBackoutPos(chunks, prev, vHat);
            immediate = true;
            return true;
        }

        int maxSteps = (int)(totalLen / ts) + 6;
        for (int iter = 0; iter < maxSteps; iter++)
        {
            float s;
            int ex, ey;
            if (tMaxX <= tMaxY)
            {
                s = tMaxX;
                if (s > totalLen) break;
                tMaxX += tDeltaX;
                gx    += stepX;
                ex     = -stepX;
                ey     = 0;
            }
            else
            {
                s = tMaxY;
                if (s > totalLen) break;
                tMaxY += tDeltaY;
                gy    += stepY;
                ex     = 0;
                ey     = -stepY;
            }

            if (chunks.GetCellState(gx, gy) != TileState.Solid) continue;
            var hitPoint = prev + vHat * s;
            if (IsShallowSurfaceGraze(chunks, gx, gy, ex, ey, hitPoint, vHat)) continue;

            float stopDist = MathF.Max(0f, s - r);
            stopPos        = prev + vHat * stopDist;
            immediate      = stopDist <= curDist + 1e-3f && curDist > 1e-3f;
            return true;
        }
        return false;
    }

    // True iff touching solid cell (gx, gy) at `p` while travelling along unit `vHat` is a
    // shallow-angle graze past an exposed surface rim near _spawnPos. When entering across
    // cardinal face (ex, ey), only a PERPENDICULAR open surface can qualify — the opposite
    // face (-ex, -ey) is the far side of a 1-tile wall/floor/ceiling and is never forgiven.
    private bool IsShallowSurfaceGraze(ChunkMap chunks, int gx, int gy, int ex, int ey, Vector2 p, Vector2 vHat)
    {
        float ts      = Chunk.TileSize;
        float maxDist = CraterGraceMaxDistTiles * ts;
        if ((p - _spawnPos).LengthSquared() > maxDist * maxDist) return false;

        bool hasEntry = ex != 0 || ey != 0;
        Span<int> sx = stackalloc int[4] { 0, 1, 0, -1 };
        Span<int> sy = stackalloc int[4] { -1, 0, 1, 0 };

        for (int k = 0; k < 4; k++)
        {
            int dx = sx[k], dy = sy[k];
            if (hasEntry && (dx * ex + dy * ey) != 0) continue;

            if (chunks.GetCellState(gx + dx, gy + dy) == TileState.Solid) continue;

            float vOut = vHat.X * dx + vHat.Y * dy;
            if (vOut < ShallowGrazeMinOutCos) continue;
            if (!hasEntry && vOut > ShallowGrazeMaxOutCos) continue;

            float depth = dx != 0
                ? (dx > 0 ? (gx + 1) * ts - p.X : p.X - gx * ts)
                : (dy > 0 ? (gy + 1) * ts - p.Y : p.Y - gy * ts);

            bool backedBySolid = chunks.GetCellState(gx - dx, gy - dy) == TileState.Solid;
            float maxDepth = (!hasEntry && !backedBySolid)
                ? ShallowGrazeThinDepth * ts
                : ShallowGrazeMaxDepth * ts;
            if (depth <= maxDepth) return true;
        }
        return false;
    }

    // If the clod's center is inside a Solid cell, back it out to the first open point along
    // its incoming velocity (or toward _spawnPos as fallback) and report true.
    private bool LandIfBuried(IEntitySpawner spawner)
    {
        var chunks = (spawner as IChunkProvider)?.Chunks;
        if (chunks == null || !IsSolidAt(chunks, Body.Position)) return false;
        var   vel  = Body.Velocity;
        float spd  = vel.Length();
        var   vHat = spd > 1e-3f ? vel / spd : Vector2.Zero;
        Body.Position = FindBackoutPos(chunks, Body.Position, vHat);
        return true;
    }

    private Vector2 FindBackoutPos(ChunkMap chunks, Vector2 from, Vector2 vHat)
    {
        if (vHat.LengthSquared() > 0.5f)
        {
            float maxBack = MathF.Max(Chunk.TileSize * 2f, Body.Velocity.Length() * Simulation.FixedDt + Chunk.TileSize);
            for (float s = 1f; s <= maxBack; s += 1f)
            {
                var p = from - vHat * s;
                if (!IsSolidAt(chunks, p)) return p;
            }
        }
        var   back = _spawnPos - from;
        float len  = MathF.Min(back.Length(), 64f);
        if (len > 1e-3f)
        {
            var step = back / back.Length();
            for (float s = 1f; s <= len; s += 1f)
            {
                var p = from + step * s;
                if (!IsSolidAt(chunks, p)) return p;
            }
        }
        return from;
    }

    private static bool IsSolidAt(ChunkMap chunks, Vector2 p)
        => chunks.GetCellState((int)MathF.Floor(p.X / Chunk.TileSize),
                               (int)MathF.Floor(p.Y / Chunk.TileSize)) == TileState.Solid;

    // Fallback for legacy / direct-spawned projectiles that didn't pass throwerId:
    // resolve deterministically from the spawner's fixed player list matching Faction
    // (falling back to the primary `player` parameter for minimal test harnesses).
    private void ResolveFallbackThrower(PlayerCharacter player, IEntitySpawner spawner)
    {
        if (!_throwerId.IsNone || !Factions.IsPlayer(Faction)) return;
        if (spawner != null)
        {
            foreach (var p in spawner.Players)
            {
                if (p != null && p.Faction == Faction && !p.Id.IsNone)
                {
                    _throwerId = p.Id;
                    return;
                }
            }
        }
        if (player != null && player.Faction == Faction && !player.Id.IsNone)
            _throwerId = player.Id;
    }

    // True once the clod's orb has separated from the thrower's AABB by at least
    // SelfHarmClearMargin px (or the thrower body no longer exists).
    private bool IsClearOfThrower(IEntitySpawner spawner)
    {
        var body = spawner?.ResolveBody(_throwerId);
        if (body == null) return true;
        var b = body.Bounds;
        var p = Body.Position;
        float nearX = Math.Clamp(p.X, b.Left, b.Right);
        float nearY = Math.Clamp(p.Y, b.Top,  b.Bottom);
        float dx = p.X - nearX;
        float dy = p.Y - nearY;
        float clearDist = DrawRadius + SelfHarmClearMargin;
        return dx * dx + dy * dy > clearDist * clearDist;
    }

    // The fuse: a sensor shaped like the drawn clod (CA convex hull when pulled from
    // blocks, regular 12-gon otherwise), swept over the travel the physics step is about
    // to make (so even a small, fast clod can't skip a tile or a body).
    // CombatSystem applies the faction / team / co-op gates, so a held or freshly-thrown
    // clod never sets off on its thrower and a clod always passes a co-op teammate; once
    // armed post-throw, selfHarmTarget enables sensing and hurting the thrower too.
    // A HELD clod senses bodies only — it scrapes through terrain while the player is
    // still aiming it; thrown (chasing or free) it senses both.
    private void PublishSensor(float dt, HitboxWorld hitboxes, bool held, Vector2? sweepOverride = null)
    {
        if (hitboxes == null) return;
        float r = DrawRadius;
        var   p = Body.Position;
        // Rebuilt only when radius changes or shape restores; derived from (_shapeMask, DrawRadius).
        if (_sensorShape == null || _sensorShapeRadius != r)
        {
            _sensorShape = _shapeMask.IsEmpty
                ? Polygon.CreateRegular(r, SensorSides)
                : ClodShape.BuildCollisionPolygon(in _shapeMask, r, SensorSides);
            _sensorShapeRadius = r;
        }
        var bounds = _sensorShape.GetBoundingBox(p, _spinAngle);
        hitboxes.Publish(new Hitbox(
            bounds,
            _hitId, 0f, Vector2.Zero, Faction, Id, Color.Sienna,
            targets:        held ? HitTargets.EntitiesOnly : HitTargets.All,
            shape:          _sensorShape,
            shapePos:       p,
            shapeRotation:  _spinAngle,
            sweep:          sweepOverride ?? (Body.Velocity * dt),
            sensor:         true,
            selfHarmTarget: (!_tracking && _selfHarmArmed) ? _throwerId : EntityId.None));
    }

    // Read-only accessor for tests verifying collision polygon shape.
    public Polygon GetCollisionPolygon()
    {
        float r = DrawRadius;
        if (_sensorShape == null || _sensorShapeRadius != r)
        {
            _sensorShape = _shapeMask.IsEmpty
                ? Polygon.CreateRegular(r, SensorSides)
                : ClodShape.BuildCollisionPolygon(in _shapeMask, r, SensorSides);
            _sensorShapeRadius = r;
        }
        return _sensorShape;
    }

    private const int SensorSides = 12;
    private Polygon _sensorShape;
    private float   _sensorShapeRadius;

    // CombatSystem, mid-Apply. Only state changes here; the burst publishes its hitboxes
    // on the next update. Terrain pins the clod at the contact so it never shows past
    // the face; a body touch keeps it flying into the body it reached.
    public void OnSensorContact(in Hitbox sensor, in SensorContact contact)
    {
        if (_detonated) return;
        // Allow an earlier body hit along the pre-wall sweep to override a pending
        // grace-phase terrain pin from the same frame.
        if (_contactPending)
        {
            if (!contact.IsTerrain && !_contactBody)
            {
                _contactBody  = true;
                Body.Position = contact.Center;
            }
            return;
        }
        _contactPending = true;
        _contactBody    = !contact.IsTerrain;
        _contactVel     = Body.Velocity;
        if (contact.IsTerrain)
        {
            Body.Position = contact.Center;
            Body.Velocity = Vector2.Zero;
        }
    }

    // The burst, shared by both fuses so a clod that hits a player reads the same as
    // one that hits the ground: the mound goes in at the site, the core hit lands on
    // whatever is at the center, and the radial segments chip the terrain around it
    // (and, for the charge-lob only, catch the bodies around it too).
    private void Detonate(HitboxWorld hitboxes, IEntitySpawner spawner, bool bodyHit)
    {
        // Charged tiles in the clod scale the whole burst, uncapped: a clod packed
        // with a whole charged wall is a nuke, and the player paid for every block.
        int   charged = _charged;
        float dmgMul  = 1f + ChargedDamagePerBlock    * charged;
        float kbMul   = 1f + ChargedKnockbackPerBlock * charged;
        float radMul  = 1f + ChargedRadiusPerBlock    * charged;
        // Only a grabbed clod (HarvestBlocks > 0) scales; the charge-lob's budget runs to
        // 50 and keeps the old flat hit.
        float bodyDmg = _harvest > 0 ? BodyDamage(_budget, charged) : ExplosionDamage * dmgMul;

        // 1) Eruption mound at the burst site — but ONLY for an ordinary clod. Chunks
        // come from the spawner (Game1 implements both IEntitySpawner and
        // IChunkProvider). Mid-air, the mass field has nothing to support a sprout, so
        // it seeks terrain or dies out — a body hit doesn't leave a mound hanging in
        // the sky.
        //
        // A charged clod spends its material on the blast instead: it detonates rather
        // than splatting, so it leaves a crater where a plain one leaves a mound. That
        // is the trade the player buys with the meter, and it is the one rule that
        // makes "charged" legible at the moment of impact — the same object either
        // builds or destroys depending on what went into it.
        var chunks = (spawner as IChunkProvider)?.Chunks;
        if (chunks != null && _budget > 0 && charged == 0)
        {
            // Material was captured at launch, so the mound is made of whatever the
            // player had selected when they threw.
            int gtx = (int)MathF.Floor(Body.Position.X / Chunk.TileSize);
            int gty = (int)MathF.Floor(Body.Position.Y / Chunk.TileSize);
            // The mound belongs to the thrower (an enemy lob's faction maps to nobody).
            chunks.Mass.Deposit(chunks, gtx, gty, _budget, _tileType,
                                owner: BlockOwnership.OwnerFor(Faction));
        }

        // 2) Damage. A grabbed clod hits with its core alone — what the clod itself
        // touches — sized as a launcher or a shove by ClodSize. The charge-lob keeps its
        // area burst: the core plus the radial-shove segments StickyGrenade uses, all on
        // _hitId so CombatSystem's (HitId, Target) dedupe gives each victim one hit.
        bool  isClod     = _harvest > 0;
        bool  launches   = !isClod || ClodSize(_budget, charged) >= MovementConfig.Current.GrabClodLaunchMinBlocks;
        float coreKb     = CoreKnockback * kbMul * (launches ? 1f : SmallClodKnockbackScale);
        float coreDecay  = !launches ? 0f : isClod ? BigClodLaunchDecay : CoreLaunchDecay;
        float coreStun   = !isClod ? -1f : launches ? BigClodHitstunSeconds : SmallClodHitstunSeconds;
        if (hitboxes != null)
        {
            var center = Body.Position;
            var vel    = Body.Velocity;
            // Core knockback follows the throw — a clod caught in the chest shoves you
            // the way it was travelling. A clod that stopped (the landing fuse) pops
            // upward instead of nowhere.
            var coreDir = vel.LengthSquared() > StillSpeed * StillSpeed
                ? Vector2.Normalize(vel)
                : new Vector2(0f, -1f);
            float core = MathF.Max(CoreMinHalfSize, DrawRadius);
            var   selfHarmTarget = _selfHarmArmed ? _throwerId : EntityId.None;
            // A plain clod's core is EntitiesOnly: the segments already carry the tile
            // damage, and the center cell is where the mound above is being deposited —
            // chipping it here would just fight the deposit. A charged clod deposits
            // nothing, so that reason is gone and the core cuts terrain too, which is
            // what actually punches the crater at the point of impact.
            hitboxes.Publish(new Hitbox(
                new BoundingBox(center.X - core, center.Y - core, center.X + core, center.Y + core),
                _hitId, ExplosionDamage * dmgMul,
                coreDir * coreKb,
                Faction, Id, Color.Goldenrod,
                targets: charged > 0 ? HitTargets.All : HitTargets.EntitiesOnly,
                bodyDamage: bodyDmg,
                origin: center,
                launchDecay: coreDecay,
                hitstunSecondsOverride: coreStun,
                hitstopSecondsOverride: BurstHitstopSeconds,
                selfHarmTarget: selfHarmTarget));

            // The ring grows with the charge, and the segments grow with it — the boxes
            // are spaced 2πR/N apart, so scaling R alone would just open gaps in the
            // blast and let bodies stand between the segments of a bigger explosion.
            // A grabbed clod's ring is TilesOnly: it still chips the terrain around the
            // landing exactly as before, but no longer reaches bodies.
            float ringRadius = ExplosionRadius * radMul;
            float segHalf    = SegmentHalfSize * radMul;
            var   ringTargets = isClod ? HitTargets.TilesOnly : HitTargets.All;
            for (int i = 0; i < ExplosionSegments; i++)
            {
                float angle = i * MathHelper.TwoPi / ExplosionSegments;
                var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                var segCenter = center + dir * ringRadius;
                var region = new BoundingBox(
                    segCenter.X - segHalf, segCenter.Y - segHalf,
                    segCenter.X + segHalf, segCenter.Y + segHalf);
                hitboxes.Publish(new Hitbox(
                    region, _hitId, ExplosionDamage * dmgMul,
                    dir * (ExplosionKnockback * kbMul),
                    Faction, Id, Color.Goldenrod,
                    targets: ringTargets,
                    bodyDamage: bodyDmg,
                    origin: center,
                    hitstopSecondsOverride: BurstHitstopSeconds,
                    selfHarmTarget: selfHarmTarget));
            }
        }
        _detonated = true;
        // Presentation: the burst splash (particles/audio) is edge-triggered, so it
        // goes out as a sim event keyed by this entity's id — the render shell dedupes
        // it against rollback replays (Presentation/PresentationEvents.cs).
        spawner?.NotifyMassLanded(Id, Body.Position, _tileType, _budget, bodyHit);
    }

    // Body damage of a burst holding `blocks` blocks (the live budget, after any carry
    // bleed), `charged` of them charged (capped, never bled). Charged blocks are part
    // of the harvest, so they're moved from the plain count to the weighted one; a
    // carry that bled the budget below the charge still pays the charge in full. See
    // the constants for the curve.
    public static float BodyDamage(int blocks, int charged)
        => BodyDamagePerBlock * ClodSize(blocks, charged) * (1f + ChargedBodyMul * charged);

    // A clod's size in plain-block units — the additive half of BodyDamage, and what
    // MovementConfig.GrabClodLaunchMinBlocks is compared against (a charged block
    // counts ChargedBlockWeight plain ones).
    public static float ClodSize(int blocks, int charged)
        => Math.Max(0, blocks - charged) + ChargedBlockWeight * charged;

    // Clod mass + zone-of-control model.
    // Mass = max(1, blocks) * PeelWeight(tileType). Within GrabControlZoneRadius of
    // _spawnPos the clod tracks responsively (high accel, zero sag) with velocity
    // soft-clamped to MaxSpeedForMass; beyond that radius it smoothly transitions over
    // GrabControlZoneBlend to low mass-limited acceleration + linear drag with mostly
    // unbounded velocity. On release it enters ballistic flight under GrabClodGravityScale.
    public float ClodMass           => ComputeClodMass(_budget, _tileType, MovementConfig.Current);
    public float MaxThrowSpeed      => MaxSpeedForMass(ClodMass, MovementConfig.Current);
    public float ControlZoneOutsideT => ComputeOutsideT(Body.Position, _spawnPos, MovementConfig.Current);
    public bool  OutsideControlZone => ControlZoneOutsideT >= 0.5f;

    public static float ComputeClodMass(int blocks, TileType type, MovementConfig cfg)
        => MathF.Max(1, blocks) * MathF.Max(0.1f, cfg.PeelWeight(type));

    public static float MaxSpeedForMass(float clodMass, MovementConfig cfg)
    {
        float mass    = MathF.Max(0.1f, clodMass);
        float refMass = MathF.Max(0.1f, cfg.GrabReferenceMass);
        float scaled  = cfg.GrabBallBaseSpeed * MathF.Pow(refMass / mass, cfg.GrabMassSpeedExponent);
        float min     = MathF.Min(cfg.GrabBallMinSpeed, cfg.GrabBallMaxSpeed);
        float max     = MathF.Max(cfg.GrabBallMinSpeed, cfg.GrabBallMaxSpeed);
        return Math.Clamp(scaled, min, max);
    }

    public static float OuterAccelForMass(float clodMass, MovementConfig cfg)
    {
        float raw = MathF.Max(1f, cfg.GrabArmForce) / MathF.Max(0.1f, clodMass);
        return cfg.GrabOuterMaxAccel > 0f ? MathF.Min(raw, cfg.GrabOuterMaxAccel) : raw;
    }

    public static float ComputeOutsideT(Vector2 pos, Vector2 spawnPos, MovementConfig cfg)
    {
        float dist   = (pos - spawnPos).Length();
        float radius = MathF.Max(0f, cfg.GrabControlZoneRadius);
        float blend  = MathF.Max(1e-3f, cfg.GrabControlZoneBlend);
        float u      = Math.Clamp((dist - radius) / blend, 0f, 1f);
        return u * u * (3f - 2f * u);
    }

    // C¹ soft-clamp on vector magnitude: 1:1 up to 75% of maxSpeed, then smoothly
    // tanh-saturates onto maxSpeed without a hard corner.
    private static Vector2 SoftClampSpeed(Vector2 v, float maxSpeed)
    {
        if (maxSpeed <= 0f) return Vector2.Zero;
        float spd = v.Length();
        if (spd <= 1e-6f) return v;
        float knee = 0.75f * maxSpeed;
        if (spd <= knee) return v;
        float headroom = 0.25f * maxSpeed;
        float soft     = knee + headroom * MathF.Tanh((spd - knee) / headroom);
        return v * (soft / spd);
    }

    private static float EntityMassFor(float clodMass) => MathF.Max(0.4f, clodMass * 0.2f);

    // One frame of following the pulling point.
    // While held: blends smoothly between responsive in-zone control (high accel, zero
    // sag, mass-dependent soft speed cap) and low-accel + drag physics outside the zone.
    // Once released: outside the zone detaches immediately at live velocity; inside the
    // zone (or T5 born-released at _spawnPos) converges tightly to the clamped throw
    // speed and detaches into ballistic flight.
    // Returns whether the point is still in the player's hand (the held fuse).
    private bool Track(float dt, IEntitySpawner spawner)
    {
        var cfg   = MovementConfig.Current;
        var point = spawner?.Resolve(_pointId) as PullPointEntity;
        if (point == null || point.IsDead) { Detach(); return false; }

        if (point.Driven)
        {
            // In hand: the budget bleeds with carry time; empty ⇒ the clod is gone.
            _carryTime += dt;
            float frac = 1f - _carryTime / MathF.Max(1e-3f, cfg.GrabDissipateSeconds);
            // Ceiling, not floor: keep the full count until the bleed has actually
            // consumed a block; reach zero exactly at GrabDissipateSeconds.
            _budget = frac <= 0f ? 0 : (int)MathF.Ceiling(_harvest * frac);
            if (_budget <= 0) { Health = 0f; return true; }

            // Held fuse: terrain never sets a held clod off (it scrapes and slides —
            // the player is still aiming it), but swinging it into someone who can be
            // hurt does, through exactly the thrown clod's burst (PublishSensor senses
            // bodies only while held).
        }
        else
        {
            // Already thrown, just not yet up to speed — both fuses are live here too:
            // a clod thrown at a wall or a body within the chase window must burst there,
            // not phase through.
            _chaseTime += dt;
        }

        float clodMass   = ComputeClodMass(_budget, _tileType, cfg);
        Mass             = EntityMassFor(clodMass);
        float inMaxSpeed = MaxSpeedForMass(clodMass, cfg);
        float outsideT   = ComputeOutsideT(Body.Position, _spawnPos, cfg);
        var   curVel     = Body.Velocity;

        if (point.Driven)
        {
            // 1) In-zone velocity: responsive critically-damped tracking, high accel,
            //    zero gravity sag, soft-clamped to the low mass-dependent max speed.
            var velIn = curVel;
            if (outsideT < 1f)
            {
                var pos = Body.Position;
                SmoothPen.CriticallyDampedStep(ref pos, ref velIn, point.Body.Position, cfg.GrabControlSmoothTime, dt);
                var   dv    = velIn - curVel;
                float maxDv = MathF.Max(1f, cfg.GrabControlAccel) * dt;
                float dvLen = dv.Length();
                if (dvLen > maxDv && dvLen > 1e-6f) dv *= maxDv / dvLen;
                velIn = SoftClampSpeed(curVel + dv, inMaxSpeed);
            }

            // 2) Outside-zone velocity: low mass-limited acceleration + linear drag
            //    (+ optional held gravity), velocity governed naturally by F=ma & drag.
            var velOut = curVel;
            if (outsideT > 0f)
            {
                var   toTarget = point.Body.Position - Body.Position;
                float dist     = toTarget.Length();
                float outerA   = OuterAccelForMass(clodMass, cfg);
                float deadband = MathF.Max(1f, cfg.GrabOuterDeadband);
                float aMag     = dist < deadband ? outerA * (dist / deadband) : outerA;
                var   accel    = dist > 1e-4f ? (toTarget / dist) * aMag : Vector2.Zero;
                velOut = curVel + accel * dt;
                if (cfg.GrabHeldGravityScale > 0f)
                {
                    float heldGrav = MathF.Min(Simulation.WorldGravityY * cfg.GrabHeldGravityScale, 0.45f * outerA);
                    velOut.Y += heldGrav * dt;
                }
                float drag = MathF.Max(0f, cfg.GrabOuterDrag);
                velOut *= MathF.Max(0f, 1f - drag * dt);
                if (cfg.GrabOuterMaxSpeed > 0f)
                {
                    float oSpd = velOut.Length();
                    if (oSpd > cfg.GrabOuterMaxSpeed) velOut *= cfg.GrabOuterMaxSpeed / oSpd;
                }
            }

            Body.Velocity = outsideT <= 0f ? velIn
                          : outsideT >= 1f ? velOut
                          : Vector2.Lerp(velIn, velOut, outsideT);
            return true;
        }

        // Released while already outside the control zone: enter ballistic flight
        // immediately with the clod's own built-up velocity.
        if (outsideT >= 0.5f)
        {
            Detach();
            return false;
        }

        // Released inside the control zone (or T5 born-released at _spawnPos): fast
        // chase up to the clamped throw speed, then detach into ballistic flight.
        // Cap chase speed at min(inMaxSpeed, |pointVel|) so a T5 clod catching up across
        // a peel gap never overshoots the player's actual swipe velocity.
        var   targetVel   = point.Body.Velocity;
        float targetSpeed = targetVel.Length();
        if (targetSpeed > inMaxSpeed && targetSpeed > 1e-6f)
        {
            targetVel  *= inMaxSpeed / targetSpeed;
            targetSpeed = inMaxSpeed;
        }
        float chaseCap = MathF.Max(targetSpeed, MathF.Min(curVel.Length(), inMaxSpeed));

        var chasePos = Body.Position;
        var chaseVel = curVel;
        SmoothPen.CriticallyDampedStep(ref chasePos, ref chaseVel, point.Body.Position, cfg.GrabChaseSmoothTime, dt);
        var   cdv    = chaseVel - curVel;
        float cMaxDv = MathF.Max(1f, cfg.GrabControlAccel) * dt;
        float cdvLen = cdv.Length();
        if (cdvLen > cMaxDv && cdvLen > 1e-6f) cdv *= cMaxDv / cdvLen;
        chaseVel = SoftClampSpeed(curVel + cdv, inMaxSpeed);
        float cSpd = chaseVel.Length();
        if (cSpd > chaseCap && cSpd > 1e-6f) chaseVel *= chaseCap / cSpd;
        Body.Velocity = chaseVel;

        if ((chaseVel - targetVel).Length() < cfg.GrabCatchSpeed
            || _chaseTime >= cfg.GrabChaseMaxSeconds)
            Detach();
        return false;
    }

    // Let go of the point: a free ballistic lob from here.
    private void Detach()
    {
        _tracking      = false;
        _selfHarmArmed = false;
        GravityScale   = MovementConfig.Current.GrabClodGravityScale;
        Age            = 0f;
    }

    // Drawn radius, for the sprite and the trail: tracks the blocks left.
    public float DrawRadius => MathF.Max(2f, OrbMaxRadius * MathF.Sqrt(MathF.Min(1f, _budget / OrbMaxBlocks)));

    // Drawn size tracks the blocks left, tinted by material, shaped by the pulled blocks'
    // CA silhouette, rolling in lockstep with the sensor collision polygon.
    public override void SyncSprite()
    {
        base.SyncSprite();
        if (Sprite is not MassOrbSprite orb) return;
        orb.Radius    = DrawRadius;
        orb.ShapeMask = _shapeMask;
        orb.Tint      = _charged > 0
            ? Color.Lerp(TilePalette.BaseColor(_tileType), Color.White, ChargedTint)
            : TilePalette.BaseColor(_tileType);
        orb.Rotation  = _spinAngle;
        orb.Spin      = 0f;
    }
}

// Sidecar interface so a projectile can reach the chunk map through the same
// spawner reference it already has. Game1 implements this; tests can leave
// IEntitySpawner.Chunks null without consequence.
public interface IChunkProvider
{
    ChunkMap Chunks { get; }
}
