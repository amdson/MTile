using Microsoft.Xna.Framework;

namespace MTile.Tests.ClipSlice;

internal enum Response { Reference, StanceFirst, Blend, Recover, Terrain, TerrainRecover, Guarded }

// Experimental swing feedback on the production gait (GaitClip.Feedback). Observe the
// solved toe after each CharacterAnimator.Update; the reading affects the NEXT tick only,
// through the two hook calls inside GaitClip.Advance.
internal sealed class SwingFeedback : IGaitPhaseFeedback
{
    private readonly Response _mode;
    private readonly CharacterAnimator _anim;
    private readonly int _hip;
    private readonly SkeletonPose _base;
    // The pending reading: its value, the foot (planner index and bone) it measured and
    // the identity of the request it measured. It stays pending until the next
    // AdjustObservation, even across ticks whose gait never advanced (a suspended gait).
    private float _pending, _cooldown;
    private int _foot = -1, _pendingBone = -1, _lastFoot = -1, _streak;
    private ObservationId _pendingId;
    private bool _use, _phaseJump;
    private readonly Vector2[] _lastWish = new Vector2[StepPlanner.MaxFeet];
    private readonly ObservationId[] _lastId = new ObservationId[StepPlanner.MaxFeet];
    private readonly bool[] _valid = new bool[StepPlanner.MaxFeet];
    public bool FeedbackEnabled = true;
    public int Readings, Applied, Resets, Discarded;
    // True between a reading and the next AdjustObservation that consumes or drops it.
    public bool HasPending => _pending != 0;
    public int PendingBone => _pendingBone;
    // Test seam: relabel the pending reading, to show the gate on a revision that the
    // production order cannot strand (see AnimSwingIdentityTests).
    internal ObservationId PendingId { get => _pendingId; set => _pendingId = value; }

    public SwingFeedback(CharacterAnimator anim, Response mode)
    {
        _mode = mode;
        _anim = anim;
        _hip = anim.Skeleton.IndexOf("hip");
        _base = anim.Skeleton.CreatePose();
    }

    // Staleness is observation identity: a reading applies only while the gait's request
    // for that foot still Continues the one it measured. That covers clip entry, loop-back
    // and resume after suspension (Activation), a new swing or a replan (Revision), and the
    // first tick, a long frame, a displayed-facing change and a teleport (Epoch). Identity
    // is read here at the right moment: Activation and Epoch already describe this tick,
    // and the planner has not yet run, so its serial is still the one the reading measured.
    public void AdjustObservation(GaitClip gait, ClipStrideTrack track, in CharacterAnimSample s, AnimSolverConfig cfg,
        float phase, bool discontinuity, ref bool observed, ref float observedPhase)
    {
        if (_pending != 0 && !_pendingId.Continues(_anim.GaitRequestId(_pendingBone, swing: true)))
        {
            _pending = 0;
            Discarded++;
        }
        var timing = gait.Timing;   // still the previous tick's result
        _use = FeedbackEnabled && cfg.PhaseServoEnabled && _pending != 0 && timing.State == TimingState.Traveling
            && (!observed || _mode != Response.StanceFirst)
            && SupportQuery.Revalidate(s.Chunks, gait.Planner.Plans[_foot].Support);
        if (_use)
        {
            float error = observed ? .5f * (GaitTiming.WrapHalf(observedPhase - phase) + _pending) : _pending;
            observedPhase = SolveProblem.Wrap01(phase + error);
            observed = true;
            Applied++;
        }
    }

    public bool TryReenter(GaitClip gait, ClipStrideTrack track, in CharacterAnimSample s, ref float phase)
    {
        var step = gait.Timing;
        _cooldown = Math.Max(0, _cooldown - s.Dt);
        bool reset = _use && !step.Reentered && step.State == TimingState.Traveling &&
            _mode is Response.Recover or Response.TerrainRecover or Response.Guarded &&
            TryRecover(gait, track, s, gait.EntryPhase, ref phase);
        _pending = 0;
        // Not covered by identity: a phase jump inside one request. Timing re-entry and this
        // observer's own reset move the clock without changing what the gait asked for, so
        // the request keeps its id, but this tick's DeltaPhase no longer spans the wish
        // secant. Skip measuring on such a tick.
        _phaseJump = step.Reentered || reset;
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
        // secant uses two actual targets of the same committed swing: both ends must
        // carry the same request identity.
        _base.CopyFrom(p.BasePose);
        var hip = _base.ComputeWorld(p.Root)[_hip].Translation;
        var actualHip = pose.WorldOf(_hip).Translation;
        int foot = -1;
        float best = 0;
        for (int i = 0; i < planner.FeetCount; i++)
        {
            var f = planner.Plans[i];
            var id = _anim.GaitRequestId(f.Bone, swing: true);
            bool eligible = !_phaseJump && hipInfluence >= .98f && f.State == FootPlanState.Swing && f.HasSupport
                && p.Cfg.SwingTargetsEnabled && f.Replan == StepReplan.None && f.SwingU < .85f
                && timing.DeltaPhase > .001f && timing.State == TimingState.Traveling;
            var wish = (f.Target - hip) / p.Scale;
            if (FeedbackEnabled && eligible && _valid[i] && _lastId[i].Continues(id))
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
                    if (MathF.Abs(e) > MathF.Abs(best)) { best = e; foot = i; }
                }
            }
            _lastWish[i] = wish;
            _lastId[i] = id;
            _valid[i] = eligible;
        }
        _phaseJump = false;
        if (foot >= 0)
        {
            Readings++;
            _pending = best;
            _foot = foot;
            _pendingBone = planner.Plans[foot].Bone;
            _pendingId = _anim.GaitRequestId(_pendingBone, swing: true);
        }
        _streak = foot >= 0 && best > .04f ? (_lastFoot == foot ? _streak + 1 : 1) : 0;
        _lastFoot = foot;
    }
}
