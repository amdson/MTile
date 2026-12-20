using System;
using Microsoft.Xna.Framework;

namespace MTile;

public struct PrismArtState
{
    public PrismFigurePose Pose;      // Current pose.
    public PrismFigurePose PrevPose;  // Pose being blended from.
    public float Blend;               // 0 = PrevPose, 1 = Pose.
    public float Progress;            // Fraction through the pose's phase.
    public float Time;                // Seconds, continuous.
    public int Facing;                // +1 right, -1 left.
    public Vector2 Aim;               // Dash direction; zero uses Facing.
    public float Flash;               // Hit flash, 0..1.
}

public static class PrismArt
{
    // 12 shards * (4 rim + 4 face) + core (6 rim + 6 face)
    // + lens (4 rim + 4 face) + eye (2 rim + 2 face)
    // + charge (4 rim + 4 face) = 128 triangles maximum.
    public const int MaxTriangles = 128;

    private static readonly Color Rim = new Color(15, 30, 45);
    private static readonly Color GlassShadow = new Color(35, 92, 125);
    private static readonly Color GlassDark = new Color(50, 130, 170);
    private static readonly Color GlassMid = new Color(65, 185, 213);
    private static readonly Color GlassLight = new Color(90, 220, 255);
    private static readonly Color CoreShadow = new Color(85, 145, 183);
    private static readonly Color CoreDark = new Color(130, 191, 220);
    private static readonly Color CoreMid = new Color(190, 225, 245);
    private static readonly Color CoreLight = new Color(230, 240, 255);
    private static readonly Color VioletDark = new Color(87, 57, 143);
    private static readonly Color Violet = new Color(200, 120, 255);
    private static readonly Color VioletLight = new Color(229, 192, 255);
    private static readonly Color FlashWhite = new Color(250, 251, 255);

    private struct Shape
    {
        public float CoreY, CoreX, Width, Height;
        public float RobeWidth, RobeLength, Coil, Stream, Flare, Splay;
        public float Crown, Charge, Lens, Ripple;
    }

    public static int Build(in PrismArtState s, Vector2 center,
                            Span<Vector2> verts, Span<Color> triColors)
    {
        int count = 0;
        int facing = s.Facing < 0 ? -1 : 1;
        float progress = Unit(s.Progress);
        float blend = Unit(s.Blend);
        blend = blend * blend * (3f - 2f * blend);
        float flash = Unit(s.Flash);
        double time = float.IsNaN(s.Time) || float.IsInfinity(s.Time) ? 0.0 : s.Time;
        center = new Vector2(Coordinate(center.X), Coordinate(center.Y));
        Vector2 aim = Direction(s.Aim, facing);
        // Work in facing-local space; mirror once on output. Aim remains world-directed.
        aim.X *= facing;
        Vector2 across = new Vector2(-aim.Y, aim.X);
        Shape previous = Pose(s.PrevPose, progress, time);
        Shape current = Pose(s.Pose, progress, time);
        Shape p = Mix(previous, current, blend);
        Vector2 core = new Vector2(0f, p.CoreY) + aim * p.CoreX;

        Span<Color> glass = stackalloc Color[4]
        {
            Tint(GlassShadow, flash), Tint(GlassDark, flash),
            Tint(GlassMid, flash), Tint(GlassLight, flash)
        };
        Span<Color> crystal = stackalloc Color[4]
        {
            Tint(CoreShadow, flash), Tint(CoreDark, flash),
            Tint(CoreMid, flash), Tint(CoreLight, flash)
        };
        Color rim = Tint(Rim, flash);
        Span<Vector2> shards = stackalloc Vector2[48];
        Span<Vector2> hubs = stackalloc Vector2[12];

        // Three staggered rows of four separate kites form a chunky, broken hem.
        // Endpoints, breadth and stream amount all vary continuously with the pose.
        for (int i = 0; i < 12; ++i)
        {
            int row = i / 4;
            int column = i % 4;
            float side = (column - 1.5f) / 1.5f;
            float outer = MathF.Abs(side);
            float wave = p.Ripple * (float)Math.Sin(time * 1.6 + i * 1.7);
            float x = side * (3.5f + row * 1.25f) * p.RobeWidth;
            float rootY = 0.5f + row * 5.0f * p.RobeLength;
            float tipY = (10.2f + row * 4.9f) * p.RobeLength;
            Vector2 root = new Vector2(x * 0.72f, rootY);
            Vector2 tip = new Vector2(x + wave, tipY - outer * 0.6f);
            root += aim * (p.Coil * 0.6f);
            tip -= aim * (p.Coil * (row == 0 ? 2f : 0.5f));

            // Fall turns the outer hem upward: an open, inverted tulip.
            Vector2 liftedRoot = new Vector2(side * (4f + row * 2f), 3f + row * 4f);
            Vector2 liftedTip = new Vector2(side * (10f + row * 3f),
                                            9f + row * 2f - outer * 8f + wave);
            root = Vector2.Lerp(root, liftedRoot, p.Flare);
            tip = Vector2.Lerp(tip, liftedTip, p.Flare);

            // Impact lays the kites almost flat, with their tips on the floor.
            Vector2 floorRoot = new Vector2(side * (3f + row * 2f), 12f + row * 2.4f);
            Vector2 floorTip = new Vector2(side * (14f + row * 4.6f), 20.0f - outer * 0.3f);
            root = Vector2.Lerp(root, floorRoot, p.Splay);
            tip = Vector2.Lerp(tip, floorTip, p.Splay);

            // Dash is an oriented comet, including vertical and diagonal directions.
            float distance = 3f + row * 6.2f + column * 0.65f;
            float lane = side * (3.5f - row * 0.7f);
            float ripple = 0.55f * MathF.Sin(progress * 6.2831853f + i * 1.3f);
            Vector2 streamRoot = core - aim * distance + across * lane;
            Vector2 streamTip = core - aim * (distance + 9f - row * 0.4f)
                              + across * (lane * 0.55f + ripple);
            root = Vector2.Lerp(root, streamRoot, p.Stream);
            tip = Vector2.Lerp(tip, streamTip, p.Stream);

            // Two shoulder shards travel upward into a floating crown.
            if (i == 0 || i == 3)
            {
                float crownSide = i == 0 ? -1f : 1f;
                Vector2 crownRoot = new Vector2(crownSide * 6.5f, -12.5f);
                Vector2 crownTip = new Vector2(crownSide * 7.6f, -21f + wave);
                root = Vector2.Lerp(root, crownRoot, p.Crown);
                tip = Vector2.Lerp(tip, crownTip, p.Crown);
            }

            float width = (2.55f - row * 0.25f) * (1f - p.Coil * 0.35f);
            width *= 1f - p.Stream * row * 0.12f;
            // A safe perpendicular remains continuous even when endpoints coincide.
            Vector2 axis = tip - root;
            float length = MathF.Sqrt(axis.X * axis.X + axis.Y * axis.Y + 0.01f);
            Vector2 normal = new Vector2(axis.Y, -axis.X) / length;
            Vector2 shoulder = Vector2.Lerp(root, tip, 0.32f);
            int k = i * 4;
            shards[k] = World(center, facing, root);
            shards[k + 1] = World(center, facing, shoulder + normal * width);
            shards[k + 2] = World(center, facing, tip);
            shards[k + 3] = World(center, facing, shoulder - normal * width);
            hubs[i] = World(center, facing, Vector2.Lerp(root, tip, 0.43f));
        }

        // All shard silhouettes precede all faces, so facet seams stay dark.
        for (int i = 0; i < 12; ++i)
            Fan(shards.Slice(i * 4, 4), hubs[i], 0.8f, rim, verts, triColors, ref count);
        for (int i = 0; i < 12; ++i)
            Facets(shards.Slice(i * 4, 4), hubs[i], glass, verts, triColors, ref count);

        // Six broad planes make the pale elongated crystal readable at 1x.
        Span<Vector2> body = stackalloc Vector2[6];
        body[0] = World(center, facing, core + new Vector2(0f, -7f * p.Height));
        body[1] = World(center, facing, core + new Vector2(4.5f * p.Width, -2f * p.Height));
        body[2] = World(center, facing, core + new Vector2(3.4f * p.Width, 2.5f * p.Height));
        body[3] = World(center, facing, core + new Vector2(0f, 5f * p.Height));
        body[4] = World(center, facing, core + new Vector2(-3.4f * p.Width, 2.5f * p.Height));
        body[5] = World(center, facing, core + new Vector2(-4.5f * p.Width, -2f * p.Height));
        Vector2 coreHub = World(center, facing, core + new Vector2(-0.7f, -1f));
        Fan(body, coreHub, 0.85f, rim, verts, triColors, ref count);
        Facets(body, coreHub, crystal, verts, triColors, ref count);

        Span<Color> lens = stackalloc Color[4]
        {
            Tint(VioletDark, flash), Tint(Violet, flash),
            Tint(Color.Lerp(Violet, VioletLight, p.Lens), flash),
            Tint(Color.Lerp(VioletLight, FlashWhite, p.Lens), flash)
        };
        Span<Vector2> diamond = stackalloc Vector2[4];
        Vector2 heart = core + new Vector2(0.2f, -0.4f);
        Diamond(diamond, center, facing, heart, 2.1f, 2.7f);
        Vector2 heartWorld = World(center, facing, heart);
        Fan(diamond, heartWorld, 0.45f, Tint(VioletDark, flash), verts, triColors, ref count);
        Facets(diamond, heartWorld, lens, verts, triColors, ref count);

        // A broad dark eye slit sits on the facing side of the lens.
        Vector2 eye = core + new Vector2(2.35f, -1.1f);
        Quad(World(center, facing, eye + new Vector2(-1.6f, -1.3f)),
             World(center, facing, eye + new Vector2(1.8f, -1f)),
             World(center, facing, eye + new Vector2(1.5f, 1.2f)),
             World(center, facing, eye + new Vector2(-1.6f, 1.1f)),
             rim, verts, triColors, ref count);
        Quad(World(center, facing, eye + new Vector2(-1f, -0.7f)),
             World(center, facing, eye + new Vector2(1.2f, -0.5f)),
             World(center, facing, eye + new Vector2(1.1f, 0.7f)),
             World(center, facing, eye + new Vector2(-1f, 0.6f)),
             Tint(Color.Lerp(Violet, FlashWhite, p.Lens), flash), verts, triColors, ref count);

        // Charge shrinks to a point, including its rim, instead of switching on.
        Vector2 charge = new Vector2(0f, -20f);
        Diamond(diamond, center, facing, charge, 2.5f * p.Charge, 3.4f * p.Charge);
        Vector2 chargeWorld = World(center, facing, charge);
        Fan(diamond, chargeWorld, 0.65f * p.Charge, rim, verts, triColors, ref count);
        Facets(diamond, chargeWorld, lens, verts, triColors, ref count);
        return count;
    }

    private static Shape Pose(PrismFigurePose pose, float progress, double time)
    {
        float bob = (float)Math.Sin(time * 1.7);
        Shape p = new Shape
        {
            CoreY = -5f, Width = 1f, Height = 1f,
            RobeWidth = 1f, RobeLength = 1f, Lens = 0.35f, Ripple = 0.35f
        };
        switch (pose)
        {
            case PrismFigurePose.Crouch:
                // Short, tight robe; sinking core and backward shoulder tips coil up.
                p.CoreY += 2f + progress;
                p.CoreX = 0.7f + 0.8f * progress;
                p.RobeWidth = 0.48f;
                p.RobeLength = 0.74f;
                p.Coil = 0.6f + 0.4f * progress;
                p.Lens = 0.5f + 0.5f * progress;
                p.Ripple = 0.1f;
                break;
            case PrismFigurePose.Dash:
                // Core leads a long, narrow tail oriented against Aim.
                p.CoreX = 3f;
                p.Stream = 1f;
                p.Lens = 1f;
                p.Ripple = 0f;
                break;
            case PrismFigurePose.Fall:
                // High core, lifted hem and upturned outer petals.
                p.CoreY = -7f + bob * 0.5f;
                p.Flare = 1f;
                p.Lens = 0.45f;
                p.Ripple = 0.6f;
                break;
            case PrismFigurePose.Land:
                // Broad floor-level starburst eases inward without losing its pose.
                float recover = progress * progress * (3f - 2f * progress);
                p.CoreY = 5f - 4f * recover;   // dropped onto the splayed hem
                p.Width = 1.3f - recover * 0.1f;
                p.Height = 0.78f + recover * 0.08f;
                p.Splay = 1f - recover * 0.18f;
                p.Lens = 1f - recover * 0.5f;
                p.Ripple = 0f;
                break;
            case PrismFigurePose.Cast:
                // Raised core, two crown shards and a growing charge diamond.
                p.CoreY = -7f + bob * 0.35f;
                p.RobeWidth = 1.25f;
                p.Crown = 0.82f + progress * 0.18f;
                p.Charge = progress;
                p.Lens = 0.75f + progress * 0.25f;
                break;
            default:
                // Calm narrow robe; only the hovering core and hem ripple move.
                p.CoreY += bob * 0.85f;
                break;
        }
        return p;
    }

    private static Shape Mix(Shape a, Shape b, float t)
        => new Shape
        {
            CoreY = MathHelper.Lerp(a.CoreY, b.CoreY, t),
            CoreX = MathHelper.Lerp(a.CoreX, b.CoreX, t),
            Width = MathHelper.Lerp(a.Width, b.Width, t),
            Height = MathHelper.Lerp(a.Height, b.Height, t),
            RobeWidth = MathHelper.Lerp(a.RobeWidth, b.RobeWidth, t),
            RobeLength = MathHelper.Lerp(a.RobeLength, b.RobeLength, t),
            Coil = MathHelper.Lerp(a.Coil, b.Coil, t),
            Stream = MathHelper.Lerp(a.Stream, b.Stream, t),
            Flare = MathHelper.Lerp(a.Flare, b.Flare, t),
            Splay = MathHelper.Lerp(a.Splay, b.Splay, t),
            Crown = MathHelper.Lerp(a.Crown, b.Crown, t),
            Charge = MathHelper.Lerp(a.Charge, b.Charge, t),
            Lens = MathHelper.Lerp(a.Lens, b.Lens, t),
            Ripple = MathHelper.Lerp(a.Ripple, b.Ripple, t)
        };

    private static float Unit(float value)
        => float.IsNaN(value) ? 0f : MathHelper.Clamp(value, 0f, 1f);

    private static float Coordinate(float value)
        => float.IsNaN(value) || float.IsInfinity(value) ? 0f
           : MathHelper.Clamp(value, -10000000f, 10000000f);

    private static Vector2 Direction(Vector2 value, int facing)
    {
        if (float.IsNaN(value.X) || float.IsInfinity(value.X)
            || float.IsNaN(value.Y) || float.IsInfinity(value.Y))
            return new Vector2(facing, 0f);
        float scale = Math.Max(MathF.Abs(value.X), MathF.Abs(value.Y));
        if (scale < 0.00001f)
            return new Vector2(facing, 0f);
        value /= scale;
        return value / MathF.Sqrt(value.X * value.X + value.Y * value.Y);
    }

    private static Color Tint(Color color, float flash)
        => Color.Lerp(color, FlashWhite, flash);

    private static Vector2 World(Vector2 center, int facing, Vector2 point)
        => center + new Vector2(point.X * facing, point.Y);

    private static void Diamond(Span<Vector2> points, Vector2 center, int facing,
                                Vector2 hub, float width, float height)
    {
        points[0] = World(center, facing, hub + new Vector2(0f, -height));
        points[1] = World(center, facing, hub + new Vector2(width, 0f));
        points[2] = World(center, facing, hub + new Vector2(0f, height));
        points[3] = World(center, facing, hub + new Vector2(-width, 0f));
    }

    private static void Facets(ReadOnlySpan<Vector2> points, Vector2 hub,
                               ReadOnlySpan<Color> shades, Span<Vector2> verts,
                               Span<Color> colors, ref int count)
    {
        for (int i = 0; i < points.Length; ++i)
        {
            Vector2 a = points[i];
            Vector2 b = points[(i + 1) % points.Length];
            Vector2 face = (a - hub + b - hub) * 0.5f;
            // Shade in world space, so the light stays upper-left after mirroring.
            float light = face.X + face.Y * 0.7f;
            float shade = MathHelper.Clamp(1.5f - light * 0.55f, 0f, 3f);
            int lower = Math.Min(2, (int)shade);
            // Each face stays flat; interpolation avoids lighting pops during morphs.
            Color color = Color.Lerp(shades[lower], shades[lower + 1], shade - lower);
            Tri(hub, a, b, color, verts, colors, ref count);
        }
    }

    private static void Fan(ReadOnlySpan<Vector2> points, Vector2 hub, float rim,
                            Color color, Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        for (int i = 0; i < points.Length; ++i)
        {
            Vector2 a = Expand(points[i], hub, rim);
            Vector2 b = Expand(points[(i + 1) % points.Length], hub, rim);
            Tri(hub, a, b, color, verts, colors, ref count);
        }
    }

    private static Vector2 Expand(Vector2 point, Vector2 hub, float amount)
    {
        Vector2 delta = point - hub;
        float length = MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
        return length > 0.00001f ? point + delta * (amount / length) : point;
    }

    private static void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color,
                             Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Tri(a, b, c, color, verts, colors, ref count);
        Tri(a, c, d, color, verts, colors, ref count);
    }

    private static void Tri(Vector2 a, Vector2 b, Vector2 c, Color color,
                            Span<Vector2> verts, Span<Color> colors, ref int count)
    {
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
}
