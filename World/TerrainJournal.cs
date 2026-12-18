using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Reversible delta log for the dense tile grid and dense per-chunk cell attributes
// (roadmap goal 6). The chunk arrays are far too large to copy every frame for rollback,
// so every structural tile write, cell-attribute change (CellFlags / LivingRoot regen
// metadata), tile damage change, and lazy chunk materialization is appended here as an
// inverse-recoverable entry. A snapshot records the journal's length (`Mark`); a restore
// replays the entries past that mark in reverse, undoing each, to roll the dense grid
// back to its exact state at capture time.
//
// Only dense chunk arrays are journaled. Small ephemeral active sets (sprout graph,
// broken living-root timers, decaying rot blocks, foam timers, active fluid queues)
// mutate continuously every frame and stay small, so they are value-snapshotted instead
// (see ChunkMap.CaptureTerrain).
//
// The log grows as the sim advances; netcode trims it once a frame is confirmed
// (no rollback can target before it). RewindTo truncates everything past the mark,
// so re-simulating forward after a restore re-appends fresh entries cleanly.
public sealed class TerrainJournal
{
    private enum Kind : byte { TileWrite, ChunkCreated, CellAttrWrite, DamageWrite }

    private struct Entry
    {
        public Kind       Kind;
        public Point      Chunk;
        public int        Tx, Ty;
        public TileState  PrevState;       // TileWrite: cell's state/type BEFORE the write
        public TileType   PrevType;        // TileWrite: prior Tile.Type; CellAttrWrite: prior RegenType
        public byte       PrevTeam;        // TileWrite: spike tiles' owning team (Tile.Team)
        public byte       PrevFluid;       // TileWrite: Tile.Fluid before the write
        public TileZLayer Layer;           // TileWrite / DamageWrite: which Z-layer the write touched
        public CellFlags  PrevFlags;       // CellAttrWrite: Chunk.Flags before the write
        public ushort     PrevRegenFrames; // CellAttrWrite: Chunk.RegenFrames before the write
        public float      PrevDamage;      // DamageWrite: Chunk.Damage*[tx,ty] before the write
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

    // Record a cell's prior dense attributes (Flags, RegenType, RegenFrames) before change.
    public void RecordCellAttrWrite(Point chunk, int tx, int ty, CellFlags prevFlags, TileType prevRegenType, ushort prevRegenFrames)
        => _entries.Add(new Entry { Kind = Kind.CellAttrWrite, Chunk = chunk, Tx = tx, Ty = ty,
                                    PrevFlags = prevFlags, PrevType = prevRegenType, PrevRegenFrames = prevRegenFrames });

    // Record a cell's prior damage on `layer` before change.
    public void RecordDamageWrite(Point chunk, int tx, int ty, TileZLayer layer, float prevDamage)
        => _entries.Add(new Entry { Kind = Kind.DamageWrite, Chunk = chunk, Tx = tx, Ty = ty,
                                    Layer = layer, PrevDamage = prevDamage });

    // Record that a chunk was lazily created (a sprout/build landed in an unloaded
    // chunk). Inverse drops it so _dict matches the snapshot exactly.
    public void RecordChunkCreated(Point chunk)
        => _entries.Add(new Entry { Kind = Kind.ChunkCreated, Chunk = chunk });

    // Undo every entry past `mark`, newest first, then truncate. Every revert callback
    // writes directly (no re-journaling, no break events).
    public void RewindTo(int mark,
                         Action<Point, int, int, TileZLayer, TileState, TileType, byte, byte> revertTile,
                         Action<Point, int, int, CellFlags, TileType, ushort> revertCellAttr,
                         Action<Point, int, int, TileZLayer, float> revertDamage,
                         Action<Point> removeChunk)
    {
        int localMark = mark - _baseMark;
        if (localMark < 0)
            throw new InvalidOperationException($"TerrainJournal rewind to {mark} precedes trimmed base {_baseMark}.");
        for (int i = _entries.Count - 1; i >= localMark; i--)
        {
            var e = _entries[i];
            switch (e.Kind)
            {
                case Kind.TileWrite:
                    revertTile(e.Chunk, e.Tx, e.Ty, e.Layer, e.PrevState, e.PrevType, e.PrevTeam, e.PrevFluid);
                    break;
                case Kind.CellAttrWrite:
                    revertCellAttr(e.Chunk, e.Tx, e.Ty, e.PrevFlags, e.PrevType, e.PrevRegenFrames);
                    break;
                case Kind.DamageWrite:
                    revertDamage(e.Chunk, e.Tx, e.Ty, e.Layer, e.PrevDamage);
                    break;
                case Kind.ChunkCreated:
                    removeChunk(e.Chunk);
                    break;
            }
        }
        if (localMark < _entries.Count) _entries.RemoveRange(localMark, _entries.Count - localMark);
    }
}
