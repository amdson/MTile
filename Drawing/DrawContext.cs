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

    // ── Filled triangles ──────────────────────────────────────────────────────
    // SpriteBatch only draws rotated/scaled quads (no shear), so a triangle is split at
    // the foot of the altitude onto its longest side into two RIGHT triangles, and each
    // is one sprite of a cached right-triangle coverage texture (right angle at texel
    // (0,0), filled where u + v <= 1, edge alpha = analytic coverage so linear sampling
    // gives an anti-aliased hypotenuse). Consequences:
    //   * Runs INSIDE the caller's SpriteBatch Begin/End — same camera transform, blend
    //     state and emission-order layering as every other DrawContext call, and the
    //     same code path on DesktopGL and KNI (plain SpriteBatch.Draw + Texture2D.SetData).
    //   * Winding-agnostic: each half is re-oriented so its quad has positive scale, so
    //     CW and CCW input both draw and SpriteBatch's cull mode never drops one.
    //   * Batched: consecutive triangle draws share one texture, so a FillTriangles
    //     run is a single SpriteBatch batch (two quads per triangle). Interleaving with
    //     Line/Box (the Pixel texture) breaks the batch, so emit a mesh in one call.
    //   * The two halves' shared leg is an exact quad edge (no seam); adjacent mesh
    //     triangles meet on AA edges, so a hairline of what is beneath can show through.
    //     Draw a darker silhouette underneath when that matters.
    // Degenerate (near zero-area) triangles are skipped. The texture is created lazily
    // on first use from SpriteBatch.GraphicsDevice.
    private const int TriTexSize = 128;
    private Texture2D _triTex;

    public void FillTriangle(Vector2 a, Vector2 b, Vector2 c, Color color)
    {
        if (!AltitudeSplit(a, b, c, out var f, out var x, out var y, out var z)) return;
        var tex = TriangleTexture();
        RightTriangle(tex, f, x, z, color);
        RightTriangle(tex, f, y, z, color);
    }

    // Splits triangle abc into right triangles (f, x, z) and (f, y, z), right angle at f:
    // xy is the longest side, z the opposite vertex, f the foot of z's altitude (inside
    // xy, since both angles on the longest side are acute). False when degenerate.
    internal static bool AltitudeSplit(Vector2 a, Vector2 b, Vector2 c,
                                       out Vector2 f, out Vector2 x, out Vector2 y, out Vector2 z)
    {
        float ab = Vector2.DistanceSquared(a, b), bc = Vector2.DistanceSquared(b, c),
              ca = Vector2.DistanceSquared(c, a);
        float len2;
        if (ab >= bc && ab >= ca) { x = a; y = b; z = c; len2 = ab; }
        else if (bc >= ca)        { x = b; y = c; z = a; len2 = bc; }
        else                      { x = c; y = a; z = b; len2 = ca; }
        f = x;
        if (len2 < 1e-8f) return false;
        var xy = y - x;
        f = x + xy * (Vector2.Dot(z - x, xy) / len2);
        return Vector2.DistanceSquared(z, f) >= 1e-6f;   // else collinear
    }

    // `vertices` holds 3 per triangle, all drawn in `color`.
    public void FillTriangles(ReadOnlySpan<Vector2> vertices, Color color)
    {
        for (int i = 0; i + 2 < vertices.Length; i += 3)
            FillTriangle(vertices[i], vertices[i + 1], vertices[i + 2], color);
    }

    // `vertices` holds 3 per triangle; triangle i is drawn in `triangleColors[i]`.
    // Draws min(vertices.Length / 3, triangleColors.Length) triangles, in order.
    public void FillTriangles(ReadOnlySpan<Vector2> vertices, ReadOnlySpan<Color> triangleColors)
    {
        int n = Math.Min(vertices.Length / 3, triangleColors.Length);
        for (int i = 0; i < n; i++)
            FillTriangle(vertices[3 * i], vertices[3 * i + 1], vertices[3 * i + 2], triangleColors[i]);
    }

    // Right angle at p, legs p->a and p->b. Texture u maps to (cos r, sin r) and v to
    // (-sin r, cos r), whose cross product is +1, so the legs are swapped when
    // cross(a - p, b - p) < 0 to keep both scales positive.
    private void RightTriangle(Texture2D tex, Vector2 p, Vector2 a, Vector2 b, Color color)
    {
        var u = a - p;
        var v = b - p;
        if (u.X * v.Y - u.Y * v.X < 0f) (u, v) = (v, u);
        float lu = u.Length(), lv = v.Length();
        if (lu < 1e-4f || lv < 1e-4f) return;
        SpriteBatch.Draw(tex, p, null, color, MathF.Atan2(u.Y, u.X), Vector2.Zero,
            new Vector2(lu / TriTexSize, lv / TriTexSize), SpriteEffects.None, 0f);
    }

    private Texture2D TriangleTexture()
    {
        if (_triTex != null && !_triTex.IsDisposed) return _triTex;
        var data = new Color[TriTexSize * TriTexSize];
        float inv = 1f / MathF.Sqrt(2f);
        for (int j = 0; j < TriTexSize; j++)
        for (int i = 0; i < TriTexSize; i++)
        {
            // Signed distance (texels) from the texel centre to the hypotenuse u + v = 1.
            float d = (TriTexSize - (i + 0.5f) - (j + 0.5f)) * inv;
            float cov = MathHelper.Clamp(0.5f + d, 0f, 1f);
            byte b = (byte)MathF.Round(cov * 255f);
            data[j * TriTexSize + i] = new Color(b, b, b, b);   // premultiplied white
        }
        _triTex = new Texture2D(SpriteBatch.GraphicsDevice, TriTexSize, TriTexSize);
        _triTex.SetData(data);
        return _triTex;
    }

    // "Filled disc" — actually a square of the same diameter: at particle sizes (≤8 px)
    // it reads as a chunky disc and stays cheap. For a real filled circle, fan it with
    // FillTriangles.
    public void Disc(Vector2 center, float radius, Color color)
    {
        RotatedRect(center, new Vector2(radius * 2f, radius * 2f), 0f, color);
    }
}
