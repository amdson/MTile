using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Modular tactical bot core loop:
//   * Strict 6f delayed opponent perception via ApexSense (WaitForHistory = true)
//   * Cadenced ISensor updates into a typed BotBlackboard
//   * 2-Ply Intent Matrix scoring over IEvalTerm[] and 4 OpponentReply archetypes
//   * ResourceChannel arbitration (Reflex preemption, Act/ActAndMove, soft Move)
//   * Reusable 60 Hz IExecutor / NavMoveExecutor stepping
//   * Fairness & safety IInputGuard pipeline (SeedBar -> Spikes -> Void -> 14-button RateCap)
//   * Per-tag diagnostics (Proposed/Chosen/Completed/Aborted/Dealt/Taken) & ablation knobs
public class TacticalBrain : IRemoteInputSource, IAttackPacedBot
{
    public BotView       View    => _view;
    public BotBlackboard Board   { get; }
    public ApexSense     Sense   { get; }
    public VoidGuard     Void    { get; }
    public SpikeGuard    Spikes  { get; }
    public SeedBarGuard      SeedGuard { get; }
    public InputScheduler    Scheduler { get; }
    public HumanRateCapGuard RateCap   { get; }
    public BotContext    Context { get; }
    public NavMoveExecutor Nav   { get; } = new();

    public IReadOnlyList<ISensor>     Sensors   => _sensors;
    public IReadOnlyList<IEvalTerm>   EvalTerms => _evalTerms;
    public IReadOnlyList<IProposer>   Proposers => _proposers;
    public IReadOnlyList<IInputGuard> Guards    => _guards;

    // Optional sensor-decoupled delegates. Clean uniform / heuristic defaults are used if null.
    public Func<BotContext, (float Rush, float Guard, float Jump, float Backoff)> ReplyWeightProvider;
    public Func<BotContext, float> AdvantageProvider;

    // Tuning & cadence knobs.
    public float RiskAversion    = 0.35f; // Blends (1 - RiskAversion)*EV + RiskAversion*WorstCase
    public float ActionThreshold = 0.05f;
    public int   DecisionCadence = 1;

    // Ablation: disables any ISensor, IEvalTerm, IProposer, proposal Tag, or IInputGuard by name.
    public readonly HashSet<string> Disabled = new(StringComparer.OrdinalIgnoreCase);

    // Built-in per-tag diagnostics.
    public readonly Dictionary<string, ProposalStats> Stats = new(StringComparer.OrdinalIgnoreCase);
    public float  TotalDealt    { get; private set; }
    public float  TotalTaken    { get; private set; }
    public string ActiveTag     => _activeTag;
    public IExecutor ActiveExecutor => _active;
    public ResourceChannel ActiveChannel => _activeChannel;

    public float AttackCooldownScale
    {
        get => _pacing.Scale;
        set => _pacing.Scale = value;
    }

    private readonly Random             _rng;
    private readonly int                _selfIndex;
    private readonly BotView            _view    = new();
    private readonly AttackPacing       _pacing  = new();
    private readonly List<ISensor>      _sensors   = new();
    private readonly List<int>          _sensorLastRun = new();
    private readonly List<IEvalTerm>    _evalTerms = new();
    private readonly List<IProposer>    _proposers = new();
    private readonly List<IInputGuard>  _guards    = new();
    private readonly List<TacticProposal> _proposals = new(32);
    private readonly Dictionary<string, int> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string>       _cdKeys    = new(32);

    private IExecutor       _active;
    private string          _activeTag;
    private ResourceChannel _activeChannel;
    private int             _activeCooldown;
    private bool            _activeIsAttack;
    private float           _activePreempt;

    private IExecutor _moveExec;
    private string    _moveExecTag;
    private Vector2?  _cachedMoveTarget;
    private bool      _cachedMoveJump = true;

    private PlayerInput _prev;
    private float   _lastDamage;
    private Vector2 _lastSelfPos;
    private bool    _hasSelfPos;
    private float   _tHp = -1f, _myHp = -1f;
    private int    _sinceAttack = int.MaxValue / 2;
    private int    _sinceManeuver;
    private int    _readyFrames;
    private bool   _firstReadyDone;
    private string _lastCreditTag = "-";

    public TacticalBrain(int seed = 1, int selfIndex = 0, bool addDefaultGuards = true)
    {
        _rng       = new Random(seed);
        _selfIndex = selfIndex;
        _view.Rng  = _rng;

        Board      = new BotBlackboard();
        Sense      = new ApexSense { WaitForHistory = true };
        Void       = new VoidGuard { MaxJumpGapTiles = 7 };
        Spikes     = new SpikeGuard();
        Sense.Void = Void;
        Scheduler  = new InputScheduler();
        Context    = new BotContext(_view, Board, Sense, Void, Scheduler);

        SeedGuard  = new SeedBarGuard(IsActivePlanterOwningSeedBar);
        RateCap    = new HumanRateCapGuard(Scheduler);

        if (addDefaultGuards)
        {
            _guards.Add(SeedGuard);
            _guards.Add(new SpikeInputGuard(Spikes));
            _guards.Add(new VoidInputGuard(Void));
            _guards.Add(RateCap);
        }
    }

    // ── Registration ─────────────────────────────────────────────────────────

    public void AddSensor(ISensor sensor)
    {
        if (sensor == null) throw new ArgumentNullException(nameof(sensor));
        _sensors.Add(sensor);
        _sensorLastRun.Add(int.MinValue / 2);
    }

    public void AddEvalTerm(IEvalTerm term)
    {
        if (term == null) throw new ArgumentNullException(nameof(term));
        _evalTerms.Add(term);
    }

    public void AddProposer(IProposer proposer)
    {
        if (proposer == null) throw new ArgumentNullException(nameof(proposer));
        _proposers.Add(proposer);
    }

    public void AddGuard(IInputGuard guard)
    {
        if (guard == null) throw new ArgumentNullException(nameof(guard));
        // Keep HumanRateCapGuard strictly last so fairness caps cover all guard-emitted presses.
        if (guard is not HumanRateCapGuard && _guards.Count > 0 && _guards[_guards.Count - 1] is HumanRateCapGuard)
            _guards.Insert(_guards.Count - 1, guard);
        else
            _guards.Add(guard);
    }

    // Enables or disables any sensor, eval term, proposer, proposal tag, or guard by name.
    public virtual void Set(string knob, bool on)
    {
        if (string.IsNullOrWhiteSpace(knob)) return;
        if (on) Disabled.Remove(knob);
        else    Disabled.Add(knob);

        switch (knob.ToLowerInvariant())
        {
            case "void":
            case "voidguard":
            case "voidinputguard":
                Void.Enabled = on;
                break;
            case "spikes":
            case "spikeguard":
            case "spikeinputguard":
                Spikes.Enabled = on;
                break;
            case "edge":
                Sense.EdgeThrow = on;
                Sense.EdgePin   = on;
                Sense.EdgeGuard = on;
                break;
            case "plants":
                Sense.Planting = on;
                break;
        }
    }

    // ── Main 60 Hz Tick ──────────────────────────────────────────────────────

    public PlayerInput Poll(Simulation sim, int frame)
    {
        if (sim.Player == null || sim.SecondaryPlayers.Count < 1) return default;

        // 1. Populate BotView & record strict 6f delayed opponent history.
        var v = PopulateView(sim, frame);
        Sense.Record(v);
        if (!Sense.Ready) return default;
        UpdateEdge(v);

        var input = new PlayerInput { MouseWorldPosition = Sense.Predicted(v, 2f) };

        // 2. Respawn reset (catches both damage reset and zero-damage void KOs) & hit-abort.
        float damage = v.Self.Combat.DamageTaken;
        bool respawned = damage < _lastDamage
            || (_hasSelfPos && Vector2.Distance(v.Me, _lastSelfPos) > 160f && v.Self.Health >= v.Self.MaxHealth - 0.01f);
        _lastSelfPos = v.Me;
        _hasSelfPos  = true;

        if (respawned)
        {
            HandleRespawn(ref input, v);
        }
        else if (damage > _lastDamage && _active != null && _activeChannel != ResourceChannel.Reflex)
        {
            // Never drop a latched grab victim due to GrabbedSlash chip damage (no hitstun!).
            bool holdingVictim = v.Self.CurrentActionName == nameof(GrabAction)
                              && !v.Self.CurrentActionVars.GrabVictim.IsNone;
            if (!holdingVictim)
            {
                _active.Abort(Context, ref input);
                FinishActive(aborted: true, applyCooldown: true);
            }
        }
        _lastDamage = damage;

        // 3. Credit HP deltas to active/recent proposal tag.
        CreditDamage(v);

        // 4. Tick per-tag cooldowns and shared attack pacing.
        TickCooldowns();
        _pacing.Tick();

        // 5. Run enabled sensors in dependency order, syncing LocalGrid outer rims and Advantage
        //    immediately so downstream sensors (SpaceField, OpponentHabits, EngagementModel) see fresh state!
        RunSensors(frame);
        SyncSenseFromGrid();
        Context.Advantage = Math.Clamp(
            AdvantageProvider != null ? AdvantageProvider(Context) : DefaultAdvantage(Context),
            -1f, 1f);

        // 6. Collect candidate proposals from enabled proposers.
        int cadence = Math.Max(1, DecisionCadence);
        bool cadenceDue = !_firstReadyDone || (_readyFrames % cadence == 0);
        _readyFrames++;
        _firstReadyDone = true;

        CollectProposals();

        // 7. Score every proposal via the 2-Ply Intent Matrix & select best per channel.
        ScoreAndSelect(
            out bool hasReflex, out TacticProposal bestReflex, out float bestReflexScore,
            out bool hasAction, out TacticProposal bestAction, out float bestActionScore,
            out bool hasMove,   out TacticProposal bestMove);

        // 8. Arbitrate: Reflex preemption -> Act/ActAndMove -> Soft Move.
        if (hasReflex && bestReflexScore > 0f && CanPreemptWith(in bestReflex))
        {
            if (_active != null)
            {
                _active.Abort(Context, ref input);
                FinishActive(aborted: true, applyCooldown: true);
            }
            StartActive(in bestReflex);
        }

        if (_active == null && hasAction && bestActionScore > ActionThreshold && cadenceDue)
        {
            StartActive(in bestAction);
        }

        bool activeOwnsMove = _active != null
            && (_activeChannel == ResourceChannel.ActAndMove || _activeChannel == ResourceChannel.Reflex);

        if (!activeOwnsMove)
        {
            StepSoftMove(hasMove, in bestMove, cadenceDue, ref input);
        }
        else
        {
            Nav.Suspend();
            if (_moveExec != null)
            {
                _moveExec.Abort(Context, ref input);
                _moveExec    = null;
                _moveExecTag = null;
            }
        }

        // 9. Step active executor.
        if (_active != null)
        {
            bool running = _active.Step(Context, ref input);
            if (!running)
            {
                bool ok = _active.CompletedSuccessfully;
                FinishActive(aborted: !ok, applyCooldown: true);
            }
        }

        // 10. Run enabled input guards in order (SeedBar -> Spikes -> Void -> HumanRateCap).
        //     While executing a verified FissureCross jump/air-dash (and not helpless), let it
        //     complete its planned arc cleanly without VoidGuard steering backwards mid-air.
        bool inPlannedCrossing = _active != null && _activeTag == "FissureCross" && !v.Self.Combat.Helpless;
        for (int i = 0; i < _guards.Count; i++)
        {
            var g = _guards[i];
            if (Disabled.Contains(g.Name)) continue;
            if (inPlannedCrossing && g is VoidInputGuard) continue;
            g.Apply(Context, ref input);
        }

        // 11. Track previous input & attack timing.
        bool attackEdge = (input.LeftClick && !_prev.LeftClick) || (input.RightClick && !_prev.RightClick);
        if (attackEdge)
        {
            _sinceAttack = 0;
            Context.LastAttackFrame = frame;
        }
        else
        {
            _sinceAttack++;
        }
        _sinceManeuver++;
        _prev = input;
        return input;
    }

    // ── Internals ────────────────────────────────────────────────────────────

    private BotView PopulateView(Simulation sim, int frame)
    {
        var v = _view;
        v.Sim                 = sim;
        v.Self                = BotDuel.Self(sim, _selfIndex);
        v.Target              = BotDuel.Opponent(sim, _selfIndex);
        v.Frame               = frame;
        v.Me                  = v.Self.Body.Position;
        v.MyVel               = v.Self.Body.Velocity;
        v.Previous            = _prev;
        v.FramesSinceAttack   = _sinceAttack;
        v.FramesSinceManeuver = _sinceManeuver;
        return v;
    }

    private void UpdateEdge(BotView v)
    {
        var s = Sense;
        s.RimLeft = s.RimRight = s.MyBack = s.TargetBack = float.PositiveInfinity;
        s.TargetOffStage = false;
        s.OnVoidStage    = false;
        if (!Void.Enabled || !VoidGuard.Active(v)) return;

        s.OnVoidStage    = true;
        float feet       = v.Self.Body.Bounds.Bottom;
        float foot       = feet - v.Me.Y;
        s.RimLeft        = Void.RimDistance(v, v.Me.X, feet, -1);
        s.RimRight       = Void.RimDistance(v, v.Me.X, feet,  1);
        s.MyBack         = v.Toward > 0 ? s.RimLeft : s.RimRight;
        s.TargetOffStage = !VoidGuard.OverFloor(v, v.TargetPos.X, v.TargetPos.Y);
        s.TargetBack     = s.TargetOffStage ? 0f : Void.RimDistance(v, v.TargetPos.X, v.TargetPos.Y + foot, v.Toward);
    }

    private void HandleRespawn(ref PlayerInput input, BotView v)
    {
        _lastDamage = 0f;
        _tHp        = v.TargetHealth;
        _myHp       = v.Self.Health;

        if (_active != null)
        {
            _active.Abort(Context, ref input);
            FinishActive(aborted: true, applyCooldown: false);
        }
        if (_moveExec != null)
        {
            _moveExec.Abort(Context, ref input);
            _moveExec    = null;
            _moveExecTag = null;
        }

        _cachedMoveTarget = null;
        _cooldowns.Clear();
        _firstReadyDone = false;
        Sense.HomeSet   = false;
        Nav.Reset();

        for (int i = 0; i < _sensors.Count; i++)   { _sensors[i].Reset(); _sensorLastRun[i] = int.MinValue / 2; }
        for (int i = 0; i < _proposers.Count; i++) _proposers[i].Reset();
        for (int i = 0; i < _guards.Count; i++)    _guards[i].Reset();
    }

    private void CreditDamage(BotView v)
    {
        float th = v.TargetHealth;
        float mh = v.Self.Health;
        bool dealtNow = _tHp >= 0f && th < _tHp;
        bool takenNow = _myHp >= 0f && mh < _myHp;

        Context.FramesSinceDamageDealt = dealtNow ? 0 : Context.FramesSinceDamageDealt + 1;
        Context.FramesSinceDamageTaken = takenNow ? 0 : Context.FramesSinceDamageTaken + 1;

        string who = (_active != null || _sinceManeuver <= 90) && !string.IsNullOrEmpty(_lastCreditTag)
            ? _lastCreditTag : "-";

        if (dealtNow)
        {
            float d = _tHp - th;
            TotalDealt += d;
            GetStats(who).Dealt += d;
        }
        if (takenNow)
        {
            float d = _myHp - mh;
            TotalTaken += d;
            GetStats(who).Taken += d;
        }

        _tHp  = th;
        _myHp = mh;
    }

    private void TickCooldowns()
    {
        if (_cooldowns.Count == 0) return;
        _cdKeys.Clear();
        foreach (var kv in _cooldowns) _cdKeys.Add(kv.Key);
        for (int i = 0; i < _cdKeys.Count; i++)
        {
            string key = _cdKeys[i];
            int next = _cooldowns[key] - 1;
            if (next <= 0) _cooldowns.Remove(key);
            else           _cooldowns[key] = next;
        }
    }

    private void SyncSenseFromGrid()
    {
        var grid = Board.Get<LocalGridData>();
        if (grid != null && grid.OnVoidStage && grid.LastUpdateFrame >= 0)
        {
            Sense.RimLeft        = grid.SelfOuterRimLeft;
            Sense.RimRight       = grid.SelfOuterRimRight;
            Sense.MyBack         = grid.SelfOuterBackRim;
            Sense.TargetOffStage = grid.OppOffStage;
            Sense.TargetBack     = grid.OppOuterBackRim;
        }
    }

    private void RunSensors(int frame)
    {
        for (int i = 0; i < _sensors.Count; i++)
        {
            var s = _sensors[i];
            if (Disabled.Contains(s.Name)) continue;
            int cadence = Math.Max(1, s.CadenceFrames);
            bool due = !_firstReadyDone || frame - _sensorLastRun[i] >= cadence;
            if (due)
            {
                s.Update(Context);
                _sensorLastRun[i] = frame;
            }
            else if (s is LocalGridSensor lgs)
            {
                // Keep actor-relative rim & off-stage telemetry 60 Hz even on cached grid frames.
                lgs.RefreshActorTelemetry(Context);
            }

            if (s is LocalGridSensor)
                SyncSenseFromGrid();
            else if (s is SpaceFieldSensor)
            {
                Context.Advantage = Math.Clamp(
                    AdvantageProvider != null ? AdvantageProvider(Context) : DefaultAdvantage(Context),
                    -1f, 1f);
            }
        }
    }

    private void CollectProposals()
    {
        _proposals.Clear();
        for (int i = 0; i < _proposers.Count; i++)
        {
            var prop = _proposers[i];
            if (Disabled.Contains(prop.Name)) continue;
            int before = _proposals.Count;
            prop.Propose(Context, _proposals);
            for (int j = before; j < _proposals.Count; j++)
            {
                var p = _proposals[j];
                if (string.IsNullOrEmpty(p.ProposerName)) p.ProposerName = prop.Name;
                if (string.IsNullOrEmpty(p.Tag))          p.Tag = p.ProposerName;
                _proposals[j] = p;
            }
        }
    }

    private void ScoreAndSelect(
        out bool hasReflex, out TacticProposal bestReflex, out float bestReflexScore,
        out bool hasAction, out TacticProposal bestAction, out float bestActionScore,
        out bool hasMove,   out TacticProposal bestMove)
    {
        hasReflex = hasAction = hasMove = false;
        bestReflex = bestAction = bestMove = default;
        bestReflexScore = float.NegativeInfinity;
        bestActionScore = float.NegativeInfinity;
        float bestMoveScore = float.NegativeInfinity;

        // Reply weights for the 2-Ply Intent Matrix (normalized).
        (float Rush, float Guard, float Jump, float Backoff) rw = ReplyWeightProvider != null
            ? ReplyWeightProvider(Context)
            : (0.25f, 0.25f, 0.25f, 0.25f);
        float wRush    = MathF.Max(0f, rw.Rush);
        float wGuard   = MathF.Max(0f, rw.Guard);
        float wJump    = MathF.Max(0f, rw.Jump);
        float wBackoff = MathF.Max(0f, rw.Backoff);
        float wSum     = wRush + wGuard + wJump + wBackoff;
        if (wSum > 1e-5f) { wRush /= wSum; wGuard /= wSum; wJump /= wSum; wBackoff /= wSum; }
        else              { wRush = wGuard = wJump = wBackoff = 0.25f; }

        float risk = Math.Clamp(RiskAversion, 0f, 1f);

        for (int i = 0; i < _proposals.Count; i++)
        {
            var p = _proposals[i];
            if (Disabled.Contains(p.ProposerName) || Disabled.Contains(p.Tag)) continue;
            if (_cooldowns.TryGetValue(p.Tag, out int cd) && cd > 0) continue;

            bool isAttack = p.IsAttack || (p.Executor != null && p.Executor.IsAttack);
            if (_pacing.Blocks(isAttack)) continue;
            if (p.Channel != ResourceChannel.Move && p.Executor == null) continue;

            GetStats(p.Tag).Proposed++;

            float score = ScoreProposal(in p, wRush, wGuard, wJump, wBackoff, risk);

            switch (p.Channel)
            {
                case ResourceChannel.Reflex:
                    if (score > 0f && (!hasReflex
                        || p.PreemptThreshold > bestReflex.PreemptThreshold
                        || (p.PreemptThreshold == bestReflex.PreemptThreshold && score > bestReflexScore)))
                    {
                        hasReflex       = true;
                        bestReflex      = p;
                        bestReflexScore = score;
                    }
                    break;

                case ResourceChannel.Act:
                case ResourceChannel.ActAndMove:
                    if (score > bestActionScore)
                    {
                        hasAction       = true;
                        bestAction      = p;
                        bestActionScore = score;
                    }
                    break;

                case ResourceChannel.Move:
                    if (score > bestMoveScore)
                    {
                        hasMove       = true;
                        bestMove      = p;
                        bestMoveScore = score;
                    }
                    break;
            }
        }
    }

    private float ScoreProposal(in TacticProposal p, float wRush, float wGuard, float wJump, float wBackoff, float risk)
    {
        if (!p.HasReplyMatrix)
            return EvalState(in p.OutcomeRush);

        float vRush    = EvalState(in p.OutcomeRush);
        float vGuard   = EvalState(in p.OutcomeGuard);
        float vJump    = EvalState(in p.OutcomeJump);
        float vBackoff = EvalState(in p.OutcomeBackoff);

        float ev    = wRush * vRush + wGuard * vGuard + wJump * vJump + wBackoff * vBackoff;
        float worst = MathF.Min(MathF.Min(vRush, vGuard), MathF.Min(vJump, vBackoff));
        return (1f - risk) * ev + risk * worst;
    }

    private float EvalState(in TacticalState s)
    {
        if (_evalTerms.Count == 0)
            return s.UrgencyBonus + s.ExpectedDealt - s.ExpectedTaken;

        float sum = 0f;
        for (int i = 0; i < _evalTerms.Count; i++)
        {
            var term = _evalTerms[i];
            if (Disabled.Contains(term.Name)) continue;
            sum += term.Weight * term.Evaluate(in s, Context);
        }
        return sum;
    }

    private bool CanPreemptWith(in TacticProposal reflex)
    {
        if (_active == null) return true;
        var v = _view;
        // Never interrupt a latched Grab mid-carry/throw unless escaping an existential hazard!
        bool latchedGrab = v.Self.CurrentActionName == "GrabAction"
                        && !v.Self.CurrentActionVars.GrabVictim.IsNone;
        if (latchedGrab && reflex.PreemptThreshold < 4.5f)
            return false;

        if (_activeChannel != ResourceChannel.Reflex)
        {
            // Mid-tier parry (2.2) does not interrupt already-committed point-blank melee/grab finishers,
            // matching ApexBot's discipline so we don't cancel our own CrouchSlash/Grab into guard-grab bait.
            if (reflex.PreemptThreshold <= 2.3f
                && (_activeTag == "CrouchSlash" || _activeTag == "Grab" || _activeTag == "StandingSlash"))
                return false;
            return true;
        }
        // Strictly higher-priority reflex can preempt even an active reflex (e.g., urgent projectile parry
        // preempting a lower-tier melee read parry).
        return reflex.PreemptThreshold > _activePreempt;
    }

    private void StartActive(in TacticProposal p)
    {
        _active         = p.Executor;
        _activeTag      = p.Tag;
        _activeChannel  = p.Channel;
        _activeCooldown = Math.Max(0, p.CooldownFrames);
        _activeIsAttack = p.IsAttack || p.Executor.IsAttack;
        _activePreempt  = p.PreemptThreshold;

        _sinceManeuver        = 0;
        _view.FramesSinceManeuver = 0;
        _lastCreditTag        = p.Tag;
        GetStats(p.Tag).Chosen++;

        _active.Begin(Context);
    }

    private void FinishActive(bool aborted, bool applyCooldown)
    {
        if (_active == null) return;

        var st = GetStats(_activeTag);
        if (aborted) st.Aborted++;
        else         st.Completed++;

        if (applyCooldown)
        {
            int cd = _pacing.CooldownOnFinish(_activeCooldown, _activeIsAttack);
            if (cd > 0) _cooldowns[_activeTag] = cd;
        }

        _active        = null;
        _activeTag     = null;
        _activeChannel = ResourceChannel.Move;
        _activePreempt = 0f;
    }

    private void StepSoftMove(bool hasMove, in TacticProposal bestMove, bool cadenceDue, ref PlayerInput input)
    {
        if (hasMove && (cadenceDue || (!_cachedMoveTarget.HasValue && _moveExec == null)))
        {
            if (bestMove.Executor != null)
            {
                _cachedMoveTarget = null;
                if (!ReferenceEquals(_moveExec, bestMove.Executor))
                {
                    _moveExec?.Abort(Context, ref input);
                    _moveExec    = bestMove.Executor;
                    _moveExecTag = bestMove.Tag;
                    GetStats(bestMove.Tag).Chosen++;
                    _moveExec.Begin(Context);
                }
            }
            else if (bestMove.MoveTarget.HasValue)
            {
                if (_moveExec != null)
                {
                    _moveExec.Abort(Context, ref input);
                    _moveExec    = null;
                    _moveExecTag = null;
                }
                _cachedMoveTarget = bestMove.MoveTarget.Value;
                _cachedMoveJump   = bestMove.AllowJump;
            }
        }

        if (_moveExec != null)
        {
            if (!_moveExec.Step(Context, ref input))
            {
                var st = GetStats(_moveExecTag);
                if (_moveExec.CompletedSuccessfully) st.Completed++;
                else                                 st.Aborted++;
                _moveExec    = null;
                _moveExecTag = null;
            }
        }
        else if (_cachedMoveTarget.HasValue)
        {
            Nav.Step(Context, _cachedMoveTarget.Value, _cachedMoveJump, MoveStyle.Walk, ref input);
        }
    }

    private bool IsActivePlanterOwningSeedBar(BotContext ctx)
        => _active is ManeuverExecutor me
        && me.Maneuver is ApexGarden garden
        && garden.SteppedFrame == ctx.View.Frame;

    private ProposalStats GetStats(string tag)
    {
        string key = string.IsNullOrEmpty(tag) ? "-" : tag;
        if (!Stats.TryGetValue(key, out var st))
        {
            st = new ProposalStats();
            Stats[key] = st;
        }
        return st;
    }

    private static float DefaultAdvantage(BotContext ctx)
    {
        var v = ctx.View;
        float maxHp    = MathF.Max(1f, v.Self.MaxHealth);
        float hpTerm   = Math.Clamp((v.MyHealth - v.TargetHealth) / maxHp, -1f, 1f) * 0.55f;

        var m          = v.Self.Abilities.Meters;
        float meterNorm = Math.Clamp((m.BuildMove + m.EruptMove) / 20f, 0f, 1f);
        float meterTerm = (meterNorm - 0.5f) * 0.25f;

        float rimTerm = 0f;
        if (ctx.Sense.OnVoidStage)
        {
            float myRisk  = ctx.Sense.MyBack < 4f * Chunk.TileSize ? 1f
                          : ctx.Sense.MyBack < 8f * Chunk.TileSize ? 0.4f : 0f;
            float oppRisk = ctx.Sense.TargetOffStage ? 1f
                          : ctx.Sense.TargetBack < 6f * Chunk.TileSize ? 0.7f : 0f;
            rimTerm = (oppRisk - myRisk) * 0.35f;
        }

        return Math.Clamp(hpTerm + meterTerm + rimTerm, -1f, 1f);
    }
}
