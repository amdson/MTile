using System;
using Xunit;

namespace MTile.Tests.Sim;

// Two rollback peers playing a ruled match on the island (Plans/QUICK_MATCH_PLAN.md §4):
// with latency over the input delay, loss and constant mispredictions, both must agree on
// the Final result, EndFrame and EndChecksum, verified by the peer's checksum.
public class MatchRollbackTests
{
    private static Simulation Build()
    {
        var g = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));
        g.Rules = MatchRules.Duel;
        return g;
    }

    private static bool Bit(int f, int seed, int mod)
    {
        uint h = (uint)(f / 5) * 2654435761u ^ (uint)seed * 40503u;
        h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
        return h % (uint)mod == 0;
    }

    // P1 walks off the left rim over and over (void KOs credited to P2), hopping at
    // random; P2 hops in place. Both are pure functions of the frame, so an offline run
    // is ground truth, and the hops keep repeat-last prediction wrong all match long.
    private static PlayerInput ScriptA(int f) => new() { Left = true, Space = Bit(f, 11, 3) };
    private static PlayerInput ScriptB(int f) => new() { Space = Bit(f, 29, 2) };

    [Fact]
    public void BothPeers_AgreeOnTheFinalVerifiedResult()
    {
        // Ground truth: the session feeds input sampled at frame f into step f + delay.
        const int delay = MTile.Net.RollbackSession.InputFrameDelay;
        var reference = Build();
        ulong refEndSum = 0;
        while (reference.Result == MatchResult.Running && reference.Frame < 20000)
        {
            int f = reference.Frame;
            reference.Step(f < delay ? default : ScriptA(f - delay), f < delay ? default : ScriptB(f - delay));
            if (reference.Result != MatchResult.Running) refEndSum = reference.Checksum();
        }
        Assert.Equal(MatchResult.P2Win, reference.Result);
        int end = reference.MatchEndFrame;

        var link = new NetConditions("match", 7, 2, 0.05, 0.0, 0);
        var h = new NetHarness(link, link, seed: 5, ScriptA, ScriptB, Build, Build);
        var ta = new MatchTracker(h.A.Sim, h.A);
        var tb = new MatchTracker(h.B.Sim, h.B);
        bool sawProvisionalEnd = false;
        void Tick()
        {
            ta.Update(); tb.Update();
            var v = ta.View;
            if (v.Result != MatchResult.Running && !v.Final) sawProvisionalEnd = true;
        }
        var st = h.RunTo(end + 240, "match", Tick);

        Assert.Equal(0, st.DesyncA + st.DesyncB);
        Assert.True(st.RollbacksA > 0 && st.RollbacksB > 0);
        Assert.True(sawProvisionalEnd, "the end should first appear on predicted input");

        var a = ta.View; var b = tb.View;
        Assert.True(a.Final && a.Verified, $"A final={a.Final} verified={a.Verified}");
        Assert.True(b.Final && b.Verified, $"B final={b.Final} verified={b.Verified}");
        Assert.Equal(MatchResult.P2Win, a.Result);
        Assert.Equal(a.Result, b.Result);
        Assert.Equal(end, a.EndFrame);
        Assert.Equal(end, b.EndFrame);
        Assert.Equal(a.EndChecksum, b.EndChecksum);
        Assert.Equal(refEndSum, a.EndChecksum);   // session frame end-1 = state after step `end`
        Assert.Equal(3, a.KosP2);
        Assert.Equal(a.KosP1, b.KosP1);
    }
}
