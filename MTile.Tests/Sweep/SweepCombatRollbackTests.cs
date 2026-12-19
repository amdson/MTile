using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Invariant (passes today): snapshot at every frame of a busy exchange, restore, replay, compare a
// full-field fingerprint of both players against the uninterrupted run.
public class SweepCombatRollbackTests(ITestOutputHelper output)
{
    private static PlayerInput Program((int start, string g)[] prog, int f, Vector2 self, Vector2 opp)
    {
        for (int i = prog.Length - 1; i >= 0; i--)
            if (f >= prog[i].start)
                return SweepCombatSymmetryTests.Gestures[prog[i].g](f - prog[i].start, self, opp);
        return SweepCombatRig.Idle(opp);
    }

    public static IEnumerable<object[]> Programs()
    {
        yield return new object[] { "slash-stab-grab",
            new[] { (0, "click3"), (60, "stab"), (120, "walkin"), (150, "grab"), (220, "click") },
            new[] { (0, "idle"), (40, "guard"), (100, "click"), (160, "stab"), (230, "grab") } };
        yield return new object[] { "guard-heavy",
            new[] { (0, "guard"), (90, "click3"), (160, "hop") },
            new[] { (0, "stab"), (50, "walkin"), (90, "stab"), (150, "grab") } };
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void RestoreAnyFrame_ReplaysBitIdentically(string name, (int, string)[] prog0, (int, string)[] prog1)
    {
        const int Frames = 280, Replay = 60;
        var rig = SweepCombatRig.Make(36f);
        var snaps = new List<SimSnapshot>();
        var refPrint = new List<string>();
        PlayerInput In0(int f) => Program(prog0, f, rig.P0.Body.Position, rig.P1.Body.Position);
        PlayerInput In1(int f)
        {
            var s1 = rig.P1.Body.Position; var s0 = rig.P0.Body.Position;
            var m1 = new Vector2(2f * SweepCombatRig.MidX - s1.X, s1.Y);
            var m0 = new Vector2(2f * SweepCombatRig.MidX - s0.X, s0.Y);
            return SweepCombatRig.Mirror(Program(prog1, f, m1, m0));
        }
        for (int f = 0; f < Frames; f++)
        {
            snaps.Add(rig.Sim.Snapshot());
            rig.Step(In0(f), In1(f));
            refPrint.Add($"{rig.Sim.Checksum()} | {SweepDump.Player(rig.P0)} || {SweepDump.Player(rig.P1)}");
        }
        int bad = 0;
        // Restore newest-first (descending): ChunkMap's terrain journal only rewinds,
        // so ascending restores would step into a future the journal already discarded.
        for (int k = Frames - 2; k >= 0; k--)
        {
            rig.Sim.Restore(snaps[k]);
            for (int f = k; f < Math.Min(Frames, k + Replay); f++)
            {
                rig.Step(In0(f), In1(f));
                var p = $"{rig.Sim.Checksum()} | {SweepDump.Player(rig.P0)} || {SweepDump.Player(rig.P1)}";
                if (p != refPrint[f])
                {
                    if (bad++ < 4)
                    {
                        output.WriteLine($"[{name}] restore@{k} diverges at f{f}");
                        output.WriteLine("REF " + refPrint[f]);
                        output.WriteLine("GOT " + p);
                    }
                    break;
                }
            }
        }
        Assert.Equal(0, bad);
    }
}
