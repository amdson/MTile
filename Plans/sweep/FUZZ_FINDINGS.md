# Invariant fuzz: findings (sweep pilot, 2026-12-18)

Harness: `MTile.Tests/Sweep/SweepFuzzHarness.cs` (generator, invariant checker, ASCII dump),
`SweepFuzzTests.cs` (the sweep), `SweepFuzzRepros.cs` (one stand-alone failing test per
finding). Base commit `e02f5b8`. No game source was changed.

## How it works

A real `Simulation` built from the registered `Stage` verbatim (only the level path made
absolute), Versus stages under `MatchRules.Duel`, shipped configs loaded with
`ZzzRosterEval.LoadShippedConfigs()` and restored after. Both players get seeded
"structured random" input: a legs channel (idle / walk / walk+jump / jump spam / dash chord /
crouch / climb / mash / approach the foe, held 10-120 frames) and an independent hands channel
(click, 3-tap slash string, stab swipe, traced circle, charge hold, charge + RMB burst, guard
with an optional counter tap, Shift+LMB grab on the foe, Shift+LMB peel on a solid cell, paint,
charged paint with a fast swipe-out release, Shift+RMB place, number row, F, a full seed-plant
routine, RMB-then-LMB TNT, mash). A grabbed player taps LMB to struggle half the time. Aim
sweeps are relative to the body; the gesture position is scaled by a per-seed fake zoom; the
never-transmitted screen `MousePosition` is randomised every frame. After the fuzz frames come
420 frames of neutral input (cursor held still) for the liveness check.

Run: `dotnet test MTile.Tests/MTile.Tests.csproj --filter "FullyQualifiedName~SweepFuzz"`.
Defaults: 2 seeds x 2000 frames x {island, garden, duel_hall, fractured_island}; the
`SweepFuzzTests` class takes ~48 s, the repros ~4 s. Raise with `SWEEP_FUZZ_SEEDS`,
`SWEEP_FUZZ_FRAMES`, `SWEEP_FUZZ_STAGES` (comma list). The findings below came from sweeps
of up to 8 seeds x 4000 frames over 22 stages (about 1.6 M simulated frames in all).

`SweepFuzz` is not a term in `scripts/test-group.py` (outside this parcel's write scope), so
these run only in `full` or by filter.

### Invariants checked every frame (none needs a design call)

| Kind | Rule | Threshold / source |
|---|---|---|
| `exception` | `Step` never throws | |
| `nan-player`, `nan-entity` | positions, velocities, HP finite | |
| `hp-range` | `0 < HP <= MaxHealth` after a step; `dead-after-step` if `HP <= 0` | |
| `hp-heal-rate`, `hp-regen-delay` | HP rises only by regen (0.15/s) and not within 180 frames of the last drop, unless respawned | `PlayerCharacter.HealthRegenPerSecond` / `RegenDelaySeconds` |
| `meters-range` | `BuildMeters` pools in `[0, max]` | `BuildMeters.BuildMax/MoveMax/EruptMax` |
| `mass-field` | every `TileMassField` bucket finite and `>= 0` | |
| `facing` | `Facing` is +1 or -1 | |
| `buried` | a live player's centre is inside a committed Solid cell for 30 frames in a row | 30 frames (0.5 s): a terrain edit or sprout commit can put the centre in a cell for a frame or two |
| `teleport-player` / `-entity` | one-frame displacement over 200 px (player) / 400 px (entity), except respawn frames | 12 000 / 24 000 px/s, far above any launch |
| `fell-out-of-world` (+ entity) | 1000 px below the bottom of the lowest loaded chunk (non-streaming stages) or below `VoidY` | |
| `escaped-*` | any body beyond 200 000 px | |
| `entity-count` | over 400 live entities | |
| `dead-entity-survives-sweep` | an `IsDead` entity still listed after `Step` | the end-of-step sweep |
| `liveness-action` | under neutral input no non-`NullAction` action is held for 300 frames | |
| determinism | same inputs into a fresh sim give the same `Checksum` and a wider `DeepHash` (FSM names, meters, combat flags, block/seed selection, entity kinds, mass field) on every frame; also with every input pushed through `InputCodec` and the screen position scrambled | `SweepFuzz_Determinism_*` |
| rollback | at random frames: `Snapshot`, run 1-11 frames on wrong inputs, `Restore` + `TrimTerrainJournal`, re-run the true inputs; every frame must match | `SweepFuzz_Rollback_*` |
| boot | every registered stage builds and stands 120 neutral frames with no exception, NaN or buried player | `SweepFuzz_EveryStage_*` |

Kinds already filed below (`dead-after-step`, `fell-out-of-world`, the entity fall kinds, a
spawn burial in the first 40 frames) are printed but do not fail the sweep, so it keeps
finding new things. Everything else fails it.

## Findings

| ID | Title | Class | Severity | Repro |
|---|---|---|---|---|
| FZ-6 | 18 legacy level files' air (`O`) now loads as solid Ore; prism boss falls out of the world | bug (regression) | high | `SweepFuzzRepro_LegacyChunkFilesLoadAirAsOre`, `SweepFuzzRepro_PrismBossFallsOutOfTheWorld` |
| FZ-1 | Stage spawns inside terrain: gauntlet (lobby), hill, gym, stairs | bug | high (gauntlet) | `SweepFuzzRepro_StageSpawnInsideTerrain` |
| FZ-5 | Arena turrets spawn inside the ceiling rock and end up outside the room | bug | medium | `SweepFuzzRepro_ArenaTurretsSpawnInsideTheCeiling` |
| FZ-4 | Leaving a bounded stage's loaded area = endless fall, no respawn (soft-lock) | bug | medium | `SweepFuzzRepro_WalkOffTheEdgeOfFightersFallsForever` |
| FZ-7 | A crouching player entombed in intact rock by its own leftover build mass | bug | medium | `SweepFuzzRepro_BirdCliffSeed2_EntombedByOwnBuildMass` |
| FZ-2 | A body that starts inside intact rock sinks through it, then wedges for good | bug (known class) | low on its own | `SweepFuzzRepro_EmbeddedBodyFallsThroughIntactRock` |
| FZ-3 | A spike kill leaves the player dead across the frame boundary | bug (documented trap) | low | `SweepFuzzRepro_SpikeKillLeavesPlayerDeadAfterStep` |
| FZ-8 | Entities that leave the world fall forever with unbounded speed and are never culled | emergent | low | sweep only (`entity-fell-out-of-world`) |
| FZ-9 | Training's void respawn bypasses the sim's respawn path | design question | info | none |

---

### FZ-6: legacy level files' `O` (air) loads as solid Ore

- **Class / severity:** bug, regression; high. It reshapes ten stages, one of them in the lobby.
- **Repro:** `SweepFuzzRepro_LegacyChunkFilesLoadAirAsOre` checks every row written as sixteen
  `O`s in every level's `ChunkFiles`; 18 distinct chunk files fail across the level JSONs that use them.
  `SweepFuzzRepro_PrismBossFallsOutOfTheWorld` shows the worst result: with no input, the
  Prism boss is at y 2488 after 300 frames, past the bottom of the terrain (880).
- **Observed:** `prism_ledge.txt`, `warlord_left/right.txt`, `warden_*.txt`, `start.txt`,
  `course.txt`, `plain_*.txt`, `corridor_p*.txt`, `gym.txt` and `stairs_*.txt` use `O` as the
  air character: 186 of 256 cells in the prism ledge, with `X` as the structure. Since
  `0d31a44` (2026-12-16, "Checkpoint: quick match, ...") `TerrainLoader.TryParseMaterial` maps
  `O` to `TileType.Ore` (`World/TerrainLoader.cs:183`, kept by `4c9e9d7`). Before that, `O`
  fell through to `default: IsSolid = false`. Stages affected: prism (lobby), warlord, frogs,
  quillback, stormcaller (all on the warlord ledges), warden, spearman and pulser (warden.json),
  start, plain, corridor, gym and stairs. The prism boss spawns inside the new ore
  (`PrismSpawn` is in chunk (1,0)) and falls through everything below it.
- **Why it is not a judgment call:** the files were authored with `O` as air. That is the
  convention `World/AsciiTerrain.cs:10` still documents ("'X' = solid tile ... any other
  printable character = empty"), and the test suite's ascii fixtures use it (for example
  `MTile.Tests/Sim/SpikeOverlayTests.cs:28`). The loader change silently altered geometry that
  nobody edited. Either the files or the parser is wrong; the levels as loaded are not the
  levels as authored.
- **Suspected cause:** the material table that `0d31a44` added (`O`=Ore, and lowercase letters
  are now case-insensitive materials too) without migrating the older files.
- **Confidence:** high; the cell check is static.
- **Refutation attempts:** confirmed in git that `O` was air before `0d31a44`. Checked that
  the failing rows are entirely `O`, so they cannot be intended ore veins. Tried with and
  without shipped configs; tuning plays no part in loading.

### FZ-1: stage spawns inside terrain (gauntlet, hill, gym, stairs)

- **Class / severity:** bug; high for gauntlet (in `LobbyStages.All`, "Eight rooms of
  enemies"), low for the dev stages.
- **Repro:** `SweepFuzzRepro_StageSpawnInsideTerrain(stage)`. With no input, P1 ends 120
  frames with its centre in solid rock: gauntlet (40,150) -> (60,366); hill (-400,150) ->
  (-380,366); gym (8,100) -> (27,124); stairs (33,113) -> (39,179). All four are in
  `FallingState` with zero velocity, entombed for good. Fuzz:
  `[buried] gauntlet seed=1 frame=29`.
- **Observed vs expected:** the spawn point is inside the floor; a fresh player should stand on it.
- **Why it is not a judgment call:** `Simulation.FindSafeRespawn` (`Simulation.cs:123-155`)
  states that "a player can never respawn embedded inside blocks". The first spawn skips that
  path: the ctor uses `stage.PlayerSpawn` raw (`Simulation.cs:550`). The gauntlet level comment
  also says every chunk shares a floor at tile rows 12-13, so y 150 (row 13) is in the floor.
- **Suspected cause:** gauntlet and hill spawns were authored for 16 px tiles. The gauntlet
  floor top was 12x16 = 192, so y 150 stood above it; at 11 px it is 132.
  `MTile.Tests/Sim/GauntletStageTests.cs:24` still says `FloorTopY ... // 192`. Gym has the
  same tile-size problem (rule `y >= 8`: floor top 88 < 100) plus FZ-6. Stairs is FZ-6 alone:
  its comment was updated for 11 px, but `stairs_p0.txt`'s air is now ore. Spawns are
  `Stage.cs:313,328,341,437`. `GauntletStageTests.Traversal` stays green only because it
  presses Right + Space from frame 0, which digs the player out before it sinks far.
- **Confidence:** high.
- **Refutation attempts:** reproduced through both the stage ctor and the headless
  `new Simulation(chunks, spawn)` ctor, with code-default and shipped configs. P2 burials on
  spires and wasteland were excluded: `Stage.SecondSpawn` documents that the blind
  `SecondPlayerOffset` can land in rock, and the boot test skips P2 where `SecondSpawn` is null.

### FZ-5: arena turrets spawn inside the ceiling rock, outside the room

- **Class / severity:** bug; medium (lobby stage "arena": "Turrets and stalkers").
- **Repro:** `SweepFuzzRepro_ArenaTurretsSpawnInsideTheCeiling`. Both turrets spawn in solid
  cells, (-160,-140) and (280,-140), and after one second sit at y -186, on top of the roof
  slab, outside the room.
- **Why it is not a judgment call:** `Stage.cs:592-596` says the turrets are "perched up on
  the ceiling corners of the arena" to "snipe across the room". The same comment
  (`Stage.cs:578-580`) gives "walls at world x ~ -192 and 320, ceiling at y ~ -160", which are
  16 px-tile numbers. With `arena.json`'s rules (`y <= -10`, `x <= -12`, `x >= 20`) at 11 px,
  both turret points are inside rock.
- **Emergent knock-on (fuzz, arena seed 5):** a turret on the roof that gets knocked west
  walks off the end of the loaded chunks and falls forever (FZ-8), and players who reach the
  roof can follow it (FZ-4).
- **Confidence:** high.

### FZ-4: leaving a bounded stage's loaded area is an endless fall with no respawn

- **Class / severity:** bug; medium. It is a soft-lock: the player never dies and never
  respawns, so the session has to be restarted.
- **Repro:** `SweepFuzzRepro_WalkOffTheEdgeOfFightersFallsForever`: on `fighters`, hold Left
  for 1.5 s, then idle for 10 s. P1 is at y ~8350, falling at its 913 px/s terminal speed, with
  no P1 respawn. Fuzz: `fell-out-of-world` in fighters seeds 1-3, and in arena seed 5 (P2 at
  frame 2035, after reaching the roof).
- **Observed:** authored stages load only their `Extents` box. Outside it is unloaded and
  reads as empty air. `fighters` (`flat.json`, Extents 3, a floor rule and no walls) spawns P1
  at x -480, 48 px from the west edge at -528. Arena's roof also ends at the loaded edge. With
  `VoidY` unset (`Simulation.cs:91`, infinity) nothing ever kills the faller.
- **Why it is not a judgment call:** the repo states the intent in `Levels/gauntlet.json`:
  "Beyond the authored columns they hit bedrock instead of falling into a void with no floor
  and no respawn". `Stage.VoidY` exists for stages over nothing. A state from which the game
  never returns breaks the liveness invariant.
- **Suspected fix area:** a default kill plane below the loaded extents on non-streaming stages,
  or bedrock rules like gauntlet's. Not traced further.
- **Confidence:** high for fighters (trivial input); medium for how reachable it is on the
  lobby arena (the fuzz needed the roof, see FZ-5).

### FZ-7: a crouching player entombed in intact rock by its own build mass

- **Class / severity:** bug; medium (bird_cliff is a lobby stage; the state is permanent).
- **Repro:** `SweepFuzzRepro_BirdCliffSeed2_EntombedByOwnBuildMass` (shipped configs).
  Recorded fuzz inputs for frames 0-1528, then neutral: P1's centre is in solid rock for 220
  consecutive frames and ends near y 507-630, against a pit floor at about 476.
- **Observed:** P1 has painted dirt around a shallow pit in damaged ground and is crouched in
  it. At frames 1529-1530, leftover `TileMassField` mass commits cells over its head (row 42)
  and into its own cell (71,43). The push-out moves the body down and right into the intact
  cell (72,44). From there it sinks about 14 rows through undamaged rock (the FZ-2 mechanism)
  and stays inside it.
- **Bisection:** neutral input from frame 1500 or 1526 avoids it. Recorded input up to 1528 is
  enough to trigger it. Frames 1526-1527 only hold Down, so the crouch is the deciding input.
  Removing the two DiveBirds at frame 1500 changes nothing.
- **Why it is not a judgment call:** sustained burial in permanent terrain breaks a universal
  invariant. `PhysicsWorld.cs:100-111` says a sprout that grew into a body "is the thing that
  has no right to be there, so it loses". Here the body loses instead, and then sinks.
- **Confidence:** high that it reproduces (deterministic seed replay); medium on the exact
  trigger. I built eight pits by hand with mass deposited above, beside and into a crouched or
  standing body; none entombed it (the crush/eject path handled every one), so the repro stays
  a seed replay.

### FZ-2: a body that starts inside intact rock sinks through it, then wedges

- **Class / severity:** bug in a known class; low on its own, but it turns FZ-1, FZ-6 and FZ-7
  into permanent entombment instead of a recoverable overlap.
- **Repro:** `SweepFuzzRepro_EmbeddedBodyFallsThroughIntactRock`: a player placed 3 rows deep
  in a solid slab sinks 42-49 px through undamaged tiles (`Damage` stays empty), then rests in
  `FallingState` with zero velocity. On the FZ-1 stages it sinks ~216 px (20 rows). The x
  position flips by ~10.6 px every frame while it sinks.
- **Why it is not a judgment call:** solid tiles stop bodies. Nothing breaks, yet the body
  moves through 20 rows of them.
- **Known?** Partly. `PhysicsWorld.cs:100-111` documents the wedge ("settles into a stable
  embedded rest state ... with no damage and no signal"), and `BuriedInIntactTilesTests`
  covers the dive-induced variant (cause: the residual-displacement return). The sinking is
  not described anywhere: `ResolveChunkCollisions` (`PhysicsWorld.cs:17-113`) pushes out of
  the single deepest overlap each iteration, and inside a slab that MTV points into the next
  tile, so the chain walks downward. Entities show the same thing: the Prism boss (FZ-6) falls
  through every row below it.
- **Confidence:** high (static geometry, no input).

### FZ-3: a spike kill leaves the player dead across the frame boundary

- **Class / severity:** bug; low. It is in `Sim/MAP.md:107` as a trap, not tracked in BACKLOG.
- **Repro:** `SweepFuzzRepro_SpikeKillLeavesPlayerDeadAfterStep`: P1 on armed enemy-team
  spikes at 0.1 HP. After the step HP is -0.1475 and deaths are unchanged; one step later it
  respawns. Fuzz: `dead-after-step` in arena seed 7 frame 3845, aspid seed 4 frames 3686 / 3845 /
  4262 (the last during neutral input). The aspid frame-4262 case was traced to spikes; the others share the signature but were not traced one by one.
- **Why it is not a judgment call:** `Simulation.cs:242` promises "a ticker never sees the
  player dead". `Step` respawns at `Simulation.cs:761-786` and then applies spikes and crystals
  at `:810-812`, so a lethal spike tick survives into the next frame. There, the dead player's
  whole `PlayerCharacter.Update` runs (`Simulation.cs:713`; `Update` has no `IsAlive` gate,
  `PlayerCharacter.cs:803`): input, actions, hitboxes. Tickers and `NearestPlayer` also see
  `HP <= 0`, and the KO is counted a frame late.
- **Confidence:** high. The rollback and determinism checks stay green through it, so the
  late KO is at least consistent across peers.

### FZ-8: entities that leave the world fall forever, fast, and are never culled

- **Class:** emergent; low.
- **Evidence:** arena seed 5: a Turret at y 480 000 falling at 15 500 px/s and still speeding
  up. training seed 2: a PracticeBall at y 200 000. Also TntExplosive, Brick, Bullet and LobbedArea on
  fighters and plant_show, and the Prism (FZ-6). Players have a fall-drag terminal speed (~913
  px/s); a Turret has none, and its speed grows by gravity every frame.
- **Why it is only emergent:** no document says entities must be culled out of bounds. It
  wastes AI and physics work, keeps the entities in the checksum and snapshots, and float
  precision on their positions degrades in long sessions.

### FZ-9: training's void respawn bypasses the sim's respawn path (design question)

The `training` ticker (`Stage.cs:636-640`) calls `hero.Respawn(TrainingPlayerSpawn)` itself.
No `OnPlayerKo`/`OnPlayerRespawn` events fire, `PlayerDeaths` is not counted, and
`FindSafeRespawn` is not used. It is intended ("the void has no floor — give the primary
player a respawn too"), but it is a second respawn rule with different side effects. The
harness exempts it (teleport and heal checks) by recognising the spot.

## Checked and clean (negative results)

- **Determinism and rollback:** clean on every run tried. That was 40 runs of 3000+420 frames
  over arena, frogs, plant_show, fighters, aspid, forest_lake, spires, hill, training and start,
  plus the default four PvP stages, with plants, MassBalls, TNT, peel/throw, grabs and enemies
  all live. The `InputCodec` round trip plus a scrambled screen `MousePosition` also changed
  nothing.
- **Never tripped:** exceptions, NaN, `hp-range` (upper), `meters-range`, `mass-field`,
  `facing`, `dead-entity-survives-sweep`, `entity-count` (max 37 live in the broad sweep), and
  `liveness-action` (every run's neutral tail ended in `NullAction`).
- **Regen:** no `hp-heal-rate` or `hp-regen-delay` once training's own respawn (FZ-9) was
  recognised.

## Harness coverage

Union over the broad sweep (15 stages x 4 seeds x 3000 frames):

- **Actions (24/24 registered):** AirHammer, AirSlash1/2, AirTurnSlash, AirWhipKick,
  BlockGrab, BlockPaint, BlockPlace, Burst, CrouchSlash, DashSlash, DownAirSlash, Grab,
  GrabbedSlash, GroundSlash1/2/3, Guard, GuardRetaliate, Null, Pulse, Recovery, Stab,
  TntSummon. `LobbedAreaAction` is not in the registry.
- **Movement states (26):** ArcJump, CoveredJump, Crouched, Dash, DoubleJumping, Dropdown,
  Falling, Grabbed, Jumping, LedgeGrab, LedgeJump, LedgePull, Mantle, RunningJump,
  StairClimb, Standing, Stunned, Swimming, TerrainCarried, Tumble, WallJumping, WallSliding,
  WaterJump, WaterWallSlide, ZTrunkJump, ZTrunkSlide.
- **Entity kinds (27):** includes MassBall, TntExplosive, PullPoint, LobbedArea (peeled
  clods), GrabThrow, PlantSpitter/Snapper/SiegePod, SpitShot, and the stage enemies.
- **Default run (4 PvP stages, 2 seeds):** reaches 22 actions; GuardRetaliate and GrabbedSlash
  need the broad sweep. `SweepFuzz_Coverage_ReachesTheKit` asserts the core seven (slash,
  stab, pulse, guard, paint, place, peel) so a broken generator fails loudly.
- **Gaps:**
  - Never planted: Thorns and BlockEater (no `PlantThorns`/eater entities seen; thorn cells
    were not checked).
  - Not exercised: crystal waves (spike-mode eruption), the 2+ secondary-player path, co-op
    stages, and long matches past `MatchRules.Duel`'s end.
  - Not fuzzed: hot-reloading config mid-match, and the endless stages' far streaming (runs
    stay within a few thousand px of spawn).
  - `GameConfig` is the code default (`SecondPlayerOffsetX` 64), not `configs/game_config.json`
    (96). It only matters on stages without a `SecondSpawn`.
- **Harness limits:**
  - "Buried" tests only the body centre's cell, not polygon depth, so a shallow sustained
    overlap would go unseen.
  - The deep hash covers more than `Checksum` but not `ActionVars` or `ConditionState` in full.
  - Entity teleport and out-of-world checks track by slot index, so a recycled slot resets them.
