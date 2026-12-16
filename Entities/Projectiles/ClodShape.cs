using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Compact 16x16 binary occupancy grid (256 bits = 32 bytes) representing a clod's
// smoothed cellular-automata silhouette. Value-typed so it rides directly inside
// EntityData for rollback-safe snapshots without heap allocations.
public struct ClodShapeMask : IEquatable<ClodShapeMask>
{
    public const int GridSize = 16;

    public ulong R0; // rows 0..3
    public ulong R1; // rows 4..7
    public ulong R2; // rows 8..11
    public ulong R3; // rows 12..15

    public readonly bool IsEmpty => (R0 | R1 | R2 | R3) == 0UL;

    public readonly bool Get(int x, int y)
    {
        if ((uint)x >= GridSize || (uint)y >= GridSize) return false;
        int bit = (y & 3) * GridSize + x;
        ulong row = (y >> 2) switch { 0 => R0, 1 => R1, 2 => R2, _ => R3 };
        return ((row >> bit) & 1UL) != 0UL;
    }

    public void Set(int x, int y)
    {
        if ((uint)x >= GridSize || (uint)y >= GridSize) return;
        ulong bit = 1UL << ((y & 3) * GridSize + x);
        switch (y >> 2)
        {
            case 0: R0 |= bit; break;
            case 1: R1 |= bit; break;
            case 2: R2 |= bit; break;
            default: R3 |= bit; break;
        }
    }

    public readonly int PopCount()
        => System.Numerics.BitOperations.PopCount(R0)
         + System.Numerics.BitOperations.PopCount(R1)
         + System.Numerics.BitOperations.PopCount(R2)
         + System.Numerics.BitOperations.PopCount(R3);

    public readonly ulong Hash64()
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime  = 1099511628211UL;
        ulong h = offset;
        h = (h ^ R0) * prime;
        h = (h ^ R1) * prime;
        h = (h ^ R2) * prime;
        h = (h ^ R3) * prime;
        return h;
    }

    public readonly bool Equals(ClodShapeMask other)
        => R0 == other.R0 && R1 == other.R1 && R2 == other.R2 && R3 == other.R3;

    public override readonly bool Equals(object obj) => obj is ClodShapeMask m && Equals(m);
    public override readonly int GetHashCode() => HashCode.Combine(R0, R1, R2, R3);
    public static bool operator ==(ClodShapeMask a, ClodShapeMask b) => a.Equals(b);
    public static bool operator !=(ClodShapeMask a, ClodShapeMask b) => !a.Equals(b);
}

// Builds a clod's visual and rough-collision shape from the terrain cells that were
// pulled out to create it: stamps those blocks onto a 16x16 grid and runs 3 steps of
// an area-preserving smoothing cellular automata tuned toward fairly circular yet
// visibly varied rock silhouettes. Pure deterministic math, zero allocations in Build.
public static class ClodShape
{
    public const int GridSize    = ClodShapeMask.GridSize;
    public const int SmoothSteps = 3;

    private const float RadialBiasWeight = 0.42f;
    private const int   MinTargetCells   = 60;
    private const int   MaxTargetCells   = 88;
    private const int   InnerCells       = (GridSize - 2) * (GridSize - 2); // 14x14 = 196

    // Rounded 5x5 neighborhood offsets (21 cells: dx^2 + dy^2 <= 5).
    private static readonly (int Dx, int Dy)[] Disk5 = BuildDisk5();
    private static (int Dx, int Dy)[] BuildDisk5()
    {
        var list = new System.Collections.Generic.List<(int, int)>(21);
        for (int dy = -2; dy <= 2; dy++)
        for (int dx = -2; dx <= 2; dx++)
            if (dx * dx + dy * dy <= 5) list.Add((dx, dy));
        return list.ToArray();
    }

    public static ClodShapeMask Build(ReadOnlySpan<(int Gtx, int Gty)> cells)
    {
        if (cells.Length == 0) return DefaultCircle();

        int minX = cells[0].Gtx, maxX = minX;
        int minY = cells[0].Gty, maxY = minY;
        float sumX = 0f, sumY = 0f;
        for (int i = 0; i < cells.Length; i++)
        {
            int x = cells[i].Gtx, y = cells[i].Gty;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
            sumX += x;
            sumY += y;
        }
        float cx = sumX / cells.Length + 0.5f;
        float cy = sumY / cells.Length + 0.5f;
        int span = Math.Max(maxX - minX + 1, maxY - minY + 1);
        // Scale pulled cluster into ~10.5 cells of the 16x16 grid; a single block stamps
        // a 6x6 core so the 3 CA steps round its corners cleanly instead of leaving a square.
        float sub = span == 1 ? 6.0f : MathF.Min(4.5f, 10.5f / span);

        Span<byte> grid = stackalloc byte[GridSize * GridSize];
        Span<byte> next = stackalloc byte[GridSize * GridSize];
        grid.Clear();

        for (int i = 0; i < cells.Length; i++)
        {
            float x0 = (cells[i].Gtx - cx) * sub + GridSize * 0.5f;
            float y0 = (cells[i].Gty - cy) * sub + GridSize * 0.5f;
            float x1 = x0 + sub;
            float y1 = y0 + sub;
            for (int y = 1; y < GridSize - 1; y++)
            {
                float py = y + 0.5f;
                if (py < y0 || py >= y1) continue;
                for (int x = 1; x < GridSize - 1; x++)
                {
                    float px = x + 0.5f;
                    if (px >= x0 && px < x1) grid[y * GridSize + x] = 1;
                }
            }
        }

        int initCount = 0;
        for (int i = 0; i < grid.Length; i++) initCount += grid[i];
        if (initCount == 0) return DefaultCircle();

        int targetCount = Math.Clamp(initCount, MinTargetCells, MaxTargetCells);
        float rEq = MathF.Sqrt(targetCount / MathF.PI);

        Span<float> scores = stackalloc float[InnerCells];
        Span<float> dists  = stackalloc float[InnerCells];
        Span<int>   order  = stackalloc int[InnerCells];

        for (int step = 0; step < SmoothSteps; step++)
        {
            float gx = 0f, gy = 0f;
            int filled = 0;
            for (int y = 1; y < GridSize - 1; y++)
            for (int x = 1; x < GridSize - 1; x++)
                if (grid[y * GridSize + x] != 0)
                {
                    gx += x + 0.5f;
                    gy += y + 0.5f;
                    filled++;
                }
            if (filled == 0) break;
            gx /= filled;
            gy /= filled;

            int idx = 0;
            for (int y = 1; y < GridSize - 1; y++)
            for (int x = 1; x < GridSize - 1; x++)
            {
                int n3 = 0;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    n3 += grid[(y + dy) * GridSize + (x + dx)];

                int n5 = 0;
                for (int k = 0; k < Disk5.Length; k++)
                {
                    int nx = x + Disk5[k].Dx;
                    int ny = y + Disk5[k].Dy;
                    if ((uint)nx < GridSize && (uint)ny < GridSize)
                        n5 += grid[ny * GridSize + nx];
                }

                float dxC = (x + 0.5f) - gx;
                float dyC = (y + 0.5f) - gy;
                float dist = MathF.Sqrt(dxC * dxC + dyC * dyC);
                float u = dist / rEq;
                scores[idx] = 0.40f * (n3 / 9f) + 0.60f * (n5 / (float)Disk5.Length) + RadialBiasWeight * (1f - u);
                dists[idx]  = dist;
                order[idx]  = idx;
                idx++;
            }

            // Deterministic partial selection of the top `targetCount` cells (descending score,
            // tie-broken by closer distance to centroid, then descending cell index).
            for (int i = 0; i < targetCount; i++)
            {
                int best = i;
                for (int j = i + 1; j < InnerCells; j++)
                {
                    int a = order[j], b = order[best];
                    float sa = scores[a], sb = scores[b];
                    bool better = sa > sb + 1e-6f
                        || (MathF.Abs(sa - sb) <= 1e-6f && (dists[a] < dists[b] - 1e-6f
                        || (MathF.Abs(dists[a] - dists[b]) <= 1e-6f && a > b)));
                    if (better) best = j;
                }
                if (best != i) (order[i], order[best]) = (order[best], order[i]);
            }

            next.Clear();
            for (int i = 0; i < targetCount; i++)
            {
                int cell = order[i];
                int cxI = (cell % (GridSize - 2)) + 1;
                int cyI = (cell / (GridSize - 2)) + 1;
                next[cyI * GridSize + cxI] = 1;
            }
            next.CopyTo(grid);
        }

        ClodShapeMask mask = default;
        for (int y = 0; y < GridSize; y++)
        for (int x = 0; x < GridSize; x++)
            if (grid[y * GridSize + x] != 0) mask.Set(x, y);
        return mask;
    }

    public static ClodShapeMask DefaultCircle()
    {
        ClodShapeMask mask = default;
        const float r2 = 4.65f * 4.65f;
        for (int y = 1; y < GridSize - 1; y++)
        for (int x = 1; x < GridSize - 1; x++)
        {
            float dx = x + 0.5f - GridSize * 0.5f;
            float dy = y + 0.5f - GridSize * 0.5f;
            if (dx * dx + dy * dy <= r2) mask.Set(x, y);
        }
        return mask;
    }

    // Centroid (in grid coordinates 0..16) and equivalent-area radius (in grid cells).
    public static bool ComputeStats(in ClodShapeMask mask, out Vector2 centroid, out float eqRadius)
    {
        float sx = 0f, sy = 0f;
        int n = 0;
        for (int y = 0; y < GridSize; y++)
        for (int x = 0; x < GridSize; x++)
            if (mask.Get(x, y))
            {
                sx += x + 0.5f;
                sy += y + 0.5f;
                n++;
            }
        if (n == 0) { centroid = new Vector2(GridSize * 0.5f); eqRadius = 4.5f; return false; }
        centroid = new Vector2(sx / n, sy / n);
        eqRadius = MathF.Sqrt(n / MathF.PI);
        return true;
    }

    // Builds a strictly convex polygon approximating the CA silhouette, centered at the
    // clod's centroid and scaled so its area-equivalent radius matches `drawRadius`.
    // Simplified to at most `maxVertices` so SAT collision remains fast.
    public static Polygon BuildCollisionPolygon(in ClodShapeMask mask, float drawRadius, int maxVertices = 12)
    {
        if (mask.IsEmpty || !ComputeStats(in mask, out var centroid, out float eqRadius))
            return Polygon.CreateRegular(drawRadius, maxVertices);

        // Collect boundary cell centers (inset slightly from outer corner to match smoothed rim).
        Span<Vector2> pts = stackalloc Vector2[GridSize * GridSize];
        int count = 0;
        for (int y = 0; y < GridSize; y++)
        for (int x = 0; x < GridSize; x++)
        {
            if (!mask.Get(x, y)) continue;
            // Only boundary cells can lie on the convex hull.
            if (mask.Get(x - 1, y) && mask.Get(x + 1, y) && mask.Get(x, y - 1) && mask.Get(x, y + 1))
                continue;
            // Push cell center outward by 0.42 cells along its outward normal so the hull
            // hugs the visual boundary rather than shrinking half a cell inward.
            float ox = (mask.Get(x - 1, y) ? 0f : -1f) + (mask.Get(x + 1, y) ? 0f : 1f);
            float oy = (mask.Get(x, y - 1) ? 0f : -1f) + (mask.Get(x, y + 1) ? 0f : 1f);
            float olen = MathF.Sqrt(ox * ox + oy * oy);
            float px = x + 0.5f + (olen > 1e-4f ? ox / olen * 0.42f : 0f);
            float py = y + 0.5f + (olen > 1e-4f ? oy / olen * 0.42f : 0f);
            pts[count++] = new Vector2(px - centroid.X, py - centroid.Y);
        }
        if (count < 3) return Polygon.CreateRegular(drawRadius, maxVertices);

        // Sort lexicographically (X, then Y) for Andrew's monotone chain convex hull.
        for (int i = 1; i < count; i++)
        {
            var key = pts[i];
            int j = i - 1;
            while (j >= 0 && (pts[j].X > key.X || (pts[j].X == key.X && pts[j].Y > key.Y)))
            {
                pts[j + 1] = pts[j];
                j--;
            }
            pts[j + 1] = key;
        }

        Span<Vector2> hull = stackalloc Vector2[count * 2];
        int k = 0;
        for (int i = 0; i < count; i++)
        {
            while (k >= 2 && Cross(hull[k - 2], hull[k - 1], pts[i]) <= 1e-4f) k--;
            hull[k++] = pts[i];
        }
        int lower = k + 1;
        for (int i = count - 2; i >= 0; i--)
        {
            while (k >= lower && Cross(hull[k - 2], hull[k - 1], pts[i]) <= 1e-4f) k--;
            hull[k++] = pts[i];
        }
        int hCount = k - 1; // last point repeats first
        if (hCount < 3) return Polygon.CreateRegular(drawRadius, maxVertices);

        // Simplify down to <= maxVertices by iteratively removing the vertex whose triangle
        // with its neighbors has the smallest area (preserves strict convexity).
        while (hCount > maxVertices)
        {
            int drop = 0;
            float minArea = float.MaxValue;
            for (int i = 0; i < hCount; i++)
            {
                var prev = hull[(i - 1 + hCount) % hCount];
                var curr = hull[i];
                var next = hull[(i + 1) % hCount];
                float area = MathF.Abs(Cross(prev, curr, next));
                if (area < minArea) { minArea = area; drop = i; }
            }
            for (int i = drop; i < hCount - 1; i++) hull[i] = hull[i + 1];
            hCount--;
        }

        float scale = drawRadius / MathF.Max(1f, eqRadius);
        float minR = drawRadius * 0.55f;
        float maxR = drawRadius * 1.55f;
        var verts = new Vector2[hCount];
        for (int i = 0; i < hCount; i++)
        {
            var v = hull[i] * scale;
            float len = v.Length();
            if (len > maxR && len > 1e-4f) v *= maxR / len;
            else if (len < minR && len > 1e-4f) v *= minR / len;
            verts[i] = v;
        }
        return new Polygon(verts);
    }

    private static float Cross(Vector2 o, Vector2 a, Vector2 b)
        => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
}
