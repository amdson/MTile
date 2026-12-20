using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Render-only terrain lighting, after Terraria's: one brightness value per cell in the
// visible window. Cells with open sky straight above them are the light source; light
// then spreads cell to cell, losing a little through air and a lot through solid. Tiles
// and the back wall are tinted by it, so a surface is bright, the inside of the rock is
// dark, a shaft fades with depth, and a cave is only as bright as its route to the sky.
//
// Sky light only: nothing in the world emits yet. Characters, attacks and telegraphs are
// NOT lit by this — a fight in a tunnel has to stay readable — and MinLight keeps the
// terrain itself from ever going black.
//
// Rebuilt from scratch every frame rather than invalidated on tile events: the window is
// a few thousand cells, and a field that is a pure function of the terrain it was handed
// cannot go stale across a rollback restore. Reads the sim, writes nothing.
public sealed class TerrainLightField
{
    // Light kept per cell of open air it crosses. 0.9 → half brightness about 7 cells in.
    public const float AirDecay = 0.90f;
    // Light kept per cell of solid it crosses: reaches only a few tiles into rock.
    public const float SolidDecay = 0.62f;
    // Light kept per cell of leafy foliage or plank bridges it crosses: sunlight filters
    // through tree canopies, casting dappled forest shade below without dropping below
    // BackWallRenderer.DarkStart (0.55) and falsely painting cave wall in open air.
    public const float FoliageDecay = 0.93f;
    // Brightness of terrain that receives no light at all (fully lit = 1).
    public const float MinLight = 0.30f;
    // Cells computed beyond the visible window, so light arriving from just off screen is
    // right. Light from further away than this is lost; at AirDecay^Margin it is faint.
    public const int Margin = 16;
    // How far above the window a column is checked for a roof before it is called open sky.
    private const int SkyScanCells = 48;
    // Raster sweeps (each a forward + a backward pass). Every extra round lets light
    // bend round one more corner; three is enough for anything that fits on screen.
    private const int Rounds = 3;

    public const byte Open = 0, Solid = 1, Unloaded = 2, Foliage = 3;

    // Per-stage light floor, 0..1 (Stage.AmbientLight): a sealed level has no route to
    // the sky, so without it every cell sits at MinLight. Applied where light is read,
    // not where it spreads. 0 = sky light only.
    public float Ambient;

    // Light a Glowstone block gives off (1 = as bright as open sky); it then spreads and
    // decays through air and rock exactly like sky light.
    public const float EmitLight = 1f;

    private byte[]  _kind  = Array.Empty<byte>();
    // Cells holding a light-source block on any layer (classified with _kind).
    private bool[]  _emit  = Array.Empty<bool>();
    private bool    _anyEmit;
    private float[] _light = Array.Empty<float>();
    private int _minX, _minY, _w, _h;

    // The -1 / +1 block layers over the same window (LayerBack | LayerFront per cell), and
    // the canopy shade they cast (1 = none). Kept apart from _kind / _light on purpose:
    // the back wall and grass read z = 0 only, so a canopy can never paint cave wall in
    // open air, however thick it is.
    public const byte LayerBack = 1, LayerFront = 2;
    private byte[]  _layer  = Array.Empty<byte>();
    private float[] _canopy = Array.Empty<float>();
    // Per column, scratch: sky and canopy carried down from the scan above the window.
    private float[] _colSky = Array.Empty<float>(), _colCanopy = Array.Empty<float>(), _rowScratch = Array.Empty<float>();
    // Which chunks of the window hold any -1 / +1 block (same bits), so the layer draw
    // passes skip empty chunks without scanning them.
    private byte[] _chunkLayers = Array.Empty<byte>();
    private int _cx0, _cy0, _cw, _ch;
    private byte _anyLayers;
    private bool _hasCanopy;

    // Diagonal steps are longer, so they lose light as a step of length sqrt(2) would.
    private static readonly float AirDiag     = MathF.Pow(AirDecay, 1.4142f);
    private static readonly float SolidDiag   = MathF.Pow(SolidDecay, 1.4142f);
    private static readonly float FoliageDiag = MathF.Pow(FoliageDecay, 1.4142f);

    // Recompute for the inclusive cell window [min, max]. The caller passes the VISIBLE
    // window; the margin is added here.
    public void Update(ChunkMap chunks, int minGtx, int minGty, int maxGtx, int maxGty)
    {
        _minX = minGtx - Margin;
        _minY = minGty - Margin;
        _w = Math.Max(0, maxGtx - minGtx + 1) + 2 * Margin;
        _h = Math.Max(0, maxGty - minGty + 1) + 2 * Margin;
        if (_kind.Length < _w * _h)
        {
            _kind = new byte[_w * _h]; _light = new float[_w * _h]; _emit = new bool[_w * _h];
            _layer = new byte[_w * _h]; _canopy = new float[_w * _h];
        }
        if (_colSky.Length < _w) { _colSky = new float[_w]; _colCanopy = new float[_w]; _rowScratch = new float[_w]; }

        // Classify chunk by chunk — one dictionary lookup per chunk, not per cell. The
        // -1 / +1 layers are classified in the same pass.
        int maxX = _minX + _w - 1, maxY = _minY + _h - 1;
        int cx0 = FloorDiv(_minX, Chunk.Size), cx1 = FloorDiv(maxX, Chunk.Size);
        int cy0 = FloorDiv(_minY, Chunk.Size), cy1 = FloorDiv(maxY, Chunk.Size);
        _cx0 = cx0; _cy0 = cy0; _cw = cx1 - cx0 + 1; _ch = cy1 - cy0 + 1;
        if (_chunkLayers.Length < _cw * _ch) _chunkLayers = new byte[_cw * _ch];
        _anyLayers = 0;
        _anyEmit = false;
        for (int cy = cy0; cy <= cy1; cy++)
        for (int cx = cx0; cx <= cx1; cx++)
        {
            chunks.TryGet(new Point(cx, cy), out var chunk);
            int gx0 = Math.Max(_minX, cx * Chunk.Size), gx1 = Math.Min(maxX, cx * Chunk.Size + Chunk.Size - 1);
            int gy0 = Math.Max(_minY, cy * Chunk.Size), gy1 = Math.Min(maxY, cy * Chunk.Size + Chunk.Size - 1);
            byte chunkBits = 0;
            for (int gy = gy0; gy <= gy1; gy++)
            {
                int row = (gy - _minY) * _w - _minX;
                int ty = gy - cy * Chunk.Size;
                for (int gx = gx0; gx <= gx1; gx++)
                {
                    if (chunk == null) { _kind[row + gx] = Unloaded; _layer[row + gx] = 0; _emit[row + gx] = false; continue; }
                    int tx = gx - cx * Chunk.Size;
                    ref var tile = ref chunk.Tiles[tx, ty];
                    _kind[row + gx] = tile.State != TileState.Solid ? Open
                        : tile.Type is TileType.Leaves or TileType.Planks ? Foliage : Solid;
                    byte bits = 0;
                    if (chunk.BackTiles[tx, ty].State == TileState.Solid)  bits |= LayerBack;
                    if (chunk.FrontTiles[tx, ty].State == TileState.Solid) bits |= LayerFront;
                    _layer[row + gx] = bits;
                    bool emit = (tile.State == TileState.Solid && tile.Type == TileType.Glowstone)
                        || ((bits & LayerBack)  != 0 && chunk.BackTiles[tx, ty].Type  == TileType.Glowstone)
                        || ((bits & LayerFront) != 0 && chunk.FrontTiles[tx, ty].Type == TileType.Glowstone);
                    _emit[row + gx] = emit;
                    _anyEmit |= emit;
                    chunkBits |= bits;
                }
            }
            _chunkLayers[(cy - cy0) * _cw + (cx - cx0)] = chunkBits;
            _anyLayers |= chunkBits;
        }

        // Above the window: what each column's sky and canopy shade are by the time they
        // reach its top row. Walked chunk by chunk, top-down within each column. An
        // unloaded cell is air here — the space above a stage usually has no chunks at
        // all, and that is exactly where the sky is.
        for (int x = 0; x < _w; x++) { _colSky[x] = 1f; _colCanopy[x] = 1f; }
        int scanTop = _minY - SkyScanCells, scanBot = _minY - 1;
        for (int cy = FloorDiv(scanTop, Chunk.Size); cy <= FloorDiv(scanBot, Chunk.Size); cy++)
        for (int cx = cx0; cx <= cx1; cx++)
        {
            if (!chunks.TryGet(new Point(cx, cy), out var chunk)) continue;
            int gx0 = Math.Max(_minX, cx * Chunk.Size), gx1 = Math.Min(maxX, cx * Chunk.Size + Chunk.Size - 1);
            int gy0 = Math.Max(scanTop, cy * Chunk.Size), gy1 = Math.Min(scanBot, cy * Chunk.Size + Chunk.Size - 1);
            for (int gy = gy0; gy <= gy1; gy++)
            {
                int ty = gy - cy * Chunk.Size;
                for (int gx = gx0; gx <= gx1; gx++)
                {
                    int x = gx - _minX, tx = gx - cx * Chunk.Size;
                    ref var tile = ref chunk.Tiles[tx, ty];
                    bool solid = tile.State == TileState.Solid;
                    bool foliage = tile.Type is TileType.Leaves or TileType.Planks;
                    // Sky: foliage attenuates partially, so dappled light reaches under it.
                    if (solid) _colSky[x] = foliage ? _colSky[x] * FoliageDecay : 0f;
                    _colCanopy[x] = CanopyStep(_colCanopy[x], solid && !foliage,
                        chunk.BackTiles[tx, ty].State == TileState.Solid,
                        chunk.FrontTiles[tx, ty].State == TileState.Solid);
                }
            }
        }

        // Sky: every cell is lit until the first solid one; foliage attenuates it.
        for (int x = 0; x < _w; x++)
        {
            float sky = _colSky[x];
            for (int y = 0; y < _h; y++)
            {
                int i = y * _w + x;
                byte k = _kind[i];
                if (k == Solid) sky = 0f;
                else if (k == Foliage) sky *= FoliageDecay;
                _light[i] = sky;
            }
        }

        // Light-source blocks: seeded after the sky so a buried one still shines.
        if (_anyEmit)
            for (int i = 0, n = _w * _h; i < n; i++)
                if (_emit[i]) _light[i] = MathF.Max(_light[i], EmitLight);

        UpdateCanopy();

        // Spread. Each cell takes the brightest neighbour's light times what its own
        // material lets through. Forward then backward raster passes, like a chamfer
        // distance transform, with diagonals so the falloff is round, not diamond-shaped.
        for (int round = 0; round < Rounds; round++)
        {
            for (int y = 0; y < _h; y++)
            for (int x = 0; x < _w; x++)
            {
                int i = y * _w + x;
                float l = _light[i];
                if (l >= 1f) continue;
                byte k = _kind[i];
                float o = k == Solid ? SolidDecay : k == Foliage ? FoliageDecay : AirDecay;
                float d = k == Solid ? SolidDiag  : k == Foliage ? FoliageDiag  : AirDiag;
                if (x > 0) l = MathF.Max(l, _light[i - 1] * o);
                if (y > 0)
                {
                    l = MathF.Max(l, _light[i - _w] * o);
                    if (x > 0)      l = MathF.Max(l, _light[i - _w - 1] * d);
                    if (x < _w - 1) l = MathF.Max(l, _light[i - _w + 1] * d);
                }
                _light[i] = l;
            }
            for (int y = _h - 1; y >= 0; y--)
            for (int x = _w - 1; x >= 0; x--)
            {
                int i = y * _w + x;
                float l = _light[i];
                if (l >= 1f) continue;
                byte k = _kind[i];
                float o = k == Solid ? SolidDecay : k == Foliage ? FoliageDecay : AirDecay;
                float d = k == Solid ? SolidDiag  : k == Foliage ? FoliageDiag  : AirDiag;
                if (x < _w - 1) l = MathF.Max(l, _light[i + 1] * o);
                if (y < _h - 1)
                {
                    l = MathF.Max(l, _light[i + _w] * o);
                    if (x < _w - 1) l = MathF.Max(l, _light[i + _w + 1] * d);
                    if (x > 0)      l = MathF.Max(l, _light[i + _w - 1] * d);
                }
                _light[i] = l;
            }
        }
    }

    // One cell down a column of the canopy shade: the cell's -1 / +1 blocks dim what
    // passes below them. A z = 0 solid block ends the shade: below the ground the light is
    // what spread in from the side, which the canopy did not touch.
    private static float CanopyStep(float shade, bool midSolid, bool back, bool front)
    {
        if (midSolid) return 1f;
        if (front) shade *= TerrainLayerLook.LeafShade;
        if (back)  shade = MathF.Min(shade, TerrainLayerLook.TrunkShade);
        return shade;
    }

    // Canopy shade over the window: per column, what the layer blocks strictly above each
    // cell let through (so a crown's outer leaves are fully lit), floored, then blurred
    // sideways so the shadow has soft sides. Skipped outright with no layer blocks.
    private void UpdateCanopy()
    {
        bool anyAbove = false;
        for (int x = 0; x < _w; x++) anyAbove |= _colCanopy[x] < 1f;
        _hasCanopy = _anyLayers != 0 || anyAbove;
        if (!_hasCanopy) return;
        for (int x = 0; x < _w; x++)
        {
            float c = _colCanopy[x];
            for (int y = 0; y < _h; y++)
            {
                int i = y * _w + x;
                _canopy[i] = MathF.Max(c, TerrainLayerLook.CanopyFloor);
                byte l = _layer[i];
                c = CanopyStep(c, _kind[i] == Solid, (l & LayerBack) != 0, (l & LayerFront) != 0);
            }
        }
        const int R = TerrainLayerLook.CanopyBlur;
        if (R <= 0) return;
        for (int y = 0; y < _h; y++)
        {
            int row = y * _w;
            for (int x = 0; x < _w; x++) _rowScratch[x] = _canopy[row + x];
            for (int x = 0; x < _w; x++)
            {
                // Triangle weights R+1-|d|, clamped at the window edge.
                float sum = 0f, wsum = 0f;
                for (int d = -R; d <= R; d++)
                {
                    int xx = Math.Clamp(x + d, 0, _w - 1);
                    float wgt = R + 1 - Math.Abs(d);
                    sum += _rowScratch[xx] * wgt; wsum += wgt;
                }
                _canopy[row + x] = sum / wsum;
            }
        }
    }

    // Canopy shade at a cell, CanopyFloor..1; 1 outside the window.
    public float CanopyAt(int gtx, int gty)
    {
        int x = gtx - _minX, y = gty - _minY;
        return _hasCanopy && (uint)x < (uint)_w && (uint)y < (uint)_h ? _canopy[y * _w + x] : 1f;
    }

    // Does any loaded chunk in the window hold a -1 / +1 block? `bit` is LayerBack or
    // LayerFront.
    public bool AnyLayer(byte bit) => (_anyLayers & bit) != 0;

    // Does this chunk (by chunk coordinates) hold a block on that layer within the
    // window? False for chunks outside it.
    public bool ChunkHasLayer(Point chunkPos, byte bit)
    {
        int x = chunkPos.X - _cx0, y = chunkPos.Y - _cy0;
        return (uint)x < (uint)_cw && (uint)y < (uint)_ch && (_chunkLayers[y * _cw + x] & bit) != 0;
    }

    public static byte LayerBit(TileZLayer z) => z == TileZLayer.Background ? LayerBack : z == TileZLayer.Foreground ? LayerFront : (byte)0;

    // "Draws no contour toward it" on a -1 / +1 layer: a block on the same layer, or the
    // unloaded edge of the world (or of the window), which is not a surface. Blocks on
    // other layers do not count: a canopy outlines itself against the dirt behind it.
    public bool IsLayerSolid(int gtx, int gty, TileZLayer z)
    {
        int x = gtx - _minX, y = gty - _minY;
        if ((uint)x >= (uint)_w || (uint)y >= (uint)_h) return true;
        int i = y * _w + x;
        return _kind[i] == Unloaded || (_layer[i] & LayerBit(z)) != 0;
    }

    // Fill brightness for a -1 / +1 block, times the canopy shade above it. Unlike
    // ShadeAt it does not assume the cell is solid on z = 0: in open air it is the air's
    // own light, where ShadeAt would divide out a SolidDecay step the air never paid and
    // light a trunk in a dim cave too brightly. Over z = 0 rock it is the rock's shade,
    // which already equals the light of the air beside it at a surface.
    public float LayerShadeAt(int gtx, int gty)
    {
        byte k = KindAt(gtx, gty);
        float b = k == Open || k == Unloaded ? Brightness(LightAt(gtx, gty)) : SolidShade(gtx, gty);
        return b * CanopyAt(gtx, gty);
    }

    // Open / Solid / Unloaded. Outside the window everything reads as Unloaded.
    public byte KindAt(int gtx, int gty)
    {
        int x = gtx - _minX, y = gty - _minY;
        return (uint)x < (uint)_w && (uint)y < (uint)_h ? _kind[y * _w + x] : Unloaded;
    }

    // "Draws no silhouette toward it": true for solid cells and for the unloaded edge of
    // the world, which is not a surface and must not be outlined like one.
    public bool IsSolid(int gtx, int gty) => KindAt(gtx, gty) != Open;

    // Raw light, 0..1. For an open cell this is how lit the air there is.
    public float LightAt(int gtx, int gty)
    {
        int x = gtx - _minX, y = gty - _minY;
        return (uint)x < (uint)_w && (uint)y < (uint)_h ? MathF.Max(Ambient, _light[y * _w + x]) : 1f;
    }

    // Fill brightness for a SOLID z = 0 cell. A solid cell's own value has already paid
    // one step of SolidDecay just for being solid, so divide it back out: a tile touching
    // full light is fully bright, and the falloff starts at the tile behind it. Times the
    // canopy shade (exactly 1 with no -1 / +1 blocks about).
    public float ShadeAt(int gtx, int gty) => SolidShade(gtx, gty) * CanopyAt(gtx, gty);

    private float SolidShade(int gtx, int gty)
    {
        float decay = KindAt(gtx, gty) == Foliage ? FoliageDecay : SolidDecay;
        return Brightness(MathF.Min(1f, LightAt(gtx, gty) / decay));
    }

    // Brightness for something standing IN the world at a world-space point (a character
    // vertex), bilinear between cell centres so it grades smoothly across a cave mouth.
    // Solid cells contribute their tile shade (without canopy shade: characters are not
    // dimmed by the leaves they stand behind), so feet resting on a floor take the
    // floor's brightness instead of the darker raw value inside the rock.
    public float BrightnessAtWorld(Vector2 world)
    {
        float fx = world.X / Chunk.TileSize - 0.5f, fy = world.Y / Chunk.TileSize - 0.5f;
        int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
        float tx = fx - x0, ty = fy - y0;
        float top = CellBrightness(x0, y0)     * (1f - tx) + CellBrightness(x0 + 1, y0)     * tx;
        float bot = CellBrightness(x0, y0 + 1) * (1f - tx) + CellBrightness(x0 + 1, y0 + 1) * tx;
        return top * (1f - ty) + bot * ty;
    }

    private float CellBrightness(int gtx, int gty)
    {
        byte k = KindAt(gtx, gty);
        return k == Solid || k == Foliage ? SolidShade(gtx, gty) : Brightness(LightAt(gtx, gty));
    }

    // Light → on-screen brightness multiplier, with the floor applied.
    public static float Brightness(float light) => MinLight + (1f - MinLight) * light;

    private static int FloorDiv(int n, int d) => n >= 0 ? n / d : -((-n + d - 1) / d);
}
