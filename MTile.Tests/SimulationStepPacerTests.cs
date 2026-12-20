using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace MTile.Tests;

// StepPacer turns jittery frame times into sim steps. These feed it frame TIMESTAMPS with
// bounded noise (how a browser delivers frames: each callback lands near its vsync, so the
// error does not accumulate) and check the step pattern, not any tuning number.
public class SimulationStepPacerTests
{
    private const double Fixed = 1.0 / 60.0;
    private const double JitterSeconds = 0.001;   // +-1 ms; the browser build measured +-0.7

    // Steps run on each frame, for `frames` frames at `hz`, starting `startPhase` of a step
    // into the accumulator's window.
    private static List<int> Run(double hz, int frames, double startPhase, int seed, bool pacer = true)
    {
        var rng = new Random(seed);
        var p = new StepPacer();
        double bare = startPhase;
        p.Add((float)startPhase);
        double prev = 0;
        var steps = new List<int>(frames);
        for (int k = 1; k <= frames; k++)
        {
            double t = k / hz + (rng.NextDouble() * 2 - 1) * JitterSeconds;
            float add = (float)((t - prev) / Fixed);
            prev = t;
            int n = 0;
            if (pacer)
            {
                p.Add(add);
                while (p.TryTake()) n++;
                p.EndFrame();
            }
            else
            {
                bare += add;
                while (bare >= 1) { bare -= 1; n++; }
            }
            steps.Add(n);
        }
        return steps;
    }

    public static IEnumerable<object[]> Phases() =>
        new[] { 0.0, 0.02, 0.25, 0.5, 0.75, 0.98 }.Select(p => new object[] { p });

    // The bug this class exists for, shown on the bare accumulator so the next test has teeth.
    [Fact]
    public void BareAccumulator_OnTheBoundary_JuddersAtSixtyHertz()
    {
        var steps = Run(60, 1200, 0.0, seed: 1, pacer: false);
        Assert.True(steps.Count(n => n != 1) > 200, "expected the boundary case to judder");
    }

    [Theory, MemberData(nameof(Phases))]
    public void SixtyHertz_SettlesToExactlyOneStepPerFrame(double phase)
    {
        var steps = Run(60, 1200, phase, seed: 2);
        // The first second may hold the window moving off a bad start.
        Assert.All(steps.Skip(60), n => Assert.Equal(1, n));
        Assert.InRange(steps.Sum(), 1198, 1202);
    }

    [Theory, MemberData(nameof(Phases))]
    public void OneTwentyHertz_SettlesToStrictAlternation(double phase)
    {
        var steps = Run(120, 2400, phase, seed: 3).Skip(120).ToList();
        for (int i = 1; i < steps.Count; i++)
            Assert.True(steps[i] + steps[i - 1] == 1, $"frames {i - 1},{i} ran {steps[i - 1]},{steps[i]} steps");
    }

    // A display that is not at the sim rate owes a slip now and then: 59.94 Hz drops behind
    // by one step every ~16.7 s. Those slips happen, and nothing else does.
    [Theory, InlineData(59.94), InlineData(60.06)]
    public void OffRateDisplay_KeepsWallClockRate_WithOnlyTheOwedSlips(double hz)
    {
        const int frames = 6000;                              // ~100 s
        var steps = Run(hz, frames, 0.0, seed: 4);
        double owed = frames / hz / Fixed;                    // steps the wall clock asks for
        Assert.InRange(steps.Sum(), owed - 2, owed + 2);
        int odd = steps.Skip(60).Count(n => n != 1);
        int slips = (int)Math.Ceiling(Math.Abs(owed - frames));
        Assert.InRange(odd, slips - 1, slips + 1);
    }

    [Fact]
    public void Reset_DropsBankedTime()
    {
        var p = new StepPacer();
        p.Add(3.4f);
        p.Reset();
        Assert.False(p.TryTake());
    }
}
