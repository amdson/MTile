using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// Section 3B (GAMEPLAY_VISUAL_POLISH.md): canonical 420-world-unit horizontal view for
// versus stages across window widths, 1x/2x DPI scales, and >16:9 pillarbox bounds.
public class SimulationCameraViewTests
{
    [Theory]
    [InlineData(1100, 800, 1f)]
    [InlineData(1100, 800, 2f)]
    [InlineData(1470, 840, 1f)]
    [InlineData(1470, 840, 2f)]
    [InlineData(1920, 1080, 1f)]
    [InlineData(1920, 1080, 2f)]
    [InlineData(800, 900, 1f)]
    [InlineData(2560, 1080, 1f)]
    [InlineData(2560, 1080, 2f)]
    [InlineData(3440, 1440, 1f)]
    public void VersusView_ShowsIdentical420WorldUnitsAtEverySizeAndDpi(int logicalW, int logicalH, float dpi)
    {
        int pxW = (int)MathF.Round(logicalW * dpi);
        int pxH = (int)MathF.Round(logicalH * dpi);
        var view = Camera.ComputeVersusView(pxW, pxH, dpi);

        var cam = new Camera { Position = new Vector2(880f, 420f), Zoom = view.PixelZoom };
        var center = new Vector2(pxW / 2f, pxH / 2f);

        var leftWorld  = cam.ScreenToWorld(new Vector2(view.PlayAreaPx.Left,  center.Y), center);
        var rightWorld = cam.ScreenToWorld(new Vector2(view.PlayAreaPx.Right, center.Y), center);
        float visibleWidth = rightWorld.X - leftWorld.X;

        Assert.InRange(visibleWidth, Camera.VersusVisibleWorldWidth - 0.5f, Camera.VersusVisibleWorldWidth + 0.5f);
        Assert.Equal(view.LogicalZoom * dpi, view.PixelZoom, precision: 4);

        // Two different window widths show the exact same stage columns at spawn.
        Assert.InRange(leftWorld.X,  cam.Position.X - 210.5f, cam.Position.X - 209.5f);
        Assert.InRange(rightWorld.X, cam.Position.X + 209.5f, cam.Position.X + 210.5f);
    }

    [Fact]
    public void VersusView_UltrawideUsesCentered16By9PlayAreaWithPillarbox()
    {
        var narrow = Camera.ComputeVersusView(1100, 800, 1f);
        Assert.False(narrow.HasPillarbox);
        Assert.Equal(new Rectangle(0, 0, 1100, 800), narrow.PlayAreaPx);

        var hd = Camera.ComputeVersusView(1920, 1080, 1f);
        Assert.False(hd.HasPillarbox);
        Assert.Equal(new Rectangle(0, 0, 1920, 1080), hd.PlayAreaPx);

        var ultra = Camera.ComputeVersusView(2560, 1080, 1f);
        Assert.True(ultra.HasPillarbox);
        Assert.Equal(1920, ultra.PlayAreaPx.Width);
        Assert.Equal(320, ultra.PlayAreaPx.Left);
        Assert.Equal(1080, ultra.PlayAreaPx.Height);
        // Same visible jump height as 1920x1080 — ultrawide never crops vertical view.
        Assert.Equal(hd.PixelZoom, ultra.PixelZoom, precision: 4);
    }

    [Fact]
    public void VersusView_FitsBothIslandSpawnsWithin12PercentInsets()
    {
        var island = Stages.Get("island");
        float span = MathF.Abs(island.SecondSpawn!.Value.X - island.PlayerSpawn.X);
        float usableWidth = Camera.VersusVisibleWorldWidth * (1f - 2f * 0.12f);
        Assert.True(span < usableWidth, $"Island spawns ({span:F1}) must fit inside 12% insets ({usableWidth:F1})");
    }

    [Fact]
    public void ScreenToGesture_RemainsIndependentOfDerivedVersusZoom()
    {
        var vNarrow = Camera.ComputeVersusView(1100, 800, 1f);
        var vWide   = Camera.ComputeVersusView(1920, 1080, 2f);

        var c1 = new Camera { Position = new Vector2(500f, 400f), Zoom = vNarrow.PixelZoom };
        var c2 = new Camera { Position = new Vector2(500f, 400f), Zoom = vWide.PixelZoom };

        // Same 70-point drag from screen center yields identical gesture delta regardless of zoom or DPI.
        var center1 = new Vector2(550f, 400f);
        var center2 = new Vector2(1920f, 1080f);
        var g1 = c1.ScreenToGesture(center1 + new Vector2(70f, -35f), center1, dpiScale: 1f)
               - c1.ScreenToGesture(center1, center1, dpiScale: 1f);
        var g2 = c2.ScreenToGesture(center2 + new Vector2(140f, -70f), center2, dpiScale: 2f)
               - c2.ScreenToGesture(center2, center2, dpiScale: 2f);

        Assert.Equal(g1.X, g2.X, precision: 4);
        Assert.Equal(g1.Y, g2.Y, precision: 4);
        Assert.Equal(70f / Camera.CanonicalZoom, g1.X, precision: 4);
    }
}
