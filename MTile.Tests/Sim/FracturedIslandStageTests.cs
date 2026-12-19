using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// The 'fractured_island' stage (Stages/FracturedIslandStage.cs): crumbled, cracked floating
// island slabs split by through-fissures and chasms, pre-damaged fault lines, crumbled debris,
// and a void kill plane below.
public class FracturedIslandStageTests
{
    private static Simulation NewSim()
        => new(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("fractured_island"));

    private static (int x, int y) Cell(Vector2 p)
        => ((int)MathF.Floor(p.X / Chunk.TileSize), (int)MathF.Floor(p.Y / Chunk.TileSize));

    [Fact]
    public void BothPlayersSpawnSafelyAndStayGrounded()
    {
        var stage = Stages.Get("fractured_island");
        Assert.Equal("fractured_island", stage.Name);
        var g = NewSim();
        Assert.True(g.Versus);
        Assert.False(float.IsPositiveInfinity(g.VoidY));

        for (int i = 0; i < 120; i++) g.Step(default, default);

        var p0 = g.Player;
        var p1 = g.SecondaryPlayers[0].Player;
        Assert.True(p0.IsAlive && p1.IsAlive);
        Assert.Equal(0, g.PlayerDeaths);
        Assert.True(p0.IsGrounded && p1.IsGrounded);
        Assert.True(MathF.Abs(p0.Body.Velocity.Y) < 5f && MathF.Abs(p1.Body.Velocity.Y) < 5f);
        Assert.True(MathF.Abs(p1.Body.Position.Y - p0.Body.Position.Y) < 4f);
        Assert.True(p0.Body.Position.Y < g.VoidY && p1.Body.Position.Y < g.VoidY);
    }

    [Fact]
    public void HasMultipleSeparatedSlabsThroughFissuresAndCrumbledMaterials()
    {
        var g = NewSim();
        const int W = 160, H = 96;
        int voidRow = (int)(g.VoidY / Chunk.TileSize);

        // Flood-fill 4-connected solid components and tally material types.
        var compId = new int[W, H];
        var compSizes = new List<int>();
        var compBounds = new List<(int minX, int maxX, int minY, int maxY)>();
        var materials = new HashSet<TileType>();
        int[] dx = { -1, 1, 0, 0 };
        int[] dy = { 0, 0, -1, 1 };

        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (compId[x, y] != 0 || g.Chunks.GetCellState(x, y) != TileState.Solid) continue;
                int id = compSizes.Count + 1;
                int count = 0;
                int minX = x, maxX = x, minY = y, maxY = y;
                var q = new Queue<(int x, int y)>();
                compId[x, y] = id;
                q.Enqueue((x, y));
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    count++;
                    materials.Add(g.Chunks.GetCellType(cur.x, cur.y));
                    if (cur.x < minX) minX = cur.x;
                    if (cur.x > maxX) maxX = cur.x;
                    if (cur.y < minY) minY = cur.y;
                    if (cur.y > maxY) maxY = cur.y;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = cur.x + dx[k], ny = cur.y + dy[k];
                        if (nx < 0 || nx >= W || ny < 0 || ny >= H) continue;
                        if (compId[nx, ny] != 0 || g.Chunks.GetCellState(nx, ny) != TileState.Solid) continue;
                        compId[nx, ny] = id;
                        q.Enqueue((nx, ny));
                    }
                }
                compSizes.Add(count);
                compBounds.Add((minX, maxX, minY, maxY));
            }

        // Expect 5 main slabs + floating shards & calved keel debris (>= 10 separated components).
        Assert.True(compSizes.Count >= 10, $"expected >= 10 separated slabs/debris chunks, got {compSizes.Count}");

        // Distinct stepped deck heights across the main slabs (elevated keystone, spawn decks, slumped outer wings).
        var majorSlabs = new List<(int minX, int maxX, int minY, int maxY)>();
        for (int i = 0; i < compBounds.Count; i++)
            if (compBounds[i].maxX - compBounds[i].minX + 1 >= 10)
                majorSlabs.Add(compBounds[i]);
        Assert.Equal(5, majorSlabs.Count);

        var distinctTops = new HashSet<int>();
        foreach (var s in majorSlabs) distinctTops.Add(s.minY);
        Assert.True(distinctTops.Count >= 3, $"expected >= 3 stepped slab elevations, got {distinctTops.Count}");

        // P1 and P2 stand on DIFFERENT separated slabs (split by inner fissures and center keystone).
        var (p0x, p0y) = Cell(g.Player.Body.Position);
        var (p1x, p1y) = Cell(g.SecondaryPlayers[0].Player.Body.Position);
        while (g.Chunks.GetCellState(p0x, p0y) != TileState.Solid) p0y++;
        while (g.Chunks.GetCellState(p1x, p1y) != TileState.Solid) p1y++;
        Assert.NotEqual(compId[p0x, p0y], compId[p1x, p1y]);

        // Verify a continuous open air path exists through the left inner fissure from sky to void.
        bool reachedVoid = false;
        var airVis = new bool[W, H];
        var aq = new Queue<(int x, int y)>();
        for (int x = 67; x <= 70; x++)
        {
            Assert.Equal(TileState.Empty, g.Chunks.GetCellState(x, 38));
            airVis[x, 38] = true;
            aq.Enqueue((x, 38));
        }
        while (aq.Count > 0 && !reachedVoid)
        {
            var cur = aq.Dequeue();
            if (cur.y >= voidRow) { reachedVoid = true; break; }
            for (int k = 0; k < 4; k++)
            {
                int nx = cur.x + dx[k], ny = cur.y + dy[k];
                if (nx < 65 || nx > 73 || ny < 38 || ny >= H) continue;
                if (airVis[nx, ny] || g.Chunks.GetCellState(nx, ny) == TileState.Solid) continue;
                airVis[nx, ny] = true;
                aq.Enqueue((nx, ny));
            }
        }
        Assert.True(reachedVoid, "left inner fissure should cut continuously through to the void");

        // Crumbled geological palette: Dirt, Stone, Cobblestone, and Gravel are all present.
        Assert.Contains(TileType.Dirt, materials);
        Assert.Contains(TileType.Stone, materials);
        Assert.Contains(TileType.Cobblestone, materials);
        Assert.Contains(TileType.Gravel, materials);

        // Open void well below all terrain down to VoidY.
        int lowestSolidY = 0;
        foreach (var b in compBounds) if (b.maxY > lowestSolidY) lowestSolidY = b.maxY;
        Assert.True(voidRow - lowestSolidY > 20, $"lowest terrain row {lowestSolidY} too close to voidRow {voidRow}");
    }

    [Fact]
    public void FaultLinesCarryValidPreDamagedCrackedBlocks()
    {
        var g = NewSim();
        var damaged = g.Chunks.Damage.Damaged;
        Assert.True(damaged.Count >= 60, $"expected substantial fault cracking (>= 60 tiles), got {damaged.Count}");

        (int x, int y) sampleCracked = default;
        bool foundSample = false;

        foreach (var ((gx, gy, _), dmg) in damaged)
        {
            Assert.Equal(TileState.Solid, g.Chunks.GetCellState(gx, gy));
            var type = g.Chunks.GetCellType(gx, gy);
            float maxHp = TileDamage.MaxHPFor(type);
            Assert.True(dmg > 0f && dmg < maxHp, $"tile ({gx},{gy}) {type} has out-of-range damage {dmg}/{maxHp}");
            float frac = dmg / maxHp;
            Assert.InRange(frac, 0.34f, 0.71f);
            if (!foundSample && frac >= 0.55f)
            {
                sampleCracked = (gx, gy);
                foundSample = true;
            }
        }
        Assert.True(foundSample, "expected heavily cracked fault-face tiles (>= 55% damaged)");

        // Spawn pads immediately beneath P1 and P2 remain undamaged for solid initial footing.
        var (p0x, p0y) = Cell(g.Player.Body.Position);
        while (g.Chunks.GetCellState(p0x, p0y) != TileState.Solid) p0y++;
        Assert.Equal(0f, g.Chunks.Damage.Get(p0x, p0y));

        var (p1x, p1y) = Cell(g.SecondaryPlayers[0].Player.Body.Position);
        while (g.Chunks.GetCellState(p1x, p1y) != TileState.Solid) p1y++;
        Assert.Equal(0f, g.Chunks.Damage.Get(p1x, p1y));

        // A weakened fault tile shatters under half-MaxHP impact (whereas an intact tile survives).
        var crackedType = g.Chunks.GetCellType(sampleCracked.x, sampleCracked.y);
        float halfHp = TileDamage.MaxHPFor(crackedType) * 0.50f;
        Assert.True(g.Chunks.DamageCell(sampleCracked.x, sampleCracked.y, halfHp),
            "heavily pre-damaged fault block should shatter from a 50% MaxHP hit");
        Assert.Equal(TileState.Empty, g.Chunks.GetCellState(sampleCracked.x, sampleCracked.y));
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

        // Drop well outside the outer flank debris.
        p.Body.Position = new Vector2(150 * Chunk.TileSize, start.Y);
        p.Body.Velocity = Vector2.Zero;
        int frames = 0;
        while (kos == 0 && frames < 600) { g.Step(default, default); frames++; }

        Assert.Equal(1, kos);
        Assert.Equal(who, koIndex);
        Assert.Equal(who == 0 ? 1 : 0, g.PlayerDeaths);
        Assert.True(frames > 30);
        Assert.True(p.IsAlive);
        Assert.Equal(p.MaxHealth, p.Health);
        Assert.True(Vector2.Distance(p.Body.Position, start) < 3 * Chunk.TileSize);
        var other = who == 0 ? g.SecondaryPlayers[0].Player : g.Player;
        Assert.True(other.IsAlive);
    }

    [Fact]
    public void FallingDownInnerFissure_DropsCleanlyToVoidKo()
    {
        var g = NewSim();
        for (int i = 0; i < 20; i++) g.Step(default, default);
        int kos = 0;
        g.OnPlayerKo += (idx, _) => { if (idx == 0) kos++; };

        // Position P1 directly over the left inner fissure opening (x = 68.5, y = 39).
        g.Player.Body.Position = new Vector2(68.5f * Chunk.TileSize, 39f * Chunk.TileSize);
        g.Player.Body.Velocity = Vector2.Zero;

        int frames = 0;
        while (kos == 0 && frames < 600) { g.Step(default, default); frames++; }

        Assert.Equal(1, kos);
        Assert.Equal(1, g.PlayerDeaths);
    }

    [Fact]
    public void ConstructionAndSnapshotRestore_AreBitForBitDeterministic()
    {
        var a = NewSim();
        var b = NewSim();
        Assert.Equal(a.Checksum(), b.Checksum());
        Assert.Equal(a.Chunks.Damage.Damaged.Count, b.Chunks.Damage.Damaged.Count);
        foreach (var kv in a.Chunks.Damage.Damaged)
            Assert.Equal(BitConverter.SingleToInt32Bits(kv.Value),
                         BitConverter.SingleToInt32Bits(b.Chunks.Damage.Get(kv.Key.gtx, kv.Key.gty)));

        // Step forward with movement, jumps, and swings near the fissure, then snapshot & replay.
        PlayerInput Input0(int f) => new()
        {
            Right = f % 30 < 22,
            Space = f % 25 < 4,
            LeftClick = f % 14 == 5,
            MouseWorldPosition = new Vector2((66 + (f % 5)) * Chunk.TileSize, 41 * Chunk.TileSize),
        };
        PlayerInput Input1(int f) => new()
        {
            Left = f % 28 < 18,
            Space = f % 22 < 3,
            LeftClick = f % 16 == 7,
            MouseWorldPosition = new Vector2((93 - (f % 5)) * Chunk.TileSize, 41 * Chunk.TileSize),
        };

        for (int f = 0; f < 40; f++) a.Step(Input0(f), Input1(f));

        // Also shatter a pre-damaged tile right after snapshot to exercise journal + damage rewind.
        var snap = a.Snapshot();
        var damagedBefore = new Dictionary<(int gtx, int gty), int>();
        foreach (var kv in a.Chunks.Damage.Damaged)
            damagedBefore[(kv.Key.gtx, kv.Key.gty)] = BitConverter.SingleToInt32Bits(kv.Value);

        for (int f = 40; f < 140; f++)
        {
            if (f == 50)
            {
                // Break a fault wall block mid-run so both dense grid and sparse Damage mutate.
                a.Chunks.DamageCell(66, 41, 100f);
                a.Chunks.DamageCell(79, 41, 0.25f);
            }
            a.Step(Input0(f), Input1(f));
        }

        ulong expectedSum = a.Checksum();
        var expectedP0 = a.Player.Body.Position;
        var expectedP1 = a.SecondaryPlayers[0].Player.Body.Position;
        var expectedDmg = new Dictionary<(int gtx, int gty), int>();
        foreach (var kv in a.Chunks.Damage.Damaged)
            expectedDmg[(kv.Key.gtx, kv.Key.gty)] = BitConverter.SingleToInt32Bits(kv.Value);

        // Restore and verify immediate state matches the snapshot exactly (including pre-damaged blocks).
        a.Restore(snap);
        Assert.Equal(damagedBefore.Count, a.Chunks.Damage.Damaged.Count);
        foreach (var kv in damagedBefore)
            Assert.Equal(kv.Value, BitConverter.SingleToInt32Bits(a.Chunks.Damage.Get(kv.Key.gtx, kv.Key.gty)));

        // Re-run identical timeline and verify bit-for-bit match.
        for (int f = 40; f < 140; f++)
        {
            if (f == 50)
            {
                a.Chunks.DamageCell(66, 41, 100f);
                a.Chunks.DamageCell(79, 41, 0.25f);
            }
            a.Step(Input0(f), Input1(f));
        }

        Assert.Equal(expectedSum, a.Checksum());
        Assert.Equal(expectedP0, a.Player.Body.Position);
        Assert.Equal(expectedP1, a.SecondaryPlayers[0].Player.Body.Position);
        Assert.Equal(expectedDmg.Count, a.Chunks.Damage.Damaged.Count);
        foreach (var kv in expectedDmg)
            Assert.Equal(kv.Value, BitConverter.SingleToInt32Bits(a.Chunks.Damage.Get(kv.Key.gtx, kv.Key.gty)));
    }
}
