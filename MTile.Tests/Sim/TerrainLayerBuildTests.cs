using System;
using System.IO;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Building on a layered world (Plans/TODO_GROUP_D_PLAN.md §2.4, D3, D9): a material goes
// on its own layer, trunks (-1) and leaves (+1) don't make a mid cell read as occupied,
// and nothing a player does can place natural Wood.
public class TerrainLayerBuildTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;

    private static ChunkMap FlatGround() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private const float FloorTopY = 3 * Chunk.TileSize;
    private static readonly Vector2 Start = new(40f, FloorTopY - PlayerCharacter.Radius);

    // A trunk on -1 in columns 4..5 rows 0..2, with leaves on +1 over its top row.
    private static ChunkMap GroundWithTree()
    {
        var m = FlatGround();
        for (int x = 4; x <= 5; x++)
            for (int y = 0; y <= 2; y++)
                Assert.True(m.EditorSetCell(x, y, TileState.Solid, TileType.Wood));
        for (int x = 3; x <= 6; x++)
            Assert.True(m.EditorSetCell(x, 0, TileState.Solid, TileType.Leaves));
        return m;
    }

    private static int MidSolid(ChunkMap c, int x0, int x1, int y0, int y1)
    {
        int n = 0;
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                if (c.GetCellState(x, y) == TileState.Solid) n++;
        return n;
    }

    private static void Settle(ChunkMap m)
    {
        for (int i = 0; i < 120; i++) m.TickSprouts(Dt);
    }

    // RMB pressed with the cursor on a trunk (and behind a leaf) while holding dirt: the
    // cell is open on the mid plane, so the press is a paint stroke, not an eruption
    // charge, and the dirt lands on the mid plane in front of the trunk.
    [Fact]
    public void PaintOverTrunk_PaintsMidBlocksInsteadOfCharging()
    {
        var terrain = GroundWithTree();
        int before = MidSolid(terrain, 0, 10, 0, 2);
        var onTrunk = new Vector2(4.5f * Chunk.TileSize, 2.5f * Chunk.TileSize);   // trunk cell (4, 2)

        float peakCharge = 0f;
        string action = "";
        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = terrain, Frames = 60, Dt = Dt,
            Players = new[] { new SimPlayer { StartPosition = Start, Script = new InputScript()
                .For(6, new PlayerInput { MouseWorldPosition = onTrunk })
                .Forever(new PlayerInput { RightClick = true, MouseWorldPosition = onTrunk }) } },
        }, onFrame: (f, ps) =>
        {
            peakCharge = MathF.Max(peakCharge, ps[0].Abilities.Meters.EruptMove);
            if (ps[0].CurrentActionName == "BlockPaintAction") action = "BlockPaintAction";
        });

        int after = MidSolid(terrain, 0, 10, 0, 2);
        output.WriteLine($"action={action} charge={peakCharge:F1} mid solid {before} -> {after}");
        Assert.Equal("BlockPaintAction", action);
        Assert.Equal(0f, peakCharge);
        Assert.True(after > before, "dirt should be painted on the mid plane over the trunk");
        Assert.Equal(TileState.Solid, terrain.GetCellState(4, 2));
        Assert.Equal(TileType.Dirt, terrain.GetCellType(4, 2));
        // The trunk is still there, behind the new dirt.
        Assert.Equal(TileType.Wood, terrain.GetCellType(4, 2, TileZLayer.Background));
        Assert.True(terrain.IsSolidCell(4, 2, TileZLayer.Background));
    }

    // Mass deposits test the cell on the layer the material goes on.
    [Fact]
    public void Deposit_DirtLandsOnMidOverTrunkAndBehindLeaf()
    {
        var m = GroundWithTree();
        // (4, 2) is above the floor with a trunk behind it; (3, 0) .. is a leaf with air
        // behind, unsupported. Dirt at (4, 2): supported by the floor below.
        Assert.Equal(1, m.Mass.Deposit(m, 4, 2, 1f, TileType.Dirt));
        Settle(m);
        Assert.Equal(TileType.Dirt, m.GetCellType(4, 2));
        Assert.True(m.IsSolidCell(4, 2, TileZLayer.Background));

        // A mid column up to the leaf, then dirt into the leaf cell itself.
        Assert.True(m.EditorSetCell(3, 2, TileState.Solid, TileType.Stone));
        Assert.True(m.EditorSetCell(3, 1, TileState.Solid, TileType.Stone));
        Assert.Equal(1, m.Mass.Deposit(m, 3, 0, 1f, TileType.Dirt));
        Settle(m);
        Assert.Equal(TileType.Dirt, m.GetCellType(3, 0));
        Assert.Equal(TileType.Leaves, m.GetCellType(3, 0, TileZLayer.Foreground));   // still in front
    }

    // Leaf mass goes on +1: a cell solid on the mid plane is still free for a leaf (held
    // in place by the block behind it), and a cell with a leaf is occupied for another.
    [Fact]
    public void Deposit_LeavesUseTheFrontLayer()
    {
        var m = FlatGround();
        Assert.Equal(1, m.Mass.Deposit(m, 2, 3, 1f, TileType.Leaves));   // floor cell, mid solid
        Settle(m);
        Assert.Equal(TileState.Solid, m.GetCellState(2, 3, TileZLayer.Foreground));
        Assert.Equal(TileType.Leaves, m.GetCellType(2, 3, TileZLayer.Foreground));
        Assert.Equal(TileType.Stone, m.GetCellType(2, 3));                    // ground untouched

        // Occupied on +1 now: one unit there only forwards quarter shares to the
        // neighbours, which commit nothing yet.
        Assert.Equal(0, m.Mass.Deposit(m, 2, 3, 1f, TileType.Leaves));
    }

    // D9: natural Wood is never built. Mass of it places nothing anywhere, and it can't be
    // the selected material, from the config or by assignment.
    [Fact]
    public void Wood_CannotBePlacedByAnyBuildPath()
    {
        // Beside a trunk, where a -1 wood block would have support.
        var m = GroundWithTree();
        int trunkCells = CountWood(m);
        int committed = 0;
        for (int x = 0; x < 10; x++)
            for (int y = 0; y <= 3; y++)
                committed += m.Mass.Deposit(m, x, y, 5f, TileType.Wood);
        Settle(m);
        Assert.Equal(0, committed);
        Assert.Equal(trunkCells, CountWood(m));

        var p = new PlayerCharacter(Vector2.Zero) { ActiveBlockType = TileType.Wood };
        Assert.Equal(TileType.Dirt, p.ActiveBlockType);

        var reg = Stages.Get("forest_lake");
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true, StartingBlockType = "Wood" },
            new Stage { Name = reg.Name, TerrainConfig = LevelPath(reg.TerrainConfig), PlayerSpawn = reg.PlayerSpawn, Populate = reg.Populate });
        Assert.NotEqual(TileType.Wood, sim.Player.ActiveBlockType);
        foreach (var (p2, _) in sim.SecondaryPlayers) Assert.NotEqual(TileType.Wood, p2.ActiveBlockType);
        for (int i = 0; i < 30; i++) sim.Step(default);   // a forest world with a wood start runs
    }

    private static int CountWood(ChunkMap m)
    {
        int n = 0;
        for (int x = 0; x < 10; x++)
            for (int y = 0; y <= 3; y++)
                foreach (var z in new[] { TileZLayer.Background, TileZLayer.Mid, TileZLayer.Foreground })
                    if (m.GetCellState(x, y, z) != TileState.Empty && m.GetCellType(x, y, z) == TileType.Wood) n++;
        return n;
    }

    private static string LevelPath(string file)
    {
        for (var d = Directory.GetCurrentDirectory(); d != null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Levels", file))) return Path.Combine(d, "Levels", file);
        throw new DirectoryNotFoundException(file);
    }
}
