using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// The -1 (background) and +1 (foreground) block layers (Plans/TODO_GROUP_D_PLAN.md §2.7).
// -1 is drawn inside Draw, after the back wall and before the z = 0 tiles, so trunks sit
// behind the ground and the characters. +1 is DrawForeground, called by the host after
// the characters, so leaves cover them, see-through. Both use the z = 0 look of the
// active renderer (ink or classic), with neighbours tested on the same layer only, no
// charge look and no grass. Tuning numbers are in TerrainLayerLook.
public sealed partial class ChunkRenderer
{
    // Over the characters and entities, under fluids, telegraphs and HUD. Call inside the
    // world batch after the characters; reuses the frame's window and light from Draw.
    public void DrawForeground(Simulation sim, float time = 0f)
    {
        var chunks = sim.Chunks;
        DrawLayerTiles(chunks, TileZLayer.Foreground);
        DrawOwnership(chunks, TileZLayer.Foreground);
        DrawSprouts(chunks, time, TileZLayer.Foreground);
    }

    private void DrawBackground(ChunkMap chunks, float time)
    {
        DrawLayerTiles(chunks, TileZLayer.Background);
        DrawOwnership(chunks, TileZLayer.Background);
        DrawSprouts(chunks, time, TileZLayer.Background);
    }

    private static ZTile[,] LayerCells(Chunk c, TileZLayer z) => z == TileZLayer.Background ? c.BackTiles : c.FrontTiles;

    // Fills for every chunk, then lines for every chunk, so a seam on a chunk boundary is
    // never painted over by the next chunk. Chunks with no block on the layer are skipped
    // from the light field's per-chunk flags, without scanning them.
    private void DrawLayerTiles(ChunkMap chunks, TileZLayer z)
    {
        byte bit = TerrainLightField.LayerBit(z);
        if (!_light.AnyLayer(bit)) return;
        if (Ink != null)
        {
            foreach (var chunk in chunks)
                if (_light.ChunkHasLayer(chunk.ChunkPos, bit)) DrawLayerInkFills(chunk, chunks, z);
            foreach (var chunk in chunks)
                if (_light.ChunkHasLayer(chunk.ChunkPos, bit)) DrawLayerInkLines(chunk, z);
        }
        else
        {
            foreach (var chunk in chunks)
                if (_light.ChunkHasLayer(chunk.ChunkPos, bit)) DrawLayerChunk(chunk, chunks, z);
        }
    }

    // Edge bits (EdgeLeft/Top/Right/Bottom) of a -1 / +1 block: set toward a cell with no
    // block on the same layer. Unloaded chunks count as blocks, so a streaming edge is
    // never outlined.
    public static int LayerEdgeFlags(TerrainLightField light, int gtx, int gty, TileZLayer z)
    {
        int flags = 0;
        if (!light.IsLayerSolid(gtx - 1, gty, z)) flags |= EdgeLeft;
        if (!light.IsLayerSolid(gtx, gty - 1, z)) flags |= EdgeTop;
        if (!light.IsLayerSolid(gtx + 1, gty, z)) flags |= EdgeRight;
        if (!light.IsLayerSolid(gtx, gty + 1, z)) flags |= EdgeBottom;
        return flags;
    }

    // Seam / stroke variant hash, salted per layer so a stacked cell's layers wobble apart.
    private static uint LayerHash(int gtx, int gty, TileZLayer z)
        => TerrainInk.Hash(gtx, gty, 0x51EDu ^ (z == TileZLayer.Background ? 0xB4C10000u : 0xF4070000u));

    // Flat colour of a layer tile (what seams, pools and an unpainted fill are shades of),
    // lit, with the background look on -1.
    private Color LayerFlatColor(TileType type, int gtx, int gty, TileZLayer z, float shade)
    {
        var c = Scale(Painted(type) ? Skin.Average(type) : Desaturate(TilePalette.BaseColor(type), InkDesaturate),
                      TileVariation.Brightness(type, gtx, gty) * shade);
        return z == TileZLayer.Background ? TerrainLayerLook.BackTint(c) : c;
    }

    private float LayerDamage(Chunk chunk, ChunkMap chunks, int tx, int ty, int gtx, int gty, TileType type, TileZLayer z)
    {
        if (chunk.DamagedCount == 0) return 0f;
        float raw = z == TileZLayer.Background ? chunk.DamageBack[tx, ty] : chunk.DamageFront[tx, ty];
        return raw > 0f ? MathF.Min(raw / chunks.MaxHPFor(gtx, gty, type, z), 1f) : 0f;
    }

    private void DrawLayerInkFills(Chunk chunk, ChunkMap chunks, TileZLayer z)
    {
        if (!InkWindow(chunk, out int baseX, out int baseY, out int tx0, out int tx1, out int ty0, out int ty1)) return;
        var cells = LayerCells(chunk, z);
        bool back = z == TileZLayer.Background;
        var tex = Skin != null ? Skin.Texture : Ink.Texture;
        for (int tx = tx0; tx <= tx1; tx++)
            for (int ty = ty0; ty <= ty1; ty++)
            {
                if (cells[tx, ty].State != TileState.Solid) continue;
                int gtx = baseX + tx, gty = baseY + ty;
                var type = cells[tx, ty].Type;
                int flags = LayerEdgeFlags(_light, gtx, gty, z);
                bool painted = Painted(type);
                float shade = _light.LayerShadeAt(gtx, gty);
                float bright = TileVariation.Brightness(type, gtx, gty) * shade;
                float dmg = LayerDamage(chunk, chunks, tx, ty, gtx, gty, type, z);
                // A painted material carries its own colour (and a leaf its own alpha), so
                // its tint is brightness only; a flat one is the neutral wash tinted.
                Color lit = painted ? Scale(Color.White, back ? bright * TerrainLayerLook.BackBrightness : bright)
                                    : LayerFlatColor(type, gtx, gty, z, shade);
                var color = TerrainLayerLook.Fill(lit, dmg, DamageDarkness, z, ownAlpha: painted && type == TileType.Leaves);

                var src  = Skin != null ? Skin.Source(type, gtx, gty) : TerrainInk.WashSource(gtx, gty);
                float x = gtx * Chunk.TileSize, y = gty * Chunk.TileSize;
                LayerWashTile(tex, src, x, y, flags, color);
                // A tint cannot desaturate a painted texture, so the background haze is a
                // translucent veil of its grey laid over it.
                if (back && painted)
                {
                    var grey = Scale(TerrainLayerLook.HazeGrey(Skin.Average(type)), bright * TerrainLayerLook.BackBrightness);
                    if (dmg > 0f) grey = TerrainLayerLook.Darken(grey, dmg * DamageDarkness);
                    LayerWashTile(tex, Skin.NeutralSource(gtx, gty), x, y, flags, grey * TerrainLayerLook.BackDesaturate);
                }
            }
    }

    // One tile's wash with its convex corners rounded, as DrawInkFills cuts it.
    private void LayerWashTile(Texture2D tex, Rectangle src, float x, float y, int flags, Color color)
    {
        const int W = TerrainInk.WashTexels, R = TerrainInk.CornerWash;
        bool tl = Rounded(flags, 0), tr = Rounded(flags, 1), br = Rounded(flags, 2), bl = Rounded(flags, 3);
        int top = tl || tr ? R : 0, bot = bl || br ? R : 0;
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
    }

    private void DrawLayerInkLines(Chunk chunk, TileZLayer z)
    {
        if (!InkWindow(chunk, out int baseX, out int baseY, out int tx0, out int tx1, out int ty0, out int ty1)) return;
        const float T = Chunk.TileSize;
        const int K = TerrainInk.InkTexels, RK = TerrainInk.CornerInk;
        var cells = LayerCells(chunk, z);
        float seamA = SeamAlpha * TerrainLayerLook.SeamScale(z);
        float poolA = PoolAlpha * TerrainLayerLook.PoolScale(z);
        float lineA = InkLineAlpha * TerrainLayerLook.LineScale(z);
        for (int tx = tx0; tx <= tx1; tx++)
            for (int ty = ty0; ty <= ty1; ty++)
            {
                if (cells[tx, ty].State != TileState.Solid) continue;
                int gtx = baseX + tx, gty = baseY + ty;
                var type = cells[tx, ty].Type;
                int flags = LayerEdgeFlags(_light, gtx, gty, z);
                float shade = _light.LayerShadeAt(gtx, gty);
                var color = LayerFlatColor(type, gtx, gty, z, shade);
                uint h = LayerHash(gtx, gty, z);
                var centre = new Vector2(gtx * T + T * 0.5f, gty * T + T * 0.5f);

                if (seamA > 0f)
                {
                    var seam = Color.Lerp(color, Color.Black, SeamDarkness) * seamA;
                    var seamOrigin = new Vector2(K * 0.5f, TerrainInk.SeamRow);
                    if ((flags & EdgeBottom) == 0)
                        _spriteBatch.Draw(Ink.Texture, new Vector2(centre.X, gty * T + T), TerrainInk.Seam((int)(h & 3)), seam,
                            0f, seamOrigin, InkScale, (h & 4) != 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None, 0f);
                    if ((flags & EdgeRight) == 0)
                        _spriteBatch.Draw(Ink.Texture, new Vector2(gtx * T + T, centre.Y), TerrainInk.Seam((int)((h >> 3) & 3)), seam,
                            MathHelper.PiOver2, seamOrigin, InkScale, (h & 64) != 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None, 0f);
                }
                if ((flags & (EdgeLeft | EdgeTop | EdgeRight | EdgeBottom)) == 0) continue;

                var inkC = Scale(Color.Lerp(Scale(TilePalette.BaseColor(type), 0.4f), InkSepia, InkSepiaAmount), shade);
                if (z == TileZLayer.Background) inkC = TerrainLayerLook.BackTint(inkC);
                var ink  = inkC * lineA;
                var pool = Color.Lerp(color, Color.Black, PoolDarkness);
                for (int s = 0; s < 4; s++)
                {
                    if ((flags & SideBit[s]) == 0) continue;
                    int clipS = Rounded(flags, s) ? RK : 0, clipE = Rounded(flags, (s + 1) & 3) ? RK : 0;
                    float rot = s * MathHelper.PiOver2;
                    var ps = TerrainInk.Pool((int)((h >> (16 + s)) & 1));
                    ps.X += clipS; ps.Width -= clipS + clipE;
                    _spriteBatch.Draw(Ink.Texture, centre, ps, pool * (poolA * PoolSideScale[s]), rot,
                        new Vector2(K * 0.5f - clipS, K * 0.5f), InkScale, SpriteEffects.None, 0f);
                    var es = TerrainInk.Edge((int)((h >> (8 + 2 * s)) & 3));
                    es.X += clipS; es.Width -= clipS + clipE;
                    _spriteBatch.Draw(Ink.Texture, centre, es, ink, rot,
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

    // The classic (non-ink) look for a layer, atlas grain or flat pixel. -1 keeps the
    // z = 0 underlay grid, dimmed. +1 has no underlay (an opaque one would show through
    // the translucent fill): its fill covers the whole cell, with a soft silhouette strip
    // on exposed sides instead.
    private void DrawLayerChunk(Chunk chunk, ChunkMap chunks, TileZLayer z)
    {
        int baseX = chunk.ChunkPos.X * Chunk.Size, baseY = chunk.ChunkPos.Y * Chunk.Size;
        int tx0 = Math.Max(0, _visMinX - baseX), tx1 = Math.Min(Chunk.Size - 1, _visMaxX - baseX);
        int ty0 = Math.Max(0, _visMinY - baseY), ty1 = Math.Min(Chunk.Size - 1, _visMaxY - baseY);
        if (tx0 > tx1 || ty0 > ty1) return;
        const int T = Chunk.TileSize, S = SilhouettePx;
        var cells = LayerCells(chunk, z);
        bool front = z == TileZLayer.Foreground;

        // Pass 1 (pixel): underlay / silhouette strips.
        for (int tx = tx0; tx <= tx1; tx++)
            for (int ty = ty0; ty <= ty1; ty++)
            {
                int i = tx * Chunk.Size + ty;
                if (cells[tx, ty].State != TileState.Solid) { _tileFlags[i] = 0; continue; }
                int gtx = baseX + tx, gty = baseY + ty;
                var type = cells[tx, ty].Type;
                var baseColor = TilePalette.BaseColor(type);
                var lit = Scale(baseColor, TileVariation.Brightness(type, gtx, gty) * _light.LayerShadeAt(gtx, gty));
                if (!front) lit = TerrainLayerLook.BackTint(lit);
                _tileColor[i] = TerrainLayerLook.Fill(lit, LayerDamage(chunk, chunks, tx, ty, gtx, gty, type, z), DamageDarkness, z, ownAlpha: false);
                int flags = LayerEdgeFlags(_light, gtx, gty, z);
                _tileFlags[i] = (byte)(flags | 128);

                int x = gtx * T, y = gty * T;
                var sil = Color.Lerp(baseColor, Color.Black, SilhouetteDarkness);
                if (front) sil *= TerrainLayerLook.FrontFlatAlpha * TerrainLayerLook.FrontLineScale;
                else
                {
                    sil = TerrainLayerLook.BackTint(sil);
                    _spriteBatch.Draw(_pixel, new Rectangle(x, y, T, T), Color.Lerp(_tileColor[i], Color.Black, InteriorLineDarkness));
                }
                if ((flags & EdgeLeft)   != 0) _spriteBatch.Draw(_pixel, new Rectangle(x, y, S, T), sil);
                if ((flags & EdgeRight)  != 0) _spriteBatch.Draw(_pixel, new Rectangle(x + T - S, y, S, T), sil);
                if ((flags & EdgeTop)    != 0) _spriteBatch.Draw(_pixel, new Rectangle(x + ((flags & EdgeLeft) != 0 ? S : 0), y,
                                                   T - ((flags & EdgeLeft) != 0 ? S : 0) - ((flags & EdgeRight) != 0 ? S : 0), S), sil);
                if ((flags & EdgeBottom) != 0) _spriteBatch.Draw(_pixel, new Rectangle(x + ((flags & EdgeLeft) != 0 ? S : 0), y + T - S,
                                                   T - ((flags & EdgeLeft) != 0 ? S : 0) - ((flags & EdgeRight) != 0 ? S : 0), S), sil);
            }

        // Pass 2 (atlas, or pixel without one): the fills.
        for (int tx = tx0; tx <= tx1; tx++)
            for (int ty = ty0; ty <= ty1; ty++)
            {
                int i = tx * Chunk.Size + ty;
                int flags = _tileFlags[i];
                if (flags == 0) continue;
                int gtx = baseX + tx, gty = baseY + ty;
                int cellX = gtx * T, cellY = gty * T;
                int x0 = cellX + ((flags & EdgeLeft) != 0 ? S : 0);
                int y0 = cellY + ((flags & EdgeTop)  != 0 ? S : 0);
                // +1 has no underlay to show as a gutter, so it fills to the cell edge
                // (minus a silhouette strip); -1 keeps the z = 0 gutter.
                int x1 = front ? cellX + T - ((flags & EdgeRight)  != 0 ? S : 0) : cellX + TileDrawSize;
                int y1 = front ? cellY + T - ((flags & EdgeBottom) != 0 ? S : 0) : cellY + TileDrawSize;
                if (x1 <= x0 || y1 <= y0) continue;
                var src = Atlas != null ? Atlas.SourceFor(cells[tx, ty].Type, gtx, gty, front ? T : TileDrawSize) : default;
                FillStrip(new Rectangle(x0, y0, x1 - x0, y1 - y0), cellX, cellY, src, _tileColor[i], charged: false);
            }
    }
}
