using Microsoft.Xna.Framework;

namespace MTile;

// A floating explanation pinned to a spot in a stage (Plans/TUTORIAL_PLAN.md §5): stand
// near it and the text fades in, walk away and it fades out. Pure data, no graphics types,
// and render-only: nothing in the sim reads a marker.
//
// Text may carry input-glyph tokens in braces, replaced with icons at draw time:
//   {lmb} {lmb_hold} {lmb_release} {rmb} {rmb_hold} {rmb_release} {mouse}
//   {shift} {space} {left} {right} {up} {down} {f} {1} {2} {3} {4} {5}
// '\n' breaks a line. Keep a marker to one or two lines.
public readonly record struct TutorialMarker(
    Vector2         Position,          // world px; the glyph sits here, text above it
    string          Text,
    TutorialGesture Gesture = TutorialGesture.None,
    float           RadiusTiles = 2.5f);   // how close the player must stand

// The looping cursor-path diagram drawn beside a marker's text.
public enum TutorialGesture : byte
{
    None,
    SwipeForward,      // hold LMB, swipe the way you face          — stab
    SwipeDown,         // airborne: hold LMB, swipe down            — air hammer
    SwipeBack,         // airborne: hold LMB, swipe behind you      — whip kick
    Circle,            // draw a circle                             — pulse
    HoldDragRelease,   // hold RMB, drag, release                   — paint / eruption
    GrabDragRelease,   // Shift + hold LMB on terrain, drag, release — peel and throw
}
