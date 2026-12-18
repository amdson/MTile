using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// REPRO (corrector branch): hold Right through the bumpy corridor
// (Levels/course.txt layout) and read the trace. Diagnostic — no asserts.
public class BumpyTunnelSpeedTests(ITestOutputHelper output)
{
    [Fact]
    public void HoldRight_BumpyCorridor_Trace()
    {
        // Ceiling row 10, stalactites row 11, floor pillars row 13, floor row 14
        // (top y=224, pit at cols 10-11) — the start-stage corridor's twin.
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXX
            OOXOOOXOOOXOOOOX
            OOOOOOOOOOOOOOOO
            XOOOXOOOXOOOXXOO
            XXXXXXXXXXOOXXXX
            XXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        var frames = SimRunner.Run(new SimConfig
        {
            Terrain       = terrain,
            StartPosition = new Vector2(24f, 200f),
            StartVelocity = new Vector2(200f, 0f),
            Script        = InputScript.Always(new PlayerInput { Right = true }),
            Frames        = 300,
            Dt            = 1f / 60f,
            Gravity       = new Vector2(0f, 600f),
        });

        output.WriteLine("  frame     t      x      y     vx     vy  state");
        foreach (var f in frames)
            if (f.Frame % 5 == 0 || f.Transition)
                output.WriteLine($"  {f.Frame,5} {f.T,5:F2} {f.X,6:F1} {f.Y,6:F1} {f.Vx,6:F1} {f.Vy,6:F1}  {f.State}{(f.Transition ? "  <- enter" : "")}");

        var last = frames[^1];
        float avgVx = (last.X - frames[0].X) / (last.T - frames[0].T);
        output.WriteLine($"\n  avg forward speed: {avgVx:F1} px/s (flat-ground run ≈ 150), final x={last.X:F1}");
    }
}
