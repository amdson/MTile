using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Player placement-order enforcement for sprouts (World/ChunkMap.cs, TileSproutNode.cs):
// When a player's sprout outlines contact another surface (far wall, floor, or earlier
// part of the same build), blocks must NOT back-ignite or grow backwards along the
// sprout path — they must grow strictly in player placement order.
public class BlockSproutOrderTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;
    private static float Ts => Chunk.TileSize;

    // Wall A at col 0, Wall B at col `wallB`, open corridor between them.
    private static ChunkMap TwoWalls(int wallB, int rows = 6)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c <= wallB; c++)
                sb.Append(c == 0 || c == wallB ? 'X' : 'O');
            sb.Append('\n');
        }
        return SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
    }

    // Flat floor at `floorRow`, open sky above.
    private static ChunkMap FlatFloor(int width = 40, int floorRow = 12)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < floorRow + 2; r++)
            sb.Append(r >= floorRow ? new string('X', width) : new string('O', width)).Append('\n');
        return SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
    }

    // Step `map` frame-by-frame until all cells in `path` are Solid (or maxFrames hit),
    // recording the first frame each cell started Growing, the Faces it grew from, and
    // the frame it became Solid.
    private static (Dictionary<(int, int), int> growFrame,
                    Dictionary<(int, int), SproutFaces> growFaces,
                    Dictionary<(int, int), int> solidFrame)
        TrackGrowth(ChunkMap map, IReadOnlyList<(int x, int y)> path, int maxFrames = 600)
    {
        var growFrame  = new Dictionary<(int, int), int>();
        var growFaces  = new Dictionary<(int, int), SproutFaces>();
        var solidFrame = new Dictionary<(int, int), int>();

        void Sample(int f)
        {
            foreach (var cell in path)
            {
                if (!growFrame.ContainsKey(cell)
                    && map.Graph.TryGet(cell.x, cell.y, out var node)
                    && node.Status == TileSproutStatus.Growing)
                {
                    growFrame[cell] = f;
                    growFaces[cell] = node.Faces;
                }
                if (!solidFrame.ContainsKey(cell)
                    && map.GetCellState(cell.x, cell.y) == TileState.Solid)
                {
                    solidFrame[cell] = f;
                }
            }
        }

        Sample(0);
        for (int f = 1; f <= maxFrames && solidFrame.Count < path.Count; f++)
        {
            map.TickSprouts(Dt);
            Sample(f);
        }
        return (growFrame, growFaces, solidFrame);
    }

    [Theory]
    [InlineData(SproutSource.Place)]
    [InlineData(SproutSource.Paint)]
    public void BridgeOutlinesContactingFarWall_GrowStrictlyInPlacementOrder(SproutSource source)
    {
        var map = TwoWalls(wallB: 6);
        var path = new (int x, int y)[] { (1, 2), (2, 2), (3, 2), (4, 2), (5, 2) };

        var nodes = new List<TileSproutNode>();
        foreach (var (x, y) in path)
        {
            var n = map.TryRequestTile(x, y, TileType.Stone, owner: BlockOwnership.Player1, source: source);
            Assert.NotNull(n);
            nodes.Add(n);
        }

        // Only (1,2) starts Growing immediately off Wall A; (5,2) touches Wall B but MUST
        // stay Pending behind (4,2) rather than back-igniting from Wall B.
        Assert.Equal(TileSproutStatus.Growing, nodes[0].Status);
        Assert.Equal(SproutFaces.Left, nodes[0].Faces);
        for (int i = 1; i < nodes.Count; i++)
            Assert.Equal(TileSproutStatus.Pending, nodes[i].Status);

        var (growFrame, growFaces, solidFrame) = TrackGrowth(map, path);

        for (int i = 0; i < path.Length; i++)
        {
            var c = path[i];
            Assert.True(growFrame.ContainsKey(c), $"cell {c} never started growing");
            Assert.True(solidFrame.ContainsKey(c), $"cell {c} never solidified");
            output.WriteLine($"{source} {c}: grow@{growFrame[c]} ({growFaces[c]}), solid@{solidFrame[c]}");
            // Every block in the bridge must grow forward from Left, never backwards from Wall B.
            Assert.Equal(SproutFaces.Left, growFaces[c]);
            if (i > 0)
            {
                var prev = path[i - 1];
                Assert.True(growFrame[c] > growFrame[prev],
                    $"{c} started growing at frame {growFrame[c]} before predecessor {prev} ({growFrame[prev]})");
                Assert.True(solidFrame[c] > solidFrame[prev],
                    $"{c} solidified at frame {solidFrame[c]} before predecessor {prev} ({solidFrame[prev]})");
            }
        }
    }

    [Fact]
    public void TwoCellBridge_BetweenOppositeWalls_GrowsInPlacementOrder()
    {
        var map = TwoWalls(wallB: 3);
        var path = new (int x, int y)[] { (1, 2), (2, 2) };

        var n1 = map.TryRequestTile(1, 2, TileType.Stone, owner: BlockOwnership.Player1, source: SproutSource.Place);
        var n2 = map.TryRequestTile(2, 2, TileType.Stone, owner: BlockOwnership.Player1, source: SproutSource.Place);
        Assert.NotNull(n1);
        Assert.NotNull(n2);

        // Even with only 1 Growing cell between walls, cell 2 contacting Wall B waits for cell 1.
        Assert.Equal(TileSproutStatus.Growing, n1.Status);
        Assert.Equal(TileSproutStatus.Pending, n2.Status);

        var (growFrame, growFaces, solidFrame) = TrackGrowth(map, path);
        Assert.Equal(SproutFaces.Left, growFaces[(1, 2)]);
        Assert.Equal(SproutFaces.Left, growFaces[(2, 2)]);
        Assert.True(growFrame[(2, 2)] > growFrame[(1, 2)]);
        Assert.True(solidFrame[(2, 2)] > solidFrame[(1, 2)]);
    }

    [Fact]
    public void ArchContactingFloorMidwayAndContinuing_GrowsStrictlyInPlacementOrder()
    {
        var map = FlatFloor(width: 12, floorRow: 6);
        var path = new (int x, int y)[]
        {
            (1, 5), // anchor on floor
            (1, 4), (1, 3),
            (2, 3), (3, 3), (4, 3),
            (4, 4),
            (4, 5), // contacts floor at far leg of arch
            (5, 5), (6, 5), // continues along floor past touchdown
        };

        for (int i = 0; i < path.Length; i++)
        {
            var (x, y) = path[i];
            var n = map.TryRequestTile(x, y, TileType.Dirt, owner: BlockOwnership.Player1, source: SproutSource.Place);
            Assert.NotNull(n);
            Assert.Equal(i == 0 ? TileSproutStatus.Growing : TileSproutStatus.Pending, n.Status);
        }

        var (growFrame, growFaces, solidFrame) = TrackGrowth(map, path);
        for (int i = 0; i < path.Length; i++)
        {
            var c = path[i];
            Assert.True(solidFrame.ContainsKey(c), $"cell {c} never solidified");
            output.WriteLine($"{c}: grow@{growFrame[c]} ({growFaces[c]}), solid@{solidFrame[c]}");
            if (i > 0)
            {
                var prev = path[i - 1];
                Assert.True(growFrame[c] > growFrame[prev],
                    $"{c} grew at frame {growFrame[c]} before {prev} ({growFrame[prev]})");
                Assert.True(solidFrame[c] > solidFrame[prev],
                    $"{c} solidified at frame {solidFrame[c]} before {prev} ({solidFrame[prev]})");
            }
        }
        // Touchdown cell grows downward from the arch above, not upward out of the floor.
        Assert.Equal(SproutFaces.Above, growFaces[(4, 5)]);
        Assert.Equal(SproutFaces.Left, growFaces[(5, 5)]);
        Assert.Equal(SproutFaces.Left, growFaces[(6, 5)]);
    }

    [Fact]
    public void SelfTouchingHairpinLoop_StillGrowsStrictlyInPlacementOrder()
    {
        var map = FlatFloor(width: 10, floorRow: 5);
        // Tight hairpin: (3,3) is 4-adjacent to (2,3) and (3,4) is 4-adjacent to (2,4) AND floor.
        var path = new (int x, int y)[]
        {
            (2, 4), (2, 3), (2, 2),
            (3, 2), (3, 3), (3, 4),
        };

        for (int i = 0; i < path.Length; i++)
        {
            var n = map.TryRequestTile(path[i].x, path[i].y, TileType.Stone, owner: BlockOwnership.Player1);
            Assert.NotNull(n);
            Assert.Equal(i == 0 ? TileSproutStatus.Growing : TileSproutStatus.Pending, n.Status);
        }

        var (growFrame, _, solidFrame) = TrackGrowth(map, path);
        for (int i = 1; i < path.Length; i++)
        {
            Assert.True(growFrame[path[i]] > growFrame[path[i - 1]],
                $"hairpin cell {path[i]} grew at {growFrame[path[i]]} before {path[i - 1]} ({growFrame[path[i - 1]]})");
            Assert.True(solidFrame[path[i]] > solidFrame[path[i - 1]],
                $"hairpin cell {path[i]} solidified at {solidFrame[path[i]]} before {path[i - 1]} ({solidFrame[path[i - 1]]})");
        }
    }

    [Fact]
    public void BreakingBridgeRoot_PrunesContactingTail_NoBackwardsGrowthFromFarWall()
    {
        var map = TwoWalls(wallB: 5);
        var n1 = map.TryRequestTile(1, 2, TileType.Stone, owner: BlockOwnership.Player1);
        var n2 = map.TryRequestTile(2, 2, TileType.Stone, owner: BlockOwnership.Player1);
        var n3 = map.TryRequestTile(3, 2, TileType.Stone, owner: BlockOwnership.Player1);
        var n4 = map.TryRequestTile(4, 2, TileType.Stone, owner: BlockOwnership.Player1); // touches Wall B
        Assert.Equal(TileSproutStatus.Growing, n1.Status);
        Assert.Equal(TileSproutStatus.Pending, n2.Status);
        Assert.Equal(TileSproutStatus.Pending, n3.Status);
        Assert.Equal(TileSproutStatus.Pending, n4.Status);

        // Destroy the root wall anchor (0,2): n1 cancels and the entire stranded outline
        // (including n4 beside Wall B) must prune rather than deadlocking or growing backwards.
        Assert.True(map.BreakCell(0, 2));
        Assert.Empty(map.Graph.Growing);

        for (int f = 0; f < 30; f++) map.TickSprouts(Dt);

        Assert.Empty(map.Graph.Pending);
        Assert.Empty(map.Graph.Growing);
        for (int x = 1; x <= 4; x++)
            Assert.Equal(TileState.Empty, map.GetCellState(x, 2));
    }

    [Fact]
    public void LaterSolidifyingBlock_NeverPromotesEarlierOutlineBackwards()
    {
        var map = TwoWalls(wallB: 5);
        // Player 1 lays a slow Shift-place bridge from Wall A across (1,2)->(2,2)->(3,2).
        var p1 = map.TryRequestTile(1, 2, TileType.Stone, owner: BlockOwnership.Player1, source: SproutSource.Place);
        var p2 = map.TryRequestTile(2, 2, TileType.Stone, owner: BlockOwnership.Player1, source: SproutSource.Place);
        var p3 = map.TryRequestTile(3, 2, TileType.Stone, owner: BlockOwnership.Player1, source: SproutSource.Place);

        // Player 2 places a fast paint block at (4,2) off Wall B AFTER p3 was requested.
        // Player 2's block finishes first — it must NOT promote p3 backwards!
        var rival = map.TryRequestTile(4, 2, TileType.Stone, owner: BlockOwnership.Player2, source: SproutSource.Paint);
        Assert.NotNull(p1);
        Assert.NotNull(p2);
        Assert.NotNull(p3);
        Assert.NotNull(rival);
        Assert.Equal(TileSproutStatus.Growing, rival.Status);

        // Tick until Player 2's block is Solid while p1 is still Growing.
        int f = 0;
        while (map.GetCellState(4, 2) != TileState.Solid && f < 60)
        {
            map.TickSprouts(Dt);
            f++;
        }
        Assert.Equal(TileState.Solid, map.GetCellState(4, 2));
        Assert.Equal(TileSproutStatus.Growing, p1.Status);
        Assert.Equal(TileSproutStatus.Pending, p2.Status);
        Assert.Equal(TileSproutStatus.Pending, p3.Status);

        // Continue to completion: p1 -> p2 -> p3 grows strictly forward from Wall A.
        var (growFrame, growFaces, solidFrame) = TrackGrowth(map, new[] { (1, 2), (2, 2), (3, 2) });
        Assert.Equal(SproutFaces.Left, growFaces[(2, 2)]);
        Assert.Equal(SproutFaces.Left, growFaces[(3, 2)]);
        Assert.True(growFrame[(3, 2)] > growFrame[(2, 2)]);
        Assert.True(solidFrame[(3, 2)] > solidFrame[(2, 2)]);
    }

    [Fact]
    public void ShiftRmbArchSweep_GrowsInPlayerPlacementOrderEndToEnd()
    {
        const int floorRow = 14;
        var terrain = FlatFloor(width: 40, floorRow: floorRow);
        var spawn = new Vector2(8.5f * Ts, floorRow * Ts - PlayerCharacter.Radius - 1f);
        var sim = new Simulation(terrain, spawn);

        // Settle player.
        var p0 = new Vector2(10.5f * Ts, (floorRow - 1) * Ts + 0.5f * Ts);
        for (int f = 0; f < 15; f++) sim.Step(new PlayerInput { MouseWorldPosition = p0 });

        // Fast Shift+RMB arch: up 5 cells, across 8 cells, back down onto the floor.
        var waypoints = new[]
        {
            new Vector2(10.5f * Ts, (floorRow - 1) * Ts + 0.5f * Ts),
            new Vector2(10.5f * Ts, (floorRow - 6) * Ts + 0.5f * Ts),
            new Vector2(18.5f * Ts, (floorRow - 6) * Ts + 0.5f * Ts),
            new Vector2(18.5f * Ts, (floorRow - 1) * Ts + 0.5f * Ts),
        };

        var placementOrder = new List<(int x, int y)>();
        var seen = new HashSet<(int x, int y)>();
        var growFrame = new Dictionary<(int x, int y), int>();
        var solidFrame = new Dictionary<(int x, int y), int>();

        void Record(int frame)
        {
            foreach (var n in terrain.Graph.Growing)
            {
                var key = (n.Gtx, n.Gty);
                if (seen.Add(key)) placementOrder.Add(key);
                if (!growFrame.ContainsKey(key)) growFrame[key] = frame;
            }
            foreach (var n in terrain.Graph.Pending)
            {
                var key = (n.Gtx, n.Gty);
                if (seen.Add(key)) placementOrder.Add(key);
            }
            foreach (var key in placementOrder)
                if (!solidFrame.ContainsKey(key) && terrain.GetCellState(key.x, key.y) == TileState.Solid)
                    solidFrame[key] = frame;
        }

        // Sweep all 4 waypoints in 4 frames (so the entire arch outline is laid before
        // even the first block finishes), then release and watch it grow.
        for (int f = 0; f < 400; f++)
        {
            sim.Player.Abilities.Meters.BuildMove = BuildMeters.MoveMax;
            bool placing = f < waypoints.Length;
            var cursor = placing ? waypoints[f] : waypoints[^1];
            sim.Step(new PlayerInput { MouseWorldPosition = cursor, RightClick = placing, Shift = placing });
            Record(f);
            if (!placing && terrain.Graph.Growing.Count == 0 && terrain.Graph.Pending.Count == 0)
                break;
        }

        output.WriteLine($"arch laid {placementOrder.Count} cells");
        Assert.True(placementOrder.Count >= 18, $"expected full arch, got {placementOrder.Count} cells");
        Assert.Contains((18, floorRow - 1), placementOrder); // touchdown cell on far floor

        // Every cell in the arch must start growing and solidify in non-decreasing placement order,
        // and the far touchdown cell must grow AFTER the crest cells.
        for (int i = 1; i < placementOrder.Count; i++)
        {
            var prev = placementOrder[i - 1];
            var cur  = placementOrder[i];
            Assert.True(growFrame[cur] >= growFrame[prev],
                $"cell {cur} (#{i}) grew at frame {growFrame[cur]} before {prev} (#{i - 1}, frame {growFrame[prev]})");
            Assert.True(solidFrame[cur] >= solidFrame[prev],
                $"cell {cur} (#{i}) solidified at frame {solidFrame[cur]} before {prev} (#{i - 1}, frame {solidFrame[prev]})");
        }
        Assert.True(growFrame[(18, floorRow - 1)] > growFrame[(14, floorRow - 6)],
            "touchdown cell on far floor must not back-ignite ahead of arch crest");
    }

    [Fact]
    public void PlainRmbPaintBridge_ContactingFarWall_DoesNotGrowBackwards()
    {
        // Corridor with Wall A at col 4, Wall B at col 12, floor at row 10.
        // Player stands near Wall A and sweeps Plain RMB horizontally at row 6 across to Wall B.
        const int wallA = 4, wallB = 12, floorRow = 10, bridgeRow = 6;
        var sb = new StringBuilder();
        for (int r = 0; r < 12; r++)
        {
            for (int c = 0; c < 16; c++)
                sb.Append(r >= floorRow || c == wallA || c == wallB ? 'X' : 'O');
            sb.Append('\n');
        }
        var terrain = SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
        var spawn = new Vector2(5.5f * Ts, floorRow * Ts - PlayerCharacter.Radius - 1f);
        var sim = new Simulation(terrain, spawn);

        var startPt = new Vector2((wallA + 1.5f) * Ts, (bridgeRow + 0.5f) * Ts);
        var endPt   = new Vector2((wallB - 0.5f) * Ts, (bridgeRow + 0.5f) * Ts);
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput { MouseWorldPosition = startPt });

        var growFrame = new Dictionary<(int x, int y), int>();
        var placeOrder = new Dictionary<(int x, int y), int>();

        void Record(int frame)
        {
            foreach (var n in terrain.Graph.Growing)
            {
                var k = (n.Gtx, n.Gty);
                placeOrder.TryAdd(k, n.PlaceOrder);
                growFrame.TryAdd(k, frame);
            }
            foreach (var n in terrain.Graph.Pending)
                placeOrder.TryAdd((n.Gtx, n.Gty), n.PlaceOrder);
        }

        // Sweep across the gap and hold long enough for the critically-damped paint ball
        // (SmoothTime = 0.12s) to carry all the way to Wall B, then release and settle.
        for (int f = 0; f < 220; f++)
        {
            sim.Player.Abilities.Meters.BuildMove = BuildMeters.MoveMax;
            bool painting = f < 36;
            float t = Math.Clamp(f / 14f, 0f, 1f);
            var cursor = Vector2.Lerp(startPt, endPt, t);
            sim.Step(new PlayerInput { MouseWorldPosition = cursor, RightClick = painting });
            Record(f);
        }

        // Verify the bridge reached Wall B and cells along bridgeRow grew in placement order.
        var bridge = new List<(int x, int y)>();
        for (int x = wallA + 1; x < wallB; x++)
        {
            Assert.Equal(TileState.Solid, terrain.GetCellState(x, bridgeRow));
            bridge.Add((x, bridgeRow));
        }

        // Sort bridge cells by their actual placement order and verify growth-start never went backwards.
        bridge.Sort((a, b) => placeOrder[a].CompareTo(placeOrder[b]));
        for (int i = 0; i < bridge.Count; i++)
            output.WriteLine($"bridge {bridge[i]}: order={placeOrder[bridge[i]]}, grow@{growFrame[bridge[i]]}");

        var farCell = (wallB - 1, bridgeRow);
        var midCell = (wallA + 3, bridgeRow);
        Assert.True(placeOrder[farCell] > placeOrder[midCell], "paint sweep should place mid bridge before far wall cell");
        Assert.True(growFrame[farCell] >= growFrame[midCell],
            $"far wall cell {farCell} grew at frame {growFrame[farCell]} before mid bridge {midCell} ({growFrame[midCell]})");
    }

    [Fact]
    public void SnapshotRestore_PreservesSproutOrderAndDeferredFaces_BitForBit()
    {
        var terrain = TwoWalls(wallB: 6, rows: 10);
        // Add a floor at row 8 so the player can stand cleanly.
        for (int x = 0; x <= 6; x++) terrain.EditorSetCell(x, 8, TileState.Solid, TileType.Stone);
        var sim = new Simulation(terrain, new Vector2(3.5f * Ts, 8 * Ts - PlayerCharacter.Radius - 1f));
        for (int f = 0; f < 10; f++) sim.Step(default(PlayerInput));

        // Lay a bridge contacting Wall B at (5,2).
        var path = new (int x, int y)[] { (1, 2), (2, 2), (3, 2), (4, 2), (5, 2) };
        foreach (var (x, y) in path)
            Assert.NotNull(sim.Chunks.TryRequestTile(x, y, TileType.Stone, owner: BlockOwnership.Player1, source: SproutSource.Place));

        // Advance halfway through the first block, then snapshot while (5,2) holds DeferredSolidFaces = Right.
        for (int f = 0; f < 5; f++) sim.Step(default(PlayerInput));
        Assert.True(sim.Chunks.Graph.TryGet(5, 2, out var beforeSnap));
        Assert.Equal(SproutFaces.Right, beforeSnap.DeferredSolidFaces);
        int expectedOrder = beforeSnap.PlaceOrder;

        var snap = sim.Snapshot();
        ulong snapChecksum = sim.Checksum();

        var liveChecksums = new List<ulong>();
        var liveSolidOrder = new List<(int x, int y)>();
        var liveSeen = new HashSet<(int x, int y)>();
        for (int f = 0; f < 120; f++)
        {
            sim.Step(default(PlayerInput));
            liveChecksums.Add(sim.Checksum());
            foreach (var c in path)
                if (sim.Chunks.GetCellState(c.x, c.y) == TileState.Solid && liveSeen.Add(c))
                    liveSolidOrder.Add(c);
        }
        Assert.Equal(path, liveSolidOrder.ToArray());

        // Restore and replay: exact checksum + DeferredSolidFaces + PlaceOrder + solid order match.
        sim.Restore(snap);
        Assert.Equal(snapChecksum, sim.Checksum());
        Assert.True(sim.Chunks.Graph.TryGet(5, 2, out var afterRestore));
        Assert.Equal(SproutFaces.Right, afterRestore.DeferredSolidFaces);
        Assert.Equal(expectedOrder, afterRestore.PlaceOrder);

        var replayChecksums = new List<ulong>();
        var replaySolidOrder = new List<(int x, int y)>();
        var replaySeen = new HashSet<(int x, int y)>();
        for (int f = 0; f < 120; f++)
        {
            sim.Step(default(PlayerInput));
            replayChecksums.Add(sim.Checksum());
            foreach (var c in path)
                if (sim.Chunks.GetCellState(c.x, c.y) == TileState.Solid && replaySeen.Add(c))
                    replaySolidOrder.Add(c);
        }
        Assert.Equal(liveChecksums, replayChecksums);
        Assert.Equal(liveSolidOrder, replaySolidOrder);
    }
}
