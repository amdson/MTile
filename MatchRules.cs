using System;
using MTile.Net;

namespace MTile;

// Quick-match scoring (Plans/QUICK_MATCH_PLAN.md §1, §4). Rules are fixed for a sim's
// life: set Simulation.Rules once, before the first Step. 0 turns that limit off.
public readonly record struct MatchRules(int KosToWin, int FrameLimit)
{
    public static MatchRules None => default;
    // First to 3 KOs, 5 minutes at 60 steps/s, then a draw whatever the score.
    public static MatchRules Duel => new(3, 5 * 60 * 60);
    public bool Active => KosToWin > 0 || FrameLimit > 0;
}

public enum MatchResult { Running, P1Win, P2Win, Draw }

// What the host page reads (Game1.Match). Frame numbering:
//   EndFrame is Simulation.Frame right AFTER the deciding Step (= the number of Steps
//   taken). RollbackSession numbers a step by the frame it STARTS from, so the deciding
//   step is session frame EndFrame - 1, and EndChecksum is the session checksum recorded
//   for that frame (the state with Simulation.Frame == EndFrame).
// SecondsLeft is -1 when the rules have no FrameLimit, and stops counting once the match
// is over. Final = the end frame is confirmed and can no longer roll back. Verified =
// the peer's checksum agreed at or after the end frame and no desync was seen. Offline,
// Final and Verified are true as soon as the match ends.
public readonly record struct MatchView(bool Active, int KosP1, int KosP2, int SecondsLeft, MatchResult Result,
                                        int EndFrame, bool Final, bool Verified, ulong EndChecksum);

// Derives a MatchView from a sim (and its rollback session when networked), latching the
// end checksum while it is still in the session's 60-frame ring. Call Update after every
// step (and after ProcessInbox); View is cheap to read any time.
public sealed class MatchTracker
{
    private readonly Simulation      _sim;
    private readonly RollbackSession _session;   // null offline
    private bool  _latched;
    private ulong _endChecksum;

    public MatchTracker(Simulation sim, RollbackSession session = null)
    {
        _sim     = sim ?? throw new ArgumentNullException(nameof(sim));
        _session = session;
    }

    public bool Active => _sim.MatchActive;

    public void Update()
    {
        if (!Active) return;
        if (_session == null)
        {
            // Offline: no rollback, but the dev recorder can restore an earlier state.
            if (_sim.Result == MatchResult.Running) { _latched = false; return; }
            if (!_latched) { _endChecksum = _sim.Checksum(); _latched = true; }
            return;
        }
        if (_latched || !Confirmed) return;
        // Frames at or below ConfirmedFrame never roll back again, so this value is final
        // on both peers. The ring holds it: the stall gate keeps Frame within a few steps
        // of ConfirmedThrough, far inside RollbackSession.BufferLen.
        if (_session.TryGetChecksum(_sim.MatchEndFrame - 1, out var cs))
        {
            _endChecksum = cs;
            _latched = true;
        }
    }

    private bool Confirmed => _sim.Result != MatchResult.Running
                           && _session.ConfirmedFrame >= _sim.MatchEndFrame - 1;

    public MatchView View
    {
        get
        {
            if (!Active) return default;
            var rules  = _sim.Rules;
            var result = _sim.Result;
            int end    = _sim.MatchEndFrame;
            int seconds = -1;
            if (rules.FrameLimit > 0)
            {
                int left = rules.FrameLimit - (result == MatchResult.Running ? _sim.Frame : end);
                seconds = Math.Max(0, (left + 59) / 60);
            }
            bool final, verified;
            if (_session == null)
                final = verified = result != MatchResult.Running && _latched;
            else
            {
                final    = _latched && Confirmed;
                verified = final && _session.DesyncCount == 0 && _session.LastVerifiedFrame >= end - 1;
            }
            return new MatchView(true, _sim.KosScored(0), _sim.KosScored(1), seconds, result,
                                 end, final, verified, final ? _endChecksum : 0UL);
        }
    }
}
