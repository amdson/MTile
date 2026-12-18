using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepFuzz2;
using static MTile.Tests.Sweep.SweepFuzz2MetamorphicTests;

namespace MTile.Tests.Sweep;

// Investigation probes behind the findings in Plans/sweep/FUZZ2_FINDINGS.md (mirror probes,
// mass-field conservation, the FZ-7 trace). Gated: set SWEEP_FUZZ2_SCRATCH=1 to run them.
public class SweepFuzz2Scratch(ITestOutputHelper output)
{
    [Fact]
    public void SweepFuzz2Scratch_MirrorIdle()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        foreach (float sx in new[] { -132f, -137.5f, -150f, -200.3f })
            foreach (string scen in new[] { "idle", "right", "jump" })
            {
                var s1 = new Vector2(sx, -20); var s2 = new Vector2(66, -20);
                var A = TerrainSpec("A", Asym, s1, s2, +1);
                var B = TerrainSpec("B", Mirror(Asym), new Vector2(-s1.X, s1.Y), new Vector2(-s2.X, s2.Y), -1);
                var a = Build(A); var b = Build(B);
                int first = -1; string why = null;
                for (int f = 0; f < 200; f++)
                {
                    var pi = new PlayerInput { Right = scen == "right" && f < 60, Space = scen == "jump" && f % 40 < 10, MouseWorldPosition = a.Player.Body.Position + new Vector2(30, 0) };
                    var pm = MirrorInput(pi);
                    a.Step(pi, default); b.Step(pm, default);
                    var pa = a.Player.Body; var pb = b.Player.Body;
                    float d = Vector2.Distance(new Vector2(-pa.Position.X, pa.Position.Y), pb.Position);
                    if (first < 0 && (d > 1e-4f || a.Player.CurrentStateName != b.Player.CurrentStateName))
                    { first = f; why = $"A {pa.Position} v {pa.Velocity} {a.Player.CurrentStateName} | B {pb.Position} v {pb.Velocity} {b.Player.CurrentStateName}"; }
                }
                output.WriteLine($"x {sx} {scen}: first divergence {first} {why}");
            }
    }
}

public class SweepFuzz2Scratch2(ITestOutputHelper output)
{
    [Fact]
    public void SweepFuzz2Scratch_EdgeProbe()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        var poly = PlayerCharacter.CreateBodyPolygon();
        output.WriteLine("body verts: " + string.Join(" ", poly.GetVertices(Vector2.Zero).Select(v => $"({v.X:R},{v.Y:R})")));
        var A = Build(TerrainSpec("A", Asym, new Vector2(-137.5f, -20), new Vector2(66, -20), +1));
        var B = Build(TerrainSpec("B", Mirror(Asym), new Vector2(137.5f, -20), new Vector2(-66, -20), -1));
        var t = CObstacleTemplate.For(poly);
        foreach (float y0 in new[] { -20f, -19.8f })
        {
            var ma = typeof(AmbientCorrector).GetMethod("FloorEnvelope", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            object[] aa = { A.Chunks, t, -137.5f, y0 - 2f, y0 + 40f, false };
            object[] bb = { B.Chunks, t, 137.5f, y0 - 2f, y0 + 40f, false };
            var ya = ma.Invoke(null, aa); var yb = ma.Invoke(null, bb);
            output.WriteLine($"y0 {y0}: env A {ya} found {aa[5]} | B {yb} found {bb[5]}");
        }
        for (int f = 0; f < 6; f++)
        {
            A.Step(default, default); B.Step(default, default);
            output.WriteLine($"f{f} A {A.Player.Body.Position} {A.Player.Body.Velocity} {A.Player.CurrentStateName} | B {B.Player.Body.Position} {B.Player.Body.Velocity} {B.Player.CurrentStateName}");
        }
        foreach (int fa in new[] { 1, -1 })
        {
            var C = Build(TerrainSpec("C", Mirror(Asym), new Vector2(137.5f, -20), new Vector2(-66, -20), fa));
            C.Step(default, default);
            output.WriteLine($"B-terrain facing {fa}: {C.Player.Body.Position} {C.Player.CurrentStateName}");
            var D = Build(TerrainSpec("D", Asym, new Vector2(-137.5f, -20), new Vector2(66, -20), fa));
            D.Step(default, default);
            output.WriteLine($"A-terrain facing {fa}: {D.Player.Body.Position} {D.Player.CurrentStateName}");
        }
    }
}

public class SweepFuzz2Scratch3(ITestOutputHelper output)
{
    public static Polygon SymmetricBody()
    {
        var v = PlayerCharacter.CreateBodyPolygon().GetVertices(Vector2.Zero);
        // v: top, upper-right, lower-right, bottom, lower-left, upper-left
        var o = new[] { new Vector2(0, v[0].Y), v[1], v[2], new Vector2(0, v[3].Y), new Vector2(-v[2].X, v[2].Y), new Vector2(-v[1].X, v[1].Y) };
        return new Polygon(o);
    }

    [Fact]
    public void SweepFuzz2Scratch_MirrorSymBody()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        var sym = SymmetricBody();
        output.WriteLine("sym verts: " + string.Join(" ", sym.GetVertices(Vector2.Zero).Select(v => $"({v.X:R},{v.Y:R})")));
        foreach (bool useSym in new[] { false, true })
        foreach (float sx in new[] { -132f, -137.5f, -150f })
        {
            var A = Build(TerrainSpec("A", Asym, new Vector2(sx, -20), new Vector2(66, -20), +1));
            var B = Build(TerrainSpec("B", Mirror(Asym), new Vector2(-sx, -20), new Vector2(-66, -20), -1));
            if (useSym) foreach (var s in new[] { A, B }) foreach (var p in Players(s)) p.Body.Polygon = sym;
            int first = -1; string why = null;
            for (int f = 0; f < 120; f++)
            {
                var pi = new PlayerInput { Right = f < 60, MouseWorldPosition = A.Player.Body.Position + new Vector2(30, 0) };
                A.Step(pi, default); B.Step(SweepFuzz2MetamorphicTests.MirrorInput(pi), default);
                var pa = A.Player.Body; var pb = B.Player.Body;
                float d = Vector2.Distance(new Vector2(-pa.Position.X, pa.Position.Y), pb.Position);
                if (first < 0 && (d > 1e-4f || A.Player.CurrentStateName != B.Player.CurrentStateName))
                { first = f; why = $"A {pa.Position} v {pa.Velocity} {A.Player.CurrentStateName} | B {pb.Position} v {pb.Velocity} {B.Player.CurrentStateName}"; }
            }
            output.WriteLine($"sym {useSym} x {sx} right: first divergence {first} {why}; end A {A.Player.Body.Position} B {B.Player.Body.Position}");
        }
    }
}

public class SweepFuzz2Scratch4(ITestOutputHelper output)
{
    // Paint one stroke at mirrored cursor positions; compare the committed/sprouting cells.
    [Fact]
    public void SweepFuzz2Scratch_PaintMirror()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        var rnd = new Random(3);
        int asym = 0;
        for (int trial = 0; trial < 40; trial++)
        {
            float sx = -50.3f + rnd.Next(-30, 30);
            var A = Build(TerrainSpec("A", Flat, new Vector2(sx, -20), new Vector2(200, -20), +1));
            var B = Build(TerrainSpec("B", Flat, new Vector2(-sx, -20), new Vector2(-200, -20), -1));
            for (int f = 0; f < 20; f++) { A.Step(default, default); B.Step(default, default); }
            var a0 = new Vector2(rnd.Next(-60, 60) + 0.37f, rnd.Next(-70, -5) + 0.21f); var a1 = a0 + new Vector2(rnd.Next(-60, 60), rnd.Next(-40, 20));
            int n = rnd.Next(3, 40);
            var type = rnd.Next(5);
            for (int f = 0; f < n + 60; f++)
            {
                var pos = A.Player.Body.Position + Vector2.Lerp(a0, a1, Math.Clamp(f / (float)n, 0, 1));
                var pi = new PlayerInput { RightClick = f < n && f >= 4, Num1 = f < 2 && type == 0, Num2 = f < 2 && type == 1, Num3 = f < 2 && type == 2, Num4 = f < 2 && type == 3, Num5 = f < 2 && type == 4, MouseWorldPosition = pos };
                A.Step(pi, default); B.Step(SweepFuzz2MetamorphicTests.MirrorInput(pi), default);
            }
            var diffs = new List<string>();
            for (int y = -20; y < 2; y++)
                for (int x = -32; x < 32; x++)
                {
                    var sa = A.Chunks.GetCellState(x, y); var sb = B.Chunks.GetCellState(-1 - x, y);
                    if (sa != sb) diffs.Add($"({x},{y}) {sa} vs ({-1 - x},{y}) {sb}");
                }
            var ma = A.Chunks.Mass.Entries.Sum(kv => kv.Value.Amount); var mb = B.Chunks.Mass.Entries.Sum(kv => kv.Value.Amount);
            if (diffs.Count > 0 || MathF.Abs(ma - mb) > 1e-3f) asym++;
            output.WriteLine($"trial {trial} type {type} stroke {a0}->{a1} n {n}: {diffs.Count} cell diffs, mass {ma} vs {mb}, P1 {A.Player.Body.Position} vs {B.Player.Body.Position} {string.Join("; ", diffs.Take(4))}");
        }
        output.WriteLine($"asymmetric trials: {asym}/40");
    }
}

public class SweepFuzz2Scratch5(ITestOutputHelper output)
{
    // A lump deposit straight into TileMassField on mirrored cells of mirrored terrain.
    [Fact]
    public void SweepFuzz2Scratch_MassLumpMirror()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        foreach (float amt in new[] { 1.5f, 2.5f, 4f, 7f })
            foreach (var (gx, gy) in new[] { (-6, -1), (-6, -2), (-6, -4), (-31 + 1, -1) })
            {
                var A = SimTerrain.FromAscii(string.Join("\n", Flat), OriginX, OriginY);
                var B = SimTerrain.FromAscii(string.Join("\n", Mirror(Flat)), OriginX, OriginY);
                int ca = A.Mass.Deposit(A, gx, gy, amt, TileType.Dirt);
                int cb = B.Mass.Deposit(B, -1 - gx, gy, amt, TileType.Dirt);
                var diffs = new List<string>();
                for (int y = -12; y < 1; y++) for (int x = -32; x < 32; x++)
                    if (A.GetCellState(x, y) != B.GetCellState(-1 - x, y)) diffs.Add($"({x},{y}) {A.GetCellState(x, y)}|{B.GetCellState(-1 - x, y)}");
                float ma = A.Mass.Entries.Sum(k => k.Value.Amount), mb = B.Mass.Entries.Sum(k => k.Value.Amount);
                var keysA = A.Mass.Entries.Select(k => k.Key).OrderBy(k => k).ToList();
                var keysB = B.Mass.Entries.Select(k => (-1 - k.Key.gtx, k.Key.gty)).OrderBy(k => k).ToList();
                output.WriteLine($"amt {amt} at ({gx},{gy}): committed {ca}|{cb}, cell diffs {diffs.Count} {string.Join(" ", diffs.Take(4))}, mass {ma}|{mb}, buckets same {keysA.SequenceEqual(keysB)}");
            }
    }
}

public class SweepFuzz2Scratch6(ITestOutputHelper output)
{
    [Fact]
    public void SweepFuzz2Scratch_MassConservation()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        foreach (float amt in new[] { 1f, 2f, 3f, 4f, 5f, 7f, 10f })
            foreach (int gy in new[] { -1, -2, -3, -4, -6 })
            {
                var A = SimTerrain.FromAscii(string.Join("\n", Flat), OriginX, OriginY);
                int c = A.Mass.Deposit(A, -6, gy, amt, TileType.Dirt);
                float m = A.Mass.Entries.Sum(k => k.Value.Amount);
                output.WriteLine($"deposit {amt} at height {gy}: committed {c}, pooled {m:F3}, total {c + m:F3} ({(c + m > amt + 1e-3 ? "CREATED " + (c + m - amt).ToString("F3") : c + m < amt - 1e-3 ? "lost " + (amt - c - m).ToString("F3") : "conserved")})");
            }
        // Many small deposits (a painter's trickle) in open air 4 rows up, then let it settle: tiles vs mass paid.
        foreach (int gy in new[] { -2, -4, -5 })
        {
            var A = SimTerrain.FromAscii(string.Join("\n", Flat), OriginX, OriginY);
            int c = 0; float paid = 0;
            for (int i = 0; i < 200; i++) { c += A.Mass.Deposit(A, -6, gy, 0.2f, TileType.Dirt); paid += 0.2f; }
            float m = A.Mass.Entries.Sum(k => k.Value.Amount);
            float maxB = A.Mass.Entries.Max(k => k.Value.Amount);
            output.WriteLine($"trickle 200x0.2 at height {gy}: committed {c}, pooled {m:F3} (max bucket {maxB:F3}), paid {paid}");
        }
    }
}

public class SweepFuzz2Scratch7(ITestOutputHelper output)
{
    [Fact]
    public void SweepFuzz2Scratch_MassTilesVsPaid()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        foreach (float per in new[] { 0.2f, 0.6f, 1.5f, 4f, 7f })
            foreach (int gy in new[] { -1, -2, -3, -4 })
            {
                var A = SimTerrain.FromAscii(string.Join("\n", Flat), OriginX, OriginY);
                int solid0 = 0; for (int y = -14; y < 6; y++) for (int x = -32; x < 32; x++) if (A.GetCellState(x, y) != TileState.Empty) solid0++;
                float paid = 0; int committed = 0;
                for (int i = 0; i < 600; i++)
                {
                    if (paid < 30f) { committed += A.Mass.Deposit(A, -6, gy, per, TileType.Dirt); paid += per; }
                    A.TickSprouts(1f / 60f);
                }
                int solid1 = 0; for (int y = -14; y < 6; y++) for (int x = -32; x < 32; x++) if (A.GetCellState(x, y) != TileState.Empty) solid1++;
                output.WriteLine($"{per}/frame at height {gy}: paid {paid:F1}, tiles placed {solid1 - solid0} (committed {committed}) {(solid1 - solid0 > paid + 1e-3 ? "MORE TILES THAN MASS" : "")}");
            }
    }
}

public class SweepFuzz2Scratch8(ITestOutputHelper output)
{
    [Fact]
    public void SweepFuzz2Scratch_Fz7Trace()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        ZzzRosterEval.LoadShippedConfigs();
        try
        {
            var f = typeof(SweepFuzz2Repros).GetField("Fz7Script", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var script = SweepFuzz2Shrink.Decode((string)f.GetValue(null));
            string last = null;
            SweepFuzz2.Run(new Spec("bird_cliff"), script, script[0].Length + 120, after: (sim, fr) =>
            {
                if (fr < 1440) return;
                var p = sim.Player;
                int gx = (int)MathF.Floor(p.Body.Position.X / Chunk.TileSize), gy = (int)MathF.Floor(p.Body.Position.Y / Chunk.TileSize);
                string s = $"{p.CurrentStateName}/{p.CurrentActionName} cell ({gx},{gy}) {sim.Chunks.GetCellState(gx, gy)}/{sim.Chunks.GetCellType(gx, gy)}";
                if (s != last || fr % 10 == 0) output.WriteLine($"f{fr} pos {p.Body.Position} v {p.Body.Velocity} {s}");
                if (fr >= 1484 && fr <= 1540)
                {
                    var sbx = new System.Text.StringBuilder($"   f{fr} cells:");
                    for (int cx = 69; cx <= 75; cx++)
                        for (int cy = 43; cy <= 45; cy++)
                        {
                            var st = sim.Chunks.GetCellState(cx, cy);
                            string g = sim.Chunks.Graph.TryGet(cx, cy, out var nd) ? $"node:{nd.Status}/{nd.Type}" : "";
                            sim.Chunks.Mass.Entries.TryGetValue((cx, cy), out var mb);
                            if (st != TileState.Solid || g != "" || mb.Amount > 0) sbx.Append($" ({cx},{cy}){st}{g}{(mb.Amount > 0 ? " m" + mb.Amount.ToString("F2") : "")}");
                        }
                    foreach (var e in sim.Entities) if (Vector2.Distance(e.Body.Position, new Vector2(792, 484)) < 150) sbx.Append($" | {e.GetType().Name} {e.Body.Position} v {e.Body.Velocity}");
                    output.WriteLine(sbx.ToString());
                }
                if (fr == 1484 || fr == 1500 || fr == 1528 || fr == 1531 || fr == 1536) output.WriteLine(SweepFuzzHarness.Dump(sim.Chunks, p.Body.Position));
                last = s;
            });
        }
        finally { ZzzRosterEval.RestoreDefaultConfigs(); }
    }
}

public class SweepFuzz2Scratch9(ITestOutputHelper output)
{
    // Does the pilot's original FZ-7 replay still entomb P1 if Living Root regen is pushed out of the window?
    [Fact]
    public void SweepFuzz2Scratch_Fz7NoRegen()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        ZzzRosterEval.LoadShippedConfigs();
        try
        {
            var run = SweepFuzzHarness.Record("bird_cliff", 2, 1529, 0);
            foreach (int regen in new[] { 36, 100000 })
            {
                var (v, sim) = SweepFuzz2.Run(new Spec("bird_cliff") { Custom = null }, new[] { run.P1 }, 1529 + 400, stopKind: null,
                    after: (s, f) => { if (f == 0) s.Chunks.LivingRoots.DefaultRegenFrames = regen; });
                output.WriteLine($"regen {regen}: {string.Join("; ", v.Select(x => x.Kind + "@" + x.Frame))} end {sim.Player.Body.Position}");
            }
        }
        finally { ZzzRosterEval.RestoreDefaultConfigs(); }
    }
}

public class SweepFuzz2Scratch10(ITestOutputHelper output)
{
    [Fact]
    public void SweepFuzz2Scratch_GauntletEnemiesFall()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SCRATCH") != "1") return;
        var sim = Build(new Spec("gauntlet"));
        var start = sim.Entities.ToDictionary(e => e, e => e.Body.Position);
        foreach (var e in sim.Entities) output.WriteLine($"spawn {e.GetType().Name} at {e.Body.Position}");
        var first = sim.Entities.Where(e => e.Body.Position.X is 1700f or 1860f or 1930f or 1560f).ToList();
        foreach (var e in first) output.WriteLine(SweepFuzzHarness.Dump(sim.Chunks, e.Body.Position, 6, 8));
        for (int f = 0; f < 320; f++)
        {
            sim.Step(default, default);
            if (f % 40 == 0) foreach (var e in first) output.WriteLine($"f{f} {e.GetType().Name} {e.Body.Position} v {e.Body.Velocity}");
        }
    }
}
