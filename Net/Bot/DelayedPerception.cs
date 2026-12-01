using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Fixed-length delayed-perception ring buffer shared by utility/controller bot brains
// (Brawler, Bulldog, FortBot / Rampart / Citadel / Vanguard, Camper). Records the live
// opponent each frame and populates BotView's stale Target* fields `reactionFrames` behind.
public sealed class DelayedPerception
{
    public struct Sample
    {
        public Vector2 Pos;
        public string  Action;
        public int     Facing;
        public bool    Grounded;
        public bool    Helpless;
        public bool    Grabbed;
    }

    private const int Ring = 32;
    private readonly Sample[] _ring = new Sample[Ring];
    private int _seen;

    public Sample RecordAndPopulate(BotView v, int reactionFrames, out Vector2 smoothVel)
    {
        var t = v.Target;
        var c = t.Combat;
        int w = _seen % Ring;
        _ring[w] = new Sample
        {
            Pos      = t.Body.Position,
            Action   = t.CurrentActionName,
            Facing   = t.Facing,
            Grounded = t.IsGrounded,
            Helpless = c.HitstunActive || c.StunActive || c.GrabbedActive,
            Grabbed  = c.GrabbedActive,
        };
        _seen++;

        int now = Idx(reactionFrames), before = Idx(reactionFrames + 1), far = Idx(reactionFrames + 6);
        var s = _ring[now];
        v.TargetPos      = s.Pos;
        v.TargetAction   = s.Action;
        v.TargetVel      = _seen > reactionFrames + 1 ? (s.Pos - _ring[before].Pos) / Simulation.FixedDt : Vector2.Zero;
        v.TargetGrounded = s.Grounded;
        v.TargetHelpless = s.Helpless;
        v.TargetGrabbed  = s.Grabbed;
        smoothVel        = _seen > reactionFrames + 6 ? (s.Pos - _ring[far].Pos) / (6 * Simulation.FixedDt) : Vector2.Zero;
        return s;
    }

    public Sample RecordAndPopulate(BotView v, int reactionFrames)
        => RecordAndPopulate(v, reactionFrames, out _);

    private int Idx(int lag)
    {
        lag = Math.Min(Math.Min(lag, Ring - 1), _seen - 1);
        return (_seen - 1 - lag) % Ring;
    }
}
