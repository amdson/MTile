using System;
using MTile.Net;

namespace MTile.Net.Tactical;

// Clean adapter wrapping any existing BotManeuver into IExecutor so battle-tested 60 Hz scripts
// (ApexParry, ApexClodThrow, ApexGrab, ApexCrouchSlash, ApexStab, EscapeGrabManeuver, etc.)
// plug into TacticalBrain with zero script duplication.
public sealed class ManeuverExecutor : IExecutor
{
    public BotManeuver Maneuver { get; }
    public string Name { get; }
    public bool IsAttack => _isAttackOverride ?? Maneuver.IsAttack;
    public bool CompletedSuccessfully { get; private set; }

    public int DefaultCooldown => Maneuver.Cooldown;
    public bool OwnsLocomotion => Maneuver.OwnsLocomotion || Maneuver.Move.SuspendsStance;

    private readonly bool? _isAttackOverride;
    private readonly int   _maxFrames;
    private readonly Func<BotContext, bool> _abortIf;
    private int _frames;

    public ManeuverExecutor(
        BotManeuver maneuver,
        string name = null,
        bool? isAttack = null,
        int maxFrames = 0,
        Func<BotContext, bool> abortIf = null)
    {
        Maneuver          = maneuver ?? throw new ArgumentNullException(nameof(maneuver));
        Name              = string.IsNullOrEmpty(name) ? maneuver.Name : name;
        _isAttackOverride = isAttack;
        _maxFrames        = maxFrames;
        _abortIf          = abortIf;
    }

    public float Score(BotContext ctx) => Maneuver.Score(ctx.View);

    public void Begin(BotContext ctx)
    {
        _frames = 0;
        CompletedSuccessfully = false;
        Maneuver.Begin(ctx.View);
    }

    public bool Step(BotContext ctx, ref PlayerInput input)
    {
        _frames++;
        if ((_maxFrames > 0 && _frames > _maxFrames) || (_abortIf != null && _abortIf(ctx)))
        {
            Maneuver.Abort(ctx.View, ref input);
            CompletedSuccessfully = false;
            return false;
        }
        bool running = Maneuver.Step(ctx.View, ref input);
        if (!running)
            CompletedSuccessfully = true;
        return running;
    }

    public void Abort(BotContext ctx, ref PlayerInput input)
    {
        CompletedSuccessfully = false;
        Maneuver.Abort(ctx.View, ref input);
    }
}
