using Microsoft.Xna.Framework;

namespace MTile;

// Rehydrate dispatch for the tutorial Gate props (Plans/TUTORIAL_PLAN.md). Returns null
// for any kind this parcel does not own; EntityFactory.Rehydrate tries the three in turn.
// Every gate's construction inputs ride in EntityData.Tutorial, so FromState rebuilds the
// prop and RestoreState's ReadState then overwrites whatever varies.
public static class TutorialGateFactory
{
    public static Entity Rehydrate(in EntityData d, in BodyState body, HitIdAllocator hitIds)
    {
        return d.Kind switch
        {
            EntityKind.TutorialDoor       => TutorialDoor.FromState(in d),
            EntityKind.TutorialCrystal    => TutorialCrystal.FromState(in d),
            EntityKind.TutorialPlate      => TutorialPlate.FromState(in d),
            EntityKind.TutorialCheckpoint => TutorialCheckpoint.FromState(in d),
            EntityKind.TutorialExit       => TutorialExit.FromState(in d),
            EntityKind.StagePortal        => StagePortal.FromState(in d),
            _ => null,
        };
    }
}

// Base of every gate prop: rooted, weightless, neutral, invisible as a polygon (each prop
// draws itself through Telegraph), never dies. All rollback state is the one TutorialData
// block `T`, copied whole into EntityData.Tutorial — so a subclass that keeps everything
// in T needs no WriteState/ReadState of its own. Region props (door, plate, checkpoint,
// exit) publish no hurtbox and ignore hits; the crystal overrides both.
public abstract class TutorialGateProp : Entity, ITelegraphSource
{
    protected TutorialData T;

    protected TutorialGateProp(PhysicsBody body) : base(body, health: 1f)
    {
        Rooted       = true;
        GravityScale = 0f;
        Mass         = 0f;
        Faction      = Faction.Neutral;
        Color        = Color.Transparent;
    }

    public int Channel => T.Channel;

    public override void PublishHurtboxes(HurtboxWorld world) { }
    public override Vector2 OnHit(in Hitbox hit, in Hurtbox hurt) => Vector2.Zero;

    protected override void WriteState(ref EntityData s) { base.WriteState(ref s); s.Tutorial = T; }
    protected override void ReadState(in EntityData s)   { base.ReadState(in s);   T = s.Tutorial; }

    public abstract void Telegraph(TelegraphList t);
}

// Shared geometry for the gate props. Pure functions only.
public static class TutorialGates
{
    public static bool IsGate(Entity e) => e.Kind is EntityKind.TutorialDoor or EntityKind.TutorialCrystal
        or EntityKind.TutorialPlate or EntityKind.TutorialCheckpoint or EntityKind.TutorialExit;

    // World-space box of a tile rect (cell = top-left tile, size in tiles).
    public static BoundingBox CellRect(Point cell, Point size)
    {
        float T = Chunk.TileSize;
        return new BoundingBox(cell.X * T, cell.Y * T, (cell.X + size.X) * T, (cell.Y + size.Y) * T);
    }

    public static Vector2 RectCenter(Point cell, Point size)
    {
        var b = CellRect(cell, size);
        return new Vector2(b.CenterX, b.CenterY);
    }

    // Strict overlap: touching edges do not count.
    public static bool Overlaps(in BoundingBox a, in BoundingBox b)
        => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    // A weightless, rooted, inert body covering a world box: the anchor every region prop
    // (door, plate, checkpoint, exit) hangs off. Rooted ⇒ never moves, ignores tiles.
    public static PhysicsBody RegionBody(in BoundingBox box)
        => new(Polygon.CreateRectangle(System.MathF.Max(box.Width, 1f), System.MathF.Max(box.Height, 1f)),
               new Vector2(box.CenterX, box.CenterY));

    // Outline of a world box as four lines (render-only helper for Telegraph).
    public static void Outline(TelegraphList t, in BoundingBox b, Color c, float thickness = 1f)
    {
        t.Line(new Vector2(b.Left,  b.Top),    new Vector2(b.Right, b.Top),    c, thickness);
        t.Line(new Vector2(b.Right, b.Top),    new Vector2(b.Right, b.Bottom), c, thickness);
        t.Line(new Vector2(b.Right, b.Bottom), new Vector2(b.Left,  b.Bottom), c, thickness);
        t.Line(new Vector2(b.Left,  b.Bottom), new Vector2(b.Left,  b.Top),    c, thickness);
    }
}
