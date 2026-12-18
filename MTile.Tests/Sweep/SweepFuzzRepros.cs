using System;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepFuzzHarness;

namespace MTile.Tests.Sweep;

// Minimised, stand-alone repros of what the invariant fuzz found (Plans/sweep/FUZZ_FINDINGS.md).
// Each is EXPECTED TO FAIL until its bug is fixed; the finding ID is in the name's comment.
// They use code-default configs unless a comment says otherwise (the bugs do not depend on
// tuning — each was checked under both).
public class SweepFuzzRepros(ITestOutputHelper output)
{
    private static bool CentreInSolid(Simulation sim, PlayerCharacter p)
        => sim.Chunks.IsSolidCell((int)MathF.Floor(p.Body.Position.X / Chunk.TileSize),
                                  (int)MathF.Floor(p.Body.Position.Y / Chunk.TileSize));

    // FZ-1. The lobby stage "gauntlet" (and the dev stages hill / gym / stairs) put the
    // player's spawn inside the floor: PlayerSpawn (40,150) is row 13, and the gauntlet floor
    // is rows 12-15 (Levels/gauntlet.json). The initial spawn is never passed through
    // Simulation.FindSafeRespawn (only a respawn is). Two seconds of no input.
    [Theory]
    [InlineData("gauntlet")]
    [InlineData("hill")]
    [InlineData("gym")]
    [InlineData("stairs")]
    public void SweepFuzzRepro_StageSpawnInsideTerrain(string stage)
    {
        var sim = Build(stage);
        var spawn = sim.Player.Body.Position;
        int buried = 0;
        for (int f = 0; f < 120; f++)
        {
            sim.Step(default, default);
            buried = CentreInSolid(sim, sim.Player) ? buried + 1 : 0;
        }
        output.WriteLine($"{stage}: spawn {spawn} -> {sim.Player.Body.Position} {sim.Player.CurrentStateName}\n{Dump(sim.Chunks, sim.Player.Body.Position)}");
        Assert.True(buried == 0,
            $"{stage}: P1 spawned at {spawn} ends {buried} frames inside solid terrain at {sim.Player.Body.Position} ({sim.Player.CurrentStateName})");
    }

    // FZ-2. A player body that starts inside intact solid terrain is not pushed out: it
    // free-falls straight down through ~20 tiles of undamaged rock, then wedges and stays
    // there for good (FallingState, zero velocity). Solid tiles must stop bodies; the rock
    // here is never damaged (Damage stays empty), so this is not the dig/crush path.
    [Fact]
    public void SweepFuzzRepro_EmbeddedBodyFallsThroughIntactRock()
    {
        var sb = new StringBuilder();
        for (int y = 0; y < 48; y++) sb.AppendLine(new string(y < 10 ? '.' : 'X', 32));
        var chunks = SimTerrain.FromAscii(sb.ToString());
        // Centre of tile (16, 13): three rows into a slab whose top is row 10.
        var start = new Vector2(16.5f * Chunk.TileSize, 13.5f * Chunk.TileSize);
        var sim = new Simulation(chunks, start);
        float deepest = start.Y;
        for (int f = 0; f < 120; f++)
        {
            sim.Step(default);
            deepest = MathF.Max(deepest, sim.Player.Body.Position.Y);
        }
        int damaged = sim.Chunks.Damage.Damaged.Count;
        output.WriteLine($"start {start} end {sim.Player.Body.Position} vel {sim.Player.Body.Velocity} {sim.Player.CurrentStateName}, damaged cells {damaged}\n{Dump(sim.Chunks, sim.Player.Body.Position)}");
        Assert.True(deepest - start.Y < Chunk.TileSize,
            $"body started inside rock at y {start.Y} and sank {deepest - start.Y:F0}px through intact solid tiles (damaged cells: {damaged})");
    }

    // FZ-3. A spike hit lands AFTER Step's respawn check (Simulation.Step: respawn, then
    // physics, then SpikeContactSystem.Apply), so a player spiked to death ends the step
    // with HP <= 0. It stays dead across the frame boundary: tickers, NearestPlayer, the
    // checksum and the next frame's whole PlayerCharacter.Update (input, actions, hitboxes)
    // see a dead player, and the KO is only counted one frame later. Simulation.cs:242
    // promises "a ticker never sees the player dead". Fuzz origin: aspid seed 4 frame 4262.
    [Fact]
    public void SweepFuzzRepro_SpikeKillLeavesPlayerDeadAfterStep()
    {
        const int floorRow = 20;
        var sb = new StringBuilder();
        for (int y = 0; y < floorRow; y++) sb.AppendLine(new string('.', 40));
        sb.AppendLine(new string('X', 40)); sb.AppendLine(new string('X', 40));
        var stand = new Vector2(10.5f * Chunk.TileSize, floorRow * Chunk.TileSize - 20f);
        var sim = new Simulation(SimTerrain.FromAscii(sb.ToString()), stand);
        sim.AddSecondaryPlayer(stand + new Vector2(20 * Chunk.TileSize, 0));
        for (int f = 0; f < 30; f++) sim.Step(default, default);           // settle
        int c = (int)MathF.Floor(sim.Player.Body.Position.X / Chunk.TileSize);
        for (int gx = c - 2; gx <= c + 2; gx++) SpikeTiles.PlaceArmed(sim.Chunks, gx, floorRow - 1, Teams.Player2);
        sim.Player.Health = 0.1f;
        int deaths = sim.PlayerDeaths;
        sim.Step(default, default);
        float hpAfter = sim.Player.Health; int deathsAfter = sim.PlayerDeaths;
        output.WriteLine($"after the step: hp {hpAfter}, deaths {deaths} -> {deathsAfter}");
        sim.Step(default, default);
        output.WriteLine($"one step later: hp {sim.Player.Health}, deaths {sim.PlayerDeaths}");
        Assert.True(hpAfter > 0f || deathsAfter > deaths,
            $"P1 ended the step dead (hp {hpAfter}) and was not respawned in it (deaths {deaths} -> {deathsAfter}); it respawns one frame later");
    }

    // FZ-4. Bounded authored stages (here "fighters", flat.json Extents 3, no walls, no
    // VoidY) end in unloaded empty space. The spawn (-480, 30) is 48 px from the west edge of
    // the loaded floor; walking left for a second drops the player off the world, and with no
    // kill plane it falls forever: never dies, never respawns (a soft-lock). Levels/gauntlet.json
    // states the intent: "beyond the authored columns they hit bedrock instead of falling into a
    // void with no floor and no respawn".
    [Fact]
    public void SweepFuzzRepro_WalkOffTheEdgeOfFightersFallsForever()
    {
        var sim = Build("fighters");
        int p1Respawns = 0;
        sim.OnPlayerRespawn += (i, _) => { if (i == 0) p1Respawns++; };
        for (int f = 0; f < 90; f++) sim.Step(new PlayerInput { Left = true }, default);
        for (int f = 0; f < 600; f++) sim.Step(default, default);
        var p = sim.Player;
        output.WriteLine($"after 1.5 s left + 10 s idle: {p.Body.Position} vel {p.Body.Velocity} {p.CurrentStateName} hp {p.Health} P1 respawns {p1Respawns}");
        Assert.True(p.Body.Position.Y < 600f || p1Respawns > 0,
            $"P1 left the loaded world and is falling forever at y {p.Body.Position.Y:F0} (vel {p.Body.Velocity.Y:F0}), never respawned");
    }

    // FZ-5. The lobby stage "arena" spawns its two turrets inside rock: PopulateArena puts them
    // at (-160,-140) and (280,-140), "perched up on the ceiling corners of the arena", but with
    // 11 px tiles the arena.json ceiling (y <= -10) and walls (x <= -12, x >= 20) now cover
    // those points (they were authored for 16 px tiles: the comment's "walls at x ~ -192 and 320,
    // ceiling at y ~ -160"). The solver ejects them onto the OUTSIDE of the roof, out of the room.
    [Fact]
    public void SweepFuzzRepro_ArenaTurretsSpawnInsideTheCeiling()
    {
        var sim = Build("arena");
        var bad = new StringBuilder();
        foreach (var e in sim.Entities)
        {
            if (e.Kind != EntityKind.Turret) continue;
            var p0 = e.Body.Position;
            bool inRock = sim.Chunks.IsSolidCell((int)MathF.Floor(p0.X / Chunk.TileSize), (int)MathF.Floor(p0.Y / Chunk.TileSize));
            if (inRock) bad.Append($"turret spawned inside solid rock at {p0}\n");
        }
        for (int f = 0; f < 60; f++) sim.Step(default, default);
        foreach (var e in sim.Entities)
            if (e.Kind == EntityKind.Turret)
            {
                output.WriteLine($"turret after 1 s at {e.Body.Position}\n{Dump(sim.Chunks, e.Body.Position)}");
                // The room's ceiling underside is y = -9 * TileSize: a turret above it is outside the room.
                if (e.Body.Position.Y < -9 * Chunk.TileSize) bad.Append($"turret ended outside the room, on the roof, at {e.Body.Position}\n");
            }
        Assert.True(bad.Length == 0, bad.ToString());
    }

    // FZ-6. Commit 0d31a44 (2026-12-16) made 'O' parse as solid Ore in level chunk files
    // (TerrainLoader.TryParseMaterial). 18 older chunk files under Levels/ use 'O' as AIR — the
    // same convention as AsciiTerrain ('X' solid, anything else empty) and the test suite's
    // ascii fixtures — so their rooms now load filled with ore: prism (a lobby stage), warlord,
    // frogs, quillback, stormcaller, warden/spearman/pulser, start, plain, corridor, gym, stairs.
    // Checked per file: a row written as sixteen 'O's must load as sixteen empty cells.
    [Fact]
    public void SweepFuzzRepro_LegacyChunkFilesLoadAirAsOre()
    {
        string levels = System.IO.Path.Combine(Root(), "Levels");
        var bad = new System.Collections.Generic.List<string>();
        foreach (var json in System.IO.Directory.GetFiles(levels, "*.json"))
        {
            var cfg = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(json)).RootElement;
            if (!cfg.TryGetProperty("ChunkFiles", out var files) || cfg.TryGetProperty("WorldGen", out _)) continue;
            var chunks = new ChunkMap();
            TerrainLoader.Load(json, chunks);
            foreach (var kv in files.EnumerateObject())
            {
                var parts = kv.Name.Split(',');
                int cx = int.Parse(parts[0]), cy = int.Parse(parts[1]);
                var lines = System.IO.File.ReadAllLines(System.IO.Path.Combine(levels, kv.Value.GetString()));
                int solidAir = 0;
                for (int ty = 0; ty < Math.Min(16, lines.Length); ty++)
                {
                    if (lines[ty] != new string('O', 16)) continue;
                    for (int tx = 0; tx < 16; tx++)
                        if (chunks.GetCellState(cx * 16 + tx, cy * 16 + ty) != TileState.Empty) solidAir++;
                }
                if (solidAir > 0) bad.Add($"{System.IO.Path.GetFileName(json)} chunk {kv.Name} ({kv.Value.GetString()}): {solidAir} cells of all-'O' rows load solid ({chunks.GetCellType(cx * 16, cy * 16)})");
            }
        }
        output.WriteLine(string.Join("\n", bad));
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // FZ-7. Entombed by your own build mass. bird_cliff (a solo lobby stage), fuzz seed 2: P1
    // has painted dirt around a shallow pit in damaged ground and is crouching in it. At frame
    // 1529-1530 leftover mass in TileMassField commits cells over its head and into the cell
    // it occupies; the push-out drives the body DOWN into intact rock, and it then sinks
    // ~14 rows (y 476 -> 630) and stays inside solid terrain for the rest of the run. The
    // recorded inputs up to frame 1528 decide it (holding Down through 1526-1527 matters:
    // going neutral at 1526 avoids it); everything after is neutral input. Shipped configs.
    // Hand-built pits with deposited mass (8 geometries) did not reproduce it, so the repro is
    // the seed replay. Mechanism shared with FZ-2.
    [Fact]
    public void SweepFuzzRepro_BirdCliffSeed2_EntombedByOwnBuildMass()
    {
        ZzzRosterEval.LoadShippedConfigs();
        try
        {
            var run = Record("bird_cliff", 2, 1529, 0);
            var sim = Build("bird_cliff");
            int buried = 0, longest = 0, at = -1;
            for (int f = 0; f < 1750; f++)
            {
                var a = f < run.P1.Length ? run.P1[f]
                      : new PlayerInput { MouseWorldPosition = run.P1[^1].MouseWorldPosition, MouseGesturePosition = run.P1[^1].MouseGesturePosition };
                sim.Step(a, default);
                buried = CentreInSolid(sim, sim.Player) ? buried + 1 : 0;
                if (buried > longest) { longest = buried; at = f; }
            }
            output.WriteLine($"longest burial {longest} frames ending f{at}; end {sim.Player.Body.Position} {sim.Player.CurrentStateName}\n{Dump(sim.Chunks, sim.Player.Body.Position)}");
            Assert.True(longest < BurialFrames, $"P1 spent {longest} consecutive frames with its centre inside solid terrain (ending frame {at}), end {sim.Player.Body.Position}");
        }
        finally { ZzzRosterEval.RestoreDefaultConfigs(); }
    }

    // FZ-6, worst consequence. On the lobby stage "prism" the boss spawns at PrismSpawn inside
    // the ore that prism_ledge.txt's 'O' (meant as air) now loads as, and falls straight
    // through the level: out of the bottom of the loaded world within ~4 s, no input needed.
    [Fact]
    public void SweepFuzzRepro_PrismBossFallsOutOfTheWorld()
    {
        var sim = Build("prism");
        Entity prism = null;
        foreach (var e in sim.Entities) if (e.Kind == EntityKind.Prism) prism = e;
        Assert.NotNull(prism);
        var start = prism.Body.Position;
        int bottom = int.MinValue;
        foreach (var c in sim.Chunks) bottom = Math.Max(bottom, (c.ChunkPos.Y + 1) * Chunk.Size * Chunk.TileSize);
        for (int f = 0; f < 300; f++) sim.Step(default, default);
        output.WriteLine($"prism spawn {start} (cell solid: {sim.Chunks.IsSolidCell((int)MathF.Floor(start.X / Chunk.TileSize), (int)MathF.Floor(start.Y / Chunk.TileSize))}) -> {prism.Body.Position} vel {prism.Body.Velocity}; world bottom y {bottom}");
        Assert.True(prism.Body.Position.Y < bottom, $"the Prism boss fell out of the world: y {prism.Body.Position.Y:F0} > bottom of terrain {bottom}");
    }
}
