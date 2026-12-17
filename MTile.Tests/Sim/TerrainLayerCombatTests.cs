using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Z-layer combat and clod peeling (Plans/TODO_GROUP_D_PLAN.md §2.5, D2, D6, D8):
// attacks and blasts hit a stacked cell top block first with the leftover carrying on;
// leaves and trunks never occlude; a leaf in front of buried ground opens no path into
// it; weapon bounce reads the layer actually struck; internal mid-plane systems ignore
// the other layers; clods peel the topmost block; wood clods place nothing.
public class TerrainLayerCombatTests(ITestOutputHelper output)
{
    private const float T = Chunk.TileSize;
    private static float Hp(TileType t) => MaterialStrengths.MaxHPFor(t);

    private static BoundingBox Cells(int gtx0, int gty0, int gtx1, int gty1)
        => new(gtx0 * T, gty0 * T, (gtx1 + 1) * T, (gty1 + 1) * T);

    private static Vector2 CellCenter(int gtx, int gty) => new((gtx + 0.5f) * T, (gty + 0.5f) * T);

    private static CombatSystem Apply(ChunkMap chunks, Hitbox hit)
    {
        var hitboxes = new HitboxWorld();
        var combat   = new CombatSystem();
        hitboxes.Publish(hit);
        combat.Apply(chunks, hitboxes, new HurtboxWorld(), _ => null);
        return combat;
    }

    private static Hitbox Box(BoundingBox region, float damage, Vector2 origin, int hitId = 1)
        => new(region, hitId, damage, new Vector2(100f, 0f), Faction.Player1, EntityId.None, origin: origin);

    // ── Damage ──────────────────────────────────────────────────────────────────

    // Dirt at (2,2) with open air above, a leaf in front of it; the attack comes from above.
    [Fact]
    public void Attack_WeakHitStopsAtTheLeaf_StrongHitCarriesIntoTheDirt()
    {
        ChunkMap Map()
        {
            var m = new ChunkMap();
            for (int x = 0; x < 5; x++)
                for (int y = 2; y < 5; y++) m.EditorSetCell(x, y, TileState.Solid, TileType.Dirt);
            m.EditorSetCell(2, 2, TileState.Solid, TileType.Leaves);
            return m;
        }
        var from = CellCenter(2, 0);

        var weak = Map();
        Apply(weak, Box(Cells(2, 2, 2, 2), Hp(TileType.Leaves) * 0.5f, from));
        Assert.True(weak.IsSolidCell(2, 2, TileZLayer.Foreground));
        Assert.True(weak.Damage.Get(2, 2, TileZLayer.Foreground) > 0f);
        Assert.Equal(0f, weak.Damage.Get(2, 2));

        var strong = Map();
        float extra = Hp(TileType.Dirt) * 0.4f;
        Apply(strong, Box(Cells(2, 2, 2, 2), Hp(TileType.Leaves) + extra, from));
        Assert.False(strong.IsSolidCell(2, 2, TileZLayer.Foreground));
        Assert.Equal(extra, strong.Damage.Get(2, 2), 3);
    }

    // A lone leaf and a lone trunk hanging in open air can be hit; they hide neither the
    // wall behind them nor a body.
    [Fact]
    public void Attack_LayerBlocksInOpenAir_AreHit_AndOccludeNothing()
    {
        var m = new ChunkMap();
        m.EditorSetCell(1, 0, TileState.Solid, TileType.Leaves);
        m.EditorSetCell(2, 0, TileState.Solid, TileType.Wood);
        m.EditorSetCell(3, 0, TileState.Solid, TileType.Stone);
        Apply(m, Box(Cells(0, 0, 3, 0), 0.1f, CellCenter(0, 0)));
        Assert.True(m.Damage.Get(1, 0, TileZLayer.Foreground) > 0f, "the leaf should be hit");
        Assert.True(m.Damage.Get(2, 0, TileZLayer.Background) > 0f, "the trunk should be hit");
        Assert.True(m.Damage.Get(3, 0) > 0f, "the stone behind them should be hit");

        Assert.True(TileReach.SegmentClear(m, CellCenter(0, 0), CellCenter(3, 0), 3, 0));
    }

    // (2,2) is buried on all four sides; a leaf hangs in front of it. Seen from (1,1) the
    // leaf is reachable through the corner, but the dirt behind it must stay untouched
    // however hard the hit, and nothing else in the cell may give.
    [Fact]
    public void Attack_LeafInFrontOfBuriedGround_OpensNoPathIntoIt()
    {
        var m = new ChunkMap();
        foreach (var (x, y) in new[] { (2, 1), (1, 2), (2, 2), (3, 2), (2, 3) })
            m.EditorSetCell(x, y, TileState.Solid, TileType.Dirt);
        m.EditorSetCell(2, 2, TileState.Solid, TileType.Leaves);
        var from = CellCenter(1, 1);

        Assert.False(TileReach.IsCellReachable(m, from, 2, 2));
        Assert.True(TileReach.IsStackReachable(m, from, 2, 2, out bool midReachable));
        Assert.False(midReachable);

        Apply(m, Box(Cells(2, 2, 2, 2), 1000f, from));
        Assert.False(m.IsSolidCell(2, 2, TileZLayer.Foreground), "the leaf should break");
        Assert.True(m.IsSolidCell(2, 2), "the buried dirt must survive");
        Assert.Equal(0f, m.Damage.Get(2, 2));

        // A disc blast from the same spot obeys the same rule.
        var d = new ChunkMap();
        foreach (var (x, y) in new[] { (2, 1), (1, 2), (2, 2), (3, 2), (2, 3) })
            d.EditorSetCell(x, y, TileState.Solid, TileType.Hardened);
        d.EditorSetCell(2, 2, TileState.Solid, TileType.Dirt);
        d.EditorSetCell(2, 2, TileState.Solid, TileType.Leaves);
        TileReach.DamageDisc(d, from, 3f * T, Hp(TileType.Leaves) + Hp(TileType.Dirt) * 2f);
        Assert.False(d.IsSolidCell(2, 2, TileZLayer.Foreground));
        Assert.True(d.IsSolidCell(2, 2));
    }

    // TNT, a charged block's blast and the siege pod's blast disc all clear a stacked
    // cell top to bottom: leaves never shield the dirt behind them from a blast.
    [Fact]
    public void Blasts_ClearEveryLayerOfAStackedCell()
    {
        ChunkMap Map()
        {
            var m = new ChunkMap();
            for (int x = 0; x < 12; x++)
                for (int y = 6; y < 12; y++) m.EditorSetCell(x, y, TileState.Solid, TileType.Dirt);
            m.EditorSetCell(5, 6, TileState.Solid, TileType.Leaves);
            m.EditorSetCell(5, 6, TileState.Solid, TileType.Wood);
            m.EditorSetCell(5, 5, TileState.Solid, TileType.Wood);
            m.EditorSetCell(5, 5, TileState.Solid, TileType.Leaves);
            return m;
        }
        var at = CellCenter(5, 6);
        foreach (var (name, blast) in new (string, Action<ChunkMap>)[]
        {
            ("tnt",     m => TntExplosive.Crater(m, at, 3f * T, 30f, 14f, 1f)),
            ("charged", m => ChargedBlast.Crater(m, at)),
            ("disc",    m => TileReach.DamageDisc(m, at - new Vector2(0f, T), 2f * T, 30f)),
        })
        {
            var m = Map();
            blast(m);
            foreach (var z in new[] { TileZLayer.Foreground, TileZLayer.Mid, TileZLayer.Background })
            {
                Assert.False(m.IsSolidCell(5, 6, z), $"{name}: layer {z} of the stacked cell survived");
                Assert.False(m.IsSolidCell(5, 5, z), $"{name}: layer {z} of the hanging stack survived");
            }
        }
    }

    // ── Weapon bounce (D6) ──────────────────────────────────────────────────────

    private static Hitbox Bounce(int gtx, int gty, float damage, int hitId)
        => new(Cells(gtx, gty, gtx, gty), hitId, damage,
               knockbackImpulse: new Vector2(1000f, 0f), owner: Faction.Player1, source: EntityId.None,
               recoilScale: 1f, recoilBreakProtected: true,
               mode: KnockbackMode.Collision, strikeDir: new Vector2(1f, 0f),
               strikeVelocity: new Vector2(300f, 0f), strikeMass: 2.5f);

    [Fact]
    public void Bounce_TrunkBouncesLikeWood_LeafBrokenInFrontOfStoneBouncesOffTheStone()
    {
        var trunk = new ChunkMap();
        trunk.EditorSetCell(0, 0, TileState.Solid, TileType.Wood);
        var hit = Bounce(0, 0, 0.1f, 1);
        var got = Apply(trunk, hit).PeekRecoil(1);
        var want = HitResolver.TileRecoil(in hit, MaterialStrengths.RestitutionFor(TileType.Wood));
        Assert.NotEqual(Vector2.Zero, got);
        Assert.Equal(want.X, got.X, 3);
        Assert.Equal(want.Y, got.Y, 3);

        // The leaf breaks, the stone behind it stops the rest: bounce off stone.
        var stone = new ChunkMap();
        stone.EditorSetCell(0, 0, TileState.Solid, TileType.Stone);
        stone.EditorSetCell(0, 0, TileState.Solid, TileType.Leaves);
        hit = Bounce(0, 0, Hp(TileType.Leaves) + 0.1f, 2);
        got = Apply(stone, hit).PeekRecoil(2);
        want = HitResolver.TileRecoil(in hit, MaterialStrengths.RestitutionFor(TileType.Stone));
        Assert.False(stone.IsSolidCell(0, 0, TileZLayer.Foreground));
        Assert.Equal(want.X, got.X, 3);
        Assert.Equal(want.Y, got.Y, 3);

        // A lone leaf that breaks gives nothing to bounce off (break-protected).
        var leaf = new ChunkMap();
        leaf.EditorSetCell(0, 0, TileState.Solid, TileType.Leaves);
        Assert.Equal(Vector2.Zero, Apply(leaf, Bounce(0, 0, Hp(TileType.Leaves) + 0.1f, 3)).PeekRecoil(3));
    }

    // ── Internal systems stay on the mid plane ──────────────────────────────────

    // An impact crater (ImpactSpringField) acts on z = 0 only: the leaves in front of the
    // ground neither absorb it nor are broken by it.
    [Fact]
    public void ImpactCrater_IgnoresTheLeavesInFrontOfTheGround()
    {
        var m = new ChunkMap();
        for (int x = 0; x < 9; x++)
            for (int y = 4; y < 9; y++) m.EditorSetCell(x, y, TileState.Solid, TileType.Dirt);
        for (int x = 0; x < 9; x++) m.EditorSetCell(x, 4, TileState.Solid, TileType.Leaves);
        var seeds = new List<(int, int)> { (4, 4) };
        ImpactSpringField.Apply(m, 4, 4, new Vector2(0f, 1f), 40f, seeds);
        Assert.False(m.IsSolidCell(4, 4), "the crater should take the mid block");
        Assert.True(m.IsSolidCell(4, 4, TileZLayer.Foreground), "the leaf in front is not part of the crater");
        for (int x = 0; x < 9; x++)
            Assert.Equal(0f, m.Damage.Get(x, 4, TileZLayer.Foreground));
    }

    // The siege lance shreds the canopy it passes for free: its reach through dirt is the
    // same with and without leaves in front of the dirt.
    [Fact]
    public void SiegeLance_ShredsLeaves_WithoutSpendingItsBudget()
    {
        ChunkMap Map(bool leaves)
        {
            var m = new ChunkMap();
            for (int x = 4; x < 40; x++)
                for (int y = 0; y < 8; y++)
                {
                    m.EditorSetCell(x, y, TileState.Solid, TileType.Dirt);
                    if (leaves) m.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
                }
            return m;
        }
        var muzzle = CellCenter(1, 4);
        var bare  = SiegeBlast.Fire(Map(false), null, null, muzzle, new Vector2(1f, 0f), EntityId.None);
        var canopy = Map(true);
        var leafy = SiegeBlast.Fire(canopy, null, null, muzzle, new Vector2(1f, 0f), EntityId.None);
        for (int j = 0; j < bare.LaneCount; j++)
            Assert.Equal(bare[j].Broken, leafy[j].Broken);
        // The canopy along the lane's path is gone.
        var lane = leafy[leafy.LaneCount / 2];
        Assert.True(lane.Broken > 0);
        Assert.False(canopy.IsSolidCell(4 + lane.Broken / 2, 4, TileZLayer.Foreground));
    }

    // ── Clods (D8) ──────────────────────────────────────────────────────────────

    private static float StandY(int surfaceRow)
        => surfaceRow * T - PlayerCharacter.Radius - MovementConfig.Current.FoldHoverOffset;

    private static ChunkMap Ground(int width, int surfaceRow, int depth)
    {
        var rows = new List<string>();
        for (int y = 0; y < surfaceRow; y++) rows.Add(new string('O', width));
        for (int y = 0; y < depth; y++) rows.Add(new string('X', width));
        return SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);
    }

    private static void WithGrab(bool autoThrow, Action run)
    {
        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled, prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = autoThrow;
        try { run(); }
        finally { cfg.BlockPeelEnabled = prevPeel; cfg.GrabAutoThrowOnBreakout = prevAuto; }
    }

    // One grab: hover, paint `paint` frames on `on`, then pull to `to` for `pull` frames
    // and let go. Returns every clod spawned, in spawn order.
    private static List<LobbedAreaProjectile> Grab(Simulation sim, Vector2 on, Vector2 to,
                                                   int paint = 15, int pull = 14, int after = 50)
    {
        var seen = new List<LobbedAreaProjectile>();
        void Step(PlayerInput i)
        {
            sim.Step(i);
            foreach (var e in sim.Entities)
                if (e is LobbedAreaProjectile b && !seen.Any(s => s.Id == b.Id)) seen.Add(b);
        }
        for (int f = 0; f < 6; f++) Step(new PlayerInput { MouseWorldPosition = on });
        for (int f = 0; f < paint; f++) Step(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = on });
        for (int f = 0; f < pull; f++)
            Step(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = Vector2.Lerp(on, to, (f + 1f) / pull) });
        for (int f = 0; f < after; f++) Step(new PlayerInput { MouseWorldPosition = to });
        return seen;
    }

    // A stacked block hanging in the air: leaf, stone, trunk. Three grabs take them
    // in that order, one per grab.
    [Fact]
    public void Peel_TakesTheTopmostBlock_LeafThenGroundThenTrunk()
    {
        WithGrab(autoThrow: false, () =>
        {
            var map = Ground(30, 10, 4);
            map.EditorSetCell(10, 4, TileState.Solid, TileType.Stone);
            map.EditorSetCell(10, 4, TileState.Solid, TileType.Leaves);
            map.EditorSetCell(10, 4, TileState.Solid, TileType.Wood);
            var sim = new Simulation(map, new Vector2(8.5f * T, StandY(10)));
            for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

            var on = CellCenter(10, 4);
            var to = on + new Vector2(-3f * T, -1f * T);
            var order = new List<TileType>();
            for (int k = 0; k < 3; k++)
            {
                var clods = Grab(sim, on, to);
                Assert.True(clods.Count >= 1, $"grab {k} took nothing");
                order.Add(clods[0].TileType);
                output.WriteLine($"grab {k}: {clods[0].TileType} front={map.IsSolidCell(10, 4, TileZLayer.Foreground)} mid={map.IsSolidCell(10, 4)} back={map.IsSolidCell(10, 4, TileZLayer.Background)}");
                if (k == 0)
                {
                    Assert.False(map.IsSolidCell(10, 4, TileZLayer.Foreground));
                    Assert.True(map.IsSolidCell(10, 4) && map.IsSolidCell(10, 4, TileZLayer.Background));
                }
                if (k == 1)
                {
                    Assert.False(map.IsSolidCell(10, 4));
                    Assert.True(map.IsSolidCell(10, 4, TileZLayer.Background));
                }
            }
            Assert.Equal(new[] { TileType.Leaves, TileType.Stone, TileType.Wood }, order);
            Assert.False(map.HasAnySolid(10, 4));
        });
    }

    // Leaves hanging in front of the surface row of solid ground: the group's centre is
    // inside the ground, but the clod must spawn in the open and fly off along the
    // throw, not burst where it was born. The ground itself stays.
    [Fact]
    public void Peel_LeafInFrontOfSolidGround_ClodFlies()
    {
        WithGrab(autoThrow: true, () =>
        {
            var map = Ground(40, 10, 4);
            for (int x = 4; x <= 18; x++)
                for (int y = 10; y <= 12; y++) map.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
            var sim = new Simulation(map, new Vector2(8.5f * T, StandY(10)));
            for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

            var on = new Vector2(11f * T, 10.5f * T);
            var to = on + new Vector2(3f * T, -4f * T);
            var clods = Grab(sim, on, to, after: 0);
            Assert.True(clods.Count >= 1, "the leaves should come off as a clod");
            var clod = clods[0];
            Assert.Equal(TileType.Leaves, clod.TileType);
            Assert.False(map.IsSolidCell(10, 10, TileZLayer.Foreground));
            Assert.True(map.IsSolidCell(10, 10) && map.IsSolidCell(11, 10), "the ground behind the leaves stays");
            Assert.Equal(TileState.Empty, map.GetCellState((int)MathF.Floor(clod.SpawnPos.X / T), (int)MathF.Floor(clod.SpawnPos.Y / T)));

            float maxTravel = 0f;
            for (int f = 0; f < 12 && !clod.Detonated; f++)
            {
                sim.Step(new PlayerInput { MouseWorldPosition = to });
                maxTravel = MathF.Max(maxTravel, (clod.Body.Position - clod.SpawnPos).Length());
            }
            output.WriteLine($"spawn {clod.SpawnPos} detonated {clod.Detonated} travel {maxTravel / T:F1} tiles");
            Assert.True(maxTravel > 2f * T, $"the clod burst near its spawn (travelled {maxTravel / T:F1} tiles)");
        });
    }

    private static int LayerSolids(ChunkMap m, int x0, int x1, int y0, int y1)
    {
        int n = 0;
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                foreach (var z in new[] { TileZLayer.Foreground, TileZLayer.Mid, TileZLayer.Background })
                    if (m.GetCellState(x, y, z) == TileState.Solid || m.GetCellState(x, y, z) == TileState.Sprouting) n++;
        return n;
    }

    // A thrown wood clod bursts on the ground beside a trunk (which a -1 deposit could
    // grow from) and places nothing; a dirt clod thrown the same way leaves a mound (the
    // control).
    [Theory]
    [InlineData(TileType.Wood, false)]
    [InlineData(TileType.Dirt, true)]
    public void ThrownClod_WoodPlacesNothing(TileType type, bool expectMound)
    {
        var map = Ground(40, 10, 4);
        for (int y = 5; y < 10; y++) map.EditorSetCell(21, y, TileState.Solid, TileType.Wood);
        var sim = new Simulation(map, new Vector2(3.5f * T, StandY(10)));
        for (int f = 0; f < 5; f++) sim.Step(new PlayerInput());
        int before = LayerSolids(map, 10, 30, 0, 13);

        var clod = LobbedAreaProjectile.MakeAutoThrown(CellCenter(20, 4), new Vector2(0f, 200f), 4, type,
                                                       sim.HitIds.Next(), Faction.Player2);
        sim.SpawnEntity(clod);
        for (int f = 0; f < 120; f++) sim.Step(new PlayerInput());
        Assert.True(clod.Detonated, "the clod should land");
        int after = LayerSolids(map, 10, 30, 0, 13);
        output.WriteLine($"{type}: solids {before} -> {after}");
        if (expectMound) Assert.True(after > before, "the control clod should leave a mound");
        else             Assert.Equal(before, after);
    }
}
