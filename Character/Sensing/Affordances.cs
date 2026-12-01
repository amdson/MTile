using System;
using Microsoft.Xna.Framework;

namespace MTile;

// What the terrain ahead offers the body, asked ONE way.
//
// The corner probes used to be three near-copies (vault, above-head, pullable) plus the
// dropdown's edge scan, each with its own band, tie-break and blind spots. They now share
// this finder; what differs between moves is only the band (MovementLadder.LipRange) and
// which pose test the move needs:
//   Standable — the body fits on top of the lip. A pull that cannot deliver must not start.
//   Hangable  — the drop under the lip is deep enough that hanging is not just standing.
// Both are tests of where the BODY fits, not of a tile pattern, so an overhanging block and
// a solid step that offer the same space give the same answer.
//
// Direction-relative throughout: `dir` is the only place left and right differ, and the
// winner is the nearest lip (then the lower one) — never iteration order.
public static class Affordances
{
    public static bool TryFindLip(PhysicsBody body, ChunkMap chunks, int dir, LipBand band, out Vector2 corner)
    {
        corner = default;
        var bounds = body.Bounds;
        var (topMin, topMax, fromCentre) = MovementLadder.LipRange(band, body);
        float origin = fromCentre ? body.Position.X : bounds.Side(dir);
        float reach  = fromCentre ? 0.5f * bounds.Width + MovementLadder.LipReach : MovementLadder.LipReach;
        float far    = origin + dir * reach;
        var probe = new BoundingBox(MathF.Min(origin, far), topMin, MathF.Max(origin, far), topMax);

        const float Skin = 0.5f;
        float bodyFace = bounds.Side(dir);
        bool found = false;
        TileRef best = default;
        float bestKey = float.MaxValue;

        foreach (var t in TileQuery.SolidTiles(chunks, probe))
        {
            if (t.WorldTop <= topMin || t.WorldTop > topMax) continue;
            float inner = dir == 1 ? t.WorldLeft : t.WorldRight;
            float ahead = dir * (inner - origin);
            if (fromCentre ? (ahead <= 0f || ahead > reach) : ahead < 0f) continue;

            float key = ahead * 4096f - t.WorldTop;
            if (found && key >= bestKey) continue;

            if (chunks.IsSolidCell(t.Gtx, t.Gty - 1)) continue;       // TopExposed
            if (chunks.IsSolidCell(t.Gtx - dir, t.Gty)) continue;     // BodyFacingNeighborEmpty
            if (chunks.IsSolidCell(t.Gtx - dir, t.Gty - 1)) continue; // UpperDiagonalClear

            if (dir * (inner - bodyFace) > Skin)
            {
                var between = dir == 1
                    ? new BoundingBox(bodyFace + Skin, bounds.Top, inner - Skin, bounds.Bottom)
                    : new BoundingBox(inner + Skin, bounds.Top, bodyFace - Skin, bounds.Bottom);
                if (TileQuery.AnySolid(chunks, between)) continue;    // NothingBetween
            }

            bestKey = key;
            best = t;
            found = true;
        }

        if (!found) return false;
        corner = new Vector2(dir == 1 ? best.WorldLeft : best.WorldRight, best.WorldTop);
        return true;
    }

    // Free depth under a lip on its open side (`openDir` points from the lip out over the
    // drop), measured down from the lip top and capped at MovementLadder.DropScan.
    public static float DropBelow(ChunkMap chunks, Vector2 lip, int openDir)
    {
        const int ts = Chunk.TileSize;
        float x = lip.X + openDir * ts * 0.5f;
        for (float top = lip.Y; top < lip.Y + MovementLadder.DropScan; top += ts)
            if (TileQuery.IsSolidAt(chunks, x, top + ts * 0.5f)) return top - lip.Y;
        return MovementLadder.DropScan;
    }

    public static bool Hangable(ChunkMap chunks, Vector2 lip, int openDir)
        => DropBelow(chunks, lip, openDir) > MovementLadder.HangMinDrop;

    // Does the body fit resting on top of the lip, just past its edge? `dir` points from the
    // body toward the lip. The lowest pose that counts — hull bottom on the surface — so a
    // crouch-height slot on top still passes and a 1-tile slot does not.
    public static bool Standable(ChunkMap chunks, Vector2 lip, int dir)
        => BodyFits(chunks, new Vector2(lip.X + dir * (MovementLadder.HullHalfWidth + 0.5f),
                                        lip.Y - MovementLadder.HullBottom - 0.5f));

    // The hull at `centre` overlaps no solid tile. The pointed hexagon is tested as two
    // boxes — full width across its flat-sided middle, half width over its full height —
    // each inset a little so resting contact is not overlap.
    public static bool BodyFits(ChunkMap chunks, Vector2 centre)
    {
        const float Inset = 0.25f;
        float hw = MovementLadder.HullHalfWidth, top = MovementLadder.HullTop, bot = MovementLadder.HullBottom;
        float quarter = (bot - top) * 0.25f;
        var mid  = new BoundingBox(centre.X - hw + Inset, centre.Y + top + quarter,
                                   centre.X + hw - Inset, centre.Y + bot - quarter);
        var tall = new BoundingBox(centre.X - hw * 0.5f, centre.Y + top + Inset,
                                   centre.X + hw * 0.5f, centre.Y + bot - Inset);
        return !TileQuery.AnySolid(chunks, mid) && !TileQuery.AnySolid(chunks, tall);
    }
}
