using System;
using Microsoft.Xna.Framework;

namespace MTile;

public enum ZeusArtPose { Idle, BoltCharge, BoltFire, StrikeTell, StrikeFlick, SweepCharge, SweepRake, ColumnCharge, ColumnFire }

public struct ZeusArtState
{
    public ZeusArtPose Pose;      // current pose
    public ZeusArtPose PrevPose;  // pose being blended from
    public float Blend;           // 0 = PrevPose, 1 = Pose
    public float Progress;        // 0..1 through the current pose's phase (windup for *Charge/StrikeTell, active window for *Fire/StrikeFlick/SweepRake)
    public float Time;            // seconds, continuous
    public int   Facing;          // +1 right, -1 left
    public Vector2 Aim;           // unit aim of the active arm (the beam direction; for SweepRake the CURRENT swept direction). Zero -> (Facing, 0)
    public float Flash;           // 0..1 hit flash
}

public static class ZeusArt
{
    public const int MaxTriangles = 224;

    private static readonly Color Rim = new Color(35, 33, 28);
    private static readonly Color StoneLight = new Color(205, 200, 175);
    private static readonly Color StoneMid = new Color(170, 165, 142);
    private static readonly Color StoneShade = new Color(140, 136, 118);
    private static readonly Color StoneDark = new Color(95, 92, 80);
    private static readonly Color BaseLight = new Color(177, 173, 151);
    private static readonly Color BaseMid = new Color(145, 141, 123);
    private static readonly Color BaseShade = new Color(113, 110, 96);
    private static readonly Color BaseDark = new Color(78, 76, 66);
    private static readonly Color EyeDim = new Color(112, 151, 187);
    private static readonly Color SparkBlue = new Color(150, 200, 255);
    private static readonly Color SparkViolet = new Color(170, 130, 255);
    private static readonly Color SparkColumn = new Color(180, 160, 255);
    private static readonly Color SparkWhite = new Color(235, 245, 255);
    private static readonly Color FlashWhite = new Color(255, 250, 240);

    private const float Tau = 6.28318530718f;

    // All angles are in the unmirrored, right-facing statue's coordinates.
    // Elbow is relative to shoulder angle; Reach is each segment's length.
    private struct ArmShape
    {
        public float Shoulder, Elbow, Reach, Open;
    }

    private struct Shape
    {
        public ArmShape Active, Other;
        public Vector2 Torso;
        public float HeadUp, EyeShift, Eye, Glow, White, Violet, Lavender;
        public float Joined, Flare, Slivers;
    }

    // Worst case: 16 plinth + 22 robe + 12 mantle + 34 head/beard/details
    // + 96 arms + 28 corona + 3 muzzle + 6 spark slivers = 217 triangles.
    // Every pose uses the same geometry; zero-area faces are simply omitted.
    public static int Build(in ZeusArtState s, Vector2 center, Span<Vector2> verts, Span<Color> triColors)
    {
        int count = 0;
        float facing = s.Facing < 0 ? -1f : 1f;
        float flash = Unit(s.Flash);
        float progress = Unit(s.Progress);
        double time = Finite(s.Time, -1000000f, 1000000f);
        center = new Vector2(Finite(center.X, -1e20f, 1e20f), Finite(center.Y, -1e20f, 1e20f));
        Vector2 aim = Aim(s.Aim, facing);
        Shape from = Pose(s.PrevPose, progress, time, aim);
        Shape to = Pose(s.Pose, progress, time, aim);
        Shape shape = Mix(in from, in to, Smooth(Unit(s.Blend)));

        Color rim = Tint(Rim, flash);
        Span<Color> stone = stackalloc Color[4]
        {
            Tint(StoneDark, flash), Tint(StoneShade, flash),
            Tint(StoneMid, flash), Tint(StoneLight, flash)
        };
        Span<Color> plinth = stackalloc Color[4]
        {
            Tint(BaseDark, flash), Tint(BaseShade, flash),
            Tint(BaseMid, flash), Tint(BaseLight, flash)
        };

        Vector2 body = shape.Torso;
        Vector2 head = body + new Vector2(0f, -13f - shape.HeadUp);
        Span<Vector2> robe = stackalloc Vector2[6]
        {
            body + new Vector2(-5.5f, -8f), body + new Vector2(5.5f, -8f),
            new Vector2(8.8f, 7.4f), new Vector2(6.5f, 9f),
            new Vector2(-8.8f, 9f), new Vector2(-7.8f, 5f)
        };
        Span<Vector2> mantle = stackalloc Vector2[6]
        {
            body + new Vector2(-5f, -10f), body + new Vector2(5f, -10f),
            body + new Vector2(8f, -7f), body + new Vector2(5f, -4f),
            body + new Vector2(-3f, -3.5f), body + new Vector2(-8f, -6f)
        };
        Span<Vector2> face = stackalloc Vector2[8]
        {
            head + new Vector2(-2.7f, -4f), head + new Vector2(2f, -4f),
            head + new Vector2(4f, -2f), head + new Vector2(4.2f, 1f),
            head + new Vector2(2.4f, 3.7f), head + new Vector2(-1.8f, 4f),
            head + new Vector2(-4f, 2f), head + new Vector2(-4.2f, -1.8f)
        };
        Span<Vector2> beard = stackalloc Vector2[5]
        {
            head + new Vector2(-3.6f, 1f), head + new Vector2(3.5f, 1f),
            head + new Vector2(3f, 4.8f), head + new Vector2(0.8f, 7.3f),
            head + new Vector2(-3.2f, 4.1f)
        };

        Vector2 activeShoulder = body + new Vector2(6f, -7f);
        Vector2 otherShoulder = body + new Vector2(-6f, -7f);
        Vector2 hand = Tip(activeShoulder, in shape.Active);
        Vector2 otherHand = Tip(otherShoulder, in shape.Other);
        Vector2 glowAt = Vector2.Lerp(hand, (hand + otherHand) * 0.5f, shape.Joined);

        // The complete stone silhouette goes down before any lit facets.
        Step(center, facing, 15f, 12f, 17f, true, rim, plinth, verts, triColors, ref count);
        Step(center, facing, 11.8f, 9f, 13f, true, rim, plinth, verts, triColors, ref count);
        Fan(center, facing, robe, body, 0.9f, rim, verts, triColors, ref count);
        Fan(center, facing, mantle, body + new Vector2(0f, -7f), 0.9f, rim, verts, triColors, ref count);
        Fan(center, facing, face, head, 0.9f, rim, verts, triColors, ref count);
        Fan(center, facing, beard, head + new Vector2(0f, 3.5f), 0.8f, rim, verts, triColors, ref count);
        Arm(center, facing, otherShoulder, in shape.Other, true, rim, stone, verts, triColors, ref count);
        Arm(center, facing, activeShoulder, in shape.Active, true, rim, stone, verts, triColors, ref count);

        Step(center, facing, 15f, 12f, 17f, false, rim, plinth, verts, triColors, ref count);
        Step(center, facing, 11.8f, 9f, 13f, false, rim, plinth, verts, triColors, ref count);
        Arm(center, facing, otherShoulder, in shape.Other, false, rim, stone, verts, triColors, ref count);
        Facets(center, facing, robe, body, stone, verts, triColors, ref count);

        // Three broad carved folds taper toward the collar; the hem stays rooted.
        for (int i = 0; i < 3; ++i)
        {
            float x = -4.5f + i * 4f;
            Quad(center, facing, body + new Vector2(x * 0.6f, -4f),
                body + new Vector2((x + 2f) * 0.6f, -4f),
                new Vector2(x + 2.4f, 8f), new Vector2(x - 0.3f, 8f),
                stone[i == 1 ? 2 : facing > 0f ? 3 - i : 1 + i], verts, triColors, ref count);
        }
        Quad(center, facing, new Vector2(-8f, 7.5f), new Vector2(8f, 7.5f),
            new Vector2(6.3f, 9f), new Vector2(-8.2f, 9f), stone[1], verts, triColors, ref count);
        Quad(center, facing, body + new Vector2(-5.8f, -1.4f), body + new Vector2(5.7f, -2.2f),
            body + new Vector2(6f, 0f), body + new Vector2(-6f, 0.8f), stone[0], verts, triColors, ref count);
        Facets(center, facing, mantle, body + new Vector2(-1f, -7.5f), stone, verts, triColors, ref count);
        Facets(center, facing, face, head + new Vector2(0f, -1f), stone, verts, triColors, ref count);
        Facets(center, facing, beard, head + new Vector2(0.2f, 3f), stone, verts, triColors, ref count);

        // A deep brow, a two-pixel eye slit, and one large carved nose plane.
        Vector2 eye = head + new Vector2(0.7f + shape.EyeShift, -0.9f - shape.HeadUp * 0.3f);
        Quad(center, facing, eye + new Vector2(-2.9f, -1.8f), eye + new Vector2(2.6f, -1.8f),
            eye + new Vector2(2.3f, -0.5f), eye + new Vector2(-3f, -0.3f), stone[3], verts, triColors, ref count);
        Quad(center, facing, eye + new Vector2(-2.8f, -0.9f), eye + new Vector2(2.8f, -0.9f),
            eye + new Vector2(2.5f, 2f), eye + new Vector2(-2.8f, 1.6f), rim, verts, triColors, ref count);
        Quad(center, facing, eye + new Vector2(-2.1f, -0.4f), eye + new Vector2(2.3f, -0.4f),
            eye + new Vector2(2.1f, 1.6f), eye + new Vector2(-2.1f, 1.6f),
            Tint(Color.Lerp(EyeDim, SparkWhite, shape.Eye), flash), verts, triColors, ref count);
        Tri(center, facing, head + new Vector2(2.5f, 0.7f), head + new Vector2(4.7f, 2.4f),
            head + new Vector2(1.6f, 2.7f), stone[facing > 0f ? 1 : 3], verts, triColors, ref count);
        Tri(center, facing, head + new Vector2(-3.5f, -2.4f), head + new Vector2(-2.4f, -4f),
            head + new Vector2(1.6f, -4f), stone[3], verts, triColors, ref count);

        Arm(center, facing, activeShoulder, in shape.Active, false, rim, stone, verts, triColors, ref count);
        Energy(center, facing, glowAt, aim, in shape, flash, verts, triColors, ref count);
        return count;
    }

    private static Shape Pose(ZeusArtPose pose, float p, double time, Vector2 aim)
    {
        Shape result = default;
        Vector2 raised = new Vector2(11f, -22f);
        Vector2 active = raised;
        Vector2 other = new Vector2(-4f, 1f);
        float activeBend = 1f, otherBend = 1f;
        float activeLength = 8.2f, otherLength = 5.3f;
        float activeOpen = 0f, otherOpen = 0f;

        // Keep steep inward/downward targets clear of the robe and the plinth.
        Vector2 target = aim * 18f;
        float overhead = Smooth(Unit((-target.Y - 8f) / 8f));
        target.X = Math.Max(target.X, 12f * (1f - overhead));
        target.Y = Math.Min(target.Y, 6.5f);
        float clearHead = Smooth(Unit((8f - target.X) / 6f)) * overhead;
        target.Y = MathHelper.Lerp(target.Y, -22f, clearHead);
        target = Vector2.Lerp(target, raised, Smooth(Unit(-aim.X * 4f)));

        result.Eye = 0.12f;
        result.Glow = 2.1f;
        switch (pose)
        {
            case ZeusArtPose.BoltCharge:
                // Raised arm unfolds in the first quarter; the spare arm braces at the hip.
                float unfold = Smooth(Unit(p * 4f));
                active = Vector2.Lerp(raised, target, unfold);
                activeLength = MathHelper.Lerp(8.2f, 0f, unfold);
                other = new Vector2(-8f, 3f);
                otherLength = 6.8f;
                result.Torso = -aim * p;
                result.Glow = 2f + 7f * p;
                result.Eye = 0.25f + 0.75f * p;
                result.White = p;
                break;
            case ZeusArtPose.BoltFire:
                // Locked arm, wide braced elbow, and a short, broad muzzle wedge.
                active = target;
                activeLength = 0f;
                other = new Vector2(-9f, 4f);
                otherLength = 7.6f;
                result.Torso = -aim * (1.5f * (1f - p) * (1f - p));
                result.Glow = 9f;
                result.Eye = result.White = 1f;
                result.Flare = 1f;
                activeOpen = 0.45f;
                break;
            case ZeusArtPose.StrikeTell:
                // A visibly folded wrist/elbow and a small fingertip diamond.
                active = target - aim * (3f - p);
                activeLength = 8.5f;
                result.Glow = 2.5f + p * 0.5f;
                result.Eye = 0.45f + p * 0.2f;
                activeOpen = 0.25f;
                break;
            case ZeusArtPose.StrikeFlick:
                // Open hand snaps forward; three narrow zigzags replace the heavy flare.
                active = target + aim;
                activeLength = 0f;
                activeOpen = 1f;
                result.Glow = 3.2f;
                result.White = result.Eye = result.Slivers = 1f;
                break;
            case ZeusArtPose.SweepCharge:
                // Counterweight arm spreads high behind the statue, making a wide crown.
                active = target;
                activeLength = 0f;
                other = new Vector2(-16f, -10f - 3f * p);
                otherLength = 6.4f;
                otherOpen = 0.7f;
                activeOpen = 0.4f;
                result.Glow = 3f + 4f * p;
                result.Violet = 1f;
                result.White = 0.25f * p;
                result.Eye = 0.5f + 0.5f * p;
                result.EyeShift = aim.X * 0.7f;
                break;
            case ZeusArtPose.SweepRake:
                // Lower, backward counterweight and shifted shoulders distinguish the rake.
                active = target;
                activeLength = 0f;
                other = new Vector2(-17f + 1.5f * p, -2f - 3f * aim.Y);
                otherLength = 7.6f;
                otherBend = -1f;
                activeOpen = otherOpen = 1f;
                result.Torso = new Vector2(1.5f * aim.X, 0.3f * aim.Y);
                result.Glow = 6.5f;
                result.Violet = 1f;
                result.White = 0.65f;
                result.Eye = 1f;
                result.EyeShift = aim.X * 0.9f;
                break;
            case ZeusArtPose.ColumnCharge:
                // Two nearly vertical arms frame the upturned head and a shared lavender star.
                active = new Vector2(4f, -25f - 2f * p);
                other = new Vector2(-4f, -25f - 2f * p);
                activeLength = otherLength = 0f;
                activeOpen = otherOpen = 0.4f;
                result.HeadUp = 0.7f + 0.3f * p;
                result.Joined = result.Lavender = 1f;
                result.Glow = 3f + 5f * p;
                result.White = 0.45f * p;
                result.Eye = 0.6f + 0.4f * p;
                break;
            case ZeusArtPose.ColumnFire:
                // Hands thrust higher and closer together, making a tall narrow summit.
                active = new Vector2(2.6f, -29f + 0.4f * p);
                other = new Vector2(-2.6f, -29f + 0.4f * p);
                activeLength = otherLength = 0f;
                activeOpen = otherOpen = 1f;
                result.HeadUp = 1.2f;
                result.Joined = result.Lavender = result.White = result.Eye = 1f;
                result.Glow = 9f;
                break;
            default:
                // Classic raised fist; only the tiny spark breathes with time.
                result.Glow += 0.25f * (float)Math.Sin(time * 1.7);
                break;
        }

        // Targets are torso-relative, so recoil carries both arms as one stone mass.
        result.Active = Solve(new Vector2(6f, -7f), active, activeLength, activeBend, activeOpen, false);
        result.Other = Solve(new Vector2(-6f, -7f), other, otherLength, otherBend, otherOpen, true);
        return result;
    }

    private static ArmShape Solve(Vector2 shoulder, Vector2 hand, float length, float bend, float open, bool other)
    {
        Vector2 delta = hand - shoulder;
        float distance = MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
        float reach = Math.Max(length, distance * 0.5f);
        Vector2 normal = new Vector2(-delta.Y, delta.X) / Math.Max(distance, 0.001f);
        float height = MathF.Sqrt(Math.Max(0f, reach * reach - distance * distance * 0.25f));
        Vector2 elbow = (shoulder + hand) * 0.5f + normal * (height * bend);
        Vector2 upper = elbow - shoulder;
        Vector2 fore = hand - elbow;
        float a = MathF.Atan2(upper.Y, upper.X);
        float b = MathF.Atan2(fore.Y, fore.X);
        // The rear arm uses a continuous leftward angular chart across the overhead poses.
        if (other)
        {
            if (a < 0f) a += Tau;
            if (b < 0f) b += Tau;
        }
        return new ArmShape { Shoulder = a, Elbow = b - a, Reach = reach, Open = open };
    }

    private static Shape Mix(in Shape a, in Shape b, float t)
    {
        if (t <= 0f) return a;
        if (t >= 1f) return b;
        return new Shape
        {
            Active = MixArm(in a.Active, in b.Active, t), Other = MixArm(in a.Other, in b.Other, t),
            Torso = Vector2.Lerp(a.Torso, b.Torso, t),
            HeadUp = MathHelper.Lerp(a.HeadUp, b.HeadUp, t), EyeShift = MathHelper.Lerp(a.EyeShift, b.EyeShift, t),
            Eye = MathHelper.Lerp(a.Eye, b.Eye, t), Glow = MathHelper.Lerp(a.Glow, b.Glow, t),
            White = MathHelper.Lerp(a.White, b.White, t), Violet = MathHelper.Lerp(a.Violet, b.Violet, t),
            Lavender = MathHelper.Lerp(a.Lavender, b.Lavender, t), Joined = MathHelper.Lerp(a.Joined, b.Joined, t),
            Flare = MathHelper.Lerp(a.Flare, b.Flare, t), Slivers = MathHelper.Lerp(a.Slivers, b.Slivers, t)
        };
    }

    private static ArmShape MixArm(in ArmShape a, in ArmShape b, float t)
        => new ArmShape
        {
            Shoulder = MathHelper.Lerp(a.Shoulder, b.Shoulder, t), Elbow = MathHelper.Lerp(a.Elbow, b.Elbow, t),
            Reach = MathHelper.Lerp(a.Reach, b.Reach, t), Open = MathHelper.Lerp(a.Open, b.Open, t)
        };

    private static Vector2 Direction(float angle) => new Vector2(MathF.Cos(angle), MathF.Sin(angle));

    private static Vector2 Tip(Vector2 shoulder, in ArmShape arm)
        => shoulder + (Direction(arm.Shoulder) + Direction(arm.Shoulder + arm.Elbow)) * arm.Reach;

    private static void Arm(Vector2 center, float facing, Vector2 shoulder, in ArmShape arm, bool outline,
                            Color rim, ReadOnlySpan<Color> stone, Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Vector2 elbow = shoulder + Direction(arm.Shoulder) * arm.Reach;
        Vector2 hand = elbow + Direction(arm.Shoulder + arm.Elbow) * arm.Reach;
        Limb(center, facing, shoulder, elbow, 2.7f, 2.3f, outline, rim, stone, verts, colors, ref count);
        Limb(center, facing, elbow, hand, 2.3f, 1.9f, outline, rim, stone, verts, colors, ref count);
        Knuckle(center, facing, shoulder, 3.2f, 2.6f, 0f, outline, rim, stone, verts, colors, ref count);
        Knuckle(center, facing, elbow, 2.6f, 2.5f, arm.Shoulder, outline, rim, stone, verts, colors, ref count);
        Knuckle(center, facing, hand, 2.6f + arm.Open, 2.3f + 0.4f * arm.Open,
            arm.Shoulder + arm.Elbow, outline, rim, stone, verts, colors, ref count);
    }

    private static void Limb(Vector2 center, float facing, Vector2 a, Vector2 b, float wa, float wb, bool outline,
                             Color rim, ReadOnlySpan<Color> stone, Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Vector2 d = b - a;
        float length = MathF.Sqrt(d.X * d.X + d.Y * d.Y);
        Vector2 n = new Vector2(-d.Y, d.X) / Math.Max(length, 0.001f);
        if (outline)
        {
            Quad(center, facing, a - n * (wa + 0.85f), b - n * (wb + 0.85f),
                b + n * (wb + 0.85f), a + n * (wa + 0.85f), rim, verts, colors, ref count);
            return;
        }
        bool bright = facing * n.X + n.Y < 0f;
        Quad(center, facing, a - n * wa, b - n * wb, b, a,
            stone[bright ? 1 : 3], verts, colors, ref count);
        Quad(center, facing, a, b, b + n * wb, a + n * wa,
            stone[bright ? 3 : 1], verts, colors, ref count);
    }

    private static void Knuckle(Vector2 center, float facing, Vector2 at, float rx, float ry, float angle, bool outline,
                                Color rim, ReadOnlySpan<Color> stone, Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Span<Vector2> points = stackalloc Vector2[6];
        Vector2 x = Direction(angle), y = new Vector2(-x.Y, x.X);
        for (int i = 0; i < points.Length; ++i)
        {
            Vector2 d = Direction(i * Tau / 6f);
            points[i] = at + x * (d.X * rx) + y * (d.Y * ry);
        }
        if (outline) Fan(center, facing, points, at, 0.8f, rim, verts, colors, ref count);
        else Facets(center, facing, points, at, stone, verts, colors, ref count);
    }

    private static void Step(Vector2 center, float facing, float halfWidth, float top, float bottom, bool outline,
                             Color rim, ReadOnlySpan<Color> stone, Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        if (outline)
        {
            Quad(center, facing, new Vector2(-halfWidth - 0.8f, top - 0.7f), new Vector2(halfWidth + 0.8f, top - 0.7f),
                new Vector2(halfWidth + 0.8f, bottom), new Vector2(-halfWidth - 0.8f, bottom), rim, verts, colors, ref count);
            return;
        }
        float edge = halfWidth - 2f;
        Quad(center, facing, new Vector2(-edge, top), new Vector2(edge, top),
            new Vector2(halfWidth, top + 1.5f), new Vector2(-halfWidth, top + 1.5f), stone[3], verts, colors, ref count);
        Quad(center, facing, new Vector2(-halfWidth, top + 1.5f), new Vector2(edge, top + 1.5f),
            new Vector2(edge, bottom - 0.8f), new Vector2(-halfWidth, bottom - 0.8f), stone[2], verts, colors, ref count);
        Quad(center, facing, new Vector2(edge, top + 1.5f), new Vector2(halfWidth, top + 1.5f),
            new Vector2(halfWidth, bottom - 0.8f), new Vector2(edge, bottom - 0.8f),
            stone[facing > 0f ? 0 : 3], verts, colors, ref count);
    }

    private static void Energy(Vector2 center, float facing, Vector2 at, Vector2 aim, in Shape shape, float flash,
                               Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Color hue = Color.Lerp(Color.Lerp(SparkBlue, SparkViolet, shape.Violet), SparkColumn, shape.Lavender);
        Color outer = Tint(Color.Lerp(hue, SparkWhite, shape.White), flash);
        Color inner = Tint(Color.Lerp(hue, SparkWhite, 0.45f + 0.55f * shape.White), flash);
        Color white = Tint(SparkWhite, flash);
        Color edge = Tint(Color.Lerp(StoneDark, hue, 0.3f + 0.4f * shape.White), flash);
        Span<Vector2> star = stackalloc Vector2[8];
        Span<Vector2> inset = stackalloc Vector2[8];
        Span<Vector2> core = stackalloc Vector2[4];
        for (int i = 0; i < 8; ++i)
        {
            Vector2 d = Direction(-MathHelper.PiOver2 + i * Tau / 8f);
            float radius = shape.Glow * ((i & 1) == 0 ? 1f : 0.38f);
            star[i] = at + d * radius;
            inset[i] = at + d * radius * 0.67f;
        }
        Fan(center, facing, star, at, 0.55f, edge, verts, colors, ref count);
        Fan(center, facing, star, at, 0f, outer, verts, colors, ref count);
        Fan(center, facing, inset, at, 0f, inner, verts, colors, ref count);
        for (int i = 0; i < 4; ++i)
            core[i] = at + Direction(i * Tau / 4f) * Math.Max(1.2f, shape.Glow * 0.24f);
        Fan(center, facing, core, at, 0f, white, verts, colors, ref count);

        // Geometry shrinks continuously to zero when its pose weight vanishes.
        Vector2 side = new Vector2(-aim.Y, aim.X);
        float flare = shape.Flare;
        Vector2 muzzle = at + aim * (7f * flare);
        Quad(center, facing, at - side * (2.5f * flare), at + aim * (4f * flare) - side * flare,
            muzzle, at + side * (2.5f * flare), inner, verts, colors, ref count);
        Tri(center, facing, at - side * flare, muzzle, at + side * flare, white, verts, colors, ref count);
        for (int i = 0; i < 3; ++i)
        {
            float k = shape.Slivers;
            float spread = i - 1f;
            Vector2 root = at + side * (spread * 1.7f * k);
            Vector2 knee = at + (aim * (3.5f + i * 0.4f) + side * (spread * 3f + 0.8f)) * k;
            Vector2 tip = at + (aim * (6f + (i & 1)) + side * (spread * 4f)) * k;
            Tri(center, facing, root - side * (0.45f * k), knee, root + side * (0.65f * k), white, verts, colors, ref count);
            Tri(center, facing, knee - side * (0.7f * k), tip, knee + side * (0.4f * k), white, verts, colors, ref count);
        }
    }

    private static float Unit(float value)
        => float.IsNaN(value) ? 0f : MathHelper.Clamp(value, 0f, 1f);

    private static float Finite(float value, float min, float max)
        => float.IsNaN(value) || float.IsInfinity(value) ? 0f : MathHelper.Clamp(value, min, max);

    private static float Smooth(float t) => t * t * (3f - 2f * t);
    private static Color Tint(Color color, float flash) => Color.Lerp(color, FlashWhite, flash);

    private static Vector2 Aim(Vector2 value, float facing)
    {
        // Scale before normalizing: even very large finite inputs cannot overflow.
        float x = Finite(value.X, -1e20f, 1e20f) * facing;
        float y = Finite(value.Y, -1e20f, 1e20f);
        float largest = Math.Max(MathF.Abs(x), MathF.Abs(y));
        if (largest < 0.00001f) return new Vector2(1f, 0f);
        x /= largest;
        y /= largest;
        float length = MathF.Sqrt(x * x + y * y);
        return new Vector2(x / length, y / length);
    }

    private static Vector2 World(Vector2 center, float facing, Vector2 point)
    {
        // Project only the extreme corona/overhead tips into the 32-pixel envelope.
        // Radial projection is continuous, including during any pair of pose blends.
        float lengthSquared = point.X * point.X + point.Y * point.Y;
        if (lengthSquared > 1024f) point *= 32f / MathF.Sqrt(lengthSquared);
        return center + new Vector2(point.X * facing, point.Y);
    }

    private static Vector2 Expand(Vector2 point, Vector2 hub, float amount)
    {
        Vector2 d = point - hub;
        float length = MathF.Sqrt(d.X * d.X + d.Y * d.Y);
        return point + d * (amount / Math.Max(length, 0.001f));
    }

    private static void Fan(Vector2 center, float facing, ReadOnlySpan<Vector2> polygon, Vector2 hub, float expansion,
                            Color color, Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        for (int i = 0; i < polygon.Length; ++i)
            Tri(center, facing, hub, Expand(polygon[i], hub, expansion),
                Expand(polygon[(i + 1) % polygon.Length], hub, expansion), color, verts, colors, ref count);
    }

    private static void Facets(Vector2 center, float facing, ReadOnlySpan<Vector2> polygon, Vector2 hub,
                               ReadOnlySpan<Color> shades, Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        for (int i = 0; i < polygon.Length; ++i)
        {
            Vector2 a = polygon[i], b = polygon[(i + 1) % polygon.Length];
            Vector2 normal = (a + b) * 0.5f - hub;
            float light = (normal.X * facing + normal.Y) / Math.Max(0.001f, MathF.Abs(normal.X) + MathF.Abs(normal.Y));
            int shade = light < -0.45f ? 3 : light < 0.1f ? 2 : light < 0.6f ? 1 : 0;
            Tri(center, facing, hub, a, b, shades[shade], verts, colors, ref count);
        }
    }

    private static void Tri(Vector2 center, float facing, Vector2 a, Vector2 b, Vector2 c, Color color,
                            Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        a = World(center, facing, a);
        b = World(center, facing, b);
        c = World(center, facing, c);
        double area = ((double)b.X - a.X) * ((double)c.Y - a.Y)
                    - ((double)b.Y - a.Y) * ((double)c.X - a.X);
        if (area == 0.0 || double.IsNaN(area) || double.IsInfinity(area)) return;
        if (count >= colors.Length || count >= verts.Length / 3) return;
        int v = count * 3;
        verts[v] = a;
        verts[v + 1] = b;
        verts[v + 2] = c;
        colors[count++] = color;
    }

    private static void Quad(Vector2 center, float facing, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color,
                             Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Tri(center, facing, a, b, c, color, verts, colors, ref count);
        Tri(center, facing, a, c, d, color, verts, colors, ref count);
    }
}
