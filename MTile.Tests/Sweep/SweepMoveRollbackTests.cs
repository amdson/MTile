using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Invariant: Snapshot at a frame inside every movement state the scenario reaches,
// Restore, replay, and the continuation is bit-identical to the uninterrupted run
// (position/velocity bits, state, action, sim checksum). Also: two fresh runs of the
// same scenario are bit-identical (determinism).
public class SweepMoveRollbackTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> Cases() => new[]
    {
        new object[] { "step3", "right_up" },
        new object[] { "step3", "right_upjump" },
        new object[] { "stairs_up", "right" },
        new object[] { "drop4", "down_right" },
        new object[] { "pit2", "right_jumpspam" },
        new object[] { "tunnel2", "right_jumphold" },
        new object[] { "ledge_lowceil", "right_upjump" },
        new object[] { "pillar1", "right_double" },
        new object[] { "shaft2", "right_upjump" },
        new object[] { "trunk", "right_up" },
        new object[] { "water", "right_jumpspam" },
        new object[] { "step1", "right_dash" },
        new object[] { "flat", "right_click" },
        new object[] { "corner_in", "mash" },
    };

    internal static string Fp(SweepMoveRig r) =>
        $"{r.Sim.Checksum()} {r.P.CurrentStateName}/{r.P.CurrentActionName} " +
        $"{BitConverter.SingleToInt32Bits(r.P.Body.Position.X)},{BitConverter.SingleToInt32Bits(r.P.Body.Position.Y)} " +
        $"{BitConverter.SingleToInt32Bits(r.P.Body.Velocity.X)},{BitConverter.SingleToInt32Bits(r.P.Body.Velocity.Y)}";

    [Theory]
    [MemberData(nameof(Cases))]
    public void RestoreMidState_ReplaysBitIdentically(string piece, string script)
    {
        const int Frames = 240, Replay = 30, Every = 3;
        var s = SweepMoveScripts.All[script];
        var rig = SweepMoveRig.Make(SweepMovePieces.All[piece]);
        var snaps = new List<SimSnapshot>();
        var refFp = new List<string>();
        for (int f = 0; f < Frames; f++)
        {
            snaps.Add(rig.Sim.Snapshot());
            rig.Step(s(f, rig));
            refFp.Add(Fp(rig));
        }
        // Determinism: a fresh rig gives the same prints.
        var twin = SweepMoveRig.Make(SweepMovePieces.All[piece]);
        for (int f = 0; f < Frames; f++)
        {
            twin.Step(s(f, twin));
            Assert.True(Fp(twin) == refFp[f], $"nondeterministic at f{f}: {Fp(twin)} vs {refFp[f]}");
        }
        var bad = new List<string>();
        var statesCovered = new HashSet<string>();
        for (int k = 0; k < Frames - 1; k += Every)
        {
            rig.Sim.Restore(snaps[k]);
            for (int f = k; f < Math.Min(Frames, k + Replay); f++)
            {
                rig.Step(s(f, rig));
                statesCovered.Add(rig.P.CurrentStateName);
                var p = Fp(rig);
                if (p != refFp[f]) { bad.Add($"restore@{k} ({rig.Trace[Math.Min(k, rig.Trace.Count - 1)].State}) diverges at f{f}: ref {refFp[f]} got {p}"); break; }
            }
        }
        output.WriteLine($"{piece}/{script}: {SweepMoveRig.Runs(rig.Trace.Take(Frames).ToList())}");
        output.WriteLine($"states replayed: {string.Join(",", statesCovered)}");
        foreach (var b in bad.Take(6)) output.WriteLine(b);
        Assert.Empty(bad);
    }
}
