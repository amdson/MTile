# Physics sweep findings (PH-n)

Scope: `Physics/` (`PhysicsWorld` sweep and push-out, `Collision`, `Polygon`, `Launch`,
`ImpactSpringField`, `FluidForces`), `MovingRectangle` platforms, player crush billing.
Method: a bare-physics rig (`MTile.Tests/Sweep/SweepPhysRig.cs`) that steps a player-shaped body
through the real `LaunchSystem.StepSwept → PhysicsWorld.StepSwept` at `FixedDt` with gravity
(0, 600), plus real `Simulation` runs where the movement layer matters. All tests are in
`MTile.Tests/Sweep/SweepPhys*.cs`. Run:
`dotnet test MTile.Tests/MTile.Tests.csproj --no-build --filter "FullyQualifiedName~SweepPhys&FullyQualifiedName!~Zzz"`
(about 80 s; `SweepPhys_PushOutMap` takes about 40 s of that).

Tuning: code defaults unless stated. The two whole-sim repros (PH-2 sim, PH-6) run under both
code-default and shipped configs (`[InlineData(true)]` loads them via
`ZzzRosterEval.LoadShippedConfigs` and restores afterwards); both fail the same way under both.

Overlap tolerance used throughout: a body "overlaps" when SAT depth against any solid shape is
> 0.01 px (the solver backs every contact off by `PhysicsWorld.Epsilon` = 0.5 px, so resting
overlap should be exactly 0, and it is in every clean case measured).

## Summary

| ID | Title | Class | Severity | Repro |
|---|---|---|---|---|
| PH-1 | Edge-touching tiles are included on the right/bottom, excluded on the left/top: contact pruning is not mirror-symmetric, and a body hangs in a 1-wide shaft on a contact it no longer touches | bug | medium | `SweepPhysRepro_PH1_TileQueryEdgeInclusionIsOneSided`, `SweepPhysRepro_PH1_ShaftFallHangsInMirrorOnly`, `SweepPhys_MirrorSymmetry_RandomTerrain` |
| PH-2 | A straight drop onto a flat floor exactly on a tile seam meets a bevel normal: kicked sideways, crush under-billed | bug | low (needs exact seam alignment) | `SweepPhysRepro_PH2_StraightDropOnTileSeamDeflectsSideways`, `SweepPhysRepro_PH2_FallOntoSeamKicksPlayerSideways` |
| PH-3 | A committed tile in the head row of a standing body entombs it permanently with free space 10.75 px to each side | bug (known class FZ-2/FZ-7, new minimal geometry) | medium | `SweepPhysRepro_PH3_TileCommittedAboveHeadEntombsStandingBody` |
| PH-4 | Push-out map: greedy deepest-first ejection overshoots, exits through the far side of slabs, and wedges | bug (finding-with-data; extends FZ-2) | medium | `SweepPhys_PushOutMap` (data), `SweepPhysRepro_PH4_ShallowEmbedInSlabExitsThroughTheBottom` |
| PH-5 | A moving platform carries a resting body through a committed ceiling, with no crush | bug | low–medium | `SweepPhysRepro_PH5_PlatformCarriesBodyThroughCeiling` |
| PH-6 | A fast fall into a 1-tile puddle bills crush damage (up to ~1 HP), against FluidForces' own comments | bug (code vs comment) | medium | `SweepPhysRepro_PH6_FastFallIntoOneTilePuddleBillsCrush` |
| PH-7 | Landing crush is non-monotonic in fall height (frame phase and seam ties decide it) | emergent | low | `SweepPhysCrushProbe2.Probe_FallHeightCurve` (probe) |
| PH-8 | Player body polygon is not exactly mirror-symmetric, and the sim uses `MathF` transcendentals widely | numerics (informational) | info | `SweepPhysMirrorTraceProbe` output; grep |
| PH-9 | `Simulation._elapsed` float clock drifts and quantises in long sessions | emergent (informational) | info | `SweepPhysClockProbe.Probe_FloatClockQuantisation` |

## Findings

### PH-1: one-sided edge inclusion breaks contact pruning symmetry; body hangs in a shaft

- **Class / severity:** bug; medium. Mirror symmetry is a universal invariant (brief (a)), and
  the bad orientation leaves a body hanging in mid-air for good.
- **Repros:**
  - `SweepPhysRepro_PH1_TileQueryEdgeInclusionIsOneSided`: two tiles mirrored about x = 0,
    (-3,7) spanning x ∈ [-33,-22] and (2,7) spanning [22,33]. `WorldQuery.SolidShapesInRect`
    over x ∈ [-22,-11] returns nothing; over the mirror rect [11,22] it returns (2,7).
  - `SweepPhysRepro_PH1_ShaftFallHangsInMirrorOnly`: a bare body falls into a 1-tile shaft
    whose near wall is 1 tile lower than the far wall, drifting toward the far wall. Terrain (A):
    ```
      6 .....X...
      7 ...X.X...      body enters column -2 from above, vx = +10
      8 ...X.X...
    ```
    A (lip on the left) falls to the bottom (y 322.3). B (mirror image, lip on the right) stops
    at y 75.12 with v = 0 and stays there for 300 frames. Trace: identical to f19, at f20 A has 0
    contacts and B has 1, at f22 B is at rest with 2 contacts.
  - `SweepPhys_MirrorSymmetry_RandomTerrain` (150 seeded random terrains × 180 frames): 10–11
    runs break mirror symmetry by > 0.05 px (worst 2.47 px); seed 13 traced to exactly this
    case. The others were not traced one by one; some may be PH-2's tie-break instead.
  - Table probe `SweepPhysShaftProbe.Probe_ShaftStallTable` (320 drops): 49 mirror-asymmetric
    outcomes, all with B worse.
- **Cause (traced):** `TileQuery.SolidTileEnumerator` (`World/TileQuery.cs:100-103`) takes
  tiles `floor(left/T) .. floor(right/T)`, so a rect is effectively [left, right] on the right
  edge and (left, right] on the left. `PhysicsWorld.TryFindContactSurface`
  (`Physics/PhysicsWorld.cs:911-920`) builds its broad-phase strip from `Polygon.GetBounds`,
  which rounds out to whole pixels (`Physics/Polygon.cs:177-185`). On the 11 px grid that
  routinely puts a strip edge exactly on a tile edge (here -22/-11 and 11/22). In B the lip tile
  is in the strip, the 2 px nudge along the bevel normal (0.69,-0.72) overlaps it, and the
  contact (with floor friction 2250, since the bevel's normal.Y = -0.724 < -0.7) survives. The
  pre-step constraint loop (`PhysicsWorld.cs:258-286`) then zeroes the downward velocity and
  friction pins the body every frame. In A the same tile is outside the strip, the contact is
  pruned, the body falls. The body in B is not touching the lip: its left face is 0.42 px clear.
- **Player version:** `SweepPhysPlayerShaftProbe` (real `Simulation`, neutral input) shows 24/96
  mirror-asymmetric trajectories in the same shaft (up to ~1 px, and different final standing
  spots on the lip), but no player hang: the movement layer recovers.
- **Refutation tried:** exact ties excluded (the drop x values are off-grid); the asymmetry is
  in the tile query, independent of the body polygon (PH-8 is far too small to move a strip by
  a whole tile). Not in BACKLOG; BACKLOG 5.2 (distance heuristic) is a different item.
- **Confidence:** high.

### PH-2: a straight drop onto a seam meets a bevel normal

- **Class / severity:** bug; low. Needs the body's bottom vertex within ~5e-6 px of a tile seam.
- **Repros:**
  - `SweepPhysRepro_PH2_StraightDropOnTileSeamDeflectsSideways`: bare body at x = 55 (seam
    between tiles 4 and 5) falling at 200–700 px/s onto a flat floor, no gravity. 117 of 200
    drops come off moving sideways, e.g. v (0,200) → (-72.7, 69.3) with one contact
    n = (-0.690,-0.724). At x ± 1e-5 px: 0 of 200.
  - `SweepPhysRepro_PH2_FallOntoSeamKicksPlayerSideways`: real sim, player at x = 0 dropped
    400 px onto a flat Hardened floor, neutral input. Frame 83: v (0, 514.9) → (-166.4, -23.4),
    contact n (-0.690,-0.724), crush 376.3: below `CrushImpulseThreshold` (400), so no damage,
    though the stop was from 515 px/s. It ends 15 px to the left. A 390 px drop bills 0.23 HP.
- **Cause (traced):** in the swept loop `if (!swept.Hit || swept.T > minT) continue;`
  (`PhysicsWorld.cs:440`) lets a later shape win an exact tie on T. For the right-hand tile, the
  vertex-on-corner contact ties several SAT axes, and `TestSweptAxesLocal` keeps the first
  with `t0 > tFirst` (`Collision.cs:163`), which is the body's bevel axis. The discrete
  push-out breaks ties the other way (`hit.Depth > bestDepth`, `PhysicsWorld.cs:37`, first wins),
  so the two code paths also disagree with each other.
- **Reachability:** stage spawns are often on seams (x = 0, `6*TileSize`, `-10*TileSize`, …;
  `Stage.cs`), but a 14–60 px spawn drop does not reach the tile (the fold hover takes the
  landing; `SweepPhysSpawnSeamProbe` found no nudge). Reaching it needs a hard landing at an
  exactly aligned x, such as a vertical drop from a seam-aligned spawn.
- **Confidence:** high (mechanism); low frequency in play.

### PH-3: a committed tile above the head entombs a standing body

- **Class / severity:** bug in the FZ-2/FZ-7 class; medium (this is the minimal geometry behind
  FZ-7's "entombed by its own build mass").
- **Repro:** `SweepPhysRepro_PH3_TileCommittedAboveHeadEntombsStandingBody`. The body stands at
  (5.5, -7.7) on a flat floor, and tile (0,-2) is set solid:
  ```
   -2 ...#...
   -1 ...@...
    0 XXXXXXX
  ```
  Depth 8.70 px, and after 600 steps still 8.70 px at the same spot with v = 0. Free space is
  10.75 px to the left and to the right. `SweepPhysPlaceOnBodyProbe` maps the 9 cells
  around the body: the head-row cell straight above is the one that entombs; the others eject
  sideways cleanly.
- **Cause:** `ResolveChunkCollisions` (`PhysicsWorld.cs:14-113`) resolves only the deepest
  overlap per iteration. The new tile's MTV is straight down (8.7 px, less than the 10.08 px
  needed to slide clear sideways), which drives the body into the floor; the floor pushes it
  back up; 12 iterations later it gives up, and `CrushOverlappingSprouts` deliberately spares
  committed tiles (`:107-111`). The comment calls this the wedge case, "two or more surfaces
  whose push-out directions disagree". Here the free space is one body-width to the side,
  so it is not a real wedge.
- **Grounding:** no sustained burial in solid tiles (brief (a)).
- **Refutation:** the instant commit stands in for a build landing on someone; FZ-7 shows the
  in-game path (build mass committing onto a crouching player) exists. Not separately reported
  in BACKLOG.
- **Confidence:** high.

### PH-4: the push-out map (finding-with-data)

`SweepPhys_PushOutMap`: a body embedded on a 2.61 px grid (off-tile-centre, so no exact ties) in
five shapes, then 1 step and 600 steps under gravity, no input. Each sample is compared with
the nearest free position (brute-force search, 0.5 px resolution, radius 30 px) and with its
mirror image.

| shape | samples | buried after 1 step | buried after 600 | ejected > nearest free + 1 px | freed on the far side from the nearest free spot | mirror-asymmetric |
|---|---|---|---|---|---|---|
| single 2-wide block | 151 | 15 | 0 | 42 (worst +9.10 px) | 22 | 0 |
| floor slab (4 rows) | 306 | 210 | 60 | 30 (worst +7.60) | 84 | 0 |
| 1-thick wall pair | 251 | 15 | 0 | 19 (worst +12.33) | 17 | 0 |
| inside corners | 342 | 137 | 20 | 54 (worst +8.35) | 107 | 0 |
| 1-wide shaft | 377 | 136 | 44 | 46 (worst +9.06) | 86 | 0 |
| **total** | **1427** | **513** | **124** | **191** | **316** | **0** |

What the map shows:
- **It always terminates** (no oscillation once wedged): buried bodies come to rest with v = 0 at
  a fixed depth, usually 10.08 px (fully inside one tile column). That is FZ-2's wedge.
- **It overshoots:** 13% of samples move more than 1 px past the nearest free spot. Example:
  (50.52, 37.11) under a 2-wide block. Nearest free is 11.5 px straight up; the body is walked
  20.6 px sideways along the block, then falls 21 px to the floor. Cause: one deepest overlap
  per iteration, so the body chains from tile to tile.
- **It exits on the far side:** 316 samples end on the opposite side from their nearest free
  spot by more than a tile, many by pushing all the way through a 4-row slab.
  `SweepPhysRepro_PH4_ShallowEmbedInSlabExitsThroughTheBottom`: a body whose bottom is 11, 13 or
  14 px into the top of a 4-row slab, with free space 11.5–14.5 px straight up, comes out of the
  bottom (y 432 on the floor 36 rows down) at three x offsets (9 cases). The same body 1–10 px
  in, or 12 px in, comes out on top. FZ-2 describes sinking from a deep start; this is a shallow
  start (about a tile).
- **It is mirror-symmetric** once exact ties are avoided. A first pass on a T/4 grid hit
  tile centres and showed ties breaking to one side, which is expected and not reported.
- **Placing a tile onto a body:** see PH-3.
- **Grounding:** no sustained burial (a); solid tiles stop bodies (the FZ-2 argument). Ejecting
  further than the nearest free space is reported as data, since nothing documents it.
- **Confidence:** high (deterministic).

### PH-5: a moving platform carries a body through a committed ceiling

- **Class / severity:** bug; low–medium. `start` (the stage registry's fallback) has a vertical
  bobber and a ferris wheel whose paths are fixed; a player can build tiles into those paths.
- **Repro:** `SweepPhysRepro_PH5_PlatformCarriesBodyThroughCeiling`. A 66×11 `MovingRectangle`
  rises at 120 px/s under a 1-tile ceiling (y ∈ [-110,-99]) with a body resting on it. At f60
  the body is buried 10.08 px in the ceiling, and it stays buried for 12 frames. It then emerges
  on top of the ceiling and rides on up (ends at y -210.7, top at -222.7). Max `LastCrushImpulse`
  is 143 (the threshold is 400), so no crush. `Probe_PlatformSqueezesBodyIntoCeiling`: at 30 px/s
  the same happens (crush 50); at 400 px/s the body is squeezed off the platform's edge
  instead.
- **Cause:** with the gap smaller than the body, the discrete push-out alternates between
  platform and ceiling and gives up (`PhysicsWorld.cs:100-113`). The only escape hatch,
  `CrushOverlappingSprouts`, handles sprouts only; `SolidShapeSource.External` shapes keep
  pushing. Nothing bills it: `LastCrushMovingSurface` is set, but the impulse never crosses 400
  because the platform's push is a slow per-frame carry.
- **Grounding:** solid tiles stop bodies, and no sustained burial (a). The documented intent at
  `PhysicsWorld.cs:107-111` is that committed tiles are not chewed through, and
  CODEBASE_OVERVIEW says a moving surface's crush stuns as "terrain attacking you". Here the
  committed tiles are passed through with no crush at all.
- **Refutation:** platforms themselves ignore tiles by design (they are scripted). The finding
  is about the BODY passing through. Not in BACKLOG (5.7 is tangential carry).
- **Confidence:** high in bare physics. Not reproduced with a player on the `start` stage
  (see "could not verify").

### PH-6: fast fall into a 1-tile puddle bills crush damage

- **Class / severity:** bug (code contradicts its own comments, brief (b)); medium. Falls of
  650–900 px/s are normal: player terminal speed is ~913 px/s.
- **Grounding:** `Physics/FluidForces.cs:129-131`: "brake its downward velocity before StepSwept
  so even a 1-tile puddle breaks the fall instead of letting it tunnel to the bed".
  `:166-167`: "so landing on a shallow pool bed never bills crush damage".
- **Repro:** `SweepPhysRepro_PH6_FastFallIntoOneTilePuddleBillsCrush` (code-default and shipped
  configs). One row of water on a stone bed; the player falls at 800 px/s. At f4 the bottom goes
  627.3 → 636.5 (water is y ∈ [627,638]), vy 806 → -283, crush 807.8; the next frame bills
  1.020 HP. `Probe_FastFallIntoShallowPuddle_CrushBilled`: 9 of 48 (speed × phase) drops into a
  1-deep puddle bill 0.68–1.02 HP; 0 of 48 into a 2-deep puddle.
- **Cause (traced):** the lookahead tests a single point, `HasFluidAt(Position.X, Bounds.Bottom
  + vy·dt)` (`FluidForces.cs:137-139`). At 800 px/s the body moves 13.4 px per frame, more than
  the 11 px puddle, so the predicted bottom lands in the bed tile, sees no fluid, and nothing
  brakes. When the body has just barely entered the water (submersion 0.0016), the in-water
  cushion runs but scales by submersion and caps only at ≥ 0.25 (`:168-173`), so it does
  nothing. The sweep then hits the bed at full speed.
- **Confidence:** high.

### PH-7: landing crush is non-monotonic in fall height (emergent)

`SweepPhysCrushProbe2.Probe_FallHeightCurve` (real sim, x = 0, Hardened floor, neutral input),
damage per fall height: 240 px → 0.043, **250 px → 0** (crush 306), 260 px → 0.037, …,
390 px → 0.232, **400 px → 0** (crush 376), 410 px → 0.266. Max speed before contact rises
monotonically (411 → 417 → 428, …). At 250 and 400 the first contact is the PH-2 bevel tie; at
other heights crush still varies ±50 px/s around the approach speed, depending on how much of
the stop the fold hover's soft contact takes in the frame before the tile contact. Off a seam
the curve is smoother; not measured exhaustively. Probably unintended: crush is meant to scale
with how hard you land. It is a design question whether the hover's share should count.
Thresholds were read at test time (`CrushImpulseThreshold` = 400 via reflection).

### PH-8: numerics (informational)

- `PlayerCharacter.CreateBodyPolygon` builds the hex with `MathF.Cos/Sin` (`Polygon.cs:82`),
  so it is not exactly mirror-symmetric: top and bottom vertices sit at x = -2.544e-7, and the
  left bevels at -5.040268 / -5.040269 against +5.040268. Too small to matter on its own, but it
  is one more tie-breaker toward the left in PH-2-style exact ties.
- Transcendental `MathF` calls in sim code (desktop and browser peers never cross-play, so this
  is informational): 212 call sites. Heaviest: `StormcallerEnemy` 31, `DiveBirdEnemy` 26,
  `HeavyActions` 16, `SpearmanEnemy` 9, `QuillbackEnemy` 9, `SlashActions` 8, `Polygon` 7 (body
  shape and rotated SAT), `TntExplosive` 7, `PullPointEntity` 7, `HopshotEnemy` 7,
  `ZeusEnemy` 6, `IslandStage` 5, `Stage.cs` 4 (`start`'s platform tickers: `MathF.Sin/Cos` of
  the accumulated clock), `ImpactSpringField` 1 (`Log2`, crater intensity).
- Float `==`: `shape.Velocity == Vector2.Zero` (`PhysicsWorld.cs:365,939`) and
  `wall.SurfaceVelocity == Vector2.Zero` (`:346,355`) classify static against moving
  surfaces. Tiles are exactly zero, so these are correct today. A sprout volume or platform
  moving at exactly zero speed would be treated as static.
- Zero-vector normalisation: none reachable. `Normalize(bestMtv)` runs only when depth > 0,
  `PrevNormalDv` is guarded by a length check, and `LaunchSystem.PostStep` divides by `|Vel|`
  only when `Active`.
- Iteration caps: the discrete push-out (12) gives up silently by design (PH-3/4/5 are its
  visible residue). The swept loop's 4-bounce cap is backstopped by `ClipToFirstContact`. In
  1000+ random flights at up to 12 000 px/s, no step ended overlapping (below).

### PH-9: the sim clock drifts and quantises in long sessions (emergent, informational)

`Simulation._elapsed += dt` (`Simulation.cs:682`) is a float and feeds the stage tickers.
`Probe_FloatClockQuantisation`: after 30 min the clock is off by +2.4 s, after 4 h by -45 s, and
after 12 h by +95 s. Each frame's step is quantised to 0.9375 × dt after 12 h. `start`'s platforms
are pure functions of this clock and derive their reported velocity from the per-frame position
delta, so their motion slows and steps in long sessions. It is deterministic across peers.

## Checked and clean (regression coverage, green)

- **Tunnelling:** none through a 1-tile wall (right/left/down/up) or a 1-thick diagonal
  corner-touching staircase, at any speed from 100 to 100 000 px/s and 8 sub-pixel offsets
  (`Probe_TunnelThroughOneTileWall`). Fastest things in the game: player fall terminal ~913,
  `GrabOuterMaxSpeed` 1200, launches ≤ 800; unculled falling entities reach 15 500 (FZ-8).
- **Residual overlap after a step:** 0 over 600 random flights in random terrain at up to
  1500 px/s with and without the Impact profile, and at up to 12 000 px/s
  (`SweepPhys_NoResidualOverlap_RandomFlight`).
- **Energy:** no step increases |v| beyond |g|·dt, with or without bounce restitution (400
  seeded runs, `SweepPhys_NoEnergyGainAtContacts`).
- **Resting contact:** 10 000 frames on a flat floor at 6 x offsets (including exact seams):
  zero drift, zero jitter, zero overlap (`Probe_RestingOnFloor10k`).
- **Sliding:** frictionless slides along floor/ceiling/both walls at 10–900 px/s and 3
  sub-pixel offsets: no velocity change and no normal drift at tile joins
  (`Probe_SlideAlongFlatSurfaces`).
- **Translation invariance:** whole-tile shifts (16,0), (-37,-53), (5,16) across chunk seams and
  into negative coordinates: worst 0.003 px over 450 runs (`SweepPhys_TranslationInvariance_*`).
- **Order independence:** two non-interacting bodies (with Impact/tile damage) give
  bit-identical results in either order (`SweepPhys_OrderIndependence_NonInteractingBodies`).
- **Platform reversal:** a body on a sinusoidal platform (peak accel 540 < g) stays within
  0.03–3.5 px of it for 10 s. Driven sideways into a wall, it is stopped cleanly.
- **Wall slams in the sim:** crush equals the approach speed in all 15 Hardened wall/angle cases (less on stone, where broken rock cushions),
  and bills only above 400 (`Probe_FallHeights_And_WallSlams`).

## Not covered

- Body-vs-body: `PhysicsWorld` has no body-body contact; players pass through each other
  (CS-8 covers the combat side). Two players squeezed between walls therefore does not exist
  as a physics case.
- Stacked bodies on a platform (same reason), force fields (`ForceFieldWorld`), `ZLayerForces`,
  and buoyancy limit cycles for Standard bodies: not probed.
- `ImpactSpringField` crater shapes and symmetry under tile breakage. The order-independence
  and mirror tests ran with the Impact profile, but random terrain rarely breaks at those speeds.
- Launch decay and bounce reconciliation (`LaunchSystem`) beyond what the random flights
  exercise. `PhysicsLaunchTests` already gates it.
- Growing sprouts and the wave-pin probe (`ProbeWavePin`).

## Could not verify

- **PH-5 in the real game:** not reproduced with a player on `start`'s bobber under a player-built
  ceiling. The movement layer's fold hover may keep the body clear of the platform.
- **Unconfirmed (code reading only):** in `PlayerCharacter.Update` the sprout-crush bill is an
  `else if` behind `(crushBills && offCooldown) || slamStuns` (`Character/PlayerCharacter.cs:846-874`).
  On a frame where a stun-only slam fires (impulse 200–400 while launched) and physics also
  destroyed a sprout, the sprout's 0.5 HP is dropped, not deferred: `SproutCrushCount` resets
  at the next `StepSwept`. Not reproduced.
- Whether the other 9–10 asymmetric seeds of `SweepPhys_MirrorSymmetry_RandomTerrain` are all
  PH-1, or some are PH-2 ties: only seed 13 was traced.
