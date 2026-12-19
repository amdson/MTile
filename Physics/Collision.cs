using System;
using Microsoft.Xna.Framework;

namespace MTile;

// SAT-based collision detection for convex polygons and circles.
// All methods return a CollisionResult whose MTV pushes A out of B when Intersects is true.
public static class Collision
{
    private const int StackLimit = 32;

    // Convex polygon vs convex polygon (zero allocations for all normal polygons).
    public static CollisionResult Check(
        Polygon a, Vector2 posA, float rotA,
        Polygon b, Vector2 posB, float rotB)
    {
        float minDepth = float.MaxValue;
        Vector2 mtvAxis = Vector2.Zero;

        if (rotA == 0f && rotB == 0f)
        {
            var axesA = a.LocalAxes;
            for (int i = 0; i < axesA.Length; i++)
                if (!TryGetOverlapLocal(a, posA, b, posB, axesA[i], ref minDepth, ref mtvAxis))
                    return CollisionResult.None;

            var axesB = b.LocalAxes;
            for (int i = 0; i < axesB.Length; i++)
                if (!TryGetOverlapLocal(a, posA, b, posB, axesB[i], ref minDepth, ref mtvAxis))
                    return CollisionResult.None;
        }
        else
        {
            Span<Vector2> vertsA = a.VertexCount <= StackLimit ? stackalloc Vector2[a.VertexCount] : new Vector2[a.VertexCount];
            Span<Vector2> vertsB = b.VertexCount <= StackLimit ? stackalloc Vector2[b.VertexCount] : new Vector2[b.VertexCount];
            Span<Vector2> axesA  = a.AxisCount   <= StackLimit ? stackalloc Vector2[a.AxisCount]   : new Vector2[a.AxisCount];
            Span<Vector2> axesB  = b.AxisCount   <= StackLimit ? stackalloc Vector2[b.AxisCount]   : new Vector2[b.AxisCount];
            a.TransformVertices(posA, rotA, vertsA);
            b.TransformVertices(posB, rotB, vertsB);
            a.TransformAxes(rotA, axesA);
            b.TransformAxes(rotB, axesB);

            for (int i = 0; i < axesA.Length; i++)
                if (!TryGetOverlap(vertsA, vertsB, axesA[i], ref minDepth, ref mtvAxis))
                    return CollisionResult.None;

            for (int i = 0; i < axesB.Length; i++)
                if (!TryGetOverlap(vertsA, vertsB, axesB[i], ref minDepth, ref mtvAxis))
                    return CollisionResult.None;
        }

        // Orient MTV so it points from B toward A.
        if (Vector2.Dot(posA - posB, mtvAxis) < 0f)
            mtvAxis = -mtvAxis;

        return new CollisionResult(true, mtvAxis * minDepth, minDepth);
    }

    private const float TieEps = 1e-5f;

    private static float Cardinality(Vector2 axis)
        => MathF.Max(MathF.Abs(axis.X), MathF.Abs(axis.Y));

    private static bool TryGetOverlapLocal(
        Polygon a, Vector2 posA, Polygon b, Vector2 posB, Vector2 axis,
        ref float minDepth, ref Vector2 mtvAxis)
    {
        a.ProjectLocal(posA, axis, out float minA, out float maxA);
        b.ProjectLocal(posB, axis, out float minB, out float maxB);

        float overlap = MathF.Min(maxA, maxB) - MathF.Max(minA, minB);
        if (overlap <= 0f) return false;

        if (overlap < minDepth - TieEps
            || (overlap <= minDepth + TieEps && Cardinality(axis) > Cardinality(mtvAxis) + TieEps))
        {
            if (overlap < minDepth) minDepth = overlap;
            mtvAxis = axis;
        }
        return true;
    }

    private static bool TryGetOverlap(
        ReadOnlySpan<Vector2> vertsA, ReadOnlySpan<Vector2> vertsB, Vector2 axis,
        ref float minDepth, ref Vector2 mtvAxis)
    {
        var (minA, maxA) = Polygon.Project(vertsA, axis);
        var (minB, maxB) = Polygon.Project(vertsB, axis);

        float overlap = MathF.Min(maxA, maxB) - MathF.Max(minA, minB);
        if (overlap <= 0f) return false;

        if (overlap < minDepth - TieEps
            || (overlap <= minDepth + TieEps && Cardinality(axis) > Cardinality(mtvAxis) + TieEps))
        {
            if (overlap < minDepth) minDepth = overlap;
            mtvAxis = axis;
        }
        return true;
    }

    // Swept convex polygon A translating by displacement vs static convex polygon B.
    // Returns the first time of contact T in [0,1] and the surface normal at that contact.
    // Normal points from B toward A (i.e. pushes A away). T=0 with Normal=Zero means already overlapping.
    public static SweptResult Swept(
        Polygon a, Vector2 posA, float rotA,
        Vector2 displacement,
        Polygon b, Vector2 posB, float rotB)
    {
        float tFirst = 0f;
        float tLast = 1f;
        Vector2 contactNormal = Vector2.Zero;
        float bestAlignment = -1f;

        if (rotA == 0f && rotB == 0f)
        {
            if (!TestSweptAxesLocal(a.LocalAxes, a, posA, b, posB, displacement, ref tFirst, ref tLast, ref contactNormal, ref bestAlignment))
                return SweptResult.NoHit;
            if (!TestSweptAxesLocal(b.LocalAxes, a, posA, b, posB, displacement, ref tFirst, ref tLast, ref contactNormal, ref bestAlignment))
                return SweptResult.NoHit;
        }
        else
        {
            Span<Vector2> vertsA = a.VertexCount <= StackLimit ? stackalloc Vector2[a.VertexCount] : new Vector2[a.VertexCount];
            Span<Vector2> vertsB = b.VertexCount <= StackLimit ? stackalloc Vector2[b.VertexCount] : new Vector2[b.VertexCount];
            Span<Vector2> axesA  = a.AxisCount   <= StackLimit ? stackalloc Vector2[a.AxisCount]   : new Vector2[a.AxisCount];
            Span<Vector2> axesB  = b.AxisCount   <= StackLimit ? stackalloc Vector2[b.AxisCount]   : new Vector2[b.AxisCount];
            a.TransformVertices(posA, rotA, vertsA);
            b.TransformVertices(posB, rotB, vertsB);
            a.TransformAxes(rotA, axesA);
            b.TransformAxes(rotB, axesB);

            if (!TestSweptAxes(axesA, vertsA, vertsB, displacement, ref tFirst, ref tLast, ref contactNormal, ref bestAlignment))
                return SweptResult.NoHit;
            if (!TestSweptAxes(axesB, vertsA, vertsB, displacement, ref tFirst, ref tLast, ref contactNormal, ref bestAlignment))
                return SweptResult.NoHit;
        }

        if (tFirst > tLast || tFirst > 1f) return SweptResult.NoHit;

        // Orient normal to point from B toward A at contact time.
        var contactPos = posA + displacement * MathF.Max(tFirst, 0f);
        if (contactNormal != Vector2.Zero && Vector2.Dot(contactPos - posB, contactNormal) < 0f)
            contactNormal = -contactNormal;

        return new SweptResult(true, MathF.Max(tFirst, 0f), contactNormal);
    }

    private static bool TestSweptAxesLocal(
        ReadOnlySpan<Vector2> axes, Polygon a, Vector2 posA, Polygon b, Vector2 posB,
        Vector2 displacement,
        ref float tFirst, ref float tLast, ref Vector2 contactNormal, ref float bestAlignment)
    {
        for (int i = 0; i < axes.Length; i++)
        {
            var axis = axes[i];
            a.ProjectLocal(posA, axis, out float minA, out float maxA);
            b.ProjectLocal(posB, axis, out float minB, out float maxB);
            float vn = displacement.X * axis.X + displacement.Y * axis.Y;

            if (MathF.Abs(vn) < 1e-6f)
            {
                if (maxA <= minB || minA >= maxB) return false;
                continue;
            }

            float t0 = (minB - maxA) / vn;
            float t1 = (maxB - minA) / vn;
            if (t0 > t1) (t0, t1) = (t1, t0);

            float align = MathF.Abs(vn);
            if (contactNormal == Vector2.Zero)
            {
                if (t0 > tFirst) { tFirst = t0; contactNormal = axis; bestAlignment = align; }
            }
            else if (t0 > tFirst + TieEps)
            {
                tFirst = t0; contactNormal = axis; bestAlignment = align;
            }
            else if (t0 >= tFirst - TieEps && align > bestAlignment + TieEps)
            {
                // Tied entry time (e.g. vertex landing on a tile seam): prefer the axis
                // most directly opposing motion (flat floor (0,-1) beats body bevels).
                if (t0 > tFirst) tFirst = t0;
                contactNormal = axis; bestAlignment = align;
            }
            tLast = MathF.Min(tLast, t1);

            if (tFirst > tLast) return false;
        }
        return true;
    }

    private static bool TestSweptAxes(
        ReadOnlySpan<Vector2> axes, ReadOnlySpan<Vector2> vertsA, ReadOnlySpan<Vector2> vertsB,
        Vector2 displacement,
        ref float tFirst, ref float tLast, ref Vector2 contactNormal, ref float bestAlignment)
    {
        for (int i = 0; i < axes.Length; i++)
        {
            var axis = axes[i];
            var (minA, maxA) = Polygon.Project(vertsA, axis);
            var (minB, maxB) = Polygon.Project(vertsB, axis);
            float vn = displacement.X * axis.X + displacement.Y * axis.Y;

            if (MathF.Abs(vn) < 1e-6f)
            {
                if (maxA <= minB || minA >= maxB) return false;
                continue;
            }

            float t0 = (minB - maxA) / vn;
            float t1 = (maxB - minA) / vn;
            if (t0 > t1) (t0, t1) = (t1, t0);

            float align = MathF.Abs(vn);
            if (contactNormal == Vector2.Zero)
            {
                if (t0 > tFirst) { tFirst = t0; contactNormal = axis; bestAlignment = align; }
            }
            else if (t0 > tFirst + TieEps)
            {
                tFirst = t0; contactNormal = axis; bestAlignment = align;
            }
            else if (t0 >= tFirst - TieEps && align > bestAlignment + TieEps)
            {
                if (t0 > tFirst) tFirst = t0;
                contactNormal = axis; bestAlignment = align;
            }
            tLast = MathF.Min(tLast, t1);

            if (tFirst > tLast) return false;
        }
        return true;
    }
}
