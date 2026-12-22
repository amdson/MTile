using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Render-only: the high wind over a duel stage (World/HighWind.cs). Pale streaks run toward
// the middle of the stage above the line, thin at the line and thicker higher up, and stop
// at solid tiles so cover reads as cover. They brighten as the wind builds on whoever is up
// there. A faint dashed line marks where it starts.
public static class HighWindRenderer
{
    private static readonly Color StreakColor = new(214, 230, 246);
    private const float Period = 190f, Speed = 560f, Length = 26f;
    private const int   PerPeriod = 2, MarginTiles = 4;

    public static void Draw(DrawContext draw, Simulation sim, Camera camera, Viewport viewport, float time)
    {
        if (float.IsNegativeInfinity(sim.WindY)) return;
        const float ts = Chunk.TileSize;
        float halfW = viewport.Width / (2f * camera.Zoom), halfH = viewport.Height / (2f * camera.Zoom);
        float left = camera.Position.X - halfW, right = camera.Position.X + halfW;
        float top  = camera.Position.Y - halfH;
        if (top >= sim.WindY) return;

        float strength = HighWind.Strength(sim.Player);
        foreach (var (p, _) in sim.SecondaryPlayers) strength = MathF.Max(strength, HighWind.Strength(p));

        float dashFrom = MathF.Floor(left / 14f) * 14f;      // anchored to the world, so it doesn't swim
        draw.Dashed(new Vector2(dashFrom, sim.WindY), new Vector2(right, sim.WindY), StreakColor * 0.28f, 1f, 5f, 9f);

        int lineRow = (int)MathF.Floor(sim.WindY / ts);
        for (int row = (int)MathF.Floor(top / ts); row < lineRow; row++)
        {
            float alpha = MathHelper.Clamp((lineRow - row) / 6f, 0.2f, 1f) * (0.30f + 0.40f * strength);
            if (sim.WindMidX > left)  Row(draw, sim.Chunks, row, left, MathF.Min(right, sim.WindMidX), +1, time, alpha, strength);
            if (sim.WindMidX < right) Row(draw, sim.Chunks, row, MathF.Max(left, sim.WindMidX), right, -1, time, alpha, strength);
        }
    }

    // One tile row's streaks between x0 and x1, blowing along `heading`.
    private static void Row(DrawContext draw, ChunkMap chunks, int row, float x0, float x1, int heading,
                            float time, float alpha, float strength)
    {
        const float ts = Chunk.TileSize;
        float margin = MarginTiles * ts;
        var   dir    = new Vector2(heading, 0f);
        float y      = (row + 0.5f) * ts;
        float source = heading > 0 ? x0 - margin : x1 + margin;
        var   lane   = StormWind.March(chunks, new Vector2(source, y), dir, x1 - x0 + margin, skipLeadingSolid: true);
        if (!lane.Live) return;
        float a = source + heading * lane.Start, b = source + heading * lane.End;
        float lo = MathF.Max(x0, MathF.Min(a, b)), hi = MathF.Min(x1, MathF.Max(a, b));
        float len = Length * (1f + 0.6f * strength);
        for (int k = 0; k < PerPeriod; k++)
        {
            float speed = Speed * (0.8f + 0.4f * Hash(row, k, 1));
            float at    = Hash(row, k, 0) * Period + heading * speed * time;
            at -= MathF.Floor((at - lo) / Period) * Period;       // the first one right of lo
            float dy = (Hash(row, k, 2) - 0.5f) * ts;
            for (float x = at - Period; x < hi; x += Period)
            {
                float s = MathF.Max(lo, x), e = MathF.Min(hi, x + len);
                if (e > s) draw.Line(new Vector2(s, y + dy), new Vector2(e, y + dy), StreakColor * alpha, 1f);
            }
        }
    }

    private static float Hash(int row, int k, int salt) => StormWind.Roll(row, k, salt);
}
