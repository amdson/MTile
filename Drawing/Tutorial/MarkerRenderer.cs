using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Draws a stage's TutorialMarkers (Plans/TUTORIAL_PLAN.md §5): a small always-visible rune
// at each marker's position, and — while the local player stands within its radius — the
// marker's text (plus gesture diagram) fading in above it. Render-only: reads the player's
// position, never writes anything the sim sees. Fades and loops run on wall-clock time.
public sealed class MarkerRenderer
{
    // Starting points, tune by feel.
    private const float FadeSeconds   = 0.25f;
    private const float GlyphBobPx    = 1.5f;
    private const float GapAboveGlyph = 46f;   // screen px between the rune and the text block
    private const float PadX = 10f, PadY = 6f, Gap = 10f;
    private const float EdgeMargin    = 8f;

    private static readonly Color Rune = new(255, 206, 120);

    private float[] _fade = Array.Empty<float>();
    private string  _stage;
    private float   _clock;
    private readonly Dictionary<string, List<List<GlyphRun>>> _parsed = new();

    public void Reset() { _fade = Array.Empty<float>(); _stage = null; }

    public void Draw(DrawContext ctx, SpriteFont font, Matrix camTransform, Viewport vp,
                     IReadOnlyList<TutorialMarker> markers, string stageName, Vector2 playerPos, float dt)
    {
        if (markers == null || markers.Count == 0) return;
        dt = MathHelper.Clamp(dt, 0f, 0.1f);
        _clock += dt;
        if (_stage != stageName || _fade.Length != markers.Count)
        {
            _stage = stageName;
            _fade = new float[markers.Count];
            _parsed.Clear();
        }

        for (int i = 0; i < markers.Count; i++)
        {
            var m = markers[i];
            float r = m.RadiusTiles * Chunk.TileSize;
            bool near = Vector2.DistanceSquared(playerPos, m.Position) <= r * r;
            float step = dt / FadeSeconds;
            _fade[i] = MathHelper.Clamp(_fade[i] + (near ? step : -step), 0f, 1f);

            var anchor = Vector2.Transform(m.Position, camTransform);
            if (anchor.X < -200f || anchor.X > vp.Width + 200f || anchor.Y < -200f || anchor.Y > vp.Height + 200f)
                continue;
            DrawRune(ctx, anchor, _clock + i * 0.7f, _fade[i]);
            float e = _fade[i] * _fade[i] * (3f - 2f * _fade[i]);   // smoothstep
            if (e > 0.01f) DrawBlock(ctx, font, vp, m, anchor, e);
        }
    }

    // A soft glowing carved mark: dim halo, rune strokes, pulsing; brighter when its text is up.
    private static void DrawRune(DrawContext ctx, Vector2 p, float time, float fade)
    {
        p = new Vector2(MathF.Round(p.X), MathF.Round(p.Y + MathF.Sin(time * 2f) * GlyphBobPx));
        float pulse = 0.5f + 0.5f * MathF.Sin(time * 2.4f);
        float a = 0.55f + 0.3f * pulse + 0.15f * fade;
        ctx.Disc(p, 9f, Rune * (0.10f + 0.07f * pulse));
        ctx.Disc(p, 6f, Rune * (0.12f + 0.08f * pulse));
        ctx.Ring(p, 6f, Color.Black * 0.6f, 10, 3f);
        ctx.Ring(p, 6f, Rune * a, 10, 1f);
        ctx.Line(p + new Vector2(0, -4), p + new Vector2(0, 4), Rune * a, 1f);
        ctx.Line(p + new Vector2(0, -1), p + new Vector2(3, -3), Rune * a, 1f);
        ctx.Line(p + new Vector2(0, 1), p + new Vector2(-3, 3), Rune * a, 1f);
    }

    private void DrawBlock(DrawContext ctx, SpriteFont font, Viewport vp, TutorialMarker m, Vector2 anchor, float e)
    {
        if (!_parsed.TryGetValue(m.Text ?? "", out var lines))
            _parsed[m.Text ?? ""] = lines = InputGlyphs.Parse(m.Text);

        float lh = InputGlyphs.LineHeight(font) + 2f;
        float textW = 0f;
        foreach (var l in lines) textW = MathF.Max(textW, InputGlyphs.LineWidth(font, l));
        float textH = lh * lines.Count;

        bool diagram = m.Gesture != TutorialGesture.None;
        var dsz = diagram ? GestureDiagram.PanelSize : Vector2.Zero;
        float w = PadX * 2f + textW + (diagram ? Gap + dsz.X : 0f);
        float h = PadY * 2f + MathF.Max(textH, dsz.Y);

        // Centred above the rune, rising slightly as it fades in; clamped on screen.
        float x = anchor.X - w * 0.5f;
        float y = anchor.Y - GapAboveGlyph - h - (1f - e) * 6f;
        x = MathHelper.Clamp(x, EdgeMargin, MathF.Max(EdgeMargin, vp.Width - w - EdgeMargin));
        y = MathHelper.Clamp(y, EdgeMargin, MathF.Max(EdgeMargin, vp.Height - h - EdgeMargin));
        x = MathF.Round(x); y = MathF.Round(y);

        // Soft dark backing: stacked translucent boxes grow a feathered edge.
        ctx.Box(new Vector2(x - 4, y - 4), new Vector2(w + 8, h + 8), Color.Black * (0.18f * e));
        ctx.Box(new Vector2(x - 2, y - 2), new Vector2(w + 4, h + 4), Color.Black * (0.28f * e));
        ctx.Box(new Vector2(x, y), new Vector2(w, h), new Color(12, 10, 18) * (0.82f * e));
        ctx.Box(new Vector2(x, y), new Vector2(w, 1), Rune * (0.35f * e));
        ctx.Box(new Vector2(x, y + h - 1), new Vector2(w, 1), Rune * (0.35f * e));

        float ty = y + PadY + (MathF.Max(textH, dsz.Y) - textH) * 0.5f;
        for (int i = 0; i < lines.Count; i++)
        {
            float lw = InputGlyphs.LineWidth(font, lines[i]);
            InputGlyphs.DrawLine(ctx, font, lines[i], new Vector2(x + PadX + (textW - lw) * 0.5f, ty + i * lh), e);
        }
        if (diagram)
            GestureDiagram.Draw(ctx, font, m.Gesture, new Vector2(x + PadX + textW + Gap, y + PadY), _clock, e);
    }
}
