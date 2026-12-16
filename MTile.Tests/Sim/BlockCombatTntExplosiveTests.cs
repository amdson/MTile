using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Comprehensive tests for:
//   1. TntSummonAction (RMB -> LMB in open air): build meter cost, startup/release anti-spam,
//      visible charge & hand telegraph, mouse-driven release momentum, no BurstAction collision,
//      interrupt drop behavior, and biped/biped_rabbit animation binding.
//   2. TntExplosive: Minecraft-style gravity fall, ominous pulsing white telegraph,
//      heavy/high-drag/high-friction knockback by BOTH players without early death,
//      charge-scaled detonation cratering terrain & hurting BOTH players (friendly fire),
//      and bit-for-bit rollback snapshot round-trip.
//   3. PullPointEntity arc streak visibility upgrade.
public class BlockCombatTntExplosiveTests(ITestOutputHelper output)
{
    private const float Dt = Simulation.FixedDt;

    private static ChunkMap FlatArena(int width = 50, int airRows = 14, int solidRows = 8)
    {
        var rows = new List<string>(airRows + solidRows);
        for (int y = 0; y < airRows; y++) rows.Add(new string('O', width));
        for (int y = 0; y < solidRows; y++) rows.Add(new string('X', width));
        return SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);
    }

    private static float StandY(int airRows = 14)
        => airRows * Chunk.TileSize - PlayerCharacter.Radius - MovementConfig.Current.FoldHoverOffset;

    private static int SolidCount(ChunkMap c, int gtx0, int gtx1, int gty0, int gty1)
    {
        int n = 0;
        for (int gtx = gtx0; gtx <= gtx1; gtx++)
        for (int gty = gty0; gty <= gty1; gty++)
            if (c.GetCellState(gtx, gty) == TileState.Solid) n++;
        return n;
    }

    [Fact]
    public void RmbThenLmb_InOpenAir_ChargesInHands_ReleasesWithNoPhantomSlash()
    {
        var terrain = FlatArena();
        var start   = new Vector2(200f, StandY());
        var sim     = new Simulation(terrain, start);
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

        var aimAir = sim.Player.Body.Position + new Vector2(95f, -35f);
        float meterBefore = sim.Player.Abilities.Meters.BuildMove;

        // Hold plain RMB for 3 frames with cursor in open air.
        for (int f = 0; f < 3; f++)
            sim.Step(new PlayerInput { RightClick = true, MouseWorldPosition = aimAir });
        Assert.Equal("BlockPaintAction", sim.Player.CurrentActionName);

        // Press & hold LMB for 36 frames (~0.6s): must enter TntSummonAction, show hand telegraph,
        // NOT spawn during startup (< 8f), accumulate charge, and drain build meter.
        bool sawTelegraph = false;
        int  earlySpawned = 0;
        for (int f = 0; f < 36; f++)
        {
            sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir });
            Assert.Equal("TntSummonAction", sim.Player.CurrentActionName);
            if (f < 7 && sim.Entities.OfType<TntExplosive>().Any()) earlySpawned++;

            var t = new TelegraphList();
            sim.Player.CurrentAction.Telegraph(t, sim.Player.Body, sim.Player.CurrentActionVars);
            if (t.Count > 0) sawTelegraph = true;
        }

        Assert.Equal(0, earlySpawned);
        Assert.True(sawTelegraph, "Charging TNT should draw the explosive in the player's hands.");
        Assert.True(sim.Player.CurrentActionVars.ChargeTime > 0.35f,
                    $"Expected charge buildup, got {sim.Player.CurrentActionVars.ChargeTime:F3}");
        Assert.True(sim.Player.Abilities.Meters.BuildMove < meterBefore - TntSummonAction.BaseMeterCost * 0.5f,
                    "Summoning and charging TNT should spend build meter.");

        // Release LMB (and RMB): enters Release variant, spawns live TntExplosive after ReleaseSpawn frames,
        // and never fires a phantom slash/stab afterwards.
        bool sawReleaseVariant = false;
        bool sawPhantomAttack  = false;
        TntExplosive? spawned  = null;
        for (int f = 0; f < 35; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = aimAir });
            if (sim.Player.CurrentAction is TntSummonAction a
                && a.AnimationVariant(sim.Player.CurrentActionVars) == "Release")
                sawReleaseVariant = true;
            if (sim.Player.CurrentAction is SlashLikeAction or StabAction or PulseAction)
                sawPhantomAttack = true;
            spawned ??= sim.Entities.OfType<TntExplosive>().FirstOrDefault();
        }

        Assert.True(sawReleaseVariant, "Releasing TNT should enter the dedicated Release animation variant.");
        Assert.False(sawPhantomAttack, "Releasing LMB after TNT must not trigger a phantom slash/stab/pulse.");
        Assert.NotNull(spawned);
        Assert.True(spawned.Charge > 0.35f, $"Spawned TNT should carry accumulated charge, got {spawned.Charge:F3}");
    }

    [Fact]
    public void RmbThenLmb_WithCursorInSolid_DoesNotSummonTnt()
    {
        var terrain = FlatArena();
        var start   = new Vector2(200f, StandY());
        var sim     = new Simulation(terrain, start);
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

        // Aim squarely inside the solid floor (row 15).
        var inSolid = new Vector2(200f + 22f, 15.5f * Chunk.TileSize);
        Assert.Equal(TileState.Solid, terrain.GetCellState((int)MathF.Floor(inSolid.X / Chunk.TileSize),
                                                           (int)MathF.Floor(inSolid.Y / Chunk.TileSize)));

        for (int f = 0; f < 4; f++)
            sim.Step(new PlayerInput { RightClick = true, MouseWorldPosition = inSolid });
        for (int f = 0; f < 15; f++)
        {
            sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = inSolid });
            Assert.NotEqual("TntSummonAction", sim.Player.CurrentActionName);
        }
        Assert.Empty(sim.Entities.OfType<TntExplosive>());
    }

    [Fact]
    public void RmbThenLmb_AutoReleasesAtMaxChargeTime()
    {
        var terrain = FlatArena();
        var start   = new Vector2(200f, StandY());
        var sim     = new Simulation(terrain, start);
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

        var aimAir = sim.Player.Body.Position + new Vector2(120f, -20f);
        for (int f = 0; f < 3; f++)
            sim.Step(new PlayerInput { RightClick = true, MouseWorldPosition = aimAir });

        TntExplosive? spawned = null;
        int spawnFrame = -1;
        // Keep holding LMB past MaxChargeSeconds (60f): must auto-release on its own.
        for (int f = 0; f < 85; f++)
        {
            sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir });
            if (spawned == null)
            {
                spawned = sim.Entities.OfType<TntExplosive>().FirstOrDefault();
                if (spawned != null) spawnFrame = f;
            }
        }

        Assert.NotNull(spawned);
        Assert.True(spawnFrame >= 60, $"Expected auto-release after ~60f hold, spawned at f={spawnFrame}");
        Assert.True(spawned.Charge >= 0.95f, $"Auto-released TNT should be fully charged, got {spawned.Charge:F3}");
    }

    [Fact]
    public void AntiSpam_TapTakesStartupAndRelease_AndEmptyMeterBlocksSummon()
    {
        var terrain = FlatArena();
        var start   = new Vector2(200f, StandY());
        var sim     = new Simulation(terrain, start);
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

        var aimAir = sim.Player.Body.Position + new Vector2(80f, -20f);

        // Quick 1-frame LMB tap after RMB: must STILL take startup + release frames before spawning.
        for (int f = 0; f < 2; f++)
            sim.Step(new PlayerInput { RightClick = true, MouseWorldPosition = aimAir });
        sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir });
        Assert.Equal("TntSummonAction", sim.Player.CurrentActionName);

        int spawnStep = -1;
        for (int f = 1; f < 25; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = aimAir });
            if (spawnStep < 0 && sim.Entities.OfType<TntExplosive>().Any()) spawnStep = f;
        }
        Assert.True(spawnStep >= 10, $"Quick tap must still respect startup + release spawn delay (spawned at +{spawnStep}f)");

        // Drain build meter below BaseMeterCost -> summon must be refused.
        sim.Player.Abilities.Meters.BuildMove = TntSummonAction.BaseMeterCost - 5f;
        sim.Player.Abilities.Meters.EruptMove = 0f;
        sim.Player.Abilities.Meters.Build     = 0f;
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput { MouseWorldPosition = aimAir });
        for (int f = 0; f < 2; f++)
            sim.Step(new PlayerInput { RightClick = true, MouseWorldPosition = aimAir });
        sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir });
        Assert.NotEqual("TntSummonAction", sim.Player.CurrentActionName);
    }

    [Fact]
    public void ReleaseMomentum_ReflectsMousePositionAndDistance()
    {
        var bodyPos = new Vector2(200f, 100f);
        var velRightFar  = TntSummonAction.ComputeReleaseVelocity(bodyPos, Vector2.Zero, bodyPos + new Vector2(140f, 0f), 1);
        var velRightNear = TntSummonAction.ComputeReleaseVelocity(bodyPos, Vector2.Zero, bodyPos + new Vector2(10f, 0f), 1);
        var velLeftFar   = TntSummonAction.ComputeReleaseVelocity(bodyPos, Vector2.Zero, bodyPos + new Vector2(-140f, 0f), -1);

        Assert.True(velRightFar.X > velRightNear.X + 60f, $"Far aim ({velRightFar.X:F1}) should toss faster than near aim ({velRightNear.X:F1})");
        Assert.True(velLeftFar.X < -100f, $"Left aim should toss left ({velLeftFar.X:F1})");
        Assert.True(velRightFar.Length() <= TntSummonAction.MaxTossSpeed + 35f, "Toss momentum should remain modest.");
    }

    [Fact]
    public void BurstAction_LmbThenRmb_StillWorksWithoutCollidingWithTnt()
    {
        var terrain = FlatArena();
        var start   = new Vector2(200f, StandY());
        var sim     = new Simulation(terrain, start);
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

        var aimAir = sim.Player.Body.Position + new Vector2(90f, -15f);
        // LMB held first (5 frames) -> RMB press = BurstAction, NEVER TntSummonAction.
        for (int f = 0; f < 5; f++)
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aimAir });

        bool sawBurst = false;
        bool sawTnt   = false;
        for (int f = 0; f < 15; f++)
        {
            sim.Step(new PlayerInput { LeftClick = true, RightClick = true, MouseWorldPosition = aimAir });
            if (sim.Player.CurrentActionName == "BurstAction") sawBurst = true;
            if (sim.Player.CurrentActionName == "TntSummonAction") sawTnt = true;
        }
        Assert.True(sawBurst, "LMB -> RMB must still fire BurstAction.");
        Assert.False(sawTnt, "LMB -> RMB must never trigger TntSummonAction.");
    }

    [Fact]
    public void LiveTnt_FallsUnderGravity_RestsOnFloor_AndPulsesWhiteUntilDetonation()
    {
        var terrain = FlatArena();
        var sim     = new Simulation(terrain, new Vector2(60f, StandY()));
        float floorY = 14 * Chunk.TileSize;

        var tnt = new TntExplosive(new Vector2(280f, floorY - 60f), Vector2.Zero, sim.HitIds.Next(), charge: 0.5f);
        sim.SpawnEntity(tnt);

        float startY = tnt.Body.Position.Y;
        float maxWhiteAlphaSeen = 0f;
        bool  restedOnFloor = false;

        int fuseFrames = (int)MathF.Ceiling(TntExplosive.DefaultFuseSeconds / Dt);
        for (int f = 0; f < fuseFrames + 10; f++)
        {
            sim.Step(new PlayerInput());
            if (!tnt.IsDead && !tnt.Detonated)
            {
                if (tnt.Body.Position.Y > floorY - TntExplosive.HalfSize - 2f
                    && MathF.Abs(tnt.Body.Velocity.Y) < 5f)
                    restedOnFloor = true;

                var tl = new TelegraphList();
                tnt.Telegraph(tl);
                for (int i = 0; i < tl.Count; i++)
                {
                    var c = tl[i].Color;
                    if (c.R > 235 && c.G > 235 && c.B > 235)
                        maxWhiteAlphaSeen = MathF.Max(maxWhiteAlphaSeen, c.A / 255f);
                }
            }
        }

        Assert.True(tnt.Body.Position.Y > startY + 30f, "TNT should fall under gravity.");
        Assert.True(restedOnFloor, "TNT should land and rest on solid terrain before exploding.");
        Assert.True(maxWhiteAlphaSeen > 0.85f, $"TNT should pulse bright white ominously (max={maxWhiteAlphaSeen:F2}).");
        Assert.True(tnt.Detonated && tnt.IsDead, "TNT should detonate and despawn when fuse expires.");
    }

    [Fact]
    public void LiveTnt_BothPlayersCanHitItAroundWeakly_WithHighDragAndNoEarlyDeath()
    {
        var terrain = FlatArena();
        float y = StandY();
        var sim = new Simulation(terrain, new Vector2(180f, y));
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(240f, y));
        for (int f = 0; f < 10; f++) sim.Step(new PlayerInput(), new PlayerInput());

        // Spawn TNT in mid-air between P1 (left) and P2 (right), and a comparison Player target.
        var tntPos = new Vector2(204f, y - 4f);
        var tnt    = new TntExplosive(tntPos, Vector2.Zero, sim.HitIds.Next(), charge: 0.5f);
        sim.SpawnEntity(tnt);

        // 1. P1 slashes right -> hits TNT right without killing it!
        var p1AimRight = sim.Player.Body.Position + new Vector2(60f, -2f);
        float maxRightVx = 0f;
        for (int f = 0; f < 18; f++)
        {
            bool click = f >= 1 && f <= 2;
            sim.Step(new PlayerInput { LeftClick = click, MouseWorldPosition = p1AimRight }, new PlayerInput());
            maxRightVx = MathF.Max(maxRightVx, tnt.Body.Velocity.X);
        }
        output.WriteLine($"After P1 slash: tnt maxRightVx={maxRightVx:F1}, hp={tnt.Health:F1}, hits={tnt.HitGeneration}");
        Assert.True(tnt.HitGeneration >= 1, "P1's attack should connect with the live TNT.");
        Assert.True(maxRightVx > 20f, $"P1 should be able to knock TNT right (got vx={maxRightVx:F1}).");
        Assert.True(maxRightVx < 140f, $"Heavy TNT should only move weakly from a slash (got vx={maxRightVx:F1}).");
        Assert.False(tnt.IsDead, "Hitting live TNT must NOT kill or despawn it early.");

        // Wait a few frames so high friction/air drag slows it rapidly.
        for (int f = 0; f < 15; f++) sim.Step(new PlayerInput(), new PlayerInput());
        Assert.True(MathF.Abs(tnt.Body.Velocity.X) < maxRightVx * 0.35f,
                    $"High friction/drag should brake TNT quickly (still {tnt.Body.Velocity.X:F1} px/s).");

        // 2. Now park TNT in front of P2 and have P2 slash LEFT -> P2 can hit it back!
        tnt.Body.Position = p2.Body.Position + new Vector2(-24f, -4f);
        tnt.Body.Velocity = Vector2.Zero;
        int hitsBeforeP2  = tnt.HitGeneration;
        var p2AimLeft     = p2.Body.Position + new Vector2(-60f, -2f);
        float minLeftVx   = 0f;
        for (int f = 0; f < 18; f++)
        {
            bool click = f >= 1 && f <= 2;
            sim.Step(new PlayerInput(), new PlayerInput { Left = f == 0, LeftClick = click, MouseWorldPosition = p2AimLeft });
            minLeftVx = MathF.Min(minLeftVx, tnt.Body.Velocity.X);
        }
        output.WriteLine($"After P2 slash: tnt minLeftVx={minLeftVx:F1}, hits={tnt.HitGeneration}");
        Assert.True(tnt.HitGeneration > hitsBeforeP2, "P2's attack should ALSO connect with the live TNT.");
        Assert.True(minLeftVx < -20f, $"P2 should be able to knock TNT back left (got vx={minLeftVx:F1}).");
        Assert.False(tnt.IsDead, "P2's attack must not kill live TNT early.");

        // 3. Direct mass comparison: identical impulse hits TNT much weaker than a Player.
        var heavyImpulse = new Hitbox(tnt.Body.Bounds, sim.HitIds.Next(), 1.0f,
                                      new Vector2(600f, 0f), Faction.Player1, sim.Player.Id);
        var dvTnt    = HitResolver.Resolve(in heavyImpulse, tnt.Mass, Vector2.Zero).TargetDeltaV.Length();
        var dvPlayer = HitResolver.Resolve(in heavyImpulse, sim.Player.Mass, Vector2.Zero).TargetDeltaV.Length();
        Assert.True(tnt.Mass > sim.Player.Mass * 2f, "TNT effective mass must be significantly higher than players.");
        Assert.True(dvTnt < dvPlayer * 0.5f, $"TNT Δv ({dvTnt:F1}) must be much smaller than player Δv ({dvPlayer:F1}).");
    }

    [Fact]
    public void Detonation_HurtsBothPlayers_CratersTerrain_AndScalesWithCharge()
    {
        (float p1Dmg, float p2Dmg, int tilesRemoved) RunBlast(float charge)
        {
            var terrain = FlatArena();
            float y = StandY();
            var sim = new Simulation(terrain, new Vector2(220f, y));
            var (p2, _) = sim.AddSecondaryPlayer(new Vector2(280f, y));
            for (int f = 0; f < 10; f++) sim.Step(new PlayerInput(), new PlayerInput());

            int solidBefore = SolidCount(terrain, 10, 40, 10, 21);
            var tnt = new TntExplosive(new Vector2(250f, y - 4f), Vector2.Zero, sim.HitIds.Next(),
                                       charge: charge, ownerId: sim.Player.Id, fuseSeconds: 0.25f);
            sim.SpawnEntity(tnt);

            for (int f = 0; f < 30; f++) sim.Step(new PlayerInput(), new PlayerInput());

            int solidAfter = SolidCount(terrain, 10, 40, 10, 21);
            return (sim.Player.Combat.DamageTaken, p2.Combat.DamageTaken, solidBefore - solidAfter);
        }

        var uncharged = RunBlast(0f);
        var charged   = RunBlast(1f);

        output.WriteLine($"Uncharged: p1Dmg={uncharged.p1Dmg:F2}, p2Dmg={uncharged.p2Dmg:F2}, crater={uncharged.tilesRemoved}");
        output.WriteLine($"Charged:   p1Dmg={charged.p1Dmg:F2}, p2Dmg={charged.p2Dmg:F2}, crater={charged.tilesRemoved}");

        // Friendly fire / self-damage enabled: BOTH summoner (P1) and opponent (P2) are hurt!
        Assert.True(uncharged.p1Dmg >= 1.2f, $"Summoner (P1) must be hurt by TNT blast (got {uncharged.p1Dmg:F2}).");
        Assert.True(uncharged.p2Dmg >= 1.2f, $"Opponent (P2) must be hurt by TNT blast (got {uncharged.p2Dmg:F2}).");
        Assert.True(uncharged.tilesRemoved >= 12, $"TNT should carve a substantial crater (removed {uncharged.tilesRemoved}).");

        // Charged TNT is markedly stronger in both body damage and crater size.
        Assert.True(charged.p1Dmg > uncharged.p1Dmg * 1.4f, "Full-charge TNT should deal much more damage to P1.");
        Assert.True(charged.p2Dmg > uncharged.p2Dmg * 1.4f, "Full-charge TNT should deal much more damage to P2.");
        Assert.True(charged.tilesRemoved > uncharged.tilesRemoved * 1.5f,
                    $"Full-charge TNT crater ({charged.tilesRemoved}) should be much larger than uncharged ({uncharged.tilesRemoved}).");
    }

    [Fact]
    public void InterruptDuringCharge_DropsLiveTntAfterStartup_CancelsDuringEarlyStartup()
    {
        // Case A: Hit during early creation startup (< 8f) -> cancels cleanly, nothing spawned.
        {
            var terrain = FlatArena();
            var sim = new Simulation(terrain, new Vector2(200f, StandY()));
            for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());
            var aimAir = sim.Player.Body.Position + new Vector2(80f, -20f);

            for (int f = 0; f < 2; f++)
                sim.Step(new PlayerInput { RightClick = true, MouseWorldPosition = aimAir });
            for (int f = 0; f < 3; f++)
                sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir });
            Assert.Equal("TntSummonAction", sim.Player.CurrentActionName);

            // Simulate a flinch hit interrupting early startup.
            var hit = new Hitbox(sim.Player.Body.Bounds, sim.HitIds.Next(), 0.5f,
                                 new Vector2(-250f, -50f), Faction.Player2, EntityId.None);
            sim.Player.OnHit(in hit, new Hurtbox(sim.Player.Body.Bounds, Faction.Player1, sim.Player.Id));
            sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir });

            Assert.NotEqual("TntSummonAction", sim.Player.CurrentActionName);
            Assert.Empty(sim.Entities.OfType<TntExplosive>());
        }

        // Case B: Hit mid-charge (>= 8f) -> drops the live formed TNT at the player's hands!
        {
            var terrain = FlatArena();
            var sim = new Simulation(terrain, new Vector2(200f, StandY()));
            for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());
            var aimAir = sim.Player.Body.Position + new Vector2(80f, -20f);

            for (int f = 0; f < 2; f++)
                sim.Step(new PlayerInput { RightClick = true, MouseWorldPosition = aimAir });
            for (int f = 0; f < 25; f++)
                sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir });
            Assert.Equal("TntSummonAction", sim.Player.CurrentActionName);

            var hit = new Hitbox(sim.Player.Body.Bounds, sim.HitIds.Next(), 0.5f,
                                 new Vector2(-250f, -50f), Faction.Player2, EntityId.None);
            sim.Player.OnHit(in hit, new Hurtbox(sim.Player.Body.Bounds, Faction.Player1, sim.Player.Id));
            sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir });

            Assert.NotEqual("TntSummonAction", sim.Player.CurrentActionName);
            var dropped = Assert.Single(sim.Entities.OfType<TntExplosive>());
            Assert.True(dropped.Charge > 0.1f, $"Dropped TNT should retain accumulated charge ({dropped.Charge:F3}).");
        }
    }

    [Fact]
    public void SnapshotRoundTrip_TntChargeReleaseAndDetonation_ReproducesBitForBit()
    {
        static string Probe(Simulation s)
        {
            var sb = new StringBuilder();
            var p = s.Player;
            sb.Append($"P|{BitConverter.SingleToInt32Bits(p.Body.Position.X)},{BitConverter.SingleToInt32Bits(p.Body.Position.Y)}")
              .Append($"|{p.CurrentActionName}|c={BitConverter.SingleToInt32Bits(p.CurrentActionVars.ChargeTime)}")
              .Append($"|r={p.CurrentActionVars.TntReleased}|s={p.CurrentActionVars.TntSpawned}|hp={BitConverter.SingleToInt32Bits(p.Health)}\n");
            foreach (var e in s.Entities)
            {
                sb.Append($"E{e.Id}:{e.Kind}|{BitConverter.SingleToInt32Bits(e.Body.Position.X)},{BitConverter.SingleToInt32Bits(e.Body.Position.Y)}")
                  .Append($";{BitConverter.SingleToInt32Bits(e.Body.Velocity.X)},{BitConverter.SingleToInt32Bits(e.Body.Velocity.Y)}");
                if (e is TntExplosive t)
                    sb.Append($"|age={BitConverter.SingleToInt32Bits(t.FuseElapsed)}|chg={BitConverter.SingleToInt32Bits(t.Charge)}|det={t.Detonated}");
                sb.Append('\n');
            }
            sb.Append($"Solid={SolidCount(s.Chunks, 10, 40, 10, 21)}\n");
            return sb.ToString();
        }

        var terrain = FlatArena();
        var start   = new Vector2(200f, StandY());
        var sim     = new Simulation(terrain, start);
        var aimAir  = start + new Vector2(90f, -25f);

        PlayerInput InputAt(int f)
        {
            if (f < 8) return new PlayerInput { MouseWorldPosition = aimAir };
            if (f < 11) return new PlayerInput { RightClick = true, MouseWorldPosition = aimAir };
            if (f < 36) return new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir };
            return new PlayerInput { MouseWorldPosition = aimAir };
        }

        // Snapshot mid-charge (f=24), run through release + full fuse + crater detonation (f=240),
        // then restore and verify exact bit-for-bit replay!
        const int SnapFrame = 24;
        const int EndFrame  = 240;

        for (int f = 0; f < SnapFrame; f++) sim.Step(InputAt(f));
        Assert.Equal("TntSummonAction", sim.Player.CurrentActionName);

        var snap = sim.Snapshot();
        var liveTrace = new List<string>();
        bool liveSawTnt = false;
        for (int f = SnapFrame; f < EndFrame; f++)
        {
            sim.Step(InputAt(f));
            if (sim.Entities.OfType<TntExplosive>().Any()) liveSawTnt = true;
            liveTrace.Add(Probe(sim));
        }
        Assert.True(liveSawTnt, "Live run must spawn a TntExplosive.");

        sim.Restore(snap);
        var replayTrace = new List<string>();
        for (int f = SnapFrame; f < EndFrame; f++)
        {
            sim.Step(InputAt(f));
            replayTrace.Add(Probe(sim));
        }

        for (int i = 0; i < liveTrace.Count; i++)
            Assert.Equal(liveTrace[i], replayTrace[i]);

        // Also test rehydrating a live TntExplosive that has since detonated and despawned!
        var sim2 = new Simulation(FlatArena(), start);
        var liveTnt = new TntExplosive(new Vector2(260f, start.Y - 20f), new Vector2(55f, -10f),
                                       sim2.HitIds.Next(), charge: 0.75f, ownerId: sim2.Player.Id, fuseSeconds: 0.35f);
        sim2.SpawnEntity(liveTnt);
        for (int f = 0; f < 5; f++) sim2.Step(new PlayerInput());
        var snapLive = sim2.Snapshot();

        var liveTrace2 = new List<string>();
        for (int f = 0; f < 40; f++) { sim2.Step(new PlayerInput()); liveTrace2.Add(Probe(sim2)); }
        Assert.Empty(sim2.Entities.OfType<TntExplosive>()); // detonated & despawned

        sim2.Restore(snapLive);
        Assert.Single(sim2.Entities.OfType<TntExplosive>()); // rehydrated!
        for (int f = 0; f < 40; f++)
        {
            sim2.Step(new PlayerInput());
            Assert.Equal(liveTrace2[f], Probe(sim2));
        }
    }

    [Theory]
    [InlineData("biped")]
    [InlineData("biped_rabbit")]
    public void TntAnimations_BindCreationAndReleaseOnBothRigs(string rig)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "SkeletonStates", rig))) dir = dir.Parent;
        Assert.NotNull(dir);

        var clips = AnimationStore.LoadAll(Path.Combine(dir.FullName, "SkeletonStates", rig));
        Assert.Contains(clips, c => c.Type == "TntSummonAction");
        Assert.Contains(clips, c => c.Type == "TntSummonAction.Release");

        var anim = new CharacterAnimator(SkeletonExamples.Load(rig), Game1.SkeletonScale, clips);

        // Phase 1: Creation/Charge
        anim.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "TntSummonAction", Dt,
            actionTime: 0.3f, actionProgress: 0.45f, actionVariant: null,
            hasAim: true, aimDir: Vector2.Normalize(new Vector2(1f, -0.3f))));
        Assert.True(anim.State.ActionWeight > 0f, $"[{rig}] TntSummonAction charge overlay must bind.");

        // Phase 2: Release
        anim.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "TntSummonAction", Dt,
            actionTime: 0.05f, actionProgress: 0.3f, actionVariant: "Release",
            hasAim: true, aimDir: Vector2.Normalize(new Vector2(1f, -0.3f))));
        Assert.True(anim.State.ActionWeight > 0f, $"[{rig}] TntSummonAction.Release overlay must bind.");
    }

    [Fact]
    public void PullArcStreak_IsLongerHighContrastAndEmitsTrajectoryBeads()
    {
        var cfg = MovementConfig.Current;
        bool prevPeel = cfg.BlockPeelEnabled;
        bool prevAuto = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled = true;
        cfg.GrabAutoThrowOnBreakout = true;
        try
        {
            Assert.True(PullPointEntity.ArcPreviewFrames >= 18,
                        $"Expected extended arc preview frames (>=18), got {PullPointEntity.ArcPreviewFrames}");

            var terrain = FlatArena(width: 24, airRows: 6, solidRows: 6);
            float floorY = 6 * Chunk.TileSize;
            var start = new Vector2(4 * Chunk.TileSize, floorY - PlayerCharacter.Radius - cfg.FoldHoverOffset);
            var sim   = new Simulation(terrain, start);
            for (int f = 0; f < 10; f++) sim.Step(new PlayerInput());

            var onFloor = new Vector2(5.5f * Chunk.TileSize, 6.5f * Chunk.TileSize);
            var pullDir = Vector2.Normalize(new Vector2(1.4f, -1f));
            for (int f = 0; f < 10; f++)
                sim.Step(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onFloor });

            float maxFringeAlpha = 0f, maxCoreAlpha = 0f, maxCoreWidth = 0f;
            int beadCount = 0, ringCount = 0;
            var p = onFloor;
            for (int f = 0; f < 30; f++)
            {
                p += pullDir * 2.5f;
                sim.Step(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
                var pt = sim.Entities.OfType<PullPointEntity>().FirstOrDefault(e => !e.IsDead && e.PeelCount > 0 && e.PeelStrain > 0.05f);
                if (pt == null) continue;

                var t = new TelegraphList();
                pt.Telegraph(t);
                int fringeStart = pt.PeelCount;
                int coreStart   = pt.PeelCount + PullPointEntity.ArcPreviewFrames;
                for (int k = 0; k < PullPointEntity.ArcPreviewFrames; k++)
                {
                    maxFringeAlpha = MathF.Max(maxFringeAlpha, t[fringeStart + k].Color.A / 255f);
                    maxCoreAlpha   = MathF.Max(maxCoreAlpha,   t[coreStart   + k].Color.A / 255f);
                    maxCoreWidth   = MathF.Max(maxCoreWidth,   t[coreStart   + k].Thickness);
                }
                for (int i = 0; i < t.Count; i++)
                {
                    if (t[i].Kind == TelegraphKind.RotatedRect) beadCount++;
                    if (t[i].Kind == TelegraphKind.Ring)        ringCount++;
                }
                break;
            }

            output.WriteLine($"Arc visibility: fringeA={maxFringeAlpha:F2}, coreA={maxCoreAlpha:F2}, coreW={maxCoreWidth:F2}, beads={beadCount}, rings={ringCount}");
            Assert.True(maxFringeAlpha >= 0.55f, $"Dark backing fringe should be strongly legible (>=0.55), got {maxFringeAlpha:F2}");
            Assert.True(maxCoreAlpha   >= 0.75f, $"Core arc streak should be vivid (>=0.75), got {maxCoreAlpha:F2}");
            Assert.True(maxCoreWidth   >= 2.4f,  $"Core arc streak should be easily visible width (>=2.4px), got {maxCoreWidth:F2}");
            Assert.True(beadCount      >= 4,     $"Expected spaced trajectory beads along arc, got {beadCount}");
            Assert.True(ringCount      >= 2,     $"Expected leading tip aim ring, got {ringCount}");
        }
        finally
        {
            cfg.BlockPeelEnabled = prevPeel;
            cfg.GrabAutoThrowOnBreakout = prevAuto;
        }
    }
}
