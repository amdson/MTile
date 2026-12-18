using Microsoft.Xna.Framework;

namespace MTile;

// Reusable point-target clip. Its owning driver supplies the visual clock.
// The configured hands must be granted together, including space for their rows.
internal sealed class GripClip
{
    private readonly int _right, _left;
    private readonly VisualResource _required;
    private readonly float _start, _end;
    private readonly int _count;

    public GripClip(Skeleton rig, VisualResource hands, float start = 0f, float end = 1f)
    {
        _start = start;
        _end = end;
        _right = (hands & VisualResource.RightHand) != 0 ? rig.IndexOf("arm_r_lower") : -1;
        _left = (hands & VisualResource.LeftHand) != 0 ? rig.IndexOf("arm_l_lower") : -1;
        if (_right >= 0) { _required |= VisualResource.RightHand; _count++; }
        if (_left >= 0) { _required |= VisualResource.LeftHand; _count++; }
    }

    public bool Evaluate(float time, Vector2 target, FrameInputs frame)
    {
        if (_count == 0 || time < _start || time > _end ||
            frame.Pins.Count + _count > SolveProblem.MaxPins || !frame.TryAcquire(_required))
            return false;
        if (_right >= 0) frame.Pin(_right, target);
        if (_left >= 0) frame.Pin(_left, target);
        return true;
    }
}
