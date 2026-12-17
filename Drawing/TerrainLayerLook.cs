using System;
using Microsoft.Xna.Framework;

namespace MTile;

// How the -1 (background, trunks) and +1 (foreground, leaves) block layers are drawn and
// lit (Plans/TODO_GROUP_D_PLAN.md §2.7). Every tuning number for the two layers lives
// here; ChunkRenderer and TerrainLightField read them. Pure colour maths, no graphics
// device, so the rules can be tested headlessly. Render-only.
//
// Readability is the constraint behind the numbers: a character standing in front of a
// trunk and behind leaves. Measured offline with the real wood / leaf textures and the
// rabbit and badger skins (same blend maths as the renderer): the canopy, not the trunk,
// decides how well a figure reads there. A darker trunk helps the shipped mid-tone skins
// and a lighter one barely helps a near-black figure, so the trunk keeps the plan's 0.74
// and the painted canopy is drawn at 0.85 of its texture alpha, which lifted the figure's
// contrast at that spot by about a third.
public static class TerrainLayerLook
{
    // ---- -1 background -------------------------------------------------------------
    // Fill brightness of a background tile, as a fraction of the same tile on z = 0.
    public const float BackBrightness = 0.74f;
    // Share of the colour pulled toward a flat grey of the material's mean luminance.
    // On a painted material this is a translucent veil over the fill, so it also lowers
    // the grain contrast, which is what pushes it back.
    public const float BackDesaturate = 0.25f;
    // Cool cast mixed into that grey, so the back layer recedes against warm play rock.
    public static readonly Color BackHazeTint = new(150, 160, 178);
    public const float BackHazeCool = 0.25f;
    // Contour and seam ink on the background, as a share of the z = 0 alpha.
    public const float BackLineAlpha = 0.70f;

    // ---- +1 foreground -------------------------------------------------------------
    // Opacity of a foreground tile whose material has no alpha texture of its own (no
    // painted skin, the flat palette fallback, a sprout). A painted leaf is see-through
    // through its own texture, scaled by FrontPaintedAlpha.
    public const float FrontFlatAlpha    = 0.62f;
    public const float FrontPaintedAlpha = 0.85f;
    // Ink on the canopy, as a share of the z = 0 alpha: seams, pooled pigment, contour
    // strokes and corner arcs. Interior grid seams are skipped on +1 foliage (players
    // pass behind leaves and don't need tile-grid lines drawn across canopies).
    public const float FrontSeamScale = 0f;
    public const float FrontPoolScale = 0.38f;
    public const float FrontLineScale = 0.35f;

    // ---- light ---------------------------------------------------------------------
    // Sky light kept per foreground (leaf) cell above a cell: a crown casts soft shade.
    // A trunk above caps it at TrunkShade instead, however tall: a trunk is a thin pole,
    // not a roof, so it casts almost none.
    public const float LeafShade  = 0.95f;
    public const float TrunkShade = 0.99f;
    // However thick the canopy, its shade never darkens below this. The shade only
    // multiplies tile fills; it never enters the light values BackWallRenderer reads.
    public const float CanopyFloor = 0.78f;
    // Horizontal blur radius of the shade, in cells, so a crown's shadow has soft sides.
    public const int CanopyBlur = 2;

    // Damage darkening that keeps the colour's alpha: a damaged leaf darkens but never
    // turns more opaque (Color.Lerp toward Black would raise alpha).
    public static Color Darken(Color c, float amount)
    {
        float k = 1f - MathHelper.Clamp(amount, 0f, 1f);
        return new Color((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k), c.A);
    }

    // Opaque colour → premultiplied colour at opacity `alpha`.
    public static Color Translucent(Color c, float alpha) => c * alpha;

    // Background tint for a flat (unpainted) colour: dimmed, then pulled toward its own
    // cool-hazed grey. Alpha is kept.
    public static Color BackTint(Color c)
    {
        var g = HazeGrey(c);
        var v = c.ToVector3() * BackBrightness;
        var mixed = Vector3.Lerp(v, g.ToVector3() * BackBrightness, BackDesaturate);
        var r = new Color(mixed.X, mixed.Y, mixed.Z);
        r.A = c.A;   // a premultiplied input stays premultiplied: its grey is scaled too
        return r;
    }

    // The grey a background colour is hazed toward: its luminance, with a cool cast.
    public static Color HazeGrey(Color c)
    {
        float lum = (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;
        var grey = new Vector3(lum);
        var tint = BackHazeTint.ToVector3();
        float tintLum = 0.299f * tint.X + 0.587f * tint.Y + 0.114f * tint.Z;
        // Same luminance, hue nudged toward the cool tint.
        var cool = tint * (lum / Math.Max(tintLum, 1e-4f));
        var v = Vector3.Lerp(grey, cool, BackHazeCool);
        return new Color(Math.Min(v.X, 1f), Math.Min(v.Y, 1f), Math.Min(v.Z, 1f));
    }

    // Final fill colour of a layer tile, from its lit opaque colour: damage first, then
    // the layer's look, translucency last. `ownAlpha`: the material's texture carries its
    // own alpha (a painted leaf), so the flat-alpha fallback does not apply.
    public static Color Fill(Color lit, float damageFrac, float damageDarkness, TileZLayer z, bool ownAlpha)
    {
        var c = damageFrac > 0f ? Darken(lit, damageFrac * damageDarkness) : lit;
        return z switch
        {
            TileZLayer.Background => c,   // the caller tints (flat) or veils (painted)
            TileZLayer.Foreground => Translucent(c, ownAlpha ? FrontPaintedAlpha : FrontFlatAlpha),
            _                     => c,
        };
    }

    // Overlay marks drawn on a layer (sprout volumes, ghosts, ownership rings): pushed back
    // on -1, see-through on +1.
    public static Color Mark(Color c, TileZLayer z) => z switch
    {
        TileZLayer.Background => BackTint(c),
        TileZLayer.Foreground => c * FrontFlatAlpha,
        _                     => c,
    };

    // Scale of every ink mark (seam / pool / contour) on a layer.
    public static float SeamScale(TileZLayer z) => z == TileZLayer.Foreground ? FrontSeamScale : z == TileZLayer.Background ? BackLineAlpha : 1f;
    public static float PoolScale(TileZLayer z) => z == TileZLayer.Foreground ? FrontPoolScale : z == TileZLayer.Background ? BackLineAlpha : 1f;
    public static float LineScale(TileZLayer z) => z == TileZLayer.Foreground ? FrontLineScale : z == TileZLayer.Background ? BackLineAlpha : 1f;
}
