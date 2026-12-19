using System;
using System.Collections.Generic;

namespace MTile;

public struct LivingRootCell
{
    public TileType OriginalType;
    public int RegenFrames;   // 0 means use LivingRootOverlay.DefaultRegenFrames
    public int BrokenFrame;   // -1 when intact/solid; set to TerrainFrame when broken
}

// Dense-backed "living root" overlay: static infestation (CellFlags.LivingRoot,
// Chunk.RegenType, Chunk.RegenFrames) lives densely on Chunk (journaled via TerrainJournal
// and incrementally XOR-folded into TerrainHash), while ONLY actively broken regenerating
// cells live in the tiny sparse `_broken` dictionary.
//
// Scaling:
//   - Tick():      O(currently broken cells) — zero work when idle regardless of world size
//   - Snapshot():  O(currently broken cells) — zero allocation when idle
//   - Render():    O(visible chunks with LivingRootCount > 0) — direct array indexing
//   - Checksum():  O(1) for static infestation + O(broken)
public sealed class LivingRootOverlay
{
    // 0.60 s at 60 Hz — fast enough to make tunneling through living-root ground
    // impossible, while slow enough to clearly watch the glowing vine lattice weave the
    // block back into existence.
    public const int InitialDefaultRegenFrames = 36;

    public int DefaultRegenFrames { get; set; } = InitialDefaultRegenFrames;

    private readonly ChunkMap _map;
    // Only cells currently broken and counting down to regeneration (cell -> BrokenFrame).
    private readonly Dictionary<(int gtx, int gty), int> _broken = new();
    private readonly List<(int gtx, int gty)> _order = new();

    internal LivingRootOverlay(ChunkMap map) => _map = map;

    public int Count => _map.TotalLivingRootCount;
    public int BrokenCount => _broken.Count;
    internal Dictionary<(int gtx, int gty), int> RawBroken => _broken;

    // On-demand full view for diagnostics/tests; hot paths read Chunk.Flags / TryGet directly.
    public IReadOnlyDictionary<(int gtx, int gty), LivingRootCell> Entries => _map.CollectLivingRoots(_broken);

    public int EffectiveRegenFrames(in LivingRootCell cell)
        => cell.RegenFrames > 0 ? cell.RegenFrames : Math.Max(1, DefaultRegenFrames);

    public int EffectiveRegenFrames(ushort cellRegenFrames)
        => cellRegenFrames > 0 ? cellRegenFrames : Math.Max(1, DefaultRegenFrames);

    public void Add(int gtx, int gty, TileType originalType, int regenFrames = 0)
    {
        ushort clamped = (ushort)Math.Clamp(regenFrames, 0, ushort.MaxValue);
        _map.SetLivingRoot(gtx, gty, originalType, clamped);
        _broken.Remove((gtx, gty));
    }

    public bool Remove(int gtx, int gty)
    {
        _broken.Remove((gtx, gty));
        return _map.ClearLivingRoot(gtx, gty);
    }

    public bool Has(int gtx, int gty) => (_map.GetCellFlags(gtx, gty) & CellFlags.LivingRoot) != 0;

    public bool TryGet(int gtx, int gty, out LivingRootCell cell)
    {
        if (!_map.TryGetLivingRootStatic(gtx, gty, out var origType, out var regenFrames))
        {
            cell = default;
            return false;
        }
        cell = new LivingRootCell
        {
            OriginalType = origType,
            RegenFrames  = regenFrames,
            BrokenFrame  = _broken.TryGetValue((gtx, gty), out int bf) ? bf : -1,
        };
        return true;
    }

    public bool TryGetBrokenFrame(int gtx, int gty, out int brokenFrame)
        => _broken.TryGetValue((gtx, gty), out brokenFrame);

    public float RegenProgress(in LivingRootCell cell, int terrainFrame)
    {
        if (cell.BrokenFrame < 0) return 0f;
        int dur = EffectiveRegenFrames(in cell);
        return Math.Clamp((terrainFrame - cell.BrokenFrame) / (float)dur, 0f, 1f);
    }

    public float RegenProgress(int brokenFrame, ushort cellRegenFrames, int terrainFrame)
    {
        if (brokenFrame < 0) return 0f;
        int dur = EffectiveRegenFrames(cellRegenFrames);
        return Math.Clamp((terrainFrame - brokenFrame) / (float)dur, 0f, 1f);
    }

    public void Clear()
    {
        _broken.Clear();
        _map.ClearAllLivingRoots();
    }

    // Called from ChunkMap.BreakCell when a Solid cell is broken. Keeps the dense overlay
    // intact and arms its regeneration timer in the small sparse active set.
    internal void OnCellBroken(int gtx, int gty, TileType oldType, int terrainFrame)
    {
        if (!Has(gtx, gty)) return;
        _broken[(gtx, gty)] = terrainFrame;
    }

    // Advance ONLY currently broken living-root cells and regenerate completed ones in
    // deterministic (gty, gtx) order. O(broken) — zero work when idle. When `isCellOccupied`
    // is supplied, a cell whose timer is ready waits until no physical body overlaps it so
    // regrowth never entombs a player or enemy inside permanent terrain.
    public void Tick(ChunkMap chunks, int terrainFrame, Func<int, int, bool> isCellOccupied = null)
    {
        if (_broken.Count == 0) return;

        _order.Clear();
        foreach (var key in _broken.Keys) _order.Add(key);
        _order.Sort(static (a, b) => a.gty != b.gty ? a.gty.CompareTo(b.gty) : a.gtx.CompareTo(b.gtx));

        foreach (var key in _order)
        {
            if (!_broken.TryGetValue(key, out int brokenFrame)) continue;

            if (!chunks.TryGetLivingRootStatic(key.gtx, key.gty, out var origType, out var regenFrames))
            {
                _broken.Remove(key);
                continue;
            }

            if (chunks.GetCellState(key.gtx, key.gty) == TileState.Solid)
            {
                _broken.Remove(key);
                continue;
            }

            if (terrainFrame - brokenFrame >= EffectiveRegenFrames(regenFrames))
            {
                if (isCellOccupied != null && isCellOccupied(key.gtx, key.gty))
                    continue;
                _broken.Remove(key);
                chunks.RestoreLivingRootCell(key.gtx, key.gty, origType);
            }
        }
    }

    // ── Snapshot / restore (dynamic active timers only; static flags ride TerrainJournal) ──
    public sealed class Data
    {
        public int DefaultRegenFrames;
        public Dictionary<(int gtx, int gty), int> Broken;
    }

    public Data Capture()
    {
        if (_broken.Count == 0 && DefaultRegenFrames == InitialDefaultRegenFrames) return null;
        return new Data
        {
            DefaultRegenFrames = DefaultRegenFrames,
            Broken             = _broken.Count == 0 ? null : new(_broken),
        };
    }

    public void Restore(Data src)
    {
        _broken.Clear();
        if (src == null)
        {
            DefaultRegenFrames = InitialDefaultRegenFrames;
            return;
        }
        DefaultRegenFrames = src.DefaultRegenFrames;
        if (src.Broken != null)
            foreach (var kv in src.Broken)
                _broken[kv.Key] = kv.Value;
    }
}
