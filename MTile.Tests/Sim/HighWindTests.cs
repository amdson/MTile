using System;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// The high wind over the open duel stages (World/HighWind.cs, Stage.WindY). No strengths,
// damages or times are pinned here: they are tuned by feel.
public class HighWindTests(ITestOutputHelper output)
{
    private const float Ts = Chunk.TileSize;

    private static Simulation NewSim(string stage = "island")
        => new(new GameConfig { SpawnSecondPlayer = true }, Stages.Get(stage));

    private static void Put(Simulation g, int x, int y, TileType type)
    {
        var pos = new Point((int)MathF.Floor(x / 16f), (int)MathF.Floor(y / 16f));
        foreach (var c in g.Chunks)
            if (c.ChunkPos == pos)
            {
                c.Tiles[x - pos.X * 16, y - pos.Y * 16].IsSolid = true;
                c.Tiles[x - pos.X * 16, y - pos.Y * 16].Type    = type;
            }
    }

    // A tower topping out `over` rows above the line, with P1 standing on it.
    private static Simulation OnATower(int col, int width, int over, out int topRow)
    {
        var g = NewSim();
        topRow = (int)MathF.Floor(g.WindY / Ts) - over;
        for (int x = col; x < col + width; x++)
            for (int y = topRow; y < topRow + HighWind.RowsUp + over; y++) Put(g, x, y, TileType.Stone);
        g.Player.Body.Position = new Vector2((col + width * 0.5f) * Ts, topRow * Ts - PlayerCharacter.Radius - 2f);
        return g;
    }

    // The garden is checked in GardenStageWorldTests, which can load its level file.
    [Theory]
    [InlineData("island")]
    [InlineData("fractured_island")]
    [InlineData("duel_plain")]
    public void StartsWellOverTheGround(string stage)
    {
        var g = NewSim(stage);
        var p = g.Player.Body.Position;
        int from = (int)MathF.Floor(p.Y / Ts), ground = from;
        while (ground < from + 40 && g.Chunks.GetCellState((int)MathF.Floor(p.X / Ts), ground) != TileState.Solid) ground++;
        Assert.Equal((ground - HighWind.RowsUp) * Ts, g.WindY, 2);
    }

    [Fact]
    public void ARoofedStageHasNone() => Assert.True(float.IsNegativeInfinity(NewSim("duel_hall").WindY));

    [Theory]
    [InlineData(60)]
    [InlineData(96)]
    public void BlowsATowerSitterOff_TowardTheMiddle(int col)
    {
        var g = OnATower(col, 5, over: 3, out _);
        float start = g.Player.Body.Position.X;
        int toMiddle = Math.Sign(g.WindMidX - start);
        int f = 0;
        for (; f < 600 && g.Player.Body.Position.Y < g.WindY; f++) g.Step(default, default);
        output.WriteLine($"col {col}: under the line after {f} frames, moved {g.Player.Body.Position.X - start:F0} px, hp {g.Player.Health}");
        Assert.True(f < 600, "still up there after 10 s");
        Assert.True((g.Player.Body.Position.X - start) * toMiddle > 0f, "it should blow toward the middle, not out over the void");
    }

    [Fact]
    public void LeavesATowerUnderTheLineAlone()
    {
        var g = OnATower(60, 5, over: -4, out _);
        float x = g.Player.Body.Position.X;
        for (int f = 0; f < 300; f++) g.Step(default, default);
        Assert.Equal(g.Player.MaxHealth, g.Player.Health);
        Assert.Equal(0, g.Player.WindFrames);
        Assert.True(MathF.Abs(g.Player.Body.Position.X - x) < 1f);
    }

    // A wall is cover while it lasts, and what players can build doesn't last.
    [Theory]
    [InlineData(TileType.Hardened, true)]
    [InlineData(TileType.Stone, false)]
    public void CoverHoldsUntilTheWindEatsThroughIt(TileType wall, bool holds)
    {
        var g = OnATower(60, 7, over: 3, out int top);
        for (int y = top - 5; y < top; y++) Put(g, 60, y, wall);
        g.Player.Body.Position += new Vector2(Ts, 0f);
        int f = 0;
        for (; f < (holds ? 90 : 600) && g.Player.Body.Position.Y < g.WindY; f++) g.Step(default, default);
        output.WriteLine($"{wall}: {f} frames, hp {g.Player.Health}");
        Assert.Equal(holds, g.Player.Body.Position.Y < g.WindY);
        if (holds) Assert.Equal(g.Player.MaxHealth, g.Player.Health);
    }

    // In the dead centre there is nowhere to be blown to; staying is what hurts.
    [Fact]
    public void Staying_CostsHealth_AndStopsTheHeal()
    {
        var g = OnATower((int)MiddleCol - 3, 7, over: 3, out _);
        float low = g.Player.MaxHealth;
        int healed = 0;
        for (int f = 0; f < 300 && g.PlayerDeaths == 0; f++)
        {
            g.Step(default, default);
            if (g.Player.Health > low) healed++;
            low = MathF.Min(low, g.Player.Health);
        }
        Assert.True(low < g.Player.MaxHealth, "five seconds up there should hurt");
        Assert.Equal(0, healed);
    }
    private static float MiddleCol => NewSim().WindMidX / Ts;

    [Fact]
    public void SurvivesSnapshotRestore()
    {
        var g = OnATower(60, 7, over: 3, out _);
        for (int f = 0; f < 25; f++) g.Step(default, default);
        Assert.True(g.Player.WindFrames > 0);
        var snap = g.Snapshot();
        for (int f = 0; f < 90; f++) g.Step(default, default);
        var a = (g.Player.Body.Position, g.Player.Health, g.Player.WindFrames, g.Checksum());
        g.Restore(snap);
        for (int f = 0; f < 90; f++) g.Step(default, default);
        Assert.Equal(a, (g.Player.Body.Position, g.Player.Health, g.Player.WindFrames, g.Checksum()));
    }
}
