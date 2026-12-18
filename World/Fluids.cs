using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// The fluid byte stored on Tile.Fluid. Low nibble = strength 1..8 (how far the fluid can
// still spread sideways); flags mark a source, a falling column, and fluid kind (bit 7:
// 0 = water, 1 = lava).
public static class Fluid
{
    public const byte None         = 0;
    public const byte StrengthMask = 0x0F;
    public const byte FallingFlag  = 0x10;
    public const byte SourceFlag   = 0x20;
    public const byte LavaFlag     = 0x80;
    public const int  MaxStrength  = 8;

    public const byte SourceCell      = SourceFlag  | MaxStrength;               // permanent water source
    public const byte FallingCell     = FallingFlag | MaxStrength;               // water fed from the cell above
    public const byte LavaSourceCell  = LavaFlag | SourceFlag  | MaxStrength;    // permanent lava source
    public const byte LavaFallingCell = LavaFlag | FallingFlag | MaxStrength;    // lava fed from the cell above

    // Top-surface height of an uncovered source cell in pixels (7/8 of Chunk.TileSize),
    // matching Minecraft's slightly recessed fluid line below dry banks.
    public const float SurfaceMaxPx = Chunk.TileSize * 0.875f;

    public static bool IsSource(byte f)  => (f & SourceFlag) != 0;
    public static bool IsFalling(byte f) => (f & FallingFlag) != 0;
    public static bool IsLava(byte f)    => (f & LavaFlag) != 0;
    public static bool IsWater(byte f)   => f != None && (f & LavaFlag) == 0;
    public static bool SameKind(byte a, byte b) => a != None && b != None && ((a ^ b) & LavaFlag) == 0;
    public static int  Strength(byte f)  => f & StrengthMask;
    // Source and falling cells are full-strength; falling or covered cells fill the full tile.
    public static bool IsFull(byte f)    => (f & (SourceFlag | FallingFlag)) != 0;

    public static byte Make(int strength, bool falling, bool source, bool lava)
    {
        int s = Math.Clamp(strength, 0, MaxStrength);
        if (s == 0 && !falling && !source) return None;
        byte b = (byte)s;
        if (falling) b |= FallingFlag;
        if (source)  b |= SourceFlag;
        if (lava)    b |= LavaFlag;
        return b;
    }

    // Height of the fluid column inside (gtx, gty) in world pixels [0, Chunk.TileSize].
    // Shared by physics submersion sampling and rendering so the visible surface and
    // physical surface match exactly.
    public static float SurfaceHeightPx(ChunkMap chunks, int gtx, int gty)
    {
        byte f = chunks.GetCellFluid(gtx, gty);
        if (f == None) return 0f;
        if (IsFalling(f) || SameKind(f, chunks.GetCellFluid(gtx, gty - 1)))
            return Chunk.TileSize;
        return SurfaceMaxPx * Strength(f) / MaxStrength;
    }

    // World Y coordinate of the top surface of fluid in (gtx, gty). Caller should ensure
    // the cell actually contains fluid.
    public static float SurfaceTopY(ChunkMap chunks, int gtx, int gty)
        => (gty + 1) * Chunk.TileSize - SurfaceHeightPx(chunks, gtx, gty);

    // Effective hydraulic head (1..8) used for computing local flow gradients.
    private static int FlowHead(ChunkMap chunks, int gtx, int gty, byte f)
        => IsFull(f) || SameKind(f, chunks.GetCellFluid(gtx, gty - 1)) ? MaxStrength : Strength(f);

    // Deterministic flow direction vector (unit length, or Zero for calm fluid).
    // Drives both entity current forces (Physics/FluidForces.cs) and UV scrolling
    // (Drawing/ChunkRenderer.cs).
    public static Vector2 GetFlow(ChunkMap chunks, int gtx, int gty)
    {
        byte f = chunks.GetCellFluid(gtx, gty);
        if (f == None) return Vector2.Zero;

        int h0 = FlowHead(chunks, gtx, gty, f);
        float fx = 0f;
        for (int dir = -1; dir <= 1; dir += 2)
        {
            int nx = gtx + dir;
            byte nf = chunks.GetCellFluid(nx, gty);
            if (SameKind(f, nf))
            {
                int nh = FlowHead(chunks, nx, gty, nf);
                fx += dir * (h0 - nh);
            }
            else if (nf == None && chunks.GetCellState(nx, gty).IsOpen()
                     && SameKind(f, chunks.GetCellFluid(nx, gty + 1)))
            {
                // Fluid tipping over an open ledge into the column beside us.
                fx += dir * h0;
            }
        }

        float fy = 0f;
        if (IsFalling(f))
            fy += MaxStrength;
        else
        {
            byte above = chunks.GetCellFluid(gtx, gty - 1);
            if (SameKind(f, above) && IsFalling(above))
                fy += MaxStrength * 0.5f;   // waterfall/lavafall plunging into the lake surface
        }

        if (fx == 0f && fy == 0f) return Vector2.Zero;
        var v = new Vector2(fx, fy);
        float len = v.Length();
        return len > 1e-4f ? v / len : Vector2.Zero;
    }
}

// Minecraft-style fluid stepper (source + flow levels, nothing conserved). Levels live on
// the dense tiles and roll back through the terrain journal; the only state here is the
// ACTIVE SETS (water and lava), the cells whose neighbourhood changed since they were last
// evaluated. A settled lake has empty sets and costs nothing.
//
// The update is double-buffered without a second grid. Water steps every `StepFrames` frames
// and lava steps every `LavaStepFrames` frames using the exact same propagation rules:
//   1. take the active set (sorted, so the journal order is the same on every peer);
//   2. compute each cell's next level from the CURRENT grid, read-only, collecting
//      (cell, level) for the ones that differ;
//   3. apply the collected changes through ChunkMap.SetCellFluid, which journals each
//      and wakes its neighbours for the next step.
// No cell is written during (2), so the result does not depend on evaluation order and
// (2) could be split across threads per chunk without changing the outcome.
//
// A cell's next level is a pure function of its same-kind neighbours:
//   - a source stays a source;
//   - an open cell between two sources, resting on a block or a source, becomes a source
//     (pools heal);
//   - same-kind fluid directly above makes it a full falling cell;
//   - otherwise it takes the strongest eligible side neighbour's strength minus one:
//       * mid-air sources and falling columns fall 1-wide (no sideways spread until
//         resting on a block, or for sources, resting on a block or source);
//       * slope-seeking: a cell with a drop-off within `SlopeSearchDistance` on one side
//         only spreads toward the closer drop-off(s);
//   - when a flowing cell's feeders drop below its current strength, it decays smoothly
//     by 1 per step instead of oscillating;
//   - neither fluid overwrites an existing cell of the opposite kind.
// A cell whose above/left/right neighbour is in an unloaded chunk holds its level; the
// chunk's arrival wakes it (ChunkMap.WakeChunkFluids).
public sealed class Fluids
{
    // Frames between water steps: 4 = 15 steps a second, so a waterfall drops 15 cells/s.
    public const int StepFrames = 4;
    // Frames between lava steps: 14 = 3.5× slower than water (exact same propagation rules).
    public const int LavaStepFrames = 14;

    // Horizontal lookahead for Minecraft-style slope-seeking (nearest drop-off).
    public const int SlopeSearchDistance = 4;

    private readonly HashSet<(int gtx, int gty)> _active = new();
    private readonly HashSet<(int gtx, int gty)> _lavaActive = new();
    private readonly List<(int gtx, int gty)> _order = new();
    private readonly List<(int gtx, int gty, byte fluid)> _changes = new();

    public int ActiveCount => _active.Count + _lavaActive.Count;
    public int WaterActiveCount => _active.Count;
    public int LavaActiveCount => _lavaActive.Count;

    // Queue a cell and the eight around it into both water and lava active sets.
    public void Wake(int gtx, int gty)
    {
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                var k = (gtx + dx, gty + dy);
                _active.Add(k);
                _lavaActive.Add(k);
            }
    }

    // Queue the wider horizontal band whose slope-seeking scan can observe a terrain or
    // source change at (gtx, gty): a floor break or wall placement up to
    // SlopeSearchDistance away can redirect a feeder's chosen side.
    public void WakeSlope(int gtx, int gty)
    {
        const int rx = SlopeSearchDistance + 1;
        for (int dx = -rx; dx <= rx; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                var k = (gtx + dx, gty + dy);
                _active.Add(k);
                _lavaActive.Add(k);
            }
    }

    public void Tick(ChunkMap chunks, int terrainFrame)
    {
        if (_active.Count > 0 && terrainFrame % StepFrames == 0)
            TickKind(chunks, _active, lavaPass: false);
        if (_lavaActive.Count > 0 && terrainFrame % LavaStepFrames == 0)
            TickKind(chunks, _lavaActive, lavaPass: true);
    }

    private void TickKind(ChunkMap chunks, HashSet<(int gtx, int gty)> active, bool lavaPass)
    {
        _order.Clear();
        foreach (var c in active) _order.Add(c);
        active.Clear();
        _order.Sort(static (a, b) => a.gty != b.gty ? a.gty.CompareTo(b.gty) : a.gtx.CompareTo(b.gtx));

        _changes.Clear();
        foreach (var (gtx, gty) in _order)
        {
            if (!chunks.IsChunkLoadedAt(gtx, gty)) continue;
            byte cur = chunks.GetCellFluid(gtx, gty);
            byte next = Next(chunks, gtx, gty, cur, lavaPass);
            if (next != cur) _changes.Add((gtx, gty, next));
        }
        foreach (var (gtx, gty, fluid) in _changes) chunks.SetCellFluid(gtx, gty, fluid);
    }

    private static bool MatchesKind(byte f, bool lavaPass)
        => lavaPass ? Fluid.IsLava(f) : Fluid.IsWater(f);

    private static byte Next(ChunkMap chunks, int gtx, int gty, byte cur, bool lavaPass)
    {
        if (!chunks.GetCellState(gtx, gty).IsOpen()) return Fluid.None;
        // Refuse to overwrite or drain a cell occupied by the opposite fluid kind.
        if (cur != Fluid.None && !MatchesKind(cur, lavaPass)) return cur;
        if (Fluid.IsSource(cur)) return cur;
        if (!chunks.IsChunkLoadedAt(gtx, gty - 1) || !chunks.IsChunkLoadedAt(gtx - 1, gty)
            || !chunks.IsChunkLoadedAt(gtx + 1, gty)) return cur;

        byte left = chunks.GetCellFluid(gtx - 1, gty), right = chunks.GetCellFluid(gtx + 1, gty);
        byte below = chunks.GetCellFluid(gtx, gty + 1);
        if (MatchesKind(left, lavaPass) && Fluid.IsSource(left)
            && MatchesKind(right, lavaPass) && Fluid.IsSource(right)
            && (Blocked(chunks, gtx, gty + 1) || (MatchesKind(below, lavaPass) && Fluid.IsSource(below))))
            return lavaPass ? Fluid.LavaSourceCell : Fluid.SourceCell;

        if (MatchesKind(chunks.GetCellFluid(gtx, gty - 1), lavaPass))
            return lavaPass ? Fluid.LavaFallingCell : Fluid.FallingCell;

        int best = Math.Max(
            Feed(chunks, gtx - 1, gty, left, +1, lavaPass),
            Feed(chunks, gtx + 1, gty, right, -1, lavaPass));

        // Smooth monotonic draining: if a non-falling flowing cell loses its feeder, step
        // down by 1 per fluid tick instead of reading back from its weaker downstream
        // neighbour and creating a checkerboard oscillation.
        if (cur != Fluid.None && !Fluid.IsFalling(cur))
        {
            int curStr = Fluid.Strength(cur);
            if (best < curStr)
            {
                int decayed = curStr - 1;
                return decayed >= 1 ? Fluid.Make(decayed, falling: false, source: false, lava: lavaPass) : Fluid.None;
            }
        }

        return best >= 1 ? Fluid.Make(best, falling: false, source: false, lava: lavaPass) : Fluid.None;
    }

    // Strength a side neighbour (nx, ny) hands on in direction `dirToMe` (-1 or +1):
    // one less than its own, only if it is supported below (so mid-air fluid falls 1-wide),
    // and only toward the closer drop-off(s) within SlopeSearchDistance.
    private static int Feed(ChunkMap chunks, int nx, int ny, byte f, int dirToMe, bool lavaPass)
    {
        if (!MatchesKind(f, lavaPass)) return 0;
        bool belowSolid = Blocked(chunks, nx, ny + 1);
        byte below = chunks.GetCellFluid(nx, ny + 1);
        bool belowSameSource = MatchesKind(below, lavaPass) && Fluid.IsSource(below);
        if (Fluid.IsSource(f))
        {
            // A lake surface source sits on another source and must spill out if its bank
            // breaks; a mid-air source sits over air/falling fluid and falls 1-wide.
            if (!belowSolid && !belowSameSource) return 0;
        }
        else if (!belowSolid)
        {
            return 0;
        }

        int distToMe  = DropDistance(chunks, nx, ny, dirToMe, lavaPass);
        int distOther = DropDistance(chunks, nx, ny, -dirToMe, lavaPass);
        if (distOther < distToMe) return 0;

        return Fluid.Strength(f) - 1;
    }

    // Distance (1..SlopeSearchDistance) to the nearest drop-off walking in `dir`, or
    // SlopeSearchDistance + 1 when blocked by a wall or flat for the whole scan window.
    private static int DropDistance(ChunkMap chunks, int sx, int sy, int dir, bool lavaPass)
    {
        const int none = SlopeSearchDistance + 1;
        for (int d = 1; d <= SlopeSearchDistance; d++)
        {
            int x = sx + dir * d;
            if (!chunks.IsChunkLoadedAt(x, sy) || !chunks.GetCellState(x, sy).IsOpen())
                return none;
            byte cellF = chunks.GetCellFluid(x, sy);
            if (cellF != Fluid.None && !MatchesKind(cellF, lavaPass))
                return none;
            byte below = chunks.GetCellFluid(x, sy + 1);
            bool belowSameSource = MatchesKind(below, lavaPass) && Fluid.IsSource(below);
            if (!Blocked(chunks, x, sy + 1) && !belowSameSource)
                return d;
        }
        return none;
    }

    // A cell fluid cannot enter: a block, or a chunk that is not loaded.
    private static bool Blocked(ChunkMap chunks, int gtx, int gty)
        => !chunks.IsChunkLoadedAt(gtx, gty) || !chunks.GetCellState(gtx, gty).IsOpen();

    // Snapshot/restore of the water active set (value-typed keys; null when empty).
    public (int gtx, int gty)[] Capture()
    {
        if (_active.Count == 0) return null;
        var a = new (int, int)[_active.Count];
        _active.CopyTo(a);
        return a;
    }

    public void Restore((int gtx, int gty)[] src)
    {
        _active.Clear();
        if (src == null) return;
        foreach (var c in src) _active.Add(c);
    }

    // Snapshot/restore of the lava active set (value-typed keys; null when empty).
    public (int gtx, int gty)[] CaptureLava()
    {
        if (_lavaActive.Count == 0) return null;
        var a = new (int, int)[_lavaActive.Count];
        _lavaActive.CopyTo(a);
        return a;
    }

    public void RestoreLava((int gtx, int gty)[] src)
    {
        _lavaActive.Clear();
        if (src == null) return;
        foreach (var c in src) _lavaActive.Add(c);
    }
}
