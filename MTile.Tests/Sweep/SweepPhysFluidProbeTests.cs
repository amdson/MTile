using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepPhysRig;

namespace MTile.Tests.Sweep;

public class SweepPhysFluidProbeTests
{
    private readonly ITestOutputHelper _o;
    public SweepPhysFluidProbeTests(ITestOutputHelper o) => _o = o;

    // FluidForces.cs:129-131 / :166-167: the plunge lookahead is there so "even a 1-tile
    // puddle breaks the fall instead of letting it tunnel to the bed", and the in-water
    // cushion "so landing on a shallow pool bed never bills crush damage".
    public static ChunkMap PuddleRoom(int depth)
    {
        var rows = new List<string>();
        for (int y = 0; y < 60; y++)
        {
            var sb = new StringBuilder();
            for (int x = 0; x < 40; x++)
            {
                bool wall = x == 0 || x == 39 || y >= 58;
                bool water = !wall && y >= 58 - depth && x >= 5 && x <= 34;
                bool basin = !wall && y >= 58 - depth && (x == 4 || x == 35);
                sb.Append(wall || basin ? 'X' : water ? '~' : '.');
            }
            rows.Add(sb.ToString());
        }
        return AsciiTerrain.FromAscii(string.Join("\n", rows), -20, 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Probe_FastFallIntoShallowPuddle_CrushBilled(int depth)
    {
        var sb = new StringBuilder();
        int billed = 0, n = 0;
        foreach (float v in new[] { 500f, 650f, 800f, 900f })
        for (int k = 0; k < 12; k++)
        {
            var sim = new Simulation(PuddleRoom(depth), new Vector2(0.37f, (58 - depth) * T - 60f - k * 1.37f));
            for (int f = 0; f < 3; f++) sim.Step(new PlayerInput { MouseWorldPosition = sim.Player.Body.Position + new Vector2(40, 0) });
            sim.Player.Body.Velocity = new Vector2(0, v);
            float maxCrush = 0, maxV = 0;
            for (int f = 0; f < 60; f++)
            {
                maxV = MathF.Max(maxV, sim.Player.Body.Velocity.Y);
                sim.Step(new PlayerInput { MouseWorldPosition = sim.Player.Body.Position + new Vector2(40, 0) });
                maxCrush = MathF.Max(maxCrush, sim.Player.Body.LastCrushImpulse);
            }
            n++;
            if (sim.Player.Combat.DamageTaken > 0) { billed++; sb.AppendLine($"  v {v} k {k}: crush {maxCrush:F1} damage {sim.Player.Combat.DamageTaken:F3}"); }
        }
        _o.WriteLine($"depth {depth}: billed {billed}/{n}\n{sb}");
    }
}
