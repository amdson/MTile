using System.Collections.Generic;

namespace MTile;

// Per-cell HP damage store across all 3 Z-layers (-1, 0, +1). Backed densely by
// Chunk.DamageMid / DamageBack / DamageFront, journaled via TerrainJournal and
// incrementally XOR-folded into ChunkMap.TerrainHash — zero dictionary hashing on
// visible tiles and zero snapshot dictionary copies during 60 Hz rollback.
public class TileDamage
{
    private readonly ChunkMap _map;

    internal TileDamage(ChunkMap map) => _map = map;

    // Normalized HP unit. Damage values in the codebase are tuned against this
    // (e.g. SlashDamagePerFrame = TileMaxHP / 2), so a Dirt tile (1.0 × TileMaxHP)
    // takes one full slash to break, regardless of how TileMaxHP is tuned.
    public const float TileMaxHP = 1.0f;

    // Per-type durability. Delegates to MaterialStrengths so the values can be
    // tuned from material_strengths.json without recompiling.
    public static float MaxHPFor(TileType type) => MaterialStrengths.MaxHPFor(type);
    public static float MaxHPFor(TileType type, bool thornInfested) => MaterialStrengths.MaxHPFor(type, thornInfested);

    // Add `amount` damage to (gtx, gty). Returns true iff the tile crossed its
    // effective max HP and should be broken — the caller is responsible for
    // actually flipping the cell state (ChunkMap.DamageCell does both atomically).
    public bool ApplyDamage(int gtx, int gty, float amount, TileType type)
        => ApplyDamage(gtx, gty, TileZLayer.Mid, amount, MaxHPFor(type));

    public bool ApplyDamage(int gtx, int gty, float amount, TileType type, bool thornInfested)
        => ApplyDamage(gtx, gty, TileZLayer.Mid, amount, MaxHPFor(type, thornInfested));

    public bool ApplyDamage(int gtx, int gty, float amount, float maxHp)
        => ApplyDamage(gtx, gty, TileZLayer.Mid, amount, maxHp);

    public bool ApplyDamage(int gtx, int gty, TileZLayer z, float amount, float maxHp)
    {
        float cur = _map.GetCellDamage(gtx, gty, z) + amount;
        if (cur >= maxHp)
        {
            _map.SetCellDamage(gtx, gty, z, 0f);
            return true;
        }
        _map.SetCellDamage(gtx, gty, z, cur);
        return false;
    }

    public float Get(int gtx, int gty) => _map.GetCellDamage(gtx, gty, TileZLayer.Mid);

    public float Get(int gtx, int gty, TileZLayer z) => _map.GetCellDamage(gtx, gty, z);

    // Called when a cell becomes Empty (broken or destroyed) so a future re-spawn at
    // the same coords doesn't inherit ghost damage.
    public void Clear(int gtx, int gty) => _map.SetCellDamage(gtx, gty, TileZLayer.Mid, 0f);
    public void Clear(int gtx, int gty, TileZLayer z) => _map.SetCellDamage(gtx, gty, z, 0f);

    public int Count => _map.TotalDamagedCount;

    // On-demand materialized view for tests & diagnostics; skips untouched chunks via
    // Chunk.DamagedCount == 0. Hot paths use Get(...) or direct Chunk.Damage* arrays.
    public Dictionary<(int gtx, int gty, TileZLayer z), float> Damaged => _map.CollectDamagedCells();
}

// What ChunkMap.DamageCellStack did to a stacked cell. Layer/Type/MaxHp describe the
// deepest block the hit reached: the one that stopped it when Stopped, otherwise the
// last one it broke. Type and MaxHp are as they were before the hit.
public struct TileDamageHitSummary
{
    public byte       BrokenMask;   // Bit(z) per layer this hit broke
    public bool       Struck;       // some Solid block took (or capped) the hit
    public bool       Stopped;      // Layer survived and absorbed the rest
    public bool       Capped;       // ...because its MaxHp is above the hit's material cap (no damage dealt)
    public TileZLayer Layer;
    public TileType   Type;
    public float      MaxHp;

    public static byte Bit(TileZLayer z) => (byte)(1 << ((int)z + 1));
    public bool Broke(TileZLayer z) => (BrokenMask & Bit(z)) != 0;
    public bool AnyBroken => BrokenMask != 0;
}
