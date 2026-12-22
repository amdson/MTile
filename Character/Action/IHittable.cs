using Microsoft.Xna.Framework;

namespace MTile;

// Common surface for anything that can receive damage — player, future enemies,
// destructible non-tile props. Tiles aren't IHittables: they're addressed by cell
// coords via ChunkMap.DamageCell, not by world-space hurtbox bounds.
//
// CombatSystem dispatches OnHit per (HitId, Target) — see CombatSystem.Apply.
public interface IHittable
{
    Faction Faction { get; }
    void PublishHurtboxes(HurtboxWorld world);
    // Returns the impulse actually delivered to this target (HitResult.Impulse) —
    // CombatSystem negates and scales it into the attacker's recoil inbox, so
    // Newton's third law reflects what really happened, not the authored number.
    // Implementations that ignore knockback (deflects, parries) should still
    // return hit.KnockbackImpulse so impulse-mode recoil behaves as before.
    Vector2 OnHit(in Hitbox hit, in Hurtbox myHurtbox);

    // A sticky hitbox (Hitbox.Stick) that already hit this target still covers it.
    // CombatSystem calls this instead of OnHit on those frames. A target that is stuck to
    // this HitId is carried (Hold) or let go (Release); anything else ignores it. Returns
    // true when the call released the target - a second registered hit, which earns the
    // attacker its hitstop too.
    bool OnStuck(in Hitbox hit, in Hurtbox myHurtbox) => false;

    // This entity's attack was STOPPED by a player's guard (block or parry): the attacker's
    // half of the exchange — halt momentum into the shield, apply a fast-decay bounce along
    // the hit/shield deflection angle, lock jump/dash briefly without stunning or setting
    // Helpless, and freeze for the same hitstop the blocker took. `heavyHeld`: a finisher the
    // shield was built to hold (Hitbox.GuardHolds) - least bounce, longest lock. Creatures ignore it.
    void OnGuardStopped(Vector2 incomingHitDir, Vector2 shieldNormal, float hitKnockbackDv,
                        float hitstopSeconds, bool isParry, bool heavyHeld) { }

    // Stable value identity. The combat dedupe table (HitId → set of already-hit
    // targets) keys on this, and it's what snapshots record so the table survives a
    // restore (entities may be rehydrated as fresh objects). Assigned by Simulation
    // from its deterministic id counter — players and entities draw from the same
    // sequence so ids never collide.
    EntityId Id { get; }
}
