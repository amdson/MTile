using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Post-throw clod self-harm ("following the initial throw, clods should hurt self"):
//   - A held/tracking clod never arms and never hurts its holder, even when dragged across
//     the holder's body or detonating on an enemy right beside the holder.
//   - A freshly thrown clod stays unarmed during the initial throw (passing cleanly through
//     its thrower on a swipe across the body), then arms once ballistic for SelfHarmMinAge
//     and clear of the thrower's body.
//   - Once armed, contacting the thrower or bursting on adjacent terrain hurts and shoves
//     the thrower, while keeping co-op teammates untouched and round-tripping through
//     snapshot/restore deterministically.
public class BlockClodSelfDamageTests(ITestOutputHelper output)
{
    private const float Dt = Simulation.FixedDt;

    private static ChunkMap OpenFloor() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static ChunkMap WallRoom() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOXOOOOO
        OOOOOOOOOOOOOOXOOOOO
        OOOOOOOOOOOOOOXOOOOO
        OOOOOOOOOOOOOOXOOOOO
        OOOOOOOOOOOOOOXOOOOO
        OOOOOOOOOOOOOOXOOOOO
        XXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static ChunkMap FloatingBlock() => SimTerrain.FromAscii(@"
        OOOOXOOOOOOO
        OOOOOOOOOOOO
        OOOOOOOOOOOO
        XXXXXXXXXXXX
        XXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static ChunkMap FloatingBlockAbovePlayer() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOXOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static ChunkMap HeldAcrossTerrain() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOXOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static void WithGrabConfig(bool peelEnabled, bool autoThrow, Action run)
    {
        var cfg      = MovementConfig.Current;
        bool prevP   = cfg.BlockPeelEnabled;
        bool prevA   = cfg.GrabAutoThrowOnBreakout;
        cfg.BlockPeelEnabled        = peelEnabled;
        cfg.GrabAutoThrowOnBreakout = autoThrow;
        try { run(); }
        finally
        {
            cfg.BlockPeelEnabled        = prevP;
            cfg.GrabAutoThrowOnBreakout = prevA;
        }
    }

    // 1. Clod thrown straight up clears thrower, arms in flight, falls back down, bursts on
    //    thrower, and deals both self-damage and knockback.
    [Fact]
    public void ClodGrab_ThrownStraightUp_ClearsAndFallsBack_DealsSelfDamageAndKnockback()
    {
        float floorTop = 6f * Chunk.TileSize;
        var start      = new Vector2(10f * Chunk.TileSize, floorTop - SimRunner.StandRest);
        var sim        = new Simulation(OpenFloor(), start);
        for (int f = 0; f < 10; f++) sim.Step(default);

        var p        = sim.Player;
        float hpInit = p.Health;

        // Spawn overlapping the upper body and launch straight up: must NOT trigger on the
        // way out, must arm once clear, and must burst on the thrower when it falls back.
        var clod = LobbedAreaProjectile.MakeAutoThrown(
            p.Body.Position + new Vector2(0f, -6f),
            new Vector2(0f, -320f),
            blocks: 5,
            tileType: TileType.Dirt,
            hitId: sim.HitIds.Next(),
            owner: p.Faction,
            throwerId: p.Id);
        sim.SpawnEntity(clod);

        int armedFrame = -1, hurtFrame = -1, burstFrame = -1;
        float knockbackMag = 0f;
        bool hitstunOnHit  = false;
        for (int f = 0; f < 120; f++)
        {
            sim.Step(default);
            if (f < 5)
            {
                Assert.False(clod.SelfHarmArmed, $"clod should not arm during initial throw (f{f})");
                Assert.Equal(hpInit, p.Health);
            }
            if (armedFrame < 0 && clod.SelfHarmArmed) armedFrame = f;
            if (burstFrame < 0 && clod.Detonated)     burstFrame = f;
            if (hurtFrame  < 0 && p.Combat.DamageTaken > 0f)
            {
                hurtFrame = f;
                var c     = p.Combat;
                var vel   = c.HoldingBody ? c.HeldVelocity : p.Body.Velocity;
                knockbackMag = vel.Length();
                hitstunOnHit = c.HitstunActive;
            }
        }

        output.WriteLine($"armed=f{armedFrame} burst=f{burstFrame} hurt=f{hurtFrame} hp={hpInit:F2}->{p.Health:F2} kb={knockbackMag:F1} hitstun={hitstunOnHit}");
        Assert.True(armedFrame > 0, "clod should arm once clear of the thrower");
        Assert.True(burstFrame > armedFrame, "clod should burst after falling back onto the thrower");
        Assert.True(hurtFrame >= armedFrame, "thrower should take self-damage when the armed clod hits");
        Assert.True(p.Health < hpInit, $"expected self-damage (hp {hpInit:F2} -> {p.Health:F2})");
        Assert.True(knockbackMag > 40f, $"expected knockback on self-hit (|v|={knockbackMag:F1})");
        Assert.True(hitstunOnHit, "self-hit should apply hitstun");
    }

    // 2. Clod thrown straight through thrower during initial swipe (both carry-and-swipe and
    //    direct auto-throw across the body) still passes cleanly without hurting the thrower.
    [Fact]
    public void ClodGrab_SwipedThroughThrower_PassesCleanlyWithoutSelfDamage()
    {
        // (a) Carry-and-swipe path matching BlockThrowTests.ThrownClod_PassesThroughItsOwnThrower,
        //     aimed directly across the thrower's torso height.
        WithGrabConfig(peelEnabled: true, autoThrow: false, () =>
        {
            var onBlock = new Vector2(4 * Chunk.TileSize + Chunk.TileSize / 2f, Chunk.TileSize / 2f);
            var pullTo  = onBlock + new Vector2(48f, 0f);
            var start   = new Vector2(4 * Chunk.TileSize + Chunk.TileSize / 2f, 2 * Chunk.TileSize + Chunk.TileSize / 2f);
            var hold    = start + new Vector2(28f, -10f);

            var script = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onBlock })
                .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onBlock })
                .For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = pullTo })
                .For(20, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = hold });
            var p = hold;
            for (int i = 0; i < 8; i++)
            {
                p += new Vector2(-300f * Dt, 0f);
                script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = p });
            }
            script.Forever(new PlayerInput { MouseWorldPosition = p });

            float selfDamage = 0f;
            bool sawRight = false, sawLeftBallistic = false;
            SimRunner.RunMulti(new SimConfigMulti
                {
                    Terrain = FloatingBlock(),
                    Frames  = 100,
                    Dt      = Dt,
                    Gravity = new Vector2(0f, 600f),
                    Players = new[] { new SimPlayer { StartPosition = start, Script = script } },
                },
                onFrameEntities: (f, ps, es) =>
                {
                    selfDamage = MathF.Max(selfDamage, ps[0].Combat.DamageTaken);
                    foreach (var e in es)
                    {
                        if (e is not LobbedAreaProjectile ball) continue;
                        if (ball.Body.Position.X > ps[0].Body.Position.X + 4f) sawRight = true;
                        if (!ball.Tracking && ball.Body.Position.X < ps[0].Body.Position.X - 10f) sawLeftBallistic = true;
                    }
                });

            output.WriteLine($"swipe-through: sawRight={sawRight} sawLeftBallistic={sawLeftBallistic} selfDamage={selfDamage:F2}");
            Assert.True(sawRight && sawLeftBallistic, "the clod should traverse from right of P1 to ballistic flight left of P1");
            Assert.Equal(0f, selfDamage);
        });

        // (b) Direct auto-thrown clod launched right beside P1 horizontally straight through P1's torso.
        {
            float floorTop = 6f * Chunk.TileSize;
            var start      = new Vector2(14f * Chunk.TileSize, floorTop - SimRunner.StandRest);
            var sim        = new Simulation(OpenFloor(), start);
            for (int f = 0; f < 10; f++) sim.Step(default);

            var p = sim.Player;
            var clod = LobbedAreaProjectile.MakeAutoThrown(
                p.Body.Position + new Vector2(12f, 0f),
                new Vector2(-360f, 0f),
                blocks: 5,
                tileType: TileType.Dirt,
                hitId: sim.HitIds.Next(),
                owner: p.Faction,
                throwerId: p.Id);
            sim.SpawnEntity(clod);

            bool passedLeft = false, armedAfterExit = false;
            for (int f = 0; f < 40; f++)
            {
                sim.Step(default);
                if (clod.Body.Position.X < p.Body.Bounds.Left - 12f) passedLeft = true;
                if (passedLeft && clod.SelfHarmArmed) armedAfterExit = true;
            }

            output.WriteLine($"auto-through: passedLeft={passedLeft} armedAfterExit={armedAfterExit} dmg={p.Combat.DamageTaken:F2}");
            Assert.True(passedLeft, "clod should pass cleanly through the thrower during the initial throw");
            Assert.True(armedAfterExit, "clod should arm once clear on the far side");
            Assert.Equal(0f, p.Combat.DamageTaken);
            Assert.Equal(p.MaxHealth, p.Health);
        }
    }

    // 3. Held/tracking clod never arms and does not hurt its holder, even when dragged directly
    //    across the holder's body or detonating on an enemy standing right next to the holder.
    [Fact]
    public void ClodGrab_HeldAcrossBodyAndBurstOnAdjacentEnemy_DoesNotHurtHolder()
    {
        WithGrabConfig(peelEnabled: true, autoThrow: false, () =>
        {
            float floorTop = 6f * Chunk.TileSize;
            var holderPos  = new Vector2(11f * Chunk.TileSize, floorTop - SimRunner.StandRest);
            // Standing 18 px left of holder so the clod's 10 px core blast overlaps BOTH bodies.
            var enemyPos   = holderPos + new Vector2(-18f, 0f);
            var onBlock    = new Vector2(14 * Chunk.TileSize + Chunk.TileSize * 0.5f,
                                         2 * Chunk.TileSize + Chunk.TileSize * 0.5f);
            var pullTo     = onBlock + new Vector2(42f, 0f);

            // (a) Drag across and hold right on top of the holder's body for well past SelfHarmMinAge.
            var carryScript = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onBlock })
                .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onBlock })
                .For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = pullTo })
                .For(25, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = holderPos })
                .For(20, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = holderPos + new Vector2(-30f, 0f) })
                .For(20, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = holderPos + new Vector2(30f, 0f) });

            int heldFrames = 0;
            bool armedWhileHeld = false, detonatedWhileHeld = false;
            float holderDmgCarry = 0f;
            SimRunner.RunMulti(new SimConfigMulti
                {
                    Terrain = HeldAcrossTerrain(),
                    Frames  = 100,
                    Dt      = Dt,
                    Gravity = new Vector2(0f, 600f),
                    Players = new[] { new SimPlayer { StartPosition = holderPos, Script = carryScript } },
                },
                onFrameEntities: (f, ps, es) =>
                {
                    holderDmgCarry = MathF.Max(holderDmgCarry, ps[0].Combat.DamageTaken);
                    foreach (var e in es)
                    {
                        if (e is not LobbedAreaProjectile b) continue;
                        if (b.Tracking && ps[0].CurrentActionVars.OrbHeld)
                        {
                            heldFrames++;
                            if (b.SelfHarmArmed) armedWhileHeld = true;
                        }
                        if (b.Detonated) detonatedWhileHeld = true;
                    }
                });

            output.WriteLine($"held-carry: heldFrames={heldFrames} armedWhileHeld={armedWhileHeld} detonated={detonatedWhileHeld} dmg={holderDmgCarry:F2}");
            Assert.True(heldFrames >= 40, $"clod should remain held across body sweep (heldFrames={heldFrames})");
            Assert.False(armedWhileHeld, "a held/tracking clod must never arm self-harm");
            Assert.False(detonatedWhileHeld, "dragging a held clod across holder must not detonate it");
            Assert.Equal(0f, holderDmgCarry);

            // (b) Drag held clod across holder straight into an enemy right beside holder:
            //     enemy takes burst damage while holder stays completely unharmed.
            var smashScript = new InputScript()
                .For(10, new PlayerInput { MouseWorldPosition = onBlock })
                .For(15, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onBlock })
                .For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = pullTo })
                .For(40, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = enemyPos });

            int burstFrame = -1;
            float holderHp = 0f, holderMax = 0f, enemyHp = 0f, enemyMax = 0f;
            SimRunner.RunMulti(new SimConfigMulti
                {
                    Terrain = HeldAcrossTerrain(),
                    Frames  = 75,
                    Dt      = Dt,
                    Gravity = new Vector2(0f, 600f),
                    Players = new[]
                    {
                        new SimPlayer { StartPosition = holderPos, Script = smashScript },
                        new SimPlayer { StartPosition = enemyPos,  Faction = Faction.Player2 },
                    },
                },
                onFrameEntities: (f, ps, es) =>
                {
                    holderHp  = ps[0].Health;
                    holderMax = ps[0].MaxHealth;
                    enemyHp   = ps[1].Health;
                    enemyMax  = ps[1].MaxHealth;
                    foreach (var e in es)
                        if (e is LobbedAreaProjectile b && b.Detonated && burstFrame < 0)
                            burstFrame = f;
                });

            output.WriteLine($"held-enemy-burst: burst=f{burstFrame} holderHp={holderHp:F2}/{holderMax:F2} enemyHp={enemyHp:F2}/{enemyMax:F2}");
            Assert.True(burstFrame > 0, "held clod should burst on the adjacent enemy");
            Assert.True(enemyHp < enemyMax, "adjacent enemy should take burst damage");
            Assert.Equal(holderMax, holderHp);
        });
    }

    // 4. Armed clod bursting on floor OR wall right beside thrower (without direct body
    //    contact) still hurts thrower via its detonation core hitbox.
    [Fact]
    public void ClodGrab_ArmedBurstOnAdjacentFloorOrWall_HurtsThrower()
    {
        // (a) Floor burst beside thrower: 4-block clod (DrawRadius ~7.2 px, core half-size 10 px)
        //     drops vertically at x = p.X + 13.5 px (left edge > p.Bounds.Right so it misses
        //     P1 in mid-air and hits the floor at y = floorTop - 7.2, whose core box overlaps P1).
        {
            float floorTop = 6f * Chunk.TileSize;
            var start      = new Vector2(10f * Chunk.TileSize, floorTop - SimRunner.StandRest);
            var sim        = new Simulation(OpenFloor(), start);
            for (int f = 0; f < 10; f++) sim.Step(default);

            var p = sim.Player;
            var clod = LobbedAreaProjectile.MakeAutoThrown(
                new Vector2(p.Body.Position.X + 13.5f, 20f),
                new Vector2(0f, -180f),
                blocks: 4,
                tileType: TileType.Dirt,
                hitId: sim.HitIds.Next(),
                owner: p.Faction,
                throwerId: p.Id);
            sim.SpawnEntity(clod);

            float burstY = float.NaN;
            bool armed   = false;
            for (int f = 0; f < 100; f++)
            {
                sim.Step(default);
                if (clod.SelfHarmArmed) armed = true;
                if (clod.Detonated && float.IsNaN(burstY)) burstY = clod.Body.Position.Y;
            }

            output.WriteLine($"floor-blast: armed={armed} burstY={burstY:F1} playerBottom={p.Body.Bounds.Bottom:F1} hp={p.Health:F2}/{p.MaxHealth:F2}");
            Assert.True(armed, "clod should arm before hitting the floor");
            Assert.False(float.IsNaN(burstY), "clod should detonate on the floor");
            Assert.True(burstY > p.Body.Bounds.Bottom, $"expected floor contact below player body (burstY={burstY:F1} vs bottom={p.Body.Bounds.Bottom:F1})");
            Assert.True(p.Health < p.MaxHealth, "armed clod bursting on floor beside thrower should hurt thrower");
        }

        // (b) Wall burst beside thrower: 2-block clod (DrawRadius ~5.09 px, core half-size 10 px)
        //     falls along a wall face at col 14 (x = 154) and touches the wall at x ~148.9
        //     (clear of P1's right edge ~141.5, while the core blast extends to ~138.9 overlapping P1).
        {
            float floorTop = 6f * Chunk.TileSize;
            float wallX    = 14f * Chunk.TileSize;
            var start      = new Vector2(wallX - 17.5f, floorTop - SimRunner.StandRest);
            var sim        = new Simulation(WallRoom(), start);
            for (int f = 0; f < 10; f++) sim.Step(default);

            var p = sim.Player;
            var clod = LobbedAreaProjectile.MakeAutoThrown(
                new Vector2(wallX - 7.0f, -15f),
                new Vector2(4.5f, 0f),
                blocks: 2,
                tileType: TileType.Dirt,
                hitId: sim.HitIds.Next(),
                owner: p.Faction,
                throwerId: p.Id);
            sim.SpawnEntity(clod);

            float burstX = float.NaN;
            bool armed   = false;
            for (int f = 0; f < 80; f++)
            {
                sim.Step(default);
                if (clod.SelfHarmArmed) armed = true;
                if (clod.Detonated && float.IsNaN(burstX)) burstX = clod.Body.Position.X;
            }

            output.WriteLine($"wall-blast: armed={armed} burstX={burstX:F1} playerRight={p.Body.Bounds.Right:F1} wallX={wallX:F1} hp={p.Health:F2}/{p.MaxHealth:F2}");
            Assert.True(armed, "clod should arm before hitting the wall");
            Assert.False(float.IsNaN(burstX), "clod should detonate on the wall");
            Assert.True(burstX > p.Body.Bounds.Right + 4f, $"expected wall contact clear of player body (burstX={burstX:F1} vs right={p.Body.Bounds.Right:F1})");
            Assert.True(p.Health < p.MaxHealth, "armed clod bursting on wall beside thrower should hurt thrower");
        }
    }

    // 5. Co-op partner (P2 when Coop = true) is still NOT hurt by P1's armed clod (neither
    //    body sensor nor detonation blast), while P1's own armed clod still hurts P1.
    [Fact]
    public void ClodGrab_CoopPartner_NotHurtByThrowersArmedClod()
    {
        float floorTop = 6f * Chunk.TileSize;
        var p1Start    = new Vector2(8f * Chunk.TileSize,  floorTop - SimRunner.StandRest);
        var p2Start    = new Vector2(15f * Chunk.TileSize, floorTop - SimRunner.StandRest);
        var stage      = new Stage
        {
            Name        = "clod-self-coop",
            Terrain     = OpenFloor,
            PlayerSpawn = p1Start,
            Coop        = true,
            Populate    = _ => { },
        };
        var sim      = new Simulation(new GameConfig { SpawnSecondPlayer = false }, stage);
        var (p2, _)  = sim.AddSecondaryPlayer(p2Start);
        var p1       = sim.Player;

        for (int f = 0; f < 10; f++) sim.Step(default, default);

        // (a) Armed clod belonging to P1 drops straight through P2 and explodes at P2's feet:
        //     P2 must take ZERO damage.
        var ontoPartner = LobbedAreaProjectile.MakeAutoThrown(
            p2.Body.Position + new Vector2(0f, -90f),
            Vector2.Zero,
            blocks: 5,
            tileType: TileType.Dirt,
            hitId: sim.HitIds.Next(),
            owner: p1.Faction,
            throwerId: p1.Id);
        sim.SpawnEntity(ontoPartner);

        bool partnerClodArmed = false, partnerClodDetonated = false;
        for (int f = 0; f < 90; f++)
        {
            sim.Step(default, default);
            if (ontoPartner.SelfHarmArmed) partnerClodArmed = true;
            if (ontoPartner.Detonated)     partnerClodDetonated = true;
        }

        output.WriteLine($"coop-partner: armed={partnerClodArmed} detonated={partnerClodDetonated} p2Hp={p2.Health:F2}/{p2.MaxHealth:F2}");
        Assert.True(partnerClodArmed, "P1's clod should arm once clear of P1");
        Assert.True(partnerClodDetonated, "P1's clod should pass through P2 and detonate on the floor");
        Assert.Equal(p2.MaxHealth, p2.Health);
        Assert.Equal(0f, p2.Combat.DamageTaken);

        // (b) In the same Co-op session, P1's armed clod falling back on P1 DOES hurt P1.
        var ontoSelf = LobbedAreaProjectile.MakeAutoThrown(
            p1.Body.Position + new Vector2(0f, -6f),
            new Vector2(0f, -300f),
            blocks: 5,
            tileType: TileType.Dirt,
            hitId: sim.HitIds.Next(),
            owner: p1.Faction,
            throwerId: p1.Id);
        sim.SpawnEntity(ontoSelf);

        for (int f = 0; f < 120; f++) sim.Step(default, default);

        output.WriteLine($"coop-self: p1Hp={p1.Health:F2}/{p1.MaxHealth:F2} p2Hp={p2.Health:F2}/{p2.MaxHealth:F2}");
        Assert.True(p1.Health < p1.MaxHealth, "P1's armed clod should still hurt P1 in Co-op");
        Assert.Equal(p2.MaxHealth, p2.Health);
    }

    // 6. Snapshot/restore round-trip preserves ThrowerId and SelfHarmArmed across both
    //    unarmed and armed states — including full EntityFactory.Rehydrate after despawn —
    //    and reproduces the resulting self-damage bit for bit.
    [Fact]
    public void ClodGrab_SnapshotRestore_PreservesThrowerIdAndSelfHarmArmed()
    {
        float floorTop = 6f * Chunk.TileSize;
        var start      = new Vector2(10f * Chunk.TileSize, floorTop - SimRunner.StandRest);
        var sim        = new Simulation(OpenFloor(), start);
        for (int f = 0; f < 10; f++) sim.Step(default);

        var p = sim.Player;
        var clod = LobbedAreaProjectile.MakeAutoThrown(
            p.Body.Position + new Vector2(0f, -6f),
            new Vector2(0f, -320f),
            blocks: 5,
            tileType: TileType.Dirt,
            hitId: sim.HitIds.Next(),
            owner: p.Faction,
            throwerId: p.Id);
        sim.SpawnEntity(clod);

        // Snapshot A: early flight (unarmed).
        for (int f = 0; f < 3; f++) sim.Step(default);
        Assert.Equal(p.Id, clod.ThrowerId);
        Assert.False(clod.SelfHarmArmed);
        var snapUnarmed = sim.Snapshot();

        // Advance until armed -> Snapshot B (armed, still rising/falling well clear of hit).
        int framesBetween = 0;
        while (!clod.SelfHarmArmed && framesBetween < 30)
        {
            sim.Step(default);
            framesBetween++;
        }
        Assert.True(clod.SelfHarmArmed, "clod should arm during upward flight");
        Assert.Equal(p.Id, clod.ThrowerId);
        var snapArmed = sim.Snapshot();

        // Run to completion so the clod lands on P1 and is swept dead.
        const int tailFrames = 95;
        for (int f = 0; f < tailFrames; f++) sim.Step(default);

        float liveHp       = p.Health;
        float liveDmg      = p.Combat.DamageTaken;
        ulong liveChecksum = sim.Checksum();
        Assert.True(liveDmg > 0f, "live run should deal self-damage");
        bool anyClodLeft = false;
        foreach (var e in sim.Entities) if (e is LobbedAreaProjectile) anyClodLeft = true;
        Assert.False(anyClodLeft, "clod should be swept dead before rehydrate test");

        // Restore armed snapshot (rehydrates the despawned clod via EntityFactory.Rehydrate).
        sim.Restore(snapArmed);
        LobbedAreaProjectile rehydratedArmed = null;
        foreach (var e in sim.Entities)
            if (e is LobbedAreaProjectile b) rehydratedArmed = b;
        Assert.NotNull(rehydratedArmed);
        Assert.Equal(p.Id, rehydratedArmed.ThrowerId);
        Assert.True(rehydratedArmed.SelfHarmArmed);

        for (int f = 0; f < tailFrames; f++) sim.Step(default);
        Assert.Equal(liveHp,       p.Health);
        Assert.Equal(liveDmg,      p.Combat.DamageTaken);
        Assert.Equal(liveChecksum, sim.Checksum());

        // Restore unarmed snapshot and replay across the arming transition through impact.
        sim.Restore(snapUnarmed);
        LobbedAreaProjectile rehydratedUnarmed = null;
        foreach (var e in sim.Entities)
            if (e is LobbedAreaProjectile b) rehydratedUnarmed = b;
        Assert.NotNull(rehydratedUnarmed);
        Assert.Equal(p.Id, rehydratedUnarmed.ThrowerId);
        Assert.False(rehydratedUnarmed.SelfHarmArmed);

        for (int f = 0; f < framesBetween + tailFrames; f++) sim.Step(default);
        Assert.Equal(liveHp,       p.Health);
        Assert.Equal(liveDmg,      p.Combat.DamageTaken);
        Assert.Equal(liveChecksum, sim.Checksum());
        output.WriteLine($"snapshot round-trip matched: hp={liveHp:F2} dmg={liveDmg:F2} checksum=0x{liveChecksum:X16}");
    }

    // 7. End-to-end BlockGrabAction -> PullPointEntity -> MakeAutoThrown straight up:
    //    verifies thrower identity propagates through the live peel pipeline (and survives a
    //    mid-peel snapshot/restore), then falls back down and hurts the thrower.
    [Fact]
    public void ClodGrab_EndToEndPeelAutoThrowUp_FallsBackAndHurtsThrower()
    {
        WithGrabConfig(peelEnabled: true, autoThrow: true, () =>
        {
            float floorTop = 6f * Chunk.TileSize;
            float colX     = 10 * Chunk.TileSize + Chunk.TileSize * 0.5f;
            var start      = new Vector2(colX, floorTop - SimRunner.StandRest);
            var onBlock    = new Vector2(colX, 1 * Chunk.TileSize + Chunk.TileSize * 0.5f);

            var sim = new Simulation(FloatingBlockAbovePlayer(), start);
            var p   = sim.Player;

            PlayerInput InputAt(int f)
            {
                if (f < 10) return new PlayerInput { MouseWorldPosition = onBlock };
                if (f < 25) return new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onBlock };
                if (f < 40) return new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = onBlock + new Vector2(0f, -6f * (f - 24)) };
                return new PlayerInput { MouseWorldPosition = onBlock + new Vector2(0f, -96f) };
            }

            // Step into active paint/peel, verify PullPointEntity.ThrowerId survives snapshot/restore.
            for (int f = 0; f < 22; f++) sim.Step(InputAt(f));
            PullPointEntity point = null;
            foreach (var e in sim.Entities)
                if (e is PullPointEntity pt) point = pt;
            Assert.NotNull(point);
            Assert.Equal(p.Id, point.ThrowerId);

            var midPeelSnap = sim.Snapshot();
            sim.Step(InputAt(22));
            sim.Restore(midPeelSnap);

            PullPointEntity restoredPoint = null;
            foreach (var e in sim.Entities)
                if (e is PullPointEntity pt) restoredPoint = pt;
            Assert.NotNull(restoredPoint);
            Assert.Equal(p.Id, restoredPoint.ThrowerId);

            // Continue the upward yank through break-out, flight, arming, and self-impact.
            bool sawClod = false, sawArmed = false;
            EntityId observedThrower = EntityId.None;
            for (int f = 22; f < 200; f++)
            {
                sim.Step(InputAt(f));
                foreach (var e in sim.Entities)
                {
                    if (e is not LobbedAreaProjectile b) continue;
                    sawClod         = true;
                    observedThrower = b.ThrowerId;
                    if (b.SelfHarmArmed) sawArmed = true;
                }
            }

            output.WriteLine($"e2e-peel-up: sawClod={sawClod} thrower={observedThrower} (p={p.Id}) armed={sawArmed} hp={p.Health:F2}/{p.MaxHealth:F2}");
            Assert.True(sawClod, "upward peel should break out and auto-throw the block");
            Assert.Equal(p.Id, observedThrower);
            Assert.True(sawArmed, "auto-thrown clod should arm once clear of thrower");
            Assert.True(p.Health < p.MaxHealth, "clod thrown straight up should fall back and hurt thrower");
        });
    }
}
