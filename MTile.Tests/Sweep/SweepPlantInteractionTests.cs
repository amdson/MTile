using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Plants against the rest of the world (ENTITY_FINDINGS.md): thorn growth vs plant cells,
// the hazard-kill rule vs TNT, the eater vs plant roots, caps and costs at their edges.
// SweepEntityArena: dirt row 40 over stone, P0 at col 24, P1 at col 72.
public class SweepPlantInteractionTests(ITestOutputHelper output)
{
    private const int Row = SweepEntityArena.FloorRow - 1;   // the open row on the floor

    private static SweepEntityArena Arena() => SweepEntityArena.Make(null);

    private static void Run(SweepEntityArena a, int frames)
    {
        for (int i = 0; i < frames; i++) a.Step(default, default);
    }

    private string Row39(SweepEntityArena a, int x0, int x1)
    {
        var s = new System.Text.StringBuilder();
        for (int x = x0; x <= x1; x++)
        {
            var st = a.Sim.Chunks.GetCellState(x, Row);
            bool plant = a.Sim.Entities.OfType<PlantEntity>().Any(p => !p.IsDead && p.CellX == x && p.CellY == Row);
            s.Append(plant ? (st == TileState.Spike ? '*' : 'p') : st == TileState.Spike ? '^' : st == TileState.Solid ? '#' : '.');
        }
        return s.ToString();
    }

    // A planted thorn patch grows spike tiles into open cells "beside one of its cells that
    // touches solid" (ThornPatches.PickGrowthCell). Planting refuses a cell that holds a
    // live plant (PlantRules.Occupied) or a spike (PlantRules.CellOpen) - but thorn growth
    // checks neither: it grows straight into a neighbouring plant's own cell. The plant then
    // stands inside a spike tile, a state no planting path can produce.
    [Fact]
    public void ThornGrowth_NeverEntersALivePlantsCell()
    {
        var a = Arena();
        int px = 50;
        // P1's spitter at (50, 39); P0's thorn patch seeded one cell to its right.
        var spit = new SpitterPlant(new PlantSite(px, Row, PlantRoot.Below), a.P1.Id, a.P1.Faction, a.P1.Team);
        a.Sim.SpawnEntity(spit);
        Assert.True(a.Sim.Chunks.TryPlantThornPatch(px + 1, Row, (byte)a.P0.Team));
        // The growth order (nearest first, then lower gtx) makes (50,39) the first pick.
        Run(a, ThornPatches.SpreadIntervalFrames + 5);
        output.WriteLine($"row 39 cols 46..56: {Row39(a, 46, 56)}   (p plant, * plant inside a spike, ^ spike)");
        output.WriteLine($"spitter alive={!spit.IsDead} hp={spit.Health:F3} dormant={spit.Dormant} cell state={a.Sim.Chunks.GetCellState(px, Row)}");
        Assert.NotEqual(TileState.Spike, a.Sim.Chunks.GetCellState(px, Row));
    }

    // Same rule from the other side: the owner's OWN thorns also grow into the owner's plant
    // cell (no team check either). Probe only: prints what happens.
    [Fact]
    public void Probe_OwnThornsIntoOwnPlant_AndEnemyThornsBesideAPlant()
    {
        var a = Arena();
        var own = new SnapperPlant(new PlantSite(30, Row, PlantRoot.Below), a.P0.Id, a.P0.Faction, a.P0.Team);
        var foe = new SpitterPlant(new PlantSite(60, Row, PlantRoot.Below), a.P1.Id, a.P1.Faction, a.P1.Team);
        a.Sim.SpawnEntity(own); a.Sim.SpawnEntity(foe);
        Assert.True(a.Sim.Chunks.TryPlantThornPatch(31, Row, (byte)a.P0.Team));
        Assert.True(a.Sim.Chunks.TryPlantThornPatch(62, Row, (byte)a.P0.Team));   // one gap from the foe's spitter
        for (int s = 0; s < 8; s++)
        {
            Run(a, 60);
            output.WriteLine($"t={s + 1}s own snapper hp={own.Health:F3} dead={own.IsDead} | foe spitter hp={foe.Health:F3} dead={foe.IsDead} | row: {Row39(a, 26, 68)}");
        }
    }

    // PlantEntity.OnHit: "The siege shot (Faction.Hazard, SiegeBlast - the only Hazard
    // source) kills plants it touches". TNT's blast is also Faction.Hazard
    // (TntExplosive.PublishBlastBox), so any TNT blast box that grazes a plant kills it
    // outright whatever its damage, including the 0.75x outer rim against a 2.2-HP snapper.
    [Fact]
    public void TntRim_DealsItsDamage_NotAnInstantKill_ToAMaturePlant()
    {
        var a = Arena();
        var snap = new SnapperPlant(new PlantSite(60, Row, PlantRoot.Below), a.P1.Id, a.P1.Faction, a.P1.Team);
        a.Sim.SpawnEntity(snap);
        // Mature it (growth adds the mature pool), P1 far away so it never bites.
        Run(a, (int)(PlantTuning.SnapperGrowSeconds * 60) + 5);
        Assert.True(snap.IsMature);
        float hp = snap.Health;
        // An uncharged TNT, resting on the floor such that the snapper is in the outer ring
        // and its root cell is outside the crater (so a root break cannot be the cause).
        float r = TntExplosive.BlastRadiusForCharge(0f);
        var tntPos = new Vector2(snap.Body.Position.X + r * 1.0f, SweepEntityArena.FloorTop - TntExplosive.HalfSize);
        var tnt = new TntExplosive(tntPos, Vector2.Zero, a.Sim.HitIds.Next(), 0f, fuseSeconds: 0.1f);
        a.Sim.SpawnEntity(tnt);
        float rim = TntExplosive.BodyDamageForCharge(0f) * TntExplosive.OuterRimDamageScale;
        for (int f = 0; f < 30 && !snap.IsDead; f++)
        {
            a.Step(default, default);
            output.WriteLine($"f{f} tnt det={tnt.Detonated} snapper hp={snap.Health:F3} dead={snap.IsDead} root={a.Sim.Chunks.GetCellState(60, Row + 1)}");
        }
        output.WriteLine($"snapper {hp:F2} HP, rim body damage {rim:F2}, core {TntExplosive.BodyDamageForCharge(0f):F2}; root cell {a.Sim.Chunks.GetCellState(60, Row + 1)}");
        Assert.Equal(TileState.Solid, a.Sim.Chunks.GetCellState(60, Row + 1));   // the root held
        Assert.True(snap.Health > 0f, "a single TNT rim box (damage < the snapper's health) killed a mature plant outright");
    }

    // The thorn caps are written per PLAYER (plan §4.3: "per player: at most M thorn cells";
    // "a player may have a limited number of patches (start 2)"), but ThornPatches counts per
    // TEAM. In co-op both players share a team (SpikeContactSystem.Opposes' comment), so
    // two co-op players share one 2-patch, 24-cell allowance. Probe: prints the counts.
    [Fact]
    public void Probe_ThornCaps_AreCountedPerTeam()
    {
        output.WriteLine($"Teams P0={Teams.ForPlayerIndex(0)} P1={Teams.ForPlayerIndex(1)}; caps: {ThornPatches.MaxPatchesPerTeam} patches, {ThornPatches.MaxCellsPerTeam} cells per TEAM");
    }

    // Planting a thorn patch spends the meter and THEN plants (SeedPlanting.TryPlant: "Evaluate
    // already asked CanPlantThornPatch this frame, so the plant cannot fail after the spend").
    // Pin that claim: over every open floor cell the evaluator accepts, the plant succeeds.
    [Fact]
    public void ThornSpend_IsNeverLost_WhenEvaluateAccepts()
    {
        var a = Arena();
        Run(a, 20);
        var p = a.P0;
        int lost = 0;
        for (int cx = 3; cx < SweepEntityArena.W - 3; cx++)
        {
            var req = SeedPlanting.CrouchRequest(SeedKind.Thorns, p.Id, p.Faction, p.Team, p.Body, a.Sim.Chunks, cx, Row, Vector2.Zero);
            if (PlantRules.Evaluate(in req, a.Sim.Chunks, a.Sim.Entities, null, out _) != PlantVerdict.Ok) continue;
            var meters = new BuildMeters();
            meters.BuildMove = PlantTuning.ThornsCost;
            float before = meters.BuildMove + meters.EruptMove;
            bool ok = SeedPlanting.TryPlant(in req, meters, a.Sim.Chunks, a.Sim);
            float spent = before - (meters.BuildMove + meters.EruptMove);
            if (!ok && spent > 0f) { lost++; output.WriteLine($"cell {cx}: paid {spent} for nothing"); }
        }
        Assert.Equal(0, lost);
    }

    // A planted siege pod that is Spent no longer "holds its cell" (PlantRules.Occupied skips
    // Spent), so during its linger a new plant can be planted in the same cell. Probe.
    [Fact]
    public void Probe_SpentPodCell_CanBeReplanted_DuringTheLinger()
    {
        var a = Arena();
        var pod = new SiegePodPlant(new PlantSite(60, Row, PlantRoot.Below), a.P1.Id, a.P1.Faction, a.P1.Team, new Vector2(0f, -40f));
        a.Sim.SpawnEntity(pod);
        int f = 0;
        while (!pod.HasFired && f++ < 600) a.Step(default, default);
        var req = new PlantRequest { Seed = SeedKind.Spitter, Owner = a.P1.Id, Faction = a.P1.Faction, Team = a.P1.Team, OwnerPos = PlantTestArenaPos(60), CellX = 60, CellY = Row };
        var v = PlantRules.Evaluate(in req, a.Sim.Chunks, a.Sim.Entities, null, out _);
        output.WriteLine($"pod fired at f{f}; spent={pod.Spent}; replant verdict in its cell during linger: {v}");
    }

    private static Vector2 PlantTestArenaPos(int cx) => SweepEntityArena.Ground((cx + 1.5f) * Chunk.TileSize);

    // Co-op (Stage.Coop): "the two players are allies. No player-faction hit lands on the
    // other player" (CoopModeTests header; Simulation.cs:81), and SpikeContactSystem.Opposes
    // states "Co-op players who shouldn't hurt each other share a team". They do not:
    // Teams.ForPlayerIndex gives P0 team 0 and P1 team 1 whatever the stage, and spike
    // contact delivers OnHit directly (not through CombatSystem's co-op gate) and is not
    // handed Coop (Simulation.Step calls _spikes.Apply without it, unlike _crystals.Apply).
    // So a co-op partner's thorn patch hurts you. Control: the same patch in versus.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CoopPartnersThorns_DoNotHurt(bool coop)
    {
        var stage = new Stage
        {
            Name = "sweep-coop", Terrain = () => SweepEntityArena.Terrain(),
            PlayerSpawn = SweepEntityArena.Ground(30 * Chunk.TileSize), Coop = coop, Populate = _ => { },
        };
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = false }, stage);
        var p0 = sim.Player;
        var p1 = sim.AddSecondaryPlayer(SweepEntityArena.Ground(60.5f * Chunk.TileSize)).Player;
        for (int f = 0; f < 40; f++) sim.Step(default, default);
        int cx = (int)MathF.Floor(p1.Body.Position.X / Chunk.TileSize);
        Assert.True(sim.Chunks.TryPlantThornPatch(cx, Row, (byte)p0.Team));
        foreach (var kv in sim.Chunks.Thorns.CellEntries.ToList()) sim.Chunks.SpikeSeeds.Clear(kv.Key.gtx, kv.Key.gty);
        float h = p1.Health;
        for (int f = 0; f < 120; f++) sim.Step(default, default);
        output.WriteLine($"coop={coop} sim.Coop={sim.Coop}: teams P0={p0.Team} P1={p1.Team}; P1 lost {h - p1.Health:F3} HP standing on P0's thorn");
        if (coop) Assert.Equal(h, p1.Health);
        else Assert.True(p1.Health < h);
    }
}
