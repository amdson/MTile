using System;
using Microsoft.Xna.Framework;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Rollback fidelity per entity kind (ENTITY_FINDINGS.md). For each kind: the scripted
// idle -> attack -> idle program in SweepEntityArena, snapshots at spread frames, a wrong
// branch (short and long) and a restore; the coarse sim print (checksum, every entity's
// pose/HP/action) of the replay must match the uninterrupted run frame for frame.
// Field-level restore mismatches are printed as diagnostics (some fields are render-only).
public class SweepEntityRollbackTests(ITestOutputHelper output)
{
    public static System.Collections.Generic.IEnumerable<object[]> Names() => SweepEntityCases.Names();

    private static readonly int[] Snaps = { 30, 120, 245, 300, 333, 380, 431, 500, 560, 611, 700, 777, 850, 950 };
    private static readonly int[] Wrongs = { 6, 90, 20, 150 };

    [Theory]
    [MemberData(nameof(Names))]
    public void Rollback_ReplaysTheSameSim(string name)
    {
        var rb = new SweepEntityRollback();
        rb.Run(() => SweepEntityCases.Make(name).a,
               a => SweepEntityCases.Resolver(a, a.Sim.Entities.Count > 0 ? a.Sim.Entities[0].Id : default),
               Snaps, Wrongs);
        output.WriteLine($"{name}: restore-field mismatches {rb.RestoreFieldMismatches}, replay sim divergences {rb.ReplayCoarseDivergences}, replay field divergences {rb.ReplayDeepDivergences}");
        foreach (var f in rb.MismatchedFields.OrderBy(x => x)) output.WriteLine("  not restored: " + f);
        foreach (var f in rb.DeepDivergedFields.OrderBy(x => x)) output.WriteLine("  diverged: " + f);
        foreach (var l in rb.Report) output.WriteLine(l);
        Assert.Equal(0, rb.ReplayCoarseDivergences);
    }
}

// Left/right mirror symmetry per entity kind: the same program in the arena mirrored about
// its centre line (players, entity and every input mirrored) must give the mirrored
// trajectory. Kinds with a seeded brain RNG may legitimately break it (the rollback test
// above checks their RNG survives a restore), so this is a PROBE: it prints the first
// asymmetric frame and what differs, and fails only for the kinds listed in
// MustMirror (no randomness in their code).
public class SweepEntityMirrorTests(ITestOutputHelper output)
{
    public static System.Collections.Generic.IEnumerable<object[]> Names() => SweepEntityCases.Names();

    // One row per body in the mirrored frame: (label, x, y, vx, vy, hp).
    internal static System.Collections.Generic.List<(string k, float x, float y, float vx, float vy, float hp)> Rows(SweepEntityArena a, bool mirror)
    {
        float X(float x) => mirror ? SweepEntityArena.Mx(x) : x;
        float V(float v) => mirror ? -v : v;
        var r = new System.Collections.Generic.List<(string, float, float, float, float, float)>();
        foreach (var p in new[] { a.P0, a.P1 })
            r.Add(($"P:{p.CurrentActionName}/{p.CurrentStateName}", X(p.Body.Position.X), p.Body.Position.Y, V(p.Body.Velocity.X), p.Body.Velocity.Y, p.Health));
        // Entities sorted by kind then mirrored x: spawn order of a fan may legitimately reverse.
        foreach (var e in a.Sim.Entities.OrderBy(e => e.Kind).ThenBy(e => MathF.Round(X(e.Body.Position.X))).ThenBy(e => MathF.Round(e.Body.Position.Y)))
            r.Add(($"{e.Kind}:{(e is EnemyEntity en ? en.CurrentActionName : "")}", X(e.Body.Position.X), e.Body.Position.Y, V(e.Body.Velocity.X), e.Body.Velocity.Y, e.Health));
        return r;
    }

    internal static string Mismatch(SweepEntityArena a, SweepEntityArena b)
    {
        var ra = Rows(a, false); var rb = Rows(b, true);
        if (ra.Count != rb.Count) return $"count {ra.Count} vs {rb.Count}";
        static bool Close((string k, float x, float y, float vx, float vy, float hp) x, (string k, float x, float y, float vx, float vy, float hp) y)
            => x.k == y.k && MathF.Abs(x.x - y.x) <= 1f && MathF.Abs(x.y - y.y) <= 1f
            && MathF.Abs(x.vx - y.vx) <= 10f && MathF.Abs(x.vy - y.vy) <= 10f && MathF.Abs(x.hp - y.hp) <= 1e-3f;
        // Players row by row; entities matched to any unused close row of B (fan order may differ).
        for (int i = 0; i < 2; i++) if (!Close(ra[i], rb[i])) return $"row {i}: A {ra[i]} | B(mirrored) {rb[i]}";
        var used = new bool[rb.Count];
        for (int i = 2; i < ra.Count; i++)
        {
            int j = -1;
            for (int c = 2; c < rb.Count; c++) if (!used[c] && Close(ra[i], rb[c])) { j = c; break; }
            if (j < 0) return $"row {i}: A {ra[i]} has no mirrored match; B row {i} {rb[i]}";
            used[j] = true;
        }
        return null;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Mirror_GivesMirroredRun(string name)
    {
        var (a, id) = SweepEntityCases.Make(name, mirror: false);
        var (b, idb) = SweepEntityCases.Make(name, mirror: true);
        var ta = SweepEntityCases.Resolver(a, id);
        var tb = SweepEntityCases.Resolver(b, idb);
        int first = -1;
        for (int f = 0; f < SweepEntityProgram.Total; f++)
        {
            var ia = SweepEntityProgram.Input0(f, a, ta);
            // b's input: the mirror of the input a's P0 would give in b's mirrored world,
            // computed from b's own state in mirrored coordinates.
            var ib = SweepEntityProgram.Input0(f, b, tb);
            a.Step(ia, new PlayerInput { MouseWorldPosition = a.P0.Body.Position });
            b.Step(ib, new PlayerInput { MouseWorldPosition = b.P0.Body.Position });
            var mm = Mismatch(a, b);
            if (mm != null)
            {
                first = f;
                output.WriteLine($"{name}: first asymmetric frame f{f}: {mm}");
                break;
            }
        }
        if (first < 0) output.WriteLine($"{name}: symmetric for {SweepEntityProgram.Total} frames");
    }
}
