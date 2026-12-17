using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Render-only hit feedback: directional screen shake + micro-zoom punch, victim
// hitstop vibration, knockback streaks, and tiered contact bursts (Plans/HIT_FEEL_PLAN.md
// phases 4-6, todo N.2/N.3/O). Reads sim state, writes nothing back to it — same
// contract as GameAudio/CosmeticUpdateSystem.
//
// Trigger + dedupe: CombatState.LastHitFrame is already the rollback-safe "the stamp
// IS the identity" signal GameAudio.HitConnect uses (Audio/GameAudio.cs). Rather than
// re-deriving a staleness window here, this just remembers the last LastHitFrame it
// has already reacted to per tracked player and fires again only when that stamp
// advances — the same edge-detect shape CosmeticUpdateSystem uses for the landing
// puff, just keyed on a frame-equality check instead of a bool.
public sealed class HitFeelSystem
{
    // §5B.1: place densest contact shards 0.9 player radii toward the incoming side
    // (up from 0.6) so the victim's face/head stay readable and knockback direction pops.
    public const float ContactRadiusOffset = 0.9f;

    private readonly ParticleSystem _particles;
    private readonly Camera _camera;
    // Players are keyed by player index (stable, small, non-recycled). Entities are
    // keyed by EntityId since indices into Simulation.Entities aren't stable frame
    // to frame (despawns reshuffle the list) — EntityId is the sim's actual stable
    // identity for exactly this reason (see Entity.Id's doc comment).
    private readonly Dictionary<int, int> _lastHandledFrame = new();
    private readonly Dictionary<int, int> _lastHandledParryFrame = new();
    private readonly Dictionary<int, int> _lastHandledBlockFrame = new();
    private readonly Dictionary<int, int> _lastHandledArmorFrame = new();
    private readonly Dictionary<EntityId, int> _lastHandledGeneration = new();

    private struct FreezeShakeState
    {
        public Vector2 Dir;
        public Vector2 Perp;
        public float   Amplitude;
        public float   Duration;
        public float   Elapsed;
    }

    private readonly Dictionary<EntityId, FreezeShakeState> _freezeShakes = new();
    private readonly List<EntityId> _freezeShakeKeys = new();
    private readonly List<Vector2>  _frameBodyHits   = new();

    private float _shakeScale = 1f;

    // §7F settings hooks (render-only; defaults keep full §5 combat feedback):
    //   ShakeScale     — 0..1 scalar for all camera shake trauma and micro-zoom punch.
    //   ReducedFlashes — caps additive impact flash brightness & size gently.
    public float ShakeScale
    {
        get => _shakeScale;
        set => _shakeScale = float.IsFinite(value) ? MathHelper.Clamp(value, 0f, 1f) : 1f;
    }

    public bool ReducedFlashes { get; set; }

    // World positions of body hits firing on the current rendered frame (used by
    // Effects.PresentTileBreaks and TerrainStrike to attenuate nearby overlapping terrain
    // flashes/plumes while leaving distant terrain breaks crisp).
    public IReadOnlyList<Vector2> FrameBodyHits => _frameBodyHits;

    public bool HasBodyHitNear(Vector2 pos, float radius = Effects.BodyOverlapRadius)
        => Effects.IsNearAny(pos, _frameBodyHits, radius);

    // Sprite bursts ride the same edge-detect as the shake and particles. Optional:
    // null (no effect sheets loaded) leaves the particle cues alone.
    public VfxPlayer Vfx;

    public HitFeelSystem(ParticleSystem particles, Camera camera)
    {
        _particles = particles;
        _camera    = camera;
    }

    // Scaled camera shake / micro-zoom punch helpers so Game1 (KO, ChargedBlast) and
    // HitFeelSystem all respect ShakeScale identically.
    public void ShakeCamera(float trauma, Vector2 dir)
    {
        if (_camera == null || _shakeScale <= 0f || trauma <= 0f) return;
        _camera.Shake(trauma * _shakeScale, dir);
    }

    public void ZoomPunchCamera(float amount)
    {
        if (_camera == null || _shakeScale <= 0f || amount <= 0f) return;
        _camera.ZoomPunch(amount * _shakeScale);
    }

    // Read-only peek of pending new body-hit stamps for this frame (does not consume
    // _lastHandledFrame/_lastHandledGeneration), so terrain presentation can attenuate
    // overlapping flashes before body contact sparks layer on top in Collect().
    public void CollectPendingBodyHits(Simulation sim)
    {
        _frameBodyHits.Clear();
        if (sim == null) return;
        PeekPlayerBodyHit(sim.Player, 0);
        var secondaries = sim.SecondaryPlayers;
        for (int i = 0; i < secondaries.Count; i++) PeekPlayerBodyHit(secondaries[i].Player, i + 1);
        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++)
        {
            var e = entities[i];
            if (e == null || e.HitGeneration <= 0) continue;
            _lastHandledGeneration.TryGetValue(e.Id, out int last);
            if (e.HitGeneration != last) _frameBodyHits.Add(e.Body.Position);
        }
    }

    private void PeekPlayerBodyHit(PlayerCharacter p, int index)
    {
        var c = p?.Combat;
        if (c == null || c.LastHitFrame <= 0) return;
        _lastHandledFrame.TryGetValue(index, out int last);
        if (c.LastHitFrame != last) _frameBodyHits.Add(p.Body.Position);
    }

    // §5B.1: contact point on the struck (incoming) side of the victim.
    public static Vector2 ImpactContactPoint(Vector2 bodyPos, Vector2 knockbackDir)
    {
        if (knockbackDir.LengthSquared() <= 1e-4f) return bodyPos;
        var normDir = Vector2.Normalize(knockbackDir);
        return bodyPos - normDir * (PlayerCharacter.Radius * ContactRadiusOffset);
    }

    // §5B.1: compact impact sprite scales per hitstop tier so heavy and sweet-spot bursts
    // punch cleanly on the incoming side without burying the character's head.
    public static float ImpactSpriteScale(float t, float hitstopSeconds, bool wasSweet)
    {
        float nt = MathHelper.Clamp(t, 0f, 1f);
        bool isSweet    = wasSweet || hitstopSeconds >= 0.22f;
        bool isHeavy    = !isSweet && hitstopSeconds >= 0.165f;
        bool isFinisher = !isSweet && !isHeavy && hitstopSeconds >= 0.115f;
        bool isMid      = !isSweet && !isHeavy && !isFinisher && hitstopSeconds >= 0.068f;
        bool isPoke     = !isSweet && !isHeavy && !isFinisher && !isMid && hitstopSeconds > 0f;

        if (isSweet)    return 0.64f + 0.15f * nt;
        if (isHeavy)    return 0.52f + 0.20f * nt;
        if (isFinisher) return 0.48f + 0.15f * nt;
        if (isMid)      return 0.78f + 0.16f * nt;
        if (isPoke)     return 0.68f + 0.14f * nt;
        return 0.64f + 0.14f * nt;
    }

    public void Collect(Simulation sim, float dt = Simulation.FixedDt)
    {
        _frameBodyHits.Clear();
        TickFreezeShakes(dt);
        if (sim == null)
        {
            _camera?.SetHitstopFrozen(false);
            return;
        }

        bool anyHitstop = false;
        Player(sim.Player, 0, ref anyHitstop);
        var secondaries = sim.SecondaryPlayers;
        for (int i = 0; i < secondaries.Count; i++) Player(secondaries[i].Player, i + 1, ref anyHitstop);

        var entities = sim.Entities;
        for (int i = 0; i < entities.Count; i++) TrackedEntity(entities[i]);

        _camera?.SetHitstopFrozen(anyHitstop);
    }

    // Render-only victim vibration offset during hitstop (world px). Attacker stays
    // crisp; only struck targets vibrate along/perpendicular to LastHitDir, decaying
    // over the freeze and snapping cleanly to zero on thaw. Never modifies Body.Position.
    public Vector2 FreezeShakeOffset(EntityId id)
    {
        if (!_freezeShakes.TryGetValue(id, out var s) || s.Duration <= 0f || s.Elapsed >= s.Duration)
            return Vector2.Zero;

        float progress = MathHelper.Clamp(s.Elapsed / s.Duration, 0f, 1f);
        float decay    = 1f - 0.75f * progress;
        int   step     = (int)MathF.Floor(s.Elapsed * 60f + 1e-4f);
        float sign     = (step & 1) == 0 ? 1f : -1f;
        float perpSign = ((step >> 1) & 1) == 0 ? 0.30f : -0.30f;

        return (s.Dir * sign + s.Perp * (step == 0 ? 0f : perpSign)) * (s.Amplitude * decay);
    }

    private void TickFreezeShakes(float dt)
    {
        if (_freezeShakes.Count == 0 || dt <= 0f) return;
        _freezeShakeKeys.Clear();
        foreach (var k in _freezeShakes.Keys) _freezeShakeKeys.Add(k);
        for (int i = 0; i < _freezeShakeKeys.Count; i++)
        {
            var id = _freezeShakeKeys[i];
            var s  = _freezeShakes[id];
            s.Elapsed += dt;
            if (s.Elapsed >= s.Duration) _freezeShakes.Remove(id);
            else _freezeShakes[id] = s;
        }
    }

    private void StartFreezeShake(EntityId id, Vector2 dir, float hitstopSeconds, float ampOverride = -1f)
    {
        if (hitstopSeconds <= 0f) return;
        var d = dir.LengthSquared() > 1e-4f ? Vector2.Normalize(dir) : Vector2.UnitX;
        var p = new Vector2(-d.Y, d.X);
        float amp;
        if (ampOverride > 0f)
        {
            amp = ampOverride;
        }
        else
        {
            float tierT = MathHelper.Clamp((hitstopSeconds - 0.04f) / (0.25f - 0.04f), 0f, 1f);
            amp = 1.5f + 2.1f * tierT; // ±1.5 world px on 3f poke .. ±3.6 world px on 15f sweet spot
        }
        _freezeShakes[id] = new FreezeShakeState
        {
            Dir       = d,
            Perp      = p,
            Amplitude = amp,
            Duration  = hitstopSeconds,
            Elapsed   = 0f,
        };
    }

    private void Player(PlayerCharacter p, int index, ref bool anyHitstop)
    {
        var c = p?.Combat;
        if (c == null) return;

        if (c.HitstopActive) anyHitstop = true;
        else _freezeShakes.Remove(p.Id);

        Parry(p, c, index);
        Block(p, c, index);
        ArmorHit(p, c, index);

        if (c.LastHitFrame <= 0) return;

        _lastHandledFrame.TryGetValue(index, out int last);
        if (c.LastHitFrame == last) return;
        _lastHandledFrame[index] = c.LastHitFrame;

        // Same normalization GameAudio.HitConnect scales gain/pitch by, so a hit's
        // sound and its screen-space feel agree on what "big" means.
        float t   = MathHelper.Min(c.LastHitImpulse / 675f, 1f);
        var   pos = p.Body.Position;

        _frameBodyHits.Add(pos);
        React(pos, c.LastHitDir, t, c.LastHitStopSeconds, c.LastHitWasSweet);
        if (c.HitstopActive)
        {
            float freezeSec = c.LastHitStopSeconds > 0f
                ? c.LastHitStopSeconds
                : Math.Max(1, c.HitstopExpireFrame - p.Frame) * Simulation.FixedDt;
            StartFreezeShake(p.Id, c.LastHitDir, freezeSec);
        }
    }

    // Guard parry (Character/Action/CombatState.cs ResolveGuard): the hit was absorbed
    // entirely. Sparks spray back toward the attacker along `dir`, paired with a crisp
    // directional camera kick along `-dir` and a micro-zoom punch so a parry reads
    // unmistakably in the hand. Edge-detected off LastParryFrame.
    private void Parry(PlayerCharacter p, CombatState c, int index)
    {
        if (c.LastParryFrame <= 0) return;

        _lastHandledParryFrame.TryGetValue(index, out int last);
        if (c.LastParryFrame == last) return;
        _lastHandledParryFrame[index] = c.LastParryFrame;

        var dir = c.LastParryDir;
        var pos = p.Body.Position + dir * PlayerCharacter.Radius;

        ShakeCamera(c.LastParryCharged ? 0.55f : 0.42f, -dir);
        ZoomPunchCamera(c.LastParryCharged ? 0.045f : 0.025f);
        Effects.ShieldHit(_particles, pos, dir, c.LastParryCharged, reducedFlashes: ReducedFlashes);
        if (c.LastParryCharged)
            Vfx?.Spawn("parry", pos, dir, 1.3f, Color.Cyan);
        else
            Vfx?.Spawn("guard_block", pos, dir, 1f);
    }

    // Held block (LastBlockLeak == 0) vs late guard break (LastBlockLeak > 0).
    // Edge-detected off CombatState.LastBlockFrame.
    private void Block(PlayerCharacter p, CombatState c, int index)
    {
        if (c.LastBlockFrame <= 0) return;

        _lastHandledBlockFrame.TryGetValue(index, out int last);
        if (c.LastBlockFrame == last) return;
        _lastHandledBlockFrame[index] = c.LastBlockFrame;

        var dir = c.LastBlockDir;
        var pos = p.Body.Position + dir * (PlayerCharacter.Radius * 0.6f);

        if (c.LastBlockLeak <= 0f)
        {
            // Clean held block: shield held, small directional kick + bronze sparks.
            ShakeCamera(0.22f, -dir);
            Effects.ShieldHit(_particles, pos, dir, charged: false, reducedFlashes: ReducedFlashes);
            Vfx?.Spawn("guard_block", pos, dir, 1.0f);
            if (c.HitstopActive)
                StartFreezeShake(p.Id, -dir, CombatState.GuardBlockHitstopSeconds, ampOverride: 1.1f);
        }
        else
        {
            // Guard break: heavy directional kick + shatter VFX.
            ShakeCamera(0.45f, -dir);
            Effects.GuardSpark(_particles, pos, dir, charged: false);
            Vfx?.Spawn("guard_break", pos, dir, 0.9f + 0.3f * c.LastBlockLeak);
        }
    }

    // Armored hit (CombatState.LastArmorHitFrame): superarmor absorbed the flinch, so
    // LastHitFrame did not advance. Emit a bronze/amber spark burst + armor_hit VFX +
    // crisp directional micro-kick so tanking a blow reads immediately.
    private void ArmorHit(PlayerCharacter p, CombatState c, int index)
    {
        if (c.LastArmorHitFrame <= 0) return;

        _lastHandledArmorFrame.TryGetValue(index, out int last);
        if (c.LastArmorHitFrame == last) return;
        _lastHandledArmorFrame[index] = c.LastArmorHitFrame;

        var dir = c.LastArmorHitDir.LengthSquared() > 1e-4f
            ? Vector2.Normalize(c.LastArmorHitDir)
            : new Vector2(-p.Facing, 0f);
        var contact = ImpactContactPoint(p.Body.Position, dir);

        ShakeCamera(0.22f, dir);
        Effects.HitSpark(_particles, contact, dir, count: 7,
                         startColor: new Color(230, 185, 115),
                         endColor:   new Color(140, 85, 35, 0));
        EmitContactFlash(contact, 16f, new Color(215, 165, 95), 0.06f);
        Vfx?.Spawn("armor_hit", contact, dir, 1.0f);
        if (c.HitstopActive)
            StartFreezeShake(p.Id, dir, Simulation.FixedDt * 2f, ampOverride: 1.2f);
    }

    // Balloons/balls/future combat targets (Entities/Entity.cs) — anything hit
    // through the generic IHittable path that isn't a PlayerCharacter. Same stamp
    // contract as Player() above, just keyed on a per-hit counter instead of a
    // frame number (a bare Entity has no frame clock of its own).
    private void TrackedEntity(Entity e)
    {
        if (e == null || e.HitGeneration <= 0) return;

        _lastHandledGeneration.TryGetValue(e.Id, out int last);
        if (e.HitGeneration == last) return;
        _lastHandledGeneration[e.Id] = e.HitGeneration;

        float t = MathHelper.Min(e.LastHitImpulse / 675f, 1f);
        _frameBodyHits.Add(e.Body.Position);
        React(e.Body.Position, e.LastHitDir, t, e.LastHitStopSeconds, wasSweet: false);
        if (e.LastHitStopSeconds > 0f)
            StartFreezeShake(e.Id, e.LastHitDir, e.LastHitStopSeconds);
    }

    private void EmitContactFlash(Vector2 pos, float size, Color color, float life)
    {
        float scaledSize = ReducedFlashes ? size * 0.65f : size;
        float gain       = ReducedFlashes ? 0.45f : 1f;
        Effects.Flash(_particles, pos, scaledSize, color, life, intensity: gain);
    }

    // Smooth 4-tier (+ sweet-spot) reaction scaling across the body-damage hitstop ladder:
    //   - Poke      (~3f, <= 0.065s): light spark + 0.18..0.25 directional kick
    //   - Mid       (~5f, ~0.083s):   medium spark + 0.32 kick
    //   - Finisher  (~8f, ~0.133s):   heavy spark + 0.50 kick + 0.02 zoom punch
    //   - Heavy     (11-12f, ~0.20s): HeavyHit + body_hit_heavy + 0.68 kick + 0.035 zoom punch
    //   - SweetSpot (14-15f / sweet): HeavyHit + body_hit_sweet + 0.85 kick + 0.05 zoom punch
    private void React(Vector2 pos, Vector2 dir, float t, float hitstopSeconds, bool wasSweet)
    {
        bool hasDir = dir.LengthSquared() > 1e-4f;
        var normDir = hasDir ? Vector2.Normalize(dir) : Vector2.Zero;

        bool isSweet    = wasSweet || hitstopSeconds >= 0.22f;
        bool isHeavy    = !isSweet && hitstopSeconds >= 0.165f;
        bool isFinisher = !isSweet && !isHeavy && hitstopSeconds >= 0.115f;
        bool isMid      = !isSweet && !isHeavy && !isFinisher && hitstopSeconds >= 0.068f;
        bool isPoke     = !isSweet && !isHeavy && !isFinisher && !isMid && hitstopSeconds > 0f;

        if (isSweet)
        {
            ShakeCamera(0.85f, normDir);
            ZoomPunchCamera(0.05f);
        }
        else if (isHeavy)
        {
            ShakeCamera(0.68f, normDir);
            ZoomPunchCamera(0.035f);
        }
        else if (isFinisher)
        {
            ShakeCamera(0.50f, normDir);
            ZoomPunchCamera(0.02f);
        }
        else if (isMid)
        {
            ShakeCamera(0.32f, normDir);
        }
        else if (isPoke)
        {
            ShakeCamera(0.18f + 0.07f * t, normDir);
        }

        if (hasDir)
        {
            Effects.KnockbackCue(_particles, pos, normDir, t);
            // Contact sits on the struck side of the body — `dir` points away from the
            // attacker, so step back 0.9 player radii against it to keep the head clear (§5B.1).
            var contact = ImpactContactPoint(pos, normDir);
            float spriteScale = ImpactSpriteScale(t, hitstopSeconds, wasSweet);
            if (isSweet)
            {
                Effects.HeavyHit(_particles, contact, normDir, MathF.Max(t, 0.90f), reducedFlashes: ReducedFlashes);
                Vfx?.Spawn("body_hit_sweet", contact, normDir, spriteScale);
            }
            else if (isHeavy)
            {
                Effects.HeavyHit(_particles, contact, normDir, MathF.Max(t, 0.70f), reducedFlashes: ReducedFlashes);
                Vfx?.Spawn("body_hit_heavy", contact, normDir, spriteScale);
            }
            else if (isFinisher)
            {
                Effects.HeavyHit(_particles, contact, normDir, MathF.Max(t * 0.65f, 0.40f), reducedFlashes: ReducedFlashes);
                Vfx?.Spawn("body_hit_heavy", contact, normDir, spriteScale);
            }
            else if (isMid)
            {
                Effects.ContactChips(_particles, contact, normDir, new Color(255, 240, 200), new Color(56, 44, 36, 0), count: 3);
                Effects.HitSpark(_particles, contact, normDir, count: 5 + (int)(4f * t));
                EmitContactFlash(contact, 19f + 10f * t, new Color(255, 232, 180), 0.075f);
                Effects.Embers(_particles, contact, normDir, new Color(255, 200, 110), 3);
                Vfx?.Spawn("body_hit", contact, normDir, spriteScale);
            }
            else if (isPoke)
            {
                Effects.ContactChips(_particles, contact, normDir, new Color(255, 242, 208), new Color(56, 44, 36, 0), count: 2);
                Effects.HitSpark(_particles, contact, normDir, count: 3 + (int)(3f * t));
                EmitContactFlash(contact, 14f + 8f * t, new Color(255, 238, 195), 0.06f);
                Vfx?.Spawn("body_hit", contact, normDir, spriteScale);
            }
            else
            {
                Effects.ContactChips(_particles, contact, normDir, new Color(255, 240, 204), new Color(56, 44, 36, 0), count: 2);
                Effects.HitSpark(_particles, contact, normDir, count: 3 + (int)(3f * t));
                EmitContactFlash(contact, 13f + 8f * t, new Color(255, 235, 190), 0.055f);
                Vfx?.Spawn("body_hit", contact, normDir, spriteScale);
            }
        }
    }
}
