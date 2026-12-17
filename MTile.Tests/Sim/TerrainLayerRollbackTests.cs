using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// A full Simulation rolled back on every frame while -1 trunks and +1 leaves are being
// slashed, peeled and thrown, compared bit for bit by checksum with an untouched run
// (Plans/TODO_GROUP_D_PLAN.md §4.1). The scripted fight is checked to actually reach
// the layers, so a quiet run can't pass for a covered one.
public class TerrainLayerRollbackTests(ITestOutputHelper output)
{
    private const float T = Chunk.TileSize;
    private const int Frames = 320;
    private const int Surface = 12;

    private static Vector2 Cell(float gtx, float gty) => new((gtx + 0.5f) * T, (gty + 0.5f) * T);

    private static Simulation Build()
    {
        var rows = new List<string>();
        for (int y = 0; y < Surface; y++) rows.Add(new string('O', 48));
        for (int y = 0; y < 5; y++) rows.Add(new string('X', 48));
        var map = SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);
        // Dirt topsoil with leaves in front of it, a trunk with a canopy, and a stacked cell
        // (leaf over stone over trunk) hanging in the air.
        for (int x = 14; x <= 26; x++)
        {
            map.EditorSetCell(x, Surface, TileState.Solid, TileType.Dirt);
            for (int y = Surface; y <= Surface + 1; y++) map.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
        }
        for (int y = 5; y < Surface; y++) map.EditorSetCell(21, y, TileState.Solid, TileType.Wood);
        for (int x = 18; x <= 24; x++)
            for (int y = 3; y <= 6; y++) map.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
        map.EditorSetCell(17, 7, TileState.Solid, TileType.Wood);
        map.EditorSetCell(17, 7, TileState.Solid, TileType.Stone);
        map.EditorSetCell(17, 7, TileState.Solid, TileType.Leaves);
        float standY = Surface * T - PlayerCharacter.Radius - MovementConfig.Current.FoldHoverOffset;
        return new Simulation(map, new Vector2(17.5f * T, standY));
    }

    // Peel the leaves in front of the ground and throw them, peel and throw part of the
    // trunk, then slash the canopy (where it hangs over the trunk too) and the hanging stack.
    private static PlayerInput[] Script()
    {
        var p = new PlayerInput[Frames];
        var leaf = Cell(18, Surface);
        var leafTo = leaf + new Vector2(-3f * T, -4f * T);
        var trunk = Cell(21, 10);
        var trunkTo = trunk + new Vector2(-4f * T, -2f * T);
        for (int f = 0; f < Frames; f++)
        {
            var i = new PlayerInput { MouseWorldPosition = leaf };
            if (f >= 10 && f < 28) i = new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = leaf };
            else if (f >= 28 && f < 42)
                i = new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = Vector2.Lerp(leaf, leafTo, (f - 27) / 14f) };
            else if (f >= 64 && f < 84) i = new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = trunk };
            else if (f >= 84 && f < 100)
                i = new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = Vector2.Lerp(trunk, trunkTo, (f - 83) / 16f) };
            else if (f >= 124 && f < 300)
            {
                // The canopy where it hangs over the trunk, the canopy, the hanging stack.
                var aim = ((f - 124) / 14 % 3) switch { 0 => Cell(21, 6), 1 => Cell(19, 5), _ => Cell(17, 7) };
                i = new PlayerInput { LeftClick = (f - 124) % 14 < 2, MouseWorldPosition = aim, Right = f < 134 };
            }
            p[f] = i;
        }
        return p;
    }

    private static int Count(ChunkMap m, TileZLayer z)
    {
        int n = 0;
        for (int x = 0; x < 48; x++)
            for (int y = 0; y < Surface + 5; y++)
                if (m.IsSolidCell(x, y, z)) n++;
        return n;
    }

    [Fact]
    public void LayeredFight_RolledBackEveryFrame_MatchesTheUntouchedRun()
    {
        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        cfg.BlockPeelEnabled = true;
        try
        {
            var input = Script();
            var sums = new ulong[Frames];
            var reference = Build();
            int front0 = Count(reference.Chunks, TileZLayer.Foreground), back0 = Count(reference.Chunks, TileZLayer.Background);
            var clods = new HashSet<TileType>();
            bool layerDamaged = false;
            for (int f = 0; f < Frames; f++)
            {
                reference.Step(input[f]);
                sums[f] = reference.Checksum();
                foreach (var e in reference.Entities)
                    if (e is LobbedAreaProjectile b && b.HarvestBlocks > 0 && clods.Add(b.TileType))
                        output.WriteLine($"frame {f}: {b.TileType} clod of {b.HarvestBlocks}");
                foreach (var k in reference.Chunks.Damage.Damaged.Keys)
                    if (k.z != TileZLayer.Mid) layerDamaged = true;
            }
            int front1 = Count(reference.Chunks, TileZLayer.Foreground), back1 = Count(reference.Chunks, TileZLayer.Background);
            output.WriteLine($"front {front0}->{front1}, back {back0}->{back1}, clods [{string.Join(' ', clods)}], layer damage seen {layerDamaged}");
            Assert.True(front1 < front0, "the fight should break leaves");
            Assert.True(back1 < back0 || layerDamaged, "the fight should reach the trunk");
            Assert.Contains(TileType.Dirt, clods);
            Assert.DoesNotContain(TileType.Leaves, clods);
            Assert.DoesNotContain(TileType.Wood, clods);

            var sim = Build();
            var rng = new Random(7);
            for (int f = 0; f < Frames; f++)
            {
                var snap = sim.Snapshot();
                int depth = rng.Next(1, 9);
                for (int d = 0; d < depth; d++) sim.Step(input[rng.Next(Frames)]);
                sim.Restore(snap);
                if (snap.Terrain != null) sim.TrimTerrainJournal(snap.Terrain.JournalMark);
                sim.Step(input[f]);
                Assert.True(sim.Checksum() == sums[f], $"rolled-back run first differs at frame {f}");
            }
        }
        finally { cfg.BlockPeelEnabled = prevPeel; }
    }
}
