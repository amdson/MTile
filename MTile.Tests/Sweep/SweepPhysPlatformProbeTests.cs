using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepPhysRig;

namespace MTile.Tests.Sweep;

// Line of attack 3: bodies and MovingRectangle platforms (bare physics).
public class SweepPhysPlatformProbeTests
{
    private readonly ITestOutputHelper _o;
    public SweepPhysPlatformProbeTests(ITestOutputHelper o) => _o = o;

    // Platform carries a resting body up into a tile ceiling and keeps going.
    [Theory]
    [InlineData(30f)]
    [InlineData(120f)]
    [InlineData(400f)]
    public void Probe_PlatformSqueezesBodyIntoCeiling(float speed)
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        var c = Empty();
        for (int x = -10; x < 10; x++) SetSolid(c, x, -10);   // ceiling, bottom face at y = -99
        var plat = new MovingRectangle(new Vector2(0, 40), 66, 11);
        c.Providers.Add(plat);
        var b = PlayerBody(new Vector2(0.37f, plat.Top - ext.bottom - 0.5f));
        for (int f = 0; f < 20; f++) { plat.SetPosition(plat.Position, Dt); Step(b, c); }
        var sb = new StringBuilder();
        float maxCrush = 0; int firstOverlap = -1;
        for (int f = 0; f < 400; f++)
        {
            plat.SetPosition(plat.Position + new Vector2(0, -speed * Dt), Dt);
            Step(b, c);
            maxCrush = MathF.Max(maxCrush, b.LastCrushImpulse);
            float d = MaxOverlap(b, c);
            float gap = plat.Top - (-99f);
            if (firstOverlap < 0 && d > 0.01f) firstOverlap = f;
            if (f % 10 == 0 || (d > 0.01f && f < firstOverlap + 5))
                sb.AppendLine($"  f{f} gap {gap:F1} body {Fmt(b.Position)} v {Fmt(b.Velocity)} overlap {d:F2} crush {b.LastCrushImpulse:F1} sproutCrush {b.SproutCrushCount}");
            if (plat.Top < -200) break;
        }
        _o.WriteLine($"speed {speed}: body height {ext.bottom - ext.top:F1}; first overlap frame {firstOverlap}; max crush {maxCrush:F1}; end body {Fmt(b.Position)} (ceiling bottom -99, platform top {plat.Top:F1})\n{sb}");
    }

    // A body resting on a platform that oscillates vertically (reversal at the top).
    [Fact]
    public void Probe_PlatformReversal_BodyStaysOn()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        var c = Empty();
        var plat = new MovingRectangle(new Vector2(0, 40), 66, 11);
        c.Providers.Add(plat);
        var b = PlayerBody(new Vector2(0.37f, plat.Top - ext.bottom - 0.5f));
        float t = 0, maxGap = 0, minGap = float.MaxValue;
        for (int f = 0; f < 600; f++)
        {
            t += Dt;
            plat.SetPosition(new Vector2(0, 40 + 60 * MathF.Sin(t * 3f)), Dt);
            Step(b, c);
            float gap = plat.Top - (b.Position.Y + ext.bottom);
            if (f > 30) { maxGap = MathF.Max(maxGap, gap); minGap = MathF.Min(minGap, gap); }
        }
        _o.WriteLine($"gap between body bottom and platform top over 10 s: [{minGap:F3}, {maxGap:F3}] (accel peak {60 * 9:F0} px/s² vs g 600)");
    }

    // Platform drives a resting body sideways into a tile wall.
    [Fact]
    public void Probe_PlatformDrivesBodyIntoWall()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        var c = Empty();
        for (int y = -20; y < 20; y++) SetSolid(c, 10, y);   // wall left face x = 110
        var plat = new MovingRectangle(new Vector2(0, 40), 66, 11);
        c.Providers.Add(plat);
        var b = PlayerBody(new Vector2(0.37f, plat.Top - ext.bottom - 0.5f));
        for (int f = 0; f < 20; f++) { plat.SetPosition(plat.Position, Dt); Step(b, c); }
        var sb = new StringBuilder();
        for (int f = 0; f < 300; f++)
        {
            plat.SetPosition(plat.Position + new Vector2(80 * Dt, 0), Dt);
            Step(b, c);
            if (f % 15 == 0) sb.AppendLine($"  f{f} plat x {plat.Position.X:F1} body {Fmt(b.Position)} v {Fmt(b.Velocity)} overlap {MaxOverlap(b, c):F2}");
        }
        _o.WriteLine(sb.ToString());
    }
}
