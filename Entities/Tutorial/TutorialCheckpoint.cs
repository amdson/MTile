using Microsoft.Xna.Framework;

namespace MTile;

// Tutorial checkpoint (Plans/TUTORIAL_PLAN.md §4, parcel B). A tile-rect region: the first
// frame a live player's body overlaps it, the sim's respawn point moves to Home (through
// IEntitySpawner.SetRespawnPoint, which Simulation snapshots) and the checkpoint is spent.
//
// TutorialData use: Cell = top-left tile; Size = w x h tiles; Home = respawn point;
// B0 = used.
public sealed class TutorialCheckpoint : TutorialGateProp
{
    // Starting point, tune by feel: Home's default height above the region's floor edge
    // (a body centre standing there, as DuelSpawn uses).
    public const float HomeClearance = 20f;

    public override EntityKind Kind => EntityKind.TutorialCheckpoint;

    public Point   Cell => T.Cell;
    public Point   Size => T.Size;
    public Vector2 Home => T.Home;
    public bool    Used => T.B0;

    // (gtx, gty) = top-left tile, (widthTiles, heightTiles) the region. `home` = where the
    // player respawns; null = bottom-centre of the region, HomeClearance above its floor edge.
    public TutorialCheckpoint(int gtx, int gty, int widthTiles, int heightTiles, Vector2? home = null)
        : base(TutorialGates.RegionBody(TutorialGates.CellRect(new Point(gtx, gty), new Point(widthTiles, heightTiles))))
    {
        T.Cell = new Point(gtx, gty);
        T.Size = new Point(System.Math.Max(1, widthTiles), System.Math.Max(1, heightTiles));
        var box = TutorialGates.CellRect(T.Cell, T.Size);
        T.Home = home ?? new Vector2(box.CenterX, box.Bottom - HomeClearance);
    }

    public static TutorialCheckpoint Create(int gtx, int gty, int widthTiles, int heightTiles, Vector2? home = null)
        => new(gtx, gty, widthTiles, heightTiles, home);

    public static TutorialCheckpoint FromState(in EntityData d)
        => new(d.Tutorial.Cell.X, d.Tutorial.Cell.Y, d.Tutorial.Size.X, d.Tutorial.Size.Y, d.Tutorial.Home);

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (T.B0 || spawner == null) return;
        var region = TutorialGates.CellRect(T.Cell, T.Size);
        foreach (var p in spawner.Players)
        {
            if (!p.IsAlive || !TutorialGates.Overlaps(p.Body.Bounds, region)) continue;
            spawner.SetRespawnPoint(T.Home);
            T.B0 = true;
            return;
        }
    }

    // ── Render (read-only) ─────────────────────────────────────────────────────
    private static readonly Color Pole     = new(160, 160, 170, 220);
    private static readonly Color FlagIdle = new(120, 120, 130, 200);
    private static readonly Color FlagLit  = new(90, 230, 120, 255);

    public override void Telegraph(TelegraphList t)
    {
        // A small flag planted at Home's foot: grey until reached, green after.
        var foot = T.Home + new Vector2(0f, HomeClearance);
        var top  = foot - new Vector2(0f, 16f);
        t.Line(foot, top, Pole, 1f);
        t.Box(top.X, top.Y, 7f, 4f, T.B0 ? FlagLit : FlagIdle);
    }
}
