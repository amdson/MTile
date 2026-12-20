using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Draws every StagePortal as DoorArt: a dark opening inset in a wood or dirt surround.
// Render-only: reads the portal's region / sealed flag and the tiles around it after Step,
// writes nothing back. Game1 calls Draw right after the terrain pass and before entities
// and players, so a character stands in front of (inside) the opening.
public sealed class DoorRenderer
{
    private readonly Vector2[] _verts  = new Vector2[DoorArt.MaxTriangles * 3];
    private readonly Color[]   _colors = new Color[DoorArt.MaxTriangles];

    public void Draw(DrawContext ctx, Simulation sim, TerrainLightField light = null)
    {
        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            if (entities[i] is not StagePortal door) continue;
            var s = StateFor(door, sim.Chunks);
            var o = door.Region;
            if (light != null) s.Brightness = light.BrightnessAtWorld(new Vector2(o.CenterX, o.CenterY));
            int n = DoorArt.Build(in s, o, _verts, _colors);
            ctx.FillTriangles(new ReadOnlySpan<Vector2>(_verts, 0, n * 3), new ReadOnlySpan<Color>(_colors, 0, n));
        }
    }

    public static DoorArtState StateFor(StagePortal door, ChunkMap chunks) => new()
    {
        Material   = MaterialFor(chunks, door.Cell, door.Size),
        Sealed     = door.Sealed,
        Seed       = door.Cell.X * 73856093 ^ door.Cell.Y * 19349663,
        Wood       = TilePalette.BaseColor(TileType.Wood),
        Planks     = TilePalette.BaseColor(TileType.Planks),
        Dirt       = TilePalette.BaseColor(TileType.Dirt),
        Stone      = TilePalette.BaseColor(TileType.Gravel),
        Brightness = 1f,
    };

    // Dirt when the door stands against or inside earth — rock over at least half its
    // width within RoofRows above the opening (a cave, an overhang), or solid ground down at
    // least half of either side column — else a free-standing wood door.
    public const int RoofRows = 6;
    public static DoorMaterial MaterialFor(ChunkMap chunks, Point cell, Point size)
    {
        if (chunks == null) return DoorMaterial.Wood;
        int roofed = 0, left = 0, right = 0;
        for (int x = cell.X; x < cell.X + size.X; x++)
            for (int y = cell.Y - 1; y >= cell.Y - RoofRows; y--)
                if (chunks.GetCellState(x, y) == TileState.Solid) { roofed++; break; }
        for (int y = cell.Y; y < cell.Y + size.Y; y++)
        {
            if (chunks.GetCellState(cell.X - 1, y) == TileState.Solid) left++;
            if (chunks.GetCellState(cell.X + size.X, y) == TileState.Solid) right++;
        }
        return 2 * roofed >= size.X || 2 * left >= size.Y || 2 * right >= size.Y
            ? DoorMaterial.Dirt : DoorMaterial.Wood;
    }
}
