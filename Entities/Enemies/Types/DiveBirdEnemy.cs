using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

public enum DiveBirdMode : byte
{
    Swarm   = 0,
    Windup  = 1,
    Dive    = 2,
    Swatted = 3,
    Dying   = 4,
}

// Stateless brain for DiveBirdEnemy: supplies deterministic AimWorld so EnemyEntity
// updates Facing cleanly while DiveBirdFlightState executes the 4-mode flight loop.
public sealed class DiveBirdController : EnemyController
{
    public override EnemyInput Decide(in EnemyContext ctx)
    {
        var pos = ctx.Self.Body.Position;
        var aim = ctx.Target.Position;

        if (ctx.Self is DiveBirdEnemy bird)
        {
            switch (bird.Mode)
            {
                case DiveBirdMode.Windup:
                    aim = bird.DiveTarget;
                    break;

                case DiveBirdMode.Dive:
                {
                    var vel = bird.Body.Velocity;
                    if (MathF.Abs(vel.X) > 10f)
                        aim = pos + new Vector2(MathF.Sign(vel.X) * 40f, 0f);
                    else
                    {
                        float dx = bird.DiveTarget.X - bird.DiveStart.X;
                        int dir = MathF.Abs(dx) > 4f ? (dx > 0f ? 1 : -1) : (bird.PatrolDir != 0 ? bird.PatrolDir : 1);
                        aim = pos + new Vector2(dir * 40f, 0f);
                    }
                    break;
                }

                case DiveBirdMode.Swatted:
                case DiveBirdMode.Dying:
                {
                    int keepFace = bird.Facing == 0 ? 1 : bird.Facing;
                    aim = pos + new Vector2(keepFace * 40f, 0f);
                    break;
                }

                default: // Swarm
                {
                    var vel = bird.Body.Velocity;
                    int dir = MathF.Abs(vel.X) > 12f
                        ? (vel.X >= 0f ? 1 : -1)
                        : (bird.PatrolDir != 0 ? bird.PatrolDir : 1);
                    aim = pos + new Vector2(dir * 40f, 0f);
                    break;
                }
            }
        }

        return new EnemyInput
        {
            AimWorld   = aim,
            WantAttack = false,
        };
    }
}

// Single fallback flight movement state for DiveBirdEnemy (always active; no action commit
// lock and no EnemyStaggerState so flight/swatted physics stay smooth and uninterrupted).
public sealed class DiveBirdFlightState : EnemyMovementState
{
    public override int ActivePriority  => 30;
    public override int PassivePriority => 25;

    public override bool CheckPreConditions(in EnemyContext ctx) => true;
    public override bool CheckConditions(in EnemyContext ctx, ref EnemyMovementVars v) => true;

    public override void Update(in EnemyContext ctx, ref EnemyMovementVars v)
    {
        v.TimeInState += ctx.Dt;
        if (ctx.Self is DiveBirdEnemy bird)
            bird.StepFlight(in ctx);
    }
}

// Stylized flocking sky raptor that alternates between soaring/hovering passes above
// the player and natural 3-phase swoop dives across varied angles:
//   Mode 0 (Swarm)   — low graceful horizontal passes above target with flocking separation & terrain avoidance
//   Mode 1 (Windup)  — 38f abrupt horizontal brake + flap-up pop + aim-lock glint & caw telegraph
//   Mode 2 (Dive)    — 1) free-fall drop arc accelerating under gravity & flattening onto chosen approach angle
//                      2) fast straight approach (whichever length reaches the player; invincible & lethal)
//                      3) smooth bottom scoop + rising pull-up glide-out converting momentum back into height
//                         (wings spread wide, harmless & vulnerable to punish!)
//   Mode 3 (Swatted) — 34f gravity-arc tumble after taking a hit, cancelling any dive, then recovering to Swarm
//   Mode 4 (Dying)   — 18f untargetable/harmless death-bounce tumble with terrain ricochet & fade-out before despawn
//
// Rollback: every mutable sim field lives in `_data` (marshalled to/from EntityData.DiveBird)
// plus EnemyEntity base state. Zero System.Random usage — pure deterministic integer hashing.
public sealed class DiveBirdEnemy : EnemyEntity
{
    // ── Body & Health ────────────────────────────────────────────────────────
    public new const float BodyRadius      = 6.5f;   // sleek small falcon silhouette
    public const float SpriteScale         = 0.68f;
    public const float MaxHp               = 2f;
    public const float CliffVariantHp      = 0.01f;  // bird_cliff: 1-hit fragile ("0 HP")
    public const float ExplosiveBlastRadius = 38f;
    public const float BirdMass            = 0.85f;
    public const float SwattedGravityScale = 0.45f;

    public const byte FlagOneHitKill    = 1 << 0;
    public const byte FlagExplosiveDive = 1 << 1;
    public const byte FlagHighDive      = 1 << 2;

    // ── Swarming / Hovering Tuning ───────────────────────────────────────────
    // Low-to-mid swarming altitudes enable both flat ground-skims and angled diagonal stoops
    // (including high duckable passes) while keeping the whole sky flock clearly visible on screen.
    public const float MinAltitudeOffset = 64f;
    public const float MaxAltitudeOffset = 108f;
    public const float MinPatrolSpan     = 115f;
    public const float MaxPatrolSpan     = 185f;
    public const float SwarmCruiseSpeedX = 118f;
    public const float SwarmReturnSpeedX = 148f;
    public const float MaxSwarmSpeed     = 165f;
    public const float SwarmMaxAccel     = 360f;
    public const float SeparationRadius  = 42f;
    public const float SeparationSpeed   = 95f;
    public const float AvoidRadius       = 26f;
    public const float TerrainAvoidSpeed = 135f;
    public const float CruiseFlapSpeed   = 11.5f;

    // ── Dive Cadence & Windup ────────────────────────────────────────────────
    public const int   InitialCooldownMin         = 70;
    public const int   InitialCooldownMax         = 190;
    public const int   RecoveryCooldownMin        = 110;
    public const int   RecoveryCooldownMax        = 175;
    public const int   SwattedRecoveryCooldownMin = 100;
    public const int   SwattedRecoveryCooldownMax = 150;
    public const float DiveTriggerRange           = 420f;
    public const int   WindupDurationFrames       = 38;     // 0.63s: brake+flap-up (0..14), poised flash+caw (14..38)
    public const int   WindupFlapUpFrames         = 14;
    public const int   WindupLockFrame            = 14;
    public const int   WindupFlashStart           = 13;
    public const int   WindupFlashPeak            = 16;
    public const int   WindupFlashEnd             = 25;
    public const float WindupBrakeAccel           = 1200f;

    // ── 3-Phase Natural Swoop Parametrization ────────────────────────────────
    // Phase 1: Free-fall arc flattening onto chosen approach angle (0° flat skim .. 34° stoop)
    // Phase 2: Fast straight approach of whichever length reaches the player (invincible & lethal)
    // Phase 3: Smooth bottom scoop & upward glide-out losing momentum back into height (vulnerable)
    public const int   DiveFlapDownFrames   = 8;      // crisp downward launch wingbeat into free-fall
    public const float MaxDiveApproachAngle = 0.59f;  // ~34° max approach angle below horizontal
    public const float HighDiveMaxAngle     = 0.38f;  // ~22° cap on high dives so head-height band reads cleanly
    public const float LowDiveMinClearance  = 16.0f;  // px above floor: hits standing & crouched, cleanly jumpable
    public const float LowDiveMaxClearance  = 19.5f;
    public const float HighDiveMinClearance = 28.0f;  // px above floor: hits standing head, cleanly duckable
    public const float HighDiveMaxClearance = 31.5f;
    public const float FloorProbeDepth      = 44.0f;  // downward solid-floor scan from target center
    public const float DiveLaunchSpeed      = 130f;   // initial tip-in speed out of poised hover (px/s)
    public const float DiveAccelGravity     = 760f;   // energy-conversion accel along drop (px/s²)
    public const float DiveMinPeakSpeed     = 305f;   // minimum fast approach speed (px/s)
    public const float DiveMaxPeakSpeed     = 425f;   // maximum fast approach speed (px/s)
    public const float DiveClimbEndSpeed    = 58f;    // near-stall apex speed as momentum converts to height
    public const float DiveScoopRadius      = 46f;    // bottom transition radius (keeps angled dives clear of floor)
    public const float DiveClimbLength      = 132f;   // horizontal span of rising momentum-loss glide-out
    public const float SwoopHitboxHalfSize  = 7.5f;
    public const float IndicatorMaxLength   = 230f;   // smooth forward arc preview length (px)
    private const int  SwoopMaxSamples      = 48;

    // 0.15 HP sits strictly below EVERY player slash (>= 0.20 DashSlash, >= 0.25 GroundSlash1)
    // outside CombatSystem.ClankDamageBand (20%), so a timed slash ALWAYS wins the clank,
    // cancels the swoop hitbox, and passes through to swat the bird away!
    public const float SwoopBodyDamage  = 0.15f;
    // High horizontal knockback + upward pop: against player Mass 2.5 × KnockbackSpeedScale 0.75,
    // delivers ~238 px/s delta-v as a dramatic cliff-launching arc!
    public const float SwoopKnockbackX  = 760f;
    public const float SwoopKnockbackY  = -230f;
    public const float SwoopLaunchDecay = 320f;   // px/s² linear launch bleed (matches TntExplosive)
    public const float SwoopStunSeconds = 0.26f;

    // ── Swatted Recovery ─────────────────────────────────────────────────────
    public const int   SwattedDurationFrames = 34;
    public const float MinSwatSpeed          = 185f;

    // ── Death Bounce / Dying Tumble ──────────────────────────────────────────
    public const int   DyingDurationFrames = 18;      // ~0.30s (17 visible tumbling frames, despawn on 18)
    public const float DyingHealthSentinel = 0.001f;  // keeps entity stepping & snapshotting cleanly until tumble finishes
    public const float DyingGravityScale   = 0.78f;   // lively gravity arc during death bounce
    public const float MinDyingBounceSpeed = 235f;    // guaranteed readable bounce-off even on light pokes
    public const float MaxDyingBounceSpeed = 480f;    // keeps heavy kills readable on screen instead of teleporting out
    public const float DyingUpwardPop      = -105f;   // crisp upward arc unless hit spiked it steeply downward
    public const float DyingTumbleSpinRate = 21.5f;   // rapid wild spin during death tumble (rad/s)
    public const float DyingLaunchDecay    = 110f;    // gentle bleed keeping LaunchBounce active across the tumble
    public const float DyingTerrainBounce  = 0.68f;   // lively ricochet off cliff walls/floor during death tumble

    private static readonly DiveBirdController Brain = new();
    private static readonly Color SwoopDebugColor    = new(255, 110, 62);
    private static readonly Color CueTrackColor      = new(242, 182, 74);
    private static readonly Color CueLockColor       = new(255, 110, 62);
    private static readonly Color DiveGlintColor     = new(255, 224, 150);

    private DiveBirdData _data;
    private readonly DiveBirdSprite _sprite;

    public override EntityKind Kind => EntityKind.DiveBird;

    public DiveBirdMode Mode           => (DiveBirdMode)_data.Mode;
    public int          ModeFrames     => _data.ModeFrames;
    public int          DiveCooldown   => _data.DiveCooldown;
    public int          DiveHitId      => _data.DiveHitId;
    public bool         OneHitKill     => (_data.Flags & FlagOneHitKill) != 0;
    public bool         ExplosiveDive  => (_data.Flags & FlagExplosiveDive) != 0;
    public bool         IsHighDive     => (_data.Flags & FlagHighDive) != 0;
    public int          PatrolDir      => _data.PatrolDir;
    public float        FlapPhase      => _data.FlapPhase;
    public float        FlapSpeed      => _data.FlapSpeed;
    public float        AltitudeOffset => _data.AltitudeOffset;
    public float        PatrolSpan     => _data.PatrolSpan;
    public Vector2      DiveStart      => _data.DiveStart;
    public Vector2      DiveTarget     => _data.DiveTarget;
    public Vector2      DiveExit       => _data.DiveExit;
    public float        DiveAngle      => _data.DiveAngle;
    public float        DiveArcPos     => _data.DiveArcPos;
    public float        TumbleSpin     => _data.TumbleSpin;
    public ref readonly DiveBirdData Data => ref _data;

    public bool IsGlidingOut
    {
        get
        {
            if (Mode != DiveBirdMode.Dive) return false;
            Span<Vector2> pts = stackalloc Vector2[SwoopMaxSamples];
            Span<float>   arc = stackalloc float[SwoopMaxSamples];
            BuildSwoopPath(_data.DiveStart, _data.DiveTarget, _data.DiveAngle, _data.PatrolDir,
                           pts, arc, out _, out float nadirArcLen, out _, out _, out _);
            return _data.DiveArcPos > nadirArcLen;
        }
    }

    public bool IsDiveInvincible => Mode == DiveBirdMode.Dive && !IsGlidingOut;
    public bool IsDying          => Mode == DiveBirdMode.Dying;

    public float DiveProgress
    {
        get
        {
            if (Mode != DiveBirdMode.Dive) return 0f;
            Span<Vector2> pts = stackalloc Vector2[SwoopMaxSamples];
            Span<float>   arc = stackalloc float[SwoopMaxSamples];
            BuildSwoopPath(_data.DiveStart, _data.DiveTarget, _data.DiveAngle, _data.PatrolDir,
                           pts, arc, out int count, out _, out _, out _, out _);
            float totalLen = arc[count - 1];
            return MathHelper.Clamp(_data.DiveArcPos / MathF.Max(1f, totalLen), 0f, 1f);
        }
    }

    public DiveBirdEnemy(Vector2 pos)
        : base(new PhysicsBody(Polygon.CreateRegular(BodyRadius, 6), pos) { FrictionScale = 0.05f },
               health: MaxHp,
               movement: new List<EnemyMovementState> { new DiveBirdFlightState() },
               actions: new List<EnemyActionState>(),
               controller: Brain)
    {
        Mass               = BirdMass;
        GravityScale       = 0f;
        Body.QuadraticDrag = 0.002f;
        Color              = new Color(38, 42, 56);
        _sprite            = new DiveBirdSprite { Position = pos, Scale = SpriteScale };
        Sprite             = _sprite;
    }

    // Configure this DiveBird as the bird_cliff minigame variant: fragile 1-hit kill
    // and explosive instant-death dive on player contact (no knockback). Survives rollback
    // via DiveBirdData.Flags.
    public void ConfigureCliffVariant()
    {
        _data.Flags |= FlagOneHitKill | FlagExplosiveDive;
        MaxHealth    = CliffVariantHp;
        Health       = CliffVariantHp;
    }

    // Triggered by Simulation right after CombatSystem.Apply when an ExplosiveDive swoop
    // connects on a player: emits explosion VFX/audio and destroys the bird immediately.
    internal void DetonateOnImpact(IEntitySpawner spawner)
    {
        if (IsDead) return;
        spawner?.NotifyChargedBlast(Id, Body.Position, ExplosiveBlastRadius);
        Health = 0f;
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.DiveBird = _data;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _data              = s.DiveBird;
        MaxHealth          = OneHitKill ? CliffVariantHp : MaxHp;
        Body.QuadraticDrag = Mode == DiveBirdMode.Dive ? 0f : 0.002f;
    }

    // Invincible during the fast gravity plunge, and untargetable during death-bounce tumble;
    // becomes vulnerable again during the slower glide-out (as well as Swarm & Windup).
    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (IsDiveInvincible || IsDying) return;
        base.PublishHurtboxes(world);
    }

    public override Vector2 OnHit(in Hitbox hit, in Hurtbox myHurtbox)
    {
        if (IsDiveInvincible || IsDying) return Vector2.Zero;
        var delivered = base.OnHit(in hit, in myHurtbox);
        if (IsDead)
            EnterDying(in hit);
        else
            EnterSwatted(in hit);
        return delivered;
    }

    public override bool OnStuck(in Hitbox hit, in Hurtbox myHurtbox)
    {
        if (IsDying) return false;
        return base.OnStuck(in hit, in myHurtbox);
    }

    internal void StepFlight(in EnemyContext ctx)
    {
        EnsureInitialized();

        if ((DiveBirdMode)_data.Mode == DiveBirdMode.Dying)
        {
            StepDying(in ctx);
            return;
        }

        _data.ModeFrames++;

        switch ((DiveBirdMode)_data.Mode)
        {
            case DiveBirdMode.Swarm:   StepSwarm(in ctx);   break;
            case DiveBirdMode.Windup:  StepWindup(in ctx);  break;
            case DiveBirdMode.Dive:    StepDive(in ctx);    break;
            case DiveBirdMode.Swatted: StepSwatted(in ctx); break;
            default:                   StepSwarm(in ctx);   break;
        }
    }

    private void EnsureInitialized()
    {
        if (_data.PatrolDir != 0) return;

        int id = Id.Index;
        _data.Mode           = (byte)DiveBirdMode.Swarm;
        _data.ModeFrames     = 0;
        _data.PatrolDir      = (HashU32(id, 0, 11) & 1u) == 0u ? 1 : -1;
        _data.AltitudeOffset = HashRange(id, 0, 23, MinAltitudeOffset, MaxAltitudeOffset);
        _data.PatrolSpan     = HashRange(id, 0, 37, MinPatrolSpan, MaxPatrolSpan);
        _data.DiveCooldown   = HashRangeInt(id, 0, 53, InitialCooldownMin, InitialCooldownMax);
        _data.FlapPhase      = HashRange(id, 0, 71, 0f, MathHelper.TwoPi);
        _data.FlapSpeed      = CruiseFlapSpeed;
        _data.TumbleSpin     = 0f;
    }

    // ── Mode 0: Swarming / Hovering ──────────────────────────────────────────
    private void StepSwarm(in EnemyContext ctx)
    {
        GravityScale = 0f;
        var   pos       = Body.Position;
        var   targetPos = ctx.Target.Position;
        var   chunks    = ctx.Spawner?.Chunks;
        float dt        = ctx.Dt;

        // Flip horizontal heading cleanly at patrol span ends or before solid walls.
        if (_data.PatrolDir > 0 && pos.X >= targetPos.X + _data.PatrolSpan)
            _data.PatrolDir = -1;
        else if (_data.PatrolDir < 0 && pos.X <= targetPos.X - _data.PatrolSpan)
            _data.PatrolDir = 1;
        else if (chunks != null && TileQuery.IsSolidAt(chunks, pos.X + _data.PatrolDir * 22f, pos.Y))
            _data.PatrolDir = -_data.PatrolDir;

        float edgeX      = targetPos.X + _data.PatrolDir * _data.PatrolSpan;
        float distToEdge = (edgeX - pos.X) * _data.PatrolDir;
        float speedX;
        if (distToEdge > _data.PatrolSpan * 2.1f)
            speedX = SwarmReturnSpeedX;
        else if (distToEdge > 0f && distToEdge < 38f)
            speedX = MathHelper.Lerp(68f, SwarmCruiseSpeedX, distToEdge / 38f);
        else
            speedX = SwarmCruiseSpeedX;

        // Preferred altitude above target + gentle soaring sine wave.
        float wavePhase = FrameCount * dt * 2.1f + Hash01(Id.Index, 0, 89) * MathHelper.TwoPi;
        float desiredY  = targetPos.Y - _data.AltitudeOffset + MathF.Sin(wavePhase) * 9f;
        float desiredVy = MathHelper.Clamp((desiredY - pos.Y) * 2.4f, -125f, 125f);

        // Keep-out cushion while swarming: stay cleanly clear of a standing player's head.
        if (MathF.Abs(pos.X - targetPos.X) < 56f && pos.Y > targetPos.Y - 54f)
            desiredVy = MathF.Min(desiredVy, -115f);

        var desiredVel = new Vector2(_data.PatrolDir * speedX, desiredVy);
        desiredVel += ComputeSeparation(in ctx) * SeparationSpeed;
        desiredVel += ComputeTerrainPush(pos, chunks) * TerrainAvoidSpeed;

        float lenSq = desiredVel.LengthSquared();
        if (lenSq > MaxSwarmSpeed * MaxSwarmSpeed)
            desiredVel *= MaxSwarmSpeed / MathF.Sqrt(lenSq);

        SteerVelocity(desiredVel, SwarmMaxAccel, dt);

        // Flap faster when climbing, glide slower when descending.
        float targetFlap = CruiseFlapSpeed + MathHelper.Clamp(-Body.Velocity.Y * 0.045f, -3.5f, 4.5f);
        _data.FlapSpeed  = MathHelper.Lerp(_data.FlapSpeed, targetFlap, MathF.Min(1f, dt * 8f));
        _data.FlapPhase  = WrapAnglePositive(_data.FlapPhase + _data.FlapSpeed * dt);

        // Dive selection with flock concurrency cap so dives stay exciting yet fair & dodgeable.
        if (_data.DiveCooldown > 0)
        {
            _data.DiveCooldown--;
            return;
        }

        // Allow both wide flat ground-skims and closer/higher angled stoops.
        float dist = ctx.Dist;
        bool  goodAngle = (MathF.Abs(targetPos.X - pos.X) >= 50f && targetPos.Y - pos.Y >= 28f)
                       || (_data.ModeFrames >= 150 && targetPos.Y - pos.Y >= 18f);
        if (dist <= DiveTriggerRange && dist >= 32f && goodAngle)
        {
            CountFlock(ctx.Spawner, out int totalLive, out int activeDivers);
            int maxSimultaneous = totalLive >= 7 ? 3 : 2;
            if (activeDivers < maxSimultaneous)
            {
                EnterWindup(in ctx);
            }
            else
            {
                _data.DiveCooldown = HashRangeInt(Id.Index, FrameCount, 97, 20, 42);
            }
        }
    }

    // ── Mode 1: Dive Windup / Telegraph ──────────────────────────────────────
    private void EnterWindup(in EnemyContext ctx)
    {
        _data.Mode       = (byte)DiveBirdMode.Windup;
        _data.ModeFrames = 0;
        _data.DiveStart  = Body.Position;

        int  seedFrame   = FrameCount;
        bool highDive    = ChooseIsHighDive(seedFrame);
        if (highDive) _data.Flags |= FlagHighDive;
        else          _data.Flags &= unchecked((byte)~FlagHighDive);

        _data.DiveTarget = ComputeDiveAim(ctx.Target, ctx.Spawner?.Chunks, seedFrame, highDive);
        float dx         = _data.DiveTarget.X - _data.DiveStart.X;
        float dy         = _data.DiveTarget.Y - _data.DiveStart.Y;
        int   sign       = MathF.Abs(dx) > 8f ? (dx > 0f ? 1 : -1) : (_data.PatrolDir != 0 ? _data.PatrolDir : 1);
        _data.DiveAngle  = ChooseDiveApproachAngle(MathF.Abs(dx), dy, highDive);
        _data.DiveArcPos = 0f;
        _data.DiveExit   = new Vector2(_data.DiveTarget.X + sign * DiveClimbLength, _data.DiveTarget.Y - 60f);
        // Visible abrupt stop to horizontal cruise + crisp upward flap pop!
        Body.Velocity    = new Vector2(Body.Velocity.X * 0.20f, MathF.Min(Body.Velocity.Y * 0.25f, -55f));
        _data.FlapPhase  = 0.90f;   // start high so the first beat sweeps a big visible downward power-stroke
        GravityScale     = 0f;
    }

    private bool ChooseIsHighDive(int seedFrame)
        => (HashU32(Id.Index, seedFrame, 181) & 1u) != 0u;

    // Deterministically vary dive approach angles across flat ground-skimmers (0°..5°),
    // shallow swoops (6°..18°), and steeper diagonal stoops (18°..34°), bounded by geometry.
    // High (duckable) dives cap slightly flatter so their head-height band reads clearly.
    private float ChooseDiveApproachAngle(float absDx, float dy, bool highDive)
    {
        if (dy <= 20f) return 0f;
        float angleCap    = highDive ? HighDiveMaxAngle : MaxDiveApproachAngle;
        float beta        = MathF.Atan2(dy, MathF.Max(1f, absDx));
        float maxPossible = MathHelper.Clamp(beta - 0.14f, 0f, angleCap);
        if (maxPossible <= 0.03f) return 0f;

        float bucket = Hash01(Id.Index, FrameCount, 131);
        float desired = bucket < 0.34f
            ? HashRange(Id.Index, FrameCount, 137, 0f, 0.08f)           // flat ground skim (0°..4.6°)
            : bucket < 0.68f
                ? HashRange(Id.Index, FrameCount, 139, 0.10f, 0.31f)    // shallow angled glide (6°..18°)
                : HashRange(Id.Index, FrameCount, 149, 0.31f, angleCap); // steeper stoop
        return MathHelper.Clamp(desired, 0f, maxPossible);
    }

    private void StepWindup(in EnemyContext ctx)
    {
        GravityScale = 0f;
        float dt     = ctx.Dt;
        var   chunks = ctx.Spawner?.Chunks;

        // Track target gently during the flap-up beat, then lock cleanly for a full 0.40s hover read.
        if (_data.ModeFrames <= WindupLockFrame)
        {
            int seedFrame    = FrameCount - _data.ModeFrames;
            var aim          = ComputeDiveAim(ctx.Target, chunks, seedFrame, IsHighDive);
            _data.DiveTarget = Vector2.Lerp(_data.DiveTarget, aim, 0.35f);
        }

        // Phase A (0..14): hard stop to horizontal drift + pronounced upward flap pop (~20 px rise).
        // Phase B (15..38): dead-still mid-air poise with subtle flash & open-beak caw before plunging.
        Vector2 poiseVel;
        if (_data.ModeFrames <= WindupFlapUpFrames)
        {
            float u = _data.ModeFrames / (float)WindupFlapUpFrames;
            float liftY = MathHelper.Lerp(-120f, -12f, u * u);
            poiseVel = new Vector2(0f, liftY);
            _data.FlapSpeed = 19.5f;
        }
        else
        {
            poiseVel = Vector2.Zero;
            _data.FlapSpeed = 7.5f;
        }
        poiseVel += ComputeTerrainPush(Body.Position, chunks) * 70f;
        SteerVelocity(poiseVel, WindupBrakeAccel, dt);

        _data.FlapPhase = WrapAnglePositive(_data.FlapPhase + _data.FlapSpeed * dt);

        if (_data.ModeFrames >= WindupDurationFrames)
            LaunchDive(in ctx);
    }

    // ── Mode 2: 3-Phase Natural Swoop (Free-Fall Arc -> Fast Approach -> Momentum-Loss Climb)
    private void LaunchDive(in EnemyContext ctx)
    {
        _data.DiveStart  = Body.Position;
        _data.DiveArcPos = 0f;

        Span<Vector2> pts = stackalloc Vector2[SwoopMaxSamples];
        Span<float>   arc = stackalloc float[SwoopMaxSamples];
        BuildSwoopPath(_data.DiveStart, _data.DiveTarget, _data.DiveAngle, _data.PatrolDir,
                       pts, arc, out int count, out _, out _, out _, out int sign);

        var launchDir = count >= 2
            ? SafeNormalize(pts[1] - pts[0], new Vector2(sign * 0.45f, 0.89f))
            : new Vector2(sign, 0f);

        _data.DiveExit     = pts[count - 1];
        _data.PatrolDir    = sign;
        _data.DiveHitId    = ctx.Spawner != null ? ctx.Spawner.HitIds.Next() : (_data.DiveHitId + 1);
        _data.Mode         = (byte)DiveBirdMode.Dive;
        _data.ModeFrames   = 0;
        _data.FlapPhase    = 0.85f;
        GravityScale       = 0f;
        Body.QuadraticDrag = 0f;
        Body.Velocity      = launchDir * DiveLaunchSpeed;
    }

    private void StepDive(in EnemyContext ctx)
    {
        GravityScale       = 0f;
        Body.QuadraticDrag = 0f;
        float dt           = ctx.Dt;

        Span<Vector2> pts = stackalloc Vector2[SwoopMaxSamples];
        Span<float>   arc = stackalloc float[SwoopMaxSamples];
        BuildSwoopPath(_data.DiveStart, _data.DiveTarget, _data.DiveAngle, _data.PatrolDir,
                       pts, arc, out int count, out float nadirArcLen, out float climbHeight,
                       out float dropHeight, out int sign);

        float totalLen = arc[count - 1];
        var   pCur     = SampleSwoopPoint(pts, arc, count, _data.DiveArcPos);
        float speed    = EvaluateSwoopSpeed(_data.DiveArcPos, pCur.Y, _data.DiveStart.Y,
                                            _data.DiveTarget.Y, nadirArcLen, totalLen,
                                            dropHeight, climbHeight);

        float sNext = MathF.Min(totalLen, _data.DiveArcPos + speed * dt);
        var   pNext = SampleSwoopPoint(pts, arc, count, sNext);
        var   vel   = (pNext - Body.Position) / dt;
        float maxV  = DiveMaxPeakSpeed * 1.25f;
        if (vel.LengthSquared() > maxV * maxV)
            vel = Vector2.Normalize(vel) * maxV;

        Body.Velocity    = vel;
        _data.DiveArcPos = sNext;

        bool glidingOut = _data.DiveArcPos > nadirArcLen;
        _data.FlapSpeed = glidingOut ? 6.2f : 15f;
        _data.FlapPhase = WrapAnglePositive(_data.FlapPhase + _data.FlapSpeed * dt);

        // Publish active swoop hitbox ONLY during the fast invincible drop & approach through nadir;
        // once the bird scoops into its momentum-losing upward glide-out, it is harmless & punishable.
        if (!glidingOut && _data.ModeFrames >= 3 && ctx.Hitboxes != null)
        {
            var   dir       = vel.LengthSquared() > 4f
                ? Vector2.Normalize(vel)
                : SafeNormalize(_data.DiveTarget - _data.DiveStart, new Vector2(sign, 0f));
            float horizSign = MathF.Abs(dir.X) > 0.15f ? MathF.Sign(dir.X) : sign;

            var hbCenter = Body.Position + dir * 2.5f;
            var region   = new BoundingBox(
                hbCenter.X - SwoopHitboxHalfSize, hbCenter.Y - SwoopHitboxHalfSize,
                hbCenter.X + SwoopHitboxHalfSize, hbCenter.Y + SwoopHitboxHalfSize);
            bool explosive = ExplosiveDive;
            var knockback  = explosive ? Vector2.Zero : new Vector2(horizSign * SwoopKnockbackX, SwoopKnockbackY);

            ctx.Hitboxes.Publish(new Hitbox(
                region,
                _data.DiveHitId,
                damage: SwoopBodyDamage,
                knockbackImpulse: knockback,
                owner: Faction,
                source: Id,
                debugColor: SwoopDebugColor,
                targets: HitTargets.EntitiesOnly,
                bodyDamage: SwoopBodyDamage,
                mode: KnockbackMode.Impulse,
                origin: Body.Position,
                launchDecay: explosive ? 0f : SwoopLaunchDecay,
                clank: ClankKind.None,
                stunSeconds: explosive ? 0f : SwoopStunSeconds,
                hitstopSecondsOverride: explosive ? 0f : CombatState.MidHitstopSeconds,
                instantKill: explosive));
        }

        // Smooth abort back to Swarm if a solid wall/terrain obstacle blocks the dive arc.
        bool terrainBlocked = _data.ModeFrames >= 6 && Body.LastImpulseMagnitude > 55f;
        if (terrainBlocked)
        {
            Body.QuadraticDrag = 0.002f;
            Body.Velocity      = new Vector2(sign * 85f, MathF.Min(Body.Velocity.Y, -80f));
            _data.Mode         = (byte)DiveBirdMode.Swarm;
            _data.ModeFrames   = 0;
            _data.DiveCooldown = HashRangeInt(Id.Index, FrameCount, 157, RecoveryCooldownMin, RecoveryCooldownMax);
            return;
        }

        // Climb-out finished at slow soaring apex: beat wings and seamlessly rejoin Swarm.
        if (_data.DiveArcPos >= totalLen - 0.5f || _data.ModeFrames >= 220)
        {
            Body.QuadraticDrag = 0.002f;
            _data.Mode         = (byte)DiveBirdMode.Swarm;
            _data.ModeFrames   = 0;
            _data.DiveCooldown = HashRangeInt(Id.Index, FrameCount, 163, RecoveryCooldownMin, RecoveryCooldownMax);
        }
    }

    // Pure zero-allocation 3-phase swoop curve builder shared verbatim by LaunchDive,
    // StepDive, IsGlidingOut, DiveProgress, and Windup Telegraph:
    //   1. Free-fall Bezier drop from `start` flattening with exact C1 tangency onto angle `alpha`
    //   2. Straight fast approach along angle `alpha` (whichever length reaches the target scoop)
    //   3. Smooth circular bottom scoop through `(nadirX, target.Y)` + rising climb converting
    //      momentum back into height and gently leveling off at the apex.
    private static void BuildSwoopPath(
        Vector2 start, Vector2 target, float requestedAngle, int fallbackDir,
        Span<Vector2> pts, Span<float> arc,
        out int count, out float nadirArcLen, out float climbHeight, out float dropHeight, out int sign)
    {
        float rawDx = target.X - start.X;
        float dy    = target.Y - start.Y;
        int   dirSign = MathF.Abs(rawDx) > 8f ? (rawDx > 0f ? 1 : -1) : (fallbackDir != 0 ? fallbackDir : 1);
        sign          = dirSign;
        float dx      = MathF.Max(32f, rawDx * dirSign);

        dropHeight  = MathF.Max(20f, dy);
        climbHeight = MathHelper.Clamp(dropHeight * 0.85f, 48f, 72f);

        Vector2 ToWorld(float u, float v) => new(start.X + dirSign * u, target.Y + v);

        count = 0;
        int nadirIdx;

        if (dy <= 16f)
        {
            // Bird is already near or below target altitude: gentle horizontal swoop + climb-out.
            float nadirX = dx + 12f;
            float midX   = dx * 0.35f;
            const int DropSegs = 10;
            for (int i = 0; i <= DropSegs; i++)
            {
                float t  = i / (float)DropSegs;
                float sm = t * t * (3f - 2f * t);
                pts[count++] = ToWorld(midX * t, -dy * (1f - sm));
            }
            pts[count++] = ToWorld(nadirX, 0f);
            nadirIdx = count - 1;

            const int ClimbSegs = 20;
            for (int i = 1; i <= ClimbSegs; i++)
            {
                float q = i / (float)ClimbSegs;
                pts[count++] = ToWorld(nadirX + DiveClimbLength * q, -climbHeight * (3f * q * q - 2f * q * q * q));
            }
        }
        else
        {
            float beta     = MathF.Atan2(dy, dx);
            float maxAlpha = MathHelper.Clamp(beta - 0.14f, 0f, MaxDiveApproachAngle);
            float alpha    = MathHelper.Clamp(requestedAngle, 0f, maxAlpha);

            float passX    = 12f * MathF.Cos(alpha);
            float nadirX   = dx + passX;
            float scoopInX = DiveScoopRadius * MathF.Sin(alpha);
            float scoopInY = DiveScoopRadius * (1f - MathF.Cos(alpha));
            float p2EndX   = nadirX - scoopInX;
            float p2EndY   = -scoopInY;

            // Ensure there is always enough room for both the free-fall drop curve and scoop.
            if (p2EndX < 20f && alpha > 0f)
            {
                float maxSin = MathHelper.Clamp((nadirX - 20f) / DiveScoopRadius, 0f, MathF.Sin(maxAlpha));
                alpha    = MathF.Asin(maxSin);
                passX    = 12f * MathF.Cos(alpha);
                nadirX   = dx + passX;
                scoopInX = DiveScoopRadius * MathF.Sin(alpha);
                scoopInY = DiveScoopRadius * (1f - MathF.Cos(alpha));
                p2EndX   = nadirX - scoopInX;
                p2EndY   = -scoopInY;
            }

            float tanA   = MathF.Tan(alpha);
            float yLine0 = p2EndY - p2EndX * tanA;
            float hDrop  = yLine0 + dy;
            if (hDrop < 14f && alpha > 0f)
            {
                alpha    = MathF.Max(0f, MathF.Atan2(MathF.Max(0f, dy - 18f), dx));
                passX    = 12f * MathF.Cos(alpha);
                nadirX   = dx + passX;
                scoopInX = DiveScoopRadius * MathF.Sin(alpha);
                scoopInY = DiveScoopRadius * (1f - MathF.Cos(alpha));
                p2EndX   = nadirX - scoopInX;
                p2EndY   = -scoopInY;
                tanA     = MathF.Tan(alpha);
                yLine0   = p2EndY - p2EndX * tanA;
                hDrop    = MathF.Max(6f, yLine0 + dy);
            }

            // Phase 1: Free-fall Bezier P0(0,-dy) -> C(cx,cy) -> P1(p1EndX,p1EndY) tangent to approach line.
            float theta0 = MathHelper.Clamp(MathF.Max(beta + 0.45f, alpha + 0.70f), 0.98f, 1.33f);
            float denom  = MathF.Sin(theta0) - MathF.Cos(theta0) * tanA;
            float tInt   = MathF.Max(6f, hDrop) / MathF.Max(0.18f, denom);
            float cx     = tInt * MathF.Cos(theta0);
            float cy     = -dy + tInt * MathF.Sin(theta0);

            float maxCx = MathF.Max(10f, p2EndX * 0.52f);
            if (cx > maxCx)
            {
                cx   = maxCx;
                cy   = p2EndY - (p2EndX - cx) * tanA;
                tInt = MathF.Sqrt(cx * cx + (cy + dy) * (cy + dy));
            }

            float cosA   = MathF.Max(0.25f, MathF.Cos(alpha));
            float legOut = MathF.Min(tInt * 1.05f, MathF.Max(4f, (p2EndX - cx) / cosA - 4f));
            float p1EndX = MathF.Min(p2EndX, cx + legOut * MathF.Cos(alpha));
            float p1EndY = p2EndY - (p2EndX - p1EndX) * tanA;

            const int DropSegs = 16;
            for (int i = 0; i <= DropSegs; i++)
            {
                float t  = i / (float)DropSegs;
                float om = 1f - t;
                float px = 2f * om * t * cx + t * t * p1EndX;
                float py = om * om * (-dy) + 2f * om * t * cy + t * t * p1EndY;
                pts[count++] = ToWorld(px, py);
            }

            // Phase 2: Fast straight approach along angle `alpha` to bottom scoop entry.
            if (p2EndX - p1EndX > 0.5f)
                pts[count++] = ToWorld(p2EndX, p2EndY);

            // Phase 2b: Smooth bottom scoop from angle +alpha down to horizontal at (nadirX, 0).
            if (alpha > 0.01f)
            {
                const int ScoopSegs = 6;
                for (int i = 1; i <= ScoopSegs; i++)
                {
                    float a = alpha * (1f - i / (float)ScoopSegs);
                    pts[count++] = ToWorld(nadirX - DiveScoopRadius * MathF.Sin(a),
                                           -DiveScoopRadius * (1f - MathF.Cos(a)));
                }
            }
            nadirIdx = count - 1;

            // Phase 3: Rising glide-out converting kinetic energy back into height & leveling at apex.
            const int ClimbSegs = 20;
            for (int i = 1; i <= ClimbSegs; i++)
            {
                float q = i / (float)ClimbSegs;
                pts[count++] = ToWorld(nadirX + DiveClimbLength * q, -climbHeight * (3f * q * q - 2f * q * q * q));
            }
        }

        arc[0] = 0f;
        for (int i = 1; i < count; i++)
            arc[i] = arc[i - 1] + Vector2.Distance(pts[i - 1], pts[i]);

        nadirArcLen = arc[nadirIdx];
    }

    private static Vector2 SampleSwoopPoint(ReadOnlySpan<Vector2> pts, ReadOnlySpan<float> arc, int count, float s)
    {
        if (s <= 0f || count <= 1) return pts[0];
        if (s >= arc[count - 1])   return pts[count - 1];

        int lo = 0, hi = count - 1;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) >> 1;
            if (arc[mid] <= s) lo = mid;
            else hi = mid;
        }
        float seg = arc[hi] - arc[lo];
        float t   = seg > 1e-5f ? (s - arc[lo]) / seg : 0f;
        return Vector2.Lerp(pts[lo], pts[hi], t);
    }

    // Energy-coupled speed parametrization along the 3-phase path:
    //   - Drop & approach (s <= nadir): potential energy converts into speed (v² = v0² + 2g·Δy)
    //   - Pull-up climb (s > nadir):    momentum converts back into height + gentle wing-flare drag
    private static float EvaluateSwoopSpeed(
        float s, float y, float startY, float targetY,
        float nadirArcLen, float totalLen, float dropHeight, float climbHeight)
    {
        float vMax = MathHelper.Clamp(
            MathF.Sqrt(DiveLaunchSpeed * DiveLaunchSpeed + 2f * DiveAccelGravity * dropHeight),
            DiveMinPeakSpeed, DiveMaxPeakSpeed);

        if (s <= nadirArcLen)
        {
            float drop = MathF.Max(0f, y - startY);
            float frac = MathHelper.Clamp(drop / MathF.Max(1f, dropHeight), 0f, 1f);
            return MathF.Sqrt(DiveLaunchSpeed * DiveLaunchSpeed
                            + (vMax * vMax - DiveLaunchSpeed * DiveLaunchSpeed) * frac);
        }

        float hGain  = MathF.Max(0f, targetY - y);
        float fracH  = MathHelper.Clamp(hGain / MathF.Max(1f, climbHeight), 0f, 1f);
        float uClimb = (s - nadirArcLen) / MathF.Max(1f, totalLen - nadirArcLen);
        float eRem   = MathF.Max(0f, 1f - fracH) * (1f - 0.35f * MathF.Min(1f, uClimb * 1.4f));
        return MathF.Sqrt(DiveClimbEndSpeed * DiveClimbEndSpeed
                        + (vMax * vMax - DiveClimbEndSpeed * DiveClimbEndSpeed) * eRem);
    }

    // ── Mode 3: Swatted / Tumbled ────────────────────────────────────────────
    private void EnterSwatted(in Hitbox hit)
    {
        _data.Mode         = (byte)DiveBirdMode.Swatted;
        _data.ModeFrames   = 0;
        GravityScale       = SwattedGravityScale;
        Body.QuadraticDrag = 0.002f;

        // Guarantee a crisp readable swat arc even on light hits.
        if (Body.Velocity.LengthSquared() < 160f * 160f)
        {
            var pushDir = LastHitDir.LengthSquared() > 1e-4f
                ? LastHitDir
                : hit.StrikeDir.LengthSquared() > 1e-4f
                    ? hit.StrikeDir
                    : SafeNormalize(Body.Position - new Vector2(hit.Region.CenterX, hit.Region.CenterY),
                                    new Vector2(_data.PatrolDir != 0 ? -_data.PatrolDir : -1f, -0.35f));
            Body.Velocity = pushDir * MinSwatSpeed + new Vector2(0f, -55f);
        }

        _data.PatrolDir = Body.Velocity.X >= 0f ? 1 : -1;
    }

    private void StepSwatted(in EnemyContext ctx)
    {
        GravityScale = SwattedGravityScale;
        float dt     = ctx.Dt;
        int   spin   = _data.PatrolDir != 0 ? _data.PatrolDir : 1;

        _data.TumbleSpin = WrapAnglePositive(_data.TumbleSpin + spin * 13.5f * dt);
        _data.FlapSpeed  = 24f;
        _data.FlapPhase  = WrapAnglePositive(_data.FlapPhase + _data.FlapSpeed * dt);

        if (_data.ModeFrames >= SwattedDurationFrames)
        {
            GravityScale       = 0f;
            _data.TumbleSpin   = 0f;
            _data.Mode         = (byte)DiveBirdMode.Swarm;
            _data.ModeFrames   = 0;
            _data.DiveCooldown = HashRangeInt(Id.Index, FrameCount, 173, SwattedRecoveryCooldownMin, SwattedRecoveryCooldownMax);
            // Catch downward fall cleanly so the bird beats its wings and climbs back into the sky.
            if (Body.Velocity.Y > 75f)
                Body.Velocity.Y *= 0.35f;
        }
    }

    // ── Mode 4: Dying / Death-Bounce Tumble ──────────────────────────────────
    private void EnterDying(in Hitbox hit)
    {
        Health             = DyingHealthSentinel;
        _data.Mode         = (byte)DiveBirdMode.Dying;
        _data.ModeFrames   = 0;
        GravityScale       = DyingGravityScale;
        Body.QuadraticDrag = 0.002f;

        var pushDir = LastHitDir.LengthSquared() > 1e-4f
            ? LastHitDir
            : hit.StrikeDir.LengthSquared() > 1e-4f
                ? hit.StrikeDir
                : SafeNormalize(Body.Position - new Vector2(hit.Region.CenterX, hit.Region.CenterY),
                                new Vector2(_data.PatrolDir != 0 ? -_data.PatrolDir : -1f, -0.35f));

        var   vel   = EffectiveVelocity;
        float along = Vector2.Dot(vel, pushDir);
        if (along < MinDyingBounceSpeed)
            vel = pushDir * MinDyingBounceSpeed;

        // Guarantee a crisp upward arc unless the killing blow spiked the bird steeply downward.
        if (pushDir.Y <= 0.45f)
            vel.Y = MathF.Min(vel.Y, DyingUpwardPop);

        float maxSpSq = MaxDyingBounceSpeed * MaxDyingBounceSpeed;
        if (vel.LengthSquared() > maxSpSq)
            vel = Vector2.Normalize(vel) * MaxDyingBounceSpeed;

        EffectiveVelocity = vel;
        LaunchSystem.Claim(Body, vel, DyingLaunchDecay, impactMass: 1f, bounce: DyingTerrainBounce);

        _data.PatrolDir = vel.X >= 0f ? 1 : -1;
    }

    private void StepDying(in EnemyContext ctx)
    {
        GravityScale = DyingGravityScale;
        if (IsInHitstop) return;

        _data.ModeFrames++;
        float dt   = ctx.Dt;
        int   spin = _data.PatrolDir != 0 ? _data.PatrolDir : 1;

        _data.TumbleSpin = WrapAnglePositive(_data.TumbleSpin + spin * DyingTumbleSpinRate * dt);
        _data.FlapSpeed  = 30f;
        _data.FlapPhase  = WrapAnglePositive(_data.FlapPhase + _data.FlapSpeed * dt);

        if (_data.ModeFrames >= DyingDurationFrames)
            Health = 0f;
    }

    // ── Sprite Sync & Telegraph (Render-only) ────────────────────────────────
    public override void SyncSprite()
    {
        int face = Facing == 0 ? (_data.PatrolDir != 0 ? _data.PatrolDir : 1) : Facing;
        _sprite.SyncFrom(
            Body.Position,
            Body.Velocity,
            _data.Mode,
            _data.ModeFrames,
            _data.FlapPhase,
            face,
            _data.TumbleSpin,
            DiveProgress,
            _data.DiveTarget - Body.Position,
            glidingOut: IsGlidingOut);
    }

    public override void Telegraph(TelegraphList t)
    {
        base.Telegraph(t);
        if (IsDead || IsDying || t == null) return;

        if (Mode == DiveBirdMode.Windup)
        {
            float p      = MathHelper.Clamp(_data.ModeFrames / (float)WindupDurationFrames, 0f, 1f);
            bool  locked = _data.ModeFrames > WindupLockFrame;
            var   cue    = locked ? CueLockColor : CueTrackColor;
            var   pos    = Body.Position;

            // Smooth, continuous tapered indicator ribbon tracing the EXACT 3-phase swoop
            // (free-fall drop curve flattening into the chosen approach angle) up to IndicatorMaxLength px.
            Span<Vector2> pathPts = stackalloc Vector2[SwoopMaxSamples];
            Span<float>   pathArc = stackalloc float[SwoopMaxSamples];
            BuildSwoopPath(pos, _data.DiveTarget, _data.DiveAngle, _data.PatrolDir,
                           pathPts, pathArc, out int pathCount, out _, out _, out _, out _);

            float baseAlpha = locked ? 0.82f : (0.30f + 0.42f * p);
            float previewLen = MathF.Min(IndicatorMaxLength, pathArc[pathCount - 1]);
            const int RibbonSteps = 22;
            Span<Vector2> pts  = stackalloc Vector2[RibbonSteps + 1];
            Span<float>   dist = stackalloc float[RibbonSteps + 1];
            int count = RibbonSteps + 1;
            for (int i = 0; i <= RibbonSteps; i++)
            {
                float s = previewLen * (i / (float)RibbonSteps);
                pts[i]  = SampleSwoopPoint(pathPts, pathArc, pathCount, s);
                dist[i] = s;
            }

            float totalLen = MathF.Max(1f, dist[count - 1]);
            var   backing  = new Color(18, 14, 12);
            // Pass 1: clean thin dark backing hairline for readability over sky & stone.
            for (int i = 0; i < count - 1; i++)
            {
                float u    = ((dist[i] + dist[i + 1]) * 0.5f) / totalLen;
                float fade = MathF.Pow(1f - u, 1.35f) * baseAlpha;
                float w    = MathHelper.Lerp(2.6f, 0.8f, u);
                t.Line(pts[i], pts[i + 1], backing * (0.48f * fade), w);
            }
            // Pass 2: crisp warm-amber/fiery-orange tapered indicator core.
            for (int i = 0; i < count - 1; i++)
            {
                float u    = ((dist[i] + dist[i + 1]) * 0.5f) / totalLen;
                float fade = MathF.Pow(1f - u, 1.35f) * baseAlpha;
                float w    = MathHelper.Lerp(1.55f, 0.45f, u);
                t.Line(pts[i], pts[i + 1], cue * fade, w);
            }

            // Subtle crisp 4-point glint flash right on the bird as it locks aim.
            if (_data.ModeFrames >= WindupFlashStart && _data.ModeFrames <= WindupFlashEnd)
            {
                float flashEnv = _data.ModeFrames <= WindupFlashPeak
                    ? (_data.ModeFrames - WindupFlashStart + 1f) / (WindupFlashPeak - WindupFlashStart + 1f)
                    : 1f - (_data.ModeFrames - WindupFlashPeak) / (float)(WindupFlashEnd - WindupFlashPeak + 1);
                float f = MathHelper.Clamp(flashEnv, 0f, 1f);
                var glintCol = Color.Lerp(DiveGlintColor, Color.White, 0.65f);
                float arm  = MathHelper.Lerp(4.5f, 11.5f, f);
                float diag = arm * 0.48f;
                t.Line(pos + new Vector2(-arm, 0f), pos + new Vector2(arm, 0f), glintCol * (0.78f * f), 1.3f);
                t.Line(pos + new Vector2(0f, -arm), pos + new Vector2(0f, arm), glintCol * (0.78f * f), 1.3f);
                t.Line(pos + new Vector2(-diag, -diag), pos + new Vector2(diag, diag), glintCol * (0.45f * f), 0.9f);
                t.Line(pos + new Vector2(-diag, diag), pos + new Vector2(diag, -diag), glintCol * (0.45f * f), 0.9f);
            }
        }
        else if (IsDiveInvincible && _data.ModeFrames >= 4)
        {
            var vel = Body.Velocity;
            if (vel.LengthSquared() < 16f) return;

            var dir   = Vector2.Normalize(vel);
            var perp  = new Vector2(-dir.Y, dir.X);
            var nose  = Body.Position + dir * (13.5f * SpriteScale);
            var left  = Body.Position + dir * (5.5f * SpriteScale) + perp * (7.5f * SpriteScale);
            var right = Body.Position + dir * (5.5f * SpriteScale) - perp * (7.5f * SpriteScale);
            t.Line(left,  nose, DiveGlintColor * 0.55f, 1.1f);
            t.Line(right, nose, DiveGlintColor * 0.55f, 1.1f);
        }
    }

    // ── Steering, Flocking & Geometry Helpers (Pure / Deterministic) ─────────
    private void SteerVelocity(Vector2 desiredVel, float maxAccel, float dt)
    {
        var   diff   = desiredVel - Body.Velocity;
        float maxDv  = maxAccel * dt;
        float diffSq = diff.LengthSquared();
        if (diffSq <= maxDv * maxDv)
            Body.Velocity = desiredVel;
        else
            Body.Velocity += diff * (maxDv / MathF.Sqrt(diffSq));
    }

    private Vector2 ComputeDiveAim(in EnemyTarget target, ChunkMap chunks, int seedFrame, bool highDive)
    {
        float leadX = MathHelper.Clamp(target.Velocity.X * 0.16f, -34f, 34f);
        float aimX  = target.Position.X + leadX;
        float aimY;

        // Anchor dive height to the ground below the player when within FloorProbeDepth so
        // low (jumpable) and high (duckable) bands stay consistent whether standing or crouching.
        bool hasFloor = TryFindFloorY(chunks, aimX, target.Position.Y, FloorProbeDepth, out float floorY)
                     || TryFindFloorY(chunks, target.Position.X, target.Position.Y, FloorProbeDepth, out floorY);

        if (hasFloor)
        {
            float clearance = highDive
                ? HashRange(Id.Index, seedFrame, 193, HighDiveMinClearance, HighDiveMaxClearance)
                : HashRange(Id.Index, seedFrame, 193, LowDiveMinClearance,  LowDiveMaxClearance);
            aimY = floorY - clearance;
        }
        else
        {
            // Target is high in mid-air: vary around head vs lower torso.
            float offset = highDive
                ? HashRange(Id.Index, seedFrame, 193, -8f, -3f)
                : HashRange(Id.Index, seedFrame, 193,  0f,  5f);
            aimY = target.Position.Y + offset;
        }

        // Keep dive nadir clear of solid floor directly beneath aimX so the bird skims
        // cleanly without slamming prematurely into raised steps or terrain.
        if (chunks != null && TileQuery.IsSolidAt(chunks, aimX, aimY + BodyRadius + 1f))
        {
            int   gty    = (int)MathF.Floor((aimY + BodyRadius + 1f) / Chunk.TileSize);
            float clearY = gty * Chunk.TileSize - BodyRadius - 1.5f;
            if (clearY < aimY && aimY - clearY <= 18f)
                aimY = clearY;
        }
        return new Vector2(aimX, aimY);
    }

    private static bool TryFindFloorY(ChunkMap chunks, float worldX, float startY, float maxDepth, out float floorY)
    {
        floorY = 0f;
        if (chunks == null) return false;
        int gtx      = (int)MathF.Floor(worldX / Chunk.TileSize);
        int startRow = (int)MathF.Floor(startY / Chunk.TileSize);
        int endRow   = (int)MathF.Floor((startY + maxDepth) / Chunk.TileSize);
        for (int gty = startRow; gty <= endRow; gty++)
        {
            if (!chunks.IsSolidCell(gtx, gty)) continue;
            float topY = gty * Chunk.TileSize;
            if (topY >= startY)
            {
                floorY = topY;
                return true;
            }
        }
        return false;
    }

    private Vector2 ComputeSeparation(in EnemyContext ctx)
    {
        var spawner = ctx.Spawner;
        if (spawner == null) return Vector2.Zero;

        var   pos  = Body.Position;
        var   push = Vector2.Zero;
        foreach (var e in spawner.LiveEntities)
        {
            if (e == this || e.IsDead || e is not DiveBirdEnemy other || other.IsDying) continue;
            var   away = pos - other.Body.Position;
            float d    = away.Length();
            if (d >= SeparationRadius) continue;
            if (d < 1e-3f)
            {
                away = new Vector2(Id.Index < other.Id.Index ? -1f : 1f, (Id.Index & 1) == 0 ? -0.35f : 0.35f);
                d    = away.Length();
            }
            push += (away / d) * (1f - d / SeparationRadius);
        }
        if (push.LengthSquared() > 1.5f * 1.5f)
            push = Vector2.Normalize(push) * 1.5f;
        return push;
    }

    private static Vector2 ComputeTerrainPush(Vector2 pos, ChunkMap chunks)
    {
        if (chunks == null) return Vector2.Zero;

        float r  = AvoidRadius;
        int   x0 = (int)MathF.Floor((pos.X - r) / Chunk.TileSize);
        int   x1 = (int)MathF.Floor((pos.X + r) / Chunk.TileSize);
        int   y0 = (int)MathF.Floor((pos.Y - r) / Chunk.TileSize);
        int   y1 = (int)MathF.Floor((pos.Y + r) / Chunk.TileSize);

        var push = Vector2.Zero;
        for (int gy = y0; gy <= y1; gy++)
        for (int gx = x0; gx <= x1; gx++)
        {
            if (chunks.GetCellState(gx, gy) != TileState.Solid) continue;
            var   c    = new Vector2((gx + 0.5f) * Chunk.TileSize, (gy + 0.5f) * Chunk.TileSize);
            var   away = pos - c;
            float d    = away.Length();
            if (d >= r || d < 1e-3f) continue;
            push += (away / d) * (1f - d / r);
        }

        if (push.LengthSquared() > 1f) push.Normalize();
        return push;
    }

    private static void CountFlock(IEntitySpawner spawner, out int totalLive, out int activeDivers)
    {
        totalLive    = 0;
        activeDivers = 0;
        if (spawner == null) return;
        foreach (var e in spawner.LiveEntities)
        {
            if (e.IsDead || e is not DiveBirdEnemy b || b.IsDying) continue;
            totalLive++;
            if (b.Mode == DiveBirdMode.Windup || b.Mode == DiveBirdMode.Dive)
                activeDivers++;
        }
    }

    private static Vector2 SafeNormalize(Vector2 v, Vector2 fallback)
    {
        float lenSq = v.LengthSquared();
        return lenSq > 1e-6f ? v / MathF.Sqrt(lenSq) : fallback;
    }

    private static float WrapAnglePositive(float rad)
    {
        float r = rad % MathHelper.TwoPi;
        return r < 0f ? r + MathHelper.TwoPi : r;
    }

    // Pure deterministic integer hash (zero System.Random).
    private static uint HashU32(int a, int b, int salt)
    {
        unchecked
        {
            uint h = (uint)a * 374761393u + (uint)b * 668265263u + (uint)salt * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return h;
        }
    }

    private static float Hash01(int a, int b, int salt)
        => (HashU32(a, b, salt) & 0x00FFFFFFu) / 16777216f;

    private static float HashRange(int a, int b, int salt, float min, float max)
        => min + (max - min) * Hash01(a, b, salt);

    private static int HashRangeInt(int a, int b, int salt, int minInclusive, int maxInclusive)
    {
        int span = maxInclusive - minInclusive + 1;
        if (span <= 1) return minInclusive;
        return minInclusive + (int)(HashU32(a, b, salt) % (uint)span);
    }
}
