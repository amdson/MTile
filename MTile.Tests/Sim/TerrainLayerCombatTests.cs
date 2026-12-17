using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Z-layer combat and z=0 clod peeling (Plans/TODO_GROUP_D_PLAN.md §2.5, D2, D6):
// attacks and blasts hit a stacked cell top block first with the leftover carrying on;
// leaves and trunks never occlude; a leaf in front of buried ground opens no path into
// it; weapon bounce and rock-clang sparks read the layer actually struck while skipping
// soft +1 leaves (so weak leaf hits never bounce or steal stone bounce); internal
// mid-plane systems and clod peeling stay on z = 0 only.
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

    // Soft +1 foliage never bounces weapons (even on weak non-breaking hits or without
    // break protection), and never latches the per-attack recoil dedupe so 0 Stone or
    // -1 Wood behind it still bounces cleanly on the next frame once exposed.
    [Fact]
    public void Bounce_LeavesNeverBounce_AndWeakLeafHitDoesNotStealStoneBounceOnNextFrame()
    {
        float leafHp = Hp(TileType.Leaves);

        // 1. Weak non-breaking hit on lone +1 Leaves: zero recoil regardless of break-protect or mode.
        var leaf = new ChunkMap();
        leaf.EditorSetCell(0, 0, TileState.Solid, TileType.Leaves);
        Assert.Equal(Vector2.Zero, Apply(leaf, Bounce(0, 0, leafHp * 0.4f, 10)).PeekRecoil(10));
        Assert.True(leaf.IsSolidCell(0, 0, TileZLayer.Foreground));

        var unprotected = new Hitbox(
            Cells(0, 0, 0, 0), hitId: 11, damage: leafHp * 0.2f,
            knockbackImpulse: new Vector2(1000f, 0f), owner: Faction.Player1, source: EntityId.None,
            recoilScale: 1f, recoilBreakProtected: false,
            mode: KnockbackMode.Collision, strikeDir: new Vector2(1f, 0f),
            strikeVelocity: new Vector2(300f, 0f), strikeMass: 2.5f);
        Assert.Equal(Vector2.Zero, Apply(leaf, unprotected).PeekRecoil(11));

        var impulse = new Hitbox(
            Cells(0, 0, 0, 0), hitId: 12, damage: leafHp * 0.2f,
            knockbackImpulse: new Vector2(1000f, 0f), owner: Faction.Player1, source: EntityId.None,
            recoilScale: 1f, recoilBreakProtected: false, mode: KnockbackMode.Impulse);
        Assert.Equal(Vector2.Zero, Apply(leaf, impulse).PeekRecoil(12));

        // 2. Multi-frame slash (same HitId) on +1 Leaves over 0 Stone:
        //    Frame 1 chips the leaf without breaking it -> no bounce, no latch.
        //    Frame 2 breaks the leaf and hits 0 Stone -> bounces off Stone!
        //    Frame 3 hits 0 Stone again -> latched, zero recoil.
        var stoneStack = new ChunkMap();
        stoneStack.EditorSetCell(0, 0, TileState.Solid, TileType.Stone);
        stoneStack.EditorSetCell(0, 0, TileState.Solid, TileType.Leaves);
        var combat   = new CombatSystem();
        var hitboxes = new HitboxWorld();
        var hurt     = new HurtboxWorld();

        var frame1 = Bounce(0, 0, leafHp * 0.5f, hitId: 20);
        hitboxes.Publish(frame1);
        combat.Apply(stoneStack, hitboxes, hurt, _ => null);
        Assert.True(stoneStack.IsSolidCell(0, 0, TileZLayer.Foreground));
        Assert.Equal(0f, stoneStack.Damage.Get(0, 0));
        Assert.Equal(Vector2.Zero, combat.PeekRecoil(20));

        hitboxes.Clear();
        var frame2 = Bounce(0, 0, leafHp * 0.6f + 0.1f, hitId: 20);
        hitboxes.Publish(frame2);
        combat.Apply(stoneStack, hitboxes, hurt, _ => null);
        var wantStone = HitResolver.TileRecoil(in frame2, MaterialStrengths.RestitutionFor(TileType.Stone));
        var gotStone  = combat.PeekRecoil(20);
        Assert.False(stoneStack.IsSolidCell(0, 0, TileZLayer.Foreground));
        Assert.True(stoneStack.Damage.Get(0, 0) > 0f);
        Assert.NotEqual(Vector2.Zero, gotStone);
        Assert.Equal(wantStone.X, gotStone.X, 3);
        Assert.Equal(wantStone.Y, gotStone.Y, 3);

        hitboxes.Clear();
        hitboxes.Publish(Bounce(0, 0, 0.1f, hitId: 20));
        combat.Apply(stoneStack, hitboxes, hurt, _ => null);
        Assert.Equal(Vector2.Zero, combat.PeekRecoil(20));

        // 3. -1 Wood behind +1 Leaves also preserves weapon bounce (D6) after Frame 1 leaf chip.
        var woodStack = new ChunkMap();
        woodStack.EditorSetCell(0, 0, TileState.Solid, TileType.Wood);
        woodStack.EditorSetCell(0, 0, TileState.Solid, TileType.Leaves);
        var woodCombat = new CombatSystem();
        hitboxes.Clear();
        hitboxes.Publish(Bounce(0, 0, leafHp * 0.5f, hitId: 21));
        woodCombat.Apply(woodStack, hitboxes, hurt, _ => null);
        Assert.Equal(Vector2.Zero, woodCombat.PeekRecoil(21));

        hitboxes.Clear();
        var woodFrame2 = Bounce(0, 0, leafHp * 0.6f + 0.1f, hitId: 21);
        hitboxes.Publish(woodFrame2);
        woodCombat.Apply(woodStack, hitboxes, hurt, _ => null);
        var wantWood = HitResolver.TileRecoil(in woodFrame2, MaterialStrengths.RestitutionFor(TileType.Wood));
        var gotWood  = woodCombat.PeekRecoil(21);
        Assert.False(woodStack.IsSolidCell(0, 0, TileZLayer.Foreground));
        Assert.NotEqual(Vector2.Zero, gotWood);
        Assert.Equal(wantWood.X, gotWood.X, 3);
        Assert.Equal(wantWood.Y, gotWood.Y, 3);
    }

    // Slashing +1 Leaves never emits rock-clang OnTerrainStrike sparks, and a closer leaf
    // cell never steals bestStrike from 0 Stone or -1 Wood struck by the same swing.
    [Fact]
    public void TerrainStrike_SkipsLeaves_AndDoesNotStealBestStrikeFromStoneOrWood()
    {
        float leafHp = Hp(TileType.Leaves);
        var strikes = new List<(int hitId, Vector2 pos, Vector2 dir)>();

        // 1. Lone +1 Leaves: neither a weak chip nor a breaking slash emits OnTerrainStrike.
        var leafOnly = new ChunkMap();
        leafOnly.EditorSetCell(2, 0, TileState.Solid, TileType.Leaves);
        var combat = new CombatSystem();
        combat.OnTerrainStrike += (id, p, d) => strikes.Add((id, p, d));
        var hb = new HitboxWorld();
        hb.Publish(Box(Cells(2, 0, 2, 0), leafHp * 0.5f, CellCenter(0, 0), hitId: 1));
        combat.Apply(leafOnly, hb, new HurtboxWorld(), _ => null);
        hb.Clear();
        hb.Publish(Box(Cells(2, 0, 2, 0), leafHp * 2f, CellCenter(0, 0), hitId: 2));
        combat.Apply(leafOnly, hb, new HurtboxWorld(), _ => null);
        Assert.Empty(strikes);

        // 2. Closer +1 Leaves at (1,0) + further 0 Stone at (2,0) in a region centred on (1,0):
        //    the leaf must not steal bestStrike from the stone.
        var mixed = new ChunkMap();
        mixed.EditorSetCell(1, 0, TileState.Solid, TileType.Leaves);
        mixed.EditorSetCell(2, 0, TileState.Solid, TileType.Stone);
        hb.Clear();
        var region = new BoundingBox(0.5f * T, 0f, 2.5f * T, T); // centre at x=1.5T (inside leaf col 1)
        hb.Publish(Box(region, leafHp * 0.5f, CellCenter(0, 0), hitId: 3));
        combat.Apply(mixed, hb, new HurtboxWorld(), _ => null);
        Assert.Single(strikes);
        Assert.True(strikes[0].pos.X >= 2f * T - 1e-3f,
            $"bestStrike should land on stone at x>=2T, got {strikes[0].pos}");

        // 3. +1 Leaves over -1 Wood: weak leaf hit stays silent; breaking through into Wood fires.
        strikes.Clear();
        var trunk = new ChunkMap();
        trunk.EditorSetCell(2, 0, TileState.Solid, TileType.Wood);
        trunk.EditorSetCell(2, 0, TileState.Solid, TileType.Leaves);
        hb.Clear();
        hb.Publish(Box(Cells(2, 0, 2, 0), leafHp * 0.5f, CellCenter(0, 0), hitId: 4));
        combat.Apply(trunk, hb, new HurtboxWorld(), _ => null);
        Assert.Empty(strikes);

        hb.Clear();
        hb.Publish(Box(Cells(2, 0, 2, 0), leafHp + 0.1f, CellCenter(0, 0), hitId: 4));
        combat.Apply(trunk, hb, new HurtboxWorld(), _ => null);
        Assert.Single(strikes);
    }

    // 0-damage hits must short-circuit cleanly: false return, no ghost 0f entries in
    // ChunkMap.Damage, and zero recoil in CombatSystem.
    [Fact]
    public void DamageCellStack_ZeroDamage_ReturnsFalse_RecordsNoDamage_AndTriggersNoRecoil()
    {
        var m = new ChunkMap();
        m.EditorSetCell(3, 3, TileState.Solid, TileType.Wood);
        m.EditorSetCell(3, 3, TileState.Solid, TileType.Stone);
        m.EditorSetCell(3, 3, TileState.Solid, TileType.Leaves);

        Assert.False(m.DamageCellStack(3, 3, 0f, out var sum));
        Assert.False(sum.Struck);
        Assert.False(sum.Stopped);
        Assert.False(sum.AnyBroken);
        Assert.Empty(m.Damage.Damaged);

        foreach (var z in new[] { TileZLayer.Foreground, TileZLayer.Mid, TileZLayer.Background })
            Assert.False(m.DamageCellAtLayer(3, 3, z, 0f));
        Assert.Empty(m.Damage.Damaged);

        var combat = Apply(m, Bounce(3, 3, 0f, hitId: 42));
        Assert.Equal(Vector2.Zero, combat.PeekRecoil(42));
        Assert.Empty(m.Damage.Damaged);
    }

    // CanRequestTile matches TryRequestTile for same-cell -1 Wood / +1 Leaves anchors.
    [Fact]
    public void CanRequestTile_ReturnsTrue_ForOpenMidOverWoodOrLeafAnchor()
    {
        var m = new ChunkMap();
        m.EditorSetCell(5, 5, TileState.Solid, TileType.Wood);
        Assert.True(m.CanRequestTile(5, 5));
        Assert.NotNull(m.TryRequestTile(5, 5, TileType.Dirt));
        Assert.False(m.CanRequestTile(5, 5)); // now occupied by a live sprout

        m.EditorSetCell(8, 5, TileState.Solid, TileType.Leaves);
        Assert.True(m.CanRequestTile(8, 5));

        // Open cell with neither solid mid neighbours nor a same-cell anchor stays false.
        Assert.False(m.CanRequestTile(12, 5));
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

    // ── Clods (z = 0 only) ──────────────────────────────────────────────────────

    private static float StandY(int surfaceRow)
        => surfaceRow * T - PlayerCharacter.Radius - MovementConfig.Current.FoldHoverOffset;

    private static ChunkMap Ground(int width, int surfaceRow, int depth, TileType type = TileType.Stone)
    {
        var rows = new List<string>();
        for (int y = 0; y < surfaceRow; y++) rows.Add(new string('O', width));
        for (int y = 0; y < depth; y++) rows.Add(new string('X', width));
        var map = SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);
        if (type != TileType.Stone)
        {
            for (int x = 0; x < width; x++)
                for (int y = surfaceRow; y < surfaceRow + depth; y++)
                    map.EditorSetCell(x, y, TileState.Solid, type);
        }
        return map;
    }

    private static void WithGrab(bool autoThrow, Action run, bool peelEnabled = true)
    {
        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled, prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = peelEnabled;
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

    // Clod peeling is z = 0 only: a stacked cell (leaf + dirt + trunk) peels only the
    // z = 0 dirt, leaving +1 Leaves and -1 Wood intact; a follow-up grab on the bare
    // leaf/trunk stack takes nothing.
    [Fact]
    public void Peel_IgnoresLeavesAndWood_PeelsMidDirtFromStackedCell()
    {
        WithGrab(autoThrow: false, () =>
        {
            var map = Ground(30, 10, 4);
            map.EditorSetCell(10, 4, TileState.Solid, TileType.Dirt);
            map.EditorSetCell(10, 4, TileState.Solid, TileType.Leaves);
            map.EditorSetCell(10, 4, TileState.Solid, TileType.Wood);
            var sim = new Simulation(map, new Vector2(8.5f * T, StandY(10)));
            for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

            var on = CellCenter(10, 4);
            var to = on + new Vector2(-3f * T, -1f * T);

            var first = Grab(sim, on, to);
            Assert.True(first.Count >= 1, "should peel the z = 0 dirt block");
            Assert.Equal(TileType.Dirt, first[0].TileType);
            Assert.False(map.IsSolidCell(10, 4), "z = 0 dirt should be harvested");
            Assert.True(map.IsSolidCell(10, 4, TileZLayer.Foreground), "+1 leaf must stay intact");
            Assert.True(map.IsSolidCell(10, 4, TileZLayer.Background), "-1 wood must stay intact");

            // Now only +1 Leaves and -1 Wood remain: grabbing again must take nothing.
            var second = Grab(sim, on, to);
            Assert.Empty(second);
            Assert.True(map.IsSolidCell(10, 4, TileZLayer.Foreground));
            Assert.True(map.IsSolidCell(10, 4, TileZLayer.Background));
        });
    }

    // Pulling z = 0 dirt straight up through overhanging +1 leaves and a -1 trunk peels
    // the mid dirt cleanly without mixed-layer slack or disturbing the foliage/trunk.
    [Fact]
    public void Peel_MidDirtGround_PeelsCleanlyThroughOverhangingLeavesAndTrunk()
    {
        WithGrab(autoThrow: true, () =>
        {
            var map = Ground(40, 10, 4, TileType.Dirt);
            for (int x = 4; x <= 18; x++)
                for (int y = 6; y <= 12; y++) map.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
            for (int x = 10; x <= 12; x++)
                for (int y = 5; y <= 12; y++) map.EditorSetCell(x, y, TileState.Solid, TileType.Wood);

            var sim = new Simulation(map, new Vector2(8.5f * T, StandY(10)));
            for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

            var on = CellCenter(11, 10);
            var to = on + new Vector2(0f, -4f * T);
            var clods = Grab(sim, on, to, after: 0);
            Assert.True(clods.Count >= 1, "should peel the z = 0 dirt right through overhanging layers");
            Assert.Equal(TileType.Dirt, clods[0].TileType);
            Assert.False(map.IsSolidCell(11, 10), "z = 0 dirt at the pull site should be harvested");
            Assert.True(map.IsSolidCell(11, 10, TileZLayer.Foreground), "+1 leaves must remain intact");
            Assert.True(map.IsSolidCell(11, 8,  TileZLayer.Foreground), "overhanging +1 leaves must remain intact");
            Assert.True(map.IsSolidCell(11, 10, TileZLayer.Background), "-1 trunk must remain intact");
            Assert.True(map.IsSolidCell(11, 8,  TileZLayer.Background), "overhanging -1 trunk must remain intact");
        });
    }

    // Shift+LMB over bare +1 Leaves or -1 Wood (open z = 0 air) within GrabReach must NOT
    // start BlockGrabAction or hijack an opponent grab.
    [Theory]
    [InlineData(TileType.Leaves)]
    [InlineData(TileType.Wood)]
    public void Peel_BareLeavesOrWood_NeverHijacksOpponentGrab(TileType layerType)
    {
        var map = Ground(30, 10, 4);
        float floorTop = 10f * T;
        float restY = floorTop - PlayerCharacter.Radius;
        var attackerStart = new Vector2(8.5f * T, restY);
        var victimStart   = new Vector2(8.5f * T + 25f, restY);
        var mouse         = new Vector2(victimStart.X + 20f, restY - 4f);
        int gx = (int)MathF.Floor(mouse.X / T);
        int gy = (int)MathF.Floor(mouse.Y / T);
        var z = TileTypes.DefaultZLayer(layerType);
        map.EditorSetCell(gx, gy, TileState.Solid, layerType);

        var script = new InputScript()
            .For(10, new PlayerInput { MouseWorldPosition = mouse })
            .Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = mouse });
        var seen = new HashSet<string>();
        bool victimGrabbed = false;
        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = map,
            Frames  = 30,
            Dt      = 1f / 60f,
            Gravity = new Vector2(0f, 600f),
            Players = new[]
            {
                new SimPlayer { StartPosition = attackerStart, Script = script },
                new SimPlayer { StartPosition = victimStart,   Faction = Faction.Neutral },
            },
        }, onFrame: (f, ps) =>
        {
            seen.Add(ps[0].CurrentActionName);
            if (ps[1].Combat.GrabbedActive) victimGrabbed = true;
        });

        output.WriteLine($"{layerType} at ({gx},{gy}): actions [{string.Join(", ", seen)}] grabbed={victimGrabbed}");
        Assert.Contains("GrabAction", seen);
        Assert.DoesNotContain("BlockGrabAction", seen);
        Assert.True(victimGrabbed, $"Shift+LMB over bare {layerType} should grab the nearby opponent");
        Assert.True(map.IsSolidCell(gx, gy, z), $"{layerType} should remain untouched");
    }

    // Legacy drag-rip (BlockPeelEnabled = false) also harvests z = 0 only.
    [Fact]
    public void LegacyRip_HarvestsMidOnly_LeavesAndWoodUntouched()
    {
        WithGrab(autoThrow: false, peelEnabled: false, run: () =>
        {
            var map = Ground(30, 10, 4, TileType.Dirt);
            for (int x = 9; x <= 13; x++)
                for (int y = 8; y <= 11; y++)
                {
                    map.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
                    map.EditorSetCell(x, y, TileState.Solid, TileType.Wood);
                }
            var sim = new Simulation(map, new Vector2(8.5f * T, StandY(10)));
            for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

            var on = CellCenter(11, 10);
            var to = on + new Vector2(20f, 0f);
            var clods = Grab(sim, on, to, paint: 5, pull: 10, after: 10);
            Assert.True(clods.Count >= 1, "legacy rip should harvest z = 0 dirt");
            Assert.Equal(TileType.Dirt, clods[0].TileType);
            Assert.False(map.IsSolidCell(11, 10));
            Assert.True(map.IsSolidCell(11, 10, TileZLayer.Foreground));
            Assert.True(map.IsSolidCell(11, 10, TileZLayer.Background));
        });
    }
}
