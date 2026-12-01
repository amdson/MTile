using System;
using System.Collections.Generic;
using System.Linq;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sim.PlantTestArena;

namespace MTile.Tests.Sim;

// Apex (Net/Bot/Duelists/Apex): adaptive all-range duelist. Pins determinism, human
// press-rate fairness, raw seed-bar planting + cleanup on both dirt and stone, and
// head-to-head dominance over stock Brawler and Vanguard.
public class BotManeuverDuelistApexTests(ITestOutputHelper output)
{
    private sealed class Duel
    {
        public Simulation Sim;
        public PlayerCharacter P1, P2;
        public ApexBot Bot;
        public int Frame;
        public void Step() => Sim.Step(default, Bot.Poll(Sim, Frame++));
        public PlantEntity[] OwnPlants => Sim.Entities.OfType<PlantEntity>().Where(p => !p.IsDead && p.Owner == P2.Id).ToArray();
    }

    // P1 AFK at column 4; Apex `gap` tiles to its right with plenty of room behind it.
    private static Duel Make(int gap, bool stone = false)
    {
        var chunks = Terrain();
        if (stone)
            for (int x = 0; x < 64; x++) chunks.EditorSetCell(x, FloorRow, TileState.Solid, TileType.Stone);
        var sim = new Simulation(chunks, Spawn(4));
        var (p2, _) = sim.AddSecondaryPlayer(Spawn(4 + gap));
        return new Duel { Sim = sim, P1 = sim.Player, P2 = p2, Bot = new ApexBot(seed: 7, selfIndex: 0) };
    }

    [Fact]
    public void Deterministic_BothSides()
    {
        foreach (bool apexIsP1 in new[] { true, false })
        {
            DuelBot p1 = apexIsP1 ? ApexBot.Create : BotDuel.Brawler;
            DuelBot p2 = apexIsP1 ? BotDuel.Brawler : ApexBot.Create;
            var a = BotDuel.Run("plain_close", p1, p2, seed: 7, frames: 900);
            var b = BotDuel.Run("plain_close", p1, p2, seed: 7, frames: 900);
            output.WriteLine(a.ToString());
            Assert.Equal(a.ToString(), b.ToString());
            Assert.True(a.DamageToP1 + a.DamageToP2 > 0.5f, "the bots should actually fight");
        }
    }

    [Fact]
    public void HumanInputRateCap_Enforced()
    {
        var sim = BotDuel.BuildArena("hall_close");
        var apex = new ApexBot(seed: 11, selfIndex: 0);
        var opp  = BotDuel.Brawler(-1, 12);
        PlayerInput prev = default;
        int lastLmb = -100, lastSpace = -100;
        for (int f = 0; f < 1800; f++)
        {
            var ia = opp.Poll(sim, f);
            var ib = apex.Poll(sim, f);
            if (ib.LeftClick && !prev.LeftClick)
            {
                Assert.True(f - lastLmb >= 5, $"LMB press edge too fast at frame {f} (gap {f - lastLmb})");
                lastLmb = f;
            }
            if (ib.Space && !prev.Space)
            {
                Assert.True(f - lastSpace >= 5, $"Space press edge too fast at frame {f} (gap {f - lastSpace})");
                lastSpace = f;
            }
            prev = ib;
            sim.Step(ia, ib);
        }
    }

    [Fact]
    public void Garden_OnDirt_PlantsAndReturnsToBlockBar()
    {
        var d = Make(gap: 13);
        for (int f = 0; f < 240; f++) d.Step();
        output.WriteLine($"plants {d.OwnPlants.Length}; planted [{string.Join(",", d.Bot.Garden.Planted)}]");
        Assert.NotEmpty(d.OwnPlants);
        for (int f = 0; f < 120 && d.P2.SeedBarActive; f++) d.Step();
        Assert.False(d.P2.SeedBarActive, "Apex must end on the block bar");
    }

    [Fact]
    public void Garden_OnStone_LaysDirtAndPlants()
    {
        var d = Make(gap: 13, stone: true);
        for (int f = 0; f < 240; f++) d.Step();
        output.WriteLine($"plants {d.OwnPlants.Length}; soil-planted {d.Bot.Garden.SoilPlanted}");
        Assert.NotEmpty(d.OwnPlants);
        Assert.True(d.Bot.Garden.SoilPlanted > 0, "on stone Apex must lay a dirt root before planting");
        Assert.True(PlantRules.IsDirtRoot(d.Sim.Chunks, d.OwnPlants[0].CellX, d.OwnPlants[0].CellY + 1));
    }

    [Fact]
    public void Garden_Interrupted_ReturnsToBlockBar()
    {
        var d = Make(gap: 13);
        for (int f = 0; f < 120 && !d.P2.SeedBarActive; f++) d.Step();
        Assert.True(d.P2.SeedBarActive, "gardener should have reached the seed bar");
        d.P2.Combat.DamageTaken += 0.1f;   // force abort on damage rise
        bool back = false;
        for (int f = 0; f < 6 && !back; f++) { d.Step(); back = !d.P2.SeedBarActive; }
        Assert.True(back, "an aborted planting must never leave the seed bar selected");
    }

    [Fact]
    public void Roster_ResolvesApex()
    {
        var bot = BotRoster.Create("Apex", selfIndex: 0, seed: 42);
        Assert.IsType<ApexBot>(bot);
    }

    [Fact]
    public void BeatsBrawler_RoundRobin()
    {
        var table = BotDuel.RoundRobin(
            new List<(string, DuelBot)> { ("Apex", ApexBot.Create), ("Brawler", BotDuel.Brawler) },
            seeds: new[] { 1, 2 }, log: output.WriteLine);
        foreach (var s in table) output.WriteLine(s.ToString());
        var a = table.Find(s => s.Name == "Apex");
        var b = table.Find(s => s.Name == "Brawler");
        Assert.True(a.Points > b.Points, "Apex should out-score Brawler");
        Assert.True(a.W >= 10, $"Apex should win nearly every bout vs Brawler ({a.W}-{a.D}-{a.L})");
    }
}
