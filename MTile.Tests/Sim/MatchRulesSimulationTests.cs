using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// Simulation-side match scoring (MatchRules.cs, Plans/QUICK_MATCH_PLAN.md §1/§4): KO credit,
// first-to-N with a strict lead, the timeout draw, freezing after the end, and rollback state.
public class MatchRulesSimulationTests
{
    private static Simulation NewSim(MatchRules rules)
    {
        var g = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));
        g.Rules = rules;
        return g;
    }

    private static PlayerCharacter P(Simulation g, int i) => i == 0 ? g.Player : g.SecondaryPlayers[0].Player;

    // Kill the given players on the next Step (a combat KO in effect) and run it.
    private static void Ko(Simulation g, params int[] who)
    {
        foreach (int i in who) P(g, i).Health = -1f;   // 0 would regen back above zero
        g.Step(default, default);
    }

    [Fact]
    public void VoidDeath_IsCreditedToTheOpponent()
    {
        var g = NewSim(MatchRules.Duel);
        for (int i = 0; i < 30; i++) g.Step(default, default);
        var p = g.Player;
        p.Body.Position += new Vector2(-80 * Chunk.TileSize, 0f);
        p.Body.Velocity = Vector2.Zero;
        for (int i = 0; i < 600 && g.PlayerDeaths == 0; i++) g.Step(default, default);

        Assert.Equal(1, g.PlayerDeaths);
        Assert.Equal(0, g.KosScored(0));
        Assert.Equal(1, g.KosScored(1));
        Assert.Equal(MatchResult.Running, g.Result);
    }

    [Fact]
    public void FirstToThree_WinsOnTheThirdKo()
    {
        var g = NewSim(MatchRules.Duel);
        g.Step(default, default);
        Ko(g, 1); Ko(g, 0); Ko(g, 1);
        Assert.Equal(MatchResult.Running, g.Result);
        Assert.Equal(-1, g.MatchEndFrame);
        Ko(g, 1);
        Assert.Equal(MatchResult.P1Win, g.Result);
        Assert.Equal(3, g.KosScored(0));
        Assert.Equal(1, g.KosScored(1));
        Assert.Equal(g.Frame, g.MatchEndFrame);
    }

    [Fact]
    public void SimultaneousKosAtTwoAll_PlayOnUntilSomeoneLeads()
    {
        var g = NewSim(MatchRules.Duel);
        Ko(g, 0); Ko(g, 1); Ko(g, 0); Ko(g, 1);
        Ko(g, 0, 1);   // 3-3 on the same frame: target reached, nobody ahead
        Assert.Equal(3, g.KosScored(0));
        Assert.Equal(3, g.KosScored(1));
        Assert.Equal(MatchResult.Running, g.Result);
        Ko(g, 0);
        Assert.Equal(MatchResult.P2Win, g.Result);
        Assert.Equal(4, g.KosScored(1));
    }

    [Fact]
    public void FrameLimit_IsADrawWhateverTheScore()
    {
        var g = NewSim(new MatchRules(3, 40));
        Ko(g, 1);   // P1 leads 1-0
        while (g.Frame < 39) g.Step(default, default);
        Assert.Equal(MatchResult.Running, g.Result);
        g.Step(default, default);
        Assert.Equal(MatchResult.Draw, g.Result);
        Assert.Equal(40, g.MatchEndFrame);
    }

    [Fact]
    public void WinOnTheLimitFrame_IsAWin()
    {
        var g = NewSim(new MatchRules(1, 40));
        while (g.Frame < 39) g.Step(default, default);
        Ko(g, 0);
        Assert.Equal(40, g.Frame);
        Assert.Equal(MatchResult.P2Win, g.Result);
    }

    [Fact]
    public void AfterTheEnd_ScoreFreezesButPlayGoesOn()
    {
        var g = NewSim(new MatchRules(1, 0));
        Ko(g, 1);
        Assert.Equal(MatchResult.P1Win, g.Result);
        int end = g.MatchEndFrame;
        Ko(g, 1); Ko(g, 0);
        Assert.Equal(1, g.KosScored(0));
        Assert.Equal(0, g.KosScored(1));
        Assert.Equal(MatchResult.P1Win, g.Result);
        Assert.Equal(end, g.MatchEndFrame);
        Assert.True(g.Player.IsAlive && P(g, 1).IsAlive);   // still respawning
        Assert.Equal(1, g.PlayerDeaths);                    // primary player only (P1 died once)
    }

    [Fact]
    public void NoRules_NeverScores_AndRulesLockAfterTheFirstStep()
    {
        var g = NewSim(MatchRules.None);
        Ko(g, 0); Ko(g, 1);
        Assert.Equal(0, g.KosScored(0));
        Assert.Equal(0, g.KosScored(1));
        Assert.Equal(MatchResult.Running, g.Result);
        Assert.False(g.MatchActive);
        Assert.Throws<System.InvalidOperationException>(() => g.Rules = MatchRules.Duel);
    }

    [Fact]
    public void MatchState_SurvivesSnapshotRestore()
    {
        var g = NewSim(MatchRules.Duel);
        Ko(g, 1); Ko(g, 0);
        var snap = g.Snapshot();
        Ko(g, 1); Ko(g, 1);
        Assert.Equal(MatchResult.P1Win, g.Result);
        int end = g.MatchEndFrame;
        ulong sum = g.Checksum();

        g.Restore(snap);
        Assert.Equal(1, g.KosScored(0));
        Assert.Equal(1, g.KosScored(1));
        Assert.Equal(MatchResult.Running, g.Result);
        Assert.Equal(-1, g.MatchEndFrame);

        Ko(g, 1); Ko(g, 1);
        Assert.Equal(MatchResult.P1Win, g.Result);
        Assert.Equal(end, g.MatchEndFrame);
        Assert.Equal(sum, g.Checksum());
    }

    [Fact]
    public void OfflineTracker_IsFinalAndVerifiedAtTheEnd()
    {
        var g = NewSim(new MatchRules(1, 600));
        var t = new MatchTracker(g);
        g.Step(default, default); t.Update();
        var v = t.View;
        Assert.True(v.Active);
        Assert.False(v.Final);
        Assert.Equal(10, v.SecondsLeft);
        Ko(g, 0); t.Update();
        v = t.View;
        Assert.Equal(MatchResult.P2Win, v.Result);
        Assert.True(v.Final && v.Verified);
        Assert.Equal(g.Checksum(), v.EndChecksum);
        Assert.Equal(g.Frame, v.EndFrame);
    }
}
