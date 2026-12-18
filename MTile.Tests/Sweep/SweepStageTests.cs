using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Every registered stage, booted headlessly through the real stage constructor
// (SweepFuzzHarness.Build: level path made absolute, nothing else changed).
[Collection("SweepSim")]
public class SweepStageTests(ITestOutputHelper output) : IDisposable
{
    public void Dispose() => ZzzRosterEval.RestoreDefaultConfigs();

    private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static IEnumerable<string> AllStages()
    {
        var reg = (IDictionary)typeof(Stages).GetField("_registry", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        return reg.Keys.Cast<string>().OrderBy(s => s).ToList();
    }

    // Like SweepFuzzHarness.Build but with an explicit GameConfig (P2 on/off, offset).
    internal static Simulation Build(string name, GameConfig cfg)
    {
        var reg = Stages.Get(name);
        var stage = (Stage)Clone.Invoke(reg, null);
        if (stage.Terrain == null && stage.TerrainConfig != null && !Path.IsPathRooted(stage.TerrainConfig))
            stage.TerrainConfig = Path.Combine(SweepFuzzHarness.Root(), "Levels", stage.TerrainConfig);
        return new Simulation(cfg, stage);
    }

    private static bool Solid(Simulation s, Vector2 p) =>
        s.Chunks.IsSolidCell((int)MathF.Floor(p.X / Chunk.TileSize), (int)MathF.Floor(p.Y / Chunk.TileSize));

    private static bool HasEnemies(Simulation s) => s.Entities.Any(e => e is EnemyEntity);

    // Probe (passes): 20 s of two idle players on every stage. Prints a line per stage with
    // deaths, burial, fall-out and the final position; the asserting checks below pick out
    // what is a finding.
    [Fact]
    public void SweepStage_Probe_TwoIdlePlayersTwentySeconds()
    {
        ZzzRosterEval.LoadShippedConfigs();
        foreach (var name in AllStages())
        {
            try
            {
                var sim = Build(name, new GameConfig { SpawnSecondPlayer = true, SecondPlayerOffsetX = 96f });
                var ps = new List<PlayerCharacter> { sim.Player };
                ps.AddRange(sim.SecondaryPlayers.Select(x => x.Player));
                var start = ps.Select(p => p.Body.Position).ToArray();
                var deaths = new int[ps.Count]; var buriedRun = new int[ps.Count]; var buriedMax = new int[ps.Count];
                sim.OnPlayerKo += (i, _) => { if (i < deaths.Length) deaths[i]++; };
                bool enemies = HasEnemies(sim);
                for (int f = 0; f < 1200; f++)
                {
                    sim.Step(default, default);
                    for (int i = 0; i < ps.Count; i++)
                    {
                        buriedRun[i] = Solid(sim, ps[i].Body.Position) ? buriedRun[i] + 1 : 0;
                        buriedMax[i] = Math.Max(buriedMax[i], buriedRun[i]);
                    }
                }
                output.WriteLine($"{name,-22} enemies={enemies,-5} " + string.Join(" | ", ps.Select((p, i) =>
                    $"P{i + 1} {start[i].X:F0},{start[i].Y:F0} -> {p.Body.Position.X:F0},{p.Body.Position.Y:F0} v{p.Body.Velocity.Y:F0} KOs {deaths[i]} buried {buriedMax[i]} {p.CurrentStateName}")));
            }
            catch (Exception ex) { output.WriteLine($"{name,-22} EXCEPTION {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    // Simulation.cs:770-773: "Otherwise a dead secondary comes back at its own start", and
    // Stage.Versus: "the others at SecondSpawn". A secondary added by Stage.Populate (not by
    // the GameConfig P2) is never recorded as _secondSpawn, so it comes back at (0,0) - or at
    // the config P2's spot when that exists. Enumerates every stage where a secondary's
    // respawn lands more than 3 tiles from where it started (stage tickers that respawn their
    // own dummy run first in the next Step and may move it again; 20 frames are allowed).
    [Fact]
    public void SweepStage_EverySecondaryRespawnsAtItsOwnStart()
    {
        var bad = new List<string>();
        foreach (var name in AllStages())
            foreach (bool cfgP2 in new[] { false, true })
            {
                Simulation sim;
                try { sim = Build(name, new GameConfig { SpawnSecondPlayer = cfgP2, SecondPlayerOffsetX = 96f }); }
                catch (Exception ex) { output.WriteLine($"{name}: build failed {ex.Message}"); continue; }
                if (sim.Coop) continue;   // co-op partners respawn beside the checkpoint by design
                for (int f = 0; f < 5; f++) sim.Step(default, default);
                for (int i = 0; i < sim.SecondaryPlayers.Count; i++)
                {
                    var p = sim.SecondaryPlayers[i].Player;
                    var home = p.Body.Position;
                    var respawnAt = Vector2.Zero; bool seen = false;
                    void Hook(int idx, Vector2 at) { if (idx == i + 1 && !seen) { respawnAt = at; seen = true; } }
                    sim.OnPlayerRespawn += Hook;
                    p.Health = -1f;
                    sim.Step(default, default);
                    sim.OnPlayerRespawn -= Hook;
                    for (int f = 0; f < 20; f++) sim.Step(default, default);
                    float d = Vector2.Distance(p.Body.Position, home);
                    string line = $"{name} (config P2 {(cfgP2 ? "on" : "off")}) secondary {i}: started {home}, sim respawned it at {(seen ? respawnAt.ToString() : "-")}, 20 frames later at {p.Body.Position} ({d:F0} px from its start)";
                    output.WriteLine(line);
                    if (d > 3 * Chunk.TileSize) bad.Add(line);
                }
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // A respawn must not land the player under the stage's kill plane or inside rock.
    // FindSafeRespawn only searches UP from the spawn (Simulation.cs:126-156).
    [Fact]
    public void SweepStage_PrimaryRespawnIsAboveTheVoidAndClear()
    {
        var bad = new List<string>();
        foreach (var name in AllStages())
        {
            Simulation sim;
            try { sim = Build(name, new GameConfig { SpawnSecondPlayer = true, SecondPlayerOffsetX = 96f }); }
            catch { continue; }
            for (int f = 0; f < 5; f++) sim.Step(default, default);
            sim.Player.Health = -1f;
            sim.Step(default, default);
            var p = sim.Player.Body.Position;
            string why = p.Y > sim.VoidY ? "below the kill plane" : Solid(sim, p) ? "inside solid" : null;
            if (why != null) bad.Add($"{name}: P1 respawned at {p} {why} (VoidY {sim.VoidY})\n{SweepFuzzHarness.Dump(sim.Chunks, p)}");
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // A rematch builds a fresh Simulation in the same process (QUICK_MATCH_PLAN §1, Game1.
    // BeginMatch). Static state left by earlier matches must not leak into it: a sim booted
    // after other matches ran must equal one booted first, by deep diff, at boot and after
    // 300 identical frames.
    [Theory]
    [InlineData("island")]
    [InlineData("garden")]
    [InlineData("arena")]
    public void SweepStage_RematchAfterOtherMatches_IsIdenticalToAFreshBoot(string stage)
    {
        ZzzRosterEval.LoadShippedConfigs();
        var run = SweepFuzzHarness.Record(stage, 5, 300);
        var first = SweepFuzzHarness.Build(stage);
        // Other matches in between, with heavy use of the kit.
        foreach (var other in new[] { "garden", "plant_show", "bird_cliff", stage })
        {
            var o = SweepFuzzHarness.Record(other, 7, 600);
            _ = o;
        }
        var second = SweepFuzzHarness.Build(stage);
        var boot = SweepSimRollbackDeepTests.DeepDiff(first, second);
        foreach (var d in boot) output.WriteLine("boot: " + d);
        for (int f = 0; f < run.P1.Length; f++) { first.Step(run.P1[f], run.P2[f]); second.Step(run.P1[f], run.P2[f]); }
        first.Snapshot(); second.Snapshot();
        var after = SweepSimRollbackDeepTests.DeepDiff(first, second).Where(d => !d.Contains("(order)")).ToList();
        foreach (var d in after) output.WriteLine("after 300: " + d);
        Assert.True(boot.Count == 0 && after.Count == 0, $"boot diffs {boot.Count}, after-300 diffs {after.Count}");
    }

    // Probe (passes): every entity a stage spawns whose centre is inside a solid cell at boot
    // and still is 2 s later (no input). Players are covered above.
    [Fact]
    public void SweepStage_Probe_EntitiesSpawnedInsideTerrain()
    {
        foreach (var name in AllStages())
        {
            Simulation sim;
            try { sim = Build(name, new GameConfig { SpawnSecondPlayer = false }); } catch { continue; }
            var atBoot = sim.Entities.Where(e => Solid(sim, e.Body.Position)).Select(e => (e, e.Body.Position)).ToList();
            for (int f = 0; f < 120; f++) sim.Step(default, default);
            foreach (var (e, p0) in atBoot)
                output.WriteLine($"{name,-20} {e.Kind,-14} spawned at ({p0.X:F0},{p0.Y:F0}) in solid; 2 s later {(e.IsDead ? "dead" : $"at ({e.Body.Position.X:F0},{e.Body.Position.Y:F0}) {(Solid(sim, e.Body.Position) ? "STILL IN SOLID" : "free")}")}");
        }
    }

    // Lobby stage "training" (LobbyStages.cs:30). The dummy's home is (8, 75)
    // (Stage.cs:607), written when the plateau top at tile y 6 was world y 96 (the comment at
    // Stage.cs:604 still says so). With 11-px tiles (Chunk.cs:8) the top is 66, so home sits
    // 9 px inside the plateau. The ticker re-homes the dummy there with a raw Respawn (no
    // FindSafeRespawn) whenever it dies or drifts 150 px.
    [Fact]
    public void SweepStage_TrainingDummyHome_IsNotInsideThePlateau()
    {
        var sim = Build("training", new GameConfig { SpawnSecondPlayer = false });
        var dummy = sim.SecondaryPlayers[0].Player;
        int run = 0, worst = 0, worstEnd = -1;
        for (int f = 0; f < 600; f++)
        {
            sim.Step(default);
            run = Solid(sim, dummy.Body.Position) ? run + 1 : 0;
            if (run > worst) { worst = run; worstEnd = f; }
        }
        output.WriteLine($"dummy now at {dummy.Body.Position} {dummy.CurrentStateName}; longest run with its centre in solid: {worst} frames (ending frame {worstEnd})");
        output.WriteLine(SweepFuzzHarness.Dump(sim.Chunks, new Vector2(8f, 75f)));
        Assert.True(worst < SweepFuzzHarness.BurialFrames,
            $"the training dummy spends {worst} consecutive frames with its centre inside the plateau after boot");
    }

    // Endless stages (spires, wasteland): Simulation snaps the P1 spawn onto the generated
    // surface (Simulation.cs:544-547) but the config P2 spawn is that point + the config's
    // blind offset (Simulation.cs:557), with no snap, so on a slope P2 starts in the hill and
    // never gets out (Stage.SecondSpawn's own comment: "a blind offset a cave can put in rock").
    [Theory]
    [InlineData("spires")]
    [InlineData("wasteland")]
    [InlineData("adventure")]
    public void SweepStage_EndlessStage_ConfigP2StartsOutsideTheHill(string name)
    {
        var sim = Build(name, new GameConfig { SpawnSecondPlayer = true, SecondPlayerOffsetX = 96f });
        var p2 = sim.SecondaryPlayers[0].Player;
        var start = p2.Body.Position;
        int run = 0, worst = 0;
        for (int f = 0; f < 300; f++)
        {
            sim.Step(default, default);
            run = Solid(sim, p2.Body.Position) ? run + 1 : 0;
            worst = Math.Max(worst, run);
        }
        output.WriteLine($"{name}: P1 spawn {sim.RespawnPoint}, P2 start {start} -> {p2.Body.Position} {p2.CurrentStateName}, longest burial {worst}\n{SweepFuzzHarness.Dump(sim.Chunks, p2.Body.Position)}");
        Assert.True(worst < SweepFuzzHarness.BurialFrames, $"{name}: the config P2 started at {start} inside the hill and stayed buried {worst} frames");
    }

    // Tutorial surface duel (TutorialSurfaceStage.cs:59-63) works around the missing second
    // spawn with a ticker that re-homes P2 when its position == Vector2.Zero. The sim's
    // respawn runs FindSafeRespawn first, which lifts the (0,0) spot clear of terrain
    // (here to y -8.7), so the exact-equality check never matches and P2 stays near the
    // world origin, 1.3k px from the duel. Same failure as the pre-existing red
    // TutorialDuelTests.StageAddedSecondPlayerRespawnsAtItsSpawn (not in BACKLOG §5).
    [Fact]
    public void SweepStage_TutorialSurface_StageAddedP2RespawnsHome()
    {
        var sim = Build("tutorial_surface", new GameConfig { SpawnSecondPlayer = false });
        var p2 = sim.SecondaryPlayers[0].Player;
        sim.Step(default, default);
        var home = p2.Body.Position;
        p2.Health = -1f;
        sim.Step(default, default);
        var at = p2.Body.Position;
        for (int f = 0; f < 30; f++) sim.Step(default, default);
        output.WriteLine($"home {home}; respawned at {at}; 30 frames later {p2.Body.Position}");
        Assert.True(Vector2.Distance(p2.Body.Position, home) < 3 * Chunk.TileSize,
            $"stage-added P2 respawned at {at} (the ticker only re-homes it at exactly (0,0)) and is at {p2.Body.Position}, {Vector2.Distance(p2.Body.Position, home):F0} px from home");
    }

    // Same root cause as the tutorial_surface case: a secondary added by Populate has no
    // recorded spawn. On training with a config P2 (online, or offline with a bot), the dummy
    // is secondary 1; a combat KO respawns it inside Step at _secondSpawn, the CONFIG P2's
    // start (Simulation.cs:781), and the stage ticker only re-homes it once it is 150 px from
    // home (Stage.cs:634), which P2's start is not. The dummy then lives at P2's spawn.
    [Fact]
    public void SweepStage_Training_DummyKilledInCombatRespawnsAtItsHome()
    {
        var sim = Build("training", new GameConfig { SpawnSecondPlayer = true, SecondPlayerOffsetX = 96f });
        var dummy = sim.SecondaryPlayers[1].Player;
        for (int f = 0; f < 30; f++) sim.Step(default, default);
        var home = dummy.Body.Position;
        var p1 = sim.Player;
        p1.Body.Position = new Vector2(home.X - 22f, home.Y - 6f);
        p1.Body.Velocity = Vector2.Zero;
        for (int f = 0; f < 5; f++) sim.Step(new PlayerInput { MouseWorldPosition = home }, default);
        dummy.Health = 0.05f;
        int respawns = 0; Vector2 at = default;
        sim.OnPlayerRespawn += (i, pos) => { if (i == 2) { respawns++; at = pos; } };
        for (int f = 0; f < 40 && respawns == 0; f++)
            sim.Step(new PlayerInput { LeftClick = f % 12 == 0, MouseWorldPosition = dummy.Body.Position }, default);
        for (int f = 0; f < 60; f++) sim.Step(default, default);
        output.WriteLine($"dummy home {home}; sim respawns {respawns} (at {at}); 60 frames later at {dummy.Body.Position}; config P2 start {sim.SecondaryPlayers[0].Player.Body.Position}");
        Assert.True(respawns > 0, "setup: the dummy was never killed by the slash");
        Assert.True(Vector2.Distance(dummy.Body.Position, home) < 3 * Chunk.TileSize,
            $"the dummy died in combat and came back at {at} (the config P2's start), now {dummy.Body.Position}, {Vector2.Distance(dummy.Body.Position, home):F0} px from its home {home}");
    }
}
