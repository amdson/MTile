using System;
using System.IO;
using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;

namespace MTile.Tests.Sim;

// Match replay (Recording/InputTake.cs): a match saved as stepped input pairs and fed
// into a fresh sim of the same stage must reproduce it exactly. This is the rule the
// in-game Ctrl+S save / `--replay` viewer rests on.
public class SimulationInputTakeTests
{
    private static Simulation Island() =>
        new(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));

    // A scripted P1 that moves, jumps, attacks and aims: enough to exercise every field.
    private static PlayerInput Scripted(Simulation sim, int f)
    {
        var me = sim.Player.Body.Position;
        return new PlayerInput
        {
            Right = f % 120 < 70, Left = f % 120 >= 90, Down = f % 200 > 180,
            Space = f % 45 < 6, Shift = f % 90 > 80, LeftClick = f % 17 < 2, RightClick = f % 230 > 215,
            Num2 = f == 5, F = f == 300,
            MousePosition = new Point(400 + f % 50, 300),
            MouseWorldPosition = me + new Vector2(60f + f % 30, -10f + f % 7),
        };
    }

    [Fact]
    public void SavedMatch_ReplaysToTheSameChecksum()
    {
        var sim = Island();
        var bot = BotRoster.Create("ApexIsland", 0, 1234);
        var log = new InputTake();
        log.Reset("island", hasSecond: true, secondDriven: true);
        for (int f = 0; f < 600; f++)
        {
            var p1 = Scripted(sim, f);
            var p2 = bot.Poll(sim, sim.Player.Frame);
            sim.Step(p1, p2);
            log.Add(p1, p2);
        }

        string path = Path.Combine(Path.GetTempPath(), $"mtile_{Guid.NewGuid():N}.mreplay");
        try
        {
            log.Save(path, sim.Frame, sim.Checksum());
            var loaded = InputTake.Load(path);
            Assert.Equal("island", loaded.Stage);
            Assert.True(loaded.HasSecond);
            Assert.True(loaded.SecondDriven);
            Assert.False(loaded.Tainted);
            Assert.Equal(600, loaded.Steps.Count);

            var replay = Island();   // no bot: P2's inputs come from the file
            while (loaded.Next(out var a, out var b)) replay.Step(a, b);
            Assert.True(loaded.Finished);
            Assert.Equal(loaded.SavedFrame, replay.Frame);
            Assert.Equal(loaded.SavedChecksum, replay.Checksum());
        }
        finally { File.Delete(path); }
    }
}
