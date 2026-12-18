using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;

namespace MTile.Tests.Sweep;

// Bare-physics rig for the physics sweep: ASCII terrain, a player-shaped body, and the
// real sim's sweep (LaunchSystem.StepSwept → PhysicsWorld.StepSwept) on the canonical
// FixedDt with the sim's gravity. No PlayerCharacter, no movement states: these tests are
// about the collision core, so the body is driven only by its initial velocity, gravity
// and (optionally) AppliedForce.
public static class SweepPhysRig
{
    public const float Dt = Simulation.FixedDt;
    public static readonly Vector2 Gravity = new(0f, 600f);
    public const int T = Chunk.TileSize;

    public static ChunkMap Terrain(string ascii, int ox = 0, int oy = 0)
        => AsciiTerrain.FromAscii(ascii, ox, oy);

    public static ChunkMap Empty() => new ChunkMap();

    public static void SetSolid(ChunkMap c, int gtx, int gty, bool solid = true)
    {
        int cx = FloorDiv(gtx, Chunk.Size), cy = FloorDiv(gty, Chunk.Size);
        var p = new Point(cx, cy);
        if (!c.TryGet(p, out var ch)) { ch = new Chunk { ChunkPos = p }; c[p] = ch; }
        ch.Tiles[gtx - cx * Chunk.Size, gty - cy * Chunk.Size].IsSolid = solid;
    }

    public static int FloorDiv(int a, int b) => (int)MathF.Floor(a / (float)b);

    public static PhysicsBody PlayerBody(Vector2 pos, Vector2 vel = default, bool impact = false)
    {
        var b = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), pos) { Velocity = vel };
        if (impact) b.Impact = ImpactProfiles.Build(ImpactProfiles.Player);
        return b;
    }

    public static void Step(PhysicsBody b, ChunkMap c, Vector2? gravity = null)
        => LaunchSystem.StepSwept(new List<PhysicsBody> { b }, c, Dt, gravity ?? Gravity);

    public static void Step(List<PhysicsBody> bs, ChunkMap c, Vector2? gravity = null)
        => LaunchSystem.StepSwept(bs, c, Dt, gravity ?? Gravity);

    // Deepest SAT overlap of the body against any solid shape (tiles + providers), px.
    public static float MaxOverlap(PhysicsBody b, ChunkMap c) => MaxOverlap(b.Polygon, b.Position, c);

    public static float MaxOverlap(Polygon poly, Vector2 pos, ChunkMap c)
    {
        float worst = 0f;
        foreach (var s in WorldQuery.SolidShapesInRect(c, poly.GetBoundingBox(pos)))
        {
            var hit = Collision.Check(poly, pos, 0f, s.Polygon, s.Position, 0f);
            if (hit.Intersects && hit.Depth > worst) worst = hit.Depth;
        }
        return worst;
    }

    // Polygon half extents (player body): useful for placing it flush.
    public static (float left, float right, float top, float bottom) Extents(Polygon p)
    {
        float l = 0, r = 0, t = 0, bo = 0;
        for (int i = 0; i < p.VertexCount; i++)
        {
            var v = p.LocalVertex(i);
            l = MathF.Min(l, v.X); r = MathF.Max(r, v.X);
            t = MathF.Min(t, v.Y); bo = MathF.Max(bo, v.Y);
        }
        return (l, r, t, bo);
    }

    // ASCII dump of tiles around a world point, with the body's centre marked '@' and
    // any tile the body overlaps marked '#'.
    public static string Dump(ChunkMap c, PhysicsBody b, int radiusTiles = 4)
    {
        int cx = FloorDiv((int)MathF.Floor(b.Position.X), T);
        int cy = FloorDiv((int)MathF.Floor(b.Position.Y), T);
        var sb = new StringBuilder();
        sb.AppendLine($"  body pos=({b.Position.X:F3},{b.Position.Y:F3}) vel=({b.Velocity.X:F2},{b.Velocity.Y:F2}) cell=({cx},{cy})");
        for (int y = cy - radiusTiles; y <= cy + radiusTiles; y++)
        {
            sb.Append($"  {y,5} ");
            for (int x = cx - radiusTiles; x <= cx + radiusTiles; x++)
            {
                bool solid = c.GetCellState(x, y) == TileState.Solid;
                bool overl = false;
                if (solid)
                {
                    var tilePos = new Vector2(x * T + T / 2f, y * T + T / 2f);
                    overl = Collision.Check(b.Polygon, b.Position, 0f, TileWorld.TileShape, tilePos, 0f).Intersects;
                }
                char ch = x == cx && y == cy ? '@' : overl ? '#' : solid ? 'X' : '.';
                sb.Append(ch);
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string Fmt(Vector2 v) => $"({v.X:F3},{v.Y:F3})";
}
