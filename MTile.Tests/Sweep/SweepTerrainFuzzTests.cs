using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepTerrainHarness;

namespace MTile.Tests.Sweep;

// ChunkMap-level terrain-edit fuzz (TERRAIN_FINDINGS.md "fuzz"). Seeded random edit ops
// (requests, placement, spikes, mass deposits incl. spike mass, damage, stacked damage,
// breaks, harvests, charges, spike hits, forced sprouts, ticks) on a small arena that
// straddles chunk seams and negative coordinates. Checked after every op:
//   * no orphaned per-tile state (Orphans), TerrainHash == a from-scratch recompute;
//   * determinism: a second map fed the same ops has identical DeepState;
//   * rollback: Capture -> wrong ops -> Restore reproduces the captured DeepState exactly,
//     and replaying the true ops from there tracks the uninterrupted run op for op.
// Env: SWEEP_TERRAIN_SEEDS (default 6), SWEEP_TERRAIN_OPS (default 1500).
public class SweepTerrainFuzzTests
{
    private readonly ITestOutputHelper _out;
    public SweepTerrainFuzzTests(ITestOutputHelper o) { _out = o; }

    private static int Env(string k, int d) => int.TryParse(Environment.GetEnvironmentVariable(k), out var v) ? v : d;
    private static int Seeds => Env("SWEEP_TERRAIN_SEEDS", 6);
    private static int Ops   => Env("SWEEP_TERRAIN_OPS", 1500);

    private static string Tail(List<Op> ops, int i, int n = 12)
        => string.Join("\n", Enumerable.Range(Math.Max(0, i - n + 1), Math.Min(n, i + 1)).Select(j => $"  #{j} {ops[j]}"));

    [Fact]
    public void SweepTerrainFuzz_Invariants_NoOrphansAndHashAgrees()
    {
        var failures = new List<string>();
        for (int seed = 1; seed <= Seeds; seed++)
        {
            var ops = Script(seed, Ops);
            var m = Build();
            for (int i = 0; i < ops.Count; i++)
            {
                Apply(m, ops[i]);
                var orphans = Orphans(m);
                var (live, fresh) = HashCheck(m);
                if (orphans.Count == 0 && live == fresh) continue;
                failures.Add($"seed {seed} op #{i} {ops[i]}:\n" +
                             string.Join("\n", orphans.Take(6).Select(s => "  " + s)) +
                             (live != fresh ? $"\n  TerrainHash live {live:X16} != recomputed {fresh:X16}" : "") +
                             $"\n ops leading in:\n{Tail(ops, i)}\n{Ascii(m)}");
                break;
            }
        }
        foreach (var f in failures) _out.WriteLine(f);
        Assert.True(failures.Count == 0, $"{failures.Count} seed(s) broke a terrain invariant:\n" + string.Join("\n", failures.Take(3)));
    }

    [Fact]
    public void SweepTerrainFuzz_Determinism_SameOpsSameState()
    {
        for (int seed = 1; seed <= Seeds; seed++)
        {
            var ops = Script(seed, Ops);
            var a = Build(); var b = Build();
            for (int i = 0; i < ops.Count; i++)
            {
                Apply(a, ops[i]); Apply(b, ops[i]);
                if (i % 50 != 49 && i != ops.Count - 1) continue;
                var d = FirstDiff(DeepState(a), DeepState(b));
                Assert.True(d == null, $"seed {seed} op #{i}: two maps fed the same ops differ:\n{d}");
            }
        }
    }

    // Capture -> 1..40 wrong ops -> Restore, at random points; must reproduce the captured
    // state exactly, and the replay must then track the uninterrupted run op for op.
    [Fact]
    public void SweepTerrainFuzz_Rollback_RestoreThenReplayMatchesStraightRun()
    {
        var failures = new List<string>();
        for (int seed = 1; seed <= Seeds; seed++)
        {
            var ops = Script(seed, Ops);
            var straight = new List<List<string>>(ops.Count);
            var a = Build();
            foreach (var op in ops) { Apply(a, op); straight.Add(DeepState(a)); }

            var r = new Random(seed * 7919);
            var b = Build();
            string fail = null;
            for (int i = 0; i < ops.Count && fail == null; i++)
            {
                if (r.Next(40) == 0)
                {
                    var before = DeepState(b);
                    var snap = b.CaptureTerrain();
                    int wrong = r.Next(1, 41);
                    var wr = new Random(seed * 31 + i);
                    for (int j = 0; j < wrong; j++) Apply(b, RandomOp(wr, 50_000 + j));
                    b.RestoreTerrain(snap);
                    var d = FirstDiff(before, DeepState(b), "captured", "restored");
                    if (d != null) { fail = $"seed {seed} before op #{i}: restore after {wrong} wrong ops does not reproduce the capture:\n{d}\n{Ascii(b)}"; break; }
                }
                Apply(b, ops[i]);
                var d2 = FirstDiff(straight[i], DeepState(b), "straight", "replay");
                if (d2 != null)
                    fail = $"seed {seed} op #{i} {ops[i]}: replay after a rollback diverged from the straight run:\n{d2}\n ops:\n{Tail(ops, i)}\n{Ascii(b)}";
            }
            if (fail != null) failures.Add(fail);
        }
        foreach (var f in failures) _out.WriteLine(f);
        Assert.True(failures.Count == 0, $"{failures.Count}/{Seeds} seed(s) diverged after a rollback:\n" + string.Join("\n", failures.Take(2)));
    }

    // The degenerate rollback: Capture then Restore with NOTHING in between (what a peer
    // does when its prediction turned out right but it rolled back anyway, or what a
    // save-state does). The restored map must behave exactly like the one that was never
    // restored.
    [Fact]
    public void SweepTerrainFuzz_NoopRestore_DoesNotChangeTheFuture()
    {
        var failures = new List<string>();
        for (int seed = 1; seed <= Seeds; seed++)
        {
            var ops = Script(seed, Ops);
            var a = Build(); var b = Build();
            var r = new Random(seed * 104729);
            for (int i = 0; i < ops.Count; i++)
            {
                if (r.Next(25) == 0) b.RestoreTerrain(b.CaptureTerrain());
                Apply(a, ops[i]); Apply(b, ops[i]);
                var d = FirstDiff(DeepState(a), DeepState(b), "never-restored", "noop-restored");
                if (d == null) continue;
                failures.Add($"seed {seed} op #{i} {ops[i]}:\n{d}\n ops:\n{Tail(ops, i)}\n never-restored:\n{Ascii(a)}\n noop-restored:\n{Ascii(b)}");
                break;
            }
        }
        foreach (var f in failures) _out.WriteLine(f);
        Assert.True(failures.Count == 0, $"{failures.Count}/{Seeds} seed(s): a no-op Capture/Restore changed what happened next:\n" + string.Join("\n", failures.Take(2)));
    }
}

public class SweepTerrainFuzzCoverageProbe
{
    private readonly ITestOutputHelper _out;
    public SweepTerrainFuzzCoverageProbe(ITestOutputHelper o) { _out = o; }

    // Prints what the fuzz actually exercised (passes; coverage evidence for the findings doc).
    [Fact]
    public void SweepTerrainFuzz_CoverageProbe()
    {
        int maxGrow = 0, maxPend = 0, maxSpikes = 0, maxFoam = 0, maxOwn = 0, maxRot = 0, maxMass = 0, changed = 0, total = 0;
        var kinds = new Dictionary<SweepTerrainHarness.OpKind, int>();
        for (int seed = 1; seed <= 6; seed++)
        {
            var ops = SweepTerrainHarness.Script(seed, 1500);
            var m = SweepTerrainHarness.Build();
            foreach (var op in ops)
            {
                ulong before = m.ChecksumTerrain();
                SweepTerrainHarness.Apply(m, op);
                total++;
                if (m.ChecksumTerrain() != before && op.Kind is not (SweepTerrainHarness.OpKind.Tick or SweepTerrainHarness.OpKind.TickMany))
                {
                    changed++;
                    kinds[op.Kind] = kinds.GetValueOrDefault(op.Kind) + 1;
                }
                maxGrow = Math.Max(maxGrow, m.Graph.Growing.Count);
                maxPend = Math.Max(maxPend, m.Graph.Pending.Count);
                int spikes = 0;
                for (int x = -14; x < 14; x++) for (int y = -8; y < 10; y++) if (m.GetCellState(x, y) == TileState.Spike) spikes++;
                maxSpikes = Math.Max(maxSpikes, spikes);
                maxFoam = Math.Max(maxFoam, m.Foam.Entries.Count);
                maxOwn = Math.Max(maxOwn, m.Ownership.Entries.Count);
                maxRot = Math.Max(maxRot, m.Rot.Entries.Count);
                maxMass = Math.Max(maxMass, m.Mass.Entries.Count);
            }
            if (seed == 1) _out.WriteLine(SweepTerrainHarness.Ascii(m));
        }
        _out.WriteLine($"ops {total}, edit ops that changed terrain {changed}: " + string.Join(", ", kinds.Select(kv => $"{kv.Key}={kv.Value}")));
        _out.WriteLine($"max growing {maxGrow}, pending {maxPend}, spikes {maxSpikes}, foam timers {maxFoam}, owned {maxOwn}, rot {maxRot}, mass buckets {maxMass}");
    }
}
