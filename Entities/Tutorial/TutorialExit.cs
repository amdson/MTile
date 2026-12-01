using Microsoft.Xna.Framework;

namespace MTile;

// Tutorial stage exit (Plans/TUTORIAL_PLAN.md §4, parcel B). A tile-rect region: the first
// frame the PRIMARY player overlaps it, raise the stage-exit signal once
// (IEntitySpawner.NotifyStageExit → Simulation.OnStageExit; Game1 loads Stage.NextStage at
// the start of its next update, offline only).
//
// TutorialData use: Cell = top-left tile; Size = w x h tiles; B0 = fired.
public sealed class TutorialExit : TutorialGateProp
{
    public override EntityKind Kind => EntityKind.TutorialExit;

    public Point Cell  => T.Cell;
    public Point Size  => T.Size;
    public bool  Fired => T.B0;

    public TutorialExit(int gtx, int gty, int widthTiles, int heightTiles)
        : base(TutorialGates.RegionBody(TutorialGates.CellRect(new Point(gtx, gty), new Point(widthTiles, heightTiles))))
    {
        T.Cell = new Point(gtx, gty);
        T.Size = new Point(System.Math.Max(1, widthTiles), System.Math.Max(1, heightTiles));
    }

    public static TutorialExit Create(int gtx, int gty, int widthTiles, int heightTiles)
        => new(gtx, gty, widthTiles, heightTiles);

    public static TutorialExit FromState(in EntityData d)
        => new(d.Tutorial.Cell.X, d.Tutorial.Cell.Y, d.Tutorial.Size.X, d.Tutorial.Size.Y);

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (T.B0 || player == null || !player.IsAlive) return;
        if (!TutorialGates.Overlaps(player.Body.Bounds, TutorialGates.CellRect(T.Cell, T.Size))) return;
        T.B0 = true;
        spawner?.NotifyStageExit();
    }

    // ── Render (read-only) ─────────────────────────────────────────────────────
    private static readonly Color Edge = new(255, 210, 90, 200);
    private static readonly Color Fill = new(255, 210, 90, 40);

    public override void Telegraph(TelegraphList t)
    {
        var b = TutorialGates.CellRect(T.Cell, T.Size);
        t.Box(b.Left, b.Top, b.Width, b.Height, Fill);
        TutorialGates.Outline(t, b, Edge, 1f);
    }
}
