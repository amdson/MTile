using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// A movement- or driver-sourced overlay request for one frame: paint `Clip` sampled at
// normalized time `Tau` over the base pose. `Key` identifies the request across frames so
// an in-progress fade stays on its slot (see OverlayStack.Update's matching rules).
public struct OverlayRequest
{
    public string            Key;
    public AnimationDocument Clip;
    public float             Tau;
    public bool              LowPriority;
    public OverlayRequest(string key, AnimationDocument clip, float tau, bool lowPriority = false)
    { Key = key; Clip = clip; Tau = tau; LowPriority = lowPriority; }
}

// The overlay compositor: an ordered stack of crossfading motion layers painted over the
// base clip's pose (extracted from CharacterAnimator — the slot lifecycle is bookkeeping,
// not solve math). Slot 0 is PRIVILEGED — the Action-FSM overlay that drives ActionWeight /
// ActionBound / the knife pose; slots 1+ serve movement/driver requests, matched by key.
//
// Compositing model is alpha-over (painter's algorithm), NOT a weighted average: slots are
// painted foreground-last (slot 0 wins a shared bone), each at a per-bone opacity in [0,1]
// (Region mask × eased weight, OffRegionWeight outside the mask). The base layer's surviving
// coefficient per bone is the order-independent product Π(1−w) over the active slots — cached
// in BaseBlend, which the cadence solver's analytic Jacobian scales each base-driven (Δφ)
// column by. Everything here is frozen per frame BEFORE the solve runs: poses are sampled
// once in Update, so Compose applies the same constant blend to every candidate pose the
// solver scores.
public sealed class OverlayStack
{
    // Asymmetric on purpose: GroundSlash1 lasts ~0.14s, so the overlay must register almost
    // immediately; the slow ease-out keeps the arm raised across the brief ReadyAction gaps
    // between combo hits instead of dipping back to the walk pose.
    private const float EaseIn             = 25f;   // 1/s — weight rise rate while a clip is bound
    private const float EaseOut            = 8f;    // 1/s — weight release rate while fading
    private const float LowPriorityEaseIn  = 14f;   // 1/s — fluid raise for ambient/build overlays
    private const float LowPriorityEaseOut = 18f;   // 1/s — prompt yield when higher-priority motion enters
    private const int   SlotCount          = 3;     // Action (0) + two movement/background overlays
    private const float WeightEps          = 0.02f; // snap invisible <2% fade tails cleanly to 0 (~0.5s)

    private sealed class Slot
    {
        public string             Key;         // source id (action / request key); null = idle
        public AnimationDocument  Clip;        // target clip this frame; null = idle / fading out
        public bool[]             Mask;        // Region bone mask (held through the fade-out)
        public float              OffWeight;   // Clip.OffRegionWeight for bones outside Mask (0 = hard mask)
        public float              Weight;      // eased opacity 0..1
        public float              Tau;
        public bool               LowPriority; // ambient/build layer: prefers back-most slot & yields promptly
        public bool               Active;      // composed this frame (Weight>eps && Mask!=null)
        public readonly SkeletonPose Pose;     // last-sampled overlay pose (persisted for the fade-out)
        public readonly float[]   BoneWeight;  // per-bone opacity ((Mask?1:OffWeight)*Weight) — compose scratch
        public Slot(Skeleton rig) { Pose = rig.CreatePose(); BoneWeight = new float[rig.Count]; }
    }

    private readonly Skeleton _rig;
    private readonly bool[][] _regionMasks;                    // per-AnimRegion bone masks (shared with the animator)
    private readonly Slot[]   _slots;
    private readonly float[]  _baseBlend;                      // per-bone Π(1−w) over the active slots
    private readonly bool[]   _claimed = new bool[SlotCount];  // request→slot assignment scratch
    private readonly int[]    _slotReq = new int[SlotCount];   // slot→request index scratch (-1 = unbound)
    private readonly SkeletonPose _kfA, _kfB, _kfC, _kfD;      // sampling scratch (C1 keyframe quad)

    public OverlayStack(Skeleton rig, bool[][] regionMasks)
    {
        _rig = rig;
        _regionMasks = regionMasks;
        _slots = new Slot[SlotCount];
        for (int i = 0; i < _slots.Length; i++) _slots[i] = new Slot(rig);
        _baseBlend = new float[rig.Count];
        for (int i = 0; i < _baseBlend.Length; i++) _baseBlend[i] = 1f;
        _kfA = rig.CreatePose(); _kfB = rig.CreatePose();
        _kfC = rig.CreatePose(); _kfD = rig.CreatePose();
    }

    // The Action slot's eased opacity (drives CharacterAnimState.ActionWeight and the
    // upper-body stiffness ramp) and whether an action clip is currently bound (vs fading).
    public float        ActionWeight => _slots[0].Weight;
    public bool         ActionBound  => _slots[0].Clip != null;
    public string       ActionKey    => _slots[0].Key;
    // The bound action clip's region (meaningful only while ActionBound).
    public AnimRegion   ActionRegion => _slots[0].Clip?.Region ?? AnimRegion.UpperBody;
    // The raw action-overlay pose (authored attack trajectory at its τ, full weight, no pose
    // smoothing) — for hosts anchoring effects to the full authored motion (the slash glow).
    public SkeletonPose ActionPose   => _slots[0].Pose;

    // Blend the freshly-sampled Action slot pose (slot 0) from an outgoing saved pose toward
    // this frame's newly sampled clip pose BEFORE composition. Called at most once per frame
    // after Update (never inside the solver) so Compose, ActionPose, aim capture, and hand
    // attachments all see the same bridged pose.
    public void BlendActionPoseFrom(SkeletonPose fromPose, float targetAlpha)
    {
        var slot = _slots[0];
        if (slot.Clip == null || fromPose == null) return;
        float t = MathHelper.Clamp(targetAlpha, 0f, 1f);
        if (t >= 1f) return;
        for (int i = 0; i < _rig.Count; i++)
            slot.Pose.Local[i] = BoneTransform.Lerp(fromPose.Local[i], slot.Pose.Local[i], t);
    }

    public void AppendAttachments(List<AttachmentSample> output)
    {
        for (int i = _slots.Length - 1; i >= 0; i--)
        {
            var s = _slots[i];
            if (s.Clip != null && s.Active)
                AttachmentSampling.Append(s.Clip, s.Tau, s.Weight, output, _rig, s.BoneWeight);
        }
    }

    public bool    AnyActive { get; private set; }   // any slot composed this frame

    internal bool IsKeyBound(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        for (int si = 1; si < _slots.Length; si++)
            if (_slots[si].Clip != null && string.Equals(_slots[si].Key, key, StringComparison.Ordinal))
                return true;
        return false;
    }

    internal float KeyWeight(string key)
    {
        if (string.IsNullOrEmpty(key)) return 0f;
        for (int si = 1; si < _slots.Length; si++)
            if (string.Equals(_slots[si].Key, key, StringComparison.Ordinal))
                return _slots[si].Weight;
        return 0f;
    }
    // Per-bone Π(1−w): the base layer's surviving coefficient under the active overlays. The
    // cadence Jacobian's Δφ channel is scaled by this (advancing the phase only moves the base
    // layer; an overlay at opacity w absorbs fraction w of that motion). The array identity is
    // stable — the animator aliases it once.
    public float[] BaseBlend => _baseBlend;

    // Resolve one frame: bind/ease the Action slot from the action layer, match `requests`
    // onto slots 1+ (key match first so an in-progress fade keeps its slot; then idle slots
    // adopt new requests; unmatched slots fade out holding their last pose/mask), and refresh
    // the per-bone weights + BaseBlend. Call once per frame BEFORE anything composes.
    public void Update(string actionKey, AnimationDocument actionClip, float actionTau,
                       List<OverlayRequest> requests, float dt)
    {
        Bind(_slots[0], actionKey, actionClip, lowPriority: false);
        Ease(_slots[0], actionClip, actionTau, dt);

        Array.Clear(_claimed, 0, _claimed.Length);
        for (int si = 1; si < _slots.Length; si++) _slotReq[si] = -1;
        int reqCount = Math.Min(requests.Count, _claimed.Length);

        // Pass 1: keep in-progress slots bound to their existing key so weight stays continuous.
        for (int si = 1; si < _slots.Length; si++)
        {
            for (int k = 0; k < reqCount; k++)
                if (!_claimed[k] && string.Equals(requests[k].Key, _slots[si].Key, StringComparison.Ordinal))
                { _slotReq[si] = k; _claimed[k] = true; break; }
        }

        // Pass 2a: adopt new normal-priority movement overlays on the highest-priority idle slots (1..N-1).
        for (int k = 0; k < reqCount; k++)
        {
            if (_claimed[k] || requests[k].LowPriority) continue;
            for (int si = 1; si < _slots.Length; si++)
                if (_slotReq[si] < 0 && _slots[si].Weight <= WeightEps)
                { _slotReq[si] = k; _claimed[k] = true; break; }
        }

        // Pass 2b: adopt new low-priority overlays (e.g. ambient build poses) on the back-most idle
        // slots (N-1..1), so any higher-priority movement or action overlay paints over them.
        for (int k = 0; k < reqCount; k++)
        {
            if (_claimed[k] || !requests[k].LowPriority) continue;
            for (int si = _slots.Length - 1; si >= 1; si--)
                if (_slotReq[si] < 0 && _slots[si].Weight <= WeightEps)
                { _slotReq[si] = k; _claimed[k] = true; break; }
        }

        for (int si = 1; si < _slots.Length; si++)
        {
            int req = _slotReq[si];
            if (req >= 0)
            {
                var r = requests[req];
                Bind(_slots[si], r.Key, r.Clip, r.LowPriority);
                Ease(_slots[si], r.Clip, r.Tau, dt);
            }
            else
            {
                Bind(_slots[si], _slots[si].Key, null, _slots[si].LowPriority);   // fade out (holds mask/pose)
                Ease(_slots[si], null, 0f, dt);
            }
        }

        AnyActive = false;
        for (int i = 0; i < _rig.Count; i++) _baseBlend[i] = 1f;
        foreach (var slot in _slots)
        {
            if (!slot.Active) continue;
            AnyActive = true;
            // Per-bone survival of the base layer, using each bone's GRADED weight so a graded
            // off-region overlay correctly reports the legs as only partly overridden. Off-region
            // bones at OffWeight=0 contribute *=1 (no-op) — the old hard-mask product exactly.
            for (int i = 0; i < _rig.Count; i++)
                _baseBlend[i] *= 1f - slot.BoneWeight[i];
        }
    }

    // Paint the frozen overlay poses onto `pose` — the single point the solve and the draw
    // share, so both evaluate the SAME post-blend skeleton. No-op when nothing is active.
    public void Compose(SkeletonPose pose)
    {
        if (!AnyActive) return;
        // Foreground-LAST (slot 0, the Action overlay, wins a shared bone over a movement
        // overlay). BaseBlend is a product → order-independent, so the analytic Jacobian stays
        // consistent regardless of this paint order.
        for (int si = _slots.Length - 1; si >= 0; si--)
            if (_slots[si].Active) Paint(pose, _slots[si].Pose, _slots[si].BoneWeight);
    }

    // Paint a motion layer onto the accumulator pose: per bone, blend toward the layer by its
    // opacity (0 keeps the accumulator, 1 takes the layer; shortest-path angle lerp). The one
    // composition primitive for all motion layers; allocation-free.
    private void Paint(SkeletonPose acc, SkeletonPose layer, float[] weight)
    {
        for (int i = 0; i < _rig.Count; i++)
        {
            float w = weight[i];
            if (w > 0f) acc.Local[i] = BoneTransform.Lerp(acc.Local[i], layer.Local[i], w);
        }
    }

    // Point a slot at a target overlay (key + clip). On a KEY change rebind the clip and (when
    // non-null) its Region mask; a null clip keeps the prior mask/pose so a fade-out blends away
    // from the last sample, not garbage. Weight is NOT reset → a combo rebind keeps the arm up.
    private void Bind(Slot slot, string key, AnimationDocument clip, bool lowPriority)
    {
        if (!string.Equals(key, slot.Key, StringComparison.Ordinal))
        {
            slot.Key = key;
            slot.Clip = clip;
            if (clip != null)
            {
                slot.Mask = _regionMasks[(int)clip.Region];
                slot.OffWeight = clip.OffRegionWeight;
                slot.LowPriority = lowPriority;
            }
        }
        else
        {
            slot.Clip = clip;
            if (clip != null) slot.LowPriority = lowPriority;
        }
    }

    // Ease a slot's opacity toward 1 (clip bound) or 0 (fading), sample its pose at τ when
    // bound, and refresh its per-bone compose weights / Active flag. A fully faded, unbound
    // slot snaps to 0 and frees its key for reuse.
    private void Ease(Slot slot, AnimationDocument clip, float tau, float dt)
    {
        bool bound = clip != null;
        slot.Tau = tau;
        float wRate = slot.LowPriority
            ? (bound ? LowPriorityEaseIn : LowPriorityEaseOut)
            : (bound ? EaseIn : EaseOut);
        slot.Weight += ((bound ? 1f : 0f) - slot.Weight) * (1f - MathF.Exp(-wRate * dt));
        if (bound)
            AnimationSampler.SampleSmooth(clip, tau, _kfA, _kfB, _kfC, _kfD, slot.Pose);
        slot.Active = slot.Weight > WeightEps && slot.Mask != null;
        if (slot.Active)
            for (int i = 0; i < _rig.Count; i++)
                slot.BoneWeight[i] = (slot.Mask[i] ? 1f : slot.OffWeight) * slot.Weight;
        else if (!bound) { slot.Weight = 0f; slot.Key = null; slot.LowPriority = false; }   // snap the fade tail, free the slot
    }
}
