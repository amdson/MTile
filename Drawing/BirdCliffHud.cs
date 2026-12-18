using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace MTile;

// Top-center arcade survival readout for the "bird_cliff" minigame.
// Purely render-only: reads Simulation.StageVars (snapshotted with the sim).
public sealed class BirdCliffHud
{
    public void Draw(SpriteBatch sb, SpriteFont font, Viewport vp, Simulation sim)
    {
        var v = sim.StageVars;
        int runFrames  = Math.Max(0, v[0]);
        int bestFrames = Math.Max(runFrames, v[2]);
        int downed     = Math.Max(0, v[3]);
        int flock      = Math.Max(0, v[7]);

        string head = "BIRD CLIFF";
        string stats = $"Time {FormatTime(runFrames)}   Best {FormatTime(bestFrames)}   Flock {flock}   Downed {downed}";

        Centered(sb, font, head, vp, 10, new Color(245, 224, 155));
        Centered(sb, font, stats, vp, 28, Color.White);

        if (runFrames < 360)
            Centered(sb, font, "Jump low dives, duck high dives — punish birds on the climb!", vp, 48, new Color(210, 225, 235));
    }

    private static string FormatTime(int frames)
    {
        int totalSec = frames / 60;
        int min = totalSec / 60;
        int sec = totalSec % 60;
        return $"{min}:{sec:00}";
    }

    private static void Centered(SpriteBatch sb, SpriteFont font, string text, Viewport vp, float y, Color c)
    {
        var size = font.MeasureString(text);
        var pos  = new Vector2(MathF.Round((vp.Width - size.X) * 0.5f), y);
        sb.DrawString(font, text, pos + new Vector2(1, 1), Color.Black);
        sb.DrawString(font, text, pos, c);
    }
}
