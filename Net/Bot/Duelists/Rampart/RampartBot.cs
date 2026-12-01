using System.Collections.Generic;

namespace MTile.Net;

// Rampart: a terrain zoner / fortress duelist (README.md alongside).
public sealed class RampartBot : FortBot
{
    public static readonly DuelBot Create = (self, seed) => new RampartBot(seed, self);

    public RampartBot(int seed = 1, int selfIndex = 0) : base(seed, selfIndex)
    {
        SetManeuvers(new List<BotManeuver>
        {
            new EscapeGrabManeuver(),
            new RampartGuard(),
            new PulseManeuver(),
            new SlashManeuver(),
            new StabManeuver(),
            new EncloseManeuver(),
            new RampartCrystalWave(),
            new AvalancheCrushManeuver(),
            MakeFortWallUp(),
            new RampartSpikeMoat(Sense),
            new BackoffManeuver(),
            new BreachManeuver(),
        });
    }
}
