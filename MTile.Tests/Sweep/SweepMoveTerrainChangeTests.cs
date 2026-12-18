using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Terrain changing under a movement state: the tile stood on / hung from / slid on /
// mantled onto is destroyed (or a block appears) mid-state. Expectations are universal:
// no state survives the loss of the surface it is defined by for long (no hanging on air),
// no burial, no NaN, the body ends somewhere it can stand.
public class SweepMoveTerrainChangeTests(ITestOutputHelper output)
{
    // A head-height lip (3-tile wall) - the canonical hangable ledge.
    internal const string Ledge3 = @"
        ..........XXXXXXXXXX
        ..........XXXXXXXXXX
        ....P.....XXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX";

    // Walk into the wall, stop, tap Up: the side grab (LedgeGrab path A).
    internal static PlayerInput GrabScript(int f, SweepMoveRig _) => f switch
    {
        < 75 => new PlayerInput { Right = true },
        < 81 => new PlayerInput(),
        < 84 => new PlayerInput { Up = true },
        _ => new PlayerInput(),
    };

    internal static int RunUntil(SweepMoveRig rig, SweepMoveRig.Script s, Func<SweepMoveRig, bool> stop, int max)
    {
        for (int f = 0; f < max; f++)
        {
            rig.Step(s(f, rig));
            if (stop(rig)) return f;
        }
        return -1;
    }

    // Jump straight up beside a 5-tall wall, tap Up near the apex: Jumping -> LedgePull ->
    // LedgeGrab, hanging in the air (found by Probe_JumpGrabHighLip).
    internal static PlayerInput AirGrab(int f, SweepMoveRig _) => f switch
    {
        < 75 => new PlayerInput { Right = true },
        < 80 => new PlayerInput(),
        _ => new PlayerInput { Space = f < 95, Up = f is >= 98 and < 101 },
    };

    internal static bool CornerCellSolid(SweepMoveRig rig)
    {
        var c = rig.P.Abilities.GrabbedCorner;
        int dir = rig.P.Abilities.GrabWallDir;
        int gx = (int)MathF.Floor((c.X + dir * 0.5f) / SweepMoveRig.Ts), gy = (int)MathF.Floor((c.Y + 0.5f) / SweepMoveRig.Ts);
        return rig.Sim.Chunks.IsSolidCell(gx, gy);
    }

    // MV-3. The lip a hanging player holds is destroyed. LedgeGrabState.CheckConditions
    // never re-reads the terrain: the hang is a spring toward abilities.GrabbedCorner, so
    // the player keeps hanging from the empty cell, indefinitely under neutral input.
    [Theory]
    [InlineData(1)]   // just the lip tile
    [InlineData(5)]   // the whole wall column under it
    public void HangingPlayer_LipDestroyed_DoesNotKeepHangingOnAir(int rowsBroken)
    {
        var rig = SweepMoveRig.Make(SweepMoveTerrainChangeProbeTests.Ledge5);
        int f = 0, hangFrames = 0;
        for (; f < 200 && hangFrames < 12; f++)
        {
            rig.Step(AirGrab(f, rig));
            hangFrames = rig.P.CurrentStateName == nameof(LedgeGrabState) ? hangFrames + 1 : 0;
        }
        Assert.True(hangFrames >= 12, "setup: should be hanging. " + SweepMoveRig.Runs(rig.Trace));
        output.WriteLine($"hanging at f{rig.Frame}, corner {rig.P.Abilities.GrabbedCorner}");
        for (int r = 0; r < rowsBroken; r++) rig.Break(10, r);
        int breakAt = rig.Trace.Count;
        output.WriteLine(rig.Ascii());
        int onAir = 0;
        for (int i = 0; i < 120; i++)
        {
            rig.Step(new PlayerInput());
            if (rig.P.CurrentStateName == nameof(LedgeGrabState) && !CornerCellSolid(rig)) onAir++;
        }
        output.WriteLine(SweepMoveRig.Dump(rig.Trace, breakAt - 2, breakAt + 20));
        output.WriteLine("... " + SweepMoveRig.Runs(rig.Trace.Skip(breakAt).ToList()));
        output.WriteLine(rig.Ascii());
        Assert.True(onAir <= 10, $"hung from a destroyed lip for {onAir} of 120 neutral frames");
    }

    [Fact]
    public void Probe_LedgeGrabReachable()
    {
        var rig = SweepMoveRig.Make(Ledge3);
        rig.Run(GrabScript, 130);
        output.WriteLine(SweepMoveRig.Runs(rig.Trace));
        output.WriteLine(SweepMoveRig.Dump(rig.Trace, 60, 130));
        Assert.Contains(rig.Trace, r => r.State == nameof(LedgeGrabState));
    }
}

public class SweepMoveTerrainChangeProbeTests(ITestOutputHelper output)
{
    internal const string Ledge5 = @"
        ..........XXXXXXXXXX
        ..........XXXXXXXXXX
        ..........XXXXXXXXXX
        ..........XXXXXXXXXX
        ....P.....XXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX";

    [Fact]
    public void Probe_JumpGrabHighLip()
    {
        foreach (bool right in new[] { false, true })
        foreach (bool dbl in new[] { false, true })
        for (int upDelay = 0; upDelay < 40; upDelay += 3)
        {
            var rig = SweepMoveRig.Make(Ledge5);
            rig.Run((f, _) => f switch
            {
                < 75 => new PlayerInput { Right = true },
                < 80 => new PlayerInput(),
                _ => new PlayerInput { Right = right, Space = f < 95 || (dbl && f is >= 100 and < 104), Up = f >= 80 + upDelay && f < 83 + upDelay },
            }, 160);
            output.WriteLine($"right={right} dbl={dbl} up@{upDelay}: {SweepMoveRig.Runs(rig.Trace)}");
        }
    }
}

// Probe: reach a movement state on a piece, mutate terrain at k frames into it, then go
// neutral. Prints the state runs; fails only on universal invariants (NaN, sustained
// burial, never settling). Specific findings get their own tests.
public class SweepMoveMutateProbeTests(ITestOutputHelper output)
{
    // ops: "b:c,r" break, "s:c,r" sprout (real placement), "e:c,r" editor-place (instant)
    public static IEnumerable<object[]> Cases() => new[]
    {
        new object[] { "flat-floor-gone", "flat", "idle", nameof(StandingState), 5, "b:4,1;b:5,1;b:6,1;b:5,2;b:4,2;b:6,2" },
        new object[] { "walk-floor-gone", "flat", "right", nameof(StandingState), 20, "b:6,1;b:7,1;b:8,1;b:9,1;b:7,2;b:8,2" },
        new object[] { "crouch-tunnel-ceiling-gone", "tunnel2", "down_right", nameof(CrouchedState), 60, "b:11,0;b:11,1;b:12,0;b:12,1;b:13,1;b:10,1" },
        new object[] { "crouch-tunnel-ceiling-sprout-down", "tunnel2", "down_right", nameof(CrouchedState), 60, "s:12,2;s:13,2;s:11,2" },
        new object[] { "stand-sprout-on-head", "flat", "idle", nameof(StandingState), 5, "s:5,0;s:4,0;s:6,0" },
        new object[] { "stand-sprout-under-feet", "flat", "idle", nameof(StandingState), 5, "s:5,0" },
        new object[] { "stairclimb-step-gone", "stairs_up", "right", nameof(StairClimbState), 4, "b:9,3;b:10,3;b:9,4;b:10,4;b:11,2;b:12,2" },
        new object[] { "stairclimb-step-sprout", "stairs_up", "right", nameof(StairClimbState), 4, "s:8,4;s:8,3" },
        new object[] { "mantle-target-gone", "step2", "right_click", nameof(MantleState), 2, "b:10,0;b:10,1;b:11,0;b:11,1" },
        new object[] { "parkour-target-gone", "step1", "right_click", nameof(ParkourState), 3, "b:10,0;b:11,0;b:12,0" },
        new object[] { "wallslide-wall-gone", "step5", "right_jumphold", nameof(WallSlidingState), 3, "b:10,0;b:10,1;b:10,2;b:10,3;b:10,4" },
        new object[] { "dropdown-lip-gone", "drop4", "down_right", nameof(DropdownState), 2, "b:9,1;b:8,1;b:9,2;b:9,3" },
        new object[] { "ledgepull-lip-gone", "corner_in", "mash", nameof(LedgePullState), 1, "b:12,0;b:12,1;b:13,0" },
        new object[] { "wallslide-sprout-into", "step5", "right_jumphold", nameof(WallSlidingState), 3, "s:9,2;s:9,3;s:9,1" },
        new object[] { "trunk-gone", "trunk", "right_up", nameof(ZTrunkSlideState), 3, "B" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void MutateInState(string name, string piece, string script, string state, int delay, string ops)
    {
        var rig = SweepMoveRig.Make(SweepMovePieces.All[piece]);
        var s = SweepMoveScripts.All[script];
        int f = 0, inState = 0;
        for (; f < 400; f++)
        {
            rig.Step(s(f, rig));
            inState = rig.P.CurrentStateName == state ? inState + 1 : 0;
            if (inState == delay) break;
        }
        if (inState < delay) { output.WriteLine($"{name}: never reached {state}: {SweepMoveRig.Runs(rig.Trace)}"); return; }
        int at = rig.Trace.Count;
        if (ops == "B")
        {
            // break every background trunk cell in the piece
            for (int c = 0; c < rig.W; c++) for (int r = 0; r < rig.H; r++)
                rig.Sim.Chunks.EditorSetCell(rig.MX(c), r, TileState.Empty, TileType.Wood, TileZLayer.Background);
        }
        else foreach (var op in ops.Split(';'))
        {
            var kv = op.Split(':'); var cr = kv[1].Split(',').Select(int.Parse).ToArray();
            if (kv[0] == "b") rig.Break(cr[0], cr[1]);
            else if (kv[0] == "s") output.WriteLine($"sprout {cr[0]},{cr[1]}: {rig.Sprout(cr[0], cr[1])}");
            else rig.Place(cr[0], cr[1]);
        }
        output.WriteLine($"{name}: mutated at f{rig.Frame} in {state}");
        output.WriteLine(rig.Ascii());
        // Keep the script's directional input for 10 frames (the player is mid-move), then neutral.
        for (int i = 0; i < 200; i++) rig.Step(i < 10 ? s(f + 1 + i, rig) : new PlayerInput());
        var after = rig.Trace.Skip(at - 3).ToList();
        output.WriteLine(SweepMoveRig.Runs(after));
        output.WriteLine(SweepMoveRig.Dump(rig.Trace, at - 3, at + 25));
        output.WriteLine(rig.Ascii());
        var v = SweepMoveRig.Check(after);
        foreach (var x in v.Take(5)) output.WriteLine("VIOLATION " + x);
        var still = SweepMoveRig.Stillness(after, after.Count - 40);
        output.WriteLine("stillness: " + (still ?? "ok"));
        Assert.Empty(v.Where(x => x.Kind != "teleport"));
    }
}
