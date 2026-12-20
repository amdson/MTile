using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Composable, bot-agnostic IRemoteInputSource handicap wrapper.
//
// Sits cleanly between Simulation and ANY underlying IRemoteInputSource (Apex, Pivot,
// Brawler, or any future champion bot) and caps its playing strength through four
// principled, human-feeling mechanisms parameterized by BotDifficultyProfile:
//   1. Reflex / reaction latency (stimulus-armed hesitation gate that delays reaction onset
//      without breaking closed-loop multi-frame gestures) + movement decision coarsening
//   2. Move-spam limiting (IAttackPacedBot scaling + input-level gap & burst breathing room)
//   3. Repetitive / readable human habits + imperfect reactive defense
//   4. Smooth low-pass aim lag, gentle cursor drift, and build-rate softening
//
// Critical safety rule: when voidAware is enabled, an outer VoidGuard runs LAST on LIVE
// simulation state so hesitation or locked habits NEVER walk lower-tier bots off cliffs.
//
// Determinism: owns a single seeded System.Random and per-instance state only — zero
// mutable statics, zero sim edits, safe for replays and KNI/DesktopGL builds.
public sealed class SkillCappedBot : IRemoteInputSource, IAttackPacedBot
{
    private enum ReactionPhase { Armed, Hesitating, Ready }
    private enum ButtonGate    { Idle, Allowed, Suppressed }
    private enum HabitKind     { None, LinearDrift, OverHoldGuard, PostAttackPause }

    public IRemoteInputSource   Inner     { get; }
    public BotDifficultyProfile Profile   { get; }
    public bool                 VoidAware { get; }

    // ── Diagnostics (read-only counters for tests and calibration) ───────────────
    public int FramesPolled        { get; private set; }
    public int ReactionsDelayed    { get; private set; }
    public int AttacksAccepted     { get; private set; }
    public int AttacksSuppressed   { get; private set; }
    public int BurstRestsTriggered { get; private set; }
    public int BuildsSuppressed    { get; private set; }
    public int GuardsAccepted      { get; private set; }
    public int GuardsDropped       { get; private set; }
    public int ShiftChordsSoftened { get; private set; }
    public int HabitsTriggered     { get; private set; }
    public int HabitFramesActive   { get; private set; }
    public int VoidGuardStops      => _outerVoidGuard?.Stops ?? 0;
    public int VoidGuardRecoveries => _outerVoidGuard?.Recoveries ?? 0;

    // Composes external stage attack-cooldown scaling (e.g. Game1 setting
    // Stage.BotAttackCooldownScale) multiplicatively with Profile.AttackCooldownScale so a
    // stage's default 1.0f never erases the ladder tier's pacing.
    private float _externalCooldownScale = 1f;
    public float AttackCooldownScale
    {
        get => _externalCooldownScale;
        set
        {
            _externalCooldownScale = MathF.Max(0.1f, value);
            ApplyInnerAttackPacing();
        }
    }

    private readonly int       _selfIndex;
    private readonly Random    _rng;
    private readonly VoidGuard _outerVoidGuard;
    private readonly BotView   _voidView;

    private PlayerInput _prevRaw;
    private PlayerInput _prevPostReaction;
    private PlayerInput _lastEmitted;
    private float       _lastDamageTaken;

    // 1. Reaction hesitation gate (Armed -> Hesitating -> Ready -> Armed).
    private ReactionPhase _reactionPhase = ReactionPhase.Armed;
    private int           _hesitationRemaining;
    private int           _preHesitationWalkDir;
    private int           _lastNonZeroWalkDir;
    private string        _prevTargetAction   = "NullAction";
    private string        _prevTargetMove     = "StandingState";
    private bool          _prevTargetGrounded = true;
    private int           _prevTargetSide;
    private int           _prevThreatProjCount;
    private bool          _hasTargetHistory;

    // 2. Movement decision coarsening state.
    private int _heldMoveDir;
    private int _moveHoldRemaining;
    private int _prevMoveDir;

    // 3. Habit state.
    private HabitKind _habit;
    private int       _habitDir;
    private int       _habitRemaining;
    private int       _habitCooldown;

    // 4. Stateful button gates (prevent mid-hold clipping or phantom late starts).
    private ButtonGate _shiftGate;
    private ButtonGate _lmbGate;
    private ButtonGate _rmbGate;
    private int        _lastSpaceEdgeFrame = -100;
    private int        _lastAttackFrame    = -1000;
    private int        _burstCount;
    private int        _burstRestRemaining;

    // 5. Smooth aim lag + gently wandering offset state.
    private bool    _hasSmoothMouse;
    private Vector2 _smoothMouseRel;
    private Vector2 _aimDriftCurrent;
    private Vector2 _aimDriftTarget;
    private int     _aimDriftTimer;

    public SkillCappedBot(
        IRemoteInputSource inner,
        BotDifficultyProfile profile,
        int selfIndex = 0,
        int seed = 1234,
        bool voidAware = true)
    {
        Inner      = inner ?? throw new ArgumentNullException(nameof(inner));
        Profile    = profile ?? throw new ArgumentNullException(nameof(profile));
        VoidAware  = voidAware;
        _selfIndex = selfIndex;
        // Decorrelate wrapper RNG stream cleanly from the inner bot's RNG stream.
        _rng       = new Random(unchecked(seed * 486187739 + 17 + (int)profile.Level * 7919));

        ApplyInnerAttackPacing();

        // When uncapped AND the inner bot already owns void awareness (e.g. Paragon, ApexIsland,
        // AstraEdge, Astra, Tactician), skip a redundant second VoidGuard so Master stays
        // bit-for-bit identical to the champion (including committed chasm crossings).
        // For all capped tiers (or non-void-aware custom champions), run an outer VoidGuard
        // on live sim state as the absolute last pass so handicaps never cause cliff suicides.
        bool innerAlreadyVoidSafe = profile.IsUncapped
            && inner is ApexBot { Void: not null } or ParagonBot or AstraEdgeBot or AstraBot or TacticianBot;
        if (voidAware && !innerAlreadyVoidSafe)
        {
            _outerVoidGuard = new VoidGuard();
            _voidView       = new BotView { Rng = _rng };
        }
    }

    public PlayerInput Poll(Simulation sim, int frame)
    {
        if (sim.Player == null || sim.SecondaryPlayers.Count <= Math.Max(_selfIndex, 0))
            return default;

        var self   = BotDuel.Self(sim, _selfIndex);
        var target = BotDuel.Opponent(sim, _selfIndex);
        FramesPolled++;

        // Always poll inner every frame so its internal perception and timers stay in sync.
        PlayerInput raw = Inner.Poll(sim, frame);

        // Zero-handicap fast path (Master tier).
        if (Profile.IsUncapped)
        {
            if (_outerVoidGuard != null)
                ApplyOuterVoidGuard(sim, frame, self, target, ref raw);
            _prevRaw     = raw;
            _lastEmitted = raw;
            return raw;
        }

        // Check live off-stage status so off-stage recovery is never delayed or disrupted.
        bool onVoidStage = !float.IsPositiveInfinity(sim.VoidY);
        bool offStage = false;
        if (VoidAware && onVoidStage)
        {
            PopulateVoidView(sim, frame, self, target);
            offStage = !VoidGuard.OverFloor(_voidView, self.Body.Position.X, self.Body.Position.Y);
        }

        // 1. Respawn / damage interrupts: getting hit snaps a human out of autopilot habits
        //    and hesitation immediately.
        HandleDamageAndRespawn(self);

        // 2. Reflex / reaction latency gate (delays reaction onset on threats/openings without
        //    breaking closed-loop multi-frame gestures once execution begins).
        PlayerInput input = ApplyReactionGate(sim, self, target, offStage, raw);

        // Capture post-reaction input BEFORE button/habit gates mutate it.
        PlayerInput postReaction = input;
        if (postReaction.Space && !_prevPostReaction.Space)
            _lastSpaceEdgeFrame = frame;

        // 3. Movement decision coarsening (softens 60 Hz micro-spacing).
        ApplyDecisionHold(ref input, postReaction);

        // 4. Repetitive / readable human habits (linear drift, over-held guard, post-attack pause).
        ApplyHabits(self, target, offStage, ref input, postReaction);

        // 5. Reactive defense imperfection & Shift-chord softening (guards, dashes).
        bool shiftSuppressed = ApplyDefenseAndShiftGate(frame, ref input, postReaction);

        // 6. Move-spam limiter (input-level min gap, burst breathing window, build throttling).
        ApplyAttackAndBuildLimiter(frame, ref input, postReaction, shiftSuppressed);

        // Re-arm the reaction gate once a completed attack or pure guard finishes, so the
        // next reaction pays reaction latency again without ever interrupting a live gesture.
        bool finishedLmb   = !input.LeftClick  && _lastEmitted.LeftClick;
        bool finishedRmb   = !input.RightClick && _lastEmitted.RightClick;
        bool finishedGuard = !input.Shift      && _lastEmitted.Shift
                             && !_lastEmitted.LeftClick && !_lastEmitted.Space;
        if (_reactionPhase == ReactionPhase.Ready && (finishedLmb || finishedRmb || finishedGuard))
            _reactionPhase = ReactionPhase.Armed;

        // 7. Smooth low-pass aim tracking + gentle wandering cursor drift.
        ApplyAimSoftening(self, ref input, postReaction);

        // 8. Outer VoidGuard safety pass on LIVE sim state (highest priority — never delayed!).
        if (_outerVoidGuard != null)
        {
            int stopsBefore = _outerVoidGuard.Stops;
            int recBefore   = _outerVoidGuard.Recoveries;
            ApplyOuterVoidGuard(sim, frame, self, target, ref input);
            if (_outerVoidGuard.Stops > stopsBefore || _outerVoidGuard.Recoveries > recBefore || offStage)
            {
                CancelHabit();
                _moveHoldRemaining   = 0;
                _hesitationRemaining = 0;
                _reactionPhase       = ReactionPhase.Ready;
            }
        }

        // Seed-bar safety invariant: never delay leaving the seed bar if the inner bot pressed F.
        if (self.SeedBarActive && raw.F && !_lastEmitted.F)
            input.F = true;

        _prevRaw          = raw;
        _prevPostReaction = postReaction;
        _lastEmitted      = input;
        return input;
    }

    private void ApplyInnerAttackPacing()
    {
        if (Inner is IAttackPacedBot paced)
            paced.AttackCooldownScale = Profile.AttackCooldownScale * _externalCooldownScale;
    }

    private void HandleDamageAndRespawn(PlayerCharacter self)
    {
        float dmg = self.Combat.DamageTaken;
        if (dmg < _lastDamageTaken)
        {
            // Respawned: reset all stateful caps cleanly.
            _lastDamageTaken     = 0f;
            _burstCount          = 0;
            _burstRestRemaining  = 0;
            _moveHoldRemaining   = 0;
            _heldMoveDir         = 0;
            _hasSmoothMouse      = false;
            _aimDriftCurrent     = Vector2.Zero;
            _aimDriftTarget      = Vector2.Zero;
            _shiftGate           = ButtonGate.Idle;
            _lmbGate             = ButtonGate.Idle;
            _rmbGate             = ButtonGate.Idle;
            _reactionPhase       = ReactionPhase.Armed;
            _hesitationRemaining = 0;
            _hasTargetHistory    = false;
            CancelHabit();
            return;
        }

        bool tookHit = dmg > _lastDamageTaken;
        _lastDamageTaken = dmg;

        var c = self.Combat;
        if (tookHit || c.HitstunActive || c.StunActive || c.GrabbedActive)
        {
            CancelHabit();
            if (_reactionPhase == ReactionPhase.Hesitating)
            {
                _hesitationRemaining = 0;
                _reactionPhase       = ReactionPhase.Armed;
            }
        }
    }

    private PlayerInput ApplyReactionGate(
        Simulation sim,
        PlayerCharacter self,
        PlayerCharacter target,
        bool offStage,
        PlayerInput raw)
    {
        int lag = Profile.ExtraReactionFrames;
        if (lag <= 0 || offStage)
            return raw;

        // Detect new opponent stimuli (attacks, dashes, jumps, side cross-ups, new projectiles)
        // so Ready re-arms before the bot can instantaneously parry/dodge a brand-new threat.
        bool newStimulus = DetectOpponentStimulus(sim, self, target);
        bool holdingLiveGesture = (_lmbGate == ButtonGate.Allowed && raw.LeftClick)
                                  || (_rmbGate == ButtonGate.Allowed && raw.RightClick)
                                  || (_shiftGate == ButtonGate.Allowed && raw.Shift);
        bool selfInNeutral = self.CurrentActionName is "NullAction" or "RecoveryAction" or "None";

        if (newStimulus && _reactionPhase == ReactionPhase.Ready && !holdingLiveGesture && selfInNeutral)
            _reactionPhase = ReactionPhase.Armed;

        int rawDir = HorizontalDir(raw);

        if (_reactionPhase == ReactionPhase.Armed)
        {
            float dist = Vector2.Distance(self.Body.Position, target.Body.Position);
            // Plain far-range jumps are platforming navigation (crossing fissures/steps);
            // close-range jumps and any Shift+Space dash are combat reflexes.
            bool combatJump = raw.Space && !_prevRaw.Space && (raw.Shift || dist <= 110f);
            bool reactiveButton = (raw.LeftClick  && !_prevRaw.LeftClick)
                                  || (raw.RightClick && !_prevRaw.RightClick)
                                  || (raw.Shift      && !_prevRaw.Shift)
                                  || combatJump
                                  || (raw.Down       && !_prevRaw.Down);
            bool walkReversal   = rawDir != 0 && _lastNonZeroWalkDir != 0 && rawDir == -_lastNonZeroWalkDir;

            if (reactiveButton || walkReversal)
            {
                _reactionPhase        = ReactionPhase.Hesitating;
                _hesitationRemaining  = lag;
                _preHesitationWalkDir = HorizontalDir(_prevRaw);
                ReactionsDelayed++;
            }
        }

        if (rawDir != 0) _lastNonZeroWalkDir = rawDir;

        if (_reactionPhase == ReactionPhase.Hesitating)
        {
            var held = new PlayerInput
            {
                MouseWorldPosition = raw.MouseWorldPosition,
                Num1 = raw.Num1, Num2 = raw.Num2, Num3 = raw.Num3, Num4 = raw.Num4, Num5 = raw.Num5,
            };
            // Hold pre-hesitation walk, but allow prompt braking if inner stopped walking.
            int dir = rawDir == 0 ? 0 : _preHesitationWalkDir;
            BotInput.Move(ref held, dir);

            _hesitationRemaining--;
            if (_hesitationRemaining <= 0)
                _reactionPhase = ReactionPhase.Ready;
            return held;
        }

        return raw;
    }

    private bool DetectOpponentStimulus(Simulation sim, PlayerCharacter self, PlayerCharacter target)
    {
        string tAction  = target.CurrentActionName;
        string tMove    = target.CurrentStateName;
        bool tGrounded  = target.IsGrounded;
        float dx        = target.Body.Position.X - self.Body.Position.X;
        int tSide       = MathF.Abs(dx) > 12f ? (dx > 0f ? 1 : -1) : _prevTargetSide;

        int threatProjs = 0;
        foreach (var e in sim.Entities)
        {
            if (e.IsDead) continue;
            if (((e is SpitProjectile || e is LobbedAreaProjectile)
                 && e.Faction != self.Faction
                 && SpikeContactSystem.Opposes(e.Team, self.Team))
                || (e is TntExplosive { Detonated: false }))
                threatProjs++;
        }

        bool stimulus = false;
        if (_hasTargetHistory)
        {
            bool newAction = tAction != _prevTargetAction
                             && tAction is not ("NullAction" or "RecoveryAction" or "None" or "GuardAction");
            bool startedDash = tMove == "DashState" && _prevTargetMove != "DashState";
            bool jumped      = !tGrounded && _prevTargetGrounded && MathF.Abs(dx) < 160f;
            bool crossedUp   = tSide != 0 && _prevTargetSide != 0 && tSide != _prevTargetSide;
            bool newProj     = threatProjs > _prevThreatProjCount;

            stimulus = newAction || startedDash || jumped || crossedUp || newProj;
        }

        _prevTargetAction    = tAction;
        _prevTargetMove      = tMove;
        _prevTargetGrounded  = tGrounded;
        _prevTargetSide      = tSide;
        _prevThreatProjCount = threatProjs;
        _hasTargetHistory    = true;
        return stimulus;
    }

    private void ApplyDecisionHold(ref PlayerInput input, in PlayerInput postReaction)
    {
        int holdFrames = Profile.DecisionHoldFrames;
        if (holdFrames <= 0) return;

        int wantDir = HorizontalDir(postReaction);
        // Never fight an active guard or stationary attack stop with stale walking momentum.
        bool stationaryAction = postReaction.Shift || postReaction.LeftClick || postReaction.RightClick || postReaction.Down;
        if (stationaryAction && wantDir == 0)
        {
            _heldMoveDir       = 0;
            _moveHoldRemaining = 0;
            return;
        }

        if (wantDir != _heldMoveDir)
        {
            if (_moveHoldRemaining > 0)
            {
                _moveHoldRemaining--;
                BotInput.Move(ref input, _heldMoveDir);
            }
            else
            {
                _heldMoveDir       = wantDir;
                _moveHoldRemaining = holdFrames;
                BotInput.Move(ref input, _heldMoveDir);
            }
        }
        else if (_moveHoldRemaining > 0)
        {
            _moveHoldRemaining--;
        }
    }

    private void ApplyHabits(
        PlayerCharacter self,
        PlayerCharacter target,
        bool offStage,
        ref PlayerInput input,
        in PlayerInput postReaction)
    {
        int curDir = HorizontalDir(postReaction);

        if (Profile.HabitLockChance <= 0f || Profile.HabitRepeatFrames <= 0)
        {
            _prevMoveDir = curDir;
            return;
        }

        if (_habitRemaining > 0)
        {
            if (_habit == HabitKind.OverHoldGuard && (self.Combat.GuardBroken || !self.IsGrounded))
            {
                FinishHabit();
            }
            else
            {
                switch (_habit)
                {
                    case HabitKind.LinearDrift:
                        // Commits to marching in one direction without micro-feints or instant parries.
                        BotInput.Move(ref input, _habitDir);
                        if (!postReaction.LeftClick && !postReaction.Space)
                            input.Shift = false;
                        break;

                    case HabitKind.OverHoldGuard:
                        // Holds guard slightly too long — readable and grabbable!
                        input.Shift      = true;
                        input.Left       = false;
                        input.Right      = false;
                        input.LeftClick  = false;
                        input.RightClick = false;
                        input.Space      = false;
                        break;

                    case HabitKind.PostAttackPause:
                        // Brief recovery hesitation after swinging — whiff-punishable!
                        input.Left       = false;
                        input.Right      = false;
                        input.LeftClick  = false;
                        input.RightClick = false;
                        input.Shift      = false;
                        break;
                }

                _habitRemaining--;
                HabitFramesActive++;
                if (_habitRemaining == 0)
                    FinishHabit();
                _prevMoveDir = curDir;
                return;
            }
        }

        if (_habitCooldown > 0)
        {
            _habitCooldown--;
            _prevMoveDir = curDir;
            return;
        }

        float dist = Vector2.Distance(self.Body.Position, target.Body.Position);
        var combat = self.Combat;
        bool eligible = self.IsGrounded && !offStage && dist <= 240f
                        && !combat.HitstunActive && !combat.StunActive && !combat.GrabbedActive;

        if (eligible)
        {
            bool pureGuardReleased = !postReaction.Shift && _prevPostReaction.Shift
                                     && !_prevPostReaction.LeftClick && !_prevPostReaction.Space
                                     && combat.GuardActive && !combat.GuardBroken;
            bool attackReleased    = (!postReaction.LeftClick && _prevPostReaction.LeftClick)
                                     || (!postReaction.RightClick && _prevPostReaction.RightClick);
            bool walkStarted       = curDir != 0 && curDir != _prevMoveDir
                                     && !postReaction.Shift && !postReaction.LeftClick && !postReaction.RightClick;

            if (pureGuardReleased && Roll(Profile.HabitLockChance))
            {
                StartHabit(HabitKind.OverHoldGuard, 0, RollHabitDuration(1.0f));
                input.Shift      = true;
                input.Left       = false;
                input.Right      = false;
                input.LeftClick  = false;
                input.RightClick = false;
                input.Space      = false;
            }
            else if (attackReleased && Roll(Profile.HabitLockChance * 0.70f))
            {
                // Real beginners either hesitate briefly after a swing (whiff-punishable)
                // or eagerly march straight forward when still outside close range — both
                // are readable, exploitable habits and prevent passive tip-whiff loops.
                int toward = target.Body.Position.X >= self.Body.Position.X ? 1 : -1;
                if (dist > 52f && dist < 160f && Roll(0.55f))
                {
                    StartHabit(HabitKind.LinearDrift, toward, Math.Max(8, RollHabitDuration(0.55f)));
                    BotInput.Move(ref input, _habitDir);
                }
                else
                {
                    StartHabit(HabitKind.PostAttackPause, 0, Math.Max(6, RollHabitDuration(0.55f)));
                    input.Left       = false;
                    input.Right      = false;
                    input.LeftClick  = false;
                    input.RightClick = false;
                    input.Shift      = false;
                }
            }
            else if (walkStarted && Roll(Profile.HabitLockChance))
            {
                StartHabit(HabitKind.LinearDrift, curDir, RollHabitDuration(1.0f));
                BotInput.Move(ref input, _habitDir);
            }
        }

        _prevMoveDir = curDir;
    }

    private void StartHabit(HabitKind kind, int dir, int frames)
    {
        _habit          = kind;
        _habitDir       = dir;
        _habitRemaining = Math.Max(4, frames);
        HabitsTriggered++;
        HabitFramesActive++;
        _habitRemaining--;
        if (_habitRemaining == 0) FinishHabit();
    }

    private void FinishHabit()
    {
        _habit          = HabitKind.None;
        _habitRemaining = 0;
        _habitCooldown  = Profile.HabitCooldownFrames;
    }

    private void CancelHabit()
    {
        if (_habit != HabitKind.None)
        {
            _habit          = HabitKind.None;
            _habitRemaining = 0;
            _habitCooldown  = Math.Max(_habitCooldown, Profile.HabitCooldownFrames / 2);
        }
    }

    private int RollHabitDuration(float scale)
    {
        float jitter = 0.75f + (float)_rng.NextDouble() * 0.50f;
        return Math.Max(4, (int)MathF.Round(Profile.HabitRepeatFrames * scale * jitter));
    }

    private bool ApplyDefenseAndShiftGate(int frame, ref PlayerInput input, in PlayerInput postReaction)
    {
        if (_habit == HabitKind.OverHoldGuard)
            return false;

        bool shiftSuppressed = false;
        if (!input.Shift)
        {
            _shiftGate = ButtonGate.Idle;
            return false;
        }

        bool rising = !_prevPostReaction.Shift || _shiftGate == ButtonGate.Idle;
        if (rising)
        {
            bool withAttack  = postReaction.LeftClick || postReaction.RightClick;
            bool isDashChord = postReaction.Space || (frame - _lastSpaceEdgeFrame <= 3 && postReaction.Space);

            if (!withAttack && !isDashChord)
            {
                if (Profile.DefenseDropChance > 0f && Roll(Profile.DefenseDropChance))
                {
                    _shiftGate = ButtonGate.Suppressed;
                    GuardsDropped++;
                }
                else
                {
                    _shiftGate = ButtonGate.Allowed;
                    GuardsAccepted++;
                }
            }
            else if (isDashChord && !withAttack)
            {
                if (Profile.ShiftChordSuppressChance > 0f && Roll(Profile.ShiftChordSuppressChance))
                {
                    _shiftGate = ButtonGate.Suppressed;
                    ShiftChordsSoftened++;
                }
                else
                {
                    _shiftGate = ButtonGate.Allowed;
                }
            }
            else
            {
                _shiftGate = ButtonGate.Allowed;
            }
        }

        if (_shiftGate == ButtonGate.Suppressed)
        {
            input.Shift     = false;
            shiftSuppressed = true;
        }

        return shiftSuppressed;
    }

    private void ApplyAttackAndBuildLimiter(
        int frame,
        ref PlayerInput input,
        in PlayerInput postReaction,
        bool shiftSuppressed)
    {
        bool anyHoldActive = (_lmbGate == ButtonGate.Allowed && postReaction.LeftClick)
                             || (_rmbGate == ButtonGate.Allowed && postReaction.RightClick);
        if (_burstRestRemaining > 0 && !anyHoldActive)
            _burstRestRemaining--;

        bool canStartThisFrame    = CanStartAttack(frame);
        bool acceptedAnyThisFrame = false;

        // ── LeftClick (melee / stab / grab / clod peel) ──
        if (!input.LeftClick)
        {
            _lmbGate = ButtonGate.Idle;
        }
        else
        {
            bool lmbRising = !_prevPostReaction.LeftClick || _lmbGate == ButtonGate.Idle;
            if (lmbRising)
            {
                bool allow = canStartThisFrame;

                if (allow && postReaction.Shift)
                {
                    if (shiftSuppressed)
                    {
                        allow = false;
                    }
                    else if (Profile.ShiftChordSuppressChance > 0f && Roll(Profile.ShiftChordSuppressChance))
                    {
                        allow = false;
                        ShiftChordsSoftened++;
                    }
                }

                if (allow)
                {
                    _lmbGate = ButtonGate.Allowed;
                    acceptedAnyThisFrame = true;
                }
                else
                {
                    _lmbGate = ButtonGate.Suppressed;
                    AttacksSuppressed++;
                }
            }

            if (_lmbGate == ButtonGate.Suppressed)
            {
                input.LeftClick = false;
                if (postReaction.Shift && !_prevPostReaction.Shift)
                    input.Shift = false;
            }
        }

        // ── RightClick (block paint / charge / avalanche / spike / TNT setup) ──
        if (!input.RightClick)
        {
            _rmbGate = ButtonGate.Idle;
        }
        else
        {
            bool rmbRising = !_prevPostReaction.RightClick || _rmbGate == ButtonGate.Idle;
            if (rmbRising)
            {
                bool allow = canStartThisFrame
                             && (Profile.BlockBuildRateScale >= 1f || Roll(Profile.BlockBuildRateScale));
                if (allow)
                {
                    _rmbGate = ButtonGate.Allowed;
                    acceptedAnyThisFrame = true;
                }
                else
                {
                    _rmbGate = ButtonGate.Suppressed;
                    BuildsSuppressed++;
                }
            }

            if (_rmbGate == ButtonGate.Suppressed)
                input.RightClick = false;
        }

        if (acceptedAnyThisFrame)
            RecordAcceptedAttack(frame);
    }

    private bool CanStartAttack(int frame)
    {
        if (_burstRestRemaining > 0) return false;
        if (Profile.MinAttackGapFrames > 0 && frame - _lastAttackFrame < Profile.MinAttackGapFrames)
            return false;
        return true;
    }

    private void RecordAcceptedAttack(int frame)
    {
        AttacksAccepted++;
        int window = Profile.BurstWindowFrames > 0 ? Profile.BurstWindowFrames : 90;
        if (frame - _lastAttackFrame > window)
            _burstCount = 0;

        _lastAttackFrame = frame;
        _burstCount++;

        if (Profile.MaxBurstAttacks > 0 && _burstCount >= Profile.MaxBurstAttacks)
        {
            _burstCount         = 0;
            _burstRestRemaining = Profile.BurstRestFrames;
            if (_burstRestRemaining > 0)
                BurstRestsTriggered++;
        }
    }

    private void ApplyAimSoftening(PlayerCharacter self, ref PlayerInput input, in PlayerInput postReaction)
    {
        float alpha  = Math.Clamp(Profile.AimLagAlpha, 0.05f, 1f);
        float jitter = MathF.Max(0f, Profile.AimJitterPx);
        if (alpha >= 1f && jitter <= 0f) return;

        Vector2 desiredRel = input.MouseWorldPosition - self.Body.Position;
        // On the press edge of a terrain/grab interaction (Shift+LMB or RMB), move closer
        // to the target cell so low-pass lag from a distant enemy doesn't click 100 px away
        // in empty air; full lag + drift still govern the subsequent drag/aim/throw frames.
        bool terrainClickEdge = (input.Shift && input.LeftClick && !_prevPostReaction.LeftClick)
                                || (input.RightClick && !_prevPostReaction.RightClick);
        float effectiveAlpha = terrainClickEdge ? MathF.Max(alpha, 0.85f) : alpha;
        float driftScale     = terrainClickEdge ? 0.20f : 1.0f;

        if (!_hasSmoothMouse || effectiveAlpha >= 1f)
        {
            _smoothMouseRel = desiredRel;
            _hasSmoothMouse = true;
        }
        else
        {
            _smoothMouseRel = Vector2.Lerp(_smoothMouseRel, desiredRel, effectiveAlpha);
        }

        if (jitter > 0f)
        {
            if (_aimDriftTimer <= 0)
            {
                float angle  = (float)(_rng.NextDouble() * Math.PI * 2.0);
                float radius = jitter * MathF.Sqrt((float)_rng.NextDouble());
                _aimDriftTarget = new Vector2(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
                _aimDriftTimer  = 16 + _rng.Next(12);
            }
            else
            {
                _aimDriftTimer--;
            }
            _aimDriftCurrent = Vector2.Lerp(_aimDriftCurrent, _aimDriftTarget, 0.12f);
        }
        else
        {
            _aimDriftCurrent = Vector2.Zero;
        }

        input.MouseWorldPosition = self.Body.Position + _smoothMouseRel + _aimDriftCurrent * driftScale;
    }

    private void PopulateVoidView(Simulation sim, int frame, PlayerCharacter self, PlayerCharacter target)
    {
        var v = _voidView;
        v.Sim       = sim;
        v.Self      = self;
        v.Target    = target;
        v.Frame     = frame;
        v.Me        = self.Body.Position;
        v.MyVel     = self.Body.Velocity;
        v.TargetPos = target.Body.Position;
        v.Previous  = _lastEmitted;
    }

    private void ApplyOuterVoidGuard(
        Simulation sim,
        int frame,
        PlayerCharacter self,
        PlayerCharacter target,
        ref PlayerInput input)
    {
        PopulateVoidView(sim, frame, self, target);
        _outerVoidGuard.Apply(_voidView, ref input);
    }

    private bool Roll(float probability) => probability >= 1f || (probability > 0f && _rng.NextDouble() < probability);

    private static int HorizontalDir(in PlayerInput input)
        => input.Right && !input.Left ? 1 : input.Left && !input.Right ? -1 : 0;
}
