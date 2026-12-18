using Microsoft.Xna.Framework;

namespace MTile;

// A FULL, self-contained copy of the dense tile grid + dense cell attributes — captured
// independently of the TerrainJournal.
//
// Why not reuse SimSnapshot's TerrainSnapshot? That one is an inverse-delta tuned for
// rollback (restore, then RE-SIMULATE forward), and TerrainJournal.RewindTo TRUNCATES
// history past the restored mark. That's correct for netcode but fatal for the in-game
// recorder's free scrubbing: jump back a few frames then forward again and the dense
// grid is stuck, because the entries needed to roll forward were truncated. This capture
// stores each frame's grid outright, so any frame restores in any order.
//
// Sparse attribute arrays (Flags, RegenType, RegenFrames, Damage*) stay null whenever a
// chunk has none, so untouched chunks pay zero extra capture memory.
public sealed class DenseTerrainCapture
{
    public struct ChunkCells
    {
        public Point       Pos;
        public TileState[] State;   // flattened, index = tx * Chunk.Size + ty
        public TileType[]  Type;
        public byte[]      Team;    // spike tiles' team; null in captures that predate it
        public byte[]      Fluid;   // Tile.Fluid; null when the chunk holds none
        // Non-mid layers (Chunk.BackTiles / FrontTiles); null when the layer is empty.
        // Restoring null clears the live layer.
        public TileState[] BackState;
        public TileType[]  BackType;
        public TileState[] FrontState;
        public TileType[]  FrontType;
        // Dense cell attributes; null when all-default on the chunk.
        public CellFlags[] Flags;
        public TileType[]  RegenType;
        public ushort[]    RegenFrames;
        public float[]     DamageMid;
        public float[]     DamageBack;
        public float[]     DamageFront;
    }

    public ChunkCells[] Chunks;
}
