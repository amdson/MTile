using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// MVP enemy host. An Entity subtype so PhysicsWorld / CombatSystem / hurtboxes /
// snapshot work unchanged. Drives two concurrent FSMs (movement + action) using
// the same selection rules as PlayerCharacter: precondition+priority scan,
// incumbent gets its ActivePriority as a tiebreak. See
// Plans/ENEMY_CAPABILITY_FRAMEWORK.md.
//
// Concrete enemies subclass and supply their own movement-state and
// action-state lists in the ctor (analogous to how PlayerCharacter builds its
// registries). The lists' index order is the snapshot identity, so don't
// reorder once instances exist in saves/replays.
public abstract class EnemyEntity : Entity, ITelegraphSource
{
    private readonly List<EnemyMovementState> _movement;
    private readonly List<EnemyActionState>   _actions;
    // Swappable brain. Each frame produces an EnemyInput; movement and action
    // states read that bag rather than re-interpreting the world themselves.
    // Stateless (config-only), so a single instance can be shared across all
    // entities sharing a blueprint and snapshot Rehydrate just reattaches the
    // same one.
    private readonly EnemyController _controller;

    private int _currentMovement = 0;     // movement always has a fallback (index 0)
    private int _currentAction   = -1;    // -1 == no action (player's NullAction equivalent)
    private EnemyMovementVars _moveVars;
    private EnemyActionVars   _actionVars;

    private int _facing = 1;
    private int _frame;

    // ── Target memory ───────────────────────────────────────────────────────
    // Off by default and opt-in per blueprint, because it costs a terrain raycast
    // every frame and most enemies have no use for it: a brute that cannot see you
    // walks toward you anyway. Zeus needs it because it is rooted, so "the player
    // stepped behind the shoulder" is a permanent state rather than something it can
    // walk out of — without a memory it simply stops fighting.
    public bool TracksTarget { get; set; }
    private Vector2 _lastSeenPos;
    private float   _lastSeenAge = -1f;      // < 0 ⇒ never looked (seed sentinel)
    private bool    _playerVisible = true;

    // Read-only views of the memory. The FSM reads these through EnemyContext; these
    // exist for anything outside the per-frame context — tests, and a future HUD that
    // wants to draw what the boss thinks it knows.
    public Vector2 LastSeenPos   => _lastSeenPos;
    public float   LastSeenAge   => MathF.Max(_lastSeenAge, 0f);
    public bool    PlayerVisible => _playerVisible;

    // ── Target (Plans/FIGHTER_DESIGN_PLAN.md §5.3) ──────────────────────────
    // The id of the candidate this enemy chose on its last Update (a player's or an
    // entity's World id; None before the first). Fed back to the target source as the
    // sticky id and snapshotted, so a rollback replay keeps the same opponent.
    private EntityId _targetId;
    public  EntityId CurrentTargetId => _targetId;

    // ── Fighter attributes (Plans/FIGHTER_DESIGN_PLAN.md §3.2, §5.2, §6, §7) ─
    // Construction-time constants copied off the blueprint (not snapshotted —
    // rehydrate rebuilds them through the registered blueprint, like TracksTarget).
    public float Strength    { get; set; } = 1f;
    public float Armor       { get; set; }
    public float EnergyRegen { get; set; }
    public float GroundPower { get; set; }
    public float GroundDrag  { get; set; } = EnemyBlueprint.DefaultGroundDrag;
    public float JumpImpulse { get; set; }
    public float Thrust      { get; set; }
    public float FlightDrain { get; set; }

    // Runtime state (snapshotted). Energy is ticked toward EnergyMax at EnergyRegen
    // per second before the brain runs each frame; actions spend it at Enter
    // (SelectAction) and EnemyFlyState drains it per second. No debt: an action
    // whose Spec.EnergyCost exceeds Energy is simply never selected.
    public float EnergyMax   { get; set; }
    public float Energy      { get; set; }

    // The bundled brain's memory. A controller may read and write this through
    // ctx.Self.Scratch (ref-able, since Self is a class) and NOTHING else on the
    // controller instance — see EnemyController. Snapshotted as a flat value.
    public BrainScratch Scratch;

    // ── Perception (Plans/FIGHTER_DESIGN_PLAN.md §16) ───────────────────────
    // Construction-time: how many frames late a fighter's exact reads are, and whether
    // a hidden target is tracked coarsely through terrain (bought TargetMemory) or
    // frozen where it was last seen.
    public int  ReactionFrames  { get; set; }
    public bool RemembersTarget { get; set; }
    // Snapshotted: the ring of recent target views the senses serve from, and what
    // the senses last paid for.
    public TargetHistory Targets;
    public SenseMemory   SenseMem;
    // Seed the brain's random stream (FighterSenses.Random). The arena calls this at
    // spawn with a seed derived from the bout; left unseeded, the stream seeds itself
    // from the entity id on first use. Snapshotted with the sense memory.
    public void SeedBrain(ulong seed) => SenseMem.Rng = BrainRandom.Seed(seed);
    // The sensing boundary a FighterController brain reads through. One per entity.
    public FighterSenses Senses => _senses ??= new FighterSenses(this);
    private FighterSenses _senses;

    // Half-extent of the body polygon — what the senses report as Radius.
    public float BodyRadius => Body.Bounds.Width * 0.5f;

    // The tell: what this enemy is visibly doing, for an opponent's EnemyTarget.
    // Kind of the running pool action (Special for a bespoke one or none), windup
    // progress 0..1 (1 once active, -1 while idle), and the aim it locked at Enter.
    public ActionKind TellKind     => _currentAction >= 0 ? _actions[_currentAction].Spec.Kind : ActionKind.Special;
    public float      TellProgress => _currentAction < 0 ? -1f
        : _actionVars.WindupDuration <= 0f ? 1f
        : MathF.Min(1f, _actionVars.TimeInState / _actionVars.WindupDuration);
    public Vector2    TellAim      => _actionVars.LockedAim;
    // The running pool action's knobs (default when idle). Read-only, for views of it.
    public ActionSpec CurrentActionSpec => _currentAction >= 0 ? _actions[_currentAction].Spec : default;

    // Armor is "mass that only counts for shoves" — it widens the knockback
    // divisor without touching the physics mass.
    protected override float KnockbackMass => Mass + Armor;

    // Read by EnemyMovementState.CheckPreConditions to detect "an attack is mid-flight"
    // — the only cross-FSM channel, mirroring MovementModifiers from player code.
    public bool IsActionCommitted => _currentAction >= 0 && _actionVars.Committed;
    // Overlay label (a compiled fighter's name); null = unlabelled. Render-only.
    public virtual string DisplayName => null;
    // Non-null marks a major boss: BossBarHud gives it a named bar across the top of the
    // screen. Render-only.
    public virtual string BossTitle => null;
    // A second, shield-style pool drawn above the boss bar (0..1), or < 0 for none.
    public virtual float BossShieldFraction => -1f;

    // No hurtbox while the running action makes the body untouchable (a dash's first
    // frames). Hurtboxes are published before entities update, so this reads the action
    // as last frame left it — a pure function of snapshotted vars.
    public bool IsIntangible => _currentAction >= 0 && _actions[_currentAction].IsIntangible(in _actionVars);
    // A raised guard, and which way it faces (the facing locked when it went up).
    public bool IsGuarding   => _currentAction >= 0 && _actions[_currentAction].IsGuarding(in _actionVars);
    public int  GuardFacing  => _actionVars.LockedFacing;
    // Walk-speed scale the movement states apply: slowed behind a raised guard.
    public float MoveScale   => IsGuarding ? FighterCosts.Current.GuardMoveScale : 1f;
    public override void PublishHurtboxes(HurtboxWorld world)
    {
        if (IsIntangible) return;
        base.PublishHurtboxes(world);
    }

    // True while the currently-selected movement state is a stagger interrupt.
    // Action FSM checks this so a recovering brute can't immediately swing or
    // lunge through its own hitstun.
    public bool IsStaggered => _currentMovement >= 0 && _movement[_currentMovement] is EnemyStaggerState;

    public int Facing => _facing;
    // The running movement state and its clock, for a subtype's render-side figure
    // (HopshotEnemy picking a crouch/air pose). Read-only.
    protected EnemyMovementState CurrentMovement     => _movement[_currentMovement];
    protected float              CurrentMovementTime => _moveVars.TimeInState;
    // Updates this enemy has lived through (snapshotted). For a subtype that runs a
    // clock of its own outside the FSMs (the Stormcaller's gust beat).
    protected int FrameCount => _frame;

    // Diagnostic only — the class name of the action currently running, or "" when
    // idle. Mirrors PlayerCharacter.CurrentActionName; headless tests use it to
    // assert which attack in a kit actually fired without reaching into the FSM.
    public string CurrentActionName =>
        _currentAction >= 0 ? _actions[_currentAction].GetType().Name : "";
    // The running action's index in this enemy's action list, or -1 when idle. A
    // brain that schedules its own repertoire (WarlordController) reads this to
    // see which of its requests the FSM actually took.
    public int CurrentActionIndex => _currentAction;
    // Seconds into the running action (0 when idle). Paired with the index it lets a
    // brain see a same-action restart — the FSM drops a finished action and re-enters
    // it inside one SelectAction, so the index alone never shows a gap.
    public float CurrentActionTime => _currentAction >= 0 ? _actionVars.TimeInState : 0f;
    // The running action's vars, read-only, for render-side views (a subtype's
    // SyncSprite choosing a pose by phase). Default when idle.
    public ref readonly EnemyActionVars CurrentActionVars => ref _actionVars;

    // Quadratic air resistance every enemy gets (PhysicsBody.QuadraticDrag). Stronger
    // than the player's: enemies are lighter and low-friction, so knockback is what
    // carries them off-screen. Terminal fall ≈ √(600 / k) ≈ 550 px/s.
    public const float DefaultQuadraticDrag = 0.002f;

    protected EnemyEntity(PhysicsBody body, float health,
                          List<EnemyMovementState> movement,
                          List<EnemyActionState>   actions,
                          EnemyController          controller = null)
        : base(body, health)
    {
        Body.QuadraticDrag = DefaultQuadraticDrag;
        if (movement == null || movement.Count == 0)
            throw new ArgumentException("EnemyEntity requires at least one movement state (the fallback).", nameof(movement));
        _movement   = movement;
        _actions    = actions ?? new List<EnemyActionState>();
        _controller = controller ?? EnemyController.Default;
        Faction     = Faction.Enemy;
    }

    // Knockback playout. Base.OnHit applies impulse to Body.Velocity, but
    // without this hook the very next frame's movement-FSM Update (Chase /
    // Jump / etc.) overwrites Velocity.X and erases the launch. Force-
    // transitioning into a stagger state — if the concrete enemy registered
    // one — gives the impulse a window to actually play out, mirroring how
    // StalkerEnemy.OnHit kicks itself into AIState.Stagger.
    public override Vector2 OnHit(in Hitbox hit, in Hurtbox myHurtbox)
    {
        if (IsGuarding && TryBlock(in hit, out var chip)) return chip;
        var delivered = base.OnHit(hit, myHurtbox);
        if (!IsDead) TriggerStagger();
        return delivered;
    }

    // A raised guard against one hit (ActionKind.Guard). From the front — the hit's origin
    // (attacker, projectile, blast centre; else its box's centre) on the guarded side, or
    // within half a body radius of the centre: bodies pass through each other, so an
    // attacker standing ON you (a dash that ends on top) is in front, not behind — and
    // not a shove, and the meter can pay GuardCostPerHit + GuardCostPerDamage · damage: no
    // damage, no stagger, GuardChip of the knockback. Otherwise the guard breaks (lowers)
    // and the hit lands normally. Called from CombatSystem.Apply, outside Update; it only
    // touches snapshotted state (Energy, the action vars, the body's velocity).
    private bool TryBlock(in Hitbox hit, out Vector2 delivered)
    {
        delivered = Vector2.Zero;
        float fromX = hit.Occluded ? hit.Origin.X : hit.Region.CenterX;
        bool front = (fromX - Body.Position.X) * GuardFacing >= -0.5f * BodyRadius;
        var k = FighterCosts.Current;
        float cost = k.GuardCostPerHit + k.GuardCostPerDamage * hit.BodyDamage;
        if (!front || hit.GuardBreak || Energy < cost)
        {
            EnemyGuardAction.Lower(ref _actionVars);
            return false;
        }
        Energy -= cost;
        var res = HitResolver.Resolve(in hit, KnockbackMass, Body.Velocity);
        Body.Velocity += res.TargetDeltaV * k.GuardChip;
        delivered = res.Impulse * k.GuardChip;
        return true;
    }

    // Force-transition the movement FSM into a stagger state (if registered).
    // Manual transition — we bypass the precondition scan because the hit IS
    // the trigger and stagger's CheckPreConditions deliberately returns false.
    // No-op for enemies that don't register a stagger state.
    //
    // OnHit fires from CombatSystem.Apply, after all entity Updates and outside
    // the per-frame context we built in Update — so we synthesize a minimal
    // EnemyContext carrying just Self + Facing. Movement-state Enter/Exit
    // implementations should read at most those two; current MVP states only
    // touch Self.Body and Facing, so this constraint is trivially satisfied.
    private void TriggerStagger()
    {
        var ctx = new EnemyContext { Self = this, Facing = _facing };
        for (int i = 0; i < _movement.Count; i++)
        {
            if (_movement[i] is not EnemyStaggerState) continue;
            if (_currentMovement != i)
            {
                _movement[_currentMovement].Exit(ctx, ref _moveVars);
                _currentMovement = i;
                _moveVars        = default;
                _movement[_currentMovement].Enter(ctx, ref _moveVars);
            }
            else
            {
                // Already staggering — restart the timer so successive hits
                // keep the interrupt fresh instead of letting it expire mid-combo.
                _moveVars.TimeInState = 0f;
            }
            return;
        }
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (IsDead) return;
        _frame++;

        // Resolve the target once per frame, before memory and the brain. With no
        // source (a headless spawner) or nothing on another team, fall back to the
        // player handed in — which is what every enemy fought before teams existed.
        var targets = spawner?.Targets;
        if (targets == null || !targets.TryFindTarget(this, _targetId, out var target, out var targetPlayer))
        {
            target       = EnemyTarget.Of(player);
            targetPlayer = player;
        }
        var prevTarget = _targetId;
        _targetId      = target.Id;

        // Pre-input context — Facing/Input intentionally unset; the controller
        // doesn't read them (it produces them).
        UpdateTargetMemory(dt, target.Position, prevTarget, spawner);
        // What this frame's view of the target looks like to the senses: the real
        // thing while in sight; otherwise the last-seen point frozen (no velocity, no
        // tell), or — with TargetMemory bought — the live position coarsened. Pushed
        // every frame so reaction latency has a continuous ring to read back through.
        Targets.Push(_playerVisible ? target
                   : RemembersTarget ? target.Coarse(FighterCosts.Current.CoarseQuantPx)
                   : target.Frozen(_lastSeenPos));
        // Meter regen runs before the brain so what it reads is what it can spend
        // this frame. Clamped — no overfill from a regen tick landing on a full bar.
        if (EnergyRegen > 0f && Energy < EnergyMax)
            Energy = MathF.Min(EnergyMax, Energy + EnergyRegen * dt);

        var ctx = new EnemyContext {
            Dt            = dt,
            Frame         = _frame,
            Self          = this,
            Target        = target,
            Player        = targetPlayer,
            Hitboxes      = hitboxes,
            Spawner       = spawner,
            PlayerVisible = _playerVisible,
            LastSeenPos   = _lastSeenPos,
            LastSeenAge   = MathF.Max(_lastSeenAge, 0f),
        };

        // Ask the brain what we want to do this frame.
        var input = _controller.Decide(in ctx);

        // Derive facing from the controller's aim — only while NOT mid-action
        // (actions lock facing at Enter, mirroring how the player's slash
        // captures direction at Enter).
        if (_currentAction < 0)
        {
            float dx = input.AimWorld.X - Body.Position.X;
            if (MathF.Abs(dx) > 1f) _facing = dx >= 0 ? 1 : -1;
        }

        // Finalize the per-frame ctx with brain output + derived facing.
        // Movement and action states read these and should not re-derive them
        // by inspecting Player/Self positions themselves.
        ctx.Input  = input;
        ctx.Facing = _facing;

        // Order mirrors PlayerCharacter.Update:
        //   1. Action FSM selection — Enter/Exit transitions so Committed flag is
        //      visible to the movement selection scan this same frame.
        //   2. Movement FSM selection.
        //   3. Movement.Update — writes the baseline velocity for the frame.
        //   4. Action.Update — runs AFTER movement so an action that wants to
        //      override velocity (e.g. a lunge dash) wins, in the same spirit as
        //      the player's ApplyActionForces hook.
        SelectAction(in ctx);
        SelectMovement(in ctx);
        _movement[_currentMovement].Update(ctx, ref _moveVars);
        if (_currentAction >= 0)
            _actions[_currentAction].Update(ctx, ref _actionVars);
    }

    // One terrain raycast per frame, and the only piece of an enemy's own history it
    // is allowed to keep. Seeded on the first frame from wherever the target actually
    // is, at full age — so a statue that has never had a clear look starts out firing
    // vaguely rather than either perfectly or at the world origin. A switch to a
    // different target re-seeds the same way: a sighting of the old one says nothing
    // about where the new one is.
    //
    // Enemies without TracksTarget report the target as permanently visible and their
    // memory as exact, which is what every controller written before this saw.
    private void UpdateTargetMemory(float dt, Vector2 targetPos, EntityId prevTarget, IEntitySpawner spawner)
    {
        if (!TracksTarget)
        {
            _playerVisible = true;
            _lastSeenPos   = targetPos;
            _lastSeenAge   = 0f;
            return;
        }

        if (_lastSeenAge < 0f || (!prevTarget.IsNone && prevTarget != _targetId))
        {
            _lastSeenPos = targetPos;
            _lastSeenAge = SeedAgeSeconds;
        }

        _playerVisible = EnemyAim.HasLineOfSight(
            Body.Position, targetPos, spawner?.Chunks, SightSkipPx);

        if (_playerVisible)
        {
            _lastSeenPos = targetPos;
            _lastSeenAge = 0f;
        }
        else
        {
            _lastSeenAge += dt;
        }
    }

    // Skipped near the caster so the cell an enemy is standing in (or embedded in)
    // never occludes its own view. Matches the muzzle offsets the beam actions use.
    private const float SightSkipPx = 16f;

    // How stale a never-yet-seen sighting counts as. Anything past a controller's own
    // fade window works; this just has to be "old".
    private const float SeedAgeSeconds = 10f;

    // Action FSM selection: -1 is the resting state (no action active). The
    // current entry is dropped when CheckConditions returns false; a new entry
    // is picked via the highest-passive-priority candidate whose precondition
    // passes, gated by the incumbent's active priority. Does NOT call Update —
    // the caller runs that after movement so velocity overrides land correctly.
    //
    // Stagger short-circuits: while the movement FSM holds a stagger interrupt
    // we cancel any in-flight action and skip the precondition scan so a hit
    // brute can't continue swinging through its own hitstun.
    private void SelectAction(in EnemyContext ctx)
    {
        if (IsStaggered)
        {
            if (_currentAction >= 0)
            {
                _actions[_currentAction].Exit(ctx, ref _actionVars);
                _currentAction = -1;
                _actionVars    = default;
            }
            return;
        }

        if (_currentAction >= 0 &&
            !_actions[_currentAction].CheckConditions(ctx, ref _actionVars))
        {
            _actions[_currentAction].Exit(ctx, ref _actionVars);
            _currentAction = -1;
            _actionVars    = default;
        }

        // Brain veto. Only blocks *new* selections — the drop check above still
        // runs, so an in-flight action finishes its recovery and exits cleanly.
        if (!ctx.Input.WantAttack) return;

        // Explicit choice narrows the scan to one candidate; every other rule
        // (precondition, energy, priority vs the incumbent) still applies to it.
        // An out-of-range request is treated as "nothing", not as "anything".
        int lo = 0, hi = _actions.Count;
        if (ctx.Input.RequestedAction is int req)
        {
            if (req < 0 || req >= _actions.Count) return;
            lo = req; hi = req + 1;
        }

        int bestIdx = -1;
        int bestPri = int.MinValue;
        for (int i = lo; i < hi; i++)
        {
            if (i == _currentAction) continue;
            if (_actions[i].RequestOnly && ctx.Input.RequestedAction is null) continue;
            // Energy gate: an unaffordable action never triggers (§6). Stock actions
            // cost 0, so an enemy without a meter is unaffected.
            if (_actions[i].Spec.EnergyCost > Energy) continue;
            if (!_actions[i].CheckPreConditions(in ctx)) continue;
            if (_actions[i].PassivePriority > bestPri)
            {
                bestPri = _actions[i].PassivePriority;
                bestIdx = i;
            }
        }

        int incumbentActive = _currentAction >= 0 ? _actions[_currentAction].ActivePriority : int.MinValue;
        if (bestIdx >= 0 && bestPri > incumbentActive)
        {
            if (_currentAction >= 0) _actions[_currentAction].Exit(ctx, ref _actionVars);
            _currentAction = bestIdx;
            _actionVars    = default;
            _actions[_currentAction].Enter(ctx, ref _actionVars);
            // Spend at Enter. The gate above guarantees this never goes negative.
            Energy -= _actions[_currentAction].Spec.EnergyCost;
        }
    }

    // Movement FSM selection: always has SOMETHING selected (index 0 is the
    // fallback — typically EnemyIdleState). When the current state's
    // CheckConditions drops, fall through to index 0 immediately. No Update.
    private void SelectMovement(in EnemyContext ctx)
    {
        if (!_movement[_currentMovement].CheckConditions(ctx, ref _moveVars))
        {
            _movement[_currentMovement].Exit(ctx, ref _moveVars);
            _currentMovement = 0;
            _moveVars        = default;
            _movement[_currentMovement].Enter(ctx, ref _moveVars);
        }

        int bestIdx = -1;
        int bestPri = int.MinValue;
        for (int i = 0; i < _movement.Count; i++)
        {
            if (i == _currentMovement) continue;
            if (!_movement[i].CheckPreConditions(in ctx)) continue;
            if (_movement[i].PassivePriority > bestPri)
            {
                bestPri = _movement[i].PassivePriority;
                bestIdx = i;
            }
        }

        if (bestIdx >= 0 && bestPri > _movement[_currentMovement].ActivePriority)
        {
            _movement[_currentMovement].Exit(ctx, ref _moveVars);
            _currentMovement = bestIdx;
            _moveVars        = default;
            _movement[_currentMovement].Enter(ctx, ref _moveVars);
        }
    }

    // Overlay telegraphs — the FSM-side analogue of player.CurrentAction.Telegraph
    // in Game1. Movement first, action on top (telegraphs are read most easily when
    // they sit above the body+ground state).
    // Virtual so a subtype can add an entity-level overlay on top of the FSMs'
    // (WardenEnemy's armor ring).
    public virtual void Telegraph(TelegraphList t)
    {
        _movement[_currentMovement].Telegraph(t, Body, in _moveVars);
        if (_currentAction >= 0)
            _actions[_currentAction].Telegraph(t, Body, in _actionVars);
    }

    // ── Snapshot/restore ────────────────────────────────────────────────────
    // Per the MVP plan we reuse a few shared EntityData fields (AIState,
    // StateTime, Facing, HitId) and the EnemyEntity action-FSM ones (ActionIdx,
    // ActionTime, LockedFacing). Per-action durations are recomputed from the live
    // flyweight on restore by replaying Enter into a scratch vars; this keeps
    // the snapshot footprint flat without coupling the component to
    // action-specific knobs.
    protected override void WriteState(ref EntityData s)
    {
        base.WriteState(ref s);
        s.AIState      = _currentMovement;
        s.StateTime    = _moveVars.TimeInState;
        s.SavedGravityScale = _moveVars.SavedGravityScale;
        s.Facing       = _facing;
        s.HitId        = _actionVars.HitId;
        s.ActionIdx    = _currentAction;
        s.ActionTime   = _actionVars.TimeInState;
        s.LockedFacing = _actionVars.LockedFacing;
        s.ActionCommitted = _actionVars.Committed;
        // EntityData.Aim is a Vector2 slot the Stalker/Turret subtypes use for
        // their own aim; no EnemyEntity path wrote it before, so it's free real
        // estate for the action FSM's locked 2D aim. Keeps the snapshot flat.
        s.Aim          = _actionVars.LockedAim;
        s.LastSeenPos  = _lastSeenPos;
        s.LastSeenAge  = _lastSeenAge;
        s.TargetId     = _targetId;
        s.Scratch      = Scratch;
        s.Energy       = Energy;
        s.EnergyMax    = EnergyMax;
        s.Targets      = Targets;
        s.Senses       = SenseMem;
        s.EnemyFrame   = _frame;
    }

    protected override void ReadState(in EntityData s)
    {
        base.ReadState(in s);
        _currentMovement       = s.AIState;
        _moveVars              = default;
        _moveVars.TimeInState  = s.StateTime;
        _moveVars.SavedGravityScale = s.SavedGravityScale;
        _facing                = s.Facing;
        _currentAction         = s.ActionIdx;
        _actionVars            = default;
        _actionVars.HitId        = s.HitId;
        _actionVars.TimeInState  = s.ActionTime;
        _actionVars.LockedFacing = s.LockedFacing;
        _actionVars.LockedAim    = s.Aim;
        _actionVars.Committed    = _currentAction >= 0 && s.ActionCommitted;
        _lastSeenPos             = s.LastSeenPos;
        _lastSeenAge             = s.LastSeenAge;
        _targetId                = s.TargetId;
        Scratch                  = s.Scratch;
        Energy                   = s.Energy;
        EnergyMax                = s.EnergyMax;
        Targets                  = s.Targets;
        SenseMem                 = s.Senses;
        _frame                   = s.EnemyFrame;

        // Re-derive durations from the flyweight so Draw / phase math reads the
        // same Windup/Active/Recovery values the live action would have stamped
        // at Enter. Concrete actions implement PopulateDurations to write into
        // the vars; default = no-op for actions that don't care.
        if (_currentAction >= 0)
            _actions[_currentAction].PopulateDurations(ref _actionVars);
    }
}
