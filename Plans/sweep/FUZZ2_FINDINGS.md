# Invariant fuzz, round 2: findings (sweep, 2026-12-18)

This round extends the pilot (`FUZZ_FINDINGS.md`, FZ-1..FZ-9). The pilot's harness, tests
and repros are unchanged. No game source was changed. Branch `worktree-agent-a0d7d4479bfea2e39`.

## The harness

| File | What |
|---|---|
| `MTile.Tests/Sweep/SweepFuzz2Harness.cs` | `Spec` (stage, extra players, shipped game config, custom terrain); drivers; macro library `M`; the N-player recorder and checker; coverage |
| `SweepFuzz2Graph.cs` | Reflection walker over every instance field reachable from the sim. It produces a field-level deep hash and a path-by-path diff |
| `SweepFuzz2Shrink.cs` | Script codec (`Encode`/`Decode`) and a delta-debugging shrinker |
| `SweepFuzz2Tests.cs` | Invariants, coverage table, determinism (wire codec + snapshot/restore every frame), field-level rollback oracle, FZ-4 stage-edge enumeration |
| `SweepFuzz2MetamorphicTests.cs` | Left/right mirror (flat arena and an asymmetric map), P0/P1 index swap, swap+mirror on a symmetric map |
| `SweepFuzz2ShrinkTests.cs` | Codec round trip (always runs); shrinks (env-gated) |
| `SweepFuzz2Repros.cs` | One stand-alone failing test per finding |
| `SweepFuzz2Scratch.cs` | Investigation probes behind the findings. Gated by `SWEEP_FUZZ2_SCRATCH=1` |

The shrinker's steps, in order:

1. Cut the script just after the violation trips.
2. Binary-search the shortest prefix.
3. Neutralise whole players.
4. ddmin-neutralise chunks of frames.
5. Smooth the cursor.
6. Trim.

The bar for a reduction is the same violation kind on the same player within `slack` frames.

### Drivers

Each player gets one driver. The personalities are:

- `rusher`, `builder`, `planter`, `turtle`, `runner` and `combo` are macro schedulers with per-style weights.
- `far` and `farleft` walk one way on endless stages.
- `uniform` is the pilot's generator.
- `bot:<Name>[+]` wraps a `BotRoster` bot; `+` turns on planting for Apex and Vanguard.
- `idle` sends no input.

The macros cover:

- Every combat gesture: slash string, stab, circle pulse, charge plus burst, guard (with a reactive guard and retaliate tap), grab, dash, dash slash, crouch slash, and six air variants.
- Movement: walk, jump spam, climb, drop, crouch, wall jump, dig.
- Every block-bar material (Num1-5), with paint, place, eruption and crystal wave (Spike + swipe-out), peel and TNT.
- Every seed (F, Num1-5, crouched RMB channel). Planting is verified by counting plants, patches and infections before and after.

A matrix row looks like `stage[+N extra players][/g = shipped game config]:drvA,drvB`.

### Checks added this round

- **`buried-extent`.** The body polygon's SAT depth into one solid cell stays above 3 px for 30 frames while the centre is free.
- **`buried-living-root`.** A burial in a Living Root cell (F2-6).
- **Plant caps.** `plant-cap`, `siegepod-cap`, `thorn-cap` and `eater-cap`, taken from `PlantTuning` / `ThornPatches` / `BlockEaterInfection`.
- **Entity tracking by `EntityId`.** Teleport and fall checks follow the same entity, not the list slot.
- **Death channel.** `DeathChannel` names what killed a `dead-after-step` player (spike cooldown, crystal).
- **N players.** All of the above run for 3 and 4 players, including a stage-driven dummy.
- **Field-level rollback oracle.** Two sims run in lockstep; one takes random Snapshot → wrong inputs → Restore rollbacks. Every frame compares `Checksum()` and the walker's hash of the whole object graph.
  - A field-only divergence is printed path by path.
  - Fields documented as per-frame scratch or render-only are excluded with citations (`SweepFuzz2Graph.ExcludeFields`):
    - `EnvironmentContext`, `CorrectorScratch` and the corridor scratch;
    - `RecoveryAction._bid` and the `_hitShape` cache;
    - the movement states' animation hooks `_progress` / `_gripCorner` / `_hasGrip` / `_inward`.
- **Wire codec and snapshot every frame.** Every recorded input goes through `PlayerInput` serialization. A third sim also does `Snapshot`+`Restore` on every frame. All three must match on every frame.

### Running it

- **Default run.** `FullyQualifiedName~SweepFuzz2&FullyQualifiedName!~Zzz` takes about 3 minutes, the bulk being two 45-second tests (determinism and rollback). The `sweep` group in `scripts/test-group.py` picks it up.
- **Heavier runs:**
  - `SWEEP_FUZZ_SEEDS`, `SWEEP_FUZZ_FRAMES`;
  - `SWEEP_FUZZ2_MATRIX` (or `lobby` with `SWEEP_FUZZ2_PAIRS`);
  - `SWEEP_FUZZ2_GRAPH` (rollback runs), `SWEEP_FUZZ2_DETMODES`;
  - `SWEEP_FUZZ2_MFRAMES` / `_MSEEDS` / `_MIRROR_STRICT`;
  - `SWEEP_FUZZ2_DEFAULTCFG=1` (code-default tuning; the default is shipped configs);
  - `SWEEP_FUZZ2_SHRINK="stage|drvA,drvB|seed|frames|kind|P1"`.
- **What failing means.** Only new kinds fail the invariant test. The pilot's filed kinds, `buried-living-root` and spawn-time burials are printed but pass.

### Volume this round

About 1 M simulated frames, summed over:

- shipped configs: 48 runs (4 lobby stages × 6 personality pairs × 2 seeds × 3000 frames) plus 83 runs (8 stages × 5 pairs × 2 seeds + 3, × 3000 frames);
- code defaults: 96 runs (all 12 lobby stages × 4 pairs × 2 seeds × 3000 frames);
- 22 rollback-oracle runs (12 at 1500 frames, 4 endless far-walks at 3000, 6 at 1200);
- 8 determinism runs at 2500 frames;
- the metamorphic and probe runs.

## Findings

| ID | Title | Class | Severity | Repro |
|---|---|---|---|---|
| F2-6 | Living Root regrowth closes over a player and entombs it for good (the cause of FZ-7) | bug (two paths disagree) | high on bird_cliff (lobby) | `SweepFuzz2Repro_Fz7BirdCliffEntombedShrunk` |
| F2-2 | Training: the lobby's second player falls forever off the plateau, no respawn (FZ-4 on a lobby stage) | bug | medium | `SweepFuzz2Repro_TrainingSecondPlayerFallsForever` |
| F2-1 | Training dummy's home is inside the plateau rock (16 px-tile numbers in an 11 px world) | bug | medium | `SweepFuzz2Repro_TrainingDummyHomeIsInsideThePlateau` |
| F2-9 | Gauntlet: 4 enemies and a floating ball spawn past the end of the terrain and fall forever; another ball sinks through the floor (16 px placements, like FZ-1) | bug | medium (lobby stage) | `SweepFuzz2Repro_GauntletEnemiesSpawnBeyondTheTerrain` |
| F2-3 | `TileMassField.Deposit` creates and destroys mass: re-entrant cascade on a stale bucket | bug (conservation) | low to medium | `SweepFuzz2Repro_MassDepositCreatesMass` |
| F2-4 | Building is not mirror-symmetric (fixed N/E/S/W spill order, plus F2-3) | invariant violation, possibly by design | low | `SweepFuzz2Repro_PaintStrokeIsNotMirrorSymmetric` |
| F2-5 | Walking toward a ledge is not mirror-symmetric (locomotion/corrector) | invariant violation (movement; document only) | low | `SweepFuzz2Repro_WalkTowardALedgeIsNotMirrorSymmetric` |
| F2-7 | FZ-3's other dead-after-step hits are all the spike channel | trace of a filed bug | (FZ-3) | sweep (`dead-after-step ... channel spike-cooldown`) |
| F2-8 | FZ-4 enumeration: which stages have no void line and no walls | enumeration for a filed bug | (FZ-4) | `SweepFuzz2_StageEdges_Fz4Enumeration` |

### Negative results (checked, nothing found)

- **P0/P1 index symmetry is exact.**
  - A and B run the same terrain and spawns with the player indices swapped, so B is P2-first (update order, faction, team, hit-id order).
  - They match bit for bit for 900 frames: 4 personality pairs × flat and asymmetric maps.
  - Test: `SweepFuzz2_Metamorphic_SwapIndicesGivesSwappedState`, which asserts.
- **Rollback is clean to the field.**
  - No `Checksum` divergence after rollbacks anywhere.
  - No field-only divergence either, once the documented scratch/render fields are excluded.
  - Runs covered: 12 stages incl. 4-player duel_plain, bots and planting; 4 far-walks of 3000 frames on endless stages (adventure, forest, garden, forest_lake) with rollbacks during terrain streaming.
  - Every excluded field was confirmed as documented scratch or render-only before excluding it (the citations are in `SweepFuzz2Graph.cs`).
  - One render-side consequence: a rollback inside `WallJumpingState` / a climb / a ledge hang zeroes `_inward` / `_progress` / `_gripCorner` (`ResetTransient`). After a rollback the clip can switch from the inward wall-jump clip to the plain one, or lose its hand grip target for a frame. It is cosmetic and listed as emergent, not as a bug.
- **Determinism holds** under the wire codec and under snapshot+restore on every frame. Runs: 8 stages, 2500 frames, shipped configs (incl. 4 players, bots, planting, endless far-walk).
- **No new invariant kinds**, beyond F2-6 (and F2-9, through the filed entity-fall kind), in about 230 fuzz runs on every lobby stage under shipped and code-default configs. The kinds checked: exception, NaN, HP range and regen, meters, mass-field sanity, facing, teleport, plant caps, entity tracking, liveness.

---

### F2-6: Living Root regrowth entombs the player (the real cause of FZ-7)

- **Class / severity:** bug, two code paths disagree. High on bird_cliff, a lobby stage ("Hold a narrow cliff against diving birds"): the run is soft-locked with the player frozen inside the cliff.
- **Repro:** `SweepFuzz2Repro_Fz7BirdCliffEntombedShrunk`, shipped configs.
  - The shrinker reduced the pilot's 1529-frame uniform-random replay (bird_cliff seed 2) to 9 non-neutral input frames, embedded in the test as an encoded script.
  - P1 idles 1450 frames, grabs at f1450, starts a crouched LMB wind-up at f1472-1475, and at f1485-1486 releases it into a jump + RMB `BurstAction`.
  - The burst breaks a 5 × 3 pocket of dirt under its feet (f1494-1500).
  - P1 falls into it and crouches at cell (71,45) by f1531.
  - The cells regrow one per frame from f1530, top row first. (71,45) turns Solid at f1536 with P1's centre in it.
  - P1 then sits at (786.7, 498.3), velocity 0, `FallingState`, for good (`buried-living-root` trips at f1565).
  - The fuzz found it independently a second time: `bird_cliff/seed2[builder]` f2065, cell (71,48), shipped configs.
- **Observed vs expected:**
  - Observed: a committed tile regrows into the cell the player's body occupies, and nothing ever frees the body.
  - Expected: regrowth into an occupied cell waits, or yields to the body, the way a growing sprout does.
- **Grounding (c):**
  - The sprout path's rule is that "a block that grew into the body is the thing that has no right to be there, so it loses" (`Physics/PhysicsWorld.cs:107-112`; the player side is at `Character/PlayerCharacter.cs:868`).
  - `Simulation.FindSafeRespawn` exists so that "a player can never respawn embedded inside blocks built or regenerated over spawn" (`Simulation.cs:123-125`). That shows regeneration over a body is a known hazard.
  - Living Root regrowth bypasses the sprout path:
    - `LivingRootOverlay.Tick` (`World/LivingRootOverlay.cs:140-143`) calls `ChunkMap.RestoreLivingRootCell` (`World/ChunkMap.cs:1397-1404`).
    - That function `WriteTile(..., TileState.Solid, ...)` directly, with no occupancy test.
    - The crush escape deliberately spares committed tiles (`PhysicsWorld.cs:110-112`).
- **Cause:** the occupancy test is missing in `LivingRootOverlay.Tick` / `RestoreLivingRootCell`. The 36-frame regen delay (`LivingRootOverlay.cs:28`, "fast enough to make tunneling through living-root ground impossible") is shorter than a dig-fall-crouch.
- **Confidence:** high.
- **Refutation attempts:**
  - Re-ran the pilot's original replay with `LivingRoots.DefaultRegenFrames = 100000`: no burial, P1 ends standing at (797.5, 487.4). With the shipped 36 frames it buries at f1559. So the pilot's own seed is this same mechanism.
  - The pilot's hypothesis ("entombed by its own leftover build mass", FZ-7) is refuted: the trace shows no `TileMassField` bucket and no sprout-graph node at those cells. The cells go Empty → Solid directly.
  - Checked that the Burst is a legal, ordinary input (wind-up + RMB).
  - Checked that the body is not merely slow to escape: it stays buried for 400+ frames with velocity 0.

### F2-2: training's second player falls forever (FZ-4 on a lobby stage)

- **Class / severity:** bug; medium. Training is a lobby stage, and the shipped `configs/game_config.json:47` has `SpawnSecondPlayer: true`. The offline second player (the bot opponent) can therefore leave the plateau and never come back.
- **Repro:** `SweepFuzz2Repro_TrainingSecondPlayerFallsForever`, shipped game config. P2 holds Right with jump on `f%30<12` for 300 frames, then idles 600. P2 ends at y ≈ 7810 (velocity 912 px/s) with 0 respawns. The fuzz hit it in default runs: `training/gamecfg seed 1 f875`, `seed 2 f399`.
- **Observed vs expected:** observed, an endless fall with no respawn. Expected, either a kill plane or the ticker's void respawn.
- **Grounding (a) and (b):**
  - No soft-lock (a).
  - The training ticker's own comment: "The void has no floor — give the primary player a respawn too" (`Stage.cs:635-638`). It respawns `g.Player` and the dummy, but not the config's second player.
  - The stage has no `VoidY`.
- **Cause:** `PopulateTraining` (`Stage.cs:602-640`) predates `SpawnSecondPlayer`. Its void check covers `g.Player` only, and `Simulation` adds a config P2 to non-solo stages (`Simulation.cs:554`).
- **Confidence:** high.
- **Refutation:** checked that the fall is not a respawn delay (600 idle frames, 0 respawn events, y keeps growing). Checked that walking alone does not reproduce it (P2 stops at the plateau edge); a jump off the edge does.

### F2-1: the training dummy's home is inside the plateau

- **Class / severity:** bug; medium. The drill dummy spends its first 39 frames in rock. Its auto-reset (displaced over 150 px or dead) sends it back into the rock each time.
- **Repro:** `SweepFuzz2Repro_TrainingDummyHomeIsInsideThePlateau`, code defaults. The dummy has its centre in solid for 39 consecutive frames, then pops out to (-41.7, 57.6).
- **Grounding (b) and (c):** `Stage.cs:604-606` says "Plateau ... top at tile y = 6 (world y = 96). Dummy home is the plateau center, body resting on the floor", with `home = (8, 75)`.
  - World y 96 is 6 × 16, a 16 px tile.
  - With `Chunk.TileSize` 11 the plateau top is y 66, so y 75 is row 6, solid rock.
  - The same function computes `floorTopY = 6 * Chunk.TileSize` (`Stage.cs:615`) correctly. The comment and the constant disagree with the code three lines below.
- **Cause:** a hard-coded home from the 16 px era. `VoidY = 320` (`Stage.cs:608`) has the same origin; it still works, just later.
- **Confidence:** high.
- **Refutation:** checked that the dummy is the stage-driven secondary (the last player; P3 when the config P2 exists) and that the burial is not the excused first-40-frames spawn window of a player-controlled body. It recurs on every auto-reset.

### F2-9: gauntlet enemies spawn beyond the end of the terrain

- **Class / severity:** bug, code against its own data; medium. Gauntlet is a lobby stage ("Eight rooms of enemies"). Its whole final chamber and the tunnel's floor crawler are gone within 2 seconds, with no input.
- **Repro:** `SweepFuzz2Repro_GauntletEnemiesSpawnBeyondTheTerrain`, code defaults, 240 neutral frames.
  - These fall out of the world: the Latcher at (1700, 122), the Pouncer at (1860, 121), the Latcher at (1930, 122) and the Bastion at (1990, 98). They are past y 1900 and still falling.
  - The floating "ammo" ball at (1850, 150) also falls out.
  - The ball at (300, 150) is spawned inside the floor (FloorTop is 132 at 11 px). It sinks to y 1590 (the FZ-2 mechanism).
  - The fuzz saw the same falls in every gauntlet run (`entity-fell-out-of-world` Pouncer/Latcher at f277/f309, identical across seeds and personalities).
- **Grounding (b) and (c):**
  - `Stage.cs:333` says "eight authored chunks (world x 0..2048)", and `PopulateGauntlet` (`Stage.cs:885-925`) places every enemy in absolute pixels.
  - Its comments ("top surface tile y 8 → 128", "FloorTop ... // 192") are 16 px-tile numbers.
  - With `Chunk.TileSize` 11 (`World/Chunk.cs:8`, "was 16") the eight chunks end at x 1408.
  - `Levels/gauntlet.json`'s note says "Beyond the authored columns they hit bedrock instead of falling into a void with no floor and no respawn". The `x > 127` bedrock rule only covers the chunks the level generates, so x ≥ ~1584 is a void.
- **Cause:** the same pre-tile-size-change pixel constants as FZ-1 (the gauntlet player spawn) and F2-1 (the training dummy).
- **Confidence:** high.
- **Refutation:**
  - Confirmed the enemies fall with no player input, so nothing pushed them.
  - Confirmed the dump at x 1700 is empty from the sky to the bottom.
  - The Latcher at 1560 and the enemies at x ≤ 1400 do stay in the level.

### F2-3: `TileMassField.Deposit` does not conserve mass

- **Class / severity:** bug against the field's stated semantics; low to medium. Building yield (tiles per unit of meter spent) is erratic. In practice the yield never exceeded the mass paid, so this is not a free-block exploit.
- **Repro:** `SweepFuzz2Repro_MassDepositCreatesMass`, a pure `ChunkMap` test with no sim and no configs.
  - On a flat floor, `Deposit(-6, y, amount, Dirt)` 3 or more rows above the floor gives:
    - 4 units → 5.75 pooled (+1.75);
    - 7 units → 9.00 (+2.0);
    - 7 units at 3 rows → 1 tile + 8.25 pooled (+2.25).
  - Losses also occur closer to the floor: 4 units at 2 rows → 1 tile + 2.25 (−0.75); 10 units at 1 row → 4 tiles + 5.25 (−0.75).
- **Grounding (b):**
  - The header calls the field "a bucket brigade" that hands "a full unit onward and keeps the remainder".
  - It calls `Threshold` "the mass→tiles exchange rate", with a budget number meaning "the same thing in both paths" (`World/TileMassField.cs:15-22, 43-45`).
  - The only sanctioned sinks are `Decay` and `MaxSpillDepth` ("dies out via MaxSpillDepth if there is none"). Neither can add mass.
- **Cause:** `DepositAt` re-enters itself on a cell whose frame is still live.
  1. The running total is held in the local `cur` (`:122`) while `Spill` (`:153`, `:161`) cascades back into the same key at depth+1.
  2. The inner frame reads the stored bucket (`:96`), which the outer frame has already counted into `cur`, so that amount is spent twice.
  3. The inner frame's write is then overwritten by the outer frame's `_mass[key] = cur` (`:166`), so the inner contribution is lost.
  Which of the two wins depends on the geometry, so the result is both creation and loss.
- **Confidence:** high for the arithmetic. The cause is read from the code and fits every number, but it has not been tested with a fix (no source changes).
- **Refutation:** decay ruled out (no `Tick` between deposit and measure). Waves ruled out (untagged deposit). Checked that the mid-air case is not the "free but unsupported → pass a unit on" rule alone: that rule moves mass, it does not add it.

### F2-4: building is not mirror-symmetric

- **Class / severity:** universal-invariant violation (left/right mirror), possibly accepted by design; low.
- **Repro:** `SweepFuzz2Repro_PaintStrokeIsNotMirrorSymmetric`, code defaults. The player stands still on a flat floor, and the stroke is the only input, mirrored on mirrored terrain.
  - In the repro, a stone stroke along the floor across x = 0 builds (-1,-1) Empty vs mirror (0,-1) Solid.
  - In the wider probe (`SweepFuzz2Scratch_PaintMirror`), 17 of 40 random strokes built different shapes or left different pooled mass (10.56 vs 6.55). A foam stroke differed in 7 cells, and the player ended at y -53 vs -80. A spike stroke differed in 2 spike cells.
- **Grounding (a):** the mirror invariant.
- **Cause:**
  - The cascade's face order is fixed N, E, S, W (`World/TileMassField.cs:177-180`; "Face order is fixed (N/E/S/W) so the cascade is deterministic", `:39`).
  - The cascade is depth-first with threshold crossings, so East-first does not mirror to West-first.
  - F2-3's stale-bucket re-entry makes the outcome order-sensitive.
- **Design question:** the fixed order is stated as a determinism choice, not a symmetry one. Symmetric results would need order-independent shares (compute all four, then apply). It is the user's call whether mirror symmetry of building matters.
- **Confidence:** high that it is asymmetric; medium on how much of it F2-3 causes.
- **Refutation:**
  - Built the terrain as an exact mirror (64-wide map at origin -32, so tile gtx ↔ -1-gtx is world X ↔ -X).
  - Mirrored the cursor in world space.
  - Ruled out the body: the player does not move, and idle/jump are mirror-exact.

### F2-5: walking toward a ledge is not mirror-symmetric (movement; document only)

- **Class / severity:** universal-invariant violation (mirror); low. The end positions converge (both settle at ±93.54, 1.80). The difference is transient trajectory and timing near ledges. Per the brief this is documented, not fixed.
- **Repro:** `SweepFuzz2Repro_WalkTowardALedgeIsNotMirrorSymmetric`, code defaults. The player holds Right for 60 frames on the asymmetric map, and holds Left on its mirror.
  - From x -132 (the pit's left lip), the two diverge on frame 0: velocity (22.9, 45.7) vs mirrored (31.1, 35.4).
  - From x -137.5 and -150 they also diverge (on frame 0 and frame 12).
  - From x -200.3, away from the ledge, the walk is mirror-exact for 200 frames.
- **Grounding (a):** the mirror invariant.
- **Cause:** not pinned. The divergence is identical with a bit-exact symmetric body polygon, so it is code asymmetry, not float noise in the hexagon (which is slightly asymmetric: top vertex x = -2.5e-7, sides ±5.04027). The prime suspect is the lattice planner's scan-order tie-break, `LatticePathPlanner.SnapSeed`, "Ties break on scan order (deterministic)", which scans dx -2..2. On flat ground, mirror runs also drift by about 1e-3 px within roughly 20 frames once combat starts.
- **Confidence:** high that it is asymmetric; low on the cause.
- **Refutation:**
  - Fixed a ragged-row bug in my own mirrored map that had produced a false frame-0 divergence.
  - Swapped in the symmetric polygon.
  - Checked that idle and jump on the same map are mirror-exact.

### F2-7: FZ-3's other `dead-after-step` hits are all the spike channel

Every `dead-after-step` in this round, 26 in all (island, garden, adventure, arena, forest and others; shipped and code-default configs; builder, planter, bot and turtle runs), names `channel spike-cooldown` in the frame it happens. That is `Simulation._spikes.Cooldowns` holding the dead player's id. There was no crystal or other channel. This is the pilot's FZ-3 cause (spikes apply damage after the respawn/dead sweep in `Simulation.Step`). It is not a new bug.

### F2-8: FZ-4 enumeration

From `SweepFuzz2_StageEdges_Fz4Enumeration`: a flood fill from each spawn through open cells. A second pass digs through every tile except `TileTypes.IsUnbreakableWall`, which covers Hardened and Root.

| Stage group | Stages | Result |
|---|---|---|
| Lobby, endless (streaming) | adventure, forest, garden | no edge exists |
| Lobby, closed | arena, depths, duel_hall, gauntlet, prism | nothing reachable without digging |
| Lobby, top open only | duel_plain | digging also opens left and right |
| Lobby, open but with `VoidY` | bird_cliff, island | safe |
| Lobby, open on all sides, no `VoidY` | training | only its ticker respawns, and that covers P1 and the dummy only (F2-2) |
| Lobby, open to all edges by digging | arena, gauntlet, prism | the fuzz fell out this way, an FZ-4 soft-lock on lobby stages: gauntlet seed 2 [combo v uniform] f1576, P2 at y 2592 (shipped); gauntlet seed 1 [uniform v bot:Bulldog] f2000, P1 (code defaults); arena seed 2 [uniform v bot:Bulldog] f2540 and f2572, both players at y > 1352 (code defaults) |
| Sealed even with digging | depths, duel_hall, tutorial | |
| Non-lobby, open left/right, no `VoidY` | corridor, fighters, flat, plain, sandbox, start, plant_show_rot | |
| Other endless | desert, tundra, wasteland, spires, forest_lake, menu | |

## Emergent / design questions

- **Animation hooks are zeroed by a rollback.** `ResetTransient` zeroes `_inward`, `_progress` and `_gripCorner`. After a rollback mid-wall-jump, mid-climb or mid-hang, the clip can change for the rest of the state (the inward wall-jump becomes the plain one). Render-only.
- **Most seed attempts find no legal cell.**
  - Counts are tried / legal / planted: Spitter 111/36/15, Snapper 109/31/21, Thorns 102/34/16, SiegePod 101/26/13, BlockEater 96/8/5.
  - BlockEater needs enemy-owned blocks, so it is the rarest.
  - Planted < legal is the cap and the channel being interrupted. That is expected, not a bug.
- **Training's PracticeBall can be knocked off the plateau and fall forever** (y 480 000 at f3184, training seed 2 [uniform v bot:Bulldog], code defaults). The drill loses its ball: it "reappears at its spawn point" only after a tile contact (`Stage.cs:611-614`). This is the pilot's FZ-8, now on a lobby stage.
- **ParkourState was never reached**, in about 230 runs that include runner personalities on every lobby stage. Every other movement state was (26/27).

## Coverage (all runs merged)

- **Actions:** 24/24 registered, including GuardRetaliateAction, GrabbedSlash, BurstAction, TntSummonAction, BlockGrabAction and all air variants.
- **Movement states:** 26/27; never ParkourState. Water and trunk states came from forest / forest_lake.
- **Entity kinds:** 23, among them every plant (Spitter, Snapper, SiegePod), Thorns, BlockEater infection, crystal waves, MassBall, LobbedArea, TNT, GrabThrow and PullPoint, plus enemy kinds from the enemy lobby stages.
- **Max size:** 15 live entities, 926 chunks, about 2900 px of x travel.
- **Player counts:** 3 and 4 players (duel_plain+2, garden+1). The training dummy is a stage-driven third player.

## Not covered

- **Some stages.** Co-op-specific stages beyond what the lobby offers. Every non-lobby stage except via the FZ-4 enumeration and the pilot's boot test.
- **Online play.** Real network play: the wire codec was round-tripped in process, but no packet loss or reordering was simulated.
- **Long horizons.** Runs over 3000 frames; matches to a decided winner.
- **ParkourState** (never reached).
- **The KNI/web build.** Float determinism across runtimes is explicitly out of scope per CLAUDE.md.
- **Rollback depth.** The oracle uses 1-11-frame rollbacks; it did not try a rollback longer than the input delay window.
- **Excluded fields.** Fields excluded from the field-level oracle by name (`ExcludeFields`) are not checked anywhere else. A future sim field with one of those names would be invisible to it.

## Could not verify

- **F2-3's cause.** It is read from the code and matches every number, but it was not confirmed by a patched build (source changes are out of scope).
- **F2-5's root cause.** The lattice scan-order tie-break is a suspicion only.
- **How much of F2-4 is F2-3.** That needs F2-3 fixed first.
- **Whether a buried F2-6 player could dig out with an attack.** The repro only shows that neutral input never frees it.
- **Bot strength under shipped configs.** Not measured (not a goal); the bots were used only as input sources.
