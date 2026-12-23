using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Geometry for the mid-plane overlays. Only the exposed faces of rotten ground
// carry a permanent mark. Living roots draw exclusively from the broken set.
internal readonly struct CellOverlayRenderer
{
    private readonly PrimitiveBatch _batch;
    private readonly float _pixel;
    private readonly BiomeSkin _skin;
    private readonly TileTextureAtlas _grain;
    private static readonly Color Ink = new(33, 28, 36);
    private static readonly Color Edge = new(242, 217, 187);
    private static readonly Color Amber = new(255, 228, 165);
    private static readonly Color Plum = new(53, 35, 48);

    internal CellOverlayRenderer(PrimitiveBatch batch, float zoom, BiomeSkin skin, TileTextureAtlas grain)
    {
        _batch = batch;
        _pixel = 1f / zoom;
        _skin = skin;
        _grain = grain;
    }

    // At the end of decay the pieces REPLACE the fill, outline and ownership
    // marker. Let the background show through the actual gaps between them.
    internal const float SplitAt = .77f;
    internal static bool Splitting(ChunkMap map, int x, int y)
        => map.RotOverlay.DecayingCount != 0 &&
           map.RotOverlay.TryGetDecay(x, y, out float p, map.TerrainFrame) && p >= SplitAt;

    internal static byte Contact(ChunkMap map, int x, int y)
    {
        var rot = map.RotOverlay;
        bool Source(int a, int b) => rot.Has(a, b) || rot.RawDecaying.ContainsKey((a, b));
        if (Source(x, y + 1)) return BlockEaterInfection.FromBelow;
        if (Source(x, y - 1)) return BlockEaterInfection.FromAbove;
        if (Source(x - 1, y)) return BlockEaterInfection.FromLeft;
        if (Source(x + 1, y)) return BlockEaterInfection.FromRight;
        return BlockEaterInfection.FromBelow;
    }

    internal void DrawActive(ChunkMap map, Rectangle visible, TerrainLightField light)
    {
        int now = map.TerrainFrame;
        var roots = map.LivingRoots;
        foreach (var ((x, y), broken) in roots.RawBroken)
        {
            if (!visible.Contains(x, y) || map.GetCellState(x, y) != TileState.Empty ||
                !map.TryGetLivingRootStatic(x, y, out var type, out var frames)) continue;
            float p = roots.RegenProgress(broken, frames, now);
            var tile = new OverlayTile(x, y);
            float shade = light.ShadeAt(x, y);
            Pieces(tile, x, y, type, shade, (.83f - p) / .83f, true);
            float fade = 1 - Ease((p - .48f) / .5f);
            if (fade > 0)
            {
                for (int i = 0; i < 5; i++)
                {
                    var branch = tile.Pattern.Branches[i];
                    float reach = (p - branch.Start * .54f) / (branch.Duration * .8f);
                    Trace(tile, branch.Points, reach, 5 * branch.Width, new Color(92, 60, 37) * fade);
                    Trace(tile, branch.Points, reach, 2.4f * branch.Width, Amber * fade);
                }
            }
            Chips(tile, 1 - p, true);
        }
        foreach (var ((x, y), state) in map.RotOverlay.RawDecaying)
        {
            if (!visible.Contains(x, y)) continue;
            var cell = map.GetCellState(x, y);
            if (cell is not (TileState.Solid or TileState.Sprouting)) continue;
            float p = Math.Clamp((now - state.StartFrame) / (float)Math.Max(1, state.DurationFrames), 0, 1);
            var tile = new OverlayTile(x, y, Contact(map, x, y));
            float shade = light.ShadeAt(x, y);
            if (p >= SplitAt)
                Pieces(tile, x, y, map.GetCellType(x, y), shade, (p - SplitAt) / (1 - SplitAt), false);
            Cracks(tile, MathF.Pow(p, .78f), new Color(131, 96, 120), shade, 1 - Ease((p - .78f) / .12f));
            Chips(tile, p, false);
        }
    }

    private static float Ease(float t) => MathHelper.SmoothStep(0, 1, Math.Clamp(t, 0, 1));

    private void Pieces(OverlayTile tile, int x, int y, TileType type,
                        float shade, float spread, bool returning)
    {
        if (spread >= 1) return;
        var color = Material(x, y, type, shade, out var src, out var texel);
        for (int i = 0; i < tile.Pattern.Pieces.Length; i++)
        {
            var piece = tile.Pattern.Pieces[i];
            float t = Ease((spread - tile.Sample(i) * .19f) / .81f);
            if (t >= 1) continue;
            var center = tile.World(piece.Center);
            var delta = new Vector2((center.X - tile.Center.X) * t * .42f,
                                    OverlayTile.Unit * (returning ? 24 * t : t * t * 48 - 17 * t));
            float angle = (tile.Sample(i + 18) - .5f) * t * 1.5f;
            Place(tile, piece, center + delta, angle, 1 - t, color, src, texel);
        }
        _batch.SetTexture(null);
    }

    // The block's own painted fill: binds its texture, returns the lit tint.
    private Color Material(int x, int y, TileType type, float shade, out Rectangle src, out Vector2 texel)
    {
        var tex = _skin?.Texture ?? _grain?.Texture;
        src = _skin?.Source(type, x, y) ?? _grain?.SourceFor(type, x, y, ChunkRenderer.TileDrawSize) ?? default;
        texel = tex == null ? Vector2.Zero : new Vector2(1f / tex.Width, 1f / tex.Height);
        var color = _skin != null && _skin.IsPainted(type) ? Color.White : TilePalette.BaseColor(type);
        _batch.SetTexture(tex);
        return new Color(color.ToVector3() * (TileVariation.Brightness(type, x, y) * shade));
    }

    private void Place(OverlayTile tile, TileFracture.Piece piece, Vector2 at, float angle, float scale,
                       Color color, Rectangle src, Vector2 texel)
    {
        var center = tile.World(piece.Center);
        float cos = MathF.Cos(angle) * scale, sin = MathF.Sin(angle) * scale;
        foreach (var vertex in piece.Triangles)
        {
            var local = tile.World(vertex) - center;
            var dest = at + new Vector2(local.X * cos - local.Y * sin, local.X * sin + local.Y * cos);
            var uv = tile.Offset(vertex) * .01f + new Vector2(.5f);
            uv = new Vector2(src.X + uv.X * src.Width, src.Y + uv.Y * src.Height) * texel;
            _batch.Vertex(dest, color, uv);
        }
    }

    // One fragment of a broken block, anywhere: painted with the block's material, or flat colour.
    // The painted one leaves the material bound, so a run of them is one draw; Plain() ends the run.
    internal void Plain() => _batch.SetTexture(null);
    internal void Fragment(OverlayTile tile, int piece, Vector2 at, float angle, float scale,
                           int x, int y, TileType type, float shade, float alpha)
    {
        var color = Material(x, y, type, shade, out var src, out var texel);
        Place(tile, tile.Pattern.Pieces[piece], at, angle, scale, color * alpha, src, texel);
    }

    internal void Fragment(OverlayTile tile, int piece, Vector2 at, float angle, float scale, Color color)
        => Place(tile, tile.Pattern.Pieces[piece], at, angle, scale, color, default, Vector2.Zero);

    internal void Cracks(OverlayTile tile, float p, Color tint, float shade, float fade = 1)
    {
        if (fade <= 0 || p <= 0) return;
        float width = 2.5f + 5 * p;
        var highlight = Edge * ((.3f + .15f * shade) * fade);
        var offset = new Vector2(1.2f, 1.6f) * OverlayTile.Unit;
        foreach (var b in tile.Pattern.Branches)
        {
            if (p <= b.Start) continue;
            float t = (p - b.Start) / b.Duration;
            float w = width * b.Width;
            Trace(tile, b.Points, t, w * 1.26f, highlight, offset);
            Trace(tile, b.Points, t, w, Ink * fade);
            Trace(tile, b.Points, t, w * .29f, tint * (.72f * fade));
        }
    }

    // A one-screen-pixel feather keeps the fine tips visible at low zoom.
    private void Trace(OverlayTile tile, ReadOnlySpan<Vector2> points, float t, float width,
                       Color color, Vector2 offset = default)
    {
        if (t <= 0) return;
        float end = Math.Min(1, t) * (points.Length - 1);
        float Radius(float i) => OverlayTile.Unit * .5f * width * (1 - .63f * i / end) * Math.Clamp((end - i) * 1.8f, 0, 1);
        for (int i = 0; i < end; i++)
        {
            var a = tile.World(points[i]) + offset;
            float u = Math.Min(1, end - i);
            var b = Vector2.Lerp(a, tile.World(points[i + 1]) + offset, u);
            var normal = new Vector2(a.Y - b.Y, b.X - a.X);
            float len = normal.Length();
            if (len < .0001f) continue;
            normal /= len;
            float ra = Radius(i), rb = Radius(i + u), edge = .5f * _pixel;
            var ca = color * Math.Min(1, ra / edge);
            var cb = color * Math.Min(1, rb / edge);
            var ia = normal * Math.Max(0, ra - edge);
            var ib = normal * Math.Max(0, rb - edge);
            var oa = normal * (ra + edge);
            var ob = normal * (rb + edge);
            if (ra > edge || rb > edge)
                _batch.Quad(a - ia, a + ia, b + ib, b - ib, ca, ca, cb, cb);
            _batch.Quad(a + ia, a + oa, b + ob, b + ib, ca, Color.Transparent, Color.Transparent, cb);
            _batch.Quad(a - ia, a - oa, b - ob, b - ib, ca, Color.Transparent, Color.Transparent, cb);
        }
    }

    // Local bottom is the exposed edge. Chips drift away along the face normal.
    internal void RotEdge(OverlayTile tile, float time)
    {
        float f = tile.Sample(17), x = 22 + 52 * f, y = 12 + 27 * tile.Sample(41);
        int dir = tile.Seed % 3 == 0 ? -1 : 1;
        Span<Vector2> pts = stackalloc Vector2[] {
            new(x,100),new(x-8*dir,100-y*.43f),new(x+2*dir,100-y*.6f),new(x-(9+f*5)*dir,100-y) };
        Trace(tile, pts, 1, 6, new Color(216, 173, 188) * .82f, new Vector2(1, 1) * OverlayTile.Unit);
        Trace(tile, pts, 1, 5.4f, Plum);
        _batch.Triangle(tile.World(x - 10, 100), tile.World(x + 6, 100), tile.World(pts[1]), Plum);
        Trace(tile, [pts[1], new(x - 16 * dir, 100 - y * .4f), new(x - 23 * dir, 100 - y * .61f)], 1, 3, Plum);
        if (f > .4f) Trace(tile, [new(x - 24, 100), new(x - 31, 93), new(x - 28, 83)], 1, 3.4f, Plum);
        if (f < .38f) return;
        float t = (time * .7f + tile.Sample(2)) % 1;
        Chip(tile.World(x + 7 * t, 106 + 33 * t), 4, t * 4, Plum * MathF.Sin(t * MathF.PI));
    }

    private void Chips(OverlayTile tile, float p, bool returning)
    {
        for (int i = 0; i < 13; i++)
        {
            float r = tile.Sample(i + 48), t = (p - .32f - .35f * r) / .33f;
            if (t <= 0 || t >= 1) continue;
            int side = i % 2 == 0 ? -1 : 1;
            float x = 50 + side * (31 + tile.Sample(i) * 19 + t * (18 + r * 26));
            float y = 85 - 73 * r - (26 + tile.Sample(i + 73) * 30) * t + 67 * t * t;
            Chip(tile.World(x, y), (2 + r * 4) * MathF.Sin(t * MathF.PI), i + side * t * 5,
                 returning ? Amber : i % 4 == 0 ? Edge : Ink);
        }
    }

    private void Chip(Vector2 p, float size, float angle, Color color)
    {
        var u = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * (size * OverlayTile.Unit);
        var v = new Vector2(-u.Y, u.X);
        _batch.Triangle(p - u, p + .8f * u - .65f * v, p + .1f * u + .9f * v, color);
    }
}
