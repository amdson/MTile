using System.Collections.Generic;

namespace MTile;

// How close each spike tile is to being knocked off by attacks (2026-11-20). A spike has a
// TOUGHNESS measured against the BODY damage of the hits that reach it — the number the
// attack tiers already live on — counted once per attack (HitId), not per overlapping
// frame. Pokes (S1 0.25, S2 0.30, DashSlash 0.20) are under it, so one leaves the spike
// standing and two take it off; every mid and heavy (0.35 and up) clears it in one. One
// rule for every spike tile, hand-placed and thorn-grown alike.
//
// Everything that is not an attack with a body number — explosions, the siege lance,
// impacts, the block-eater — still goes through ChunkMap.DamageCell, which clears a spike
// on any positive damage.
//
// Sparse, keyed on global cell coords, pure value data, so a dictionary copy is a full deep
// copy: snapshotted with the terrain side-tables and folded into Simulation.Checksum.
// Cleared by ChunkMap.WriteTile whenever the spike tile is replaced or removed. Wear does
// not heal.
public sealed class TileSpikeWear
{
    // Body damage a spike absorbs before it comes off: the poke / mid boundary.
    public const float Toughness = 0.35f;

    public struct Entry
    {
        public float Wear;        // body damage absorbed so far
        public int   LastHitId;   // the attack that last added to it (so it counts once)
    }

    private readonly Dictionary<(int gtx, int gty), Entry> _cells = new();

    public int Count => _cells.Count;
    public float WearAt(int gtx, int gty) => _cells.TryGetValue((gtx, gty), out var e) ? e.Wear : 0f;

    // Order unspecified; consumers must be order-independent (checksum XOR).
    public Dictionary<(int gtx, int gty), Entry> Entries => _cells;

    // Add one attack's body damage to the spike at (gtx, gty). Returns true when the spike
    // has now absorbed its toughness and must come off. The same HitId adds only once.
    public bool Absorb(int gtx, int gty, int hitId, float bodyDamage)
    {
        _cells.TryGetValue((gtx, gty), out var e);
        if (e.LastHitId == hitId && e.Wear > 0f) return false;
        e.Wear += bodyDamage;
        e.LastHitId = hitId;
        _cells[(gtx, gty)] = e;
        return e.Wear >= Toughness - 1e-4f;
    }

    public void Clear(int gtx, int gty) => _cells.Remove((gtx, gty));

    public Dictionary<(int gtx, int gty), Entry> Capture() => _cells.Count == 0 ? null : new(_cells);

    public void Restore(Dictionary<(int gtx, int gty), Entry> src)
    {
        _cells.Clear();
        if (src == null) return;
        foreach (var kv in src) _cells[kv.Key] = kv.Value;
    }
}
