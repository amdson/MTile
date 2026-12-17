using System;
using System.Collections.Generic;

namespace MTile;

// Sparse per-cell decay timer for Foam tiles. Foam is the only TileType that
// disappears on its own (other tiles only break under damage), so this lives
// off the normal damage path. Lifecycle:
//   * Foam sprout finalizes → ChunkMap registers (gtx, gty, lifetime).
//   * Each TickSprouts call decrements all remaining timers.
//   * When a timer hits zero → ChunkMap.BreakCell on that cell.
//   * If a foam cell is broken early (by damage / overwrite), ChunkMap.Clear's
//     the entry so we don't try to break the (now empty) cell later.
public class FoamDecay
{
    // Keyed per layer so expiring foam breaks exactly the layer it lives on. The (gtx, gty)
    // overloads mean the mid plane.
    private readonly Dictionary<(int gtx, int gty, TileZLayer z), float> _remaining = new();
    // Reusable scratch so Tick doesn't allocate per call.
    private readonly List<(int gtx, int gty, TileZLayer z)> _scratch = new();
    private readonly List<(int gtx, int gty, TileZLayer z)> _expired = new();
    public const float DefaultLifetime = 4f;

    public void Register(int gtx, int gty, float lifetime = DefaultLifetime)
        => _remaining[(gtx, gty, TileZLayer.Mid)] = lifetime;

    public void Register(int gtx, int gty, TileZLayer z, float lifetime = DefaultLifetime)
        => _remaining[(gtx, gty, z)] = lifetime;

    public void Clear(int gtx, int gty)
        => _remaining.Remove((gtx, gty, TileZLayer.Mid));

    public void Clear(int gtx, int gty, TileZLayer z)
        => _remaining.Remove((gtx, gty, z));


    // Snapshot/restore (roadmap goal 6). Dict copy = deep copy (value-typed entries).
    // Live entries, without Capture()'s copy — Simulation.Checksum() folds these into
    // the terrain fingerprint every frame and must not allocate on the sim hot path.
    public Dictionary<(int gtx, int gty, TileZLayer z), float> Entries => _remaining;

    public Dictionary<(int gtx, int gty, TileZLayer z), float> Capture() => _remaining.Count == 0 ? null : new(_remaining);

    public void Restore(Dictionary<(int gtx, int gty, TileZLayer z), float> src)
    {
        _remaining.Clear();
        if (src == null) return;
        foreach (var kv in src) _remaining[kv.Key] = kv.Value;
    }

    // Decrement all entries; invoke onExpire for each cell that hit zero this step,
    // in (gty, gtx, z) order so the break order never depends on dictionary history.
    // Caller wires it to BreakCellAtLayer so the world actually changes.
    public void Tick(float dt, Action<int, int, TileZLayer> onExpire)
    {
        if (_remaining.Count == 0) return;
        _scratch.Clear();
        _expired.Clear();
        foreach (var key in _remaining.Keys) _scratch.Add(key);
        foreach (var k in _scratch)
        {
            float r = _remaining[k] - dt;
            if (r <= 0f)
            {
                _remaining.Remove(k);
                _expired.Add(k);
            }
            else _remaining[k] = r;
        }
        if (_expired.Count == 0) return;
        if (_expired.Count > 1) _expired.Sort(static (a, b) =>
            a.gty != b.gty ? a.gty.CompareTo(b.gty) : a.gtx != b.gtx ? a.gtx.CompareTo(b.gtx) : a.z.CompareTo(b.z));
        foreach (var k in _expired) onExpire(k.gtx, k.gty, k.z);
    }
}
