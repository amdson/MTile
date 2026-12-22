using System;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// When does letting go of a charged RMB launch an avalanche? However hard the flick, it must
// launch and build; it must start within BlockPaintAction.EruptReach of the player; and
// putting the cursor back in the ground must still call it off.
public class AvalancheReleaseTests
{
    private const int Ground = 40, Ceiling = 22, PlayerGtx = 60;

    private static Vector2 Cell(int gtx, int gty) => BlockEruptionHelpers.CellCenter(gtx, gty);
    private static PlayerInput Rmb(Vector2 m, bool down = true) => new() { RightClick = down, MouseWorldPosition = m };

    private static Simulation Arena(bool ceiling = false)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < 50; r++)
            sb.Append(new string(r >= Ground || (ceiling && r < Ceiling) ? 'X' : 'O', 140)).Append('\n');
        var sim = new Simulation(SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0),
                                 Cell(PlayerGtx, Ground - 2));
        for (int f = 0; f < 20; f++) sim.Step(new PlayerInput { Num2 = f == 2 });
        return sim;
    }

    private static MassBall Ball(Simulation sim) => sim.Entities.OfType<MassBall>().FirstOrDefault();

    private static void Hold(Simulation sim, Vector2 at, int frames)
    {
        for (int f = 0; f < frames; f++) sim.Step(Rmb(at));
    }

    // Blocks standing between the floor and the ceiling.
    private static int Built(Simulation sim)
    {
        int n = 0;
        for (int y = Ceiling; y < Ground; y++)
            for (int x = 0; x < 140; x++)
                if (sim.Chunks.GetCellState(x, y) == TileState.Solid) n++;
        return n;
    }

    // `held` = frames the flick lasts before the frame the button comes up on. 0 is a flick
    // whose whole movement lands on the release frame; the long ones carry the ball far off
    // the ground, and under a ceiling put the cursor inside it.
    [Theory]
    [InlineData(90f, 0, 15f, false)]
    [InlineData(110f, 4, 45f, false)]
    [InlineData(180f, 8, 15f, false)]
    [InlineData(180f, 8, 90f, false)]
    [InlineData(70f, 3, 90f, true)]
    [InlineData(110f, 2, 45f, true)]
    [InlineData(180f, 6, 90f, true)]
    public void HardFlick_LaunchesAndBuilds(float pxPerFrame, int held, float degrees, bool ceiling)
    {
        var sim = Arena(ceiling);
        var cursor = Cell(PlayerGtx + 3, Ground + 1);
        Hold(sim, cursor, 90);
        float a = MathHelper.ToRadians(degrees);
        var step = new Vector2(MathF.Cos(a), -MathF.Sin(a)) * pxPerFrame;
        for (int f = 0; f < held; f++) sim.Step(Rmb(cursor += step));
        sim.Step(Rmb(cursor += step, down: false));

        Assert.NotNull(Ball(sim));
        for (int f = 0; f < 200; f++) sim.Step(Rmb(cursor, down: false));
        Assert.True(Built(sim) >= 40, $"launched but only built {Built(sim)} blocks");
    }

    [Fact]
    public void CursorPutBackInTheGround_CallsItOff()
    {
        var sim = Arena();
        var charge = Cell(PlayerGtx + 3, Ground + 1);
        Hold(sim, charge, 90);
        for (int f = 1; f <= 4; f++) sim.Step(Rmb(charge + new Vector2(25f, -25f) * f));
        Hold(sim, charge, 5);
        sim.Step(Rmb(charge, down: false));
        Assert.Null(Ball(sim));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(1, false)]
    public void ChargesOnlyWithinReach(int cellsPastReach, bool charges)
    {
        var sim = Arena();
        int gtx = PlayerGtx + (int)(BlockPaintAction.EruptReach / Chunk.TileSize) + cellsPastReach;
        Hold(sim, Cell(gtx, Ground), 90);
        Assert.Equal(charges, sim.Player.Abilities.Meters.CanFireEruption);
    }

    // Charged in reach, carried away along the ground, and flicked from out there.
    [Fact]
    public void ChargeCarriedOutOfReach_DoesNotLaunch()
    {
        var sim = Arena();
        var cursor = Cell(PlayerGtx + 3, Ground + 1);
        Hold(sim, cursor, 90);
        cursor = Cell(PlayerGtx + 30, Ground - 1);
        Hold(sim, cursor, 60);
        Assert.True(sim.Player.Abilities.Meters.CanFireEruption);
        for (int f = 0; f < 4; f++) sim.Step(Rmb(cursor += new Vector2(30f, -10f)));
        sim.Step(Rmb(cursor, down: false));
        Assert.Null(Ball(sim));
    }
}
