using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Experimental timing feedback (MTile.Tests/Animation/ClipSlice). Both calls run inside
// GaitClip.Advance. The game leaves GaitClip.Feedback null.
internal interface IGaitPhaseFeedback
{
    // Before timing advances. gait.Timing still holds the previous tick's result, and the
    // planner still holds the request the last tick measured; Activation (and the
    // animator's ObservationEpoch) already describe this tick. `cfg` is this tick's
    // effective solver config.
    void AdjustObservation(GaitClip gait, ClipStrideTrack track, in CharacterAnimSample s, AnimSolverConfig cfg,
                           float phase, bool discontinuity, ref bool observed, ref float observedPhase);
    // After the advance, before the planner runs. Return true after moving phase;
    // the moved phase also becomes the entry phase.
    bool TryReenter(GaitClip gait, ClipStrideTrack track, in CharacterAnimSample s, ref float phase);
}

// One support owner per character. The selected document parameterizes the gait.
// Entry and current phase deliberately differ. Only Advance reads the prior plan,
// and all geometry is published before any solver trial.
internal sealed class GaitClip
{
    private readonly Skeleton _skeleton;
    private readonly float _scale;
    private readonly SampleSupportPose _sampleContactPose;
    private readonly List<(int bone, float weight, float dweight)> _weightBuf = new();
    private const float ContactSupportBand = SolveProblem.ContactSupportBand;

    public readonly List<ActiveContact> Contacts = new(StepPlanner.MaxFeet);
    public readonly StepPlanner Planner = new();
    public bool PlannerActive { get; private set; }
    public int LoopBackJumps { get; private set; }
    public float EntryPhase { get; private set; }
    // Changes whenever this plan stops being a continuation of the last tick's:
    // a clip entry, a loop-back, or a resume after another owner held support.
    public int Activation { get; private set; }
    private bool _suspended = true;
    public float LastObservedResidual { get; private set; }
    private TimingResult _timing;
    public TimingResult Timing => _timing;
    internal IGaitPhaseFeedback Feedback;   // null = stance-only timing

    public GaitClip(Skeleton rig, float scale, SampleSupportPose sampleContactPose)
    {
        _skeleton = rig;
        _scale = scale;
        _sampleContactPose = sampleContactPose;
    }

    public bool TryLoopBack(AnimationDocument anim, AnimSolverConfig cfg, ref float phase)
    {
        if (!cfg.LoopBackEnabled) return false;
        var plan = LoopBackFor(anim, cfg);
        if (!plan.Jumps || (phase < plan.Exit && phase + MathF.Max(0f, Timing.DeltaPhase) < 1f)) return false;
        float next = Math.Clamp(plan.Entry + (phase - plan.Exit), 0f, 1f - 1e-4f);
        var gait = StrideTrackFor(anim);
        // Recheck at actual overshoot. Keep both stance and swing commitments.
        if (!ClipTransitionGraph.ContactsCompatible(gait, phase, gait, next, 1f / 31f)) return false;
        phase = next;
        LoopBackJumps++;
        return true;
    }

    public void Suspend()
    {
        _suspended = true;
        _timing.State = TimingState.Traveling;
        PlannerActive = false;
        if (Planner.FeetCount > 0) Planner.Reset();
        Contacts.Clear();
    }

    public float Advance(AnimationDocument anim, float phase, bool discontinuity,
                         in CharacterAnimSample s, in AnimHistory history, AnimSolverConfig cfg)
    {
        EntryPhase = phase;
        if (discontinuity || _suspended) Activation++;
        _suspended = false;
        var track = StrideTrackFor(anim);
        float dt = s.Dt, speed = MathF.Abs(s.Velocity.X);
        float observedPhase = 0, residual = 0;
        bool observed = cfg.PhaseServoEnabled && !discontinuity && PlannerActive &&
            GaitTiming.Observe(track, Planner.Plans, Planner.FeetCount, s.Position, s.Facing,
                               _scale, phase, out observedPhase, out residual);
        LastObservedResidual = residual;
        Feedback?.AdjustObservation(this, track, in s, cfg, phase, discontinuity, ref observed, ref observedPhase);
        _timing = GaitTiming.Advance(new TimingInputs
        {
            Clip = anim, Gait = track,
            Phase = phase, PrevRate = _timing.Rate, Dt = dt,
            HasObserved = observed, ObservedPhase = observedPhase,
            ServoGain = cfg.PhaseServoGain, ServoMaxRate = cfg.PhaseServoMaxRate,
            RateSlew = cfg.PhaseRateSlew, ReentryError = cfg.PhaseReentryError,
            Pos = s.Position, PrevPos = history.HasPrev ? history.Prev.Position : s.Position,
            Facing = s.Facing, Scale = _scale, MaxStep = cfg.MaxPhaseStep,
            State = _timing.State, SettleRemaining = _timing.SettleRemaining,
            SettleTimeLeft = _timing.SettleTimeLeft,
            Speed = speed, Grounded = s.Grounded,
            PrevSpeed = history.HasPrev ? MathF.Abs(history.Prev.Velocity.X) : speed,
            SettleSpeed = cfg.SettleSpeed, SettleExitSpeed = cfg.SettleExitSpeed,
            IdleSpeed = GroundLocomotionDriver.WalkSpeedThreshold, SettleTime = cfg.SettleTime,
        });
        phase = SolveProblem.Wrap01(phase + _timing.DeltaPhase);
        if (Feedback != null && Feedback.TryReenter(this, track, in s, ref phase)) EntryPhase = phase;

        PlannerActive = s.Chunks != null && cfg.PlannerEnabled && track != null && track.Feet.Length > 0;
        if (PlannerActive)
            Planner.Update(new PlannerInputs
            {
                BodyPos = s.Position, BodyVel = s.Velocity,
                Facing = s.Facing, Scale = _scale,
                Phase = phase,
                NominalRate = TravelRate(dt), Dt = dt,
                Track = track, Chunks = s.Chunks, PredictAt = s.PredictAt,
                LoopBack = cfg.LoopBackEnabled ? LoopBackFor(anim, cfg) : null,
                Config = cfg,
            });
        else if (Planner.FeetCount > 0)
        {
            Planner.Reset();
            Activation++;   // swing serials restart from zero, so earlier readings must not match
        }
        return phase;
    }

    public void Evaluate(AnimationDocument clip, float phase, float dt, FrameInputs frame)
    {
        if (clip.Contacts is not { Count: > 0 })
        {
            Contacts.Clear();
            return;
        }
        if (!PlannerActive)
        {
            RefreshContacts(clip, phase, dt, frame);
            return;
        }
        MirrorPlans();
        if (!frame.Solver.SwingTargetsEnabled) return;
        for (int i = 0; i < Planner.FeetCount; i++)
        {
            ref readonly var foot = ref Planner.Plans[i];
            if (foot.State == FootPlanState.Swing && foot.HasSupport)
                frame.Swing(foot.Bone, foot.Target);
        }
    }

    // The planner's pace for time-to-touchdown: the cycle rate the body's TRAVEL implies
    // (this frame's travel over the authored cycle distance), not the timing stage's
    // emitted rate. The emitted rate carries the foot servo, which surges ~+50% for a few
    // frames after every touchdown; read as the pace for the whole remaining swing, it
    // shrank the predicted travel to touchdown by a third and committed the other foot's
    // landing 4-7 px short — the backward snap when the contact then pinned it there.
    // Falls back to the emitted rate where travel says nothing (a stationary cycle).
    private float TravelRate(float dt)
    {
        var t = _timing;
        if (t.CycleDistance < 1f || dt <= 0f) return _timing.Rate;
        return MathF.Max(0f, t.Travel) / t.CycleDistance / dt;
    }

    // Stride tracks cached per DOCUMENT REFERENCE — an editor-reloaded doc is a new
    // reference and recompiles; a failed compile caches null (self-plant path, no respam).
    // One track per clip serves both the timing stage and the planner.
    private readonly Dictionary<AnimationDocument, ClipStrideTrack> _strideCache = new();

    private ClipStrideTrack StrideTrackFor(AnimationDocument doc)
    {
        if (doc == null) return null;
        if (!_strideCache.TryGetValue(doc, out var t))
        {
            if (!ClipStrideTrack.TryCompile(doc, _skeleton, out t, out _)) t = null;
            _strideCache[doc] = t;
        }
        return t;
    }

    // Loop-back plans per DOCUMENT REFERENCE (ClipLoopBack), tagged with the knobs they were
    // computed under so a hot-reloaded region/min-loop recomputes.
    private readonly Dictionary<AnimationDocument, (float region, float minLoop, LoopBackPlan plan)> _loopBackCache = new();
    public LoopBackPlan LoopBackFor(AnimationDocument doc, AnimSolverConfig cfg)
    {
        if (_loopBackCache.TryGetValue(doc, out var e) && e.region == cfg.LoopBackRegion && e.minLoop == cfg.LoopBackMinLoop)
            return e.plan;
        var plan = ClipLoopBack.Plan(doc, _skeleton, cfg.LoopBackRegion, cfg.LoopBackMinLoop);
        _loopBackCache[doc] = (cfg.LoopBackRegion, cfg.LoopBackMinLoop, plan);
        return plan;
    }

    // Merge overlapping authored spans by endpoint. The derivative identifies
    // releases even if phase slows during the handoff.
    private void WeightedContactsAtPhase(AnimationDocument clip, float phase)
    {
        _weightBuf.Clear();
        var spans = clip.Contacts;
        if (spans == null) return;
        foreach (var c in spans)
        {
            if (!c.Covers(phase, out _)) continue;
            float w = c.WeightAt(phase);
            if (w <= 0f) continue;
            // Spans resolve through the endpoint resolver, which THROWS on one this solve
            // cannot honor (unresolvable, or not an exact bone tip) rather than dropping it.
            int b = EndpointResolver.BoneOf(_skeleton, clip, c.Point);
            float dw = c.SlopeAt(phase);
            int at = -1;
            for (int k = 0; k < _weightBuf.Count; k++) if (_weightBuf[k].bone == b) { at = k; break; }
            if (at >= 0) _weightBuf[at] = (b, _weightBuf[at].weight + w, _weightBuf[at].dweight + dw);
            else         _weightBuf.Add((b, w, dw));
        }
    }

    // No terrain plan. Capture new plants from the composed reference and
    // hold each world point until the authored span releases it.
    private void RefreshContacts(AnimationDocument clip, float phase, float dt, FrameInputs frame)
    {
        WeightedContactsAtPhase(clip, phase);

        // Once a span starts releasing, keep fading it in time even at a stall.
        float timeFade = dt / MathF.Max(1e-3f, frame.Solver.ContactReleaseTime);
        // Limit engagement speed to avoid a one-tick yank at fast cadence.
        float timeRamp = dt / MathF.Max(1e-3f, frame.Solver.ContactEngageTime);
        for (int i = Contacts.Count - 1; i >= 0; i--)
        {
            var c = Contacts[i];
            float w = WeightOf(c.Bone);
            w = MathF.Min(w, c.Weight + timeRamp);
            if (DWeightOf(c.Bone) < 0f) w = MathF.Min(w, c.Weight - timeFade);
            // No release floor. Dragging a stance past toe-off stalls the stride.
            if (w <= 1e-3f) { Contacts.RemoveAt(i); continue; }
            c.Weight = w;
            Contacts[i] = c;
        }

        bool needWorld = false;
        foreach (var (bone, w, _) in _weightBuf)
            if (w > 1e-3f && ActiveIndex(bone) < 0) { needWorld = true; break; }
        if (!needWorld) return;
        var pose = _sampleContactPose(clip, phase, easeStretch: true);
        foreach (var (bone, w, _) in _weightBuf)
        {
            if (w <= 1e-3f || ActiveIndex(bone) >= 0) continue;   // held ones updated above
            Vector2 tip = pose.WorldOf(bone).Translation;     // bone's far end = contact tip
            Contacts.Add(new ActiveContact { Bone = bone, Target = SnapToSupport(bone, tip, frame.Surfaces),
                                              Weight = MathF.Min(w, timeRamp) });   // capture SMALL, ramp in
        }
    }

    // The planner-active contact list: a stance with support ⇒ one contact at the plan's
    // fixed point, weight = the planner's engage ramp (the same config constants as the
    // self-plant ramps). Everything else ⇒ no contact: toe-off lets go promptly, per the
    // release-slew decision in RefreshContacts — the swing is the SwingTargetConstraint's
    // job, never a plant. A contact left by a previous clip on a bone the planner does not
    // plan is dropped the same way.
    private void MirrorPlans()
    {
        for (int i = Contacts.Count - 1; i >= 0; i--)
            if (PlanIndex(Contacts[i].Bone) < 0) Contacts.RemoveAt(i);
        for (int i = 0; i < Planner.FeetCount; i++)
        {
            ref readonly var p = ref Planner.Plans[i];
            int at = ActiveIndex(p.Bone);
            bool want = p.State == FootPlanState.Stance && p.HasSupport && p.Weight > 1e-3f;
            if (!want)
            {
                if (at >= 0) Contacts.RemoveAt(at);
                continue;
            }
            var mirrored = new ActiveContact { Bone = p.Bone, Target = p.Target, Weight = p.Weight };
            if (at >= 0) Contacts[at] = mirrored;
            else Contacts.Add(mirrored);
        }
    }

    private int PlanIndex(int bone)
    {
        for (int i = 0; i < Planner.FeetCount; i++) if (Planner.Plans[i].Bone == bone) return i;
        return -1;
    }

    public bool HasTransferablePlantedStance(AnimationDocument incoming, float phase, in CharacterAnimSample s)
    {
        var gait = StrideTrackFor(incoming);
        if (gait == null) return false;
        for (int i = 0; i < Contacts.Count; i++)
        {
            var c = Contacts[i];
            if (c.Weight < 0.25f) continue;
            var ft = gait.ForBone(c.Bone);
            if (ft != null && ft.StanceAt(phase, out float su) >= 0 && su < 0.88f
                && (c.Target - s.Position).Length() <= ft.MaxReachRig * _scale)
                return true;
        }
        return false;
    }

    // A CLIP SWITCH's contact handoff (ANIMATION_OWNERSHIP_CONTRACT.md §4; timing-stage T4).
    // A stance contact TRANSFERS to `incoming` iff the same bone has a span there, the entry
    // phase falls inside that bone's stance in the incoming clip (never into an incoming
    // swing just because the name matches), and the target is within the incoming gait's
    // reach of the body. When the planner will run the incoming clip it adopts the
    // transferred support point so it does not re-select and pop. Everything else releases
    // promptly — the emitted-offset ease and the Δθ smoothness prior carry the visual
    // continuity, as at any toe-off. `incoming` null = no cadence clip.
    public void TransferContacts(AnimationDocument incoming, float phase, in CharacterAnimSample s, AnimSolverConfig cfg)
    {
        var gait = StrideTrackFor(incoming);
        var planTrack = s.Chunks != null && cfg.PlannerEnabled ? gait : null;
        Span<(int Bone, Vector2 Target, float Weight)> adopted = stackalloc (int, Vector2, float)[StepPlanner.MaxFeet];
        int nAdopted = 0;
        for (int i = Contacts.Count - 1; i >= 0; i--)
        {
            var c = Contacts[i];
            var ft = gait?.ForBone(c.Bone);
            bool keep = ft != null && ft.StanceAt(phase, out _) >= 0
                        && (c.Target - s.Position).Length() <= ft.MaxReachRig * _scale;
            if (!keep) { Contacts.RemoveAt(i); continue; }
            if (planTrack != null && nAdopted < adopted.Length) adopted[nAdopted++] = (c.Bone, c.Target, c.Weight);
        }
        Planner.Rebind(planTrack, adopted.Slice(0, nAdopted), s.Chunks);
        // A transferred foot whose point found no tread under it is dropped by the plan
        // mirror when Rebind leaves it unplanned.
    }

    // A plant exempts this tread from the penetration rows. Capture its actual
    // height and keep the horizontal anchor fixed, including on sloped faces.
    private const float SupportLateralSlop = 2f;   // a toe this far past a tread's end still stands on it
    private static Vector2 SnapToSupport(int bone, Vector2 tip, List<SolverSurface> surfaces)
    {
        float best = ContactSupportBand, drop = 0f;
        foreach (var s in surfaces)
        {
            if (((s.BoneMask >> bone) & 1) == 0) continue;
            if (s.Normal.Y > -0.7f) continue;                     // upward-facing only (y-down)
            float lat = s.Tangent.X * (tip.X - s.Point.X) + s.Tangent.Y * (tip.Y - s.Point.Y);
            if (MathF.Abs(lat) > s.HalfLength + SupportLateralSlop) continue;   // off the face's span
            float gap = s.Normal.X * (tip.X - s.Point.X) + s.Normal.Y * (tip.Y - s.Point.Y);
            float d = MathF.Abs(gap);
            if (d >= best) continue;                              // outside the band, or a nearer face won
            best = d;
            drop = -gap / s.Normal.Y;                             // vertical move onto the plane
        }
        return best < ContactSupportBand ? new Vector2(tip.X, tip.Y + drop) : tip;
    }

    private int ActiveIndex(int bone)
    {
        for (int i = 0; i < Contacts.Count; i++) if (Contacts[i].Bone == bone) return i;
        return -1;
    }

    private float WeightOf(int bone)
    {
        foreach (var e in _weightBuf) if (e.bone == bone) return e.weight;
        return 0f;
    }

    // dw/dφ companion of WeightOf — the sign tells RefreshContacts whether a contact is on
    // the FADING side of a feather crossover (release has begun).
    private float DWeightOf(int bone)
    {
        foreach (var e in _weightBuf) if (e.bone == bone) return e.dweight;
        return 0f;
    }
}
