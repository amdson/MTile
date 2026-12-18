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
        ["edit"]      = CorrScript.Hold(1, 420),
    };
    static string[] ScriptNames => Environment.GetEnvironmentVariable("SWEEP_CORR_SCRIPTS") is { Length: > 0 } s ? s.Split(',') : ScriptTable().Keys.ToArray();

    static bool Translate => Environment.GetEnvironmentVariable("SWEEP_CORR_SHIFT") != "0";
    static bool Rollback => Environment.GetEnvironmentVariable("SWEEP_CORR_ROLLBACK") != "0";

    // Holding a direction, no progress over the last 120 frames while grounded.
    public static string Stuck(CorrRun r) => Stuck(r, out _);

    // Holding a direction, no progress over the last 120 frames, in any state. `kind` classifies
    // the column ahead of the body's front edge: "wall" (a rise of 2+ tiles: an honest bonk),
    // "step1" (a 1-tile rise with standing headroom), "crouchgap" (only 2 tiles of headroom),
    // "open" (flat or a drop with room to stand), "low" (under 2 tiles of headroom).
    public static string Stuck(CorrRun r, out string kind)
    {
        kind = null;
        if (r.Frames.Count < 200) return null;
        var fs = r.Frames.Skip(r.Frames.Count - 120).ToList();
        float net = MathF.Abs(fs[^1].P.X - fs[0].P.X);
        if (net > 1f) return null;
        var c = r.Canon(fs[^1].P);
        int dir = r.Case.Script.At(r.Frames.Count - 1).Left ? -1 : 1;
        kind = Ahead(r.Case.Grid, c, dir, out string geo);
        var states = string.Join("/", fs.Select(f => f.State.Replace("State", "")).Distinct());
        return $"[{kind}] stuck at ({c.X:F1},{c.Y:F1}) tile ({MathF.Floor(c.X / Chunk.TileSize)},{MathF.Floor(c.Y / Chunk.TileSize)}) {states} {fs[^1].Outcome} drv={fs[^1].Drive:F0} {geo}";
    }

    public static string Ahead(CorrGrid g, Vector2 c, int dir, out string geo)
    {
        int ts = Chunk.TileSize;
        int bc = (int)MathF.Floor(c.X / ts), br = (int)MathF.Floor(c.Y / ts);
        int floorRow = br; while (floorRow < g.H && !g[bc, floorRow]) floorRow++;
        int nc = (int)MathF.Floor((c.X + dir * (5.04f + 1.5f)) / ts);
        if (nc == bc) nc += dir;
        // top of the solid run in the next column at or above the body's floor row
        int top = floorRow; while (top < g.H && !g[nc, top]) top++;          // a drop: first solid below
        if (g[nc, floorRow]) { top = floorRow; while (top - 1 >= 0 && g[nc, top - 1]) top--; }
        int rise = floorRow - top;
        int head = 0; for (int r = top - 1; r >= 0 && !g[nc, r]; r--) head++;
        geo = $"floorRow {floorRow} nextCol {nc} rise {rise} headroom {head}";
        if (rise >= 2) return "wall";
        if (head < 2) return "low";
        if (head == 2) return "crouchgap";
        return rise == 1 ? "step1" : "open";
    }

    // Terrain edits mid-traverse (canonical tile coords): a step appears a tile ahead of the
    // front edge at floor level (frames 60, 140), a ceiling block appears two tiles ahead at
    // head height (100, 180), and the floor tile under the body vanishes (220, 300).
    public static Func<Vector2, int, (int, int, bool)?> EditAhead(CorrGrid g) => (p, f) =>
    {
        int ts = Chunk.TileSize;
        int bc = (int)MathF.Floor(p.X / ts), br = (int)MathF.Floor(p.Y / ts);
        int fr = br; while (fr < g.H && !g[bc, fr]) fr++;
        bool keep(int c, int r) => c > 0 && c < g.W - 1 && r > 0 && r < g.H - 1;
        (int, int, bool)? e = f switch
        {
            60 or 140 => (bc + 2, fr - 1, true),
            100 or 180 => (bc + 3, br - 1, true),
            220 or 300 => (bc, fr, false),
            _ => null,
        };
        return e is var (c, r, s) && keep(c, r) ? e : null;
    };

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
            if (sn == "edit") cs.DynamicEdit = EditAhead(cs.Grid);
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
                string st = Stuck(a, out string ka), stm = Stuck(m, out string km);
                if (st != null || stm != null)
                {
                    bool wall = (st == null || ka == "wall") && (stm == null || km == "wall");
                    Hit((st != null && stm != null ? "stuck-both" : "stuck-one-side") + (wall ? "-wall" : ""), $"{cs}: A[{st ?? "moving"}] M[{stm ?? "moving"}]");
                }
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
            float vmax = a.Frames.Max(f => MathF.Abs(f.V.X));
            if (vmax > 400f) Hit("fast", $"{cs}: max |vx| {vmax:F0} at frame {a.Frames.FindIndex(f => MathF.Abs(f.V.X) == vmax)}");
            if (Translate)
            {
                var t = CorrRunner.Run(cs.With(c => { c.ShiftX = 9; c.ShiftY = -5; }));
                var tg = CorrRunner.Gap(a, t);
                int tj = CorrRunner.GapJump(tg);
                if (tj >= 0) Hit("shift-jump", $"{cs}: gap {tg[tj - 1]:E1} -> {tg[tj]:F3} at frame {tj}: A {a.Frames[tj]} | T {t.Frames[tj]}");
                int tb = Array.FindIndex(tg, x => x > 3f);
                if (tb >= 0) Hit("shift-big", $"{cs}: gap > 3px from frame {tb}, end gap {tg[^1]:F1}");
            }
            if (Rollback)
            {
                foreach (int k in new[] { 45, 97, 160 })
                {
                    if (k >= cs.Script.Frames - 5) continue;
                    var (st, rb) = CorrRunner.RunRollback(cs, k, new CorrScript { Name = "L+jump", Frames = 1 << 20, At = f => new PlayerInput { Left = true, Space = true, Down = f % 3 == 0 } }, 7);
                    int d = CorrRunner.Diverge(st, rb, 0f, out string det);
                    if (d >= 0) Hit("rollback", $"{cs}: snapshot@{k} + 7 wrong frames, restored: diverges {det}");
                }
                var again = CorrRunner.Run(cs);
                if (CorrRunner.Diverge(a, again, 0f, out string dd) >= 0) Hit("determinism", $"{cs}: {dd}");
            }
            foreach (var s in a.States) states[s] = states.GetValueOrDefault(s) + 1;
            foreach (var s in a.Outcomes) outcomes[s] = outcomes.GetValueOrDefault(s) + 1;
            foreach (var s in a.Channels) chans[s] = chans.GetValueOrDefault(s) + 1;
        }
        _out.WriteLine($"{runs} runs, {frames} frames, {sw.Elapsed.TotalSeconds:F1}s, shipped={_shipped}");
        var report = new StringBuilder();
        foreach (var (k, l) in hits.OrderBy(k => k.Key))
        {
            _out.WriteLine($"== {k}: {l.Count}");
            foreach (var s in l.Take(40)) _out.WriteLine("  " + s);
            report.AppendLine($"== {k}: {l.Count}");
            foreach (var s in l) report.AppendLine("  " + s);
        }
        if (Environment.GetEnvironmentVariable("SWEEP_CORR_REPORT") is { Length: > 0 } rp) System.IO.File.WriteAllText(rp, report.ToString());
        _out.WriteLine("states: " + string.Join(", ", states.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}")));
        _out.WriteLine("outcomes: " + string.Join(", ", outcomes.Select(k => $"{k.Key}={k.Value}")));
        _out.WriteLine("channels: " + string.Join(", ", chans.Select(k => $"{k.Key}={k.Value}")));
    }
}
