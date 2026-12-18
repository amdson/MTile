using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Round two of the combat sweep: the pilot's unconfirmed leads (CC-6, CC-7, CC-8, CS-8,
// foam vs spikes) and what reproducing them turned up. Plans/sweep/COMBAT2_FINDINGS.md.
// Whole-sim tests run on CODE-DEFAULT tuning (no shipped configs) unless they say otherwise.
public class SweepCombat2LeadTests(ITestOutputHelper output)
{
    private const float Dt = Simulation.FixedDt;
    private static float Y => C2Rig.Y;

    // ── CC-6 ────────────────────────────────────────────────────────────────────────────
    // CombatState.OnHitRegistered: "`chains`: whether this hit counts toward the full-window
    // allowance of a string. An attack with a source entity does; a hazard tick (spikes,
    // crystals: no source) and a self-inflicted crush do not". The header: "the 2nd and 3rd
    // consecutive hits inside one hitstun run get their full window". A crush registered
    // inside the run still increments HitstunChain, so the string's 3rd hit is halved.
    [Fact]
    public void CrushInsideAHitstunRun_DoesNotSpendTheStringsFullWindowAllowance()
    {
        int Run(bool crushBetween)
        {
            var c = new CombatState();
            const int f = 1000;
            const float hs = 0.40f;   // a 24f authored window
            c.OnHitRegistered(f, 0f, Dt, hitstunSecondsOverride: hs);                     // hit 1
            if (crushBetween)                                                             // wall slam (PlayerCharacter crush path)
                c.OnHitRegistered(f + 2, 500f, Dt, hitstunSecondsOverride: 0.27f, muteControl: false, chains: false);
            c.OnHitRegistered(f + 20, 0f, Dt, hitstunSecondsOverride: hs);                // hit 2
            c.OnHitRegistered(f + 40, 0f, Dt, hitstunSecondsOverride: hs);                // hit 3
            output.WriteLine($"crush between: {crushBetween} -> chain {c.HitstunChain}, hitstun expires at +{c.HitstunExpireFrame - f}");
            return c.HitstunExpireFrame - f;
        }
        int clean = Run(false), withCrush = Run(true);
        Assert.Equal(clean, withCrush);
    }

    // Whole-sim reachability probe for CC-6: a stab into a wall. Prints the victim's
    // hitstun chain per frame; a crush registration shows as a chain step with no hitbox.
    [Fact]
    [Trait("SweepClass", "probe")]
    public void Probe_WallSlamInsideHitstun_ChainCounter()
    {
        // Wall from tile 3 to 6 (x 33..77).
        var rig = C2Rig.Make(-25f, 20f, () => SweepCombatSpecHarness.Arena(wallFromTile: 3, wallToTile: 6));
        var press = rig.P0.Body.Position + new Vector2(10f, 0f);
        var rel = rig.P0.Body.Position + new Vector2(70f, 0f);
        int crushes = 0, prevChain = 0;
        float prevDmg = 0f;
        for (int f = 0; f < 110; f++)
        {
            var a = f < 2 ? new PlayerInput { MouseWorldPosition = press }
                  : f < 3 ? new PlayerInput { LeftClick = true, MouseWorldPosition = press }
                  : f < 19 ? new PlayerInput { LeftClick = true, MouseWorldPosition = rel }
                  : new PlayerInput { MouseWorldPosition = rel };
            // A follows up with clicks once the stab is over.
            if (f >= 58 && (f - 58) % 8 == 0) { a.LeftClick = true; a.MouseWorldPosition = rig.P1.Body.Position; }
            rig.Step(a, C2Rig.Aim(rig.P0));
            var c = rig.P1.Combat;
            bool hitByBox = rig.BoxesOf(rig.P0).Count > 0;
            string note = "";
            if (c.DamageTaken > prevDmg + 1e-5f && !hitByBox) { crushes++; note = " <- damage with no hitbox out (crush)"; }
            if (c.HitstunChain != prevChain) note += $" chain {prevChain}->{c.HitstunChain}";
            output.WriteLine($"{f,3} A {rig.P0.CurrentActionName,-16} B {C2Rig.Flags(rig.P1)}{note}");
            prevDmg = c.DamageTaken; prevChain = c.HitstunChain;
        }
        output.WriteLine($"crush registrations seen: {crushes}");
    }

    // ── CC-7 ────────────────────────────────────────────────────────────────────────────
    // CombatSystem._hitstopByHitId: the attacker "reads PeekHitstop at the END of its next
    // Update (after recoil is applied, so the freeze can't eat the pogo)". The recoil inbox
    // (PeekRecoil) is read in ApplyActionForces on the frame AFTER the connect, and that hook
    // is skipped while the attacker is hitstop-frozen; the inbox is cleared by that frame's
    // Apply. So an attacker that is frozen on the frame after its connect loses the recoil.
    // Melee-vs-melee trades clank instead (the boxes overlap), so the same-frame freeze here
    // comes from an enemy spike tick that S3's armor tanks (ArmorHitstopSeconds, 2f) on the
    // very frame S3 connects. Searched over the string's start frame.
    [Fact]
    public void ArmoredConnectFrame_AttackerStillGetsItsConnectRecoil()
    {
        (float gap, int k)? found = null;
        for (float gap = 34f; gap <= 46f && found == null; gap += 4f)
            for (int k = 0; k <= 40 && found == null; k++)
                if (PlayArmoredConnect(gap, k, null).connected) found = (gap, k);
        Assert.True(found.HasValue, "no S3 connect on a spike-armor frame found in the search grid");
        var log = new List<string>();
        var r = PlayArmoredConnect(found.Value.gap, found.Value.k, log);
        foreach (var l in log) output.WriteLine(l);
        output.WriteLine($"gap {found.Value.gap}, string starts at {found.Value.k}: recoil credited to A's S3 on the connect frame {r.recoil}; " +
                         $"A's parked velocity on the connect frame {r.before}, on the last frozen frame {r.thaw}");
        var ctl = PlayArmoredConnect(found.Value.gap, found.Value.k, null, spikes: false);
        output.WriteLine($"control (no spikes, same string): connected {ctl.connected}, recoil {ctl.recoil}, parked {ctl.before} -> held while frozen {ctl.thaw}");
        Assert.True(r.recoil.LengthSquared() > 1f, "the connect credited no recoil (harness)");
        Assert.True(Vector2.Distance(r.thaw, r.before + r.recoil) < 1f,
            $"A's velocity never received the {r.recoil} recoil its S3 earned: parked {r.before} -> {r.thaw}");
    }

    // A stands on B's armed spikes (ticked every SpikeContactSystem.CooldownSeconds) and
    // runs S1-S2-S3 into B, starting at frame k.
    private (bool connected, Vector2 recoil, Vector2 before, Vector2 thaw) PlayArmoredConnect(float gap, int k, List<string> log, bool spikes = true)
    {
        var rig = C2Rig.Make(-gap * 0.5f, gap * 0.5f, settle: 20);
        int ga = (int)MathF.Floor(rig.P0.Body.Position.X / Chunk.TileSize);
        if (spikes) for (int gx = ga - 1; gx <= ga + 1; gx++) rig.Sim.Chunks.TryRequestSpike(gx, 11, rig.P1.Team);
        rig.Idle(CrystalLifecycle.SpikePlacement.FramesToGrown + 1);
        var cs = rig.P0.CombatSystem;
        Vector2 recoil = default, before = default, thaw = default;
        bool connected = false;
        for (int f = 0; f < k + 70; f++)
        {
            rig.P0.Health = rig.P0.MaxHealth;   // keep A alive on the spikes (harness)
            var a = new PlayerInput { LeftClick = f == k || f == k + 10 || f == k + 20, MouseWorldPosition = rig.P0.Body.Position + new Vector2(60f, 0f) };
            rig.Step(a, C2Rig.Aim(rig.P0));
            int hid = rig.P0.CurrentActionVars.HitId;
            var c = rig.P0.Combat;
            log?.Add($"{f,3} A {C2Rig.Flags(rig.P0)} held={c.HeldVelocity} armorF={c.LastArmorHitFrame - rig.P0.Frame} | B {C2Rig.Flags(rig.P1)}");
            if (!connected && rig.P0.CurrentActionName == nameof(GroundSlash3) && cs.PeekHits(hid) > 0)
            {
                if (spikes && c.LastArmorHitFrame != rig.P0.Frame) return (false, default, default, default);
                connected = true;
                recoil = cs.PeekRecoil(hid);
                before = c.HoldingBody ? c.HeldVelocity : rig.P0.Body.Velocity;
            }
            else if (connected && c.HitstopActive && c.HoldingBody) thaw = c.HeldVelocity;
            else if (connected && !c.HitstopActive) break;
        }
        return (connected, recoil, before, thaw);
    }

    // ── CC-8 ────────────────────────────────────────────────────────────────────────────
    // PlayerCharacter.Respawn: "Called by Game1 on Health <= 0 to reset to a clean starting
    // state". A void KO (no hit, so no flinch) mid-attack: the attack keeps running on the
    // new life and publishes its hitbox at the spawn point.
    [Fact]
    public void VoidKoMidAttack_RespawnsWithoutTheLiveAttack()
    {
        // Pit at tiles 2..8 (x 22..99), void 60 px under the floor top.
        var rig = C2Rig.Make(-15f, 200f, PitArena);
        C2Rig.SetVoidY(rig.Sim, SweepCombatSpecHarness.FloorTopY + 60f);
        bool clicked = false;
        int koFrame = -1, oldHitId = 0;
        int respawns = 0;
        rig.Sim.OnPlayerRespawn += (i, _) => { if (i == 0) respawns++; };
        var after = new List<string>();
        for (int f = 0; f < 200; f++)
        {
            var p = rig.P0;
            var a = new PlayerInput { Right = koFrame < 0, MouseWorldPosition = p.Body.Position + new Vector2(60f, -10f) };
            // Swing while plummeting, close enough to the kill plane that the swing is live at the KO.
            if (!clicked && p.Body.Position.Y > rig.Sim.VoidY - 18f) { a.LeftClick = true; clicked = true; }
            string actBefore = p.CurrentActionName;
            int hidBefore = p.CurrentActionVars.HitId;
            rig.Step(a, C2Rig.Aim(p));
            if (koFrame < 0 && respawns > 0)
            {
                koFrame = f; oldHitId = hidBefore;
                output.WriteLine($"KO + respawn at frame {f}: action before KO {actBefore} (HitId {hidBefore})");
            }
            if (koFrame >= 0)
            {
                bool oldBox = rig.Sim.Hitboxes.All.Any(h => h.HitId == oldHitId && oldHitId != 0);
                after.Add($"{f,3} {C2Rig.Flags(p)} oldHitIdBox={oldBox}");
                if (f > koFrame + 15) break;
            }
        }
        foreach (var l in after) output.WriteLine(l);
        Assert.True(clicked && koFrame >= 0, "the scenario never reached a KO with a swing out");
        Assert.DoesNotContain(after, l => l.Contains("oldHitIdBox=True"));
        Assert.DoesNotContain(after.Take(2), l => l.Contains("AirSlash1/") || l.Contains("GroundSlash1/"));
    }

    // A grabber KO'd by the void while holding: does the hold survive the respawn?
    [Fact]
    public void VoidKoWhileHolding_RespawnsWithoutTheHold()
    {
        var rig = C2Rig.Make(-15f, 10f);
        var chunks = rig.Sim.Chunks;
        C2Rig.SetVoidY(rig.Sim, SweepCombatSpecHarness.FloorTopY + 60f);
        int latched = -1, ko = -1;
        bool floorGone = false;
        int respawns = 0;
        rig.Sim.OnPlayerRespawn += (i, _) => { if (i == 0) respawns++; };
        var log = new List<string>();
        for (int f = 0; f < 200; f++)
        {
            var a = new PlayerInput { Shift = f >= 2, LeftClick = f >= 3, MouseWorldPosition = rig.P1.Body.Position };
            rig.Step(a, C2Rig.Aim(rig.P0));
            if (latched < 0 && !rig.P0.CurrentActionVars.GrabVictim.IsNone) latched = f;
            if (latched >= 0 && !floorGone && f >= latched + 10)
            {
                // The floor under both gives way (any terrain-breaking attack could do this).
                for (int gx = -1; gx <= 6; gx++) for (int gy = 12; gy <= 13; gy++)
                    chunks.EditorSetCell(gx, gy, TileState.Empty, TileType.Stone);
                floorGone = true;
            }
            if (ko < 0 && respawns > 0) ko = f;
            log.Add($"{f,3} A {C2Rig.Flags(rig.P0)} victim={!rig.P0.CurrentActionVars.GrabVictim.IsNone} | B {C2Rig.Flags(rig.P1)}");
            if (ko >= 0 && f > ko + 20) break;
        }
        foreach (var l in log.Skip(Math.Max(0, latched - 2))) output.WriteLine(l);
        Assert.True(latched >= 0, "never latched");
        Assert.True(ko >= 0, "never KO'd");
        var firstAfter = log[ko];
        Assert.DoesNotContain("victim=True", firstAfter);
    }

    private static ChunkMap PitArena()
    {
        var c = SweepCombatSpecHarness.Arena();
        for (int gx = 2; gx <= 8; gx++) for (int gy = 12; gy <= 13; gy++)
            c.EditorSetCell(gx, gy, TileState.Empty, TileType.Stone);
        return c;
    }

    // ── Spike KO: the respawn check runs BEFORE spikes / crystals ──────────────────────────
    // Simulation.Step respawns dead players right after CombatSystem.Apply; SpikeContactSystem
    // and CrystalWaves apply AFTER it, so a player a spike tick kills ends the frame dead,
    // then runs a whole frame on <= 0 HP (acting, publishing a hurtbox, taking hits that
    // count toward DamageTaken) before the next Step's respawn. Requirement R7 / invariant:
    // a dead player respawns inside the Step that killed it and takes no further hits.
    [Fact]
    public void SpikeKo_RespawnsInTheSameStep_NotOneFrameLater()
    {
        var rig = C2Rig.Make(-60f, 40f);
        var victim = rig.P1;
        int gx0 = (int)MathF.Floor(victim.Body.Position.X / Chunk.TileSize);
        for (int gx = gx0 - 2; gx <= gx0 + 2; gx++)
            Assert.True(rig.Sim.Chunks.TryRequestSpike(gx, 11, rig.P0.Team));
        int dead = -1; float deadHp = 0f;
        var log = new List<string>();
        for (int f = 0; f < 200; f++)
        {
            if (victim.IsAlive && victim.Health > 0.2f && SpikeArmedUnder(rig, victim)) victim.Health = 0.2f;
            // The victim clicks every frame once it is low: a dead body should not swing.
            var b = new PlayerInput { LeftClick = victim.Health <= 0.2f && f % 2 == 0, MouseWorldPosition = rig.P0.Body.Position };
            rig.Step(C2Rig.Aim(rig.P1), b);
            log.Add($"{f,3} victim {C2Rig.Flags(victim)} boxes={rig.BoxesOf(victim).Count}");
            if (dead < 0 && !victim.IsAlive) { dead = f; deadHp = victim.Health; }
            if (dead >= 0 && f > dead + 3) break;
        }
        foreach (var l in log.TakeLast(8)) output.WriteLine(l);
        Assert.True(dead >= 0 || log.Any(l => l.Contains("hp=5.000")), "the spikes never killed the victim");
        Assert.True(dead < 0, $"frame {dead} ended with the victim dead (hp {deadHp:F3}); it respawned only a frame later");
    }

    private static bool SpikeArmedUnder(C2Rig rig, PlayerCharacter p)
    {
        int gx = (int)MathF.Floor(p.Body.Position.X / Chunk.TileSize);
        return rig.Sim.Chunks.IsArmedSpike(gx, 11);
    }

    // Respawn protection is a suppressed hurtbox (PlayerCharacter.PublishHurtboxes), but the
    // hurtbox set the spike pass walks was published at the START of the step, before the
    // respawn - so a player respawned onto enemy spikes is ticked on the respawn frame itself.
    // CODEBASE_OVERVIEW: "only spawn protection and tech i-frames remain".
    [Fact]
    public void RespawnOntoEnemySpikes_SpawnProtectionCoversTheRespawnFrame()
    {
        var rig = C2Rig.Make(-15f, 120f);
        var p0 = rig.P0;
        float spawnX = -15f;
        // Move P0 away, spike its spawn spot with P1's spikes, let them arm.
        p0.Body.Position = new Vector2(-200f, p0.Body.Position.Y);
        int sg = (int)MathF.Floor(spawnX / Chunk.TileSize);
        for (int gx = sg - 2; gx <= sg + 2; gx++) Assert.True(rig.Sim.Chunks.TryRequestSpike(gx, 11, rig.P1.Team));
        rig.P1.Body.Position = new Vector2(-170f, rig.P1.Body.Position.Y);
        rig.Idle(CrystalLifecycle.SpikePlacement.FramesToGrown + 10);
        output.WriteLine(C2Rig.Ascii(rig.Sim.Chunks, sg - 4, sg + 4, 9, 13));
        Assert.True(rig.Sim.Chunks.IsArmedSpike(sg, 11), "spikes did not arm");
        p0.Health = 0.1f;
        int respawn = -1, respawns = 0;
        rig.Sim.OnPlayerRespawn += (i, _) => { if (i == 0) respawns++; };
        var log = new List<string>();
        for (int f = 0; f < 60; f++)
        {
            var b = new PlayerInput { LeftClick = f == 2, MouseWorldPosition = p0.Body.Position };
            float hp = p0.Health;
            rig.Step(C2Rig.Aim(rig.P1), b);
            log.Add($"{f,3} P0 {C2Rig.Flags(p0)}");
            if (respawn < 0 && respawns > 0) respawn = f;
            if (respawn >= 0 && f > respawn + 20) break;
        }
        foreach (var l in log) output.WriteLine(l);
        Assert.True(respawn >= 0, "P0 was never KO'd");
        // Spawn protection: HitInvulnDuration (0.4 s) of no damage after the respawn.
        var protectedFrames = log.Skip(respawn).Take(20).ToList();
        Assert.All(protectedFrames, l => Assert.Contains("hp=5.000", l));
    }

    // ── CS-8: can two players reach an exact overlap in real play? ──────────────────────────
    [Fact]
    [Trait("SweepClass", "probe")]
    public void Probe_OverlapReachableByMovement_AndSlashThere()
    {
        var shapes = new Dictionary<string, Func<int, C2Rig, PlayerInput>>
        {
            // B jumps onto A from 40 px and drifts across.
            ["jump-onto"] = (f, r) => new PlayerInput { Space = f >= 2 && f < 14, Left = f >= 2 && f < 40, MouseWorldPosition = r.P0.Body.Position },
            // B dashes at A.
            ["dash-through"] = (f, r) => new PlayerInput { Space = f == 3, Shift = f == 3, MouseWorldPosition = r.P0.Body.Position - new Vector2(60f, 0f) },
            // B walks into A.
            ["walk-in"] = (f, r) => new PlayerInput { Left = f >= 2 && f < 60, MouseWorldPosition = r.P0.Body.Position },
        };
        foreach (var (name, b) in shapes)
        {
            var rig = C2Rig.Make(-20f, 20f);
            float minDx = float.MaxValue; int at = -1;
            for (int f = 0; f < 80; f++)
            {
                rig.Step(C2Rig.Aim(rig.P1), b(f, rig));
                float dx = MathF.Abs(rig.P0.Body.Position.X - rig.P1.Body.Position.X);
                if (dx < minDx && rig.P0.IsGrounded) { minDx = dx; at = f; }
            }
            output.WriteLine($"{name}: min |dx| {minDx:F1} px at frame {at}; final dx {rig.P1.Body.Position.X - rig.P0.Body.Position.X:F1}");
        }
        // Walk-through, frame by frame, and an S1 from A started at every offset: which
        // starting frames land on B at all?
        var trace = new List<string>();
        {
            var rig = C2Rig.Make(-20f, 20f);
            for (int f = 0; f < 50; f++)
            {
                rig.Step(C2Rig.Aim(rig.P1), new PlayerInput { Left = f >= 2, MouseWorldPosition = rig.P0.Body.Position });
                trace.Add($"{f}:{rig.P1.Body.Position.X - rig.P0.Body.Position.X:F1}");
            }
        }
        output.WriteLine("walk-in dx per frame: " + string.Join(" ", trace));
        var hits = new List<string>();
        for (int click = 2; click <= 40; click += 2)
        {
            var rig = C2Rig.Make(-20f, 20f);
            float hp = rig.P1.Health; float dxAtActive = float.NaN;
            for (int f = 0; f < click + 20; f++)
            {
                rig.Step(new PlayerInput { LeftClick = f == click, MouseWorldPosition = rig.P0.Body.Position + new Vector2(60f, 0f) },
                         new PlayerInput { Left = f >= 2, MouseWorldPosition = rig.P0.Body.Position });
                if (float.IsNaN(dxAtActive) && rig.BoxesOf(rig.P0).Count > 0) dxAtActive = rig.P1.Body.Position.X - rig.P0.Body.Position.X;
            }
            hits.Add($"click@{click}: box first out at dx {dxAtActive:F1}, B lost {hp - rig.P1.Health:F2}");
        }
        foreach (var h in hits) output.WriteLine(h);
    }

    // ── Foam over armed spikes (audit lead): cost of erasing vs cost of placing ────────────
    [Fact]
    [Trait("SweepClass", "emergent")]
    public void Probe_FoamOverwritesArmedSpikes_Cost()
    {
        var chunks = PlantTestArena.Terrain();
        for (int x = 0; x < 64; x++) chunks.EditorSetCell(x, PlantTestArena.FloorRow, TileState.Solid, TileType.Stone);
        float spawnY = PlantTestArena.FloorRow * Chunk.TileSize - 14f;
        var sim = new Simulation(chunks, new Vector2(32f * Chunk.TileSize - 70f, spawnY));
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(32f * Chunk.TileSize + 70f, spawnY));
        var p1 = sim.Player;
        for (int i = 0; i < 25; i++) sim.Step(default, default);
        int floorY = PlantTestArena.FloorRow;
        int startX = (int)MathF.Floor(p2.Body.Position.X / Chunk.TileSize) - 4;
        var cells = Enumerable.Range(0, 4).Select(k => new Point(startX + k, floorY - 1)).ToArray();
        foreach (var c in cells) Assert.True(sim.Chunks.TryRequestSpike(c.X, c.Y, p1.Team));
        for (int i = 0; i < 90; i++) sim.Step(default, default);
        int armed = cells.Count(c => sim.Chunks.IsArmedSpike(c.X, c.Y));
        float spikeCost = cells.Length * MaterialStrengths.SpikeBuildCost;
        float before = p2.Abilities.Meters.BuildMove + p2.Abilities.Meters.Build;
        sim.Step(default, new PlayerInput { Num4 = true });
        for (int k = 0; k < cells.Length; k++)
            sim.Step(default, new PlayerInput { Shift = true, RightClick = true, MouseWorldPosition = PlantTestArena.CellCenter(cells[k].X, cells[k].Y) });
        sim.Step(default, default);
        float spent = before - (p2.Abilities.Meters.BuildMove + p2.Abilities.Meters.Build);
        int left = cells.Count(c => sim.Chunks.GetCellState(c.X, c.Y) == TileState.Spike);
        output.WriteLine($"{armed}/4 spikes armed (placement cost {spikeCost:F2} meter); foam drag erased {cells.Length - left} in {cells.Length} frames for {spent:F2} meter");
        output.WriteLine(C2Rig.Ascii(sim.Chunks, startX - 1, startX + 4, floorY - 2, floorY));
    }
}
