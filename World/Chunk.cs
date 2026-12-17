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

    public Vector2 WorldPosition => new(ChunkPos.X * Size * TileSize, ChunkPos.Y * Size * TileSize);
}
