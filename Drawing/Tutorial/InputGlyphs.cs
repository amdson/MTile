using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

public enum GlyphKind : byte
{
    Text,
    Lmb, LmbHold, LmbRelease,
    Rmb, RmbHold, RmbRelease,
    Mouse,
    Key,                                   // keycap with a text label
    ArrowLeft, ArrowRight, ArrowUp, ArrowDown,
}

// One piece of a marker line: literal text, or an icon (Label = keycap text for Key).
public readonly record struct GlyphRun(GlyphKind Kind, string Label);

// Parses "{token}" runs out of marker text and draws mixed text + code-shaped icons
// (no textures). Parse is pure and graphics-free (unit-tested); the Draw side takes a
// DrawContext. Render-only.
public static class InputGlyphs
{
    // Colours (starting points; tune by feel).
    private static readonly Color Ink     = new(238, 230, 208);
    private static readonly Color KeyFill = new(58, 54, 68);
    private static readonly Color Lit     = new(255, 196, 96);
    private const float KeyLabelScale = 0.85f;

    // ── parsing ────────────────────────────────────────────────────────────────

    public static List<List<GlyphRun>> Parse(string text)
    {
        var lines = new List<List<GlyphRun>>();
        var cur = new List<GlyphRun>();
        var sb = new StringBuilder();
        void FlushText()
        {
            if (sb.Length > 0) { cur.Add(new GlyphRun(GlyphKind.Text, sb.ToString())); sb.Clear(); }
        }
        text ??= "";
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n') { FlushText(); lines.Add(cur); cur = new List<GlyphRun>(); continue; }
            if (c == '{')
            {
                int close = text.IndexOf('}', i + 1);
                int nl = text.IndexOf('\n', i + 1);
                if (close > i && (nl < 0 || close < nl))
                {
                    string tok = text.Substring(i + 1, close - i - 1);
                    if (TryToken(tok, out var run))
                    {
                        FlushText();
                        cur.Add(run);
                    }
                    else sb.Append(text, i, close - i + 1);   // unknown: literal text
                    i = close;
                    continue;
                }
            }
            sb.Append(c);
        }
        FlushText();
        lines.Add(cur);
        return lines;
    }

    public static bool TryToken(string tok, out GlyphRun run)
    {
        switch (tok.ToLowerInvariant())
        {
            case "lmb":         run = new(GlyphKind.Lmb, ""); return true;
            case "lmb_hold":    run = new(GlyphKind.LmbHold, ""); return true;
            case "lmb_release": run = new(GlyphKind.LmbRelease, ""); return true;
            case "rmb":         run = new(GlyphKind.Rmb, ""); return true;
            case "rmb_hold":    run = new(GlyphKind.RmbHold, ""); return true;
            case "rmb_release": run = new(GlyphKind.RmbRelease, ""); return true;
            case "mouse":       run = new(GlyphKind.Mouse, ""); return true;
            case "shift":       run = new(GlyphKind.Key, "Shift"); return true;
            case "space":       run = new(GlyphKind.Key, "Space"); return true;
            case "f":           run = new(GlyphKind.Key, "F"); return true;
            case "1": case "2": case "3": case "4": case "5":
                                run = new(GlyphKind.Key, tok); return true;
            case "left":        run = new(GlyphKind.ArrowLeft, ""); return true;
            case "right":       run = new(GlyphKind.ArrowRight, ""); return true;
            case "up":          run = new(GlyphKind.ArrowUp, ""); return true;
            case "down":        run = new(GlyphKind.ArrowDown, ""); return true;
        }
        run = default;
        return false;
    }

    // ── layout ─────────────────────────────────────────────────────────────────

    public static float LineHeight(SpriteFont font) => font.LineSpacing;

    public static float RunWidth(SpriteFont font, GlyphRun r, float h) => r.Kind switch
    {
        GlyphKind.Text => font.MeasureString(r.Label).X,
        GlyphKind.Key  => KeyWidth(font, r.Label, h),
        GlyphKind.Mouse => h * 1.25f,
        GlyphKind.LmbRelease or GlyphKind.RmbRelease => h * 1.0f,
        GlyphKind.ArrowLeft or GlyphKind.ArrowRight or GlyphKind.ArrowUp or GlyphKind.ArrowDown => h,
        _ => h * 0.66f + 4f,
    };

    public static float LineWidth(SpriteFont font, List<GlyphRun> line)
    {
        float w = 0f, h = LineHeight(font);
        foreach (var r in line) w += RunWidth(font, r, h);
        return w;
    }

    private static float KeyWidth(SpriteFont font, string label, float h)
        => MathF.Max(h, font.MeasureString(label).X * KeyLabelScale + 8f);

    // Draws one line with its top-left at `pos` (whole pixels), everything scaled by alpha.
    public static void DrawLine(DrawContext ctx, SpriteFont font, List<GlyphRun> line, Vector2 pos, float alpha)
    {
        float h = LineHeight(font), x = MathF.Round(pos.X), y = MathF.Round(pos.Y);
        foreach (var r in line)
        {
            DrawRun(ctx, font, r, new Vector2(x, y), h, alpha);
            x += RunWidth(font, r, h);
        }
    }

    public static void DrawRun(DrawContext ctx, SpriteFont font, GlyphRun r, Vector2 pos, float h, float alpha)
    {
        switch (r.Kind)
        {
            case GlyphKind.Text:
                ctx.SpriteBatch.DrawString(font, r.Label, pos + new Vector2(1, 1), Color.Black * alpha);
                ctx.SpriteBatch.DrawString(font, r.Label, pos, Ink * alpha);
                break;
            case GlyphKind.Key: DrawKeycap(ctx, font, r.Label, pos, h, alpha, false); break;
            case GlyphKind.Lmb:        DrawMouse(ctx, pos, h, alpha, true, false); break;
            case GlyphKind.Rmb:        DrawMouse(ctx, pos, h, alpha, false, true); break;
            case GlyphKind.LmbHold:    DrawMouse(ctx, pos, h, alpha, true, false, held: true); break;
            case GlyphKind.RmbHold:    DrawMouse(ctx, pos, h, alpha, false, true, held: true); break;
            case GlyphKind.LmbRelease: DrawMouse(ctx, pos, h, alpha, false, false, tick: true); break;
            case GlyphKind.RmbRelease: DrawMouse(ctx, pos, h, alpha, false, false, tick: true); break;
            case GlyphKind.Mouse:      DrawMouse(ctx, pos, h, alpha, false, false, arrows: true); break;
            case GlyphKind.ArrowLeft:  DrawArrowKey(ctx, pos, h, alpha, new Vector2(-1, 0)); break;
            case GlyphKind.ArrowRight: DrawArrowKey(ctx, pos, h, alpha, new Vector2(1, 0)); break;
            case GlyphKind.ArrowUp:    DrawArrowKey(ctx, pos, h, alpha, new Vector2(0, -1)); break;
            case GlyphKind.ArrowDown:  DrawArrowKey(ctx, pos, h, alpha, new Vector2(0, 1)); break;
        }
    }

    // ── icon shapes ────────────────────────────────────────────────────────────

    private static void Frame(DrawContext ctx, Vector2 tl, Vector2 size, Color border, Color fill)
    {
        ctx.Box(tl, size, border);
        ctx.Box(tl + new Vector2(1, 1), size - new Vector2(2, 2), fill);
    }

    // Mouse body with optional filled button, hold bar, release tick, motion arrows.
    // `leftLit`/`rightLit` fill that button. The icon fits inside a box of height h.
    public static void DrawMouse(DrawContext ctx, Vector2 pos, float h, float alpha,
                                 bool leftLit, bool rightLit, bool held = false,
                                 bool tick = false, bool arrows = false)
    {
        float bw = MathF.Round(h * 0.62f);
        float bh = MathF.Round(held ? h * 0.78f : h * 0.92f);
        float bx = arrows ? MathF.Round((h * 1.25f - bw) * 0.5f) : 1f;
        var tl = new Vector2(pos.X + bx, pos.Y + 1f);
        var body = new Vector2(bw, bh);
        ctx.Box(tl + new Vector2(1, 1), body, Color.Black * (0.55f * alpha));
        Frame(ctx, tl, body, Ink * alpha, new Color(30, 28, 36) * alpha);

        float half = MathF.Floor(bw / 2f);
        float btnH = MathF.Round(bh * 0.42f);
        if (leftLit)  ctx.Box(tl + new Vector2(1, 1), new Vector2(half - 1, btnH), Lit * alpha);
        if (rightLit) ctx.Box(tl + new Vector2(half + 1, 1), new Vector2(bw - half - 2, btnH), Lit * alpha);
        ctx.Box(tl + new Vector2(half, 1), new Vector2(1, btnH + 1), Ink * alpha);              // seam
        ctx.Box(tl + new Vector2(1, btnH + 1), new Vector2(bw - 2, 1), Ink * (0.8f * alpha));   // under buttons
        if (tick)
        {
            // Upward tick beside the mouse: the button comes back up.
            float tx = tl.X + bw + 4f, ty = tl.Y + bh * 0.5f;
            var c = Lit * alpha;
            ctx.Line(new Vector2(tx, ty + 5), new Vector2(tx, ty - 4), c, 2f);
            ctx.Line(new Vector2(tx - 4, ty), new Vector2(tx, ty - 4), c, 2f);
            ctx.Line(new Vector2(tx + 4, ty), new Vector2(tx, ty - 4), c, 2f);
        }
        if (held)
            ctx.Box(new Vector2(tl.X - 1, pos.Y + h - 3f), new Vector2(bw + 2, 3), Lit * alpha);   // button stays down
        if (arrows)
        {
            float cy = tl.Y + bh * 0.62f;
            var c = Ink * alpha;
            float lx = tl.X - 2f, rx = tl.X + bw + 2f;
            ctx.Line(new Vector2(lx, cy), new Vector2(lx - 4, cy), c, 1f);
            ctx.Line(new Vector2(lx - 4, cy), new Vector2(lx - 1, cy - 3), c, 1f);
            ctx.Line(new Vector2(lx - 4, cy), new Vector2(lx - 1, cy + 3), c, 1f);
            ctx.Line(new Vector2(rx, cy), new Vector2(rx + 4, cy), c, 1f);
            ctx.Line(new Vector2(rx + 4, cy), new Vector2(rx + 1, cy - 3), c, 1f);
            ctx.Line(new Vector2(rx + 4, cy), new Vector2(rx + 1, cy + 3), c, 1f);
        }
    }

    public static void DrawKeycap(DrawContext ctx, SpriteFont font, string label, Vector2 pos, float h,
                                  float alpha, bool lit)
    {
        float w = KeyWidth(font, label, h);
        var tl = new Vector2(pos.X + 1f, pos.Y + 1f);
        var size = new Vector2(w - 2f, h - 2f);
        ctx.Box(tl + new Vector2(1, 1), size, Color.Black * (0.55f * alpha));
        Frame(ctx, tl, size, (lit ? Lit : Ink) * alpha, (lit ? new Color(150, 98, 30) : KeyFill) * alpha);
        var ls = font.MeasureString(label) * KeyLabelScale;
        var lp = new Vector2(MathF.Round(tl.X + (size.X - ls.X) * 0.5f), MathF.Round(tl.Y + (size.Y - ls.Y) * 0.5f));
        ctx.SpriteBatch.DrawString(font, label, lp, (lit ? Color.White : Ink) * alpha, 0f, Vector2.Zero,
                                   KeyLabelScale, SpriteEffects.None, 0f);
    }

    private static void DrawArrowKey(DrawContext ctx, Vector2 pos, float h, float alpha, Vector2 dir)
    {
        var tl = new Vector2(pos.X + 1f, pos.Y + 1f);
        var size = new Vector2(h - 2f, h - 2f);
        ctx.Box(tl + new Vector2(1, 1), size, Color.Black * (0.55f * alpha));
        Frame(ctx, tl, size, Ink * alpha, KeyFill * alpha);
        var c = tl + size * 0.5f;
        var perp = new Vector2(-dir.Y, dir.X);
        float s = h * 0.22f;
        var tip = c + dir * s;
        var col = Ink * alpha;
        ctx.Line(c - dir * s, tip, col, 2f);
        ctx.Line(tip, tip - dir * s * 0.9f + perp * s * 0.9f, col, 2f);
        ctx.Line(tip, tip - dir * s * 0.9f - perp * s * 0.9f, col, 2f);
    }
}
