using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;

namespace MTile;

public class PerlinConfig
{
    public int   Seed            { get; set; } = 0;
    public float Scale           { get; set; } = 0.04f;
    public int   Octaves         { get; set; } = 4;
    public float Persistence     { get; set; } = 0.5f;
    public float Lacunarity      { get; set; } = 2.0f;
    public int   GroundLevel     { get; set; } = 0;    // baseline in world tile Y coords
    public int   HeightAmplitude { get; set; } = 8;    // ± tiles of variation
}

public class TerrainConfig
{
    public int Extents { get; set; } = 2;
    public Dictionary<string, string> ChunkFiles { get; set; } = new();
    public List<TerrainRule> Rules { get; set; } = new();
    public PerlinConfig Perlin { get; set; } = null; // when set, replaces Rules for unassigned chunks
    // When set, the level is ENDLESS: Extents/Rules/Perlin are ignored and chunks are
    // streamed in around the players by Simulation.Step instead of being materialized
    // once inside a box. ChunkFiles still apply — an authored chunk overrides the
    // generator at its position.
    public WorldGenConfig WorldGen { get; set; } = null;
    // Player position (world px) for stages captured in-game (StageSaver). Read by the
    // saved-stage registration, ignored by the terrain loader itself.
    public float[] PlayerSpawn { get; set; } = null;
}

public class TerrainRule
{
    public string Condition { get; set; } = "";
    public bool IsSolid { get; set; } = true;
}

public static class TerrainLoader
{
    public static void Load(string configPath, ChunkMap chunks)
    {
        // Sibling chunk files live next to the config. Forward-slash join keeps
        // the path TitleContainer-compatible on both DesktopGL and WASM.
        string dir = (Path.GetDirectoryName(configPath) ?? "").Replace('\\', '/');

        TerrainConfig config;
        using (var stream = TitleContent.TryOpenRead(configPath))
        {
            if (stream == null) return;
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            config = JsonSerializer.Deserialize<TerrainConfig>(stream, opts);
        }
        Load(config, dir, chunks);
    }

    // The same, from an already-parsed config. `dir` is where its ChunkFiles live
    // (title-relative or rooted, as TitleContent reads it). CreativeMode uses this to
    // rebuild what a level file would load, so a save writes only what differs.
    public static void Load(TerrainConfig config, string dir, ChunkMap chunks)
    {

        // Endless level: install the generator and load only the authored overrides.
        // Walking the Extents box here would be worse than pointless — it would stamp
        // empty chunks over the origin, and EnsureChunk skips anything already loaded,
        // so those holes would never fill in.
        if (config.WorldGen != null)
        {
            chunks.Generator = new WorldGenerator(config.WorldGen);
            foreach (var (key, filename) in config.ChunkFiles)
            {
                var parts = key.Split(',');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int fx) || !int.TryParse(parts[1], out int fy))
                    continue;
                var authored = new Chunk { ChunkPos = new Point(fx, fy) };
                LoadChunkFromFile(authored, string.IsNullOrEmpty(dir) ? filename : $"{dir}/{filename}");
                chunks[authored.ChunkPos] = authored;
            }
            return;
        }

        for (int cx = -config.Extents; cx <= config.Extents; cx++)
        {
            for (int cy = -config.Extents; cy <= config.Extents; cy++)
            {
                var chunk = new Chunk { ChunkPos = new Point(cx, cy) };
                string key = $"{cx},{cy}";

                if (config.ChunkFiles.TryGetValue(key, out string filename))
                {
                    string chunkPath = string.IsNullOrEmpty(dir) ? filename : $"{dir}/{filename}";
                    LoadChunkFromFile(chunk, chunkPath);
                }
                else if (config.Perlin != null)
                    GenerateWithPerlin(chunk, config.Perlin);
                else
                    ApplyRules(chunk, config.Rules);
                chunks[chunk.ChunkPos] = chunk;
            }
        }
    }

    private static void LoadChunkFromFile(Chunk chunk, string path)
    {
        using var stream = TitleContent.TryOpenRead(path);
        if (stream == null) return;
        using var reader = new StreamReader(stream);
        for (int ty = 0; ty < Chunk.Size; ty++)
        {
            string line = reader.ReadLine();
            if (line == null) break;
            for (int tx = 0; tx < Chunk.Size; tx++)
            {
                if (tx >= line.Length) break;
                // Material chars (StageSaver.TileChar writes the same map). 'X' is the
                // legacy solid char — Stone, matching the old default-type behavior.
                ref var t = ref chunk.Tiles[tx, ty];
                switch (line[tx])
                {
                    case 'X': case 'x': t.IsSolid = true; t.Type = TileType.Stone; break;
                    case 'D': case 'd': t.IsSolid = true; t.Type = TileType.Dirt;  break;
                    case 'S': case 's': t.IsSolid = true; t.Type = TileType.Sand;  break;
                    case 'F': case 'f': t.IsSolid = true; t.Type = TileType.Foam;  break;
                    // Hardened rock has no in-game source — authoring it here is the
                    // only way it enters the world.
                    case 'H': case 'h': t.IsSolid = true; t.Type = TileType.Hardened; break;
                    case '~': t.Fluid = Fluid.SourceCell; break;   // water source (World/Fluids.cs)
                    // Root wood (tutorial walls): Hardened's rules, wood's colour.
                    case 'R': case 'r': t.IsSolid = true; t.Type = TileType.Root; break;
                    // Painted natural & built materials.
                    case 'W': case 'w': t.IsSolid = true; t.Type = TileType.Wood;        break;
                    case 'L': case 'l': t.IsSolid = true; t.Type = TileType.Leaves;      break;
                    case 'P': case 'p': t.IsSolid = true; t.Type = TileType.Planks;      break;
                    case 'C': case 'c': t.IsSolid = true; t.Type = TileType.Cobblestone; break;
                    case 'M': case 'm': t.IsSolid = true; t.Type = TileType.Mud;         break;
                    case 'G': case 'g': t.IsSolid = true; t.Type = TileType.Gravel;      break;
                    case 'B': case 'b': t.IsSolid = true; t.Type = TileType.Brick;       break;
                    case 'O': case 'o': t.IsSolid = true; t.Type = TileType.Ore;         break;
                    case 'K': case 'k': t.IsSolid = true; t.Type = TileType.Obsidian;    break;
                    case 'A': case 'a': t.IsSolid = true; t.Type = TileType.Magma;       break;
                    default:            t.IsSolid = false; break;
                }
            }
        }
    }
    
    private static void GenerateWithPerlin(Chunk chunk, PerlinConfig cfg)
    {
        var noise = new PerlinNoise1D(cfg.Seed);
        for (int tx = 0; tx < Chunk.Size; tx++)
        {
            int worldX    = chunk.ChunkPos.X * Chunk.Size + tx;
            float h       = noise.Fbm(worldX * cfg.Scale, cfg.Octaves, cfg.Persistence, cfg.Lacunarity);
            int surfaceY  = cfg.GroundLevel + (int)MathF.Round(h * cfg.HeightAmplitude);

            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                int worldY = chunk.ChunkPos.Y * Chunk.Size + ty;
                bool solid = worldY >= surfaceY;
                chunk.Tiles[tx, ty].IsSolid = solid;
                if (solid)
                {
                    // Depth-layered material: thin sandy crust, dirt mid-layer, stone deep.
                    int depth = worldY - surfaceY;
                    chunk.Tiles[tx, ty].Type =
                        depth < 2 ? TileType.Sand
                      : depth < 6 ? TileType.Dirt
                      :             TileType.Stone;
                }
            }
        }
    }

    private static void ApplyRules(Chunk chunk, List<TerrainRule> rules)
    {
        for (int tx = 0; tx < Chunk.Size; tx++)
        {
            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                bool isSolid = false;
                
                int worldX = chunk.ChunkPos.X * Chunk.Size + tx;
                int worldY = chunk.ChunkPos.Y * Chunk.Size + ty;
                
                foreach(var rule in rules)
                {
                    if (EvaluateRule(rule.Condition, chunk.ChunkPos.X, chunk.ChunkPos.Y, worldX, worldY))
                    {
                        isSolid = rule.IsSolid;
                    }
                }
                chunk.Tiles[tx, ty].IsSolid = isSolid;
            }
        }
    }
    
    private static bool EvaluateRule(string condition, int cx, int cy, int worldX, int worldY)
    {
        if (string.IsNullOrWhiteSpace(condition)) return false;
        
        var parts = condition.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return false;
        
        string varName = parts[0].ToLower();
        string op = parts[1];
        if (!int.TryParse(parts[2], out int val)) return false;
        
        int left = 0;
        if (varName == "x") left = worldX;
        else if (varName == "y") left = worldY;
        else if (varName == "cx") left = cx;
        else if (varName == "cy") left = cy;
        else return false;
        
        return op switch
        {
            ">" => left > val,
            "<" => left < val,
            ">=" => left >= val,
            "<=" => left <= val,
            "==" => left == val,
            "!=" => left != val,
            _ => false
        };
    }
}