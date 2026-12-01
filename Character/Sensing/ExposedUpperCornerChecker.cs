using System;
using Microsoft.Xna.Framework;

namespace MTile;

public readonly struct ExposedCorner
{
    public readonly Vector2 InnerEdge; // (tileLeft, tileTop) for wallDir=1; (tileRight, tileTop) for -1
    public ExposedCorner(Vector2 innerEdge) => InnerEdge = innerEdge;
}

// The three lip probes, kept as named entry points. Each is the SAME finder
// (Affordances.TryFindLip) on a different band of the height ladder (MovementLadder) —
// they used to be three near-copies with their own bands and tie-breaks.
public static class ExposedUpperCornerChecker
{
    // ParkourState's vault corner / the foot-level lip of a drop-in grab.
    public static bool TryFind(PhysicsBody body, ChunkMap chunks, int wallDir, out ExposedCorner corner)
        => Find(body, chunks, wallDir, LipBand.Vault, out corner);

    // LedgeGrab from the side: the lip at the head line.
    public static bool TryFindAboveHead(PhysicsBody body, ChunkMap chunks, int wallDir, out ExposedCorner corner)
        => Find(body, chunks, wallDir, LipBand.Grab, out corner);

    // LedgePull without a hang: a lip the pull can still carry the body over.
    public static bool TryFindPullable(PhysicsBody body, ChunkMap chunks, int wallDir, out ExposedCorner corner)
        => Find(body, chunks, wallDir, LipBand.Pull, out corner);

    private static bool Find(PhysicsBody body, ChunkMap chunks, int dir, LipBand band, out ExposedCorner corner)
    {
        bool found = Affordances.TryFindLip(body, chunks, dir, band, out var edge);
        corner = new ExposedCorner(edge);
        return found;
    }
}
