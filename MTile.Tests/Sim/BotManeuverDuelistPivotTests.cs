using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;

namespace MTile.Tests.Sim;

public class BotManeuverDuelistPivotTests
{
    [Fact]
    public void FirstDecisionUsesTheSixFrameOldSpawn()
    {
        var sim = BotDuel.BuildArena("plain_close");
        var bot = Assert.IsType<PivotBot>(BotRoster.Create("Pivot"));
        Assert.NotNull(bot.Void);
        Assert.False(bot.Plants);
        var spawn = sim.Player.Body.Position;
        for (int f = 0; f < ApexSense.ReactionFrames; f++)
        {
            var input = bot.Poll(sim, f);
            Assert.Equal(default(PlayerInput), input);
            sim.Step(new PlayerInput { Right = true }, input);
        }
        Assert.Empty(bot.Starts);
        bot.Poll(sim, ApexSense.ReactionFrames);
        Assert.Equal(spawn, bot.Sense.TargetPos);
        Assert.NotEqual(spawn, sim.Player.Body.Position);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void NoVoid_ReplaysIdenticallyWithOrWithoutGuard(int side)
    {
        var a = BotDuel.BuildArena("hall_close");
        var b = BotDuel.BuildArena("hall_close");
        var guarded = new PivotBot(3, side);
        var plain = new PivotBot(3, side, voidAware: false);
        int other = side == 0 ? -1 : 0;
        var foeA = BotDuel.Brawler(other, 4);
        var foeB = BotDuel.Brawler(other, 4);
        for (int f = 0; f < 650; f++)
        {
            var ia = guarded.Poll(a, f);
            var ib = plain.Poll(b, f);
            Assert.Equal(ia, ib);
            if (side == 0)
            {
                a.Step(foeA.Poll(a, f), ia);
                b.Step(foeB.Poll(b, f), ib);
            }
            else
            {
                a.Step(ia, foeA.Poll(a, f));
                b.Step(ib, foeB.Poll(b, f));
            }
        }
        Assert.NotEmpty(guarded.Dealt);
    }

    [Fact]
    public void Island_FinalOutputRespectsEveryButtonRate()
    {
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));
        var bot = new PivotBot(1);
        var foe = ApexBot.CreateIsland(-1, 2);
        var keys = typeof(PlayerInput).GetFields().Where(k => k.FieldType == typeof(bool)).ToArray();
        var next = new int[keys.Length];
        PlayerInput prev = default;
        for (int f = 0; f < 1200; f++)
        {
            var input = bot.Poll(sim, f);
            for (int k = 0; k < keys.Length; k++)
            {
                if (keys[k].GetValue(input) is not true || keys[k].GetValue(prev) is true) continue;
                Assert.True(f >= next[k], $"{keys[k].Name} pressed again too early on frame {f}");
                next[k] = f + 5;
            }
            sim.Step(foe.Poll(sim, f), input);
            prev = input;
        }
        Assert.True(bot.Sense.OnVoidStage);
        Assert.NotEmpty(bot.Starts);
    }

    [Fact]
    public void ReselectsFootingWhenTheDestinationIsSpiked()
    {
        var sim = BotDuel.BuildArena("plain_close");
        var p = sim.SecondaryPlayers[0].Player;
        for (int i = 0; i < 30; i++) sim.Step(default, default);
        p.Body.Position = sim.Player.Body.Position + new Vector2(14 * Chunk.TileSize, 0);
        var bot = new PivotBot(4);
        for (int f = 0; f < ApexSense.ReactionFrames; f++) sim.Step(default, bot.Poll(sim, f));
        var input = bot.Poll(sim, ApexSense.ReactionFrames);
        int first = (int)MathF.Floor(bot.Sense.HomeX / Chunk.TileSize);
        int row = BarrierPlanner.GroundRow(new BotView { Sim = sim }, first, BotView.Cell(p.Body.Position).Y, 6);
        Assert.True(row >= 0);
        sim.Step(default, input);
        SpikeTiles.PlaceArmed(sim.Chunks, first, row - 1, Teams.Player);
        bot.Poll(sim, ApexSense.ReactionFrames + 1);
        Assert.NotEqual(first, (int)MathF.Floor(bot.Sense.HomeX / Chunk.TileSize));
    }

    [Fact]
    public void ClosesAFullLengthHallWithADash()
    {
        var sim = BotDuel.BuildArena("hall_far");
        var bot = new PivotBot(1);
        var me = sim.SecondaryPlayers[0].Player;
        float initial = me.Body.Position.X - sim.Player.Body.Position.X;
        for (int f = 0; f < 150; f++) sim.Step(default, bot.Poll(sim, f));
        Assert.True(bot.Maneuvers.OfType<PivotPursuit>().Single().Dashes > 0);
        Assert.True(me.Body.Position.X - sim.Player.Body.Position.X < initial - 150f);
    }

    [Fact]
    public void ConfirmsStandingSlashesAtCloseRange()
    {
        var sim = BotDuel.BuildArena("plain_close");
        var me = sim.SecondaryPlayers[0].Player;
        me.Body.Position = sim.Player.Body.Position + new Vector2(32f, 0f);
        var bot = new PivotBot(3);
        for (int f = 0; f < 120; f++) sim.Step(default, bot.Poll(sim, f));
        var slash = bot.Maneuvers.OfType<PivotSlash>().Single();
        Assert.True(slash.Connected >= 2, $"{slash.Connected} swings connected from {slash.Taps} taps");
        Assert.True(sim.Player.Health < me.Health);
    }

    [Fact]
    public void LeavesAHighPerchWhenTheOpponentIsBelowSlashReach()
    {
        var chunks = PlantTestArena.Terrain();
        for (int x = 16; x < 24; x++)
        for (int y = PlantTestArena.FloorRow - 3; y < PlantTestArena.FloorRow; y++)
            chunks.EditorSetCell(x, y, TileState.Solid, TileType.Stone);
        var sim = new Simulation(chunks, PlantTestArena.Spawn(13));
        var (me, _) = sim.AddSecondaryPlayer(PlantTestArena.Spawn(17) - new Vector2(0, 3 * Chunk.TileSize));
        for (int f = 0; f < 40; f++) sim.Step(default, default);
        Assert.True(sim.Player.Body.Position.Y - me.Body.Position.Y > 26f);

        var bot = new PivotBot();
        for (int f = 0; f < 240; f++) sim.Step(default, bot.Poll(sim, f));
        Assert.NotEmpty(bot.Dealt);
    }

    [Fact]
    public void TracksOnlyAgedShotsAndParriesAChargedClod()
    {
        var sim = BotDuel.BuildArena("plain_close");
        var me = sim.SecondaryPlayers[0].Player;
        var bot = new PivotBot();
        // Isolate the defensive decision, leaving all sensing and input filters live.
        foreach (var m in bot.Maneuvers)
            if (m is not (ApexParry or ApexClodDodge)) bot.Disabled.Add(m.Name);
        for (int f = 0; f < 35; f++) sim.Step(default, bot.Poll(sim, f));
        var shot = new LobbedAreaProjectile(me.Body.Position + new Vector2(-135f, -14f),
            new Vector2(450f, -24f), 5, TileType.Dirt, 9991, sim.Player.Faction, charged: 1)
            { Team = sim.Player.Team };
        sim.SpawnEntity(shot);
        float hp = me.Health;
        bool tracked = false;
        for (int i = 0; i < 32; i++)
        {
            var input = bot.Poll(sim, 35 + i);
            if (i < ApexSense.ReactionFrames) Assert.Null(bot.Sense.IncomingProj);
            tracked |= bot.Sense.IncomingProj == shot;
            sim.Step(default, input);
        }
        Assert.True(tracked);
        Assert.True(me.Combat.LastParryFrame >= 35);
        Assert.Equal(hp, me.Health);
    }
}
