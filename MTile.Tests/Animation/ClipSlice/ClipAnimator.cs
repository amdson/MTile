using Microsoft.Xna.Framework;

namespace MTile.Tests.ClipSlice;

// Executable design spike. Only forward, terrain-planned gait and the three
// competing/following motions below are in scope. No call to CharacterAnimator.
[Flags]
internal enum Claim { None = 0, Placement = 1, Support = 2, Left = 4, Right = 8 }

internal sealed class ClipAnimator
{
    private readonly GaitClip _gait;
    private readonly PoseFit _fit;
    private readonly Layer _tuck, _slash;
    private readonly Layer[] _layers;
    private readonly float[] _snap;
    private readonly int _left, _right, _hip;
    private readonly SkeletonPose _entry;
    public SkeletonPose Pose => _fit.Output;
    public Vector2 Root => _fit.Root;
    public GaitClip Gait => _gait;
    public SolveProblem Problem => _fit.Problem;
    public bool SlashActive => _slash.Active;
    public float SlashWeight => _slash.Weight;
    // Production requests LowRun before advancing the gait. Compare both clock conventions.
    public bool UseEntryClockForTuck { get; init; }
    public float TuckTime => _tuck.Time;
    public int Solves => _fit.Solves;

    public ClipAnimator(Skeleton rig, List<AnimationDocument> docs, AnimClip gait, Response response)
    {
        var skel = SkeletonComposition.WithClipBones(rig, docs);
        AnimationDocument Doc(string type) => docs.Single(d => d.Type == type && d.Skeleton == rig.Name);
        _fit = new PoseFit(skel);
        _entry = skel.CreatePose();
        _snap = new float[skel.Count];
        _hip = skel.IndexOf("hip");
        _left = skel.IndexOf("arm_l_lower");
        _right = skel.IndexOf("arm_r_lower");
        _gait = new GaitClip(skel, Doc(gait.ToString()), response);
        _tuck = new Layer(skel, Doc("LowRun"), Claim.None);
        _slash = new Layer(skel, Doc("GroundSlash1"), Claim.Right, fast: true);
        _layers = [_tuck, _slash];
    }

    // Ordered admission. A rejected multi-hand claim cannot leak a reservation.
    internal static bool Admit(ref Claim taken, Claim required)
    {
        if ((taken & required) != 0) return false;
        taken |= required;
        return true;
    }

    public void Update(in CharacterAnimSample s)
    {
        if (s.Chunks == null || !s.Grounded || s.Dt <= 0 || s.Velocity.X * s.Facing <= 0)
            throw new ArgumentException("The clip slice requires a moving, supported gait.");

        var p = Problem;
        p.Cfg.CopyFrom(AnimSolverConfig.Current);
        p.Pins.Clear();
        Claim taken = Claim.None;
        if (s.Pins != null)
            foreach (var pin in s.Pins)
            {
                int b = p.Skeleton.IndexOf(pin.Bone);
                var hand = b == _right ? Claim.Right : b == _left ? Claim.Left
                    : throw new ArgumentException("Only hand pins are supported.");
                if (Admit(ref taken, hand)) p.Pins.Add((b, pin.Target));
            }
        if (!Admit(ref taken, Claim.Placement | Claim.Support))
            throw new InvalidOperationException("No gait owner");
        bool slash = s.Action == "GroundSlash1" && Admit(ref taken, _slash.Requires);
        bool tuck = s.LowCeiling && Admit(ref taken, _tuck.Requires);

        _gait.Advance(s, p.Cfg);
        _tuck.Update(tuck, UseEntryClockForTuck ? _gait.EntryPhase : _gait.Phase, s.Dt);
        _slash.Update(slash, Math.Clamp(s.ActionProgress, 0, 1), s.Dt);
        _gait.Evaluate(s, p, _entry);
        Array.Clear(_snap);
        float hipInfluence = 1;
        foreach (var layer in _layers)
        {
            layer.Paint(p.BasePose, _entry, _snap);
            hipInfluence *= 1 - layer.Opacity(_hip);
        }
        _fit.Solve(s, _entry, _snap);
        _gait.Observe(p, Pose, hipInfluence);
    }

    // Keep just the outgoing sample for a fade. Its claim ended immediately.
    private sealed class Layer(Skeleton rig, AnimationDocument doc, Claim requires, bool fast = false)
    {
        public readonly Claim Requires = requires;
        private readonly bool[] Mask = BoneMask.Resolve(rig, doc.Region);
        private readonly SkeletonPose _sample = rig.CreatePose();
        private readonly Sampler _sampler = new(rig);
        public float Weight, Time;
        public bool Active;

        public void Update(bool active, float time, float dt)
        {
            Active = active;
            Weight += ((active ? 1f : 0f) - Weight) * (1f - MathF.Exp(-(active ? 25f : 8f) * dt));
            if (active) _sampler.Sample(doc, Time = time, _sample);
            else if (Weight <= .02f) Weight = 0;
        }

        public float Opacity(int bone) => Weight > .02f ? Weight * (Mask[bone] ? 1f : doc.OffRegionWeight) : 0;

        public void Paint(SkeletonPose pose, SkeletonPose entry, float[] snap)
        {
            if (Weight <= .02f) return;
            for (int i = 0; i < pose.Count; i++)
            {
                if (fast && Mask[i]) snap[i] = Math.Max(snap[i], Weight);
                float w = Opacity(i);
                if (w <= 0) continue;
                pose.Local[i] = BoneTransform.Lerp(pose.Local[i], _sample.Local[i], w);
                entry.Local[i] = BoneTransform.Lerp(entry.Local[i], _sample.Local[i], w);
            }
        }
    }
}

internal sealed class Sampler(Skeleton rig)
{
    private readonly SkeletonPose _a = rig.CreatePose(), _b = rig.CreatePose(),
        _c = rig.CreatePose(), _d = rig.CreatePose();

    public void Sample(AnimationDocument motion, float phase, SkeletonPose dest)
        => AnimationSampler.SampleSmooth(motion, phase, _a, _b, _c, _d, dest);
}
