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

// Stage travel at the request level, in a real Simulation: standing in a door and pressing
// Up plays EnterDoorAction and then raises OnStageTravel with its destination; walking
// through or standing in a door does nothing. Class name matches "HomeStage" (simcore group).
public class HomeStageTravelTests
{
    internal static List<string> Listen(Simulation sim)
    {
        var got = new List<string>();
        sim.OnStageTravel += d => got.Add(d);
        return got;
    }

    internal static StagePortal Door(Simulation sim, string dest)
        => sim.Entities.OfType<StagePortal>().First(p => p.Destination == dest);

    internal static StagePortal DoorAt(Simulation sim, Point cell)
        => sim.Entities.OfType<StagePortal>().Single(p => p.Cell == cell);

    // Stand in the door and let the body settle onto its floor (and the door mark the player).
    internal static void StandIn(Simulation sim, StagePortal door, int settle = 20)
    {
        StagePortal.PutPlayerIn(sim.Player, door);
        for (int i = 0; i < settle; i++) sim.Step(default);
    }

    internal static void PressUp(Simulation sim)
    {
        sim.Step(new PlayerInput { Up = true });
        sim.Step(default);
    }

    internal static int EntryFrames => EnterDoorAction.DurationFrames(Simulation.FixedDt);

    [Fact]
    public void StandingInEachDoor_PressingUp_EntersThenRequestsItsStageOnce_SealedDoorDoesNothing()
    {
        foreach (var p in Stages.HomePortals)
        {
            var sim = HomeStageTerrainTests.NewHome();
            var got = Listen(sim);
            var door = DoorAt(sim, new Point(p.X, p.Y));
            StandIn(sim, door, settle: 60);
            Assert.Empty(got);                                  // standing in it does nothing
            Assert.True(sim.Player.IsGrounded, $"not standing in the {p.Destination} door");
            sim.Step(new PlayerInput { Up = true });
            if (p.Destination == null)
            {
                Assert.NotEqual(nameof(EnterDoorAction), sim.Player.CurrentActionName);
                for (int i = 0; i < EntryFrames + 10; i++) sim.Step(default);
                Assert.Empty(got);
                continue;
            }
            Assert.Equal(nameof(EnterDoorAction), sim.Player.CurrentActionName);
            int f = 1;
            for (; f < EntryFrames + 10 && got.Count == 0; f++) sim.Step(default);
            Assert.Equal(new[] { p.Destination }, got);        // once, after the action ran out
            Assert.InRange(f, EntryFrames - 1, EntryFrames + 1);
            for (int i = 0; i < 30; i++) sim.Step(default);
            Assert.Single(got);
            Assert.Equal(1, door.TimesFired);
        }
    }

    [Fact]
    public void PressedUp_PlayerStaysInTheDoor_AndIsNotSpentOnAJumpOrClimb()
    {
        foreach (var p in Stages.HomePortals.Where(p => p.Destination != null))
        {
            var sim = HomeStageTerrainTests.NewHome();
            var door = DoorAt(sim, new Point(p.X, p.Y));
            StandIn(sim, door, settle: 60);
            var start = sim.Player.Body.Position;
            for (int i = 0; i < EntryFrames - 1; i++)
            {
                sim.Step(new PlayerInput { Up = i < 6 });       // a held tap, like a real key
                Assert.True(sim.Player.IsGrounded, $"{p.Destination}: left the floor on frame {i} ({sim.Player.CurrentStateName})");
                Assert.Equal(nameof(EnterDoorAction), sim.Player.CurrentActionName);
            }
            Assert.InRange(sim.Player.Body.Position.X - start.X, -2f, 2f);
            Assert.True(door.ContainsCentre(sim.Player.Body.Position));
        }
    }

    [Fact]
    public void WalkingLeftFromSpawn_ThroughTheTutorialDoor_DoesNotTravel()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        var door = Door(sim, "tutorial");
        bool wasInside = false;
        for (int i = 0; i < 600 && sim.Player.Body.Position.X > door.Region.Left - 30f; i++)
        {
            sim.Step(new PlayerInput { Left = true });
            wasInside |= door.ContainsCentre(sim.Player.Body.Position);
        }
        Assert.True(wasInside, "the walk should pass through the tutorial door");
        Assert.True(sim.Player.Body.Position.X < door.Region.Left, "walked on out the far side");
        Assert.Empty(got);
    }

    [Fact]
    public void UpHeld_WhileWalkingIn_DoesNotEnter()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        var door = Door(sim, "tutorial");
        // Stand a few tiles right of the door, then walk in with Up already held.
        StagePortal.PutPlayerIn(sim.Player, door);
        sim.Player.Body.Position += new Vector2(door.Region.Width + 3 * Chunk.TileSize, 0f);
        for (int i = 0; i < 30; i++) sim.Step(default);
        Assert.False(door.ContainsCentre(sim.Player.Body.Position));
        sim.Step(new PlayerInput { Up = true });              // the press edge happens outside
        for (int i = 0; i < 240 && sim.Player.Body.Position.X > door.Region.CenterX; i++)
            sim.Step(new PlayerInput { Up = true, Left = true });
        Assert.True(door.ContainsCentre(sim.Player.Body.Position));
        for (int i = 0; i < 90; i++)
        {
            sim.Step(new PlayerInput { Up = true });
            Assert.NotEqual(nameof(EnterDoorAction), sim.Player.CurrentActionName);
        }
        Assert.Empty(got);
        // Releasing and pressing again, now inside, does enter.
        sim.Step(default);
        PressUp(sim);
        Assert.Equal(nameof(EnterDoorAction), sim.Player.CurrentActionName);
    }

    [Fact]
    public void UpHeld_AcrossAStageLoad_DoesNotEnterTheArrivalDoor()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        StagePortal.PutPlayerIn(sim.Player, Door(sim, "forest"));   // arrival placement, before any Step
        for (int i = 0; i < 120; i++)
        {
            sim.Step(new PlayerInput { Up = true });
            Assert.NotEqual(nameof(EnterDoorAction), sim.Player.CurrentActionName);
        }
        Assert.Empty(got);
    }

    [Fact]
    public void PressingUp_BesideADoor_DoesNothingDoorRelated()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        var door = Door(sim, "tutorial");
        StagePortal.PutPlayerIn(sim.Player, door);
        sim.Player.Body.Position += new Vector2(door.Region.Width * 0.5f + 1.5f * Chunk.TileSize, 0f);
        for (int i = 0; i < 30; i++) sim.Step(default);
        Assert.False(door.ContainsCentre(sim.Player.Body.Position));
        Assert.Equal(0, sim.Player.Abilities.DoorwayFrames);
        PressUp(sim);
        Assert.NotEqual(nameof(EnterDoorAction), sim.Player.CurrentActionName);
        for (int i = 0; i < EntryFrames + 10; i++) sim.Step(default);
        Assert.Empty(got);
    }

    [Fact]
    public void BeingHit_DuringTheEntry_CancelsIt()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        var door = Door(sim, "forest");
        StandIn(sim, door);
        sim.Step(new PlayerInput { Up = true });
        for (int i = 0; i < EntryFrames / 2; i++) sim.Step(default);
        Assert.Equal(nameof(EnterDoorAction), sim.Player.CurrentActionName);
        var hit = new Hitbox(sim.Player.Body.Bounds, sim.HitIds.Next(), 0.3f,
                             new Vector2(-150f, -30f), Faction.Player2, EntityId.None);
        sim.Player.OnHit(in hit, new Hurtbox(sim.Player.Body.Bounds, Faction.Player1, sim.Player.Id));
        sim.Step(default);
        Assert.NotEqual(nameof(EnterDoorAction), sim.Player.CurrentActionName);
        for (int i = 0; i < EntryFrames * 3; i++) sim.Step(default);
        Assert.Empty(got);
        Assert.Equal(0, door.TimesFired);
    }

    [Fact]
    public void SnapshotRestore_MidEntry_ReplaysIdentically()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var got = Listen(sim);
        StandIn(sim, Door(sim, "bird_cliff"));
        sim.Step(new PlayerInput { Up = true });
        for (int i = 0; i < EntryFrames / 2; i++) sim.Step(default);
        Assert.Equal(nameof(EnterDoorAction), sim.Player.CurrentActionName);
        var snap = sim.Snapshot();

        (int frame, Vector2 pos, ulong sum) Run()
        {
            int at = -1;
            for (int i = 0; i < EntryFrames; i++)
            {
                sim.Step(default);
                if (at < 0 && got.Count > 0) at = i;
            }
            return (at, sim.Player.Body.Position, sim.Checksum());
        }

        var first = Run();
        Assert.Equal(new[] { "bird_cliff" }, got);
        sim.Restore(snap);
        got.Clear();
        var second = Run();
        Assert.Equal(new[] { "bird_cliff" }, got);
        Assert.Equal(first, second);
        Assert.Contains(sim.Entities.OfType<StagePortal>(), p => p.Destination == "bird_cliff" && p.TimesFired == 1);
    }

    [Fact]
    public void WalkingRightFromSpawn_OverTheRise_ReachesTheForestDoor()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var door = Door(sim, "forest");
        bool reached = false;
        for (int i = 0; i < 900 && !reached; i++)
        {
            sim.Step(new PlayerInput { Right = true });
            reached = door.ContainsCentre(sim.Player.Body.Position);
        }
        Assert.True(reached);
    }

    // From the meadow past the forest door: over the boulder, down through the cave mouth
    // and the tunnel into the chamber, where the first door is the gauntlet's.
    [Fact]
    public void WalkingRight_ThroughTheCaveMouth_ReachesTheGauntletDoor()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var door = Door(sim, "gauntlet");
        StandAt(sim, 13, 0);
        bool reached = false;
        for (int i = 0; i < 900 && !reached; i++)
        {
            sim.Step(new PlayerInput { Right = true });
            reached = door.ContainsCentre(sim.Player.Body.Position);
        }
        Assert.True(reached);
    }

    // The cliff in a real Simulation: hold right and keep jumping from the foot of the
    // ledges; the player climbs to the plateau and reaches the bird_cliff door.
    [Fact]
    public void ClimbingTheCliffLedges_ReachesTheBirdCliffDoor()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var door = Door(sim, "bird_cliff");
        StandAt(sim, 15, 0);
        for (int i = 0; i < 60; i++) sim.Step(default);
        bool reached = false;
        for (int i = 0; i < 1800 && !reached; i++)
        {
            sim.Step(new PlayerInput { Right = true, Space = (i % 40) < 20 });
            reached = door.ContainsCentre(sim.Player.Body.Position);
        }
        Assert.True(reached);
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
    public void ArrivalStage_ReturnDoor_ArrivesInIt_AndUpTakesYouHome(string stage)
    {
        // What Game1.LoadStage does after a door trip out of home: place the return door,
        // then stand the player in the door back to where they came from.
        var sim = HomeStageTerrainTests.NewSim(stage);
        var door = StagePortal.PlaceReturn(sim, Stages.HomeStageName);
        Assert.Same(door, StagePortals.ArrivalDoor(sim.Entities, Stages.HomeStageName));
        StagePortal.PutPlayerIn(sim.Player, door);
        var got = Listen(sim);
        for (int i = 0; i < 120; i++) sim.Step(default);
        Assert.Empty(got);                                      // arriving in it never sends you back
        Assert.Empty(TileQuery.SolidTilesInRect(sim.Chunks, door.Region));
        Assert.True(sim.Player.IsGrounded, $"{stage}: not standing in the return door");
        Assert.True(door.ContainsCentre(sim.Player.Body.Position));
        PressUp(sim);
        for (int i = 0; i < EntryFrames + 5; i++) sim.Step(default);
        Assert.Equal(new[] { Stages.HomeStageName }, got);
    }

    [Theory]
    [InlineData("forest")]
    [InlineData("adventure")]
    [InlineData("tutorial")]
    public void ReturnDoor_LandsOnTheSameCell_EveryLoad_WhereverThePlayerIs(string stage)
    {
        var a = HomeStageTerrainTests.NewSim(stage);
        var cellA = StagePortal.PlaceReturn(a, Stages.HomeStageName).Cell;
        var b = HomeStageTerrainTests.NewSim(stage);
        b.Player.Body.Position += new Vector2(20 * Chunk.TileSize, -5 * Chunk.TileSize);   // not the spawn
        var cellB = StagePortal.PlaceReturn(b, Stages.HomeStageName).Cell;
        Assert.Equal(cellA, cellB);
    }

    // The round trip lands in the paired door both ways, the same spot every time: home's
    // Forest door -> the forest's return door -> home's Forest door.
    [Fact]
    public void RoundTrip_HomeForestHome_ArrivesInThePairedDoorEachWay()
    {
        var home = HomeStageTerrainTests.NewHome();
        var homeForest = Door(home, "forest");
        var got = Listen(home);
        StandIn(home, homeForest);
        PressUp(home);
        for (int i = 0; i < EntryFrames + 5; i++) home.Step(default);
        Assert.Equal(new[] { "forest" }, got);

        Point? forestDoorCell = null;
        for (int trip = 0; trip < 2; trip++)
        {
            var forest = HomeStageTerrainTests.NewSim("forest");
            StagePortal.PlaceReturn(forest, Stages.HomeStageName);
            var arrive = StagePortals.ArrivalDoor(forest.Entities, Stages.HomeStageName);
            Assert.NotNull(arrive);
            forestDoorCell ??= arrive.Cell;
            Assert.Equal(forestDoorCell, arrive.Cell);
            StagePortal.PutPlayerIn(forest.Player, arrive);
            var back = Listen(forest);
            for (int i = 0; i < 20; i++) forest.Step(default);
            PressUp(forest);
            for (int i = 0; i < EntryFrames + 5; i++) forest.Step(default);
            Assert.Equal(new[] { Stages.HomeStageName }, back);

            var home2 = HomeStageTerrainTests.NewHome();
            var arriveHome = StagePortals.ArrivalDoor(home2.Entities, "forest");
            Assert.Equal(homeForest.Cell, arriveHome.Cell);
            StagePortal.PutPlayerIn(home2.Player, arriveHome);
            for (int i = 0; i < 30; i++) home2.Step(default);
            Assert.True(arriveHome.ContainsCentre(home2.Player.Body.Position));
            Assert.True(home2.Player.IsGrounded);
        }
    }

    [Fact]
    public void ArrivalDoor_PrefersTheDoorBack_ThenTheFallback_NeverASealedDoor()
    {
        var home = HomeStageTerrainTests.NewHome();
        Assert.Equal("gauntlet", StagePortals.ArrivalDoor(home.Entities, "gauntlet").Destination);
        // tutorial_surface has no door in home: fall back to the door last left by.
        Assert.Equal("tutorial", StagePortals.ArrivalDoor(home.Entities, "tutorial_surface", "tutorial").Destination);
        Assert.Null(StagePortals.ArrivalDoor(home.Entities, "tutorial_surface"));
        Assert.Null(StagePortals.ArrivalDoor(home.Entities, null));
    }

    [Fact]
    public void PutPlayerIn_StandsCentredOnTheDoorFloor_AtRest()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var door = Door(sim, "training");
        sim.Player.Body.Velocity = new Vector2(300f, -200f);
        StagePortal.PutPlayerIn(sim.Player, door);
        Assert.Equal(Vector2.Zero, sim.Player.Body.Velocity);
        Assert.Equal(door.Region.CenterX, sim.Player.Body.Position.X, 3);
        Assert.Empty(TileQuery.SolidTilesInRect(sim.Chunks, sim.Player.Body.Bounds));
        float feet = sim.Player.Body.Position.Y + PlayerCharacter.StandingHeight * 0.5f;
        Assert.InRange(door.Region.Bottom - feet, 0f, 2f);
        for (int i = 0; i < 10; i++) sim.Step(default);
        Assert.True(sim.Player.IsGrounded);
        Assert.True(door.ContainsCentre(sim.Player.Body.Position));
    }

    [Fact]
    public void Labels_AreOptIn()
    {
        var sim = HomeStageTerrainTests.NewHome();
        Assert.All(sim.Entities.OfType<StagePortal>(), p => Assert.False(p.ShowLabel));
        var door = Door(sim, "forest");
        door.ShowLabel = true;
        var snap = sim.Snapshot();
        door.ShowLabel = false;
        sim.Restore(snap);
        Assert.True(Door(sim, "forest").ShowLabel);
        Assert.Equal("Forest", StagePortals.Marker(door).Text);
    }

    // The doorway is blocks: a one-block frame of Doorframe on the background layer (never
    // colliding), nothing in an open door's opening, a sealed one walled up.
    [Fact]
    public void Doorways_AreFramedInBackgroundBlocks()
    {
        var sim = HomeStageTerrainTests.NewHome();
        var ch = sim.Chunks;
        foreach (var d in sim.Entities.OfType<StagePortal>())
            for (int x = d.Cell.X - 1; x <= d.Cell.X + d.Size.X; x++)
                for (int y = d.Cell.Y - 1; y < d.Cell.Y + d.Size.Y; y++)
                {
                    bool opening = x >= d.Cell.X && x < d.Cell.X + d.Size.X && y >= d.Cell.Y;
                    bool block = (!opening || d.Sealed || d.IsInnerCorner(x, y)) && !d.IsOuterCorner(x, y);
                    Assert.Equal(block ? TileState.Solid : TileState.Empty, ch.GetCellState(x, y, TileZLayer.Background));
                    if (opening) Assert.NotEqual(TileState.Solid, ch.GetCellState(x, y));   // still walkable
                }
        Assert.True(TileTypes.IsUnbreakableWall(TileType.Doorframe));
        Assert.False(MaterialStrengths.IsZClimbable(TileType.Doorframe));
        Assert.Equal(0f, MaterialStrengths.ZFrictionFor(TileType.Doorframe));
    }
}
