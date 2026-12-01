using Microsoft.Xna.Framework;

namespace MTile;

// Rooted, unkillable pogo target for the down-air slash (Plans/TUTORIAL_PLAN.md §4).
// DownAirSlash.ApplyActionForces bounces the attacker iff CombatSystem.PeekHits(HitId) > 0,
// i.e. iff an entity's OnHit ran for that swing; the bounce height is the recoil clamped
// into [PogoSpeed, PogoMaxSpeed] (ApplyEntityPogo), so even a tiny recoil still bounces.
// The pod therefore only has to always publish a hurtbox and never die or become immune:
// it refills Health each hit and has no i-frames, so a second down-air a few frames later
// lands as well (each swing has a fresh HitId, so the per-HitId dedupe never blocks it).
//
// Rollback slots: I0 = squash frames left.
public sealed class TutorialBouncePod : Entity, ITelegraphSource
{
    // ── Starting points, tuned by feel ───────────────────────────────────────────
    private const float Radius       = 11f;
    private const int   SquashFrames = 10;
    private const float SquashAmount = 0.35f;

    private static readonly Color Rest  = new(120, 220, 140);
    private static readonly Color Flash = new(235, 255, 200);

    private int _squash;

    public override EntityKind Kind => EntityKind.TutorialBouncePod;
    public bool Squashing => _squash > 0;

    public static TutorialBouncePod Create(Vector2 pos)
        => new(new PhysicsBody(Polygon.CreateRegular(Radius, 10), pos));

    public static TutorialBouncePod FromState(in EntityData d, Vector2 pos)
        => new(new PhysicsBody(d.Polygon, pos) { Impact = d.Impact });

    private TutorialBouncePod(PhysicsBody body) : base(body, 1000f)
    {
        Faction      = Faction.Enemy;
        Rooted       = true;
        GravityScale = 0f;
        Mass         = 8f;
        Color        = Color.Transparent;   // drawn through Telegraph
        Sprite       = new Sprite { Visible = false };
    }

    public override Vector2 OnHit(in Hitbox hit, in Hurtbox hurt)
    {
        var r = base.OnHit(in hit, in hurt);
        Health  = MaxHealth;
        _squash = SquashFrames;
        return r;
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        Health = MaxHealth;
        if (_squash > 0) _squash--;
    }

    public void Telegraph(TelegraphList t)
    {
        float k = _squash / (float)SquashFrames;
        float r = Radius * (1f - SquashAmount * k);
        t.Disc(Body.Position, r, Color.Lerp(Rest, Flash, k));
        t.Ring(Body.Position, Radius + 2f, Rest * 0.6f, 16);
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.Tutorial.I0 = _squash;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _squash = s.Tutorial.I0;
    }
}
