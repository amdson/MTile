# TODO Group D — Z-Layer Blocks & Swimming Rework Plan

**Status:** Implemented on `todo-group-d`, 2026-12-17; awaiting playtest  
**Source:** [todo.txt](../todo.txt) (`TODO GROUP D`, lines 10–12)  
**Scope:**
1. **Terraria-style Z-layers (`-1`, `0`, `+1`, Photoshop convention) for blocks** — stacked multi-layer cells, pass-through foreground/background blocks (leaves `+1`, trunks `-1`), cascading top-block-first destruction (`+1 → 0 → -1`), per-material Z-axis friction, tree-trunk wall-slide / cling / wall-jump / jump-climb movement states, and partially transparent foreground textures.
2. **Proper swimming movement state** — neutral-buoyancy hover, forward-leaning subtle swim animations, underwater floor push-off without underwater walking, sluggish high-drag / modest-thrust movement (`Up`/`Down`/`Left`/`Right`), air-like `Space` jump triggers, Shift-dash with moderate water cooldown, and an always-available weak water double jump with a moderate move-specific cooldown.

---

## 0. Current Codebase Baseline (What Already Exists)

Before making changes, here is what is already live on `checkpoint-2026-12-16`:

- **Forest tiles & worldgen:** `TileType` (`World/Tile.cs`) already has `Wood` (`7`), `Leaves` (`8`), `Planks` (`9`), etc. (`TileTypes.Count = 17`), with painted textures packed in `BiomeSkin` (`Drawing/TerrainBiome.cs`). `World/WorldGenerator.Forest.cs` already generates oaks, giants, pines, saplings, shrubs, decks, and bridges—**all stamped onto the single solid `z = 0` grid** (`chunk.Tiles[lx, ly]`), so tree trunks currently block the player and `StampTrunk` overwrites canopy leaves and surface dirt.
- **Texture alpha trap in `BiomeSkin`:** `Drawing/TerrainBiome.cs:285` (`WriteSlot`) currently hardcodes alpha `255` (`new Color(c.R, c.G, c.B, (byte)255)`), and `scripts/gen-tile-textures.py:605-630` generates `Assets/Tiles/leaves.png` as an opaque RGB PNG. Every other PNG loader in MTile (`SpriteSkin.cs`, `GrassTuftSheet.cs`, `ThornArt.cs`, `SpriteSheet.cs`, `Elements.cs`) premultiplies straight-alpha PNGs with `Color.FromNonPremultiplied`, so preserving alpha in `BiomeSkin.WriteSlot` cleanly enables partially transparent foreground textures on both DesktopGL and KNI/WebGL.
- **Minecraft-style water & initial swimming:** `World/Fluids.cs` (15 Hz active-set stepper on `Tile.Fluid`), `Physics/FluidForces.cs`, `Drawing/ChunkRenderer.cs` (`DrawFluids`), `Drawing/CosmeticUpdateSystem.cs` (`WaterSplash`/`SwimBubble` particles), `Levels/forest_lake.json`, and `Character/Movement/SwimmingState.cs` already exist. Gaps vs. TODO D:
  - `WaterBuoyancy = 0.82f` causes steady **sinking** to the lakebed (not neutral hover).
  - `SwimmingState.Suppresses` **blocks** `DoubleJumpingState` completely and blocks `JumpingState` while `HeadSubmerged` (preventing underwater floor push-off).
  - `SwimmingState.Update` binds `Space || Up` to continuous upward swimming instead of `Up` for swim-up and `Space` for jump/push-off.
  - `WaterSwimAccel = 520` / `WaterMaxSwimUpSpeed = 85` feel snappy rather than sluggish.
  - `PlayerCharacter.cs:1016` resets `HasDashed = false` every frame in `SwimmingState` (zero-cooldown dash spam in water), while `DashState.cs:81` prematurely cancels dashes near a lakebed.
  - `SkeletonStates/{biped,biped_rabbit}/swim_tread.json` is almost upright (`chest ≈ -1.39 rad`, ~10° lean) while `swim_stroke.json` is a wide horizontal windmill crawl (`chest ≈ -0.70 rad`).
- **Fable coordination note:** Fable is actively touching `Game1.cs`, `Stage.cs`, `World/WorldGenerator.cs`, `World/WorldGenerator.Forest.cs`, `scripts/test-group.py`, and `Stages/MenuStage.cs`. Re-read shared files right before editing and stage only our own files/hunks.

---

## 1. Locked Design Decisions

| # | Topic | Finalized Decision |
|---|---|---|
| **D1** | **Z-layer convention (Photoshop)** | **`+1` = Foreground** (on top; player walks **behind** `+1`; **tree leaves = `+1`**; top of destruction stack). **`0` = Mid** (collision plane; ONLY layer that blocks the player). **`-1` = Background** (behind player, in front of cave back wall; player walks **in front** of `-1`; **tree trunks = `-1`**; bottom of stack). Destruction order: **`+1 → 0 → -1`**. |
| **D2** | **Top-block-first & no leaf armor** | `DamageCellStack` (attacks and blasts) peels layers top-down (`+1 → 0 → -1`) and **cascades remaining damage** down the stack when a top block breaks (`remaining -= hpNeeded`). Weak hits only damage/break the topmost block first, while strong hits and explosions spend remaining damage on the layer beneath so **leaves never armor dirt** against attacks or blasts. |
| **D3** | **Placement & stacking** | **Auto-place by material default, no gameplay layer-override key.** `Leaves → +1`, `Wood → -1`, all other materials `→ 0`. Stacking happens naturally when placing `0` blocks over `-1` trunks or behind `+1` leaves (and `-1` blocks act as back-wall build support for `0` blocks at the same cell). `CreativeMode` also auto-places by material default (`7 = Wood (-1)`, `8 = Leaves (+1)`, others `= 0`), and erasing peels top-first (`+1 → 0 → -1`). |
| **D4** | **Visibility behind `+1` leaves** | Rely on **partially transparent textures** (no proximity fade hacks): preserve RGBA alpha (premultiplied) in `BiomeSkin.WriteSlot`, weight `BiomeSkin.Average` by alpha, update `scripts/gen-tile-textures.py` (`leaves()`) so `Assets/Tiles/leaves.png` has organic airy canopy gaps + semi-translucent watercolor foliage clusters, and soften foreground interior seams in `ChunkRenderer.Ink.cs` so the player reads cleanly behind canopies. |
| **D5** | **Trunk climbing** | **Pure slide/cling + jump-climb/wall-jump — no continuous `Up` climb.** `ZTrunkSlideState` handles clinging (hold `Up` = halt/cling), controlled sliding (neutral / toward trunk), and fast sliding (`Down`); `ZTrunkJumpState` handles lateral wall-jumps (`Space + Left/Right`) and vertical jump-climb hops (`Space + Up` or neutral `Space` from slide). |
| **D6** | **Weapon bounce on non-zero Z** | **Keep weapon bounce (`HitResolver.TileRecoil`) on non-zero Z blocks.** Recoil evaluates naturally off whichever layer survives/stops the hit (`Wood` `-1` trunks bounce like wood; `+1` `Leaves` break immediately under heavy hits and have `Restitution = 0.10`, so they won't awkwardly bounce heavies). |
| **D7** | **Swimming controls & dash cooldown** | **`Up` (`W`)** = swim up, **`Down` (`S`)** = dive down, **`Left`/`Right`** = swim horizontally. **`Space` (press/hold)** strictly triggers jump like in air (floor push-off when near underwater floor, shoreline bank hop at surface, or weak water double jump with brief variable-hold duration when off its move-specific cooldown — never continuous upward swim). **Shift-dash (`DashState`)** gets a **moderate water cooldown** (`~0.85s`). |
| **D8** | **Clods pull trunks and leaves** | Block peeling works on all three layers. The cursor takes the **topmost** grabbable block in a cell, matching D2's order, so leaves come off before what is behind them. Wood clods can be pulled and thrown, but place no blocks when they land (§2.5). |
| **D9** | **Built wood is a separate block** | `TileType.Wood` means natural trunk wood and only ever lives on `-1`. Wood that players build with will be its **own `TileType` on `z = 0`**. **Not part of this work:** players have no wood slot. Until it exists, `TileTypes.IsPlaceable(Wood)` returns `false`, so nothing (e.g. `StartingBlockType`) can select it. |

---

## 2. Part 1 — Z-Layer for Blocks (`-1`, `0`, `+1`, Photoshop Convention)

### 2.1 Layer Semantics & Core Enum

Add to `World/Tile.cs`:

```csharp
// Photoshop layer convention: higher Z is visually closer to the viewer (on top)
// and destroyed first when multiple layers occupy the same (gtx, gty) cell.
public enum TileZLayer : sbyte
{
    Background = -1,   // behind player, in front of cave BackWall; player walks IN FRONT (Wood trunks)
    Mid        =  0,   // collision & gameplay plane; ONLY layer that blocks movement (Stone, Dirt, Planks, ...)
    Foreground =  1,   // closest to camera; player walks BEHIND; top of destruction stack (Leaves)
}

// Compact 2-byte cell for non-zero Z layers (-1 and +1).
// No Fluid, Team (spikes), or TileSproutNode reference — keeps non-zero chunk layers
// pure value arrays (512 bytes/chunk, zero GC ref scanning).
public struct ZTile
{
    public TileState State;   // Empty, Sprouting, or Solid (never Spike)
    public TileType  Type;
    public bool IsSolid => State == TileState.Solid;
}
```

And on `TileTypes` (`World/Tile.cs`):
```csharp
public static TileZLayer DefaultZLayer(TileType t) => t switch
{
    TileType.Wood   => TileZLayer.Background, // -1 (player walks in front)
    TileType.Leaves => TileZLayer.Foreground, // +1 (player walks behind)
    _               => TileZLayer.Mid,        //  0 (blocks player)
};
```

### 2.2 Dense Per-Chunk Storage (All Three Layers), Sparse Side-Tables & Rollback

#### Why `Chunk.Tiles` (`z = 0`) + Always-Allocated `BackTiles` (`-1`) & `FrontTiles` (`+1`)?
Chunks still load lazily; every loaded chunk owns all three dense arrays.
- **Call-site census:** `chunk.Tiles[tx, ty]` appears 146 times across 44 files, and `GetCellState` / `IsSolidCell` / `TileQuery.SolidTiles` / `IsSolidAt` appear ~800+ times across physics, sensing, corrector, fluids, grass, bots, enemies, and 27 test files—nearly all strictly meaning **blocking `z = 0` terrain**.
- **Rollback memory & GC:** A full `Tile` is 16 bytes (including an 8-byte managed `TileSproutNode` ref). Storing `-1`/`+1` in a value-snapshotted `Dictionary` on `ChunkMap` would copy thousands of forest entries at 60 Hz into `SnapshotRing`.

On `World/Chunk.cs`:
```csharp
public readonly Tile[,] Tiles = new Tile[Size, Size];  // z =  0 (unchanged; 100% back-compat)
public readonly ZTile[,] BackTiles  = new ZTile[Size, Size];  // z = -1 (512 B)
public readonly ZTile[,] FrontTiles = new ZTile[Size, Size];  // z = +1 (512 B)
```
- **Why not lazy (`null` until first write):** it would save only ~1 KB per loaded chunk (next to ~4 KB for `Tiles`), and it adds null checks everywhere plus a rollback trap: rewinding the first write leaves an allocated-but-empty array where there was `null`, which a hash or capture could mistake for a difference.
- **Accepted cost:** whole-chunk passes (drawing, `ChunkHash`) also scan 512 mostly empty cells. If the draw scan ever shows up in a profile, add a render-side "layer is empty" cache; do NOT keep a per-layer tile count in the sim (it would have to survive rollback and worldgen's direct writes).
- **Zero churn** on physics (`PhysicsWorld`, `TileQuery`, `WorldQuery`, `CObstacle`, `CorridorProbe`, `GroundChecker`, `WallChecker`, `Fluids`, `GrassField`, `BlobShadowRenderer`, `VoidGuard`, `BotView`): they continue reading `z = 0` untouched.

#### Rollback, Journal, Checksum & Recorder
1. **`World/TerrainJournal.cs`**:
   - Add `public TileZLayer Layer;` to `Entry` (fits inside existing struct alignment padding).
   - `RecordTileWrite(..., TileZLayer layer = TileZLayer.Mid)` journals writes on any layer.
   - `RewindTo` passes `layer` to `RevertTile`; reverting a `-1`/`+1` cell writes back into `BackTiles`/`FrontTiles`.
2. **`World/ChunkMap.cs` (`TerrainHash` & `ChunkHash`)**:
   - Fold `(byte)((sbyte)layer + 1)` into `CellHash(...)` salt.
   - `WriteZTile(Chunk, int tx, int ty, TileZLayer z, TileState state, TileType type)` mirrors `WriteTile` (journals previous state/type + XOR-updates `TerrainHash`; does NOT evict `z = 0` crystals, spikes, or fluids).
   - `ChunkHash(Chunk)` and `RecomputeTerrainHash()` fold `Tiles` (`0`), plus `BackTiles` (`-1`) and `FrontTiles` (`+1`), with empty cells contributing nothing, so streamed chunk `EnsureChunk` / `DropChunk` rollback stays bit-exact.
3. **`World/DenseTerrainCapture.cs`** & `CaptureDense`/`RestoreDense`:
   - Add nullable `TileState[] BackState`, `TileType[] BackType`, `TileState[] FrontState`, `TileType[] FrontType` to `ChunkCells` (left `null` at capture time when the layer is empty, as `Fluid` already does, so recordings stay small; restoring `null` must CLEAR the live layer).
4. **Sparse per-cell side-tables** (all captured/restored in `TerrainSnapshot` and folded into `ChunkMap.ChecksumTerrain`):
   - **Upgrade key to `(int gtx, int gty, TileZLayer z)`:**
     - `World/TileDamage.cs` — independent HP per stacked block; keep `(gtx, gty)` convenience overloads defaulting to `TileZLayer.Mid`.
     - `World/TileSproutGraph.cs` & `World/TileSproutNode.cs` (`SproutNodeData`) — add `TileZLayer Layer` to `TileSproutNode` & key `_nodes` by `(gtx, gty, z)` so sprouts can grow on `-1`, `0`, or `+1` without colliding. **CRITICAL:** `ChunkMap.FillSolidShapesInRect`, `ChunkMap.IsSolidAt`, `GroundChecker`, and `TerrainSurfaces` MUST skip `Graph.Growing` nodes where `s.Layer != TileZLayer.Mid` so growing non-zero sprouts never collide with or crush the player!
     - `World/BlockOwnership.cs` — track who placed a block on any layer (defaulting legacy callers to `Mid`).
     - `World/FoamDecay.cs` — store `(gtx, gty, z)` so expiring Foam breaks the exact layer it lives on.
   - **Stay `(int gtx, int gty)` (`z = 0` only):** `Fluids`, `TileCharge`, `TileSpikeSeeds`, `TileSpikeWear`, `ThornPatches`, `ThornRot`, `BlockEaterInfection`, `RootBlight`, `CrystalWaveField`, `AvalancheWaves`.

### 2.3 Configurable Per-Block Properties (`MaterialStrengths`)

Extend `MaterialStrength` and `MaterialPatch` in `World/MaterialStrengths.cs` + `configs/material_strengths.json`:

| Field | Type | Purpose |
|---|---|---|
| `ZFriction` | `float` (`1/s`) | Linear viscous damping applied when a body overlaps this material on a non-zero Z-layer (`-1` or `+1`). `0` = frictionless pass-through. |
| `ZClimbable` | `bool` | Whether this material on `z = -1` (background) acts as a climbable/slideable/wall-jumpable surface (tree trunks, masonry, planks = `true`; leaves, foam, sand = `false`). |

Proposed starting defaults (synced in `MaterialStrengths.Defaults()` and `configs/material_strengths.json`):

| `TileType` | Default `Z` | `ZFriction` (`1/s`) | `ZClimbable` | Notes |
|---|---|---|---|---|
| `Wood` | `-1` (BG) | `0.35` | `true` | Light brush when running past; sturdy grip when actively sliding/jumping off trunk |
| `Leaves` | `+1` (FG) | `3.20` | `false` | Modest, palpable brush/foliage resistance when moving through canopies & shrubs |
| `Planks` | `0` (Mid) | `0.40` | `true` | Walkable decks/bridges at `0`; climbable if placed on `-1` |
| `Stone`, `Cobblestone`, `Brick`, `Ore`, `Hardened`, `Root`, `Obsidian`, `Magma` | `0` (Mid) | `0.50` | `true` | Climbable if placed on `-1` |
| `Dirt`, `Mud` | `0` (Mid) | `1.40` | `false` | Soft earth if placed on non-zero Z |
| `Sand`, `Gravel` | `0` (Mid) | `1.10` | `false` | Loose granular drag if placed on non-zero Z |
| `Foam` | `0` (Mid) | `1.80` | `false` | Spongy drag if placed on non-zero Z |

### 2.4 Stacked Placement, Support Rules & Level Persistence

#### ChunkMap Layer API
Add clean layer-aware helpers alongside existing `z = 0` methods:
- `GetCellState(int gtx, int gty, TileZLayer z)` / `GetCellType(int gtx, int gty, TileZLayer z)` / `IsSolidCell(int gtx, int gty, TileZLayer z)`
- `HasAnySolid(int gtx, int gty)` — fast check across `+1`, `0`, `-1`.
- `TryGetTopSolid(int gtx, int gty, out TileZLayer layer, out TileType type)` — checks **top-to-bottom**: `Foreground (+1)` → `Mid (0)` → `Background (-1)`.
- `TryRequestTile(int gtx, int gty, TileType type = Stone, ..., TileZLayer? layer = null)`:
  - Resolves `z = layer ?? TileTypes.DefaultZLayer(type)` (always auto-by-material in gameplay and CreativeMode; optional `layer` override retained only for programmatic tests/stages).
  - Rejects if `(gtx, gty, z)` is not open (`State != Empty` for `z != 0`, or `!State.IsOpen()` for `z == 0`) or `Graph.TryGet(gtx, gty, z, out _)` already exists.
  - **Support rule for layer `z`:**
    - Any 4-neighbour `(gtx ± 1, gty)` / `(gtx, gty ± 1)` on the **same layer `z`** is Solid, **OR**
    - **Cross-layer anchor (Terraria stacking):** another layer at the **same cell `(gtx, gty)`** is Solid (e.g., placing a `z = 0` Dirt/Stone block onto a `-1` Wood tree trunk, or placing `+1` Leaves onto a `-1` bough or `0` wall).
      - **Record the anchor explicitly:** add `TileZLayer? AnchorLayer` to `TileSproutNode`/`SproutNodeData`. `SolidFaces` is a 4-neighbour mask and cannot express same-cell support, so: `DropSupportFor(gtx, gty, z)` must also visit same-cell sprouts on the other layers, clear a matching anchor, and cancel a sprout left with neither a supported face nor an anchor; `PruneOrphanedGhosts`/`TouchesSupport` must count a solid same-cell anchor as support. An anchored sprout's visual `Faces` must not count as support.
      - When anchored solely by a same-cell other layer, the sprout grows outward from center (`Faces = Below|Left|Right|Above`, non-blocking if `z != 0`).
- `EditorSetCell(int gtx, int gty, TileState state, TileType type, TileZLayer? layer = null)` — instant edit on `layer ?? TileTypes.DefaultZLayer(type)`; `EditorEraseTop(int gtx, int gty)` erases the topmost occupied layer (`+1 → 0 → -1`).

#### Player Building & CreativeMode (per D3)
- **`BuildActions.cs` (`BlockPaintAction`, `BlockPlaceAction`, `BlockEruptionHelpers`)**:
  - No gameplay layer-override key; every material places at `TileTypes.DefaultZLayer(ctx.ActiveBlockType)`.
  - `IsCursorInSolid`: checks occupancy on `TileTypes.DefaultZLayer(ctx.ActiveBlockType)`, so plain RMB over a `-1` trunk or `+1` leaf while holding `Dirt`/`Stone` (`0`) paints cleanly onto `z = 0` (stacking over the trunk and behind the leaves!) instead of falsely triggering eruption charge.
  - `TileMassField.Deposit`: forwards target layer `TileTypes.DefaultZLayer(type)` into `TryRequestTile`.
- **`CreativeMode.cs`**:
  - Auto-places by material default: `7` (`Wood`) stamps `-1` (background), `8` (`Leaves`) stamps `+1` (foreground), all others stamp `0` (mid).
  - RMB erase calls `EditorEraseTop(x, y)` (peels `+1 → 0 → -1`, then fluid) so erasing stacked cells works identically to combat destruction; undo `Edit` records store `TileZLayer`!

#### Level Serialization (`TerrainLoader`, `StageSaver`, `LevelWriter`, `AsciiTerrain`)
- **100% backward compatible with all existing 16-line `.txt` chunk files:**
  - Lines `0..15` load as before, with `W`/`w` (`Wood`) routing to `BackTiles` (`-1`) and `L`/`l` (`Leaves`) routing to `FrontTiles` (`+1`) via `TileTypes.DefaultZLayer` (no existing `.txt` under `Levels/` currently contains `W` or `L`).
  - **Optional multi-layer extension:** if a chunk contains stacked cells (more than one layer occupied at any `(tx, ty)`) or non-default Z placement, `StageSaver.WriteChunk` appends `#BG` (`-1`) and/or `#FG` (`+1`) 16×16 blocks after the primary 16-line `z = 0` grid. `TerrainLoader.LoadChunkFromFile` parses `#BG` / `#FG` sections when present.
  - **`Wood`/`Leaves` never sit on `z = 0`** (D9), so `W`/`L` in the primary grid are unambiguous. `EditorSetCell` and `TryRequestTile` reject those two types on `Mid`.
  - Update `StageSaver.AnyContent`, `LevelWriter.AnyContent`, and `LevelWriter.SameContent` to inspect `Tiles`, `BackTiles`, and `FrontTiles`.

### 2.5 Combat, Cascading Top-Block-First Destruction & Internal Layer Isolation

#### Top-Down Cascading Damage vs. Layer-Specific Damage APIs (per D2 & D6)
To guarantee BOTH **"top block destroyed first, leaves never armor dirt"** AND **"internal `z = 0` systems are never intercepted by `+1` leaves"**, split `ChunkMap` mutation cleanly. **The existing `DamageCell` / `BreakCell` / `HarvestCell` keep their signatures and stay `z = 0`-only**, like every other legacy call; cascading is a new, opt-in method:

1. **`DamageCellStack(int gtx, int gty, float amount, ...)` *(new)* — Cascading Top-Block-First (`+1 → 0 → -1`)**:
   - Used by **player/enemy attacks (`CombatSystem`)**, **`TileReach.DamageDisc`**, **`TntExplosive`**, and **`ChargedBlast`**.
   - Walks layers in order **`Foreground (+1)` → `Mid (0)` → `Background (-1)`** with `float remaining = amount`:
     - For each occupied Solid layer `z`:
       - Compute `effectiveScale` (`ThornPatches.ReinforceDamageScale` when `z == Mid && Thorns.Reinforces(gtx, gty)`, else `1f`) and `maxHp = MaxHPFor(gtx, gty, type, z)` (applying `Rot.Has` only when `z == Mid`).
       - Compute `curDmg = Damage.Get(gtx, gty, z)` and raw damage needed to break this layer: `rawToBreak = (maxHp - curDmg) / effectiveScale`.
       - If `remaining < rawToBreak`: apply `remaining * effectiveScale` to `Damage(gtx, gty, z)` and **stop** — the topmost block absorbs the hit without breaking, so layers underneath stay untouched!
       - If `remaining >= rawToBreak`: **break layer `z` FIRST** (`BreakCellAtLayer(gtx, gty, z, impactDir, impactIntensity)`), deduct `remaining -= rawToBreak`, and **continue the loop** to the next occupied layer down with the leftover damage!
     - If no solid block exists on any layer, check `z = 0` `TileState.Spike` (knocks off spike as today).
   - **Why this nails D2:**
     - A light hit (`0.5` dmg) on `+1` Leaves (`1.2` HP) over `0` Dirt (`6.0` HP) chips only the leaves; Dirt takes `0`.
     - A strong hit (`4.0` dmg) or TNT blast (`32` dmg) breaks `+1` Leaves FIRST (`1.2` spent) and immediately delivers the remaining `2.8` / `30.8` damage into `0` Dirt — **leaves never act as armor for dirt**!
     - Furthermore, an optional `out TileDamageHitSummary` overload reports which layer(s) broke and which layer survived (its `typeBefore` & `maxHpBefore`), giving `CombatSystem` exact data for weapon bounce!

   - Any material HP cap (`Hitbox.TileMaxMaterialHP`) is passed in and checked per layer, so a capped hit that clears a leaf still stops at the stone beneath.

2. **`DamageCellAtLayer(gtx, gty, TileZLayer z, ...)` / `BreakCellAtLayer(gtx, gty, TileZLayer z, ...)` / `HarvestCellAtLayer(gtx, gty, TileZLayer z, ...)`**:
   - `DamageCell` / `BreakCell` / `HarvestCell` are the `Mid` forms of these, so unlisted callers (`FrogEnemy`, `RootBlight`, `DepthsStage`, tests) keep today's behaviour with no edit.
   - Breaking a `-1`/`+1` cell clears only that layer's damage, ownership, foam and sprout entries. It must NOT touch the `z = 0` tables (`Charge`, `Waves`, `BlockEater`, `Blight`, `Rot`, orphaned spikes).
   - Explicitly used by **`z = 0`-only simulation systems** so `+1` leaves never intercept internal mechanics:
     - `Physics/ImpactSpringField.cs` (high-speed body crash cratering into `z = 0`)
     - `Physics/PhysicsWorld.cs` (`CrushOverlappingSprouts` on `z = 0`)
     - `World/ThornRot.cs` (rot eating `z = 0` blocks)
     - `World/BlockEaterInfection.cs` (block-eater chewing `z = 0` blocks)
     - `Entities/Plants/SiegeBlast.cs` (lance penetrates `z = 0` via `DamageCellAtLayer(..., Mid)` and quietly shreds overlapping `+1` leaves without spending stone-penetration budget; blast disc uses `TileReach.DamageDisc` which cascades `+1 → 0 → -1`)
     - `World/FoamDecay.cs` (passes the expiring foam entry's exact `(gtx, gty, z)`).

#### Clod Peeling on All Layers (per D8)
- **`PeelMember`** gains `TileZLayer Layer`; `FindMember`, the "member was broken" check, `BaseGlue`, `OwnedResistance` and `HarvestCellAtLayer` all use it. One member per cell: the topmost grabbable layer at admission. (`PeelGroupComp` is snapshotted by value, so the field rolls back for free.)
- **`ChunkMap.TryGetTopGrabbable(gtx, gty, out layer, out type)`** *(new)*: first solid layer from the top; returns false if that block isn't grabbable. Used by `PaintTether`, the legacy `RipBlocks`, and the press test `BlockGrabAction.PressIsBlockGrab`, which must accept a cursor over a trunk or leaf.
- **Glue** counts same-layer neighbours only: leaves hold to leaves, trunk to trunk, and neither anchors the dirt behind or in front of it.
- **Slack rule** (no pull while the cursor is still inside the material): test the layers the group has members on. A dirt pull can be dragged up through a canopy; a leaf pull must leave the canopy.
- **Push resistance** counts solid `z = 0` cells plus same-layer neighbours ahead.
- **Spawn point:** leaves can hang in front of solid ground, so the group's centre may be inside `z = 0` terrain, where a new clod would land at once. Spawn it at the nearest open point along the pull direction instead.
- **Landing:** an uncharged clod normally deposits its material where it bursts (`LobbedAreaProjectile.Detonate` → `TileMassField.Deposit`). **Wood clods skip the deposit**: they hit and burst as usual but place nothing. The clod's type is its dominant material, so a mixed clod that is mostly wood also places nothing. Leaf clods still deposit, on `+1`. `TileMassField.DepositAt`'s "is this cell free" test must use the target layer, not `z = 0`.

#### `CombatSystem` & `TileReach` Updates (per D6)
- **`World/CombatSystem.cs` (`L173-245`)**:
  - Gather loop tests `chunks.HasAnySolid(gtx, gty)` instead of `GetCellState == Solid`, and checks `TileMaxMaterialHP` against the topmost solid layer's `MaxHPFor`.
  - **Weapon bounce kept on all layers (per D6):** evaluate `RecoilBreakProtected` & `RecoilMinMaterialHP` against the deepest layer actually struck in the cell (the surviving layer if one stopped the hit, or the broken layer if the whole cell cleared):
    - Hitting a `-1` `Wood` trunk (`MaxHP = 9.0`, `Restitution = 0.55`): bounces/pogos just like solid wood!
    - Hitting `+1` `Leaves` over `0` `Stone`: leaves break immediately (`1.2` HP) and leftover damage contacts `Stone` (`MaxHP = 12.0`), triggering crisp stone bounce!
    - Hitting `+1` `Leaves` alone: leaves break (`BreakProtected` skips bounce on break; light pokes have low `Restitution = 0.10`).
  - Keep `CombatSystem.Sense` (projectile/clod terrain sensors) and `ResolveClanks` **strictly `z = 0`** so thrown clods & projectiles fly through leaves/trunks cleanly.
- **`World/TileReach.cs`**:
  - `SegmentClear` remains **strictly `z = 0`**: `+1` leaves and `-1` trunks NEVER occlude attacks against enemies or `z = 0` walls behind them.
  - `IsCellReachable(chunks, origin, gtx, gty)`:
    - Cell is reachable if EITHER test passes: the existing 4-neighbour exposed-face check (when `z = 0` is solid), OR, when a `+1`/`-1` layer is present, `IsPointReachable` to the cell's nearest point or centre against `z = 0` occluders.
    - Using both matters: with a centre test alone, a leaf on partly covered dirt would make that dirt unhittable (leaf armor again).
    - The stack passes damage on to `z = 0` only if the exposed-face check passes for that cell, so leaves don't open a path into buried blocks.
  - `CollectDisc`: gather cells where `chunks.HasAnySolid(gtx, gty)`.

### 2.6 Z-Axis Friction & Tree-Trunk Climbing Movement States

#### A. Sensing & Passive Z-Friction (`Physics/ZLayerForces.cs`, `EnvironmentContext.ZOverlap`)
Mirror the exact architecture of `Physics/FluidForces.cs` + `EnvironmentContext.Fluid`:

1. **`ZOverlapSample`** (pure value struct computed by `ZLayerForces.Sample(PhysicsBody, ChunkMap)` and cached per `Body.Position` on `EnvironmentContext.ZOverlap`):
   - Iterates cells overlapped by `body.Bounds` (plus a small `ClimbEdgeSlack = 3f` px horizontal margin for `-1` trunk catching so hugging the bark edge feels generous).
   - For each overlapped `+1` (`FrontTiles`) and `-1` (`BackTiles`) solid cell:
     - Computes exact AABB overlap fraction `area / bodyArea`.
     - Accumulates `FrictionDrag += MaterialStrengths.ZFrictionFor(type) * frac` (clamped to `MaxZFrictionDrag = 8.0f`).
     - Tracks `LeafOverlap` (for rustle VFX).
     - For `-1` (`Background`) cells where `MaterialStrengths.IsZClimbable(type)` is true: accumulates `ClimbOverlap`, area-weighted `ClimbCenter`, `ClimbMinX`/`ClimbMaxX`, and `ClimbableAbove`.
   - `HasClimbSurface => ClimbOverlap >= 0.14f`.

2. **`ZLayerForces.Apply(List<PhysicsBody>, ChunkMap, float dt)`**:
   - Called right beside `FluidForces.Apply` in **`Simulation.cs:754`** and **`MTile.Tests/Sim/SimRunner.cs:135, 272`**, just before `LaunchSystem.StepSwept`.
   - Applies direction-exact semi-implicit drag to overlapping bodies (`FluidResponse.Character` & `Standard`, `0.35×` for `Projectile`, skipped for `Frozen` / `IgnoreTiles`):
     ```csharp
     if (s.FrictionDrag > 0f) body.Velocity /= (1f + s.FrictionDrag * dt);
     ```
   - Result: moving through `+1` `Leaves` (`ZFriction = 3.2`) feels modestly brushed/slowed; running past `-1` `Wood` (`ZFriction = 0.35`) is smooth unless actively clinging/sliding!

#### B. New Movement States (`Character/Movement/ZClimbStates.cs`, per D5)

Register two new states in `PlayerCharacter` constructor (`Character/PlayerCharacter.cs:715-755`) and `MovementPriorities.cs`:

| New State | Active / Passive | `RequiredCapabilities` | `AnimTag` | Role |
|---|---|---|---|---|
| **`ZTrunkSlideState`** | **20 / 20** (registered *after* `WallSlidingState` so real `z = 0` walls win ties) | `MovementCapability.WallCling` | `AnimTag.ZTrunkSlide` (mapped to `AnimClip.WallSlide`) | Cling & slide down `-1` climbable trunks (no continuous upward climb) without blocking X or snagging passers-by. |
| **`ZTrunkJumpState`** | **50 / 44** (above `DoubleJumpingState` `40`, below `WallJumpingState` `45`, below `DashState` `56`) | `MovementCapability.Jump` | `AnimTag.WallJump` (lateral) / `AnimTag.WallJumpInward` (vertical jump-climb) | Kick laterally off a trunk (wall-jump) OR hop vertically up a trunk (jump-climb). |

##### `ZTrunkSlideState` Behavior (Slide / Cling Only — No Continuous Climb)
- **Entry (`CheckPreConditions`):**
  - `!IsActuallyGrounded(ctx)` (tight `ground.Position.Y - body.Position.Y <= 2*Radius + 2` test matching `WallSlidingState`) and `!ctx.TryGetCeiling(out _)`.
  - `ctx.ZOverlap.HasClimbSurface`.
  - `ctx.Fluid.Submersion < SwimmingState.EntrySubmersion && !ctx.Fluid.HeadSubmerged`, in `CheckConditions` too: `SwimmingState` (18) cannot preempt this state (20), so it must let go itself.
  - **Intentional engagement** (casual jumps past a tree never glue you to it):
    - Holding `Up` while `ctx.Body.Velocity.Y >= 0f` (explicit cling/grip). **The velocity gate is required:** the vertical jump-climb is done with `Up` held, so without it the cling grabs the player the frame `ZTrunkJumpState` ends and kills the rise (estimated ~21 px instead of ~47 for a full hold, ~2 px instead of ~19 for a tap), OR
    - Falling (`ctx.Body.Velocity.Y >= 0f`) while holding toward the trunk center (`dir * (ClimbCenter.X - pos.X) > -2f` with `dir != 0`, or centered within `±4px` with `Down` held for fast-slide).
- **Continuation (`CheckConditions`):**
  - `ctx.ZOverlap.HasClimbSurface` && `!IsActuallyGrounded(ctx)` && `!ctx.TryGetCeiling(out _)`.
  - Active while holding `Up`, holding `Down`, or holding toward `ClimbCenter.X`. Holding strictly **away** from `ClimbCenter.X` (without `Up`) releases cleanly into `FallingState`.
- **Physics (`Update`):**
  - **No blocking `FloatingSurfaceDistance` wall contact** — smooth force-based control!
  - **Vertical control (per D5 — slide/cling only, NO continuous climb):**
    - Holding `Up` (cling): cancels gravity and applies strong vertical cling brake (`ZTrunkClingDrag`) toward `vy = 0` (holds position calmly on the bark without moving upward).
    - Neutral / toward trunk (slide): applies `SlideDrag` against downward motion toward `cfg.ZTrunkSlideTerminalSpeed` (`32 px/s`, matching `WallSlidingState`).
    - Holding `Down` (fast slide): slides toward `cfg.FastSlideTerminalSpeed` (`160 px/s`).
  - **Horizontal grip:** damps `vx` via `cfg.ZTrunkHorizontalDrag` (plus subtle centering toward `ClimbCenter.X` when `Up` is held) so momentum doesn't carry you straight off a narrow 1–2 tile trunk.
  - **Resources:** Resets `abilities.HasDoubleJumped = false` in `Update`; add `ZTrunkSlideState` to `PlayerCharacter.cs:1016` (`HasDashed = false`) and `PlayerCharacter.SurfaceAttached` (`:1300`, bypasses `FallGravityScale`).
  - Ends with `ApplyAmbient(ctx, ref vars, FoldProfile.None)`.

##### `ZTrunkJumpState` Behavior (Lateral Wall-Jump & Vertical Jump-Climb)
- **Entry (`CheckPreConditions`):**
  - `!ctx.Input.Shift` (leaves `Shift+Space` for `DashState`).
  - Buffered `IntentType.Jump`.
  - `!JumpingState.HasGroundSource(ctx)` (standing on ground still fires normal ground jump).
  - `ctx.ZOverlap.HasClimbSurface`.
  - Not submerged (same fluid test as `ZTrunkSlideState`): its passive 44 would otherwise beat `WaterJumpState` (41).
  - `ctx.CurrentFrame >= abilities.ZTrunkJumpReadyFrame` (brief `~0.10s` anti-double-trigger guard, rollback-safe on `PlayerAbilityState`).
- **Two Launch Modes on `Enter`:**
  1. **Lateral Trunk Wall-Jump** (holding `Left` or `Right` without `Up`):
     - Launches upward & horizontally in the held direction (`vx = dir * cfg.ZTrunkWallJumpVelX` ≈ `145`, `vy = cfg.ZTrunkWallJumpVelY` ≈ `-132`), setting `abilities.Facing = dir` (`AnimTag.WallJump`).
  2. **Vertical Trunk Jump-Climb** (holding `Up`, OR pressing `Space` with no horizontal input from `ZTrunkSlideState`):
     - Launches vertically up the trunk (`vy = cfg.ZTrunkClimbJumpVelY` ≈ `-138`, gentle horizontal pull toward `ClimbCenter.X` so you follow leaning trunks), keeping current facing (`AnimTag.WallJumpInward`).
- **Continuation & `Update`:**
  - Hold-variable jump arc identical to `WallJumpingState`: continues while `!vars.JumpReleased && vars.TimeInState < cfg.WallJumpMaxHoldTime`, applying `cfg.WallJumpHoldForce` + `AirControl.Apply` + `ApplyAmbient(FoldProfile.Jump)`.
  - Stores `ZTrunkJumpVertical` in `MovementVars` (rollback-safe).

#### C. Animation, VFX & Audio Integration for Z-Climbing
- **`Animation/CharacterAnimSample.cs`**: Add `AnimTag.ZTrunkSlide`. Keep the synthetic wall `SolverSurface` at `CharacterAnimSample.cs:321-330` gated ONLY on `AnimTag.WallSlide` (NOT `ZTrunkSlide`, since there is no solid blocking wall plane).
- **`Animation/MoveDriver.cs`**: Map `AnimTag.ZTrunkSlide` → `AnimClip.WallSlide` via `TagClipDriver` (works immediately on both `biped` and `biped_rabbit`, zero missing-clip risk).
- **`Drawing/MotionFxSystem.cs`**: Bark slide dust during `ZTrunkSlideState` (`vy > 40f`), kick puff on `ZTrunkJumpState`, and subtle green leaf-rustle particles when `ZOverlap.LeafOverlap > 0.1f && speed > 45f` (throttled ~0.12s).
- **`Audio/GameAudio.cs`**: Include `ZTrunkSlideState` in `WallScrape` (slightly warmer/lower bark pitch) and `ZTrunkJumpState` in `WallJump`.

### 2.7 Rendering, Partially Transparent Foreground Textures, Lighting & WorldGen

#### Draw Order in `Game1.Draw` (`Game1.cs:2008-2169`)
1. Backdrop (`TreeParallaxBackground` / `ParallaxBackground`)
2. `_chunkRenderer.Draw(_sim, time)`:
   - `UpdateLightField`
   - `_backWall.Draw` (underground dark cave wall)
   - **NEW: `-1` Background layer (`BackTiles` + `-1` sprouts)** — drawn with recessed depth shading (`BgBrightness = 0.74f`, `BgDesaturate = 0.16f`) so `-1` tree trunks clearly read as behind `z = 0` terrain and behind characters while remaining rich and climbable.
   - **`0` Mid layer (`Tiles` + grass-back + ownership/rot/blight/spikes/thorns/crystals/platforms/forecast + `0` sprouts)** — unchanged.
3. `_blobShadows.Draw(_sim)` (casts onto `z = 0` only)
4. Entities (`_sim.Entities`)
5. Players (`SpriteSkin` + `CharacterElements`)
6. `_chunkRenderer.DrawGrassFront(_sim.Chunks)`
7. **NEW: `_chunkRenderer.DrawForeground(_sim, time)`** — renders **`+1` Foreground layer (`FrontTiles` + `+1` sprouts)** OVER players, relying on partially transparent textures (per **D4**)!
8. `_chunkRenderer.DrawFluids(_sim.Chunks, time)` (translucent water)
9. Particles, Cursor trail, **Telegraphs**, Debug overlays, Glow/VFX, HUD (always drawn on top of `+1` leaves so combat cues and UI stay 100% readable).

#### Partially Transparent Texture Pipeline (per D4)
1. **`Drawing/TerrainBiome.cs`**:
   - **`WriteSlot` (`L285`):** replace hardcoded opaque `new Color(c.R, c.G, c.B, (byte)255)` with `Color.FromNonPremultiplied(c.R, c.G, c.B, c.A)` (exact same premultiplication pattern used by `SpriteSkin`, `GrassTuftSheet`, `ThornArt`, `SpriteSheet`, `Elements` across DesktopGL & KNI). Opaque textures (`c.A == 255`) remain bit-for-bit identical; RGBA textures with alpha `< 255` render with true partial transparency!
   - **`TryLoadSlot` (`L218-220`):** compute `average` weighted by `c.A` (ignoring transparent pixels so `TilePalette.BaseColor(Leaves)` stays rich leaf green).
2. **`scripts/gen-tile-textures.py` (`leaves()` & `save()`)**:
   - Update `save()` to write `"RGBA"` PNGs when an image array has 4 channels (`shape[-1] == 4`).
   - Update `leaves()` to produce a `(512, 512, 4)` RGBA canopy texture:
     - Organic Voronoi foliage clumps at semi-translucent watercolor opacity (`alpha ≈ 0.62–0.78`),
     - Airy sunlit canopy openings between clumps (`alpha ≈ 0.08–0.28`, ~25–30% of area) so the sky, `-1` tree trunks/boughs, and players behind `+1` leaves peek through naturally,
     - Crisp scattered individual ink leaf highlights (`alpha ≈ 0.80–0.88`) so the canopy still reads unmistakably in front of the player!
   - Regenerate `Assets/Tiles/leaves.png`; the user checks the look in their own playtest.
3. **`Drawing/ChunkRenderer.Ink.cs` & `Drawing/ChunkRenderer.cs`**:
   - Per-layer autotiling: `LayerInkFlags(chunks, gtx, gty, layer)` tests same-layer neighbors (`Mid` keeps `_light.IsSolid` so world edges stay seamless; `Background`/`Foreground` check `chunks.IsSolidCell(nx, ny, layer)`).
   - For `+1` foreground tiles (`Leaves`), soften interior seam alpha (`SeamAlpha * 0.35f`) and outer pool alpha (`PoolAlpha * 0.45f`) so dark ink lines don't muddy the airy transparent canopy gaps; in flat-palette fallback mode (`Ink == null` / unpainted skin), tint `Leaves` with `0.62f` alpha so fallback rendering stays readable too.
   - Damage darkening reads `chunks.Damage.Get(gtx, gty, layer) / chunks.MaxHPFor(gtx, gty, type, layer)`.

#### Phase 3b Corrections (checked against the code 2026-12-16; these override the text around them)
- **Light field:** `FoliageDecay = 0.93` and `z = 0`-only `_kind` already exist. What is missing is per-layer attenuation read from `BackTiles`/`FrontTiles`, including in the 48-cell scan above the window. Classify the `-1`/`+1` cells into window arrays in the existing one-lookup-per-chunk pass.
- **Canopies can still go dark enough for back wall:** `0.93^9 ≈ 0.52 < DarkStart 0.55`, so a crown 9+ cells thick could paint cave wall in open air. Floor the layer attenuation above `DarkStart` (or exclude it from the value `BackWallRenderer` reads).
- **Layer shading needs its own function:** `ShadeAt` assumes the cell is solid on `z = 0` and would make layer tiles too bright in open air and too dark over dirt.
- **Ink flags per layer:** count unloaded chunks as solid (`IsSolidCell` returns false there, which would outline the streaming edge). Never apply the charged look from `z = 0` to other layers. Salt the seam hash by layer.
- **Soften contours too:** edge strokes and corner arcs at `InkLineAlpha 0.92` are the heaviest marks and would ring every canopy over the players.
- **Damage before alpha:** `Color.Lerp(color, Color.Black, ...)` raises alpha, so apply damage first and translucency last.
- **Sprouts and ownership marks** need a layer filter; a `+1` sprout must not draw as an opaque block over players.
- **Flat fallback:** skip or fade the opaque underlay for `+1`, otherwise tinting the fill only shows the underlay.
- **Call sites:** `-1` goes after `_backWall.Draw` and before the mid fills, as fills for all chunks then lines for all chunks. `DrawForeground` goes right after `DrawGrassFront`, inside the batch that is re-begun after the skins.
- **Known weak spot:** a dark character in front of a dark trunk and behind leaves reads poorly. Check it when choosing `BgBrightness`.

#### Lighting Decoupling (`Drawing/TerrainLightField.cs`)
- Keep `_kind[i]` representing **`z = 0` only** (`Open`, `Solid`, `Unloaded`, `Foliage` for `z = 0` Planks) so `BackWallRenderer` never falsely draws cave walls in open air under trees or cuts holes in cave walls behind trunks.
- Add canopy sky attenuation (`FoliageDecay = 0.93f` for `+1` Leaves, `0.95f` for `-1` Wood) during the light pass so canopies still cast dappled shade on forest floors without crossing `BackWallRenderer.DarkStart (0.55f)`.

#### WorldGen Fixes (`World/WorldGenerator.Forest.cs` & `WorldGenerator.Lake.cs`)
- **`WorldGenerator.Forest.cs`**:
  - `StampCanopy`, ruin vines, and hillside shrubs stamp `TileType.Leaves` into `chunk.FrontTiles` (`z = +1`).
  - `StampTrunk`, `StampBough`, `SetRootWood`, and deck/bridge wood brackets stamp `TileType.Wood` into `chunk.BackTiles` (`z = -1`).
  - **CRITICAL FIX:** `SetRootWood` writes ONLY to `BackTiles` (`-1`), leaving `chunk.Tiles` (`0` dirt/mud/stone) intact—no more holes punched under trees!
  - Canopy (`+1`) and trunks/boughs (`-1`) now coexist cleanly in the same cells inside crowns; `Planks` decks/bridges stay on `z = 0` (solid walkable surfaces); `GrassField` (`z = 0`) grows naturally across soil beneath trees and shrubs!
- **`WorldGenerator.Lake.cs`**:
  - Where lake/cliff excavation clears `t = default;` (`L62, 74`), also clear `BackTiles[tx, ty]` and `FrontTiles[tx, ty]` so carved lakes never leave orphaned floating trunks/leaves.

---

## 3. Part 2 — Proper Swimming Movement State

### 3.1 Gap Analysis: Current Minecraft-Style Slice vs. TODO D Target

| Aspect | Current Implementation | TODO D Target (Approved) |
|---|---|---|
| **Idle buoyancy** | `WaterBuoyancy = 0.82f` → steadily sinks to lakebed | **Neutral buoyancy hover** (`WaterBuoyancy = 1.0f` at/above `WaterNeutralSubmersion = 0.70f`) — hovers calmly in place |
| **Posture & animation** | `swim_tread` is almost upright (`-1.39 rad`); `swim_stroke` is a wide front-crawl windmill (`-0.70 rad`) | **Visible forward lean** (`~24–34°`) even while hovering, **arms slightly forward**, and **gentle, subtle arm & leg swimming motion** |
| **Underwater floor** | `Standing`/`Crouched` blocked by priority `18`, **AND** `JumpingState` suppressed while `HeadSubmerged` | **Default to swimming** (never walk forward on underwater blocks), **AND push off** underwater floors with `Space` (bounded `WaterJumpState`, never trapped on zero-g `vy < 0`) |
| **Controls (D7)** | `Space || Up` both continuously swim up | **`Up`/`Down`/`Left`/`Right`** swim directionally; **`Space`** strictly triggers jump (floor push-off, shoreline bank hop, or weak water double jump with hold-variable duration like air jump) |
| **Resistance & thrust** | `WaterLinearDrag = 4.5`, `WaterSwimAccel = 520`, `WaterMaxSwimUpSpeed = 85` → snappy | **High resistance** (`WaterLinearDrag ≈ 6.0`, `WaterQuadraticDrag ≈ 0.06`) + **low-ish thrust** (`WaterSwimAccel ≈ 230`, `WaterSwimUpAccel ≈ 250`, `WaterDiveAccel ≈ 220`) → slightly sluggish glide |
| **Shift-dash (D7)** | `PlayerCharacter.cs:1016` resets `HasDashed` every frame in water; `DashState.cs:81` cancels near lakebed | **Available in water** with **moderate cooldown (`~0.85s`)**, no premature lakebed cancel, downward/horizontal aiming allowed, burst slowed to `~0.76×` by drag |
| **Water double jump** | Completely suppressed by `SwimmingState.Suppresses` | **Always-available weak water double jump** (`WaterJumpState`) with its own **moderate, move-specific cooldown** (`~0.95s`, rollback-safe) |

### 3.2 Neutral Buoyancy Hover & Surface Equilibrium

In `Character/PlayerCharacter.cs:1195-1197`:
```csharp
var fluid = ctx.Fluid;
if (fluid.InWater)
{
    float buoyFrac = Math.Clamp(fluid.Submersion / MovementConfig.Current.WaterNeutralSubmersion, 0f, 1f);
    gravityScale *= MathF.Max(0f, 1f - MovementConfig.Current.WaterBuoyancy * buoyFrac);
}
```
- With **`WaterBuoyancy = 1.0f`** and **`WaterNeutralSubmersion = 0.70f`**:
  - Anywhere underwater (`Submersion >= 0.70`): `gravityScale == 0` → **exact neutral buoyancy hover** (no sinking, no bobbing).
  - Breaking the surface (`Submersion < 0.70`): gravity smoothly ramps back in so the swimmer settles gently right at the waterline instead of floating into the air.
  - `0.70` is deliberate: the head counts as submerged above ~`0.75`, so a surface swimmer rests head-out and inside the bank hop's `< 0.78` window without holding `Up`.
  - Non-player `FluidResponse.Standard` bodies (`Physics/FluidForces.cs:141-142`) use `WaterObjectBuoyancy = 0.82f` so heavy items/TNT still sink naturally.
  - Water currents (`FluidForces.cs:145-149`) still push hovering swimmers smoothly downstream / down waterfalls.

### 3.3 Sluggish Water Movement & Config Tuning

Update `MovementConfig.cs` defaults AND `configs/movement_config.json` (the web copy is generated by the build; `ConfigLayoutTests` guards the pairing):

| Config Property | Current | Proposed | Effect |
|---|---|---|---|
| `WaterBuoyancy` | `0.82` | `1.00` | True neutral buoyancy hover for characters |
| `WaterNeutralSubmersion` *(new)* | — | `0.70` | Submersion depth at which neutral hover engages |
| `WaterObjectBuoyancy` *(new)* | — | `0.82` | Keeps non-player dynamic bodies gently sinking |
| `WaterLinearDrag` | `4.5` | `6.0` | High viscous resistance — sluggish start/stop & cushioned bursts |
| `WaterQuadraticDrag` | `0.04` | `0.06` | Stronger speed-squared drag against high-speed motion |
| `WaterCurrentAccel` | `180` | `160` | Balanced for higher drag so streams/waterfalls still carry clearly |
| `WaterSwimAccel` | `520` | `230` | Low-ish horizontal swim force (drag-limited to `~30 px/s`) |
| `WaterMaxSwimSpeed` | `48` | `42` | Ceiling only: drag holds still-water speed below it |
| `WaterSwimUpAccel` | `540` | `250` | Low-ish upward swim force on `Up` (`~32 px/s` in still water, `~13 px/s` up a waterfall) |
| `WaterMaxSwimUpSpeed` | `85` | `46` | Ceiling only (see drag-limited speed above); makes push-off / water jump / dash meaningful |
| `WaterDiveAccel` | `360` | `220` | Low-ish downward dive force on `Down` |
| `WaterMaxDiveSpeed` | `80` | `46` | Ceiling only: drag-limited to `~29 px/s` |
| `WaterSurfaceHopSpeed` | `155` | `155` | Initial speed of the exit hop onto a 1-tile shoreline bank |
| `WaterSurfaceHopHoldForce` *(new)* | — | `-600` | Needed because the hop is now one-shot (today it re-fires every held frame). Estimate: without it feet peak level with the waterline; with it `~9–14 px` above, matching today's `~13` |
| `WaterSurfaceHopMaxHoldTime` *(new)* | — | `0.12` | Max hold for the hop; a tap alone does not clear the bank |
| `WaterFloorPushSpeed` *(new)* | — | `155` | Initial velocity of underwater floor push-off jump |
| `WaterFloorPushHoldForce` *(new)* | — | `-420` | Hold-variable upward push force while `Space` stays held |
| `WaterFloorPushHorizBoost` *(new)* | — | `55` | Directional push when holding Left/Right during floor push-off |
| `WaterFloorPushMaxHoldTime` *(new)* | — | `0.13` | Max hold duration (fixed time bound — never stalls on zero-g `vy < 0`) |
| `WaterDoubleJumpSpeed` *(new)* | — | `96` | Fairly weak initial burst for always-available water double jump |
| `WaterDoubleJumpHoldForce` *(new)* | — | `-320` | Brief variable-hold force while `Space` stays held (mirrors air double jump) |
| `WaterDoubleJumpHorizScale` *(new)* | — | `0.50` | Slight diagonal steer when holding Left/Right during water double jump |
| `WaterDoubleJumpMaxHoldTime` *(new)* | — | `0.11` | Max hold duration before returning cleanly to `SwimmingState` |
| `WaterDoubleJumpCooldown` *(new)* | — | `0.95` | Moderate, move-specific cooldown (~57 frames) |
| `WaterDashCooldown` *(new)* | — | `0.85` | Moderate Shift-dash cooldown in water (~51 frames) |
| `WaterDashSpeedScale` *(new)* | — | `1.0` | Extra burst scale when submerged. Drag already applies during the burst, giving a net `~0.76×`; `0.82` here would net only `~0.64×` |

In `SwimmingState.Update` (per **D7**):
- Continuous swim input reads **strictly directional keys**: `ix = ctx.Intent.CurrentHorizontal`, `swimUp = ctx.Input.Up`, `diveDown = ctx.Input.Down && !swimUp` (**NOT** `ctx.Input.Space`!).
- Normalize diagonal `(ix, iy)` by `1 / √2` so diagonal swimming doesn't exceed cardinal thrust.
- When `swimUp` is held at the surface (`!fluid.HeadSubmerged && fluid.Submersion < 0.72f`), smoothly taper upward thrust so holding `Up` treads calmly at the waterline without bobbing into the air.

### 3.4 Underwater Floor Push-Off (Without Walking) & Always-Available Water Double-Jump

#### Why Dry `JumpingState` Must NOT Run Underwater
`JumpingState.CheckConditions` (`Character/Movement/JumpStates.cs:83`) stays active while `ctx.Body.Velocity.Y < vars.JumpSourceVy`. Under neutral buoyancy (`ctx.Gravity = 0`), a rising body decays exponentially (`vy /= 1 + 6*dt`) and stays `< 0` for over a second, trapping the player in `JumpingState` with dry-land `AirAccel = 900`!

#### Clean Solution: Dedicated `WaterJumpState` (`Character/Movement/SwimmingState.cs`)
Register **`WaterJumpState`** right after `SwimmingState`, priority **Active 48 / Passive 41** (above `SwimmingState` `18` and `DoubleJumpingState` `40`, below `DashState` `56` so `Shift+Space` still dashes!):

- **Suppression in `SwimmingState.Suppresses`:**
  - Always suppress: `StandingState`, `CrouchedState`, `DropdownState`, `WallSlidingState`, `JumpingState`, `RunningJumpState`, `CoveredJumpState`, `DoubleJumpingState`, `ZTrunkSlideState`, `ZTrunkJumpState` (`WaterJumpState` owns every jump while swimming).
  - Suppress while `HeadSubmerged` only: `WallJumpingState`, `LedgeGrabState`, `ClimbManeuverBase`, `StairClimbState`. With the head out these stay available, as today, for climbing onto a bank.
  - Wading below `EntrySubmersion` never enters `SwimmingState`, so dry jumps there are untouched.
  - Because `SwimmingState` (`18`) beats `StandingState` (`10`) and `CrouchedState` (`15`), touching underwater blocks (`Submersion >= 0.35f`) **never walks forward**—it always defaults to swimming.
- **`WaterJumpState` Preconditions (`CheckPreConditions`):**
  - `!ctx.Input.Shift` (`Shift+Space` goes to `DashState`).
  - `ctx.PreviousState(0) is SwimmingState`. A bare submersion test would let this state (passive 41) steal ordinary jumps from `JumpingState` (30) / `RunningJumpState` (35) in ankle-deep water.
  - Buffered `IntentType.Jump` (`Space` press edge, just like air jumps!).
  - **Three ordered cases:**
    1. **Shoreline Bank Hop** (`!fluid.HeadSubmerged && fluid.Submersion < 0.78f && dir != 0 && HasShorelineBank(ctx, dir)`): hops crisply onto the 1-tile dry bank (`WaterSurfaceHopSpeed` plus `WaterSurfaceHopHoldForce` while held, no cooldown).
    2. **Underwater Floor Push-Off** (`HasUnderwaterFloor(ctx)` — `ctx.Legs || ctx.TryGetGround(out _)`): crisp floor push-off with **no cooldown** (and does NOT trigger water double-jump cooldown!).
    3. **Always-Available Weak Water Double-Jump** (`!HasUnderwaterFloor(ctx)` AND `ctx.CurrentFrame >= abilities.WaterDoubleJumpReadyFrame`): fires mid-water anywhere, stamping `abilities.WaterDoubleJumpReadyFrame = ctx.CurrentFrame + SimFrames.FromSeconds(cfg.WaterDoubleJumpCooldown, ctx.Dt)`. Does **NOT** consume dry-land `abilities.HasDoubleJumped`.
- **`WaterJumpState` Execution (`Enter` / `Update` / `CheckConditions`):**
  - Stores `WaterJumpKind` (`FloorPush` / `DoubleJump` / `SurfaceHop`) in `MovementVars` (rollback-safe!).
  - Consumes `IntentType.Jump`; records `vars.JumpReleased = !ctx.Input.Space` (so tapping `Space` gives a short hop and holding `Space` applies `HoldForce` up to `MaxHoldTime`, just like air `DoubleJumpingState`!).
  - **Continuation (`CheckConditions`):** `!abilities.Combat.GuardRecoilJumpLocked && !vars.JumpReleased && vars.TimeInState < maxHoldTime` — strictly bounded in time, **never stalls on zero-g `vy < 0`**! When the hold ends (or `Space` releases), `SwimmingState` seamlessly resumes (or `FallingState` if the jump breached the surface into air!).
  - **`Update`:** applies the mode's `HoldForce` + sluggish water horizontal control (`WaterSwimAccel`, `WaterMaxSwimSpeed`) + `ApplyAmbient(ctx, ref vars, FoldProfile.None)`.

### 3.5 Shift-Dash in Water (`DashState` Polish, per D7)

Targeted edits in `Character/Movement/DashState.cs` & `Character/PlayerCharacter.cs`:
1. **Moderate water dash cooldown (`PlayerAbilityState.WaterDashReadyFrame`):**
   - In `PlayerCharacter.cs:1016`:
     ```csharp
     if (IsGrounded || _currentState is WallSlidingState or LedgeGrabState or ZTrunkSlideState)
         _abilities.HasDashed = false;
     else if (_currentState is SwimmingState && _frame >= _abilities.WaterDashReadyFrame)
         _abilities.HasDashed = false;
     ```
   - In `DashState.Enter`: if `ctx.Fluid.Submersion >= SwimmingState.ExitSubmersion`, stamp `abilities.WaterDashReadyFrame = ctx.CurrentFrame + SimFrames.FromSeconds(cfg.WaterDashCooldown, ctx.Dt)`.
2. **Prevent premature lakebed cancel (`DashState.CheckConditions:81`):** gate ground-touch early abort on `ctx.Fluid.Submersion < SwimmingState.EntrySubmersion`.
3. **Allow downward/horizontal underwater dash aim (`DashState.Enter:100`):** gate `MinTakeoffRise` upward clamp on `ctx.Fluid.Submersion < SwimmingState.EntrySubmersion`.
4. **Water-resisted burst scale (`DashState.Update:126`):** when submerged (`Submersion >= ExitSubmersion`), scale burst velocity by `cfg.WaterDashSpeedScale` (`1.0`). `FluidForces.Apply` drags every burst frame as well as the tail, which is where the slowdown comes from.

### 3.6 Swimming Animation Re-Authoring (`biped` only)

**Biped only**; `biped_rabbit` keeps its existing swim clips. **No hand-typed joint angles:** take poses from existing clips or the legacy backup with `MTile.Probe` (`new --from`, `retarget`, `stretch`, `retime`), and leave any pose that still needs shaping to the user in the `MTile.Demo` editor. The items below describe the target look, not values to enter.

1. **`swim_tread.json` (`AnimClip.SwimTread` — neutral-buoyancy hover):**
   - Visible forward lean, head looking comfortably forward.
   - Arms slightly ahead of the torso with relaxed elbows, sculling gently.
   - Legs trailing with a subtle alternating flutter and a small buoyant bob; slow seamless loop.
2. **`swim_stroke.json` (`AnimClip.SwimStroke` — active slow swimming):**
   - Slightly deeper lean than the tread, so the two blend without a snap.
   - Compact alternating paddle in place of the wide overhead windmill, so upper-body combat overlays compose cleanly over it.
   - Slightly brisker flutter kick; seamless loop.
3. **`SwimDriver` (`Animation/MoveDriver.cs:415-431`) & subtle pitch:**
   - Retune speed hysteresis to the new sluggish swim speeds (`StrokeEnterSpeed = 14f`, `StrokeExitSpeed = 9f`).
   - Add a gentle velocity-guided chest pitch nudge in `CharacterAnimator` (capped `±0.16 rad` on `_chestBone` with head counter-rotation, mirroring `ApplyChargeReversalUpright`) so swimming up tilts slightly upward and diving tilts slightly downward.
4. **Water Jump / Push-Off clip:**
   - `WaterJumpState.AnimationTag` returns `AnimTag.DoubleJump` (reuses `doublejump.json` on both rigs cleanly with zero missing-clip risk).

### 3.7 Water VFX & Audio Hooks

- **`Drawing/MotionFxSystem.cs`**:
  - On `WaterJumpState` entry: spawn a compact water-kick splash/bubble burst (`Effects.WaterKickBurst`) at feet (floor push-off) or body center (water double jump) so activation reads unmistakably.
  - On `DashState` entry while submerged: emit a crisp wake of swim bubbles along `-DashDir`.
- **`Audio/GameAudio.cs`**:
  - Optional future hook for real sourced water splash/swim recordings (zero synthesized audio; `Audio/raw/sources/soil/surfaces/footsteps/water/` already has a sourced license folder to inspect if audio clips are desired later).

---

## 4. Cross-Cutting Invariants & Traps Checklist

1. **Rollback & Determinism (`Simulation.Checksum`, `TerrainRollbackTests`, `SnapshotRoundTripTests`):**
   - Copy all new `PlayerAbilityState` fields (`WaterDoubleJumpReadyFrame`, `WaterDashReadyFrame`, `ZTrunkJumpReadyFrame`) inside `PlayerAbilityState.CopyFrom()` (`PlayerAbilityState.cs:71-92`).
   - Store all per-activation state (`WaterJumpKind`, `ZTrunkJumpVertical`) inside `MovementVars` (`MovementVars.cs`), never on flyweight `MovementState` instances.
   - Fold `BackTiles` (`-1`), `FrontTiles` (`+1`), and layer-keyed sparse tables (`TileDamage`, `TileSproutGraph`, `BlockOwnership`, `FoamDecay`) into `TerrainJournal`, `TerrainHash`, `TerrainSnapshot`, `DenseTerrainCapture`, and `ChunkMap.ChecksumTerrain()`.
2. **Dual DesktopGL + KNI/WASM compilation:**
   - Verify `dotnet build MTile.sln --no-restore -m:1` AND `dotnet build MTile.Web/MTile.Web.csproj --no-restore -t:CoreCompile` on every phase.
   - Edit only the originals (`configs/`, `Assets/`, `SkeletonStates/`). The copies under `MTile.Web/wwwroot/` are generated by the web build and gitignored.
3. **Config Parity (`MTile.Tests/ConfigLayoutTests.cs`):**
   - Keep every `MovementConfig` property synced between `MovementConfig.cs` and `configs/movement_config.json`.
4. **Clip Binding & Seam Invariants (`ClipBindingTests`, `SeamGuardTests`, `MTile.Probe`):**
   - Both re-authored `biped` swim clips must pass `MTile.Probe` with 0 flags.
5. **Existing Tests Intentionally Updated:**
   - `MTile.Tests/Sim/ForestWorldTests.cs`: count `Wood`/`Leaves` across all Z-layers and verify `Wood` lands on `Background (-1)`, `Leaves` on `Foreground (+1)`, and `z = 0` remains passable under trees & intact at root bases.
   - `MTile.Tests/Sim/TerrainMenuStageTests.cs`: its wood/leaf counts and ASCII dump read `z = 0`; point them at the `-1`/`+1` layers.
   - `MTile.Tests/Sim/TerrainFluidTests.cs`: update `IdlePlayerInLake_SinksGentlyAndSettlesOnBed` → `IdlePlayerInLake_HoversWithNeutralBuoyancy`, update upward-swim/waterfall-climb inputs to `Up = true` (per **D7**), and add coverage for underwater floor push-off, no underwater walking, weak water double jump + cooldown, and water Shift-dash + cooldown.
6. **Verification does not open the game window:** use headless tests and ASCII dumps. Ask the user before any windowed capture (`MTILE_SCREENSHOT`), or leave visual checks to their playtest.
7. **Tests check behaviour, not feel numbers:** don't pin swim speeds, hop heights or cooldown lengths that are still being tuned.

---

## 5. Phased Implementation Roadmap & Verification

**Order: do Swimming (Phases 5–6) first, then Z-Layers (Phases 1–4).** Swimming is smaller, independent of the layer work, and quick to judge by feel. References to `ZTrunk*` states in Phase 5 are added when Phase 4 lands. Each phase is a self-contained, green commit:

### Phase 1 — Z-Layer Data Model, Journal, Rollback & Serialization
- **Files:** `World/Tile.cs`, `World/Chunk.cs`, `World/TerrainJournal.cs`, `World/TerrainSnapshot.cs`, `World/DenseTerrainCapture.cs`, `World/TileDamage.cs`, `World/TileSproutNode.cs`, `World/TileSproutGraph.cs`, `World/BlockOwnership.cs`, `World/FoamDecay.cs`, `World/MaterialStrengths.cs`, `configs/material_strengths.json`, `World/ChunkMap.cs`, `World/TerrainLoader.cs`, `StageSaver.cs`, `LevelWriter.cs`, `World/AsciiTerrain.cs`.
- **Tests:** New `MTile.Tests/Sim/TileZLayerTests.cs` (3-layer stacking at same `(x,y)` under Photoshop convention `-1`/`0`/`+1`, `TerrainJournal` rewind across all 3 layers, `TerrainHash` & `DenseTerrainCapture` round-trip, `TileDamage` per-layer isolation, non-zero sprouts never physically solid, legacy & `#BG`/`#FG` `.txt` round-trip, a same-cell-anchored sprout cancels when its anchor breaks) + `scripts/test-group.py terrain simcore`.

### Phase 2 — Z-Layer Combat, Stacking & Forest WorldGen
- **Files:** `World/CombatSystem.cs`, `World/TileReach.cs`, `Entities/TntExplosive.cs`, `Entities/ChargedBlast.cs`, `Entities/Plants/SiegeBlast.cs`, `Entities/PullPointEntity.cs`, `Entities/Projectiles/LobbedAreaProjectile.cs`, `Sim/ECS/Components/PeelGroupComp.cs`, `Character/Action/DefenseAndGrabActions.cs`, `Physics/ImpactSpringField.cs`, `Physics/PhysicsWorld.cs`, `World/ThornRot.cs`, `World/BlockEaterInfection.cs`, `Character/Action/BuildActions.cs`, `World/TileMassField.cs`, `CreativeMode.cs`, `World/WorldGenerator.Forest.cs`, `World/WorldGenerator.Lake.cs`.
- **Tests:** Extend `TileZLayerTests.cs` (cascading top-down `+1 → 0 → -1` damage so leaves break first yet never armor dirt under melee or TNT; weapon bounce preserved on `-1` wood & exposed `0` stone; `+1` leaves don't occlude enemies/walls or intercept `ImpactSpringField`/`ThornRot`; clods pull leaves, then trunk, then dirt from a stacked cell, and a leaf clod pulled from in front of solid ground flies instead of bursting on the spot; a thrown wood clod bursts without placing any blocks; auto-material stacked placement over trunks/leaves), update `ForestWorldTests.cs`, run `scripts/test-group.py combat terrain simcore`.

### Phase 3 — Z-Layer Rendering, Partially Transparent Leaves & Lighting
- **Files:** `Drawing/TerrainBiome.cs` (alpha-preserving premultiplied `WriteSlot` + alpha-weighted `Average`), `scripts/gen-tile-textures.py` + `Assets/Tiles/leaves.png` (partially transparent watercolor canopy texture), `Drawing/TerrainLightField.cs`, `Drawing/ChunkRenderer.cs`, `Drawing/ChunkRenderer.Ink.cs`, `Game1.cs` (re-read Fable's latest edits first).
- **Tests:** New `MTile.Tests/Presentation/TileZLayerRenderTests.cs` (per-layer neighbor flags, lighting canopy shade decoupled from `BackWallRenderer`, alpha preservation check on `leaves.png`) + a visual check by the user on `forest` and `forest_lake` (verifying player walks in front of `-1` trunks, visibly reads behind partially transparent `+1` leaves, grass grows under trees, and telegraphs stay above leaves).

### Phase 4 — Z-Axis Friction & Tree-Trunk Climbing States
- **Files:** `Physics/ZLayerForces.cs` *(new)*, `Character/Movement/ZClimbStates.cs` *(new)*, `Character/Movement/MovementPriorities.cs`, `Character/Movement/MovementVars.cs`, `Character/Action/PlayerAbilityState.cs`, `Character/Sensing/EnvironmentContext.cs`, `Character/PlayerCharacter.cs`, `Character/Movement/MovementConfig.cs`, `configs/movement_config.json`, `Simulation.cs`, `MTile.Tests/Sim/SimRunner.cs`, `Animation/CharacterAnimSample.cs`, `Animation/MoveDriver.cs`, `Drawing/MotionFxSystem.cs`, `Audio/GameAudio.cs`.
- **Tests:** New `MTile.Tests/Sim/ZLayerMovementTests.cs` (player runs freely through `+1` leaves with modest friction drag; runs freely past `-1` trunks without getting snagged; clings on `Up` without continuous upward climb; slides down `-1` trunks; wall-jumps laterally off trunks in both directions; jump-climbs vertically up tall trunks with `Up` held throughout, keeping its rise after the jump state ends; submerged trunks never take over from swimming; real `z = 0` wall wins over trunk; full rollback determinism under `Snapshot`/`Restore`) + `scripts/test-group.py movement animation simcore`.

### Phase 5 — Swimming Physics, Floor Push-Off, Water Double-Jump & Dash Rework
- **Files:** `Character/Movement/SwimmingState.cs` (`SwimmingState` + `WaterJumpState`), `Character/Movement/DashState.cs`, `Character/Movement/MovementPriorities.cs`, `Character/Movement/MovementVars.cs`, `Character/Action/PlayerAbilityState.cs`, `Character/PlayerCharacter.cs`, `Character/Movement/MovementConfig.cs`, `configs/movement_config.json`, `Physics/FluidForces.cs`, `Drawing/MotionFxSystem.cs`, `Drawing/Effects.cs`.
- **Tests:** Update `MTile.Tests/Sim/TerrainFluidTests.cs` + add tests for:
  - Neutral buoyancy hover (idle player neither sinks nor bobs out of calm lake).
  - Underwater blocks: holding `Left`/`Right` on lakebed swims instead of entering `StandingState` or walking.
  - `Up` climbs waterfalls and swims to surface; `Down` dives; holding `Space` triggers jump only (never continuous upward swim).
  - Underwater floor push-off with `Space` launches cleanly (variable hold, no cooldown, never stalls in `JumpingState`).
  - Swimming is slower than dry-air movement (relative check only).
  - Wading or grazing water below `EntrySubmersion` still gives an ordinary dry jump.
  - A held bank hop from an idle surface float lands on a 1-tile bank.
  - Always-available weak water double jump fires repeatedly when off its move-specific cooldown and is gated during cooldown.
  - Shift-dash works in water (including near lakebed and downward aim) and respects moderate `WaterDashCooldown`.
  - Full rollback determinism across swimming, water double-jump cooldown, and water dash.
  - Run `scripts/test-group.py movement combat simcore` + `ConfigLayoutTests`.

### Phase 6 — Swimming Animation Re-Authoring & Full Verification
- **Files:** `SkeletonStates/biped/swim_tread.json`, `SkeletonStates/biped/swim_stroke.json`, `Animation/MoveDriver.cs`, `Animation/CharacterAnimator.cs`.
- **Verification:**
  - `MTile.Probe` report (0 flags on both `biped` clips).
  - `MTile.Demo --strip` contact sheets (ask first if it opens a window) for `SwimTread` and `SwimStroke` (verifying visible forward lean, arms slightly forward, gentle cyclic arm/leg motion, smooth transition between hover and swim, and clean upper-body slash overlay).
  - `scripts/test-group.py animation movement combat terrain simcore` + DesktopGL (`MTile.sln`) + KNI/WASM (`MTile.Web.csproj -t:CoreCompile`) + `MTile.Demo` clean builds.

---

## Campaign status

Integration branch: `todo-group-d` (worktree `.claude/worktrees/group-d`). Each parcel works on its own branch and worktree and is merged here after review.

- [x] Phase 5 — swimming physics @1385d1d plus the water-entry fix in `JumpStates.cs`; feel awaits the user's playtest
- [x] Phase 6 — biped swim clips and `SwimDriver` @47bf6e1 and the same clips on `biped_rabbit` (the live rig; user approved)
- [x] Phase 1 — z-layer data model, rollback, serialization @4c9e9d7
- [x] Phase 3a — translucent leaf texture and atlas alpha @e1c777c
- [x] Phase 2a — layer damage, reach, peeling, clods @afeeafd
- [x] Phase 2b — worldgen, building, CreativeMode @5df6057
- [x] Phase 3b — layer rendering and lighting @939d746; look awaits the user
- [x] Phase 4 — z-friction and trunk states @3d18d51; feel awaits the user

## Campaign log

- Final full sweep on the finished branch: 120 failed / 2797 passed / 14 skipped. Every failing name also fails on the code before the matching work (group runs on the base branches), so no new failures. Desktop, web and demo hosts build.
- Phase 2a merged (afeeafd). Adds a rollback test through hitting, peeling and throwing layer blocks, and a layered stage in the net soak. Departures: the siege lance shreds leaves but leaves trunks standing; a clod whose centre would spawn inside ground now always starts at the nearest open point; `IsStackReachable` is separate from `IsCellReachable`.
- Phases 2b, 3b and 4 merged (5df6057, 939d746, 3d18d51). Combined branch: terrain 29, movement 48, simcore 5 failures, all in the baselines by name. Added `TerrainForestTrunkTests`: all 7 clear trunks found in the generated forest can be climbed, and walkers pass trees on level ground. `MTile.Bench`: no regression against the pre-layer branch.
- Phase 4 departures: the trunk slide starts only with Up held while not rising; its Active is 19 so a real wall can take over; the trunk jump needs the slide, 6 frames of grace, or a fall that would cling, so a double jump in front of a tree stays a double jump.
- Phase 3b departures: canopy shade is its own field and never reaches the back wall; painted leaves draw at 0.85 of their texture alpha. All numbers are in `Drawing/TerrainLayerLook.cs`.
- Phase 2b departures: no trees in the lake's carved span; planks, ruins and boulders remove the leaf in front of them; creative erase peels one layer per cell per stroke.
- `NetSoakTests` now restores the default configs after each test. Before this it left the shipped tuning loaded, which was the only cause of 4 of the 9 simcore failures (CorrectorSnapshot x2, HoldRight_VaultOneBlock x2) and of the extra failures in multi-group runs. Simcore baseline with the fix: 5 failed. Combat baseline: 25 failed.
- Phase 1 merged (4c9e9d7). Terrain group: same 29 failures as the base, by name. Snapshot, rollback, net soak and swimming tests: 249 passed. Not covered yet: a full `Simulation` rollback and a net soak with non-mid blocks present (Phase 2a adds them).
- Phase 1 decisions beyond the plan: `AllowedOn` limits Wood to -1, Leaves to +1 and Spike to 0; a same-cell anchor is used only when there is no same-layer face, and moves to another solid layer before the sprout is cancelled; a `DamageCellStack` hit that reaches a mid spike knocks it off and continues; `EditorSetCell(Empty)` without a layer still means mid.
- Test class names must match a term in `scripts/test-group.py`: use `Terrain...` for layer tests and add a term for trunk movement. The `TileZLayerTests` style names in section 5 match nothing.
- Phase 5 merged (1385d1d). Movement group: same 48 failures as the base. Beyond the plan: idle damping at the surface (without it the swimmer settled head-under at ~0.81 submersion), and wall jumps yield to the bank hop at a 1-tile bank. Added on review: a dry double jump can't fire on the water-entry frame, and a dry jump's coast ends when it rises into water.
- Measured: float at 0.70 submersion (head out by ~1 px); swim 33 / up 39 / dive 32 px/s; held bank hop lands, a tap does not; water double jump 12–15 px; floor push 16–21 px; water dash ~39 px.
- Phase 3a merged (e1c777c). Terrain group: 29 failures with and without it. Preview images checked for seams and for a figure reading through the canopy.
- Rabbit swim clips ported from the biped ones with `MTile.Probe port`; feet and strut widths blended from the old rabbit clips. Checked as stick figures only. Animation group unchanged (same 14 failures).
- Phase 6 merged (47bf6e1). Animation group: 14 failed / 395 passed, the same 14 failures as the untouched base. Clips are blends of the two old biped swim clips.

## Decisions needed

- **Playtest (feel and look, nothing here has been seen in the running game):** swim speed and the water double jump's height; trunk climb speed; how well characters read behind leaves; grabs under a tree, where a near miss on an opponent now pulls leaves.
- **Giant tree boughs** used to be ledges to stand on and are now background wood. If that route is missed, plank decks could replace some of them.
- **Bots** look for blocks to throw on z = 0 only, so they never use leaves or trunks.
- Optional posing in the `MTile.Demo` editor: elbow shape in the tread's sculling, straighter knees in both clips, a slight forward head tip in the stroke.
