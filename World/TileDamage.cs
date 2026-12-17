using System.Collections.Generic;

namespace MTile;

// Sparse per-cell HP store. Almost no tiles are damaged at any given moment, so this
// is a hashmap keyed on global cell coords rather than a field on every Tile. An
// entry only exists while a tile has accumulated > 0 damage; broken or fully
// undamaged tiles aren't present.
public class TileDamage
{
    // Keyed per layer: blocks stacked in one cell keep independent HP. The (gtx, gty)
    // overloads below mean the mid plane (z = 0), as they always have.
    private readonly Dictionary<(int gtx, int gty, TileZLayer z), float> _hp = new();

    // Normalized HP unit. Damage values in the codebase are tuned against this
    // (e.g. SlashDamagePerFrame = TileMaxHP / 2), so a Dirt tile (1.0 × TileMaxHP)
    // takes one full slash to break, regardless of how TileMaxHP is tuned.
    public const float TileMaxHP = 1.0f;

    // Per-type durability. Delegates to MaterialStrengths so the values can be
    // tuned from material_strengths.json without recompiling. Defaults there
    // match the legacy switch (Sand 0.5, Dirt 1.0, Stone 2.0, Foam 0.5),
    // expressed in the same TileMaxHP-multiple units.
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
        _hp.TryGetValue((gtx, gty, z), out float cur);
        cur += amount;
        if (cur >= maxHp)
        {
            _hp.Remove((gtx, gty, z));
            return true;
        }
        _hp[(gtx, gty, z)] = cur;
        return false;
    }

    public float Get(int gtx, int gty) => Get(gtx, gty, TileZLayer.Mid);

    public float Get(int gtx, int gty, TileZLayer z)
        => _hp.TryGetValue((gtx, gty, z), out float v) ? v : 0f;

    // Called when a cell becomes Empty (broken or destroyed) so a future re-spawn at
    // the same coords doesn't inherit ghost damage.
    public void Clear(int gtx, int gty) => _hp.Remove((gtx, gty, TileZLayer.Mid));
    public void Clear(int gtx, int gty, TileZLayer z) => _hp.Remove((gtx, gty, z));

    // Iterate damaged cells on every layer. For debug overlays / checksum.
    public Dictionary<(int gtx, int gty, TileZLayer z), float> Damaged => _hp;

    // Snapshot/restore (roadmap goal 6). Sparse + value-typed, so a dict copy is a
    // full deep copy with no aliasing into the live store. Null when empty.
    public Dictionary<(int gtx, int gty, TileZLayer z), float> Capture() => _hp.Count == 0 ? null : new(_hp);

    public void Restore(Dictionary<(int gtx, int gty, TileZLayer z), float> src)
    {
        _hp.Clear();
        if (src == null) return;
        foreach (var kv in src) _hp[kv.Key] = kv.Value;
    }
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
