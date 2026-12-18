using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Left/right mirror symmetry (Plans/sweep/MOVEMENT_FINDINGS.md MV-1, MV-2). The rig
// builds the mirrored piece reflected about world x = 0 (cell c -> -1-c, x -> -x), which
// is exact in IEEE floats, so a mirror-symmetric game gives a BIT-identical trace in the
// authored frame. Expected values are only "the mirror of the authored run".
public class SweepMoveMirrorTests(ITestOutputHelper output)
{
    internal static (List<SweepMoveRig.Rec> A, List<SweepMoveRig.Rec> M, SweepMoveRig ra, SweepMoveRig rm)
        Both(string piece, SweepMoveRig.Script s, int frames, int settle = 30)
    {
        var a = SweepMoveRig.Make(piece, settle: settle); a.Run(s, frames);
        var m = SweepMoveRig.Make(piece, mirror: true, settle: settle); m.Run(s, frames);
        return (a.Trace, m.Trace, a, m);
    }

    private void Side(List<SweepMoveRig.Rec> a, List<SweepMoveRig.Rec> m, int from, int to)
    {
        for (int i = Math.Max(0, from); i < Math.Min(to, a.Count); i++)
            output.WriteLine($"A {a[i]}\nM {m[i]}");
    }

    // MV-1. A shaft narrow enough that both walls are in WallChecker reach. Falling in it
    // holding Right and pressing Space, the wall jump must be the mirror of holding Left
    // and pressing Space in the mirrored shaft. Today both kick toward world -x: every
    // directional state is registered +1 before -1 (PlayerCharacter ctor) and selection
    // keeps the earlier one on a Passive tie, and WallJumpingState accepts a press either
    // INTO or AWAY from its wall, so both sides qualify and +1 always wins.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void WallJumpInNarrowShaft_IsMirrorSymmetric(int width)
    {
        string gap = new string('.', width), wall = "XXXXXXXX";
        var rows = new List<string>();
        for (int r = 0; r < 14; r++) rows.Add(wall + (r == 1 ? "p" + gap.Substring(1) : gap) + wall);
        rows.Add(wall + new string('X', width) + wall);
        string piece = string.Join("\n", rows);

        PlayerInput S(int f, SweepMoveRig _) => new() { Right = true, Space = f is >= 12 and < 16 };
        var (a, m, ra, _) = Both(piece, S, 30, settle: 0);
        output.WriteLine(ra.Ascii());
        Side(a, m, 8, 22);
        int ja = a.FindIndex(r => r.State == nameof(WallJumpingState));
        int jm = m.FindIndex(r => r.State == nameof(WallJumpingState));
        Assert.True(ja >= 0 && jm >= 0, "both runs should wall-jump");
        output.WriteLine($"authored (hold Right) wall-jump vx {a[ja].Vel.X:F1}; mirrored (hold Left, reported in authored frame) vx {m[jm].Vel.X:F1}");
        Assert.Equal(ja, jm);
        Assert.True(MathF.Sign(a[ja].Vel.X) == MathF.Sign(m[jm].Vel.X),
            $"wall-jump direction is not mirror-symmetric: authored kicks {(a[ja].Vel.X > 0 ? "+x" : "-x")}, mirror kicks {(m[jm].Vel.X > 0 ? "+x" : "-x")} (authored frame)");
    }

    // MV-2. Walking off the end of a thin platform. Path, inputs and terrain are exact
    // mirrors and the trace is bit-identical until the body reaches the edge; then the
    // corrector's tick-0 force differs (the lattice path is still identical) and the
    // mirrored body leaves the platform one frame earlier.
    [Fact]
    public void WalkOffPlatformEnd_IsMirrorSymmetric()
    {
        const string piece = @"
            ...........P........
            ........XXXXXXX.....
            ....................
            ....................
            XXXXXXXXXXXXXXXXXXXX";
        PlayerInput S(int f, SweepMoveRig _) => new() { Right = true };
        var (a, m, ra, _) = Both(piece, S, 60);
        int d = SweepMoveRig.FirstDivergence(a, m, 0f);
        output.WriteLine(ra.Ascii());
        output.WriteLine($"first divergence index {d}");
        if (d >= 0) Side(a, m, d - 2, d + 16);
        output.WriteLine("A " + SweepMoveRig.Runs(a)); output.WriteLine("M " + SweepMoveRig.Runs(m));
        Assert.Equal(SweepMoveRig.Runs(a), SweepMoveRig.Runs(m));
        Assert.Equal(-1, d);
    }

    // Control for MV-2: the same walk with the ambient corrector off is bit-exact, so the
    // rig's mirroring is not the source.
    [Fact]
    public void WalkOffPlatformEnd_CorrectorOff_IsMirrorExact()
    {
        using var _ = new SweepMoveCfg("AmbientCorrectorEnabled=false");
        const string piece = @"
            ...........P........
            ........XXXXXXX.....
            ....................
            ....................
            XXXXXXXXXXXXXXXXXXXX";
        PlayerInput S(int f, SweepMoveRig _) => new() { Right = true };
        var (a, m, _, _) = Both(piece, S, 60);
        Assert.Equal(-1, SweepMoveRig.FirstDivergence(a, m, 0f));
    }
}
