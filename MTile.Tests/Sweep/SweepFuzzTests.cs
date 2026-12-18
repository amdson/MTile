using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MTile.Net;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepFuzzHarness;

namespace MTile.Tests.Sweep;

// The invariant fuzz (Plans/sweep/FUZZ_FINDINGS.md). Shipped configs, real Simulation, seeded
// structured-random input for both players. Knobs: SWEEP_FUZZ_SEEDS, SWEEP_FUZZ_FRAMES,
// SWEEP_FUZZ_STAGES (see SweepFuzzHarness). Every failure message carries stage, seed and
// frame, which is all a repro needs.
[Collection("SweepFuzz")]
public class SweepFuzzTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    public SweepFuzzTests(ITestOutputHelper o) { _out = o; ZzzRosterEval.LoadShippedConfigs(); }
    public void Dispose() => ZzzRosterEval.RestoreDefaultConfigs();

    private const int NeutralTail = 420;

    // Runs are recorded once per process and shared by the facts below (each fact still
    // loads shipped configs first; recording is deterministic, so order does not matter).
    private static List<Run> _runs;
    private List<Run> Runs()
    {
        if (_runs != null) return _runs;
        var sw = Stopwatch.StartNew();
        _runs = new List<Run>();
        foreach (var s in StageNames)
            for (int seed = 1; seed <= Seeds; seed++)
                _runs.Add(Record(s, seed, Frames, NeutralTail));
        _out.WriteLine($"recorded {_runs.Count} runs x {Frames}+{NeutralTail} frames in {sw.Elapsed.TotalSeconds:F1}s");
        return _runs;
    }

    // Universal per-frame invariants (no NaN, HP in range, no sustained burial, no teleport,
    // meters in range, no exception, bounded entity count, neutral-input liveness).
    // Known/documented kinds are reported but not failed: see `Documented` below.
    [Fact]
    public void SweepFuzz_Invariants_HoldUnderStructuredRandomInput()
    {
        var all = Runs().SelectMany(r => r.Violations).ToList();
        foreach (var g in all.GroupBy(v => v.Kind))
        {
            _out.WriteLine($"== {g.Key}: {g.Count()} (capped per run)");
            foreach (var v in g.Take(6)) _out.WriteLine(v.ToString());
        }
        foreach (var r in Runs())
            _out.WriteLine($"{r}: respawns {r.Respawns}, neutral end [{r.NeutralEnd}], max entities {r.MaxEntities}, {r.Actions.Count} actions, {r.States.Count} states, kinds [{string.Join(' ', r.Kinds)}]");
        var bugs = all.Where(v => !Documented.Contains(v.Kind) && !(v.Kind == "buried" && v.Frame < BurialFrames + 10)).ToList();
        Assert.True(bugs.Count == 0, string.Join("\n\n", bugs.Take(8)));
    }

    // Kinds already filed in Plans/sweep/FUZZ_FINDINGS.md: printed, not failed, so the sweep
    // keeps looking for new ones. Each has a stand-alone SweepFuzzRepro_ test. A "buried" at
    // spawn (the first BurialFrames+10 frames) is FZ-1 / the documented SecondSpawn hazard;
    // burial later in a run still fails.
    private static readonly HashSet<string> Documented = new()
    {
        "dead-after-step",                                   // FZ-3
        "fell-out-of-world",                                 // FZ-4
        "entity-fell-out-of-world", "escaped-entity", "teleport-entity",   // FZ-8
    };

    // Same inputs, fresh sim: identical Checksum and deep hash on every frame. Also run with
    // every input pushed through the wire codec and the never-sent screen MousePosition
    // scrambled — what a remote peer actually feeds its sim.
    [Fact]
    public void SweepFuzz_Determinism_ReplayAndWireRoundTripMatch()
    {
        var bad = new List<string>();
        var rng = new Random(99);
        PlayerInput Wire(PlayerInput p)
        {
            var bytes = InputCodec.Encode(new InputPacket { Player = 0, FirstFrame = 0, Inputs = new[] { p }, ChecksumFrame = -1, AckThrough = -1 });
            Assert.True(InputCodec.TryDecode(bytes, out var pk));
            var q = pk.Inputs[0];
            q.MousePosition = new Point(rng.Next(4000), rng.Next(4000));
            return q;
        }
        foreach (var r in Runs())
        {
            var (f1, d1) = Replay(r);
            if (f1 >= 0) bad.Add($"{r}: plain replay differs at frame {f1}{(d1 ? " (deep hash only)" : "")}");
            var (f2, d2) = Replay(r, Wire);
            if (f2 >= 0) bad.Add($"{r}: wire-codec replay differs at frame {f2}{(d2 ? " (deep hash only)" : "")}");
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // The rollback contract: at random frames, Snapshot → run ahead N frames on WRONG inputs →
    // Restore → re-run the true inputs; every frame must match the recording (Checksum and
    // the deep hash).
    [Fact]
    public void SweepFuzz_Rollback_SnapshotRestoreReplayMatches()
    {
        var bad = new List<string>();
        foreach (var r in Runs())
        {
            var sim = Build(r.Stage);
            var rng = new Random(r.Seed * 31 + 7);
            int n = r.P1.Length;
            int nextRollback = rng.Next(5, 40);
            for (int i = 0; i < n; i++)
            {
                if (i == nextRollback)
                {
                    var snap = sim.Snapshot();
                    int depth = rng.Next(1, 12);
                    for (int d = 0; d < depth; d++)
                    {
                        int w = rng.Next(n);
                        if (rng.Next(2) == 0) sim.Step(r.P1[Math.Min(i + d, n - 1)], r.P2[w]);
                        else sim.Step(r.P1[w], r.P2[Math.Min(i + d, n - 1)]);
                    }
                    sim.Restore(snap);
                    if (snap.Terrain != null) sim.TrimTerrainJournal(snap.Terrain.JournalMark);
                    nextRollback = i + rng.Next(1, 40);
                }
                sim.Step(r.P1[i], r.P2[i]);
                bool sum = sim.Checksum() != r.Sums[i], deep = !sum && DeepHash(sim) != r.Deep[i];
                if (sum || deep)
                {
                    bad.Add($"{r}: after rollback, frame {i} differs ({(sum ? "Checksum" : "deep hash only")})\n{Describe(sim)}");
                    break;
                }
            }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // Harness validity: the fuzz must actually reach the kit, or it proves nothing. Names
    // the actions that must have fired somewhere across the runs.
    [Fact]
    public void SweepFuzz_Coverage_ReachesTheKit()
    {
        var actions = new SortedSet<string>(Runs().SelectMany(r => r.Actions));
        var states = new SortedSet<string>(Runs().SelectMany(r => r.States));
        var kinds = new SortedSet<string>(Runs().SelectMany(r => r.Kinds));
        _out.WriteLine($"actions ({actions.Count}): {string.Join(' ', actions)}");
        _out.WriteLine($"states ({states.Count}): {string.Join(' ', states)}");
        _out.WriteLine($"entity kinds ({kinds.Count}): {string.Join(' ', kinds)}");
        foreach (var h in Enum.GetValues<Hands>())
        {
            var set = new SortedSet<string>(Runs().Where(r => r.ByHands.ContainsKey(h)).SelectMany(r => r.ByHands[h]));
            _out.WriteLine($"  hands {h}: {string.Join(' ', set)}");
        }
        var registry = RegisteredActionNames();
        _out.WriteLine($"never reached: {string.Join(' ', registry.Where(a => !actions.Contains(a)))}");
        string[] must = { "GroundSlash1", "StabAction", "PulseAction", "GuardAction", "BlockPaintAction", "BlockPlaceAction", "BlockGrabAction" };
        var missing = must.Where(a => !actions.Contains(a)).ToList();
        Assert.True(missing.Count == 0, $"fuzz never reached: {string.Join(", ", missing)}");
    }

    private static List<string> RegisteredActionNames()
    {
        var p = new PlayerCharacter(Vector2.Zero);
        var f = typeof(PlayerCharacter).GetField("_actionRegistry", BindingFlags.Instance | BindingFlags.NonPublic);
        if (f?.GetValue(p) is System.Collections.IEnumerable list)
            return list.Cast<object>().Select(o => o.GetType().Name).ToList();
        return new List<string>();
    }

    // Every registered stage builds and survives two seconds of neutral input with no
    // exception, no NaN, and no player whose body centre sits inside a committed Solid
    // tile for BurialFrames in a row (a spawn inside terrain). Debug/show stages included:
    // the failure message says which. Expected red until FZ-1 / FZ-6 are fixed.
    [Fact]
    public void SweepFuzz_EveryStage_BootsAndStandsStill()
    {
        var reg = (System.Collections.IDictionary)typeof(Stages)
            .GetField("_registry", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var bad = new List<string>();
        foreach (string name in reg.Keys.Cast<string>().OrderBy(s => s))
        {
            try
            {
                var sim = Build(name);
                var players = P2(sim) != null ? new[] { sim.Player, P2(sim) } : new[] { sim.Player };
                var buried = new int[players.Length];
                var start = players.Select(p => p.Body.Position).ToArray();
                for (int f = 0; f < 120; f++)
                {
                    sim.Step(default, default);
                    foreach (var b in sim.Bodies)
                        if (!float.IsFinite(b.Position.X + b.Position.Y + b.Velocity.X + b.Velocity.Y))
                            throw new Exception($"NaN body at frame {f}");
                    for (int i = 0; i < players.Length; i++)
                    {
                        // A P2 with no SecondSpawn starts at PlayerSpawn + the config's blind
                        // offset, which Stage.SecondSpawn documents as able to land in rock.
                        if (i == 1 && Stages.Get(name).SecondSpawn == null) continue;
                        var pos = players[i].Body.Position;
                        buried[i] = sim.Chunks.IsSolidCell((int)MathF.Floor(pos.X / Chunk.TileSize), (int)MathF.Floor(pos.Y / Chunk.TileSize)) ? buried[i] + 1 : 0;
                        if (buried[i] == BurialFrames)
                            bad.Add($"{name}: P{i + 1} spawned at {start[i]} is inside solid terrain for {BurialFrames} frames at {pos}\n{Describe(sim)}{Dump(sim.Chunks, pos)}");
                    }
                }
                _out.WriteLine($"{name}: ok, {sim.Entities.Count} entities, " + string.Join(", ", players.Select((p, i) => $"P{i + 1} {start[i]} -> {p.Body.Position} {p.CurrentStateName}")));
            }
            catch (Exception e) { bad.Add($"{name}: {e.GetType().Name} {e.Message}"); }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }
}
