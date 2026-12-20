using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// The Hand boss's silhouette (HandBossEnemy / HandBossSprite), written by the astra model
// to a spec and integrated by hand. Code-rendered: ~205 triangles drawn through
// DrawContext.FillTriangle, identical topology for every pose so HandPose.Lerp blends
// any two without popping.
// Palm-centred local frame: Y down; fingertips point up at Rotation 0.
// Poses: Open, Fist, Point, Snap, Press, Spread, Hurt, Death.
public struct HandPose
{
    public float Rotation;
    public Vector2 Offset;
    public float Scale;
    public float Curl0, Curl1, Curl2, Curl3, Curl4;
    public float Spread0, Spread1, Spread2, Spread3, Spread4;
    public float PalmSquash;

    public static HandPose Lerp(in HandPose a, in HandPose b, float t)
    {
        t = MathHelper.Clamp(t, 0f, 1f);
        return new HandPose
        {
            Rotation = MathHelper.Lerp(a.Rotation, b.Rotation, t),
            Offset = a.Offset + (b.Offset - a.Offset) * t,
            Scale = MathHelper.Lerp(a.Scale, b.Scale, t),
            Curl0 = MathHelper.Lerp(a.Curl0, b.Curl0, t),
            Curl1 = MathHelper.Lerp(a.Curl1, b.Curl1, t),
            Curl2 = MathHelper.Lerp(a.Curl2, b.Curl2, t),
            Curl3 = MathHelper.Lerp(a.Curl3, b.Curl3, t),
            Curl4 = MathHelper.Lerp(a.Curl4, b.Curl4, t),
            Spread0 = MathHelper.Lerp(a.Spread0, b.Spread0, t),
            Spread1 = MathHelper.Lerp(a.Spread1, b.Spread1, t),
            Spread2 = MathHelper.Lerp(a.Spread2, b.Spread2, t),
            Spread3 = MathHelper.Lerp(a.Spread3, b.Spread3, t),
            Spread4 = MathHelper.Lerp(a.Spread4, b.Spread4, t),
            PalmSquash = MathHelper.Lerp(a.PalmSquash, b.PalmSquash, t)
        };
    }
}

public static class HandBossFigure
{
    private const int JointSides = 8;
    // FillTriangle span height (world px). 1 px keeps the ~205-triangle figure (x5 with
    // the rim passes) to a few thousand SpriteBatch quads a frame.
    private const float SpanStep = 1f;
    private const float JointBend = 0.61086524f; // 35 degrees per joint.
    private const float ThumbBaseFold = 1.4f;

    private readonly struct Digit
    {
        public readonly Vector2 Root;
        public readonly float Angle, Outward, L0, L1, L2, Width;
        public readonly int Segments;

        public Digit(float x, float y, float angle, float outward,
                     float l0, float l1, float l2, float width, int segments)
        {
            Root = new Vector2(x, y);
            Angle = angle;
            Outward = outward;
            L0 = l0;
            L1 = l1;
            L2 = l2;
            Width = width;
            Segments = segments;
        }
    }

    // Angles are clockwise from up. The thumb side is negative local X;
    // positive spread always increases outward splay. The central digit's
    // otherwise ambiguous outward direction is chosen toward the thumb.
    private static readonly Digit[] Digits =
    {
        new Digit(-18f, 4f, -0.87266463f, -1f, 14f, 11f, 0f, 9f, 2),
        new Digit(-11f, -18f, -0.08f, -1f, 13f, 8f, 6f, 8f, 3),
        new Digit(-1f, -20f, 0f, -1f, 15f, 9f, 6f, 8.5f, 3),
        new Digit(9f, -18.5f, 0.07f, 1f, 14f, 8f, 6f, 8f, 3),
        new Digit(17f, -14.5f, 0.20f, 1f, 10f, 6f, 5f, 7f, 3)
    };

    // Ordered convex outline, including the shallow arch under the knuckles.
    private static readonly Vector2[] Palm =
    {
        new Vector2(-1f, -21f), new Vector2(9f, -20f),
        new Vector2(17f, -16f), new Vector2(20f, -9f),
        new Vector2(21f, 0f), new Vector2(19f, 10f),
        new Vector2(14f, 18f), new Vector2(7f, 22f),
        new Vector2(-5f, 22f), new Vector2(-13f, 18f),
        new Vector2(-19f, 10f), new Vector2(-21f, 1f),
        new Vector2(-20f, -8f), new Vector2(-17f, -15f),
        new Vector2(-10f, -19f)
    };

    public static HandPose Rest(float breath)
    {
        float sway = MathF.Sin(MathHelper.Clamp(breath, 0f, 1f) * MathHelper.TwoPi);
        return new HandPose
        {
            Scale = 1f + 0.01f * sway,
            Curl0 = 0.04f, Curl1 = 0.025f, Curl2 = 0f,
            Curl3 = 0.025f, Curl4 = 0.04f,
            Spread0 = 0.015f + 0.025f * sway,
            Spread1 = 0.025f + 0.025f * sway,
            Spread2 = 0.012f * sway,
            Spread3 = 0.025f - 0.02f * sway,
            Spread4 = 0.04f - 0.025f * sway
        };
    }

    public static HandPose PoseFor(HandGesture g, float phase, float aimAngle)
    {
        float p = MathHelper.Clamp(phase, 0f, 1f);
        HandPose open = Rest(0.5f);
        HandPose pose = open;
        float pulse = MathF.Sin(p * MathHelper.Pi);
        switch (g)
        {
            case HandGesture.Open:
                return open;

            case HandGesture.Fist:
                float tighten = Smooth(p / 0.6f);
                float curl = MathHelper.Lerp(0.6f, 1f, tighten);
                SetCurls(ref pose, MathHelper.Lerp(0.6f, 0.8f, tighten),
                         curl, curl, curl, curl);
                SetSpreads(ref pose, -0.35f, 0f, 0f, 0f, 0f);
                pose.PalmSquash = MathHelper.Lerp(0.2f, 0.5f, tighten);
                float hold = MathHelper.Clamp((p - 0.6f) / 0.4f, 0f, 1f);
                pose.Rotation = 0.03f * MathF.Sin(hold * MathHelper.TwoPi * 3f);
                return pose;

            case HandGesture.Point:
                SetCurls(ref pose, 0.6f, 0f, 0.95f, 0.95f, 0.95f);
                // Cancel the index's resting cant so its axis matches the aim.
                SetSpreads(ref pose, -0.3f, -0.08f, 0f, 0f, 0f);
                pose.PalmSquash = 0.25f;
                pose.Rotation = aimAngle + MathHelper.PiOver2;
                pose.Offset = new Vector2(MathF.Cos(aimAngle), MathF.Sin(aimAngle))
                              * (4f * pulse);
                return pose;

            case HandGesture.Snap:
                SetCurls(ref pose, 0.55f, 0.2f, 0.45f, 0.75f, 0.75f);
                // Swing the middle finger down around its base to meet the
                // opposed thumb. Their rounded tips meet near (-17, -11).
                SetSpreads(ref pose, 0.37f, 0.04f, 1.6f, 0f, 0f);
                pose.Rotation = -0.12f;
                HandPose snapped = pose;
                snapped.Curl0 = -0.1f;
                snapped.Curl2 = 1f;
                snapped.Spread0 = -0.9f;
                snapped.Spread2 = 0f;
                snapped.Rotation = 0.025f;
                return HandPose.Lerp(in pose, in snapped, Smooth((p - 0.65f) / 0.1f));

            case HandGesture.Press:
                SetCurls(ref pose, 0.3f, 0f, 0f, 0f, 0f);
                SetSpreads(ref pose, -0.7f, -0.13f, 0f, -0.11f, -0.27f);
                pose.Rotation = MathHelper.PiOver2;
                pose.PalmSquash = 0.3f;
                pose.Offset = new Vector2(0f, 6f * pulse);
                return pose;

            case HandGesture.Spread:
                SetCurls(ref pose, -0.05f, -0.05f, -0.05f, -0.05f, -0.05f);
                SetSpreads(ref pose, 0.45f, 0.35f, 0f, 0.35f, 0.35f);
                float flex = p <= 0.3f ? Smooth(p / 0.3f) : Smooth((1f - p) / 0.7f);
                pose.Scale = 1.08f + 0.04f * flex;
                return pose;

            case HandGesture.Hurt:
                SetCurls(ref pose, 0.2f, -0.25f, -0.25f, -0.25f, -0.25f);
                SetSpreads(ref pose, 0.2f, 0.16f, 0f, 0.16f, 0.2f);
                pose.Rotation = -0.35f;
                pose.Offset = new Vector2(0f, -4f);
                return HandPose.Lerp(in pose, in open, Smooth((p - 0.5f) * 2f));

            case HandGesture.Death:
                SetCurls(ref pose, 0.65f, 0.74f, 0.62f, 0.78f, 0.7f);
                SetSpreads(ref pose, -0.15f, 0.06f, 0f, 0.09f, 0.15f);
                pose.Rotation = 1.9f;
                pose.Offset = new Vector2(0f, 24f);
                pose.Scale = 0.85f;
                pose.PalmSquash = 0.2f;
                return HandPose.Lerp(in open, in pose, Smooth(p));

            default:
                return open;
        }
    }

    // A small value-type emitter keeps all geometry in local space until the
    // final vertex transform. There are no per-call arrays or temporary lists.
    private readonly struct Emitter
    {
        private readonly List<Vector2> vertices;
        private readonly Vector2 translation;
        private readonly float size, mirror, cosine, sine;

        public Emitter(in HandPose pose, Vector2 origin, float scale, int facing,
                       List<Vector2> vertices)
        {
            this.vertices = vertices;
            translation = origin + pose.Offset * scale;
            size = pose.Scale * scale;
            mirror = facing < 0 ? -1f : 1f;
            cosine = MathF.Cos(pose.Rotation);
            sine = MathF.Sin(pose.Rotation);
        }

        private Vector2 World(Vector2 v)
        {
            float x = v.X * mirror * size;
            float y = v.Y * size;
            return translation + new Vector2(x * cosine - y * sine, x * sine + y * cosine);
        }

        public void Triangle(Vector2 a, Vector2 b, Vector2 c)
        {
            vertices.Add(World(a));
            vertices.Add(World(b));
            vertices.Add(World(c));
        }
    }

    public static void BuildTriangles(in HandPose pose, Vector2 origin, float scale,
                                      int facing, List<Vector2> tris)
    {
        ArgumentNullException.ThrowIfNull(tris);
        // A zero world scale necessarily collapses any mesh; reject it rather
        // than emitting degenerate triangles or silently changing topology.
        if (!float.IsFinite(scale) || !float.IsFinite(pose.Scale) ||
            scale == 0f || pose.Scale == 0f)
            throw new ArgumentOutOfRangeException(nameof(scale), "Hand scale must be finite and nonzero.");

        Emitter emit = new Emitter(in pose, origin, scale, facing, tris);
        float squash = MathHelper.Clamp(pose.PalmSquash, 0f, 1f);
        float palmX = 1f + 0.1f * squash;
        float palmY = 1f - 0.25f * squash;

        // 205 triangles (615 vertices) in exactly the same order for all poses.
        // Pieces intentionally overlap at their seams to form a solid union;
        // each individual triangle and fan is simple and has positive area.
        EmitQuad(in emit, new Vector2(0f, 15f * palmY), new Vector2(0f, 31f),
                 21f * palmX, 18f);
        EmitDisc(in emit, new Vector2(0f, 31f), 9f);
        for (int i = 0; i < Palm.Length; i++)
        {
            Vector2 a = Palm[i];
            Vector2 b = Palm[(i + 1) % Palm.Length];
            emit.Triangle(Vector2.Zero, new Vector2(a.X * palmX, a.Y * palmY),
                          new Vector2(b.X * palmX, b.Y * palmY));
        }

        // Fingers first, thumb last: the thumb lies across the curled fingers.
        for (int order = 0; order < 5; order++)
        {
            int index = (order + 1) % 5;
            Digit digit = Digits[index];
            float curl = MathHelper.Clamp(GetCurl(in pose, index), -0.3f, 1f);
            float positiveCurl = MathF.Max(0f, curl);
            float shortening = 1f - 0.7f * positiveCurl;
            float widening = 1f + 0.15f * positiveCurl;
            float angle = digit.Angle + digit.Outward * GetSpread(in pose, index);
            if (index == 0)
                angle += ThumbBaseFold * curl;
            float inward = -digit.Outward;
            // The middle finger curls toward the thumb, across the palm centre.
            if (index == 2)
                inward = -1f;
            Vector2 joint = new Vector2(digit.Root.X * palmX, digit.Root.Y * palmY);
            float width = digit.Width * widening;
            EmitDisc(in emit, joint, width * 0.5f);
            for (int segment = 0; segment < digit.Segments; segment++)
            {
                angle += inward * JointBend * curl;
                float length = segment == 0 ? digit.L0 : segment == 1 ? digit.L1 : digit.L2;
                length = MathF.Max(0.5f, length * shortening);
                Vector2 next = joint + new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * length;
                float nextWidth = MathHelper.Lerp(digit.Width, 5f,
                    (segment + 1f) / digit.Segments) * widening;
                EmitQuad(in emit, joint, next, width, nextWidth);
                EmitDisc(in emit, next, nextWidth * 0.5f);
                joint = next;
                width = nextWidth;
            }
        }
    }

    private static void EmitQuad(in Emitter emit, Vector2 start, Vector2 end,
                                 float startWidth, float endWidth)
    {
        Vector2 delta = end - start;
        float length = delta.Length();
        if (length < 0.5f)
        {
            delta = length > 0f ? delta * (0.5f / length) : new Vector2(0f, -0.5f);
            end = start + delta;
            length = 0.5f;
        }
        Vector2 normal = new Vector2(-delta.Y, delta.X) / length;
        Vector2 a = start + normal * (startWidth * 0.5f);
        Vector2 b = start - normal * (startWidth * 0.5f);
        Vector2 c = end - normal * (endWidth * 0.5f);
        Vector2 d = end + normal * (endWidth * 0.5f);
        emit.Triangle(a, b, c);
        emit.Triangle(a, c, d);
    }

    private static void EmitDisc(in Emitter emit, Vector2 centre, float radius)
    {
        Vector2 previous = centre + new Vector2(radius, 0f);
        for (int i = 1; i <= JointSides; i++)
        {
            float angle = i * (MathHelper.TwoPi / JointSides);
            Vector2 next = i == JointSides ? centre + new Vector2(radius, 0f)
                : centre + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            emit.Triangle(centre, previous, next);
            previous = next;
        }
    }

    public static void Draw(DrawContext ctx, in HandPose pose, Vector2 origin,
                            float scale, int facing, Color fill, Color rim,
                            float rimWidth, float flash, List<Vector2> scratch)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(scratch);
        scratch.Clear();
        BuildTriangles(in pose, origin, scale, facing, scratch);
        float edge = rimWidth * scale;
        for (int pass = 0; pass < 4; pass++)
        {
            Vector2 offset = new Vector2((pass & 1) == 0 ? -edge : edge,
                                        (pass & 2) == 0 ? -edge : edge);
            for (int i = 0; i < scratch.Count; i += 3)
                ctx.FillTriangle(scratch[i] + offset, scratch[i + 1] + offset,
                                 scratch[i + 2] + offset, rim, SpanStep);
        }
        Color body = Color.Lerp(fill, Color.White, MathHelper.Clamp(flash, 0f, 1f));
        for (int i = 0; i < scratch.Count; i += 3)
            ctx.FillTriangle(scratch[i], scratch[i + 1], scratch[i + 2], body, SpanStep);
    }

    private static float Smooth(float t)
    {
        t = MathHelper.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float GetCurl(in HandPose p, int i) => i switch
    {
        0 => p.Curl0, 1 => p.Curl1, 2 => p.Curl2, 3 => p.Curl3, _ => p.Curl4
    };

    private static float GetSpread(in HandPose p, int i) => i switch
    {
        0 => p.Spread0, 1 => p.Spread1, 2 => p.Spread2, 3 => p.Spread3, _ => p.Spread4
    };

    private static void SetCurls(ref HandPose p, float thumb, float index,
                                 float middle, float ring, float little)
    {
        p.Curl0 = thumb; p.Curl1 = index; p.Curl2 = middle;
        p.Curl3 = ring; p.Curl4 = little;
    }

    private static void SetSpreads(ref HandPose p, float thumb, float index,
                                   float middle, float ring, float little)
    {
        p.Spread0 = thumb; p.Spread1 = index; p.Spread2 = middle;
        p.Spread3 = ring; p.Spread4 = little;
    }
}
