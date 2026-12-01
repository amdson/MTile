using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// Tutorial gate props (Plans/TUTORIAL_PLAN.md §3-4, parcel B) on a real Simulation over a
// small ascii room: door shut until its channel fires then open for good, crystals on one
// channel need all of them, crystal filters, momentary plate, checkpoint, exit, and a
// snapshot/restore (in place and via rehydration) mid-open.
public class TutorialGateTests
{
    private const float Ts = Chunk.TileSize;
    private const int FloorRow = 10;
    private const int DoorX = 20, DoorY = 6, DoorW = 1, DoorH = 4;

    private static ChunkMap Room() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXXXXXXXX
        XXXXXXXXXXXXXXXXXXXXXXXXXXXXXX");

    // Player standing on the floor at tile column 5.
    private static readonly Vector2 Spawn = new(5.5f * Ts, FloorRow * Ts - PlayerCharacter.Radius);

    private static Simulation Build(Action<Simulation> populate) => new(Room(), Spawn, populate);

    private static void Run(Simulation sim, int frames)
    {
        for (int i = 0; i < frames; i++) sim.Step(default(PlayerInput));
    }

    private static bool DoorCellsSolid(Simulation sim)
    {
        for (int y = DoorY; y < DoorY + DoorH; y++)
            if (sim.Chunks.GetCellState(DoorX, y) != TileState.Solid
                || sim.Chunks.GetCellType(DoorX, y) != TileType.Hardened) return false;
        return true;
    }

    private static bool DoorCellsEmpty(Simulation sim)
    {
        for (int y = DoorY; y < DoorY + DoorH; y++)
            if (sim.Chunks.GetCellState(DoorX, y) != TileState.Empty) return false;
        return true;
    }

    private static int OpenFrames => DoorH * TutorialDoor.RowFrames + 4;

    // A player-faction attacker: publishes one hitbox over its target on the next Step.
    private sealed class Hitter : Entity
    {
        private Entity _target;
        private float _body, _stun, _launch;

        public Hitter() : base(new PhysicsBody(Polygon.CreateRegular(1f, 4), new Vector2(-500f, -500f)), 1f)
        {
            Rooted = true; GravityScale = 0f; Faction = Faction.Player1;
        }

        public void Strike(Entity target, float bodyDamage = 0.3f, float stun = 0f, float launch = 0f)
        { _target = target; _body = bodyDamage; _stun = stun; _launch = launch; }

        public override void PublishHurtboxes(HurtboxWorld world) { }

        public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
        {
            if (_target == null) return;
            hitboxes.Publish(new Hitbox(_target.Body.Bounds, spawner.HitIds.Next(), _body, new Vector2(10f, 0f),
                                        Faction.Player1, Id, targets: HitTargets.EntitiesOnly,
                                        bodyDamage: _body, stunSeconds: _stun, launchDecay: _launch));
            _target = null;
        }
    }

    [Fact]
    public void Door_SolidUntilChannelFires_ThenClearsAndStaysClear()
    {
        TutorialCrystal crystal = null; Hitter hitter = null;
        var sim = Build(s =>
        {
            s.SpawnEntity(TutorialDoor.Create(DoorX, DoorY, DoorW, DoorH, channel: 1));
            s.SpawnEntity(crystal = TutorialCrystal.Create(12, 5, channel: 1));
            s.SpawnEntity(hitter = new Hitter());
        });

        Run(sim, 30);
        Assert.True(DoorCellsSolid(sim), "a shut door's cells are Hardened");
        // Unbreakable while shut: damage written to it is wiped.
        sim.Chunks.DamageCell(DoorX, DoorY, 5f);
        Run(sim, 2);
        Assert.Equal(0f, sim.Chunks.Damage.Get(DoorX, DoorY));

        hitter.Strike(crystal);
        Run(sim, 2);
        Assert.True(crystal.Lit);
        Run(sim, OpenFrames);
        Assert.True(DoorCellsEmpty(sim), "an opened door clears its cells");
        Run(sim, 120);
        Assert.True(DoorCellsEmpty(sim), "an opened door stays open");
    }

    [Fact]
    public void TwoCrystals_OnOneChannel_NeedBoth()
    {
        TutorialCrystal a = null, b = null; Hitter hitter = null;
        var sim = Build(s =>
        {
            s.SpawnEntity(TutorialDoor.Create(DoorX, DoorY, DoorW, DoorH, channel: 3));
            s.SpawnEntity(a = TutorialCrystal.Create(10, 5, channel: 3));
            s.SpawnEntity(b = TutorialCrystal.Create(14, 5, channel: 3));
            s.SpawnEntity(hitter = new Hitter());
        });

        Run(sim, 2);
        hitter.Strike(a);
        Run(sim, OpenFrames + 20);
        Assert.True(a.Lit);
        Assert.False(b.Lit);
        Assert.True(DoorCellsSolid(sim), "one of two crystals lit: door stays shut");

        hitter.Strike(b);
        Run(sim, OpenFrames + 2);
        Assert.True(DoorCellsEmpty(sim));
    }

    [Fact]
    public void FilteredCrystal_IgnoresHitsBelowItsFilter()
    {
        TutorialCrystal dmg = null, stun = null, launch = null; Hitter hitter = null;
        var sim = Build(s =>
        {
            s.SpawnEntity(dmg    = TutorialCrystal.Create(8, 5, channel: 1, minBodyDamage: 0.6f));
            s.SpawnEntity(stun   = TutorialCrystal.Create(12, 5, channel: 2, requireStun: true));
            s.SpawnEntity(launch = TutorialCrystal.Create(16, 5, channel: 3, requireLaunch: true));
            s.SpawnEntity(hitter = new Hitter());
        });

        hitter.Strike(dmg, bodyDamage: 0.3f);
        Run(sim, 1);
        Assert.False(dmg.Lit);
        Assert.True(dmg.ClankFlash > 0, "a filtered-out hit clanks");
        hitter.Strike(dmg, bodyDamage: 0.7f);
        Run(sim, 1);
        Assert.True(dmg.Lit);

        hitter.Strike(stun, bodyDamage: 1f);
        Run(sim, 1);
        Assert.False(stun.Lit);
        hitter.Strike(stun, bodyDamage: 0.2f, stun: 0.5f);
        Run(sim, 1);
        Assert.True(stun.Lit);

        hitter.Strike(launch, bodyDamage: 1f);
        Run(sim, 1);
        Assert.False(launch.Lit);
        hitter.Strike(launch, bodyDamage: 0.2f, launch: 0.5f);
        Run(sim, 1);
        Assert.True(launch.Lit);

        // Never knocked around, never killed.
        Run(sim, 30);
        foreach (var c in new[] { dmg, stun, launch })
        {
            Assert.False(c.IsDead);
            Assert.Equal(Vector2.Zero, c.Body.Velocity);
        }
        Assert.Equal(new Vector2(8.5f * Ts, 5.5f * Ts), dmg.Body.Position);
    }

    [Fact]
    public void Plate_FiresWhileABlockSitsOnIt_AndStopsWhenCleared()
    {
        TutorialPlate plate = null;
        var sim = Build(s =>
        {
            s.SpawnEntity(plate = TutorialPlate.Create(14, FloorRow, channel: 1));
            s.SpawnEntity(TutorialDoor.Create(DoorX, DoorY, DoorW, DoorH, channel: 1));
        });
        Run(sim, 3);
        Assert.False(plate.Pressed);

        sim.Chunks.EditorSetCell(14, FloorRow - 1, TileState.Solid, TileType.Stone);
        Run(sim, 2);
        Assert.True(plate.Pressed);

        sim.Chunks.BreakCell(14, FloorRow - 1);
        Run(sim, 2);
        Assert.False(plate.Pressed, "a plate is momentary");
        // ...but the door it opened latched.
        Run(sim, OpenFrames);
        Assert.True(DoorCellsEmpty(sim));
    }

    [Fact]
    public void Plate_FiresUnderAStandingPlayer()
    {
        TutorialPlate under = null, away = null;
        var sim = Build(s =>
        {
            s.SpawnEntity(under = TutorialPlate.Create(5, FloorRow, channel: 1));
            s.SpawnEntity(away  = TutorialPlate.Create(15, FloorRow, channel: 2));
        });
        Run(sim, 30);
        Assert.True(under.Pressed);
        Assert.False(away.Pressed);
    }

    [Fact]
    public void Checkpoint_MovesTheRespawnPoint_Once()
    {
        var home = new Vector2(100f, 50f);
        TutorialCheckpoint here = null, far = null;
        var sim = Build(s =>
        {
            s.SpawnEntity(here = TutorialCheckpoint.Create(3, 6, 5, 4, home));
            s.SpawnEntity(far  = TutorialCheckpoint.Create(25, 6, 3, 4));
        });
        Assert.Equal(Spawn, sim.RespawnPoint);
        Run(sim, 3);
        Assert.True(here.Used);
        Assert.False(far.Used);
        Assert.Equal(home, sim.RespawnPoint);
    }

    [Fact]
    public void Exit_RaisesStageExitOnce()
    {
        TutorialExit exit = null;
        var sim = Build(s => s.SpawnEntity(exit = TutorialExit.Create(3, 6, 5, 4)));
        int fired = 0;
        sim.OnStageExit += () => fired++;
        Run(sim, 60);
        Assert.Equal(1, fired);
        Assert.True(exit.Fired);
    }

    // Snapshot mid-open, then (a) replay in place and (b) kill every prop, let the sim
    // sweep them, restore (which rehydrates them through TutorialGateFactory) and replay:
    // both must reproduce the original checksum trace.
    [Fact]
    public void SnapshotRestore_MidOpen_ReproducesChecksum()
    {
        TutorialCrystal crystal = null; Hitter hitter = null;
        var sim = Build(s =>
        {
            s.SpawnEntity(TutorialDoor.Create(DoorX, DoorY, DoorW, DoorH, channel: 1));
            s.SpawnEntity(crystal = TutorialCrystal.Create(12, 5, channel: 1, minBodyDamage: 0.1f));
            s.SpawnEntity(TutorialPlate.Create(9, FloorRow, channel: 2));
            s.SpawnEntity(TutorialCheckpoint.Create(25, 6, 3, 4));
            s.SpawnEntity(TutorialExit.Create(27, 6, 2, 4));
            s.SpawnEntity(hitter = new Hitter());
        });
        Run(sim, 5);
        hitter.Strike(crystal);
        Run(sim, 2 + TutorialDoor.RowFrames * 2);   // mid-open: some rows cleared, not all
        var door = sim.Entities.OfType<TutorialDoor>().Single();
        Assert.True(door.Opened && !door.FullyOpen);

        var snap = sim.Snapshot();
        var trace = Trace(sim, 60);
        Assert.True(DoorCellsEmpty(sim));

        sim.Restore(snap);
        Assert.Equal(trace, Trace(sim, 60));

        sim.Restore(snap);
        foreach (var e in sim.Entities.Where(TutorialGates.IsGate)) e.Health = 0f;
        Run(sim, 1);
        Assert.Empty(sim.Entities.Where(TutorialGates.IsGate));
        sim.Restore(snap);
        var kinds = sim.Entities.Where(TutorialGates.IsGate).Select(e => e.GetType()).ToList();
        Assert.Equal(5, kinds.Count);
        Assert.Contains(typeof(TutorialDoor), kinds);
        Assert.Contains(typeof(TutorialCrystal), kinds);
        Assert.True(sim.Entities.OfType<TutorialCrystal>().Single().Lit);
        Assert.Equal(trace, Trace(sim, 60));
    }

    private static List<ulong> Trace(Simulation sim, int frames)
    {
        var l = new List<ulong>();
        for (int i = 0; i < frames; i++) { sim.Step(default(PlayerInput)); l.Add(sim.Checksum()); }
        return l;
    }
}
