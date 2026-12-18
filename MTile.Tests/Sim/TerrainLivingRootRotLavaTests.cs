using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;

namespace MTile.Tests.Sim;

// Deterministic simulation tests for:
//   - LivingRootOverlay (World/LivingRootOverlay.cs): persistent regenerating vine overlay
//   - BlockRotOverlay (World/BlockRotOverlay.cs): destructive decay overlay on placed blocks
//   - Simultaneous LivingRoot + Rot overlay composition on the same block
//   - Lava fluid (World/Fluids.cs, Physics/FluidForces.cs, PlayerCharacter, Simulation):
//     water-identical geometry at slower propagation speed, swimmable, rapid burn damage
//   - Full Simulation snapshot/restore round-trip determinism across all three systems
public class TerrainLivingRootRotLavaTests
{
    private const float Dt = Simulation.FixedDt;
    private const float T  = Chunk.TileSize;
    private const byte  P1 = BlockOwnership.Player1;

    private static void Tick(ChunkMap c, int frames)
    {
        for (int i = 0; i < frames; i++) c.TickSprouts(Dt);
    }

    private static ChunkMap OpenRoom(int width = 40, int floorRow = 10)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < floorRow; y++) sb.Append(new string('.', width)).Append('\n');
        sb.Append(new string('X', width)).Append('\n');
        return AsciiTerrain.FromAscii(sb.ToString());
    }

    private static ChunkMap FluidPool(char fluidChar, int width = 12, int depth = 6)
    {
        int poolX0 = 14, poolX1 = poolX0 + width - 1;
        var sb = new StringBuilder();
        for (int y = 0; y < 6; y++) sb.Append(new string('.', 40)).Append('\n');
        for (int y = 6; y < 6 + depth; y++)
        {
            for (int x = 0; x < 40; x++)
                sb.Append(x >= poolX0 && x <= poolX1 ? fluidChar : 'X');
            sb.Append('\n');
        }
        sb.Append(new string('X', 40)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());
        Tick(c, 60);
        return c;
    }

    // ── 1. Living Root Overlay ──────────────────────────────────────────────────

    [Fact]
    public void LivingRoot_PersistsOnBreak_AdvancesRegenProgress_AndRestoresOriginalMaterial()
    {
        var c = new ChunkMap();
        c.EditorSetCell(5, 10, TileState.Solid, TileType.Brick);
        c.LivingRoots.Add(5, 10, TileType.Brick);

        Assert.True(c.LivingRoots.Has(5, 10));
        Assert.True(c.LivingRoots.TryGet(5, 10, out var intact));
        Assert.Equal(-1, intact.BrokenFrame);
        Assert.Equal(0f, c.LivingRoots.RegenProgress(in intact, c.TerrainFrame));

        // Break the infested block: overlay remains and arms regen timer.
        Assert.True(c.BreakCell(5, 10));
        Assert.Equal(TileState.Empty, c.GetCellState(5, 10));
        Assert.True(c.LivingRoots.Has(5, 10));
        Assert.True(c.LivingRoots.TryGet(5, 10, out var broken));
        Assert.Equal(c.TerrainFrame, broken.BrokenFrame);

        int dur = c.LivingRoots.DefaultRegenFrames;
        Assert.True(dur > 0);

        // Progress advances strictly monotonically while empty.
        float prevProgress = 0f;
        for (int i = 1; i < dur; i++)
        {
            Tick(c, 1);
            Assert.Equal(TileState.Empty, c.GetCellState(5, 10));
            Assert.True(c.LivingRoots.TryGet(5, 10, out var mid));
            float p = c.LivingRoots.RegenProgress(in mid, c.TerrainFrame);
            Assert.True(p > prevProgress && p < 1f, $"expected monotonic progress at frame {i}, prev={prevProgress}, cur={p}");
            prevProgress = p;
        }

        // Exact completion tick restores the original Brick block directly to Solid.
        Tick(c, 1);
        Assert.Equal(TileState.Solid, c.GetCellState(5, 10));
        Assert.Equal(TileType.Brick, c.GetCellType(5, 10));
        Assert.True(c.LivingRoots.Has(5, 10));
        Assert.True(c.LivingRoots.TryGet(5, 10, out var restored));
        Assert.Equal(-1, restored.BrokenFrame);
        Assert.Equal(0f, c.LivingRoots.RegenProgress(in restored, c.TerrainFrame));

        // Breaking it a second time regenerates it again.
        Assert.True(c.BreakCell(5, 10));
        Assert.Equal(TileState.Empty, c.GetCellState(5, 10));
        Tick(c, dur);
        Assert.Equal(TileState.Solid, c.GetCellState(5, 10));
        Assert.Equal(TileType.Brick, c.GetCellType(5, 10));
    }

    [Fact]
    public void LivingRoot_RespectsCustomPerCellAndDefaultRegenFrames()
    {
        var c = new ChunkMap();
        c.LivingRoots.DefaultRegenFrames = 24;
        c.EditorSetCell(4, 10, TileState.Solid, TileType.Dirt);
        c.EditorSetCell(6, 10, TileState.Solid, TileType.Stone);
        c.LivingRoots.Add(4, 10, TileType.Dirt, regenFrames: 10);
        c.LivingRoots.Add(6, 10, TileType.Stone);   // 0 => uses DefaultRegenFrames (24)

        Assert.True(c.BreakCell(4, 10));
        Assert.True(c.BreakCell(6, 10));

        Tick(c, 9);
        Assert.Equal(TileState.Empty, c.GetCellState(4, 10));
        Assert.Equal(TileState.Empty, c.GetCellState(6, 10));

        Tick(c, 1);   // frame 10: custom cell restores
        Assert.Equal(TileState.Solid, c.GetCellState(4, 10));
        Assert.Equal(TileType.Dirt, c.GetCellType(4, 10));
        Assert.Equal(TileState.Empty, c.GetCellState(6, 10));

        Tick(c, 13);  // frame 23: default cell still regenerating
        Assert.Equal(TileState.Empty, c.GetCellState(6, 10));

        Tick(c, 1);   // frame 24: default cell restores
        Assert.Equal(TileState.Solid, c.GetCellState(6, 10));
        Assert.Equal(TileType.Stone, c.GetCellType(6, 10));
    }

    [Fact]
    public void LivingRoot_CancelsConflictingSprout_WhenRegenerating()
    {
        var c = new ChunkMap();
        c.EditorSetCell(5, 11, TileState.Solid, TileType.Stone);
        c.EditorSetCell(5, 10, TileState.Solid, TileType.Dirt);
        c.LivingRoots.Add(5, 10, TileType.Dirt, regenFrames: 10);

        Assert.True(c.BreakCell(5, 10));
        Tick(c, 8);
        // Player starts growing a Sand sprout into the cavity 2 frames before regen finishes.
        Assert.NotNull(c.TryRequestTile(5, 10, TileType.Sand, owner: P1));
        Assert.Equal(TileState.Sprouting, c.GetCellState(5, 10));

        Tick(c, 2);   // frame 10: living root overrides conflicting sprout with original Dirt
        Assert.Equal(TileState.Solid, c.GetCellState(5, 10));
        Assert.Equal(TileType.Dirt, c.GetCellType(5, 10));
        Assert.False(c.Graph.TryGet(5, 10, out _));
        Assert.False(c.Ownership.TryGet(5, 10, c.TerrainFrame, out _, out _));
    }

    // ── 2. Destructive Rot Overlay ──────────────────────────────────────────────

    [Fact]
    public void RotOverlay_SparesNaturalTerrain_AndRapidlyDestroysPlacedBlocksAndStacks()
    {
        var c = OpenRoom();
        c.RotOverlay.Add(10, 10);
        // Natural unowned dirt sitting directly atop the rot-infested stone block.
        c.EditorSetCell(10, 9, TileState.Solid, TileType.Dirt);

        Tick(c, c.RotOverlay.DecayFrames * 4);
        Assert.Equal(TileState.Solid, c.GetCellState(10, 10));
        Assert.Equal(TileState.Solid, c.GetCellState(10, 9));
        Assert.Equal(0, c.RotOverlay.DecayingCount);

        // Clear the natural cap and place a 3-block player tower atop (10, 10) plus a side block.
        c.EditorSetCell(10, 9, TileState.Empty, TileType.Dirt);
        Assert.NotNull(c.TryRequestTile(10, 9, TileType.Dirt, owner: P1));
        Assert.NotNull(c.TryRequestTile(10, 8, TileType.Dirt, owner: P1));
        Assert.NotNull(c.TryRequestTile(10, 7, TileType.Dirt, owner: P1));
        Assert.NotNull(c.TryRequestTile(11, 9, TileType.Stone, owner: P1));

        // Base block immediately starts decaying on placement.
        Assert.True(c.RotOverlay.TryGetDecay(10, 9, out float p0, c.TerrainFrame));
        Assert.Equal(0f, p0);

        // Mid-way through decay: progress advances smoothly and transitive rot infects the tower.
        Tick(c, 18);
        Assert.True(c.RotOverlay.TryGetDecay(10, 9, out float pMid, c.TerrainFrame));
        Assert.True(pMid > 0.4f && pMid < 0.6f, $"expected ~0.5 decay progress, got {pMid}");
        Assert.True(c.RotOverlay.TryGetDecay(10, 8, out _, c.TerrainFrame));
        Assert.True(c.RotOverlay.TryGetDecay(10, 7, out _, c.TerrainFrame));
        Assert.True(c.RotOverlay.TryGetDecay(11, 9, out _, c.TerrainFrame));

        // After enough frames for the stacked chain to expire, every placed block is destroyed.
        Tick(c, c.RotOverlay.DecayFrames * 2);
        Assert.Equal(TileState.Empty, c.GetCellState(10, 9));
        Assert.Equal(TileState.Empty, c.GetCellState(10, 8));
        Assert.Equal(TileState.Empty, c.GetCellState(10, 7));
        Assert.Equal(TileState.Empty, c.GetCellState(11, 9));
        // Host block and rot overlay remain intact.
        Assert.Equal(TileState.Solid, c.GetCellState(10, 10));
        Assert.True(c.RotOverlay.Has(10, 10));

        // Rot overlay also persists if the host block itself is broken.
        Assert.True(c.BreakCell(10, 10));
        Assert.True(c.RotOverlay.Has(10, 10));
    }

    // ── 3. Simultaneous Living Root + Rot Overlay ───────────────────────────────

    [Fact]
    public void LivingRootAndRot_ComposeSimultaneouslyOnSameCell()
    {
        var c = OpenRoom();
        c.EditorSetCell(12, 10, TileState.Solid, TileType.Dirt);
        c.LivingRoots.Add(12, 10, TileType.Dirt, regenFrames: 20);
        c.RotOverlay.Add(12, 10);

        Assert.True(c.LivingRoots.Has(12, 10));
        Assert.True(c.RotOverlay.Has(12, 10));

        // Break the dual-overlay host block: both overlays persist, and LivingRoot regenerates it.
        Assert.True(c.BreakCell(12, 10));
        Assert.Equal(TileState.Empty, c.GetCellState(12, 10));
        Assert.True(c.LivingRoots.Has(12, 10));
        Assert.True(c.RotOverlay.Has(12, 10));

        Tick(c, 20);
        Assert.Equal(TileState.Solid, c.GetCellState(12, 10));
        Assert.Equal(TileType.Dirt, c.GetCellType(12, 10));

        // Rot overlay MUST NOT destroy the regenerated host block.
        Tick(c, c.RotOverlay.DecayFrames * 3);
        Assert.Equal(TileState.Solid, c.GetCellState(12, 10));
        Assert.Equal(TileType.Dirt, c.GetCellType(12, 10));
        Assert.False(c.RotOverlay.TryGetDecay(12, 10, out _, c.TerrainFrame));

        // Yet placing a player block atop the regenerated dual-overlay block rapidly decays it!
        Assert.NotNull(c.TryRequestTile(12, 9, TileType.Stone, owner: P1));
        Assert.True(c.RotOverlay.TryGetDecay(12, 9, out _, c.TerrainFrame));
        Tick(c, c.RotOverlay.DecayFrames);
        Assert.Equal(TileState.Empty, c.GetCellState(12, 9));
        Assert.Equal(TileState.Solid, c.GetCellState(12, 10));
    }

    // ── 4. Lava Fluid Propagation ───────────────────────────────────────────────

    [Fact]
    public void Lava_FollowsWaterGeometry_AtStrictlySlowerSpeed()
    {
        Assert.True(Fluids.LavaStepFrames > Fluids.StepFrames);

        var water = OpenRoom();
        var lava  = OpenRoom();
        water.SetCellFluid(20, 9, Fluid.SourceCell);
        lava.SetCellFluid(20, 9, Fluid.LavaSourceCell);

        // After 2 water steps (8 frames < LavaStepFrames=14), water has spread 2 cells, lava 0.
        Tick(water, Fluids.StepFrames * 2);
        Tick(lava,  Fluids.StepFrames * 2);
        Assert.Equal(7, Fluid.Strength(water.GetCellFluid(21, 9)));
        Assert.Equal(6, Fluid.Strength(water.GetCellFluid(22, 9)));
        Assert.Equal(Fluid.None, lava.GetCellFluid(21, 9));

        // Reaching LavaStepFrames advances lava by exactly 1 cell (with LavaFlag preserved).
        Tick(lava, Fluids.LavaStepFrames - Fluids.StepFrames * 2);
        byte f1 = lava.GetCellFluid(21, 9);
        Assert.True(Fluid.IsLava(f1));
        Assert.Equal(7, Fluid.Strength(f1));
        Assert.Equal(Fluid.None, lava.GetCellFluid(22, 9));

        // Once settled, lava matches water's exact 7-cell floor spread geometry.
        Tick(water, 400);
        Tick(lava,  400);
        for (int d = 1; d <= 7; d++)
        {
            Assert.True(Fluid.IsLava(lava.GetCellFluid(20 + d, 9)));
            Assert.True(Fluid.IsLava(lava.GetCellFluid(20 - d, 9)));
            Assert.Equal(Fluid.Strength(water.GetCellFluid(20 + d, 9)), Fluid.Strength(lava.GetCellFluid(20 + d, 9)));
            Assert.Equal(Fluid.Strength(water.GetCellFluid(20 - d, 9)), Fluid.Strength(lava.GetCellFluid(20 - d, 9)));
        }
        Assert.Equal(Fluid.None, lava.GetCellFluid(28, 9));
        Assert.Equal(Fluid.None, lava.GetCellFluid(12, 9));
        Assert.Equal(0, lava.Fluids.ActiveCount);
    }

    [Fact]
    public void Lava_MidAirFallsOneWide_AndSlopeSeeksCloserDropOff()
    {
        // Mid-air fall + landing spread
        var c = OpenRoom();
        c.SetCellFluid(20, 4, Fluid.LavaSourceCell);
        Tick(c, 500);
        for (int y = 5; y <= 9; y++)
        {
            byte f = c.GetCellFluid(20, y);
            Assert.True(Fluid.IsLava(f) && Fluid.IsFalling(f), $"expected falling lava at y={y}");
        }
        Assert.Equal(Fluid.None, c.GetCellFluid(21, 4));
        Assert.Equal(7, Fluid.Strength(c.GetCellFluid(21, 9)));
        Assert.True(Fluid.IsLava(c.GetCellFluid(21, 9)));

        // Slope-seeking toward drop-off at x=23
        var slope = OpenRoom();
        for (int x = 23; x < 40; x++) slope.EditorSetCell(x, 10, TileState.Empty, TileType.Stone);
        slope.SetCellFluid(20, 9, Fluid.LavaSourceCell);
        Tick(slope, 500);
        Assert.Equal(Fluid.None, slope.GetCellFluid(19, 9));
        Assert.True(Fluid.IsLava(slope.GetCellFluid(23, 10)) && Fluid.IsFalling(slope.GetCellFluid(23, 10)));
        Assert.Equal(0, slope.Fluids.ActiveCount);
    }

    [Fact]
    public void AsciiTerrain_PercentPlacesLavaSource_AndLavaWaterDoNotOverwriteEachOther()
    {
        var sb = new StringBuilder();
        for (int y = 0; y < 8; y++) sb.Append(new string('.', 20)).Append('\n');
        sb.Append("XX~.....%..........X\n");
        sb.Append(new string('X', 20)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());

        Assert.True(Fluid.IsWater(c.GetCellFluid(2, 8)) && Fluid.IsSource(c.GetCellFluid(2, 8)));
        Assert.True(Fluid.IsLava(c.GetCellFluid(8, 8)) && Fluid.IsSource(c.GetCellFluid(8, 8)));

        Tick(c, 400);
        // Both sources stay their original fluid kinds and never overwrite each other.
        Assert.True(Fluid.IsWater(c.GetCellFluid(2, 8)));
        Assert.True(Fluid.IsLava(c.GetCellFluid(8, 8)));
        Assert.Equal(0, c.Fluids.ActiveCount);
    }

    // ── 5. Swimmable Lava & Rapid Burn Damage ───────────────────────────────────

    [Fact]
    public void PlayerInLava_SwimsAndTakesRapidBurnDamage_UntilEscapingOrDying()
    {
        // A: Idle swimmer in lava enters SwimmingState and burns rapidly to KO/respawn.
        var lavaPool = FluidPool('%', width: 12, depth: 6);
        var drySpawn = new Vector2(5 * T, 4 * T);
        var sim = new Simulation(lavaPool, drySpawn);
        // Drop the player into the center of the lava lake.
        sim.Player.Body.Position = new Vector2(20 * T + 5.5f, 9 * T);
        sim.Player.Body.Velocity = Vector2.Zero;

        sim.Step(default(PlayerInput));
        Assert.Equal(nameof(SwimmingState), sim.Player.CurrentStateName);
        var sample = FluidForces.Sample(sim.Player.Body, sim.Chunks);
        Assert.True(sample.InWater && sample.InLava && sample.LavaSubmersion > 0.5f);
        Assert.False(sim.Player.Combat.HitstunActive);

        float afterFirstTick = sim.Player.MaxHealth - PlayerCharacter.LavaDamagePerTick;
        Assert.Equal(afterFirstTick, sim.Player.Health, precision: 4);

        // Next LavaDamageIntervalFrames - 1 frames do not tick again; the interval frame does.
        for (int i = 0; i < PlayerCharacter.LavaDamageIntervalFrames - 1; i++)
            sim.Step(default(PlayerInput));
        Assert.Equal(afterFirstTick, sim.Player.Health, precision: 4);

        sim.Step(default(PlayerInput));
        Assert.Equal(sim.Player.MaxHealth - 2f * PlayerCharacter.LavaDamagePerTick, sim.Player.Health, precision: 4);

        // Staying in lava rapidly kills the player (within ~2.5 s).
        for (int i = 0; i < 160 && sim.PlayerDeaths == 0; i++)
            sim.Step(default(PlayerInput));
        Assert.True(sim.PlayerDeaths >= 1, "staying in lava must rapidly kill the player");

        // B: Player can swim & hop out of lava onto the dry bank, stopping burn damage.
        var escapeSim = new Simulation(FluidPool('%', width: 12, depth: 6), drySpawn);
        escapeSim.Player.Body.Position = new Vector2(25.3f * T, 6.4f * T);
        escapeSim.Player.Body.Velocity = Vector2.Zero;

        bool escaped = false;
        for (int i = 0; i < 90; i++)
        {
            var inp = i == 0
                ? new PlayerInput { Right = true }
                : new PlayerInput { Right = true, Space = i < 20 };
            escapeSim.Step(inp);
            if (escapeSim.Player.Body.Position.X >= 26 * T && escapeSim.Player.CurrentStateName == nameof(StandingState))
            {
                escaped = true;
                break;
            }
        }
        Assert.True(escaped, $"player should be able to swim and hop out of lava; state={escapeSim.Player.CurrentStateName}, x={escapeSim.Player.Body.Position.X / T:F2}T");
        Assert.Equal(0, escapeSim.PlayerDeaths);
        float hpOnShore = escapeSim.Player.Health;
        Assert.True(hpOnShore < escapeSim.Player.MaxHealth, "should have taken burn damage while in lava");
        for (int i = 0; i < 30; i++) escapeSim.Step(default(PlayerInput));
        Assert.True(escapeSim.Player.Health >= hpOnShore, "burn damage must stop after exiting lava");
    }

    [Fact]
    public void EntityInLava_BurnsRapidly_WhileRootedEntityIsImmune()
    {
        var lavaPool = FluidPool('%', width: 12, depth: 6);
        var sim = new Simulation(lavaPool, new Vector2(5 * T, 4 * T));

        var victim = new Entity(new PhysicsBody(Polygon.CreateRegular(4f, 6), new Vector2(20 * T, 9 * T)), health: 1.2f);
        var rooted = new Entity(new PhysicsBody(Polygon.CreateRegular(4f, 6), new Vector2(22 * T, 9 * T)), health: 5.0f)
        {
            Rooted = true,
        };
        sim.SpawnEntity(victim);
        sim.SpawnEntity(rooted);

        for (int i = 0; i < 60; i++) sim.Step(default(PlayerInput));

        Assert.True(victim.IsDead, "non-rooted physical entity in lava should burn to death");
        Assert.DoesNotContain(victim, sim.Entities);
        Assert.False(rooted.IsDead);
        Assert.Equal(5.0f, rooted.Health);
    }

    // ── 6. Full Simulation Snapshot / Restore Determinism ───────────────────────

    [Fact]
    public void SnapshotRestore_MidRegenMidDecayMidLavaFlowAndBurn_ReplaysBitForBit()
    {
        var c = OpenRoom(width: 40, floorRow: 12);
        // Carve a lava basin at x=22..30, y=9..11 and place a mid-air lava source at (26, 4)
        // so lava is actively propagating across the snapshot boundary.
        for (int y = 9; y <= 11; y++)
            for (int x = 22; x <= 30; x++)
                c.SetCellFluid(x, y, Fluid.LavaSourceCell);
        for (int y = 9; y <= 11; y++)
        {
            c.EditorSetCell(21, y, TileState.Solid, TileType.Stone);
            c.EditorSetCell(31, y, TileState.Solid, TileType.Stone);
        }
        c.SetCellFluid(26, 4, Fluid.LavaSourceCell);

        // Living-root block at (8, 12), rot block at (12, 12), and dual block at (14, 12).
        c.EditorSetCell(8, 12, TileState.Solid, TileType.Dirt);
        c.LivingRoots.Add(8, 12, TileType.Dirt, regenFrames: 30);
        c.RotOverlay.Add(12, 12);
        c.LivingRoots.Add(14, 12, TileType.Stone, regenFrames: 30);
        c.RotOverlay.Add(14, 12);

        var sim = new Simulation(c, new Vector2(25 * T + 5.5f, 10 * T));
        var burningEntity = new Entity(new PhysicsBody(Polygon.CreateRegular(4f, 6), new Vector2(28 * T, 10 * T)), health: 4f);
        sim.SpawnEntity(burningEntity);

        // Break living-root + dual blocks and place blocks atop rot blocks.
        Assert.True(sim.Chunks.BreakCell(8, 12));
        Assert.True(sim.Chunks.BreakCell(14, 12));
        Assert.NotNull(sim.Chunks.TryRequestTile(12, 11, TileType.Dirt, owner: P1));
        Assert.NotNull(sim.Chunks.TryRequestTile(12, 10, TileType.Dirt, owner: P1));

        // Step 15 frames into mid-regeneration, mid-decay, mid-lava-fall, mid-burn.
        PlayerInput At(int f) => new()
        {
            Right = f % 40 < 15,
            Up    = f % 30 < 10,
        };
        for (int f = 0; f < 15; f++) sim.Step(At(f));

        Assert.Equal(TileState.Empty, sim.Chunks.GetCellState(8, 12));
        Assert.True(sim.Chunks.LivingRoots.TryGet(8, 12, out var lrMid) && lrMid.BrokenFrame >= 0);
        Assert.True(sim.Chunks.RotOverlay.TryGetDecay(12, 11, out float rotMid, sim.Chunks.TerrainFrame));
        Assert.True(rotMid > 0f && rotMid < 1f);
        Assert.True(sim.Chunks.Fluids.LavaActiveCount > 0);
        Assert.True(sim.Player.Health < sim.Player.MaxHealth);

        var snap = sim.Snapshot();
        ulong snapSum = sim.Checksum();

        const int Horizon = 90;
        var expected = new ulong[Horizon];
        for (int i = 0; i < Horizon; i++)
        {
            sim.Step(At(15 + i));
            expected[i] = sim.Checksum();
        }

        // Verify expected outcomes actually happened during the horizon.
        Assert.Equal(TileState.Solid, sim.Chunks.GetCellState(8, 12));
        Assert.Equal(TileType.Dirt, sim.Chunks.GetCellType(8, 12));
        Assert.Equal(TileState.Solid, sim.Chunks.GetCellState(14, 12));
        Assert.Equal(TileState.Empty, sim.Chunks.GetCellState(12, 11));
        Assert.Equal(TileState.Empty, sim.Chunks.GetCellState(12, 10));

        // Restore and replay: every single frame's checksum must match bit-for-bit.
        sim.Restore(snap);
        Assert.Equal(snapSum, sim.Checksum());
        Assert.Equal(TileState.Empty, sim.Chunks.GetCellState(8, 12));
        Assert.True(sim.Chunks.RotOverlay.TryGetDecay(12, 11, out _, sim.Chunks.TerrainFrame));

        for (int i = 0; i < Horizon; i++)
        {
            sim.Step(At(15 + i));
            Assert.Equal(expected[i], sim.Checksum());
        }
    }

    [Fact]
    public void DenseChunkAttributes_LargeScale_ZeroIdleSnapshotCopy_AndExactJournalRewind()
    {
        // Populate 10,240 cells (40 chunks = 8×5 chunks) with simultaneous LivingRoot + Rot,
        // plus Charged flags and multi-layer Damage, and verify dense chunk storage,
        // zero-allocation idle snapshot captures, O(1) incremental TerrainHash parity,
        // and exact journal rewind across existing and lazily-created chunks.
        var c = new ChunkMap();
        for (int cx = 0; cx < 8; cx++)
            for (int cy = 0; cy < 5; cy++)
            {
                var ch = new Chunk { ChunkPos = new Point(cx, cy) };
                for (int tx = 0; tx < Chunk.Size; tx++)
                    for (int ty = 0; ty < Chunk.Size; ty++)
                    {
                        ch.Tiles[tx, ty].State = TileState.Solid;
                        ch.Tiles[tx, ty].Type  = ty < 4 ? TileType.Dirt : TileType.Stone;
                    }
                c[new Point(cx, cy)] = ch;
            }
        c.RecomputeTerrainHash();

        const int W = 8 * Chunk.Size;
        const int H = 5 * Chunk.Size;
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                c.LivingRoots.Add(x, y, y < 4 ? TileType.Dirt : TileType.Stone, regenFrames: (x + y) % 3 == 0 ? 24 : 0);
                c.RotOverlay.Add(x, y);
            }

        Assert.Equal(W * H, c.LivingRoots.Count);
        Assert.Equal(W * H, c.RotOverlay.Count);
        Assert.Equal(0, c.LivingRoots.BrokenCount);
        Assert.Equal(0, c.RotOverlay.DecayingCount);

        c.Charge.Set(10, 10);
        c.Charge.Set(90, 40);
        c.Damage.ApplyDamage(10, 10, TileZLayer.Mid, 0.5f, 2f);
        c.Damage.ApplyDamage(10, 10, TileZLayer.Background, 0.3f, 2f);
        c.Damage.ApplyDamage(90, 40, TileZLayer.Foreground, 0.25f, 1f);

        // Incremental TerrainHash must equal a fresh full recompute bit-for-bit.
        ulong incHash = c.TerrainHash;
        c.RecomputeTerrainHash();
        Assert.Equal(incHash, c.TerrainHash);

        // Capture while idle: sparse overlay snapshot payloads must be null (zero static copy!).
        var snap = c.CaptureTerrain();
        Assert.Null(snap.LivingRoots);
        Assert.Null(snap.RotOverlay);
        ulong snapChecksum = c.ChecksumTerrain();

        // Mutate across existing chunks AND a brand-new unloaded chunk (99, 99).
        c.LivingRoots.Remove(10, 10);
        c.RotOverlay.Remove(90, 40);
        c.Charge.Clear(10, 10);
        c.Charge.Set(200, 200);
        c.LivingRoots.Add(200, 200, TileType.Sand, regenFrames: 18);
        c.RotOverlay.Add(200, 200);
        c.Damage.Clear(10, 10, TileZLayer.Mid);
        c.Damage.ApplyDamage(200, 200, TileZLayer.Mid, 0.4f, 1f);
        Assert.NotEqual(snapChecksum, c.ChecksumTerrain());

        // Rewind: every count, flag, regen metadata, multi-layer damage, chunk load state,
        // and TerrainHash must match capture time bit-for-bit.
        c.RestoreTerrain(snap);
        Assert.Equal(W * H, c.LivingRoots.Count);
        Assert.Equal(W * H, c.RotOverlay.Count);
        Assert.Equal(2, c.Charge.Count);
        Assert.Equal(3, c.Damage.Count);
        Assert.True(c.LivingRoots.Has(10, 10));
        Assert.True(c.RotOverlay.Has(90, 40));
        Assert.True(c.Charge.IsCharged(10, 10));
        Assert.False(c.Charge.IsCharged(200, 200));
        Assert.False(c.IsChunkLoadedAt(200, 200));
        Assert.Equal(0.5f, c.Damage.Get(10, 10, TileZLayer.Mid));
        Assert.Equal(0.3f, c.Damage.Get(10, 10, TileZLayer.Background));
        Assert.Equal(0.25f, c.Damage.Get(90, 40, TileZLayer.Foreground));
        Assert.Equal(snapChecksum, c.ChecksumTerrain());

        ulong restoredHash = c.TerrainHash;
        c.RecomputeTerrainHash();
        Assert.Equal(restoredHash, c.TerrainHash);
    }

    [Fact]
    public void DenseTerrainCapture_PreservesFlagsRegenAndMultiLayerDamageAcrossScrubbing()
    {
        var c = new ChunkMap();
        var ch = new Chunk { ChunkPos = Point.Zero };
        ch.Tiles[4, 5].State = TileState.Solid;
        ch.Tiles[4, 5].Type  = TileType.Stone;
        c[Point.Zero] = ch;
        c.RecomputeTerrainHash();

        // State A: living root + rot + charge + damage across all 3 layers.
        c.LivingRoots.Add(4, 5, TileType.Stone, regenFrames: 22);
        c.RotOverlay.Add(4, 5);
        c.Charge.Set(4, 5);
        c.Damage.ApplyDamage(4, 5, TileZLayer.Mid, 0.7f, 2f);
        c.Damage.ApplyDamage(4, 5, TileZLayer.Background, 0.4f, 2f);
        c.Damage.ApplyDamage(4, 5, TileZLayer.Foreground, 0.2f, 2f);
        var capA = c.CaptureDense();
        ulong hashA = c.TerrainHash;

        // State B: everything cleared.
        c.LivingRoots.Remove(4, 5);
        c.RotOverlay.Remove(4, 5);
        c.Charge.Clear(4, 5);
        c.Damage.Clear(4, 5, TileZLayer.Mid);
        c.Damage.Clear(4, 5, TileZLayer.Background);
        c.Damage.Clear(4, 5, TileZLayer.Foreground);
        var capB = c.CaptureDense();
        ulong hashB = c.TerrainHash;
        Assert.NotEqual(hashA, hashB);

        // Scrub A -> B -> A and verify exact values, counts, and hashes every time.
        c.RestoreDense(capA);
        Assert.Equal(hashA, c.TerrainHash);
        Assert.True(c.LivingRoots.TryGet(4, 5, out var lr));
        Assert.Equal(TileType.Stone, lr.OriginalType);
        Assert.Equal(22, lr.RegenFrames);
        Assert.True(c.RotOverlay.Has(4, 5));
        Assert.True(c.Charge.IsCharged(4, 5));
        Assert.Equal(0.7f, c.Damage.Get(4, 5, TileZLayer.Mid));
        Assert.Equal(0.4f, c.Damage.Get(4, 5, TileZLayer.Background));
        Assert.Equal(0.2f, c.Damage.Get(4, 5, TileZLayer.Foreground));

        c.RestoreDense(capB);
        Assert.Equal(hashB, c.TerrainHash);
        Assert.Equal(0, c.LivingRoots.Count);
        Assert.Equal(0, c.RotOverlay.Count);
        Assert.Equal(0, c.Charge.Count);
        Assert.Equal(0, c.Damage.Count);

        c.RestoreDense(capA);
        Assert.Equal(hashA, c.TerrainHash);
        Assert.Equal(1, c.LivingRoots.Count);
        Assert.Equal(1, c.RotOverlay.Count);
        Assert.Equal(1, c.Charge.Count);
        Assert.Equal(3, c.Damage.Count);
    }
}
