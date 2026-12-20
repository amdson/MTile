using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace MTile;

// Per-tile-type tunables loaded from material_strengths.json: durability, recoil
// bounce, build cost, and how the material behaves off the mid plane (ZFriction,
// ZClimbable). Lives alongside TileDamage so
// per-material data has one home.
public sealed class MaterialStrength
{
    public float  MaxHP         { get; set; } = 1f;
    // Optional explicit MaxHP while thorn-infested (World/ThornRot.cs). When null,
    // derived as MaxHP * MaterialStrengths.ThornInfestedDurabilityScale (-80% durability).
    public float? InfestedMaxHP { get; set; }
    // Bounciness of collision-mode attack recoil off this material (HIT_MOMENTUM_PLAN):
    // attacker bounce speed = (1 + Restitution) · closing speed · move's RecoilScale.
    // 0 = dead thud (approach fully absorbed), 1 = full elastic ring. Materials a
    // json entry doesn't specify fall back to this 0.5 class default.
    public float Restitution { get; set; } = 0.5f;
    // Meter units consumed to place one tile of this material (BuildMeters). Only
    // ROUGHLY correlated with MaxHP, deliberately not derived from it — durability and
    // build cost are separate design axes, and strength alone can't express the case
    // that motivated the split: Foam and Sand have identical MaxHP, but foam decays back
    // to Empty after a few seconds, so temporary scaffolding should be the cheapest
    // thing in the game precisely BECAUSE it's temporary.
    public float BuildCost { get; set; } = 1f;
    // Linear damping (1/s) on a body overlapping this material on a non-mid layer
    // (-1 or +1). 0 = frictionless pass-through.
    public float ZFriction { get; set; } = 0f;
    // On z = -1, does this material act as a climbable / slideable / wall-jumpable
    // surface (tree trunks, masonry)?
    public bool  ZClimbable { get; set; } = false;
}

public static class MaterialStrengths
{
    // The load-time shape of one json entry. Every field is nullable so "absent" is
    // distinguishable from "authored to the class default" — deserializing straight into
    // MaterialStrength cannot tell those apart, which is what made a partial entry
    // silently clobber the fields it never mentioned.
    // Thorn-infested blocks (World/ThornRot.cs) lose 80% durability, keeping 20% of their
    // normal MaxHP (5x easier to break with attacks, impacts, or explosions).
    public const float ThornInfestedDurabilityScale = 0.2f;

    private sealed class MaterialPatch
    {
        public float? MaxHP         { get; set; }
        public float? InfestedMaxHP { get; set; }
        public float? Restitution   { get; set; }
        public float? BuildCost     { get; set; }
        public float? ZFriction     { get; set; }
        public bool?  ZClimbable    { get; set; }
    }

    private static float[] _maxHp;
    private static float[] _infestedMaxHp;
    private static float[] _restitution;
    private static float[] _buildCost;
    private static float[] _zFriction;
    private static bool[]  _zClimbable;

    static MaterialStrengths() => ApplyTable(Defaults());

    private static void ApplyTable(Dictionary<TileType, MaterialStrength> map)
    {
        var maxHp    = new float[TileTypes.Count];
        var infested = new float[TileTypes.Count];
        var rest     = new float[TileTypes.Count];
        var cost     = new float[TileTypes.Count];
        var zFric    = new float[TileTypes.Count];
        var zClimb   = new bool[TileTypes.Count];
        for (int i = 0; i < TileTypes.Count; i++)
        {
            if (map.TryGetValue((TileType)i, out var m))
            {
                maxHp[i]    = m.MaxHP;
                infested[i] = m.InfestedMaxHP ?? (m.MaxHP * ThornInfestedDurabilityScale);
                rest[i]     = m.Restitution;
                cost[i]     = m.BuildCost;
                zFric[i]    = m.ZFriction;
                zClimb[i]   = m.ZClimbable;
            }
            else
            {
                maxHp[i]    = TileDamage.TileMaxHP;
                infested[i] = TileDamage.TileMaxHP * ThornInfestedDurabilityScale;
                rest[i]     = 0.5f;
                cost[i]     = 1f;
            }
        }
        _maxHp         = maxHp;
        _infestedMaxHp = infested;
        _restitution   = rest;
        _buildCost     = cost;
        _zFriction     = zFric;
        _zClimbable    = zClimb;
    }

    // Defaults match the legacy MaxHPFor switch in TileDamage. Behavior on
    // a missing material_strengths.json is identical to before.
    private static Dictionary<TileType, MaterialStrength> Defaults() => new()
    {
        // Restitution gives each material a tactile identity under attack recoil:
        // stone rings, dirt thuds, sand/foam barely push back (and usually never
        // get here — the stab's hardness/break gates skip them first).
        // BuildCost spread is 16× end to end, much wider than the 4× MaxHP spread, so
        // material choice reads as a real speed-vs-durability decision: at BuildMeters'
        // refill rate stone lands ~4/sec while foam sprays as fast as the painter asks.
        // ZFriction / ZClimbable only matter off the mid plane (Plans/TODO_GROUP_D_PLAN.md §2.3).
        [TileType.Stone] = new() { MaxHP = 2.0f, Restitution = 0.70f, BuildCost = 4.0f,  ZFriction = 0.50f, ZClimbable = true  },
        [TileType.Dirt]  = new() { MaxHP = 1.0f, Restitution = 0.35f, BuildCost = 1.0f,  ZFriction = 1.40f },
        [TileType.Sand]  = new() { MaxHP = 0.5f, Restitution = 0.05f, BuildCost = 0.5f,  ZFriction = 1.10f },
        [TileType.Foam]  = new() { MaxHP = 0.5f, Restitution = 0.15f, BuildCost = 0.25f, ZFriction = 1.80f },
        // Hardened rock is 10x stone, deliberately off the end of the scale the other
        // four share: at SlashDamagePerFrame it is seconds of unbroken contact, not the
        // fraction of a second stone costs. BuildCost is unreachable (TileTypes
        // .IsPlaceable refuses the material at the picker) and set absurd so any future
        // path that does get here prices it out rather than silently placing bedrock.
        [TileType.Hardened] = new() { MaxHP = 20.0f, Restitution = 0.90f, BuildCost = 1e6f, ZFriction = 0.50f, ZClimbable = true },
        // Root wood (tutorial walls): Hardened's numbers exactly — same rules, other look.
        [TileType.Root]     = new() { MaxHP = 20.0f, Restitution = 0.90f, BuildCost = 1e6f, ZFriction = 0.50f, ZClimbable = true },
        // Natural & built painted materials (Assets/Tiles/*.png).
        [TileType.Wood]        = new() { MaxHP = 1.5f,  Restitution = 0.55f, BuildCost = 3.0f,  ZFriction = 0.35f, ZClimbable = true },
        [TileType.Leaves]      = new() { MaxHP = 0.35f, Restitution = 0.10f, BuildCost = 0.8f,  ZFriction = 1.50f },
        [TileType.Planks]      = new() { MaxHP = 1.3f,  Restitution = 0.50f, BuildCost = 2.5f,  ZFriction = 0.40f, ZClimbable = true },
        [TileType.Cobblestone] = new() { MaxHP = 2.3f,  Restitution = 0.75f, BuildCost = 4.5f,  ZFriction = 0.50f, ZClimbable = true },
        [TileType.Mud]         = new() { MaxHP = 0.75f, Restitution = 0.15f, BuildCost = 1.5f,  ZFriction = 1.40f },
        [TileType.Gravel]      = new() { MaxHP = 0.6f,  Restitution = 0.15f, BuildCost = 1.5f,  ZFriction = 1.10f },
        [TileType.Brick]       = new() { MaxHP = 2.3f,  Restitution = 0.75f, BuildCost = 4.5f,  ZFriction = 0.50f, ZClimbable = true },
        [TileType.Ore]         = new() { MaxHP = 2.6f,  Restitution = 0.80f, BuildCost = 5.0f,  ZFriction = 0.50f, ZClimbable = true },
        [TileType.Obsidian]    = new() { MaxHP = 6.0f,  Restitution = 0.85f, BuildCost = 10.0f, ZFriction = 0.50f, ZClimbable = true },
        [TileType.Magma]       = new() { MaxHP = 2.0f,  Restitution = 0.65f, BuildCost = 4.0f,  ZFriction = 0.50f, ZClimbable = true },
        [TileType.Doorframe]   = new() { MaxHP = 2.3f,  Restitution = 0.75f, BuildCost = 4.5f },
        [TileType.Glowstone]   = new() { MaxHP = 2.0f,  Restitution = 0.65f, BuildCost = 4.0f,  ZFriction = 0.50f, ZClimbable = true },
    };

    public static float MaxHPFor(TileType type)
    {
        uint i = (uint)type;
        return i < (uint)_maxHp.Length ? _maxHp[i] : TileDamage.TileMaxHP;
    }

    // Effective MaxHP for a tile of `type`, accounting for thorn infestation (-80% durability).
    public static float MaxHPFor(TileType type, bool thornInfested)
    {
        if (!thornInfested) return MaxHPFor(type);
        uint i = (uint)type;
        return i < (uint)_infestedMaxHp.Length
            ? _infestedMaxHp[i]
            : TileDamage.TileMaxHP * ThornInfestedDurabilityScale;
    }

    public static float BuildCostFor(TileType type)
    {
        if (type == TileType.Spike) return SpikeBuildCost;
        uint i = (uint)type;
        return i < (uint)_buildCost.Length ? _buildCost[i] : 1f;
    }

    // Spike/crystal placement price, in Stone placements: 1.2 × 4.0 = 4.8 units per crystal,
    // so a fully charged working block meter (BuildMeters.MoveMax = 48) builds 10 crystal
    // blocks. Derived from Stone's loaded BuildCost so retuning stone scales spikes with it.
    public const float SpikeCostInStone = 1.2f;
    public static float SpikeBuildCost => SpikeCostInStone * BuildCostFor(TileType.Stone);

    public static float RestitutionFor(TileType type)
    {
        uint i = (uint)type;
        return i < (uint)_restitution.Length ? _restitution[i] : 0.5f;
    }

    // Damping (1/s) for a body overlapping this material on z = -1 or +1.
    public static float ZFrictionFor(TileType type)
    {
        uint i = (uint)type;
        return i < (uint)_zFriction.Length ? _zFriction[i] : 0f;
    }

    // Is this material, on z = -1, a surface a character can cling to and jump off?
    public static bool IsZClimbable(TileType type)
    {
        uint i = (uint)type;
        return i < (uint)_zClimbable.Length && _zClimbable[i];
    }

    public static void Load(string path)
    {
        try
        {
            using var stream = TitleContent.TryOpenRead(path);
            if (stream == null)
            {
                // Sim-affecting: a peer on defaults diverges from one on the file.
                Console.WriteLine($"[MaterialStrengths] {path} not found — running on DEFAULT " +
                                  "tile strengths. Desyncs against any peer that loaded it.");
                return;
            }
            var opts = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            // JSON keys are TileType enum names ("Stone", "Dirt", …). Parse
            // them into the enum and skip any unknown ones so a stale config
            // (referencing a removed tile type) doesn't crash.
            var raw = JsonSerializer.Deserialize<Dictionary<string, MaterialPatch>>(stream, opts);
            if (raw == null) return;
            var merged = Defaults();
            foreach (var (name, patch) in raw)
            {
                if (patch == null) continue;
                if (!Enum.TryParse<TileType>(name, ignoreCase: true, out var type))
                {
                    Console.WriteLine($"[MaterialStrengths] Unknown TileType '{name}' in JSON, ignored.");
                    continue;
                }
                // PER-FIELD merge: an entry overrides exactly the fields it names and
                // inherits the rest from Defaults(). Replacing the whole entry instead
                // meant the json — which supplies only MaxHP and BuildCost — silently
                // reset every material's Restitution to the 0.5 class default, so the
                // authored 0.70/0.35/0.05/0.15/0.90 spread never reached the game.
                var b = merged.TryGetValue(type, out var d) ? d : new MaterialStrength();
                merged[type] = new MaterialStrength
                {
                    MaxHP         = patch.MaxHP         ?? b.MaxHP,
                    InfestedMaxHP = patch.InfestedMaxHP ?? b.InfestedMaxHP,
                    Restitution   = patch.Restitution   ?? b.Restitution,
                    BuildCost     = patch.BuildCost     ?? b.BuildCost,
                    ZFriction     = patch.ZFriction     ?? b.ZFriction,
                    ZClimbable    = patch.ZClimbable    ?? b.ZClimbable,
                };
            }
            ApplyTable(merged);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MaterialStrengths] Load failed: {ex.Message}");
        }
    }
}
