using Microsoft.Xna.Framework;

namespace MTile;

// One pellet of the grapeshot launcher's fan (Plans/TUTORIAL_PLAN.md, parcel D). Teaches
// the barricade.
//
// Straight flight, no gravity, no terrain physics. It ENDS on the first solid tile its path
// samples and does ZERO tile damage (EntitiesOnly hitbox, Damage 0), so a single placed block
// of any material is full cover and survives. It also ends on touching a body.
//
// Hit: heavy body damage (over CombatState.GuardHoldMaxDamage, so a held guard does not
// block it: the stance breaks and most of the damage leaks) with Hitbox.GuardBreak set
// (EnemyEntity honours the flag; the player path keys on the damage number, so the number is
// what actually beats a player's guard), and a hard shove. Only a perfect-window parry
// absorbs it, and that arms no counter (it is not a weak hit).
//
// A volley shares ONE HitId across its pellets. CombatSystem dedupes per (HitId, target), so
// a volley lands once per victim however many pellets reach it.
public sealed class TutorialPellet : Projectile
{
    // ── Tuning: starting points, to be tuned by feel ────────────────────────
    public const float Speed        = 420f;
    public const float LifeSeconds  = 1.6f;
    public const float BodyDamage   = 0.9f;    // must stay > CombatState.GuardHoldMaxDamage (0.5)
    public const float Knockback    = 900f;    // impulse; dv = this / victim mass
    private const float HitHalfSize = 4f;

    private int _hitId;

    public override EntityKind Kind => EntityKind.TutorialPellet;

    public TutorialPellet(Vector2 pos, Vector2 velocity, int hitId)
        : base(new PhysicsBody(Polygon.CreateRegular(3f, 6), pos) { IgnoreTiles = true },
               health: 0.1f, lifetime: LifeSeconds, owner: Faction.Enemy)
    {
        _hitId        = hitId;
        Body.Velocity = velocity;
        Mass          = 0.4f;
        GravityScale  = 0f;
        Color         = new Color(255, 150, 60);
        Sprite        = new Sprite
        {
            Pose = new Pose()
                .Disc(Vector2.Zero, 3.5f, Color)
                .Ring(Vector2.Zero, 4.5f, new Color(255, 230, 140), 8, 1f),
        };
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.HitId = _hitId;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _hitId = s.HitId;
    }

    public override void PublishHurtboxes(HurtboxWorld world) { }

    protected override void ProjectileUpdate(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        var p = Body.Position;
        if (TutorialShot.HitsSolid(spawner?.Chunks, p, Body.Velocity, dt)) { Health = 0f; return; }

        var vel = Body.Velocity;
        var dir = vel.LengthSquared() > 0.01f ? Vector2.Normalize(vel) : Vector2.UnitX;
        var region = new BoundingBox(p.X - HitHalfSize, p.Y - HitHalfSize, p.X + HitHalfSize, p.Y + HitHalfSize);
        hitboxes?.Publish(new Hitbox(
            region, _hitId, 0f,
            dir * Knockback,
            Faction, Id, Color,
            targets: HitTargets.EntitiesOnly,
            bodyDamage: BodyDamage,
            origin: p,
            guardBreak: true,
            stunSeconds: CombatState.DefaultStunSeconds));   // 900 / 2.5 = dv 360

        if (TutorialShot.TouchesHurtableBody(this, region, spawner)) Health = 0f;
    }
}
