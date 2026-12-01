using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// The tutorial's surface duel (Plans/TUTORIAL_PLAN.md §7): stage tutorial_surface, and the
// per-bot attack pacing (Net/Bot/AttackPacing.cs) that makes its opponent attack less often.
// Runs on code-default tuning: the rules below hold either way, and loading the shipped
// configs would leak into later tests through MovementConfig.Current.
public class TutorialDuelTests(ITestOutputHelper output)
{
    private const string StageName = "tutorial_surface";
    private const int Window = 1200;

    private static Simulation Build(bool configSpawnsP2)
        => new(new GameConfig { SpawnSecondPlayer = configSpawnsP2 }, Stages.Get(StageName));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StageBuildsADuelAndSteps(bool configSpawnsP2)
    {
        var stage = Stages.Get(StageName);
        Assert.True(stage.Versus);
        Assert.NotNull(stage.SecondSpawn);
        Assert.False(string.IsNullOrEmpty(stage.BotOpponent));
        Assert.True(stage.BotAttackCooldownScale > 1f);

        var sim = Build(configSpawnsP2);
        Assert.Single(sim.SecondaryPlayers);   // the stage makes P2 whatever the config says
        var bot = RangerBot.Create(0, 1234);
        for (int f = 0; f < 400; f++) sim.Step(default, bot.Poll(sim, sim.Player.Frame));
        Assert.True(sim.Player.IsAlive);
    }

    [Fact]
    public void StageAddedSecondPlayerRespawnsAtItsSpawn()
    {
        var stage = Stages.Get(StageName);
        var sim = Build(configSpawnsP2: false);
        var p2 = sim.SecondaryPlayers[0].Player;
        sim.Step(default, default);
        p2.Health = 0f;
        for (int f = 0; f < 3; f++) sim.Step(default, default);
        Assert.True(p2.IsAlive);
        Assert.True(Vector2.Distance(p2.Body.Position, stage.SecondSpawn.Value) < 2f * Chunk.TileSize,
            $"P2 respawned at {p2.Body.Position}, expected near {stage.SecondSpawn}");
    }

    // P1 stands still (the same inputs every run); the bot is the stage's own choice.
    private static (List<PlayerInput> Inputs, int AttackStarts) Bout(float? scale)
    {
        var sim = Build(configSpawnsP2: false);
        var bot = RangerBot.Build(7, 0, out _);
        if (scale.HasValue) ((IAttackPacedBot)bot).AttackCooldownScale = scale.Value;
        var inputs = new List<PlayerInput>(Window);
        for (int f = 0; f < Window; f++)
        {
            var i = bot.Poll(sim, sim.Player.Frame);
            inputs.Add(i);
            sim.Step(default, i);
        }
        var attacks = bot.Maneuvers.Where(m => m.IsAttack).Select(m => m.Name).ToHashSet();
        int starts = bot.Starts.Where(kv => attacks.Contains(kv.Key)).Sum(kv => kv.Value);
        return (inputs, starts);
    }

    [Fact]
    public void ScaleOneIsBitIdenticalToStock()
    {
        var stock = Bout(null);
        var one   = Bout(1f);
        Assert.Equal(stock.AttackStarts, one.AttackStarts);
        for (int f = 0; f < Window; f++)
            Assert.True(InputCompare.Equal(stock.Inputs[f], one.Inputs[f])
                        && stock.Inputs[f].MouseWorldPosition == one.Inputs[f].MouseWorldPosition,
                        $"inputs diverge at frame {f}");
    }

    [Fact]
    public void ScaleAboveOneStartsFewerAttacks()
    {
        var stock  = Bout(1f);
        var slowed = Bout(Stages.Get(StageName).BotAttackCooldownScale);
        output.WriteLine($"attack starts over {Window} frames: stock {stock.AttackStarts}, slowed {slowed.AttackStarts}");
        Assert.True(stock.AttackStarts > 0, "the stock bot should attack a standing opponent");
        Assert.True(slowed.AttackStarts < stock.AttackStarts);
    }

    [Fact]
    public void PacingOnlyStretchesAttacks()
    {
        var p = new AttackPacing { Scale = 2.5f };
        Assert.Equal(20, p.CooldownOnFinish(20, isAttack: false));
        Assert.False(p.Blocks(isAttack: true));
        Assert.True(p.CooldownOnFinish(20, isAttack: true) > 20);
        Assert.True(p.Blocks(isAttack: true));    // the shared gap is open
        Assert.False(p.Blocks(isAttack: false));  // defence and movement are never held
    }
}
