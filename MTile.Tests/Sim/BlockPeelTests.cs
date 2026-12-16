using System;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// BlockGrabAction peel mode (BlockPeelEnabled) — the Shift+LMB terrain grab rework.
// Paint and pull are one phase: a gaussian kernel under the held cursor deposits
// tether onto solid cells (they join the grab group), and the player→group spring —
// superlinear in cursor distance from the group COM — pulls against the group's
// aggregate block→world glue. These pin the design's five load-bearing behaviors:
// a free-hanging block pops in one sweep; anchored stone resists a gentle pull and a
// lapsed attempt takes nothing; overpulling snaps the spring and cancels; the group
// caps at PeelMemberBuffer.Capacity; sand peels off stone where stone holds; and the
// legacy one-frame drag-rip survives behind the flag.
public class BlockPeelTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;

    // Floating solid at cell (4,0), floor at rows 3-4. The block hangs free (zero
    // outward edges → core-only glue), the floor is the player's footing.
    private static ChunkMap FloatingBlock() => SimTerrain.FromAscii(@"
        OOOOXOOOOOOO
        OOOOOOOOOOOO
        OOOOOOOOOOOO
        XXXXXXXXXXXX
        XXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // Deep flat ground: surface row gty=3, two solid rows beneath.
    private static ChunkMap DeepGround() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static SimConfigMulti Build(InputScript script, ChunkMap terrain, Vector2 start, int frames) => new SimConfigMulti
    {
        Terrain = terrain,
        Frames  = frames,
        Dt      = Dt,
        Gravity = new Vector2(0f, 600f),
        Players = new[] { new SimPlayer { StartPosition = start, Script = script } },
    };

    private static int SolidCount(ChunkMap c, int gtx0, int gtx1, int gty0, int gty1)
    {
        int n = 0;
        for (int gtx = gtx0; gtx <= gtx1; gtx++)
        for (int gty = gty0; gty <= gty1; gty++)
            if (c.GetCellState(gtx, gty) == TileState.Solid) n++;
        return n;
    }

    private static void SetType(ChunkMap map, int gtx, int gty, TileType type)
    {
        int cx = gtx >= 0 ? gtx / Chunk.Size : (gtx - Chunk.Size + 1) / Chunk.Size;
        int cy = gty >= 0 ? gty / Chunk.Size : (gty - Chunk.Size + 1) / Chunk.Size;
        Assert.True(map.TryGet(new Point(cx, cy), out var chunk), $"no chunk under ({gtx},{gty})");
        chunk.Tiles[gtx - cx * Chunk.Size, gty - cy * Chunk.Size].Type = type;
    }

    // Per-frame cursor interpolation — the "sweep" half of paint-and-pull.
    private static InputScript Sweep(InputScript s, Vector2 from, Vector2 to, int frames)
    {
        for (int i = 0; i < frames; i++)
            s.For(1, new PlayerInput { Shift = true, LeftClick = true,
                                       MouseWorldPosition = Vector2.Lerp(from, to, (i + 1f) / frames) });
        return s;
    }

    private static void WithPeel(bool enabled, Action run)
    {
        var cfg  = MovementConfig.Current;
        bool prev = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = enabled;
        cfg.GrabAutoThrowOnBreakout = false;
        try { run(); } finally { cfg.BlockPeelEnabled = prev; cfg.GrabAutoThrowOnBreakout = prevAuto; }
    }

    // A free-hanging block has core-only glue, so one sweep — paint it, pull away,
    // release — grabs and throws it.
    [Fact]
    public void FreeHangingBlock_OneSweep_GrabsAndThrows()
    {
        WithPeel(true, () =>
        {
            var terrain = FloatingBlock();
            float ts = Chunk.TileSize;
            var onBlock = new Vector2(4f * ts + ts * 0.5f, 0f * ts + ts * 0.5f);   // cell (4,0) center
            var pullTo  = new Vector2(onBlock.X + 3f * ts, onBlock.Y);   // 3 tiles out: beats core glue, far under the snap cap
            float floorTop = 3f * ts;   // floor at rows 3-4

            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onBlock })
                .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onBlock })
                .For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = pullTo })
                .Forever(new PlayerInput { MouseWorldPosition = pullTo });

            bool sawOrb = false, sawThrow = false;
            int floorAtRelease = -1;
            SimRunner.RunMulti(Build(script, terrain, new Vector2(onBlock.X, floorTop - ts * 0.5f), frames: 60),
                onFrame: (f, ps) =>
                {
                    if (ps[0].CurrentActionVars.OrbHeld) sawOrb = true;
                    // Release is frame 35; the thrown orb lands and erupts its budget
                    // onto the floor a few frames later, so "floor untouched by the
                    // GRAB" is measured here, not at the end.
                    if (f == 35) floorAtRelease = SolidCount(terrain, 0, 11, 3, 4);
                },
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es) if (e is LobbedAreaProjectile) sawThrow = true;
                });

            Assert.True(sawOrb, "The pulled block should break out into a carried orb.");
            Assert.True(sawThrow, "Releasing with the orb in hand should throw a LobbedAreaProjectile.");
            Assert.Equal(TileState.Empty, terrain.GetCellState(4, 0));
            Assert.Equal(24, floorAtRelease);
        });
    }

    // Held, the cursor pulls only from open air. With material weak enough to break
    // under a short stretch, sweeping the cursor THROUGH the earth used to pop the first
    // painted cells while the player was still reaching for the ones further in. Now
    // nothing breaks until the cursor comes up into the air, and then the whole painted
    // group comes out together.
    [Fact]
    public void WeakEarth_SweptThroughUnderground_BreaksOnlyOnceTheCursorIsInAir()
    {
        WithPeel(true, () =>
        {
            var cfg = MovementConfig.Current;
            float prevDirt = cfg.PeelWeightDirt, prevStone = cfg.PeelWeightStone, prevSand = cfg.PeelWeightSand;
            cfg.PeelWeightDirt = cfg.PeelWeightStone = cfg.PeelWeightSand = 0.02f;
            try
            {
                var terrain = DeepGround();
                float ts = Chunk.TileSize;
                var from  = new Vector2(7.5f * ts, 4.5f * ts);    // inside the earth, row 4
                var to    = new Vector2(13.5f * ts, 4.5f * ts);
                var inAir = new Vector2(10.5f * ts, 0.5f * ts);   // up over open air
                int before = SolidCount(terrain, 0, 23, 3, 5);

                var script = new InputScript()
                    .For(10, new PlayerInput { MouseWorldPosition = from })
                    .For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = from });
                Sweep(script, from, to, 20);
                Sweep(script, to, inAir, 6);
                script.For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = inAir })
                      .Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = inAir });

                int afterSweep = -1, orbFrame = -1;
                SimRunner.RunMulti(Build(script, terrain, new Vector2(10.5f * ts, 3f * ts - ts * 0.5f), frames: 60),
                    onFrame: (f, ps) =>
                    {
                        if (f == 40) afterSweep = SolidCount(terrain, 0, 23, 3, 5);
                        if (orbFrame < 0 && ps[0].CurrentActionVars.OrbHeld) orbFrame = f;
                    });
                output.WriteLine($"solid before {before}, after the underground sweep {afterSweep}, orb at f{orbFrame}, end {SolidCount(terrain, 0, 23, 3, 5)}");

                Assert.Equal(before, afterSweep);
                Assert.True(orbFrame > 40, $"the group should break out once the cursor is in the air (orb at f{orbFrame})");
                Assert.True(before - SolidCount(terrain, 0, 23, 3, 5) >= 3, "the swept group should come out together");
            }
            finally
            {
                cfg.PeelWeightDirt = prevDirt; cfg.PeelWeightStone = prevStone; cfg.PeelWeightSand = prevSand;
            }
        });
    }

    // Anchored stone: a gentle pull (force below the group's aggregate glue) holds,
    // and releasing mid-peel takes nothing — no half-broken terrain, no orb.
    [Fact]
    public void AnchoredStone_GentlePull_TakesNothing()
    {
        WithPeel(true, () =>
        {
            var terrain = DeepGround();
            int before  = SolidCount(terrain, 0, 23, 3, 5);
            var onSurf  = new Vector2(120f, 52f);   // in cell (7,3)
            var pullTo  = new Vector2(120f, 20f);   // ~2.3 tiles: real pull, well under stone's glue

            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onSurf })
                .For(20, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onSurf })
                .For(30, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = pullTo })
                .Forever(new PlayerInput { MouseWorldPosition = pullTo });

            bool sawGrab = false, sawOrb = false;
            int maxPeel = 0;
            SimRunner.RunMulti(Build(script, terrain, new Vector2(120f, 40f), frames: 80),
                onFrame: (f, ps) =>
                {
                    if (ps[0].CurrentActionName == "BlockGrabAction") sawGrab = true;
                    if (ps[0].CurrentActionVars.OrbHeld) sawOrb = true;
                    maxPeel = Math.Max(maxPeel, ps[0].CurrentActionVars.PeelCount);
                });

            output.WriteLine($"max group size = {maxPeel}");
            Assert.True(sawGrab, "Shift+LMB on terrain should enter BlockGrabAction.");
            Assert.True(maxPeel > 0, "Painting the surface should tether at least one cell.");
            Assert.False(sawOrb, "A pull weaker than stone's glue must not break anything out.");
            Assert.Equal(before, SolidCount(terrain, 0, 23, 3, 5));
        });
    }

    // Pulling past PeelSpringMax snaps the player→group spring: the attempt dies
    // whole — state ends despite the still-held button, terrain intact, no orb.
    [Fact]
    public void Overpull_SnapsSpring_CancelsAttempt()
    {
        WithPeel(true, () =>
        {
            var terrain = DeepGround();
            int before  = SolidCount(terrain, 0, 23, 3, 5);
            var onSurf  = new Vector2(120f, 52f);
            var jerkTo  = new Vector2(320f, 52f);   // 12.5 tiles from the group — way past the cap

            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onSurf })
                .For(20, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onSurf })
                .Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = jerkTo });

            bool sawGrab = false, sawOrb = false;
            string lastAction = "";
            SimRunner.RunMulti(Build(script, terrain, new Vector2(120f, 40f), frames: 80),
                onFrame: (f, ps) =>
                {
                    if (ps[0].CurrentActionName == "BlockGrabAction") sawGrab = true;
                    if (ps[0].CurrentActionVars.OrbHeld) sawOrb = true;
                    if (f == 79) lastAction = ps[0].CurrentActionName;
                });

            output.WriteLine($"action at final frame = {lastAction}");
            Assert.True(sawGrab, "The grab should have started before the snap.");
            Assert.False(sawOrb, "A snapped spring must not hand over an orb.");
            Assert.NotEqual("BlockGrabAction", lastAction);   // snap ended the state mid-hold
            Assert.Equal(before, SolidCount(terrain, 0, 23, 3, 5));
        });
    }

    // Sweeping the kernel across a wide patch admits blocks only up to the fixed
    // group capacity — the 26th cell never joins, no matter how much gets painted.
    [Fact]
    public void Painting_CapsGroupAtCapacity()
    {
        WithPeel(true, () =>
        {
            var terrain = DeepGround();
            int before  = SolidCount(terrain, 0, 23, 3, 5);
            var press   = new Vector2(192f, 56f);

            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = press })
                .For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = press });
            Sweep(script, press, new Vector2(112f, 56f), 20);
            Sweep(script, new Vector2(112f, 56f), new Vector2(272f, 56f), 40);
            Sweep(script, new Vector2(272f, 76f), new Vector2(112f, 76f), 40);
            script.Forever(new PlayerInput { MouseWorldPosition = press });   // release

            int maxPeel = 0;
            SimRunner.RunMulti(Build(script, terrain, new Vector2(192f, 40f), frames: 140),
                onFrame: (f, ps) => maxPeel = Math.Max(maxPeel, ps[0].CurrentActionVars.PeelCount));

            output.WriteLine($"max group size = {maxPeel}");
            Assert.Equal(PeelMemberBuffer.Capacity, maxPeel);
            Assert.Equal(before, SolidCount(terrain, 0, 23, 3, 5));   // painted, never broke out
        });
    }

    // Material weights + cross-material edges: the same gentle pull that stone shrugs
    // off (AnchoredStone_GentlePull_TakesNothing) rips a sand patch off its stone bed.
    [Fact]
    public void SandOnStone_SameGentlePull_PeelsFree()
    {
        WithPeel(true, () =>
        {
            var terrain = DeepGround();
            for (int gtx = 6; gtx <= 8; gtx++) SetType(terrain, gtx, 3, TileType.Sand);
            float ts = Chunk.TileSize;
            var onSurf = new Vector2(7f * ts + ts * 0.5f, 3f * ts + ts * 0.25f);   // inside the sand patch (col 7, row 3)
            var pullTo = new Vector2(onSurf.X, onSurf.Y - 2f * ts);   // ~2 tiles: real pull, well under stone's glue

            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onSurf })
                .For(20, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onSurf })
                .For(30, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = pullTo })
                .Forever(new PlayerInput { MouseWorldPosition = pullTo });

            // Capture the patch's state the instant BreakOutGroup clears it (the frame
            // OrbHeld first goes true). A few frames later the thrown orb — released
            // when the script drops Shift/LeftClick — falls straight back down (pullTo
            // shares onSurf's X) and its landing erupts mass back into this same
            // column, so checking terrain at the end of the run conflates "did the
            // pull free the patch" with unrelated regrowth from the orb landing on it.
            bool sawOrb = false;
            TileState[] atBreak = null;
            SimRunner.RunMulti(Build(script, terrain, new Vector2(120f, 3f * ts - ts * 0.5f), frames: 80),
                onFrame: (f, ps) =>
                {
                    if (ps[0].CurrentActionVars.OrbHeld && !sawOrb)
                    {
                        sawOrb = true;
                        atBreak = new[] { terrain.GetCellState(6, 3), terrain.GetCellState(7, 3), terrain.GetCellState(8, 3) };
                    }
                });

            Assert.True(sawOrb, "Sand's weak glue should lose to the same pull stone resisted.");
            for (int i = 0; i < 3; i++)
                Assert.Equal(TileState.Empty, atBreak[i]);
        });
    }

    // Legacy rip radius is a fixed PX constant (PullPointEntity.LegacyRipRadiusPx =
    // 25.6), not a tile count — so how many grid cells it covers depends on
    // Chunk.TileSize. Mirrors RipBlocks' own footprint scan instead of pinning a
    // cell count baked in for the old grid.
    private const float LegacyRipRadiusPx = 25.6f;
    private static int CountWithinLegacyRadius(ChunkMap terrain, Vector2 site)
    {
        int cx = (int)MathF.Floor(site.X / Chunk.TileSize);
        int cy = (int)MathF.Floor(site.Y / Chunk.TileSize);
        float rt = LegacyRipRadiusPx / Chunk.TileSize;
        int span = (int)MathF.Ceiling(rt);
        float r2 = rt * rt;
        int n = 0;
        for (int dy = -span; dy <= span; dy++)
        for (int dx = -span; dx <= span; dx++)
        {
            if (dx * dx + dy * dy > r2) continue;
            if (terrain.GetCellState(cx + dx, cy + dy) == TileState.Solid) n++;
        }
        return n;
    }

    // Flag off: the legacy one-frame drag-rip — press, drag past the threshold, and
    // the fixed-px radius around the press site is destroyed outright.
    [Fact]
    public void FlagOff_LegacyDragRip_StillWorks()
    {
        WithPeel(false, () =>
        {
            var terrain = DeepGround();
            int before  = SolidCount(terrain, 0, 23, 3, 5);
            float ts = Chunk.TileSize;
            var onSurf  = new Vector2(120f, 52f);
            var dragTo  = new Vector2(140f, 52f);   // 20px > the 12px drag threshold
            int expectedRipped = CountWithinLegacyRadius(terrain, onSurf);

            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onSurf })
                .For(5,  new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onSurf })
                .For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = dragTo })
                .Forever(new PlayerInput { MouseWorldPosition = dragTo });

            // Measured at the release frame: the runner now really throws the orb, and
            // the landing erupts its budget back into the ground a dozen frames later.
            int atRelease = -1;
            SimRunner.RunMulti(Build(script, terrain, new Vector2(120f, 3f * ts - ts * 0.5f), frames: 50),
                onFrame: (f, ps) => { if (f == 25) atRelease = SolidCount(terrain, 0, 23, 3, 5); });

            Assert.Equal(before - expectedRipped, atRelease);
        });
    }

    // ── Directional push-into-blocks breakaway resistance ────────────────────────

    // Two-tile-thick vertical wall at cols 8..9, rows 1..4, open air on both sides, floor at row 5.
    private static ChunkMap TwoTileWall(TileType wallType = TileType.Stone)
    {
        var map = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOXXOOOOOOOOOO
            OOOOOOOOXXOOOOOOOOOO
            OOOOOOOOXXOOOOOOOOOO
            OOOOOOOOXXOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        for (int r = 1; r <= 4; r++)
        {
            map.EditorSetCell(8, r, TileState.Solid, wallType);
            map.EditorSetCell(9, r, TileState.Solid, wallType);
        }
        return map;
    }

    // Two-tile-thick horizontal platform at rows 3..4 with open air above (rows 0..2) and below (rows 5..7).
    private static ChunkMap TwoTilePlatform(TileType topType = TileType.Dirt, TileType bottomType = TileType.Stone)
    {
        var map = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO", originTileX: 0, originTileY: 0);
        for (int c = 0; c < 20; c++)
        {
            map.EditorSetCell(c, 3, TileState.Solid, topType);
            map.EditorSetCell(c, 4, TileState.Solid, bottomType);
        }
        return map;
    }

    private static (bool brokeOut, bool snapped, int harvested) RunDirectionalPull(
        ChunkMap terrain, Vector2 playerStart, Vector2 paintAt, Vector2 pullDir, float pullDistPx, int pullFrames = 45)
    {
        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            var pullTo = paintAt + Vector2.Normalize(pullDir) * pullDistPx;
            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = paintAt })
                .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = paintAt })
                .For(pullFrames, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = pullTo })
                .Forever(new PlayerInput { MouseWorldPosition = pullTo });

            bool brokeOut = false, snapped = false;
            int harvested = 0;
            SimRunner.RunMulti(Build(script, terrain, playerStart, frames: 35 + pullFrames),
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is PullPointEntity pt)
                        {
                            if (pt.Snapped) snapped = true;
                            if (pt.HarvestBlocks > 0) { brokeOut = true; harvested = Math.Max(harvested, pt.HarvestBlocks); }
                        }
                        if (e is LobbedAreaProjectile) brokeOut = true;
                    }
                });
            return (brokeOut, snapped, harvested);
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }

    // Pulling blocks on the near face of a 2-tile wall OUTWARD into open air breaks away
    // cleanly; pulling the exact same blocks INTO the backing wall (cursor dragged through
    // to far-side open air) resists strongly and fails to break away (or snaps).
    [Theory]
    [InlineData(TileType.Stone)]
    [InlineData(TileType.Dirt)]
    public void PushingIntoWall_ResistsBreakaway_WhilePullingOutwardBreaksCleanly(TileType mat)
    {
        float ts = Chunk.TileSize;
        var playerStart = new Vector2(6f * ts + ts * 0.5f, 4f * ts);
        var onWall      = new Vector2(8f * ts + ts * 0.5f, 2f * ts + ts * 0.5f);

        // Outward pull (left, into open air) at 56 px: breaks out cleanly.
        var outwardMap = TwoTileWall(mat);
        var outward    = RunDirectionalPull(outwardMap, playerStart, onWall, new Vector2(-1f, 0f), pullDistPx: 56f);

        // Inward pull (right, cursor in open air on far side of the 2-tile wall) at 56 px
        // and even a much harder 80 px pull: blocked by col 9 behind col 8!
        var inward56Map = TwoTileWall(mat);
        int wallBefore  = SolidCount(inward56Map, 8, 9, 1, 4);
        var inward56    = RunDirectionalPull(inward56Map, playerStart, onWall, new Vector2(1f, 0f), pullDistPx: 56f);
        int wallAfter56 = SolidCount(inward56Map, 8, 9, 1, 4);

        var inward80Map = TwoTileWall(mat);
        var inward80    = RunDirectionalPull(inward80Map, playerStart, onWall, new Vector2(1f, 0f), pullDistPx: 80f);
        int wallAfter80 = SolidCount(inward80Map, 8, 9, 1, 4);

        output.WriteLine($"{mat}: outward(56px)=({outward.brokeOut},n={outward.harvested}) inward(56px)=({inward56.brokeOut},snap={inward56.snapped}) inward(80px)=({inward80.brokeOut},snap={inward80.snapped})");
        Assert.True(outward.brokeOut, $"{mat} wall should break out cleanly when pulled outward into open air");
        Assert.False(inward56.brokeOut, $"{mat} wall must NOT break out when pushed directly into backing blocks at 56px");
        Assert.Equal(wallBefore, wallAfter56);
        Assert.False(inward80.brokeOut, $"{mat} wall must resist even a hard 80px push directly into backing blocks");
        Assert.Equal(wallBefore, wallAfter80);
    }

    // Pulling surface blocks on a 2-tile floor UPWARD into air breaks away cleanly; pulling
    // the exact same blocks DOWNWARD into the backing row (cursor in air below the floor)
    // fails to break away, even for Sand on Stone or freshly player-owned blocks.
    [Theory]
    [InlineData(TileType.Dirt,  TileType.Stone, false)]
    [InlineData(TileType.Sand,  TileType.Stone, false)]
    [InlineData(TileType.Stone, TileType.Stone, true)]    // freshly player-owned top row
    public void PushingIntoFloorBelow_ResistsBreakaway_EvenForSandOrOwnedBlocks(TileType topType, TileType bottomType, bool ownTopRow)
    {
        float ts = Chunk.TileSize;
        var playerStart = new Vector2(8f * ts + ts * 0.5f, 2f * ts);
        var onFloor     = new Vector2(10f * ts + ts * 0.5f, 3f * ts + ts * 0.5f);

        ChunkMap MakeMap()
        {
            var m = TwoTilePlatform(topType, bottomType);
            if (ownTopRow)
            {
                for (int c = 8; c <= 12; c++)
                    m.Ownership.Stamp(c, 3, BlockOwnership.Player1, m.TerrainFrame);
            }
            return m;
        }

        var upMap   = MakeMap();
        var upward  = RunDirectionalPull(upMap, playerStart, onFloor, new Vector2(0f, -1f), pullDistPx: 50f);

        var downMap = MakeMap();
        int before  = SolidCount(downMap, 0, 19, 3, 4);
        // Cursor dragged straight through the 2-tile floor into open air underneath (row 7).
        var downward = RunDirectionalPull(downMap, playerStart, onFloor, new Vector2(0f, 1f), pullDistPx: 50f);
        int after    = SolidCount(downMap, 0, 19, 3, 4);

        var hardDownMap = MakeMap();
        var hardDown    = RunDirectionalPull(hardDownMap, playerStart, onFloor, new Vector2(0f, 1f), pullDistPx: 80f);

        output.WriteLine($"{topType}/{bottomType} own={ownTopRow}: up=({upward.brokeOut},n={upward.harvested}) down50={downward.brokeOut} down80={hardDown.brokeOut}");
        Assert.True(upward.brokeOut, "pulling upward into open air should break out cleanly");
        Assert.False(downward.brokeOut, "pushing straight down into solid backing blocks must not break out at 50px");
        Assert.Equal(before, after);
        Assert.False(hardDown.brokeOut, "pushing straight down into solid stone must resist even at 80px");
    }

    // Shallow-angle pull (~20° off a flat floor or vertical wall) must STILL break away
    // cleanly thanks to the surface crater-lip relief.
    [Fact]
    public void ShallowAnglePull_OffFloorAndWall_StillBreaksAwayCleanly()
    {
        float ts = Chunk.TileSize;

        // 1. Flat floor: pull up-right at +20° above horizontal.
        var floorMap = TwoTilePlatform(TileType.Dirt, TileType.Stone);
        var floorPlayer = new Vector2(5f * ts + ts * 0.5f, 2f * ts);
        var onFloor     = new Vector2(7f * ts + ts * 0.5f, 3f * ts + ts * 0.5f);
        float rad = MathHelper.ToRadians(20f);
        var floorShallow = RunDirectionalPull(floorMap, floorPlayer, onFloor,
            new Vector2(MathF.Cos(rad), -MathF.Sin(rad)), pullDistPx: 52f);

        // 2. Vertical wall: pull up-left at 20° away from the wall face.
        var wallMap    = TwoTileWall(TileType.Dirt);
        var wallPlayer = new Vector2(6f * ts + ts * 0.5f, 4f * ts);
        var onWall     = new Vector2(8f * ts + ts * 0.5f, 3f * ts + ts * 0.5f);
        var wallShallow = RunDirectionalPull(wallMap, wallPlayer, onWall,
            new Vector2(-MathF.Sin(rad), -MathF.Cos(rad)), pullDistPx: 52f);

        output.WriteLine($"floor +20°: broke={floorShallow.brokeOut} n={floorShallow.harvested}; wall 20°: broke={wallShallow.brokeOut} n={wallShallow.harvested}");
        Assert.True(floorShallow.brokeOut, "shallow +20° pull off a flat floor must still break away cleanly");
        Assert.True(wallShallow.brokeOut,  "shallow 20° pull off a vertical wall must still break away cleanly");
    }
}
