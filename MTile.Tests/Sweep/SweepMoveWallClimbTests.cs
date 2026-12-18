using System;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// MV-5 (design question). Holding toward ONE sheer wall and pressing Space on a fixed
// period climbs it without limit: each WallJump's kick-off rise outweighs the fall back
// to the wall. Probe only: prints the height gained per period; passes.
public class SweepMoveWallClimbTests(ITestOutputHelper output)
{
    internal static readonly string TallWall = string.Join("\n",
        Enumerable.Range(0, 30).Select(r => r == 29 ? "....P.....XXXXXX" : "..........XXXXXX")) + "\nXXXXXXXXXXXXXXXX";

    [Fact]
    public void Probe_SingleWallJumpSpamClimbRate()
    {
        foreach (int period in new[] { 6, 8, 10, 14, 18, 22, 26, 30, 40 })
        {
            var rig = SweepMoveRig.Make(TallWall);
            float startY = rig.P.Body.Position.Y;
            rig.Run((f, _) => new PlayerInput { Right = true, Space = f % period < period / 2 }, 600);
            float best = rig.Trace.Min(r => r.Pos.Y);
            int wj = 0; for (int i = 1; i < rig.Trace.Count; i++) if (rig.Trace[i].State == nameof(WallJumpingState) && rig.Trace[i - 1].State != nameof(WallJumpingState)) wj++;
            output.WriteLine($"period {period,2}: highest point {startY - best,7:F1} px above the start ({(startY - best) / SweepMoveRig.Ts:F1} tiles) in 10 s, {wj} wall jumps; final y {startY - rig.Trace[^1].Pos.Y:F1}; {SweepMoveRig.Runs(rig.Trace.Skip(400).Take(80).ToList())}");
        }
    }
}
