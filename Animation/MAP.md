# Animation map
Runtime migration notes updated 2026-12-18. See the [procedural clip handoff](../Plans/ANIMATION_CLIP_HANDOFF.md).
Covers: Animation/*.cs, Skeletons/*.json, SkeletonStates/<rig>/*.json, configs/anim_solver_config.json

## What this area is
Render-only skeletal animation. Each frame, a `CharacterAnimator` reads a `CharacterAnimSample` (a read-only snapshot pulled from a `PlayerCharacter`), picks a full-body clip through a move-driver registry, layers action and driver overlays on top, then runs one box-bounded Levenberg-Marquardt solve for the root offset and per-bone corrections, and emits a `SkeletonPose`. Nothing here writes sim state. The only dependency in the other direction is the `AnimTag` enum: it is defined in `CharacterAnimSample.cs:59`, and sim movement states return it from `Character/Movement/Movement.cs:124`. Drawing the pose and skins belongs to `Drawing/` (`SkeletonRenderer`, `AttackGlowSystem.RigRoot`, `CosmeticUpdateSystem`). The rig types `Skeleton`, `SkeletonPose` and `Affine2` also live in `Drawing/`. Authoring tools (`MTile.Probe`, `MTile.Demo`) use the clip-model and scene files listed under "Authoring-only" below.

## Files
Runtime (per-frame path):
- `CharacterAnimator.cs` binds documents, resolves facing and clip changes, orchestrates `UpdateCore`, runs the shared `SolvePose` path and emits the pose. It still hosts the stiffness ramp, hit snap and the turn/flip presentation bridges.
- `FrameInputs.cs` collects visual grants, pins (each with the source that asked for it), swings, layers, solver overrides and terrain. `FreezeGeometry` copies point targets into the existing objective and preserves its row order.
- `VisualSelection.cs` is one tick of arbitration. Behaviours `Propose` a keyed candidate with the resources it claims and buffer its point targets; `FrameInputs.Resolve` admits each candidate whole. Order is mandatory before optional, then priority (`VisualPriority`), then incumbency, then ordinal key, never the order of proposal. An admitted candidate has an activation generation that survives while it stays admitted.
- `GaitClip.cs` owns the cadence clock advance, loop-back, stride cache, planner, self-plants, contact transfer and swing targets for all cadence motions. Its `internal IGaitPhaseFeedback Feedback` is a test-only seam, null in the game: `AdjustObservation` before `GaitTiming.Advance` and `TryReenter` before `Planner.Update`. The swing-feedback experiment in `MTile.Tests/Animation/ClipSlice/` drives it, together with the internal `CharacterAnimator.Gait`, `Problem` and `BaseInfluence(bone)` accessors.
- `GripClip.cs` proposes one or both hands as a unit under a stable key; its pins are written only if selection admits it. `AimClip.cs` resolves the aim pair of the bound gesture, asks for the hands those bones belong to as an optional grant (each arm of a chest-based two-armed aim separately), and freezes the aim targets. `ChargeSupportClip.cs` chooses a support boot and contributes a height row when support is available.
- `ActionLayers.cs` is the compatibility adapter for the gameplay action: action/variant binding and its time, settle tails, the low-priority build pose and its yield rules, the charge-to-stab bridge and the charged-reversal upright. It returns an `ActionBinding` and calls `OverlayStack.Update`.
- `CharacterAnimator.Feedback.cs` exposes point errors, stress, costs and joint bounds at the accepted solution. Point data is lazy and expires on the next update. Every reading carries an `ObservationId` (source, activation generation, target revision, continuity epoch); `GaitRequestId` gives the identity a gait request has now, and `Continues` tells a clip whether a reading it kept is still about the same request.
- `CharacterAnimator.Diagnostics.cs`: test and tuning hooks (`MaxJacobianError` is the FD-vs-analytic oracle, plus `SolveScaleReport`, `CaptureDebug`, and the residual/column breakdown gated by the static `CaptureResidualBreakdown`). `CharacterAnimator.Baseline.cs`: read-only accessors for `MTile.Bench`.
- `CharacterAnimSample.cs`: `ExternalPin`, `SolverSurface`, `AnimTag` (including `Swimming`, `TerrainSurf`, `StairsDown`), the sample struct, and `From(PlayerCharacter, …)`, which builds the sample and runs the ascending/descending stair probes (`AscendingStairRisersAhead`, `DescendingStairStepsAhead`), the ceiling probe and the ground-gap probe.
- `MoveDriver.cs`: `ClipTimeMode`, `ClipChoice`, `AnimHistory` (including `StunnedTime` and `WalkTurnTime`), `IMoveDriver`, the registry `MoveDrivers.CreateDefault`, then one class per driver (`StunnedDriver`, `HitRecoilDriver`, `StairsDriver`, `StairsDownDriver`, `SwimDriver`, `TagClipDriver` including `TerrainSurf`, `HangDriver`, `GroundLocomotionDriver`, `SkidMotion`/`SkidDriver`, `LandingDriver`, `RunStopDriver`, `LaunchClipDriver`, `AirborneDriver`, `CrouchDriver`, `ParkourDriver`). `StunnedDriver` snaps `Hitstun` for the first 0.24s flinch window before looping `Stunned`; `SwimDriver` switches between `SwimTread` and `SwimStroke` with 2D-speed hysteresis; `GroundLocomotionDriver`, `CrouchDriver`, and `StairsDownDriver` layer the `LowRun` (phase-synced low-ceiling tuck) and `WalkPivot` (grounded non-run turn) movement overlays. `AirborneDriver` also picks `LegTuck` (knees up) while `CharacterAnimSample.LegSquash` > 0: terrain inside the dangling legs' column, probed in `From` only while airborne.
- `OverlayStack.cs` keeps the existing foreground and two keyed slots. Each uses `PoseLayer.cs` for time sampling, mask overrides and fading. `ClipSampler` shares keyframe scratch across all serial samples.
- `BoneMask.cs`: `AnimRegion` → bone mask. UpperBody = the "chest" subtree, LowerBody = its complement. `SkeletonComposition.cs`: unions the `ExtraBones` of every loaded clip whose `Skeleton` is this rig into the rig.
- `AnimationSampler.cs`: C1 Catmull-Rom sampling (`SampleSmooth` 147), its exact derivative (`SampleAngularVelocity` 192), and `IsCyclic`/`HasOpenTail`/`SeamMismatch`. `AnimAdditionSampler.cs`: sampling of the per-keyframe Point/Vector additions (`SamplePoint` is the sparse C1 track behind `com`/`body_path`).
- `BodyPath.cs`: the placement contract. It samples the `com` anchor c(t) and computes `RootOffset` = −facingAndScale(c).
- `SolveProblem.cs`: `ActiveContact`, `ISolveConstraint`, the frozen `SolveProblem` (variable layout at 54), and the `PoseEval` scratch. `SolveObjective.cs`: `SolveForward.Run/RootAt`, `SolveObjective.Residuals/Jacobian`, and `PointJacobianColumns` with `Lever`.
- `SolveConstraints.cs`: the eight blocks: PlantedContacts 27, SwingTarget 78, FixedPoint 125, NoPenetration 190, ActionAim 363, ComOffset 436, PosePrior 471, ThetaSmoothness 505.
- `LeastSquaresSolver.cs` (657): delegates 28/35 · FD overload 121 · static knobs 133-182 (`Ftol`, `VectorizeNormalEquations`, `DoubleAccum`, `UseQr`, `JacobiScale`, `ActiveSetBounds`) · `ApplyActiveSet` 189 · `Minimize` (analytic J; null J → FD) 216 (normal equations 275-364, trust loop 366-439) · QR path 486/523/542 · Cholesky 573/624.
- `AnimSolverConfig.cs`: hot-reloaded knobs (static `Current`), `CopyFrom` 177, `Load` 217.
- `GaitTiming.cs`: the timing stage. It owns the locomotion phase advance (`Advance` 107), the settle state machine, and the foot servo (`Observe` 238).
- `ClipStrideTrack.cs`: compiles contact spans into per-foot stances and swings (`TryCompile` 126) and computes the cycle displacement. `StepPlanner.cs`: landing selection and swing paths per foot (`Update` 120, `Rebind` 393). `SupportQuery.cs`: finite tile-top treads for the planner.
- `ClipLoopBack.cs` (`Plan` 41) plus `ClipTransitionGraph.cs`: a cadence clip may jump from its tail to an earlier phase when that pair scores cheaper than its authored seam.
- `TerrainSurfaces.cs`: `Extract` 61 builds body-facing exposed tile and sprout faces around last frame's tips. It runs in the host, before `Update`.
- Clip model: `AnimationDocument.cs` (the document plus `AnimationStore` load/save), `PoseState.cs` (`PoseBoneEntry` Rotation/Stretch, `PoseData.Apply`), `ContactSpan.cs`, `AnimCurve.cs`, `Endpoints.cs` (`NamedPoint`, `EndpointResolver`), `AnimAttachment.cs` (elements and `AttachmentSampling`), `SkeletonStore.cs` (rig JSON ↔ `Skeleton`).

Authoring-only (no game-loop caller): `ClipMotion`, `ClipScene`, `ClipSceneBake`, `ClipArcMap`, `ClipArcs`, `SceneReferences`, `ClipLoopCut`, `MotionProbe`, `PoseIk`. Their callers are `MTile.Probe/Program.cs`, `MTile.Demo/*` and tests.

Data:
- `Skeletons/<rig>.json` = `{Name, Bones[{Name, Parent, Rotation, Length, MinRotation?, MaxRotation?}], Points[{Id, Bone, End, Role, …}]}`.
  - `biped` has 11 bones. Its named points are `support_l`/`support_r` on the `leg_*_lower` End, and `leg_*_lower` carries bounds [0, 3.05].
  - `biped_rabbit` has 17 bones (adds shoulder_*, hip_*, foot_*). Its `support_l`/`support_r` sit on the `foot_*` End, and `leg_*_lower` carries knee bounds [0, 3.05].
  - Parents are resolved by name. An unknown parent makes `Build` throw (`SkeletonStore.cs:132-133`). `Load` catches that and returns null, and `SkeletonExamples.Load` then throws `FileNotFoundException`.
- `SkeletonStates/<rig>/*.json` holds one `AnimationDocument` per file (biped: 64, biped_rabbit: 64). `SkeletonStates/rabbit_derived/` holds only a README, and the game does not load it.
  - The library is authored, not stubs: per rig 61 of 64 clips have more than one keyframe (3 are single-key), up to 17 keys (33 for biped_rabbit `Stairs`); 55 carry a `com` anchor; contact spans are on 8 biped clips (Walk, Run, CrouchWalk, Stairs, Parkour, Mantle, ArcJump, LedgePull) and 9 rabbit clips (+StepUp), all `SelfPlant`.
- The filename is irrelevant; `Type` binds (and `Skeleton` must equal the rig name). Main fields, all defaulted (`Type` "Misc", `Skeleton` "biped", `Duration` 1, `Loop` true, `Region` FullBody): `Keyframes[{Time, Bones[{Bone, Rotation, Stretch?}], Additions[]}]` is the only one that must be non-empty.
- Optional clip-level fields: `Contacts`, `Points`, `ExtraBones`, `Attachments`, `SettleShare`/`SettleClip`, `FlipAt`, `InFront`, `AimFrom`/`AimTo`/`AimTo2`, `OffRegionWeight`, `Motion`, `Scene`, `Arcs`.
- Reserved addition names: `com` (the runtime placement anchor) and `body_path` (the authoring scene path, ignored by runtime placement; `BodyPath.cs:19-23`). The runtime does read `body_path` for pacing: its p(1)−p(0) is `GaitTiming.CycleDisplacement`'s first source (`GaitTiming.cs:88`).
- The live rig is `configs/game_config.json` `AnimationRig` (currently `biped_rabbit`).

## Flow
1. Boot: `Game1.cs:764` loads the rig through `SkeletonExamples.Load`. `Game1.cs:778` runs `AnimationStore.LoadAll(SkeletonStates/<rig>)`; the web build uses the `index.json` manifest at `Game1.cs:769`. `Game1.cs:782` constructs `new CharacterAnimator(rig, SkeletonScale, clips)`. Config is loaded at `Game1.cs:313` (web) or `Game1.cs:362`, with a FileSystemWatcher at 363 (reload at 372).
2. The ctor binds clips. It skips any clip whose `Skeleton` differs from the rig name. If `Type` parses as `AnimClip` (case-insensitive), the clip goes into `_clips`; otherwise it goes into `_actionClips` keyed by the exact `Type`. The first match wins in `AnimationStore` sort order (`Type/Name`, ordinal; `AnimationDocument.cs:291`).
3. Per frame: `Drawing/CosmeticUpdateSystem.cs:98` gates on `config.RunAnimationSolver && simDt > 0`. Line 103 calls `TerrainSurfaces.Extract` with last frame's pose and `DisplayFacing`, and line 107 calls `_animator.Update(CharacterAnimSample.From(player, simDt, …))`. The animator therefore ticks on sim time, not render time.
4. `Update` resolves the displayed facing and passes the resulting sample to `UpdateCore`. The first matching driver selects a placement clip. Settling and contact transfers run before loop-back.
5. `FrameInputs.Begin` reserves placement, support for cadence motions, and any externally pinned hands. Drivers contribute masks, extra blocks and configuration overrides, and propose grips. The compatibility clock for LowRun is the entry phase.
6. `ActionLayers.Update` resolves the action, settle and build requests and has `OverlayStack` bind and sample the layers. The animator resolves per-bone ease. `AimClip` resolves the aim and proposes its hands, `FrameInputs.Resolve` admits grips then aims, and optional charge support follows.
7. `GaitClip.Advance` reads the last stance plans, advances timing and runs the planner at the new phase. `Evaluate` publishes plants and swings. Outside cadence, `Suspend` clears support and the animator handles idle and other clocks.
8. Plants or swings request a cadence solve. Otherwise `TryStaticPose` tests external targets and terrain dormancy. Both paths use `SolvePose` to freeze inputs, apply bounds and minimize once. Frames with no active geometry use closed-form easing.
9. The animator applies corrections to the composed pose and records the angle, stretch and root history. Presentation drivers run afterward. Read `PointObservations` after update for the solver's accepted point positions.
10. Hosts place the rig at `AttackGlowSystem.RigRoot` (`Drawing/AttackGlowSystem.cs:202`): body + `RootOffset(com)` + (`HorizontalOffset`, `VerticalOffset`). Without a `com` anchor, the fallback is the sole line.

## Invariants and traps
- **The render-only boundary is a convention, not compiler-enforced.** Animation is compiled into the same `MTile.Core` assembly as the sim. Sim code references only `AnimTag` from this area; the other mentions in `Character/` are comments. `CharacterAnimSample.From` and `SkidMotion` (`MoveDriver.cs`) only read sim objects (`MovementConfig.Current`, `GroundChecker`, `CeilingChecker`).
- Per-animator state that rollback does not snapshot, and that may differ between peers: `_state`, `_history`, `_thetaEmitted`, `_stretchEmitted`, `_transitionCache`, contacts, planner, and `DisplayFacing`. Statics: `AnimSolverConfig._current`, the `LeastSquaresSolver` knobs (`LeastSquaresSolver.cs:133-182`), `CharacterAnimator.CaptureResidualBreakdown`, and `CharacterAnimSample._wallSurfaceScratch`. The vectorized normal equations change float results by design (`LeastSquaresSolver.cs:291-294`).
- **Binding failure modes.** A missing movement clip throws on the first frame a driver picks it. A missing action clip silently draws no overlay. A clip with zero keyframes is silently dropped at load (`AnimationDocument.cs:282`).
- Plain block placement and painting can request a low-priority layer through `IsLowPriorityBuildAction`. Combat, driver gestures and settle tails take precedence.
- `VariantKey` builds `<Action>.<Variant>`. A moving charge enters the run variant above 25 px/s and keeps it above 21 px/s to avoid chatter.
- Overlay time τ is the action's `AnimationProgress` clamped to [0,1] and scaled by `1−SettleShare`. When the action reports progress < 0, τ is the clip's own normalized `ActionTime` instead. `SettleClip` plays a successor clip whole down the recovery countdown.
- The animator paints layers back to front before applying joint corrections. A pin can bend a bone painted by any layer. Normal ease rates are 25/s in and 8/s out. Low-priority layers use 14/s and 18/s.
- A gesture that loses a hand keeps painting. Only its authority goes: a grip or host pin on a hand removes the aim row for that arm on that tick (`AimClip.Admit`), and a grip that cannot have all its hands or pin rows issues no pin at all. `sample.Pins` is null in gameplay (`CharacterAnimSample.From` never sets it), so host pins are a test and replay input.
- Observation identity is read at different moments: a reading's `Id` is stamped when points are measured after the solve, while `GaitClip.Activation` and the per-foot swing `Serial` change inside the next tick's `Advance`/`Planner.Update`. Compare a kept reading against `GaitRequestId` taken on the tick you intend to use it.
- Phase stays fixed during LM. The solver has two root offsets and one rotation correction per bone.
- Variable layout: x = [δ, d.x, Δθ_0…] (`SolveProblem.cs:54`). d=(d.x, δ) is added on the residual side to tips, in world px, unflipped by facing. The FK never sees it (`SolveConstraints.cs:39-40`), and the host adds it the same way (`AttackGlowSystem.cs:211-212`). Swing rows do include the d columns (`SolveConstraints.cs:90-91`), although `Plans/ANIMATION_ANNOTATIONS.md` §3 says they do not.
- Block order in `_problem.Blocks` is the row order the LM core and FD oracle depend on. Each block's row count must stay constant across one `Minimize`; inactive no-pen rows emit 0 rather than being dropped (`SolveConstraints.cs:186-187`).
- Units: pixel rows are multiplied by `_invCharLen` (1/reach, `CharacterAnimator.cs`). Angle rows are radians. Both are dimensionless, so config tiers compare across row kinds.
- Contact weights are frozen per solve (`SolveConstraints.cs:23-26`). `RefreshContacts` reads the sign of dw/dφ to start a time-based release. A null span weight is a ramp, not 1.0 (`ContactSpan.cs:69`), and `DefaultWeight` is a shared static, so use `EnsureWeight()` before editing.
- Contacts are read only for `CadencePhase` clips. Spans on Clock clips (parkour/mantle/arcjump/ledgepull) are inert at runtime. No runtime code branches on `ContactSpan.Source`, so an `External` span would behave exactly like `SelfPlant`. Only `MTile.Demo` (`DemoGame.Ui.cs`, `DemoGame.cs`) and `MTile.Probe` read or write it, and no clip on disk uses `External`. `EndpointResolver.BoneOf` throws for non-tip points (`Endpoints.cs:87-99`), so editor and draw paths must use `TryResolvePoint`.
- Per-frame config: solve, timing, loop-back, and step-planner reads all route through `_frame.Solver` (`FrameInputs.cs`, `StepPlanner.PlannerInputs.Config`), so driver overrides (`GroundLocomotionDriver` softening `ComWeightY` under a low ceiling, `StairsDriver` tightening `PhaseRateSlew` on 45° stairs) take effect on that frame. A new knob must be added to `CopyFrom` (`AnimSolverConfig.cs:177`), which `AnimSolverOverrideTests` checks.
- Y-down. Bone rotation 0 points along local +X, and negative rotation points up: biped `chest` = −π/2. `BoneTransform.ToAffine` is R·T·S (`Drawing/Affine2.cs:100-106`), so `world[i].Translation` is bone i's far tip, not its joint. "Upward-facing" surfaces test `Normal.Y < -0.7`. Facing mirrors through root scale X = dir·scale.
- `TryBoneOrigin` returns `world[b].Translation`, which is the tip; `MotionFxSystem.WallHand` uses it directly (`Drawing/MotionFxSystem.cs:252-253`).
- Comments that name things that do not exist:
  - `CharacterAnimator.SolveRootAt` (`BodyPath.cs:25`). The function is `SolveForward.RootAt`.
- Comments that contradict the code:
  - `CharacterAnimSample.Dt` says "render delta" (`CharacterAnimSample.cs:77`), but the host passes simDt.
  - The `LeastSquaresSolver` header describes finite-difference Jacobians, but the animator always passes an analytic one.
  - `ClipStrideTrack`'s header describes per-keyframe labels, but stances come from spans (`ClipStrideTrack.cs:173-193`).
  - The `FixedPointConstraint` header (`SolveConstraints.cs:120`) shows the X row without d.x, but the code adds d.x.
- `AnimationSampler.IsCyclic` is cached on the doc (`CyclicCache`). The open-tail loop rule applies only to Walk/WalkBack/Run/Idle/CrouchWalk Types (`AnimationSampler.cs:256-259`).

## Where to change X
- Which clip a movement state plays: `MoveDrivers.CreateDefault` order and the driver classes (`MoveDriver.cs`). A new state also needs an `AnimTag` value (`CharacterAnimSample.cs:59`) and a `MovementState.AnimationTag` override.
- Add an `AnimClip`: extend the enum and author a clip with that `Type` in every rig dir.
- Action overlay timing, settle, variants: `ActionLayers.TryActionOverlay`/`ResolveSettle` (`ActionLayers.cs`), plus the clip fields `SettleShare`/`SettleClip`.
- Who gets a hand or a point target: propose a candidate through `FrameInputs.Selection` before `FrameInputs.Resolve` (see `GripClip.Propose`, `AimClip.Propose`). Do not write `FrameInputs.Pins` from a clip directly; that bypasses arbitration and tags the pin as the host's.
- Overlay blending or region masks: `PoseLayer.cs`, `OverlayStack.cs`, `BoneMask.cs`, and the clip fields `Region`/`OffRegionWeight`.
- For new rows, implement `ISolveConstraint` and register it in `FrameInputs.Geometry` or `Priors`, or use `FrameInputs.Constraints` for optional contributions. Check row capacity and analytic Jacobians.
- Weights, limits, planner and timing knobs: `configs/anim_solver_config.json`, with the matching property and `CopyFrom` in `AnimSolverConfig.cs`.
- Phase pacing and stopping: `GaitTiming.Advance`. Foot landing choice: `StepPlanner`/`SupportQuery`.
- Terrain no-pen sourcing: `TerrainSurfaces.Extract`. Potential shape: `NoPenetrationConstraint.Potential` (`SolveConstraints.cs:218`).
- Sample fields from the sim: `CharacterAnimSample` plus `From`.
- Clip file format: the `AnimationDocument` properties plus the `AnimationStore` options (`AnimationDocument.cs:193`).

## Tests
`MTile.Tests/Animation/` (most classes are in namespace `MTile.Tests`). `scripts/test-group.py animation` matches the terms Anim/Pose/Skeleton/BoneMask/CharacterAnimator/MotionProbe/ParkourGrip/TerrainNoPen/NoPenetration/Attachment/Smoothing/SlashCombo/…, which covers e.g. `AnimSolverTests`, `AnimSolverOverrideTests`, `AnimGaitTimingTests`, `AnimStepPlannerTests`, `AnimLoopBackTests`, `AnimContactSpanTests`, `CharacterAnimatorTests`, `PoseIkTests`, `NoPenetrationSolverTests`, `TerrainNoPen*Tests`, `StairAnimationTests`. Classes in that directory that the `animation` group misses, and the group that does run them:
- combat: `ActionAimSolverTests`, `ActionOverlayTests`, `ClipBindingTests`, `SeamGuardTests`
- physics: `FixedPointSolverTests`, `QrStepTests`
- movement: `LandingContinuityTests`, `PhaseAccelTests`, `PreRunAirborneTests`
- terrain: `DenseTerrainScrubTests`, `OpenTailLoopTests`, `SeamGuardTests`
- simcore: `TraceExportTests`

Terms match the full FQN including the method name, so a few methods in these classes also run under `animation`, e.g. `ClipBindingTests.EveryAnimClip_HasAnAuthoredFile` and `OpenTailLoopTests.PoseIsContinuousAcrossSeam`.

`ClipSlice/` (`AnimClipSliceTests`, namespace `MTile.Tests.ClipSlice`) runs the swing-feedback experiment on production animators through `GaitClip.Feedback`. It is the only user of that seam; its README has the forced-swing results.

For any change to binding or the solver, run `animation combat physics movement`.
