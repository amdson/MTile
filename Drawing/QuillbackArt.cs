using System;
using Microsoft.Xna.Framework;

namespace MTile;

public struct QuillbackArtState
{
    public QuillbackPose Pose;       // current pose
    public QuillbackPose PrevPose;   // pose being blended from
    public float Blend;              // 0 = PrevPose, 1 = Pose
    public float Progress;           // 0..1 through the current pose's phase
    public float Time;               // seconds, continuous
    public int Facing;               // +1 right, -1 left (snout side)
    public float Shield;             // remaining shell / max shell
    public float Open;               // vulnerable window
    public float Spin;               // radians, roll angle of the ball
    public float Flash;              // hit flash
}

public static class QuillbackArt
{
    public const int MaxTriangles = 232;
    private const float Tau = 6.28318530718f;
    private const int Plates = 12;
    private const int Quills = 11;
    private static readonly Color Rim = new Color(20, 24, 34);
    private static readonly Color PlateLight = new Color(130, 150, 185);
    private static readonly Color PlateMid = new Color(85, 100, 130);
    private static readonly Color PlateDark = new Color(50, 60, 80);
    private static readonly Color QuillLight = new Color(225, 230, 240);
    private static readonly Color QuillBase = new Color(160, 170, 190);
    private static readonly Color Skin = new Color(205, 150, 115);
    private static readonly Color SkinShade = new Color(150, 96, 77);
    private static readonly Color Broken = new Color(205, 120, 95);
    private static readonly Color Amber = new Color(255, 190, 60);
    private static readonly Color Hot = new Color(255, 70, 70);
    private static readonly Color FlashWhite = new Color(255, 250, 240);

    private struct Shape
    {
        public float Curl, X, Y, Tilt, Rake, Length, Width, Minimum;
        public float Stride, Splay, TailY, SnoutY, Reach, Dazed, Tremble;
    }

    // Worst case: shell 60, quills 33, belly 12, feet 24, tail 25,
    // snout/nose 24, paw/claws 18, eye/pupil 13, X 2, stars 6 = 217.
    // Degenerate triangles disappear continuously as appendages tuck inside the ball.
    public static int Build(in QuillbackArtState s, Vector2 center,
                            Span<Vector2> verts, Span<Color> triColors)
    {
        int count = 0;
        float flash = Unit(s.Flash), open = Unit(s.Open), shield = Unit(s.Shield);
        float blend = Unit(s.Blend);
        blend = blend * blend * (3f - 2f * blend);
        float progress = Unit(s.Progress);
        double time = Finite(s.Time);
        // Reduce the angle in double precision before any interpolation or trig.
        float spin = (float)(Finite(s.Spin) % Tau);
        Shape p = Mix(Pose(s.PrevPose, progress, time), Pose(s.Pose, progress, time), blend);
        float facing = s.Facing < 0 ? -1f : 1f;
        float tuck = 1f - p.Curl;
        Color rim = Tint(Rim, flash);
        Color skin = Tint(Color.Lerp(Skin, Hot, open), flash);
        Color skinShade = Tint(Color.Lerp(SkinShade, Hot, open * 0.8f), flash);
        Color red = Tint(Hot, flash);
        Color amber = Tint(Amber, flash);
        float damage = (1f - shield) * 0.35f;
        Color light = Tint(Color.Lerp(PlateLight, Broken, damage), flash);
        Color mid = Tint(Color.Lerp(PlateMid, Broken, damage), flash);
        Color dark = Tint(Color.Lerp(PlateDark, Broken, damage), flash);
        Color seam = Tint(Color.Lerp(PlateDark, Hot, open), flash);
        Color ivory = Tint(QuillLight, flash);
        Color baseColor = Tint(QuillBase, flash);
        Vector2 body = new Vector2(p.X, p.Y);

        // Tail and stubby feet sit behind the belly. Every appendage shrinks to zero.
        Vector2 tail = (body + new Vector2(-18f, p.TailY)) * tuck;
        Vector2 root = (body + new Vector2(-9f, 2f)) * tuck;
        Vector2 tailSide = new Vector2(0f, 1.7f * tuck);
        Quad(root - tailSide, tail - tailSide, tail + tailSide, root + tailSide,
             rim, verts, triColors, ref count);
        Quad(root - tailSide * 0.5f, tail - tailSide * 0.5f,
             tail + tailSide * 0.5f, root + tailSide * 0.5f,
             skinShade, verts, triColors, ref count);
        for (int i = 0; i < 3; ++i)
        {
            float a = 2.1f + i * 1.05f;
            Vector2 d = Direction(a), side = new Vector2(-d.Y, d.X);
            Vector2 b = tail + d * (2f * tuck), tip = tail + d * (4.8f * tuck);
            Tri(b - side * tuck, tip, b + side * tuck, rim, verts, triColors, ref count);
            Tri(b - side * (0.6f * tuck), tip - d * (0.7f * tuck), b,
                ivory, verts, triColors, ref count);
            Tri(b, tip - d * (0.7f * tuck), b + side * (0.6f * tuck),
                baseColor, verts, triColors, ref count);
        }
        Gem(tail, 3f * tuck, 2.5f * tuck, 0f, rim, mid, dark, facing,
            verts, triColors, ref count);
        for (int i = 0; i < 2; ++i)
        {
            float sign = i == 0 ? -1f : 1f;
            Vector2 foot = new Vector2(sign * (7f + p.Splay) + p.X + sign * p.Stride,
                                       6.9f - Math.Max(0f, sign * p.Stride) * 0.3f) * tuck;
            Gem(foot, 3.1f * tuck, 2.1f * tuck, sign * p.Splay * 0.09f,
                rim, skin, skinShade, facing, verts, triColors, ref count);
        }
        Gem((body + new Vector2(0f, 3.5f)) * tuck, 11.7f * tuck, 4f * tuck, 0f,
            rim, skin, skinShade, facing, verts, triColors, ref count);

        // A tapered muzzle and solid black nose remain readable at native scale.
        Vector2 muzzle = (body + new Vector2(10.8f, 2f + p.SnoutY)) * tuck;
        Gem(muzzle, 5f * tuck, 3f * tuck, 0.13f + p.Tilt,
            rim, skin, skinShade, facing, verts, triColors, ref count);
        Vector2 nose = (body + new Vector2(15.1f, 2.7f + p.SnoutY)) * tuck;
        Gem(nose, 1.5f * tuck, 1.4f * tuck, 0f,
            rim, rim, dark, facing, verts, triColors, ref count);
        Vector2 paw = (body + new Vector2(9f + p.Reach, 5.2f)) * tuck;
        Gem(paw, 3.2f * tuck, 2.3f * tuck, -0.2f,
            rim, skin, skinShade, facing, verts, triColors, ref count);
        float claw = p.Reach / 6f * tuck;
        for (int i = 0; i < 3; ++i)
        {
            Vector2 b = paw + new Vector2(1.7f * tuck, (i - 1f) * 1.8f * tuck);
            Tri(b + new Vector2(0f, -0.9f * claw), b + new Vector2(4f, 1f) * claw,
                b + new Vector2(0f, 0.9f * claw), rim, verts, triColors, ref count);
            Tri(b + new Vector2(0.2f, -0.5f) * claw, b + new Vector2(3.4f, 0.8f) * claw,
                b + new Vector2(0.2f, 0.5f) * claw, red, verts, triColors, ref count);
        }

        Span<Vector2> edge = stackalloc Vector2[Plates];
        Span<Vector2> inner = stackalloc Vector2[Plates];
        Span<Vector2> outline = stackalloc Vector2[Plates];
        Vector2 hub = Vector2.Lerp(body + new Vector2(0f, -1f), Vector2.Zero, p.Curl);
        for (int i = 0; i < Plates; ++i)
        {
            float a = MathF.PI + i * Tau / Plates;
            Vector2 d = Direction(a);
            Vector2 walk = body + Rotate(new Vector2(d.X * 12.1f,
                -1f + d.Y * (d.Y < 0f ? 6f : 4f)), p.Tilt);
            Vector2 ball = Direction(a + spin) * 8.5f;
            edge[i] = Vector2.Lerp(walk, ball, p.Curl);
            inner[i] = Vector2.Lerp(hub, edge[i], 0.48f);
            outline[i] = hub + (edge[i] - hub) * 1.09f;
        }
        Fan(hub, outline, rim, verts, triColors, ref count);

        Span<Vector2> roots = stackalloc Vector2[Quills];
        Span<Vector2> tips = stackalloc Vector2[Quills];
        Span<Vector2> sides = stackalloc Vector2[Quills];
        float length = Math.Max(p.Minimum, (1.5f + 6.5f * shield) * p.Length);
        length *= 1f - open * p.Tremble * 0.12f;
        for (int i = 0; i < Quills; ++i)
        {
            float a = MathF.PI + i * MathF.PI / (Quills - 1);
            float ringAngle = MathF.PI + i * Tau / Quills + spin;
            Vector2 d = Direction(a);
            Vector2 walkRoot = body + Rotate(new Vector2(d.X * 11.4f, -1f + d.Y * 5.8f), p.Tilt);
            Vector2 walkDirection = Direction(a + p.Rake * MathF.Sin(a));
            // Drooping quills point sideways/down; the angular morph never snaps.
            walkDirection = Vector2.Lerp(walkDirection, new Vector2(-0.85f, 0.5f), p.Dazed);
            roots[i] = Vector2.Lerp(walkRoot, Direction(ringAngle) * 8.1f, p.Curl);
            Vector2 axis = Vector2.Lerp(Rotate(walkDirection, p.Tilt), Direction(ringAngle), p.Curl);
            float ripple = 0.45f * p.Tremble * (float)Math.Sin(time * 13.0 + i * 1.7);
            tips[i] = roots[i] + axis * (length + ripple);
            float width = p.Width * (0.8f + 0.2f * shield);
            sides[i] = new Vector2(-axis.Y, axis.X) * width;
            Tri(roots[i] - sides[i] * 1.35f, tips[i] + axis * 0.65f,
                roots[i] + sides[i] * 1.35f, rim, verts, triColors, ref count);
        }
        // Red backing shows through broad inset plate seams, including the ball core.
        Fan(hub, edge, seam, verts, triColors, ref count);
        for (int i = 0; i < Plates; ++i)
        {
            int j = (i + 1) % Plates;
            Vector2 a = Vector2.Lerp(edge[i], edge[j], 0.045f);
            Vector2 b = Vector2.Lerp(edge[j], edge[i], 0.045f);
            Vector2 c = Vector2.Lerp(inner[j], inner[i], 0.06f);
            Vector2 d = Vector2.Lerp(inner[i], inner[j], 0.06f);
            Vector2 normal = (a + b) * 0.5f - hub;
            Color face = normal.X * facing + normal.Y < -2f ? light : mid;
            Tri(a, b, d, face, verts, triColors, ref count);
            Tri(b, c, d, normal.X * facing > 2f ? dark : mid, verts, triColors, ref count);
            Vector2 core = Vector2.Lerp(hub, (c + d) * 0.5f, open * 0.55f);
            Tri(d, c, core, face, verts, triColors, ref count);
        }
        for (int i = 0; i < Quills; ++i)
        {
            Color left = sides[i].X * facing + sides[i].Y > 0f ? ivory : baseColor;
            Color right = sides[i].X * facing + sides[i].Y > 0f ? baseColor : ivory;
            Tri(roots[i] - sides[i], tips[i], roots[i], left, verts, triColors, ref count);
            Tri(roots[i], tips[i], roots[i] + sides[i], right, verts, triColors, ref count);
        }

        Vector2 eye = (body + new Vector2(10.9f, p.SnoutY)) * tuck;
        float eyeSize = tuck * (1f - p.Dazed);
        Gem(eye, 1.8f * eyeSize, 1.6f * eyeSize, 0f,
            rim, amber, amber, facing, verts, triColors, ref count);
        Tri(eye + new Vector2(0.2f, -0.9f) * eyeSize,
            eye + new Vector2(0.9f, 0f) * eyeSize,
            eye + new Vector2(0.2f, 0.9f) * eyeSize, rim, verts, triColors, ref count);
        float cross = p.Dazed * tuck;
        Tri(eye + new Vector2(-1.6f, -1.5f) * cross,
            eye + new Vector2(-0.6f, -1.5f) * cross,
            eye + new Vector2(1.6f, 1.6f) * cross, rim, verts, triColors, ref count);
        Tri(eye + new Vector2(1.6f, -1.5f) * cross,
            eye + new Vector2(0.6f, -1.5f) * cross,
            eye + new Vector2(-1.6f, 1.6f) * cross, rim, verts, triColors, ref count);
        for (int i = 0; i < 3; ++i)
        {
            double a = time * 1.8 + i * Tau / 3f;
            Vector2 star = new Vector2(5f + 6f * (float)Math.Cos(a),
                                       -13f + 1.2f * (float)Math.Sin(a));
            float size = 1.9f * cross;
            Tri(star + new Vector2(0f, -size), star + new Vector2(size, size),
                star + new Vector2(-size, size), rim, verts, triColors, ref count);
            Tri(star + new Vector2(0f, -size * 0.75f), star + new Vector2(size * 0.7f, size * 0.7f),
                star + new Vector2(-size * 0.7f, size * 0.7f), amber, verts, triColors, ref count);
        }

        // Work in local pixels throughout, then mirror every asymmetric detail together.
        center = new Vector2(SafeCenter(center.X), SafeCenter(center.Y));
        for (int i = 0; i < count * 3; ++i)
            verts[i] = center + new Vector2(verts[i].X * facing, verts[i].Y);
        return count;
    }

    private static Shape Pose(QuillbackPose pose, float progress, double time)
    {
        Shape p = new Shape { Length = 1f, Width = 0.95f, Rake = 0.5f,
                              TailY = -1f, Y = 0.35f * (float)Math.Sin(time * 2.2) };
        switch (pose)
        {
            // Forward lean, alternating stubby feet, flattened crest and lifted tail.
            case QuillbackPose.Run:
                p.X = 2f; p.Rake = 0.95f; p.Length = 0.9f;
                p.Stride = 1.4f * (float)Math.Sin(time * Tau * 8.0);
                p.TailY = -4f + 0.6f * (float)Math.Sin(time * 7.0);
                break;
            // Sink and coil backward as the raised tail and upright crest wind up.
            case QuillbackPose.Crouch:
                p.Y = 2f + progress; p.X = -1f - progress;
                p.Length = 1.15f + 0.1f * progress; p.Rake = -0.15f;
                p.TailY = -7f - 2f * progress; p.SnoutY = -1f;
                break;
            // A forward lunge with a broad digging paw, peaking halfway through.
            case QuillbackPose.Strike:
                float swipe = MathF.Sin(progress * MathF.PI);
                p.X = 2f + swipe; p.Y = 0.8f; p.SnoutY = 1.2f;
                p.Reach = 3f + 3f * swipe; p.Rake = 1.1f; p.TailY = 4f;
                break;
            // Round shell, radial quills, all soft appendages tucked away.
            case QuillbackPose.Ball:
                p.Curl = 1f; p.Minimum = 2f; p.Y = 0f;
                break;
            // Wider, longer spikes and an exposed red core distinguish the storm.
            case QuillbackPose.Bristle:
                p.Curl = 1f; p.Length = 1.4f; p.Minimum = 6f;
                p.Width = 1.55f; p.Tremble = 1f; p.Y = 0f;
                break;
            // Slumped shell, grounded muzzle/tail, splayed feet and drooping stubs.
            case QuillbackPose.Dazed:
                p.Y = 2.1f; p.Tilt = 0.21f; p.Length = 0.35f;
                p.Splay = 2f; p.SnoutY = 2.4f; p.TailY = 4f; p.Dazed = 1f;
                break;
        }
        return p;
    }

    private static Shape Mix(Shape a, Shape b, float t)
    {
        return new Shape
        {
            Curl = Lerp(a.Curl, b.Curl, t), X = Lerp(a.X, b.X, t), Y = Lerp(a.Y, b.Y, t),
            Tilt = Lerp(a.Tilt, b.Tilt, t), Rake = Lerp(a.Rake, b.Rake, t),
            Length = Lerp(a.Length, b.Length, t), Width = Lerp(a.Width, b.Width, t),
            Minimum = Lerp(a.Minimum, b.Minimum, t), Stride = Lerp(a.Stride, b.Stride, t),
            Splay = Lerp(a.Splay, b.Splay, t), TailY = Lerp(a.TailY, b.TailY, t),
            SnoutY = Lerp(a.SnoutY, b.SnoutY, t), Reach = Lerp(a.Reach, b.Reach, t),
            Dazed = Lerp(a.Dazed, b.Dazed, t), Tremble = Lerp(a.Tremble, b.Tremble, t)
        };
    }

    private static float Lerp(float a, float b, float t) => MathHelper.Lerp(a, b, t);
    private static float Unit(float v) => float.IsNaN(v) ? 0f : MathHelper.Clamp(v, 0f, 1f);
    private static double Finite(float v) => float.IsNaN(v) || float.IsInfinity(v) ? 0.0 : v;
    private static float SafeCenter(float v) => (float)Math.Max(-1e20, Math.Min(1e20, Finite(v)));
    private static Color Tint(Color c, float flash) => Color.Lerp(c, FlashWhite, flash);
    private static Vector2 Direction(float a) => new Vector2(MathF.Cos(a), MathF.Sin(a));
    private static Vector2 Rotate(Vector2 v, float a)
    {
        float c = MathF.Cos(a), s = MathF.Sin(a);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }

    // Six broad facets over a slightly larger dark silhouette; no heap storage.
    private static void Gem(Vector2 center, float rx, float ry, float angle,
                            Color rim, Color light, Color shade, float facing,
                            Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Span<Vector2> polygon = stackalloc Vector2[6];
        for (int i = 0; i < 6; ++i)
        {
            Vector2 d = Direction(i * Tau / 6f);
            polygon[i] = center + Rotate(new Vector2(d.X * rx, d.Y * ry), angle);
        }
        Fan(center, polygon, rim, verts, colors, ref count);
        for (int i = 0; i < 6; ++i)
        {
            Vector2 a = Vector2.Lerp(center, polygon[i], 0.77f);
            Vector2 b = Vector2.Lerp(center, polygon[(i + 1) % 6], 0.77f);
            Vector2 n = (a + b) * 0.5f - center;
            Tri(center, a, b, n.X * facing + n.Y < 0f ? light : shade,
                verts, colors, ref count);
        }
    }

    private static void Fan(Vector2 hub, ReadOnlySpan<Vector2> polygon, Color color,
                            Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        for (int i = 0; i < polygon.Length; ++i)
            Tri(hub, polygon[i], polygon[(i + 1) % polygon.Length], color, verts, colors, ref count);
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
        verts[v] = a; verts[v + 1] = b; verts[v + 2] = c;
        colors[count++] = color;
    }
}
