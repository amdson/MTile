namespace MTile;

// Configures a PhysicsBody's impact mass and rebound behavior against solid tiles.
// Null on a body (the default) means the body has no impact mass / rebound tuning.
// PhysicsWorld reads Mass (for ImpactSpringField impulse transfer) and
// BounceRestitution / BounceImpulseThreshold at collision impulse sites.
public sealed class ImpactDamage
{
    // Converts the body's normal-velocity change at impact into impulse magnitude.
    // Independent of Entity.Mass (which is for knockback accounting) so this stays
    // a physics-internal concern and PhysicsWorld doesn't reach back into Entity.
    public float Mass = 1f;

    // Coefficient of restitution for hard impacts against tiles that DON'T break.
    // 0 (default) = stick (legacy behavior: relative normal velocity zeroed).
    // 1 = perfect elastic. Stays inert below BounceImpulseThreshold so a body
    // settling to rest doesn't quiver. See PhysicsWorld.ResolveChunkCollisions{,Swept}.
    public float BounceRestitution     = 0f;
    public float BounceImpulseThreshold = 200f;
}
