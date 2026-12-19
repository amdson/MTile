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

## What to do next

1. Migrate a single foreground motion and a competing hand grip to explicit
   candidates. The current grants are ordered by the existing driver code.
   Placement is still selected by first match and combat does not yet bid
   for hands. Preserve gameplay progress, settle, aim, glow and attachment
   lifetimes. Exercise interruption during a fade and reacquisition.
2. Move remaining slot-specific behavior into compatibility adapters. Keep the
   current compositor order until the new policy matches both rigs. Test tuck,
   attack and gait simultaneously. Switching LowRun to current phase moved
   bone tips up to 1.25 px in the prototype.
3. Route observations by activation identity once ownership can change
   independently. Reject stale readings across handoffs, replans or teleports.
   Keep continuous swing adaptation and penalized resets experimental. In
   particular, a late reset in the rabbit fixture raised peak plant miss from
   1.80 to 5.88 px. Validate on real steps before enabling it.
4. Done: the duplicate test-side runtime (`ClipAnimator`, `PoseFit`, the slice's
   own gait clock) is retired. The disturbance experiment now runs on production
   `CharacterAnimator`s through the null-by-default `GaitClip.Feedback` seam, and
   all 98 forced-swing rows reproduced exactly. The parity tests that compared
   the two runtimes went with it, so golden trace fixtures remain to be built.
   The finite-difference oracle now also checks disturbed frames.

## Verification

Run the focused tests from the repository root.

```sh
dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter 'FullyQualifiedName~AnimClipRuntimeTests|FullyQualifiedName~AnimChargePoseAndCueTests|FullyQualifiedName~ParkourGrip|FullyQualifiedName~HangGrip|FullyQualifiedName~ClipSlice|FullyQualifiedName~AnimSolverTests|FullyQualifiedName~AnimPhaseServoTests|FullyQualifiedName~AnimPlannedGaitTests|FullyQualifiedName~AnimContactTransferTests|FullyQualifiedName~AnimSwingSolverTests|FullyQualifiedName~BuildAnimationTests|FullyQualifiedName~ActionOverlayTests'
```

All 118 focused tests pass, including `AnimVisualSelectionTests`. The slice's
2,520-tick parity comparison was retired with the duplicate runtime. The
production tests add point-cost
and bound checks, request copying, grip arbitration, masks through a fade and
an observed versus unobserved transition sequence.

For a directory-wide check, the following filter selects tests by class. The
repository's named animation group spans a different set of tests.

```sh
filter=$(rg --no-filename -o '^public (sealed |partial )?class [A-Za-z0-9_]+' MTile.Tests/Animation -g '*.cs' |
    awk '{print "FullyQualifiedName~." $NF "."}' | sort -u | paste -sd '|' -)
dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter "$filter"
```

| Animation directory | Passed | Failed |
| --- | ---: | ---: |
| Before | 470 | 14 |
| After | 478 | 14 |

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
