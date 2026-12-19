# Swing feedback experiment

**Recommendation**: Keep stance timing as the default. Trial swing feedback behind a
per-clip option and leave resets disabled in gameplay. A smaller swing error can
come with a much worse landing.

This experiment belongs to the [design](../../../Plans/ANIMATION_PROCEDURAL_CLIPS.md).
It now runs on the production `CharacterAnimator`. Run it from the repository root
with the current rig assets and default test settings.

```sh
dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter 'FullyQualifiedName~ClipSlice' --logger 'console;verbosity=detailed'
```

## What runs

[SwingFeedback](SwingFeedback.cs) implements the production seam
`IGaitPhaseFeedback` (`Animation/GaitClip.cs`). The game leaves
`GaitClip.Feedback` null. With the hook unset, `Advance` behaves exactly as it
did before the seam existed. The hook makes two calls per cadence tick:

1. `AdjustObservation` runs after the stance observation and before
   `GaitTiming.Advance`. A pending reading carries the `ObservationId` of the
   swing request it measured. It is used only if that id `Continues` the
   gait's request for the same foot now (`GaitRequestId`); otherwise it is
   dropped and counted in `Discarded`. Activation covers clip entry,
   loop-back and resume after suspension; Revision a new swing or a replan;
   Epoch the first tick, a long frame, a displayed-facing change and a
   teleport. A usable reading is blended into the observed phase only when
   `PhaseServoEnabled` is on. In StanceFirst mode it applies only when no
   stance observation exists. The hook never suppresses production's own
   stance observation.
2. `TryReenter` runs after the phase advance and before the planner update.
   Recover, TerrainRecover and Guarded can jump forward here. The moved phase
   also becomes the gait's entry phase.

After each `CharacterAnimator.Update`, the test calls `SwingFeedback.Observe`.
It reads the frozen `Problem`, the `Planner`, `LastTiming`, the emitted pose at
the drawn rig root, and `BaseInfluence(hip)`. The secant needs both of its
samples under one request id. The one hand-rolled cut left is a phase jump
inside one request (timing re-entry or the observer's own reset): the id does
not change, but that tick's phase step no longer spans the secant. It measures the solved toe
relative to the solved hip. It projects the difference from the request onto
the recent hip-relative swing tangent. The resulting signed phase error can
affect only the **next** tick.

The original slice included its own sampler, layers, admission and solver
setup (`ClipAnimator`, `PoseFit`, gait loop-back). These duplicated the
production runtime and have been removed. Its parity tests were removed with
them. They had matched production exactly on 2,520 ticks at 60 Hz and 25 px/s.
Two of its measurements are kept here for reference. First, sampling the tuck
(LowRun) at the newly advanced phase instead of the entry phase moved bone tips
by up to 1.254 px on biped and 1.247 px on biped_rabbit. Production samples
followers at the entry phase. Second, its claim test made the slash logically
inactive while a host pin held the weapon hand. Production deliberately keeps
the action painting and only withdraws aim. `AnimVisualSelectionTests` covers
that arbitration.

## Tests

- `ForcedSwing` runs seven production animators, one per `Response`, and an
  eighth with no hook. Before the pulse, every hooked animator, Reference
  included, must match the unhooked one in phase and in every local bone
  transform. The finite-difference Jacobian oracle (`MaxJacobianError`) is
  checked on three disturbed frames per animator. The worst observed error
  is 1.1e-4 against a 0.05 bound.
- `LiveWalk` drives a settled rightward walk from live `Simulation` input, with
  terrain from `CharacterAnimSample.From`, for 360 ticks on each rig. The guarded
  observer reads nothing and applies zero corrections and zero resets. Its
  animator emits the same pose as an animator with no hook. The animator and
  observer allocate zero managed bytes over 300 updates after 60 warmup ticks.
  This excludes setup, simulation, terrain extraction and rendering.
- `ProjectionHasSignAndRejectsPerpendicularMotion` checks the projection.
- `AnimSwingIdentityTests` hold a pending reading (Terrain response, plane on
  the swinging toe) into a Walk to Run handoff, a 400 px teleport, a 0.1 s
  frame, and a jump that lands back in Walk. Each drops exactly that reading
  and applies nothing. A replan cannot strand a reading in production order:
  the hook consumes it before the tick's planner update. The revision gate is
  therefore shown by relabelling the pending reading with the same foot's
  previous-swing id. A phase-servo-off run takes readings and applies none.

## Forced swing experiment

For each rig, a hook-free animator supplies a reference path. At 15%, 40% or 65%
of swing, a synthetic plane pushes a single toe forward for seven ticks. Its
boundary follows the clean target offset by 5 or 9 px. All variants receive
the same plane. The planner still sees flat ground. This isolates an unexpected
solver correction from ordinary replanning. Two more controls omit the plane.
These are repeatable stress cases, not a representative terrain sample.

All 98 printed rows (14 disturbances × 7 responses) matched the retired
test-side runtime exactly at the printed precision. The table below therefore
holds for production unchanged.

The 25-tick window starts at onset. Acceleration is the largest magnitude of
the toe's second position difference within the window, in px/tick². This
excludes the initial impact. Miss is distance to the variant's own active
target, in pixels. Plant miss considers all stance feet. Penetration uses
the solver potential at the realized toe. Counts compare printed peaks to
the stance-only reference at three decimal places across 12 disturbances.

| Response | Lower / equal / higher toe acceleration | Lower / equal / higher swing miss | Worst increase in plant miss | Resets |
| --- | ---: | ---: | ---: | ---: |
| Terrain | 9 / 2 / 1 | 5 / 4 / 3 | 0.079 px | 0 |
| TerrainRecover | 10 / 0 / 2 | 7 / 2 / 3 | 4.087 px | 9 |
| Guarded | 10 / 0 / 2 | 7 / 2 / 3 | 0.040 px | 8 |

- **StanceFirst** consumed zero swing readings. Walk always had stance
  evidence when a reading was available. **Blend** averages both estimates
  whenever possible. Adding recovery to that unconditional blend triggered
  one false reset on biped and three on rabbit in the no-plane controls.
- **Terrain** requires an obstructed target deeper than 0.5 px and a solved
  displacement away from the obstruction. It stayed quiet in both controls.
  On early biped pulses it changed seven error readings but the bounded servo
  produced identical rates. A reading need not advance phase or reduce clipping.
- **TerrainRecover** also considers one forward jump of at most 0.05 cycles
  after three large readings. It charges 0.04² cycles² against predicted
  squared phase error, checks support and contact identity, and waits 0.25 s
  before another jump. This is a local estimate of benefit.
- **Guarded** also rejects jumps into the final quarter of swing.
  On the late 9 px rabbit pulse, recovery reduced peak acceleration from
  5.816 to 4.868 but raised plant miss from 1.796 to 5.883 px and penetration
  from 2.663 to 3.069 px. The guard kept continuous feedback and restored
  1.781 px plant miss and 2.663 px penetration. The cutoff was chosen after
  seeing this failure. It needs independent validation.

Next, replay real stairs and uneven landings with per-variant terrain
extraction. Measure touchdown error and sustained drag across speeds, then
compare rendered motion. The experiment covers a continuing supported gait.
Transitions between gait owners, flight, replay state and rendering remain
outside its scope, except that a reading pending at such a transition is
rejected by its identity. Identity gating left every row of the table above
unchanged.
