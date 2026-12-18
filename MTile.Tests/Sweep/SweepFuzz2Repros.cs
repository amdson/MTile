using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepFuzzHarness;
using static MTile.Tests.Sweep.SweepFuzz2;

namespace MTile.Tests.Sweep;

// Stand-alone repros for Plans/sweep/FUZZ2_FINDINGS.md. Each asserts the CORRECT behaviour
// and is expected to fail until its bug is fixed; the finding ID is in the comment. Code-default
// configs unless a comment says otherwise.
public class SweepFuzz2Repros(ITestOutputHelper output)
{
    private static bool CentreInSolid(Simulation sim, PlayerCharacter p)
        => sim.Chunks.IsSolidCell((int)MathF.Floor(p.Body.Position.X / Chunk.TileSize), (int)MathF.Floor(p.Body.Position.Y / Chunk.TileSize));

    // F2-1. The training dummy's home (8, 75) is inside the plateau. PopulateTraining's comment
    // gives the plateau top as "tile y = 6 (world y = 96)" and the home as "body resting on the
    // floor": 16 px-tile numbers. With 11 px tiles the floor top is y 66, so (8, 75) is row 6,
    // solid rock, and the ticker's auto-reset (displaced > 150 px, or dead) puts it back there.
    // On the lobby's training stage with the shipped SpawnSecondPlayer the dummy is P3.
    [Fact]
    public void SweepFuzz2Repro_TrainingDummyHomeIsInsideThePlateau()
    {
        var sim = Build(new Spec("training"));
        var ps = Players(sim);
        var dummy = ps[^1];
        int buried = 0, longest = 0;
        for (int f = 0; f < 240; f++)
        {
            sim.Step(default, default);
            buried = CentreInSolid(sim, dummy) ? buried + 1 : 0;
            longest = Math.Max(longest, buried);
        }
        output.WriteLine($"dummy (P{ps.Count}) after 4 s idle: {dummy.Body.Position} {dummy.CurrentStateName}, longest burial {longest} frames\n{Dump(sim.Chunks, dummy.Body.Position)}");
        Assert.True(longest < BurialFrames, $"the training dummy spent {longest} consecutive frames with its centre inside the plateau rock; ends at {dummy.Body.Position} ({dummy.CurrentStateName})");
    }

    // F2-2 (an FZ-4 instance on a lobby stage). On "training" the void ticker respawns only the
    // primary player (below y 320) and the dummy; the config's second player (the offline bot
    // opponent in the lobby, SpawnSecondPlayer is on in configs/game_config.json) has no kill
    // plane and no ticker. Jumping it off the plateau edge is an endless fall with no respawn.
    [Fact]
    public void SweepFuzz2Repro_TrainingSecondPlayerFallsForever()
    {
        var sim = Build(new Spec("training", ShippedGame: true));
        var p2 = sim.SecondaryPlayers[0].Player;
        int respawns = 0;
        sim.OnPlayerRespawn += (i, _) => { if (i == 1) respawns++; };
        for (int f = 0; f < 300; f++) sim.Step(default, new PlayerInput { Right = true, Space = f % 30 < 12 });
        for (int f = 0; f < 600; f++) sim.Step(default, default);
        output.WriteLine($"P2 after 5 s right+jump + 10 s idle: {p2.Body.Position} vel {p2.Body.Velocity} {p2.CurrentStateName} hp {p2.Health}, respawns {respawns}");
        Assert.True(p2.Body.Position.Y < 400f || respawns > 0, $"training's P2 left the plateau and is falling forever at y {p2.Body.Position.Y:F0}, never respawned");
    }

    // F2-3. TileMassField.DepositAt re-enters itself on a cell whose frame is still live: a
    // cell's running total is held in the local `cur` (World/TileMassField.cs:122) while its
    // Spill (:153, :161) cascades back into the same key at depth+1, which reads the STORED
    // bucket (:96), not `cur`. The stored amount is therefore spent twice (once in the outer
    // frame's unit, once more by the inner frame), and the inner frame's write is then
    // clobbered by the outer frame's `_mass[key] = cur` (:166). The header promises a bucket
    // brigade that "hands a full unit onward and keeps the remainder" and calls Threshold "the
    // mass->tiles exchange rate" (:15-22, :43-45): mass can bleed (Decay, MaxSpillDepth) but
    // never appear. Here 4 units in open air leave 5.75 pooled.
    [Fact]
    public void SweepFuzz2Repro_MassDepositCreatesMass()
    {
        var sb = new StringBuilder();
        float worst = 0f; string worstAt = null;
        foreach (float amt in new[] { 4f, 5f, 7f, 10f })
            foreach (int gy in new[] { -3, -4, -6 })
            {
                var chunks = SimTerrain.FromAscii(string.Join("\n", SweepFuzz2MetamorphicTests.Flat), SweepFuzz2MetamorphicTests.OriginX, SweepFuzz2MetamorphicTests.OriginY);
                int committed = chunks.Mass.Deposit(chunks, -6, gy, amt, TileType.Dirt);
                float pooled = chunks.Mass.Entries.Sum(kv => kv.Value.Amount);
                float excess = committed * TileMassField.Threshold + pooled - amt;
                sb.AppendLine($"  deposit {amt} at (-6,{gy}) [{-gy} rows above the floor]: committed {committed}, pooled {pooled:F3} -> {(excess > 0 ? "+" : "")}{excess:F3}");
                if (excess > worst) { worst = excess; worstAt = $"{amt} units at (-6,{gy})"; }
            }
        output.WriteLine(sb.ToString());
        Assert.True(worst <= 1e-3f, $"a single TileMassField.Deposit ends with more mass (committed tiles + pooled) than was deposited: +{worst:F3} for {worstAt}\n{sb}");
    }

    // F2-4. Mirror symmetry of building: the same paint stroke, mirrored, on mirrored terrain,
    // builds a different shape. The spill order is fixed N/E/S/W (TileMassField.cs:177-180,
    // "Face order is fixed (N/E/S/W) so the cascade is deterministic", :39) and the cascade is
    // depth-first with threshold crossings, so East-first is not West-first; F2-3's re-entry
    // amplifies it. Movement is not involved: the player stands still on a flat floor (the
    // stroke is the only input). Code-default configs.
    [Fact]
    public void SweepFuzz2Repro_PaintStrokeIsNotMirrorSymmetric()
    {
        var rows = SweepFuzz2MetamorphicTests.Flat;
        int asym = 0; var lines = new StringBuilder();
        var strokes = new (Vector2 a0, Vector2 a1, int n, int type)[]
        {
            (new Vector2(14.37f, -40.79f), new Vector2(40.37f, -50.79f), 30, 3),   // foam, rising stroke
            (new Vector2(-20.63f, -20.79f), new Vector2(20.37f, -20.79f), 25, 1),  // dirt, level stroke
            (new Vector2(30.37f, -8.79f), new Vector2(60.37f, -8.79f), 20, 0),     // stone, along the floor
            (new Vector2(10.37f, -60.79f), new Vector2(10.37f, -30.79f), 35, 4),   // spike, falling
        };
        foreach (var (a0, a1, n, type) in strokes)
        {
            float sx = -50.3f;
            var A = Build(SweepFuzz2MetamorphicTests.TerrainSpec("A", rows, new Vector2(sx, -20), new Vector2(200, -20), +1));
            var B = Build(SweepFuzz2MetamorphicTests.TerrainSpec("B", rows, new Vector2(-sx, -20), new Vector2(-200, -20), -1));
            for (int f = 0; f < 20; f++) { A.Step(default, default); B.Step(default, default); }
            for (int f = 0; f < n + 60; f++)
            {
                var pos = A.Player.Body.Position + Vector2.Lerp(a0, a1, Math.Clamp(f / (float)n, 0, 1));
                var pi = new PlayerInput { RightClick = f < n && f >= 4, Num1 = f < 2 && type == 0, Num2 = f < 2 && type == 1, Num3 = f < 2 && type == 2, Num4 = f < 2 && type == 3, Num5 = f < 2 && type == 4, MouseWorldPosition = pos };
                A.Step(pi, default); B.Step(SweepFuzz2MetamorphicTests.MirrorInput(pi), default);
            }
            var diffs = new List<string>();
            for (int y = -20; y < 2; y++)
                for (int x = -32; x < 32; x++)
                {
                    var ca = A.Chunks.GetCellState(x, y); var cb = B.Chunks.GetCellState(-1 - x, y);
                    if (ca != cb) diffs.Add($"({x},{y}) {ca} vs mirror ({-1 - x},{y}) {cb}");
                }
            if (diffs.Count > 0) asym++;
            lines.AppendLine($"  stroke {a0}->{a1} n {n} block {type}: {diffs.Count} cells differ; {string.Join("; ", diffs.Take(5))}");
            if (diffs.Count > 0)
                lines.AppendLine("  A:\n" + Dump(A.Chunks, A.Player.Body.Position + a1, 8, 6) + "\n  B (mirrored back):\n" + Dump(B.Chunks, B.Player.Body.Position + new Vector2(-a1.X, a1.Y), 8, 6));
        }
        output.WriteLine(lines.ToString());
        Assert.True(asym == 0, $"{asym}/{strokes.Length} mirrored paint strokes built a non-mirrored shape\n{lines}");
    }

    // F2-5 (movement; document only, do not fix). Walking toward a pit edge is not mirror
    // symmetric: the same hold-Right on the Asym map and hold-Left on its mirror diverge on
    // the very first frame (velocity 22.9 vs 31.1 at x -132), with a bit-for-bit symmetric
    // body polygon too, so it is code asymmetry in the ledge-side locomotion/corrector, not
    // the hexagon's float noise. Suspected (unconfirmed) cause: scan-order tie-breaks in the
    // lattice planner, LatticePathPlanner.SnapSeed "Ties break on scan order". Away from the
    // ledge (x -200.3) the same walk is mirror-exact for 200 frames. Code-default configs.
    [Fact]
    public void SweepFuzz2Repro_WalkTowardALedgeIsNotMirrorSymmetric()
    {
        var M = SweepFuzz2MetamorphicTests.Asym;
        var lines = new StringBuilder(); int bad = 0;
        foreach (float sx in new[] { -132f, -137.5f, -150f, -200.3f })
        {
            var a = Build(SweepFuzz2MetamorphicTests.TerrainSpec("A", M, new Vector2(sx, -20), new Vector2(66, -20), +1));
            var b = Build(SweepFuzz2MetamorphicTests.TerrainSpec("B", SweepFuzz2MetamorphicTests.Mirror(M), new Vector2(-sx, -20), new Vector2(-66, -20), -1));
            int first = -1; string why = null;
            for (int f = 0; f < 200; f++)
            {
                var pi = new PlayerInput { Right = f < 60, MouseWorldPosition = a.Player.Body.Position + new Vector2(30, 0) };
                a.Step(pi, default); b.Step(SweepFuzz2MetamorphicTests.MirrorInput(pi), default);
                var pa = a.Player.Body; var pb = b.Player.Body;
                float d = Vector2.Distance(new Vector2(-pa.Position.X, pa.Position.Y), pb.Position);
                if (first < 0 && (d > 1e-3f || a.Player.CurrentStateName != b.Player.CurrentStateName))
                    { first = f; why = $"A {pa.Position} v {pa.Velocity} {a.Player.CurrentStateName} | mirror B {pb.Position} v {pb.Velocity} {b.Player.CurrentStateName}"; }
            }
            if (first >= 0) bad++;
            lines.AppendLine($"  start x {sx}: first divergence {(first < 0 ? "none" : "f" + first + " " + why)}; end A {a.Player.Body.Position} B {b.Player.Body.Position}");
        }
        output.WriteLine(lines.ToString());
        Assert.True(bad == 0, $"hold-Right and its mirror diverge from {bad} of 4 start positions near the pit edge\n{lines}");
    }

    // F2-6 = FZ-7 (pilot), shrunk by SweepFuzz2Shrink from 1529 frames of uniform-random input
    // to 9 input frames (shipped configs). bird_cliff's whole cliff carries the Living Root
    // overlay (Stages/BirdCliffStage.cs:96-110). P1 idles 1450 frames, then a wind-up + RMB
    // Burst digs a pocket under its feet (f1486-1500); P1 falls in and crouches at (71,45).
    // 36 frames after each break LivingRootOverlay.Tick restores the cell
    // (World/LivingRootOverlay.cs:140-143 -> ChunkMap.RestoreLivingRootCell :1397-1404), which
    // writes a committed Solid tile with no body-occupancy test, so the pocket closes over the
    // player: centre in solid from f1536, velocity 0, FallingState, forever.
    // Disagrees with the sprout path: a block that grows into a body "has no right to be
    // there, so it loses" (Physics/PhysicsWorld.cs:107-112, PlayerCharacter.cs:868), and
    // FindSafeRespawn exists because blocks get "regenerated over spawn" (Simulation.cs:123-125);
    // the crush escape spares committed tiles (PhysicsWorld.cs:110-112), so nothing frees the body.
    private const string Fz7Script = "1450*0@837.7225,471.70105;1*b0@852.5,434.3342;21*0@852.5,434.3342;1*1038@724.5,403.2598;1*298@793.5,437.3;1*98@793.5,437.3;1*2098@801.5,379.3;7*0@801.5,379.3;1*1088@766.5,384.3;1*2088@766.5,384.3;1*58@766.5,384.3;1*38@770.5,479.38516";

    [Fact]
    public void SweepFuzz2Repro_Fz7BirdCliffEntombedShrunk()
    {
        ZzzRosterEval.LoadShippedConfigs();
        try
        {
            var script = SweepFuzz2Shrink.Decode(Fz7Script);
            var (v, sim) = SweepFuzz2.Run(new Spec("bird_cliff"), script, script[0].Length + 200, stopKind: "buried-living-root");
            var hit = v.FirstOrDefault(x => x.Kind.StartsWith("buried"));
            output.WriteLine(SweepFuzz2Shrink.Describe(script));
            output.WriteLine(hit == null ? "no burial" : $"{hit.Kind} @ f{hit.Frame}: {hit.Detail}\n{Dump(sim.Chunks, sim.Player.Body.Position)}");
            Assert.True(hit == null, $"bird_cliff P1 entombed: {hit?.Detail}");
        }
        finally { ZzzRosterEval.RestoreDefaultConfigs(); }
    }

    // F2-9 (same root cause as FZ-1 and F2-1). PopulateGauntlet places enemies in pixels for
    // 16 px tiles: "eight authored chunks (world x 0..2048)" (Stage.cs:333) and
    // Levels/gauntlet.json's own note. With Chunk.TileSize 11 the eight chunks end at x 1408, so
    // the tunnel's floor Latcher (1700), the final chamber's Pouncer (1860), Latcher (1930) and
    // Bastion (1990) and the floating ball (1850) spawn beyond the authored terrain, over a void
    // gauntlet.json says cannot exist ("Beyond the authored columns they hit bedrock instead of
    // falling into a void with no floor and no respawn"), and fall forever with no input at all.
    // Code-default configs; gauntlet is a lobby stage ("Eight rooms of enemies").
    [Fact]
    public void SweepFuzz2Repro_GauntletEnemiesSpawnBeyondTheTerrain()
    {
        var sim = Build(new Spec("gauntlet"));
        var spawns = sim.Entities.Select(e => (e, at: e.Body.Position)).ToList();
        for (int f = 0; f < 240; f++) sim.Step(default, default);
        float authoredRight = 8 * Chunk.Size * Chunk.TileSize;
        var gone = spawns.Where(x => x.e.Body.Position.Y > 1000f)
            .Select(x => $"{x.e.GetType().Name} spawned at {x.at} -> {x.e.Body.Position} v {x.e.Body.Velocity}").ToList();
        output.WriteLine($"authored terrain spans x 0..{authoredRight}; {gone.Count} of {spawns.Count} spawned entities fell out:\n  " + string.Join("\n  ", gone));
        if (gone.Count > 0) output.WriteLine(Dump(sim.Chunks, new Vector2(1700f, 120f), 6, 6));
        Assert.True(gone.Count == 0, $"{gone.Count} gauntlet entities spawned beyond the authored terrain (x > {authoredRight}) and fell out of the world:\n  " + string.Join("\n  ", gone));
    }
}
