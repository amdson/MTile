using System;
using Microsoft.Xna.Framework;

namespace MTile;

public enum WardenPose : byte
{
    Idle, Walk, Hop, SmashWindup, SmashImpact, SmashRecover
}

public struct WardenArtState
{
    public WardenPose Pose;
    public float Progress;
    public WardenPose PrevPose;
    public float PrevProgress;
    public float Blend;
    public int Facing;
    public float Open;
    public float Time;
    public float Flash;
}

public static class WardenArt
{
    public const int MaxTriangles = 260;

    private static readonly Color Light = new Color(178, 190, 210);
    private static readonly Color Mid = new Color(125, 135, 155);
    private static readonly Color Dark = new Color(82, 90, 110);
    private static readonly Color Shadow = new Color(52, 58, 74);
    private static readonly Color Outline = new Color(22, 25, 34);
    private static readonly Color Slit = new Color(14, 16, 22);
    private static readonly Color Cold = new Color(200, 225, 255);
    private static readonly Color Iron = new Color(70, 72, 82);
    private static readonly Color IronLight = new Color(110, 112, 124);
    private static readonly Color Face = new Color(196, 200, 210);
    private static readonly Color Haft = new Color(96, 70, 48);
    private static readonly Color Core = new Color(255, 210, 120);
    private static readonly Color Seam = new Color(255, 90, 60);
    private static readonly Color Deep = new Color(170, 40, 30);
    private static readonly Color Ember = new Color(255, 150, 60);
    private static readonly Color Charged = new Color(255, 230, 170);
    private static readonly Color Stone = new Color(150, 140, 130);
    private static readonly Color Spark = new Color(255, 120, 40);
    private static readonly Color White = new Color(255, 255, 255);
    private static readonly Color RimFlash = new Color(195, 200, 210);
    private const float Tau = 6.28318530718f;

    // Eighteen local keypoints. Weapon angle is unwrapped along its shortest arc.
    private struct Rig
    {
        public Vector2 Pelvis, Chest, Helm;
        public Vector2 BackShoulder, FrontShoulder, BackElbow, FrontElbow;
        public Vector2 BackHand, FrontHand, BackHip, FrontHip;
        public Vector2 BackKnee, FrontKnee, BackAnkle, FrontAnkle, BackToe, FrontToe;
        public Vector2 Grip;
        public float Angle, Lean;
    }

    public static int Build(in WardenArtState s, Vector2 center, float halfHeight,
                            Span<Vector2> verts, Span<Color> triColors)
    {
        float p = Unit(s.Progress), pp = Unit(s.PrevProgress), blend = Unit(s.Blend);
        WardenPose pose = Valid(s.Pose), previous = Valid(s.PrevPose);
        Rig r = Lerp(RigFor(previous, pp), RigFor(pose, p), blend);
        // Reattach the two grips after angle interpolation, preserving a rigid haft.
        Hands(ref r);
        float open = Unit(s.Open);
        double time = float.IsFinite(s.Time) ? s.Time : 0.0;
        float flicker = 0.88f + 0.12f * (float)Math.Sin(time * 23.0);
        Color glow = Color.Lerp(Shadow, Color.Lerp(Deep, Seam, flicker), open);
        Color core = Color.Lerp(Mid, Core, open * flicker);
        var ink = new Ink(center, halfHeight, s.Facing < 0 ? -1 : 1,
                          Unit(s.Flash), verts, triColors);
        int n = 0;

        // Rear limbs, body silhouette, then molten backing beneath separated plates.
        Leg(ref ink, r.BackHip, r.BackKnee, r.BackAnkle, r.BackToe, true, ref n);
        Arm(ref ink, r.BackShoulder, r.BackElbow, r.BackHand, true, ref n);
        Vector2 chest = r.Chest, waist = r.Pelvis;
        Vector2 side = new Vector2((float)Math.Cos(r.Lean), (float)Math.Sin(r.Lean));
        Vector2 down = new Vector2(-side.Y, side.X);
        ink.Quad(chest - side * 0.40f - down * 0.15f,
                 chest + side * 0.40f - down * 0.15f,
                 waist + side * 0.32f + down * 0.12f,
                 waist - side * 0.32f + down * 0.12f, Outline, ref n);
        ink.Quad(chest - side * 0.34f - down * 0.09f,
                 chest + side * 0.34f - down * 0.09f,
                 waist + side * 0.27f, waist - side * 0.27f, glow, ref n);
        float gap = 0.043f * open;
        Plate(ref ink, chest - side * (0.17f + gap), side, down,
              0.17f, 0.24f, false, ref n);
        Plate(ref ink, chest + side * (0.17f + gap), side, down,
              0.17f, 0.24f, true, ref n);
        Plate(ref ink, chest - down * (0.22f + gap), side, down,
              0.24f, 0.085f, false, ref n);
        Plate(ref ink, waist - side * (0.145f + gap) + down * gap, side, down,
              0.145f, 0.13f, false, ref n);
        Plate(ref ink, waist + side * (0.145f + gap) + down * gap, side, down,
              0.145f, 0.13f, true, ref n);
        Plate(ref ink, r.BackShoulder - side * gap, side, down,
              0.17f, 0.13f, true, ref n);
        Arm(ref ink, r.FrontShoulder, r.FrontElbow, r.FrontHand, false, ref n);
        Plate(ref ink, r.FrontShoulder + side * gap, side, down,
              0.18f, 0.14f, false, ref n);
        Leg(ref ink, r.FrontHip, r.FrontKnee, r.FrontAnkle, r.FrontToe, false, ref n);

        // Flat-topped great helm with a single horizontal visor.
        Vector2 h = r.Helm;
        ink.Box(h, side, down, 0.255f + gap, 0.27f, Outline, ref n);
        ink.Box(h, side, down, 0.225f + gap, 0.245f, glow, ref n);
        Plate(ref ink, h - side * (0.112f + gap), side, down,
              0.112f, 0.24f, false, ref n);
        Plate(ref ink, h + side * (0.112f + gap), side, down,
              0.112f, 0.24f, true, ref n);
        ink.Box(h - down * 0.035f, side, down, 0.228f + gap, 0.036f,
                Color.Lerp(Slit, Seam, open), ref n);
        ink.Box(h - side * 0.10f - down * 0.045f, side, down, 0.063f, 0.012f,
                Color.Lerp(Color.Lerp(Mid, Cold, 0.45f + 0.1f * (float)Math.Sin(time * 2)),
                           Core, open), ref n);

        float charge = (previous == WardenPose.SmashWindup ? pp * (1 - blend) : 0)
                     + (pose == WardenPose.SmashWindup ? p * blend : 0);
        Hammer(ref ink, r, charge, ref n);
        Plate(ref ink, r.BackHand, new Vector2(1, 0), new Vector2(0, 1),
              0.10f, 0.085f, true, ref n);
        Plate(ref ink, r.FrontHand, new Vector2(1, 0), new Vector2(0, 1),
              0.11f, 0.09f, false, ref n);

        // Each source pose owns its effects; blending never switches them abruptly.
        Effects(ref ink, previous, pp, 1 - blend, ref n);
        Effects(ref ink, pose, p, blend, ref n);
        if (open > 0)
        {
            Crack(ref ink, chest - side * 0.26f - down * 0.14f, side, down, open, core, ref n);
            Crack(ref ink, chest + side * 0.08f + down * 0.02f, side, down, open, core, ref n);
            Crack(ref ink, h - side * 0.18f - down * 0.19f, side, down, open * 0.7f, core, ref n);
        }
        return n;
    }

    private static Rig Base()
    {
        Rig r = new Rig
        {
            Pelvis = new Vector2(0, 0.30f), Chest = new Vector2(0, -0.23f),
            Helm = new Vector2(0, -0.74f),
            BackShoulder = new Vector2(-0.36f, -0.38f),
            FrontShoulder = new Vector2(0.36f, -0.38f),
            BackElbow = new Vector2(-0.37f, 0.02f), FrontElbow = new Vector2(0.40f, 0.02f),
            BackHip = new Vector2(-0.15f, 0.30f), FrontHip = new Vector2(0.15f, 0.30f),
            BackKnee = new Vector2(-0.18f, 0.61f), FrontKnee = new Vector2(0.19f, 0.61f),
            BackAnkle = new Vector2(-0.19f, 0.89f), FrontAnkle = new Vector2(0.20f, 0.89f),
            BackToe = new Vector2(-0.10f, 0.94f), FrontToe = new Vector2(0.29f, 0.94f),
            Grip = new Vector2(-0.25f, -0.20f), Angle = 0.65f
        };
        Hands(ref r);
        return r;
    }

    private static Rig Coiled()
    {
        Rig r = Base();
        r.Chest = new Vector2(-0.14f, -0.29f);
        r.Helm = new Vector2(-0.22f, -0.80f);
        r.Lean = -0.15f;
        r.BackShoulder += new Vector2(-0.14f, -0.06f);
        r.FrontShoulder += new Vector2(-0.14f, -0.06f);
        r.BackElbow = new Vector2(-0.49f, -0.70f);
        r.FrontElbow = new Vector2(0.27f, -0.88f);
        r.Grip = new Vector2(-0.024f, -0.782f);
        r.Angle = -1.95f;
        Hands(ref r);
        return r;
    }

    private static Rig Struck()
    {
        Rig r = Base();
        r.Pelvis = new Vector2(-0.10f, 0.42f);
        r.Chest = new Vector2(0.30f, 0.04f);
        r.Helm = new Vector2(0.62f, -0.30f);
        r.Lean = 0.65f;
        r.BackShoulder = new Vector2(0.02f, -0.16f);
        r.FrontShoulder = new Vector2(0.48f, 0.02f);
        r.BackElbow = new Vector2(0.34f, 0.12f);
        r.FrontElbow = new Vector2(0.70f, 0.20f);
        r.BackHip = new Vector2(-0.25f, 0.42f);
        r.FrontHip = new Vector2(0.05f, 0.42f);
        r.BackKnee = new Vector2(-0.40f, 0.66f);
        r.FrontKnee = new Vector2(0.40f, 0.65f);
        r.BackAnkle.X = -0.36f; r.BackToe.X = -0.27f;
        r.FrontAnkle.X = 0.32f; r.FrontToe.X = 0.41f;
        r.Grip = new Vector2(0.93f, -0.09f);
        r.Angle = 0.6435011f; // Head centre (1.85, .60), lower corner at ground y=1.
        Hands(ref r);
        return r;
    }

    private static Rig RigFor(WardenPose pose, float progress)
    {
        float p = Unit(progress);
        Rig r = Base();
        switch (Valid(pose))
        {
            case WardenPose.Idle:
                // A closed periodic breath; feet stay planted.
                float breath = (float)Math.Sin(Tau * p) * 0.012f;
                r.Chest.X += breath; r.Helm.X += breath;
                r.Grip.Y += breath;
                break;
            case WardenPose.Walk:
                // Two stiff steps, with planted soles and a small double-frequency bob.
                float step = (float)Math.Sin(Tau * p);
                float bob = 0.025f * (1 - (float)Math.Cos(Tau * 2 * p));
                r.Pelvis.Y += bob; r.Chest.Y += bob; r.Helm.Y += bob;
                r.BackHip.Y += bob; r.FrontHip.Y += bob;
                r.BackKnee.X -= step * 0.22f; r.FrontKnee.X += step * 0.22f;
                Vector2 back = new Vector2(-step * 0.28f, -Math.Max(0, -step) * 0.10f);
                Vector2 front = new Vector2(step * 0.28f, -Math.Max(0, step) * 0.10f);
                r.BackAnkle += back; r.BackToe += back;
                r.FrontAnkle += front; r.FrontToe += front;
                r.Grip = new Vector2(0.22f, -0.42f + bob);
                r.Angle = -2.65f + step * 0.025f;
                r.BackElbow = new Vector2(-0.24f, -0.05f + bob);
                r.FrontElbow = new Vector2(0.49f, -0.10f + bob);
                break;
            case WardenPose.Hop:
                // Legs fold at the apex and extend while descending, always off the ground.
                float tuck = (float)Math.Sin(Math.PI * p);
                r.BackKnee += new Vector2(-0.16f * tuck, -0.12f - 0.16f * tuck);
                r.FrontKnee += new Vector2(0.22f * tuck, -0.12f - 0.18f * tuck);
                Vector2 lift = new Vector2(0.08f * tuck, -0.14f - 0.34f * tuck);
                r.BackAnkle += lift; r.BackToe += lift;
                r.FrontAnkle += lift; r.FrontToe += lift;
                r.Grip = new Vector2(0.10f, -0.55f - 0.12f * tuck);
                r.Angle = -1.25f;
                r.BackElbow.Y = -0.40f; r.FrontElbow.Y = -0.48f;
                break;
            case WardenPose.SmashWindup:
                // Slow overhead haul into a backward arch.
                r = Lerp(r, Coiled(), Ease(p));
                break;
            case WardenPose.SmashImpact:
                // Sweep over the crown; contact by 40%, then hold the embedded head.
                r = Lerp(Coiled(), Struck(), Ease(Unit(p / 0.4f)));
                break;
            case WardenPose.SmashRecover:
                // First half strains in place; second half eases all the way to idle.
                r = Lerp(Struck(), r, Ease(Unit((p - 0.5f) * 2)));
                float strain = p < 0.5f ? 0.014f * (float)Math.Sin(p * Tau * 2) : 0;
                r.Chest.Y -= strain; r.Helm.Y -= strain;
                break;
        }
        Hands(ref r);
        return r;
    }

    private static void Hands(ref Rig r)
    {
        Vector2 d = Direction(r.Angle);
        r.BackHand = r.Grip - d * 0.15f;
        r.FrontHand = r.Grip + d * 0.16f;
    }

    private static Rig Lerp(in Rig a, in Rig b, float t)
    {
        return new Rig
        {
            Pelvis = Vector2.Lerp(a.Pelvis, b.Pelvis, t), Chest = Vector2.Lerp(a.Chest, b.Chest, t),
            Helm = Vector2.Lerp(a.Helm, b.Helm, t),
            BackShoulder = Vector2.Lerp(a.BackShoulder, b.BackShoulder, t),
            FrontShoulder = Vector2.Lerp(a.FrontShoulder, b.FrontShoulder, t),
            BackElbow = Vector2.Lerp(a.BackElbow, b.BackElbow, t),
            FrontElbow = Vector2.Lerp(a.FrontElbow, b.FrontElbow, t),
            BackHand = Vector2.Lerp(a.BackHand, b.BackHand, t),
            FrontHand = Vector2.Lerp(a.FrontHand, b.FrontHand, t),
            BackHip = Vector2.Lerp(a.BackHip, b.BackHip, t),
            FrontHip = Vector2.Lerp(a.FrontHip, b.FrontHip, t),
            BackKnee = Vector2.Lerp(a.BackKnee, b.BackKnee, t),
            FrontKnee = Vector2.Lerp(a.FrontKnee, b.FrontKnee, t),
            BackAnkle = Vector2.Lerp(a.BackAnkle, b.BackAnkle, t),
            FrontAnkle = Vector2.Lerp(a.FrontAnkle, b.FrontAnkle, t),
            BackToe = Vector2.Lerp(a.BackToe, b.BackToe, t),
            FrontToe = Vector2.Lerp(a.FrontToe, b.FrontToe, t),
            Grip = Vector2.Lerp(a.Grip, b.Grip, t),
            Angle = a.Angle + MathHelper.WrapAngle(b.Angle - a.Angle) * t,
            Lean = a.Lean + MathHelper.WrapAngle(b.Lean - a.Lean) * t
        };
    }

    private static void Arm(ref Ink ink, Vector2 shoulder, Vector2 elbow, Vector2 hand,
                            bool rear, ref int n)
    {
        Limb(ref ink, shoulder, elbow, 0.18f, rear, ref n);
        Limb(ref ink, elbow, hand, 0.17f, rear, ref n);
    }

    private static void Leg(ref Ink ink, Vector2 hip, Vector2 knee, Vector2 ankle,
                            Vector2 toe, bool rear, ref int n)
    {
        Limb(ref ink, hip, knee, 0.20f, rear, ref n);
        Limb(ref ink, knee, ankle, 0.18f, rear, ref n);
        Plate(ref ink, knee, new Vector2(1, 0), new Vector2(0, 1), 0.115f, 0.09f, rear, ref n);
        // Square sabaton: its bottom is exactly y=1 in planted rigs.
        ink.Box(toe, new Vector2(1, 0), new Vector2(0, 1), 0.17f, 0.06f, Outline, ref n);
        ink.Quad(toe + new Vector2(-0.145f, -0.04f), toe + new Vector2(0.145f, -0.04f),
                 toe + new Vector2(0.145f, 0.04f), toe + new Vector2(-0.145f, 0.04f),
                 rear ? Dark : Mid, ref n);
        ink.Tri(toe + new Vector2(-0.145f, -0.04f), toe + new Vector2(0.10f, -0.04f),
                toe + new Vector2(-0.10f, 0.01f), Light, ref n);
    }

    private static void Limb(ref Ink ink, Vector2 a, Vector2 b, float width, bool rear, ref int n)
    {
        Vector2 d = b - a;
        float length = d.Length();
        Vector2 v = length > 0.0001f ? new Vector2(-d.Y, d.X) / length : new Vector2(1, 0);
        ink.Quad(a - v * (width * 0.5f + 0.023f), a + v * (width * 0.5f + 0.023f),
                 b + v * (width * 0.5f + 0.023f), b - v * (width * 0.5f + 0.023f), Outline, ref n);
        ink.Quad(a - v * width * 0.5f, a + v * width * 0.5f,
                 b + v * width * 0.5f, b - v * width * 0.5f, rear ? Shadow : Mid, ref n);
        ink.Tri(a - v * width * 0.5f, a, b - v * width * 0.5f, rear ? Dark : Light, ref n);
    }

    private static void Plate(ref Ink ink, Vector2 c, Vector2 x, Vector2 y,
                              float w, float h, bool dark, ref int n)
    {
        Vector2 a = c - x * w - y * h, b = c + x * w - y * h;
        Vector2 d = c - x * w * 0.82f + y * h, e = c + x * w * 0.82f + y * h;
        Vector2 hub = c - x * w * 0.25f - y * h * 0.18f;
        ink.Tri(a, b, hub, Light, ref n);
        ink.Tri(b, e, hub, dark ? Shadow : Dark, ref n);
        ink.Tri(e, d, hub, dark ? Dark : Mid, ref n);
        ink.Tri(d, a, hub, ink.Facing > 0 ? Mid : Light, ref n);
    }

    private static void Hammer(ref Ink ink, in Rig r, float charge, ref int n)
    {
        Vector2 d = Direction(r.Angle), v = new Vector2(-d.Y, d.X);
        Vector2 head = r.Grip + d * 1.15f;
        Vector2 butt = r.Grip - d * 0.25f;
        ink.Quad(butt - v * 0.055f, head - v * 0.055f, head + v * 0.055f,
                 butt + v * 0.055f, Outline, ref n);
        ink.Quad(butt - v * 0.032f, head - v * 0.032f, head + v * 0.032f,
                 butt + v * 0.032f, Haft, ref n);
        ink.Box(head, v, d, 0.35f, 0.20f, Outline, ref n);
        ink.Box(head, v, d, 0.32f, 0.175f, Iron, ref n);
        ink.Tri(head - v * 0.32f - d * 0.175f, head + v * 0.32f - d * 0.175f,
                head - v * 0.18f + d * 0.06f, IronLight, ref n);
        ink.Quad(head + v * 0.23f - d * 0.175f, head + v * 0.32f - d * 0.175f,
                 head + v * 0.32f + d * 0.175f, head + v * 0.23f + d * 0.175f, Face, ref n);
        if (charge > 0)
        {
            // Clip the inset rectangle against a horizontal rising molten surface.
            Span<Vector2> polygon = stackalloc Vector2[4]
            {
                head - v * 0.225f - d * 0.15f, head + v * 0.225f - d * 0.15f,
                head + v * 0.225f + d * 0.15f, head - v * 0.225f + d * 0.15f
            };
            Span<Vector2> clipped = stackalloc Vector2[6];
            float extent = Math.Abs(v.Y) * 0.225f + Math.Abs(d.Y) * 0.15f;
            float level = head.Y + extent * (1 - 2 * charge);
            int count = 0;
            Vector2 a = polygon[3];
            for (int i = 0; i < 4; i++)
            {
                Vector2 b = polygon[i];
                if ((a.Y >= level) != (b.Y >= level))
                    clipped[count++] = Vector2.Lerp(a, b, (level - a.Y) / (b.Y - a.Y));
                if (b.Y >= level) clipped[count++] = b;
                a = b;
            }
            Color color = Color.Lerp(Ember, Charged, charge);
            for (int i = 1; i + 1 < count; i++) ink.Tri(clipped[0], clipped[i], clipped[i + 1], color, ref n);
        }
    }

    private static void Effects(ref Ink ink, WardenPose pose, float p, float weight, ref int n)
    {
        if (pose != WardenPose.SmashImpact || weight <= 0) return;
        // Eight two-facet shards peak at contact and settle to zero by recovery.
        float burst = p < 0.4f ? Ease(Unit((p - 0.25f) / 0.15f)) : 1 - Ease((p - 0.4f) / 0.6f);
        burst *= weight;
        if (burst > 0)
        {
            Vector2 origin = new Vector2(1.85f, 0.98f);
            for (int i = 0; i < 8; i++)
            {
                Vector2 d = Direction(-2.85f + i * 0.36f);
                Vector2 v = new Vector2(-d.Y, d.X);
                float length = (0.38f + (i % 3) * 0.15f) * burst;
                Vector2 root = origin + d * (0.09f * burst);
                Vector2 tip = origin + d * length;
                ink.Tri(root - v * (0.047f * burst), tip, root,
                        Color.Lerp(Shadow, (i & 1) == 0 ? Stone : Spark, weight), ref n);
                ink.Tri(root, tip, root + v * (0.047f * burst),
                        Color.Lerp(Shadow, (i & 1) == 0 ? Dark : Core, weight), ref n);
            }
        }
        float sweep = Unit(p / 0.4f);
        float trail = (float)Math.Sin(Math.PI * Unit(p / 0.65f)) * weight;
        if (trail <= 0.0001f) return;
        Vector2 last = Vector2.Zero, lastInner = Vector2.Zero;
        for (int i = 0; i <= 6; i++)
        {
            float t = Math.Max(0, sweep - (1 - i / 6f) * 0.36f);
            Rig r = Lerp(Coiled(), Struck(), Ease(t));
            Vector2 d = Direction(r.Angle);
            Vector2 outer = r.Grip + d * (1.15f + 0.08f * trail * i / 6f);
            Vector2 inner = r.Grip + d * (1.15f - 0.08f * trail * i / 6f);
            if (i > 0) ink.Quad(last, outer, inner, lastInner,
                                Color.Lerp(Iron, Charged, trail), ref n);
            last = outer; lastInner = inner;
        }
    }

    private static void Crack(ref Ink ink, Vector2 start, Vector2 x, Vector2 y,
                              float strength, Color color, ref int n)
    {
        Vector2 a = start, b = a + x * 0.10f + y * 0.06f;
        Vector2 c = b - x * 0.035f + y * 0.07f, d = c + x * 0.12f + y * 0.065f;
        Vector2 width = x * (0.015f * strength);
        ink.Tri(a, b - width, b + width, color, ref n);
        ink.Quad(b - width, c - width, c + width, b + width, color, ref n);
        ink.Tri(c - width, d, c + width, color, ref n);
    }

    private static float Unit(float x) => float.IsNaN(x) ? 0 : MathHelper.Clamp(x, 0, 1);
    private static float Ease(float x) => x * x * (3 - 2 * x);
    private static WardenPose Valid(WardenPose p) => (byte)p <= (byte)WardenPose.SmashRecover ? p : WardenPose.Idle;
    private static Vector2 Direction(float angle) => new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));

    // Stack-only drawing context. At most 217 triangles including two effect sets;
    // the hard guard also protects the caller if geometry is extended later.
    private ref struct Ink
    {
        private readonly Vector2 center;
        private readonly float height, flash;
        public readonly int Facing;
        private Span<Vector2> vertices;
        private Span<Color> colors;

        public Ink(Vector2 center, float height, int facing, float flash,
                   Span<Vector2> vertices, Span<Color> colors)
        {
            this.center = center; this.height = height; Facing = facing; this.flash = flash;
            this.vertices = vertices; this.colors = colors;
        }

        private Vector2 World(Vector2 p)
        {
            // Safety envelope includes blended weapon rotations and effect tips.
            p.X = MathHelper.Clamp(p.X, -2.6f, 2.6f);
            p.Y = MathHelper.Clamp(p.Y, -2.6f, 2.6f);
            return center + new Vector2(p.X * Facing, p.Y) * height;
        }

        public void Tri(Vector2 a, Vector2 b, Vector2 c, Color color, ref int count)
        {
            if (count >= MaxTriangles) return;
            a = World(a); b = World(b); c = World(c);
            double area = ((double)b.X - a.X) * ((double)c.Y - a.Y)
                        - ((double)b.Y - a.Y) * ((double)c.X - a.X);
            if (!double.IsFinite(area) || Math.Abs(area) < 0.00001) return;
            int index = count * 3;
            vertices[index] = a; vertices[index + 1] = b; vertices[index + 2] = c;
            colors[count++] = Color.Lerp(color, color == Outline ? RimFlash : White, flash);
        }

        public void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color, ref int count)
        {
            Tri(a, b, c, color, ref count); Tri(a, c, d, color, ref count);
        }

        public void Box(Vector2 c, Vector2 x, Vector2 y, float w, float h, Color color, ref int count)
        {
            Quad(c - x * w - y * h, c + x * w - y * h,
                 c + x * w + y * h, c - x * w + y * h, color, ref count);
        }
    }
}
