using System;
using Microsoft.Xna.Framework;

namespace MTile;

// A stage-travel opening (Stages/HomeStage.cs). A tile-rect region: when the PRIMARY player
// walks into it, raise IEntitySpawner.RequestStage(destination) → Simulation.OnStageTravel;
// Game1 loads that stage at the start of its next update. The sim never loads a stage
// itself, so the portal is deterministic and snapshot-safe like any other gate prop — but
// Game1 only listens offline: in a netplay session the doors are scenery.
//
// Fires on ENTRY, not on presence: the portal arms once the player has been outside it
// for a frame and it has existed ArmFrames, and disarms when it fires. So a return portal
// beside (or under) the arrival spawn never bounces a player straight back.
// A null destination is a sealed door: drawn, never fires (the home hub's spare slot).
//
// TutorialData use: Cell = top-left tile; Size = w x h tiles; Text = destination stage;
// B0 = armed; I0 = age in frames; I1 = times fired.
public sealed class StagePortal : TutorialGateProp
{
    public const int ArmFrames = 60;
    public const int DoorWidth = 3, DoorHeight = 4;   // tiles; the body is ~1 x 3

    public override EntityKind Kind => EntityKind.StagePortal;

    public Point  Cell        => T.Cell;
    public Point  Size        => T.Size;
    public string Destination => T.Text;
    public bool   Sealed      => string.IsNullOrEmpty(T.Text);
    public bool   Armed       => T.B0;
    public int    TimesFired  => T.I1;
    public BoundingBox Region => TutorialGates.CellRect(T.Cell, T.Size);

    public StagePortal(int gtx, int gty, int widthTiles, int heightTiles, string destination)
        : base(TutorialGates.RegionBody(TutorialGates.CellRect(new Point(gtx, gty), new Point(widthTiles, heightTiles))))
    {
        T.Cell = new Point(gtx, gty);
        T.Size = new Point(Math.Max(1, widthTiles), Math.Max(1, heightTiles));
        T.Text = string.IsNullOrEmpty(destination) ? null : destination;
    }

    public static StagePortal Create(int gtx, int gty, string destination,
                                     int widthTiles = DoorWidth, int heightTiles = DoorHeight)
        => new(gtx, gty, widthTiles, heightTiles, destination);

    public static StagePortal FromState(in EntityData d)
        => new(d.Tutorial.Cell.X, d.Tutorial.Cell.Y, d.Tutorial.Size.X, d.Tutorial.Size.Y, d.Tutorial.Text);

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (T.I0 < int.MaxValue) T.I0++;
        if (player == null || !player.IsAlive) return;
        bool inside = TutorialGates.Overlaps(player.Body.Bounds, Region);
        if (!inside)
        {
            if (T.I0 >= ArmFrames) T.B0 = true;
            return;
        }
        if (!T.B0 || Sealed) return;
        T.B0 = false;
        T.I1++;
        spawner?.RequestStage(T.Text);
    }

    // ── Return door ────────────────────────────────────────────────────────────
    // Spawn a portal to `destination` on the ground a few tiles beside the primary
    // player's (already safe) spawn: the first offset whose 3 x 4 doorway is open air over
    // three solid cells. Falls back to the ground straight under the spawn — still safe,
    // because the arming rule above ignores a player who starts inside the door.
    // Call right after constructing the Simulation, before the first Step.
    public static StagePortal PlaceReturn(Simulation sim, string destination)
    {
        var chunks = sim.Chunks;
        var at = sim.Player.Body.Position;
        int sx = (int)MathF.Floor(at.X / Chunk.TileSize);
        int sy = (int)MathF.Floor(at.Y / Chunk.TileSize);
        Point cell = default;
        bool found = false;
        foreach (int d in ReturnOffsets)
            if (TryDoorOnGround(chunks, sx + d, sy, out cell)) { found = true; break; }
        if (!found && !TryDoorOnGround(chunks, sx, sy, out cell))
            cell = new Point(sx - DoorWidth / 2, sy - DoorHeight + 2);
        var portal = Create(cell.X, cell.Y, destination);
        sim.SpawnEntity(portal);
        return portal;
    }

    private static readonly int[] ReturnOffsets = { -5, 5, -6, 6, -4, 4, -7, 7, -8, 8 };

    // Doorway (top-left cell out) centred on column cx, standing on the first ground found
    // scanning down from a little above row sy.
    private static bool TryDoorOnGround(ChunkMap chunks, int cx, int sy, out Point cell)
    {
        cell = default;
        int x0 = cx - DoorWidth / 2;
        for (int gy = sy - 2; gy <= sy + 16; gy++)
        {
            bool floor = true, open = true;
            for (int x = x0; x < x0 + DoorWidth; x++)
            {
                if (chunks.GetCellState(x, gy) != TileState.Solid) floor = false;
                for (int y = gy - DoorHeight; y < gy; y++)
                    if (chunks.GetCellState(x, y) == TileState.Solid || chunks.GetCellFluid(x, y) != Fluid.None) open = false;
            }
            if (floor && open) { cell = new Point(x0, gy - DoorHeight); return true; }
            if (floor) return false;   // hit ground with no room above it: not this column
        }
        return false;
    }

    // ── Render (read-only) ─────────────────────────────────────────────────────
    // A stone arch around the region with a dark, slowly swirling opening; a sealed door
    // is the same arch filled with a plain slab. The destination label is a floating
    // marker Game1 builds from Destination (StagePortals.Label), not drawn here.
    private static readonly Color Stone     = new(122, 116, 104, 235);
    private static readonly Color StoneEdge = new(70, 64, 58, 255);
    private static readonly Color Void      = new(24, 14, 46, 215);
    private static readonly Color Glow      = new(170, 140, 255, 150);
    private static readonly Color Mote      = new(230, 215, 255, 200);
    private static readonly Color Slab      = new(92, 88, 82, 240);

    public override void Telegraph(TelegraphList t)
    {
        var b = Region;
        float post = 3f;
        // Opening.
        t.Box(b.Left, b.Top, b.Width, b.Height, Sealed ? Slab : Void);
        if (!Sealed)
        {
            float phase = T.I0 / 60f;
            var c = new Vector2(b.CenterX, b.CenterY + b.Height * 0.08f);
            float r = MathF.Min(b.Width, b.Height) * 0.38f;
            t.Ring(c, r * (0.85f + 0.08f * MathF.Sin(phase * 2.1f)), Glow, 20, 1.2f);
            t.Ring(c, r * (0.45f + 0.06f * MathF.Sin(phase * 2.9f + 1f)), Glow, 14, 1f);
            for (int i = 0; i < 4; i++)
            {
                float a = phase * 1.6f + i * MathHelper.PiOver2;
                float rr = r * (0.3f + 0.6f * ((phase * 0.5f + i * 0.25f) % 1f));
                t.Disc(c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * rr, 0.9f, Mote);
            }
            TutorialGates.Outline(t, b, Glow, 1f);
        }
        else
        {
            // Mortar lines across the slab.
            for (int i = 1; i < T.Size.Y; i++)
            {
                float y = b.Top + i * Chunk.TileSize;
                t.Line(new Vector2(b.Left, y), new Vector2(b.Right, y), StoneEdge, 0.8f);
            }
        }
        // Arch: two posts and a lintel, just outside the region.
        t.OutlinedBox(b.Left - post, b.Top, post, b.Height, Stone, StoneEdge);
        t.OutlinedBox(b.Right, b.Top, post, b.Height, Stone, StoneEdge);
        t.OutlinedBox(b.Left - post - 1f, b.Top - post, b.Width + 2f * post + 2f, post, Stone, StoneEdge);
    }
}
