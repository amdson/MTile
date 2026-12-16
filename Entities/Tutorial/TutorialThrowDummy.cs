using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Weighted, grabbable body for the grab-and-throw lesson (Plans/TUTORIAL_PLAN.md §4).
// A plain Entity is already a valid grab victim: it publishes a body-bounds hurtbox of a
// non-player faction (GrabAction.PickVictim finds it via Hurtboxes.Overlapping), and
// Simulation.ResolveBody reaches any entity's PhysicsBodyComponent, which is all the grab
// ForceField and GrabThrowEntity need. No grab code is touched.
//
// Takes no damage and never dies (Health refilled every frame and on every hit). If it
// sits farther than HomeRadius from Home for LostSeconds, or falls FallDistance below
// Home, it reappears at Home at rest.
//
// Rollback slots: Home = Tutorial.Home, I0 = frames spent outside the home radius.
public sealed class TutorialThrowDummy : Entity
{
    // ── Starting points, tuned by feel ───────────────────────────────────────────
    private const float HomeRadius   = 400f;
    private const float LostSeconds  = 20f;
    private const float FallDistance = 600f;
    private const float Weight       = 1.2f;   // a touch heavier than the player so it reads as weighted

    private Vector2 _home;
    private int _lostFrames;

    public override EntityKind Kind => EntityKind.TutorialThrowDummy;
    public Vector2 Home => _home;

    public static TutorialThrowDummy Create(Vector2 pos)
        => new(new PhysicsBody(Polygon.CreateRegular(PlayerCharacter.Radius, 10), pos)
               { Impact = ImpactProfiles.Build(ImpactProfiles.Player) }, pos);

    public static TutorialThrowDummy FromState(in EntityData d, Vector2 pos)
        => new(new PhysicsBody(d.Polygon, pos) { Impact = d.Impact }, d.Tutorial.Home);

    private TutorialThrowDummy(PhysicsBody body, Vector2 home) : base(body, 1000f)
    {
        _home        = home;
        Faction      = Faction.Neutral;
        GravityScale = 1f;
        Mass         = Weight;
        Color        = new Color(220, 190, 120);
        Sprite       = new TrainingDummySprite(TrainingDummySprite.Style.Throw, PlayerCharacter.Radius * 2f, PlayerCharacter.Radius * 2f);
    }

    public override void SyncSprite()
    {
        if (Sprite is TrainingDummySprite d) d.SyncFrom(this);
        else base.SyncSprite();
    }

    public override Vector2 OnHit(in Hitbox hit, in Hurtbox hurt)
    {
        var r = base.OnHit(in hit, in hurt);
        Health = MaxHealth;
        return r;
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        Health = MaxHealth;
        var off = Body.Position - _home;
        _lostFrames = off.LengthSquared() > HomeRadius * HomeRadius ? _lostFrames + 1 : 0;
        if (_lostFrames > SimFrames.FromSeconds(LostSeconds, dt) || off.Y > FallDistance)
            ReturnHome();
    }

    private void ReturnHome()
    {
        Body.Position = _home;
        Body.Velocity = Vector2.Zero;
        _lostFrames = 0;
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.Tutorial.Home = _home;
        s.Tutorial.I0   = _lostFrames;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _home       = s.Tutorial.Home;
        _lostFrames = s.Tutorial.I0;
    }
}
