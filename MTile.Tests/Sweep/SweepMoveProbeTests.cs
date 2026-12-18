using System;
using System.Linq;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Single-cell probe for digging into a matrix line: SWEEP_MOVE_PIECE, SWEEP_MOVE_SCRIPT,
// optional SWEEP_MOVE_FROM/TO (frame window). Prints the authored and mirrored traces side
// by side plus the ASCII piece. Passes always; no-op without the env vars.
public class SweepMoveProbeTests(ITestOutputHelper output)
{
    [Fact]
    public void Probe()
    {
        var piece = Environment.GetEnvironmentVariable("SWEEP_MOVE_PIECE");
        var script = Environment.GetEnvironmentVariable("SWEEP_MOVE_SCRIPT");
        if (piece == null || script == null) return;
        int from = int.TryParse(Environment.GetEnvironmentVariable("SWEEP_MOVE_FROM"), out var a) ? a : 0;
        int to = int.TryParse(Environment.GetEnvironmentVariable("SWEEP_MOVE_TO"), out var b) ? b : 400;
        SweepMoveExploreTests.Cell c;
        using (new SweepMoveCfg(Environment.GetEnvironmentVariable("SWEEP_MOVE_CFG")))
            c = SweepMoveExploreTests.RunCell(piece, script);
        var sb = new StringBuilder();
        sb.AppendLine(SweepMoveRig.Make(SweepMovePieces.All[piece]).Ascii());
        sb.AppendLine($"mirror div {c.MirrorDiv}; A viol: {string.Join("; ", c.VA.Take(5))}; M viol: {string.Join("; ", c.VM.Take(5))}");
        sb.AppendLine($"stillA {c.StillA} stillM {c.StillM}");
        for (int i = from; i < Math.Min(to, c.A.Count); i++)
            sb.AppendLine($"A {c.A[i]}\nM {c.M[i]}\n  d pos=({c.A[i].Pos.X - c.M[i].Pos.X:G3},{c.A[i].Pos.Y - c.M[i].Pos.Y:G3}) vel=({c.A[i].Vel.X - c.M[i].Vel.X:G3},{c.A[i].Vel.Y - c.M[i].Vel.Y:G3})");
        output.WriteLine(sb.ToString());
        var dir = Environment.GetEnvironmentVariable("SWEEP_MOVE_OUT");
        if (!string.IsNullOrEmpty(dir)) System.IO.File.WriteAllText(System.IO.Path.Combine(dir, $"probe_{piece}_{script}.txt"), sb.ToString());
    }
}
