using System;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;

namespace MTile.Tests;

// AirborneDriver's LegTuck rule: terrain inside the dangling legs' space (sample.LegSquash)
// folds the legs up; it holds through its fold-in and until the legs have room again.
public class AnimLegTuckTests
{
    private static CharacterAnimSample Air(float vy, float legSquash)
        => new(Vector2.Zero, new Vector2(0f, vy), 1, grounded: false, "Jumping", "None", 1f / 60f,
               legSquash: legSquash);

    private static AnimClip Pick(AnimClip current, float clipTime, float vy, float legSquash)
    {
        var st = new CharacterAnimState { Clip = current, ClipTime = clipTime };
        return new AirborneDriver().Select(Air(vy, legSquash), in st, default).Clip;
    }

    [Theory]
    [InlineData(AnimClip.Jump, -200f)]
    [InlineData(AnimClip.Apex, -10f)]
    [InlineData(AnimClip.Fall, 200f)]
    public void BuriedLegs_Tuck_FromAnyAirClip(AnimClip from, float vy)
        => Assert.Equal(AnimClip.LegTuck, Pick(from, 1f, vy, AirborneDriver.TuckEnter + 1f));

    [Fact]
    public void ClearLegs_KeepTheOrdinaryAirClips()
    {
        Assert.Equal(AnimClip.Jump, Pick(AnimClip.Jump, 1f, -200f, 0f));
        Assert.Equal(AnimClip.Fall, Pick(AnimClip.Fall, 1f, 200f, 0f));
    }

    [Fact]
    public void Tuck_HoldsBetweenTheExitAndEnterThresholds()
    {
        float mid = 0.5f * (AirborneDriver.TuckExit + AirborneDriver.TuckEnter);
        Assert.Equal(AnimClip.Jump,    Pick(AnimClip.Jump,    1f, -200f, mid));   // not enough to enter
        Assert.Equal(AnimClip.LegTuck, Pick(AnimClip.LegTuck, 1f, -200f, mid));   // enough to stay
    }

    [Fact]
    public void Tuck_PlaysItsFoldInBeforeReleasing()
    {
        Assert.Equal(AnimClip.LegTuck, Pick(AnimClip.LegTuck, 0f, 200f, 0f));
        Assert.Equal(AnimClip.Fall,    Pick(AnimClip.LegTuck, AirborneDriver.TuckMinHold + 0.01f, 200f, 0f));
    }

    [Fact]
    public void UnfoldingWhileRising_ResumesJumpPastItsPushOff()
    {
        var st = new CharacterAnimState { Clip = AnimClip.LegTuck, ClipTime = 1f };
        var choice = new AirborneDriver().Select(Air(-200f, 0f), in st, default);
        Assert.Equal(AnimClip.Jump, choice.Clip);
        Assert.True(choice.StartT > 0f);
    }

    // --- the signal ---------------------------------------------------------------

    // Deepest LegSquash seen on any airborne frame of a held jump to the right, taken from
    // right beside a raised ledge (ledgeTiles > 0) or over open floor: the body clears the
    // lip while its legs are still below the ledge top.
    private static float DeepestAirborneSquash(int ledgeTiles)
    {
        const int W = 40, Sky = 12, LedgeCol = 8;
        var sb = new StringBuilder();
        for (int r = 0; r < Sky; r++)
            sb.AppendLine(r >= Sky - ledgeTiles
                ? new string('O', LedgeCol) + new string('X', W - LedgeCol)
                : new string('O', W));
        sb.AppendLine(new string('X', W));
        sb.AppendLine(new string('X', W));
        var sim = new Simulation(SimTerrain.FromAscii(sb.ToString()),
                                 new Vector2(LedgeCol * Chunk.TileSize - 1.5f * PlayerCharacter.Radius, Sky * Chunk.TileSize - 2f * PlayerCharacter.Radius));
        for (int f = 0; f < 40; f++) sim.Step(default);

        float deepest = 0f;
        var input = new PlayerInput { Right = true, Space = true };
        for (int f = 0; f < 90; f++)
        {
            sim.Step(input);
            if (sim.Player.IsGrounded) continue;
            var s = CharacterAnimSample.From(sim.Player, 1f / 60f, chunks: sim.Chunks);
            deepest = MathF.Max(deepest, s.LegSquash);
        }
        return deepest;
    }

    [Fact]
    public void JumpOverFlatGround_NeverReportsBuriedLegs()
        => Assert.True(DeepestAirborneSquash(0) <= AirborneDriver.TuckEnter);

    [Fact]
    public void JumpOntoALedge_ReportsBuriedLegs()
        => Assert.True(DeepestAirborneSquash(3) > AirborneDriver.TuckEnter);
}
