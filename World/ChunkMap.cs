using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

public class ChunkMap : IEnumerable<Chunk>, ISolidShapeProvider
{
    private readonly Dictionary<Point, Chunk> _dict = new();
    // 1-slot last-chunk cache: grid scans and DDA rays hit the same 16×16 chunk >90% of
    // the time. Cleared whenever _dict mutates (add/overwrite/remove).
    private Point _lastChunkPos;
    private Chunk _lastChunk;

    // Additional shape providers (moving platforms, growing blocks, …). ChunkMap
    // is itself the implicit first provider; WorldQuery walks self + this list.
    public readonly List<ISolidShapeProvider> Providers = new();

    // All known sprouts (Pending + Growing). Pending nodes wait for at least one
    // parent (Solid tile *or* another sprout) to finalize before growing.
    public readonly TileSproutGraph Graph = new();

    // Per-cell HP across all 3 Z-layers, backed densely by Chunk.Damage* (journaled).
    public readonly TileDamage Damage;

    // Per-cell binary "charged" flag, backed densely by Chunk.Flags (CellFlags.Charged, journaled).
    public readonly TileCharge Charge;

    // Sparse per-cell spike overlay (placer's side per cell). Reinforces the cell in
    // DamageCell and drives SpikeContactSystem. Cleared on break like Charge.
    // Spike tiles (TileState.Spike) still seeding/flashing (todo.txt #8): harmless until
    // their seed expires in TickSprouts. Cleared whenever the spike tile is replaced.
    public readonly TileSpikeSeeds SpikeSeeds = new();
    // Attack wear on spike tiles (TileSpikeWear): pokes take two, mids and up take one.
    public readonly TileSpikeWear SpikeWear = new();
    // The crystal wave (todo.txt #7): requested / seeded / grown crystals, keyed by cell.
    // Crystal cells stay EMPTY in the grid — see CrystalWaveField.
    public readonly CrystalWaveField Crystals = new();

    // Per-cell accumulating build mass + the spill cascade that turns it into sprouts.
    // Fed live by the RMB paint gesture; see TileMassField.
    public readonly TileMassField Mass = new();

    // Avalanche provenance (AVALANCHE_RIDING_V2 Part 2): per-wave constant
    // direction, fed by MassBall via TouchWave. Sim state, snapshotted.
    public readonly AvalancheWaves Waves = new();

    // Terrain-local clock for the avalanche schedule gate: accumulated in
    // TickSprouts, so it advances in lockstep with sprout ages and survives a
    // rollback the same way (snapshotted + restored). Wave-tagged nodes stamp
    // RequestTime against it and promote only once it passes RequestTime + lag.
    public float SproutClock { get; private set; }

    // Integer terrain frame: +1 per TickSprouts, i.e. once per sim step. The clock
    // block ownership is stamped and aged against (BlockOwnership) — exact, unlike the
    // float SproutClock — and snapshotted with it.
    public int TerrainFrame { get; private set; }

    // Monotonic placement sequence for TileSproutNode.PlaceOrder (1, 2, 3, ...).
    // Snapshotted + checksummed so rollback replays enforce the identical growth order.
    private int _nextSproutOrder;

    // Sparse per-cell placer + placed frame (Plans/BLOCK_OWNERSHIP_SPIKES.md §1).
    // Stamped when a player-requested sprout first becomes visible terrain; cleared on
    // every path that empties a cell. Sim state (the block grab reads it), snapshotted.
    public readonly BlockOwnership Ownership = new();

    // ── Thorns ──────────────────────────────────────────────────────────────────
    // Thorn patches (Plans/PLANT_SEEDS_PLAN.md §4.3): which spike tiles were grown by a
    // planted patch, and the patches themselves. Drives spreading (TickSprouts) and
    // block reinforcement (DamageCell). Snapshotted; cleaned by WriteTile.
    public readonly ThornPatches Thorns = new();

    // The planting hook's entry point: plant a thorn patch whose seed spike sits in the
    // open cell (gtx, gty) against a Dirt face. False, with no side effect, when illegal
    // (cell not empty, no dirt face, team at its patch or cell cap). Charging the build
    // meter (ThornPatches.BuildCost) is the caller's job, as for every other build.
    public bool TryPlantThornPatch(int gtx, int gty, byte team)
        => Thorns.TryPlant(this, gtx, gty, team, TerrainFrame);

    // Pure legality query for the cursor ghost: would TryPlantThornPatch succeed?
    public bool CanPlantThornPatch(int gtx, int gty, byte team)
        => Thorns.CanPlant(this, gtx, gty, team);
    // ── end Thorns ──────────────────────────────────────────────────────────────
    // ── Block-eater ──
    // Sparse per-cell plant infection (Plans/PLANT_SEEDS_PLAN.md §4.5): chews enemy-owned
    // blocks through DamageCell and spreads through contiguous enemy-owned cells. Ticked in
    // TickSprouts, cleared in BreakCell/EditorSetCell, snapshotted. See BlockEaterInfection.
    public readonly BlockEaterInfection BlockEater = new();

    // Planting hook API. `team` is a BlockOwnership owner id (BlockOwnership.OwnerFor).
    public bool CanPlantBlockEater(int gtx, int gty, byte team) => BlockEater.CanPlant(this, gtx, gty, team);
    public bool TryPlantBlockEater(int gtx, int gty, byte team) => BlockEater.TryPlant(this, gtx, gty, team);
    // ── end Block-eater ──
    // ── Root blight ── tutorial zones where roots eat player builds (RootBlight). Zones
    // are added by a stage's Populate; ticked in TickSprouts, snapshotted.
    public readonly RootBlight Blight = new();
    // ── Thorn rot ── what placed thorns do to the blocks they cling to (ThornRot). Ticked in
    // TickSprouts, cleared in WriteTile/BreakCell/EditorSetCell, snapshotted.
    public readonly ThornRot Rot = new();
    // ── Living roots ── regenerating vine overlay (LivingRootOverlay). Static infestation
    // lives densely on Chunk.Flags/RegenType/RegenFrames (journaled); only actively broken
    // cells sit in its sparse regen timer map. Survives BreakCell.
    public readonly LivingRootOverlay LivingRoots;
    // ── Destructive rot overlay ── permanent block overlay (BlockRotOverlay). Static
    // infestation lives densely on Chunk.Flags (journaled); only active decays are sparse.
    public readonly BlockRotOverlay RotOverlay;

    // Register/refresh a wave's identity from its ball. Called on every deposit;
    // direction locks on the first nonzero-velocity touch (the ball never turns).
    public void TouchWave(EntityId wave, Vector2 velocity)
        => Waves.Touch(wave, velocity, SproutClock);

    // Per-cell decay timer for Foam tiles. Registered on Foam-sprout finalize,
    // ticked alongside sprouts, cleared on BreakCell so a foam tile broken
    // early (by damage / overwrite) doesn't fire a second BreakCell later.
    public readonly FoamDecay Foam = new();
    // Seconds a finished boss-laid (SproutSource.Boss) non-foam cell lasts before it
    // breaks on its own — the boss arena's anti-soft-lock rule. Foam keeps its own 4 s.
    public const float BossTileLifetime = 10f;
    // Cached delegate for Foam.Tick so we don't allocate a fresh closure per call.
    private readonly Action<int, int, TileZLayer> _breakCellAction;

    // Reversible delta log for the dense tile grid (roadmap goal 6). Every tile write
    // + lazy chunk creation funnels through WriteTile/GetOrCreateChunk, which append
    // here; CaptureTerrain records the mark and RestoreTerrain rewinds to it. The
    // sparse side-structures above (Graph/Damage/Foam/Impact) are value-snapshotted
    // instead (they tick every frame). See TerrainJournal.
    private readonly TerrainJournal _journal = new();

    // Procedural source for chunks nobody has loaded yet. Null (every authored stage)
    // means the world is exactly the chunks the level file listed and anything beyond
    // them reads as empty air; non-null (see WorldGenerator) makes the world endless —
    // Simulation.Step streams a radius of chunks around each player through EnsureChunk.
    //
    // Not part of the snapshot: it is immutable config, and generation is pure, so a
    // rollback drops streamed chunks via the journal and the replay regenerates them
    // identically.
    public IChunkGenerator Generator;

    public ChunkMap()
    {
        Damage      = new TileDamage(this);
        Charge      = new TileCharge(this);
        LivingRoots = new LivingRootOverlay(this);
        RotOverlay  = new BlockRotOverlay(this);
        _breakCellAction = (gx, gy, z) => BreakCellAtLayer(gx, gy, z);
    }

    // Destruction order of a stacked cell, top first (D1/D2): +1, then 0, then -1.
    private static readonly TileZLayer[] StackOrder =
        { TileZLayer.Foreground, TileZLayer.Mid, TileZLayer.Background };

    private static ZTile[,] ZCells(Chunk c, TileZLayer z)
        => z == TileZLayer.Background ? c.BackTiles : c.FrontTiles;

    private static float[,] DamageLayer(Chunk c, TileZLayer z) => z switch
    {
        TileZLayer.Background => c.DamageBack,
        TileZLayer.Foreground => c.DamageFront,
        _                     => c.DamageMid,
    };

    // Map-wide dense attribute totals (maintained atomically alongside per-chunk counters
    // so Count queries and empty fast-paths are O(1) without scanning loaded chunks).
    internal int TotalLivingRootCount { get; private set; }
    internal int TotalRotCount        { get; private set; }
    internal int TotalChargedCount    { get; private set; }
    internal int TotalDamagedCount    { get; private set; }

    public CellFlags GetCellFlags(int gtx, int gty)
        => TryGet(new Point(gtx >> 4, gty >> 4), out var c) ? c.Flags[gtx & 15, gty & 15] : CellFlags.None;

    internal bool SetCellFlag(int gtx, int gty, CellFlags flag)
    {
        var cp = new Point(gtx >> 4, gty >> 4);
        int tx = gtx & 15, ty = gty & 15;
        var chunk = GetOrCreateChunk(cp);
        CellFlags old = chunk.Flags[tx, ty];
        CellFlags next = old | flag;
        if (next == old) return false;
        WriteCellAttr(chunk, tx, ty, next, chunk.RegenType[tx, ty], chunk.RegenFrames[tx, ty]);
        return true;
    }

    internal bool ClearCellFlag(int gtx, int gty, CellFlags flag)
    {
        if (!TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)) return false;
        int tx = gtx & 15, ty = gty & 15;
        CellFlags old = chunk.Flags[tx, ty];
        CellFlags next = old & ~flag;
        if (next == old) return false;
        WriteCellAttr(chunk, tx, ty, next, chunk.RegenType[tx, ty], chunk.RegenFrames[tx, ty]);
        return true;
    }

    internal void SetLivingRoot(int gtx, int gty, TileType originalType, ushort regenFrames)
    {
        var chunk = GetOrCreateChunk(new Point(gtx >> 4, gty >> 4));
        int tx = gtx & 15, ty = gty & 15;
        WriteCellAttr(chunk, tx, ty, chunk.Flags[tx, ty] | CellFlags.LivingRoot, originalType, regenFrames);
    }

    internal bool ClearLivingRoot(int gtx, int gty)
    {
        if (!TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)) return false;
        int tx = gtx & 15, ty = gty & 15;
        CellFlags old = chunk.Flags[tx, ty];
        if ((old & CellFlags.LivingRoot) == 0) return false;
        WriteCellAttr(chunk, tx, ty, old & ~CellFlags.LivingRoot, default, 0);
        return true;
    }

    internal bool TryGetLivingRootStatic(int gtx, int gty, out TileType originalType, out ushort regenFrames)
    {
        if (TryGet(new Point(gtx >> 4, gty >> 4), out var chunk))
        {
            int tx = gtx & 15, ty = gty & 15;
            if ((chunk.Flags[tx, ty] & CellFlags.LivingRoot) != 0)
            {
                originalType = chunk.RegenType[tx, ty];
                regenFrames  = chunk.RegenFrames[tx, ty];
                return true;
            }
        }
        originalType = default;
        regenFrames  = 0;
        return false;
    }

    internal void ClearAllLivingRoots()
    {
        if (TotalLivingRootCount == 0) return;
        foreach (var chunk in _dict.Values)
        {
            if (chunk.LivingRootCount == 0) continue;
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                    if ((chunk.Flags[tx, ty] & CellFlags.LivingRoot) != 0)
                        WriteCellAttr(chunk, tx, ty, chunk.Flags[tx, ty] & ~CellFlags.LivingRoot, default, 0);
        }
    }

    internal void ClearAllRot()
    {
        if (TotalRotCount == 0) return;
        foreach (var chunk in _dict.Values)
        {
            if (chunk.RotCount == 0) continue;
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                    if ((chunk.Flags[tx, ty] & CellFlags.Rot) != 0)
                        WriteCellAttr(chunk, tx, ty, chunk.Flags[tx, ty] & ~CellFlags.Rot,
                                      chunk.RegenType[tx, ty], chunk.RegenFrames[tx, ty]);
        }
    }

    internal float GetCellDamage(int gtx, int gty, TileZLayer z)
    {
        if (!TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)) return 0f;
        if (chunk.DamagedCount == 0) return 0f;
        return DamageLayer(chunk, z)[gtx & 15, gty & 15];
    }

    internal void SetCellDamage(int gtx, int gty, TileZLayer z, float damage)
    {
        if (damage <= 0f) damage = 0f;
        var cp = new Point(gtx >> 4, gty >> 4);
        int tx = gtx & 15, ty = gty & 15;
        if (damage == 0f)
        {
            if (!TryGet(cp, out var existing) || existing.DamagedCount == 0) return;
            WriteCellDamage(existing, tx, ty, z, 0f);
            return;
        }
        var chunk = GetOrCreateChunk(cp);
        WriteCellDamage(chunk, tx, ty, z, damage);
    }

    private void ApplyFlagCountDelta(Chunk chunk, CellFlags oldF, CellFlags newF)
    {
        CellFlags diff = oldF ^ newF;
        if ((diff & CellFlags.LivingRoot) != 0)
        {
            int d = (newF & CellFlags.LivingRoot) != 0 ? 1 : -1;
            chunk.LivingRootCount = (ushort)(chunk.LivingRootCount + d);
            TotalLivingRootCount += d;
        }
        if ((diff & CellFlags.Rot) != 0)
        {
            int d = (newF & CellFlags.Rot) != 0 ? 1 : -1;
            chunk.RotCount = (ushort)(chunk.RotCount + d);
            TotalRotCount += d;
        }
        if ((diff & CellFlags.Charged) != 0)
        {
            int d = (newF & CellFlags.Charged) != 0 ? 1 : -1;
            chunk.ChargedCount = (ushort)(chunk.ChargedCount + d);
            TotalChargedCount += d;
        }
    }

    private void WriteCellAttr(Chunk chunk, int tx, int ty, CellFlags newFlags, TileType newRegenType, ushort newRegenFrames)
    {
        if ((newFlags & CellFlags.LivingRoot) == 0) { newRegenType = default; newRegenFrames = 0; }
        CellFlags oldFlags = chunk.Flags[tx, ty];
        TileType  oldType  = chunk.RegenType[tx, ty];
        ushort    oldRegen = chunk.RegenFrames[tx, ty];
        if (oldFlags == newFlags && oldType == newRegenType && oldRegen == newRegenFrames) return;

        _journal.RecordCellAttrWrite(chunk.ChunkPos, tx, ty, oldFlags, oldType, oldRegen);
        TerrainHash ^= CellAttrHash(chunk.ChunkPos, tx, ty, oldFlags, oldType, oldRegen);
        chunk.Flags[tx, ty]       = newFlags;
        chunk.RegenType[tx, ty]   = newRegenType;
        chunk.RegenFrames[tx, ty] = newRegenFrames;
        ApplyFlagCountDelta(chunk, oldFlags, newFlags);
        TerrainHash ^= CellAttrHash(chunk.ChunkPos, tx, ty, newFlags, newRegenType, newRegenFrames);
    }

    private void WriteCellDamage(Chunk chunk, int tx, int ty, TileZLayer z, float newDamage)
    {
        if (newDamage <= 0f) newDamage = 0f;
        var arr = DamageLayer(chunk, z);
        float oldDamage = arr[tx, ty];
        if (BitConverter.SingleToInt32Bits(oldDamage) == BitConverter.SingleToInt32Bits(newDamage)) return;

        _journal.RecordDamageWrite(chunk.ChunkPos, tx, ty, z, oldDamage);
        TerrainHash ^= CellDamageHash(chunk.ChunkPos, tx, ty, z, oldDamage);
        arr[tx, ty] = newDamage;
        bool wasPos = oldDamage > 0f, isPos = newDamage > 0f;
        if (wasPos != isPos)
        {
            int d = isPos ? 1 : -1;
            chunk.DamagedCount = (ushort)(chunk.DamagedCount + d);
            TotalDamagedCount += d;
        }
        TerrainHash ^= CellDamageHash(chunk.ChunkPos, tx, ty, z, newDamage);
    }

    internal HashSet<(int gtx, int gty)> CollectFlaggedCells(CellFlags flag)
    {
        var result = new HashSet<(int gtx, int gty)>();
        bool wantRoot   = (flag & CellFlags.LivingRoot) != 0;
        bool wantRot    = (flag & CellFlags.Rot) != 0;
        bool wantCharge = (flag & CellFlags.Charged) != 0;
        foreach (var (pos, chunk) in _dict)
        {
            if (wantRoot && chunk.LivingRootCount == 0 && !wantRot && !wantCharge) continue;
            if (wantRot && chunk.RotCount == 0 && !wantRoot && !wantCharge) continue;
            if (wantCharge && chunk.ChargedCount == 0 && !wantRoot && !wantRot) continue;
            if (!chunk.HasAnyFlags) continue;
            int bx = pos.X * Chunk.Size, by = pos.Y * Chunk.Size;
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                    if ((chunk.Flags[tx, ty] & flag) == flag)
                        result.Add((bx + tx, by + ty));
        }
        return result;
    }

    internal Dictionary<(int gtx, int gty), LivingRootCell> CollectLivingRoots(Dictionary<(int gtx, int gty), int> broken)
    {
        var result = new Dictionary<(int gtx, int gty), LivingRootCell>(TotalLivingRootCount);
        if (TotalLivingRootCount == 0) return result;
        foreach (var (pos, chunk) in _dict)
        {
            if (chunk.LivingRootCount == 0) continue;
            int bx = pos.X * Chunk.Size, by = pos.Y * Chunk.Size;
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                {
                    if ((chunk.Flags[tx, ty] & CellFlags.LivingRoot) == 0) continue;
                    var key = (bx + tx, by + ty);
                    result[key] = new LivingRootCell
                    {
                        OriginalType = chunk.RegenType[tx, ty],
                        RegenFrames  = chunk.RegenFrames[tx, ty],
                        BrokenFrame  = broken.TryGetValue(key, out int bf) ? bf : -1,
                    };
                }
        }
        return result;
    }

    internal Dictionary<(int gtx, int gty, TileZLayer z), float> CollectDamagedCells()
    {
        var result = new Dictionary<(int gtx, int gty, TileZLayer z), float>(TotalDamagedCount);
        if (TotalDamagedCount == 0) return result;
        foreach (var (pos, chunk) in _dict)
        {
            if (chunk.DamagedCount == 0) continue;
            int bx = pos.X * Chunk.Size, by = pos.Y * Chunk.Size;
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                {
                    float dm = chunk.DamageMid[tx, ty];
                    if (dm > 0f) result[(bx + tx, by + ty, TileZLayer.Mid)] = dm;
                    float db = chunk.DamageBack[tx, ty];
                    if (db > 0f) result[(bx + tx, by + ty, TileZLayer.Background)] = db;
                    float df = chunk.DamageFront[tx, ty];
                    if (df > 0f) result[(bx + tx, by + ty, TileZLayer.Foreground)] = df;
                }
        }
        return result;
    }

    private static void RecountChunk(Chunk chunk)
    {
        ushort lr = 0, rot = 0, ch = 0, dmg = 0;
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                CellFlags f = chunk.Flags[tx, ty];
                if (f != CellFlags.None)
                {
                    if ((f & CellFlags.LivingRoot) != 0) lr++;
                    if ((f & CellFlags.Rot) != 0) rot++;
                    if ((f & CellFlags.Charged) != 0) ch++;
                }
                if (chunk.DamageMid[tx, ty] > 0f) dmg++;
                if (chunk.DamageBack[tx, ty] > 0f) dmg++;
                if (chunk.DamageFront[tx, ty] > 0f) dmg++;
            }
        chunk.LivingRootCount = lr;
        chunk.RotCount        = rot;
        chunk.ChargedCount    = ch;
        chunk.DamagedCount    = dmg;
    }

    private void AddChunkCounts(Chunk chunk)
    {
        TotalLivingRootCount += chunk.LivingRootCount;
        TotalRotCount        += chunk.RotCount;
        TotalChargedCount    += chunk.ChargedCount;
        TotalDamagedCount    += chunk.DamagedCount;
    }

    private void SubtractChunkCounts(Chunk chunk)
    {
        TotalLivingRootCount -= chunk.LivingRootCount;
        TotalRotCount        -= chunk.RotCount;
        TotalChargedCount    -= chunk.ChargedCount;
        TotalDamagedCount    -= chunk.DamagedCount;
    }

    // Lazily materialize a chunk, journaling the creation so a restore can drop it.
    // When a Generator is attached, run it right here so no write path (build request,
    // spike, ghost promotion, editor write) can materialize an empty shell that blocks
    // EnsureChunk from generating the endless world's terrain.
    private Chunk GetOrCreateChunk(Point pos)
    {
        if (TryGet(pos, out var c)) return c;
        c = new Chunk { ChunkPos = pos };
        _dict[pos] = c;
        _lastChunkPos = pos;
        _lastChunk = c;
        _journal.RecordChunkCreated(pos);
        if (Generator != null)
        {
            Generator.Generate(c);
            RecountChunk(c);
            AddChunkCounts(c);
            TerrainHash ^= ChunkHash(c);
            WakeChunkFluids(c);
        }
        return c;
    }

    // The single journaled tile-mutation primitive. Records the cell's prior state +
    // type before overwriting it, so the dense grid is fully roll-back-able. Sprout
    // refs aren't journaled — they're re-linked from the restored graph (see
    // RestoreTerrain), keeping the journal entries purely value data.
    private void WriteTile(Chunk chunk, int tx, int ty, TileState state, TileType type, TileSproutNode sprout,
                           byte team = 0)
    {
        ref var t = ref chunk.Tiles[tx, ty];
        // Anything claiming a cell for real terrain evicts a crystal there (a wall raised
        // across a pending wave cuts it).
        if (state != TileState.Empty && Crystals.Count > 0)
            Crystals.Remove(chunk.ChunkPos.X * Chunk.Size + tx, chunk.ChunkPos.Y * Chunk.Size + ty);
        // Anything replacing a spike tile takes its arming seed with it.
        if (t.State == TileState.Spike && state != TileState.Spike)
        {
            SpikeSeeds.Clear(chunk.ChunkPos.X * Chunk.Size + tx, chunk.ChunkPos.Y * Chunk.Size + ty);
            SpikeWear.Clear(chunk.ChunkPos.X * Chunk.Size + tx, chunk.ChunkPos.Y * Chunk.Size + ty);
            // ── Thorns ── a cleared thorn cell leaves its patch (a lost seed stops it).
            Thorns.OnSpikeCleared(chunk.ChunkPos.X * Chunk.Size + tx, chunk.ChunkPos.Y * Chunk.Size + ty);
            Rot.OnSpikeCleared(chunk.ChunkPos.X * Chunk.Size + tx, chunk.ChunkPos.Y * Chunk.Size + ty);
        }
        // A block claiming the cell displaces its fluid; an open cell keeps it.
        byte fluid = state.IsOpen() ? t.Fluid : (byte)0;
        _journal.RecordTileWrite(chunk.ChunkPos, tx, ty, t.State, t.Type, t.Team, t.Fluid);
        TerrainHash ^= CellHash(chunk.ChunkPos, tx, ty, t.State, t.Type, t.Team, t.Fluid);   // out with the old
        t.State  = state;
        t.Type   = type;
        t.Sprout = sprout;
        t.Team   = state == TileState.Spike ? team : (byte)0;
        t.Fluid  = fluid;
        TerrainHash ^= CellHash(chunk.ChunkPos, tx, ty, state, type, t.Team, fluid);         // in with the new
        // Any terrain change can alter nearby slope-seeking water paths as well as direct neighbours.
        Fluids.WakeSlope(chunk.ChunkPos.X * Chunk.Size + tx, chunk.ChunkPos.Y * Chunk.Size + ty);
    }

    // WriteTile for a non-mid layer: journals the prior state/type and XOR-updates
    // TerrainHash. Touches nothing on the mid plane (no crystal, spike or fluid eviction,
    // no fluid wake: water only sees z = 0). An Empty cell always stores Type = default.
    private void WriteZTile(Chunk chunk, int tx, int ty, TileZLayer z, TileState state, TileType type)
    {
        ref var t = ref ZCells(chunk, z)[tx, ty];
        if (state == TileState.Empty) type = default;
        _journal.RecordTileWrite(chunk.ChunkPos, tx, ty, t.State, t.Type, 0, 0, z);
        TerrainHash ^= ZCellHash(chunk.ChunkPos, tx, ty, z, t.State, t.Type);
        t.State = state;
        t.Type  = type;
        TerrainHash ^= ZCellHash(chunk.ChunkPos, tx, ty, z, state, type);
    }

    // ── Fluids (World/Fluids.cs) ────────────────────────────────────────────────
    // The fluid stepper: active set + the double-buffered update. Fluid levels themselves
    // live on the dense tiles and roll back through the journal.
    public readonly Fluids Fluids = new();

    // Fluid byte of a cell; 0 for solid cells and unloaded chunks.
    public byte GetCellFluid(int gtx, int gty)
        => TryGet(new Point(gtx >> 4, gty >> 4), out var chunk) ? chunk.Tiles[gtx & 15, gty & 15].Fluid : (byte)0;

    public bool IsChunkLoadedAt(int gtx, int gty) => TryGet(new Point(gtx >> 4, gty >> 4), out _);

    // Fluid at a world position, respecting the actual surface height of flowing/top cells.
    public bool HasFluidAt(float worldX, float worldY)
    {
        var (gtx, gty) = WorldToGlobalCell(worldX, worldY);
        if (GetCellFluid(gtx, gty) == Fluid.None) return false;
        return worldY >= Fluid.SurfaceTopY(this, gtx, gty);
    }

    // The journaled fluid write. Refused on a cell that is not open (a block owns it) or
    // not loaded. Returns true when the cell changed.
    public bool SetCellFluid(int gtx, int gty, byte fluid)
    {
        if (!TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)) return false;
        int tx = gtx & 15, ty = gty & 15;
        ref var t = ref chunk.Tiles[tx, ty];
        if (!t.State.IsOpen()) fluid = 0;
        if (t.Fluid == fluid) return false;
        byte prev = t.Fluid;
        _journal.RecordTileWrite(chunk.ChunkPos, tx, ty, t.State, t.Type, t.Team, prev);
        TerrainHash ^= CellHash(chunk.ChunkPos, tx, ty, t.State, t.Type, t.Team, prev);
        t.Fluid = fluid;
        TerrainHash ^= CellHash(chunk.ChunkPos, tx, ty, t.State, t.Type, t.Team, fluid);
        if (Fluid.IsSource(prev) || Fluid.IsSource(fluid)) Fluids.WakeSlope(gtx, gty);
        else Fluids.Wake(gtx, gty);
        return true;
    }

    // Queue every fluid cell of a chunk (and border fluids in neighbouring chunks, including
    // the horizontal slope-search band) for re-evaluation on chunk arrival.
    private void WakeChunkFluids(Chunk chunk)
    {
        int baseX = chunk.ChunkPos.X * Chunk.Size, baseY = chunk.ChunkPos.Y * Chunk.Size;
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
                if (chunk.Tiles[tx, ty].Fluid != 0) Fluids.Wake(baseX + tx, baseY + ty);
        const int band = Fluids.SlopeSearchDistance + 1;
        for (int i = 0; i < Chunk.Size; i++)
        {
            for (int d = 1; d <= band; d++)
            {
                WakeIfFluid(baseX - d, baseY + i);
                WakeIfFluid(baseX + Chunk.Size - 1 + d, baseY + i);
            }
            WakeIfFluid(baseX + i, baseY - 1); WakeIfFluid(baseX + i, baseY + Chunk.Size);
        }
    }

    private void WakeIfFluid(int gtx, int gty) { if (GetCellFluid(gtx, gty) != 0) Fluids.Wake(gtx, gty); }

    // ── Dense-grid fingerprint (desync guard) ───────────────────────────────────
    // Simulation.Checksum() ran on bodies and entities only, so a terrain-only
    // divergence was invisible on the wire — the worst kind to miss, since terrain is
    // cumulative and rollback is the only thing that ever corrects it.
    //
    // Maintained incrementally, because Checksum() runs every frame (and again per
    // replayed frame inside a rollback): re-hashing 256 cells × every loaded chunk there
    // would land squarely on the sim hot path. XOR is what makes that work — it is
    // commutative, so chunk iteration order can't affect the result, and self-inverse,
    // so the journal's RewindTo undoes hash contributions for free through RevertTile.
    // A default cell hashes to 0, so lazily-created empty chunks contribute nothing and
    // dropping one on rewind needs no special handling.
    public ulong TerrainHash { get; private set; }

    private static ulong CellHash(Point cp, int tx, int ty, TileState state, TileType type, byte team, byte fluid,
                                  ulong layerSalt = 0UL)
    {
        if (state == TileState.Empty && type == default && fluid == 0) return 0UL;
        ulong k = (ulong)(uint)cp.X * 0x9E3779B97F4A7C15UL
                ^ (ulong)(uint)cp.Y * 0xC2B2AE3D27D4EB4FUL
                ^ (ulong)(uint)(tx * 31 + ty) * 0x165667B19E3779F9UL
                ^ ((ulong)(byte)state << 56)
                ^ ((ulong)(byte)type  << 48)
                ^ ((ulong)team        << 40)
                ^ ((ulong)fluid       << 32)
                ^ layerSalt;
        k ^= k >> 33; k *= 0xFF51AFD7ED558CCDUL;
        k ^= k >> 33; k *= 0xC4CEB9FE1A85EC53UL;
        return k ^ (k >> 33);
    }

    // Layer salt for hashes and checksums. Mid is 0, so z = 0 values are what they were
    // before layers existed.
    private static ulong ZSalt(TileZLayer z)
        => z == TileZLayer.Mid ? 0UL : (z == TileZLayer.Background ? 0xB5UL : 0xF3UL) << 20;

    // A non-mid cell's hash contribution. Empty contributes nothing, whatever its type.
    private static ulong ZCellHash(Point cp, int tx, int ty, TileZLayer z, TileState state, TileType type)
        => state == TileState.Empty ? 0UL : CellHash(cp, tx, ty, state, type, 0, 0, ZSalt(z));

    // Dense cell attribute hash contribution (Flags + LivingRoot RegenType/RegenFrames).
    // Returns 0UL for default cells so untouched chunks contribute nothing.
    private static ulong CellAttrHash(Point cp, int tx, int ty, CellFlags flags, TileType regenType, ushort regenFrames)
    {
        if (flags == CellFlags.None && regenType == default && regenFrames == 0) return 0UL;
        ulong k = (ulong)(uint)cp.X * 0x9E3779B97F4A7C15UL
                ^ (ulong)(uint)cp.Y * 0xC2B2AE3D27D4EB4FUL
                ^ (ulong)(uint)(tx * 31 + ty) * 0x165667B19E3779F9UL
                ^ ((ulong)(byte)flags     << 56)
                ^ ((ulong)(byte)regenType << 48)
                ^ ((ulong)regenFrames     << 32)
                ^ (0xA7UL << 24);
        k ^= k >> 33; k *= 0xFF51AFD7ED558CCDUL;
        k ^= k >> 33; k *= 0xC4CEB9FE1A85EC53UL;
        return k ^ (k >> 33);
    }

    // Dense tile damage hash contribution for one Z-layer. Undamaged (0f) returns 0UL.
    private static ulong CellDamageHash(Point cp, int tx, int ty, TileZLayer z, float damage)
    {
        if (damage == 0f) return 0UL;
        ulong k = (ulong)(uint)cp.X * 0x9E3779B97F4A7C15UL
                ^ (ulong)(uint)cp.Y * 0xC2B2AE3D27D4EB4FUL
                ^ (ulong)(uint)(tx * 31 + ty) * 0x165667B19E3779F9UL
                ^ ((ulong)(uint)BitConverter.SingleToInt32Bits(damage) << 32)
                ^ ZSalt(z)
                ^ (0xC9UL << 24);
        k ^= k >> 33; k *= 0xFF51AFD7ED558CCDUL;
        k ^= k >> 33; k *= 0xC4CEB9FE1A85EC53UL;
        return k ^ (k >> 33);
    }

    // Recompute dense attribute counters and TerrainHash without waking fluids (used by
    // RestoreDense where fluid active queues were restored separately).
    private void RecomputeTerrainHashOnly()
    {
        ulong h = 0;
        TotalLivingRootCount = 0;
        TotalRotCount        = 0;
        TotalChargedCount    = 0;
        TotalDamagedCount    = 0;
        foreach (var (_, chunk) in _dict)
        {
            RecountChunk(chunk);
            AddChunkCounts(chunk);
            h ^= ChunkHash(chunk);
        }
        TerrainHash = h;
    }

    // Seed the fingerprint from the current grid. Terrain arrives via TerrainLoader
    // writing cells directly (not through WriteTile), so without this the hash would
    // only cover EDITS — and two peers that started from different levels would agree
    // until someone dug. Called once after load; O(cells), never on the hot path.
    public void RecomputeTerrainHash()
    {
        RecomputeTerrainHashOnly();
        foreach (var (pos, chunk) in _dict)
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                    if (chunk.Tiles[tx, ty].Fluid != 0) Fluids.Wake(pos.X * Chunk.Size + tx, pos.Y * Chunk.Size + ty);
    }

    // Set when a break (or a sprout cancellation) may have stranded Pending
    // ghosts. Cleared by PruneOrphanedGhosts at the top of the next TickSprouts,
    // which is the only thing that walks the ghost set.
    private bool _ghostsDirty;

    // Fires when BreakCell actually clears a Solid tile. Arguments are the cell's
    // world-space center and its material type at break time. Subscribers (Game1's
    // particle system) react to feedback events without ChunkMap knowing about them.
    public System.Action<Microsoft.Xna.Framework.Vector2, TileType> OnTileBroken;

    // Directional companion to OnTileBroken: (worldCenter, materialType, breakDir, intensity, layer).
    // breakDir is unit-length along the destroying attack/blast/impact or Vector2.Zero for
    // non-directional breaks (decay, rot, harvest); intensity is 0 for default/gentle breaks
    // and scales up (~0.3 light slash, >=0.68 heavy/burst/big-hit shockwave); layer is the
    // TileZLayer broken so stacked multi-layer breaks keep distinct PresentationIds. Purely cosmetic.
    public System.Action<Microsoft.Xna.Framework.Vector2, TileType, Microsoft.Xna.Framework.Vector2, float, TileZLayer> OnTileBrokenImpact;

    // Charged cells destroyed since the last drain, in world-space centers. Written by
    // BreakCell, drained once per Step by Simulation, which turns each into a
    // ChargedBlast entity. This is the only place the fact is knowable: BreakCell has
    // to clear the charge flag (a cell rebuilt at the same coords must not inherit a
    // ghost charge), so anything reading Charge afterwards always sees "no".
    //
    // A list rather than the OnTileBroken event because this is SIM state, not
    // feedback: it has to spawn an entity deterministically, and OnTileBroken is a
    // presentation channel that tests reassign wholesale. It is not snapshotted, and
    // doesn't need to be — Simulation drains it inside the same Step that fills it, so
    // like the force-field registry it is always empty at a frame boundary.
    private readonly List<Microsoft.Xna.Framework.Vector2> _chargedBreaks = new();

    public IReadOnlyList<Microsoft.Xna.Framework.Vector2> ChargedBreaks => _chargedBreaks;

    public void ClearChargedBreaks() => _chargedBreaks.Clear();

    // Fires when a cell first becomes visible terrain — a Growing sprout appearing,
    // whether from an ordinary build or a forced burst. The mirror of OnTileBroken, and
    // like it, purely a feedback channel: ChunkMap knows nothing about its subscribers.
    // Not fired for Pending nodes, which are invisible to the world.
    public System.Action<Microsoft.Xna.Framework.Vector2, TileType> OnTilePlaced;

    // Layer-aware companion to OnTilePlaced: (worldCenter, materialType, layer).
    // Fired alongside OnTilePlaced so stacked multi-layer placements on the same cell
    // and frame keep distinct PresentationIds. Purely cosmetic.
    public System.Action<Microsoft.Xna.Framework.Vector2, TileType, TileZLayer> OnTilePlacedLayer;

    // Cosmetic: a thorn sprouted on a face, rooted into a block, or spread rot to a neighbour.
    // Payload byte is ThornRot.GrowKind* (Spread = 0, Root = 1, Spike = 2).
    public System.Action<Microsoft.Xna.Framework.Vector2, byte> OnThornGrow;

    // Cosmetic: a thorn-infested block fractured or collapsed under rot.
    // Payload byte is fracture stage (1..2 = cracking, ThornRot.CrumbleStageBreak = collapsed).
    public System.Action<Microsoft.Xna.Framework.Vector2, TileType, byte> OnThornCrumble;

    internal void NotifyThornGrow(int gtx, int gty, byte kind)
        => OnThornGrow?.Invoke(CellCenter(gtx, gty), kind);

    internal void NotifyThornCrumble(int gtx, int gty, TileType type, byte stage)
        => OnThornCrumble?.Invoke(CellCenter(gtx, gty), type, stage);

    // Iteration view used by physics + drawing — only Growing nodes are physically
    // present in the world. Pending nodes live solely in the graph.
    public IReadOnlyList<TileSproutNode> ActiveSprouts => Graph.Growing;

    // Drawing-only view of queued (not yet growing) sprouts, used to render ghost
    // outlines of the build a player has requested. Not physically present.
    public IReadOnlyList<TileSproutNode> PendingSprouts => Graph.Pending;

    private const int ChunkPixelSize = Chunk.Size * Chunk.TileSize;

    public Chunk this[Point pos]
    {
        get => _dict[pos];
        set
        {
            if (_dict.TryGetValue(pos, out var prev)) SubtractChunkCounts(prev);
            RecountChunk(value);
            AddChunkCounts(value);
            _dict[pos] = value;
            _lastChunkPos = pos;
            _lastChunk = value;
        }
    }

    public bool TryGet(Point pos, out Chunk chunk)
    {
        if (_lastChunk != null && _lastChunkPos == pos)
        {
            chunk = _lastChunk;
            return true;
        }
        if (_dict.TryGetValue(pos, out chunk))
        {
            _lastChunkPos = pos;
            _lastChunk = chunk;
            return true;
        }
        return false;
    }

    public int LoadedChunkCount => _dict.Count;

    // ── Streamed (endless) terrain ──────────────────────────────────────────────
    // Materialize a chunk from the Generator if it isn't loaded yet. No-ops without a
    // generator, and never touches a chunk that already exists — so an authored chunk
    // file, or one the players have already dug into, always wins over generated tiles.
    //
    // The generator writes the tile array directly rather than going through WriteTile:
    // journaling 256 inverse-deltas per chunk would swamp the log, and it isn't needed.
    // The chunk's own creation IS journaled, so a rewind past this point drops the whole
    // chunk in one entry — the cells go with it. What that costs is the terrain
    // fingerprint, which the direct writes bypass, so both directions are folded in by
    // hand here and in DropChunk.
    public bool EnsureChunk(Point pos)
    {
        if (Generator == null || _dict.ContainsKey(pos)) return false;
        GetOrCreateChunk(pos);
        return true;
    }

    // Stream in every chunk within `radius` chunks of a world position. Called from the
    // sim step with player positions — which is deliberate: the streamed set has to be a
    // function of sim state alone, or two rollback peers would load different worlds.
    public void StreamAround(Vector2 worldPos, int radiusX, int radiusY)
    {
        if (Generator == null) return;
        int cx = (int)Math.Floor(worldPos.X / ChunkPixelSize);
        int cy = (int)Math.Floor(worldPos.Y / ChunkPixelSize);
        for (int x = cx - radiusX; x <= cx + radiusX; x++)
            for (int y = cy - radiusY; y <= cy + radiusY; y++)
                EnsureChunk(new Point(x, y));
    }

    // XOR of every cell in a chunk — the fingerprint contribution of the chunk as a
    // whole. Self-inverse, so the same call both folds a generated chunk in and takes
    // a dropped one back out.
    private static ulong ChunkHash(Chunk chunk)
    {
        ulong h = 0;
        bool hasFlags  = chunk.HasAnyFlags;
        bool hasDamage = chunk.DamagedCount > 0;
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                ref var t = ref chunk.Tiles[tx, ty];
                h ^= CellHash(chunk.ChunkPos, tx, ty, t.State, t.Type, t.Team, t.Fluid);
                ref var b = ref chunk.BackTiles[tx, ty];
                h ^= ZCellHash(chunk.ChunkPos, tx, ty, TileZLayer.Background, b.State, b.Type);
                ref var f = ref chunk.FrontTiles[tx, ty];
                h ^= ZCellHash(chunk.ChunkPos, tx, ty, TileZLayer.Foreground, f.State, f.Type);
                if (hasFlags)
                {
                    CellFlags fl = chunk.Flags[tx, ty];
                    if (fl != CellFlags.None)
                        h ^= CellAttrHash(chunk.ChunkPos, tx, ty, fl, chunk.RegenType[tx, ty], chunk.RegenFrames[tx, ty]);
                }
                if (hasDamage)
                {
                    float dm = chunk.DamageMid[tx, ty];
                    if (dm > 0f) h ^= CellDamageHash(chunk.ChunkPos, tx, ty, TileZLayer.Mid, dm);
                    float db = chunk.DamageBack[tx, ty];
                    if (db > 0f) h ^= CellDamageHash(chunk.ChunkPos, tx, ty, TileZLayer.Background, db);
                    float df = chunk.DamageFront[tx, ty];
                    if (df > 0f) h ^= CellDamageHash(chunk.ChunkPos, tx, ty, TileZLayer.Foreground, df);
                }
            }
        return h;
    }

    // Journal inverse for a lazily-created chunk. Before streaming, a journaled
    // creation was always an EMPTY chunk (its cells arrived as separate, separately
    // reverted tile writes) so dropping it needed no fingerprint work; a generated
    // chunk carries 256 cells that were never journaled individually, so its
    // contribution has to come back out explicitly.
    private void DropChunk(Point pos)
    {
        if (!_dict.TryGetValue(pos, out var chunk)) return;
        TerrainHash ^= ChunkHash(chunk);
        SubtractChunkCounts(chunk);
        _dict.Remove(pos);
        if (_lastChunk != null && _lastChunkPos == pos) _lastChunk = null;
    }

    public IEnumerator<Chunk> GetEnumerator() => _dict.Values.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void FillSolidShapesInRect(BoundingBox region, List<SolidShapeRef> dest)
    {
        foreach (var t in TileQuery.SolidTiles(this, region))
        {
            float left = t.WorldLeft;
            float top  = t.WorldTop;
            dest.Add(new SolidShapeRef(
                left, top, left + Chunk.TileSize, top + Chunk.TileSize,
                new Vector2(t.WorldCenterX, t.WorldCenterY),
                Vector2.Zero,
                TileWorld.TileShape,
                SolidShapeSource.Tile, t.Gtx, t.Gty));
        }

        if (Graph.Growing.Count == 0) return;
        const float half = Chunk.TileSize * 0.5f;
        foreach (var s in Graph.Growing)
        foreach (var face in TileSproutNode.FaceOrder)
        {
            if (s.Layer != TileZLayer.Mid) break;   // only the mid plane blocks
            if ((s.Faces & face) == 0) continue;
            var c = s.VolumeCenter(face);
            if (c.X + half <= region.Left || c.X - half >= region.Right) continue;
            if (c.Y + half <= region.Top  || c.Y - half >= region.Bottom) continue;
            dest.Add(new SolidShapeRef(
                c.X - half, c.Y - half, c.X + half, c.Y + half,
                c, s.VolumeVelocity(face), TileWorld.TileShape,
                SolidShapeSource.Sprout, s.Gtx, s.Gty));
        }
    }

    IEnumerable<SolidShapeRef> ISolidShapeProvider.ShapesInRect(BoundingBox region)
    {
        foreach (var t in TileQuery.SolidTilesInRect(this, region))
        {
            float left = t.WorldLeft;
            float top  = t.WorldTop;
            yield return new SolidShapeRef(
                left, top, left + Chunk.TileSize, top + Chunk.TileSize,
                new Vector2(t.WorldCenterX, t.WorldCenterY),
                Vector2.Zero,
                TileWorld.TileShape,
                SolidShapeSource.Tile, t.Gtx, t.Gty);
        }

        // A growing sprout emits one full-size volume per supporting face, each
        // translating out of that parent's cell. Multi-face sprouts yield several
        // overlapping shapes; collision takes the union, so the overlap is free.
        const float half = Chunk.TileSize * 0.5f;
        foreach (var s in Graph.Growing)
        foreach (var face in TileSproutNode.FaceOrder)
        {
            if (s.Layer != TileZLayer.Mid) break;   // only the mid plane blocks
            if ((s.Faces & face) == 0) continue;
            var c = s.VolumeCenter(face);
            if (c.X + half <= region.Left || c.X - half >= region.Right) continue;
            if (c.Y + half <= region.Top  || c.Y - half >= region.Bottom) continue;
            yield return new SolidShapeRef(
                c.X - half, c.Y - half, c.X + half, c.Y + half,
                c, s.VolumeVelocity(face), TileWorld.TileShape,
                SolidShapeSource.Sprout, s.Gtx, s.Gty);
        }
    }

    bool ISolidShapeProvider.IsSolidAt(float worldX, float worldY)
    {
        if (TileQuery.IsSolidAt(this, worldX, worldY)) return true;

        // Growing sprouts: point-in-AABB against each face volume's current position.
        const float half = Chunk.TileSize * 0.5f;
        foreach (var s in Graph.Growing)
        foreach (var face in TileSproutNode.FaceOrder)
        {
            if (s.Layer != TileZLayer.Mid) break;   // only the mid plane blocks
            if ((s.Faces & face) == 0) continue;
            var c = s.VolumeCenter(face);
            if (worldX < c.X - half || worldX > c.X + half) continue;
            if (worldY < c.Y - half || worldY > c.Y + half) continue;
            return true;
        }
        return false;
    }

    // Convert world coords → global cell indices (single integer pair across all chunks).
    private static (int gtx, int gty) WorldToGlobalCell(float worldX, float worldY)
        => ((int)Math.Floor(worldX / Chunk.TileSize),
            (int)Math.Floor(worldY / Chunk.TileSize));

    // Convert global cell indices → (chunkPos, localTx, localTy). Chunk.Size == 16 (power of 2).
    private static (Point chunkPos, int tx, int ty) GlobalCellToChunkLocal(int gtx, int gty)
        => (new Point(gtx >> 4, gty >> 4), gtx & 15, gty & 15);

    private static Vector2 CellCenter(int gtx, int gty)
        => new Vector2(
            gtx * Chunk.TileSize + Chunk.TileSize * 0.5f,
            gty * Chunk.TileSize + Chunk.TileSize * 0.5f);

    public bool IsSolidCell(int gtx, int gty)
        => TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)
           && chunk.Tiles[gtx & 15, gty & 15].IsSolid;

    // Owning team of a spike tile (meaningless for any other state).
    public int GetCellTeam(int gtx, int gty)
        => TryGet(new Point(gtx >> 4, gty >> 4), out var chunk) ? chunk.Tiles[gtx & 15, gty & 15].Team : 0;

    // An armed spike tile: placed, and done seeding. What SpikeContactSystem bites with.
    public bool IsArmedSpike(int gtx, int gty)
        => GetCellState(gtx, gty) == TileState.Spike && !SpikeSeeds.Has(gtx, gty);

    // State of a cell in the global grid. Returns Empty for unloaded chunks.
    public TileState GetCellState(int gtx, int gty)
        => TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)
           ? chunk.Tiles[gtx & 15, gty & 15].State : TileState.Empty;

    // Material type of a cell. Default Stone for unloaded chunks / non-solid tiles
    // — type is only meaningful when State == Solid.
    public TileType GetCellType(int gtx, int gty)
        => TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)
           ? chunk.Tiles[gtx & 15, gty & 15].Type : TileType.Stone;

    // Effective MaxHP of a cell, accounting for thorn infestation (-80% durability).
    public float MaxHPFor(int gtx, int gty)
        => TileDamage.MaxHPFor(GetCellType(gtx, gty), Rot.Has(gtx, gty));

    public float MaxHPFor(int gtx, int gty, TileType type)
        => TileDamage.MaxHPFor(type, Rot.Has(gtx, gty));

    // ── Z layers (Plans/TODO_GROUP_D_PLAN.md §2) ────────────────────────────────
    // The (gtx, gty) queries above mean the mid plane, z = 0, and always will. These
    // take the layer. Unloaded chunks read as Empty / Stone, like the mid forms.

    public TileState GetCellState(int gtx, int gty, TileZLayer z)
    {
        if (z == TileZLayer.Mid) return GetCellState(gtx, gty);
        return TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)
            ? ZCells(chunk, z)[gtx & 15, gty & 15].State : TileState.Empty;
    }

    public TileType GetCellType(int gtx, int gty, TileZLayer z)
    {
        if (z == TileZLayer.Mid) return GetCellType(gtx, gty);
        return TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)
            ? ZCells(chunk, z)[gtx & 15, gty & 15].Type : TileType.Stone;
    }

    public bool IsSolidCell(int gtx, int gty, TileZLayer z) => GetCellState(gtx, gty, z) == TileState.Solid;

    // Effective MaxHP of a block on layer z. Thorn rot only ever infests the mid plane.
    public float MaxHPFor(int gtx, int gty, TileType type, TileZLayer z)
        => z == TileZLayer.Mid ? MaxHPFor(gtx, gty, type) : TileDamage.MaxHPFor(type);

    // Is a Solid block on any layer of this cell?
    public bool HasAnySolid(int gtx, int gty)
    {
        if (!TryGet(new Point(gtx >> 4, gty >> 4), out var chunk)) return false;
        int tx = gtx & 15, ty = gty & 15;
        return chunk.Tiles[tx, ty].IsSolid || chunk.FrontTiles[tx, ty].IsSolid || chunk.BackTiles[tx, ty].IsSolid;
    }

    // The topmost Solid block of the cell, checking +1, then 0, then -1.
    public bool TryGetTopSolid(int gtx, int gty, out TileZLayer layer, out TileType type)
    {
        foreach (var z in StackOrder)
            if (GetCellState(gtx, gty, z) == TileState.Solid)
            {
                layer = z;
                type  = GetCellType(gtx, gty, z);
                return true;
            }
        layer = TileZLayer.Mid;
        type  = default;
        return false;
    }

    // The block a grab would take: the topmost Solid block, if its material is grabbable.
    // False when the cell has no Solid block or its top one is not grabbable (the grab
    // never reaches past it to a block behind).
    public bool TryGetTopGrabbable(int gtx, int gty, out TileZLayer layer, out TileType type)
        => TryGetTopSolid(gtx, gty, out layer, out type) && TileTypes.IsGrabbable(type);

    // The other layer whose Solid block can hold a sprout on layer z in place (same-cell
    // support), preferring Mid, then Background, then Foreground. Null when none.
    private TileZLayer? AnchorFor(int gtx, int gty, TileZLayer z)
    {
        if (z != TileZLayer.Mid        && GetCellState(gtx, gty) == TileState.Solid) return TileZLayer.Mid;
        if (z != TileZLayer.Background && GetCellState(gtx, gty, TileZLayer.Background) == TileState.Solid) return TileZLayer.Background;
        if (z != TileZLayer.Foreground && GetCellState(gtx, gty, TileZLayer.Foreground) == TileState.Solid) return TileZLayer.Foreground;
        return null;
    }

    private const SproutFaces AllFaces = SproutFaces.Below | SproutFaces.Left | SproutFaces.Right | SproutFaces.Above;

    // World-coord shim — kept for HandleBuildInput / tests / existing call sites.
    public bool TrySpawnSprout(float worldX, float worldY)
    {
        var (gtx, gty) = WorldToGlobalCell(worldX, worldY);
        return TryRequestTile(gtx, gty) != null;
    }

    // Every Solid 4-neighbour of (gtx, gty), as a face mask. This is the whole
    // support query — a sprout has no recorded parent, it just asks the grid.
    // Support counts same-layer neighbours only: a leaf holds to leaves, not to dirt.
    private SproutFaces SolidFaces(int gtx, int gty, TileZLayer z = TileZLayer.Mid)
    {
        var f = SproutFaces.None;
        if (GetCellState(gtx,     gty + 1, z) == TileState.Solid) f |= SproutFaces.Below;
        if (GetCellState(gtx - 1, gty,     z) == TileState.Solid) f |= SproutFaces.Left;
        if (GetCellState(gtx + 1, gty,     z) == TileState.Solid) f |= SproutFaces.Right;
        if (GetCellState(gtx,     gty - 1, z) == TileState.Solid) f |= SproutFaces.Above;
        return f;
    }

    private bool HasSproutNeighbour(int gtx, int gty, TileZLayer z = TileZLayer.Mid)
        => Graph.TryGet(gtx,     gty + 1, z, out _)
        || Graph.TryGet(gtx - 1, gty,     z, out _)
        || Graph.TryGet(gtx + 1, gty,     z, out _)
        || Graph.TryGet(gtx,     gty - 1, z, out _);

    // True when a newly-requested manual cell touching Solid terrain should still park
    // as a Pending outline behind an earlier same-owner sprout rather than igniting off
    // that surface out of order:
    //   • Any adjacent same-owner Pending outline (extending an outline path into a
    //     wall/floor must NOT ignite backwards from the far surface).
    //   • Adjacent same-owner Growing sprout(s) that do NOT share any real solid face
    //     with `solidFaces` (e.g. a 2-cell bridge contacting a far wall). Continuing
    //     along the same floor/wall shares that solid face and starts Growing right away.
    private bool ShouldDeferToEarlierSprout(int gtx, int gty, TileZLayer z, byte owner, SproutFaces solidFaces)
    {
        bool hasSameOwnerGrowing = false;
        bool sharesSolidSurface = false;
        foreach (var face in TileSproutNode.FaceOrder)
        {
            var o = TileSproutNode.FaceOffset(face);
            if (!Graph.TryGet(gtx + o.X, gty + o.Y, z, out var nb)) continue;
            if (nb.Owner != owner) continue;
            if (nb.Status == TileSproutStatus.Pending) return true;
            hasSameOwnerGrowing = true;
            var shared = nb.Faces & solidFaces;
            if (shared != SproutFaces.None && (SolidFaces(nb.Gtx, nb.Gty, z) & shared) != SproutFaces.None)
                sharesSolidSurface = true;
        }
        return hasSameOwnerGrowing && !sharesSolidSurface;
    }

    // True when `ghost` still has a live (Pending or Growing) 4-neighbour placed
    // earlier by the same owner. Keeps manual builds growing strictly in player
    // placement order even on loops, hairpins, or paths contacting another surface.
    private bool HasEarlierLiveNeighbour(TileSproutNode ghost)
    {
        foreach (var face in TileSproutNode.FaceOrder)
        {
            var o = TileSproutNode.FaceOffset(face);
            if (!Graph.TryGet(ghost.Gtx + o.X, ghost.Gty + o.Y, ghost.Layer, out var nb)) continue;
            if (nb.Owner == ghost.Owner && nb.PlaceOrder < ghost.PlaceOrder)
                return true;
        }
        return false;
    }

    private SproutFaces AllowedSolidFaces(TileSproutNode ghost)
        => SolidFaces(ghost.Gtx, ghost.Gty, ghost.Layer) & ~ghost.DeferredSolidFaces;

    // Request a tile at (gtx, gty). Returns the created node (Pending or Growing)
    // or null if the cell is already occupied / has nothing to grow from.
    //
    // If any 4-neighbour is Solid the cell starts Growing immediately, on *all*
    // of its solid faces at once — UNLESS it is continuing an unfinished same-owner
    // sprout path onto a new surface (ShouldDeferToEarlierSprout), in which case it
    // parks as a Pending outline with those pre-existing solid faces deferred so growth
    // stays in player placement order instead of growing backwards from the far surface.
    // Otherwise, if it touches an existing sprout (Pending or Growing) it becomes a
    // Pending ghost and waits for earlier-ordered neighbours to solidify. With no
    // neighbour of either kind there's nothing to build from and the request is rejected.
    //
    // Wave-tagged requests (avalanches) differ in ONE way: even with solid
    // support they park as a stamped Pending ghost until the schedule gate says
    // their moment in the wave's recorded sweep has arrived (TickSprouts'
    // due-scan). The accept/reject decision is IDENTICAL to the untagged path —
    // that is what keeps the final avalanche shape invariant under the gate.
    //
    // Layers: the block goes on `layer`, or by default on its material's layer
    // (TileTypes.DefaultZLayer: Wood -1, Leaves +1, the rest 0). A material not allowed
    // on that layer is refused (Wood/Leaves never on 0). Support is same-layer faces, or,
    // failing those, a Solid block on another layer of the SAME cell (the anchor: dirt
    // placed over a trunk). An anchored sprout grows from the centre on all four faces;
    // those faces are visual, not support. Non-mid requests never touch mid-only tables
    // (crystals, avalanche cells).
    public TileSproutNode TryRequestTile(int gtx, int gty, TileType type = TileType.Stone,
                                         EntityId wave = default, byte owner = BlockOwnership.None,
                                         SproutSource source = SproutSource.Paint, TileZLayer? layer = null)
    {
        // Spike tiles are open: a block requested onto one replaces it (WriteTile).
        // Spikes themselves never sprout — they go through TryRequestSpike.
        if (type == TileType.Spike) return null;
        var z = layer ?? TileTypes.DefaultZLayer(type);
        if (!TileTypes.AllowedOn(type, z)) return null;
        bool mid = z == TileZLayer.Mid;
        if (mid ? !GetCellState(gtx, gty).IsOpen() : GetCellState(gtx, gty, z) != TileState.Empty) return null;
        if (Graph.TryGet(gtx, gty, z, out _)) return null;   // already requested

        var faces = SolidFaces(gtx, gty, z);
        TileZLayer? anchor = faces == SproutFaces.None ? AnchorFor(gtx, gty, z) : null;
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);

        if (faces != SproutFaces.None || anchor != null)
        {
            if (!wave.IsNone && MovementConfig.Current.AvalancheSurfaceLag > 0f)
            {
                // Supported but not due: park stamped. The due-scan re-derives
                // SolidFaces at promotion time, so support changes in the gap
                // are honoured.
                if (mid) Crystals.Remove(gtx, gty);
                var parked = Graph.AddPending(chunkPos, tx, ty, gtx, gty, z);
                parked.Type        = type;
                parked.WaveId      = wave;
                parked.RequestTime = SproutClock;
                parked.Owner       = owner;
                parked.Source      = source;
                parked.PlaceOrder  = ++_nextSproutOrder;
                if (mid) Waves.MarkCell(wave, gtx, gty);
                return parked;
            }
            if (wave.IsNone && faces != SproutFaces.None && ShouldDeferToEarlierSprout(gtx, gty, z, owner, faces))
            {
                // Outline path made contact with a surface: park Pending and defer the
                // pre-existing solid faces so blocks grow strictly in placement order
                // instead of back-igniting from the contacted surface.
                if (mid) Crystals.Remove(gtx, gty);
                var deferred = Graph.AddPending(chunkPos, tx, ty, gtx, gty, z);
                deferred.Type               = type;
                deferred.WaveId             = wave;
                deferred.RequestTime        = SproutClock;
                deferred.Owner              = owner;
                deferred.Source             = source;
                deferred.PlaceOrder         = ++_nextSproutOrder;
                deferred.DeferredSolidFaces = faces;
                return deferred;
            }
            var chunk = GetOrCreateChunk(chunkPos);
            // If GetOrCreateChunk just generated this chunk from an endless Generator,
            // make sure the generated cell itself is still open before placing a sprout.
            if (mid ? !chunk.Tiles[tx, ty].State.IsOpen() : ZCells(chunk, z)[tx, ty].State != TileState.Empty)
                return null;
            var node = Graph.AddGrowing(chunkPos, tx, ty, gtx, gty,
                anchor != null ? AllFaces : faces, LifetimeFor(wave, source), z);
            node.AnchorLayer = anchor;
            node.Type   = type;
            node.Source = source;
            node.WaveId = wave;
            node.RequestTime = SproutClock;
            node.Owner  = owner;
            node.PlaceOrder = ++_nextSproutOrder;
            WriteSproutCell(chunk, node);
            StampPlaced(node);
            if (mid) Waves.MarkCell(wave, gtx, gty);
            NotifyTilePlaced(CellCenter(gtx, gty), type, z);
            return node;
        }

        if (!HasSproutNeighbour(gtx, gty, z)) return null;

        // Pending nodes don't touch tile state — they're invisible to the world.
        // Chunk auto-creation deferred to promotion. Type is stamped on the node
        // so it survives the Pending→Growing handoff.
        if (mid) Crystals.Remove(gtx, gty);   // a requested tile owns the cell (see WriteTile)
        var pending = Graph.AddPending(chunkPos, tx, ty, gtx, gty, z);
        pending.Type        = type;
        pending.WaveId      = wave;
        pending.RequestTime = SproutClock;
        pending.Owner       = owner;
        pending.Source      = source;
        pending.PlaceOrder  = ++_nextSproutOrder;
        if (mid) Waves.MarkCell(wave, gtx, gty);
        return pending;
    }

    // A node just became Growing: mark its cell Sprouting on the node's layer. Only the
    // mid plane carries the Tile.Sprout back-reference.
    private void WriteSproutCell(Chunk chunk, TileSproutNode n)
    {
        if (n.Layer == TileZLayer.Mid) WriteTile(chunk, n.Tx, n.Ty, TileState.Sprouting, n.Type, n);
        else                           WriteZTile(chunk, n.Tx, n.Ty, n.Layer, TileState.Sprouting, n.Type);
    }

    // Promote a Pending ghost on `faces`; with no face, on a same-cell anchor (all four
    // faces, visual). Materializes its cell. False when neither supports it.
    private bool PromoteGhost(TileSproutNode ghost, SproutFaces faces, float initialAge)
    {
        TileZLayer? anchor = null;
        if (faces == SproutFaces.None)
        {
            anchor = AnchorFor(ghost.Gtx, ghost.Gty, ghost.Layer);
            if (anchor == null) return false;
            faces = AllFaces;
        }
        if (!Graph.TryPromote(ghost, faces, LifetimeFor(ghost), initialAge)) return false;
        ghost.AnchorLayer = anchor;
        WriteSproutCell(GetOrCreateChunk(ghost.ChunkPos), ghost);
        StampPlaced(ghost);
        return true;
    }

    // Walls block avalanches (todo #4): is (gtx, gty) occupied — Solid, or a visible
    // Sprouting cell — by something wave `wave` did NOT request itself? Pre-existing
    // terrain, anyone's barricade (the launcher's own earlier builds included) and a
    // rival wave's cells all count; the wave's own fresh deposits don't (see
    // AvalancheWaves.MarkCell). Used by MassBall to stop at a face and by
    // TileMassField to keep the wave's spill from leaking through it.
    public bool IsForeignToWave(EntityId wave, int gtx, int gty)
    {
        var st = GetCellState(gtx, gty);
        if (st.IsOpen()) return false;
        return !Waves.IsWaveCell(wave, gtx, gty);
    }

    // Crystal-wave counterpart of TryRequestTile (todo.txt #7), called by TileMassField
    // for a crystal wave's commits (and Shift+RMB spike placement). Accepts any open cell
    // (Empty or existing ground Spike, matching TryRequestTile) with no sprout node. If an
    // existing ground spike occupies the cell, it is cleared once the crystal request takes
    // so a second wave over a spiked floor never stalls or comes out spotty.
    public bool TryRequestCrystal(int gtx, int gty, EntityId wave)
    {
        var st = GetCellState(gtx, gty);
        if (!st.IsOpen()) return false;
        if (Graph.TryGet(gtx, gty, out _)) return false;
        if (!Crystals.TryRequest(this, gtx, gty, wave, TerrainFrame)) return false;
        if (st == TileState.Spike)
        {
            var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
            if (TryGet(chunkPos, out var chunk))
                WriteTile(chunk, tx, ty, TileState.Empty, default, null);
        }
        return true;
    }

    // Place a spike tile (picker key 5's material). Spikes cling to ANY solid face, so the
    // cell must be empty — not already a spike, which is how mass forwarding spreads a
    // held stroke along a surface — with no sprout node and at least one solid
    // 4-neighbour. The tile is harmless until its seed expires (TileSpikeSeeds: the
    // 1.0 s seed + 0.25 s flash telegraph). `team` is the placer's; the spike hurts
    // every other team. `rooting` thorns (the players' build gestures and the crystal wave)
    // go on to rot the block they cling to (ThornRot); the rest are plain hazards.
    public bool TryRequestSpike(int gtx, int gty, int team, bool rooting = false)
    {
        if (GetCellState(gtx, gty) != TileState.Empty) return false;
        if (Graph.TryGet(gtx, gty, out _)) return false;
        if (SolidFaces(gtx, gty) == SproutFaces.None) return false;
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        var chunk = GetOrCreateChunk(chunkPos);
        if (chunk.Tiles[tx, ty].State != TileState.Empty) return false;
        WriteTile(chunk, tx, ty, TileState.Spike, TileType.Spike, null,
                  (byte)Math.Clamp(team, 0, Tile.MaxTeams - 1));
        SpikeSeeds.Set(gtx, gty, TerrainFrame);
        if (rooting) Rot.OnThornPlaced(gtx, gty, TerrainFrame);
        NotifyThornGrow(gtx, gty, ThornRot.GrowKindSpike);
        return true;
    }

    // Quietly remove a spike tile (knocked off, or its last support broke). No
    // OnTileBroken: a spike isn't terrain, so no debris and no break sound.
    private void ClearSpike(int gtx, int gty)
    {
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        if (!_dict.TryGetValue(chunkPos, out var chunk)) return;
        if (chunk.Tiles[tx, ty].State != TileState.Spike) return;
        WriteTile(chunk, tx, ty, TileState.Empty, TileType.Spike, null);
    }

    // A cell just stopped being solid: any spike that clung only to it falls off.
    private void ClearOrphanedSpikesAround(int gtx, int gty)
    {
        foreach (var face in TileSproutNode.FaceOrder)
        {
            var o = TileSproutNode.FaceOffset(face);
            int ngtx = gtx + o.X, ngty = gty + o.Y;
            if (GetCellState(ngtx, ngty) == TileState.Spike && SolidFaces(ngtx, ngty) == SproutFaces.None)
                ClearSpike(ngtx, ngty);
        }
    }

    // True iff TryRequestTile would create a node here: the cell is free AND has
    // something (Solid face, same-cell anchor, or existing sprout) to build from. Pure query.
    public bool CanRequestTile(int gtx, int gty)
        => GetCellState(gtx, gty).IsOpen()
        && !Graph.TryGet(gtx, gty, out _)
        && (SolidFaces(gtx, gty) != SproutFaces.None
            || AnchorFor(gtx, gty, TileZLayer.Mid) != null
            || HasSproutNeighbour(gtx, gty));

    // Sprout a cell with NO support — the one path that skips the "must touch solid or
    // an existing sprout" rule. Conjuring matter out of nothing is a deliberate ability
    // (the enemy builders'; the player's BlockBurstAction, removed 2026-11-13, was the other
    // caller), not something the ordinary build gesture may do, so it lives
    // in its own method rather than as a flag on TryRequestTile.
    //
    // Faces: any real solid support is honoured, so a burst that clips terrain grows out
    // of it normally; with nothing adjacent it grows on all four at once, which reads as
    // a puff condensing in place. Once it solidifies, ordinary TryRequestTile ghosts
    // parked on its neighbours promote off it like any other terrain.
    public TileSproutNode ForceSprout(int gtx, int gty, TileType type, byte owner = BlockOwnership.None)
    {
        if (type == TileType.Spike || !GetCellState(gtx, gty).IsOpen()) return null;
        if (!TileTypes.AllowedOn(type, TileZLayer.Mid)) return null;   // mid plane only
        if (Graph.TryGet(gtx, gty, out _)) return null;

        var faces = SolidFaces(gtx, gty);
        if (faces == SproutFaces.None) faces = AllFaces;

        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        var chunk = GetOrCreateChunk(chunkPos);
        if (!chunk.Tiles[tx, ty].State.IsOpen()) return null;
        var node = Graph.AddGrowing(chunkPos, tx, ty, gtx, gty,
            faces, LifetimeFor(default, SproutSource.Paint));
        node.Type       = type;
        node.Owner      = owner;
        node.PlaceOrder = ++_nextSproutOrder;
        WriteTile(chunk, tx, ty, TileState.Sprouting, type, node);
        StampPlaced(node);
        NotifyTilePlaced(CellCenter(gtx, gty), type, TileZLayer.Mid);
        return node;
    }

    private void NotifyTilePlaced(Vector2 center, TileType type, TileZLayer layer)
    {
        OnTilePlaced?.Invoke(center, type);
        OnTilePlacedLayer?.Invoke(center, type, layer);
    }

    // Grow time per cell for a sprout of this provenance (todo #2): avalanche < paint <
    // Shift placement. Read at promotion, so a ghost parked under one config value
    // grows at whatever the dial says when it actually starts.
    public static float LifetimeFor(EntityId wave, SproutSource source)
    {
        var c = MovementConfig.Current;
        if (!wave.IsNone)                 return c.AvalancheSproutLifetime;
        if (source == SproutSource.Place) return c.PlaceSproutLifetime;
        return c.SproutLifetime;
    }

    private static float LifetimeFor(TileSproutNode n) => LifetimeFor(n.WaveId, n.Source);

    // A node just became visible terrain (Sprouting): its placer owns the cell from this
    // frame. An unowned node clears any claim, so "re-placing re-stamps" holds for
    // every placer, not just players. Also notifies BlockRotOverlay for mid-plane builds.
    private void StampPlaced(TileSproutNode n)
    {
        Ownership.Stamp(n.Gtx, n.Gty, n.Layer, n.Owner, TerrainFrame);
        if (n.Layer == TileZLayer.Mid)
            RotOverlay.OnBlockPlaced(this, n.Gtx, n.Gty, TerrainFrame);
    }

    // Restore a broken living-root cell directly back to Solid with its original material.
    // Journaled via WriteTile, cancels any conflicting sprout/pending ghost, clears
    // transient per-cell state, and does NOT trigger RotOverlay.OnBlockPlaced because this
    // is the host block's own regeneration rather than a foreign placed block.
    internal void RestoreLivingRootCell(int gtx, int gty, TileType originalType)
    {
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        var chunk = GetOrCreateChunk(chunkPos);
        ref var t = ref chunk.Tiles[tx, ty];
        if (t.State == TileState.Sprouting && t.Sprout != null)
            Graph.Remove(t.Sprout);
        WriteTile(chunk, tx, ty, TileState.Solid, originalType, null);
        Damage.Clear(gtx, gty);
        Charge.Clear(gtx, gty);
        Foam.Clear(gtx, gty);
        Ownership.Clear(gtx, gty);
        Waves.ForgetCell(gtx, gty);
        BlockEater.Clear(gtx, gty);
        Blight.Clear(gtx, gty);
        Rot.Clear(gtx, gty);
        RotOverlay.ClearDecaying(gtx, gty);
        if (Graph.TryGet(gtx, gty, TileZLayer.Mid, out var pending))
        {
            Graph.Remove(pending);
            _ghostsDirty = true;
        }
        NotifyTilePlaced(CellCenter(gtx, gty), originalType, TileZLayer.Mid);
    }

    // Advance every Growing sprout, finalize the complete ones (cell flips to
    // Solid, sprout dropped from the graph), then promote any Pending ghost that
    // the newly-solid cells now support.
    //
    // Finalization and promotion are two separate passes on purpose. Promoting
    // inside the finalize loop would let a ghost see only the neighbours that
    // happened to be committed earlier in the batch, so a ghost supported from
    // two sides would promote with one face and grow asymmetrically. Committing
    // the whole ring first means every ghost sees the same completed ring, which
    // is what makes the build expand as a symmetric shell.
    // The part of TickSprouts an avalanche's FOOTPRINT depends on, and nothing else: the
    // clocks, the wave registries, the crystal front (a pending crystal seeds beside a
    // grown one, so a crystal wave only advances as this ticks) and the mass bleed. For
    // Drawing/AvalancheForecast.cs, which emulates a ball's flight and deposits to learn
    // which cells it will claim. Sprout growth, foam, rot, blight, roots, fluids and
    // ownership do not decide that - cells are tagged when requested, not when grown - and
    // are most of a terrain tick's cost. Keep the order in step with TickSprouts.
    public void TickWaveFront(float dt)
    {
        SproutClock += dt;
        TerrainFrame++;
        Waves.Tick(SproutClock);
        Crystals.Tick(this, TerrainFrame);
        Mass.Tick(dt);
    }

    public void TickSprouts(float dt, Func<int, int, bool> isCellOccupied = null,
                            Func<int, int, bool> isThornCellBlocked = null)
    {
        // Foam decay runs unconditionally each frame — its lifecycle is
        // independent of sprout finalization. Do it first so a foam cell that
        // expires this frame is broken before subsequent passes (impact / damage)
        // try to read it as solid.
        // The avalanche schedule clock advances with the sprouts it gates.
        SproutClock += dt;
        TerrainFrame++;
        Waves.Tick(SproutClock);
        Ownership.Tick(this);
        // Spike seeds that finished seed+flash expire this frame, arming their spike tile
        // (before SpikeContactSystem runs later in the step, so a grown spike bites at once).
        SpikeSeeds.Tick(TerrainFrame);
        // ── Thorns ── each due patch requests one more spike (after the seed tick, so a
        // new thorn starts its own arming telegraph this frame).
        Thorns.Tick(this, TerrainFrame, isThornCellBlocked);
        // Crystal wave front: pending crystals beside a grown one seed this frame.
        Crystals.Tick(this, TerrainFrame);

        Foam.Tick(dt, _breakCellAction);
        // ── Block-eater ── chew + spread (may break cells through DamageCell).
        BlockEater.Tick(this, TerrainFrame);
        // ── Root blight ── cancel player sprouts in zones, eat doomed player blocks.
        Blight.Tick(this, TerrainFrame);
        // ── Thorn rot ── root, spread, eat (may break cells through DamageCell).
        Rot.Tick(this, TerrainFrame);
        // ── Living roots ── regenerate broken living-root blocks back to Solid.
        LivingRoots.Tick(this, TerrainFrame, isCellOccupied);
        // ── Destructive rot overlay ── rapidly decay placed blocks touching rot-infested blocks.
        RotOverlay.Tick(this, TerrainFrame);
        // Bleed stale partial build mass so the table stays bounded (see TileMassField).
        Mass.Tick(dt);
        // ── Fluids ── one double-buffered step every Fluids.StepFrames (World/Fluids.cs).
        Fluids.Tick(this, TerrainFrame);

        // Deferred cleanup from breaks (including Foam's, above): ghosts that are
        // no longer connected to anything that could ever support them.
        PruneOrphanedGhosts();

        List<TileSproutNode> finalize = null;
        foreach (var n in Graph.Growing)
        {
            n.Age += dt;
            if (n.IsComplete)
                (finalize ??= new List<TileSproutNode>()).Add(n);
        }

        if (finalize != null)
        {
            // Pass 1 — commit the completed ring.
            foreach (var n in finalize)
            {
                if (_dict.TryGetValue(n.ChunkPos, out var chunk))
                {
                    if (n.Layer == TileZLayer.Mid)
                        WriteTile(chunk, n.Tx, n.Ty, TileState.Solid, chunk.Tiles[n.Tx, n.Ty].Type, null);
                    else
                        WriteZTile(chunk, n.Tx, n.Ty, n.Layer, TileState.Solid, ZCells(chunk, n.Layer)[n.Tx, n.Ty].Type);
                }
                // Foam tiles get a decay timer registered the moment they finalize;
                // see FoamDecay. Other types never enter the decay map.
                if (n.Type == TileType.Foam)
                    Foam.Register(n.Gtx, n.Gty, n.Layer);
                // Boss-laid terrain decays too (SproutSource.Boss), on the same timer table.
                else if (n.Source == SproutSource.Boss)
                    Foam.Register(n.Gtx, n.Gty, n.Layer, BossTileLifetime);
                // Age crossed Lifetime this tick; pass 2 carries the overshoot
                // (Age − Lifetime ∈ [0, dt)) into each child's starting Age so growth
                // is continuous across the handoff instead of resuming from t=0 (which
                // would put the new volumes exactly atop the just-Solid cells for one
                // frame). Graph.Remove leaves the node's Age/Lifetime readable.
                Graph.Remove(n);
            }

            // Pass 1b — before any Pass 2 promotions query AllowedSolidFaces, mark any
            // later-placed finalizing sprout (or a foreign-owner sprout beside an outline
            // still waiting on its own earlier nodes) as a deferred face on adjacent
            // earlier Pending outlines. Keeps promotion independent of `finalize` order
            // and guarantees no later block ever promotes an outline backwards.
            foreach (var n in finalize)
            foreach (var face in TileSproutNode.FaceOrder)
            {
                var o = TileSproutNode.FaceOffset(face);
                int cgtx = n.Gtx + o.X, cgty = n.Gty + o.Y;
                if (!Graph.TryGet(cgtx, cgty, n.Layer, out var ghost)) continue;
                if (ghost.Status != TileSproutStatus.Pending || !ghost.WaveId.IsNone) continue;
                if (n.PlaceOrder > ghost.PlaceOrder
                    || (n.Owner != ghost.Owner && HasEarlierLiveNeighbour(ghost)))
                {
                    ghost.DeferredSolidFaces |= TileSproutNode.FaceTowards(cgtx, cgty, n.Gtx, n.Gty);
                }
            }

            // Pass 2 — promote every ghost adjacent to a cell that just solidified.
            // O(4) per completed sprout, so no scan over the ghost set. Wave-tagged
            // ghosts additionally wait for the schedule gate; manual ghosts promote only
            // forward in placement order (never backwards from a later-placed sprout, and
            // never ahead of an earlier live same-owner neighbour).
            foreach (var n in finalize)
            foreach (var face in TileSproutNode.FaceOrder)
            {
                var o = TileSproutNode.FaceOffset(face);
                int cgtx = n.Gtx + o.X, cgty = n.Gty + o.Y;
                if (!Graph.TryGet(cgtx, cgty, n.Layer, out var ghost)) continue;
                if (ghost.Status != TileSproutStatus.Pending) continue;
                if (!WaveDue(ghost)) continue;

                SproutFaces promoteFaces;
                if (ghost.WaveId.IsNone)
                {
                    if (n.PlaceOrder > ghost.PlaceOrder) continue;
                    if (HasEarlierLiveNeighbour(ghost)) continue;
                    promoteFaces = AllowedSolidFaces(ghost);
                }
                else
                {
                    promoteFaces = SolidFaces(cgtx, cgty, ghost.Layer);
                }

                // Carry THIS parent's leftover: with per-source speeds a ring no longer
                // shares one clock, so the ring-wide max would over-advance a slow
                // neighbour's children. Materializes the chunk + tile state.
                PromoteGhost(ghost, promoteFaces, MathF.Max(0f, n.Age - n.Lifetime));
            }
        }

        // Pass 3 — the avalanche due-scan (AVALANCHE_RIDING_V2 Part 3), plus fallback
        // promotion for any manual Pending ghost whose blocking earlier neighbour was
        // cancelled/pruned after another valid earlier parent had already solidified.
        // Linear over live ghosts, which only exist while something is building;
        // iteration order is the Pending list's insertion order, deterministic and
        // restore-preserved.
        if (Graph.Pending.Count > 0)
        {
            _dueScratch.Clear();
            foreach (var g in Graph.Pending)
            {
                if (!g.WaveId.IsNone)
                {
                    if (WaveDue(g)) _dueScratch.Add(g);
                }
                else if (!HasEarlierLiveNeighbour(g)
                         && (AllowedSolidFaces(g) != SproutFaces.None || AnchorFor(g.Gtx, g.Gty, g.Layer) != null))
                {
                    _dueScratch.Add(g);
                }
            }
            foreach (var ghost in _dueScratch)
            {
                if (ghost.Status != TileSproutStatus.Pending) continue;
                if (!ghost.WaveId.IsNone)
                {
                    // Start age carries how far past due this tick overran, mirroring
                    // pass 2's overshoot carry: growth is continuous against the schedule.
                    float late = MathF.Min(
                        SproutClock - (ghost.RequestTime + MovementConfig.Current.AvalancheSurfaceLag), dt);
                    // No support yet: stays pending for pass 2 / a later scan.
                    PromoteGhost(ghost, SolidFaces(ghost.Gtx, ghost.Gty, ghost.Layer), MathF.Max(0f, late));
                }
                else
                {
                    if (HasEarlierLiveNeighbour(ghost)) continue;
                    PromoteGhost(ghost, AllowedSolidFaces(ghost), 0f);
                }
            }
        }
    }

    // The avalanche schedule gate: untagged nodes are always due (today's rules);
    // a wave-tagged node is due once the clock passes its recorded request moment
    // plus the surfacing lag. Replaying the recorded deposition order is what keeps
    // growth sweeping WITH the wave instead of racing ahead of it (and is the whole
    // back-ignition fix — a far wall can only parent its neighbours on schedule).
    private bool WaveDue(TileSproutNode n)
        => n.WaveId.IsNone
        || SproutClock >= n.RequestTime + MovementConfig.Current.AvalancheSurfaceLag;

    private readonly List<TileSproutNode> _dueScratch = new();

    // A cell was cleared. Any Growing sprout that was pushing out of it loses that
    // face; a sprout that loses its last face has nothing left to grow from and is
    // cancelled outright (its cell reverts to Empty). Called from BreakCell, so
    // it's O(4) per break rather than a sweep — and it has to be immediate,
    // because physics reads the face volumes every step.
    //
    // Layers: faces are same-layer, so only layer z's neighbours lose one. A same-cell
    // sprout on another layer anchored on z moves to another Solid layer of the cell or
    // is cancelled; an anchored sprout's (visual) faces are never support.
    private void DropSupportFor(int gtx, int gty, TileZLayer z = TileZLayer.Mid)
    {
        _ghostsDirty = true;   // a break can orphan ghosts; swept next TickSprouts

        foreach (var face in TileSproutNode.FaceOrder)
        {
            var o = TileSproutNode.FaceOffset(face);
            int ngtx = gtx + o.X, ngty = gty + o.Y;
            if (!Graph.TryGet(ngtx, ngty, z, out var n)) continue;
            if (n.Status != TileSproutStatus.Growing) continue;
            if (n.AnchorLayer != null) continue;

            // The face of the neighbour that points back at the broken cell.
            n.Faces &= ~TileSproutNode.FaceTowards(ngtx, ngty, gtx, gty);
            if (n.Faces != SproutFaces.None) continue;
            CancelUnsupportedSprout(n);
        }

        foreach (var other in StackOrder)
        {
            if (other == z) continue;
            if (!Graph.TryGet(gtx, gty, other, out var a)) continue;
            if (a.Status != TileSproutStatus.Growing || a.AnchorLayer != z) continue;
            a.AnchorLayer = AnchorFor(gtx, gty, other);
            if (a.AnchorLayer == null) CancelUnsupportedSprout(a);
        }
    }

    // Cancel a Growing sprout that lost all support: empty its cell on its layer, drop
    // its claim and (mid only) its avalanche cell. No break event.
    private void CancelUnsupportedSprout(TileSproutNode n)
    {
        if (_dict.TryGetValue(n.ChunkPos, out var chunk))
        {
            if (n.Layer == TileZLayer.Mid)
                WriteTile(chunk, n.Tx, n.Ty, TileState.Empty, chunk.Tiles[n.Tx, n.Ty].Type, null);
            else
                WriteZTile(chunk, n.Tx, n.Ty, n.Layer, TileState.Empty, default);
        }
        Ownership.Clear(n.Gtx, n.Gty, n.Layer);
        if (n.Layer == TileZLayer.Mid) Waves.ForgetCell(n.Gtx, n.Gty);
        Graph.Remove(n);
    }

    // A ghost is only ever going to grow if it can reach something that can
    // support it — a Solid cell or a Growing sprout — through a chain of ghosts.
    // Anything else (a ring of ghosts left floating after the terrain under it was
    // destroyed) can never promote, so it's deleted.
    //
    // This is a flood fill over the ghost set, but it only runs when a break or a
    // sprout cancellation set the dirty flag, so steady-state cost is zero.
    private void PruneOrphanedGhosts()
    {
        if (!_ghostsDirty) return;
        _ghostsDirty = false;
        if (Graph.Pending.Count == 0) return;

        var reachable = new HashSet<(int, int, TileZLayer)>();
        var queue = new Queue<TileSproutNode>();

        // Seeds: ghosts directly touching a Solid cell or a Growing sprout on their own
        // layer, or sitting on a Solid same-cell anchor.
        foreach (var g in Graph.Pending)
        {
            if (!TouchesSupport(g)) continue;
            if (reachable.Add((g.Gtx, g.Gty, g.Layer))) queue.Enqueue(g);
        }

        while (queue.Count > 0)
        {
            var g = queue.Dequeue();
            foreach (var face in TileSproutNode.FaceOrder)
            {
                var o = TileSproutNode.FaceOffset(face);
                if (!Graph.TryGet(g.Gtx + o.X, g.Gty + o.Y, g.Layer, out var nb)) continue;
                if (nb.Status != TileSproutStatus.Pending) continue;
                // Manual outlines only inherit support forward in placement order, never
                // backwards from a later-placed ghost or across a foreign owner while
                // still waiting on their own earlier nodes.
                if (nb.WaveId.IsNone
                    && (g.PlaceOrder > nb.PlaceOrder
                        || (g.Owner != nb.Owner && HasEarlierLiveNeighbour(nb))))
                    continue;
                if (reachable.Add((nb.Gtx, nb.Gty, nb.Layer))) queue.Enqueue(nb);
            }
        }

        Graph.PrunePending(reachable);

        bool TouchesSupport(TileSproutNode g)
        {
            if (AnchorFor(g.Gtx, g.Gty, g.Layer) != null) return true;
            if (g.WaveId.IsNone)
            {
                if (AllowedSolidFaces(g) != SproutFaces.None) return true;
                foreach (var face in TileSproutNode.FaceOrder)
                {
                    var o = TileSproutNode.FaceOffset(face);
                    if (Graph.TryGet(g.Gtx + o.X, g.Gty + o.Y, g.Layer, out var nb)
                        && nb.Status == TileSproutStatus.Growing
                        && nb.PlaceOrder < g.PlaceOrder
                        && (nb.Owner == g.Owner || !HasEarlierLiveNeighbour(g)))
                        return true;
                }
                return false;
            }
            foreach (var face in TileSproutNode.FaceOrder)
            {
                var o = TileSproutNode.FaceOffset(face);
                int ngtx = g.Gtx + o.X, ngty = g.Gty + o.Y;
                if (GetCellState(ngtx, ngty, g.Layer) == TileState.Solid) return true;
                if (Graph.TryGet(ngtx, ngty, g.Layer, out var nb) && nb.Status == TileSproutStatus.Growing)
                    return true;
            }
            return false;
        }
    }

    // An ATTACK reached the spike tile at (gtx, gty): add its body damage, once per attack,
    // and knock the spike off when it has absorbed TileSpikeWear.Toughness. Pokes take two,
    // mids and heavies one. No-op on anything but a spike tile (armed or still seeding).
    // Returns true if the spike came off.
    public bool HitSpike(int gtx, int gty, int hitId, float bodyDamage)
    {
        if (bodyDamage <= 0f || GetCellState(gtx, gty) != TileState.Spike) return false;
        if (!SpikeWear.Absorb(gtx, gty, hitId, bodyDamage)) return false;
        ClearSpike(gtx, gty);
        return true;
    }

    // Apply `amount` damage to (gtx, gty). No-op on Empty/Sprouting cells (sprout
    // damage is deferred — see DAMAGE_HURTBOX_PLAN.md). Returns true if the tile
    // crossed the break threshold and was cleared this call.
    public bool DamageCell(int gtx, int gty, float amount)
        => DamageCell(gtx, gty, amount, Vector2.Zero, 0f);

    // Overload carrying cosmetic break direction & hit intensity forwarded to
    // OnTileBrokenImpact when this call breaks the tile. Does not affect sim state.
    public bool DamageCell(int gtx, int gty, float amount, Vector2 impactDir, float impactIntensity = 0f)
    {
        if (amount <= 0f) return false;
        var state = GetCellState(gtx, gty);
        // Raw tile damage (explosions, the siege lance, impacts — everything that is not an
        // attack with a body number) knocks a spike tile off outright, armed or still
        // seeding. Attacks go through HitSpike instead. Breaking the block it clings to
        // takes it too (BreakCell).
        if (state == TileState.Spike)
        {
            if (amount > 0f) ClearSpike(gtx, gty);
            return false;
        }
        if (state != TileState.Solid) return false;
        // Lookup the cell's material type and thorn-infestation state so TileDamage can
        // compare accumulated damage against its effective max HP (-80% when infested).
        var type = GetCellType(gtx, gty);
        if (TileTypes.IsUnbreakableWall(type)) return false;
        // ── Thorns ── a block with a thorn-patch spike on any face is reinforced. Every
        // tile damage source lands here, so none is exempt; hand-placed spikes aren't in
        // the patch table and don't reinforce.
        if (Thorns.Reinforces(gtx, gty)) amount *= ThornPatches.ReinforceDamageScale;
        if (!Damage.ApplyDamage(gtx, gty, amount, type, Rot.Has(gtx, gty))) return false;
        return BreakCell(gtx, gty, impactDir, impactIntensity);
    }

    // DamageCell on one layer. Mid is exactly DamageCell. On -1/+1: no-op unless the
    // cell is Solid there; crossing the block's MaxHP breaks it (BreakCellAtLayer). No
    // thorn reinforcement or rot off the mid plane.
    public bool DamageCellAtLayer(int gtx, int gty, TileZLayer z, float amount,
                                  Vector2 impactDir = default, float impactIntensity = 0f)
    {
        if (amount <= 0f) return false;
        if (z == TileZLayer.Mid) return DamageCell(gtx, gty, amount, impactDir, impactIntensity);
        if (GetCellState(gtx, gty, z) != TileState.Solid) return false;
        var type = GetCellType(gtx, gty, z);
        if (TileTypes.IsUnbreakableWall(type)) return false;
        if (!Damage.ApplyDamage(gtx, gty, z, amount, TileDamage.MaxHPFor(type))) return false;
        return BreakCellAtLayer(gtx, gty, z, impactDir, impactIntensity);
    }

    // Top-block-first damage for a stacked cell (D2): +1, then 0, then -1. The topmost
    // Solid block takes the hit; if that breaks it, what was left after paying its
    // remaining HP carries on to the next Solid block down, so a leaf never armours the
    // dirt behind it, while a weak hit stops at the leaf. Thorn reinforcement and rot
    // apply on the mid plane only. Non-Solid layers (empty, sprouting) pass the hit on;
    // a mid spike the hit reaches is knocked off, as DamageCell does.
    //   maxMaterialHp > 0 (Hitbox.TileMaxMaterialHP): a block above the cap stops the
    //     hit undamaged (so a capped hit that clears a leaf stops at the stone).
    //   midReachable false: the caller's reach test (TileReach) says z = 0 can't be hit
    //     here. A Solid mid block then stops the hit undamaged and unreported, and with
    //     an empty mid the hit goes on to -1.
    // Returns true when any layer broke; `hit` says which and where the hit ended.
    public bool DamageCellStack(int gtx, int gty, float amount, out TileDamageHitSummary hit,
                                Vector2 impactDir = default, float impactIntensity = 0f,
                                float maxMaterialHp = 0f, bool midReachable = true)
    {
        hit = default;
        float remaining = amount;
        if (remaining <= 0f) return false;
        foreach (var z in StackOrder)
        {
            var state = GetCellState(gtx, gty, z);
            if (z == TileZLayer.Mid)
            {
                if (!midReachable)
                {
                    if (state == TileState.Solid) break;
                    continue;
                }
                if (state == TileState.Spike)
                {
                    if (remaining > 0f) ClearSpike(gtx, gty);
                    continue;
                }
            }
            if (state != TileState.Solid) continue;

            var type    = GetCellType(gtx, gty, z);
            float maxHp = MaxHPFor(gtx, gty, type, z);
            hit.Struck = true;
            hit.Layer  = z;
            hit.Type   = type;
            hit.MaxHp  = maxHp;
            if (maxMaterialHp > 0f && maxHp > maxMaterialHp)
            {
                hit.Stopped = true;
                hit.Capped  = true;
                break;
            }
            if (TileTypes.IsUnbreakableWall(type))
            {
                hit.Stopped = true;
                break;
            }
            float scale = z == TileZLayer.Mid && Thorns.Reinforces(gtx, gty) ? ThornPatches.ReinforceDamageScale : 1f;
            float toBreak = MathF.Max(0f, maxHp - Damage.Get(gtx, gty, z)) / scale;
            if (!Damage.ApplyDamage(gtx, gty, z, remaining * scale, maxHp))
            {
                hit.Stopped = true;
                break;
            }
            BreakCellAtLayer(gtx, gty, z, impactDir, impactIntensity);
            hit.BrokenMask |= TileDamageHitSummary.Bit(z);
            remaining = MathF.Max(0f, remaining - toBreak);
            if (remaining <= 0f) break;
        }
        return hit.BrokenMask != 0;
    }

    public bool DamageCellStack(int gtx, int gty, float amount,
                                Vector2 impactDir = default, float impactIntensity = 0f,
                                float maxMaterialHp = 0f, bool midReachable = true)
        => DamageCellStack(gtx, gty, amount, out _, impactDir, impactIntensity, maxMaterialHp, midReachable);

    // BreakCell on one layer. Mid is exactly BreakCell. On -1/+1 it clears a Solid or
    // Sprouting cell and only that layer's damage, ownership, foam and sprout entries;
    // the mid-plane tables (charge, avalanche cells, eater, blight, rot, spikes) are not
    // touched. Fires OnTileBroken like BreakCell.
    public bool BreakCellAtLayer(int gtx, int gty, TileZLayer z,
                                 Vector2 impactDir = default, float impactIntensity = 0f)
    {
        if (z == TileZLayer.Mid) return BreakCell(gtx, gty, impactDir, impactIntensity);
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        if (!_dict.TryGetValue(chunkPos, out var chunk)) return false;
        var cell = ZCells(chunk, z)[tx, ty];
        if (cell.State == TileState.Sprouting)
        {
            if (Graph.TryGet(gtx, gty, z, out var node)) Graph.Remove(node);
        }
        else if (cell.State != TileState.Solid) return false;
        WriteZTile(chunk, tx, ty, z, TileState.Empty, default);
        Damage.Clear(gtx, gty, z);
        Ownership.Clear(gtx, gty, z);
        Foam.Clear(gtx, gty, z);
        DropSupportFor(gtx, gty, z);
        NotifyTileBroken(CellCenter(gtx, gty), cell.Type, impactDir, impactIntensity, z);
        return true;
    }

    // HarvestCell on one layer (a grab peeling the block into a clod). Only the mid plane
    // carries charge, so off it this is BreakCellAtLayer with wasCharged false.
    public bool HarvestCellAtLayer(int gtx, int gty, TileZLayer z, out bool wasCharged)
    {
        if (z == TileZLayer.Mid) return HarvestCell(gtx, gty, out wasCharged);
        wasCharged = false;
        return BreakCellAtLayer(gtx, gty, z);
    }

    // Clear a Solid cell to Empty and drop any residual damage entry. Returns true
    // if a tile actually changed. Body-side cleanup happens by the same query-driven
    // mechanism every other surface change relies on: collision-spawned
    // SurfaceDistance constraints get pruned next step via WorldHasSurface (which
    // goes through WorldQuery); state-owned FloatingSurfaceDistance contacts on
    // Standing/Crouched/WallSliding re-probe each frame and their CheckConditions
    // exits when the probe fails.
    public bool BreakCell(int gtx, int gty)
        => BreakCell(gtx, gty, Vector2.Zero, 0f);

    // Overload carrying cosmetic break direction & hit intensity for OnTileBrokenImpact.
    public bool BreakCell(int gtx, int gty, Vector2 impactDir, float impactIntensity = 0f)
    {
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        if (!_dict.TryGetValue(chunkPos, out var chunk)) return false;
        // A Sprouting cell is destructible too. It used to be exempt purely because the
        // guard tested IsSolid (== State.Solid), so the one tile a body can be actively
        // crushed by was the one tile nothing could break. Cancel the node first: its
        // face volumes are live physics shapes read every step, so leaving it in
        // Graph.Growing would keep the shape colliding after the cell went Empty.
        if (chunk.Tiles[tx, ty].State == TileState.Sprouting)
        {
            var sproutType = CancelSproutCell(chunk, tx, ty, gtx, gty);
            NotifyTileBroken(CellCenter(gtx, gty), sproutType, impactDir, impactIntensity, TileZLayer.Mid);
            return true;
        }
        if (!chunk.Tiles[tx, ty].IsSolid) return false;
        var brokenType = chunk.Tiles[tx, ty].Type;
        // Empty the cell (journaled). Type is preserved in the prior-state record so a
        // restore brings the material back; the live cell's Type is irrelevant once Empty.
        WriteTile(chunk, tx, ty, TileState.Empty, brokenType, null);
        Damage.Clear(gtx, gty);
        NoteChargedBreak(gtx, gty);
        Charge.Clear(gtx, gty);
        Ownership.Clear(gtx, gty);
        Waves.ForgetCell(gtx, gty);
        BlockEater.Clear(gtx, gty);   // ── Block-eater ──
        Blight.Clear(gtx, gty);       // ── Root blight ──
        Rot.Clear(gtx, gty);          // ── Thorn rot ──
        RotOverlay.ClearDecaying(gtx, gty);
        // LivingRoots & RotOverlay._infested deliberately survive BreakCell.
        LivingRoots.OnCellBroken(gtx, gty, brokenType, TerrainFrame);
        // Spikes clinging only to this cell fall with it (no refund: see TileSpikeSeeds).
        ClearOrphanedSpikesAround(gtx, gty);
        // Foam decay entry (if any) is invalidated by the break — without this,
        // a foam tile broken early would still trigger another BreakCell when
        // its timer expires (no-op on an empty cell, but a needless call).
        // Unconditional: boss-laid stone/dirt carries a timer too (SproutSource.Boss).
        Foam.Clear(gtx, gty);
        // Sprouts growing out of this cell just lost that face (and are cancelled
        // if it was their last one); ghosts get swept next tick.
        DropSupportFor(gtx, gty);
        NotifyTileBroken(CellCenter(gtx, gty), brokenType, impactDir, impactIntensity, TileZLayer.Mid);
        return true;
    }

    private void NotifyTileBroken(Vector2 center, TileType type, Vector2 impactDir, float impactIntensity,
                                  TileZLayer layer = TileZLayer.Mid)
    {
        OnTileBroken?.Invoke(center, type);
        if (OnTileBrokenImpact == null) return;
        float lenSq = impactDir.LengthSquared();
        var dir = float.IsFinite(lenSq) && lenSq > 1e-6f ? impactDir / MathF.Sqrt(lenSq) : Vector2.Zero;
        float intensity = float.IsFinite(impactIntensity) && impactIntensity > 0f ? impactIntensity : 0f;
        OnTileBrokenImpact.Invoke(center, type, dir, intensity, layer);
    }

    // The Sprouting half of BreakCell minus the OnTileBroken event: cancel the node, empty
    // the cell (journaled) and clean every side table exactly as a break would. Returns
    // the sprout's material.
    private TileType CancelSproutCell(Chunk chunk, int tx, int ty, int gtx, int gty)
    {
        var node = chunk.Tiles[tx, ty].Sprout;
        var sproutType = chunk.Tiles[tx, ty].Type;
        if (node != null) Graph.Remove(node);
        WriteTile(chunk, tx, ty, TileState.Empty, sproutType, null);
        Damage.Clear(gtx, gty);
        NoteChargedBreak(gtx, gty);
        Charge.Clear(gtx, gty);
        Ownership.Clear(gtx, gty);
        Waves.ForgetCell(gtx, gty);
        RotOverlay.ClearDecaying(gtx, gty);
        DropSupportFor(gtx, gty);
        return sproutType;
    }

    // Quiet sprout cancel for the root blight: same cleanup as BreakCell on a Sprouting
    // cell, but no OnTileBroken, so steady painting in a zone does not spray break debris
    // and sound every frame (RootBlightRenderer draws the snatch instead). False when the
    // cell is not Sprouting.
    public bool CancelSproutQuiet(int gtx, int gty, out TileType type)
    {
        type = default;
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        if (!_dict.TryGetValue(chunkPos, out var chunk)) return false;
        if (chunk.Tiles[tx, ty].State != TileState.Sprouting) return false;
        type = CancelSproutCell(chunk, tx, ty, gtx, gty);
        return true;
    }

    // Level-editor write (CreativeMode): set a cell to Solid `type`, or to Empty, with no
    // support rule, no sprout growth and no OnTileBroken (an edit, not destruction — no
    // debris, no sound). Journaled through WriteTile like every other mutation, and it
    // clears the cell's side tables (damage / charge / foam timer / a live sprout) so the
    // result is exactly what a level file would load. Returns true if the cell changed.
    //
    // Layers: a Solid write goes on `layer`, or on the material's default layer
    // (TileTypes.DefaultZLayer); a material not allowed there is refused (false). An
    // Empty write with no layer means the mid plane, as it always has (EditorEraseTop
    // peels a stack top-first). Off the mid plane only that layer's damage, foam,
    // ownership and sprout entries are cleared.
    public bool EditorSetCell(int gtx, int gty, TileState state, TileType type, TileZLayer? layer = null)
    {
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        if (state is TileState.Sprouting or TileState.Spike) throw new ArgumentException("editor writes Solid or Empty", nameof(state));
        var z = layer ?? (state == TileState.Empty ? TileZLayer.Mid : TileTypes.DefaultZLayer(type));
        if (state == TileState.Solid && !TileTypes.AllowedOn(type, z)) return false;
        if (z != TileZLayer.Mid) return EditorSetZCell(gtx, gty, z, state, type);
        Chunk chunk;
        if (state == TileState.Empty)
        {
            if (!_dict.TryGetValue(chunkPos, out chunk)) return false;
        }
        else chunk = GetOrCreateChunk(chunkPos);

        ref var t = ref chunk.Tiles[tx, ty];
        if (t.State == state && (state == TileState.Empty || t.Type == type)) return false;
        if (t.State == TileState.Sprouting && t.Sprout != null) Graph.Remove(t.Sprout);
        WriteTile(chunk, tx, ty, state, state == TileState.Empty ? t.Type : type, null);
        Damage.Clear(gtx, gty);
        Charge.Clear(gtx, gty);
        Foam.Clear(gtx, gty);
        Ownership.Clear(gtx, gty);   // an edit is level data: nobody owns it
        Waves.ForgetCell(gtx, gty);
        BlockEater.Clear(gtx, gty);   // ── Block-eater ──
        Blight.Clear(gtx, gty);       // ── Root blight ──
        Rot.Clear(gtx, gty);          // ── Thorn rot ──
        RotOverlay.ClearDecaying(gtx, gty);
        if (state == TileState.Empty) { DropSupportFor(gtx, gty); ClearOrphanedSpikesAround(gtx, gty); }
        return true;
    }

    private bool EditorSetZCell(int gtx, int gty, TileZLayer z, TileState state, TileType type)
    {
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        Chunk chunk;
        if (state == TileState.Empty)
        {
            if (!_dict.TryGetValue(chunkPos, out chunk)) return false;
        }
        else chunk = GetOrCreateChunk(chunkPos);

        var t = ZCells(chunk, z)[tx, ty];
        if (t.State == state && (state == TileState.Empty || t.Type == type)) return false;
        if (t.State == TileState.Sprouting && Graph.TryGet(gtx, gty, z, out var node)) Graph.Remove(node);
        WriteZTile(chunk, tx, ty, z, state, type);
        Damage.Clear(gtx, gty, z);
        Foam.Clear(gtx, gty, z);
        Ownership.Clear(gtx, gty, z);   // an edit is level data: nobody owns it
        if (state == TileState.Empty) DropSupportFor(gtx, gty, z);
        return true;
    }

    // Editor erase of the topmost occupied layer of a cell (+1, then 0, then -1), the
    // same order combat destroys a stack in. False when every layer is empty.
    public bool EditorEraseTop(int gtx, int gty)
    {
        foreach (var z in StackOrder)
            if (GetCellState(gtx, gty, z) != TileState.Empty)
                return EditorSetCell(gtx, gty, TileState.Empty, GetCellType(gtx, gty, z), z);
        return false;
    }

    // Editor write for fluid cells (CreativeMode): placing fluid clears any solid block in
    // the cell first and materializes the chunk if needed; clearing fluid (0) leaves solid
    // blocks untouched. Returns true when anything in the cell changed.
    public bool EditorSetFluid(int gtx, int gty, byte fluid)
    {
        var (chunkPos, tx, ty) = GlobalCellToChunkLocal(gtx, gty);
        if (fluid == Fluid.None)
        {
            if (!_dict.TryGetValue(chunkPos, out var existing)) return false;
            if (existing.Tiles[tx, ty].Fluid == Fluid.None) return false;
            return SetCellFluid(gtx, gty, Fluid.None);
        }

        var chunk = GetOrCreateChunk(chunkPos);
        bool changed = false;
        if (!chunk.Tiles[tx, ty].State.IsOpen())
            changed |= EditorSetCell(gtx, gty, TileState.Empty, chunk.Tiles[tx, ty].Type);
        changed |= SetCellFluid(gtx, gty, fluid);
        return changed;
    }

    // Queue a blast if the cell about to go Empty was charged. Called from BreakCell
    // immediately BEFORE Charge.Clear, which is the last moment the flag still exists.
    // Take a cell out of the world by HARVESTING it (a block grab peeling it into a
    // clod) rather than destroying it: a charged cell's charge leaves with the block
    // instead of detonating where it stood (ChargedBlast) — the clod cashes it in on
    // impact. Otherwise identical to BreakCell. wasCharged reports what was carried off.
    public bool HarvestCell(int gtx, int gty, out bool wasCharged)
    {
        wasCharged = Charge.IsCharged(gtx, gty);
        // Lift the charge first so BreakCell's NoteChargedBreak sees an ordinary cell.
        if (wasCharged) Charge.Clear(gtx, gty);
        if (BreakCell(gtx, gty)) return true;
        if (wasCharged) Charge.Set(gtx, gty);      // nothing taken: the charge stays put
        wasCharged = false;
        return false;
    }

    private void NoteChargedBreak(int gtx, int gty)
    {
        if (Charge.IsCharged(gtx, gty)) _chargedBreaks.Add(CellCenter(gtx, gty));
    }


    public void TrimJournalBefore(int mark) => _journal.TrimBefore(mark);

    // Order-independent 64-bit fingerprint of all snapshotted terrain state: the
    // incrementally-maintained dense-grid TerrainHash plus every sparse side-table
    // and clock. Each table is XOR-accumulated so dictionary bucket reordering across
    // snapshot restores cannot cause false desyncs. All loops walk concrete collection
    // types (zero boxed enumerators).
    public ulong ChecksumTerrain()
    {
        ulong t = TerrainHash;
        static ulong CellF(int gtx, int gty, float v, ulong salt)
        {
            ulong k = (ulong)(uint)gtx * 0x9E3779B97F4A7C15UL
                    ^ (ulong)(uint)gty * 0xC2B2AE3D27D4EB4FUL
                    ^ (ulong)(uint)BitConverter.SingleToInt32Bits(v) * 0x165667B19E3779F9UL
                    ^ salt;
            k ^= k >> 33; k *= 0xFF51AFD7ED558CCDUL;
            return k ^ (k >> 33);
        }

        t ^= CellF(TerrainFrame, _nextSproutOrder, SproutClock, 0x7F);

        // Dense cell attributes (TileDamage across all 3 layers, TileCharge, LivingRoots
        // static flags/types/durations, and RotOverlay static flags) are already folded
        // incrementally into TerrainHash in O(1). Only sparse active side-tables remain here.
        if (Foam.Entries.Count > 0)
            foreach (var d in Foam.Entries) t ^= CellF(d.Key.gtx, d.Key.gty, d.Value, 0x02 ^ ZSalt(d.Key.z));
        if (SpikeSeeds.Entries.Count > 0)
            foreach (var d in SpikeSeeds.Entries) t ^= CellF(d.Key.gtx, d.Key.gty, d.Value, 0x09);
        if (SpikeWear.Entries.Count > 0)
            foreach (var d in SpikeWear.Entries)
                t ^= CellF(d.Key.gtx, d.Key.gty, d.Value.Wear, 0x1900UL ^ ((ulong)(uint)d.Value.LastHitId << 16));
        if (Crystals.Entries.Count > 0)
            foreach (var d in Crystals.Entries)
            {
                var c = d.Value;
                t ^= CellF(d.Key.gtx, d.Key.gty, c.SeededFrame,
                           0x0B ^ ((ulong)(uint)c.RequestFrame << 8) ^ ((ulong)(uint)c.Wave.Index << 32)
                                ^ ((ulong)(byte)c.Base << 48) ^ ((c.Root ? 1UL : 0UL) << 56)
                                ^ ((ulong)(uint)(c.BrokenFrame + 1) * 0x9E3779B1UL)
                                ^ ((ulong)(byte)c.Side.Faction << 60));
            }
        if (Crystals.TallyEntries.Count > 0)
            foreach (var d in Crystals.TallyEntries)
                t ^= CellF(d.Key.wave.Index, d.Key.victim.Index, d.Value.Dealt,
                           0x0C ^ ((ulong)(uint)d.Value.LastHitFrame << 16));
        if (Crystals.WaveEntries.Count > 0)
            foreach (var d in Crystals.WaveEntries)
                t ^= CellF(d.Key.Index, d.Key.Generation, d.Value.LastTouch,
                           0x0D ^ ((ulong)(byte)d.Value.Side.Faction << 8) ^ ((ulong)(uint)d.Value.Side.Team << 16));
        if (Crystals.NextManualWave != 1)
            t ^= CellF(Crystals.NextManualWave, 0, 0, 0x0E);
        if (Mass.Entries.Count > 0)
            foreach (var d in Mass.Entries)
                t ^= CellF(d.Key.gtx, d.Key.gty, d.Value.Amount,
                           0x04 ^ ((ulong)(uint)d.Value.Wave.Index << 16));
        var growing = Graph.Growing;
        for (int i = 0; i < growing.Count; i++)
        {
            var s = growing[i];
            t ^= CellF(s.Gtx, s.Gty, s.Age,
                       0x05 ^ ((ulong)(byte)s.Type << 8) ^ ((ulong)(uint)s.WaveId.Index << 16)
                            ^ ((ulong)(byte)s.Source << 48) ^ ((ulong)(uint)s.PlaceOrder * 0x9E3779B1UL)
                            ^ ZSalt(s.Layer) ^ AnchorSalt(s.AnchorLayer) ^ ((ulong)(byte)s.Faces << 40));
        }
        var pending = Graph.Pending;
        for (int i = 0; i < pending.Count; i++)
        {
            var s = pending[i];
            t ^= CellF(s.Gtx, s.Gty, s.RequestTime,
                       0x06 ^ ((ulong)(byte)s.Type << 8) ^ ((ulong)(uint)s.WaveId.Index << 16)
                            ^ ((ulong)(byte)s.Source << 48) ^ ((ulong)(byte)s.DeferredSolidFaces << 56)
                            ^ ((ulong)(uint)s.PlaceOrder * 0x9E3779B1UL) ^ ZSalt(s.Layer));
        }
        if (Waves.CellEntries.Count > 0)
            foreach (var d in Waves.CellEntries)
                t ^= CellF(d.Key.gtx, d.Key.gty, 0f,
                           0x0A ^ ((ulong)(uint)d.Value.Index << 16) ^ ((ulong)(uint)d.Value.Generation << 40));
        if (Waves.WaveEntries.Count > 0)
            foreach (var d in Waves.WaveEntries)
                t ^= CellF(d.Key.Index, d.Key.Generation, d.Value.LastTouch,
                           0x0E ^ ((ulong)(uint)BitConverter.SingleToInt32Bits(d.Value.Direction.X) << 8)
                                ^ ((ulong)(uint)BitConverter.SingleToInt32Bits(d.Value.Direction.Y) << 36));
        if (Ownership.Entries.Count > 0)
            foreach (var d in Ownership.Entries)
                t ^= CellF(d.Key.gtx, d.Key.gty, 0f,
                           0x08 ^ ((ulong)d.Value.Owner << 8) ^ ((ulong)(uint)d.Value.PlacedFrame << 16)
                                ^ ((ulong)(uint)d.Value.FadeFrames * 0x9E3779B1UL)
                                ^ ZSalt(d.Key.z));
        if (Thorns.CellEntries.Count > 0)
            foreach (var d in Thorns.CellEntries)
                t ^= CellF(d.Key.gtx, d.Key.gty, 0f, 0x31 ^ ((ulong)(uint)d.Value << 16));
        var patches = Thorns.Patches;
        for (int i = 0; i < patches.Count; i++)
        {
            var p = patches[i];
            t ^= CellF(p.SeedGtx, p.SeedGty, 0f,
                       0x32 ^ ((ulong)p.Team << 8) ^ ((ulong)(uint)p.Id << 16)
                            ^ ((ulong)(uint)p.NextGrowFrame * 0x9E3779B1UL)
                            ^ ((ulong)(uint)p.PlantedFrame << 40) ^ ((p.Spreading ? 1UL : 0UL) << 63));
        }
        if (BlockEater.Entries.Count > 0)
            foreach (var d in BlockEater.Entries)
            {
                var c = d.Value;
                t ^= CellF(d.Key.gtx, d.Key.gty, (float)(c.HeartGtx * 73856093 ^ c.HeartGty * 19349663 ^ c.PlantFrame),
                           0x1E ^ ((ulong)c.Team << 8) ^ ((ulong)c.From << 12) ^ ((ulong)(uint)c.InfectedFrame << 16));
            }
        if (Rot.Entries.Count > 0)
            foreach (var d in Rot.Entries)
            {
                var c = d.Value;
                t ^= CellF(d.Key.gtx, d.Key.gty, 0f,
                           0x51 ^ ((ulong)c.Team << 8) ^ ((c.Loose ? 1UL : 0UL) << 12) ^ ((ulong)c.From << 13)
                                ^ ((ulong)(uint)c.InfectedFrame * 0x9E3779B1UL)
                                ^ ((ulong)(uint)c.NextSide * 0xC2B2AE35UL)
                                ^ ((ulong)(uint)c.NextUp * 0x27D4EB2FUL)
                                ^ ((ulong)(uint)c.SrcGtx * 0x165667B19E3779F9UL)
                                ^ ((ulong)(uint)c.SrcGty * 0x85EBCA77C2B2AE63UL));
            }
        if (Rot.Roots.Count > 0)
            foreach (var d in Rot.Roots) t ^= CellF(d.Key.gtx, d.Key.gty, 0f, 0x52 ^ ((ulong)(uint)d.Value << 16));
        if (Blight.Doomed.Count > 0)
            foreach (var d in Blight.Doomed)
                t ^= CellF(d.Key.gtx, d.Key.gty, 0f, 0x2B ^ ((ulong)(uint)d.Value << 16));
        if (Blight.Snatched.Count > 0)
            foreach (var d in Blight.Snatched)
                t ^= CellF(d.Key.gtx, d.Key.gty, 0f,
                           0x2D ^ ((ulong)(byte)d.Value.Type << 8) ^ ((ulong)(uint)d.Value.Frame << 16));
        var zones = Blight.Zones;
        for (int i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            t ^= CellF(z.X, z.Y, (float)(z.Width * 65536 + z.Height), 0x2C);
        }
        if (LivingRoots.DefaultRegenFrames != LivingRootOverlay.InitialDefaultRegenFrames || LivingRoots.RawBroken.Count > 0)
        {
            t ^= CellF(LivingRoots.DefaultRegenFrames, LivingRoots.RawBroken.Count, 0f, 0x61);
            foreach (var d in LivingRoots.RawBroken)
                t ^= CellF(d.Key.gtx, d.Key.gty, 0f, 0x62 ^ ((ulong)(uint)(d.Value + 1) * 0x9E3779B1UL));
        }
        if (RotOverlay.DecayFrames != BlockRotOverlay.InitialDecayFrames || RotOverlay.RawDecaying.Count > 0)
        {
            t ^= CellF(RotOverlay.DecayFrames, RotOverlay.RawDecaying.Count, 0f, 0x63);
            foreach (var d in RotOverlay.RawDecaying)
                t ^= CellF(d.Key.gtx, d.Key.gty, 0f,
                           0x65 ^ ((ulong)(uint)d.Value.StartFrame << 16)
                                ^ ((ulong)(uint)d.Value.DurationFrames * 0xC2B2AE35UL));
        }
        return t;
    }

    private static ulong AnchorSalt(TileZLayer? a)
        => a is { } z ? 0x4000000000000000UL ^ (ZSalt(z) << 8) ^ (z == TileZLayer.Mid ? 0x1000UL : 0UL) : 0UL;

    // ── Snapshot / restore (roadmap goal 6) ─────────────────────────────────────
    // Dense tile grid: a journal mark (rewound on restore). Sparse side-structures:
    // value copies. Together these roll the whole terrain back to capture time.
    public TerrainSnapshot CaptureTerrain() => new()
    {
        JournalMark = _journal.Mark,
        Graph       = Graph.Capture(),
        SpikeSeeds  = SpikeSeeds.Capture(),
        SpikeWear   = SpikeWear.Capture(),
        Crystals    = Crystals.Capture(),
        Foam        = Foam.Capture(),
        Mass        = Mass.Capture(),
        Waves       = Waves.Capture(),
        WaveCells   = Waves.CaptureCells(),
        Ownership   = Ownership.Capture(),
        Thorns      = Thorns.Capture(),   // ── Thorns ──
        BlockEater  = BlockEater.Capture(),   // ── Block-eater ──
        Rot         = Rot.Capture(),          // ── Thorn rot ──
        Blight      = Blight.Capture(),       // ── Root blight ──
        LivingRoots = LivingRoots.Capture(),  // ── Living root active regen timers ──
        RotOverlay  = RotOverlay.Capture(),   // ── Destructive rot active decays ──
        FluidActive     = Fluids.Capture(),
        LavaFluidActive = Fluids.CaptureLava(),
        SproutClock = SproutClock,
        TerrainFrame = TerrainFrame,
        NextSproutOrder = _nextSproutOrder,
    };

    public void RestoreTerrain(TerrainSnapshot s)
    {
        // 1. Roll the dense grid + dense cell attributes (Flags, RegenType, RegenFrames,
        //    per-layer Damage) back by undoing journaled writes/creations past the mark.
        //    RevertTile clears Sprout refs (re-linked in step 3).
        _journal.RewindTo(s.JournalMark, RevertTile, RevertCellAttr, RevertDamage, DropChunk);

        // 2. Restore the sparse ephemeral structures by value.
        Graph.Restore(s.Graph);
        SpikeSeeds.Restore(s.SpikeSeeds);
        SpikeWear.Restore(s.SpikeWear);
        Crystals.Restore(s.Crystals);
        Foam.Restore(s.Foam);
        Mass.Restore(s.Mass);
        Waves.Restore(s.Waves, s.WaveCells);
        Ownership.Restore(s.Ownership);
        Thorns.Restore(s.Thorns);   // ── Thorns ──
        BlockEater.Restore(s.BlockEater);     // ── Block-eater ──
        Rot.Restore(s.Rot);                   // ── Thorn rot ──
        Blight.Restore(s.Blight);             // ── Root blight ──
        LivingRoots.Restore(s.LivingRoots);   // ── Living root active regen timers ──
        RotOverlay.Restore(s.RotOverlay);     // ── Destructive rot active decays ──
        Fluids.Restore(s.FluidActive);        // after the rewind: reverted writes must not leave wakes behind
        Fluids.RestoreLava(s.LavaFluidActive);
        SproutClock = s.SproutClock;
        TerrainFrame = s.TerrainFrame;
        _nextSproutOrder = s.NextSproutOrder;

        // 3. Re-link tile→sprout refs. Every Growing node's cell is Sprouting at the
        //    restored frame (grid and graph were captured together), so this rebuilds
        //    the Tile.Sprout pointers the journal deliberately didn't carry.
        foreach (var n in Graph.Growing)
            if (n.Layer == TileZLayer.Mid && _dict.TryGetValue(n.ChunkPos, out var chunk))
                chunk.Tiles[n.Tx, n.Ty].Sprout = n;

        // Support is derived from the grid, so a restored graph is self-consistent
        // by construction — but re-arm the sweep rather than trusting that the
        // captured frame's dirty flag was false.
        _ghostsDirty = true;
    }

    private void RevertTile(Point chunkPos, int tx, int ty, TileZLayer layer, TileState prevState, TileType prevType,
                            byte prevTeam, byte prevFluid)
    {
        if (!_dict.TryGetValue(chunkPos, out var chunk)) return;
        if (layer != TileZLayer.Mid)
        {
            ref var z = ref ZCells(chunk, layer)[tx, ty];
            TerrainHash ^= ZCellHash(chunkPos, tx, ty, layer, z.State, z.Type);
            z.State = prevState;
            z.Type  = prevType;
            TerrainHash ^= ZCellHash(chunkPos, tx, ty, layer, prevState, prevType);
            return;
        }
        ref var t = ref chunk.Tiles[tx, ty];
        TerrainHash ^= CellHash(chunkPos, tx, ty, t.State, t.Type, t.Team, t.Fluid);
        t.State  = prevState;
        t.Type   = prevType;
        t.Team   = prevTeam;
        t.Fluid  = prevFluid;
        t.Sprout = null;   // re-linked in RestoreTerrain step 3 if this cell is Sprouting
        TerrainHash ^= CellHash(chunkPos, tx, ty, prevState, prevType, prevTeam, prevFluid);
    }

    private void RevertCellAttr(Point chunkPos, int tx, int ty, CellFlags prevFlags, TileType prevRegenType, ushort prevRegenFrames)
    {
        if (!_dict.TryGetValue(chunkPos, out var chunk)) return;
        CellFlags curFlags = chunk.Flags[tx, ty];
        TileType  curType  = chunk.RegenType[tx, ty];
        ushort    curRegen = chunk.RegenFrames[tx, ty];
        TerrainHash ^= CellAttrHash(chunkPos, tx, ty, curFlags, curType, curRegen);
        chunk.Flags[tx, ty]       = prevFlags;
        chunk.RegenType[tx, ty]   = prevRegenType;
        chunk.RegenFrames[tx, ty] = prevRegenFrames;
        ApplyFlagCountDelta(chunk, curFlags, prevFlags);
        TerrainHash ^= CellAttrHash(chunkPos, tx, ty, prevFlags, prevRegenType, prevRegenFrames);
    }

    private void RevertDamage(Point chunkPos, int tx, int ty, TileZLayer layer, float prevDamage)
    {
        if (!_dict.TryGetValue(chunkPos, out var chunk)) return;
        var arr = DamageLayer(chunk, layer);
        float cur = arr[tx, ty];
        TerrainHash ^= CellDamageHash(chunkPos, tx, ty, layer, cur);
        arr[tx, ty] = prevDamage;
        bool wasPos = cur > 0f, isPos = prevDamage > 0f;
        if (wasPos != isPos)
        {
            int d = isPos ? 1 : -1;
            chunk.DamagedCount = (ushort)(chunk.DamagedCount + d);
            TotalDamagedCount += d;
        }
        TerrainHash ^= CellDamageHash(chunkPos, tx, ty, layer, prevDamage);
    }

    // ── Full dense capture (in-game recorder) ───────────────────────────────────
    // The journal-based snapshot above can't support free back-and-forth scrubbing
    // (RewindTo truncates history), so the recorder captures the whole dense grid each
    // frame instead. See DenseTerrainCapture for the rationale; these bypass the journal
    // entirely (the recorder never re-simulates, so no inverse-delta is needed).
    public DenseTerrainCapture CaptureDense()
    {
        var chunks = new DenseTerrainCapture.ChunkCells[_dict.Count];
        int idx = 0;
        foreach (var kv in _dict)
        {
            var chunk = kv.Value;
            var tiles = chunk.Tiles;
            var state = new TileState[Chunk.Size * Chunk.Size];
            var type  = new TileType[Chunk.Size * Chunk.Size];
            var team  = new byte[Chunk.Size * Chunk.Size];
            byte[] fluid = null;
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                {
                    int i = tx * Chunk.Size + ty;
                    state[i] = tiles[tx, ty].State;
                    type[i]  = tiles[tx, ty].Type;
                    team[i]  = tiles[tx, ty].Team;
                    if (tiles[tx, ty].Fluid != 0)
                        (fluid ??= new byte[Chunk.Size * Chunk.Size])[i] = tiles[tx, ty].Fluid;
                }
            var cc = new DenseTerrainCapture.ChunkCells { Pos = kv.Key, State = state, Type = type, Team = team, Fluid = fluid };
            CaptureZLayer(chunk.BackTiles,  out cc.BackState,  out cc.BackType);
            CaptureZLayer(chunk.FrontTiles, out cc.FrontState, out cc.FrontType);
            if (chunk.HasAnyFlags)
            {
                cc.Flags = new CellFlags[Chunk.Size * Chunk.Size];
                if (chunk.LivingRootCount > 0)
                {
                    cc.RegenType   = new TileType[Chunk.Size * Chunk.Size];
                    cc.RegenFrames = new ushort[Chunk.Size * Chunk.Size];
                }
                for (int tx = 0; tx < Chunk.Size; tx++)
                    for (int ty = 0; ty < Chunk.Size; ty++)
                    {
                        int i = tx * Chunk.Size + ty;
                        cc.Flags[i] = chunk.Flags[tx, ty];
                        if (cc.RegenType != null)
                        {
                            cc.RegenType[i]   = chunk.RegenType[tx, ty];
                            cc.RegenFrames[i] = chunk.RegenFrames[tx, ty];
                        }
                    }
            }
            if (chunk.DamagedCount > 0)
            {
                cc.DamageMid   = CaptureDamageLayer(chunk.DamageMid);
                cc.DamageBack  = CaptureDamageLayer(chunk.DamageBack);
                cc.DamageFront = CaptureDamageLayer(chunk.DamageFront);
            }
            chunks[idx++] = cc;
        }
        return new DenseTerrainCapture { Chunks = chunks };
    }

    private static float[] CaptureDamageLayer(float[,] layer)
    {
        float[] dst = null;
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                float v = layer[tx, ty];
                if (v <= 0f) continue;
                (dst ??= new float[Chunk.Size * Chunk.Size])[tx * Chunk.Size + ty] = v;
            }
        return dst;
    }

    private static void RestoreDamageLayer(float[,] layer, float[] src)
    {
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
                layer[tx, ty] = src?[tx * Chunk.Size + ty] ?? 0f;
    }

    // Both arrays stay null when the layer is empty (an Empty cell is all-default).
    private static void CaptureZLayer(ZTile[,] cells, out TileState[] state, out TileType[] type)
    {
        state = null; type = null;
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                if (cells[tx, ty].State == TileState.Empty) continue;
                int i = tx * Chunk.Size + ty;
                state ??= new TileState[Chunk.Size * Chunk.Size];
                type  ??= new TileType[Chunk.Size * Chunk.Size];
                state[i] = cells[tx, ty].State;
                type[i]  = cells[tx, ty].Type;
            }
    }

    // Null clears the live layer.
    private static void RestoreZLayer(ZTile[,] cells, TileState[] state, TileType[] type)
    {
        for (int tx = 0; tx < Chunk.Size; tx++)
            for (int ty = 0; ty < Chunk.Size; ty++)
            {
                int i = tx * Chunk.Size + ty;
                cells[tx, ty].State = state?[i] ?? TileState.Empty;
                cells[tx, ty].Type  = type?[i]  ?? default;
            }
    }

    // Overwrite the dense grid to exactly match a captured frame, in any order. Direct
    // writes — no journaling. Call AFTER the sparse structures are restored (i.e. after
    // Simulation.Restore → RestoreTerrain) so the sprout-ref relink points at the
    // correct Graph.Growing nodes for this frame.
    public void RestoreDense(DenseTerrainCapture cap)
    {
        // Drop chunks that don't exist in the captured frame (created later).
        var present = new HashSet<Point>();
        foreach (var cc in cap.Chunks) present.Add(cc.Pos);
        var prune = new List<Point>();
        foreach (var pos in _dict.Keys) if (!present.Contains(pos)) prune.Add(pos);
        foreach (var pos in prune) _dict.Remove(pos);
        _lastChunk = null;

        // Overwrite (or materialize) each captured chunk's cells.
        foreach (var cc in cap.Chunks)
        {
            if (!_dict.TryGetValue(cc.Pos, out var chunk))
            {
                chunk = new Chunk { ChunkPos = cc.Pos };
                _dict[cc.Pos] = chunk;
            }
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                {
                    int i = tx * Chunk.Size + ty;
                    ref var t = ref chunk.Tiles[tx, ty];
                    t.State  = cc.State[i];
                    t.Type   = cc.Type[i];
                    t.Team   = cc.Team?[i] ?? 0;
                    t.Fluid  = cc.Fluid?[i] ?? 0;
                    t.Sprout = null;
                }
            RestoreZLayer(chunk.BackTiles,  cc.BackState,  cc.BackType);
            RestoreZLayer(chunk.FrontTiles, cc.FrontState, cc.FrontType);
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                {
                    int i = tx * Chunk.Size + ty;
                    chunk.Flags[tx, ty]       = cc.Flags?[i] ?? CellFlags.None;
                    chunk.RegenType[tx, ty]   = cc.RegenType?[i] ?? default;
                    chunk.RegenFrames[tx, ty] = cc.RegenFrames?[i] ?? 0;
                }
            RestoreDamageLayer(chunk.DamageMid,   cc.DamageMid);
            RestoreDamageLayer(chunk.DamageBack,  cc.DamageBack);
            RestoreDamageLayer(chunk.DamageFront, cc.DamageFront);
        }

        // Recount dense chunk + map totals and refresh TerrainHash without waking fluids.
        RecomputeTerrainHashOnly();

        // Re-link tile→sprout refs from the restored graph (same as RestoreTerrain step 3).
        foreach (var n in Graph.Growing)
            if (n.Layer == TileZLayer.Mid && _dict.TryGetValue(n.ChunkPos, out var chunk))
                chunk.Tiles[n.Tx, n.Ty].Sprout = n;
    }
}
