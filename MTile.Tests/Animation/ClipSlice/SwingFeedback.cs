using Microsoft.Xna.Framework;

namespace MTile.Tests.ClipSlice;

internal enum Response { Reference, StanceFirst, Blend, Recover, Terrain, TerrainRecover, Guarded }

// Experimental swing feedback on the production gait (GaitClip.Feedback). Observe the
// solved toe after each CharacterAnimator.Update; the reading affects the NEXT tick only,
// through the two hook calls inside GaitClip.Advance.
internal sealed class SwingFeedback : IGaitPhaseFeedback
{
    private readonly Response _mode;
    private readonly int _hip;
    private readonly SkeletonPose _base;
    private float _pending, _cooldown;
    private int _facing, _streak;
    private bool _cut, _use;
    private readonly Vector2[] _lastWish = new Vector2[StepPlanner.MaxFeet];
    private readonly bool[] _valid = new bool[StepPlanner.MaxFeet];
    private int _foot = -1;
    public bool FeedbackEnabled = true;
    public int Readings, Applied, Resets;

    public SwingFeedback(Skeleton rig, Response mode)
    {
        _mode = mode;
        _hip = rig.IndexOf("hip");
        _base = rig.CreatePose();
    }

    // Production only cuts on clip entry and loop-back. The experiment also cuts on
    // the first tick, a facing change and a long frame.
    public void AdjustObservation(GaitClip gait, ClipStrideTrack track, in CharacterAnimSample s,
        float phase, bool discontinuity, ref bool observed, ref float observedPhase)
    {
        _cut = discontinuity || _facing == 0 || s.Facing != _facing || s.Dt > .04f;
        bool stance = observed && !_cut;
        var timing = gait.Timing;   // still the previous tick's result
        _use = FeedbackEnabled && !_cut && _pending != 0 && timing.State == TimingState.Traveling
            && (!stance || _mode != Response.StanceFirst)
            && SupportQuery.Revalidate(s.Chunks, gait.Planner.Plans[_foot].Support);
        if (_use)
        {
            float error = stance ? .5f * (GaitTiming.WrapHalf(observedPhase - phase) + _pending) : _pending;
            observedPhase = SolveProblem.Wrap01(phase + error);
            Applied++;
        }
        observed = stance || _use;
    }

    public bool TryReenter(GaitClip gait, ClipStrideTrack track, in CharacterAnimSample s, ref float phase)
    {
        var step = gait.Timing;
        _cooldown = Math.Max(0, _cooldown - s.Dt);
        bool reset = _use && !step.Reentered && step.State == TimingState.Traveling &&
            _mode is Response.Recover or Response.TerrainRecover or Response.Guarded &&
            TryRecover(gait, track, s, gait.EntryPhase, ref phase);
        _pending = 0;
        _cut |= step.Reentered || reset;
        _facing = s.Facing;
        return reset;
    }

    // One forward candidate, within this same swing. Use a local linear
    // prediction of squared phase error in cycles. No enumeration of solver trials.
    private bool TryRecover(GaitClip gait, ClipStrideTrack track, in CharacterAnimSample s, float entry, ref float phase)
    {
        if (_streak < 3 || _pending <= 0 || _cooldown > 0) return false;
        const float penalty = .04f * .04f;
        float jump = Math.Min(.05f, _pending);
        float remaining = _pending - jump;
        if (remaining * remaining + penalty >= _pending * _pending) return false;
        float next = SolveProblem.Wrap01(phase + jump);
        var planner = gait.Planner;
        for (int i = 0; i < planner.FeetCount; i++)
        {
            var ft = track.Feet[i];
            var plan = planner.Plans[i];
            if (!plan.HasSupport || !SupportQuery.Revalidate(s.Chunks, plan.Support)) return false;
            if (plan.State == FootPlanState.Stance)
            {
                if (ft.StanceAt(next, out _) != ft.StanceAt(entry, out _) ||
                    Vector2.Distance(plan.Target, s.Position) > ft.MaxReachRig * Game1.SkeletonScale) return false;
            }
            else
            {
                if (ft.SwingAt(next, out float u) != ft.SwingAt(entry, out _)) return false;
                // Preserving swing identity alone can leave too little time to land.
                if (_mode == Response.Guarded && u >= .75f) return false;
            }
        }
        phase = next;
        _cooldown = .25f;
        Resets++;
        return true;
    }

    public static float Project(Vector2 tangent, Vector2 miss)
        => Math.Clamp(Vector2.Dot(tangent, miss) / (tangent.LengthSquared() + 1f), -.08f, .08f);

    // `pose` is the emitted pose with world transforms at the drawn rig root.
    public void Observe(SolveProblem p, StepPlanner planner, TimingResult timing, SkeletonPose pose, float hipInfluence)
    {
        if (_mode == Response.Reference) return;
        // Compare hip-relative requests to hip-relative output. The backward
        // secant uses two actual targets of the same committed swing.
        _base.CopyFrom(p.BasePose);
        var hip = _base.ComputeWorld(p.Root)[_hip].Translation;
        var actualHip = pose.WorldOf(_hip).Translation;
        int previous = _foot;
        _foot = -1;
        for (int i = 0; i < planner.FeetCount; i++)
        {
            var f = planner.Plans[i];
            bool eligible = !_cut && hipInfluence >= .98f && f.State == FootPlanState.Swing && f.HasSupport
                && p.Cfg.SwingTargetsEnabled && f.Replan == StepReplan.None && f.SwingU < .85f
                && timing.DeltaPhase > .001f && timing.State == TimingState.Traveling;
            var wish = (f.Target - hip) / p.Scale;
            if (FeedbackEnabled && eligible && _valid[i])
            {
                var v = (wish - _lastWish[i]) / timing.DeltaPhase;
                var miss = (pose.WorldOf(f.Bone).Translation - actualHip) / p.Scale - wish;
                // A soft swing target can miss even on an empty floor. Only
                // count displacement away from a face obstructing the request.
                bool terrain = _mode is Response.Terrain or Response.TerrainRecover or Response.Guarded;
                bool displaced = !terrain || (NoPenetrationConstraint.Potential(p.Surfaces, p.Contacts,
                    f.Bone, f.Target, out float depth, out var gradient) && depth > .5f &&
                    Vector2.Dot(miss, gradient) < 0);
                if (displaced && v.LengthSquared() > 25f && miss.LengthSquared() > 1f)
                {
                    float e = Project(v, miss);
                    if (MathF.Abs(e) > MathF.Abs(_pending)) { _pending = e; _foot = i; }
                }
            }
            _lastWish[i] = wish;
            _valid[i] = eligible;
        }
        if (_foot >= 0) Readings++;
        _streak = _pending > .04f ? (previous == _foot ? _streak + 1 : 1) : 0;
    }
}
