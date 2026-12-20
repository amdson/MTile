using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The Hand boss's ordnance (HandBossEnemy.cs): the arc head that lays a long sinuous band
// of boss terrain, and the blast marker that detonates where the player stood.
//
// Both are Rooted, hurtbox-less, Faction.Enemy entities that run themselves once spawned
// and marshal every mutable field through EntityData (EntityFactory.Rehydrate has a case
// for each).

// ── Arc head ────────────────────────────────────────────────────────────────
// A point that travels a long undulating curve — heading = base heading + A·sin(2π s/λ + φ)
// along arc length s — and requests a 2-thick band of boss terrain in every cell it enters,
// with no meter. It IS an avalanche wave: every request is tagged with its own Id
// (ChunkMap.TryRequestTile's wave argument), so the cells park and surface on the avalanche
// schedule behind it (AvalancheSurfaceLag) and grow at avalanche speed, pushing and pinning
// whatever they grow into. And it is blocked exactly as an avalanche ball is: it stops the
// moment it would enter a cell ChunkMap.IsForeignToWave says it did not make — arena rock,
// the player's barricade, another arc, leftover foam. Cells are SproutSource.Boss, so a
// finished cell decays after ChunkMap.BossTileLifetime.
//
// The first cell is the open cell beside a wall (the action spawns it there), so the chain
// has support; each later cell is 4-adjacent to the previous one (a diagonal step inserts
// the horizontal neighbour first), so every request after the first parks as a Pending
// ghost hanging off its predecessor, the way an avalanche string does in open air.
//
// It waits `delay` seconds before moving (the action's wind-up) while its whole path is
// telegraphed, then moves at Speed.
public sealed class HandArcHead : Entity, ITelegraphSource
{
    public const float Speed      = 110f;                 // px/s along the curve
    public const float Amplitude  = 0.8f;                 // heading swing (rad)
    public const float Wavelength = 160f;                 // px of arc length per swing
    private const float SubStep   = 2f;                   // px per integration step

    private float    _heading0;
    private float    _length;
    private float    _s;
    private float    _delay;
    private int      _seed;
    private bool     _stopped;
    private readonly TileType _type;

    public override EntityKind Kind => EntityKind.HandArcHead;

    public float    Travelled => _s;
    public float    Length    => _length;
    public bool     Stopped   => _stopped;
    public TileType BlockType => _type;
    public float    Delay     => _delay;

    public HandArcHead(Vector2 pos, float heading0, float length, TileType type, int seed, float delay)
        : base(new PhysicsBody(Polygon.CreateRegular(3f, 6), pos), health: 1f)
    {
        _heading0 = heading0;
        _length   = length;
        _type     = type;
        _seed     = seed;
        _delay    = delay;
        Rooted    = true;
        Mass      = 0f;
        Faction   = Faction.Enemy;
        Color     = Color.Transparent;
    }

    public static HandArcHead FromState(in EntityData d, Vector2 pos)
        => new(pos, d.StateTime, d.Lifetime, d.TileType, d.Budget, d.MineFuse);

    protected override void WriteState(ref EntityData s)
    {
        s.StateTime = _heading0;
        s.Lifetime  = _length;
        s.Age       = _s;
        s.MineFuse  = _delay;
        s.Budget    = _seed;
        s.Detonated = _stopped;
        s.TileType  = _type;
    }

    protected override void ReadState(in EntityData s)
    {
        _heading0 = s.StateTime;
        _length   = s.Lifetime;
        _s        = s.Age;
        _delay    = s.MineFuse;
        _seed     = s.Budget;
        _stopped  = s.Detonated;
    }

    // Untouchable: a point of light, not a target.
    public override void PublishHurtboxes(HurtboxWorld world) { }

    private float Phase => (_seed & 1023) / 1024f * MathHelper.TwoPi;

    public float HeadingAt(float s) => HeadingAt(_heading0, Phase, s);

    private static float HeadingAt(float h0, float phase, float s)
        => h0 + Amplitude * MathF.Sin(MathHelper.TwoPi * s / Wavelength + phase);

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (IsDead) return;
        var chunks = spawner?.Chunks;
        if (chunks == null) return;
        if (_stopped || _s >= _length) { Health = 0f; return; }

        // Keeps the wave's cell provenance alive in AvalancheWaves while it lays.
        float h = HeadingAt(_s);
        chunks.TouchWave(Id, new Vector2(MathF.Cos(h), MathF.Sin(h)) * Speed);

        var pos = Body.Position;
        int cx = CellOf(pos.X), cy = CellOf(pos.Y);
        // The first cell (and any cell a restore lands us in) is laid before moving.
        if (!chunks.Waves.IsWaveCell(Id, cx, cy))
        {
            if (chunks.IsForeignToWave(Id, cx, cy)) { Stop(); return; }
            Lay(chunks, cx, cy, h);
        }

        if (_delay > 0f) { _delay = MathF.Max(0f, _delay - dt); return; }

        float travel = MathF.Min(Speed * dt, _length - _s);
        int steps = Math.Max(1, (int)MathF.Ceiling(travel / SubStep));
        float ds = travel / steps;
        for (int i = 0; i < steps; i++)
        {
            float hh = HeadingAt(_s + ds * 0.5f);
            var next = pos + new Vector2(MathF.Cos(hh), MathF.Sin(hh)) * ds;
            int nx = CellOf(next.X), ny = CellOf(next.Y);
            if (nx != cx && ny != cy)
            {
                // Diagonal: keep the chain 4-connected through the horizontal neighbour.
                if (!Enter(chunks, nx, cy, hh)) return;
            }
            if ((nx != cx || ny != cy) && !Enter(chunks, nx, ny, hh)) return;
            pos = next; cx = nx; cy = ny;
            _s += ds;
        }
        Body.Position = pos;
        if (_s >= _length - 1e-3f) Health = 0f;
    }

    private bool Enter(ChunkMap chunks, int cx, int cy, float heading)
    {
        if (chunks.IsForeignToWave(Id, cx, cy)) { Stop(); return false; }
        Lay(chunks, cx, cy, heading);
        return true;
    }

    // The band: the path cell plus one beside it (below a mostly-horizontal run, to the
    // right of a mostly-vertical one). The side cell never stops the head.
    private void Lay(ChunkMap chunks, int cx, int cy, float heading)
    {
        chunks.TryRequestTile(cx, cy, _type, Id, BlockOwnership.None, SproutSource.Boss);
        bool horizontal = MathF.Abs(MathF.Cos(heading)) >= MathF.Abs(MathF.Sin(heading));
        int sx = horizontal ? cx : cx + 1, sy = horizontal ? cy + 1 : cy;
        if (!chunks.IsForeignToWave(Id, sx, sy))
            chunks.TryRequestTile(sx, sy, _type, Id, BlockOwnership.None, SproutSource.Boss);
    }

    private void Stop()
    {
        _stopped = true;
        Health   = 0f;
    }

    private static int CellOf(float v) => (int)MathF.Floor(v / Chunk.TileSize);

    // Render-only: the head, and the rest of its path as fading dots (the whole path while
    // it waits). The preview cannot know where a barricade will stop it, so it shows the
    // full curve.
    public void Telegraph(TelegraphList t)
    {
        if (IsDead) return;
        var col = _type == TileType.Stone ? new Color(190, 200, 225) : new Color(205, 150, 95);
        var p = Body.Position;
        float waiting = _delay > 0f ? 1f : 0f;
        t.Disc(p, 3f + waiting, col);
        t.Ring(p, 7f + 2f * waiting, col * 0.8f, segments: 12, thickness: 1.5f);
        float s = _s, ph = Phase;
        const float dot = 6f;
        float remaining = _length - _s;
        for (float d = dot; d <= remaining; d += dot)
        {
            float hh = HeadingAt(_heading0, ph, s + dot * 0.5f);
            p += new Vector2(MathF.Cos(hh), MathF.Sin(hh)) * dot;
            s += dot;
            float a = 0.75f * (1f - d / (remaining + dot)) + 0.15f;
            t.Rect(p, 2f, col * a);
        }
    }
}

// ── Blast marker ────────────────────────────────────────────────────────────
// A highly telegraphed explosion summoned centred on where the player was: a fixed spot,
// a fixed fuse, a ring that fills and flickers faster as the fuse runs out, then a blast —
// TntExplosive's crater (which also clears boss terrain caught in it) and a disc of body
// hitboxes. Owned by the boss's faction, so it never hurts the boss; a player's TNT or clod
// caught in it is shoved like anything else.
public sealed class HandBlastMarker : Entity, ITelegraphSource
{
    public const float DefaultFuse   = 1.4f;
    public const float DefaultRadius = 38f;     // ~3.5 tiles
    public const float BodyDamage    = 1.0f;
    public const float Knockback     = 420f;
    public const float CoreTileDamage = 14f;    // clears stone (12 HP) at the centre
    public const float RimTileDamage  = 7f;
    private const float HitstunSeconds = 0.4f;
    private const int   RingBoxes      = 8;

    private float _age;
    private float _fuse;
    private float _radius;
    private int   _hitId;
    private bool  _fired;

    public override EntityKind Kind => EntityKind.HandBlastMarker;

    public float FuseFraction => _fuse > 1e-4f ? MathHelper.Clamp(_age / _fuse, 0f, 1f) : 1f;
    public float Radius       => _radius;
    public bool  Fired        => _fired;

    public HandBlastMarker(Vector2 pos, int hitId, float fuse = DefaultFuse, float radius = DefaultRadius)
        : base(new PhysicsBody(Polygon.CreateRegular(3f, 6), pos), health: 1f)
    {
        _hitId  = hitId;
        _fuse   = fuse > 0f ? fuse : DefaultFuse;
        _radius = radius > 0f ? radius : DefaultRadius;
        Rooted  = true;
        Mass    = 0f;
        Faction = Faction.Enemy;
        Color   = Color.Transparent;
    }

    public static HandBlastMarker FromState(in EntityData d, Vector2 pos)
        => new(pos, d.HitId, d.Lifetime, d.MineRadius);

    protected override void WriteState(ref EntityData s)
    {
        s.Age        = _age;
        s.Lifetime   = _fuse;
        s.MineRadius = _radius;
        s.HitId      = _hitId;
        s.Exploded   = _fired;
    }

    protected override void ReadState(in EntityData s)
    {
        _age    = s.Age;
        _fuse   = s.Lifetime > 0f ? s.Lifetime : DefaultFuse;
        _radius = s.MineRadius > 0f ? s.MineRadius : DefaultRadius;
        _hitId  = s.HitId;
        _fired  = s.Exploded;
    }

    public override void PublishHurtboxes(HurtboxWorld world) { }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (IsDead) return;
        if (_fired) { Health = 0f; return; }
        _age += dt;
        if (_age < _fuse) return;
        _fired = true;
        Health = 0f;

        var c = Body.Position;
        TntExplosive.Crater(spawner?.Chunks, c, _radius, CoreTileDamage, RimTileDamage, 0f);
        if (hitboxes != null)
        {
            float coreHalf = _radius * 0.45f;
            Publish(hitboxes, c, coreHalf, new Vector2(0f, -Knockback), c);
            float ringDist = _radius * 0.62f;
            float ringHalf = MathF.Max(Chunk.TileSize, MathF.PI * ringDist / RingBoxes * 1.2f);
            for (int i = 0; i < RingBoxes; i++)
            {
                float a = i * MathHelper.TwoPi / RingBoxes;
                var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                var kb  = Vector2.Normalize(dir + new Vector2(0f, -0.3f)) * Knockback;
                Publish(hitboxes, c + dir * ringDist, ringHalf, kb, c);
            }
        }
        // The existing blast presentation channel (particles + shockwave + shake + boom).
        spawner?.NotifyChargedBlast(Id, c, _radius);
    }

    private void Publish(HitboxWorld hitboxes, Vector2 at, float half, Vector2 kb, Vector2 origin)
        => hitboxes.Publish(new Hitbox(
            new BoundingBox(at.X - half, at.Y - half, at.X + half, at.Y + half),
            _hitId, damage: BodyDamage, knockbackImpulse: kb,
            owner: Faction, source: Id, debugColor: Color.OrangeRed,
            targets: HitTargets.EntitiesOnly, bodyDamage: BodyDamage,
            hitstunSecondsOverride: HitstunSeconds,
            hitstopSecondsOverride: CombatState.HeavyHitstopSeconds,
            origin: origin));

    // Render-only: blast circle outline, a fill that grows with the fuse, crosshair, and a
    // flicker that quickens into the last third.
    public void Telegraph(TelegraphList t)
    {
        if (IsDead || _fired) return;
        float u = FuseFraction;
        var p = Body.Position;
        float flick = u > 0.66f ? 0.5f + 0.5f * MathF.Sin(_age * MathHelper.TwoPi * (6f + 14f * u)) : 0f;
        var hot  = Color.Lerp(new Color(255, 120, 40), Color.White, flick);
        t.Ring(p, _radius, hot * (0.55f + 0.4f * u), segments: 32, thickness: 1.5f + 1.5f * u);
        t.Ring(p, _radius * u, hot * 0.7f, segments: 28, thickness: 2f);
        for (int i = 0; i < 4; i++)
        {
            float a = i * MathHelper.PiOver2 + MathHelper.PiOver4;
            var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
            t.Line(p + d * (_radius * 0.15f), p + d * (_radius * 0.45f), hot * 0.8f, 1.5f);
        }
        t.Disc(p, 2f + 2f * u, hot);
    }
}
