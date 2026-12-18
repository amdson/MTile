using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Scratch probes used while tracing the corrector sweep's hits. They print and pass.
[Collection("SweepFuzz")]
public class SweepCorrProbeTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    public SweepCorrProbeTests(ITestOutputHelper o) { _out = o; ZzzRosterEval.LoadShippedConfigs(); }
    public void Dispose() => ZzzRosterEval.RestoreDefaultConfigs();

    static string Env(string k, string d) => Environment.GetEnvironmentVariable(k) is { Length: > 0 } v ? v : d;

    [Fact]
    public void SweepCorrProbe_MirrorFirstBitDivergence()
    {
        string kind = Env("PROBE_KIND", "flat");
        int seed = int.Parse(Env("PROBE_SEED", "1"));
        string script = Env("PROBE_SCRIPT", "holdR");
        var g = kind == "flat" ? CorrGrid.FromAscii(Flat) : kind == "levels" ? CorrGen.FromLevels(seed) : CorrGen.Make(kind, seed);
        var cs = CorrCase.Standard(g, SweepCorrExploreTests.ScriptTable()[script]);
        var a = CorrRunner.Run(cs);
        var m = CorrRunner.Run(cs.With(c => c.Mirrored = true));
        int d = CorrRunner.Diverge(a, m, 0f, out string det);
        _out.WriteLine(cs.ToString());
        _out.WriteLine(g.ToAscii());
        _out.WriteLine($"first exact divergence: {d} {det}");
        if (d >= 0)
        {
            for (int i = Math.Max(0, d - 3); i < Math.Min(a.Frames.Count, d + 3); i++)
            {
                var fa = a.Frames[i]; var fm = m.Frames[i];
                _out.WriteLine("A " + fa);
                _out.WriteLine("M " + fm);
            }
        }
    }

    [Fact]
    public void SweepCorrProbe_MirrorSideBySide()
    {
        string kind = Env("PROBE_KIND", "tunnel");
        int seed = int.Parse(Env("PROBE_SEED", "2"));
        string script = Env("PROBE_SCRIPT", "holdR");
        int every = int.Parse(Env("PROBE_EVERY", "10"));
        int from = int.Parse(Env("PROBE_FROM", "0")), to = int.Parse(Env("PROBE_TO", "100000"));
        var g = kind == "flat" ? CorrGrid.FromAscii(Flat) : kind == "levels" ? CorrGen.FromLevels(seed) : CorrGen.Make(kind, seed);
        if (Env("PROBE_CROP", "") is { Length: > 0 } crop)
        {
            var q = crop.Split(',').Select(int.Parse).ToArray();
            g = g.Crop(q[0], q[1], q[2], q[3]);
        }
        var cs = CorrCase.Standard(g, SweepCorrExploreTests.ScriptTable()[script]);
        if (int.TryParse(Env("PROBE_ITERS", ""), out int iters)) MovementConfig.Current.FoldIterations = iters;
        var a = CorrRunner.Run(cs);
        var m = CorrRunner.Run(cs.With(c => c.Mirrored = true));
        _out.WriteLine(cs.ToString());
        _out.WriteLine(g.ToAscii());
        for (int i = from; i < Math.Min(to, a.Frames.Count); i++)
        {
            if (i % every != 0) continue;
            var fa = a.Frames[i]; var fm = m.Frames[i];
            fm.P = m.Canon(fm.P); fm.V = m.CanonV(fm.V);
            _out.WriteLine("A " + fa);
            _out.WriteLine("M " + fm);
        }
        _out.WriteLine("A end:\n" + g.ToAscii(0, 0, a.Frames[^1].P));
        _out.WriteLine("M end:\n" + g.ToAscii(0, 0, m.Canon(m.Frames[^1].P)));
    }

    // Lockstep: run canonical and mirrored sims side by side; at the first frame whose
    // result differs, dump the corrector's internals for that frame from both.
    [Fact]
    public void SweepCorrProbe_MirrorLockstepDump()
    {
        string kind = Env("PROBE_KIND", "tunnel");
        int seed = int.Parse(Env("PROBE_SEED", "1"));
        string script = Env("PROBE_SCRIPT", "jump");
        var g = kind == "flat" ? CorrGrid.FromAscii(Flat) : kind == "levels" ? CorrGen.FromLevels(seed) : CorrGen.Make(kind, seed);
        if (Env("PROBE_CROP", "") is { Length: > 0 } crop)
        {
            var q = crop.Split(',').Select(int.Parse).ToArray();
            g = g.Crop(q[0], q[1], q[2], q[3]);
        }
        var cs = CorrCase.Standard(g, SweepCorrExploreTests.ScriptTable()[script]);
        if (int.TryParse(Env("PROBE_ITERS", ""), out int iters)) MovementConfig.Current.FoldIterations = iters;
        var simA = new Simulation(g.ToChunkMap(0, 0), cs.Spawn);
        var simM = new Simulation(g.Mirror().ToChunkMap(-g.W, 0), new Vector2(-cs.Spawn.X, cs.Spawn.Y));
        _out.WriteLine(cs.ToString());
        for (int f = 0; f < cs.Script.Frames; f++)
        {
            var i = cs.Script.At(f);
            simA.Step(CorrRunner.Map(i, simA.Player.Body.Position, false));
            simM.Step(CorrRunner.Map(i, simM.Player.Body.Position, true));
            var a = simA.Player.Body; var m = simM.Player.Body;
            bool same = a.Position.X == -m.Position.X && a.Position.Y == m.Position.Y
                     && a.Velocity.X == -m.Velocity.X && a.Velocity.Y == m.Velocity.Y;
            int at = int.Parse(Env("PROBE_FRAME", "-1"));
            if (at >= 0 && f >= at - 3 && f < at)
                _out.WriteLine($"step {f}: A p=({a.Position.X:R},{a.Position.Y:R}) v=({a.Velocity.X:R},{a.Velocity.Y:R}) {simA.Player.CurrentStateName} | M p=({m.Position.X:R},{m.Position.Y:R}) v=({m.Velocity.X:R},{m.Velocity.Y:R}) {simM.Player.CurrentStateName}");
            if (at >= 0 ? f != at : same) continue;
            _out.WriteLine($"first difference after step {f}: A p=({a.Position.X:R},{a.Position.Y:R}) v=({a.Velocity.X:R},{a.Velocity.Y:R})");
            _out.WriteLine($"                                 M p=({m.Position.X:R},{m.Position.Y:R}) v=({m.Velocity.X:R},{m.Velocity.Y:R})");
            _out.WriteLine($"states {simA.Player.CurrentStateName} / {simM.Player.CurrentStateName}; outcomes {simA.Player.CorrectorDebug.LatticeOutcome} / {simM.Player.CorrectorDebug.LatticeOutcome}");
            Dump("A", simA, 1f); Dump("M", simM, -1f);
            _out.WriteLine(g.ToAscii(0, 0, a.Position));
            break;
        }
    }

    void Dump(string tag, Simulation sim, float sx)
    {
        var s = sim.Player.CorrectorDebug;
        var sb = new StringBuilder();
        sb.Append($"{tag} path n={s.LatticePathCount}:");
        for (int k = 0; k < s.LatticePathCount && k < 30; k++) sb.Append($" ({sx * s.LatticePath[k].Pos.X:F3},{s.LatticePath[k].Pos.Y:F3})");
        _out.WriteLine(sb.ToString());
        var pr = s.Problem;
        _out.WriteLine($"{tag} rows={pr.RowCount} channels={pr.ChannelCount}");
        for (int r = 0; r < pr.RowCount; r++)
        {
            var row = pr.Rows[r];
            _out.WriteLine($"   {tag} row{r,2} T{row.Tick} n=({sx * row.Normal.X:F3},{row.Normal.Y:F3}) d={row.Depth:R} h={row.HingeScale} ref={row.Reference} cell=({row.CellX},{row.CellY})");
        }
        var L = sim.Player.ForceLedger;
        for (int c = 0; c < L.ChannelCount; c++)
            _out.WriteLine($"   {tag} ch {L.Channels[c].Channel} F=({sx * L.Channels[c].Force.X:R},{L.Channels[c].Force.Y:R})");
    }

    public const string Flat = @"
XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX
X..............................X
X..............................X
X..............................X
X..............................X
X..............................X
X..............................X
X..............................X
X..............................X
XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX
XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX";
}
