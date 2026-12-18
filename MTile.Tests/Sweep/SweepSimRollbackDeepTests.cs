using System;
using System.Collections.Generic;
using System.Linq;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Snapshot completeness, measured with a reflection deep-diff of the WHOLE object graph
// reachable from Simulation (SweepSimDeepDiff), not the 4-float-per-body Checksum.
//
//   reference R : fuzz inputs 0..N straight through
//   twin      T : same inputs 0..N straight through (a second fresh sim)
//   rolled    B : inputs 0..M, Snapshot, k frames of WRONG inputs, Restore, inputs M..N
//
// Anything that differs R-vs-B but not R-vs-T is state a rollback does not restore.
// Anything that differs R-vs-T is a determinism problem (or a field that is pure scratch).
[Collection("SweepSim")]
public class SweepSimRollbackDeepTests(ITestOutputHelper output) : IDisposable
{
    public void Dispose() => ZzzRosterEval.RestoreDefaultConfigs();

    // Fields that are documented per-step scratch, re-derived before any read, or caches
    // invalidated by Restore. Each is justified in Plans/sweep/SIMCORE_FINDINGS.md.
    internal static readonly string[] Scratch =
    {
        "Simulation._bodyScratch", "Simulation._entityScratch", "Simulation._restoreIdScratch", "Simulation._restoreLiveScratch",
        "Simulation._entitiesCache", "Simulation._bodiesCache", "Simulation._entitiesDirty", "Simulation._bodiesDirty",
        "Simulation._lastStreamChunk", "Simulation._streamCacheValid",
        // Terrain journal: B trims it after the restore (as RollbackSession does), R never does.
        "TerrainJournal._entries", "TerrainJournal._baseMark",
        // Render/animation-only caches on live FSM objects (ActionVars.cs:15 lists the trails as
        // render-only; the grip/progress/inward fields feed AnimationProgress/TryAnimationGrip/
        // AnimationTag only and are reset by ResetTransient on restore).
        "._trail", "._tipTrail", "._gripCorner", "._hasGrip", "._progress", "WallJumpingState._inward",
        // Per-frame corrector solve scratch (rewritten before it is read each frame; a 600-frame
        // follow-up in SweepSim_Probe_RollbackLeakInventory never saw it reach state).
        "._correctorScratch",
        "EnvironmentContext.Corrector",   // the same CorrectorScratch, reached through the context
    };

    internal static int MaxDiffs = 30;
    // Collapse a diff list to its distinct field paths (indices and values dropped).
    internal static List<string> Distinct(IEnumerable<string> diffs) => diffs
        .Select(d => System.Text.RegularExpressions.Regex.Replace(d.Split(": ")[0], @"\[\d+\]|#\d+", "[]"))
        .Distinct().ToList();

    internal static List<string> DeepDiff(Simulation a, Simulation b, params string[] extraSkips)
    {
        var o = new SweepSimDeepDiff.Options { MaxDiffs = MaxDiffs };
        foreach (var s in Scratch) o.SkipFields.Add(s);
        foreach (var s in extraSkips) o.SkipFields.Add(s);
        return SweepSimDeepDiff.Diff(a, b, o);
    }

    private static void Run(Simulation sim, SweepFuzzHarness.Run run, int from, int to)
    {
        for (int f = from; f < to; f++) sim.Step(run.P1[f], run.P2[f]);
    }

    public static IEnumerable<object[]> Cases() => new[]
    {
        new object[] { "island", 1, 700, 6 },
        new object[] { "garden", 2, 900, 9 },
        new object[] { "duel_hall", 3, 650, 4 },
        new object[] { "fractured_island", 1, 800, 7 },
        new object[] { "arena", 2, 600, 5 },
        new object[] { "frogs", 1, 600, 8 },
        new object[] { "aspid", 3, 700, 5 },
        new object[] { "plant_show", 1, 700, 9 },
        new object[] { "training", 1, 500, 6 },
        new object[] { "bird_cliff", 2, 700, 5 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void SweepSim_RollbackRestoresTheWholeObjectGraph(string stage, int seed, int m, int k)
    {
        ZzzRosterEval.LoadShippedConfigs();
        int n = m + k + 20;
        var run = SweepFuzzHarness.Record(stage, seed, n);

        var r = SweepFuzzHarness.Build(stage); Run(r, run, 0, n);
        var t = SweepFuzzHarness.Build(stage); Run(t, run, 0, n);
        var b = SweepFuzzHarness.Build(stage); Run(b, run, 0, m);
        var snap = b.Snapshot();
        var rng = new Random(seed * 31 + m);
        for (int i = 0; i < k; i++) b.Step(run.P1[rng.Next(n)], run.P2[rng.Next(n)]);
        b.Restore(snap);
        if (snap.Terrain != null) b.TrimTerrainJournal(snap.Terrain.JournalMark);
        Run(b, run, m, n);

        r.Snapshot(); t.Snapshot(); b.Snapshot();   // refresh every sim's snapshot stores: only live state may differ
        var det = DeepDiff(r, t).Where(d => !d.Contains("(order)")).ToList();
        var rb = DeepDiff(r, b).Where(d => !d.Contains("(order)")).ToList();
        output.WriteLine($"{stage} seed {seed}: rollback at {m} depth {k}, compare at {n}");
        output.WriteLine($"  checksum R {r.Checksum():x16} T {t.Checksum():x16} B {b.Checksum():x16}");
        output.WriteLine($"  determinism diffs (R vs T): {det.Count}");
        foreach (var d in det) output.WriteLine("    " + d);
        output.WriteLine($"  rollback diffs (R vs B): {rb.Count}");
        foreach (var d in rb) output.WriteLine("    " + d);
        Assert.True(det.Count == 0, $"two fresh sims fed identical inputs differ:\n{string.Join("\n", det)}");
        Assert.True(rb.Count == 0, $"snapshot/restore leaves state behind ({stage} seed {seed}, rollback at {m} depth {k}):\n{string.Join("\n", rb)}");
    }

    // Inventory (passes): the distinct leaking field paths over every case, and whether the
    // leak ever reaches the checksum / deep hash within 600 further frames of identical input.
    [Fact]
    public void SweepSim_Probe_RollbackLeakInventory()
    {
        ZzzRosterEval.LoadShippedConfigs();
        int saved = MaxDiffs; MaxDiffs = 20000;
        try
        {
            var all = new SortedDictionary<string, SortedSet<string>>();
            foreach (var c in Cases())
            {
                string stage = (string)c[0]; int seed = (int)c[1], m = (int)c[2], k = (int)c[3];
                int n = m + k + 20, tail = 600;
                var run = SweepFuzzHarness.Record(stage, seed, n + tail);
                var r = SweepFuzzHarness.Build(stage); Run(r, run, 0, n);
                var b = SweepFuzzHarness.Build(stage); Run(b, run, 0, m);
                var snap = b.Snapshot();
                var rng = new Random(seed * 31 + m);
                for (int i = 0; i < k; i++) b.Step(run.P1[rng.Next(n)], run.P2[rng.Next(n)]);
                b.Restore(snap);
                if (snap.Terrain != null) b.TrimTerrainJournal(snap.Terrain.JournalMark);
                Run(b, run, m, n);
                r.Snapshot(); b.Snapshot();   // refresh both sims' snapshot stores so only live state differs
                var raw = DeepDiff(r, b, "TerrainJournal._entries", "TerrainJournal._baseMark");
                foreach (var d in raw) if (d.Contains("_chunks") || d.Contains("_combat") || d.Contains("_spikes") || d.Contains("(order)")) output.WriteLine($"  {stage}: {d}");
                foreach (var d in Distinct(raw))
                {
                    if (!all.TryGetValue(d, out var set)) all[d] = set = new SortedSet<string>();
                    set.Add(stage);
                }
                int div = -1;
                for (int f = n; f < n + tail; f++)
                {
                    r.Step(run.P1[f], run.P2[f]); b.Step(run.P1[f], run.P2[f]);
                    if (SweepFuzzHarness.DeepHash(r) != SweepFuzzHarness.DeepHash(b)) { div = f; break; }
                }
                output.WriteLine($"{stage}/{seed}: deep hash after {tail} more frames: {(div < 0 ? "identical" : $"DIVERGES at frame {div}")}");
            }
            foreach (var kv in all) output.WriteLine($"{kv.Key}   [{string.Join(",", kv.Value)}]");
        }
        finally { MaxDiffs = saved; }
    }
}
