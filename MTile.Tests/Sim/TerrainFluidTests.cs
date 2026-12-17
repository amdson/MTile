using System;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Rules of the Minecraft-style water (World/Fluids.cs) and the forest_lake test stage
// (World/WorldGenerator.Lake.cs). Rules only — no physics feel numbers.
public class TerrainFluidTests
{
    private readonly ITestOutputHelper _out;
    public TerrainFluidTests(ITestOutputHelper o) => _out = o;

    private static void Settle(ChunkMap c, int frames = 400)
    {
        for (int i = 0; i < frames; i++) c.TickSprouts(Simulation.FixedDt);
    }

    // A wide open room with a floor: 40 columns, floor at row 10.
    private static ChunkMap Room()
    {
        var sb = new StringBuilder();
        for (int y = 0; y < 10; y++) sb.Append(new string('.', 40)).Append('\n');
        sb.Append(new string('X', 40)).Append('\n');
        return AsciiTerrain.FromAscii(sb.ToString());
    }

    [Fact]
    public void Source_OnAFloor_SpreadsSevenCellsEachWay_AndSettles()
    {
        var c = Room();
        Assert.True(c.SetCellFluid(20, 9, Fluid.SourceCell));
        Settle(c);
        for (int d = 1; d <= 7; d++)
        {
            Assert.Equal(Fluid.MaxStrength - d, Fluid.Strength(c.GetCellFluid(20 + d, 9)));
            Assert.Equal(Fluid.MaxStrength - d, Fluid.Strength(c.GetCellFluid(20 - d, 9)));
        }
        Assert.Equal(Fluid.None, c.GetCellFluid(28, 9));
        Assert.Equal(Fluid.None, c.GetCellFluid(12, 9));
        Assert.Equal(Fluid.None, c.GetCellFluid(20, 8));
        Assert.Equal(0, c.Fluids.ActiveCount);
    }

    [Fact]
    public void RemovingTheSource_DriesTheFlow()
    {
        var c = Room();
        c.SetCellFluid(20, 9, Fluid.SourceCell);
        Settle(c);
        c.SetCellFluid(20, 9, Fluid.None);
        Settle(c);
        for (int x = 0; x < 40; x++) Assert.Equal(Fluid.None, c.GetCellFluid(x, 9));
        Assert.Equal(0, c.Fluids.ActiveCount);
    }

    [Fact]
    public void Source_InMidAir_FallsOneWide_ThenSpreadsFromTheLanding()
    {
        var c = Room();
        c.SetCellFluid(20, 3, Fluid.SourceCell);
        Settle(c);
        for (int y = 4; y <= 9; y++) Assert.True(Fluid.IsFalling(c.GetCellFluid(20, y)));
        // Minecraft rule: a source in mid-air falls 1-wide (no sideways spread until it lands).
        Assert.Equal(Fluid.None, c.GetCellFluid(21, 3));
        Assert.Equal(Fluid.None, c.GetCellFluid(19, 3));
        Assert.Equal(Fluid.None, c.GetCellFluid(21, 6));
        // The landing cell (20, 9) hands on a fresh 7 both ways.
        Assert.Equal(7, Fluid.Strength(c.GetCellFluid(21, 9)));
        Assert.Equal(1, Fluid.Strength(c.GetCellFluid(27, 9)));
        Assert.Equal(Fluid.None, c.GetCellFluid(28, 9));
        Assert.Equal(7, Fluid.Strength(c.GetCellFluid(19, 9)));
        Assert.Equal(1, Fluid.Strength(c.GetCellFluid(13, 9)));
        Assert.Equal(Fluid.None, c.GetCellFluid(12, 9));
    }

    [Fact]
    public void Source_NearADropOff_FlowsOnlyTowardTheCloserDrop()
    {
        // Floor with a cliff drop starting at x=23 (3 cells right of x=20).
        var c = Room();
        for (int x = 23; x < 40; x++) c.EditorSetCell(x, 10, TileState.Empty, TileType.Stone);
        c.SetCellFluid(20, 9, Fluid.SourceCell);
        Settle(c);

        // Flows right toward the drop and falls off x=23.
        Assert.Equal(7, Fluid.Strength(c.GetCellFluid(21, 9)));
        Assert.Equal(6, Fluid.Strength(c.GetCellFluid(22, 9)));
        Assert.Equal(5, Fluid.Strength(c.GetCellFluid(23, 9)));
        Assert.True(Fluid.IsFalling(c.GetCellFluid(23, 10)));
        // Does NOT spill to the left because the right drop is within SlopeSearchDistance.
        Assert.Equal(Fluid.None, c.GetCellFluid(19, 9));
        Assert.Equal(0, c.Fluids.ActiveCount);
    }

    [Fact]
    public void BreakingFloor_WithinSlopeRange_RedirectsExistingFlow()
    {
        var c = Room();
        c.SetCellFluid(20, 9, Fluid.SourceCell);
        Settle(c);
        Assert.Equal(7, Fluid.Strength(c.GetCellFluid(19, 9)));

        // Dig a pit 2 cells to the right of the source: left stream must drain cleanly.
        c.EditorSetCell(22, 10, TileState.Empty, TileType.Stone);
        Settle(c);
        Assert.Equal(Fluid.None, c.GetCellFluid(19, 9));
        Assert.Equal(7, Fluid.Strength(c.GetCellFluid(21, 9)));
        Assert.Equal(6, Fluid.Strength(c.GetCellFluid(22, 9)));
        Assert.True(Fluid.IsFalling(c.GetCellFluid(22, 10)));
        Assert.Equal(0, c.Fluids.ActiveCount);
    }

    [Fact]
    public void LakeRimBreach_SpillsOutOfSourcePool()
    {
        // 2-deep lake held in by solid banks at x=15 and x=24.
        var sb = new StringBuilder();
        for (int y = 0; y < 8; y++) sb.Append(new string('.', 40)).Append('\n');
        for (int y = 8; y < 10; y++) sb.Append(new string('X', 16)).Append(new string('~', 8)).Append(new string('X', 16)).Append('\n');
        sb.Append(new string('X', 40)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());
        Settle(c);

        // Break the left bank at row 8 (surface row sits on source row 9).
        for (int x = 10; x <= 15; x++) c.EditorSetCell(x, 8, TileState.Empty, TileType.Stone);
        Settle(c);

        Assert.Equal(7, Fluid.Strength(c.GetCellFluid(15, 8)));
        Assert.Equal(6, Fluid.Strength(c.GetCellFluid(14, 8)));
        Assert.Equal(0, c.Fluids.ActiveCount);
    }

    [Fact]
    public void DrainingFlow_DecaysMonotonicallyWithoutOscillation()
    {
        var c = Room();
        c.SetCellFluid(20, 9, Fluid.SourceCell);
        Settle(c);
        c.SetCellFluid(20, 9, Fluid.None);

        var prev = new int[40];
        for (int x = 0; x < 40; x++) prev[x] = Fluid.Strength(c.GetCellFluid(x, 9));

        for (int i = 0; i < 120; i++)
        {
            c.TickSprouts(Simulation.FixedDt);
            for (int x = 0; x < 40; x++)
            {
                int cur = Fluid.Strength(c.GetCellFluid(x, 9));
                // Every flowing cell (x != 20) decays strictly monotonically without
                // checkerboard oscillation; the scooped source cell (x == 20) briefly
                // backfills once from its 7-strength neighbours before draining with them.
                if (x != 20 || i > Fluids.StepFrames)
                    Assert.True(cur <= prev[x], $"Cell x={x} bounced UP from {prev[x]} to {cur} on frame {i}");
                prev[x] = cur;
            }
        }
        for (int x = 0; x < 40; x++) Assert.Equal(0, prev[x]);
    }

    [Fact]
    public void FlowVector_PointsDownstream_AndDownWaterfalls_AndZeroInCalmLake()
    {
        var c = Room();
        // Calm 3-wide source pool on the left.
        for (int x = 5; x <= 7; x++) c.SetCellFluid(x, 9, Fluid.SourceCell);
        c.EditorSetCell(4, 9, TileState.Solid, TileType.Stone);
        c.EditorSetCell(8, 9, TileState.Solid, TileType.Stone);
        // Single source on the right spreading freely.
        c.SetCellFluid(20, 9, Fluid.SourceCell);
        // Mid-air source falling.
        c.SetCellFluid(32, 3, Fluid.SourceCell);
        Settle(c);

        Assert.Equal(Vector2.Zero, Fluid.GetFlow(c, 6, 9));
        Assert.True(Fluid.GetFlow(c, 22, 9).X > 0.9f);
        Assert.True(Fluid.GetFlow(c, 18, 9).X < -0.9f);
        Assert.True(Fluid.GetFlow(c, 32, 6).Y > 0.9f);
    }

    [Fact]
    public void StageSaver_RoundTripsWaterSources_AndDropsFlowingCells()
    {
        var c = Room();
        c.SetCellFluid(20, 9, Fluid.SourceCell);
        Settle(c);

        // Source saves as '~', flowing cell saves as '.'.
        Assert.True(c.TryGet(new Point(1, 0), out var ch));
        Assert.Equal('~', StageSaver.TileChar(in ch.Tiles[4, 9]));
        Assert.Equal('.', StageSaver.TileChar(in ch.Tiles[5, 9]));

        string dir = Path.Combine(Path.GetTempPath(), "mtile_fluid_save_" + Guid.NewGuid().ToString("N"));
        try
        {
            var sim = new Simulation(new GameConfig { SpawnSecondPlayer = false }, new Stage
            {
                Name = "water_save_test",
                PlayerSpawn = new Vector2(20 * Chunk.TileSize + 8, 7 * Chunk.TileSize),
                Populate = _ => { },
            });
            // Place a water-only chunk (no solid tiles in chunk (0, 0) at all).
            sim.Chunks.EditorSetFluid(5, 5, Fluid.SourceCell);
            string saved = StageSaver.Save(sim, chunkRadius: 1, dir);

            var reg = Stages.Get(saved);
            var reloaded = new Simulation(new GameConfig { SpawnSecondPlayer = false }, reg);
            Assert.True(Fluid.IsSource(reloaded.Chunks.GetCellFluid(5, 5)));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    // ── Water physics & swimming movement ─────────────────────────────────────
    private static ChunkMap PoolMap(int width = 12, int depth = 6)
    {
        // 40 cols wide: 6 air rows above the pool (rows 0..5), pool rows 6..(6+depth-1), solid bed below.
        int poolX0 = 14, poolX1 = poolX0 + width - 1;
        var sb = new StringBuilder();
        for (int y = 0; y < 6; y++) sb.Append(new string('.', 40)).Append('\n');
        for (int y = 6; y < 6 + depth; y++)
        {
            for (int x = 0; x < 40; x++)
                sb.Append(x >= poolX0 && x <= poolX1 ? '~' : 'X');
            sb.Append('\n');
        }
        sb.Append(new string('X', 40)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());
        Settle(c, 40);
        return c;
    }

    [Fact]
    public void IdlePlayerInLake_HoversWithNeutralBuoyancy()
    {
        var terrain = PoolMap(width: 12, depth: 6);
        float startX = 20 * Chunk.TileSize + 8f;
        float startY = 9 * Chunk.TileSize;   // fully under, well clear of the bed

        var frames = SimRunner.Run(new SimConfig
        {
            Terrain       = terrain,
            StartPosition = new Vector2(startX, startY),
            Frames        = 240,
            Script        = InputScript.Always(default),
        });

        // Swims, and neither sinks to the bed nor floats up to the surface.
        Assert.All(frames, f => Assert.Equal(nameof(SwimmingState), f.State));
        Assert.True(MathF.Abs(frames[^1].Y - startY) < 1f, $"Expected a hover, startY={startY} endY={frames[^1].Y}");
    }

    [Fact]
    public void HoldingUpInLake_SwimsUpward_AndTreadsAtSurface()
    {
        var terrain = PoolMap(width: 12, depth: 6);
        float startX = 20 * Chunk.TileSize + 8f;
        float startY = 10.5f * Chunk.TileSize;    // deep underwater near bed
        float surfaceY = 6 * Chunk.TileSize + (Chunk.TileSize - Fluid.SurfaceMaxPx);

        var frames = SimRunner.Run(new SimConfig
        {
            Terrain       = terrain,
            StartPosition = new Vector2(startX, startY),
            Frames        = 300,
            Script        = InputScript.Always(new PlayerInput { Up = true }),
        });

        // Swims up to the waterline and treads there without leaving the water.
        Assert.All(frames, f => Assert.Equal(nameof(SwimmingState), f.State));
        float endY = frames[^1].Y;
        Assert.True(endY < startY - 3 * Chunk.TileSize, $"Expected upward swim, startY={startY} endY={endY}");
        Assert.True(MathF.Abs(endY - surfaceY) < Chunk.TileSize * 1.2f,
            $"Expected smooth treading near surfaceY={surfaceY}, got endY={endY}");
        float yMin = float.MaxValue, yMax = float.MinValue;
        for (int i = frames.Length - 60; i < frames.Length; i++)
        { yMin = MathF.Min(yMin, frames[i].Y); yMax = MathF.Max(yMax, frames[i].Y); }
        Assert.True(yMax - yMin < 1f, $"Expected a steady tread, Y ranged {yMin}..{yMax}");
    }

    [Fact]
    public void HeldBankHop_FromAnIdleSurfaceFloat_LandsOnTheBank()
    {
        var terrain = PoolMap(width: 12, depth: 6);
        // Right bank starts at col 26, its top is row 6. Start deep beside it, swim up,
        // let go and float, then hold Space + Right.
        float startX = 25 * Chunk.TileSize + 8f;
        float startY = 9 * Chunk.TileSize;

        var frames = SimRunner.Run(new SimConfig
        {
            Terrain       = terrain,
            StartPosition = new Vector2(startX, startY),
            Frames        = 600,
            Script        = new InputScript()
                .For(250, new PlayerInput { Up = true })
                .Then(default).For(200)
                .Then(new PlayerInput { Right = true, Space = true }).For(999),
        });

        Assert.Equal(nameof(SwimmingState), frames[449].State);
        Assert.Equal(nameof(WaterJumpState), frames[450].State);
        float bankX = 26 * Chunk.TileSize;
        Assert.Contains(frames, f => f.X >= bankX && f.State == nameof(StandingState));
    }

    [Fact]
    public void FlowingStream_PushesIdleBodyDownstream()
    {
        var c = Room();
        c.EditorSetCell(19, 9, TileState.Solid, TileType.Stone);
        c.SetCellFluid(20, 9, Fluid.SourceCell);
        Settle(c);

        var body = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(),
            new Vector2(22 * Chunk.TileSize + 8f, 9 * Chunk.TileSize + 8f));
        float startX = body.Position.X;
        var list = new System.Collections.Generic.List<PhysicsBody> { body };
        for (int i = 0; i < 90; i++)
        {
            FluidForces.Apply(list, c, Simulation.FixedDt, Simulation.Gravity);
            LaunchSystem.StepSwept(list, c, Simulation.FixedDt, Simulation.Gravity);
        }

        Assert.True(body.Position.X > startX + Chunk.TileSize,
            $"Expected downstream drift, startX={startX} endX={body.Position.X}");
    }

    [Fact]
    public void Waterfall_PushesDownward_YetHoldingUpClimbsIt()
    {
        // Tall vertical waterfall column at x=20 from y=1..14 into floor at y=15.
        var sb = new StringBuilder();
        for (int y = 0; y < 15; y++) sb.Append(new string('.', 40)).Append('\n');
        sb.Append(new string('X', 40)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());
        c.SetCellFluid(20, 1, Fluid.SourceCell);
        Settle(c);

        float x = 20 * Chunk.TileSize + 8f;
        float startY = 12 * Chunk.TileSize;

        var idleFrames = SimRunner.Run(new SimConfig
        {
            Terrain       = c,
            StartPosition = new Vector2(x, startY),
            Frames        = 45,
            Script        = InputScript.Always(default),
        });
        Assert.True(idleFrames[^1].Y > startY + Chunk.TileSize, "Idle body should be pushed down by waterfall");

        var climbFrames = SimRunner.Run(new SimConfig
        {
            Terrain       = c,
            StartPosition = new Vector2(x, startY),
            Frames        = 180,
            Script        = InputScript.Always(new PlayerInput { Up = true }),
        });
        Assert.True(climbFrames[^1].Y < startY - 3 * Chunk.TileSize,
            $"Holding Up should climb waterfall: startY={startY} endY={climbFrames[^1].Y}");
    }

    [Fact]
    public void FallingIntoShallowWater_BreaksFallWithZeroCrushDamage()
    {
        // Tall drop (30 tiles) into a 1-tile-deep water pool on row 32, floor on row 33.
        var sb = new StringBuilder();
        for (int y = 0; y < 32; y++) sb.Append(new string('.', 40)).Append('\n');
        sb.Append(new string('X', 15)).Append(new string('~', 10)).Append(new string('X', 15)).Append('\n');
        sb.Append(new string('X', 40)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());
        Settle(c, 40);

        var player = new PlayerCharacter(new Vector2(20 * Chunk.TileSize + 8f, 2 * Chunk.TileSize));
        var ctrl = new Controller();
        var hitboxes = new HitboxWorld();
        var hurtboxes = new HurtboxWorld();
        var bodies = new System.Collections.Generic.List<PhysicsBody> { player.Body };

        float peakFallSpeed = 0f;
        for (int i = 0; i < 180; i++)
        {
            ctrl.InjectInput(default);
            c.TickSprouts(Simulation.FixedDt);
            player.Update(ctrl, c, hitboxes, hurtboxes, Simulation.FixedDt);
            peakFallSpeed = MathF.Max(peakFallSpeed, player.Body.Velocity.Y);
            FluidForces.Apply(bodies, c, Simulation.FixedDt, Simulation.Gravity);
            LaunchSystem.StepSwept(bodies, c, Simulation.FixedDt, Simulation.Gravity);
        }

        Assert.True(peakFallSpeed > 450f, $"Test must drop fast enough to cause dry crush damage, peak={peakFallSpeed}");
        Assert.Equal(player.MaxHealth, player.Health);
    }

    [Fact]
    public void ProjectileInWater_SlowsDownWithoutFloatingUpward()
    {
        var terrain = PoolMap(width: 12, depth: 6);
        var body = new PhysicsBody(Polygon.CreateRegular(4f, 6),
            new Vector2(18 * Chunk.TileSize, 9 * Chunk.TileSize))
        {
            Velocity      = new Vector2(200f, 0f),
            FluidResponse = FluidResponse.Projectile,
        };
        var list = new System.Collections.Generic.List<PhysicsBody> { body };
        for (int i = 0; i < 20; i++)
        {
            FluidForces.Apply(list, terrain, Simulation.FixedDt, Simulation.Gravity);
            LaunchSystem.StepSwept(list, terrain, Simulation.FixedDt, Simulation.Gravity);
        }

        Assert.True(body.Velocity.X < 150f, $"Projectile should experience water drag, vx={body.Velocity.X}");
        Assert.True(body.Velocity.Y > 0f, $"Projectile should sink under gravity, not float upward, vy={body.Velocity.Y}");
    }

    [Fact]
    public void ABlock_DisplacesWater_AndAGapBetweenSources_Heals()
    {
        var c = Room();
        for (int x = 18; x <= 22; x++) c.SetCellFluid(x, 9, Fluid.SourceCell);
        Settle(c);
        c.EditorSetCell(20, 9, TileState.Solid, TileType.Stone);
        Assert.Equal(Fluid.None, c.GetCellFluid(20, 9));
        Settle(c);
        c.EditorSetCell(20, 9, TileState.Empty, TileType.Stone);
        Settle(c);
        Assert.True(Fluid.IsSource(c.GetCellFluid(20, 9)));
    }

    [Fact]
    public void FluidWrites_RollBackThroughTheJournal()
    {
        var c = Room();
        c.RecomputeTerrainHash();
        c.SetCellFluid(20, 3, Fluid.SourceCell);
        for (int i = 0; i < 20; i++) c.TickSprouts(Simulation.FixedDt);
        var snap = c.CaptureTerrain();
        ulong mid = c.ChecksumTerrain();
        Settle(c);
        ulong end = c.ChecksumTerrain();
        Assert.NotEqual(mid, end);
        c.RestoreTerrain(snap);
        Assert.Equal(mid, c.ChecksumTerrain());
        Settle(c);
        Assert.Equal(end, c.ChecksumTerrain());
    }

    // ── forest_lake stage ─────────────────────────────────────────────────────
    private static Simulation LoadLake()
    {
        string levels = null;
        for (var d = Directory.GetCurrentDirectory(); d != null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Levels", "forest_lake.json"))) { levels = Path.Combine(d, "Levels"); break; }
        Assert.NotNull(levels);
        var reg = Stages.Get("forest_lake");
        Assert.Equal("forest_lake", reg.Name);
        return new Simulation(new GameConfig { SpawnSecondPlayer = false }, new Stage
        {
            Name = reg.Name, TerrainConfig = Path.Combine(levels, reg.TerrainConfig),
            PlayerSpawn = reg.PlayerSpawn, Populate = reg.Populate,
        });
    }

    [Fact]
    public void ForestLake_HasALake_AndAWaterfallThatReachesIt()
    {
        var sim = LoadLake();
        var gen = Assert.IsType<WorldGenerator>(sim.Chunks.Generator);
        var cfg = gen.Config;
        Assert.True(cfg.LakeFeature);
        for (int i = 0; i < 600; i++) sim.Step(default(PlayerInput));

        var c = sim.Chunks;
        int water = gen.SurfaceY(cfg.LakeX - 1) + 1;
        int x1 = cfg.LakeX + cfg.LakeWidth - 1;

        // Dump the feature for eyeballing: # block, S source, | falling, digits = strength.
        var sb = new StringBuilder();
        for (int y = water - cfg.LakeFallHeight - 6; y <= water + cfg.LakeDepth + 3; y++)
        {
            for (int x = cfg.SpringX - 10; x <= x1 + 30; x++)
            {
                byte f = c.GetCellFluid(x, y);
                sb.Append(c.IsSolidCell(x, y) ? '#' : f == 0 ? '.' : Fluid.IsSource(f) ? 'S'
                          : Fluid.IsFalling(f) ? '|' : (char)('0' + Fluid.Strength(f)));
            }
            sb.Append('\n');
        }
        _out.WriteLine(sb.ToString());

        // The lake: source water across the whole surface row, held in by its rim.
        for (int x = cfg.LakeX; x <= x1; x++) Assert.True(Fluid.IsSource(c.GetCellFluid(x, water)));
        Assert.Equal(Fluid.None, c.GetCellFluid(cfg.LakeX - 2, water - 1));
        // The waterfall: a falling column down the last lake column, from the cliff top to the surface.
        for (int y = water - cfg.LakeFallHeight; y < water; y++)
            Assert.True(Fluid.IsFalling(c.GetCellFluid(x1, y)), $"no falling water at y={y}");
        // It does not flood the air over the lake.
        Assert.Equal(Fluid.None, c.GetCellFluid(x1 - 2, water - 1));
        // And everything has come to rest.
        Assert.Equal(0, c.Fluids.ActiveCount);
    }

    [Fact]
    public void ForestLake_StepsDeterministically_AcrossASnapshotRestore()
    {
        var sim = LoadLake();
        for (int i = 0; i < 10; i++) sim.Step(default(PlayerInput));
        var snap = sim.Snapshot();
        for (int i = 0; i < 120; i++) sim.Step(default(PlayerInput));
        ulong a = sim.Checksum();
        sim.Restore(snap);
        for (int i = 0; i < 120; i++) sim.Step(default(PlayerInput));
        Assert.Equal(a, sim.Checksum());
    }
}
