using System;
using Microsoft.Xna.Framework;

namespace MTile;

// marker_show — a DEBUG showcase for the tutorial floating markers (Drawing/Tutorial/,
// Plans/TUTORIAL_PLAN.md §5). Not in the lobby. A flat dirt floor with a row of markers
// spaced far enough apart to walk up to one at a time: two plain ones that use every
// input-glyph token, then one per TutorialGesture.
public static partial class Stages
{
    private const int MsW = 160, MsH = 48, MsFloor = 36, MsSpacing = 14, MsFirst = 10;

    private static void RegisterMarkerShow()
    {
        float runeY = MsFloor * Chunk.TileSize - 26f;
        Vector2 At(int slot) => new((MsFirst + slot * MsSpacing) * Chunk.TileSize + Chunk.TileSize * 0.5f, runeY);

        var markers = new TutorialMarker[]
        {
            new(At(0), "Move with {left} {right}, jump with {space}\nHold {shift} to run"),
            new(At(1), "{lmb} click  {lmb_hold} hold  {lmb_release} release\n{rmb} click  {rmb_hold} hold  {rmb_release} release\n{mouse} aim   {f} seeds   {1} {2} {3} {4} {5}   {up} {down}  {bogus}"),
            new(At(2), "Hold {lmb_hold} and swipe the way you face\nto stab", TutorialGesture.SwipeForward),
            new(At(3), "In the air, hold {lmb_hold} and swipe down", TutorialGesture.SwipeDown),
            new(At(4), "In the air, hold {lmb_hold} and swipe behind you", TutorialGesture.SwipeBack),
            new(At(5), "Hold {lmb_hold} and draw a circle", TutorialGesture.Circle),
            new(At(6), "Hold {rmb_hold}, drag, then {rmb_release}", TutorialGesture.HoldDragRelease),
            new(At(7), "{shift} + {lmb_hold} on terrain, drag, {lmb_release} to throw", TutorialGesture.GrabDragRelease),
        };

        Register(new Stage {
            Name        = "marker_show",
            Terrain     = () => DenseChunks(MsW, MsH, MarkerShowCell),
            PlayerSpawn = DuelSpawn(MsFirst, MsFloor),
            Populate    = _ => { },
            Markers     = markers,
        });
    }

    private static char MarkerShowCell(int x, int y)
    {
        if (y >= MsFloor + 4) return 'H';
        if (y >= MsFloor) return 'D';
        if (x < 2 || x >= MsW - 2) return 'H';
        return ' ';
    }
}
