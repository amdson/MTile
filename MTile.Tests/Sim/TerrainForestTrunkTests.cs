using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Trunk movement on trees the forest generator really makes, not hand-built ones: their
// trunks lean, branch and sit behind leaves, decks and ruins.
public class TerrainForestTrunkTests(ITestOutputHelper output)
{
    private const int T = Chunk.TileSize;
    private const int ClimbRows = 8;

    private static Simulation Forest()
    {
        string dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Levels", "forest.json"))) dir = Path.GetDirectoryName(dir);
        var reg = Stages.Get("forest");
        return new Simulation(new GameConfig { SpawnSecondPlayer = false }, new Stage
        {
            Name = reg.Name, TerrainConfig = Path.Combine(dir, "Levels", reg.TerrainConfig),
            PlayerSpawn = reg.PlayerSpawn, Populate = _ => { },
        });
    }

    private static bool Trunk(ChunkMap c, int gx, int gy)
        => c.GetCellState(gx, gy, TileZLayer.Background) == TileState.Solid && c.GetCellState(gx, gy) != TileState.Solid;

    // Columns with at least ClimbRows of visible trunk above the ground and no mid block
    // (deck, ruin, hillside) within a body's width of the climb. One per tree.
    private static List<(int gx, int foot)> ClimbableTrunks(ChunkMap c, int x0, int x1)
    {
        var found = new List<(int, int)>();
        for (int gx = x0; gx <= x1; gx++)
        {
            int ground = -60;
            while (ground < 60 && !(c.GetCellState(gx, ground) == TileState.Solid && Trunk(c, gx, ground - 1))) ground++;
            if (ground >= 60) continue;
            bool clear = true;
            for (int y = ground - ClimbRows - 4; y < ground - 2 && clear; y++)
                for (int x = gx - 3; x <= gx + 3 && clear; x++)
                    clear = c.GetCellState(x, y) != TileState.Solid;
            for (int y = ground - ClimbRows; y < ground && clear; y++)
                clear = Trunk(c, gx - 1, y) || Trunk(c, gx, y) || Trunk(c, gx + 1, y);
            if (!clear) continue;
            found.Add((gx, ground));
            gx += 5;
        }
        return found;
    }

    private static void Load(Simulation sim, int cx0, int cx1)
    {
        for (int cx = cx0; cx <= cx1; cx++)
            for (int cy = -5; cy <= 2; cy++) sim.Chunks.EnsureChunk(new Point(cx, cy));
    }

    [Fact]
    public void GeneratedTrunks_CanBeClimbedByRepeatedJumps()
    {
        var sim = Forest();
        Load(sim, -14, 14);
        var trees = ClimbableTrunks(sim.Chunks, -200, 200);
        Assert.True(trees.Count >= 5, $"expected several climbable trees, found {trees.Count}");

        var stuck = new List<string>();
        foreach (var (gx, foot) in trees)
        {
            var body = sim.Player.Body;
            body.Position = new Vector2((gx + 0.5f) * T, (foot - 3) * T);
            body.Velocity = Vector2.Zero;
            float y0 = body.Position.Y, top = y0;
            for (int i = 0; i < 240; i++)
            {
                sim.Step(new PlayerInput { Up = true, Space = i > 10 && i % 24 < 6 });
                top = MathF.Min(top, body.Position.Y);
            }
            float rows = (y0 - top) / T;
            output.WriteLine($"trunk x={gx} foot={foot}: rose {rows:0.0} tiles, ends in {sim.Player.CurrentStateName}");
            if (rows < ClimbRows - 4) stuck.Add($"x={gx}: {rows:0.0}");
        }
        Assert.True(stuck.Count == 0, "could not climb: " + string.Join(", ", stuck));
    }

    // Trees used to be walls. Standing on the ground in front of every trunk, the player
    // walks past it, and no trunk grabs a walker who never presses Up.
    [Fact]
    public void Walking_IsNotBlockedOrGrabbedByTrunks()
    {
        var sim = Forest();
        Load(sim, -14, 14);
        var trees = ClimbableTrunks(sim.Chunks, -200, 200);
        var blocked = new List<string>();
        int walked = 0;
        foreach (var (gx, foot) in trees)
        {
            // Only judge trees on level ground: a step or boulder is the terrain's business.
            bool level = true;
            for (int x = gx - 6; x <= gx + 6; x++)
                level &= sim.Chunks.GetCellState(x, foot) == TileState.Solid && sim.Chunks.GetCellState(x, foot - 1) != TileState.Solid
                      && sim.Chunks.GetCellState(x, foot - 2) != TileState.Solid;
            if (!level) continue;
            walked++;
            var body = sim.Player.Body;
            body.Position = new Vector2((gx - 5) * T, (foot - 1) * T);
            body.Velocity = Vector2.Zero;
            var states = new HashSet<string>();
            for (int i = 0; i < 240 && body.Position.X < (gx + 4) * T; i++)
            {
                sim.Step(new PlayerInput { Right = true });
                states.Add(sim.Player.CurrentStateName);
            }
            output.WriteLine($"x={gx}: reached {body.Position.X / T - gx:0.0} past, {string.Join("/", states)}");
            if (body.Position.X < (gx + 4) * T) blocked.Add($"x={gx}");
            Assert.DoesNotContain(nameof(ZTrunkSlideState), states);
        }
        Assert.True(walked > 0, "no tree on level ground to walk past");
        Assert.True(blocked.Count == 0, "blocked at: " + string.Join(", ", blocked));
    }
}
