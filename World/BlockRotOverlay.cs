using System;
using System.Collections.Generic;

namespace MTile;

public struct DecayingBlock
{
    public int StartFrame;
    public int DurationFrames;
}

// Dense-backed destructive "rot" overlay (ChunkMap.RotOverlay — distinct from ThornRot at
// ChunkMap.Rot). Static infestation lives densely on Chunk.Flags (CellFlags.Rot),
// journaled via TerrainJournal and incrementally XOR-folded into TerrainHash; ONLY blocks
// actively crumbling under decay live in the tiny sparse `_decaying` dictionary.
//
// Scaling:
//   - Tick():      O(owned + growing + decaying) — independent of infested tile count
//   - Snapshot():  O(decaying) — zero allocation when idle regardless of world size
//   - Render():    O(visible chunks with RotCount > 0 + decaying)
//   - Checksum():  O(1) for static infestation + O(decaying)
public sealed class BlockRotOverlay
{
    // 0.60 s rapid decay — clearly visible sickly rot decay animation, fast enough that
    // walls or bridges built atop a rot cliff rapidly crumble.
    public const int InitialDecayFrames = 36;

    public int DecayFrames { get; set; } = InitialDecayFrames;

    private readonly ChunkMap _map;
    private readonly Dictionary<(int gtx, int gty), DecayingBlock> _decaying = new();
    private readonly List<(int gtx, int gty)> _order = new();
    private readonly List<(int gtx, int gty)> _newDecaying = new();

    internal BlockRotOverlay(ChunkMap map) => _map = map;

    public int Count => _map.TotalRotCount;
    public int DecayingCount => _decaying.Count;
    public IReadOnlyCollection<(int gtx, int gty)> InfestedCells => _map.CollectFlaggedCells(CellFlags.Rot);
    public IReadOnlyDictionary<(int gtx, int gty), DecayingBlock> DecayingCells => _decaying;
    internal Dictionary<(int gtx, int gty), DecayingBlock> RawDecaying => _decaying;

    public void Add(int gtx, int gty) => _map.SetCellFlag(gtx, gty, CellFlags.Rot);

    public bool Remove(int gtx, int gty) => _map.ClearCellFlag(gtx, gty, CellFlags.Rot);

    public bool Has(int gtx, int gty) => (_map.GetCellFlags(gtx, gty) & CellFlags.Rot) != 0;

    public bool TryGetDecay(int gtx, int gty, out float progress, int terrainFrame)
    {
        if (_decaying.TryGetValue((gtx, gty), out var entry))
        {
            int dur = Math.Max(1, entry.DurationFrames);
            progress = Math.Clamp((terrainFrame - entry.StartFrame) / (float)dur, 0f, 1f);
            return true;
        }
        progress = 0f;
        return false;
    }

    public void Clear()
    {
        _decaying.Clear();
        _map.ClearAllRot();
    }

    // Clear only an active decay entry (e.g. when a decaying block breaks or is replaced);
    // never removes the underlying CellFlags.Rot overlay on the cell.
    internal void ClearDecaying(int gtx, int gty) => _decaying.Remove((gtx, gty));

    // Hook called whenever a gameplay block is placed (TryRequestTile, PromoteGhost,
    // ForceSprout — NOT EditorSetCell or RestoreLivingRootCell). Immediately starts
    // decay if the block sits inside, adjacent to, or stacked atop rot/decaying cells.
    internal void OnBlockPlaced(ChunkMap chunks, int gtx, int gty, int terrainFrame)
    {
        if (_map.TotalRotCount == 0 && _decaying.Count == 0) return;
        if (_decaying.ContainsKey((gtx, gty))) return;
        if (TouchesRotOrDecay(gtx, gty))
        {
            _decaying[(gtx, gty)] = new DecayingBlock
            {
                StartFrame     = terrainFrame,
                DurationFrames = Math.Max(1, DecayFrames),
            };
        }
    }

    private bool TouchesRotOrDecay(int gtx, int gty)
        => Has(gtx, gty)
        || IsRotOrDecay(gtx, gty + 1)
        || IsRotOrDecay(gtx, gty - 1)
        || IsRotOrDecay(gtx - 1, gty)
        || IsRotOrDecay(gtx + 1, gty);

    private bool IsRotOrDecay(int gtx, int gty)
        => Has(gtx, gty) || _decaying.ContainsKey((gtx, gty));

    public void Tick(ChunkMap chunks, int terrainFrame)
    {
        if (_map.TotalRotCount == 0 && _decaying.Count == 0) return;

        // 1. Prune decay entries whose cell became Empty or Spike.
        if (_decaying.Count > 0)
        {
            _order.Clear();
            foreach (var k in _decaying.Keys)
            {
                var st = chunks.GetCellState(k.gtx, k.gty);
                if (st != TileState.Solid && st != TileState.Sprouting) _order.Add(k);
            }
            foreach (var k in _order) _decaying.Remove(k);
        }

        // 2. Discover player-owned Solid/Sprouting blocks and active mid-plane sprouts
        //    touching any rot-infested cell or already-decaying block (transitive creep
        //    up stacks). Decisions read pre-pass state only, so dict order cannot leak.
        _newDecaying.Clear();
        if (chunks.Ownership.Entries.Count > 0)
        {
            foreach (var kv in chunks.Ownership.Entries)
            {
                var (x, y, z) = kv.Key;
                if (z != TileZLayer.Mid) continue;
                if (_decaying.ContainsKey((x, y))) continue;
                var st = chunks.GetCellState(x, y);
                if (st != TileState.Solid && st != TileState.Sprouting) continue;
                if (!chunks.Ownership.TryGet(x, y, terrainFrame, out _, out _)) continue;
                if (TouchesRotOrDecay(x, y)) _newDecaying.Add((x, y));
            }
        }
        var growing = chunks.Graph.Growing;
        for (int i = 0; i < growing.Count; i++)
        {
            var n = growing[i];
            if (n.Layer != TileZLayer.Mid) continue;
            var key = (n.Gtx, n.Gty);
            if (_decaying.ContainsKey(key)) continue;
            if (TouchesRotOrDecay(n.Gtx, n.Gty)) _newDecaying.Add(key);
        }
        if (_newDecaying.Count > 0)
        {
            int dur = Math.Max(1, DecayFrames);
            for (int i = 0; i < _newDecaying.Count; i++)
            {
                var key = _newDecaying[i];
                if (!_decaying.ContainsKey(key))
                    _decaying[key] = new DecayingBlock { StartFrame = terrainFrame, DurationFrames = dur };
            }
        }

        // 3. Expire decaying blocks whose timer has elapsed, in deterministic (gty, gtx) order.
        if (_decaying.Count == 0) return;
        _order.Clear();
        foreach (var kv in _decaying)
        {
            int dur = Math.Max(1, kv.Value.DurationFrames);
            if (terrainFrame - kv.Value.StartFrame >= dur) _order.Add(kv.Key);
        }
        if (_order.Count == 0) return;
        _order.Sort(static (a, b) => a.gty != b.gty ? a.gty.CompareTo(b.gty) : a.gtx.CompareTo(b.gtx));

        foreach (var key in _order)
        {
            _decaying.Remove(key);
            chunks.BreakCell(key.gtx, key.gty);
        }
    }

    // ── Snapshot / restore (active decays only; static CellFlags.Rot rides TerrainJournal) ──
    public sealed class Data
    {
        public int DecayFrames;
        public Dictionary<(int gtx, int gty), DecayingBlock> Decaying;
    }

    public Data Capture()
    {
        if (_decaying.Count == 0 && DecayFrames == InitialDecayFrames) return null;
        return new Data
        {
            DecayFrames = DecayFrames,
            Decaying    = _decaying.Count == 0 ? null : new(_decaying),
        };
    }

    public void Restore(Data src)
    {
        _decaying.Clear();
        if (src == null)
        {
            DecayFrames = InitialDecayFrames;
            return;
        }
        DecayFrames = src.DecayFrames;
        if (src.Decaying != null)
            foreach (var kv in src.Decaying)
                _decaying[kv.Key] = kv.Value;
    }
}
