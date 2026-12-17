using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// Z-layer data model (Plans/TODO_GROUP_D_PLAN.md §2.1–2.5, phase 1): three layers per
// cell, layer-aware sprouts, top-first stack damage, journal / hash / dense capture over
// every layer, and the #BG / #FG chunk-file sections.
public class TerrainZLayerTests
{
    private const float Dt = 1f / 60f;
    private static readonly TileZLayer[] Layers = { TileZLayer.Background, TileZLayer.Mid, TileZLayer.Foreground };

    private static float Hp(TileType t) => MaterialStrengths.MaxHPFor(t);

    // A small stacked cell at (5, 5): Wood on -1, Dirt on 0, Leaves on +1.
    private static ChunkMap Stack(int x = 5, int y = 5)
    {
        var m = new ChunkMap();
        Assert.True(m.EditorSetCell(x, y, TileState.Solid, TileType.Wood));
        Assert.True(m.EditorSetCell(x, y, TileState.Solid, TileType.Dirt));
        Assert.True(m.EditorSetCell(x, y, TileState.Solid, TileType.Leaves));
        return m;
    }

    private static void Tick(ChunkMap m, int frames)
    {
        for (int i = 0; i < frames; i++) m.TickSprouts(Dt);
    }

    // Every cell of every layer, in a fixed order.
    private static string Sig(ChunkMap m)
    {
        var keys = new List<Point>();
        foreach (var c in m) keys.Add(c.ChunkPos);
        keys.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        var sb = new StringBuilder();
        foreach (var k in keys)
        {
            m.TryGet(k, out var c);
            sb.Append(k).Append(':');
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                {
                    var t = c.Tiles[tx, ty];
                    sb.Append((int)t.State).Append(',').Append((int)t.Type).Append(',').Append(t.Fluid).Append(';');
                    sb.Append((int)c.BackTiles[tx, ty].State).Append(',').Append((int)c.BackTiles[tx, ty].Type).Append(';');
                    sb.Append((int)c.FrontTiles[tx, ty].State).Append(',').Append((int)c.FrontTiles[tx, ty].Type).Append('|');
                }
        }
        return sb.ToString();
    }

    [Fact]
    public void ThreeLayersStackInOneCell_TopIsForeground()
    {
        var m = Stack();
        Assert.Equal(TileType.Wood,   m.GetCellType(5, 5, TileZLayer.Background));
        Assert.Equal(TileType.Dirt,   m.GetCellType(5, 5, TileZLayer.Mid));
        Assert.Equal(TileType.Leaves, m.GetCellType(5, 5, TileZLayer.Foreground));
        foreach (var z in Layers) Assert.True(m.IsSolidCell(5, 5, z));
        // The legacy (gtx, gty) queries mean z = 0.
        Assert.Equal(TileType.Dirt, m.GetCellType(5, 5));
        Assert.True(m.IsSolidCell(5, 5));

        Assert.True(m.HasAnySolid(5, 5));
        Assert.True(m.TryGetTopSolid(5, 5, out var top, out var type));
        Assert.Equal(TileZLayer.Foreground, top);
        Assert.Equal(TileType.Leaves, type);
        Assert.True(m.TryGetTopGrabbable(5, 5, out top, out _));
        Assert.Equal(TileZLayer.Foreground, top);

        // The editor peels top first.
        Assert.True(m.EditorEraseTop(5, 5));
        Assert.Equal(TileState.Empty, m.GetCellState(5, 5, TileZLayer.Foreground));
        Assert.True(m.IsSolidCell(5, 5, TileZLayer.Mid));
        Assert.True(m.EditorEraseTop(5, 5));
        Assert.False(m.IsSolidCell(5, 5));
        Assert.True(m.IsSolidCell(5, 5, TileZLayer.Background));
        Assert.True(m.EditorEraseTop(5, 5));
        Assert.False(m.HasAnySolid(5, 5));
        Assert.False(m.EditorEraseTop(5, 5));
    }

    [Fact]
    public void MidOnlyCell_HardenedTop_IsNotGrabbable()
    {
        var m = new ChunkMap();
        m.EditorSetCell(1, 1, TileState.Solid, TileType.Hardened);
        Assert.False(m.TryGetTopGrabbable(1, 1, out _, out _));
        Assert.False(m.TryGetTopSolid(2, 2, out _, out _));
    }

    [Fact]
    public void WoodAndLeaves_RouteToTheirLayers_AndAreRefusedOnMid()
    {
        Assert.Equal(TileZLayer.Background, TileTypes.DefaultZLayer(TileType.Wood));
        Assert.Equal(TileZLayer.Foreground, TileTypes.DefaultZLayer(TileType.Leaves));
        Assert.Equal(TileZLayer.Mid, TileTypes.DefaultZLayer(TileType.Stone));
        Assert.False(TileTypes.IsPlaceable(TileType.Wood));
        Assert.True(TileTypes.IsPlaceable(TileType.Leaves));

        var m = new ChunkMap();
        m.EditorSetCell(0, 5, TileState.Solid, TileType.Stone);
        Assert.False(m.EditorSetCell(1, 5, TileState.Solid, TileType.Wood, TileZLayer.Mid));
        Assert.False(m.EditorSetCell(1, 5, TileState.Solid, TileType.Leaves, TileZLayer.Mid));
        Assert.False(m.EditorSetCell(1, 5, TileState.Solid, TileType.Leaves, TileZLayer.Background));
        Assert.Null(m.TryRequestTile(1, 5, TileType.Wood, layer: TileZLayer.Mid));
        Assert.Null(m.TryRequestTile(1, 5, TileType.Leaves, layer: TileZLayer.Mid));
        Assert.Equal(TileState.Empty, m.GetCellState(1, 5));

        // Other materials may sit off the mid plane when asked.
        Assert.True(m.EditorSetCell(1, 5, TileState.Solid, TileType.Stone, TileZLayer.Background));
        Assert.Equal(TileState.Empty, m.GetCellState(1, 5));
        Assert.True(m.IsSolidCell(1, 5, TileZLayer.Background));
    }

    [Fact]
    public void BackLayerSprout_GrowsOnItsLayer_AndNeverCollides()
    {
        var m = new ChunkMap();
        for (int y = 0; y <= 10; y++) m.EditorSetCell(5, y, TileState.Solid, TileType.Wood);
        var node = m.TryRequestTile(6, 5, TileType.Wood);
        Assert.NotNull(node);
        Assert.Equal(TileZLayer.Background, node.Layer);
        Assert.Equal(TileSproutStatus.Growing, node.Status);
        Assert.Equal(SproutFaces.Left, node.Faces);
        Assert.Equal(TileState.Sprouting, m.GetCellState(6, 5, TileZLayer.Background));
        Assert.Equal(TileState.Empty, m.GetCellState(6, 5));
        Assert.False(m.Graph.TryGet(6, 5, out _));                         // nothing on the mid plane
        Assert.True(m.Graph.TryGet(6, 5, TileZLayer.Background, out _));

        // Mid-plane control sprout one row up: it must show up as a shape.
        m.EditorSetCell(8, 2, TileState.Solid, TileType.Stone);
        Assert.NotNull(m.TryRequestTile(9, 2, TileType.Stone));

        Tick(m, 3);
        var region = new BoundingBox(0, 0, 20 * Chunk.TileSize, 20 * Chunk.TileSize);
        var shapes = new List<SolidShapeRef>();
        WorldQuery.FillSolidShapesInRect(m, region, shapes);
        int sprouts = 0;
        foreach (var s in shapes)
            if (s.Source == SolidShapeSource.Sprout) { sprouts++; Assert.Equal(9, s.Gtx); }
        Assert.True(sprouts > 0);
        foreach (var s in ((ISolidShapeProvider)m).ShapesInRect(region))
            if (s.Source == SolidShapeSource.Sprout) Assert.Equal(9, s.Gtx);
        // No wood (sprouting or solid) blocks a point query on the back layer's cells.
        var c = new Vector2(6.5f * Chunk.TileSize, 5.5f * Chunk.TileSize);
        Assert.False(WorldQuery.IsSolidAt(m, c.X, c.Y));
        Assert.False(WorldQuery.IsSolidAt(m, 5.5f * Chunk.TileSize, 5.5f * Chunk.TileSize));

        Tick(m, 600);
        Assert.Equal(TileState.Solid, m.GetCellState(6, 5, TileZLayer.Background));
        Assert.Equal(TileType.Wood, m.GetCellType(6, 5, TileZLayer.Background));
        Assert.Equal(TileState.Empty, m.GetCellState(6, 5));
        Assert.False(WorldQuery.IsSolidAt(m, c.X, c.Y));
    }

    [Fact]
    public void SameCellAnchor_HoldsSprout_AndCancelsItWhenTheAnchorBreaks()
    {
        var m = new ChunkMap();
        m.EditorSetCell(5, 5, TileState.Solid, TileType.Dirt);   // floating dirt, no leaf neighbours
        var leaf = m.TryRequestTile(5, 5, TileType.Leaves);
        Assert.NotNull(leaf);
        Assert.Equal(TileZLayer.Foreground, leaf.Layer);
        Assert.Equal(TileZLayer.Mid, leaf.AnchorLayer);
        Assert.Equal(TileSproutStatus.Growing, leaf.Status);

        // A neighbouring leaf coming and going is not support for an anchored sprout:
        // its (visual) faces stay as they are.
        var facesBefore = leaf.Faces;
        m.EditorSetCell(6, 5, TileState.Solid, TileType.Leaves);
        Assert.True(m.BreakCellAtLayer(6, 5, TileZLayer.Foreground));
        Assert.Equal(facesBefore, leaf.Faces);
        Assert.True(m.Graph.TryGet(5, 5, TileZLayer.Foreground, out _));

        // The anchor goes: the sprout goes with it.
        Assert.True(m.BreakCell(5, 5));
        Assert.False(m.Graph.TryGet(5, 5, TileZLayer.Foreground, out _));
        Assert.Equal(TileState.Empty, m.GetCellState(5, 5, TileZLayer.Foreground));
        Assert.Empty(m.Graph.Growing);
    }

    [Fact]
    public void SameCellAnchor_MovesToAnotherSolidLayer()
    {
        var m = new ChunkMap();
        m.EditorSetCell(5, 5, TileState.Solid, TileType.Dirt);
        m.EditorSetCell(5, 5, TileState.Solid, TileType.Wood);
        var leaf = m.TryRequestTile(5, 5, TileType.Leaves);
        Assert.Equal(TileZLayer.Mid, leaf.AnchorLayer);
        m.BreakCell(5, 5);
        Assert.Equal(TileZLayer.Background, leaf.AnchorLayer);
        Assert.True(m.Graph.TryGet(5, 5, TileZLayer.Foreground, out _));
        Tick(m, 600);
        Assert.Equal(TileState.Solid, m.GetCellState(5, 5, TileZLayer.Foreground));
    }

    [Fact]
    public void MidSprout_AnchoredOnTrunk_GrowsAndCancelsWithTheTrunk()
    {
        var m = new ChunkMap();
        m.EditorSetCell(5, 5, TileState.Solid, TileType.Wood);
        var dirt = m.TryRequestTile(5, 5, TileType.Dirt);
        Assert.NotNull(dirt);
        Assert.Equal(TileZLayer.Mid, dirt.Layer);
        Assert.Equal(TileZLayer.Background, dirt.AnchorLayer);
        Assert.Equal(TileState.Sprouting, m.GetCellState(5, 5));
        Assert.True(m.BreakCellAtLayer(5, 5, TileZLayer.Background));
        Assert.Equal(TileState.Empty, m.GetCellState(5, 5));
        Assert.Empty(m.Graph.Growing);
    }

    [Fact]
    public void BreakingForeground_LeavesMidSideTablesAlone()
    {
        var m = new ChunkMap();
        for (int x = 0; x < 12; x++) m.EditorSetCell(x, 10, TileState.Solid, TileType.Dirt);
        const int X = 5, Y = 10;
        Assert.True(m.TryPlantThornPatch(X, Y - 1, 0));            // a thorn on the dirt's top face
        Assert.True(m.Thorns.Reinforces(X, Y));
        m.Charge.Set(X, Y);
        m.Rot.Entries[(X, Y)] = new ThornRot.Cell { Team = 1, InfectedFrame = 3 };
        m.DamageCell(X, Y, 0.1f);
        float midDmg = m.Damage.Get(X, Y);
        Assert.True(midDmg > 0f);
        m.Ownership.Stamp(X, Y, BlockOwnership.Player1, m.TerrainFrame);

        m.EditorSetCell(X, Y, TileState.Solid, TileType.Leaves);
        m.Ownership.Stamp(X, Y, TileZLayer.Foreground, BlockOwnership.Player2, m.TerrainFrame);
        Assert.False(m.DamageCellAtLayer(X, Y, TileZLayer.Foreground, Hp(TileType.Leaves) * 0.25f));
        Assert.True(m.Damage.Get(X, Y, TileZLayer.Foreground) > 0f);

        Assert.True(m.BreakCellAtLayer(X, Y, TileZLayer.Foreground));
        Assert.Equal(TileState.Empty, m.GetCellState(X, Y, TileZLayer.Foreground));
        Assert.Equal(0f, m.Damage.Get(X, Y, TileZLayer.Foreground));
        Assert.False(m.Ownership.TryGet(X, Y, TileZLayer.Foreground, m.TerrainFrame, out _, out _));

        Assert.True(m.IsSolidCell(X, Y));
        Assert.True(m.Charge.IsCharged(X, Y));
        Assert.Empty(m.ChargedBreaks);
        Assert.True(m.Rot.Has(X, Y));
        Assert.Equal(midDmg, m.Damage.Get(X, Y));
        Assert.True(m.Ownership.TryGet(X, Y, m.TerrainFrame, out byte owner, out _));
        Assert.Equal(BlockOwnership.Player1, owner);
        Assert.Equal(TileState.Spike, m.GetCellState(X, Y - 1));
        Assert.True(m.Thorns.Reinforces(X, Y));
    }

    [Fact]
    public void HarvestOffMid_NeverCarriesCharge()
    {
        var m = Stack();
        m.Charge.Set(5, 5);
        Assert.True(m.HarvestCellAtLayer(5, 5, TileZLayer.Foreground, out bool charged));
        Assert.False(charged);
        Assert.True(m.Charge.IsCharged(5, 5));
        Assert.True(m.HarvestCellAtLayer(5, 5, TileZLayer.Mid, out charged));
        Assert.True(charged);
        Assert.Empty(m.ChargedBreaks);
    }

    [Fact]
    public void FoamOnALayer_ExpiresOnThatLayerOnly()
    {
        var m = new ChunkMap();
        m.EditorSetCell(5, 5, TileState.Solid, TileType.Stone);
        var foam = m.TryRequestTile(5, 5, TileType.Foam, layer: TileZLayer.Foreground);
        Assert.NotNull(foam);
        Assert.Equal(TileZLayer.Mid, foam.AnchorLayer);
        Tick(m, 120);
        Assert.Equal(TileState.Solid, m.GetCellState(5, 5, TileZLayer.Foreground));
        Assert.True(m.Foam.Entries.ContainsKey((5, 5, TileZLayer.Foreground)));
        Tick(m, (int)(FoamDecay.DefaultLifetime / Dt) + 5);
        Assert.Equal(TileState.Empty, m.GetCellState(5, 5, TileZLayer.Foreground));
        Assert.True(m.IsSolidCell(5, 5));
        Assert.Empty(m.Foam.Entries);
    }

    [Fact]
    public void WeakHit_StopsAtTheLeaf()
    {
        var m = Stack();
        float hit = Hp(TileType.Leaves) * 0.5f;
        Assert.False(m.DamageCellStack(5, 5, hit, out var s));
        Assert.Equal(hit, m.Damage.Get(5, 5, TileZLayer.Foreground), 4);
        Assert.Equal(0f, m.Damage.Get(5, 5));
        Assert.Equal(0f, m.Damage.Get(5, 5, TileZLayer.Background));
        Assert.True(s.Struck && s.Stopped && !s.AnyBroken);
        Assert.Equal(TileZLayer.Foreground, s.Layer);
        Assert.Equal(TileType.Leaves, s.Type);
        Assert.Equal(Hp(TileType.Leaves), s.MaxHp, 4);
    }

    [Fact]
    public void StrongHit_BreaksTheLeaf_AndCarriesTheRestIntoDirt()
    {
        var m = Stack();
        float extra = Hp(TileType.Dirt) * 0.4f;
        Assert.True(m.DamageCellStack(5, 5, Hp(TileType.Leaves) + extra, out var s));
        Assert.Equal(TileState.Empty, m.GetCellState(5, 5, TileZLayer.Foreground));
        Assert.Equal(extra, m.Damage.Get(5, 5), 3);
        Assert.Equal(0f, m.Damage.Get(5, 5, TileZLayer.Background));
        Assert.True(s.Broke(TileZLayer.Foreground));
        Assert.False(s.Broke(TileZLayer.Mid));
        Assert.True(s.Stopped);
        Assert.Equal(TileZLayer.Mid, s.Layer);
        Assert.Equal(TileType.Dirt, s.Type);

        // A blast clears the whole stack; the summary ends on the last block broken.
        var b = Stack();
        Assert.True(b.DamageCellStack(5, 5, 1000f, out var all));
        Assert.False(b.HasAnySolid(5, 5));
        foreach (var z in Layers) Assert.True(all.Broke(z));
        Assert.False(all.Stopped);
        Assert.Equal(TileZLayer.Background, all.Layer);
        Assert.Equal(TileType.Wood, all.Type);
    }

    [Fact]
    public void StackHit_ThornReinforcesMidOnly_AndCapAndReachStopIt()
    {
        var m = new ChunkMap();
        for (int x = 0; x < 12; x++) m.EditorSetCell(x, 10, TileState.Solid, TileType.Dirt);
        Assert.True(m.TryPlantThornPatch(5, 9, 0));
        m.EditorSetCell(5, 10, TileState.Solid, TileType.Leaves);
        float extra = 0.4f;
        m.DamageCellStack(5, 10, Hp(TileType.Leaves) + extra);
        Assert.Equal(TileState.Empty, m.GetCellState(5, 10, TileZLayer.Foreground));
        Assert.Equal(extra * ThornPatches.ReinforceDamageScale, m.Damage.Get(5, 10), 3);

        // Capped: the leaf (under the cap) breaks, the dirt (over it) stops the hit unharmed.
        var c = Stack();
        float cap = (Hp(TileType.Leaves) + Hp(TileType.Dirt)) * 0.5f;
        Assert.True(Hp(TileType.Leaves) < cap && cap < Hp(TileType.Dirt));
        c.DamageCellStack(5, 5, 1000f, out var cs, maxMaterialHp: cap);
        Assert.True(cs.Broke(TileZLayer.Foreground));
        Assert.True(cs.Stopped && cs.Capped);
        Assert.Equal(TileZLayer.Mid, cs.Layer);
        Assert.Equal(0f, c.Damage.Get(5, 5));
        Assert.True(c.IsSolidCell(5, 5) && c.IsSolidCell(5, 5, TileZLayer.Background));

        // Mid not reachable: the leaf takes the hit, nothing behind it does.
        var r = Stack();
        r.DamageCellStack(5, 5, 1000f, out var rs, midReachable: false);
        Assert.True(rs.Broke(TileZLayer.Foreground));
        Assert.Equal(TileZLayer.Foreground, rs.Layer);
        Assert.True(r.IsSolidCell(5, 5) && r.IsSolidCell(5, 5, TileZLayer.Background));
        Assert.Equal(0f, r.Damage.Get(5, 5));
    }

    [Fact]
    public void StackHit_OnAMidOnlyCell_MatchesDamageCell()
    {
        var a = new ChunkMap();
        var b = new ChunkMap();
        foreach (var m in new[] { a, b }) m.EditorSetCell(3, 3, TileState.Solid, TileType.Stone);
        float step = Hp(TileType.Stone) * 0.3f;
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(a.DamageCell(3, 3, step), b.DamageCellStack(3, 3, step));
            Assert.Equal(a.Damage.Get(3, 3), b.Damage.Get(3, 3));
            Assert.Equal(a.GetCellState(3, 3), b.GetCellState(3, 3));
        }
        Assert.Equal(a.ChecksumTerrain(), b.ChecksumTerrain());
    }

    // Random edits on every layer through every journaled path.
    private static void RandomEdits(ChunkMap m, Random rng, int count)
    {
        var types = new[] { TileType.Stone, TileType.Dirt, TileType.Wood, TileType.Leaves, TileType.Foam, TileType.Sand };
        for (int i = 0; i < count; i++)
        {
            int x = rng.Next(-20, 20), y = rng.Next(-20, 20);
            var t = types[rng.Next(types.Length)];
            var z = Layers[rng.Next(3)];
            switch (rng.Next(7))
            {
                case 0: m.EditorSetCell(x, y, TileState.Solid, t); break;
                case 1: m.EditorSetCell(x, y, TileState.Solid, TileType.Stone, z); break;
                case 2: m.TryRequestTile(x, y, t); break;
                case 3: m.BreakCellAtLayer(x, y, z); break;
                case 4: m.DamageCellStack(x, y, (float)rng.NextDouble() * 20f); break;
                case 5: m.EditorEraseTop(x, y); break;
                case 6: m.TickSprouts(Dt * 5); break;
            }
        }
    }

    private static ChunkMap Seeded(int seed)
    {
        var m = new ChunkMap();
        var rng = new Random(seed);
        for (int i = 0; i < 400; i++)
        {
            int x = rng.Next(-20, 20), y = rng.Next(-20, 20);
            m.EditorSetCell(x, y, TileState.Solid, i % 3 == 0 ? TileType.Wood : i % 3 == 1 ? TileType.Leaves : TileType.Dirt);
        }
        return m;
    }

    [Fact]
    public void IncrementalTerrainHash_MatchesRecompute_AfterEditsOnAllLayers()
    {
        var m = Seeded(11);
        RandomEdits(m, new Random(12), 1500);
        ulong live = m.TerrainHash;
        m.RecomputeTerrainHash();
        Assert.Equal(live, m.TerrainHash);
    }

    [Fact]
    public void EmptyLayers_AddNothingToTheHash_AndTheLayerIsPartOfIt()
    {
        var m = new ChunkMap();
        m.EditorSetCell(1, 1, TileState.Solid, TileType.Stone);
        ulong before = m.TerrainHash;
        m.EditorSetCell(1, 1, TileState.Solid, TileType.Leaves);
        Assert.NotEqual(before, m.TerrainHash);
        m.EditorSetCell(1, 1, TileState.Empty, TileType.Leaves, TileZLayer.Foreground);
        Assert.Equal(before, m.TerrainHash);

        // The same material on another layer hashes differently.
        var a = new ChunkMap();
        var b = new ChunkMap();
        a.EditorSetCell(1, 1, TileState.Solid, TileType.Stone, TileZLayer.Background);
        b.EditorSetCell(1, 1, TileState.Solid, TileType.Stone, TileZLayer.Foreground);
        Assert.NotEqual(a.TerrainHash, b.TerrainHash);
    }

    [Fact]
    public void JournalRewind_RestoresEveryLayerBitForBit()
    {
        var m = Seeded(21);
        RandomEdits(m, new Random(22), 300);   // live sprouts, damage and claims at capture
        m.RecomputeTerrainHash();
        string sig = Sig(m);
        ulong sum = m.ChecksumTerrain();
        var snap = m.CaptureTerrain();

        RandomEdits(m, new Random(23), 800);
        Assert.NotEqual(sig, Sig(m));

        m.RestoreTerrain(snap);
        Assert.Equal(sig, Sig(m));
        Assert.Equal(sum, m.ChecksumTerrain());
        ulong live = m.TerrainHash;
        m.RecomputeTerrainHash();
        Assert.Equal(live, m.TerrainHash);

        // Same replay from the restored state twice gives the same terrain.
        RandomEdits(m, new Random(24), 400);
        string after = Sig(m);
        ulong afterSum = m.ChecksumTerrain();
        m.RestoreTerrain(snap);
        RandomEdits(m, new Random(24), 400);
        Assert.Equal(after, Sig(m));
        Assert.Equal(afterSum, m.ChecksumTerrain());
    }

    [Fact]
    public void ChecksumTerrain_SeesNonMidSideTables()
    {
        var a = Stack();
        var b = Stack();
        a.Damage.ApplyDamage(5, 5, TileZLayer.Foreground, 0.1f, 10f);
        b.Damage.ApplyDamage(5, 5, TileZLayer.Background, 0.1f, 10f);
        Assert.NotEqual(a.ChecksumTerrain(), b.ChecksumTerrain());
    }

    [Fact]
    public void DenseCapture_ScrubsBothWays_AndNullLayersClear()
    {
        var m = new ChunkMap();
        m.EditorSetCell(1, 1, TileState.Solid, TileType.Stone);
        var empty = m.CaptureDense();
        Assert.Null(empty.Chunks[0].BackState);
        Assert.Null(empty.Chunks[0].FrontType);

        m.EditorSetCell(2, 2, TileState.Solid, TileType.Wood);
        m.EditorSetCell(2, 2, TileState.Solid, TileType.Leaves);
        m.EditorSetCell(3, 2, TileState.Solid, TileType.Leaves);
        var a = m.CaptureDense();
        string sigA = Sig(m);
        Assert.NotNull(a.Chunks[0].BackState);

        m.BreakCellAtLayer(2, 2, TileZLayer.Foreground);
        m.EditorSetCell(4, 4, TileState.Solid, TileType.Wood);
        m.BreakCell(1, 1);
        var b = m.CaptureDense();
        string sigB = Sig(m);
        Assert.NotEqual(sigA, sigB);

        m.RestoreDense(a); Assert.Equal(sigA, Sig(m));
        m.RestoreDense(b); Assert.Equal(sigB, Sig(m));
        m.RestoreDense(a); Assert.Equal(sigA, Sig(m));
        m.RestoreDense(empty);
        Assert.False(m.IsSolidCell(2, 2, TileZLayer.Background));
        Assert.False(m.IsSolidCell(3, 2, TileZLayer.Foreground));
        Assert.True(m.IsSolidCell(1, 1));
    }

    // ── chunk files ─────────────────────────────────────────────────────────────

    private static string NewDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "mtile_zlayer_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static ChunkMap LoadOne(string dir, string file)
    {
        var map = new ChunkMap();
        var cfg = new TerrainConfig { Extents = 0 };
        cfg.ChunkFiles["0,0"] = file;
        TerrainLoader.Load(cfg, dir, map);
        return map;
    }

    [Fact]
    public void ChunkFile_StackedCells_RoundTripThroughLayerSections()
    {
        string dir = NewDir();
        try
        {
            var live = new ChunkMap();
            for (int x = 0; x < 16; x++) live.EditorSetCell(x, 15, TileState.Solid, TileType.Dirt);
            for (int y = 8; y < 15; y++) live.EditorSetCell(4, y, TileState.Solid, TileType.Wood);
            live.EditorSetCell(4, 15, TileState.Solid, TileType.Wood);                       // trunk behind dirt
            live.EditorSetCell(3, 7, TileState.Solid, TileType.Leaves);
            live.EditorSetCell(4, 8, TileState.Solid, TileType.Leaves);                      // leaf over trunk
            live.EditorSetCell(9, 3, TileState.Solid, TileType.Stone, TileZLayer.Background); // off its default layer
            live.TryGet(Point.Zero, out var chunk);

            string path = Path.Combine(dir, "c.txt");
            StageSaver.WriteChunk(chunk, path);
            string text = File.ReadAllText(path);
            Assert.Contains("#BG", text);
            Assert.Contains("#FG", text);

            var back = LoadOne(dir, "c.txt");
            back.TryGet(Point.Zero, out var loaded);
            Assert.True(SameLayers(chunk, loaded));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ChunkFile_UnstackedTreesStayInTheSingleGrid()
    {
        string dir = NewDir();
        try
        {
            var live = new ChunkMap();
            for (int x = 0; x < 16; x++) live.EditorSetCell(x, 15, TileState.Solid, TileType.Stone);
            for (int y = 9; y < 15; y++) live.EditorSetCell(6, y, TileState.Solid, TileType.Wood);
            live.EditorSetCell(5, 8, TileState.Solid, TileType.Leaves);
            live.EditorSetCell(7, 8, TileState.Solid, TileType.Leaves);
            live.TryGet(Point.Zero, out var chunk);

            string path = Path.Combine(dir, "c.txt");
            StageSaver.WriteChunk(chunk, path);
            string text = File.ReadAllText(path);
            Assert.DoesNotContain("#", text);
            Assert.Equal(16, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
            Assert.Equal('W', text.Split('\n')[9][6]);

            var back = LoadOne(dir, "c.txt");
            back.TryGet(Point.Zero, out var loaded);
            Assert.True(SameLayers(chunk, loaded));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ChunkFile_LegacyGridLoadsAsBefore()
    {
        string dir = NewDir();
        try
        {
            var rows = new string[16];
            for (int i = 0; i < 16; i++) rows[i] = new string('.', 16);
            rows[13] = "..W.....L.......";
            rows[14] = "~~~.....ddd.....";
            rows[15] = "XXXXDDDDSSSSHHHR";
            File.WriteAllText(Path.Combine(dir, "old.txt"), string.Join("\n", rows) + "\n");

            var m = LoadOne(dir, "old.txt");
            for (int x = 0; x < 4; x++) Assert.Equal(TileType.Stone, m.GetCellType(x, 15));
            Assert.Equal(TileType.Dirt, m.GetCellType(5, 15));
            Assert.Equal(TileType.Sand, m.GetCellType(9, 15));
            Assert.Equal(TileType.Hardened, m.GetCellType(12, 15));
            Assert.Equal(TileType.Root, m.GetCellType(15, 15));
            for (int x = 0; x < 16; x++) Assert.True(m.IsSolidCell(x, 15));
            Assert.True(m.IsSolidCell(8, 14));
            Assert.Equal(TileType.Dirt, m.GetCellType(8, 14));
            Assert.Equal(Fluid.SourceCell, m.GetCellFluid(0, 14));
            Assert.False(m.IsSolidCell(0, 14));

            // Wood and Leaves in the single grid land on their own layers.
            Assert.False(m.IsSolidCell(2, 13));
            Assert.True(m.IsSolidCell(2, 13, TileZLayer.Background));
            Assert.Equal(TileType.Wood, m.GetCellType(2, 13, TileZLayer.Background));
            Assert.False(m.IsSolidCell(8, 13));
            Assert.Equal(TileType.Leaves, m.GetCellType(8, 13, TileZLayer.Foreground));
        }
        finally { Directory.Delete(dir, true); }
    }

    private static bool SameLayers(Chunk a, Chunk b)
    {
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                if (StageSaver.TileChar(in a.Tiles[tx, ty]) != StageSaver.TileChar(in b.Tiles[tx, ty])) return false;
                if (StageSaver.TileChar(in a.BackTiles[tx, ty]) != StageSaver.TileChar(in b.BackTiles[tx, ty])) return false;
                if (StageSaver.TileChar(in a.FrontTiles[tx, ty]) != StageSaver.TileChar(in b.FrontTiles[tx, ty])) return false;
            }
        return true;
    }
}
