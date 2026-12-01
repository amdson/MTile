using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// A cursor path for one TutorialGesture, in the parser's own units and player-relative
// space (origin = the body centre, +x = facing, +y = down). Pure data: the swipe length,
// circle radius and hold time are derived from InputParser's constants, so a player who
// copies the diagram produces the gesture. The panel scales it for display only.
public sealed class GesturePath
{
    public readonly struct Key
    {
        public readonly float T; public readonly Vector2 P; public readonly bool Held;   // Held governs this key -> next key
        public Key(float t, Vector2 p, bool held) { T = t; P = p; Held = held; }
    }

    public readonly List<Key> Keys = new();
    public float Duration;
    public bool RightButton;      // RMB instead of LMB
    public bool ShiftHeld;        // Shift keycap lit while the loop runs
    public bool Airborne;         // draw the figure in the air
    public bool OnGround;         // draw a ground patch under the press point
    public Vector2 PressPoint;    // where the button goes down (circle centre for Circle)

    public bool HeldAt(float t)
    {
        int i = IndexAt(t);
        return i >= 0 && i < Keys.Count - 1 && Keys[i].Held;
    }

    public Vector2 PosAt(float t)
    {
        int i = IndexAt(t);
        if (i < 0) return Keys[0].P;
        if (i >= Keys.Count - 1) return Keys[^1].P;
        var a = Keys[i]; var b = Keys[i + 1];
        float u = b.T > a.T ? (t - a.T) / (b.T - a.T) : 1f;
        return Vector2.Lerp(a.P, b.P, u);
    }

    private int IndexAt(float t)
    {
        if (Keys.Count == 0) return -1;
        int i = 0;
        while (i + 1 < Keys.Count && Keys[i + 1].T <= t) i++;
        return i;
    }

    // First/last instants the button is down (seconds), or (-1, -1).
    public (float start, float end) HeldSpan()
    {
        float s = -1f, e = -1f;
        for (int i = 0; i + 1 < Keys.Count; i++)
            if (Keys[i].Held) { if (s < 0f) s = Keys[i].T; e = Keys[i + 1].T; }
        return (s, e);
    }

    // The cursor positions while the button is down, sampled finely, in order.
    public List<Vector2> HeldPolyline(float step = 1f / 120f)
    {
        var pts = new List<Vector2>();
        var (s, e) = HeldSpan();
        if (s < 0f) return pts;
        for (float t = s; t <= e + 1e-5f; t += step) pts.Add(PosAt(MathF.Min(t, e)));
        return pts;
    }
}

public static class GestureDiagram
{
    // ── tunables (starting points, tune by feel) ──────────────────────────────
    public const float SwipeLengthMul   = 3.0f;   // swipe = StabSwipeThreshold x this
    public const float CircleRadiusMul  = 1.7f;   // circle radius = MinCircleRadius x this
    public const float CircleSweepMul   = 1.15f;  // sweep = CircleAngleThreshold x this (>= full circle)
    public const float HoldMul          = 1.7f;   // still hold = ClickMaxHoldSeconds x this
    private const float PreRoll   = 0.25f;        // cursor settles before the press
    private const float DragTime  = 0.55f;
    private const float Tail      = 0.20f;        // after the release
    private const float Pause     = 0.60f;        // before the loop repeats
    private const float PanelW = 190f, PanelH = 124f;

    private static readonly Dictionary<TutorialGesture, GesturePath> _paths = new();

    public static GesturePath PathFor(TutorialGesture g)
    {
        if (g == TutorialGesture.None) return null;
        if (!_paths.TryGetValue(g, out var p)) _paths[g] = p = Build(g);
        return p;
    }

    private static GesturePath Build(TutorialGesture g)
    {
        float swipe = InputParser.StabSwipeThreshold * SwipeLengthMul;
        float hold  = InputParser.ClickMaxHoldSeconds * HoldMul;
        var path = new GesturePath();
        float t = 0f;
        void Add(float dt, Vector2 pos, bool held) { t += dt; path.Keys.Add(new GesturePath.Key(t, pos, held)); }

        // Idle -> press (key held flag governs the segment AFTER the key).
        void PressAt(Vector2 p0)
        {
            path.PressPoint = p0;
            Add(0f, p0, false);          // t = 0, button up
            Add(PreRoll, p0, true);      // button goes down
            Add(hold, p0, true);         // still hold: longer than a click
        }
        void Finish(Vector2 end)
        {
            Add(0f, end, false);         // release
            Add(Tail + Pause, end, false);
            path.Duration = t;
        }

        switch (g)
        {
            case TutorialGesture.SwipeForward:
            {
                var p0 = new Vector2(26f, -2f);
                PressAt(p0);
                var end = p0 + new Vector2(swipe, 0f);
                Add(DragTime, end, true);
                Finish(end);
                break;
            }
            case TutorialGesture.SwipeDown:
            {
                path.Airborne = true;
                var p0 = new Vector2(8f, 18f);
                PressAt(p0);
                var end = p0 + new Vector2(0f, swipe);
                Add(DragTime, end, true);
                Finish(end);
                break;
            }
            case TutorialGesture.SwipeBack:
            {
                path.Airborne = true;
                var p0 = new Vector2(-14f, 2f);
                PressAt(p0);
                var end = p0 + new Vector2(-swipe, 0f);
                Add(DragTime, end, true);
                Finish(end);
                break;
            }
            case TutorialGesture.Circle:
            {
                var c = new Vector2(54f, -4f);
                float r = InputParser.MinCircleRadius * CircleRadiusMul;
                float sweep = InputParser.CircleAngleThreshold * CircleSweepMul;
                PressAt(c);
                const int N = 24;
                float a0 = -MathF.PI * 0.5f;
                // Out to the rim first (reaching MinCircleRadius), then the loop.
                Add(0.12f, c + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * r, true);
                float segT = (DragTime + 0.25f) / N;
                for (int i = 1; i <= N; i++)
                {
                    float a = a0 + sweep * i / N;
                    Add(segT, c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r, true);
                }
                Finish(path.Keys[^1].P);
                break;
            }
            case TutorialGesture.HoldDragRelease:
            {
                path.RightButton = true;
                var p0 = new Vector2(24f, 8f);
                PressAt(p0);
                // A curved stroke (quadratic Bezier) of about two swipe lengths.
                var c1 = p0 + new Vector2(swipe * 0.9f, -swipe * 0.9f);
                var p2 = p0 + new Vector2(swipe * 2f, swipe * 0.2f);
                const int N = 10;
                for (int i = 1; i <= N; i++)
                {
                    float u = i / (float)N, v = 1f - u;
                    Add((DragTime + 0.25f) / N, v * v * p0 + 2f * u * v * c1 + u * u * p2, true);
                }
                Finish(path.Keys[^1].P);
                break;
            }
            case TutorialGesture.GrabDragRelease:
            {
                path.ShiftHeld = true;
                path.OnGround = true;
                var p0 = new Vector2(40f, 24f);          // on the ground patch
                PressAt(p0);
                var mid = p0 + new Vector2(-swipe * 0.9f, -swipe * 0.1f);
                Add(DragTime, mid, true);
                var flick = mid + new Vector2(-swipe * 0.7f, -swipe * 0.5f);
                Add(0.10f, flick, true);                 // release with a flick
                Finish(flick);
                break;
            }
        }
        return path;
    }

    // ── drawing ───────────────────────────────────────────────────────────────

    public static Vector2 PanelSize => new(PanelW, PanelH);

    private static readonly Color PanelBg = new(14, 12, 20);
    private static readonly Color Ink     = new(238, 230, 208);
    private static readonly Color Lit     = new(255, 196, 96);

    // Draws the looping diagram into the panel whose top-left is `tl`. `time` is wall-clock seconds.
    public static void Draw(DrawContext ctx, SpriteFont font, TutorialGesture gesture, Vector2 tl, float time, float alpha)
    {
        var path = PathFor(gesture);
        if (path == null) return;
        float t = time % path.Duration;

        ctx.Box(tl, PanelSize, new Color(90, 82, 70) * (0.8f * alpha));
        ctx.Box(tl + Vector2.One, PanelSize - new Vector2(2, 2), PanelBg * (0.9f * alpha));

        // Fit the path + figure bounds into the panel (display scale only).
        Vector2 min = new(-16f, -26f), max = new(16f, 30f);
        foreach (var k in path.Keys) { min = Vector2.Min(min, k.P); max = Vector2.Max(max, k.P); }
        if (path.Airborne) max.Y = MathF.Max(max.Y, 30f);
        float pad = 10f, iconH = font.LineSpacing + 2f;
        var avail = new Vector2(PanelW - 2f * pad, PanelH - 2f * pad - iconH);
        float scale = MathF.Min(MathF.Min(avail.X / (max.X - min.X + 12f), avail.Y / (max.Y - min.Y + 12f)), 2.2f);
        var origin = tl + new Vector2(pad, pad + iconH) + avail * 0.5f - (min + max) * 0.5f * scale;
        Vector2 W(Vector2 p) => origin + p * scale;

        // Ground line / patch.
        if (!path.Airborne)
        {
            float gy = 24f;
            ctx.Line(W(new Vector2(min.X - 6f, gy)), W(new Vector2(max.X + 6f, gy)), new Color(120, 104, 84) * alpha, 2f);
            if (path.OnGround)
                ctx.Box(W(new Vector2(path.PressPoint.X - 16f, gy)), new Vector2(32f, 12f) * scale, new Color(92, 70, 52) * alpha);
        }
        DrawFigure(ctx, W, scale, path.Airborne, alpha);

        // Press marker, trail, cursor.
        bool held = path.HeldAt(t);
        var (hs, he) = path.HeldSpan();
        if (t >= hs && hs >= 0f && t <= path.Duration)
            ctx.Ring(W(path.PressPoint), 4f * scale, Lit * (0.5f * alpha), 12, 1f);
        const float TrailSec = 0.40f;
        Vector2? prev = null;
        for (float s = MathF.Max(0f, t - TrailSec); s <= t; s += 1f / 60f)
        {
            var p = W(path.PosAt(s));
            if (prev is { } q && path.HeldAt(s))
                ctx.Line(q, p, Lit * (alpha * (1f - (t - s) / TrailSec)), 2f);
            prev = p;
        }
        var cur = W(path.PosAt(t));
        ctx.Disc(cur, 3f, (held ? Lit : Ink) * alpha);
        ctx.Ring(cur, 5f, Ink * (0.6f * alpha), 10, 1f);

        // Button icon (lit while held) and the Shift keycap.
        float x = tl.X + 6f, y = tl.Y + 4f;
        if (path.ShiftHeld)
        {
            InputGlyphs.DrawKeycap(ctx, font, "Shift", new Vector2(x, y), font.LineSpacing, alpha, true);
            x += font.MeasureString("Shift").X * 0.85f + 12f;
        }
        InputGlyphs.DrawMouse(ctx, new Vector2(x, y), font.LineSpacing, alpha,
                              held && !path.RightButton, held && path.RightButton);
    }

    // Tiny stick figure facing right, centred on the body origin in path space.
    private static void DrawFigure(DrawContext ctx, Func<Vector2, Vector2> W, float scale, bool air, float alpha)
    {
        var c = Ink * (0.85f * alpha);
        float th = MathF.Max(1f, scale);
        Vector2 head = new(0f, -19f), neck = new(0f, -13f), hip = new(0f, 3f);
        ctx.Ring(W(head), 5f * scale, c, 12, th);
        ctx.Line(W(neck), W(hip), c, th);
        if (air)
        {
            ctx.Line(W(hip), W(new Vector2(7f, 10f)), c, th);        // tucked legs
            ctx.Line(W(new Vector2(7f, 10f)), W(new Vector2(0f, 16f)), c, th);
            ctx.Line(W(hip), W(new Vector2(-6f, 11f)), c, th);
            ctx.Line(W(new Vector2(-6f, 11f)), W(new Vector2(-9f, 18f)), c, th);
            ctx.Line(W(new Vector2(0f, -10f)), W(new Vector2(9f, -14f)), c, th);   // arm up-forward
        }
        else
        {
            ctx.Line(W(hip), W(new Vector2(5f, 24f)), c, th);
            ctx.Line(W(hip), W(new Vector2(-5f, 24f)), c, th);
            ctx.Line(W(new Vector2(0f, -10f)), W(new Vector2(10f, -4f)), c, th);   // arm forward
        }
    }
}
