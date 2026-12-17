using System;
using System.IO;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// CreativeMode on a layered world (Plans/TODO_GROUP_D_PLAN.md D3): materials stamp on
// their own layer, erasing peels one layer per stroke top first (+1, mid, -1) and then
// the water, and undo restores every layer a stroke touched. Saving and reloading keeps
// all three layers.
public class TerrainCreativeLayerTests
{
    private static readonly TileZLayer[] Layers = { TileZLayer.Background, TileZLayer.Mid, TileZLayer.Foreground };

    private static string Cell(ChunkMap m, int x, int y)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var z in Layers)
            sb.Append(m.GetCellState(x, y, z) == TileState.Solid ? m.GetCellType(x, y, z).ToString() : "-").Append('/');
        return sb.Append(m.GetCellFluid(x, y)).ToString();
    }

    private static void Stroke(CreativeMode cm, ChunkMap m, int x, int y, bool paint, TileType? material = null)
    {
        if (material is { } t) cm.Material = t;
        cm.Stamp(m, x, y, paint);
        cm.EndStroke();
    }

    [Fact]
    public void Materials_StampOnTheirDefaultLayer_AndStack()
    {
        var m = new ChunkMap();
        var cm = new CreativeMode();
        Stroke(cm, m, 1, 1, paint: true, TileType.Wood);
        Stroke(cm, m, 1, 1, paint: true, TileType.Dirt);
        Stroke(cm, m, 1, 1, paint: true, TileType.Leaves);
        Assert.Equal("Wood/Dirt/Leaves/0", Cell(m, 1, 1));

        Stroke(cm, m, 2, 1, paint: true, TileType.Planks);
        Assert.Equal("-/Planks/-/0", Cell(m, 2, 1));
    }

    [Fact]
    public void Erase_PeelsTopFirstOneLayerPerStroke_ThenWater()
    {
        var m = new ChunkMap();
        var cm = new CreativeMode();
        Stroke(cm, m, 1, 1, paint: true, TileType.Wood);
        Stroke(cm, m, 1, 1, paint: true, TileType.Stone);
        Stroke(cm, m, 1, 1, paint: true, TileType.Leaves);
        Assert.Equal("Wood/Stone/Leaves/0", Cell(m, 1, 1));

        // Holding the brush over the cell for several frames is still one stroke: one layer.
        cm.Stamp(m, 1, 1, paint: false);
        cm.Stamp(m, 1, 1, paint: false);
        cm.Stamp(m, 1, 1, paint: false);
        cm.EndStroke();
        Assert.Equal("Wood/Stone/-/0", Cell(m, 1, 1));
        Stroke(cm, m, 1, 1, paint: false);
        Assert.Equal("Wood/-/-/0", Cell(m, 1, 1));

        // Water in front of the trunk: the trunk goes first, then the water.
        Assert.True(m.EditorSetFluid(1, 1, Fluid.SourceCell));
        Stroke(cm, m, 1, 1, paint: false);
        Assert.Equal($"-/-/-/{Fluid.SourceCell}", Cell(m, 1, 1));
        Stroke(cm, m, 1, 1, paint: false);
        Assert.Equal("-/-/-/0", Cell(m, 1, 1));
    }

    [Fact]
    public void Undo_RestoresEveryLayerTheStrokeTouched()
    {
        var m = new ChunkMap();
        var cm = new CreativeMode();
        Stroke(cm, m, 3, 3, paint: true, TileType.Wood);
        string start = Cell(m, 3, 3);

        // One stroke that stacks two more layers on (material switched mid-stroke) and
        // paints a second cell.
        cm.Material = TileType.Dirt;
        cm.Stamp(m, 3, 3, paint: true);
        cm.Material = TileType.Leaves;
        cm.Stamp(m, 3, 3, paint: true);
        cm.Stamp(m, 4, 3, paint: true);
        cm.EndStroke();
        Assert.Equal("Wood/Dirt/Leaves/0", Cell(m, 3, 3));
        Assert.Equal("-/-/Leaves/0", Cell(m, 4, 3));

        cm.Undo(m);
        Assert.Equal(start, Cell(m, 3, 3));
        Assert.Equal("-/-/-/0", Cell(m, 4, 3));

        // Undo of an erase stroke puts back the layer it peeled.
        Stroke(cm, m, 3, 3, paint: true, TileType.Leaves);
        Stroke(cm, m, 3, 3, paint: false);
        Assert.Equal("Wood/-/-/0", Cell(m, 3, 3));
        cm.Undo(m);
        Assert.Equal("Wood/-/Leaves/0", Cell(m, 3, 3));
    }

    private static string LevelsDir()
    {
        for (var d = Directory.GetCurrentDirectory(); d != null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Levels", "forest.json"))) return Path.Combine(d, "Levels");
        throw new DirectoryNotFoundException("Levels/forest.json");
    }

    // A forest stage saved with StageSaver (Ctrl+M) and loaded back has the same three
    // layers in every saved chunk, generated trees and creative edits alike.
    [Fact]
    public void SavedForestStage_LoadsBackWithIdenticalLayers()
    {
        var reg = Stages.Get("forest");
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = false }, new Stage
        {
            Name = reg.Name, TerrainConfig = Path.Combine(LevelsDir(), reg.TerrainConfig),
            PlayerSpawn = reg.PlayerSpawn, Populate = reg.Populate,
        });
        // A stacked cell and a non-default-layer block, so the #BG/#FG sections are used.
        var cm = new CreativeMode();
        int gx = (int)MathF.Floor(sim.Player.Body.Position.X / Chunk.TileSize) + 3;
        int gy = (int)MathF.Floor(sim.Player.Body.Position.Y / Chunk.TileSize) - 3;
        Stroke(cm, sim.Chunks, gx, gy, paint: true, TileType.Wood);
        Stroke(cm, sim.Chunks, gx, gy, paint: true, TileType.Stone);
        Assert.True(sim.Chunks.EditorSetCell(gx + 1, gy, TileState.Solid, TileType.Dirt, TileZLayer.Foreground));

        string dir = Path.Combine(Path.GetTempPath(), "mtile_layersave_" + Guid.NewGuid().ToString("N"));
        try
        {
            string name = StageSaver.Save(sim, 3, dir);
            var loaded = new ChunkMap();
            TerrainLoader.Load(Path.Combine(dir, name + ".json"), loaded);

            int chunkPx = Chunk.Size * Chunk.TileSize;
            int pcx = (int)MathF.Floor(sim.Player.Body.Position.X / chunkPx);
            int pcy = (int)MathF.Floor(sim.Player.Body.Position.Y / chunkPx);
            int compared = 0, back = 0, front = 0;
            foreach (var c in sim.Chunks)
            {
                if (Math.Abs(c.ChunkPos.X - pcx) > 3 || Math.Abs(c.ChunkPos.Y - pcy) > 3) continue;   // the saved radius
                Assert.True(loaded.TryGet(c.ChunkPos, out var lc) || !StageSaver.AnyContent(c));
                if (lc == null) continue;
                for (int tx = 0; tx < Chunk.Size; tx++)
                    for (int ty = 0; ty < Chunk.Size; ty++)
                    {
                        Assert.Equal(StageSaver.TileChar(in c.Tiles[tx, ty]),      StageSaver.TileChar(in lc.Tiles[tx, ty]));
                        Assert.Equal(StageSaver.TileChar(in c.BackTiles[tx, ty]),  StageSaver.TileChar(in lc.BackTiles[tx, ty]));
                        Assert.Equal(StageSaver.TileChar(in c.FrontTiles[tx, ty]), StageSaver.TileChar(in lc.FrontTiles[tx, ty]));
                        if (lc.BackTiles[tx, ty].IsSolid) back++;
                        if (lc.FrontTiles[tx, ty].IsSolid) front++;
                    }
                compared++;
            }
            Assert.True(compared > 10, $"compared {compared} chunks");
            Assert.True(back > 20 && front > 50, $"saved trees: {back} trunk cells, {front} leaf cells");
            Assert.Equal("Wood/Stone/-/0", Cell(loaded, gx, gy));
            Assert.Equal(TileType.Dirt, loaded.GetCellType(gx + 1, gy, TileZLayer.Foreground));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
