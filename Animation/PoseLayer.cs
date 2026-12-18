using System;
using Microsoft.Xna.Framework;

namespace MTile;

// One reusable keyframe quad per animator. All samples are serial and the
// destination belongs to the caller, so layers can share the same scratch.
internal sealed class ClipSampler(Skeleton rig)
{
    private readonly SkeletonPose _a = rig.CreatePose(), _b = rig.CreatePose(),
        _c = rig.CreatePose(), _d = rig.CreatePose();

    public void Sample(AnimationDocument motion, float time, SkeletonPose pose)
        => AnimationSampler.SampleSmooth(motion, time, _a, _b, _c, _d, pose);
}

// Retains the last sampled pose and mask through a fade. Request selection,
// clock ownership, geometric constraints and attachment lifetimes stay outside.
internal sealed class PoseLayer(Skeleton rig)
{
    public const float WeightEps = .02f;
    public readonly SkeletonPose Pose = rig.CreatePose();
    public readonly float[] BoneWeight = new float[rig.Count];
    public string Key { get; private set; }
    public AnimationDocument Clip { get; private set; }
    public float Tau { get; private set; }
    public float Weight { get; private set; }
    public bool Active => Weight > WeightEps && _mask != null;
    private bool[] _mask;
    private float _offWeight;
    private bool _lowPriority;

    public void Update(in OverlayRequest request, float dt, ClipSampler sampler, bool[][] masks)
    {
        Clip = request.Clip;
        Tau = request.Tau;
        Key = request.Key;
        bool bound = Clip != null;
        if (bound)
        {
            _mask = masks[(int)(request.Mask ?? Clip.Region)];
            _offWeight = Clip.OffRegionWeight;
            _lowPriority = request.LowPriority;
            sampler.Sample(Clip, Tau, Pose);
        }

        // Keep weight on rebind so adjacent hits carry through a combo.
        float rate = _lowPriority ? (bound ? 14f : 18f) : (bound ? 25f : 8f);
        Weight += ((bound ? 1f : 0f) - Weight) * (1f - MathF.Exp(-rate * dt));
        if (Active)
            for (int i = 0; i < BoneWeight.Length; i++)
                BoneWeight[i] = (_mask[i] ? 1f : _offWeight) * Weight;
        else if (!bound)
        {
            Weight = 0;
            Key = null;
            _lowPriority = false;
        }
    }

    public void Paint(SkeletonPose output)
    {
        if (!Active) return;
        for (int i = 0; i < BoneWeight.Length; i++)
            if (BoneWeight[i] > 0)
                output.Local[i] = BoneTransform.Lerp(output.Local[i], Pose.Local[i], BoneWeight[i]);
    }
}
