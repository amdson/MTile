using System;
using Microsoft.Xna.Framework;

namespace MTile;

// A spike's support is the bottom of its local tile, including wall and ceiling spikes.
internal static class ThornRenderer
{
    internal static byte Support(ChunkMap map, int x, int y)
    {
        if (map.IsSolidCell(x, y + 1)) return BlockEaterInfection.FromBelow;
        if (map.IsSolidCell(x + 1, y)) return BlockEaterInfection.FromRight;
        if (map.IsSolidCell(x - 1, y)) return BlockEaterInfection.FromLeft;
        if (map.IsSolidCell(x, y - 1)) return BlockEaterInfection.FromAbove;
        return 0;
    }

    internal static void Draw(PrimitiveBatch batch, ChunkMap map, int x, int y, TerrainLightField light, float zoom)
    {
        byte face = Support(map, x, y);
        if (face == 0) return;
        var tile = new OverlayTile(x, y, face);
        bool planted = map.Thorns.TryGetCell(x, y, out var patch);
        bool crown = planted && patch.SeedGtx == x && patch.SeedGty == y;
        bool withered = planted && !patch.Spreading;
        var team = TilePalette.SpikeColor(planted ? patch.Team : map.GetCellTeam(x, y));
        float height = 1;
        float saturation = 1;
        bool flash = false;
        if (map.SpikeSeeds.TryGet(x, y, out int born))
        {
            int age = Math.Max(0, map.TerrainFrame - born);
            var life = TileSpikeSeeds.Lifecycle;
            if (life.PhaseAt(age) == CrystalPhase.Seed)
            {
                float t = MathHelper.SmoothStep(0, 1, life.PhaseProgress(age));
                height = .12f + .52f * t;
                saturation = .18f + .5f * t;
            }
            else if (life.PhaseAt(age) == CrystalPhase.Flash)
            {
                flash = ((age - life.SeedFrames) / 3) % 2 == 0;
                height = .8f + .24f * MathF.Sin(life.PhaseProgress(age) * MathF.PI * .7f);
            }
        }
        if (map.SpikeWear.WearAt(x, y) > .01f) height *= .86f;
        float shade = TerrainLightField.Brightness(light.LightAt(x, y)) * light.CanopyAt(x, y);
        var ink = withered ? new Color(69, 60, 55) : new Color(33, 28, 36);
        if (withered) team = Color.Lerp(team, new Color(166, 156, 144), .82f);
        var color = flash ? Color.White : Color.Lerp(ink, new Color(team.ToVector3() * (.8f + .2f * shade)), saturation);

        // Feather the two slanted edges by one screen pixel even on non-MSAA targets.
        void Blade(Vector2 left, Vector2 tip, Vector2 right, Color tint)
        {
            batch.Triangle(left, tip, right, tint);
            Feather(left, tip, tint);
            Feather(tip, right, tint);
        }

        void Feather(Vector2 a, Vector2 b, Color tint)
        {
            var edge = b - a;
            var normal = new Vector2(edge.Y, -edge.X) / (edge.Length() * zoom);
            batch.Quad(a, b, b + normal, a + normal, tint, tint, Color.Transparent, Color.Transparent);
        }

        void Spike(float center, float width, float h, float lean)
        {
            float rise = h * height;
            float dx = lean * height;
            Blade(tile.World(center - width * .5f, 102), tile.World(center + dx, 100 - rise),
                           tile.World(center + width * .5f, 102), ink);
            Blade(tile.World(center - width * .26f, 100 - rise * .21f),
                           tile.World(center + dx * .97f, 100 - rise * .95f),
                           tile.World(center + width * .06f, 100 - rise * .18f), color);
        }

        batch.Triangle(tile.World(0, 102), tile.World(21, 96), tile.World(100, 102), ink);
        batch.Triangle(tile.World(18, 106), tile.World(79, 94), tile.World(100, 102), ink);
        float f = tile.Sample(7);
        Spike(17, 25, 28 + 25 * f, -10 + 7 * f);
        Spike(77, 30, 40 + 18 * tile.Sample(2), 13);
        Spike(44 + 4 * f, crown ? 43 : 37, crown ? 103 : 68 + 22 * f, crown ? 0 : 32 * f - 15);
        if (crown)
        {
            Spike(23, 20, 70, -15);
            Spike(69, 21, 74, 16);
        }
    }

    // Only genuinely rooting or infected cells split. A planted patch reinforces
    // its support, so it must not show the block-eating telegraph.
    internal static void DrawInfection(CellOverlayRenderer overlays, ChunkMap map,
                                       Rectangle visible, TerrainLightField light)
    {
        const int PreviewStart = 48;
        int now = map.TerrainFrame;
        foreach (var ((sx, sy), placed) in map.Rot.Roots)
        {
            int age = now - placed;
            if (age <= PreviewStart || map.GetCellState(sx, sy) != TileState.Spike) continue;
            if (!FindRootTarget(map, sx, sy, now, out int x, out int y, out byte from) || !visible.Contains(x, y)) continue;
            float t = Math.Clamp((age - PreviewStart) / (float)(ThornRot.RootDelayFrames - PreviewStart), 0, 1);
            overlays.Cracks(new OverlayTile(x, y, from), .2f * t, TilePalette.SpikeColor(map.GetCellTeam(sx, sy)),
                            light.ShadeAt(x, y), .4f + .6f * t);
        }
        foreach (var ((x, y), r) in map.Rot.Entries)
        {
            if (!visible.Contains(x, y) || !map.IsSolidCell(x, y) || CellOverlayRenderer.Splitting(map, x, y)) continue;
            float damage = map.Damage.Get(x, y) / Math.Max(1, map.MaxHPFor(x, y));
            float bite = .2f + .1f * Math.Clamp((now - r.InfectedFrame) / 45f, 0, 1);
            overlays.Cracks(new OverlayTile(x, y, r.From), Math.Clamp(damage, bite, 1),
                            TilePalette.SpikeColor(r.Team), light.ShadeAt(x, y));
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
}
