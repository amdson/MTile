using System;

namespace MTile.Net;

// Each tap is a separate choice. The player's combo flags open follow-ups
// through recovery, so only keep swinging when the next hit can still reach.
internal sealed class PivotSlash(ApexSense sense) : BotManeuver
{
    public bool Enabled = true;
    public int Taps, Connected, Finishers;
    private bool _countHit, _release;
    private int _tapFrame = -100;
    private string _last;

    public override bool IsAttack => true;
    public override int Cooldown => 6;
    public override bool OwnsLocomotion => true;
    public override void Begin(BotView v) => _release = false;

    public void Observe(BotView v)
    {
        string action = v.Self.CurrentActionName;
        if (action != _last)
        {
            _last = action;
            // Breach and escape taps can also produce standing swings.
            _countHit = v.Frame - _tapFrame <= 12 &&
                action is nameof(GroundSlash1) or nameof(GroundSlash2) or nameof(GroundSlash3);
            if (_countHit)
            {
                _tapFrame = -100;
                if (action == nameof(GroundSlash3)) Finishers++;
            }
        }
        if (_countHit && v.Self.CurrentActionVars.AttackConnected)
        {
            _countHit = false;
            Connected++;
        }
    }

    public override float Score(BotView v)
    {
        if (!Enabled || !v.Grounded || v.Self.Combat.BlocksAttack || v.Self.Combat.HitstopActive
            || v.Self.Combat.HitstunActive || v.Self.Combat.StunActive || v.Previous.LeftClick
            || v.Self.CurrentActionName is not ("NullAction" or "RecoveryAction")) return 0f;
        var c = v.Self.Abilities.Condition;
        bool chain = c.Slash2Ready || c.Slash3Ready;
        if (chain ? c.ComboGapExpireFrame > v.SelfFrame + 3 : !ApexSense.CanAttack(v)) return 0f;
        var d = sense.Predicted(v, 5) - v.Me;
        float reach = c.Slash3Ready ? 65f : c.Slash2Ready ? 53f : 46f;
        if (MathF.Abs(d.X) > reach || MathF.Abs(d.Y) > 26f || !v.LineOfSight()) return 0f;
        if (sense.TargetGuarding) return 0f;
        return chain ? 1.94f : 1.72f;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        input.MouseWorldPosition = sense.Predicted(v, 4);
        // Click is decoded on release. Keep this frame too, or the grab
        // script can turn the second half of a click into a guard.
        input.LeftClick = !_release;
        if (MathF.Abs(v.Dx) > 20f || v.Facing != v.Toward) BotInput.Move(ref input, v.Toward);
        if (_release) return false;
        _tapFrame = v.Frame;
        Taps++;
        _release = true;
        return true;
    }
}
