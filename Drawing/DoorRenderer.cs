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
            var o = door.Region;
            ctx.Rect(new Vector2(o.CenterX, o.CenterY), new Vector2(o.Right - o.Left, o.Bottom - o.Top), Dark);
        }
    }
}
