using System;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Hit-feel overhaul sim mechanics tests (todo.txt N.1 + O [Bugs / Sim Mechanics] + O sweet-spot tier).
// Class name contains "Combat" and "HitFeelOverhaulTests" so both `scripts/test-group.py combat`
// and `--filter HitFeelOverhaulTests` pick it up.
public class CombatHitFeelOverhaulTests(ITestOutputHelper output)
{
    private const float Dt = Simulation.FixedDt;
    private const float Ts = Chunk.TileSize;

    private static (Simulation sim, PlayerCharacter p1, PlayerCharacter p2) FlatDuel(float gapPx)
    {
        var chunks = PlantTestArena.Terrain();
        for (int x = 0; x < 64; x++)
            chunks.EditorSetCell(x, PlantTestArena.FloorRow, TileState.Solid, TileType.Stone);

        float midX   = 32f * Ts;
        float spawnY = PlantTestArena.FloorRow * Ts - 14f;
        var sim = new Simulation(chunks, new Vector2(midX - gapPx * 0.5f, spawnY));
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(midX + gapPx * 0.5f, spawnY));

        // Settle onto the floor, face each other, snap to exact gap.
        for (int f = 0; f < 20; f++)
            sim.Step(new PlayerInput { MouseWorldPosition = p2.Body.Position },
                     new PlayerInput { MouseWorldPosition = sim.Player.Body.Position });
        sim.Step(new PlayerInput { Right = true, MouseWorldPosition = p2.Body.Position },
                 new PlayerInput { Left  = true, MouseWorldPosition = sim.Player.Body.Position });
        sim.Player.Body.Position = new Vector2(midX - gapPx * 0.5f, sim.Player.Body.Position.Y);
        p2.Body.Position         = new Vector2(midX + gapPx * 0.5f, p2.Body.Position.Y);
        sim.Player.Body.Velocity = Vector2.Zero;
        p2.Body.Velocity         = Vector2.Zero;
        for (int f = 0; f < 5; f++)
            sim.Step(new PlayerInput { MouseWorldPosition = p2.Body.Position },
                     new PlayerInput { MouseWorldPosition = sim.Player.Body.Position });
        return (sim, sim.Player, p2);
    }

    // ── 1. Body-damage-keyed hitstop ladder ─────────────────────────────────────

    [Fact]
    public void HitstopLadder_ScalesByBodyDamageAndSweetSpot()
    {
        Assert.Equal(0f, CombatState.HitstopSecondsForBodyDamage(0f));
        Assert.Equal(0f, CombatState.HitstopSecondsForBodyDamage(-0.1f));

        // Pokes (<= 0.30 HP): 3f
        Assert.Equal(CombatState.PokeHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.20f), 5);
        Assert.Equal(CombatState.PokeHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.25f), 5);
        Assert.Equal(CombatState.PokeHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.30f), 5);

        // Mids (0.31..0.55 HP): 5f
        Assert.Equal(CombatState.MidHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.35f), 5);
        Assert.Equal(CombatState.MidHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.40f), 5);
        Assert.Equal(CombatState.MidHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.50f), 5);
        Assert.Equal(CombatState.MidHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.55f), 5);

        // Finishers (0.56..0.75 HP): 8f
        Assert.Equal(CombatState.FinisherHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.60f), 5);
        Assert.Equal(CombatState.FinisherHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.70f), 5);
        Assert.Equal(CombatState.FinisherHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.75f), 5);

        // Heavies (0.76..1.25 HP): 12f
        Assert.Equal(CombatState.HeavyHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.80f), 5);
        Assert.Equal(CombatState.HeavyHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.90f), 5);
        Assert.Equal(CombatState.HeavyHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(1.25f), 5);

        // Sweet-spot / PerfectCharge (sweetSpot == true or > 1.25 HP): 15f
        Assert.Equal(CombatState.SweetSpotHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(1.30f), 5);
        Assert.Equal(CombatState.SweetSpotHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(2.34f), 5);
        Assert.Equal(CombatState.SweetSpotHitstopSeconds, CombatState.HitstopSecondsForBodyDamage(0.60f, sweetSpot: true), 5);

        // HitstopSecondsForHit respects HitstopSecondsOverride and exempts struggle hits.
        var box = new BoundingBox(0, 0, 10, 10);
        var overrideHit = new Hitbox(box, 1, 0.25f, Vector2.UnitX * 100f, Faction.Player1, EntityId.None,
                                     hitstopSecondsOverride: 0.10f);
        Assert.Equal(0.10f, CombatState.HitstopSecondsForHit(in overrideHit), 5);

        var struggleHit = new Hitbox(box, 2, 0.5f, Vector2.Zero, Faction.Player1, EntityId.None,
                                     grabStrengthDamage: 0.5f, sweetSpot: true);
        Assert.Equal(0f, CombatState.HitstopSecondsForHit(in struggleHit), 5);
    }

    [Fact]
    public void GroundSlash1AndCrouchSlash_Produce3FrameSymmetricHitstop()
    {
        // GroundSlash1 (0.25 HP -> 3f)
        {
            var (sim, p1, p2) = FlatDuel(30f);
            int p1Frozen = 0, p2Frozen = 0;
            for (int f = 0; f < 30; f++)
            {
                sim.Step(new PlayerInput { LeftClick = f == 0, MouseWorldPosition = p2.Body.Position },
                         new PlayerInput { MouseWorldPosition = p1.Body.Position });
                if (p1.Combat.HitstopActive) p1Frozen++;
                if (p2.Combat.HitstopActive) p2Frozen++;
            }
            output.WriteLine($"S1 hitstop: attacker={p1Frozen}f, victim={p2Frozen}f, LastHitStop={p2.Combat.LastHitStopSeconds * 60f:F1}f");
            Assert.Equal(CombatState.PokeHitstopSeconds, p2.Combat.LastHitStopSeconds, 5);
            Assert.Equal(3, p2Frozen);
            Assert.Equal(p2Frozen, p1Frozen);
        }

        // CrouchSlash (0.25 HP -> 3f; previously 0f under the old impulse >= 210 cliff!)
        {
            var (sim, p1, p2) = FlatDuel(36f);
            int p1Frozen = 0, p2Frozen = 0;
            for (int f = 0; f < 40; f++)
            {
                sim.Step(new PlayerInput { Down = f <= 4, LeftClick = f == 2, MouseWorldPosition = p2.Body.Position },
                         new PlayerInput { MouseWorldPosition = p1.Body.Position });
                if (p1.Combat.HitstopActive) p1Frozen++;
                if (p2.Combat.HitstopActive) p2Frozen++;
            }
            output.WriteLine($"CrouchSlash hitstop: attacker={p1Frozen}f, victim={p2Frozen}f, LastHitStop={p2.Combat.LastHitStopSeconds * 60f:F1}f");
            Assert.Equal(CombatState.PokeHitstopSeconds, p2.Combat.LastHitStopSeconds, 5);
            Assert.Equal(3, p2Frozen);
            Assert.Equal(p2Frozen, p1Frozen);
        }
    }

    // ── 2. Held-block & perfect-parry symmetric hitstop ─────────────────────────

    [Fact]
    public void HeldBlock_ProducesExact4FrameSymmetricHitstop_NotOverwrittenByConnectHitstop()
    {
        var (sim, p1, p2) = FlatDuel(30f);

        // P2 holds Shift for 20 frames (well past the 7f perfect-parry window -> held block).
        for (int f = 0; f < 20; f++)
            sim.Step(new PlayerInput { MouseWorldPosition = p2.Body.Position },
                     new PlayerInput { Shift = true, MouseWorldPosition = p1.Body.Position });

        Assert.True(p2.Combat.GuardActive, "P2 should have a live held guard before S1 arrives.");

        int p1Frozen = 0, p2Frozen = 0;
        int p1FirstFreeze = -1, p2FirstFreeze = -1;
        int p1LastFreeze  = -1, p2LastFreeze  = -1;

        for (int f = 0; f < 30; f++)
        {
            sim.Step(new PlayerInput { LeftClick = f == 0, MouseWorldPosition = p2.Body.Position },
                     new PlayerInput { Shift = true, MouseWorldPosition = p1.Body.Position });
            if (p1.Combat.HitstopActive)
            {
                if (p1FirstFreeze < 0) p1FirstFreeze = f;
                p1LastFreeze = f;
                p1Frozen++;
            }
            if (p2.Combat.HitstopActive)
            {
                if (p2FirstFreeze < 0) p2FirstFreeze = f;
                p2LastFreeze = f;
                p2Frozen++;
            }
        }

        int expected = SimFrames.FromSeconds(CombatState.GuardBlockHitstopSeconds, Dt);
        output.WriteLine($"Held block: expected={expected}f, attacker={p1Frozen}f ({p1FirstFreeze}..{p1LastFreeze}), defender={p2Frozen}f ({p2FirstFreeze}..{p2LastFreeze}), blockFrame={p2.Combat.LastBlockFrame}, leak={p2.Combat.LastBlockLeak}");

        Assert.True(p2.Combat.LastBlockFrame > 0, "S1 should have been blocked by P2's held guard.");
        Assert.Equal(0f, p2.Combat.LastBlockLeak, 3);
        Assert.True(p2.Combat.GuardActive, "Held block of a light poke must keep the guard active.");
        Assert.False(p2.Combat.HitstunActive, "Held block must not cause hitstun.");
        Assert.Equal(expected, p2Frozen);
        Assert.Equal(expected, p1Frozen);
        Assert.Equal(p2FirstFreeze, p1FirstFreeze);
        Assert.Equal(p2LastFreeze, p1LastFreeze);
    }

    [Fact]
    public void PerfectParry_OfHeavyStab_ProducesExact10FrameSymmetricHitstop()
    {
        var (sim, p1, p2) = FlatDuel(34f);

        // P1 holds LMB 16f with swipe to launch StabAction (12f hitstop on connect).
        // P2 raises guard right before Stab's active window opens -> perfect parry (10f)!
        var pressPos   = p1.Body.Position + new Vector2(20f, 0f);
        var releasePos = p1.Body.Position + new Vector2(80f, 0f);
        int stabEntered = -1;
        int p1Frozen = 0, p2Frozen = 0;

        for (int f = 0; f < 65; f++)
        {
            var i1 = new PlayerInput
            {
                LeftClick = f >= 1 && f <= 17,
                MouseWorldPosition = f <= 1 ? pressPos : releasePos,
            };
            bool guardNow = stabEntered >= 0 && f >= stabEntered + 7;
            var i2 = new PlayerInput
            {
                Shift = guardNow,
                MouseWorldPosition = p1.Body.Position,
            };
            sim.Step(i1, i2);
            if (stabEntered < 0 && p1.CurrentActionName == nameof(StabAction)) stabEntered = f;
            if (p1.Combat.HitstopActive) p1Frozen++;
            if (p2.Combat.HitstopActive) p2Frozen++;
        }

        int expected = SimFrames.FromSeconds(CombatState.GuardParryHitstopSeconds, Dt);
        output.WriteLine($"Perfect parry of Stab: expected={expected}f, attacker={p1Frozen}f, defender={p2Frozen}f, parryFrame={p2.Combat.LastParryFrame}, dmg={p2.Combat.DamageTaken}");

        Assert.True(p2.Combat.LastParryFrame > 0, "P2 should have parried the stab.");
        Assert.Equal(0f, p2.Combat.DamageTaken, 3);
        Assert.Equal(expected, p2Frozen);
        Assert.Equal(expected, p1Frozen);
    }

    // ── 3. Armored-hit feedback (sim side) ──────────────────────────────────────

    [Fact]
    public void ArmoredHit_StampsArmorCue_Applies2FrameSymmetricMicroFreeze_NoFlinch()
    {
        var (sim, p1, p2) = FlatDuel(28f);

        // P2 starts a grounded StabAction (ArmorStrength = 320 px/s) facing RIGHT (away from P1).
        // P1 lands a CrouchSlash (StrikeSpeed 200; vs P2 lunging +X at 101 px/s, dv = 100 < 320)
        // right inside P2's armored windup!
        sim.Step(new PlayerInput { Right = true, MouseWorldPosition = p2.Body.Position },
                 new PlayerInput { Right = true, MouseWorldPosition = p2.Body.Position + new Vector2(80f, 0f) });
        p1.Body.Velocity = Vector2.Zero;
        p2.Body.Velocity = Vector2.Zero;

        var p2Press   = p2.Body.Position + new Vector2(20f, 0f);
        var p2Release = p2.Body.Position + new Vector2(80f, 0f);
        int p2StabEntered = -1;
        int p2StabFrames  = 0;
        int p1Frozen = 0, p2Frozen = 0;
        bool p2EverHitstun = false;
        bool p1SawCrouchSlash = false;

        for (int f = 0; f < 75; f++)
        {
            bool p1Crouch = p2StabEntered >= 0 && f >= p2StabEntered && f <= p2StabEntered + 3;
            bool p1Click  = p2StabEntered >= 0 && f == p2StabEntered + 1;
            var i1 = new PlayerInput
            {
                Down = p1Crouch,
                LeftClick = p1Click,
                MouseWorldPosition = p2.Body.Position,
            };
            var i2 = new PlayerInput
            {
                LeftClick = f >= 1 && f <= 17,
                MouseWorldPosition = f <= 1 ? p2Press : p2Release,
            };
            sim.Step(i1, i2);
            if (p2StabEntered < 0 && p2.CurrentActionName == nameof(StabAction)) p2StabEntered = f;
            if (p2.CurrentActionName == nameof(StabAction)) p2StabFrames++;
            if (p1.CurrentActionName == nameof(CrouchSlash)) p1SawCrouchSlash = true;
            if (p2.Combat.HitstunActive) p2EverHitstun = true;
            if (p1.Combat.HitstopActive) p1Frozen++;
            if (p2.Combat.HitstopActive) p2Frozen++;
        }

        int expected = SimFrames.FromSeconds(CombatState.ArmorHitstopSeconds, Dt);
        output.WriteLine($"Armor hit: crouchSlash={p1SawCrouchSlash}, armorFrame={p2.Combat.LastArmorHitFrame}, dir={p2.Combat.LastArmorHitDir}, lastHitFrame={p2.Combat.LastHitFrame}, dmg={p2.Combat.DamageTaken:F2}, stabFrames={p2StabFrames}, p1Stop={p1Frozen}f, p2Stop={p2Frozen}f");

        Assert.True(p1SawCrouchSlash, "P1 should have thrown CrouchSlash into P2's armored stab.");
        Assert.True(p2.Combat.DamageTaken > 0f, "Armored hit must still deal HP damage.");
        Assert.True(p2.Combat.LastArmorHitFrame > 0, "Armored hit must stamp LastArmorHitFrame.");
        Assert.True(p2.Combat.LastArmorHitDir.X > 0.9f, $"Expected normalized +X armor hit dir, got {p2.Combat.LastArmorHitDir}");
        Assert.Equal(1f, p2.Combat.LastArmorHitDir.Length(), 3);
        Assert.Equal(0, p2.Combat.LastHitFrame);
        Assert.False(p2EverHitstun, "Armored hit must never set HitstunActive or flinch.");
        Assert.True(p2StabFrames >= 30, $"Armored Stab should complete without eviction (got {p2StabFrames}f).");
        Assert.Equal(expected, p2Frozen);
        Assert.Equal(expected, p1Frozen);
    }

    // ── 4. Sweet-spot / PerfectCharge flag + 15f hitstop tier ───────────────────

    [Fact]
    public void PerfectChargeStab_SetsLastHitWasSweet_And15FrameSymmetricHitstop()
    {
        var (sim, p1, p2) = FlatDuel(34f);

        // Hold LMB for 62 frames (inside ChargeRampSeconds 1.0s + SweetSpotSeconds 0.1s window)
        // with a swipe, then release -> PerfectCharge Stab!
        var pressPos   = p1.Body.Position + new Vector2(20f, 0f);
        var releasePos = p1.Body.Position + new Vector2(80f, 0f);
        int p1Frozen = 0, p2Frozen = 0;
        bool sawPerfectCharge = false;

        for (int f = 0; f < 110; f++)
        {
            var i1 = new PlayerInput
            {
                LeftClick = f >= 1 && f <= 62,
                MouseWorldPosition = f <= 58 ? pressPos : releasePos,
            };
            var i2 = new PlayerInput { MouseWorldPosition = p1.Body.Position };
            sim.Step(i1, i2);
            if (p1.CurrentActionName == nameof(StabAction) && p1.CurrentActionVars.PerfectCharge)
                sawPerfectCharge = true;
            if (p1.Combat.HitstopActive) p1Frozen++;
            if (p2.Combat.HitstopActive) p2Frozen++;
        }

        int expected = SimFrames.FromSeconds(CombatState.SweetSpotHitstopSeconds, Dt);
        output.WriteLine($"PerfectCharge Stab: sawPerfect={sawPerfectCharge}, LastHitWasSweet={p2.Combat.LastHitWasSweet}, LastHitStop={p2.Combat.LastHitStopSeconds * 60f:F1}f, attacker={p1Frozen}f, victim={p2Frozen}f, dmg={p2.Combat.DamageTaken:F2}");

        Assert.True(sawPerfectCharge, "Holding 62f and releasing with swipe should trigger PerfectCharge StabAction.");
        Assert.True(p2.Combat.LastHitWasSweet, "PerfectCharge stab must stamp LastHitWasSweet.");
        // The sticky stab splits the tier between its catch and its throw, so the last
        // stamp is only the throw's share; the 15 frames are the two together.
        Assert.Equal(expected, p2Frozen);
        Assert.Equal(expected, p1Frozen);
    }

    // ── 5. Standstill S1 -> S2 -> S3 connects cleanly with micro-step ───────────

    [Theory]
    [InlineData(28f)]
    [InlineData(36f)]
    [InlineData(44f)]
    public void StandstillGroundCombo_S1_S2_S3_AllThreeConnect(float startGap)
    {
        var (sim, p1, p2) = FlatDuel(startGap);
        float p1StartX = p1.Body.Position.X;

        bool sawS1 = false, sawS2 = false, sawS3 = false;
        int  hits  = 0;
        float prevHp = p2.Health;
        float s3HitStop = 0f;

        // Standstill attacker: NO Left/Right keys held, only click cadence!
        for (int f = 0; f < 95; f++)
        {
            bool click = f % 6 == 0 && f < 60;
            sim.Step(new PlayerInput { LeftClick = click, MouseWorldPosition = p2.Body.Position },
                     new PlayerInput { MouseWorldPosition = p1.Body.Position });

            if (p1.CurrentActionName == nameof(GroundSlash1)) sawS1 = true;
            if (p1.CurrentActionName == nameof(GroundSlash2)) sawS2 = true;
            if (p1.CurrentActionName == nameof(GroundSlash3)) sawS3 = true;

            if (p2.Health < prevHp - 1e-4f)
            {
                hits++;
                if (hits == 3) s3HitStop = p2.Combat.LastHitStopSeconds;
                output.WriteLine($"gap={startGap}: hit #{hits} at f{f} during {p1.CurrentActionName}, dmg={prevHp - p2.Health:F2}, stop={p2.Combat.LastHitStopSeconds * 60f:F1}f, curGap={p2.Body.Position.X - p1.Body.Position.X:F1}");
                prevHp = p2.Health;
            }
        }

        float attackerAdvance = p1.Body.Position.X - p1StartX;
        output.WriteLine($"gap={startGap}: S1={sawS1} S2={sawS2} S3={sawS3}, hits={hits}, totalDmg={p2.Combat.DamageTaken:F2}, attackerAdvance={attackerAdvance:F1}px");

        Assert.True(sawS1 && sawS2 && sawS3, $"All three combo steps must fire (S1={sawS1}, S2={sawS2}, S3={sawS3}).");
        Assert.Equal(3, hits);
        Assert.InRange(p2.Combat.DamageTaken, 1.10f, 1.20f);   // 0.25 + 0.30 + 0.60 = 1.15 HP
        Assert.Equal(CombatState.FinisherHitstopSeconds, s3HitStop, 5);
        Assert.True(attackerAdvance > 5f && attackerAdvance < 38f,
            $"Attacker micro-step should advance modestly without feeling like a dash (advanced {attackerAdvance:F1}px).");
    }

    [Fact]
    public void HoldingBackDuringGroundSlash_SuppressesForwardMicroStep()
    {
        var (sim, p1, p2) = FlatDuel(28f);
        float p1StartX = p1.Body.Position.X;

        // P1 connects S1 while holding Left (backward against +X aim) -> must not step forward!
        for (int f = 0; f < 25; f++)
            sim.Step(new PlayerInput { Left = f >= 1, LeftClick = f == 0, MouseWorldPosition = p2.Body.Position },
                     new PlayerInput { MouseWorldPosition = p1.Body.Position });

        float dx = p1.Body.Position.X - p1StartX;
        output.WriteLine($"S1 while holding Left: dx={dx:F1}px");
        Assert.True(dx <= 0.5f, $"Holding backward against aim must suppress forward micro-step (dx={dx:F1}px).");
    }

    // ── 6. Snapshot / CopyFrom round-trip for new CombatState fields ────────────

    [Fact]
    public void NewCombatStateFields_SurviveCopyFromAndSimulationSnapshot()
    {
        var c = new CombatState
        {
            LastArmorHitFrame = 77,
            LastArmorHitDir   = new Vector2(0.6f, -0.8f),
            LastHitWasSweet   = true,
        };
        var saved = c.Clone();

        c.LastArmorHitFrame = 0;
        c.LastArmorHitDir   = Vector2.Zero;
        c.LastHitWasSweet   = false;

        c.CopyFrom(saved);
        Assert.Equal(77, c.LastArmorHitFrame);
        Assert.Equal(new Vector2(0.6f, -0.8f), c.LastArmorHitDir);
        Assert.True(c.LastHitWasSweet);

        // Full Simulation snapshot/restore round-trip.
        var (sim, p1, p2) = FlatDuel(30f);
        p2.Combat.LastArmorHitFrame = 123;
        p2.Combat.LastArmorHitDir   = new Vector2(1f, 0f);
        p2.Combat.LastHitWasSweet   = true;

        var snap = sim.Snapshot();
        p2.Combat.LastArmorHitFrame = 0;
        p2.Combat.LastArmorHitDir   = Vector2.Zero;
        p2.Combat.LastHitWasSweet   = false;

        sim.Restore(snap);
        Assert.Equal(123, p2.Combat.LastArmorHitFrame);
        Assert.Equal(new Vector2(1f, 0f), p2.Combat.LastArmorHitDir);
        Assert.True(p2.Combat.LastHitWasSweet);
    }
}
