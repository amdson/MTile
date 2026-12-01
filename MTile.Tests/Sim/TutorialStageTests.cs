using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// The 'tutorial' stage (Stages/TutorialStage.cs, Levels/tutorial.json): it loads and steps,
// its doors are shut, its gate wiring has no orphans, every prop and marker sits in open
// space, and it survives a snapshot round trip.
public class TutorialStageTests
{
    private const float T = Chunk.TileSize;

    private static string LevelsDir()
    {
        for (var d = Directory.GetCurrentDirectory(); d != null; d = Path.GetDirectoryName(d))
        {
            string c = Path.Combine(d, "Levels");
            if (File.Exists(Path.Combine(c, "tutorial.json"))) return c;
        }
        throw new DirectoryNotFoundException("Levels/tutorial.json");
    }

    private static Stage Registered => Stages.Get("tutorial");

    private static Simulation NewSim()
    {
        var reg = Registered;
        var stage = new Stage
        {
            Name = reg.Name, TerrainConfig = Path.Combine(LevelsDir(), reg.TerrainConfig),
            PlayerSpawn = reg.PlayerSpawn, Populate = reg.Populate, Markers = reg.Markers,
            NextStage = reg.NextStage,
        };
        return new Simulation(new GameConfig(), stage);
    }

    private static void Step(Simulation g, int n) { for (int i = 0; i < n; i++) g.Step(default(PlayerInput)); }

    private static (int x, int y) Cell(Vector2 p) => ((int)MathF.Floor(p.X / T), (int)MathF.Floor(p.Y / T));
    private static bool Solid(Simulation g, int x, int y) => g.Chunks.GetCellState(x, y) == TileState.Solid;

    [Fact]
    public void Registered_SinglePlayer_LeadsToTheSurface()
    {
        var s = Registered;
        Assert.Equal("tutorial.json", s.TerrainConfig);
        Assert.Equal("tutorial_surface", s.NextStage);
        Assert.Null(s.SecondSpawn);
        Assert.False(s.Versus || s.Coop || s.IdleSecondary);
        Assert.NotEmpty(s.Markers);
    }

    [Fact]
    public void Steps_WithNeutralInput_WithoutThrowing()
    {
        var g = NewSim();
        Step(g, 600);
        Assert.True(g.Player.IsAlive);
    }

    [Fact]
    public void DoorsAreShut_AfterTheFirstFrames()
    {
        var g = NewSim();
        Step(g, 3);
        var doors = g.Entities.OfType<TutorialDoor>().ToList();
        Assert.True(doors.Count >= 8, $"only {doors.Count} doors");
        foreach (var d in doors)
            for (int x = d.Cell.X; x < d.Cell.X + d.Size.X; x++)
                for (int y = d.Cell.Y; y < d.Cell.Y + d.Size.Y; y++)
                {
                    Assert.True(Solid(g, x, y), $"door ch{d.Channel} cell ({x},{y}) is open");
                    Assert.Equal(TileType.Hardened, g.Chunks.GetCellType(x, y));
                }
    }

    // Every door's channel is its own and has a source; every source's channel has a door.
    [Fact]
    public void GateWiring_HasNoOrphans()
    {
        var g = NewSim();
        var doorChannels = g.Entities.OfType<TutorialDoor>().Select(d => d.Channel).ToList();
        var sourceChannels = g.Entities.OfType<ISignalSource>().Select(s => s.SignalChannel).ToHashSet();
        Assert.Equal(doorChannels.Count, doorChannels.Distinct().Count());
        Assert.DoesNotContain(TutorialSignals.NoChannel, doorChannels);
        foreach (int ch in doorChannels) Assert.Contains(ch, sourceChannels);
        foreach (int ch in sourceChannels) Assert.Contains(ch, doorChannels);
        Assert.Single(g.Entities.OfType<TutorialExit>());
    }

    [Fact]
    public void PropsAndMarkers_SitInOpenSpace()
    {
        var g = NewSim();
        var bad = new List<string>();
        void Open(string what, Vector2 p)
        {
            var (x, y) = Cell(p);
            if (Solid(g, x, y)) bad.Add($"{what} at ({x},{y}) is inside solid");
        }

        foreach (var e in g.Entities)
        {
            switch (e)
            {
                case TutorialDoor: break;   // its cells are empty in the file, filled by the door
                case TutorialPlate p:
                    // Width in tiles: the plate's region body spans exactly its cells.
                    int w = (int)MathF.Round(p.Body.Bounds.Width / T);
                    for (int x = p.FloorCell.X; x < p.FloorCell.X + w; x++)
                    {
                        if (!Solid(g, x, p.FloorCell.Y)) bad.Add($"plate ch{((ISignalSource)p).SignalChannel} floor ({x},{p.FloorCell.Y}) is open");
                        if (Solid(g, x, p.FloorCell.Y - 1)) bad.Add($"plate ch{((ISignalSource)p).SignalChannel} watched cell ({x},{p.FloorCell.Y - 1}) is solid");
                    }
                    break;
                case TutorialCheckpoint c:
                    Open("checkpoint home", c.Home);
                    var (hx, hy) = Cell(c.Home + new Vector2(0f, TutorialCheckpoint.HomeClearance + 1f));
                    if (!Solid(g, hx, hy)) bad.Add($"checkpoint home over ({hx},{hy}) has no floor");
                    break;
                case TutorialExit x:
                    for (int cx = x.Cell.X; cx < x.Cell.X + x.Size.X; cx++)
                        for (int cy = x.Cell.Y; cy < x.Cell.Y + x.Size.Y; cy++)
                            if (Solid(g, cx, cy)) bad.Add($"exit cell ({cx},{cy}) is solid");
                    break;
                default:
                    Open(e.Kind.ToString(), e.Body.Position);
                    break;
            }
        }
        foreach (var m in Registered.Markers) Open($"marker \"{m.Text.Split('\n')[0]}\"", m.Position);

        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    [Fact]
    public void PlayerSpawn_IsInOpenSpace_OverFloor()
    {
        var g = NewSim();
        var (x, y) = Cell(Registered.PlayerSpawn);
        Assert.False(Solid(g, x, y));
        Assert.False(Solid(g, x, y - 1));
        Assert.True(Solid(g, x, y + 1) || Solid(g, x, y + 2), "no floor under the spawn");
        Step(g, 60);
        Assert.True(Vector2.Distance(g.Player.Body.Position, Registered.PlayerSpawn) < 3f * T, "the player fell away from the spawn");
    }

    [Fact]
    public void SnapshotRestore_ReproducesChecksum()
    {
        var g = NewSim();
        Step(g, 120);
        var snap = g.Snapshot();
        var trace = Trace(g, 90);
        g.Restore(snap);
        Assert.Equal(trace, Trace(g, 90));
    }

    private static List<ulong> Trace(Simulation g, int frames)
    {
        var l = new List<ulong>();
        for (int i = 0; i < frames; i++) { g.Step(default(PlayerInput)); l.Add(g.Checksum()); }
        return l;
    }
}
