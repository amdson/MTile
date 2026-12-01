using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Tutorial crystal (Plans/TUTORIAL_PLAN.md §4, parcel B). A strike target and a SIGNAL
// SOURCE: rooted, unkillable, never knocked around. A player's attack that passes its
// filter lights it for good (SignalActive from then on). A hit that fails the filter
// "clanks": a short grey flash, nothing else.
//
// Filters, combinable, read only from existing Hitbox fields:
//   * minBodyDamage  — Hitbox.BodyDamage ≥ this (the charged-stab lesson)
//   * requireStun    — Hitbox.StunSeconds > 0   (the guard-retaliate lesson)
//   * requireLaunch  — Hitbox.LaunchDecay > 0   (the air-hammer / slam lesson)
//
// TutorialData use: Channel; Home = position; F0 = minimum body damage;
// I0 = filter flags (FlagStun | FlagLaunch); B0 = lit; I1 = clank flash frames left;
// I2 = lit flash frames left.
public sealed class TutorialCrystal : TutorialGateProp, ISignalSource
{
    // Starting points, tune by feel.
    public const float Radius          = 7f;
    public const float HitMass         = 4f;    // what the striker's recoil sees
    public const int   ClankFlashFrames = 14;
    public const int   LitFlashFrames   = 24;

    public const int FlagStun   = 1;
    public const int FlagLaunch = 2;

    public override EntityKind Kind => EntityKind.TutorialCrystal;

    public bool  Lit            => T.B0;
    public float MinBodyDamage  => T.F0;
    public bool  RequiresStun   => (T.I0 & FlagStun)   != 0;
    public bool  RequiresLaunch => (T.I0 & FlagLaunch) != 0;
    public bool  Filtered       => T.F0 > 0f || T.I0 != 0;
    // Render reads: frames left on the clank / lit flash.
    public int   ClankFlash     => T.I1;
    public int   LitFlash       => T.I2;

    int  ISignalSource.SignalChannel => T.Channel;
    bool ISignalSource.SignalActive  => T.B0;

    public TutorialCrystal(Vector2 pos, int channel, float minBodyDamage = 0f,
                           bool requireStun = false, bool requireLaunch = false)
        : base(new PhysicsBody(Polygon.CreateRegular(Radius, 4), pos))
    {
        Mass      = HitMass;
        T.Channel = channel;
        T.Home    = pos;
        T.F0      = MathF.Max(0f, minBodyDamage);
        T.I0      = (requireStun ? FlagStun : 0) | (requireLaunch ? FlagLaunch : 0);
    }

    // Centred in tile (gtx, gty). Filters as above; all off = any player hit lights it.
    public static TutorialCrystal Create(int gtx, int gty, int channel, float minBodyDamage = 0f,
                                         bool requireStun = false, bool requireLaunch = false)
        => new(new Vector2((gtx + 0.5f) * Chunk.TileSize, (gty + 0.5f) * Chunk.TileSize),
               channel, minBodyDamage, requireStun, requireLaunch);

    public static TutorialCrystal FromState(in EntityData d)
        => new(d.Tutorial.Home, d.Tutorial.Channel, d.Tutorial.F0,
               (d.Tutorial.I0 & FlagStun) != 0, (d.Tutorial.I0 & FlagLaunch) != 0);

    // Does this hit satisfy the filter? Pure.
    public bool Passes(in Hitbox hit)
    {
        if (hit.BodyDamage < T.F0) return false;
        if (RequiresStun   && !(hit.StunSeconds > 0f)) return false;
        if (RequiresLaunch && !(hit.LaunchDecay > 0f)) return false;
        return true;
    }

    public override void PublishHurtboxes(HurtboxWorld world)
        => world.Publish(new Hurtbox(Body.Bounds, Faction, Id));

    // Never takes damage or knockback; only player attacks (not grab erosion) count.
    public override Vector2 OnHit(in Hitbox hit, in Hurtbox hurt)
    {
        if (!Factions.IsPlayer(hit.Owner) || hit.GrabStrengthDamage > 0f) return Vector2.Zero;
        var res = HitResolver.Resolve(in hit, Mass, Vector2.Zero);
        LastHitDir = res.TargetDeltaV.LengthSquared() > 1e-4f ? Vector2.Normalize(res.TargetDeltaV) : hit.StrikeDir;
        LastHitImpulse = 0f;          // it does not move; no shake owed
        LastHitStopSeconds = 0f;
        HitGeneration++;
        if (Passes(in hit))
        {
            if (!T.B0) { T.B0 = true; T.I2 = LitFlashFrames; }
        }
        else T.I1 = ClankFlashFrames;
        return res.Impulse;
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (T.I1 > 0) T.I1--;
        if (T.I2 > 0) T.I2--;
    }

    // ── Render (read-only) ─────────────────────────────────────────────────────
    private static readonly Color PlainUnlit = new(70, 150, 170, 255);
    private static readonly Color DamageTint = new(220, 130, 40, 255);   // charged stab
    private static readonly Color StunTint   = new(170, 90, 230, 255);   // retaliate
    private static readonly Color LaunchTint = new(220, 60, 60, 255);    // slam / launch
    private static readonly Color LitColor   = new(255, 245, 180, 255);
    private static readonly Color ClankColor = new(200, 200, 200, 255);

    // The unlit body colour: plain cyan, or the blend of whichever filters it carries.
    public Color UnlitColor
    {
        get
        {
            if (!Filtered) return PlainUnlit;
            Vector3 sum = Vector3.Zero; int n = 0;
            if (T.F0 > 0f)      { sum += DamageTint.ToVector3(); n++; }
            if (RequiresStun)   { sum += StunTint.ToVector3();   n++; }
            if (RequiresLaunch) { sum += LaunchTint.ToVector3(); n++; }
            return new Color(sum / n);
        }
    }

    public override void Telegraph(TelegraphList t)
    {
        var c = Body.Position;
        float side = Radius * 1.41421356f;
        Color body = T.B0 ? LitColor : UnlitColor * 0.75f;
        if (T.I1 > 0) body = Color.Lerp(body, ClankColor, T.I1 / (float)ClankFlashFrames);
        t.RotatedRect(c, new Vector2(side, side), MathF.PI / 4f, body);
        t.Ring(c, Radius, T.B0 ? Color.White : UnlitColor, segments: 4, thickness: 1f);
        if (T.B0)
        {
            // Lit: a steady halo, plus a burst ring that expands on the frame it lit.
            t.Ring(c, Radius + 3f, LitColor * 0.5f, segments: 8);
            if (T.I2 > 0)
            {
                float k = 1f - T.I2 / (float)LitFlashFrames;
                t.Ring(c, Radius + 3f + k * 14f, LitColor * (1f - k), segments: 12, thickness: 2f);
            }
        }
        else if (Filtered)
        {
            // A filtered crystal wears a cage: a second, larger diamond in its tint.
            t.Ring(c, Radius + 3f, UnlitColor * 0.8f, segments: 4, thickness: 1f);
        }
        if (T.I1 > 0)
        {
            // Clank: a short grey X across it.
            var a = ClankColor * (T.I1 / (float)ClankFlashFrames);
            t.Line(c + new Vector2(-Radius, -Radius), c + new Vector2(Radius, Radius), a);
            t.Line(c + new Vector2(-Radius, Radius),  c + new Vector2(Radius, -Radius), a);
        }
    }
}
