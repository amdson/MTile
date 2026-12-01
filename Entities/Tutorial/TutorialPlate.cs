using Microsoft.Xna.Framework;

namespace MTile;

// Tutorial pressure plate (Plans/TUTORIAL_PLAN.md §4, parcel B). A MOMENTARY signal
// source: a thin pad on top of a floor cell, active on any frame when
//   (a) the cell directly above the floor cell (where a placed block would sit) is Solid, or
//   (b) a body rests on the pad: any live player, or any live entity that is not itself
//       a tutorial gate, whose bounds overlap the pad's sense strip.
// Sampled once per Update (read-only), so a door on the same channel sees it on the same
// frame or the next, depending on spawn order — deterministic either way, and the door
// latches.
//
// TutorialData use: Channel; Cell = the FLOOR tile; Size.X = width in tiles (Size.Y = 1);
// B0 = active this frame.
public sealed class TutorialPlate : TutorialGateProp, ISignalSource
{
    // Starting points, tune by feel.
    public const float SenseHeight = Chunk.TileSize * 0.6f;   // how far above the floor a body still counts as resting
    // A standing player's collision body floats well above the ground (the legs are pose,
    // not body), so a player's box is extended this far down before the overlap test.
    public const float PlayerFootReach = Chunk.TileSize * 2f;
    public const float PadThickness = 2f;                     // drawn pad height
    public const float PadInset     = 1.5f;                   // drawn pad inset from the cell edges

    public override EntityKind Kind => EntityKind.TutorialPlate;

    public Point FloorCell => T.Cell;
    public bool  Pressed   => T.B0;

    int  ISignalSource.SignalChannel => T.Channel;
    bool ISignalSource.SignalActive  => T.B0;

    // (gtx, gty) = the floor tile the pad lies on; the watched cell is (gtx, gty - 1).
    public TutorialPlate(int gtx, int gty, int channel, int widthTiles = 1)
        : base(TutorialGates.RegionBody(SenseBox(new Point(gtx, gty), System.Math.Max(1, widthTiles))))
    {
        T.Cell    = new Point(gtx, gty);
        T.Size    = new Point(System.Math.Max(1, widthTiles), 1);
        T.Channel = channel;
    }

    public static TutorialPlate Create(int gtx, int gty, int channel, int widthTiles = 1)
        => new(gtx, gty, channel, widthTiles);

    public static TutorialPlate FromState(in EntityData d)
        => new(d.Tutorial.Cell.X, d.Tutorial.Cell.Y, d.Tutorial.Channel, d.Tutorial.Size.X);

    // The strip just above the floor cell's top face.
    private static BoundingBox SenseBox(Point floor, int width)
    {
        float Ts = Chunk.TileSize;
        float top = floor.Y * Ts;
        return new BoundingBox(floor.X * Ts, top - SenseHeight, (floor.X + width) * Ts, top + 1f);
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        T.B0 = Sample(spawner);
    }

    private bool Sample(IEntitySpawner spawner)
    {
        if (spawner == null) return false;
        var chunks = spawner.Chunks;
        if (chunks != null)
            for (int x = T.Cell.X; x < T.Cell.X + T.Size.X; x++)
                if (chunks.GetCellState(x, T.Cell.Y - 1) == TileState.Solid) return true;

        var sense = SenseBox(T.Cell, T.Size.X);
        foreach (var p in spawner.Players)
        {
            if (!p.IsAlive) continue;
            var b = p.Body.Bounds;
            if (TutorialGates.Overlaps(new BoundingBox(b.Left, b.Top, b.Right, b.Bottom + PlayerFootReach), sense)) return true;
        }
        foreach (var e in spawner.LiveEntities)
        {
            if (e == this || e.IsDead || TutorialGates.IsGate(e)) continue;
            if (TutorialGates.Overlaps(e.Body.Bounds, sense)) return true;
        }
        return false;
    }

    // ── Render (read-only) ─────────────────────────────────────────────────────
    private static readonly Color Idle    = new(120, 120, 140, 230);
    private static readonly Color Active  = new(120, 255, 160, 255);

    public override void Telegraph(TelegraphList t)
    {
        float Ts = Chunk.TileSize;
        float x0 = T.Cell.X * Ts + PadInset, w = T.Size.X * Ts - 2f * PadInset;
        float top = T.Cell.Y * Ts;
        // Pressed: the pad sinks flush and glows.
        float h = T.B0 ? PadThickness * 0.5f : PadThickness;
        var c = T.B0 ? Active : Idle;
        t.Box(x0, top - h, w, h, c);
        if (T.B0) t.Line(new Vector2(x0, top - h - 1f), new Vector2(x0 + w, top - h - 1f), Active * 0.5f);
    }
}
