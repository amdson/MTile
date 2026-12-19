using System;
using Microsoft.Xna.Framework;

namespace MTile;

public enum PointRole { Plant, Swing, Pin }

// Who requested a target, and which of its commitments the target belonged to.
// Source names the behaviour ("gait", a grip's key, "host"). Generation changes when
// that behaviour is admitted or entered anew. Revision changes when it commits to a
// different target within one activation, such as a new swing or a replanned landing.
// Epoch changes when the whole character's history stops being continuous.
public readonly record struct ObservationId(string Source, int Generation, int Revision, int Epoch)
{
    // True when a reading taken under `this` still describes the request `now`.
    public bool Continues(in ObservationId now)
        => Generation == now.Generation && Revision == now.Revision && Epoch == now.Epoch
           && string.Equals(Source, now.Source, StringComparison.Ordinal);
}

// Immutable measurement of one point objective at the accepted solution.
// Positions and Error use world pixels. Stress is half the cost gradient with
// respect to Realized. It points toward where moving Requested would reduce
// cost. It is a penalty signal, not a physical force or permission to release.
public readonly record struct PointObservation(
    PointRole Role, int Bone, Vector2 Requested, Vector2 Realized, float WeightPerPixelSquared,
    ObservationId Id = default)
{
    public Vector2 Error => Realized - Requested;
    public Vector2 Stress => WeightPerPixelSquared * Error;
    public float Cost => WeightPerPixelSquared * Error.LengthSquared();
}

public readonly record struct JointObservation(float Correction, float LowerBound, float UpperBound)
{
    public float Remaining => MathF.Min(Correction - LowerBound, UpperBound - Correction);
}

public sealed partial class CharacterAnimator
{
    private readonly PointObservation[] _points;
    private int _pointCount;

    // Read after Update, valid until the next Update. Copy any values a clip
    // wants next tick. Lazy so uninterested hosts pay no additional FK pass.
    public ReadOnlySpan<PointObservation> PointObservations
    {
        get
        {
            if (!_haveCorr) return ReadOnlySpan<PointObservation>.Empty;
            if (_pointCount < 0) MeasurePoints();
            return _points.AsSpan(0, _pointCount);
        }
    }

    private void MeasurePoints()
    {
        _pointCount = 0;
        var p = _problem;
        if (p.Contacts.Count + p.Swings.Count + p.Pins.Count == 0) return;

        // A rejected trial may have left scratch at a different pose. Evaluate
        // the accepted state, before presentation drivers, with d added once.
        SolveForward.Run(p, _solveVars.AsSpan(0, p.Vars), _eval);
        var offset = new Vector2(_solveVars[IdxDx], _solveVars[IdxDy]);
        // Plants survive a clip change through a transfer, so they follow the gait's
        // activation alone. A swing is also tied to the landing it was planned for.
        foreach (var c in p.Contacts)
            Record(PointRole.Plant, c.Bone, c.Target, p.Cfg.TierContact * c.Weight,
                   new ObservationId(GaitSource, _gait.Activation, 0, ObservationEpoch));
        foreach (var c in p.Swings)
            Record(PointRole.Swing, c.Bone, c.Target, p.Cfg.TierContact * MathF.Max(0, p.Cfg.SwingTargetShare),
                   new ObservationId(GaitSource, _gait.Activation, SwingSerial(c.Bone), ObservationEpoch));
        for (int i = 0; i < p.Pins.Count; i++)
        {
            var (key, generation) = _frame.PinSource(i);
            Record(PointRole.Pin, p.Pins[i].Bone, p.Pins[i].Target, p.Cfg.TierHard,
                   new ObservationId(key, generation, 0, ObservationEpoch));
        }

        void Record(PointRole role, int bone, Vector2 target, float weight, ObservationId id)
        {
            float scale = MathF.Sqrt(weight) * p.InvCharLen;
            var tip = _eval.Pose.WorldOf(bone).Translation + offset;
            _points[_pointCount++] = new PointObservation(role, bone, target, tip, scale * scale, id);
        }
    }

    public const string GaitSource = "gait";

    // Bumped at the start of a tick whose input cannot continue the last one: a long
    // gap, a turn, or a body that moved much farther than its velocity explains.
    public int ObservationEpoch { get; private set; }

    // The identity the gait's request for this foot has NOW. Compare it with a stored
    // reading's Id before using that reading: a mismatch means a handoff or a replan.
    public ObservationId GaitRequestId(int bone, bool swing)
        => new(GaitSource, _gait.Activation, swing ? SwingSerial(bone) : 0, ObservationEpoch);

    private int SwingSerial(int bone)
    {
        var planner = _gait.Planner;
        for (int i = 0; i < planner.FeetCount; i++)
            if (planner.Plans[i].Bone == bone) return planner.Plans[i].Serial;
        return 0;
    }

    private const float ObservationGapSeconds = .04f;
    private void DetectDiscontinuity(in CharacterAnimSample s)
    {
        bool cut = !_history.HasPrev || s.Dt > ObservationGapSeconds || _displayFacing != _prevDisplayFacing;
        if (!cut)
        {
            // One body length beyond what either tick's velocity predicts.
            var moved = s.Position - _history.Prev.Position;
            float expected = MathF.Max(s.Velocity.Length(), _history.Prev.Velocity.Length()) * s.Dt;
            cut = moved.Length() > expected + 1f / _invCharLen;
        }
        if (cut) ObservationEpoch++;
    }

    // Correction and effective LM bounds, in radians. Includes the correction
    // cap and anatomical limits. A saturated joint may coexist with a tiny miss.
    public bool TryGetJointObservation(int bone, out JointObservation joint)
    {
        joint = default;
        if (!_haveCorr || (uint)bone >= (uint)_skeleton.Count) return false;
        int v = IdxTheta0 + bone;
        joint = new JointObservation(_solveVars[v], _solveLo[v], _solveHi[v]);
        return true;
    }
}
