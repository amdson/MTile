using Microsoft.Xna.Framework;

namespace MTile;

// Reusable point-target clip. Its owning driver supplies the visual clock and a
// stable key. It bids for the configured hands as a unit, including space for
// their rows. Selection writes the pins only if the whole grip is admitted.
internal sealed class GripClip
{
    private readonly int _right, _left;
    private readonly VisualResource _required;
    private readonly float _start, _end;
    private readonly int _count;
    private readonly string _key;

    public GripClip(Skeleton rig, string key, VisualResource hands, float start = 0f, float end = 1f)
    {
        _key = key;
        _start = start;
        _end = end;
        _right = (hands & VisualResource.RightHand) != 0 ? rig.IndexOf("arm_r_lower") : -1;
        _left = (hands & VisualResource.LeftHand) != 0 ? rig.IndexOf("arm_l_lower") : -1;
        if (_right >= 0) { _required |= VisualResource.RightHand; _count++; }
        if (_left >= 0) { _required |= VisualResource.LeftHand; _count++; }
    }

    // Returns the candidate handle, or -1 outside the grip window.
    public int Propose(float time, Vector2 target, FrameInputs frame)
    {
        if (_count == 0 || time < _start || time > _end) return -1;
        int handle = frame.Selection.Propose(_key, VisualPriority.Traversal, _required);
        if (_right >= 0) frame.Selection.Position(handle, _right, target);
        if (_left >= 0) frame.Selection.Position(handle, _left, target);
        return handle;
    }
}
