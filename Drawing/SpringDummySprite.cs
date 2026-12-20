using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Render-only art for SpringDummy (Entities/SpringDummy.cs), code-drawn from DrawContext
// primitives: a staked base plate, a coil spring that bends with the bag, a burlap bag
// with rope bands and a painted target, and a head. Everything here is a pure function
// of the entity's snapshotted state (displacement, HealthFraction, the break/rebuild
// clock, LastHitDir), copied in SyncFrom, so a rollback can never desync it and a
// replay draws the same frame — no particle bookkeeping, no edge-triggered spawns.
//
//   damage stages (HealthFraction):  >0.8 pristine | >0.6 scuffed + stitches |
//     >0.4 torn, top band snapped | >0.2 stuffing out, head dented |
//     >0 chunk missing, head hanging off the neck
//   broken:   pop flash + straw spray, bag halves / head / rope / straw fly on ballistic
//             arcs off the killing blow and settle on the floor; the bare coil boings
//   rebuild:  sparkles converge, the bag grows back up out of the coil, flash at full
//
// A thin health bar fades in over the head for a moment after every hit (HitGeneration
// edge, the same stamp HitFeelSystem keys on).
public sealed class SpringDummySprite : Sprite
{
    // Layout (px, from the anchor = floor point, up is -y). Sums to SpringDummy.BodyH.
    private const float PostH  = 7f;
    private const float BagH   = 16f;
    private const float BagW   = 14f;
    private const float HeadR  = 4.5f;
    private const float BarShowSeconds = 2.0f;
    private const float Gravity = 600f;

    private static readonly Color Burlap   = new(196, 160, 104);
    private static readonly Color BurlapDk = new(120, 88, 52);
    private static readonly Color Rope     = new(98, 70, 40);
    private static readonly Color Wood     = new(86, 60, 38);
    private static readonly Color WoodHi   = new(128, 92, 58);
    private static readonly Color Steel    = new(160, 170, 182);
    private static readonly Color SteelDk  = new(92, 100, 112);
    private static readonly Color Straw    = new(236, 210, 126);
    private static readonly Color Paint    = new(186, 62, 50);
    private static readonly Color Hole     = new(52, 36, 22);

    // Damage stage for a health fraction: 0 pristine .. StageCount-1 wrecked.
    public const int StageCount = 5;
    public static int StageFor(float health)
        => health > 0.8f ? 0 : health > 0.6f ? 1 : health > 0.4f ? 2 : health > 0.2f ? 3 : 4;

    // Synced sim state.
    private Vector2 _anchor;
    private Vector2 _d;
    private float   _health = 1f;
    private bool    _broken;
    private int     _phaseFrames;
    private float   _rebuild = 1f;
    private Vector2 _breakDir = new(1f, 0f);
    private float   _breakSpeed;
    private int     _breakCount;

    // Render-only.
    private int   _lastHitGen;
    private float _barTimer;

    public void SyncFrom(SpringDummy e)
    {
        _anchor      = e.Anchor;
        Position     = e.Anchor;     // Game1 adds the freeze-shake offset to this
        _d           = e.Displacement;
        _health      = e.HealthFraction;
        _broken      = e.Broken;
        _phaseFrames = e.PhaseFrames;
        _rebuild     = e.RebuildProgress;
        _breakCount  = e.BreakCount;
        if (e.HitGeneration != _lastHitGen)
        {
            _lastHitGen = e.HitGeneration;
            _barTimer   = BarShowSeconds;
            _breakDir   = e.LastHitDir.LengthSquared() > 1e-4f ? e.LastHitDir : new Vector2(1f, 0f);
            _breakSpeed = e.LastHitImpulse;
        }
    }

    public override void Update(float dt)
    {
        if (dt > 0f) _barTimer = MathF.Max(0f, _barTimer - dt);
    }

    public override void Draw(DrawContext ctx)
    {
        if (!Visible) return;
        var shake = Position - _anchor;   // freeze-shake: rattles the bag, not the stake
        var a     = _anchor;
        DrawBase(ctx, a);

        if (_broken)
        {
            float t = _phaseFrames * Simulation.FixedDt;
            float brokenT = SpringDummy.BrokenSeconds;
            if (t < brokenT) DrawBreak(ctx, a, t, brokenT);
            else             DrawRebuild(ctx, a, shake, _rebuild);
            return;
        }

        DrawIntact(ctx, a, _d, shake, _health, 1f, 1f);
        if (_barTimer > 0f) DrawBar(ctx, a + _d * 0.95f + new Vector2(0f, -SpringDummy.BodyH - 5f));
    }

    // ── intact ───────────────────────────────────────────────────────────────────

    private void DrawIntact(DrawContext ctx, Vector2 a, Vector2 d, Vector2 shake, float health,
                            float grow, float alpha)
    {
        int stage = StageFor(health);
        float fl = Flash;
        Color C(Color c) => HitFlashTracker.Whiten(c, fl) * alpha;
        float wear = stage >= 3 ? 0.18f : stage >= 1 ? 0.07f : 0f;
        Color bagCol = Color.Lerp(Burlap, BurlapDk, wear);

        // Coil top follows the bag; axial displacement squashes/stretches the coil.
        var top   = a + new Vector2(d.X * 0.45f, -PostH + d.Y * 0.6f) + shake;
        float tilt = MathF.Atan2(d.X, 16f) * 1.1f;
        var up    = new Vector2(MathF.Sin(tilt), -MathF.Cos(tilt));   // bag axis
        var right = new Vector2(-up.Y, up.X);
        float sy  = MathHelper.Clamp(1f - d.Y * 0.4f / BagH, 0.75f, 1.25f);
        float sx  = 1f / MathF.Sqrt(sy);
        float len = BagH * sy * grow;

        DrawCoil(ctx, a + new Vector2(0f, -2f), top, C(Steel), C(SteelDk), stage >= 4);

        Vector2 At(float u, float x) => top + up * (u * len) + right * x;
        float Half(float u) => BagW * 0.5f * sx * (0.80f + 0.20f * MathF.Sin(MathF.PI * u));

        // Bag body: slices along the axis; stage 4 bites a notch out of the right side.
        const int N = 10;
        for (int k = 0; k < N; k++)
        {
            float u  = (k + 0.5f) / N;
            float hl = Half(u), hr = hl;
            if (stage >= 4 && u > 0.40f && u < 0.75f) hr *= 0.35f;
            var c = At(u, (hr - hl) * 0.5f);
            ctx.RotatedRect(c, new Vector2(hl + hr, len / N + 1.3f), tilt, C(bagCol));
        }
        // Outline down both sides.
        for (int k = 0; k < N; k++)
        {
            float u0 = k / (float)N, u1 = (k + 1) / (float)N;
            float r0 = Half(u0), r1 = Half(u1);
            if (stage >= 4) { if (u0 > 0.40f && u0 < 0.75f) r0 *= 0.35f; if (u1 > 0.40f && u1 < 0.75f) r1 *= 0.35f; }
            ctx.Line(At(u0, -Half(u0)), At(u1, -Half(u1)), C(BurlapDk), 1.1f);
            ctx.Line(At(u0, r0), At(u1, r1), C(BurlapDk), 1.1f);
        }
        ctx.Line(At(0f, -Half(0f)), At(0f, Half(0f)), C(BurlapDk), 1.2f);
        ctx.Line(At(1f, -Half(1f)), At(1f, Half(1f)), C(BurlapDk), 1.2f);

        // Rope bands; the top one snaps at stage 2 and dangles.
        ctx.Line(At(0.18f, -Half(0.18f)), At(0.18f, Half(0.18f)), C(Rope), 1.6f);
        if (stage < 2) ctx.Line(At(0.84f, -Half(0.84f)), At(0.84f, Half(0.84f)), C(Rope), 1.6f);
        else
        {
            var l = At(0.84f, -Half(0.84f)); var r = At(0.84f, Half(0.84f));
            ctx.Line(l, l + new Vector2(-1.5f, 5f), C(Rope), 1.4f);
            ctx.Line(r, r + new Vector2(2f, 4f), C(Rope), 1.4f);
        }

        // Painted target on the chest (half of it goes with the missing chunk).
        var tc = At(0.55f, -0.5f);
        RingArc(ctx, tc, 3.6f, C(Paint), stage >= 4 ? MathF.PI * 0.5f : 0f, stage >= 4 ? MathF.PI * 1.5f : MathF.Tau, 1.3f, tilt);
        FillCircle(ctx, tc, 1.3f, C(Paint), tilt);

        // Damage marks.
        if (stage >= 1)
        {
            ctx.RotatedRect(At(0.33f, -3.5f), new Vector2(3.5f, 2.2f), tilt + 0.4f, C(BurlapDk) * 0.8f);
            ctx.RotatedRect(At(0.72f, 3.0f), new Vector2(2.8f, 2.0f), tilt - 0.3f, C(BurlapDk) * 0.8f);
            Stitch(ctx, At(0.30f, 3.2f), up, right, C(Rope));
            Stitch(ctx, At(0.42f, -4.2f), up, right, C(Rope));
        }
        if (stage >= 2)
        {
            // Jagged tear across the bag.
            var p0 = At(0.64f, -5f); var p1 = At(0.58f, -2f); var p2 = At(0.62f, 0.5f);
            var p3 = At(0.52f, 2.5f); var p4 = At(0.47f, 4.5f);
            ctx.Line(p0, p1, C(Hole), 1.6f); ctx.Line(p1, p2, C(Hole), 1.6f);
            ctx.Line(p2, p3, C(Hole), 1.6f); ctx.Line(p3, p4, C(Hole), 1.6f);
        }
        if (stage >= 3)
        {
            // Stuffing poking out of the tear.
            var s0 = At(0.60f, -1.5f);
            for (int i = 0; i < 4; i++)
            {
                float ang = tilt - 2.2f + i * 0.55f;
                ctx.Line(s0, s0 + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * (3f + (i & 1) * 1.5f), C(Straw), 1.1f);
            }
        }
        if (stage >= 4)
        {
            // The hole itself, with straw spilling out of it.
            for (float u = 0.45f; u < 0.72f; u += 0.05f)
            {
                var h = At(u, Half(u) * 0.35f);
                ctx.Line(h, h + right * (2.5f + 1.5f * MathF.Sin(u * 40f)) + up * 0.8f, C(Straw), 1f);
            }
        }

        // Head on a short neck; dented at stage 3, hanging off the neck at stage 4.
        var neck = At(1f, 0f);
        var headC = neck + up * (HeadR + 0.5f) * grow;
        float headTilt = tilt;
        if (stage >= 4) { headC += right * 3.2f + up * -1.8f; headTilt += 0.55f; }
        else if (stage >= 3) { headC += right * 0.8f; headTilt += 0.2f; }
        if (stage >= 4) ctx.Line(neck, headC - up * HeadR * 0.6f, C(Straw), 1.2f);
        float hr2 = HeadR * grow;
        FillCircle(ctx, headC, hr2, C(bagCol), headTilt);
        RingArc(ctx, headC, hr2, C(BurlapDk), 0f, MathF.Tau, 1.1f, headTilt);
        if (stage >= 3)
        {
            // Dent: a flattened dark crease on the struck side.
            var hu = new Vector2(MathF.Sin(headTilt), -MathF.Cos(headTilt));
            var hrv = new Vector2(-hu.Y, hu.X);
            ctx.Line(headC + hrv * (hr2 - 1f) + hu * 2f, headC + hrv * (hr2 - 2f) - hu * 1.5f, C(Hole), 1.4f);
        }
        // Stitched "eyes" read as a face from across the room.
        {
            var hu = new Vector2(MathF.Sin(headTilt), -MathF.Cos(headTilt));
            var hrv = new Vector2(-hu.Y, hu.X);
            Cross(ctx, headC - hrv * 1.6f + hu * 0.6f, 1.0f, C(Rope));
            if (stage < 4) Cross(ctx, headC + hrv * 1.6f + hu * 0.6f, 1.0f, C(Rope));
        }
    }

    private void DrawBase(DrawContext ctx, Vector2 a)
    {
        ctx.Rect(a + new Vector2(0f, -1.5f), new Vector2(20f, 3f), Wood);
        ctx.Line(a + new Vector2(-9.5f, -2.6f), a + new Vector2(9.5f, -2.6f), WoodHi, 1f);
        ctx.Rect(a + new Vector2(-7f, -1.5f), new Vector2(1.6f, 1.6f), SteelDk);
        ctx.Rect(a + new Vector2( 7f, -1.5f), new Vector2(1.6f, 1.6f), SteelDk);
    }

    // A coil from `bottom` to `top` that bows like a bent post (quadratic through a
    // control point straight above the base), with a rigid core rod.
    private static void DrawCoil(DrawContext ctx, Vector2 bottom, Vector2 top, Color steel, Color dark, bool cracked)
    {
        var ctrl = bottom + new Vector2(0f, (top.Y - bottom.Y) * 0.6f);
        Vector2 P(float t) => (1 - t) * (1 - t) * bottom + 2 * (1 - t) * t * ctrl + t * t * top;
        const int Turns = 4, Seg = Turns * 2;
        ctx.Line(bottom, P(0.5f), dark, 1.6f);
        ctx.Line(P(0.5f), top, dark, 1.6f);
        Vector2 prev = P(0f);
        for (int i = 1; i <= Seg; i++)
        {
            float t   = i / (float)Seg;
            var   tan = P(MathF.Min(1f, t + 0.02f)) - P(MathF.Max(0f, t - 0.02f));
            var   n   = tan.LengthSquared() > 1e-6f ? Vector2.Normalize(new Vector2(-tan.Y, tan.X)) : Vector2.UnitX;
            var   p   = P(t) + n * (i == Seg ? 0f : ((i & 1) == 0 ? -3.6f : 3.6f));
            bool  bad = cracked && i == Seg / 2;
            ctx.Line(prev, p, bad ? new Color(200, 110, 70) * (steel.A / 255f) : steel, 1.3f);
            prev = p;
        }
        ctx.Line(top + new Vector2(-4f, 0f), top + new Vector2(4f, 0f), dark, 1.6f);
    }

    // ── broken ───────────────────────────────────────────────────────────────────

    // One flying fragment: kind 0 bag slab, 1 head, 2 rope, 3 straw. Launch velocity is
    // this table plus a kick along the killing blow.
    private readonly struct Piece
    {
        public readonly byte Kind; public readonly Vector2 Off, Vel; public readonly float Spin, Size;
        public Piece(byte k, float ox, float oy, float vx, float vy, float spin, float size)
        { Kind = k; Off = new(ox, oy); Vel = new(vx, vy); Spin = spin; Size = size; }
    }
    private static readonly Piece[] Pieces =
    {
        new(0, -3f,  -9f, -70f, -210f, -7f, 7f),
        new(0,  3f,  -6f,  80f, -170f,  6f, 6f),
        new(1,  0f, -20f,  20f, -300f,  9f, HeadR),
        new(2, -5f, -13f, -120f, -150f, 12f, 6f),
        new(2,  5f,  -4f,  130f, -110f,-11f, 5f),
        new(3,  0f, -12f, -40f, -260f, 15f, 4f),
        new(3,  2f, -10f,  60f, -240f,-14f, 3.5f),
        new(3, -2f,  -8f, -150f, -200f, 10f, 3f),
        new(3,  4f, -14f,  170f, -230f,-12f, 4f),
        new(3, -4f, -16f, -10f, -330f,  8f, 3f),
        new(3,  1f,  -5f,  100f, -140f, 13f, 3.5f),
    };

    private void DrawBreak(DrawContext ctx, Vector2 a, float t, float brokenT)
    {
        // The bare coil, freed of its load, boings upright.
        float boing = MathF.Exp(-4f * t) * MathF.Sin(t * 26f) * 4f;
        DrawCoil(ctx, a + new Vector2(0f, -2f), a + new Vector2(boing, -PostH - 2.5f), Steel, SteelDk, cracked: true);

        float fade = MathHelper.Clamp((brokenT - t) / 0.45f, 0f, 1f);
        var kick = _breakDir * MathHelper.Clamp(_breakSpeed * 0.35f, 60f, 220f);
        float groundY = a.Y - 1f;
        var origin = a + new Vector2(0f, -PostH - BagH * 0.5f);

        // Pop: a flash ring and a straw spray in the first moments.
        if (t < 0.18f)
        {
            float k = t / 0.18f;
            RingArc(ctx, origin, 6f + 22f * k, Color.White * (1f - k), 0f, MathF.Tau, 2f * (1f - k) + 0.6f, 0f);
            for (int i = 0; i < 10; i++)
            {
                float ang = i * 0.628f + _breakCount * 0.9f;
                var dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
                ctx.Line(origin + dir * (4f + 16f * k), origin + dir * (8f + 26f * k), Straw * (1f - k), 1.2f);
            }
        }

        for (int i = 0; i < Pieces.Length; i++)
        {
            var pc = Pieces[i];
            var p0 = origin + pc.Off;
            var v  = pc.Vel + kick * (pc.Kind == 1 ? 1.3f : 1f);
            // First floor contact (y(t) = groundY) of the ballistic arc, then a damped slide.
            float h  = groundY - pc.Size * 0.5f - p0.Y;   // drop to rest height (>0 = below)
            float tg = (-v.Y + MathF.Sqrt(MathF.Max(0f, v.Y * v.Y + 2f * Gravity * h))) / Gravity;
            Vector2 pos; float rot;
            if (t < tg)
            {
                pos = p0 + v * t + new Vector2(0f, 0.5f * Gravity * t * t);
                rot = pc.Spin * t;
            }
            else
            {
                float s = t - tg;
                float slide = v.X * 0.35f * (1f - MathF.Exp(-6f * s)) / 6f;
                pos = new Vector2(p0.X + v.X * tg + slide, groundY - pc.Size * 0.5f);
                rot = pc.Spin * tg;
            }
            Color col;
            switch (pc.Kind)
            {
                case 0:
                    col = Burlap * fade;
                    ctx.RotatedRect(pos, new Vector2(pc.Size, pc.Size * 1.3f), rot, col);
                    ctx.RotatedRect(pos, new Vector2(pc.Size * 0.5f, 1.2f), rot, Rope * fade);
                    break;
                case 1:
                    FillCircle(ctx, pos, pc.Size, Burlap * fade, rot);
                    RingArc(ctx, pos, pc.Size, BurlapDk * fade, 0f, MathF.Tau, 1.1f, rot);
                    Cross(ctx, pos + new Vector2(MathF.Cos(rot), MathF.Sin(rot)) * 1.6f, 1f, Rope * fade);
                    break;
                case 2:
                {
                    var dd = new Vector2(MathF.Cos(rot), MathF.Sin(rot)) * pc.Size * 0.5f;
                    ctx.Line(pos - dd, pos + dd, Rope * fade, 1.5f);
                    break;
                }
                default:
                {
                    var dd = new Vector2(MathF.Cos(rot), MathF.Sin(rot)) * pc.Size * 0.5f;
                    var nn = new Vector2(-dd.Y, dd.X) * 0.5f;
                    ctx.Line(pos - dd, pos + dd, Straw * fade, 1f);
                    ctx.Line(pos - dd + nn, pos + dd * 0.6f + nn, Straw * (0.7f * fade), 1f);
                    break;
                }
            }
        }
    }

    // ── rebuild ──────────────────────────────────────────────────────────────────

    private void DrawRebuild(DrawContext ctx, Vector2 a, Vector2 shake, float p)
    {
        // Ease-out-back growth: overshoots a touch, so the dummy "pops" back into shape.
        float q = p - 1f;
        float grow = MathHelper.Clamp(1f + 2.2f * q * q * q + 1.2f * q * q, 0f, 1.08f);
        var center = a + new Vector2(0f, -SpringDummy.BodyH * 0.5f);
        for (int i = 0; i < 8; i++)
        {
            float ang = i * MathF.Tau / 8f + p * 2.5f;
            float r = 26f * (1f - p);
            var dot = center + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * r;
            ctx.Rect(dot, new Vector2(2f, 2f), Straw * MathHelper.Clamp(1.5f - p, 0f, 1f));
        }
        DrawIntact(ctx, a, Vector2.Zero, shake, 1f, MathF.Max(grow, 0.05f), MathHelper.Clamp(p * 1.6f, 0f, 1f));
        if (p > 0.85f)
        {
            float k = (p - 0.85f) / 0.15f;
            RingArc(ctx, center, 8f + 10f * k, Color.White * (1f - k), 0f, MathF.Tau, 1.5f, 0f);
        }
    }

    // ── helpers ──────────────────────────────────────────────────────────────────

    private void DrawBar(DrawContext ctx, Vector2 c)
    {
        float alpha = MathHelper.Clamp(_barTimer / 0.4f, 0f, 1f);
        const float W = 18f;
        ctx.Rect(c, new Vector2(W + 2f, 4f), new Color(20, 16, 12) * (0.8f * alpha));
        float f = MathHelper.Clamp(_health, 0f, 1f);
        var fill = Color.Lerp(new Color(220, 70, 50), new Color(120, 210, 90), f);
        if (f > 0f) ctx.Box(new Vector2(c.X - W * 0.5f, c.Y - 1f), new Vector2(MathF.Max(1f, W * f), 2f), fill * alpha);
    }

    // Filled circle as rotated scanlines (DrawContext.Disc is a square).
    private static void FillCircle(DrawContext ctx, Vector2 c, float r, Color col, float rot)
    {
        if (r <= 0.3f) return;
        var ax = new Vector2(MathF.Cos(rot), MathF.Sin(rot));
        var ay = new Vector2(-ax.Y, ax.X);
        int n = Math.Max(2, (int)MathF.Ceiling(r));
        for (int j = -n; j <= n; j++)
        {
            float y = j * (r / n);
            float hw = MathF.Sqrt(MathF.Max(0f, r * r - y * y));
            if (hw < 0.2f) continue;
            ctx.Line(c + ay * y - ax * hw, c + ay * y + ax * hw, col, r / n + 0.9f);
        }
    }

    private static void RingArc(DrawContext ctx, Vector2 c, float r, Color col, float a0, float a1, float th, float rot)
    {
        int seg = Math.Max(6, (int)(MathF.Abs(a1 - a0) * r * 0.6f));
        Vector2 prev = c + new Vector2(MathF.Cos(a0 + rot), MathF.Sin(a0 + rot)) * r;
        for (int i = 1; i <= seg; i++)
        {
            float ang = a0 + (a1 - a0) * i / seg + rot;
            var next = c + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * r;
            ctx.Line(prev, next, col, th);
            prev = next;
        }
    }

    private static void Stitch(DrawContext ctx, Vector2 c, Vector2 up, Vector2 right, Color col)
    {
        ctx.Line(c - up * 2f, c + up * 2f, col, 1f);
        for (int i = -1; i <= 1; i++) ctx.Line(c + up * i * 1.3f - right, c + up * i * 1.3f + right, col, 1f);
    }

    private static void Cross(DrawContext ctx, Vector2 c, float r, Color col)
    {
        ctx.Line(c + new Vector2(-r, -r), c + new Vector2(r, r), col, 1f);
        ctx.Line(c + new Vector2(-r, r), c + new Vector2(r, -r), col, 1f);
    }
}
