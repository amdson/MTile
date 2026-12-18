using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// One test per TERRAIN_FINDINGS.md entry. A failing test asserts the behaviour the cited
// rule asks for; a "Probe" test passes and prints what happens (emergent items).
public class SweepTerrainReproTests
{
    private readonly ITestOutputHelper _out;
    public SweepTerrainReproTests(ITestOutputHelper o) { _out = o; }

    // ── TR-1: a build into a not-yet-streamed chunk blocks that chunk's generation ──
    // ChunkMap.EnsureChunk (World/ChunkMap.cs:775-791): "never touches a chunk that already
    // exists — so an authored chunk file, or one the players have already dug into, always
    // wins over generated tiles". But GetOrCreateChunk (ChunkMap.cs:445) materialises an
    // EMPTY chunk for any write into an unloaded one — and TryRequestTile happily builds
    // into an unloaded cell next to a loaded solid one (unloaded reads as Empty = open).
    // The chunk then exists, so the generator never fills it: the whole 16x16 of ground is
    // missing for the rest of the match, except the one built cell.
    [Fact]
    public void SweepTerrainRepro_BuildIntoUnstreamedChunk_LeavesAHoleInTheEndlessWorld()
    {
        var gen = new WorldGenerator(new WorldGenConfig());
        var m = new ChunkMap { Generator = gen };
        // Stream chunks x in [-1, 1] around the origin; chunk x = 2 stays unloaded.
        m.StreamAround(new Vector2(8, 8), 1, 6);
        Assert.False(m.IsChunkLoadedAt(32, 0));
        // Find the ground surface in the last loaded column (gtx 31).
        int surf = -1;
        for (int y = -96; y < 96; y++) if (m.IsSolidCell(31, y)) { surf = y; break; }
        Assert.True(surf > -96, "no ground in column 31");
        // Reference: what chunk (2, cy) generates on its own.
        var refChunk = new Chunk { ChunkPos = new Point(2, surf >> 4) };
        gen.Generate(refChunk);
        int refSolid = 0;
        for (int x = 0; x < 16; x++) for (int y = 0; y < 16; y++) if (refChunk.Tiles[x, y].IsSolid) refSolid++;

        // One block requested in the first unloaded column, against the loaded ground's face
        // (the unloaded cell beside the last loaded surface cell reads as open air).
        var node = m.TryRequestTile(32, surf, TileType.Dirt, owner: BlockOwnership.Player1);
        // Then the player walks over: the stream reaches chunk 2.
        m.StreamAround(new Vector2(33 * Chunk.TileSize, 8), 2, 6);
        m.TryGet(new Point(2, surf >> 4), out var live);
        int liveSolid = 0;
        for (int x = 0; x < 16; x++) for (int y = 0; y < 16; y++) if (live.Tiles[x, y].IsSolid) liveSolid++;
        var sb = new StringBuilder();
        for (int y = surf - 4; y < surf + 6; y++)
        {
            sb.Append($"{y,4} ");
            for (int x = 24; x < 44; x++) sb.Append(SweepTerrainHarness.Glyph(m, x, y));
            sb.AppendLine();
        }
        _out.WriteLine($"request at (32,{surf}) -> {(node == null ? "rejected" : node.Status.ToString())}; chunk (2,{surf >> 4}) solid cells: generated alone {refSolid}, after the build + stream {liveSolid}\n(columns 24..43; chunk 2 starts at column 32)\n{sb}");
        Assert.True(node != null, "the request was refused, so the scenario did not happen");
        Assert.True(liveSolid >= refSolid,
            $"chunk (2,{surf >> 4}) holds {liveSolid} solid cells after streaming in; generated on its own it has {refSolid}. " +
            "A build into the unloaded chunk created it empty and EnsureChunk then refused to generate it.\n" + sb);
    }

    // ── TR-2: StageSaver writes a lava source as '~' (water) ──────────────────────
    // StageSaver.cs:26-29: "TerrainLoader.LoadChunkFromFile reads the same map back";
    // the loader reads '%' as a lava source and '~' as water (TerrainLoader.cs:113-114),
    // but TileChar maps every source cell, lava included, to '~'.
    [Fact]
    public void SweepTerrainRepro_StageSaverSavesLavaAsWater()
    {
        var lava = new Tile { Fluid = Fluid.LavaSourceCell };
        var water = new Tile { Fluid = Fluid.SourceCell };
        char cl = StageSaver.TileChar(in lava), cw = StageSaver.TileChar(in water);
        _out.WriteLine($"lava source -> '{cl}', water source -> '{cw}' (loader: '%' = lava, '~' = water)");
        Assert.True(cl != cw, $"a saved lava source and a saved water source are both '{cl}': a reloaded stage turns lava into water");
    }

    // ── TR-3: tapping Shift mid-stroke tears the paint ball away ──────────────────
    // BlockPaintAction.CheckConditions (Character/Action/BuildActions.cs:124-127) is
    // "Deliberately not gated on Shift: tapping Shift midway through a stroke shouldn't tear
    // the ball away." But BlockPlaceAction's precondition is RMB+Shift with Passive 10, above
    // BlockPaint's Active 8, so the selection loop swaps the stroke out the frame Shift goes
    // down; releasing Shift re-enters a FRESH BlockPaint (new ball under the cursor).
    [Fact]
    public void SweepTerrainRepro_ShiftTapMidStroke_EndsThePaintStroke()
    {
        var rig = SweepTerrainRig.One(new Vector2(SweepTerrainRig.MidX, SweepTerrainRig.FloorRow * SweepTerrainRig.Ts - 14f));
        var p = rig.P0; var sim = rig.Sim;
        var aim = p.Body.Position + new Vector2(40f, 6f);   // open air beside the body, near the floor
        var trace = new List<string>();
        for (int f = 0; f < 30; f++)
        {
            bool shift = f >= 12 && f < 15;
            sim.Step(new PlayerInput { RightClick = true, Shift = shift, MouseWorldPosition = aim });
            trace.Add($"f{f}{(shift ? "+Shift" : "")}:{p.CurrentActionName}");
        }
        _out.WriteLine(string.Join(" ", trace));
        var during = trace.Skip(12).Take(3).ToList();
        Assert.True(during.All(s => s.EndsWith(nameof(BlockPaintAction))),
            "a Shift tap mid-stroke must not end the stroke (BuildActions.cs:124-127); got " + string.Join(" ", during));
    }

    // ── TR-4 (emergent): foam paint erases armed spikes for a sliver of their price ─
    // Any block requested onto a spike cell replaces it (ChunkMap.TryRequestTile:
    // "Spike tiles are open: a block requested onto one replaces it"), and TileMassField
    // treats a spike cell as free. Probe: prints meter costs from MaterialStrengths.
    [Fact]
    public void SweepTerrainProbe_FoamPaintErasesArmedSpikesCheaply()
    {
        var m = AsciiTerrain.FromAscii("........\n........\nXXXXXXXX\n", 0, 0);
        m.RecomputeTerrainHash();
        for (int x = 1; x <= 6; x++) Assert.True(m.TryRequestSpike(x, 1, team: 1));
        for (int i = 0; i < 120; i++) m.TickSprouts(1f / 60f);   // arm them
        int armed = Enumerable.Range(1, 6).Count(x => m.IsArmedSpike(x, 1));
        // An enemy (team 0 / owner 2) paints foam mass along the row: one unit per cell.
        for (int x = 1; x <= 6; x++) m.Mass.Deposit(m, x, 1, 1f, TileType.Foam, owner: BlockOwnership.Player2, team: 0);
        int after = Enumerable.Range(1, 6).Count(x => m.GetCellState(x, 1) == TileState.Spike);
        for (int i = 0; i < 60 * 6; i++) m.TickSprouts(1f / 60f);   // the foam grows, then decays
        int late = Enumerable.Range(1, 6).Count(x => m.GetCellState(x, 1) == TileState.Spike);
        float foam = MaterialStrengths.BuildCostFor(TileType.Foam), spike = MaterialStrengths.SpikeBuildCost;
        _out.WriteLine($"armed spikes {armed} -> {after} after 6 units of foam mass -> {late} after the foam decays (row empty: {Enumerable.Range(1, 6).All(x => m.GetCellState(x, 1) == TileState.Empty)})");
        _out.WriteLine($"cost (code-default MaterialStrengths): foam {foam} per cell to erase; spike {spike} per Shift-placed spike, {spike / BlockPaintAction.SpikeMassBoost} per painted spike");
        _out.WriteLine(m.Mass.Entries.Count + " mass buckets left");
    }

    // ── TR-5 (emergent): pooled build mass is laundered into whatever material tips it ─
    // TileMassField buckets store amount + wave only (TileMassField.cs:58-62, "type is not
    // stored on the bucket"); the deposit that crosses Threshold commits ITS material.
    // Mass paid for at foam's price therefore becomes stone when a stone stroke tops it up.
    [Fact]
    public void SweepTerrainProbe_PooledFoamMassTippedByStoneBecomesStone()
    {
        var m = AsciiTerrain.FromAscii("..........\n..........\nXXXXXXXXXX\n", 0, 0);
        m.RecomputeTerrainHash();
        float foamCost = MaterialStrengths.BuildCostFor(TileType.Foam), stoneCost = MaterialStrengths.BuildCostFor(TileType.Stone);
        float paid = 0f;
        for (int x = 1; x <= 8; x++) { m.Mass.Deposit(m, x, 1, 0.95f, TileType.Foam, owner: BlockOwnership.Player1); paid += 0.95f * foamCost; }
        for (int x = 1; x <= 8; x++) { m.Mass.Deposit(m, x, 1, 0.06f, TileType.Stone, owner: BlockOwnership.Player1); paid += 0.06f * stoneCost; }
        for (int i = 0; i < 120; i++) m.TickSprouts(1f / 60f);
        int stone = Enumerable.Range(1, 8).Count(x => m.IsSolidCell(x, 1) && m.GetCellType(x, 1) == TileType.Stone);
        _out.WriteLine($"{stone} stone blocks for {paid:F2} meter units; 8 stone painted directly cost {8 * stoneCost:F2} (code-default MaterialStrengths: foam {foamCost}, stone {stoneCost})");
        _out.WriteLine(SweepTerrainHarness.Ascii(m, 0, 0, 10, 3));
    }

    // ── TR-6 (emergent / P0-P1 asymmetry): a cell both players build on the same frame ──
    // Players update in index order (Simulation.Step), so the primary's request always
    // claims a contested cell. Probe: mirror-symmetric stance, both Shift+RMB the centre
    // cell on the same frame; prints who owns it, then repeats with the players swapped.
    [Fact]
    public void SweepTerrainProbe_ContestedCellGoesToPlayerZero()
    {
        foreach (bool swap in new[] { false, true })
        {
            var rig = SweepTerrainRig.Two(60f);
            int cx = SweepTerrainRig.Width / 2, cy = SweepTerrainRig.FloorRow - 1;
            var target = SweepTerrainRig.Cell(cx, cy) + new Vector2(-0.5f * SweepTerrainRig.Ts + 0.01f, 0f);   // left edge of the centre cell
            var t1 = SweepTerrainRig.Cell(cx, cy);
            var i0 = new PlayerInput { Shift = true, RightClick = true, MouseWorldPosition = swap ? t1 : target };
            var i1 = new PlayerInput { Shift = true, RightClick = true, MouseWorldPosition = swap ? target : t1 };
            rig.Step(i0, i1);
            rig.Chunks.Ownership.TryGet(cx, cy, rig.Chunks.TerrainFrame, out byte owner, out _);
            _out.WriteLine($"swap={swap}: cell {cx},{cy} state {rig.Chunks.GetCellState(cx, cy)} owner {owner} (1 = P0, 2 = P1); P0 meter {rig.P0.Abilities.Meters.BuildMove:F2}, P1 meter {rig.P1.Abilities.Meters.BuildMove:F2}");
        }
    }
}
