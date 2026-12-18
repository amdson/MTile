using System.Collections.Generic;

namespace MTile;

// Per-cell "charged" flag (double-RMB block charge). Backed densely by Chunk.Flags
// (CellFlags.Charged), journaled in TerrainJournal and incrementally hashed in
// ChunkMap.TerrainHash — zero per-snapshot copies and O(1) per-tile lookup.
public class TileCharge
{
    private readonly ChunkMap _map;

    internal TileCharge(ChunkMap map) => _map = map;

    // Mark a cell charged. Returns false if it was already charged, so a caller can
    // decline to spend the meter twice on the same block.
    public bool Set(int gtx, int gty) => _map.SetCellFlag(gtx, gty, CellFlags.Charged);

    public bool IsCharged(int gtx, int gty) => (_map.GetCellFlags(gtx, gty) & CellFlags.Charged) != 0;

    // Called when a cell becomes Empty, so a tile later rebuilt at the same coords
    // doesn't inherit a ghost charge. Mirrors TileDamage.Clear.
    public void Clear(int gtx, int gty) => _map.ClearCellFlag(gtx, gty, CellFlags.Charged);

    public int Count => _map.TotalChargedCount;

    // Materialized view for diagnostics/tests; skips chunks with ChargedCount == 0.
    public HashSet<(int gtx, int gty)> Cells => _map.CollectFlaggedCells(CellFlags.Charged);
}
