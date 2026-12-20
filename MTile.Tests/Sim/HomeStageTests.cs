using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// The "home" adventure hub (Stages/HomeStage.cs, Levels/home.json): the level loads, the
// spawn is valid, the lake/trees/cave are where the map says, every door stands on ground
// and is reachable from spawn. Class name matches the "Terrain" term (terrain group) and
// "HomeStage" (simcore group).
public class HomeStageTerrainTests
{
    private readonly ITestOutputHelper _out;
    public HomeStageTerrainTests(ITestOutputHelper output) => _out = output;

    internal static Simulation NewHome() => NewSim(Stages.HomeStageName);

    // The test host has no title container, so level files are read from the source
    // Levels/ by rooted path (as GardenStageWorldTests does); code-built stages pass through.
    internal static Simulation NewSim(string name)
    {
        var reg = Stages.Get(name);
        var stage = new Stage {
            Name = reg.Name, Terrain = reg.Terrain, PlayerSpawn = reg.PlayerSpawn, SecondSpawn = reg.SecondSpawn,
            Populate = reg.Populate, Solo = reg.Solo, Coop = reg.Coop, Versus = reg.Versus, VoidY = reg.VoidY,
            TerrainConfig = reg.TerrainConfig == null || System.IO.Path.IsPathRooted(reg.TerrainConfig)
                ? reg.TerrainConfig : System.IO.Path.Combine(LevelsDir(), reg.TerrainConfig),
        };
        return new Simulation(new GameConfig { SpawnSecondPlayer = false }, stage);
    }

    private static string LevelsDir()
    {
        for (var d = System.IO.Directory.GetCurrentDirectory(); d != null; d = System.IO.Path.GetDirectoryName(d))
        {
            string c = System.IO.Path.Combine(d, "Levels");
            if (System.IO.File.Exists(System.IO.Path.Combine(c, "home.json"))) return c;
        }
        throw new System.IO.DirectoryNotFoundException("Levels/home.json");
    }

    // Water counts as a surface here: the player swims across the lake rather than
    // walking its bed, which the jump-graph below cannot model.
    internal static bool SolidForReach(ChunkMap c, int x, int y)
        => c.GetCellState(x, y) == TileState.Solid || c.GetCellFluid(x, y) != Fluid.None;

    internal static Point SpawnCell(Simulation sim)
        => new((int)MathF.Floor(sim.Player.Body.Position.X / Chunk.TileSize),
               (int)MathF.Floor(sim.Player.Body.Position.Y / Chunk.TileSize));

    [Fact]
    public void Loads_AndDumpsAsciiMap()
    {
        var sim = NewHome();
        var c = sim.Chunks;
        var marks = new Dictionary<Point, char>();
        for (int i = 0; i < Stages.HomePortals.Length; i++)
        {
            var p = Stages.HomePortals[i];
            for (int x = p.X; x < p.X + StagePortal.DoorWidth; x++)
                for (int y = p.Y; y < p.Y + StagePortal.DoorHeight; y++)
                    marks[new Point(x, y)] = (char)('1' + i);
        }
        var sp = SpawnCell(sim);
        marks[sp] = '@';
        var sb = new StringBuilder();
        for (int y = -34; y <= 9; y++)
        {
            sb.Append($"{y,4} ");
            for (int x = -48; x < 64; x++)
            {
                if (marks.TryGetValue(new Point(x, y), out char m)) { sb.Append(m); continue; }
                if (c.GetCellFluid(x, y) != Fluid.None) { sb.Append('~'); continue; }
                if (c.GetCellState(x, y) == TileState.Solid)
                {
                    var t = c.GetCellType(x, y);
                    sb.Append(t switch { TileType.Hardened => 'H', TileType.Dirt => 'D', TileType.Sand => 'S',
                                         TileType.Gravel => 'G', _ => 'X' });
                    continue;
                }
                if (c.GetCellState(x, y, TileZLayer.Foreground) == TileState.Solid) { sb.Append('L'); continue; }
                if (c.GetCellState(x, y, TileZLayer.Background) == TileState.Solid) { sb.Append('W'); continue; }
                sb.Append('.');
            }
            sb.Append('\n');
        }
        _out.WriteLine(sb.ToString());
        Assert.Equal(TileType.Hardened, c.GetCellType(-48, -20));
        Assert.Equal(TileType.Hardened, c.GetCellType(63, -20));
    }

    [Fact]
    public void Spawn_IsOnGround_NotInTiles()
    {
        var sim = NewHome();
        Assert.Empty(TileQuery.SolidTilesInRect(sim.Chunks, sim.Player.Body.Bounds));
        for (int i = 0; i < 90; i++) sim.Step(default);
        Assert.True(sim.Player.IsAlive);
        Assert.True(sim.Player.IsGrounded, "player should settle onto the spawn meadow");
        var cell = SpawnCell(sim);
        Assert.InRange(cell.X, Stages.HomeSpawnX - 2, Stages.HomeSpawnX + 2);
        Assert.Empty(TileQuery.SolidTilesInRect(sim.Chunks, sim.Player.Body.Bounds));
    }

    [Fact]
    public void Lake_Trees_Cave_AreWhereTheMapSaysTheyAre()
    {
        var c = NewHome().Chunks;
        // Lake: source water x 46..54, rows 0..6, under the cliff's sheer east face (x 44).
        for (int x = 46; x <= 54; x++)
            for (int y = 0; y <= 6; y++)
                Assert.True(Fluid.IsWater(c.GetCellFluid(x, y)), $"water expected at ({x},{y})");
        Assert.Equal(TileState.Solid, c.GetCellState(44, -20));
        Assert.Equal(TileState.Empty, c.GetCellState(45, -20));
        // Trees: back-layer trunks, front-layer leaves, mid plane left open to walk through.
        int trunks = 0, leaves = 0;
        for (int x = -45; x < 20; x++)
            for (int y = -16; y < 0; y++)
            {
                if (c.GetCellType(x, y, TileZLayer.Background) == TileType.Wood
                    && c.GetCellState(x, y, TileZLayer.Background) == TileState.Solid) trunks++;
                if (c.GetCellState(x, y, TileZLayer.Foreground) == TileState.Solid) leaves++;
            }
        Assert.True(trunks >= 30, $"trunks {trunks}");
        Assert.True(leaves >= 100, $"leaves {leaves}");
        // Cave: an open chamber under solid rock (roofed: the cliff stands over it).
        for (int x = 26; x <= 37; x++)
        {
            Assert.Equal(TileState.Empty, c.GetCellState(x, -2));
            Assert.Equal(TileState.Solid, c.GetCellState(x, 1));
            Assert.Equal(TileState.Solid, c.GetCellState(x, -10));
        }
    }

    [Fact]
    public void EveryDoor_IsOpenAir_OnGround_AndPointsAtARealStage()
    {
        var sim = NewHome();
        var c = sim.Chunks;
        var portals = sim.Entities.OfType<StagePortal>().ToList();
        Assert.Equal(Stages.HomePortals.Length, portals.Count);
        foreach (var p in Stages.HomePortals)
        {
            for (int x = p.X; x < p.X + StagePortal.DoorWidth; x++)
            {
                for (int y = p.Y; y < p.Y + StagePortal.DoorHeight; y++)
                {
                    Assert.NotEqual(TileState.Solid, c.GetCellState(x, y));
                    Assert.Equal(Fluid.None, c.GetCellFluid(x, y));
                }
                Assert.Equal(TileState.Solid, c.GetCellState(x, p.Y + StagePortal.DoorHeight));
            }
            var e = Assert.Single(portals, q => q.Cell == new Point(p.X, p.Y));
            Assert.Equal(p.Destination, e.Destination);
            if (p.Destination != null) Assert.True(Stages.Exists(p.Destination), p.Destination);
        }
        Assert.Contains(Stages.HomePortals, p => p.Destination == null);   // the spare slot
        Assert.Contains(Stages.HomePortals, p => p.Destination == "bird_cliff");
    }

    [Fact]
    public void EveryDoor_IsReachableFromSpawn_BirdCliffByClimbing()
    {
        var sim = NewHome();
        var c = sim.Chunks;
        var bounds = new Rectangle(-45, -47, 106, 87);
        var reach = DepthsLayout.Reach((x, y) => SolidForReach(c, x, y), SpawnCell(sim), bounds);
        Assert.NotEmpty(reach);
        foreach (var p in Stages.HomePortals)
        {
            int floorStand = p.Y + StagePortal.DoorHeight - 1;
            bool ok = Enumerable.Range(p.X, StagePortal.DoorWidth).Any(x => reach.Contains(new Point(x, floorStand)));
            Assert.True(ok, $"door to {p.Destination ?? "(sealed)"} at ({p.X},{p.Y}) is not reachable");
        }
        // bird_cliff's door sits on the highest ground in the stage, well above the meadow,
        // and the cliff top is only reachable by climbing its ledges (no other high ground).
        var bird = Stages.HomePortals.Single(p => p.Destination == "bird_cliff");
        int birdFloor = bird.Y + StagePortal.DoorHeight;
        Assert.True(birdFloor <= -20, "bird_cliff door should be at the top of the cliff");
        Assert.DoesNotContain(reach, s => s.Y < birdFloor - 1);
    }
}

// Stage travel at the request level, in a real Simulation: stepping into a door raises
// OnStageTravel with its destination, and the return door placed on the arrival stage
// raises "home". Class name matches "HomeStage" (simcore group).
public class HomeStageTravelTests
{
    private static List<string> Listen(Simulation sim)
    {
        var got = new List<string>();
        sim.OnStageTravel += d => got.Add(d);
        return got;
    }

    private static void Put(Simulation sim, Point doorCell)
    {
        float x = (doorCell.X + StagePortal.DoorWidth * 0.5f) * Chunk.TileSize;
        float y = (doorCell.Y + StagePortal.DoorHeight) * Chunk.TileSize - PlayerCharacter.StandingHeight * 0.5f - 1f;
        sim.Player.Body.Position = new Vector2(x, y);
        sim.Player.Body.Velocity = Vector2.Zero;
    }

    [Fact]
    public void SteppingIntoEachDoor_RequestsItsStage_SealedDoorDoesNothing()
    {
        foreach (var p in Stages.HomePortals)
        {
            var sim = HomeStageTerrainTests.NewHome();
            var got = Listen(sim);
            for (int i = 0; i < StagePortal.ArmFrames + 2; i++) sim.Step(default);
            Assert.Empty(got);
            Put(sim, new Point(p.X, p.Y));
            for (int i = 0; i < 10; i++) sim.Step(default);
            if (p.Destination == null) Assert.Empty(got);
            else Assert.Equal(new[] { p.Destination }, got);   // once, not every frame inside
        }
    }

    [Fact]
    public void WalkingLeftFromSpawn_EntersTheTutorialDoor()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        for (int i = 0; i < 900 && got.Count == 0; i++) sim.Step(new PlayerInput { Left = true });
        Assert.Equal(new[] { "tutorial" }, got);
    }

    [Fact]
    public void WalkingRightFromSpawn_OverTheRise_EntersTheForestDoor()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        for (int i = 0; i < 900 && got.Count == 0; i++) sim.Step(new PlayerInput { Right = true });
        Assert.Equal(new[] { "forest" }, got);
    }

    // From the meadow past the forest door: over the boulder, down through the cave mouth
    // and the tunnel into the chamber, where the first door is the gauntlet's.
    [Fact]
    public void WalkingRight_ThroughTheCaveMouth_EntersTheGauntletDoor()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        StandAt(sim, 13, 0);
        for (int i = 0; i < 900 && got.Count == 0; i++) sim.Step(new PlayerInput { Right = true });
        Assert.Equal(new[] { "gauntlet" }, got);
    }

    // The cliff in a real Simulation: hold right and keep jumping from the foot of the
    // ledges; the player climbs to the plateau and walks into the bird_cliff door.
    [Fact]
    public void ClimbingTheCliffLedges_EntersTheBirdCliffDoor()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        StandAt(sim, 15, 0);
        for (int i = 0; i < 60; i++) sim.Step(default);
        for (int i = 0; i < 1800 && got.Count == 0; i++)
            sim.Step(new PlayerInput { Right = true, Space = (i % 40) < 20 });
        Assert.Equal(new[] { "bird_cliff" }, got);
    }

    private static void StandAt(Simulation sim, int tx, int floorRow)
    {
        sim.Player.Body.Position = new Vector2((tx + 0.5f) * Chunk.TileSize,
                                               floorRow * Chunk.TileSize - PlayerCharacter.StandingHeight * 0.5f - 1f);
        sim.Player.Body.Velocity = Vector2.Zero;
    }

    [Theory]
    [InlineData("bird_cliff")]
    [InlineData("tutorial")]
    [InlineData("gauntlet")]
    [InlineData("training")]
    [InlineData("forest")]
    [InlineData("adventure")]
    public void ArrivalStage_ReturnDoor_RequestsHome_AndDoesNotBounceOnArrival(string stage)
    {
        // Round trip at the request level: home's door asked for `stage`; the host builds
        // it and places the return door (what Game1.LoadStage does after a trip).
        var sim = HomeStageTerrainTests.NewSim(stage);
        var door = StagePortal.PlaceReturn(sim, Stages.HomeStageName);
        var got = Listen(sim);
        for (int i = 0; i < 120; i++) sim.Step(default);
        Assert.Empty(got);                                      // idling at spawn never sends you back
        Assert.Empty(TileQuery.SolidTilesInRect(sim.Chunks, door.Region));
        Put(sim, door.Cell);
        for (int i = 0; i < 10; i++) sim.Step(default);
        Assert.Equal(new[] { Stages.HomeStageName }, got);
    }

    [Fact]
    public void Portal_SurvivesSnapshotRestore()
    {
        var sim = HomeStageTerrainTests.NewHome();
        for (int i = 0; i < StagePortal.ArmFrames + 2; i++) sim.Step(default);
        var snap = sim.Snapshot();
        var bird = Stages.HomePortals.Single(p => p.Destination == "bird_cliff");
        Put(sim, new Point(bird.X, bird.Y));
        for (int i = 0; i < 5; i++) sim.Step(default);
        sim.Restore(snap);
        var got = Listen(sim);
        Put(sim, new Point(bird.X, bird.Y));
        for (int i = 0; i < 5; i++) sim.Step(default);
        Assert.Equal(new[] { "bird_cliff" }, got);
        Assert.Contains(sim.Entities.OfType<StagePortal>(), p => p.Destination == "bird_cliff" && p.TimesFired == 1);
    }
}
