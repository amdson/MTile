using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Free-practice training dummy: a weighted bag on a very stiff spring post. Hits knock
// the bag off its anchor by the attack's own knockback (HitResolver against Mass, the
// player's mass, so it reacts and recoils the way hitting a player does) and the spring
// whips it back — a fast, lightly under-damped wobble that settles well inside a second.
// It keeps the damage it takes (the art reads HealthFraction in stages); at zero health
// it breaks apart, stays broken for BrokenSeconds, rebuilds over RebuildSeconds and comes
// back pristine. It can be hit forever.
//
// Sim model. The entity is Rooted (no physics integration, IgnoreTiles: terrain can
// neither crush it nor shove it), and the bag's offset from the anchor is its own state,
// integrated here with the EXACT damped-oscillator step (closed form per axis), so it is
// unconditionally stable at any stiffness and any hit size — explicit Euler would blow up
// at this stiffness. Body.Position is written every Update as anchor + rest offset +
// displacement, so the hurtbox follows the bag. End stops bound the displacement, so even
// the largest launch in the game cannot carry the bag more than MaxSwing from home.
//
// The anchor is world-fixed where the dummy was placed. If the floor under it is dug out
// the dummy stays standing on its anchor (a staked post; the art draws its own base
// plate) — nothing about it reads terrain.
//
// Hitstop: a landed hit freezes the bag for the hit's hitstop frames (same ladder as
// every other target, CombatState.HitstopSecondsForHit), then the stored Δv releases.
// Hit sparks, sounds, white flash and freeze-shake come from the generic HitGeneration
// stamp channels (HitFeelSystem, GameAudio, HitFlash) like any entity.
//
// Rollback: everything that varies lives in EntityData.SpringDummy (below) plus the base
// Entity fields. Render side: Drawing/SpringDummySprite.cs, synced in SyncSprite.
public sealed class SpringDummy : Entity
{
    // ── Tuning (reasoned from the response curves, see SpringDummyTests' header) ──
    // Horizontal (bending) natural frequency and damping ratio: 4.2 Hz ⇒ ~0.24 s period;
    // ζ 0.20 ⇒ first overshoot ~53 %, |x| inside 5 % of the peak after ~0.6 s.
    public const float BendHz        = 4.2f;
    public const float BendZeta      = 0.20f;
    // Axial (compression/stretch) is stiffer and a bit more damped: a squash, not a bounce.
    public const float AxialHz       = 6.5f;
    public const float AxialZeta     = 0.30f;
    // End stops (px from home). Hitting one kills the outward velocity with a small bounce.
    public const float MaxSwing      = 26f;
    public const float MaxStretch    = 12f;   // up (negative y)
    public const float MaxSquash     = 7f;    // down (positive y)
    private const float StopBounce   = 0.25f;
    // A launching hit (Hitbox.LaunchDecay > 0) would send a free body flying; on a post
    // that reads as a much deeper bend, so its Δv is scaled up before it reaches the bag.
    public const float LaunchBend    = 1.6f;

    public const float StartHealth   = 6f;
    public const float BrokenSeconds  = 1.4f;
    public const float RebuildSeconds = 0.8f;
    // While broken Health parks just above zero so the dead sweep never takes the entity.
    private const float BrokenHealth = 1e-3f;

    // Body: the bag + post, standing on the anchor (bottom-centre of the box).
    public const float BodyW = 16f, BodyH = 32f;

    private SpringDummyData _s;

    public override EntityKind Kind => EntityKind.SpringDummy;

    public Vector2 Anchor        => _s.Anchor;
    public Vector2 Displacement  => _s.Offset;
    public Vector2 SwingVelocity => _s.Velocity;
    public bool    Broken        => _s.Broken;
    public int     BreakCount    => _s.BreakCount;
    public int     PhaseFrames   => _s.PhaseFrames;
    public bool    InHitstop     => _s.HitstopFrames > 0;
    public float   HealthFraction => _s.Broken ? 0f : MathHelper.Clamp(Health / MaxHealth, 0f, 1f);
    public static int BrokenFrames  => SimFrames.FromSeconds(BrokenSeconds, Simulation.FixedDt);
    public static int RebuildFrames => SimFrames.FromSeconds(RebuildSeconds, Simulation.FixedDt);
    // 0 while broken, ramps 0→1 across the rebuild, 1 when intact. Render reads it.
    public float RebuildProgress
        => !_s.Broken ? 1f
         : _s.PhaseFrames < BrokenFrames ? 0f
         : MathHelper.Clamp((_s.PhaseFrames - BrokenFrames) / (float)RebuildFrames, 0f, 1f);

    // `anchor` = the floor point the post stands on (bottom-centre).
    public SpringDummy(Vector2 anchor)
        : base(new PhysicsBody(Polygon.CreateRectangle(BodyW, BodyH), anchor + RestOffset), StartHealth)
    {
        _s.Anchor    = anchor;
        Rooted       = true;
        GravityScale = 0f;
        Mass         = HitResolver.ReferenceMass;   // hits it like a player
        Faction      = Faction.Neutral;
        Color        = new Color(196, 160, 104);
        Sprite       = new SpringDummySprite();
    }

    // Standing on top of floor row `floorGty` at column `gtx` (global tiles).
    public static SpringDummy OnTile(int gtx, int floorGty)
        => new(new Vector2((gtx + 0.5f) * Chunk.TileSize, floorGty * Chunk.TileSize));

    private static readonly Vector2 RestOffset = new(0f, -BodyH * 0.5f);

    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (!_s.Broken) base.PublishHurtboxes(world);
    }

    public override Vector2 OnHit(in Hitbox hit, in Hurtbox _)
    {
        if (_s.Broken) return Vector2.Zero;
        var res = HitResolver.Resolve(in hit, Mass, _s.Velocity);
        _s.Velocity += res.TargetDeltaV * (hit.LaunchDecay > 0f ? LaunchBend : 1f);

        LastHitStopSeconds = CombatState.HitstopSecondsForHit(in hit);
        if (LastHitStopSeconds > 0f)
        {
            int frames = SimFrames.FromSeconds(LastHitStopSeconds, Simulation.FixedDt);
            if (frames > _s.HitstopFrames) _s.HitstopFrames = frames;
        }
        LastHitDir = res.TargetDeltaV.LengthSquared() > 1e-4f
            ? Vector2.Normalize(res.TargetDeltaV)
            : hit.StrikeDir;
        LastHitImpulse = res.TargetDeltaV.Length();
        HitGeneration++;

        Health -= hit.BodyDamage;
        if (Health <= 0f) Break();
        return res.Impulse;
    }

    // Sticky attacks just knock it like any hit: there is no body to carry.
    public override bool OnStuck(in Hitbox hit, in Hurtbox hurt) => false;

    private void Break()
    {
        _s.Broken      = true;
        _s.PhaseFrames = 0;
        _s.BreakCount++;
        _s.Offset      = Vector2.Zero;
        _s.Velocity    = Vector2.Zero;
        _s.HitstopFrames = 0;
        Health         = BrokenHealth;
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (_s.Broken)
        {
            if (++_s.PhaseFrames >= BrokenFrames + RebuildFrames)
            {
                _s.Broken      = false;
                _s.PhaseFrames = 0;
                Health         = MaxHealth;
            }
        }
        else if (_s.HitstopFrames > 0) _s.HitstopFrames--;
        else
        {
            StepAxis(ref _s.Offset.X, ref _s.Velocity.X, BendHz,  BendZeta,  dt);
            StepAxis(ref _s.Offset.Y, ref _s.Velocity.Y, AxialHz, AxialZeta, dt);
            Stop(ref _s.Offset.X, ref _s.Velocity.X, -MaxSwing,   MaxSwing);
            Stop(ref _s.Offset.Y, ref _s.Velocity.Y, -MaxStretch, MaxSquash);
            // Below a hair, snap to rest so an idle dummy is bit-exactly still.
            if (_s.Offset.LengthSquared() < 1e-4f && _s.Velocity.LengthSquared() < 1e-2f)
            {
                _s.Offset   = Vector2.Zero;
                _s.Velocity = Vector2.Zero;
            }
        }
        Body.Position = _s.Anchor + RestOffset + _s.Offset;
    }

    // Exact step of x'' + 2ζω x' + ω² x = 0 over dt (under-damped closed form).
    public static void StepAxis(ref float x, ref float v, float hz, float zeta, float dt)
    {
        float w  = MathHelper.TwoPi * hz;
        float wd = w * MathF.Sqrt(1f - zeta * zeta);
        float e  = MathF.Exp(-zeta * w * dt);
        float c  = MathF.Cos(wd * dt), s = MathF.Sin(wd * dt);
        float x0 = x, v0 = v;
        x = e * (x0 * c + (v0 + zeta * w * x0) / wd * s);
        v = e * (v0 * c - (zeta * w * v0 + w * w * x0) / wd * s);
    }

    private static void Stop(ref float x, ref float v, float lo, float hi)
    {
        if (x > hi) { x = hi; if (v > 0f) v = -v * StopBounce; }
        else if (x < lo) { x = lo; if (v < 0f) v = -v * StopBounce; }
    }

    public override void SyncSprite()
    {
        if (Sprite is SpringDummySprite s) s.SyncFrom(this);
        else base.SyncSprite();
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.SpringDummy = _s;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _s = s.SpringDummy;
    }
}

// Rollback block for SpringDummy (EntityData.SpringDummy).
public struct SpringDummyData
{
    public Vector2 Anchor;        // world-fixed floor point the post stands on
    public Vector2 Offset;        // bag displacement from rest (px)
    public Vector2 Velocity;      // bag velocity relative to the anchor (px/s)
    public int     HitstopFrames; // frames the bag stays frozen after a hit
    public bool    Broken;        // destroyed: no hurtbox, counting down to rebuild
    public int     PhaseFrames;   // frames since the break (broken, then rebuilding)
    public int     BreakCount;    // breaks so far (keys the render/audio break edge)
}
