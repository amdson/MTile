using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Render-only look-ahead for avalanches in flight: the cells a live MassBall's wave
// will end up claiming, so ChunkRenderer can shade the whole fill zone the moment the
// ball leaves the hand instead of revealing it one cascade step at a time.
//
// It emulates the blocks and nothing else. Only two things decide where a wave lands: the
// ball's flight and what its mass does when it is dropped. So the look-ahead runs exactly
// those, with the real code and on the real terrain - MassBall's own update (drag, the
// wall test, the deposit into ChunkMap.Mass, which requests the cells), the body sweep for
// that one body, and the slice of the terrain tick a wave's footprint depends on
// (ChunkMap.TickWaveFront: clocks, the crystal front, the mass bleed) - until every tracked
// ball is spent, collecting each cell tagged with a tracked wave; then Restore. It never
// calls Simulation.Step: no players, no other entities, no combat, no sprout growth. Cells
// are tagged when the ball REQUESTS them, not when the cascade later grows them, so the
// growth it skips cannot add a cell.
//
// (It first shipped as Snapshot / Simulation.Step x 30-60 / Restore, i.e. a whole second of
// the full game per forecast - both players' movement solves included - inside one rendered
// frame: 10-46 ms natively on the island duel and 30-55 ms in the browser, measured
// 2026-12-19. Do not put a Step back in here.)
//
// The rollback snapshot is exact, so nothing about the live match changes — but the
// deposits DO raise the terrain's cosmetic events, so the caller's PresentationEventLog is
// muted for the duration (an un-muted forecast would present future events now and then
// dedupe the real ones away when they happen).
//
// Offline only: a RollbackSession owns its sim's timeline, so Game1 doesn't run this
// while networked.
//
// It runs once per launch and again only when reality leaves the forecast — a cell gets
// claimed that wasn't predicted (someone built in the path) — at most once per
// RefreshFrames.
public sealed class AvalancheForecast
{
    // Step cap: the ball's own backstop is 2.5 s (MassBall.LifeSeconds). Mass normally
    // runs out well before that, and the look-ahead stops with the last ball.
    public const int HorizonFrames = 170;
    // Minimum gap between divergence re-forecasts (a new ball forecasts at once).
    public const int RefreshFrames = 12;
    // Keep shading this long after the last ball died — the cascade and the schedule
    // lag are still promoting cells — then drop whatever never filled.
    public const int LingerFrames  = 90;

    public readonly struct Claim
    {
        public readonly TileType Type;
        public readonly bool     Crystal;
        public Claim(TileType type, bool crystal) { Type = type; Crystal = crystal; }
    }

    // The forecast fill zone: cell → what will fill it.
    public IReadOnlyDictionary<(int gtx, int gty), Claim> Cells => _cells;

    private readonly Dictionary<(int gtx, int gty), Claim> _cells = new();
    private readonly Dictionary<EntityId, Claim> _waves = new();
    private readonly HashSet<EntityId> _known = new();
    private int _lastForecastFrame = int.MinValue / 2;
    private int _lastBallFrame     = int.MinValue / 2;

    // Once per rendered frame, after the sim stepped.
    public void Update(Simulation sim, PresentationEventLog log)
    {
        _waves.Clear();
        bool fresh = false;
        foreach (var e in sim.Entities)
        {
            if (e is not MassBall b || b.Health <= 0f) continue;
            _waves[b.Id] = new Claim(b.BlockType, b.Crystal);
            if (_known.Add(b.Id)) fresh = true;
        }

        int now = sim.Frame;
        if (_waves.Count == 0)
        {
            if (now - _lastBallFrame > LingerFrames) { _cells.Clear(); _known.Clear(); }
            return;
        }
        _lastBallFrame = now;
        if (!fresh && (now - _lastForecastFrame < RefreshFrames || !Diverged(sim.Chunks))) return;

        _lastForecastFrame = now;
        _cells.Clear();
        bool wasMuted = log != null && log.Muted;
        if (log != null) log.Muted = true;
        try { Predict(sim, _waves, _cells); }
        finally { if (log != null) log.Muted = wasMuted; }
    }

    // A real claim the forecast didn't predict.
    private bool Diverged(ChunkMap chunks)
    {
        foreach (var (cell, wave) in chunks.Waves.CellEntries)
            if (_waves.ContainsKey(wave) && !_cells.ContainsKey(cell)) return true;
        foreach (var (cell, c) in chunks.Crystals.Entries)
            if (_waves.ContainsKey(c.Wave) && !_cells.ContainsKey(cell)) return true;
        return false;
    }

    // Scratch for the look-ahead. A MassBall publishes no hitboxes; its Update just takes one.
    private static readonly HitboxWorld s_noHitboxes = new();
    private static readonly List<MassBall> s_balls = new();
    private static readonly List<PhysicsBody> s_bodies = new();

    // The look-ahead itself, separate so tests can check it against what really happens.
    public static void Predict(Simulation sim, IReadOnlyDictionary<EntityId, Claim> waves,
                               Dictionary<(int gtx, int gty), Claim> into)
    {
        const float dt = Simulation.FixedDt;
        var chunks = sim.Chunks;
        var snap = sim.Snapshot();
        try
        {
            Collect(chunks, waves, into);
            s_balls.Clear();
            foreach (var e in sim.Entities)   // spawn order, as Step updates them
                if (e is MassBall b && b.Health > 0f && waves.ContainsKey(b.Id)) s_balls.Add(b);

            // One pass = one frame of the three things that move a wave, in Step's order:
            // the wave slice of the terrain tick, each ball's update, then the sweep.
            for (int f = 0; f < HorizonFrames && s_balls.Count > 0; f++)
            {
                chunks.TickWaveFront(dt);
                foreach (var b in s_balls) b.Update(dt, sim.Player, s_noHitboxes, sim);
                s_bodies.Clear();
                foreach (var b in s_balls) { b.PreStep(Simulation.Gravity); s_bodies.Add(b.Body); }
                LaunchSystem.StepSwept(s_bodies, chunks, dt, Simulation.Gravity);
                Collect(chunks, waves, into);
                s_balls.RemoveAll(static b => b.Health <= 0f);
            }
        }
        finally
        {
            s_balls.Clear();
            s_bodies.Clear();
            s_noHitboxes.Clear();
            sim.Restore(snap);
        }
    }

    // Union over the whole look-ahead, not just its last frame: crystals vanish once
    // they've grown, and a cell can be claimed and then broken again mid-cascade.
    private static void Collect(ChunkMap chunks, IReadOnlyDictionary<EntityId, Claim> waves,
                                Dictionary<(int gtx, int gty), Claim> into)
    {
        foreach (var (cell, wave) in chunks.Waves.CellEntries)
            if (waves.TryGetValue(wave, out var claim)) into[cell] = claim;
        foreach (var (cell, c) in chunks.Crystals.Entries)
            if (waves.TryGetValue(c.Wave, out var claim)) into[cell] = claim;
    }
}
