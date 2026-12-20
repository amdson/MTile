using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Behaviour + determinism gates for the Hand boss (Entities/Enemies/Types/HandBossEnemy.cs)
// on its real stage ("hand", Stages/HandBossStage.cs), driven through a whole Simulation:
// it spawns, takes damage and dies; an arc lays boss terrain along its path and stops at a
// wall of placed tiles; a blast lands where the player stood; the crushing waves fill from
// floor and ceiling, hurt a player caught in them and are gone after the foam lifetime;
// the pulse shoves a nearby bomb away; and a fight replays identically from a snapshot.
// Behaviour only — no test pins a tuning number.
public class HandBossTests(ITestOutputHelper output)
{
    private static readonly PlayerInput Idle = default;
    private const float Ts = Chunk.TileSize;

    private static Simulation Stage()
        => new(new GameConfig { SpawnSecondPlayer = false }, Stages.Get("hand"));

    private static Simulation Tough(Simulation sim)
    {
        sim.Player.MaxHealth = 1000f;
        sim.Player.Health    = 1000f;
        return sim;
    }

    private static HandBossEnemy Boss(Simulation sim)
    {
        foreach (var e in sim.Entities) if (e is HandBossEnemy b && !b.IsDead) return b;
        return null;
    }

    private static void Run(Simulation sim, float seconds, PlayerInput input = default)
    {
        int n = SimFrames.FromSeconds(seconds, Simulation.FixedDt);
        for (int i = 0; i < n; i++) sim.Step(input);
    }

    [Fact]
    public void HandBoss_SpawnsOnItsStage_TakesDamage_AndDies()
    {
        var sim = Stage();
        var boss = Boss(sim);
        Assert.NotNull(boss);
        float hp0 = boss.Health;
        Run(sim, 0.5f);
        Assert.False(boss.IsDead);

        int id = 9000;
        var hurt = new Hurtbox(boss.Body.Bounds, boss.Faction, boss.Id);
        boss.OnHit(new Hitbox(boss.Body.Bounds, id++, 0.5f, Vector2.Zero, Faction.Player1, sim.Player.Id, bodyDamage: 0.5f), in hurt);
        Assert.True(boss.Health < hp0, "A hit did not cost the boss HP.");

        for (int i = 0; i < 100 && !boss.Dying; i++)
        {
            boss.OnHit(new Hitbox(boss.Body.Bounds, id++, 1f, Vector2.Zero, Faction.Player1, sim.Player.Id, bodyDamage: 1f), in hurt);
            sim.Step(Idle);
        }
        Assert.True(boss.Dying, "Enough hits never started the death.");
        Run(sim, HandBossTuning.DeathSeconds + 0.2f);
        Assert.True(boss.IsDead, "The boss did not die after its death gesture.");
        Assert.DoesNotContain(boss, sim.Entities);
        output.WriteLine("boss died and was swept");
    }

    [Fact]
    public void Arc_LaysTilesAlongItsPath_AndStopsAtAWallOfPlacedTiles()
    {
        // No boss: one arc head straight from the left wall along row 30, a placed stone
        // wall across its path at column 30.
        var stage = Stages.Get("hand");
        const int row = 30, wallCol = 30;
        HandArcHead head = null;
        var sim = new Simulation(stage.Terrain(), new Vector2(48 * Ts, Stages.HandArenaFloor * Ts - 20f), g =>
        {
            for (int r = row - 6; r <= row + 6; r++) g.Chunks.EditorSetCell(wallCol, r, TileState.Solid, TileType.Stone);
            head = new HandArcHead(new Vector2((Stages.HandArenaLeft + 0.5f) * Ts, (row + 0.5f) * Ts),
                                   heading0: 0f, length: 600f, TileType.Stone, seed: 0, delay: 0f);
            g.SpawnEntity(head);
        });
        Run(sim, 3f);

        Assert.True(head.Stopped, "The arc head was not stopped by the wall.");
        Assert.True(head.Travelled < head.Length, "The head ran its full length.");
        var chunks = sim.Chunks;
        int laid = 0, beyond = 0, maxCol = int.MinValue;
        for (int c = Stages.HandArenaLeft; c <= Stages.HandArenaRight; c++)
            for (int r = Stages.HandArenaTop; r < Stages.HandArenaFloor; r++)
            {
                if (c == wallCol && r >= row - 6 && r <= row + 6) continue;
                if (chunks.GetCellState(c, r) != TileState.Solid) continue;
                if (r == Stages.HandArenaFloor - 6 && (c <= Stages.HandArenaLeft + 3 || c >= Stages.HandArenaRight - 3)) continue;   // ledges
                if (c > wallCol) beyond++; else { laid++; maxCol = System.Math.Max(maxCol, c); }
            }
        output.WriteLine($"laid {laid} cells up to column {maxCol}; {beyond} beyond the wall; travelled {head.Travelled:F0}");
        Assert.True(laid >= 2 * (wallCol - Stages.HandArenaLeft - 4), $"Too few cells laid along the path ({laid}).");
        Assert.True(maxCol >= wallCol - 2, $"The band stopped short of the wall (column {maxCol}).");
        Assert.Equal(0, beyond);
    }

    [Fact]
    public void Blast_LandsWhereThePlayerStood_AfterItsFuse()
    {
        var sim = Tough(Stage());
        var boss = Boss(sim);
        boss.Scratch.I0 = 1;    // Rotation[1] = Blast
        HandBlastMarker first = null;
        Vector2 playerAtSpawn = default;
        int frames = SimFrames.FromSeconds(4f, Simulation.FixedDt);
        for (int f = 0; f < frames && first == null; f++)
        {
            var p = sim.Player.Body.Position;
            sim.Step(Idle);
            foreach (var e in sim.Entities)
                if (e is HandBlastMarker m) { first = m; playerAtSpawn = p; break; }
        }
        Assert.NotNull(first);
        output.WriteLine($"marker at {first.Body.Position}, player was at {playerAtSpawn}");
        Assert.True(Vector2.Distance(first.Body.Position, playerAtSpawn) < 4f, "The marker was not centred on the player.");

        float before = sim.Player.Combat.DamageTaken;
        Run(sim, HandBlastMarker.DefaultFuse + 0.2f);
        Assert.True(first.Fired, "The marker never detonated.");
        Assert.True(sim.Player.Combat.DamageTaken > before, "A player standing still was not hurt by the blast.");
    }

    [Fact]
    public void CrushWaves_FillFromFloorAndCeiling_HurtACaughtPlayer_AndVanish()
    {
        var sim = Tough(Stage());
        var boss = Boss(sim);
        boss.Scratch.I0 = 5;    // Rotation[5] = Crush
        float before = sim.Player.Combat.DamageTaken;
        // Through the opening rest, the wind-up and the fill.
        Run(sim, HandBossTuning.OpeningSeconds + HandBossTuning.WaveWindup + HandBossTuning.WaveActive + 0.1f);
        Assert.Equal(HandBossEnemy.CrushIdx, boss.CurrentActionIndex);
        int gap = HandCrushAction.GapLeft(in boss.CurrentActionVars);

        var chunks = sim.Chunks;
        int mid = (Stages.HandArenaTop + Stages.HandArenaFloor - 1) / 2;
        int floorFoam = 0, ceilFoam = 0, gapFoam = 0;
        for (int c = Stages.HandArenaLeft; c <= Stages.HandArenaRight; c++)
            for (int r = Stages.HandArenaTop; r < Stages.HandArenaFloor; r++)
            {
                if (chunks.GetCellState(c, r) == TileState.Empty || chunks.GetCellType(c, r) != TileType.Foam) continue;
                if (c >= gap && c < gap + HandBossTuning.WaveGapWidth) gapFoam++;
                else if (r >= mid) floorFoam++; else ceilFoam++;
            }
        float dmg = sim.Player.Combat.DamageTaken - before;
        output.WriteLine($"foam: floor {floorFoam}, ceiling {ceilFoam}, gap {gapFoam} (gap cols {gap}..{gap + 3}); player damage {dmg:F2}");
        int width = Stages.HandArenaRight - Stages.HandArenaLeft + 1 - HandBossTuning.WaveGapWidth;
        Assert.True(floorFoam > width * 8, "The floor half did not fill.");
        Assert.True(ceilFoam  > width * 8, "The ceiling half did not fill.");
        Assert.Equal(0, gapFoam);
        Assert.True(dmg > 0f, "The waves did not hurt a player standing in them.");

        Run(sim, FoamDecay.DefaultLifetime + 1.0f);
        int left = 0;
        for (int c = Stages.HandArenaLeft; c <= Stages.HandArenaRight; c++)
            for (int r = Stages.HandArenaTop; r < Stages.HandArenaFloor; r++)
                if (chunks.GetCellState(c, r) != TileState.Empty && chunks.GetCellType(c, r) == TileType.Foam) left++;
        Assert.Equal(0, left);
    }

    [Fact]
    public void CrushWaves_SpareAPlayerWhoReachesTheSafeColumn()
    {
        var sim = Tough(Stage());
        var boss = Boss(sim);
        boss.Scratch.I0 = 5;
        Run(sim, HandBossTuning.OpeningSeconds + 0.1f);
        Assert.Equal(HandBossEnemy.CrushIdx, boss.CurrentActionIndex);
        int gap = HandCrushAction.GapLeft(in boss.CurrentActionVars);
        // Walk there during the wind-up (stand-in: put the player in the column's middle).
        sim.Player.Body.Position = new Vector2((gap + HandBossTuning.WaveGapWidth * 0.5f) * Ts, sim.Player.Body.Position.Y);
        sim.Player.Body.Velocity = Vector2.Zero;
        float before = sim.Player.Combat.DamageTaken;
        Run(sim, HandBossTuning.WaveWindup + HandBossTuning.WaveActive);
        float dmg = sim.Player.Combat.DamageTaken - before;
        output.WriteLine($"player in the safe column (cols {gap}..{gap + 3}) took {dmg:F2}");
        Assert.Equal(0f, dmg);
    }

    [Fact]
    public void Spike_EruptsDownFromTheCeilingThroughThePlayersColumn()
    {
        var sim = Tough(Stage());
        var boss = Boss(sim);
        boss.Scratch.I0 = 2;    // Rotation[2] = Spike
        float before = sim.Player.Combat.DamageTaken;
        int col = (int)System.MathF.Floor(sim.Player.Body.Position.X / Ts);
        Run(sim, HandBossTuning.OpeningSeconds + HandBossTuning.SpikeWindup + HandBossTuning.SpikeActive);
        int solid = 0;
        for (int r = Stages.HandArenaTop; r < Stages.HandArenaFloor; r++)
            if (sim.Chunks.GetCellState(col, r) != TileState.Empty) solid++;
        float dmg = sim.Player.Combat.DamageTaken - before;
        output.WriteLine($"spike cells in column {col}: {solid}; player damage {dmg:F2}");
        Assert.True(solid >= 10, "No spike came down the player's column.");
        Assert.True(dmg > 0f, "The spike did not hurt a player standing under it.");
    }

    [Fact]
    public void Pulse_ShovesANearbyBombAway()
    {
        // The same bomb dropped beside the hand's spot with and without the boss there;
        // the pulse must leave it clearly farther from the hand than gravity alone does.
        var at = Stages.HandBossSpawn;
        var start = at + new Vector2(30f, -40f);
        float Distance(bool withBoss)
        {
            var stage = Stages.Get("hand");
            TntExplosive tnt = null;
            var sim = new Simulation(stage.Terrain(), stage.PlayerSpawn, g =>
            {
                if (withBoss) g.SpawnEntity(new HandBossEnemy(at));
                tnt = new TntExplosive(start, Vector2.Zero, g.HitIds.Next(), 0f, fuseSeconds: 20f);
                g.SpawnEntity(tnt);
            });
            Run(sim, HandBossTuning.PulseWindup + HandBossTuning.PulseActive + 0.2f);
            if (withBoss) Assert.Equal(HandBossEnemy.PulseIdx, Boss(sim)?.CurrentActionIndex ?? -2);
            return Vector2.Distance(tnt.Body.Position, at);
        }
        float control = Distance(false), pushed = Distance(true);
        output.WriteLine($"bomb distance from the hand: {pushed:F1} with the pulse, {control:F1} without");
        Assert.True(pushed > control + 15f, $"The pulse did not push the bomb away ({pushed:F1} vs {control:F1}).");
    }

    [Fact]
    public void HandBoss_FightReplaysIdenticallyFromASnapshot()
    {
        const int K = 130, N = 900;   // snapshot during the first arc's wind-up
        PlayerInput At(int f) => new() { Right = f % 70 < 10, Left = f % 90 > 80, Space = f % 55 < 3 };

        var live = Tough(Stage());
        for (int f = 0; f < K; f++) live.Step(At(f));
        var snap = live.Snapshot();

        var a = new List<string>();
        for (int f = K; f < N; f++) { live.Step(At(f)); a.Add(Probe(live)); }
        live.Restore(snap);
        var b = new List<string>();
        for (int f = K; f < N; f++) { live.Step(At(f)); b.Add(Probe(live)); }

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) output.WriteLine($"diverged at frame {K + i}:\n{a[i]}\n{b[i]}");
            Assert.Equal(a[i], b[i]);
        }
        output.WriteLine($"identical across {a.Count} frames; last: {a[^1]}");
    }

    private static string Probe(Simulation sim)
    {
        var sb = new StringBuilder();
        sb.Append(sim.Checksum().ToString("X16"));
        var boss = Boss(sim);
        if (boss != null) sb.Append($" act {boss.CurrentActionIndex} t {boss.CurrentActionTime:F4} I0 {boss.Scratch.I0} I1 {boss.Scratch.I1}");
        foreach (var e in sim.Entities)
            if (e is HandArcHead h) sb.Append($" arc {h.Travelled:F3}");
            else if (e is HandBlastMarker m) sb.Append($" blast {m.FuseFraction:F3}");
        return sb.ToString();
    }
}
