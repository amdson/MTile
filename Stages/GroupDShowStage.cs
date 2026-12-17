using System;
using Microsoft.Xna.Framework;

namespace MTile;

// group_d_show — interactive QA showcase for TODO Group D (Z-layers + swimming overhaul,
// Plans/TODO_GROUP_D_PLAN.md). Not in the lobby. Five sunlit outdoor stations left-to-right:
//
//   1. Z-Layers, Translucent Leaves & Grab-Under-Tree (x 8..45)
//        Walk-through +1 Leaves hedge (leaf z-friction + alpha readability) and a broadleaf
//        oak (-1 Wood trunk, +1 Leaves canopy) with an AFK badger P2 standing beneath the
//        low overhang (character visibility behind leaves, Shift+LMB grab-under-tree).
//   2. Trunk Cling, Slide & Tree-to-Tree Wall-Jumping (x 46..84)
//        1-wide sapling, straight 2-wide oak with a 0 Planks deck, and a leaning + tall
//        twin trunk pair 6 tiles apart bridged by 0 Planks with an upper perch.
//   3. Stacked Z-Cells, Top-First Destruction, Recoil & Building (x 87..118)
//        Full +1/0/-1 stacked pillar (Leaves + Dirt + Wood), Leaves-over-Stone column
//        (weapon bounce handoff + no leaf armor), and a bare -1 Wood back-wall panel
//        (recoil on wood in open air, RMB building 0 blocks onto -1 wood).
//   4. Calm Deep Lake, Stepped Underwater Bed & Swim Controls (x 120..167)
//        1-tile dry banks, shallow entry step, 9-tile-deep open swim tank, stepped
//        underwater bed (floor push-off, swimming along bed without walking), and a
//        submerged -1 Wood trunk emerging through the surface.
//   5. Tall Cliff Waterfall & Climbable Stream (x 168..216)
//        14-tile stone cliff waterfall pouring into a catch basin (Up to climb cascade),
//        summit lookout oak, and stepped descent back to ground.
//
// Shortcut spawn: `group_d_water` uses the identical terrain and spawns directly on the
// lakeside rim of Station 4.
public static partial class Stages
{
    private const int GdW = 224, GdH = 64;             // multiples of 16 (14 x 4 chunks)
    private const int GdFloor = 42;                    // top solid row of open ground
    private const int GdWaterRow = GdFloor + 1;        // 1 tile below dry rims
    private const int GdBedrockRow = GdFloor + 14;     // row 56: Hardened floor
    private const int GdWall = 4;                      // Hardened end walls
    private const int GdCliffX0 = 186, GdCliffX1 = 199;
    private const int GdCliffTop = GdWaterRow - 14;    // row 29
    private const int GdSourceX = 191, GdLipX = 192;

    private static void RegisterGroupDShow()
    {
        var p1Start    = DuelSpawn(12, GdFloor);
        var p1Water    = DuelSpawn(123, GdFloor);
        var p2UnderOak = DuelSpawn(38, GdFloor);

        var markers = BuildGroupDMarkers();
        var backdrop = new StageBackdrop
        {
            SurfaceY         = (GdFloor - 2) * Chunk.TileSize,
            LiftFrac         = 0.0f,
            ParallaxYScale   = 0.72f,
            RayStrength      = 0.90f,
            WashAlpha        = 0.0f,
            FloatingVoidMist = false,
        };

        void Reg(string name, Vector2 spawn) => Register(new Stage
        {
            Name          = name,
            IdleSecondary = true,
            Terrain       = BuildGroupDChunks,
            PlayerSpawn   = spawn,
            SecondSpawn   = p2UnderOak,
            Backdrop      = backdrop,
            Markers       = markers,
            Populate      = g => PopulateGroupDShow(g, p2UnderOak),
        });

        Reg("group_d_show", p1Start);
        Reg("group_d_water", p1Water);
    }

    private static TutorialMarker[] BuildGroupDMarkers()
    {
        float groundY = GdFloor * Chunk.TileSize - 28f;
        float waterY  = (GdFloor - 1) * Chunk.TileSize - 24f;
        Vector2 AtGround(int col) => new(col * Chunk.TileSize + Chunk.TileSize * 0.5f, groundY);
        Vector2 AtWater(int col)  => new(col * Chunk.TileSize + Chunk.TileSize * 0.5f, waterY);

        return new TutorialMarker[]
        {
            new(AtGround(16),
                "1. Z-LAYERS & LEAVES\nRun behind +1 leaves (drag) and past -1 trunks\nTry {lmb} or {shift}+{lmb_hold} near the badger under the oak"),
            new(AtGround(62),
                "2. TRUNK SLIDE & WALL-JUMP\nHold {up} or toward a trunk to slide ({down} for fast)\n{up}+{space} climbs; {left}/{right}+{space} leaps across"),
            new(AtGround(101),
                "3. STACKED LAYERS, RECOIL & BUILD\nStacked +1/0/-1 pillars break top-down (no leaf armor)\nTest {lmb} bounce/peel and {rmb} building onto -1 wood"),
            new(AtGround(123),
                "4. SWIMMING & WATER MOVES\n{left} {right} {up} {down} swim; {space} = water jump / floor push\n{shift}+{space} water dash; inspect swim pose & tread"),
            new(AtWater(151),
                "UNDERWATER STEPS & BANK HOP\nPush off steps with {space}; test trunk-in-water\nHop onto the right bank with {space} at surface"),
            new(AtGround(165),
                "5. WATERFALL & CURRENT\nHold {up} to swim up, or press into the cliff + {space} to wall-climb\nSteps down the far side of the cliff return to ground"),
        };
    }

    private static void PopulateGroupDShow(Simulation g, Vector2 p2Home)
    {
        // Keep the AFK badger beneath the Station 1 oak even when SpawnSecondPlayer is off,
        // and respawn it right back under the canopy if knocked out during combat/grab tests.
        var p2 = g.SecondaryPlayers.Count > 0
            ? g.SecondaryPlayers[0].Player
            : g.AddSecondaryPlayer(p2Home).Player;
        g.AddTicker(_ => { if (!p2.IsAlive) p2.Respawn(p2Home); });

        // Pre-run the fluid solver so the Station 5 waterfall is already streaming cleanly
        // into the catch pool on frame 0 (deterministic; identical across peers and resets).
        // Simulation calls RecomputeTerrainHash() after Populate, so wake fluids here first.
        g.Chunks.RecomputeTerrainHash();
        for (int f = 0; f < 160; f++)
            g.Chunks.TickSprouts(Simulation.FixedDt);
    }

    private static ChunkMap BuildGroupDChunks()
    {
        var chunks = new ChunkMap();
        for (int cx = 0; cx < GdW / Chunk.Size; cx++)
            for (int cy = 0; cy < GdH / Chunk.Size; cy++)
                chunks[new Point(cx, cy)] = new Chunk { ChunkPos = new Point(cx, cy) };

        void SetMid(int x, int y, TileType type)
        {
            if ((uint)x >= GdW || (uint)y >= GdH) return;
            var ch = chunks[new Point(x >> 4, y >> 4)];
            ref var t = ref ch.Tiles[x & 15, y & 15];
            t = default;
            t.State = TileState.Solid;
            t.Type  = type;
        }

        void ClearMid(int x, int y)
        {
            if ((uint)x >= GdW || (uint)y >= GdH) return;
            var ch = chunks[new Point(x >> 4, y >> 4)];
            ch.Tiles[x & 15, y & 15] = default;
        }

        void SetWater(int x, int y)
        {
            if ((uint)x >= GdW || (uint)y >= GdH) return;
            var ch = chunks[new Point(x >> 4, y >> 4)];
            ref var t = ref ch.Tiles[x & 15, y & 15];
            t = default;
            t.Fluid = Fluid.SourceCell;
        }

        void SetBack(int x, int y, TileType type = TileType.Wood)
        {
            if ((uint)x >= GdW || (uint)y >= GdH) return;
            var ch = chunks[new Point(x >> 4, y >> 4)];
            ref var b = ref ch.BackTiles[x & 15, y & 15];
            b.State = TileState.Solid;
            b.Type  = type;
        }

        void SetFront(int x, int y, TileType type = TileType.Leaves)
        {
            if ((uint)x >= GdW || (uint)y >= GdH) return;
            var ch = chunks[new Point(x >> 4, y >> 4)];
            ref var f = ref ch.FrontTiles[x & 15, y & 15];
            f.State = TileState.Solid;
            f.Type  = type;
        }

        void ClearFront(int x, int y)
        {
            if ((uint)x >= GdW || (uint)y >= GdH) return;
            var ch = chunks[new Point(x >> 4, y >> 4)];
            ch.FrontTiles[x & 15, y & 15] = default;
        }

        bool IsMidSolid(int x, int y)
        {
            if ((uint)x >= GdW || (uint)y >= GdH) return false;
            return chunks[new Point(x >> 4, y >> 4)].Tiles[x & 15, y & 15].State != TileState.Empty;
        }

        // Organic elliptical leaf blob on +1 (leaves stay off solid mid tiles unless stacked explicitly).
        void LeafBlob(int cx, int cy, float rx, float ry, uint seed, bool skipMid = true)
        {
            int x0 = Math.Max(GdWall, cx - (int)MathF.Ceiling(rx) - 1);
            int x1 = Math.Min(GdW - GdWall - 1, cx + (int)MathF.Ceiling(rx) + 1);
            int y0 = Math.Max(1, cy - (int)MathF.Ceiling(ry) - 1);
            int y1 = Math.Min(GdFloor - 1, cy + (int)MathF.Ceiling(ry) + 1);
            float invRx = 1f / MathF.Max(1f, rx);
            float invRy = 1f / MathF.Max(1f, ry);
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                if (skipMid && IsMidSolid(x, y)) continue;
                float nx = (x - cx) * invRx, ny = (y - cy) * invRy;
                uint h = (uint)(x * 374761393 + y * 668265263) ^ seed;
                h = (h ^ (h >> 13)) * 1274126177u;
                float jitter = ((h >> 8) / (float)(1 << 24) - 0.5f) * 0.24f;
                if (nx * nx + ny * ny <= 1f + jitter)
                    SetFront(x, y);
            }
        }

        // ── Base ground, bedrock, and end walls ─────────────────────────────────
        for (int x = 0; x < GdW; x++)
        {
            for (int y = 0; y < GdH; y++)
            {
                if (x < GdWall || x >= GdW - GdWall || y >= GdBedrockRow)
                {
                    SetMid(x, y, TileType.Hardened);
                }
                else if (y >= GdFloor)
                {
                    SetMid(x, y, y < GdFloor + 4 ? TileType.Dirt : TileType.Stone);
                }
            }
        }

        // ── Station 1: Walk-through +1 leaves hedge + broadleaf oak over AFK P2 ─
        // Low hedge arch (x 18..25, y 38..41, rounded top row y 37) to test leaf drag & alpha.
        for (int x = 18; x <= 25; x++)
            for (int y = GdFloor - 4; y <= GdFloor - 1; y++)
                SetFront(x, y);
        for (int x = 19; x <= 24; x++)
            SetFront(x, GdFloor - 5);

        // Broadleaf oak at x 34..35 (trunk height 12, wide canopy + low overhanging bough over P2 at x 38).
        for (int y = GdFloor - 12; y <= GdFloor + 1; y++)
        {
            SetBack(34, y);
            SetBack(35, y);
        }
        // Flared roots + upper forked boughs.
        SetBack(33, GdFloor - 1); SetBack(33, GdFloor);
        SetBack(36, GdFloor - 1); SetBack(36, GdFloor);
        for (int i = 0; i < 3; i++)
        {
            SetBack(33 - i, GdFloor - 10 - (i / 2));
            SetBack(36 + i, GdFloor - 11 - (i / 2));
        }
        LeafBlob(35, GdFloor - 13, 6.2f, 3.6f, 0x1101u);
        LeafBlob(30, GdFloor - 11, 3.6f, 2.8f, 0x1102u);
        LeafBlob(39, GdFloor - 11, 4.0f, 3.0f, 0x1103u);
        // Low hanging foliage curtain over P2 (x 37..41, y 36..39) to test sightlines & grab-under-tree.
        for (int x = 37; x <= 41; x++)
            for (int y = GdFloor - 6; y <= GdFloor - 3; y++)
                SetFront(x, y);
        SetFront(38, GdFloor - 2);
        SetFront(39, GdFloor - 2);

        // ── Station 2: Trunk cling, slide, jump-climb & tree-to-tree wall-jumping ─
        // 1-wide sapling at x 49.
        for (int y = GdFloor - 7; y <= GdFloor + 1; y++) SetBack(49, y);
        LeafBlob(49, GdFloor - 8, 2.4f, 1.8f, 0x2201u);

        // Straight 2-wide oak at x 55..56 with 0 Planks lookout deck at y = GdFloor - 8.
        for (int y = GdFloor - 14; y <= GdFloor + 1; y++)
        {
            SetBack(55, y);
            SetBack(56, y);
        }
        SetBack(54, GdFloor - 1); SetBack(54, GdFloor);
        SetBack(57, GdFloor - 1); SetBack(57, GdFloor);
        LeafBlob(56, GdFloor - 15, 5.2f, 3.2f, 0x2202u);
        for (int x = 57; x <= 61; x++)
        {
            SetMid(x, GdFloor - 8, TileType.Planks);
            ClearFront(x, GdFloor - 8);
        }
        SetBack(57, GdFloor - 7); // diagonal wood brace under deck

        // Twin wall-jump trunks: leaning trunk (x 67..68 -> 68..69) & tall straight trunk (x 76..77),
        // 6-7 tiles apart, linked by a 0 Planks canopy bridge and topped with an upper lookout deck.
        for (int y = GdFloor - 15; y <= GdFloor + 1; y++)
        {
            int shift = (GdFloor - y) >= 8 ? 1 : 0;
            SetBack(67 + shift, y);
            SetBack(68 + shift, y);
        }
        SetBack(66, GdFloor - 1); SetBack(66, GdFloor);
        SetBack(69, GdFloor - 1); SetBack(69, GdFloor);
        LeafBlob(69, GdFloor - 16, 4.5f, 2.8f, 0x2203u);

        for (int y = GdFloor - 17; y <= GdFloor + 1; y++)
        {
            SetBack(76, y);
            SetBack(77, y);
        }
        SetBack(75, GdFloor - 1); SetBack(75, GdFloor);
        SetBack(78, GdFloor - 1); SetBack(78, GdFloor);
        LeafBlob(77, GdFloor - 18, 5.4f, 3.2f, 0x2204u);

        // Canopy bridge between leaning trunk and tall trunk (y = GdFloor - 12, x 70..75).
        for (int x = 70; x <= 75; x++)
        {
            SetMid(x, GdFloor - 12, TileType.Planks);
            ClearFront(x, GdFloor - 12);
        }
        SetBack(70, GdFloor - 11);
        SetBack(75, GdFloor - 11);

        // Upper lookout deck off right trunk (y = GdFloor - 15, x 78..82).
        for (int x = 78; x <= 82; x++)
        {
            SetMid(x, GdFloor - 15, TileType.Planks);
            ClearFront(x, GdFloor - 15);
        }
        SetBack(78, GdFloor - 14);

        // ── Station 3: Stacked Z-cells, top-first destruction, recoil & building ─
        // Pillar A: full 3-layer stack (+1 Leaves + 0 Dirt + -1 Wood) at x 92..93.
        for (int x = 92; x <= 93; x++)
            for (int y = GdFloor - 5; y <= GdFloor - 1; y++)
            {
                SetBack(x, y, TileType.Wood);
                SetMid(x, y, TileType.Dirt);
                SetFront(x, y, TileType.Leaves);
            }

        // Pillar B: +1 Leaves stacked directly over 0 Stone at x 99..100 (recoil handoff + no leaf armor).
        for (int x = 99; x <= 100; x++)
            for (int y = GdFloor - 5; y <= GdFloor - 1; y++)
            {
                SetMid(x, y, TileType.Stone);
                SetFront(x, y, TileType.Leaves);
            }

        // Panel C: bare -1 Wood back-wall in open air at x 107..112 (recoil on wood + RMB build onto -1).
        for (int x = 107; x <= 112; x++)
            for (int y = GdFloor - 6; y <= GdFloor - 1; y++)
                SetBack(x, y, TileType.Wood);

        // ── Station 4: Calm deep swim tank, stepped underwater bed & submerged trunk ─
        // Lake spans x 127..161 (35 tiles wide). Water surface sits at GdWaterRow (row 43),
        // 1 tile below the dry grass rims at x <= 126 and x 162..167.
        int LakeBedRow(int x)
        {
            if (x <= 129) return GdWaterRow + 1;    // 1-tile shallow wading shelf (bed row 44)
            if (x <= 146) return GdWaterRow + 9;    // 9-tile-deep open swim lane (bed row 52)
            if (x <= 150) return GdWaterRow + 7;    // underwater step 1 (bed row 50)
            if (x <= 154) return GdWaterRow + 5;    // underwater step 2 (bed row 48)
            if (x <= 158) return GdWaterRow + 3;    // underwater step 3 (bed row 46)
            return GdWaterRow + 6;                  // deep channel beside right bank (bed row 49)
        }

        for (int x = 127; x <= 161; x++)
        {
            int bed = LakeBedRow(x);
            for (int y = GdFloor; y < bed; y++)
            {
                if (y < GdWaterRow) ClearMid(x, y);
                else                SetWater(x, y);
            }
            for (int y = bed; y < GdBedrockRow; y++)
                SetMid(x, y, y < bed + 2 ? TileType.Mud : TileType.Stone);
        }

        // Submerged -1 Wood trunk rising out of underwater step 3 (x 156..157) through the waterline.
        for (int y = GdFloor - 6; y <= GdWaterRow + 4; y++)
        {
            SetBack(156, y);
            SetBack(157, y);
        }
        LeafBlob(157, GdFloor - 8, 3.2f, 2.2f, 0x4401u);

        // ── Station 5: Tall cliff waterfall, catch pool & stepped back descent ──
        // Catch basin: x 168..185 (18 tiles wide, 7 tiles deep, bed row 50).
        const int catchBed = GdWaterRow + 7;
        for (int x = 168; x <= 185; x++)
        {
            for (int y = GdFloor; y < catchBed; y++)
            {
                if (y < GdWaterRow) ClearMid(x, y);
                else                SetWater(x, y);
            }
            for (int y = catchBed; y < GdBedrockRow; y++)
                SetMid(x, y, y < catchBed + 2 ? TileType.Mud : TileType.Stone);
        }

        // Stone cliff (x 186..199, top row GdCliffTop = 29), with a 2-tile retaining lip at GdLipX
        // and the waterfall's source block at (GdSourceX, GdCliffTop - 1) flowing left over the edge.
        for (int x = GdCliffX0; x <= GdCliffX1; x++)
        {
            for (int y = GdCliffTop; y < GdBedrockRow; y++)
            {
                bool grassCap = x >= GdLipX + 1 && y < GdCliffTop + 2;
                SetMid(x, y, grassCap ? TileType.Dirt : TileType.Stone);
            }
        }
        SetMid(GdLipX, GdCliffTop - 1, TileType.Stone);
        SetMid(GdLipX, GdCliffTop - 2, TileType.Stone);
        SetWater(GdSourceX, GdCliffTop - 1);

        // Lookout oak on the cliff summit (x 196..197).
        for (int y = GdCliffTop - 8; y <= GdCliffTop + 1; y++)
        {
            SetBack(196, y);
            SetBack(197, y);
        }
        LeafBlob(197, GdCliffTop - 9, 3.8f, 2.5f, 0x5501u);

        // One-tile steps down the far side of the cliff (x 200..212) back to GdFloor.
        for (int x = GdCliffX1 + 1; x <= GdCliffX1 + (GdFloor - GdCliffTop); x++)
        {
            int top = GdCliffTop + (x - GdCliffX1);
            for (int y = top; y < GdBedrockRow; y++)
                SetMid(x, y, TileType.Stone);
        }

        return chunks;
    }
}
