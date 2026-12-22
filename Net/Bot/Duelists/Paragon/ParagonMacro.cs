using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Back off with a stab already wound up. A held charge does 2.1 HP, goes through a shield and
// launches, and it can be carried while walking: whoever comes in to break up our heal walks
// onto it, and whoever stays out lets us finish. The plan decides when this is worth doing.
internal sealed class ParagonStandoff(ApexSense sense, ParagonPlan plan) : BotManeuver
{
    public bool Enabled = true;
    public int  Fired, Held;
    private int _age;
    private int _cooldown = 20;
    public override int  Cooldown       => _cooldown;
    public override bool IsAttack       => true;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!Enabled || plan.Now != ParagonPlan.Goal.Heal || !v.Grounded || v.Previous.LeftClick
            || v.Previous.RightClick || v.Self.Combat.GuardCharged || !ApexSense.CanAttack(v, 0)) return 0f;
        float gap = sense.PredictedGap(v, 6f);
        if (gap is < 88f or > 280f || MathF.Abs(v.Dy) > 60f || !v.LineOfSight()) return 0f;
        if (sense.IncomingProj != null || sense.TargetRanged) return 0f;
        return 1.8f;
    }

    public override void Begin(BotView v) { _age = 0; _cooldown = 20; Held++; }

    // Shift with the release cancels the stab (StabAction declines under Shift).
    public override void Abort(BotView v, ref PlayerInput input) { input.LeftClick = false; input.Shift = true; }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        var lead = sense.Predicted(v, 11f) - v.Me;
        var dir  = Vector2.Normalize(new Vector2(v.Toward, Math.Clamp(lead.Y / MathF.Max(30f, MathF.Abs(lead.X)), -0.35f, 0.25f)));
        input.MouseWorldPosition = _age == 0 ? v.Me : v.Me + dir * StabGesture.SwipePx;
        bool ready = _age++ >= StabGesture.HoldFrames;
        float reach = MathF.Abs(lead.X);

        if (ready && reach <= 80f && MathF.Abs(lead.Y) < 28f)
        {
            Fired++;
            _cooldown = 30;
            input.LeftClick = false;
            return false;
        }
        // Healed, or nobody is coming: put it away.
        if (ready && (plan.Now != ParagonPlan.Goal.Heal || reach > 300f || _age > 260)) { Abort(v, ref input); return false; }
        input.LeftClick = true;
        bool room = sense.MyBack > 6f * Chunk.TileSize && !sense.WallBehind(v);
        if (reach < 170f && room) BotInput.Move(ref input, -v.Toward);
        else if (v.Facing != v.Toward) BotInput.Move(ref input, v.Toward);
        return true;
    }
}

// A perfect parry leaves the attacker unable to act for 45 frames (CombatState.ParriedRecoverySeconds):
// long enough for a stab, not just the counter slash.
internal sealed class ParagonParryStab(ApexSense sense) : BotManeuver
{
    public bool Enabled = true;
    public int  Fired;
    private int _i;
    public override int  Cooldown       => 10;
    public override bool IsAttack       => true;
    public override bool OwnsLocomotion => true;

    private static int SinceParry(BotView v)
        => v.Self.Combat.LastParryFrame > 0 ? v.SelfFrame - v.Self.Combat.LastParryFrame : int.MaxValue;

    public override float Score(BotView v)
    {
        if (!Enabled || !v.Grounded || v.Previous.LeftClick || SinceParry(v) > 14 || sense.IncomingProj != null) return 0f;
        if (v.Self.CurrentActionName is not ("NullAction" or "RecoveryAction" or "GuardAction")) return 0f;
        float gap = MathF.Abs(v.Dx);
        return gap is > 18f and < 84f && MathF.Abs(v.Dy) < 26f && v.LineOfSight() ? 2.4f : 0f;
    }

    public override void Begin(BotView v) { _i = 0; Fired++; }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (v.Facing != v.Toward || MathF.Abs(v.Dx) > 62f) BotInput.Move(ref input, v.Toward);
        var aim = sense.Predicted(v, 6f) - v.Me;
        var dir = Vector2.Normalize(new Vector2(v.Toward, Math.Clamp(aim.Y / MathF.Max(30f, MathF.Abs(aim.X)), -0.35f, 0.25f)));
        return !StabGesture.Drive(v, ref input, _i++, dir);
    }
}
