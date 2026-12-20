using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Wraps the proven micro-combat toolkit via ManeuverExecutor with honest 4-column OpponentReply
// Intent Matrix scoring, BallisticProbes launch checks, and PivotBot-style neutral discipline:
//   * Hold-for-shot parry discipline when opponent peels a clod at mid-range (95..260 px)
//   * DigBehind & RepeatFrames tuning on ApexClodThrow
//   * No uphill / stale-tip CrouchSlash donations; no dashing face-first into a clod throw
//   * Respects own rooting thorns before running plain BreachManeuver
public sealed class CombatProposer : IProposer
{
    public string Name => "Combat";

    public ApexClodThrow ClodThrowManeuver => _clodThrow;
    public ApexGrab      GrabManeuver      => _grab;

    private readonly ApexClodThrow             _clodThrow;
    private readonly ApexBlockCharge           _blockCharge;
    private readonly ApexCrouchSlash           _crouchSlash;
    private readonly PivotSlash                _standingSlash;
    private readonly ApexStab                  _stab;
    private readonly ApexGrab                  _grab;
    private readonly ApexDashPunish            _dashPunish;
    private readonly PivotPursuit              _pursuit;
    private readonly AvalancheEdgePushManeuver _avalanche;
    private readonly ThornRotBreachManeuver    _thornBreach;
    private readonly ApexAirCombat             _airCombat;
    private readonly BreachManeuver            _breach;
    private readonly WallClimbManeuver         _wallClimb;

    private readonly ManeuverExecutor     _clodThrowExec;
    private readonly SurgicalClodExecutor _surgicalClodExec;
    private readonly ManeuverExecutor     _blockChargeExec;
    private readonly ManeuverExecutor     _crouchSlashExec;
    private readonly ManeuverExecutor     _standingSlashExec;
    private readonly ManeuverExecutor     _stabExec;
    private readonly PlannedGrabExecutor  _plannedGrabExec;
    private readonly ManeuverExecutor     _dashPunishExec;
    private readonly DashEngageExecutor   _dashEngageExec;
    private readonly ManeuverExecutor     _pursuitExec;
    private readonly ManeuverExecutor     _avalancheExec;
    private readonly ManeuverExecutor     _thornBreachExec;
    private readonly ManeuverExecutor     _breachExec;
    private readonly ManeuverExecutor     _wallClimbExec;

    private int _throwWatchFrames;

    public CombatProposer(ApexSense sense)
    {
        var dummyGarden = new ApexGarden(sense);
        _clodThrow     = new ApexClodThrow(sense) { FinishDrag = true };
        _blockCharge   = new ApexBlockCharge(sense, dummyGarden);
        _crouchSlash   = new ApexCrouchSlash(sense);
        _standingSlash = new PivotSlash(sense);
        _stab          = new ApexStab(sense);
        _grab          = new ApexGrab(sense) { NeutralReach = 51f };
        _dashPunish    = new ApexDashPunish(sense);
        _pursuit       = new PivotPursuit(sense);
        _avalanche     = new AvalancheEdgePushManeuver(sense);
        _thornBreach   = new ThornRotBreachManeuver(sense);
        _airCombat     = new ApexAirCombat(sense);
        _breach        = new BreachManeuver();
        _wallClimb     = new WallClimbManeuver { MinRise = 4.2f * Chunk.TileSize };

        _clodThrowExec     = new ManeuverExecutor(_clodThrow,     "ClodThrow",         isAttack: true);
        _surgicalClodExec  = new SurgicalClodExecutor();
        _blockChargeExec   = new ManeuverExecutor(_blockCharge,   "BlockCharge",       isAttack: false);
        _crouchSlashExec   = new ManeuverExecutor(_crouchSlash,   "CrouchSlash",       isAttack: true);
        _standingSlashExec = new ManeuverExecutor(_standingSlash, "StandingSlash",     isAttack: true);
        _stabExec          = new ManeuverExecutor(_stab,          "Stab",              isAttack: true);
        _plannedGrabExec   = new PlannedGrabExecutor();
        _dashPunishExec    = new ManeuverExecutor(_dashPunish,    "DashPunish",        isAttack: true);
        _dashEngageExec    = new DashEngageExecutor();
        _pursuitExec       = new ManeuverExecutor(_pursuit,       "Pursuit",           isAttack: false);
        _avalancheExec     = new ManeuverExecutor(_avalanche,     "AvalancheEdgePush", isAttack: true);
        _thornBreachExec   = new ManeuverExecutor(_thornBreach,   "ThornRotBreach",    isAttack: false);
        _breachExec        = new ManeuverExecutor(_breach,        "Breach",            isAttack: false, maxFrames: 18,
            abortIf: c => MathF.Abs(c.View.Dx) < 76f && MathF.Abs(c.View.Dy) < 28f && (c.Sense.TargetAttacking || c.Sense.Closing(c.View) > 25f));
        _wallClimbExec     = new ManeuverExecutor(_wallClimb,     "WallClimb",         isAttack: false, maxFrames: 75,
            abortIf: c => c.Sense.IncomingProj != null
                       || (MathF.Abs(c.View.Dx) < 95f && (c.Sense.TargetAttacking || c.Sense.Action == nameof(BlockGrabAction))));
    }

    public void Reset() => _throwWatchFrames = 0;

    public void Propose(BotContext ctx, List<TacticProposal> into)
    {
        var v    = ctx.View;
        var s    = ctx.Sense;
        var grid = ctx.Get<LocalGridData>();
        var eng  = ctx.Get<EngagementPlanData>();

        // PivotSlash tracks combo hit-confirm state every frame.
        _standingSlash.Observe(v);

        // Track opponent clod-peel watch window (PivotBot hold-for-shot parry discipline).
        if (s.Action == nameof(BlockGrabAction)) _throwWatchFrames = 18;
        else if (_throwWatchFrames > 0) _throwWatchFrames--;

        float closing = Math.Clamp(s.Closing(v), -120f, 120f);
        float adx     = MathF.Abs(v.Dx);
        float predGap = eng != null
            ? eng.GapAtContact
            : MathF.Max(0f, adx - closing * (ApexSense.ReactionFrames * Simulation.FixedDt + FrameData.GroundSlash1.Startup));

        bool holdForShot = eng != null
            ? eng.HoldForShot
            : (_throwWatchFrames > 0 && ctx.FramesSinceDamageDealt < 180 && predGap is > 95f and < 260f);
        bool opening     = eng != null
            ? eng.OppOpening
            : (s.TargetRecovering || s.TargetHelpless || s.TargetGuarding || s.Action == nameof(BlockGrabAction));
        bool commit      = eng != null
            ? eng.Commit
            : (ctx.FramesSinceDamageDealt >= 120 || s.TargetPinned || (opening && predGap < 100f));

        _clodThrow.DigBehind    = commit || closing < 15f;
        _clodThrow.RepeatFrames = !s.OpponentUsesClods ? 18 : 0;

        float oppVoidDanger = grid != null ? grid.OppVoidLaunchDanger : 0f;

        if (!holdForShot)
        {
            ProposeClodThrow(ctx, adx, oppVoidDanger, into);
            ProposeBlockCharge(ctx, adx, into);
            ProposeStandingSlash(ctx, predGap, into);
            ProposeCrouchSlash(ctx, predGap, into);
            ProposeStab(ctx, predGap, oppVoidDanger, into);
            ProposeGrab(ctx, oppVoidDanger, into);
            ProposeDashPunish(ctx, predGap, into);
            ProposePursuit(ctx, into);
            ProposeAvalanche(ctx, oppVoidDanger, into);
        }

        // Non-attack terrain utilities stay available even during shot-watch if actually needed.
        ProposeThornBreach(ctx, into);
        ProposeBreach(ctx, into);
        ProposeWallClimb(ctx, into);
    }

    private void ProposeClodThrow(BotContext ctx, float adx, float oppVoidDanger, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        if (s.IncomingProj != null) return;

        bool onVoid = VoidGuard.Active(v);
        bool lip = onVoid && v.Grounded && ctx.Void != null
                && ctx.Void.RimDistance(v, v.Me.X, v.Self.Body.Bounds.Bottom, v.Toward, 5) <= 44f;
        bool ringOutPress = s.TargetOffStage || s.TargetPinned;

        // Primary path: 5-6 frame SurgicalClodExecutor (3-4x faster than ApexClodThrow, never craters floor).
        if (!lip && adx < 302f && _surgicalClodExec.TryPlan(ctx, out bool heavyDirt, out _))
        {
            float baseDealt = heavyDirt ? 1.28f : 0.98f;
            if (ringOutPress) baseDealt += 0.28f;

            float closeRisk = adx < 78f ? 0.22f : adx < 105f ? 0.08f : 0.02f;
            float oppRim    = ringOutPress ? 0.95f : oppVoidDanger * 0.65f;

            var baseS = new TacticalState
            {
                Advantage    = ctx.Advantage,
                OppRimDanger = oppRim,
                UrgencyBonus = heavyDirt ? 0.28f : 0.16f,
            };

            var bck  = baseS; bck.ExpectedDealt  = baseDealt + 0.16f; bck.ExposurePenalty  = 0.04f;
            var grd  = baseS; grd.ExpectedDealt  = baseDealt * 0.90f; grd.ExposurePenalty  = 0.06f;
            var jmp  = baseS; jmp.ExpectedDealt  = baseDealt * 0.68f; jmp.ExpectedTaken    = closeRisk * 0.35f; jmp.ExposurePenalty = 0.08f;
            var rush = baseS; rush.ExpectedDealt = baseDealt * 0.80f; rush.ExpectedTaken   = closeRisk; rush.ExposurePenalty = adx < 78f ? 0.20f : 0.06f;

            int cd = heavyDirt ? 12 : 14;

            into.Add(new TacticProposal
            {
                ProposerName   = Name,
                Tag            = "ClodThrow",
                Channel        = ResourceChannel.ActAndMove,
                Executor       = _surgicalClodExec,
                CooldownFrames = cd,
                IsAttack       = true,
                HasReplyMatrix = true,
                OutcomeRush    = rush,
                OutcomeGuard   = grd,
                OutcomeJump    = jmp,
                OutcomeBackoff = bck,
            });
            return;
        }

        // Fallback: classic ApexClodThrow ONLY for long-range edge-guarding off-stage/satellite targets > 200 px away.
        if (!ringOutPress && adx < 205f) return;
        float sc = _clodThrow.Score(v);
        if (sc <= 0f) return;

        float fbDealt = (sc >= 1.70f ? 1.18f : 0.92f) + (ringOutPress ? 0.26f : 0f);
        var fbBase = new TacticalState { Advantage = ctx.Advantage, OppRimDanger = ringOutPress ? 0.95f : oppVoidDanger * 0.55f };
        var fbBck  = fbBase; fbBck.ExpectedDealt  = fbDealt + 0.12f; fbBck.ExposurePenalty = 0.08f;
        var fbGrd  = fbBase; fbGrd.ExpectedDealt  = fbDealt * 0.85f; fbGrd.ExposurePenalty = 0.10f;
        var fbJmp  = fbBase; fbJmp.ExpectedDealt  = fbDealt * 0.60f; fbJmp.ExposurePenalty = 0.14f;
        var fbRush = fbBase; fbRush.ExpectedDealt = fbDealt * 0.70f; fbRush.ExpectedTaken  = 0.14f; fbRush.ExposurePenalty = 0.14f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "ClodThrow",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _clodThrowExec,
            CooldownFrames = 26,
            IsAttack       = true,
            HasReplyMatrix = true,
            OutcomeRush    = fbRush,
            OutcomeGuard   = fbGrd,
            OutcomeJump    = fbJmp,
            OutcomeBackoff = fbBck,
        });
    }

    private void ProposeBlockCharge(BotContext ctx, float adx, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        var grid = ctx.Get<LocalGridData>();
        // Only spend 1.5s charging a demolition tile when opponent is perched on a satellite across a void chasm
        // (never when they are falling off-stage over void, and never right on our own outer rim!).
        if (s.TargetOffStage || (grid != null && grid.OppOffStage)) return;
        bool onSatellite = grid != null && grid.OppOnSatellite;
        if (!onSatellite || adx < 195f || s.Closing(v) > 15f) return;
        if (grid != null)
        {
            float facingRim = v.Toward > 0 ? grid.SelfOuterRimRight : grid.SelfOuterRimLeft;
            if (facingRim < 3.5f * Chunk.TileSize) return;
        }
        float sc = _blockCharge.Score(v);
        if (sc <= 0f) return;

        var state = new TacticalState
        {
            Advantage      = ctx.Advantage,
            ExpectedDealt  = 1.35f,
            MeterSpent     = 0.30f,
            IsSetup        = true,
            UrgencyBonus   = 0.65f,
        };
        var prop = new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "BlockCharge",
            Channel        = ResourceChannel.Act,
            Executor       = _blockChargeExec,
            CooldownFrames = _blockCharge.Cooldown,
            IsAttack       = false,
        };
        prop.SetUniformOutcome(in state);
        into.Add(prop);
    }

    private void ProposeStandingSlash(BotContext ctx, float predGap, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        var cond = v.Self.Abilities.Condition;
        bool chain = cond.Slash2Ready || cond.Slash3Ready;
        // Don't swing GroundSlash1 upward into a dropping overhead DownAirSlash; let Parry/GroundAntiAirStep handle it.
        if (!chain && !s.TargetGrounded && v.Dy < -14f && MathF.Abs(v.Dx) < 32f && s.Action == nameof(DownAirSlash))
            return;
        float sc = _standingSlash.Score(v);
        if (sc <= 0f) return;

        bool open  = s.TargetHelpless || s.TargetRecovering;
        float bonus = (chain ? 0.55f : 0f) + (open ? 0.25f : 0f);

        var baseS = new TacticalState
        {
            Advantage    = ctx.Advantage,
            UrgencyBonus = chain ? 0.55f : 0.18f,
        };

        var rush = baseS;
        rush.ExpectedDealt   = 0.96f + bonus;
        rush.ExpectedTaken   = chain ? 0.04f : 0.09f;
        rush.ExposurePenalty = 0.04f;

        var grd = baseS;
        grd.ExpectedDealt   = 0.50f + (chain ? 0.30f : 0f);
        grd.ExpectedTaken   = chain ? 0.05f : 0.09f;
        grd.ExposurePenalty = 0.08f;

        var jmp = baseS;
        jmp.ExpectedDealt   = 0.66f + bonus * 0.6f;
        jmp.ExpectedTaken   = 0.05f;
        jmp.ExposurePenalty = 0.06f;

        var bck = baseS;
        bck.ExpectedDealt   = (predGap <= 48f ? 0.84f : 0.58f) + bonus * 0.5f;
        bck.ExposurePenalty = 0.06f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "StandingSlash",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _standingSlashExec,
            CooldownFrames = _standingSlash.Cooldown,
            IsAttack       = true,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeCrouchSlash(BotContext ctx, float predGap, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        // Don't steal a live GroundSlash combo chain, and match PivotBot discipline (no uphill / stale-tip / into-guard).
        var cond = v.Self.Abilities.Condition;
        if (cond.Slash2Ready || cond.Slash3Ready) return;
        if (!s.TargetOffStage && (predGap > 52f || v.Dy < -10f || s.TargetGuarding)) return;
        float sc = _crouchSlash.Score(v);
        if (sc <= 0f) return;

        bool open    = s.TargetHelpless || s.TargetRecovering;
        bool tipper  = predGap >= 44f;
        float bonus  = (open ? 0.22f : 0f) + (tipper ? 0.14f : 0f);

        var baseS = new TacticalState { Advantage = ctx.Advantage };

        var rush = baseS;
        rush.ExpectedDealt   = (tipper ? 0.82f : 0.68f) + bonus;
        rush.ExpectedTaken   = tipper ? 0.06f : 0.14f;
        rush.ExposurePenalty = 0.10f;

        var bck = baseS;
        bck.ExpectedDealt   = (tipper ? 0.76f : 0.60f) + bonus;
        bck.ExposurePenalty = 0.10f;

        var jmp = baseS;
        jmp.ExpectedDealt   = 0.44f + bonus * 0.5f;
        jmp.ExpectedTaken   = 0.08f;
        jmp.ExposurePenalty = 0.14f;

        var grd = baseS;
        grd.ExpectedDealt   = 0.34f;
        grd.ExpectedTaken   = tipper ? 0.06f : 0.12f;
        grd.ExposurePenalty = 0.14f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "CrouchSlash",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _crouchSlashExec,
            CooldownFrames = _crouchSlash.Cooldown,
            IsAttack       = true,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeStab(BotContext ctx, float predGap, float oppVoidDanger, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        // PivotBot discipline: require LoS, don't trade raw stab startup into an active close attack,
        // and don't whiff long-range Stabs into an alert walking opponent who can counter-stab!
        if (!v.LineOfSight() || s.TargetAttacking) return;
        if (predGap > 83f && !(s.TargetRanged || s.TargetRecovering)) return;

        float sc = _stab.Score(v);
        if (sc <= 0f) return;

        var probe = BallisticProbes.ProbeStab(v, v.TargetPos, new Vector2(v.Toward, 0f));
        float launchPot = LaunchPotential(in probe);
        float oppRim    = probe.VoidRingOut ? 1.0f : (s.TargetPinned ? 0.72f : oppVoidDanger * 0.5f);
        bool  open      = s.TargetGuarding || s.TargetHelpless || s.TargetRecovering || s.Action == nameof(BlockGrabAction);
        // Never donate raw neutral Stabs into an alert opponent's parry unless it's a clean void ring-out!
        if (!open && !probe.VoidRingOut && !(s.TargetPinned && predGap <= 72f)) return;
        float openBonus = open ? 0.22f : 0f;

        var baseS = new TacticalState
        {
            Advantage    = ctx.Advantage,
            OppRimDanger = oppRim,
            BreaksGuard  = true,
            UrgencyBonus = probe.VoidRingOut ? 0.50f : 0f,
        };

        var grd = baseS;
        grd.ExpectedDealt     = 0.96f + openBonus;
        grd.WallSlamPotential = launchPot;
        grd.ExposurePenalty   = 0.16f;

        var rush = baseS;
        rush.ExpectedDealt     = 0.88f + openBonus;
        rush.ExpectedTaken     = predGap < 56f ? 0.24f : 0.14f;
        rush.WallSlamPotential = launchPot * 0.85f;
        rush.ExposurePenalty   = 0.20f;

        var bck = baseS;
        bck.ExpectedDealt     = (predGap <= 72f ? 0.72f : 0.54f) + openBonus * 0.5f;
        bck.WallSlamPotential = launchPot * 0.70f;
        bck.ExposurePenalty   = 0.24f;

        var jmp = baseS;
        jmp.ExpectedDealt     = 0.26f;
        jmp.ExpectedTaken     = 0.20f;
        jmp.WallSlamPotential = launchPot * 0.25f;
        jmp.ExposurePenalty   = 0.32f;

        int cd = MathF.Abs(v.Dx) >= 86f && !s.TargetGuarding ? 35 : 26;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "Stab",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _stabExec,
            CooldownFrames = cd,
            IsAttack       = true,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeGrab(BotContext ctx, float oppVoidDanger, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        var c = v.Self.Combat;
        if (!v.LineOfSight() || s.TargetUngrabbable || c.GuardCharged || c.BlocksAttack || c.HitstopActive || c.HitstunActive) return;
        // Don't interrupt our own live GroundSlash combo chain unless opponent is guarding!
        var cond = v.Self.Abilities.Condition;
        if ((cond.Slash2Ready || cond.Slash3Ready) && !s.TargetGuarding) return;
        // Verify immediate atomic Shift+LMB chord availability via InputScheduler!
        if (!ctx.Scheduler.CanStartGrabChord(v.Frame)) return;
        if (s.TargetAttacking && s.Action != nameof(GrabAction)) return;

        bool canAct = ApexSense.CanAttack(v, early: 0) || v.Self.CurrentActionName == nameof(GuardAction);
        if (!canAct) return;

        // Don't start a grab facing away unless point-blank (turning wastes 2f inside melee!).
        if (v.Facing != v.Toward && MathF.Abs(v.Dx) > 14f) return;

        bool diving = v.Self.CurrentStateName == nameof(DashState);
        var offset = s.Predicted(v, 3f) - v.Me;
        float gap = MathF.Abs(offset.X);
        float height = MathF.Abs(offset.Y);
        if (MathF.Abs(v.Dx) > 52f) return;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me + new Vector2(v.Toward * 36f, 0f))) return;
        if (ApexSense.IsImminentTntDanger(v, v.Me + new Vector2(v.Toward * 24f, 0f))) return;

        // Plan & probe the ACTUAL throw direction that PlannedGrabExecutor will execute!
        var throwDir = PlannedGrabExecutor.SelectBestThrowDir(ctx);
        _plannedGrabExec.PlannedThrowDir = throwDir;
        var probe = BallisticProbes.ProbeGrabThrow(v, v.TargetPos, throwDir);

        float launchPot = LaunchPotential(in probe);
        bool  rimThrow  = probe.VoidRingOut || s.ThrowRimSide != 0;
        float oppRim    = probe.VoidRingOut ? 1.0f : (s.ThrowRimSide != 0 ? 0.90f : oppVoidDanger * 0.45f);
        bool  guaranteed = s.TargetGuarding || s.TargetHelpless
                        || (MathF.Abs(v.Dx) <= 48f && c.LastBlockFrame > 0 && v.SelfFrame - c.LastBlockFrame <= 14);
        bool  recovering = s.TargetRecovering && MathF.Abs(v.Dx) <= 44f;

        // Only initiate Grab on guaranteed punishes, close recovery punishes, or true rim ring-out throws!
        // (Neutral 50/50 grabs lose to Astra/Pivot's frame-1 slash/grab; StandingSlash owns close neutral.)
        if (!guaranteed && !rimThrow && !recovering) return;
        float maxReach  = diving ? 52f : 48f;
        float maxHeight = (guaranteed || rimThrow || s.TargetGrounded) ? 24f : 14f;
        if (gap > maxReach || height > maxHeight) return;

        float gBonus = (guaranteed ? 0.44f : recovering ? 0.24f : 0f) + (rimThrow ? 0.38f : 0f);

        var baseS = new TacticalState
        {
            Advantage    = ctx.Advantage,
            OppRimDanger = oppRim,
            BreaksGuard  = true,
            UrgencyBonus = rimThrow ? 0.72f : (s.TargetGuarding ? 0.48f : (guaranteed ? 0.28f : 0f)),
        };

        var grd = baseS;
        grd.ExpectedDealt     = 1.24f + gBonus;
        grd.WallSlamPotential = launchPot;
        grd.ExposurePenalty   = 0.06f;

        var rush = baseS;
        rush.ExpectedDealt     = (rimThrow ? 0.94f : guaranteed ? 0.88f : 0.54f) + gBonus;
        rush.ExpectedTaken     = guaranteed ? 0.06f : 0.26f;
        rush.WallSlamPotential = launchPot * 0.75f;
        rush.ExposurePenalty   = guaranteed ? 0.08f : 0.22f;

        var bck = baseS;
        bck.ExpectedDealt     = (rimThrow ? 0.82f : guaranteed ? 0.76f : 0.46f) + gBonus * 0.75f;
        bck.WallSlamPotential = launchPot * 0.60f;
        bck.ExposurePenalty   = guaranteed ? 0.12f : 0.26f;

        var jmp = baseS;
        jmp.ExpectedDealt     = 0.22f + gBonus * 0.5f;
        jmp.ExpectedTaken     = 0.18f;
        jmp.WallSlamPotential = launchPot * 0.20f;
        jmp.ExposurePenalty   = 0.26f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "Grab",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _plannedGrabExec,
            CooldownFrames = (guaranteed || rimThrow) ? 22 : 32,
            IsAttack       = true,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeDashPunish(BotContext ctx, float predGap, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        if (s.Action == nameof(BlockGrabAction) || predGap > 95f) return;
        float sc = _dashPunish.Score(v);
        if (sc <= 0f) return;

        var baseS = new TacticalState { Advantage = ctx.Advantage };

        var bck  = baseS; bck.ExpectedDealt  = 0.86f; bck.ExposurePenalty  = 0.14f;
        var grd  = baseS; grd.ExpectedDealt  = 0.52f; grd.ExpectedTaken    = 0.16f; grd.ExposurePenalty  = 0.24f;
        var rush = baseS; rush.ExpectedDealt = 0.76f; rush.ExpectedTaken   = 0.18f; rush.ExposurePenalty = 0.20f;
        var jmp  = baseS; jmp.ExpectedDealt  = 0.42f; jmp.ExpectedTaken    = 0.12f; jmp.ExposurePenalty  = 0.22f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "DashPunish",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _dashPunishExec,
            CooldownFrames = _dashPunish.Cooldown,
            IsAttack       = true,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeDashEngage(BotContext ctx, float predGap, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        if (!v.Grounded || v.Self.Abilities.HasDashed || v.Self.Combat.BlocksJump) return;
        if (s.IncomingProj != null || s.TargetAttacking || s.Action == nameof(BlockGrabAction)) return;
        if (!ApexSense.CanAttack(v, early: 0)) return;
        if (!ctx.Scheduler.CanPressFresh(ButtonMask.Space | ButtonMask.Shift, v.Frame)) return;

        bool engageBand = predGap is > 60f and < 92f;
        bool longClose  = predGap > 280f || (ctx.FramesSinceDamageDealt > 150 && predGap > 95f);
        if (!engageBand && !longClose) return;
        if (MathF.Abs(v.Dy) > 48f) return;

        // Require ample deck runway ahead so we never dash toward a void rim.
        if (VoidGuard.Active(v) && ctx.Void != null)
        {
            float rimAhead = ctx.Void.RimDistance(v, v.Me.X, v.Self.Body.Bounds.Bottom, v.Toward, 10);
            if (rimAhead <= 88f) return;
        }
        if (v.FirstSolidAlong(v.Me, v.Me + new Vector2(55f * v.Toward, -13f)).HasValue) return;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me + new Vector2(60f * v.Toward, 0f))) return;

        var state = new TacticalState
        {
            Advantage      = ctx.Advantage,
            ExpectedDealt  = engageBand ? 0.64f : 0.24f,
            ExpectedTaken  = engageBand ? 0.14f : 0.04f,
            SelfSpaceValue = 0.42f,
            UrgencyBonus   = engageBand ? 0.28f : 0.35f,
        };
        var prop = new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "DashEngage",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _dashEngageExec,
            CooldownFrames = 28,
            IsAttack       = false,
        };
        prop.SetUniformOutcome(in state);
        into.Add(prop);
    }

    private void ProposePursuit(BotContext ctx, List<TacticProposal> into)
    {
        var v = ctx.View;
        float sc = _pursuit.Score(v);
        if (sc <= 0f) return;

        var state = new TacticalState
        {
            Advantage      = ctx.Advantage,
            SelfSpaceValue = 0.45f,
            CenterControl  = 0.35f,
            UrgencyBonus   = 0.55f,
        };
        var prop = new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "Pursuit",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _pursuitExec,
            CooldownFrames = _pursuit.Cooldown,
            IsAttack       = false,
        };
        prop.SetUniformOutcome(in state);
        into.Add(prop);
    }

    private void ProposeAvalanche(BotContext ctx, float oppVoidDanger, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        float sc = _avalanche.Score(v);
        if (sc <= 0f) return;

        bool edgePlay = s.TargetOffStage || s.TargetPinned || oppVoidDanger > 0.40f || sc >= 1.54f;
        float dealt   = sc >= 1.70f ? 1.18f : sc >= 1.52f ? 0.96f : 0.72f;
        float oppRim  = s.TargetOffStage ? 1.0f : MathF.Max(oppVoidDanger, s.TargetPinned ? 0.90f : 0.25f);
        float wallPin = sc >= 1.66f && !s.OnVoidStage ? 0.85f : 0.30f;

        var baseS = new TacticalState
        {
            Advantage         = ctx.Advantage,
            OppRimDanger      = oppRim,
            WallSlamPotential = wallPin,
            MeterSpent        = 0.30f,
            BreaksGuard       = true,
            UrgencyBonus      = (s.TargetOffStage || s.TargetPinned) ? 0.78f : (edgePlay ? 0.45f : 0f),
        };

        var grd = baseS;
        grd.ExpectedDealt   = dealt + 0.20f;
        grd.ExposurePenalty = 0.12f;

        var bck = baseS;
        bck.ExpectedDealt   = dealt + 0.12f;
        bck.ExposurePenalty = 0.12f;

        var jmp = baseS;
        jmp.ExpectedDealt   = edgePlay ? dealt * 0.88f : dealt * 0.48f;
        jmp.ExposurePenalty = 0.18f;

        var rush = baseS;
        rush.ExpectedDealt   = dealt * 0.58f;
        rush.ExpectedTaken   = MathF.Abs(v.Dx) < 95f ? 0.32f : 0.10f;
        rush.ExposurePenalty = 0.26f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "AvalancheEdgePush",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _avalancheExec,
            CooldownFrames = edgePlay ? 55 : 105,
            IsAttack       = true,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeThornBreach(BotContext ctx, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        // Never plant a thorn in active close-range combat or under incoming projectile fire!
        if (s.IncomingProj != null || s.TargetAttacking || s.Action == nameof(BlockGrabAction)) return;
        if (MathF.Abs(v.Dx) < 95f && MathF.Abs(v.Dy) < 40f && v.LineOfSight()) return;
        float sc = _thornBreach.Score(v);
        if (sc < 1.45f) return;

        bool voidBridge = sc >= 1.64f;
        var state = new TacticalState
        {
            Advantage      = ctx.Advantage,
            OppRimDanger   = voidBridge ? 0.90f : 0f,
            OppMobilityCut = 0.25f,
            MeterSpent     = 0.32f,
            UrgencyBonus   = voidBridge ? 0.65f : 0.35f,
        };
        var prop = new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "ThornRotBreach",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _thornBreachExec,
            CooldownFrames = 140,
            IsAttack       = false,
        };
        prop.SetUniformOutcome(in state);
        into.Add(prop);
    }

    private void ProposeBreach(BotContext ctx, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        // Don't stop to dig a block right in melee/stab range while opponent is attacking or rushing.
        if (MathF.Abs(v.Dx) < 85f && MathF.Abs(v.Dy) < 28f && (s.TargetAttacking || s.Closing(v) > 20f)) return;
        // Never knock off our own still-rooting thorn before it finishes rooting!
        var hit = v.FirstSolidAlong(v.Me, v.TargetPos);
        if (hit.HasValue)
        {
            var c = BotView.Cell(hit.Value);
            if (!v.Sim.Chunks.Rot.Has(c.X, c.Y) && ThornRotBreachManeuver.HasOwnRootingThornNear(v, c, 2, 2))
                return;
        }

        float sc = _breach.Score(v);
        if (sc <= 0f) return;

        var state = new TacticalState
        {
            Advantage    = ctx.Advantage,
            SelfMobility = 0.40f,
            UrgencyBonus = 0.46f,
        };
        var prop = new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "Breach",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _breachExec,
            CooldownFrames = _breach.Cooldown,
            IsAttack       = false,
        };
        prop.SetUniformOutcome(in state);
        into.Add(prop);
    }

    private void ProposeWallClimb(BotContext ctx, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        // Never wall-climb craters/steps on void decks (NavMoveExecutor hops 2-tile lips cleanly);
        // reserve WallClimb strictly for genuine tall non-void cliffs (e.g. 5-block walls).
        if (VoidGuard.Active(v)) return;
        if (v.LineOfSight() && v.Dy > -48f) return;
        if (s.IncomingProj != null || s.TargetAttacking || s.Action == nameof(BlockGrabAction)) return;
        if (MathF.Abs(v.Dx) < 58f && v.Dy > -36f) return;
        float sc = _wallClimb.Score(v);
        if (sc <= 0f) return;

        var state = new TacticalState
        {
            Advantage       = ctx.Advantage,
            SelfMobility    = 0.42f,
            HeightAdvantage = 0.35f,
            UrgencyBonus    = 0.48f,
        };
        var prop = new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "WallClimb",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _wallClimbExec,
            CooldownFrames = 48,
            IsAttack       = false,
        };
        prop.SetUniformOutcome(in state);
        into.Add(prop);
    }

    private static float LaunchPotential(in LaunchOutcome o)
    {
        float p = 0f;
        if (o.VoidRingOut) p += 1.0f;
        if (o.WallSlam)    p += 0.78f;
        if (o.SpikeHit)    p += 0.45f;
        return Math.Clamp(p, 0f, 1.0f);
    }

    private sealed class DashEngageExecutor : IExecutor
    {
        public string Name => "DashEngage";
        public bool IsAttack => false;
        public bool CompletedSuccessfully { get; private set; }
        private int _t;
        private int _dir;

        public void Begin(BotContext ctx)
        {
            _t = 0;
            _dir = ctx.View.Toward;
            CompletedSuccessfully = false;
        }

        public bool Step(BotContext ctx, ref PlayerInput input)
        {
            var v = ctx.View;
            var c = v.Self.Combat;
            if (c.HitstunActive || c.StunActive || c.GrabbedActive) return false;
            _t++;
            BotInput.Move(ref input, _dir);
            input.MouseWorldPosition = v.Me + new Vector2(100f * _dir, -27f);
            if (_t == 1)
            {
                input.Shift = true;
                input.Space = true;
                return true;
            }
            if (_t == 2)
            {
                input.Shift = true;
                CompletedSuccessfully = true;
                return false;
            }
            return false;
        }

        public void Abort(BotContext ctx, ref PlayerInput input)
        {
            CompletedSuccessfully = false;
        }
    }
}
