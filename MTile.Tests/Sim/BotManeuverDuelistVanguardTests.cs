using System;
using System.Linq;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sim.PlantTestArena;

namespace MTile.Tests.Sim;

// Vanguard (Net/Bot/Duelists/Vanguard): Rampart's fort plus a garden. These pin the rules
// the garden follows — it plants through the raw seed-bar gesture, lays its own dirt on
// stone, and never leaves the seed bar selected — not how strong the bot is (that is
// ZzzRosterEval's job, run by hand).
public class BotManeuverDuelistVanguardTests(ITestOutputHelper output)
{
    private sealed class Duel
    {
        public Simulation Sim;
        public PlayerCharacter P1, P2;
        public VanguardBot Bot;
        public int Frame;
        public void Step() => Sim.Step(default, Bot.Poll(Sim, Frame++));
        public SpitterPlant[] Spitters => Sim.Entities.OfType<SpitterPlant>().Where(p => !p.IsDead && p.Owner == P2.Id).ToArray();
    }

    // P1 AFK at column 4; Vanguard `gap` tiles to its right (inside the garden's range).
    private static Duel Make(int gap, bool stone = false)
    {
        var chunks = Terrain();
        if (stone)
            for (int x = 0; x < 64; x++) chunks.EditorSetCell(x, FloorRow, TileState.Solid, TileType.Stone);
        var sim = new Simulation(chunks, Spawn(4));
        var (p2, _) = sim.AddSecondaryPlayer(Spawn(4 + gap));
        return new Duel { Sim = sim, P1 = sim.Player, P2 = p2, Bot = new VanguardBot(seed: 7, selfIndex: 0) { Plants = true } };   // planting is off by default
    }

    [Fact]
    public void Deterministic()
    {
        var a = BotDuel.Run("plain_close", BotDuel.Brawler, VanguardBot.Create, 7, 900);
        var b = BotDuel.Run("plain_close", BotDuel.Brawler, VanguardBot.Create, 7, 900);
        Assert.Equal(a.ToString(), b.ToString());
        Assert.True(a.DamageToP1 + a.DamageToP2 > 0);
    }

    [Fact]
    public void Garden_OnDirt_PlantsASpitterRootedInTheFloor_AndEndsOnTheBlockBar()
    {
        var d = Make(gap: 13);
        for (int f = 0; f < 240; f++) d.Step();
        var live = d.Spitters;
        output.WriteLine($"spitters {live.Length}; planted by kind [{string.Join(",", d.Bot.Garden.Planted)}]");
        Assert.NotEmpty(live);
        Assert.True(PlantRules.IsDirtRoot(d.Sim.Chunks, live[0].CellX, live[0].CellY + 1), "rooted in dirt");
        Assert.Equal(FloorRow - 1, live[0].CellY);
        // Behind the fort: the far side of the bot from the opponent.
        Assert.True(live[0].Body.Position.X > d.P2.Body.Position.X - Ts, "the spitter goes behind the fort");
        for (int f = 0; f < 120 && d.P2.SeedBarActive; f++) d.Step();
        Assert.False(d.P2.SeedBarActive, "the bot must end on the block bar");
    }

    [Fact]
    public void Garden_OnStone_LaysADirtBlock_AndPlantsOnIt()
    {
        var d = Make(gap: 13, stone: true);
        for (int f = 0; f < 240; f++) d.Step();
        var live = d.Spitters;
        output.WriteLine($"spitters {live.Length}; soil-planted {d.Bot.Garden.SoilPlanted}");
        Assert.NotEmpty(live);
        Assert.True(d.Bot.Garden.SoilPlanted > 0);
        // One block above the stone floor: the root is the dirt block the bot placed.
        Assert.Equal(FloorRow - 2, live[0].CellY);
        Assert.True(PlantRules.IsDirtRoot(d.Sim.Chunks, live[0].CellX, live[0].CellY + 1));
    }

    // The seed bar is sticky sim state: with it left on, the spike moat's RMB would plant.
    // Interrupt the script the moment the bar reads "seed"; the brain must bring it back.
    [Fact]
    public void Garden_Interrupted_ReturnsToTheBlockBar()
    {
        var d = Make(gap: 13);
        for (int f = 0; f < 120 && !d.P2.SeedBarActive; f++) d.Step();
        Assert.True(d.P2.SeedBarActive, "the gardener should have reached the seed bar");
        d.P2.Combat.DamageTaken += 0.1f;   // the brain aborts its maneuver on a damage rise
        bool back = false;
        for (int f = 0; f < 6 && !back; f++) { d.Step(); back = !d.P2.SeedBarActive; }
        Assert.True(back, "an aborted planting must not leave the seed bar selected");
    }
}
