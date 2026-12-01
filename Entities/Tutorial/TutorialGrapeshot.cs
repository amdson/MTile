using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Grapeshot launcher (Plans/TUTORIAL_PLAN.md, parcel D). Teaches the barricade. A rooted
// fixture with no hurtbox (indestructible, unstaggerable), aimed along a fixed direction.
//
// Cycle: Idle -> Windup -> (fire) -> Cooldown -> Idle.
//   * Idle only starts a windup while a living player is within `range` of the muzzle.
//   * Once begun, the windup always completes, even if everyone leaves.
//   * Fire spawns PelletCount TutorialPellets over +-FanHalfAngle, all sharing ONE HitId so
//     CombatSystem's per-(HitId, target) dedupe makes the volley land once per victim.
//   * Cooldown is long.
// The telegraph shows the whole fan it will cover, filling over the windup.
//
// Rollback state in EntityData.Tutorial:
//   F0 range, F1 clock in the current phase, I0 phase (0 idle, 1 windup, 2 cooldown),
//   Home = unit direction.
public sealed class TutorialGrapeshot : Entity, ITelegraphSource
{
    // ── Tuning: starting points, to be tuned by feel ────────────────────────
    public const int   PelletCount      = 9;
    public const float FanHalfAngle     = 20f * MathF.PI / 180f;
    public const float WindupSeconds    = 1.6f;
    public const float CooldownSeconds  = 3.5f;
    public const float DefaultRange     = 420f;
    // Reach drawn by the telegraph (a pellet flies Speed * LifeSeconds, far longer).
    private const float TelegraphReach  = 260f;
    private const float Radius          = 9f;
    private const float MuzzleOffset    = Radius + 5f;

    private enum Phase { Idle = 0, Windup = 1, Cooldown = 2 }

    private readonly Vector2 _dir;
    private readonly float   _range;
    private Phase _phase;
    private float _clock;

    public override EntityKind Kind => EntityKind.TutorialGrapeshot;

    // pos: world centre. direction: any non-zero vector (normalised here). range: a player
    // within this many px of the muzzle starts a windup.
    public TutorialGrapeshot(Vector2 pos, Vector2 direction, float range = DefaultRange)
        : base(new PhysicsBody(Polygon.CreateRegular(Radius, 8), pos), health: 1f)
    {
        _dir   = direction.LengthSquared() > 1e-6f ? Vector2.Normalize(direction) : Vector2.UnitX;
        _range = MathF.Max(1f, range);
        Mass   = 80f;
        Rooted = true;
        Faction = Faction.Enemy;
        Color  = new Color(230, 130, 50);
        Sprite = new Sprite
        {
            Pose = new Pose()
                .Ring(Vector2.Zero, Radius, Color, 10, 2.5f)
                .Disc(Vector2.Zero, Radius * 0.5f, new Color(110, 55, 20))
                .Line(Vector2.Zero, new Vector2(Radius + 5f, 0f), Color, 6f),
        };
        Sprite.Rotation = MathF.Atan2(_dir.Y, _dir.X);
    }

    public static TutorialGrapeshot Create(Vector2 pos, Vector2 direction, float range = DefaultRange)
        => new(pos, direction, range);

    public static TutorialGrapeshot FromState(in EntityData d, Vector2 pos)
        => new(pos, d.Tutorial.Home, d.Tutorial.F0);

    public Vector2 Direction => _dir;
    public Vector2 Muzzle    => Body.Position + _dir * MuzzleOffset;
    public bool    WindingUp => _phase == Phase.Windup;
    public float   WindupProgress => MathHelper.Clamp(_clock / WindupSeconds, 0f, 1f);

    public override void PublishHurtboxes(HurtboxWorld world) { }

    public override void SyncSprite()
    {
        base.SyncSprite();
        if (Sprite != null) Sprite.Rotation = MathF.Atan2(_dir.Y, _dir.X);
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        switch (_phase)
        {
            case Phase.Idle:
                if (PlayerInRange(spawner)) { _phase = Phase.Windup; _clock = 0f; }
                break;
            case Phase.Windup:
                _clock += dt;
                if (_clock >= WindupSeconds) { Fire(spawner); _phase = Phase.Cooldown; _clock = 0f; }
                break;
            case Phase.Cooldown:
                _clock += dt;
                if (_clock >= CooldownSeconds) { _phase = Phase.Idle; _clock = 0f; }
                break;
        }
    }

    // Players in the sim's fixed order; a pure function of positions.
    private bool PlayerInRange(IEntitySpawner spawner)
    {
        if (spawner == null) return false;
        var from = Muzzle;
        float r2 = _range * _range;
        foreach (var p in spawner.Players)
        {
            if (p == null || !p.IsAlive) continue;
            if (Vector2.DistanceSquared(from, p.Body.Position) <= r2) return true;
        }
        return false;
    }

    private void Fire(IEntitySpawner spawner)
    {
        if (spawner?.HitIds == null) return;
        int hitId = spawner.HitIds.Next();   // one id for the whole volley
        float baseAngle = MathF.Atan2(_dir.Y, _dir.X);
        for (int i = 0; i < PelletCount; i++)
        {
            float u = PelletCount == 1 ? 0f : (i / (float)(PelletCount - 1)) * 2f - 1f;
            float a = baseAngle + u * FanHalfAngle;
            var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
            spawner.SpawnEntity(new TutorialPellet(Muzzle, d * TutorialPellet.Speed, hitId) { Team = Team });
        }
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.Tutorial.F0   = _range;
        s.Tutorial.F1   = _clock;
        s.Tutorial.I0   = (int)_phase;
        s.Tutorial.Home = _dir;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _clock = s.Tutorial.F1;
        _phase = (Phase)s.Tutorial.I0;
    }

    // The tell: the full fan outline from the start of the windup, a wedge filling out to
    // its reach over the windup, and a swelling muzzle glow.
    public void Telegraph(TelegraphList t)
    {
        if (_phase != Phase.Windup) return;
        float p = WindupProgress;
        var from = Muzzle;
        float baseAngle = MathF.Atan2(_dir.Y, _dir.X);
        var warn = new Color(255, 90, 40);

        // Outline of everything the volley can touch: two edges and the far arc.
        foreach (float sign in new[] { -1f, 1f })
        {
            float a = baseAngle + sign * FanHalfAngle;
            t.Ray(from, a, TelegraphReach, 1f, warn * (0.35f + 0.4f * p));
        }
        t.Arc(from, TelegraphReach, baseAngle, FanHalfAngle, warn * (0.35f + 0.4f * p), 14, 1f);

        // The fill: one ray per pellet, thickening as the windup runs, plus an arc that
        // sweeps outward from the muzzle.
        for (int i = 0; i < PelletCount; i++)
        {
            float u = PelletCount == 1 ? 0f : (i / (float)(PelletCount - 1)) * 2f - 1f;
            t.Ray(from, baseAngle + u * FanHalfAngle, TelegraphReach * p, 1f + 2f * p, warn * (0.25f + 0.6f * p));
        }
        t.Arc(from, TelegraphReach * p, baseAngle, FanHalfAngle, Color.White * (0.4f + 0.5f * p), 10, 2f);
        t.Disc(from, 2f + 6f * p, new Color(255, 200, 120) * (0.4f + 0.6f * p));
    }
}
