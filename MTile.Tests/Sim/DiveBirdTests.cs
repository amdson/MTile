using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Deterministic headless tests for DiveBirdEnemy (EntityKind.DiveBird) & DiveBirdSprite:
//   1. Swarming mode: patrols back and forth above the player at a clear standoff distance
//      with flocking separation, advancing stylized wingbeat phase.
//   2. Dive & miss recovery: Swarm -> Windup (with telegraph) -> Dive Bezier swoop arc
//      -> graceful recovery back to Swarm when the player dodges.
//   3. High knockback on impact: unblocked dive connects on a stationary player and
//      delivers > 200 px/s launch knockback.
//   4. Timed slash swat: player slash beats the bird's Blunt 0.15 swoop hitbox in clank
//      (0 damage / 0 hitstun to player), damages the bird, aborts its dive into Swatted,
//      launches it away under gravity, and recovers back to Swarm.
//   5. Clod hit & 2 HP death: medium clod swats/hurts, lethal clod / >= 2 HP kills it.
//   6. Snapshot/restore round-trip & despawn rehydration bit-exactness across all 4 modes.
public class DiveBirdTests(ITestOutputHelper output)
{
    private static ChunkMap FlatArena(int width = 80, int airRows = 24, int solidRows = 6)
    {
        var rows = new List<string>(airRows + solidRows);
        for (int y = 0; y < airRows; y++)   rows.Add(new string('O', width));
        for (int y = 0; y < solidRows; y++) rows.Add(new string('X', width));
        return SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);
    }

    private static float StandY(int airRows = 24)
        => airRows * Chunk.TileSize - PlayerCharacter.Radius - MovementConfig.Current.FoldHoverOffset;

    private static DiveBirdEnemy SpawnDiveBird(Simulation sim, Vector2 pos)
    {
        var bird = (DiveBirdEnemy)EntityFactory.CreateEnemy(EntityKind.DiveBird, pos);
        sim.SpawnEntity(bird);
        return bird;
    }

    private static string Probe(Simulation sim)
    {
        var sb = new StringBuilder();
        sb.Append(sim.Frame).Append('|').Append(sim.Checksum().ToString("X16"));
        foreach (var b in sim.Entities.OfType<DiveBirdEnemy>())
        {
            sb.Append('|')
              .Append(b.Id.Index).Append(':')
              .Append((int)b.Mode).Append(':')
              .Append(b.ModeFrames).Append(':')
              .Append(b.DiveCooldown).Append(':')
              .Append(b.PatrolDir).Append(':')
              .Append(BitConverter.SingleToInt32Bits(b.FlapPhase).ToString("X8")).Append(':')
              .Append(BitConverter.SingleToInt32Bits(b.TumbleSpin).ToString("X8")).Append(':')
              .Append(BitConverter.SingleToInt32Bits(b.GravityScale).ToString("X8")).Append(':')
              .Append(BitConverter.SingleToInt32Bits(b.Body.Position.X).ToString("X8")).Append(':')
              .Append(BitConverter.SingleToInt32Bits(b.Body.Position.Y).ToString("X8")).Append(':')
              .Append(BitConverter.SingleToInt32Bits(b.Body.Velocity.X).ToString("X8")).Append(':')
              .Append(BitConverter.SingleToInt32Bits(b.Body.Velocity.Y).ToString("X8")).Append(':')
              .Append(BitConverter.SingleToInt32Bits(b.Health).ToString("X8"));
        }
        return sb.ToString();
    }

    [Fact]
    public void SwarmingMode_PatrolsBackAndForthAbovePlayerAtClearDistance()
    {
        var arena = FlatArena();
        var playerPos = new Vector2(440f, StandY());
        var sim = new Simulation(arena, playerPos);

        // Spawn 4 birds in a sky flock above the player.
        var birds = new[]
        {
            SpawnDiveBird(sim, playerPos + new Vector2(-90f, -120f)),
            SpawnDiveBird(sim, playerPos + new Vector2(-30f, -130f)),
            SpawnDiveBird(sim, playerPos + new Vector2( 35f, -125f)),
            SpawnDiveBird(sim, playerPos + new Vector2( 95f, -115f)),
        };

        // First 60 frames (below InitialCooldownMin = 70): all birds stay in Swarm well above player.
        float minAltitudeClearance = float.MaxValue;
        float initialFlap = 0f;
        for (int f = 0; f < 60; f++)
        {
            sim.Step(default);
            if (f == 0) initialFlap = birds[0].FlapPhase;
            foreach (var b in birds)
            {
                Assert.Equal(DiveBirdMode.Swarm, b.Mode);
                minAltitudeClearance = MathF.Min(minAltitudeClearance, sim.Player.Body.Position.Y - b.Body.Position.Y);
            }
        }

        Assert.Equal(0f, sim.Player.Combat.DamageTaken);
        Assert.True(minAltitudeClearance > 40f,
            $"Swarming birds should hold clear altitude above player; min clearance was {minAltitudeClearance:F1}px.");
        Assert.NotEqual(initialFlap, birds[0].FlapPhase);

        // Verify sprite sync populates DiveBirdSprite cleanly.
        birds[0].SyncSprite();
        var sprite = Assert.IsType<DiveBirdSprite>(birds[0].Sprite);
        Assert.Equal(birds[0].Body.Position, sprite.Position);
        Assert.Equal(birds[0].FlapPhase, sprite.FlapPhase);

        // Continue stepping and verify flock simultaneous-dive cap (<= 2 for flock < 7) holds.
        int maxSimultaneousDivers = 0;
        for (int f = 0; f < 240; f++)
        {
            sim.Step(default);
            int divers = birds.Count(b => !b.IsDead && (b.Mode == DiveBirdMode.Windup || b.Mode == DiveBirdMode.Dive));
            if (divers > maxSimultaneousDivers) maxSimultaneousDivers = divers;
        }
        Assert.InRange(maxSimultaneousDivers, 1, 2);

        // Dedicated patrol back-and-forth check: track genuine consecutive-Swarm reversals
        // and horizontal sweep width over 15s while the player sidesteps gently.
        var simPatrol = new Simulation(FlatArena(width: 120, airRows: 30), new Vector2(600f, StandY(30)));
        var cruiser = SpawnDiveBird(simPatrol, new Vector2(710f, StandY(30) - 130f));
        int reversals = 0;
        int lastSwarmDir = 0;
        float minX = float.MaxValue, maxX = float.MinValue;
        for (int f = 0; f < 900; f++)
        {
            bool goRight = ((f / 90) & 1) == 0;
            simPatrol.Step(new PlayerInput { Right = goRight, Left = !goRight });
            if (cruiser.Mode == DiveBirdMode.Swarm)
            {
                int d = cruiser.PatrolDir;
                if (lastSwarmDir != 0 && d != lastSwarmDir) reversals++;
                if (d != 0) lastSwarmDir = d;
                minX = MathF.Min(minX, cruiser.Body.Position.X);
                maxX = MathF.Max(maxX, cruiser.Body.Position.X);
            }
            else
            {
                lastSwarmDir = 0;
            }
        }

        output.WriteLine($"swarm minClear={minAltitudeClearance:F1}px maxDivers={maxSimultaneousDivers} reversals={reversals} spanX={maxX - minX:F1}px");
        Assert.True(reversals >= 2, $"Swarming bird should fly back and forth repeatedly; saw {reversals} reversals.");
        Assert.True(maxX - minX > 140f, $"Swarming patrol span should sweep wide across the sky; got {maxX - minX:F1}px.");
    }

    [Fact]
    public void DiveAndMissRecovery_TransitionsThroughWindupAndSwoopArcBackToSwarm()
    {
        var arena = FlatArena();
        var playerPos = new Vector2(360f, StandY());
        var sim = new Simulation(arena, playerPos);
        var bird = SpawnDiveBird(sim, playerPos + new Vector2(-95f, -125f));

        bool sawWindup = false;
        bool sawWindupTelegraph = false;
        bool sawDive = false;
        bool recoveredToSwarm = false;
        float diveStartY = 0f;
        float nadirY = float.MinValue;
        float diveEndY = 0f;

        for (int f = 0; f < 420; f++)
        {
            // Once windup locks (or during dive), sprint away from the incoming approach so the swoop misses!
            bool dodging = (bird.Mode == DiveBirdMode.Windup && bird.ModeFrames > DiveBirdEnemy.WindupLockFrame)
                        || bird.Mode == DiveBirdMode.Dive;
            bool swoopingRight = bird.DiveTarget.X >= bird.DiveStart.X;
            sim.Step(new PlayerInput
            {
                Left  = dodging && !swoopingRight,
                Right = dodging && swoopingRight,
            });

            if (bird.Mode == DiveBirdMode.Windup)
            {
                sawWindup = true;
                var t = new TelegraphList();
                bird.Telegraph(t);
                if (t.Count > 0) sawWindupTelegraph = true;
            }
            else if (bird.Mode == DiveBirdMode.Dive)
            {
                if (!sawDive)
                {
                    sawDive = true;
                    diveStartY = bird.DiveStart.Y;
                }
                if (bird.Body.Position.Y > nadirY) nadirY = bird.Body.Position.Y;
                diveEndY = bird.Body.Position.Y;
            }
            else if (sawDive && bird.Mode == DiveBirdMode.Swarm)
            {
                recoveredToSwarm = true;
                break;
            }
        }

        output.WriteLine($"windup={sawWindup} tele={sawWindupTelegraph} dive={sawDive} startY={diveStartY:F1} nadirY={nadirY:F1} endY={diveEndY:F1} recovered={recoveredToSwarm} dmg={sim.Player.Combat.DamageTaken:F2}");

        Assert.True(sawWindup, "Bird should enter Windup before diving.");
        Assert.True(sawWindupTelegraph, "Windup should emit readable telegraph shapes.");
        Assert.True(sawDive, "Bird should transition from Windup into Dive.");
        Assert.True(nadirY > diveStartY + 35f,
            $"Swoop arc should dive cleanly toward player (startY={diveStartY:F1}, nadirY={nadirY:F1}).");
        Assert.True(diveEndY < nadirY - 8f,
            $"Swoop arc should glide gently back upward after the base slowdown (nadirY={nadirY:F1}, endY={diveEndY:F1}).");
        Assert.True(recoveredToSwarm, "Missed dive should return cleanly to Swarm.");
        Assert.Equal(0f, sim.Player.Combat.DamageTaken);
    }

    [Fact]
    public void UnblockedDive_ConnectsOnStationaryPlayerWithHighKnockback()
    {
        var arena = FlatArena();
        var playerPos = new Vector2(400f, StandY());
        var sim = new Simulation(arena, playerPos);
        var bird = SpawnDiveBird(sim, playerPos + new Vector2(-100f, -120f));

        // Let player settle cleanly onto the floor.
        for (int f = 0; f < 10; f++) sim.Step(default);
        float startX = sim.Player.Body.Position.X;

        int hitFrame = -1;
        float peakSpeed = 0f;
        bool sawLaunch = false;

        for (int f = 0; f < 360; f++)
        {
            sim.Step(default);

            if (hitFrame < 0 && sim.Player.Combat.DamageTaken > 0f)
                hitFrame = f;

            if (hitFrame >= 0)
            {
                float sp = sim.Player.Body.Velocity.Length();
                if (sp > peakSpeed) peakSpeed = sp;
                if (sim.Player.Combat.Launched || sim.Player.Body.Launch.Active) sawLaunch = true;
                if (f >= hitFrame + 18) break;
            }
        }

        float displacedX = MathF.Abs(sim.Player.Body.Position.X - startX);
        output.WriteLine($"hitFrame={hitFrame} dmg={sim.Player.Combat.DamageTaken:F2} peakSpeed={peakSpeed:F1}px/s displacedX={displacedX:F1}px launched={sawLaunch}");

        Assert.True(hitFrame >= 0, "Unblocked dive should connect on a stationary player.");
        Assert.True(sim.Player.Combat.DamageTaken > 0f, "Dive impact should register damage.");
        Assert.True(peakSpeed > 200f, $"Dive impact should deliver high knockback (> 200 px/s); got {peakSpeed:F1} px/s.");
        Assert.True(sawLaunch, "Dive impact should put the player into a launch arc.");
        Assert.True(displacedX > 25f, $"Player should be knocked a meaningful distance; moved {displacedX:F1}px.");
    }

    [Fact]
    public void InvincibleDuringDive_WhileVulnerableDuringSwarmAndWindup()
    {
        var arena = FlatArena();
        var playerPos = new Vector2(420f, StandY());
        var sim = new Simulation(arena, playerPos);
        var bird = SpawnDiveBird(sim, playerPos + new Vector2(-95f, -120f));

        // 1. Wait until the bird enters fast gravity plunge (invincible).
        for (int f = 0; f < 300 && !bird.IsDiveInvincible; f++)
            sim.Step(default);
        Assert.Equal(DiveBirdMode.Dive, bird.Mode);
        Assert.True(bird.IsDiveInvincible);

        float launchSpeed = bird.Body.Velocity.Length();
        float peakSpeed = launchSpeed;

        // During fast plunge, bird publishes no hurtbox and direct OnHit deals 0 damage without interrupting Dive.
        var hurtboxes = new HurtboxWorld();
        bird.PublishHurtboxes(hurtboxes);
        Assert.Empty(hurtboxes.All);

        float hpBefore = bird.Health;
        var strike = new Hitbox(
            bird.Body.Bounds, hitId: 7777, damage: 1.0f,
            knockbackImpulse: new Vector2(200f, -120f),
            owner: Faction.Player1, source: sim.Player.Id,
            targets: HitTargets.EntitiesOnly, bodyDamage: 1.0f,
            clank: ClankKind.Blade);
        bird.OnHit(strike, new Hurtbox(bird.Body.Bounds, bird.Faction, bird.Id));
        Assert.Equal(hpBefore, bird.Health);
        Assert.Equal(DiveBirdMode.Dive, bird.Mode);

        // 2. Step until the bird slows at the base and transitions into its slower, vulnerable glide-out!
        for (int f = 0; f < 90 && !bird.IsGlidingOut; f++)
        {
            sim.Step(default);
            peakSpeed = MathF.Max(peakSpeed, bird.Body.Velocity.Length());
        }
        Assert.Equal(DiveBirdMode.Dive, bird.Mode);
        Assert.True(bird.IsGlidingOut, "Bird should transition into slower vulnerable glide-out after base slowdown.");
        // Step halfway through the rising climb so momentum-to-height deceleration is unmistakable.
        float climbStartY = bird.Body.Position.Y;
        float climbStartSpeed = bird.Body.Velocity.Length();
        for (int f = 0; f < 30 && bird.IsGlidingOut; f++) sim.Step(default);
        float glideSpeed = bird.Body.Velocity.Length();
        float climbRise  = climbStartY - bird.Body.Position.Y;
        Assert.True(peakSpeed > launchSpeed + 120f,
            $"Free-fall drop should accelerate strongly into fast approach (launch={launchSpeed:F0}, peak={peakSpeed:F0}).");
        Assert.True(climbRise > 15f,
            $"Climb-out should visibly convert momentum back into height (rose {climbRise:F1}px).");
        Assert.True(glideSpeed < climbStartSpeed * 0.65f,
            $"Climb-out should clearly lose speed as height increases (start={climbStartSpeed:F0}, midClimb={glideSpeed:F0}).");

        // During the slower glide-out, the bird is VULNERABLE again and can be punished!
        hurtboxes.Clear();
        bird.PublishHurtboxes(hurtboxes);
        Assert.Single(hurtboxes.All);

        bird.OnHit(strike, hurtboxes.All[0]);
        Assert.True(bird.Health < hpBefore);
        Assert.Equal(DiveBirdMode.Swatted, bird.Mode);
        Assert.True(bird.GravityScale > 0.1f);

        bool recovered = false;
        for (int f = 0; f < 80; f++)
        {
            sim.Step(default);
            if (bird.Mode == DiveBirdMode.Swarm) { recovered = true; break; }
        }
        Assert.True(recovered, "Swatted bird should recover back to Swarm.");
        Assert.Equal(0f, bird.GravityScale);
    }

    private static LobbedAreaProjectile FireClodAt(Simulation sim, DiveBirdEnemy target, int budget)
    {
        var from = target.Body.Position + new Vector2(-22f, 0f);
        // Match target velocity + strong closing speed so the clod's swept sensor connects reliably on frame 1-2.
        var vel  = target.Body.Velocity + new Vector2(360f, 0f);
        var clod = new LobbedAreaProjectile(from, vel, budget, TileType.Dirt, sim.HitIds.Next(), Faction.Player1);
        sim.SpawnEntity(clod);
        return clod;
    }

    [Fact]
    public void ClodHitAndTwoHpDeath_KillsDiveBird()
    {
        // Part A: A solid 10-block clod (10 * 0.2 = 2.0 HP) kills a full-HP DiveBird cleanly.
        var arena = FlatArena();
        var playerPos = new Vector2(300f, StandY());
        var sim = new Simulation(arena, playerPos);
        var bird = SpawnDiveBird(sim, playerPos + new Vector2(85f, -110f));
        Assert.Equal(2f, bird.MaxHealth);
        Assert.Equal(2f, bird.Health);

        sim.Step(default);
        var heavyClod = FireClodAt(sim, bird, budget: 10);

        for (int f = 0; f < 20 && !bird.IsDead; f++)
            sim.Step(default);

        Assert.True(heavyClod.Detonated, "Clod sensor should detect and burst on DiveBird.");
        Assert.True(bird.IsDead, $"A 2.0 HP clod should kill DiveBird (remaining hp={bird.Health:F2}).");
        Assert.DoesNotContain(bird, sim.Entities);

        // Part B: A medium 6-block clod (1.2 HP) swats & wounds without killing; a second finishes it off at 2 HP.
        var sim2 = new Simulation(FlatArena(), playerPos);
        var bird2 = SpawnDiveBird(sim2, playerPos + new Vector2(95f, -115f));
        sim2.Step(default);

        var medClod1 = FireClodAt(sim2, bird2, budget: 6);
        for (int f = 0; f < 15 && !medClod1.Detonated; f++) sim2.Step(default);
        sim2.Step(default);
        Assert.True(medClod1.Detonated, "First medium clod should hit and burst on DiveBird.");
        Assert.False(bird2.IsDead, "1.2 HP clod should leave 2 HP bird alive.");
        Assert.InRange(bird2.Health, 0.7f, 0.9f);
        Assert.Equal(DiveBirdMode.Swatted, bird2.Mode);

        // Step past hitstop so the bird is live, then land a second 6-block clod to cross 2 HP.
        for (int f = 0; f < 6; f++) sim2.Step(default);
        var medClod2 = FireClodAt(sim2, bird2, budget: 6);
        for (int f = 0; f < 20 && !bird2.IsDead; f++) sim2.Step(default);
        Assert.True(medClod2.Detonated, "Second medium clod should hit and burst on DiveBird.");
        Assert.True(bird2.IsDead, "Second hit bringing cumulative damage >= 2 HP should kill DiveBird.");
        Assert.DoesNotContain(bird2, sim2.Entities);
    }

    [Fact]
    public void SnapshotRestoreRoundTrip_IsBitExactAcrossAllFourModes()
    {
        var arena = FlatArena();
        var playerPos = new Vector2(400f, StandY());
        var sim = new Simulation(arena, playerPos);
        var b1 = SpawnDiveBird(sim, playerPos + new Vector2(-95f, -120f));
        var b2 = SpawnDiveBird(sim, playerPos + new Vector2(105f, -135f));

        static void VerifyRoundTrip(Simulation s, int frames, Func<int, PlayerInput> inputAt)
        {
            var snap = s.Snapshot();
            var live = new List<string>(frames);
            for (int i = 0; i < frames; i++)
            {
                s.Step(inputAt(i));
                live.Add(Probe(s));
            }

            s.Restore(snap);
            for (int i = 0; i < frames; i++)
            {
                s.Step(inputAt(i));
                Assert.Equal(live[i], Probe(s));
            }
        }

        // 1. Swarm mode snapshot/restore
        for (int f = 0; f < 15; f++) sim.Step(default);
        Assert.Equal(DiveBirdMode.Swarm, b1.Mode);
        VerifyRoundTrip(sim, 50, _ => default);

        // 2. Windup mode snapshot/restore (crosses Windup -> Dive boundary)
        for (int f = 0; f < 260 && b1.Mode != DiveBirdMode.Windup && b2.Mode != DiveBirdMode.Windup; f++)
            sim.Step(default);
        Assert.True(b1.Mode == DiveBirdMode.Windup || b2.Mode == DiveBirdMode.Windup,
            "At least one bird should reach Windup.");
        VerifyRoundTrip(sim, 60, _ => default);

        // 3. Dive mode snapshot/restore (crosses Dive -> Swarm boundary)
        for (int f = 0; f < 60 && b1.Mode != DiveBirdMode.Dive && b2.Mode != DiveBirdMode.Dive; f++)
            sim.Step(default);
        Assert.True(b1.Mode == DiveBirdMode.Dive || b2.Mode == DiveBirdMode.Dive,
            "At least one bird should reach Dive.");
        VerifyRoundTrip(sim, 80, _ => default);

        // 4. Swatted mode snapshot/restore (crosses Swatted -> Swarm & GravityScale restore boundary)
        var simSwat = new Simulation(FlatArena(), playerPos);
        var swattedBird = SpawnDiveBird(simSwat, playerPos + new Vector2(75f, -110f));
        simSwat.Step(default);
        FireClodAt(simSwat, swattedBird, budget: 5);
        for (int f = 0; f < 20 && swattedBird.Mode != DiveBirdMode.Swatted; f++)
            simSwat.Step(default);
        Assert.Equal(DiveBirdMode.Swatted, swattedBird.Mode);
        VerifyRoundTrip(simSwat, 65, _ => default);

        // 5. Despawned DiveBird rehydration via EntityFactory.Rehydrate + ReadState
        var simRehyd = new Simulation(FlatArena(), playerPos);
        var doomBird = SpawnDiveBird(simRehyd, playerPos + new Vector2(80f, -110f));
        for (int f = 0; f < 10; f++) simRehyd.Step(default);
        var snapAlive = simRehyd.Snapshot();

        FireClodAt(simRehyd, doomBird, budget: 10);
        for (int f = 0; f < 20 && !doomBird.IsDead; f++) simRehyd.Step(default);
        Assert.Empty(simRehyd.Entities.OfType<DiveBirdEnemy>());

        simRehyd.Restore(snapAlive);
        Assert.Single(simRehyd.Entities.OfType<DiveBirdEnemy>());
        VerifyRoundTrip(simRehyd, 50, _ => default);
    }

    [Fact]
    public void WindupTelegraph_StopsCruiseFlapsUpAndFlashesBeforeSwoop()
    {
        var arena = FlatArena();
        var playerPos = new Vector2(360f, StandY());
        var sim = new Simulation(arena, playerPos);
        var bird = SpawnDiveBird(sim, playerPos + new Vector2(-100f, -125f));

        float windupStartY = 0f;
        float windupMinY = float.MaxValue;
        float poisedSpeed = float.MaxValue;
        bool sawFlashCue = false;
        bool enteredWindup = false;

        for (int f = 0; f < 320; f++)
        {
            sim.Step(default);
            if (bird.Mode == DiveBirdMode.Windup)
            {
                if (!enteredWindup)
                {
                    enteredWindup = true;
                    windupStartY = bird.Body.Position.Y;
                }
                if (bird.Body.Position.Y < windupMinY)
                    windupMinY = bird.Body.Position.Y;
                if (bird.ModeFrames >= DiveBirdEnemy.WindupLockFrame + 4)
                    poisedSpeed = MathF.Min(poisedSpeed, bird.Body.Velocity.Length());
                if (bird.ModeFrames == DiveBirdEnemy.WindupFlashPeak)
                {
                    var t = new TelegraphList();
                    bird.Telegraph(t);
                    if (t.Count >= 10) sawFlashCue = true;
                    // Every indicator line point stays within IndicatorMaxLength (+ small epsilon) of bird.
                    for (int ti = 0; ti < t.Count; ti++)
                    {
                        if (t[ti].Kind != TelegraphKind.Line) continue;
                        Assert.True(Vector2.Distance(bird.Body.Position, t[ti].B) <= DiveBirdEnemy.IndicatorMaxLength + 2f,
                            $"Indicator line extended too far: {Vector2.Distance(bird.Body.Position, t[ti].B):F1}px");
                    }
                }
            }
            else if (enteredWindup && bird.Mode == DiveBirdMode.Dive)
            {
                break;
            }
        }

        Assert.True(enteredWindup, "Bird should enter Windup.");
        Assert.True(windupMinY <= windupStartY - 8f,
            $"Windup should visibly flap upward (startY={windupStartY:F1}, minY={windupMinY:F1}).");
        Assert.True(poisedSpeed < 20f,
            $"Windup should brake flight into a dead-still poised hover before plunging (minSpeed={poisedSpeed:F1}).");
        Assert.True(sawFlashCue, "Windup peak should emit the subtle glint flash cue.");
    }

    [Fact]
    public void JumpingOverDiveArc_ClearsSwoopCleanly_AndEntersLowVulnerableGlideOut()
    {
        var arena = FlatArena();
        var playerPos = new Vector2(360f, StandY());
        var sim = new Simulation(arena, playerPos);
        var bird = SpawnDiveBird(sim, playerPos + new Vector2(-145f, -70f));

        bool jumped = false;
        int jumpHold = 0;
        bool sawDive = false;
        bool birdCrossedPlayer = false;
        bool sawVulnerableGlideOut = false;
        float climbEntrySpeed = 0f;
        float climbMinSpeed = float.MaxValue;
        float climbStartY = 0f;
        float climbTopY = float.MaxValue;

        for (int f = 0; f < 360; f++)
        {
            bool pressSpace = false;
            if (bird.Mode == DiveBirdMode.Dive)
            {
                sawDive = true;
                float dxToPlayer = MathF.Abs(bird.Body.Position.X - sim.Player.Body.Position.X);
                if (!jumped && dxToPlayer <= 65f)
                {
                    jumped = true;
                    jumpHold = 8; // standard single full-hold jump (no double-jump, no dash)
                }
                if (MathF.Sign(bird.Body.Position.X - playerPos.X) == MathF.Sign(bird.DiveTarget.X - bird.DiveStart.X)
                    && MathF.Abs(bird.Body.Position.X - playerPos.X) >= 8f)
                {
                    birdCrossedPlayer = true;
                }
                if (bird.IsGlidingOut)
                {
                    float sp = bird.Body.Velocity.Length();
                    if (!sawVulnerableGlideOut)
                    {
                        sawVulnerableGlideOut = true;
                        climbEntrySpeed = sp;
                        climbStartY = bird.Body.Position.Y;
                    }
                    climbMinSpeed = MathF.Min(climbMinSpeed, sp);
                    climbTopY = MathF.Min(climbTopY, bird.Body.Position.Y);
                }
            }

            if (jumpHold > 0)
            {
                pressSpace = true;
                jumpHold--;
            }

            sim.Step(new PlayerInput { Space = pressSpace });
            if (sawVulnerableGlideOut && bird.Mode == DiveBirdMode.Swarm)
                break;
        }

        Assert.True(sawDive, "Bird should execute a dive.");
        Assert.True(jumped, "Player should trigger a single jump as the bird swoops in.");
        Assert.True(birdCrossedPlayer, "Diving bird should sweep past the player's X position.");
        Assert.Equal(0f, sim.Player.Combat.DamageTaken);
        Assert.True(sawVulnerableGlideOut, "Bird should transition into its vulnerable climb-out.");
        Assert.True(climbStartY - climbTopY >= 35f,
            $"Pull-up should convert momentum back into height (rose {climbStartY - climbTopY:F1}px).");
        Assert.True(climbMinSpeed < climbEntrySpeed * 0.40f,
            $"Bird should lose most of its dive speed by the top of the climb (entry={climbEntrySpeed:F0}, min={climbMinSpeed:F0}).");
    }

    [Fact]
    public void FlockExecutesVariedDiveAngles_FlatSkimsAndAngledStoops()
    {
        var arena = FlatArena(width: 120, airRows: 30);
        var playerPos = new Vector2(560f, StandY(30));
        var sim = new Simulation(arena, playerPos);

        // Spawn a flock of 10 birds across varied horizontal offsets & heights.
        var birds = new List<DiveBirdEnemy>();
        for (int i = 0; i < 10; i++)
        {
            float ox = (i % 2 == 0 ? -1f : 1f) * (90f + (i % 5) * 20f);
            float oy = -(60f + (i % 4) * 14f);
            birds.Add(SpawnDiveBird(sim, playerPos + new Vector2(ox, oy)));
        }

        var observedAngles = new List<float>();
        var recordedDiveId = new Dictionary<EntityId, int>();

        for (int f = 0; f < 900; f++)
        {
            // Keep player sidestepping gently so birds don't KO the player during angle sampling.
            bool right = ((f / 60) & 1) == 0;
            sim.Step(new PlayerInput { Right = right, Left = !right });

            foreach (var b in birds)
            {
                if (b.Mode == DiveBirdMode.Dive)
                {
                    if (!recordedDiveId.TryGetValue(b.Id, out int lastId) || lastId != b.DiveHitId)
                    {
                        recordedDiveId[b.Id] = b.DiveHitId;
                        observedAngles.Add(b.DiveAngle);
                    }
                }
            }
            if (observedAngles.Count >= 14) break;
        }

        Assert.True(observedAngles.Count >= 8, $"Expected at least 8 dives; got {observedAngles.Count}.");
        float minAngle = observedAngles.Min();
        float maxAngle = observedAngles.Max();
        output.WriteLine($"Observed {observedAngles.Count} dive angles: min={minAngle * 57.2958f:F1}°, max={maxAngle * 57.2958f:F1}°");

        Assert.True(minAngle < 0.12f,
            $"Flock should produce flat/low-angle ground skims (< 7°); min observed was {minAngle * 57.2958f:F1}°.");
        Assert.True(maxAngle > 0.22f,
            $"Flock should also produce steeper angled stoops (> 12.5°); max observed was {maxAngle * 57.2958f:F1}°.");
    }
}
