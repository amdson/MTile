# Procedural clip migration handoff

Updated 2026-12-18. Start with the [runtime map](../Animation/MAP.md) and
[design](ANIMATION_PROCEDURAL_CLIPS.md). This is an incremental migration on
top of c3833b8 with local changes. The game runs one animator. The swing-feedback
[experiment](../MTile.Tests/Animation/ClipSlice/README.md) remains test-only and
runs on the production animator through a null-by-default hook.

## What is live

- [FrameInputs](../Animation/FrameInputs.cs) collects per-tick grants, pins,
  surfaces, swing targets, layer requests and extra rows. The solver config is
  copied before selection so driver overrides survive collection. Plants are
  held across ticks by the support owner and copied when geometry freezes.
- [CharacterAnimator](../Animation/CharacterAnimator.cs) keeps selection, action
  timing, aim, prior weights and emission. Both entry paths use `SolvePose`.
  External-only frames retain the dormancy check and static vectorization
  setting. Each solve varies two root offsets and one angle per bone.
- [GaitClip](../Animation/GaitClip.cs) runs every cadence document, including
  Walk, WalkBack, Run, CrouchWalk and stairs. One instance per character
  preserves timing, the planner and transferable plants. Loop-back happens
  before followers read entry time. Travel then advances the gait, and the
  planner chooses support at that new phase. The support pose callback returns
  shared scratch. Consume it immediately.
- [PoseLayer](../Animation/PoseLayer.cs) handles sampling, fades and painting.
  `OverlayRequest.Mask` can override the document's named mask without mutating
  the asset. Off-region weights still apply. All layers and the base share
  keyframe scratch. [OverlayStack](../Animation/OverlayStack.cs) retains the
  existing foreground and two keyed slots for compatibility.
- [Feedback](../Animation/CharacterAnimator.Feedback.cs) exposes solved point
  and joint measurements on demand. The first point read re-evaluates forward
  kinematics at the accepted solution, since the last trial may have been
  rejected. No second optimization runs. Read after `Update` and copy individual
  values before the next tick. These are solver coordinates before driven
  presentation bones. No controller uses this new signal yet.

## Examples to extend

**A hand constraint.** [GripClip](../Animation/GripClip.cs) is bound once to
the composed skeleton. In [MoveDriver](../Animation/MoveDriver.cs), Hang uses
both available hands and ArcJump uses the left hand for progress 0.45–0.85.
A host pin takes priority. If a requested hand is busy or the pin budget is
too small, the entire grip is declined. This intentionally changes conflicting
inputs that previously stacked targets or admitted only part of a grip. Missing
bones are excluded at bind time. Grip authority expires each tick even if the
associated pose keeps fading.

**An optional contribution.** [ChargeSupportClip](../Animation/ChargeSupportClip.cs)
scores available treads against the composed reference and keeps its boot
choice stable. A cadence clip already owns foot support. In that case the
charge can still paint its pose while the gait keeps its plants. A stationary
charge acquires support only after finding a usable tread.

**An observer.** For a point request with tip error `e = realized - requested`
and normalized squared row scale `w`, the cost is `w * dot(e,e)` and the stress
vector is `w * e`. It points toward a local reduction in cost if the requested
target moves along it. It cannot identify the cause of a miss. Joint bounds
can reveal a costly pose even when a plant holds. See the
[runtime tests](../MTile.Tests/Animation/AnimClipRuntimeTests.cs) for a
comparison against actual objective rows.

## Done since the first handoff

Branch `anim-clips-step4`, on top of the baseline commit 2770338.

- **Explicit candidates (old item 1).** [VisualSelection](../Animation/VisualSelection.cs)
  admits keyed candidates as a unit: mandatory claims before optional grants, then
  priority, incumbency and ordinal key. Grips buffer their pins and issue them only
  when admitted. [AimClip](../Animation/AimClip.cs) asks for the hands its aim bones
  belong to as an optional grant, one arm at a time for a chest-based two-armed aim.
  **Behaviour change:** a hand held by a grip or host pin is no longer also aimed on
  that tick. The gesture's pose still paints and the aim returns when the hand is free.
  In gameplay this is reachable with Guard, BlockGrab, Grab hold and TNT during an
  ArcJump grab window, and with air attacks that aim while hanging.
- **Compatibility adapters (old item 2, partly).** [ActionLayers](../Animation/ActionLayers.cs)
  holds action and variant binding, settle tails, the build pose and its yield rules,
  the stab bridge and the charged-reversal upright. Code was moved, not changed.
- **Observation identity (old item 3).** Every point reading carries an
  `ObservationId` of source, activation generation, target revision and continuity
  epoch. See [Feedback](../Animation/CharacterAnimator.Feedback.cs). The swing-feedback
  experiment is its first consumer and drops a pending reading across a Walk to Run
  handoff, a teleport, a long frame and a jump. A replan meeting a pending reading
  could not be provoked, because the hook consumes the reading before that tick's
  planner update; that case is tested with a relabelled reading only.
- **Duplicate test runtime retired (old item 4).** The swing-feedback experiment runs
  on the production animator through `GaitClip.Feedback`, with an identical
  forced-swing table.
- **Golden traces.** [AnimGoldenTraceTests](../MTile.Tests/Animation/AnimGoldenTraceTests.cs)
  compares 8 scripted scenarios on both rigs, per bone per tick, exactly. Regenerate
  with `MTILE_UPDATE_TRACES=1` only for an intended change, and on the machine that
  will run the comparison. Clip or solver-config edits also require regeneration.

## What to do next

1. Give the action layer itself a candidate. Today only its aim bids. Slashes author
   no aim, so a slash still paints over a gripped arm and the pin bends it: in the
   `hang_attack` trace a slash while hanging shows up mostly as a 10 px lift of the
   whole rig. Deciding that needs per-clip hand usage. Attachment bones give the
   weapon hand for the slashes, but DashSlash and the three Charge clips author a
   `Bone` key that `AnimAttachment` ignores, and the two-fisted gestures (AirHammer,
   Burst, Pulse, Grab start and throw) author nothing. An explicit `Hands` field on
   the document is the likely answer.
2. Placement is still the first matching driver. Proposing each matching driver with
   `BodyPlacement` (plus `FootSupportPlan` for cadence) would let a traversal that
   needs both hands fail as a unit and fall through to the next placement. It needs
   selection to resolve in two stages, because the winner's `Contribute` proposes grips.
3. Finish the layer side of old item 2. `OverlayStack` still has a foreground slot and
   two keyed slots, and the coordinator still reads `ActionBound`/`ActionRegion` for
   the stiffness ramp. Preserve this when generalizing: while the foreground fades,
   the fast set falls back to UpperBody even for a FullBody attack. A fading
   low-priority build pose in slot 1 can paint over a driver overlay in slot 2.
4. Publishing clocks before sampling followers is still an explicit behaviour change.
   `driver.Contribute` also sets solver overrides that `GaitClip.Advance` reads on the
   same tick, so that part must stay ahead of the advance. Switching LowRun to
   current phase moved bone tips up to 1.25 px in the prototype.
5. Keep continuous swing adaptation and penalized resets experimental. A late reset in
   the rabbit fixture raised peak plant miss from 1.80 to 5.88 px. Validate on real
   steps before enabling either.

## Verification

Run the focused tests from the repository root.

```sh
dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter 'FullyQualifiedName~AnimClipRuntimeTests|FullyQualifiedName~AnimChargePoseAndCueTests|FullyQualifiedName~ParkourGrip|FullyQualifiedName~HangGrip|FullyQualifiedName~ClipSlice|FullyQualifiedName~AnimSolverTests|FullyQualifiedName~AnimPhaseServoTests|FullyQualifiedName~AnimPlannedGaitTests|FullyQualifiedName~AnimContactTransferTests|FullyQualifiedName~AnimSwingSolverTests|FullyQualifiedName~BuildAnimationTests|FullyQualifiedName~ActionOverlayTests'
```

The focused tests pass. Add `FullyQualifiedName~AnimVisualSelectionTests` and
`FullyQualifiedName~AnimGoldenTraceTests` for selection, observation identity and
the per-bone traces. The slice's 2,520-tick parity comparison was retired with the
duplicate runtime; the golden traces replace it.

For a directory-wide check, the following filter selects tests by class. The
repository's named animation group spans a different set of tests.

```sh
filter=$(rg --no-filename -o '^public (sealed |partial )?class [A-Za-z0-9_]+' MTile.Tests/Animation -g '*.cs' |
    awk '{print "FullyQualifiedName~." $NF "."}' | sort -u | paste -sd '|' -)
dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter "$filter"
```

| Animation directory | Passed | Failed |
| --- | ---: | ---: |
| c3833b8 | 470 | 14 |
| Baseline 2770338 | 478 | 14 |
| `anim-clips-step4` | 508 | 14 |

The same cases failed by name in both runs. They cover walk cycle distance,
charged reversal in one direction, rabbit attachments (2), landing continuity,
slash presentation (4), smoothing and stairs (4). Keep these visible when
comparing subsequent steps.

Run the [design's benchmark commands](ANIMATION_PROCEDURAL_CLIPS.md#12-migration-and-acceptance)
before and after the next change. The 32 baseline rows matched on every field
except time and allocation. Eight scenarios showed slightly lower mean
allocation. The 50 stress rows matched on every field except time. The same
35 of 50 passed all gates. Median scenario p95 was about 31 µs in both baseline
runs and 33 µs in both stress runs. Treat timings as indicative. The benchmarks
exercise normal playback with feedback unread. No visual review was performed.
