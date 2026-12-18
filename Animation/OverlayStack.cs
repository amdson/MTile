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
    public AnimRegion?       Mask;  // null uses the authored region
    public OverlayRequest(string key, AnimationDocument clip, float tau, bool lowPriority = false, AnimRegion? mask = null)
    { Key = key; Clip = clip; Tau = tau; LowPriority = lowPriority; Mask = mask; }
}

// Compatibility policy for existing callers. Keep the foreground slot and two
// keyed background slots. Every slot uses the same PoseLayer and named masks.
public sealed class OverlayStack
{
    private const int SlotCount = 3;
    private readonly ClipSampler _sampler;
    private readonly Skeleton _rig;
    private readonly bool[][] _regionMasks;                    // per-AnimRegion bone masks (shared with the animator)
    private readonly PoseLayer[]   _slots;
    private readonly float[]  _baseBlend;                      // per-bone Π(1−w) over the active slots
    private readonly bool[]   _claimed = new bool[SlotCount];  // request→slot assignment scratch
    private readonly int[]    _slotReq = new int[SlotCount];   // slot→request index scratch (-1 = unbound)

    public OverlayStack(Skeleton rig, bool[][] regionMasks) : this(rig, regionMasks, new ClipSampler(rig)) { }

    internal OverlayStack(Skeleton rig, bool[][] regionMasks, ClipSampler sampler)
    {
        _sampler = sampler;
        _rig = rig;
        _regionMasks = regionMasks;
        _slots = new PoseLayer[SlotCount];
        for (int i = 0; i < _slots.Length; i++) _slots[i] = new PoseLayer(rig);
        _baseBlend = new float[rig.Count];
        for (int i = 0; i < _baseBlend.Length; i++) _baseBlend[i] = 1f;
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
    // Surviving influence of the placement pose on each bone.
    public float[] BaseBlend => _baseBlend;

    // Resolve one frame: bind/ease the Action slot from the action layer, match `requests`
    // onto slots 1+ (key match first so an in-progress fade keeps its slot; then idle slots
    // adopt new requests; unmatched slots fade out holding their last pose/mask), and refresh
    // the per-bone weights + BaseBlend. Call once per frame BEFORE anything composes.
    public void Update(string actionKey, AnimationDocument actionClip, float actionTau,
                       List<OverlayRequest> requests, float dt)
    {
        _slots[0].Update(new OverlayRequest(actionKey, actionClip, actionTau), dt, _sampler, _regionMasks);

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
                if (_slotReq[si] < 0 && _slots[si].Weight <= PoseLayer.WeightEps)
                { _slotReq[si] = k; _claimed[k] = true; break; }
        }

        // Pass 2b: adopt new low-priority overlays (e.g. ambient build poses) on the back-most idle
        // slots (N-1..1), so any higher-priority movement or action overlay paints over them.
        for (int k = 0; k < reqCount; k++)
        {
            if (_claimed[k] || !requests[k].LowPriority) continue;
            for (int si = _slots.Length - 1; si >= 1; si--)
                if (_slotReq[si] < 0 && _slots[si].Weight <= PoseLayer.WeightEps)
                { _slotReq[si] = k; _claimed[k] = true; break; }
        }

        for (int si = 1; si < _slots.Length; si++)
        {
            int req = _slotReq[si];
            var request = req >= 0 ? requests[req] : new OverlayRequest(_slots[si].Key, null, 0f);
            _slots[si].Update(request, dt, _sampler, _regionMasks);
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
        for (int si = _slots.Length - 1; si >= 0; si--)
            _slots[si].Paint(pose);
    }
}
