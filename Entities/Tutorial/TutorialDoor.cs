using Microsoft.Xna.Framework;

namespace MTile;

// Tutorial door (Plans/TUTORIAL_PLAN.md §4, parcel B). A CONSUMER: owns a rect of tiles
// and a channel. The level leaves the doorway empty; while shut, every Update writes the
// rect back to Hardened (a no-op once it is) and erases any damage on it, so the door is
// solid and unbreakable. When TutorialSignals.Active(channel) is true it latches open and
// clears its rows bottom-up, one every RowFrames, so it reads as a door sliding up into
// the lintel. Once open it never closes.
//
// Tiles go through ChunkMap.EditorSetCell: journaled (rolls back with the terrain), no
// OnTileBroken, no debris, no charged-blast queue, no damage to anyone.
//
// TutorialData use: Channel; Cell = top-left tile; Size = w x h tiles;
// B0 = opened (latched); I0 = rows cleared so far; I1 = frames until the next row.
public sealed class TutorialDoor : TutorialGateProp
{
    // Starting points, tune by feel.
    public const int RowFrames = 5;      // frames between cleared rows while opening

    public override EntityKind Kind => EntityKind.TutorialDoor;

    public Point Cell => T.Cell;
    public Point Size => T.Size;
    public bool  Opened => T.B0;
    public bool  FullyOpen => T.B0 && T.I0 >= T.Size.Y;

    // (gtx, gty) = top-left tile of the doorway; (widthTiles, heightTiles) its extent.
    public TutorialDoor(int gtx, int gty, int widthTiles, int heightTiles, int channel)
        : base(TutorialGates.RegionBody(TutorialGates.CellRect(new Point(gtx, gty), new Point(widthTiles, heightTiles))))
    {
        T.Cell    = new Point(gtx, gty);
        T.Size    = new Point(System.Math.Max(1, widthTiles), System.Math.Max(1, heightTiles));
        T.Channel = channel;
    }

    public static TutorialDoor Create(int gtx, int gty, int widthTiles, int heightTiles, int channel)
        => new(gtx, gty, widthTiles, heightTiles, channel);

    public static TutorialDoor FromState(in EntityData d)
        => new(d.Tutorial.Cell.X, d.Tutorial.Cell.Y, d.Tutorial.Size.X, d.Tutorial.Size.Y, d.Tutorial.Channel);

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        var chunks = spawner?.Chunks;
        if (chunks == null) return;

        if (!T.B0)
        {
            HoldShut(chunks, spawner);
            if (!TutorialSignals.Active(spawner, T.Channel)) return;
            T.B0 = true;
            T.I0 = 0;
            T.I1 = 0;
        }

        if (T.I0 >= T.Size.Y) return;
        if (T.I1 > 0) { T.I1--; return; }
        int row = T.Cell.Y + T.Size.Y - 1 - T.I0;
        for (int x = T.Cell.X; x < T.Cell.X + T.Size.X; x++)
            chunks.EditorSetCell(x, row, TileState.Empty, TileType.Hardened);
        T.I0++;
        T.I1 = RowFrames - 1;
    }

    // Every cell Hardened and undamaged. A cell a player's body overlaps is left alone
    // (only reachable if something broke a shut door) so the refill never entombs anyone.
    private void HoldShut(ChunkMap chunks, IEntitySpawner spawner)
    {
        for (int x = T.Cell.X; x < T.Cell.X + T.Size.X; x++)
            for (int y = T.Cell.Y; y < T.Cell.Y + T.Size.Y; y++)
            {
                chunks.Damage.Clear(x, y);
                if (chunks.GetCellState(x, y) == TileState.Solid && chunks.GetCellType(x, y) == TileType.Hardened) continue;
                if (PlayerIn(spawner, x, y)) continue;
                chunks.EditorSetCell(x, y, TileState.Solid, TileType.Hardened);
            }
    }

    private static bool PlayerIn(IEntitySpawner spawner, int x, int y)
    {
        var cell = TutorialGates.CellRect(new Point(x, y), new Point(1, 1));
        foreach (var p in spawner.Players)
            if (p.IsAlive && TutorialGates.Overlaps(p.Body.Bounds, cell)) return true;
        return false;
    }

    // ── Render (read-only) ─────────────────────────────────────────────────────
    private static readonly Color ShutEdge    = new(150, 110, 60, 200);
    private static readonly Color ShutRune    = new(200, 150, 70, 150);
    private static readonly Color OpeningEdge = new(255, 220, 120, 255);
    private static readonly Color OpenFrame   = new(255, 220, 120, 60);

    public override void Telegraph(TelegraphList t)
    {
        float Ts = Chunk.TileSize;
        int remaining = T.B0 ? T.Size.Y - T.I0 : T.Size.Y;
        if (remaining <= 0)
        {
            // Fully open: a faint frame where the door stood.
            TutorialGates.Outline(t, TutorialGates.CellRect(T.Cell, T.Size), OpenFrame);
            return;
        }
        var box  = TutorialGates.CellRect(T.Cell, new Point(T.Size.X, remaining));
        var edge = T.B0 ? OpeningEdge : ShutEdge;
        var rune = T.B0 ? OpeningEdge : ShutRune;
        TutorialGates.Outline(t, box, edge, T.B0 ? 2f : 1f);
        // Plank seams down each column, and a diamond rune in the middle of the panel.
        for (int x = 1; x < T.Size.X; x++)
            t.Line(new Vector2(box.Left + x * Ts, box.Top), new Vector2(box.Left + x * Ts, box.Bottom), edge);
        var c = new Vector2(box.CenterX, box.CenterY);
        float r = System.MathF.Min(box.Width, box.Height) * 0.3f;
        t.Ring(c, r, rune, segments: 4, thickness: T.B0 ? 2f : 1f);
        t.Rect(c, 2f, rune);
    }
}
