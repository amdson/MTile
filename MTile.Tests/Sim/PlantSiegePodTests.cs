using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sim.PlantTestArena;

namespace MTile.Tests.Sim;

// The siege pod entity (Entities/Plants/SiegePodPlant.cs, Plans/PLANT_SEEDS_PLAN.md §4.4):
// planted by a crouched channel aimed cell → cursor, one alive per player, grows with its aim
// telegraphed, fires ONCE by itself (SiegeBlast) and is gone; burial delays it, an early
// kill removes it with no shot. The shot is not team-filtered and kills plants.
// The firing unit itself is covered by PlantSiegeBlastTests; these pin the wrapper.
public class PlantSiegePodTests(ITestOutputHelper output)
{
    private const int Row = FloorRow - 1;
    private static readonly Vector2 Right = new(1f, 0f), Left = new(-1f, 0f);

    private static SiegePodPlant Pod(int cx, Vector2 drag, PlayerCharacter owner)
        => new(new PlantSite(cx, Row, PlantRoot.Below), owner.Id, owner.Faction, owner.Team, drag * 40f);

    private static (Simulation sim, SiegePodPlant pod) Planted(int cx, Vector2 drag, System.Action<Simulation> extra = null)
    {
        SiegePodPlant pod = null;
        var sim = Make(g =>
        {
            extra?.Invoke(g);
            pod = Pod(cx, drag, g.Player);
            g.SpawnEntity(pod);
        });
        return (sim, pod);
    }

    // The pod fires the moment it ripens, so its growing health is its whole life: it has
    // its own pool, not the shared seedling's, and a pair of pokes does not kill it.
    [Fact]
    public void GrowingPod_HasItsOwnHealth_AboveTheSharedSeedling()
    {
        var (sim, pod) = Planted(10, Right);
        Assert.Equal(PlantTuning.SiegePodSeedlingHealth, pod.Health);
        Assert.True(pod.Health > PlantTuning.SeedlingHealth);
        var spitter = Spitter(sim, 20, Row, sim.Player);
        Assert.Equal(PlantTuning.SeedlingHealth, spitter.Health);
    }

    private static bool HazardThisFrame(Simulation s) => s.Hitboxes.All.Any(h => h.Owner == Faction.Hazard);

    // Steps until the pod has fired; returns the number of frames stepped.
    private static int StepUntilFired(Simulation s, SiegePodPlant pod, bool two = false, int max = 4000)
    {
        for (int i = 1; i <= max; i++)
        {
            if (two) s.Step(default, default); else s.Step(default);
            if (pod.HasFired) return i;
        }
        return -1;
    }

    private static bool Solid(Simulation s, int x, int y) => s.Chunks.GetCellState(x, y) == TileState.Solid;

    private static ulong TerrainHash(ChunkMap m)
    {
        ulong h = 1469598103934665603UL;
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 64; x++)
            {
                h = (h ^ (ulong)m.GetCellState(x, y)) * 1099511628211UL;
                h = (h ^ (ulong)System.BitConverter.SingleToInt32Bits(m.Damage.Get(x, y))) * 1099511628211UL;
            }
        return h;
    }

    // ── Planting ──────────────────────────────────────────────────────────────

    // A crouched channel on the press cell; the aim is cell centre → cursor, followed while
    // channelling (the cursor sweeps elsewhere first) and locked at completion (moving the
    // cursor after it changes nothing).
    [Theory]
    [InlineData(40f, 0f, 1f, 0f)]       // cursor right of the cell: aimed right
    [InlineData(-30f, -30f, -0.7071f, -0.7071f)]
    [InlineData(1f, 0f, 0f, -1f)]       // cursor on the cell: straight away from the floor (up)
    public void PlantsOnChannelCompletion_AimedAtTheCursor(float dx, float dy, float ax, float ay)
    {
        var sim = Make();
        Run(sim, 0.5f);
        sim.Step(new PlayerInput { F = true });
        sim.Step(default);
        sim.Step(new PlayerInput { Num4 = true });
        Assert.Equal(SeedKind.SiegePod, sim.Player.SelectedSeed);
        Crouch(sim);
        // Top the charge pool up so the price is paid whatever the working pool holds (the
        // pod is the dearest seed: PlantTuning.SiegePodCost against BuildMeters.MoveMax).
        var m = sim.Player.Abilities.Meters;
        m.EruptMove = BuildMeters.EruptMax;
        float before = m.BuildMove + m.EruptMove;

        var cell = CellCenter(5, Row);
        var aimAt = cell + new Vector2(dx, dy);
        int n = PlantTuning.SeedChannelFrames;
        for (int i = 0; i < n; i++)
        {
            var cursor = i < n / 2 ? cell + new Vector2(-50f, 20f) : aimAt;   // sweeps, then settles
            if (i == 0) cursor = cell;                                          // pressed on the cell
            sim.Step(new PlayerInput { RightClick = true, Down = true, MouseWorldPosition = cursor });
            if (i < n - 1) Assert.Empty(Plants(sim));   // nothing until the channel completes
        }
        for (int i = 0; i < 10; i++)   // still held, cursor elsewhere: the aim stays locked
            sim.Step(new PlayerInput { RightClick = true, Down = true, MouseWorldPosition = cell + new Vector2(0f, -60f) });
        Assert.True(m.BuildMove + m.EruptMove < before, "the pod was paid for");

        var pod = Assert.IsType<SiegePodPlant>(Assert.Single(Plants(sim)));
        Assert.Equal(5, pod.CellX);
        Assert.Equal(Row, pod.CellY);
        Assert.Equal(ax, pod.Aim.X, 3);
        Assert.Equal(ay, pod.Aim.Y, 3);
    }

    [Fact]
    public void OneAlivePerPlayer_AndTheSlotFreesWhenItFires()
    {
        SiegePodPlant mine = null;
        var sim = Make(g => g.AddSecondaryPlayer(Spawn(50)));
        Run2(sim, 0.5f);
        var p1 = sim.Player;
        var p2 = sim.SecondaryPlayers[0].Player;
        PlantRequest At(PlayerCharacter p, int x, SeedKind k = SeedKind.SiegePod)
        {
            var r = Request(p, x, Row, k);
            r.OwnerPos = CellCenter(x, Row - 1);   // a body standing just above the site
            r.OwnerBounds = default;               // (the standing polygon at OwnerPos)
            return r;
        }

        Assert.True(SeedPlanting.TryPlant(At(p1, 2), null, sim.Chunks, sim));
        mine = Assert.IsType<SiegePodPlant>(Plants(sim).Single());
        // A second pod is refused, and the ghost's verdict says so.
        Assert.Equal(PlantVerdict.CapReached, PlantRules.Evaluate(At(p1, 16), sim.Chunks, sim.Entities, null, out _));
        Assert.False(SeedPlanting.TryPlant(At(p1, 16), null, sim.Chunks, sim));
        // Other plants still fit under the shared cap; the other player has their own pod.
        Assert.True(SeedPlanting.TryPlant(At(p1, 16, SeedKind.Spitter), null, sim.Chunks, sim));
        Assert.True(SeedPlanting.TryPlant(At(p2, 45), null, sim.Chunks, sim));
        Assert.Equal(3, Plants(sim).Count);

        Assert.True(StepUntilFired(sim, mine, two: true) > 0);
        // Fired: Spent at once, so the slot is free even during the render linger.
        Assert.Equal(PlantVerdict.Ok, PlantRules.Evaluate(At(p1, 24), sim.Chunks, sim.Entities, null, out _));
        Assert.True(SeedPlanting.TryPlant(At(p1, 24), null, sim.Chunks, sim));
    }

    // ── Firing ────────────────────────────────────────────────────────────────

    [Fact]
    public void FiresExactlyOnce_AfterGrowth_AndIsGoneAfterwards()
    {
        var (sim, pod) = Planted(10, Vector2.Zero);   // aimed up
        int fireFrame = -1, hazardFrames = 0;
        int frames = (int)((PlantTuning.SiegePodGrowSeconds + 5f) / Dt);
        for (int f = 1; f <= frames; f++)
        {
            sim.Step(default);
            if (HazardThisFrame(sim)) { hazardFrames++; if (fireFrame < 0) fireFrame = f; }
            if (f == (int)(PlantTuning.SiegePodGrowSeconds * 0.5f / Dt)) Assert.True(Solid(sim, 10, FloorRow));   // nothing fired mid-growth
        }
        output.WriteLine($"fired on frame {fireFrame} ({fireFrame * Dt:F3} s)");
        Assert.Equal(1, hazardFrames);
        Assert.True(fireFrame * Dt >= PlantTuning.SiegePodGrowSeconds * 0.5f, "it fired mid-growth");
        Assert.False(Solid(sim, 10, FloorRow));                            // the blast ate its root
        Assert.DoesNotContain(sim.Entities, e => e is SiegePodPlant);   // removed, no corpse
    }

    [Fact]
    public void FiredPod_IsUnhittable_AndDoesNotHoldItsCell()
    {
        var (sim, pod) = Planted(10, Right);
        Assert.True(StepUntilFired(sim, pod) > 0);
        Assert.True(pod.Spent);
        var hurt = new HurtboxWorld();
        pod.PublishHurtboxes(hurt);
        Assert.Empty(hurt.All);
        Assert.False(PlantRules.Occupied(sim.Entities, 10, Row));
    }

    [Fact]
    public void Burial_FreezesGrowth_AndDelaysTheShot()
    {
        var (sim, pod) = Planted(10, Vector2.Zero);
        float pre = PlantTuning.SiegePodGrowSeconds * 0.25f;
        float buried = PlantTuning.SiegePodGrowSeconds * 0.25f;
        Run(sim, pre);
        sim.Chunks.EditorSetCell(10, Row, TileState.Solid, TileType.Foam);
        Run(sim, buried);
        Assert.True(pod.Dormant);
        sim.Chunks.EditorSetCell(10, Row, TileState.Empty, TileType.Foam);
        Run(sim, PlantTuning.SiegePodGrowSeconds - pre - buried + 0.1f);   // past ripening by the clock, short by growth
        Assert.False(pod.HasFired, "buried time must not count toward ripening");
        Assert.True(Solid(sim, 10, FloorRow));
        Run(sim, buried + 0.2f);
        Assert.True(pod.HasFired);
    }

    [Theory]
    [InlineData(true)]    // root broken
    [InlineData(false)]   // health gone
    public void KilledEarly_NoShot_TerrainUntouched(bool breakRoot)
    {
        var (sim, pod) = Planted(10, Right);
        Run(sim, PlantTuning.SiegePodGrowSeconds * 0.5f);
        if (breakRoot) sim.Chunks.EditorSetCell(10, FloorRow, TileState.Empty, TileType.Dirt);
        else           pod.Health = 0f;
        ulong before = TerrainHash(sim.Chunks);
        int frames = (int)(15f / Dt), hazard = 0;
        for (int f = 0; f < frames; f++) { sim.Step(default); if (HazardThisFrame(sim)) hazard++; }
        Assert.Equal(0, hazard);
        Assert.False(pod.HasFired);
        Assert.DoesNotContain(sim.Entities, e => e is SiegePodPlant);
        Assert.Equal(before, TerrainHash(sim.Chunks));
        Assert.Equal(0f, sim.Player.Combat.DamageTaken);
    }

    // ── The shot from a real pod ──────────────────────────────────────────────

    [Fact]
    public void Lance_FromAPlantedPod_AVeryThickStoneWallIsCover()
    {
        // Pod at col 10 aimed +x: its lanes are rows 10 and 11. Stone in both from col 18
        // almost to the far side, far more than any lance can chew through.
        const int wall = 18, thick = 38;
        var (sim, pod) = Planted(10, Right, g =>
        {
            g.AddSecondaryPlayer(Spawn(60));
            for (int c = wall; c < wall + thick; c++)
                for (int r = Row - 1; r <= Row; r++)
                    g.Chunks.EditorSetCell(c, r, TileState.Solid, TileType.Stone);
        });
        Assert.True(StepUntilFired(sim, pod, two: true) > 0);
        var p2 = sim.SecondaryPlayers[0].Player;
        for (int r = Row - 1; r <= Row; r++)
            Assert.True(Solid(sim, wall + thick - 1, r), "the far side of the wall should stand");
        Assert.Equal(0f, p2.Combat.DamageTaken);
    }

    [Fact]
    public void HorizontalShot_FromAFloorPod_DoesNotEatTheGroundRow()
    {
        var (sim, pod) = Planted(10, Right);
        // The lanes are the pod's own row and the one above — never the floor.
        var preview = SiegeBlast.Preview(sim.Chunks, pod.Muzzle, pod.Aim);
        for (int j = 0; j < preview.LaneCount; j++)
            Assert.InRange((int)System.MathF.Floor(preview[j].Start.Y / Ts), Row - 1, Row);
        // The pin: from the cell CENTRE one lane would run along the ground row.
        var centre = SiegeBlast.Preview(sim.Chunks, CellCenter(10, Row), Right);
        Assert.Contains(Enumerable.Range(0, centre.LaneCount),
                        j => (int)System.MathF.Floor(centre[j].Start.Y / Ts) == FloorRow);

        Assert.True(StepUntilFired(sim, pod) > 0);
        // Past the blast disc the ground row is whole all the way down the lance.
        int pastBlast = 10 + (int)System.MathF.Ceiling(SiegeBlast.BlastRadius / Ts) + 1;
        for (int c = pastBlast; c < 64; c++) Assert.True(Solid(sim, c, FloorRow), $"ground ({c},{FloorRow}) was eaten");
    }

    [Fact]
    public void Owner_StandingOnTheLine_IsHit()
    {
        // The owner (P1, col 4) twelve tiles down the lance, well outside the blast.
        var (sim, pod) = Planted(16, Left);
        Assert.True(StepUntilFired(sim, pod) > 0);
        Assert.Equal(SiegeBlast.LanceBodyDamage, sim.Player.Combat.DamageTaken, 3);
    }

    [Theory]
    [InlineData(false, true)]    // owner's spitter, in the blast (pod aimed up, off the line)
    [InlineData(false, false)]   // owner's spitter, on the lance, past the blast
    [InlineData(true, true)]     // the other player's spitter, in the blast
    [InlineData(true, false)]    // the other player's spitter, on the lance
    public void APlant_InTheBlastOrOnTheLine_Dies(bool othersSpitter, bool inBlast)
    {
        SpitterPlant spitter = null;
        int sx = inBlast ? 23 : 8;
        var (sim, pod) = Planted(20, inBlast ? Vector2.Zero : Left, g =>
        {
            g.AddSecondaryPlayer(Spawn(62));
            var owner = othersSpitter ? g.SecondaryPlayers[0].Player : g.Player;
            spitter = new SpitterPlant(new PlantSite(sx, Row, PlantRoot.Below), owner.Id, owner.Faction, owner.Team);
            g.SpawnEntity(spitter);
            // A hardened root the blast cannot break, so it is the HIT that kills, not the root.
            // (Spawned before the pod, the spitter also updates before it each frame, so
            // the fire frame's root check has already passed when the shot lands.)
            g.Chunks.EditorSetCell(sx, FloorRow, TileState.Solid, TileType.Hardened);
        });
        // Keep both players out of every spitter's range (nothing shoots the pod down).
        sim.Player.Body.Position = Spawn(60);
        // (Since the 2026-11-19 retune — 6 s growth, doubled damage — the pod fires before a
        // spitter can mature and its hit out-damages any plant, so the hit alone is lethal
        // too; the hazard rule in PlantEntity.OnHit is still what guarantees it.)
        Assert.True(StepUntilFired(sim, pod, two: true) > 0);
        Assert.True(spitter.IsDead, $"spitter health {spitter.Health}");   // on the fire frame itself
        Assert.True(Solid(sim, sx, FloorRow), "its root still stands");
    }

    // ── Telegraph ─────────────────────────────────────────────────────────────

    [Fact]
    public void TelegraphReach_EqualsTheFiredReach()
    {
        const int wall = 22;
        var (sim, pod) = Planted(10, Right, g =>
        {
            for (int c = wall; c < wall + 6; c++)
                for (int r = Row - 1; r <= Row; r++)
                    g.Chunks.EditorSetCell(c, r, TileState.Solid, TileType.Stone);
        });
        Run(sim, PlantTuning.SiegePodGrowSeconds * 0.5f);
        var t = new TelegraphList();
        pod.Telegraph(t);
        Assert.True(t.Count > 0, "the aim is telegraphed while growing");

        // The frame before it fires: what the telegraph shows.
        while (!pod.IsMature) sim.Step(default);
        Assert.False(pod.HasFired);
        Assert.True(pod.Charging || pod.IsMature);
        var shown = SiegeBlast.Preview(sim.Chunks, pod.Muzzle, pod.Aim);
        t.Clear();
        pod.Telegraph(t);
        Assert.True(t.Count > 0);

        sim.Step(default);
        Assert.True(pod.HasFired);
        output.WriteLine($"telegraphed {shown.Reach}, fired {pod.ShotReach}");
        Assert.Equal(shown.Reach, pod.ShotReach, 3);
    }

    [Fact]
    public void ChargingTell_OnlyInTheLastStretch()
    {
        var (sim, pod) = Planted(10, Right);
        Run(sim, PlantTuning.SiegePodGrowSeconds - PlantTuning.SiegePodChargeSeconds - 0.2f);
        Assert.False(pod.Charging);
        Run(sim, 0.4f);
        Assert.True(pod.Charging);
    }

    // ── Rollback ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]   // mid-growth
    [InlineData(true)]    // one frame before it fires
    public void SnapshotRestore_ReplaysIdentically(bool frameBeforeFiring)
    {
        var (sim, pod) = Planted(10, Right, g => g.AddSecondaryPlayer(Spawn(30)));
        if (frameBeforeFiring) { while (!pod.IsMature) sim.Step(default, default); Assert.False(pod.HasFired); }
        else Run2(sim, PlantTuning.SiegePodGrowSeconds * 0.45f);

        var snap = sim.Snapshot();
        Run2(sim, frameBeforeFiring ? 3f : PlantTuning.SiegePodGrowSeconds);
        ulong a = sim.Checksum(), ta = TerrainHash(sim.Chunks);
        float hp = sim.SecondaryPlayers[0].Player.Health;
        Assert.DoesNotContain(sim.Entities, e => e is SiegePodPlant);

        sim.Restore(snap);
        var back = Assert.IsType<SiegePodPlant>(Plants(sim).Single());
        Assert.Equal(Right.X, back.Aim.X, 5);
        Assert.False(back.HasFired);
        Run2(sim, frameBeforeFiring ? 3f : PlantTuning.SiegePodGrowSeconds);
        Assert.Equal(a, sim.Checksum());
        Assert.Equal(ta, TerrainHash(sim.Chunks));
        Assert.Equal(hp, sim.SecondaryPlayers[0].Player.Health);
        Assert.True(hp < sim.SecondaryPlayers[0].Player.MaxHealth, "P2 on the line should have been hit");
    }

    [Fact]
    public void Rehydrates_FromItsEntityData()
    {
        var (sim, pod) = Planted(10, new Vector2(0.6f, -0.8f));
        Run(sim, 3f);
        var snap = sim.Snapshot();
        sim.Restore(snap);
        var back = Assert.IsType<SiegePodPlant>(Plants(sim).Single());
        Assert.Equal(pod.Aim, back.Aim);
        Assert.Equal(pod.Growth, back.Growth);
    }
}
