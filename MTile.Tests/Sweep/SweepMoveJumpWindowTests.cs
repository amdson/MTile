using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Frame-exact windows: run at a feature holding Right and press Space (4 frames) at every
// frame k of the approach, optionally with Up or Down held. Flags universal violations and
// mirror breaks that change the OUTCOME (final resting cell differs between the authored
// and mirrored run). SWEEP_MOVE_EXPLORE=1 for the full sweep (minutes).
public class SweepMoveJumpWindowTests(ITestOutputHelper output)
{
    internal static readonly string[] Pieces =
    {
        "step1", "step2", "step3", "step4", "pit1", "pit2", "pit3", "ledge_lowceil", "ledge_ceil2", "tunnel2",
        "tunnel1", "overhang", "pillar1", "ledge_stack", "stairs_up", "thin_floor", "step1_lowceil", "wall_hole", "drop2",
    };

    internal static SweepMoveRig.Script Script(int k, string mod) => (f, _) => new PlayerInput
    {
        Right = f < 160,
        Space = f >= k && f < k + 4,
        Up = mod == "up" && f < 160,
        Down = mod == "down" && f < 160,
    };

    [Fact]
    public void Sweep()
    {
        bool full = Environment.GetEnvironmentVariable("SWEEP_MOVE_EXPLORE") == "1";
        var pieces = full ? Pieces : new[] { "step2", "pit2" };
        var mods = full ? new[] { "", "up", "down" } : new[] { "" };
        int step = full ? 1 : 10;
        var sb = new StringBuilder();
        int cells = 0, flagged = 0;
        var states = new SortedDictionary<string, int>();
        foreach (var p in pieces)
            foreach (var mod in mods)
                for (int k = 0; k < 90; k += step)
                {
                    cells++;
                    var a = SweepMoveRig.Make(SweepMovePieces.All[p]); a.Run(Script(k, mod), 300);
                    var m = SweepMoveRig.Make(SweepMovePieces.All[p], mirror: true); m.Run(Script(k, mod), 300);
                    foreach (var r in a.Trace) states[r.State] = states.GetValueOrDefault(r.State) + 1;
                    var flags = new List<string>();
                    foreach (var g in SweepMoveRig.Check(a.Trace).GroupBy(v => v.Kind)) flags.Add($"{g.Key}x{g.Count()}@f{g.First().Frame}");
                    var still = SweepMoveRig.Stillness(a.Trace, 260);
                    if (still != null) flags.Add("still:" + still);
                    var fa = a.Trace[^1].Pos; var fm = m.Trace[^1].Pos;
                    if ((fa - fm).Length() > SweepMoveRig.Ts)
                        flags.Add($"MIRROR-OUTCOME A({fa.X:F0},{fa.Y:F0}) M({fm.X:F0},{fm.Y:F0}) A:{SweepMoveRig.Runs(a.Trace)} || M:{SweepMoveRig.Runs(m.Trace)}");
                    if (flags.Count == 0) continue;
                    flagged++;
                    sb.AppendLine($"{p,-14} {mod,-4} k={k,2} {string.Join(" | ", flags)}");
                }
        sb.AppendLine($"{flagged}/{cells} cells flagged");
        foreach (var kv in states) sb.AppendLine($"  {kv.Key} {kv.Value}");
        output.WriteLine(sb.ToString());
        var dir = Environment.GetEnvironmentVariable("SWEEP_MOVE_OUT");
        if (!string.IsNullOrEmpty(dir)) File.WriteAllText(Path.Combine(dir, "jumpwindow.txt"), sb.ToString());
    }
}
