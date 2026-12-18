using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// The five main seams split the tile into six pieces. Keep the same joints when
// growing the hairlines, opening the gaps and reassembling the original material.
// Coordinates are percentages of a tile, as in Plans/overlay-study.html.
internal sealed class TileFracture
{
    internal readonly record struct Branch(float Start, float Duration, float Width, Vector2[] Points);
    internal readonly record struct Piece(Vector2 Center, Vector2[] Triangles);

    internal readonly Branch[] Branches;
    internal readonly Piece[] Pieces;
    internal static readonly TileFracture[] Patterns = Build();

    private static TileFracture[] Build()
    {
        var patterns = new TileFracture[24];
        for (int i = 0; i < patterns.Length; i++) patterns[i] = new TileFracture(i);
        return patterns;
    }

    internal static float Sample(int seed, int salt)
        => (TerrainInk.Hash(seed, salt, 0x8231u) & 0xffffff) / 16777216f;

    private TileFracture(int seed)
    {
        int index = 0;
        // Keep the outer joints inside the cell and adjacent bends in order.
        float Jitter() => Sample(seed, index++) * 8 - 4;
        Vector2 Point(float x, float y) => new((seed & 1) == 0 ? x : 100 - x, y);
        Vector2 Joint(int x, int y) => Point(x is 0 or 100 ? x : x + Jitter(),
                                             y is 0 or 100 ? y : y + Jitter());
        var a = Joint(37, 100); var b = Joint(45, 79); var d = Joint(41, 67); var e = Joint(56, 49);
        var f = Joint(51, 32); var g = Joint(61, 23); var h = Joint(57, 0);
        var l = Joint(21, 61); var m = Joint(13, 46); var n = Joint(0, 41);
        var r = Joint(77, 46); var s = Joint(85, 31); var u = Joint(100, 29);
        var v = Joint(66, 70); var w = Joint(78, 76); var z = Joint(87, 100);
        var q = Joint(26, 32); var j = Joint(19, 13); var k = Joint(5, 0);
        Branches = [
            new(0, .79f, 1, [a,b,d,e,f,g,h]),
            new(.23f, .48f, .68f, [d,l,m,n]),
            new(.35f, .49f, .77f, [e,r,s,u]),
            new(.46f, .47f, .61f, [e,v,w,z]),
            new(.56f, .39f, .52f, [m,q,j,k]),
            new(.59f, .26f, .32f, [g,Point(76,16),Point(79,5)]),
            new(.33f, .35f, .36f, [b,Point(26,85),Point(17,95)]),
            new(.69f, .25f, .30f, [r,Point(89,57),Point(100,59)]),
            new(.53f, .26f, .28f, [l,Point(12,72),Point(1,69)]),
            new(.80f, .18f, .32f, [w,Point(88,71),Point(98,80)]),
        ];
        Pieces = [
            Cut([Point(0,100),a,b,d,l,m,n]), Cut([n,m,q,j,k,Point(0,0)]),
            Cut([k,j,q,m,l,d,e,f,g,h]), Cut([h,g,f,e,r,s,u,Point(100,0)]),
            Cut([u,s,r,e,v,w,z,Point(100,100)]), Cut([z,w,v,e,d,b,a])
        ];
    }

    internal static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    // Ear-clip once, since some pieces are concave and a fan would cover gaps.
    private static Piece Cut(List<Vector2> polygon)
    {
        var center = Vector2.Zero;
        float area = 0;
        for (int i = 0; i < polygon.Count; i++)
        {
            center += polygon[i];
            area += Cross(polygon[i], polygon[(i + 1) % polygon.Count]);
        }
        center /= polygon.Count;
        if (area < 0) polygon.Reverse();
        var triangles = new Vector2[(polygon.Count - 2) * 3];
        int dst = 0;
        while (polygon.Count >= 3)
        {
            int n = polygon.Count;
            for (int i = 0; i < n; i++)
            {
                var a = polygon[(i + n - 1) % n];
                var b = polygon[i];
                var c = polygon[(i + 1) % n];
                if (Cross(b - a, c - a) <= 0) continue;
                bool contains = false;
                foreach (var p in polygon)
                {
                    if (p == a || p == b || p == c) continue;
                    if (Cross(b - a, p - a) >= 0 && Cross(c - b, p - b) >= 0 && Cross(a - c, p - c) >= 0)
                    { contains = true; break; }
                }
                if (contains) continue;
                triangles[dst++] = a;
                triangles[dst++] = b;
                triangles[dst++] = c;
                polygon.RemoveAt(i);
                break;
            }
            if (n == polygon.Count) throw new InvalidOperationException("Invalid fracture polygon.");
        }
        return new Piece(center, triangles);
    }
}

// Rotate a canonical tile (support at the bottom) onto any of the four faces.
// Material UVs use the same rotation as the joints, before fragment motion.
internal readonly struct OverlayTile
{
    internal const float Unit = Chunk.TileSize / 100f;
    internal readonly int Seed;
    internal readonly Vector2 Center;
    internal readonly Vector2 Down;
    internal Vector2 Right => new(Down.Y, -Down.X);
    internal TileFracture Pattern => TileFracture.Patterns[Seed];

    internal OverlayTile(int x, int y, byte from = BlockEaterInfection.FromBelow)
    {
        Center = new Vector2(x + .5f, y + .5f) * Chunk.TileSize;
        Seed = (int)(TerrainInk.Hash(x, y, 0x61D3u) % TileFracture.Patterns.Length);
        Down = from switch
        {
            BlockEaterInfection.FromLeft => -Vector2.UnitX,
            BlockEaterInfection.FromRight => Vector2.UnitX,
            BlockEaterInfection.FromAbove => -Vector2.UnitY,
            _ => Vector2.UnitY,
        };
    }

    internal Vector2 Offset(Vector2 p) => (p.X - 50) * Right + (p.Y - 50) * Down;
    internal Vector2 World(Vector2 p) => Center + Offset(p) * Unit;
    internal Vector2 World(float x, float y) => World(new Vector2(x, y));
    internal float Sample(int salt) => TileFracture.Sample(Seed, salt);
}
