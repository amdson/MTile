using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Admission order. Mandatory claims always resolve before optional grants, so
// these only rank candidates of the same kind. Paint order is unrelated.
internal static class VisualPriority
{
    public const int Traversal = 300;   // grips that hold the body to terrain
    public const int Action    = 200;   // combat and other gameplay gestures
    public const int Ambient   = 100;   // idle fidgets, low-priority build poses
}

// One tick of visual arbitration for one character. Behaviours propose candidates,
// then Resolve admits each as a unit against the resources FrameInputs still has
// free. Buffered point targets reach the solver only for admitted candidates, so
// a target is never issued because a resource merely looked free earlier.
//
// Order is by kind (mandatory, then optional), priority, incumbency, then ordinal
// key. It never depends on the order proposals were enumerated in.
internal sealed class VisualSelection
{
    public const int MaxCandidates = 8;
    public const int MaxPoints = SolveProblem.MaxPins;

    private struct Candidate
    {
        public string Key;
        public int Priority;
        public VisualResource Claims;
        public bool Optional, Incumbent, Admitted;
        public int FirstPoint, PointCount, Generation;
    }

    private readonly Candidate[] _candidates = new Candidate[MaxCandidates];
    private readonly (int Bone, Vector2 Target)[] _points = new (int, Vector2)[MaxPoints];
    private readonly int[] _order = new int[MaxCandidates];
    private int _count, _pointCount;
    private bool _resolved;

    // Last resolved tick's winners. Identity is the key plus a generation that
    // changes whenever the behaviour is admitted again after losing or restarting.
    private readonly (string Key, int Generation)[] _held = new (string, int)[MaxCandidates];
    private int _heldCount, _nextGeneration = 1;

    public int Count => _count;

    // Starts a tick. Winners of the last resolved tick stay known as incumbents.
    public void Begin()
    {
        _count = 0;
        _pointCount = 0;
        _resolved = false;
    }

    // Forget incumbents as well, for a teleport, respawn or rig change.
    public void Reset()
    {
        Begin();
        _heldCount = 0;
    }

    // Returns a handle, or -1 when the candidate cannot be considered. `restart`
    // marks a new activation of a behaviour that kept its key, such as a repeated attack.
    public int Propose(string key, int priority, VisualResource claims, bool optional = false, bool restart = false)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("A candidate needs a stable key.", nameof(key));
        if (_resolved) throw new InvalidOperationException($"Candidate '{key}' was proposed after selection resolved.");
        for (int i = 0; i < _count; i++)
            if (string.Equals(_candidates[i].Key, key, StringComparison.Ordinal))
                throw new InvalidOperationException($"Candidate '{key}' was proposed twice in one tick.");
        if (_count == MaxCandidates) return -1;

        int generation = 0;
        if (!restart)
            for (int i = 0; i < _heldCount; i++)
                if (string.Equals(_held[i].Key, key, StringComparison.Ordinal)) { generation = _held[i].Generation; break; }
        _candidates[_count] = new Candidate
        {
            Key = key, Priority = priority, Claims = claims, Optional = optional,
            Incumbent = generation != 0, Generation = generation, FirstPoint = _pointCount
        };
        return _count++;
    }

    // Buffers a point target for the most recently proposed candidate.
    public void Position(int handle, int bone, Vector2 target)
    {
        if (handle < 0) return;
        if (handle != _count - 1)
            throw new InvalidOperationException("Point targets must follow their own proposal.");
        if (_pointCount == MaxPoints) { _candidates[handle].PointCount = int.MaxValue / 2; return; }   // cannot fit: decline whole
        _points[_pointCount++] = (bone, target);
        _candidates[handle].PointCount++;
    }

    public void Resolve(FrameInputs frame)
    {
        if (_resolved) return;
        _resolved = true;
        for (int i = 0; i < _count; i++) _order[i] = i;
        for (int i = 1; i < _count; i++)
        {
            int moving = _order[i], j = i - 1;
            while (j >= 0 && Before(in _candidates[moving], in _candidates[_order[j]])) { _order[j + 1] = _order[j]; j--; }
            _order[j + 1] = moving;
        }

        _heldCount = 0;
        for (int k = 0; k < _count; k++)
        {
            ref var c = ref _candidates[_order[k]];
            if (frame.Pins.Count + c.PointCount > SolveProblem.MaxPins || !frame.TryAcquire(c.Claims)) continue;
            c.Admitted = true;
            if (c.Generation == 0) c.Generation = _nextGeneration++;
            for (int i = 0; i < c.PointCount; i++)
                frame.Pin(_points[c.FirstPoint + i].Bone, _points[c.FirstPoint + i].Target, c.Key, c.Generation);
            _held[_heldCount++] = (c.Key, c.Generation);
        }
    }

    private static bool Before(in Candidate a, in Candidate b)
    {
        if (a.Optional != b.Optional) return !a.Optional;
        if (a.Priority != b.Priority) return a.Priority > b.Priority;
        if (a.Incumbent != b.Incumbent) return a.Incumbent;
        return string.CompareOrdinal(a.Key, b.Key) < 0;
    }

    public bool Admitted(int handle) => handle >= 0 && handle < _count && _candidates[handle].Admitted;

    // Generation of a behaviour admitted this tick (after Resolve) or, before
    // Resolve, on the last resolved tick. Zero when it holds nothing.
    public int Generation(string key)
    {
        if (_resolved)
        {
            for (int i = 0; i < _count; i++)
                if (_candidates[i].Admitted && string.Equals(_candidates[i].Key, key, StringComparison.Ordinal))
                    return _candidates[i].Generation;
            return 0;
        }
        for (int i = 0; i < _heldCount; i++)
            if (string.Equals(_held[i].Key, key, StringComparison.Ordinal)) return _held[i].Generation;
        return 0;
    }
}
