using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Reversible delta log for the dense tile grid (roadmap goal 6). The tile arrays are
// far too large to copy every frame for rollback, so instead every structural change
// to a cell — and every chunk that gets lazily materialized — is appended here as an
// inverse-recoverable entry. A snapshot records the journal's length (`Mark`); a
// restore replays the entries past that mark in reverse, undoing each, to roll the
// grid back to exactly its state at snapshot time.
//
// Only the *dense* grid is journaled. The small sparse side-structures (sprout graph,
// per-cell HP, foam timers, impact accumulator) mutate continuously (ages/timers tick
// every frame), which doesn't fit a delta log — they're value-snapshotted instead
// (see ChunkMap.CaptureTerrain). Every tile write in the sim funnels through ChunkMap,
// so journaling at those few sites captures all of it ("nothing mutates a chunk
// outside the journaled path").
//
// The log grows as the sim advances; netcode trims it once a frame is confirmed
// (no rollback can target before it). RewindTo truncates everything past the mark,
// so re-simulating forward after a restore re-appends fresh entries cleanly.
public sealed class TerrainJournal
{
    private enum Kind : byte { TileWrite, ChunkCreated }

    private struct Entry
    {
        public Kind      Kind;
        public Point     Chunk;
        public int       Tx, Ty;
        public TileState PrevState;   // TileWrite: cell's state/type BEFORE the write
        public TileType  PrevType;
        public byte      PrevTeam;    // spike tiles' owning team (Tile.Team)
        public byte      PrevFluid;   // Tile.Fluid before the write
        public TileZLayer Layer;      // which layer the write touched (Back/Front: no team/fluid)
    }

    private readonly List<Entry> _entries = new();
    // Number of confirmed entries dropped from the front via TrimBefore. Adding
    // _baseMark keeps Mark monotonic so outstanding snapshots' marks stay valid.
    private int _baseMark;

    // Current logical length — the value a snapshot stores and a later restore rewinds to.
    public int Mark => _baseMark + _entries.Count;

    // Drop confirmed history strictly before `mark` so long matches never grow the
    // journal without bound. Safe as long as no future RewindTo targets < mark.
    public void TrimBefore(int mark)
    {
        int drop = mark - _baseMark;
        if (drop <= 0) return;
        if (drop > _entries.Count) drop = _entries.Count;
        _entries.RemoveRange(0, drop);
        _baseMark += drop;
    }

    // Record a cell's prior (state, type) before it is overwritten. Sprout refs are
    // NOT journaled — they're re-linked from the restored sprout graph (see ChunkMap).
    public void RecordTileWrite(Point chunk, int tx, int ty, TileState prevState, TileType prevType, byte prevTeam,
                                byte prevFluid = 0, TileZLayer layer = TileZLayer.Mid)
        => _entries.Add(new Entry { Kind = Kind.TileWrite, Chunk = chunk, Tx = tx, Ty = ty,
                                    PrevState = prevState, PrevType = prevType, PrevTeam = prevTeam,
                                    PrevFluid = prevFluid, Layer = layer });

    // Record that a chunk was lazily created (a sprout/build landed in an unloaded
    // chunk). Inverse drops it so _dict matches the snapshot exactly.
    public void RecordChunkCreated(Point chunk)
        => _entries.Add(new Entry { Kind = Kind.ChunkCreated, Chunk = chunk });

    // Undo every entry past `mark`, newest first, then truncate. revertTile restores a
    // cell's prior state/type; removeChunk drops a lazily-created chunk. Both write
    // directly (no re-journaling, no break events).
    public void RewindTo(int mark,
                         Action<Point, int, int, TileZLayer, TileState, TileType, byte, byte> revertTile,
                         Action<Point> removeChunk)
    {
        int localMark = mark - _baseMark;
        if (localMark < 0)
            throw new InvalidOperationException($"TerrainJournal rewind to {mark} precedes trimmed base {_baseMark}.");
        for (int i = _entries.Count - 1; i >= localMark; i--)
        {
            var e = _entries[i];
            if (e.Kind == Kind.TileWrite) revertTile(e.Chunk, e.Tx, e.Ty, e.Layer, e.PrevState, e.PrevType, e.PrevTeam, e.PrevFluid);
            else                          removeChunk(e.Chunk);
        }
        if (localMark < _entries.Count) _entries.RemoveRange(localMark, _entries.Count - localMark);
    }

}
