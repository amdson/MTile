using System;

namespace MTile;

// Which lip a move may take. One band per kind; Affordances.TryFindLip is the one finder.
public enum LipBand
{
    Vault,   // a low corner the legs step over — ParkourState's reflex, and the foot-level lip of a drop-in grab
    Grab,    // a lip at the head line — LedgeGrab from the side
    Pull,    // a lip the pull can still carry the body over from where it is — LedgePull without a hang
}

// THE HEIGHT LADDER: the single place that says which move owns which height.
//
// Before this file each move carried its own numbers (the corner checkers' three bands,
// the climb states' rise bands, the dropdown's implicit "any lip"), so gaps and overlaps
// between them were invisible until a player stood in one.
//
// Rises are px above the floor the body stands on; a standing body's centre rides 20.2 px
// up, its head (hull top) 32.2 px up. Tiles are 11 px.
//
//   rise (px)        tiles   move                         input                 source
//   ───────────────  ─────   ───────────────────────────  ────────────────────  ─────────────────────────
//   0 … 11            ≤ 1    walk (the standing fold)     direction             lattice
//   8 … 19.2            1    Parkour (running) /          direction             LipBand.Vault / corridor
//                            Mantle (slow)                                      rise ≤ MantleMaxRise (20)
//   20 … 42           2–3    ArcJump                      direction + Up        corridor rise ≤ CorridorMaxRise;
//                                                                               from a standstill it yields to
//                                                                               a graspable lip (LipBand.Grab)
//   32.2 … 43.2       3–4*   LedgeGrab → LedgePull        Up press / Up held    LipBand.Grab, lip Hangable
//   > 43.2             4+    nothing from the ground      (jump first)          —
//   airborne, lip ≤ 12 above the centre down to 28 below:  LedgePull directly   LipBand.Pull, lip Standable
//
//   drop below a lip  tiles  Down at the edge
//   ───────────────  ─────   ──────────────────────────────────────────────────────────────────────
//   ≤ HangMinDrop      1–2   crouch (a step, not a ledge)
//   > HangMinDrop       3+   Dropdown → chains into LedgeGrab on release
//
//   * 3 tiles (33 px) is inside both the ArcJump and the Grab band: speed decides (see
//     ArcJumpState). A hang there leaves the feet 0.8 px off the floor — raise HangMinDrop
//     past 33 to make 3-tile lips steps on both the grab and the dropdown side at once.
//
// Known holes, deliberately not papered over here:
//   - Up alone (no direction) at a 2-tile step: nothing bids (ArcJump needs the direction).
public static class MovementLadder
{
    private const float R = PlayerCharacter.Radius;

    // Hull extents about the body centre (PlayerCharacter.CreateBodyPolygon): pointed top at
    // −R, pointed bottom at −R + 2R·BodyHeightScale, flat sides at ±R·sin60°·BodyWidthScale.
    public const  float HullTop    = -R;
    public const  float HullBottom = -R + 2f * R * PlayerCharacter.BodyHeightScale;
    public static readonly float HullHalfWidth = R * MathF.Sin(MathF.PI / 3f) * PlayerCharacter.BodyWidthScale;

    // How far ahead a lip may be: from the body's leading face (Vault, Grab) or centre (Pull).
    public const float LipReach = 18f;

    // Vault: leg reach, px above the standing base (centre + 2R). Body-relative on purpose —
    // it does not scale with Chunk.TileSize. Below 8 the body just walks over; above 19.2 the
    // wall over the step is in the way.
    public const float VaultMinRise = 8f;
    public const float VaultMaxRise = 19.2f;

    // Pull without a hang: lip top from just under the head down to the pull's gate height.
    public const float PullBelowCentre = 2f * R + 4f;

    // A lip is a LEDGE (something to hang from) only if the drop under it on the body's side
    // is deeper than this; shallower and the "hang" is standing beside a step. 2R (24 px):
    // 1- and 2-tile drops are steps, 3 tiles (33 px) and up are ledges.
    public const float HangMinDrop = 2f * R;
    public const float DropScan    = 4f * R;   // how far down a drop is measured

    // The band's lip-top range (topMin, topMax], y-down world px, and whether horizontal
    // reach is measured from the body's centre rather than its leading face.
    public static (float topMin, float topMax, bool fromCentre) LipRange(LipBand band, PhysicsBody body)
    {
        float y = body.Position.Y;
        switch (band)
        {
            case LipBand.Vault:
                float baseY = y + 2f * R;
                return (baseY - VaultMaxRise, baseY - VaultMinRise, false);
            case LipBand.Grab:
                // The tile whose span contains the head line.
                float head = body.Bounds.Top;
                return (head - Chunk.TileSize, head, false);
            default:
                return (y - R, y + PullBelowCentre, true);
        }
    }
}
