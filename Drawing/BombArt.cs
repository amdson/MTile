using System;
using Microsoft.Xna.Framework;

namespace MTile;

public struct BombArtState
{
    public float Fuse;  // Fraction already burnt, 0..1.
    public float Time;  // Seconds; affects only the spark.
    public float Flash; // Hot-white blink, 0..1.
    public float Heat;  // Subtle red glow, 0..1.
    public bool Lit;    // Draw a spark at the remaining fuse tip.
}

public static class BombArt
{
    public const int MaxTriangles = 160;

    private static readonly Color Rim = new Color(12, 16, 23);
    private static readonly Color Shadow = new Color(23, 30, 40);
    private static readonly Color Dark = new Color(35, 45, 58);
    private static readonly Color Mid = new Color(53, 66, 80);
    private static readonly Color Light = new Color(82, 99, 113);
    private static readonly Color HotRim = new Color(30, 16, 19);
    private static readonly Color HotShadow = new Color(48, 26, 28);
    private static readonly Color HotDark = new Color(65, 32, 32);
    private static readonly Color HotMid = new Color(86, 43, 39);
    private static readonly Color HotLight = new Color(112, 65, 54);
    private static readonly Color Glint = new Color(237, 246, 245);
    private static readonly Color GlintEdge = new Color(171, 194, 204);
    private static readonly Color CapLight = new Color(203, 180, 119);
    private static readonly Color CapMid = new Color(137, 119, 77);
    private static readonly Color CapDark = new Color(78, 69, 49);
    private static readonly Color FlashWhite = new Color(255, 250, 235);
    private static readonly Color FlashRim = new Color(205, 199, 188);
    private static readonly Color RopeLight = new Color(195, 153, 94);
    private static readonly Color RopeDark = new Color(115, 79, 45);
    private static readonly Color SparkOrange = new Color(255, 115, 24);
    private static readonly Color SparkYellow = new Color(255, 208, 65);
    private static readonly Color SparkCore = new Color(255, 253, 219);

    private const int BodySegments = 18;
    private const int SparkSpikes = 8;
    private const float Tau = 6.2831853071795864769f;
    private const float MinimumFuseLength = 0.0001f;

    private static readonly Vector2[] Circle = MakeCircle();
    private static readonly Vector2[] FusePath =
    {
        new Vector2(0.07f, -1.10f),
        new Vector2(0.08f, -1.24f),
        new Vector2(0.16f, -1.36f),
        new Vector2(0.29f, -1.44f),
        new Vector2(0.43f, -1.49f),
        new Vector2(0.54f, -1.57f),
        new Vector2(0.59f, -1.69f),
        new Vector2(0.57f, -1.80f),
        new Vector2(0.52f, -1.88f)
    };
    private static readonly float[] FuseDistances = MakeFuseDistances();
    private static readonly Vector2[] FuseOffsets = MakeFuseOffsets();

    // All geometry uses radius units. Maximum: 72 body + 3 glint + 6 cap
    // + 16 rope + 24 spark = 121 triangles; the spark stays within 2.4 R.
    public static int Build(in BombArtState s, Vector2 center, float radius,
                            Span<Vector2> verts, Span<Color> triColors)
    {
        int count = 0;
        float heat = Unit(s.Heat);
        float flash = Unit(s.Flash);
        Span<Color> shades = stackalloc Color[4]
        {
            Tint(Shadow, HotShadow, heat, flash),
            Tint(Dark, HotDark, heat, flash),
            Tint(Mid, HotMid, heat, flash),
            Tint(Light, HotLight, heat, flash)
        };

        // A dark silhouette underneath two polygonal bands and the inner fan.
        Color rim = Color.Lerp(Color.Lerp(Rim, HotRim, heat), FlashRim, flash);
        Fan(center, radius, Vector2.Zero, 1f, Vector2.Zero, rim,
            verts, triColors, ref count);
        Vector2 innerCenter = new Vector2(-0.10f, -0.13f);
        Ring(center, radius, innerCenter, shades, verts, triColors, ref count);
        Vector2 hub = World(center, radius, new Vector2(-0.24f, -0.28f));
        for (int i = 0; i < BodySegments; ++i)
        {
            int next = (i + 1) % BodySegments;
            Vector2 middle = (Circle[i] + Circle[next]) * 0.5f;
            Color color = shades[Shade(middle.X + middle.Y - 0.45f)];
            Tri(hub,
                World(center, radius, innerCenter + Circle[i] * 0.68f),
                World(center, radius, innerCenter + Circle[next] * 0.68f),
                color, verts, triColors, ref count);
        }

        // Three adjoining slivers give a small, crisp upper-left reflection.
        Color glint = Color.Lerp(Glint, FlashWhite, flash);
        Color glintEdge = Color.Lerp(GlintEdge, FlashWhite, flash);
        Vector2 g0 = World(center, radius, new Vector2(-0.74f, -0.30f));
        Vector2 g1 = World(center, radius, new Vector2(-0.65f, -0.57f));
        Vector2 g2 = World(center, radius, new Vector2(-0.42f, -0.73f));
        Vector2 g3 = World(center, radius, new Vector2(-0.51f, -0.54f));
        Vector2 g4 = World(center, radius, new Vector2(-0.61f, -0.36f));
        Tri(g0, g1, g4, glintEdge, verts, triColors, ref count);
        Tri(g1, g3, g4, glint, verts, triColors, ref count);
        Tri(g1, g2, g3, glint, verts, triColors, ref count);

        // Collar: broad front, narrow dark right side, bright top plane.
        Vector2 a = World(center, radius, new Vector2(-0.24f, -0.83f));
        Vector2 b = World(center, radius, new Vector2(0.24f, -0.83f));
        Vector2 c = World(center, radius, new Vector2(0.20f, -1.055f));
        Vector2 d = World(center, radius, new Vector2(-0.16f, -1.055f));
        Vector2 e = World(center, radius, new Vector2(0.33f, -0.90f));
        Vector2 f = World(center, radius, new Vector2(0.27f, -1.13f));
        Vector2 g = World(center, radius, new Vector2(-0.09f, -1.13f));
        Quad(a, b, c, d, Color.Lerp(CapMid, FlashWhite, flash),
             verts, triColors, ref count);
        Quad(b, e, f, c, Color.Lerp(CapDark, FlashWhite, flash),
             verts, triColors, ref count);
        Quad(d, c, f, g, Color.Lerp(CapLight, FlashWhite, flash),
             verts, triColors, ref count);

        // Clip the tapered strip by arc length, retaining the cap-side rope.
        float remaining = (1f - Unit(s.Fuse)) * FuseDistances[FuseDistances.Length - 1];
        Vector2 tip = FusePath[0];
        if (remaining > MinimumFuseLength)
            tip = Rope(center, radius, remaining, verts, triColors, ref count);

        if (s.Lit)
        {
            double time = float.IsNaN(s.Time) || float.IsInfinity(s.Time) ? 0.0 : s.Time;
            Spark(World(center, radius, tip), radius, time, verts, triColors, ref count);
        }
        return count;
    }

    private static Color Tint(Color color, Color hot, float heat, float flash)
        => Color.Lerp(Color.Lerp(color, hot, heat), FlashWhite, flash);

    private static float Unit(float value)
        => float.IsNaN(value) ? 0f : MathHelper.Clamp(value, 0f, 1f);

    private static Vector2 World(Vector2 center, float radius, Vector2 point)
        => center + point * radius;

    private static int Shade(float lightAxis)
        => lightAxis < -0.75f ? 3 : lightAxis < 0.10f ? 2 : lightAxis < 0.85f ? 1 : 0;

    private static void Tri(Vector2 a, Vector2 b, Vector2 c, Color color,
                            Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        // Also reject collapse after world-coordinate float rounding.
        double area = ((double)b.X - a.X) * ((double)c.Y - a.Y)
                    - ((double)b.Y - a.Y) * ((double)c.X - a.X);
        if (area == 0.0 || double.IsNaN(area) || double.IsInfinity(area))
            return;
        int v = count * 3;
        verts[v] = a;
        verts[v + 1] = b;
        verts[v + 2] = c;
        colors[count++] = color;
    }

    private static void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color,
                             Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Tri(a, b, c, color, verts, colors, ref count);
        Tri(a, c, d, color, verts, colors, ref count);
    }

    private static void Fan(Vector2 center, float radius, Vector2 polygonCenter,
                            float scale, Vector2 hub, Color color,
                            Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        for (int i = 0; i < BodySegments; ++i)
            Tri(World(center, radius, hub),
                World(center, radius, polygonCenter + Circle[i] * scale),
                World(center, radius, polygonCenter + Circle[(i + 1) % BodySegments] * scale),
                color, verts, colors, ref count);
    }

    private static void Ring(Vector2 center, float radius, Vector2 innerCenter,
                             ReadOnlySpan<Color> shades, Span<Vector2> verts,
                             Span<Color> colors, ref int count)
    {
        for (int i = 0; i < BodySegments; ++i)
        {
            int next = (i + 1) % BodySegments;
            Vector2 middle = (Circle[i] + Circle[next]) * 0.5f;
            Quad(World(center, radius, Circle[i] * 0.92f),
                 World(center, radius, Circle[next] * 0.92f),
                 World(center, radius, innerCenter + Circle[next] * 0.68f),
                 World(center, radius, innerCenter + Circle[i] * 0.68f),
                 shades[Shade(middle.X + middle.Y)], verts, colors, ref count);
        }
    }

    private static Vector2 Rope(Vector2 center, float radius, float length,
                                Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Vector2 tip = FusePath[0];
        for (int i = 0; i < FusePath.Length - 1; ++i)
        {
            float available = length - FuseDistances[i];
            if (available <= 0f)
                break;
            float segmentLength = FuseDistances[i + 1] - FuseDistances[i];
            float t = Math.Min(1f, available / segmentLength);
            tip = Vector2.Lerp(FusePath[i], FusePath[i + 1], t);
            if (available > MinimumFuseLength)
            {
                Vector2 offset = Vector2.Lerp(FuseOffsets[i], FuseOffsets[i + 1], t);
                Vector2 a = World(center, radius, FusePath[i] - FuseOffsets[i]);
                Vector2 b = World(center, radius, FusePath[i] + FuseOffsets[i]);
                Vector2 c = World(center, radius, tip + offset);
                Vector2 d = World(center, radius, tip - offset);
                // Alternating diagonal faces suggest twisted rope at small sizes.
                Tri(a, b, c, (i & 1) == 0 ? RopeLight : RopeDark, verts, colors, ref count);
                Tri(a, c, d, (i & 1) == 0 ? RopeDark : RopeLight, verts, colors, ref count);
            }
            if (t < 1f)
                break;
        }
        return tip;
    }

    private static void Spark(Vector2 tip, float radius, double time,
                              Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        double rotation = (time * 3.4) % Tau;
        for (int i = 0; i < SparkSpikes; ++i)
        {
            double angle = rotation + i * (Tau / SparkSpikes);
            float length = 0.40f
                         + 0.07f * (float)Math.Sin(time * 21.7 + i * 2.31)
                         + 0.04f * (float)Math.Sin(time * 37.1 + i * 1.73);
            Vector2 direction = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
            Vector2 side = new Vector2(-direction.Y, direction.X);
            Tri(tip + (direction * 0.05f - side * 0.075f) * radius,
                tip + direction * (length * radius),
                tip + (direction * 0.05f + side * 0.075f) * radius,
                SparkOrange, verts, colors, ref count);
            Tri(tip - side * (0.045f * radius),
                tip + direction * (length * 0.72f * radius),
                tip + side * (0.045f * radius),
                SparkYellow, verts, colors, ref count);
        }
        // The small solid core covers the roots of all eight spikes.
        for (int i = 0; i < SparkSpikes; ++i)
        {
            double a = rotation + i * (Tau / SparkSpikes);
            double b = rotation + (i + 1) * (Tau / SparkSpikes);
            Tri(tip,
                tip + new Vector2((float)Math.Cos(a), (float)Math.Sin(a)) * (0.12f * radius),
                tip + new Vector2((float)Math.Cos(b), (float)Math.Sin(b)) * (0.12f * radius),
                SparkCore, verts, colors, ref count);
        }
    }

    private static Vector2[] MakeCircle()
    {
        var points = new Vector2[BodySegments];
        for (int i = 0; i < points.Length; ++i)
        {
            double angle = -Math.PI * 0.5 + i * (Math.PI * 2.0 / BodySegments);
            points[i] = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
        }
        return points;
    }

    private static float[] MakeFuseDistances()
    {
        var distances = new float[FusePath.Length];
        for (int i = 1; i < distances.Length; ++i)
            distances[i] = distances[i - 1] + Vector2.Distance(FusePath[i - 1], FusePath[i]);
        return distances;
    }

    private static Vector2[] MakeFuseOffsets()
    {
        var offsets = new Vector2[FusePath.Length];
        float total = FuseDistances[FuseDistances.Length - 1];
        for (int i = 0; i < offsets.Length; ++i)
        {
            Vector2 before = Vector2.Normalize(FusePath[Math.Max(1, i)] - FusePath[Math.Max(1, i) - 1]);
            int next = Math.Min(i + 1, FusePath.Length - 1);
            Vector2 after = Vector2.Normalize(FusePath[next] - FusePath[next - 1]);
            Vector2 normalBefore = new Vector2(-before.Y, before.X);
            Vector2 normalAfter = new Vector2(-after.Y, after.X);
            Vector2 miter = Vector2.Normalize(normalBefore + normalAfter);
            float width = MathHelper.Lerp(0.105f, 0.070f, FuseDistances[i] / total);
            offsets[i] = miter * (width / Vector2.Dot(miter, normalBefore));
        }
        return offsets;
    }
}
