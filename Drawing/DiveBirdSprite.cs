using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Render-only stylized flapping raptor sprite for DiveBirdEnemy.
// Built purely on DrawContext primitives (Line + RotatedRect) with explicit local-basis
// facing math (no shaders, zero SpriteEffects flips -> 100% DesktopGL + KNI/WebGL parity).
// Automatically honors Sprite.Flash (via HitFlashTracker.Whiten) and Sprite.Position
// (Game1 freeze-shake offset).
public sealed class DiveBirdSprite : Sprite
{
    // MTile ink-and-wash palette
    private static readonly Color OutlineCol  = new(22, 20, 26);     // #16141A deep ink sepia outline
    private static readonly Color PlumageDark = new(38, 42, 56);     // #262A38 deep charcoal-indigo plumage
    private static readonly Color PlumageFar  = new(26, 29, 41);     // #1A1D29 darker far-wing silhouette
    private static readonly Color WingSlate   = new(74, 88, 114);    // #4A5872 slate-blue wing coverts
    private static readonly Color WingAccent  = new(112, 130, 160);  // #7082A0 crisp covert leading edge
    private static readonly Color BellyCream  = new(223, 213, 194);  // #DFD5C2 warm cream/buff belly
    private static readonly Color BellyShade  = new(184, 171, 150);  // warm belly under-shadow
    private static readonly Color BeakGold    = new(232, 166, 56);   // #E8A638 amber-gold beak & eye
    private static readonly Color EyeFlare    = new(255, 86, 48);    // #FF5630 predatory Windup/Dive flare
    private static readonly Color EyeCore     = new(255, 224, 128);  // hot gold flare center
    private static readonly Color StreakColor = new(240, 232, 214);  // dive wind-shear motion streaks

    private static readonly float[] PrimaryLengths = { 1.05f, 0.96f, 0.85f, 0.72f };

    public const byte ModeSwarm   = 0;
    public const byte ModeWindup  = 1;
    public const byte ModeDive    = 2;
    public const byte ModeSwatted = 3;
    public const byte ModeDying   = 4;

    // Smooth opacity ramp for ModeDying: full opacity through the initial bounce arc,
    // then fades cleanly to 0 over the final 40% of DyingDurationFrames.
    public static float ComputeDyingAlpha(int modeFrames)
    {
        float fadeStart = DiveBirdEnemy.DyingDurationFrames * 0.60f;
        if (modeFrames <= fadeStart) return 1f;
        float u = (modeFrames - fadeStart) / MathF.Max(1f, DiveBirdEnemy.DyingDurationFrames - fadeStart);
        return MathHelper.Clamp(1f - u, 0f, 1f);
    }

    public Vector2 Velocity;
    public byte    Mode;
    public int     ModeFrames;
    public float   FlapPhase;
    public int     Facing = 1;
    public float   TumbleSpin;
    public float   DiveProgress;
    public bool    GlidingOut;
    public Vector2 DiveTargetRelative;

    public void SyncFrom(Vector2 pos, Vector2 velocity, byte mode, int modeFrames,
                         float flapPhase, int facing, float tumbleSpin,
                         float diveProgress, Vector2 diveTargetRelative,
                         bool glidingOut = false)
    {
        Position           = pos;
        Velocity           = velocity;
        Mode               = mode;
        ModeFrames         = modeFrames;
        FlapPhase          = flapPhase;
        Facing             = facing == 0 ? 1 : facing;
        TumbleSpin         = tumbleSpin;
        DiveProgress       = diveProgress;
        GlidingOut         = glidingOut;
        DiveTargetRelative = diveTargetRelative;
    }

    public override void Draw(DrawContext ctx)
    {
        if (!Visible || ctx == null) return;

        float scale = Scale > 0f ? Scale : 1f;
        int   face  = Facing == 0 ? 1 : Facing;
        float flash = Flash;
        float alpha = Mode == ModeDying ? ComputeDyingAlpha(ModeFrames) : 1f;
        if (alpha <= 0.001f) return;

        // Subtle warm-white telegraph flash right as the bird finishes its upward flap & locks aim.
        float telegraphFlash = 0f;
        if (Mode == ModeWindup
            && ModeFrames >= DiveBirdEnemy.WindupFlashStart
            && ModeFrames <= DiveBirdEnemy.WindupFlashEnd)
        {
            float env = ModeFrames <= DiveBirdEnemy.WindupFlashPeak
                ? (ModeFrames - DiveBirdEnemy.WindupFlashStart + 1f) / (DiveBirdEnemy.WindupFlashPeak - DiveBirdEnemy.WindupFlashStart + 1f)
                : 1f - (ModeFrames - DiveBirdEnemy.WindupFlashPeak) / (float)(DiveBirdEnemy.WindupFlashEnd - DiveBirdEnemy.WindupFlashPeak + 1);
            telegraphFlash = 0.48f * MathHelper.Clamp(env, 0f, 1f);
        }
        flash = MathHelper.Clamp(MathF.Max(Flash, telegraphFlash), 0f, 1f);
        Color outline = HitFlashTracker.Whiten(OutlineCol,  flash) * alpha;
        Color dark    = HitFlashTracker.Whiten(PlumageDark, flash) * alpha;
        Color farDark = HitFlashTracker.Whiten(PlumageFar,  flash) * alpha;
        Color slate   = HitFlashTracker.Whiten(WingSlate,   flash) * alpha;
        Color accent  = HitFlashTracker.Whiten(WingAccent,  flash) * alpha;
        Color belly   = HitFlashTracker.Whiten(BellyCream,  flash) * alpha;
        Color bShade  = HitFlashTracker.Whiten(BellyShade,  flash) * alpha;
        Color gold    = HitFlashTracker.Whiten(BeakGold,    flash) * alpha;
        Color flare   = HitFlashTracker.Whiten(EyeFlare,    flash) * alpha;
        Color eCore   = HitFlashTracker.Whiten(EyeCore,     flash) * alpha;
        Color streak  = HitFlashTracker.Whiten(StreakColor, flash) * alpha;

        // ── Orthonormal local basis (fwd, down): belly always stays underneath even diving left ──
        Vector2 fwd, down;
        float   heaveY = 0f;

        if (Mode == ModeDive)
        {
            float sp = Velocity.Length();
            fwd = sp > 1f ? Velocity / sp : new Vector2(face, 0f);
            int diveFace = MathF.Abs(fwd.X) > 0.08f ? (fwd.X >= 0f ? 1 : -1) : face;
            down = new Vector2(-diveFace * fwd.Y, diveFace * fwd.X);
        }
        else if (Mode == ModeSwatted || Mode == ModeDying)
        {
            float c = MathF.Cos(TumbleSpin);
            float s = MathF.Sin(TumbleSpin);
            fwd  = new Vector2(face * c, s);
            down = new Vector2(-face * s, c);
        }
        else if (Mode == ModeWindup)
        {
            float p        = MathHelper.Clamp(ModeFrames / (float)DiveBirdEnemy.WindupDurationFrames, 0f, 1f);
            float aimPitch = MathF.Atan2(DiveTargetRelative.Y, MathF.Max(12f, MathF.Abs(DiveTargetRelative.X)));
            float pitch    = (-0.40f) * (1f - p * 0.72f) + MathHelper.Clamp(aimPitch * 0.45f, -0.30f, 0.52f) * (p * 0.72f);
            float cp       = MathF.Cos(pitch);
            float sp       = MathF.Sin(pitch);
            fwd    = new Vector2(face * cp, sp);
            down   = new Vector2(-face * sp, cp);
            heaveY = -2.2f * p + MathF.Sin(FlapPhase) * 0.7f;
        }
        else
        {
            float pitch = MathHelper.Clamp(Velocity.Y / 260f, -0.30f, 0.30f) + 0.07f * MathF.Cos(FlapPhase);
            float cp    = MathF.Cos(pitch);
            float sp    = MathF.Sin(pitch);
            fwd    = new Vector2(face * cp, sp);
            down   = new Vector2(-face * sp, cp);
            // Counter-heave opposite wing downstroke gives buoyant avian hover/cruise feel.
            heaveY = -1.75f * MathF.Sin(FlapPhase - 0.55f);
        }

        float   bodyAngle = MathF.Atan2(fwd.Y, fwd.X);
        Vector2 origin    = Position + new Vector2(0f, heaveY * scale);

        Vector2 Pt(float f, float d) => origin + (fwd * f + down * d) * scale;

        // ── 0. Dive wind-shear streaks behind wingtips & tail (fast plunge only; off during vulnerable glide-out) ──
        if (Mode == ModeDive && !GlidingOut)
        {
            float activeBoost = DiveProgress >= 0.12f ? 1f : 0.55f;
            ComputeWingPoints(origin, fwd, down, scale, FlapPhase, Mode, ModeFrames, GlidingOut, isFar: true,
                              out _, out _, out var farTip, out _, out _, out _);
            ComputeWingPoints(origin, fwd, down, scale, FlapPhase, Mode, ModeFrames, GlidingOut, isFar: false,
                              out _, out _, out var nearTip, out _, out _, out _);
            var tailPt = Pt(-17.8f, 0f);
            ctx.Line(farTip,  farTip  - fwd * (18.0f * scale), streak * (0.55f * activeBoost), 1.15f * scale);
            ctx.Line(nearTip, nearTip - fwd * (23.0f * scale), streak * (0.78f * activeBoost), 1.45f * scale);
            ctx.Line(tailPt,  tailPt  - fwd * (15.0f * scale), accent * (0.50f * activeBoost), 1.05f * scale);
        }

        // ── 1. Far wing (darker background silhouette for 3/4 depth) ──
        ComputeWingPoints(origin, fwd, down, scale, FlapPhase, Mode, ModeFrames, GlidingOut, isFar: true,
                          out var shF, out var wrF, out var tpF, out var itrF, out var mtrF, out float sprF);
        DrawWing(ctx, shF, wrF, tpF, itrF, mtrF, outline, farDark, dark, slate,
                 scale, isFar: true, featherSpread: sprF, diveTuck: (Mode == ModeDive && !GlidingOut) ? 1f : 0f);

        // ── 2. Forked swallow/falcon tail ──
        float tailSpread = Mode == ModeWindup  ? 4.2f
                         : Mode == ModeDive    ? 1.5f
                         : Mode == ModeDying   ? 5.6f
                         : Mode == ModeSwatted ? 4.6f : 2.9f;
        float tailLen = Mode == ModeDive ? 18.4f : 16.8f;
        var tailRoot  = Pt(-5.8f, 0.4f);
        var tailTop   = Pt(-tailLen, -tailSpread * 0.72f);
        var tailMid   = Pt(-tailLen + 4.4f, 0.25f);
        var tailBot   = Pt(-tailLen + 0.5f, tailSpread * 0.95f);

        DrawTapered(ctx, tailRoot, tailTop, 3.6f * scale, 1.8f * scale, outline);
        DrawTapered(ctx, tailRoot, tailBot, 3.4f * scale, 1.7f * scale, outline);
        DrawTapered(ctx, tailRoot, tailMid, 3.4f * scale, 1.9f * scale, outline);
        DrawTapered(ctx, tailRoot, tailTop, 2.0f * scale, 0.90f * scale, dark);
        DrawTapered(ctx, tailRoot, tailBot, 1.8f * scale, 0.85f * scale, dark);
        DrawTapered(ctx, tailRoot, tailMid, 1.8f * scale, 1.00f * scale, slate);

        // ── 3. Talons (splayed on Windup/Dying, tucked streamline in flight) ──
        if (Mode == ModeWindup || Mode == ModeDying)
        {
            ctx.Line(Pt(-0.8f, 4.0f), Pt(2.4f, 7.6f), outline, 2.2f * scale);
            ctx.Line(Pt(2.4f, 7.6f),  Pt(4.8f, 8.2f), outline, 1.8f * scale);
            ctx.Line(Pt(2.4f, 7.6f),  Pt(4.5f, 8.1f), gold,    1.0f * scale);
            ctx.Line(Pt(-2.6f, 3.9f), Pt(-0.3f, 7.2f), outline, 1.9f * scale);
        }
        else
        {
            ctx.Line(Pt(-2.2f, 3.9f), Pt(-5.8f, 4.4f), outline, 1.8f * scale);
            ctx.Line(Pt(-2.2f, 3.9f), Pt(-5.4f, 4.3f), gold,    0.95f * scale);
        }

        // ── 4. Smooth tapered teardrop torso (ink contour + cream belly + charcoal dorsal back) ──
        DrawTapered(ctx, Pt(-1.6f, 0.3f), Pt(-8.6f, 0.5f), 8.2f * scale, 4.2f * scale, outline);
        ctx.Line(Pt(-4.6f,  1.3f), Pt(3.2f,  2.1f), outline, 6.2f * scale);
        ctx.Line(Pt( 1.8f,  2.1f), Pt(6.8f, -0.5f), outline, 5.8f * scale);
        ctx.Line(Pt(-3.0f, -0.6f), Pt(5.8f, -1.8f), outline, 7.4f * scale);
        ctx.Line(Pt( 2.8f, -1.6f), Pt(7.8f, -2.1f), outline, 7.0f * scale);

        ctx.Line(Pt(-5.2f, 1.2f), Pt(3.0f,  2.1f), bShade, 3.6f * scale);
        ctx.Line(Pt(-4.4f, 0.8f), Pt(3.6f,  1.4f), belly,  4.0f * scale);
        ctx.Line(Pt( 2.2f, 1.4f), Pt(6.6f, -0.6f), belly,  3.6f * scale);
        DrawTapered(ctx, Pt(1.4f, 1.3f), Pt(-6.6f, 0.9f), 3.6f * scale, 1.6f * scale, belly);

        DrawTapered(ctx, Pt(5.2f, -1.6f), Pt(-8.0f, 0.1f), 5.6f * scale, 2.2f * scale, dark);
        ctx.Line(Pt(-2.5f, -1.1f), Pt(5.8f, -1.9f), dark, 4.4f * scale);
        DrawTapered(ctx, Pt(4.8f, -2.1f), Pt(-4.8f, -0.7f), 2.1f * scale, 1.0f * scale, slate);

        // ── 5. Raptor head, swept crest, tapered hooked gold beak & fierce eye ──
        DrawTapered(ctx, Pt(7.4f, -4.2f), Pt(1.2f, -6.9f), 3.2f * scale, 1.3f * scale, outline);
        DrawTapered(ctx, Pt(7.0f, -4.0f), Pt(1.9f, -6.2f), 1.8f * scale, 0.7f * scale, dark);
        ctx.Line(Pt(6.6f, -3.6f), Pt(3.2f, -5.0f), slate, 1.0f * scale);

        var headC = Pt(7.4f, -2.2f);
        DrawOvalDot(ctx, headC, 3.9f * scale, bodyAngle, outline);
        DrawOvalDot(ctx, headC, 2.9f * scale, bodyAngle, dark);
        ctx.Line(Pt(5.5f, -0.6f), Pt(8.2f, -0.9f), belly, 1.9f * scale);

        bool cawing = Mode == ModeWindup && ModeFrames >= 3 && ModeFrames <= 22;
        if (cawing)
        {
            // Open cawing beak: upper mandible tilted up, lower mandible dropped down.
            var bu0 = Pt(9.2f,  -2.6f);
            var bu1 = Pt(12.2f, -3.4f);
            var bu2 = Pt(14.6f, -3.1f);
            var bu3 = Pt(15.8f, -2.1f);
            var bd0 = Pt(9.0f,  -0.7f);
            var bd1 = Pt(12.4f,  0.9f);
            // Dark open throat cavity between mandibles.
            ctx.Line(Pt(9.2f, -1.7f), Pt(12.2f, -1.1f), outline, 2.8f * scale);
            ctx.Line(bu0, bu1, outline, 3.0f * scale);
            ctx.Line(bu1, bu2, outline, 2.3f * scale);
            ctx.Line(bu2, bu3, outline, 1.5f * scale);
            ctx.Line(bd0, bd1, outline, 2.2f * scale);
            ctx.Line(bu0, bu1, gold, 1.7f * scale);
            ctx.Line(bu1, bu2, gold, 1.2f * scale);
            ctx.Line(bu2, bu3, gold, 0.75f * scale);
            ctx.Line(bd0, bd1, gold, 1.1f * scale);
        }
        else
        {
            var b0 = Pt(9.2f,  -2.2f);
            var b1 = Pt(12.2f, -1.9f);
            var b2 = Pt(14.5f, -1.0f);
            var b3 = Pt(15.6f,  0.1f);
            var bl = Pt(12.0f, -0.7f);
            ctx.Line(b0, b1, outline, 3.6f * scale);
            ctx.Line(b1, b2, outline, 2.6f * scale);
            ctx.Line(b2, b3, outline, 1.7f * scale);
            ctx.Line(Pt(9.0f, -1.0f), bl, outline, 2.0f * scale);

            ctx.Line(b0, b1, gold, 2.1f * scale);
            ctx.Line(b1, b2, gold, 1.4f * scale);
            ctx.Line(b2, b3, gold, 0.85f * scale);
            ctx.Line(Pt(9.3f, -1.1f), bl, gold, 1.0f * scale);
        }

        var  eyeP       = Pt(7.8f, -2.4f);
        bool isPredator = Mode == ModeWindup || (Mode == ModeDive && !GlidingOut);
        var  eyeCol     = isPredator ? flare : gold;
        DrawOvalDot(ctx, eyeP, 1.75f * scale, bodyAngle, outline);
        DrawOvalDot(ctx, eyeP, 1.25f * scale, bodyAngle, eyeCol);

        if (Mode == ModeDying)
        {
            ctx.Line(Pt(6.8f, -3.4f), Pt(8.8f, -1.4f), outline, 1.15f * scale);
            ctx.Line(Pt(6.8f, -1.4f), Pt(8.8f, -3.4f), outline, 1.15f * scale);
        }
        else if (Mode == ModeSwatted)
        {
            ctx.Line(Pt(6.6f, -2.4f), Pt(9.0f, -2.4f), outline, 1.2f * scale);
        }
        else if (isPredator)
        {
            ctx.Line(Pt(7.6f, -2.4f), Pt(2.6f, -3.4f), flare * 0.72f, 1.5f * scale);
            ctx.Line(Pt(7.8f, -2.4f), Pt(4.8f, -2.9f), eCore * 0.85f, 0.9f * scale);
            DrawOvalDot(ctx, Pt(8.2f, -2.4f), 0.55f * scale, bodyAngle, eCore);
            ctx.Line(Pt(6.0f, -3.9f), Pt(9.5f, -2.9f), outline, 1.45f * scale);
        }
        else
        {
            DrawOvalDot(ctx, Pt(8.2f, -2.4f), 0.55f * scale, bodyAngle, outline);
            ctx.Line(Pt(6.3f, -3.6f), Pt(9.2f, -3.2f), outline, 1.15f * scale);
        }

        // ── 6. Near articulated 2-segment wing (hero foreground layer) ──
        ComputeWingPoints(origin, fwd, down, scale, FlapPhase, Mode, ModeFrames, GlidingOut, isFar: false,
                          out var shN, out var wrN, out var tpN, out var itrN, out var mtrN, out float sprN);
        DrawWing(ctx, shN, wrN, tpN, itrN, mtrN, outline, dark, slate, accent,
                 scale, isFar: false, featherSpread: sprN, diveTuck: (Mode == ModeDive && !GlidingOut) ? 1f : 0f);
    }

    private static void DrawTapered(DrawContext ctx, Vector2 a, Vector2 b, float wBase, float wTip, Color color)
    {
        var mid = Vector2.Lerp(a, b, 0.56f);
        ctx.Line(a, mid, color, wBase);
        ctx.Line(mid, b, color, wTip);
    }

    private static void DrawOvalDot(DrawContext ctx, Vector2 center, float radius, float angle, Color color)
    {
        float d = radius * 1.85f;
        var size = new Vector2(d, d);
        ctx.RotatedRect(center, size, angle, color);
        ctx.RotatedRect(center, size, angle + MathHelper.PiOver4, color);
    }

    private static void DrawWing(DrawContext ctx, Vector2 shoulder, Vector2 wrist, Vector2 tip,
                                 Vector2 innerTrail, Vector2 midTrail,
                                 Color outlineCol, Color darkCol, Color slateCol, Color accentCol,
                                 float scale, bool isFar, float featherSpread, float diveTuck)
    {
        float k   = isFar ? 0.85f : 1.0f;
        float ink = 1.4f;

        // Pass 1: crisp ink silhouette contour
        DrawTapered(ctx, shoulder, wrist, (3.8f * k + ink) * scale, (2.9f * k + ink) * scale, outlineCol);
        DrawTapered(ctx, wrist, tip,      (2.5f * k + ink) * scale, (1.0f * k + ink) * scale, outlineCol);

        for (int i = 0; i < 3; i++)
        {
            float t    = (i + 0.5f) / 3f;
            var   root = Vector2.Lerp(shoulder, wrist, t * 0.88f);
            var   tail = Vector2.Lerp(innerTrail, midTrail, t);
            DrawTapered(ctx, root, tail, (2.3f * k + ink) * scale, (1.1f * k + ink) * scale, outlineCol);
        }

        for (int i = 0; i < 4; i++)
        {
            float t      = i / 3f;
            var   fRoot  = Vector2.Lerp(wrist, shoulder, t * 0.30f);
            var   rawTip = Vector2.Lerp(tip, midTrail, t * 0.58f * featherSpread);
            var   fTip   = Vector2.Lerp(fRoot, rawTip, PrimaryLengths[i]);
            float wb     = ((2.3f - 0.22f * i) * k + ink) * scale;
            float wt     = ((0.95f - 0.08f * i) * k + ink * 0.85f) * scale;
            DrawTapered(ctx, fRoot, fTip, wb, wt, outlineCol);
        }

        // Pass 2: plumage & slate-blue coverts fill
        for (int i = 0; i < 3; i++)
        {
            float t    = (i + 0.5f) / 3f;
            var   root = Vector2.Lerp(shoulder, wrist, t * 0.88f);
            var   tail = Vector2.Lerp(innerTrail, midTrail, t);
            DrawTapered(ctx, root, tail, 2.3f * k * scale, 1.05f * k * scale, isFar ? darkCol : slateCol);
        }

        for (int i = 0; i < 4; i++)
        {
            float t      = i / 3f;
            var   fRoot  = Vector2.Lerp(wrist, shoulder, t * 0.30f);
            var   rawTip = Vector2.Lerp(tip, midTrail, t * 0.58f * featherSpread);
            var   fTip   = Vector2.Lerp(fRoot, rawTip, PrimaryLengths[i]);
            float wb     = (2.2f - 0.22f * i) * k * scale;
            float wt     = (0.90f - 0.08f * i) * k * scale;
            var   col    = (isFar || i <= 1) ? darkCol : slateCol;
            DrawTapered(ctx, fRoot, fTip, wb, wt, col);
        }

        // Leading-edge wing arm & wrist covert highlight
        DrawTapered(ctx, shoulder, wrist, 3.6f * k * scale, 2.7f * k * scale, darkCol);
        DrawTapered(ctx, wrist, tip,      2.3f * k * scale, 0.9f * k * scale, darkCol);
        if (!isFar)
        {
            ctx.Line(Vector2.Lerp(shoulder, wrist, 0.12f), Vector2.Lerp(shoulder, wrist, 0.92f),
                     accentCol, (diveTuck < 0.5f ? 1.4f : 1.7f) * scale);
            ctx.Line(wrist, Vector2.Lerp(wrist, tip, 0.68f), slateCol, 1.1f * scale);
        }
    }

    private static void ComputeWingPoints(Vector2 origin, Vector2 fwd, Vector2 down, float scale,
                                          float phase, byte mode, int modeFrames, bool glidingOut,
                                          bool isFar, out Vector2 shoulder, out Vector2 wrist, out Vector2 tip,
                                          out Vector2 innerTrail, out Vector2 midTrail, out float spread)
    {
        Vector2 Pt(float f, float d) => origin + (fwd * f + down * d) * scale;

        if (mode == ModeSwarm)
        {
            float ph   = phase - (isFar ? 0.36f : 0f);
            float sIn  = MathF.Sin(ph);
            float cIn  = MathF.Cos(ph);
            // Outer primaries lag inner wing arm by ~0.72 rad for whip-like avian flapping.
            float sOut = MathF.Sin(ph - 0.72f);
            float cOut = MathF.Cos(ph - 0.72f);

            float shF = isFar ?  2.4f :  0.6f;
            float shD = isFar ? -2.0f : -0.5f;

            float wF = shF + (isFar ? 1.4f : -2.0f) + 3.0f * cIn;
            float wD = shD + (isFar ? -1.6f : 0.2f) + 9.4f * sIn;

            float tF = wF + (isFar ? -3.4f : -7.4f) + 5.0f * cOut;
            float tD = wD + (isFar ? -2.6f :  0.4f) + 12.2f * sOut;

            float inTrF  = shF - 6.6f;
            float inTrD  = shD + 2.0f + 2.4f * sIn;
            float midTrF = wF  - 6.4f - 1.2f * MathF.Abs(sIn);
            float midTrD = wD  + 2.6f + 3.4f * sOut;

            shoulder   = Pt(shF, shD);
            wrist      = Pt(wF, wD);
            tip        = Pt(tF, tD);
            innerTrail = Pt(inTrF, inTrD);
            midTrail   = Pt(midTrF, midTrD);
            spread     = 0.96f + 0.24f * MathF.Max(0f, cIn);
            return;
        }

        if (mode == ModeWindup)
        {
            float p = MathHelper.Clamp(modeFrames / (float)DiveBirdEnemy.WindupDurationFrames, 0f, 1f);
            // Frames 0..WindupFlapUpFrames: bold visible power downstroke lifting the bird up;
            // then wings flare wide overhead into tense poised hover before plunging.
            float strokeU = MathHelper.Clamp(modeFrames / (float)DiveBirdEnemy.WindupFlapUpFrames, 0f, 1f);
            float flapDown = modeFrames <= DiveBirdEnemy.WindupFlapUpFrames
                ? MathF.Sin(strokeU * MathF.PI)
                : 0f;
            float tremor = MathF.Sin(phase * 2.2f) * (0.65f + 0.55f * p);
            if (isFar)
            {
                shoulder   = Pt(2.4f, -2.0f);
                wrist      = Pt(7.2f + 1.6f * p - 2.0f * flapDown,
                                -11.0f - 2.2f * p + 17.5f * flapDown + tremor);
                tip        = Pt(2.2f - 2.2f * p - 3.5f * flapDown,
                                -20.5f - 2.5f * p + 29.0f * flapDown - tremor * 0.7f);
                innerTrail = Pt(-3.2f, -1.4f + 4.5f * flapDown);
                midTrail   = Pt(-1.2f, -11.0f + 13.0f * flapDown);
            }
            else
            {
                shoulder   = Pt(0.2f, -0.5f);
                wrist      = Pt(-5.8f - 1.8f * p + 4.0f * flapDown,
                                -10.5f - 2.6f * p + 18.5f * flapDown - tremor);
                tip        = Pt(-17.0f - 2.4f * p + 5.0f * flapDown,
                                -16.5f - 2.0f * p + 31.0f * flapDown + tremor * 0.7f);
                innerTrail = Pt(-6.8f, 1.6f + 4.0f * flapDown);
                midTrail   = Pt(-13.0f, -6.8f + 15.0f * flapDown);
            }
            spread = 1.25f;
            return;
        }

        if (mode == ModeDive)
        {
            if (glidingOut)
            {
                // Slower vulnerable glide-out: broad outstretched soaring wings catching the air.
                float sway = MathF.Sin(phase * 0.9f) * 1.1f;
                if (isFar)
                {
                    shoulder   = Pt(2.2f, -1.8f);
                    wrist      = Pt(5.8f, -6.2f + sway * 0.5f);
                    tip        = Pt(-4.2f, -12.8f + sway);
                    innerTrail = Pt(-4.5f, -1.2f);
                    midTrail   = Pt(-4.2f, -6.8f);
                }
                else
                {
                    shoulder   = Pt(0.4f, -0.4f);
                    wrist      = Pt(-4.4f, -4.4f - sway * 0.5f);
                    tip        = Pt(-16.5f, -7.8f - sway);
                    innerTrail = Pt(-6.6f, 1.4f);
                    midTrail   = Pt(-11.8f, -3.2f);
                }
                spread = 1.22f;
                return;
            }

            // Frames 0..8: crisp flap-down launch stroke driving into the gravity plunge;
            // then wings tuck tightly back into a peregrine dart as speed builds.
            float launchFlap = modeFrames <= DiveBirdEnemy.DiveFlapDownFrames
                ? MathF.Sin((modeFrames / (float)DiveBirdEnemy.DiveFlapDownFrames) * MathF.PI)
                : 0f;
            float flutter = MathF.Sin(phase * 1.5f) * 0.5f;
            if (isFar)
            {
                shoulder   = Pt(2.0f, -1.7f);
                wrist      = Pt(-3.8f + 5.0f * launchFlap, -6.8f + 13.0f * launchFlap + flutter * 0.5f);
                tip        = Pt(-16.8f + 9.0f * launchFlap, -12.0f + 22.0f * launchFlap + flutter);
                innerTrail = Pt(-6.4f, -1.6f + 3.0f * launchFlap);
                midTrail   = Pt(-12.6f + 4.0f * launchFlap, -6.4f + 10.0f * launchFlap);
            }
            else
            {
                shoulder   = Pt(0.6f, -0.3f);
                wrist      = Pt(-5.2f + 2.5f * launchFlap, -4.6f + 14.0f * launchFlap - flutter * 0.5f);
                tip        = Pt(-19.0f + 7.0f * launchFlap, -8.4f + 24.0f * launchFlap - flutter);
                innerTrail = Pt(-7.0f, 1.0f + 3.0f * launchFlap);
                midTrail   = Pt(-13.8f + 4.0f * launchFlap, -3.0f + 11.0f * launchFlap);
            }
            spread = 0.58f + 0.55f * launchFlap;
            return;
        }

        // ModeSwatted / ModeDying — startled asymmetric splayed tumble (wilder & wider when dying)
        bool  dying = mode == ModeDying;
        float wild  = dying ? 1.32f : 1.0f;
        float fl    = MathF.Sin(phase * (dying ? 1.9f : 1.4f));
        float fl2   = MathF.Cos(phase * (dying ? 2.3f : 1.8f));
        if (isFar)
        {
            shoulder   = Pt(1.8f, -1.6f);
            wrist      = Pt(5.5f + 3.2f * wild * fl, -10.2f * wild + 3.5f * wild * fl2);
            tip        = Pt(12.0f + 4.5f * wild * fl2, -16.5f * wild - 4.5f * wild * fl);
            innerTrail = Pt(-3.4f, -0.8f);
            midTrail   = Pt(2.2f, -6.0f * wild + 2.8f * wild * fl);
        }
        else
        {
            shoulder   = Pt(0.2f, -0.4f);
            wrist      = Pt(-5.5f - 3.2f * wild * fl2, 8.8f * wild + 4.0f * wild * fl);
            tip        = Pt(-14.5f + 3.5f * wild * fl, 16.5f * wild - 4.0f * wild * fl2);
            innerTrail = Pt(-6.2f, 2.2f);
            midTrail   = Pt(-10.5f, 9.5f * wild + 2.5f * wild * fl);
        }
        spread = dying ? 1.48f : 1.32f;
    }
}
