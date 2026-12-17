using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Player-summoned Minecraft-style timed explosive (RMB -> LMB in open air).
//
// Lifecycle:
//   * Appears and charges in the player's hands during TntSummonAction, then detaches as
//     this live physics body with a small mouse-aimed initial toss velocity.
//   * Falls immediately under world gravity and rests on solid floors/ledges.
//   * Heavy and sluggish: Mass exceeds the player's (7.5 vs 2.5), paired with high air
//     resistance and strong ground friction so either player's moves can bat it around,
//     but only fairly weakly.
//   * Faction.Neutral hurtbox accepts hits from BOTH players and enemies without dying
//     early — attacks shove it around and flash it, while the fuse keeps ticking.
//   * Pulses white ominously at an accelerating tempo (and swells right before detonation)
//     until FuseSeconds elapses, then carves a large circular terrain crater and publishes
//     Faction.Hazard blast hitboxes that hurt and launch BOTH players (friendly fire on)
//     as well as enemies and neighbouring TNTs.
//
// Rollback: every mutable field (fuse age, duration, charge level, summoner id, hit id,
// detonated flag) round-trips through EntityData + BodyStateComp.
public sealed class TntExplosive : Entity, ITelegraphSource
{
    public const float HalfSize              = 7.5f;    // 15×15 px chunky block
    public const float DefaultFuseSeconds    = 2.8f;    // ominous multi-second fuse
    public const float ExplosiveMass         = 7.5f;    // 3× player mass (2.5) — resists knockback
    public const float ExplosiveQuadDrag     = 0.007f;  // 14× player quadratic drag
    public const float ExplosiveLinearAirDrag = 1.8f;   // 1/s horizontal damping in air
    public const float ExplosiveFrictionScale = 0.55f;  // ~4.6× enemy friction (stops quickly on ground)
    // Multiplier applied to resolved knockback Δv so even high-StrikeMass / MinLaunch moves
    // only push the heavy explosive weakly compared to launching a player.
    public const float KnockbackDamp         = 0.65f;

    // ── Charge-scaled detonation power (Charge ∈ [0, 1]) ────────────────────────
    public const float MinBlastRadius        = 56f;     // ~5.1 tiles uncharged
    public const float MaxBlastRadius        = 92f;     // ~8.4 tiles fully charged
    public const float MinBodyDamage         = 1.6f;    // out of 5 HP uncharged (> ChargedBlast 1.5)
    public const float MaxBodyDamage         = 3.0f;    // 60% of a player's HP bar at full charge
    public const float OuterRimDamageScale   = 0.75f;   // outer ring [0.65R..1.0R] damage factor
    public const float MinBlastKnockback     = 540f;    // impulse (px/s · mass-units)
    public const float MaxBlastKnockback     = 960f;
    public const float MinCraterCoreDamage   = 32f;     // clears Stone (12 HP) across the crater
    public const float MaxCraterCoreDamage   = 48f;
    public const float MinCraterRimDamage    = 14f;
    public const float MaxCraterRimDamage    = 20f;
    public const float BlastLaunchDecay      = 320f;
    public const float BlastStunSeconds      = 0.25f;
    public const float BlastHitstunSeconds   = 0.50f;
    private const int  RingSegments          = 12;
    private const float IndestructibleHp     = 1000f;

    private int      _hitId;
    private float    _age;
    private float    _fuseSeconds;
    private float    _charge;
    private bool     _detonated;
    private EntityId _ownerId;

    public override EntityKind Kind => EntityKind.TntExplosive;

    // Read-only sim queries for bots, HUD/telegraphs, and tests.
    public float    FuseElapsed   => _age;
    public float    FuseDuration  => _fuseSeconds;
    public float    FuseRemaining => MathF.Max(0f, _fuseSeconds - _age);
    public float    FuseFraction  => _fuseSeconds > 1e-4f ? MathHelper.Clamp(_age / _fuseSeconds, 0f, 1f) : 1f;
    public float    Charge        => _charge;
    public float    BlastRadius   => BlastRadiusForCharge(_charge);
    public bool     Detonated     => _detonated;
    public EntityId OwnerId       => _ownerId;

    public static float BlastRadiusForCharge(float charge)
        => MathHelper.Lerp(MinBlastRadius, MaxBlastRadius, MathHelper.Clamp(charge, 0f, 1f));

    public static float BodyDamageForCharge(float charge)
        => MathHelper.Lerp(MinBodyDamage, MaxBodyDamage, MathHelper.Clamp(charge, 0f, 1f));

    public static float BlastKnockbackForCharge(float charge)
        => MathHelper.Lerp(MinBlastKnockback, MaxBlastKnockback, MathHelper.Clamp(charge, 0f, 1f));

    public TntExplosive(Vector2 pos, Vector2 initialVelocity, int hitId, float charge,
                        EntityId ownerId = default, float fuseSeconds = DefaultFuseSeconds)
        : base(new PhysicsBody(Polygon.CreateRectangle(HalfSize * 2f, HalfSize * 2f), pos)
        {
            Velocity       = initialVelocity,
            QuadraticDrag  = ExplosiveQuadDrag,
            FrictionScale  = ExplosiveFrictionScale,
            FluidResponse  = FluidResponse.Standard,
            IgnoreTiles    = false,
        }, health: IndestructibleHp)
    {
        _hitId       = hitId;
        _charge      = MathHelper.Clamp(charge, 0f, 1f);
        _fuseSeconds = fuseSeconds > 0f ? fuseSeconds : DefaultFuseSeconds;
        _ownerId     = ownerId;
        Mass         = ExplosiveMass;
        GravityScale = 1f;
        // Neutral so BOTH P1 and P2 (plus enemies) can hit the live explosive around.
        Faction      = Faction.Neutral;
        // Drawn through Telegraph for crisp pulsing Minecraft-style block visuals;
        // BlobShadowRenderer still casts a shadow from Body.Polygon.
        Color        = Color.Transparent;
        Sprite       = new Sprite { Visible = false };
    }

    public static TntExplosive FromState(in EntityData d, Vector2 pos, Vector2 vel)
        => new(pos, vel, d.HitId, d.ProjDamage, d.LinkedId, d.Lifetime > 0f ? d.Lifetime : DefaultFuseSeconds);

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.HitId      = _hitId;
        s.Age        = _age;
        s.Lifetime   = _fuseSeconds;
        s.ProjDamage = _charge;
        s.Exploded   = _detonated;
        s.LinkedId   = _ownerId;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _hitId       = s.HitId;
        _age         = s.Age;
        _fuseSeconds = s.Lifetime > 0f ? s.Lifetime : DefaultFuseSeconds;
        _charge      = MathHelper.Clamp(s.ProjDamage, 0f, 1f);
        _detonated   = s.Exploded;
        _ownerId     = s.LinkedId;
    }

    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (IsDead || _detonated) return;
        base.PublishHurtboxes(world);
    }

    // Either player (or an enemy / another TNT blast) can knock the live explosive around,
    // but only weakly — it never dies early from HP damage and never bounces like a beach ball.
    public override Vector2 OnHit(in Hitbox hit, in Hurtbox hb)
    {
        if (IsDead || _detonated || hit.Source == Id) return Vector2.Zero;

        var res = HitResolver.Resolve(in hit, KnockbackMass, Body.Velocity);
        // Scale down MinLaunch-dominated light touches as well as heavy blows so the TNT
        // consistently reads as heavier and harder to punt than a player.
        var dv = res.TargetDeltaV * KnockbackDamp;
        if (hit.Mode == KnockbackMode.Collision && hit.MinLaunch > 0f)
        {
            float ms = MathF.Max(hit.StrikeMass, 1e-4f);
            float u  = MathF.Max(0f, Vector2.Dot(hit.StrikeVelocity - Body.Velocity, hit.StrikeDir));
            float rawCollisionDv = (1f + hit.Restitution) * (ms / (ms + KnockbackMass)) * u;
            if (rawCollisionDv < hit.MinLaunch)
            {
                float floorCap = hit.MinLaunch * (HitResolver.ReferenceMass / MathF.Max(KnockbackMass, 0.1f));
                dv = hit.StrikeDir * MathF.Max(rawCollisionDv, floorCap) * KnockbackDamp;
            }
        }

        // Route through base.OnHit with a 0-damage Impulse proxy so hitstop body-hold
        // stashing, HitGeneration (white hit-flash & audio), and LastHitDir/Impulse all
        // behave identically without damaging HP, triggering sticky-carry, or bouncing.
        var heavyHit = new Hitbox(
            hit.Region, hit.HitId,
            damage: 0f,
            knockbackImpulse: dv * KnockbackMass,
            owner: hit.Owner,
            source: hit.Source,
            bodyDamage: 0f,
            mode: KnockbackMode.Impulse,
            hitstopSecondsOverride: CombatState.HitstopSecondsForHit(in hit),
            sweetSpot: hit.SweetSpot);
        base.OnHit(in heavyHit, in hb);
        return res.Impulse;
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (IsDead) return;

        // High linear air resistance on horizontal motion so knocks die out quickly in mid-air
        // while gravity still pulls the block down decisively like Minecraft TNT.
        if (Body.Constraints.Count == 0 && MathF.Abs(Body.Velocity.X) > 1e-3f)
            Body.Velocity.X /= 1f + ExplosiveLinearAirDrag * dt;

        _age += dt;
        if (_age < _fuseSeconds || _detonated) return;

        Detonate(hitboxes, spawner);
        Health = 0f;
    }

    private void Detonate(HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        _detonated = true;
        var   center   = Body.Position;
        float radius   = BlastRadius;
        float bodyDmg  = BodyDamageForCharge(_charge);
        float rimDmg   = bodyDmg * OuterRimDamageScale;
        float kb       = BlastKnockbackForCharge(_charge);
        float coreTile = MathHelper.Lerp(MinCraterCoreDamage, MaxCraterCoreDamage, _charge);
        float rimTile  = MathHelper.Lerp(MinCraterRimDamage, MaxCraterRimDamage, _charge);

        // 1. Carve terrain first so line-of-sight body hitboxes propagate cleanly through the
        //    newly opened crater (while still blocked by indestructible Hardened walls).
        Crater(spawner?.Chunks, center, radius, coreTile, rimTile, _charge);

        // 2. Publish Faction.Hazard hitboxes so BOTH players (including the summoner),
        //    enemies, and neighboring Neutral TNTs are damaged and launched outward.
        //    All boxes share _hitId: CombatSystem dedupes per victim in publish order
        //    (core -> inner ring -> outer rim), so close targets always take full damage.
        if (hitboxes != null)
        {
            float coreHalf = MathF.Max(18f, radius * 0.34f);
            PublishBlastBox(hitboxes, center, coreHalf, bodyDmg, new Vector2(0f, -kb), center);

            float innerDist = radius * 0.50f;
            float innerHalf = MathF.Max(Chunk.TileSize, MathF.PI * innerDist / RingSegments * 1.15f);
            for (int i = 0; i < RingSegments; i++)
            {
                float a   = i * MathHelper.TwoPi / RingSegments;
                var   dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                // Bias knockback slightly upward on ground-level hits so explosions pop victims up.
                var   kbDir = Vector2.Normalize(dir + new Vector2(0f, -0.25f));
                PublishBlastBox(hitboxes, center + dir * innerDist, innerHalf, bodyDmg, kbDir * kb, center);
            }

            float outerDist = radius * 0.84f;
            float outerHalf = MathF.Max(Chunk.TileSize, MathF.PI * outerDist / RingSegments * 1.1f);
            for (int i = 0; i < RingSegments; i++)
            {
                float a   = (i + 0.5f) * MathHelper.TwoPi / RingSegments;
                var   dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                var   kbDir = Vector2.Normalize(dir + new Vector2(0f, -0.20f));
                PublishBlastBox(hitboxes, center + dir * outerDist, outerHalf, rimDmg, kbDir * (kb * 0.82f), center);
            }
        }

        // Presentation (blast particles + shockwave + camera shake + ChargedBlast audio).
        spawner?.NotifyChargedBlast(Id, center, radius);
    }

    private void PublishBlastBox(HitboxWorld hitboxes, Vector2 at, float half,
                                 float bodyDamage, Vector2 knockback, Vector2 origin)
    {
        hitboxes.Publish(new Hitbox(
            new BoundingBox(at.X - half, at.Y - half, at.X + half, at.Y + half),
            _hitId,
            damage: bodyDamage,
            knockbackImpulse: knockback,
            owner: Faction.Hazard,
            source: Id,
            debugColor: Color.OrangeRed,
            targets: HitTargets.EntitiesOnly,
            bodyDamage: bodyDamage,
            hitstunSecondsOverride: BlastHitstunSeconds,
            hitstopSecondsOverride: CombatState.HeavyHitstopSeconds,
            origin: origin,
            launchDecay: BlastLaunchDecay,
            launchImpactMass: 2.0f,
            stunSeconds: BlastStunSeconds,
            sweetSpot: _charge >= 0.85f));
    }

    // Row-major deterministic crater carving through DamageCellStack with outward blast direction
    // and high intensity so directional debris + shockwave VFX fire automatically.
    internal static void Crater(ChunkMap chunks, Vector2 center, float radius,
                               float coreDamage, float rimDamage, float charge)
    {
        if (chunks == null) return;
        int gtx0 = (int)MathF.Floor((center.X - radius) / Chunk.TileSize);
        int gtx1 = (int)MathF.Floor((center.X + radius) / Chunk.TileSize);
        int gty0 = (int)MathF.Floor((center.Y - radius) / Chunk.TileSize);
        int gty1 = (int)MathF.Floor((center.Y + radius) / Chunk.TileSize);
        for (int gtx = gtx0; gtx <= gtx1; gtx++)
        for (int gty = gty0; gty <= gty1; gty++)
        {
            var cell = new Vector2(gtx * Chunk.TileSize + Chunk.TileSize * 0.5f,
                                   gty * Chunk.TileSize + Chunk.TileSize * 0.5f);
            var   delta = cell - center;
            float dist  = delta.Length();
            if (dist > radius) continue;
            float u   = dist / radius;
            var   dir = dist > 1e-3f ? delta / dist : new Vector2(0f, -1f);
            float dmg = MathHelper.Lerp(coreDamage, rimDamage, u);
            float intensity = MathHelper.Lerp(1.15f + 0.20f * charge, 0.82f + 0.15f * charge, u);
            // Top block first, leftover carrying on: leaves never shield what is behind them.
            chunks.DamageCellStack(gtx, gty, dmg, dir, intensity);
        }
    }

    // ── Visuals (abstract block-style pinecone with glowing spore crevices + white flash) ─
    private readonly record struct BractSpec(float X, float Y, float FlareX, float FlareY, float Diag, int Tier);
    private readonly record struct SporeWispSpec(float Ox, float Oy, float PhaseOffset, float Sway, float Rise, float Size);

    // Staggered diamond pinecone bracts (1 - 2 - 3 - 2 - 1), upright ovoid fitting inside [-0.50s, +0.50s].
    private static readonly BractSpec[] PineconeBracts =
    {
        new( 0.00f,  0.28f,  0.00f,  0.20f, 0.22f, 2), // bottom base tip
        new(-0.17f,  0.15f, -0.65f,  0.10f, 0.25f, 2), // lower-left
        new( 0.17f,  0.15f,  0.65f,  0.10f, 0.25f, 2), // lower-right
        new(-0.26f, -0.02f, -0.95f,  0.00f, 0.26f, 1), // belly-left
        new( 0.26f, -0.02f,  0.95f,  0.00f, 0.26f, 1), // belly-right
        new( 0.00f, -0.01f,  0.00f,  0.00f, 0.28f, 0), // belly-center
        new(-0.16f, -0.19f, -0.65f, -0.12f, 0.25f, 1), // shoulder-left
        new( 0.16f, -0.19f,  0.65f, -0.12f, 0.25f, 1), // shoulder-right
        new( 0.00f, -0.33f,  0.00f, -0.20f, 0.22f, 0), // crown apex
    };

    private static readonly (Color Base, Color Highlight, Color Shadow)[] BractPalette =
    {
        (new Color(148, 94, 54), new Color(202, 150, 94), new Color(76, 44, 26)), // 0: front/crown warm cedar
        (new Color(118, 72, 42), new Color(168, 118, 72), new Color(64, 36, 22)), // 1: side/shoulder bark
        (new Color( 96, 56, 34), new Color(140,  94, 56), new Color(56, 32, 20)), // 2: lower shadow umber
    };

    private static readonly Vector2[] PrimarySporePockets =
    {
        new(-0.125f, -0.105f),
        new( 0.125f, -0.105f),
        new(-0.125f,  0.085f),
        new( 0.125f,  0.085f),
    };

    private static readonly Vector2[] SecondarySporePockets =
    {
        new(0f, -0.245f),
        new(0f,  0.195f),
    };

    private static readonly SporeWispSpec[] CrownSporeWisps =
    {
        new(-0.38f, -0.14f, 0.00f,  0.09f, 0.44f, 0.092f),
        new( 0.40f, -0.06f, 0.24f, -0.10f, 0.42f, 0.086f),
        new(-0.20f, -0.40f, 0.51f,  0.08f, 0.46f, 0.082f),
        new( 0.24f, -0.36f, 0.76f, -0.08f, 0.44f, 0.088f),
        new( 0.00f, -0.50f, 0.38f,  0.07f, 0.38f, 0.076f),
    };

    public void Telegraph(TelegraphList t)
    {
        if (IsDead || _detonated) return;

        float u = FuseFraction;
        // Continuous accelerating pulse frequency: 2 Hz at spawn -> 12 Hz right before detonation.
        float phase = MathHelper.TwoPi * _fuseSeconds * (2.0f * u + (10.0f / 3.0f) * u * u * u);
        float wave  = 0.5f + 0.5f * MathF.Sin(phase);
        // Sharpen into crisp Minecraft-style white blink beats that dominate near detonation.
        float whitePulse = MathHelper.Clamp(MathF.Pow(wave, 1.8f) * (0.68f + 0.32f * u), 0f, 1f);
        if (u > 0.90f)
            whitePulse = MathF.Max(whitePulse, (u - 0.90f) / 0.10f);

        // Swell slightly right before exploding (classic TNT inflation tell).
        float chargeScale = MathHelper.Lerp(0.90f, 1.12f, _charge);
        float swell = u > 0.80f ? 1f + 0.30f * MathF.Pow((u - 0.80f) / 0.20f, 1.6f) : 1f;
        float size  = HalfSize * 2f * chargeScale * swell;

        var pos = Body.Position;

        // Subtle spore-gold danger-radius ring that pulses bright white as detonation approaches.
        float ringAlpha = MathHelper.Lerp(0.10f, 0.48f, u * u) + 0.14f * whitePulse * u;
        var   ringCol   = Color.Lerp(new Color(246, 198, 72), Color.White, whitePulse * 0.70f);
        t.Ring(pos, BlastRadius, ringCol * ringAlpha, segments: 28, thickness: MathHelper.Lerp(1.0f, 2.2f, u));

        // Draw the stylized blocky pinecone explosive + glowing spore crevices + white pulse.
        DrawTntBlock(t, pos, size, whitePulse, _charge, _age);
    }

    // Preserve rich warm chestnut bark tone at low pulse while surging cleanly into
    // blinding incandescent white on strong detonation-warning beats.
    private static Color BarkFlash(Color baseCol, float w)
    {
        var   warm   = Color.Lerp(baseCol, new Color(242, 184, 88), MathHelper.Clamp(w * 0.62f, 0f, 1f));
        float t      = MathHelper.Clamp((w - 0.30f) / 0.65f, 0f, 1f);
        float smooth = t * t * (3f - 2f * t);
        return Color.Lerp(warm, Color.White, smooth);
    }

    // Shared renderer used by both the live entity and TntSummonAction (while held in hands)
    // so the explosive looks identical from creation through charge, release, and fuse.
    // Built with floating-point RotatedRect primitives for crisp sub-pixel symmetry in block style.
    internal static void DrawTntBlock(TelegraphList t, Vector2 center, float size,
                                      float whitePulse, float charge, float clockSeconds)
    {
        float s    = size;
        float half = s * 0.5f;
        float w    = MathHelper.Clamp(whitePulse, 0f, 1f);
        float ch   = MathHelper.Clamp(charge, 0f, 1f);
        float heat = MathHelper.Clamp(ch * 0.52f + w * 0.72f, 0f, 1f);

        // Warm dark sepia ink contour (matching ChunkRenderer's ink-and-wash woodland style).
        float outline = MathF.Max(1.0f, s * 0.072f);
        float inkT    = MathHelper.Clamp((w - 0.32f) / 0.68f, 0f, 1f);
        var   inkCol  = Color.Lerp(new Color(44, 28, 20), new Color(255, 248, 228), inkT * 0.80f);

        // Luminous botanical spore-pollen interior (warm ochre-gold -> radiant cream-white).
        var sporeBase = Color.Lerp(new Color(224, 174, 52), new Color(255, 228, 96), ch);
        var sporeSeam = Color.Lerp(sporeBase, Color.White, MathHelper.Clamp(w * 0.90f + heat * 0.16f, 0f, 1f));

        // Serotinous scale flare: woody bracts pull gently outward as charge/pulse builds,
        // widening the glowing spore pockets inside the cone.
        float flare = heat * 0.036f;

        // 1. Warm sepia ink outer silhouette (compact woody stem + scalloped diamond cone).
        var   stemPos = new Vector2(center.X, center.Y - s * 0.48f);
        float stemW   = s * 0.13f;
        float stemH   = s * 0.14f;
        t.RotatedRect(stemPos, new Vector2(stemW + outline * 1.85f, stemH + outline * 1.65f), 0f, inkCol);

        for (int i = 0; i < PineconeBracts.Length; i++)
        {
            var   b  = PineconeBracts[i];
            var   p  = new Vector2(center.X + (b.X + b.FlareX * flare) * s,
                                   center.Y + (b.Y + b.FlareY * flare) * s);
            float ds = b.Diag * s + outline * 1.85f;
            t.RotatedRect(p, new Vector2(ds, ds), MathHelper.PiOver4, inkCol);
        }

        // 2. Glowing spore core tucked cleanly inside the silhouette.
        var corePos = new Vector2(center.X, center.Y - s * 0.01f);
        t.RotatedRect(corePos, new Vector2(s * 0.50f, s * 0.50f), MathHelper.PiOver4, sporeSeam);
        t.RotatedRect(corePos, new Vector2(s * 0.34f, s * 0.56f), 0f,                 sporeSeam);

        // 3. Woody stem nub perched atop the crown.
        t.RotatedRect(new Vector2(stemPos.X, stemPos.Y + s * 0.01f),
                      new Vector2(stemW, stemH), 0f, BarkFlash(new Color(96, 58, 34), w));
        t.RotatedRect(new Vector2(stemPos.X, stemPos.Y - stemH * 0.25f),
                      new Vector2(stemW * 0.80f, stemH * 0.34f), 0f, BarkFlash(new Color(152, 108, 68), w));

        // 4. Overlapping chunky geometric diamond bracts (cedar/chestnut/umber volume shading).
        float bractShrink = 1f - 0.16f * heat;
        for (int i = 0; i < PineconeBracts.Length; i++)
        {
            var b   = PineconeBracts[i];
            var p   = new Vector2(center.X + (b.X + b.FlareX * flare) * s,
                                  center.Y + (b.Y + b.FlareY * flare) * s);
            var pal = BractPalette[b.Tier];
            float ds = b.Diag * s * bractShrink;

            // Overlapping underside shadow lip
            t.RotatedRect(new Vector2(p.X, p.Y + s * 0.022f),
                          new Vector2(ds * 1.02f, ds * 1.02f), MathHelper.PiOver4, BarkFlash(pal.Shadow, w * 0.92f));
            // Main woody diamond bract
            t.RotatedRect(p, new Vector2(ds, ds), MathHelper.PiOver4, BarkFlash(pal.Base, w));
            // Crisp blocky top-edge sunlit woody ridge
            t.RotatedRect(new Vector2(p.X, p.Y - ds * 0.19f),
                          new Vector2(ds * 0.60f, ds * 0.40f), 0f, BarkFlash(pal.Highlight, w));
        }

        // 5. Glowing spore-pollen pockets nestled in the bract crevices.
        float pipMain = s * (0.056f + 0.044f * heat);
        float pipSub  = s * (0.040f + 0.032f * heat);
        var   pipHalo = Color.Lerp(new Color(236, 198, 62), new Color(255, 244, 152), heat);
        var   pipCore = Color.Lerp(new Color(255, 242, 148), Color.White, MathHelper.Clamp(w * 0.85f + ch * 0.35f, 0f, 1f));
        float haloA   = 0.55f + 0.35f * heat;

        for (int i = 0; i < PrimarySporePockets.Length; i++)
        {
            var pp = center + PrimarySporePockets[i] * s;
            t.RotatedRect(pp, new Vector2(pipMain * 1.38f, pipMain * 1.38f), MathHelper.PiOver4, pipHalo * haloA);
            t.RotatedRect(pp, new Vector2(pipMain,         pipMain),         MathHelper.PiOver4, pipCore);
        }
        float subA = 0.72f + 0.28f * heat;
        for (int i = 0; i < SecondarySporePockets.Length; i++)
        {
            var pp = center + SecondarySporePockets[i] * s;
            t.RotatedRect(pp, new Vector2(pipSub, pipSub), MathHelper.PiOver4, pipCore * subA);
        }

        // 6. Ominous pulsing golden-white halo around the pinecone on bright beats.
        if (w > 0.25f)
        {
            float glowA   = (w - 0.25f) / 0.75f;
            var   haloCol = Color.Lerp(new Color(255, 226, 118), Color.White, glowA * 0.72f);
            t.Ring(center, half * (1.20f + 0.22f * glowA), haloCol * (0.68f * glowA), segments: 14, thickness: 1.7f);
        }

        // 7. Drifting geometric glowing spore wisps rising from the crown & side crevices.
        float sporeRate = MathHelper.Lerp(0.70f, 1.75f, heat);
        var   wispHalo  = Color.Lerp(new Color(236, 214, 78), new Color(255, 248, 178), heat);
        var   wispCore  = Color.Lerp(new Color(255, 250, 204), Color.White, MathHelper.Clamp(w + ch * 0.35f, 0f, 1f));

        for (int i = 0; i < CrownSporeWisps.Length; i++)
        {
            var   sp = CrownSporeWisps[i];
            float p  = clockSeconds * sporeRate + sp.PhaseOffset;
            p -= MathF.Floor(p);
            float fade = MathF.Sin(p * MathHelper.Pi);
            if (fade < 0.06f) continue;

            float sx     = center.X + s * (sp.Ox + MathF.Sin(p * MathHelper.TwoPi + sp.PhaseOffset * 11f) * sp.Sway);
            float sy     = center.Y + s * (sp.Oy - p * sp.Rise);
            float szHalo = s * (sp.Size + 0.028f * heat) * (0.72f + 0.28f * fade);
            float szCore = szHalo * 0.50f;
            var   sPos   = new Vector2(sx, sy);
            t.RotatedRect(sPos, new Vector2(szHalo, szHalo), MathHelper.PiOver4, wispHalo * (0.54f * fade));
            t.RotatedRect(sPos, new Vector2(szCore, szCore), 0f,                 wispCore * (0.96f * fade));
        }
    }
}
