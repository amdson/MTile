using Microsoft.Xna.Framework;

namespace MTile;

// Tutorial gating (Plans/TUTORIAL_PLAN.md §3). Props talk through CHANNELS: a small int
// the stage hands to a source (crystal, plate, dummy, pod group) and to the door it opens.
//
// There is no signal table. A consumer asks TutorialSignals.Active(spawner, channel),
// which scans the live entities for sources on that channel — stateless, so there is
// nothing to snapshot and a rollback cannot desynchronise it. A source may be momentary
// (a plate) because the consumer latches: a door that has opened stays open.
public interface ISignalSource
{
    int  SignalChannel { get; }
    // True on every frame this source considers itself satisfied.
    bool SignalActive  { get; }
}

public static class TutorialSignals
{
    public const int NoChannel = 0;

    // A channel is active when it has at least one source and EVERY source on it is
    // active this frame — so several crystals on one channel mean "all of them".
    public static bool Active(IEntitySpawner spawner, int channel)
    {
        if (spawner == null || channel == NoChannel) return false;
        bool any = false;
        foreach (var e in spawner.LiveEntities)
        {
            if (e is not ISignalSource s || s.SignalChannel != channel) continue;
            if (!s.SignalActive) return false;
            any = true;
        }
        return any;
    }
}

// The rollback block every tutorial prop writes into EntityData.Tutorial. Generic slots:
// each prop class documents what it keeps where. Value fields only.
public struct TutorialData
{
    public int     Channel;   // signal channel this prop sources or consumes
    public int     Group;     // secondary id (pod group, variant index)
    public int     I0, I1, I2;
    public float   F0, F1, F2;
    public bool    B0, B1;
    public Point   Cell;      // anchor tile (door origin, plate cell)
    public Point   Size;      // extent in tiles (door w x h)
    public Vector2 Home;      // spawn / return point
    public string  Text;      // immutable construction input (StagePortal: destination stage)
}
