using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;

namespace MTile;

// The voice pool. Owns every SoundEffectInstance that is currently sounding, and the
// two rules from AUDIO_PLAN.md §5 that make level-triggered audio work:
//
//   • Retarget, don't restart. A Sustain for an id that is already playing updates
//     gain/pitch/position on the live voice. Restarting it instead is what produces
//     machine-gun retriggering — the audio equivalent of re-entering a looping clip
//     every frame.
//   • Fade on departure. A loop that stops being sustained ramps down over
//     FadeSeconds rather than cutting, which also absorbs single-frame predicate
//     flicker for free.
//
// Frame protocol, once per RENDERED frame (never per sim Step):
//     BeginFrame() → Sustain()/Fire() → EndFrame(listener, dt)
//
// Platform note: the API surface used here is deliberately narrow — Play/Stop/Volume/
// Pitch/Pan/IsLooped — all verified present on both MonoGame DesktopGL and KNI
// (AUDIO_PLAN.md §7). No Apply3D: pan and falloff are computed here from the camera,
// which is cheaper and sidesteps the one API whose web behaviour is unverified.
// Narrow platform/testing seam (AUDIO_PLAN.md §7 risk 1). Production wraps MonoGame/KNI
// SoundEffectInstance; headless tests plug in a recording fake without needing OpenAL.
public interface IAudioVoice
{
    bool IsStopped { get; }
    float Volume { set; }
    float Pitch  { set; }
    float Pan    { set; }
    void Stop();
}

public interface IAudioBackend
{
    bool Has(SoundKind kind);
    IAudioVoice Start(SoundKind kind, int variantSeed, bool loop, float pitch);
}

internal sealed class SoundBankAudioBackend : IAudioBackend
{
    private readonly SoundBank _bank;

    public SoundBankAudioBackend(SoundBank bank) { _bank = bank; }

    public bool Has(SoundKind kind) => _bank.Has(kind);

    public IAudioVoice Start(SoundKind kind, int variantSeed, bool loop, float pitch)
    {
        var clip = _bank.Pick(kind, variantSeed);
        if (clip == null) return null;

        SoundEffectInstance inst;
        try { inst = clip.CreateInstance(); }
        catch (Exception) { return null; }            // out of voices on the backend

        inst.IsLooped = loop;
        inst.Pitch    = pitch;
        inst.Volume   = 0f;                            // set properly in EndFrame
        inst.Play();
        return new EffectVoice(inst);
    }

    private sealed class EffectVoice : IAudioVoice
    {
        private readonly SoundEffectInstance _inst;
        public EffectVoice(SoundEffectInstance inst) { _inst = inst; }

        public bool IsStopped => _inst == null || _inst.IsDisposed || _inst.State == SoundState.Stopped;
        public float Volume { set { if (_inst != null && !_inst.IsDisposed) _inst.Volume = value; } }
        public float Pitch  { set { if (_inst != null && !_inst.IsDisposed) _inst.Pitch  = value; } }
        public float Pan    { set { if (_inst != null && !_inst.IsDisposed) _inst.Pan    = value; } }

        public void Stop()
        {
            if (_inst == null || _inst.IsDisposed) return;
            try { _inst.Stop(); _inst.Dispose(); } catch (Exception) { }
        }
    }
}

public sealed class AudioMixer
{
    private const float FadeSeconds    = 0.06f;   // §5: 50–80 ms
    private const float FalloffStart   = 260f;    // px; full gain inside this
    private const float FalloffEnd     = 1100f;   // px; silent beyond
    private const float PanWidth       = 700f;    // px offset that reaches full pan
    private const int   MaxLiveVoices  = 32;      // total active voice ceiling
    private const int   DedupWindow    = 120;     // frames; ~2× the rollback buffer
    private const float CoalesceGainMax = 1.5f;   // sublinear gain ceiling for folded bursts

    private sealed class Voice
    {
        public SoundId     Id;
        public SoundKind   Kind;
        public IAudioVoice Inst;
        public Vector2     Pos;
        public float       TargetGain;
        public float       Fade = 1f;     // 1 while sustained, ramps to 0 on departure
        public bool        SustainedThisFrame;
        public bool        Loop;
    }

    private struct PendingFire
    {
        public SoundId Id;
        public float   Gain;
        public float   Pitch;
        public Vector2 Pos;
    }

    private readonly IAudioBackend             _backend;
    private readonly List<Voice>               _voices       = new();
    private readonly Dictionary<SoundId, Voice> _byId        = new();
    private readonly List<PendingFire>         _pendingFires = new(32);
    private readonly int[]                     _kindCount    = new int[SoundKinds.Count];
    private readonly int[]                     _kindEmitted  = new int[SoundKinds.Count];

    // (simFrame, id) dedup. Belt to the presentation log's braces: events routed through
    // PresentationEventLog are already deduped, but Fire() is public and anything else
    // calling it gets the same guarantee. AUDIO_PLAN.md §4.
    private readonly HashSet<(int, SoundId)> _seen  = new();
    private readonly Queue<(int, SoundId)>   _order = new();

    public float MasterVolume = 0.8f;
    public bool  Muted;

    public int LiveVoices => _voices.Count;

    public AudioMixer(SoundBank bank) : this(new SoundBankAudioBackend(bank)) { }
    public AudioMixer(IAudioBackend backend) { _backend = backend; }

    public void BeginFrame()
    {
        for (int i = 0; i < _voices.Count; i++) _voices[i].SustainedThisFrame = false;
        // Pending fires are cleared at the end of EndFrame (not here) so one-shots fired
        // earlier in the same Update (e.g., F9 dev tone) are still flushed.
    }

    // Level-triggered: "this sound should be alive right now, with these parameters."
    // Call every frame the predicate holds. Stopping the calls is what ends the sound.
    public void Sustain(SoundId id, float gain, float pitch, Vector2 pos)
    {
        if (Muted || !_backend.Has(id.Kind)) return;

        if (_byId.TryGetValue(id, out var v))
        {
            v.SustainedThisFrame = true;
            v.TargetGain         = gain;
            v.Pos                = pos;
            v.Fade               = 1f;                       // cancel any in-flight fade
            if (v.Inst != null && !v.Inst.IsStopped) v.Inst.Pitch = Clamp(pitch, -1f, 1f);
            return;
        }

        var started = Start(id, gain, pitch, pos, loop: true);
        if (started != null) started.SustainedThisFrame = true;
    }

    // Edge-triggered: "this happened." Fires once per (simFrame, id) no matter how many
    // times a rollback replays that frame. Buffered until EndFrame so bursts of the same
    // kind in one frame coalesce into capped, gain-folded centroid voices (§5).
    public void Fire(SoundId id, int simFrame, float gain, float pitch, Vector2 pos)
    {
        if (Muted || !_backend.Has(id.Kind)) return;

        var key = (simFrame, id);
        if (!_seen.Add(key)) return;
        _order.Enqueue(key);
        while (_order.Count > 0 && simFrame - _order.Peek().Item1 > DedupWindow)
            _seen.Remove(_order.Dequeue());

        _pendingFires.Add(new PendingFire { Id = id, Gain = gain, Pitch = pitch, Pos = pos });
    }

    // Coalesce buffered one-shots by SoundKind: up to SoundKinds.MaxPerFrame(kind) voices
    // start per frame, and any excess fold into the last kept voice's gain (sublinear
    // sqrt scaling) and position centroid so "40 tiles broke" reads as one fuller crack
    // instead of 8 identical overlapping copies.
    private void FlushPendingFires()
    {
        int count = _pendingFires.Count;
        if (count == 0) return;

        Array.Clear(_kindCount, 0, _kindCount.Length);
        Array.Clear(_kindEmitted, 0, _kindEmitted.Length);
        for (int i = 0; i < count; i++) _kindCount[(int)_pendingFires[i].Id.Kind]++;

        for (int i = 0; i < count; i++)
        {
            var f = _pendingFires[i];
            int k = (int)f.Id.Kind;
            int total = _kindCount[k];
            int cap = SoundKinds.MaxPerFrame(f.Id.Kind);
            int emitted = _kindEmitted[k];
            if (emitted >= cap) continue;

            if (total > cap && emitted == cap - 1)
            {
                // Fold this entry and every subsequent entry of the same kind into one
                // centroid voice with a sublinear gain bump.
                int folded = 1;
                Vector2 posSum = f.Pos;
                float maxGain = f.Gain;
                for (int j = i + 1; j < count; j++)
                {
                    if (_pendingFires[j].Id.Kind != f.Id.Kind) continue;
                    folded++;
                    posSum += _pendingFires[j].Pos;
                    if (_pendingFires[j].Gain > maxGain) maxGain = _pendingFires[j].Gain;
                }
                float boost = MathF.Min(CoalesceGainMax, 1f + 0.14f * MathF.Sqrt(folded - 1));
                Start(f.Id, maxGain * boost, f.Pitch, posSum / folded, loop: false);
                _kindEmitted[k] = cap;
            }
            else
            {
                Start(f.Id, f.Gain, f.Pitch, f.Pos, loop: false);
                _kindEmitted[k] = emitted + 1;
            }
        }

        _pendingFires.Clear();
    }

    private Voice Start(SoundId id, float gain, float pitch, Vector2 pos, bool loop)
    {
        bool isLoop = loop || SoundKinds.IsLoop(id.Kind);
        if (!isLoop && _voices.Count >= MaxLiveVoices) return null;

        var inst = _backend.Start(id.Kind, id.VariantSeed, isLoop, Clamp(pitch, -1f, 1f));
        if (inst == null) return null;

        var v = new Voice { Id = id, Kind = id.Kind, Inst = inst, Pos = pos,
                            TargetGain = gain, Loop = isLoop };
        _voices.Add(v);
        if (isLoop) _byId[id] = v;                     // only loops are retargetable by id
        return v;
    }

    // Apply this frame's gains, retire departed loops and finished one-shots.
    // `listener` is the camera position — pan and falloff are relative to what's on screen.
    public void EndFrame(Vector2 listener, float dt)
    {
        FlushPendingFires();

        for (int i = _voices.Count - 1; i >= 0; i--)
        {
            var v = _voices[i];
            if (v.Inst == null) { Remove(i, v); continue; }

            // A loop nobody sustained this frame is on its way out.
            if (v.Loop && !v.SustainedThisFrame)
            {
                v.Fade -= dt / FadeSeconds;
                if (v.Fade <= 0f) { Stop(v); Remove(i, v); continue; }
            }

            if (!v.Loop && v.Inst.IsStopped) { Stop(v); Remove(i, v); continue; }

            float dist = Vector2.Distance(v.Pos, listener);
            float fall = 1f - Clamp((dist - FalloffStart) / (FalloffEnd - FalloffStart), 0f, 1f);
            v.Inst.Volume = Clamp(v.TargetGain * v.Fade * fall * MasterVolume, 0f, 1f);
            v.Inst.Pan    = Clamp((v.Pos.X - listener.X) / PanWidth, -1f, 1f);
        }
    }

    private void Remove(int i, Voice v)
    {
        _voices.RemoveAt(i);
        if (v.Loop && _byId.TryGetValue(v.Id, out var held) && ReferenceEquals(held, v))
            _byId.Remove(v.Id);
    }

    private static void Stop(Voice v)
    {
        v.Inst?.Stop();
    }

    // Kill everything — stage reload, or leaving a match.
    public void StopAll()
    {
        for (int i = 0; i < _voices.Count; i++) Stop(_voices[i]);
        _voices.Clear();
        _byId.Clear();
        _pendingFires.Clear();
        _seen.Clear();
        _order.Clear();
    }

    private static float Clamp(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);
}
