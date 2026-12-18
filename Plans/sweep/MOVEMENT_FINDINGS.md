# Movement state machine on awkward terrain: findings (sweep, 2026-12-18)

Parcel: movement states on complex terrain, terrain changing under them, composite inputs.
Scope `Character/Movement/`, `Character/Sensing/`, `MovementPriorities.cs` arbitration.
Base: `bug-sweep` head `806e83d`. No game source was changed. All runs use CODE-DEFAULT
tuning (the bare test host) unless a line says otherwise.

## Harness

- `MTile.Tests/Sweep/SweepMoveRig.cs`: a real `Simulation` on a hand-built ASCII piece
  (legend in the file header: `X` stone, `H` hardened, `D` dirt, `~` water, `T` background
  trunk, `P` stand here, `p` hang in the air here, `Q` second player). Every piece is boxed
  by hardened walls 8 rows taller than the piece plus an outer apron floor. Per-frame trace
  (frame, movement state, action, position, velocity, burial depth) and universal checks:
  NaN, burial of the whole body bound (> 1 px for 8+ frames), teleport (> |v|dt + 6 px),
  stillness (no drift, no state flicker), first mirror divergence.
- **Exact mirroring.** `Make(..., mirror: true)` builds the piece reflected about world
  x = 0 (cell c -> -1-c, x -> -x). IEEE negation is exact, so a mirror-symmetric sim gives a
  bit-identical trace in the authored frame; any divergence is an asymmetric decision in
  code, not rounding. (The first version mirrored about the box centre and produced rounding
  noise; that was replaced before any finding was recorded.) `SweepMoveMirrorDiagTests`
  steps both in lockstep and dumps the corrector internals at the first differing frame.
  `SWEEP_MOVE_SYMBODY=1` swaps in an exactly symmetric body hexagon (diagnostic: the stock
  `Polygon.CreateRegular` hexagon is asymmetric at the ulp level).
- `SweepMoveLibrary.cs`: 35 pieces (1/2/3/4/5-tile steps, stairs up/down at 2:1 and 1:1,
  drops, 1/2/3-wide pits, 1/2/3-high tunnels, overhang, ledge under a 2- and 3-high
  ceiling, 1-wide pillars, wall with a missing tile, ledge above ledge, thin floors, 2-wide
  shaft, inside/outside corners, bumps, step under a low ceiling, water pool, trunk) and 18
  composite input scripts.
- Sweeps (all print and pass; findings get their own failing tests):
  `SweepMoveExploreTests.Matrix` (piece x script, authored + mirrored, + neutral tail;
  `SWEEP_MOVE_EXPLORE=1` for all 630 cells, `SWEEP_MOVE_CFG=Key=Val` to ablate),
  `SweepMoveActionInStateTests.Matrix` (11 hand gestures x 19 movement states x 3 delays),
  `SweepMoveMutateProbeTests` (terrain broken / sprouted under 15 states),
  `SweepMoveSteadyTests` (10 held inputs x 34 pieces: steady state or limit cycle),
  `SweepMoveJumpWindowTests` (jump pressed at every frame of an approach, x3 modifiers,
  19 pieces), `SweepMovePlatformTests` (moving platforms beside walls, ledges, ceilings),
  `SweepMoveFuzzTests` (seeded structured random over composed pieces with terrain edits,
  state + transition coverage), `SweepMoveRollbackTests` (snapshot/restore inside every
  state reached, + determinism).
- Run: `dotnet test MTile.Tests/MTile.Tests.csproj --filter "FullyQualifiedName~SweepMove&FullyQualifiedName!~Zzz"`.

## Findings

| ID | Title | Class | Sev | State |
|---|---|---|---|---|
| MV-1 | Wall jump in a narrow shaft always kicks toward world -x | bug | medium | confirmed, minimised repro |
| MV-2 | Corrector tick-0 force is not mirror-symmetric (solver channel order) | bug | low per frame, systemic | confirmed repro; cause medium confidence |
| MV-3 | Hanging player keeps hanging after the lip is destroyed | bug | medium | confirmed, minimised repro |
| MV-4 | Player resting on a moving platform is never Standing | bug | medium-high | confirmed, minimised repro |
| MV-5 | Spamming jump at one sheer wall climbs it without limit | design question | - | confirmed probe |
| MV-6 | Crouch held while pressed into a wall: period-7 limit cycle | emergent | low | seen in the steady matrix, no dedicated test |
| MV-7 | Body squeezed between a rising platform and a ceiling pops 27.5 px sideways in one frame | emergent | low | seen once (platform probe) |
| MV-8 | Landing on a 1-wide pillar's corner wedges the body 1.3-2 px for ~12 frames | emergent | low | seen once (matrix), not minimised |
| MV-9 | Residual mirror breaks with the corrector off (dash, wall slide) | unconfirmed cause | low | seen in ablation matrix |

### MV-1: wall jump in a narrow shaft always kicks toward world -x
- **Repro:** `SweepMoveMirrorTests.WallJumpInNarrowShaft_IsMirrorSymmetric(width: 2)` (fails).
  The player falls in a 2-wide shaft holding Right and taps Space. The mirrored run holds
  Left. Both runs kick toward world -x: authored vx 0 (stopped by the left wall), mirror +149.75 in the authored frame.
- **Expected:** a mirror-image trajectory (the universal mirror invariant).
- **Cause (traced):** every directional state is registered +1 before -1 (`PlayerCharacter.cs:749-752`).
  Selection keeps the first candidate on equal Passive (`pri <= highestPriority`, `PlayerCharacter.cs:1106`).
  `WallJumpingState.CheckPreConditions` accepts ANY horizontal press (`WallStates.cs:175`).
  With both walls in `WallChecker` reach, both sides qualify, so `WallJumpingState(1)` always wins.
- **Confidence:** high. **Refutation:** the bit-exact mirror rig rules out rounding (the control test passes with the corrector off). The same tie can in principle hit any +1/-1 pair whose gate is not direction-exclusive. Only WallJump was shown.

### MV-2: corrector output breaks mirror symmetry
- **Repro:** `SweepMoveMirrorTests.WalkOffPlatformEnd_IsMirrorSymmetric` (fails).
  Control: `..._CorrectorOff_IsMirrorExact` (passes).
  Walking off a thin platform is bit-identical for 29 frames. At the edge, `TickDv[0]` differs (-1.52222 vs -1.51666) while the lattice path is bit-identical, so the mirrored body leaves one frame earlier.
  In the full matrix, 319 of 612 cells diverge. About 98 of them change the state sequence (e.g. `step2/right_click`: Parkour authored vs Mantle mirrored; `stairs_up/down_right`: an extra Standing->Falling).
  With `AmbientCorrectorEnabled=false`, only 15 cells diverge.
- **Cause (likely, not proven by an edit):** `CorrectorChannels.BuildFold` puts Drive +x in slot 1 and Drive -x in slot 4 (`CorrectorChannels.cs:174,198`).
  `CorrectionSolver.ExactSweeps` is Gauss-Seidel in channel index order (`CorrectionSolver.cs:437-445`), so a non-converged solve depends on which side is "+x". ContactPush L/R likely has the same problem.
- **Note:** overlaps the corrector parcel's scope.

### MV-3: hanging on a destroyed lip
- **Repro:** `SweepMoveTerrainChangeTests.HangingPlayer_LipDestroyed_DoesNotKeepHangingOnAir(1|5)` (both fail).
  The player jump-grabs a 5-high lip, then the lip tile (or the whole wall column) is broken. The player keeps `LedgeGrabState` for 120/120 neutral frames, springing toward `abilities.GrabbedCorner` in mid-air.
- **Cause:** `LedgeGrabState.CheckConditions` (`LedgeStates.cs:128-143`) never re-reads terrain, and the hang spring targets the stored corner (`LedgeStates.cs:226-268`).
  Related: `SweepMoveMutateProbeTests` "ledgepull-lip-gone" shows LedgePull -> LedgeGrab re-grab (path C) after the lip was destroyed. The same stored-corner logic applies.
- **Grounding:** a state outliving the surface that defines it (no leaked state after something ends). `WallSlidingState` re-checks its wall every frame (`WallStates.cs:48-52`), which is the sibling's rule.

### MV-4: moving platforms are not floor for the Legs probe
- **Repro:** `SweepMovePlatformTests.PlayerRestingOnPlatform_IsStanding(still|liftslow)` (fail; `sink` passes only because the tile floor comes into reach).
  A body lies on a stationary `MovingRectangle` in `FallingState` forever. `Probe_JumpOffStillPlatform`: Space from the platform fires `DoubleJumpingState` (the air jump).
- **Cause (traced):** Standing requires `Legs` = `EnvironmentContext.Floor` = `AmbientCorrector.FloorEnvelope`, which scans tiles and growing sprouts only (`AmbientCorrector.cs:107-160`).
  `GroundChecker` does scan `chunks.Providers` (`GroundChecker.cs:124`). So the two floor probes disagree (rule c).
  Consequences: no double-jump/dash refill on a platform (refill needs `IsGrounded`, `PlayerCharacter.cs:1059-1069`; inferred from the code, not separately tested), no ground actions, air control.
  The default `start` stage has a bobbing platform and a ferris wheel (`Stage.cs:530-551`).

### MV-5: single-wall climb (design question)
`SweepMoveWallClimbTests.Probe_SingleWallJumpSpamClimbRate`: holding Right at a 30-tile sheer wall and pressing Space every 6-40 frames climbs it and goes over the top within 10 s, at every period tried.
A comment calls the inward wall jump "the classic wall-slide climb jump" (`WallStates.cs:144`), so this may be intended. The owner should decide.

### MV-6: crouch into a wall limit cycle
`SweepMoveSteadyTests.Matrix` (`SWEEP_MOVE_EXPLORE=1`): with Right+Down held against any wall (also Right under `step1_lowceil`), Crouched settles into a period-7 cycle.
Each cycle has a y span of 0.043 px and a vy spike of -2.44 px/s, for example flat at x 379.46, y 91.56-91.61.
Held input (not neutral), so emergent, not a bug. Neutral idle is steady on all 34 pieces. Probe: `SweepMoveSteadyProbeTests.Probe` with `SWEEP_MOVE_PIECE=flat SWEEP_MOVE_HOLD=right_down`.

### MV-7 / MV-8 / MV-9 (seen, not minimised)
- **MV-7:** `SweepMovePlatformTests.Platform(lift-into-ceiling)`. A 25 px/s lift (my test platform passes through tiles, so this is partly artificial) pins the body under the ceiling for 8 frames.
  At f89 the body jumps 27.5 px sideways at zero velocity. The body is in `FallingState` throughout (MV-4).
- **MV-8:** `pillar1` + `right_double` (matrix): f89-f101 depth 1.3-2.06 px into the pillar's top-left corner, with damped velocity oscillation, before it is pushed out.
- **MV-9:** with the corrector off, these still diverge: `pit2/right_dash` (WallSliding f94, vx -38.86 vs -36.59), `stairs_down/right_dash` (Standing f101), and the climb/mantle family (guided `FollowPolyline` uses the same solver as MV-2).
  The symmetric-body swap did not remove them. Suspects: the physics tie-breaks in `PhysicsWorld.ResolveChunkCollisions` (deepest shape, strict `>`) and `Collision.Check` (first min axis). Untraced.

## Checked and clean
- Snapshot/restore every 3rd frame inside Standing, Crouched, Falling, Jumping, RunningJump, DoubleJump, WallSlide, WallJump, Dropdown, StairClimb, ArcJump, Parkour, Dash, LedgeGrab, LedgePull, LedgeJump: bit-identical replay. Determinism held in all 14 cases (`SweepMoveRollbackTests`).
- No NaN anywhere. No teleports in the matrix or the action sweep. No sustained burial except MV-8.
- Neutral idle is still on all pieces.
- Terrain broken or sprouted under Standing, Crouched, StairClimb, Parkour, WallSlide, Dropdown, and on/under the body: all exit sensibly (`SweepMoveMutateProbeTests`).
- 11 gestures (click, string, stab, guard, grab, paint, place, place-under-feet, charge, burst) started in 19 states: no invariant violations except one transient burial (StairClimb+stab, 1 event).

## Not covered
- Two-player body interference. Player bodies do not collide with each other (no separation code found by grep), so it was not tested.
- Tumble, Stunned, Grabbed, CoveredJump, TerrainCarried (except on the shuttle).
- Shipped-config reruns: everything ran on code defaults.

## Could not verify
- MV-2's cause by ablation (would need a source edit).
- MV-4's double-jump-not-refilled consequence (code reading).
- The jump-window sweep and the fuzz driver never produced results (see notes).

## Notes for a later session
- **In flight when stopped:** `SweepMoveJumpWindowTests.Sweep` with `SWEEP_MOVE_EXPLORE=1` (19 pieces x {plain, up, down} x press frame 0-89, authored + mirrored). It did not finish in ~40 min under machine load. Run it per piece, or set step=2.
- `SweepMoveFuzzTests.Fuzz` compiles but was never run. Run it with `SWEEP_MOVE_SEEDS=40 SWEEP_MOVE_OUT=<dir>`, and replay a single seed with `SWEEP_MOVE_SEED=n`.
- **Unchased leads:**
  - `ledge_ceil2/mash`, `shaft2/mash`, `corner_in/mash`: LedgeGrab <-> LedgePull <-> LedgeJump chains differ between mirror runs.
  - Shuttle platform under neutral input alternates Standing <-> TerrainCarried in 19-frame bursts (`SweepMovePlatformTests.Platform(shuttle-neutral)`). TerrainCarried is meant for sprout/avalanche rides; I did not check where the body was.
  - The `Falling -> LedgePull` and `WallJumping -> LedgePull` transitions (no LedgeGrab first) seen in the matrix.
  - `WallJumping+guard k=3` (`SweepMoveActionInStateTests.Probe`, `SWEEP_MOVE_STATE=WallJumpingState SWEEP_MOVE_GESTURE=guard SWEEP_MOVE_K=3`): a Shift chord during jump spam turned into a Dash. This is the expected chord, but worth a look.
- **Library status:** the planned pieces are done except the waterfall and moving platforms inside the main matrix (platforms only in `SweepMovePlatformTests`).
- **Never reached:** CoveredJump, TerrainCarried (except shuttle), Stunned, Tumble, Grabbed, WaterJump->Falling chains. Swimming and WaterWallSlide were reached only in the `water` piece.
- Coverage tables are in the matrix output (`== states ==` / `== transitions ==`).

