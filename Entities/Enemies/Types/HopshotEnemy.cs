using System;
using Microsoft.Xna.Framework;

namespace MTile;

// ─────────────────────────────────────────────────────────────────────────────
//  HOPSHOT — a two-phase skirmisher: relocate by hopping, then unload.
// ─────────────────────────────────────────────────────────────────────────────
//
// Run it:   set "Stage": "hopshot" in configs/game_config.json.
//
// The loop it plays, forever:
//
//   RELOCATE   It crouches (the tell) and hops to a spot the brain picked: on
//              solid ground, at its preferred stand-off from the target, with a
//              clear line of fire. Between hops it can only creep — this is the
//              window to run it down.
//   BARRAGE    Once it has landed somewhere it can shoot from, it plants, winds
//              up along a visible aim line, and fires a fast burst. The stream
//              tracks the target at a limited turn rate, so moving across it (or
//              breaking the sightline, or guarding) beats it; standing still
//              eats the whole burst.
//
// After every barrage it MUST hop at least once before it may fire again, so it
// never turrets from one spot. A hit staggers it and cancels a barrage in
// progress, which also sends it back to relocating.
//
// Pieces (same split as TemplateEnemy.cs):
//   HopshotController     the brain: phase bookkeeping + hop planning
//   HopshotCreepState     legs, slow walk between hops
//   HopshotHopState       legs, crouch → brain-chosen ballistic launch → land
//   HopshotBarrageAction  arms, windup → burst → recovery
//   HopshotBolt           the round: bursts on the first block it touches
//   HopshotEnemy          the entity; draws its own figure in Telegraph
//
// Rollback: the brain's memory is ctx.Self.Scratch (F0 = seconds settled on the
// ground since the last landing / barrage, I0 = 1 once it has relocated since its
// last barrage). The action's sweeping aim lives in EnemyActionVars.LockedAim.
// Both are snapshotted by EnemyEntity; nothing else here holds state.
public static class HopshotTuning
{
    // ── Spacing ──
    public const float PreferredRange = 170f;   // where a hop tries to land, from the target
    public const float ShootMinRange  = 60f;    // closer than this it won't fire — it wants out
    public const float ShootMaxRange  = 330f;
    public const float AlertRange     = 560f;   // beyond this it sits still

    // ── Pacing (seconds) ──
    public const float RestAfterBarrage = 1.0f; // creep time before the first hop away
    public const float RestBetweenHops  = 0.6f; // creep time before hopping again from a bad spot
    public const float SettleTime       = 0.2f; // on the ground this long before a barrage may start

    public const float CreepSpeed = 10f;        // px/s — "very slow"

    // ── Barrage ──
    public const int   Shots         = 6;
    public const float ShotInterval  = 0.08f;
    public const float Windup        = 0.45f;
    public const float Recovery      = 0.5f;
    public const float ShotSpeed     = 620f;
    public const float ShotDamage    = 0.4f;    // per shot, HP; ≤ 0.5 so a held guard blocks it
    // Aim turn rates, degrees per second. Fast while winding up (the line finds
    // you), slow once firing (you can outrun the stream).
    public const float WindupTurnDeg = 240f;
    public const float BurstTurnDeg  = 55f;
    // Each round leaves up to this far off the aim line, and this much off the speed.
    public const float ScatterDeg    = 5f;
    public const float SpeedScatter  = 0.12f;

    // ── Bolt burst (on touching a block) ──
    public const float BurstHalfSize   = 9f;    // px, the blast box
    public const float BurstTileDamage = 2.5f;  // tile HP per burst (dirt 6, stone 12)
    public const float BurstSplash     = 0.2f;  // HP to a body caught in the burst
}

// ── THE BRAIN ───────────────────────────────────────────────────────────────
public sealed class HopshotController : EnemyController
{
    // Horizontal hop distances it considers, each tried to both sides.
    private static readonly float[] HopRuns = { 48f, 80f, 112f, 144f, 176f };
    private const float MaxRise = 88f;      // how far above itself a landing may be
    private const float MaxDrop = 176f;     // …and below
    private const float BlockedSightPenalty = 260f;

    public override EnemyInput Decide(in EnemyContext ctx)
    {
        var self   = ctx.Self;
        var chunks = ctx.Spawner?.Chunks;
        ref var mem = ref self.Scratch;

        var   to   = ctx.ToPlayer;
        float dist = to.Length();
        bool  grounded = HopshotSense.Grounded(self, chunks);

        // Phase bookkeeping. A barrage in flight resets everything: it has to
        // relocate again afterwards. Leaving the ground is what counts as
        // relocating (being knocked into the air while staggered does not).
        if (self.IsActionCommitted)
        {
            mem.F0 = 0f;
            mem.I0 = 0;
        }
        else if (!grounded)
        {
            mem.F0 = 0f;
            if (!self.IsStaggered) mem.I0 = 1;
        }
        else if (!self.IsStaggered)
        {
            mem.F0 += ctx.Dt;
        }

        var input = new EnemyInput { AimWorld = ctx.Target.Position };
        if (dist > HopshotTuning.AlertRange) return input;

        bool relocated = mem.I0 != 0;
        bool canShootFromHere =
            dist >= HopshotTuning.ShootMinRange && dist <= HopshotTuning.ShootMaxRange &&
            EnemyAim.HasLineOfSight(self.Body.Position, ctx.Target.Position, chunks, 16f);

        // BARRAGE: landed, settled, and this spot works.
        input.WantAttack = relocated && grounded && canShootFromHere && mem.F0 >= HopshotTuning.SettleTime;

        // Creep toward the preferred stand-off while resting.
        int side = to.X >= 0f ? 1 : -1;
        if      (dist > HopshotTuning.PreferredRange + 24f) input.MoveDir.X =  side;
        else if (dist < HopshotTuning.PreferredRange - 24f) input.MoveDir.X = -side;

        // RELOCATE: rested long enough → ask the legs for a hop. Stays set through
        // the crouch, so the launch frame reads a trajectory planned that frame.
        float rest = relocated ? HopshotTuning.RestBetweenHops : HopshotTuning.RestAfterBarrage;
        if (grounded && !self.IsActionCommitted && mem.F0 >= rest)
            input.JumpVelocity = PlanHop(in ctx, chunks);

        return input;
    }

    // Pick the best landing among a fixed fan of candidates and return the launch
    // velocity that reaches it. Deterministic: fixed candidate order, first best wins.
    private static Vector2 PlanHop(in EnemyContext ctx, ChunkMap chunks)
    {
        var   self  = ctx.Self;
        var   from  = self.Body.Position;
        float halfH = self.Body.Bounds.Height * 0.5f;
        float halfW = self.Body.Bounds.Width  * 0.5f;
        float g     = Simulation.WorldGravityY * self.GravityScale;

        // Judge landings against where the target is heading, not where it is, so
        // a player running at it gets hopped away from rather than landed on.
        var tv = ctx.Target.Velocity;
        var target = ctx.Target.Position + new Vector2(MathHelper.Clamp(tv.X, -200f, 200f) * 0.4f, 0f);

        float   bestScore = float.MaxValue;
        Vector2 best      = Vector2.Zero;

        for (int i = 0; i < HopRuns.Length * 2; i++)
        {
            float dx = HopRuns[i / 2] * ((i & 1) == 0 ? 1f : -1f);
            float x  = from.X + dx;

            if (chunks == null)
            {
                // No terrain to read (headless stub): assume level ground.
                Consider(new Vector2(x, from.Y));
                continue;
            }

            // Every standable surface in this column within reach is a candidate.
            int gtx  = (int)MathF.Floor(x / Chunk.TileSize);
            int top  = (int)MathF.Floor((from.Y - MaxRise) / Chunk.TileSize);
            int bot  = (int)MathF.Floor((from.Y + MaxDrop) / Chunk.TileSize);
            for (int gty = top; gty <= bot; gty++)
            {
                if (!chunks.IsSolidCell(gtx, gty) || chunks.IsSolidCell(gtx, gty - 1) || chunks.IsSolidCell(gtx, gty - 2))
                    continue;
                var land = new Vector2(x, gty * Chunk.TileSize - halfH);
                // The body has to fit sideways too.
                if (TileQuery.IsSolidAt(chunks, x - halfW, land.Y) || TileQuery.IsSolidAt(chunks, x + halfW, land.Y))
                    continue;
                Consider(land);
            }
        }

        // Boxed in (no reachable landing): a short blind hop away from the target,
        // so it never just stands there.
        if (bestScore == float.MaxValue)
        {
            float away = ctx.ToPlayer.X >= 0f ? -1f : 1f;
            return Launch(new Vector2(away * 48f, 0f), g);
        }
        return best;

        void Consider(Vector2 land)
        {
            var launch = Launch(land - from, g);
            if (!ArcClear(chunks, from, launch, g, FlightTime(land.X - from.X), halfH)) return;

            float d   = Vector2.Distance(land, target);
            float err = d - HopshotTuning.PreferredRange;
            // Landing too close is worse than landing too far.
            float score = err < 0f ? -2f * err : err;
            if (!EnemyAim.HasLineOfSight(land, target, chunks, 16f)) score += BlockedSightPenalty;
            if (score < bestScore) { bestScore = score; best = launch; }
        }
    }

    // Longer hops hang a little longer, so the arc keeps its shape.
    private static float FlightTime(float dx) => 0.5f + 0.0015f * MathF.Abs(dx);

    //     p(T) = p0 + v·T + ½·g·T²   ⇒   v = Δ/T − ½·g·T
    // then padded for the quadratic air drag every enemy body carries, which the
    // closed form ignores (first-order: the body loses ~½·k·|v|·T of its speed).
    private static Vector2 Launch(Vector2 delta, float g)
    {
        float T = FlightTime(delta.X);
        var v = new Vector2(delta.X / T, delta.Y / T - 0.5f * g * T);
        return v * (1f + 0.5f * EnemyEntity.DefaultQuadraticDrag * v.Length() * T);
    }

    // Sample the arc for terrain in the way (body centre and head).
    private static bool ArcClear(ChunkMap chunks, Vector2 from, Vector2 v, float g, float T, float halfH)
    {
        if (chunks == null) return true;
        const int Samples = 8;
        for (int k = 1; k < Samples; k++)
        {
            float t = T * k / Samples;
            float x = from.X + v.X * t;
            float y = from.Y + v.Y * t + 0.5f * g * t * t;
            if (TileQuery.IsSolidAt(chunks, x, y) || TileQuery.IsSolidAt(chunks, x, y - halfH)) return false;
        }
        return true;
    }
}

internal static class HopshotSense
{
    // Standing on something: a solid cell just under the body's feet. With no
    // terrain to ask (headless stub), "not moving vertically" stands in.
    public static bool Grounded(EnemyEntity self, ChunkMap chunks)
    {
        var body = self.Body;
        if (chunks == null) return MathF.Abs(body.Velocity.Y) < 5f;
        var   b = body.Bounds;
        float y = b.Bottom + 3f;
        return TileQuery.IsSolidAt(chunks, b.CenterX, y)
            || TileQuery.IsSolidAt(chunks, b.Left  + 2f, y)
            || TileQuery.IsSolidAt(chunks, b.Right - 2f, y);
    }
}

// ── THE LEGS: creep ─────────────────────────────────────────────────────────
// The slow shuffle between hops. Reads the brain's MoveDir and nothing else.
public class HopshotCreepState : EnemyMovementState
{
    public override int ActivePriority  => 20;
    public override int PassivePriority => 15;

    public override bool CheckPreConditions(in EnemyContext ctx)
        => !ctx.Self.IsActionCommitted && MathF.Abs(ctx.Input.MoveDir.X) > 0.1f
           && HopshotSense.Grounded(ctx.Self, ctx.Spawner?.Chunks);

    public override bool CheckConditions(in EnemyContext ctx, ref EnemyMovementVars v)
        => CheckPreConditions(in ctx);

    public override void Update(in EnemyContext ctx, ref EnemyMovementVars v)
    {
        v.TimeInState += ctx.Dt;
        ctx.Self.Body.Velocity.X = MathF.Sign(ctx.Input.MoveDir.X) * HopshotTuning.CreepSpeed * ctx.Self.MoveScale;
    }
}

// ── THE LEGS: hop ───────────────────────────────────────────────────────────
// Crouch (the tell), then launch with exactly the velocity the brain asked for
// (EnemyInput.JumpVelocity), then ride the arc with no control until it lands.
// Unlike EnemyHopState this does not aim at the target: where to go is the
// brain's decision.
public class HopshotHopState : EnemyMovementState
{
    public const float Crouch = 0.32f;
    protected virtual float CrouchTime => Crouch;
    // Grace after takeoff, while the feet are still within reach of the ground.
    protected virtual float MinAirTime => 0.12f;
    protected virtual float MaxAirTime => 2.0f;
    protected virtual Color TellColor  => new(120, 230, 160);

    public override int ActivePriority  => 34;
    public override int PassivePriority => 30;

    public override bool CheckPreConditions(in EnemyContext ctx)
        => !ctx.Self.IsActionCommitted
           && ctx.Input.JumpVelocity != Vector2.Zero
           && HopshotSense.Grounded(ctx.Self, ctx.Spawner?.Chunks);

    public override bool CheckConditions(in EnemyContext ctx, ref EnemyMovementVars v)
    {
        float t = v.TimeInState;
        // A barrage that starts mid-crouch cancels the hop.
        if (t < CrouchTime)               return !ctx.Self.IsActionCommitted;
        if (t < CrouchTime + MinAirTime)  return true;
        if (t >= CrouchTime + MaxAirTime) return false;
        return !HopshotSense.Grounded(ctx.Self, ctx.Spawner?.Chunks);
    }

    public override void Update(in EnemyContext ctx, ref EnemyMovementVars v)
    {
        float prev = v.TimeInState;
        v.TimeInState += ctx.Dt;

        if (v.TimeInState < CrouchTime)
        {
            ctx.Self.Body.Velocity.X *= 0.7f;
            return;
        }

        // True on exactly one frame per hop at a fixed timestep, so the launch
        // needs no "already fired" flag in the snapshot.
        if (prev < CrouchTime && ctx.Input.JumpVelocity != Vector2.Zero)
            ctx.Self.Body.Velocity = ctx.Input.JumpVelocity;
    }

    public override void Telegraph(TelegraphList t, PhysicsBody body, in EnemyMovementVars v)
    {
        if (v.TimeInState >= CrouchTime) return;
        float p = v.TimeInState / CrouchTime;
        var   c = body.Position;

        // Legs loading: a bar under the body that widens and brightens.
        int w = 8 + (int)(p * 16f);
        t.Box((int)c.X - w / 2, (int)c.Y + 9, w, 2, Color.Lerp(new Color(TellColor, 90), TellColor, p));
        t.Ring(c, 15f - p * 9f, TellColor * (0.3f + 0.7f * p), 12);
    }
}

// ── THE ARMS: barrage ───────────────────────────────────────────────────────
// Windup → Shots rounds at ShotInterval → Recovery, on one clock. The aim
// (vars.LockedAim) is set at Enter and then TURNS toward the target at a capped
// rate: quickly during the windup, slowly during the burst. The telegraph draws
// that same vector, so the line the player reads is the line the rounds fly.
public class HopshotBarrageAction : EnemyActionState
{
    public const float MuzzleOffset = 16f;
    private static readonly Color Hot = HopshotEnemy.Hot;

    public override int ActivePriority  => 34;
    public override int PassivePriority => 30;

    private static float BurstSeconds => (HopshotTuning.Shots - 1) * HopshotTuning.ShotInterval + 0.02f;

    // Physical gate only; whether this is a good moment is the brain's call
    // (WantAttack carries range band, sightline and the must-hop-first rule).
    public override bool CheckPreConditions(in EnemyContext ctx)
        => !ctx.Self.IsStaggered && HopshotSense.Grounded(ctx.Self, ctx.Spawner?.Chunks);

    public override bool CheckConditions(in EnemyContext ctx, ref EnemyActionVars v)
        => v.TimeInState < v.WindupDuration + v.ActiveDuration + v.RecoveryDuration;

    public override void Enter(in EnemyContext ctx, ref EnemyActionVars v)
    {
        v.LockedFacing = ctx.Facing == 0 ? 1 : ctx.Facing;
        v.LockedAim    = EnemyAim.AimAt(ctx.ToPlayer, v.LockedFacing);
        v.Committed    = true;
        PopulateDurations(ref v);
    }

    public override void Exit(in EnemyContext ctx, ref EnemyActionVars v) => v.Committed = false;

    public override void PopulateDurations(ref EnemyActionVars v)
    {
        v.WindupDuration   = HopshotTuning.Windup;
        v.ActiveDuration   = BurstSeconds;
        v.RecoveryDuration = HopshotTuning.Recovery;
    }

    public override void Update(in EnemyContext ctx, ref EnemyActionVars v)
    {
        float prev = v.TimeInState;
        v.TimeInState += ctx.Dt;
        float t = v.TimeInState;

        if (t >= v.WindupDuration + v.ActiveDuration) return;      // recovering: aim frozen

        // Turn the aim toward the target, rate-limited.
        float rate = MathHelper.ToRadians(t < v.WindupDuration ? HopshotTuning.WindupTurnDeg
                                                               : HopshotTuning.BurstTurnDeg);
        v.LockedAim = TurnToward(v.LockedAim, EnemyAim.AimAt(ctx.ToPlayer, v.LockedFacing), rate * ctx.Dt);

        // Round k leaves at Windup + k·Interval. Each crossing happens on exactly
        // one frame, so no shot counter needs snapshotting.
        for (int k = 0; k < HopshotTuning.Shots; k++)
        {
            float at = v.WindupDuration + k * HopshotTuning.ShotInterval;
            if (prev >= at || t < at) continue;
            var muzzle = ctx.Self.Body.Position + v.LockedAim * MuzzleOffset;
            // Scatter: a pure hash of (frame, shooter, round), so a rollback replay
            // throws the same spread.
            int   id    = ctx.Self.Id.Index;
            float swing = (Hash01(ctx.Frame, id, k) * 2f - 1f) * MathHelper.ToRadians(HopshotTuning.ScatterDeg);
            float speed = HopshotTuning.ShotSpeed
                        * (1f + (Hash01(ctx.Frame, id, k + 101) * 2f - 1f) * HopshotTuning.SpeedScatter);
            float ang   = MathF.Atan2(v.LockedAim.Y, v.LockedAim.X) + swing;
            var   dir   = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            // A fresh HitId per round: each one is its own hit.
            ctx.Spawner?.SpawnEntity(new HopshotBolt(muzzle, dir * speed, ctx.Spawner.HitIds.Next(), Faction.Enemy)
                { Team = ctx.Self.Team });
        }
    }

    private static float Hash01(int a, int b, int c)
    {
        unchecked
        {
            uint h = (uint)a * 374761393u + (uint)b * 668265263u + (uint)c * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }

    private static Vector2 TurnToward(Vector2 from, Vector2 to, float maxRadians)
    {
        float a    = MathF.Atan2(from.Y, from.X);
        float diff = MathHelper.WrapAngle(MathF.Atan2(to.Y, to.X) - a);
        a += MathHelper.Clamp(diff, -maxRadians, maxRadians);
        return new Vector2(MathF.Cos(a), MathF.Sin(a));
    }

    public override void Telegraph(TelegraphList t, PhysicsBody body, in EnemyActionVars v)
    {
        float time = v.TimeInState;
        var   c    = body.Position;
        var   aim  = v.LockedAim;
        if (aim == Vector2.Zero) return;
        var muzzle = c + aim * MuzzleOffset;

        if (time < v.WindupDuration)
        {
            // Aim line that lengthens and brightens, plus a charge ring closing on the muzzle.
            float p = time / v.WindupDuration;
            t.Line(muzzle, muzzle + aim * (40f + 180f * p), Hot * (0.2f + 0.6f * p), 1f);
            t.Ring(muzzle, 12f - 8f * p, Hot * (0.4f + 0.6f * p), 10);
        }
        else if (time < v.WindupDuration + v.ActiveDuration)
        {
            // Firing: steady sight line and a muzzle flash that pulses with each round.
            float since = (time - v.WindupDuration) % HopshotTuning.ShotInterval;
            float fp    = 1f - since / HopshotTuning.ShotInterval;
            t.Line(muzzle, muzzle + aim * 220f, Hot * 0.35f, 1f);
            t.Rect(muzzle, 4f + 6f * fp, Color.Lerp(Hot, Color.White, fp));
        }
    }
}

// ── THE ROUND ───────────────────────────────────────────────────────────────
// Flies straight, hurts the first body it touches, and BURSTS on the first block:
// a small blast that chips the terrain (and splashes anything standing in it).
// After bursting it lingers a few frames with no hitbox, purely so the burst can
// be drawn; `_burst` + the base Age/Lifetime carry that through a snapshot.
public class HopshotBolt : Projectile, ITelegraphSource
{
    private const float Radius         = 3f;
    private const float LifeSeconds    = 1.2f;
    private const float HitboxHalfSize = 4.5f;
    private const float Knockback      = 330f;
    private const float StopSpeed      = 30f;    // stalled by the solver = hit something
    private const float ArmDelay       = 0.03f;
    private const float BurstLinger    = 0.14f;

    private readonly int _hitId;
    private bool _burst;

    public override EntityKind Kind => EntityKind.HopshotBolt;

    public HopshotBolt(Vector2 pos, Vector2 velocity, int hitId, Faction owner)
        : base(new PhysicsBody(Polygon.CreateRegular(Radius, 6), pos), health: 0.1f, lifetime: LifeSeconds, owner: owner)
    {
        _hitId        = hitId;
        Body.Velocity = velocity;
        Mass          = 0.4f;
        GravityScale  = 0f;
        Color         = Color.Transparent;      // drawn in Telegraph
    }

    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.HitId   = _hitId;
        s.AIState = _burst ? 1 : 0;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _burst = s.AIState != 0;
    }

    // Spent rounds are not a target.
    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (!_burst) base.PublishHurtboxes(world);
    }

    protected override void ProjectileUpdate(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (_burst) { Body.Velocity = Vector2.Zero; return; }   // lingering for the flash; base Lifetime ends it

        var p = Body.Position;
        bool hitBlock = (Age >= ArmDelay && Body.Velocity.LengthSquared() < StopSpeed * StopSpeed)
                        || TouchingSolid(spawner?.Chunks);
        if (hitBlock)
        {
            float h = HopshotTuning.BurstHalfSize;
            hitboxes?.Publish(new Hitbox(
                new BoundingBox(p.X - h, p.Y - h, p.X + h, p.Y + h),
                _hitId, HopshotTuning.BurstTileDamage, Vector2.Zero,
                Faction, Id, HopshotEnemy.Hot,
                targets: HitTargets.All,
                bodyDamage: HopshotTuning.BurstSplash));
            StartBurst();
            return;
        }

        var region = new BoundingBox(p.X - HitboxHalfSize, p.Y - HitboxHalfSize,
                                     p.X + HitboxHalfSize, p.Y + HitboxHalfSize);
        var dir = Vector2.Normalize(Body.Velocity);
        hitboxes?.Publish(new Hitbox(
            region, _hitId, HopshotTuning.ShotDamage, dir * Knockback,
            Faction, Id, HopshotEnemy.Hot,
            targets: HitTargets.EntitiesOnly,
            origin: p));

        // Stop on the body it hits (this frame's hitbox still resolves) instead of
        // sailing through.
        var hurt = spawner?.Hurtboxes;
        if (hurt != null)
            foreach (var hb in hurt.All)
                if (hb.Owner != Faction && Factions.IsPlayer(hb.Owner) && HitboxWorld.Overlaps(hb.Region, region))
                { StartBurst(); break; }
    }

    private void StartBurst()
    {
        _burst        = true;
        Age           = 0f;
        Lifetime      = BurstLinger;
        Body.Velocity = Vector2.Zero;
    }

    // Any solid cell under the padded body bounds — a glancing contact slides
    // rather than stalls, so the speed test alone would let it skate along a wall.
    private bool TouchingSolid(ChunkMap chunks)
    {
        if (chunks == null) return false;
        const float Pad = 1f;
        var b = Body.Bounds;
        int x0 = (int)MathF.Floor((b.Left   - Pad) / Chunk.TileSize);
        int x1 = (int)MathF.Floor((b.Right  + Pad) / Chunk.TileSize);
        int y0 = (int)MathF.Floor((b.Top    - Pad) / Chunk.TileSize);
        int y1 = (int)MathF.Floor((b.Bottom + Pad) / Chunk.TileSize);
        for (int gy = y0; gy <= y1; gy++)
        for (int gx = x0; gx <= x1; gx++)
            if (chunks.GetCellState(gx, gy) == TileState.Solid) return true;
        return false;
    }

    // Render-only. In flight: a dart with a fading tracer. Burst: a ring and
    // eight spokes flying outward.
    public void Telegraph(TelegraphList t)
    {
        var p   = Body.Position;
        var hot = HopshotEnemy.Hot;
        if (_burst)
        {
            float q = MathHelper.Clamp(Age / BurstLinger, 0f, 1f);
            float r = 3f + (HopshotTuning.BurstHalfSize + 3f) * q;
            t.Ring(p, r, Color.Lerp(Color.White, hot, q) * (1f - q), 10, 2f);
            for (int i = 0; i < 8; i++)
            {
                float a = i * MathHelper.TwoPi / 8f + 0.3f;
                var   d = new Vector2(MathF.Cos(a), MathF.Sin(a));
                t.Line(p + d * (r * 0.5f), p + d * (r + 3f), hot * (1f - q), 1f);
            }
            if (q < 0.4f) t.Disc(p, 4f * (1f - q / 0.4f), Color.White);
            return;
        }

        var v = Body.Velocity;
        if (v.LengthSquared() < 1f) return;
        var dir  = Vector2.Normalize(v);
        var side = new Vector2(-dir.Y, dir.X);
        t.Line(p - dir * 14f, p - dir * 3f, hot * 0.35f, 1f);                 // tracer
        var nose = p + dir * 5f; var tail = p - dir * 4f;
        t.Line(tail + side * 2f, nose, hot, 1.5f);                            // dart
        t.Line(tail - side * 2f, nose, hot, 1.5f);
        t.Line(tail + side * 2f, tail - side * 2f, hot, 1.5f);
        t.Disc(p, 1.5f, Color.White);
    }
}

// ── THE ENTITY ──────────────────────────────────────────────────────────────
// A subclass only for its looks: the figure is drawn by hand in Telegraph from
// state that is already snapshotted (body, facing, the two FSM clocks), so a
// rollback needs nothing extra. Sim-wise it is exactly the lists in the ctor.
public sealed class HopshotEnemy : EnemyEntity
{
    public const float Radius = 10f;

    public  static readonly Color Hot    = new(255, 120, 90);
    private static readonly Color Shell  = new(120, 230, 160);
    private static readonly Color Dark   = new(22, 58, 48);
    private static readonly Color Belly  = new(60, 130, 100);
    private static readonly Color Steel  = new(205, 214, 224);
    private static readonly Color Amber  = new(255, 215, 90);

    public override EntityKind Kind => EntityKind.Hopshot;

    public HopshotEnemy(Vector2 pos)
        : base(new PhysicsBody(Polygon.CreateRegular(Radius, 6), pos), health: 2.5f,
               // Order is snapshot identity — append, never reorder.
               movement: new()
               {
                   new EnemyIdleState(),        // 0 — fallback
                   new HopshotCreepState(),
                   new HopshotHopState(),
                   new EnemyAttackHoldState(),  // plants it for the barrage
                   new EnemyStaggerState(),     // a hit interrupts (and cancels the barrage)
               },
               actions: new() { new HopshotBarrageAction() },
               controller: Brain)
    {
        Mass               = 1.0f;
        Body.FrictionScale = 0.12f;
        Color              = Color.Transparent;   // no polygon outline: Telegraph draws the figure
    }

    private static readonly HopshotController Brain = new();

    public override void Telegraph(TelegraphList t)
    {
        DrawFigure(t);
        base.Telegraph(t);      // FSM tells on top
    }

    private void DrawFigure(TelegraphList t)
    {
        const float r = Radius;
        var   c      = Body.Position;
        float feetY  = Body.Bounds.Bottom;
        int   face   = Facing == 0 ? 1 : Facing;
        var   vel    = Body.Velocity;

        // ── what it is doing ──
        bool  hopping = CurrentMovement is HopshotHopState;
        float crouch  = hopping ? MathHelper.Clamp(CurrentMovementTime / HopshotHopState.Crouch, 0f, 1f) : 0f;
        bool  air     = hopping ? CurrentMovementTime >= HopshotHopState.Crouch : MathF.Abs(vel.Y) > 40f;
        if (air) crouch = 0f;
        bool  firing  = CurrentActionIndex >= 0;
        ref readonly var av = ref CurrentActionVars;
        float at      = CurrentActionTime;
        bool  windup  = firing && at < av.WindupDuration;
        bool  burst   = firing && !windup && at < av.WindupDuration + av.ActiveDuration;
        float bob     = air || firing ? 0f : MathF.Sin(FrameCount * 0.09f) * 0.7f;

        // ── hull: a flattened hex pod that squashes in the crouch and stretches in the air ──
        float sx = air ? 0.92f : 1f + 0.22f * crouch;
        float sy = air ? 1.12f : 1f - 0.32f * crouch;
        var   h  = c + new Vector2(0f, air ? -1f : -3f + 5f * crouch + bob);
        float hw = r * 0.95f * sx, hh = r * 0.62f * sy;

        // ── legs (behind the hull): hip → knee → foot, knee poking up like a grasshopper's ──
        for (int s = -1; s <= 1; s += 2)
        {
            var hip = h + new Vector2(s * hw * 0.55f, hh * 0.45f);
            Vector2 knee, foot;
            if (air)
            {
                // Trail behind the motion, toes pointed.
                var trail = vel.LengthSquared() > 1f ? -Vector2.Normalize(vel) : Vector2.UnitY;
                trail = Vector2.Normalize(trail + new Vector2(0f, 0.6f));
                knee  = hip + new Vector2(s * 4f, 1f) + trail * 4f;
                foot  = knee + trail * 7f;
            }
            else
            {
                foot = new Vector2(c.X + s * r * 0.95f, feetY);
                knee = new Vector2(hip.X + s * (5f + 2f * crouch), hip.Y - 5f - 3f * crouch);
            }
            t.Line(hip, knee, Belly, 2f);
            t.Line(knee, foot, Shell, 1.5f);
            t.Line(foot + new Vector2(-2f, 0f), foot + new Vector2(2f + s, 0f), Shell, 1.5f);
        }

        // ── hull fill + outline ──
        t.Rect(h, new Vector2(hw * 1.5f, hh * 1.5f), Dark);
        t.Disc(h, MathF.Min(hw, hh) * 0.95f, Dark);
        Span<Vector2> pts = stackalloc Vector2[6];
        pts[0] = h + new Vector2(-hw, 0f);
        pts[1] = h + new Vector2(-hw * 0.55f, -hh);
        pts[2] = h + new Vector2( hw * 0.55f, -hh);
        pts[3] = h + new Vector2( hw, 0f);
        pts[4] = h + new Vector2( hw * 0.55f,  hh);
        pts[5] = h + new Vector2(-hw * 0.55f,  hh);
        for (int i = 0; i < 6; i++) t.Line(pts[i], pts[(i + 1) % 6], Shell, 1.5f);
        t.Line(pts[5] + new Vector2(1f, -2f), pts[4] + new Vector2(-1f, -2f), Belly, 1f);   // belly plate

        // ── tail fin, opposite the facing ──
        var finRoot = h + new Vector2(-face * hw * 0.6f, -hh * 0.8f);
        var finTip  = h + new Vector2(-face * hw * 1.15f, -hh * 1.9f + bob);
        t.Line(finRoot, finTip, Shell, 1f);
        t.Line(finTip, h + new Vector2(-face * hw * 0.95f, -hh * 0.3f), Shell, 1f);

        // ── gun: tracks the action's aim; kicks back on every round ──
        var aim = firing && av.LockedAim != Vector2.Zero ? av.LockedAim
                : Vector2.Normalize(new Vector2(face, -0.18f));
        float kick = 0f;
        if (burst)
        {
            float since = (at - av.WindupDuration) % HopshotTuning.ShotInterval;
            kick = 3.5f * (1f - since / HopshotTuning.ShotInterval);
        }
        var mount = h + new Vector2(0f, -hh * 0.55f);
        var tip   = mount + aim * (HopshotBarrageAction.MuzzleOffset - 3f - kick);
        t.Line(mount - aim * 3f, tip, Dark, 5f);
        t.Line(mount - aim * 2f, tip, Steel, 3f);
        t.Line(tip - aim * 3f, tip, firing ? Hot : Shell, 4f);                 // muzzle band
        if (windup)
            t.Disc(tip + aim * 2f, 1f + 2.5f * (at / av.WindupDuration), Hot);

        // ── eye: amber, hot while firing, a flat line while staggered ──
        var eye = h + new Vector2(face * hw * 0.38f, hh * 0.05f);
        if (IsStaggered) t.Line(eye + new Vector2(-2f, 0f), eye + new Vector2(2f, 0f), Amber, 1.5f);
        else
        {
            t.Disc(eye, 2.4f, firing ? Hot : Amber);
            t.Disc(eye + new Vector2(face * 0.8f, 0f), 1f, Dark);
        }
    }
}
