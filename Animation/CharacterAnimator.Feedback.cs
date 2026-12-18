using System;
using Microsoft.Xna.Framework;

namespace MTile;

public enum PointRole { Plant, Swing, Pin }

// Immutable measurement of one point objective at the accepted solution.
// Positions and Error use world pixels. Stress is half the cost gradient with
// respect to Realized. It points toward where moving Requested would reduce
// cost. It is a penalty signal, not a physical force or permission to release.
public readonly record struct PointObservation(
    PointRole Role, int Bone, Vector2 Requested, Vector2 Realized, float WeightPerPixelSquared)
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
        foreach (var c in p.Contacts)
            Record(PointRole.Plant, c.Bone, c.Target, p.Cfg.TierContact * c.Weight);
        foreach (var c in p.Swings)
            Record(PointRole.Swing, c.Bone, c.Target, p.Cfg.TierContact * MathF.Max(0, p.Cfg.SwingTargetShare));
        foreach (var c in p.Pins)
            Record(PointRole.Pin, c.Bone, c.Target, p.Cfg.TierHard);

        void Record(PointRole role, int bone, Vector2 target, float weight)
        {
            float scale = MathF.Sqrt(weight) * p.InvCharLen;
            var tip = _eval.Pose.WorldOf(bone).Translation + offset;
            _points[_pointCount++] = new PointObservation(role, bone, target, tip, scale * scale);
        }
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
