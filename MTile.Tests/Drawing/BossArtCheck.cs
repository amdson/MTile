using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Drawing;

// Shared geometry checks for the code-built boss figures (PrismArt, QuillbackArt,
// ZeusArt): every pose, blended from every other pose, across progress 0..1, emits
// finite, bounded triangles, enough of which have real area; and Build is a pure function.
internal static class BossArtCheck
{
    public delegate int Builder(int pose, int prev, float blend, float progress, float time, int facing,
                                Vector2 center, Vector2[] verts, Color[] colors);

    private static float Area2(Vector2 a, Vector2 b, Vector2 c)
        => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    // Degenerate triangles are tolerated (FillTriangle skips them; an art builder may
    // shrink a part to a point to fade it out), but most of every figure must be solid.
    public static void Sweep(Builder build, int poseCount, int maxTriangles, float bound, int minSolid)
    {
        var verts  = new Vector2[maxTriangles * 3];
        var colors = new Color[maxTriangles];
        var center = new Vector2(412f, -96f);
        for (int pose = 0; pose < poseCount; pose++)
        for (int prev = 0; prev < poseCount; prev++)
        foreach (float blend in new[] { 0f, 0.5f, 1f })
        foreach (int facing in new[] { 1, -1 })
        for (int k = 0; k <= 4; k++)
        {
            float progress = k / 4f;
            int n = build(pose, prev, blend, progress, 0.37f * k + 0.11f * pose, facing, center, verts, colors);
            Assert.InRange(n, 1, maxTriangles);
            int solid = 0;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = verts[3 * i], b = verts[3 * i + 1], c = verts[3 * i + 2];
                if (MathF.Abs(Area2(a, b, c)) > 0.05f) solid++;
                foreach (var p in new[] { a, b, c })
                {
                    Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y), $"pose {pose}<-{prev}: non-finite vertex");
                    Assert.InRange(p.X - center.X, -bound, bound);
                    Assert.InRange(p.Y - center.Y, -bound, bound);
                }
            }
            Assert.True(solid >= minSolid, $"pose {pose}<-{prev} blend {blend} progress {progress}: only {solid} solid triangles");
        }
    }

    public static void Deterministic(Builder build, int pose, int prev, int maxTriangles)
    {
        var v1 = new Vector2[maxTriangles * 3]; var c1 = new Color[maxTriangles];
        var v2 = new Vector2[maxTriangles * 3]; var c2 = new Color[maxTriangles];
        int n1 = build(pose, prev, 0.4f, 0.6f, 2.3f, -1, new Vector2(10f, 20f), v1, c1);
        int n2 = build(pose, prev, 0.4f, 0.6f, 2.3f, -1, new Vector2(10f, 20f), v2, c2);
        Assert.Equal(n1, n2);
        for (int i = 0; i < n1 * 3; i++) Assert.Equal(v1[i], v2[i]);
        for (int i = 0; i < n1; i++) Assert.Equal(c1[i], c2[i]);
    }

    // Garbage in (NaN / infinite floats) must still give finite geometry.
    public static void Hostile(Builder build, int maxTriangles)
    {
        var verts = new Vector2[maxTriangles * 3]; var colors = new Color[maxTriangles];
        int n = build(0, 0, float.NaN, float.PositiveInfinity, float.NaN, 0, Vector2.Zero, verts, colors);
        Assert.InRange(n, 1, maxTriangles);
        for (int i = 0; i < n * 3; i++)
            Assert.True(float.IsFinite(verts[i].X) && float.IsFinite(verts[i].Y));
    }
}
