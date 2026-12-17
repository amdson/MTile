using System;

namespace MTile;

// Lush forest feature pass for WorldGenerator (WorldGenConfig.ForestFeatures = true).
//
// Everything is a pure function of (Seed, slot index) + HeightAt(x), evaluated independently
// for every chunk whose bounding box overlaps a slot's feature footprint. Because adjacent
// chunks derive the exact same TreeSpec / Bridge / Ruin for any overlapping slot, there are
// never chunk-boundary seams and rollback regeneration is bit-for-bit deterministic.
// Trees live off the mid plane: leaves on +1, wood on -1 (see the stamping helpers).
public sealed partial class WorldGenerator
{
    private const int ForestMaxRadius = 15;   // max horizontal reach of any tree or bridge from its slot

    private enum ForestSlotKind : byte { Empty, Oak, Giant, Pine, Sapling, Ruin }

    private readonly struct ForestSlot
    {
        public readonly ForestSlotKind Kind;
        public readonly int X;              // trunk / structure anchor world tile X
        public readonly int BaseY;          // SurfaceY(X)
        public readonly int Height;         // trunk / wall height in tiles
        public readonly int Width;          // trunk width (1, 2, or 3)
        public readonly int Lean;           // -1, 0, or +1 gentle upper-trunk drift
        public readonly int CrownRadius;    // horizontal reach of canopy
        public readonly int CrownHeight;    // vertical thickness of canopy
        public readonly bool HasDeck;       // wooden planks lookout deck on a Giant or Oak
        public readonly int DeckSide;       // -1 or +1
        public readonly int DeckY;          // world tile Y of deck floor
        public readonly uint Hash;

        public ForestSlot(ForestSlotKind kind, int x, int baseY, int height, int width, int lean,
                          int crownRadius, int crownHeight, bool hasDeck, int deckSide, int deckY, uint hash)
        {
            Kind = kind; X = x; BaseY = baseY; Height = height; Width = width; Lean = lean;
            CrownRadius = crownRadius; CrownHeight = crownHeight;
            HasDeck = hasDeck; DeckSide = deckSide; DeckY = deckY; Hash = hash;
        }

        public bool IsTallTree => Kind is ForestSlotKind.Oak or ForestSlotKind.Giant or ForestSlotKind.Pine;
    }

    // Extra slots evaluated on each side of the ones ForestMaxRadius says can reach a chunk.
    // Tests raise it to check that the window misses nothing (a feature cut at a chunk
    // border); the game never sets it.
    internal int ForestSlotPad { get; init; } = 1;

    private void ApplyForestFeatures(Chunk chunk, int baseX, int baseY)
    {
        int spacing = Math.Max(10, _cfg.TreeSpacing);
        int sMin = FloorDiv(baseX - ForestMaxRadius, spacing) - ForestSlotPad;
        int sMax = FloorDiv(baseX + Chunk.Size - 1 + ForestMaxRadius, spacing) + ForestSlotPad;

        // Pass 1: mossy cobblestone ruins & low hillside shrubs (under canopies).
        for (int s = sMin; s <= sMax; s++)
        {
            var slot = EvalSlot(s, spacing);
            if (slot.Kind == ForestSlotKind.Ruin)
                StampRuin(chunk, baseX, baseY, in slot);
            StampUndergrowth(chunk, baseX, baseY, s, spacing);
        }

        // Pass 2: foliage canopies on +1 (only in front of open air, so earth and ruins stay
        // uncovered).
        for (int s = sMin; s <= sMax; s++)
        {
            var slot = EvalSlot(s, spacing);
            if (slot.Kind is ForestSlotKind.Oak or ForestSlotKind.Giant or ForestSlotKind.Pine or ForestSlotKind.Sapling)
                StampCanopy(chunk, baseX, baseY, in slot);
        }

        // Pass 3: trunks, flared roots, and climbing boughs on -1. They sit behind the canopy
        // inside the crown, and roots run 2 tiles down behind the soil so sloped trees never
        // float, without cutting the ground.
        for (int s = sMin; s <= sMax; s++)
        {
            var slot = EvalSlot(s, spacing);
            if (slot.Kind is ForestSlotKind.Oak or ForestSlotKind.Giant or ForestSlotKind.Pine or ForestSlotKind.Sapling)
                StampTrunk(chunk, baseX, baseY, in slot);
        }

        // Pass 4: elevated wooden plank treehouse decks & canopy bridges between adjacent tall
        // trees, on the mid plane (walkable); a plank clears the leaf in front of it.
        for (int s = sMin; s <= sMax; s++)
        {
            var slot = EvalSlot(s, spacing);
            if (slot.HasDeck)
                StampDeck(chunk, baseX, baseY, in slot);

            if (slot.IsTallTree)
            {
                var next = EvalSlot(s + 1, spacing);
                if (next.IsTallTree)
                    TryStampBridge(chunk, baseX, baseY, s, in slot, in next);
            }
        }
    }

    private void ApplyLoneTree(Chunk chunk, int baseX, int baseY)
    {
        int x = _cfg.LoneTreeX;
        var oak = new ForestSlot(ForestSlotKind.Oak, x, SurfaceY(x), height: 13, width: 2, lean: 1,
                                 crownRadius: 8, crownHeight: 7, hasDeck: false, deckSide: 1, deckY: 0,
                                 SlotHash(_cfg.Seed, x, 0x9C0D1E2Fu));
        StampCanopy(chunk, baseX, baseY, in oak);
        StampTrunk(chunk, baseX, baseY, in oak);
    }

    private ForestSlot EvalSlot(int slotIndex, int spacing)
    {
        uint h0 = SlotHash(_cfg.Seed, slotIndex, 0xA1B2C3D4u);
        uint h1 = SlotHash(_cfg.Seed, slotIndex, 0x5E6F7A8Bu);
        uint h2 = SlotHash(_cfg.Seed, slotIndex, 0x9C0D1E2Fu);

        int margin = Math.Min(3, spacing / 4);
        int span = Math.Max(1, spacing - 2 * margin);
        int x = slotIndex * spacing + margin + (int)(h0 % (uint)span);

        // Keep the world boundary clear if bounded.
        if (_cfg.BoundaryHalfWidth > 0 && Math.Abs(x) > _cfg.BoundaryHalfWidth - 6)
            return default;

        // Keep only the immediate P1 (x=0) and P2 (x≈+9) spawn spots clear of trunks/walls
        // so both players land on open grass while lush trees frame them immediately nearby.
        if ((x >= -2 && x <= 2) || (x >= 7 && x <= 11))
            return default;

        // No tree stands where the lake feature carves the ground away: it would be cut in
        // half, leaving a canopy hanging over nothing.
        if (InLakeCarve(x)) return default;

        int baseY = SurfaceY(x);
        float elev = _cfg.GroundLevel - baseY;
        float slope = MathF.Abs(HeightAt(x + 2) - HeightAt(x - 2)) * 0.25f;

        // Sheer cliff faces stay bare mossy stone.
        if (slope > 1.25f)
            return default;

        float roll = HashFloat(h0 >> 8);
        if (roll > _cfg.TreeDensity)
        {
            // Tree-free slot: occasionally place a mossy cobblestone ruin on gentler slopes.
            if (slope < 0.70f && HashFloat(h1) < _cfg.RuinChance)
            {
                int ruinH = 4 + (int)(h2 % 3);   // 4..6 tiles tall
                int ruinW = 5 + (int)((h2 >> 4) % 4); // 5..8 tiles wide
                return new ForestSlot(ForestSlotKind.Ruin, x, baseY, ruinH, ruinW, 0, 0, 0, false, 0, 0, h1);
            }
            return default;
        }

        // Choose tree archetype by elevation and hash.
        float typeRoll = HashFloat(h1);
        ForestSlotKind kind;
        if (slope > 0.90f)
            kind = typeRoll < 0.55f ? ForestSlotKind.Pine : ForestSlotKind.Sapling;
        else if (elev >= 12f)
            kind = typeRoll < 0.50f ? ForestSlotKind.Pine
                 : typeRoll < 0.85f ? ForestSlotKind.Oak
                 :                    ForestSlotKind.Sapling;
        else
            kind = typeRoll < 0.17f ? ForestSlotKind.Giant
                 : typeRoll < 0.65f ? ForestSlotKind.Oak
                 : typeRoll < 0.85f ? ForestSlotKind.Pine
                 :                    ForestSlotKind.Sapling;

        int lean = (int)(h2 % 3) - 1;   // -1, 0, +1
        int height, width, crownR, crownH;
        bool hasDeck = false;
        int deckSide = (h2 & 8) != 0 ? 1 : -1;
        int deckY = baseY;

        switch (kind)
        {
            case ForestSlotKind.Giant:
                height = 17 + (int)((h1 >> 8) % 6);    // 17..22
                width  = 3;
                crownR = 8 + (int)((h2 >> 8) % 3);     // 8..10 (17..21 wide)
                crownH = 7 + (int)((h2 >> 12) % 3);    // 7..9
                hasDeck = HashFloat(h2 >> 16) < 0.60f;
                deckY = baseY - (7 + (int)((h1 >> 16) % 4)); // 7..10 tiles up
                break;

            case ForestSlotKind.Oak:
                height = 10 + (int)((h1 >> 8) % 5);    // 10..14
                width  = 2;
                crownR = 5 + (int)((h2 >> 8) % 3);     // 5..7 (11..15 wide)
                crownH = 5 + (int)((h2 >> 12) % 2);    // 5..6
                hasDeck = HashFloat(h2 >> 16) < 0.18f;
                deckY = baseY - (5 + (int)((h1 >> 16) % 3));
                break;

            case ForestSlotKind.Pine:
                height = 13 + (int)((h1 >> 8) % 6);    // 13..18
                width  = (h2 & 4) != 0 ? 2 : 1;
                crownR = 4 + (int)((h2 >> 8) % 2);     // 4..5
                crownH = height - 4;
                lean   = 0;                             // pines stand straight
                break;

            default: // Sapling
                height = 5 + (int)((h1 >> 8) % 3);     // 5..7
                width  = 1;
                crownR = 2 + (int)((h2 >> 8) % 2);     // 2..3
                crownH = 3;
                lean   = 0;
                break;
        }

        return new ForestSlot(kind, x, baseY, height, width, lean, crownR, crownH, hasDeck, deckSide, deckY, h2);
    }

    // ---- stamping helpers ------------------------------------------------------------
    //
    // Layers (Plans/TODO_GROUP_D_PLAN.md D1): foliage goes on +1 (FrontTiles), natural wood
    // on -1 (BackTiles), everything walkable (planks, cobblestone) on the mid plane. Wood and
    // leaves never touch chunk.Tiles, so the ground under and around a tree is exactly the
    // ground the heightfield made.

    // Foliage on +1, only in front of open mid air (as before: canopies never cover
    // ground, ruins or decks) and never over another leaf.
    private static void SetLeaves(Chunk chunk, int baseX, int baseY, int wx, int wy)
    {
        int lx = wx - baseX, ly = wy - baseY;
        if ((uint)lx >= Chunk.Size || (uint)ly >= Chunk.Size) return;
        if (chunk.Tiles[lx, ly].State != TileState.Empty) return;
        ref var f = ref chunk.FrontTiles[lx, ly];
        if (f.State != TileState.Empty) return;
        f.State = TileState.Solid;
        f.Type  = TileType.Leaves;
    }

    // Natural wood on -1. Unconditional: a trunk behind ground, a ruin or another trunk
    // is just hidden, and the mid plane is never touched.
    private static void SetWood(Chunk chunk, int baseX, int baseY, int wx, int wy)
    {
        int lx = wx - baseX, ly = wy - baseY;
        if ((uint)lx >= Chunk.Size || (uint)ly >= Chunk.Size) return;
        ref var b = ref chunk.BackTiles[lx, ly];
        b.State = TileState.Solid;
        b.Type  = TileType.Wood;
    }

    // A mid block into open mid air. A leaf in front of the cell is removed so the
    // feature reads as it did when leaves were mid blocks it replaced.
    private static void SetMidIfAir(Chunk chunk, int baseX, int baseY, int wx, int wy, TileType type)
    {
        int lx = wx - baseX, ly = wy - baseY;
        if ((uint)lx >= Chunk.Size || (uint)ly >= Chunk.Size) return;
        ref var t = ref chunk.Tiles[lx, ly];
        if (t.State != TileState.Empty) return;
        t.State = TileState.Solid;
        t.Type  = type;
        chunk.FrontTiles[lx, ly] = default;
    }

    // ---- trees: canopy ---------------------------------------------------------------

    private void StampCanopy(Chunk chunk, int baseX, int baseY, in ForestSlot s)
    {
        int topX = s.X + s.Lean;
        int topY = s.BaseY - s.Height;

        if (s.Kind == ForestSlotKind.Pine)
        {
            // Tiered conifer boughs tapering toward a pointed spire tip.
            int startY = s.BaseY - Math.Max(4, s.Height / 3);
            int tier = 0;
            for (int y = startY; y >= topY - 3; y--)
            {
                float t = (startY - y) / (float)Math.Max(1, startY - (topY - 3)); // 0 bottom .. 1 tip
                int baseR = (int)MathF.Round((1f - t * 0.88f) * (s.CrownRadius + 1));
                // Stepped bough silhouette: every 3rd row indents slightly for conifer tiers.
                int indent = (tier % 3 == 2 && y > topY - 1) ? 1 : 0;
                int r = Math.Max(0, baseR - indent);
                if (y == topY - 3) r = 0;
                for (int dx = -r; dx <= r + (s.Width - 1); dx++)
                {
                    if (Math.Abs(dx) == r && r >= 2 && (CellHash(s.X + dx, y, s.Hash) & 3) == 0)
                        continue;
                    SetLeaves(chunk, baseX, baseY, s.X + dx, y);
                }
                tier++;
            }
            return;
        }

        if (s.Kind == ForestSlotKind.Sapling)
        {
            StampLeafBlob(chunk, baseX, baseY, topX, topY - 1, s.CrownRadius, 2.2f, s.Hash);
            return;
        }

        // Broadleaf Oak or Ancient Giant: overlapping organic leaf lobes.
        float rx = s.CrownRadius;
        float ry = s.CrownHeight * 0.52f;
        int cx = topX + s.Width / 2;
        int cy = topY - 1;

        // Central crown dome
        StampLeafBlob(chunk, baseX, baseY, cx, cy - 1, rx * 0.78f, ry * 1.05f, s.Hash ^ 0x11u);
        // Asymmetric left & right shoulder lobes
        int leftOff  = (int)MathF.Round(rx * 0.52f);
        int rightOff = (int)MathF.Round(rx * 0.50f);
        int leftDy   = (s.Hash & 1) != 0 ? 1 : 0;
        int rightDy  = (s.Hash & 2) != 0 ? 0 : 1;
        StampLeafBlob(chunk, baseX, baseY, cx - leftOff,  cy + leftDy,  rx * 0.58f, ry * 0.82f, s.Hash ^ 0x22u);
        StampLeafBlob(chunk, baseX, baseY, cx + rightOff, cy + rightDy, rx * 0.58f, ry * 0.82f, s.Hash ^ 0x33u);

        if (s.Kind == ForestSlotKind.Giant)
        {
            // Upper crown tier + lower mid-bough foliage clusters on ancient giants.
            StampLeafBlob(chunk, baseX, baseY, cx + ((s.Hash & 4) != 0 ? 1 : -1), cy - (int)MathF.Round(ry * 0.9f),
                          rx * 0.62f, ry * 0.80f, s.Hash ^ 0x44u);
            StampLeafBlob(chunk, baseX, baseY, cx - (int)MathF.Round(rx * 0.75f), cy + 3,
                          rx * 0.42f, ry * 0.55f, s.Hash ^ 0x55u);
            StampLeafBlob(chunk, baseX, baseY, cx + (int)MathF.Round(rx * 0.75f), cy + 2,
                          rx * 0.42f, ry * 0.55f, s.Hash ^ 0x66u);
        }
    }

    private static void StampLeafBlob(Chunk chunk, int baseX, int baseY, int cx, int cy, float rx, float ry, uint seed)
    {
        int ix0 = Math.Max(baseX, cx - (int)MathF.Ceiling(rx) - 1);
        int ix1 = Math.Min(baseX + Chunk.Size - 1, cx + (int)MathF.Ceiling(rx) + 1);
        int iy0 = Math.Max(baseY, cy - (int)MathF.Ceiling(ry) - 1);
        int iy1 = Math.Min(baseY + Chunk.Size - 1, cy + (int)MathF.Ceiling(ry) + 1);
        if (ix0 > ix1 || iy0 > iy1) return;

        float invRx = 1f / MathF.Max(1f, rx);
        float invRy = 1f / MathF.Max(1f, ry);

        for (int wy = iy0; wy <= iy1; wy++)
        for (int wx = ix0; wx <= ix1; wx++)
        {
            float nx = (wx - cx) * invRx;
            float ny = (wy - cy) * invRy;
            float d2 = nx * nx + ny * ny;
            // Subtle organic edge ruffle so canopies read as leafy clumps, not geometric ovals.
            float jitter = (HashFloat(CellHash(wx, wy, seed)) - 0.5f) * 0.28f;
            if (d2 <= 1.0f + jitter)
                SetLeaves(chunk, baseX, baseY, wx, wy);
        }
    }

    // ---- trees: trunk, roots & boughs ------------------------------------------------

    private void StampTrunk(Chunk chunk, int baseX, int baseY, in ForestSlot s)
    {
        int topY = s.BaseY - s.Height;
        int halfH = s.Height / 2;

        // Vertical trunk shaft with gentle lean in the upper half.
        for (int y = s.BaseY + 2; y >= topY; y--)
        {
            int shift = (s.BaseY - y) >= halfH ? s.Lean : 0;
            for (int w = 0; w < s.Width; w++)
            {
                int wx = s.X + shift + w;
                SetWood(chunk, baseX, baseY, wx, y);
            }
        }

        // Flared roots gripping the hill slope so trunks feel anchored into the earth.
        if (s.Width >= 2)
        {
            int leftSurf  = SurfaceY(s.X - 1);
            int rightSurf = SurfaceY(s.X + s.Width);
            for (int y = Math.Min(s.BaseY, leftSurf) - 1; y <= leftSurf + 1; y++)
                if (y >= s.BaseY - 1) SetWood(chunk, baseX, baseY, s.X - 1, y);
            for (int y = Math.Min(s.BaseY, rightSurf) - 1; y <= rightSurf + 1; y++)
                if (y >= s.BaseY - 1) SetWood(chunk, baseX, baseY, s.X + s.Width, y);
        }
        if (s.Kind == ForestSlotKind.Giant)
        {
            // Wide buttress root flares + climbable mid-trunk boughs.
            int l2 = SurfaceY(s.X - 2);
            int r2 = SurfaceY(s.X + s.Width + 1);
            SetWood(chunk, baseX, baseY, s.X - 2, l2);
            SetWood(chunk, baseX, baseY, s.X - 2, l2 + 1);
            SetWood(chunk, baseX, baseY, s.X + s.Width + 1, r2);
            SetWood(chunk, baseX, baseY, s.X + s.Width + 1, r2 + 1);

            // Stepped side limbs (climbable ledges up the giant trunk).
            int bough1Y = s.BaseY - 6;
            int bough2Y = s.BaseY - 12;
            int side1 = (s.Hash & 16) != 0 ? 1 : -1;
            int side2 = -side1;
            StampBough(chunk, baseX, baseY, side1 > 0 ? s.X + s.Width : s.X - 1, bough1Y, side1, 3);
            StampBough(chunk, baseX, baseY, side2 > 0 ? s.X + s.Width : s.X - 1, bough2Y, side2, 4);
        }

        // Upper forked boughs reaching into the crown (Oaks and Giants).
        if (s.Kind is ForestSlotKind.Oak or ForestSlotKind.Giant)
        {
            int forkY = topY + 2;
            int cx = s.X + s.Lean;
            int reach = s.Kind == ForestSlotKind.Giant ? 4 : 2;
            StampBough(chunk, baseX, baseY, cx - 1, forkY, -1, reach);
            StampBough(chunk, baseX, baseY, cx + s.Width, forkY - 1, +1, reach);
        }
    }

    private static void StampBough(Chunk chunk, int baseX, int baseY, int startX, int startY, int dir, int length)
    {
        for (int i = 0; i < length; i++)
        {
            int wx = startX + dir * i;
            int wy = startY - (i / 2);
            SetWood(chunk, baseX, baseY, wx, wy);
        }
    }

    // ---- wooden plank decks & canopy bridges -----------------------------------------

    private static void StampDeck(Chunk chunk, int baseX, int baseY, in ForestSlot s)
    {
        int deckLen = s.Kind == ForestSlotKind.Giant ? 6 : 4;
        int startX = s.DeckSide > 0 ? s.X + s.Width : s.X - deckLen;
        for (int i = 0; i < deckLen; i++)
            SetMidIfAir(chunk, baseX, baseY, startX + i, s.DeckY, TileType.Planks);

        // Diagonal wooden brace beneath the deck against the trunk.
        int braceX = s.DeckSide > 0 ? s.X + s.Width : s.X - 1;
        SetWood(chunk, baseX, baseY, braceX, s.DeckY + 1);
    }

    private void TryStampBridge(Chunk chunk, int baseX, int baseY, int slotIndex,
                                in ForestSlot left, in ForestSlot right)
    {
        uint h = SlotHash(_cfg.Seed, slotIndex, 0xB71D6E01u);
        if (HashFloat(h) > _cfg.BridgeChance) return;

        int x0 = left.X + left.Width;
        int x1 = right.X - 1;
        int span = x1 - x0 + 1;
        if (span < 5 || span > 20) return;

        // Bridge connects upper-mid trunks; skip if the two trees are too far apart vertically.
        int yLeft  = left.BaseY  - Math.Max(5, (int)(left.Height * 0.56f));
        int yRight = right.BaseY - Math.Max(5, (int)(right.Height * 0.56f));
        if (Math.Abs(yLeft - yRight) > 7) return;

        // Ensure the bridge stays at least 4 tiles above ground at its midpoint.
        int midX = (x0 + x1) / 2;
        int midY = (yLeft + yRight) / 2 + 1;
        if (midY > SurfaceY(midX) - 4) return;

        for (int wx = x0; wx <= x1; wx++)
        {
            float t = (wx - x0) / (float)Math.Max(1, x1 - x0);
            // Gentle 1-tile suspension sag in the middle.
            float sag = MathF.Sin(t * MathF.PI) * 1.15f;
            int wy = (int)MathF.Round(yLeft + (yRight - yLeft) * t + sag);
            SetMidIfAir(chunk, baseX, baseY, wx, wy, TileType.Planks);
        }

        // Wood end-brackets tucked under each side of the bridge.
        SetWood(chunk, baseX, baseY, x0, yLeft + 1);
        SetWood(chunk, baseX, baseY, x1, yRight + 1);
    }

    // ---- weathered cobblestone ruins & low hillside undergrowth ----------------------

    private void StampRuin(Chunk chunk, int baseX, int baseY, in ForestSlot s)
    {
        int x0 = s.X - s.Width / 2;
        int x1 = x0 + s.Width - 1;
        int leftY  = SurfaceY(x0);
        int rightY = SurfaceY(x1);
        int topY   = Math.Min(leftY, rightY) - s.Height;

        bool arch = (s.Hash & 1) == 0;
        if (arch)
        {
            // Mossy cobblestone archway: two pillars, a partially weathered lintel, draped vines.
            for (int y = leftY + 1; y >= topY; y--)
                SetMidIfAir(chunk, baseX, baseY, x0, y, TileType.Cobblestone);
            for (int y = rightY + 1; y >= topY; y--)
                SetMidIfAir(chunk, baseX, baseY, x1, y, TileType.Cobblestone);

            for (int wx = x0; wx <= x1; wx++)
            {
                // Leave a crumbling notch on one stone for ruined character.
                if (wx == x0 + s.Width / 2 && (s.Hash & 2) != 0) continue;
                SetMidIfAir(chunk, baseX, baseY, wx, topY, TileType.Cobblestone);
            }

            // Leafy vines draping over one corner of the arch.
            int vineX = (s.Hash & 4) != 0 ? x0 : x1;
            SetLeaves(chunk, baseX, baseY, vineX, topY - 1);
            SetLeaves(chunk, baseX, baseY, vineX + (vineX == x0 ? 1 : -1), topY - 1);
            SetLeaves(chunk, baseX, baseY, vineX + (vineX == x0 ? -1 : 1), topY);
        }
        else
        {
            // Stepped cobblestone retaining terrace topped with weathered planks.
            int terraceY = Math.Min(leftY, rightY) - 3;
            for (int wx = x0; wx <= x1; wx++)
            {
                int sy = SurfaceY(wx);
                for (int y = sy + 1; y >= terraceY + 1; y--)
                    SetMidIfAir(chunk, baseX, baseY, wx, y, TileType.Cobblestone);
                SetMidIfAir(chunk, baseX, baseY, wx, terraceY, TileType.Planks);
            }
        }
    }

    private void StampUndergrowth(Chunk chunk, int baseX, int baseY, int slotIndex, int spacing)
    {
        uint h = SlotHash(_cfg.Seed, slotIndex, 0x3377AA55u);
        if (HashFloat(h) > 0.55f) return;

        int bx = slotIndex * spacing + (int)((h >> 8) % (uint)spacing);
        if ((bx >= -2 && bx <= 2) || (bx >= 7 && bx <= 11)) return;   // keep spawn feet tidy
        if (_cfg.BoundaryHalfWidth > 0 && Math.Abs(bx) > _cfg.BoundaryHalfWidth - 4) return;
        if (InLakeCarve(bx)) return;

        float slope = MathF.Abs(HeightAt(bx + 1) - HeightAt(bx - 1)) * 0.5f;
        if (slope > 1.1f) return;

        int sy = SurfaceY(bx);
        bool boulder = (h & 4) != 0;
        if (boulder)
        {
            // Mossy cobblestone outcrop peeking out of the hillside.
            SetMidIfAir(chunk, baseX, baseY, bx, sy - 1, TileType.Cobblestone);
            SetMidIfAir(chunk, baseX, baseY, bx + 1, SurfaceY(bx + 1) - 1, TileType.Cobblestone);
            if ((h & 8) != 0) SetMidIfAir(chunk, baseX, baseY, bx, sy - 2, TileType.Cobblestone);
        }
        else
        {
            // Low leafy hillside shrub (1–2 tiles tall, easy to jump over or slash through).
            int w = 2 + (int)((h >> 16) % 3);   // 2..4 wide
            for (int dx = 0; dx < w; dx++)
            {
                int wx = bx + dx;
                int y = SurfaceY(wx);
                SetLeaves(chunk, baseX, baseY, wx, y - 1);
                if (dx > 0 && dx < w - 1)
                    SetLeaves(chunk, baseX, baseY, wx, y - 2);
            }
        }
    }

    // ---- deterministic hashing -------------------------------------------------------

    private static int FloorDiv(int n, int d) => n >= 0 ? n / d : -((-n + d - 1) / d);

    private static uint SlotHash(int seed, int slot, uint salt)
    {
        unchecked
        {
            uint h = (uint)seed ^ salt ^ ((uint)slot * 0x9E3779B9u);
            h ^= h >> 16; h *= 0x7FEB352Du;
            h ^= h >> 15; h *= 0x846CA68Bu;
            h ^= h >> 16;
            return h;
        }
    }

    private static uint CellHash(int x, int y, uint seed)
    {
        unchecked
        {
            uint h = seed ^ ((uint)x * 0x27D4EB2Du) ^ ((uint)y * 0x165667B1u + 0x9E3779B9u);
            h ^= h >> 16; h *= 0x7FEB352Du;
            h ^= h >> 15; h *= 0x846CA68Bu;
            h ^= h >> 16;
            return h;
        }
    }

    private static float HashFloat(uint h) => (h & 0x00FFFFFFu) / 16777216f;
}
