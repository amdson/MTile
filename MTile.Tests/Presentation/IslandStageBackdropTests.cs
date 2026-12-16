using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Presentation;

// Section 3A (GAMEPLAY_VISUAL_POLISH.md): stage-anchored forest parallax backdrop for
// floating island stages vs preserved underground defaults on digging stages.
public class IslandStageBackdropTests
{
    private const float HorizonFrac = 0.575f;
    private const float GroundDrop  = 184f;

    [Theory]
    [InlineData("island")]
    [InlineData("fractured_island")]
    public void FloatingIslandStages_AnchorBackdropToSurfaceWithVoidMist(string stageName)
    {
        var stage = Stages.Get(stageName);
        Assert.NotNull(stage.Backdrop);
        Assert.Equal(40 * Chunk.TileSize, stage.Backdrop.SurfaceY);
        Assert.True(stage.Backdrop.FloatingVoidMist);
        Assert.InRange(stage.Backdrop.ParallaxYScale, 0.55f, 0.80f);
        Assert.InRange(stage.Backdrop.RayStrength, 0.50f, 0.75f);
        Assert.InRange(stage.Backdrop.WashAlpha, 0.25f, 0.45f);
        Assert.Equal(new Color(145, 174, 181), stage.Backdrop.WashColor);
    }

    [Theory]
    [InlineData("adventure")]
    [InlineData("forest")]
    [InlineData("depths")]
    [InlineData("duel_hall")]
    [InlineData("garden")]
    public void DiggingAndNonIslandStages_KeepDefaultNullBackdrop(string stageName)
    {
        var stage = Stages.Get(stageName);
        Assert.Null(stage.Backdrop);
    }

    [Fact]
    public void IslandSpawn_PlacesForestLayersInViewInsteadOfUnderground()
    {
        const int screenH = 840;
        const float zoom = 3.5f;
        const float spawnCamY = 420f;

        var islandBg = Stages.Get("island").Backdrop;
        float legacyTrack = TreeParallaxBackground.ComputeCamYTrack(spawnCamY, zoom, screenH, 1f, null);
        float islandTrack = TreeParallaxBackground.ComputeCamYTrack(spawnCamY, zoom, screenH, 1f, islandBg);

        // Legacy absolute tracking shoved the Z=0 ground line far above screen top (solid brown underground).
        float legacyNearY = TreeParallaxBackground.ComputeLayerGroundY(screenH, HorizonFrac, GroundDrop, legacyTrack, 0f);
        Assert.True(legacyNearY < 0f, $"expected legacy near ground off-top, got {legacyNearY}");

        // Anchored island tracking lifts trees into the viewport across far, mid, and near layers.
        float farY  = TreeParallaxBackground.ComputeLayerGroundY(screenH, HorizonFrac, GroundDrop, islandTrack, 9.0f);
        float midY  = TreeParallaxBackground.ComputeLayerGroundY(screenH, HorizonFrac, GroundDrop, islandTrack, 2.0f);
        float nearY = TreeParallaxBackground.ComputeLayerGroundY(screenH, HorizonFrac, GroundDrop, islandTrack, 0.35f);

        Assert.InRange(farY,  screenH * 0.45f, screenH * 0.75f);
        Assert.InRange(midY,  screenH * 0.60f, screenH * 0.90f);
        Assert.InRange(nearY, screenH * 0.80f, screenH * 1.10f);
        Assert.True(farY < midY && midY < nearY, "layers must remain ordered back-to-front");
    }

    [Fact]
    public void JumpTravelIsDamped_AndVoidDescentOpensBelowTrees()
    {
        const int screenH = 840;
        const float zoom = 3.5f;
        var islandBg = Stages.Get("island").Backdrop;

        float restTrack = TreeParallaxBackground.ComputeCamYTrack(420f, zoom, screenH, 1f, islandBg);
        float jumpTrack = TreeParallaxBackground.ComputeCamYTrack(370f, zoom, screenH, 1f, islandBg);
        float rawDelta  = (370f - 420f) * zoom;
        float dampedDelta = jumpTrack - restTrack;

        // Canopy vertical travel during a jump is damped to ~60-75% of full camera travel.
        float ratio = dampedDelta / rawDelta;
        Assert.InRange(ratio, 0.60f, 0.75f);

        // Falling toward the void raises the tree line upward, exposing open void mist beneath.
        float voidTrack = TreeParallaxBackground.ComputeCamYTrack(700f, zoom, screenH, 1f, islandBg);
        float restNear  = TreeParallaxBackground.ComputeLayerGroundY(screenH, HorizonFrac, GroundDrop, restTrack, 0.35f);
        float voidNear  = TreeParallaxBackground.ComputeLayerGroundY(screenH, HorizonFrac, GroundDrop, voidTrack, 0.35f);
        Assert.True(voidNear < restNear - 200f, $"void descent should lift tree line cleanly: rest={restNear:F1}, void={voidNear:F1}");
    }

    [Fact]
    public void RayScale_AttenuatesOnIslandAndPreservesFullStrengthByDefault()
    {
        Assert.Equal(1f, TreeParallaxBackground.ComputeRayScale(null));
        Assert.Equal(0.64f, TreeParallaxBackground.ComputeRayScale(Stages.Get("island").Backdrop), precision: 3);
    }
}
