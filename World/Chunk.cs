using Microsoft.Xna.Framework;

namespace MTile;

public class Chunk
{
    public const int Size = 16;
    public const int TileSize = 11;   // 2/3-scale blocks (was 16). Player Radius/StandingHeight deliberately unchanged.

    public Point ChunkPos;
    public readonly Tile[,] Tiles = new Tile[Size, Size];          // z =  0 (the collision plane)
    // Non-mid layers, always allocated (Plans/TODO_GROUP_D_PLAN.md §2.2: no lazy null).
    public readonly ZTile[,] BackTiles  = new ZTile[Size, Size];   // z = -1
    public readonly ZTile[,] FrontTiles = new ZTile[Size, Size];   // z = +1

    // Dense per-cell block attributes (journaled via TerrainJournal, incrementally hashed
    // into ChunkMap.TerrainHash, and fast-skipped per chunk via the counters below):
    //   Flags       — bitmask of transient & persistent block attributes (256 B/chunk)
    //   RegenType   — original material to regenerate when Flags has LivingRoot (256 B/chunk)
    //   RegenFrames — per-cell LivingRoot regen duration; 0 = DefaultRegenFrames (512 B/chunk)
    //   Damage*     — accumulated tile damage per Z-layer; 0f = undamaged (3 KB/chunk)
    public readonly CellFlags[,] Flags       = new CellFlags[Size, Size];
    public readonly TileType[,]  RegenType   = new TileType[Size, Size];
    public readonly ushort[,]    RegenFrames = new ushort[Size, Size];
    public readonly float[,]     DamageMid   = new float[Size, Size];
    public readonly float[,]     DamageBack  = new float[Size, Size];
    public readonly float[,]     DamageFront = new float[Size, Size];

    // Maintained atomically on every journaled write / rewind / dense restore so renderers,
    // queries, and captures skip untouched chunks in a single branch.
    public ushort LivingRootCount;
    public ushort RotCount;
    public ushort ChargedCount;
    public ushort DamagedCount;

    public bool HasPersistentOverlays => LivingRootCount > 0 || RotCount > 0;
    public bool HasAnyFlags => LivingRootCount > 0 || RotCount > 0 || ChargedCount > 0;

    public Vector2 WorldPosition => new(ChunkPos.X * Size * TileSize, ChunkPos.Y * Size * TileSize);
}
