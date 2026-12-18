using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Net;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepFuzzHarness;
using static MTile.Tests.Sweep.SweepFuzz2;

namespace MTile.Tests.Sweep;

// Second-round invariant fuzz (Plans/sweep/FUZZ2_FINDINGS.md). Shipped movement/impact/material
// configs (set SWEEP_FUZZ2_DEFAULTCFG=1 for code defaults). Knobs:
//   SWEEP_FUZZ_SEEDS, SWEEP_FUZZ_FRAMES          seeds per matrix row, fuzz frames per run
//   SWEEP_FUZZ2_MATRIX  "stage[+N][/g]:drvA,drvB[,…];…"  (N extra players, /g = shipped game_config)
//                       or "lobby" (every lobby stage x SWEEP_FUZZ2_PAIRS)
//   SWEEP_FUZZ2_PAIRS   "drvA,drvB;…" used by "lobby"
//   SWEEP_FUZZ2_GRAPH   how many runs the field-level rollback check covers (default 3)
// Drivers: uniform, idle, rusher, builder, planter, turtle, runner, combo, far, farleft,
// bot:<Roster name> (append + for plants on: bot:Vanguard+).
[Collection("SweepFuzz")]
public class SweepFuzz2Tests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private static bool Shipped => Environment.GetEnvironmentVariable("SWEEP_FUZZ2_DEFAULTCFG") != "1";
    public SweepFuzz2Tests(ITestOutputHelper o) { _out = o; if (Shipped) ZzzRosterEval.LoadShippedConfigs(); }
    public void Dispose() { if (Shipped) ZzzRosterEval.RestoreDefaultConfigs(); }

    public const int NeutralTail = 420;

    private static readonly string DefaultMatrix =
        "garden:rusher,turtle;garden:builder,planter;duel_hall:combo,uniform;island:runner,rusher;" +
        "training:rusher,idle;depths:rusher,builder;duel_plain+2:uniform,rusher,turtle,builder;adventure:far,farleft";

    public static List<(Spec Spec, string[] Drivers)> Matrix()
    {
        string m = EnvS("SWEEP_FUZZ2_MATRIX", DefaultMatrix);
        var rows = new List<(Spec, string[])>();
        if (m == "lobby")
        {
            var pairs = EnvS("SWEEP_FUZZ2_PAIRS", "rusher,turtle;builder,planter;combo,uniform;runner,bot:Apex").Split(';');
            foreach (var st in LobbyStages.All)
                foreach (var p in pairs) rows.Add((new Spec(st.Name), p.Split(',')));
            return rows;
        }
        foreach (var row in m.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = row.IndexOf(':');
            var parts = new[] { row[..colon], row[(colon + 1)..] };
            string st = parts[0]; int extra = 0; bool g = false;
            if (st.EndsWith("/g")) { g = true; st = st[..^2]; }
            int plus = st.IndexOf('+'); if (plus > 0) { extra = int.Parse(st[(plus + 1)..]); st = st[..plus]; }
            rows.Add((new Spec(st, extra, g), parts[1].Split(',')));
        }
        return rows;
    }

    private static List<Rec> _runs;
    private static readonly object _lock = new();
    private List<Rec> Runs()
    {
        lock (_lock)
        {
            if (_runs != null) return _runs;
            var sw = Stopwatch.StartNew();
            _runs = new List<Rec>();
            foreach (var (spec, drv) in Matrix())
                for (int seed = 1; seed <= SweepFuzz2.Seeds; seed++)
                {
                    var t = Stopwatch.StartNew();
                    var r = Record(spec, seed, drv, SweepFuzz2.Frames, NeutralTail);
                    _runs.Add(r);
                    _out.WriteLine($"recorded {r} in {t.Elapsed.TotalSeconds:F1}s: {r.Violations.Count} violations, end [{r.End}]");
                }
            _out.WriteLine($"recorded {_runs.Count} runs in {sw.Elapsed.TotalSeconds:F1}s (shipped configs: {Shipped})");
            return _runs;
        }
    }

    // Kinds filed by the pilot (FUZZ_FINDINGS.md) or by this round: printed, not failed.
    public static readonly HashSet<string> Documented = new()
    {
        "dead-after-step",                                   // FZ-3
        "fell-out-of-world",                                 // FZ-4
        "entity-fell-out-of-world", "escaped-entity", "teleport-entity",   // FZ-8
        "buried-living-root",                                              // F2-6 (= FZ-7)
    };
    private static bool IsNew(Violation v) => !Documented.Contains(v.Kind) && !(v.Kind is "buried" or "buried-extent" && v.Frame < BurialFrames + 10);

    [Fact]
    public void SweepFuzz2_Invariants_HoldForEveryPersonality()
    {
        var all = Runs().SelectMany(r => r.Violations.Select(v => (r, v))).ToList();
        foreach (var g in all.GroupBy(x => x.v.Kind))
        {
            _out.WriteLine($"== {g.Key}: {g.Count()} (capped per run){(Documented.Contains(g.Key) ? " [documented]" : "")}");
            foreach (var (r, v) in g.Take(5)) _out.WriteLine($"{r}: {v}");
        }
        var bad = all.Where(x => IsNew(x.v)).Select(x => $"{x.r}: {x.v}").ToList();
        Assert.True(bad.Count == 0, string.Join("\n\n", bad.Take(8)));
    }

    // The coverage table, and harness validity: each personality reaches what it is for.
    [Fact]
    public void SweepFuzz2_Coverage_Table()
    {
        var cov = new Coverage();
        foreach (var r in Runs()) cov.Merge(r.Cov);
        var registry = RegisteredActionNames();
        var states = RegisteredStateNames();
        _out.WriteLine($"actions {cov.Actions.Count}/{registry.Count}: {string.Join(' ', cov.Actions)}");
        _out.WriteLine($"  never: {string.Join(' ', registry.Where(a => !cov.Actions.Contains(a)))}");
        _out.WriteLine($"movement states {cov.States.Count}/{states.Count}: {string.Join(' ', cov.States)}");
        _out.WriteLine($"  never: {string.Join(' ', states.Where(a => !cov.States.Contains(a)))}");
        _out.WriteLine($"entity kinds {cov.Kinds.Count}: {string.Join(' ', cov.Kinds)}");
        _out.WriteLine($"tile types/states seen: {string.Join(' ', cov.Tiles)}; broken: {string.Join(' ', cov.Broken)}");
        _out.WriteLine($"features: {string.Join(' ', cov.Features)}");
        _out.WriteLine($"max entities {cov.MaxEntities}, max chunks {cov.MaxChunks}, max x travel {cov.MaxTravel:F0}px, respawns {cov.Respawns}");
        lock (M.PlantStats) foreach (var (k, v) in M.PlantStats) _out.WriteLine($"plant {k}: tried {v.Tried}, legal cell {v.Legal}, planted {v.Planted}");
        foreach (var r in Runs()) _out.WriteLine($"  {r}: {r.Cov.Actions.Count} actions, {r.Cov.States.Count} states, features [{string.Join(' ', r.Cov.Features)}]");
        string[] must = { "GroundSlash1", "StabAction", "PulseAction", "GuardAction", "BlockPaintAction", "BlockPlaceAction", "BlockGrabAction" };
        var missing = must.Where(a => !cov.Actions.Contains(a)).ToList();
        Assert.True(missing.Count == 0, $"never reached: {string.Join(", ", missing)}");
    }

    public static List<string> RegisteredActionNames()
    {
        var p = new PlayerCharacter(Vector2.Zero);
        var f = typeof(PlayerCharacter).GetField("_actionRegistry", BindingFlags.Instance | BindingFlags.NonPublic);
        return f?.GetValue(p) is System.Collections.IEnumerable l ? l.Cast<object>().Select(o => o.GetType().Name).Distinct().ToList() : new List<string>();
    }
    public static List<string> RegisteredStateNames()
    {
        var p = new PlayerCharacter(Vector2.Zero);
        var f = typeof(PlayerCharacter).GetField("_stateRegistry", BindingFlags.Instance | BindingFlags.NonPublic);
        return f?.GetValue(p) is System.Collections.IEnumerable l ? l.Cast<object>().Select(o => o.GetType().Name).Distinct().ToList() : new List<string>();
    }

    // Metamorphic: (a) every input through the wire codec, screen position scrambled; (b) a
    // Snapshot + Restore before EVERY step; (c) both. Each must reproduce the recording.
    [Fact]
    public void SweepFuzz2_Determinism_WireCodecAndSnapshotEveryFrame()
    {
        var bad = new List<string>();
        var rng = new Random(7);
        PlayerInput Wire(PlayerInput p)
        {
            var bytes = InputCodec.Encode(new InputPacket { Player = 0, FirstFrame = 0, Inputs = new[] { p }, ChecksumFrame = -1, AckThrough = -1 });
            Assert.True(InputCodec.TryDecode(bytes, out var pk));
            var q = pk.Inputs[0]; q.MousePosition = new Point(rng.Next(4000), rng.Next(4000)); return q;
        }
        foreach (var r in Runs())
            foreach (var mode in EnvS("SWEEP_FUZZ2_DETMODES", "wire+snapshot").Split(','))
            {
                var sim = Build(r.Spec);
                int n = r.In.Length;
                for (int f = 0; f < r.Sums.Length; f++)
                {
                    if (mode.Contains("snapshot")) { var s = sim.Snapshot(); sim.Restore(s); }
                    var inp = new PlayerInput[n];
                    for (int i = 0; i < n; i++) inp[i] = mode.Contains("wire") ? Wire(r.In[i][f]) : r.In[i][f];
                    StepAll(sim, inp);
                    bool sum = sim.Checksum() != r.Sums[f], deep = !sum && DeepHash(sim) != r.Deep[f];
                    if (sum || deep) { bad.Add($"{r} [{mode}]: frame {f} differs ({(sum ? "Checksum" : "deep hash")})\n{DescribeAll(sim)}"); break; }
                }
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // Rollback with a field-level oracle. Two sims in lockstep on the recorded inputs; B takes
    // random rollbacks (snapshot, 1-11 frames of WRONG inputs, restore, re-run). Compared every
    // frame: Checksum, the pilot's DeepHash, and the reflection hash of every player and entity
    // (SweepFuzz2Graph). A divergence that Checksum does not see is reported with the fields.
    [Fact]
    public void SweepFuzz2_Rollback_FieldLevelOracle()
    {
        int count = Env("SWEEP_FUZZ2_GRAPH", 3);
        var bad = new List<string>();
        foreach (var r in Runs().Take(count))
        {
            var res = RollbackCompare(r, seed: r.Seed * 31 + 7, maxDepth: 12, log: _out.WriteLine);
            if (res != null) bad.Add(res);
        }
        Assert.True(bad.Count == 0, string.Join("\n\n", bad));
    }

    public static string RollbackCompare(Rec r, int seed, int maxDepth, Action<string> log, bool filterRender = false, int every = 1)
    {
        var a = Build(r.Spec); var b = Build(r.Spec);
        var rng = new Random(seed);
        int n = r.In.Length, len = r.Sums.Length;
        int next = rng.Next(5, 40);
        int firstGraph = -1; List<string> graphDiff = null; int firstSum = -1;
        for (int f = 0; f < len; f++)
        {
            if (f == next)
            {
                var snap = b.Snapshot();
                int depth = rng.Next(1, maxDepth);
                for (int d = 0; d < depth; d++)
                {
                    var wrong = new PlayerInput[n];
                    for (int i = 0; i < n; i++) wrong[i] = rng.Next(2) == 0 ? r.In[i][Math.Min(f + d, len - 1)] : r.In[i][rng.Next(len)];
                    StepAll(b, wrong);
                }
                b.Restore(snap);
                if (snap.Terrain != null) b.TrimTerrainJournal(snap.Terrain.JournalMark);
                next = f + rng.Next(1, 40);
            }
            var inp = new PlayerInput[n];
            for (int i = 0; i < n; i++) inp[i] = r.In[i][f];
            StepAll(a, inp); StepAll(b, inp);
            if (firstSum < 0 && a.Checksum() != b.Checksum()) firstSum = f;
            if (firstGraph < 0 && f % every == 0 && SweepFuzz2Graph.SimHash(a, filterRender) != SweepFuzz2Graph.SimHash(b, filterRender))
            {
                firstGraph = f;
                graphDiff = SweepFuzz2Graph.Diff(SweepFuzz2Graph.SimPaths(a, filterRender), SweepFuzz2Graph.SimPaths(b, filterRender));
            }
            if (firstSum >= 0 && firstGraph >= 0) break;
        }
        log?.Invoke($"{r}: rollback lockstep: first Checksum divergence {firstSum}, first field divergence {firstGraph}");
        if (firstGraph < 0 && firstSum < 0) return null;
        var sb = new StringBuilder($"{r}: after rollbacks, Checksum diverges at {firstSum}, fields at {firstGraph}");
        if (graphDiff != null) foreach (var d in graphDiff) sb.Append("\n  ").Append(d);
        return sb.ToString();
    }

    // FZ-4 enumeration (static): for every registered stage, can open air connected to a spawn
    // reach the edge of the loaded terrain (left / right / bottom / top), and is there a kill
    // plane? Endless stages stream terrain and are listed separately. Prints a table; fails only
    // for LOBBY stages whose spawn-connected air reaches a side or the bottom with no VoidY.
    [Fact]
    public void SweepFuzz2_StageEdges_Fz4Enumeration()
    {
        var reg = (System.Collections.IDictionary)typeof(Stages).GetField("_registry", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var lobby = LobbyStages.All.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bad = new List<string>();
        foreach (string name in reg.Keys.Cast<string>().OrderBy(s => s))
        {
            Simulation sim;
            try { sim = Build(new Spec(name)); } catch (Exception e) { _out.WriteLine($"{name,-22} build failed: {e.GetType().Name}"); continue; }
            string tag = lobby.Contains(name) ? "LOBBY" : "     ";
            if (sim.Chunks.Generator is WorldGenerator gen)
            {
                _out.WriteLine($"{name,-22} {tag} endless (streams), VoidY {(float.IsFinite(sim.VoidY) ? sim.VoidY.ToString("F0") : "none")}");
                continue;
            }
            var open = OpenEdges(sim);
            var dig = OpenEdges(sim, digThroughBreakable: true);
            bool voidY = float.IsFinite(sim.VoidY);
            _out.WriteLine($"{name,-22} {tag} edges reachable from a spawn: [{string.Join(",", open)}], digging through non-Hardened rock: [{string.Join(",", dig)}], VoidY {(voidY ? sim.VoidY.ToString("F0") : "none")}");
            if (name == "training") { _out.WriteLine("   (training: its ticker respawns P1 below y 320 (FZ-9) and resets the dummy; see SweepFuzz2Repro_TrainingSecondPlayerFallsForever for P2)"); continue; }
            if (lobby.Contains(name) && !voidY && open.Any(e => e != "top"))
                bad.Add($"{name}: spawn-connected air reaches the {string.Join("/", open)} edge of the loaded terrain and there is no kill plane (falls forever: FZ-4)");
            else if (lobby.Contains(name) && !voidY && open.Contains("top"))
                _out.WriteLine($"   ({name}: only the top is open; reachable by building up and then walking off the roof)");
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    public static List<string> OpenEdges(Simulation sim, bool digThroughBreakable = false)
    {
        int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        foreach (var c in sim.Chunks)
        {
            minX = Math.Min(minX, c.ChunkPos.X * Chunk.Size); maxX = Math.Max(maxX, c.ChunkPos.X * Chunk.Size + Chunk.Size - 1);
            minY = Math.Min(minY, c.ChunkPos.Y * Chunk.Size); maxY = Math.Max(maxY, c.ChunkPos.Y * Chunk.Size + Chunk.Size - 1);
        }
        var open = new SortedSet<string>();
        var seen = new HashSet<(int, int)>();
        var q = new Queue<(int, int)>();
        foreach (var p in Players(sim))
        {
            var s = ((int)MathF.Floor(p.Body.Position.X / Chunk.TileSize), (int)MathF.Floor(p.Body.Position.Y / Chunk.TileSize));
            if (seen.Add(s)) q.Enqueue(s);
        }
        while (q.Count > 0)
        {
            var (x, y) = q.Dequeue();
            if (x < minX) { open.Add("left"); continue; }
            if (x > maxX) { open.Add("right"); continue; }
            if (y < minY) { open.Add("top"); continue; }
            if (y > maxY) { open.Add("bottom"); continue; }
            if (sim.Chunks.IsSolidCell(x, y) && (!digThroughBreakable || TileTypes.IsUnbreakableWall(sim.Chunks.GetCellType(x, y)))) continue;
            foreach (var n in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) }) if (seen.Add(n)) q.Enqueue(n);
        }
        return open.ToList();
    }
}
