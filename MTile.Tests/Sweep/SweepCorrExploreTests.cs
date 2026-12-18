using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Exploration sweep over generated terrain (Plans/sweep/CORRECTOR_FINDINGS.md). Prints every
// check's hits, grouped; asserts nothing (the confirmed findings have their own repro tests
// in SweepCorrReproTests). Knobs: SWEEP_CORR_SEEDS (default 2), SWEEP_CORR_KINDS (comma list),
// SWEEP_CORR_SCRIPTS (comma list of script names below), SWEEP_CORR_DEFAULTS=1 for code-default
// tuning instead of the shipped configs.
[Collection("SweepFuzz")]
public class SweepCorrExploreTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly bool _shipped;
    public SweepCorrExploreTests(ITestOutputHelper o)
    {
        _out = o;
        _shipped = Environment.GetEnvironmentVariable("SWEEP_CORR_DEFAULTS") != "1";
        if (_shipped) ZzzRosterEval.LoadShippedConfigs();
    }
    public void Dispose() { if (_shipped) ZzzRosterEval.RestoreDefaultConfigs(); }

    static int Seeds => int.TryParse(Environment.GetEnvironmentVariable("SWEEP_CORR_SEEDS"), out int n) ? n : 2;
    static string[] Kinds => Environment.GetEnvironmentVariable("SWEEP_CORR_KINDS") is { Length: > 0 } k ? k.Split(',') : CorrGen.Kinds.Append("levels").ToArray();

    public static Dictionary<string, CorrScript> ScriptTable() => new()
    {
        ["holdR"]     = CorrScript.Hold(1, 480),
        ["holdL"]     = CorrScript.Hold(-1, 300),
        ["tap"]       = CorrScript.Tap(7, 5, 480),
        ["jump"]      = CorrScript.Jump(40, 12, 420),
        ["jumpspam"]  = CorrScript.JumpSpam(37, 480),
        ["crouch"]    = CorrScript.Crouch(480),
        ["crouchtog"] = CorrScript.CrouchToggle(23, 480),
        ["dash"]      = CorrScript.Dash(60, 360),
        ["slash"]     = CorrScript.Slash(29, 420),
        ["up"]        = CorrScript.Up(420),
        ["rev"]       = CorrScript.Reverse(150, 360),
        ["stop"]      = CorrScript.HoldThenNeutral(120, 360),
        ["mash"]      = CorrScript.RandomMash(5, 480),
    };
    static string[] ScriptNames => Environment.GetEnvironmentVariable("SWEEP_CORR_SCRIPTS") is { Length: > 0 } s ? s.Split(',') : ScriptTable().Keys.ToArray();

    static IEnumerable<CorrGrid> Grids()
    {
        foreach (var k in Kinds)
            for (int seed = 1; seed <= Seeds; seed++)
                yield return k == "levels" ? CorrGen.FromLevels(seed) : CorrGen.Make(k, seed);
    }

    [Fact]
    public void SweepCorr_Explore_MirrorAndInvariants()
    {
        var sw = Stopwatch.StartNew();
        var hits = new Dictionary<string, List<string>>();
        void Hit(string kind, string s) { if (!hits.TryGetValue(kind, out var l)) hits[kind] = l = new(); l.Add(s); }
        var states = new Dictionary<string, int>(); var outcomes = new Dictionary<string, int>(); var chans = new Dictionary<string, int>();
        int runs = 0, frames = 0;
        var table = ScriptTable();
        foreach (var g in Grids())
        foreach (var sn in ScriptNames)
        {
            CorrCase cs;
            try { cs = CorrCase.Standard(g, table[sn]); } catch (Exception e) { Hit("setup", g.Name + ": " + e.Message); continue; }
            var a = CorrRunner.Run(cs);
            var m = CorrRunner.Run(cs.With(c => c.Mirrored = true));
            runs += 2; frames += a.Frames.Count + m.Frames.Count;
            foreach (var v in a.Violations) Hit(v.Split(' ')[0], $"{cs}: {v}");
            foreach (var v in m.Violations) Hit(v.Split(' ')[0] + "(mirror)", $"{cs}: {v}");
            var gap = CorrRunner.Gap(a, m);
            int jump = CorrRunner.GapJump(gap);
            if (jump >= 0) Hit("mirror-jump", $"{cs}: gap {gap[jump - 1]:E1} -> {gap[jump]:F3} at frame {jump}: A {a.Frames[jump]} | M {m.Frames[jump]}");
            int big = Array.FindIndex(gap, x => x > 3f);
            if (big >= 0) Hit("mirror-big", $"{cs}: gap > 3px from frame {big}, end gap {gap[^1]:F1}; first nonzero {Array.FindIndex(gap, x => x > 0f)}");
            if (sn is "holdR" or "holdL" or "crouch")
            {
                var lc = CorrRunner.LimitCycle(a, 120);
                if (lc != null) Hit("limitcycle", $"{cs}: {lc} at x={a.Frames[^1].P.X:F1} state {a.Frames[^1].State}");
            }
            if (sn == "stop")
            {
                // Neutral after a hold: the last 90 frames on static terrain, standing, must be still.
                var tail = a.Frames.Skip(a.Frames.Count - 90).ToList();
                if (tail.All(f => f.State is "StandingState" or "CrouchedState"))
                {
                    float path = 0f; for (int i = 1; i < tail.Count; i++) path += (tail[i].P - tail[i - 1].P).Length();
                    if (path > 1f) Hit("not-still", $"{cs}: moved {path:F2}px over the last 90 neutral frames at ({tail[^1].P.X:F1},{tail[^1].P.Y:F1})");
                }
            }
            foreach (var s in a.States) states[s] = states.GetValueOrDefault(s) + 1;
            foreach (var s in a.Outcomes) outcomes[s] = outcomes.GetValueOrDefault(s) + 1;
            foreach (var s in a.Channels) chans[s] = chans.GetValueOrDefault(s) + 1;
        }
        _out.WriteLine($"{runs} runs, {frames} frames, {sw.Elapsed.TotalSeconds:F1}s, shipped={_shipped}");
        foreach (var (k, l) in hits.OrderBy(k => k.Key))
        {
            _out.WriteLine($"== {k}: {l.Count}");
            foreach (var s in l.Take(40)) _out.WriteLine("  " + s);
        }
        _out.WriteLine("states: " + string.Join(", ", states.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}")));
        _out.WriteLine("outcomes: " + string.Join(", ", outcomes.Select(k => $"{k.Key}={k.Value}")));
        _out.WriteLine("channels: " + string.Join(", ", chans.Select(k => $"{k.Key}={k.Value}")));
    }
}
