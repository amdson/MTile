using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Composite inputs: an attack / guard / grab / block gesture started k frames into each
// movement state the library reaches, while the movement script keeps running. Prints the
// state+action runs per cell; flags only universal invariants (NaN, sustained burial,
// teleport, never settling after neutral). SWEEP_MOVE_EXPLORE=1 runs every cell.
public class SweepMoveActionInStateTests(ITestOutputHelper output)
{
    internal static readonly (string State, string Piece, string Script)[] Recipes =
    {
        (nameof(StandingState), "flat", "right"),
        (nameof(CrouchedState), "tunnel2", "down_right"),
        (nameof(RunningJumpState), "flat", "right_jumphold"),
        (nameof(JumpingState), "step4", "right_upjump"),
        (nameof(DoubleJumpingState), "flat", "right_double"),
        (nameof(FallingState), "drop4", "right"),
        (nameof(WallSlidingState), "step5", "right_jumphold"),
        (nameof(WallJumpingState), "pit2", "right_jumpspam"),
        (nameof(ParkourState), "step1", "right"),
        (nameof(MantleState), "step1", "down_right"),
        (nameof(ArcJumpState), "step2", "right_up"),
        (nameof(StairClimbState), "stairs_up", "right"),
        (nameof(DropdownState), "drop4", "down_right"),
        (nameof(DashState), "step1", "right_dash"),
        (nameof(LedgeGrabState), "corner_in", "mash"),
        (nameof(LedgePullState), "corner_in", "mash"),
        (nameof(LedgeJumpState), "corner_in", "mash"),
        (nameof(SwimmingState), "water", "right"),
        (nameof(ZTrunkSlideState), "trunk", "right_double"),
    };

    // Gesture inputs at gesture-local frame g; aim offsets are body-relative, authored frame.
    internal static readonly Dictionary<string, Func<int, PlayerInput>> Gestures = new()
    {
        ["click"] = g => new() { LeftClick = g < 3, MouseWorldPosition = new Vector2(30, 0) },
        ["click3"] = g => new() { LeftClick = g % 14 < 3 && g < 42, MouseWorldPosition = new Vector2(30, 0) },
        ["stab"] = g => new() { LeftClick = g < 19, MouseWorldPosition = g < 14 ? new Vector2(10, 0) : new Vector2(10 + (g - 13) * 15, 0) },
        ["clickdown"] = g => new() { LeftClick = g < 3, MouseWorldPosition = new Vector2(5, 30) },
        ["guard"] = g => new() { Shift = g < 30, MouseWorldPosition = new Vector2(30, 0) },
        ["grab"] = g => new() { Shift = g < 30, LeftClick = g < 30, MouseWorldPosition = new Vector2(25, 0) },
        ["paint"] = g => new() { RightClick = g < 30, MouseWorldPosition = new Vector2(20, 10) },
        ["place"] = g => new() { Shift = g < 4, RightClick = g is >= 1 and < 3, MouseWorldPosition = new Vector2(16, 0) },
        ["placeunder"] = g => new() { Shift = g < 4, RightClick = g is >= 1 and < 3, MouseWorldPosition = new Vector2(0, 14) },
        ["charge"] = g => new() { LeftClick = g < 60, MouseWorldPosition = new Vector2(30, 0) },
        ["burst"] = g => new() { LeftClick = g < 40, RightClick = g is >= 34 and < 38, MouseWorldPosition = new Vector2(30, 0) },
    };

    internal static PlayerInput Merge(PlayerInput legs, PlayerInput hands)
    {
        var p = legs;
        p.LeftClick = hands.LeftClick; p.RightClick = hands.RightClick;
        p.Shift |= hands.Shift; p.MouseWorldPosition = hands.MouseWorldPosition;
        return p;
    }

    internal sealed class Result
    {
        public string Key, Runs, ActRuns, Flags; public bool Reached;
    }

    internal static SweepMoveRig LastRig;
    internal static int LastAt;

    internal static Result RunOne((string State, string Piece, string Script) rc, string gesture, int delay, bool mirror = false)
    {
        var rig = SweepMoveRig.Make(SweepMovePieces.All[rc.Piece], mirror: mirror);
        var legs = SweepMoveScripts.All[rc.Script];
        var hands = Gestures[gesture];
        int f = 0, inState = 0;
        for (; f < 400; f++)
        {
            rig.Step(legs(f, rig));
            inState = rig.P.CurrentStateName == rc.State ? inState + 1 : 0;
            if (inState == delay + 1) break;
        }
        var res = new Result { Key = $"{rc.State,-20} {gesture,-10} k={delay}" };
        if (inState < delay + 1) { res.Reached = false; return res; }
        res.Reached = true;
        int at = rig.Trace.Count;
        LastRig = rig; LastAt = at;
        for (int g = 0; g < 70; g++) rig.Step(Merge(legs(f + 1 + g, rig), hands(g)));
        for (int g = 0; g < 150; g++) rig.Step(new PlayerInput());
        var after = rig.Trace.Skip(at - 1).ToList();
        res.Runs = SweepMoveRig.Runs(after);
        var sb = new StringBuilder();
        for (int i = 0; i < after.Count;)
        {
            int j = i; while (j < after.Count && after[j].Action == after[i].Action) j++;
            if (sb.Length > 0) sb.Append(" > ");
            sb.Append(after[i].Action).Append('x').Append(j - i); i = j;
        }
        res.ActRuns = sb.ToString();
        var v = SweepMoveRig.Check(after);
        var still = SweepMoveRig.Stillness(after, after.Count - 40);
        var flags = v.GroupBy(x => x.Kind).Select(gr => $"{gr.Key}x{gr.Count()}@f{gr.First().Frame}").ToList();
        if (still != null) flags.Add("still:" + still);
        res.Flags = string.Join(" | ", flags);
        return res;
    }

    [Fact]
    public void Probe()
    {
        var st = Environment.GetEnvironmentVariable("SWEEP_MOVE_STATE");
        var g = Environment.GetEnvironmentVariable("SWEEP_MOVE_GESTURE");
        if (st == null || g == null) return;
        int k = int.Parse(Environment.GetEnvironmentVariable("SWEEP_MOVE_K") ?? "0");
        var rc = Recipes.First(r => r.State == st);
        var r = RunOne(rc, g, k);
        var sb = new StringBuilder();
        sb.AppendLine(r.Key + " " + r.Flags + "\n" + r.Runs + "\n" + r.ActRuns);
        sb.AppendLine(SweepMoveRig.Dump(LastRig.Trace, LastAt - 5, LastAt + 90));
        sb.AppendLine(LastRig.Ascii());
        output.WriteLine(sb.ToString());
        var dir = Environment.GetEnvironmentVariable("SWEEP_MOVE_OUT");
        if (!string.IsNullOrEmpty(dir)) File.WriteAllText(Path.Combine(dir, $"act_{st}_{g}_{k}.txt"), sb.ToString());
    }

    [Fact]
    public void Matrix()
    {
        bool full = Environment.GetEnvironmentVariable("SWEEP_MOVE_EXPLORE") == "1";
        var gestures = full ? Gestures.Keys.ToList() : new List<string> { "click", "guard" };
        var recipes = full ? Recipes : Recipes.Take(3).ToArray();
        int[] delays = full ? new[] { 0, 3, 8 } : new[] { 0 };
        var sb = new StringBuilder();
        foreach (var rc in recipes)
            foreach (var g in gestures)
                foreach (var k in delays)
                {
                    Result r;
                    try { r = RunOne(rc, g, k); }
                    catch (Exception e) { sb.AppendLine($"{rc.State} {g} k={k} EXCEPTION {e.GetType().Name}: {e.Message}\n{e.StackTrace}"); continue; }
                    if (!r.Reached) { sb.AppendLine($"{r.Key} (state not reached)"); continue; }
                    sb.AppendLine($"{r.Key} {(string.IsNullOrEmpty(r.Flags) ? "ok" : r.Flags)}");
                    sb.AppendLine($"    mv: {r.Runs}");
                    sb.AppendLine($"    act: {r.ActRuns}");
                }
        output.WriteLine(sb.ToString());
        var dir = Environment.GetEnvironmentVariable("SWEEP_MOVE_OUT");
        if (!string.IsNullOrEmpty(dir)) File.WriteAllText(Path.Combine(dir, "actions.txt"), sb.ToString());
    }
}
