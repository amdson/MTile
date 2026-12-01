using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Convex polygon defined by local-space vertices centered at the origin.
// Pass a position and rotation to GetVertices() to get world-space coordinates.
public class Polygon
{
    private readonly Vector2[] _vertices;
    private readonly Vector2[] _localAxes; // deduplicated unit edge normals in local space
    private readonly float _minX, _maxX, _minY, _maxY;

    public int VertexCount => _vertices.Length;
    internal int AxisCount => _localAxes.Length;
    internal ReadOnlySpan<Vector2> LocalVertices => _vertices;
    internal ReadOnlySpan<Vector2> LocalAxes => _localAxes;

    // Local-space vertex i (no allocation — GetVertices copies).
    public Vector2 LocalVertex(int i) => _vertices[i];

    public Polygon(Vector2[] vertices)
    {
        if (vertices.Length < 3)
            throw new ArgumentException("A polygon requires at least 3 vertices.", nameof(vertices));
        _vertices = (Vector2[])vertices.Clone();

        float minX = _vertices[0].X, maxX = minX;
        float minY = _vertices[0].Y, maxY = minY;
        for (int i = 1; i < _vertices.Length; i++)
        {
            var v = _vertices[i];
            if (v.X < minX) minX = v.X;
            if (v.X > maxX) maxX = v.X;
            if (v.Y < minY) minY = v.Y;
            if (v.Y > maxY) maxY = v.Y;
        }
        _minX = minX; _maxX = maxX; _minY = minY; _maxY = maxY;

        // Precompute unit edge normals, dropping parallel/antiparallel duplicates
        // (rectangles → 2 axes instead of 4; regular hexes → 3 instead of 6).
        var axes = new Vector2[_vertices.Length];
        int axisCount = 0;
        for (int i = 0; i < _vertices.Length; i++)
        {
            var edge = _vertices[(i + 1) % _vertices.Length] - _vertices[i];
            float lenSq = edge.LengthSquared();
            if (lenSq < 1e-12f) continue;
            var n = new Vector2(-edge.Y, edge.X) / MathF.Sqrt(lenSq);
            bool dup = false;
            for (int j = 0; j < axisCount; j++)
            {
                if (MathF.Abs(Vector2.Dot(axes[j], n)) > 1f - 1e-4f) { dup = true; break; }
            }
            if (!dup) axes[axisCount++] = n;
        }
        if (axisCount == axes.Length) _localAxes = axes;
        else { _localAxes = new Vector2[axisCount]; Array.Copy(axes, _localAxes, axisCount); }
    }

    public static Polygon CreateRectangle(float width, float height)
    {
        float hw = width * 0.5f, hh = height * 0.5f;
        return new Polygon(new[]
        {
            new Vector2(-hw, -hh),
            new Vector2( hw, -hh),
            new Vector2( hw,  hh),
            new Vector2(-hw,  hh),
        });
    }

    // sides >= 3; starts with a vertex at the top (useful for e.g. hexagons, triangles)
    public static Polygon CreateRegular(float radius, int sides)
    {
        if (sides < 3) throw new ArgumentException("sides must be >= 3", nameof(sides));
        var verts = new Vector2[sides];
        float step = MathHelper.TwoPi / sides;
        for (int i = 0; i < sides; i++)
        {
            float angle = step * i - MathHelper.PiOver2;
            verts[i] = new Vector2(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
        }
        return new Polygon(verts);
    }

    // Returns world-space vertices after applying position + rotation.
    public Vector2[] GetVertices(Vector2 position, float rotation = 0f)
    {
        var result = new Vector2[_vertices.Length];
        TransformVertices(position, rotation, result);
        return result;
    }

    internal void TransformVertices(Vector2 position, float rotation, Span<Vector2> dest)
    {
        if (rotation == 0f)
        {
            for (int i = 0; i < _vertices.Length; i++)
                dest[i] = _vertices[i] + position;
            return;
        }
        float cos = MathF.Cos(rotation);
        float sin = MathF.Sin(rotation);
        for (int i = 0; i < _vertices.Length; i++)
        {
            var v = _vertices[i];
            dest[i] = new Vector2(
                v.X * cos - v.Y * sin + position.X,
                v.X * sin + v.Y * cos + position.Y);
        }
    }

    internal void TransformAxes(float rotation, Span<Vector2> dest)
    {
        if (rotation == 0f)
        {
            _localAxes.AsSpan().CopyTo(dest);
            return;
        }
        float cos = MathF.Cos(rotation);
        float sin = MathF.Sin(rotation);
        for (int i = 0; i < _localAxes.Length; i++)
        {
            var a = _localAxes[i];
            dest[i] = new Vector2(a.X * cos - a.Y * sin, a.X * sin + a.Y * cos);
        }
    }

    // Edge normals for SAT — kept for callers that already hold world vertices.
    internal Vector2[] GetAxes(Vector2[] worldVertices)
    {
        var axes = new Vector2[worldVertices.Length];
        for (int i = 0; i < worldVertices.Length; i++)
        {
            var edge = worldVertices[(i + 1) % worldVertices.Length] - worldVertices[i];
            axes[i] = Vector2.Normalize(new Vector2(-edge.Y, edge.X));
        }
        return axes;
    }

    // Zero-alloc projection of unrotated polygon translated by `position` onto `axis`.
    internal void ProjectLocal(Vector2 position, Vector2 axis, out float min, out float max)
    {
        float offset = position.X * axis.X + position.Y * axis.Y;
        var verts = _vertices;
        float lo = verts[0].X * axis.X + verts[0].Y * axis.Y;
        float hi = lo;
        for (int i = 1; i < verts.Length; i++)
        {
            float d = verts[i].X * axis.X + verts[i].Y * axis.Y;
            if (d < lo) lo = d;
            else if (d > hi) hi = d;
        }
        min = lo + offset;
        max = hi + offset;
    }

    // Scalar projection of all vertices onto axis, returning the covered [min, max] interval.
    internal static (float Min, float Max) Project(ReadOnlySpan<Vector2> vertices, Vector2 axis)
    {
        float min = vertices[0].X * axis.X + vertices[0].Y * axis.Y;
        float max = min;
        for (int i = 1; i < vertices.Length; i++)
        {
            float d = vertices[i].X * axis.X + vertices[i].Y * axis.Y;
            if (d < min) min = d;
            else if (d > max) max = d;
        }
        return (min, max);
    }

    internal static (float Min, float Max) Project(Vector2[] vertices, Vector2 axis)
        => Project(vertices.AsSpan(), axis);

    // Axis-aligned bounding box in world space (integer pixels).
    public Rectangle GetBounds(Vector2 position, float rotation = 0f)
    {
        var bb = GetBoundingBox(position, rotation);
        int left   = (int)MathF.Floor(bb.Left);
        int top    = (int)MathF.Floor(bb.Top);
        int right  = (int)MathF.Ceiling(bb.Right);
        int bottom = (int)MathF.Ceiling(bb.Bottom);
        return new Rectangle(left, top, right - left, bottom - top);
    }

    // Float-precision axis-aligned bounding box in world space (zero allocations).
    public BoundingBox GetBoundingBox(Vector2 position, float rotation = 0f)
    {
        if (rotation == 0f)
            return new BoundingBox(_minX + position.X, _minY + position.Y,
                                   _maxX + position.X, _maxY + position.Y);

        float cos = MathF.Cos(rotation);
        float sin = MathF.Sin(rotation);
        var v0 = _vertices[0];
        float minX = v0.X * cos - v0.Y * sin + position.X, maxX = minX;
        float minY = v0.X * sin + v0.Y * cos + position.Y, maxY = minY;
        for (int i = 1; i < _vertices.Length; i++)
        {
            var v = _vertices[i];
            float wx = v.X * cos - v.Y * sin + position.X;
            float wy = v.X * sin + v.Y * cos + position.Y;
            if (wx < minX) minX = wx;
            else if (wx > maxX) maxX = wx;
            if (wy < minY) minY = wy;
            else if (wy > maxY) maxY = wy;
        }
        return new BoundingBox(minX, minY, maxX, maxY);
    }
}
