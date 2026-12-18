# Corrector sweep: findings (2026-12-18, cut short by usage budget)

Harness: `MTile.Tests/Sweep/SweepCorrHarness.cs` (seeded terrain generator, 15 kinds plus
`levels` crops of `Levels/*.txt`; input scripts; real-`Simulation` runner with a per-frame
trace; checks). `SweepCorrExploreTests` is the sweep: it prints hits and asserts nothing.
`SweepCorrReproTests` holds one failing repro per confirmed bug. `SweepCorrProbeTests` holds
env-driven scratch probes that pass: PROBE_KIND/SEED/SCRIPT/CROP/FRAME/ITERS. Shipped configs
throughout. No game source was changed.

Run: `SWEEP_CORR_SEEDS=3 SWEEP_CORR_ROLLBACK=0 SWEEP_CORR_REPORT=<file> dotnet test MTile.Tests/MTile.Tests.csproj --no-build --filter "FullyQualifiedName~SweepCorr_Explore"`.
That run takes about 6 min. With rollback on it takes about 33 min.

Coverage so far: 16 terrain kinds x 3 seeds x 14 scripts. The scripts are hold R/L, tap,
jump at a frame, jump spam, crouch, crouch toggle, dash chord, slash while running, up,
reverse, stop, random mash, and terrain edits mid-traverse. About 1.1 M frames in total.

## Findings

| ID | Title | Class | Severity | State |
|---|---|---|---|---|
| CR-1 | Corrector force depends on facing: a mirrored, bit-identical state gets a different force (up to ~360 px/s²) | bug | medium | confirmed, repro fails |
| CR-2 | Tunnel pinch: holding right passes, but the mirror image stalls forever | bug (CR-1 symptom) + known stall class | medium | confirmed, minimised repro fails |
| CR-3 | WallSliding hangs motionless in a 2-wide pit forever while the player holds toward the wall | emergent (cause from code reading) | low-medium | seen, cropped, no repro test yet |
| CR-4 | Translation by 9 tiles changes outcomes (60/672 cases end >3 px apart) | emergent (noise amplification) | low | seen in sweep, not traced |

### CR-1: the fold solve is unconverged and order-dependent, so its output depends on facing
- **Repro:** `SweepCorrRepro_MirroredStateGetsUnmirroredCorrectorForce` (tunnel#1, script `R+jump@40x12`).
  Over 91 frames the runs enter with bit-identical mirrored position and velocity. At frame 95
  (Standing) the forces differ: A has Leg (0,-306), Drive +909, Tuck +362. The mirror M has
  Leg -303, Drive 959 forward plus 88 *backward* (both Drive sides at once), and Tuck 33. The
  net vertical force differs by about 350 px/s².
- **Expected:** a mirrored identical state gets a mirrored force (universal invariant a).
  Flat ground is bit-exact under mirroring, so the rest of the sim is symmetric.
- **Cause:** `FoldIterations` (16) runs Jacobi gradient sweeps. `ExactSweeps` then runs three
  Gauss-Seidel coordinate sweeps over the channels in slot order (`CorrectionSolver.cs:437-445`).
  `BuildFold` puts Drive +x in slot 1 and Drive −x in slot 4 (`CorrectorChannels.cs`), and
  the band rows are emitted n-then-−n (`PathTracker.cs:~259`). Mirroring therefore changes the
  update order of an unconverged solve. Opposing actuators stay active together (Leg up with
  Tuck down, Drive both ways), which an optimum with positive channel weights never has.
- **Refutation tried:** with `FoldIterations` at 400 or 4000, A and M agree to about 1e-4
  and the opposing pairs vanish. Shipped configs only; `FoldIterations` is 16 in the JSON
  and in code, so code-default tuning is expected to behave the same.
- **Confidence:** high.

### CR-2: tunnel pinch, one side stalls forever
- **Repro:** `SweepCorrRepro_TunnelPinch_MirrorImageStallsForever`, terrain `TunnelPinch`
  (tunnel#2 cropped to cols 0-16, rows 8-17), script hold R for 480 frames.
  - The canonical run reaches x≈103 and its shoulder slips under the ceiling bump. Auto-crouch
    fires at frame 103 and the body reaches the far wall.
  - The mirror run stands on the floor bump at hover height from frame 102 to the end:
    Refused, Drive 3000, v=0.
- **Cause:** a 22 px corner-to-corner pinch (floor bump then ceiling bump). Auto-crouch only
  senses the ceiling overhead (`LocomotionStates.cs:158-163`). Whether the shoulder dips under
  the bump depends on CR-1-sized noise. The asymmetry persists at 400 iterations, because tiny
  `TrackDelta` differences are amplified at this knife edge.
- **Known:** the stall itself (standing in front of a 2-high entrance; 13 level cases in the
  sweep, all `crouchgap`) is BACKLOG §1.12's open "level walk-in". The new parts are the
  step-down-under-lintel variant (cave#2, cave#3, mouth#3, tunnel#2) and the fact that the
  outcome there is decided by noise. Holding Down passes in those cases.

### CR-3: WallSliding perch in a pit
- **Seen:** stairs#3, hold R, mirrored. Cropped probe: `PROBE_KIND=stairs PROBE_SEED=3
  PROBE_CROP=0,16,8,18` with `SweepCorrProbe_MirrorSideBySide`.
- **Observed:** the mirror run enters WallSliding at about frame 135 and stays at
  (139.54, 72.40) in crop coords, v=0, for 340 frames. The canonical run stands on the pit floor.
- **Code-reading cause (unconfirmed):** WallSliding holds a ground FSD while exit is gated on
  `IsActuallyGrounded` (dist ≤ 2R+2 = 26). The hang sits at dist ≈ 26.6, just outside the gate
  (`WallStates.cs:56-65,95-104`): two code paths disagree. This is the movement parcel's state;
  it is listed here because the corrector sweep elicited it.

### CR-4: translation sensitivity
- `shift-big`: 60 cases end more than 3 px apart. `shift-jump`: 101 discrete flips after the
  trajectories were nearly identical. A 9-tile shift cannot be bit-exact in float, so this
  is most likely CR-1-style amplification. No seam-specific code was found: AsciiTerrain
  leaves empty chunks unloaded, and an unloaded chunk reads as air, which is the same answer.
  Not traced.

## Checks that came back clean (implemented and passing in the sweep)
- No exception, no NaN, and no sustained burial (8 frames, vertices pulled 40% inward), across
  all scripts including mid-traverse terrain edits.
- Ledger channel forces never exceed their configured caps (Leg, Drive, Tuck, Redirect, Jump).
- No limit cycles on hold R/L/crouch (x oscillation, y vibration, state flapping).
- Standing still after release: no drift over 90 neutral frames.
- No |vx| above 400.
- Determinism: a rerun is bit-identical.
- Rollback mid-traverse: snapshot at frames 45, 97 and 160, 7 frames of wrong input
  (left+jump+down), restore. The run is bit-identical to the straight run in all 624×3 cases.
  So no corrector cache is a rollback hazard in practice, matching MAP.md.

## Not covered
- Dash and climb-trigger paths beyond what the scripts happened to reach. Water, sprouts and
  moving terrain. Code-default tuning (SWEEP_CORR_DEFAULTS=1 exists but was not run).
  Continuity checks of acceleration spikes against config limits (only cap checks were done).

## Could not verify
- CR-3's exact FSD rest distance.
- Whether any translation divergence is structural rather than noise.

## Notes for a later session
- **In progress:** sorting the `mirror-big` and `shift-big` lists in `sweepcorr_report3.txt`
  (untracked file in the worktree root; regenerate with the run command above) by end gap, to
  find qualitatively different outcomes. Largest mirror gaps seen in the earlier run:
  - tunnel#2 holdR / R+up / R+jump: 260-334 px, which is CR-2.
  - steps#3 jumpEvery37: 73 px. Unexamined.
  - steps#1 mash#5: 70 px. Unexamined.
  - steps#3 mash#5: 63 px. Unexamined.
  - pillars#3 mash#5: 59 px. Unexamined.
  - cave#2 click29: 43 px. Unexamined.
  - pillars#2 click29: at frame 415 M enters MantleState and A does not. Unexamined.
- **Mirror asymmetry outside the corrector** (for the movement parcel): steps#1 holdR, frame 73.
  WallSlidingState with outcome None, all corrector channels at 0, and still
  gap 6e-5 → 0.11 px. Physics or WallSliding is mirror-asymmetric too. Lockstep with
  `SweepCorrProbe_MirrorLockstepDump PROBE_KIND=steps PROBE_SEED=1 PROBE_SCRIPT=holdR PROBE_FRAME=73`.
- **Next steps for CR-3:** write a repro that asserts it either exits WallSliding or moves
  within N frames, and print `ground.Position.Y - body.Y` against the FSD MinDistance.
- **Checks implemented:** mirror, translation (9,-5 tiles), limit cycle, neutral stillness,
  stuck-with-ahead-geometry classifier, caps, burial, rollback mid-traverse, determinism,
  terrain edits.
- **Checks planned but not built:**
  - a stuck-vs-easier-neighbour comparison (lower the step by one tile and rerun);
  - acceleration-spike continuity against config;
  - mirroring of neutral-start scripts (Facing defaults to 0, which `PlayerCharacter.cs:390`
    reads as +1, a possible asymmetry).
- **Coverage gaps:** channels reached were LegServo, Drive, Tuck, Redirect, Jump, GripLift,
  GripPull, GripHold, GripBrace and ContactPushL/R (2-3 cases only). Never reached: CornerPlant
  (`FoldCornerPlantForce`=0) and the scenario stacks. States reached rarely: LedgeGrab (1),
  CoveredJump (4), Dropdown (13). Steering the generator toward ledges and hang heights would
  cover these.
