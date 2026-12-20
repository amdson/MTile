using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Presentation;

// Headless tests for AudioMixer, GameAudio, and SoundManifest/SoundKind consistency.
// Uses a recording IAudioBackend so the suite needs no audio device or content pipeline.
public class AudioMixerAndPolicyTests
{
    private sealed class FakeVoice : IAudioVoice
    {
        public SoundKind Kind;
        public int       Seed;
        public bool      Loop;
        public float     InitialPitch;
        public float     LastVolume;
        public float     LastPitch;
        public float     LastPan;
        public bool      Stopped;

        public bool  IsStopped => Stopped;
        public float Volume { set => LastVolume = value; }
        public float Pitch  { set => LastPitch  = value; }
        public float Pan    { set => LastPan    = value; }
        public void  Stop() => Stopped = true;
    }

    private sealed class FakeBackend : IAudioBackend
    {
        public readonly List<FakeVoice> Started = new();

        public bool Has(SoundKind kind) => kind != SoundKind.None;

        public IAudioVoice Start(SoundKind kind, int variantSeed, bool loop, float pitch)
        {
            var v = new FakeVoice { Kind = kind, Seed = variantSeed, Loop = loop, InitialPitch = pitch, LastPitch = pitch };
            Started.Add(v);
            return v;
        }
    }

    private static Simulation MakeSimWithTarget(out Entity target)
    {
        var chunks = MTile.Tests.Sim.SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: -4, originTileY: 0);

        Entity spawned = null;
        var sim = new Simulation(chunks, new Vector2(40f, 32f), g =>
        {
            spawned = EntityFactory.FloatingBall(new Vector2(120f, 32f));
            spawned.Health = spawned.MaxHealth = 10f;
            g.SpawnEntity(spawned);
        });
        target = spawned;
        return sim;
    }

    [Fact]
    public void FireDedupDropsReplayedFrameAndId()
    {
        var backend = new FakeBackend();
        var mixer   = new AudioMixer(backend);
        var id      = SoundId.ForTile(SoundKind.TileBreak, 4, 5);

        mixer.BeginFrame();
        mixer.Fire(id, simFrame: 20, gain: 0.9f, pitch: 0f, pos: Vector2.Zero);
        mixer.EndFrame(Vector2.Zero, 1f / 60f);

        // Simulated rollback replaying frame 20 with the identical tile break.
        mixer.BeginFrame();
        mixer.Fire(id, simFrame: 20, gain: 0.9f, pitch: 0f, pos: Vector2.Zero);
        mixer.EndFrame(Vector2.Zero, 1f / 60f);

        Assert.Single(backend.Started);
    }

    [Fact]
    public void FireCoalescesTileBreakBurstIntoOneLouderCentroidVoice()
    {
        var singleBackend = new FakeBackend();
        var singleMixer   = new AudioMixer(singleBackend) { MasterVolume = 0.5f };
        singleMixer.BeginFrame();
        singleMixer.Fire(SoundId.ForTile(SoundKind.TileBreak, 0, 0), 10, 0.8f, 0f, Vector2.Zero);
        singleMixer.EndFrame(Vector2.Zero, 1f / 60f);

        var burstBackend = new FakeBackend();
        var burstMixer   = new AudioMixer(burstBackend) { MasterVolume = 0.5f };
        burstMixer.BeginFrame();
        for (int i = 0; i < 20; i++)
            burstMixer.Fire(SoundId.ForTile(SoundKind.TileBreak, i, 0), 10, 0.8f, 0f, new Vector2(i * 10f, 0f));
        burstMixer.EndFrame(Vector2.Zero, 1f / 60f);

        // MaxPerFrame(TileBreak) == 1: all 20 breaks fold into 1 louder voice at centroid x=95.
        Assert.Single(burstBackend.Started);
        Assert.True(burstBackend.Started[0].LastVolume > singleBackend.Started[0].LastVolume,
            $"Expected coalesced volume {burstBackend.Started[0].LastVolume} > single {singleBackend.Started[0].LastVolume}");
        Assert.InRange(burstBackend.Started[0].LastPan, 94f / 700f, 96f / 700f);
    }

    [Fact]
    public void FireBeforeBeginFrameStillFlushesInEndFrame()
    {
        var backend = new FakeBackend();
        var mixer   = new AudioMixer(backend);

        // Mirrors Game1's F9 dev-tone hotkey firing before PresentThisFrame calls BeginFrame.
        mixer.Fire(new SoundId(SoundKind.DevTone, 1), simFrame: 5, gain: 1f, pitch: 0f, pos: Vector2.Zero);
        mixer.BeginFrame();
        mixer.EndFrame(Vector2.Zero, 1f / 60f);

        Assert.Single(backend.Started);
        Assert.Equal(SoundKind.DevTone, backend.Started[0].Kind);
    }

    [Fact]
    public void SustainRetargetsWithoutRestartAndFadesOutOnDeparture()
    {
        var backend = new FakeBackend();
        var mixer   = new AudioMixer(backend);
        var id      = SoundId.ForPlayer(SoundKind.WallScrape, 0);

        // Sustained for 3 frames with changing pitch: still one voice.
        for (int f = 0; f < 3; f++)
        {
            mixer.BeginFrame();
            mixer.Sustain(id, gain: 0.6f, pitch: -0.1f + 0.1f * f, pos: Vector2.Zero);
            mixer.EndFrame(Vector2.Zero, 1f / 60f);
        }
        Assert.Single(backend.Started);
        var voice = backend.Started[0];
        Assert.False(voice.Stopped);
        Assert.Equal(0.1f, voice.LastPitch, precision: 3);

        // Stop sustaining: fades out rather than hard-stopping on frame 1, retires after FadeSeconds.
        mixer.BeginFrame();
        mixer.EndFrame(Vector2.Zero, 0.02f);
        Assert.False(voice.Stopped);

        for (int f = 0; f < 5; f++)
        {
            mixer.BeginFrame();
            mixer.EndFrame(Vector2.Zero, 0.02f);
        }
        Assert.True(voice.Stopped);
        Assert.Equal(0, mixer.LiveVoices);
    }

    [Fact]
    public void EntityHitsSoundOnceAndSurviveRollback()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out var target);

        // Before any hit: no HitConnect fires (outdoor ambient loops still sustain cleanly).
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.DoesNotContain(backend.Started, v => v.Kind == SoundKind.HitConnect);

        // Entity takes a hit (advances HitGeneration to 1).
        var hit = new Hitbox(target.Body.Bounds, hitId: 7, damage: 1f,
                             new Vector2(300f, 0f), Faction.Player1, EntityId.None, Color.Red);
        target.OnHit(in hit, new Hurtbox(target.Body.Bounds, target.Faction, target.Id));

        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.HitConnect);

        // Re-collecting the same generation (normal next frame or rollback replay) does not double-fire.
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.HitConnect);

        // Rollback rewinds a mispredicted hit (HitGeneration back to 0), then a later real hit fires.
        target.HitGeneration = 0;
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.HitConnect);

        sim.Step(new PlayerInput());   // advance sim.Frame so the real hit is on a new frame
        target.HitGeneration = 1;
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.Equal(2, backend.Started.FindAll(v => v.Kind == SoundKind.HitConnect).Count);
    }

    [Fact]
    public void ThrowPlaysThrowSoundNotHitConnect()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out _);
        sim.Step(new PlayerInput());   // ensure Player.Frame > 0

        var p = sim.Player;
        p.Combat.RegisterThrown(p.Frame, Simulation.FixedDt);

        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, 1f / 60f);

        Assert.Contains(backend.Started, v => v.Kind == SoundKind.Throw);
        Assert.DoesNotContain(backend.Started, v => v.Kind == SoundKind.HitConnect);

        // A later regular combat hit plays HitConnect, not Throw again.
        sim.Step(new PlayerInput());
        p.Combat.OnHitRegistered(p.Frame, impulse: 300f, dt: Simulation.FixedDt);

        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, 1f / 60f);

        Assert.Single(backend.Started, v => v.Kind == SoundKind.Throw);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.HitConnect);
    }

    [Fact]
    public void PresentationEventsRouteShotBurstMassLandAndSimultaneousRespawns()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);

        audio.BeginFrame();
        audio.Present(new PresentationEvent(12, new PresentationId(PresentationKind.ShotBurst, 1, 1), Vector2.Zero, 0));
        audio.Present(new PresentationEvent(12, new PresentationId(PresentationKind.MassLand, 2, 1), Vector2.Zero, (int)TileType.Dirt | (4 << 8)));
        audio.Present(new PresentationEvent(12, new PresentationId(PresentationKind.MassLand, 3, 1), Vector2.Zero, (int)TileType.Dirt | (4 << 8) | PresentationEvent.MassLandBodyHitBit));
        audio.Present(new PresentationEvent(12, new PresentationId(PresentationKind.PlayerRespawn, 0), new Vector2(-50f, 0f), 0));
        audio.Present(new PresentationEvent(12, new PresentationId(PresentationKind.PlayerRespawn, 1), new Vector2(50f, 0f), 0));
        audio.EndFrame(Vector2.Zero, 1f / 60f);

        Assert.Contains(backend.Started, v => v.Kind == SoundKind.ShotBurst);
        Assert.Contains(backend.Started, v => v.Kind == SoundKind.MassLand);
        Assert.Contains(backend.Started, v => v.Kind == SoundKind.ClodBurst);
        Assert.Equal(2, backend.Started.FindAll(v => v.Kind == SoundKind.Respawn).Count);
    }

    [Fact]
    public void GroundBraceTriggersAudioAndGravelOnGroundedShoveNotNormalWalk()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out _);
        var particles = new ParticleSystem();
        var motionFx  = new MotionFxSystem(particles, null, new List<CharacterAnimator>(), 1f);

        // Settle player onto the floor, walking normally.
        for (int i = 0; i < 20; i++)
        {
            sim.Step(new PlayerInput { Right = true });
            motionFx.Update(sim, Simulation.FixedDt);
        }
        Assert.True(sim.Player.IsGrounded);

        // Normal walking must NOT trigger GroundBrace.
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        Assert.DoesNotContain(backend.Started, v => v.Kind == SoundKind.GroundBrace);

        // Shove the grounded walking player backward (like eating a stab without going flying).
        int particlesBefore = particles.Count;
        sim.Player.Body.Velocity = new Vector2(-180f, 0f);
        sim.Player.Combat.OnHitRegistered(sim.Player.Frame, impulse: 180f, dt: Simulation.FixedDt);
        sim.Player.Combat.LastHitDir = new Vector2(-1f, 0f);
        sim.Step(new PlayerInput { Right = true });

        Assert.True(sim.Player.IsGrounded);
        Assert.True(GroundBrace.TrySample(sim.Player, out float intensity, out float slideDir));
        Assert.True(intensity > 0.25f);
        Assert.Equal(-1f, slideDir);

        motionFx.Update(sim, Simulation.FixedDt);
        Assert.True(particles.Count > particlesBefore, "Expected gravel particles on ground brace");

        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        var brace = Assert.Single(backend.Started, v => v.Kind == SoundKind.GroundBrace);
        Assert.True(brace.Loop);
    }

    [Fact]
    public void TileBreakShapesPitchAndGainByMaterial()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);

        // Fire each material on a separate frame so TileBreak coalescing (MaxPerFrame=1)
        // keeps each voice distinct.
        audio.BeginFrame();
        audio.Present(new PresentationEvent(10, new PresentationId(PresentationKind.TileBreak, 1, 1), Vector2.Zero, (int)TileType.Hardened));
        audio.EndFrame(Vector2.Zero, 1f / 60f);

        audio.BeginFrame();
        audio.Present(new PresentationEvent(11, new PresentationId(PresentationKind.TileBreak, 1, 1), Vector2.Zero, (int)TileType.Stone));
        audio.EndFrame(Vector2.Zero, 1f / 60f);

        audio.BeginFrame();
        audio.Present(new PresentationEvent(12, new PresentationId(PresentationKind.TileBreak, 1, 1), Vector2.Zero, (int)TileType.Foam));
        audio.EndFrame(Vector2.Zero, 1f / 60f);

        Assert.Equal(3, backend.Started.Count);
        var hardened = backend.Started[0];
        var stone    = backend.Started[1];
        var foam     = backend.Started[2];

        Assert.True(hardened.InitialPitch < stone.InitialPitch && stone.InitialPitch < foam.InitialPitch,
            $"Expected pitch Hardened({hardened.InitialPitch}) < Stone({stone.InitialPitch}) < Foam({foam.InitialPitch})");
        Assert.True(hardened.LastVolume > stone.LastVolume && stone.LastVolume > foam.LastVolume,
            $"Expected volume Hardened({hardened.LastVolume}) > Stone({stone.LastVolume}) > Foam({foam.LastVolume})");
    }

    [Fact]
    public void CombatChargeSustainsLoopAndPingsOnceOnSweetSpot()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out _);

        // Settle player on ground first.
        for (int i = 0; i < 15; i++) sim.Step(new PlayerInput());

        // Hold LMB through ChargeRampSeconds (1.0s = 60 frames) and past SweetSpotSeconds (0.1s).
        for (int i = 0; i < 75; i++)
        {
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = new Vector2(120f, 32f) });
            audio.BeginFrame();
            audio.CollectLevel(sim);
            audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        }

        var chargeLoop = Assert.Single(backend.Started, v => v.Kind == SoundKind.ChargeLoop);
        Assert.True(chargeLoop.Loop);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.SweetSpotPing);
    }

    [Fact]
    public void HeavyHitstopBoostsHitConnectGainAndLowersPitch()
    {
        var normalBackend = new FakeBackend();
        var normalAudio   = new GameAudio(normalBackend);
        var simA          = MakeSimWithTarget(out _);
        simA.Step(new PlayerInput());
        simA.Player.Combat.OnHitRegistered(simA.Player.Frame, impulse: 300f, dt: Simulation.FixedDt, hitstopSecondsOverride: 0.02f);
        normalAudio.BeginFrame();
        normalAudio.CollectLevel(simA);
        normalAudio.EndFrame(Vector2.Zero, Simulation.FixedDt);

        var heavyBackend = new FakeBackend();
        var heavyAudio   = new GameAudio(heavyBackend);
        var simB         = MakeSimWithTarget(out _);
        simB.Step(new PlayerInput());
        simB.Player.Combat.OnHitRegistered(simB.Player.Frame, impulse: 300f, dt: Simulation.FixedDt, hitstopSecondsOverride: 0.12f);
        heavyAudio.BeginFrame();
        heavyAudio.CollectLevel(simB);
        heavyAudio.EndFrame(Vector2.Zero, Simulation.FixedDt);

        var normal = Assert.Single(normalBackend.Started, v => v.Kind == SoundKind.HitConnect);
        var heavy  = Assert.Single(heavyBackend.Started,  v => v.Kind == SoundKind.HitConnect);
        Assert.True(heavy.LastVolume > normal.LastVolume);
        Assert.True(heavy.InitialPitch < normal.InitialPitch);
    }

    [Fact]
    public void PeelSnapFiresOnceForNewlySpawnedLobbedAreaProjectile()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out _);
        sim.Step(new PlayerInput());

        var lob = new LobbedAreaProjectile(new Vector2(60f, 32f), new Vector2(120f, -40f),
                                           budget: 4, TileType.Stone, hitId: 11, Faction.Player1);
        sim.SpawnEntity(lob);

        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, Simulation.FixedDt);

        // Replaying the same frame does not double-fire.
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, Simulation.FixedDt);

        Assert.Single(backend.Started, v => v.Kind == SoundKind.PeelSnap);
    }

    [Fact]
    public void TutorialContraptionsSoundOnStateEdges()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out _);

        var plate   = TutorialPlate.Create(2, 5, channel: 1);
        var door    = TutorialDoor.Create(10, 2, widthTiles: 1, heightTiles: 3, channel: 1);
        var crystal = TutorialCrystal.Create(6, 3, channel: 2, minBodyDamage: 0.8f);
        sim.SpawnEntity(plate);
        sim.SpawnEntity(door);
        sim.SpawnEntity(crystal);

        // Baseline observation: quiet.
        sim.Step(new PlayerInput());
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        Assert.DoesNotContain(backend.Started, v => v.Kind is SoundKind.TutorialPlate or SoundKind.TutorialDoor or SoundKind.TutorialCrystal);

        // Light the crystal with a passing hit, and trigger a rejected hit clank first.
        var weakHit = new Hitbox(crystal.Body.Bounds, hitId: 1, damage: 0.2f, Vector2.Zero, Faction.Player1, EntityId.None, Color.White);
        crystal.OnHit(in weakHit, new Hurtbox(crystal.Body.Bounds, crystal.Faction, crystal.Id));
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        Assert.Contains(backend.Started, v => v.Kind == SoundKind.ClankMetal);

        var strongHit = new Hitbox(crystal.Body.Bounds, hitId: 2, damage: 1.0f, Vector2.Zero, Faction.Player1, EntityId.None, Color.White);
        crystal.OnHit(in strongHit, new Hurtbox(crystal.Body.Bounds, crystal.Faction, crystal.Id));
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.TutorialCrystal);
    }

    [Fact]
    public void GrabLatchFiresOnceWhenGrabActionCatchesVictim()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out var target);

        // Settle player and place target right in front of the player's grab latch box.
        for (int i = 0; i < 15; i++) sim.Step(new PlayerInput());
        target.Body.Position = sim.Player.Body.Position + new Vector2(20f, 0f);
        target.Body.Velocity = Vector2.Zero;

        // Shift + LMB press-edge enters GrabAction, then hold through 6f startup + latch.
        for (int i = 0; i < 15; i++)
        {
            target.Body.Position = sim.Player.Body.Position + new Vector2(20f, 0f);
            target.Body.Velocity = Vector2.Zero;
            sim.Step(new PlayerInput
            {
                Shift = true,
                LeftClick = true,
                MouseWorldPosition = target.Body.Position,
            });
            audio.BeginFrame();
            audio.CollectLevel(sim);
            audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        }

        Assert.Single(backend.Started, v => v.Kind == SoundKind.GrabWhiff);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.GrabLatch);
    }

    [Fact]
    public void GuardRaiseAndSiegePodPlantsFireAudioCues()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out _);

        // Settle player on ground.
        for (int i = 0; i < 15; i++) sim.Step(new PlayerInput());

        // Hold Shift to raise Guard -> GuardRaise fires once.
        for (int i = 0; i < 5; i++)
        {
            sim.Step(new PlayerInput { Shift = true });
            audio.BeginFrame();
            audio.CollectLevel(sim);
            audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        }
        Assert.Single(backend.Started, v => v.Kind == SoundKind.GuardRaise);

        // Plant a SiegePodPlant on the floor row (row 5 is solid floor, open cell above is row 4).
        var site = new PlantSite(2, 4, PlantRoot.Below);
        var pod  = new SiegePodPlant(site, sim.Player.Id, Faction.Player1, team: 0, drag: new Vector2(0f, -40f));
        sim.SpawnEntity(pod);

        // Step past SiegePodGrowSeconds so it plants, charges, and fires SiegeBlast.
        int frames = (int)MathF.Ceiling((PlantTuning.SiegePodGrowSeconds + 0.25f) / Simulation.FixedDt);
        for (int i = 0; i < frames; i++)
        {
            sim.Step(new PlayerInput());
            audio.BeginFrame();
            audio.CollectLevel(sim);
            audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        }

        Assert.Single(backend.Started, v => v.Kind == SoundKind.SeedPlant);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.SiegeCharge && v.Loop);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.SiegeBlast);
    }

    [Fact]
    public void HeavySwings_DelayWhooshUntilNearActiveFrames_AndSilentIfCancelledInWindup()
    {
        // Verify static timing policy: heavies delay near HurtboxStartTime; light slashes stay instant.
        float stabTrigger   = GameAudio.SwingTriggerSeconds(new StabAction());
        float hammerTrigger = GameAudio.SwingTriggerSeconds(new AirHammerAction());
        float dairTrigger   = GameAudio.SwingTriggerSeconds(new DownAirSlash());
        Assert.InRange(stabTrigger,   0.10f, FrameData.StabAction.Startup);
        Assert.InRange(hammerTrigger, 0.10f, FrameData.AirHammerAction.Startup);
        Assert.InRange(dairTrigger,   0.10f, FrameData.DownAirSlash.Startup);
        Assert.Equal(0f, GameAudio.SwingTriggerSeconds(new GroundSlash1()));

        // Drive a live StabAction through wind-up and active frames.
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out _);
        for (int i = 0; i < 15; i++) sim.Step(new PlayerInput());

        // Hold LMB long enough for a swipe-stab gesture (LongHold), then swipe right.
        var origin = sim.Player.Body.Position + new Vector2(20f, 0f);
        for (int i = 0; i < 12; i++)
        {
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = origin });
            audio.BeginFrame();
            audio.CollectLevel(sim);
            audio.EndFrame(Vector2.Zero, Simulation.FixedDt);
        }
        // Swipe far right to commit StabAction.
        float firedAt = -1f;
        bool enteredStab = false;
        for (int i = 0; i < 25; i++)
        {
            sim.Step(new PlayerInput
            {
                LeftClick = i < 2,
                MouseWorldPosition = origin + new Vector2(80f, 0f),
            });
            audio.BeginFrame();
            audio.CollectLevel(sim);
            audio.EndFrame(Vector2.Zero, Simulation.FixedDt);

            if (sim.Player.CurrentAction is StabAction)
            {
                enteredStab = true;
                float t = sim.Player.CurrentActionVars.TimeInState;
                if (t < stabTrigger)
                    Assert.DoesNotContain(backend.Started, v => v.Kind == SoundKind.Stab);
                else if (firedAt < 0f && backend.Started.Exists(v => v.Kind == SoundKind.Stab))
                    firedAt = t;
            }
        }
        Assert.True(enteredStab, "Expected player to enter StabAction");
        Assert.Single(backend.Started, v => v.Kind == SoundKind.Stab);
        Assert.InRange(firedAt, stabTrigger, FrameData.StabAction.Startup + Simulation.FixedDt);

        // Wind-up eviction check: enter a second StabAction and cancel with Guard before stabTrigger.
        var cancelBackend = new FakeBackend();
        var cancelAudio   = new GameAudio(cancelBackend);
        var sim2          = MakeSimWithTarget(out _);
        for (int i = 0; i < 15; i++) sim2.Step(new PlayerInput());
        var origin2 = sim2.Player.Body.Position + new Vector2(20f, 0f);
        for (int i = 0; i < 12; i++)
            sim2.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = origin2 });

        bool enteredStab2 = false;
        for (int i = 0; i < 10; i++)
        {
            bool cancel = enteredStab2;
            sim2.Step(new PlayerInput
            {
                LeftClick = !cancel && i < 2,
                Shift = cancel,
                MouseWorldPosition = origin2 + new Vector2(80f, 0f),
            });
            cancelAudio.BeginFrame();
            cancelAudio.CollectLevel(sim2);
            cancelAudio.EndFrame(Vector2.Zero, Simulation.FixedDt);
            if (sim2.Player.CurrentAction is StabAction) enteredStab2 = true;
        }
        Assert.True(enteredStab2, "Expected second sim to enter StabAction before guard cancel");
        Assert.DoesNotContain(cancelBackend.Started, v => v.Kind == SoundKind.Stab);
    }

    [Fact]
    public void EveryManifestStemMapsToAKnownSoundKind()
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        for (int k = 1; k < SoundKinds.Count; k++) known.Add(SoundKinds.Stem((SoundKind)k));

        foreach (var (stem, _) in SoundManifest.Entries)
            Assert.Contains(stem, known);
    }

    [Fact]
    public void ThornSoundKinds_HaveExpectedStemsVariantsCapsAndCooldowns()
    {
        Assert.Equal("thorn_grow", SoundKinds.Stem(SoundKind.ThornGrow));
        Assert.Equal("thorn_crumble", SoundKinds.Stem(SoundKind.ThornCrumble));
        Assert.Equal(1, SoundKinds.MaxPerFrame(SoundKind.ThornGrow));
        Assert.Equal(1, SoundKinds.MaxPerFrame(SoundKind.ThornCrumble));
        Assert.Contains(SoundManifest.Entries, e => e.Stem == "thorn_grow" && e.Variants >= 3);
        Assert.Contains(SoundManifest.Entries, e => e.Stem == "thorn_crumble" && e.Variants >= 3);

        // Cooldown + same-frame coalescing on ThornGrow.
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);

        // Frame 10: two cells grow on the same frame -> coalesces to 1 voice.
        audio.BeginFrame();
        audio.Present(new PresentationEvent(10, new PresentationId(PresentationKind.ThornGrow, 1, 1), Vector2.Zero, ThornRot.GrowKindRoot));
        audio.Present(new PresentationEvent(10, new PresentationId(PresentationKind.ThornGrow, 2, 1), new Vector2(20f, 0f), ThornRot.GrowKindSpread));
        audio.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.ThornGrow);

        // Frame 12 (within cooldown): suppressed to avoid wall-of-noise spam.
        audio.BeginFrame();
        audio.Present(new PresentationEvent(12, new PresentationId(PresentationKind.ThornGrow, 3, 1), Vector2.Zero, ThornRot.GrowKindSpread));
        audio.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.ThornGrow);

        // After cooldown elapses: fires again.
        int nextFrame = 10 + GameAudio.ThornGrowCooldownFrames;
        audio.BeginFrame();
        audio.Present(new PresentationEvent(nextFrame, new PresentationId(PresentationKind.ThornGrow, 4, 1), Vector2.Zero, ThornRot.GrowKindSpike));
        audio.EndFrame(Vector2.Zero, 1f / 60f);
        Assert.Equal(2, backend.Started.FindAll(v => v.Kind == SoundKind.ThornGrow).Count);
    }

    [Fact]
    public void ThornCrumble_EscalatesAcrossFractureStages_AndDedupsRollbacks()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var log     = new PresentationEventLog();

        // Stage 1 -> Stage 2 -> Collapse (stage 3), spaced past cooldown so each sounds.
        int f1 = 20;
        int f2 = f1 + GameAudio.ThornCrumbleCooldownFrames + 2;
        int f3 = f2 + GameAudio.ThornCrumbleCooldownFrames + 2;

        void EmitAndPresent(int frame, int stage)
        {
            log.Emit(frame, new PresentationId(PresentationKind.ThornCrumble, 5, 6), Vector2.Zero,
                     (int)TileType.Stone | (stage << 8));
            audio.BeginFrame();
            foreach (var e in log.Pending) audio.Present(in e);
            log.Clear();
            audio.EndFrame(Vector2.Zero, 1f / 60f);
        }

        EmitAndPresent(f1, 1);
        // Simulated rollback replay of the exact same frame & tile: must not double-fire.
        EmitAndPresent(f1, 1);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.ThornCrumble);

        // Mid-rot tick inside cooldown on a different tile: suppressed.
        EmitAndPresent(f1 + 3, 1);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.ThornCrumble);

        EmitAndPresent(f2, 2);
        EmitAndPresent(f3, ThornRot.CrumbleStageBreak);

        var crumbles = backend.Started.FindAll(v => v.Kind == SoundKind.ThornCrumble);
        Assert.Equal(3, crumbles.Count);
        Assert.True(crumbles[0].LastVolume < crumbles[1].LastVolume && crumbles[1].LastVolume < crumbles[2].LastVolume,
            $"Expected escalating crumble gain: {crumbles[0].LastVolume} < {crumbles[1].LastVolume} < {crumbles[2].LastVolume}");
        Assert.True(crumbles[0].InitialPitch > crumbles[2].InitialPitch,
            $"Expected deeper collapse pitch: stage1={crumbles[0].InitialPitch} > collapse={crumbles[2].InitialPitch}");
    }

    [Fact]
    public void ThornEvents_WireEndToEnd_FromChunkMapThroughPresentationLogToGameAudio()
    {
        var chunks  = new ChunkMap();
        chunks.EditorSetCell(4, 5, TileState.Solid, TileType.Dirt);
        chunks.Ownership.Stamp(4, 5, BlockOwnership.Player1, chunks.TerrainFrame);

        var log     = new PresentationEventLog();
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);

        int simFrame = 0;
        chunks.OnThornGrow += (pos, kind) =>
            log.Emit(simFrame,
                     new PresentationId(PresentationKind.ThornGrow,
                                        (int)MathF.Floor(pos.X / Chunk.TileSize),
                                        (int)MathF.Floor(pos.Y / Chunk.TileSize)),
                     pos, kind);
        chunks.OnThornCrumble += (pos, type, stage) =>
            log.Emit(simFrame,
                     new PresentationId(PresentationKind.ThornCrumble,
                                        (int)MathF.Floor(pos.X / Chunk.TileSize),
                                        (int)MathF.Floor(pos.Y / Chunk.TileSize)),
                     pos, (int)type | (stage << 8));

        Assert.True(chunks.TryRequestSpike(4, 4, Teams.Player, rooting: true));
        int totalFrames = ThornRot.RootDelayFrames + (int)(ThornRot.EatSeconds(TileType.Dirt, true) * 60f) + 10;
        for (int i = 0; i < totalFrames; i++)
        {
            simFrame++;
            chunks.TickSprouts(Simulation.FixedDt);
            audio.BeginFrame();
            foreach (var e in log.Pending) audio.Present(in e);
            log.Clear();
            audio.EndFrame(new Vector2(4.5f * Chunk.TileSize, 5.5f * Chunk.TileSize), Simulation.FixedDt);
        }

        Assert.False(chunks.IsSolidCell(4, 5));
        Assert.Contains(backend.Started, v => v.Kind == SoundKind.ThornGrow);
        Assert.Contains(backend.Started, v => v.Kind == SoundKind.ThornCrumble);
    }

    [Fact]
    public void AmbientSoundKinds_AreLoopsWithMappedManifestEntries()
    {
        Assert.Equal("ambient_wind",   SoundKinds.Stem(SoundKind.AmbientWind));
        Assert.Equal("ambient_nature", SoundKinds.Stem(SoundKind.AmbientNature));
        Assert.True(SoundKinds.IsLoop(SoundKind.AmbientWind));
        Assert.True(SoundKinds.IsLoop(SoundKind.AmbientNature));
        Assert.Contains(SoundManifest.Entries, e => e.Stem == "ambient_wind"   && e.Variants >= 1);
        Assert.Contains(SoundManifest.Entries, e => e.Stem == "ambient_nature" && e.Variants >= 1);
    }

    [Fact]
    public void AmbientLoops_SustainCenteredNonSpatial_FadeOnPause_AndStopOnStopAllOrMute()
    {
        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var sim     = MakeSimWithTarget(out _);

        // Even with the camera listener far from the player, ambient beds stay centered
        // (pan == 0) with zero distance falloff and subtle background volume.
        var farCamera = new Vector2(2400f, -600f);
        for (int f = 0; f < 5; f++)
        {
            audio.BeginFrame();
            audio.CollectLevel(sim);
            audio.EndFrame(farCamera, 1f / 60f);
        }

        var wind   = Assert.Single(backend.Started, v => v.Kind == SoundKind.AmbientWind);
        var nature = Assert.Single(backend.Started, v => v.Kind == SoundKind.AmbientNature);
        Assert.True(wind.Loop);
        Assert.True(nature.Loop);
        Assert.False(wind.Stopped);
        Assert.False(nature.Stopped);
        Assert.Equal(0f, wind.LastPan, precision: 4);
        Assert.Equal(0f, nature.LastPan, precision: 4);
        Assert.InRange(wind.LastVolume,   0.04f, 0.25f);
        Assert.InRange(nature.LastVolume, 0.04f, 0.25f);

        // Pause: Game1 skips CollectLevel and only calls BeginFrame + EndFrame.
        // Loops fade out smoothly over AudioMixer.FadeSeconds rather than hard-cutting.
        audio.BeginFrame();
        audio.EndFrame(farCamera, 0.02f);
        Assert.False(wind.Stopped);
        Assert.False(nature.Stopped);

        for (int f = 0; f < 5; f++)
        {
            audio.BeginFrame();
            audio.EndFrame(farCamera, 0.02f);
        }
        Assert.True(wind.Stopped);
        Assert.True(nature.Stopped);
        Assert.Equal(0, audio.Mixer.LiveVoices);

        // Unpause: CollectLevel resumes both ambient loops cleanly.
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(farCamera, 1f / 60f);
        Assert.Equal(2, backend.Started.FindAll(v => v.Kind == SoundKind.AmbientWind).Count);
        Assert.Equal(2, backend.Started.FindAll(v => v.Kind == SoundKind.AmbientNature).Count);

        // StopAll kills live ambient voices immediately.
        audio.StopAll();
        Assert.Equal(0, audio.Mixer.LiveVoices);
        Assert.All(backend.Started, v => Assert.True(v.Stopped));

        // Muted prevents ambient loops from starting.
        audio.Mixer.Muted = true;
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(farCamera, 1f / 60f);
        Assert.Equal(0, audio.Mixer.LiveVoices);
    }

    [Fact]
    public void AmbientLoops_ModulateWithOpenSkyAndAltitude()
    {
        // 1. Open sky & high altitude (far above floor): wind swells, nature stays clear.
        var openBackend = new FakeBackend();
        var openAudio   = new GameAudio(openBackend);
        var openSim     = MakeSimWithTarget(out _);
        openSim.Player.Body.Position = new Vector2(40f, -260f); // high above floor row 5

        openAudio.BeginFrame();
        openAudio.CollectLevel(openSim);
        openAudio.EndFrame(openSim.Player.Body.Position, 1f / 60f);

        var openWind = Assert.Single(openBackend.Started, v => v.Kind == SoundKind.AmbientWind);

        // 2. Tight enclosed roof directly overhead: both wind and outdoor nature soften.
        var caveChunks = MTile.Tests.Sim.SimTerrain.FromAscii(@"
            XXXXXXXXXXXXXXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXXXXXX
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: -4, originTileY: 0);
        var caveSim     = new Simulation(caveChunks, new Vector2(40f, 36f));
        var caveBackend = new FakeBackend();
        var caveAudio   = new GameAudio(caveBackend);

        caveAudio.BeginFrame();
        caveAudio.CollectLevel(caveSim);
        caveAudio.EndFrame(caveSim.Player.Body.Position, 1f / 60f);

        var caveWind = Assert.Single(caveBackend.Started, v => v.Kind == SoundKind.AmbientWind);
        var caveNature = caveBackend.Started.Find(v => v.Kind == SoundKind.AmbientNature);
        var openNature = Assert.Single(openBackend.Started, v => v.Kind == SoundKind.AmbientNature);

        Assert.True(openWind.LastVolume > caveWind.LastVolume,
            $"Expected open-sky wind ({openWind.LastVolume}) > enclosed cave wind ({caveWind.LastVolume})");
        float caveNatureVol = caveNature?.LastVolume ?? 0f;
        Assert.True(openNature.LastVolume > caveNatureVol,
            $"Expected open-sky nature ({openNature.LastVolume}) > enclosed cave nature ({caveNatureVol})");
    }

    [Fact]
    public void ThornCrumble_KeepsPitchNaturallyBoundedAcrossMaterialsAndStages()
    {
        Assert.Contains(SoundManifest.Entries, e => e.Stem == "thorn_crumble" && e.Variants == 4);

        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);
        var types   = new[] { TileType.Dirt, TileType.Sand, TileType.Stone };
        int frame   = 10;

        foreach (var t in types)
        {
            for (int stage = 1; stage <= ThornRot.CrumbleStageBreak; stage++)
            {
                frame += GameAudio.ThornCrumbleCooldownFrames + 2;
                audio.BeginFrame();
                audio.Present(new PresentationEvent(
                    frame,
                    new PresentationId(PresentationKind.ThornCrumble, (int)t, stage),
                    Vector2.Zero,
                    (int)t | (stage << 8)));
                audio.EndFrame(Vector2.Zero, 1f / 60f);
            }
        }

        var crumbles = backend.Started.FindAll(v => v.Kind == SoundKind.ThornCrumble);
        Assert.Equal(9, crumbles.Count);
        Assert.All(crumbles, v => Assert.InRange(v.InitialPitch, -0.20f, 0.25f));
    }

    [Fact]
    public void SpikeContact_PlaysSpikeHurtNoise_InsteadOfGenericHitConnect_AndSurvivesRollback()
    {
        Assert.Equal("spike_hurt", SoundKinds.Stem(SoundKind.SpikeHurt));
        Assert.Contains(SoundManifest.Entries, e => e.Stem == "spike_hurt" && e.Variants == 3);

        var chunks = MTile.Tests.Sim.SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        var sim = new Simulation(chunks, new Vector2(30f, 32f));
        sim.AddSecondaryPlayer(new Vector2(140f, 32f));
        var p2 = sim.SecondaryPlayers[0].Player;

        for (int f = 0; f < 40; f++) sim.Step(default, default);
        int gx = (int)MathF.Floor(p2.Body.Position.X / Chunk.TileSize);
        for (int dx = -1; dx <= 1; dx++)
            MTile.Tests.Sim.SpikeTiles.PlaceArmed(sim.Chunks, gx + dx, 4, Teams.Player);

        var backend = new FakeBackend();
        var audio   = new GameAudio(backend);

        float startHp = p2.Health;
        bool damaged = false;
        for (int f = 0; f < 20 && !damaged; f++)
        {
            sim.Step(default, default);
            audio.BeginFrame();
            audio.CollectLevel(sim);
            audio.EndFrame(p2.Body.Position, Simulation.FixedDt);
            if (p2.Health < startHp - 1e-4f) damaged = true;
        }

        Assert.True(damaged, "Expected P2 to take spike damage");
        Assert.Single(backend.Started, v => v.Kind == SoundKind.SpikeHurt);
        Assert.DoesNotContain(backend.Started, v => v.Kind == SoundKind.HitConnect);

        // Re-collecting the same hit frame (e.g. rollback replay) must not double-fire.
        audio.BeginFrame();
        audio.CollectLevel(sim);
        audio.EndFrame(p2.Body.Position, Simulation.FixedDt);
        Assert.Single(backend.Started, v => v.Kind == SoundKind.SpikeHurt);
    }
}
