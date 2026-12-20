using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// ─────────────────────────────────────────────────────────────────────────────
//  THE HAND — a static boss with extreme block-placing abilities.
// ─────────────────────────────────────────────────────────────────────────────
//
// Run it: set "Stage": "hand" in game_config.json (Stages/HandBossStage.cs).
//
// A huge dark silhouette of a hand hangs in the middle of a closed Hardened arena and
// never moves. Its silhouette IS its animation: every attack has a gesture (the sim
// exposes only Gesture + GesturePhase + GestureWeight; Drawing/HandBossSprite renders
// it), and every attack has a long, readable wind-up.
//
//   ARC    (point)   two arc heads wait at the side walls with their whole path drawn,
//                    then sweep long undulating bands of stone and dirt across the arena
//                    toward where you stood — boss terrain laid like an avalanche with an
//                    endless meter (HandArcHead). Blocked by your placed tiles exactly as
//                    an avalanche is (ChunkMap.IsForeignToWave).
//   BLAST  (snap)    three blast markers, each centred on you at the moment it appears,
//                    each with a fixed fuse (HandBlastMarker).
//   SPIKE  (fist)    the fist clenches over a column marked through you; then a 2-wide
//                    stone spike erupts DOWN from the ceiling, hitting whatever its tip
//                    reaches and pinning you against the floor. Stops at your tiles.
//   CRUSH  (press)   the long one: the floor half and the ceiling half of the arena are
//                    marked, plus one green SAFE column near you. Then foam rises from the
//                    floor and descends from the ceiling across the whole width and meets
//                    in the middle, crushing far harder than player foam
//                    (PhysicsWorld.BossCrushWeight). Answers: get into the safe column, or
//                    build a floor plate and a roof — the fronts stop at your tiles like
//                    every boss wave. The foam is ordinary foam: gone FoamDecay's 4 s later.
//   PULSE  (spread)  when bombs or a pile of other entities sit near it, it splays its
//                    fingers and shoves every entity in range away (not players).
//
// Soft-lock rule: every cell the boss lays is SproutSource.Boss, so a finished stone/dirt
// cell breaks by itself ChunkMap.BossTileLifetime (10 s) later; foam keeps its 4 s.
//
// Memory (BrainScratch): I0 attack count (picks the next attack from Rotation), I1 the
// frame the next attack may start, F0 the frame of the last pulse, F1 the death clock.
// Dying: the killing hit leaves it at a sliver of HP, intangible, for DeathSeconds so the
// death gesture plays; then it dies for real.
//
// Randomness: Roll(frame, id, salt) — a pure hash, so a replay throws the same dice.

public enum HandGesture : byte { Open, Fist, Point, Snap, Press, Spread, Hurt, Death }

public static class HandBossTuning
{
    // First-pass numbers, chosen from player speeds (walk 60 px/s ≈ 5.5 tiles/s, jump ≈ 3
    // tiles) — tune by feel.
    public const float MaxHp          = 10f;
    public const float HalfWidth      = 17f;    // hurtbox 34 x 46 px
    public const float HalfHeight     = 23f;
    public const float DeathSeconds   = 1.5f;
    public const float RestSeconds    = 1.2f;   // between attacks
    public const float OpeningSeconds = 1.5f;   // before the first attack
    public const float AlertRange     = 900f;

    // Arc.
    public const float ArcWindup = 1.0f, ArcActive = 0.5f, ArcRecovery = 0.8f;
    public const float ArcSecondDelay  = 0.35f; // second head leaves this much later
    public const float ArcLengthScale  = 1.6f;  // × arena width
    public const float ArcExtraRest    = 1.0f;

    // Blast.
    public const float BlastWindup = 0.6f, BlastActive = 1.0f, BlastRecovery = 0.6f;
    public const int   BlastCount    = 3;
    public const float BlastInterval = 0.45f;

    // Spike.
    public const float SpikeWindup = 0.9f, SpikeActive = 1.5f, SpikeRecovery = 0.6f;
    public const float SpikeRowsPerSecond = 30f;   // requests; the visible spike grows at avalanche speed behind them
    public const float SpikeDamage        = 1.0f;
    public const float SpikeKnockback     = 320f;

    // Crush waves.
    public const float WaveWindup = 2.6f, WaveActive = 2.0f, WaveRecovery = 1.0f;
    public const float WaveRowsPerSecond = 10f;
    public const int   WaveGapWidth      = 4;     // tiles
    public const int   WaveGapMinOffset  = 4;     // tiles from the player's column
    public const int   WaveGapMaxOffset  = 9;
    public const float WaveWobbleRows    = 1.5f;
    public const float WaveExtraRest     = 2.0f;
    public const float WaveCrushDamage   = 1.5f;  // the sandwich hit, on top of the physical crush

    // Pulse.
    public const float PulseWindup = 0.45f, PulseActive = 0.35f, PulseRecovery = 0.5f;
    public const float PulseRadius   = 130f;     // reaches a bomb lying on a ledge or thrown up at it
    public const float PulseSpeed    = 320f;     // px/s outward the shove servos to
    public const float PulseAccel    = 3000f;    // px/s² cap
    public const float PulseCooldown = 3.0f;
    public const int   PulseTrigger  = 2;        // weight within PulseRadius (a bomb counts 2)
}

// ── Brain ───────────────────────────────────────────────────────────────────
public sealed class HandBossController : EnemyController
{
    public override EnemyInput Decide(in EnemyContext ctx)
    {
        var self = (HandBossEnemy)ctx.Self;
        var input = new EnemyInput { AimWorld = ctx.Target.Position };
        if (self.Dying || ctx.Dist > HandBossTuning.AlertRange) return input;

        if (ctx.Frame - (int)self.Scratch.F0 >= SimFrames.FromSeconds(HandBossTuning.PulseCooldown, ctx.Dt)
            && self.PushableWeight(ctx.Spawner) >= HandBossTuning.PulseTrigger)
        {
            input.WantAttack      = true;
            input.RequestedAction = HandBossEnemy.PulseIdx;
            return input;
        }
        if (ctx.Frame >= self.Scratch.I1)
        {
            input.WantAttack      = true;
            input.RequestedAction = HandBossEnemy.Rotation[self.Scratch.I0 % HandBossEnemy.Rotation.Length];
        }
        return input;
    }
}

// ── Attacks ─────────────────────────────────────────────────────────────────
// Equal priorities everywhere: a request only lands between attacks, never cutting one off.
public abstract class HandAttack : EnemyActionState
{
    protected abstract float Windup   { get; }
    protected abstract float Active   { get; }
    protected abstract float Recovery { get; }
    protected virtual  float ExtraRest => 0f;
    protected virtual  bool  Counts    => true;
    public    abstract HandGesture Gesture { get; }

    public override int  ActivePriority  => 50;
    public override int  PassivePriority => 50;
    public override bool RequestOnly     => true;
    public override bool CheckPreConditions(in EnemyContext ctx) => true;
    public override bool CheckConditions(in EnemyContext ctx, ref EnemyActionVars v)
        => v.TimeInState < Windup + Active + Recovery;

    public override void PopulateDurations(ref EnemyActionVars v)
    {
        v.WindupDuration   = Windup;
        v.ActiveDuration   = Active;
        v.RecoveryDuration = Recovery;
    }

    public override void Enter(in EnemyContext ctx, ref EnemyActionVars v)
    {
        v.TimeInState  = 0f;
        v.Committed    = true;
        v.LockedFacing = ctx.Facing;
        v.LockedAim    = ctx.Target.Position;
        v.HitId        = ctx.Spawner != null ? ctx.Spawner.HitIds.Next() : 0;
        PopulateDurations(ref v);
        if (Counts) ctx.Self.Scratch.I0++;
        OnEnter(in ctx, ref v);
    }

    public override void Exit(in EnemyContext ctx, ref EnemyActionVars v)
        => ctx.Self.Scratch.I1 = ctx.Frame + SimFrames.FromSeconds(HandBossTuning.RestSeconds + ExtraRest, Simulation.FixedDt);

    public override void Update(in EnemyContext ctx, ref EnemyActionVars v)
    {
        float prev = v.TimeInState;
        v.TimeInState += ctx.Dt;
        var self = (HandBossEnemy)ctx.Self;
        var chunks = ctx.Spawner?.Chunks;
        if (chunks == null) return;
        self.ScanArena(chunks);
        Tick(in ctx, self, chunks, ref v, prev, v.TimeInState);
    }

    protected virtual void OnEnter(in EnemyContext ctx, ref EnemyActionVars v) { }
    protected abstract void Tick(in EnemyContext ctx, HandBossEnemy self, ChunkMap chunks,
                                 ref EnemyActionVars v, float prev, float now);

    protected static bool Crossed(float prev, float now, float at) => prev < at && now >= at;
}

public sealed class HandArcAction : HandAttack
{
    protected override float Windup    => HandBossTuning.ArcWindup;
    protected override float Active    => HandBossTuning.ArcActive;
    protected override float Recovery  => HandBossTuning.ArcRecovery;
    protected override float ExtraRest => HandBossTuning.ArcExtraRest;
    public override HandGesture Gesture => HandGesture.Point;

    // Both heads are spawned at Enter and wait out the wind-up with their paths drawn.
    protected override void OnEnter(in EnemyContext ctx, ref EnemyActionVars v)
    {
        var self = (HandBossEnemy)ctx.Self;
        var chunks = ctx.Spawner?.Chunks;
        if (chunks == null) return;
        self.ScanArena(chunks);
        if (!self.ArenaValid) return;
        const float ts = Chunk.TileSize;
        var a = self.Arena;   // interior cells, inclusive
        float length = (a.Right - a.Left + 1) * ts * HandBossTuning.ArcLengthScale;
        int targetRow = (int)MathF.Floor(v.LockedAim.Y / ts);
        for (int k = 0; k < 2; k++)
        {
            int col = k == 0 ? a.Left : a.Right;
            int off = (int)MathF.Round((HandBossEnemy.Roll(ctx.Frame, self.Id.Index, 11 + k) - 0.5f) * 6f);
            int row = Math.Clamp(targetRow + off, a.Top + 2, a.Bottom - 1);
            var start = new Vector2((col + 0.5f) * ts, (row + 0.5f) * ts);
            var to = v.LockedAim - start;
            float h0 = MathF.Atan2(to.Y, to.X);
            int seed = (int)(HandBossEnemy.Roll(ctx.Frame, self.Id.Index, 21 + k) * 1024f);
            ctx.Spawner.SpawnEntity(new HandArcHead(start, h0, length,
                k == 0 ? TileType.Stone : TileType.Dirt, seed,
                HandBossTuning.ArcWindup + k * HandBossTuning.ArcSecondDelay));
        }
    }

    protected override void Tick(in EnemyContext ctx, HandBossEnemy self, ChunkMap chunks,
                                 ref EnemyActionVars v, float prev, float now) { }
}

public sealed class HandBlastAction : HandAttack
{
    protected override float Windup   => HandBossTuning.BlastWindup;
    protected override float Active   => HandBossTuning.BlastActive;
    protected override float Recovery => HandBossTuning.BlastRecovery;
    public override HandGesture Gesture => HandGesture.Snap;

    protected override void Tick(in EnemyContext ctx, HandBossEnemy self, ChunkMap chunks,
                                 ref EnemyActionVars v, float prev, float now)
    {
        for (int k = 0; k < HandBossTuning.BlastCount; k++)
        {
            if (!Crossed(prev, now, Windup + k * HandBossTuning.BlastInterval)) continue;
            // Centred on the player as the marker appears.
            ctx.Spawner.SpawnEntity(new HandBlastMarker(ctx.Target.Position, ctx.Spawner.HitIds.Next()));
        }
    }
}

public sealed class HandSpikeAction : HandAttack
{
    protected override float Windup   => HandBossTuning.SpikeWindup;
    protected override float Active   => HandBossTuning.SpikeActive;
    protected override float Recovery => HandBossTuning.SpikeRecovery;
    public override HandGesture Gesture => HandGesture.Fist;

    // The 2-wide column centred on the locked aim.
    public static int LeftColumn(in EnemyActionVars v) => (int)MathF.Round(v.LockedAim.X / Chunk.TileSize) - 1;

    protected override void Tick(in EnemyContext ctx, HandBossEnemy self, ChunkMap chunks,
                                 ref EnemyActionVars v, float prev, float now)
    {
        if (!self.ArenaValid || now < Windup || now >= Windup + Active) return;
        var a = self.Arena;
        var wave = self.Id;
        chunks.TouchWave(wave, HandBossEnemy.WaveDirection);
        int front = a.Top + (int)MathF.Floor((now - Windup) * HandBossTuning.SpikeRowsPerSecond);
        front = Math.Min(front, a.Bottom);
        int c0 = LeftColumn(in v);
        int tip = int.MinValue;
        for (int c = c0; c <= c0 + 1; c++)
        {
            if (c < a.Left || c > a.Right) continue;
            for (int r = a.Top; r <= front; r++)
            {
                if (chunks.Waves.IsWaveCell(wave, c, r))
                {
                    if (!chunks.GetCellState(c, r).IsOpen()) tip = Math.Max(tip, r);   // visible
                    continue;
                }
                if (chunks.IsForeignToWave(wave, c, r)) break;
                if (r != a.Top && !chunks.Waves.IsWaveCell(wave, c, r - 1)) break;
                chunks.TryRequestTile(c, r, TileType.Stone, wave, BlockOwnership.None, SproutSource.Boss);
            }
        }
        // The tip hurts where the spike is visibly arriving, not where it was requested.
        if (tip == int.MinValue || ctx.Hitboxes == null) return;
        const float ts = Chunk.TileSize;
        float x0 = c0 * ts, x1 = (c0 + 2) * ts;
        float y1 = (tip + 1) * ts + 2f, y0 = y1 - 3f * ts;
        float mid = (x0 + x1) * 0.5f;
        float side = ctx.Target.Position.X >= mid ? 1f : -1f;
        ctx.Hitboxes.Publish(new Hitbox(
            new BoundingBox(x0 - 2f, y0, x1 + 2f, y1), v.HitId,
            damage: HandBossTuning.SpikeDamage,
            knockbackImpulse: Vector2.Normalize(new Vector2(side, 0.5f)) * HandBossTuning.SpikeKnockback,
            owner: self.Faction, source: self.Id, debugColor: Color.LightGray,
            targets: HitTargets.EntitiesOnly, bodyDamage: HandBossTuning.SpikeDamage,
            hitstunSecondsOverride: 0.4f));
    }
}

public sealed class HandCrushAction : HandAttack
{
    protected override float Windup    => HandBossTuning.WaveWindup;
    protected override float Active    => HandBossTuning.WaveActive;
    protected override float Recovery  => HandBossTuning.WaveRecovery;
    protected override float ExtraRest => HandBossTuning.WaveExtraRest;
    public override HandGesture Gesture => HandGesture.Press;

    // The safe column: LockedAim.X becomes its LEFT cell index (as a float), picked
    // 4..9 tiles from the player toward the side with more room.
    protected override void OnEnter(in EnemyContext ctx, ref EnemyActionVars v)
    {
        var self = (HandBossEnemy)ctx.Self;
        var chunks = ctx.Spawner?.Chunks;
        if (chunks != null) self.ScanArena(chunks);
        if (!self.ArenaValid) return;
        var a = self.Arena;
        int pc = (int)MathF.Floor(ctx.Target.Position.X / Chunk.TileSize);
        int span = HandBossTuning.WaveGapMaxOffset - HandBossTuning.WaveGapMinOffset;
        int off = HandBossTuning.WaveGapMinOffset
                + (int)(HandBossEnemy.Roll(ctx.Frame, self.Id.Index, 31) * (span + 1));
        off = Math.Min(off, HandBossTuning.WaveGapMaxOffset);
        int dir = (a.Right - pc) >= (pc - a.Left) ? 1 : -1;
        int centre = pc + dir * off;
        int left = Math.Clamp(centre - HandBossTuning.WaveGapWidth / 2, a.Left, a.Right - HandBossTuning.WaveGapWidth + 1);
        v.LockedAim = new Vector2(left, 0f);
    }

    public static int GapLeft(in EnemyActionVars v) => (int)v.LockedAim.X;

    public static int MidRow(in HandBossEnemy.ArenaCells a) => (a.Top + a.Bottom) / 2;

    protected override void Tick(in EnemyContext ctx, HandBossEnemy self, ChunkMap chunks,
                                 ref EnemyActionVars v, float prev, float now)
    {
        if (!self.ArenaValid || now < Windup || now >= Windup + Active) return;
        var a = self.Arena;
        var wave = self.Id;
        chunks.TouchWave(wave, HandBossEnemy.WaveDirection);
        float t = now - Windup;
        float rows = t * HandBossTuning.WaveRowsPerSecond;
        int mid = MidRow(in a);
        int g0 = GapLeft(in v), g1 = g0 + HandBossTuning.WaveGapWidth - 1;
        for (int c = a.Left; c <= a.Right; c++)
        {
            if (c >= g0 && c <= g1) continue;
            float wob = HandBossTuning.WaveWobbleRows * MathF.Sin(c * 0.45f + t * 4f);
            int reach = Math.Max(0, (int)MathF.Floor(rows + wob));
            // Floor half, rising: rows Bottom .. max(mid, Bottom - reach + 1).
            int topF = Math.Max(mid, a.Bottom - reach + 1);
            for (int r = a.Bottom; r >= topF; r--)
                if (!Fill(chunks, wave, c, r, r + 1)) break;
            // Ceiling half, descending: rows Top .. min(mid - 1, Top + reach - 1).
            int botC = Math.Min(mid - 1, a.Top + reach - 1);
            for (int r = a.Top; r <= botC; r++)
                if (!Fill(chunks, wave, c, r, r - 1)) break;
        }
        Squeeze(in ctx, self, chunks, v.HitId);
    }

    // The crush itself, on top of whatever the physics bills (a wave pin, crushed
    // sprouts at PhysicsWorld.BossCrushWeight): a player sandwiched between the two halves
    // — this wave's foam within a tile above their head AND below their feet — takes one
    // heavy hit per wave. Nobody in the safe column or in a pocket of their own tiles is
    // ever sandwiched, since neither has this wave's foam on both sides.
    private static void Squeeze(in EnemyContext ctx, HandBossEnemy self, ChunkMap chunks, int hitId)
    {
        if (ctx.Hitboxes == null || ctx.Spawner == null) return;
        foreach (var p in ctx.Spawner.Players)
        {
            if (p == null || !p.IsAlive || p.Faction == self.Faction) continue;
            var b = p.Body.Bounds;
            int c = (int)MathF.Floor(p.Body.Position.X / Chunk.TileSize);
            bool above = Own(chunks, self.Id, c, b.Top - 1f) || Own(chunks, self.Id, c, b.Top - Chunk.TileSize);
            bool below = Own(chunks, self.Id, c, b.Bottom + 1f) || Own(chunks, self.Id, c, b.Bottom + Chunk.TileSize);
            if (!above || !below) continue;
            ctx.Hitboxes.Publish(new Hitbox(
                b, hitId, damage: HandBossTuning.WaveCrushDamage, knockbackImpulse: Vector2.Zero,
                owner: self.Faction, source: self.Id, debugColor: Color.White,
                targets: HitTargets.EntitiesOnly, bodyDamage: HandBossTuning.WaveCrushDamage,
                hitstunSecondsOverride: 0.5f, guardBreak: true));
        }
    }

    private static bool Own(ChunkMap chunks, EntityId wave, int c, float y)
    {
        int r = (int)MathF.Floor(y / Chunk.TileSize);
        return chunks.Waves.IsWaveCell(wave, c, r) && !chunks.GetCellState(c, r).IsOpen();
    }

    // One cell of a front. False = this column's front is blocked here. Arena rock
    // (Hardened: the floor, the ceiling, a ledge) is not shelter: the front passes over it
    // and re-roots on its far face. Anything else foreign — the player's tiles, an arc,
    // a spike — blocks the column, which is what makes a built pocket a real answer.
    private static bool Fill(ChunkMap chunks, EntityId wave, int c, int r, int parentRow)
    {
        if (chunks.Waves.IsWaveCell(wave, c, r)) return true;
        if (chunks.IsForeignToWave(wave, c, r)) return IsRock(chunks, c, r);
        bool rooted = IsRock(chunks, c, parentRow) || chunks.Waves.IsWaveCell(wave, c, parentRow);
        if (!rooted) return false;
        chunks.TryRequestTile(c, r, TileType.Foam, wave, BlockOwnership.None, SproutSource.Boss);
        return true;
    }

    private static bool IsRock(ChunkMap chunks, int c, int r)
        => chunks.GetCellState(c, r) == TileState.Solid && chunks.GetCellType(c, r) == TileType.Hardened;
}

public sealed class HandPulseAction : HandAttack
{
    protected override float Windup   => HandBossTuning.PulseWindup;
    protected override float Active   => HandBossTuning.PulseActive;
    protected override float Recovery => HandBossTuning.PulseRecovery;
    protected override bool  Counts   => false;
    public override HandGesture Gesture => HandGesture.Spread;

    protected override void OnEnter(in EnemyContext ctx, ref EnemyActionVars v)
        => ctx.Self.Scratch.F0 = ctx.Frame;

    // Straight onto each body's force accumulator, as Stormcaller's gale does — forces
    // integrate after every update, so this is order-independent.
    protected override void Tick(in EnemyContext ctx, HandBossEnemy self, ChunkMap chunks,
                                 ref EnemyActionVars v, float prev, float now)
    {
        if (now < Windup || now >= Windup + Active || ctx.Spawner == null) return;
        var c = self.Body.Position;
        foreach (var e in ctx.Spawner.LiveEntities)
        {
            if (!HandBossEnemy.IsPushable(self, e)) continue;
            var d = e.Body.Position - c;
            float dist = d.Length();
            if (dist > HandBossTuning.PulseRadius) continue;
            var dir = dist > 1e-3f ? d / dist : new Vector2(0f, -1f);
            float vOut = Vector2.Dot(e.Body.Velocity, dir);
            if (vOut >= HandBossTuning.PulseSpeed) continue;
            float a = MathF.Min(HandBossTuning.PulseAccel, (HandBossTuning.PulseSpeed - vOut) / ctx.Dt);
            // Weightless while the blast holds it, so the shove carries it straight out
            // instead of dropping it under the hand.
            e.Body.AppliedForce += dir * a - Simulation.Gravity * e.GravityScale;
        }
    }
}

// ── Body ────────────────────────────────────────────────────────────────────
public sealed class HandBossEnemy : EnemyEntity, ITelegraphSource
{
    public const int ArcIdx = 0, BlastIdx = 1, SpikeIdx = 2, CrushIdx = 3, PulseIdx = 4;
    // The fight loop: arcs, blasts and spikes, and every sixth attack the crushing waves.
    public static readonly int[] Rotation = { ArcIdx, BlastIdx, SpikeIdx, ArcIdx, BlastIdx, CrushIdx };

    public override EntityKind Kind      => EntityKind.HandBoss;

    // The recorded direction of the boss's own wave (its Id tags the spike and the crush
    // foam). Straight down, which is what the spike and the ceiling front do. It also
    // matters to TerrainCarriedState: a body within ~4 tiles of growing wave-tagged
    // volumes is "ridden" along the wave's recorded direction, so with a rising direction
    // a player standing in the crush's safe column would be lifted out of it by the floor
    // front beside them. Pointing down, the ride holds them on the floor instead.
    public static readonly Vector2 WaveDirection = new(0f, 100f);
    public override string     BossTitle => "The Hand";

    private static readonly Color BodyColor = new(24, 16, 34);

    public HandBossEnemy(Vector2 pos)
        : base(new PhysicsBody(Polygon.CreateRectangle(HandBossTuning.HalfWidth * 2f, HandBossTuning.HalfHeight * 2f), pos),
               health: HandBossTuning.MaxHp,
               movement: new List<EnemyMovementState> { new EnemyIdleState() },
               actions: new List<EnemyActionState>
               {
                   new HandArcAction(),     // 0
                   new HandBlastAction(),   // 1
                   new HandSpikeAction(),   // 2
                   new HandCrushAction(),   // 3
                   new HandPulseAction(),   // 4
               },
               controller: new HandBossController())
    {
        Mass    = 50f;
        Rooted  = true;
        Color   = Color.Transparent;
        Sprite  = new HandBossSprite();
        Scratch.I1 = SimFrames.FromSeconds(HandBossTuning.OpeningSeconds, Simulation.FixedDt);
        Scratch.F0 = -SimFrames.FromSeconds(HandBossTuning.PulseCooldown, Simulation.FixedDt);   // pulse ready at once
    }

    // ── Dying ──
    public bool  Dying       => Scratch.F1 > 0f;
    public float DeathPhase  => Dying ? MathHelper.Clamp(1f - Scratch.F1 / HandBossTuning.DeathSeconds, 0f, 1f) : 0f;

    public override Vector2 OnHit(in Hitbox hit, in Hurtbox myHurtbox)
    {
        if (Dying) return Vector2.Zero;
        var d = base.OnHit(in hit, in myHurtbox);
        if (Health <= 0f)
        {
            Health     = 1e-3f;
            Scratch.F1 = HandBossTuning.DeathSeconds;
        }
        return d;
    }

    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (Dying) return;
        base.PublishHurtboxes(world);
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (IsDead) return;
        if (Dying)
        {
            Scratch.F1 -= dt;
            if (Scratch.F1 <= 0f) { Scratch.F1 = 0f; Health = 0f; }
            return;
        }
        if (spawner?.Chunks != null) ScanArena(spawner.Chunks);
        base.Update(dt, player, hitboxes, spawner);
    }

    // ── Arena ──
    // The open rectangle around the hand, bounded by Hardened rock: scanned out from the
    // hand's cell along its row and column. Transient (never snapshotted): Hardened never
    // changes, so it is a pure function of the terrain, rebuilt every Update before any
    // sim read; only Telegraph (render) can see a frame-stale copy.
    public readonly struct ArenaCells
    {
        public readonly int Left, Top, Right, Bottom;   // interior cells, inclusive
        public ArenaCells(int l, int t, int r, int b) { Left = l; Top = t; Right = r; Bottom = b; }
    }
    public ArenaCells Arena { get; private set; }
    public bool       ArenaValid { get; private set; }
    private const int ArenaScan = 80;

    public void ScanArena(ChunkMap chunks)
    {
        int cx = (int)MathF.Floor(Body.Position.X / Chunk.TileSize);
        int cy = (int)MathF.Floor(Body.Position.Y / Chunk.TileSize);
        int l = Walk(chunks, cx, cy, -1, 0), r = Walk(chunks, cx, cy, 1, 0);
        int t = Walk(chunks, cx, cy, 0, -1), b = Walk(chunks, cx, cy, 0, 1);
        ArenaValid = l != int.MinValue && r != int.MinValue && t != int.MinValue && b != int.MinValue;
        if (ArenaValid) Arena = new ArenaCells(l, t, r, b);
    }

    // Last non-Hardened cell before the first Hardened one along (dx, dy); MinValue if none.
    private static int Walk(ChunkMap chunks, int x, int y, int dx, int dy)
    {
        for (int i = 1; i <= ArenaScan; i++)
        {
            int px = x + dx * i, py = y + dy * i;
            if (chunks.GetCellState(px, py) == TileState.Solid && chunks.GetCellType(px, py) == TileType.Hardened)
                return dx != 0 ? px - dx : py - dy;
        }
        return int.MinValue;
    }

    // ── Pulse helpers ──
    public static bool IsPushable(Entity self, Entity e)
        => e != null && e != self && !e.IsDead && !e.Rooted && e.Faction != Faction.Enemy && e.Body != null;

    public int PushableWeight(IEntitySpawner spawner)
    {
        if (spawner == null) return 0;
        int w = 0;
        var c = Body.Position;
        foreach (var e in spawner.LiveEntities)
        {
            if (!IsPushable(this, e)) continue;
            if (Vector2.DistanceSquared(e.Body.Position, c) > HandBossTuning.PulseRadius * HandBossTuning.PulseRadius) continue;
            w += e.Kind == EntityKind.TntExplosive ? 2 : 1;
        }
        return w;
    }

    // Pure dice on (frame, id, salt) in [0, 1).
    public static float Roll(int frame, int id, int salt)
    {
        unchecked
        {
            uint h = (uint)frame * 0x9E3779B1u ^ (uint)id * 0x85EBCA77u ^ (uint)salt * 0xC2B2AE3Du;
            h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
            return (h >> 8) / 16777216f;
        }
    }

    // ── Gesture (the only thing Drawing reads to animate the hand) ──
    public HandGesture Gesture
    {
        get
        {
            if (Dying) return HandGesture.Death;
            int i = CurrentActionIndex;
            return i switch
            {
                ArcIdx   => HandGesture.Point,
                BlastIdx => HandGesture.Snap,
                SpikeIdx => HandGesture.Fist,
                CrushIdx => HandGesture.Press,
                PulseIdx => HandGesture.Spread,
                _        => HandGesture.Open,
            };
        }
    }

    // 0..1 through the whole gesture: the wind-up maps to 0..0.6 so every pose's "moment"
    // (the snap, the clench, the press) lands as the attack goes live; active + recovery
    // map to 0.6..1.
    public float GesturePhase
    {
        get
        {
            if (Dying) return DeathPhase;
            if (CurrentActionIndex < 0) return 0f;
            ref readonly var v = ref CurrentActionVars;
            float t = v.TimeInState;
            if (t < v.WindupDuration) return 0.6f * t / MathF.Max(v.WindupDuration, 1e-3f);
            float rest = v.ActiveDuration + v.RecoveryDuration;
            return 0.6f + 0.4f * MathHelper.Clamp((t - v.WindupDuration) / MathF.Max(rest, 1e-3f), 0f, 1f);
        }
    }

    // 0..1 blend from the open hand toward the gesture's pose: in over the first 0.25 s of
    // the wind-up, out over the recovery.
    public float GestureWeight
    {
        get
        {
            if (Dying) return 1f;
            if (CurrentActionIndex < 0) return 0f;
            ref readonly var v = ref CurrentActionVars;
            float t = v.TimeInState;
            float inW = MathHelper.Clamp(t / MathF.Min(0.25f, MathF.Max(v.WindupDuration, 1e-3f)), 0f, 1f);
            float end = v.WindupDuration + v.ActiveDuration;
            float outW = v.RecoveryDuration > 1e-3f ? 1f - MathHelper.Clamp((t - end) / v.RecoveryDuration, 0f, 1f) : 1f;
            return MathF.Min(inW, outW);
        }
    }

    public float GestureAim
    {
        get
        {
            var d = (CurrentActionIndex >= 0 ? CurrentActionVars.LockedAim : Body.Position + new Vector2(Facing, 0f)) - Body.Position;
            return MathF.Atan2(d.Y, d.X);
        }
    }

    public override void SyncSprite()
    {
        if (Sprite is HandBossSprite s)
        {
            s.Position = Body.Position;
            s.Gesture  = Gesture;
            s.Phase    = GesturePhase;
            s.Weight   = GestureWeight;
            s.Aim      = GestureAim;
            s.Facing   = Facing == 0 ? 1 : Facing;
            s.HitGeneration = HitGeneration;
        }
        else base.SyncSprite();
    }

    // ── Telegraphs (render-only) ──
    private static readonly Color WarnFoam = new(235, 240, 255);
    private static readonly Color Safe     = new(90, 255, 140);
    private static readonly Color Stone    = new(200, 205, 220);

    public override void Telegraph(TelegraphList t)
    {
        if (IsDead || Dying || !ArenaValid) return;
        const float ts = Chunk.TileSize;
        var a = Arena;
        ref readonly var v = ref CurrentActionVars;
        float time = v.TimeInState;
        switch (CurrentActionIndex)
        {
            case SpikeIdx:
            {
                if (time >= v.WindupDuration + v.ActiveDuration) break;
                int c0 = HandSpikeAction.LeftColumn(in v);
                float x = c0 * ts, w = 2f * ts, top = a.Top * ts, bot = (a.Bottom + 1) * ts;
                float u = MathHelper.Clamp(time / v.WindupDuration, 0f, 1f);
                float flick = u > 0.7f ? 0.5f + 0.5f * MathF.Sin(time * 40f) : 0f;
                var col = Color.Lerp(Stone, Color.White, flick);
                t.Box(x, top, w, (bot - top) * u, col * 0.22f);
                t.Line(new Vector2(x, top), new Vector2(x, bot), col * 0.8f, 1.5f);
                t.Line(new Vector2(x + w, top), new Vector2(x + w, bot), col * 0.8f, 1.5f);
                for (float y = top + 10f; y < top + (bot - top) * u; y += 18f)
                {
                    var c = new Vector2(x + w * 0.5f, y);
                    t.Line(c + new Vector2(-6f, -4f), c, col, 1.5f);
                    t.Line(c + new Vector2(6f, -4f), c, col, 1.5f);
                }
                break;
            }
            case CrushIdx:
            {
                if (time >= v.WindupDuration + v.ActiveDuration) break;
                float u = MathHelper.Clamp(time / v.WindupDuration, 0f, 1f);
                int mid = HandCrushAction.MidRow(in a);
                float x0 = a.Left * ts, x1 = (a.Right + 1) * ts;
                float top = a.Top * ts, midY = mid * ts, bot = (a.Bottom + 1) * ts;
                int g0 = HandCrushAction.GapLeft(in v);
                float gx0 = g0 * ts, gx1 = (g0 + HandBossTuning.WaveGapWidth) * ts;
                float alpha = time < v.WindupDuration ? 0.08f + 0.22f * u + 0.08f * MathF.Sin(time * 9f) : 0.12f;
                // The two halves, minus the safe column.
                t.Box(x0, midY, gx0 - x0, bot - midY, WarnFoam * alpha);
                t.Box(gx1, midY, x1 - gx1, bot - midY, WarnFoam * alpha);
                t.Box(x0, top, gx0 - x0, midY - top, WarnFoam * alpha);
                t.Box(gx1, top, x1 - gx1, midY - top, WarnFoam * alpha);
                // The fronts' meeting line, and arrows showing which way each comes.
                t.Line(new Vector2(x0, midY), new Vector2(x1, midY), WarnFoam * 0.7f, 1.5f);
                for (float x = x0 + 12f; x < x1; x += 30f)
                {
                    if (x > gx0 - 6f && x < gx1 + 6f) continue;
                    var up = new Vector2(x, bot - 10f - 20f * u);
                    t.Line(up + new Vector2(-5f, 5f), up, WarnFoam * 0.8f, 1.5f);
                    t.Line(up + new Vector2(5f, 5f), up, WarnFoam * 0.8f, 1.5f);
                    var dn = new Vector2(x, top + 10f + 20f * u);
                    t.Line(dn + new Vector2(-5f, -5f), dn, WarnFoam * 0.8f, 1.5f);
                    t.Line(dn + new Vector2(5f, -5f), dn, WarnFoam * 0.8f, 1.5f);
                }
                // The safe column: bright, outlined, with a pulsing fill.
                float s = 0.18f + 0.12f * (0.5f + 0.5f * MathF.Sin(time * 6f));
                t.Box(gx0, top, gx1 - gx0, bot - top, Safe * s);
                t.Line(new Vector2(gx0, top), new Vector2(gx0, bot), Safe, 2f);
                t.Line(new Vector2(gx1, top), new Vector2(gx1, bot), Safe, 2f);
                break;
            }
            case PulseIdx:
            {
                float r = HandBossTuning.PulseRadius;
                if (time < v.WindupDuration)
                    t.Ring(Body.Position, r, new Color(180, 140, 255) * (0.3f + 0.5f * time / v.WindupDuration), segments: 32, thickness: 1.5f);
                else if (time < v.WindupDuration + v.ActiveDuration)
                {
                    float u = (time - v.WindupDuration) / v.ActiveDuration;
                    t.Ring(Body.Position, r * (0.3f + 0.7f * u), new Color(200, 170, 255) * (1f - u * 0.6f), segments: 32, thickness: 3f);
                }
                break;
            }
        }
    }
}
