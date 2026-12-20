using System;
using Microsoft.Xna.Framework;

namespace MTile;

public enum WarlordPose : byte
{
    Idle, Walk, CleaveWindup, CleaveHit1, CleaveGap, CleaveHit2, CleaveRecover,
    RamWindup, RamCharge, RamRecover, LeapCrouch, Airborne, Slam, LeapRecover,
    CageCast, CageRelease, Exhausted
}

public struct WarlordArtState
{
    public WarlordPose Pose;
    public float Progress;
    public WarlordPose PrevPose;
    public float PrevProgress;
    public float Blend;
    public int Facing;
    public float Stride;
    public float Time;
    public float Rage;
    public float Flash;
}

public static class WarlordArt
{
    public const int MaxTriangles = 320;
    private static readonly Color Light = new Color(176, 82, 64);
    private static readonly Color Mid = new Color(140, 58, 48);
    private static readonly Color Dark = new Color(96, 38, 36);
    private static readonly Color Shadow = new Color(62, 26, 28);
    private static readonly Color Outline = new Color(30, 14, 16);
    private static readonly Color HotLight = new Color(255, 96, 52);
    private static readonly Color HotMid = new Color(220, 62, 40);
    private static readonly Color Bone = new Color(240, 225, 200);
    private static readonly Color BoneShade = new Color(190, 170, 140);
    private static readonly Color Amber = new Color(255, 200, 80);
    private static readonly Color HotEye = new Color(255, 245, 210);
    private static readonly Color Steel = new Color(214, 222, 230);
    private static readonly Color SteelMid = new Color(150, 160, 172);
    private static readonly Color Spine = new Color(84, 90, 104);
    private static readonly Color Leather = new Color(92, 64, 44);
    private static readonly Color Ember = new Color(255, 120, 40);
    private static readonly Color PaleEmber = new Color(255, 205, 155);
    private static readonly Color Blood = new Color(230, 40, 50);
    private static readonly Color Cyan = new Color(120, 220, 255);
    private static readonly Color Core = new Color(230, 250, 255);
    private static readonly Color White = new Color(255, 255, 255);
    private static readonly Color SpentLight = new Color(140, 140, 160);
    private static readonly Color SpentMid = new Color(110, 110, 130);
    private static readonly Color SpentDark = new Color(78, 76, 92);
    private static readonly Color SpentShadow = new Color(52, 48, 60);
    private static readonly Color FlashOutline = new Color(190, 180, 178);
    private const float Pi = 3.14159265358979323846f;
    private const float Tau = 2f * Pi;

    // Twenty local landmarks; feet are independent of the upper-body lean.
    // The slab's outline relative to the grip (blade pointing +X), before BladeScale.
    private static readonly Vector2[] BladeHull =
    { new(.25f, -.23f), new(1.19f, -.23f), new(1.34f, .16f), new(1.06f, .13f), new(.36f, .23f), new(.25f, .12f) };
    private static readonly Vector2 BladeTip = new(1.34f, .16f);
    // Hand-tuned after the first contact sheet: the cleaver must read as huge at 1x.
    private const float BladeScale = 1.3f;

    private struct Rig
    {
        public Vector2 Pelvis, Chest, Head, Horn;
        public Vector2 BS, BE, BF, FS, FE, FF;
        public Vector2 BH, BK, BA, BT, FH, FK, FA, FT;
        public Vector2 Grip, Crystal;
        public float BladeAngle, Lean, HeadAngle, CrystalSize, EyeCyan;
    }

    private static float Unit(float x) => float.IsNaN(x) ? 0f : MathHelper.Clamp(x, 0f, 1f);
    private static float Ease(float x) { x = Unit(x); return x * x * (3f - 2f * x); }
    private static float Mix(float a, float b, float t) => a + (b - a) * t;
    private static float Angle(float a, float b, float t)
        => a + (float)Math.Atan2(Math.Sin(b - a), Math.Cos(b - a)) * t;
    private static Vector2 V(float x, float y) => new Vector2(x, y);
    private static Vector2 Dir(float a) => V((float)Math.Cos(a), (float)Math.Sin(a));
    private static Vector2 Rotate(Vector2 p, float a)
    {
        Vector2 d = Dir(a);
        return V(p.X * d.X - p.Y * d.Y, p.X * d.Y + p.Y * d.X);
    }
    private static WarlordPose Valid(WarlordPose p)
        => (byte)p <= (byte)WarlordPose.Exhausted ? p : WarlordPose.Idle;

    private static Rig Lerp(in Rig a, in Rig b, float t)
    {
        if (t <= 0) return a;
        if (t >= 1) return b;
        return new Rig
        {
            Pelvis = Vector2.Lerp(a.Pelvis, b.Pelvis, t), Chest = Vector2.Lerp(a.Chest, b.Chest, t),
            Head = Vector2.Lerp(a.Head, b.Head, t), Horn = Vector2.Lerp(a.Horn, b.Horn, t),
            BS = Vector2.Lerp(a.BS, b.BS, t), BE = Vector2.Lerp(a.BE, b.BE, t), BF = Vector2.Lerp(a.BF, b.BF, t),
            FS = Vector2.Lerp(a.FS, b.FS, t), FE = Vector2.Lerp(a.FE, b.FE, t), FF = Vector2.Lerp(a.FF, b.FF, t),
            BH = Vector2.Lerp(a.BH, b.BH, t), BK = Vector2.Lerp(a.BK, b.BK, t), BA = Vector2.Lerp(a.BA, b.BA, t),
            BT = Vector2.Lerp(a.BT, b.BT, t), FH = Vector2.Lerp(a.FH, b.FH, t), FK = Vector2.Lerp(a.FK, b.FK, t),
            FA = Vector2.Lerp(a.FA, b.FA, t), FT = Vector2.Lerp(a.FT, b.FT, t),
            Grip = Vector2.Lerp(a.Grip, b.Grip, t), Crystal = Vector2.Lerp(a.Crystal, b.Crystal, t),
            BladeAngle = Angle(a.BladeAngle, b.BladeAngle, t), Lean = Angle(a.Lean, b.Lean, t),
            HeadAngle = Angle(a.HeadAngle, b.HeadAngle, t), CrystalSize = Mix(a.CrystalSize, b.CrystalSize, t),
            EyeCyan = Mix(a.EyeCyan, b.EyeCyan, t)
        };
    }

    private static Rig Rest()
    {
        return new Rig
        {
            Pelvis = V(0, .22f), Chest = V(0, -.49f), Head = V(.12f, -.99f), Horn = V(.12f, -1.13f),
            BS = V(-.78f, -.65f), BE = V(-.98f, -.12f), BF = V(-.82f, .24f),
            FS = V(.76f, -.64f), FE = V(1.02f, -.13f), FF = V(1.05f, .14f),
            BH = V(-.36f, .22f), BK = V(-.55f, .57f), BA = V(-.53f, .85f), BT = V(-.36f, 1f),
            FH = V(.36f, .22f), FK = V(.56f, .57f), FA = V(.54f, .85f), FT = V(.73f, 1f),
            Grip = V(1.05f, .14f), BladeAngle = .56f, Crystal = V(0, -2.05f)
        };
    }

    // Rotate only the upper body around the belt: soles remain exactly at y=1.
    private static void Upper(ref Rig r, float lean, float drop, float shift = 0f)
    {
        Vector2 pivot = r.Pelvis, offset = V(shift, drop);
        r.Chest = pivot + Rotate(r.Chest - pivot, lean) + offset;
        r.Head = pivot + Rotate(r.Head - pivot, lean) + offset;
        r.Horn = pivot + Rotate(r.Horn - pivot, lean) + offset;
        r.BS = pivot + Rotate(r.BS - pivot, lean) + offset;
        r.BE = pivot + Rotate(r.BE - pivot, lean) + offset;
        r.BF = pivot + Rotate(r.BF - pivot, lean) + offset;
        r.FS = pivot + Rotate(r.FS - pivot, lean) + offset;
        r.FE = pivot + Rotate(r.FE - pivot, lean) + offset;
        r.FF = pivot + Rotate(r.FF - pivot, lean) + offset;
        r.Grip = r.FF;
        r.Pelvis += offset;
        r.BH += offset;
        r.FH += offset;
        r.Lean = lean;
        r.HeadAngle = lean;
    }

    private static void Hold(ref Rig r, Vector2 grip, float angle, bool twoHands)
    {
        r.Grip = r.FF = grip;
        r.BladeAngle = angle;
        r.FE = Vector2.Lerp(r.FS, grip, .53f) + V(.13f, .16f);
        if (twoHands)
        {
            r.BF = grip - Dir(angle) * .18f;
            r.BE = Vector2.Lerp(r.BS, r.BF, .52f) + V(-.16f, .15f);
        }
    }

    private static Rig Coil()
    {
        Rig r = Rest(); Upper(ref r, -.15f, .08f, -.18f);
        r.FS += V(-.24f, .07f); r.FK += V(-.22f, -.03f);
        Hold(ref r, V(-.78f, .04f), -2.95f, false);
        return r;
    }
    private static Rig Sweep()
    {
        Rig r = Rest(); Upper(ref r, .15f, .04f, .12f);
        Hold(ref r, V(1.46f, -.18f), 0f, false);
        r.BF = V(-.91f, -.18f);
        return r;
    }
    private static Rig Overhead()
    {
        Rig r = Rest(); Upper(ref r, -.07f, -.05f);
        Hold(ref r, V(.34f, -1.62f), -2.35f, true);
        return r;
    }
    private static Rig Grounded(bool deep)
    {
        Rig r = Rest(); Upper(ref r, .39f, deep ? .42f : .20f, .10f);
        r.FK = V(.91f, .53f); r.BK = V(-.75f, .58f);
        r.FA = V(.92f, .85f); r.FT = V(1.11f, 1);
        r.BA = V(-.68f, .85f); r.BT = V(-.49f, 1);
        // Blade's hooked tip is (1.34,.16) from grip; this places it at (2.4,1).
        const float a = .56f;
        Hold(ref r, V(2.4f, 1) - Rotate(BladeTip * BladeScale, a), a, true);
        return r;
    }
    private static Rig Crouch()
    {
        Rig r = Rest(); Upper(ref r, .20f, .52f);
        r.BK = V(-.98f, .62f); r.FK = V(.99f, .62f);
        r.BA = V(-.76f, .85f); r.BT = V(-.57f, 1);
        r.FA = V(.77f, .85f); r.FT = V(.96f, 1);
        Hold(ref r, V(-.54f, .25f), -2.9f, false);
        r.BF = V(-1.04f, .14f); r.BE = V(-1.08f, -.05f);
        return r;
    }
    private static Rig Cast()
    {
        Rig r = Rest();
        r.BA.X -= .20f; r.BT.X -= .20f; r.FA.X += .20f; r.FT.X += .20f;
        Hold(ref r, V(.96f, -1.42f), -1.48f, false);
        r.BF = V(-.95f, -1.51f); r.BE = V(-1.14f, -1.04f);
        r.CrystalSize = .42f; r.EyeCyan = 1;
        return r;
    }

    private static void Gait(ref Rig r, float phase, float amplitude)
    {
        float wave = (float)Math.Sin(Tau * phase);
        float liftF = Math.Max(0, wave) * amplitude * .48f;
        float liftB = Math.Max(0, -wave) * amplitude * .48f;
        r.FA += V(wave * amplitude, -liftF); r.FT += V(wave * amplitude, -liftF);
        r.BA += V(-wave * amplitude, -liftB); r.BT += V(-wave * amplitude, -liftB);
        r.FK += V(wave * amplitude * .65f, -liftF * .6f);
        r.BK += V(-wave * amplitude * .65f, -liftB * .6f);
    }

    private static Rig RigFor(WarlordPose pose, float progress, in WarlordArtState s)
    {
        float p = Unit(progress), t = Ease(p);
        Rig idle = Rest(), r = idle;
        switch (Valid(pose))
        {
            case WarlordPose.Idle: // Quiet barrel-chest breath; phase endpoints coincide.
                Upper(ref r, 0, -.025f * (1f - (float)Math.Cos(Tau * p)));
                break;
            case WarlordPose.Walk: // Two heavy plants per cycle; Stride supplies the feet.
                Upper(ref r, .08f, .045f * (float)Math.Cos(2 * Tau * p));
                Gait(ref r, Unit(s.Stride), .32f);
                r.BladeAngle += .12f * (float)Math.Sin(Tau * p);
                break;
            case WarlordPose.CleaveWindup: // Weight back, blade below the rear shoulder.
                r = Lerp(idle, Coil(), t); break;
            case WarlordPose.CleaveHit1: // Fast forehand, followed by an extended follow-through.
                r = Lerp(Coil(), Sweep(), Ease(p / .72f)); break;
            case WarlordPose.CleaveGap: // Lift through a high front waypoint into a two-handed tell.
                Rig lift = Sweep(); Hold(ref lift, V(1.04f, -1.28f), -1.05f, true);
                r = p < .48f ? Lerp(Sweep(), lift, Ease(p / .48f))
                    : Lerp(lift, Overhead(), Ease((p - .48f) / .52f));
                break;
            case WarlordPose.CleaveHit2: // Overhead chop passes through a forward, near-vertical blade.
                Rig chop = Sweep(); Hold(ref chop, V(1.16f, -.92f), -.80f, true);
                r = p < .42f ? Lerp(Overhead(), chop, Ease(p / .42f))
                    : Lerp(chop, Grounded(false), Ease((p - .42f) / .58f));
                break;
            case WarlordPose.CleaveRecover: // Pause in the floor, then haul the slab home.
                r = Lerp(Grounded(false), idle, Ease((p - .18f) / .82f)); break;
            case WarlordPose.RamWindup: // High knee, stamp at .7, and shoulder turned toward impact.
                Rig ready = idle; Upper(ref ready, .31f, .17f);
                Hold(ref ready, V(-.48f, .10f), -2.85f, false);
                // The cleaver tucks back early so the raised knee reads in front of it.
                r = Lerp(idle, ready, Ease(p / .35f));
                float knee = p < .56f ? Ease(p / .56f) : 1f - Ease((p - .56f) / .14f);
                // Knee thrust well forward of the lowered pauldron so the stomp reads.
                r.FK += V(.62f, -.66f) * knee;
                r.FA += V(.62f, -.62f) * knee; r.FT += V(.62f, -.62f) * knee;
                break;
            case WarlordPose.RamCharge: // Thirty-degree shoulder-first sprint, tucked cleaver.
                Upper(ref r, .49f, .10f, .12f);
                r.Head += V(-.14f, .13f); r.Horn += V(-.14f, .13f);
                r.FS += V(.17f, -.06f);
                Hold(ref r, V(-.48f, -.03f), -2.95f, false);
                Gait(ref r, Unit(s.Stride), .51f); break;
            case WarlordPose.RamRecover: // Braced forward foot and rearward skid lean.
                Upper(ref r, -.22f, .13f);
                r.FA.X += .45f; r.FT.X += .45f; r.FK.X += .28f;
                r = Lerp(r, idle, t); break;
            case WarlordPose.LeapCrouch: // Wide knees compress while both feet stay planted.
                r = Lerp(idle, Crouch(), t); break;
            case WarlordPose.Airborne: // Tucked launch unrolls into a forward falling posture.
                Rig rising = Overhead();
                rising.BK = V(-.65f, .03f); rising.FK = V(.69f, -.06f);
                rising.BA = V(-.50f, .20f); rising.BT = V(-.31f, .35f);
                rising.FA = V(.52f, .12f); rising.FT = V(.71f, .27f);
                Rig falling = Overhead(); Upper(ref falling, .24f, .02f);
                Hold(ref falling, V(.39f, -1.54f), -2.40f, true);
                falling.BA += V(-.13f, .24f); falling.BT += V(-.13f, .24f);
                falling.FA += V(.13f, .30f); falling.FT += V(.13f, .30f);
                r = Lerp(rising, falling, Ease((p - .25f) / .75f)); break;
            case WarlordPose.Slam: // Sharp compression, small rebound, floor contact throughout.
                r = Lerp(Grounded(false), Grounded(true), p < .30f ? Ease(p / .30f) : 1f - .18f * Ease((p - .30f) / .70f));
                break;
            case WarlordPose.LeapRecover: // Stand out of the impact squat.
                r = Lerp(Lerp(Grounded(false), Grounded(true), .82f), idle, t); break;
            case WarlordPose.CageCast: // Two raised arms frame the growing crystal.
                r = Lerp(idle, Cast(), t); break;
            case WarlordPose.CageRelease: // Throw arms apart, then settle without an endpoint pop.
                Rig release = idle; Hold(ref release, V(1.20f, -.20f), .32f, false);
                release.BF = V(-1.35f, -.31f); release.BE = V(-1.12f, -.51f);
                release.EyeCyan = .6f;
                r = p < .25f ? Lerp(Cast(), release, Ease(p / .25f))
                    : Lerp(release, idle, Ease((p - .25f) / .75f));
                r.CrystalSize = 0; break;
            case WarlordPose.Exhausted: // Hanging helm, knee-supported fist, dragging steel.
                Upper(ref r, .36f, .25f + .035f * (1f - (float)Math.Cos(Tau * p)));
                r.Head += V(.12f, .18f); r.Horn += V(.12f, .18f); r.HeadAngle = .60f;
                r.BF = r.BK + V(0, -.14f); r.BE = V(-.66f, .03f);
                Hold(ref r, V(2.12f, 1) - Rotate(BladeTip * BladeScale, .62f), .62f, false);
                break;
        }
        return r;
    }

    // Grounded (either sole on the floor line y = 1): blends between authored rigs can
    // sweep the blade under the floor (front-low -> back-low through the bottom), so
    // turn it, in small deterministic steps, whichever way lifts its lowest corner.
    private static void KeepBladeAboveGround(ref Rig r)
    {
        if (Math.Max(r.FT.Y, r.BT.Y) < .97f) return;
        for (int i = 0; i < 40 && BladeLowest(r.Grip, r.BladeAngle) > 1.01f; ++i)
        {
            float up = BladeLowest(r.Grip, r.BladeAngle + .05f), down = BladeLowest(r.Grip, r.BladeAngle - .05f);
            r.BladeAngle += up < down ? .05f : -.05f;
        }
    }
    private static float BladeLowest(Vector2 grip, float angle)
    {
        float low = grip.Y + Rotate(V(-.26f * BladeScale, 0), angle).Y;
        for (int i = 0; i < BladeHull.Length; ++i)
            low = Math.Max(low, grip.Y + Rotate(BladeHull[i] * BladeScale, angle).Y);
        return low;
    }

    public static int Build(in WarlordArtState s, Vector2 center, float radius,
                            Span<Vector2> verts, Span<Color> triColors)
    {
        WarlordArtState clean = s;
        clean.Pose = Valid(s.Pose); clean.PrevPose = Valid(s.PrevPose);
        clean.Progress = Unit(s.Progress); clean.PrevProgress = Unit(s.PrevProgress);
        clean.Blend = Unit(s.Blend); clean.Stride = Unit(s.Stride);
        clean.Rage = Unit(s.Rage); clean.Flash = Unit(s.Flash);
        if (float.IsNaN(s.Time) || float.IsInfinity(s.Time)) clean.Time = 0;
        if (!(radius > 0) || float.IsInfinity(radius)) return 0;
        Rig r = Lerp(RigFor(clean.PrevPose, clean.PrevProgress, clean),
                     RigFor(clean.Pose, clean.Progress, clean), clean.Blend);
        KeepBladeAboveGround(ref r);
        // Spent: the armour greys out toward the sim's rest colour while Exhausted.
        float spent = (clean.Pose == WarlordPose.Exhausted ? clean.Blend : 0f)
                    + (clean.PrevPose == WarlordPose.Exhausted ? 1f - clean.Blend : 0f);
        Ink ink = new Ink(center, radius, s.Facing < 0 ? -1 : 1, clean.Rage, clean.Flash, spent, verts, triColors);

        // Painter order: rear extremities, body silhouette/facets, leading leg, helm, weapon.
        Arm(ref ink, r.BS, r.BE, r.BF, false);
        Leg(ref ink, r.BH, r.BK, r.BA, r.BT);
        Torso(ref ink, r);
        Plate(ref ink, r.BS, .43f, .28f, r.Lean, false);
        Leg(ref ink, r.FH, r.FK, r.FA, r.FT);
        Head(ref ink, r, clean);
        Arm(ref ink, r.FS, r.FE, r.FF, true);
        // Layered ram plate covers the upper arm; the bare rear hand stays visible in cast.
        Plate(ref ink, r.FS, .51f, .36f, r.Lean - .12f, true);
        Cleaver(ref ink, r);
        Plate(ref ink, r.FF, .20f, .18f, r.BladeAngle, true);
        Effects(ref ink, r, clean.PrevPose, clean.PrevProgress, 1 - clean.Blend, clean);
        Effects(ref ink, r, clean.Pose, clean.Progress, clean.Blend, clean);
        Embers(ref ink, r, clean);
        return ink.Count;
    }

    // At most 196 body + 2 * 11 pose-effect + 4 ember triangles = 222.
    // Spans live only on the stack. Tri is the single world-space write/budget gate.
    private ref struct Ink
    {
        public Span<Vector2> Verts;
        public Span<Color> Colors;
        public int Count;
        public Vector2 Center;
        public float Radius, Facing, Flash;
        public Color Rim, Low, Deep, Middle, High;
        public Ink(Vector2 center, float radius, int facing, float rage, float flash, float spent,
                   Span<Vector2> verts, Span<Color> colors)
        {
            Center = center; Radius = radius; Facing = facing; Flash = flash;
            Verts = verts; Colors = colors; Count = 0;
            float grey = .65f * spent;
            Rim = Color.Lerp(Outline, FlashOutline, flash);
            Low = Color.Lerp(Color.Lerp(Color.Lerp(Shadow, Dark, rage), SpentShadow, grey), White, flash);
            Deep = Color.Lerp(Color.Lerp(Color.Lerp(Dark, Mid, rage), SpentDark, grey), White, flash);
            Middle = Color.Lerp(Color.Lerp(Color.Lerp(Mid, HotMid, rage), SpentMid, grey), White, flash);
            High = Color.Lerp(Color.Lerp(Color.Lerp(Light, HotLight, rage), SpentLight, grey), White, flash);
        }
        public Color Tint(Color c) => Color.Lerp(c, White, Flash);
        private Vector2 World(Vector2 p)
        {
            // Final guard includes intermediate angle blends and particle excursions.
            p.X = MathHelper.Clamp(p.X, -3.4f, 3.4f);
            p.Y = MathHelper.Clamp(p.Y, -3f, 3f);
            return Center + V(p.X * Facing, p.Y) * Radius;
        }
        public void T(Vector2 a, Vector2 b, Vector2 c, Color color)
            => Tri(World(a), World(b), World(c), color, Verts, Colors, ref Count);
        public void Q(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color)
            => Quad(World(a), World(b), World(c), World(d), color, Verts, Colors, ref Count);
    }
    private static void Tri(Vector2 a, Vector2 b, Vector2 c, Color color,
                            Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        double area = ((double)b.X - a.X) * ((double)c.Y - a.Y)
                    - ((double)b.Y - a.Y) * ((double)c.X - a.X);
        if (Math.Abs(area) < .00001 || double.IsNaN(area) || double.IsInfinity(area) || count >= MaxTriangles) return;
        int v = count * 3;
        verts[v] = a; verts[v + 1] = b; verts[v + 2] = c; colors[count++] = color;
    }
    private static void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color,
                             Span<Vector2> verts, Span<Color> colors, ref int count)
    {
        Tri(a, b, c, color, verts, colors, ref count);
        Tri(a, c, d, color, verts, colors, ref count);
    }

    private static void Segment(ref Ink k, Vector2 a, Vector2 b, float width, bool bright)
    {
        Vector2 d = b - a;
        float length = (float)Math.Sqrt(d.X * d.X + d.Y * d.Y);
        Vector2 n = length > .00001f ? V(-d.Y, d.X) / length : V(1, 0);
        Vector2 edge = n * (width + .035f), inner = n * width;
        k.Q(a - edge, a + edge, b + edge * .85f, b - edge * .85f, k.Rim);
        k.Q(a - inner, a, b, b - inner * .85f, bright ? k.High : k.Deep);
        k.Q(a, a + inner, b + inner * .85f, b, bright ? k.Middle : k.Low);
    }

    // Six-sided plates: a dark outer fan and six broad, flat inner facets.
    private static void Plate(ref Ink k, Vector2 center, float w, float h, float angle, bool bright)
    {
        Span<Vector2> poly = stackalloc Vector2[6]
        { V(-.78f, -1), V(.57f, -1), V(1, -.22f), V(.76f, .87f), V(-.46f, 1), V(-1, .12f) };
        Vector2 hub = center + Rotate(V(-w * .16f, -h * .20f), angle);
        for (int i = 0; i < 6; ++i)
        {
            Vector2 a = Rotate(V(poly[i].X * w, poly[i].Y * h), angle);
            Vector2 b = Rotate(V(poly[(i + 1) % 6].X * w, poly[(i + 1) % 6].Y * h), angle);
            k.T(center, center + a, center + b, k.Rim);
        }
        for (int i = 0; i < 6; ++i)
        {
            Vector2 a = Rotate(V(poly[i].X * (w - .035f), poly[i].Y * (h - .035f)), angle);
            Vector2 b = Rotate(V(poly[(i + 1) % 6].X * (w - .035f), poly[(i + 1) % 6].Y * (h - .035f)), angle);
            float light = (a.X + b.X) * k.Facing + a.Y + b.Y;
            Color c = light < -.15f ? (bright ? k.High : k.Middle) : light < .15f ? k.Middle : k.Deep;
            k.T(hub, center + a, center + b, c);
        }
    }
    private static void Arm(ref Ink k, Vector2 shoulder, Vector2 elbow, Vector2 fist, bool front)
    {
        Segment(ref k, shoulder, elbow, .20f, front);
        Segment(ref k, elbow, fist, .17f, front);
        if (!front) Plate(ref k, fist, .20f, .19f, 0, false);
    }
    private static void Leg(ref Ink k, Vector2 hip, Vector2 knee, Vector2 ankle, Vector2 toe)
    {
        Segment(ref k, hip, knee, .205f, false);
        Segment(ref k, knee, ankle, .18f, true);
        Plate(ref k, knee, .23f, .20f, -.12f, true);
        Vector2 a = V(ankle.X - .23f, toe.Y), b = V(toe.X + .23f, toe.Y);
        Vector2 c = V(toe.X + .18f, toe.Y - .17f), d = ankle + V(-.16f, -.10f);
        k.Q(a, b, c, d, k.Rim);
        k.Q(a + V(.035f, -.035f), b + V(-.035f, -.035f), c + V(-.03f, -.01f), d + V(.03f, .02f), k.Middle);
        k.T(d + V(.03f, .02f), c + V(-.03f, -.01f), ankle + V(.06f, -.02f), k.High);
    }
    private static void Torso(ref Ink k, in Rig r)
    {
        Vector2 right = Rotate(V(1, 0), r.Lean), up = Rotate(V(0, -1), r.Lean);
        Span<Vector2> p = stackalloc Vector2[8]
        {
            r.Chest - right * .70f + up * .29f, r.Chest + right * .68f + up * .29f,
            r.Chest + right * .94f, r.Pelvis + right * .57f - up * .04f,
            r.Pelvis + right * .35f - up * .15f, r.Pelvis - right * .38f - up * .15f,
            r.Pelvis - right * .58f, r.Chest - right * .94f
        };
        for (int i = 0; i < 8; ++i) k.T(r.Chest, p[i], p[(i + 1) % 8], k.Rim);
        Vector2 hub = Vector2.Lerp(r.Chest, r.Pelvis, .31f) - right * .14f;
        for (int i = 0; i < 8; ++i)
        {
            Vector2 a = Vector2.Lerp(p[i], hub, .07f), b = Vector2.Lerp(p[(i + 1) % 8], hub, .07f);
            float light = ((a.X + b.X) * .5f - hub.X) * k.Facing + (a.Y + b.Y) * .5f - hub.Y;
            k.T(hub, a, b, light < -.18f ? k.High : light > .17f ? k.Deep : k.Middle);
        }
        // Overlapping abdominal lames and a ragged central tabard.
        for (int i = 0; i < 2; ++i)
        {
            Vector2 c = Vector2.Lerp(r.Chest, r.Pelvis, .68f + i * .18f);
            k.Q(c - right * .48f, c + right * .48f, c + right * .43f - up * .12f,
                c - right * .43f - up * .12f, i == 0 ? k.Low : k.Deep);
        }
        // Tabard tips stop just above the floor line, even in the deep crouches.
        Vector2 flapA = r.Pelvis + V(-.19f, .61f), flapB = r.Pelvis + V(.20f, .53f);
        flapA.Y = Math.Min(flapA.Y, .97f); flapB.Y = Math.Min(flapB.Y, .97f);
        k.T(r.Pelvis + V(-.27f, .02f), r.Pelvis + V(.27f, .02f), flapA, k.Low);
        k.T(r.Pelvis, r.Pelvis + V(.27f, .02f), flapB, k.Rim);
        k.T(r.Pelvis + V(-.09f, -.05f), r.Pelvis + V(.12f, -.05f), r.Pelvis + V(.03f, .12f), k.Tint(Spine));
    }
    private static void Head(ref Ink k, in Rig r, in WarlordArtState s)
    {
        Plate(ref k, r.Head, .39f, .29f, r.HeadAngle, true);
        Vector2 h = r.Head, u = Rotate(V(1, 0), r.HeadAngle), v = Rotate(V(0, 1), r.HeadAngle);
        k.Q(h - u * .27f - v * .03f, h + u * .33f - v * .03f,
            h + u * .28f + v * .10f, h - u * .25f + v * .08f, k.Rim);
        float pulse = .88f + .12f * (float)Math.Sin((double)s.Time * 6);
        Color eye = Color.Lerp(Amber, HotEye, s.Rage);
        eye = Color.Lerp(eye, Cyan, r.EyeCyan);
        eye = Color.Lerp(eye, White, .12f * pulse);
        k.Q(h - u * .14f, h + u * .30f, h + u * .27f + v * .045f, h - u * .12f + v * .045f, k.Tint(eye));
        k.T(h + v * .11f - u * .16f, h + v * .25f, h + v * .11f + u * .20f, k.Low);
        for (int side = -1; side <= 1; side += 2)
        {
            Vector2 a = r.Horn + Rotate(V(side * .24f, .04f), r.HeadAngle);
            Vector2 b = r.Horn + Rotate(V(side * .48f, -.15f), r.HeadAngle);
            Vector2 c = r.Horn + Rotate(V(side * .57f + .15f, -.60f), r.HeadAngle);
            Vector2 d = r.Horn + Rotate(V(side * .35f, -.14f), r.HeadAngle);
            k.Q(a + v * .10f, b + u * (side * .055f), c - v * .025f, d - v * .04f, k.Rim);
            k.T(a + v * .05f, b, d, k.Tint(BoneShade));
            k.T(b, c, d, k.Tint(Bone));
            k.T(a - v * .04f, d, b, k.Tint(Bone));
        }
    }
    private static void Cleaver(ref Ink k, in Rig r)
    {
        // d and n carry BladeScale, so every blade/haft offset below scales with it.
        Vector2 d = Dir(r.BladeAngle) * BladeScale, n = V(-d.Y, d.X), g = r.Grip;
        // Long hooked slab: top is dark spine, lower broken bevel is pale steel.
        k.Q(g - d * .26f - n * .075f, g + d * .36f - n * .075f,
            g + d * .36f + n * .075f, g - d * .26f + n * .075f, k.Rim);
        k.Q(g - d * .24f - n * .045f, g + d * .37f - n * .045f,
            g + d * .37f + n * .045f, g - d * .24f + n * .045f, k.Tint(Leather));
        ReadOnlySpan<Vector2> p = BladeHull;
        Vector2 hub = g + d * .72f;
        for (int i = 0; i < 6; ++i)
            k.T(hub, g + Rotate(p[i] * BladeScale, r.BladeAngle), g + Rotate(p[(i + 1) % 6] * BladeScale, r.BladeAngle), k.Rim);
        k.Q(g + d * .29f - n * .19f, g + d * 1.16f - n * .19f,
            g + d * 1.25f + n * .07f, g + d * .33f + n * .14f, k.Tint(SteelMid));
        k.T(g + d * .29f - n * .19f, g + d * 1.16f - n * .19f, g + d * 1.02f - n * .10f, k.Tint(Spine));
        k.Q(g + d * .33f + n * .14f, g + d * 1.25f + n * .07f,
            g + d * 1.30f + n * .14f, g + d * .37f + n * .20f, k.Tint(Steel));
        k.T(g + d * .29f - n * .17f, g + d * .61f - n * .12f, g + d * .33f + n * .10f, k.Tint(Steel));
    }

    private static void Effects(ref Ink k, in Rig r, WarlordPose pose, float p, float weight, in WarlordArtState s)
    {
        if (weight <= 0) return;
        if (pose == WarlordPose.CleaveHit1 || pose == WarlordPose.CleaveHit2)
        {
            float strength = weight * (float)Math.Sin(Pi * p);
            Color c = k.Tint(pose == WarlordPose.CleaveHit1 ? PaleEmber : Blood) * strength;
            for (int i = 0; i < 3; ++i)
            {
                float a = r.BladeAngle - .22f - i * .22f;
                const float reach = 1.27f * BladeScale;
                Vector2 tip = r.Grip + Dir(a) * reach;
                k.T(tip, r.Grip + Dir(a - .30f) * (reach - .02f),
                    r.Grip + Dir(a - .08f) * (reach - .38f * strength), c);
            }
        }
        if (pose == WarlordPose.RamWindup)
        {
            float strength = weight * Ease((p - .70f) / .06f) * (1 - Ease((p - .78f) / .22f));
            Shards(ref k, r.FT.X, strength, 4, BoneShade);
        }
        if (pose == WarlordPose.Slam)
        {
            float strength = weight * (p < .30f ? Ease(p / .30f) : 1 - Ease((p - .30f) / .70f));
            Shards(ref k, .20f, strength, 8, PaleEmber);
        }
        if (pose == WarlordPose.RamCharge)
        {
            for (int i = 0; i < 4; ++i)
            {
                Vector2 a = V(-.83f - .10f * i, -.55f + .30f * i);
                k.T(a, a + V(-1.15f * weight, .07f), a + V(-.10f, .045f * weight), k.Tint(BoneShade) * (.6f * weight));
            }
        }
        if (pose == WarlordPose.CageCast)
        {
            float pulse = .94f + .06f * (float)Math.Sin((double)s.Time * 9);
            float size = .42f * Ease(p) * pulse * weight;
            Crystal(ref k, r.Crystal, size, weight);
            // Three angular fingers make the raised rear gauntlet visibly open.
            for (int i = 0; i < 3; ++i)
            {
                Vector2 a = r.BF + V(-.12f + .12f * i, -.12f);
                k.T(a, a + V(.02f, -.17f * Ease(p) * weight), a + V(.075f, .015f), k.High * weight);
            }
        }
        if (pose == WarlordPose.CageRelease && p < .5f)
        {
            float fade = (1 - Ease(p * 2)) * weight;
            for (int i = 0; i < 6; ++i)
            {
                float a = i * Tau / 6;
                Vector2 d = Dir(a), n = V(-d.Y, d.X);
                Vector2 c = r.Crystal + d * (.13f + p * 1.55f);
                k.T(c - n * (.065f * fade), c + d * (.22f * fade), c + n * (.065f * fade), k.Tint(Cyan) * fade);
            }
        }
    }
    private static void Shards(ref Ink k, float x, float strength, int number, Color color)
    {
        if (strength <= 0) return;
        for (int i = 0; i < number; ++i)
        {
            float side = (i & 1) == 0 ? -1 : 1;
            float distance = .28f + (i / 2) * .48f;
            Vector2 a = V(x + side * distance, 1);
            k.T(a, a + V(side * (.25f + .08f * i) * strength, -(.23f + .065f * (number - i)) * strength),
                a + V(side * .24f * strength, -.02f), k.Tint((i & 2) == 0 ? color : Bone) * strength);
        }
    }
    private static void Crystal(ref Ink k, Vector2 center, float size, float weight)
    {
        if (size <= 0) return;
        for (int i = 0; i < 8; ++i)
        {
            float a = -Pi / 2 + i * Tau / 8, b = a + Tau / 8;
            Vector2 p = center + Dir(a) * (size * ((i & 1) == 0 ? 1 : .48f));
            Vector2 q = center + Dir(b) * (size * ((i & 1) == 0 ? .48f : 1));
            k.T(center, p, q, k.Tint((i & 1) == 0 ? Core : Cyan) * weight);
        }
    }
    private static void Embers(ref Ink k, in Rig r, in WarlordArtState s)
    {
        if (s.Rage <= 0) return;
        for (int i = 0; i < 4; ++i)
        {
            double clock = (double)s.Time * .65 + i * .239;
            float life = (float)(clock - Math.Floor(clock));
            Vector2 origin = (i & 1) == 0 ? r.BS : r.FS;
            Vector2 c = origin + V(.10f * (float)Math.Sin((double)s.Time * 2.7 + i), -.20f - life * .65f);
            float size = .055f * s.Rage * (1 - life);
            k.T(c + V(-size, 0), c + V(size * .5f, -size * 2), c + V(size, size), k.Tint(Ember) * (s.Rage * (1 - life)));
        }
    }
}
