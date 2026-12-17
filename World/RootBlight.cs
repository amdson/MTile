using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Root blight (Plans/TUTORIAL_PLAN.md §5): rectangles of the map, in tile coordinates,
// where roots eat whatever a player builds. A stage marks them from Populate with
// `chunks.Blight.AddZone(rect)`; this replaces locking the build kit in tutorial rooms.
//
// Rules, per tick (ChunkMap.TickSprouts, right after the block-eater):
//   - A Growing sprout inside a zone whose node carries a player owner is cancelled at
//     once (ChunkMap.CancelSproutQuiet: BreakCell's cleanup without the debris event),
//     before it ages, so a half-grown block never pushes a body and can never serve as a
//     foothold. (Sprouts grow in a few frames; waiting would let a fast painter stair
//     upward faster than the roots eat.) The cancel leaves a SNATCHED entry (cell, frame,
//     material) that lives SnatchLifetimeFrames so the renderer can show the roots taking
//     the block. It is presentation-shaped but kept as sim state (snapshotted, checksummed)
//     so a rollback replays it exactly; it has NO gameplay effect — nothing reads it but
//     the renderer, and the cell stays Empty throughout.
//   - A Solid cell inside a zone with a live player ownership claim (Player1/Player2) is
//     DOOMED: it is recorded with the frame it was first seen and broken outright through
//     BreakCell EatDelayFrames later — the journaled break path, so OnTileBroken, the
//     damage/charge/ownership tables and sprout support all clean up as for any break.
//   - Unowned terrain (level data, faded claims, enemy builds) is never touched.
//
// Sim state: the zone list and the doomed table are snapshotted with the other terrain
// side tables and folded into Simulation.Checksum. Effectful iteration runs over the
// Growing list (deterministic insertion order) or sorted keys. Nothing static is mutable.
public sealed class RootBlight
{
    // ── Tuning: STARTING POINTS, to be tuned by feel ──────────────────────────────
    // Seconds a doomed player block survives inside a zone before the roots take it.
    public const float EatDelaySeconds = 0.35f;
    public static readonly int EatDelayFrames = (int)(EatDelaySeconds * 60f + 0.5f);
    // Seconds a snatched-sprout entry lives (the length of the snatch animation).
    public const float SnatchLifetimeSeconds = 0.35f;
    public static readonly int SnatchLifetimeFrames = (int)(SnatchLifetimeSeconds * 60f + 0.5f);
    // Hard bound on live snatch entries. Entries are keyed by cell (a re-snatch refreshes
    // its frame), so steady painting over the same cells never grows the table; the cap
    // only bites on a huge sweep, where further snatches that frame are simply not drawn.
    public const int MaxSnatched = 256;

    public struct Snatch
    {
        public int      Frame;   // TerrainFrame the sprout was cancelled
        public TileType Type;    // its material, for the ghost
    }

    private readonly List<Rectangle> _zones = new();
    private readonly Dictionary<(int gtx, int gty), int> _doomed = new();   // cell → doomed frame
    private readonly Dictionary<(int gtx, int gty), Snatch> _snatched = new();
    private readonly List<(int gtx, int gty)> _order = new();
    private readonly List<(int gtx, int gty)> _sproutScratch = new();
    // Zones are stage layout, added from Populate; no rule edits them mid-match, but they
    // ride the snapshot anyway so a restore is exact whatever the stage does.

    public IReadOnlyList<Rectangle> Zones => _zones;
    public int DoomedCount => _doomed.Count;

    // Mark a rectangle of tiles (X/Y = top-left tile, Width/Height in tiles).
    public void AddZone(Rectangle tiles)
    {
        if (tiles.Width <= 0 || tiles.Height <= 0) return;
        _zones.Add(tiles);
    }

    public bool InZone(int gtx, int gty)
    {
        foreach (var z in _zones)
            if (gtx >= z.X && gtx < z.X + z.Width && gty >= z.Y && gty < z.Y + z.Height) return true;
        return false;
    }

    public bool IsDoomed(int gtx, int gty) => _doomed.ContainsKey((gtx, gty));
    public bool TryGetDoomFrame(int gtx, int gty, out int frame) => _doomed.TryGetValue((gtx, gty), out frame);
    public void Clear(int gtx, int gty) => _doomed.Remove((gtx, gty));

    // Order unspecified; consumers must be order-independent (checksum XOR, renderer).
    public Dictionary<(int gtx, int gty), int>    Doomed   => _doomed;
    public Dictionary<(int gtx, int gty), Snatch> Snatched => _snatched;
    public int SnatchedCount => _snatched.Count;
    public bool TryGetSnatch(int gtx, int gty, out Snatch s) => _snatched.TryGetValue((gtx, gty), out s);

    private static bool IsPlayerOwner(byte owner)
        => owner == BlockOwnership.Player1 || owner == BlockOwnership.Player2;

    // One terrain tick, called from ChunkMap.TickSprouts after TerrainFrame advanced.
    public void Tick(ChunkMap map, int now)
    {
        // 0. Expire snatch entries (content-only removal, order cannot leak). Runs even
        //    with no zones so a stage that drops its zones still drains the table.
        if (_snatched.Count > 0)
        {
            _order.Clear();
            foreach (var kv in _snatched)
                if (now - kv.Value.Frame >= SnatchLifetimeFrames) _order.Add(kv.Key);
            foreach (var k in _order) _snatched.Remove(k);
        }
        if (_zones.Count == 0) return;

        // 1. Player sprouts in a zone: cancel before they age (no foothold), quietly, and
        //    leave a snatch entry for the renderer.
        _sproutScratch.Clear();
        foreach (var n in map.Graph.Growing)
            if (n.Layer == TileZLayer.Mid && IsPlayerOwner(n.Owner) && InZone(n.Gtx, n.Gty))
                _sproutScratch.Add((n.Gtx, n.Gty));
        foreach (var (x, y) in _sproutScratch)
        {
            if (!map.CancelSproutQuiet(x, y, out var type)) continue;
            if (_snatched.Count < MaxSnatched || _snatched.ContainsKey((x, y)))
                _snatched[(x, y)] = new Snatch { Frame = now, Type = type };
        }

        // 2. Safety net: drop entries whose cell is no longer Solid.
        if (_doomed.Count > 0)
        {
            _order.Clear();
            foreach (var k in _doomed.Keys) _order.Add(k);
            foreach (var k in _order)
                if (map.GetCellState(k.gtx, k.gty) != TileState.Solid) _doomed.Remove(k);
        }

        // 3. Doom newly seen player-owned Solid cells in a zone. Content-only decision, so
        //    dictionary order cannot leak.
        _order.Clear();
        foreach (var kv in map.Ownership.Entries)
        {
            var (x, y, z) = kv.Key;
            if (z != TileZLayer.Mid) continue;   // the blight eats mid-plane builds
            if (_doomed.ContainsKey((x, y)) || !InZone(x, y)) continue;
            if (map.GetCellState(x, y) != TileState.Solid) continue;
            if (!map.Ownership.TryGet(x, y, now, out byte owner, out _) || !IsPlayerOwner(owner)) continue;
            _order.Add((x, y));   // collected first: no writes while enumerating
        }
        foreach (var k in _order) _doomed[k] = now;

        // 4. Expiry: break doomed cells whose delay has run, in sorted order.
        if (_doomed.Count == 0) return;
        _order.Clear();
        foreach (var kv in _doomed)
            if (now - kv.Value >= EatDelayFrames) _order.Add(kv.Key);
        if (_order.Count == 0) return;
        _order.Sort(static (a, b) => a.gtx != b.gtx ? a.gtx.CompareTo(b.gtx) : a.gty.CompareTo(b.gty));
        foreach (var k in _order)
        {
            _doomed.Remove(k);
            map.BreakCell(k.gtx, k.gty);
        }
    }

    // ── Snapshot / restore ──
    public sealed class Data
    {
        public Rectangle[] Zones;
        public Dictionary<(int gtx, int gty), int> Doomed;
        public Dictionary<(int gtx, int gty), Snatch> Snatched;
    }

    public Data Capture()
    {
        if (_zones.Count == 0 && _doomed.Count == 0 && _snatched.Count == 0) return null;
        return new Data
        {
            Zones    = _zones.Count == 0 ? null : _zones.ToArray(),
            Doomed   = _doomed.Count == 0 ? null : new(_doomed),
            Snatched = _snatched.Count == 0 ? null : new(_snatched),
        };
    }

    public void Restore(Data src)
    {
        _zones.Clear();
        _doomed.Clear();
        _snatched.Clear();
        if (src == null) return;
        if (src.Zones != null) _zones.AddRange(src.Zones);
        if (src.Doomed != null) foreach (var kv in src.Doomed) _doomed[kv.Key] = kv.Value;
        if (src.Snatched != null) foreach (var kv in src.Snatched) _snatched[kv.Key] = kv.Value;
    }
}
