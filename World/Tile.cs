namespace MTile;
using Microsoft.Xna.Framework;
using System;


// Reference to a single tile in the world by its global tile indices. Constructed
// by TileQuery.SolidTilesInRect; consumed by the side / floor / ceiling probes that
// translate the integer cell back into world-space pixels for collision math.
//
// Storage is the global (Gtx, Gty) pair to match the (gtx, gty) convention used
// elsewhere in the sim (PhysicsWorld impact cells, ChunkMap.DamageCell / GetCellType).
// Chunk membership and local coordinates derive from the global indices — provided
// as read-only properties so callers that need them don't have to repeat the
// shift/mask. World* accessors stay as derived getters so existing collision /
// probe code keeps reading pixels without any caller-side change.
public readonly struct TileRef
{
    public readonly int Gtx;
    public readonly int Gty;

    public TileRef(int gtx, int gty) { Gtx = gtx; Gty = gty; }

    // Chunk + local membership. Chunk.Size is a power of two (16), so shift/mask
    // is exact for non-negative coordinates; for negative globals (chunks left of
    // the origin) we need floor-division / euclidean-mod semantics, hence the
    // explicit branch rather than `& 15` which would round toward zero.
    public int ChunkX => Gtx >= 0 ? Gtx / Chunk.Size : (Gtx - Chunk.Size + 1) / Chunk.Size;
    public int ChunkY => Gty >= 0 ? Gty / Chunk.Size : (Gty - Chunk.Size + 1) / Chunk.Size;

    public float WorldLeft    => Gtx * Chunk.TileSize;
    public float WorldTop     => Gty * Chunk.TileSize;
    public float WorldRight   => WorldLeft + Chunk.TileSize;
    public float WorldBottom  => WorldTop  + Chunk.TileSize;
    public float WorldCenterX => WorldLeft + Chunk.TileSize * 0.5f;
    public float WorldCenterY => WorldTop  + Chunk.TileSize * 0.5f;
}

public enum TileState : byte
{
    Empty,
    Sprouting,
    Solid,
    // A spike tile: a NON-blocking hazard cell clinging to a solid neighbour on any face
    // (Plans/BLOCK_OWNERSHIP_SPIKES.md §2, reworked 2026-11-07 from an overlay on the
    // solid cell into a tile of its own). Collision, support and probes all test
    // `== Solid`, so a spike is invisible to them; placement treats it as open air and
    // overwrites it (TileStates.IsOpen). Tile.Team holds the placer's team; it hurts
    // bodies of every other team once armed (SpikeContactSystem, TileSpikeSeeds).
    Spike,
}

// Photoshop layer convention: higher Z is closer to the viewer, and the first layer
// destroyed when several occupy the same cell (Plans/TODO_GROUP_D_PLAN.md D1).
public enum TileZLayer : sbyte
{
    Background = -1,   // behind the player (tree trunks)
    Mid        =  0,   // the collision plane: the ONLY layer that blocks anything
    Foreground =  1,   // in front of the player (leaves)
}

// A cell on a non-mid layer (Chunk.BackTiles / FrontTiles). No fluid, team or sprout
// ref: State is Empty, Sprouting or Solid (never Spike), and an Empty cell always has
// Type == default, so an empty layer is all-default.
public struct ZTile
{
    public TileState State;
    public TileType  Type;
    public bool IsSolid => State == TileState.Solid;
}

// Per-cell attribute bitmask stored densely on Chunk.Flags[16, 16] (256 B/chunk).
// Holds persistent overlays (survive BreakCell; cleared only on explicit removal). Journaled in
// TerrainJournal and incrementally XOR-folded into ChunkMap.TerrainHash.
[Flags]
public enum CellFlags : byte
{
    None           = 0,
    LivingRoot     = 1 << 1,   // persistent regenerating vine overlay
    Rot            = 1 << 2,   // persistent destructive rot overlay
    // bits 0 and 3..7 reserved for future block attributes

    PersistentMask = LivingRoot | Rot,
}

public static class TileStates
{
    // Air for every "is there room here" question: building, mass, line scans. A spike
    // cell is open — it neither blocks nor supports, and a block placed on it replaces it.
    public static bool IsOpen(this TileState s) => s == TileState.Empty || s == TileState.Spike;
}

// Material type. Each type has its own max-HP (TileDamage.MaxHPFor) and render color
// (TilePalette.BaseColor). Stored as a byte for compactness; default = Stone for
// freshly-created tiles (sprout-spawned tiles, file-loaded chunks). Terrain generation
// assigns types by depth.
public enum TileType : byte
{
    Stone,
    Dirt,
    Sand,
    // Cheap throwaway material. Half the HP of dirt and decays back to Empty
    // after FoamDecay.DefaultLifetime seconds. Player-selectable via the block
    // picker; not produced by terrain generation. Useful as scaffolding /
    // temporary cover during combat.
    Foam,
    // Bedrock-grade stone: the terrain the player is meant to fight *within* rather
    // than reshape. Order-of-magnitude the HP of stone, not placeable, and refused by
    // the peel/grab entirely (TileTypes.IsGrabbable). Authored into levels with 'H';
    // terrain generation never emits it.
    Hardened,
    // Spike material (picker key 5). Only ever paired with TileState.Spike — never a
    // Solid cell. Painting/placing it goes through ChunkMap.TryRequestTile like any
    // material, which routes it to TryRequestSpike.
    Spike,
    // Root wood: the tutorial's unbreakable wall material (Plans/TUTORIAL_PLAN.md §5).
    // Same rules as Hardened in every respect — order-of-magnitude HP, not placeable,
    // refused by the peel/grab, stops the siege lance, never infected by the block-eater,
    // never produced by terrain generation — only its colour differs. Authored with 'R'.
    // Appended last so every existing byte value (saves, snapshots) keeps its meaning.
    Root,
    // Painted natural & built block materials (Assets/Tiles/*.png, Drawing/TerrainBiome.cs).
    // All breakable and grabbable; appended in contiguous order so existing byte values stay stable.
    Wood,
    Leaves,
    Planks,
    Cobblestone,
    Mud,
    Gravel,
    Brick,
    Ore,
    Obsidian,
    Magma,
    // Light source (Drawing/TerrainLightField.cs): a solid block that emits full light on
    // whichever layer it sits. Bare bones: stone's rules, a warm tint on the neutral wash.
    // Authored with 'Y'; render-only as far as light goes, so the sim treats it as rock.
    Glowstone,
    // Door-frame masonry (Entities/StagePortal.cs BuildFrame): looks like Cobblestone, but
    // inert off the mid plane — no drag and not climbable — so a doorway's background frame
    // never tugs at a passing body. Unbreakable like Hardened / Root (IsUnbreakableWall):
    // not placeable, grabbable or infectable. Authored with 'J'.
    Doorframe,
}

// Enum-wide facts about TileType that several subsystems need to agree on. Lives here
// rather than in MaterialStrengths because none of it is tunable: these are the rules
// that make a material what it is, not numbers you'd want to hot-reload mid-match.
public static class TileTypes
{
    // Width of every fixed-size per-material array in the codebase (material tallies,
    // the orb texture table). TileType is a contiguous byte enum starting at 0, so this
    // is its cardinality — asserted against Enum.GetValues by TileTypeTests.
    public const int Count = 19;

    // Can the player select this material in the block picker and build with it? The
    // gate lives on PlayerCharacter.ActiveBlockType, which every placement verb
    // (build, paint, mass deposit, eruption ball) reads, so one guard covers them all.
    // Natural Wood is trunk wood and lives only on z = -1 (D9); built wood will be its own
    // type, so the picker can't select it.
    public static bool IsPlaceable(TileType t) => !IsUnbreakableWall(t) && t != TileType.Wood;

    // Can a block grab take this material? Non-grabbable cells are never admitted to a
    // peel group and are skipped by the legacy drag-rip, so they neither come loose nor
    // anchor a group they aren't part of — a hardened cell embedded in dirt still reads
    // as an outward edge to its neighbors, which is what makes it feel set in place.
    public static bool IsGrabbable(TileType t) => !IsUnbreakableWall(t);

    // The layer a material goes on when nothing says otherwise (D3).
    public static TileZLayer DefaultZLayer(TileType t) => t switch
    {
        TileType.Wood   => TileZLayer.Background,
        TileType.Leaves => TileZLayer.Foreground,
        _               => TileZLayer.Mid,
    };

    // May a block of this material sit on layer z? Wood only on -1, Leaves only on +1,
    // spikes only on the mid plane; everything else anywhere.
    public static bool AllowedOn(TileType t, TileZLayer z) => t switch
    {
        TileType.Wood   => z == TileZLayer.Background,
        TileType.Leaves => z == TileZLayer.Foreground,
        TileType.Spike  => z == TileZLayer.Mid,
        _               => true,
    };

    // The bedrock-grade wall materials (Hardened, Root): one rule set, two looks.
    public static bool IsUnbreakableWall(TileType t) => t is TileType.Hardened or TileType.Root or TileType.Doorframe;
}

public struct Tile
{
    public TileState State;
    public TileType  Type;          // material; meaningful only when State == Solid
    public TileSproutNode Sprout;   // non-null iff State == Sprouting (i.e. node is in Growing status)
    public byte      Team;          // placer's team (0..MaxTeams-1); meaningful only when State == Spike
    // Fluid in this cell (World/Fluids.cs): 0 = none, else strength + flags. Only an OPEN
    // cell (Empty / Spike) holds fluid; ChunkMap.WriteTile drops it when a block claims
    // the cell. The cell's State stays Empty, so collision, support and build probes —
    // which all test `== Solid` — never see water.
    public byte      Fluid;

    // Spike tiles record their placer's team in a byte; four teams is the supported range.
    public const int MaxTeams = 4;

    // Back-compat property. Existing call sites that read or assign IsSolid keep
    // working; the underlying state machine is the source of truth.
    public bool IsSolid
    {
        get => State == TileState.Solid;
        set
        {
            State = value ? TileState.Solid : TileState.Empty;
            Sprout = null;
        }
    }
}
