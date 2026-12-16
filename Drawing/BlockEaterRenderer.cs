using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Spreading interior thorn-rot and block-eater tile art (World/ThornRot.cs,
// Plans/PLANT_SEEDS_PLAN.md §4.5, §10). Render-only: reads ChunkMap.BlockEater / Rot /
// Damage / TerrainFrame and writes nothing back into the sim.
//
// Visual language (Minecraft block-breaking progression + spiky interior vines):
//   * 10 strictly accreting fracture stages (ThornArt.CrackBase + CrackAccent) carved
//     through the block interior from the edge the infection entered by (`From`), never
//     spilling outside TerrainInk's rounded outer corners;
//   * dark sepia-charcoal rock fissures with slender gnarled briar vines threading inside
//     (Base) and sharp team-colored barbs + inner sap filament (Accent) so P1/P2/enemy
//     rot reads cleanly on both light sand/dirt and dark stone/obsidian;
//   * rooting thorns (ThornRot.Roots) begin showing hairline stage-0 starter cracks
//     creeping into their target block during the second half of RootDelayFrames;
//   * BlockEater heart cells wear a hand-inked thorny calyx maw (ThornArt.Heart*) over
//     radial fractures, pulsing gently on the spread cadence.
// Drawn strictly through SpriteBatch (no custom shaders) with zero-origin flip placement
// so DesktopGL and KNI/WebGL render identically.
public sealed class BlockEaterRenderer
{
    private readonly SpriteBatch _sb;
    private readonly DrawContext _dc;

    // Optional masked hand-inked atlases (Game1 loads via ThornArt.Load). When null,
    // falls back to lightweight DrawContext primitives.
    public ThornArt Art;

    private static readonly Color TeamP1 = new(90, 200, 255);    // matches ChunkRenderer owner P1
    private static readonly Color TeamP2 = new(255, 140, 60);    // matches ChunkRenderer owner P2

    private const int   CreepFrames       = 18;   // initial stage-0 fade-in on fresh infection
    private const int   EarlyBiteFrames   = 45;   // ensures slow-eating set stone visibly bites in right away
    private const int   RootPreviewStart  = 48;   // frame of RootDelayFrames when starter cracks peek in
    private const float CrackScale        = Chunk.TileSize / (float)ThornArt.CrackCell;
    private static readonly Vector2 CrackPivot = new(ThornArt.CrackCell * 0.5f, ThornArt.CrackCell * 0.5f);

    public BlockEaterRenderer(SpriteBatch sb, Texture2D pixel)
    {
        _sb = sb;
        _dc = new DrawContext(sb, pixel);
    }

    public static Color TeamColor(byte team) => team == BlockOwnership.Player2 ? TeamP2 : TeamP1;

    public void Draw(ChunkMap chunks, Camera camera, Viewport viewport, float time, TerrainLightField light = null)
    {
        var eater = chunks.BlockEater;
        if (eater.Count == 0) return;
        const float T = Chunk.TileSize;
        float halfW = viewport.Width  / (2f * camera.Zoom) + T;
        float halfH = viewport.Height / (2f * camera.Zoom) + T;
        int now = chunks.TerrainFrame;

        // Two passes so a neighbour's cracks never draw over a heart bulb.
        for (int pass = 0; pass < 2; pass++)
        foreach (var kv in eater.Entries)
        {
            var (gtx, gty) = kv.Key;
            var c = kv.Value;
            if (chunks.GetCellState(gtx, gty) != TileState.Solid) continue;
            float left = gtx * T, top = gty * T;
            if (MathF.Abs(left - camera.Position.X) > halfW || MathF.Abs(top - camera.Position.Y) > halfH) continue;
            bool heart = c.IsHeart(gtx, gty);
            if ((pass == 1) != heart) continue;

            float maxHp = chunks.MaxHPFor(gtx, gty);
            float dmg   = maxHp > 0f ? Math.Clamp(chunks.Damage.Get(gtx, gty) / maxHp, 0f, 1f) : 0f;
            int   age   = Math.Max(0, now - c.InfectedFrame);
            float shade = light != null ? light.ShadeAt(gtx, gty) : 1f;
            var   team  = TeamColor(c.Team);

            DrawCracks(gtx, gty, left, top, c.From, team, heart, dmg, age, shade, time);
            if (heart) DrawHeart(left, top, c, team, dmg, now, shade, time);
        }
    }

    // Blocks a placed thorn is eating (World/ThornRot.cs), plus subtle stage-0 starter
    // cracks creeping into the target block while a rooting thorn digs in.
    public void DrawRot(ChunkMap chunks, Camera camera, Viewport viewport, float time, TerrainLightField light = null)
    {
        var rot = chunks.Rot;
        if (rot.Count == 0 && rot.Roots.Count == 0) return;
        const float T = Chunk.TileSize;
        float halfW = viewport.Width  / (2f * camera.Zoom) + T;
        float halfH = viewport.Height / (2f * camera.Zoom) + T;
        int now = chunks.TerrainFrame;

        // 1. Rooting preview: hairline stage-0 cracks peeking into the block a placed
        //    thorn is about to infect, bridging the visual gap between placement and rot.
        if (rot.Roots.Count > 0 && Art is { HasCracks: true })
        {
            foreach (var ((sgx, sgy), placed) in rot.Roots)
            {
                int el = now - placed;
                if (el < RootPreviewStart) continue;
                if (chunks.GetCellState(sgx, sgy) != TileState.Spike) continue;
                if (!FindRootTarget(chunks, sgx, sgy, now, out int bx, out int by, out byte from)) continue;
                float left = bx * T, top = by * T;
                if (MathF.Abs(left - camera.Position.X) > halfW || MathF.Abs(top - camera.Position.Y) > halfH) continue;
                float t = Math.Clamp((el - RootPreviewStart) / (float)(ThornRot.RootDelayFrames - RootPreviewStart), 0f, 1f);
                float alpha = MathHelper.Lerp(0.22f, 0.82f, t * t * (3f - 2f * t));
                float shade = light != null ? light.ShadeAt(bx, by) : 1f;
                var   team  = TilePalette.SpikeColor(chunks.GetCellTeam(sgx, sgy));
                DrawCrackSprite(bx, by, left, top, from, radial: false, stage: 0, alpha, team, dmg: 0f, shade, time);
            }
        }

        // 2. Active rotting cells: progressive 10-stage fracture-vines.
        foreach (var ((gtx, gty), r) in rot.Entries)
        {
            if (chunks.GetCellState(gtx, gty) != TileState.Solid) continue;
            float left = gtx * T, top = gty * T;
            if (MathF.Abs(left - camera.Position.X) > halfW || MathF.Abs(top - camera.Position.Y) > halfH) continue;
            float maxHp = chunks.MaxHPFor(gtx, gty);
            float dmg   = maxHp > 0f ? Math.Clamp(chunks.Damage.Get(gtx, gty) / maxHp, 0f, 1f) : 0f;
            int   age   = Math.Max(0, now - r.InfectedFrame);
            float shade = light != null ? light.ShadeAt(gtx, gty) : 1f;
            DrawCracks(gtx, gty, left, top, r.From, TilePalette.SpikeColor(r.Team), heart: false, dmg, age, shade, time);
        }
    }

    // Read-only mirror of ThornRot.Tick's root target selection: loose food block first,
    // else FaceOrder (below, sides, above). Pure query — never mutates sim state.
    private static bool FindRootTarget(ChunkMap chunks, int sgx, int sgy, int now,
                                       out int bx, out int by, out byte from)
    {
        bx = by = 0; from = BlockEaterInfection.FromAbove;
        bool found = false, foundLoose = false;
        foreach (var face in TileSproutNode.FaceOrder)
        {
            var o = TileSproutNode.FaceOffset(face);
            int x = sgx + o.X, y = sgy + o.Y;
            if (foundLoose) break;
            if (chunks.GetCellState(x, y) != TileState.Solid) continue;
            if (TileTypes.IsUnbreakableWall(chunks.GetCellType(x, y))) continue;
            if (chunks.Rot.Has(x, y)) continue;
            bool loose = ThornRot.IsLoose(chunks, x, y, now);
            if (found && !loose) continue;
            found = true; foundLoose = loose; bx = x; by = y;
        }
        if (!found) return false;
        int dx = sgx - bx, dy = sgy - by;
        from = dy < 0 ? BlockEaterInfection.FromAbove
             : dy > 0 ? BlockEaterInfection.FromBelow
             : dx < 0 ? BlockEaterInfection.FromLeft
                      : BlockEaterInfection.FromRight;
        return true;
    }

    private void DrawCracks(int gtx, int gty, float left, float top, byte from,
                            Color team, bool heart, float dmg, int ageFrames, float shade, float time)
    {
        if (Art is { HasCracks: true })
        {
            // Initial bite-in ensures a newly infected stone block immediately progresses
            // through stage 0 -> 1 over the first ~0.75s, then tracks true cell damage
            // monotonically all the way to stage 9 right before the block shatters.
            float creep = Math.Clamp(ageFrames / (float)CreepFrames, 0f, 1f);
            float earlyBite = Math.Clamp(ageFrames / (float)EarlyBiteFrames, 0f, 1f) * 0.14f;
            float progress = Math.Clamp(MathF.Max(dmg, earlyBite), 0f, 0.9999f);
            int stage = Math.Clamp((int)(progress * ThornArt.CrackStages), 0, ThornArt.CrackStages - 1);
            float alpha = stage == 0 ? MathHelper.Lerp(0.35f, 1f, creep) : 1f;
            bool radial = heart || from == BlockEaterInfection.FromHeart;
            DrawCrackSprite(gtx, gty, left, top, from, radial, stage, alpha, team, dmg, shade, time);
            return;
        }
        DrawFallbackCell(gtx, gty, left, top, from, team, dmg, Math.Clamp(ageFrames / (float)CreepFrames, 0f, 1f));
    }

    private void DrawCrackSprite(int gtx, int gty, float left, float top, byte from, bool radial,
                                 int stage, float alpha, Color team, float dmg, float shade, float time)
    {
        const float T = Chunk.TileSize;
        var center = new Vector2(left + T * 0.5f, top + T * 0.5f);

        uint h = Hash(gtx, gty);
        int variant = radial
            ? ThornArt.CrackEdgeVariants + (int)(h % (uint)ThornArt.CrackRadialVariants)
            : (int)(h % (uint)ThornArt.CrackEdgeVariants);
        bool flipX = ((h >> 8) & 1) != 0;

        // Canonical edge-entry cracks enter from Bottom (y=64) and grow UP (0,-1).
        // Rotate clockwise in Y-down space to align with `from`.
        float rot = radial ? ((h >> 10) & 3) * MathHelper.PiOver2 : from switch
        {
            BlockEaterInfection.FromBelow => 0f,
            BlockEaterInfection.FromLeft  => MathHelper.PiOver2,
            BlockEaterInfection.FromAbove => MathF.PI,
            BlockEaterInfection.FromRight => -MathHelper.PiOver2,
            _                             => 0f,
        };

        var src = ThornArt.CrackSource(variant, stage);
        var scale = new Vector2(CrackScale, CrackScale);

        // Layer 1: carved dark rock fissure + gnarled woody vine, shaded by cave light.
        float baseLight = 0.35f + 0.65f * shade;
        var baseTint = ScaleRgb(Color.White, baseLight) * alpha;
        ThornArt.DrawAnchored(_sb, Art.CrackBase, src, center, CrackPivot, rot, scale, flipX, baseTint);

        // Layer 2: sharp curved thorn barbs + subtle inner sap filament in the team colour.
        // Slight tension brightening as the block nears shattering (dmg > 0.72).
        float urgent = dmg > 0.72f
            ? ((dmg - 0.72f) / 0.28f) * (0.20f + 0.14f * MathF.Sin(time * 12f + gtx * 1.7f + gty * 2.3f))
            : 0f;
        var accentCol = Color.Lerp(team, Color.White, Math.Clamp(0.10f + urgent, 0f, 0.55f));
        float accLight = 0.55f + 0.45f * shade;
        var accentTint = ScaleRgb(accentCol, accLight) * (alpha * (0.88f + 0.12f * dmg));
        ThornArt.DrawAnchored(_sb, Art.CrackAccent, src, center, CrackPivot, rot, scale, flipX, accentTint);
    }

    // The BlockEater's planted heart cell: a hand-inked thorny calyx maw breathing over
    // the radial cracks, plus a crisp expanding ring telegraphing the spread cadence.
    private void DrawHeart(float left, float top, BlockEaterInfection.Cell c, Color team,
                           float dmg, int now, float shade, float time)
    {
        const float T = Chunk.TileSize;
        var ctr = new Vector2(left + T * 0.5f, top + T * 0.5f);
        float beat = 0.5f + 0.5f * MathF.Sin(time * 5.0f);

        // Spread-cadence telegraph ring.
        int age = Math.Max(0, now - c.InfectedFrame);
        float cyc = (age % BlockEaterInfection.SpreadIntervalFrames) / (float)BlockEaterInfection.SpreadIntervalFrames;
        _dc.Ring(ctr, T * (0.30f + 0.45f * cyc), team * (0.65f * (1f - cyc)), 12, 1f);

        if (Art is { HasHeart: true })
        {
            float diameter = T * (0.98f + 0.16f * dmg + 0.07f * beat);
            float sc = diameter / Art.HeartBase.Width;
            var src = new Rectangle(0, 0, Art.HeartBase.Width, Art.HeartBase.Height);
            var pivot = new Vector2(Art.HeartBase.Width * 0.5f, Art.HeartBase.Height * 0.5f);
            float baseLight = 0.42f + 0.58f * shade;
            var baseCol = ScaleRgb(Color.Lerp(Color.White, team, 0.08f), baseLight);
            var accCol = ScaleRgb(Color.Lerp(team, Color.White, 0.12f + 0.18f * beat), 0.60f + 0.40f * shade);
            ThornArt.DrawAnchored(_sb, Art.HeartBase, src, ctr, pivot, 0f, new Vector2(sc, sc), false, baseCol);
            ThornArt.DrawAnchored(_sb, Art.HeartAccent, src, ctr, pivot, 0f, new Vector2(sc, sc), false, accCol);
            return;
        }

        // Fallback heart when PNG assets are absent.
        float r = T * (0.28f + 0.04f * beat);
        var dark = new Color(36, 26, 20);
        _dc.RotatedRect(ctr, new Vector2(2f * r + 1.5f, 2f * r + 1.5f), 0f, dark);
        _dc.RotatedRect(ctr, new Vector2(2f * r, 2f * r), MathHelper.PiOver4, team);
    }

    // Lightweight geometric fallback if ThornArt PNGs are missing.
    private void DrawFallbackCell(int gtx, int gty, float left, float top, byte from,
                                  Color team, float dmg, float creep)
    {
        const float T = Chunk.TileSize;
        var dark = new Color(28, 20, 16);
        var ctr = new Vector2(left + T * 0.5f, top + T * 0.5f);
        var start = from switch
        {
            BlockEaterInfection.FromAbove => new Vector2(ctr.X, top),
            BlockEaterInfection.FromBelow => new Vector2(ctr.X, top + T),
            BlockEaterInfection.FromLeft  => new Vector2(left, ctr.Y),
            BlockEaterInfection.FromRight => new Vector2(left + T, ctr.Y),
            _                             => ctr,
        };
        float reach = (0.3f + 0.7f * dmg) * creep;
        var mid = Vector2.Lerp(start, ctr, reach);
        _dc.Line(start, mid, dark, 1.5f);
        _dc.Line(start, mid, team * 0.85f, 1f);
    }

    private static Color ScaleRgb(Color c, float f) => new(
        (int)Math.Min(255f, c.R * f), (int)Math.Min(255f, c.G * f), (int)Math.Min(255f, c.B * f), c.A);

    private static uint Hash(int gtx, int gty)
    {
        uint h = (uint)gtx * 73856093u ^ (uint)gty * 19349663u ^ 0x9E3779B9u;
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return h;
    }
}
