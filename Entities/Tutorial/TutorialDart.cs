using Microsoft.Xna.Framework;

namespace MTile;

// The dart trap's shot (Plans/TUTORIAL_PLAN.md, parcel D). Teaches guard.
//
// Flies straight at a fixed speed, no gravity, no terrain physics (IgnoreTiles): it ENDS on
// the first solid tile its path samples, doing nothing to it (EntitiesOnly hitbox, Damage 0,
// so zero tile damage), and ENDS on touching a body it can hurt (the touch test is the same
// overlap + faction gate CombatSystem applies, as SpitProjectile does it).
//
// Hit: body damage under CombatState.GuardHoldMaxDamage, so a held guard BLOCKS it (chip only,
// no hitstun, stance stays up). It is NOT a heavy, so a perfect-window parry arms the counter
// (ResolveGuard charges GuardRetaliate for any hit with BodyDamage <= GuardChargeMaxDamage).
// Unguarded it takes real health and shoves the victim a little along the flight.
//
// State: HitId rides EntityData.HitId; the velocity rides the body; Age/Lifetime ride the
// Projectile base. Nothing else varies, so the kind alone carries it through a rehydrate.
public sealed class TutorialDart : Projectile
{
    // ── Tuning: starting points, to be tuned by feel ────────────────────────
    public const float Speed        = 260f;
    public const float LifeSeconds  = 5f;
    public const float BodyDamage   = 0.45f;   // must stay <= CombatState.GuardHoldMaxDamage (0.5)
    public const float Knockback    = 260f;    // impulse; dv = this / victim mass
    private const float HitHalfSize = 3.5f;

    private int _hitId;

    public override EntityKind Kind => EntityKind.TutorialDart;

    public TutorialDart(Vector2 pos, Vector2 velocity, int hitId)
        : base(new PhysicsBody(Polygon.CreateRegular(3f, 6), pos) { IgnoreTiles = true },
               health: 0.1f, lifetime: LifeSeconds, owner: Faction.Enemy)
    {
        _hitId        = hitId;
        Body.Velocity = velocity;
        Mass          = 0.4f;
        GravityScale  = 0f;
        Color         = new Color(120, 230, 255);
        Sprite        = new Sprite
        {
            Pose = new Pose()
                .Disc(Vector2.Zero, 3f, Color)
                .Ring(Vector2.Zero, 4f, Color.White, 8, 1f),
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

    // No hurtbox, so nothing can deflect it: only a guard answers a dart.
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
            origin: p));

        if (TutorialShot.TouchesHurtableBody(this, region, spawner)) Health = 0f;
    }
}

// Shared by the dart and the pellet.
internal static class TutorialShot
{
    // True when the point, its midpoint to next frame, or next frame's point is inside a
    // solid tile. Samples are < one tile apart at these speeds (tile 11 px, <= 8 px/frame).
    public static bool HitsSolid(ChunkMap chunks, Vector2 p, Vector2 vel, float dt)
    {
        if (chunks == null) return false;
        var step = vel * dt;
        return TileQuery.IsSolidAt(chunks, p.X, p.Y)
            || TileQuery.IsSolidAt(chunks, p.X + step.X * 0.5f, p.Y + step.Y * 0.5f)
            || TileQuery.IsSolidAt(chunks, p.X + step.X, p.Y + step.Y);
    }

    // CombatSystem's entity-hit gate restated against this frame's published hurtboxes.
    public static bool TouchesHurtableBody(Entity self, BoundingBox region, IEntitySpawner spawner)
    {
        var hurtboxes = spawner?.Hurtboxes;
        if (hurtboxes == null) return false;
        foreach (var hb in hurtboxes.All)
        {
            if (hb.Target == self.Id) continue;
            if (hb.Owner == self.Faction)
            {
                bool acrossTeams = self.Faction == Faction.Enemy
                                   && spawner.Resolve(hb.Target) is Entity e && e.Team != self.Team;
                if (!acrossTeams) continue;
            }
            if (spawner.Coop && Factions.IsPlayer(self.Faction) && Factions.IsPlayer(hb.Owner)) continue;
            if (!HitboxWorld.Overlaps(hb.Region, region)) continue;
            return true;
        }
        return false;
    }
}
