using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xna.Framework;

namespace MTile;

// Dev tool (desktop, offline): capture the live scenario — player position + the tile
// contents of nearby chunks — into a stage on disk (Levels/saved/), so a hand-built
// movement-test setup can be re-entered instantly (F5 in Game1) and across sessions
// (game_config.json "Stage": "saved_NNN"). Terrain only: entities/platforms come from
// code (Stage.Populate), so saved stages populate nothing. Saved foam has no decay
// timer (those live in the sparse FoamDecay store, not the tile grid) — it persists
// until broken, which is fine for a test fixture.
public static class StageSaver
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Material → ascii char for saved chunk rows; TerrainLoader.LoadChunkFromFile reads
    // the same map back ('X' doubles as the legacy solid char, '~' water / '%' lava source).
    // Flowing/falling cells and sprouts are derived sim state, so they save as empty.
    public static char TileChar(in Tile t) => !t.IsSolid ? (Fluid.IsSource(t.Fluid) ? (Fluid.IsLava(t.Fluid) ? '%' : '~') : '.') : MaterialChar(t.Type);

    // A -1 / +1 layer cell: its material, or '.' (a sprouting cell saves as empty too).
    public static char TileChar(in ZTile t) => t.IsSolid ? MaterialChar(t.Type) : '.';

    private static char MaterialChar(TileType type) => type switch
    {
        TileType.Dirt => 'D',
        TileType.Sand => 'S',
        TileType.Foam => 'F',
        TileType.Hardened    => 'H',
        TileType.Root        => 'R',
        TileType.Wood        => 'W',
        TileType.Leaves      => 'L',
        TileType.Planks      => 'P',
        TileType.Cobblestone => 'C',
        TileType.Mud         => 'M',
        TileType.Gravel      => 'G',
        TileType.Brick       => 'B',
        TileType.Ore         => 'O',
        TileType.Obsidian    => 'K',
        TileType.Magma       => 'A',
        TileType.Glowstone   => 'Y',
        TileType.Doorframe   => 'J',
        _                    => 'X',
    };

    // Capture chunks within `chunkRadius` (Chebyshev, in chunks) of the player's chunk
    // into `saveDirAbs` as <name>.json + one .txt per non-empty chunk, register the
    // stage live (ready for Stages.Get without a restart), and return its name.
    public static string Save(Simulation sim, int chunkRadius, string saveDirAbs)
    {
        Directory.CreateDirectory(saveDirAbs);
        string name = NextName(saveDirAbs);

        var pos = sim.Player.Body.Position;
        int chunkPx = Chunk.Size * Chunk.TileSize;
        int pcx = (int)Math.Floor(pos.X / chunkPx);
        int pcy = (int)Math.Floor(pos.Y / chunkPx);

        // Extents starts at the player's own chunk ring so the loader always materializes
        // the ground under the spawn even if every nearby chunk happens to be empty.
        var cfg = new TerrainConfig
        {
            Extents     = Math.Max(Math.Abs(pcx), Math.Abs(pcy)),
            PlayerSpawn = new[] { pos.X, pos.Y },
        };
        foreach (var chunk in sim.Chunks)
        {
            if (Math.Abs(chunk.ChunkPos.X - pcx) > chunkRadius ||
                Math.Abs(chunk.ChunkPos.Y - pcy) > chunkRadius) continue;
            if (!AnyContent(chunk)) continue;
            string file = $"{name}_{chunk.ChunkPos.X}_{chunk.ChunkPos.Y}.txt";
            WriteChunk(chunk, Path.Combine(saveDirAbs, file));
            cfg.ChunkFiles[$"{chunk.ChunkPos.X},{chunk.ChunkPos.Y}"] = file;
            cfg.Extents = Math.Max(cfg.Extents,
                Math.Max(Math.Abs(chunk.ChunkPos.X), Math.Abs(chunk.ChunkPos.Y)));
        }

        string jsonPath = Path.Combine(saveDirAbs, name + ".json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(cfg, JsonOpts));
        Register(name, jsonPath, pos);
        return name;
    }

    // Register every <saveDirAbs>/*.json as a selectable stage. TerrainConfig paths are
    // ABSOLUTE — TitleContent falls back to direct file I/O for rooted paths, so stages
    // saved this session load without a rebuild/copy step. Call at startup (before
    // Stages.Get(config.Stage)) and rely on Save() for stages created mid-session.
    public static void RegisterSavedStages(string saveDirAbs)
    {
        if (!Directory.Exists(saveDirAbs)) return;
        foreach (string jsonPath in Directory.GetFiles(saveDirAbs, "*.json"))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<TerrainConfig>(File.ReadAllText(jsonPath), JsonOpts);
                var spawn = cfg?.PlayerSpawn is { Length: 2 } s ? new Vector2(s[0], s[1]) : Vector2.Zero;
                Register(Path.GetFileNameWithoutExtension(jsonPath), jsonPath, spawn);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[StageSaver] skipping '{jsonPath}': {ex.Message}");
            }
        }
    }

    private static void Register(string name, string jsonPathAbs, Vector2 spawn) =>
        Stages.Register(new Stage
        {
            Name          = name,
            TerrainConfig = jsonPathAbs,
            PlayerSpawn   = spawn,
            Populate      = _ => { },
        });

    private static string NextName(string dir)
    {
        int max = 0;
        foreach (string f in Directory.GetFiles(dir, "saved_*.json"))
        {
            string stem = Path.GetFileNameWithoutExtension(f);
            if (int.TryParse(stem.Substring("saved_".Length), out int n)) max = Math.Max(max, n);
        }
        return $"saved_{max + 1:000}";
    }

    // Anything a chunk file would store, on any layer.
    internal static bool AnyContent(Chunk c)
    {
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
                if (c.Tiles[tx, ty].IsSolid || Fluid.IsSource(c.Tiles[tx, ty].Fluid)
                    || c.BackTiles[tx, ty].IsSolid || c.FrontTiles[tx, ty].IsSolid) return true;
        return false;
    }

    // One 16-row grid. When every non-mid block sits alone in its cell on its material's
    // default layer (Wood -1, Leaves +1), it folds into the primary grid, which
    // TerrainLoader routes back by material — the old single-grid format. Otherwise the
    // primary grid is the mid plane only and "#BG" / "#FG" sections follow.
    internal static void WriteChunk(Chunk c, string path)
    {
        bool sections = NeedsLayerSections(c);
        var sb = new StringBuilder(3 * (Chunk.Size + 1) * (Chunk.Size + 1));
        for (int ty = 0; ty < Chunk.Size; ty++)
        {
            for (int tx = 0; tx < Chunk.Size; tx++)
            {
                char ch = TileChar(in c.Tiles[tx, ty]);
                if (!sections && ch == '.') ch = TileChar(in c.BackTiles[tx, ty]);
                if (!sections && ch == '.') ch = TileChar(in c.FrontTiles[tx, ty]);
                sb.Append(ch);
            }
            sb.Append('\n');
        }
        if (sections)
        {
            AppendLayer(sb, "#BG", c.BackTiles);
            AppendLayer(sb, "#FG", c.FrontTiles);
        }
        File.WriteAllText(path, sb.ToString());
    }

    private static bool NeedsLayerSections(Chunk c)
    {
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                ref var b = ref c.BackTiles[tx, ty];
                ref var f = ref c.FrontTiles[tx, ty];
                int used = (TileChar(in c.Tiles[tx, ty]) != '.' ? 1 : 0) + (b.IsSolid ? 1 : 0) + (f.IsSolid ? 1 : 0);
                if (used > 1) return true;
                if (b.IsSolid && TileTypes.DefaultZLayer(b.Type) != TileZLayer.Background) return true;
                if (f.IsSolid && TileTypes.DefaultZLayer(f.Type) != TileZLayer.Foreground) return true;
            }
        return false;
    }

    private static void AppendLayer(StringBuilder sb, string header, ZTile[,] cells)
    {
        bool any = false;
        for (int tx = 0; tx < Chunk.Size && !any; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
                if (cells[tx, ty].IsSolid) { any = true; break; }
        if (!any) return;
        sb.Append(header).Append('\n');
        for (int ty = 0; ty < Chunk.Size; ty++)
        {
            for (int tx = 0; tx < Chunk.Size; tx++) sb.Append(TileChar(in cells[tx, ty]));
            sb.Append('\n');
        }
    }
}
