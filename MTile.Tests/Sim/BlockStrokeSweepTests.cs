using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// A build stroke must not depend on how fast the cursor crosses the grid. Strokes are
// sampled once per frame, and both rules a stroke chains on are FACE rules — a placement
// needs a solid or sprouting 4-neighbour (ChunkMap.TryRequestTile), and past BuildReach it
// needs a live sprout of ours beside it (BlockPaintAction.InBuildReach). Reading only the
// frame's endpoint skipped the cells between samples (fast sweep) and cut grid corners
// diagonally (any speed), and the first such gap orphaned the rest of the stroke: a long
// arc around the arena stopped a few cells in. BlockEruptionHelpers.CellWalk walks the
// whole segment instead. Meters are topped up every frame so the mass budget — which is
// meant to truncate a long stroke — is out of the picture.
public class BlockStrokeSweepTests(ITestOutputHelper output)
{
    private const int FloorRow = 20, Width = 80;
    private const float T = Chunk.TileSize;

    private static ChunkMap Terrain()
    {
        var sb = new StringBuilder();
        for (int r = 0; r < 24; r++)
            sb.Append(r >= FloorRow ? new string('X', Width) : new string('O', Width)).Append('\n');
        return SimTerrain.FromAscii(sb.ToString());
    }

    private static readonly Vector2 Spawn = new(8.5f * T, FloorRow * T - PlayerCharacter.Radius - 1f);

    // A semicircle of radius 12 cells, as a 9-vertex polyline: it leaves the floor one
    // cell right of the player, peaks 12 cells up and lands 24 cells further on — far
    // past BuildReach and across the chunk seams at gtx 16 and 32.
    private static List<Vector2> Arc()
    {
        float r = 12f * T, cx = 10.5f * T + r, cy = FloorRow * T - 0.5f * T;
        var pts = new List<Vector2>();
        for (int i = 0; i <= 8; i++)
        {
            float th = MathF.PI * i / 8f;
            pts.Add(new Vector2(cx - r * MathF.Cos(th), cy - r * MathF.Sin(th)));
        }
        return pts;
    }

    // Per-frame cursor samples along the polyline, at most `pxPerFrame` apart (vertices
    // always included, so every speed traces the same path).
    private static List<Vector2> Samples(List<Vector2> poly, float pxPerFrame)
    {
        var s = new List<Vector2> { poly[0] };
        for (int i = 1; i < poly.Count; i++)
        {
            var a = poly[i - 1]; var b = poly[i];
            int n = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / pxPerFrame));
            for (int k = 1; k <= n; k++) s.Add(Vector2.Lerp(a, b, k / (float)n));
        }
        return s;
    }

    private static HashSet<(int, int)> Stroke(List<Vector2> samples, bool shift, int holdAfter)
    {
        var terrain = Terrain();
        var sim = new Simulation(terrain, Spawn);
        for (int f = 0; f < 20; f++) sim.Step(new PlayerInput { MouseWorldPosition = samples[0] });
        int frames = samples.Count + holdAfter;
        for (int f = 0; f < frames; f++)
        {
            sim.Player.Abilities.Meters.BuildMove = BuildMeters.MoveMax;
            var m = samples[Math.Min(f, samples.Count - 1)];
            sim.Step(new PlayerInput { MouseWorldPosition = m, RightClick = true, Shift = shift });
        }
        var built = new HashSet<(int, int)>();
        for (int x = 0; x < Width; x++)
        for (int y = 0; y < FloorRow; y++)
            if (terrain.GetCellState(x, y) != TileState.Empty || terrain.Graph.TryGet(x, y, out _))
                built.Add((x, y));
        return built;
    }

    // Every cell the polyline passes through, by dense sampling (diagonal corner steps
    // show up as one of the two cells the walk may choose, so this is a lower bound).
    private static HashSet<(int, int)> PathCells(List<Vector2> poly)
    {
        var cells = new HashSet<(int, int)>();
        foreach (var p in Samples(poly, 0.05f))
            cells.Add(((int)MathF.Floor(p.X / T), (int)MathF.Floor(p.Y / T)));
        return cells;
    }

    [Fact]
    public void ShiftPlace_FastSweepLaysTheSameLineAsSlow()
    {
        var poly = Arc();
        var path = PathCells(poly);
        var slow = Stroke(Samples(poly, 3f), shift: true, holdAfter: 10);     // ~0.3 cell/frame
        var fast = Stroke(Samples(poly, 1000f), shift: true, holdAfter: 10);  // one vertex/frame, ~13 cells
        output.WriteLine($"path {path.Count} cells; slow built {slow.Count} ({slow.Intersect(path).Count()} on path), " +
                         $"fast built {fast.Count} ({fast.Intersect(path).Count()} on path)");

        Assert.Empty(path.Except(slow));
        Assert.Empty(path.Except(fast));
        Assert.Equal(slow.OrderBy(c => c), fast.OrderBy(c => c));
    }

    // Paint rides a lagging ball, so a fast flick traces a rounder path than the cursor;
    // what must hold is that the stroke still arrives. The end of the arc is parked in
    // open air 12 cells up and ~22 cells from the body — reachable only by chaining live
    // sprouts — and a fast sweep must build there just as a slow one does.
    [Theory]
    [InlineData(4f)]      // slow: ~0.35 cell/frame
    [InlineData(1000f)]   // very fast: a vertex per frame
    public void Paint_LongArcReachesItsEnd(float pxPerFrame)
    {
        var poly = Arc().Take(6).ToList();   // up and over the top, ending mid-air
        var end = poly[^1];
        int ex = (int)MathF.Floor(end.X / T), ey = (int)MathF.Floor(end.Y / T);
        var built = Stroke(Samples(poly, pxPerFrame), shift: false, holdAfter: 40);
        int nearEnd = built.Count(c => Math.Abs(c.Item1 - ex) <= 1 && Math.Abs(c.Item2 - ey) <= 1);
        output.WriteLine($"{pxPerFrame} px/frame: built {built.Count}, {nearEnd} within a cell of end ({ex},{ey})");
        Assert.True(nearEnd > 0, $"Stroke stopped short: nothing built near its end ({ex},{ey}).");
    }
}
