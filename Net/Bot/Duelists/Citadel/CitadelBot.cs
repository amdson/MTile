using System.Collections.Generic;

namespace MTile.Net;

// Citadel combines Rampart terrain control with Bulldog hit-confirmed melee.
public sealed class CitadelBot : FortBot
{
    public static readonly DuelBot Create = (self, seed) => new CitadelBot(seed, self);

    private readonly BulldogSense _melee = new();

    public CitadelBot(int seed = 1, int selfIndex = 0) : base(seed, selfIndex)
    {
        _melee.Mix = Rng.NextDouble();
        SetManeuvers(new List<BotManeuver>
        {
            new EscapeGrabManeuver(),
            new RampartGuard(),
            new PulseManeuver(),
            new BulldogBreaker(),
            new BulldogString(_melee),
            new BulldogStab(_melee),
            new BulldogGrab(_melee),
            new BulldogLowPoke(_melee),
            new BulldogPunish(_melee),
            new DownAirManeuver(),
            new WallClimbManeuver(),
            new EncloseManeuver(),
            new RampartCrystalWave(),
            new AvalancheCrushManeuver(),
            MakeFortWallUp(),
            new RampartSpikeMoat(Sense),
            new BackoffManeuver(),
            new BreachManeuver(),
        });
    }

    protected override void OnFinish() => _melee.Mix = Rng.NextDouble();

    protected override void OnPerceived(BotView v, DelayedPerception.Sample s)
    {
        _melee.TargetGrounded = s.Grounded;
        _melee.TargetHelpless = s.Helpless;
        _melee.TargetFacing   = s.Facing;
        _melee.TargetHp       = v.TargetHealth;
    }
}
