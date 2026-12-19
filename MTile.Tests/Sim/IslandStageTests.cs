using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// The 'island' stage (Stages/IslandStage.cs): dirt over stone floating in open air, and
// the void kill plane (Stage.VoidY / Simulation.VoidY) that KOs a player who falls past it.
public class IslandStageTests
{
    private static Simulation NewSim(string name = "island")
        => new(new GameConfig { SpawnSecondPlayer = true }, Stages.Get(name));

    private static (int x, int y) Cell(Vector2 p)
        => ((int)System.MathF.Floor(p.X / Chunk.TileSize), (int)System.MathF.Floor(p.Y / Chunk.TileSize));

    [Fact]
    public void BothPlayersStandOnTheIsland()
    {
        var g = NewSim();
        Assert.Equal("island", Stages.Get("island").Name);
        Assert.True(g.Versus);
        for (int i = 0; i < 120; i++) g.Step(default, default);
        var p0 = g.Player; var p1 = g.SecondaryPlayers[0].Player;
        Assert.True(p0.IsAlive && p1.IsAlive);
        Assert.Equal(0, g.PlayerDeaths);
        Assert.True(System.MathF.Abs(p0.Body.Velocity.Y) < 5f && System.MathF.Abs(p1.Body.Velocity.Y) < 5f);
        Assert.True(System.MathF.Abs(p1.Body.Position.Y - p0.Body.Position.Y) < 4f);
        Assert.True(p0.Body.Position.Y < g.VoidY);
    }

    [Fact]
    public void IsDirtOverStone_WithNothingBesideOrBeneath()
    {
        var g = NewSim();
        var (x, y) = Cell(g.Player.Body.Position);
        int top = y;
        while (g.Chunks.GetCellState(x, top) != TileState.Solid) top++;
        Assert.Equal(TileType.Dirt, g.Chunks.GetCellType(x, top));

        // Down the column: dirt, then stone, then open air all the way past the kill plane.
        int row = top; bool sawStone = false;
        for (; g.Chunks.GetCellState(x, row) == TileState.Solid; row++)
        {
            var type = g.Chunks.GetCellType(x, row);
            if (type == TileType.Stone) sawStone = true;
            else Assert.True(type == TileType.Dirt && !sawStone, $"row {row}: {type} under stone");
        }
        Assert.True(sawStone);
        int voidRow = (int)(g.VoidY / Chunk.TileSize);
        Assert.True(voidRow - row > 20, "the kill plane should be well under the keel");
        for (int r = row; r <= voidRow + 8; r++)
            Assert.Equal(TileState.Empty, g.Chunks.GetCellState(x, r));

        // Open air in the gaps between main island rims and the satellite islands, and
        // far outside the satellites: no walls, clear void all the way past the kill plane.
        foreach (int col in new[] { -4, 10, 46, 114, 150, 164 })
            for (int r = top - 30; r <= voidRow + 8; r++)
                Assert.Equal(TileState.Empty, g.Chunks.GetCellState(col, r));
    }

    [Theory, InlineData(0), InlineData(1)]
    public void FallingIntoTheVoid_KillsAndRespawnsAtOwnStart(int who)
    {
        var g = NewSim();
        for (int i = 0; i < 30; i++) g.Step(default, default);
        var p = who == 0 ? g.Player : g.SecondaryPlayers[0].Player;
        var start = p.Body.Position;
        int kos = 0, koIndex = -1;
        g.OnPlayerKo += (idx, _) => { kos++; koIndex = idx; };

        // Step off the world: well clear of the rim, at surface height.
        p.Body.Position = new Vector2(start.X + 80 * Chunk.TileSize, start.Y);
        p.Body.Velocity = Vector2.Zero;
        int frames = 0;
        while (kos == 0 && frames < 600) { g.Step(default, default); frames++; }

        Assert.Equal(1, kos);
        Assert.Equal(who, koIndex);
        Assert.Equal(who == 0 ? 1 : 0, g.PlayerDeaths);
        Assert.True(frames > 30, "the fall should take a while — the plane is far below");
        Assert.True(p.IsAlive);
        Assert.Equal(p.MaxHealth, p.Health);
        Assert.True(Vector2.Distance(p.Body.Position, start) < 3 * Chunk.TileSize);
        // The other player was untouched.
        var other = who == 0 ? g.SecondaryPlayers[0].Player : g.Player;
        Assert.True(other.IsAlive);
    }

    [Fact]
    public void StagesWithoutAVoid_NeverKillByDepth()
    {
        var g = NewSim("duel_plain");
        Assert.True(float.IsPositiveInfinity(g.VoidY));
    }

    [Fact]
    public void VoidKill_SurvivesSnapshotRestore()
    {
        var g = NewSim();
        for (int i = 0; i < 30; i++) g.Step(default, default);
        g.Player.Body.Position += new Vector2(-80 * Chunk.TileSize, 0f);
        for (int i = 0; i < 20; i++) g.Step(default, default);
        var snap = g.Snapshot();
        int Run() { int f = 0; while (g.PlayerDeaths == 0 && f < 600) { g.Step(default, default); f++; } return f; }
        int first = Run(); var posA = g.Player.Body.Position;
        g.Restore(snap);
        Assert.Equal(0, g.PlayerDeaths);
        int second = Run();
        Assert.Equal(first, second);
        Assert.Equal(posA, g.Player.Body.Position);
    }

    [Fact]
    public void DirtStoneBoundary_IsWavySmoothAndDeterministic()
    {
        var g1 = NewSim();
        var g2 = NewSim();

        var (px, py) = Cell(g1.Player.Body.Position);
        int top = py;
        while (g1.Chunks.GetCellState(px, top) != TileState.Solid) top++;

        // Find the full island span along the top surface.
        int xMin = px;
        while (g1.Chunks.GetCellState(xMin - 1, top) == TileState.Solid) xMin--;
        int xMax = px;
        while (g1.Chunks.GetCellState(xMax + 1, top) == TileState.Solid) xMax++;
        Assert.True(xMax - xMin >= 40, $"expected wide island surface, got [{xMin}..{xMax}]");

        var dirtDepths = new List<int>();
        var distinct = new HashSet<int>();
        for (int x = xMin; x <= xMax; x++)
        {
            Assert.Equal(TileType.Dirt, g1.Chunks.GetCellType(x, top));
            int dirtRows = 0, stoneRows = 0;
            bool sawStone = false;
            for (int r = top; g1.Chunks.GetCellState(x, r) == TileState.Solid; r++)
            {
                var t1 = g1.Chunks.GetCellType(x, r);
                var t2 = g2.Chunks.GetCellType(x, r);
                Assert.Equal(t1, t2); // deterministic across constructions
                if (t1 == TileType.Stone)
                {
                    sawStone = true;
                    stoneRows++;
                }
                else
                {
                    Assert.Equal(TileType.Dirt, t1);
                    Assert.False(sawStone, $"column {x} row {r}: dirt found underneath stone");
                    dirtRows++;
                }
            }
            Assert.True(dirtRows >= 1, $"column {x}: expected at least 1 dirt row on top");
            Assert.True(stoneRows >= 1, $"column {x}: expected stone keel underneath dirt");
            dirtDepths.Add(dirtRows);
            distinct.Add(dirtRows);
        }

        // Smooth natural transitions: adjacent columns differ by at most 1 tile.
        int rises = 0, falls = 0;
        for (int i = 1; i < dirtDepths.Count; i++)
        {
            int delta = dirtDepths[i] - dirtDepths[i - 1];
            Assert.InRange(delta, -1, 1);
            if (delta > 0) rises++;
            else if (delta < 0) falls++;
        }

        // Genuinely wavy across the island width (multiple depths, both rising and falling).
        Assert.True(distinct.Count >= 3, $"expected >= 3 distinct dirt depths, got {distinct.Count}");
        Assert.True(rises >= 2 && falls >= 2, $"expected multiple undulations, got {rises} rises and {falls} falls");
    }

    [Fact]
    public void SatelliteIslands_MatchRadiusRangeMaterialsSymmetryAndDeterminism()
    {
        var g1 = NewSim();
        var g2 = NewSim();
        const int W = 160, H = 96;
        int voidRow = (int)(g1.VoidY / Chunk.TileSize);

        // Determinism across the entire stage box.
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                Assert.Equal(g1.Chunks.GetCellState(x, y), g2.Chunks.GetCellState(x, y));
                if (g1.Chunks.GetCellState(x, y) == TileState.Solid)
                    Assert.Equal(g1.Chunks.GetCellType(x, y), g2.Chunks.GetCellType(x, y));
            }
        Assert.Equal(g1.Checksum(), g2.Checksum());

        // Discover all 4-connected solid islands in the box.
        var visited = new bool[W, H];
        var islands = new List<List<(int x, int y)>>();
        int[] dx = { -1, 1, 0, 0 };
        int[] dy = { 0, 0, -1, 1 };
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (visited[x, y] || g1.Chunks.GetCellState(x, y) != TileState.Solid) continue;
                var comp = new List<(int x, int y)>();
                var q = new Queue<(int x, int y)>();
                visited[x, y] = true;
                q.Enqueue((x, y));
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    comp.Add(cur);
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = cur.x + dx[k], ny = cur.y + dy[k];
                        if (nx < 0 || nx >= W || ny < 0 || ny >= H) continue;
                        if (visited[nx, ny] || g1.Chunks.GetCellState(nx, ny) != TileState.Solid) continue;
                        visited[nx, ny] = true;
                        q.Enqueue((nx, ny));
                    }
                }
                islands.Add(comp);
            }

        // Identify the main island (widest component) and satellite islands.
        int mainIdx = -1, mainWidth = -1;
        for (int i = 0; i < islands.Count; i++)
        {
            int minX = int.MaxValue, maxX = int.MinValue;
            foreach (var c in islands[i]) { if (c.x < minX) minX = c.x; if (c.x > maxX) maxX = c.x; }
            int w = maxX - minX + 1;
            if (w > mainWidth) { mainWidth = w; mainIdx = i; }
        }
        Assert.True(mainIdx >= 0 && mainWidth >= 50, $"expected main island width >= 50, got {mainWidth}");

        int mainMinX = int.MaxValue, mainMaxX = int.MinValue;
        foreach (var c in islands[mainIdx]) { if (c.x < mainMinX) mainMinX = c.x; if (c.x > mainMaxX) mainMaxX = c.x; }

        var satellites = new List<(int minX, int maxX, int minY, int maxY, List<(int x, int y)> cells)>();
        for (int i = 0; i < islands.Count; i++)
        {
            if (i == mainIdx) continue;
            int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
            foreach (var c in islands[i])
            {
                if (c.x < minX) minX = c.x;
                if (c.x > maxX) maxX = c.x;
                if (c.y < minY) minY = c.y;
                if (c.y > maxY) maxY = c.y;
            }
            satellites.Add((minX, maxX, minY, maxY, islands[i]));
        }

        Assert.Equal(4, satellites.Count);

        int leftCount = 0, rightCount = 0;
        foreach (var sat in satellites)
        {
            int width = sat.maxX - sat.minX + 1;
            float radius = width * 0.5f;
            Assert.InRange(radius, 5f, 9f);

            bool onLeft = sat.maxX < mainMinX;
            bool onRight = sat.minX > mainMaxX;
            Assert.True(onLeft || onRight, $"satellite [{sat.minX}..{sat.maxX}] should be clearly off main rims [{mainMinX}..{mainMaxX}]");
            if (onLeft) leftCount++; else rightCount++;

            // Both edge-to-edge gap and center offset from the nearest main rim sit in [12..25] blocks.
            int gap = onLeft ? (mainMinX - 1 - sat.maxX) : (sat.minX - 1 - mainMaxX);
            float center = 0.5f * (sat.minX + sat.maxX);
            float centerDistFromRim = onLeft ? (mainMinX - 0.5f - center) : (center - (mainMaxX + 0.5f));
            Assert.InRange(gap, 12, 25);
            Assert.InRange(centerDistFromRim, 12f, 25f);

            // Clear void below keel down to VoidY (well above the kill plane).
            Assert.True(voidRow - sat.maxY > 25, $"satellite keel y={sat.maxY} too close to voidRow={voidRow}");

            // Every column of the satellite has dirt turf on top over a stone keel.
            var byCol = new Dictionary<int, List<int>>();
            foreach (var c in sat.cells)
            {
                if (!byCol.TryGetValue(c.x, out var ys)) byCol[c.x] = ys = new List<int>();
                ys.Add(c.y);
            }
            foreach (var (col, ys) in byCol)
            {
                ys.Sort();
                Assert.Equal(sat.minY, ys[0]);
                Assert.Equal(TileType.Dirt, g1.Chunks.GetCellType(col, ys[0]));
                bool sawStone = false;
                foreach (int r in ys)
                {
                    var t = g1.Chunks.GetCellType(col, r);
                    if (t == TileType.Stone) sawStone = true;
                    else Assert.True(t == TileType.Dirt && !sawStone, $"sat col {col} row {r}: {t} under stone");
                }
                Assert.True(sawStone, $"satellite col {col} should have stone beneath dirt");
            }
        }

        Assert.Equal(2, leftCount);
        Assert.Equal(2, rightCount);
    }
}
