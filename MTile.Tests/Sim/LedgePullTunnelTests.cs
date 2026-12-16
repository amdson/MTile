using System;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// Ledge-pull into tight tunnels (2-high flush, overhanging, recessed, alcove, 3-high,
// left-facing, and FromAbove rising entry) plus guards for 1-high slits and narrow chimneys.
public class LedgePullTunnelTests(ITestOutputHelper output)
{
    private const float Dt      = 1f / 60f;
    private const float Gravity = 600f;
    private const float TS      = Chunk.TileSize; // 11

    // Wall on the right at column 9 (WallLeft = 9 * 11 = 99), lip at row 4 (CornerTopY = 44),
    // ground at row 7 (GroundTop = 77 -> 3-tile-tall wall, head line matches lip).
    private const float WallLeft   = 9 * TS;
    private const float CornerTopY = 4 * TS;
    private const float GroundTop  = 7 * TS;
    private const float HalfW      = 10.392f;

    // 2-high flush tunnel on the right: rows 2 & 3 open (22 px), ceiling at row 1 (bottom = 22).
    private static ChunkMap FlushTwoHighRight() => SimTerrain.FromAscii(@"
        .........XXXXXXXX
        .........XXXXXXXX
        .................
        .................
        .........XXXXXXXX
        .........X.......
        .........X.......
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // 2-high overhanging tunnel: ceiling sticks 3 tiles out over the shaft.
    private static ChunkMap OverhangTwoHighRight() => SimTerrain.FromAscii(@"
        ......XXXXXXXXXXX
        ......XXXXXXXXXXX
        .................
        .................
        .........XXXXXXXX
        .........X.......
        .........X.......
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // 2-high recessed tunnel: ceiling starts 1 tile inside the lip (col 10).
    private static ChunkMap RecessedTwoHighRight() => SimTerrain.FromAscii(@"
        ..........XXXXXXX
        ..........XXXXXXX
        .................
        .................
        .........XXXXXXXX
        .........X.......
        .........X.......
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // 2-high 1-tile-deep alcove (back wall at col 10).
    private static ChunkMap TwoHighAlcoveRight() => SimTerrain.FromAscii(@"
        .........XXXXXXXX
        .........XXXXXXXX
        ..........XXXXXXX
        ..........XXXXXXX
        .........XXXXXXXX
        .........X.......
        .........X.......
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // 3-high flush tunnel on the right: rows 1, 2, 3 open (33 px), ceiling at row 0 (bottom = 11).
    private static ChunkMap FlushThreeHighRight() => SimTerrain.FromAscii(@"
        .........XXXXXXXX
        .................
        .................
        .................
        .........XXXXXXXX
        .........X.......
        .........X.......
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // 3-high overhanging tunnel on the right.
    private static ChunkMap OverhangThreeHighRight() => SimTerrain.FromAscii(@"
        ......XXXXXXXXXXX
        .................
        .................
        .................
        .........XXXXXXXX
        .........X.......
        .........X.......
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // 1-high slit on the right: only row 3 open (11 px < 19.2 px hull height) — impassable.
    private static ChunkMap OneHighSlitRight() => SimTerrain.FromAscii(@"
        .........XXXXXXXX
        .........XXXXXXXX
        .........XXXXXXXX
        .................
        .........XXXXXXXX
        .........X.......
        .........X.......
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // 2-high flush tunnel on the LEFT: lip at col 7 right edge (WallRight = 8 * 11 = 88).
    private const float WallRight = 8 * TS;
    private static ChunkMap FlushTwoHighLeft() => SimTerrain.FromAscii(@"
        XXXXXXXX.........
        XXXXXXXX.........
        .................
        .................
        XXXXXXXX.........
        .......X.........
        .......X.........
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // Narrow 2-tile-wide chimney with an OPEN top above the right ledge: opposite wall at col 6
    // (22 px left of col 9). Opposite wall must NOT be mistaken for a ceiling.
    private static ChunkMap NarrowChimneyOpenTop() => SimTerrain.FromAscii(@"
        ......X..........
        ......X..........
        ......X..........
        ......X..........
        ......X..XXXXXXXX
        ......X..X.......
        ......X..X.......
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // Tall shaft below a 2-high flush tunnel for rising FromAbove entry.
    private static ChunkMap TallShaftTwoHighRight() => SimTerrain.FromAscii(@"
        .........XXXXXXXX
        .........XXXXXXXX
        .................
        .................
        .........XXXXXXXX
        .........X.......
        .........X.......
        .........X.......
        .........X.......
        XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private SimFrame[] RunRight(ChunkMap terrain, InputScript script, int frames = 180)
        => Run(terrain, new Vector2(WallLeft - HalfW, GroundTop - SimRunner.StandRest), Vector2.Zero, script, frames);

    private SimFrame[] Run(ChunkMap terrain, Vector2 start, Vector2 vel, InputScript script, int frames = 180)
    {
        var trace = SimRunner.Run(new SimConfig
        {
            Terrain       = terrain,
            StartPosition = start,
            StartVelocity = vel,
            Script        = script,
            Frames        = frames,
            Dt            = Dt,
            Gravity       = new Vector2(0f, Gravity),
        });
        SimReport.Print(trace, output, fullTable: false);
        return trace;
    }

    private static int FirstFrame(SimFrame[] trace, string state, int from = 0)
    {
        for (int i = from; i < trace.Length; i++)
            if (trace[i].State == state) return i;
        return -1;
    }

    private static int LastFrame(SimFrame[] trace, string state)
    {
        for (int i = trace.Length - 1; i >= 0; i--)
            if (trace[i].State == state) return i;
        return -1;
    }

    private static InputScript HoldUpFromGround() => new InputScript()
        .For(30, new PlayerInput { })
        .Forever(new PlayerInput { Up = true });

    private static InputScript TapGrabThenPull(bool right = false, bool left = false) => new InputScript()
        .For(30, new PlayerInput { })
        .For(3,  new PlayerInput { Up = true })
        .For(10, new PlayerInput { })
        .Forever(new PlayerInput { Up = true, Right = right, Left = left });

    private static void AssertInsideTwoHighTunnelRight(SimFrame last, float minX = WallLeft + 5f)
    {
        Assert.True(last.X >= minX,
            $"expected X >= {minX:F1} inside tunnel, got ({last.X:F1}, {last.Y:F1}) state={last.State}");
        // Inside 2-high tunnel: ceiling bottom = CornerTopY - 22, floor top = CornerTopY.
        Assert.InRange(last.Y, CornerTopY - 22f + PlayerCharacter.Radius - 1f, CornerTopY - MovementLadder.HullBottom + 1f);
        Assert.Equal("CrouchedState", last.State);
    }

    [Fact]
    public void FlushTwoHighTunnel_HoldUpFromHang_PullsInsideAndCrouches()
    {
        var trace = RunRight(FlushTwoHighRight(), HoldUpFromGround(), frames: 180);

        int grab = FirstFrame(trace, "LedgeGrabState");
        int pull = FirstFrame(trace, "LedgePullState");
        Assert.True(grab > 0, "never grabbed");
        Assert.True(pull > grab, "never entered pull");
        AssertInsideTwoHighTunnelRight(trace[^1]);
    }

    [Fact]
    public void FlushTwoHighTunnel_HoldUpAndInward_ContinuesCrawlingDeepIntoTunnel()
    {
        // Stop at frame 120 so the player is deep inside the 8-tile tunnel (hasn't exited its far end).
        var trace = RunRight(FlushTwoHighRight(), TapGrabThenPull(right: true), frames: 120);

        int pullStart = FirstFrame(trace, "LedgePullState");
        int pullEnd   = LastFrame(trace, "LedgePullState");
        Assert.True(pullStart > 0, "never pulled");
        float pullDuration = (pullEnd - pullStart + 1) * Dt;
        Assert.True(pullDuration < MovementConfig.Current.MaxLipManeuverTime - 0.02f,
            $"pull timed out ({pullDuration:F3}s >= {MovementConfig.Current.MaxLipManeuverTime:F2}s)");
        // Should have crawled well past the mouth (at least 3 tiles inside).
        AssertInsideTwoHighTunnelRight(trace[^1], minX: WallLeft + 3f * TS);
    }

    [Fact]
    public void OverhangTwoHighTunnel_HoldUpFromHang_PullsInsideAndCrouches()
    {
        var trace = RunRight(OverhangTwoHighRight(), HoldUpFromGround(), frames: 180);

        int pullStart = FirstFrame(trace, "LedgePullState");
        int pullEnd   = LastFrame(trace, "LedgePullState");
        Assert.True(pullStart > 0, "never pulled");
        float pullDuration = (pullEnd - pullStart + 1) * Dt;
        Assert.True(pullDuration < MovementConfig.Current.MaxLipManeuverTime - 0.02f,
            $"pull timed out ({pullDuration:F3}s)");
        AssertInsideTwoHighTunnelRight(trace[^1]);
    }

    [Fact]
    public void RecessedTwoHighTunnel_HoldUpFromHang_PullsInsideAndCrouches()
    {
        var trace = RunRight(RecessedTwoHighRight(), HoldUpFromGround(), frames: 180);

        Assert.True(FirstFrame(trace, "LedgePullState") > 0, "never pulled");
        var last = trace[^1];
        Assert.True(last.X >= WallLeft + 5f, $"ended at ({last.X:F1}, {last.Y:F1}) state={last.State}");
        Assert.InRange(last.Y, CornerTopY - 22f + PlayerCharacter.Radius - 1f, CornerTopY - MovementLadder.HullBottom + 1f);
        Assert.Contains(last.State, new[] { "CrouchedState", "StandingState" });
    }

    [Fact]
    public void TwoHighOneTileAlcove_PullsCleanlyInside()
    {
        var trace = RunRight(TwoHighAlcoveRight(), HoldUpFromGround(), frames: 180);

        int pullStart = FirstFrame(trace, "LedgePullState");
        int pullEnd   = LastFrame(trace, "LedgePullState");
        Assert.True(pullStart > 0, "never pulled");
        float pullDuration = (pullEnd - pullStart + 1) * Dt;
        Assert.True(pullDuration < MovementConfig.Current.MaxLipManeuverTime - 0.02f,
            $"pull timed out ({pullDuration:F3}s)");
        AssertInsideTwoHighTunnelRight(trace[^1], minX: WallLeft + 4.5f);
    }

    [Fact]
    public void LeftFacingTwoHighTunnel_HoldUpAndLeft_PullsInsideAndCrawls()
    {
        var start = new Vector2(WallRight + HalfW, GroundTop - SimRunner.StandRest);
        // Face left first during settle so FacesLip(abilities, -1) holds.
        var script = new InputScript()
            .For(5,  new PlayerInput { Left = true })
            .For(25, new PlayerInput { })
            .For(3,  new PlayerInput { Up = true })
            .For(10, new PlayerInput { })
            .Forever(new PlayerInput { Up = true, Left = true });

        // Stop at frame 120 so the player is deep inside the 8-tile left tunnel (hasn't walked off x=0).
        var trace = Run(FlushTwoHighLeft(), start, Vector2.Zero, script, frames: 120);

        int pullStart = FirstFrame(trace, "LedgePullState");
        int pullEnd   = LastFrame(trace, "LedgePullState");
        Assert.True(pullStart > 0, "never pulled");
        float pullDuration = (pullEnd - pullStart + 1) * Dt;
        Assert.True(pullDuration < MovementConfig.Current.MaxLipManeuverTime - 0.02f,
            $"pull timed out ({pullDuration:F3}s)");
        var last = trace[^1];
        Assert.True(last.X <= WallRight - 3f * TS,
            $"expected X <= {WallRight - 3f * TS:F1} inside left tunnel, got ({last.X:F1}, {last.Y:F1}) state={last.State}");
        Assert.Equal("CrouchedState", last.State);
    }

    [Fact]
    public void FlushThreeHighTunnel_HoldUpFromHang_PullsInsideAndStands()
    {
        var trace = RunRight(FlushThreeHighRight(), HoldUpFromGround(), frames: 180);

        int pullStart = FirstFrame(trace, "LedgePullState");
        int pullEnd   = LastFrame(trace, "LedgePullState");
        Assert.True(pullStart > 0, "never pulled");
        float pullDuration = (pullEnd - pullStart + 1) * Dt;
        Assert.True(pullDuration < MovementConfig.Current.MaxLipManeuverTime - 0.02f,
            $"pull timed out ({pullDuration:F3}s)");
        var last = trace[^1];
        Assert.True(last.X >= WallLeft + 5f, $"ended at ({last.X:F1}, {last.Y:F1})");
        Assert.Equal("StandingState", last.State);
    }

    [Fact]
    public void OverhangThreeHighTunnel_HoldUpFromHang_PullsInsideAndStands()
    {
        var trace = RunRight(OverhangThreeHighRight(), HoldUpFromGround(), frames: 180);

        int pullStart = FirstFrame(trace, "LedgePullState");
        int pullEnd   = LastFrame(trace, "LedgePullState");
        Assert.True(pullStart > 0, "never pulled");
        float pullDuration = (pullEnd - pullStart + 1) * Dt;
        Assert.True(pullDuration < MovementConfig.Current.MaxLipManeuverTime - 0.02f,
            $"pull timed out ({pullDuration:F3}s)");
        var last = trace[^1];
        Assert.True(last.X >= WallLeft + 5f, $"ended at ({last.X:F1}, {last.Y:F1})");
        Assert.Equal("StandingState", last.State);
    }

    [Fact]
    public void TwoHighTunnel_RisingFromAbove_PullsDirectlyIntoTunnel()
    {
        // Launch upward beside the 2-high tunnel mouth and press Up+Right as we pass the lip.
        var start = new Vector2(WallLeft - HalfW, CornerTopY + 2f * PlayerCharacter.Radius);
        var script = new InputScript()
            .For(5, new PlayerInput { })
            .Forever(new PlayerInput { Up = true, Right = true });

        var trace = Run(TallShaftTwoHighRight(), start, new Vector2(0f, -260f), script, frames: 90);

        Assert.True(FirstFrame(trace, "LedgePullState") > 0, "never entered pull from above");
        AssertInsideTwoHighTunnelRight(trace[^1], minX: WallLeft + 2f * TS);
    }

    [Fact]
    public void OneHighSlit_RefusesToPull_StaysHanging()
    {
        var trace = RunRight(OneHighSlitRight(), HoldUpFromGround(), frames: 120);

        Assert.True(FirstFrame(trace, "LedgeGrabState") > 0, "should still grab the lip");
        Assert.Equal(-1, FirstFrame(trace, "LedgePullState"));
        Assert.Equal("LedgeGrabState", trace[^1].State);
    }

    [Fact]
    public void NarrowTwoTileChimney_OpenTop_StillUsesFullStandingPull()
    {
        var trace = RunRight(NarrowChimneyOpenTop(), HoldUpFromGround(), frames: 180);

        Assert.True(FirstFrame(trace, "LedgePullState") > 0, "never pulled");
        var last = trace[^1];
        Assert.Equal("StandingState", last.State);
        Assert.True(last.X > WallLeft && last.Y < CornerTopY - 18f,
            $"ended at ({last.X:F1}, {last.Y:F1}), expected standing on open top");
    }

    [Theory]
    [InlineData(18f, -240f)]
    [InlineData(12f, -300f)]
    [InlineData(12f, -350f)]
    public void RisingGrabIntoFlushTwoHighTunnel_HoldUp_PullsIntoTunnel(float belowLip, float vy)
    {
        // Jump up beside a flush 2-high tunnel mouth with Up already held (hold-to-climb).
        // Even with high upward entry momentum, the body must not overshoot above the tunnel
        // mouth into the solid wall above it.
        var start = new Vector2(WallLeft - HalfW, CornerTopY + belowLip);
        var script = InputScript.Always(new PlayerInput { Up = true });

        var trace = Run(TallShaftTwoHighRight(), start, new Vector2(0f, vy), script, frames: 150);

        Assert.True(FirstFrame(trace, "LedgePullState") >= 0, "never entered pull");
        AssertInsideTwoHighTunnelRight(trace[^1]);
    }

    [Fact]
    public void FallingPastFlushTwoHighTunnel_WallSlideAndHoldUp_PullsIntoTunnel()
    {
        // Approach from above on the shaft side, falling into a wall-slide beside the lip,
        // then press and hold Up + Right to grab and pull into the 2-high tunnel.
        var start = new Vector2(WallLeft - HalfW, CornerTopY - 5f);
        var script = new InputScript()
            .For(8,  new PlayerInput { Right = true })              // drop alongside the lip
            .Forever(new PlayerInput { Up = true, Right = true });  // grab + pull in

        var trace = Run(TallShaftTwoHighRight(), start, new Vector2(0f, 40f), script, frames: 90);

        Assert.True(FirstFrame(trace, "LedgePullState") > 0, "never entered pull");
        AssertInsideTwoHighTunnelRight(trace[^1], minX: WallLeft + 2f * TS);
    }

    // ── Irregular C-space obstacles (beyond flat ceilings) ────────────────────

    [Fact]
    public void OneTileThickTunnelRoof_OpenSkyAbove_PullsIntoTunnelNotOverRoof()
    {
        // Only 1 tile of ceiling (row 1) separates the 2-high tunnel from open sky above.
        // The lattice fallback must thread into the tunnel within GripReach instead of
        // trying to climb over the roof.
        var terrain = SimTerrain.FromAscii(@"
            .................
            .........XXXXXXXX
            .................
            .................
            .........XXXXXXXX
            .........X.......
            .........X.......
            XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        var trace = RunRight(terrain, HoldUpFromGround(), frames: 180);

        Assert.True(FirstFrame(trace, "LedgePullState") > 0, "never pulled");
        AssertInsideTwoHighTunnelRight(trace[^1]);
    }

    [Fact]
    public void OverhangingAwningOverShaft_OpenSkyOnTop_DucksUnderAndStands()
    {
        // Floating awning over the hang column (cols 7–8, row 1 = 22 px above lip)
        // with completely open sky past the lip (col 9+). The clip intersects the awning;
        // the C-space lattice fallback threads under it and delivers onto the open ledge.
        var terrain = SimTerrain.FromAscii(@"
            .................
            .......XX........
            .................
            .................
            .........XXXXXXXX
            .........X.......
            .........X.......
            XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        var trace = RunRight(terrain, HoldUpFromGround(), frames: 180);

        Assert.True(FirstFrame(trace, "LedgePullState") > 0, "never pulled");
        var last = trace[^1];
        Assert.Equal("StandingState", last.State);
        Assert.True(last.X >= WallLeft + 5f && last.Y < CornerTopY - 18f,
            $"expected standing on open ledge past awning, got ({last.X:F1}, {last.Y:F1}) state={last.State}");
    }

    [Fact]
    public void SteppedCeiling_ThreeHighMouthToTwoHighTunnel_PullsInAndCrawls()
    {
        // Mouth (col 9) has 3-high clearance (row 0 ceiling), stepping down to a 2-high
        // tunnel at col 10 (row 1 ceiling). Holding Up+Right pulls in and crawls deep.
        var terrain = SimTerrain.FromAscii(@"
            .........XXXXXXXX
            ..........XXXXXXX
            .................
            .................
            .........XXXXXXXX
            .........X.......
            .........X.......
            XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        var trace = RunRight(terrain, TapGrabThenPull(right: true), frames: 120);

        int pullStart = FirstFrame(trace, "LedgePullState");
        int pullEnd   = LastFrame(trace, "LedgePullState");
        Assert.True(pullStart > 0, "never pulled");
        float pullDuration = (pullEnd - pullStart + 1) * Dt;
        Assert.True(pullDuration < MovementConfig.Current.MaxLipManeuverTime - 0.02f,
            $"pull timed out ({pullDuration:F3}s)");
        AssertInsideTwoHighTunnelRight(trace[^1], minX: WallLeft + 3f * TS);
    }

    [Fact]
    public void OpenLedge_ClipFilterPasses_NeverTriggersLatticeFallback()
    {
        // On a completely open ledge, PathTracker.BuildClipOrFallback must keep the exact
        // preset Hermite clip without falling back to the lattice planner.
        var terrain = SimTerrain.FromAscii(@"
            .................
            .................
            .................
            .................
            .........XXXXXXXX
            .........X.......
            .........X.......
            XXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        var body   = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), Vector2.Zero);
        var s      = new CorrectorScratch();
        var clip   = ReferenceClipRegistry.Get(ReferenceClipRegistry.LedgePull);
        var corner = new Vector2(WallLeft, CornerTopY);
        var entry  = new Vector2(corner.X - PlayerCharacter.Radius, corner.Y + PlayerCharacter.Radius);
        var gate   = new Vector2(corner.X + PlayerCharacter.Radius + 2f, corner.Y - (2f * PlayerCharacter.Radius + 4f));
        var frame  = new ReferenceFrame(clip, entry, gate);

        PathTracker.BuildClipOrFallback(terrain, body.Polygon, s, entry, Vector2.Zero, clip, frame,
            Vector2.Normalize(new Vector2(1f, -0.15f)), hover: false, 0f, 2.5f, 0f,
            out _, out int latticeCount, out bool usedFallback, CorrectorChannels.GripReach);

        Assert.False(usedFallback);
        Assert.Equal(0, latticeCount);
    }
}
