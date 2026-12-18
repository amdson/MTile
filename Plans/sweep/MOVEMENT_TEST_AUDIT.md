# Movement + corrector test audit

Base commit `806e83d` (bug-sweep head). This repeats the method of the combat pilot
(`Plans/sweep/COMBAT_TEST_AUDIT.md`) for the `movement` and `corrector` groups of
`scripts/test-group.py`.

**Scope.** Every test class whose class name matches a `movement` or `corrector` term: 65
classes in 65 files, 369 methods. Of those, 366 ran in the groups and 3 are `Zzz*` probes that
the groups exclude. A `[Theory]` counts as one method.

The group filter also matches 105 result rows in 58 other classes. These are listed under
"Incidental matches" below and were not classified. They match on a method name (`...Jump...`)
or on a substring accident (`BotManeuverBetLedgerTests` contains "Ledge"), or they are bot or
animation classes that belong to their own subsystem's audit.

**Method.**
- Five Opus classifiers each read about 3,000 lines of tests in full, with the git history, the
  MAPs, BACKLOG §5 and the Plans. Each wrote one row per method.
- The auditor parsed the five tables and checked that every method in the run had exactly one
  row.
- Before deleting anything, the auditor re-read every high-confidence green row and confirmed
  by grep that each deleted method has no assertion of any kind.
- Colours come from one run of `scripts/test-group.py movement corrector` on `806e83d`:
  **616 passed / 68 failed / 9 skipped (693 rows)**. Of those rows, 584 are in scope, made up of
  437 / 58 / 7 for the in-scope classes.

**Categories.** These are the pilot's seven, plus one:
- **SUSPECT-STALE-ENGINE** means one of two things:
  - the test exercises machinery that no longer drives the game, for example the `qp`/`ref`/`lm`
    fold engines (removed in e71afd1), `ManeuverCorrector.Apply`, `BallisticPredictor.Predict`
    (now debug-overlay-only), the `LatticePlanner` prototype, a non-`"full"`
    `CorrectorScenario`, or the retired impulse-jump formula;
  - or its fixture is pre-tile-size-change pixel geometry. The grid went from 16 to 11 px in
    59ddb62, the body polygon shrank on 2026-09-04, and the 60 fps conversion and the 20%
    slowdown came on 2026-10-19.

**Deletion rules applied.** Deletions are in a separate commit that touches only test files.
- **Deleted:** only high-confidence, currently GREEN rows whose test asserts nothing at all (8
  methods). All 8 are diagnostic traces. None of them can fail, so none guards anything, and
  each one's header calls itself a diagnostic or trace.
- **Not deleted, even at high confidence:**
  - **Every RED or skipped test, in both groups.** The owner's cluster-B pass is pending, so
    every red is treated as held. Each one is classified in the "Red and skipped" table, which
    is the input that pass needs.
  - **`Zzz*` probes.**
  - **High-confidence green STALE-ENGINE and VACUOUS rows whose subject is live, documented
    behaviour that is unexercised only because of a stale 16 px fixture** (9 methods, for
    example `wallLeft = 10 * 16`, or a spawn below the floor or past the platform edge). This
    deliberately departs from the letter of the parcel, for two reasons:
    - Each one is a real regression (GroundChecker beside a wall, hitstun blocks wall cling,
      Dropdown on the platform, the wall-jump repro, the jump-landing crush check) that is
      currently untested. Deleting it would remove the only record of the bug.
    - The fix is usually one literal (`10 * Chunk.TileSize`, `y = k*TileSize - StandRest`).

    They are listed as **rewrite candidates (stale fixture)**. They are the highest-value rows
    in this audit, because each is a green test that proves nothing today.
  - **Pinned numbers.** Those with a legitimate relation are listed as rewrite candidates.
  - **Medium and low confidence rows.** These are flagged only.

## Totals

| Measure | Count |
|---|---|
| Methods in scope | 369 (366 run, 3 `Zzz` not run) |
| Kept, by class | 268: 58 invariant, 173 documented, 37 regression. 16 of these are red or skipped (see below) |
| Suspect | 101: 51 stale-engine, 26 pinned-number, 20 vacuous, 3 assumed-design, 1 snapshot |
| Deleted | **8** (all high-confidence VACUOUS, green, assert-free traces) |
| Rewrite candidates (green) | 25: 16 pinned-number + 9 stale-fixture (8 STALE-ENGINE + 1 VACUOUS) |
| Flagged only (green, medium/low or no clean rewrite) | 30: 19 stale-engine, 8 vacuous, 2 assumed-design, 1 snapshot (16 of them carry a suggested rewrite) |
| Red, held (45 methods) | 22 stale-engine, 9 pinned-number, 9 keep-documented, 4 keep-regression, 1 keep-invariant |
| Skipped, held (6 methods) | 2 stale-engine, 1 pinned-number, 1 assumed-design, 2 keep-documented |
| `Zzz`, out of scope | 3 (all VACUOUS) |

Only 1 snapshot and 3 assumed-design rows turned up. The pilot predicted that judgment calls
would dominate. Here, the dominant defect is fixture rot: tests whose geometry or frame windows
were never converted for the 11 px grid, 60 fps, or the slowdown. Those tests are either red for
reasons unrelated to their rule, or green because they no longer reach the scenario at all.

### Deleted (8)

| file:line | method | why |
|---|---|---|
| `MTile.Tests/Sim/BumpyTunnelSpeedTests.cs:63` | HoldRight_LongBumpyTunnel_Trace | No assert; prints a trace; 16 px comment geometry |
| `MTile.Tests/Sim/BumpyTunnelSpeedTests.cs:110` | CorridorStage_FallStandOnly_HoldRight_Trace | No assert; runs a cut-down fall/stand FSM |
| `MTile.Tests/Sim/BumpyTunnelSpeedTests.cs:173` | GymStage_RedirectTraction_HoldRight_Trace | No assert; runs the non-shipped `CorrectorScenario = "redirect-traction"` |
| `MTile.Tests/Sim/HardLandingReproTests.cs:13` | FastFall_ToFloorContact_ReturnsToHover | No assert; header says "Diagnostic"; the whole file goes |
| `MTile.Tests/Sim/VaultJumpAndLipReproTests.cs:19` | HoldJumpDuringVault_Corridor_Trace | No assert; header says "Diagnostic — no asserts"; the whole file goes |
| `MTile.Tests/Sim/VaultJumpAndLipReproTests.cs:79` | JumpDuringCommittedVault_OpenSky_Trace | No assert; comment geometry is old-grid |
| `MTile.Tests/Sim/VaultJumpAndLipReproTests.cs:120` | WalkOffLedge_TuckDrag_Trace | No assert; subject is the pre-lattice envelope-anchor machinery |
| `MTile.Tests/Sim/SolverRestEquilibriumTests.cs:14` | RestOnFloor_SoftHoverRows_LegServoResponse | No assert. `Plans/CORRECTOR_CONSOLIDATION_PLAN.md:136` says to "convert … or delete" these diagnostics; the whole file goes |

`HoldRight_BumpyCorridor_Trace` stays. It is also assert-free, but
`Plans/MOVEMENT_RESOURCE_MODEL.md:671,866` uses its printed speed as a refactor reference, so it
is flagged at medium confidence.

The deletions orphan no helpers. These references now point at deleted classes, and the
deletion commit does not edit them:
- `Character/MAP.md:111`
- the `Character/Corrector/MAP.md:109-110` test lists
- `Plans/MOVEMENT_NIGHT_PLAN.md:98`
- `Plans/PATH_TRACKER_UNIFICATION_PLAN.md:300`
- `.claude/skills/test-slices/SKILL.md:36`
- the `HardLandingRepro` / `SolverRestEquilibrium` terms in `scripts/test-group.py`, which are
  harmless dead terms

**After the deletion commit (05d8d95):** the groups gave 607 passed / 69 failed / 9 skipped
(685 rows), which is the 8 deleted rows fewer than before. Every remaining test kept its colour
except one: `CorrectorSnapshotTests.CorrectorCost_VaultHeavyCourse_StaysUnderBudget`.
- That test is a wall-clock budget: BACKLOG 5.9, "marginal in Debug".
- It measured 0.97 ms/tick on a machine loaded by about ten concurrent agents, and the run took
  3m38 against the earlier 1m56. It fails the same way when run alone under that load.
- It shares no code with the deleted traces.

## Counts per class

| File | Methods | INV | DOC | REG | PINNED | SNAP | ASSUMED | VACUOUS | STALE | red |
|---|---|---|---|---|---|---|---|---|---|---|
| `Animation/LandingContinuityTests.cs` | 1 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 1 |
| `Sim/AvalancheForecastTests.cs` | 3 | 2 | 0 | 0 | 0 | 0 | 0 | 1 | 0 | 0 |
| `Sim/BallisticPredictorTests.cs` | 5 | 0 | 1 | 0 | 1 | 0 | 0 | 0 | 3 | 0 |
| `Sim/BumpyTunnelSpeedTests.cs` | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 4 | 0 | 0 |
| `Sim/CaveMouthTests.cs` | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 2 | 2 |
| `Sim/CorrectorLedgerTests.cs` | 3 | 1 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/GroundCheckerWallTests.cs` | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 0 |
| `Sim/JumpExitSweepTests.cs` | 3 | 0 | 0 | 1 | 0 | 0 | 0 | 2 | 0 | 1 |
| `Sim/LatticePathPlannerTests.cs` | 14 | 0 | 5 | 0 | 0 | 0 | 0 | 2 | 7 | 4 |
| `Sim/StalactiteFallTests.cs` | 1 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TrunkClimbTests.cs` | 25 | 2 | 23 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TumbleTechTests.cs` | 5 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 4 | 2 |
| `Sim/TwoHighCorridorEntryTests.cs` | 3 | 0 | 0 | 0 | 0 | 0 | 0 | 3 | 0 | 0 |
| `Animation/PhaseAccelTests.cs` | 2 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Animation/PreRunAirborneTests.cs` | 2 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `JumpingStateTests.cs` | 4 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 3 | 1 |
| `Sim/BounceTests.cs` | 6 | 4 | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 1 |
| `Sim/CorrectorTrajectoryCaptureTests.cs` | 2 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/CorridorProbeTests.cs` | 11 | 6 | 1 | 2 | 2 | 0 | 0 | 0 | 0 | 2 |
| `Sim/CoveredJumpLeftCorridorTests.cs` | 2 | 0 | 1 | 0 | 0 | 0 | 0 | 1 | 0 | 0 |
| `Sim/DiveDrillTests.cs` | 3 | 0 | 0 | 1 | 0 | 1 | 1 | 0 | 0 | 0 |
| `Sim/HardLandingReproTests.cs` | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 0 | 0 |
| `Sim/LatticeScenarioTests.cs` | 17 | 0 | 12 | 1 | 2 | 0 | 0 | 0 | 2 | 3 |
| `Sim/LedgePullTunnelTests.cs` | 17 | 1 | 16 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ReferencePathTests.cs` | 5 | 3 | 0 | 0 | 2 | 0 | 0 | 0 | 0 | 1 |
| `Sim/VaultJumpAndLipReproTests.cs` | 3 | 0 | 0 | 0 | 0 | 0 | 0 | 3 | 0 | 0 |
| `JumpFromCompressedTests.cs` | 2 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 1 | 0 |
| `JumpServoTests.cs` | 5 | 3 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/AvalancheRideTests.cs` | 9 | 0 | 5 | 1 | 1 | 0 | 0 | 2 | 0 | 0 |
| `Sim/AvalancheWallTests.cs` | 9 | 1 | 8 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/CorrectionSolverTests.cs` | 7 | 7 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/CorrectorHoleJumpTests.cs` | 2 | 0 | 0 | 1 | 1 | 0 | 0 | 0 | 0 | 1 |
| `Sim/CoveredJumpStunGateTests.cs` | 2 | 0 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/DropdownTests.cs` | 7 | 0 | 2 | 1 | 0 | 0 | 0 | 0 | 4 | 0 |
| `Sim/LatticeCorridorEntryTests.cs` | 1 | 0 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SpeedInvariantTests.cs` | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 4 | 0 |
| `Sim/StairClimbTests.cs` | 7 | 2 | 2 | 0 | 1 | 0 | 1 | 0 | 1 | 0 |
| `Sim/SwimmingFluidTests.cs` | 20 | 2 | 14 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TerrainForestTrunkTests.cs` | 2 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/AvalancheOrderingTests.cs` | 4 | 1 | 2 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ClimbArbitrationTests.cs` | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 0 |
| `Sim/CorrectorAnchorTests.cs` | 4 | 0 | 3 | 0 | 0 | 0 | 0 | 0 | 1 | 1 |
| `Sim/CorrectorExperimentsTests.cs` | 4 | 0 | 0 | 0 | 1 | 0 | 0 | 0 | 3 | 3 |
| `Sim/CorrectorSnapshotTests.cs` | 2 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FoldLatticeEngineTests.cs` | 10 | 2 | 6 | 0 | 1 | 0 | 0 | 0 | 1 | 0 |
| `Sim/FoldScenarioTests.cs` | 5 | 0 | 3 | 0 | 1 | 0 | 0 | 0 | 1 | 2 |
| `Sim/JumpUnderCeilingTests.cs` | 4 | 0 | 0 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/LedgeGrabFlickerTests.cs` | 7 | 0 | 1 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/LedgePullExitTests.cs` | 14 | 0 | 12 | 1 | 1 | 0 | 0 | 0 | 0 | 3 |
| `Sim/LedgeRegrabDriftTests.cs` | 2 | 0 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 1 |
| `Sim/SolverRestEquilibriumTests.cs` | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 0 | 0 |
| `Sim/SproutLiftJumpTests.cs` | 8 | 1 | 7 | 0 | 0 | 0 | 0 | 0 | 0 | 3 |
| `GroundFrictionTests.cs` | 8 | 1 | 5 | 1 | 1 | 0 | 0 | 0 | 0 | 0 |
| `MovingPlatformTests.cs` | 7 | 3 | 3 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ArcJumpStateTests.cs` | 3 | 0 | 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ClearanceConstraintTests.cs` | 7 | 5 | 0 | 0 | 0 | 0 | 0 | 0 | 2 | 2 |
| `Sim/CorrectorCrispnessTests.cs` | 13 | 2 | 2 | 0 | 8 | 0 | 1 | 0 | 0 | 0 |
| `Sim/CorrectorOperationsTests.cs` | 6 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 6 | 5 |
| `Sim/DeliberateClimbTests.cs` | 5 | 0 | 5 | 0 | 0 | 0 | 0 | 0 | 0 | 2 |
| `Sim/DropdownPathTests.cs` | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/MantleStateTests.cs` | 4 | 0 | 2 | 0 | 1 | 0 | 0 | 0 | 1 | 1 |
| `Sim/MantleVaultArcSweepTests.cs` | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 1 |
| `Sim/StandingJitterTests.cs` | 4 | 1 | 0 | 2 | 0 | 0 | 0 | 0 | 1 | 2 |
| `Sim/TerrainFluidTests.cs` | 20 | 4 | 16 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/WallJumpReproTests.cs` | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 2 | 0 |

## Red and skipped: classification for the owner's manual pass

None of these was edited or deleted. The classifiers' readings come from the test source, git
history and the failure messages in the run's trx; nothing was re-run.

The reds split into three kinds:

1. **Stale fixtures, which say nothing about the rule they name (most of cluster B and
   cluster A).**
   - `CorrectorOperationsTests` ×5 assert x > 300–350 on maps only 242–286 px wide.
   - `ClearanceConstraintTests` ×2: a 22 px tunnel cannot fit the 24 px body, and the step
     sample overlaps the floor row.
   - `LatticePathPlannerTests` ×3 use a seed at y = 75, which is buried in the floor.
   - `CaveMouthTests` ×2, `CorrectorAnchorTests.TunnelVault` and
     `CorrectorExperimentsTests.AmbientAirGraze` / `FlagOff`: 16 px spawns now sit inside or
     below the floor.
   - `DeliberateClimbTests` ×2: the `OnTop` helper expects a 24 px rest height, but the real one
     is 20.17.
   - `CorridorProbeTests` ×2: a 33 px wall is under the unscaled 42 px `CorridorMaxRise`.
   - `LatticeScenarioTests.Row03_Far` and `CorrectorHoleJumpTests` ×5 rows: built around the
     old ~44 px jump.
2. **The documented behaviour actually holds, and the test arithmetic is wrong.**
   - `FoldScenarioTests` TwoHighWall and UnderCeiling: the 59ddb62 threshold `floorTop − T/2`
     drops the ~20 px rest offset. The measured minY is the standing rest, so the body does
     bonk.
   - `CorrectorExperimentsTests.Vault_DtInvariantDelivery`: both dt rows settle at the same y,
     so rate invariance holds. Only the 16 px `8f` pin is wrong.
   - `LatticeScenarioTests.Row08` / `Row13`: these pin a walk speed from before the slowdown.
     The sideways speed returns to exactly `MaxWalkSpeed`.
   - `BounceTests` vertical bounce and `ReferencePathTests.LedgePull_ClipDriven`: frame windows
     from the 1/30 era.
3. **Reds that look like real rule breaks.** Most of these are NOT in BACKLOG §5, and each is
   routed to the bug sweep below.
   - `MantleVaultArcSweepTests` ×2: documented phase-3 rule.
   - `SproutLiftJumpTests`: the diagonal carry has lost its horizontal component, and
     `DiagonalGrowth` is newly red.
   - `LedgePullExitTests.JumpPlusAwayMidPull` and `JumpFromHang(inward)`: matrix rows J and 46.
   - `StandingJitterTests.StackedSproutChain`.
   - `JumpExitSweepTests` Parkour ×2: the jump launches 5 frames late against the 2-frame rule
     from 3d34de4.
   - `LandingContinuityTests`: the contact engage ramp exceeds its configured cap.
   - `LatticePathPlannerTests.SeedVelocity_FixesInitialDirection`: the seed run returns no path.
     The feature is off in the game.

Removed-feature reds:
- `TumbleTechTests` ×2 test the tech that 6279b21 deleted ("red by design"). They are not in
  §5.
- `JumpingStateTests.Jump_OnExit_RemovesSourceFsd`: JumpingState no longer owns an FSD.

### Table (51 methods: 45 red, 6 skipped)

| file:line | method | colour | classification | conf | reason (incl. BACKLOG §5 status) |
|---|---|---|---|---|---|
| `MTile.Tests/Animation/LandingContinuityTests.cs:27` | SteadyRun_DrawnRootNeverJumps_AndContactsRampIn | RED | KEEP-REGRESSION | – | Pins the landing-jerk fix of `bc82dce`. The cap is read from `AnimSolverConfig.ContactEngageTime`; the δ < 2.5 px bound is a measured tolerance (~2.1 px). **Red:** "weight rose 0.26 in one frame (cap 0.21)". BACKLOG §5 lists it among the reds after the 2026-10-19 slowdown, not in clusters A–D. The cap comes from config, so this looks like a real break of the engage-ramp rule, not a stale pin. |
| `MTile.Tests/JumpingStateTests.cs:113` | Jump_OnExit_RemovesSourceFsd | RED | SUSPECT-STALE-ENGINE | high | JumpingState no longer owns an FSD: Enter removes every FloatingSurfaceDistance (JumpStates.cs:95) and adds none; the jump is now a solver channel. It fails "Expected 1, Actual 0" on the premise, so no rule is broken. BACKLOG §5 cluster C ("undiagnosed"); the cause is this retirement. The tail check (no FSD leaks after exit) could survive as a 3-line invariant. |
| `MTile.Tests/Sim/BounceTests.cs:104` | VerticalBounce_BareBodyOnStone_ReachesTwoDistinctApexes | RED | SUSPECT-PINNED-NUMBER | medium | The 90-frame budget was 3 s at 1/30. At 1/60 it is 1.5 s, but the drop (~49 f) plus the first rebound flight (~59 f) takes ~108 f, so a second bounce cannot occur in the window. Listed in BACKLOG §5 "60 fps test conversion". The physics relation is fine; the frame window is stale. Rewrite candidate: yes (frames = `(int)(3f / Dt)`, or derive the bounce count from restitution and threshold). |
| `MTile.Tests/Sim/CaveMouthTests.cs:79` | NearMiss_DucksUnderTheLip_AndEntersClean | RED | SUSPECT-STALE-ENGINE | high | All geometry is literal 16 px: wall face "x=192", mouth "y 64..96", windows 170..194, entry at x > 240. At 11 px the wall face is at x = 132. The start (100, 59) lies inside the ledge (rows 5+ fill y = 55..77). The `FoldCornerPlantEnabled` toggle the fixture relied on was removed in `e71afd1`. **Red:** atFace.Y = 858.9, meaning the body fell out of the scene. This is a stale fixture, not a rule break. Listed in BACKLOG §5 cluster A ("redirect"), so it is not in deletion scope. Rewrite candidate: yes (rebuild on `Chunk.TileSize` if the near-miss duck is still wanted; the rule is only in the class comment / movement_todo #2). |
| `MTile.Tests/Sim/CaveMouthTests.cs:125` | AimedWellAboveTheMouth_BonksHonestly | RED | SUSPECT-STALE-ENGINE | high | `FaceStallFrames` counts frames with x in 170..194 and y < 66. At 11 px that window is inside the tunnel, so the predicate can no longer see a face contact. **Red:** a stale pin. Listed in BACKLOG §5 cluster A. |
| `MTile.Tests/Sim/ClearanceConstraintTests.cs:97` | Tunnel_CeilingGraze_EmitsDownwardRow | RED | SUSPECT-STALE-ENGINE | medium | Listed in BACKLOG §5 cluster B (ClearanceConstraintTests:97). It is a stale fixture, not a broken rule: the 2-row tunnel is 22 px, smaller than the 24 px hex, so the mid-tunnel "clear" sample violates both planes (exactly the Pinch case at line 125) and fails the first assert. The arithmetic makes this certain. Rewrite candidate: yes (widen to 4 rows, as Overcrop did in 59ddb62). Rewrite, do not delete. |
| `MTile.Tests/Sim/ClearanceConstraintTests.cs:153` | Staircase_SideOfStep_EmitsSideRow_NotInteriorFaces | RED | SUSPECT-STALE-ENGINE | medium | Listed in BACKLOG §5 cluster B (:153). Stale offset: the sample sits at `stepTopY − 2`, so the hex bottom plus margin (+14) crosses the floor row's top by 1 px at TileSize 11. That yields a second (0,-1) row, so n = 2. The builder is behaving correctly. Rewrite candidate: yes (raise the sample 2 px or derive the offset from TileSize). |
| `MTile.Tests/Sim/CorrectorAnchorTests.cs:45` | TunnelVault_FlattenedArc_ClearsBothAndLandsInGate | RED | SUSPECT-STALE-ENGINE | medium | Listed in BACKLOG §5 cluster B (do not delete). The 59ddb62 triage did not touch this test. Its geometry is 16 px: on the 11 px grid the spawn y=72 lies inside the floor row (66–77), and the 140/69/59.4/66 bounds are old-grid absolutes. Red now fails at the first assert (no Parkour ever) → stale pin/fixture, not evidence about the arc-flattening rule. Rewrite: rebuild from TS with the ceiling a margin inside the authored arc's apex. |
| `MTile.Tests/Sim/CorrectorExperimentsTests.cs:32` | FlagOff_NoCorrectorVault_BodyStallsAtStep | RED | SUSPECT-STALE-ENGINE | medium | Red and NOT in BACKLOG §5. Untouched 16 px fixture: the comment says "top 48, lip x=128", while the 11 px step spans x 88–176 with its top at y 22. The spawn (12,20) overlaps the floor by about 7 px. The flag-off half (no Parkour/ArcJump when `CorrectorClimbEnabled=false`) is a sound A/B check. The red is in the flag-on delivery: `Vault_DtInvariantDelivery` uses the same start and terrain and delivers within 180 frames, so the 120-frame budget is likely too short after the 2026-10-19 ~20% slowdown. That makes it a stale pin, not a broken rule. Rewrite: TS-derived step, StandRest spawn, budget from MaxWalkSpeed. |
| `MTile.Tests/Sim/CorrectorExperimentsTests.cs:78` | AmbientAirGraze_PreservesSpeedThroughCorner | RED | SUSPECT-STALE-ENGINE | medium | BACKLOG §5 cluster A ("redirect"), do not delete. The trx shows it now fails the BASELINE assert (ambient off, minVx=142: no bonk at all). The fixture is 16 px: the floor is tile row 9 (y 99–110) and the spawn y=130 is below the floor, so the arc never meets the slab corner. The red says nothing about the redirect. Rewrite: rebuild the graze geometry from TS. |
| `MTile.Tests/Sim/CorrectorExperimentsTests.cs:116` | Vault_DtInvariantDelivery | RED 2/2 | SUSPECT-PINNED-NUMBER | medium | BACKLOG §5 cluster A. The dt theory is deliberate (BACKLOG.md:167 "run BOTH 1/30 and 1/60 to check rate invariance"). The trx shows BOTH rows fail with an identical rest y=1.80, so rate invariance actually HOLDS. The `8f` is the 16 px rest (32−24); the 11 px rest is 22−20.17≈1.8. The BACKLOG A row text ("only dt=0.0167 fails") is out of date. Rewrite candidate: yes (expected = stepTop − SimRunner.StandRest, or assert the two dt rows' restY agree). |
| `MTile.Tests/Sim/CorrectorHoleJumpTests.cs:52` | NeutralJump_OffCenter_ThreadsHole (Theory ×5) | RED 5/5 | SUSPECT-PINNED-NUMBER | medium | **Red, not in BACKLOG §5.** It is listed only in Plans/TODO_CAMPAIGN_full_reds.txt:75-79 and TODO_CAMPAIGN.md:152 ("CorrectorHoleJump 4", not attributed). It fails even at dx=0, so off-center correction is not the cause: the body never gets through at all. Literal fixture: the ceiling top is at 55 and the rest center is ≈89.8, so the jump must rise ~42 px. That was tuned in db56d8f (2026-10-15) against the old impulse+hold jump (~44 px). The resource-model refactor deliberately settled the ground jump at ~33 px full hold (Plans/MOVEMENT_RESOURCE_MODEL.md:289-291, :931-934). This is most likely a stale pin of the jump apex, not a broken threading rule. Unknown: whether hand contact on the lips was meant to add lift. Rewrite candidate: yes (put the ceiling at the measured full-hold apex minus a margin so threading, not height, is tested). |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:54` | VaultChain_TwoSteps_BothTakenInStride | RED | SUSPECT-STALE-ENGINE | high | Listed in BACKLOG §5 cluster B (:54). It is a stale pin: the map is 264 px wide, the delivery windows (x 150..200, y < 60) are 16 px geometry, and it requires Parkour, which ships disabled (`ParkourEnabled` false in configs/movement_config.json:56). Held for the owner's manual pass, not for deletion. |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:72` | Staircase_ThreeRises_ClimbedWithoutStall | RED | SUSPECT-STALE-ENGINE | high | Listed in §5 B (:72). The map is 22 cols = 242 px, yet the run must end past x = 300. Stale pin. Held. |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:92` | DuckUnderProtrusion_AtSpeed_PassesThrough | RED | SUSPECT-STALE-ENGINE | high | Listed in §5 B (:92). The "gap 32px" protrusion is now a 22 px gap, smaller than the crouched body, and the x and y windows are 16 px literals. Stale pin. Held. |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:113` | TunnelRun_TwoHigh_EnterTraverseExit | RED | SUSPECT-STALE-ENGINE | high | Listed in §5 B (:113). The "gap 32" tunnel is 22 px now, and x > 300 / 330 are past the 264 px map. Stale pin. Held. |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:135` | DropIntoTunnelMouth_LandsAndTraverses | RED | SUSPECT-STALE-ENGINE | high | Listed in §5 B (:135). The comment admits the recess is "calibrated to today's machinery"; the map is 286 px wide and the assert is x > 350. Held. |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:167` | DropIntoTunnelMouth_TightMouth_RequiresAnticipatoryTuck | skip | SUSPECT-STALE-ENGINE | high | The Skip reason names the "StandServo root" and "redirect-only ambient", machinery from the pre-lattice consolidation plan. It is in BACKLOG's skipped table (BACKLOG.md:180, which cites line 187; the method is now at 167). It uses the same 16 px geometry. Skipped, so out of deletion scope. |
| `MTile.Tests/Sim/CorridorProbeTests.cs:119` | Staircase45_RiseCornerPerColumn | RED | SUSPECT-PINNED-NUMBER | medium | The fixture has 3 one-tile risers inside the 6-column horizon (dump: corners at x = 88, 99, 110). The probe reports one corner per riser, which is what the test name says. The `2` is a 16 px-era count (the "mechanical rebuild" left it). BACKLOG §5 cluster B (`CorridorProbeTests.cs:119`). Reading: stale pin, not a broken rule. Rewrite candidate: yes (count = risers whose column is within the horizon and window, derived from CorridorHorizonColumns/CorridorWindowUp/T). |
| `MTile.Tests/Sim/CorridorProbeTests.cs:157` | ThreeBlockWall_TruncatesTallRise | RED | SUSPECT-PINNED-NUMBER | high | At 11 px, 3 tiles = 33 px < `CorridorMaxRise` 42 (config, body-relative px, deliberately not scaled), so the probe correctly measures the wall as a rise. At 16 px it was 48 > 42. BACKLOG §5 cluster B (`:157`). Stale tile-count pin; the probe is right. Rewrite candidate: yes (wall height = `floor(CorridorMaxRise/T)+1` tiles). Not deletable (BACKLOG §5). |
| `MTile.Tests/Sim/DeliberateClimbTests.cs:78` | RunningIn_WithUpHeld_ArcJumpsTheStep | RED | KEEP-DOCUMENTED |  | Rule: BACKLOG 1.22; MOVEMENT_NIGHT_PLAN.md:187-195. **Not in §5 under this name.** Cluster C lists `RunningIn_WithoutUp` at :87, which is now green, so the table has drifted. Probable cause is a stale helper: `OnTop` requires `y ≤ stepTop − 2R + 2` (−22 px), while the real stand rest is 20.17 (`SimRunner.StandRest`). A body resting on top misses by ≈1.8 px and only counts if the arc passes above that line. The cluster-C design pinch (2 px of arc band at TileSize 11) is the other candidate. |
| `MTile.Tests/Sim/DeliberateClimbTests.cs:104` | StandingFlushAtAnUnhangableStep_UpHeld_ArcsOverIt | RED | KEEP-DOCUMENTED |  | Commit d959c2b; BACKLOG §5 cluster C (:104, "design pinch"). Compare `ArcJumpStateTests.AgainstTwoBlockStep`, which is the same 2-tile rise with Right+Up and is **green** because its on-top cut is `y < 2`. That points at the `OnTop` rest offset (2R vs 20.17), i.e. a stale pin rather than a broken rule. |
| `MTile.Tests/Sim/DiveDrillTests.cs:141` | DivingDoesNotBuryThePlayer (Theory ×2, skipped) | skip | SUSPECT-ASSUMED-DESIGN | low | "Sinking more than a body-height is not [intended]" is undocumented; the owner deferred it to the game-feel pass. In the BACKLOG §5 deliberately-skipped table, so out of deletion scope. |
| `MTile.Tests/Sim/FoldScenarioTests.cs:108` | TwoHighWall_HoldRight_BonksNoHeightGain | RED | KEEP-DOCUMENTED | - | CORRECTOR_CONSOLIDATION_PLAN.md:194 ("2-high bonks (no net height gain)"). BACKLOG §5 cluster B; BACKLOG D links it to the 2-high design call. **The red is a test-arithmetic bug from 59ddb62.** The old pin was `minY > 99` against a 107.6 hover, i.e. rest − 8.6. Triage replaced it with `floorTop − T/2` = 82.5, which ignores the ~20 px standing rest offset (rest ≈ 88 − 20.17 = 67.8), so even a body that never leaves the floor fails. The trx minY 66.2 is only 1.6 px above rest, so by the plan's own criterion the rule HOLDS. Fix: threshold = (floorTop − StandRest) − T/2. |
| `MTile.Tests/Sim/FoldScenarioTests.cs:142` | OneHighLedgeUnderCeiling_HoldRight_HonestBonk_NoHalfScramble | RED | SUSPECT-STALE-ENGINE | medium | BACKLOG §5 cluster B, do not delete. It has the same arithmetic bug as TwoHighWall: the trx minY 67.8 is exactly the standing rest, so there is no lift at all. It is also stale. The elective R1/R0 latch it pins (ELECTIVE_REFUSAL_NOTE.md:3-6, `AmbientElectiveLatch`) no longer exists in `Character/`. At 11 px the ceiling (row 5, from col 9, y 55–66) is lower than the standing head (≈55), so the body bonks the ceiling's face at col 9 before it reaches the step. The scenario has degenerated into a low-wall bonk. Rewrite: open the ceiling to standing height + <1 tile over the ledge only, and use a StandRest-based threshold. |
| `MTile.Tests/Sim/JumpExitSweepTests.cs:277` | JumpPress_OutOfState_LaunchesPromptly [Theory ×15] | RED 6/15 (LedgeGrab, LedgePull, Mantle, Parkour, Parkour(long run-in), Running) | KEEP-REGRESSION | – | Pins `3d34de4` (user report: jumping out of climb states fails). The criteria are mostly relational: half a standing jump, jump state within 2 frames. The launch detector's 60 px/s margin and −150 px/s are hard-coded. The reds split two ways, judged from the log (see below). |
| `MTile.Tests/Sim/LatticeCorridorEntryTests.cs:113` | HoldRight_EntersPlanned_WithoutASmack (Theory ×4) | green 2/4, skip 2/4 | SUSPECT-PINNED-NUMBER | medium | The rule is documented (Plans/LATTICE_PLANNING_OBJECTIONS.md:63 objection 5; BACKLOG.md:33 §1.12). The two skipped rows are BACKLOG §5 "Deliberately skipped" (BACKLOG.md:185). The thresholds are self-described as "set from the post-fix measurement, 2026-09-05" (MaxImpulse 60, MaxEntryFrames 90). The fixture injects 100 px/s, now 1.67× `MaxWalkSpeed` 60 after the 2026-10-19 slowdown, so the approach is no longer a walk-in. Rewrite candidate: yes (approach at `cfg.MaxWalkSpeed`; keep the Route-majority and phase-pair relation; express the impulse ceiling relative to the step-0 phase-0 run). |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:75` | BlockAhead_PathClimbsOver | RED | SUSPECT-STALE-ENGINE | high | The seed (80, 75) is a 16 px literal and sits inside the row-6 floor (y = 66..77), so `SnapSeed` fails. The bounds (x > 128, "C-obstacle spans 96..144") are 16 px too. **Red:** "no path", a stale pin, not a planner rule break. Listed in BACKLOG §5 cluster B, so it is held for the owner. Rewrite candidate: yes (seed = `HoverY(FloorRow*TileSize)`, bounds from `TileSize`). |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:97` | CeilingAhead_PathDucksUnder | RED | SUSPECT-STALE-ENGINE | high | Same buried seed (80, 75) and 16 px bounds (76.4, 125). **Red:** "no path", a stale pin. BACKLOG §5 cluster B. Rewrite candidate: yes (derive the duck band from the ceiling face, `Radius` and `HoverY`). |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:147` | FreeStandingTwoHighWall_NotWorthClimbing | RED | SUSPECT-STALE-ENGINE | high | Buried seed (100, 75). The comment prices "FoldRiseCost 6 … 32 px of rise (192)", but RiseCost is now 120 and a 2-high wall is 22 px. The bounds (65, 160 − 6) are 16 px. **Red:** "no path", a stale pin. The goal rule itself ("plan §3.4 revised") may still hold. BACKLOG §5 cluster B. Rewrite candidate: yes. |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:186` | SeedVelocity_FixesInitialDirection | RED | SUSPECT-STALE-ENGINE | medium | Tests the seed run, which is off by default (`LatticeSeedRunPx` 0; `Plans/LATTICE_SCENARIOS.md:24`) and only forced on for this test. The seed is TileSize-derived (`HoverY`), so the red is not geometry. **Red:** "no path" from an exact-hover seed moving (100, −100) with an 8 px run. The seed-run branch looks broken, but it is unused in game. **Not in BACKLOG §5.** |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:241` | SeedVelocity_BlockedRunFallsBack | skip | SUSPECT-STALE-ENGINE | high | The Skip reason itself says "The seed-run feature it pins is off by default anyway". The seed (100, 81) is a literal. Skipped, so it is not in deletion scope. |
| `MTile.Tests/Sim/LatticeScenarioTests.cs:137` | Row03_CoveredJump_FarFromEdge_BonksWithoutShuffling | RED | SUSPECT-STALE-ENGINE | medium | Same embedded fixture: the body starts overlapping the slab and ends at y = 4.3, above the slab top (33), with only 20 px of dx (the edge is 48 px away). It went up through or over a solid slab rather than bonking. BACKLOG §5 cluster B (`:142`). Reading: stale geometry, not the bonk rule. The ejection itself is routed below as a possible bug. Not deletable (BACKLOG §5). |
| `MTile.Tests/Sim/LatticeScenarioTests.cs:211` | Row08_LedgeDrop_FullCarry_NoDive_Rebinds | RED | SUSPECT-PINNED-NUMBER | medium | Row 8's rule (full carry, no dive, rebind) is documented, but the carry bound hard-codes a walk of 0.8×100 = 80 px/s. MaxWalkSpeed is now 60 (96d7211, "slow movement 25%"): 40 + 60·4 = 280, and 272.7 includes the fall. The other two asserts (hover rebind, no dive) passed. **Not listed in BACKLOG §5.** Reading: stale pin, the carry is intact. Rewrite candidate: yes (bound = `start + k·MaxWalkSpeed·t`). |
| `MTile.Tests/Sim/LatticeScenarioTests.cs:280` | Row11_CrouchAtBlock_StaysLow_HonestStop | skip | KEEP-DOCUMENTED | - | Row 11 (❌, skip is the doc's checklist item). Not in BACKLOG's deliberately-skipped table. |
| `MTile.Tests/Sim/LatticeScenarioTests.cs:306` | Row13_Landing_ImpactHonest_ThenRebinds | RED | SUSPECT-PINNED-NUMBER | medium | Row 13. The carry **did** resume: vx = 60.0 is exactly today's MaxWalkSpeed. The 70 bound predates 96d7211, and the impact-honesty and hover asserts passed. **Not listed in BACKLOG §5.** Rewrite candidate: yes (`v.X > 0.9f * MaxWalkSpeed`). |
| `MTile.Tests/Sim/LatticeScenarioTests.cs:496` | Row18_RiseCeiling_CorrectorNeverLiftsPastAJump | skip | KEEP-DOCUMENTED | - | MovementConfig.cs:38-46 speed-cap principle (MaxAssistRiseSpeed, derived). The skip reason names a live gap: double-jump leg lift re-arms on pillar tops. Not in BACKLOG's skipped table. |
| `MTile.Tests/Sim/LedgePullExitTests.cs:194` | UpPressedAboveTheHang_PullsDirectly | RED 1/3 (pressFrame 2) | SUSPECT-PINNED-NUMBER | medium | The FromAbove pull rule is code-comment only (LedgeStates.cs:304-363). Row 2 was chosen as "just above the hang line" at 1/30 s. At 1/60 s and −280 px/s the body has risen only ~9 px by frame 2, still below the hang line (start 2R below the lip, hang at R below). The press therefore correctly does not pull, and the pull starts at f10 (trx). BACKLOG.md:199 lists this row as red and not investigated; it is a frame-pinned fixture, not a broken rule. Rewrite candidate: yes (press on the first frame the body crosses CornerTopY + R, at ±k px). |
| `MTile.Tests/Sim/LedgePullExitTests.cs:405` | JumpFromHang_PowersOffTheCorner | RED 1/2 (inward: True) | KEEP-DOCUMENTED | - | Matrix:45-46 (Space at the hang → LedgeJump; Space + inward → "LedgeJump up onto the ledge"). Listed red in BACKLOG.md:199 (still red, not investigated). The outward/neutral row passes, so the corner launch works. The inward row fails the "lands on top" assertion, which is the documented outcome, so this looks like a broken rule rather than a stale pin. Route to the bug sweep. The 40 px apex in the neutral row is a mild literal. |
| `MTile.Tests/Sim/LedgePullExitTests.cs:496` | JumpPlusAwayMidPull_BailsAsWallJump | RED | KEEP-DOCUMENTED | - | Matrix:66 row J ("deliberate bail-out … decision: keep"), and the code says the same (LedgeStates.cs:381). BACKLOG lists it twice: in the 2026-10-19 slowdown reds (:209) and as still red on 2026-11-24 (:199). The trx shows the wall jump at −1, i.e. it NEVER fires. That breaks a documented decision outright (a slower or later fire would point to a stale pin instead). Route to the bug sweep: wall detection mid-pull may be lost (BACKLOG 5.19 standoff/half-width), or LedgeJump may take the press. |
| `MTile.Tests/Sim/LedgeRegrabDriftTests.cs:46` | ReleaseMidPull_AcrossPullDurations_SettlesAtHang_NoDrift | RED 3/6 (pullFrames 8, 10, 12) | KEEP-REGRESSION | - | The drift regression (2D hang anchor) is sound, and the `tailMaxAbsVx` drift assertion PASSES on every row. The red rows fail the outcome branch: they end Standing at X≈89–90 on the FLOOR. That is exactly matrix:63 row G2 (2026-11-24): a no-direction release near the crest now falls back past the lip, and the matrix itself names these rows as red for that reason, with the no-direction drop "undecided". So this is a rule change, not drift. Rewrite once G2 is decided: allow "dropped to the floor, settled" as a third outcome. |
| `MTile.Tests/Sim/MantleStateTests.cs:52` | FlushAgainstStep_HoldToward_MantlesOntoTop | RED | SUSPECT-STALE-ENGINE | medium | **Not in BACKLOG §5.** The 3-frame Left-tap choreography is reasoned from `WalkAccel` 3000, `MaxWalkSpeed` 100 and `MantleMaxEntrySpeed` 60; today they are 450, 60 and 36. The sibling test (line 101 comment) also says a 1-tile (11 px) step sits under the 14.4 px standing clearance, so the fold walks up with no maneuver at all. Probably a stale fixture rather than a broken rule, though a 1-tile mantle that can never fire is itself a design question. Rewrite candidate: yes (re-derive the entry from config, or move it to the 2-tile band). |
| `MTile.Tests/Sim/MantleVaultArcSweepTests.cs:21` | EveryClimbThatFires_DeliversOnTopStraightIntoStanding [Theory ×2] | RED 2/2 | KEEP-DOCUMENTED |  | PATH_TRACKER_UNIFICATION_PLAN.md:299-304: deliver everywhere and never time out at `MaxLipManeuverTime`, which is read from config; BACKLOG 5.20 lists it as a deliberate two-rate test. **Not in BACKLOG §5's red tables.** Its on-top cut (`stepTop − 15`) is generous, so a red most likely means a real rule break: some fired climb times out, hands to Falling, or ends off the step. Route to the bug sweep; the failure text names the cells. |
| `MTile.Tests/Sim/ReferencePathTests.cs:141` | LedgePull_ClipDriven_DeliversStandingOnTop | RED | SUSPECT-PINNED-NUMBER | high | The comment says it: "0.5s = 15 frames at dt=1/30". At the canonical 1/60, MaxLipManeuverTime 0.5 s is 30 frames, so a 23-frame pull **completed inside the real cap**. The "timed out" message is the test's own misreading. In BACKLOG §5's 60 fps note and the 2026-11-24 note, where "pull times out at 23 frames" repeats the misreading. The later delivery asserts were never reached, so they are unverified. Rewrite candidate: yes (`SimFrames.FromSeconds(MaxLipManeuverTime, Dt)`). Not deletable (BACKLOG §5). |
| `MTile.Tests/Sim/SproutLiftJumpTests.cs:230` | DiagonalGrowth_CarriesPlayerUpAndRight | RED | KEEP-DOCUMENTED | - | BACKLOG.md:161 (multi-directional carry → TerrainCarriedState). Red and NOT in BACKLOG §5, so it is new. It fails at classification: TerrainCarried never enters. The entry gate (TerrainCarriedState.cs:276-281) is a wave-tagged mass probe OR horizontal contact push > 3 px/s; manual `TryRequestTile` is untagged, so the horizontal push is apparently not being seen. Likely a real regression (TerrainCarriedState.cs touched in 0d31a44/4c9e9d7, 2026-12-16). Route to the bug sweep. |
| `MTile.Tests/Sim/SproutLiftJumpTests.cs:356` | SingleDiagonalBlock_CarriesSmoothly | RED | KEEP-DOCUMENTED | - | BACKLOG §5 cluster C (anchor-servo carry, "retune with the feature"); the 2.5 px jerk bar is in 5.8. The jerk bound passes. The red is the displacement: dx 1.4 means it lifted but was barely carried right. Same symptom as DiagonalGrowth: the horizontal half of the diagonal carry is missing. |
| `MTile.Tests/Sim/SproutLiftJumpTests.cs:411` | DiagonalEruptionStream_CarriesPlayerTwentyTilesUpAndRight | RED | KEEP-DOCUMENTED | - | BACKLOG.md:161 describes this exact macro ride (~22 tiles, `carried runs: 1`). BACKLOG §5 cluster C. The trx shows dx 0.0: no horizontal carry at all, which fits DiagonalGrowth and SingleDiagonal. The thresholds are hand-tuned (17/15/±6 tiles, ≥20 frames) but are documented as the feature's measured ride. |
| `MTile.Tests/Sim/StandingJitterTests.cs:104` | StandingPlayer_NoSprouts_BodyYIsFlat | RED | KEEP-INVARIANT |  | Settled standing is flat. **Not in BACKLOG §5's tables.** It spawns at the hex-era `R(1+sin60)` (22.39) against a real rest of about 20.2, so the body is still sinking after frame 10. BACKLOG's 2026-11-24 note measured stand settle at ≈3.5 px/s (≈0.058 px per frame, above the 0.05 bound) and calls whether that is wanted "open". CorrectorCrispness.RestSettle settles within 30 frames under `Simulation`, so this hand-rolled loop (`PhysicsWorld.StepSwept`, no `LaunchSystem` or `FluidForces`) may diverge from the real step. Route. |
| `MTile.Tests/Sim/StandingJitterTests.cs:194` | StackedSproutChain_GrowsUpUnderStandingPlayer_NoYJitter | RED | KEEP-REGRESSION |  | Its comment describes fixes #1/#3; BACKLOG 1.10 says "pins it". **Not in BACKLOG §5**; Plans/MOVEMENT_RESOURCE_MODEL.md:1037 lists it red, "not investigated". `expected` uses the stale 22.4 rest, but about 2.2 px still fits the +4 band, so the Δvy slam assert is the likelier failure. That would make it a possible real regression of the sprout-handoff fix. Route. |
| `MTile.Tests/Sim/TumbleTechTests.cs:152` | Tumble_JumpNearGround_TechsWithInvulnBounce | RED | SUSPECT-STALE-ENGINE | high | Tests the ground tech, removed on 2026-11-13 (`6279b21`; `ReactionStates.cs:119`). That commit message says "Red by design: TumbleTechTests (2)". **Red:** the feature is gone; nothing is broken. **Not in BACKLOG §5.** |
| `MTile.Tests/Sim/TumbleTechTests.cs:214` | Launch_IntoWall_TechsOffIt_OnlyWithABufferedJump [Theory ×2] | RED 1/2 (jump: True) | SUSPECT-STALE-ENGINE | high | The `jump: True` row tests the wall tech removed in `6279b21`; its red is by design. The `jump: False` row (no tech, the wall slam crush-stuns: `todo_done.txt:224`) is still valid. Rewrite candidate: yes (drop the True row and keep the crush-stun case as a Fact). Not in BACKLOG §5. |

## Every SUSPECT (101)

Actions: **deleted**; held (red / skip); rewrite candidate (pinned number with a legitimate relation); rewrite candidate (stale fixture, kept); flagged (rewrite suggested); flagged; out of scope (Zzz).

| file:line | method | kind | conf | colour | assertion | reason | action |
|---|---|---|---|---|---|---|---|
| `MTile.Tests/Sim/BumpyTunnelSpeedTests.cs:63` | HoldRight_LongBumpyTunnel_Trace | VACUOUS | high | green | (none) | Prints a trace and asserts nothing. Its comments still use 16 px geometry ("Floor-to-ceiling 48px", "y=64"). | **deleted** |
| `MTile.Tests/Sim/BumpyTunnelSpeedTests.cs:110` | CorridorStage_FallStandOnly_HoldRight_Trace | VACUOUS | high | green | (none) | Prints a trace and the peak correction, and asserts nothing. It runs the movement FSM cut down to fall/stand only. | **deleted** |
| `MTile.Tests/Sim/BumpyTunnelSpeedTests.cs:173` | GymStage_RedirectTraction_HoldRight_Trace | VACUOUS | high | green | (none) | Asserts nothing and runs `CorrectorScenario = "redirect-traction"`, a channel stack that does not ship. It is the only test that uses that scenario. The comment's numbers ("hover=106", "face at 96", "256px") are from the 16 px grid. | **deleted** |
| `MTile.Tests/Sim/HardLandingReproTests.cs:13` | FastFall_ToFloorContact_ReturnsToHover | VACUOUS | high | green | (none, only `output.WriteLine`) | The header says "Diagnostic". It has no assertion, so the name's claim is untested. The comment geometry (floor 128, hover 106) is 16 px-era. | **deleted** |
| `MTile.Tests/Sim/SolverRestEquilibriumTests.cs:14` | RestOnFloor_SoftHoverRows_LegServoResponse | VACUOUS | high | green | (none — `output.WriteLine` only) | No assertion; the header says "Diagnostic". CORRECTOR_CONSOLIDATION_PLAN.md:136 lists "Diagnostic tests (… rest equilibrium)" as "convert to asserting scenario tests (Phase 5) or delete". Unchanged since 6946098 (2026-07-27). Not Skip, not in BACKLOG §5, not Zzz. | **deleted** |
| `MTile.Tests/Sim/VaultJumpAndLipReproTests.cs:19` | HoldJumpDuringVault_Corridor_Trace | VACUOUS | high | green | (none) | The header says "Diagnostic — no asserts". Trace print only. The geometry is the old 16 px corridor (ceiling row 2, a 3-row interior = 33 px at 11 px). | **deleted** |
| `MTile.Tests/Sim/VaultJumpAndLipReproTests.cs:79` | JumpDuringCommittedVault_OpenSky_Trace | VACUOUS | high | green | (none) | No asserts. The comments describe a "vault commits at x≈292 … step face x=320" that no longer matches the geometry: col 20 is now at 220. | **deleted** |
| `MTile.Tests/Sim/VaultJumpAndLipReproTests.cs:120` | WalkOffLedge_TuckDrag_Trace | VACUOUS | high | green | (none) | No asserts. Its subject, "the fold's envelope reference" anchor re-binding and the TuckReachDown unbind, is the pre-lattice ambient machinery. 16 px comment geometry. | **deleted** |
| `MTile.Tests/JumpingStateTests.cs:113` | Jump_OnExit_RemovesSourceFsd | STALE-ENGINE | high | RED | `Assert.Equal(1, fsdInJumping);` (line 147) | JumpingState no longer owns an FSD: Enter removes every FloatingSurfaceDistance (JumpStates.cs:95) and adds none; the jump is now a solver channel. It fails "Expected 1, Actual 0" on the premise, so no rule is broken. BACKLOG §5 cluster C ("undiagnosed"); the cause is this retirement. The tail check (no FSD leaks after exit) could survive as a 3-line invariant. | held (red) |
| `MTile.Tests/Sim/BounceTests.cs:104` | VerticalBounce_BareBodyOnStone_ReachesTwoDistinctApexes | PINNED-NUMBER | medium | RED | `Assert.True(bounces.Count >= 2, "expected at least 2 distinct bounces, saw 1")` | The 90-frame budget was 3 s at 1/30. At 1/60 it is 1.5 s, but the drop (~49 f) plus the first rebound flight (~59 f) takes ~108 f, so a second bounce cannot occur in the window. Listed in BACKLOG §5 "60 fps test conversion". The physics relation is fine; the frame window is stale. Rewrite candidate: yes (frames = `(int)(3f / Dt)`, or derive the bounce count from restitution and threshold). | held (red) |
| `MTile.Tests/Sim/CaveMouthTests.cs:79` | NearMiss_DucksUnderTheLip_AndEntersClean | STALE-ENGINE | high | RED | `Assert.InRange(atFace.Y, 64f, 82f);` | All geometry is literal 16 px: wall face "x=192", mouth "y 64..96", windows 170..194, entry at x > 240. At 11 px the wall face is at x = 132. The start (100, 59) lies inside the ledge (rows 5+ fill y = 55..77). The `FoldCornerPlantEnabled` toggle the fixture relied on was removed in `e71afd1`. **Red:** atFace.Y = 858.9, meaning the body fell out of the scene. This is a stale fixture, not a rule break. Listed in BACKLOG §5 cluster A ("redirect"), so it is not in deletion scope. Rewrite candidate: yes (rebuild on `Chunk.TileSize` if the near-miss duck is still wanted; the rule is only in the class comment / movement_todo #2). | held (red) |
| `MTile.Tests/Sim/CaveMouthTests.cs:125` | AimedWellAboveTheMouth_BonksHonestly | STALE-ENGINE | high | RED | `Assert.True(stalls > 0, "no face contact above the mouth — the assist steered a bad fall into the cave");` | `FaceStallFrames` counts frames with x in 170..194 and y < 66. At 11 px that window is inside the tunnel, so the predicate can no longer see a face contact. **Red:** a stale pin. Listed in BACKLOG §5 cluster A. | held (red) |
| `MTile.Tests/Sim/ClearanceConstraintTests.cs:97` | Tunnel_CeilingGraze_EmitsDownwardRow | STALE-ENGINE | medium | RED | `Assert.Equal(0, Build(terrain, clear, margin: 2f, rows, out _));` | Listed in BACKLOG §5 cluster B (ClearanceConstraintTests:97). It is a stale fixture, not a broken rule: the 2-row tunnel is 22 px, smaller than the 24 px hex, so the mid-tunnel "clear" sample violates both planes (exactly the Pinch case at line 125) and fails the first assert. The arithmetic makes this certain. Rewrite candidate: yes (widen to 4 rows, as Overcrop did in 59ddb62). Rewrite, do not delete. | held (red) |
| `MTile.Tests/Sim/ClearanceConstraintTests.cs:153` | Staircase_SideOfStep_EmitsSideRow_NotInteriorFaces | STALE-ENGINE | medium | RED | `Assert.Equal(1, n);` | Listed in BACKLOG §5 cluster B (:153). Stale offset: the sample sits at `stepTopY − 2`, so the hex bottom plus margin (+14) crosses the floor row's top by 1 px at TileSize 11. That yields a second (0,-1) row, so n = 2. The builder is behaving correctly. Rewrite candidate: yes (raise the sample 2 px or derive the offset from TileSize). | held (red) |
| `MTile.Tests/Sim/CorrectorAnchorTests.cs:45` | TunnelVault_FlattenedArc_ClearsBothAndLandsInGate | STALE-ENGINE | medium | RED | `Assert.True(frames.Any(f => f.State.Contains("Parkour")), "expected the corrector vault")` | Listed in BACKLOG §5 cluster B (do not delete). The 59ddb62 triage did not touch this test. Its geometry is 16 px: on the 11 px grid the spawn y=72 lies inside the floor row (66–77), and the 140/69/59.4/66 bounds are old-grid absolutes. Red now fails at the first assert (no Parkour ever) → stale pin/fixture, not evidence about the arc-flattening rule. Rewrite: rebuild from TS with the ceiling a margin inside the authored arc's apex. | held (red) |
| `MTile.Tests/Sim/CorrectorExperimentsTests.cs:32` | FlagOff_NoCorrectorVault_BodyStallsAtStep | STALE-ENGINE | medium | RED | `Assert.True(frames.Any(f => f.X > 140f && f.Y < 12f), "flag on: vault should deliver on top")` | Red and NOT in BACKLOG §5. Untouched 16 px fixture: the comment says "top 48, lip x=128", while the 11 px step spans x 88–176 with its top at y 22. The spawn (12,20) overlaps the floor by about 7 px. The flag-off half (no Parkour/ArcJump when `CorrectorClimbEnabled=false`) is a sound A/B check. The red is in the flag-on delivery: `Vault_DtInvariantDelivery` uses the same start and terrain and delivers within 180 frames, so the 120-frame budget is likely too short after the 2026-10-19 ~20% slowdown. That makes it a stale pin, not a broken rule. Rewrite: TS-derived step, StandRest spawn, budget from MaxWalkSpeed. | held (red) |
| `MTile.Tests/Sim/CorrectorExperimentsTests.cs:78` | AmbientAirGraze_PreservesSpeedThroughCorner | STALE-ENGINE | medium | RED | `Assert.True(minVxOff < 40f, $"baseline should bonk the corner…")` | BACKLOG §5 cluster A ("redirect"), do not delete. The trx shows it now fails the BASELINE assert (ambient off, minVx=142: no bonk at all). The fixture is 16 px: the floor is tile row 9 (y 99–110) and the spawn y=130 is below the floor, so the arc never meets the slab corner. The red says nothing about the redirect. Rewrite: rebuild the graze geometry from TS. | held (red) |
| `MTile.Tests/Sim/CorrectorExperimentsTests.cs:116` | Vault_DtInvariantDelivery | PINNED-NUMBER | medium | RED 2/2 | `Assert.True(MathF.Abs(restY - 8f) < 2.5f, …)` | BACKLOG §5 cluster A. The dt theory is deliberate (BACKLOG.md:167 "run BOTH 1/30 and 1/60 to check rate invariance"). The trx shows BOTH rows fail with an identical rest y=1.80, so rate invariance actually HOLDS. The `8f` is the 16 px rest (32−24); the 11 px rest is 22−20.17≈1.8. The BACKLOG A row text ("only dt=0.0167 fails") is out of date. Rewrite candidate: yes (expected = stepTop − SimRunner.StandRest, or assert the two dt rows' restY agree). | held (red) |
| `MTile.Tests/Sim/CorrectorHoleJumpTests.cs:52` | NeutralJump_OffCenter_ThreadsHole (Theory ×5) | PINNED-NUMBER | medium | RED 5/5 | `Assert.True(minY + bottom < CeilTop, $"did not clear the hole: …")` | **Red, not in BACKLOG §5.** It is listed only in Plans/TODO_CAMPAIGN_full_reds.txt:75-79 and TODO_CAMPAIGN.md:152 ("CorrectorHoleJump 4", not attributed). It fails even at dx=0, so off-center correction is not the cause: the body never gets through at all. Literal fixture: the ceiling top is at 55 and the rest center is ≈89.8, so the jump must rise ~42 px. That was tuned in db56d8f (2026-10-15) against the old impulse+hold jump (~44 px). The resource-model refactor deliberately settled the ground jump at ~33 px full hold (Plans/MOVEMENT_RESOURCE_MODEL.md:289-291, :931-934). This is most likely a stale pin of the jump apex, not a broken threading rule. Unknown: whether hand contact on the lips was meant to add lift. Rewrite candidate: yes (put the ceiling at the measured full-hold apex minus a margin so threading, not height, is tested). | held (red) |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:54` | VaultChain_TwoSteps_BothTakenInStride | STALE-ENGINE | high | RED | `Assert.True(frames[^1].X > 330f, ...)` | Listed in BACKLOG §5 cluster B (:54). It is a stale pin: the map is 264 px wide, the delivery windows (x 150..200, y < 60) are 16 px geometry, and it requires Parkour, which ships disabled (`ParkourEnabled` false in configs/movement_config.json:56). Held for the owner's manual pass, not for deletion. | held (red) |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:72` | Staircase_ThreeRises_ClimbedWithoutStall | STALE-ENGINE | high | RED | `Assert.True(frames[^1].X > 300f, ...)` | Listed in §5 B (:72). The map is 22 cols = 242 px, yet the run must end past x = 300. Stale pin. Held. | held (red) |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:92` | DuckUnderProtrusion_AtSpeed_PassesThrough | STALE-ENGINE | high | RED | `Assert.True(f.Y > 42f, ...)` | Listed in §5 B (:92). The "gap 32px" protrusion is now a 22 px gap, smaller than the crouched body, and the x and y windows are 16 px literals. Stale pin. Held. | held (red) |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:113` | TunnelRun_TwoHigh_EnterTraverseExit | STALE-ENGINE | high | RED | `Assert.True(f.Y > 74f, ...)` | Listed in §5 B (:113). The "gap 32" tunnel is 22 px now, and x > 300 / 330 are past the 264 px map. Stale pin. Held. | held (red) |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:135` | DropIntoTunnelMouth_LandsAndTraverses | STALE-ENGINE | high | RED | `Assert.True(frames[^1].X > 350f, ...)` | Listed in §5 B (:135). The comment admits the recess is "calibrated to today's machinery"; the map is 286 px wide and the assert is x > 350. Held. | held (red) |
| `MTile.Tests/Sim/CorridorProbeTests.cs:119` | Staircase45_RiseCornerPerColumn | PINNED-NUMBER | medium | RED | `Assert.Equal(2, c.FloorCornerCount);` (Actual 3) | The fixture has 3 one-tile risers inside the 6-column horizon (dump: corners at x = 88, 99, 110). The probe reports one corner per riser, which is what the test name says. The `2` is a 16 px-era count (the "mechanical rebuild" left it). BACKLOG §5 cluster B (`CorridorProbeTests.cs:119`). Reading: stale pin, not a broken rule. Rewrite candidate: yes (count = risers whose column is within the horizon and window, derived from CorridorHorizonColumns/CorridorWindowUp/T). | held (red) |
| `MTile.Tests/Sim/CorridorProbeTests.cs:157` | ThreeBlockWall_TruncatesTallRise | PINNED-NUMBER | high | RED | `Assert.Equal(CorridorTruncation.TallRise, c.Truncation);` | At 11 px, 3 tiles = 33 px < `CorridorMaxRise` 42 (config, body-relative px, deliberately not scaled), so the probe correctly measures the wall as a rise. At 16 px it was 48 > 42. BACKLOG §5 cluster B (`:157`). Stale tile-count pin; the probe is right. Rewrite candidate: yes (wall height = `floor(CorridorMaxRise/T)+1` tiles). Not deletable (BACKLOG §5). | held (red) |
| `MTile.Tests/Sim/FoldScenarioTests.cs:142` | OneHighLedgeUnderCeiling_HoldRight_HonestBonk_NoHalfScramble | STALE-ENGINE | medium | RED | `Assert.True(minY > noRiseFloor, $"half-scramble: stalled body lifted to y={minY:F1}")` | BACKLOG §5 cluster B, do not delete. It has the same arithmetic bug as TwoHighWall: the trx minY 67.8 is exactly the standing rest, so there is no lift at all. It is also stale. The elective R1/R0 latch it pins (ELECTIVE_REFUSAL_NOTE.md:3-6, `AmbientElectiveLatch`) no longer exists in `Character/`. At 11 px the ceiling (row 5, from col 9, y 55–66) is lower than the standing head (≈55), so the body bonks the ceiling's face at col 9 before it reaches the step. The scenario has degenerated into a low-wall bonk. Rewrite: open the ceiling to standing height + <1 tile over the ledge only, and use a StandRest-based threshold. | held (red) |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:75` | BlockAhead_PathClimbsOver | STALE-ENGINE | high | RED | `Assert.True(n > 0, "no path");` | The seed (80, 75) is a 16 px literal and sits inside the row-6 floor (y = 66..77), so `SnapSeed` fails. The bounds (x > 128, "C-obstacle spans 96..144") are 16 px too. **Red:** "no path", a stale pin, not a planner rule break. Listed in BACKLOG §5 cluster B, so it is held for the owner. Rewrite candidate: yes (seed = `HoverY(FloorRow*TileSize)`, bounds from `TileSize`). | held (red) |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:97` | CeilingAhead_PathDucksUnder | STALE-ENGINE | high | RED | `Assert.True(maxY >= 76.4f, $"never ducked: maxY {maxY:F1}");` | Same buried seed (80, 75) and 16 px bounds (76.4, 125). **Red:** "no path", a stale pin. BACKLOG §5 cluster B. Rewrite candidate: yes (derive the duck band from the ceiling face, `Radius` and `HoverY`). | held (red) |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:147` | FreeStandingTwoHighWall_NotWorthClimbing | STALE-ENGINE | high | RED | `Assert.True(minY > 65f, $"climbed the wall anyway: minY {minY:F1}");` | Buried seed (100, 75). The comment prices "FoldRiseCost 6 … 32 px of rise (192)", but RiseCost is now 120 and a 2-high wall is 22 px. The bounds (65, 160 − 6) are 16 px. **Red:** "no path", a stale pin. The goal rule itself ("plan §3.4 revised") may still hold. BACKLOG §5 cluster B. Rewrite candidate: yes. | held (red) |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:186` | SeedVelocity_FixesInitialDirection | STALE-ENGINE | medium | RED | `Assert.True(n > 2, "no path");` | Tests the seed run, which is off by default (`LatticeSeedRunPx` 0; `Plans/LATTICE_SCENARIOS.md:24`) and only forced on for this test. The seed is TileSize-derived (`HoverY`), so the red is not geometry. **Red:** "no path" from an exact-hover seed moving (100, −100) with an 8 px run. The seed-run branch looks broken, but it is unused in game. **Not in BACKLOG §5.** | held (red) |
| `MTile.Tests/Sim/LatticeScenarioTests.cs:137` | Row03_CoveredJump_FarFromEdge_BonksWithoutShuffling | STALE-ENGINE | medium | RED | `Assert.True(minY > 4 * Ts + 10.4f - 2f, "passed the slab: apex y=4.3")` | Same embedded fixture: the body starts overlapping the slab and ends at y = 4.3, above the slab top (33), with only 20 px of dx (the edge is 48 px away). It went up through or over a solid slab rather than bonking. BACKLOG §5 cluster B (`:142`). Reading: stale geometry, not the bonk rule. The ejection itself is routed below as a possible bug. Not deletable (BACKLOG §5). | held (red) |
| `MTile.Tests/Sim/LatticeScenarioTests.cs:211` | Row08_LedgeDrop_FullCarry_NoDive_Rebinds | PINNED-NUMBER | medium | RED | `Assert.True(p.X > 40f + 0.8f * 100f * 4f - 30f, "the ledge grabbed the carry: x=272.7")` | Row 8's rule (full carry, no dive, rebind) is documented, but the carry bound hard-codes a walk of 0.8×100 = 80 px/s. MaxWalkSpeed is now 60 (96d7211, "slow movement 25%"): 40 + 60·4 = 280, and 272.7 includes the fall. The other two asserts (hover rebind, no dive) passed. **Not listed in BACKLOG §5.** Reading: stale pin, the carry is intact. Rewrite candidate: yes (bound = `start + k·MaxWalkSpeed·t`). | held (red) |
| `MTile.Tests/Sim/LatticeScenarioTests.cs:306` | Row13_Landing_ImpactHonest_ThenRebinds | PINNED-NUMBER | medium | RED | `Assert.True(v.X > 70f, "carry did not resume: vx=60.0")` | Row 13. The carry **did** resume: vx = 60.0 is exactly today's MaxWalkSpeed. The 70 bound predates 96d7211, and the impact-honesty and hover asserts passed. **Not listed in BACKLOG §5.** Rewrite candidate: yes (`v.X > 0.9f * MaxWalkSpeed`). | held (red) |
| `MTile.Tests/Sim/LedgePullExitTests.cs:194` | UpPressedAboveTheHang_PullsDirectly | PINNED-NUMBER | medium | RED 1/3 (pressFrame 2) | `Assert.True(pull >= pressFrame && pull <= pressFrame + 1, …)` | The FromAbove pull rule is code-comment only (LedgeStates.cs:304-363). Row 2 was chosen as "just above the hang line" at 1/30 s. At 1/60 s and −280 px/s the body has risen only ~9 px by frame 2, still below the hang line (start 2R below the lip, hang at R below). The press therefore correctly does not pull, and the pull starts at f10 (trx). BACKLOG.md:199 lists this row as red and not investigated; it is a frame-pinned fixture, not a broken rule. Rewrite candidate: yes (press on the first frame the body crosses CornerTopY + R, at ±k px). | held (red) |
| `MTile.Tests/Sim/MantleStateTests.cs:52` | FlushAgainstStep_HoldToward_MantlesOntoTop | STALE-ENGINE | medium | RED | `Assert.True(frames.Any(f => f.State.Contains("Mantle")), ...)` | **Not in BACKLOG §5.** The 3-frame Left-tap choreography is reasoned from `WalkAccel` 3000, `MaxWalkSpeed` 100 and `MantleMaxEntrySpeed` 60; today they are 450, 60 and 36. The sibling test (line 101 comment) also says a 1-tile (11 px) step sits under the 14.4 px standing clearance, so the fold walks up with no maneuver at all. Probably a stale fixture rather than a broken rule, though a 1-tile mantle that can never fire is itself a design question. Rewrite candidate: yes (re-derive the entry from config, or move it to the 2-tile band). | held (red) |
| `MTile.Tests/Sim/ReferencePathTests.cs:141` | LedgePull_ClipDriven_DeliversStandingOnTop | PINNED-NUMBER | high | RED | `Assert.True(pullEnd - pullStart < 15, "pull ran 23 frames — timed out instead of completing")` | The comment says it: "0.5s = 15 frames at dt=1/30". At the canonical 1/60, MaxLipManeuverTime 0.5 s is 30 frames, so a 23-frame pull **completed inside the real cap**. The "timed out" message is the test's own misreading. In BACKLOG §5's 60 fps note and the 2026-11-24 note, where "pull times out at 23 frames" repeats the misreading. The later delivery asserts were never reached, so they are unverified. Rewrite candidate: yes (`SimFrames.FromSeconds(MaxLipManeuverTime, Dt)`). Not deletable (BACKLOG §5). | held (red) |
| `MTile.Tests/Sim/TumbleTechTests.cs:152` | Tumble_JumpNearGround_TechsWithInvulnBounce | STALE-ENGINE | high | RED | `Assert.True(sawTechBounce, "Tech never produced an invuln upward bounce near the ground.");` | Tests the ground tech, removed on 2026-11-13 (`6279b21`; `ReactionStates.cs:119`). That commit message says "Red by design: TumbleTechTests (2)". **Red:** the feature is gone; nothing is broken. **Not in BACKLOG §5.** | held (red) |
| `MTile.Tests/Sim/TumbleTechTests.cs:214` | Launch_IntoWall_TechsOffIt_OnlyWithABufferedJump [Theory ×2] | STALE-ENGINE | high | RED 1/2 (jump: True) | `Assert.True(sawTech, "A buffered jump flying into the wall should wall-tech (invuln).");` | The `jump: True` row tests the wall tech removed in `6279b21`; its red is by design. The `jump: False` row (no tech, the wall slam crush-stuns: `todo_done.txt:224`) is still valid. Rewrite candidate: yes (drop the True row and keep the crush-stun case as a Fact). Not in BACKLOG §5. | held (red) |
| `MTile.Tests/Sim/CorrectorOperationsTests.cs:167` | DropIntoTunnelMouth_TightMouth_RequiresAnticipatoryTuck | STALE-ENGINE | high | skip | `Assert.True(frames[^1].X > 330f, ...)` | The Skip reason names the "StandServo root" and "redirect-only ambient", machinery from the pre-lattice consolidation plan. It is in BACKLOG's skipped table (BACKLOG.md:180, which cites line 187; the method is now at 167). It uses the same 16 px geometry. Skipped, so out of deletion scope. | held (skip) |
| `MTile.Tests/Sim/DiveDrillTests.cs:141` | DivingDoesNotBuryThePlayer (Theory ×2, skipped) | ASSUMED-DESIGN | low | skip | `Assert.True(worst <= 2f * Chunk.TileSize, …)` | "Sinking more than a body-height is not [intended]" is undocumented; the owner deferred it to the game-feel pass. In the BACKLOG §5 deliberately-skipped table, so out of deletion scope. | held (skip) |
| `MTile.Tests/Sim/LatticeCorridorEntryTests.cs:113` | HoldRight_EntersPlanned_WithoutASmack (Theory ×4) | PINNED-NUMBER | medium | green 2/4, skip 2/4 | `Assert.True(r.PeakImpulse <= MaxImpulse, …); Assert.True(r.Route * 2 > r.Lattice, …)` | The rule is documented (Plans/LATTICE_PLANNING_OBJECTIONS.md:63 objection 5; BACKLOG.md:33 §1.12). The two skipped rows are BACKLOG §5 "Deliberately skipped" (BACKLOG.md:185). The thresholds are self-described as "set from the post-fix measurement, 2026-09-05" (MaxImpulse 60, MaxEntryFrames 90). The fixture injects 100 px/s, now 1.67× `MaxWalkSpeed` 60 after the 2026-10-19 slowdown, so the approach is no longer a walk-in. Rewrite candidate: yes (approach at `cfg.MaxWalkSpeed`; keep the Route-majority and phase-pair relation; express the impulse ceiling relative to the step-0 phase-0 run). | held (skip) |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:241` | SeedVelocity_BlockedRunFallsBack | STALE-ENGINE | high | skip | `Assert.True(path[n - 1].Pos.Y < seed.Y - 3f, ...)` | The Skip reason itself says "The seed-run feature it pins is off by default anyway". The seed (100, 81) is a literal. Skipped, so it is not in deletion scope. | held (skip) |
| `MTile.Tests/JumpFromCompressedTests.cs:27` | HeldJump_LandsCleanly_NoDamageNoStun | STALE-ENGINE | high | green | `Assert.True(sawJumping, …); Assert.Equal(postSettleHealth, player.Health)` | The pre-tile-size spawn `(80, 141)` ("Floor top y = 160") was never converted. At TS=11 the only floor row spans y 110..121, so the body starts *below* the terrain and falls into the void. It never lands, so the HP check cannot fail, and `"Jumping"` is satisfied by `DoubleJumpingState`. Triage 59ddb62 converted the sibling test (restY) but not this one. The rule itself is a real regression (header: crush threshold vs jump landing). Rewrite candidate: yes (use `10*TileSize - SimRunner.StandRest` as the sibling does). Do not drop the regression. | rewrite candidate (stale fixture, kept) |
| `MTile.Tests/Sim/CoveredJumpLeftCorridorTests.cs:102` | HoldSpaceOnly_StickingOutOfLeftFacingCorridor_DoesNotFireCoveredJump (Theory ×2) | VACUOUS | high | green 2/2 | `Assert.False(fired, "…no direction held — CoveredJump must not fire.")` | The 59ddb62 triage rescaled the sibling but not this one. startX 80 and 75 are 16 px-era values: the corner is now at 55, so the body is 20-25 px **under** the slab, not sticking out. y = 60.5 is inside floor row 5 (55-66). The "body past exit edge" precondition fails regardless of input, so the direction rule (MAP.md:61) goes unexercised. Rewrite: reuse `Corner ± offset` and the band-midpoint y. | rewrite candidate (stale fixture, kept) |
| `MTile.Tests/Sim/DropdownTests.cs:89` | HoldDown_FullyOnPlatform_DoesNotFireDropdown (Theory ×4) | STALE-ENGINE | high | green 4/4 | `Assert.False(fired, …)` | 16 px-grid geometry. The comments still say "edge=160" and "body.Right = 159.5 … on the platform", but the platform now ends at x=110. Rows 120, 148 and 153.5 spawn the body in open air past the edge, so it falls to the lower floor and Dropdown can never fire. Row 80 spawns it at y=60.5, embedded mid-platform. The user-reported bug is effectively untested. Rewrite candidate: yes (x inside [6, 104], y = 55 − StandRest). Rewrite, don't delete. | rewrite candidate (stale fixture, kept) |
| `MTile.Tests/Sim/DropdownTests.cs:230` | ReleaseDown_BeforeTheEdge_CancelsWithoutGrab | STALE-ENGINE | high | green | `Assert.DoesNotContain(frames, f => f.State.Contains("LedgeGrab"))` | Start (155.5, 60.5) with release at x>156.5 "safely short of x=160" are old-grid values. The platform ends at 110, so the body starts 45 px past the edge in open air and simply falls; no Dropdown or cancel ever happens. The BACKLOG 1.8 "cancel" half is untested. Rewrite candidate: yes (start ≈100, y=35.5, release before x=110). | rewrite candidate (stale fixture, kept) |
| `MTile.Tests/Sim/GroundCheckerWallTests.cs:42` | FallingBesideWall_GroundProbe [Theory ×4] | STALE-ENGINE | high | green 4/4 | `Assert.False(grounded, $"falling beside a wall (gap={gap}) was reported grounded");` | `const float wallLeft = 10 * 16;` is 16 px geometry. The wall (column 10) is really at x = 110..121 and the 12-column map ends at x = 132. The body (center ≈ 155) sits in empty space past the map edge, so "not grounded" holds trivially. The bug it was written for (probe reads the wall's tile top as ground) is not exercised at all. `GroundChecker.TryFind` is live (`EnvironmentContext.cs:422`). Rewrite candidate: yes (`wallLeft = 10 * Chunk.TileSize`; one-line fix that restores a real regression test). | rewrite candidate (stale fixture, kept) |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:122` | FullHeightWall_Bonks | STALE-ENGINE | high | green | `Assert.True(bonk, planner.LastDebug);` | The seed (100, 75) is buried in the floor, so the planner returns `bonk = true, n = 0` from `SnapSeed` failing, not from the wall. The `n > 0` branch with its 16 px bound of 152.5 never runs. It passes for the wrong reason. Rewrite candidate: yes (same rewrite as BlockAhead). | rewrite candidate (stale fixture, kept) |
| `MTile.Tests/Sim/TumbleTechTests.cs:77` | Hitstun_BlocksWallCling | STALE-ENGINE | high | green | `Assert.Empty(violations);` | `const float wallLeft = 10 * 16;` puts the body at x ≈ 155, past the wall (x = 110..121) and the 12-column map edge (132). It can never wall-slide, so "no wall-slide in hitstun" is vacuous. The rule is real (`CODEBASE_OVERVIEW.md:309`; `Character/MAP.md:67`). Rewrite candidate: yes (`10 * Chunk.TileSize`, as Sanity uses). | rewrite candidate (stale fixture, kept) |
| `MTile.Tests/Sim/WallJumpReproTests.cs:40` | FallingFlushAgainstWall_NoArrow_SpacePressed_DoesNotNormalJump | STALE-ENGINE | high | green | `Assert.False(normalJumpFired, ...)` | `const float wallLeft = 10 * 16;` but the wall (column 10) sits at x = 110 at TileSize 11. The body spawns about 45 px from it, past the 12-column map, and falls in open air, so the repro cannot fail (vacuous pass). The regression is legitimate. Rewrite candidate: yes (`10 * Chunk.TileSize`). Prefer a one-literal fix to deletion. | rewrite candidate (stale fixture, kept) |
| `MTile.Tests/Sim/WallJumpReproTests.cs:86` | Scan_GapToWall_VsNormalJump | STALE-ENGINE | high | green | `Assert.False(grounded, ...)` | Same `10 * 16` literal, so no row of the scan ever touches the wall (vacuous). Rewrite candidate: yes (same fix). | rewrite candidate (stale fixture, kept) |
| `MTile.Tests/GroundFrictionTests.cs:38` | BodyOnTileFloor_NoForce_HorizontalVelocityBrakesToZero | PINNED-NUMBER | medium | green | `Assert.True(MathF.Abs(body.Velocity.X) < 5f, ...)` (after 1 frame from 50 px/s) | One-frame kill is derived from a stale `GroundFriction` of 3000; the default is now 2250 (37.5 px/s per frame < 50), yet it still passes (see Batch notes, bug 2). The floor geometry comment ("y = 16") is 16 px-grid. Rewrite candidate: yes (frames = ceil(v / (GroundFriction·dt)), read from config). | rewrite candidate |
| `MTile.Tests/Sim/AvalancheRideTests.cs:455` | JumpNearEndOfWave_AddsJumpOntoAvalancheVelocity (Theory ×6) | PINNED-NUMBER | medium | green 6/6 | `Assert.True(addedUp >= 100f, …)` | The rule is documented (jump in carrier frame, never DoubleJump/WallJump; AVALANCHE_RIDING_V2.md:225-230). "≥100 px/s added" is a literal against the comment's "flat-ground held jump adds ~145", which is a jump-tuning number. BACKLOG 5.23 line 171 already counted one AvalancheRide row red after the air-physics change. Rewrite candidate: yes (measure the flat-ground jump's Δvy in the same test, as line 268 does, and require ≥ ~0.7× of it). | rewrite candidate |
| `MTile.Tests/Sim/BallisticPredictorTests.cs:148` | Landing_FallOntoFlat_HoldRight_SettlesToHover | PINNED-NUMBER | medium | green | `Assert.True(MathF.Abs(frames[f].Y - (RestY + 1.6f)) < 3f, ...)` | Pins pre-shrink numbers: `floorRest = FloorTop - 10.39f` is the old half-height, and "RestY + 1.6" is a hand offset. Today's hover (FloorTop − 20.2) only happens to fall inside ±3. Also asserts `Vx > 30f`. BACKLOG cluster B lists it red; it is green now. Rewrite candidate: yes (hover = floorTop − (Radius − BodyHeightTrim) − FoldHoverOffset, as `LatticePathPlannerTests.HoverY` does; vx bound as a fraction of `MaxWalkSpeed`). | rewrite candidate |
| `MTile.Tests/Sim/CorrectorCrispnessTests.cs:37` | RestSettle_FromSpawn_ReachesExactHoverWithoutBounce | PINNED-NUMBER | medium | green | `Assert.True(settleFrame >= 0 && settleFrame <= 30, ...)`; `endErr < 0.1f` | The hover target is derived from config (`FoldHoverOffset`), but the 30-frame settle and 0.1 px bound are tuning. Rewrite candidate: yes (keep "ends at the derived hover, no sign flip", drop the frame budget). | rewrite candidate |
| `MTile.Tests/Sim/CorrectorCrispnessTests.cs:66` | StopFromWalk_BrakesAtFullDriveAuthority_AcrossStepRates [Theory ×2] | PINNED-NUMBER | medium | green 2/2 | `Assert.True(stopMs <= 35f, ...)`; `stopDx <= 0.25f` | dt-invariance is a legitimate relation, but each row pins absolute ms and px. Rewrite candidate: yes (assert the 60 Hz and 30 Hz stop distances agree, and that the stop takes at most ceil(MaxWalkSpeed / (drive cap·dt)) frames). | rewrite candidate |
| `MTile.Tests/Sim/CorrectorCrispnessTests.cs:102` | LandingWhileWalking_SettlesSmoothlyWithoutDeadBandPingPong | PINNED-NUMBER | medium | green | `Assert.True(tailYRange < 0.15f, ...)`; `Assert.Equal(0, signFlips);` | `signFlips == 0` (no ping-pong) is invariant-shaped. The 35-frame settle, 0.15 px range and `MaxWalkSpeed − 2` speed bleed are tuning. Rewrite candidate: yes (keep the sign-flip and ends-at-hover asserts). | rewrite candidate |
| `MTile.Tests/Sim/CorrectorCrispnessTests.cs:155` | NeutralAndRunningJump_CrispHoldProgression_AndMinimalLaunchDip | PINNED-NUMBER | medium | green | `Assert.True(rises[i] > rises[i - 1] + 2f, ...)`; `minVx8 >= takeVx - 4f` | Longer hold giving a higher jump is a real monotonic rule (MovementConfig.cs:59-70, `MaxJumpHoldTime` 0.12 s, about 7 frames). The +2 px margin and the 4 px/s launch-bleed cap are not documented. Rewrite candidate: yes (keep the monotone relation for holds ≤ MaxJumpHoldTime; drop or derive the bleed cap). | rewrite candidate |
| `MTile.Tests/Sim/CorrectorCrispnessTests.cs:190` | GroundedLowGravityAction_HoldsExactHoverWithoutUpwardSpasm | PINNED-NUMBER | medium | green | `Assert.Equal(0, nonStandingDuringPulse);` / `maxDrift < 0.15f` | No doc says hover is independent of `GravityScale`. It also depends on the Pulse circle gesture (combat input). Rewrite candidate: yes (compare drift against a no-pulse control run rather than 0.15 px). | rewrite candidate |
| `MTile.Tests/Sim/CorrectorCrispnessTests.cs:416` | JumpNearFloatingShelf_DoesNotKillRiseOrFloatMidAir | PINNED-NUMBER | medium | green | `Assert.True(maxMidAirRedirect < 1f, ...)`; `minY < 60f` | The Redirect gate uses the `CornerPlantReach` const, but `minY < 60f` is a literal tied to this terrain and jump height. Rewrite candidate: yes (express it as "rise ≥ k × the open-field jump rise from a control run"). | rewrite candidate |
| `MTile.Tests/Sim/CorrectorCrispnessTests.cs:455` | FastArcOverLedgeLip_StaysAirborneUntilStandingEnvelope | PINNED-NUMBER | medium | green | `Assert.True(vxAtY41 >= 100f, ...)`; `firstStandY >= ledgeHoverY - 4.5f` | It starts at vx 110, above `MaxWalkSpeed` 60 and `MaxAirSpeed` 54, then asserts at least 100 px/s survives. The 4.5 px envelope is a literal. Rewrite candidate: yes (vx ≥ entry vx − ε, and the envelope from `StandingProbeSlack`). | rewrite candidate |
| `MTile.Tests/Sim/CorrectorCrispnessTests.cs:491` | HandProbes_RespectFacingDirection_AndTightReach | PINNED-NUMBER | medium | green | `Assert.False(pushLBack, "Wall 9 px behind ...")` | The literal 9, 6 and 10 px probe distances sit against `CornerPlantReach` 15 and the push reach. The facing rule itself is written only in this test. Rewrite candidate: yes (derive the distances from the reach consts). | rewrite candidate |
| `MTile.Tests/Sim/FoldLatticeEngineTests.cs:101` | BumpyTunnel_HoldRight_TraversesAtSpeed | PINNED-NUMBER | low | green | `Assert.True(avg > 55f, …)` | The rule is documented (LATTICE_PATH_PLANNER.md:768, §7 scenario 1; CORRECTOR_CONSOLIDATION_PLAN.md:196 "≥ speed threshold"), and the geometry was rebuilt for 11 px in 59ddb62. The 55 px/s floor is a literal from the original 16 px test (the doc quotes 97 px/s) and does not follow the ×0.8 slowdown. Rewrite candidate: yes (avg > k·MaxWalkSpeed). | rewrite candidate |
| `MTile.Tests/Sim/FoldScenarioTests.cs:180` | LipStepOff_FallIsBallistic | PINNED-NUMBER | medium | green | `Assert.True(dvy > 6f && dvy < 14f, …)` | Ballistic step-off is documented (CORRECTOR_CONSOLIDATION_PLAN.md:194; BACKLOG.md:195 names it as kept green via `CorrectorAirSpeed`). But the band encodes "gravity step = 10", and with `FallGravityScale` 0.7 the real step is ≈7, 1 px from the lower edge. Rewrite candidate: yes (expected dvy = g·FallGravityScale·dt ± small ε, read from config). | rewrite candidate |
| `MTile.Tests/Sim/MantleStateTests.cs:109` | WalkIntoStep_At60fps_DeliversOnTop | PINNED-NUMBER | medium | green | `Assert.True(frames.Any(f => f.Y < 14f && f.X > 128f), ...)` | The outcome contract is legitimate (comment at :104-107), but 27 / 14 / 128 are 16 px-grid literals: 128 is the old lip, 8·16, while the lip is now 88. Rewrite candidate: yes (`lipX` and `stepTopY` from TileSize, as the siblings do). | rewrite candidate |
| `MTile.Tests/Sim/ReferencePathTests.cs:208` | Dropdown_ClipDriven_SlipsOffAndLandsNearTheWall | PINNED-NUMBER | low | green | `Assert.True(last.X > DropEdgeX && last.X < DropEdgeX + 50f, …)` | The rule ("the slip-off must not fling", DropdownExitVelMult) is grounded only in a code comment and config; the 50 px window is a hand number. Rewrite candidate: yes (bound the landing x from DropdownExitVelMult × fall time). | rewrite candidate |
| `MTile.Tests/Sim/StairClimbTests.cs:124` | RegularFlight_IsOneStairClimb_AtHoverHeight_NotAChainOfVaults | PINNED-NUMBER | medium | green | `Assert.True(hMean >= 15f …); Assert.True(hMin >= 12f …); Assert.True(vyMin > -130f …); Assert.True(… topFrame * Dt < 4f …)` | Added with StairClimbState in c16d5ad. "One state owns the flight" is stated only in code and commit (weak). The hover 15/12 px, the -130 px/s spike and the 4 s bound are measured feel numbers. It went red after the 2026-10-19 slowdown (BACKLOG.md:208) and green again in the resource refactor (MOVEMENT_RESOURCE_MODEL.md:1041), which shows it moves with tuning. Rewrite candidate: yes (derive the hover floor from `FoldProfile.Stairs`'s hover offset; keep the single-state assertion; express the time bound relative to MaxWalkSpeed). | rewrite candidate |
| `MTile.Tests/JumpingStateTests.cs:21` | Jump_FromFlatStaticGround_SetsVyToJumpVelocity | STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(frames[jumpFrame].Vy - expectedVy) < 5f, …)` with `expectedVy = JumpVelocity + (JumpHoldForce+600)·dt` | The ground jump no longer uses JumpVelocity or JumpHoldForce. It is the corrector Jump channel (`JumpPushForce`/`JumpTopSpeed`; MovementConfig.cs:64-66, Character/MAP.md:95 "drive CoveredJump phase 2" only). The test passes only because the channel's first frame happens to land within 5 px/s of the old formula. Rewrite: derive the bound from JumpTopSpeed relative to the source. | flagged (rewrite suggested) |
| `MTile.Tests/Sim/ClimbArbitrationTests.cs:50` | JumpPress_InsideClimbTriggerWindow_JumpWins | STALE-ENGINE | medium | green | `Assert.True(firstManeuver.State.Contains("Jump"), …)` | The rule is real (MovementPriorities.cs:99-103: the player's jump beats the climb at a lip), but the fixture is untouched 16 px geometry from bea651c (2026-07-28). On the 11 px grid the spawn (102,27) is inside the step block (x≥88, y 22–33). Also, `Contains("Jump")` matches `ArcJumpState`, a climb-family state, so the test cannot detect the bug it guards. Rewrite candidate: yes (TS-derived step, spawn at `SimRunner.StandRest`, assert the first maneuver `is JumpingState`/`RunningJumpState` by exact name). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/CorrectorExperimentsTests.cs:60` | Vault_FiresAcrossRunningSpeedBand | STALE-ENGINE | medium | green 4/4 | `Assert.True(vaulted, …); Assert.True(delivered, …)` | 16 px literals ("trigger distance is 32", X>140, Y<12). The spawn (64,24) overlaps the floor. It passes only because the 16 px window happens to cover the 11 px step top. BALLISTIC_CORRECTOR_PLAN.md:56,330 says feasibility replaces speed bands, so "fires across the band" is a legitimate claim. The entry speeds 80–200 predate the ×0.8 slowdown. Rewrite candidate: yes (TS-derived step and delivery window, speeds as fractions of MaxWalkSpeed). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/DropdownTests.cs:134` | HoldDown_HangingOverRightEdge_SlidesRight (Theory ×4) | STALE-ENGINE | medium | green 4/4 | `Assert.True(last.X > startX + 1f, …)` | Same X rows as line 39 but with the un-fixed y=60.5. Per the triage comment, that embeds the body in the corner, and overlap resolution pushes it sideways into open air, i.e. rightward. It probably passes regardless of Dropdown's direction logic, so the standstill direction-confusion regression is masked. Rewrite candidate: yes (y=35.5 as in line 39). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/DropdownTests.cs:296` | HoldDown_HangingOverLeftEdge_SlidesLeft (Theory ×4) | STALE-ENGINE | medium | green 4/4 | `Assert.True(last.X < startX - 1f, …)` | X values are correct for the new grid, but y=60.5 embeds the body in the platform's left corner. As with line 134, the overlap push alone probably produces the slide. Rewrite candidate: yes (y=35.5). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/FoldLatticeEngineTests.cs:263` | Cost_TunnelStep | STALE-ENGINE | medium | green | `Assert.True(lattice < 2000.0, …)` | Renamed from `Cost_TunnelStep_LatticeVsRef` in e71afd1 after its comparison engine was deleted; the comment still says "lattice vs ref". It uses the OLD 3-tile/mod-4 tunnel, which BumpyTunnel's own comment (line 92-97) says no longer fits the 33 px body at 11 px. It probably times a body stalled at the mouth rather than the course it names. Its only content is a 2 ms ceiling. Rewrite: reuse BumpyTunnel's 11 px terrain, or drop it in favour of MTile.Bench. | flagged (rewrite suggested) |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:263` | Determinism_RepeatSolvesIdentical | VACUOUS | medium | green | `for (int i = 0; i < n1; i++) Assert.Equal(path[i].Pos, path2[i].Pos);` | A legitimate invariant, but the seed (100, 75) is buried, so both solves return n = 0 with bonk, and an empty path is compared with an empty path. Rewrite candidate: yes (seed at `HoverY`, plus terrain with a block so the DP actually runs). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:392` | Time | VACUOUS | medium | green | `Assert.True(sw.Elapsed.TotalMilliseconds * 1000.0 / N < 1000.0, "over 1 ms/solve ...")` | Labelled "TEMP EXPERIMENT (phase-1 gate)". It times the buried-seed early return (seed (100, 75)), not a real DP, so the 1 ms budget can't fail. A wall-clock assert also has no place in a unit group. Rewrite candidate: yes (move it to `MTile.Bench`, as plan §6 says). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/LatticeScenarioTests.cs:120` | Row03_CoveredJump_NearEdge_RisesOutDiagonally | STALE-ENGINE | medium | green | `Assert.True(xAtMin > SlabEdgeX + 6f, …)` | Row 3 is documented, but the fixture is pre-tile-size. Slab row 3 over floor row 6 leaves 22 px, and `OnFloor` puts the centre at 45.6, so the body (y ∈ [−12, +7.2]) spans 33.6-52.8 and overlaps the slab (33-44) by ~10 px. "Rises out" may be depenetration, not the bevel escape. Also MOVEMENT_RESOURCE_MODEL.md:332-337 records "Drive has no look-ahead" as unresolved. Rewrite: a 3-high slab (or a crouch start) so the body fits. | flagged (rewrite suggested) |
| `MTile.Tests/Sim/SpeedInvariantTests.cs:171` | VaultCourse_HoldingJump_NeverRocketsPastTheCap | STALE-ENGINE | medium | green | `Assert.Empty(violations)` | The rule is legit (b5c417b rocket class, BACKLOG 1.19). The start (12, 72) is 6 px inside the floor row (floor top 66 at TS=11; it was 24 px above the old 96). There is no progress assertion, so a body that never runs the vault course passes. Rewrite candidate: yes (start at 66 − StandRest; assert the course is traversed). Never delete. | flagged (rewrite suggested) |
| `MTile.Tests/Sim/SpeedInvariantTests.cs:181` | VaultCourse_PlainRun_StaysInsideAllBounds | STALE-ENGINE | medium | green | `Assert.Empty(violations)` | Same fixture defect as line 171. BACKLOG 1.21. Rewrite candidate: yes (same). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/SpeedInvariantTests.cs:189` | BumpyCorridor_FoldChannels_StayInsideAllBounds | STALE-ENGINE | medium | green | `Assert.Empty(violations)` | Start (24, 74) is 8 px inside the floor row (floor top 66). No progress assertion. Rewrite candidate: yes (same). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/SpeedInvariantTests.cs:197` | FastApproach_LipTimingDemand_IsCappedAtTheAssistBound | STALE-ENGINE | medium | green | `Assert.Empty(violations)` | Start (40, 56) is inside the floor (floor top 55), and the body bottom is ~8 px deep. The 150 px/s "sprint" is 2.5× the current walk cap; that is fine for a growth-only invariant. The lip-timing term it names belongs to the climb trigger probe (BallisticPredictor), which is still live. Rewrite candidate: yes (StandRest start; assert the step is reached). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/StairClimbTests.cs:218` | Disabled_FallsBackToTheVaultChain | STALE-ENGINE | medium | green | `Assert.Contains(frames, f => f.State == "ParkourState")` | Exercises a non-shipped configuration. Tests run code defaults (`ParkourEnabled` = true), but configs/movement_config.json:56 ships `ParkourEnabled: false` (BACKLOG.md:214 records the mismatch). With the shipped tuning the fallback cannot be Parkour. Rewrite candidate: yes (assert any climb-family state: Parkour, Mantle or ArcJump). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/StandingJitterTests.cs:131` | SproutGrowsUpUnderStandingPlayer_LogsBodyYTrace | STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(dy) < 12f, ...)` | The 12 px "snap" threshold dates from 16 px tiles. A full one-tile snap is 11 px now, so the test cannot catch the bug it is named for, and `NoDropAtFinalizeFrame` covers the same case. Rewrite candidate: yes (threshold below TileSize/2). | flagged (rewrite suggested) |
| `MTile.Tests/Sim/TumbleTechTests.cs:114` | HeavyAirborneHit_Tumbles_AndDoesNotWallCling | STALE-ENGINE | medium | green | `Assert.True(sawTumble, "Airborne launch in hitstun should have entered TumbleState.");` | Same `10 * 16` wall, so the no-cling half is vacuous. The tumble half is real. Rewrite candidate: yes (same one-line fix). | flagged (rewrite suggested) |
| `MTile.Tests/JumpingStateTests.cs:63` | Jump_WithPreExistingUpwardVelocity_OverwritesInsteadOfAdding | STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(frames[jumpFrame].Vy - expectedNew) < 20f, …)` | Same retired formula. The relational half (`> 100` away from the additive value) is legitimate: the rise is relative to the source surface (MOVEMENT_RESOURCE_MODEL §11). Keep that half and drop the formula. | flagged |
| `MTile.Tests/Sim/AvalancheRideTests.cs:173` | RelativeSteering_HoldRight_ShiftsAlongWaveFrame | VACUOUS | medium | green | `Assert.False(float.IsNaN(dNeutral.X) \ | \|float.IsNaN(dSteered.X))`|The only assertion is NaN on the final displacement, which the AngleSweep rows already cover. The plan's actual rule (AVALANCHE_RIDING_V2.md:109 "shifts position along the wave frame while retaining most of the transport ratio") is not asserted. Its value is diagnostic output. | flagged |
| `MTile.Tests/Sim/AvalancheRideTests.cs:211` | JumpInheritance_FlatVsLiveRide_ReportsVelocity | VACUOUS | medium | green | `foreach (var s in ride) Assert.False(float.IsNaN(s.Vel.X) \ | \|…)`|NaN-only; the comment says "don't assert sign/magnitude". The real assertion is in JumpMidRide_LaunchesInCarrierFrame (line 268), which supersedes it. | flagged |
| `MTile.Tests/Sim/BallisticPredictorTests.cs:55` | AirborneCoast_HoldRight_MatchesSimRunner | STALE-ENGINE | medium | green | `AssertParity(frames, samples, from: 0, count: H);` | Checks that `BallisticPredictor.Predict` matches the sim tick for tick. `Predict` drives only the `Game1.cs:2253` debug coast overlay; the climb trigger uses `PredictGuided`, which does not share this air branch. The check catches overlay drift, not anything that drives the game. Keep it only if the overlay matters. | flagged |
| `MTile.Tests/Sim/BallisticPredictorTests.cs:76` | AirborneCoast_NoInput_DragBrakesToMatch | STALE-ENGINE | medium | green | `AssertParity(frames, samples, from: 0, count: H);` | Same as above, with no input held. | flagged |
| `MTile.Tests/Sim/BallisticPredictorTests.cs:108` | GroundRun_SteadyState_HoldsHoverBandAtWalkSpeed | STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(samples[k].Pos.Y - f.Y) < 4f, $"k={k}: coast y ... diverged from live ...")` | The vx ≈ `MaxWalkSpeed` half duplicates `GroundRun_WalksAtConfiguredSpeed`. The unique half is coast proximity of the debug-only `Predict`. BACKLOG §5 cluster B lists it red; it is green now, so that row is stale. | flagged |
| `MTile.Tests/Sim/BumpyTunnelSpeedTests.cs:15` | HoldRight_BumpyCorridor_Trace | VACUOUS | medium | green | (none) | The header says "Diagnostic — no asserts". It fails only on an exception. Downgraded to medium because `Plans/MOVEMENT_RESOURCE_MODEL.md:671,866` records its 115 px/s output as a refactor regression trace. Rename it to `Zzz*` rather than delete it. | flagged |
| `MTile.Tests/Sim/CorrectorCrispnessTests.cs:373` | AirJumpStates_DoNotClaimLegsResource | ASSUMED-DESIGN | medium | green | `Assert.False(new DoubleJumpingState().Uses.Has(MovementResource.Legs));` | Contradicts Plans/MOVEMENT_RESOURCE_MODEL.md:798, whose table gives DoubleJump and WallJump `Uses` = Legs, Hands. The code (JumpStates.cs:159, WallStates.cs:158) says Air\|Hands. Either the doc is stale or this pins an undocumented change (Batch notes, bug 4). | flagged |
| `MTile.Tests/Sim/DiveDrillTests.cs:183` | SuiteDefaultsUnderstateTheShippedPlayerMass | SNAPSHOT | medium | green | `Assert.True(shippedMass >= defaultMass, …)` | The comment says "it is a measurement". It pins a relation between a code default and a shipped config number with no rule behind it, so a legitimate mass retune would turn it red. Not a movement test. | flagged |
| `MTile.Tests/Sim/LatticePathPlannerTests.cs:217` | SeedVelocity_SlowIsNotForced | STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(path[i].Pos.Y - seed.Y) <= 5f, ...)` | Tests the off-by-default seed run. Below `SeedRunMinSpeed` it reduces to FlatWalk's hover-band check, so it mostly duplicates FlatWalk. | flagged |
| `MTile.Tests/Sim/StairClimbTests.cs:149` | TwoColumnTreads_KeepTheClimbAcrossTheWholeTread | ASSUMED-DESIGN | low | green | `Assert.All(middle, f => Assert.Equal("StairClimbState", f.State))` | That a 2-wide-tread (~27°) flight is StairClimb's territory, and never a walk or vault, is stated nowhere but this test and c16d5ad. Plausible, but undocumented. | flagged |
| `MTile.Tests/Sim/TwoHighCorridorEntryTests.cs:30` | Measure_GeometricClearance_AndPlannerReach | VACUOUS | medium | green | `Assert.True(maxY > minY, "Fixture must physically fit the current body.");` | The header says "Diagnostic experiments, not acceptance gates". Its only assertion is a fixture check. Medium, not high, because `Plans/TWO_HIGH_CORRIDOR_ENTRY_REPORT.md:3,71` and `LATTICE_PLANNING_OBJECTIONS.md:9` cite it as the evidence probe; rename to `Zzz*` rather than delete. | flagged |
| `MTile.Tests/Sim/TwoHighCorridorEntryTests.cs:62` | Measure_StepAndJumpEntrySensitivity | VACUOUS | medium | green | `Assert.Equal(97, summary.Count);` | Asserts only its own row count. It writes about 97 CSV/JSON files to `$TMP/mtile-corridor-entry` on every movement-group run. Same doc citation; rename to `Zzz*`. | flagged |
| `MTile.Tests/Sim/TwoHighCorridorEntryTests.cs:87` | Measure_MarginAblations_AndCrouchControl | VACUOUS | medium | green | `Assert.Equal(49, summary.Count);` | Asserts only its row count. Its "qp-margin" ablation edits `CorrectorMargin`, which now feeds only the maneuver probe. Same doc citation; rename to `Zzz*`. | flagged |
| `MTile.Tests/Sim/AvalancheForecastTests.cs:90` | ZzzAvalancheForecastCost.Cost_OnDuelStage | VACUOUS | high | not run | (none) | A timing printout with no assertion. It is a `Zzz` probe, so it is out of deletion scope. | out of scope (Zzz) |
| `MTile.Tests/Sim/JumpExitSweepTests.cs:302` | Zzz_Trace [Theory ×6] | VACUOUS | high | not run | (none) | A trace tool with no assertion. `Zzz`, so out of scope. | out of scope (Zzz) |
| `MTile.Tests/Sim/JumpExitSweepTests.cs:325` | Zzz_PrintSweep | VACUOUS | high | not run | (none) | A printout with no assertion. `Zzz`, so out of scope. | out of scope (Zzz) |

## General patterns

1. **Unfinished 16→11 px triage is the dominant defect, and on the green side it is silent.**
   59ddb62 converted *some* methods in a file and left their siblings on old-grid literals. A
   negative assertion ("must NOT wall-cling", "must NOT fire Dropdown", "not grounded") cannot
   fail once the fixture no longer reaches the scenario, so these tests pass while guarding
   nothing:
   - `wallLeft = 10 * 16` in GroundCheckerWall, TumbleTech ×2 and WallJumpRepro ×2;
   - spawns below the floor or past the platform edge in JumpFromCompressed, Dropdown ×4,
     SpeedInvariant ×4, ClimbArbitration and CoveredJumpLeft;
   - the buried planner seed in LatticePathPlanner FullHeightWall, Determinism and Time.

   `10 * 16` still appears in 4 other files outside this scope (FallingImpactDamage,
   SandImpactDamage, Bounce:272, PracticeBall). They may have the same problem.
2. **Hex-era and pre-shrink rest offsets.** "Standing rest" is written as `2R` = 24 or
   `R(1+sin60°)` = 22.4 where the real value is `SimRunner.StandRest` = 20.17. This puts spawns
   2–4 px off and makes "on top" cuts unreachable (DeliberateClimb, ArcJump, Mantle,
   StandingJitter).
3. **Unconverted 1/30 s frame windows** in Bounce, ReferencePath, the LedgePullExit press
   frames, CorrectorExperiments' 120-frame budget and JumpExitSweep. The fix is mechanical:
   derive them from seconds.
4. **Pins on the 2026-11-03 walk slowdown** (`MaxWalkSpeed` 60) in LatticeScenario Row01, Row08
   and Row13, JumpExitSweep `Running` (vx > 90), and LatticeCorridorEntry (approach at
   100 px/s).
5. **Substring state matching hides failures.** `State.Contains("Jumping")` matches
   `DoubleJumpingState`, and `Contains("Jump")` matches the climb-family `ArcJumpState`. That is
   how JumpFromCompressed passes while free-falling and why ClimbArbitration cannot detect its
   own bug. Compare state names exactly.
6. **Tests of configurations the game does not ship.**
   - `ParkourEnabled` is `false` in `configs/movement_config.json:56` but defaults to `true` in
     code, so StairClimb `Disabled_FallsBack…`, Mantle `RunningApproach…` and
     CorrectorOperations `VaultChain` validate a state players never see.
   - The seed run and `CorrectorScenario` "redirect-traction" are also off in the game.
7. **Mechanism names that outlived the mechanism.**
   - JumpingStateTests asserts the retired `JumpVelocity + JumpHoldForce` impulse formula. It
     passes because the new jump channel's first frame happens to land near it.
   - Headers still describe `ManeuverChannelPrev` anchors, the "ref" engine, `AmbientElectiveLatch`
     and the tumble tech.
8. **Sub-pixel crispness pins.** All of `CorrectorCrispnessTests` arrived in the bulk checkpoint
   0d31a44 and pins bounds of 0.1 px, 0.15 px and 35 ms around legitimate relations. These are
   rewrite candidates, not deletions.
9. **Where it is clean.** SwimmingFluid, TerrainFluid, TerrainForestTrunk, AvalancheWall,
   CorrectionSolver and most of the ledge suites trace row by row to a written plan (the TODO
   Group D plan, the avalanche plan, LEDGE_PULL_INPUT_MATRIX.md), and the CorrectionSolver tests
   are pure oracles. LatticeScenario rows 15–17 (a corrector-off control run plus a relational
   assert) are the best template for rewriting the pinned rows.

## Findings to route to the bug sweep (from tests, not acted on)

**Probably real:**
- **Test-host config leak.**
  `GroundFrictionTests.MovementConfig_LoadFromStaleJson_KeepsGroundFrictionDefault` calls
  `MovementConfig.Load` on `{"WalkAccel": 3000, …}` and never restores it. Every later test in
  the process walks at 6.7× acceleration, so results can depend on test order. This contradicts
  `ConfigLayoutTests.cs:117-119`, which says nothing in the test host calls `Load`.
- **Diagonal sprout carry has lost its horizontal component.** `SproutLiftJumpTests`
  `DiagonalGrowth` is newly red because TerrainCarried never enters. `SingleDiagonalBlock`
  reaches dx 1.4 and `DiagonalEruptionStream` reaches dx 0.0.
- **`MantleVaultArcSweepTests` ×2 are red** on a documented phase-3 climb-delivery rule. Not in
  §5.
- **`LedgePullExitTests.JumpPlusAwayMidPull_BailsAsWallJump` never wall-jumps,** although
  LEDGE_PULL_INPUT_MATRIX row J records that as a "keep" decision. Separately, Space + inward
  from the hang does not land on top, against matrix:46.
- **Jump out of ParkourState launches 5 frames late** on the vault's first frame
  (`JumpExitSweepTests` Parkour rows), against the 2-frame rule from fix 3d34de4.
- **`LandingContinuityTests`: an animator contact's weight rises 0.26 in one frame,** above the
  0.21 `ContactEngageTime` cap.
- **Possible upward ejection through a solid slab** (`LatticeScenarioTests.Row03_Far`). A body
  that overlaps a one-tile slab by ~10 px ends above it (y 4.3, slab top 33) instead of being
  pushed down into the 13 px of free space below.
- **`StandingJitterTests.StackedSproutChain` is red.** It may be a regression of the
  sprout-handoff Δvy fix (MOVEMENT_RESOURCE_MODEL.md:1037).
- **Friction may be stronger than documented.** A 50 px/s body brakes to under 5 px/s in one
  step, but CODEBASE_OVERVIEW.md:153 caps the per-step Δv at `friction·dt` = 37.5. Friction may
  be applied twice.
- **The seed-run branch of `LatticePathPlanner` returns no path** from an exact-hover seed. It
  is off in the game.

**Regressions now unguarded** (each fixture is stale, so a regression would go unseen):
- GroundChecker beside a wall
- hitstun blocks wall cling
- the wall-jump flush-against-wall repro
- Dropdown "fires too eagerly on the platform" (user-reported)
- the Dropdown standstill slide direction
- the BACKLOG 1.8 early-release cancel
- the jump-landing crush HP check
- SpeedInvariant course traversal (no progress assert, and the start is inside the floor)
- the ClimbArbitration jump-beats-climb rule
- the JumpExitSweep ledge and mantle rows

**Design and config questions:**
- `MaxAssistRiseSpeed` is still derived from `JumpVelocity`/`JumpHoldForce`, which no longer
  drive the ground jump.
- `CorridorMaxRise` 42 px is about 3.8 tiles at 11 px.
- With the 33 px ground jump, a 1-wide hole ~42 px overhead can no longer be threaded
  (`CorrectorHoleJumpTests`).
- `LatticeScenarioTests.Row18`'s skip reason describes a live speed-cap violation: the
  double-jump leg lift re-arms on pillar tops while rising at 210 px/s.

**Doc contradictions:**
- `Plans/MOVEMENT_RESOURCE_MODEL.md:798` gives DoubleJump/WallJump `Uses` = Legs|Hands, but the
  code and a test say Air|Hands.
- `Character/Corrector/MAP.md`'s trap says `FreeRollout` is gravity-only, but it now includes
  `ExternalAccel`.
- `LedgeStates.cs:377` says the climb passive is 46; `MovementPriorities.cs` says 29.
- `Plans/TODO_GROUP_D_PLAN.md` contradicts three trunk tests:
  - it says Up = cling, but the trunk slides down;
  - it says Up gives a vertical jump-climb, but there is a lateral kick;
  - it says IgnoreTiles bodies skip z-drag, but they get scaled drag.
- BACKLOG 1.22 and MOVEMENT_NIGHT_PLAN say `ArcJumpRunSpeed` is 50; the config is 30.
- BACKLOG.md:195 cites the deleted `CorrectorAirSpeed`.
- `LATTICE_SCENARIOS.md` still describes 16 px tiles and the removed `FoldEngine`.
- `CORRIDOR_MANEUVER_PLAN.md` and `ARBITRATION_CLEANUP_PLAN.md` moved to `Plans/Archive/`, but
  code and test headers still cite them at the old path.
- A deep-water swimmer reaching a 1-tile bank exits via Mantle, not the SurfaceHop that
  TODO_GROUP_D_PLAN specified. The decision is recorded only in commit 27c5260.

## BACKLOG §5 drift (for whoever updates it)

**Listed red but green on 806e83d:**
- `BallisticPredictorTests` ×3 (clusters B and D)
- `CorrectorLedgerTests.Landing`
- the `JumpExitSweep` ArcJump row
- `LatticeScenarioTests.Row02`
- `Row17(into: True)`
- `CorrectorSnapshotTests.CorrectorCost`
- `SproutLift_CarriesStandingPlayer_SmoothlyOneTile`
- `LedgeGrabFlickerTests.FallTowardTallPillar`
- `LedgePullExitTests.PullTimeout`
- `DeliberateClimbTests.RunningIn_WithoutUp` (the red one is `RunningIn_WithUpHeld_ArcJumpsTheStep`)

**Red but not listed:**
- `LatticeScenarioTests.Row08` / `Row13`
- `JumpExitSweep` LedgeGrab / LedgePull / Mantle
- `LatticePathPlannerTests.SeedVelocity_FixesInitialDirection`
- `TumbleTechTests` ×2
- `CorrectorHoleJumpTests` ×5 rows
- `CorrectorExperimentsTests.FlagOff…`
- `MantleVaultArcSweepTests` ×2
- `MantleStateTests.FlushAgainstStep…`
- `StandingJitterTests` ×2
- `SproutLiftJumpTests.DiagonalGrowth`

**Skipped but not in the skipped table:** `LatticeScenarioTests.Row11` and `Row18`.

**Wrong descriptions:**
- The cluster-A note for `Vault_DtInvariantDelivery` ("only dt=0.0167 fails") is wrong: both
  rows fail.
- `CorrectorOperationsTests:187` in the skipped table is now at line 167.

## Incidental matches (not classified here)

The group filter is a substring match on the fully qualified name, so these 105 rows in 58
classes also run in `movement`/`corrector`. They belong to other subsystems' audits:
- **Bot classes:** `BotManeuver*`, 89 rows, 8 red, which is BACKLOG §5's "plants base" table.
- **Animation:** `Anim*`, `CharacterAnimator`, `ClipFallback`, `StairAnimation`,
  `ParkourGripSolver`.
- **Combat**, already covered by the pilot: `AttackRecoil`, `CombatHitstun`,
  `CombatNeutralInteraction`, `Dash`, `Grab`, `GroundedForActions`, `HitEviction`,
  `HitResolver`, `RecoveryTransition`.
- **Terrain:** `TerrainLayer*`, `TerrainRollback`, `TerrainZLayer`, `BlockOwnership`,
  `SpikeOverlayCrystalWave`.
- **Enemies:** DiveBird, Frog, Prism, Quillback, Spearman.
- **Others:** `SimulationTests`, `SimulationCameraView`, `PlayerImpactByVelocity`,
  `SproutSpeed`, `PlantChannel`, `FighterCost`, `HoverTargetStage`, `IslandStageBackdrop`,
  `CombatEffectsPolish`, `TutorialDummy`, `TwoPlayerStep`, and `SweepCombatSpec*`.

Red or skipped among them:
- `GrabTests.Throw_IntoWall_Bounces_NotPinned`
- `SimulationTests.HoldSpaceRight_CoveredJumpOutOfTunnel` (red; it went green on 2026-09-04 per
  §5 and is red again)
- the `BotManeuverAvalanche*` rows
- 2 skips

`AnimTrunkClipTests` matches "Trunk" and `BotManeuverBetLedgerTests` matches "Ledge"; both are
accidental. Consider anchoring those terms in `scripts/test-group.py`.

## Appendix A: full per-test classification

These are the five classifier tables, verbatim, in batch order. A row's `action` is in the
SUSPECT table above. Where a reason here differs from the SUSPECT table, the SUSPECT table's
action column is the auditor's final call.

### MTile.Tests/Animation/LandingContinuityTests.cs — class LandingContinuityTests — 1 method

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 27 | SteadyRun_DrawnRootNeverJumps_AndContactsRampIn | KEEP-REGRESSION | – | RED | `Assert.True(maxRise <= ramp + 1e-4f, $"a contact's weight rose {maxRise:0.00} in one frame (cap {ramp:0.00})")` | Pins the landing-jerk fix of `bc82dce`. The cap is read from `AnimSolverConfig.ContactEngageTime`; the δ < 2.5 px bound is a measured tolerance (~2.1 px). **Red:** "weight rose 0.26 in one frame (cap 0.21)". BACKLOG §5 lists it among the reds after the 2026-10-19 slowdown, not in clusters A–D. The cap comes from config, so this looks like a real break of the engage-ramp rule, not a stale pin. |

### MTile.Tests/Sim/AvalancheForecastTests.cs — class AvalancheForecastTests (2) + ZzzAvalancheForecastCost (1) — 3 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 47 | Forecast_MatchesReality_AndRewindsExactly [Theory ×3] | KEEP-INVARIANT | – | green 3/3 | `Assert.Equal(twin.Checksum(), sim.Checksum());   // the look-ahead left no trace` | The render-side look-ahead leaves the sim bit-identical and predicts exactly the cells the wave claims. Holds whatever the tuning. |
| 73 | Update_MutesPresentationWhileForecasting | KEEP-INVARIANT | – | green | `Assert.Empty(log.Pending); Assert.False(log.Muted);` | The forecast emits no presentation events and restores the mute flag. An API contract, independent of tuning. |
| 90 | ZzzAvalancheForecastCost.Cost_OnDuelStage | SUSPECT-VACUOUS | high | not run | (none) | A timing printout with no assertion. It is a `Zzz` probe, so it is out of deletion scope. |

### MTile.Tests/Sim/BallisticPredictorTests.cs — class BallisticPredictorTests — 5 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 55 | AirborneCoast_HoldRight_MatchesSimRunner | SUSPECT-STALE-ENGINE | medium | green | `AssertParity(frames, samples, from: 0, count: H);` | Checks that `BallisticPredictor.Predict` matches the sim tick for tick. `Predict` drives only the `Game1.cs:2253` debug coast overlay; the climb trigger uses `PredictGuided`, which does not share this air branch. The check catches overlay drift, not anything that drives the game. Keep it only if the overlay matters. |
| 76 | AirborneCoast_NoInput_DragBrakesToMatch | SUSPECT-STALE-ENGINE | medium | green | `AssertParity(frames, samples, from: 0, count: H);` | Same as above, with no input held. |
| 108 | GroundRun_SteadyState_HoldsHoverBandAtWalkSpeed | SUSPECT-STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(samples[k].Pos.Y - f.Y) < 4f, $"k={k}: coast y ... diverged from live ...")` | The vx ≈ `MaxWalkSpeed` half duplicates `GroundRun_WalksAtConfiguredSpeed`. The unique half is coast proximity of the debug-only `Predict`. BACKLOG §5 cluster B lists it red; it is green now, so that row is stale. |
| 148 | Landing_FallOntoFlat_HoldRight_SettlesToHover | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(MathF.Abs(frames[f].Y - (RestY + 1.6f)) < 3f, ...)` | Pins pre-shrink numbers: `floorRest = FloorTop - 10.39f` is the old half-height, and "RestY + 1.6" is a hand offset. Today's hover (FloorTop − 20.2) only happens to fall inside ±3. Also asserts `Vx > 30f`. BACKLOG cluster B lists it red; it is green now. Rewrite candidate: yes (hover = floorTop − (Radius − BodyHeightTrim) − FoldHoverOffset, as `LatticePathPlannerTests.HoverY` does; vx bound as a fraction of `MaxWalkSpeed`). |
| 185 | GroundRun_WalksAtConfiguredSpeed_QuirkRetired | KEEP-DOCUMENTED | – | green | `Assert.True(MathF.Abs(frames[^1].Vx - cfgNow.MaxWalkSpeed) < 1.5f, ...)` | Reads `MaxWalkSpeed` and `WalkAccel` from config at test time. The rule ("the over-cap quirk is retired") is written only in the test comment, so it is a weak keep. BACKLOG cluster D lists it red (102.1 vs 100); it is green now, so that row is stale. |

### MTile.Tests/Sim/BumpyTunnelSpeedTests.cs — class BumpyTunnelSpeedTests — 4 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 15 | HoldRight_BumpyCorridor_Trace | SUSPECT-VACUOUS | medium | green | (none) | The header says "Diagnostic — no asserts". It fails only on an exception. Downgraded to medium because `Plans/MOVEMENT_RESOURCE_MODEL.md:671,866` records its 115 px/s output as a refactor regression trace. Rename it to `Zzz*` rather than delete it. |
| 63 | HoldRight_LongBumpyTunnel_Trace | SUSPECT-VACUOUS | high | green | (none) | Prints a trace and asserts nothing. Its comments still use 16 px geometry ("Floor-to-ceiling 48px", "y=64"). |
| 110 | CorridorStage_FallStandOnly_HoldRight_Trace | SUSPECT-VACUOUS | high | green | (none) | Prints a trace and the peak correction, and asserts nothing. It runs the movement FSM cut down to fall/stand only. |
| 173 | GymStage_RedirectTraction_HoldRight_Trace | SUSPECT-VACUOUS | high | green | (none) | Asserts nothing and runs `CorrectorScenario = "redirect-traction"`, a channel stack that does not ship. It is the only test that uses that scenario. The comment's numbers ("hover=106", "face at 96", "256px") are from the 16 px grid. |

### MTile.Tests/Sim/CaveMouthTests.cs — class CaveMouthTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 79 | NearMiss_DucksUnderTheLip_AndEntersClean | SUSPECT-STALE-ENGINE | high | RED | `Assert.InRange(atFace.Y, 64f, 82f);` | All geometry is literal 16 px: wall face "x=192", mouth "y 64..96", windows 170..194, entry at x > 240. At 11 px the wall face is at x = 132. The start (100, 59) lies inside the ledge (rows 5+ fill y = 55..77). The `FoldCornerPlantEnabled` toggle the fixture relied on was removed in `e71afd1`. **Red:** atFace.Y = 858.9, meaning the body fell out of the scene. This is a stale fixture, not a rule break. Listed in BACKLOG §5 cluster A ("redirect"), so it is not in deletion scope. Rewrite candidate: yes (rebuild on `Chunk.TileSize` if the near-miss duck is still wanted; the rule is only in the class comment / movement_todo #2). |
| 125 | AimedWellAboveTheMouth_BonksHonestly | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(stalls > 0, "no face contact above the mouth — the assist steered a bad fall into the cave");` | `FaceStallFrames` counts frames with x in 170..194 and y < 66. At 11 px that window is inside the tunnel, so the predicate can no longer see a face contact. **Red:** a stale pin. Listed in BACKLOG §5 cluster A. |

### MTile.Tests/Sim/CorrectorLedgerTests.cs — class CorrectorLedgerTests — 3 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 19 | Record_SingleForceChannel_NamesChannelAndSourceCell | KEEP-DOCUMENTED | – | green | `Assert.Equal(rowPush[0] / Dt, contact.Force);` | Unit oracle on a hand-built `CorrectionProblem`: the force lever's z is the force, and the contact is attributed to its cell. Units rule: `Character/Corrector/MAP.md:74`. |
| 66 | Record_VelocityUpdateChannel_ReportsForceAsDvOverDt | KEEP-DOCUMENTED | – | green | `Assert.Equal(z[0] / Dt, ledger.Channels[0].Force);` | "`Ledger.Record` divides only VU by dt": `Character/Corrector/MAP.md:74`. |
| 98 | Landing_LedgerAttributesReactionToFloorTiles | KEEP-INVARIANT | – | green | `Assert.True(terrain.GetCellState(contact.CellX, contact.CellY) == TileState.Solid, ...)` | Ledger contacts always name solid cells, and the landing reaction is attributed to a floor tile pushing up. Geometry is built from `TileSize`. The `LegServo`-in-channels check is a mild structural assumption. BACKLOG §5's slowdown list has it red; it is green now. |

### MTile.Tests/Sim/GroundCheckerWallTests.cs — class GroundCheckerWallTests — 1 method

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 42 | FallingBesideWall_GroundProbe [Theory ×4] | SUSPECT-STALE-ENGINE | high | green 4/4 | `Assert.False(grounded, $"falling beside a wall (gap={gap}) was reported grounded");` | `const float wallLeft = 10 * 16;` is 16 px geometry. The wall (column 10) is really at x = 110..121 and the 12-column map ends at x = 132. The body (center ≈ 155) sits in empty space past the map edge, so "not grounded" holds trivially. The bug it was written for (probe reads the wall's tile top as ground) is not exercised at all. `GroundChecker.TryFind` is live (`EnvironmentContext.cs:422`). Rewrite candidate: yes (`wallLeft = 10 * Chunk.TileSize`; one-line fix that restores a real regression test). |

### MTile.Tests/Sim/JumpExitSweepTests.cs — class JumpExitSweepTests — 3 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 277 | JumpPress_OutOfState_LaunchesPromptly [Theory ×15] | KEEP-REGRESSION | – | RED 6/15 (LedgeGrab, LedgePull, Mantle, Parkour, Parkour(long run-in), Running) | `Assert.True(bad.Count == 0, "jump press failed out of " + name + ...)` and `Assert.Contains(outcomes, o => o.Reached);` | Pins `3d34de4` (user report: jumping out of climb states fails). The criteria are mostly relational: half a standing jump, jump state within 2 frames. The launch detector's 60 px/s margin and −150 px/s are hard-coded. The reds split two ways, judged from the log (see below). |
| 302 | Zzz_Trace [Theory ×6] | SUSPECT-VACUOUS | high | not run | (none) | A trace tool with no assertion. `Zzz`, so out of scope. |
| 325 | Zzz_PrintSweep | SUSPECT-VACUOUS | high | not run | (none) | A printout with no assertion. `Zzz`, so out of scope. |

The six `JumpPress_OutOfState_LaunchesPromptly` reds:
- **Running: stale fixture.** The target is `Velocity.X > 90f`, but the walk cap has been 60 since the 2026-10-19 slowdown, so the state is never reached ("Reached = False" on every row). BACKLOG §5's slowdown list has it.
- **LedgeGrab and LedgePull: stale fixture.** Every row says "never reached". The fixture spawns at `FloorY - 24` and taps Up at f30. This is the same cause as BACKLOG §5's 2026-11-24 ledge note: a body sinks to `SimRunner.StandRest` (20.17) at about 3.5 px/s, so the head is still above the lip. Neither is in BACKLOG §5. Neither appears in `Plans/TODO_CAMPAIGN_full_reds.txt` either, so both went red after that campaign.
- **Mantle: stale fixture.** Never reached. The approach uses a 3-frame Left tap and then Right. BACKLOG's slowdown list does not have it; `TODO_CAMPAIGN_full_reds.txt:94` does.
- **Parkour and Parkour(long run-in): the rule itself is broken.** The state is reached, but a press at offset 0 gives "launch late (5f)" in every direction, against the ≤ 2 f criterion. This is the bug `3d34de4` fixed, coming back at the vault's first frame. BACKLOG §5's slowdown list has both. ArcJump, also on that list, is green now.

### MTile.Tests/Sim/LatticePathPlannerTests.cs — class LatticePathPlannerTests — 14 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 58 | FlatWalk_HugsHover_ReachesFarBand | KEEP-DOCUMENTED | – | green | `Assert.True(path[n - 1].Pos.X >= seed.X + lookahead - 2f * Chunk.TileSize / 3f, ...)` | Phase-1 gate "flat hover carry" (`Plans/LATTICE_PATH_PLANNER.md:745-748`). Seed from `HoverY`, lookahead from config. The ±5 px hover band is a loose tolerance. |
| 75 | BlockAhead_PathClimbsOver | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(n > 0, "no path");` | The seed (80, 75) is a 16 px literal and sits inside the row-6 floor (y = 66..77), so `SnapSeed` fails. The bounds (x > 128, "C-obstacle spans 96..144") are 16 px too. **Red:** "no path", a stale pin, not a planner rule break. Listed in BACKLOG §5 cluster B, so it is held for the owner. Rewrite candidate: yes (seed = `HoverY(FloorRow*TileSize)`, bounds from `TileSize`). |
| 97 | CeilingAhead_PathDucksUnder | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(maxY >= 76.4f, $"never ducked: maxY {maxY:F1}");` | Same buried seed (80, 75) and 16 px bounds (76.4, 125). **Red:** "no path", a stale pin. BACKLOG §5 cluster B. Rewrite candidate: yes (derive the duck band from the ceiling face, `Radius` and `HoverY`). |
| 122 | FullHeightWall_Bonks | SUSPECT-STALE-ENGINE | high | green | `Assert.True(bonk, planner.LastDebug);` | The seed (100, 75) is buried in the floor, so the planner returns `bonk = true, n = 0` from `SnapSeed` failing, not from the wall. The `n > 0` branch with its 16 px bound of 152.5 never runs. It passes for the wrong reason. Rewrite candidate: yes (same rewrite as BlockAhead). |
| 147 | FreeStandingTwoHighWall_NotWorthClimbing | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(minY > 65f, $"climbed the wall anyway: minY {minY:F1}");` | Buried seed (100, 75). The comment prices "FoldRiseCost 6 … 32 px of rise (192)", but RiseCost is now 120 and a 2-high wall is 22 px. The bounds (65, 160 − 6) are 16 px. **Red:** "no path", a stale pin. The goal rule itself ("plan §3.4 revised") may still hold. BACKLOG §5 cluster B. Rewrite candidate: yes. |
| 186 | SeedVelocity_FixesInitialDirection | SUSPECT-STALE-ENGINE | medium | RED | `Assert.True(n > 2, "no path");` | Tests the seed run, which is off by default (`LatticeSeedRunPx` 0; `Plans/LATTICE_SCENARIOS.md:24`) and only forced on for this test. The seed is TileSize-derived (`HoverY`), so the red is not geometry. **Red:** "no path" from an exact-hover seed moving (100, −100) with an 8 px run. The seed-run branch looks broken, but it is unused in game. **Not in BACKLOG §5.** |
| 217 | SeedVelocity_SlowIsNotForced | SUSPECT-STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(path[i].Pos.Y - seed.Y) <= 5f, ...)` | Tests the off-by-default seed run. Below `SeedRunMinSpeed` it reduces to FlatWalk's hover-band check, so it mostly duplicates FlatWalk. |
| 241 | SeedVelocity_BlockedRunFallsBack | SUSPECT-STALE-ENGINE | high | skip | `Assert.True(path[n - 1].Pos.Y < seed.Y - 3f, ...)` | The Skip reason itself says "The seed-run feature it pins is off by default anyway". The seed (100, 81) is a literal. Skipped, so it is not in deletion scope. |
| 263 | Determinism_RepeatSolvesIdentical | SUSPECT-VACUOUS | medium | green | `for (int i = 0; i < n1; i++) Assert.Equal(path[i].Pos, path2[i].Pos);` | A legitimate invariant, but the seed (100, 75) is buried, so both solves return n = 0 with bonk, and an empty path is compared with an empty path. Rewrite candidate: yes (seed at `HoverY`, plus terrain with a block so the DP actually runs). |
| 305 | TwoHighCorridor_SeedInside_RoutesThrough [Theory ×2] | KEEP-DOCUMENTED | – | green 2/2 | `Assert.False(bonk, $"refused a passable corridor (hover={hover}): {planner.LastDebug}");` | `Plans/LATTICE_PLANNING_OBJECTIONS.md` §1, §3 (passable corridors must be representable; hover must not refuse them). `Character/Corrector/MAP.md:81` names it as the clearance pin. Geometry is TileSize-derived. |
| 325 | TwoHighCorridor_ApproachAtHover_RoutesIn | KEEP-DOCUMENTED | – | green | `Assert.True(last.Y > CorridorTop && last.Y < CorridorBottom, ...)` | Objection 1 in `Plans/LATTICE_PLANNING_OBJECTIONS.md`. Also memory "tradeoffs-live-in-planner-weights" (the planner should reach "enter the passage" from its weights). The seed uses `Chunk.TileSize - 24f`, a small literal offset. |
| 344 | OneWideHole_RisingPlan_RoutesThrough | KEEP-DOCUMENTED | – | green | `Assert.True(n >= 2 && !bonk, $"refused a passable 1-wide hole: {planner.LastDebug}");` | `Character/Corrector/MAP.md:81` (pins `Clearance` < 0.46). Commit `db56d8f`. Slack is computed from `CObstacleTemplate`. |
| 375 | SaggedSeed_ClimbsBackWithinWindow | KEEP-DOCUMENTED | – | green | `Assert.True(endY - hoverY < cell, ...)` | Pins the lower end of `LatticeHoverWeight`, per the user's rule "derive the weight window, pin both ends" (memory tradeoffs-live-in-planner-weights; `MovementConfig.cs:259-270`). Cell size from config. |
| 392 | Time | SUSPECT-VACUOUS | medium | green | `Assert.True(sw.Elapsed.TotalMilliseconds * 1000.0 / N < 1000.0, "over 1 ms/solve ...")` | Labelled "TEMP EXPERIMENT (phase-1 gate)". It times the buried-seed early return (seed (100, 75)), not a real DP, so the 1 ms budget can't fail. A wall-clock assert also has no place in a unit group. Rewrite candidate: yes (move it to `MTile.Bench`, as plan §6 says). |

### MTile.Tests/Sim/StalactiteFallTests.cs — class StalactiteFallTests — 1 method

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 60 | FallingUnderTip_DirectionHeld_FallsLikeOpenAir [Theory ×4] | KEEP-REGRESSION | – | green 4/4 | `Assert.True(withSpike - open <= 2, ...)` | Pins `4031f28` (user report: a descending body must not corner-plant on a tip above its center). The check is relational: with the spike vs open air, mirrored in both directions. Geometry from `Chunk.TileSize`. |

### MTile.Tests/Sim/TrunkClimbTests.cs — class TrunkClimbTests — 25 methods

Doc base: `Plans/TODO_GROUP_D_PLAN.md` (D5 :36; §2.6 :228-300; test list :544) and the user's own `todo.txt:29` ("slide down them … jump-climb them … wall jumping off … tree trunks"). Methods added in the polish commit `27c5260` rest on its commit message ("direct slide entry while falling, lateral trunk wall-jumps, rhythmic Up+Space climbing, mid-climb horizontal steer, ZLayerForces clod drag"), which makes them weak keeps. All of this is two days old (2026-12-16/17).

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 75 | RunningPastATrunk_OnTheGround_NeitherSnagsNorSlows | KEEP-DOCUMENTED | – | green | `Assert.True(dPast > 0.98f * dOpen, ...)` | Plan §2.6:256 ("without … snagging passers-by") and :248 ("running past -1 Wood is smooth"). Relational. |
| 92 | RunningThroughLeaves_DragsALittle | KEEP-DOCUMENTED | – | green | `Assert.True(dLeaf < dOpen, "leaves did not drag at all");` | Plan :131 and :248 ("Leaves … modest … resistance"). The 0.6× lower bound is loose. |
| 110 | LooseBodies_AreDraggedByLeaves_AndUntouchedElsewhere | KEEP-DOCUMENTED | – | green | `Assert.Equal(new Vector2(100f, -37.123f), clear.Velocity);   // bit for bit` | Plan §2.6 A.2 (:241-247): drag applies only to overlapping bodies. The `> 90f` single-tick bound is loose. |
| 125 | ProjectileWithIgnoreTiles_ExperiencesScaledLeafDrag | KEEP-DOCUMENTED | – | green | `Assert.True(clod.Velocity.X > standard.Velocity.X, ...)` | Weak: the rule is only in commit `27c5260` ("ZLayerForces clod drag"). It **contradicts plan :244** ("skipped for … `IgnoreTiles`"): the test wants an IgnoreTiles projectile dragged. The doc has drifted. |
| 151 | AMidBlockInFront_HidesTheTrunkBehindIt | KEEP-DOCUMENTED | – | green | `Assert.False(ZLayerForces.Sample(body, c).HasClimbSurface);` | Weak: the rule is only in a code comment (`Physics/ZLayerForces.cs:83`). Follows naturally from D1 (only z = 0 blocks). |
| 168 | HoldingUp_SlidesDownLikeAWall_WithoutHoldingStaticOrClimbing [Theory ×2] | KEEP-DOCUMENTED | – | green 2/2 | `Assert.True(endY > start.Y + 2f * T, $"trunk slide held static instead of sliding: ...")` | Weak: only commit `d44f8aa` ("instead of static Up freeze"). It **contradicts plan D5 :36 and §2.6 :273** ("Holding Up (cling) … holds position"). Probably an intentional owner change and the plan is stale, but flag it. |
| 187 | Slides_SlowNeutral_FastWithDown | KEEP-DOCUMENTED | – | green | `Assert.True(fast > neutral * 2f, "Down did not slide faster");` | Plan :274-275 (neutral slide terminal vs Down fast slide), todo.txt:29. Relational. |
| 207 | PressingTowardTheTrunk_KeepsSliding_PressingAway_LetsGo | KEEP-DOCUMENTED | – | green | `Assert.DoesNotContain(away.Skip(4), IsTrunk);` | Plan §2.6 continuation (:268-270, "Holding strictly away … releases"). |
| 230 | FallingPastATrunk_NeutralOrMovingAway_NeverGrabs | KEEP-DOCUMENTED | – | green | `Assert.DoesNotContain(Run(c, centered, InputScript.Always(default), 120), IsTrunk);` | Plan :264 ("casual jumps past a tree never glue you to it"). |
| 243 | FallingPastATrunk_WithDownOrTowardInput_EntersSlideDirectly | KEEP-DOCUMENTED | – | green | `Assert.Equal(nameof(ZTrunkSlideState), toward[10].State);` | Plan :266 (falling while holding toward, or Down centered) and commit `27c5260`. The frame indices [10] and [15] are loosely pinned. |
| 276 | AnOrdinaryJumpBesideATrunk_IsNotInterrupted | KEEP-DOCUMENTED | – | green | `Assert.DoesNotContain(dj, IsTrunk);` | Plan :264 and the ZTrunkJump entry rule `!HasGroundSource` (:284). |
| 299 | AJumpWithUpHeld_RisesFully_ThenClingsAtTheTop | KEEP-DOCUMENTED | – | green | `Assert.True(withUp[firstSlide - 1].Vy >= -1f);` | Plan :265 (the velocity gate "is required"). Relational against a plain jump. |
| 324 | Space_WithADirection_KicksSideways [Theory ×2] | KEEP-DOCUMENTED | – | green 2/2 | `Assert.True(f[k].Vy < 0f && dir * f[k].Vx > 0f);` | Plan :289-290 (lateral trunk wall-jump). The `dx > 3*T` bound is loose. |
| 344 | Space_PressedJustAfterLettingGo_StillKicks | KEEP-DOCUMENTED | – | green | `Assert.Contains(f, x => x.State == nameof(ZTrunkJumpState));` | Follows from plan :281-287: entry needs `HasClimbSurface`, not the slide state. |
| 359 | Clinging_WithUpAndDirection_SpaceKicksSideways [Theory ×2] | KEEP-DOCUMENTED | – | green 2/2 | `Assert.True(f[k].Vy < 0f && dir * f[k].Vx > 0f, $"expected lateral kick in dir {dir}, ...")` | Weak: only commit `27c5260`. It **contradicts plan :289-292** (lateral is "without Up"; "holding Up" means a vertical jump-climb). Flag the doc drift. |
| 383 | FallingAcrossATrunk_DirectionPlusSpace_KicksSidewaysWithoutClinging [Theory ×2] | KEEP-DOCUMENTED | – | green 2/2 | `Assert.True(k >= 15, "no mid-air trunk wall-jump");` | Plan :281-290 (entry needs only `HasClimbSurface` plus a buffered jump) and commit `27c5260`. |
| 403 | VerticalJumpClimb_AllowsHorizontalSteeringOffTheTrunk | KEEP-DOCUMENTED | – | green | `Assert.True(steered[end - 1].Vx > 40f, ...)` | Weak: only commit `27c5260` ("mid-climb horizontal steer"). `40f` is a hard-coded speed (cap is 54); the second assert is relational. |
| 424 | RhythmicUpSpace_JumpClimbing_NeverStealsDoubleJump | KEEP-DOCUMENTED | – | green | `Assert.DoesNotContain(f, x => x.State == nameof(DoubleJumpingState));` | "No double jump" is the invariant. The "rhythmic" part is only in commit `27c5260`. The counts (≥ 5 jumps, ≥ 4 mid-rise, > 10 tiles) are timing-sensitive pins. |
| 453 | RepeatedJumpClimbs_WithUpHeld_ScaleATallTrunk [Theory ×3] | KEEP-DOCUMENTED | – | green 3/3 | `Assert.True(reached > 0, $"never got near the top: ...")` | Plan :292 ("follow leaning trunks") and :544 ("jump-climbs vertically up tall trunks with Up held throughout"). |
| 479 | AJumpClimb_KeepsRising_AfterTheJumpStateEnds | KEEP-DOCUMENTED | – | green | `Assert.True(rise - riseInState > 0.5f * riseInState, ...)` | Plan :265 and :544 ("keeping its rise after the jump state ends"). Relational. |
| 504 | ARealWall_WinsOverATrunk | KEEP-DOCUMENTED | – | green | `Assert.Contains(g.Skip(15), x => x.State.StartsWith(nameof(WallSlidingState)));` | Plan :256 ("real z = 0 walls win ties") and :544; `Character/MAP.md:63`. |
| 530 | SubmergedTrunks_NeverTakeOverFromSwimming | KEEP-DOCUMENTED | – | green | `Assert.True(fl.Submersion < SwimmingState.EntrySubmersion && !fl.HeadSubmerged, ...)` | Plan :262 and :286 (dry-only), :544. The threshold is read from code consts. |
| 572 | TheSlide_RefreshesDoubleJumpAndDash | KEEP-DOCUMENTED | – | green | `Assert.False(p.Abilities.HasDashed);` | Plan :277 (Resources). |
| 596 | RollbackThroughClingSlideAndJumps_ReplaysBitForBit | KEEP-INVARIANT | – | green | `Assert.Equal(live[i - 5], Probe(sim));` | Snapshot/restore determinism. |
| 630 | RollbackMidVerticalTrunkJump_PreservesAnimationTag | KEEP-INVARIANT | – | green | `Assert.Equal(AnimTag.WallJumpInward, sim.Player.CurrentState.AnimationTag);` | Rollback determinism, plus the vertical-mode flag surviving restore (plan :295 "Stores `ZTrunkJumpVertical` in `MovementVars` (rollback-safe)"). |

### MTile.Tests/Sim/TumbleTechTests.cs — class TumbleTechTests — 5 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 52 | Sanity_NoHit_FallingIntoWall_WallSlides | KEEP-DOCUMENTED | – | green | `Assert.True(sawWallSlide, "Control setup never wall-slid — geometry is wrong.");` | Falling into a wall wall-slides (`Character/MAP.md:48`). It uses `10 * Chunk.TileSize`, while the two tests it claims to control use `10 * 16`, so it no longer protects them from vacuity. |
| 77 | Hitstun_BlocksWallCling | SUSPECT-STALE-ENGINE | high | green | `Assert.Empty(violations);` | `const float wallLeft = 10 * 16;` puts the body at x ≈ 155, past the wall (x = 110..121) and the 12-column map edge (132). It can never wall-slide, so "no wall-slide in hitstun" is vacuous. The rule is real (`CODEBASE_OVERVIEW.md:309`; `Character/MAP.md:67`). Rewrite candidate: yes (`10 * Chunk.TileSize`, as Sanity uses). |
| 114 | HeavyAirborneHit_Tumbles_AndDoesNotWallCling | SUSPECT-STALE-ENGINE | medium | green | `Assert.True(sawTumble, "Airborne launch in hitstun should have entered TumbleState.");` | Same `10 * 16` wall, so the no-cling half is vacuous. The tumble half is real. Rewrite candidate: yes (same one-line fix). |
| 152 | Tumble_JumpNearGround_TechsWithInvulnBounce | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(sawTechBounce, "Tech never produced an invuln upward bounce near the ground.");` | Tests the ground tech, removed on 2026-11-13 (`6279b21`; `ReactionStates.cs:119`). That commit message says "Red by design: TumbleTechTests (2)". **Red:** the feature is gone; nothing is broken. **Not in BACKLOG §5.** |
| 214 | Launch_IntoWall_TechsOffIt_OnlyWithABufferedJump [Theory ×2] | SUSPECT-STALE-ENGINE | high | RED 1/2 (jump: True) | `Assert.True(sawTech, "A buffered jump flying into the wall should wall-tech (invuln).");` | The `jump: True` row tests the wall tech removed in `6279b21`; its red is by design. The `jump: False` row (no tech, the wall slam crush-stuns: `todo_done.txt:224`) is still valid. Rewrite candidate: yes (drop the True row and keep the crush-stun case as a Fact). Not in BACKLOG §5. |

### MTile.Tests/Sim/TwoHighCorridorEntryTests.cs — class TwoHighCorridorEntryTests — 3 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 30 | Measure_GeometricClearance_AndPlannerReach | SUSPECT-VACUOUS | medium | green | `Assert.True(maxY > minY, "Fixture must physically fit the current body.");` | The header says "Diagnostic experiments, not acceptance gates". Its only assertion is a fixture check. Medium, not high, because `Plans/TWO_HIGH_CORRIDOR_ENTRY_REPORT.md:3,71` and `LATTICE_PLANNING_OBJECTIONS.md:9` cite it as the evidence probe; rename to `Zzz*` rather than delete. |
| 62 | Measure_StepAndJumpEntrySensitivity | SUSPECT-VACUOUS | medium | green | `Assert.Equal(97, summary.Count);` | Asserts only its own row count. It writes about 97 CSV/JSON files to `$TMP/mtile-corridor-entry` on every movement-group run. Same doc citation; rename to `Zzz*`. |
| 87 | Measure_MarginAblations_AndCrouchControl | SUSPECT-VACUOUS | medium | green | `Assert.Equal(49, summary.Count);` | Asserts only its row count. Its "qp-margin" ablation edits `CorrectorMargin`, which now feeds only the maneuver probe. Same doc citation; rename to `Zzz*`. |

---

## Totals

70 methods: 64 in scope and 6 `Zzz` (not run). The two `Zzz` classes/methods in `JumpExitSweepTests`/`AvalancheForecastTests` count in the totals.

| Category | Count |
|---|---|
| KEEP-INVARIANT | 5 |
| KEEP-DOCUMENTED | 32 (8 of them weak: commit message or code comment only) |
| KEEP-REGRESSION | 3 |
| SUSPECT-PINNED-NUMBER | 1 |
| SUSPECT-SNAPSHOT | 0 |
| SUSPECT-ASSUMED-DESIGN | 0 |
| SUSPECT-VACUOUS | 12 (3 are `Zzz`) |
| SUSPECT-STALE-ENGINE | 17 |

High-confidence suspects: 17.
- 3 `Zzz` VACUOUS.
- 3 `BumpyTunnelSpeedTests` VACUOUS (LongBumpy, CorridorStage, GymStage). These are the only rows eligible for deletion under the pilot's rule (high-confidence SNAPSHOT, ASSUMED-DESIGN or VACUOUS, not skipped, not in BACKLOG §5, not `Zzz`).
- 11 STALE-ENGINE: CaveMouth ×2, GroundCheckerWall, LatticePathPlanner BlockAhead / CeilingAhead / FullHeightWall / FreeStanding / SeedBlocked, Tumble Hitstun_BlocksWallCling / Tumble_JumpNearGround / Launch_IntoWall.
  - 5 of these are in BACKLOG §5 or skipped, so they are held.
  - The other 6 are not covered by the pilot's deletion rule (STALE is a new category). 3 of the 6 (GroundCheckerWall, Hitstun_BlocksWallCling, FullHeightWall) are one-line `TileSize` rewrites that would turn a vacuous pass into a real test, so I recommend rewriting them, not deleting them.

Reds classified: 10 methods / 15 result rows.
- **Stale pin or fixture:** CaveMouth ×2 (cluster A); LatticePathPlanner BlockAhead / CeilingAhead / FreeStanding (cluster B); JumpExit Running / LedgeGrab / LedgePull / Mantle rows.
- **Feature removed:** Tumble ×2.
- **Plausibly a real rule break:** LandingContinuity (contact-engage ramp), JumpExit Parkour ×2 (launch 5f late), LatticePathPlanner SeedVelocity_FixesInitialDirection (seed-run branch returns no path; the feature is off in game).

### MTile.Tests/Animation/PhaseAccelTests.cs — class PhaseAccelTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 28 | SoftPrior_IsFrameRateInvariant | KEEP-INVARIANT | - | green | `Assert.True(ratio < 4f, $"not dt-invariant: …")` | dt invariance stated relationally (30 vs 60 fps). The name refers to the retired soft prior; the `< 300` cycles/s² band is a loose skip detector. BACKLOG 5.20 lists this class as deliberately run at both 1/30 and 1/60. |
| 41 | ClipChange_SeedsRateFromVelocity_NoRestartFromZero | KEEP-DOCUMENTED | - | green | `Assert.True(anim.PhaseStep > 0.008f, "cadence restarted from zero at Walk→Run…")` | Plans/ANIMATION_TIMING_STAGE.md:180: "rate carries across the switch". The comment's "seed" wording is stale (that line says the momentum seed was deleted), and the 0.008 floor is about half the travel rate. |

### MTile.Tests/Animation/PreRunAirborneTests.cs — class PreRunAirborneTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 20 | GroundedRunWithAirGap_HoldsPhase_ThenResumesOnContact | KEEP-DOCUMENTED | - | green | `Assert.Equal(held, anim.State.Phase);   // frozen — no cycling before contact` | Plans/ANIMATION_OWNERSHIP_CONTRACT.md:25: `Hold` is the locomotion-phase timing source. Resumption is checked loosely (`total > 0.3`). |
| 68 | EntryFromFall_PosePicksClosestPhase | KEEP-DOCUMENTED | - | green | `Assert.Equal(best, anim.State.Phase, 3);` | ANIMATION_OWNERSHIP_CONTRACT.md:33,131: entry uses `MatchPose`. The test re-implements the 32-way scan, so it partly mirrors the implementation. |

### MTile.Tests/JumpingStateTests.cs — class JumpingStateTests — 4 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 21 | Jump_FromFlatStaticGround_SetsVyToJumpVelocity | SUSPECT-STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(frames[jumpFrame].Vy - expectedVy) < 5f, …)` with `expectedVy = JumpVelocity + (JumpHoldForce+600)·dt` | The ground jump no longer uses JumpVelocity or JumpHoldForce. It is the corrector Jump channel (`JumpPushForce`/`JumpTopSpeed`; MovementConfig.cs:64-66, Character/MAP.md:95 "drive CoveredJump phase 2" only). The test passes only because the channel's first frame happens to land within 5 px/s of the old formula. Rewrite: derive the bound from JumpTopSpeed relative to the source. |
| 63 | Jump_WithPreExistingUpwardVelocity_OverwritesInsteadOfAdding | SUSPECT-STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(frames[jumpFrame].Vy - expectedNew) < 20f, …)` | Same retired formula. The relational half (`> 100` away from the additive value) is legitimate: the rise is relative to the source surface (MOVEMENT_RESOURCE_MODEL §11). Keep that half and drop the formula. |
| 113 | Jump_OnExit_RemovesSourceFsd | SUSPECT-STALE-ENGINE | high | RED | `Assert.Equal(1, fsdInJumping);` (line 147) | JumpingState no longer owns an FSD: Enter removes every FloatingSurfaceDistance (JumpStates.cs:95) and adds none; the jump is now a solver channel. It fails "Expected 1, Actual 0" on the premise, so no rule is broken. BACKLOG §5 cluster C ("undiagnosed"); the cause is this retirement. The tail check (no FSD leaks after exit) could survive as a 3-line invariant. |
| 177 | Jump_RisingBeyondProbeWindow_EndsJumpState | KEEP-INVARIANT | - | green | `Assert.True(jumpEnd >= 0, "Should exit JumpingState within 60 frames…")` | No soft-lock: the jump state terminates while Space is held. The name and comment (source probe window) are stale: the jump now ends on JumpHoldFrames + `vy >= JumpSourceVy` (JumpStates.cs:80-86). |

### MTile.Tests/Sim/BounceTests.cs — class BounceTests — 6 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 104 | VerticalBounce_BareBodyOnStone_ReachesTwoDistinctApexes | SUSPECT-PINNED-NUMBER | medium | RED | `Assert.True(bounces.Count >= 2, "expected at least 2 distinct bounces, saw 1")` | The 90-frame budget was 3 s at 1/30. At 1/60 it is 1.5 s, but the drop (~49 f) plus the first rebound flight (~59 f) takes ~108 f, so a second bounce cannot occur in the window. Listed in BACKLOG §5 "60 fps test conversion". The physics relation is fine; the frame window is stale. Rewrite candidate: yes (frames = `(int)(3f / Dt)`, or derive the bounce count from restitution and threshold). |
| 146 | VerticalBounce_PerfectElastic_ApexNearStartHeight | KEEP-INVARIANT | - | green | `Assert.InRange(minY, startY - 5f, startY + 10f);` | Energy conservation at e = 1, using the test's own restitution. Not game tuning. |
| 168 | NoBounce_BelowThreshold_BodyStops | KEEP-INVARIANT | - | green | `Assert.InRange(body.Velocity.Y, -1f, 1f);` | Contract of BounceImpulseThreshold, with test-authored parameters. |
| 185 | HorizontalBounce_BareBodyIntoWall_VxReverses | KEEP-INVARIANT | - | green | `Assert.True(flipped, "vx never flipped sign…")` | Bounce reverses the normal velocity, and the body does not pass the wall face. |
| 226 | HorizontalBounce_RestitutionScalesVelocity | KEEP-INVARIANT | - | green | `Assert.InRange(vxAtBounce, -360f, -240f);` | Post-bounce velocity ≈ −e·v with the test's own e = 0.6, ±20%. |
| 262 | PlayerDropOntoStone_HighEnoughToBounce_ReboundsUpward | KEEP-DOCUMENTED | - | green | `Assert.True(vys[bounceFrames[0]] < -100f, …)` | Plans/CORRECTOR_CONSOLIDATION_PLAN.md:21 and LATTICE_SCENARIOS.md row 13: plunge landings above MaxGroundEngageVnRel hit raw. The test sets its own threshold and restitution. The header comment says this test is Skip; it is not. Spawn x `10*16f+8f` is a 16 px literal, harmless here. |

### MTile.Tests/Sim/CorrectorTrajectoryCaptureTests.cs — class CorrectorTrajectoryCaptureTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 40 | CaptureOn_PublishesAllThree_AndExpiresAfterManeuver | KEEP-DOCUMENTED | - | green | `Assert.Equal(0, end.ReferenceCount);` | Character/Corrector/MAP.md:5,60 and the "Render-only consumers" trap: capture buffers are filled only under CaptureTrajectories, and Reference is written only in the climb Enter (ClimbStates.cs:236). It is a debug-overlay contract, but a live one. |
| 83 | CaptureOff_PublishesNothing_AndSimIsBitIdentical | KEEP-INVARIANT | - | green | `Assert.Equal(a.Player.Body.Position, b.Player.Body.Position);` | Diagnostics must not feed the sim (CLAUDE.md render-only rule). The spawn `(12, 72)` is a 16 px literal that overlaps the 77 px floor, harmless for an A/B identity check. |

### MTile.Tests/Sim/CorridorProbeTests.cs — class CorridorProbeTests — 11 methods

`CorridorProbe` is live (`EnvironmentContext.cs:479-480`). The plan the header cites now lives in `Plans/Archive/CORRIDOR_MANEUVER_PLAN.md`; its truncation reasons are at :29-30 and the fixture list at :142.

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 52 | FlatFloor_FullHorizon_NoCorners | KEEP-DOCUMENTED | - | green | `Assert.Equal(MovementConfig.Current.CorridorHorizonColumns, c.ColumnCount);` | Reads config. A flat floor yields no corners: archived plan :29. |
| 76 | OneBlockStep_SingleRiseCorner | KEEP-INVARIANT | - | green | `Assert.Equal(new Vector2(8f * T, 2f * T), rise.Pos);` | Pure-function geometry contract, all T-derived (rebuilt in 59ddb62). |
| 98 | OneBlockStep_MirroredLeft_SameCornerAbsolutePosition | KEEP-INVARIANT | - | green | `Assert.Equal(new Vector2(8f * T, 2f * T), rise.Pos);` | Mirror symmetry. |
| 119 | Staircase45_RiseCornerPerColumn | SUSPECT-PINNED-NUMBER | medium | RED | `Assert.Equal(2, c.FloorCornerCount);` (Actual 3) | The fixture has 3 one-tile risers inside the 6-column horizon (dump: corners at x = 88, 99, 110). The probe reports one corner per riser, which is what the test name says. The `2` is a 16 px-era count (the "mechanical rebuild" left it). BACKLOG §5 cluster B (`CorridorProbeTests.cs:119`). Reading: stale pin, not a broken rule. Rewrite candidate: yes (count = risers whose column is within the horizon and window, derived from CorridorHorizonColumns/CorridorWindowUp/T). |
| 140 | TwoBlockRiser_MeasuredWithinManeuverEnvelope | KEEP-INVARIANT | - | green | `Assert.Equal(2f * T, rise.Delta);` | Geometry contract. It also depends implicitly on `2T ≤ CorridorMaxRise`; derive that from config if rewritten. |
| 157 | ThreeBlockWall_TruncatesTallRise | SUSPECT-PINNED-NUMBER | high | RED | `Assert.Equal(CorridorTruncation.TallRise, c.Truncation);` | At 11 px, 3 tiles = 33 px < `CorridorMaxRise` 42 (config, body-relative px, deliberately not scaled), so the probe correctly measures the wall as a rise. At 16 px it was 48 > 42. BACKLOG §5 cluster B (`:157`). Stale tile-count pin; the probe is right. Rewrite candidate: yes (wall height = `floor(CorridorMaxRise/T)+1` tiles). Not deletable (BACKLOG §5). |
| 176 | TwoHighTunnelEntry_FeasibleWithCeilingLip | KEEP-INVARIANT | - | green | `Assert.Equal(3f * T, c.MinGap());` | Geometry contract. Misnamed: the fixture is 3-high since the grid change. |
| 202 | OneHighGap_UnderAClimbableRoof_GoesOverTheRoof | KEEP-REGRESSION | - | green | `Assert.Equal(new Vector2(8f * T, 0f), rise.Pos);` | Comment: "2026-11-24 — it used to dead-end as a Pinch … nothing in the climb family ever bid". Added in c08c0d5. Also relies on `3T ≤ CorridorMaxRise`. |
| 220 | OneHighGap_UnderATallWall_TruncatesPinchOrTallRise | KEEP-REGRESSION | - | green | `Assert.NotEqual(CorridorTruncation.Horizon, c.Truncation);` | Companion guard for the c08c0d5 change. The assertion is robust (either truncation passes). |
| 242 | DeepDropOff_TruncatesNoFloor | KEEP-INVARIANT | - | green | `Assert.Equal(CorridorTruncation.NoFloor, c.Truncation);` | No terrain below at all, so NoFloor under any window. Archived plan :29. |
| 259 | OneBlockDropIntoTunnel_DropAndLipBothRecorded | KEEP-INVARIANT | - | green | `Assert.Equal(drop.Column, lip.Column);` | Geometry contract, T-derived. |

### MTile.Tests/Sim/CoveredJumpLeftCorridorTests.cs — class CoveredJumpLeftCorridorTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 52 | HoldSpaceLeft_StickingOutOfLeftFacingCorridor_FiresCoveredJump (Theory ×8) | KEEP-DOCUMENTED | - | green 8/8 | `Assert.True(fired, "…CoveredJump should fire.")` | Character/MAP.md:61: CoveredJump = "Space + L/R held, ground, ceiling gap <= 32, body past exit edge". The header records the user's own spec ("any portion sticking out"). `HalfWidth = 5.04f` is hand-copied; derive it from Radius·sin60°·BodyWidthScale. |
| 102 | HoldSpaceOnly_StickingOutOfLeftFacingCorridor_DoesNotFireCoveredJump (Theory ×2) | SUSPECT-VACUOUS | high | green 2/2 | `Assert.False(fired, "…no direction held — CoveredJump must not fire.")` | The 59ddb62 triage rescaled the sibling but not this one. startX 80 and 75 are 16 px-era values: the corner is now at 55, so the body is 20-25 px **under** the slab, not sticking out. y = 60.5 is inside floor row 5 (55-66). The "body past exit edge" precondition fails regardless of input, so the direction rule (MAP.md:61) goes unexercised. Rewrite: reuse `Corner ± offset` and the band-midpoint y. |

### MTile.Tests/Sim/DiveDrillTests.cs — class DiveDrillTests — 3 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 141 | DivingDoesNotBuryThePlayer (Theory ×2, skipped) | SUSPECT-ASSUMED-DESIGN | low | skip | `Assert.True(worst <= 2f * Chunk.TileSize, …)` | "Sinking more than a body-height is not [intended]" is undocumented; the owner deferred it to the game-feel pass. In the BACKLOG §5 deliberately-skipped table, so out of deletion scope. |
| 170 | DiveCarvesAOneTileWideChimney | KEEP-REGRESSION | - | green | `Assert.True(drill < 3f * Chunk.TileSize \|\| shaft > 1, …)` | Pins the fix in 90c650d (impact spring network) for the repro in 8d0769c. The name is inverted: it asserts **no** one-tile chimney. |
| 183 | SuiteDefaultsUnderstateTheShippedPlayerMass | SUSPECT-SNAPSHOT | medium | green | `Assert.True(shippedMass >= defaultMass, …)` | The comment says "it is a measurement". It pins a relation between a code default and a shipped config number with no rule behind it, so a legitimate mass retune would turn it red. Not a movement test. |

### MTile.Tests/Sim/HardLandingReproTests.cs — class HardLandingReproTests — 1 method

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 13 | FastFall_ToFloorContact_ReturnsToHover | SUSPECT-VACUOUS | high | green | (none, only `output.WriteLine`) | The header says "Diagnostic". It has no assertion, so the name's claim is untested. The comment geometry (floor 128, hover 106) is 16 px-era. |

### MTile.Tests/Sim/LatticeScenarioTests.cs — class LatticeScenarioTests — 17 methods

Doc: `Plans/LATTICE_SCENARIOS.md` table rows 1-17 (:41-57). The class header and the doc's "Tests" section still describe 16 px geometry and a `FoldEngine = "lattice"` knob that was removed in e71afd1.

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 59 | Row01_BumpyCorridor_TraversesAtSpeed_WithoutCrouching | KEEP-DOCUMENTED | - | green | `Assert.False(crouched, "the path is the duck — no crouch state change");` | LATTICE_SCENARIOS row 1. The speed floor `avg > 55f` is a pin sitting 5 px/s under today's `MaxWalkSpeed` 60 (its siblings Row08/13 already broke on the same slowdown). Derive it as a fraction of MaxWalkSpeed. |
| 87 | Row02_JumpIntoTunnel_EntersLowAndClean | KEEP-DOCUMENTED | - | green | `Assert.True(end.Y > ceilBottom + 12.4f && end.Y < floorTop - 10.4f, …)` | Row 2. **Green, but BACKLOG §5 cluster B still lists it as failing (`:92`), so that entry is stale.** The band uses pre-shrink hex half-heights (12.4/10.4); derive them from the polygon. |
| 120 | Row03_CoveredJump_NearEdge_RisesOutDiagonally | SUSPECT-STALE-ENGINE | medium | green | `Assert.True(xAtMin > SlabEdgeX + 6f, …)` | Row 3 is documented, but the fixture is pre-tile-size. Slab row 3 over floor row 6 leaves 22 px, and `OnFloor` puts the centre at 45.6, so the body (y ∈ [−12, +7.2]) spans 33.6-52.8 and overlaps the slab (33-44) by ~10 px. "Rises out" may be depenetration, not the bevel escape. Also MOVEMENT_RESOURCE_MODEL.md:332-337 records "Drive has no look-ahead" as unresolved. Rewrite: a 3-high slab (or a crouch start) so the body fits. |
| 137 | Row03_CoveredJump_FarFromEdge_BonksWithoutShuffling | SUSPECT-STALE-ENGINE | medium | RED | `Assert.True(minY > 4 * Ts + 10.4f - 2f, "passed the slab: apex y=4.3")` | Same embedded fixture: the body starts overlapping the slab and ends at y = 4.3, above the slab top (33), with only 20 px of dx (the edge is 48 px away). It went up through or over a solid slab rather than bonking. BACKLOG §5 cluster B (`:142`). Reading: stale geometry, not the bonk rule. The ejection itself is routed below as a possible bug. Not deletable (BACKLOG §5). |
| 157 | Row04_Rest_NoBobNoDrift | KEEP-DOCUMENTED | - | green | `Assert.True(MathF.Abs(v.Y) < 5f, …)` | Row 4 states the same \|vy\| < 5 and \|vx\| < 5 thresholds. Also an invariant (no motion without input). |
| 171 | Row06_TallWall_HonestStop | KEEP-DOCUMENTED | - | green | `Assert.True(p.X < wallX - 4f, "into the wall…")` | Row 6: "no climb, no planned brake, no push-back". |
| 191 | Row07_FreeStandingTwoHighWall_GiveUpIsHonestStop | KEEP-DOCUMENTED | - | green | `Assert.True(minY > rest - 8f, "strained up the face…")` | Row 7. The fixture is 3 tiles (33 px) to keep the old physical height; misnamed "TwoHigh". |
| 211 | Row08_LedgeDrop_FullCarry_NoDive_Rebinds | SUSPECT-PINNED-NUMBER | medium | RED | `Assert.True(p.X > 40f + 0.8f * 100f * 4f - 30f, "the ledge grabbed the carry: x=272.7")` | Row 8's rule (full carry, no dive, rebind) is documented, but the carry bound hard-codes a walk of 0.8×100 = 80 px/s. MaxWalkSpeed is now 60 (96d7211, "slow movement 25%"): 40 + 60·4 = 280, and 272.7 includes the fall. The other two asserts (hover rebind, no dive) passed. **Not listed in BACKLOG §5.** Reading: stale pin, the carry is intact. Rewrite candidate: yes (bound = `start + k·MaxWalkSpeed·t`). |
| 231 | Row09_NeutralJump_NoSidewaysDrift | KEEP-DOCUMENTED | - | green | `Assert.True(maxDx < 2f, "drifted … on a neutral jump");` | Row 9. The `rise > 30f` sanity floor is a pin (jump ≈ 33 px full hold, MOVEMENT_RESOURCE_MODEL.md:277); derive it from JumpTopSpeed if it moves. |
| 255 | Row10_DiagonalHop_ClearsBlock_AndContinues | KEEP-DOCUMENTED | - | green | `Assert.True(end.X > blockX + 2 * Ts, "did not clear the block…")` | Row 10. |
| 280 | Row11_CrouchAtBlock_StaysLow_HonestStop | KEEP-DOCUMENTED | - | skip | `Assert.True(p.X < blockX - 4f, "mounted / entered the block…")` | Row 11 (❌, skip is the doc's checklist item). Not in BACKLOG's deliberately-skipped table. |
| 306 | Row13_Landing_ImpactHonest_ThenRebinds | SUSPECT-PINNED-NUMBER | medium | RED | `Assert.True(v.X > 70f, "carry did not resume: vx=60.0")` | Row 13. The carry **did** resume: vx = 60.0 is exactly today's MaxWalkSpeed. The 70 bound predates 96d7211, and the impact-honesty and hover asserts passed. **Not listed in BACKLOG §5.** Rewrite candidate: yes (`v.X > 0.9f * MaxWalkSpeed`). |
| 343 | Row15_WallSlide_UndisturbedDescent | KEEP-DOCUMENTED | - | green | `Assert.True(MathF.Abs(r.maxVy - control.maxVy) < 3f, …)` | Row 15. Relational against a corrector-off control run. |
| 391 | Row16_DoubleJump_RiseIsTheStates_NoDriftNeutral (Theory ×2) | KEEP-DOCUMENTED | - | green 2/2 | `Assert.True(MathF.Abs(r.rise - control.rise) < 2f, …)` | Row 16. Relational to a control run (no engine actuators in free air). |
| 436 | Row17_WallJump_ArcIsTheStates (Theory ×2) | KEEP-DOCUMENTED | - | green 2/2 | `Assert.True(MathF.Abs(r.rise - control.rise) < 2f, …)` | Row 17. Relational. **BACKLOG §5 cluster B still lists `(into: True)` as failing (`:438`), but it is green, so that entry is stale.** |
| 496 | Row18_RiseCeiling_CorrectorNeverLiftsPastAJump | KEEP-DOCUMENTED | - | skip | `Assert.True(worstLift < 1f, …)` | MovementConfig.cs:38-46 speed-cap principle (MaxAssistRiseSpeed, derived). The skip reason names a live gap: double-jump leg lift re-arms on pillar tops. Not in BACKLOG's skipped table. |
| 535 | Row19_DiscLiftsOnlyWithinPlantReachOfACorner (Theory ×3) | KEEP-REGRESSION | - | green 3/3 | `Assert.True(far == 0, "the disc lifted …x with no corner in reach…")` | Fix in 9f9f3d4 ("a plant is a contact — the disc stops lifting off the launch"); the rule is quoted from MarkCornerPlants. Reads `CorrectorChannels.CornerPlantReach`. |

### MTile.Tests/Sim/LedgePullTunnelTests.cs — class LedgePullTunnelTests — 17 methods

One commit (0d31a44, 2026-12-16), authored on the 11 px grid. Feature doc: `todo_done.txt:80-82` ("Ledge pull into tunnel & 2-high spaces … 15 tunnel tests in LedgePullTunnelTests"). Crouched-inside-a-2-high is geometrically forced: 22 px < StandingHeight 32.8 (PlayerCharacter.cs:57). Pull-time bounds read `MaxLipManeuverTime`.

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 192 | FlushTwoHighTunnel_HoldUpFromHang_PullsInsideAndCrouches | KEEP-DOCUMENTED | - | green | `Assert.Equal("CrouchedState", last.State);` (helper) | todo_done.txt:80. |
| 204 | FlushTwoHighTunnel_HoldUpAndInward_ContinuesCrawlingDeepIntoTunnel | KEEP-DOCUMENTED | - | green | `Assert.True(pullDuration < MovementConfig.Current.MaxLipManeuverTime - 0.02f, …)` | todo_done.txt:80. Reads config. |
| 220 | OverhangTwoHighTunnel_HoldUpFromHang_PullsInsideAndCrouches | KEEP-DOCUMENTED | - | green | `AssertInsideTwoHighTunnelRight(trace[^1]);` | todo_done.txt:80. |
| 234 | RecessedTwoHighTunnel_HoldUpFromHang_PullsInsideAndCrouches | KEEP-DOCUMENTED | - | green | `Assert.Contains(last.State, new[] { "CrouchedState", "StandingState" });` | todo_done.txt:80. Lenient on the end state; the name says "Crouches". |
| 246 | TwoHighOneTileAlcove_PullsCleanlyInside | KEEP-DOCUMENTED | - | green | `AssertInsideTwoHighTunnelRight(trace[^1], minX: WallLeft + 4.5f);` | todo_done.txt:80 ("full-body mouth completion inset"). |
| 260 | LeftFacingTwoHighTunnel_HoldUpAndLeft_PullsInsideAndCrawls | KEEP-DOCUMENTED | - | green | `Assert.Equal("CrouchedState", last.State);` | todo_done.txt:80. Mirror case. |
| 287 | FlushThreeHighTunnel_HoldUpFromHang_PullsInsideAndStands | KEEP-DOCUMENTED | - | green | `Assert.Equal("StandingState", last.State);` | todo_done.txt:80. A 33 px interior ≥ StandingHeight, so standing fits. |
| 303 | OverhangThreeHighTunnel_HoldUpFromHang_PullsInsideAndStands | KEEP-DOCUMENTED | - | green | `Assert.Equal("StandingState", last.State);` | todo_done.txt:80. |
| 319 | TwoHighTunnel_RisingFromAbove_PullsDirectlyIntoTunnel | KEEP-DOCUMENTED | - | green | `Assert.True(FirstFrame(trace, "LedgePullState") > 0, "never entered pull from above");` | todo_done.txt:80 ("tunnel-mouth rise catch"). |
| 334 | OneHighSlit_RefusesToPull_StaysHanging | KEEP-INVARIANT | - | green | `Assert.Equal(-1, FirstFrame(trace, "LedgePullState"));` | An 11 px slit is smaller than the 19.2 px hull, so it is impassable geometry. "Stays hanging" (rather than dropping) is a mild design choice. |
| 344 | NarrowTwoTileChimney_OpenTop_StillUsesFullStandingPull | KEEP-DOCUMENTED | - | green | `Assert.Equal("StandingState", last.State);` | todo_done.txt:80 ("ceiling-aware gate height"): the opposite wall is not a ceiling. Weak, because the guard is described only in a test comment. |
| 359 | RisingGrabIntoFlushTwoHighTunnel_HoldUp_PullsIntoTunnel (Theory ×3) | KEEP-DOCUMENTED | - | green 3/3 | `AssertInsideTwoHighTunnelRight(trace[^1]);` | todo_done.txt:80-81. The (belowLip, vy) pairs are scenario inputs, not expectations. |
| 374 | FallingPastFlushTwoHighTunnel_WallSlideAndHoldUp_PullsIntoTunnel | KEEP-DOCUMENTED | - | green | `AssertInsideTwoHighTunnelRight(trace[^1], minX: WallLeft + 2f * TS);` | todo_done.txt:80. |
| 392 | OneTileThickTunnelRoof_OpenSkyAbove_PullsIntoTunnelNotOverRoof | KEEP-DOCUMENTED | - | green | `AssertInsideTwoHighTunnelRight(trace[^1]);` | todo_done.txt:80. Lattice fallback within GripReach (LedgeStates.cs:486). |
| 414 | OverhangingAwningOverShaft_OpenSkyOnTop_DucksUnderAndStands | KEEP-DOCUMENTED | - | green | `Assert.True(last.X >= WallLeft + 5f && last.Y < CornerTopY - 18f, …)` | todo_done.txt:80. The `-18f` "on top" line is a hand number, but loose. |
| 439 | SteppedCeiling_ThreeHighMouthToTwoHighTunnel_PullsInAndCrawls | KEEP-DOCUMENTED | - | green | `AssertInsideTwoHighTunnelRight(trace[^1], minX: WallLeft + 3f * TS);` | todo_done.txt:80. |
| 465 | OpenLedge_ClipFilterPasses_NeverTriggersLatticeFallback | KEEP-DOCUMENTED | - | green | `Assert.False(usedFallback);` | Contract of `PathTracker.BuildClipOrFallback` (PathTracker.cs:533): keep the preset clip when unobstructed. Weak, because it is grounded only in code comments (LedgeStates.cs:486). |

### MTile.Tests/Sim/ReferencePathTests.cs — class ReferencePathTests — 5 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 46 | ReferenceFrame_BindsEntryAndGate | KEEP-INVARIANT | - | green | `Assert.Equal(gate, frame.Map(new Vector2(1f, -1f)));` | Pure-function contract: endpoints bind and mirroring follows the sign (Corrector/MAP.md:20 "two-anchor affine retarget"). |
| 67 | AnchoredFrame_RescalingClipSpace_LeavesTheWorldArcUnchanged | KEEP-INVARIANT | - | green | `Assert.True(Vector2.Distance(a, b) < 1e-3f, …)` | Invariant: rescaling clip space does not change the world arc. |
| 92 | AnchoredFrame_DegenerateAxis_FallsBackToPixels | KEEP-INVARIANT | - | green | `Assert.Equal(1f, frame.Scale.X);` | API contract: no divide-by-zero on a degenerate axis. |
| 141 | LedgePull_ClipDriven_DeliversStandingOnTop | SUSPECT-PINNED-NUMBER | high | RED | `Assert.True(pullEnd - pullStart < 15, "pull ran 23 frames — timed out instead of completing")` | The comment says it: "0.5s = 15 frames at dt=1/30". At the canonical 1/60, MaxLipManeuverTime 0.5 s is 30 frames, so a 23-frame pull **completed inside the real cap**. The "timed out" message is the test's own misreading. In BACKLOG §5's 60 fps note and the 2026-11-24 note, where "pull times out at 23 frames" repeats the misreading. The later delivery asserts were never reached, so they are unverified. Rewrite candidate: yes (`SimFrames.FromSeconds(MaxLipManeuverTime, Dt)`). Not deletable (BACKLOG §5). |
| 208 | Dropdown_ClipDriven_SlipsOffAndLandsNearTheWall | SUSPECT-PINNED-NUMBER | low | green | `Assert.True(last.X > DropEdgeX && last.X < DropEdgeX + 50f, …)` | The rule ("the slip-off must not fling", DropdownExitVelMult) is grounded only in a code comment and config; the 50 px window is a hand number. Rewrite candidate: yes (bound the landing x from DropdownExitVelMult × fall time). |

### MTile.Tests/Sim/VaultJumpAndLipReproTests.cs — class VaultJumpAndLipReproTests — 3 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 19 | HoldJumpDuringVault_Corridor_Trace | SUSPECT-VACUOUS | high | green | (none) | The header says "Diagnostic — no asserts". Trace print only. The geometry is the old 16 px corridor (ceiling row 2, a 3-row interior = 33 px at 11 px). |
| 79 | JumpDuringCommittedVault_OpenSky_Trace | SUSPECT-VACUOUS | high | green | (none) | No asserts. The comments describe a "vault commits at x≈292 … step face x=320" that no longer matches the geometry: col 20 is now at 220. |
| 120 | WalkOffLedge_TuckDrag_Trace | SUSPECT-VACUOUS | high | green | (none) | No asserts. Its subject, "the fold's envelope reference" anchor re-binding and the TuckReachDown unbind, is the pre-lattice ambient machinery. 16 px comment geometry. |

---

### MTile.Tests/JumpFromCompressedTests.cs — class JumpFromCompressedTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 27 | HeldJump_LandsCleanly_NoDamageNoStun | SUSPECT-STALE-ENGINE | high | green | `Assert.True(sawJumping, …); Assert.Equal(postSettleHealth, player.Health)` | The pre-tile-size spawn `(80, 141)` ("Floor top y = 160") was never converted. At TS=11 the only floor row spans y 110..121, so the body starts *below* the terrain and falls into the void. It never lands, so the HP check cannot fail, and `"Jumping"` is satisfied by `DoubleJumpingState`. Triage 59ddb62 converted the sibling test (restY) but not this one. The rule itself is a real regression (header: crush threshold vs jump landing). Rewrite candidate: yes (use `10*TileSize - SimRunner.StandRest` as the sibling does). Do not drop the regression. |
| 87 | HeldJump_ThenImmediatelyJumpAgain_SecondJumpFires | KEEP-REGRESSION | - | green | `Assert.Contains("Jumping", player.CurrentStateName)` | The class header documents the bug: a landing crush put the player in hitstun, which ate the next jump. The fixture is TileSize-derived (59ddb62). |

### MTile.Tests/JumpServoTests.cs — class JumpServoTests — 5 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 14 | FromRest_PushesUpAtFullAuthority | KEEP-REGRESSION | - | green | `Assert.Equal(-Accel - Cancel, f, 3)` | Pure-function contract with test-local parameters. Pins the fixed "servo could only brake" bug (clamp [0,maxAccel]); header comment, commit 0eea9bb. |
| 21 | BelowTarget_PushesUp_ButNeverPastIt | KEEP-REGRESSION | - | green | `Assert.Equal(Target, next, 3)` | Same bug, 0eea9bb. The exact landing on the target is a closed-form property of the servo. |
| 31 | AboveTarget_Brakes | KEEP-INVARIANT | - | green | `Assert.True(f > -Cancel, …)` | Sign contract of a pure function. |
| 38 | AtTarget_HoldsIt | KEEP-INVARIANT | - | green | `Assert.Equal(-Cancel, JumpServo.Force(Target, 0f, Target, …), 3)` | Fixed-point contract of a pure function. |
| 42 | MovingSource_TargetIsRelative | KEEP-INVARIANT | - | green | `Assert.True(f < -Cancel, "relative target ignored the source's own rise")` | Frame-relative contract, relational. |

### MTile.Tests/Sim/AvalancheRideTests.cs — class AvalancheRideTests — 9 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 45 | AngleSweep_ReportsMetricTable (Theory ×24) | KEEP-DOCUMENTED | - | green 24/24 | `Assert.True(committed.Count > 0 …); Assert.False(float.IsNaN(s.Pos.X) …); Assert.True(metrics.MaxJerk < 5000f …)` | Plans/AVALANCHE_RIDING_V2.md:136-141 "Two-stage pinning": structural facts only (commit, NaN, tunnel). The 5000 jerk cap is a deliberately generous teleport catch. |
| 80 | RealMassBall_RidesComparablyToScriptedWave | KEEP-DOCUMENTED | - | green | `Assert.True(ballCommitted.Count > 0, …)` | Structural NaN/tunnel/commit checks, as the plan asks (AVALANCHE_RIDING_V2.md:136-141). The name over-claims: no comparison is asserted. Its helper `RunWithMassBall` is the only check on the real-entity path. |
| 173 | RelativeSteering_HoldRight_ShiftsAlongWaveFrame | SUSPECT-VACUOUS | medium | green | `Assert.False(float.IsNaN(dNeutral.X) \|\| float.IsNaN(dSteered.X))` | The only assertion is NaN on the final displacement, which the AngleSweep rows already cover. The plan's actual rule (AVALANCHE_RIDING_V2.md:109 "shifts position along the wave frame while retaining most of the transport ratio") is not asserted. Its value is diagnostic output. |
| 211 | JumpInheritance_FlatVsLiveRide_ReportsVelocity | SUSPECT-VACUOUS | medium | green | `foreach (var s in ride) Assert.False(float.IsNaN(s.Vel.X) \|\| …)` | NaN-only; the comment says "don't assert sign/magnitude". The real assertion is in JumpMidRide_LaunchesInCarrierFrame (line 268), which supersedes it. |
| 268 | JumpMidRide_LaunchesInCarrierFrame | KEEP-DOCUMENTED | - | green | `Assert.True(rideVy <= flatVy - Margin, …)` | Invariant #4 "Momentum survives the jump" (AVALANCHE_RIDING_V2.md:20, :38, :225-230). The check is relational against a flat-ground control. The 25 px/s margin is labelled as a mechanism margin. |
| 328 | NoProximityTheft_WavePassingBeside_NeverEntersCarried | KEEP-DOCUMENTED | - | green | `Assert.False(metrics.CatchRate, …)` | Invariant #5 (AVALANCHE_RIDING_V2.md:24, :115). The plan says "one tile beside", but the test uses 8 tiles, which is a weaker check. |
| 352 | EndOfWave_SmallBudgetDiesMidRide_ReturnsToLocomotion | KEEP-DOCUMENTED | - | green | `Assert.True(finalState is "StandingState" or "FallingState" or "CrouchedState", …)` | AVALANCHE_RIDING_V2.md:117 "budget exhausts mid-ride → decays into falling/standing". It does not bound post-wave AppliedForce as the plan also asks. |
| 395 | EndOfWave_PreservesMomentumIntoCoast (Theory ×5) | KEEP-REGRESSION | - | green 5/5 | `Assert.True(afterEnd.Vel.X >= endVx - 40f, …); Assert.True(samples[i].Force.Y <= 1f, …)` | Pins the grace servo that braked the coast to zero ("previously braked near zero", added 0d31a44 over abb6ec8's ride work). Also covers plan :117 "no stale carry force". The 40 px/s is derived in a comment from AirDrag 300 × 0.1 s and is a mild pin. |
| 455 | JumpNearEndOfWave_AddsJumpOntoAvalancheVelocity (Theory ×6) | SUSPECT-PINNED-NUMBER | medium | green 6/6 | `Assert.True(addedUp >= 100f, …)` | The rule is documented (jump in carrier frame, never DoubleJump/WallJump; AVALANCHE_RIDING_V2.md:225-230). "≥100 px/s added" is a literal against the comment's "flat-ground held jump adds ~145", which is a jump-tuning number. BACKLOG 5.23 line 171 already counted one AvalancheRide row red after the air-physics change. Rewrite candidate: yes (measure the flat-ground jump's Δvy in the same test, as line 268 does, and require ≥ ~0.7× of it). |

### MTile.Tests/Sim/AvalancheWallTests.cs — class AvalancheWallTests — 9 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 69 | WaveStopsAtWall_NothingBeyondOrInside | KEEP-DOCUMENTED | - | green | `Assert.True(ball.StoppedAtWall …); Assert.DoesNotContain(dirt, c => c.x >= 22)` | Plans/TODO_CAMPAIGN.md:150 (#4: "MassBall stops at solid its wave didn't request … lump deposit at the face, foreign-solid spill dropped"). The `dirt.Count > 10` is a loose sanity floor. |
| 93 | NoWall_SameLaunchFliesPastTheWallLine | KEEP-DOCUMENTED | - | green | `Assert.Contains(dirt, c => c.x >= 24)` | Anti-vacuity control for line 69, same doc. |
| 107 | OwnBarricade_StopsTheWave_NoLeakThroughOneThickWall | KEEP-DOCUMENTED | - | green | `Assert.DoesNotContain(dirt, c => c.x >= 20)` | TODO_CAMPAIGN.md:150 ("swept path so fast balls can't skip 1-tile walls", "foreign-solid spill dropped"). |
| 130 | GrowingBarricade_StopsTheWave | KEEP-DOCUMENTED | - | green | `Assert.True(stopped); Assert.DoesNotContain(dirt, c => c.x >= 20 && c.y >= FloorRow - 3)` | Weak keep: that a sprouting barricade counts is stated only in the test comment. The doc says "solid". |
| 153 | OwnDeposits_AndLaunchSolid_DoNotStopIt | KEEP-DOCUMENTED | - | green | `Assert.False(everStopped); Assert.True(span >= 10, …)` | TODO_CAMPAIGN.md:150 ("cells its OWN wave requested", "arming after release"). The span ≥10 tiles is a loose floor. |
| 175 | SnapshotMidFlight_ReplaysIdentically | KEEP-INVARIANT | - | green | `Assert.Equal(first[f], sim.Checksum())` | Rollback determinism. |
| 201 | NonRider_PinnedAgainstWall_TakesHeavyCrush (Theory ×4) | KEEP-DOCUMENTED | - | green 4/4 | `Assert.True(lost >= 1.5f, …)` | TODO_CAMPAIGN.md:150 "wave pin crush 1.5 HP for non-riders". The number is the documented one, but it is a hard literal, not read from code. |
| 226 | RiderAtWall_IsNotBilledThePin | KEEP-DOCUMENTED | - | green | `Assert.True(rode); Assert.True(lost < 1.5f, …)` | Rider exemption ("for non-riders", TODO_CAMPAIGN.md:150). |
| 247 | UntaggedBuild_AgainstWall_IsNotAWavePin | KEEP-DOCUMENTED | - | green | `Assert.Equal(0, pinned)` | AVALANCHE_RIDING_V2.md:24-25 invariant 5 ("untagged building … keep today's symmetric-shell behavior"). |

### MTile.Tests/Sim/CorrectionSolverTests.cs — class CorrectionSolverTests — 7 methods

All seven are analytic oracles on `CorrectionSolver` (live: PathTracker and the climb probe solve through it). Header: "BALLISTIC_CORRECTOR_PLAN build step 3 … permanent debugging oracle". `DeltaWeight > 0` is still exercised live via `ManeuverCorrector.Run` (`ManeuverCorrector.cs:60`). PathTracker zeroes it.

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 42 | SingleRow_SingleForceRoot_UniformProfileOnConstraintSurface | KEEP-INVARIANT | - | green | `Assert.True(MathF.Abs(got - uniform) < 0.05f * uniform + 1e-3f, …)` | Closed-form optimum (m/S) of the preconditioned solver. |
| 74 | SingleTickVelocityRoot_NeededDeltaV_IsDepthOverLever | KEEP-INVARIANT | - | green | `Assert.True(MathF.Abs(got - expected) < 0.02f * expected, …)` | Closed form δv = m/((T+1)dt). |
| 93 | SpreadCorrection_PeakAmplitude_NearTwoMOverTcSquared | KEEP-INVARIANT | - | green | `peak > 0.9f * constantSpread && peak < 1.6f * constantSpread` | Physics order-of-magnitude oracle, relational. |
| 115 | Passivity_RedirectCannotMeetUpwardDemand_ResidualFlags | KEEP-INVARIANT | - | green | `Assert.True((coast[k] + z[k]).Length() <= coast[k].Length() + 1e-3f, …)` | Redirect passivity (Thales disc) plus an honest residual. Pure contract. |
| 144 | DeltaWeight_NoBangBang_AndNeverWorsensSmoothness | KEEP-INVARIANT | - | green | `Assert.True(MaxStep(zSmooth) <= MaxStep(zSharp) * 1.001f, …)` | Monotonic relation in wΔ, plus a no-bang-bang check vs cap. |
| 180 | ForceCap_IsRespected_EveryTick | KEEP-INVARIANT | - | green | `Assert.True(z[k].Length() <= cap + 1e-3f, …)` | Cap admissibility. |
| 196 | Solve_IsDeterministic_BitwiseRepeatable | KEEP-INVARIANT | - | green | `Assert.Equal(z1[i], z2[i])` | Determinism. |

### MTile.Tests/Sim/CorrectorHoleJumpTests.cs — class CorrectorHoleJumpTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 52 | NeutralJump_OffCenter_ThreadsHole (Theory ×5) | SUSPECT-PINNED-NUMBER | medium | **RED 5/5** | `Assert.True(minY + bottom < CeilTop, $"did not clear the hole: …")` | **Red, not in BACKLOG §5.** It is listed only in Plans/TODO_CAMPAIGN_full_reds.txt:75-79 and TODO_CAMPAIGN.md:152 ("CorrectorHoleJump 4", not attributed). It fails even at dx=0, so off-center correction is not the cause: the body never gets through at all. Literal fixture: the ceiling top is at 55 and the rest center is ≈89.8, so the jump must rise ~42 px. That was tuned in db56d8f (2026-10-15) against the old impulse+hold jump (~44 px). The resource-model refactor deliberately settled the ground jump at ~33 px full hold (Plans/MOVEMENT_RESOURCE_MODEL.md:289-291, :931-934). This is most likely a stale pin of the jump apex, not a broken threading rule. Unknown: whether hand contact on the lips was meant to add lift. Rewrite candidate: yes (put the ceiling at the measured full-hold apex minus a margin so threading, not height, is tested). |
| 70 | CrouchedInCorridor_DownOverHole_DropsThrough (Theory ×2) | KEEP-REGRESSION | - | green 2/2 | `Assert.True(maxY > 100f, …)` | The stale floor-contact bug is documented in the method comment and commit db56d8f. Plans/MOVEMENT_RESOURCE_MODEL.md:1001-1004 records it as the constraint that blocked a Dropdown fix. The 100 px threshold is the fixture's lower-floor geometry, not tuning. |

### MTile.Tests/Sim/CoveredJumpStunGateTests.cs — class CoveredJumpStunGateTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 47 | Sanity_NoStun_CoveredJumpFires | KEEP-REGRESSION | - | green | `Assert.Contains(frames, f => f.State.Contains("CoveredJump"))` | Anti-vacuity control for the regression below. The fixture is TileSize-derived (59ddb62). |
| 64 | StunActive_HoldSpaceLeftUnderOverhang_DoesNotCoveredJump | KEEP-REGRESSION | - | green | `Assert.DoesNotContain("CoveredJumpState", states)` | Stun escape via CoveredJump, Plans/Archive/ARBITRATION_CLEANUP_PLAN.md Task 2c. Rule also in Character/MAP.md:67 ("stun or grabbed blocks Jump"). The test comment cites the un-archived path, which no longer exists. |

### MTile.Tests/Sim/DropdownTests.cs — class DropdownTests — 7 methods

Context: the 11 px triage (59ddb62) moved the drop edge to x=110 and raised `StartPosition.Y` from 60.5 to 35.5 in only three methods. That fix's own comment says 60.5 is "5.5px BELOW the new platform top — embedded … masking the hang test entirely". The other four methods still use y=60.5, and two of them also kept old-grid X values (edge "160").

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 39 | HoldDown_HangingOverRightEdge_FiresDropdown (Theory ×4) | KEEP-REGRESSION | - | green 4/4 | `Assert.True(fired, …)` | Positive half of the user-reported "Dropdown fired too eagerly" fix (class comment). The fixture was correctly rebuilt in 59ddb62. The "any portion hanging" gate is stated only in the test comment, so this is a weak doc. |
| 89 | HoldDown_FullyOnPlatform_DoesNotFireDropdown (Theory ×4) | SUSPECT-STALE-ENGINE | high | green 4/4 | `Assert.False(fired, …)` | 16 px-grid geometry. The comments still say "edge=160" and "body.Right = 159.5 … on the platform", but the platform now ends at x=110. Rows 120, 148 and 153.5 spawn the body in open air past the edge, so it falls to the lower floor and Dropdown can never fire. Row 80 spawns it at y=60.5, embedded mid-platform. The user-reported bug is effectively untested. Rewrite candidate: yes (x inside [6, 104], y = 55 − StandRest). Rewrite, don't delete. |
| 134 | HoldDown_HangingOverRightEdge_SlidesRight (Theory ×4) | SUSPECT-STALE-ENGINE | medium | green 4/4 | `Assert.True(last.X > startX + 1f, …)` | Same X rows as line 39 but with the un-fixed y=60.5. Per the triage comment, that embeds the body in the corner, and overlap resolution pushes it sideways into open air, i.e. rightward. It probably passes regardless of Dropdown's direction logic, so the standstill direction-confusion regression is masked. Rewrite candidate: yes (y=35.5 as in line 39). |
| 179 | ReleaseDown_PastTheEdge_ChainsIntoLedgeGrab | KEEP-DOCUMENTED | - | green | `Assert.True(last.State.Contains("LedgeGrab"), …)` | BACKLOG.md:29 item 1.8 (DONE, cites DropdownTests.cs:170-211). Fixture fixed in 59ddb62. |
| 230 | ReleaseDown_BeforeTheEdge_CancelsWithoutGrab | SUSPECT-STALE-ENGINE | high | green | `Assert.DoesNotContain(frames, f => f.State.Contains("LedgeGrab"))` | Start (155.5, 60.5) with release at x>156.5 "safely short of x=160" are old-grid values. The platform ends at 110, so the body starts 45 px past the edge in open air and simply falls; no Dropdown or cancel ever happens. The BACKLOG 1.8 "cancel" half is untested. Rewrite candidate: yes (start ≈100, y=35.5, release before x=110). |
| 269 | HoldDown_Throughout_NeverChainsIntoLedgeGrab | KEEP-DOCUMENTED | - | green | `Assert.Contains(frames, … "Dropdown"); Assert.DoesNotContain(frames, … "LedgeGrab")` | BACKLOG.md:29 item 1.8 ("unless they're holding down"). Fixture fixed. |
| 296 | HoldDown_HangingOverLeftEdge_SlidesLeft (Theory ×4) | SUSPECT-STALE-ENGINE | medium | green 4/4 | `Assert.True(last.X < startX - 1f, …)` | X values are correct for the new grid, but y=60.5 embeds the body in the platform's left corner. As with line 134, the overlap push alone probably produces the slide. Rewrite candidate: yes (y=35.5). |

### MTile.Tests/Sim/LatticeCorridorEntryTests.cs — class LatticeCorridorEntryTests — 1 method

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 113 | HoldRight_EntersPlanned_WithoutASmack (Theory ×4) | SUSPECT-PINNED-NUMBER | medium | green 2/4, skip 2/4 | `Assert.True(r.PeakImpulse <= MaxImpulse, …); Assert.True(r.Route * 2 > r.Lattice, …)` | The rule is documented (Plans/LATTICE_PLANNING_OBJECTIONS.md:63 objection 5; BACKLOG.md:33 §1.12). The two skipped rows are BACKLOG §5 "Deliberately skipped" (BACKLOG.md:185). The thresholds are self-described as "set from the post-fix measurement, 2026-09-05" (MaxImpulse 60, MaxEntryFrames 90). The fixture injects 100 px/s, now 1.67× `MaxWalkSpeed` 60 after the 2026-10-19 slowdown, so the approach is no longer a walk-in. Rewrite candidate: yes (approach at `cfg.MaxWalkSpeed`; keep the Route-majority and phase-pair relation; express the impulse ceiling relative to the step-0 phase-0 run). |

### MTile.Tests/Sim/SpeedInvariantTests.cs — class SpeedInvariantTests — 4 methods

The speed-cap rule is documented: BACKLOG.md:55 (1.19) and :57 (1.21). Bounds are read from `MovementConfig`, except the literal `90f /* the deleted CorrectorAirSpeed */`. All three fixtures keep 16 px-grid start positions from eb3624c (2026-07-28; never touched by the 59ddb62 triage). The `AssertSpeedInvariants` tolerances were widened twice (+5 in b497767/ed982d2).

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 171 | VaultCourse_HoldingJump_NeverRocketsPastTheCap | SUSPECT-STALE-ENGINE | medium | green | `Assert.Empty(violations)` | The rule is legit (b5c417b rocket class, BACKLOG 1.19). The start (12, 72) is 6 px inside the floor row (floor top 66 at TS=11; it was 24 px above the old 96). There is no progress assertion, so a body that never runs the vault course passes. Rewrite candidate: yes (start at 66 − StandRest; assert the course is traversed). Never delete. |
| 181 | VaultCourse_PlainRun_StaysInsideAllBounds | SUSPECT-STALE-ENGINE | medium | green | `Assert.Empty(violations)` | Same fixture defect as line 171. BACKLOG 1.21. Rewrite candidate: yes (same). |
| 189 | BumpyCorridor_FoldChannels_StayInsideAllBounds | SUSPECT-STALE-ENGINE | medium | green | `Assert.Empty(violations)` | Start (24, 74) is 8 px inside the floor row (floor top 66). No progress assertion. Rewrite candidate: yes (same). |
| 197 | FastApproach_LipTimingDemand_IsCappedAtTheAssistBound | SUSPECT-STALE-ENGINE | medium | green | `Assert.Empty(violations)` | Start (40, 56) is inside the floor (floor top 55), and the body bottom is ~8 px deep. The 150 px/s "sprint" is 2.5× the current walk cap; that is fine for a growth-only invariant. The lip-timing term it names belongs to the climb trigger probe (BallisticPredictor), which is still live. Rewrite candidate: yes (StandRest start; assert the step is reached). |

### MTile.Tests/Sim/StairClimbTests.cs — class StairClimbTests — 7 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 43 | WalkIntoStairs_ClimbsSmoothlyToTheTop | KEEP-DOCUMENTED | - | green | `Assert.True(topFrame > 0 …); Assert.True(climbSeconds < 6f …); Assert.True(backslides < 30 …)` | BACKLOG.md:53 (1.17, DONE, cites this test); Plans/MOVEMENT_NIGHT_PLAN.md:49. The 6 s and 30-frame bounds are generous. A comment still says "160px up" (old grid), which is cosmetic. |
| 124 | RegularFlight_IsOneStairClimb_AtHoverHeight_NotAChainOfVaults | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(hMean >= 15f …); Assert.True(hMin >= 12f …); Assert.True(vyMin > -130f …); Assert.True(… topFrame * Dt < 4f …)` | Added with StairClimbState in c16d5ad. "One state owns the flight" is stated only in code and commit (weak). The hover 15/12 px, the -130 px/s spike and the 4 s bound are measured feel numbers. It went red after the 2026-10-19 slowdown (BACKLOG.md:208) and green again in the resource refactor (MOVEMENT_RESOURCE_MODEL.md:1041), which shows it moves with tuning. Rewrite candidate: yes (derive the hover floor from `FoldProfile.Stairs`'s hover offset; keep the single-state assertion; express the time bound relative to MaxWalkSpeed). |
| 149 | TwoColumnTreads_KeepTheClimbAcrossTheWholeTread | SUSPECT-ASSUMED-DESIGN | low | green | `Assert.All(middle, f => Assert.Equal("StairClimbState", f.State))` | That a 2-wide-tread (~27°) flight is StairClimb's territory, and never a walk or vault, is stated nowhere but this test and c16d5ad. Plausible, but undocumented. |
| 160 | JumpPreemptsTheStairClimb | KEEP-DOCUMENTED | - | green | `Assert.Contains(frames.Skip(first), f => f.State.Contains("Jump"))` | MovementPriorities.cs:115-122 (climb band 29 below every launch passive); CODEBASE_OVERVIEW.md:290. |
| 177 | LoneStepOrFlat_NeverClaimsTheStairClimb (Theory ×2) | KEEP-INVARIANT | - | green 2/2 | `Assert.DoesNotContain(frames, f => f.State == "StairClimbState")` | The flat row is an invariant (nothing to climb). The 1-step row ("a lone step is the vault's") is design, supported only by a code comment and MovementPriorities.cs:118 ("a regular flight"). |
| 187 | TreadDeletedMidClimb_EndsTheClimbAtTheGap | KEEP-INVARIANT | - | green | `Assert.True(lastClimbX < gapCol * Chunk.TileSize, …)` | Terrain edited under a running state must make the state yield, not climb into air. Structural. |
| 218 | Disabled_FallsBackToTheVaultChain | SUSPECT-STALE-ENGINE | medium | green | `Assert.Contains(frames, f => f.State == "ParkourState")` | Exercises a non-shipped configuration. Tests run code defaults (`ParkourEnabled` = true), but configs/movement_config.json:56 ships `ParkourEnabled: false` (BACKLOG.md:214 records the mismatch). With the shipped tuning the fallback cannot be Parkour. Rewrite candidate: yes (assert any climb-family state: Parkour, Mantle or ArcJump). |

### MTile.Tests/Sim/SwimmingFluidTests.cs — class SwimmingFluidTests — 20 methods

The class header says "Behaviour only: no swim speeds, heights or cooldown lengths are pinned". That holds: cooldowns are read from `MovementConfig`. The spec is Plans/TODO_GROUP_D_PLAN.md D7 (:38), §3 (:363-475) and the Phase 5 test list (:545-556).

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 86 | IdleAtTheSurface_FloatsHeadOut_WithoutLeavingTheWater | KEEP-DOCUMENTED | - | green | `Assert.False(s.Fluid.HeadSubmerged …); Assert.True(MathF.Abs(… - y0) < 0.5f, "without bobbing")` | TODO_GROUP_D_PLAN.md:389-391 (neutral hover, head-out at 0.70) and :547. The <0.5 px is the plan's "no bobbing". |
| 102 | SpaceWhileFallingIn_NeverDryDoubleJumpsInTheWater | KEEP-REGRESSION | - | green | `Assert.Equal(0, s.Count(nameof(DoubleJumpingState)))` | TODO_GROUP_D_PLAN.md:595 ("a dry double jump can't fire on the water-entry frame"), 178725b. |
| 121 | DryJumpRisingIntoWater_BecomesSwimming | KEEP-REGRESSION | - | green | `Assert.Equal(nameof(SwimmingState), s.State)` | TODO_GROUP_D_PLAN.md:595 ("a dry jump's coast ends when it rises into water"), 178725b. |
| 140 | HoldingDown_Dives | KEEP-DOCUMENTED | - | green | `Assert.True(s.P.Body.Position.Y > y0 + T, …)` | D7 (:38) "Down = dive"; :549. |
| 150 | HoldingSpace_IsOneJump_NeverAContinuousSwimUp | KEEP-DOCUMENTED | - | green | `Assert.Equal(1, s.Count(nameof(WaterJumpState))); … < 1f, "held Space must not keep swimming up"` | D7 "never continuous upward swim"; :549. |
| 164 | LeftRightOnTheLakebed_SwimsInsteadOfWalking | KEEP-DOCUMENTED | - | green | `Assert.All(s.States, st => Assert.Equal(nameof(SwimmingState), st))` | :445, :548. |
| 177 | FloorPushOff_LaunchesAndHandsBack_WithoutACooldown | KEEP-DOCUMENTED | - | green | `Assert.Equal(before, s.P.Abilities.WaterDoubleJumpReadyFrame); Assert.True(held > tap, …)` | :452 (no cooldown), :457 (time-bounded, never stalls), :550 (variable hold). Relational. |
| 209 | WaterDoubleJump_RefiresOnlyOffItsCooldown_AndKeepsTheAirDoubleJump | KEEP-DOCUMENTED | - | green | `Assert.NotEqual(nameof(WaterJumpState), s.State); // still cooling down` | :453, :553. The cooldown is read from `WaterDoubleJumpCooldown`. |
| 227 | WadingBelowEntrySubmersion_JumpsLikeOnDryLand | KEEP-DOCUMENTED | - | green | `Assert.Contains(nameof(JumpingState), s.States); Assert.DoesNotContain(nameof(WaterJumpState), s.States)` | :444, :554. Has a fixture self-check (`sub < EntrySubmersion`). |
| 250 | ShiftDash_RunsItsFullCourseAlongTheLakebed_AndAimsDown | KEEP-DOCUMENTED | - | green | `Assert.Equal(openFrames, CountRun(bed.States, nameof(DashState))); Assert.True(down.P.Body.Velocity.Y > 0f, …)` | :472-473 (no lakebed cancel, no take-off clamp underwater). Relational against a mid-water reference dash. |
| 291 | ShiftDash_InWater_WaitsOutItsCooldown | KEEP-DOCUMENTED | - | green | `Assert.NotEqual(nameof(DashState), s.State); // still cooling down` | D7 and :463-471. Reads `WaterDashCooldown`. |
| 309 | Swimming_IsSlowerThanMovingOnLand | KEEP-DOCUMENTED | - | green | `Assert.True(water.P.Body.Velocity.X < land.P.Body.Velocity.X, …)` | :551 ("relative check only"). |
| 322 | LooseObjects_StillSinkInWater | KEEP-DOCUMENTED | - | green | `Assert.True(body.Position.Y > y0 + T, …)` | :392 (`WaterObjectBuoyancy` 0.82 keeps non-player bodies sinking). |
| 337 | SwimmingWaterJumpsAndDashes_ReplayBitForBit_AcrossASnapshotRestore | KEEP-INVARIANT | - | green | `Assert.True(live[i] == Probe(sim), …)` | Rollback determinism (also :555). |
| 377 | FloorPush_DoesNotChainInMidWater_AndShallowSurfaceUsesDoubleJump | KEEP-REGRESSION | - | green | `Assert.Equal(WaterJumpKind.DoubleJump, s.P.CurrentMoveVars.WaterJumpKind)` | 27c5260 "tighten HasUnderwaterFloor": a free FloorPush re-chaining in mid-water was the bug. Has a fixture self-check (`bedGap > T`). |
| 418 | SurfaceJumpTap_IsNotSlammedDownByIdleSurfaceDamping | KEEP-REGRESSION | - | green | `Assert.True(vyAfter <= vyBefore * 0.80f, …); Assert.True(y0 - minY > 6.5f, …)` | 27c5260 "gate IdleSurfaceDamping on vy > 0". Mild pins: vy < −50, rise > 6.5 px and the 0.80 ratio are feel-adjacent. If it goes red on a swim retune, rewrite against `WaterDoubleJumpSpeed`. |
| 455 | UnderwaterSteps_StaySwimming_NeverMantleOrStairClimb | KEEP-DOCUMENTED | - | green | `Assert.DoesNotContain(nameof(MantleState), s.States); Assert.DoesNotContain(nameof(StairClimbState), s.States)` | :443 (ClimbManeuverBase/StairClimb suppressed while HeadSubmerged), :445; 27c5260 "keeping underwater steps pure swimming". |
| 478 | SwimmingIntoDryBank_FromDeepWater_AutoMantlesOutOntoShore | KEEP-DOCUMENTED | - | green | `Assert.Contains(nameof(MantleState), s.States); Assert.Equal(nameof(StandingState), s.State)` | :443 ("with the head out these stay available … for climbing onto a bank"); 27c5260 "deep-water dry-bank MantleState exit". Note: the plan's Phase 5 list (:552) specified a held bank hop (SurfaceHop), but this asserts Mantle, a departure recorded only in the commit. Weak doc for the Mantle choice. |
| 515 | WaterfallCliff_EntersWaterWallSlide_AndWallJumpsToSummit | KEEP-DOCUMENTED | - | green | `Assert.True(sawWaterWallSlide …); Assert.True(wallJumps >= 3 …); Assert.True(… Bounds.Bottom <= 29f * T + 1f …)` | Weak keep: WaterWallSlideState appears only in commit d44f8aa, not in TODO_GROUP_D_PLAN. The fixture is literal tile coordinates in the authored `group_d_show` stage (183, 43.5, 186.5, row 29), so it breaks on any stage edit. |
| 555 | WaterWallSlideAndWallJump_ReplayBitForBit_AcrossSnapshotRestore | KEEP-INVARIANT | - | green | `Assert.True(live[i] == Probe(sim), …)` | Rollback determinism. It also pins WaterWallSlide at f16 as a fixture precondition on the same literal stage coordinates. |

### MTile.Tests/Sim/TerrainForestTrunkTests.cs — class TerrainForestTrunkTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 63 | GeneratedTrunks_CanBeClimbedByRepeatedJumps | KEEP-DOCUMENTED | - | green | `Assert.True(trees.Count >= 5, …); Assert.True(stuck.Count == 0, …)` | Plans/TODO_GROUP_D_PLAN.md:543 (Phase 4: "jump-climbs vertically up tall trunks") and :587 (campaign log: all clear trunks in the generated forest climbable). The climb floor `ClimbRows - 4` = 4 tiles is loose. Depends on the `forest` generator output. |
| 92 | Walking_IsNotBlockedOrGrabbedByTrunks | KEEP-DOCUMENTED | - | green | `Assert.DoesNotContain(nameof(ZTrunkSlideState), states); Assert.True(blocked.Count == 0, …)` | :543 ("runs freely past -1 trunks without getting snagged"), :587. |

### MTile.Tests/Sim/AvalancheOrderingTests.cs — class AvalancheOrderingTests — 4 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 44 | BackIgnitionRepro_GrowthNeverStartsAheadOfDepositorPassage | KEEP-DOCUMENTED | - | green | `Assert.True(worstAhead <= ToleranceTiles * Ts, …)` | Spec test from Plans/AVALANCHE_RIDING_V2.md:125-131 (growth-start projection never runs ahead of the ball's passage). The "couple of tiles" tolerance is the plan's wording and is TS-derived. |
| 104 | PaintedStroke_ThenWave_FrontStaysMonotone | KEEP-REGRESSION | - | green | `Assert.True(worstAhead <= ToleranceTiles * Ts, "pre-seeded untagged stroke re-opened the back-ignition race…")` | Pins the None-claim rule for painted strokes (commit abb6ec8, "wave-claimed strokes"). The criterion is the same as the documented spec test above. |
| 161 | ManualSprouts_UntaggedRequest_KeepsSymmetricShellSemantics | KEEP-DOCUMENTED | - | green | `Assert.Equal(SproutFaces.Below \| SproutFaces.Left, sprout.Faces)` | AVALANCHE_RIDING_V2.md:132 says "keep symmetric shell semantics (pin current behavior)". The symmetric-shell rule is in CODEBASE_OVERVIEW.md:321 and World/MAP.md:70. Lifetime is read from config. |
| 205 | ShapeInvariance_TwoIdenticalRuns_ProduceIdenticalCommittedSets | KEEP-INVARIANT | - | green | `Assert.True(a.SetEquals(b), …)` | Determinism of two identical runs. It is a scaffold for the plan's lever-on/off shape invariance (AVALANCHE_RIDING_V2.md:133), so it is weak but it can fail. |

### MTile.Tests/Sim/ClimbArbitrationTests.cs — class ClimbArbitrationTests — 1 method

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 50 | JumpPress_InsideClimbTriggerWindow_JumpWins | SUSPECT-STALE-ENGINE | medium | green | `Assert.True(firstManeuver.State.Contains("Jump"), …)` | The rule is real (MovementPriorities.cs:99-103: the player's jump beats the climb at a lip), but the fixture is untouched 16 px geometry from bea651c (2026-07-28). On the 11 px grid the spawn (102,27) is inside the step block (x≥88, y 22–33). Also, `Contains("Jump")` matches `ArcJumpState`, a climb-family state, so the test cannot detect the bug it guards. Rewrite candidate: yes (TS-derived step, spawn at `SimRunner.StandRest`, assert the first maneuver `is JumpingState`/`RunningJumpState` by exact name). |

### MTile.Tests/Sim/CorrectorAnchorTests.cs — class CorrectorAnchorTests — 4 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 45 | TunnelVault_FlattenedArc_ClearsBothAndLandsInGate | SUSPECT-STALE-ENGINE | medium | RED | `Assert.True(frames.Any(f => f.State.Contains("Parkour")), "expected the corrector vault")` | Listed in BACKLOG §5 cluster B (do not delete). The 59ddb62 triage did not touch this test. Its geometry is 16 px: on the 11 px grid the spawn y=72 lies inside the floor row (66–77), and the 140/69/59.4/66 bounds are old-grid absolutes. Red now fails at the first assert (no Parkour ever) → stale pin/fixture, not evidence about the arc-flattening rule. Rewrite: rebuild from TS with the ceiling a margin inside the authored arc's apex. |
| 73 | TriggerFeasibility_SlabOverApproach_RefusesAndAcceptsWithoutIt | KEEP-DOCUMENTED | - | green | `Assert.False(Precondition(blocked), …); Assert.True(Precondition(open), …)` | Trigger-by-feasibility, BALLISTIC_CORRECTOR_PLAN.md:330. It calls the live `ArcJumpState.CheckPreConditions` (clip-or-lattice fallback) with TS-derived geometry. Caveat: the body is `Polygon.CreateRegular(R,6)`, not the trimmed player polygon. |
| 120 | Slalom_OpposedRows_ScheduledProfile_BothCleared | KEEP-DOCUMENTED | - | green | `Assert.True(early > 0f, …); Assert.True(late < 0f, …)` | BALLISTIC_CORRECTOR_PLAN.md:332,357 (slalom ⇒ scheduled opposed corrections). It is a pure `CorrectionSolver.Solve` contract on a synthetic problem, with no tuning values. |
| 155 | SingleCornerGraze_PeakBounded_NoSignFlips | KEEP-DOCUMENTED | - | green | `Assert.True(z[k].Length() <= bound, …)` / `Vector2.Dot(z[k], Up) >= -1e-3f` | BALLISTIC_CORRECTOR_PLAN.md:50 ("peak force near the 2m/t² floor"). The bound is derived (1.6·2m/t_c²). `DeltaWeight>0` is still live through `ManeuverCorrector.Run` (the climb trigger probe). |

### MTile.Tests/Sim/CorrectorExperimentsTests.cs — class CorrectorExperimentsTests — 4 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 32 | FlagOff_NoCorrectorVault_BodyStallsAtStep | SUSPECT-STALE-ENGINE | medium | RED | `Assert.True(frames.Any(f => f.X > 140f && f.Y < 12f), "flag on: vault should deliver on top")` | Red and NOT in BACKLOG §5. Untouched 16 px fixture: the comment says "top 48, lip x=128", while the 11 px step spans x 88–176 with its top at y 22. The spawn (12,20) overlaps the floor by about 7 px. The flag-off half (no Parkour/ArcJump when `CorrectorClimbEnabled=false`) is a sound A/B check. The red is in the flag-on delivery: `Vault_DtInvariantDelivery` uses the same start and terrain and delivers within 180 frames, so the 120-frame budget is likely too short after the 2026-10-19 ~20% slowdown. That makes it a stale pin, not a broken rule. Rewrite: TS-derived step, StandRest spawn, budget from MaxWalkSpeed. |
| 60 | Vault_FiresAcrossRunningSpeedBand | SUSPECT-STALE-ENGINE | medium | green 4/4 | `Assert.True(vaulted, …); Assert.True(delivered, …)` | 16 px literals ("trigger distance is 32", X>140, Y<12). The spawn (64,24) overlaps the floor. It passes only because the 16 px window happens to cover the 11 px step top. BALLISTIC_CORRECTOR_PLAN.md:56,330 says feasibility replaces speed bands, so "fires across the band" is a legitimate claim. The entry speeds 80–200 predate the ×0.8 slowdown. Rewrite candidate: yes (TS-derived step and delivery window, speeds as fractions of MaxWalkSpeed). |
| 78 | AmbientAirGraze_PreservesSpeedThroughCorner | SUSPECT-STALE-ENGINE | medium | RED | `Assert.True(minVxOff < 40f, $"baseline should bonk the corner…")` | BACKLOG §5 cluster A ("redirect"), do not delete. The trx shows it now fails the BASELINE assert (ambient off, minVx=142: no bonk at all). The fixture is 16 px: the floor is tile row 9 (y 99–110) and the spawn y=130 is below the floor, so the arc never meets the slab corner. The red says nothing about the redirect. Rewrite: rebuild the graze geometry from TS. |
| 116 | Vault_DtInvariantDelivery | SUSPECT-PINNED-NUMBER | medium | RED 2/2 | `Assert.True(MathF.Abs(restY - 8f) < 2.5f, …)` | BACKLOG §5 cluster A. The dt theory is deliberate (BACKLOG.md:167 "run BOTH 1/30 and 1/60 to check rate invariance"). The trx shows BOTH rows fail with an identical rest y=1.80, so rate invariance actually HOLDS. The `8f` is the 16 px rest (32−24); the 11 px rest is 22−20.17≈1.8. The BACKLOG A row text ("only dt=0.0167 fails") is out of date. Rewrite candidate: yes (expected = stepTop − SimRunner.StandRest, or assert the two dt rows' restY agree). |

### MTile.Tests/Sim/CorrectorSnapshotTests.cs — class CorrectorSnapshotTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 39 | SnapshotMidVault_RestoreReplaysBitForBit | KEEP-INVARIANT | - | green | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback determinism mid-maneuver (CLAUDE.md determinism rules). The step fixture is 16 px ASCII and the header comment cites a dead `ManeuverChannelPrev` anchor, but the invariant holds whatever the geometry, and the fixture asserts it reaches Parkour. |
| 82 | CorrectorCost_VaultHeavyCourse_StaysUnderBudget | KEEP-DOCUMENTED | - | green | `Assert.True(msPerTick < 0.5, …)` | Budget from BALLISTIC_CORRECTOR_PLAN.md:348 ("well under 0.1 ms/player/tick"); 0.5 ms is a 5× ceiling. Wall-clock and Debug-sensitive. BACKLOG §5 cluster B still lists it red, but it is green in this run, so the BACKLOG row is out of date. The spawn uses the stale `2*Radius` rest, and on 11 px tiles the 1-tile bumps may no longer be "vault-heavy". |

### MTile.Tests/Sim/FoldLatticeEngineTests.cs — class FoldLatticeEngineTests — 10 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 44 | Deterministic_BitIdentical | KEEP-INVARIANT | - | green | `Assert.Equal(a.Player.Body.Position, b.Player.Body.Position)` | Determinism, and trajectory capture must not perturb the sim (LATTICE_PATH_PLANNER.md:768 "bit-determinism"). |
| 60 | HoldsHover_AndMakesProgress_OnFlatGround | KEEP-DOCUMENTED | - | green | `Assert.True(dx > 1.5f * MovementConfig.Current.MaxWalkSpeed, …)` | LATTICE_PATH_PLANNER.md:766-768 gate "hover + progress". Bounds are relational (floor top, 6R, config walk speed). |
| 82 | AtRest_StaysPut | KEEP-DOCUMENTED | - | green | `Assert.True(MathF.Abs(v.X) < 5f, …)` | LATTICE_PATH_PLANNER.md:768 ("rest") and :790 phase-3 gate "no bobbing at rest". |
| 101 | BumpyTunnel_HoldRight_TraversesAtSpeed | SUSPECT-PINNED-NUMBER | low | green | `Assert.True(avg > 55f, …)` | The rule is documented (LATTICE_PATH_PLANNER.md:768, §7 scenario 1; CORRECTOR_CONSOLIDATION_PLAN.md:196 "≥ speed threshold"), and the geometry was rebuilt for 11 px in 59ddb62. The 55 px/s floor is a literal from the original 16 px test (the doc quotes 97 px/s) and does not follow the ×0.8 slowdown. Rewrite candidate: yes (avg > k·MaxWalkSpeed). |
| 138 | OneHighStep_HoldRight_ClimbsAndContinues | KEEP-DOCUMENTED | - | green | `Assert.True(p.X > 18 * ts, …); Assert.True(p.Y < floorTop - ts, …)` | LATTICE_PATH_PLANNER.md:768 ("1-high step"), §3.3 "a climb is geometry". TS-derived. |
| 164 | TallWall_HoldRight_HonestStop | KEEP-DOCUMENTED | - | green | `Assert.True(p.X < wallX - 4f, …)` | LATTICE_PATH_PLANNER.md:469,768 ("tall-wall honest stop"). TS-derived; the 4/8 px slack is incidental. |
| 198 | HoldRight_DucksIntoLowCorridor | KEEP-DOCUMENTED | - | green | `Assert.True(x > 14 * ts, …)` | LATTICE_PATH_PLANNER.md:768 ("corridor duck-in"). The comment explains why the 3-tile gap stays above the auto-crouch threshold. |
| 223 | Engages_OnNearlyEveryFrame | KEEP-DOCUMENTED | - | green | `Assert.True(engaged >= (int)(0.9f * N), …)` | LATTICE_PATH_PLANNER.md:769 ("engagement (path on 240/240 frames)"). The comment still contrasts with the deleted "ref-rollout fallback", but the assertion reads the live planner's `LastReach`. |
| 263 | Cost_TunnelStep | SUSPECT-STALE-ENGINE | medium | green | `Assert.True(lattice < 2000.0, …)` | Renamed from `Cost_TunnelStep_LatticeVsRef` in e71afd1 after its comparison engine was deleted; the comment still says "lattice vs ref". It uses the OLD 3-tile/mod-4 tunnel, which BumpyTunnel's own comment (line 92-97) says no longer fits the 33 px body at 11 px. It probably times a body stalled at the mouth rather than the course it names. Its only content is a 2 ms ceiling. Rewrite: reuse BumpyTunnel's 11 px terrain, or drop it in favour of MTile.Bench. |
| 312 | SnapshotMidStep_RestoreReplaysBitForBit | KEEP-INVARIANT | - | green | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback round trip across the lattice solve (LATTICE_PATH_PLANNER.md §4.8, :769). |

### MTile.Tests/Sim/FoldScenarioTests.cs — class FoldScenarioTests — 5 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 43 | RestOnFlat_NoInput_Motionless | KEEP-DOCUMENTED | - | green | `Assert.True(ySpread < 0.5f, …)` | CORRECTOR_CONSOLIDATION_PLAN.md:196 ("rest is motionless"). Runs on a hand-rolled `player.Update` + `StepSwept` loop, not `Simulation`. |
| 67 | OneHighLedge_HoldRight_ClimbsAndContinues | KEEP-DOCUMENTED | - | green | `Assert.True(onTop.Count(fr => fr.Y < midY) > 10, …)` | CORRECTOR_CONSOLIDATION_PLAN.md:193 ("1-high climb succeeds"). Relational (midpoint of the floor tops). |
| 108 | TwoHighWall_HoldRight_BonksNoHeightGain | KEEP-DOCUMENTED | - | RED | `Assert.True(minY > noRiseFloor, …)` with `noRiseFloor = floorTopY - T / 2f` | CORRECTOR_CONSOLIDATION_PLAN.md:194 ("2-high bonks (no net height gain)"). BACKLOG §5 cluster B; BACKLOG D links it to the 2-high design call. **The red is a test-arithmetic bug from 59ddb62.** The old pin was `minY > 99` against a 107.6 hover, i.e. rest − 8.6. Triage replaced it with `floorTop − T/2` = 82.5, which ignores the ~20 px standing rest offset (rest ≈ 88 − 20.17 = 67.8), so even a body that never leaves the floor fails. The trx minY 66.2 is only 1.6 px above rest, so by the plan's own criterion the rule HOLDS. Fix: threshold = (floorTop − StandRest) − T/2. |
| 142 | OneHighLedgeUnderCeiling_HoldRight_HonestBonk_NoHalfScramble | SUSPECT-STALE-ENGINE | medium | RED | `Assert.True(minY > noRiseFloor, $"half-scramble: stalled body lifted to y={minY:F1}")` | BACKLOG §5 cluster B, do not delete. It has the same arithmetic bug as TwoHighWall: the trx minY 67.8 is exactly the standing rest, so there is no lift at all. It is also stale. The elective R1/R0 latch it pins (ELECTIVE_REFUSAL_NOTE.md:3-6, `AmbientElectiveLatch`) no longer exists in `Character/`. At 11 px the ceiling (row 5, from col 9, y 55–66) is lower than the standing head (≈55), so the body bonks the ceiling's face at col 9 before it reaches the step. The scenario has degenerated into a low-wall bonk. Rewrite: open the ceiling to standing height + <1 tile over the ledge only, and use a StandRest-based threshold. |
| 180 | LipStepOff_FallIsBallistic | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(dvy > 6f && dvy < 14f, …)` | Ballistic step-off is documented (CORRECTOR_CONSOLIDATION_PLAN.md:194; BACKLOG.md:195 names it as kept green via `CorrectorAirSpeed`). But the band encodes "gravity step = 10", and with `FallGravityScale` 0.7 the real step is ≈7, 1 px from the lower edge. Rewrite candidate: yes (expected dvy = g·FallGravityScale·dt ± small ε, read from config). |

### MTile.Tests/Sim/JumpUnderCeilingTests.cs — class JumpUnderCeilingTests — 4 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 48 | StandingJump_HoldingForward_UnderCeiling_RisesFullAvailableHeight | KEEP-REGRESSION | - | green 8/8 | `Assert.True(rise >= MathF.Min(28f, headroom - 2f), …)` | The header documents the fixed bug: the `LateralTieBreak` |Δperp| tie put sideways edges first and the tracker walked flat instead of jumping (commit 0d31a44, which also edits LatticePathPlanner.cs). Mostly relational to headroom; the 28 px cap is a mild literal. |
| 87 | RunningJump_UnderCeiling_RisesFullAvailableHeight | KEEP-REGRESSION | - | green 8/8 | `Assert.True(enteredRunningJump, …); Assert.True(rise >= MathF.Min(28f, headroom - 2f), …)` | Same bug, running entry. |
| 124 | TapJump_HoldingForward_UnderCeiling_StillHops | KEEP-REGRESSION | - | green 2/2 | `Assert.True(rise >= 6f, …)` | Same bug, tap case. The 6 px floor is a loose "it hopped at all" bar. |
| 146 | Planner_DiagonalJumpUnderCeiling_FirstStepRisesAlongIntent | KEEP-REGRESSION | - | green | `Assert.True(Vector2.Dot(Vector2.Normalize(step0), u) > 0.9f, …)` | Unit pin of the same tie-break fix on `LatticePathPlanner.Solve`. `u` is read from config. |

### MTile.Tests/Sim/LedgeGrabFlickerTests.cs — class LedgeGrabFlickerTests — 7 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 62 | RunRightNoUp_NoStateFlicker | KEEP-REGRESSION | - | green | `Assert.True(count <= 3, $"State flicker after settle …")` | User-reported Parkour↔Standing flicker (header; fix in ExposedLowerCornerChecker, which still exists). A no-chatter bound, not a tuning value. |
| 82 | RunRightAndHoldUp_NoStateFlicker | KEEP-REGRESSION | - | green | `count <= 3` (shared helper) | The repro gesture of the same bug. |
| 103 | StandAtShortLedge_HoldRightAndTapUp_NoStateFlicker | KEEP-REGRESSION | - | green | `count <= 3` | Same bug, settle then tap. |
| 131 | StandAtLedge_TapUp_GrabsCleanly | KEEP-DOCUMENTED | - | green | `Assert.Equal("LedgeGrabState", last.State)` | LEDGE_PULL_INPUT_MATRIX.md:41-42 (a tap shorter than `LedgeAutoPullHoldTime` grabs and just hangs). Went green with the 2026-11-24 StandRest fixture fix (BACKLOG.md:199). |
| 180 | FallPastTallPillarTopCorner_HoldUp_NoStateFlicker | KEEP-REGRESSION | - | green | `count <= 3`, or exact sequence `Falling→LedgePull→Falling→Standing` then `last.Y < pillarTop - 18f` | No-flicker regression. The exact-sequence escape branch is snapshot-flavoured but only widens acceptance. |
| 218 | FallTowardTallPillarTopCorner_RightAndUp_NoStateFlicker | KEEP-REGRESSION | - | green | `count <= 3` | No-flicker regression. BACKLOG.md:208 still lists it under the slowdown reds, but it is green now. |
| 244 | FallFastPastTallPillarTopCorner_HoldUp_NoStateFlicker | KEEP-REGRESSION | - | green | `count <= 3` | No-flicker regression (fast traversal). The comment's "~16 px per frame" is old-grid prose. |

### MTile.Tests/Sim/LedgePullExitTests.cs — class LedgePullExitTests — 14 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 104 | HoldUpFromGround_GrabsThenPullsOverWithoutRepress | KEEP-DOCUMENTED | - | green | `Assert.True(wait >= MovementConfig.Current.LedgeAutoPullHoldTime - Dt && wait < 0.4f, …)` | LEDGE_PULL_INPUT_MATRIX.md:42 (hold-to-climb); reads config. The `CornerTopY - 18f` "on top" bar is a mild literal. |
| 126 | TapUpFromGround_JustHangs | KEEP-DOCUMENTED | - | green | `Assert.Equal(-1, FirstFrame(trace, "LedgePullState"))` | LEDGE_PULL_INPUT_MATRIX.md:42 ("a tap (< 0.15 s) just hangs"). |
| 144 | RisingGrab_HoldUp_CarriesMomentumOverTheLip | KEEP-DOCUMENTED | - | green | `Assert.True(trace[pull - 1].Vy < coastVy + 15f, …)` | The rule ("the pull is a path, not a clock; a rising body keeps its momentum") is written only in code comments (LedgeStates.cs:154,257,310), so this is a weak keep. The coast is derived from gravity; the 15 px/s slack is incidental. |
| 167 | RisingGrab_TapUp_CatchesIntoTheHang | KEEP-DOCUMENTED | - | green | `Assert.True(trace.Skip(3).Min(f => f.Y) > releaseY - 1f, …)` | Weak keep: the rule is code-comment only (LedgeStates.cs:154 "a tap zeroes it"). Hang Y is derived from R. |
| 194 | UpPressedAboveTheHang_PullsDirectly | SUSPECT-PINNED-NUMBER | medium | RED 1/3 (pressFrame 2) | `Assert.True(pull >= pressFrame && pull <= pressFrame + 1, …)` | The FromAbove pull rule is code-comment only (LedgeStates.cs:304-363). Row 2 was chosen as "just above the hang line" at 1/30 s. At 1/60 s and −280 px/s the body has risen only ~9 px by frame 2, still below the hang line (start 2R below the lip, hang at R below). The press therefore correctly does not pull, and the pull starts at f10 (trx). BACKLOG.md:199 lists this row as red and not investigated; it is a frame-pinned fixture, not a broken rule. Rewrite candidate: yes (press on the first frame the body crosses CornerTopY + R, at ±k px). |
| 217 | PullFromHang_At60Hz_CompletesInsideTheTimeout | KEEP-REGRESSION | - | green | `Assert.True(pullTime < MovementConfig.Current.MaxLipManeuverTime - 0.05f, …)` | Pins the fixed "moves up, gives up, falls back" timeout bug; reads config. The comment "every other test here runs at 1/30" is out of date. |
| 250 | ReleaseUpMidPull_RegrabsAndSettlesAtHang | KEEP-DOCUMENTED | - | green | `Assert.Equal("LedgeGrabState", trace[pullEnd + 1].State)` | LEDGE_PULL_INPUT_MATRIX.md:59 row D (release Up → re-grab, no free jump). |
| 277 | PullTimeout_RegrabsInsteadOfFallingOut | KEEP-DOCUMENTED | - | green | `Assert.Equal("LedgeGrabState", trace[pullEnd + 1].State)` | Matrix:71 row N. Matrix:63 and BACKLOG.md:199 both say it is red under the G2 crawl-over rule, but it is green now (the fixture was rebuilt in 0d31a44), so both docs are out of date. |
| 312 | ReleaseUpHoldingDown_DropsFromHangWithoutJumpVelocity | KEEP-DOCUMENTED | - | green | `Assert.True(trace[exit].Vy > -60f, …)` | Matrix:62 row G (release + Down → clean drop at ~0 velocity). |
| 340 | ReleaseUpHoldingAway_GraceDampsBeforeExit | KEEP-DOCUMENTED | - | green | `Assert.True(trace[falling].Vy > -60f, …)` | Matrix:61 row F (re-grab grace absorbs vy before the away-drop). |
| 362 | JumpMidPull_LaunchesOffTheCornerImmediately | KEEP-DOCUMENTED | - | green | `Assert.True(fastest >= MovementConfig.Current.LedgeJumpTargetVy - 25f, …)` | Matrix:65 row I (superseded 2026-10-16: LedgeJump fires at once from any point of the pull); reads config. |
| 405 | JumpFromHang_PowersOffTheCorner | KEEP-DOCUMENTED | - | RED 1/2 (inward: True) | `Assert.True(landed > 0 && trace[landed].X > WallLeft && trace[landed].Y < CornerTopY, "inward jump from the hang did not land on top")` | Matrix:45-46 (Space at the hang → LedgeJump; Space + inward → "LedgeJump up onto the ledge"). Listed red in BACKLOG.md:199 (still red, not investigated). The outward/neutral row passes, so the corner launch works. The inward row fails the "lands on top" assertion, which is the documented outcome, so this looks like a broken rule rather than a stale pin. Route to the bug sweep. The 40 px apex in the neutral row is a mild literal. |
| 451 | JumpPlusInwardMidPull_QueuesAndLandsOnTop | KEEP-DOCUMENTED | - | green | `Assert.DoesNotContain(trace, f => f.State == "WallJumpingState")`, landed on top | Matrix:68 row K (Space + inward mid-pull → LedgeJump onto the ledge, no wall jump). |
| 496 | JumpPlusAwayMidPull_BailsAsWallJump | KEEP-DOCUMENTED | - | RED | `Assert.True(wallJump > pullStart && wallJump <= pullStart + 4, …)` | Matrix:66 row J ("deliberate bail-out … decision: keep"), and the code says the same (LedgeStates.cs:381). BACKLOG lists it twice: in the 2026-10-19 slowdown reds (:209) and as still red on 2026-11-24 (:199). The trx shows the wall jump at −1, i.e. it NEVER fires. That breaks a documented decision outright (a slower or later fire would point to a stale pin instead). Route to the bug sweep: wall detection mid-pull may be lost (BACKLOG 5.19 standoff/half-width), or LedgeJump may take the press. |

### MTile.Tests/Sim/LedgeRegrabDriftTests.cs — class LedgeRegrabDriftTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 46 | ReleaseMidPull_AcrossPullDurations_SettlesAtHang_NoDrift | KEEP-REGRESSION | - | RED 3/6 (pullFrames 8, 10, 12) | `Assert.True(tailMaxAbsVx < 2f, …)`; else-branch `Assert.True(last.X > HangX + 2f, "…completed pull ended at X=…, not onto the lip…")` | The drift regression (2D hang anchor) is sound, and the `tailMaxAbsVx` drift assertion PASSES on every row. The red rows fail the outcome branch: they end Standing at X≈89–90 on the FLOOR. That is exactly matrix:63 row G2 (2026-11-24): a no-direction release near the crest now falls back past the lip, and the matrix itself names these rows as red for that reason, with the no-direction drop "undecided". So this is a rule change, not drift. Rewrite once G2 is decided: allow "dropped to the floor, settled" as a third outcome. |
| 97 | FreshGrab_RestsAtWall | KEEP-REGRESSION | - | green | `Assert.True(MathF.Abs(last.X - HangX) < 6f, …)` | The same fix must not shove a fresh grab off the wall. HangX is the standoff noted in BACKLOG 5.19. |

### MTile.Tests/Sim/SolverRestEquilibriumTests.cs — class SolverRestEquilibriumTests — 1 method

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 14 | RestOnFloor_SoftHoverRows_LegServoResponse | SUSPECT-VACUOUS | high | green | (none — `output.WriteLine` only) | No assertion; the header says "Diagnostic". CORRECTOR_CONSOLIDATION_PLAN.md:136 lists "Diagnostic tests (… rest equilibrium)" as "convert to asserting scenario tests (Phase 5) or delete". Unchanged since 6946098 (2026-07-27). Not Skip, not in BACKLOG §5, not Zzz. |

### MTile.Tests/Sim/SproutLiftJumpTests.cs — class SproutLiftJumpTests — 8 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 85 | SproutLift_CarriesStandingPlayer_SmoothlyOneTile | KEEP-DOCUMENTED | - | green | `Assert.True(MathF.Abs((before - after) - Ts) < 2f, …)`; `hop < hopCap` | BACKLOG.md:161 (5.8 surface-relative standing). Bounds are derived from TS, SproutLifetime and gravity. BACKLOG §5 cluster C still lists it red, but it is green now, so that row is out of date. |
| 140 | SproutChain_CarriesPlayerContinuously_NoPerBlockBounce | KEEP-DOCUMENTED | - | green | `Assert.True(maxDdy < 1.1f, …)`; `meanVy < -0.6f * SproutRiseSpeed` | BACKLOG.md:161 names this test and its 1.5 vs 0.82 px lurch measurement. Its "pure vertical lift stays Standing's" rule is also in 5.8. |
| 230 | DiagonalGrowth_CarriesPlayerUpAndRight | KEEP-DOCUMENTED | - | RED | `Assert.True(sawCarried, "the diagonal push never entered TerrainCarriedState")` | BACKLOG.md:161 (multi-directional carry → TerrainCarriedState). Red and NOT in BACKLOG §5, so it is new. It fails at classification: TerrainCarried never enters. The entry gate (TerrainCarriedState.cs:276-281) is a wave-tagged mass probe OR horizontal contact push > 3 px/s; manual `TryRequestTile` is untagged, so the horizontal push is apparently not being seen. Likely a real regression (TerrainCarriedState.cs touched in 0d31a44/4c9e9d7, 2026-12-16). Route to the bug sweep. |
| 297 | DiagonalSprout_MovesAsOneDiagonalSquare | KEEP-DOCUMENTED | - | green | `Assert.Equal(new Vector2(speed, -speed), n.VolumeVelocity(face))` | BACKLOG.md:161 ("multi-face sprouts emit ONE combined volume … opposed faces fall back to per-face"). Pure-function contract. |
| 326 | AggregateCarry_FullVelocity_OncePerMover | KEEP-INVARIANT | - | green | `Assert.Equal(diag, TerrainCarriedState.AggregateCarry(body))` | API contract of a pure function (full surface velocity, deduped per mover; also BACKLOG 5.8). |
| 356 | SingleDiagonalBlock_CarriesSmoothly | KEEP-DOCUMENTED | - | RED | `Assert.True(dx > 4f && dy > -1f, "expected an up-right displacement, got dx 1.4, dy 10.9")` | BACKLOG §5 cluster C (anchor-servo carry, "retune with the feature"); the 2.5 px jerk bar is in 5.8. The jerk bound passes. The red is the displacement: dx 1.4 means it lifted but was barely carried right. Same symptom as DiagonalGrowth: the horizontal half of the diagonal carry is missing. |
| 411 | DiagonalEruptionStream_CarriesPlayerTwentyTilesUpAndRight | KEEP-DOCUMENTED | - | RED | `Assert.True(dx >= 17f * Ts, "player should be carried ~22 tiles right, got 0.0")` | BACKLOG.md:161 describes this exact macro ride (~22 tiles, `carried runs: 1`). BACKLOG §5 cluster C. The trx shows dx 0.0: no horizontal carry at all, which fits DiagonalGrowth and SingleDiagonal. The thresholds are hand-tuned (17/15/±6 tiles, ≥20 frames) but are documented as the feature's measured ride. |
| 513 | JumpOffRisingSprout_InheritsFloorVelocity | KEEP-DOCUMENTED | - | green | `Assert.True(liftVy < flatVy - SproutRiseSpeed * 0.6f, …)` | BACKLOG.md:161 ("jumps launched source-relative") and §5 C note (went green 2026-09-04). Relational to the derived sprout speed. |

### MTile.Tests/GroundFrictionTests.cs — class GroundFrictionTests — 8 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 38 | BodyOnTileFloor_NoForce_HorizontalVelocityBrakesToZero | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(MathF.Abs(body.Velocity.X) < 5f, ...)` (after 1 frame from 50 px/s) | One-frame kill is derived from a stale `GroundFriction` of 3000; the default is now 2250 (37.5 px/s per frame < 50), yet it still passes (see Batch notes, bug 2). The floor geometry comment ("y = 16") is 16 px-grid. Rewrite candidate: yes (frames = ceil(v / (GroundFriction·dt)), read from config). |
| 66 | BodyOnTileFloor_NoForce_VelocityDecaysMonotonically | KEEP-INVARIANT | | green | `Assert.True(MathF.Abs(body.Velocity.X) <= MathF.Abs(prevVx) + 0.1f, ...)` | Monotonic friction decay to rest holds for any positive friction. |
| 93 | BodyOnTileFloor_WalkingForceApplied_FrictionDoesNotFight | KEEP-DOCUMENTED | | green | `Assert.True(body.Velocity.X > 200f, ...)` | CODEBASE_OVERVIEW.md:153: friction is "gated off when the state pushed along the same tangent". |
| 119 | BodyOnTileFloor_AfterSettle_ContactHasFriction | KEEP-DOCUMENTED | | green | `Assert.True(sc.Friction > 0f, ...)` / `Assert.True(foundFloor, ...)` | Labelled "Diagnostic" but asserts. Floor contacts carry friction: OVERVIEW:153, `PhysicsWorld.ComputeFrictionForNormal` (:886-887). |
| 152 | MovementConfig_LoadFromStaleJson_KeepsGroundFrictionDefault | KEEP-DOCUMENTED | | green | `Assert.True(MovementConfig.Current.GroundFriction > 0f, ...)` | Character/MAP.md:85: absent keys revert to defaults and unknown keys are ignored. **It leaks**: `Load` swaps `Current` for an instance with `WalkAccel` 3000 and never restores it (Batch notes, bug 1). |
| 169 | Player_OnFlatGround_NoInput_DecelaratesToStop | KEEP-DOCUMENTED | | green | `Assert.True(MathF.Abs(settled.Vx) < 10f, ...)` | Zero-input braking: Corrector/MAP.md "Where to change X" (`LatticePolicy.AddRows` zero-input braking rows). Loose bounds. |
| 201 | Player_JumpsThenLands_FrictionBrakesPostLanding | KEEP-REGRESSION | | green | `Assert.True(MathF.Abs(f.Vx) < 10f, ...)` | Comment quotes the user report "velocity doesn't decay after landing from a jump". |
| 256 | Player_WalksThenReleases_DecelaratesAfterRelease | KEEP-DOCUMENTED | | green | `Assert.True(MathF.Abs(afterRelease.Vx) < 10f, ...)` | Zero-input braking as above. The pre-release `Vx > 50f` is a literal that sits close to `MaxWalkSpeed` 60. It would be sturdier as `0.8 * MaxWalkSpeed`. |

### MTile.Tests/MovingPlatformTests.cs — class MovingPlatformTests — 7 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 39 | BodyFallingOntoRisingPlatform_RidesItWithMatchingVelocity | KEEP-DOCUMENTED | | green | `Assert.True(MathF.Abs(body.Velocity.Y - platformVelY) < velTol, ...)` | OVERVIEW:153: impulses zero the relative normal velocity `vnRel = (body.V - shape.V)·n`. |
| 65 | BodyOnStationaryPlatform_RestsLikeOnStaticTile | KEEP-INVARIANT | | green | `Assert.True(MathF.Abs(body.Position.Y - expectedY) < 2f, ...)` | A stationary provider behaves like a tile. |
| 87 | BodyOnDescendingPlatform_TracksDownwardMotion | KEEP-DOCUMENTED | | green | `Assert.True(MathF.Abs(body.Velocity.Y - platformVelY) < 5f, ...)` | Same relative-vn rule as line 39. |
| 110 | BodyOnHorizontallyMovingPlatform_InheritsHorizontalMotion | KEEP-DOCUMENTED | | green | `Assert.True(MathF.Abs(body.Velocity.X - platformVelX) < 5f, ...)` | Friction pulls toward `SurfaceVelocity` (OVERVIEW:153; PhysicsWorld.cs:889-895). The class header still says tangential carry "is expected to FAIL", which is stale. |
| 136 | BodyOnReversingPlatform_StaysInContactThroughPeak | KEEP-REGRESSION | | green | `Assert.True(maxGapAfterSettle < 5f, ...)` | The fix is described at PhysicsWorld.cs:892-895: without refreshing `SurfaceVelocity`, a sinusoidal platform sent the body ballistic. |
| 169 | BodyJumpingOffRisingPlatform_RetainsJumpVelocity | KEEP-INVARIANT | | green | `Assert.True(MathF.Abs(body.Velocity.Y - expectedVy) < 5f, ...)` | A separating contact must not clamp velocity. |
| 204 | BodyOnPlatformDescendingFasterThanGravity_DoesNotEmbed | KEEP-INVARIANT | | green | `Assert.True(bodyBottom <= platform.Bottom + 1f, ...)` | No burial. The bound is weak, since it allows up to a full platform thickness of overlap. |

### MTile.Tests/Sim/ArcJumpStateTests.cs — class ArcJumpStateTests — 3 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 59 | AgainstTwoBlockStep_HoldToward_ArcJumpsOntoTop | KEEP-DOCUMENTED | | green | `Assert.True(frames.Any(f => f.State.Contains("ArcJump")), ...)` + `f.Y < 2f && f.X > LipX` | ArcJump owns the 2-block rise: BACKLOG 1.12 / 1.22 and Plans/Archive/CORRIDOR_MANEUVER_PLAN.md:87. It was in BACKLOG §5 cluster D and went green 2026-09-05. `RestOffset` is the hex-era R(1+sin60) = 22.4 (actual rest is 20.17). |
| 71 | LowLipOverApproach_ArcRefuses_NoCornerJam | KEEP-DOCUMENTED | | green | `Assert.DoesNotContain(frames, f => f.State.Contains("ArcJump"))` | Weak keep: the refuse rule appears only in the header contract 2 and the archived plan. `GroundLevelSlack = 7.6f` is a literal carried over from the 16 px test. |
| 101 | AgainstThreeBlockWall_NoArc_StaysPut | KEEP-DOCUMENTED | | green | `Assert.True(frames.All(f => f.X < LipX), ...)` | The wall is beyond `CorridorMaxRise` (42, MovementConfig.cs:184). The 4-tile height is literal but reasoned from the config band. |

### MTile.Tests/Sim/ClearanceConstraintTests.cs — class ClearanceConstraintTests — 7 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 33 | FloorGraze_SingleTile_TopRowWithSupportDepth | KEEP-INVARIANT | | green | `Assert.True(MathF.Abs(rows[0].Depth - 1.5f) < Tol, ...)` | Pure-function contract of the live `ClearanceConstraintBuilder.Build` (LatticeTracker wall rows). Depth is hand-computed from geometry. |
| 53 | ContiguousViolation_OneRow_AnchoredAtWorstTick | KEEP-INVARIANT | | green | `Assert.Equal(1, rows[0].Tick);` | Same pure-function contract. |
| 76 | DeepViolation_TruncatesScan_RowStillEmitted | KEEP-INVARIANT | | green | `Assert.Equal(0, trunc);` | Contract against the `DefaultDeepViolation` const. |
| 97 | Tunnel_CeilingGraze_EmitsDownwardRow | SUSPECT-STALE-ENGINE | medium | RED | `Assert.Equal(0, Build(terrain, clear, margin: 2f, rows, out _));` | Listed in BACKLOG §5 cluster B (ClearanceConstraintTests:97). It is a stale fixture, not a broken rule: the 2-row tunnel is 22 px, smaller than the 24 px hex, so the mid-tunnel "clear" sample violates both planes (exactly the Pinch case at line 125) and fails the first assert. The arithmetic makes this certain. Rewrite candidate: yes (widen to 4 rows, as Overcrop did in 59ddb62). Rewrite, do not delete. |
| 125 | Pinch_FloorAndCeiling_TwoRowsSameTick | KEEP-INVARIANT | | green | `Assert.Equal(2, n);` + depth `margin + (2·HexY − gap)/2` | Depth is derived from geometry. |
| 153 | Staircase_SideOfStep_EmitsSideRow_NotInteriorFaces | SUSPECT-STALE-ENGINE | medium | RED | `Assert.Equal(1, n);` | Listed in BACKLOG §5 cluster B (:153). Stale offset: the sample sits at `stepTopY − 2`, so the hex bottom plus margin (+14) crosses the floor row's top by 1 px at TileSize 11. That yields a second (0,-1) row, so n = 2. The builder is behaving correctly. Rewrite candidate: yes (raise the sample 2 px or derive the offset from TileSize). |
| 180 | Overcrop_LipAhead_RowsOnlyWhereTheCoastGoes | KEEP-INVARIANT | | green | `Assert.Equal(new Vector2(0f, 1f), rows[0].Normal);` | Pure-function contract. Already widened for the 11 px grid. |

### MTile.Tests/Sim/CorrectorCrispnessTests.cs — class CorrectorCrispnessTests — 13 methods

The whole file arrived in the bulk "Checkpoint" commit 0d31a44 (2026-12-16, "carries all other uncommitted work"). It has no review trail, and its sub-pixel and millisecond bounds come from one tuning session.

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 37 | RestSettle_FromSpawn_ReachesExactHoverWithoutBounce | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(settleFrame >= 0 && settleFrame <= 30, ...)`; `endErr < 0.1f` | The hover target is derived from config (`FoldHoverOffset`), but the 30-frame settle and 0.1 px bound are tuning. Rewrite candidate: yes (keep "ends at the derived hover, no sign flip", drop the frame budget). |
| 66 | StopFromWalk_BrakesAtFullDriveAuthority_AcrossStepRates [Theory ×2] | SUSPECT-PINNED-NUMBER | medium | green 2/2 | `Assert.True(stopMs <= 35f, ...)`; `stopDx <= 0.25f` | dt-invariance is a legitimate relation, but each row pins absolute ms and px. Rewrite candidate: yes (assert the 60 Hz and 30 Hz stop distances agree, and that the stop takes at most ceil(MaxWalkSpeed / (drive cap·dt)) frames). |
| 102 | LandingWhileWalking_SettlesSmoothlyWithoutDeadBandPingPong | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(tailYRange < 0.15f, ...)`; `Assert.Equal(0, signFlips);` | `signFlips == 0` (no ping-pong) is invariant-shaped. The 35-frame settle, 0.15 px range and `MaxWalkSpeed − 2` speed bleed are tuning. Rewrite candidate: yes (keep the sign-flip and ends-at-hover asserts). |
| 155 | NeutralAndRunningJump_CrispHoldProgression_AndMinimalLaunchDip | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(rises[i] > rises[i - 1] + 2f, ...)`; `minVx8 >= takeVx - 4f` | Longer hold giving a higher jump is a real monotonic rule (MovementConfig.cs:59-70, `MaxJumpHoldTime` 0.12 s, about 7 frames). The +2 px margin and the 4 px/s launch-bleed cap are not documented. Rewrite candidate: yes (keep the monotone relation for holds ≤ MaxJumpHoldTime; drop or derive the bleed cap). |
| 190 | GroundedLowGravityAction_HoldsExactHoverWithoutUpwardSpasm | SUSPECT-PINNED-NUMBER | medium | green | `Assert.Equal(0, nonStandingDuringPulse);` / `maxDrift < 0.15f` | No doc says hover is independent of `GravityScale`. It also depends on the Pulse circle gesture (combat input). Rewrite candidate: yes (compare drift against a no-pulse control run rather than 0.15 px). |
| 241 | AirborneDescent_FreeRolloutMatchesPhysicsStep_WithFallGravityAndFallDrag | KEEP-INVARIANT | | green | `Assert.True(maxPlainErr < 0.02f, ...)`; `maxChargeErr < 0.02f` | Prediction consistency: the tracker's nominal tick 0 equals the physics step. It contradicts Corrector/MAP.md's trap "the solve never sees those" (Batch notes, bug 3). |
| 288 | DashOutOfOrdinaryHitstun_RunsFullDuration_UnlessFreshHitInterrupts | KEEP-DOCUMENTED | | green | `Assert.True(dashFrames >= 8, ...)`; `dashFramesInterrupted <= 4` | Weak keep: the code comments at DashState.cs:64 and :74-78 are the main source. Character/MAP.md:80 says hitstun does not block Dash entry. The 8 and 4 frame bounds sit loosely against `Duration` 0.26 s (≈16 frames). This is a combat rule living in a corrector file. |
| 334 | ExactSweeps_CoupledRiseCap_PreventsChannelSumOvershoot | KEEP-DOCUMENTED | | green | `Assert.True(totalRiseDv0 <= riseCap + 0.5f, ...)` | Corrector/MAP.md "Invariants and traps": "Rise ceilings must also be in ExactSweeps' box". Pure solver unit test. |
| 373 | AirJumpStates_DoNotClaimLegsResource | SUSPECT-ASSUMED-DESIGN | medium | green | `Assert.False(new DoubleJumpingState().Uses.Has(MovementResource.Legs));` | Contradicts Plans/MOVEMENT_RESOURCE_MODEL.md:798, whose table gives DoubleJump and WallJump `Uses` = Legs, Hands. The code (JumpStates.cs:159, WallStates.cs:158) says Air\|Hands. Either the doc is stale or this pins an undocumented change (Batch notes, bug 4). |
| 381 | ShelfDrop_FlushEdge_DoesNotLevitateInStandingState | KEEP-INVARIANT | | green | `Assert.Equal(0, standingNearShelf);` | Nothing to stand on means no Standing (no levitation). Geometry is derived from body constants, and the px slacks are loose. |
| 416 | JumpNearFloatingShelf_DoesNotKillRiseOrFloatMidAir | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(maxMidAirRedirect < 1f, ...)`; `minY < 60f` | The Redirect gate uses the `CornerPlantReach` const, but `minY < 60f` is a literal tied to this terrain and jump height. Rewrite candidate: yes (express it as "rise ≥ k × the open-field jump rise from a control run"). |
| 455 | FastArcOverLedgeLip_StaysAirborneUntilStandingEnvelope | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(vxAtY41 >= 100f, ...)`; `firstStandY >= ledgeHoverY - 4.5f` | It starts at vx 110, above `MaxWalkSpeed` 60 and `MaxAirSpeed` 54, then asserts at least 100 px/s survives. The 4.5 px envelope is a literal. Rewrite candidate: yes (vx ≥ entry vx − ε, and the envelope from `StandingProbeSlack`). |
| 491 | HandProbes_RespectFacingDirection_AndTightReach | SUSPECT-PINNED-NUMBER | medium | green | `Assert.False(pushLBack, "Wall 9 px behind ...")` | The literal 9, 6 and 10 px probe distances sit against `CornerPlantReach` 15 and the push reach. The facing rule itself is written only in this test. Rewrite candidate: yes (derive the distances from the reach consts). |

### MTile.Tests/Sim/CorrectorOperationsTests.cs — class CorrectorOperationsTests — 6 methods

The file was untouched by the 11 px triage (`git show 59ddb62` has no diff for it). Every coordinate is 16 px-grid: comments say "top 96" and "x 128..192", and the asserts use x > 330 on maps that are 24 to 26 columns, i.e. 264 to 286 px wide at TileSize 11.

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 54 | VaultChain_TwoSteps_BothTakenInStride | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(frames[^1].X > 330f, ...)` | Listed in BACKLOG §5 cluster B (:54). It is a stale pin: the map is 264 px wide, the delivery windows (x 150..200, y < 60) are 16 px geometry, and it requires Parkour, which ships disabled (`ParkourEnabled` false in configs/movement_config.json:56). Held for the owner's manual pass, not for deletion. |
| 72 | Staircase_ThreeRises_ClimbedWithoutStall | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(frames[^1].X > 300f, ...)` | Listed in §5 B (:72). The map is 22 cols = 242 px, yet the run must end past x = 300. Stale pin. Held. |
| 92 | DuckUnderProtrusion_AtSpeed_PassesThrough | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(f.Y > 42f, ...)` | Listed in §5 B (:92). The "gap 32px" protrusion is now a 22 px gap, smaller than the crouched body, and the x and y windows are 16 px literals. Stale pin. Held. |
| 113 | TunnelRun_TwoHigh_EnterTraverseExit | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(f.Y > 74f, ...)` | Listed in §5 B (:113). The "gap 32" tunnel is 22 px now, and x > 300 / 330 are past the 264 px map. Stale pin. Held. |
| 135 | DropIntoTunnelMouth_LandsAndTraverses | SUSPECT-STALE-ENGINE | high | RED | `Assert.True(frames[^1].X > 350f, ...)` | Listed in §5 B (:135). The comment admits the recess is "calibrated to today's machinery"; the map is 286 px wide and the assert is x > 350. Held. |
| 167 | DropIntoTunnelMouth_TightMouth_RequiresAnticipatoryTuck | SUSPECT-STALE-ENGINE | high | skip | `Assert.True(frames[^1].X > 330f, ...)` | The Skip reason names the "StandServo root" and "redirect-only ambient", machinery from the pre-lattice consolidation plan. It is in BACKLOG's skipped table (BACKLOG.md:180, which cites line 187; the method is now at 167). It uses the same 16 px geometry. Skipped, so out of deletion scope. |

### MTile.Tests/Sim/DeliberateClimbTests.cs — class DeliberateClimbTests — 5 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 78 | RunningIn_WithUpHeld_ArcJumpsTheStep | KEEP-DOCUMENTED | | RED | `Assert.Contains(frames, f => f.State.Contains("ArcJump"));` + `OnTop(f, ArcRise)` | Rule: BACKLOG 1.22; MOVEMENT_NIGHT_PLAN.md:187-195. **Not in §5 under this name.** Cluster C lists `RunningIn_WithoutUp` at :87, which is now green, so the table has drifted. Probable cause is a stale helper: `OnTop` requires `y ≤ stepTop − 2R + 2` (−22 px), while the real stand rest is 20.17 (`SimRunner.StandRest`). A body resting on top misses by ≈1.8 px and only counts if the arc passes above that line. The cluster-C design pinch (2 px of arc band at TileSize 11) is the other candidate. |
| 87 | RunningIn_WithoutUp_TheArcStaysHome | KEEP-DOCUMENTED | | green | `Assert.DoesNotContain(frames, f => f.State.Contains("ArcJump"));` | BACKLOG 1.22. BACKLOG §5 C still lists it as red, but it is green. Its `DoesNotContain OnTop` half is weakened by the same stale `OnTop` helper and is near-vacuous. |
| 104 | StandingFlushAtAnUnhangableStep_UpHeld_ArcsOverIt | KEEP-DOCUMENTED | | RED | `Assert.Contains(frames, f => OnTop(f, ArcRise));` | Commit d959c2b; BACKLOG §5 cluster C (:104, "design pinch"). Compare `ArcJumpStateTests.AgainstTwoBlockStep`, which is the same 2-tile rise with Right+Up and is **green** because its on-top cut is `y < 2`. That points at the `OnTop` rest offset (2R vs 20.17), i.e. a stale pin rather than a broken rule. |
| 119 | StandingAtAHangableLedge_UpHeld_GrabsInsteadOfArcing | KEEP-DOCUMENTED | | green | `Assert.Contains(frames, f => f.State.Contains("LedgeGrab"));` | BACKLOG 1.22: "when the player is still … holding up arrow should trigger ledge grab". Rise is derived from `StandingHeight`. |
| 132 | JumpPressFromTheHang_LaunchesOffTheCorner | KEEP-DOCUMENTED | | green | `Assert.True(jumpAt > 0, ...)`; `maxRise > 90f` | Plans/LEDGE_PULL_INPUT_MATRIX.md:45-46: Space at the hang becomes LedgeJump, not WallJump. `maxRise > 90` px/s is a loose literal. |

### MTile.Tests/Sim/DropdownPathTests.cs — class DropdownPathTests — 1 method

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 37 | HoldDown_At60Hz_SlipsOffAndLandsBelow [Theory ×8] | KEEP-DOCUMENTED | | green 8/8 | `Assert.True(slide < MovementConfig.Current.MaxDropdownTime, ...)`; `Assert.Equal("FallingState", trace[last + 1].State);` | PATH_TRACKER_UNIFICATION_PLAN phase 2, with the timeout read from config. Secondary literals (`exitVy < 210`, `X < Edge + 50`) come from the test comment only ("no faster than the old clock-servo"). |

### MTile.Tests/Sim/MantleStateTests.cs — class MantleStateTests — 4 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 52 | FlushAgainstStep_HoldToward_MantlesOntoTop | SUSPECT-STALE-ENGINE | medium | RED | `Assert.True(frames.Any(f => f.State.Contains("Mantle")), ...)` | **Not in BACKLOG §5.** The 3-frame Left-tap choreography is reasoned from `WalkAccel` 3000, `MaxWalkSpeed` 100 and `MantleMaxEntrySpeed` 60; today they are 450, 60 and 36. The sibling test (line 101 comment) also says a 1-tile (11 px) step sits under the 14.4 px standing clearance, so the fold walks up with no maneuver at all. Probably a stale fixture rather than a broken rule, though a 1-tile mantle that can never fire is itself a design question. Rewrite candidate: yes (re-derive the entry from config, or move it to the 2-tile band). |
| 84 | RunningApproach_StillVaultsViaParkour_NeverMantles | KEEP-DOCUMENTED | | green | `Assert.True(frames.Any(f => f.State.Contains("Parkour")), ...)` | Plans/Archive/CORRIDOR_MANEUVER_PLAN.md:82 and the Mantle speed gate. Parkour ships disabled (`ParkourEnabled` false in configs/movement_config.json:56); tests run on the C# default of true. |
| 109 | WalkIntoStep_At60fps_DeliversOnTop | SUSPECT-PINNED-NUMBER | medium | green | `Assert.True(frames.Any(f => f.Y < 14f && f.X > 128f), ...)` | The outcome contract is legitimate (comment at :104-107), but 27 / 14 / 128 are 16 px-grid literals: 128 is the old lip, 8·16, while the lip is now 88. Rewrite candidate: yes (`lipX` and `stepTopY` from TileSize, as the siblings do). |
| 118 | FlushAgainstThreeBlockWall_NoMantle_StaysPut | KEEP-DOCUMENTED | | green | `Assert.DoesNotContain(frames, f => f.State.Contains("Mantle"));` | An honest bonk past `MantleMaxRise` (20 px, MovementConfig.cs:191) against a 33 px wall. |

### MTile.Tests/Sim/MantleVaultArcSweepTests.cs — class MantleVaultArcSweepTests — 1 method

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 21 | EveryClimbThatFires_DeliversOnTopStraightIntoStanding [Theory ×2] | KEEP-DOCUMENTED | | RED 2/2 | `Assert.True(failures.Count == 0, string.Join("\n", failures));` | PATH_TRACKER_UNIFICATION_PLAN.md:299-304: deliver everywhere and never time out at `MaxLipManeuverTime`, which is read from config; BACKLOG 5.20 lists it as a deliberate two-rate test. **Not in BACKLOG §5's red tables.** Its on-top cut (`stepTop − 15`) is generous, so a red most likely means a real rule break: some fired climb times out, hands to Falling, or ends off the step. Route to the bug sweep; the failure text names the cells. |

### MTile.Tests/Sim/StandingJitterTests.cs — class StandingJitterTests — 4 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 104 | StandingPlayer_NoSprouts_BodyYIsFlat | KEEP-INVARIANT | | RED | `Assert.True(maxDy < 0.05f, ...)` | Settled standing is flat. **Not in BACKLOG §5's tables.** It spawns at the hex-era `R(1+sin60)` (22.39) against a real rest of about 20.2, so the body is still sinking after frame 10. BACKLOG's 2026-11-24 note measured stand settle at ≈3.5 px/s (≈0.058 px per frame, above the 0.05 bound) and calls whether that is wanted "open". CorrectorCrispness.RestSettle settles within 30 frames under `Simulation`, so this hand-rolled loop (`PhysicsWorld.StepSwept`, no `LaunchSystem` or `FluidForces`) may diverge from the real step. Route. |
| 131 | SproutGrowsUpUnderStandingPlayer_LogsBodyYTrace | SUSPECT-STALE-ENGINE | medium | green | `Assert.True(MathF.Abs(dy) < 12f, ...)` | The 12 px "snap" threshold dates from 16 px tiles. A full one-tile snap is 11 px now, so the test cannot catch the bug it is named for, and `NoDropAtFinalizeFrame` covers the same case. Rewrite candidate: yes (threshold below TileSize/2). |
| 194 | StackedSproutChain_GrowsUpUnderStandingPlayer_NoYJitter | KEEP-REGRESSION | | RED | `Assert.True(worstDvy < 50f, ...)`; `Assert.InRange(settledAfter, expected - 3f, expected + 4f);` | Its comment describes fixes #1/#3; BACKLOG 1.10 says "pins it". **Not in BACKLOG §5**; Plans/MOVEMENT_RESOURCE_MODEL.md:1037 lists it red, "not investigated". `expected` uses the stale 22.4 rest, but about 2.2 px still fits the +4 band, so the Δvy slam assert is the likelier failure. That would make it a possible real regression of the sprout-handoff fix. Route. |
| 314 | SproutGrowsUpUnderStandingPlayer_NoDropAtFinalizeFrame | KEEP-REGRESSION | | green | `Assert.True(yAt - yBefore < 4f, ...)` | BACKLOG 1.10 (standing jitter when sprouts finalize). The 4 px bound still catches an 11 px snap. |

### MTile.Tests/Sim/TerrainFluidTests.cs — class TerrainFluidTests — 20 methods

The fluid rules are cited to Plans/TODO_GROUP_D_PLAN.md:17 ("Minecraft-style water", `World/Fluids.cs`) and to the swimming spec in §3 / D7 (:38, :363-415).

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 33 | Source_OnAFloor_SpreadsSevenCellsEachWay_AndSettles | KEEP-DOCUMENTED | | green | `Assert.Equal(Fluid.MaxStrength - d, Fluid.Strength(c.GetCellFluid(20 + d, 9)));` | TODO_GROUP_D_PLAN.md:17. Spread is read from the `Fluid.MaxStrength` const. |
| 50 | RemovingTheSource_DriesTheFlow | KEEP-DOCUMENTED | | green | `Assert.Equal(Fluid.None, c.GetCellFluid(x, 9));` | Same Minecraft-style rule set. |
| 62 | Source_InMidAir_FallsOneWide_ThenSpreadsFromTheLanding | KEEP-DOCUMENTED | | green | `Assert.Equal(Fluid.None, c.GetCellFluid(21, 3));` | Same. Strengths 7 and 1 are literals equal to MaxStrength − 1 and 1. |
| 82 | Source_NearADropOff_FlowsOnlyTowardTheCloserDrop | KEEP-DOCUMENTED | | green | `Assert.Equal(Fluid.None, c.GetCellFluid(19, 9));` | Same (slope search). |
| 101 | BreakingFloor_WithinSlopeRange_RedirectsExistingFlow | KEEP-DOCUMENTED | | green | `Assert.Equal(Fluid.None, c.GetCellFluid(19, 9));` | Same. |
| 119 | LakeRimBreach_SpillsOutOfSourcePool | KEEP-DOCUMENTED | | green | `Assert.Equal(7, Fluid.Strength(c.GetCellFluid(15, 8)));` | Same. |
| 139 | DrainingFlow_DecaysMonotonicallyWithoutOscillation | KEEP-INVARIANT | | green | `Assert.True(cur <= prev[x], ...)` | Monotonic decay with no oscillation. |
| 167 | FlowVector_PointsDownstream_AndDownWaterfalls_AndZeroInCalmLake | KEEP-DOCUMENTED | | green | `Assert.Equal(Vector2.Zero, Fluid.GetFlow(c, 6, 9));` | TODO_GROUP_D_PLAN.md:393 (currents push downstream and down waterfalls). |
| 187 | StageSaver_RoundTripsWaterSources_AndDropsFlowingCells | KEEP-INVARIANT | | green | `Assert.True(Fluid.IsSource(reloaded.Chunks.GetCellFluid(5, 5)));` | Save/load round trip. |
| 241 | IdlePlayerInLake_HoversWithNeutralBuoyancy | KEEP-DOCUMENTED | | green | `Assert.True(MathF.Abs(frames[^1].Y - startY) < 1f, ...)` | TODO_GROUP_D_PLAN.md:369 / §3.2: neutral-buoyancy hover. |
| 261 | HoldingUpInLake_SwimsUpward_AndTreadsAtSurface | KEEP-DOCUMENTED | | green | `Assert.True(yMax - yMin < 1f, ...)` | D7 (Up = swim up) and §3.2 surface equilibrium. |
| 289 | HeldBankHop_FromAnIdleSurfaceFloat_LandsOnTheBank | KEEP-DOCUMENTED | | green | `Assert.Equal(nameof(WaterJumpState), frames[450].State);` | TODO_GROUP_D_PLAN.md:372, :413-415 (shoreline bank hop). Frame 450 is the first press frame, so it asserts immediate firing. |
| 315 | FlowingStream_PushesIdleBodyDownstream | KEEP-DOCUMENTED | | green | `Assert.True(body.Position.X > startX + Chunk.TileSize, ...)` | Plan :393. |
| 337 | Waterfall_PushesDownward_YetHoldingUpClimbsIt | KEEP-DOCUMENTED | | green | `Assert.True(climbFrames[^1].Y < startY - 3 * Chunk.TileSize, ...)` | Plan :393, :409 (≈13 px/s up a waterfall). The margin is thin: about 39 px in 3 s against 33 px required. |
| 371 | FallingIntoShallowWater_BreaksFallWithZeroCrushDamage | KEEP-DOCUMENTED | | green | `Assert.Equal(player.MaxHealth, player.Health);` | Weak keep: the rule appears only in code comments (FluidForces.cs:41, :168). |
| 403 | ProjectileInWater_SlowsDownWithoutFloatingUpward | KEEP-DOCUMENTED | | green | `Assert.True(body.Velocity.Y > 0f, ...)` | TODO_GROUP_D_PLAN.md:244 (0.35× drag for `Projectile`). `vx < 150` is a loose literal. |
| 424 | ABlock_DisplacesWater_AndAGapBetweenSources_Heals | KEEP-DOCUMENTED | | green | `Assert.True(Fluid.IsSource(c.GetCellFluid(20, 9)));` | Weak keep: this is the Minecraft infinite-source rule, which the plan names only as "Minecraft-style". |
| 438 | FluidWrites_RollBackThroughTheJournal | KEEP-INVARIANT | | green | `Assert.Equal(end, c.ChecksumTerrain());` | Rollback determinism (CLAUDE.md determinism rules, terrain journal). |
| 472 | ForestLake_HasALake_AndAWaterfallThatReachesIt | KEEP-DOCUMENTED | | green | `Assert.True(Fluid.IsFalling(c.GetCellFluid(x1, y)), ...)` | Weak keep: a stage-content contract stated only in the test header (`WorldGenerator.Lake`). Positions are read from the generator config. |
| 511 | ForestLake_StepsDeterministically_AcrossASnapshotRestore | KEEP-INVARIANT | | green | `Assert.Equal(a, sim.Checksum());` | Snapshot/restore determinism. |

### MTile.Tests/Sim/WallJumpReproTests.cs — class WallJumpReproTests — 2 methods

| line | method | category | conf | colour | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 40 | FallingFlushAgainstWall_NoArrow_SpacePressed_DoesNotNormalJump | SUSPECT-STALE-ENGINE | high | green | `Assert.False(normalJumpFired, ...)` | `const float wallLeft = 10 * 16;` but the wall (column 10) sits at x = 110 at TileSize 11. The body spawns about 45 px from it, past the 12-column map, and falls in open air, so the repro cannot fail (vacuous pass). The regression is legitimate. Rewrite candidate: yes (`10 * Chunk.TileSize`). Prefer a one-literal fix to deletion. |
| 86 | Scan_GapToWall_VsNormalJump | SUSPECT-STALE-ENGINE | high | green | `Assert.False(grounded, ...)` | Same `10 * 16` literal, so no row of the scan ever touches the wall (vacuous). Rewrite candidate: yes (same fix). |


## Appendix B: classifier batch notes (verbatim)

### Batch 1

#### (1) Patterns
- **16 px literals that pass vacuously.** This is the most dangerous pattern in the batch: tests whose 16 px geometry now puts the body somewhere the asserted event cannot happen, so a negative assertion passes vacuously.
  - `GroundCheckerWallTests` and `TumbleTechTests.Hitstun_BlocksWallCling`/`HeavyAirborneHit` (`wallLeft = 10 * 16`, body off the map).
  - `LatticePathPlannerTests.FullHeightWall_Bonks`/`Determinism`/`Time` (seed y = 75 buried in the floor).

  The 59ddb62 triage fixed the reds and missed these greens. A grep for `* 16` / `10 * 16` / literal `75f` seeds across the movement and corrector tests would likely find more.
- **Same root, other files.** The 16 px literal also explains the red cluster-A/B rows here: `LatticePathPlannerTests` ×3 and `CaveMouthTests` ×2. They are stale pins, not planner or assist regressions; the owner's manual pass can treat them as "rebuild or drop".
- **Removed features still under test.** Tests for removed or off-by-default features persist: the tumble tech and the seed run. Their commits announced "red by design" or "off by default", but nobody moved the tests.
- **Diagnostics in the groups.** Diagnostic or trace classes run in the corrector and movement groups without `Zzz` names (`BumpyTunnelSpeedTests`, `TwoHighCorridorEntryTests`). They cost run time; one writes about 100 files to the temp dir on every run.
- **BACKLOG §5 is stale for this batch.** Rows listed red are green now: `BallisticPredictorTests` ×3 (clusters B and D), `CorrectorLedgerTests.Landing`, `JumpExitSweep(ArcJump)`. Reds not listed: `JumpExitSweep` LedgeGrab / LedgePull / Mantle, `LatticePathPlannerTests.SeedVelocity_FixesInitialDirection`, `TumbleTechTests` ×2 (the last two explained by `6279b21`).

#### (2) Possible real bugs and doc contradictions (route to the bug sweep; nothing acted on)
1. **Animator contact-engage ramp violated.** `LandingContinuityTests` shows a contact weight rising 0.26 in one frame against the `ContactEngageTime` cap of 0.21, during a steady run on flat ground. Either a capture path bypasses the ramp, or release/re-capture within a frame counts as a rise.
2. **Jump out of ParkourState launches 5 frames late on the vault's first frame,** in every direction, for both run-ins. This is the class of bug `3d34de4` fixed (jump with no actuator when no floor is in leg reach).
3. **Seed-run branch returns no path.** `LatticePathPlanner` with `LatticeSeedRunPx = 8` returns no path from an exact-hover seed with velocity (100, −100). It would bite if anyone re-enables the seed run.
4. **The real bugs these tests were meant to catch are currently untested.**
   - "Ground probe beside a wall reads as ground" (`GroundCheckerWallTests`).
   - "Hitstun blocks WallCling" (`Hitstun_BlocksWallCling`). The no-cling half of `HeavyAirborneHit` is vacuous for the same reason.

   Either could have regressed silently.
5. **Doc drift in Group D trunks.** Each item below is a contradiction to resolve:
   - `Plans/TODO_GROUP_D_PLAN.md` D5 :36 and §2.6 :273 say Up = halt/cling. Code and test (`d44f8aa`) slide down instead.
   - §2.6 :289-292 says Up held gives a vertical jump-climb. `Clinging_WithUpAndDirection` asserts Up+dir+Space kicks laterally.
   - §2.6 :244 says IgnoreTiles bodies skip z-drag. `ProjectileWithIgnoreTiles` asserts they get scaled drag.
   - `Character/MAP.md:63` gives ZTrunkSlide 20/19; the plan's table :256 says 20/20.
6. **Dead and stale code left by the tech removal.**
   - `CombatState.Tech` is "uncalled" (`6279b21`).
   - Comments at `PlayerCharacter.cs:221-222` (tech i-frames) and `:981-984` (mentions `TumbleTechTests` and the tech-window check) still describe it.
   - `TumbleTechTests`' header comment describes the removed tech as live.
7. **Fixture rot in `JumpExitSweepTests`.**
   - `Running` requires vx > 90 with a walk cap of 60.
   - Ledge scenarios spawn at `FloorY - 24`, not `SimRunner.StandRest`; this is the cause BACKLOG §5 documents for the 2026-11-24 ledge fixtures.
   - The Mantle approach never reaches MantleState.

   All three leave whole rows unexercised, so the climb-exit regression is unguarded for ledges and mantles.
8. **`BallisticPredictor.Predict` is now debug-overlay-only** (`Game1.cs:2253`). Character/Corrector/MAP.md already says so, but the test file's header still calls it "the mirror contract for BaselineFeedforward".
9. **Stale grid comments.**
   - `LatticePathPlannerTests`' header: "tile = 16 px", "margin 1.6 px at 5 cells/tile", "hover 10", "56 px = 3.5 tiles". Only the 56 is still right.
   - `FreeStandingTwoHighWall`'s comment: "RiseCost 6" (now 120).

#### (3) Helpers orphaned by deletions
- `BallisticPredictorTests`:
  - Deleting both Airborne tests and `GroundRun_SteadyState` orphans `AssertParity` and the `Predict` helper.
  - The production `BallisticPredictor.Predict` would then have only the `Game1` debug-overlay caller, and `BaselineFeedforward.Air` only `Predict`.
- `LatticePathPlannerTests`:
  - Deleting the three `SeedVelocity_*` tests orphans `WithRun` and the three `*_Body` helpers. The `Solve(..., vel, ...)` overload stays in use through the short overload.
  - `HoverY`, `FlatFloor`, `TwoHighCorridor` and `CorridorTop/Bottom` stay in use.
- `CaveMouthTests`: deleting both tests orphans `CaveTerrain`, `Drop`, `FaceStallFrames` (the whole class).
- `BumpyTunnelSpeedTests`:
  - No shared helpers.
  - `GymStage_RedirectTraction` is the only test using `CorrectorScenario = "redirect-traction"`. Deleting it leaves that non-shipped scenario branch in `CorrectorChannels.cs:82-117` with no test caller.
  - `Plans/MOVEMENT_RESOURCE_MODEL.md:671,866` cites the class.
- `TwoHighCorridorEntryTests`: `Run`, `HasRow`, `Overlaps`, `OverlapsTile` are private to the class. Two Plans docs cite it by path, so rename it rather than delete it.
- `JumpExitSweepTests`: `RunOne`, `Sweep`, `Probe`, `BaselineRise` and `Scenarios` are shared by the main theory and the two `Zzz` tools. `Plans/PLAYER_FORCE_CHANNELS.md:192` cites the class.
- `TumbleTechTests`: `RightWall` and `HalfWidth` stay in use by `Sanity` and the `jump: False` case.
- `AvalancheForecastTests`: `Build` and `Waves` stay in use.
### Batch 2

#### (1) Patterns

- **Unconverted 1/30 frame windows.** Bounce (90 frames) and ReferencePath (`< 15` frames) are red only because their frame windows were never converted for 60 fps. Both have comments stating the 1/30 assumption, and BACKLOG §5 already lists both as frame-pinned. The fix is mechanical: derive the windows from seconds.
- **Pins on the 2026-11-03 walk slowdown.** Commit 96d7211 brought MaxWalkSpeed to 60. LatticeScenario Row08 (`0.8*100`) and Row13 (`vx > 70`) pin walk speeds older than it, and Row01 (`avg > 55`) is next. In both red rows the documented behaviour actually holds.
- **Unconverted 16 px fixtures.** These survived the tile-size triage:
  - CoveredJumpLeft's negative theory (x 80/75, y 60.5).
  - The LatticeScenario Row03 slab (a 2-high interior that no longer fits a standing body).
  - The comment geometry in HardLandingRepro and VaultJumpAndLip.
  - CorridorProbe's tile-count expectations against body-relative px config (`CorridorMaxRise` 42 is unscaled).
- **Assert-free diagnostics.** HardLandingRepro and VaultJumpAndLipRepro ×3 sit in the `movement`/`corrector` groups and cost run time without guarding anything.
- **Stale mechanism names that pass anyway.** JumpingStateTests asserts the retired impulse-jump formula (JumpVelocity + JumpHoldForce) and the retired source FSD. Two of these tests pass because the new jump channel's first frame numerically lands near the old formula.
- **Best shape here.** The LatticeScenario rows 15-17 pattern (a corrector-off control run and a relational assert) is the most retune-proof shape in this batch, and a good template for rewriting the pinned rows.

#### (2) Possible bugs and doc contradictions (route to the bug sweep; not acted on)

- **Possible upward ejection through a solid slab.** LatticeScenario Row03_Far spawns a body overlapping a 1-tile slab by ~10 px (top at 33.6, slab 33-44). Its apex is y = 4.3, above the slab top. The shortest depenetration is down by ~10 px (there is 13 px of free space to the floor). The body instead ended above an 11 px solid slab after only 20 px of lateral motion. Check depenetration direction for an overlapping body, and whether a held-Space jump channel can push through a ceiling the body is embedded in.
- **BACKLOG §5 is stale in both directions.**
  - Cluster B lists `LatticeScenarioTests.Row02` and `Row17(into: True)` as failing; both are green now.
  - `Row08` and `Row13` are red and not listed anywhere in §5. Their cause is the 96d7211 walk slowdown, which is the same root as several §5 rows.
  - §5's "pull times out at 23 frames" for `ReferencePathTests.LedgePull_ClipDriven` misreads a 1/30-era 15-frame cap. 23 frames is under the real 30-frame cap.
  - `Jump_OnExit_RemovesSourceFsd` (cluster C, "undiagnosed"): the premise is gone, since JumpingState no longer owns an FSD (JumpStates.cs:95).
- **CorridorProbeTests `LeadX` helper bug.** It offsets by `PlayerCharacter.Radius` (12), but the scan's leading face is `bounds.Side(dir)`, the polygon half-width (~5.04). The dump shows `firstCol=6` for `LeadX(7, +1)`, contradicting the comment "makes FirstColumn == col by construction". Every corridor fixture therefore starts one column back from what its comments claim.
- **`CorridorMaxRise` = 42 px is ~3.8 tiles at 11 px.** A 3-tile (33 px) wall is "maneuver territory" to the probe. MantleMaxRise is 20, and the MovementConfig comment calls `CorridorMaxRise` "the mantle/arc-jump envelope". This is a possible design/tuning mismatch for the owner, not a test problem.
- **Dangling plan references.** `Plans/CORRIDOR_MANEUVER_PLAN.md` is cited by MovementConfig.cs:167 and the CorridorProbeTests header but now lives in `Plans/Archive/`.
- **LATTICE_SCENARIOS.md is stale.** Its "Tests" section and the test-class header still describe tile 16, hex half-height 10.4, walk 100 and a `FoldEngine = "lattice"` knob removed in e71afd1. The rows 2, 3, 8 and 13 status notes predate the 11 px grid and the slowdown.
- **Skips missing from BACKLOG.** `Row11` and `Row18` are Skipped but not in BACKLOG's "Deliberately skipped tests" table. Row18's skip reason describes a live speed-cap violation: double-jump leg lift re-arms on pillar tops while rising at 210 px/s, against `MaxAssistRiseSpeed`.
- **Stale test comments.**
  - The BounceTests header says the player-bounce test is Skip; it isn't.
  - The ReferencePathTests header mentions a `UseReferenceClips=false` fallback that doesn't exist, and `TS // 16`.
  - The DiveDrillTests header says downward speed has "NO terminal clamp", but `QuadraticAirDrag` (0.0005, terminal ≈ 1095 px/s) now exists. Re-check that claim.
- **`MaxAssistRiseSpeed` depends on retired jump constants.** It is still derived from `JumpVelocity`/`JumpHoldForce` (MovementConfig.cs:47-55), but those constants no longer drive the ground jump, only CoveredJump phase 2. The assist ceiling is therefore tied to a mechanism the ground jump has left: retuning `JumpPushForce`/`JumpTopSpeed` moves the jump but not the ceiling, except through the `JumpTopSpeed` term of the max.

#### (3) Helpers that would be orphaned

- **`ReferenceClipRegistryTestHelper`** (internal static class at ReferencePathTests.cs:17) is used only by `AnchoredFrame_RescalingClipSpace…` and `AnchoredFrame_DegenerateAxis…`. Neither is a deletion candidate.
- **`LatticeScenarioTests.NearestConvexCorner`** is used only by `Row19`, which is kept.
- **`DiveDrillTests`:** `ShippedPlayerImpact`/`Dive`/`Ground` are shared by all three methods. Deleting `SuiteDefaultsUnderstateTheShippedPlayerMass` orphans nothing.
- **`CoveredJumpLeftCorridorTests`:** deleting the vacuous `HoldSpaceOnly_…` theory orphans nothing (the `Terrain` const is shared).
- **`HardLandingReproTests` and `VaultJumpAndLipReproTests`:** deleting them removes whole files. `PlayerCharacter.RestrictToFallAndStand` still has other callers (FoldScenarioTests, BumpyTunnelSpeedTests, AnimSolverOverrideTests, Bench, QpBench). Character/MAP.md:111 and Character/Corrector/MAP.md "Tests" name both classes in their group lists and would need a line edit.
- **`JumpingStateTests`:** no private helpers. If all three stale tests went, only `Jump_RisingBeyondProbeWindow_EndsJumpState` would remain in the file.
### Batch 3

#### (1) Patterns

- **Unfinished 16→11 px triage is the dominant defect here, and it is silent: every affected test is green.** 59ddb62 converted *some* methods in a file and left siblings on old-grid literals. These tests now spawn the body under the terrain, past the edge in open air, or embedded inside a floor/platform row, and they pass vacuously:
  - `JumpFromCompressedTests:27`
  - `DropdownTests:89`, `:134`, `:230`, `:296`
  - all four `SpeedInvariantTests`

  The quick check is any literal `StartPosition`/`new Vector2(x, y)` whose y is not `k*TileSize - StandRest`. `git log -S'<literal>'` dated before 2026-09-02 with no later touch is the tell.
- **Green-but-vacuous is more common than red-but-stale in this batch.** Only one red. The stale-geometry rows all pass, because "must NOT do X" assertions cannot fail once the scenario no longer reaches X. Negative assertions without a positive anti-vacuity partner deserve a fixture self-check (as in SwimmingFluidTests `fixture must wade` and `bedGap > T`).
- **Substring state matching hides failure.** `CurrentStateName.Contains("Jumping")` also matches `DoubleJumpingState`, which is what lets `JumpFromCompressedTests:27` pass while free-falling.
- **The well-specified recent suites are clean.** SwimmingFluidTests, TerrainForestTrunkTests, AvalancheWallTests and CorrectionSolverTests all trace to a written plan or are pure oracles. Suspects cluster in the July–September sim scenarios.
- **Diagnostic tests landed as [Fact]s with NaN-only asserts** under the plan's "two-stage pinning": `AvalancheRideTests:173`, `:211`. The plan sanctions structural asserts, but these two assert less than the sweep already does.

#### (2) Possible real bugs / doc contradictions (route to the bug sweep; not acted on)

- **The jump no longer threads a 1-wide hole in a 1-thick ceiling ~42 px above rest at any offset**, including dead center (`CorrectorHoleJumpTests:52`, red 5/5). This is probably the deliberate 33 px ground jump. Still to decide: whether hand contact on the lips was meant to lift the body through, or whether 2-tile-plus overhead holes are simply out of reach now.
- **Three regression rules are effectively untested** because their fixtures no longer reach the scenario:
  - "Dropdown fires too eagerly when fully on the platform" (user-reported).
  - "Dropdown slides the wrong way at a standstill".
  - "Early Down release cancels without a grab" (BACKLOG 1.8, cancel half).

  If any of them has regressed, nothing would show it.
- **The jump-landing crush HP check is untested** (`JumpFromCompressedTests:27`). The sibling test checks only that the next jump isn't eaten, not that HP is intact.
- **The SpeedInvariant course traversal is unasserted.** The invariant may currently be evaluated on a body that pops out of the floor and never runs the vault course.
- **Doc drift:**
  - BACKLOG.md:195 (2026-11-05 note) says the corrector's air budget "stays 90 via `MovementConfig.CorrectorAirSpeed`". That property no longer exists in any .cs file. `SpeedInvariantTests.cs:70` hard-codes `90f /* the deleted CorrectorAirSpeed */`.
  - `CoveredJumpStunGateTests.cs:10` cites `Plans/ARBITRATION_CLEANUP_PLAN.md`, which has moved to `Plans/Archive/`.
  - `JumpFromCompressedTests.cs:29` and `StairClimbTests.cs:84` comments still describe 16 px geometry (floor top 160, "160px up").
- **Config split:** `StairClimbTests:218` asserts `ParkourState` as the fallback, but the shipped JSON disables Parkour (`configs/movement_config.json:56`). The tested fallback cannot happen in the real game, and the shipped fallback is untested.
- **Plan departure:** a deep-water swimmer reaching a 1-tile dry bank exits via `MantleState` (`SwimmingFluidTests:478`). TODO_GROUP_D_PLAN.md:451/:552 specced a SurfaceHop bank hop. The decision is recorded only in commit 27c5260.
- **Stale fixture:** `LatticeCorridorEntryTests` approaches the corridor at 100 px/s, 1.67× the current walk cap. The "walk-in" regression is now an over-speed entry.

#### (3) Helpers orphaned by deletion

- `AvalancheRideTests.RunWithMassBall` (line 131): used only by `RealMassBall_RidesComparablyToScriptedWave`.
- `AvalancheRideTests` `RelativeSteering`/`JumpInheritance`: no private helpers of their own (they use `AvalancheHarness`, shared with the rest of the class and other files).
- `DropdownTests.LeftEdgeTerrain` (line 162): used only by `HoldDown_HangingOverLeftEdge_SlidesLeft`.
- `CorrectorHoleJumpTests.Jump(dx, dir)` (line 21) and the `CeilTop` const: used only by `NeutralJump_OffCenter_ThreadsHole` (`HoleMid` is shared with the crouched test).
- `StairClimbTests.CornerLineHeight` (line 101) and `OnRamp` (line 120): used only by `RegularFlight_IsOneStairClimb_…`.
- `SwimmingFluidTests.CountRun` (line 283): used only by `ShiftDash_RunsItsFullCourseAlongTheLakebed_AndAimsDown`.
- `SpeedInvariantTests` helpers (`AssertSpeedInvariants`, `VaultCourse`, `Corridor`, `FastStep`) are shared by all four methods; none is orphaned by a single deletion.
### Batch 4

#### 1. Patterns

- **Untouched 16 px fixtures still pass by coincidence.** Six tests were never rebuilt by 59ddb62, mostly in CorrectorExperiments, CorrectorAnchor and ClimbArbitration:
  - The ASCII still carries 16 px comments ("top 48, lip x=128").
  - Spawns are absolute px that now sit inside or below terrain: TunnelVault (12,72) is inside the floor, AmbientAirGraze (90,130) is below the floor, ClimbArbitration (102,27) is inside the step, and the vault tests at y=20/24 overlap the floor.
  - Delivery windows (X>140, Y<12) happen to still cover the 11 px step top.
  - Each green one is a false sense of coverage.
- **The 59ddb62 triage made arithmetic errors.** The two FoldScenario "no-rise" thresholds became `floorTop − T/2`, dropping the standing rest offset. That produces reds that look like dynamics changes but are test bugs.
- **The 1/30 → 1/60 conversion left frame-indexed fixtures behind.** The ledge press frames (`UpPressedAboveTheHang(2)`) and the 120-frame budgets (`FlagOff`) are pinned to the old per-frame distances.
- **Ledge tests are mostly well grounded.** They map row by row onto Plans/LEDGE_PULL_INPUT_MATRIX.md. The rising-grab and FromAbove rules exist only in LedgeStates.cs comments.
- **Many headers name machinery that is gone** (`ManeuverChannelPrev` anchors, the "ref" engine, `AmbientElectiveLatch`). The assertions mostly still hit live code; the exception is `OneHighLedgeUnderCeiling`.

#### 2. Likely real bugs or doc contradictions (for the bug sweep; nothing acted on)

1. **Diagonal sprout carry has lost its horizontal component.**
   - `DiagonalGrowth` is red and new (not in BACKLOG): TerrainCarried never enters.
   - `SingleDiagonalBlock` reaches only dx 1.4.
   - `DiagonalEruptionStream` reaches dx 0.0.
   - Suspect the TerrainCarried entry gate (untagged pushes) after the 2026-12-16 commits 0d31a44 and 4c9e9d7.
2. **`JumpPlusAwayMidPull_BailsAsWallJump`: the wall jump never fires mid-pull.** Matrix row J records the bail-out as a "decision: keep". Possibly lost wall detection (the BACKLOG 5.19 half-width issue), or LedgeJump consuming the press.
3. **`JumpFromHang(inward)`: Space + inward from the hang does not land on top.** Matrix:46 says it should.
4. **The FoldScenario TwoHighWall and UnderCeiling reds are test-arithmetic bugs.** Measured minY sits at or near the standing rest (66.2 and 67.8 against a rest of ≈67.8), so the documented 2-high-bonk and no-half-scramble behaviour actually holds. This matters for the owner's cluster-B pass.
5. **`Vault_DtInvariantDelivery`: rate invariance holds.** Both dt rows settle at y=1.80. Only the 16 px `8f` pin is wrong.
6. **Stale BACKLOG §5 rows** (green now but listed red):
   - `CorrectorSnapshotTests.CorrectorCost` (cluster B)
   - `SproutLift_CarriesStandingPlayer_SmoothlyOneTile` (cluster C)
   - `LedgeGrabFlickerTests.FallTowardTallPillar` (slowdown list)
   - `LedgePullExitTests.PullTimeout` (BACKLOG:199 and matrix:63)
   - The cluster-A text for `Vault_DtInvariantDelivery` ("only dt=0.0167 fails") is also wrong: both rows fail.
7. **Code comment drift.** LedgeStates.cs:377 says the climb family's passive is 46, but MovementPriorities.cs:25,99-103 says 29.
8. **`ClimbArbitrationTests` cannot detect its own bug.** The assertion `Contains("Jump")` also matches `ArcJumpState`, a climb-family state.
9. **`LipStepOff` is fragile.** The comment says the gravity step is 10/frame, but with `FallGravityScale` 0.7 it is ≈7, 1 px above the band floor.
10. **Hand-rolled harnesses diverge from `Simulation.Step`.** FoldScenarioTests and SproutLiftJumpTests use `player.Update` + `StepSwept`. SproutLiftJump dropped `terrain.Impact.Tick` in c08c0d5.

#### 3. Helpers orphaned by deletions

- `ClimbArbitrationTests.CorridorTerrain()` is already orphaned: its only caller, `FullRegistry_BumpyCorridor_FoldOwnsTheTunnel`, was removed in e71afd1. Deleting `JumpPress_InsideClimbTriggerWindow_JumpWins` empties the class.
- `CorrectorAnchorTests.Run(...)` is used only by `TunnelVault_FlattenedArc…`.
- `SolverRestEquilibriumTests` is a single-method file; deleting the method removes the class. Its `MAP.md` mention in Character/Corrector/MAP.md "Tests" would go stale.
- `CorrectorExperimentsTests.StepTerrain()`/`Run()` are shared by all four methods, so deleting one does not orphan them.
- `FoldLatticeEngineTests.Cost_TunnelStep` holds the only copy of the old mod-4 tunnel builder; nothing else depends on it.
- `LedgePullExitTests.RunRising` is used only by the RisingGrab tests and `UpPressedAboveTheHang`. `BuildTallLedgeTerrain` is used only by `RunRising`.
### Batch 5

#### 1. Patterns

- **Hex-era rest offsets.**
  - **What:** "standing rest" is written as `R·(1+sin60°)` = 22.4 or `2R` = 24.
  - **Where:** ArcJumpStateTests, MantleStateTests, DeliberateClimbTests (`StandingCenterY`/`OnTop`) and StandingJitterTests.
  - **Why it matters:** since the 2026-09-04 body shrink the real rest is 20.17 (`SimRunner.StandRest`). Spawn heights are therefore off by 2 to 4 px, and "on top" cuts built from them can be unreachable. This plausibly explains `DeliberateClimbTests` ×2 and `StandingJitterTests.NoSprouts`.
- **Literal 16 px-grid geometry the 11 px triage missed:**
  - `CorrectorOperationsTests`, whole file; the triage never touched it.
  - `WallJumpReproTests`: `10 * 16` makes both tests vacuous.
  - `MantleStateTests.WalkIntoStep`: 128 / 27 / 14.
  - `GroundFrictionTests` comments ("y = 16", friction 3000).
  - `StandingJitterTests` 12 px snap threshold.
- **CorrectorCrispnessTests** came in the bulk "Checkpoint" commit 0d31a44 with no review trail. Nearly every row pins sub-pixel or millisecond tuning bounds (0.1 px, 0.15 px, 35 ms, 0.25 px) around an otherwise legitimate relation. These are the classic "assert what the code did" shape. Each has a straightforward relational rewrite.
- **Stale reds against geometry.** In this batch, every cluster-B and cluster-C red is explained by stale geometry rather than a broken rule: `ClearanceConstraintTests` ×2 by arithmetic, `CorrectorOperationsTests` ×5 by map width, `DeliberateClimbTests` ×2 by the `OnTop` helper. The reds that are **not** in BACKLOG §5 are the ones that look like real rule breaks: `MantleVaultArcSweepTests` ×2, `StandingJitterTests.StackedSproutChain`, and possibly `StandingJitterTests.NoSprouts`.

#### 2. Behaviours that look like bugs or doc contradictions (route to the bug sweep; not acted on)

1. **Test-host config leak (real hygiene bug).**
   - **What:** `GroundFrictionTests.MovementConfig_LoadFromStaleJson_KeepsGroundFrictionDefault` calls `MovementConfig.Load` on `{ "WalkAccel": 3000, ... }`. That replaces `MovementConfig.Current` with a fresh instance where `WalkAccel` = 3000 (the default is 450, MovementConfig.cs:97). Nothing restores it.
   - **Effect:** every test that runs after it in the same process walks with 6.7× acceleration. Reds can therefore depend on test order.
   - **Doc contradiction:** ConfigLayoutTests.cs:117-119 says "nothing in the test host calls MovementConfig.Load". Character/MAP.md:90 notes the call ("a temp file, not restored") but not the consequence.
2. **Friction stronger than documented?**
   - **What:** CODEBASE_OVERVIEW.md:153 says friction caps per-step tangential Δv at `friction·dt`. With `GroundFriction` 2250 that is 37.5 px/s per frame. Yet `BodyOnTileFloor_NoForce_HorizontalVelocityBrakesToZero` takes 50 px/s to under 5 in one step.
   - **Possible causes:** friction is applied twice (the impact path at PhysicsWorld.cs:74 plus the constraint path), or the doc is wrong. Worth one trace.
3. **Corrector/MAP.md trap is stale.** It says the tracker's `FreeRollout` uses gravity only and "the solve never sees" `FallGravityScale` / `FallDrag`. `PathTracker.cs:381` and `LatticeTracker.cs:153,163` now pass `ctx.Gravity + ctx.ExternalAccel`, and `CorrectorCrispnessTests.AirborneDescent…` verifies the match within 0.02 px.
4. **Resource-model doc vs code.** Plans/MOVEMENT_RESOURCE_MODEL.md:798 gives DoubleJump and WallJump `Uses` = Legs, Hands. The code says Air\|Hands, and `AirJumpStates_DoNotClaimLegsResource` pins the code. One of them is wrong.
5. **BACKLOG §5 cluster C has drifted.** It lists `DeliberateClimbTests.RunningIn_WithoutUp_TheArcStaysHome` (:87) as red; it is green. The red is `RunningIn_WithUpHeld_ArcJumpsTheStep` (:78), which is in no table.
6. **Speed-gate doc drift.** BACKLOG 1.22 and MOVEMENT_NIGHT_PLAN.md:187 say `ArcJumpRunSpeed` is 50; the config is 30 (MovementConfig.cs:120). BACKLOG.md:180 cites the skipped `CorrectorOperationsTests` method at line 187; it is now at 167.
7. **Reds not in BACKLOG §5:**
   - `MantleVaultArcSweepTests` ×2: a documented phase-3 rule is failing, probably a real climb-delivery bug.
   - `MantleStateTests.FlushAgainstStep_HoldToward_MantlesOntoTop`: probably a stale fixture, but also raises whether a 1-tile Mantle can ever fire now.
   - `StandingJitterTests.StandingPlayer_NoSprouts_BodyYIsFlat`: the slow stand settle, or drift between the hand-rolled loop and `Simulation.Step`.
   - `StandingJitterTests.StackedSproutChain…`: a possible regression of the sprout-handoff Δvy fix, listed only in MOVEMENT_RESOURCE_MODEL.md:1037.
8. **Parkour ships disabled** (`ParkourEnabled` false in configs/movement_config.json:56), but `MantleStateTests.RunningApproach…` and `CorrectorOperationsTests.VaultChain…` assert ParkourState engages. They validate a state players never see.
9. **Stale class header.** The `MovingPlatformTests` header claims tangential carry is not implemented and "expected to FAIL", but `BodyOnHorizontallyMovingPlatform_InheritsHorizontalMotion` passes.

#### 3. Helpers orphaned by deletions

- `CorrectorOperationsTests.ActivationCount` is used only by `VaultChain_TwoSteps…`. The class's `Run` would be orphaned only if all six methods went.
- `WallJumpReproTests.RightWall` is shared by both methods; it goes only if both do.
- `ArcJumpStateTests.TwoBlockStep()` and the `FloorTop`/`StepTop` consts are used only by `AgainstTwoBlockStep_HoldToward_ArcJumpsOntoTop`.
- `DeliberateClimbTests.OnTop` / `StandingCenterY` are shared by three methods. `HangRise` is used by `StandingAtAHangableLedge…` and `JumpPressFromTheHang…`.
- `CorrectorCrispnessTests.StandingHoverY` / `FlatFloor` are shared widely. No suspect deletion orphans them unless the whole file goes.
- `StandingJitterTests.RunWithLog` / `LogSamples` / `RestOffset` are shared by all four methods.
- `GroundFrictionTests.Setup` is shared by the four raw-physics tests, so deleting line 38 alone orphans nothing.
- `MantleStateTests.StepTerrain` is shared by three methods.
- No deletion in this batch would orphan a production helper. `SimRunner` and `SimTerrain` are shared everywhere.
