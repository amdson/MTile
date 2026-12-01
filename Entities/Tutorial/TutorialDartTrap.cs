using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Dart trap (Plans/TUTORIAL_PLAN.md, parcel D). Teaches guard. A rooted fixture with no
// hurtbox (nothing can hit it, so it is indestructible and unstaggerable) that fires one
// TutorialDart along a fixed direction on a fixed period, whether or not anyone is there,
// so the rhythm can be learned. A glow swells at the muzzle for DartTelegraphSeconds
// before each shot.
//
// Shots fall at times  phase + n * period  (seconds since the trap spawned), n = 0, 1, ...
//
// Rollback state in EntityData.Tutorial:
//   F0 period, F1 phase offset, F2 clock (seconds alive), I0 shots fired, Home = unit direction.
public sealed class TutorialDartTrap : Entity, ITelegraphSource
{
    // ── Tuning: starting points, to be tuned by feel ────────────────────────
    public const float DefaultPeriod   = 1.6f;
    public const float TelegraphSeconds = 0.35f;
    private const float Radius         = 7f;
    private const float MuzzleOffset   = Radius + 4f;

    private readonly Vector2 _dir;
    private readonly float   _period;
    private readonly float   _phase;
    private float _clock;
    private int   _shots;

    public override EntityKind Kind => EntityKind.TutorialDartTrap;

    // pos: world centre. direction: any non-zero vector (normalised here). period: seconds
    // between shots. phase: seconds before the first shot, so neighbouring traps can be
    // staggered.
    public TutorialDartTrap(Vector2 pos, Vector2 direction, float period = DefaultPeriod, float phase = 0f)
        : base(new PhysicsBody(Polygon.CreateRegular(Radius, 8), pos), health: 1f)
    {
        _dir    = direction.LengthSquared() > 1e-6f ? Vector2.Normalize(direction) : Vector2.UnitX;
        _period = MathF.Max(0.05f, period);
        _phase  = MathF.Max(0f, phase);
        Mass    = 50f;
        Rooted  = true;
        Faction = Faction.Enemy;
        Color   = new Color(90, 200, 230);
        Sprite  = new Sprite
        {
            Pose = new Pose()
                .Ring(Vector2.Zero, Radius, Color, 10, 2f)
                .Disc(Vector2.Zero, Radius * 0.45f, new Color(40, 90, 110))
                .Line(Vector2.Zero, new Vector2(Radius + 4f, 0f), Color, 3f),
        };
        Sprite.Rotation = MathF.Atan2(_dir.Y, _dir.X);
    }

    public static TutorialDartTrap Create(Vector2 pos, Vector2 direction, float period = DefaultPeriod, float phase = 0f)
        => new(pos, direction, period, phase);

    public static TutorialDartTrap FromState(in EntityData d, Vector2 pos)
        => new(pos, d.Tutorial.Home, d.Tutorial.F0, d.Tutorial.F1);

    public Vector2 Direction => _dir;
    public Vector2 Muzzle    => Body.Position + _dir * MuzzleOffset;
    private float NextShotTime => _phase + _shots * _period;

    // Nothing can hit it.
    public override void PublishHurtboxes(HurtboxWorld world) { }

    public override void SyncSprite()
    {
        base.SyncSprite();
        if (Sprite != null) Sprite.Rotation = MathF.Atan2(_dir.Y, _dir.X);
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        _clock += dt;
        if (_clock < NextShotTime) return;
        _shots++;
        if (spawner?.HitIds == null) return;
        spawner.SpawnEntity(new TutorialDart(Muzzle, _dir * TutorialDart.Speed, spawner.HitIds.Next())
        {
            Team = Team,
        });
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.Tutorial.F0   = _period;
        s.Tutorial.F1   = _phase;
        s.Tutorial.F2   = _clock;
        s.Tutorial.I0   = _shots;
        s.Tutorial.Home = _dir;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _clock = s.Tutorial.F2;
        _shots = s.Tutorial.I0;
    }

    // The tell: a glow swelling at the muzzle in the last TelegraphSeconds before a shot.
    public void Telegraph(TelegraphList t)
    {
        float until = NextShotTime - _clock;
        if (until > TelegraphSeconds || until < 0f) return;
        float p = 1f - until / TelegraphSeconds;
        var at = Muzzle;
        t.Disc(at, 1.5f + 4f * p, new Color(150, 240, 255) * (0.3f + 0.7f * p));
        t.Ring(at, 3f + 6f * p, Color.White * (0.2f + 0.5f * p), 10, 1f);
    }
}
