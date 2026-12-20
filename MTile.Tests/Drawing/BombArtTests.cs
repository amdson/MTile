using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Drawing;

// The code-built TNT bomb (Drawing/BombArt) and the DrawContext triangle split it is drawn
// through. Geometry only: no GraphicsDevice needed.
public class BombArtTests
{
    private static float Area2(Vector2 a, Vector2 b, Vector2 c)
        => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    [Theory]
    [InlineData(7.5f)]
    [InlineData(4f)]
    [InlineData(12f)]
    public void Build_EmitsNonDegenerateInBoundsTriangles_ForEveryFuseFraction(float radius)
    {
        var verts  = new Vector2[BombArt.MaxTriangles * 3];
        var colors = new Color[BombArt.MaxTriangles];
        var center = new Vector2(320f, -48f);
        int prevFuseTris = int.MaxValue;
        for (int k = 0; k <= 20; k++)
        foreach (bool lit in new[] { true, false })
        {
            float fuse = k / 20f;
            var s = new BombArtState { Fuse = fuse, Time = 0.13f * k, Flash = (k % 3) / 2f, Heat = fuse, Lit = lit };
            int n = BombArt.Build(in s, center, radius, verts, colors);
            Assert.InRange(n, 20, BombArt.MaxTriangles);
            for (int i = 0; i < n; i++)
            {
                Vector2 a = verts[3 * i], b = verts[3 * i + 1], c = verts[3 * i + 2];
                Assert.True(MathF.Abs(Area2(a, b, c)) > 1e-4f, $"fuse {fuse}: triangle {i} is degenerate");
                foreach (var p in new[] { a, b, c })
                {
                    Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y));
                    Assert.InRange(p.X - center.X, -2.5f * radius, 2.5f * radius);
                    Assert.InRange(p.Y - center.Y, -2.5f * radius, 2.5f * radius);
                }
            }
            if (!lit)
            {
                // The fuse burns down: an unlit bomb never gains triangles as Fuse rises.
                Assert.True(n <= prevFuseTris, $"fuse {fuse}: {n} tris > {prevFuseTris}");
                prevFuseTris = n;
            }
        }
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        var v1 = new Vector2[BombArt.MaxTriangles * 3]; var c1 = new Color[BombArt.MaxTriangles];
        var v2 = new Vector2[BombArt.MaxTriangles * 3]; var c2 = new Color[BombArt.MaxTriangles];
        var s = new BombArtState { Fuse = 0.4f, Time = 1.7f, Flash = 0.3f, Heat = 0.2f, Lit = true };
        int n1 = BombArt.Build(in s, Vector2.Zero, 7.5f, v1, c1);
        int n2 = BombArt.Build(in s, Vector2.Zero, 7.5f, v2, c2);
        Assert.Equal(n1, n2);
        for (int i = 0; i < n1 * 3; i++) Assert.Equal(v1[i], v2[i]);
        for (int i = 0; i < n1; i++) Assert.Equal(c1[i], c2[i]);
    }

    [Theory]
    [InlineData(0f, 0f, 10f, 0f, 3f, 7f)]     // acute
    [InlineData(0f, 0f, 10f, 0f, 14f, 2f)]    // obtuse at b
    [InlineData(5f, 5f, -3f, 9f, 0f, -4f)]    // the other winding
    [InlineData(0f, 0f, 0f, 10f, 6f, 0f)]     // already right-angled
    public void FillTriangleSplit_HalvesAreRightAnglesThatTileTheTriangle(
        float ax, float ay, float bx, float by, float cx, float cy)
    {
        Vector2 a = new(ax, ay), b = new(bx, by), c = new(cx, cy);
        Assert.True(DrawContext.AltitudeSplit(a, b, c, out var f, out var x, out var y, out var z));
        Assert.Equal(0f, Vector2.Dot(x - f, z - f), 3);
        Assert.Equal(0f, Vector2.Dot(y - f, z - f), 3);
        float whole = MathF.Abs(Area2(a, b, c));
        float halves = MathF.Abs(Area2(f, x, z)) + MathF.Abs(Area2(f, y, z));
        Assert.Equal(whole, halves, 2);
    }

    [Fact]
    public void FillTriangleSplit_RejectsDegenerate()
    {
        Assert.False(DrawContext.AltitudeSplit(new(0, 0), new(5, 5), new(10, 10), out _, out _, out _, out _));
        Assert.False(DrawContext.AltitudeSplit(new(1, 1), new(1, 1), new(1, 1), out _, out _, out _, out _));
    }
}
