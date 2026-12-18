using System;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Diagnostic: step an authored rig and its exact (x -> -x) mirror in lockstep and, at
// the first frame whose state differs bit-for-bit, dump the corrector's internals for
// both (lattice path, wall rows, tick-0 dv) in the authored frame. No-op without
// SWEEP_MOVE_PIECE / SWEEP_MOVE_SCRIPT. Passes always.
public class SweepMoveMirrorDiagTests(ITestOutputHelper output)
{
    internal static string Corrector(SweepMoveRig r)
    {
        var s = r.P.CorrectorDebug;
        var sb = new StringBuilder();
        sb.Append($"  outcome={s.LatticeOutcome} pathN={s.LatticePathCount} rows={s.ContactCount} tickDv0=({r.WX(0) * 0 + (r.Mirrored ? -s.TickDv[0].X : s.TickDv[0].X):R},{s.TickDv[0].Y:R})\n");
        for (int i = 0; i < Math.Min(s.LatticePathCount, 12); i++)
            sb.Append($"   path[{i}] ({r.WX(s.LatticePath[i].Pos.X):R},{s.LatticePath[i].Pos.Y:R})\n");
        return sb.ToString();
    }

    [Fact]
    public void Lockstep()
    {
        var piece = Environment.GetEnvironmentVariable("SWEEP_MOVE_PIECE");
        var script = Environment.GetEnvironmentVariable("SWEEP_MOVE_SCRIPT");
        if (piece == null || script == null) return;
        using var _ = new SweepMoveCfg(Environment.GetEnvironmentVariable("SWEEP_MOVE_CFG"));
        var a = SweepMoveRig.Make(SweepMovePieces.All[piece]);
        var m = SweepMoveRig.Make(SweepMovePieces.All[piece], mirror: true);
        var sc = SweepMoveScripts.All[script];
        string Bits(SweepMoveRig r) =>
            $"{r.P.CurrentStateName} {BitConverter.SingleToInt32Bits(r.WX(r.P.Body.Position.X))} {BitConverter.SingleToInt32Bits(r.P.Body.Position.Y)} " +
            $"{BitConverter.SingleToInt32Bits(r.Mirrored ? -r.P.Body.Velocity.X : r.P.Body.Velocity.X)} {BitConverter.SingleToInt32Bits(r.P.Body.Velocity.Y)}";
        var sb = new StringBuilder();
        string prevA = Corrector(a), prevM = Corrector(m);
        for (int f = 0; f < 400; f++)
        {
            var preA = Bits(a); var preM = Bits(m);
            a.Step(sc(f, a)); m.Step(sc(f, m));
            string ca = Corrector(a), cm = Corrector(m);
            if (Bits(a) != Bits(m) || ca != cm)
            {
                sb.AppendLine($"first difference after step {f} (pre-step bits equal: {preA == preM})");
                sb.AppendLine("A " + a.Trace[^1]); sb.AppendLine("M " + m.Trace[^1]);
                sb.AppendLine("A corrector this frame:\n" + ca); sb.AppendLine("M corrector this frame:\n" + cm);
                sb.AppendLine("A prev frame corrector:\n" + prevA); sb.AppendLine("M prev:\n" + prevM);
                break;
            }
            prevA = ca; prevM = cm;
        }
        output.WriteLine(sb.ToString());
        var dir = Environment.GetEnvironmentVariable("SWEEP_MOVE_OUT");
        if (!string.IsNullOrEmpty(dir)) System.IO.File.WriteAllText(System.IO.Path.Combine(dir, $"diag_{piece}_{script}.txt"), sb.ToString());
    }
}
