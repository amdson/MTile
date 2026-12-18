using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepPhysRig;

namespace MTile.Tests.Sweep;

// Line of attack 2: the push-out map. A body embedded at a grid of offsets in a set of
// solid shapes; one step and then 600 steps (no input, gravity on). For each sample:
// where it ends, whether it still overlaps, how far it moved compared with the nearest
// free position, and whether the mirrored placement gives the mirrored answer.
public class SweepPhysPushOutTests
{
    private readonly ITestOutputHelper _o;
    public SweepPhysPushOutTests(ITestOutputHelper o) => _o = o;

    // name, ascii (top-left at tile (0,0)); the map is symmetric about x = W/2·T so the
    // mirror of a sample is x ↦ W·T − x.
    public static readonly (string name, string[] rows)[] Shapes =
    {
        ("single tile", new[] {
            "..........",
            "..........",
            "..........",
            "....XX....",   // a 2-wide block keeps the map symmetric about its centre
            "..........",
            "..........",
            "XXXXXXXXXX" }),
        ("floor slab 3 deep", new[] {
            "..........",
            "..........",
            "..........",
            "XXXXXXXXXX",
            "XXXXXXXXXX",
            "XXXXXXXXXX",
            "XXXXXXXXXX" }),
        ("1-thick wall pair", new[] {
            "..........",
            "...X..X...",
            "...X..X...",
            "...X..X...",
            "...X..X...",
            "...X..X...",
            "XXXXXXXXXX" }),
        ("inside corners", new[] {
            "XXXXXXXXXX",
            "XX......XX",
            "XX......XX",
            "XX......XX",
            "XX......XX",
            "XXXXXXXXXX",
            "XXXXXXXXXX" }),
        ("1-wide shaft", new[] {
            "..........",
            "....XX....",
            "XXXX..XXXX",
            "XXXX..XXXX",
            "XXXX..XXXX",
            "XXXX..XXXX",
            "XXXXXXXXXX" }),
    };

    private static ChunkMap Build(string[] rows)
    {
        var c = Empty();
        for (int y = 0; y < rows.Length; y++)
        for (int x = 0; x < rows[y].Length; x++)
            if (rows[y][x] == 'X') SetSolid(c, x, y);
        // a wide floor far below so a body that drops out the bottom lands
        for (int x = -10; x < 20; x++) SetSolid(c, x, rows.Length + 30);
        return c;
    }

    private static float NearestFree(ChunkMap c, Vector2 p, Polygon poly, float maxR = 30f, float step = 0.5f)
        => NearestFree(c, p, poly, out _, maxR, step);

    private static float NearestFree(ChunkMap c, Vector2 p, Polygon poly, out Vector2 dir, float maxR = 30f, float step = 0.5f)
    {
        dir = Vector2.Zero;
        if (MaxOverlap(poly, p, c) == 0f) return 0f;
        float best = float.MaxValue;
        int n = (int)(maxR / step);
        for (int i = -n; i <= n; i++)
        for (int j = -n; j <= n; j++)
        {
            float d2 = (i * i + j * j) * step * step;
            if (d2 >= best * best) continue;
            var q = p + new Vector2(i * step, j * step);
            if (MaxOverlap(poly, q, c) == 0f) { best = MathF.Sqrt(d2); dir = new Vector2(i, j); }
        }
        return best;
    }

    [Fact]
    public void SweepPhys_PushOutMap()
    {
        var poly = PlayerCharacter.CreateBodyPolygon();
        var report = new StringBuilder();
        int totalSamples = 0, totalStillIn1 = 0, totalStillIn600 = 0, totalOver = 0, totalAsym = 0, totalWander = 0;
        foreach (var (name, rows) in Shapes)
        {
            int W = rows[0].Length;
            int wrongWay = 0; string firstWrong = "";
            int samples = 0, stillIn1 = 0, stillIn600 = 0, overshoot = 0, asym = 0, wander = 0, nofree = 0;
            float worstOver = 0; string worstOverS = "", firstStuck = "", firstAsym = "";
            var hist = new SortedDictionary<int, int>();
            for (float y = 0.5f * T + 0.29f; y < (rows.Length - 0.5f) * T; y += 2.61f)
            for (float x = 1f * T + 0.37f; x < W * T / 2f - 0.1f; x += 2.61f)
            {
                var p = new Vector2(x, y);
                if (MaxOverlap(poly, p, Build(rows)) == 0f) continue;
                samples++;
                var cA = Build(rows); var cB = Build(rows);
                float nf = NearestFree(cA, p, poly, out var nfDir);
                if (nf == float.MaxValue) nofree++;
                var A = PlayerBody(p); var B = PlayerBody(new Vector2(W * T - p.X, p.Y));
                Step(A, cA); Step(B, cB);
                float moved = (A.Position - p).Length();
                bool in1 = MaxOverlap(A, cA) > 0.01f;
                if (in1) stillIn1++;
                if (!in1 && nf != float.MaxValue && moved > nf + Epsilon2)
                {
                    overshoot++;
                    if (moved - nf > worstOver) { worstOver = moved - nf; worstOverS = $"{Fmt(p)} moved {moved:F2} to {Fmt(A.Position)}, nearest free {nf:F2}"; }
                }
                bool asym1 = MathF.Abs(A.Position.X + B.Position.X - W * T) > 0.05f || MathF.Abs(A.Position.Y - B.Position.Y) > 0.05f;
                for (int f = 1; f < 600; f++) { Step(A, cA); Step(B, cB); }
                bool in600 = MaxOverlap(A, cA) > 0.01f;
                if (in600)
                {
                    stillIn600++;
                    if (firstStuck == "") firstStuck = $"{Fmt(p)} → {Fmt(A.Position)} depth {MaxOverlap(A, cA):F2} v={Fmt(A.Velocity)}\n{Dump(cA, A, 3)}";
                }
                float travelled = (A.Position - p).Length();
                if (nf != float.MaxValue && nf > 0 && !in600 && Vector2.Dot(A.Position - p, nfDir) < 0 && travelled > nf + T)
                {
                    wrongWay++;
                    if (firstWrong == "") firstWrong = $"{Fmt(p)}: nearest free {nf:F2}px along {Fmt(Vector2.Normalize(nfDir))}, ended {Fmt(A.Position)} ({travelled:F1}px the other way)";
                }
                int bucket = (int)(travelled / 5f) * 5;
                hist[bucket] = hist.TryGetValue(bucket, out var hv) ? hv + 1 : 1;
                if (in600 && travelled > 2 * T) wander++;
                if (asym1 || MathF.Abs(A.Position.X + B.Position.X - W * T) > 0.05f || MathF.Abs(A.Position.Y - B.Position.Y) > 0.05f)
                {
                    asym++;
                    if (firstAsym == "") firstAsym = $"{Fmt(p)}: A→{Fmt(A.Position)} mirrored B→({W * T - B.Position.X:F3},{B.Position.Y:F3})";
                }
            }
            totalSamples += samples; totalStillIn1 += stillIn1; totalStillIn600 += stillIn600; totalOver += overshoot; totalAsym += asym; totalWander += wander;
            report.AppendLine($"== {name}: samples {samples}; overlapping after 1 step {stillIn1}; after 600 steps {stillIn600} (of which moved >2 tiles while still buried: {wander}); " +
                              $"ejected further than nearest free + {Epsilon2}px: {overshoot} (worst +{worstOver:F2}: {worstOverS}); mirror-asymmetric outcomes {asym}; no free spot within 30px {nofree}");
            report.AppendLine("   travel after 600 steps (5px buckets): " + string.Join(" ", ForEach(hist)));
            report.AppendLine($"   freed on the far side from the nearest free spot (travel > nearest + 1 tile): {wrongWay}" + (firstWrong != "" ? "; e.g. " + firstWrong : ""));
            if (firstStuck != "") report.AppendLine("   first still-buried: " + firstStuck);
            if (firstAsym != "") report.AppendLine("   first asym: " + firstAsym);
            foreach (var r in rows) report.AppendLine("     " + r);
        }
        _o.WriteLine($"TOTAL samples {totalSamples}, overlapping after 1 step {totalStillIn1}, after 600 {totalStillIn600}, overshoot {totalOver}, asym {totalAsym}, wander-buried {totalWander}");
        _o.WriteLine(report.ToString());
    }

    private const float Epsilon2 = 1.0f; // solver backs off Epsilon (0.5) per push; allow 2x

    private static IEnumerable<string> ForEach(SortedDictionary<int, int> h)
    {
        foreach (var kv in h) yield return $"{kv.Key}:{kv.Value}";
    }
}

public class SweepPhysPlaceOnBodyProbe
{
    private readonly ITestOutputHelper _o;
    public SweepPhysPlaceOnBodyProbe(ITestOutputHelper o) => _o = o;

    // A committed tile appears overlapping a body resting on a flat floor (the instant
    // commit stands in for a build that lands on someone). Where does the body go?
    [Fact]
    public void Probe_TileCommittedOntoRestingBody()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        var sb = new StringBuilder();
        foreach (float bx in new[] { 5.5f, 2.0f, 9.3f })
        for (int dy = -2; dy <= 0; dy++)
        for (int dx = -1; dx <= 1; dx++)
        {
            var c = Empty();
            for (int x = -20; x < 20; x++) SetSolid(c, x, 0);
            var b = PlayerBody(new Vector2(bx, -ext.bottom - 0.5f));
            for (int f = 0; f < 10; f++) Step(b, c);
            var p0 = b.Position;
            int gtx = (int)MathF.Floor(b.Position.X / T) + dx, gty = -1 + dy;
            SetSolid(c, gtx, gty);
            float d0 = MaxOverlap(b, c);
            if (d0 == 0f) continue;
            for (int f = 0; f < 60; f++) Step(b, c);
            float d1 = MaxOverlap(b, c);
            sb.AppendLine($"body x {bx} tile ({gtx},{gty}) initial depth {d0:F2}: → {Fmt(b.Position)} moved {Fmt(b.Position - p0)} final depth {d1:F2}{(d1 > 0.01f ? "  STILL BURIED\n" + Dump(c, b, 3) : "")}");
        }
        _o.WriteLine(sb.ToString());
    }
}
