using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// What a body overlaps on the pass-through layers (-1 trunks, +1 leaves).
// Pure value, computed by ZLayerForces.Sample; EnvironmentContext.ZOverlap caches it.
public readonly struct ZOverlapSample
{
    public readonly float FrictionDrag;  // 1/s, area-weighted ZFriction of overlapped -1/+1 blocks
    public readonly float LeafOverlap;   // [0..1] fraction of the body inside +1 blocks
    public readonly float ClimbOverlap;  // climbable -1 area (body + edge slack) / body area
    public readonly float ClimbCenterX;  // area-weighted center X of the climbable cells (NaN if none)
    public readonly float ClimbMinX;     // horizontal extent of the overlapped climbable cells
    public readonly float ClimbMaxX;
    public readonly float ClimbAboveX;   // center X of climbable cells just above the head (NaN if none):
                                         // where a leaning trunk goes next

    public const float MinClimbOverlap = 0.14f;
    public bool HasClimbSurface => ClimbOverlap >= MinClimbOverlap;
    public bool HasClimbAbove   => !float.IsNaN(ClimbAboveX);

    public ZOverlapSample(float frictionDrag, float leafOverlap, float climbOverlap,
                          float climbCenterX, float climbMinX, float climbMaxX, float climbAboveX)
    {
        FrictionDrag = frictionDrag;
        LeafOverlap  = leafOverlap;
        ClimbOverlap = climbOverlap;
        ClimbCenterX = climbCenterX;
        ClimbMinX    = climbMinX;
        ClimbMaxX    = climbMaxX;
        ClimbAboveX  = climbAboveX;
    }
}

// Passive drag from blocks on the -1 / +1 layers (Plans/TODO_GROUP_D_PLAN.md §2.6 A),
// the z-layer twin of FluidForces. A body touching no layer block is left exactly as it was.
public static class ZLayerForces
{
    // Extra horizontal reach for catching a trunk, so hugging the bark edge still counts.
    public const float ClimbEdgeSlack = 3f;
    public const float MaxZFrictionDrag = 8f;
    // Projectiles and clods feel a fraction of the drag (FluidForces' current scale).
    public const float ProjectileScale = 0.35f;

    public static ZOverlapSample Sample(PhysicsBody body, ChunkMap chunks)
    {
        if (chunks == null) return default;
        var b = body.Bounds;
        float bw = b.Width, bh = b.Height;
        float bodyArea = bw * bh;
        if (bodyArea <= 1e-4f) return default;

        const int T = Chunk.TileSize;
        float left = b.Left, right = b.Right, top = b.Top, bottom = b.Bottom;
        float cl = left - ClimbEdgeSlack, cr = right + ClimbEdgeSlack;
        int x0 = (int)MathF.Floor(cl / T);
        int x1 = (int)MathF.Floor((cr - 1e-4f) / T);
        int y0 = (int)MathF.Floor(top / T);
        int y1 = (int)MathF.Floor((bottom - 1e-4f) / T);

        float drag = FrictionDrag(body, chunks);
        float leafArea = 0f, climbArea = 0f, climbXSum = 0f;
        float climbMin = float.PositiveInfinity, climbMax = float.NegativeInfinity;

        for (int gx = x0; gx <= x1; gx++)
        {
            float cellL = gx * T, cellR = cellL + T;
            float iw  = MathF.Min(right, cellR) - MathF.Max(left, cellL);   // body only
            float ciw = MathF.Min(cr, cellR) - MathF.Max(cl, cellL);        // body + slack
            if (ciw <= 0f) continue;

            for (int gy = y0; gy <= y1; gy++)
            {
                float ih = MathF.Min(bottom, (gy + 1) * T) - MathF.Max(top, gy * T);
                if (ih <= 0f) continue;

                if (iw > 0f && chunks.GetCellState(gx, gy, TileZLayer.Foreground) == TileState.Solid)
                    leafArea += iw * ih;

                if (chunks.GetCellState(gx, gy, TileZLayer.Background) != TileState.Solid) continue;
                // A mid block in front hides the back block: nothing to touch or grip.
                if (chunks.GetCellState(gx, gy) == TileState.Solid) continue;
                if (!MaterialStrengths.IsZClimbable(chunks.GetCellType(gx, gy, TileZLayer.Background))) continue;

                float a = ciw * ih;
                climbArea += a;
                climbXSum += a * (cellL + T * 0.5f);
                climbMin = MathF.Min(climbMin, cellL);
                climbMax = MathF.Max(climbMax, cellR);
            }
        }

        float aboveX = ClimbCellsAbove(chunks, body.Position.X, y0);

        if (drag <= 0f && climbArea <= 0f && leafArea <= 0f)
            return new ZOverlapSample(0f, 0f, 0f, float.NaN, float.NaN, float.NaN, aboveX);
        return new ZOverlapSample(
            drag,
            Math.Clamp(leafArea / bodyArea, 0f, 1f),
            climbArea / bodyArea,
            climbArea > 0f ? climbXSum / climbArea : float.NaN,
            climbArea > 0f ? climbMin : float.NaN,
            climbArea > 0f ? climbMax : float.NaN,
            aboveX);
    }

    // Mean center X of the visible climbable -1 cells in the row above the body's top row,
    // within a tile and a half of the body's center. NaN when there are none.
    private static float ClimbCellsAbove(ChunkMap chunks, float x, int topRow)
    {
        const int T = Chunk.TileSize;
        int gy = topRow - 1;
        int gx0 = (int)MathF.Floor((x - 1.5f * T) / T);
        int gx1 = (int)MathF.Floor((x + 1.5f * T) / T);
        float sum = 0f; int n = 0;
        for (int gx = gx0; gx <= gx1; gx++)
        {
            if (chunks.GetCellState(gx, gy, TileZLayer.Background) != TileState.Solid) continue;
            if (chunks.GetCellState(gx, gy) == TileState.Solid) continue;
            if (!MaterialStrengths.IsZClimbable(chunks.GetCellType(gx, gy, TileZLayer.Background))) continue;
            sum += gx * T + T * 0.5f;
            n++;
        }
        return n > 0 ? sum / n : float.NaN;
    }

    // Direction-exact semi-implicit drag; runs beside FluidForces.Apply, before the sweep.
    public static void Apply(List<PhysicsBody> bodies, ChunkMap chunks, float dt)
    {
        if (chunks == null || dt <= 0f) return;
        foreach (var b in bodies)
        {
            if (b.Frozen || b.FluidResponse == FluidResponse.None) continue;
            if (b.IgnoreTiles && b.FluidResponse == FluidResponse.Standard) continue;
            float drag = FrictionDrag(b, chunks);
            if (drag <= 0f) continue;
            if (b.FluidResponse == FluidResponse.Projectile) drag *= ProjectileScale;
            b.Velocity /= 1f + drag * dt;
        }
    }

    // The drag alone, without the climb bookkeeping (most bodies touch nothing).
    private static float FrictionDrag(PhysicsBody body, ChunkMap chunks)
    {
        var b = body.Bounds;
        float bodyArea = b.Width * b.Height;
        if (bodyArea <= 1e-4f) return 0f;
        const int T = Chunk.TileSize;
        int x0 = (int)MathF.Floor(b.Left / T);
        int x1 = (int)MathF.Floor((b.Right - 1e-4f) / T);
        int y0 = (int)MathF.Floor(b.Top / T);
        int y1 = (int)MathF.Floor((b.Bottom - 1e-4f) / T);
        float drag = 0f;
        for (int gx = x0; gx <= x1; gx++)
        {
            float iw = MathF.Min(b.Right, (gx + 1) * T) - MathF.Max(b.Left, gx * T);
            if (iw <= 0f) continue;
            for (int gy = y0; gy <= y1; gy++)
            {
                float ih = MathF.Min(b.Bottom, (gy + 1) * T) - MathF.Max(b.Top, gy * T);
                if (ih <= 0f) continue;
                float frac = iw * ih / bodyArea;
                if (chunks.GetCellState(gx, gy, TileZLayer.Foreground) == TileState.Solid)
                    drag += MaterialStrengths.ZFrictionFor(chunks.GetCellType(gx, gy, TileZLayer.Foreground)) * frac;
                if (chunks.GetCellState(gx, gy, TileZLayer.Background) == TileState.Solid
                    && chunks.GetCellState(gx, gy) != TileState.Solid)
                    drag += MaterialStrengths.ZFrictionFor(chunks.GetCellType(gx, gy, TileZLayer.Background)) * frac;
            }
        }
        return MathF.Min(drag, MaxZFrictionDrag);
    }
}
