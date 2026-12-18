# Terrain sweep findings (TR-n)

Parcel: World/ tiles + chunks, block-building actions, mass/meter economy, ownership,
spikes/foam/crystals/TNT. Branch `worktree-agent-a397b8cfb647e2fd5`, based on `bug-sweep` @ 806e83d.
No game source changed. All tests live in `MTile.Tests/Sweep/SweepTerrain*.cs`. Run them with
`dotnet test MTile.Tests/MTile.Tests.csproj --no-build --filter "FullyQualifiedName~SweepTerrain&FullyQualifiedName!~Zzz"`.

Tuning: unless stated, the numbers are **code-default** tuning (bare test host). Where a
finding involves a cost, the shipped `configs/material_strengths.json` value is quoted beside it.
The conclusions do not depend on which one is used.

## Summary

| ID | Title | Class | Severity | Repro test | Confidence |
|---|---|---|---|---|---|
| TR-7 | Mass cascade creates and destroys mass (stale bucket across Spill recursion) | bug (conservation) | medium | `SweepTerrainMirror_LumpInASealedPocket_ConservesMass(5/9/13)` | high |
| TR-8 | A lump on a symmetric arena's centre column builds a lopsided mound | bug (mirror symmetry) | low-medium | `SweepTerrainMirror_LumpOnTheCentreColumn_BuildsASymmetricMound(0,25 / 3,25 / 3,40)` | high |
| TR-1 | Building into an unstreamed chunk stops the generator from ever filling it | bug (latent) | low-medium | `SweepTerrainRepro_BuildIntoUnstreamedChunk_LeavesAHoleInTheEndlessWorld` | high (mechanism); reachability in a real match not confirmed |
| TR-2 | StageSaver writes lava sources as water `~` | bug (code vs loader) | low | `SweepTerrainRepro_StageSaverSavesLavaAsWater` | high |
| TR-3 | Tapping Shift mid-stroke ends the paint stroke | bug (documented rule) | low-medium | `SweepTerrainRepro_ShiftTapMidStroke_EndsThePaintStroke` | high |
| TR-4 | Cheap foam paint erases armed enemy spikes | emergent | design question | `SweepTerrainProbe_FoamPaintErasesArmedSpikesCheaply` (passes) | high |
| TR-5 | Pooled foam mass tipped by stone becomes stone (cost laundering) | emergent | design question | `SweepTerrainProbe_PooledFoamMassTippedByStoneBecomesStone` (passes) | medium |
| TR-6 | Two players requesting the same cell in one frame: P0 always wins | emergent (P0/P1 asymmetry) | low | `SweepTerrainProbe_ContestedCellGoesToPlayerZero` (passes) | high |
| TR-9 | `configs/material_strengths.json` header comments contradict its values | doc contradiction | trivial | none (read the file) | high |

Failing tests that assert correct behaviour (the bugs): TR-1, TR-2, TR-3, TR-7 (3 cases), TR-8 (3 of 18 cases).
Passing probes that print the emergent behaviour: TR-4, TR-5, TR-6.

---

## TR-7: the mass cascade creates and destroys mass

- **Class:** bug, universal invariant (conservation). Severity medium: every paint stroke, mass ball leak, burst and avalanche goes through `TileMassField.DepositAt`.
- **Repro:** `SweepTerrainMirrorTests.SweepTerrainMirror_LumpInASealedPocket_ConservesMass`. A 21x21 block of stone with a single open cell at (10,10). Deposit `m` units of Dirt mass there (`ChunkMap.Mass.Deposit`, owner P1). The first unit commits into the pocket. The rest spills into the surrounding stone, in shares far below `MaxSpillDepth`, with no air to die in. So committed + pooled should equal `m`.
- **Observed** (no ticks, so the bleed cannot be the cause):
  - m=5: 1 committed + 3.75 pooled. 0.25 vanished.
  - m=9: 1 committed + 9.75 pooled. **1.75 created.**
  - m=13: 1 committed + 10.25 pooled. 1.75 vanished.
- **Expected:** committed + pooled = deposited. The `TileMassField` header lists the sinks (commit, spill past max depth or into unsupported air, bleed). None of them applies here.
- **Cause:** `World/TileMassField.cs:96` reads the cell's bucket into a local and leaves it in `_mass`. The loop then calls `Spill` (lines 155 and 163), which recurses to the neighbours, and their spill re-enters this same cell at depth+2.
  - Each re-entry reads the **old** bucket that is still in the dictionary and adds its share. That double-counts the old amount, which is how mass is created.
  - The re-entry then writes its result. When the outer frame unwinds, line 166/167 (`_mass[key] = … cur` / `_mass.Remove(key)`) overwrites whatever the recursion pooled there. That loses mass.
  - The net sign depends on the cascade shape.
- **Refutation attempts:**
  - Ran with zero ticks, so the bleed is excluded.
  - Every bucket is a multiple of 0.25 and well under Threshold, so nothing is near the epsilon or max-depth cut-offs.
  - Created mass (m=9) cannot come from any documented sink.
  - The ChunkMap-level fuzz did not catch it because it checks orphans, hash and rollback, not mass totals.
- **Confidence:** high.

## TR-8: a lump on the centre column builds a lopsided mound

- **Class:** bug, universal invariant (mirror symmetry). Severity low-medium. Avalanches and bursts favour one side, so mirrored players get different walls.
- **Repro:** `SweepTerrainMirrorTests.SweepTerrainMirror_LumpOnTheCentreColumn_BuildsASymmetricMound`. A 25-wide floor, symmetric about column 12, with an optional symmetric pit. `Mass.Deposit` of `mass` Dirt on the centre column, then 240 `TickSprouts` frames. 15 of 18 cases pass. These fail:

```
flat floor, lump 25: (10,7) (9,8) (9,9) built, mirrors (14,7) (15,8) (15,9) empty
    7 ..........dddd...........
    8 .........dddddd..........
    9 .........dddddd..........
   10 XXXXXXXXXXXXXXXXXXXXXXXXX
pit half-width 3, lump 25:
   10 XXXXXXXXXX.dd..XXXXXXXXXX
   11 XXXXXXXXXXdddd.XXXXXXXXXX
   12 XXXXXXXXXXdddddXXXXXXXXXX
pit half-width 3, lump 40:
   10 XXXXXXXXXXdddd.XXXXXXXXXX
```

- **Expected:** a symmetric input on symmetric terrain builds a symmetric mound.
- **Cause:** `TileMassField.Spill` (`World/TileMassField.cs:177-180`) visits up, right, down, left in a fixed order, and `DepositAt` commits first-come. Combined with the read-modify-write in TR-7, the side visited first gets more mass. Fixing TR-7 may not be enough on its own, because the visit order still decides which cell commits first.
- **Refutation:** the asymmetry is already present right after the deposit, before any tick. So sprout growth order, physics and bodies are excluded. Small lumps (≤16) are symmetric.
- **Confidence:** high.

## TR-1: building into an unstreamed chunk stops the generator from ever filling it

- **Class:** bug (latent). Two code paths disagree: streaming assumes an absent chunk is ungenerated, while a build request materialises it empty. Severity low-medium.
- **Repro:** `SweepTerrainReproTests.SweepTerrainRepro_BuildIntoUnstreamedChunk_LeavesAHoleInTheEndlessWorld`.
  - Set up a `ChunkMap` with a `WorldGenerator(new WorldGenConfig())`, stream around the origin, and find the surface at column 31 (the last loaded column).
  - Call `TryRequestTile(32, surf, Dirt, Player1)` into the next, unloaded chunk.
  - Stream that area in. Chunk (2,-3) ends up with 0 solid cells, where the generator produces 110. The ASCII dump in the test output shows the hole.
- **Expected:** a streamed chunk carries generated terrain whether or not someone built into it first.
- **Cause:**
  1. `TryRequestTile` (`World/ChunkMap.cs:1145`) treats an absent chunk as open air (`GetCellState` returns Empty).
  2. The commit goes through `GetOrCreateChunk` (`World/ChunkMap.cs:445`), which creates an **empty** chunk.
  3. `EnsureChunk` (`World/ChunkMap.cs:782`) returns early on `_dict.ContainsKey(pos)`, so the generator never runs for that chunk.
  - `PromoteGhost`, `TryRequestSpike` and `ForceSprout` (enemy builders) reach `GetOrCreateChunk` the same way.
- **Reachability (not confirmed):** the sim streams 8x6 chunks around each player (`Simulation.StreamTerrain`). Cursor reach, a mass ball's ~500 px leak range and stroke chains all stay well inside that radius, so I could not reach an unstreamed chunk from player input in a real match. `menu.json` streams 3x2, but the menu is not playable. Possible routes are enemy builders far from players, or co-op players far apart.
- **Confidence:** high for the mechanism. Real-game reachability is unverified.

## TR-2: StageSaver writes lava sources as water

- **Class:** bug (code vs its data or loader). Severity low: an editor round trip turns lava into water.
- **Repro:** `SweepTerrainRepro_StageSaverSavesLavaAsWater`. A lava source cell and a water source cell both save as `~`.
- **Expected:** lava saves as `%`, which `TerrainLoader` reads back as lava (`World/TerrainLoader.cs:127-128`).
- **Cause:** `StageSaver.cs:29`, `TileChar` maps any `Fluid.IsSource` to `'~'`.
- **Confidence:** high.

## TR-3: tapping Shift mid-stroke ends the paint stroke

- **Class:** bug against a documented rule. Severity low-medium: a guard or place tap during a paint drag drops the ball.
- **Grounding:** `Character/Action/BuildActions.cs:105-107`, `BlockPaintAction.CheckConditions`: "Alive while RMB is held. Deliberately not gated on Shift: tapping Shift midway through a stroke shouldn't tear the ball away."
- **Repro:** `SweepTerrainRepro_ShiftTapMidStroke_EndsThePaintStroke`. A real `Simulation`: hold RMB painting at body+(40,6), and hold Shift on frames 12-14 only.
- **Observed:** frames 12-14 run `BlockPlaceAction`, and frame 15 starts a fresh `BlockPaintAction`, so the original stroke is gone.
- **Cause:** `BlockPlaceAction` (Shift+RMB) has Passive 10 (`BuildActions.cs:420`), which beats `BlockPaintAction`'s Active 8 (`BuildActions.cs:75`). Preemption compares the candidate's Passive with the current state's Active (`Character/PlayerCharacter.cs:1174`). The paint action not gating on Shift does nothing when a sibling with higher priority does gate on it.
- **Refutation:** the paint stroke really does end. The new action is a separate `BlockPaintAction` instance with a new stroke. A related effect: Place with a banked charge spends `EruptMove` without the paint lockout. I did not test that separately.
- **Confidence:** high.

## TR-4: cheap foam paint erases armed enemy spikes (emergent)

- **Probe:** `SweepTerrainProbe_FoamPaintErasesArmedSpikesCheaply`. Six armed team-1 spikes are overwritten by 6 units of foam mass from P2 (`ChunkMap.cs:1149`: "Spike tiles are open: a block requested onto one replaces it"). The foam then decays and the row is empty.
- **Costs:**

| | Code default | Shipped |
|---|---|---|
| Foam, per cell | 0.25 | 0.35 |
| Spike, Shift-placed | 8 | 8 (`SpikeBuildCost` = 2×Stone) |
| Spike, painted | 2 | 2 |

- **Note:** this follows the documented "spike is open" rule, so it is not a bug. It is a cost-asymmetry design question, and the same lead appears in the combat test audit.

## TR-5: pooled foam mass tipped by stone becomes stone (emergent)

- **Probe:** `SweepTerrainProbe_PooledFoamMassTippedByStoneBecomesStone`. 8 stone blocks for 3.82 meter units, against 32 when painted directly (code defaults).
- **Cause:** `MassBucket` stores Amount and Wave only, not the material. The commit uses the type of whichever deposit tips the bucket (`TileMassField.cs:75-82` comments say type and owner are not stored on the bucket).
- **Note:** design question, not a bug.

## TR-6: contested cell goes to P0 (emergent P0/P1 asymmetry)

- **Probe:** `SweepTerrainProbe_ContestedCellGoesToPlayerZero`. Both players request the same cell in the same frame. With and without swapping which side each stands on, the owner is P0. P0 pays (47.20 left); P1 pays nothing (48.00).
- **Cause:** `Simulation.Step` updates P0 before secondaries. Deterministic, so not a desync, but players are not symmetric. Low; design question.

## TR-9: material_strengths.json header contradicts its values (doc)

- **The contradictions:**
  - The header says Stone MaxHP 2.0, Dirt 1.0, Sand 0.5. The values are 12 / 6 / 1.5.
  - It says costs were "DIVIDED by 2.116", but Stone is still 4.0, the code-default value.
  - It says "stone ~8.5 tiles/sec"; at the move meter's refill rate (`MoveRefill`), 4.0 per tile does not give that.
- **Related staleness:** `World/MAP.md` says TileType has 6 values and ChunkMap is 1079 lines (it is ~2550). It also says MaterialStrengths load "keeps current table", but `Load` merges onto `Defaults()`.
- **Fix needed:** documentation only, no code bug.

---

## Negative results (checked, clean)

- **ChunkMap edit fuzz** (`SweepTerrainFuzzTests`, 40 seeds × 2500 ops):
  - Ops covered: strokes, paint strokes, requests, place, spike, deposit, damage, break, harvest, charge, spike hits, force sprout, and ticks.
  - Coverage reached: up to 32 growing / 33 pending sprouts, 36 spikes, 28 foam, 290 owned cells, 287 mass buckets.
  - Results: no orphaned per-tile state; `TerrainHash` equals a recompute; deterministic; Restore after 1–40 wrong ops is byte-exact; replay matches the straight run.
  - A no-op Restore does not change the future, so the suspicion about the non-snapshotted `_ghostsDirty` flag did not reproduce.
- **Two-player build fuzz on a real Simulation** (`SweepTerrainSimFuzzTests`, 14 seeds × 2400 frames):
  - Inputs: paint, flick, charge-erupt, place drags, TNT, peel, block charge, number row incl. spikes, F bar swap, walking/jumping/crouching, and LMB clicks for hitstop.
  - Per-frame checks: no orphans, meters in range, no body buried ≥30 frames.
  - Cross-run checks: fresh-sim determinism, and Snapshot → 1–12 frames of wrong input → Restore → replay checked against the straight run on every frame (Checksum + full terrain DeepState).
  - All pass.
- **Build-into-body entombment search** (`SweepTerrainEntombTests`, 300 cases): foreign builds around a standing or crouched body, with pits and staggered timing. There were 0 burials, because sprouts are crushed or the body is pushed (`PhysicsWorld.ResolveChunkCollisions` → `CrushOverlappingSprouts`). FZ-7 did not reproduce through direct requests.
- **Dictionary iteration order:** every tick loop over sparse tables (foam, rot, blight, thorn rot, crystal waves, fluids, mass) either sorts or collects first. No order leaks found.
- **Level files:** every `Levels/*.txt` is 16x16 and uses only `. X R H O D`. The only issue is `O`, which is FZ-6 (already known).
- **Negative coordinates and seams:** `>>4` / `&15` and `Floor` in `WorldToGlobalCell` are correct, and the fuzz arena straddles both axes' seams at negative coordinates.

## Not covered

- Plants, thorns and the block eater as actors (another agent's parcel). They were only checked as orphaned-state tables in the fuzz.
- Crystal-wave avalanche gameplay beyond `TryRequestCrystal` through the fuzz.
- Lava and water flow interactions with building.
- Real `Simulation` respawn and death while mid-gesture. The sim fuzz has hits but no deaths (5 HP).
- Network sessions (`Net/`). Rollback was checked through `Simulation.Snapshot` / `Restore` only.
- Web (KNI) build behaviour.
- Peel `DominantType` tie-break: a 1 stone + 1 own foam peel throws 2 stone. Noted from code (`PullPointEntity.DominantType`, ties go to the lowest enum), no test written.
- TNT spends its base cost even when cancelled at startup (`ExplosiveActions.cs`). Looks intended; not tested.

## Could not verify

- TR-1 reachability from player input in a real match.
- FZ-7 (entombment): not minimised. My search could not reproduce it with direct requests.
- Whether fixing TR-7 alone removes TR-8.
- TR-4/TR-5 numbers under shipped tuning. I measured them at code defaults only; the shipped costs are quoted, and the qualitative result is unchanged.
