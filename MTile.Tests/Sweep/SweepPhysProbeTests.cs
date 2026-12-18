using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepPhysRig;

namespace MTile.Tests.Sweep;

// Exploratory probes: print what the collision core does, assert nothing. Findings that
// come out of these get their own minimised, asserting repro in SweepPhysReproTests.
public class SweepPhysProbeTests
{
    private readonly ITestOutputHelper _o;
    public SweepPhysProbeTests(ITestOutputHelper o) => _o = o;

    [Fact]
    public void Probe_TunnelThroughOneTileWall()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        float[] speeds = { 100, 300, 600, 900, 1200, 1800, 2400, 3600, 6000, 9000, 12000, 20000, 50000, 100000 };
        foreach (var dirName in new[] { "right", "left", "down", "up", "diag" })
        {
            var sb = new StringBuilder($"{dirName}: ");
            foreach (var s in speeds)
            {
                bool tunnelled = false;
                for (int off = 0; off < 8 && !tunnelled; off++)
                {
                    float sub = off * 1.37f;
                    ChunkMap c = Empty();
                    PhysicsBody b;
                    Func<PhysicsBody, bool> past;
                    switch (dirName)
                    {
                        case "right":
                            for (int y = -20; y < 20; y++) SetSolid(c, 10, y);
                            b = PlayerBody(new Vector2(10 * T - 40 - sub, 0.3f), new Vector2(s, 0));
                            past = bb => bb.Position.X > 10 * T; break;
                        case "left":
                            for (int y = -20; y < 20; y++) SetSolid(c, -10, y);
                            b = PlayerBody(new Vector2(-9 * T + 40 + sub, 0.3f), new Vector2(-s, 0));
                            past = bb => bb.Position.X < -9 * T; break;
                        case "down":
                            for (int x = -20; x < 20; x++) SetSolid(c, x, 10);
                            b = PlayerBody(new Vector2(0.3f, 10 * T - 40 - sub), new Vector2(0, s));
                            past = bb => bb.Position.Y > 10 * T; break;
                        case "up":
                            for (int x = -20; x < 20; x++) SetSolid(c, x, -10);
                            b = PlayerBody(new Vector2(0.3f, -9 * T + 40 + sub), new Vector2(0, -s));
                            past = bb => bb.Position.Y < -9 * T; break;
                        default:
                            // diagonal into a 1-thick diagonal staircase wall (corner-touching tiles)
                            for (int k = -30; k < 30; k++) SetSolid(c, 10 + k, 10 - k);
                            b = PlayerBody(new Vector2(-20 - sub, -20), new Vector2(s, s) * 0.7071f);
                            past = bb => (bb.Position.X + bb.Position.Y) > 20 * T + 2 * T; break;
                    }
                    for (int f = 0; f < 20; f++)
                    {
                        Step(b, c, Vector2.Zero);
                        if (past(b)) { tunnelled = true; break; }
                    }
                }
                sb.Append($"{s}:{(tunnelled ? "TUNNEL" : "ok")} ");
            }
            _o.WriteLine(sb.ToString());
        }
    }

    [Fact]
    public void Probe_RandomOverlapAfterStep()
    {
        int bad = 0, total = 0;
        float worstDepth = 0; string worst = "";
        for (int seed = 0; seed < 200; seed++)
        {
            var rng = new Random(seed);
            var c = Empty();
            // random terrain around origin, density 35%
            for (int x = -12; x < 12; x++)
            for (int y = -12; y < 12; y++)
                if (rng.NextDouble() < 0.35) SetSolid(c, x, y);
            // find a free start position
            PhysicsBody b = null;
            for (int tries = 0; tries < 200; tries++)
            {
                var p = new Vector2((float)(rng.NextDouble() * 20 - 10) * T, (float)(rng.NextDouble() * 20 - 10) * T);
                if (MaxOverlap(PlayerCharacter.CreateBodyPolygon(), p, c) == 0f) { b = PlayerBody(p); break; }
            }
            if (b == null) continue;
            float sp = (float)(rng.NextDouble() * 1500);
            float ang = (float)(rng.NextDouble() * Math.PI * 2);
            b.Velocity = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * sp;
            for (int f = 0; f < 120; f++)
            {
                Step(b, c);
                total++;
                float d = MaxOverlap(b, c);
                if (d > 0.01f)
                {
                    bad++;
                    if (d > worstDepth) { worstDepth = d; worst = $"seed {seed} frame {f} depth {d:F3}\n" + Dump(c, b); }
                }
                if (float.IsNaN(b.Position.X)) { _o.WriteLine($"NaN seed {seed}"); break; }
            }
        }
        _o.WriteLine($"overlap frames {bad}/{total}, worst {worstDepth:F3}\n{worst}");
    }

    [Fact]
    public void Probe_RestingOnFloor10k()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        foreach (float xo in new[] { 0f, 0.25f, 5.5f, 5.04f, 10.999f, 11f })
        {
            var c = Empty();
            for (int x = -30; x < 30; x++) SetSolid(c, x, 0);
            var b = PlayerBody(new Vector2(xo, -ext.bottom - 3f));
            float minY = float.MaxValue, maxY = float.MinValue, minX = float.MaxValue, maxX = float.MinValue;
            for (int f = 0; f < 10000; f++)
            {
                Step(b, c);
                if (f < 60) continue;
                minY = MathF.Min(minY, b.Position.Y); maxY = MathF.Max(maxY, b.Position.Y);
                minX = MathF.Min(minX, b.Position.X); maxX = MathF.Max(maxX, b.Position.X);
            }
            _o.WriteLine($"xo={xo}: y∈[{minY:F4},{maxY:F4}] x∈[{minX:F4},{maxX:F4}] end v={Fmt(b.Velocity)} overlap={MaxOverlap(b, c):F4} floorTop=0 bottom={b.Position.Y + ext.bottom:F4} cons={b.Constraints.Count}");
        }
    }

    [Fact]
    public void Probe_SlideAlongFlatSurfaces()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        foreach (var surf in new[] { "floor", "ceiling", "wallR", "wallL" })
        foreach (float sp in new[] { 10f, 60f, 145f, 400f, 900f, 2000f })
        foreach (float sub in new[] { 0f, 0.3f, 3.7f })
        {
            var c = Empty();
            Vector2 g; PhysicsBody b;
            switch (surf)
            {
                case "floor":
                    for (int x = -400; x < 400; x++) SetSolid(c, x, 0);
                    g = new Vector2(0, 600);
                    b = PlayerBody(new Vector2(sub, -ext.bottom - 0.5f), new Vector2(sp, 0)); break;
                case "ceiling":
                    for (int x = -400; x < 400; x++) SetSolid(c, x, -1);
                    g = new Vector2(0, -600);
                    b = PlayerBody(new Vector2(sub, -ext.top + 0.5f), new Vector2(sp, 0)); break;
                case "wallR":
                    for (int y = -400; y < 400; y++) SetSolid(c, 1, y);
                    g = new Vector2(600, 0);
                    b = PlayerBody(new Vector2(T - ext.right - 0.5f, sub), new Vector2(0, sp)); break;
                default:
                    for (int y = -400; y < 400; y++) SetSolid(c, -1, y);
                    g = new Vector2(-600, 0);
                    b = PlayerBody(new Vector2(-ext.left + 0.5f, sub), new Vector2(0, -sp)); break;
            }
            b.FrictionScale = 0f;
            Vector2 start = b.Velocity;
            float minTan = float.MaxValue, maxTan = float.MinValue, maxNormDrift = 0;
            Vector2 p0 = Vector2.Zero; int firstBad = -1; string firstDump = "";
            for (int f = 0; f < 240; f++)
            {
                Step(b, c, g);
                if (f == 10) p0 = b.Position;
                if (f < 10) continue;
                float tan = surf.StartsWith("wall") ? b.Velocity.Y : b.Velocity.X;
                float nd = surf.StartsWith("wall") ? MathF.Abs(b.Position.X - p0.X) : MathF.Abs(b.Position.Y - p0.Y);
                minTan = MathF.Min(minTan, tan); maxTan = MathF.Max(maxTan, tan);
                maxNormDrift = MathF.Max(maxNormDrift, nd);
                if (firstBad < 0 && MathF.Abs(MathF.Abs(tan) - sp) > 0.01f) { firstBad = f; firstDump = Dump(c, b, 2); }
            }
            _o.WriteLine($"{surf} sp={sp} sub={sub}: tan∈[{minTan:F3},{maxTan:F3}] normDrift={maxNormDrift:F4} firstBad={firstBad}{(firstBad >= 0 ? "\n" + firstDump : "")}");
        }
    }
}

public class SweepPhysMirrorTraceProbe
{
    private readonly ITestOutputHelper _o;
    public SweepPhysMirrorTraceProbe(ITestOutputHelper o) => _o = o;

    [Theory]
    [InlineData(13)]
    public void Probe_MirrorTrace(int seed)
    {
        var rng = new Random(seed);
        const int w = 10;
        var g = new bool[2 * w, 2 * w];
        for (int x = 0; x < 2 * w; x++) for (int y = 0; y < 2 * w; y++) g[x, y] = rng.NextDouble() < 0.3;
        ChunkMap Build(bool m) { var c = Empty(); for (int x = 0; x < 2 * w; x++) for (int y = 0; y < 2 * w; y++) if (g[x, y]) { int gx = x - w; if (m) gx = -1 - gx; SetSolid(c, gx, y - w); } return c; }
        var c0 = Build(false);
        Vector2 p = default, v = default;
        for (int tries = 0; tries < 200; tries++)
        {
            var pp = new Vector2((float)(rng.NextDouble() * (2 * w - 4) - (w - 2)) * T, (float)(rng.NextDouble() * (2 * w - 4) - (w - 2)) * T);
            if (MaxOverlap(PlayerCharacter.CreateBodyPolygon(), pp, c0) == 0f)
            { float sp = (float)(rng.NextDouble() * 1200); float a = (float)(rng.NextDouble() * Math.PI * 2); p = pp; v = new Vector2(MathF.Cos(a), MathF.Sin(a)) * sp; break; }
        }
        var cA = Build(false); var cB = Build(true);
        var A = PlayerBody(p, v); var B = PlayerBody(new Vector2(-p.X, p.Y), new Vector2(-v.X, v.Y));
        for (int f = 0; f < 24; f++)
        {
            Step(A, cA); Step(B, cB);
            string ev(PhysicsBody b, float sx) => string.Join(" ", b.ContactEvents.ConvertAll(e => $"[n=({sx * e.Normal.X:F3},{e.Normal.Y:F3}) {e.Outcome}]"));
            _o.WriteLine($"f{f}: A p={Fmt(A.Position)} v={Fmt(A.Velocity)} {ev(A, 1)} | B' p=({-B.Position.X:F3},{B.Position.Y:F3}) v=({-B.Velocity.X:F3},{B.Velocity.Y:F3}) {ev(B, -1)}");
            string cons(PhysicsBody b, float sx) => string.Join(" ", b.Constraints.ConvertAll(k => k is SurfaceContact sc ? $"<n=({sx * sc.Normal.X:F4},{sc.Normal.Y:F4}) at ({sx * sc.Position.X:F4},{sc.Position.Y:F4}) md={sc.MinDistance} fr={sc.Friction}>" : k.GetType().Name));
            if (f >= 19) _o.WriteLine($"     consA {cons(A, 1)}\n     consB' {cons(B, -1)}");
            if (f == 20)
            {
                foreach (var (name, body, c, sx) in new[] { ("A", A, cA, 1f), ("B", B, cB, -1f) })
                {
                    var n = new Vector2(0.6896f * sx, -0.7242f);
                    var bounds = body.Polygon.GetBounds(body.Position);
                    var strip = new BoundingBox(bounds.Left, bounds.Bottom, bounds.Right, bounds.Bottom + 2f);
                    _o.WriteLine($"  {name} bounds L={bounds.Left:F6} R={bounds.Right:F6} B={bounds.Bottom:F6}");
                    foreach (var sh in WorldQuery.SolidShapesInRect(c, strip))
                    {
                        bool hit = Collision.Check(body.Polygon, body.Position - n * 2f, 0f, sh.Polygon, sh.Position, 0f).Intersects;
                        _o.WriteLine($"    {name} strip shape tile ({sh.Gtx},{sh.Gty}) L={sh.WorldLeft} R={sh.WorldRight} T={sh.WorldTop} nudgedOverlap={hit}");
                    }
                    for (int i = 0; i < body.Polygon.VertexCount; i++) { var vv = body.Polygon.LocalVertex(i); _o.WriteLine($"    v{i} ({vv.X:R},{vv.Y:R})"); }
                }
            }
        }
        _o.WriteLine(Dump(cA, A, 4));
    }
}

public class SweepPhysShaftProbe
{
    private readonly ITestOutputHelper _o;
    public SweepPhysShaftProbe(ITestOutputHelper o) => _o = o;

    // A 1-tile shaft whose walls start at different heights; the body falls in drifting
    // toward the taller wall and catches the lower lip's corner on its bevel.
    public static ChunkMap Shaft(bool mirror)
    {
        var c = Empty();
        for (int y = 7; y < 30; y++) SetSolid(c, mirror ? 2 : -3, y);
        for (int y = 6; y < 30; y++) SetSolid(c, mirror ? 0 : -1, y);
        for (int x = -6; x < 6; x++) SetSolid(c, x, 30);
        return c;
    }

    [Fact]
    public void Probe_ShaftStallTable()
    {
        int stA = 0, stB = 0, asym = 0, n = 0;
        var sb = new StringBuilder();
        for (int xi = 0; xi < 40; xi++)
        for (int vi = 0; vi < 8; vi++)
        {
            float x0 = -22f + xi * 0.25f;   // body centre x
            float vx = 2f + vi * 4f;
            var A = PlayerBody(new Vector2(x0, 40f), new Vector2(vx, 0));
            var B = PlayerBody(new Vector2(-x0, 40f), new Vector2(-vx, 0));
            var cA = Shaft(false); var cB = Shaft(true);
            int stallA = -1, stallB = -1;
            for (int f = 0; f < 300; f++)
            {
                Step(A, cA); Step(B, cB);
                if (stallA < 0 && f > 5 && A.Velocity.Y == 0f && A.Position.Y < 30 * T - 20) stallA = f;
                if (stallB < 0 && f > 5 && B.Velocity.Y == 0f && B.Position.Y < 30 * T - 20) stallB = f;
            }
            n++;
            bool hungA = A.Position.Y < 30 * T - 20, hungB = B.Position.Y < 30 * T - 20;
            if (hungA) stA++; if (hungB) stB++;
            if (hungA != hungB || MathF.Abs(A.Position.X + B.Position.X) > 0.05f || MathF.Abs(A.Position.Y - B.Position.Y) > 0.05f) asym++;
            if (hungA || hungB) sb.AppendLine($"x0={x0} vx={vx}: A end {Fmt(A.Position)} hung={hungA}  B' end ({-B.Position.X:F3},{B.Position.Y:F3}) hung={hungB}");
        }
        _o.WriteLine($"n={n} hungA={stA} hungB={stB} asym={asym}\n{sb}");
    }
}
