using System;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// The avalanche meter's paint lockout: a banked charge keeps charging out of ground
// instead of being spent by an accidental paint stroke, an empty meter still paints, and
// releasing the button empties the meter so the next stroke paints at once.
public class BlockPaintLockoutTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;

    private static ChunkMap FlatGround() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // Cell (TargetGtx, TargetGty) is the floor row of FlatGround; derive its world coords
    // from Chunk.TileSize instead of pinning them to the old 16px grid.
    private const int TargetGtx = 3, TargetGty = 3;
    private static readonly float FloorTopY = TargetGty * Chunk.TileSize;
    private static readonly float TargetCellCenterX = TargetGtx * Chunk.TileSize + Chunk.TileSize / 2f;
    private static readonly float TargetCellCenterY = TargetGty * Chunk.TileSize + Chunk.TileSize / 2f;

    // Standing rest height above the floor: floatHeight (= R) + hexagon bottom extent (R·sin60°).
    private static readonly float RestOffset = PlayerCharacter.Radius * (1f + MathF.Sin(MathF.PI / 3f));

    private static readonly Vector2 Start = new(TargetCellCenterX - Chunk.TileSize, FloorTopY - RestOffset);

    // Buried in the floor row (gty 3), well inside a solid cell.
    private static readonly Vector2 InSolid = new(TargetCellCenterX, TargetCellCenterY);

    private static SimConfigMulti Build(InputScript script, ChunkMap terrain, int frames) => new SimConfigMulti
    {
        Terrain = terrain,
        Frames  = frames,
        Dt      = Dt,
        Gravity = new Vector2(0f, 600f),
        Players = new[] { new SimPlayer { StartPosition = Start, Script = script } },
    };

    // Open air just above the floor, inside build reach — so a demoted stroke here would
    // visibly paint, which is what the lockout tests are measuring the absence of.
    private static readonly Vector2 InAir = new(TargetCellCenterX, TargetCellCenterY - Chunk.TileSize);

    private static PlayerInput Rmb(bool down) => new()
        { RightClick = down, MouseWorldPosition = InSolid };

    private static int SolidCount(ChunkMap c, int gtx0, int gtx1, int gty0, int gty1)
    {
        int n = 0;
        for (int gtx = gtx0; gtx <= gtx1; gtx++)
        for (int gty = gty0; gty <= gty1; gty++)
            if (c.GetCellState(gtx, gty) == TileState.Solid) n++;
        return n;
    }

    // Once there's a charge worth protecting, a held RMB keeps charging even out in open air instead of demoting into
    // a paint stroke — which would spend the charge (SpendForTiles falls through to
    // EruptMove) on tiles the player never asked for.
    [Fact]
    public void HeldRmbOutOfGround_KeepsChargingInsteadOfPainting()
    {
        var terrain = FlatGround();
        int before = SolidCount(terrain, 0, 8, 0, 3);

        float meterOnLeaving = 0f, meterAtEnd = 0f;
        SimRunner.RunMulti(Build(new InputScript()
                .For(6,  Rmb(false))
                .For(60, Rmb(true))                                             // charge, buried
                .Forever(new PlayerInput { RightClick = true, MouseWorldPosition = InAir }),
            terrain, frames: 126),
            onFrame: (f, ps) =>
            {
                var m = ps[0].Abilities.Meters;
                if (f == 66) meterOnLeaving = m.EruptMove;
                meterAtEnd = m.EruptMove;
            });

        int after = SolidCount(terrain, 0, 8, 0, 3);
        output.WriteLine($"meter {meterOnLeaving:F1} → {meterAtEnd:F1}, solid {before} → {after}");
        Assert.True(meterOnLeaving >= BuildMeters.PaintLockoutMin,
            $"Setup: the buried hold should have banked past the lockout; got {meterOnLeaving:F1}.");
        Assert.True(meterAtEnd > meterOnLeaving,
            $"The meter should keep charging out of ground; {meterOnLeaving:F1} → {meterAtEnd:F1}.");
        Assert.Equal(before, after);
    }

    // The other half of that rule: with an EMPTY meter the same hold still paints, so the
    // lockout gates the charged case only and doesn't quietly retire the painter.
    [Fact]
    public void HeldRmbOutOfGround_StillPaints_WhenNothingIsBanked()
    {
        var terrain = FlatGround();
        int before = SolidCount(terrain, 0, 8, 0, 3);

        SimRunner.RunMulti(Build(new InputScript()
                .For(6, new PlayerInput { MouseWorldPosition = InAir })
                .Forever(new PlayerInput { RightClick = true, MouseWorldPosition = InAir }),
            terrain, frames: 60));

        int after = SolidCount(terrain, 0, 8, 0, 3);
        output.WriteLine($"solid {before} → {after}");
        Assert.True(after > before, "An uncharged hold in open air must still paint.");
    }

    // ── Releasing the button clears the meter ───────────────────────────────────
    //
    // The lockout above is right for a LIVE hold and was wrong the moment the button
    // came up. A banked charge used to bleed at EruptDecay 60/s, so a full meter sat
    // above PaintLockoutMin for 3.7 seconds after release — nearly four seconds in which
    // the player could not place a block. Release now empties the meter outright.

    [Fact]
    public void ReleasingTheButton_EmptiesTheMeterAtOnce()
    {
        var terrain = FlatGround();

        float atRelease = 0f, oneFrameLater = 0f;
        bool locksPaintAfter = true;
        SimRunner.RunMulti(Build(new InputScript()
                .For(6,   Rmb(false))
                .For(130, Rmb(true))     // fill it the normal way
                .Forever( Rmb(false)),   // and let go
            terrain, frames: 145),
            onFrame: (f, ps) =>
            {
                var m = ps[0].Abilities.Meters;
                if (f == 135) atRelease     = m.EruptMove;
                if (f == 138) oneFrameLater = m.EruptMove;
                if (f >= 138) locksPaintAfter &= m.ChargeLocksPaint;
            });

        output.WriteLine($"meter {atRelease:F1} -> {oneFrameLater:F1}");
        Assert.True(atRelease >= BuildMeters.PaintLockoutMin,
            $"Setup: the hold should have filled the meter; got {atRelease:F1}.");
        Assert.Equal(0f, oneFrameLater);
        Assert.False(locksPaintAfter, "An emptied meter must not still be locking out paint.");
    }

    // The complaint this fixes, end to end: charge a full meter, let go, and the very
    // next stroke has to place blocks. Before the release-clear it painted nothing —
    // ChargeLocksPaint was still true off the banked 240, so the hold was read as another
    // charge — and stayed that way for about 3.7 seconds.
    [Fact]
    public void AfterAFullCharge_TheNextStrokePaintsImmediately()
    {
        var terrain = FlatGround();
        int before = SolidCount(terrain, 0, 8, 0, 3);

        SimRunner.RunMulti(Build(new InputScript()
                .For(6,   Rmb(false))
                .For(130, Rmb(true))                                            // charge, buried
                .For(6,   new PlayerInput { MouseWorldPosition = InAir })       // release
                .Forever(new PlayerInput { RightClick = true, MouseWorldPosition = InAir }),
            terrain, frames: 190));

        int after = SolidCount(terrain, 0, 8, 0, 3);
        output.WriteLine($"solid {before} -> {after}");
        Assert.True(after > before,
            "A stroke started right after releasing a full charge must paint.");
    }
}
