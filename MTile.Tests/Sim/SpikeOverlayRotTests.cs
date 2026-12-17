using System;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// Block-eating thorns (World/ThornRot.cs). Rules only: what rots, how far, and that it
// replays. Durations are read from ThornRot, never pinned.
public class SpikeOverlayRotTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;
    private const int W = 40, FloorRow = 20, Deep = 6;

    private static ChunkMap Ground()
    {
        var rows = Enumerable.Repeat(new string('O', W), FloorRow)
            .Concat(Enumerable.Repeat(new string('X', W), Deep));
        return SimTerrain.FromAscii(string.Join("\n", rows));
    }

    private static void Tick(ChunkMap m, int n) { for (int i = 0; i < n; i++) m.TickSprouts(Dt); }

    private static void Build(ChunkMap m, int x0, int y0, int x1, int y1, byte owner = BlockOwnership.Player1)
    {
        for (int x = x0; x <= x1; x++)
        for (int y = y0; y <= y1; y++)
        {
            m.EditorSetCell(x, y, TileState.Solid, TileType.Stone);
            m.Ownership.Stamp(x, y, owner, m.TerrainFrame);
        }
    }

    private static int Solid(ChunkMap m, int x0, int y0, int x1, int y1)
    {
        int n = 0;
        for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) if (m.IsSolidCell(x, y)) n++;
        return n;
    }

    private static int Eat(bool loose) => (int)(ThornRot.EatSeconds(TileType.Stone, loose) * 60f) + 2;

    [Fact]
    public void ThornOnNaturalGround_EatsItsBlock_AndNeverPastItsReach()
    {
        var m = Ground();
        Assert.True(m.TryRequestSpike(20, FloorRow - 1, Teams.Player, rooting: true));
        Tick(m, ThornRot.RootDelayFrames + 1);
        Assert.True(m.Rot.Has(20, FloorRow));
        Tick(m, Eat(false) * 5);
        Assert.False(m.IsSolidCell(20, FloorRow));
        int lost = W * Deep - Solid(m, 0, FloorRow, W - 1, FloorRow + Deep - 1);
        output.WriteLine($"natural blocks lost: {lost}");
        Assert.Equal(W * (Deep - 1), Solid(m, 0, FloorRow + 1, W - 1, FloorRow + Deep - 1));   // never down
        Assert.InRange(lost, 1, 1 + 2 * ThornRot.MaxSetSide);
        Assert.Equal(0, m.Rot.Count);                                                          // and it ends
    }

    [Theory]
    [InlineData(BlockOwnership.Player1)]
    [InlineData(BlockOwnership.Player2)]
    public void ThornAtTheFootOfAFreshTower_RotsUpThroughIt_WhoeverBuiltIt(byte owner)
    {
        var m = Ground();
        Build(m, 20, FloorRow - 10, 22, FloorRow - 1, owner);
        Assert.True(m.TryRequestSpike(19, FloorRow - 1, Teams.Player, rooting: true));
        Tick(m, ThornRot.RootDelayFrames + 1);
        Assert.True(m.Rot.Has(20, FloorRow - 1));          // the tower, not the floor beside it
        Tick(m, Eat(true) * 4);
        int left = Solid(m, 20, FloorRow - 10, 22, FloorRow - 1);
        output.WriteLine($"tower blocks left: {left} / 30");
        Assert.True(left < 10);
    }

    [Fact]
    public void SolidifiedBuild_RotsOnlyWithinReachOfTheThorn()
    {
        var m = Ground();
        Build(m, 20, FloorRow - 10, 24, FloorRow - 1);
        Tick(m, ThornRot.SolidifyFrames);
        Assert.True(m.TryRequestSpike(19, FloorRow - 1, Teams.Player, rooting: true));
        Assert.False(ThornRot.IsLoose(m, 20, FloorRow - 1, m.TerrainFrame));
        Tick(m, Eat(false) * 6);
        for (int x = 20; x <= 24; x++)
        for (int y = FloorRow - 10; y < FloorRow - 1 - ThornRot.MaxSetUp; y++)
            Assert.True(m.IsSolidCell(x, y), $"({x},{y}) rotted");
    }

    [Fact]
    public void OnlyRootingThorns_OnBreakableBlocks_Rot()
    {
        var m = Ground();
        m.EditorSetCell(30, FloorRow, TileState.Solid, TileType.Hardened);
        Assert.True(m.TryRequestSpike(10, FloorRow - 1, Teams.Enemies));                  // a stage hazard
        Assert.True(m.TryRequestSpike(30, FloorRow - 1, Teams.Player, rooting: true));   // on bedrock
        Tick(m, ThornRot.RootDelayFrames * 4);
        Assert.Equal(0, m.Rot.Count);
        Assert.Equal(TileState.Spike, m.GetCellState(10, FloorRow - 1));
        Assert.Equal(TileState.Spike, m.GetCellState(30, FloorRow - 1));
    }

    [Fact]
    public void KnockingAThornOffBeforeItRoots_SavesTheBlock()
    {
        var m = Ground();
        Assert.True(m.TryRequestSpike(20, FloorRow - 1, Teams.Player, rooting: true));
        Tick(m, ThornRot.RootDelayFrames / 2);
        m.DamageCell(20, FloorRow - 1, 1f);
        Assert.False(m.Rot.IsRooting(20, FloorRow - 1));
        Tick(m, ThornRot.RootDelayFrames * 2);
        Assert.Equal(0, m.Rot.Count);
    }

    [Fact]
    public void SnapshotMidRot_ReplaysIdentically()
    {
        var m = Ground();
        Build(m, 16, FloorRow - 8, 24, FloorRow - 1);
        Assert.True(m.TryRequestSpike(15, FloorRow - 1, Teams.Player, rooting: true));
        Assert.True(m.TryRequestSpike(5, FloorRow - 1, Teams.Player2, rooting: true));
        Tick(m, ThornRot.RootDelayFrames + ThornRot.SideIntervalFrames * 2);
        Assert.True(m.Rot.Count > 1);
        var snap = m.CaptureTerrain();
        ulong s0 = m.ChecksumTerrain();
        var sums = new ulong[900];
        for (int i = 0; i < sums.Length; i++) { Tick(m, 1); sums[i] = m.ChecksumTerrain(); }
        m.RestoreTerrain(snap);
        Assert.Equal(s0, m.ChecksumTerrain());
        for (int i = 0; i < sums.Length; i++) { Tick(m, 1); Assert.Equal(sums[i], m.ChecksumTerrain()); }
    }

    [Fact]
    public void StrengthTable_ThornInfestedBlocks_Lose80PercentDurability()
    {
        Assert.Equal(0.2f, MaterialStrengths.ThornInfestedDurabilityScale, 4);
        foreach (var type in new[] { TileType.Dirt, TileType.Stone, TileType.Sand, TileType.Wood, TileType.Cobblestone, TileType.Obsidian })
        {
            float normal   = TileDamage.MaxHPFor(type);
            float infested = TileDamage.MaxHPFor(type, thornInfested: true);
            Assert.Equal(normal * 0.2f, infested, 4);
        }

        var m = Ground();
        Assert.Equal(TileDamage.MaxHPFor(TileType.Stone), m.MaxHPFor(20, FloorRow), 4);
        Assert.True(m.TryRequestSpike(20, FloorRow - 1, Teams.Player, rooting: true));
        Tick(m, ThornRot.RootDelayFrames + 1);
        Assert.True(m.Rot.Has(20, FloorRow));
        Assert.Equal(TileDamage.MaxHPFor(TileType.Stone) * 0.2f, m.MaxHPFor(20, FloorRow), 4);
    }

    [Theory]
    [InlineData(TileType.Dirt)]
    [InlineData(TileType.Stone)]
    [InlineData(TileType.Planks)]   // Wood lives on z = -1 now; Planks is the mid wooden block
    public void InfestedBlock_BreaksAt20PercentNormalDamage_WhileUninfestedRequires100Percent(TileType type)
    {
        var m = Ground();
        m.EditorSetCell(10, FloorRow, TileState.Solid, type);   // will be thorn-infested
        m.EditorSetCell(30, FloorRow, TileState.Solid, type);   // healthy control

        Assert.True(m.TryRequestSpike(10, FloorRow - 1, Teams.Player, rooting: true));
        Tick(m, ThornRot.RootDelayFrames + 1);
        Assert.True(m.Rot.Has(10, FloorRow));
        Assert.False(m.Rot.Has(30, FloorRow));

        float normalMax = TileDamage.MaxHPFor(type);
        // Below 20% durability: infested block survives (only took 1 rot tick + 10% hit).
        Assert.False(m.DamageCell(10, FloorRow, normalMax * 0.10f));
        Assert.True(m.IsSolidCell(10, FloorRow));

        // Another 11% pushes total past 20% of normal MaxHP -> infested block breaks!
        Assert.True(m.DamageCell(10, FloorRow, normalMax * 0.11f));
        Assert.False(m.IsSolidCell(10, FloorRow));

        // Meanwhile the healthy block takes 95% damage and stays solid, breaking only at 100%.
        Assert.False(m.DamageCell(30, FloorRow, normalMax * 0.95f));
        Assert.True(m.IsSolidCell(30, FloorRow));
        Assert.True(m.DamageCell(30, FloorRow, normalMax * 0.06f));
        Assert.False(m.IsSolidCell(30, FloorRow));
    }

    [Fact]
    public void PreDamagedBlock_Above20Percent_BreaksCleanlyOnceInfested()
    {
        var m = Ground();
        float normalMax = TileDamage.MaxHPFor(TileType.Stone);
        // Pre-damage to 30% of normal MaxHP (survives while healthy).
        Assert.False(m.DamageCell(20, FloorRow, normalMax * 0.30f));
        Assert.True(m.IsSolidCell(20, FloorRow));

        Assert.True(m.TryRequestSpike(20, FloorRow - 1, Teams.Player, rooting: true));
        // On RootDelayFrames the thorn roots; on the next tick rot applies its first eat tick
        // against effective MaxHP (20%) and the pre-damaged block breaks cleanly.
        Tick(m, ThornRot.RootDelayFrames + 2);
        Assert.False(m.IsSolidCell(20, FloorRow));
        Assert.False(m.Rot.Has(20, FloorRow));
    }

    [Theory]
    [InlineData(TileType.Dirt, true)]
    [InlineData(TileType.Dirt, false)]
    [InlineData(TileType.Stone, true)]
    public void ThornRot_SelfEatDuration_MatchesEatSeconds_Not5xFaster(TileType type, bool loose)
    {
        var m = new ChunkMap();
        // Isolated single block so no neighbour spreads interfere with timing measurement.
        m.EditorSetCell(10, 10, TileState.Solid, type);
        if (loose) m.Ownership.Stamp(10, 10, BlockOwnership.Player1, m.TerrainFrame);
        Assert.True(m.TryRequestSpike(10, 9, Teams.Player, rooting: true));

        // Step right up to the frame the thorn roots into (10, 10).
        Tick(m, ThornRot.RootDelayFrames);
        Assert.True(m.Rot.Has(10, 10));
        Assert.Equal(0f, m.Damage.Get(10, 10));

        int expectedFrames = (int)MathF.Round(ThornRot.EatSeconds(type, loose) * 60f);
        // Past 25% of EatSeconds (would already be gone if rot ate 5x too fast): must still be solid.
        Tick(m, expectedFrames / 4 + 2);
        Assert.True(m.IsSolidCell(10, 10), $"Block broke too fast (at {expectedFrames / 4 + 2}f vs {expectedFrames}f)");

        // Just before EatSeconds completes: still solid.
        int remaining = expectedFrames - (expectedFrames / 4 + 2);
        Tick(m, remaining - 2);
        Assert.True(m.IsSolidCell(10, 10), $"Block broke early before {expectedFrames}f");

        // Within a couple frames of EatSeconds: broken.
        Tick(m, 4);
        Assert.False(m.IsSolidCell(10, 10), $"Block did not break on schedule (~{expectedFrames}f)");
        output.WriteLine($"{type} loose={loose}: broke on schedule around {expectedFrames}f ({ThornRot.EatSeconds(type, loose):F2}s)");
    }

    [Fact]
    public void CombatSystem_RespectsInfestedEffectiveMaxHP_ForMaterialCapAndRecoilGates()
    {
        const float T = Chunk.TileSize;
        var m = Ground();
        // Infest (10, FloorRow), leave (25, FloorRow) healthy Stone.
        Assert.True(m.TryRequestSpike(10, FloorRow - 1, Teams.Player, rooting: true));
        Tick(m, ThornRot.RootDelayFrames + 1);
        Assert.True(m.Rot.Has(10, FloorRow));

        float stoneMax = TileDamage.MaxHPFor(TileType.Stone);
        float halfStone = stoneMax * 0.5f;   // above infested (0.2x), below healthy (1.0x)

        // 1. TileMaxMaterialHP gate: skips healthy Stone, damages & breaks infested Stone.
        var combat = new CombatSystem();
        var hitboxes = new HitboxWorld();
        var hurtboxes = new HurtboxWorld();
        var healthyBox = new BoundingBox(25 * T + 1f, FloorRow * T + 1f, 26 * T - 1f, (FloorRow + 1) * T - 1f);
        var infestedBox = new BoundingBox(10 * T + 1f, FloorRow * T + 1f, 11 * T - 1f, (FloorRow + 1) * T - 1f);
        hitboxes.Publish(new Hitbox(healthyBox, hitId: 1, damage: halfStone, Vector2.UnitY * 200f,
                                    Faction.Player1, EntityId.None, targets: HitTargets.TilesOnly,
                                    tileMaxMaterialHP: halfStone));
        hitboxes.Publish(new Hitbox(infestedBox, hitId: 2, damage: halfStone, Vector2.UnitY * 200f,
                                    Faction.Player1, EntityId.None, targets: HitTargets.TilesOnly,
                                    tileMaxMaterialHP: halfStone));
        combat.Apply(m, hitboxes, hurtboxes, _ => null);

        Assert.Equal(0f, m.Damage.Get(25, FloorRow));     // healthy stone skipped by TileMaxMaterialHP
        Assert.False(m.IsSolidCell(10, FloorRow));        // infested stone passed gate & broke

        // 2. RecoilMinMaterialHP gate: recoils off healthy Stone, skips recoil off infested Stone.
        Assert.True(m.TryRequestSpike(15, FloorRow - 1, Teams.Player, rooting: true));
        Tick(m, ThornRot.RootDelayFrames + 1);
        Assert.True(m.Rot.Has(15, FloorRow));

        var hitboxes2 = new HitboxWorld();
        var infestedBox2 = new BoundingBox(15 * T + 1f, FloorRow * T + 1f, 16 * T - 1f, (FloorRow + 1) * T - 1f);
        hitboxes2.Publish(new Hitbox(healthyBox, hitId: 3, damage: 0.05f, Vector2.UnitY * 200f,
                                     Faction.Player1, EntityId.None, targets: HitTargets.TilesOnly,
                                     recoilScale: 1f, recoilMinMaterialHP: halfStone, recoilBreakProtected: false));
        hitboxes2.Publish(new Hitbox(infestedBox2, hitId: 4, damage: 0.05f, Vector2.UnitY * 200f,
                                     Faction.Player1, EntityId.None, targets: HitTargets.TilesOnly,
                                     recoilScale: 1f, recoilMinMaterialHP: halfStone, recoilBreakProtected: false));
        combat.Apply(m, hitboxes2, hurtboxes, _ => null);

        Assert.True(combat.PeekRecoil(3).Length() > 0f, "Expected recoil off healthy stone");
        Assert.Equal(Vector2.Zero, combat.PeekRecoil(4));  // infested stone is below RecoilMinMaterialHP
    }

    [Fact]
    public void ThornRot_EmitsGrowAndCrumbleEvents_AcrossLifecycle()
    {
        var m = Ground();
        // Make a 3-wide loose Dirt shelf so rot roots, spreads, fractures, and collapses cleanly.
        for (int x = 18; x <= 20; x++)
        {
            m.EditorSetCell(x, FloorRow - 1, TileState.Solid, TileType.Dirt);
            m.Ownership.Stamp(x, FloorRow - 1, BlockOwnership.Player1, m.TerrainFrame);
        }

        var grows    = new System.Collections.Generic.List<(Vector2 pos, byte kind)>();
        var crumbles = new System.Collections.Generic.List<(Vector2 pos, TileType type, byte stage)>();
        m.OnThornGrow    += (pos, kind) => grows.Add((pos, kind));
        m.OnThornCrumble += (pos, type, stage) => crumbles.Add((pos, type, stage));

        Assert.True(m.TryRequestSpike(17, FloorRow - 1, Teams.Player, rooting: true));
        Assert.Contains(grows, g => g.kind == ThornRot.GrowKindSpike);

        Tick(m, ThornRot.RootDelayFrames + 1);
        Assert.Contains(grows, g => g.kind == ThornRot.GrowKindRoot);

        int eatDirt = (int)(ThornRot.EatSeconds(TileType.Dirt, true) * 60f) + 4;
        Tick(m, eatDirt * 2);

        Assert.Contains(grows, g => g.kind == ThornRot.GrowKindSpread);
        Assert.Contains(crumbles, c => c.stage == 1 && c.type == TileType.Dirt);
        Assert.Contains(crumbles, c => c.stage == 2 && c.type == TileType.Dirt);
        Assert.Contains(crumbles, c => c.stage == ThornRot.CrumbleStageBreak && c.type == TileType.Dirt);
        output.WriteLine($"grow events: {grows.Count}, crumble events: {crumbles.Count}");
    }
}
