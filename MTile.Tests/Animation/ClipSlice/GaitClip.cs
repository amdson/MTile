using Microsoft.Xna.Framework;

namespace MTile.Tests.ClipSlice;

internal enum Response { Reference, StanceFirst, Blend, Recover, Terrain, TerrainRecover, Guarded }

// A single activation, including loop-backs. The clock and plan stay private
// while solving. Only the final observed leg can feed the next tick.
internal sealed class GaitClip
{
    private readonly AnimationDocument _motion;
    private readonly ClipStrideTrack _track;
    private readonly LoopBackPlan _loop;
    private readonly Sampler _sampler;
    private readonly int _hip;
    private readonly Response _mode;
    private Vector2 _pos;
    private float _speed, _entry, _pending, _cooldown;
    private int _facing, _streak;
    private bool _cut;
    private readonly Vector2[] _lastWish = new Vector2[StepPlanner.MaxFeet];
    private readonly bool[] _valid = new bool[StepPlanner.MaxFeet];
    private int _foot = -1;
    public readonly StepPlanner Planner = new();
    public float EntryPhase => _entry;
    public float Phase { get; private set; }
    public TimingResult Timing { get; private set; }
    public bool FeedbackEnabled = true;
    public int Readings, Applied, Resets;

    public GaitClip(Skeleton rig, AnimationDocument motion, Response mode)
    {
        _motion = motion;
        _mode = mode;
        _hip = rig.IndexOf("hip");
        _sampler = new Sampler(rig);
        if (!ClipStrideTrack.TryCompile(motion, rig, out _track, out var error) || _track.Feet.Length == 0)
            throw new ArgumentException(error ?? "Missing gait track");
        var cfg = AnimSolverConfig.Current;
        _loop = ClipLoopBack.Plan(motion, rig, cfg.LoopBackRegion, cfg.LoopBackMinLoop);
    }

    public void Advance(in CharacterAnimSample s, AnimSolverConfig cfg)
    {
        bool first = _facing == 0;
        _cut = first || s.Facing != _facing || s.Dt > .04f;
        if (!first && cfg.LoopBackEnabled && _loop.Jumps &&
            (Phase >= _loop.Exit || Phase + Timing.DeltaPhase >= 1f))
        {
            float next = Math.Clamp(_loop.Entry + (Phase - _loop.Exit), 0f, 1f - 1e-4f);
            if (ClipTransitionGraph.ContactsCompatible(_track, Phase, _track, next, 1f / 31f))
            {
                Phase = next;
                _cut = true;
            }
        }

        float speed = MathF.Abs(s.Velocity.X);
        float observed = 0;
        bool stance = !_cut && cfg.PhaseServoEnabled && GaitTiming.Observe(_track, Planner.Plans,
            Planner.FeetCount, s.Position, s.Facing, Game1.SkeletonScale, Phase, out observed, out _);
        bool use = FeedbackEnabled && !_cut && cfg.PhaseServoEnabled && _pending != 0 && Timing.State == TimingState.Traveling
            && (!stance || _mode != Response.StanceFirst)
            && SupportQuery.Revalidate(s.Chunks, Planner.Plans[_foot].Support);
        if (use)
        {
            float error = stance ? .5f * (GaitTiming.WrapHalf(observed - Phase) + _pending) : _pending;
            observed = SolveProblem.Wrap01(Phase + error);
            Applied++;
        }
        var step = GaitTiming.Advance(new TimingInputs {
            Clip = _motion, Gait = _track, Phase = Phase, PrevRate = Timing.Rate, Dt = s.Dt,
            Pos = s.Position, PrevPos = first ? s.Position : _pos, Facing = s.Facing, Scale = Game1.SkeletonScale,
            Speed = speed, PrevSpeed = first ? speed : _speed, Grounded = s.Grounded, MaxStep = cfg.MaxPhaseStep,
            State = Timing.State, SettleRemaining = Timing.SettleRemaining, SettleTimeLeft = Timing.SettleTimeLeft,
            SettleSpeed = cfg.SettleSpeed, SettleExitSpeed = cfg.SettleExitSpeed, SettleTime = cfg.SettleTime,
            IdleSpeed = GroundLocomotionDriver.WalkSpeedThreshold,
            HasObserved = stance || use, ObservedPhase = observed,
            ServoGain = cfg.PhaseServoGain, ServoMaxRate = cfg.PhaseServoMaxRate,
            RateSlew = cfg.PhaseRateSlew, ReentryError = cfg.PhaseReentryError
        });
        _entry = Phase;
        Phase = SolveProblem.Wrap01(Phase + step.DeltaPhase);
        _cooldown = Math.Max(0, _cooldown - s.Dt);
        if (use && !step.Reentered && step.State == TimingState.Traveling &&
            _mode is Response.Recover or Response.TerrainRecover or Response.Guarded)
            TryRecover(s);
        _pending = 0;
        _cut |= step.Reentered;
        Timing = step;
        _pos = s.Position; _speed = speed; _facing = s.Facing;
    }

    // One forward candidate, within this same swing. Use a local linear
    // prediction of squared phase error in cycles. No enumeration of solver trials.
    private void TryRecover(in CharacterAnimSample s)
    {
        if (_streak < 3 || _pending <= 0 || _cooldown > 0) return;
        const float penalty = .04f * .04f;
        float jump = Math.Min(.05f, _pending);
        float remaining = _pending - jump;
        if (remaining * remaining + penalty >= _pending * _pending) return;
        float next = SolveProblem.Wrap01(Phase + jump);
        for (int i = 0; i < Planner.FeetCount; i++)
        {
            var ft = _track.Feet[i];
            var plan = Planner.Plans[i];
            if (!plan.HasSupport || !SupportQuery.Revalidate(s.Chunks, plan.Support)) return;
            if (plan.State == FootPlanState.Stance)
            {
                if (ft.StanceAt(next, out _) != ft.StanceAt(_entry, out _) ||
                    Vector2.Distance(plan.Target, s.Position) > ft.MaxReachRig * Game1.SkeletonScale) return;
            }
            else
            {
                if (ft.SwingAt(next, out float u) != ft.SwingAt(_entry, out _)) return;
                // Preserving swing identity alone can leave too little time to land.
                if (_mode == Response.Guarded && u >= .75f) return;
            }
        }
        _entry = Phase = next;
        _cut = true;
        _cooldown = .25f;
        Resets++;
    }

    public void Evaluate(in CharacterAnimSample s, SolveProblem p, SkeletonPose entry)
    {
        p.Clip = _motion;
        p.Phi = p.FrozenT = Phase;
        _sampler.Sample(_motion, Phase, p.BasePose);
        _sampler.Sample(_motion, _entry, entry);
        Planner.Update(new PlannerInputs {
            BodyPos = s.Position, BodyVel = s.Velocity, Facing = s.Facing, Scale = p.Scale,
            Phase = Phase, Dt = s.Dt, Track = _track, Chunks = s.Chunks, PredictAt = s.PredictAt,
            NominalRate = Timing.CycleDistance < 1f ? Timing.Rate :
                MathF.Max(0, Timing.Travel) / Timing.CycleDistance / s.Dt,
            LoopBack = p.Cfg.LoopBackEnabled ? _loop : null, Config = p.Cfg
        });
        // Keep the order of surviving plants stable across double support.
        p.Swings.Clear();
        for (int i = 0; i < Planner.FeetCount; i++)
        {
            var f = Planner.Plans[i];
            int at = -1;
            for (int j = 0; j < p.Contacts.Count; j++)
                if (p.Contacts[j].Bone == f.Bone) at = j;
            if (f.HasSupport && f.State == FootPlanState.Stance && f.Weight > 1e-3f)
            {
                var plant = new ActiveContact { Bone = f.Bone, Target = f.Target, Weight = f.Weight };
                if (at >= 0) p.Contacts[at] = plant;
                else p.Contacts.Add(plant);
            }
            else if (at >= 0) p.Contacts.RemoveAt(at);
            if (f.HasSupport && f.State == FootPlanState.Swing && p.Cfg.SwingTargetsEnabled)
                p.Swings.Add((f.Bone, f.Target));
        }
    }

    public static float Project(Vector2 tangent, Vector2 miss)
        => Math.Clamp(Vector2.Dot(tangent, miss) / (tangent.LengthSquared() + 1f), -.08f, .08f);

    public void Observe(SolveProblem p, SkeletonPose pose, float hipInfluence)
    {
        if (_mode == Response.Reference) return;
        // Compare hip-relative requests to hip-relative output. The backward
        // secant uses two actual targets of the same committed swing.
        var hip = p.BasePose.ComputeWorld(p.Root)[_hip].Translation;
        var actualHip = pose.WorldOf(_hip).Translation;
        int previous = _foot;
        _foot = -1;
        for (int i = 0; i < Planner.FeetCount; i++)
        {
            var f = Planner.Plans[i];
            bool eligible = !_cut && hipInfluence >= .98f && f.State == FootPlanState.Swing && f.HasSupport
                && p.Cfg.SwingTargetsEnabled && f.Replan == StepReplan.None && f.SwingU < .85f
                && Timing.DeltaPhase > .001f && Timing.State == TimingState.Traveling;
            var wish = (f.Target - hip) / p.Scale;
            if (FeedbackEnabled && eligible && _valid[i])
            {
                var v = (wish - _lastWish[i]) / Timing.DeltaPhase;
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
