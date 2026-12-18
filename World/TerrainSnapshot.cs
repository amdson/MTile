using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Plain-data capture of the terrain's *sparse* ephemeral state plus a mark into the
// dense-grid journal (roadmap goal 6). Dense tile arrays and dense per-chunk attributes
// (CellFlags: Charged/LivingRoot/Rot, RegenType/RegenFrames, and per-layer TileDamage)
// are NOT copied here — they roll back via TerrainJournal.RewindTo(JournalMark).
// Only small ephemeral active sets (sprout graph, active broken living-root timers,
// active rot decays, foam timers, fluid active queues, etc.) are value-snapshotted.
//
// Caveat: JournalMark is meaningful only against the ChunkMap it was captured from
// (deltas are relative to that instance's grid). Restoring a terrain snapshot onto a
// *different* ChunkMap is only valid if no tiles were journaled (Mark unchanged) —
// the value-copied sparse parts transfer fine, but a non-empty journal cannot. This
// matches the rollback use case (same instance across restores).
public sealed class TerrainSnapshot
{
    public int JournalMark;
    public SproutGraphData Graph;
    public Dictionary<(int gtx, int gty), int>   SpikeSeeds;   // cell → seeded TerrainFrame
    public Dictionary<(int gtx, int gty), TileSpikeWear.Entry> SpikeWear;   // cell → attack wear
    public CrystalWaveField.Data Crystals;
    public Dictionary<(int gtx, int gty, TileZLayer z), float> Foam;
    public Dictionary<(int gtx, int gty), TileMassField.MassBucket> Mass;
    public Dictionary<EntityId, AvalancheWaves.WaveInfo>            Waves;
    public Dictionary<(int gtx, int gty), EntityId>                 WaveCells;
    public Dictionary<(int gtx, int gty, TileZLayer z), BlockOwnership.Claim> Ownership;
    // ── Thorns ──
    public ThornPatches.Data Thorns;
    // ── Block-eater ──
    public Dictionary<(int gtx, int gty), BlockEaterInfection.Cell> BlockEater;
    // ── Thorn rot ── infected blocks + thorns still rooting
    public ThornRot.Data Rot;
    // ── Root blight ── zones + doomed cells
    public RootBlight.Data Blight;
    // ── Living root & destructive rot overlays ──
    public LivingRootOverlay.Data LivingRoots;
    public BlockRotOverlay.Data   RotOverlay;
    public (int gtx, int gty)[] FluidActive;       // water cells awaiting re-evaluation (World/Fluids.cs)
    public (int gtx, int gty)[] LavaFluidActive;   // lava cells awaiting re-evaluation (World/Fluids.cs)
    public float SproutClock;
    public int   TerrainFrame;
    public int   NextSproutOrder;
}

// Flat capture of the TileSproutGraph: every Pending/Growing node's data. Sprouts
// carry no edges — support is re-derived from the grid — so a node is pure value
// data and restore needs no re-linking pass. Per-face volume geometry is derived
// from Faces + the cell coords + Age, so none of it is stored either.
public sealed class SproutGraphData
{
    public SproutNodeData[] Nodes;
}

public struct SproutNodeData
{
    public Point            ChunkPos;
    public int              Tx, Ty, Gtx, Gty;
    public TileZLayer       Layer;
    public TileZLayer?      AnchorLayer;
    public TileType         Type;
    public TileSproutStatus Status;
    public SproutFaces      Faces;
    public float            Lifetime;
    public float            Age;
    public EntityId         WaveId;
    public float            RequestTime;
    public byte             Owner;
    public SproutSource     Source;
    public int              PlaceOrder;
    public SproutFaces      DeferredSolidFaces;
}
