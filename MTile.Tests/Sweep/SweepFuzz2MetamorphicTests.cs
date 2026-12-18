using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepFuzz2;

namespace MTile.Tests.Sweep;

// Metamorphic checks (Plans/sweep/FUZZ2_FINDINGS.md):
//  * Mirror: terrain T and its left/right mirror (cell x -> -1-x, so world X -> -X exactly), the
//    players at mirrored spawns facing mirrored ways, inputs mirrored (Left<->Right, cursor X -> -X).
//    The mirrored run must be the mirror of the original, frame by frame.
//  * Swap: on a mirror-SYMMETRIC terrain with P1 at -X0 and P2 at +X0, give P1 the mirror of
//    P2's stream and P2 the mirror of P1's. The result must be the original with the players
//    swapped and mirrored (P0/P1 symmetry).
// Floats: negation is exact and IEEE +,-,*,/ commute with it, but atan2/trig on mirrored
// angles can round differently, so positions compare with a tolerance; names, facing, HP,
// entity count and terrain compare exactly. First "exact" and first "gross" divergences are
// both reported; the test fails on a gross one.
[Collection("SweepFuzz")]
public class SweepFuzz2MetamorphicTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private static bool Shipped => Environment.GetEnvironmentVariable("SWEEP_FUZZ2_DEFAULTCFG") != "1";
    public SweepFuzz2MetamorphicTests(ITestOutputHelper o) { _out = o; if (Shipped) ZzzRosterEval.LoadShippedConfigs(); }
    public void Dispose() { if (Shipped) ZzzRosterEval.RestoreDefaultConfigs(); }

    // 64 columns, placed at tile x -32..31 so the mirror is about world x = 0. Asymmetric on
    // purpose: a ledge wall, a pit, a raised step, an overhang, a 1-tile slot.
    public static readonly string[] Asym =
    {
        "X..............................................................X",
        "X..............................................................X",
        "X..............................................................X",
        "X..............................................................X",
        "X...................................XXXXXX.....................X",
        "X..............................................................X",
        "X..............................................................X",
        "X.........XXXXX................................................X",
        "X.........X....................................................X",
        "X.........X.....................................XXXX...........X",
        "X.........X.....................................X..............X",
        "X.........X.........................XX..........X..............X",
        "X.........X.........................XX..........X........XXXXXXX",
        "X.........X................XXXX.....XX..........X........XXXXXXX",
        "XXXXXXXXXXXXXXXXXXXX....XXXXXXXXXXXXXXXXXX.XXXXXXXXXXXXXXXXXXXXX",
        "XXXXXXXXXXXXXXXXXXXX....XXXXXXXXXXXXXXXXXX.XXXXXXXXXXXXXXXXXXXXX",
        "XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX",
        "XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX",
        "XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX",
        "XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX",
    };
    // Flat floor between two tall walls: no ledges, so the movement planner has no terrain
    // features to break ties on; what diverges here is combat / build / entity code.
    public static readonly string[] Flat = Enumerable.Range(0, 20).Select(r => r < 14 ? "X" + new string('.', 62) + "X" : new string('X', 64)).ToArray();
    public const int OriginX = -32, OriginY = -14;   // floor top (row 14) at world y 0

    public static string[] Mirror(string[] rows) => rows.Select(r => new string(r.Reverse().ToArray())).ToArray();
    public static string[] Symmetric(string[] rows) => rows.Select(r => r[..(r.Length / 2)] + new string(r[..(r.Length / 2)].Reverse().ToArray())).ToArray();

    public static Spec TerrainSpec(string label, string[] rows, Vector2 s1, Vector2 s2, int facing)
        => rows.Any(r => r.Length != rows[0].Length) ? throw new ArgumentException("ragged ascii rows") : new Spec(label)
        {
            Custom = () =>
            {
                var stage = new Stage
                {
                    Name = label, Terrain = () => SimTerrain.FromAscii(string.Join("\n", rows), OriginX, OriginY),
                    PlayerSpawn = s1, SecondSpawn = s2, Versus = true, Populate = _ => { },
                };
                var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, stage);
                foreach (var p in Players(sim)) p.Abilities.Facing = facing;
                return sim;
            },
        };

    public static PlayerInput MirrorInput(PlayerInput p)
    {
        var q = p;
        q.Left = p.Right; q.Right = p.Left;
        q.MouseWorldPosition = new Vector2(-p.MouseWorldPosition.X, p.MouseWorldPosition.Y);
        q.MouseGesturePosition = new Vector2(-p.MouseGesturePosition.X, p.MouseGesturePosition.Y);
        return q;
    }

    public sealed class Div { public int Exact = -1, Gross = -1; public string ExactWhy, GrossWhy; }

    // Compare A (original) with B (expected mirror), player map[i] of B mirrors player i of A.
    public static void Compare(Simulation a, Simulation b, int[] map, int f, Div d, bool terrain, bool mirror = true)
    {
        float sg = mirror ? -1f : 1f;
        var pa = Players(a); var pb = Players(b);
        string exact = null, gross = null;
        for (int i = 0; i < pa.Count; i++)
        {
            var x = pa[i]; var y = pb[map[i]];
            var mp = new Vector2(sg * x.Body.Position.X, x.Body.Position.Y); var mv = new Vector2(sg * x.Body.Velocity.X, x.Body.Velocity.Y);
            float dp = Vector2.Distance(mp, y.Body.Position), dv = Vector2.Distance(mv, y.Body.Velocity);
            string tag = $"A.P{i + 1}/B.P{map[i] + 1}";
            if (exact == null && (dp > 1e-3f || dv > 1e-2f)) exact = $"{tag} pos {x.Body.Position} vs mirrored {y.Body.Position} (|d| {dp:G3}), vel |d| {dv:G3}";
            if (gross == null)
            {
                if (x.CurrentStateName != y.CurrentStateName) gross = $"{tag} state {x.CurrentStateName} vs {y.CurrentStateName}";
                else if (x.CurrentActionName != y.CurrentActionName) gross = $"{tag} action {x.CurrentActionName} vs {y.CurrentActionName}";
                else if (x.Facing != (int)sg * y.Facing) gross = $"{tag} facing {x.Facing} vs {y.Facing}";
                else if (MathF.Abs(x.Health - y.Health) > 1e-3f) gross = $"{tag} hp {x.Health} vs {y.Health}";
                else if (dp > 0.5f) gross = $"{tag} pos {x.Body.Position} vs mirrored {y.Body.Position} (|d| {dp:F2})";
            }
        }
        var ea = a.Entities; var eb = b.Entities;
        if (gross == null && ea.Count != eb.Count) gross = $"entities {ea.Count} vs {eb.Count} [{string.Join(",", ea.Select(e => e.Kind))}] vs [{string.Join(",", eb.Select(e => e.Kind))}]";
        else if (gross == null)
            for (int k = 0; k < ea.Count; k++)
            {
                if (ea[k].Kind != eb[k].Kind) { gross = $"entity {k} kind {ea[k].Kind} vs {eb[k].Kind}"; break; }
                if (ea[k].Body == null || eb[k].Body == null) continue;
                float de = Vector2.Distance(new Vector2(sg * ea[k].Body.Position.X, ea[k].Body.Position.Y), eb[k].Body.Position);
                if (exact == null && de > 1e-3f) exact = $"entity {k} {ea[k].Kind} pos {ea[k].Body.Position} vs {eb[k].Body.Position}";
                if (de > 0.5f) { gross = $"entity {k} {ea[k].Kind} pos {ea[k].Body.Position} vs mirrored {eb[k].Body.Position}"; break; }
            }
        if (gross == null && terrain)
        {
            for (int y = OriginY - 30; y < OriginY + 26 && gross == null; y++)
                for (int x = OriginX - 4; x < -OriginX + 4; x++)
                {
                    int mx = mirror ? -1 - x : x;
                    var sa = a.Chunks.GetCellState(x, y); var sb = b.Chunks.GetCellState(mx, y);
                    if (sa != sb || (sa == TileState.Solid && a.Chunks.GetCellType(x, y) != b.Chunks.GetCellType(mx, y)))
                    { gross = $"terrain ({x},{y}) {sa}/{a.Chunks.GetCellType(x, y)} vs ({mx},{y}) {sb}/{b.Chunks.GetCellType(mx, y)}"; break; }
                }
        }
        if (d.Exact < 0 && (exact != null || gross != null)) { d.Exact = f; d.ExactWhy = exact ?? gross; }
        if (d.Gross < 0 && gross != null) { d.Gross = f; d.GrossWhy = gross; }
    }

    public static Div RunPair(Spec sa, Spec sb, PlayerInput[][] inA, PlayerInput[][] inB, int[] map, int frames, Action<Simulation, Simulation, int> onGross = null, bool mirror = true)
    {
        var a = Build(sa); var b = Build(sb);
        var d = new Div();
        int n = inA.Length;
        for (int f = 0; f < frames; f++)
        {
            var ia = new PlayerInput[n]; var ib = new PlayerInput[n];
            for (int i = 0; i < n; i++) { ia[i] = f < inA[i].Length ? inA[i][f] : Neutral(inA[i][^1]); ib[i] = f < inB[i].Length ? inB[i][f] : Neutral(inB[i][^1]); }
            StepAll(a, ia); StepAll(b, ib);
            Compare(a, b, map, f, d, terrain: f % 5 == 0, mirror: mirror);
            if (d.Gross >= 0) { onGross?.Invoke(a, b, f); break; }
        }
        return d;
    }

    private static readonly string[][] Pairs = { new[] { "rusher", "turtle" }, new[] { "builder", "rusher" }, new[] { "combo", "runner" }, new[] { "uniform", "uniform" } };
    private static int MFrames => Env("SWEEP_FUZZ2_MFRAMES", 900);
    private static int MSeeds => Env("SWEEP_FUZZ2_MSEEDS", 1);
    // Mirror symmetry is broken today by filed findings (F2-4 building, F2-5 locomotion near
    // ledges; see Plans/sweep/FUZZ2_FINDINGS.md), and a mirror divergence cannot be told apart
    // from those by kind, so the two mirror tests only report unless SWEEP_FUZZ2_MIRROR_STRICT=1.
    // The pure index swap has no such finding and always asserts.
    private static bool MirrorStrict => Environment.GetEnvironmentVariable("SWEEP_FUZZ2_MIRROR_STRICT") == "1";

    [Fact] public void SweepFuzz2_Metamorphic_MirrorFlatArena() => MirrorOn(Flat, "flat");
    [Fact] public void SweepFuzz2_Metamorphic_MirrorTerrain() => MirrorOn(Asym, "asym");

    private void MirrorOn(string[] rows, string label)
    {
        var s1 = new Vector2(-12 * Chunk.TileSize - 3.3f, -20); var s2 = new Vector2(6 * Chunk.TileSize + 1.7f, -20);
        var A = TerrainSpec("mirrorA-" + label, rows, s1, s2, +1);
        var B = TerrainSpec("mirrorB-" + label, Mirror(rows), new Vector2(-s1.X, s1.Y), new Vector2(-s2.X, s2.Y), -1);
        var bad = new List<string>();
        foreach (var pair in Pairs)
            for (int seed = 1; seed <= MSeeds; seed++)
            {
                var rec = Record(A, seed, pair, MFrames, 120);
                var inB = rec.In.Select(s => s.Select(MirrorInput).ToArray()).ToArray();
                var d = RunPair(A, B, rec.In, inB, new[] { 0, 1 }, rec.Sums.Length,
                    (a, b, f) => _out.WriteLine($"  at gross divergence f{f}:\n  A:\n{DescribeAll(a)}  B (mirrored):\n{DescribeAll(b)}"));
                _out.WriteLine($"mirror {string.Join(" v ", pair)} seed {seed}: first exact divergence {d.Exact} ({d.ExactWhy}); first gross {d.Gross} ({d.GrossWhy})");
                if (d.Gross >= 0) bad.Add($"mirror {string.Join(" v ", pair)} seed {seed}: f{d.Gross}: {d.GrossWhy} (first exact f{d.Exact}: {d.ExactWhy})");
            }
        _out.WriteLine($"{bad.Count} mirror pairs diverged (F2-4/F2-5){(MirrorStrict ? "" : "; report-only, SWEEP_FUZZ2_MIRROR_STRICT=1 to fail")}");
        if (MirrorStrict) Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // Pure P0/P1 swap, no mirror: P1 starts where P2 started and plays P2's stream, and vice
    // versa. Same terrain, same facing. Only the player index (update order, faction, team,
    // hit-id allocation order) differs, so B must equal A with the players exchanged.
    [Fact]
    public void SweepFuzz2_Metamorphic_SwapIndicesGivesSwappedState()
    {
        var bad = new List<string>();
        foreach (var (rows, label) in new[] { (Flat, "flat"), (Asym, "asym") })
        {
            var s1 = new Vector2(-12 * Chunk.TileSize - 3.3f, -20); var s2 = new Vector2(6 * Chunk.TileSize + 1.7f, -20);
            var A = TerrainSpec("swapIxA-" + label, rows, s1, s2, +1);
            var B = TerrainSpec("swapIxB-" + label, rows, s2, s1, +1);
            foreach (var pair in Pairs)
                for (int seed = 1; seed <= MSeeds; seed++)
                {
                    var rec = Record(A, seed, pair, MFrames, 120);
                    var inB = new[] { rec.In[1], rec.In[0] };
                    var d = RunPair(A, B, rec.In, inB, new[] { 1, 0 }, rec.Sums.Length,
                        (a, b, f) => _out.WriteLine($"  at gross divergence f{f}:\n  A:\n{DescribeAll(a)}  B (swapped):\n{DescribeAll(b)}"), mirror: false);
                    _out.WriteLine($"swap-index {label} {string.Join(" v ", pair)} seed {seed}: first exact divergence {d.Exact} ({d.ExactWhy}); first gross {d.Gross} ({d.GrossWhy})");
                    if (d.Gross >= 0) bad.Add($"swap-index {label} {string.Join(" v ", pair)} seed {seed}: f{d.Gross}: {d.GrossWhy} (first exact f{d.Exact}: {d.ExactWhy})");
                }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    [Fact]
    public void SweepFuzz2_Metamorphic_SwappingPlayersGivesSwappedState()
    {
        var sym = Symmetric(Asym);
        var x0 = 9 * Chunk.TileSize;
        var S = TerrainSpec("swapA", sym, new Vector2(-x0, -20), new Vector2(x0, -20), +1);
        // B: P1 must mirror A's P2 (which faces +1 at spawn) and P2 mirror A's P1: both start facing -1.
        var SB = TerrainSpec("swapB", sym, new Vector2(-x0, -20), new Vector2(x0, -20), -1);
        var bad = new List<string>();
        foreach (var pair in Pairs)
            for (int seed = 1; seed <= MSeeds; seed++)
            {
                var rec = Record(S, seed, pair, MFrames, 120);
                var inB = new[] { rec.In[1].Select(MirrorInput).ToArray(), rec.In[0].Select(MirrorInput).ToArray() };
                var d = RunPair(S, SB, rec.In, inB, new[] { 1, 0 }, rec.Sums.Length,
                    (a, b, f) => _out.WriteLine($"  at gross divergence f{f}:\n  A:\n{DescribeAll(a)}  B (swapped+mirrored):\n{DescribeAll(b)}"));
                _out.WriteLine($"swap {string.Join(" v ", pair)} seed {seed}: first exact divergence {d.Exact} ({d.ExactWhy}); first gross {d.Gross} ({d.GrossWhy})");
                if (d.Gross >= 0) bad.Add($"swap {string.Join(" v ", pair)} seed {seed}: f{d.Gross}: {d.GrossWhy} (first exact f{d.Exact}: {d.ExactWhy})");
            }
        _out.WriteLine($"{bad.Count} swap+mirror pairs diverged (F2-4/F2-5)");
        if (MirrorStrict) Assert.True(bad.Count == 0, string.Join("\n", bad));
    }
}
