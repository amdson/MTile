using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Steady input on static terrain: after a long settle, a held input that leaves the body
// pinned (crouch, pressing into a wall, Up under a ceiling, both arrows) should reach a
// steady state - no drift, no state flicker, no limit cycle. Prints every cell; the
// period of any cycle found is reported. SWEEP_MOVE_EXPLORE=1 for every piece.
public class SweepMoveSteadyTests(ITestOutputHelper output)
{
    internal static readonly Dictionary<string, PlayerInput> Holds = new()
    {
        ["none"] = new(),
        ["down"] = new() { Down = true },
        ["right"] = new() { Right = true },
        ["up"] = new() { Up = true },
        ["right_up"] = new() { Right = true, Up = true },
        ["right_down"] = new() { Right = true, Down = true },
        ["left_right"] = new() { Left = true, Right = true },
        ["up_down"] = new() { Up = true, Down = true },
        ["shift"] = new() { Shift = true },
        ["space"] = new() { Space = true },
    };

    // Smallest period p (1..30) such that the last 3p frames repeat with period p, or -1.
    internal static int Period(IReadOnlyList<SweepMoveRig.Rec> t, float tol = 1e-3f)
    {
        for (int p = 1; p <= 30; p++)
        {
            bool ok = true;
            for (int i = t.Count - 1; i >= t.Count - 3 * p && ok; i--)
                ok = t[i].State == t[i - p].State && (t[i].Pos - t[i - p].Pos).Length() < tol;
            if (ok) return p;
        }
        return -1;
    }

    [Fact]
    public void Matrix()
    {
        bool full = Environment.GetEnvironmentVariable("SWEEP_MOVE_EXPLORE") == "1";
        var pieces = full ? SweepMovePieces.All.Keys.Where(k => k != "water").ToList() : new List<string> { "flat", "tunnel2", "step3" };
        var sb = new StringBuilder();
        foreach (var p in pieces)
            foreach (var (hn, h) in Holds)
            {
                var rig = SweepMoveRig.Make(SweepMovePieces.All[p]);
                rig.Run((f, _) => h, 420);
                var tail = rig.Trace.Skip(300).ToList();
                int per = Period(tail);
                float dx = tail.Max(r => r.Pos.X) - tail.Min(r => r.Pos.X), dy = tail.Max(r => r.Pos.Y) - tail.Min(r => r.Pos.Y);
                var states = tail.Select(r => r.State).Distinct().ToList();
                bool steady = per == 1 || (dx < 1e-3f && dy < 1e-3f && states.Count == 1);
                sb.AppendLine($"{p,-14} {hn,-11} {(steady ? "steady" : per > 0 ? $"CYCLE period {per}" : "NOT SETTLED")} span x {dx:F3} y {dy:F3} states [{string.Join(",", states)}] last {rig.Trace[^1]}");
            }
        output.WriteLine(sb.ToString());
        var dir = Environment.GetEnvironmentVariable("SWEEP_MOVE_OUT");
        if (!string.IsNullOrEmpty(dir)) File.WriteAllText(Path.Combine(dir, "steady.txt"), sb.ToString());
    }
}

public class SweepMoveSteadyProbeTests(ITestOutputHelper output)
{
    [Fact]
    public void Probe()
    {
        var p = Environment.GetEnvironmentVariable("SWEEP_MOVE_PIECE");
        var h = Environment.GetEnvironmentVariable("SWEEP_MOVE_HOLD");
        if (p == null || h == null) return;
        var rig = SweepMoveRig.Make(SweepMovePieces.All[p]);
        var hold = SweepMoveSteadyTests.Holds[h];
        rig.Run((f, _) => hold, 420);
        output.WriteLine(rig.Ascii());
        output.WriteLine(SweepMoveRig.Runs(rig.Trace));
        output.WriteLine(SweepMoveRig.Dump(rig.Trace, int.Parse(Environment.GetEnvironmentVariable("SWEEP_MOVE_FROM") ?? "390"), 420));
    }
}
