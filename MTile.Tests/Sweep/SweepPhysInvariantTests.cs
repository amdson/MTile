using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepPhysRig;

namespace MTile.Tests.Sweep;

// Universal invariants of the collision core (AGENT_BRIEF "what counts as a bug" (a)):
// mirror symmetry, translation invariance by whole tiles, order independence of bodies
// that do not interact, no energy gain at contacts, no residual overlap.
public class SweepPhysInvariantTests
{
    private readonly ITestOutputHelper _o;
    public SweepPhysInvariantTests(ITestOutputHelper o) => _o = o;

    // Random terrain in tile window [-W, W) x [-W, W), returned as a solid predicate.
    private static bool[,] RandomGrid(Random rng, int w, double density)
    {
        var g = new bool[2 * w, 2 * w];
        for (int x = 0; x < 2 * w; x++)
        for (int y = 0; y < 2 * w; y++)
            g[x, y] = rng.NextDouble() < density;
        return g;
    }

    private static ChunkMap Build(bool[,] g, int w, int dx, int dy, bool mirror)
    {
        var c = Empty();
        for (int x = 0; x < 2 * w; x++)
        for (int y = 0; y < 2 * w; y++)
        {
            if (!g[x, y]) continue;
            int gx = x - w, gy = y - w;
            if (mirror) gx = -1 - gx;
            SetSolid(c, gx + dx, gy + dy);
        }
        return c;
    }

    private static (Vector2 pos, Vector2 vel)? RandomStart(Random rng, bool[,] g, int w)
    {
        var c = Build(g, w, 0, 0, false);
        for (int tries = 0; tries < 200; tries++)
        {
            var p = new Vector2((float)(rng.NextDouble() * (2 * w - 4) - (w - 2)) * T,
                                (float)(rng.NextDouble() * (2 * w - 4) - (w - 2)) * T);
            if (MaxOverlap(PlayerCharacter.CreateBodyPolygon(), p, c) == 0f)
            {
                float sp = (float)(rng.NextDouble() * 1200);
                float a = (float)(rng.NextDouble() * Math.PI * 2);
                return (p, new Vector2(MathF.Cos(a), MathF.Sin(a)) * sp);
            }
        }
        return null;
    }

    // Mirrored terrain + mirrored start ⇒ mirrored trajectory. Mirror axis x = 0 is a tile
    // boundary, so tile gx ↦ −1−gx exactly and the body polygon is left/right symmetric.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SweepPhys_MirrorSymmetry_RandomTerrain(bool impact)
    {
        int fails = 0; string first = null; int runs = 0;
        float worst = 0f;
        for (int seed = 0; seed < 150; seed++)
        {
            var rng = new Random(seed);
            const int w = 10;
            var g = RandomGrid(rng, w, 0.3);
            var st = RandomStart(rng, g, w);
            if (st == null) continue;
            runs++;
            var (p, v) = st.Value;
            var cA = Build(g, w, 0, 0, false);
            var cB = Build(g, w, 0, 0, true);
            var a = PlayerBody(p, v, impact);
            var b = PlayerBody(new Vector2(-p.X, p.Y), new Vector2(-v.X, v.Y), impact);
            for (int f = 0; f < 180; f++)
            {
                Step(a, cA); Step(b, cB);
                float err = MathF.Max(MathF.Abs(a.Position.X + b.Position.X), MathF.Abs(a.Position.Y - b.Position.Y));
                worst = MathF.Max(worst, err);
                if (err > 0.05f)
                {
                    fails++;
                    first ??= $"seed {seed} frame {f}: A={Fmt(a.Position)} v={Fmt(a.Velocity)}  mirrored B={Fmt(new Vector2(-b.Position.X, b.Position.Y))} v={Fmt(new Vector2(-b.Velocity.X, b.Velocity.Y))} start p={Fmt(p)} v={Fmt(v)}\nA:\n{Dump(cA, a, 3)}B (mirrored world):\n{Dump(cB, b, 3)}";
                    break;
                }
            }
        }
        _o.WriteLine($"runs {runs}, asymmetric runs {fails}, worst err {worst:F4}");
        if (first != null) _o.WriteLine(first);
        Assert.True(fails == 0, $"{fails}/{runs} runs broke mirror symmetry by > 0.05 px. First: {first}");
    }

    // Whole-tile translation (across chunk seams and into negative coordinates) changes
    // nothing but the offset.
    [Theory]
    [InlineData(16, 0)]
    [InlineData(-37, -53)]
    [InlineData(5, 16)]
    public void SweepPhys_TranslationInvariance_RandomTerrain(int dx, int dy)
    {
        int fails = 0, runs = 0; string first = null; float worst = 0f;
        var off = new Vector2(dx * T, dy * T);
        for (int seed = 0; seed < 150; seed++)
        {
            var rng = new Random(1000 + seed);
            const int w = 10;
            var g = RandomGrid(rng, w, 0.3);
            var st = RandomStart(rng, g, w);
            if (st == null) continue;
            runs++;
            var (p, v) = st.Value;
            var cA = Build(g, w, 0, 0, false);
            var cB = Build(g, w, dx, dy, false);
            var a = PlayerBody(p, v);
            var b = PlayerBody(p + off, v);
            for (int f = 0; f < 180; f++)
            {
                Step(a, cA); Step(b, cB);
                float err = (a.Position - (b.Position - off)).Length();
                worst = MathF.Max(worst, err);
                if (err > 0.05f)
                {
                    fails++;
                    first ??= $"seed {1000 + seed} frame {f}: A={Fmt(a.Position)} B-off={Fmt(b.Position - off)} vA={Fmt(a.Velocity)} vB={Fmt(b.Velocity)}\n{Dump(cA, a, 3)}";
                    break;
                }
            }
        }
        _o.WriteLine($"runs {runs}, fails {fails}, worst {worst:F4}");
        Assert.True(fails == 0, $"{fails}/{runs} runs not translation invariant. First: {first}");
    }

    // Two bodies far apart in one StepSwept call give the same result in either order.
    [Fact]
    public void SweepPhys_OrderIndependence_NonInteractingBodies()
    {
        int fails = 0;
        for (int seed = 0; seed < 60; seed++)
        {
            var rng = new Random(2000 + seed);
            const int w = 10;
            var g = RandomGrid(rng, w, 0.3);
            var s1 = RandomStart(rng, g, w); var s2 = RandomStart(rng, g, w);
            if (s1 == null || s2 == null) continue;
            // second body lives in a translated copy 100 tiles away in the same map
            var c1 = Build(g, w, 0, 0, false);
            var c2 = Build(g, w, 0, 0, false);
            foreach (var ch in Build(g, w, 100, 0, false)) { c1[ch.ChunkPos] = ch; }
            foreach (var ch in Build(g, w, 100, 0, false)) { c2[ch.ChunkPos] = ch; }
            var off = new Vector2(100 * T, 0);
            var a1 = PlayerBody(s1.Value.pos, s1.Value.vel, true); var b1 = PlayerBody(s2.Value.pos + off, s2.Value.vel, true);
            var a2 = PlayerBody(s1.Value.pos, s1.Value.vel, true); var b2 = PlayerBody(s2.Value.pos + off, s2.Value.vel, true);
            for (int f = 0; f < 120; f++)
            {
                Step(new List<PhysicsBody> { a1, b1 }, c1);
                Step(new List<PhysicsBody> { b2, a2 }, c2);
                if (a1.Position != a2.Position || b1.Position != b2.Position) { fails++; _o.WriteLine($"seed {2000 + seed} frame {f}"); break; }
            }
        }
        Assert.Equal(0, fails);
    }

    // No contact may add kinetic energy. Restitution ≤ 1 and the solver only removes
    // inbound normal velocity, so |v| after a step ≤ |v| before + |g|·dt (+ float slack).
    // Run with and without the player Impact profile (bounce).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SweepPhys_NoEnergyGainAtContacts(bool impact)
    {
        int fails = 0, runs = 0; string first = null; float worstGain = 0;
        for (int seed = 0; seed < 200; seed++)
        {
            var rng = new Random(3000 + seed);
            const int w = 10;
            var g = RandomGrid(rng, w, 0.3);
            var st = RandomStart(rng, g, w);
            if (st == null) continue;
            runs++;
            var c = Build(g, w, 0, 0, false);
            var b = PlayerBody(st.Value.pos, st.Value.vel, impact);
            for (int f = 0; f < 180; f++)
            {
                float before = b.Velocity.Length();
                var vb = b.Velocity; var pb = b.Position;
                Step(b, c);
                float after = b.Velocity.Length();
                float gain = after - (before + Gravity.Length() * Dt);
                if (gain > worstGain) worstGain = gain;
                if (gain > 0.01f)
                {
                    fails++;
                    first ??= $"seed {3000 + seed} frame {f}: |v| {before:F3} -> {after:F3} (allowed {before + Gravity.Length() * Dt:F3}); v {Fmt(vb)} -> {Fmt(b.Velocity)}; pos {Fmt(pb)} -> {Fmt(b.Position)}; events: {string.Join("; ", b.ContactEvents.ConvertAll(e => $"n={Fmt(e.Normal)} vn={e.VnBefore:F2} {e.Outcome} e={e.Restitution}"))}\n{Dump(c, b, 3)}";
                    break;
                }
            }
        }
        _o.WriteLine($"runs {runs}, fails {fails}, worst gain {worstGain:F4}");
        if (first != null) _o.WriteLine(first);
        Assert.True(fails == 0, $"{fails}/{runs} runs gained kinetic energy at a contact. First: {first}");
    }

    // After every step of random flight through random terrain the body overlaps no solid
    // tile by more than 0.01 px (the solver backs off Epsilon = 0.5 px from every contact,
    // so legitimate resting overlap is zero).
    [Theory]
    [InlineData(false, 1500f)]
    [InlineData(true, 1500f)]
    [InlineData(false, 12000f)]
    public void SweepPhys_NoResidualOverlap_RandomFlight(bool impact, float maxSpeed)
    {
        int bad = 0, runs = 0; string first = null;
        for (int seed = 0; seed < 200; seed++)
        {
            var rng = new Random(4000 + seed);
            const int w = 10;
            var g = RandomGrid(rng, w, 0.35);
            var st = RandomStart(rng, g, w);
            if (st == null) continue;
            runs++;
            var c = Build(g, w, 0, 0, false);
            var v = st.Value.vel / 1200f * maxSpeed;
            var b = PlayerBody(st.Value.pos, v, impact);
            for (int f = 0; f < 120; f++)
            {
                var pb = b.Position; var vb = b.Velocity;
                Step(b, c);
                float d = MaxOverlap(b, c);
                if (d > 0.01f)
                {
                    bad++;
                    first ??= $"seed {4000 + seed} frame {f}: depth {d:F3}; {Fmt(pb)} v{Fmt(vb)} -> {Fmt(b.Position)} v{Fmt(b.Velocity)}\n{Dump(c, b, 3)}";
                    break;
                }
            }
        }
        _o.WriteLine($"runs {runs}, bad {bad}");
        if (first != null) _o.WriteLine(first);
        Assert.True(bad == 0, $"{bad}/{runs} runs ended a step overlapping solid tiles. First: {first}");
    }
}
