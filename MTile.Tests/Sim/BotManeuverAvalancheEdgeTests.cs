using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// AvalancheEdgePushManeuver (Net/Bot/Maneuvers/AvalancheEdgePushManeuver.cs):
// verifies raw-PlayerInput avalanche launches forcing opponents off-stage on `island`,
// edge-guarding off-stage recoveries, corner wall-pins off-void, melee/rush safety guards,
// and live integration in ApexIsland.
public class BotManeuverAvalancheEdgeTests(ITestOutputHelper output)
{
    private const float T = Chunk.TileSize;

    private static Simulation IslandSim()
        => new(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));

    // Find the outermost solid column on `side` (-1 left, +1 right) at the main island's surface.
    private static (int rimCol, int surfRow) MainIslandRim(Simulation sim, int side)
    {
        var p = sim.Player.Body.Position;
        int gx = (int)MathF.Floor(p.X / T);
        int gy = (int)MathF.Floor(p.Y / T) + 2;
        while (sim.Chunks.GetCellState(gx, gy) != TileState.Solid && gy < 80) gy++;
        while (sim.Chunks.GetCellState(gx, gy - 1) == TileState.Solid) gy--;
        while (sim.Chunks.GetCellState(gx + side, gy) == TileState.Solid) gx += side;
        return (gx, gy);
    }

    private static Vector2 StandOn(int col, int surfRow)
        => new(col * T + T * 0.5f, surfRow * T - 21f);

    [Theory]
    [InlineData(1, 5, 7)]
    [InlineData(1, 8, 8)]
    [InlineData(-1, 6, 7)]
    public void Island_OpponentNearRim_LaunchesAvalancheAndForcesOffStage(int rimSide, int rimBackTiles, int botGapTiles)
    {
        var sim = IslandSim();
        var (rimCol, surfRow) = MainIslandRim(sim, rimSide);
        int p1Col = rimCol - rimSide * rimBackTiles;
        int p2Col = p1Col  - rimSide * botGapTiles;
        sim.Player.Body.Position = StandOn(p1Col, surfRow);
        sim.SecondaryPlayers[0].Player.Body.Position = StandOn(p2Col, surfRow);

        // Settle both players onto the surface before starting the maneuver.
        for (int f = 0; f < 25; f++) sim.Step(default, default);

        var m = new AvalancheEdgePushManeuver();
        var bot = BotArena.Only(m);
        bool sawBall = false, p1OffStage = false;
        int p1VoidKos = 0, p2Deaths = 0;
        sim.OnPlayerKo += (idx, pos) =>
        {
            if (idx == 0 && pos.Y > sim.VoidY) p1VoidKos++;
            if (idx == 1) p2Deaths++;
        };

        float p1StartX = sim.Player.Body.Position.X;
        float maxOutward = 0f;
        for (int f = 0; f < 360; f++)
        {
            var input = bot.Poll(sim, f);
            sim.Step(default, input);
            if (sim.Entities.OfType<MassBall>().Any(b => !b.IsDead && !b.Crystal))
                sawBall = true;
            float outward = (sim.Player.Body.Position.X - p1StartX) * rimSide;
            if (outward > maxOutward) maxOutward = outward;
            if (!VoidGuard.OverFloor(new BotView { Sim = sim }, sim.Player.Body.Position.X, sim.Player.Body.Position.Y))
                p1OffStage = true;
        }

        output.WriteLine($"side={rimSide} rimBack={rimBackTiles} gap={botGapTiles}: fired={m.Fired}@{m.FiredFrame} edgePushes={m.EdgePushes} edgeGuards={m.EdgeGuards} sawBall={sawBall} maxOutward={maxOutward:F1}px offStage={p1OffStage} p1VoidKos={p1VoidKos} p2Deaths={p2Deaths}");
        Assert.True(m.Fired, "bot should fire AvalancheEdgePushManeuver");
        Assert.True(m.EdgePushes >= 1, "initial launch should be an EdgePush");
        Assert.True(sawBall, "a real MassBall avalanche should spawn via raw PlayerInput");
        Assert.True(p1OffStage || p1VoidKos > 0, $"avalanche should shove opponent off-stage (maxOutward={maxOutward:F1}px)");
        Assert.Equal(0, p2Deaths);
    }

    [Fact]
    public void Island_OffStageOpponent_LaunchesEdgeGuardAvalanche_WithoutSelfDestruct()
    {
        var sim = IslandSim();
        var (rimCol, surfRow) = MainIslandRim(sim, +1);
        var p1 = sim.Player;
        var p2 = sim.SecondaryPlayers[0].Player;
        p2.Body.Position = StandOn(rimCol - 5, surfRow);
        p1.Body.Position = StandOn(rimCol - 1, surfRow);
        for (int f = 0; f < 25; f++) sim.Step(default, default);

        // Place P1 off-stage just past the right rim attempting to recover inward.
        p1.Body.Position = new Vector2((rimCol + 4) * T + T * 0.5f, surfRow * T - 12f);
        p1.Body.Velocity = new Vector2(-20f, -60f);

        var m = new AvalancheEdgePushManeuver();
        var bot = BotArena.Only(m);
        bool sawBall = false;
        int p2Deaths = 0;
        sim.OnPlayerKo += (idx, _) => { if (idx == 1) p2Deaths++; };

        for (int f = 0; f < 240; f++)
        {
            // Keep P1 hovering/recovering off-stage long enough to verify edge-guard trigger.
            if (f < 70 && p1.Body.Position.Y > surfRow * T + 20f)
                p1.Body.Velocity = new Vector2(-10f, -85f);
            var input = bot.Poll(sim, f);
            sim.Step(new PlayerInput { Left = true }, input);
            if (sim.Entities.OfType<MassBall>().Any(b => !b.IsDead && !b.Crystal))
                sawBall = true;
        }

        output.WriteLine($"EdgeGuard: fired={m.Fired}@{m.FiredFrame} mode={m.LastMode} sawBall={sawBall} p2Deaths={p2Deaths}");
        Assert.True(m.Fired, "bot should fire EdgeGuard avalanche toward recovering off-stage opponent");
        Assert.Equal(AvalancheEdgePushManeuver.PushMode.EdgeGuard, m.LastMode);
        Assert.True(sawBall, "EdgeGuard should spawn a real MassBall");
        Assert.Equal(0, p2Deaths);
    }

    [Fact]
    public void NonVoid_WallPocket_LaunchesWallPinAvalanche_AndDealsCrushDamage()
    {
        var rows = new List<string>();
        for (int y = 0; y < 20; y++)
        {
            var sb = new StringBuilder();
            for (int x = 0; x < 40; x++)
                sb.Append(y >= 8 || x < 3 || x >= 37 || (x >= 28 && y <= 3 && y >= 2) ? 'X' : 'O');
            rows.Add(sb.ToString());
        }
        var terrain = BotArena.FromAscii(string.Join("\n", rows));
        var p1 = new Vector2(363f - PlayerCharacter.Radius - 10f, BotArena.FloorBodyY);
        var p2 = p1 - new Vector2(9f * T, 0f);

        var m = new AvalancheEdgePushManeuver();
        var r = BotArena.Fight(terrain, p1, p2, 220, BotArena.Only(m));
        output.WriteLine($"WallPin: fired={m.Fired}@{m.FiredFrame} mode={m.LastMode} {r.Summary()}");

        Assert.True(m.Fired, "should launch WallPin avalanche in a roofed wall pocket");
        Assert.Equal(AvalancheEdgePushManeuver.PushMode.WallPin, m.LastMode);
        Assert.True(r.DamageToP1 >= 0.5f, $"expected pin/crush damage (dealt {r.DamageToP1:F2})");
        Assert.Equal(0f, r.DamageToP2);
    }

    [Fact]
    public void PointBlankMelee_DoesNotStartAvalanche()
    {
        var sim = IslandSim();
        var (rimCol, surfRow) = MainIslandRim(sim, +1);
        sim.Player.Body.Position = StandOn(rimCol - 4, surfRow);
        sim.SecondaryPlayers[0].Player.Body.Position = StandOn(rimCol - 7, surfRow); // 3 tiles away -> melee range!
        for (int f = 0; f < 25; f++) sim.Step(default, default);

        var m = new AvalancheEdgePushManeuver();
        var bot = BotArena.Only(m);
        for (int f = 0; f < 90; f++) sim.Step(default, bot.Poll(sim, f));

        Assert.False(m.Fired, "should not charge an avalanche at point-blank melee range");
    }

    [Fact]
    public void RushedMidCharge_CancelsSafelyWithoutSpawningBall()
    {
        var sim = IslandSim();
        var (rimCol, surfRow) = MainIslandRim(sim, +1);
        sim.Player.Body.Position = StandOn(rimCol - 6, surfRow);
        sim.SecondaryPlayers[0].Player.Body.Position = StandOn(rimCol - 12, surfRow);
        for (int f = 0; f < 25; f++) sim.Step(default, default);

        var m = new AvalancheEdgePushManeuver();
        var bot = BotArena.Only(m);
        bool sawBall = false;
        for (int f = 0; f < 100; f++)
        {
            // P1 rushes straight at P2 right after charge starts.
            var p1In = f >= 4 ? new PlayerInput { Left = true } : default;
            sim.Step(p1In, bot.Poll(sim, f));
            if (sim.Entities.OfType<MassBall>().Any()) sawBall = true;
        }
        output.WriteLine($"Rushed cancel: fired={m.Fired}, cancelled={m.Cancelled}, sawBall={sawBall}");
        Assert.True(m.Cancelled > 0, "should cancel cleanly when rushed mid-charge");
        Assert.False(m.Fired);
        Assert.False(sawBall);
    }

    [Fact]
    public void ApexIsland_UsesAvalancheAndKeepsSelfSafe()
    {
        var sim = IslandSim();
        var (rimCol, surfRow) = MainIslandRim(sim, +1);
        sim.Player.Body.Position = StandOn(rimCol - 6, surfRow);
        sim.SecondaryPlayers[0].Player.Body.Position = StandOn(rimCol - 16, surfRow);   // 10 tiles out: outside stab reach, prime avalanche band
        for (int f = 0; f < 25; f++) sim.Step(default, default);

        var apex = new ApexBot(seed: 7, selfIndex: 0, voidAware: true);
        // Disable clods so we exercise ApexIsland's avalanche edge-push directly in its full brain.
        apex.Set("clod", false);
        int p1VoidKos = 0, p2Deaths = 0;
        sim.OnPlayerKo += (idx, pos) =>
        {
            if (idx == 0 && pos.Y > sim.VoidY) p1VoidKos++;
            if (idx == 1) p2Deaths++;
        };
        for (int f = 0; f < 420; f++)
            sim.Step(default, apex.Poll(sim, f));

        var av = apex.Maneuvers.OfType<AvalancheEdgePushManeuver>().Single();
        output.WriteLine($"ApexIsland: starts={apex.Starts.GetValueOrDefault(av.Name)} fired={av.FireCount} edgePushes={av.EdgePushes} p1VoidKos={p1VoidKos} p2Deaths={p2Deaths}");
        Assert.True(av.FireCount > 0, "ApexIsland should fire AvalancheEdgePushManeuver against a rim-pinned opponent");
        Assert.True(p1VoidKos > 0, "ApexIsland should score a void ring-out");
        Assert.Equal(0, p2Deaths);
    }
}
