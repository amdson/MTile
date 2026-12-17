using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Render-only "flash white when hit". Reusable by anything that has a hit stamp:
// give the tracker an id and a stamp each frame, ask it for a 0..1 whiteness at draw
// time, and feed that to whichever draw path the target uses.
//
// Trigger + dedupe: the sim already stamps every hit — CombatState.LastHitFrame for
// players, Entity.HitGeneration for entities — and both are snapshotted, so a rollback
// replay reproduces the same stamp rather than minting a fresh one. Watching for a
// stamp to ADVANCE is therefore edge-detection that survives rollback, the same trick
// HitFeelSystem and GameAudio.HitConnect use. Nothing here writes back to the sim.
//
// Why a stamp and not "health went down": a hit absorbed by a guard, or one that
// only knocks back, would never register — and the stamp costs nothing extra, since
// the sim was already recording it for audio.
public sealed class HitFlashTracker
{
    // How long one flash lasts, and how white it goes at the instant of the hit
    // (1 = pure white). Short and strong reads as impact; long and weak reads as a
    // status effect.
    public float Seconds = 0.10f;
    public float Peak    = 0.9f;

    // §5B.3: Decouple highlight peak duration from simulation hitstop. Hold full peak
    // whiteness for ~28 ms of rendered time (within 17–33 ms), then step down cleanly so
    // the character's scarf, ears, and dark ink contour stay readable during the rest of
    // the hitstop freeze.
    public float PeakHoldSeconds  = 0.028f;
    public float PostPeakStepDown = 0.30f;

    // Entries live on past their flash so a stamp that stops advancing can't re-fire,
    // and are dropped once nobody has stamped them for this long — a target that no
    // longer exists simply stops being stamped. The clock is "since last STAMPED", not
    // "since the flash ended": a live target is stamped every frame with a stamp that
    // never resets, so pruning its entry would make the old hit look new and re-flash.
    private const float PruneAfter = 5f;

    private struct Entry
    {
        public int   Stamp;
        public float Left;
        public float HoldLeft;
        public float Unseen;
        public bool  PeakHeld;
    }

    private readonly Dictionary<EntityId, Entry> _flashes = new();
    private readonly List<EntityId> _keys = new();

    // Note a target's current hit stamp. A fresh flash starts only when the stamp has
    // advanced since last seen, so this is safe (and meant) to call every frame.
    public void Stamp(EntityId id, int stamp)
        => Stamp(id, stamp, holdActive: false, holdSeconds: 0f, refreshHold: false);

    // Hitstop-aware overload: when `holdActive` is true on a NEW hit stamp, hold the
    // full flash peak for at most `PeakHoldSeconds` (~28 ms of rendered time, decoupled
    // from long 12–15f hitstops), then step down to `PostPeakStepDown` and fade out on
    // rendered dt so scarf/ears/contour stay readable during the freeze. Re-stamping the
    // same stamp never restarts or extends the peak hold.
    public void Stamp(EntityId id, int stamp, bool holdActive, float holdSeconds, bool refreshHold)
    {
        if (stamp <= 0) return;
        float clampedHold = holdActive
            ? MathF.Min(MathF.Max(0f, holdSeconds), MathF.Max(0f, PeakHoldSeconds))
            : 0f;
        if (_flashes.TryGetValue(id, out var e) && e.Stamp == stamp)
        {
            e.Unseen = 0f;
            if (!holdActive && e.PeakHeld)
            {
                e.HoldLeft = 0f;
                e.PeakHeld = false;
                e.Left = MathF.Min(e.Left, Seconds * MathHelper.Clamp(PostPeakStepDown, 0f, 1f));
            }
            _flashes[id] = e;
            return;
        }
        _flashes[id] = new Entry
        {
            Stamp    = stamp,
            Left     = Seconds,
            HoldLeft = clampedHold,
            PeakHeld = clampedHold > 0f,
        };
    }

    // Decay every live flash. Real (rendered-frame) dt, not sim dt — the flash is a
    // render effect and should look the same whatever the sim is doing.
    public void Tick(float dt)
    {
        if (_flashes.Count == 0 || dt <= 0f) return;
        _keys.Clear();
        foreach (var k in _flashes.Keys) _keys.Add(k);
        float stepFrac = MathHelper.Clamp(PostPeakStepDown, 0f, 1f);
        foreach (var k in _keys)
        {
            var e = _flashes[k];
            if (e.HoldLeft > 0f)
            {
                e.HoldLeft -= dt;
                if (e.HoldLeft <= 0f)
                {
                    float overflow = -e.HoldLeft;
                    e.HoldLeft = 0f;
                    if (e.PeakHeld)
                    {
                        e.PeakHeld = false;
                        e.Left = MathF.Max(0f, MathF.Min(e.Left, Seconds * stepFrac) - overflow);
                    }
                    else
                    {
                        e.Left = MathF.Max(0f, e.Left - overflow);
                    }
                }
            }
            else if (e.Left > 0f)
            {
                e.Left = MathF.Max(0f, e.Left - dt);
            }
            e.Unseen += dt;
            if (e.Unseen > PruneAfter) _flashes.Remove(k);
            else _flashes[k] = e;
        }
    }

    // 0 = untouched, 1 = pure white. Fades linearly over Seconds.
    public float Intensity(EntityId id)
    {
        if (Seconds <= 0f || !_flashes.TryGetValue(id, out var e) || e.Left <= 0f) return 0f;
        return Peak * (e.Left / Seconds);
    }

    // Lerp a colour toward white by `flash`, leaving alpha alone — a hit flash
    // brightens a silhouette, it doesn't fade one in. Capped at the alpha so the result
    // stays valid premultiplied colour (RGB never exceeds A), which is what every
    // SpriteBatch path in the game expects.
    public static Color Whiten(Color c, float flash)
    {
        if (flash <= 0f) return c;
        float f = MathHelper.Clamp(flash, 0f, 1f);
        return new Color(Channel(c.R, c.A, f), Channel(c.G, c.A, f), Channel(c.B, c.A, f), c.A);
    }

    private static byte Channel(byte v, byte cap, float f)
        => v >= cap ? v : (byte)(v + (cap - v) * f);
}

// The wiring: reads this frame's hit stamps off the sim and answers "how white is that
// thing right now?" for the draw pass. Players and entities go through one table
// because both are IHittables with an EntityId — the same key the combat dedupe uses.
public sealed class HitFlashSystem
{
    public const float ReducedFlashScale   = 0.45f;
    public const float ReducedFlashPeakCap = 0.40f;

    private readonly HitFlashTracker _tracker = new();
    private int _lastSimFrame = -1;

    // §7F accessibility toggle: gently caps hit-flash brightness when enabled.
    public bool ReducedFlashes { get; set; }

    // Once per rendered frame, before drawing.
    public void Collect(Simulation sim, float dt)
    {
        _tracker.Tick(dt);
        if (sim == null) return;

        bool simAdvanced = sim.Frame != _lastSimFrame;
        _lastSimFrame = sim.Frame;

        Player(sim.Player, simAdvanced);
        var secondaries = sim.SecondaryPlayers;
        for (int i = 0; i < secondaries.Count; i++) Player(secondaries[i].Player, simAdvanced);

        foreach (var e in sim.Entities)
        {
            float hold = e.LastHitStopSeconds > 0f ? e.LastHitStopSeconds : 0f;
            _tracker.Stamp(e.Id, e.HitGeneration, holdActive: hold > 0f, holdSeconds: hold, refreshHold: false);
        }
    }

    private void Player(PlayerCharacter p, bool simAdvanced)
    {
        var c = p?.Combat;
        if (c == null) return;

        bool frozen = c.HitstopActive;
        float hold = 0f;
        if (frozen)
        {
            int remFrames = Math.Max(1, c.HitstopExpireFrame - p.Frame);
            hold = MathF.Max(remFrames * Simulation.FixedDt, Simulation.FixedDt);
            if (c.LastHitStopSeconds > 0f)
                hold = MathF.Min(hold, c.LastHitStopSeconds + Simulation.FixedDt);
        }
        _tracker.Stamp(p.Id, c.LastHitFrame, holdActive: frozen, holdSeconds: hold, refreshHold: simAdvanced);
    }

    public float Intensity(EntityId id) => ShapeIntensity(_tracker.Intensity(id));
    public float Intensity(IHittable h) => h == null ? 0f : ShapeIntensity(_tracker.Intensity(h.Id));

    private float ShapeIntensity(float raw)
        => ReducedFlashes ? MathF.Min(raw * ReducedFlashScale, ReducedFlashPeakCap) : raw;
}
