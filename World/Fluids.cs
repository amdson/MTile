using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// The fluid byte stored on Tile.Fluid. Low nibble = strength 1..8 (how far the fluid can
// still spread sideways); flags mark a source and a falling column. One fluid kind today
// (water); bit 7 is reserved for a second kind (lava).
public static class Fluid
{
    public const byte None         = 0;
    public const byte StrengthMask = 0x0F;
    public const byte FallingFlag  = 0x10;
    public const byte SourceFlag   = 0x20;
    public const int  MaxStrength  = 8;

    public const byte SourceCell  = SourceFlag  | MaxStrength;   // permanent, authored
    public const byte FallingCell = FallingFlag | MaxStrength;   // fed from the cell above

    // Top-surface height of an uncovered source cell in pixels (7/8 of Chunk.TileSize),
    // matching Minecraft's slightly recessed water line below dry banks.
    public const float SurfaceMaxPx = Chunk.TileSize * 0.875f;

    public static bool IsSource(byte f)  => (f & SourceFlag) != 0;
    public static bool IsFalling(byte f) => (f & FallingFlag) != 0;
    public static int  Strength(byte f)  => f & StrengthMask;
    // Source and falling cells are full-strength; falling or covered cells fill the full tile.
    public static bool IsFull(byte f)    => (f & (SourceFlag | FallingFlag)) != 0;

    // Height of the water column inside (gtx, gty) in world pixels [0, Chunk.TileSize].
    // Shared by physics submersion sampling and rendering so the visible waterline and
    // physical surface match exactly.
    public static float SurfaceHeightPx(ChunkMap chunks, int gtx, int gty)
    {
        byte f = chunks.GetCellFluid(gtx, gty);
        if (f == None) return 0f;
        if (IsFalling(f) || chunks.GetCellFluid(gtx, gty - 1) != None)
            return Chunk.TileSize;
        return SurfaceMaxPx * Strength(f) / MaxStrength;
    }

    // World Y coordinate of the top surface of water in (gtx, gty). Caller should ensure
    // the cell actually contains fluid.
    public static float SurfaceTopY(ChunkMap chunks, int gtx, int gty)
        => (gty + 1) * Chunk.TileSize - SurfaceHeightPx(chunks, gtx, gty);

    // Effective hydraulic head (1..8) used for computing local flow gradients.
    private static int FlowHead(ChunkMap chunks, int gtx, int gty, byte f)
        => IsFull(f) || chunks.GetCellFluid(gtx, gty - 1) != None ? MaxStrength : Strength(f);

    // Deterministic flow direction vector (unit length, or Zero for calm water).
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
            if (nf != None)
            {
                int nh = FlowHead(chunks, nx, gty, nf);
                fx += dir * (h0 - nh);
            }
            else if (chunks.GetCellState(nx, gty).IsOpen()
                     && chunks.GetCellFluid(nx, gty + 1) != None)
            {
                // Water tipping over an open ledge into the column beside us.
                fx += dir * h0;
            }
        }

        float fy = 0f;
        if (IsFalling(f))
            fy += MaxStrength;
        else if (IsFalling(chunks.GetCellFluid(gtx, gty - 1)))
            fy += MaxStrength * 0.5f;   // waterfall plunging into the lake surface

        if (fx == 0f && fy == 0f) return Vector2.Zero;
        var v = new Vector2(fx, fy);
        float len = v.Length();
        return len > 1e-4f ? v / len : Vector2.Zero;
    }
}

// Minecraft-style fluid stepper (source + flow levels, nothing conserved). Levels live on
// the dense tiles and roll back through the terrain journal; the only state here is the
// ACTIVE SET, the cells whose neighbourhood changed since they were last evaluated. A
// settled lake has an empty set and costs nothing.
//
// The update is double-buffered without a second grid. Every `StepFrames` frames:
//   1. take the active set (sorted, so the journal order is the same on every peer);
//   2. compute each cell's next level from the CURRENT grid, read-only, collecting
//      (cell, level) for the ones that differ;
//   3. apply the collected changes through ChunkMap.SetCellFluid, which journals each
//      and wakes its neighbours for the next step.
// No cell is written during (2), so the result does not depend on evaluation order and
// (2) could be split across threads per chunk without changing the outcome.
//
// A cell's next level is a pure function of its neighbours:
//   - a source stays a source;
//   - an open cell between two sources, resting on a block or a source, becomes a source
//     (pools heal);
//   - fluid directly above makes it a full falling cell;
//   - otherwise it takes the strongest eligible side neighbour's strength minus one:
//       * mid-air sources and falling columns fall 1-wide (no sideways spread until
//         resting on a block, or for sources, resting on a block or source);
//       * slope-seeking: a cell with a drop-off within `SlopeSearchDistance` on one side
//         only spreads toward the closer drop-off(s);
//   - when a flowing cell's feeders drop below its current strength, it decays smoothly
//     by 1 per step instead of oscillating.
// A cell whose above/left/right neighbour is in an unloaded chunk holds its level; the
// chunk's arrival wakes it (ChunkMap.WakeChunkFluids).
public sealed class Fluids
{
    // Frames between fluid steps: 4 = 15 steps a second, so a waterfall drops 15 cells/s.
    public const int StepFrames = 4;

    // Horizontal lookahead for Minecraft-style slope-seeking (nearest drop-off).
    public const int SlopeSearchDistance = 4;

    private readonly HashSet<(int gtx, int gty)> _active = new();
    private readonly List<(int gtx, int gty)> _order = new();
    private readonly List<(int gtx, int gty, byte fluid)> _changes = new();

    public int ActiveCount => _active.Count;

    // Queue a cell and the eight around it. Sufficient for flowing-level propagation.
    public void Wake(int gtx, int gty)
    {
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                _active.Add((gtx + dx, gty + dy));
    }

    // Queue the wider horizontal band whose slope-seeking scan can observe a terrain or
    // source change at (gtx, gty): a floor break or wall placement up to
    // SlopeSearchDistance away can redirect a feeder's chosen side.
    public void WakeSlope(int gtx, int gty)
    {
        const int rx = SlopeSearchDistance + 1;
        for (int dx = -rx; dx <= rx; dx++)
            for (int dy = -1; dy <= 1; dy++)
                _active.Add((gtx + dx, gty + dy));
    }

    public void Tick(ChunkMap chunks, int terrainFrame)
    {
        if (_active.Count == 0 || terrainFrame % StepFrames != 0) return;

        _order.Clear();
        foreach (var c in _active) _order.Add(c);
        _active.Clear();
        _order.Sort(static (a, b) => a.gty != b.gty ? a.gty.CompareTo(b.gty) : a.gtx.CompareTo(b.gtx));

        _changes.Clear();
        foreach (var (gtx, gty) in _order)
        {
            if (!chunks.IsChunkLoadedAt(gtx, gty)) continue;
            byte cur = chunks.GetCellFluid(gtx, gty);
            byte next = Next(chunks, gtx, gty, cur);
            if (next != cur) _changes.Add((gtx, gty, next));
        }
        foreach (var (gtx, gty, fluid) in _changes) chunks.SetCellFluid(gtx, gty, fluid);
    }

    private static byte Next(ChunkMap chunks, int gtx, int gty, byte cur)
    {
        if (!chunks.GetCellState(gtx, gty).IsOpen()) return Fluid.None;
        if (Fluid.IsSource(cur)) return cur;
        if (!chunks.IsChunkLoadedAt(gtx, gty - 1) || !chunks.IsChunkLoadedAt(gtx - 1, gty)
            || !chunks.IsChunkLoadedAt(gtx + 1, gty)) return cur;

        byte left = chunks.GetCellFluid(gtx - 1, gty), right = chunks.GetCellFluid(gtx + 1, gty);
        if (Fluid.IsSource(left) && Fluid.IsSource(right)
            && (Blocked(chunks, gtx, gty + 1) || Fluid.IsSource(chunks.GetCellFluid(gtx, gty + 1))))
            return Fluid.SourceCell;

        if (chunks.GetCellFluid(gtx, gty - 1) != Fluid.None) return Fluid.FallingCell;

        int best = Math.Max(Feed(chunks, gtx - 1, gty, left, +1), Feed(chunks, gtx + 1, gty, right, -1));

        // Smooth monotonic draining: if a non-falling flowing cell loses its feeder, step
        // down by 1 per fluid tick instead of reading back from its weaker downstream
        // neighbour and creating a checkerboard oscillation.
        if (cur != Fluid.None && !Fluid.IsFalling(cur))
        {
            int curStr = Fluid.Strength(cur);
            if (best < curStr)
            {
                int decayed = curStr - 1;
                return decayed >= 1 ? (byte)decayed : Fluid.None;
            }
        }

        return best >= 1 ? (byte)best : Fluid.None;
    }

    // Strength a side neighbour (nx, ny) hands on in direction `dirToMe` (-1 or +1):
    // one less than its own, only if it is supported below (so mid-air water falls 1-wide),
    // and only toward the closer drop-off(s) within SlopeSearchDistance.
    private static int Feed(ChunkMap chunks, int nx, int ny, byte f, int dirToMe)
    {
        if (f == Fluid.None) return 0;
        bool belowSolid = Blocked(chunks, nx, ny + 1);
        if (Fluid.IsSource(f))
        {
            // A lake surface source sits on another source and must spill out if its bank
            // breaks; a mid-air source sits over air/falling water and falls 1-wide.
            if (!belowSolid && !Fluid.IsSource(chunks.GetCellFluid(nx, ny + 1))) return 0;
        }
        else if (!belowSolid)
        {
            return 0;
        }

        int distToMe  = DropDistance(chunks, nx, ny, dirToMe);
        int distOther = DropDistance(chunks, nx, ny, -dirToMe);
        if (distOther < distToMe) return 0;

        return Fluid.Strength(f) - 1;
    }

    // Distance (1..SlopeSearchDistance) to the nearest drop-off walking in `dir`, or
    // SlopeSearchDistance + 1 when blocked by a wall or flat for the whole scan window.
    private static int DropDistance(ChunkMap chunks, int sx, int sy, int dir)
    {
        const int none = SlopeSearchDistance + 1;
        for (int d = 1; d <= SlopeSearchDistance; d++)
        {
            int x = sx + dir * d;
            if (!chunks.IsChunkLoadedAt(x, sy) || !chunks.GetCellState(x, sy).IsOpen())
                return none;
            if (!Blocked(chunks, x, sy + 1) && !Fluid.IsSource(chunks.GetCellFluid(x, sy + 1)))
                return d;
        }
        return none;
    }

    // A cell fluid cannot enter: a block, or a chunk that is not loaded.
    private static bool Blocked(ChunkMap chunks, int gtx, int gty)
        => !chunks.IsChunkLoadedAt(gtx, gty) || !chunks.GetCellState(gtx, gty).IsOpen();

    // Snapshot/restore of the active set (value-typed keys; null when empty).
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
}
