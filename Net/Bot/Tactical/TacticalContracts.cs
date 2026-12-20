using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile.Net.Tactical;

// Typed per-bot blackboard shared between ISensors, IProposers, IEvalTerms, and Executors.
// Strictly bot-side (never snapshotted, no static mutable state).
public sealed class BotBlackboard
{
    private readonly Dictionary<Type, object> _slots = new();

    public void Set<T>(T value) where T : class => _slots[typeof(T)] = value;

    public T Get<T>() where T : class
        => _slots.TryGetValue(typeof(T), out var obj) ? (T)obj : null;

    public T GetOrCreate<T>(Func<T> factory) where T : class
    {
        if (_slots.TryGetValue(typeof(T), out var obj)) return (T)obj;
        var created = factory();
        _slots[typeof(T)] = created;
        return created;
    }

    public bool TryGet<T>(out T value) where T : class
    {
        if (_slots.TryGetValue(typeof(T), out var obj)) { value = (T)obj; return true; }
        value = null;
        return false;
    }

    public void Clear() => _slots.Clear();
}

// Unified read-only context passed to sensors, proposers, evaluators, tracks, and guards.
public sealed class BotContext
{
    public BotView        View      { get; }
    public BotBlackboard  Board     { get; }
    public ApexSense      Sense     { get; }   // Enforces strict 6f delayed opponent ring + aged projectiles
    public VoidGuard      Void      { get; }   // Null only if explicitly disabled; inert on non-void stages
    public InputScheduler Scheduler { get; }   // Single source of truth for 14-button human rate-cap legality

    // High-level continuous advantage score in [-1, +1] computed each frame by TacticalBrain
    // from HP, meter, cooldowns, mobility ratio, and rim safety.
    public float Advantage;

    // Diagnostics / pacing state.
    public int FramesSinceDamageDealt;
    public int FramesSinceDamageTaken;
    public int LastAttackFrame = -100;

    public BotContext(BotView view, BotBlackboard board, ApexSense sense, VoidGuard voidGuard, InputScheduler scheduler = null)
    {
        View      = view;
        Board     = board;
        Sense     = sense;
        Void      = voidGuard;
        Scheduler = scheduler ?? new InputScheduler();
    }

    public T Get<T>() where T : class => Board.Get<T>();
}

// ── 1. Sensors ───────────────────────────────────────────────────────────────

public interface ISensor
{
    string Name { get; }
    // Run every N frames (1 = every frame). Always runs on the first ready frame.
    int CadenceFrames { get; }
    void Update(BotContext ctx);
    void Reset() { }
}

// ── 2. Opponent Replies & State Valuation ────────────────────────────────────

// Canonical opponent reply archetypes for the 2-ply Intent Matrix.
public enum OpponentReply : byte
{
    RushAttack = 0,
    GuardParry = 1,
    JumpCross  = 2,
    BackoffZone = 3,
    Count      = 4,
}

// Compact predicted state summary evaluated by IEvalTerm[].
// Represents either the baseline current state or the projected state after a (Proposal, OpponentReply) pair.
public struct TacticalState
{
    // Expected direct HP delta over the proposal horizon (+ good for self).
    public float ExpectedDealt;
    public float ExpectedTaken;

    // Projected world positions.
    public Vector2 SelfPos;
    public Vector2 OppPos;

    // Positional / spatial deltas relative to current board.
    public float SelfSpaceValue;      // Bellman V_me at projected self position
    public float OppSpaceValue;       // Bellman V_opp at projected opp position
    public float SelfMobility;        // Safe reachable stand-node count (normalized 0..1)
    public float OppMobility;         // Opponent safe reachable stand-node count (normalized 0..1)
    public float OppMobilityCut;      // Fraction of opponent escape value severed by placed blocks (0..1)
    public float CenterControl;       // [-1..+1], +1 = we hold center & opponent is pushed out
    public float SelfRimDanger;       // [0..1], 1 = imminent ring-out / back to rim with opponent holding center
    public float OppRimDanger;        // [0..1], 1 = opponent pinned near rim or off-stage
    public float WallSlamPotential;   // [0..1], ballistic probe confirms wall-slam / ring-out launch
    public float MeterSpent;          // Normalized build/erupt meter cost (0..1)
    public float HeightAdvantage;     // [-1..+1], +1 = favorable elevation with sightline
    public float Advantage;           // Current bot advantage [-1..+1] (negative => favor escape/safety)
    public float ExposurePenalty;     // Whiff-lag / freeze exposure [0..1]
    public bool  BreaksGuard;         // Proposal beats held guard (heavy/grab/aerial)
    public bool  IsDefensive;         // Reflex / dodge / parry / hazard-clear
    public bool  IsSetup;             // Non-damaging setup (block constrain, backstop, fort)
    public float UrgencyBonus;        // Explicit bonus for hard reactive interrupts (parry, escape grab, dodge)
}

public interface IEvalTerm
{
    string Name { get; }
    float Weight { get; set; }
    float Evaluate(in TacticalState s, BotContext ctx);
}

// ── 3. Executors, Synchronized Dual-Tracks & Two-Step Plans ──────────────────

public enum ResourceChannel : byte
{
    Move = 0,          // Positioning/locomotion only (soft — yielded to actions with Move claims or reflexes)
    Act  = 1,          // Attack/build/utility without owning movement
    ActAndMove = 2,    // Attack/build/coordinated move that owns both Move and Act
    Reflex = 3,        // Urgent defense (preempts Act/Move/Plans)
}

public interface IExecutor
{
    string Name { get; }
    bool IsAttack { get; }
    bool CompletedSuccessfully { get; }
    void Begin(BotContext ctx);
    // Returns false when finished.
    bool Step(BotContext ctx, ref PlayerInput input);
    void Abort(BotContext ctx, ref PlayerInput input) { }
}

// Synchronized dual-track execution: MoveTrack positions body/facing into an attack envelope
// while ActTrack overlaps gesture charge (e.g. 14f StabGesture hold during jump ascent)
// and releases at the envelope — or bails out cleanly before committing whiff-lag.
public interface IMoveTrack
{
    string Name { get; }
    // Estimated frames until this MoveTrack reaches the target envelope (0 = already there, <0 = unreachable/failed).
    int FramesToEnvelope(BotContext ctx);
    bool InEnvelope(BotContext ctx);
    void Begin(BotContext ctx);
    // Drives Left/Right/Space/Up/Down. Returns false when track ends (e.g. landed / finished).
    bool Step(BotContext ctx, ref PlayerInput input);
    void Abort(BotContext ctx, ref PlayerInput input) { }
}

public interface IActTrack
{
    string Name { get; }
    bool IsAttack { get; }
    // Frames of input hold needed BEFORE the envelope (e.g. 14f for StabGesture / AirWhipKick / AirHammer).
    int ChargeLeadFrames { get; }
    bool CompletedSuccessfully { get; }
    bool CanStillConnect(BotContext ctx);
    void Begin(BotContext ctx);
    // Called once charging starts (when FramesToEnvelope <= ChargeLeadFrames).
    // `releaseNow` is true once MoveTrack reports InEnvelope (or forced release before landing).
    // Returns false when the gesture has released / completed.
    bool Step(BotContext ctx, bool releaseNow, ref PlayerInput input);
    void Abort(BotContext ctx, ref PlayerInput input) { }
}

// Runs IMoveTrack and IActTrack in parallel with charge overlap and mid-air bailout.
public sealed class CoordinatedExecutor : IExecutor
{
    public string Name { get; }
    public bool IsAttack => _act.IsAttack;
    public bool CompletedSuccessfully => _actStarted && _act.CompletedSuccessfully;

    private readonly IMoveTrack _move;
    private readonly IActTrack  _act;
    private readonly int        _maxFrames;
    private int  _frames;
    private bool _actStarted;
    private bool _actDone;
    private bool _moveDone;

    public CoordinatedExecutor(string name, IMoveTrack move, IActTrack act, int maxFrames = 65)
    {
        Name       = name;
        _move      = move;
        _act       = act;
        _maxFrames = maxFrames;
    }

    public void Begin(BotContext ctx)
    {
        _frames     = 0;
        _actStarted = false;
        _actDone    = false;
        _moveDone   = false;
        _move.Begin(ctx);
    }

    public bool Step(BotContext ctx, ref PlayerInput input)
    {
        _frames++;
        if (_frames > _maxFrames)
        {
            Abort(ctx, ref input);
            return false;
        }

        if (!_moveDone)
            _moveDone = !_move.Step(ctx, ref input);

        int eta = _move.FramesToEnvelope(ctx);
        bool inEnv = _move.InEnvelope(ctx);

        if (!_actStarted && !_actDone)
        {
            // Bail out cleanly if envelope became unreachable before we even committed.
            if (eta < 0 || (_moveDone && !inEnv))
                return false;

            if (inEnv || eta <= _act.ChargeLeadFrames)
            {
                if (!_act.CanStillConnect(ctx))
                    return false;
                _actStarted = true;
                _act.Begin(ctx);
            }
        }

        if (_actStarted && !_actDone)
        {
            // Mid-air cancel: if target fled before release, drop the act track without swinging.
            if (!inEnv && !_act.CanStillConnect(ctx) && _frames > 4)
            {
                _act.Abort(ctx, ref input);
                _actDone = true;
                return false;
            }

            bool release = inEnv || _moveDone;
            _actDone = !_act.Step(ctx, release, ref input);
            if (_actDone) return false;
        }

        return !(_moveDone && (_actDone || !_actStarted));
    }

    public void Abort(BotContext ctx, ref PlayerInput input)
    {
        if (!_moveDone) _move.Abort(ctx, ref input);
        if (_actStarted && !_actDone) _act.Abort(ctx, ref input);
    }
}

// Explicit 2-step plan: runs Setup executor (e.g. place backstop wall / step block),
// checks premise predicate, then immediately transitions to Payoff executor (e.g. Stab / Grab / CrossUp).
public sealed class TwoStepExecutor : IExecutor
{
    public string Name { get; }
    public bool IsAttack => _inPayoff ? _payoff.IsAttack : _setup.IsAttack;
    public bool CompletedSuccessfully => _inPayoff && _payoff.CompletedSuccessfully;

    private readonly IExecutor _setup;
    private readonly IExecutor _payoff;
    private readonly Func<BotContext, bool> _premiseHolds;
    private readonly int _maxFrames;
    private bool _inPayoff;
    private int  _frames;

    public TwoStepExecutor(string name, IExecutor setup, IExecutor payoff,
                           Func<BotContext, bool> premiseHolds = null, int maxFrames = 110)
    {
        Name          = name;
        _setup        = setup;
        _payoff       = payoff;
        _premiseHolds = premiseHolds;
        _maxFrames    = maxFrames;
    }

    public void Begin(BotContext ctx)
    {
        _inPayoff = false;
        _frames   = 0;
        _setup.Begin(ctx);
    }

    public bool Step(BotContext ctx, ref PlayerInput input)
    {
        _frames++;
        if (_frames > _maxFrames)
        {
            Abort(ctx, ref input);
            return false;
        }

        if (!_inPayoff)
        {
            bool running = _setup.Step(ctx, ref input);
            if (running)
            {
                if (_premiseHolds != null && !_premiseHolds(ctx))
                {
                    _setup.Abort(ctx, ref input);
                    return false;
                }
                return true;
            }
            // Setup finished — require setup completion AND premise before committing Payoff.
            if (!_setup.CompletedSuccessfully || (_premiseHolds != null && !_premiseHolds(ctx)))
                return false;

            _inPayoff = true;
            _payoff.Begin(ctx);
        }

        return _payoff.Step(ctx, ref input);
    }

    public void Abort(BotContext ctx, ref PlayerInput input)
    {
        if (_inPayoff) _payoff.Abort(ctx, ref input);
        else           _setup.Abort(ctx, ref input);
    }
}

// ── 4. Proposers & Proposals ─────────────────────────────────────────────────

// One candidate tactical choice emitted by an IProposer.
// Carries per-reply predicted states (or a single baseline state + reply modifier) so the
// Intent Matrix can compute risk-aware EV + WorstCase value across OpponentReply archetypes.
public struct TacticProposal
{
    public string          ProposerName;
    public string          Tag;             // Specific sub-tactic name (for diagnostics/ablation)
    public ResourceChannel Channel;
    public IExecutor       Executor;        // Null allowed only for soft MoveTarget proposals
    public Vector2?        MoveTarget;      // Used when Channel == Move and Executor == null
    public bool            AllowJump;       // Used with MoveTarget
    public int             CooldownFrames;  // Cooldown applied to Tag when finished
    public bool            IsAttack;
    public float           PreemptThreshold;// Reflex / high-urgency preemption priority (0 = normal)

    // Predicted outcome states per OpponentReply (indexed by (int)OpponentReply).
    // If HasReplyMatrix is false, OutcomeRush is used uniformly across all replies.
    public bool          HasReplyMatrix;
    public TacticalState OutcomeRush;
    public TacticalState OutcomeGuard;
    public TacticalState OutcomeJump;
    public TacticalState OutcomeBackoff;

    public TacticalState OutcomeFor(OpponentReply r)
    {
        if (!HasReplyMatrix) return OutcomeRush;
        return r switch
        {
            OpponentReply.RushAttack  => OutcomeRush,
            OpponentReply.GuardParry  => OutcomeGuard,
            OpponentReply.JumpCross   => OutcomeJump,
            OpponentReply.BackoffZone => OutcomeBackoff,
            _                         => OutcomeRush,
        };
    }

    public void SetUniformOutcome(in TacticalState s)
    {
        HasReplyMatrix = false;
        OutcomeRush = OutcomeGuard = OutcomeJump = OutcomeBackoff = s;
    }
}

public interface IProposer
{
    string Name { get; }
    void Propose(BotContext ctx, List<TacticProposal> into);
    void Reset() { }
}

// ── 5. Input Guards ──────────────────────────────────────────────────────────

public interface IInputGuard
{
    string Name { get; }
    void Apply(BotContext ctx, ref PlayerInput input);
    void Reset() { }
}

// ── 6. Diagnostics ───────────────────────────────────────────────────────────

public sealed class ProposalStats
{
    public int   Proposed;
    public int   Chosen;
    public int   Completed;
    public int   Aborted;
    public float Dealt;
    public float Taken;
}
