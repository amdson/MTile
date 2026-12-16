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

    // ── Section 3C: Two-player versus framing camera ─────────────────────────────

    [Theory]
    [InlineData(1100, 800, 1f, false)]
    [InlineData(1100, 800, 2f, false)]
    [InlineData(1100, 800, 1f, true)]
    [InlineData(1100, 800, 2f, true)]
    [InlineData(1920, 1080, 1f, false)]
    [InlineData(1920, 1080, 2f, false)]
    [InlineData(1920, 1080, 1f, true)]
    [InlineData(1920, 1080, 2f, true)]
    [InlineData(2560, 1080, 1f, false)]
    [InlineData(2560, 1080, 2f, true)]
    public void DuelCamera_FitsBothIslandSpawnsInside12PercentInsets_ForBothSeats(
        int logicalW, int logicalH, float dpi, bool localIsP2)
    {
        var island = Stages.Get("island");
        var p1 = island.PlayerSpawn;
        var p2 = island.SecondSpawn!.Value;
        var localPos = localIsP2 ? p2 : p1;
        var oppPos   = localIsP2 ? p1 : p2;

        int pxW = (int)MathF.Round(logicalW * dpi);
        int pxH = (int)MathF.Round(logicalH * dpi);
        var view   = Camera.ComputeVersusView(pxW, pxH, dpi);
        var center = new Vector2(pxW / 2f, pxH / 2f);

        var frame = Camera.ComputeDuelFrame(localPos, oppPos, view.PlayAreaPx.Width, view.PixelZoom);
        Assert.True(frame.BothFit);
        Assert.Equal(0, frame.DistantOpponentDirection);
        Assert.InRange(frame.DesiredTarget.X, frame.ClampMinX - 1e-3f, frame.ClampMaxX + 1e-3f);
        Assert.Equal(localPos.Y, frame.DesiredTarget.Y, precision: 4);

        // Verify both immediate spawn framing and steady-state stepping stay inside 12% insets.
        var cam = new Camera { Zoom = view.PixelZoom };
        cam.ResetDuelCamera(localPos, oppPos, view.PlayAreaPx);
        for (int i = 0; i < 60; i++)
            cam.StepDuelCamera(localPos, oppPos, view.PlayAreaPx, center, Simulation.FixedDt);

        Assert.Equal(view.PixelZoom, cam.Zoom, precision: 4);
        Assert.Null(cam.OffscreenOpponent);
        Assert.InRange(cam.Position.X, frame.ClampMinX - 0.05f, frame.ClampMaxX + 0.05f);

        var xform    = cam.GetTransform(center);
        var p1Screen = Vector2.Transform(p1, xform);
        var p2Screen = Vector2.Transform(p2, xform);
        float insetPx = view.PlayAreaPx.Width * Camera.DuelHorizontalInset;
        float minSafePx = view.PlayAreaPx.Left  + insetPx - 0.5f;
        float maxSafePx = view.PlayAreaPx.Right - insetPx + 0.5f;

        Assert.InRange(p1Screen.X, minSafePx, maxSafePx);
        Assert.InRange(p2Screen.X, minSafePx, maxSafePx);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuelFrame_Biases10PercentTowardLocalSeat_WhenSlackAvailable(bool localIsP2)
    {
        var view = Camera.ComputeVersusView(1920, 1080, 1f);
        var p1 = new Vector2(800f, 420f);
        var p2 = new Vector2(900f, 420f); // 100u apart << 319.2u -> plenty of clamp slack
        var localPos = localIsP2 ? p2 : p1;
        var oppPos   = localIsP2 ? p1 : p2;

        var frame = Camera.ComputeDuelFrame(localPos, oppPos, view.PlayAreaPx.Width, view.PixelZoom);
        float midX = 850f;
        float expectedX = MathHelper.Lerp(midX, localPos.X, Camera.DuelLocalBias);

        Assert.True(frame.BothFit);
        Assert.Equal(expectedX, frame.DesiredTarget.X, precision: 3);
        Assert.Equal(localPos.Y, frame.DesiredTarget.Y, precision: 3);
    }

    [Theory]
    [InlineData(1100, 800, 1f)]
    [InlineData(1920, 1080, 2f)]
    public void DuelCamera_OpponentJump_DoesNotLiftCameraY(int logicalW, int logicalH, float dpi)
    {
        int pxW = (int)MathF.Round(logicalW * dpi);
        int pxH = (int)MathF.Round(logicalH * dpi);
        var view   = Camera.ComputeVersusView(pxW, pxH, dpi);
        var center = new Vector2(pxW / 2f, pxH / 2f);

        var localPos = new Vector2(780f, 420f);
        var oppPos   = new Vector2(980f, 420f);
        var cam = new Camera { Zoom = view.PixelZoom };
        cam.ResetDuelCamera(localPos, oppPos, view.PlayAreaPx);
        float baselineY = cam.Position.Y;

        // Opponent leaps 180 world units upward and lands again; local stays grounded.
        for (int i = 0; i < 60; i++)
        {
            float t = i / 59f;
            float jumpOffset = -180f * MathF.Sin(t * MathF.PI);
            var jumpingOpp = new Vector2(oppPos.X, oppPos.Y + jumpOffset);
            var frame = cam.StepDuelCamera(localPos, jumpingOpp, view.PlayAreaPx, center, Simulation.FixedDt);

            Assert.Equal(localPos.Y, frame.DesiredTarget.Y, precision: 4);
            Assert.Equal(baselineY, cam.Position.Y, precision: 4);
        }
    }

    [Theory]
    [InlineData(+1)]
    [InlineData(-1)]
    public void DuelCamera_WideSeparation_FavorsLocal_NeverZoomsOut_AndPopulatesOffscreenIndicator(int oppSide)
    {
        var view   = Camera.ComputeVersusView(1100, 800, 1f);
        var center = new Vector2(550f, 400f);
        var localPos = new Vector2(800f, 420f);
        var oppPos   = new Vector2(800f + oppSide * 520f, 380f); // >> 2 * h (~319.2)

        var frame = Camera.ComputeDuelFrame(localPos, oppPos, view.PlayAreaPx.Width, view.PixelZoom);
        Assert.False(frame.BothFit);
        Assert.Equal(oppSide, frame.DistantOpponentDirection);
        Assert.Equal(localPos.X, frame.DesiredTarget.X, precision: 3);

        var cam = new Camera { Zoom = view.PixelZoom };
        cam.ResetDuelCamera(localPos, oppPos, view.PlayAreaPx);
        for (int i = 0; i < 30; i++)
            cam.StepDuelCamera(localPos, oppPos, view.PlayAreaPx, center, Simulation.FixedDt);

        // Zoom is never reduced to chase a distant opponent.
        Assert.Equal(view.PixelZoom, cam.Zoom, precision: 4);

        // Local player stays strictly inside the viewport and 12% insets.
        float localScreenX = Vector2.Transform(localPos, cam.GetTransform(center)).X;
        float insetPx = view.PlayAreaPx.Width * Camera.DuelHorizontalInset;
        Assert.InRange(localScreenX, view.PlayAreaPx.Left + insetPx, view.PlayAreaPx.Right - insetPx);
        Assert.True(MathF.Abs(cam.Position.X - localPos.X) < MathF.Abs(cam.Position.X - (localPos.X + oppPos.X) * 0.5f));

        // Distant opponent direction marker is populated with exact direction & metadata.
        Assert.True(cam.OffscreenOpponent.HasValue);
        var ind = cam.OffscreenOpponent!.Value;
        Assert.Equal(oppSide, ind.Direction);
        Assert.Equal(oppPos, ind.OpponentWorldPos);
        Assert.True(ind.EdgeOffsetWorld > 0f);
        Assert.True(ind.DistanceWorld > 2f * frame.InsetHalfWidthWorld);
        Assert.InRange(ind.ScreenYFraction, 0.12f, 0.88f);

        // Walking back into range clears the indicator cleanly.
        var nearOpp = new Vector2(localPos.X + oppSide * 120f, 420f);
        for (int i = 0; i < 60; i++)
            cam.StepDuelCamera(localPos, nearOpp, view.PlayAreaPx, center, Simulation.FixedDt);
        Assert.Null(cam.OffscreenOpponent);
    }

    [Fact]
    public void DuelFrame_IsContinuousAcrossTwoHBoundary()
    {
        var view = Camera.ComputeVersusView(1920, 1080, 1f);
        var localPos = new Vector2(500f, 420f);
        float twoH = 2f * (0.5f - Camera.DuelHorizontalInset) * Camera.VersusVisibleWorldWidth;

        var justInside  = Camera.ComputeDuelFrame(localPos, new Vector2(localPos.X + twoH - 0.1f, 420f), view.PlayAreaPx.Width, view.PixelZoom);
        var justOutside = Camera.ComputeDuelFrame(localPos, new Vector2(localPos.X + twoH + 0.1f, 420f), view.PlayAreaPx.Width, view.PixelZoom);

        Assert.True(justInside.BothFit);
        Assert.False(justOutside.BothFit);
        Assert.InRange(MathF.Abs(justOutside.DesiredTarget.X - justInside.DesiredTarget.X), 0f, 0.25f);
    }

    [Fact]
    public void DuelCamera_SmoothsTransitionsOnOpponentAndLocalRespawnTeleports()
    {
        var view   = Camera.ComputeVersusView(1920, 1080, 1f);
        var center = new Vector2(960f, 540f);
        var localPos = new Vector2(731.5f, 420f);
        var oppPos   = new Vector2(1028.5f, 420f);

        var cam = new Camera { Zoom = view.PixelZoom };
        cam.ResetDuelCamera(localPos, oppPos, view.PlayAreaPx);
        float beforeX = cam.Position.X;

        // Opponent teleports/respawns to the far left side of local (~264u target shift).
        var respawnedOpp = new Vector2(450f, 420f);
        cam.StepDuelCamera(localPos, respawnedOpp, view.PlayAreaPx, center, Simulation.FixedDt);
        float firstFrameStepX = MathF.Abs(cam.Position.X - beforeX);
        Assert.True(firstFrameStepX <= Camera.DuelMaxPanSpeedWorld * Simulation.FixedDt + 0.05f,
            $"Opponent respawn must glide smoothly, not snap (moved {firstFrameStepX:F2}u in 1 frame)");
        Assert.True(firstFrameStepX > 0.1f);

        // Converges cleanly inside [lo, hi] within 1 second.
        Camera.DuelFrame finalFrame = default;
        for (int i = 0; i < 60; i++)
            finalFrame = cam.StepDuelCamera(localPos, respawnedOpp, view.PlayAreaPx, center, Simulation.FixedDt);
        Assert.InRange(cam.Position.X, finalFrame.ClampMinX - 0.1f, finalFrame.ClampMaxX + 0.1f);

        // Local player falls into void and respawns back on stage (large 2D teleport).
        var voidPos = new Vector2(1350f, 920f);
        cam.ResetDuelCamera(voidPos, oppPos, view.PlayAreaPx);
        var beforeLocalRespawn = cam.Position;
        cam.StepDuelCamera(localPos, oppPos, view.PlayAreaPx, center, Simulation.FixedDt);
        float localStep = Vector2.Distance(cam.Position, beforeLocalRespawn);
        Assert.True(localStep <= Camera.DuelMaxRespawnPanSpeed * Simulation.FixedDt + 0.5f,
            $"Local respawn must glide smoothly, not teleport (moved {localStep:F2}u in 1 frame)");

        for (int i = 0; i < 90; i++)
            finalFrame = cam.StepDuelCamera(localPos, oppPos, view.PlayAreaPx, center, Simulation.FixedDt);
        Assert.InRange(cam.Position.X, finalFrame.ClampMinX - 0.5f, finalFrame.ClampMaxX + 0.5f);
        Assert.InRange(cam.Position.Y, localPos.Y - 1f, localPos.Y + 1f);
    }

    [Fact]
    public void ParkedPointerDuringOpponentMotionRespawnAndResize_ProducesZeroGestureDriftAndNoFalseSwipe()
    {
        var view = Camera.ComputeVersusView(1100, 800, 1f);
        var localPos = new Vector2(731.5f, 420f);
        var oppPos   = new Vector2(1028.5f, 420f);

        var viewCam = new Camera { Zoom = view.PixelZoom };
        viewCam.ResetDuelCamera(localPos, oppPos, view.PlayAreaPx);

        // Local-only shadow gesture camera (mirrors Game1._gestureCamera).
        var gestureCam = new Camera { Buffer = float.PositiveInfinity, Position = localPos, Zoom = Camera.CanonicalZoom };

        var parser = new InputParser();
        var ctl    = new Controller();
        var buf    = new IntentBuffer();
        int frameIdx = 0;
        int holdFrames = SimFrames.FromSeconds(InputParser.ClickMaxHoldSeconds, Simulation.FixedDt) + 12;

        // Pointer parked at fixed logical offset (+48pt, -16pt) from viewport center.
        var parkedOffsetPts = new Vector2(48f, -16f);
        Vector2 initialGesturePos = default;
        Vector2 initialAimPos = default;

        // Establish unpressed frame 0.
        var center0 = new Vector2(550f, 400f);
        gestureCam.Position = localPos;
        initialGesturePos = gestureCam.ScreenToGesture(center0 + parkedOffsetPts, center0, dpiScale: 1f);
        initialAimPos     = viewCam.ScreenToWorld(center0 + parkedOffsetPts, center0);
        ctl.InjectInput(new PlayerInput
        {
            LeftClick            = false,
            MouseWorldPosition   = initialAimPos,
            MouseGesturePosition = initialGesturePos,
        });
        parser.Detect(ctl, buf, frameIdx++, Simulation.FixedDt, localPos);

        // Hold LMB while opponent sprints across the stage, teleports/respawns, and window resizes/changes DPI.
        var viewports = new (int W, int H, float Dpi)[]
        {
            (1100, 800, 1f),
            (1920, 1080, 2f),
            (2560, 1080, 1f),
            (1100, 800, 1f),
        };

        for (int i = 0; i < holdFrames; i++)
        {
            var vpSpec = viewports[i * viewports.Length / holdFrames];
            int pxW = (int)MathF.Round(vpSpec.W * vpSpec.Dpi);
            int pxH = (int)MathF.Round(vpSpec.H * vpSpec.Dpi);
            var curView = Camera.ComputeVersusView(pxW, pxH, vpSpec.Dpi);
            var center  = new Vector2(pxW / 2f, pxH / 2f);
            var screenPos = center + parkedOffsetPts * vpSpec.Dpi;

            viewCam.Zoom = curView.PixelZoom;
            // Opponent sprints left, then teleports far right (respawn).
            oppPos = i == holdFrames / 2
                ? new Vector2(1400f, 420f)
                : new Vector2(oppPos.X - 7f, 420f - 60f * MathF.Sin(i * 0.3f));

            gestureCam.Position = localPos;
            var mouseWorld   = viewCam.ScreenToWorld(screenPos, center);
            var mouseGesture = gestureCam.ScreenToGesture(screenPos, center, vpSpec.Dpi);

            Assert.Equal(initialGesturePos.X, mouseGesture.X, precision: 4);
            Assert.Equal(initialGesturePos.Y, mouseGesture.Y, precision: 4);

            ctl.InjectInput(new PlayerInput
            {
                LeftClick            = true,
                MouseWorldPosition   = mouseWorld,
                MouseGesturePosition = mouseGesture,
            });
            parser.Detect(ctl, buf, frameIdx++, Simulation.FixedDt, localPos);

            // Step duel camera with gestureHoldActive=true (freezes opponent-driven pan).
            Vector2 camBefore = viewCam.Position;
            viewCam.StepDuelCamera(localPos, oppPos, curView.PlayAreaPx, center, Simulation.FixedDt, gestureHoldActive: true);
            Assert.Equal(camBefore.X, viewCam.Position.X, precision: 4);
            Assert.Equal(camBefore.Y, viewCam.Position.Y, precision: 4);
            gestureCam.TrackTarget(localPos, center, Simulation.FixedDt);
        }

        // Release LMB at same parked screen offset.
        var finalCenter = new Vector2(550f, 400f);
        var releaseGesture = gestureCam.ScreenToGesture(finalCenter + parkedOffsetPts, finalCenter, dpiScale: 1f);
        Assert.Equal(initialGesturePos.X, releaseGesture.X, precision: 4);
        Assert.Equal(initialGesturePos.Y, releaseGesture.Y, precision: 4);
        ctl.InjectInput(new PlayerInput
        {
            LeftClick            = false,
            MouseWorldPosition   = viewCam.ScreenToWorld(finalCenter + parkedOffsetPts, finalCenter),
            MouseGesturePosition = releaseGesture,
        });
        parser.Detect(ctl, buf, frameIdx++, Simulation.FixedDt, localPos);

        Assert.False(buf.Peek(IntentType.Stab, frameIdx, out _),
            "opponent motion, respawn, and resize must not turn a parked pointer into a stab");
        Assert.False(buf.Peek(IntentType.Circle, frameIdx, out _),
            "opponent motion, respawn, and resize must not turn a parked pointer into a circle");
        Assert.False(buf.Peek(IntentType.Click, frameIdx, out _),
            "long hold must not emit a click");
    }

    [Fact]
    public void DeliberateSwipeDuringOpponentMovement_StillRegistersStabInHandDirection()
    {
        var view   = Camera.ComputeVersusView(1100, 800, 1f);
        var center = new Vector2(550f, 400f);
        var localPos = new Vector2(731.5f, 420f);
        var oppPos   = new Vector2(1028.5f, 420f);

        var viewCam    = new Camera { Zoom = view.PixelZoom };
        viewCam.ResetDuelCamera(localPos, oppPos, view.PlayAreaPx);
        var gestureCam = new Camera { Buffer = float.PositiveInfinity, Position = localPos, Zoom = Camera.CanonicalZoom };

        var parser = new InputParser();
        var ctl    = new Controller();
        var buf    = new IntentBuffer();
        int frameIdx = 0;
        int holdFrames = SimFrames.FromSeconds(InputParser.ClickMaxHoldSeconds, Simulation.FixedDt) + 6;

        void Sample(Vector2 offsetPts, bool lmb)
        {
            gestureCam.Position = localPos;
            var screenPos = center + offsetPts;
            ctl.InjectInput(new PlayerInput
            {
                LeftClick            = lmb,
                MouseWorldPosition   = viewCam.ScreenToWorld(screenPos, center),
                MouseGesturePosition = gestureCam.ScreenToGesture(screenPos, center, dpiScale: 1f),
            });
            parser.Detect(ctl, buf, frameIdx++, Simulation.FixedDt, localPos);
            viewCam.StepDuelCamera(localPos, oppPos, view.PlayAreaPx, center, Simulation.FixedDt, gestureHoldActive: lmb);
        }

        // Opponent runs rapidly left while the player deliberately swipes UP on screen.
        var cursorOffset = Vector2.Zero;
        Sample(cursorOffset, lmb: false);
        for (int i = 0; i < holdFrames; i++)
        {
            oppPos.X -= 6f;
            cursorOffset.Y -= 5f;
            Sample(cursorOffset, lmb: true);
        }
        Sample(cursorOffset, lmb: false);

        Assert.True(buf.Peek(IntentType.Stab, frameIdx, out var stab));
        Assert.Equal(0f, stab.Direction.X, precision: 3);
        Assert.Equal(-1f, stab.Direction.Y, precision: 3);
    }

    [Fact]
    public void DuelCamera_HoldFreezesOpponentShift_WhilePreservingLocalTracking()
    {
        var view   = Camera.ComputeVersusView(1920, 1080, 1f);
        var center = new Vector2(960f, 540f);
        var localPos = new Vector2(800f, 420f);
        var oppPos   = new Vector2(920f, 420f);

        var cam = new Camera { Zoom = view.PixelZoom };
        cam.ResetDuelCamera(localPos, oppPos, view.PlayAreaPx);
        float initialOffset = cam.Position.X - localPos.X;

        // While holding LMB, local runs right +60u while opponent sprints left -200u.
        for (int i = 0; i < 20; i++)
        {
            localPos.X += 3f;
            oppPos.X   -= 10f;
            cam.StepDuelCamera(localPos, oppPos, view.PlayAreaPx, center, Simulation.FixedDt, gestureHoldActive: true);
        }

        // Camera stayed locked to local + frozen offset: zero opponent pull, full local tracking.
        Assert.Equal(localPos.X + initialOffset, cam.Position.X, precision: 3);
    }

    [Theory]
    [InlineData(1100, 800, 1f)]
    [InlineData(1920, 1080, 2f)]
    [InlineData(2560, 1080, 1f)]
    public void ScreenToWorld_RoundTripsCleanlyWithoutShakeOrZoomPunch(int logicalW, int logicalH, float dpi)
    {
        int pxW = (int)MathF.Round(logicalW * dpi);
        int pxH = (int)MathF.Round(logicalH * dpi);
        var view   = Camera.ComputeVersusView(pxW, pxH, dpi);
        var center = new Vector2(pxW / 2f, pxH / 2f);

        var cam = new Camera { Position = new Vector2(880f, 420f), Zoom = view.PixelZoom };
        var screenSample = center + new Vector2(137f * dpi, -64f * dpi);
        var unshakenWorld = cam.ScreenToWorld(screenSample, center);

        // Apply heavy directional shake and micro-zoom punch.
        cam.Shake(0.95f, new Vector2(1f, -0.5f));
        cam.ZoomPunch(0.06f);

        Assert.NotEqual(cam.GetTransform(center), cam.GetDrawTransform(center));

        // ScreenToWorld stays identical to pre-shake world coordinates and round-trips cleanly.
        var shakenRead = cam.ScreenToWorld(screenSample, center);
        Assert.Equal(unshakenWorld.X, shakenRead.X, precision: 4);
        Assert.Equal(unshakenWorld.Y, shakenRead.Y, precision: 4);

        var projected  = Vector2.Transform(unshakenWorld, cam.GetTransform(center));
        var roundTrip  = cam.ScreenToWorld(projected, center);
        Assert.Equal(unshakenWorld.X, roundTrip.X, precision: 3);
        Assert.Equal(unshakenWorld.Y, roundTrip.Y, precision: 3);
    }

    [Fact]
    public void ArmDuelFrame_RunsDuelStepViaTrackTarget_AndDisarmsForNonVersusPaths()
    {
        var view   = Camera.ComputeVersusView(1100, 800, 1f);
        var center = new Vector2(550f, 400f);
        var localPos = new Vector2(800f, 420f);
        var oppPos   = new Vector2(1350f, 420f);

        var cam = new Camera { Position = localPos, Zoom = view.PixelZoom };
        cam.ArmDuelFrame(localPos, oppPos, view.PlayAreaPx, gestureHoldActive: false);
        cam.TrackTarget(new Vector2(9999f, 9999f), center, Simulation.FixedDt);

        // Armed TrackTarget ran StepDuelCamera (ignoring the raw target) and populated indicator.
        Assert.True(cam.OffscreenOpponent.HasValue);
        Assert.Equal(+1, cam.OffscreenOpponent!.Value.Direction);
        Assert.InRange(cam.Position.X, localPos.X - 50f, localPos.X + 50f);

        // ClearDuelFrame restores standard single-target TrackTarget behavior and clears indicator.
        cam.ClearDuelFrame();
        Assert.Null(cam.OffscreenOpponent);
        cam.Buffer = float.PositiveInfinity;
        var soloTarget = new Vector2(1234f, 567f);
        cam.TrackTarget(soloTarget, center, Simulation.FixedDt);
        Assert.Equal(soloTarget.X, cam.Position.X, precision: 3);
        Assert.Equal(soloTarget.Y, cam.Position.Y, precision: 3);
    }
}
