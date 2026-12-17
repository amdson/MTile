using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Every spike tile, drawn as hand-inked watercolor thorny brambles (ThornArt.SurfaceBase
// + SurfaceAccent): placed spikes are block-eating thorns (World/ThornRot.cs), while a
// planted patch (Plans/PLANT_SEEDS_PLAN.md §4.3, §10) is told apart by its Seed Crown
// mother root and glowing blossom bud. Render-only: reads ChunkMap.Thorns / SpikeSeeds /
// SpikeWear / the grid, writes nothing.
//
// Visual anatomy per cell, standing rooted on its supporting face (below preferred, then
// right block, left block, above — matching TileSpikeSeeds):
//   • armed clumps   — 5 asymmetric tangled thorny briar variants (flippable -> 10 looks)
//                      in sepia-inked earthy wood (Base) with razor-sharp team-colored
//                      barbs (Accent), rooted ~0.85 world px into the block face;
//   • runner bridges — when the next cell along the same supporting face belongs to the
//                      same bramble, a low creeping thorny vine weaves across the seam so
//                      a patch reads as one continuous briar hedge;
//   • seeding stub   — while unarmed (TileSpikeSeeds Seed phase), tender coiled woody
//                      shoots grow out with no glowing barbs; during Flash, the full
//                      clump pops out and its barbs blink crisp white;
//   • Seed Crown     — a patch's seed cell wears a taller gnarled root knot cradling a
//                      luminous team-tinted blossom bud (the target to slash to stop spread);
//   • withered       — offshoots of a patch whose seed is gone desaturate to dry ash wood;
//   • wear           — a spike chipped by a light poke visibly trims down a touch.
// Falls back gracefully to lightweight DrawContext brambles if PNG art is absent.
public sealed class ThornRenderer
{
    private static readonly Color FallbackBark     = new(78, 58, 40);
    private static readonly Color FallbackBarkDark = new(48, 36, 26);
    private static readonly Color FallbackLeaf     = new(58, 108, 52);
    private static readonly Color FallbackBudEye   = new(250, 240, 210);
    private static readonly Color WitherBaseTint   = new(166, 156, 144);
    private static readonly Color WitherBarbTint   = new(174, 164, 150);

    private const float RootSinkPx       = 0.90f;   // embeds base into turf/rock like GrassField.TuftSink
    private const float ClumpWorldSize   = Chunk.TileSize * 1.32f;
    private const float RunnerWorldSize  = Chunk.TileSize * 1.24f;
    private const float SproutWorldSize  = Chunk.TileSize * 1.28f;
    private const float CrownWorldSize   = Chunk.TileSize * 1.46f;
    private const float UnitScale        = 1f / ThornArt.SurfaceSlot;
    private const float BaseTeamPull     = 0.24f;
    private const float WitherGrey       = 0.55f;
    private const float StubScale        = 0.35f;
    private const int   FlashBlinkFrames = 3;

    private static readonly Vector2 SurfacePivot = new(ThornArt.SurfaceSlot * 0.5f, ThornArt.SurfaceBaseY);

    // Optional hand-inked surface bramble atlas (Game1 loads via ThornArt.Load).
    public ThornArt Art;

    private DrawContext _ctx;

    // Thorn-patch cells (a planted patch: Seed Crown + bud, withered once the seed is gone).
    // Two passes so Seed Crowns always stand cleanly in front of neighbouring clumps.
    public void Draw(SpriteBatch sb, Texture2D pixel, ChunkMap chunks,
                     Vector2 viewCenter, float halfW, float halfH, TerrainLightField light = null)
    {
        if (chunks.Thorns.CellCount == 0) return;
        Begin(sb, pixel);
        const float T = Chunk.TileSize;
        for (int pass = 0; pass < 2; pass++)
        foreach (var (cell, _) in chunks.Thorns.CellEntries)
        {
            var (gtx, gty) = cell;
            if (chunks.GetCellState(gtx, gty) != TileState.Spike) continue;
            if (MathF.Abs((gtx + 0.5f) * T - viewCenter.X) > halfW || MathF.Abs((gty + 0.5f) * T - viewCenter.Y) > halfH) continue;
            if (!chunks.Thorns.TryGetCell(gtx, gty, out var patch)) continue;
            bool seed = patch.SeedGtx == gtx && patch.SeedGty == gty;
            if ((pass == 1) != seed) continue;
            DrawCell(sb, chunks, gtx, gty, patch.Team, seed, !patch.Spreading, patch.Id, light);
        }
    }

    // A spike tile outside any patch: placed, left by a crystal wave, or grown by ThornRot.
    // Caller has checked the cell and culled it.
    public void DrawPlaced(SpriteBatch sb, Texture2D pixel, ChunkMap chunks, int gtx, int gty,
                           int team, TerrainLightField light = null)
    {
        Begin(sb, pixel);
        DrawCell(sb, chunks, gtx, gty, team, seed: false, withered: false, patchId: 0, light);
    }

    private void Begin(SpriteBatch sb, Texture2D pixel)
    {
        if (_ctx == null || _ctx.SpriteBatch != sb || _ctx.Pixel != pixel) _ctx = new DrawContext(sb, pixel);
    }

    // patchId 0 = no patch (ThornPatches ids start at 1).
    private static bool SameBramble(ChunkMap chunks, int gtx, int gty, int team, int patchId)
        => chunks.Thorns.TryGetCell(gtx, gty, out var p)
            ? p.Id == patchId
            : patchId == 0 && chunks.GetCellState(gtx, gty) == TileState.Spike && chunks.GetCellTeam(gtx, gty) == team;

    private static bool TrySupportNormal(ChunkMap chunks, int gtx, int gty, out Vector2 n)
    {
        if      (chunks.GetCellState(gtx, gty + 1) == TileState.Solid) { n = new Vector2(0, -1); return true; }
        else if (chunks.GetCellState(gtx + 1, gty) == TileState.Solid) { n = new Vector2(-1, 0); return true; }
        else if (chunks.GetCellState(gtx - 1, gty) == TileState.Solid) { n = new Vector2(1, 0);  return true; }
        else if (chunks.GetCellState(gtx, gty - 1) == TileState.Solid) { n = new Vector2(0, 1);  return true; }
        n = default;
        return false;
    }

    private void DrawCell(SpriteBatch sb, ChunkMap chunks, int gtx, int gty, int teamId,
                          bool seed, bool withered, int patchId, TerrainLightField light)
    {
        if (!TrySupportNormal(chunks, gtx, gty, out var n)) return;

        const float T = Chunk.TileSize;
        int now = chunks.TerrainFrame;
        var life = TileSpikeSeeds.Lifecycle;
        float cx = (gtx + 0.5f) * T, cy = (gty + 0.5f) * T;
        var t = new Vector2(-n.Y, n.X);                      // along the supporting face
        var baseC = new Vector2(cx, cy) - n * (T * 0.5f);    // centre of the supporting face

        // Arming lifecycle from TileSpikeSeeds.
        var phase = CrystalPhase.Grown;
        float seedFrac = 1f, flashFrac = 1f;
        bool flashOn = false;
        if (chunks.SpikeSeeds.TryGet(gtx, gty, out int seeded))
        {
            int el = Math.Max(0, now - seeded);
            phase = life.PhaseAt(el);
            seedFrac  = life.SeedFrames  > 0 ? Math.Clamp(el / (float)life.SeedFrames, 0f, 1f) : 1f;
            flashFrac = life.FlashFrames > 0 ? Math.Clamp((el - life.SeedFrames) / (float)life.FlashFrames, 0f, 1f) : 1f;
            flashOn = phase == CrystalPhase.Flash && ((el - life.SeedFrames) / FlashBlinkFrames) % 2 == 0;
        }

        if (Art is not { HasSurface: true })
        {
            DrawFallback(chunks, gtx, gty, teamId, seed, withered, patchId, n, t, baseC, phase, seedFrac, flashOn);
            return;
        }

        uint h = Hash(gtx, gty);
        bool flipX = (h & 1) != 0;
        float r1 = ((h >> 8)  & 0xFF) / 255f;
        float r2 = ((h >> 16) & 0xFF) / 255f;
        float rot = MathF.Atan2(n.X, -n.Y);

        // Air-cell lighting matching GrassField.DrawTufts (including overhead canopy shade),
        // with a readability floor so hazards remain legible in deep caves.
        float airLight = light != null
            ? TerrainLightField.Brightness(light.LightAt(gtx, gty)) * light.CanopyAt(gtx, gty)
            : 1f;
        float baseLight = 0.52f + 0.48f * airLight;
        float accLight  = 0.72f + 0.28f * airLight;

        var team = TilePalette.SpikeColor(teamId);
        var baseTint = withered
            ? ScaleRgb(WitherBaseTint, baseLight * 0.90f)
            : ScaleRgb(Color.Lerp(Color.White, team, BaseTeamPull), baseLight);
        var accTint = flashOn
            ? Color.White
            : withered
                ? ScaleRgb(Color.Lerp(team, WitherBarbTint, 0.78f), accLight * 0.78f)
                : ScaleRgb(Color.Lerp(team, Color.White, 0.20f), accLight);
        if (flashOn) baseTint = Color.Lerp(baseTint, Color.White, 0.26f);

        // Chipped/worn feedback if a light poke has already nicked this thorn.
        float wear = chunks.SpikeWear.WearAt(gtx, gty);
        bool worn = wear > 0.01f;
        float wearScaleY = worn ? 0.86f : 1f;
        if (worn && !flashOn) baseTint = ScaleRgb(baseTint, 0.86f);

        // Anchor embedded slightly into the supporting face so the bramble grows out of it.
        var anchor = baseC - n * RootSinkPx;

        // 1. Connecting creeping runner bridge to the +t neighbour (one bridge per shared seam).
        int txStep = (int)MathF.Round(t.X), tyStep = (int)MathF.Round(t.Y);
        int nx = gtx + txStep, ny = gty + tyStep;
        int px = gtx - txStep, py = gty - tyStep;
        bool hasNext = SameBramble(chunks, nx, ny, teamId, patchId)
                    && chunks.GetCellState(nx - (int)MathF.Round(n.X), ny - (int)MathF.Round(n.Y)) == TileState.Solid;
        bool hasPrev = SameBramble(chunks, px, py, teamId, patchId)
                    && chunks.GetCellState(px - (int)MathF.Round(n.X), py - (int)MathF.Round(n.Y)) == TileState.Solid;

        if (phase >= CrystalPhase.Flash && hasNext && !IsUnarmedSeed(chunks, nx, ny, now, life))
        {
            int rSlot = ThornArt.RunnerStart + (int)((h >> 4) % (uint)ThornArt.RunnerCount);
            bool rFlip = ((h >> 6) & 1) != 0;
            float rScale = RunnerWorldSize * UnitScale * (0.95f + 0.10f * r1);
            var seamAnchor = anchor + t * (T * 0.5f);
            var rSrc = ThornArt.SurfaceSource(rSlot);
            var rVec = new Vector2(rScale, rScale * wearScaleY);
            ThornArt.DrawAnchored(sb, Art.SurfaceBase,   rSrc, seamAnchor, SurfacePivot, rot, rVec, rFlip, baseTint);
            ThornArt.DrawAnchored(sb, Art.SurfaceAccent, rSrc, seamAnchor, SurfacePivot, rot, rVec, rFlip, accTint);
        }

        // 2. Main cell sprite: unarmed coiled sprout (Seed) vs armed briar clump / Seed Crown.
        //    Only nudge tangentially when flanked by same-bramble neighbours so isolated
        //    single-block thorns stay centred on their support.
        float nudge = (hasNext && hasPrev) ? (r2 - 0.5f) * 1.4f : 0f;
        var drawAt = anchor + t * nudge;

        if (phase == CrystalPhase.Seed)
        {
            // Tender unarmed shoots growing out of the block before Flash/arming.
            float ease = 1f - (1f - seedFrac) * (1f - seedFrac);
            float sc = SproutWorldSize * UnitScale * MathHelper.Lerp(0.52f, 1.0f, ease) * (seed ? 1.15f : 1f);
            int sSlot = ThornArt.SproutStart + (int)((h >> 2) % (uint)ThornArt.SproutCount);
            var sSrc = ThornArt.SurfaceSource(sSlot);
            var sproutTint = ScaleRgb(Color.Lerp(Color.White, team, 0.28f), baseLight);
            ThornArt.DrawAnchored(sb, Art.SurfaceBase, sSrc, drawAt, SurfacePivot, rot, new Vector2(sc, sc), flipX, sproutTint);
            return;
        }

        // Quick spring-pop during Flash when barbs snap out.
        float pop = phase == CrystalPhase.Flash
            ? MathHelper.Lerp(0.86f, 1.06f, MathF.Sin(flashFrac * MathF.PI * 0.75f))
            : 1f;

        int slot;
        float sx, sy;
        if (seed)
        {
            slot = ThornArt.SeedCrownStart + (int)((h >> 2) % (uint)ThornArt.SeedCrownCount);
            float sc = CrownWorldSize * UnitScale * pop;
            sx = sc;
            sy = sc * wearScaleY;
        }
        else
        {
            slot = ThornArt.ClumpStart + (int)((h >> 2) % (uint)ThornArt.ClumpCount);
            float sc = ClumpWorldSize * UnitScale * pop;
            sx = sc * (0.94f + 0.12f * r1);
            sy = sc * (0.92f + 0.16f * r2) * wearScaleY;
        }

        var src = ThornArt.SurfaceSource(slot);
        var scaleVec = new Vector2(sx, sy);
        ThornArt.DrawAnchored(sb, Art.SurfaceBase,   src, drawAt, SurfacePivot, rot, scaleVec, flipX, baseTint);
        ThornArt.DrawAnchored(sb, Art.SurfaceAccent, src, drawAt, SurfacePivot, rot, scaleVec, flipX, accTint);
    }

    private static bool IsUnarmedSeed(ChunkMap chunks, int gtx, int gty, int now, in CrystalLifecycle life)
        => chunks.SpikeSeeds.TryGet(gtx, gty, out int seeded) && life.PhaseAt(Math.Max(0, now - seeded)) == CrystalPhase.Seed;

    // Legacy procedural fallback when PNG assets are absent.
    private void DrawFallback(ChunkMap chunks, int gtx, int gty, int teamId, bool seed, bool withered, int patchId,
                              Vector2 n, Vector2 t, Vector2 baseC, CrystalPhase phase, float seedFrac, bool flashOn)
    {
        const float T = Chunk.TileSize;
        bool barbs = phase >= CrystalPhase.Flash;
        float grow = phase == CrystalPhase.Seed ? MathHelper.Lerp(StubScale, 1f, seedFrac) : 1f;
        var team = TilePalette.SpikeColor(teamId);
        var bark = Color.Lerp(FallbackBark, team, 0.22f);
        var thorn = flashOn ? Color.White : Color.Lerp(team, Color.White, 0.15f);
        var leaf = FallbackLeaf;
        if (withered) { bark = Wither(bark); thorn = flashOn ? thorn : Wither(thorn); leaf = Wither(leaf); }

        uint h = Hash(gtx, gty);
        float mirror = (h & 1) == 0 ? 1f : -1f;
        float jitter = ((h >> 3) & 7) / 7f;
        var ta = t * mirror;
        float scale = (seed ? 1.0f : 0.8f + 0.1f * jitter) * grow;

        if (seed) _ctx.Disc(baseC + n * 1.5f, 2.2f * MathF.Max(grow, 0.6f), FallbackBarkDark);

        var a0 = baseC + ta * (-0.32f * T);
        var a1 = baseC + ta * (-0.22f * T) + n * (0.55f * T * scale);
        var a2 = baseC + ta * (0.05f * T)  + n * (0.85f * T * scale);
        var a3 = baseC + ta * (0.30f * T)  + n * (0.62f * T * scale);
        Cane(a0, a1, a2, a3, bark, seed ? 1.5f : 1.2f);
        var b0 = baseC + ta * (0.28f * T);
        var b1 = baseC + ta * (0.22f * T)  + n * (0.42f * T * scale);
        var b2 = baseC + ta * (-0.02f * T) + n * (0.58f * T * scale);
        var b3 = baseC + ta * (-0.20f * T) + n * (0.40f * T * scale);
        Cane(b0, b1, b2, b3, bark, 1.0f);

        _ctx.Disc(Vector2.Lerp(a1, a2, 0.4f) + ta * 1.2f, 0.8f, leaf);
        if (barbs)
        {
            float barb = (seed ? 2.5f : 2.1f) * grow;
            Barb(a0, a1, n, 0.55f, barb, thorn, +1);
            Barb(a1, a2, n, 0.50f, barb, thorn, -1);
            Barb(a2, a3, n, 0.55f, barb, thorn, +1);
            Barb(b1, b2, n, 0.45f, barb * 0.85f, thorn, +1);
        }
        if (seed)
        {
            var bud = a2 + n * 0.8f;
            _ctx.Disc(bud, 1.8f * grow, flashOn ? Color.White : team);
            _ctx.Disc(bud, 0.7f * grow, FallbackBudEye);
        }
    }

    private void Cane(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Color c, float thick)
    {
        _ctx.Line(p0, p1, c, thick);
        _ctx.Line(p1, p2, c, thick * 0.9f);
        _ctx.Line(p2, p3, c, thick * 0.75f);
    }

    private void Barb(Vector2 p, Vector2 q, Vector2 n, float u, float len, Color c, int sideSign)
    {
        var at = Vector2.Lerp(p, q, u);
        var d = q - p;
        if (d.LengthSquared() < 1e-4f) return;
        d.Normalize();
        var side = new Vector2(-d.Y, d.X) * sideSign;
        var dir = side * 0.8f + n * 0.45f + d * 0.25f;
        if (dir.LengthSquared() < 1e-4f) return;
        dir.Normalize();
        _ctx.Line(at, at + dir * len, c, 1f);
    }

    private static Color ScaleRgb(Color c, float f) => new(
        (int)Math.Min(255f, c.R * f), (int)Math.Min(255f, c.G * f), (int)Math.Min(255f, c.B * f), c.A);

    private static Color Wither(Color c)
    {
        float g = (c.R + c.G + c.B) / 3f;
        var grey = new Color((int)g, (int)g, (int)(g * 0.9f));
        return Color.Lerp(c, grey, WitherGrey);
    }

    private static uint Hash(int gtx, int gty)
    {
        uint h = (uint)gtx * 73856093u ^ (uint)gty * 19349663u ^ 0x517CC1B7u;
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return h;
    }
}
