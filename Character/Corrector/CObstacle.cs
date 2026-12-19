using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// One facet of the tile C-obstacle: a half-plane (relative to the TILE CENTER)
// of the Minkowski sum  tile ⊕ (−body). The body center is inside the obstacle
// (i.e. the body overlaps the tile) iff dot(rel, Normal) < Offset for EVERY
// facet. Exposure masks: the facet lies on the interior of the C-space union —
// and must be pruned — when the masked neighbor tile(s) are solid (axis facets:
// the face neighbor; corner bevels: either adjacent axis neighbor).
public struct CFacet
{
    public Vector2 Normal;    // unit, outward
    public float   Offset;    // support of tile + support of reflected body
    public int     MaskDx1, MaskDy1;
    public int     MaskDx2, MaskDy2;
    public bool    TwoMasks;
}

// The C-space obstacle template for a convex body vs the unit tile — computed
// once per body polygon and stamped at every solid tile (the tile grid itself is
// the spatial index; the union boundary stays implicit). Facet set = tile axis
// normals ∪ reflected-body edge normals, offsets = summed supports. For the
// player hexagon this is ~8 facets, four of them the corner bevels that make
// lips and corners visible to planning as real geometry.
public sealed class CObstacleTemplate
{
    public CFacet[] Facets;
    public float    Reach;     // max Offset — cell-gather radius for queries
    public float    XExtent;   // horizontal support — the obstacle's half-width

    // The obstacle's TOP surface (y-down: smallest boundary y) at horizontal
    // offset dx from the tile center, as a center-relative y. This is the height
    // a body center rests at over this tile — flat over the up facet, sloping
    // down the corner bevels near the edges (which is what makes the floor
    // envelope ramp smoothly over lips). Invalid outside the horizontal extent.
    public float TopSurfaceRy(float dx, out bool valid)
    {
        valid = MathF.Abs(dx) <= XExtent;
        if (!valid) return 0f;
        float best = float.MinValue;
        foreach (var f in Facets)
        {
            if (f.Normal.Y > -0.1f) continue;   // upward-ish facets only
            float ry = (f.Offset - f.Normal.X * dx) / f.Normal.Y;
            if (ry > best) best = ry;
        }
        return best;
    }

    // Exact maximum penetration depth (px) of a body centered at `pos` into any
    // solid tile's uninflated C-obstacle (0 = clear or flush). Used by the clip
    // filter (PathTracker.IsPolylineClear) to decide when an authored Hermite
    // clip collides with terrain and needs the lattice fallback.
    public float Penetration(ChunkMap chunks, Vector2 pos)
    {
        int ts = Chunk.TileSize;
        float half = ts * 0.5f;
        int cMin = (int)MathF.Floor((pos.X - Reach) / ts), cMax = (int)MathF.Ceiling((pos.X + Reach) / ts) - 1;
        int rMin = (int)MathF.Floor((pos.Y - Reach) / ts), rMax = (int)MathF.Ceiling((pos.Y + Reach) / ts) - 1;
        float maxPen = 0f;
        for (int gtx = cMin; gtx <= cMax; gtx++)
        for (int gty = rMin; gty <= rMax; gty++)
        {
            if (!chunks.IsSolidCell(gtx, gty)) continue;
            var rel = new Vector2(pos.X - (gtx * ts + half), pos.Y - (gty * ts + half));
            float minDepth = float.MaxValue;
            for (int f = 0; f < Facets.Length; f++)
            {
                float d = Facets[f].Offset - Vector2.Dot(rel, Facets[f].Normal);
                if (d <= 0f) { minDepth = 0f; break; }
                if (d < minDepth) minDepth = d;
            }
            if (minDepth > maxPen) maxPen = minDepth;
        }
        return maxPen;
    }

    // Small static memo keyed on the polygon instance. Determinism audit: the
    // template is a PURE function of the polygon, so a hit and a rebuild return
    // identical values — the cache can never make two runs (or a restore-replay)
    // diverge, which is what exempts it from the "no sim-affecting static
    // mutable state" rule. Four slots because up to three distinct polygons
    // query per frame (two players + the feasibility probe); a single slot
    // would thrash and reallocate on every alternation.
    private const int MemoSlots = 4;
    private static readonly Polygon[]           _memoKeys = new Polygon[MemoSlots];
    private static readonly CObstacleTemplate[] _memoVals = new CObstacleTemplate[MemoSlots];
    private static int _memoNext;

    public static CObstacleTemplate For(Polygon body)
    {
        for (int i = 0; i < MemoSlots; i++)
            if (ReferenceEquals(_memoKeys[i], body))
                return _memoVals[i];
        var built = Build(body);
        _memoKeys[_memoNext] = body;
        _memoVals[_memoNext] = built;
        _memoNext = (_memoNext + 1) % MemoSlots;
        return built;
    }

    public static CObstacleTemplate Build(Polygon body)
    {
        var verts = body.GetVertices(Vector2.Zero);
        int m = verts.Length;
        float h = Chunk.TileSize * 0.5f;

        var candidates = new List<Vector2>
        {
            new(1f, 0f), new(-1f, 0f), new(0f, 1f), new(0f, -1f),
        };
        // Edge normals of the REFLECTED body (outward w.r.t. origin).
        for (int i = 0; i < m; i++)
        {
            var a = -verts[i];
            var e = -verts[(i + 1) % m] - a;
            var n = new Vector2(e.Y, -e.X);
            if (n.LengthSquared() < 1e-8f) continue;
            n.Normalize();
            if (Vector2.Dot(n, a) < 0f) n = -n;
            candidates.Add(n);
        }

        var facets = new List<CFacet>();
        foreach (var n in candidates)
        {
            bool dup = false;
            foreach (var f in facets)
                if (Vector2.Dot(f.Normal, n) > 0.999f) { dup = true; break; }
            if (dup) continue;

            float supTile = h * (MathF.Abs(n.X) + MathF.Abs(n.Y));
            float supBody = float.MinValue;
            for (int i = 0; i < m; i++)
                supBody = MathF.Max(supBody, Vector2.Dot(-verts[i], n));

            var facet = new CFacet { Normal = n, Offset = supTile + supBody };
            if (MathF.Abs(n.X) > 0.999f)      { facet.MaskDx1 = n.X > 0f ? 1 : -1; }
            else if (MathF.Abs(n.Y) > 0.999f) { facet.MaskDy1 = n.Y > 0f ? 1 : -1; }
            else
            {
                // Corner bevel: interior whenever either adjacent axis neighbor
                // is solid. (Diagonal-only neighbors are not masked — leaving the
                // bevel exposed there is conservative and the body cannot pass
                // through a diagonal gap anyway.)
                facet.MaskDx1 = n.X > 0f ? 1 : -1;
                facet.MaskDx2 = 0; facet.MaskDy2 = n.Y > 0f ? 1 : -1;
                facet.TwoMasks = true;
            }
            facets.Add(facet);
        }

        float reach = 0f, xExtent = 0f;
        foreach (var f in facets)
        {
            reach = MathF.Max(reach, f.Offset);
            if (MathF.Abs(f.Normal.X) > 0.999f) xExtent = MathF.Max(xExtent, f.Offset);
        }
        return new CObstacleTemplate { Facets = facets.ToArray(), Reach = reach, XExtent = xExtent };
    }
}
