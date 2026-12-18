using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// The ink-and-wash tile look (see TerrainInk). Replaces DrawChunk + the pixel grass
// caps when `Ink` is set. Same inputs as the classic look — palette, variation, light
// field, damage, charge — drawn differently:
//   - fills are a continuous watercolour wash with no gutter;
//   - interior seams are thin, broken, wobbly ink lines in a darker shade of the tile;
//   - the silhouette is a sepia ink contour with pigment pooled inside it;
//   - convex corners are rounded (the fill is cut in wash-texel rows, the arc stroke
//     hides the steps), so a block stops reading as a voxel;
//   - grassed tops are a green wash bleeding down into the dirt, under drawn tufts.
public sealed partial class ChunkRenderer
{
    // Null → the classic pixel look.
    public TerrainInk Ink;
    // Drawn grass tufts for the ink look; null → wash band only.
    public GrassTuftSheet GrassTufts;

    // Palette pulled this far toward its own grey: the characters are muted washes, and
    // full-saturation ground shouts over them.
    private const float InkDesaturate = 0.22f;
    // Contour ink: the material pulled most of the way to a warm sepia (the character
    // line colour), never pure black.
    private static readonly Color InkSepia = new(58, 40, 30);
    private const float InkSepiaAmount = 0.72f;
    private const float InkLineAlpha   = 0.92f;
    // Interior seam: the tile's own colour pulled toward black, drawn translucent.
    private const float SeamDarkness = 0.45f;
    private const float SeamAlpha    = 0.55f;
    // Softened interior seam scales: natural blended boundaries let the texture feather
    // shine through; same-material Stone seams calm down so cliffs read as cohesive rock.
    private const float BlendedSeamScale = 0.28f;
    private const float StoneSeamScale   = 0.52f;
    // Mild boundary feathering: 4 organic 8-texel segments along a shared 32-texel edge.
    // Each segment feathers 3..5 wash texels inward from the seam in 3 soft alpha steps.
    private const int BlendSegments  = 4;
    private const int BlendSegTexels = TerrainInk.WashTexels / BlendSegments;   // 8
    private static readonly float[] BlendStepAlpha = { 0.42f, 0.24f, 0.11f };
    // Pigment pooled inside an exposed edge; weaker on tops, stronger on undersides.
    private const float PoolDarkness = 0.55f;
    private const float PoolAlpha    = 0.36f;
    private static readonly float[] PoolSideScale = { 0.45f, 1f, 1.3f, 1f };   // top, right, bottom, left
    // Grassed top: this many wash rows of solid turf colour, then a fade into the dirt.
    private const int TurfRows = 7, TurfFadeRows = 6;
    private static readonly Color TurfWash = new(126, 146, 86);
    private static readonly Color TurfInk  = new(52, 60, 32);

    private const float WashScale = Chunk.TileSize / (float)TerrainInk.WashTexels;
    private const float InkScale  = Chunk.TileSize / (float)TerrainInk.InkTexels;

    // Side s: 0 top, 1 right, 2 bottom, 3 left (quarter turns clockwise from top).
    // Corner c: 0 TL, 1 TR, 2 BR, 3 BL — between side (c+3)%4 and side c.
    private static readonly int[] SideBit = { EdgeTop, EdgeRight, EdgeBottom, EdgeLeft };
    // Wash texels cut from a row's end by a rounded corner, by row from the corner.
    private static readonly int[] CornerInset = BuildCornerInset();

    private static int[] BuildCornerInset()
    {
        const int R = TerrainInk.CornerWash;
        var inset = new int[R];
        for (int r = 0; r < R; r++)
        {
            float dy = R - (r + 0.5f);
            inset[r] = (int)MathF.Round(R - MathF.Sqrt(R * R - dy * dy));
        }
        return inset;
    }

    private static bool Rounded(int flags, int corner)
        => (flags & TileCharged) == 0
        && (flags & SideBit[(corner + 3) & 3]) != 0 && (flags & SideBit[corner]) != 0;

    private static Color Desaturate(Color c, float amount)
    {
        float lum = 0.299f * c.R + 0.587f * c.G + 0.114f * c.B;
        return new Color((int)(c.R + (lum - c.R) * amount), (int)(c.G + (lum - c.G) * amount),
                         (int)(c.B + (lum - c.B) * amount), 255);
    }

    private int InkFlags(Chunk chunk, int tx, int ty, int gtx, int gty)
    {
        int flags = 0;
        if (!_light.IsSolid(gtx - 1, gty)) flags |= EdgeLeft;
        if (!_light.IsSolid(gtx, gty - 1)) flags |= EdgeTop;
        if (!_light.IsSolid(gtx + 1, gty)) flags |= EdgeRight;
        if (!_light.IsSolid(gtx, gty + 1)) flags |= EdgeBottom;
        if (chunk.ChargedCount > 0 && (chunk.Flags[tx, ty] & CellFlags.Charged) != 0) flags |= TileCharged;
        return flags;
    }

    // The biome's painted materials (Drawing/TerrainBiome.cs). Null → every material is
    // the neutral wash tinted by its palette colour, with forest turf on dirt.
    public BiomeSkin Skin;

    private bool Painted(TileType type) => Skin != null && Skin.IsPainted(type);
    private Color? CapWash => Skin != null ? Skin.Biome.CapWash : TurfWash;
    private Color CapInk => Skin != null ? Skin.Biome.CapInk : TurfInk;

    // The tile's flat colour × variation × light: palette (desaturated), or a painted
    // material's mean. Seams and pooled pigment are shades of this; an unpainted tile
    // is also filled with it. Damage and charge go on in the fill.
    private Color InkTileColor(TileType type, int gtx, int gty)
        => Scale(Painted(type) ? Skin.Average(type) : Desaturate(TilePalette.BaseColor(type), InkDesaturate),
                 TileVariation.Brightness(type, gtx, gty) * _light.ShadeAt(gtx, gty));

    // What grows or settles on this tile's top (turf, snow), 0..1: 0 unless it is
    // exposed, uncharged dirt in a biome that has a cap.
    private float InkGrass(TileType type, int gtx, int gty, int flags)
        => type == TileType.Dirt && CapWash != null && (flags & (EdgeTop | TileCharged)) == EdgeTop
            ? _grass.GrowthAt(gtx, gty) : 0f;

    // Natural earthy / geological boundaries that gently feather into one another instead
    // of showing a sharp voxel step. Symmetric; artificial/foliage materials stay crisp.
    public static bool CanBlendBoundary(TileType a, TileType b)
    {
        if (a == b) return false;
        if (a > b) (a, b) = (b, a);
        return (a, b) switch
        {
            (TileType.Stone,       TileType.Dirt)        => true,
            (TileType.Stone,       TileType.Sand)        => true,
            (TileType.Stone,       TileType.Cobblestone) => true,
            (TileType.Stone,       TileType.Gravel)      => true,
            (TileType.Stone,       TileType.Ore)         => true,
            (TileType.Stone,       TileType.Obsidian)    => true,
            (TileType.Dirt,        TileType.Sand)        => true,
            (TileType.Dirt,        TileType.Mud)         => true,
            (TileType.Dirt,        TileType.Gravel)      => true,
            (TileType.Sand,        TileType.Mud)         => true,
            (TileType.Sand,        TileType.Gravel)      => true,
            (TileType.Cobblestone, TileType.Gravel)      => true,
            (TileType.Obsidian,    TileType.Magma)       => true,
            _                                            => false,
        };
    }

    // Interior seam alpha multiplier between two adjacent solid tiles.
    public static float InteriorSeamScale(TileType a, TileType b)
    {
        if (CanBlendBoundary(a, b)) return BlendedSeamScale;
        if (a == TileType.Stone && b == TileType.Stone) return StoneSeamScale;
        return 1f;
    }

    private static bool TryNeighborSolidType(Chunk chunk, ChunkMap chunks, int tx, int ty,
                                             int gtx, int gty, int dx, int dy, out TileType type)
    {
        int ntx = tx + dx, nty = ty + dy;
        if ((uint)ntx < Chunk.Size && (uint)nty < Chunk.Size)
        {
            ref var nt = ref chunk.Tiles[ntx, nty];
            if (!nt.IsSolid) { type = default; return false; }
            type = nt.Type;
            return true;
        }
        int ngx = gtx + dx, ngy = gty + dy;
        if (chunks.GetCellState(ngx, ngy) != TileState.Solid) { type = default; return false; }
        type = chunks.GetCellType(ngx, ngy);
        return true;
    }

    private bool InkWindow(Chunk chunk, out int baseX, out int baseY, out int tx0, out int tx1, out int ty0, out int ty1)
    {
        baseX = chunk.ChunkPos.X * Chunk.Size; baseY = chunk.ChunkPos.Y * Chunk.Size;
        tx0 = Math.Max(0, _visMinX - baseX); tx1 = Math.Min(Chunk.Size - 1, _visMaxX - baseX);
        ty0 = Math.Max(0, _visMinY - baseY); ty1 = Math.Min(Chunk.Size - 1, _visMaxY - baseY);
        return tx0 <= tx1 && ty0 <= ty1;
    }

    // Pass 1: every tile's wash fill. All chunks' fills go down before any stroke, so a
    // seam on a chunk boundary is never painted over by the next chunk.
    private void DrawInkFills(Chunk chunk, ChunkMap chunks)
    {
        if (!InkWindow(chunk, out int baseX, out int baseY, out int tx0, out int tx1, out int ty0, out int ty1)) return;
        const int W = TerrainInk.WashTexels, R = TerrainInk.CornerWash;
        for (int tx = tx0; tx <= tx1; tx++)
            for (int ty = ty0; ty <= ty1; ty++)
            {
                int gtx = baseX + tx, gty = baseY + ty;
                if (!PrepareCell(chunks, chunk, tx, ty, gtx, gty)) continue;
                var type = chunk.Tiles[tx, ty].Type;
                int flags = InkFlags(chunk, tx, ty, gtx, gty);
                // A painted material carries its own colour, so its tint is just the
                // brightness; everything else is the neutral wash tinted to its colour.
                bool painted = Painted(type);
                float shade = _light.ShadeAt(gtx, gty);
                float bright = TileVariation.Brightness(type, gtx, gty) * shade;
                var color = painted ? Scale(Color.White, bright) : InkTileColor(type, gtx, gty);
                float rawDmg = chunk.DamagedCount > 0 ? chunk.DamageMid[tx, ty] : 0f;
                float dmgFrac = rawDmg > 0f ? MathF.Min(rawDmg / chunks.MaxHPFor(gtx, gty, type), 1f) : 0f;
                if (dmgFrac > 0f) color = Color.Lerp(color, Color.Black, dmgFrac * DamageDarkness);
                bool charged = (flags & TileCharged) != 0;
                if (charged && !painted) color = Color.Lerp(color, Color.White, ChargeTint);

                float grass = InkGrass(type, gtx, gty, flags);
                var turf = grass > 0f ? Scale(CapWash.Value, bright) : default;

                bool tl = Rounded(flags, 0), tr = Rounded(flags, 1), br = Rounded(flags, 2), bl = Rounded(flags, 3);
                int top = tl || tr ? R : 0, bot = bl || br ? R : 0;
                // With a skin the whole pass stays on its atlas; `wash` is the neutral
                // slot the cap and the charge veil are cut from.
                var tex  = Skin != null ? Skin.Texture : Ink.Texture;
                var src  = Skin != null ? Skin.Source(type, gtx, gty) : TerrainInk.WashSource(gtx, gty);
                var wash = Skin != null ? Skin.NeutralSource(gtx, gty) : src;
                float x = gtx * Chunk.TileSize, y = gty * Chunk.TileSize;

                // 1. Base material wash fill (clipped to rounded convex corners).
                for (int r = 0; r < top; r++)
                {
                    int l = tl ? CornerInset[r] : 0, rr = tr ? CornerInset[r] : 0;
                    WashStrip(tex, src, x, y, l, r, W - l - rr, 1, color);
                }
                WashStrip(tex, src, x, y, 0, top, W, W - top - bot, color);
                for (int r = 0; r < bot; r++)
                {
                    int l = bl ? CornerInset[r] : 0, rr = br ? CornerInset[r] : 0;
                    WashStrip(tex, src, x, y, l, W - 1 - r, W - l - rr, 1, color);
                }

                // 2. Mild feathered material boundary blend along shared natural transitions.
                if (!charged)
                    DrawBoundaryBlends(chunk, chunks, tex, tx, ty, gtx, gty, type, flags, x, y, shade, dmgFrac);

                // 3. Grass / snow turf cap laid cleanly over the top rows (above side blends).
                if (grass > 0f)
                {
                    int capRows = TurfRows + TurfFadeRows;
                    for (int r = 0; r < capRows; r++)
                    {
                        int l  = tl && r < R ? CornerInset[r] : 0;
                        int rr = tr && r < R ? CornerInset[r] : 0;
                        float w = (r < TurfRows ? 1f : 1f - (r - TurfRows + 1) / (float)(TurfFadeRows + 1)) * grass;
                        if (w > 0f) WashStrip(tex, wash, x, y, l, r, W - l - rr, 1, turf * w);
                    }
                }

                // 4. A tint can only darken a painted tile, so its charge is a white veil.
                if (charged && painted) WashStrip(tex, wash, x, y, 0, 0, W, W, Color.White * ChargeTint);
            }
    }

    // Mild organic boundary feathering across cardinal natural transitions (Stone/Dirt,
    // Dirt/Sand, etc.), staying on the active single atlas with zero shaders.
    // Because rounded corners require BOTH adjacent faces to be open air, any solid-neighbour
    // side is at least W - CornerWash = 23 texels from any rounded corner, so blend strips
    // (depth <= 5 wash texels) never poke past a convex corner.
    private void DrawBoundaryBlends(Chunk chunk, ChunkMap chunks, Texture2D tex,
                                    int tx, int ty, int gtx, int gty, TileType type, int flags,
                                    float x, float y, float shade, float dmgFrac)
    {
        for (int s = 0; s < 4; s++)
        {
            if ((flags & SideBit[s]) != 0) continue;
            int dx = s == 1 ? 1 : s == 3 ? -1 : 0;
            int dy = s == 2 ? 1 : s == 0 ? -1 : 0;
            if (!TryNeighborSolidType(chunk, chunks, tx, ty, gtx, gty, dx, dy, out var nType)) continue;
            if (!CanBlendBoundary(type, nType)) continue;

            // Sample the neighbour's continuous world-space texture at THIS tile's coords
            // (gtx, gty), lit and darkened identically to this tile so shading stays seamless.
            bool nPainted = Painted(nType);
            float nBright = TileVariation.Brightness(nType, gtx, gty) * shade;
            var nColor = nPainted
                ? Scale(Color.White, nBright)
                : Scale(Desaturate(TilePalette.BaseColor(nType), InkDesaturate), nBright);
            if (dmgFrac > 0f) nColor = Color.Lerp(nColor, Color.Black, dmgFrac * DamageDarkness);
            var nSrc = Skin != null ? Skin.Source(nType, gtx, gty) : TerrainInk.WashSource(gtx, gty);

            DrawFeatheredSide(tex, nSrc, x, y, gtx, gty, s, nColor);
        }
    }

    private void DrawFeatheredSide(Texture2D tex, Rectangle nSrc, float x, float y,
                                   int gtx, int gty, int side, Color nColor)
    {
        const int W = TerrainInk.WashTexels;
        uint h = TerrainInk.Hash(gtx, gty, unchecked(0xB1E4D000u ^ ((uint)side * 0x9E3779B9u)));
        Color c0 = nColor * BlendStepAlpha[0];
        Color c1 = nColor * BlendStepAlpha[1];
        Color c2 = nColor * BlendStepAlpha[2];

        if (side == 0 || side == 2)
        {
            // Horizontal shared edge (top or bottom).
            int y0 = side == 0 ? 0 : W - 1;
            WashStrip(tex, nSrc, x, y, 0, y0, W, 1, c0);
            for (int seg = 0; seg < BlendSegments; seg++)
            {
                int sx = seg * BlendSegTexels;
                uint bits = (h >> (seg * 4)) & 0xFu;
                int midDepth = 1 + (int)(bits & 1u);
                int farDepth = 1 + (int)((bits >> 1) & 1u);
                if (side == 0)
                {
                    WashStrip(tex, nSrc, x, y, sx, 1, BlendSegTexels, midDepth, c1);
                    WashStrip(tex, nSrc, x, y, sx, 1 + midDepth, BlendSegTexels, farDepth, c2);
                }
                else
                {
                    WashStrip(tex, nSrc, x, y, sx, W - 1 - midDepth, BlendSegTexels, midDepth, c1);
                    WashStrip(tex, nSrc, x, y, sx, W - 1 - midDepth - farDepth, BlendSegTexels, farDepth, c2);
                }
            }
        }
        else
        {
            // Vertical shared edge (right or left).
            int x0 = side == 3 ? 0 : W - 1;
            WashStrip(tex, nSrc, x, y, x0, 0, 1, W, c0);
            for (int seg = 0; seg < BlendSegments; seg++)
            {
                int sy = seg * BlendSegTexels;
                uint bits = (h >> (seg * 4)) & 0xFu;
                int midDepth = 1 + (int)(bits & 1u);
                int farDepth = 1 + (int)((bits >> 1) & 1u);
                if (side == 3)
                {
                    WashStrip(tex, nSrc, x, y, 1, sy, midDepth, BlendSegTexels, c1);
                    WashStrip(tex, nSrc, x, y, 1 + midDepth, sy, farDepth, BlendSegTexels, c2);
                }
                else
                {
                    WashStrip(tex, nSrc, x, y, W - 1 - midDepth, sy, midDepth, BlendSegTexels, c1);
                    WashStrip(tex, nSrc, x, y, W - 1 - midDepth - farDepth, sy, farDepth, BlendSegTexels, c2);
                }
            }
        }
    }

    // A sub-rect of a tile's wash, in wash texels from the tile's top-left. Positions
    // are exact multiples of WashScale, so neighbouring strips share their edges.
    private void WashStrip(Texture2D tex, Rectangle src, float x, float y, int tx, int ty, int w, int h, Color color)
    {
        if (w <= 0 || h <= 0) return;
        _spriteBatch.Draw(tex, new Vector2(x + tx * WashScale, y + ty * WashScale),
            new Rectangle(src.X + tx, src.Y + ty, w, h), color, 0f, Vector2.Zero, WashScale, SpriteEffects.None, 0f);
    }

    // Pass 2: seams, pooled pigment, contour strokes and corner arcs.
    private void DrawInkLines(Chunk chunk, ChunkMap chunks)
    {
        if (!InkWindow(chunk, out int baseX, out int baseY, out int tx0, out int tx1, out int ty0, out int ty1)) return;
        const float T = Chunk.TileSize;
        const int K = TerrainInk.InkTexels, RK = TerrainInk.CornerInk;
        for (int tx = tx0; tx <= tx1; tx++)
            for (int ty = ty0; ty <= ty1; ty++)
            {
                if (!chunk.Tiles[tx, ty].IsSolid) continue;
                int gtx = baseX + tx, gty = baseY + ty;
                if (CellOverlayRenderer.Splitting(chunks, gtx, gty)) continue;
                var type = chunk.Tiles[tx, ty].Type;
                int flags = InkFlags(chunk, tx, ty, gtx, gty);
                var color = InkTileColor(type, gtx, gty);
                uint h = TerrainInk.Hash(gtx, gty, 0x51EDu);
                var centre = new Vector2(gtx * T + T * 0.5f, gty * T + T * 0.5f);
                bool charged = (flags & TileCharged) != 0;

                // Interior seams, on the right and bottom boundaries this tile owns.
                // Soften across blended natural transitions and between cohesive Stone tiles.
                var seamBase = Color.Lerp(color, Color.Black, SeamDarkness);
                var seamOrigin = new Vector2(K * 0.5f, TerrainInk.SeamRow);
                if ((flags & EdgeBottom) == 0 && !charged)
                {
                    float scale = TryNeighborSolidType(chunk, chunks, tx, ty, gtx, gty, 0, 1, out var botType)
                        ? InteriorSeamScale(type, botType) : 1f;
                    _spriteBatch.Draw(Ink.Texture, new Vector2(centre.X, gty * T + T), TerrainInk.Seam((int)(h & 3)),
                        seamBase * (SeamAlpha * scale), 0f, seamOrigin, InkScale,
                        (h & 4) != 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None, 0f);
                }
                if ((flags & EdgeRight) == 0 && !charged)
                {
                    float scale = TryNeighborSolidType(chunk, chunks, tx, ty, gtx, gty, 1, 0, out var rightType)
                        ? InteriorSeamScale(type, rightType) : 1f;
                    _spriteBatch.Draw(Ink.Texture, new Vector2(gtx * T + T, centre.Y), TerrainInk.Seam((int)((h >> 3) & 3)),
                        seamBase * (SeamAlpha * scale), MathHelper.PiOver2, seamOrigin, InkScale,
                        (h & 64) != 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None, 0f);
                }

                // A charged tile is outlined white on every side: the fill tint alone
                // cannot carry the state on a near-white material.
                if (charged)
                {
                    for (int s = 0; s < 4; s++)
                        _spriteBatch.Draw(Ink.Texture, centre, TerrainInk.Edge((int)((h >> (8 + 2 * s)) & 3)), Color.White,
                            s * MathHelper.PiOver2, new Vector2(K * 0.5f, TerrainInk.EdgeRow + K * 0.5f), InkScale,
                            SpriteEffects.None, 0f);
                    continue;
                }
                if ((flags & (EdgeLeft | EdgeTop | EdgeRight | EdgeBottom)) == 0) continue;

                float shade = _light.ShadeAt(gtx, gty);
                var baseColor = TilePalette.BaseColor(type);
                var ink  = Scale(Color.Lerp(Scale(baseColor, 0.4f), InkSepia, InkSepiaAmount), shade) * InkLineAlpha;
                var pool = Color.Lerp(color, Color.Black, PoolDarkness);
                bool grassed = InkGrass(type, gtx, gty, flags) > 0f;

                for (int s = 0; s < 4; s++)
                {
                    if ((flags & SideBit[s]) == 0) continue;
                    int clipS = Rounded(flags, s) ? RK : 0, clipE = Rounded(flags, (s + 1) & 3) ? RK : 0;
                    float rot = s * MathHelper.PiOver2;
                    bool turfTop = s == 0 && grassed;
                    if (!turfTop)
                    {
                        var ps = TerrainInk.Pool((int)((h >> (16 + s)) & 1));
                        ps.X += clipS; ps.Width -= clipS + clipE;
                        _spriteBatch.Draw(Ink.Texture, centre, ps, pool * (PoolAlpha * PoolSideScale[s]), rot,
                            new Vector2(K * 0.5f - clipS, K * 0.5f), InkScale, SpriteEffects.None, 0f);
                    }
                    var es = TerrainInk.Edge((int)((h >> (8 + 2 * s)) & 3));
                    es.X += clipS; es.Width -= clipS + clipE;
                    _spriteBatch.Draw(Ink.Texture, centre, es, turfTop ? Scale(CapInk, shade) * InkLineAlpha : ink, rot,
                        new Vector2(K * 0.5f - clipS, TerrainInk.EdgeRow + K * 0.5f), InkScale, SpriteEffects.None, 0f);
                }
                for (int c = 0; c < 4; c++)
                {
                    if (!Rounded(flags, c)) continue;
                    _spriteBatch.Draw(Ink.Texture, centre, TerrainInk.Corner((int)((h >> (20 + c)) & 1)), ink,
                        c * MathHelper.PiOver2, new Vector2(TerrainInk.CornerPad + K * 0.5f, TerrainInk.CornerPad + K * 0.5f),
                        InkScale, SpriteEffects.None, 0f);
                }
            }
    }

    // Short tufts drawn OVER the characters' feet, so they stand in the grass and not on
    // it. Call inside the world batch, after the characters.
    public void DrawGrassFront(ChunkMap chunks)
    {
        if (Ink == null || GrassTufts == null) return;
        _grass.DrawTufts(_spriteBatch, GrassTufts, chunks, _light, _visMinX, _visMinY, _visMaxX, _visMaxY, front: true,
            Skin?.Biome.TuftTint, Skin?.Biome.TuftDensity ?? 1f);
    }
}
