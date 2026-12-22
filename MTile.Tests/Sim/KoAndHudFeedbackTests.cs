using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// Payoff feedback tests for HUD health-bar animations (delayed ghost damage chunk,
// hit flash, damage-scaled micro-shake) and KO punctuation (pre-respawn OnPlayerKo,
// PresentationKind.PlayerKo dedup, offline KoSlowMoController, and layered KO audio).
public class KoAndHudCombatFeedbackTests
{
    private static readonly EntityId P1 = new(1, 0);
    private static readonly EntityId P2 = new(2, 0);

    private static Simulation MakeOpenSim()
    {
        var chunks = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        float floorTop = 4f * Chunk.TileSize;
        float y = floorTop - 2f * PlayerCharacter.Radius;
        return new Simulation(chunks, new Vector2(40f, y));
    }

    // ── HUD Health Bar Tracker ───────────────────────────────────────────────

    [Fact]
    public void HudHealthBar_HoldsGhostChunkThenDrainsSmoothly()
    {
        var tracker = new HudHealthBarTracker();
        const float dt = 1f / 60f;

        tracker.BeginFrame();
        var init = tracker.Sample(P1, 5f, 5f, dt);
        tracker.EndFrame();
        Assert.Equal(1f, init.LiveFrac, 3);
        Assert.Equal(1f, init.GhostFrac, 3);
        Assert.Equal(0f, init.FlashAlpha, 3);
        Assert.Equal(Vector2.Zero, init.ShakeOffset);

        // Take a 1.5 HP hit (5 -> 3.5, frac 1.0 -> 0.7).
        tracker.BeginFrame();
        var hit = tracker.Sample(P1, 3.5f, 5f, dt);
        tracker.EndFrame();
        Assert.Equal(0.7f, hit.LiveFrac, 3);
        Assert.Equal(1.0f, hit.GhostFrac, 3);
        Assert.Equal(1.0f, hit.FlashAlpha, 3);
        Assert.True(hit.ShakeOffset.Length() > 0.1f, "HP drop should immediately kick the bar");

        // During the hold beat (~0.22s = ~13 frames), ghost stays pinned at 1.0.
        HealthBarVisual midHold = default;
        for (int i = 0; i < 10; i++)
        {
            tracker.BeginFrame();
            midHold = tracker.Sample(P1, 3.5f, 5f, dt);
            tracker.EndFrame();
        }
        Assert.Equal(1.0f, midHold.GhostFrac, 3);

        // After the hold beat expires, ghost drains down toward 0.7 without overshooting.
        HealthBarVisual draining = default;
        for (int i = 0; i < 12; i++)
        {
            tracker.BeginFrame();
            draining = tracker.Sample(P1, 3.5f, 5f, dt);
            tracker.EndFrame();
        }
        Assert.True(draining.GhostFrac < 1.0f && draining.GhostFrac > 0.7f,
            $"Expected ghost to be draining between 0.7 and 1.0, got {draining.GhostFrac}");

        // Eventually finishes cleanly at live HP and flash/shake settle to 0.
        HealthBarVisual settled = default;
        for (int i = 0; i < 90; i++)
        {
            tracker.BeginFrame();
            settled = tracker.Sample(P1, 3.5f, 5f, dt);
            tracker.EndFrame();
        }
        Assert.Equal(0.7f, settled.GhostFrac, 3);
        Assert.Equal(0f, settled.FlashAlpha, 3);
        Assert.Equal(Vector2.Zero, settled.ShakeOffset);
    }

    [Fact]
    public void HudHealthBar_ShakeScalesWithDamageChunkSize()
    {
        var pokeTracker  = new HudHealthBarTracker();
        var heavyTracker = new HudHealthBarTracker();
        const float dt = 1f / 60f;

        pokeTracker.BeginFrame();  pokeTracker.Sample(P1, 5f, 5f, dt);  pokeTracker.EndFrame();
        heavyTracker.BeginFrame(); heavyTracker.Sample(P1, 5f, 5f, dt); heavyTracker.EndFrame();

        // 0.25 HP poke vs 2.34 HP Perfect Stab
        pokeTracker.BeginFrame();
        var pokeVis = pokeTracker.Sample(P1, 4.75f, 5f, dt);
        pokeTracker.EndFrame();

        heavyTracker.BeginFrame();
        var heavyVis = heavyTracker.Sample(P1, 5f - 2.34f, 5f, dt);
        heavyTracker.EndFrame();

        float pokeMag  = pokeVis.ShakeOffset.Length();
        float heavyMag = heavyVis.ShakeOffset.Length();
        Assert.True(pokeMag > 0.2f && pokeMag < 1.6f, $"Poke shake should be a light tap, got {pokeMag:F2}px");
        Assert.True(heavyMag > pokeMag * 2.0f, $"Perfect Stab shake ({heavyMag:F2}px) should clearly exceed poke ({pokeMag:F2}px)");
    }

    [Fact]
    public void HudHealthBar_HealAndRespawnSnapGhostUpCleanly()
    {
        var tracker = new HudHealthBarTracker();
        const float dt = 1f / 60f;

        tracker.BeginFrame(); tracker.Sample(P1, 5f, 5f, dt); tracker.EndFrame();
        tracker.BeginFrame(); tracker.Sample(P1, 2f, 5f, dt); tracker.EndFrame();

        // Respawn jumps HP straight back to 5/5 while ghost was still at 1.0 (or mid-drain).
        for (int i = 0; i < 20; i++)
        {
            tracker.BeginFrame();
            tracker.Sample(P1, 2f, 5f, dt);
            tracker.EndFrame();
        }
        tracker.BeginFrame();
        var respawned = tracker.Sample(P1, 5f, 5f, dt);
        tracker.EndFrame();

        Assert.Equal(1f, respawned.LiveFrac, 3);
        Assert.Equal(1f, respawned.GhostFrac, 3);
    }

    // The unfinished heal is drawn past the live bar; knocked back to the start it drains
    // away with the damage, even when the touch cost no health.
    [Theory]
    [InlineData(2f)]
    [InlineData(1.5f)]
    public void HudHealthBar_ShowsThePendingHeal_AndDrainsItWhenItIsLost(float healthAfterTouch)
    {
        var tracker = new HudHealthBarTracker();
        const float dt = 1f / 60f;
        tracker.BeginFrame(); tracker.Sample(P1, 2f, 4f, dt, 2f); tracker.EndFrame();
        tracker.BeginFrame();
        var healing = tracker.Sample(P1, 2f, 4f, dt, 3.5f);
        tracker.EndFrame();
        Assert.Equal(0.5f, healing.LiveFrac, 3);
        Assert.Equal(0.875f, healing.PendingFrac, 3);

        tracker.BeginFrame();
        var lost = tracker.Sample(P1, healthAfterTouch, 4f, dt, healthAfterTouch);
        tracker.EndFrame();
        Assert.Equal(healthAfterTouch / 4f, lost.PendingFrac, 3);
        Assert.Equal(0.875f, lost.GhostFrac, 3);
        for (int i = 0; i < 120; i++) { tracker.BeginFrame(); lost = tracker.Sample(P1, healthAfterTouch, 4f, dt, healthAfterTouch); tracker.EndFrame(); }
        Assert.Equal(healthAfterTouch / 4f, lost.GhostFrac, 3);
    }

    [Fact]
    public void HudHealthBar_TracksMultiplePlayersIndependently_AndPrunesUnseen()
    {
        var tracker = new HudHealthBarTracker();
        const float dt = 1f / 60f;

        tracker.BeginFrame();
        tracker.Sample(P1, 5f, 5f, dt);
        tracker.Sample(P2, 5f, 5f, dt);
        tracker.EndFrame();
        Assert.Equal(2, tracker.Count);

        // Only P2 takes damage; P1 stays untouched.
        tracker.BeginFrame();
        var v1 = tracker.Sample(P1, 5f, 5f, dt);
        var v2 = tracker.Sample(P2, 3f, 5f, dt);
        tracker.EndFrame();

        Assert.Equal(0f, v1.FlashAlpha, 3);
        Assert.Equal(1f, v1.GhostFrac, 3);
        Assert.Equal(1f, v2.FlashAlpha, 3);
        Assert.Equal(1f, v2.GhostFrac, 3);
        Assert.Equal(0.6f, v2.LiveFrac, 3);

        // Next frame P2 is not drawn -> pruned.
        tracker.BeginFrame();
        tracker.Sample(P1, 5f, 5f, dt);
        tracker.EndFrame();
        Assert.Equal(1, tracker.Count);
    }

    // ── Simulation.OnPlayerKo & Rollback Determinism ─────────────────────────

    [Fact]
    public void PlayerKo_FiresPreRespawnDeathPosition_AndKeepsRespawnImmediate()
    {
        var sim = MakeOpenSim();
        var spawnPos = sim.RespawnPoint;
        var deathSpot = new Vector2(220f, spawnPos.Y);

        var koEvents      = new List<(int PlayerIndex, Vector2 Pos, int Frame)>();
        var respawnEvents = new List<(int PlayerIndex, Vector2 Pos, int Frame)>();
        sim.OnPlayerKo      += (idx, pos) => koEvents.Add((idx, pos, sim.Frame));
        sim.OnPlayerRespawn += (idx, pos) => respawnEvents.Add((idx, pos, sim.Frame));

        sim.Player.Body.Position = deathSpot;
        sim.Player.Health = -0.5f;
        sim.Step(default);

        Assert.Single(koEvents);
        Assert.Single(respawnEvents);
        Assert.Equal(0, koEvents[0].PlayerIndex);
        Assert.Equal(sim.Frame, koEvents[0].Frame);
        Assert.True(Vector2.Distance(koEvents[0].Pos, deathSpot) < 1f,
            $"OnPlayerKo should report pre-respawn death spot {deathSpot}, got {koEvents[0].Pos}");
        Assert.True(Vector2.Distance(respawnEvents[0].Pos, spawnPos) < 1f,
            $"OnPlayerRespawn should report respawn spot {spawnPos}, got {respawnEvents[0].Pos}");
        Assert.True(Vector2.Distance(koEvents[0].Pos, respawnEvents[0].Pos) > 100f);

        // Sim invariants preserved: respawn and death count happen immediately on the death frame.
        Assert.True(sim.Player.IsAlive);
        Assert.Equal(sim.Player.MaxHealth, sim.Player.Health);
        Assert.Equal(1, sim.PlayerDeaths);
    }

    [Fact]
    public void SecondaryPlayerKo_FiresWithIndexOneAndPreRespawnDeathSpot()
    {
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("duel_plain"));
        var p2 = sim.SecondaryPlayers[0].Player;
        var p2Start = p2.Body.Position;
        var deathSpot = sim.Player.Body.Position + new Vector2(40f, 0f);

        var koEvents = new List<(int PlayerIndex, Vector2 Pos)>();
        sim.OnPlayerKo += (idx, pos) => koEvents.Add((idx, pos));

        p2.Body.Position = deathSpot;
        p2.Health = -1f;
        sim.Step(default, default);

        Assert.Single(koEvents);
        Assert.Equal(1, koEvents[0].PlayerIndex);
        Assert.True(Vector2.Distance(koEvents[0].Pos, deathSpot) < 1f);
        Assert.True(p2.IsAlive);
        Assert.True(Vector2.Distance(p2.Body.Position, p2Start) < 3 * Chunk.TileSize);
    }

    [Fact]
    public void LethalHitboxKo_FiresOnPlayerKoAtImpactPositionBeforeRespawn()
    {
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("duel_plain"));
        var p2 = sim.SecondaryPlayers[0].Player;
        var p2Start = p2.Body.Position;
        var fightSpot = sim.Player.Body.Position + new Vector2(40f, 0f);
        p2.Body.Position = fightSpot;
        p2.Health = 0.5f;

        var koEvents = new List<(int PlayerIndex, Vector2 Pos)>();
        sim.OnPlayerKo += (idx, pos) => koEvents.Add((idx, pos));

        // Deliver a lethal combat hit directly to P2.
        var lethalHit = new Hitbox(p2.Body.Bounds, sim.HitIds.Next(), 1.0f,
                                   new Vector2(300f, -60f), Faction.Player1, sim.Player.Id);
        p2.OnHit(in lethalHit, default);
        Assert.False(p2.IsAlive);

        sim.Step(default, default);

        Assert.Single(koEvents);
        Assert.Equal(1, koEvents[0].PlayerIndex);
        Assert.True(Vector2.Distance(koEvents[0].Pos, fightSpot) < 2f,
            $"Expected KO at fight spot {fightSpot}, got {koEvents[0].Pos}");
        Assert.True(p2.Combat.LastHitDir.X > 0.5f, "LastHitDir should remain available for KO burst/camera direction");
        Assert.True(p2.IsAlive);
        Assert.True(Vector2.Distance(p2.Body.Position, p2Start) < 3 * Chunk.TileSize);
    }

    [Fact]
    public void PlayerKo_PresentationEventLogDedupesAcrossRollbackReplay()
    {
        var sim = MakeOpenSim();
        var log = new PresentationEventLog();
        sim.OnPlayerKo += (idx, pos) =>
            log.Emit(sim.Frame, new PresentationId(PresentationKind.PlayerKo, idx), pos);

        sim.Step(default);
        var snap = sim.Snapshot();

        var deathSpot = new Vector2(210f, sim.RespawnPoint.Y);
        sim.Player.Body.Position = deathSpot;
        sim.Player.Health = -1f;
        sim.Step(default);
        ulong liveChecksum = sim.Checksum();

        Assert.Single(log.Pending);
        Assert.Equal(PresentationKind.PlayerKo, log.Pending[0].Id.Kind);
        Assert.True(Vector2.Distance(log.Pending[0].Position, deathSpot) < 1f);
        log.Clear();

        // Rollback and replay the exact KO frame — checksum matches and log drops the duplicate.
        sim.Restore(snap);
        sim.Player.Body.Position = deathSpot;
        sim.Player.Health = -1f;
        sim.Step(default);

        Assert.Equal(liveChecksum, sim.Checksum());
        Assert.Empty(log.Pending);
    }

    // ── Offline KO Slow-Mo Controller ────────────────────────────────────────

    [Fact]
    public void KoSlowMo_HoldsNearFreezeThenRampsSmoothlyBackToOne()
    {
        var slowMo = new KoSlowMoController();
        Assert.False(slowMo.Active);
        Assert.Equal(1f, slowMo.TimeScale, 4);

        slowMo.Trigger();
        Assert.True(slowMo.Active);
        Assert.Equal(KoSlowMoController.FreezeScale, slowMo.TimeScale, 4);

        // Stays near-freeze throughout the hold beat (~12f = 0.20s).
        for (int i = 0; i < 10; i++) slowMo.Update(1f / 60f);
        Assert.Equal(KoSlowMoController.FreezeScale, slowMo.TimeScale, 4);

        // Enters ramp and climbs monotonically back to 1.0x.
        slowMo.Update(0.10f);
        float mid1 = slowMo.TimeScale;
        Assert.True(mid1 > KoSlowMoController.FreezeScale && mid1 < 1f, $"Expected mid-ramp scale, got {mid1}");

        slowMo.Update(0.15f);
        float mid2 = slowMo.TimeScale;
        Assert.True(mid2 > mid1 && mid2 < 1f, $"Expected monotonic ramp ({mid2} > {mid1})");

        slowMo.Update(0.30f);
        Assert.False(slowMo.Active);
        Assert.Equal(1f, slowMo.TimeScale, 4);

        // Reset clears mid-flight slow-mo cleanly (e.g. stage reload).
        slowMo.Trigger();
        slowMo.Reset();
        Assert.False(slowMo.Active);
        Assert.Equal(1f, slowMo.TimeScale, 4);
    }

    // ── KO Layered Audio ─────────────────────────────────────────────────────

    private sealed class RecordingVoice : IAudioVoice
    {
        public SoundKind Kind;
        public float InitialPitch;
        public float LastVolume;
        public bool Stopped;
        public bool IsStopped => Stopped;
        public float Volume { set => LastVolume = value; }
        public float Pitch  { set { } }
        public float Pan    { set { } }
        public void Stop() => Stopped = true;
    }

    private sealed class RecordingAudioBackend : IAudioBackend
    {
        public readonly List<RecordingVoice> Started = new();
        public bool Has(SoundKind kind) => kind != SoundKind.None;
        public IAudioVoice Start(SoundKind kind, int variantSeed, bool loop, float pitch)
        {
            var v = new RecordingVoice { Kind = kind, InitialPitch = pitch };
            Started.Add(v);
            return v;
        }
    }

    [Fact]
    public void GameAudio_PlayerKo_FiresDeepLayeredImpact()
    {
        var backend = new RecordingAudioBackend();
        var audio = new GameAudio(backend);

        audio.BeginFrame();
        audio.Present(new PresentationEvent(
            simFrame: 42,
            id: new PresentationId(PresentationKind.PlayerKo, 0),
            pos: new Vector2(100f, 50f),
            payload: 0));
        audio.EndFrame(new Vector2(100f, 50f), 1f / 60f);

        Assert.Contains(backend.Started, v => v.Kind == SoundKind.CrushDamage && v.InitialPitch <= -0.25f);
        Assert.Contains(backend.Started, v => v.Kind == SoundKind.ChargedBlast);
    }
}
