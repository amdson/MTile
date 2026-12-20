using System;
using System.Collections.Generic;
using MTile.Net;

namespace MTile.Net.Tactical;

// Wraps proven defensive / reactive maneuvers into TacticalBrain proposals.
// High-urgency interrupts run on ResourceChannel.Reflex with strict preemption tiers;
// non-urgent utility clears (FoamClear, PlantBury, spitter CoverWall, read Parry) run on Act/ActAndMove.
public sealed class DefenseProposer : IProposer
{
    public string Name => "Defense";

    public ApexParry     ParryManeuver     => _parry;
    public ApexClodDodge ClodDodgeManeuver => _clodDodge;

    private readonly EscapeGrabManeuver _escapeGrab;
    private readonly ApexSiegeDodge     _siegeDodge;
    private readonly ApexTntReact       _tntReact;
    private readonly ApexClodDodge      _clodDodge;
    private readonly ApexCoverWall      _coverWall;
    private readonly ApexParry          _parry;
    private readonly ApexFoamClear      _foamClear;
    private readonly ApexPlantBury      _plantBury;

    private readonly ManeuverExecutor _escapeGrabExec;
    private readonly ManeuverExecutor _siegeDodgeExec;
    private readonly ManeuverExecutor _tntReactExec;
    private readonly ManeuverExecutor _clodDodgeExec;
    private readonly ManeuverExecutor _coverWallExec;
    private readonly ManeuverExecutor   _parryExec;
    private readonly CrispParryExecutor _crispParryExec;
    private readonly GuardCounterExecutor _guardCounterExec;
    private readonly ManeuverExecutor   _foamClearExec;
    private readonly ManeuverExecutor _plantBuryExec;

    // Separate per-category guard timers (never let a melee/read cooldown lock out a projectile parry!).
    private int _nextProjGuardFrame;
    private int _nextMeleeGuardFrame;
    private int _nextReadGuardFrame;
    private bool _wasInGuard;
    private byte _lastParryKind; // 0 = none, 1 = proj, 2 = melee, 3 = read

    public DefenseProposer(ApexSense sense)
    {
        _escapeGrab = new EscapeGrabManeuver();
        _siegeDodge = new ApexSiegeDodge();
        _tntReact   = new ApexTntReact(sense);
        _clodDodge  = new ApexClodDodge(sense) { ParryCharged = true };
        _coverWall  = new ApexCoverWall(sense);
        _parry      = new ApexParry(sense) { TrackCore = true, ProjectileLead = 3.5f };
        _foamClear  = new ApexFoamClear(sense);
        _plantBury  = new ApexPlantBury(sense);

        _escapeGrabExec = new ManeuverExecutor(_escapeGrab, "EscapeGrab", isAttack: false);
        _siegeDodgeExec = new ManeuverExecutor(_siegeDodge, "SiegeDodge", isAttack: false);
        _tntReactExec   = new ManeuverExecutor(_tntReact,   "TntReact",   isAttack: false);
        _clodDodgeExec  = new ManeuverExecutor(_clodDodge,  "ClodDodge",  isAttack: false);
        _coverWallExec  = new ManeuverExecutor(_coverWall,  "CoverWall",  isAttack: false);
        _parryExec        = new ManeuverExecutor(_parry,      "Parry",      isAttack: false);
        _crispParryExec   = new CrispParryExecutor();
        _guardCounterExec = new GuardCounterExecutor();
        _foamClearExec    = new ManeuverExecutor(_foamClear,  "FoamClear",  isAttack: false);
        _plantBuryExec  = new ManeuverExecutor(_plantBury,  "PlantBury",  isAttack: false);
    }

    public void Reset()
    {
        _nextProjGuardFrame  = 0;
        _nextMeleeGuardFrame = 0;
        _nextReadGuardFrame  = 0;
        _wasInGuard          = false;
        _lastParryKind       = 0;
    }

    public void Propose(BotContext ctx, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        var c = v.Self.Combat;

        // Track actual GuardAction exits to stamp outcome-accurate per-category cooldowns.
        bool inGuard = v.Self.CurrentActionName == "GuardAction";
        if (_wasInGuard && !inGuard)
        {
            bool recentBlock = c.LastBlockFrame > 0 && v.SelfFrame - c.LastBlockFrame <= 6;
            bool recentParry = c.LastParryFrame > 0 && v.SelfFrame - c.LastParryFrame <= 6;
            if (_lastParryKind == 1)
                _nextProjGuardFrame = Math.Max(_nextProjGuardFrame, v.Frame + 2);
            else if (_lastParryKind == 2)
                _nextMeleeGuardFrame = Math.Max(_nextMeleeGuardFrame, v.Frame + (recentBlock || recentParry ? 4 : 8));
            else if (_lastParryKind == 3)
                _nextReadGuardFrame = Math.Max(_nextReadGuardFrame, v.Frame + (recentBlock || recentParry ? 8 : 22));
            _lastParryKind = 0;
        }
        _wasInGuard = inGuard;

        // 1. EscapeGrab: highest-priority reflex while held.
        float esc = _escapeGrab.Score(v);
        if (esc > 0f)
        {
            EmitDefensive(into, "EscapeGrab", ResourceChannel.Reflex, _escapeGrabExec,
                preempt: 5.0f, urgency: 5.0f, cooldown: 0, isAttack: false, ctx.Advantage);
            return; // Nothing else is legal while grabbed.
        }

        // 2. SiegeDodge: exit firing SiegePod blast/lance immediately.
        float siege = _siegeDodge.Score(v);
        if (siege > 0f)
        {
            EmitDefensive(into, "SiegeDodge", ResourceChannel.Reflex, _siegeDodgeExec,
                preempt: 4.5f, urgency: 4.5f, cooldown: 0, isAttack: false, ctx.Advantage);
        }

        // 3. TntReact: urgent blast evade (Reflex) or tactical bat-away (ActAndMove).
        float tnt = _tntReact.Score(v);
        if (tnt >= 2.2f)
        {
            EmitDefensive(into, "TntReact", ResourceChannel.Reflex, _tntReactExec,
                preempt: 4.0f, urgency: 4.0f, cooldown: 0, isAttack: false, ctx.Advantage);
        }
        else if (tnt > 0f)
        {
            EmitDefensive(into, "TntReact", ResourceChannel.ActAndMove, _tntReactExec,
                preempt: 0f, urgency: 0.92f, cooldown: 26, isAttack: true, ctx.Advantage);
        }

        // 4. ClodDodge: ONLY when airborne or guard cannot parry (grounded parries win free GuardCharged counters!).
        bool canGroundParry = v.Grounded && !c.GuardBroken && !c.GuardOnCooldown(v.SelfFrame)
                           && ctx.Scheduler.CanGuard(v.Frame);
        if (!canGroundParry)
        {
            float clodDodge = _clodDodge.Score(v);
            if (clodDodge > 0f)
            {
                EmitDefensive(into, "ClodDodge", ResourceChannel.Reflex, _clodDodgeExec,
                    preempt: 3.5f, urgency: 3.5f, cooldown: _clodDodge.Cooldown, isAttack: false, ctx.Advantage);
            }
        }

        // 5. CoverWall: crystal-wave emergency kerb (Reflex) or spitter LoS blocker (ActAndMove).
        float cover = _coverWall.Score(v);
        if (cover >= 1.7f)
        {
            EmitDefensive(into, "CoverWall", ResourceChannel.Reflex, _coverWallExec,
                preempt: 3.0f, urgency: 3.0f, cooldown: _coverWall.Cooldown, isAttack: false, ctx.Advantage);
        }
        else if (cover > 0f)
        {
            EmitDefensive(into, "CoverWall", ResourceChannel.ActAndMove, _coverWallExec,
                preempt: 0f, urgency: 0.62f, cooldown: _coverWall.Cooldown, isAttack: false, ctx.Advantage);
        }

        // 6. Proven ApexParry (TrackCore = true, ProjectileLead = 3.5f) + single-click GuardRetaliate:
        //    * Banked GuardCharged counter fires on a SINGLE fresh LeftClick (preempt 3.7f > all guards).
        //    * Projectile Parry runs at preempt 3.6f > ClodDodge (3.5f) so grounded clods become free counters!
        //    * Anti-grab discipline: never emit speculative read-guards inside an actionable opponent's grab envelope.
        if (c.GuardCharged && v.Dist <= 64f && v.LineOfSight()
            && ctx.Scheduler.CanPressFresh(ButtonMask.LeftClick, v.Frame))
        {
            _lastParryKind = 2;
            EmitDefensive(into, "Parry", ResourceChannel.Reflex, _guardCounterExec,
                preempt: 3.7f, urgency: 3.7f, cooldown: 0, isAttack: true, ctx.Advantage);
        }
        else
        {
            float parry = _parry.Score(v);
            if (parry > 0f && ctx.Scheduler.CanGuard(v.Frame) && s.Action != nameof(GrabAction))
            {
                var cond     = v.Self.Abilities.Condition;
                bool inCombo = cond.Slash2Ready || cond.Slash3Ready;
                bool isProj  = s.IncomingProj != null && s.ProjEtaFrames <= _parry.ProjectileLead;
                bool isMelee = !isProj && (s.TargetAttacking || s.TargetDashing);
                bool isRead  = !isProj && !isMelee;

                bool inGrabDanger = isRead && MathF.Abs(v.Dx) <= 64f && !s.TargetRecovering && !s.TargetHelpless;

                if (isProj && v.Frame >= _nextProjGuardFrame)
                {
                    _lastParryKind = 1;
                    EmitDefensive(into, "Parry", ResourceChannel.Reflex, _parryExec,
                        preempt: 3.6f, urgency: 3.6f, cooldown: 0, isAttack: false, ctx.Advantage);
                }
                else if (isMelee && parry >= 1.85f && !inCombo
                         && s.ActionAge < (s.Action == nameof(StabAction) ? 9 : 5)
                         && v.Frame >= _nextMeleeGuardFrame)
                {
                    _lastParryKind = 2;
                    EmitDefensive(into, "Parry", ResourceChannel.Reflex, _parryExec,
                        preempt: 2.3f, urgency: 2.3f, cooldown: 0, isAttack: false, ctx.Advantage);
                }
            }
        }

        // 7. FoamClear: clear hostile spikes underfoot (high urgency) or ahead (Act) — never when opponent is in melee!
        float foam = _foamClear.Score(v);
        if (foam > 0f && (MathF.Abs(v.Dx) >= 64f || s.TargetHelpless))
        {
            float urgency = foam >= 1.7f ? 1.15f : 0.55f;
            EmitDefensive(into, "FoamClear", ResourceChannel.ActAndMove, _foamClearExec,
                preempt: 0f, urgency: urgency, cooldown: _foamClear.Cooldown, isAttack: false, ctx.Advantage,
                meterSpent: 0.08f);
        }

        // 8. PlantBury: bury opposing Spitter/Snapper/SiegePod in reach (Act).
        float bury = _plantBury.Score(v);
        if (bury > 0f)
        {
            EmitDefensive(into, "PlantBury", ResourceChannel.Act, _plantBuryExec,
                preempt: 0f, urgency: 0.72f, cooldown: _plantBury.Cooldown, isAttack: false, ctx.Advantage,
                meterSpent: 0.12f);
        }
    }

    private void EmitDefensive(
        List<TacticProposal> into,
        string tag,
        ResourceChannel channel,
        IExecutor exec,
        float preempt,
        float urgency,
        int cooldown,
        bool isAttack,
        float advantage,
        float meterSpent = 0f)
    {
        var state = new TacticalState
        {
            Advantage    = advantage,
            IsDefensive  = true,
            UrgencyBonus = urgency,
            MeterSpent   = meterSpent,
        };
        var prop = new TacticProposal
        {
            ProposerName     = Name,
            Tag              = tag,
            Channel          = channel,
            Executor         = exec,
            CooldownFrames   = cooldown,
            IsAttack         = isAttack,
            PreemptThreshold = preempt,
        };
        prop.SetUniformOutcome(in state);
        into.Add(prop);
    }

    private sealed class CrispParryExecutor : IExecutor
    {
        public string Name => "Parry";
        public bool IsAttack => false;
        public bool CompletedSuccessfully { get; private set; }

        private Microsoft.Xna.Framework.Vector2 _pendingAim;
        private int  _pendingHoldFrames;
        private bool _pendingIsProj;

        private Microsoft.Xna.Framework.Vector2 _aim;
        private int  _holdFrames;
        private bool _isProj;
        private int  _t;

        public void Configure(Microsoft.Xna.Framework.Vector2 aim, int holdFrames, bool isProj)
        {
            _pendingAim        = aim;
            _pendingHoldFrames = holdFrames;
            _pendingIsProj     = isProj;
        }

        public void Begin(BotContext ctx)
        {
            _aim        = _pendingAim;
            _holdFrames = _pendingHoldFrames;
            _isProj     = _pendingIsProj;
            _t = 0;
            CompletedSuccessfully = false;
        }

        public bool Step(BotContext ctx, ref PlayerInput input)
        {
            var v = ctx.View;
            var s = ctx.Sense;
            var c = v.Self.Combat;

            if (!v.Grounded || c.GuardBroken || c.GuardCharged || c.HitstunActive || c.GrabbedActive
                || s.Action == nameof(GrabAction)
                || (c.LastParryFrame > 0 && v.SelfFrame - c.LastParryFrame < 3))
            {
                CompletedSuccessfully = c.GuardCharged || (c.LastParryFrame > 0 && v.SelfFrame - c.LastParryFrame < 4);
                return false;
            }

            _t++;
            if (_t > _holdFrames)
            {
                CompletedSuccessfully = true;
                return false;
            }

            input.MouseWorldPosition = _aim;
            int turn = Math.Sign(_aim.X - v.Me.X);
            if (!c.GuardActive && turn != 0 && turn != v.Facing && (!_isProj || s.ProjEtaFrames > 1f))
                BotInput.Move(ref input, turn);
            else
                input.Shift = true;
            return true;
        }

        public void Abort(BotContext ctx, ref PlayerInput input)
        {
            input.Shift = false;
            CompletedSuccessfully = false;
        }
    }

    private sealed class GuardCounterExecutor : IExecutor
    {
        public string Name => "Parry";
        public bool IsAttack => true;
        public bool CompletedSuccessfully { get; private set; }
        private bool _pressed;

        public void Begin(BotContext ctx)
        {
            _pressed = false;
            CompletedSuccessfully = false;
        }

        public bool Step(BotContext ctx, ref PlayerInput input)
        {
            var v = ctx.View;
            BotInput.Move(ref input, v.Toward);
            input.MouseWorldPosition = ctx.Sense.Predicted(v, 3f);
            if (!_pressed)
            {
                input.LeftClick = true;
                _pressed = true;
                return true;
            }
            input.LeftClick = false;
            CompletedSuccessfully = true;
            return false;
        }

        public void Abort(BotContext ctx, ref PlayerInput input)
        {
            input.LeftClick = false;
            CompletedSuccessfully = false;
        }
    }
}
