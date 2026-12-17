using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// The 'group_d_show' / 'group_d_water' QA showcase stages (Stages/GroupDShowStage.cs).
public class TerrainGroupDShowTests
{
    private static Simulation NewSim(string stage = "group_d_show", bool spawnP2 = true)
        => new(new GameConfig { SpawnSecondPlayer = spawnP2 }, Stages.Get(stage));

    [Fact]
    public void ShowcaseStages_RegisterAndSpawnCleanly()
    {
        var show = Stages.Get("group_d_show");
        var water = Stages.Get("group_d_water");
        Assert.Equal("group_d_show", show.Name);
        Assert.Equal("group_d_water", water.Name);
        Assert.True(show.IdleSecondary);
        Assert.NotNull(show.Backdrop);
        Assert.NotNull(show.Markers);
        Assert.True(show.Markers.Count >= 5);

        foreach (var name in new[] { "group_d_show", "group_d_water" })
        {
            var sim = NewSim(name);
            for (int i = 0; i < 60; i++) sim.Step(default, default);
            Assert.True(sim.Player.IsAlive);
            Assert.Single(sim.SecondaryPlayers);
            Assert.True(sim.SecondaryPlayers[0].Player.IsAlive);
            Assert.True(MathF.Abs(sim.Player.Body.Velocity.Y) < 5f);
            Assert.True(MathF.Abs(sim.SecondaryPlayers[0].Player.Body.Velocity.Y) < 5f);
        }
    }

    [Fact]
    public void AllFiveStations_HaveExpectedLayersWaterAndWaterfall()
    {
        var sim = NewSim("group_d_show");
        var c = sim.Chunks;

        // Station 1: +1 Leaves walk-through hedge, -1 Wood oak trunk, overhanging +1 leaves over P2.
        Assert.True(c.IsSolidCell(20, 40, TileZLayer.Foreground));
        Assert.False(c.IsSolidCell(20, 40, TileZLayer.Mid));
        Assert.True(c.IsSolidCell(34, 38, TileZLayer.Background));
        Assert.Equal(TileType.Wood, c.GetCellType(34, 38, TileZLayer.Background));
        Assert.True(c.IsSolidCell(38, 38, TileZLayer.Foreground));
        Assert.Equal(TileType.Leaves, c.GetCellType(38, 38, TileZLayer.Foreground));

        // Station 2: -1 Wood trunks + 0 Planks decks and canopy bridge.
        Assert.True(c.IsSolidCell(49, 38, TileZLayer.Background));
        Assert.True(c.IsSolidCell(55, 36, TileZLayer.Background));
        Assert.Equal(TileType.Planks, c.GetCellType(58, 34, TileZLayer.Mid));
        Assert.Equal(TileType.Planks, c.GetCellType(72, 30, TileZLayer.Mid));
        Assert.Equal(TileType.Planks, c.GetCellType(80, 27, TileZLayer.Mid));

        // Station 3: Full 3-layer stack, Leaves-over-Stone, and bare -1 Wood back-wall.
        Assert.True(c.IsSolidCell(92, 40, TileZLayer.Foreground));
        Assert.True(c.IsSolidCell(92, 40, TileZLayer.Mid));
        Assert.True(c.IsSolidCell(92, 40, TileZLayer.Background));
        Assert.Equal(TileType.Leaves, c.GetCellType(92, 40, TileZLayer.Foreground));
        Assert.Equal(TileType.Dirt,   c.GetCellType(92, 40, TileZLayer.Mid));
        Assert.Equal(TileType.Wood,   c.GetCellType(92, 40, TileZLayer.Background));

        Assert.True(c.IsSolidCell(99, 40, TileZLayer.Foreground));
        Assert.Equal(TileType.Stone, c.GetCellType(99, 40, TileZLayer.Mid));

        Assert.False(c.IsSolidCell(109, 39, TileZLayer.Mid));
        Assert.True(c.IsSolidCell(109, 39, TileZLayer.Background));
        Assert.Equal(TileType.Wood, c.GetCellType(109, 39, TileZLayer.Background));

        // Station 4: Deep swim basin, stepped bed, submerged trunk, and dry far bank.
        Assert.True(Fluid.IsSource(c.GetCellFluid(138, 43)));
        Assert.True(Fluid.IsSource(c.GetCellFluid(138, 51)));
        Assert.True(c.IsSolidCell(138, 52, TileZLayer.Mid));
        Assert.True(c.IsSolidCell(156, 44, TileZLayer.Background));
        Assert.True(Fluid.IsSource(c.GetCellFluid(156, 44)));
        Assert.True(c.IsSolidCell(164, 42, TileZLayer.Mid));
        Assert.Equal(Fluid.None, c.GetCellFluid(164, 41));

        // Station 5: Waterfall source on cliff + active falling curtain into catch pool on frame 0.
        Assert.True(Fluid.IsSource(c.GetCellFluid(191, 28)));
        for (int y = 30; y <= 42; y++)
            Assert.True(c.GetCellFluid(185, y) != Fluid.None, $"waterfall cell (185,{y}) should be wet");

        // Stepping further should keep the dry divider bank dry (waterfall must not flood Station 4).
        for (int i = 0; i < 120; i++) sim.Step(default, default);
        Assert.Equal(Fluid.None, c.GetCellFluid(164, 41));
        Assert.Equal(Fluid.None, c.GetCellFluid(167, 41));
    }

    [Fact]
    public void GroupDShow_IsDeterministicAcrossSnapshotsAndFreshBuilds()
    {
        var a = NewSim("group_d_show");
        var b = NewSim("group_d_show");
        Assert.Equal(a.Chunks.TerrainHash, b.Chunks.TerrainHash);

        var runRight = new PlayerInput { Right = true, Shift = true };
        for (int f = 0; f < 40; f++) a.Step(runRight, default);
        var snap = a.Snapshot();

        var live = new List<string>();
        for (int f = 0; f < 60; f++)
        {
            a.Step(runRight, default);
            live.Add($"{a.Chunks.TerrainHash}:{BitConverter.SingleToInt32Bits(a.Player.Body.Position.X)}:{BitConverter.SingleToInt32Bits(a.Player.Body.Position.Y)}:{a.Player.CurrentStateName}");
        }

        a.Restore(snap);
        for (int f = 0; f < 60; f++)
        {
            a.Step(runRight, default);
            var got = $"{a.Chunks.TerrainHash}:{BitConverter.SingleToInt32Bits(a.Player.Body.Position.X)}:{BitConverter.SingleToInt32Bits(a.Player.Body.Position.Y)}:{a.Player.CurrentStateName}";
            Assert.Equal(live[f], got);
        }
    }
}
