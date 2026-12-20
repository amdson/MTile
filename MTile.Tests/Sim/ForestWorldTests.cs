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

    private static WorldGenConfig ReadWorldGen(string level)
    {
        var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        return System.Text.Json.JsonSerializer.Deserialize<TerrainConfig>(
            File.ReadAllText(Path.Combine(Levels(), level)), opts).WorldGen;
    }

    private static Chunk Make(WorldGenerator gen, int cx, int cy)
    {
        var c = new Chunk { ChunkPos = new Point(cx, cy) };
        gen.Generate(c);
        return c;
    }

    // Every layer of a chunk: mid state/type/fluid, then -1 and +1.
    private static string Signature(Chunk c)
    {
        var sb = new System.Text.StringBuilder();
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                ref var t = ref c.Tiles[tx, ty];
                ref var b = ref c.BackTiles[tx, ty];
                ref var f = ref c.FrontTiles[tx, ty];
                sb.Append((int)t.State).Append(':').Append((int)t.Type).Append(':').Append(t.Fluid)
                  .Append('|').Append((int)b.State).Append(':').Append((int)b.Type)
                  .Append('|').Append((int)f.State).Append(':').Append((int)f.Type).Append(',');
            }
        return sb.ToString();
    }

    // Copy of a config with the tree slots (and the ruins and bridges they decide) emptied.
    private static WorldGenConfig Treeless(WorldGenConfig cfg)
    {
        var opts = new System.Text.Json.JsonSerializerOptions();
        var c = System.Text.Json.JsonSerializer.Deserialize<WorldGenConfig>(
            System.Text.Json.JsonSerializer.Serialize(cfg, opts), opts);
        c.TreeDensity = 0f;
        c.RuinChance  = 0f;
        c.BridgeChance = 0f;
        return c;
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

    // Streaming a region in two different chunk orders lands on the same world, every layer.
    [Theory]
    [InlineData("forest.json", 0)]
    [InlineData("forest.json", 77)]
    [InlineData("forest_lake.json", 0)]
    public void ForestGenerator_SameWorldInAnyChunkOrder_AllLayers(string level, int seed)
    {
        var cfg = ReadWorldGen(level);
        if (seed != 0) cfg.Seed = seed;
        var cells = new List<Point>();
        for (int cx = -10; cx <= 10; cx++)
            for (int cy = -4; cy <= 1; cy++)
                cells.Add(new Point(cx, cy));

        var fwd = new ChunkMap { Generator = new WorldGenerator(cfg) };
        foreach (var p in cells) fwd.EnsureChunk(p);
        var rev = new ChunkMap { Generator = new WorldGenerator(cfg) };
        for (int i = cells.Count - 1; i >= 0; i--) rev.EnsureChunk(cells[i]);
        var odd = new ChunkMap { Generator = new WorldGenerator(cfg) };   // columns interleaved
        foreach (var p in cells) if ((p.X & 1) != 0) odd.EnsureChunk(p);
        foreach (var p in cells) if ((p.X & 1) == 0) odd.EnsureChunk(p);

        foreach (var p in cells)
        {
            Assert.True(fwd.TryGet(p, out var a));
            Assert.True(rev.TryGet(p, out var b));
            Assert.True(odd.TryGet(p, out var c));
            Assert.Equal(Signature(a), Signature(b));
            Assert.Equal(Signature(a), Signature(c));
        }
        Assert.Equal(fwd.TerrainHash, rev.TerrainHash);
        Assert.Equal(fwd.TerrainHash, odd.TerrainHash);
    }

    // A tree, deck or bridge that crosses a chunk border is stamped by every chunk it
    // touches, each evaluating only the slots near it. Widening that window must change
    // nothing; if it does, some feature reaches further than ForestMaxRadius and is cut
    // off at a border.
    [Theory]
    [InlineData("forest.json", 0)]
    [InlineData("forest.json", 77)]
    [InlineData("forest.json", 9001)]
    [InlineData("forest_lake.json", 0)]
    public void ForestGenerator_SlotWindowMissesNothingAtChunkBorders(string level, int seed)
    {
        var cfg = ReadWorldGen(level);
        if (seed != 0) cfg.Seed = seed;
        var narrow = new WorldGenerator(cfg);
        var wide   = new WorldGenerator(cfg) { ForestSlotPad = 6 };
        for (int cx = -14; cx <= 14; cx++)
            for (int cy = -5; cy <= 2; cy++)
                Assert.Equal(Signature(Make(wide, cx, cy)), Signature(Make(narrow, cx, cy)));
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

        // Counted per layer: trunks are wood on -1, canopies leaves on +1 (D1), and the mid
        // plane holds neither.
        var counts = new int[TileTypes.Count];
        var back   = new int[TileTypes.Count];
        var front  = new int[TileTypes.Count];
        int both = 0;
        for (int cx = -14; cx <= 14; cx++)
            for (int cy = -4; cy <= 2; cy++)
            {
                var ch = Make(gen, cx, cy);
                for (int tx = 0; tx < Chunk.Size; tx++)
                    for (int ty = 0; ty < Chunk.Size; ty++)
                    {
                        if (ch.Tiles[tx, ty].IsSolid)      counts[(int)ch.Tiles[tx, ty].Type]++;
                        if (ch.BackTiles[tx, ty].IsSolid)  back[(int)ch.BackTiles[tx, ty].Type]++;
                        if (ch.FrontTiles[tx, ty].IsSolid) front[(int)ch.FrontTiles[tx, ty].Type]++;
                        if (ch.BackTiles[tx, ty].IsSolid && ch.FrontTiles[tx, ty].IsSolid) both++;
                    }
            }

        Assert.True(counts[(int)TileType.Dirt]        > 100, "expected lush Dirt (loam) hills");
        Assert.True(counts[(int)TileType.Stone]       > 100, "expected Stone (moss_stone) base");
        Assert.True(back[(int)TileType.Wood]          >  80, "expected tree trunks (Wood on -1)");
        Assert.True(front[(int)TileType.Leaves]       > 250, "expected leafy canopies (Leaves on +1)");
        Assert.Equal(0, counts[(int)TileType.Wood]);
        Assert.Equal(0, counts[(int)TileType.Leaves]);
        Assert.Equal(back[(int)TileType.Wood], Sum(back));     // nothing but wood behind
        Assert.Equal(front[(int)TileType.Leaves], Sum(front)); // nothing but leaves in front
        Assert.True(both > 20, $"expected canopy and trunk sharing cells inside crowns, got {both}");
        Assert.True(counts[(int)TileType.Planks]      >  10, "expected wooden decks/bridges (Planks)");
        Assert.True(counts[(int)TileType.Cobblestone] >  10, "expected cobblestone ruins/boulders");
        Assert.True(counts[(int)TileType.Mud]         >  10, "expected muddy valley hollows (Mud)");
        Assert.True(counts[(int)TileType.Gravel]      >  10, "expected deep gravel veins (Gravel)");
        Assert.True(counts[(int)TileType.Ore]         >   0, "expected deep ore veins (Ore)");
    }

    private static int Sum(int[] a) { int n = 0; foreach (int v in a) n += v; return n; }

    // Trees no longer cut the ground: roots sit behind the soil on -1, so below the
    // surface the mid plane is exactly what the same world without trees has.
    [Theory]
    [InlineData("forest.json", 0)]
    [InlineData("forest.json", 77)]
    [InlineData("forest_lake.json", 0)]
    public void ForestTrees_LeaveTheGroundUnderThemIntact(string level, int seed)
    {
        var cfg = ReadWorldGen(level);
        if (seed != 0) cfg.Seed = seed;
        var gen  = new WorldGenerator(cfg);
        var bare = new WorldGenerator(Treeless(cfg));
        int rootsBehindGround = 0;
        for (int cx = -14; cx <= 14; cx++)
            for (int cy = -5; cy <= 2; cy++)
            {
                var a = Make(gen, cx, cy);
                var b = Make(bare, cx, cy);
                for (int tx = 0; tx < Chunk.Size; tx++)
                {
                    int wx = cx * Chunk.Size + tx;
                    int surf = gen.SurfaceY(wx);
                    for (int ty = 0; ty < Chunk.Size; ty++)
                    {
                        int wy = cy * Chunk.Size + ty;
                        if (wy < surf) continue;
                        Assert.Equal(b.Tiles[tx, ty].State, a.Tiles[tx, ty].State);
                        Assert.Equal(b.Tiles[tx, ty].Type,  a.Tiles[tx, ty].Type);
                        if (a.BackTiles[tx, ty].IsSolid && a.Tiles[tx, ty].IsSolid) rootsBehindGround++;
                    }
                }
            }
        Assert.True(rootsBehindGround > 10, $"expected roots behind the soil, got {rootsBehindGround}");
    }

    // The lake, cliff and steps rebuild their columns: no trunk or leaf is left over the
    // carved ground, and no tree is planted where the carve would cut it.
    [Fact]
    public void ForestLake_CarveLeavesNoTreesOrLeavesBehind()
    {
        var cfg = ReadWorldGen("forest_lake.json");
        var gen = new WorldGenerator(cfg);
        Assert.True(cfg.LakeFeature && cfg.ForestFeatures);
        int x0 = cfg.LakeX, cliff1 = x0 + cfg.LakeWidth - 1 + 12;   // 12 = WorldGenerator.CliffWidth
        int layered = 0;
        for (int cx = -14; cx <= 14; cx++)
            for (int cy = -5; cy <= 2; cy++)
            {
                var c = Make(gen, cx, cy);
                for (int tx = 0; tx < Chunk.Size; tx++)
                {
                    int wx = cx * Chunk.Size + tx;
                    for (int ty = 0; ty < Chunk.Size; ty++)
                    {
                        bool any = c.BackTiles[tx, ty].IsSolid || c.FrontTiles[tx, ty].IsSolid;
                        if (any) layered++;
                        if (wx >= x0 && wx <= cliff1)
                            Assert.False(any, $"layer block left at ({wx},{cy * Chunk.Size + ty}) in the carved lake/cliff columns");
                    }
                }
            }
        Assert.True(layered > 100, "the rest of the forest still has trees");
    }

    // Trunks and canopies are not in the way any more, and the spawn drop still lands on
    // the ground: the player ends up grounded on a mid block at the surface.
    [Theory]
    [InlineData("forest")]
    [InlineData("forest_lake")]
    public void ForestSpawn_PlayerStandsOnTheGround(string name)
    {
        var reg = Stages.Get(name);
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, new Stage
        {
            Name = reg.Name, TerrainConfig = Path.Combine(Levels(), reg.TerrainConfig),
            PlayerSpawn = reg.PlayerSpawn, Populate = reg.Populate,
        });
        for (int i = 0; i < 120; i++) sim.Step(default);
        var gen = Assert.IsType<WorldGenerator>(sim.Chunks.Generator);
        var players = new List<PlayerCharacter> { sim.Player };
        foreach (var (p2, _) in sim.SecondaryPlayers) players.Add(p2);
        Assert.Equal(2, players.Count);
        foreach (var p in players)
        {
            Assert.True(p.IsGrounded, $"{name}: player not grounded at {p.Body.Position}");
            // The first mid block under the body is the ground (or a boulder on it), not a
            // trunk, a canopy or a deck.
            int gx = (int)MathF.Floor(p.Body.Position.X / Chunk.TileSize);
            int gy = (int)MathF.Floor(p.Body.Position.Y / Chunk.TileSize);
            int ground = gy;
            while (ground < gy + 4 && sim.Chunks.GetCellState(gx, ground) != TileState.Solid) ground++;
            // A boulder may sit on the surface; nothing taller than that.
            Assert.True(ground <= gen.SurfaceY(gx) && ground >= gen.SurfaceY(gx) - 2,
                $"{name}: standing at {p.Body.Position} on row {ground} ({sim.Chunks.GetCellType(gx, ground)}), surface {gen.SurfaceY(gx)}");
        }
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
            (TileType.Glowstone,   'Y'),
            (TileType.Doorframe,   'J'),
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
