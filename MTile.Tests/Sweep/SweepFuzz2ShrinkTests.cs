using System;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepFuzz2;

namespace MTile.Tests.Sweep;

// Drives SweepFuzz2Shrink. The codec round trip always runs (it is what every shrunk repro
// relies on); the shrinks themselves are env-gated because each costs minutes:
//   SWEEP_FUZZ2_SHRINK="stage|drvA,drvB|seed|frames|kind|P1"  shrink one fuzz-found violation
//   SWEEP_FUZZ2_SHRINK_FZ7=1                                  shrink the pilot's FZ-7 replay
// The shrunk script is printed (and written to .sweep/ under the repo root) for pasting into a repro.
[Collection("SweepFuzz")]
public class SweepFuzz2ShrinkTests(ITestOutputHelper output)
{
    [Fact]
    public void SweepFuzz2Shrink_CodecRoundTripsARecordedRun()
    {
        var rec = Record(new Spec("duel_plain"), 3, new[] { "uniform", "builder" }, 300, 0);
        var enc = SweepFuzz2Shrink.Encode(rec.In);
        var dec = SweepFuzz2Shrink.Decode(enc);
        Assert.Equal(rec.In.Length, dec.Length);
        for (int p = 0; p < dec.Length; p++)
        {
            Assert.Equal(rec.In[p].Length, dec[p].Length);
            for (int f = 0; f < dec[p].Length; f++) Assert.True(SweepFuzz2Shrink.Same(rec.In[p][f], dec[p][f]), $"P{p + 1} f{f}");
        }
        // and the decoded script replays to the same checksums
        var sim = Build(new Spec("duel_plain"));
        for (int f = 0; f < dec[0].Length; f++) { StepAll(sim, new[] { dec[0][f], dec[1][f] }); Assert.Equal(rec.Sums[f], sim.Checksum()); }
        output.WriteLine($"encoded {enc.Length} chars for 2x300 frames");
    }

    private void Save(string name, SweepFuzz2Shrink.Result r)
    {
        try
        {
            var dir = Path.Combine(SweepFuzzHarness.Root(), ".sweep"); Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, name + ".script"), r.Encoded);
        }
        catch { }
        output.WriteLine($"shrunk script ({r.Script[0].Length} frames, {r.NonNeutral} non-neutral input frames, trips at {r.TripFrame}, {r.Evals} evals):");
        output.WriteLine(SweepFuzz2Shrink.Describe(r.Script));
        output.WriteLine("ENCODED " + r.Encoded);
    }

    [Fact]
    public void SweepFuzz2Shrink_FromEnv()
    {
        var spec = Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SHRINK");
        if (string.IsNullOrEmpty(spec)) return;
        var p = spec.Split('|');
        bool shipped = Environment.GetEnvironmentVariable("SWEEP_FUZZ2_DEFAULTCFG") != "1";
        if (shipped) ZzzRosterEval.LoadShippedConfigs();
        try
        {
            var sp = new Spec(p[0]);
            var rec = Record(sp, int.Parse(p[2]), p[1].Split(','), int.Parse(p[3]), 420);
            var tgt = new SweepFuzz2Shrink.Target { Kind = p[4], PlayerTag = p.Length > 5 && p[5] != "" ? p[5] : null };
            output.WriteLine($"recorded {rec}: {string.Join("; ", rec.Violations.Select(v => v.Kind + "@" + v.Frame))}");
            var r = SweepFuzz2Shrink.Shrink(sp, rec.In, tgt, slack: Env("SWEEP_FUZZ2_SLACK", 200), budget: Env("SWEEP_FUZZ2_BUDGET", 400), log: output.WriteLine);
            Save($"shrink_{p[0]}_{p[4]}", r);
        }
        finally { if (shipped) ZzzRosterEval.RestoreDefaultConfigs(); }
    }

    [Fact]
    public void SweepFuzz2Shrink_Fz7BirdCliffEntombment()
    {
        if (Environment.GetEnvironmentVariable("SWEEP_FUZZ2_SHRINK_FZ7") != "1") return;
        ZzzRosterEval.LoadShippedConfigs();
        try
        {
            var run = SweepFuzzHarness.Record("bird_cliff", 2, 1529, 0);
            var sp = new Spec("bird_cliff");
            var r = SweepFuzz2Shrink.Shrink(sp, new[] { run.P1 }, new SweepFuzz2Shrink.Target { Kind = "buried-living-root", PlayerTag = "P1" },
                slack: 250, budget: Env("SWEEP_FUZZ2_BUDGET", 500), log: output.WriteLine);
            Save("fz7", r);
        }
        finally { ZzzRosterEval.RestoreDefaultConfigs(); }
    }
}
