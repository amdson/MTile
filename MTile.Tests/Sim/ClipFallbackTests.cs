using System;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// Verifies PathTracker.BuildClipOrFallback for the Climb family (Parkour / Mantle / ArcJump)
// and DropdownState: open geometry keeps the exact preset Hermite clip (zero lattice work),
// while obstructed geometry (low ceilings/overhangs over steps, 1-tile-wide drop shafts)
// falls back directly to LatticePathPlanner.Solve.
public class ClipFallbackTests(ITestOutputHelper output)
{
    private const float Dt      = 1f / 60f;
    private const float Gravity = 600f;
    private const float TS      = Chunk.TileSize; // 11

    private SimFrame[] Run(ChunkMap terrain, Vector2 start, InputScript script, int frames = 120)
    {
        var trace = SimRunner.Run(new SimConfig
        {
            Terrain       = terrain,
            StartPosition = start,
            StartVelocity = Vector2.Zero,
            Script        = script,
            Frames        = frames,
            Dt            = Dt,
            Gravity       = new Vector2(0f, Gravity),
        });
        SimReport.Print(trace, output, fullTable: false);
        return trace;
    }

    // ── Climb family: Parkour / Mantle / ArcJump ─────────────────────────────

    [Fact]
    public void Parkour_OpenStep_ClipFilterPasses_NeverTriggersFallback()
    {
        var terrain = SimTerrain.FromAscii(@"
            ....................
            ....................
            ....................
            ........XXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        float stepX = 8 * TS;
        float floorY = 4 * TS;
        var body  = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), Vector2.Zero);
        var s     = new CorrectorScratch();
        var clip  = ReferenceClipRegistry.Get(ReferenceClipRegistry.Parkour);
        var entry = new Vector2(stepX - 10f, floorY - SimRunner.StandRest);
        var gate  = new Vector2(stepX + 0.5f * PlayerCharacter.Radius + 2f, (floorY - TS) - SimRunner.StandRest + 2f);
        var frame = new ReferenceFrame(clip, entry, gate);

        PathTracker.BuildClipOrFallback(terrain, body.Polygon, s, entry, new Vector2(100f, 0f), clip, frame,
            Vector2.Normalize(new Vector2(1f, -0.15f)), hover: false, 0f, riseCost: 2.5f, recoverCost: 0f,
            out _, out int latticeCount, out bool usedFallback, CorrectorChannels.GripReach);

        Assert.False(usedFallback);
        Assert.Equal(0, latticeCount);
    }

    [Fact]
    public void Parkour_LowCeilingOverStep_TriggersFallbackAndDeliversIntoTunnel()
    {
        // 1-tile step at col 8 (row 4, top y=44), floor at row 5 (top y=55).
        // Low ceiling at row 0..1 (bottom y=22) leaves a 2-high (22 px) tunnel on top of the step.
        // Parkour's authored crest overshoots 28% above RefGate and hits the ceiling; the
        // lattice fallback must route cleanly into the tunnel instead of bonking.
        var terrain = SimTerrain.FromAscii(@"
            ........XXXXXXXXXXXX
            ........XXXXXXXXXXXX
            ....................
            ....................
            ........XXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        float stepX  = 8 * TS;
        float stepY  = 4 * TS;
        float floorY = 5 * TS;

        // Direct clip filter check: Parkour crest collides with the 2-high tunnel roof.
        var body  = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), Vector2.Zero);
        var s     = new CorrectorScratch();
        var clip  = ReferenceClipRegistry.Get(ReferenceClipRegistry.Parkour);
        var entry = new Vector2(stepX - 10f, floorY - SimRunner.StandRest);
        var gate  = new Vector2(stepX + 0.5f * PlayerCharacter.Radius + 2f, stepY - 12f);
        var frame = new ReferenceFrame(clip, entry, gate);
        PathTracker.BuildClipOrFallback(terrain, body.Polygon, s, entry, new Vector2(100f, 0f), clip, frame,
            Vector2.Normalize(new Vector2(1f, -0.15f)), hover: false, 0f, riseCost: 2.5f, recoverCost: 0f,
            out _, out int latticeCount, out bool usedFallback, CorrectorChannels.GripReach);
        Assert.True(usedFallback, "expected 2-high ceiling over step to trigger Parkour lattice fallback");
        Assert.True(latticeCount >= 2);

        // Full end-to-end sim: running right delivers cleanly onto the step inside the 2-high tunnel.
        var trace = Run(terrain, new Vector2(2f * TS, floorY - SimRunner.StandRest),
            InputScript.Always(new PlayerInput { Right = true }), frames: 120);

        var last = trace[^1];
        Assert.True(last.X > stepX + 3f * TS,
            $"expected body deep inside tunnel past stepX={stepX}, got ({last.X:F1}, {last.Y:F1}) state={last.State}");
        Assert.Equal("CrouchedState", last.State);
    }

    [Fact]
    public void ArcJump_CeilingOverTwoBlockStep_TriggersFallbackAndDeliversOntoStep()
    {
        // 2-tile step at col 8 (rows 4–5, top y=44), floor at row 6 (top y=66).
        // Ceiling at row 0 (bottom y=11) leaves a 3-high (33 px) passage above the step.
        // ArcJump's authored 25% crest overshoot penetrates the ceiling; the fallback routes
        // smoothly under the ceiling onto the step.
        var terrain = SimTerrain.FromAscii(@"
            ........XXXXXXXXXXXX
            ....................
            ....................
            ....................
            ........XXXXXXXXXXXX
            ........XXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        float stepX  = 8 * TS;
        float stepY  = 4 * TS;
        float floorY = 6 * TS;

        // Direct clip filter check: ArcJump crest hits the 3-high ceiling.
        var body  = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), Vector2.Zero);
        var s     = new CorrectorScratch();
        var clip  = ReferenceClipRegistry.Get(ReferenceClipRegistry.ArcJump);
        var entry = new Vector2(stepX - 10f, floorY - SimRunner.StandRest);
        var gate  = new Vector2(stepX + 0.5f * PlayerCharacter.Radius + 2f, stepY - SimRunner.StandRest + 2f);
        var frame = new ReferenceFrame(clip, entry, gate);
        PathTracker.BuildClipOrFallback(terrain, body.Polygon, s, entry, new Vector2(100f, 0f), clip, frame,
            Vector2.Normalize(new Vector2(1f, -0.15f)), hover: false, 0f, riseCost: 2.5f, recoverCost: 0f,
            out _, out int latticeCount, out bool usedFallback, CorrectorChannels.GripReach);
        Assert.True(usedFallback, "expected 3-high ceiling over 2-block step to trigger ArcJump lattice fallback");
        Assert.True(latticeCount >= 2);

        // Full end-to-end sim: running right + holding Up arcs onto the 2-block step under the ceiling.
        var trace = Run(terrain, new Vector2(2f * TS, floorY - SimRunner.StandRest),
            InputScript.Always(new PlayerInput { Right = true, Up = true }), frames: 120);

        Assert.True(trace.Any(f => f.State == "ArcJumpState"), "expected ArcJumpState to fire");
        var last = trace[^1];
        Assert.True(last.X > stepX + 3f * TS && last.Y < stepY,
            $"expected body standing on 2-block step under ceiling, got ({last.X:F1}, {last.Y:F1}) state={last.State}");
        Assert.Equal("StandingState", last.State);
    }

    // ── DropdownState: open drop-offs vs narrow 1-tile shafts ────────────────

    [Fact]
    public void Dropdown_OpenDropoff_ClipFilterPasses_NeverTriggersFallback()
    {
        var terrain = SimTerrain.FromAscii(@"
            ....................
            ....................
            ....................
            XXXXXXXXXX..........
            ....................
            ....................
            ....................
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        float edgeX = 10 * TS;
        float topY  = 3 * TS;
        var body  = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), Vector2.Zero);
        var s     = new CorrectorScratch();
        var clip  = ReferenceClipRegistry.Get(ReferenceClipRegistry.Dropdown);
        var entry = new Vector2(edgeX - 3f, topY - SimRunner.StandRest);
        var gate  = new Vector2(edgeX + PlayerCharacter.Radius + 2f, topY + 2f * PlayerCharacter.Radius);
        var frame = new ReferenceFrame(clip, entry, gate);

        PathTracker.BuildClipOrFallback(terrain, body.Polygon, s, entry, Vector2.Zero, clip, frame,
            Vector2.Normalize(new Vector2(0.4f, 1f)), hover: false, 0f, riseCost: 10f, recoverCost: 0f,
            out _, out int latticeCount, out bool usedFallback);

        Assert.False(usedFallback);
        Assert.Equal(0, latticeCount);
    }

    [Fact]
    public void Dropdown_OneTileWideShaft_TriggersFallbackAndDropsCleanlyDownShaft()
    {
        // Platform ends at col 9 (edge x = 110); opposite shaft wall at col 11 (x = 121),
        // leaving a 1-tile-wide vertical chute at col 10 (x ∈ [110, 121], center 115.5).
        // Dropdown's authored gate (x = 110 + 14 = 124) lies inside the opposite wall;
        // BuildClipOrFallback switches to LatticePathPlanner.Solve and threads the chute.
        var terrain = SimTerrain.FromAscii(@"
            ....................
            ....................
            ....................
            ..........OXXXXXXXXX
            XXXXXXXXXXOXXXXXXXXX
            XXXXXXXXXXOXXXXXXXXX
            XXXXXXXXXXOXXXXXXXXX
            XXXXXXXXXXOXXXXXXXXX
            XXXXXXXXXXOXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        float edgeX = 10 * TS;
        float topY  = 4 * TS;
        float shaftCenterX = edgeX + 0.5f * TS;

        // Direct filter check: 1-tile shaft wall triggers fallback centered in the chute.
        var body  = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), Vector2.Zero);
        var s     = new CorrectorScratch();
        var clip  = ReferenceClipRegistry.Get(ReferenceClipRegistry.Dropdown);
        var entry = new Vector2(edgeX - 2f, topY - SimRunner.StandRest);
        var gate  = new Vector2(edgeX + PlayerCharacter.Radius + 2f, topY + 2f * PlayerCharacter.Radius);
        var frame = new ReferenceFrame(clip, entry, gate);
        PathTracker.BuildClipOrFallback(terrain, body.Polygon, s, entry, Vector2.Zero, clip, frame,
            Vector2.Normalize(new Vector2(0.4f, 1f)), hover: false, 0f, riseCost: 10f, recoverCost: 0f,
            out _, out int latticeCount, out bool usedFallback);
        Assert.True(usedFallback, "expected opposite shaft wall to trigger Dropdown lattice fallback");
        Assert.True(latticeCount >= 2);
        Assert.InRange(s.LatticePath[latticeCount - 1].Pos.X, shaftCenterX - 1f, shaftCenterX + 1f);

        // Full end-to-end sim: holding Down overhanging the edge drops cleanly to the shaft bottom.
        var trace = Run(terrain, new Vector2(edgeX - 2f, topY - SimRunner.StandRest),
            InputScript.Always(new PlayerInput { Down = true }), frames: 90);

        Assert.True(trace.Any(f => f.State == "DropdownState"), "expected DropdownState to fire");
        var last = trace[^1];
        Assert.InRange(last.X, edgeX + 3f, edgeX + TS - 3f);
        Assert.True(last.Y > topY + 2f * TS,
            $"expected body to drop deep down the 1-tile shaft below y={topY}, got ({last.X:F1}, {last.Y:F1}) state={last.State}");
    }

    [Fact]
    public void Dropdown_OneTileWideShaftLeft_DropsCleanlyDownShaft()
    {
        // Symmetric left-facing 1-tile-wide shaft: platform on right cols 10..19 (left edge x=110),
        // opposite wall on left cols 0..8 (right edge x=99), chute at col 9 (x ∈ [99, 110]).
        var terrain = SimTerrain.FromAscii(@"
            ....................
            ....................
            ....................
            XXXXXXXXXO..........
            XXXXXXXXXOXXXXXXXXXX
            XXXXXXXXXOXXXXXXXXXX
            XXXXXXXXXOXXXXXXXXXX
            XXXXXXXXXOXXXXXXXXXX
            XXXXXXXXXOXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        float edgeX = 10 * TS;
        float topY  = 4 * TS;

        var trace = Run(terrain, new Vector2(edgeX + 2f, topY - SimRunner.StandRest),
            InputScript.Always(new PlayerInput { Down = true }), frames: 90);

        Assert.True(trace.Any(f => f.State == "DropdownState"), "expected DropdownState to fire");
        var last = trace[^1];
        Assert.InRange(last.X, edgeX - TS + 3f, edgeX - 3f);
        Assert.True(last.Y > topY + 2f * TS,
            $"expected body to drop deep down left 1-tile shaft below y={topY}, got ({last.X:F1}, {last.Y:F1}) state={last.State}");
    }
}
