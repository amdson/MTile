using Microsoft.Xna.Framework;

namespace MTile;

// Draws every StagePortal as a doorway that looks built out of blocks: a one-block frame
// (left, right, top; outer top corners left off, the opening's top corners filled in) of plank or dirt tiles in the terrain's own tile texture, lit like the
// terrain, round a flat dark opening. A sealed door's opening is blocked up with the same
// tiles. Render-only — no tile is written, so the frame never collides, drags or climbs.
// Game1 calls Draw right after the terrain pass and before entities and players, so a
// character stands in front of it.
public sealed class DoorRenderer
{
    private static readonly Color Dark = new(10, 8, 10);
    private const float SealedShade = 0.62f;   // blocked-up tiles sit back from the frame
    private const float SeamAlpha   = 0.35f;
    private const float FrameShade  = 0.68f;   // the whole frame, darker than the terrain's own tiles

    public void Draw(DrawContext ctx, Simulation sim, TerrainLightField light = null, BiomeSkin skin = null)
    {
        var entities = sim.Entities;
        var chunks = sim.Chunks;
        const int T = Chunk.TileSize;
        for (int i = 0; i < entities.Count; i++)
        {
            if (entities[i] is not StagePortal door) continue;
            Point c = door.Cell, s = door.Size;
            var type = MaterialFor(chunks, c, s);
            var o = door.Region;
            if (!door.Sealed)
                ctx.Rect(new Vector2(o.CenterX, o.CenterY), new Vector2(o.Right - o.Left, o.Bottom - o.Top), Dark);
            for (int x = c.X - 1; x <= c.X + s.X; x++)
                for (int y = c.Y - 1; y < c.Y + s.Y; y++)
                {
                    bool opening = x >= c.X && x < c.X + s.X && y >= c.Y;
                    bool edgeCol = x == c.X - 1 || x == c.X + s.X;
                    if (edgeCol && y == c.Y - 1) continue;                    // no outer top corners
                    // The opening's two top corners are frame blocks, so it is arched, not a rectangle.
                    bool innerCorner = opening && y == c.Y && s.X >= 3 && (x == c.X || x == c.X + s.X - 1);
                    if (innerCorner) opening = false;
                    if (opening && !door.Sealed) continue;
                    if (chunks.GetCellState(x, y) == TileState.Solid) continue;   // real terrain is the frame here
                    float bright = TileVariation.Brightness(type, x, y)
                                 * (light != null ? light.LayerShadeAt(x, y) : 1f)
                                 * (opening ? SealedShade : 1f) * FrameShade;
                    var dest = new Rectangle(x * T, y * T, T, T);
                    if (skin != null && skin.IsPainted(type))
                        ctx.SpriteBatch.Draw(skin.Texture, dest, skin.Source(type, x, y), Scale(Color.White, bright));
                    else if (skin != null)
                        ctx.SpriteBatch.Draw(skin.Texture, dest, skin.Source(type, x, y), Scale(TilePalette.BaseColor(type), bright));
                    else
                        ctx.SpriteBatch.Draw(ctx.Pixel, dest, Scale(TilePalette.BaseColor(type), bright));
                    // Block seams, so it reads as separate tiles.
                    ctx.Box(new Vector2(x * T, y * T), new Vector2(T, 1), Color.Black * SeamAlpha);
                    ctx.Box(new Vector2(x * T, y * T), new Vector2(1, T), Color.Black * SeamAlpha);
                }
        }
    }

    private static Color Scale(Color c, float k)
        => new((int)(c.R * k), (int)(c.G * k), (int)(c.B * k), c.A);

    // Dirt when the door stands against or inside earth — rock over at least half its
    // width within RoofRows above the opening (a cave, an overhang), or solid ground down at
    // least half of either side column — else free-standing wooden planks.
    public const int RoofRows = 6;
    public static TileType MaterialFor(ChunkMap chunks, Point cell, Point size)
    {
        if (chunks == null) return TileType.Planks;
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
            ? TileType.Dirt : TileType.Planks;
    }
}
