using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Thin wrapper around SpriteBatch + the 1×1 pixel texture. THE primitive API for
// immediate world/screen-space draws (line, box, rect, ring, disc) — nothing else in
// the codebase should be doing SpriteBatch.Draw(pixel, …) transform math by hand.
// Sim-side code never sees this class: it emits shapes into a TelegraphList, which
// Drawing/TelegraphRenderer draws through here. Stateless — SpriteBatch.Begin/End is
// owned by Game1.
public sealed class DrawContext
{
    public readonly SpriteBatch SpriteBatch;
    public readonly Texture2D   Pixel;

    public DrawContext(SpriteBatch sb, Texture2D pixel)
    {
        SpriteBatch = sb;
        Pixel       = pixel;
    }

    // Segment a→b; the thickness straddles the segment (origin at the texel centre,
    // quad centred on the midpoint), so a thick line sits ON its endpoints rather
    // than hanging off one side of them.
    public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1f)
    {
        var edge = b - a;
        float len = edge.Length();
        if (len < 1e-4f) return;
        float angle = MathF.Atan2(edge.Y, edge.X);
        var mid = (a + b) * 0.5f;
        SpriteBatch.Draw(Pixel, mid, null, color, angle, new Vector2(0.5f, 0.5f),
            new Vector2(len, MathF.Max(thickness, 1f)), SpriteEffects.None, 0f);
    }

    // Axis-aligned filled rect from its top-left corner, snapped to whole pixels.
    // Dashed segment a→b. Used by authoring overlays that draw a DERIVED reference (a hover
    // height computed from the game's tuning) so it cannot be misread as authored geometry:
    // solid lines are things the document owns, dashes are things it is only being shown.
    public void Dashed(Vector2 a, Vector2 b, Color color, float thickness = 1f,
                       float dash = 6f, float gap = 4f)
    {
        Vector2 d = b - a;
        float len = d.Length();
        if (len < 1e-3f || dash <= 0f || gap <= 0f) return;
        Vector2 dir = d / len;
        for (float t = 0f; t < len; t += dash + gap)
            Line(a + dir * t, a + dir * MathF.Min(t + dash, len), color, thickness);
    }

    public void Box(Vector2 topLeft, Vector2 size, Color color)
    {
        var r = new Rectangle((int)topLeft.X, (int)topLeft.Y, (int)size.X, (int)size.Y);
        SpriteBatch.Draw(Pixel, r, color);
    }

    // Axis-aligned filled rect centered on `center`.
    public void Rect(Vector2 center, Vector2 size, Color color)
        => Box(new Vector2(center.X - size.X * 0.5f, center.Y - size.Y * 0.5f), size, color);

    // Rotated filled rect — origin pinned to texel center so rotation is around `center`.
    public void RotatedRect(Vector2 center, Vector2 size, float rotation, Color color)
    {
        SpriteBatch.Draw(Pixel, center, null, color, rotation,
            new Vector2(0.5f, 0.5f), size, SpriteEffects.None, 0f);
    }

    // N-gon outline. Cheap stand-in for a circle when we don't have a real disc draw.
    public void Ring(Vector2 center, float radius, Color color, int segments = 16, float thickness = 1f)
    {
        if (segments < 3) segments = 3;
        float step = MathHelper.TwoPi / segments;
        Vector2 prev = center + new Vector2(radius, 0f);
        for (int i = 1; i <= segments; i++)
        {
            float a = i * step;
            var next = center + new Vector2(MathF.Cos(a) * radius, MathF.Sin(a) * radius);
            Line(prev, next, color, thickness);
            prev = next;
        }
    }

    // A square texture centred on `center`, scaled to `diameter` px — the soft-dot
    // particle draw (ParticleSystem.SoftDot) and anything else that stamps a
    // pre-baked round sprite.
    public void Stamp(Texture2D tex, Vector2 center, float diameter, Color color, float rotation = 0f)
    {
        SpriteBatch.Draw(tex, center, null, color, rotation,
            new Vector2(tex.Width * 0.5f, tex.Height * 0.5f), diameter / tex.Width,
            SpriteEffects.None, 0f);
    }

    // Filled triangle, any winding, rasterized as horizontal spans of the 1×1 pixel inside
    // the open SpriteBatch — so it needs no BasicEffect/DrawUserPrimitives pass and works
    // identically under DesktopGL and KNI. `step` is the span height in the batch's space
    // (world px in the world pass); spans are emitted from the top vertex down and the
    // last one is trimmed to the bottom vertex, so adjacent triangles sharing an edge
    // leave no seam. Cost is ~height/step draws per triangle: fine for figures built from
    // a few dozen triangles (the hand boss), not for terrain.
    public void FillTriangle(Vector2 a, Vector2 b, Vector2 c, Color color, float step = 0.5f)
    {
        // Sort by y: a top, c bottom.
        if (b.Y < a.Y) (a, b) = (b, a);
        if (c.Y < a.Y) (a, c) = (c, a);
        if (c.Y < b.Y) (b, c) = (c, b);
        float h = c.Y - a.Y;
        if (h < 1e-4f || step <= 0f) return;
        // Twice the signed area: degenerate (collinear) triangles draw nothing.
        float cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (MathF.Abs(cross) < 1e-4f) return;
        for (float y0 = a.Y; y0 < c.Y; y0 += step)
        {
            float y1  = MathF.Min(y0 + step, c.Y);
            float ym  = (y0 + y1) * 0.5f;
            // Long edge a→c, and the short edge on this half (a→b above b, b→c below).
            float xl  = a.X + (c.X - a.X) * ((ym - a.Y) / h);
            float xs  = ym < b.Y
                ? (b.Y - a.Y > 1e-4f ? a.X + (b.X - a.X) * ((ym - a.Y) / (b.Y - a.Y)) : b.X)
                : (c.Y - b.Y > 1e-4f ? b.X + (c.X - b.X) * ((ym - b.Y) / (c.Y - b.Y)) : b.X);
            float x0 = MathF.Min(xl, xs), x1 = MathF.Max(xl, xs);
            if (x1 - x0 < 1e-3f) continue;
            SpriteBatch.Draw(Pixel, new Vector2(x0, y0), null, color, 0f, Vector2.Zero,
                new Vector2(x1 - x0, y1 - y0), SpriteEffects.None, 0f);
        }
    }

    // "Filled disc" — actually a rotated square of the same diameter. At particle sizes
    // (≤8 px) a square reads as a chunky disc and stays cheap. For larger shapes use Ring
    // instead (or FillTriangle fans).
    public void Disc(Vector2 center, float radius, Color color)
    {
        RotatedRect(center, new Vector2(radius * 2f, radius * 2f), 0f, color);
    }
}
