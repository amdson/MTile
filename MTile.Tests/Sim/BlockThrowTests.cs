using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// The block THROW (Plans/BLOCK_THROW_PLAN.md T4): the grab's ball is a tracking
// LobbedAreaProjectile that follows the pulling point; release hands the point off at
// the cursor's swipe velocity and the ball converges to it and detaches. These pin the
// three feel rules — a still release drops, a swipe throws at swipe speed, and the held
// clod stays within GrabHoldReach however far the cursor is — plus the entity bookkeeping.
public class BlockThrowTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;

    // Floating solid at cell (4,0), floor at rows 3-4 (same as BlockPeelTests): a
    // free-hanging block pops in one sweep, so every test starts from a clod in hand.
    private static ChunkMap FloatingBlock() => SimTerrain.FromAscii(@"
        OOOOXOOOOOOO
        OOOOOOOOOOOO
        OOOOOOOOOOOO
        XXXXXXXXXXXX
        XXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // Cell (4,0) center on the current Chunk.TileSize grid.
    private static readonly Vector2 OnBlock = new(4 * Chunk.TileSize + Chunk.TileSize / 2f, Chunk.TileSize / 2f);
    // 48 px out: an absolute pull distance (not tile-scaled) that beats the free block's
    // core-only glue and stays far under the snap cap — both are px-tuned config, not
    // grid-relative, so this must not shrink with the tile grid.
    private static readonly Vector2 PullTo  = OnBlock + new Vector2(48f, 0f);
    // Cell (4,2) center: one row below the block, mid-gap, clear of both the block above
    // and the floor below.
    private static readonly Vector2 Start   = new(4 * Chunk.TileSize + Chunk.TileSize / 2f, 2 * Chunk.TileSize + Chunk.TileSize / 2f);

    private static SimConfigMulti Build(InputScript script, ChunkMap terrain, int frames) => new SimConfigMulti
    {
        Terrain = terrain,
        Frames  = frames,
        Dt      = Dt,
        Gravity = new Vector2(0f, 600f),
        Players = new[] { new SimPlayer { StartPosition = Start, Script = script } },
    };

    // Paint the block, pull it free, then hold the clod with the cursor parked at
    // `hold` for `holdFrames`. Callers append the release gesture.
    private static InputScript GrabThenHold(Vector2 hold, int holdFrames) => new InputScript()
        .For(10, new PlayerInput { MouseWorldPosition = OnBlock })
        .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = OnBlock })
        .For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = PullTo })
        .For(holdFrames, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = hold });

    private sealed class BallTrace
    {
        public int     DetachFrame = -1;
        public Vector2 DetachVel;
        public Vector2 DetachPos;
        public bool    SawTracking;
        public float   MaxHeldDist;
        public int     LastHeldFrame = -1;
    }

    private static BallTrace Run(InputScript script, int frames, ITestOutputHelper output)
    {
        var trace = new BallTrace();
        SimRunner.RunMulti(Build(script, FloatingBlock(), frames),
            onFrameEntities: (f, ps, es) =>
            {
                foreach (var e in es)
                {
                    if (e is not LobbedAreaProjectile ball) continue;
                    if (ball.Tracking)
                    {
                        trace.SawTracking = true;
                        if (ps[0].CurrentActionVars.OrbHeld)
                        {
                            trace.LastHeldFrame = f;
                            trace.MaxHeldDist = MathF.Max(trace.MaxHeldDist,
                                (ball.Body.Position - ps[0].Body.Position).Length());
                        }
                    }
                    else if (trace.DetachFrame < 0)
                    {
                        trace.DetachFrame = f;
                        trace.DetachVel   = ball.Body.Velocity;
                        trace.DetachPos   = ball.Body.Position;
                    }
                }
            });
        output.WriteLine($"tracking={trace.SawTracking} lastHeld=f{trace.LastHeldFrame} maxHeldDist={trace.MaxHeldDist:F1} " +
                         $"detach=f{trace.DetachFrame} v=({trace.DetachVel.X:F0},{trace.DetachVel.Y:F0}) p=({trace.DetachPos.X:F0},{trace.DetachPos.Y:F0})");
        return trace;
    }

    private static void WithPeel(Action run)
    {
        var cfg  = MovementConfig.Current;
        bool prev = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = false;
        try { run(); } finally { cfg.BlockPeelEnabled = prev; cfg.GrabAutoThrowOnBreakout = prevAuto; }
    }

    // Mouse parked, then released: the point hands off at ≈0, the ball is already on
    // it, and it detaches within a few frames at ≈0 relative speed — a drop.
    [Fact]
    public void StillRelease_DropsTheClod()
    {
        WithPeel(() =>
        {
            var hold   = new Vector2(100f, 30f);
            var script = GrabThenHold(hold, 20)
                .Forever(new PlayerInput { MouseWorldPosition = hold });
            var t = Run(script, 80, output);

            Assert.True(t.SawTracking, "the freed block should become a tracking ball");
            Assert.True(t.DetachFrame >= 0, "the ball should detach after release");
            Assert.True(t.DetachFrame - 55 <= 6, $"detach took {t.DetachFrame - 55} frames after release");
            Assert.True(MathF.Abs(t.DetachVel.X) < 30f, $"drop should have ~no horizontal speed, got {t.DetachVel.X}");
            Assert.True(t.DetachVel.Y < 60f, $"drop should not be flung, vy={t.DetachVel.Y}");
        });
    }

    // A leftward swipe of 300 px/s for a few frames, then release: the point flies left
    // at ~300 and the ball detaches flying left at ~300 — the swipe IS the throw.
    [Fact]
    public void SwipeRelease_ThrowsAtSwipeVelocity()
    {
        WithPeel(() =>
        {
            var hold   = new Vector2(100f, 30f);
            var script = GrabThenHold(hold, 20);
            const float vx = -300f;
            var p = hold;
            for (int i = 0; i < 8; i++)
            {
                p += new Vector2(vx * Dt, 0f);
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { MouseWorldPosition = p });
            var t = Run(script, 100, output);

            Assert.True(t.DetachFrame >= 0, "the ball should detach after release");
            Assert.True(t.DetachVel.X < -220f && t.DetachVel.X > -380f,
                        $"throw should carry the swipe (~{vx}), got vx={t.DetachVel.X}");
            Assert.True(MathF.Abs(t.DetachVel.Y) < 80f, $"a horizontal swipe should throw flat, vy={t.DetachVel.Y}");
        });
    }

    // The held clod settles within GrabHoldReach of the body even with the cursor parked
    // well beyond it. Outside the spawn control zone, momentum can briefly overshoot on
    // the initial pull before outer drag settles it back onto the hold reach.
    [Fact]
    public void HeldClod_StaysWithinHoldReach()
    {
        WithPeel(() =>
        {
            var far    = Start + new Vector2(110f, -10f);
            var script = GrabThenHold(far, 40)
                .Forever(new PlayerInput { MouseWorldPosition = far });
            float settledDist = 0f;
            int   lastHeld    = -1;
            bool  sawTracking = false;
            SimRunner.RunMulti(Build(script, FloatingBlock(), 80),
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is not LobbedAreaProjectile ball || !ball.Tracking) continue;
                        sawTracking = true;
                        if (ps[0].CurrentActionVars.OrbHeld)
                        {
                            lastHeld    = f;
                            settledDist = (ball.Body.Position - ps[0].Body.Position).Length();
                        }
                    }
                });

            var cfg = MovementConfig.Current;
            float limit = cfg.GrabHoldReach + 12f;
            output.WriteLine($"tracking={sawTracking} lastHeld=f{lastHeld} settledDist={settledDist:F1} limit={limit:F1}");
            Assert.True(sawTracking);
            Assert.True(lastHeld > 40, "the clod should be held through the hold window");
            Assert.True(settledDist <= limit, $"held clod settled at {settledDist:F1} px (limit {limit:F1})");
        });
    }

    // ── Mass + zone-of-control physics ────────────────────────────────────────────

    // Heavier clods (more blocks or denser material) get a strictly lower max throw speed,
    // and even a tiny light clod stays capped at GrabBallMaxSpeed so ~15-block throws stay
    // reactable.
    [Fact]
    public void MassScaling_HeavierClodHasLowerMaxSpeed()
    {
        var cfg = MovementConfig.Current;
        float tinySand  = LobbedAreaProjectile.MaxSpeedForMass(LobbedAreaProjectile.ComputeClodMass(1, TileType.Sand, cfg), cfg);
        float smallDirt = LobbedAreaProjectile.MaxSpeedForMass(LobbedAreaProjectile.ComputeClodMass(3, TileType.Dirt, cfg), cfg);
        float bigDirt   = LobbedAreaProjectile.MaxSpeedForMass(LobbedAreaProjectile.ComputeClodMass(9, TileType.Dirt, cfg), cfg);
        float bigStone  = LobbedAreaProjectile.MaxSpeedForMass(LobbedAreaProjectile.ComputeClodMass(9, TileType.Stone, cfg), cfg);

        output.WriteLine($"max speeds: 1-sand={tinySand:F0}, 3-dirt={smallDirt:F0}, 9-dirt={bigDirt:F0}, 9-stone={bigStone:F0}");
        Assert.True(tinySand <= cfg.GrabBallMaxSpeed + 1e-3f);
        Assert.True(tinySand >= smallDirt);
        Assert.True(smallDirt > bigDirt, "a 9-block dirt clod should have a lower max speed than a 3-block one");
        Assert.True(bigDirt > bigStone, "stone should have a lower max speed than dirt of the same block count");
        Assert.True(bigStone >= cfg.GrabBallMinSpeed - 1e-3f);
    }

    // A fast flick far above GrabBallMaxSpeed detaches promptly (no long zero-gravity
    // laser chase) at <= MaxThrowSpeed with GrabClodGravityScale active.
    [Fact]
    public void FastFlick_DetachesPromptly_WithClodGravity()
    {
        WithPeel(() =>
        {
            // Keep the hold inside GrabControlZoneRadius of OnBlock so we test the
            // responsive in-zone flick hand-off.
            var hold   = OnBlock + new Vector2(18f, 6f);
            var script = GrabThenHold(hold, 15);
            var p = hold;
            for (int i = 0; i < 6; i++)
            {
                p += new Vector2(-28f, 0f);   // 1680 px/s flick (well above GrabBallMaxSpeed)
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { MouseWorldPosition = p });

            int   releaseFrame = 10 + 15 + 10 + 15 + 6;
            int   detachFrame  = -1;
            float detachSpeed  = 0f;
            float detachGrav   = 0f;
            float cap          = 0f;
            SimRunner.RunMulti(Build(script, FloatingBlock(), 90),
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is not LobbedAreaProjectile ball) continue;
                        cap = ball.MaxThrowSpeed;
                        if (!ball.Tracking && detachFrame < 0)
                        {
                            detachFrame = f;
                            detachSpeed = ball.Body.Velocity.Length();
                            detachGrav  = ball.GravityScale;
                        }
                    }
                });

            var cfg = MovementConfig.Current;
            output.WriteLine($"release=f{releaseFrame} detach=f{detachFrame} speed={detachSpeed:F0} cap={cap:F0} grav={detachGrav:F2}");
            Assert.True(detachFrame >= releaseFrame && detachFrame - releaseFrame <= 5,
                        $"fast flick should detach promptly instead of riding 0-g chase (took {detachFrame - releaseFrame} frames)");
            Assert.True(detachSpeed <= cap + 25f, $"detach speed {detachSpeed:F0} should respect mass cap {cap:F0}");
            Assert.Equal(cfg.GrabClodGravityScale, detachGrav, precision: 3);
        });
    }

    // Outside GrabControlZoneRadius from where the clod broke out, it transitions to low
    // acceleration + drag and detaches immediately into ballistic flight on release.
    [Fact]
    public void OutsideControlZone_TransitionsToLowAccel_AndDetachesOnRelease()
    {
        var cfg = MovementConfig.Current;
        var spawn = new Vector2(100f, 100f);
        Assert.Equal(0f, LobbedAreaProjectile.ComputeOutsideT(spawn + new Vector2(cfg.GrabControlZoneRadius * 0.5f, 0f), spawn, cfg));
        Assert.Equal(1f, LobbedAreaProjectile.ComputeOutsideT(spawn + new Vector2(cfg.GrabControlZoneRadius + cfg.GrabControlZoneBlend + 2f, 0f), spawn, cfg));

        float lightOuterA = LobbedAreaProjectile.OuterAccelForMass(LobbedAreaProjectile.ComputeClodMass(2, TileType.Dirt, cfg), cfg);
        float heavyOuterA = LobbedAreaProjectile.OuterAccelForMass(LobbedAreaProjectile.ComputeClodMass(9, TileType.Stone, cfg), cfg);
        Assert.True(lightOuterA < cfg.GrabControlAccel, "outside-zone accel should be much lower than in-zone control accel");
        Assert.True(heavyOuterA < lightOuterA, "heavier clods should accelerate more slowly outside the control zone");
    }

    // Experimental auto-throw: breaking a block free immediately launches it ballistically,
    // with mouse speed modulating throw speed (distance) and mouse movement direction
    // steering the launch vector.
    [Fact]
    public void AutoThrowOnBreakout_MouseSpeedAndDirectionModulateThrow()
    {
        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            (Vector2 vel, float grav, bool sawTracking) RunPull(float stepPerFrame, Vector2 stepDir)
            {
                var script = new InputScript()
                    .For(10, new PlayerInput { MouseWorldPosition = OnBlock })
                    .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = OnBlock });
                var p = OnBlock;
                for (int i = 0; i < 35; i++)
                {
                    p += stepDir * stepPerFrame;
                    script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
                }
                script.Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });

                Vector2 launchVel = Vector2.Zero;
                float   launchGrav = 0f;
                bool    sawTrack = false, got = false;
                SimRunner.RunMulti(Build(script, FloatingBlock(), 65),
                    onFrameEntities: (f, ps, es) =>
                    {
                        foreach (var e in es)
                        {
                            if (e is not LobbedAreaProjectile ball) continue;
                            if (ball.Tracking) sawTrack = true;
                            if (!got)
                            {
                                got = true;
                                launchVel  = ball.Body.Velocity;
                                launchGrav = ball.GravityScale;
                            }
                        }
                    });
                Assert.True(got, "pulled block should break out and auto-throw");
                return (launchVel, launchGrav, sawTrack);
            }

            var dir   = Vector2.Normalize(new Vector2(2f, -1f));
            var slow  = RunPull(1.8f, dir);   // ~108 px/s gentle pull
            var cap   = RunPull(8.0f, dir);   // ~480 px/s (past GrabAutoThrowSwipeMaxSpeed=400)
            var super = RunPull(18.0f, dir);  // ~1080 px/s hard flick — should saturate identically

            output.WriteLine($"slow |v|={slow.vel.Length():F0}; cap |v|={cap.vel.Length():F0}; super |v|={super.vel.Length():F0}");
            Assert.False(slow.sawTracking);
            Assert.False(cap.sawTracking);
            Assert.Equal(cfg.GrabClodGravityScale, slow.grav, precision: 3);
            Assert.Equal(cfg.GrabClodGravityScale, cap.grav, precision: 3);
            Assert.True(cap.vel.Length() > slow.vel.Length() * 1.4f,
                        $"pull at max mouse speed ({cap.vel.Length():F0}) should throw faster than slow pull ({slow.vel.Length():F0})");
            Assert.True(MathF.Abs(super.vel.Length() - cap.vel.Length()) < 15f,
                        $"past GrabAutoThrowSwipeMaxSpeed, throw speed should saturate ({cap.vel.Length():F0} vs {super.vel.Length():F0})");
            Assert.True(Vector2.Dot(dir, Vector2.Normalize(cap.vel)) > 0.95f,
                        "launch direction should follow the pull/mouse motion");

            // Range sanity: even a massive 9-block stone clod hits 100% at GrabAutoThrowSwipeMaxSpeed
            // and reaches >= 20 blocks (~220 px) on a 45° arc.
            float heavyMass  = LobbedAreaProjectile.ComputeClodMass(9, TileType.Stone, cfg);
            float heavySpeed = LobbedAreaProjectile.MaxSpeedForMass(heavyMass, cfg) * cfg.GrabAutoThrowSpeedScale;
            float heavyRange = (heavySpeed * heavySpeed) / (Simulation.WorldGravityY * cfg.GrabClodGravityScale);
            output.WriteLine($"9-stone max speed={heavySpeed:F0} px/s, 45° range={heavyRange:F0} px ({heavyRange / Chunk.TileSize:F1} blocks)");
            Assert.True(heavyRange >= 20f * Chunk.TileSize,
                        $"very large clod should reach at least 20 blocks at 45° (got {heavyRange / Chunk.TileSize:F1} blocks)");
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }

    // Terrain intangibility at the start of an auto-thrown clod's flight lets it pass
    // cleanly through an adjacent outcrop right next to the crater, while still bursting
    // on terrain once GrabClodTerrainGraceSeconds elapses.
    [Fact]
    public void AutoThrow_TerrainGrace_ClearsAdjacentOutcrop_ThenBurstsNormally()
    {
        // Peelable block at (4,0); 1-tile outcrop right next to it at (6,0) (~22 px away);
        // distant wall at col 14 (~110 px away, well past 0.12 s flight).
        var terrain = SimTerrain.FromAscii(@"
            OOOOXOXOOOOOOOXO
            OOOOOOOOOOOOOOXO
            OOOOOOOOOOOOOOXO
            XXXXXXXXXXXXXXXX
            XXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = OnBlock })
                .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = OnBlock });
            var p = OnBlock;
            var dir = Vector2.Normalize(new Vector2(4f, -1f));
            for (int i = 0; i < 20; i++)
            {
                p += dir * 9f;
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });

            float burstX = -1f;
            SimRunner.RunMulti(Build(script, terrain, 90),
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                        if (e is LobbedAreaProjectile b && b.Detonated && burstX < 0f)
                            burstX = b.Body.Position.X;
                });

            float outcropRightX = 7f * Chunk.TileSize;
            output.WriteLine($"burstX={burstX:F1} (outcropRight={outcropRightX:F1})");
            Assert.True(burstX > outcropRightX,
                        $"auto-thrown clod should clear the adjacent outcrop during terrain grace (burst at x={burstX:F1} vs outcrop {outcropRightX:F1})");
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }

    // ── T5: release before the blocks have come loose ─────────────────────────────

    // Deep flat ground: surface row gty=3, two solid rows beneath.
    private static ChunkMap DeepGround() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // The one-motion gesture: paint the block for 15 frames, then the same 8-frame
    // 300 px/s leftward swipe the held-throw test uses, then let go — with the spring
    // weakened so the block is still in the ground when the button comes up.
    private static InputScript PaintThenSwipeAndRelease(out Vector2 restAt)
    {
        var script = new InputScript()
            .For(10, new PlayerInput { MouseWorldPosition = OnBlock })
            .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = OnBlock });
        var p = OnBlock;
        for (int i = 0; i < 8; i++)
        {
            p += new Vector2(-300f * Dt, 0f);
            script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
        }
        restAt = p;
        return script;
    }

    private sealed class ContestTrace
    {
        public int     BallSpawnFrame = -1;
        public int     DetachFrame    = -1;
        public Vector2 DetachVel;
        public int     PointGoneFrame = -1;
        public List<string> Actions = new();
    }

    private static ContestTrace RunContest(InputScript script, ChunkMap terrain, int frames, ITestOutputHelper output)
    {
        var t = new ContestTrace();
        SimRunner.RunMulti(Build(script, terrain, frames),
            onFrameEntities: (f, ps, es) =>
            {
                t.Actions.Add(ps[0].CurrentActionName);
                bool point = false;
                foreach (var e in es)
                {
                    if (e is PullPointEntity) point = true;
                    if (e is not LobbedAreaProjectile ball) continue;
                    if (t.BallSpawnFrame < 0) t.BallSpawnFrame = f;
                    if (!ball.Tracking && t.DetachFrame < 0) { t.DetachFrame = f; t.DetachVel = ball.Body.Velocity; }
                }
                if (!point && t.BallSpawnFrame >= 0 && t.PointGoneFrame < 0) t.PointGoneFrame = f;
                if (!point && f > 30 && t.PointGoneFrame < 0 && t.BallSpawnFrame < 0) t.PointGoneFrame = f;
            });
        output.WriteLine($"ball@f{t.BallSpawnFrame} detach@f{t.DetachFrame} v=({t.DetachVel.X:F0},{t.DetachVel.Y:F0}) pointGone@f{t.PointGoneFrame}");
        return t;
    }

    private static void WithWeakSpring(float coeff, Action run)
    {
        var cfg  = MovementConfig.Current;
        float prev = cfg.PeelSpringCoeff;
        cfg.PeelSpringCoeff = coeff;
        try { run(); } finally { cfg.PeelSpringCoeff = prev; }
    }

    // Let go while the block is still in the ground: the point flies on, the contest
    // finishes against it, the block comes free into a ball that chases the point —
    // and detaches at the SAME speed as a clod that was already in hand for the same
    // swipe. That equality is the whole point of routing both through the point.
    [Fact]
    public void ReleaseBeforeBreakout_StillThrows_AtTheHeldThrowsSpeed()
    {
        WithPeel(() =>
        {
            // Reference: clod in hand, same 8-frame swipe, release. Parked at the same
            // offset from Start the old grid used ((100,30) was (28,-10) off Start(72,40));
            // an absolute (100,30) would put the swipe on the wrong side of Start on the
            // shrunk grid and desync this from the one-motion case below.
            var holdPoint = Start + new Vector2(28f, -10f);
            var held = GrabThenHold(holdPoint, 20);
            var hp = holdPoint;
            for (int i = 0; i < 8; i++)
            {
                hp += new Vector2(-300f * Dt, 0f);
                held.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = hp });
            }
            held.Forever(new PlayerInput { MouseWorldPosition = hp });
            var a = RunContest(held, FloatingBlock(), 100, output);

            // One motion: the block is still attached at release (weak spring), and
            // comes free only once the flying point has pulled far enough.
            ContestTrace b = null;
            WithWeakSpring(0.15f, () =>
            {
                var script = PaintThenSwipeAndRelease(out var restAt)
                    .Forever(new PlayerInput { MouseWorldPosition = restAt });
                b = RunContest(script, FloatingBlock(), 100, output);
            });

            const int releaseB = 33;   // 10 + 15 + 8
            Assert.True(b.BallSpawnFrame > releaseB, $"the block should come free AFTER the release (ball at f{b.BallSpawnFrame}, release f{releaseB})");
            Assert.True(b.DetachFrame > 0, "the freed ball should chase the point and detach");
            Assert.True(a.DetachFrame > 0);
            Assert.True(MathF.Abs(b.DetachVel.X - a.DetachVel.X) < 60f,
                        $"one-motion throw ({b.DetachVel.X:F0}) should match the held throw ({a.DetachVel.X:F0}) for the same swipe");
            Assert.True(b.DetachVel.X < -220f, $"and it should carry the swipe, got {b.DetachVel.X:F0}");
        });
    }

    // Anchored stone, released mid-pull: the flying point can't beat the glue; the
    // point dies empty within its cap, terrain intact, no ball.
    [Fact]
    public void ReleaseBeforeBreakout_AnchoredStone_DiesEmpty()
    {
        WithPeel(() =>
        {
            var terrain = DeepGround();
            int before  = 0;
            for (int gtx = 0; gtx <= 23; gtx++) for (int gty = 3; gty <= 5; gty++)
                if (terrain.GetCellState(gtx, gty) == TileState.Solid) before++;
            var onSurf = new Vector2(120f, 52f);
            var pullTo = new Vector2(120f, 20f);
            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onSurf })
                .For(20, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onSurf })
                .For(30, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = pullTo })
                .Forever(new PlayerInput { MouseWorldPosition = pullTo });

            var cfgMulti = new SimConfigMulti
            {
                Terrain = terrain, Frames = 100, Dt = Dt, Gravity = new Vector2(0f, 600f),
                Players = new[] { new SimPlayer { StartPosition = new Vector2(120f, 40f), Script = script } },
            };
            int pointGone = -1; bool sawBall = false;
            SimRunner.RunMulti(cfgMulti, onFrameEntities: (f, ps, es) =>
            {
                bool point = false;
                foreach (var e in es)
                {
                    if (e is PullPointEntity) point = true;
                    if (e is LobbedAreaProjectile) sawBall = true;
                }
                if (f >= 60 && !point && pointGone < 0) pointGone = f;
            });

            int after = 0;
            for (int gtx = 0; gtx <= 23; gtx++) for (int gty = 3; gty <= 5; gty++)
                if (terrain.GetCellState(gtx, gty) == TileState.Solid) after++;
            int cap = (int)MathF.Ceiling(MovementConfig.Current.GrabPointMaxSeconds / Dt) + 2;
            output.WriteLine($"point gone at f{pointGone} (release f60, cap +{cap})");
            Assert.False(sawBall, "stone's glue should hold against the flying point");
            Assert.Equal(before, after);
            Assert.True(pointGone >= 60 && pointGone <= 60 + cap, $"point should die within its cap, gone at f{pointGone}");
        });
    }

    // The reason the contest lives on the entity: a slash pressed right after the release
    // still enters — the flying pull-point doesn't swallow the player's next attack —
    // AND the throw still lands.
    [Fact]
    public void SlashRightAfterRelease_EntersAndTheThrowStillLands()
    {
        WithPeel(() =>
        {
            WithWeakSpring(0.15f, () =>
            {
                var script = PaintThenSwipeAndRelease(out var restAt)
                    .For(1, new PlayerInput { MouseWorldPosition = restAt })
                    .For(6, new PlayerInput { LeftClick = true, MouseWorldPosition = restAt + new Vector2(20f, 0f) })
                    .Forever(new PlayerInput { MouseWorldPosition = restAt });
                var t = RunContest(script, FloatingBlock(), 100, output);

                // The follow-up is a genuine short click, so it lands as GroundSlash1 once
                // BlockGrabAction's own recovery countdown finishes — about 7 frames after
                // the release. It is NOT instant, and it must not be: this used to read
                // `StabAction` two frames in, which was the Shift+LMB gesture bug (the
                // throw's own long dragging press emitted a Stab intent that fired the
                // moment Shift came up), and the window here was two frames wide because
                // that phantom stab was filling it. InputParser now suppresses the drag
                // gestures for a Shift-owned press; see InputParserGestureTests.
                const int release = 33;
                int attackFrame = -1;
                for (int f = release; f < t.Actions.Count && f <= release + 12; f++)
                    if (t.Actions[f].Contains("Slash")) { attackFrame = f; break; }
                output.WriteLine(string.Join(",", t.Actions.GetRange(release - 1, 10)));
                Assert.True(attackFrame > 0,
                    "the follow-up slash should enter once the throw's recovery clears");
                // The regression guard, at the integration level the unit tests can't see:
                // the throw's drag must never resurface as a stab.
                for (int f = release; f < t.Actions.Count && f <= release + 12; f++)
                    Assert.False(t.Actions[f].Contains("Stab"),
                        $"the block throw's drag must not parse as a stab (frame {f} = {t.Actions[f]})");
                Assert.True(t.BallSpawnFrame > release, "the block should still come free after the release");
                Assert.True(t.DetachFrame > 0 && t.DetachVel.X < -220f, $"and the throw should still fly, got vx={t.DetachVel.X:F0}");
            });
        });
    }

    // ── Contact fuse: the thrown clod bursts on a body ────────────────────────────

    // Throw the clod at an opponent standing in its path. It should burst ON them —
    // damage + knockback along the throw — rather than sailing through to land behind.
    // It also flies through its own thrower first, which is the faction exclusion.
    [Fact]
    public void ThrownClod_BurstsOnAnOpponent()
    {
        WithPeel(() =>
        {
            // Parked at the same offset from Start the old grid used ((100,30) was
            // (28,-10) off the old Start(72,40)); an absolute (100,30) sits on the wrong
            // side of the shrunk Start and throws off the swipe's line to `target` below.
            var hold   = Start + new Vector2(28f, -10f);
            var script = GrabThenHold(hold, 20);
            var p = hold;
            for (int i = 0; i < 8; i++)          // 300 px/s leftward swipe, then release
            {
                p += new Vector2(-300f * Dt, 0f);
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { MouseWorldPosition = p });

            // Target 48 px (absolute — the throw's flight is a px-tuned velocity/gravity
            // arc, not grid-relative) to the thrower's left — in the swipe's line, past
            // the thrower, and at Start's row so it isn't embedded in the gap's terrain.
            var target = Start - new Vector2(48f, 0f);
            var cfg = new SimConfigMulti
            {
                Terrain = FloatingBlock(), Frames = 100, Dt = Dt, Gravity = new Vector2(0f, 600f),
                Players = new[]
                {
                    new SimPlayer { StartPosition = Start,  Script = script },
                    new SimPlayer { StartPosition = target, Script = InputScript.Always(default),
                                    Faction = Faction.Player2 },
                },
            };

            float hurtAt = -1f; int hurtFrame = -1, ballGoneFrame = -1;
            float shove = 0f;
            SimRunner.RunMulti(cfg, onFrameEntities: (f, ps, es) =>
            {
                if (hurtFrame < 0 && ps[1].Combat.DamageTaken > 0f)
                {
                    hurtFrame = f;
                    hurtAt    = ps[1].Combat.DamageTaken;
                    // On the connect frame the knockback sits in the hitstop hold, not the body.
                    var c     = ps[1].Combat;
                    shove     = (c.HoldingBody ? c.HeldVelocity : ps[1].Body.Velocity).X;
                }
                bool ball = false;
                foreach (var e in es) if (e is LobbedAreaProjectile) ball = true;
                if (!ball && hurtFrame >= 0 && ballGoneFrame < 0) ballGoneFrame = f;
            });

            output.WriteLine($"hurt@f{hurtFrame} pct={hurtAt:F1} vx={shove:F0} ballGone@f{ballGoneFrame}");
            Assert.True(hurtFrame > 0, "the thrown clod should hit the opponent it was thrown at");
            Assert.True(shove < -50f, $"the burst should shove them along the throw, got vx={shove:F0}");
            Assert.True(ballGoneFrame >= 0 && ballGoneFrame - hurtFrame <= 2,
                        $"the clod should be spent on contact (hit f{hurtFrame}, gone f{ballGoneFrame})");
        });
    }

    // ── Terrain fuse: the clod breaks where it strikes ────────────────────────────

    // FloatingBlock's grabbable block over a floor long enough that a 300 px/s throw
    // lands on it rather than sailing off the edge.
    private static ChunkMap WideFloor() => SimTerrain.FromAscii(@"
        OOOOXOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);


    // A flat-out horizontal throw arcs into the floor with most of its speed intact.
    // It should burst there — while still flying fast, with the orb resting on the floor
    // face rather than sunk into it — not skid along until it has slowed down, which is
    // what the old solver-contact fuse did on a glancing hit (2026-11-16).
    [Fact]
    public void ThrownClod_BurstsWhereItStrikesTheGround()
    {
        WithPeel(() =>
        {
            var hold   = new Vector2(100f, 30f);
            var script = GrabThenHold(hold, 20);
            var p = hold;
            for (int i = 0; i < 8; i++)          // rightward, into the long stretch of floor
            {
                p += new Vector2(300f * Dt, 0f);
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { MouseWorldPosition = p });

            float burstSpeed = -1f, burstY = 0f, burstR = 0f, lastSpeed = 0f;
            SimRunner.RunMulti(Build(script, WideFloor(), 120),
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is not LobbedAreaProjectile b || b.Tracking) continue;
                        // A bursting clod's velocity is zeroed after it aims the core
                        // hit, so the speed it burst at is the previous frame's.
                        if (!b.Detonated) { if (!b.ContactPending) lastSpeed = b.Body.Velocity.Length(); continue; }
                        if (burstSpeed >= 0f) continue;
                        burstY = b.Body.Position.Y;
                        burstR = b.DrawRadius;
                        burstSpeed = lastSpeed;
                    }
                });

            float floorTop = 3f * Chunk.TileSize;   // WideFloor: first X row
            output.WriteLine($"burst at y={burstY:F1} (orb bottom {burstY + burstR:F1}, floor top {floorTop:F1}), |v|={burstSpeed:F0}");
            Assert.True(burstSpeed >= 0f, "the thrown clod should burst");
            Assert.True(burstSpeed > 100f, $"it should burst while still flying, not after skidding to a stop (|v|={burstSpeed:F0})");
            Assert.True(MathF.Abs(burstY + burstR - floorTop) < 4f,
                        $"the drawn orb should meet the floor face, not sink into it (bottom {burstY + burstR:F1} vs top {floorTop:F1})");
        });
    }

    // Point-blank: a wall close enough that the clod reaches it DURING the post-release
    // chase, before the ball has converged on the flying point. It must burst on the
    // wall it struck. The chase used to swallow this — no fuse ran while tracking, and
    // a stopped ball never converges on a point still flying, so the clod hung against
    // the wall for the full GrabChaseMaxSeconds and then dropped to the floor.
    [Fact]
    public void ThrownClod_BurstsOnAWallHitDuringTheChase()
    {
        WithPeel(() =>
        {
            // Grab block at (4,0); wall column at gtx=3, rows 1-2 — one tile left of the
            // block's column, inside the chase window.
            var terrain = SimTerrain.FromAscii(@"
                OOOOXOOOOOOOOOOOOOOOOOOO
                OOOXOOOOOOOOOOOOOOOOOOOO
                OOOXOOOOOOOOOOOOOOOOOOOO
                XXXXXXXXXXXXXXXXXXXXXXXX
                XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

            // Parked at the same offset from Start the old grid used ((100,30) was
            // (28,-10) off the old Start(72,40)); keeps the swipe's line consistent with
            // the other throw tests on the shrunk grid.
            // 10 frames (not the other tests' 8): the swipe must still be PRESSED when
            // the ball first touches the wall, so the drag absorbs that first contact
            // silently (the held branch doesn't fuse) and release lands one frame later,
            // when the fuse check reads that fresh impulse while still tracking. Two
            // frames shorter and the ball's velocity has already converged to the
            // point's before it reaches the wall, so it detaches (a plain ballistic
            // drop) before ever touching it — the scenario this test exists to cover.
            var hold   = Start + new Vector2(28f, -10f);
            var script = GrabThenHold(hold, 20);
            var p = hold;
            for (int i = 0; i < 10; i++)          // swipe left, into the wall
            {
                p += new Vector2(-300f * Dt, 0f);
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { MouseWorldPosition = p });

            int hitFrame = -1, goneFrame = -1;
            bool hitWhileChasing = false, prevTracking = false;
            var hitAt = Vector2.Zero;
            var lastAt = Vector2.Zero;
            SimRunner.RunMulti(Build(script, terrain, 120),
                onFrameEntities: (f, ps, es) =>
                {
                    LobbedAreaProjectile ball = null;
                    foreach (var e in es) if (e is LobbedAreaProjectile b) ball = b;
                    if (ball != null)
                    {
                        lastAt = ball.Body.Position;
                        // A burst during the chase detaches first, so whether it was
                        // still chasing is the previous frame's Tracking.
                        if (hitFrame < 0 && ball.Detonated)
                        {
                            hitFrame = f;
                            hitAt    = ball.Body.Position;
                            hitWhileChasing = prevTracking;
                        }
                        prevTracking = ball.Tracking;
                    }
                    else if (hitFrame >= 0 && goneFrame < 0) goneFrame = f;
                });

            output.WriteLine($"struck f{hitFrame} at ({hitAt.X:F0},{hitAt.Y:F0}) chasing={hitWhileChasing}, " +
                             $"gone f{goneFrame} at ({lastAt.X:F0},{lastAt.Y:F0})");
            Assert.True(hitFrame > 0, "the thrown clod should reach the wall");
            Assert.True(hitWhileChasing, "this scenario is only meaningful if the wall is hit mid-chase");
            Assert.True(goneFrame > 0 && goneFrame - hitFrame <= 3,
                        $"it should burst on the wall (struck f{hitFrame}, gone f{goneFrame})");
            // The floor top is at row 3; bursting on the wall means it never got there.
            float floorTop = 3f * Chunk.TileSize;
            Assert.True(lastAt.Y < floorTop - 1f, $"it should burst at the wall, not fall to the floor first (y={lastAt.Y:F0}, floorTop={floorTop:F0})");
        });
    }

    // The mirror: the same throw doesn't burst on the thrower it flies straight through.
    [Fact]
    public void ThrownClod_PassesThroughItsOwnThrower()
    {
        WithPeel(() =>
        {
            var hold   = new Vector2(100f, 30f);
            var script = GrabThenHold(hold, 20);
            var p = hold;
            for (int i = 0; i < 8; i++)
            {
                p += new Vector2(-300f * Dt, 0f);
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { MouseWorldPosition = p });

            float selfHurt = 0f;
            SimRunner.RunMulti(Build(script, FloatingBlock(), 100),
                onFrame: (f, ps) => selfHurt = MathF.Max(selfHurt, ps[0].Combat.DamageTaken));

            Assert.Equal(0f, selfHurt);
        });
    }

    // Bookkeeping: a released grab leaves exactly one ball and no point behind, the
    // action exits on the release frame, and nothing routes the release into another
    // Shift+LMB action.
    [Fact]
    public void Release_ExitsActionThatFrame_AndPointDies()
    {
        WithPeel(() =>
        {
            var hold   = new Vector2(100f, 30f);
            var script = GrabThenHold(hold, 20)
                .Forever(new PlayerInput { MouseWorldPosition = hold });

            var actions = new List<string>();
            int pointGoneFrame = -1, ballsWhenPointGone = -1;
            SimRunner.RunMulti(Build(script, FloatingBlock(), 70),
                onFrameEntities: (f, ps, es) =>
                {
                    actions.Add(ps[0].CurrentActionName);
                    if (f < 55 || pointGoneFrame >= 0) return;
                    int points = 0, balls = 0;
                    foreach (var e in es)
                    {
                        if (e is PullPointEntity) points++;
                        if (e is LobbedAreaProjectile) balls++;
                    }
                    if (points == 0) { pointGoneFrame = f; ballsWhenPointGone = balls; }
                });

            output.WriteLine($"point gone at f{pointGoneFrame}, balls then = {ballsWhenPointGone}");
            Assert.Equal("BlockGrabAction", actions[54]);
            Assert.NotEqual("BlockGrabAction", actions[55]);   // released at frame 55 ⇒ out that frame
            // The point outlives the release only for the chase, then dies; the ball
            // (dropped, still falling) is the one thing left of the grab.
            Assert.True(pointGoneFrame >= 55 && pointGoneFrame <= 65, $"point should die shortly after release, gone at f{pointGoneFrame}");
            Assert.Equal(1, ballsWhenPointGone);
        });
    }

    // Pull-phase directional indicator: silent while painting inside solid earth, emits a
    // subtle fading ballistic arc streak once pulling in open air under AutoThrow, and
    // matches the exact semi-implicit Euler trajectory the clod actually launches onto.
    [Fact]
    public void PullArcStreak_EmitsWhilePullingAndMatchesBreakoutTrajectory()
    {
        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            // Surface cell at (5,3) embedded in DeepGround: outward solid neighbors hold
            // it for several straining frames while the player pulls up-right into open air.
            var onFloor = new Vector2(5 * Chunk.TileSize + Chunk.TileSize * 0.5f,
                                      3 * Chunk.TileSize + Chunk.TileSize * 0.5f);
            var dir = Vector2.Normalize(new Vector2(1.5f, -1f));
            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onFloor })
                .For(12, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onFloor });
            var p = onFloor;
            for (int i = 0; i < 35; i++)
            {
                p += dir * 2.5f;
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });

            int paintingLines = -1;
            int pullingArcLines = 0;
            Vector2[] capturedCorePts = null;
            float[]   capturedCoreAlpha = null;
            Vector2   capturedVel = Vector2.Zero;
            Vector2   capturedCom = Vector2.Zero;
            bool      sawPull = false;

            SimRunner.RunMulti(Build(script, DeepGround(), 75),
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is not PullPointEntity pt || pt.IsDead || pt.PeelCount == 0) continue;
                        var t = new TelegraphList();
                        pt.Telegraph(t);

                        int lines = 0;
                        for (int i = 0; i < t.Count; i++)
                            if (t[i].Kind == TelegraphKind.Line) lines++;

                        if (pt.PeelStrain == 0f)
                        {
                            paintingLines = lines;
                        }
                        else if (!sawPull && pt.PeelStrain > 0.05f)
                        {
                            sawPull = true;
                            pullingArcLines = lines;
                            // Layout: PeelCount boxes, ArcPreviewFrames fringe lines,
                            // ArcPreviewFrames core lines, then 1 taut tether line.
                            int coreStart = pt.PeelCount + PullPointEntity.ArcPreviewFrames;
                            capturedCorePts   = new Vector2[PullPointEntity.ArcPreviewFrames + 1];
                            capturedCoreAlpha = new float[PullPointEntity.ArcPreviewFrames];
                            capturedCorePts[0] = t[coreStart].A;
                            for (int k = 0; k < PullPointEntity.ArcPreviewFrames; k++)
                            {
                                capturedCorePts[k + 1] = t[coreStart + k].B;
                                capturedCoreAlpha[k]   = t[coreStart + k].Color.A / 255f;
                            }
                            capturedCom = capturedCorePts[0];
                            capturedVel = pt.ComputeGuideArcVelocity(capturedCom, pt.PeelCount, pt.OrbType, cfg);
                        }
                    }
                });

            Assert.Equal(0, paintingLines);
            Assert.True(sawPull, "expected a straining pull frame before break-out");
            Assert.Equal(PullPointEntity.ArcPreviewFrames * 2 + 1, pullingArcLines);

            // Core streak vertices must match exact semi-implicit Euler ballistic steps
            // and curve downward under gravity while tapering smoothly in opacity.
            var simPos = capturedCom;
            var simVel = capturedVel;
            float gravY = Simulation.WorldGravityY * cfg.GrabClodGravityScale;
            for (int k = 1; k <= PullPointEntity.ArcPreviewFrames; k++)
            {
                simVel.Y += gravY * Simulation.FixedDt;
                simPos   += simVel * Simulation.FixedDt;
                Assert.Equal(simPos.X, capturedCorePts[k].X, precision: 3);
                Assert.Equal(simPos.Y, capturedCorePts[k].Y, precision: 3);
            }
            // Tail must fade noticeably dimmer than the body near the head.
            Assert.True(capturedCoreAlpha[1] > capturedCoreAlpha[^1] * 3f,
                        $"streak should fade smoothly along arc (seg1={capturedCoreAlpha[1]:F3}, last={capturedCoreAlpha[^1]:F3})");
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }

    [Fact]
    public void PullArcStreak_ShowsFullOutwardSweepArcEvenWhenCursorHeldStill()
    {
        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            var onFloor = new Vector2(5 * Chunk.TileSize + Chunk.TileSize * 0.5f,
                                      3 * Chunk.TileSize + Chunk.TileSize * 0.5f);
            var aimDir  = Vector2.Normalize(new Vector2(1.4f, -1f));
            var holdPos = onFloor + aimDir * 14f; // straining without breaking out

            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onFloor })
                .For(8,  new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onFloor })
                // Hold the cursor stationary at the aim angle so SwipeVel decays near zero.
                .Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = holdPos });

            Vector2? guideVel = null;
            Vector2? liveVel  = null;
            float    maxSwipe = MathF.Max(1f, cfg.GrabAutoThrowSwipeMaxSpeed);
            Vector2? simulatedFullSweepVel = null;

            SimRunner.RunMulti(Build(script, DeepGround(), 45),
                onFrameEntities: (f, ps, es) =>
                {
                    if (f != 36) return;
                    foreach (var e in es)
                    {
                        if (e is not PullPointEntity pt || pt.IsDead || pt.PeelCount == 0 || pt.PeelStrain <= 0.01f) continue;
                        var t = new TelegraphList();
                        pt.Telegraph(t);
                        int coreStart = pt.PeelCount + PullPointEntity.ArcPreviewFrames;
                        var com = t[coreStart].A;
                        guideVel = pt.ComputeGuideArcVelocity(com, pt.PeelCount, pt.OrbType, cfg);
                        liveVel  = pt.ComputeAutoThrowVelocity(com, pt.PeelCount, pt.OrbType, cfg);
                        // Compare against an actual outward full-speed sweep along the current pull angle.
                        var prevSwipe = pt.SwipeVel;
                        pt.SwipeVel = Vector2.Normalize(pt.TargetPos - com) * maxSwipe;
                        simulatedFullSweepVel = pt.ComputeAutoThrowVelocity(com, pt.PeelCount, pt.OrbType, cfg);
                        pt.SwipeVel = prevSwipe;
                    }
                });

            Assert.NotNull(guideVel);
            Assert.NotNull(liveVel);
            Assert.NotNull(simulatedFullSweepVel);
            // Guide arc matches sweeping away at full speed along the current pull angle,
            // strictly longer/faster than the momentary stationary-cursor release velocity.
            Assert.Equal(simulatedFullSweepVel.Value.X, guideVel.Value.X, precision: 3);
            Assert.Equal(simulatedFullSweepVel.Value.Y, guideVel.Value.Y, precision: 3);
            Assert.True(guideVel.Value.Length() > liveVel.Value.Length() * 1.15f,
                $"expected outward-sweep guide speed ({guideVel.Value.Length():F1}) > stationary live speed ({liveVel.Value.Length():F1})");
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }

    [Fact]
    public void PullArcStreak_OmittedWhenAutoThrowDisabled()
    {
        WithPeel(() =>
        {
            var onFloor = new Vector2(5 * Chunk.TileSize + Chunk.TileSize * 0.5f,
                                      3 * Chunk.TileSize + Chunk.TileSize * 0.5f);
            var dir = Vector2.Normalize(new Vector2(1.5f, -1f));
            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onFloor })
                .For(12, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onFloor });
            var p = onFloor;
            for (int i = 0; i < 35; i++)
            {
                p += dir * 2.5f;
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });

            int maxLinesDuringPull = 0;
            bool sawStrain = false;
            SimRunner.RunMulti(Build(script, DeepGround(), 75),
                onFrameEntities: (f, ps, es) =>
                {
                    foreach (var e in es)
                    {
                        if (e is not PullPointEntity pt || pt.IsDead || pt.PeelCount == 0 || pt.PeelStrain <= 0.05f)
                            continue;
                        sawStrain = true;
                        var t = new TelegraphList();
                        pt.Telegraph(t);
                        int lines = 0;
                        for (int i = 0; i < t.Count; i++)
                            if (t[i].Kind == TelegraphKind.Line) lines++;
                        maxLinesDuringPull = Math.Max(maxLinesDuringPull, lines);
                    }
                });

            Assert.True(sawStrain);
            Assert.Equal(1, maxLinesDuringPull);   // only the taut tether, no arc streak
        });
    }
}
