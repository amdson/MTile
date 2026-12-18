using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// One test per corrector finding (Plans/sweep/CORRECTOR_FINDINGS.md). Each asserts the
// CORRECT behaviour, so a confirmed bug's test fails today. Shipped configs.
[Collection("SweepFuzz")]
public class SweepCorrReproTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    public SweepCorrReproTests(ITestOutputHelper o) { _out = o; ZzzRosterEval.LoadShippedConfigs(); }
    public void Dispose() => ZzzRosterEval.RestoreDefaultConfigs();

    // tunnel#2 cropped: a 3-wide floor bump (row 6) under a ceiling bump (row 3) one column
    // past it; the corner-to-corner pinch is 2 tiles (22 px), a crouch-only gap.
    public const string TunnelPinch = @"
XXXXXXXXXXXXXXXXX
X......XXXXXXXXXX
X......XXXXXXXXXX
X..........XX...X
X...............X
X...............X
X.......XXX.....X
XXXXXXXXXXXXXXXXX
XXXXXXXXXXXXXXXXX
XXXXXXXXXXXXXXXXX";

    // CR-1. Lockstep a run and its mirror image. Whenever the two bodies enter a step with
    // bit-identical (mirrored) position and velocity, the corrector's applied force must come
    // out mirrored too, up to float noise. The fixed-budget solve (FoldIterations, then three
    // Gauss-Seidel ExactSweeps in channel-slot order) is far from converged, and BuildFold puts
    // the +x Drive side in slot 1 but the -x side in slot 4, so the result depends on which
    // way the body faces.
    [Fact]
    public void SweepCorrRepro_MirroredStateGetsUnmirroredCorrectorForce()
    {
        var g = CorrGen.Make("tunnel", 1);
        var cs = CorrCase.Standard(g, CorrScript.Jump(40, 12, 120));
        var simA = new Simulation(g.ToChunkMap(0, 0), cs.Spawn);
        var simM = new Simulation(g.Mirror().ToChunkMap(-g.W, 0), new Vector2(-cs.Spawn.X, cs.Spawn.Y));
        float worst = 0f; string worstAt = "";
        int compared = 0;
        for (int f = 0; f < cs.Script.Frames; f++)
        {
            var a = simA.Player.Body; var m = simM.Player.Body;
            bool same = a.Position.X == -m.Position.X && a.Position.Y == m.Position.Y
                     && a.Velocity.X == -m.Velocity.X && a.Velocity.Y == m.Velocity.Y;
            var i = cs.Script.At(f);
            simA.Step(CorrRunner.Map(i, a.Position, false));
            simM.Step(CorrRunner.Map(i, m.Position, true));
            if (!same) continue;
            compared++;
            var fa = simA.Player.ForceLedger.TotalForce;
            var fm = simM.Player.ForceLedger.TotalForce;
            float d = (fa - new Vector2(-fm.X, fm.Y)).Length();
            if (d > worst)
            {
                worst = d;
                worstAt = $"frame {f} {simA.Player.CurrentStateName}: A total ({fa.X:F2},{fa.Y:F2}) vs mirrored M ({-fm.X:F2},{fm.Y:F2})\n"
                        + Channels("A", simA, 1f) + Channels("M", simM, -1f);
            }
        }
        _out.WriteLine($"{cs}\n{g.ToAscii()}\ncompared {compared} bit-identical entry states; worst force gap {worst:F2} px/s^2\n{worstAt}");
        Assert.True(worst < 1f, $"mirrored identical states got corrector forces {worst:F1} px/s^2 apart\n{worstAt}");
    }

    static string Channels(string tag, Simulation sim, float sx)
    {
        var L = sim.Player.ForceLedger; var sb = new StringBuilder();
        for (int c = 0; c < L.ChannelCount; c++)
            sb.AppendLine($"  {tag} {L.Channels[c].Channel,-16} ({sx * L.Channels[c].Force.X,9:F2},{L.Channels[c].Force.Y,9:F2})");
        return sb.ToString();
    }

    // CR-2. Hold right through the pinch, and the mirror image holding left. The mirror run
    // must end where the canonical one does (mirrored). Today the canonical run auto-crouches
    // under the ceiling bump and reaches the far wall; the mirrored run stands wedged on the
    // floor bump with Drive at its cap for the rest of the run.
    [Fact]
    public void SweepCorrRepro_TunnelPinch_MirrorImageStallsForever()
    {
        var g = CorrGrid.FromAscii(TunnelPinch, "tunnelPinch");
        var cs = CorrCase.Standard(g, CorrScript.Hold(1, 480));
        var a = CorrRunner.Run(cs);
        var m = CorrRunner.Run(cs.With(c => c.Mirrored = true));
        var ea = a.Frames[^1]; var em = m.Frames[^1];
        var pm = m.Canon(em.P);
        _out.WriteLine($"{cs}\ncanonical end:\n{g.ToAscii(0, 0, ea.P)}\nmirrored end (shown unmirrored):\n{g.ToAscii(0, 0, pm)}");
        _out.WriteLine("canonical frames 88..112:\n" + a.Trace(88, 112));
        _out.WriteLine("mirrored frames 88..112 (world coords):\n" + m.Trace(88, 112));
        Assert.True(MathF.Abs(ea.P.X - pm.X) < Chunk.TileSize,
            $"canonical ends at x={ea.P.X:F1} ({ea.State}), mirror image ends at x={pm.X:F1} ({em.State}, {em.Outcome}, drive {em.Drive:F0})");
    }
}
