using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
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
        return new Duel { Sim = sim, P1 = sim.Player, P2 = p2, Bot = new ApexBot(seed: 7, selfIndex: 0) { Plants = true } };   // planting is off by default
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

    [Fact]
    public void ApexGrab_UsesLungeReachToCatchGuardingOpponentAndThrow()
    {
        var d = Make(gap: 4);   // 4 tiles ≈ 44 px — outside static grab reach, inside lunge reach
        // Let both players land on the ground first so P1 can raise guard cleanly.
        for (int f = 0; f < 25; f++)
            d.Sim.Step(new PlayerInput { MouseWorldPosition = d.P2.Body.Position },
                       new PlayerInput { MouseWorldPosition = d.P1.Body.Position });
        bool sawGrab = false, sawGrabbed = false, sawThrown = false;
        for (int f = 0; f < 140; f++)
        {
            var guardInput = new PlayerInput { Shift = true, MouseWorldPosition = d.P2.Body.Position };
            d.Sim.Step(guardInput, d.Bot.Poll(d.Sim, d.Frame++));
            if (d.P2.CurrentActionName == nameof(GrabAction)) sawGrab = true;
            if (d.P1.Combat.GrabbedActive) sawGrabbed = true;
            if (d.P1.Combat.Thrown) sawThrown = true;
        }
        int starts = d.Bot.Starts.GetValueOrDefault("ApexGrab");
        string allStarts = string.Join(", ", d.Bot.Starts.Select(kv => $"{kv.Key}={kv.Value}"));
        output.WriteLine($"ApexGrab starts={starts} [{allStarts}], sawGrab={sawGrab}, sawGrabbed={sawGrabbed}, sawThrown={sawThrown}, P1 hp={d.P1.Health:F2}, gap={MathF.Abs(d.P2.Body.Position.X - d.P1.Body.Position.X):F1}, p1Act={d.P1.CurrentActionName}, senseGuard={d.Bot.Sense.TargetGuarding}");
        Assert.True(starts > 0 && sawGrab, "Apex should initiate ApexGrab against a guarding opponent in lunge range.");
        Assert.True(sawGrabbed, "Apex's lunge grab should catch the guarding opponent.");
        Assert.True(sawThrown, "Apex should throw the grabbed opponent.");
    }

    [Fact]
    public void ApexGrab_UsedInLiveDuelVsBrawler()
    {
        var sim  = BotDuel.BuildArena("hall_close");
        var apex = new ApexBot(seed: 7, selfIndex: 0);
        var opp  = BotDuel.Brawler(-1, 8);
        int latches = 0;
        bool wasGrabbed = false;
        for (int f = 0; f < 1800; f++)
        {
            var ia = opp.Poll(sim, f);
            var ib = apex.Poll(sim, f);
            sim.Step(ia, ib);
            bool grabbed = sim.Player.Combat.GrabbedActive;
            if (grabbed && !wasGrabbed) latches++;
            wasGrabbed = grabbed;
        }
        int starts = apex.Starts.GetValueOrDefault("ApexGrab");
        float dealt = apex.Dealt.GetValueOrDefault("ApexGrab");
        string allStarts = string.Join(", ", apex.Starts.Select(kv => $"{kv.Key}={kv.Value}"));
        output.WriteLine($"hall_close vs Brawler: ApexGrab starts={starts} [{allStarts}], latches={latches}, credited dmg={dealt:F2}, P1 dmg={sim.Player.Combat.DamageTaken:F2}, Apex dmg={sim.SecondaryPlayers[0].Player.Combat.DamageTaken:F2}");
        Assert.True(starts > 0, "Apex should actively attempt grabs in close combat vs Brawler.");
    }

    [Fact]
    public void ApexClodThrow_PeelsAndThrowsClodToHitMidRangeOpponent()
    {
        var d = Make(gap: 14);   // ~154 px — clean mid/long clod-throw range on dirt
        for (int f = 0; f < 25; f++)
            d.Sim.Step(new PlayerInput { MouseWorldPosition = d.P2.Body.Position },
                       new PlayerInput { MouseWorldPosition = d.P1.Body.Position });

        bool sawBlockGrab = false, sawProjectile = false;
        float hpBefore = d.P1.Health;
        for (int f = 0; f < 200; f++)
        {
            d.Sim.Step(default, d.Bot.Poll(d.Sim, d.Frame++));
            if (d.P2.CurrentActionName == nameof(BlockGrabAction)) sawBlockGrab = true;
            if (d.Sim.Entities.OfType<LobbedAreaProjectile>().Any(p => !p.IsDead && !p.Tracking))
                sawProjectile = true;
        }
        int starts = d.Bot.Starts.GetValueOrDefault("ApexClodThrow");
        float dealt = hpBefore - d.P1.Health;
        string allStarts = string.Join(", ", d.Bot.Starts.Select(kv => $"{kv.Key}={kv.Value}"));
        output.WriteLine($"ApexClodThrow starts={starts} [{allStarts}], sawBlockGrab={sawBlockGrab}, sawProjectile={sawProjectile}, P1 dmg={dealt:F2}");
        Assert.True(starts > 0 && sawBlockGrab, "Apex should initiate ApexClodThrow against a mid-range opponent.");
        Assert.True(sawProjectile, "Apex should successfully peel and release a LobbedAreaProjectile.");
        Assert.True(dealt > 0.3f, $"Thrown clod should deal meaningful damage (dealt {dealt:F2} HP).");
    }

    [Fact]
    public void ApexBlockCharge_ChargesSurfaceTileAndThrowsChargedClod()
    {
        var d = Make(gap: 17);   // ~187 px — safe long range on dirt
        for (int f = 0; f < 25; f++)
            d.Sim.Step(new PlayerInput { MouseWorldPosition = d.P2.Body.Position },
                       new PlayerInput { MouseWorldPosition = d.P1.Body.Position });

        bool sawChargedTile = false, sawChargedClod = false;
        for (int f = 0; f < 420; f++)
        {
            d.Sim.Step(default, d.Bot.Poll(d.Sim, d.Frame++));
            if (d.Sim.Chunks.Charge.Count > 0) sawChargedTile = true;
            if (d.Sim.Entities.OfType<LobbedAreaProjectile>().Any(p => !p.IsDead && p.ChargedBlocks > 0))
                sawChargedClod = true;
        }
        int chargeStarts = d.Bot.Starts.GetValueOrDefault("ApexBlockCharge");
        int clodStarts   = d.Bot.Starts.GetValueOrDefault("ApexClodThrow");
        output.WriteLine($"ApexBlockCharge starts={chargeStarts}, ClodThrow starts={clodStarts}, sawChargedTile={sawChargedTile}, sawChargedClod={sawChargedClod}, P1 dmg={d.P1.Combat.DamageTaken:F2}");
        Assert.True(chargeStarts > 0 && sawChargedTile, "ApexBlockCharge should charge a surface tile at safe range.");
        Assert.True(sawChargedClod, "ApexClodThrow should harvest and throw the charged tile as a charged clod.");
    }

    [Fact]
    public void ApexParry_HoldsThroughTerrainContactClodSplashForPerfectParry()
    {
        var d = Make(gap: 14);
        for (int f = 0; f < 25; f++)
            d.Sim.Step(new PlayerInput { MouseWorldPosition = d.P2.Body.Position },
                       new PlayerInput { MouseWorldPosition = d.P1.Body.Position });

        // Spawn a plain opposing clod that lands on the floor 22 px in front of Apex after ~12f.
        var spawn = d.P2.Body.Position + new Vector2(-140f, -24f);
        var clod  = new LobbedAreaProjectile(spawn, new Vector2(600f, 35f), budget: 5, TileType.Dirt,
                                             hitId: 9991, owner: d.P1.Faction) { Team = d.P1.Team };
        d.Sim.SpawnEntity(clod);

        float hpBefore = d.P2.Health;
        bool sawCharged = false;
        for (int f = 0; f < 40; f++)
        {
            d.Sim.Step(default, d.Bot.Poll(d.Sim, d.Frame++));
            if (d.P2.Combat.GuardCharged) sawCharged = true;
        }
        output.WriteLine($"Apex hp {hpBefore:F2}->{d.P2.Health:F2}, guardCharged={sawCharged}, parryStarts={d.Bot.Starts.GetValueOrDefault("ApexParry")}");
        Assert.Equal(hpBefore, d.P2.Health);
        Assert.True(sawCharged, "ApexParry should hold through the terrain-contact detonation frame and perfect-parry the clod splash.");
    }

    [Fact]
    public void ApexTntReact_EvadesTickingTntExplosive_TakesZeroDamage()
    {
        var d = Make(gap: 16);
        for (int f = 0; f < 25; f++)
            d.Sim.Step(new PlayerInput { MouseWorldPosition = d.P2.Body.Position },
                       new PlayerInput { MouseWorldPosition = d.P1.Body.Position });

        // Drop a charged TNT right next to Apex with a 1.4 s fuse remaining.
        var tnt = new TntExplosive(d.P2.Body.Position + new Vector2(-18f, -10f), Vector2.Zero,
                                   hitId: 9992, charge: 0.8f, ownerId: d.P1.Id, fuseSeconds: 1.4f);
        d.Sim.SpawnEntity(tnt);

        float hpBefore = d.P2.Health;
        bool detonated = false;
        for (int f = 0; f < 130; f++)
        {
            d.Sim.Step(default, d.Bot.Poll(d.Sim, d.Frame++));
            if (tnt.Detonated || tnt.IsDead) detonated = true;
        }
        var tntReact = d.Bot.Maneuvers.OfType<ApexTntReact>().Single();
        output.WriteLine($"TNT evade: hp {hpBefore:F2}->{d.P2.Health:F2}, detonated={detonated}, evades={tntReact.Evades}, bats={tntReact.Bats}");
        Assert.True(detonated, "TNT should have detonated within the window");
        Assert.True(tntReact.Evades > 0, "ApexTntReact should actively evade the pulsing TNT");
        Assert.Equal(hpBefore, d.P2.Health);
    }
}
