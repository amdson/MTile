using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

public class ParagonBotTests(ITestOutputHelper output)
{
    private static Simulation BuildStage(string name) => name == "plain_close"
        ? BotDuel.BuildArena("plain_close")
        : new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get(name));

    [Fact]
    public void Paragon_IsDeterministic_AndObeys14ButtonHumanRateCap()
    {
        var simA = BuildStage("island");
        var simB = BuildStage("island");
        var pA   = new ParagonBot(seed: 7, selfIndex: -1);
        var oppA = ApexBot.Create(0, 8);
        var pB   = new ParagonBot(seed: 7, selfIndex: -1);
        var oppB = ApexBot.Create(0, 8);

        var lastPress = new int[16];
        Array.Fill(lastPress, -100);
        PlayerInput prev = default;
        int totalEdges = 0;

        for (int f = 0; f < 1800; f++)
        {
            var inA = pA.Poll(simA, f);
            var inB = pB.Poll(simB, f);
            Assert.Equal(inA, inB);

            CheckButton(0,  inA.Left,       prev.Left,       f, lastPress, ref totalEdges);
            CheckButton(1,  inA.Right,      prev.Right,      f, lastPress, ref totalEdges);
            CheckButton(2,  inA.Up,         prev.Up,         f, lastPress, ref totalEdges);
            CheckButton(3,  inA.Down,       prev.Down,       f, lastPress, ref totalEdges);
            CheckButton(4,  inA.Space,      prev.Space,      f, lastPress, ref totalEdges);
            CheckButton(5,  inA.Shift,      prev.Shift,      f, lastPress, ref totalEdges);
            CheckButton(6,  inA.LeftClick,  prev.LeftClick,  f, lastPress, ref totalEdges);
            CheckButton(7,  inA.RightClick, prev.RightClick, f, lastPress, ref totalEdges);
            CheckButton(8,  inA.F,          prev.F,          f, lastPress, ref totalEdges);
            CheckButton(9,  inA.R,          prev.R,          f, lastPress, ref totalEdges);
            CheckButton(10, inA.P,          prev.P,          f, lastPress, ref totalEdges);
            CheckButton(11, inA.Num1,       prev.Num1,       f, lastPress, ref totalEdges);
            CheckButton(12, inA.Num2,       prev.Num2,       f, lastPress, ref totalEdges);
            CheckButton(13, inA.Num3,       prev.Num3,       f, lastPress, ref totalEdges);
            CheckButton(14, inA.Num4,       prev.Num4,       f, lastPress, ref totalEdges);
            CheckButton(15, inA.Num5,       prev.Num5,       f, lastPress, ref totalEdges);
            prev = inA;

            simA.Step(inA, oppA.Poll(simA, f));
            simB.Step(inB, oppB.Poll(simB, f));
            if (f % 180 == 0) Assert.Equal(simA.Checksum(), simB.Checksum());
        }

        Assert.Equal(simA.Checksum(), simB.Checksum());
        Assert.True(totalEdges > 20, $"Expected active play, got {totalEdges} press edges");
        output.WriteLine($"Determinism & rate cap verified over 1800f ({totalEdges} edges): " +
                         $"melee={pA.UsesMelee} aerial={pA.UsesAerial} grab={pA.UsesGrab} " +
                         $"strip={pA.UsesCrystalStrip} wall={pA.UsesWallTrap} wave={pA.UsesWave} clod={pA.UsesClod} breach={pA.UsesBreach}");
    }

    [Fact]
    public void Paragon_DisplaysDiversePlay_AcrossMultipleTacticalFamilies()
    {
        int melee = 0, aerial = 0, grab = 0, strip = 0, wall = 0, wave = 0, clod = 0, breach = 0;
        var matchups = new (string arena, Func<IRemoteInputSource> opp)[]
        {
            ("island",           () => ApexBot.Create(0, 12)),
            ("fractured_island", () => PivotBot.Create(0, 14)),
            ("plain_close",      () => AstraBot.Create(0, 16)),
        };

        foreach (var (arena, mkOpp) in matchups)
        {
            var sim = BuildStage(arena);
            var p   = new ParagonBot(seed: 11, selfIndex: -1);
            var opp = mkOpp();
            for (int f = 0; f < 2400; f++)
                sim.Step(p.Poll(sim, f), opp.Poll(sim, f));

            melee  += p.UsesMelee;
            aerial += p.UsesAerial;
            grab   += p.UsesGrab;
            strip  += p.UsesCrystalStrip;
            wall   += p.UsesWallTrap;
            wave   += p.UsesWave;
            clod   += p.UsesClod;
            breach += p.UsesBreach;
        }

        output.WriteLine($"Diversity across 3 arenas: melee={melee}, aerial={aerial}, grab={grab}, " +
                         $"crystalStrip={strip}, wallTrap={wall}, wave={wave}, clod={clod}, breach={breach}");

        int activeFamilies = 0;
        if (melee > 0)  activeFamilies++;
        if (aerial > 0) activeFamilies++;
        if (grab > 0)   activeFamilies++;
        if (strip > 0)  activeFamilies++;
        if (wall > 0)   activeFamilies++;
        if (wave > 0)   activeFamilies++;
        if (clod > 0)   activeFamilies++;
        Assert.True(activeFamilies >= 6, $"Expected >= 6 distinct tactical families used, got {activeFamilies}");
        Assert.True(strip > 0, "Expected Paragon to use crystal spike strips");
        Assert.True(wave > 0,  "Expected Paragon to launch crystal/foam waves");
        Assert.True(grab > 0,  "Expected Paragon to use grab-throws");
    }

    // Hurt, with the opponent far off and doing nothing: it stops and eats the ground.
    // `master`: through the ladder wrapper, which is how the game runs it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paragon_Heals_WhenHurtAndLeftAlone(bool master)
    {
        var sim = BuildStage("plain_close");
        IRemoteInputSource p = master ? BotDifficultyLadder.Create(BotDifficulty.Master, -1, 3) : new ParagonBot(seed: 3, selfIndex: -1);
        sim.Step(default, default);
        sim.Player.Health = 1.5f;
        float peak = 0f;
        for (int f = 0; f < 360; f++)
        {
            sim.Step(p.Poll(sim, f), default);
            peak = MathF.Max(peak, sim.Player.Health);
        }
        output.WriteLine($"peak hp {peak}");
        Assert.True(peak > 2.3f, $"should have healed, peak {peak}");
    }

    // An opponent who crouches down to heal within its reach does not get to finish, shield or not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Paragon_BreaksUpAHeal(bool shield)
    {
        var sim = BuildStage("plain_close");
        var p   = new ParagonBot(seed: 3, selfIndex: -1);
        var foe = sim.SecondaryPlayers[0].Player;
        sim.Step(default, default);
        foe.Health = 1.5f;
        bool down = false;
        int  start = -1;
        float hp = foe.Health;
        for (int f = 0; f < 900 && foe.Combat.DamageTaken >= 0f; f++)
        {
            down |= MathF.Abs(foe.Body.Position.X - sim.Player.Body.Position.X) < 170f;
            if (down && start < 0) start = f;
            sim.Step(p.Poll(sim, f), new PlayerInput { Down = down, Shift = down && shield, MouseWorldPosition = sim.Player.Body.Position });
            if (foe.Health > hp + 2f) break;      // knocked out, back on a new life
            Assert.True(foe.Health <= hp + 0.01f, $"healed at frame {f} (down since {start}): {hp} -> {foe.Health}");
            hp = foe.Health;
            if (start >= 0 && f > start + 240) break;
        }
        Assert.True(start >= 0, "precondition: Paragon closed in");
        output.WriteLine($"down at {start}, foe hp {hp}");
    }

    private static void CheckButton(int idx, bool now, bool prev, int frame, int[] lastPress, ref int edges)
    {
        if (!now || prev) return;
        Assert.True(frame - lastPress[idx] >= 5,
            $"Button {idx} pressed too rapidly: frame {frame} after {lastPress[idx]} (min 5f)");
        lastPress[idx] = frame;
        edges++;
    }
}
