using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Root-blight tile art (Plans/TUTORIAL_PLAN.md §5). Render-only: reads ChunkMap.Blight and
// TerrainFrame, writes nothing back. A doomed player block inside a blight zone gets the
// block-eater's vine look, sped up to the blight's short delay and in root-wood colours:
// root hairs creep in from all four edges and close over the cell as its time runs out.
// Cancelled sprouts (RootBlight.Snatched) get their own beat: root hairs whip in from
// the cell's solid neighbours (all four edges when it has none), lash around a ghost of
// the block, then drag it into the wall, shrinking it to nothing over the snatch
// lifetime. The cell is Empty the whole time; this is only a picture. Code-built from DrawContext lines, identical on DesktopGL and KNI.
public sealed class RootBlightRenderer
{
    private readonly DrawContext _dc;

    private static readonly Color RootDark  = new(46, 22, 10);
    private static readonly Color RootLight = new(132, 78, 44);
    private const float WashLo = 0.12f, WashHi = 0.55f;   // cell darkening at start / at the bite
    private const int   HairsPerEdge = 2;
    private const int   HairSegs = 3;

    public RootBlightRenderer(SpriteBatch sb, Texture2D pixel) => _dc = new DrawContext(sb, pixel);

    public void Draw(ChunkMap chunks, Camera camera, Viewport viewport, float time)
    {
        var blight = chunks.Blight;
        if (blight.DoomedCount == 0 && blight.SnatchedCount == 0) return;
        const float T = Chunk.TileSize;
        float halfW = viewport.Width  / (2f * camera.Zoom) + T;
        float halfH = viewport.Height / (2f * camera.Zoom) + T;
        int now = chunks.TerrainFrame;

        foreach (var kv in blight.Snatched)
        {
            var (gtx, gty) = kv.Key;
            if (chunks.GetCellState(gtx, gty) == TileState.Solid) continue;   // rebuilt over: nothing to show
            float left = gtx * T, top = gty * T;
            if (MathF.Abs(left - camera.Position.X) > halfW || MathF.Abs(top - camera.Position.Y) > halfH) continue;
            float p = Math.Clamp((now - kv.Value.Frame) / (float)RootBlight.SnatchLifetimeFrames, 0f, 1f);
            DrawSnatch(chunks, gtx, gty, left, top, kv.Value.Type, p, time);
        }

        foreach (var kv in blight.Doomed)
        {
            var (gtx, gty) = kv.Key;
            if (chunks.GetCellState(gtx, gty) != TileState.Solid) continue;
            float left = gtx * T, top = gty * T;
            if (MathF.Abs(left - camera.Position.X) > halfW || MathF.Abs(top - camera.Position.Y) > halfH) continue;
            float p = Math.Clamp((now - kv.Value) / (float)RootBlight.EatDelayFrames, 0f, 1f);
            DrawCell(gtx, gty, left, top, p, time);
        }
    }

    private void DrawCell(int gtx, int gty, float left, float top, float p, float time)
    {
        const float T = Chunk.TileSize;
        // Ease-out so the hairs lunge in and then clamp shut.
        float creep = 1f - (1f - p) * (1f - p);
        _dc.Box(new Vector2(left, top), new Vector2(T - 1, T - 1), RootDark * MathHelper.Lerp(WashLo, WashHi, p));

        var ctr = new Vector2(left + T * 0.5f, top + T * 0.5f);
        for (int edge = 0; edge < 4; edge++)
        {
            Vector2 a, b, dir;
            switch (edge)
            {
                case 0:  a = new(left, top);         b = new(left + T, top);     dir = new(0, 1);  break;
                case 1:  a = new(left, top + T);     b = new(left + T, top + T); dir = new(0, -1); break;
                case 2:  a = new(left, top);         b = new(left, top + T);     dir = new(1, 0);  break;
                default: a = new(left + T, top);     b = new(left + T, top + T); dir = new(-1, 0); break;
            }
            var perp = new Vector2(-dir.Y, dir.X);
            for (int i = 0; i < HairsPerEdge; i++)
            {
                float h0 = Hash01(gtx, gty, edge * 8 + i, 0), h1 = Hash01(gtx, gty, edge * 8 + i, 1);
                var start = Vector2.Lerp(a, b, 0.2f + 0.6f * h0);
                // Aim at the centre so the hairs meet as the cell closes.
                var d = Vector2.Normalize(ctr - start + perp * (h1 - 0.5f) * 2f);
                float len = Vector2.Distance(start, ctr) * (0.95f + 0.2f * h1) * creep;
                if (len < 0.5f) continue;
                var pp = new Vector2(-d.Y, d.X);
                float wig = T * 0.08f * (0.5f + h1);
                float twitch = 0.4f * MathF.Sin(time * 9f + h0 * 6.28f);
                Vector2 prev = start;
                for (int s = 1; s <= HairSegs; s++)
                {
                    float f = s / (float)HairSegs;
                    var q = start + d * (len * f) + pp * (MathF.Sin(f * 4.7f + h1 * 6.28f) * wig + twitch * f);
                    float th = MathF.Max(1f, (1f + p) * (1.1f - 0.5f * f));
                    _dc.Line(prev, q, RootDark, th + 1f);
                    _dc.Line(prev, q, RootLight, th);
                    prev = q;
                }
            }
        }
    }

    // Snatch phases (fractions of the lifetime): hairs lash in, then haul the ghost away.
    private const float LashEnd = 0.35f;
    private static readonly (int dx, int dy)[] Sides = { (0, 1), (-1, 0), (1, 0), (0, -1) };

    private void DrawSnatch(ChunkMap chunks, int gtx, int gty, float left, float top, TileType type,
                            float p, float time)
    {
        const float T = Chunk.TileSize;
        var ctr = new Vector2(left + T * 0.5f, top + T * 0.5f);

        // Anchor sides: the solid neighbours the roots come out of.
        Span<bool> from = stackalloc bool[4];
        int nFrom = 0;
        for (int i = 0; i < 4; i++)
            if (chunks.GetCellState(gtx + Sides[i].dx, gty + Sides[i].dy) == TileState.Solid) { from[i] = true; nFrom++; }
        if (nFrom == 0) for (int i = 0; i < 4; i++) from[i] = true;

        // Where the ghost is dragged: toward the anchors (centre stays put when they cancel
        // out, e.g. all four, so it is crushed in place).
        var pull = Vector2.Zero;
        for (int i = 0; i < 4; i++) if (from[i]) pull += new Vector2(Sides[i].dx, Sides[i].dy);
        if (nFrom == 0 || pull.LengthSquared() < 1e-4f) pull = Vector2.Zero; else pull = Vector2.Normalize(pull);

        float lash = Math.Clamp(p / LashEnd, 0f, 1f);
        lash = 1f - (1f - lash) * (1f - lash) * (1f - lash);          // snaps in fast
        float haul = Math.Clamp((p - LashEnd) / (1f - LashEnd), 0f, 1f);
        haul = haul * haul;                                            // then a hard yank
        float size = T * (1f - haul) * (1f + 0.08f * MathF.Sin(p * 40f) * (1f - haul));
        var gc = ctr + pull * (T * 0.9f * haul);

        // Ghost of the block, tinted toward root and fading as it goes.
        var ghost = Color.Lerp(TilePalette.BaseColor(type), RootDark, 0.25f + 0.45f * haul) * (0.85f * (1f - 0.6f * haul));
        if (size > 0.5f)
        {
            _dc.Box(gc - new Vector2(size * 0.5f), new Vector2(size, size), ghost);
            _dc.Box(gc - new Vector2(size * 0.5f), new Vector2(size, size * 0.18f), Color.White * (0.25f * (1f - haul)));
        }

        // Hairs: from each anchor edge, out to (and wrapping) the ghost.
        for (int side = 0; side < 4; side++)
        {
            if (!from[side]) continue;
            var (dx, dy) = Sides[side];
            var edgeMid = ctr + new Vector2(dx, dy) * (T * 0.5f);
            var along = new Vector2(-dy, dx);
            for (int i = 0; i < 3; i++)
            {
                float h0 = Hash01(gtx, gty, side * 8 + i, 3), h1 = Hash01(gtx, gty, side * 8 + i, 4);
                var start = edgeMid + along * (T * (h0 - 0.5f) * 0.9f);
                // Target: a point on the ghost's far half, so the hairs wrap over it.
                var target = gc - new Vector2(dx, dy) * (size * 0.35f) + along * (size * (h1 - 0.5f) * 0.8f);
                var end = Vector2.Lerp(start, target, lash);
                var d = end - start;
                float len = d.Length();
                if (len < 0.5f) continue;
                d /= len;
                var pp = new Vector2(-d.Y, d.X);
                float whip = T * 0.22f * (1f - lash) * MathF.Sin(time * 30f + h0 * 6.28f) + T * 0.06f * (h1 - 0.5f);
                float th = 1.2f + 0.8f * lash;
                Vector2 prev = start;
                for (int s = 1; s <= HairSegs; s++)
                {
                    float f = s / (float)HairSegs;
                    var q = start + d * (len * f) + pp * (MathF.Sin(f * MathF.PI) * whip);
                    _dc.Line(prev, q, RootDark, th + 1f);
                    _dc.Line(prev, q, RootLight, th);
                    prev = q;
                }
            }
        }
    }

    // Stable per-cell, per-hair pseudo-random in [0, 1). Render-only.
    private static float Hash01(int gtx, int gty, int i, int salt)
    {
        uint h = (uint)(gtx * 73856093) ^ (uint)(gty * 19349663) ^ (uint)(i * 83492791) ^ (uint)(salt * 2654435761u);
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return (h & 0xFFFFFF) / 16777216f;
    }
}
