using System;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Regression suite for jumping while holding a horizontal direction under a
// ceiling (both near ceilings and ceilings several tiles overhead inside
// LatticeLookaheadPx). Previously, LatticePathPlanner's LateralTieBreak summed
// |Δperp|, which is path-independent for any monotone excursion to a ceiling-
// blocked off-axis goal; DP p-order tie-breaking then put all sideways/downward
// edges at the start of the path, causing the tracker to walk flat or duck
// downward instead of jumping.
public class JumpUnderCeilingTests(ITestOutputHelper output)
{
    private const int Ts = Chunk.TileSize;

    private static ChunkMap RoomWithCeiling(int openRows)
    {
        // Row 0: ceiling; rows 1..openRows: open; row openRows+1: floor.
        int rows = openRows + 2;
        int cols = 64;
        var sb = new StringBuilder();
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
                sb.Append((r == 0 || r == rows - 1) ? 'X' : 'O');
            if (r < rows - 1) sb.Append('\n');
        }
        return SimTerrain.FromAscii(sb.ToString());
    }

    private static float RestY(int floorRow) =>
        floorRow * Ts - (PlayerCharacter.Radius - PlayerCharacter.BodyHeightTrim)
        - MovementConfig.Current.FoldHoverOffset;

    [Theory]
    [InlineData(4,  1)]   // 44 px interior (~12 px above head)
    [InlineData(5,  1)]   // 55 px interior (~23 px above head)
    [InlineData(6,  1)]   // 66 px interior (~34 px above head)
    [InlineData(7,  1)]   // 77 px interior (~45 px above head)
    [InlineData(8,  1)]   // 88 px interior (~56 px above head)
    [InlineData(10, 1)]   // 110 px interior (far outside lookahead)
    [InlineData(5, -1)]   // mirror: holding Left
    [InlineData(7, -1)]
    public void StandingJump_HoldingForward_UnderCeiling_RisesFullAvailableHeight(int openRows, int dir)
    {
        var chunks = RoomWithCeiling(openRows);
        int floorRow = openRows + 1;
        float startX = 32 * Ts;
        var sim = new Simulation(chunks, new Vector2(startX, RestY(floorRow)));

        for (int f = 0; f < 20; f++) sim.Step(default);

        float startY = sim.Player.Body.Position.Y;
        float minY = startY;
        float minVy = 0f;

        for (int f = 0; f < 60; f++)
        {
            var inp = new PlayerInput { Right = dir > 0, Left = dir < 0, Space = f < 12 };
            sim.Step(inp);
            var b = sim.Player.Body;
            minY = MathF.Min(minY, b.Position.Y);
            minVy = MathF.Min(minVy, b.Velocity.Y);
        }

        float rise = startY - minY;
        float ceilingBottom = 1 * Ts;
        float headroom = (startY - PlayerCharacter.Radius) - ceilingBottom;
        output.WriteLine($"standing openRows={openRows} dir={dir} headroom={headroom:F1}px rise={rise:F1}px minVy={minVy:F1}");
        Assert.True(rise >= MathF.Min(28f, headroom - 2f),
            $"openRows={openRows} dir={dir} (headroom {headroom:F1}px): rise={rise:F1}px, minVy={minVy:F1}");
    }

    [Theory]
    [InlineData(4,  1)]
    [InlineData(5,  1)]
    [InlineData(6,  1)]
    [InlineData(7,  1)]
    [InlineData(8,  1)]
    [InlineData(10, 1)]
    [InlineData(5, -1)]
    [InlineData(7, -1)]
    public void RunningJump_UnderCeiling_RisesFullAvailableHeight(int openRows, int dir)
    {
        var chunks = RoomWithCeiling(openRows);
        int floorRow = openRows + 1;
        float startX = 32 * Ts;
        var sim = new Simulation(chunks, new Vector2(startX, RestY(floorRow)));

        var run = new PlayerInput { Right = dir > 0, Left = dir < 0 };
        for (int f = 0; f < 30; f++) sim.Step(run);

        float startY = sim.Player.Body.Position.Y;
        float minY = startY;
        float minVy = 0f;
        bool enteredRunningJump = false;

        for (int f = 0; f < 60; f++)
        {
            var inp = run with { Space = f < 12 };
            sim.Step(inp);
            var b = sim.Player.Body;
            minY = MathF.Min(minY, b.Position.Y);
            minVy = MathF.Min(minVy, b.Velocity.Y);
            enteredRunningJump |= sim.Player.CurrentStateName.Contains("RunningJump");
        }

        float rise = startY - minY;
        float ceilingBottom = 1 * Ts;
        float headroom = (startY - PlayerCharacter.Radius) - ceilingBottom;
        output.WriteLine($"running openRows={openRows} dir={dir} headroom={headroom:F1}px rise={rise:F1}px minVy={minVy:F1} runningJump={enteredRunningJump}");
        Assert.True(enteredRunningJump, "expected RunningJumpState");
        Assert.True(rise >= MathF.Min(28f, headroom - 2f),
            $"running openRows={openRows} dir={dir} (headroom {headroom:F1}px): rise={rise:F1}px, minVy={minVy:F1}");
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    public void TapJump_HoldingForward_UnderCeiling_StillHops(int openRows)
    {
        var chunks = RoomWithCeiling(openRows);
        int floorRow = openRows + 1;
        var sim = new Simulation(chunks, new Vector2(32 * Ts, RestY(floorRow)));

        for (int f = 0; f < 20; f++) sim.Step(default);
        float startY = sim.Player.Body.Position.Y;
        float minY = startY;

        for (int f = 0; f < 40; f++)
        {
            sim.Step(new PlayerInput { Right = true, Space = f == 0 });
            minY = MathF.Min(minY, sim.Player.Body.Position.Y);
        }

        float rise = startY - minY;
        output.WriteLine($"tap openRows={openRows} rise={rise:F1}px");
        Assert.True(rise >= 6f, $"tap jump under ceiling barely hopped: rise={rise:F1}px");
    }

    [Fact]
    public void Planner_DiagonalJumpUnderCeiling_FirstStepRisesAlongIntent()
    {
        // 5 open rows: ceiling C-obstacle is well inside LookaheadPx (56 px)
        // while leaving ~23 px of headroom above the head.
        var chunks = RoomWithCeiling(5);
        var seed = new Vector2(20 * Ts, RestY(6));
        var body = new PlayerCharacter(seed).Body;
        var planner = new LatticePathPlanner();
        var path = new CoastSample[LatticePathPlanner.MaxPath];
        var u = Vector2.Normalize(new Vector2(MovementConfig.Current.MaxWalkSpeed, -MovementConfig.Current.JumpTopSpeed));

        int n = planner.Solve(chunks, body.Polygon, seed, Vector2.Zero, u,
            hover: false, hoverOffset: 0f, riseCost: 0f, recoverCost: 0f, path, out _, out bool bonk);

        Assert.True(n >= 3 && !bonk, $"expected a valid rising route: n={n} {planner.LastDebug}");
        var step0 = path[1].Pos - path[0].Pos;
        output.WriteLine($"step0=({step0.X:F2},{step0.Y:F2}) end=({path[n - 1].Pos.X:F1},{path[n - 1].Pos.Y:F1})");
        Assert.True(step0.Y < -1f, $"first step must rise, got ({step0.X:F2},{step0.Y:F2})");
        Assert.True(Vector2.Dot(Vector2.Normalize(step0), u) > 0.9f,
            $"first step should hug intent u=({u.X:F2},{u.Y:F2}), got ({step0.X:F2},{step0.Y:F2})");
    }
}
