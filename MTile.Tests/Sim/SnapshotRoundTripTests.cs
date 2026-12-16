using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// Roadmap goal 4 stage 7 — the determinism gate. Drives a full Simulation forward,
// snapshots it mid-run, lets it keep running, then restores the snapshot and re-runs
// the identical inputs. If Snapshot/Restore captures every bit of simulation state
// (players, FSMs, entities incl. spawned-after-snapshot ones, combat dedupe, moving
// platforms, hit-id + id counters), the post-restore replay must reproduce the live
// run frame-for-frame. Any divergence — a missed field, a stale soft-contact ref, a
// mis-rehydrated entity — shows up as a trace mismatch.
public class SnapshotRoundTripTests(ITestOutputHelper output)
{
    // Compact, exact-float signature of everything observable in the sim each frame.
    private static string Probe(Simulation sim)
    {
        var sb = new StringBuilder();
        void P(PlayerCharacter p)
        {
            var b = p.Body;
            sb.Append($"P{p.Id}|{Bits(b.Position.X)},{Bits(b.Position.Y)};{Bits(b.Velocity.X)},{Bits(b.Velocity.Y)}|")
              .Append($"{p.CurrentStateName}/{p.CurrentActionName}|hp{Bits(p.Health)}|f{p.Frame}|cons{b.Constraints.Count}\n");
        }
        P(sim.Player);
        foreach (var (sp, _) in sim.SecondaryPlayers) P(sp);
        foreach (var e in sim.Entities)
        {
            var b = e.Body;
            sb.Append($"E{e.Id}:{e.Kind}|{Bits(b.Position.X)},{Bits(b.Position.Y)};{Bits(b.Velocity.X)},{Bits(b.Velocity.Y)}|hp{Bits(e.Health)}\n");
        }
        AppendTerrain(sim.Chunks, sb);
        return sb.ToString();
    }

    // Terrain signature: solid/sprouting cell map over a window, plus live sprout
    // nodes (cell + exact age) and damaged-cell HP. Catches any divergence in the
    // dense grid, the sprout graph, or the per-cell HP store after a restore.
    private static void AppendTerrain(ChunkMap chunks, StringBuilder sb)
    {
        for (int gty = -2; gty <= 6; gty++)
        {
            sb.Append("T");
            for (int gtx = -2; gtx <= 10; gtx++)
                sb.Append((int)chunks.GetCellState(gtx, gty));
            sb.Append('\n');
        }
        foreach (var s in chunks.ActiveSprouts)
            sb.Append($"S{s.Gtx},{s.Gty}:{s.Type}|age{Bits(s.Age)}\n");
        var dmg = new List<string>();
        foreach (var d in chunks.Damage.Damaged) dmg.Add($"{d.Key.gtx},{d.Key.gty}={Bits(d.Value)}");
        dmg.Sort();
        foreach (var d in dmg) sb.Append("D").Append(d).Append('\n');
    }

    // Raw bit pattern of a float so the comparison is exact (no formatting tolerance).
    private static int Bits(float f) => System.BitConverter.SingleToInt32Bits(f);

    private static ChunkMap Floor() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: -4, originTileY: 0);

    // crasher: a gravity-bound Ball that falls and chips the floor on impact, so the
    // terrain journal records deltas. Same-instance restores rewind those fine; the
    // cross-sim test passes crasher:false (a floating ball never hits the floor) since
    // a journal mark is instance-relative and can't carry terrain deltas to another sim.
    private static Simulation BuildSim(bool crasher = true)
    {
        // Player on the floor; a ball, a stalker that chases, and a turret that charges
        // and fires a bullet ~frame 36 — so an entity spawns *after* the snapshot frame,
        // exercising the drop-and-recreate path on restore.
        return new Simulation(Floor(), new Vector2(40f, 38f), g =>
        {
            g.SpawnEntity(crasher ? EntityFactory.Ball(new Vector2(90f, -40f))
                                  : EntityFactory.FloatingBall(new Vector2(90f, -40f)));
            g.SpawnEntity(EntityFactory.Stalker(new Vector2(150f, 38f)));
            g.SpawnEntity(EntityFactory.Turret(new Vector2(220f, 38f)));
        });
    }

    // Deterministic per-frame input: walk right the whole time, tap jump periodically.
    private static PlayerInput InputAt(int frame) => new()
    {
        Right = true,
        Space = frame % 20 < 3,   // brief jump press every 20 frames
    };

    [Fact]
    public void Snapshot_Then_Restore_ReproducesRunBitForBit()
    {
        const int K = 30;    // snapshot frame
        const int N = 120;   // total frames

        // ── Live run: step to K, snapshot, continue to N capturing the trace ──
        var live = BuildSim();
        for (int f = 0; f < K; f++) live.Step(InputAt(f));

        var snap = live.Snapshot();

        var liveTrace = new List<string>();
        for (int f = K; f < N; f++) { live.Step(InputAt(f)); liveTrace.Add(Probe(live)); }

        // ── Restore onto the SAME sim and re-run the identical inputs ──
        live.Restore(snap);
        var replayTrace = new List<string>();
        for (int f = K; f < N; f++) { live.Step(InputAt(f)); replayTrace.Add(Probe(live)); }

        // ── Compare frame-for-frame ──
        Assert.Equal(liveTrace.Count, replayTrace.Count);
        for (int i = 0; i < liveTrace.Count; i++)
        {
            if (liveTrace[i] != replayTrace[i])
            {
                output.WriteLine($"Divergence at replay frame {K + i}:");
                output.WriteLine("LIVE:\n"   + liveTrace[i]);
                output.WriteLine("REPLAY:\n" + replayTrace[i]);
            }
            Assert.Equal(liveTrace[i], replayTrace[i]);
        }

        output.WriteLine($"Round-trip identical across {liveTrace.Count} frames after restore@{K}.");
    }

    [Fact]
    public void Restore_To_FreshSnapshot_OnSecondSim_Matches()
    {
        // A snapshot taken on one sim restored onto a *separate* freshly-built sim
        // should also reproduce the original — proves the player/entity snapshot
        // carries no hidden dependence on the originating instance's transient object
        // identities. Uses crasher:false so terrain is never journaled (journal marks
        // are instance-relative and don't transfer across sims — that's same-instance
        // rollback's contract, covered by the other two tests).
        const int K = 45;
        const int N = 110;

        var a = BuildSim(crasher: false);
        for (int f = 0; f < K; f++) a.Step(InputAt(f));
        var snap = a.Snapshot();

        var aTrace = new List<string>();
        for (int f = K; f < N; f++) { a.Step(InputAt(f)); aTrace.Add(Probe(a)); }

        // Second sim: advance it to a different state first (so its transient lists
        // differ), then restore the snapshot from sim A and replay.
        var b = BuildSim(crasher: false);
        for (int f = 0; f < 10; f++) b.Step(InputAt(f));
        b.Restore(snap);
        var bTrace = new List<string>();
        for (int f = K; f < N; f++) { b.Step(InputAt(f)); bTrace.Add(Probe(b)); }

        for (int i = 0; i < aTrace.Count; i++)
        {
            if (aTrace[i] != bTrace[i])
            {
                output.WriteLine($"Divergence at replay frame {K + i}:");
                output.WriteLine("A:\n" + aTrace[i]);
                output.WriteLine("B:\n" + bTrace[i]);
            }
            Assert.Equal(aTrace[i], bTrace[i]);
        }
        output.WriteLine($"Cross-sim restore identical across {aTrace.Count} frames.");
    }

    [Fact]
    public void Snapshot_WithTerrainEdits_RoundTrips()
    {
        // Player stands still and drag-builds a row of Foam sprouts on the ground next
        // to it. Sprouts are requested (tile writes), grow, and finalize to Solid
        // (more tile writes) — all journaled — and the foam timers + sprout-graph ages
        // tick continuously. The build window straddles the snapshot frame, so the
        // journal has entries on both sides and the restore must rewind the
        // after-snapshot finalizes, rewind to the mid-grow sprout graph, and replay
        // identically.
        const int K = 18;    // snapshot mid-build (sprouts growing / just finalizing)
        const int N = 80;

        // Floor top is row 3 (see Floor()); the cursor sweeps just above it so the
        // drag-build targets open, ground-adjacent cells rather than the solid floor.
        float floorTopY = 3 * Chunk.TileSize;
        PlayerInput Build(int frame) => new()
        {
            // Drag-build held frames 8..36, cursor sweeping ground-adjacent cells.
            RightClick         = frame >= 8 && frame <= 36,
            MouseWorldPosition = new Vector2(24f + (frame - 8) * 2f, floorTopY - 8f),
            Num4               = frame == 8,   // select Foam once at the start
        };

        var live = BuildSim();
        for (int f = 0; f < K; f++) live.Step(Build(f));

        // Sanity: the build actually mutated terrain by the snapshot frame (otherwise
        // the round-trip would pass vacuously on untouched terrain).
        int solidAtK = CountSolid(live.Chunks);

        var snap = live.Snapshot();
        var liveTrace = new List<string>();
        for (int f = K; f < N; f++) { live.Step(Build(f)); liveTrace.Add(Probe(live)); }
        int solidAtEnd = CountSolid(live.Chunks);

        live.Restore(snap);
        var replayTrace = new List<string>();
        for (int f = K; f < N; f++) { live.Step(Build(f)); replayTrace.Add(Probe(live)); }

        Assert.True(solidAtEnd > solidAtK, $"Expected the build to add solid cells (K={solidAtK}, end={solidAtEnd})");
        for (int i = 0; i < liveTrace.Count; i++)
        {
            if (liveTrace[i] != replayTrace[i])
            {
                output.WriteLine($"Divergence at replay frame {K + i}:");
                output.WriteLine("LIVE:\n"   + liveTrace[i]);
                output.WriteLine("REPLAY:\n" + replayTrace[i]);
            }
            Assert.Equal(liveTrace[i], replayTrace[i]);
        }
        output.WriteLine($"Terrain round-trip identical across {liveTrace.Count} frames; solid {solidAtK}→{solidAtEnd}.");
    }

    [Fact]
    public void Snapshot_DuringPassiveStepOff_PreservesArmorCoyoteWindow()
    {
        // Walk passively off a 4-tile drop ledge while holding a Stab swipe, snapshot on
        // FallingState frame 2, then run live past the 5f coyote window so the live counter
        // advances (and lands). Restoring the snapshot must restore PassiveAirFrames == 2 so
        // releasing 2 frames later (total 4 <= 5) still latches grounded superarmor, while
        // replaying past 5 frames matches the ungrounded live run bit-for-bit.
        var ledge = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        float lipX  = 12f * Chunk.TileSize;
        float restY = 2f * Chunk.TileSize - PlayerCharacter.Radius;
        var sim = new Simulation(ledge, new Vector2(lipX - 20f, restY));
        var p   = sim.Player;

        for (int f = 0; f < 15; f++) sim.Step(new PlayerInput { Right = f == 0 });

        int fallFrames = 0;
        int holdFrames = 0;
        Vector2 swipeStart = p.Body.Position + new Vector2(20f, 0f);
        PlayerInput StepInput(bool release)
        {
            holdFrames++;
            return new PlayerInput
            {
                Right              = !release && holdFrames >= 12,
                LeftClick          = !release,
                MouseWorldPosition = holdFrames <= 1 ? swipeStart : p.Body.Position + new Vector2(85f, 0f),
            };
        }

        // Advance until FallingState frame 2 (after >= 18f hold so any release fires Stab).
        while (fallFrames < 2 && holdFrames < 90)
        {
            sim.Step(StepInput(release: false));
            if (p.CurrentState is FallingState) fallFrames++;
            else                                fallFrames = 0;
        }
        Assert.Equal(2, fallFrames);
        Assert.True(holdFrames >= 18, $"Expected >=18f swipe hold before lip (got {holdFrames}).");

        var snap = sim.Snapshot();
        int snapHold = holdFrames;

        // Live run: wait 5 more frames (total 7 > 5) then release -> ungrounded air stab.
        var liveTrace = new List<string>();
        bool liveGrounded = true;
        bool liveSawStab  = false;
        for (int i = 0; i < 20; i++)
        {
            sim.Step(StepInput(release: i >= 5));
            liveTrace.Add(Probe(sim));
            if (!liveSawStab && p.CurrentActionName == nameof(StabAction))
            {
                liveSawStab  = true;
                liveGrounded = p.CurrentActionVars.IsGrounded;
            }
        }
        Assert.True(liveSawStab, "Live run should enter StabAction.");
        Assert.False(liveGrounded, "Live release at 7 fall frames must be past coyote.");

        // Restore snapshot at fallFrames == 2 and release 2 frames later (total 4 <= 5) -> grounded!
        sim.Restore(snap);
        holdFrames = snapHold;
        bool restoredGrounded = false;
        bool restoredSawStab  = false;
        for (int i = 0; i < 10; i++)
        {
            sim.Step(StepInput(release: i >= 2));
            if (!restoredSawStab && p.CurrentActionName == nameof(StabAction))
            {
                restoredSawStab  = true;
                restoredGrounded = p.CurrentActionVars.IsGrounded;
            }
        }
        Assert.True(restoredSawStab, "Restored run should enter StabAction.");
        Assert.True(restoredGrounded, "Restoring at fall frame 2 and releasing at frame 4 must preserve coyote.");

        // Restore again and replay the exact live inputs -> bit-for-bit identical trace.
        sim.Restore(snap);
        holdFrames = snapHold;
        for (int i = 0; i < liveTrace.Count; i++)
        {
            sim.Step(StepInput(release: i >= 5));
            Assert.Equal(liveTrace[i], Probe(sim));
        }
    }

    [Fact]
    public void Restore_RehydratingDeadBullet_PreservesHitIdCounterAndChecksum()
    {
        // Regression for a real PvP desync on Arena: Turrets fire BulletProjectiles, a bullet
        // hits a wall/player and despawns, and a rollback restores a snapshot where that bullet
        // was still alive. EntityFactory.Rehydrate constructs BulletProjectile (whose ctor calls
        // hitIds.Next()); Simulation.Restore must restore _hitIds.Value AFTER rehydration so
        // the allocator and checksum stay bit-identical to a peer that never rolled back.
        var sim = new Simulation(Floor(), new Vector2(40f, 38f), g =>
        {
            // Bullet aimed straight down into the floor so it dies quickly after ArmDelay.
            g.SpawnEntity(new BulletProjectile(new Vector2(100f, 20f), new Vector2(0f, 380f), g.HitIds));
        });

        // Step once so the bullet is live in the world, then capture the snapshot.
        sim.Step(default);
        Assert.Contains(sim.Entities, e => e.Kind == EntityKind.Bullet);
        var snap = sim.Snapshot();
        ulong snapChecksum = sim.Checksum();

        // Advance until the bullet hits the floor, dies, and is swept from the world.
        var liveChecksums = new List<ulong>();
        var liveTrace     = new List<string>();
        bool bulletDied   = false;
        for (int f = 0; f < 40; f++)
        {
            sim.Step(default);
            liveChecksums.Add(sim.Checksum());
            liveTrace.Add(Probe(sim));
            if (!bulletDied && !System.Linq.Enumerable.Any(sim.Entities, e => e.Kind == EntityKind.Bullet))
                bulletDied = true;
        }
        Assert.True(bulletDied, "Test setup: bullet must die and despawn before restore.");

        // Restore the pre-death snapshot — forces EntityFactory.Rehydrate on the dead bullet.
        sim.Restore(snap);
        Assert.Equal(snapChecksum, sim.Checksum());

        for (int f = 0; f < liveChecksums.Count; f++)
        {
            sim.Step(default);
            Assert.Equal(liveChecksums[f], sim.Checksum());
            Assert.Equal(liveTrace[f], Probe(sim));
        }
    }

    private static int CountSolid(ChunkMap chunks)
    {
        int n = 0;
        for (int gty = -2; gty <= 6; gty++)
            for (int gtx = -2; gtx <= 10; gtx++)
                if (chunks.GetCellState(gtx, gty) == TileState.Solid) n++;
        return n;
    }
}
