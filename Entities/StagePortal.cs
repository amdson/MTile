using System;
using Microsoft.Xna.Framework;

namespace MTile;

// A stage-travel doorway (Stages/HomeStage.cs). A tile-rect opening the PRIMARY player
// enters deliberately: standing on the floor with its body centre inside the opening and
// pressing Up starts EnterDoorAction (Character/Action/DoorActions.cs), a short step into
// the dark; when that action completes the door raises IEntitySpawner.RequestStage(dest)
// → Simulation.OnStageTravel and Game1 loads the stage at the start of its next update.
// Walking through, or standing in, a door does nothing. The sim never loads a stage
// itself, so the door is deterministic and snapshot-safe like any other gate prop — but
// Game1 only listens offline: in a netplay session the doors are scenery.
//
// The door ↔ action handshake is two snapshotted fields on the player's
// PlayerAbilityState, both written by plain value assignment:
//   • every step the body centre is inside an OPEN door, the door sets DoorwayFrames = 2
//     (PlayerCharacter.Update counts it down first thing, so it reads "in a doorway as of
//     last step") — EnterDoorAction's precondition is that flag + a fresh Up press edge;
//   • EnterDoorAction's last frame sets DoorEntered; the door the player is still standing
//     in sees it in this same step (entities update after players), clears it and fires.
// A hit evicts the action (RecoveryAction's flinch bid), so DoorEntered is never set and
// nothing fires. A null destination is a sealed door: drawn boarded up, never offers entry.
//
// Looks: a doorway built out of blocks. BuildFrame puts a one-block rectangular frame of
// background-layer (non-colliding, inert) Doorframe masonry round the opening;
// Drawing/DoorRenderer.cs fills the opening dark. A sealed door is walled up with the same
// blocks; the door declares no telegraph. No floating label unless ShowLabel.
//
// TutorialData use: Cell = top-left tile; Size = w x h tiles; Text = destination stage;
// B1 = show the floating destination label (opt-in, default off); I1 = times fired.
public sealed class StagePortal : TutorialGateProp
{
    public const int DoorWidth = 3, DoorHeight = 4;   // tiles; the body is ~1 x 3
    // DoorwayFrames value a door writes each step: >0 after PlayerCharacter's countdown.
    public const int DoorwayTtl = 2;

    public override EntityKind Kind => EntityKind.StagePortal;

    public Point  Cell        => T.Cell;
    public Point  Size        => T.Size;
    public string Destination => T.Text;
    public bool   Sealed      => string.IsNullOrEmpty(T.Text);
    public int    TimesFired  => T.I1;
    // Opt-in floating destination label (Game1 builds it from StagePortals.Marker).
    public bool   ShowLabel   { get => T.B1; set => T.B1 = value; }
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

    // Body centre inside the opening (edges inclusive).
    public bool ContainsCentre(Vector2 p)
    {
        var b = Region;
        return p.X >= b.Left && p.X <= b.Right && p.Y >= b.Top && p.Y <= b.Bottom;
    }

    public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
    {
        if (player == null || !player.IsAlive || Sealed) return;
        if (!ContainsCentre(player.Body.Position)) return;
        var ab = player.Abilities;
        if (ab.DoorEntered)
        {
            ab.DoorEntered = false;
            T.I1++;
            spawner?.RequestStage(T.Text);
            return;
        }
        ab.DoorwayFrames = DoorwayTtl;
    }

    // ── Arrival ────────────────────────────────────────────────────────────────
    // Where a player stands IN this door: centred, feet on the door's floor row (the row
    // under the opening), at rest. What Game1 does on arrival through a door.
    public Vector2 StandPosition
    {
        get
        {
            var b = Region;
            return new Vector2(b.CenterX, b.Bottom - PlayerCharacter.StandingHeight * 0.5f - 1f);
        }
    }

    public static void PutPlayerIn(PlayerCharacter player, StagePortal door)
    {
        player.Body.Position = door.StandPosition;
        player.Body.Velocity = Vector2.Zero;
    }

    // ── Return door ────────────────────────────────────────────────────────────
    // Spawn a portal to `destination` on the ground a few tiles beside the stage's authored
    // (already made safe) spawn, sim.RespawnPoint: the first offset whose 3 x 4 doorway is
    // open air over three solid cells, else the ground straight under the spawn. A pure
    // function of the stage's terrain and spawn, never of where the player happens to be,
    // so every visit puts the door on the same cell. A door under the spawn is harmless:
    // entry needs a deliberate Up press. Call right after constructing the Simulation,
    // before the first Step (and before moving the player into an arrival door).
    // ── The block doorway ──────────────────────────────────────────────────────
    // Spawn a door and build its frame. Call while setting a stage up (Populate / PlaceReturn).
    public static StagePortal Place(Simulation sim, int gtx, int gty, string destination)
    {
        var portal = Create(gtx, gty, destination);
        portal.BuildFrame(sim.Chunks);
        sim.SpawnEntity(portal);
        return portal;
    }

    // A one-block frame (left, right, top; see IsOuterCorner / IsInnerCorner) of background-layer Doorframe
    // blocks round the opening; a sealed door's opening is filled too. Background blocks
    // never collide and Doorframe neither drags nor offers a cling, so the player walks in
    // front untouched. Only empty background cells in loaded chunks are written.
    // The frame's shape: its two outer top corners are left off and the opening's two top
    // corners are frame blocks instead, so the opening is not a plain rectangle.
    public bool IsOuterCorner(int x, int y) => y == Cell.Y - 1 && (x == Cell.X - 1 || x == Cell.X + Size.X);
    public bool IsInnerCorner(int x, int y) => Size.X >= 3 && y == Cell.Y && (x == Cell.X || x == Cell.X + Size.X - 1);

    public void BuildFrame(ChunkMap chunks)
    {
        if (chunks == null) return;
        for (int x = Cell.X - 1; x <= Cell.X + Size.X; x++)
            for (int y = Cell.Y - 1; y < Cell.Y + Size.Y; y++)
            {
                if (IsOuterCorner(x, y)) continue;
                bool opening = x >= Cell.X && x < Cell.X + Size.X && y >= Cell.Y && !IsInnerCorner(x, y);
                if (opening && !Sealed) continue;
                var chunk = new Point((int)MathF.Floor((float)x / Chunk.Size), (int)MathF.Floor((float)y / Chunk.Size));
                if (!chunks.TryGet(chunk, out _)) continue;
                if (chunks.GetCellState(x, y, TileZLayer.Background) != TileState.Empty) continue;
                chunks.EditorSetCell(x, y, TileState.Solid, TileType.Doorframe, TileZLayer.Background);
            }
    }

    public static StagePortal PlaceReturn(Simulation sim, string destination)
    {
        var chunks = sim.Chunks;
        var at = sim.RespawnPoint;
        int sx = (int)MathF.Floor(at.X / Chunk.TileSize);
        int sy = (int)MathF.Floor(at.Y / Chunk.TileSize);
        Point cell = default;
        bool found = false;
        foreach (int d in ReturnOffsets)
            if (TryDoorOnGround(chunks, sx + d, sy, out cell)) { found = true; break; }
        if (!found && !TryDoorOnGround(chunks, sx, sy, out cell))
            cell = new Point(sx - DoorWidth / 2, sy - DoorHeight + 2);
        return Place(sim, cell.X, cell.Y, destination);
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

    // Drawn by Drawing/DoorRenderer.cs from Region / Sealed; nothing to declare here.
    public override void Telegraph(TelegraphList t) { }
}
