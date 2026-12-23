using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;

namespace MTile;

// The only file that knows which sim facts map to which sounds. Everything else in
// Audio/ is mechanism; this is policy, and it is where a new sound gets wired.
//
// Two halves, per AUDIO_PLAN.md §2:
//
//   Level-triggered  → CollectLevel(): re-derived from current sim state every frame.
//                      Idempotent by construction, so a rollback needs no handling.
//   Edge-triggered   → Present():      fed by PresentationEventLog, which has already
//                      deduped by (simFrame, id) so replays don't double-fire.
//
// Strictly render-side. Reads sim state, never writes it.
public sealed class GameAudio
{
    // How stale a sim frame stamp may be and still sound. Covers the case where several
    // sim Steps run inside one rendered frame (catch-up, fast-forward) — without it the
    // event would be missed entirely rather than merely late.
    private const int StampWindowFrames = 6;

    // Landing has its own land_* set now, so it no longer needs pushing above a borrowed
    // footstep. Back to 1.35 if those clips ever go and it falls back to Footstep again.
    private const float LandGain = 1.0f;

    // Footstep placeholder (see Footsteps). Cadence is speed/stride, so the strides are
    // set against *measured* top ground speed, not against config: an upright walk
    // settles at 150 px/s — the MaxAirSpeed cap governs it, NOT MaxWalkSpeed's 100 —
    // and a crouch-walk at 50, which does match CrouchMaxWalkSpeed. 50px and 25px give
    // ~3.0 and ~2.0 steps/s there. The same two speeds normalize the gain ramp, so
    // re-measure both if ground locomotion is retuned.
    private const float StridePx        = 50f;
    private const float CrouchStridePx  = 25f;
    private const float TopSpeed        = 150f;
    private const float CrouchTopSpeed  = 50f;
    private const float MinStepSpeed    = 25f;  // below this, shuffling in place is silent

    // Temporal spacing between staggered thorn growth / crumble one-shots across a rotting
    // cluster so a decaying tower sounds textured and atmospheric instead of a wall of noise.
    // Same-frame triggers still reach AudioMixer to coalesce into a single centroid voice.
    internal const int ThornGrowCooldownFrames         = 14;  // ~0.23 s
    internal const int ThornCrumbleCooldownFrames      = 16;  // ~0.27 s (fracture ticks)
    internal const int ThornCrumbleBreakCooldownFrames = 6;   // ~0.10 s (rot collapse)

    // Subtle outdoor ambience bed gains (source loops are -16 LUFS; keep well below
    // footsteps, charge cues, and combat SFX so gameplay audio stays clear on top).
    internal const float AmbientWindBaseGain   = 0.13f;
    internal const float AmbientWindMaxGain    = 0.22f;
    internal const float AmbientNatureBaseGain = 0.16f;
    internal const float AmbientNatureMinGain  = 0.09f;
    internal const float AmbientNatureCutoff   = 0.03f;

    private readonly SoundBank  _bank  = new();
    private readonly AudioMixer _mixer;

    // HitIds whose terrain strike already sounded (see Present). Bounded FIFO; render-only.
    private readonly HashSet<int> _struckHitIds = new();
    private readonly Queue<int>   _struckOrder  = new();

    // HitIds whose attack swing whoosh already sounded (see Swing). Bounded FIFO so
    // delayed heavy whooshes (Stab, AirHammer, DownAirSlash) fire once at their active-frame
    // lead time without re-triggering on subsequent frames or rollback replays. Render-only.
    private readonly HashSet<int> _swungHitIds = new();
    private readonly Queue<int>   _swungOrder  = new();

    // Last observed Entity.HitGeneration per live entity (enemies, plants, dummies, balls)
    // — same rollback-safe stamp HitFeelSystem / HitFlashSystem use. Render-only.
    private readonly Dictionary<EntityId, int>     _lastEntityHitGen  = new();
    private readonly Dictionary<EntityId, Vector2> _liveEnemies       = new();
    private readonly Dictionary<EntityId, bool>    _platePressed      = new();
    private readonly Dictionary<EntityId, bool>    _doorOpened        = new();
    private readonly Dictionary<EntityId, bool>    _crystalLit        = new();
    private readonly Dictionary<EntityId, int>     _crystalClankFlash = new();
    private readonly Dictionary<EntityId, bool>    _siegeFired        = new();
    private readonly Dictionary<EntityId, int>     _snapperPhase      = new();
    private readonly Dictionary<EntityId, byte>    _diveBirdMode      = new();
    private readonly HashSet<EntityId>             _liveEntities      = new();
    private readonly List<EntityId>                _staleEntities     = new();
    private int _lastThornPatches = -1;
    private int _lastBlockEaters  = -1;
    private int _lastThornGrowFrame    = int.MinValue;
    private int _lastThornCrumbleFrame = int.MinValue;

    // Render-only locomotion stride phase tracking for animator-synced footsteps, plus
    // per-player latched grab victim tracking so GrabLatch fires once per catch.
    private readonly Dictionary<int, float>    _lastStridePhase = new();
    private readonly Dictionary<int, int>      _strideStepSeq   = new();
    private readonly Dictionary<int, EntityId> _lastGrabVictim  = new();

    // Level-triggered outdoor ambience state computed in CollectLevel() from snapshotted
    // sim state and sustained at the camera listener in EndFrame() (non-spatial, centered).
    // Cleared in BeginFrame() / StopAll() so pausing (which skips CollectLevel) fades both
    // ambient loops out cleanly over AudioMixer.FadeSeconds and resumes on unpause.
    private bool  _ambientActive;
    private float _ambientWindGain;
    private float _ambientWindPitch;
    private float _ambientNatureGain;
    private float _ambientNaturePitch;

    public GameAudio() { _mixer = new AudioMixer(_bank); }
    public GameAudio(IAudioBackend backend) { _mixer = new AudioMixer(backend); }

    public AudioMixer Mixer   => _mixer;
    public string     Summary => _bank.Summary();

    public void Load(ContentManager content) => _bank.Load(content);

    public void BeginFrame()
    {
        _ambientActive = false;
        _mixer.BeginFrame();
    }

    public void EndFrame(Vector2 listener, float dt)
    {
        if (_ambientActive)
        {
            _mixer.Sustain(new SoundId(SoundKind.AmbientWind),
                           gain: _ambientWindGain, pitch: _ambientWindPitch, pos: listener);
            if (_ambientNatureGain > AmbientNatureCutoff)
            {
                _mixer.Sustain(new SoundId(SoundKind.AmbientNature),
                               gain: _ambientNatureGain, pitch: _ambientNaturePitch, pos: listener);
            }
        }
        _mixer.EndFrame(listener, dt);
    }

    public void StopAll()
    {
        _ambientActive = false;
        _mixer.StopAll();
        _struckHitIds.Clear();
        _struckOrder.Clear();
        _swungHitIds.Clear();
        _swungOrder.Clear();
        _lastEntityHitGen.Clear();
        _liveEnemies.Clear();
        _platePressed.Clear();
        _doorOpened.Clear();
        _crystalLit.Clear();
        _crystalClankFlash.Clear();
        _siegeFired.Clear();
        _snapperPhase.Clear();
        _diveBirdMode.Clear();
        _liveEntities.Clear();
        _staleEntities.Clear();
        _lastThornPatches = -1;
        _lastBlockEaters  = -1;
        _lastThornGrowFrame    = int.MinValue;
        _lastThornCrumbleFrame = int.MinValue;
        _lastStridePhase.Clear();
        _strideStepSeq.Clear();
        _lastGrabVictim.Clear();
    }

    // ── Edge-triggered ──────────────────────────────────────────────────────────
    // One case per PresentationKind. Adding a sound to an existing event is a line here.
    public void Present(in PresentationEvent e)
    {
        switch (e.Id.Kind)
        {
            case PresentationKind.TileBreak:
                TileBreakMix((TileType)e.Payload, out float tbGain, out float tbPitch);
                _mixer.Fire(SoundId.ForTile(SoundKind.TileBreak, e.Id.A, e.Id.B),
                            e.SimFrame, gain: tbGain, pitch: tbPitch + Jitter(e.Id.A * 31 + e.Id.B), pos: e.Position);
                break;

            case PresentationKind.TilePlace:
                _mixer.Fire(SoundId.ForTile(SoundKind.TilePlace, e.Id.A, e.Id.B),
                            e.SimFrame, gain: 0.5f, pitch: Jitter(e.Id.A * 17 + e.Id.B), pos: e.Position);
                break;

            case PresentationKind.PlayerRespawn:
                _mixer.Fire(new SoundId(SoundKind.Respawn, e.Id.A), e.SimFrame,
                            gain: 1f, pitch: 0f, pos: e.Position);
                break;

            case PresentationKind.PlayerKo:
                // Deep layered KO impact: low-pitched heavy crush + resonant blast boom.
                // Negative B discriminators keep both layers distinct from frame-stamped
                // CrushDamage and entity-id ChargedBlast triggers on the same sim frame.
                _mixer.Fire(new SoundId(SoundKind.CrushDamage, e.Id.A, -1), e.SimFrame,
                            gain: 1.0f, pitch: -0.30f, pos: e.Position);
                _mixer.Fire(new SoundId(SoundKind.ChargedBlast, e.Id.A, -2), e.SimFrame,
                            gain: 0.65f, pitch: -0.18f, pos: e.Position);
                break;

            case PresentationKind.TerrainStrike:
                // Raised on every frame the hitbox overlaps terrain, and the log dedupes
                // per (frame, id) only — so without this one slash dragging through blocks
                // re-fired the clip each frame. Once per HitId, same as Game1's sparks.
                if (!_struckHitIds.Add(e.Id.A)) break;
                _struckOrder.Enqueue(e.Id.A);
                if (_struckOrder.Count > 64) _struckHitIds.Remove(_struckOrder.Dequeue());

                _mixer.Fire(new SoundId(SoundKind.TerrainStrike, e.Id.A, e.Id.B),
                            e.SimFrame, gain: 0.7f, pitch: Jitter(e.Id.A * 13), pos: e.Position);
                break;

            case PresentationKind.Clank:
                _mixer.Fire(new SoundId(e.Payload != 0 ? SoundKind.ClankMetal : SoundKind.ClankBlast, e.Id.A, e.Id.B),
                            e.SimFrame, gain: 1f, pitch: Jitter(e.Id.A * 7 + e.Id.B), pos: e.Position);
                break;

            case PresentationKind.MassLand:
                if ((e.Payload & PresentationEvent.MassLandBodyHitBit) != 0)
                {
                    _mixer.Fire(new SoundId(SoundKind.ClodBurst, e.Id.A, e.Id.B),
                                e.SimFrame, gain: 1f, pitch: Jitter(e.Id.A * 5 + e.Id.B), pos: e.Position);
                }
                else
                {
                    int blocks = (e.Payload >> 8) & 0xFF;
                    float gain = 0.65f + 0.35f * MathF.Min(blocks / 12f, 1f);
                    _mixer.Fire(new SoundId(SoundKind.MassLand, e.Id.A, e.Id.B),
                                e.SimFrame, gain: gain, pitch: Jitter(e.Id.A * 11 + e.Id.B), pos: e.Position);
                }
                break;

            case PresentationKind.ShotBurst:
                _mixer.Fire(new SoundId(SoundKind.ShotBurst, e.Id.A, e.Id.B),
                            e.SimFrame, gain: 0.7f, pitch: Jitter(e.Id.A * 19 + e.Id.B), pos: e.Position);
                break;

            case PresentationKind.ChargedBlast:
            {
                bool heavyBlast = e.Payload >= 50;
                _mixer.Fire(new SoundId(SoundKind.ChargedBlast, e.Id.A, e.Id.B),
                            e.SimFrame,
                            gain: 1f,
                            pitch: (heavyBlast ? -0.16f : 0f) + Jitter(e.Id.A * 3 + e.Id.B),
                            pos: e.Position);
                break;
            }

            case PresentationKind.ThornGrow:
            {
                if (_lastThornGrowFrame != int.MinValue
                    && e.SimFrame > _lastThornGrowFrame
                    && e.SimFrame - _lastThornGrowFrame < ThornGrowCooldownFrames)
                    break;
                _lastThornGrowFrame = e.SimFrame;
                bool isSpike = e.Payload == ThornRot.GrowKindSpike;
                float gain  = isSpike ? 0.56f : 0.46f;
                float pitch = (isSpike ? 0.06f : -0.04f) + Jitter(e.Id.A * 29 + e.Id.B * 13 + e.SimFrame);
                _mixer.Fire(SoundId.ForTile(SoundKind.ThornGrow, e.Id.A, e.Id.B),
                            e.SimFrame, gain: gain, pitch: pitch, pos: e.Position);
                break;
            }

            case PresentationKind.ThornCrumble:
            {
                int stage = (e.Payload >> 8) & 0xFF;
                bool isBreak = stage >= ThornRot.CrumbleStageBreak;
                int cooldown = isBreak ? ThornCrumbleBreakCooldownFrames : ThornCrumbleCooldownFrames;
                if (_lastThornCrumbleFrame != int.MinValue
                    && e.SimFrame > _lastThornCrumbleFrame
                    && e.SimFrame - _lastThornCrumbleFrame < cooldown)
                    break;
                _lastThornCrumbleFrame = e.SimFrame;
                var type = (TileType)(e.Payload & 0xFF);
                ThornCrumbleMix(type, stage, out float cGain, out float cPitch);
                _mixer.Fire(SoundId.ForTile(SoundKind.ThornCrumble, e.Id.A, e.Id.B),
                            e.SimFrame, gain: cGain,
                            pitch: cPitch + Jitter(e.Id.A * 23 + e.Id.B * 7 + stage * 11),
                            pos: e.Position);
                break;
            }
        }
    }

    // ── Level-triggered ─────────────────────────────────────────────────────────
    // Called once per rendered frame against final sim state. Every sound here answers
    // "could I tell from a paused frame that this should be sounding?" with yes.
    //
    // Note the one-shots below are *also* derived rather than evented. Each keys its
    // dedup on a frame the sim already stamped (a hit frame, a state-entry frame, a
    // projectile's age), so the same event re-derives to the same (frame, id) after a
    // rollback and fires exactly once — plan §2a, the frame-stamp promotion. No sim
    // change was needed for any of them.
    public void CollectLevel(Simulation sim, CharacterAnimator primaryAnim = null,
                             IReadOnlyList<CharacterAnimator> secondaryAnims = null)
    {
        Player(sim, sim.Player, 0, primaryAnim);
        var secondaries = sim.SecondaryPlayers;
        for (int i = 0; i < secondaries.Count; i++)
        {
            var anim = secondaryAnims != null && i < secondaryAnims.Count ? secondaryAnims[i] : null;
            Player(sim, secondaries[i].Player, i + 1, anim);
        }

        EntityHitsAndDeaths(sim);
        Plants(sim);
        TutorialProps(sim);
        Eruptions(sim);
        PeelSnaps(sim);
        Ambient(sim);
        // TNT fuse tension rumble in the last half of the countdown (level-triggered).
        foreach (var e in sim.Entities)
        {
            if (e is not TntExplosive tnt || tnt.IsDead || tnt.Detonated) continue;
            float u = tnt.FuseFraction;
            if (u <= 0.45f) continue;
            float ramp = (u - 0.45f) / 0.55f;
            _mixer.Sustain(new SoundId(SoundKind.SiegeCharge, tnt.Id.Index, tnt.Id.Generation),
                           gain:  0.16f + 0.44f * ramp,
                           pitch: -0.25f + 0.65f * ramp,
                           pos:   tnt.Body.Position);
        }
    }

    // TNT summon charge loop + release throw cue (TntSummonAction).
    private void TntChargeAndRelease(PlayerCharacter p, int index)
    {
        if (p.CurrentAction is not TntSummonAction) return;
        var vars = p.CurrentActionVars;
        if (!vars.TntReleased)
        {
            float c = MathHelper.Clamp(vars.ChargeTime, 0f, 1f);
            _mixer.Sustain(SoundId.ForPlayer(SoundKind.EruptCharge, index),
                           gain:  0.16f + 0.28f * c,
                           pitch: -0.20f + 0.55f * c,
                           pos:   p.Body.Position);
        }
        else if (vars.TntSpawned)
        {
            int framesAfterSpawn = (int)MathF.Round((vars.TntReleaseTime - TntSummonAction.ReleaseSpawnTime) / Simulation.FixedDt);
            if (framesAfterSpawn >= 0 && framesAfterSpawn <= StampWindowFrames)
            {
                int spawnFrame = p.Frame - framesAfterSpawn;
                _mixer.Fire(new SoundId(SoundKind.Throw, index, spawnFrame),
                            simFrame: spawnFrame,
                            gain:     0.72f,
                            pitch:    -0.12f + Jitter(spawnFrame * 7 + index * 13),
                            pos:      p.Body.Position);
            }
        }
    }

    private void Player(Simulation sim, PlayerCharacter p, int index, CharacterAnimator anim)
    {
        if (p == null) return;
        WallScrape(p, index);
        GroundBrace(p, index);
        CombatCharge(p, index);
        TntChargeAndRelease(p, index);
        BuildLoops(p, index);
        PeelTension(p, index);
        AbsorbHum(p, index);
        HitConnect(sim, p, index);
        SpikeHurt(sim, p, index);
        ArmorHit(p, index);
        CrushDamage(p, index);
        Throw(p, index);
        GuardRaise(p, index);
        GuardBlock(p, index);
        GuardParry(p, index);
        Swing(p, index);
        Pulse(p, index);
        Burst(p, index);
        GrabWhiff(p, index);
        GrabLatch(p, index);
        Jump(p, index);
        DoubleJump(p, index);
        WallJump(p, index);
        LedgeJump(p, index);
        LedgeGrab(p, index);
        Dash(p, index);
        Tumble(p, index);
        ClimbEffort(p, index);
        Land(p, index);
        Footsteps(p, index, anim);
    }

    // Per-material pitch/gain shaping on TileBreak (PresentationEvent.Payload carries TileType)
    // so stone, dirt, sand, foam, spike, and bedrock read distinctly even before per-material
    // clip banks are split out.
    private static void TileBreakMix(TileType type, out float gain, out float pitch)
    {
        switch (type)
        {
            case TileType.Hardened:
            case TileType.Root:
            case TileType.Obsidian:
                gain = 1.00f; pitch = -0.18f; break;
            case TileType.Wood:
            case TileType.Planks:
                gain = 0.88f; pitch = -0.10f; break;
            case TileType.Dirt:
            case TileType.Mud:
                gain = 0.85f; pitch = -0.05f; break;
            case TileType.Sand:
            case TileType.Gravel:
                gain = 0.72f; pitch =  0.16f; break;
            case TileType.Leaves:
                gain = 0.58f; pitch =  0.24f; break;
            case TileType.Foam:
                gain = 0.60f; pitch =  0.28f; break;
            case TileType.Spike:
                gain = 0.80f; pitch =  0.22f; break;
            default: // Stone, Cobblestone, Brick, Ore, Magma
                gain = 0.90f; pitch =  0.00f; break;
        }
    }

    // Progressive crumbling mix for thorn rot: hairline fractures start light & crisp,
    // deepening through mid-fracture to a fuller dry soil collapse, tinted gently by
    // block material without pitch-warping the organic soil foley clips.
    private static void ThornCrumbleMix(TileType type, int stage, out float gain, out float pitch)
    {
        gain = stage switch
        {
            <= 1 => 0.36f,
            2    => 0.50f,
            _    => 0.70f,
        };
        float stagePitch = stage switch
        {
            <= 1 =>  0.07f,
            2    =>  0.00f,
            _    => -0.07f,
        };
        float matPitch = type switch
        {
            TileType.Sand or TileType.Gravel or TileType.Foam or TileType.Leaves =>  0.08f,
            TileType.Dirt or TileType.Mud or TileType.Wood or TileType.Planks    =>  0.00f,
            _                                                                    => -0.04f,
        };
        pitch = stagePitch + matPitch;
    }

    // Outdoor nature soundscape (wind + leaves/grass + sunlit woodland ambience).
    // Pure function of snapshotted sim state (open sky above player, height above terrain,
    // movement speed, and slow deterministic breeze cycle on sim.Frame) — rollback-safe.
    private void Ambient(Simulation sim)
    {
        if (sim == null) return;
        _ambientActive = true;

        float openSky     = 1f;
        float airExposure = 0f;
        var p = sim.Player;
        if (p != null && sim.Chunks != null)
        {
            var chunks = sim.Chunks;
            int gtx = (int)MathF.Floor(p.Body.Position.X / Chunk.TileSize);
            int gty = (int)MathF.Floor(p.Body.Position.Y / Chunk.TileSize);

            // Look up to 18 tiles overhead for a solid ceiling (roofed rooms / Depths).
            int ceilingDist = 18;
            for (int dy = 1; dy <= 18; dy++)
            {
                if (chunks.IsSolidCell(gtx, gty - dy))
                {
                    ceilingDist = dy;
                    break;
                }
            }
            openSky = ceilingDist >= 18 ? 1f : 0.25f + 0.75f * (ceilingDist / 18f);

            // Look up to 16 tiles below for solid ground so wind swells gently high in the sky.
            int groundDist = 16;
            for (int dy = 1; dy <= 16; dy++)
            {
                if (chunks.IsSolidCell(gtx, gty + dy))
                {
                    groundDist = dy;
                    break;
                }
            }
            float heightFactor = MathHelper.Clamp((groundDist - 2f) / 14f, 0f, 1f);
            float speedFactor  = MathHelper.Clamp(p.Body.Velocity.Length() / 420f, 0f, 1f);
            airExposure = MathHelper.Clamp(0.65f * heightFactor + 0.35f * speedFactor, 0f, 1f);
        }

        // Slow deterministic breeze swell (~26 s period at 60 Hz).
        float breath = MathF.Sin(sim.Frame * 0.004f);

        float windGain = (AmbientWindBaseGain + (AmbientWindMaxGain - AmbientWindBaseGain) * airExposure)
                       * (0.45f + 0.55f * openSky)
                       + 0.015f * breath;
        float natureGain = (AmbientNatureBaseGain - (AmbientNatureBaseGain - AmbientNatureMinGain) * airExposure * 0.6f)
                         * (openSky * openSky)
                         - 0.010f * breath;

        _ambientWindGain    = MathHelper.Clamp(windGain,   0.04f, 0.26f);
        _ambientWindPitch   = MathHelper.Clamp(-0.06f * (1f - openSky) + 0.05f * airExposure + 0.015f * breath, -0.15f, 0.15f);
        _ambientNatureGain  = MathHelper.Clamp(natureGain, 0.00f, 0.22f);
        _ambientNaturePitch = 0f;
    }

    // Continuous prerequisite: the movement state is a wall slide. Gain and pitch ride
    // slide speed, so the clip is sourced neutral and shaped here.
    private void WallScrape(PlayerCharacter p, int index)
    {
        if (p.CurrentState == null) return;
        var tag = p.CurrentState.AnimationTag;
        if (tag != AnimTag.WallSlide && tag != AnimTag.ZTrunkSlide) return;

        float speed = MathF.Abs(p.Body.Velocity.Y);
        if (speed < 30f) return;                       // resting against a wall is silent

        float t = MathF.Min(speed / 420f, 1f);
        // Bark (a trunk slide) reads warmer and lower than a stone wall.
        float bark = tag == AnimTag.ZTrunkSlide ? -0.12f : 0f;
        _mixer.Sustain(SoundId.ForPlayer(SoundKind.WallScrape, index),
                       gain:  0.25f + 0.55f * t,
                       pitch: -0.15f + 0.35f * t + bark,
                       pos:   p.Body.Position);
    }

    // Continuous prerequisite: grounded movement shoving back hard against an external
    // force (e.g. walking and absorbing a stab without going flying). Shares the exact
    // GroundBrace.TrySample detector with MotionFxSystem's gravel spray.
    private void GroundBrace(PlayerCharacter p, int index)
    {
        if (!MTile.GroundBrace.TrySample(p, out float intensity, out _)) return;

        _mixer.Sustain(SoundId.ForPlayer(SoundKind.GroundBrace, index),
                       gain:  0.30f + 0.60f * intensity,
                       pitch: -0.15f + 0.25f * intensity,
                       pos:   p.Body.Position);
    }

    // CombatState already stamps the frame of the last hit and its impulse, so the sound
    // needs no event: the stamp IS the identity. Louder hits are louder and lower.
    private void HitConnect(Simulation sim, PlayerCharacter p, int index)
    {
        var c = p.Combat;
        if (c == null || c.LastHitFrame <= 0) return;
        // RegisterThrown routes through OnHitRegistered; Throw() below owns its sound.
        if (c.LastThrowFrame == c.LastHitFrame) return;
        // Ground/wall spike contact owns its distinct hurt noise in SpikeHurt() below.
        if (sim != null && sim.SpikeLastHitFrame(p.Id) == c.LastHitFrame) return;
        int age = p.Frame - c.LastHitFrame;
        if (age < 0 || age > StampWindowFrames) return;

        float t     = MathF.Min(c.LastHitImpulse / 675f, 1f);
        float gain  = 0.55f + 0.45f * t;
        float pitch = 0.1f - 0.25f * t;

        // Finisher / heavy / sweet-spot hitstop tiers (>= 0.12s, i.e. 8f+) get extra punch
        // and weight; 3f pokes and 5f mids stay crisp without overloading the low end.
        if (c.LastHitWasSweet)
        {
            gain  = MathF.Min(1f, gain * 1.22f);
            pitch -= 0.09f;
        }
        else if (c.LastHitStopSeconds >= 0.12f)
        {
            gain  = MathF.Min(1f, gain * 1.15f);
            pitch -= 0.06f;
        }

        // A late block landed this same hit (GuardBlock below carries the contact), so
        // the hit clip is only mixed in by how much actually got through: a block that
        // just missed the window is all shield and no hit, a saturated one is both.
        if (c.LastBlockFrame == c.LastHitFrame)
        {
            gain *= c.LastBlockLeak;
            if (gain < 0.08f) return;
        }

        _mixer.Fire(new SoundId(SoundKind.HitConnect, index, c.LastHitFrame),
                    simFrame: c.LastHitFrame,
                    gain:     gain,
                    pitch:    pitch,
                    pos:      p.Body.Position);
    }

    // Ground/wall spike damage contact: SpikeContactSystem stamps the exact frame in its
    // snapshotted cooldown table, and Combat.LastHitFrame matches only when the hit actually
    // landed (not parried, invulnerable, or superarmored). Rollback-safe via the same frame stamp.
    private void SpikeHurt(Simulation sim, PlayerCharacter p, int index)
    {
        var c = p.Combat;
        if (sim == null || c == null || c.LastHitFrame <= 0) return;
        if (sim.SpikeLastHitFrame(p.Id) != c.LastHitFrame) return;
        int age = p.Frame - c.LastHitFrame;
        if (age < 0 || age > StampWindowFrames) return;

        float t     = MathF.Min(c.LastHitImpulse / 675f, 1f);
        float gain  = 0.84f + 0.16f * t;
        float pitch = 0.02f - 0.08f * t + Jitter(c.LastHitFrame * 11 + index * 17);

        if (c.LastBlockFrame == c.LastHitFrame)
        {
            gain *= c.LastBlockLeak;
            if (gain < 0.08f) return;
        }

        _mixer.Fire(new SoundId(SoundKind.SpikeHurt, index, c.LastHitFrame),
                    simFrame: c.LastHitFrame,
                    gain:     gain,
                    pitch:    pitch,
                    pos:      p.Body.Position);
    }

    // Armored hit (CombatState.LastArmorHitFrame): superarmor absorbed the flinch, so
    // LastHitFrame did not advance. Fire a damped metallic/stone thud deduped on
    // (index, LastArmorHitFrame).
    private void ArmorHit(PlayerCharacter p, int index)
    {
        var c = p.Combat;
        if (c == null || c.LastArmorHitFrame <= 0) return;
        int age = p.Frame - c.LastArmorHitFrame;
        if (age < 0 || age > StampWindowFrames) return;

        _mixer.Fire(new SoundId(SoundKind.ClankMetal, index, c.LastArmorHitFrame),
                    simFrame: c.LastArmorHitFrame,
                    gain:     0.75f,
                    pitch:    -0.18f + Jitter(c.LastArmorHitFrame * 7 + index * 13),
                    pos:      p.Body.Position);
    }

    // Terrain crush / wall-pin damage (PlayerCharacter.LastCrushFrame / LastWavePinFrame).
    private void CrushDamage(PlayerCharacter p, int index)
    {
        int crushFrame = Math.Max(p.LastCrushFrame, p.LastWavePinFrame);
        if (crushFrame <= 0) return;
        int age = p.Frame - crushFrame;
        if (age < 0 || age > StampWindowFrames) return;

        _mixer.Fire(new SoundId(SoundKind.CrushDamage, index, crushFrame),
                    simFrame: crushFrame,
                    gain:     1.0f,
                    pitch:    -0.35f + Jitter(crushFrame * 7 + index * 13),
                    pos:      p.Body.Position);
    }

    // Victim flung by a grab throw (CombatState.LastThrowFrame). Separate from HitConnect
    // above so throws play the throw whoosh rather than a punch impact.
    private void Throw(PlayerCharacter p, int index)
    {
        var c = p.Combat;
        if (c == null || c.LastThrowFrame <= 0) return;
        int age = p.Frame - c.LastThrowFrame;
        if (age < 0 || age > StampWindowFrames) return;

        _mixer.Fire(new SoundId(SoundKind.Throw, index, c.LastThrowFrame),
                    simFrame: c.LastThrowFrame,
                    gain:     0.85f,
                    pitch:    Jitter(c.LastThrowFrame * 5 + index * 17),
                    pos:      p.Body.Position);
    }

    // Raising the bronze guard shield (GuardAction entry). GuardAction does not advance
    // ActionVars.TimeInState, so edge-detect strictly on the state transition.
    private void GuardRaise(PlayerCharacter p, int index)
    {
        if (p.CurrentAction is not GuardAction) return;
        if (p.GetPreviousAction(1) is GuardAction) return;
        _mixer.Fire(new SoundId(SoundKind.GuardRaise, index, p.Frame),
                    simFrame: p.Frame,
                    gain:     0.65f,
                    pitch:    Jitter(p.Frame * 11 + index * 5),
                    pos:      p.Body.Position);
    }

    // A LATE block: the stance met the hit but the window had closed, so part of it
    // leaked and the guard broke (CombatState.LastBlockFrame — the same kind of sim-side
    // stamp HitConnect keys off, so no event). The clip is a dull thump with a crack
    // in it; it sinks lower the more leaked, so a near-miss block sounds solid and a
    // held-forever one sounds like it is giving way. HitConnect above hands the hit
    // clip back by the same leak, so the two never stack into one louder hit.
    private void GuardBlock(PlayerCharacter p, int index)
    {
        var c = p.Combat;
        if (c == null || c.LastBlockFrame <= 0) return;
        int age = p.Frame - c.LastBlockFrame;
        if (age < 0 || age > StampWindowFrames) return;

        _mixer.Fire(new SoundId(SoundKind.GuardBlock, index, c.LastBlockFrame),
                    simFrame: c.LastBlockFrame,
                    gain:     0.8f,
                    pitch:    -0.3f * c.LastBlockLeak + Jitter(c.LastBlockFrame),
                    pos:      p.Body.Position);
    }

    // A PERFECT block: the hit was absorbed outright (CombatState.LastParryFrame). This
    // is the reward sound, so it gets its own clip — a bright struck-metal ting that
    // rings on after the contact — and sits a touch above the hit in the mix. A
    // charged parry (GuardRetaliate armed) is pitched up so the counter being
    // available is audible before the player looks for it.
    private void GuardParry(PlayerCharacter p, int index)
    {
        var c = p.Combat;
        if (c == null || c.LastParryFrame <= 0) return;
        int age = p.Frame - c.LastParryFrame;
        if (age < 0 || age > StampWindowFrames) return;

        _mixer.Fire(new SoundId(SoundKind.GuardParry, index, c.LastParryFrame),
                    simFrame: c.LastParryFrame,
                    gain:     0.9f,
                    pitch:    (c.LastParryCharged ? 0.15f : 0f) + Jitter(c.LastParryFrame),
                    pos:      p.Body.Position);
    }

    // Attack whoosh: fast slashes fire on Enter, while long-windup heavies delay until just
    // before their hitbox opens so the whoosh peaks on the actual strike (and wind-up cancels
    // never play a phantom whoosh). Keyed & deduped on deterministic ActionVars.HitId.
    private void Swing(PlayerCharacter p, int index)
    {
        var action = p.CurrentAction;
        if (!IsSwing(action)) return;

        float triggerAt = SwingTriggerSeconds(action);
        float elapsed   = p.CurrentActionVars.TimeInState;
        int   hitId     = p.CurrentActionVars.HitId;

        if (triggerAt > 0f)
        {
            if (elapsed < triggerAt) return;
            if (hitId > 0)
            {
                if (!MarkSwung(hitId)) return;
            }
            else if (elapsed >= triggerAt + Simulation.FixedDt * 1.5f)
            {
                return;
            }
        }
        else
        {
            bool entered = !ReferenceEquals(action, p.GetPreviousAction(1))
                        || elapsed <= Simulation.FixedDt * 1.5f;
            if (!entered) return;
            if (hitId > 0 && !MarkSwung(hitId)) return;
        }

        int key   = hitId > 0 ? hitId : p.Frame;
        var kind  = SwingKind(action);
        float gain  = kind == SoundKind.GuardRetaliate ? 0.85f : 0.6f;
        float pitch = (kind == SoundKind.GuardRetaliate ? 0.12f : 0f) + Jitter(key * 13);
        _mixer.Fire(new SoundId(kind, index, key),
                    simFrame: p.Frame, gain: gain, pitch: pitch, pos: p.Body.Position);
    }

    private bool MarkSwung(int hitId)
    {
        if (!_swungHitIds.Add(hitId)) return false;
        _swungOrder.Enqueue(hitId);
        if (_swungOrder.Count > 64) _swungHitIds.Remove(_swungOrder.Dequeue());
        return true;
    }

    // TimeInState (seconds) at which an attack's swing whoosh fires. Fast slashes (4-8f
    // startup) already peak around their active frames when triggered on Enter; long-windup
    // heavies (10-15f startup) delay so clip onset/peak lands on HurtboxStartTime instead of
    // whooshing during the motionless coil.
    internal static float SwingTriggerSeconds(ActionState a) => a switch
    {
        // Stab startup = 180 ms (10.8f); stab_01..02 onset ~35 ms, peak ~52 ms -> fire @ 135 ms.
        StabAction      => MathF.Max(0f, FrameData.StabAction.Startup - 0.045f),
        // AirHammer startup = 250 ms (15f); air_hammer_01..03 onset ~75 ms, peak ~117 ms -> fire @ 150 ms.
        AirHammerAction => MathF.Max(0f, FrameData.AirHammerAction.Startup - 0.100f),
        // swipe_thrump_01..03 peak ~25 ms in (short air "whup", then the thump): fire so the
        // thump lands on the first active frame.
        UpSwipeAction   => MathF.Max(0f, FrameData.UpSwipeAction.Startup - 0.025f),
        BackSwipeAction => MathF.Max(0f, FrameData.BackSwipeAction.Startup - 0.025f),
        // DownAirSlash startup = 167 ms (10f) -> fire @ 132 ms (35 ms lead).
        DownAirSlash    => MathF.Max(0f, FrameData.DownAirSlash.Startup - 0.035f),
        _               => 0f,
    };

    private static bool IsSwing(ActionState a) => a is SlashLikeAction || a is StabAction || a is AirWhipKick || a is AirHammerAction || a is SwipeStrikeAction;

    // Which family's clips a swing plays. The whip kick and every other slash use the
    // generic light set; the rest fall back to it (SoundKinds.Fallback) when unsourced.
    private static SoundKind SwingKind(ActionState a) => a switch
    {
        GuardRetaliateAction      => SoundKind.GuardRetaliate,
        GroundSlash3 or AirSlash2 => SoundKind.SwingHeavy,
        DashSlash                 => SoundKind.DashSlash,
        StabAction                => SoundKind.Stab,
        AirHammerAction           => SoundKind.AirHammer,
        SwipeStrikeAction         => SoundKind.SwipeThrump,
        AirWhipKick               => SoundKind.WhipKick,
        _                         => SoundKind.Swing,
    };

    private static bool EnteredAction<T>(PlayerCharacter p) where T : ActionState
    {
        var action = p.CurrentAction;
        if (action is not T) return false;
        return !ReferenceEquals(action, p.GetPreviousAction(1))
            || p.CurrentActionVars.TimeInState <= Simulation.FixedDt * 1.5f;
    }

    // Pulse ring (PulseAction) — circle gesture shockwave.
    private void Pulse(PlayerCharacter p, int index)
    {
        if (!EnteredAction<PulseAction>(p)) return;
        int key = p.CurrentActionVars.HitId > 0 ? p.CurrentActionVars.HitId : p.Frame;
        _mixer.Fire(new SoundId(SoundKind.Pulse, index, key),
                    simFrame: p.Frame, gain: 0.85f, pitch: Jitter(key * 11), pos: p.Body.Position);
    }

    // Burst (BurstAction) — RMB shove during combat wind-up.
    private void Burst(PlayerCharacter p, int index)
    {
        if (!EnteredAction<BurstAction>(p)) return;
        int key = p.CurrentActionVars.HitId > 0 ? p.CurrentActionVars.HitId : p.Frame;
        _mixer.Fire(new SoundId(SoundKind.Burst, index, key),
                    simFrame: p.Frame, gain: 0.85f, pitch: Jitter(key * 17), pos: p.Body.Position);
    }

    // Grab reach/attempt (GrabAction entry) and grab latch on the victim (GrabbedState entry).
    private void GrabWhiff(PlayerCharacter p, int index)
    {
        if (!EnteredAction<GrabAction>(p)) return;
        _mixer.Fire(new SoundId(SoundKind.GrabWhiff, index, p.Frame),
                    simFrame: p.Frame, gain: 0.45f, pitch: 0.10f + Jitter(p.Frame * 5), pos: p.Body.Position);
    }

    // Successful grab latch: fires once when GrabAction locks onto any victim (player,
    // enemy, or dummy) via ActionVars.GrabVictim transitioning from None to a live id.
    private void GrabLatch(PlayerCharacter p, int index)
    {
        if (p.CurrentAction is not GrabAction)
        {
            _lastGrabVictim.Remove(index);
            return;
        }

        var victim = p.CurrentActionVars.GrabVictim;
        if (victim.IsNone)
        {
            _lastGrabVictim.Remove(index);
            return;
        }

        if (_lastGrabVictim.TryGetValue(index, out var prev) && prev == victim) return;
        _lastGrabVictim[index] = victim;

        _mixer.Fire(new SoundId(SoundKind.GrabLatch, index, (victim.Index << 16) ^ victim.Generation),
                    simFrame: p.Frame,
                    gain:     0.85f,
                    pitch:    Jitter(p.Frame * 7 + victim.Index * 13),
                    pos:      p.Body.Position);
    }

    // Hand slap on stone when latching onto a ledge.
    private void LedgeGrab(PlayerCharacter p, int index)
    {
        if (p.CurrentState is not LedgeGrabState) return;
        if (p.GetPreviousState(1) is LedgeGrabState) return;
        _mixer.Fire(new SoundId(SoundKind.LedgeGrab, index, p.Frame),
                    simFrame: p.Frame, gain: 0.55f, pitch: 0.20f + Jitter(p.Frame * 13), pos: p.Body.Position);
    }

    // Entering a tumble after a heavy knockback launch.
    private void Tumble(PlayerCharacter p, int index)
    {
        if (p.CurrentState is not TumbleState) return;
        if (p.GetPreviousState(1) is TumbleState) return;
        _mixer.Fire(new SoundId(SoundKind.Tumble, index, p.Frame),
                    simFrame: p.Frame, gain: 0.55f, pitch: -0.20f + Jitter(p.Frame * 9), pos: p.Body.Position);
    }

    // Combat LMB wind-up charge loop + sweet-spot opening ping (RecoveryAction).
    private void CombatCharge(PlayerCharacter p, int index)
    {
        if (p.CurrentAction is not RecoveryAction) return;
        var vars = p.CurrentActionVars;
        if (!vars.Charging) return;

        float t    = vars.TimeInState;
        float frac = RecoveryAction.ChargeFraction(t);
        bool  sweet = RecoveryAction.InSweetSpot(t);
        if (frac > 0.04f)
        {
            _mixer.Sustain(SoundId.ForPlayer(SoundKind.ChargeLoop, index),
                           gain:  0.12f + 0.24f * frac + (sweet ? 0.06f : 0f),
                           pitch: -0.25f + 0.55f * frac + (sweet ? 0.10f : 0f),
                           pos:   p.Body.Position);
        }

        // Edge-triggered sweet-spot ping, keyed on the deterministic frame the window opened
        // so catch-up multi-stepping never misses it and rollbacks never double-fire it.
        if (sweet)
        {
            int framesIntoSweet = (int)MathF.Round((t - RecoveryAction.ChargeRampSeconds) / Simulation.FixedDt);
            if (framesIntoSweet >= 0 && framesIntoSweet <= StampWindowFrames)
            {
                int sweetFrame = p.Frame - framesIntoSweet;
                _mixer.Fire(new SoundId(SoundKind.SweetSpotPing, index, sweetFrame),
                            simFrame: sweetFrame, gain: 0.40f, pitch: 0f, pos: p.Body.Position);
            }
        }
    }

    // Terrain building loops: eruption charge whine (Ramping / Peak / Overheld) and
    // granular paint hiss while actively painting funded mass.
    private void BuildLoops(PlayerCharacter p, int index)
    {
        if (p.CurrentAction is not BlockPaintAction) return;
        var vars   = p.CurrentActionVars;
        var meters = p.Abilities?.Meters;
        if (meters == null) return;

        if (vars.ChargeGesture)
        {
            float frac = meters.ChargeFraction;
            if (frac <= 0.05f) return;
            float pitch = meters.Phase switch
            {
                ChargePhase.Peak     => 0.35f,
                ChargePhase.Overheld => 0.48f + 0.06f * MathF.Sin(p.Frame * 0.45f),
                _                    => -0.25f + 0.55f * frac,
            };
            float gain = meters.Phase == ChargePhase.Overheld
                ? 0.34f
                : 0.14f + 0.20f * frac;
            _mixer.Sustain(SoundId.ForPlayer(SoundKind.EruptCharge, index),
                           gain: gain, pitch: pitch, pos: vars.BallPos);
        }
        else if (meters.BuildMove > 0.1f || meters.Build > 0.1f)
        {
            float speed = vars.BallVel.Length();
            if (speed < 15f) return;
            float t = MathF.Min(speed / 500f, 1f);
            _mixer.Sustain(SoundId.ForPlayer(SoundKind.PaintHiss, index),
                           gain: 0.18f + 0.30f * t, pitch: -0.10f + 0.25f * t, pos: vars.BallPos);
        }
    }

    // Block-grab peel tether strain loop (ActionVars.PeelStrain 0..1).
    private void PeelTension(PlayerCharacter p, int index)
    {
        if (p.CurrentAction is not BlockGrabAction) return;
        float strain = p.CurrentActionVars.PeelStrain;
        if (strain <= 0.05f) return;

        _mixer.Sustain(SoundId.ForPlayer(SoundKind.PeelTension, index),
                       gain:  0.20f + 0.50f * strain,
                       pitch: -0.20f + 0.50f * strain,
                       pos:   p.Body.Position);
    }

    // The absorb heal's wind-up: a hum that swells and climbs a little with progress. Broken off
    // or paid out it just fades (the torn-out blocks' own TileBreak is the payoff).
    private void AbsorbHum(PlayerCharacter p, int index)
    {
        if (!p.IsAlive || p.Abilities.Absorb is not { On: true, Gulped: false, Progress: > 0f } heal) return;
        _mixer.Sustain(SoundId.ForPlayer(SoundKind.AbsorbHum, index),
                       gain:  0.25f + 0.40f * heal.Progress,
                       pitch: -0.16f + 0.40f * heal.Progress,      // octaves: about -2 to +3 semitones
                       pos:   p.Body.Position);
    }

    // Entering a jump state is an edge, but a derivable one: the state ring is snapshotted,
    // so "current is a jump, previous frame was not" re-derives identically after a
    // rollback. Keyed on the entry frame, which is what makes it fire once.
    private void Jump(PlayerCharacter p, int index)
    {
        if (!IsJump(p.CurrentState)) return;
        if (IsJump(p.GetPreviousState(1))) return;     // already sounded on entry

        _mixer.Fire(new SoundId(SoundKind.Jump, index, p.Frame),
                    simFrame: p.Frame, gain: 0.7f, pitch: Jitter(p.Frame), pos: p.Body.Position);
    }

    // Landing: the air→ground transition, derived from the snapshotted state ring the
    // same way the jumps are. Only genuinely airborne previous states count — finishing a
    // stair climb, mantle, ledge pull, parkour vault, or grab release is not a landing.
    // Tiny 1-tile step-downs while descending stairs produce small impulses (< 165): treat
    // those as a quiet footstep (or silent below 60) rather than blasting a heavy thud.
    private void Land(PlayerCharacter p, int index)
    {
        if (!p.IsGrounded) return;
        var prev = p.GetPreviousState(1);
        if (!IsAirborneForLand(prev)) return;

        float imp = p.Body.LastImpulseMagnitude;
        if (imp < 60f) return;
        if (imp < 165f)
        {
            _mixer.Fire(new SoundId(SoundKind.Footstep, index, p.Frame),
                        simFrame: p.Frame,
                        gain:     0.28f + 0.14f * ((imp - 60f) / 105f),
                        pitch:    -0.05f + Jitter(p.Frame * 11),
                        pos:      p.Body.Position);
            return;
        }

        float t = MathF.Min((imp - 165f) / 535f, 1f);
        _mixer.Fire(new SoundId(SoundKind.Land, index, p.Frame),
                    simFrame: p.Frame,
                    gain:     LandGain * (0.30f + 0.65f * t),
                    pitch:    -0.08f - 0.16f * t,
                    pos:      p.Body.Position);
    }

    private static bool IsAirborneForLand(MovementState s) => s is
        FallingState or JumpingState or DoubleJumpingState or CoveredJumpState
        or WallJumpingState or LedgeJumpState or WallSlidingState or WaterWallSlideState
        or ZTrunkSlideState or ZTrunkJumpState
        or DashState or TumbleState or StunnedState or DropdownState;

    // Entering a double jump is its own sound — airier than the ground push-off, and the
    // clip set distinguishes them, so the generic jump set below deliberately excludes it.
    private void DoubleJump(PlayerCharacter p, int index)
    {
        if (p.CurrentState is not DoubleJumpingState) return;
        if (p.GetPreviousState(1) is DoubleJumpingState) return;

        _mixer.Fire(new SoundId(SoundKind.DoubleJump, index, p.Frame),
                    simFrame: p.Frame, gain: 0.7f, pitch: Jitter(p.Frame), pos: p.Body.Position);
    }

    // Wall kick push-off (falls back to Jump until dedicated wall_jump_* clips land).
    private void WallJump(PlayerCharacter p, int index)
    {
        if (p.CurrentState is not (WallJumpingState or ZTrunkJumpState)) return;
        if (p.GetPreviousState(1) is WallJumpingState or ZTrunkJumpState) return;

        _mixer.Fire(new SoundId(SoundKind.WallJump, index, p.Frame),
                    simFrame: p.Frame, gain: 0.7f, pitch: 0.08f + Jitter(p.Frame * 5), pos: p.Body.Position);
    }

    // Launching off a grabbed ledge (falls back to Jump until ledge_jump_* clips land).
    private void LedgeJump(PlayerCharacter p, int index)
    {
        if (p.CurrentState is not LedgeJumpState) return;
        if (p.GetPreviousState(1) is LedgeJumpState) return;

        _mixer.Fire(new SoundId(SoundKind.LedgeJump, index, p.Frame),
                    simFrame: p.Frame, gain: 0.65f, pitch: 0.05f + Jitter(p.Frame * 11), pos: p.Body.Position);
    }

    // Entering an air dash: a short burst of air, distinct from the double jump it
    // replaces mid-air. Same state-entry derivation as the jumps.
    private void Dash(PlayerCharacter p, int index)
    {
        if (p.CurrentState is not DashState) return;
        if (p.GetPreviousState(1) is DashState) return;

        _mixer.Fire(new SoundId(SoundKind.Dash, index, p.Frame),
                    simFrame: p.Frame, gain: 0.7f, pitch: Jitter(p.Frame * 3), pos: p.Body.Position);
    }

    // Effort grunt on a climb that costs something: hauling over a ledge or mantling.
    // Same state-entry derivation as the jumps.
    private void ClimbEffort(PlayerCharacter p, int index)
    {
        if (!IsEffortClimb(p.CurrentState)) return;
        if (IsEffortClimb(p.GetPreviousState(1))) return;

        _mixer.Fire(new SoundId(SoundKind.Grunt, index, p.Frame),
                    simFrame: p.Frame, gain: 0.65f, pitch: Jitter(p.Frame * 7), pos: p.Body.Position);
    }

    private static bool IsEffortClimb(MovementState s) => s is LedgePullState || s is MantleState;

    // Footsteps: when a CharacterAnimator is present and running a locomotion gait clip
    // (Walk / WalkBack / Run / CrouchWalk), sync step triggers directly to its [0,1)
    // stride phase crossings (0.0 and 0.5) so footsteps line up with the visible feet
    // (AUDIO_PLAN.md §9). Without an animator (headless tests), falls back to distance
    // buckets derived from sim position.
    private void Footsteps(PlayerCharacter p, int index, CharacterAnimator anim)
    {
        if (!p.IsGrounded) { _lastStridePhase.Remove(index); return; }

        bool crouched = p.CurrentState is CrouchedState;
        if (!crouched && p.CurrentState is not StandingState) { _lastStridePhase.Remove(index); return; }

        float vx    = p.Body.Velocity.X;
        float speed = MathF.Abs(vx);
        if (speed < MinStepSpeed) { _lastStridePhase.Remove(index); return; }

        float t    = MathF.Min(speed / (crouched ? CrouchTopSpeed : TopSpeed), 1f);
        float gain = (crouched ? 0.28f : 0.5f) * (0.75f + 0.35f * t);

        if (anim != null && IsGaitClip(anim.State.Clip))
        {
            float phase = anim.State.Phase;
            if (!_lastStridePhase.TryGetValue(index, out float prevPhase))
            {
                _lastStridePhase[index] = phase;
                return;
            }
            _lastStridePhase[index] = phase;

            // Detect the two foot-plant crossings per stride cycle: wrap past 1→0 or crossing 0.5.
            bool wrapped   = phase < prevPhase && (prevPhase - phase) > 0.35f;
            bool midCross  = prevPhase < 0.5f && phase >= 0.5f;
            if (!wrapped && !midCross) return;

            _strideStepSeq.TryGetValue(index, out int seq);
            seq++;
            _strideStepSeq[index] = seq;

            _mixer.Fire(new SoundId(SoundKind.Footstep, index, seq),
                        simFrame: p.Frame,
                        gain:     gain * (1f + 1.4f * Jitter(seq * 3 + index * 101)),
                        pitch:    -0.05f * t + 1.5f * Jitter(seq * 13 + 7),
                        pos:      p.Body.Position);
            return;
        }

        _lastStridePhase.Remove(index);

        // Headless / non-gait fallback: distance bucket derived from position & velocity.
        float stride     = crouched ? CrouchStridePx : StridePx;
        float x          = p.Body.Position.X;
        int   bucket     = (int)MathF.Floor(x / stride);
        int   prevBucket = (int)MathF.Floor((x - vx * Simulation.FixedDt) / stride);
        if (bucket == prevBucket) return;

        _mixer.Fire(new SoundId(SoundKind.Footstep, index, bucket),
                    simFrame: p.Frame,
                    gain:     gain * (1f + 1.6f * Jitter(bucket * 3 + index * 101)),
                    pitch:    -0.05f * t + 1.8f * Jitter(bucket * 13 + 7),
                    pos:      p.Body.Position);
    }

    private static bool IsGaitClip(AnimClip clip)
        => clip is AnimClip.Walk or AnimClip.WalkBack or AnimClip.Run or AnimClip.CrouchWalk;

    // DoubleJumpingState is excluded on purpose — it has its own clip (see DoubleJump).
    private static bool IsJump(MovementState s)
        => s is JumpingState || s is RunningJumpState || s is CoveredJumpState;

    // Non-player hits (enemies, plants, dummies, practice ball) + enemy deaths.
    // Entities have no frame clock of their own, so Entity.HitGeneration is the snapshotted
    // stamp HitFeelSystem and HitFlashSystem already edge-detect on.
    private void EntityHitsAndDeaths(Simulation sim)
    {
        var entities = sim.Entities;
        _liveEntities.Clear();
        for (int i = 0; i < entities.Count; i++)
        {
            var e = entities[i];
            if (e == null) continue;
            _liveEntities.Add(e.Id);

            if (e is EnemyEntity enemy)
            {
                if (!enemy.IsDead)
                    _liveEnemies[enemy.Id] = enemy.Body.Position;
                else if (_liveEnemies.Remove(enemy.Id))
                {
                    _mixer.Fire(new SoundId(SoundKind.EnemyDeath, enemy.Id.Index, enemy.Id.Generation),
                                simFrame: sim.Frame, gain: 0.9f,
                                pitch: Jitter(enemy.Id.Index * 7 + enemy.Id.Generation),
                                pos: enemy.Body.Position);
                }
            }

            // A spring dummy breaking apart: keyed on its break frame + break count, so every
            // render (and rollback replay) inside the first few frames dedupes to one fire.
            if (e is SpringDummy sd && sd.Broken && sd.PhaseFrames < 6)
                _mixer.Fire(new SoundId(SoundKind.EnemyDeath, sd.Id.Index, (sd.Id.Generation << 16) ^ sd.BreakCount),
                            simFrame: sim.Frame - sd.PhaseFrames, gain: 0.8f, pitch: 0.15f, pos: sd.Body.Position);

            int gen = e.HitGeneration;
            if (gen <= 0)
            {
                if (_lastEntityHitGen.ContainsKey(e.Id)) _lastEntityHitGen[e.Id] = 0;
                continue;
            }

            _lastEntityHitGen.TryGetValue(e.Id, out int last);
            if (gen == last) continue;
            _lastEntityHitGen[e.Id] = gen;
            if (gen < last) continue;

            float t = MathF.Min(e.LastHitImpulse / 675f, 1f);
            _mixer.Fire(new SoundId(SoundKind.HitConnect, e.Id.Index, (e.Id.Generation << 16) ^ gen),
                        simFrame: sim.Frame,
                        gain:     0.55f + 0.45f * t,
                        pitch:    0.1f - 0.25f * t,
                        pos:      e.Body.Position);
        }

        // Enemies removed from sim.Entities upon dying also trigger EnemyDeath once.
        if (_liveEnemies.Count > 0)
        {
            _staleEntities.Clear();
            foreach (var kv in _liveEnemies)
                if (!_liveEntities.Contains(kv.Key)) _staleEntities.Add(kv.Key);
            for (int i = 0; i < _staleEntities.Count; i++)
            {
                var id  = _staleEntities[i];
                var pos = _liveEnemies[id];
                _liveEnemies.Remove(id);
                _mixer.Fire(new SoundId(SoundKind.EnemyDeath, id.Index, id.Generation),
                            simFrame: sim.Frame, gain: 0.9f,
                            pitch: Jitter(id.Index * 7 + id.Generation), pos: pos);
            }
        }

        // Periodically drop entries for despawned entities so the table stays bounded.
        if (_lastEntityHitGen.Count > entities.Count + 32)
        {
            _staleEntities.Clear();
            foreach (var k in _lastEntityHitGen.Keys)
                if (!_liveEntities.Contains(k)) _staleEntities.Add(k);
            for (int i = 0; i < _staleEntities.Count; i++)
                _lastEntityHitGen.Remove(_staleEntities[i]);
        }
    }

    // Plants & seeds: planting feedback (entity plants + thorn/block-eater grid seeds),
    // spitter launches, snapper jaw bites, siege-pod charge rumble, and siege-pod blasts.
    private void Plants(Simulation sim)
    {
        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            var e = entities[i];
            if (e is PlantEntity plant)
            {
                if (!plant.IsDead && !plant.Spent && plant.Growth <= StampWindowFrames * Simulation.FixedDt)
                {
                    int ageFrames = (int)MathF.Round(plant.Growth / Simulation.FixedDt);
                    _mixer.Fire(new SoundId(SoundKind.SeedPlant, plant.Id.Index, plant.Id.Generation),
                                simFrame: sim.Frame - ageFrames,
                                gain:     0.75f,
                                pitch:    Jitter(plant.Id.Index * 7 + plant.Id.Generation),
                                pos:      plant.Body.Position);
                }

                if (plant is SiegePodPlant pod)
                {
                    if (pod.Charging && !pod.IsDead)
                    {
                        float c = pod.Charge01;
                        _mixer.Sustain(new SoundId(SoundKind.SiegeCharge, pod.Id.Index, pod.Id.Generation),
                                       gain:  0.25f + 0.55f * c,
                                       pitch: -0.20f + 0.55f * c,
                                       pos:   pod.Muzzle);
                    }

                    bool fired = pod.HasFired;
                    bool wasFired = _siegeFired.TryGetValue(pod.Id, out bool prevFired) && prevFired;
                    if (fired && !wasFired)
                    {
                        _mixer.Fire(new SoundId(SoundKind.SiegeBlast, pod.Id.Index, pod.Id.Generation),
                                    simFrame: sim.Frame,
                                    gain:     1.0f,
                                    pitch:    Jitter(pod.Id.Index * 13 + pod.Id.Generation),
                                    pos:      pod.Muzzle);
                    }
                    _siegeFired[pod.Id] = fired;
                }
                else if (plant is SnapperPlant snapper)
                {
                    int phase = snapper.Phase;
                    if (_snapperPhase.TryGetValue(snapper.Id, out int prevPhase) && phase == 2 && prevPhase != 2)
                    {
                        _mixer.Fire(new SoundId(SoundKind.SnapperBite, snapper.Id.Index, sim.Frame),
                                    simFrame: sim.Frame,
                                    gain:     0.85f,
                                    pitch:    Jitter(snapper.Id.Index * 5 + sim.Frame),
                                    pos:      snapper.Head);
                    }
                    _snapperPhase[snapper.Id] = phase;
                }
            }
            else if (e is DiveBirdEnemy diveBird && !diveBird.IsDead)
            {
                byte mode = (byte)diveBird.Mode;
                bool wasWindup = _diveBirdMode.TryGetValue(diveBird.Id, out byte prevMode)
                              && prevMode == (byte)DiveBirdMode.Windup;
                if (mode == (byte)DiveBirdMode.Windup && !wasWindup)
                {
                    _mixer.Fire(new SoundId(SoundKind.BirdCaw, diveBird.Id.Index, sim.Frame),
                                simFrame: sim.Frame,
                                gain:     0.86f,
                                pitch:    Jitter(diveBird.Id.Index * 11 + sim.Frame),
                                pos:      diveBird.Body.Position);
                }
                _diveBirdMode[diveBird.Id] = mode;
            }
            else if (e is SpitProjectile spit)
            {
                int ageFrames = (int)MathF.Round(spit.AgeSeconds / Simulation.FixedDt);
                if (ageFrames <= StampWindowFrames)
                {
                    _mixer.Fire(new SoundId(SoundKind.SpitterFire, spit.Id.Index, spit.Id.Generation),
                                simFrame: sim.Frame - ageFrames,
                                gain:     0.72f,
                                pitch:    Jitter(spit.Id.Index * 17 + spit.Id.Generation),
                                pos:      spit.Body.Position);
                }
            }
        }

        // Grid-only seeds (Thorns & BlockEater) don't spawn a PlantEntity; detect fresh
        // placements off the snapshotted chunk counts.
        if (sim.Chunks != null)
        {
            int thorns = sim.Chunks.Thorns.PatchCount;
            if (_lastThornPatches >= 0 && thorns > _lastThornPatches && sim.Player != null)
            {
                _mixer.Fire(new SoundId(SoundKind.SeedPlant, 1001, thorns),
                            simFrame: sim.Frame, gain: 0.75f, pitch: Jitter(thorns * 11),
                            pos: sim.Player.Body.Position);
            }
            _lastThornPatches = thorns;

            int eaters = sim.Chunks.BlockEater.Count;
            bool placingSeed = sim.Player?.CurrentAction is BlockPlaceAction;
            if (_lastBlockEaters >= 0 && eaters > _lastBlockEaters && placingSeed && sim.Player != null)
            {
                _mixer.Fire(new SoundId(SoundKind.SeedPlant, 1002, sim.Frame),
                            simFrame: sim.Frame, gain: 0.75f, pitch: -0.08f + Jitter(eaters * 7),
                            pos: sim.Player.Body.Position);
            }
            _lastBlockEaters = eaters;
        }
    }

    // Tutorial contraptions: edge-detect snapshotted state on TutorialPlate, TutorialDoor,
    // and TutorialCrystal (including crystal filter-reject clanks).
    private void TutorialProps(Simulation sim)
    {
        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            switch (entities[i])
            {
                case TutorialPlate plate:
                {
                    bool now = plate.Pressed;
                    if (_platePressed.TryGetValue(plate.Id, out bool prev) && now && !prev)
                    {
                        _mixer.Fire(new SoundId(SoundKind.TutorialPlate, plate.Id.Index, sim.Frame),
                                    simFrame: sim.Frame, gain: 0.7f,
                                    pitch: Jitter(plate.Id.Index * 11 + sim.Frame), pos: plate.Body.Position);
                    }
                    _platePressed[plate.Id] = now;
                    break;
                }
                case TutorialDoor door:
                {
                    bool now = door.Opened;
                    if (_doorOpened.TryGetValue(door.Id, out bool prev) && now && !prev)
                    {
                        _mixer.Fire(new SoundId(SoundKind.TutorialDoor, door.Id.Index, door.Id.Generation),
                                    simFrame: sim.Frame, gain: 0.85f, pitch: 0f, pos: door.Body.Position);
                    }
                    _doorOpened[door.Id] = now;
                    break;
                }
                case TutorialCrystal crystal:
                {
                    bool lit = crystal.Lit;
                    if (_crystalLit.TryGetValue(crystal.Id, out bool prevLit) && lit && !prevLit)
                    {
                        _mixer.Fire(new SoundId(SoundKind.TutorialCrystal, crystal.Id.Index, crystal.Id.Generation),
                                    simFrame: sim.Frame, gain: 0.9f, pitch: 0.05f, pos: crystal.Body.Position);
                    }
                    _crystalLit[crystal.Id] = lit;

                    int clank = crystal.ClankFlash;
                    if (_crystalClankFlash.TryGetValue(crystal.Id, out int prevClank) && clank > prevClank)
                    {
                        _mixer.Fire(new SoundId(SoundKind.ClankMetal, crystal.Id.Index, sim.Frame),
                                    simFrame: sim.Frame, gain: 0.7f, pitch: 0.22f, pos: crystal.Body.Position);
                    }
                    _crystalClankFlash[crystal.Id] = clank;
                    break;
                }
            }
        }
    }

    // An eruption is a MassBall entering the world. Age is snapshotted, so subtracting it
    // from the current frame recovers the spawn frame — the same number on every replay,
    // no matter which rendered frame first observes the ball.
    private void Eruptions(Simulation sim)
    {
        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            if (entities[i] is not MassBall ball) continue;
            int ageFrames = (int)MathF.Round(ball.AgeSeconds / Simulation.FixedDt);
            if (ageFrames > StampWindowFrames) continue;

            var id = ball.Id;
            _mixer.Fire(new SoundId(SoundKind.Eruption, id.Index, id.Generation),
                        simFrame: sim.Frame - ageFrames,
                        gain: 1f, pitch: -0.1f, pos: ball.Body.Position);
        }
    }

    // Peel snap: a LobbedAreaProjectile entering the world means a peeled block group just
    // tore free. Keyed on the projectile's EntityId + spawn frame, same as Eruptions above.
    private void PeelSnaps(Simulation sim)
    {
        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            if (entities[i] is not LobbedAreaProjectile lob) continue;
            int ageFrames = (int)MathF.Round(lob.AgeSeconds / Simulation.FixedDt);
            if (ageFrames > StampWindowFrames) continue;

            var id = lob.Id;
            _mixer.Fire(new SoundId(SoundKind.PeelSnap, id.Index, id.Generation),
                        simFrame: sim.Frame - ageFrames,
                        gain: 0.85f, pitch: Jitter(id.Index * 11 + id.Generation), pos: lob.Body.Position);
        }
    }

    // ±5% pitch variety on repeated one-shots. Render-side only — the sim never sees it,
    // but it is derived from the event key so a replay picks the same jitter.
    //
    // Note it is *linear* in the seed: a caller stepping the seed by a small constant
    // (bucket * 5, say) walks the hash in small steps and gets a slow drift rather than
    // per-event scatter. Odd multipliers whose low three digits land mid-range — 3 and
    // 13 are the ones used here — scatter properly. Worth checking when wiring a sound
    // that fires in a long repeated run, which is why the footsteps use those two.
    private static float Jitter(int seed)
    {
        int h = (seed * 83492791) & 0x7fffffff;
        return (h % 1000 / 1000f - 0.5f) * 0.1f;
    }
}
