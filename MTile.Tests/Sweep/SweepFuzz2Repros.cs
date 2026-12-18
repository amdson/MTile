using System;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepFuzzHarness;
using static MTile.Tests.Sweep.SweepFuzz2;

namespace MTile.Tests.Sweep;

// Stand-alone repros for Plans/sweep/FUZZ2_FINDINGS.md. Each asserts the CORRECT behaviour
// and is expected to fail until its bug is fixed; the finding ID is in the comment. Code-default
// configs unless a comment says otherwise.
public class SweepFuzz2Repros(ITestOutputHelper output)
{
    private static bool CentreInSolid(Simulation sim, PlayerCharacter p)
        => sim.Chunks.IsSolidCell((int)MathF.Floor(p.Body.Position.X / Chunk.TileSize), (int)MathF.Floor(p.Body.Position.Y / Chunk.TileSize));

    // F2-1. The training dummy's home (8, 75) is inside the plateau. PopulateTraining's comment
    // gives the plateau top as "tile y = 6 (world y = 96)" and the home as "body resting on the
    // floor": 16 px-tile numbers. With 11 px tiles the floor top is y 66, so (8, 75) is row 6,
    // solid rock, and the ticker's auto-reset (displaced > 150 px, or dead) puts it back there.
    // On the lobby's training stage with the shipped SpawnSecondPlayer the dummy is P3.
    [Fact]
    public void SweepFuzz2Repro_TrainingDummyHomeIsInsideThePlateau()
    {
        var sim = Build(new Spec("training"));
        var ps = Players(sim);
        var dummy = ps[^1];
        int buried = 0, longest = 0;
        for (int f = 0; f < 240; f++)
        {
            sim.Step(default, default);
            buried = CentreInSolid(sim, dummy) ? buried + 1 : 0;
            longest = Math.Max(longest, buried);
        }
        output.WriteLine($"dummy (P{ps.Count}) after 4 s idle: {dummy.Body.Position} {dummy.CurrentStateName}, longest burial {longest} frames\n{Dump(sim.Chunks, dummy.Body.Position)}");
        Assert.True(longest < BurialFrames, $"the training dummy spent {longest} consecutive frames with its centre inside the plateau rock; ends at {dummy.Body.Position} ({dummy.CurrentStateName})");
    }

    // F2-2 (an FZ-4 instance on a lobby stage). On "training" the void ticker respawns only the
    // primary player (below y 320) and the dummy; the config's second player (the offline bot
    // opponent in the lobby, SpawnSecondPlayer is on in configs/game_config.json) has no kill
    // plane and no ticker. Jumping it off the plateau edge is an endless fall with no respawn.
    [Fact]
    public void SweepFuzz2Repro_TrainingSecondPlayerFallsForever()
    {
        var sim = Build(new Spec("training", ShippedGame: true));
        var p2 = sim.SecondaryPlayers[0].Player;
        int respawns = 0;
        sim.OnPlayerRespawn += (i, _) => { if (i == 1) respawns++; };
        for (int f = 0; f < 300; f++) sim.Step(default, new PlayerInput { Right = true, Space = f % 30 < 12 });
        for (int f = 0; f < 600; f++) sim.Step(default, default);
        output.WriteLine($"P2 after 5 s right+jump + 10 s idle: {p2.Body.Position} vel {p2.Body.Velocity} {p2.CurrentStateName} hp {p2.Health}, respawns {respawns}");
        Assert.True(p2.Body.Position.Y < 400f || respawns > 0, $"training's P2 left the plateau and is falling forever at y {p2.Body.Position.Y:F0}, never respawned");
    }
}
