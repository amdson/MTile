using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The gale over a duel stage: what stops a tower from being an escape. Above Stage.WindY a
// player is pushed toward the middle of the stage (never out over the void), and every
// half second a gust shoves them and wears down the blocks on the windward side. It pushes
// from the first moment, hurts only those who stay, and blows harder the longer they do.
// Damage restarts the heal like any other, so nobody recovers up there.
//
// Blocks are cover, as in the Stormcaller's gale, whose lanes this reuses (StormWind): a
// solid tile upwind stops the push and the gust, until the wind has eaten through it. Time
// spent behind cover counts too, so each rebuilt wall lasts less than the one before.
//
// State: PlayerCharacter.WindFrames only. The beat is the sim's frame count.
public static class HighWind
{
    public const int RowsUp = 25;                    // the line, in tiles over the stage's ground
    public static float LineAbove(int groundRow) => (groundRow - RowsUp) * Chunk.TileSize;

    public  const float GustHitstunSeconds = 0.08f;
    private const float GustSeconds   = 0.5f;
    private const float HurtsAfter    = 1.0f;        // seconds up there before a gust costs HP
    private const float FullSeconds   = 5.0f;        // ...and before it blows its hardest
    // Each runs from its first value to its second over FullSeconds.
    private static readonly (float From, float To) Push   = (400f, 600f);    // px/s^2; gravity is 600
    private static readonly (float From, float To) Damage = (0.15f, 0.30f);  // HP per gust
    private static readonly (float From, float To) Erode  = (2.5f, 12f);     // tile HP per gust (dirt has 6, stone 12)
    private const float GustSpeed = 190f, GustLift = 0.15f;

    // The lanes looked at: from this far upwind of the body to just past it, over the rows
    // its own body covers and those of whatever is holding it up.
    private const int UpwindTiles = 30, PastTiles = 3, RowsOver = 1, RowsUnder = 12;

    private static int F(float seconds) => SimFrames.FromSeconds(seconds, Simulation.FixedDt);

    // 0..1: how hard it blows on this player by now.
    public static float Strength(PlayerCharacter p) => MathHelper.Clamp(p.WindFrames / (float)F(FullSeconds), 0f, 1f);

    // +1 / -1: the way it blows at x.
    public static int Heading(float x, float midX) => x < midX ? 1 : -1;

    public static void Apply(PlayerCharacter p, ChunkMap chunks, float windY, float midX, int frame)
    {
        var pos = p.Body.Position;
        if (!p.IsAlive || pos.Y >= windY)
        {
            if (p.WindFrames > 0) p.WindFrames--;
            return;
        }
        if (p.Combat.HitstopActive) return;
        p.WindFrames = Math.Min(p.WindFrames + 1, F(FullSeconds));

        const float ts = Chunk.TileSize;
        float t    = Strength(p);
        bool  gust = frame % F(GustSeconds) == 0;
        var   dir  = new Vector2(Heading(pos.X, midX), 0f);
        var   box  = p.Body.Bounds;
        int   top    = (int)MathF.Floor(box.Top / ts) - RowsOver;
        int   bottom = Math.Min((int)MathF.Floor(box.Bottom / ts) + RowsUnder, (int)MathF.Floor(windY / ts) - 1);

        int reached = 0, covering = 0;
        for (int row = top; row <= bottom; row++)
        {
            var lane = StormWind.March(chunks, new Vector2(pos.X - dir.X * UpwindTiles * ts, (row + 0.5f) * ts), dir,
                                       (UpwindTiles + PastTiles) * ts, skipLeadingSolid: true);
            if ((row + 1) * ts > box.Top + 1f && row * ts < box.Bottom - 1f)
            {
                covering++;
                if (StormWind.Touches(in lane, dir, in box, ts * 0.5f)) reached++;
            }
            if (gust && lane.Live && lane.Blocked)
                chunks.DamageCell(lane.BlockX, lane.BlockY, MathHelper.Lerp(Erode.From, Erode.To, t), dir, 0.3f);
        }
        if (reached == 0) return;

        p.Body.AppliedForce += dir * (MathHelper.Lerp(Push.From, Push.To, t) * reached / covering);
        if (gust)
            p.OnWindGust(new Vector2(dir.X, -GustLift) * GustSpeed,
                         p.WindFrames >= F(HurtsAfter) ? MathHelper.Lerp(Damage.From, Damage.To, t) : 0f);
    }
}
