using Microsoft.Xna.Framework;

namespace MTile;

// The dark inside of every open StagePortal: one flat near-black fill over the opening.
// The frame round it is real background-layer Doorframe blocks (StagePortal.BuildFrame),
// drawn and lit by the terrain pass like any other tile. Render-only. Game1 calls Draw
// right after the terrain pass and before entities and players, so a character stands in
// front of the dark.
public sealed class DoorRenderer
{
    private static readonly Color Dark = new(0x17, 0x15, 0x1D);   // slightly purple near-black

    public void Draw(DrawContext ctx, Simulation sim)
    {
        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            if (entities[i] is not StagePortal door || door.Sealed) continue;   // sealed: walled up with blocks
            // Cell by cell, skipping the opening's top corners (frame blocks sit there).
            const int T = Chunk.TileSize;
            for (int x = door.Cell.X; x < door.Cell.X + door.Size.X; x++)
                for (int y = door.Cell.Y; y < door.Cell.Y + door.Size.Y; y++)
                    if (!door.IsInnerCorner(x, y)) ctx.Box(new Vector2(x * T, y * T), new Vector2(T, T), Dark);
        }
    }
}
