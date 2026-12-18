# Sim core, rollback netcode, stages and match flow: findings

Sweep parcel "simcore". Base `bug-sweep` (806e83d). All repros are in `MTile.Tests/Sweep/`, and
all class names start `SweepSim`, `SweepNet` or `SweepStage`:

```
dotnet test MTile.Tests/MTile.Tests.csproj --no-build \
  --filter "(FullyQualifiedName~SweepSim|FullyQualifiedName~SweepNet|FullyQualifiedName~SweepStage)&FullyQualifiedName!~Zzz"
```

The deep-rollback, net and stage tests call `ZzzRosterEval.LoadShippedConfigs()`, so they run
on **shipped tuning**, and they restore the defaults in `Dispose`. The respawn/match tests run on
code defaults. No expectation below depends on a tuned number.

New harnesses:
- `SweepSimDeepDiff.cs`: a reflection deep diff of two object graphs. It covers every
  instance field, including private ones, and compares floats by bit pattern. It pairs shared
  references, so it reports aliasing, and it tags collections that differ only in enumeration order.
- `SweepNetHarness.cs`: an adversarial link (latency, jitter, loss, burst loss, duplication,
  reorder, blackouts, rewrite hook) that runs every packet through the real `InputCodec`. A driver
  runs two `RollbackSession`s with hitch windows and compares them with an offline run.

Classes: **bug** (grounded expectation, failing repro), **emergent** (probably unintended,
reasoned), **design question** (no grounded expectation), **unconfirmed** (code reading only).

| ID | Title | Class | Severity | Repro |
|---|---|---|---|---|
| SC-1 | A NaN in a remote input crashes the receiver (`TerrainJournal` exception out of `RollbackSession`) | bug | high (online) | `SweepNet_NaNCursor_PeersStillMatchTheOfflineRun`, `SweepNet_InputCompare_IsReflexiveForEveryInput` |
| SC-2 | A spike or crystal KO on the match's last frame is never scored: Draw instead of a win | bug | medium | `SweepSimMatch_SpikeKoOnTheLimitFrame_IsScored` |
| SC-3 | `PlayerDeaths` counts secondary deaths; fighter_gauntlet resets the room when P2 dies | bug | medium | `SweepSim_PlayerDeaths_CountsOnlyThePrimary` |
| SC-4 | Endless stages (spires, wasteland) start the config P2 inside the hillside | bug | medium | `SweepStage_EndlessStage_ConfigP2StartsOutsideTheHill` (spires, wasteland red; adventure green) |
| SC-5 | Training dummy home (8,75) is inside the plateau (stale 16 px coordinate) | bug | medium (lobby stage) | `SweepStage_TrainingDummyHome_IsNotInsideThePlateau` |
| SC-6 | A secondary added by `Populate` has no respawn point: it comes back at the origin or at the config P2's start | bug | medium | `SweepStage_TutorialSurface_StageAddedP2RespawnsHome`, `SweepStage_Training_DummyKilledInCombatRespawnsAtItsHome`, `SweepStage_EverySecondaryRespawnsAtItsOwnStart` |
| SC-7 | `Checksum()` is blind to everything except pose, velocity and HP | design question | medium (online) | `SweepNet_Probe_ChecksumBlindSpots` (probe, passes) |
| SC-8 | `MaxAssistRiseSpeed` in movement_config.json is silently ignored (derived property) | bug (config) | low | `SweepSimConfig_EveryShippedKeyIsReadByItsLoader` |
| SC-9 | game_config.json advertises an unregistered stage (`pumpkin_man_downsampled`) | bug (doc/config) | low | `SweepSimConfig_StageNamesAdvertisedInGameConfigAreRegistered` |
| SC-10 | Dictionary enumeration order differs after a restore (Graph `_nodes`, Mass `_mass`, Ownership `_claims`) | emergent (latent) | low | `SweepSim_Probe_RollbackLeakInventory` (probe) |
| SC-11 | Inbox and pending-claim queues grow with the length of a hitch (unbounded during a stall) | emergent | low | `SweepNet_AdversarialLink_PeersMatchTheOfflineRun(hitchA)` prints the maxima |
| SC-12 | Stale or wrong comments on the match and respawn path | doc | info | none |

References to other parcels' IDs, which are confirmed here but not re-reported:
- **CC-8** (non-hit KO keeps the action running) is confirmed for the void channel by
  `SweepSimRespawn_VoidKoMidSlash_RespawnsWithNoActionRunning` (red). P1 respawns still in
  `GroundSlash1`.
- **CC-2** (respawn keeps hitstun): `SweepSimMatch_SpikeKoOnTheLimitFrame_IsScored` also shows the
  spiked P2 respawning into `RecoveryAction`.
- **FZ-1** (spawns inside terrain): `SweepStage_EverySecondaryRespawnsAtItsOwnStart` and the 20 s idle
  probe show the P2 start also embedded on gauntlet/gym/hill/stairs. Both players stay buried
  for the whole 1200 frames there.
- **FZ-3** (spike kill leaves the player dead across the frame): SC-2 is a new consequence of it.
- **FZ-6** (legacy `O` reads as Ore): the entity-in-terrain probe finds spearman, both wardens and the
  prism boss still inside solid 2 s after boot. All of them load `warden.json`/prism files from
  FZ-6's list.

---

### SC-1: a NaN in a remote input crashes the receiver

- **Class / severity:** bug; high for online play. One bad float from the peer throws out of the
  session.
- **Repro:** `SweepNet_NaNCursor_PeersStillMatchTheOfflineRun` uses duel_hall, seed 4, on a clean link.
  P2's `MouseWorldPosition` is NaN on frames 100–299 in alternating 7-frame blocks.
  `SweepNet_InputCompare_IsReflexiveForEveryInput` is the unit-level repro.
- **Observed:** `InvalidOperationException: TerrainJournal rewind to 25 precedes trimmed base 33`,
  thrown from `RollbackSession.ProcessInbox` → `Simulation.Restore` →
  `ChunkMap.RestoreTerrain` (`World/ChunkMap.cs:2299`, `World/TerrainJournal.cs:94`).
  `InputCompare.Equal(x, x)` is false for an input with a NaN cursor.
- **Expected:** an equality used to detect mispredictions must be reflexive (universal
  invariant). Re-delivering an input that is already known must not trigger a rollback. The session
  must never roll back past `ConfirmedFrame` (its own comment at `Net/RollbackSession.cs:176-178`:
  "Frames <= _confirmedThrough … will never be rolled back to again").
- **Cause:** `Net/InputPacket.cs:588`. `InputCompare.Equal` compares `Vector2` with `==`, and
  `NaN != NaN`. Every redundant re-send of a NaN frame (each packet carries a window of inputs)
  therefore counts as a misprediction, even for frames that are already confirmed. The session then
  restores a frame whose snapshot was never re-captured (`RollbackSession.cs:179` skips
  `f <= _confirmedThrough`) and whose terrain journal was already trimmed (`:190-191`).
  `InputCodec` does not validate floats, so the NaN arrives as it was sent.
- **Reachability:** I found no path to a NaN cursor from a normal host. Camera zoom is guarded
  (`SyncCameraZoom` returns on a viewport ≤ 0, and `ComputeVersusView` clamps). It is reachable
  from a buggy or hostile peer, and from any future input field that can go non-finite.
- **Refutation attempts:** the clean-link control (same seed, finite inputs) matches the offline
  run. Field coverage (`SweepNet_EveryInputField_RoundTripsAndIsCompared`) and the 65,536-combination
  codec round trip with extreme floats both pass. Only NaN is non-reflexive.
- **Confidence:** high.

### SC-2: a spike or crystal KO on the last frame is never scored

- **Class / severity:** bug; medium. A match that was won ends as a Draw.
- **Repro:** `SweepSimMatch_SpikeKoOnTheLimitFrame_IsScored`. The rules are (3 KOs, 200 frames), and P1
  already has 2 KOs. Player-team spikes sit under P2, and P2 is at 0.05 HP when the final frame (199)
  steps.
- **Observed:** result Draw, 2–0. P2's HP is −0.20 after the step. It respawns on the next step,
  but the match is already over, so the KO is never counted.
- **Expected:** `Simulation.cs:247-251`: "A KO is credited to the OTHER player whenever P1 or P2
  dies (combat or void)… a win on that same frame stays a win". The spike kill happened inside
  the limit frame's Step.
- **Cause:** `Simulation.Step` checks for KOs and calls `DecideMatch` (`Simulation.cs:761-787`)
  before `_spikes.Apply` (`:810`) and `_crystals.Apply` (`:812`). A spike or crystal death is only
  seen on the next frame (FZ-3). On the limit frame `DecideMatch` has already declared the Draw,
  and the result freezes after that.
- **Refutation attempts:** `SweepSimMatch_LimitFrameControls_AreScored` (green) has two cases.
  The same spike KO one frame earlier gives P1Win 3–0. A void KO on the limit frame also gives
  P1Win, because the void check runs before `DecideMatch`.
- **Confidence:** high.

### SC-3: `PlayerDeaths` counts secondary deaths

- **Class / severity:** bug; medium. In fighter_gauntlet, when the bot P2 dies the room is cleared and
  restarts at fighter 1.
- **Repro:** `SweepSim_PlayerDeaths_CountsOnlyThePrimary` uses fighter_gauntlet with `SpawnSecondPlayer`
  (the shipped game_config.json default: a Veteran bot). After 150 frames FighterSlot0 is in the room.
  P2's HP is set to −1.
- **Observed:** `PlayerDeaths` goes 0 → 1. The fighter is killed and the queue restarts, while P1
  is alive.
- **Expected:** `Simulation.cs:241`: "Times the primary player has died and respawned." The
  tickers are written against that meaning: `Stage.cs:803-805` ("The player died (and has already
  respawned at the start): clear the room"), and BirdCliff's run reset (`Stages/BirdCliffStage.cs:198`).
- **Cause:** `Simulation.cs:782`. The secondary-respawn loop does `_playerDeaths++`.
- **Refutation attempts:** this is not a test artefact. Setting HP below zero is exactly what a
  combat KO leaves behind before the respawn loop. On bird_cliff the event path (`OnPlayerRespawn`
  with index 0) filters correctly, but the ticker's "safety net" (`BirdCliffStage.cs:199`) would
  still reset the run on a P2 death. bird_cliff is Solo, so it has no P2 today.
- **Confidence:** high.

### SC-4: endless stages start the config P2 inside the hillside

- **Class / severity:** bug; medium. P2 is buried for the whole 20 s idle probe on spires and
  wasteland.
- **Repro:** `SweepStage_EndlessStage_ConfigP2StartsOutsideTheHill`. spires and wasteland fail;
  adventure passes because its terrain happens to be flat there.
- **Observed:** spires P1 spawns at (0, −242). The P2 start is (96, −242), inside solid, and it stays
  buried 300+ frames. wasteland is the same at y −33.
- **Expected:** two code paths disagree. `Simulation.cs:540-547` drops P1's spawn onto the
  generator's surface at its X ("rather than leaving it buried in a hillside"). P2 does not get the
  same treatment.
- **Cause:** `Simulation.cs:557`. `_secondSpawn = stage.SecondSpawn ?? (_playerSpawn + offset)`
  reuses P1's surface Y at a different X, without a `gen.SurfaceY` lookup for P2's own column.
- **Confidence:** high.

### SC-5: the training dummy's home is inside the plateau

- **Class / severity:** bug; medium. `training` is a lobby stage.
- **Repro:** `SweepStage_TrainingDummyHome_IsNotInsideThePlateau`.
- **Observed:** the dummy's centre is inside solid tiles for 39 consecutive frames after boot
  (config P2 off). With config P2 on (dummy is P3) it is 336 frames.
- **Expected:** the comment at `Stage.cs:604-605` says "top at tile y = 6 (world y = 96). Dummy home
  is the plateau center, body resting on the floor." With `Chunk.TileSize` = 11, the top is at
  y = 66. The home `(8, 75)` (`Stage.cs:606`) was 21 px above the 16 px floor. It is now 9 px below
  the 11 px floor.
- **Cause:** a stale 16 px literal. The ticker also re-homes the dummy to this point with a raw
  `Respawn` (`Stage.cs:634`), so every reset buries it again.
- **Confidence:** high.

### SC-6: a secondary added by `Populate` has no respawn point

- **Class / severity:** bug; medium.
- **Repro:**
  - `SweepStage_TutorialSurface_StageAddedP2RespawnsHome`: tutorial_surface with config P2 off. The
    stage adds P2, and after a KO it respawns at (0, −8.7), 1329 px from home.
  - `SweepStage_Training_DummyKilledInCombatRespawnsAtItsHome`: training with config P2 on. The dummy
    (secondary 1) is killed by a slash, and the sim respawns it at the config P2's start.
  - `SweepStage_EverySecondaryRespawnsAtItsOwnStart` flags every such stage.
- **Expected:** `Simulation.cs:770-772`: "Otherwise a dead secondary comes back at its own
  start." The tutorial stage relies on this, with a workaround at `Stages/TutorialSurfaceStage.cs:60-63`.
- **Cause:** `_secondSpawn` is a single field, set only on the config-P2 path (`Simulation.cs:557`).
  `AddSecondaryPlayer` does not record a spawn, and the respawn loop uses `_secondSpawn` for every
  secondary (`:781`).
  - Tutorial: the workaround tests `opp.Body.Position == Vector2.Zero`. `FindSafeRespawn` lifts
    the origin, so the exact-equality check never fires.
  - Training: the ticker re-homes only beyond 150 px of drift (`Stage.cs:634`). P2's start is
    closer than that, so the dummy keeps the wrong home.
  - This also explains the pre-existing red `TutorialDuelTests.StageAddedSecondPlayerRespawnsAtItsSpawn`.
- **Training result:** the dummy's home is (16.5, 69.3) once it has settled. After the slash KO,
  the sim respawns it at (−24, 57.3), which is the config P2's start (−24, 45.8): the two bodies
  stack. 60 frames later it is still 42 px from home, inside the ticker's 150 px tolerance, so it
  is never re-homed.
- **Confidence:** high.

### SC-7: `Checksum()` is blind to everything except pose, velocity and HP

- **Class / severity:** design question; medium for online play, because a desync goes undetected
  until it changes position.
- **Repro:** `SweepNet_Probe_ChecksumBlindSpots` (a probe that passes). Four mutations were applied to
  one of two twin sims: P1 `ActiveBlockType`, `_seedBarActive`, P2 `Abilities.Facing`, and
  `Abilities.Meters.Build = 0`. For each one, the deep hash differs from frame 0, and `Checksum()` never
  differs over 600 neutral frames.
- **Grounding:** `Simulation.cs:873-932` folds only body position/velocity, HP, entity ids,
  the hit-id counter, terrain, spike cooldowns and match state. Nothing written says the checksum
  must cover more, so this is a question, not a bug. The cost: a desync in meters, facing, action
  FSM or block selection is reported only once it moves a body, which can be many seconds later,
  far from the cause.
- **Confidence:** high (measurement).

### SC-8: `MaxAssistRiseSpeed` in movement_config.json is silently ignored

- **Class / severity:** bug (config); low.
- **Repro:** `SweepSimConfig_EveryShippedKeyIsReadByItsLoader`.
- **Observed:** `configs/movement_config.json:8` sets `"MaxAssistRiseSpeed": 173`.
  `MovementConfig.MaxAssistRiseSpeed` is a get-only derived property (`Character/Movement/MovementConfig.cs:47-56`),
  so System.Text.Json drops the value. The game uses the derived value (≈208 at default tuning,
  per the comment there).
- **Expected:** every shipped key is read. Otherwise someone tuning that number changes nothing.
- **Other keys:** every other key in all six configs maps to a writable property. Properties the
  shipped files never set are listed in the test output: GameConfig debug flags, and 12
  FighterCostConfig fields. Those use their initialisers and are not findings.
- **Confidence:** high.

### SC-9: game_config.json advertises an unregistered stage

- **Class / severity:** bug (doc/config); low.
- **Repro:** `SweepSimConfig_StageNamesAdvertisedInGameConfigAreRegistered`.
- **Observed:** the comment block above `"Stage"` lists `pumpkin_man_downsampled`, which is not
  registered. `Stages.Get` silently falls back to `start`. The other 27 names resolve.
- **Confidence:** high.

### SC-10: dictionary enumeration order differs after a restore

- **Class / severity:** emergent (latent hazard); low.
- **Repro:** `SweepSim_Probe_RollbackLeakInventory`. The deep diff after restore and replay reports
  "(order)" differences in `ChunkMap.Graph._nodes` (island), `Mass._mass` and `_scratchPrune`
  (island), and `Ownership._claims` (fractured_island). The contents are identical; only the
  insertion order differs.
- **Why it does not bite today:** I checked the consumers. `TileMassField.Tick` handles each key
  independently. Of the `Ownership.Entries` consumers, `BlockRotOverlay` says in a comment that
  order cannot leak, `RootBlight` collects and sorts expiries, and the checksum uses XOR.
  `_nodes` is never enumerated. The deep hash stays identical for 600 frames after the restore on
  all 10 stages tried.
- **Hazard:** the CLAUDE.md determinism rule "same iteration order on restore" is not met. Any new
  consumer that enumerates one of these dictionaries in sim code would desync after a rollback.
- **Confidence:** high that the order differs; low that it matters today.

### SC-11: queues grow with the length of a hitch

- **Class / severity:** emergent; low.
- **Observed:** in the `hitchA` link, peer A is frozen for 120 ticks while B keeps sending. A's
  inbox peaks at about 120 and its pending checksum claims at about 113–118. Both drain after the
  hitch, and the peers converge.
- **Note:** nothing bounds them while a peer is stalled (the `NetSetup` queue is a `ConcurrentQueue`).
  Growth is linear in the stall length, so only a very long hitch (a backgrounded tab, a debugger)
  makes it large. Not a bug by any written rule.

### SC-12: stale or wrong comments

- `Simulation.cs:247-248` says that scoring applies to "a two-player, non-co-op sim". `MatchActive`
  is true with any number of secondaries, and P2 and P3 share a team (`Teams.ForPlayerIndex`).
  Three-player scoring is reachable only on non-duel stages, where rules are not set from the lobby.
- The `MatchRulesSimulationTests` comment "0 would regen back above zero" is wrong: regen is
  gated by `IsAlive`.
- `Stage.cs:604` "world y = 96": see SC-5.

---

## Checked and clean (negative results)

- **Determinism.** Two independent sims with the same inputs have identical object graphs: 0
  deep-diff fields on 10 stages (island, garden, duel_hall, fractured_island, arena, frogs, aspid,
  plant_show, training, bird_cliff).
- **Snapshot completeness.** I snapshotted at frame m, stepped k wrong frames, restored, trimmed and
  replayed, and found no state leak except:
  - render or animation caches (action trails, climb grip/progress, the WallJumping `_inward` tag);
  - corrector per-frame scratch;
  - the terrain journal;
  - SC-10's ordering.

  The 600-frame deep hash after the restore matches the straight run on all 10 stages.
  Regression guard: `SweepSim_RollbackRestoresTheWholeObjectGraph` (10 cases).
- **Statics.**
  - The sim-affecting statics are the config singletons `MovementConfig._current`,
    `ImpactProfiles._current`, `MaterialStrengths` tables and `FighterCosts.Current`. All are
    loaded at boot.
  - The rest are caches keyed on immutable data or debug counters: `CObstacle` memo,
    `ReferencePath._clips`, plant anim caches, `EnemyBlueprint._registry`, `CorrectionSolver`
    profile counters, `LatticePlanner.LastDebug`, `ECS.World._nextStoreId`, and `[ThreadStatic]`
    scratch.
  - Nothing in sim code calls unseeded `Random`, `DateTime` or `Guid`. `Stopwatch` appears only in
    profiling and league tooling.
  - Rematch: `SweepStage_RematchAfterOtherMatches_IsIdenticalToAFreshBoot` (island, garden, arena)
    has an identical deep graph after other matches run in-process, so no static leaks.
- **Adversarial networks.** Peers equal the offline run (checksum and deep hash), with no desync
  and no missed rollback, under all five links:
  - dup+reorder
  - burst loss
  - 3 s blackout
  - 12 s one-way outage (the stall timeout fired twice and recovered)
  - a 120-tick hitch

  The desync guard fires when divergence is injected.
- **InputCodec.** All 65,536 button combinations and extreme floats (±max, ±epsilon, ±0, ±inf)
  round-trip. Every `PlayerInput` field is serialised and compared.
- **Match/respawn.**
  - A grabber KO'd by the void releases its victim within 5 frames.
  - A victim KO'd while held respawns free at its spawn.
  - Primary respawn points are above the void and clear on every registered stage.

## Not covered

- Co-op (depths) respawn beside the checkpoint, and 3+ player matches beyond reading the code.
- Lava and crush KOs on the limit frame. Only spikes were tested. Crystals are inferred from
  the same ordering.
- GameConfig extremes (huge offsets, zero/negative frame limits, KosToWin 0).
- The real transports (`MTile.Rtc`, `mtileRtc.js`). Only `NetSetup` was exercised, through the
  harness link.
- Disconnect and peer-leave handling, and cross-build mismatch.
- The KNI/web build.
- Long matches (> 1,500 frames per net case) and `RollbackSession` past `BufferLen` overrun under
  sustained one-way loss beyond 12 s.

## Could not verify

- Training P2 falling off the plateau. The attempted repro walked right for 4 s and stopped
  standing at x = 211 without reaching an edge, so it was deleted. Whether a training P2 can fall
  forever (FZ-4 class) is unverified.
- Whether NaN can come from a legitimate host path (SC-1). None was found.
- `-0.0` vs `+0.0` in `InputCompare` and prediction. These compare equal, so in theory they
  could mask a codec asymmetry. No difference was observed.
- Whether plant_show plants inside solid cells are rooted by design (debug stage; ignored).
