using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;

namespace MTile.Tests.Sim;

// Gates for the lush hilly forest level (Levels/forest.json, World/WorldGenerator.Forest.cs)
// and the new painted block TileTypes (Wood, Leaves, Planks, Cobblestone, Mud, Gravel, etc.).
public class ForestWorldTests
{
    private static string Levels()
    {
        for (var d = Directory.GetCurrentDirectory(); d != null; d = Path.GetDirectoryName(d))
        {
            string c = Path.Combine(d, "Levels");
            if (File.Exists(Path.Combine(c, "forest.json"))) return c;
        }
        throw new DirectoryNotFoundException("Levels/forest.json");
    }

    private static Simulation LoadForest()
    {
        var reg = Stages.Get("forest");
        var stage = new Stage
        {
            Name          = reg.Name,
            TerrainConfig = Path.Combine(Levels(), reg.TerrainConfig),
            PlayerSpawn   = reg.PlayerSpawn,
            Populate      = reg.Populate,
        };
        return new Simulation(new GameConfig { SpawnSecondPlayer = false }, stage);
    }

    private static Chunk Make(WorldGenerator gen, int cx, int cy)
    {
        var c = new Chunk { ChunkPos = new Point(cx, cy) };
        gen.Generate(c);
        return c;
    }

    private static string Signature(Chunk c)
    {
        var sb = new System.Text.StringBuilder();
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
                sb.Append((int)c.Tiles[tx, ty].State).Append(':').Append((int)c.Tiles[tx, ty].Type).Append(',');
        return sb.ToString();
    }

    [Fact]
    public void ForestStage_IsRegisteredAndUsesForestWorldGenerator()
    {
        var stage = Stages.Get("forest");
        Assert.Equal("forest", stage.Name);
        Assert.Equal("forest.json", stage.TerrainConfig);

        var sim = LoadForest();
        var gen = Assert.IsType<WorldGenerator>(sim.Chunks.Generator);
        Assert.True(gen.Config.ForestFeatures);
    }

    [Fact]
    public void ForestGenerator_IsPureAndChunkOrderIndependent()
    {
        var sim = LoadForest();
        var genA = Assert.IsType<WorldGenerator>(sim.Chunks.Generator);
        var genB = new WorldGenerator(genA.Config);

        foreach (var (cx, cy) in new[] { (-6, -2), (-2, -1), (0, -1), (0, 0), (1, -1), (5, -2), (14, 0) })
        {
            Assert.Equal(Signature(Make(genA, cx, cy)), Signature(Make(genB, cx, cy)));
            Assert.Equal(Signature(Make(genA, cx, cy)), Signature(Make(genA, cx, cy)));
        }
    }

    [Fact]
    public void ForestLevel_HasRollingHillsAndLushVarietyOfNewBlockTypes()
    {
        var sim = LoadForest();
        var gen = Assert.IsType<WorldGenerator>(sim.Chunks.Generator);

        int minSurf = int.MaxValue, maxSurf = int.MinValue;
        for (int x = -160; x <= 160; x++)
        {
            int sy = gen.SurfaceY(x);
            if (sy < minSurf) minSurf = sy;
            if (sy > maxSurf) maxSurf = sy;
        }
        Assert.True(maxSurf - minSurf >= 12,
            $"expected hilly terrain (at least 12 tiles of relief), got {maxSurf - minSurf}");

        var counts = new int[TileTypes.Count];
        for (int cx = -14; cx <= 14; cx++)
            for (int cy = -4; cy <= 2; cy++)
            {
                var ch = Make(gen, cx, cy);
                for (int tx = 0; tx < Chunk.Size; tx++)
                    for (int ty = 0; ty < Chunk.Size; ty++)
                        if (ch.Tiles[tx, ty].IsSolid)
                            counts[(int)ch.Tiles[tx, ty].Type]++;
            }

        Assert.True(counts[(int)TileType.Dirt]        > 100, "expected lush Dirt (loam) hills");
        Assert.True(counts[(int)TileType.Stone]       > 100, "expected Stone (moss_stone) base");
        Assert.True(counts[(int)TileType.Wood]        >  80, "expected tree trunks (Wood)");
        Assert.True(counts[(int)TileType.Leaves]      > 250, "expected leafy canopies (Leaves)");
        Assert.True(counts[(int)TileType.Planks]      >  10, "expected wooden decks/bridges (Planks)");
        Assert.True(counts[(int)TileType.Cobblestone] >  10, "expected cobblestone ruins/boulders");
        Assert.True(counts[(int)TileType.Mud]         >  10, "expected muddy valley hollows (Mud)");
        Assert.True(counts[(int)TileType.Gravel]      >  10, "expected deep gravel veins (Gravel)");
        Assert.True(counts[(int)TileType.Ore]         >   0, "expected deep ore veins (Ore)");
    }

    [Fact]
    public void ForestSpawnSpots_HaveOpenHeadroomAboveGround()
    {
        var sim = LoadForest();
        var gen = Assert.IsType<WorldGenerator>(sim.Chunks.Generator);

        // Both P1 (x=0) and P2 (x=9) must have clear open headroom right above the surface.
        foreach (int spawnX in new[] { 0, 9 })
        {
            int sy = gen.SurfaceY(spawnX);
            for (int dy = 1; dy <= 4; dy++)
            {
                int wy = sy - dy;
                int cx = spawnX >= 0 ? spawnX / Chunk.Size : (spawnX - Chunk.Size + 1) / Chunk.Size;
                int cy = wy >= 0 ? wy / Chunk.Size : (wy - Chunk.Size + 1) / Chunk.Size;
                var ch = Make(gen, cx, cy);
                int lx = spawnX - cx * Chunk.Size;
                int ly = wy - cy * Chunk.Size;
                Assert.False(ch.Tiles[lx, ly].IsSolid,
                    $"spawn column x={spawnX} blocked at y={wy} by {ch.Tiles[lx, ly].Type}");
            }
        }
    }

    [Fact]
    public void NewTileTypes_RoundTripThroughStageSaverAndTerrainLoader()
    {
        var cases = new (TileType Type, char Ch)[]
        {
            (TileType.Wood,        'W'),
            (TileType.Leaves,      'L'),
            (TileType.Planks,      'P'),
            (TileType.Cobblestone, 'C'),
            (TileType.Mud,         'M'),
            (TileType.Gravel,      'G'),
            (TileType.Brick,       'B'),
            (TileType.Ore,         'O'),
            (TileType.Obsidian,    'K'),
            (TileType.Magma,       'A'),
        };

        var dir = Path.Combine(Path.GetTempPath(), "mtile_tilechar_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var chunk = new Chunk { ChunkPos = Point.Zero };
            for (int i = 0; i < cases.Length; i++)
            {
                chunk.Tiles[i, 0].IsSolid = true;
                chunk.Tiles[i, 0].Type    = cases[i].Type;
                Assert.Equal(cases[i].Ch, StageSaver.TileChar(in chunk.Tiles[i, 0]));
            }

            string chunkFile = Path.Combine(dir, "c.txt");
            StageSaver.WriteChunk(chunk, chunkFile);

            var cfg = new TerrainConfig { Extents = 0 };
            cfg.ChunkFiles["0,0"] = "c.txt";
            var loaded = new ChunkMap();
            TerrainLoader.Load(cfg, dir, loaded);

            for (int i = 0; i < cases.Length; i++)
            {
                // W and L load onto their own layers (-1 / +1); the rest stay mid.
                var z = TileTypes.DefaultZLayer(cases[i].Type);
                Assert.Equal(TileState.Solid, loaded.GetCellState(i, 0, z));
                Assert.Equal(cases[i].Type, loaded.GetCellType(i, 0, z));
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
