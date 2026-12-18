using System;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Block-eater heart and spreading vine cracks. ThornRenderer draws surface
// spikes and their damage directly from triangles.
//
// Straight-alpha PNGs loaded via Texture2D.FromStream are premultiplied in place
// (same convention as GrassTuftSheet) so SpriteBatch's default AlphaBlend renders
// identically and halo-free on DesktopGL and KNI/WebGL. Render-only.
public sealed class ThornArt
{
    // ── Interior vine-crack atlas (640 x 384) ──────────────────────────────────
    public const int CrackCell           = 64;
    public const int CrackStages         = 10;   // columns 0..9 (strictly accreting)
    public const int CrackEdgeVariants   = 4;    // rows 0..3: directional entry from bottom
    public const int CrackRadialVariants = 2;    // rows 4..5: center-burst (hearts / omni)

    // Legacy surface atlas layout retained for the art generator and asset tests.
    public const int SurfaceSlot       = 128;
    public const int SurfaceBaseY      = 121;    // block surface contact line inside 128px slot
    public const int ClumpStart        = 0;
    public const int ClumpCount        = 5;
    public const int RunnerStart       = 5;
    public const int RunnerCount       = 2;
    public const int SproutStart       = 7;
    public const int SproutCount       = 2;
    public const int SeedCrownStart    = 9;
    public const int SeedCrownCount    = 2;

    public Texture2D CrackBase     { get; }
    public Texture2D CrackAccent   { get; }
    public Texture2D HeartBase     { get; }
    public Texture2D HeartAccent   { get; }

    public bool HasCracks  => CrackBase != null && CrackAccent != null;
    public bool HasHeart   => HeartBase != null && HeartAccent != null;

    private ThornArt(Texture2D crackBase, Texture2D crackAccent,
                     Texture2D heartBase, Texture2D heartAccent)
    {
        CrackBase     = crackBase;
        CrackAccent   = crackAccent;
        HeartBase     = heartBase;
        HeartAccent   = heartAccent;
    }

    public static Rectangle CrackSource(int variant, int stage)
        => new(stage * CrackCell, variant * CrackCell, CrackCell, CrackCell);

    public static Rectangle SurfaceSource(int slot)
        => new(slot * SurfaceSlot, 0, SurfaceSlot, SurfaceSlot);

    // Load whichever pairs are present under Assets/. Returns null if none exist.
    public static ThornArt Load(GraphicsDevice device, Func<string, Stream> open)
    {
        var cb = LoadPremul(device, open, "thorn_cracks_base.png");
        var ca = LoadPremul(device, open, "thorn_cracks_accent.png");
        var hb = LoadPremul(device, open, "eater_heart_base.png");
        var ha = LoadPremul(device, open, "eater_heart_accent.png");
        if (cb == null && hb == null) return null;
        return new ThornArt(cb, ca, hb, ha);
    }

    private static Texture2D LoadPremul(GraphicsDevice device, Func<string, Stream> open, string file)
    {
        try
        {
            using var stream = open(file);
            if (stream == null) return null;
            var tex = Texture2D.FromStream(device, stream);
            Premultiply(tex);
            return tex;
        }
        catch (Exception) { return null; }
    }

    private static void Premultiply(Texture2D tex)
    {
        var px = new Color[tex.Width * tex.Height];
        tex.GetData(px);
        for (int i = 0; i < px.Length; i++)
            px[i] = Color.FromNonPremultiplied(px[i].R, px[i].G, px[i].B, px[i].A);
        tex.SetData(px);
    }

    // Draw a sprite frame pivoted at `pivotLocal` (in unflipped source texels) onto
    // `pivotWorld` with rotation and optional horizontal mirror. Keeps SpriteBatch's
    // origin at Vector2.Zero and places the top-left corner by hand (same cross-host
    // invariant as SheetBatch.Draw) so DesktopGL and KNI/WebGL flip identically.
    public static void DrawAnchored(SpriteBatch sb, Texture2D tex, Rectangle src,
                                    Vector2 pivotWorld, Vector2 pivotLocal,
                                    float rotation, Vector2 scale, bool flipX, Color color)
    {
        float lx = (flipX ? pivotLocal.X - src.Width : -pivotLocal.X) * scale.X;
        float ly = -pivotLocal.Y * scale.Y;
        float c = MathF.Cos(rotation), s = MathF.Sin(rotation);
        var pos = pivotWorld + new Vector2(lx * c - ly * s, lx * s + ly * c);
        sb.Draw(tex, pos, src, color, rotation, Vector2.Zero, scale,
                flipX ? SpriteEffects.FlipHorizontally : SpriteEffects.None, 0f);
    }
}
