using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepPhysRig;

namespace MTile.Tests.Sweep;

// Line of attack 3: crush (the second HP channel) against the thresholds the code
// declares, in a real Simulation. Prints, per scenario, the largest relative normal
// approach speed physics reported (ContactEvent.VnBefore), the body's LastCrushImpulse,
// and the HP the player lost.
public class SweepPhysCrushProbeTests
{
    private readonly ITestOutputHelper _o;
    public SweepPhysCrushProbeTests(ITestOutputHelper o) => _o = o;

    public static float CrushThreshold => (float)typeof(PlayerCharacter)
        .GetField("CrushImpulseThreshold", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

    public static ChunkMap Room(bool hardened)
    {
        // floor at row 40, a wall at column 30, ceiling at row 0, wide.
        var c = Empty();
        for (int x = -30; x < 31; x++) { Put(c, x, 40, hardened); Put(c, x, 41, hardened); Put(c, x, 0, hardened); }
        for (int y = 0; y < 41; y++) { Put(c, 30, y, hardened); Put(c, 31, y, hardened); Put(c, -30, y, hardened); }
        return c;
    }

    private static void Put(ChunkMap c, int x, int y, bool hardened)
    {
        SetSolid(c, x, y);
        if (hardened) c.EditorSetCell(x, y, TileState.Solid, TileType.Hardened);
    }

    public record Outcome(float MaxApproach, float MaxCrush, float HpLost, int Damaged, string Trace, float MaxSpeed = 0);

    public static Outcome Run(ChunkMap c, Vector2 spawn, Vector2 v0, int frames = 240, bool trace = false)
    {
        var sim = new Simulation(c, spawn);
        var p = sim.Player;
        float hp0 = p.Health;
        p.Body.Velocity = v0;
        float maxAp = 0, maxCrush = 0, maxSp = 0; var sb = new StringBuilder();
        for (int f = 0; f < frames; f++)
        {
            var vb = p.Body.Velocity; maxSp = MathF.Max(maxSp, vb.Length());
            sim.Step(new PlayerInput { MouseWorldPosition = p.Body.Position + new Vector2(40, 0) });
            foreach (var e in p.Body.ContactEvents) maxAp = MathF.Max(maxAp, -e.VnBefore);
            maxCrush = MathF.Max(maxCrush, p.Body.LastCrushImpulse);
            if (trace && (p.Body.ContactEvents.Count > 0 || p.Body.LastCrushImpulse > 0 || (p.Body.Velocity - vb).Length() > 25f))
                sb.AppendLine($"   f{f} pos={Fmt(p.Body.Position)} v {Fmt(vb)}→{Fmt(p.Body.Velocity)} crush={p.Body.LastCrushImpulse:F1} hp={p.Health:F3} st={p.CurrentStateName} ev=[{string.Join(" ", p.Body.ContactEvents.ConvertAll(e => $"n{Fmt(e.Normal)} vn={e.VnBefore:F1} {e.Outcome}"))}]");
        }
        return new Outcome(maxAp, maxCrush, p.Combat.DamageTaken, p.Combat.DamageTaken > 0 ? 1 : 0, sb.ToString(), maxSp);
    }

    [Fact]
    public void Probe_FallHeights_And_WallSlams()
    {
        float thr = CrushThreshold;
        _o.WriteLine($"CrushImpulseThreshold (read via reflection) = {thr}");
        foreach (bool hard in new[] { true, false })
        {
            _o.WriteLine(hard ? "== Hardened room" : "== Stone room (default type)");
            foreach (float h in new[] { 30f, 100f, 200f, 300f, 360f, 400f })
            {
                var o = Run(Room(hard), new Vector2(0, 40 * T - h), Vector2.Zero);
                _o.WriteLine($"  fall {h}px: max approach {o.MaxApproach:F1}, max crush {o.MaxCrush:F1}, HP lost {o.HpLost:F3}");
            }
            foreach (float s in new[] { 0f, -200f, -400f, -600f, -900f })
            {
                // vertical launch into the ceiling (Y-down: negative = up)
                var o = Run(Room(hard), new Vector2(0, 5 * T), new Vector2(0, s));
                _o.WriteLine($"  up into ceiling at {-s}: max approach {o.MaxApproach:F1}, max crush {o.MaxCrush:F1}, HP lost {o.HpLost:F3}");
            }
            foreach (float s in new[] { 300f, 450f, 600f, 900f, 1200f })
            foreach (float ang in new[] { 0f, 30f, 60f })
            {
                float r = ang * MathF.PI / 180f;
                var v = new Vector2(MathF.Cos(r), -MathF.Sin(r)) * s;
                var o = Run(Room(hard), new Vector2(30 * T - 60, 30 * T), v, trace: s == 600f && ang == 0f);
                _o.WriteLine($"  into wall at {s} angle {ang}: max approach {o.MaxApproach:F1}, max crush {o.MaxCrush:F1}, HP lost {o.HpLost:F3}");
                if (o.Trace.Length > 0) _o.WriteLine(o.Trace);
            }
        }
    }
}

public class SweepPhysCrushProbe2
{
    private readonly ITestOutputHelper _o;
    public SweepPhysCrushProbe2(ITestOutputHelper o) => _o = o;

    [Fact]
    public void Probe_Trace_Wall600At30()
    {
        var o = SweepPhysCrushProbeTests.Run(SweepPhysCrushProbeTests.Room(true), new Vector2(30 * T - 60, 30 * T),
            new Vector2(MathF.Cos(MathF.PI / 6), -MathF.Sin(MathF.PI / 6)) * 600f, 120, trace: true);
        _o.WriteLine($"approach {o.MaxApproach:F1} crush {o.MaxCrush:F1} hp lost {o.HpLost:F3}\n{o.Trace}");
    }

    [Fact]
    public void Probe_FallHeightCurve()
    {
        var sb = new StringBuilder();
        for (float h = 150; h <= 420; h += 10)
        {
            var o = SweepPhysCrushProbeTests.Run(SweepPhysCrushProbeTests.Room(true), new Vector2(0, 40 * T - h), Vector2.Zero, 200, trace: h == 390 || h == 400 || h == 250 || h == 240);
            sb.AppendLine($"h={h}: max speed before contact {o.MaxSpeed:F1} crush {o.MaxCrush:F1} damageTaken {o.HpLost:F3}");
            if (o.Trace.Length > 0) sb.Append(o.Trace);
        }
        _o.WriteLine(sb.ToString());
    }
}

public class SweepPhysSpawnSeamProbe
{
    private readonly ITestOutputHelper _o;
    public SweepPhysSpawnSeamProbe(ITestOutputHelper o) => _o = o;

    [Fact]
    public void Probe_SpawnOnSeam_LateralNudge()
    {
        var sb = new StringBuilder();
        foreach (float sx in new[] { 0f, 6 * T, -10 * T, 0.5f * T })
        for (float h = 14f; h <= 60f; h += 2f)
        {
            var sim = new Simulation(SweepPhysCrushProbeTests.Room(true), new Vector2(sx, 40 * T - h));
            for (int f = 0; f < 120; f++) sim.Step(new PlayerInput { MouseWorldPosition = sim.Player.Body.Position + new Vector2(40, 0) });
            float dx = sim.Player.Body.Position.X - sx;
            if (MathF.Abs(dx) > 1e-3f) sb.AppendLine($"spawn x={sx} h={h}: ended x offset {dx:F3} state {sim.Player.CurrentStateName}");
        }
        _o.WriteLine(sb.Length == 0 ? "no nudges" : sb.ToString());
    }
}
