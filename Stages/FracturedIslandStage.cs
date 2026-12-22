using System;
using Microsoft.Xna.Framework;

namespace MTile;

// fractured_island: a crumbled, cracked floating island over the void — a versus ring-out
// arena shattered by tectonic fissures into five stepped slabs (an elevated center keystone
// with a fragile underside cleft, two symmetric spawn decks, and two slumped outer wings),
// ringed by drifting aerial splinter shards and calved keel debris. Fault seams, fissure
// walls, and crumbled edges blend Cobblestone and Gravel into the Dirt/Stone body and carry
// deterministic pre-damaged HP (35%-70% of MaxHP) so cracks darken along the fault lines
// and heavy hits or explosions shatter weakened ledges dramatically.
public static partial class Stages
{
    private const int FracW = 160, FracH = 96, FracMidX = 80;
    private const int FracSpawnSurface = 40;
    private const int FracKeystoneSurface = 38;
    private const int FracOuterWingSurface = 43;
    private const int FracVoidRow = 88;
    private const int FracP1SpawnX = 58;              // centered on Left Spawn Slab [48..66]
    private const int FracP2SpawnX = 101;             // exact mirror (159 - 58) on Right Spawn Slab [93..111]

    // Pure integer hash for deterministic raggedness, scree placement, and crack intensity.
    private static uint FracHash(int x, int y, uint salt = 0u)
    {
        uint h = (uint)(x * 374761393) ^ (uint)(y * 668265263) ^ (salt * 2246822519u);
        h = (h ^ (h >> 13)) * 1274126177u;
        return h ^ (h >> 16);
    }

    // Matching jagged zigzag fissure bounds (inclusive empty columns) cutting all the way
    // through the keel between the spawn slabs and the elevated center keystone. Every row
    // stays 4 full empty tiles wide so players can jump across or fall cleanly through.
    private static void LeftInnerFissure(int y, out int minX, out int maxX)
    {
        int shift = y <= 41 ? 0 : y <= 45 ? 1 : y <= 48 ? 0 : 1;
        minX = 67 + shift;
        maxX = 70 + shift;
    }

    private static void RightInnerFissure(int y, out int minX, out int maxX)
    {
        LeftInnerFissure(y, out int lMin, out int lMax);
        minX = (FracW - 1) - lMax;
        maxX = (FracW - 1) - lMin;
    }

    // Outer chasms (6-7 tiles wide) separating the spawn slabs from the slumped outer wings.
    private static void LeftOuterChasm(int y, out int minX, out int maxX)
    {
        int shift = y <= 44 ? 0 : y <= 48 ? -1 : 0;
        minX = 41 + shift;
        maxX = 47 + shift;
    }

    private static void RightOuterChasm(int y, out int minX, out int maxX)
    {
        LeftOuterChasm(y, out int lMin, out int lMax);
        minX = (FracW - 1) - lMax;
        maxX = (FracW - 1) - lMin;
    }

    // Floating crumbled debris chunks: small jagged oval/stepped blobs hovering around the
    // flanks and underside of the fractured island.
    private readonly struct DebrisChunk
    {
        public readonly int  MinX, MaxX, TopY, BotY;
        public readonly bool TurfTop;
        public readonly uint Salt;

        public DebrisChunk(int minX, int maxX, int topY, int botY, bool turfTop, uint salt)
        {
            MinX = minX; MaxX = maxX; TopY = topY; BotY = botY;
            TurfTop = turfTop; Salt = salt;
        }
    }

    private static readonly DebrisChunk[] FracDebris =
    {
        // High drifting aerial splinter shards hovering above the outer chasms.
        new(minX:  38, maxX:  44, topY: 31, botY: 34, turfTop: true,  salt: 11u),
        new(minX: 115, maxX: 121, topY: 31, botY: 34, turfTop: true,  salt: 12u),
        // Calved keel chunks that broke away directly beneath the spawn-slab underside cracks
        // and the center keystone cleft, keeping both inner fissure shafts clear to the void.
        new(minX:  54, maxX:  59, topY: 57, botY: 60, turfTop: false, salt: 21u),
        new(minX: 100, maxX: 105, topY: 57, botY: 60, turfTop: false, salt: 22u),
        new(minX:  77, maxX:  82, topY: 57, botY: 60, turfTop: false, salt: 23u),
        // Small crumbling rubble flakes peeling off the far outer prows.
        new(minX:  22, maxX:  25, topY: 47, botY: 49, turfTop: false, salt: 31u),
        new(minX: 134, maxX: 137, topY: 47, botY: 49, turfTop: false, salt: 32u),
    };

    private static bool TrySampleDebris(int x, int y, out TileType type, out bool isDebrisEdge)
    {
        type = default;
        isDebrisEdge = false;
        for (int i = 0; i < FracDebris.Length; i++)
        {
            ref readonly var d = ref FracDebris[i];
            if (x < d.MinX || x > d.MaxX || y < d.TopY || y > d.BotY) continue;

            float cx = 0.5f * (d.MinX + d.MaxX);
            float cy = 0.5f * (d.TopY + d.BotY);
            uint h = FracHash(x, y, d.Salt);

            bool solid;
            if (d.TurfTop)
            {
                // Flat grassed turf top tapering down to a jagged broken rock keel.
                float rf = (y - d.TopY) / (float)Math.Max(1, d.BotY - d.TopY);
                float hw = 0.5f * (d.MaxX - d.MinX) * (1f - 0.65f * rf * rf) + 0.25f;
                float jit = y == d.TopY ? 0f : ((h & 7u) / 7f - 0.5f) * 0.6f;
                solid = MathF.Abs(x - cx) <= hw + jit;
                isDebrisEdge = y == d.BotY || MathF.Abs(x - cx) > hw - 1f;
            }
            else
            {
                float rx = 0.5f * (d.MaxX - d.MinX) + 0.25f;
                float ry = 0.5f * (d.BotY - d.TopY) + 0.35f;
                float dx = (x - cx) / rx;
                float dy = (y - cy) / ry;
                float r2 = dx * dx + dy * dy;
                float jit = ((h & 7u) / 7f - 0.5f) * 0.32f;
                solid = r2 + jit <= 1.0f;
                isDebrisEdge = r2 > 0.50f || y == d.BotY;
            }
            if (!solid) continue;
            if (d.TurfTop && y == d.TopY)
                type = TileType.Dirt;
            else if ((h & 15u) < 4u)
                type = TileType.Gravel;
            else if ((h & 15u) < 11u)
                type = TileType.Cobblestone;
            else
                type = TileType.Stone;
            return true;
        }
        return false;
    }

    // Symmetric coordinate mapped to the left half [0..79] so macro geometry is balanced for 1v1.
    private static int MirrorX(int x) => x < FracMidX ? x : (FracW - 1) - x;

    // Sample the 5 main fractured slabs (Center Keystone, Spawn Slabs, Outer Broken Wings).
    private static bool TrySampleMainSlab(int x, int y, out TileType type, out int slabTop, out bool nearFault)
    {
        type = default;
        slabTop = 0;
        nearFault = false;

        // Hard air cut along the four through-fissures / chasms.
        LeftInnerFissure(y, out int liMin, out int liMax);
        RightInnerFissure(y, out int riMin, out int riMax);
        LeftOuterChasm(y, out int loMin, out int loMax);
        RightOuterChasm(y, out int roMin, out int roMax);

        if ((x >= liMin && x <= liMax) || (x >= riMin && x <= riMax) ||
            (x >= loMin && x <= loMax) || (x >= roMin && x <= roMax))
            return false;

        int mx = MirrorX(x);   // [0..79]: 0 is far edge, 79 is center seam

        // Determine which slab this column belongs to at row y.
        int topY, botY;
        bool isKeystone = x > liMax && x < riMin;
        bool isSpawnSlab = (x > loMax && x < liMin) || (x > riMax && x < roMin);
        bool isOuterWing = (x >= 29 && x < loMin) || (x > roMax && x <= 130);

        if (!isKeystone && !isSpawnSlab && !isOuterWing)
            return false;

        // Deterministic jagged underside tooth (symmetric in macro shape, organic per-column).
        int ragged = (int)(FracHash(x, 19, 101u) % 3u) == 0 ? 1 : 0;
        int deepTooth = (int)(FracHash(x, 37, 202u) % 5u) == 0 ? 1 : 0;

        if (isKeystone)
        {
            // Elevated center crown: flat top at y=38 across [73..86], crumbled 1-tile lips at edges.
            topY = mx >= 73 ? FracKeystoneSurface : FracKeystoneSurface + 1;

            // Deep tapered keel with jagged underside.
            float t = (79.5f - mx) / 9.5f;
            float arch = MathF.Sqrt(MathF.Max(0f, 1f - t * t));
            botY = FracKeystoneSurface + 9 + (int)(6f * arch) + ragged + deepTooth;

            // Inverted V-shaped hollow cleft cutting UP into the center keystone's belly
            // so the center bridge is a dramatic 5-tile cracked span ready to shatter in combat.
            int cleftHalf = y >= 50 ? 2 : y >= 47 ? 1 : y >= 43 ? 0 : -1;
            if (cleftHalf >= 0 && mx >= 79 - cleftHalf)
                return false;

            // Internal fault seam rising right above the cleft.
            if (mx >= 78 && y >= topY + 1 && y <= 45)
                nearFault = true;
        }
        else if (isSpawnSlab)
        {
            // Main fighting deck: completely flat safe turf across [51..64] (and mirror [95..108]),
            // with slumped crumbled lips facing both the outer chasm and inner fissure.
            if (mx >= 51 && mx <= 64)
                topY = FracSpawnSurface;
            else if (mx == 49 || mx == 50 || mx == 65)
                topY = FracSpawnSurface + 1;
            else if (mx == 48 || mx >= 66)
                topY = FracSpawnSurface + (mx == 48 ? 2 : 1);
            else
                topY = FracSpawnSurface + 1;

            float t = (mx - 57.5f) / 10.5f;
            float arch = MathF.Sqrt(MathF.Max(0f, 1f - t * t));
            botY = FracSpawnSurface + 6 + (int)(5.5f * arch) + ragged;

            // Partial hairline crack cutting UP into the underside keel (below safe spawn depth).
            if (mx == 55 && y >= 48)
                return false;
            if (mx >= 54 && mx <= 56 && y >= 44)
                nearFault = true;
        }
        else // isOuterWing
        {
            // Slumped broken wing slab: dropped 3 tiles below the main spawn deck.
            topY = mx >= 32 && mx <= 39 ? FracOuterWingSurface
                 : mx >= 30             ? FracOuterWingSurface + 1
                                        : FracOuterWingSurface + 2;

            float t = (mx - 35.5f) / 7.0f;
            float arch = MathF.Sqrt(MathF.Max(0f, 1f - t * t));
            botY = FracOuterWingSurface + 3 + (int)(4.5f * arch) + ragged;
        }

        if (y < topY || y > botY)
            return false;

        slabTop = topY;

        // Check proximity to any of the four vertical fissure/chasm walls.
        int distToFissure = Math.Min(
            Math.Min(Math.Abs(x - liMin), Math.Abs(x - liMax)),
            Math.Min(Math.Abs(x - riMin), Math.Abs(x - riMax)));
        int distToChasm = Math.Min(
            Math.Min(Math.Abs(x - loMin), Math.Abs(x - loMax)),
            Math.Min(Math.Abs(x - roMin), Math.Abs(x - roMax)));
        int wallDist = Math.Min(distToFissure, distToChasm);
        if (wallDist <= 2)
            nearFault = true;

        int depth = y - topY;
        bool inSafeSpawnPad = (Math.Abs(x - FracP1SpawnX) <= 3 || Math.Abs(x - FracP2SpawnX) <= 3) && depth <= 2;

        // Wavy soil thickness (1-3 tiles) over stone, tapering at sheared lips.
        float wave = 0.75f * MathF.Sin(0.31f * x + 0.5f) + 0.35f * MathF.Sin(0.67f * x + 1.9f);
        int dirtDepth = Math.Clamp((int)MathF.Floor(2.2f + wave + 0.5f), 1, Math.Max(1, botY - topY - 1));
        if (wallDist == 1 && depth >= 1) dirtDepth = 1;

        uint h = FracHash(x, y, 503u);

        if (depth < dirtDepth)
        {
            // Sheared outer lips occasionally expose crumbled gravel scree instead of intact turf,
            // never inside the player spawn pads.
            if (!inSafeSpawnPad && wallDist == 1 && (h & 7u) == 0u)
                type = TileType.Gravel;
            else
                type = TileType.Dirt;
            return true;
        }

        // Sub-surface rock: blend Cobblestone and Gravel along fault seams, fissure faces, and
        // ragged keel undersides; solid Stone forms the core mass.
        bool onUnderside = y >= botY - 1;
        if (nearFault)
        {
            uint roll = h & 15u;
            if (!inSafeSpawnPad && wallDist == 1 && roll < 4u)
                type = TileType.Gravel;
            else if (roll < 12u)
                type = TileType.Cobblestone;
            else
                type = TileType.Stone;
        }
        else if (onUnderside && (h & 7u) < 3u)
        {
            type = (h & 15u) == 0u ? TileType.Gravel : TileType.Cobblestone;
        }
        else
        {
            type = TileType.Stone;
        }
        return true;
    }

    // Compute deterministic pre-damage fraction (0 = intact, 0.35..0.70 = visibly cracked &
    // weakened along fault lines, fissure walls, underside teeth, and crumbled debris).
    private static float FractureDamageFraction(ChunkMap chunks, int x, int y, TileType type)
    {
        // Never weaken the flat spawn pads so both players begin on sturdy ground.
        if ((Math.Abs(x - FracP1SpawnX) <= 3 || Math.Abs(x - FracP2SpawnX) <= 3) && y <= FracSpawnSurface + 1)
            return 0f;

        float baseFrac = 0f;
        int mx = MirrorX(x);

        // 1. Fissure & chasm wall shear zones.
        LeftInnerFissure(y, out int liMin, out int liMax);
        RightInnerFissure(y, out int riMin, out int riMax);
        LeftOuterChasm(y, out int loMin, out int loMax);
        RightOuterChasm(y, out int roMin, out int roMax);

        int dInner = Math.Min(
            Math.Min(Math.Abs(x - liMin), Math.Abs(x - liMax)),
            Math.Min(Math.Abs(x - riMin), Math.Abs(x - riMax)));
        int dOuter = Math.Min(
            Math.Min(Math.Abs(x - loMin), Math.Abs(x - loMax)),
            Math.Min(Math.Abs(x - roMin), Math.Abs(x - roMax)));
        int wallDist = Math.Min(dInner, dOuter);

        if (wallDist == 1)
            baseFrac = MathF.Max(baseFrac, 0.60f);
        else if (wallDist == 2)
            baseFrac = MathF.Max(baseFrac, 0.42f);

        // 2. Center keystone internal fault line rising from the underside cleft.
        if (mx >= 78 && y >= FracKeystoneSurface + 1 && y <= 46)
            baseFrac = MathF.Max(baseFrac, mx == 79 ? 0.64f : 0.46f);

        // 3. Spawn slab underside stress cracks.
        if (mx >= 54 && mx <= 56 && y >= 44 && y <= 51)
            baseFrac = MathF.Max(baseFrac, mx == 55 ? 0.58f : 0.42f);

        // 4. Calved underside debris chunks, outer flakes, and high splinter shard undersides.
        bool isDebris = y >= 55 || y <= 35 || x <= 26 || x >= 133;
        if (isDebris)
        {
            bool exposed = !chunks.IsSolidCell(x, y + 1) || !chunks.IsSolidCell(x - 1, y) || !chunks.IsSolidCell(x + 1, y);
            if (exposed)
                baseFrac = MathF.Max(baseFrac, 0.54f);
            else if (type == TileType.Cobblestone || type == TileType.Gravel)
                baseFrac = MathF.Max(baseFrac, 0.40f);
        }

        // 5. Ragged keel underside teeth along the main slabs.
        if (baseFrac <= 0f && !chunks.IsSolidCell(x, y + 1))
        {
            uint u = FracHash(x, y, 777u);
            if ((u & 3u) == 0u)
                baseFrac = 0.45f;
        }

        if (baseFrac <= 0f) return 0f;

        // Subtle deterministic per-block variance, clamped strictly inside [0.35, 0.70].
        uint jitterHash = FracHash(x, y, 919u);
        float jitter = ((jitterHash & 15u) / 15f - 0.5f) * 0.12f;
        return Math.Clamp(baseFrac + jitter, 0.35f, 0.70f);
    }

    private static ChunkMap BuildFracturedIsland()
    {
        var chunks = new ChunkMap();
        for (int cx = 0; cx < FracW / Chunk.Size; cx++)
            for (int cy = 0; cy < FracH / Chunk.Size; cy++)
            {
                var ch = new Chunk { ChunkPos = new Point(cx, cy) };
                for (int lx = 0; lx < Chunk.Size; lx++)
                    for (int ly = 0; ly < Chunk.Size; ly++)
                    {
                        int x = cx * Chunk.Size + lx;
                        int y = cy * Chunk.Size + ly;
                        if (TrySampleMainSlab(x, y, out var slabType, out _, out _))
                        {
                            ch.Tiles[lx, ly].IsSolid = true;
                            ch.Tiles[lx, ly].Type = slabType;
                        }
                        else if (TrySampleDebris(x, y, out var debrisType, out _))
                        {
                            ch.Tiles[lx, ly].IsSolid = true;
                            ch.Tiles[lx, ly].Type = debrisType;
                        }
                    }
                chunks[ch.ChunkPos] = ch;
            }

        // Pre-damage fault seams, fissure edges, underside teeth, and crumbled debris so
        // visible damage cracks line the fractures and weakened ledges shatter on impact.
        for (int x = 0; x < FracW; x++)
            for (int y = 0; y < FracH; y++)
            {
                if (!chunks.IsSolidCell(x, y)) continue;
                var type = chunks.GetCellType(x, y);
                float frac = FractureDamageFraction(chunks, x, y, type);
                if (frac <= 0f) continue;
                float amount = frac * TileDamage.MaxHPFor(type);
                chunks.Damage.ApplyDamage(x, y, amount, type);
            }

        return chunks;
    }

    private static void RegisterFracturedIsland()
    {
        Register(new Stage {
            Name        = "fractured_island",
            Versus      = true,
            Terrain     = BuildFracturedIsland,
            PlayerSpawn = DuelSpawn(FracP1SpawnX, FracSpawnSurface),
            SecondSpawn = DuelSpawn(FracP2SpawnX, FracSpawnSurface),
            VoidY       = FracVoidRow * Chunk.TileSize,
            WindY       = HighWind.LineAbove(FracSpawnSurface),
            Backdrop    = CreateFloatingIslandBackdrop(FracSpawnSurface),
            Populate    = _ => { },
        });
    }
}
