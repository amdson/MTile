using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// World-geometry pass: frustum-culled chunk tiles (tinted darker by accumulated
// damage), platform rects, live sprouts, and ghost outlines of queued sprouts.
// Runs inside Game1's world-space SpriteBatch pass — Begin/End is the caller's
// responsibility. Tile fills use TilePalette so colors match the HUD/particles.
public sealed partial class ChunkRenderer
{
    private readonly SpriteBatch    _spriteBatch;
    private readonly Texture2D      _pixel;
    private readonly Camera         _camera;
    private readonly GraphicsDevice _graphicsDevice;
    private readonly BackWallRenderer _backWall;
    private BlockEaterRenderer  _blockEater;    // Block-eater tile art, created on first draw
    private RootBlightRenderer  _rootBlight;    // Root-blight doomed-cell art, created on first draw
    private readonly List<Point> _visibleSpikes = new();
    private readonly List<OverlayTile> _rotEdges = new();
    private readonly List<(Vector2 pos, Vector2 size, Color color)> _ownCornerRects = new();
    // Optional grain atlas for tile fills; null → flat palette fills.
    public TileTextureAtlas Atlas;
    // Optional block-eater heart and crack masks (Drawing/ThornArt.cs).
    public ThornArt ThornArt;
    // Launched-avalanche fill zone to shade (Game1 sets it; null → none).
    public AvalancheForecast Forecast;
    // The zone is a promise, not matter: a light wash of the incoming block's colour.
    private const float ForecastFillAlpha = 0.28f;

    // Tile fills are inset by a gutter so the grid reads; scales with tile size
    // (1px per 16px of tile, rounded up) instead of a fixed 1px.
    private const int TileGutter   = (Chunk.TileSize + 15) / 16;
    internal const int TileDrawSize = Chunk.TileSize - TileGutter;

    // How far a charged tile's fill is pulled toward white. Charge is binary, so this is
    // one constant and not a ramp — the tint has to read as a state, not a quantity.
    private const float ChargeTint = 0.7f;

    public ChunkRenderer(SpriteBatch spriteBatch, Texture2D pixel, Camera camera,
                         GraphicsDevice graphicsDevice)
    {
        _spriteBatch    = spriteBatch;
        _pixel          = pixel;
        _camera         = camera;
        _graphicsDevice = graphicsDevice;
        _backWall       = new BackWallRenderer(spriteBatch, pixel);
    }

    // The full world-geometry pass: tiles, platforms, then sprouts (live + pending).
    // `time` is render wall-clock seconds, used only for the pending-ghost pulse.
    public void Draw(Simulation sim, float time = 0f)
    {
        var chunks = sim.Chunks;

        UpdateLightField(chunks);
        // Behind the tiles: dark earth in underground / unlit open cells.
        _backWall.Atlas = Atlas;
        _backWall.FillNotches = Ink != null;
        _backWall.Draw(chunks, _light, _visMinX, _visMinY, _visMaxX, _visMaxY);
        // -1 blocks (trunks): in front of the back wall, behind the z = 0 tiles
        // (ChunkRenderer.Layers.cs). No-op when the window holds none.
        DrawBackground(chunks, time);

        // Grass is render-only growth (see GrassField); the ink fills read it.
        _grass.Update(chunks, time);
        _visibleSpikes.Clear();
        _rotEdges.Clear();
        if (Ink != null)
        {
            foreach (var chunk in chunks) DrawInkFills(chunk, chunks);
            foreach (var chunk in chunks) DrawInkLines(chunk, chunks);
            if (GrassTufts != null)
                _grass.DrawTufts(_spriteBatch, GrassTufts, chunks, _light, _visMinX, _visMinY, _visMaxX, _visMaxY, front: false,
                    Skin?.Biome.TuftTint, Skin?.Biome.TuftDensity ?? 1f);
        }
        else
        {
            foreach (var chunk in chunks)
                DrawChunk(chunk, chunks);
            // Grass caps over the finished tiles.
            _grass.Draw(_spriteBatch, _pixel, chunks, _visMinX, _visMinY, _visMaxX, _visMaxY);
        }

        DrawOwnership(chunks, TileZLayer.Mid);
        // Block-eater interior vine-cracks (Drawing/BlockEaterRenderer.cs).
        _blockEater ??= new BlockEaterRenderer(_spriteBatch, _pixel);
        _blockEater.Art = ThornArt;
        _blockEater.Draw(chunks, _camera, _graphicsDevice.Viewport, time, _light);
        // Root hairs closing over doomed blocks in blight zones (Drawing/RootBlightRenderer.cs).
        (_rootBlight ??= new RootBlightRenderer(_spriteBatch, _pixel)).Draw(chunks, _camera, _graphicsDevice.Viewport, time);
        DrawCrystalWave(chunks, time);

        foreach (var (r, color) in sim.Platforms)
            _spriteBatch.Draw(_pixel, new Rectangle(
                (int)r.Left, (int)r.Top,
                (int)(r.Right - r.Left), (int)(r.Bottom - r.Top)),
                color);

        DrawForecast(chunks);
        DrawSprouts(chunks, time, TileZLayer.Mid);
    }

    // Water (World/Fluids.cs), drawn translucent so it can go over the characters. Call
    // after Draw (it reuses that frame's visible window and light field) inside the world
    // batch.
    //   - Surface cells interpolate heights smoothly with neighbours (sloped streams);
    //   - UV coordinates scroll continuously along the cell's flow vector;
    //   - Lighting follows _light.ShadeAt plus depth darkening/opacity;
    //   - Waterfall impacts draw animated foam along the landing line.
    private static readonly Color WaterFlat  = new Color(46, 112, 186);
    private static readonly Color WaterDeep  = new Color(26, 76, 148);
    private static readonly Color WaterGlint = new Color(210, 238, 255);
    private static readonly Color WaterFoam  = new Color(230, 246, 255);
    private const float WaterSurfaceAlpha = 0.58f;
    private const float WaterDeepAlpha    = 0.78f;

    private static readonly Color LavaFlat   = new Color(235, 92, 22);
    private static readonly Color LavaDeep   = new Color(172, 38, 12);
    private static readonly Color LavaGlint  = new Color(255, 220, 95);
    private static readonly Color LavaFoam   = new Color(255, 232, 120);
    private const float LavaSurfaceAlpha = 0.92f;
    private const float LavaDeepAlpha    = 0.96f;

    public void DrawFluids(ChunkMap chunks, float time)
    {
        const int T = Chunk.TileSize;
        const int W = TerrainInk.WashTexels;   // 32 texels per tile in the 512×512 slot
        bool waterTextured = Skin != null && Skin.HasWater;
        bool lavaTextured  = Skin != null && Skin.HasLava;

        foreach (var chunk in chunks)
        {
            int baseX = chunk.ChunkPos.X * Chunk.Size, baseY = chunk.ChunkPos.Y * Chunk.Size;
            int tx0 = Math.Max(0, _visMinX - baseX), tx1 = Math.Min(Chunk.Size - 1, _visMaxX - baseX);
            int ty0 = Math.Max(0, _visMinY - baseY), ty1 = Math.Min(Chunk.Size - 1, _visMaxY - baseY);
            for (int tx = tx0; tx <= tx1; tx++)
                for (int ty = ty0; ty <= ty1; ty++)
                {
                    byte f = chunk.Tiles[tx, ty].Fluid;
                    if (f == Fluid.None) continue;
                    int gtx = baseX + tx, gty = baseY + ty;

                    bool isLava     = Fluid.IsLava(f);
                    bool textured   = isLava ? lavaTextured : waterTextured;
                    bool falling    = Fluid.IsFalling(f);
                    bool covered    = Fluid.SameKind(f, chunks.GetCellFluid(gtx, gty - 1));
                    bool exposedTop = !covered && !falling && !chunks.IsSolidCell(gtx, gty - 1);

                    // Depth shading (up to 6 cells deep) + cave light field (lava self-illuminates).
                    int depth = 0;
                    if (covered)
                    {
                        for (int d = 1; d <= 6 && Fluid.SameKind(f, chunks.GetCellFluid(gtx, gty - d)); d++)
                            depth = d;
                    }
                    float depthFrac = depth / 6f;
                    float light;
                    Color tint;
                    if (isLava)
                    {
                        light = MathF.Max(0.78f, _light.ShadeAt(gtx, gty));
                        float moltenPulse = 0.95f + 0.05f * MathF.Sin(time * 2.2f + gtx * 0.6f + gty * 0.4f);
                        float alpha = MathHelper.Lerp(LavaSurfaceAlpha, LavaDeepAlpha, depthFrac);
                        Color baseCol = textured
                            ? Color.Lerp(Color.White, new Color(245, 165, 110), depthFrac * 0.45f)
                            : Color.Lerp(LavaFlat, LavaDeep, depthFrac);
                        tint = Scale(baseCol, light * moltenPulse * (1f - depthFrac * 0.10f)) * alpha;
                    }
                    else
                    {
                        light = _light.ShadeAt(gtx, gty);
                        float alpha = MathHelper.Lerp(WaterSurfaceAlpha, WaterDeepAlpha, depthFrac);
                        Color baseCol = textured
                            ? Color.Lerp(Color.White, new Color(185, 212, 245), depthFrac * 0.75f)
                            : Color.Lerp(WaterFlat, WaterDeep, depthFrac);
                        tint = Scale(baseCol, light * (1f - depthFrac * 0.16f)) * alpha;
                    }

                    // Sub-tile continuous UV scroll driven by the cell's flow vector (lava scrolls slower).
                    var flow = Fluid.GetFlow(chunks, gtx, gty);
                    int scrollX, scrollY;
                    if (flow == Vector2.Zero)
                    {
                        float rate = isLava ? 0.55f : 1.3f;
                        float amp  = isLava ? 3.5f  : 6f;
                        scrollX = (int)MathF.Round(MathF.Sin(time * rate + gty * 0.7f) * amp);
                        scrollY = (int)MathF.Round(MathF.Cos(time * (rate * 0.7f) + gtx * 0.5f) * (amp * 0.35f));
                    }
                    else
                    {
                        float speedScale = isLava ? 0.35f : 1f;
                        scrollX = (int)MathF.Round(-flow.X * time * 52f * speedScale);
                        scrollY = (int)MathF.Round(-flow.Y * time * 96f * speedScale);
                    }

                    int wx = gtx * T, wy = gty * T;
                    if (falling || covered)
                    {
                        var dest = new Rectangle(wx, wy, T, T);
                        if (textured)
                            DrawFluidRect(isLava, dest, gtx * W + scrollX, gty * W + scrollY, W, W, tint);
                        else
                            _spriteBatch.Draw(_pixel, dest, tint);
                    }
                    else
                    {
                        float hCenter = Fluid.SurfaceHeightPx(chunks, gtx, gty);
                        float hLeft   = FluidEdgeHeight(chunks, gtx, gty, f, hCenter, -1);
                        float hRight  = FluidEdgeHeight(chunks, gtx, gty, f, hCenter, +1);
                        bool sloped   = MathF.Abs(hLeft - hRight) > 0.25f;

                        if (!sloped)
                        {
                            float waveFreq = isLava ? 1.4f : 2.8f;
                            float waveAmp  = isLava ? 0.35f : 0.5f;
                            float wave = flow == Vector2.Zero
                                ? MathF.Sin(time * waveFreq + gtx * 0.85f) * waveAmp : 0f;
                            int h = Math.Clamp((int)MathF.Round(hCenter + wave), 1, T);
                            var dest = new Rectangle(wx, wy + T - h, T, h);
                            if (textured)
                            {
                                int sh = Math.Max(1, W * h / T);
                                DrawFluidRect(isLava, dest,
                                    gtx * W + scrollX, gty * W + (W - sh) + scrollY, W, sh, tint);
                            }
                            else _spriteBatch.Draw(_pixel, dest, tint);

                            if (exposedTop)
                            {
                                Color crest = isLava
                                    ? LavaGlint  * ((0.72f + 0.18f * MathF.Sin(time * 2.4f + gtx * 0.9f)) * light)
                                    : WaterGlint * ((0.58f + 0.14f * MathF.Sin(time * 3.2f + gtx * 1.1f)) * light);
                                _spriteBatch.Draw(_pixel, new Rectangle(dest.X, dest.Y, T, 1), crest);
                            }
                        }
                        else
                        {
                            // Continuous Minecraft-style sloped stream rendered as exact 1px
                            // columns across Chunk.TileSize (handles non-power-of-two tile sizes
                            // like 11px with zero seam gaps).
                            Color colCrest = isLava ? LavaGlint * (0.82f * light) : WaterGlint * (0.68f * light);
                            for (int s = 0; s < T; s++)
                            {
                                float u = (s + 0.5f) / T;
                                int h = Math.Clamp((int)MathF.Round(MathHelper.Lerp(hLeft, hRight, u)), 1, T);
                                var dest = new Rectangle(wx + s, wy + T - h, 1, h);
                                if (textured)
                                {
                                    int tx0s = s * W / T;
                                    int tw   = Math.Max(1, (s + 1) * W / T - tx0s);
                                    int sh   = Math.Max(1, W * h / T);
                                    DrawFluidRect(isLava, dest,
                                        gtx * W + tx0s + scrollX, gty * W + (W - sh) + scrollY, tw, sh, tint);
                                }
                                else _spriteBatch.Draw(_pixel, dest, tint);

                                if (exposedTop)
                                    _spriteBatch.Draw(_pixel, new Rectangle(dest.X, dest.Y, 1, 1), colCrest);
                            }
                        }
                    }

                    // Waterfall / lavafall impact foam (or incandescent ember crest) where falling fluid lands.
                    if (falling)
                    {
                        byte below = chunks.GetCellFluid(gtx, gty + 1);
                        bool hitsFloor = chunks.IsSolidCell(gtx, gty + 1);
                        bool hitsPool  = Fluid.SameKind(f, below) && !Fluid.IsFalling(below);
                        if (hitsFloor || hitsPool)
                        {
                            int foamY = hitsPool
                                ? (int)MathF.Round(Fluid.SurfaceTopY(chunks, gtx, gty + 1)) - 1
                                : wy + T - 3;
                            float pulse = 0.55f + 0.25f * MathF.Sin(time * (isLava ? 6f : 11f) + gtx * 2.3f);
                            _spriteBatch.Draw(_pixel, new Rectangle(wx, foamY, T, 2),
                                (isLava ? LavaFoam : WaterFoam) * (pulse * light));
                            int capW = T - 4;
                            int capOff = 2 + (int)MathF.Round(MathF.Sin(time * (isLava ? 5f : 9f) + gtx) * 1.5f);
                            _spriteBatch.Draw(_pixel, new Rectangle(wx + capOff, foamY - 1, capW, 1),
                                (isLava ? LavaGlint : WaterGlint) * ((isLava ? 0.72f : 0.5f) * pulse * light));
                        }
                    }
                }
        }
    }

    private void DrawFluidRect(bool isLava, Rectangle dest, int texX, int texY, int texW, int texH, Color tint)
    {
        if (isLava) Skin.DrawLavaRect(_spriteBatch, dest, texX, texY, texW, texH, tint);
        else        Skin.DrawWaterRect(_spriteBatch, dest, texX, texY, texW, texH, tint);
    }

    // Interpolated fluid height at the left (-1) or right (+1) edge of cell (gtx, gty).
    // Neighbouring same-kind surface cells average their heights at the shared boundary so
    // slopes join seamlessly without stretching water into lava or stair-step gaps.
    private static float FluidEdgeHeight(ChunkMap chunks, int gtx, int gty, byte f, float hCenter, int dir)
    {
        const int T = Chunk.TileSize;
        int nx = gtx + dir;
        if (Fluid.SameKind(f, chunks.GetCellFluid(nx, gty - 1)))
            return T;
        byte nf = chunks.GetCellFluid(nx, gty);
        if (Fluid.SameKind(f, nf))
            return 0.5f * (hCenter + Fluid.SurfaceHeightPx(chunks, nx, gty));
        if (chunks.IsSolidCell(nx, gty))
            return hCenter;
        // Open air beside us: taper smoothly if ending on a floor, or dip into a drop-off.
        if (Fluid.SameKind(f, chunks.GetCellFluid(nx, gty + 1)))
            return MathF.Max(1.5f, hCenter - 2f);
        return MathF.Max(1f, hCenter * 0.35f);
    }

    // Cells a launched avalanche is forecast to fill and hasn't yet: shaded in the
    // colour of what's coming (the block type, or crystal ice for a crystal wave).
    // Drawn under the sprouts so a pending ghost's brackets still read on top.
    private void DrawForecast(ChunkMap chunks)
    {
        if (Forecast == null || Forecast.Cells.Count == 0) return;
        int now = chunks.TerrainFrame;
        foreach (var (cell, claim) in Forecast.Cells)
        {
            var (gtx, gty) = cell;
            if (chunks.GetCellState(gtx, gty) == TileState.Solid) continue;
            if (claim.Crystal && chunks.Crystals.IsVisible(gtx, gty, now)) continue;
            var color = claim.Crystal ? CrystalIce : TilePalette.BaseColor(claim.Type);
            _spriteBatch.Draw(_pixel, new Rectangle(gtx * Chunk.TileSize, gty * Chunk.TileSize,
                                                    TileDrawSize, TileDrawSize),
                              color * ForecastFillAlpha);
        }
    }

    // ---- Sprouts: one "under construction" look (todo #6) -------------------------------
    //
    // A building cell has two visible parts, shared by both sprout states so they read as
    // one family and never as finished terrain:
    //   * the SLOT: corner brackets on the target cell, in the requester's colour. A
    //     Pending ghost is only the slot (faint fill, brackets breathing); a Growing
    //     sprout keeps its slot drawn so the destination is visible while it fills.
    //   * the VOLUME: a Growing sprout's moving quad(s), exactly the physics volumes --
    //     a flat (un-grained), lightened fill of the material, an accent rim, and a
    //     near-white 2px growth FRONT on the edge(s) advancing into the cell. Flat +
    //     rimmed + lit front is what separates it from a solid tile's grained,
    //     black-guttered fill, and it reads on frame one: a cell may only live 2-6
    //     frames at the current sprout speeds, so nothing here ramps in.
    // Accent = owner colour (BlockOwnership), so each player's build front is theirs.
    // Pure render: reads the sprout graph, writes nothing.

    private const float SproutFillWhite   = 0.35f;  // material -> white: lit, not yet solid
    private const float SproutRimWhite    = 0.25f;  // accent -> white for the volume rim
    private const float SproutFrontWhite  = 0.75f;  // accent -> white for the growth front
    private const float SlotGrowingAlpha  = 0.55f;  // the growing cell's destination brackets
    private const float GhostAlphaLo      = 0.40f;  // pending brackets breathe between these
    private const float GhostAlphaHi      = 0.85f;
    private const float GhostFillAlpha    = 0.10f;
    private const float GhostPulseHz      = 1.6f;
    private const float GhostPhasePerCell = 0.55f;  // radians; neighbours shimmer out of phase

    private static readonly Color SproutAccentNone = new(205, 225, 255);

    private static Color SproutAccent(byte owner) => owner switch
    {
        BlockOwnership.Player1 => OwnerP1,
        BlockOwnership.Player2 => OwnerP2,
        _                      => SproutAccentNone,
    };

    // Sprouts on layer z only; off the mid plane their colours take the layer's look
    // (TerrainLayerLook.Mark), so a +1 sprout never draws as an opaque block over players.
    private void DrawSprouts(ChunkMap chunks, float time, TileZLayer z)
    {
        const float half = Chunk.TileSize * 0.5f;
        int bracket = Math.Max(2, Chunk.TileSize / 3);

        // Pending ghosts first, so a growing volume sliding over a neighbour's slot sits
        // on top of it.
        foreach (var s in chunks.PendingSprouts)
        {
            if (s.Layer != z) continue;
            var accent = TerrainLayerLook.Mark(SproutAccent(s.Owner), z);
            float wave = 0.5f + 0.5f * MathF.Sin(
                time * GhostPulseHz * MathHelper.TwoPi + (s.Gtx + s.Gty) * GhostPhasePerCell);
            float a = MathHelper.Lerp(GhostAlphaLo, GhostAlphaHi, wave);
            int left = s.Gtx * Chunk.TileSize, top = s.Gty * Chunk.TileSize;
            _spriteBatch.Draw(_pixel, new Rectangle(left, top, TileDrawSize, TileDrawSize),
                accent * GhostFillAlpha);
            Brackets(left, top, TileDrawSize, bracket, accent * a);
        }

        foreach (var s in chunks.ActiveSprouts)
        {
            if (s.Layer != z) continue;
            if (z == TileZLayer.Mid && CellOverlayRenderer.Splitting(chunks, s.Gtx, s.Gty)) continue;
            var accent = SproutAccent(s.Owner);
            Brackets(s.Gtx * Chunk.TileSize, s.Gty * Chunk.TileSize, TileDrawSize, bracket,
                TerrainLayerLook.Mark(accent, z) * SlotGrowingAlpha);

            var fill  = TerrainLayerLook.Mark(Color.Lerp(TilePalette.BaseColor(s.Type), Color.White, SproutFillWhite), z);
            var rim   = TerrainLayerLook.Mark(Color.Lerp(accent, Color.White, SproutRimWhite), z);
            var front = TerrainLayerLook.Mark(Color.Lerp(accent, Color.White, SproutFrontWhite), z);

            // One quad per supporting face, matching the physics volumes exactly: a sprout
            // with two opposed parents visibly pushes out of both and the quads meet in the
            // middle. A corner sprout reports one combined volume for every face -- draw it
            // once.
            Vector2 last = new(float.NaN);
            foreach (var face in TileSproutNode.FaceOrder)
            {
                if ((s.Faces & face) == 0) continue;
                var c = s.VolumeCenter(face);
                if (c == last) continue;
                last = c;
                int left = (int)MathF.Round(c.X - half), top = (int)MathF.Round(c.Y - half);
                _spriteBatch.Draw(_pixel, new Rectangle(left, top, TileDrawSize, TileDrawSize), fill);
                Outline(left, top, TileDrawSize, rim);
                // Growth front: the edge(s) facing the direction of travel (away from the
                // parent). Derived from the volume's own velocity, so a combined diagonal
                // volume lights both of its leading edges.
                var v = s.VolumeVelocity(face);
                const int F = 2;
                if (v.Y < 0f) _spriteBatch.Draw(_pixel, new Rectangle(left, top, TileDrawSize, F), front);
                if (v.Y > 0f) _spriteBatch.Draw(_pixel, new Rectangle(left, top + TileDrawSize - F, TileDrawSize, F), front);
                if (v.X < 0f) _spriteBatch.Draw(_pixel, new Rectangle(left, top, F, TileDrawSize), front);
                if (v.X > 0f) _spriteBatch.Draw(_pixel, new Rectangle(left + TileDrawSize - F, top, F, TileDrawSize), front);
            }
        }
    }

    private void Outline(int left, int top, int size, Color c)
    {
        _spriteBatch.Draw(_pixel, new Rectangle(left,            top,            size, 1),        c);
        _spriteBatch.Draw(_pixel, new Rectangle(left,            top + size - 1, size, 1),        c);
        _spriteBatch.Draw(_pixel, new Rectangle(left,            top + 1,        1,    size - 2), c);
        _spriteBatch.Draw(_pixel, new Rectangle(left + size - 1, top + 1,        1,    size - 2), c);
    }

    // Four L-shaped corner marks of arm length `arm`: the "slot" of a cell being built.
    private void Brackets(int left, int top, int size, int arm, Color c)
    {
        int r = left + size - 1, b = top + size - 1;
        _spriteBatch.Draw(_pixel, new Rectangle(left,        top,         arm, 1),       c);
        _spriteBatch.Draw(_pixel, new Rectangle(left,        top + 1,     1,   arm - 1), c);
        _spriteBatch.Draw(_pixel, new Rectangle(r - arm + 1, top,         arm, 1),       c);
        _spriteBatch.Draw(_pixel, new Rectangle(r,           top + 1,     1,   arm - 1), c);
        _spriteBatch.Draw(_pixel, new Rectangle(left,        b,           arm, 1),       c);
        _spriteBatch.Draw(_pixel, new Rectangle(left,        b - arm + 1, 1,   arm - 1), c);
        _spriteBatch.Draw(_pixel, new Rectangle(r - arm + 1, b,           arm, 1),       c);
        _spriteBatch.Draw(_pixel, new Rectangle(r,           b - arm + 1, 1,   arm - 1), c);
    }

    // Owner colours for the block-ownership outline (P1 cyan, P2 orange).
    private static readonly Color OwnerP1 = new(90, 200, 255);
    private static readonly Color OwnerP2 = new(255, 140, 60);

    // Subtlety and inset of the region-edge ownership outline. In ink mode the stroke
    // uses the same hand-wobbled TerrainInk edge/corner sprites inset slightly inside
    // each tile so it hugs the inside of dark air contours and never collides across a
    // seam between two adjacent player/material regions.
    private const float OwnershipOutlineAlpha = 0.72f;
    private const float OwnershipInsetTexels  = 2.5f;
    private const int   OwnershipInsetClip    = 2;
    private const float OwnershipCornerHalfW  = 1.3f;

    // Corner diagonal offsets matching corner indices 0:TL, 1:TR, 2:BR, 3:BL.
    private static readonly int[] CornerDiagDx = { -1,  1,  1, -1 };
    private static readonly int[] CornerDiagDy = { -1, -1,  1,  1 };

    private static bool SameOwnershipRegion(ChunkMap chunks, int nx, int ny, TileZLayer z,
                                            byte owner, TileType type, int now)
    {
        if (chunks.GetCellState(nx, ny, z) != TileState.Solid) return false;
        if (z == TileZLayer.Mid && CellOverlayRenderer.Splitting(chunks, nx, ny)) return false;
        if (chunks.GetCellType(nx, ny, z) != type) return false;
        return chunks.Ownership.TryGet(nx, ny, z, now, out byte nOwner, out _) && nOwner == owner;
    }

    // Edge bits (EdgeLeft/Top/Right/Bottom) of an owned cell's region boundary: set on
    // every cardinal side that does NOT meet a solid cell of the same material, layer,
    // and owner. Interior cells of a region return 0 and draw nothing.
    public static int OwnershipEdgeFlags(ChunkMap chunks, int gtx, int gty, TileZLayer z,
                                         byte owner, TileType type, int now)
    {
        int flags = 0;
        if (!SameOwnershipRegion(chunks, gtx - 1, gty, z, owner, type, now)) flags |= EdgeLeft;
        if (!SameOwnershipRegion(chunks, gtx, gty - 1, z, owner, type, now)) flags |= EdgeTop;
        if (!SameOwnershipRegion(chunks, gtx + 1, gty, z, owner, type, now)) flags |= EdgeRight;
        if (!SameOwnershipRegion(chunks, gtx, gty + 1, z, owner, type, now)) flags |= EdgeBottom;
        return flags;
    }

    // Concave inner-corner bitmask (bit c = 1 << c for 0:TL, 1:TR, 2:BR, 3:BL): set when
    // both adjacent cardinal neighbours ARE in the same ownership region, but the diagonal
    // neighbour is NOT, so the inset strokes along the two neighbouring cells need a tiny
    // corner connector here.
    public static int OwnershipConcaveCorners(ChunkMap chunks, int gtx, int gty, TileZLayer z,
                                              byte owner, TileType type, int ownFlags, int now)
    {
        int mask = 0;
        for (int c = 0; c < 4; c++)
        {
            if ((ownFlags & SideBit[(c + 3) & 3]) != 0 || (ownFlags & SideBit[c]) != 0) continue;
            if (!SameOwnershipRegion(chunks, gtx + CornerDiagDx[c], gty + CornerDiagDy[c], z, owner, type, now))
                mask |= 1 << c;
        }
        return mask;
    }

    // Block ownership overlay: outlines ONLY the perimeter of contiguous same-material
    // regions placed by a given player, in the player's colour, alpha tracking the cell's
    // outside-in settling strength. Pure render: reads the sim's table, writes nothing.
    private void DrawOwnership(ChunkMap chunks, TileZLayer layer)
    {
        if (chunks.Ownership.Count == 0) return;
        int now = chunks.TerrainFrame;
        if (Ink != null) DrawOwnershipInk(chunks, layer, now);
        else             DrawOwnershipClassic(chunks, layer, now);
    }

    private void DrawOwnershipInk(ChunkMap chunks, TileZLayer layer, int now)
    {
        const float T = Chunk.TileSize;
        const int K = TerrainInk.InkTexels, RK = TerrainInk.CornerInk;
        const float arcC = TerrainInk.CornerPad + RK;
        const float arcOffset = (K * 0.5f - RK) * InkScale;
        const float arcScale  = InkScale * (RK - OwnershipInsetTexels) / RK;
        const float insetW  = OwnershipInsetTexels * InkScale;
        const float halfW   = OwnershipCornerHalfW * InkScale;
        const float strokeW = 2f * halfW;
        const float vStubH  = insetW - halfW;

        _ownCornerRects.Clear();
        foreach (var kv in chunks.Ownership.Entries)
        {
            var (gtx, gty, z) = kv.Key;
            if (z != layer) continue;
            if (gtx < _visMinX || gtx > _visMaxX || gty < _visMinY || gty > _visMaxY) continue;
            // Solid only: a Sprouting cell already wears its owner's colour via the sprout look.
            if (chunks.GetCellState(gtx, gty, z) != TileState.Solid) continue;
            if (z == TileZLayer.Mid && CellOverlayRenderer.Splitting(chunks, gtx, gty)) continue;
            if (!chunks.Ownership.TryGet(gtx, gty, z, now, out byte owner, out float s)) continue;

            var type = chunks.GetCellType(gtx, gty, z);
            int ownFlags = OwnershipEdgeFlags(chunks, gtx, gty, z, owner, type, now);
            int concave  = OwnershipConcaveCorners(chunks, gtx, gty, z, owner, type, ownFlags, now);
            if (ownFlags == 0 && concave == 0) continue;

            var col = TerrainLayerLook.Mark(owner == BlockOwnership.Player2 ? OwnerP2 : OwnerP1, z)
                    * (s * OwnershipOutlineAlpha);

            if (ownFlags != 0)
            {
                int airFlags;
                if (z == TileZLayer.Mid)
                {
                    airFlags = 0;
                    if (!_light.IsSolid(gtx - 1, gty)) airFlags |= EdgeLeft;
                    if (!_light.IsSolid(gtx, gty - 1)) airFlags |= EdgeTop;
                    if (!_light.IsSolid(gtx + 1, gty)) airFlags |= EdgeRight;
                    if (!_light.IsSolid(gtx, gty + 1)) airFlags |= EdgeBottom;
                    if (chunks.Charge.IsCharged(gtx, gty)) airFlags |= TileCharged;
                }
                else
                {
                    airFlags = LayerEdgeFlags(_light, gtx, gty, z);
                }

                uint h = z == TileZLayer.Mid ? TerrainInk.Hash(gtx, gty, 0x51EDu) : LayerHash(gtx, gty, z);
                var centre = new Vector2(gtx * T + T * 0.5f, gty * T + T * 0.5f);

                for (int side = 0; side < 4; side++)
                {
                    if ((ownFlags & SideBit[side]) == 0) continue;
                    int c0 = side, c1 = (side + 1) & 3;
                    bool roundS  = Rounded(airFlags, c0);
                    bool roundE  = Rounded(airFlags, c1);
                    bool squareS = !roundS && (ownFlags & SideBit[(side + 3) & 3]) != 0;
                    bool squareE = !roundE && (ownFlags & SideBit[(side + 1) & 3]) != 0;
                    int clipS = roundS ? RK : (squareS ? OwnershipInsetClip : 0);
                    int clipE = roundE ? RK : (squareE ? OwnershipInsetClip : 0);

                    var es = TerrainInk.Edge((int)((h >> (8 + 2 * side)) & 3));
                    es.X += clipS; es.Width -= clipS + clipE;
                    _spriteBatch.Draw(Ink.Texture, centre, es, col, side * MathHelper.PiOver2,
                        new Vector2(K * 0.5f - clipS, TerrainInk.EdgeRow + K * 0.5f - OwnershipInsetTexels),
                        InkScale, SpriteEffects.None, 0f);
                }

                for (int c = 0; c < 4; c++)
                {
                    if (!Rounded(airFlags, c)) continue;
                    var arcPos = new Vector2(centre.X + CornerDiagDx[c] * arcOffset,
                                             centre.Y + CornerDiagDy[c] * arcOffset);
                    _spriteBatch.Draw(Ink.Texture, arcPos, TerrainInk.Corner((int)((h >> (20 + c)) & 1)), col,
                        c * MathHelper.PiOver2, new Vector2(arcC, arcC), arcScale, SpriteEffects.None, 0f);
                }
            }

            if (concave != 0)
            {
                float wx = gtx * T, wy = gty * T;
                for (int c = 0; c < 4; c++)
                {
                    if ((concave & (1 << c)) == 0) continue;
                    bool right = c == 1 || c == 2;
                    bool bot   = c == 2 || c == 3;
                    float hx = right ? wx + T - insetW - halfW : wx;
                    float hy = bot   ? wy + T - insetW - halfW : wy + insetW - halfW;
                    _ownCornerRects.Add((new Vector2(hx, hy), new Vector2(insetW + halfW, strokeW), col));
                    if (vStubH > 0f)
                    {
                        float vx = right ? wx + T - insetW - halfW : wx + insetW - halfW;
                        float vy = bot   ? wy + T - insetW + halfW : wy;
                        _ownCornerRects.Add((new Vector2(vx, vy), new Vector2(strokeW, vStubH), col));
                    }
                }
            }
        }

        // Flush concave corner connectors in one batch on `_pixel` so the ink loop stays on one texture.
        for (int i = 0; i < _ownCornerRects.Count; i++)
        {
            var (pos, size, col) = _ownCornerRects[i];
            _spriteBatch.Draw(_pixel, pos, null, col, 0f, Vector2.Zero, size, SpriteEffects.None, 0f);
        }
    }

    private void DrawOwnershipClassic(ChunkMap chunks, TileZLayer layer, int now)
    {
        int size = TileDrawSize;
        if (size < 3) return;
        foreach (var kv in chunks.Ownership.Entries)
        {
            var (gtx, gty, z) = kv.Key;
            if (z != layer) continue;
            if (gtx < _visMinX || gtx > _visMaxX || gty < _visMinY || gty > _visMaxY) continue;
            if (chunks.GetCellState(gtx, gty, z) != TileState.Solid) continue;
            if (z == TileZLayer.Mid && CellOverlayRenderer.Splitting(chunks, gtx, gty)) continue;
            if (!chunks.Ownership.TryGet(gtx, gty, z, now, out byte owner, out float s)) continue;

            var type = chunks.GetCellType(gtx, gty, z);
            int ownFlags = OwnershipEdgeFlags(chunks, gtx, gty, z, owner, type, now);
            int concave  = OwnershipConcaveCorners(chunks, gtx, gty, z, owner, type, ownFlags, now);
            if (ownFlags == 0 && concave == 0) continue;

            var c = TerrainLayerLook.Mark(owner == BlockOwnership.Player2 ? OwnerP2 : OwnerP1, z)
                  * (s * OwnershipOutlineAlpha);
            int left = gtx * Chunk.TileSize, top = gty * Chunk.TileSize;
            bool hasTop = (ownFlags & EdgeTop) != 0, hasBot = (ownFlags & EdgeBottom) != 0;
            if (hasTop) _spriteBatch.Draw(_pixel, new Rectangle(left, top, size, 1), c);
            if (hasBot) _spriteBatch.Draw(_pixel, new Rectangle(left, top + size - 1, size, 1), c);
            int vy = top + (hasTop ? 1 : 0);
            int vh = size - (hasTop ? 1 : 0) - (hasBot ? 1 : 0);
            if (vh > 0)
            {
                if ((ownFlags & EdgeLeft)  != 0) _spriteBatch.Draw(_pixel, new Rectangle(left, vy, 1, vh), c);
                if ((ownFlags & EdgeRight) != 0) _spriteBatch.Draw(_pixel, new Rectangle(left + size - 1, vy, 1, vh), c);
            }
            if ((concave & 1) != 0) _spriteBatch.Draw(_pixel, new Rectangle(left, top, 1, 1), c);
            if ((concave & 2) != 0) _spriteBatch.Draw(_pixel, new Rectangle(left + size - 1, top, 1, 1), c);
            if ((concave & 4) != 0) _spriteBatch.Draw(_pixel, new Rectangle(left + size - 1, top + size - 1, 1, 1), c);
            if ((concave & 8) != 0) _spriteBatch.Draw(_pixel, new Rectangle(left, top + size - 1, 1, 1), c);
        }
    }

    // Gather geometry during the existing visible mid-plane fill pass. A cell
    // about to crumble gets its material from the moving triangles alone.
    private bool PrepareCell(ChunkMap chunks, Chunk chunk, int tx, int ty, int x, int y)
    {
        var state = chunk.Tiles[tx, ty].State;
        if (state == TileState.Spike) _visibleSpikes.Add(new Point(x, y));
        if (state != TileState.Solid || CellOverlayRenderer.Splitting(chunks, x, y)) return false;
        if (chunk.RotCount > 0 && (chunk.Flags[tx, ty] & CellFlags.Rot) != 0)
        {
            if (!_light.IsSolid(x, y - 1)) _rotEdges.Add(new OverlayTile(x, y, BlockEaterInfection.FromAbove));
            if (!_light.IsSolid(x, y + 1)) _rotEdges.Add(new OverlayTile(x, y, BlockEaterInfection.FromBelow));
            if (!_light.IsSolid(x - 1, y)) _rotEdges.Add(new OverlayTile(x, y, BlockEaterInfection.FromLeft));
            if (!_light.IsSolid(x + 1, y)) _rotEdges.Add(new OverlayTile(x, y, BlockEaterInfection.FromRight));
        }
        return true;
    }

    // Draw once the terrain sprites (including sprouting blocks) are queued.
    // Only split the host's world batch when there are overlays to render.
    internal void DrawOverlays(ChunkMap chunks, PrimitiveBatch batch, Matrix camera, float time)
    {
        if (_rotEdges.Count == 0 && _visibleSpikes.Count == 0 && chunks.Rot.Count == 0 &&
            chunks.Rot.Roots.Count == 0 && chunks.LivingRoots.BrokenCount == 0 &&
            chunks.RotOverlay.DecayingCount == 0) return;

        var visible = new Rectangle(_visMinX, _visMinY, _visMaxX - _visMinX + 1, _visMaxY - _visMinY + 1);
        _spriteBatch.End();
        batch.Begin(camera);
        var overlay = new CellOverlayRenderer(batch, camera.M11, Ink != null ? Skin : null, Ink == null ? Atlas : null);
        overlay.DrawActive(chunks, visible, _light);
        foreach (var edge in _rotEdges) overlay.RotEdge(edge, time);
        ThornRenderer.DrawInfection(overlay, chunks, visible, _light);
        foreach (var spike in _visibleSpikes)
            ThornRenderer.Draw(batch, chunks, spike.X, spike.Y, _light, camera.M11);
        batch.End();
        _spriteBatch.Begin(transformMatrix: camera);
    }

    // ---- Crystal wave (todo.txt #7) — render-only view of ChunkMap.Crystals -----------
    // Each seeded crystal is a shard standing on its substrate face (the ground, or the
    // crystal that seeded it), drawn with the SAME length curve the contact system tests
    // (CrystalWave.LengthAt), so what you see is what pushes and what bites:
    //   pending — faint crystal-ice slot with breathing corner brackets (same look as a
    //             pending block sprout) so manual RMB / Shift+RMB spike strokes read just
    //             like placing normal blocks until the crystal wave ripples through them;
    //   seed    — a small pale shard (roots sit here for the whole warning);
    //   flash   — blinks white while growing to full length (forming: pushes, no damage);
    //   grown   — full length, bright, the side's colour mixed into ice; fades out over
    //             its last third, then vanishes. Broken crystals draw nothing.
    private static readonly Color CrystalIce = new(190, 235, 255);

    private void DrawCrystalWave(ChunkMap chunks, float time)
    {
        if (chunks.Crystals.Count == 0) return;
        var viewport = _graphicsDevice.Viewport;
        float halfW = viewport.Width  / (2f * _camera.Zoom) + 2 * Chunk.TileSize;
        float halfH = viewport.Height / (2f * _camera.Zoom) + 2 * Chunk.TileSize;
        int now = chunks.TerrainFrame;
        int bracket = Math.Max(2, Chunk.TileSize / 3);
        foreach (var (cell, c) in chunks.Crystals.Entries)
        {
            if (c.Broken) continue;
            var (gtx, gty) = cell;
            float left = gtx * Chunk.TileSize, top = gty * Chunk.TileSize;
            if (MathF.Abs(left - _camera.Position.X) > halfW || MathF.Abs(top - _camera.Position.Y) > halfH)
                continue;

            var side = Color.Lerp(CrystalIce, TilePalette.SpikeColor(c.Side.Team), 0.35f);
            if (c.Pending)
            {
                float wave = 0.5f + 0.5f * MathF.Sin(
                    time * GhostPulseHz * MathHelper.TwoPi + (gtx + gty) * GhostPhasePerCell);
                float a = MathHelper.Lerp(GhostAlphaLo, GhostAlphaHi, wave);
                _spriteBatch.Draw(_pixel, new Rectangle((int)left, (int)top, TileDrawSize, TileDrawSize),
                    side * GhostFillAlpha);
                Brackets((int)left, (int)top, TileDrawSize, bracket, side * a);
                continue;
            }

            var life = c.Lifecycle;
            int elapsed = now - c.SeededFrame;
            var phase = life.PhaseAt(elapsed);
            if (phase == CrystalPhase.Gone) continue;
            float length = CrystalWave.LengthAt(in life, elapsed);
            Color color;
            float halfWidth = CrystalWave.HalfWidth;
            if (phase == CrystalPhase.Seed)
            {
                color = Color.Lerp(side, Color.White, 0.3f) * 0.85f;
                halfWidth *= 0.55f;
            }
            else if (phase == CrystalPhase.Flash)
            {
                bool on = ((elapsed - life.SeedFrames) / 2) % 2 == 0;
                color = on ? Color.White : side;
            }
            else
            {
                float p = life.PhaseProgress(elapsed);
                float fade = p < 0.67f ? 1f : MathHelper.Lerp(1f, 0.25f, (p - 0.67f) / 0.33f);
                color = side * fade;
            }
            // Shard() draws outward from a face of the cell it is given, so hand it the
            // SUBSTRATE cell with the growth normal: the shard rises out of the shared face.
            var o = TileSproutNode.FaceOffset(c.Base);
            Shard(left + o.X * Chunk.TileSize, top + o.Y * Chunk.TileSize, -o.X, -o.Y, length, halfWidth, color);
        }
    }

    // A diamond shard standing on the centre of a cell face, outward normal (nx, ny):
    // widest a third of the way up, pointed at the tip. 1px slices.
    private void Shard(float left, float top, int nx, int ny, float height, float halfWidth, Color color)
    {
        const float T = Chunk.TileSize;
        int rows = Math.Max(1, (int)MathF.Round(height));
        float waist = rows / 3f;
        for (int r = 0; r < rows; r++)
        {
            float f = r + 0.5f;
            float hw = f < waist ? halfWidth * (0.4f + 0.6f * f / waist)
                                 : halfWidth * (1f - (f - waist) / (rows - waist));
            // Slice width matches the tile's parity so every slice centres exactly on the
            // face (odd TileSize → odd widths) and the shard stays symmetric.
            int w = Math.Max(1, (int)MathF.Round(2f * hw));
            if ((w & 1) != (Chunk.TileSize & 1)) w++;
            int a = (Chunk.TileSize - w) / 2;
            Rectangle rect;
            if (ny != 0)
            {
                float y = ny < 0 ? top - 1 - r : top + T + r;
                rect = new Rectangle((int)left + a, (int)y, w, 1);
            }
            else
            {
                float x = nx < 0 ? left - 1 - r : left + T + r;
                rect = new Rectangle((int)x, (int)top + a, 1, w);
            }
            _spriteBatch.Draw(_pixel, rect, color);
        }
    }

    // ---- Tile depth look (todo V2/V3/V4) --------------------------------------------
    // Three cues that turn a uniform grid into one lit body of rock: the outline is
    // strong only where rock meets air (silhouette) and a faint darker shade of the
    // material between neighbours; fills are tinted by the sky light that reaches them
    // (TerrainLightField); and exposed tops/undersides carry a light/dark band.

    // Interior grid line: the tile's own fill colour pulled this far toward black.
    private const float InteriorLineDarkness = 0.28f;
    // Silhouette line (solid against non-solid): palette colour pulled this far toward
    // black. 1 = pure black, the old gutter colour.
    private const float SilhouetteDarkness = 0.88f;
    // Silhouette line thickness, px. Left/top lines are cut out of the fill, so this
    // also shrinks an exposed tile's fill on those sides.
    private const int SilhouettePx = TileGutter;
    // Thickness, px, of the highlight band under an exposed top and the shadow band
    // over an exposed underside (2px at TileSize 11).
    private const int CapBandPx = (Chunk.TileSize + 4) / 6;
    // Top band: fill colour pulled this far toward CapLight.
    private const float CapHighlight = 0.32f;
    // Underside band: fill colour pulled this far toward black.
    private const float CapShadow = 0.40f;
    // Optional side-face treatment: a 1-gutter-wide strip inside an exposed left/right
    // face, pulled this far toward black. 0 = off.
    private const float SideFaceShadow = 0f;
    // How dark a fully damaged tile's fill gets (unchanged from the flat look).
    private const float DamageDarkness = 0.7f;
    // What the top band lerps toward — warm rather than pure white, so it reads as light
    // falling on the material and not as the charged-tile white.
    private static readonly Color CapLight = new(255, 242, 214);

    internal const int EdgeLeft = 1, EdgeTop = 2, EdgeRight = 4, EdgeBottom = 8, TileCharged = 16;

    private readonly TerrainLightField _light = new();
    // This frame's light field (valid after Draw) — for lighting things that stand in the
    // world, i.e. character skins.
    public TerrainLightField Light => _light;
    private readonly GrassField _grass = new();
    // Visible cell window, set by UpdateLightField; tile loops are clipped to it.
    private int _visMinX, _visMinY, _visMaxX, _visMaxY;
    // Per-chunk scratch shared by the two passes, so the fill colour and neighbour
    // tests are computed once per tile and nothing is allocated per frame.
    private readonly Color[] _tileColor = new Color[Chunk.Size * Chunk.Size];
    private readonly byte[]  _tileFlags = new byte[Chunk.Size * Chunk.Size];

    // Once per Draw: the light field for exactly the cells this frame can show.
    private void UpdateLightField(ChunkMap chunks)
    {
        var viewport = _graphicsDevice.Viewport;
        float halfW = viewport.Width / (2f * _camera.Zoom);
        float halfH = viewport.Height / (2f * _camera.Zoom);
        _visMinX = (int)MathF.Floor((_camera.Position.X - halfW) / Chunk.TileSize);
        _visMaxX = (int)MathF.Floor((_camera.Position.X + halfW) / Chunk.TileSize);
        _visMinY = (int)MathF.Floor((_camera.Position.Y - halfH) / Chunk.TileSize);
        _visMaxY = (int)MathF.Floor((_camera.Position.Y + halfH) / Chunk.TileSize);
        _light.Update(chunks, _visMinX, _visMinY, _visMaxX, _visMaxY);
    }

    private static Color Scale(Color c, float f) => new(
        (int)Math.Min(255f, c.R * f), (int)Math.Min(255f, c.G * f), (int)Math.Min(255f, c.B * f), c.A);

    private void DrawChunk(Chunk chunk, ChunkMap chunks)
    {
        // Clip the chunk's tiles to the visible window: culls the chunk outright when
        // it is offscreen, and keeps every neighbour test inside the light field.
        int baseX = chunk.ChunkPos.X * Chunk.Size, baseY = chunk.ChunkPos.Y * Chunk.Size;
        int tx0 = Math.Max(0, _visMinX - baseX), tx1 = Math.Min(Chunk.Size - 1, _visMaxX - baseX);
        int ty0 = Math.Max(0, _visMinY - baseY), ty1 = Math.Min(Chunk.Size - 1, _visMaxY - baseY);
        if (tx0 > tx1 || ty0 > ty1) return;
        const int T = Chunk.TileSize, S = SilhouettePx;

        // Pass 1 (pixel): an underlay covering each solid tile's full cell — the inset
        // fill on top leaves it showing through as the tile's border lines. Separate
        // from the fill pass so the batch switches texture once per chunk, not per tile.
        //
        // The underlay is a darker shade of the tile's own fill, so interior edges read
        // as a faint grid inside one body; edges against a non-solid cell get the strong
        // silhouette colour, on all four sides (the fill pass cuts itself back on an
        // exposed left/top, which the right/bottom gutter alone never outlined).
        //
        // Charged tiles invert it: a white border instead of a dark one, on every side.
        // The fill tint alone can't carry the state for every material — foam's base
        // color is already near-white — so the border does the work the fill can't.
        for (int tx = tx0; tx <= tx1; tx++)
            for (int ty = ty0; ty <= ty1; ty++)
            {
                int i = tx * Chunk.Size + ty;
                int gtx = baseX + tx, gty = baseY + ty;
                if (!PrepareCell(chunks, chunk, tx, ty, gtx, gty)) { _tileFlags[i] = 0; continue; }
                var type = chunk.Tiles[tx, ty].Type;
                var baseColor = TilePalette.BaseColor(type);

                // Tint order: palette → variation × light → damage. Charge goes on last,
                // in the fill pass.
                var color = Scale(baseColor, TileVariation.Brightness(type, gtx, gty) * _light.ShadeAt(gtx, gty));
                float rawDmg = chunk.DamagedCount > 0 ? chunk.DamageMid[tx, ty] : 0f;
                float dmgFrac = rawDmg > 0f ? MathF.Min(rawDmg / chunks.MaxHPFor(gtx, gty, type), 1f) : 0f;
                if (dmgFrac > 0f) color = Color.Lerp(color, Color.Black, dmgFrac * DamageDarkness);
                _tileColor[i] = color;

                int flags = 0;
                if (!_light.IsSolid(gtx - 1, gty)) flags |= EdgeLeft;
                if (!_light.IsSolid(gtx, gty - 1)) flags |= EdgeTop;
                if (!_light.IsSolid(gtx + 1, gty)) flags |= EdgeRight;
                if (!_light.IsSolid(gtx, gty + 1)) flags |= EdgeBottom;
                bool charged = chunk.ChargedCount > 0 && (chunk.Flags[tx, ty] & CellFlags.Charged) != 0;
                if (charged) flags |= TileCharged;
                _tileFlags[i] = (byte)(flags | 128);

                int x = gtx * T, y = gty * T;
                _spriteBatch.Draw(_pixel, new Rectangle(x, y, T, T),
                    charged ? Color.White : Color.Lerp(color, Color.Black, InteriorLineDarkness));
                if (charged || (flags & (EdgeLeft | EdgeTop | EdgeRight | EdgeBottom)) == 0) continue;
                var sil = Color.Lerp(baseColor, Color.Black, SilhouetteDarkness);
                if ((flags & EdgeLeft)   != 0) _spriteBatch.Draw(_pixel, new Rectangle(x, y, S, T), sil);
                if ((flags & EdgeRight)  != 0) _spriteBatch.Draw(_pixel, new Rectangle(x + T - S, y, S, T), sil);
                if ((flags & EdgeTop)    != 0) _spriteBatch.Draw(_pixel, new Rectangle(x, y, T, S), sil);
                if ((flags & EdgeBottom) != 0) _spriteBatch.Draw(_pixel, new Rectangle(x, y + T - S, T, S), sil);
            }

        // Pass 2 (atlas, or pixel without one): the fills, modulated by the rock grain
        // when present. A tile is up to three stacked strips — top highlight band, body,
        // underside shadow band — all cut from the tile's one grain patch, so the bands
        // keep the grain and the pass stays on a single texture. A SpriteBatch tint can
        // only darken, hence the highlight is a lighter tint colour, not a brighter one.
        for (int tx = tx0; tx <= tx1; tx++)
            for (int ty = ty0; ty <= ty1; ty++)
            {
                int i = tx * Chunk.Size + ty;
                int flags = _tileFlags[i];
                if (flags == 0) continue;
                int gtx = baseX + tx, gty = baseY + ty;
                var type = chunk.Tiles[tx, ty].Type;
                var color = _tileColor[i];
                // Charge tints AFTER damage so a charged tile that's also cracked still
                // reads as charged — the two are independent states, and the one the
                // player spent a whole meter on is the one that has to survive the mix.
                // It goes over the cap bands too, for the same reason.
                bool charged = (flags & TileCharged) != 0;

                int cellX = gtx * T, cellY = gty * T;
                int x0 = cellX + ((flags & EdgeLeft) != 0 ? S : 0);
                int y0 = cellY + ((flags & EdgeTop)  != 0 ? S : 0);
                int x1 = cellX + TileDrawSize, y1 = cellY + TileDrawSize;
                var src = Atlas != null ? Atlas.SourceFor(type, gtx, gty, TileDrawSize) : default;

                if ((flags & EdgeTop) != 0 && y1 - y0 > CapBandPx)
                {
                    FillStrip(new Rectangle(x0, y0, x1 - x0, CapBandPx), cellX, cellY, src,
                        Color.Lerp(color, CapLight, CapHighlight), charged);
                    y0 += CapBandPx;
                }
                if ((flags & EdgeBottom) != 0 && y1 - y0 > CapBandPx)
                {
                    FillStrip(new Rectangle(x0, y1 - CapBandPx, x1 - x0, CapBandPx), cellX, cellY, src,
                        Color.Lerp(color, Color.Black, CapShadow), charged);
                    y1 -= CapBandPx;
                }
                if (SideFaceShadow > 0f)
                {
                    var side = Color.Lerp(color, Color.Black, SideFaceShadow);
                    if ((flags & EdgeLeft) != 0 && x1 - x0 > TileGutter)
                    {
                        FillStrip(new Rectangle(x0, y0, TileGutter, y1 - y0), cellX, cellY, src, side, charged);
                        x0 += TileGutter;
                    }
                    if ((flags & EdgeRight) != 0 && x1 - x0 > TileGutter)
                    {
                        FillStrip(new Rectangle(x1 - TileGutter, y0, TileGutter, y1 - y0), cellX, cellY, src, side, charged);
                        x1 -= TileGutter;
                    }
                }
                FillStrip(new Rectangle(x0, y0, x1 - x0, y1 - y0), cellX, cellY, src, color, charged);
            }
    }

    // One strip of a tile's fill. `src` is the tile's whole grain patch (cell-sized,
    // 1:1 with pixels); the strip samples the part of it that it covers, so cutting a
    // fill into strips never shifts the grain.
    private void FillStrip(Rectangle dest, int cellX, int cellY, Rectangle src, Color color, bool charged)
    {
        if (charged) color = Color.Lerp(color, Color.White, ChargeTint);
        if (Atlas != null)
            _spriteBatch.Draw(Atlas.Texture, dest,
                new Rectangle(src.X + dest.X - cellX, src.Y + dest.Y - cellY, dest.Width, dest.Height), color);
        else
            _spriteBatch.Draw(_pixel, dest, color);
    }
}
