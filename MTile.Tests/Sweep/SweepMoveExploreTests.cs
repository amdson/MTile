using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Exploration matrix: every piece x every script, authored and mirrored, then a neutral
// tail. Prints one line per cell with the universal-invariant violations, the first
// mirror divergence and the neutral-tail stillness verdict, and the state/transition
// coverage. It never fails: findings get their own minimised repro tests.
// SWEEP_MOVE_EXPLORE=1 runs the full matrix (minutes); default is a smoke subset.
// SWEEP_MOVE_OUT=<dir> also writes the report there.
public class SweepMoveExploreTests(ITestOutputHelper output)
{
    public const int ScriptFrames = 240, TailFrames = 150;

    internal sealed class Cell
    {
        public string Piece, Script;
        public List<SweepMoveRig.Rec> A, M;
        public List<SweepMoveRig.Violation> VA, VM;
        public int MirrorDiv;
        public string StillA, StillM;
        public string Err;
    }

    internal static Cell RunCell(string piece, string script, int frames = ScriptFrames, int tail = TailFrames)
    {
        var c = new Cell { Piece = piece, Script = script };
        try
        {
            var s = SweepMoveScripts.All[script];
            var a = SweepMoveRig.Make(SweepMovePieces.All[piece]);
            a.Run(s, frames); a.Run((f, _) => new PlayerInput(), tail);
            var m = SweepMoveRig.Make(SweepMovePieces.All[piece], mirror: true);
            m.Run(s, frames); m.Run((f, _) => new PlayerInput(), tail);
            c.A = a.Trace; c.M = m.Trace;
            c.VA = SweepMoveRig.Check(a.Trace); c.VM = SweepMoveRig.Check(m.Trace);
            c.MirrorDiv = SweepMoveRig.FirstDivergence(a.Trace, m.Trace, 0.001f);
            c.StillA = piece == "water" ? null : SweepMoveRig.Stillness(a.Trace, frames + tail - 60);
            c.StillM = piece == "water" ? null : SweepMoveRig.Stillness(m.Trace, frames + tail - 60);
        }
        catch (Exception e) { c.Err = e.GetType().Name + ": " + e.Message.Split('\n')[0]; }
        return c;
    }

    [Fact]
    public void Matrix()
    {
        bool full = Environment.GetEnvironmentVariable("SWEEP_MOVE_EXPLORE") == "1";
        var pieces = full ? SweepMovePieces.All.Keys.ToList() : new List<string> { "flat", "step3", "pit2" };
        var scripts = full ? SweepMoveScripts.All.Keys.ToList() : new List<string> { "idle", "right", "right_jumphold" };
        var pf = Environment.GetEnvironmentVariable("SWEEP_MOVE_PIECES");
        if (!string.IsNullOrEmpty(pf)) pieces = pf.Split(',').ToList();
        var sf = Environment.GetEnvironmentVariable("SWEEP_MOVE_SCRIPTS");
        if (!string.IsNullOrEmpty(sf)) scripts = sf.Split(',').ToList();

        var sb = new StringBuilder();
        var states = new SortedDictionary<string, int>();
        var trans = new SortedDictionary<string, int>();
        foreach (var p in pieces)
            foreach (var s in scripts)
            {
                Cell c;
                using (new SweepMoveCfg(Environment.GetEnvironmentVariable("SWEEP_MOVE_CFG")))
                    c = RunCell(p, s);
                if (c.Err != null) { sb.AppendLine($"{p,-14} {s,-18} ERROR {c.Err}"); continue; }
                foreach (var t in new[] { c.A, c.M })
                    for (int i = 0; i < t.Count; i++)
                    {
                        states[t[i].State] = states.GetValueOrDefault(t[i].State) + 1;
                        if (i > 0 && t[i].State != t[i - 1].State)
                        {
                            var k = $"{t[i - 1].State}->{t[i].State}";
                            trans[k] = trans.GetValueOrDefault(k) + 1;
                        }
                    }
                var flags = new List<string>();
                foreach (var g in c.VA.GroupBy(v => v.Kind)) flags.Add($"A:{g.Key}x{g.Count()}@f{g.First().Frame}");
                foreach (var g in c.VM.GroupBy(v => v.Kind)) flags.Add($"M:{g.Key}x{g.Count()}@f{g.First().Frame}");
                if (c.MirrorDiv >= 0) flags.Add($"mirror@f{c.MirrorDiv}({c.A[c.MirrorDiv].State}|{c.M[c.MirrorDiv].State})");
                if (c.StillA != null) flags.Add("A:still:" + c.StillA);
                if (c.StillM != null) flags.Add("M:still:" + c.StillM);
                sb.AppendLine($"{p,-14} {s,-18} {(flags.Count == 0 ? "ok" : string.Join(" | ", flags))}");
                sb.AppendLine($"    runs A: {SweepMoveRig.Runs(c.A)}");
                if (SweepMoveRig.Runs(c.M) != SweepMoveRig.Runs(c.A)) sb.AppendLine($"    runs M: {SweepMoveRig.Runs(c.M)}");
            }
        sb.AppendLine("== states reached ==");
        foreach (var kv in states) sb.AppendLine($"  {kv.Key} {kv.Value}");
        sb.AppendLine("== transitions ==");
        foreach (var kv in trans) sb.AppendLine($"  {kv.Key} {kv.Value}");
        output.WriteLine(sb.ToString());
        var dir = Environment.GetEnvironmentVariable("SWEEP_MOVE_OUT");
        if (!string.IsNullOrEmpty(dir)) File.WriteAllText(Path.Combine(dir, "matrix.txt"), sb.ToString());
    }
}
