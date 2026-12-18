# Procedural clip experiment

**Recommendation** — Proceed with the clip boundary and the existing pose solver.
Keep stance timing as the default. Trial swing feedback behind a per-clip option
and leave resets disabled in gameplay. A smaller swing error can accompany a
much worse landing.

This is an executable slice of the [design](../../../Plans/ANIMATION_PROCEDURAL_CLIPS.md).
Run from the repository root with the current rig assets and default test settings.

```sh
dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter 'FullyQualifiedName~ClipSlice' --logger 'console;verbosity=detailed'
```

## What runs

1. [ClipAnimator](ClipAnimator.cs) admits hand pins, a gait, a tuck and a slash
   in fixed priority order. A pin can interrupt the slash immediately while its
   last sample fades. Claims reserve authority. Cached skeleton masks and
   off-region weights determine influence independently.
2. [GaitClip](GaitClip.cs) advances one activation using the previous observation,
   publishes entry and current phase, samples a motion document, and runs the
   existing step planner once. The same code drives Walk and CrouchWalk. LowRun
   follows gait time and GroundSlash1 follows gameplay progress.
3. Layers compose the current and entry poses in order. [PoseFit](PoseFit.cs)
   binds the resulting pose, plants, swing targets, pins, terrain and priors to
   the production objective, Jacobian and bounded LM solver. Each supported
   tick uses one solve with two root offsets and one correction per bone.
4. The gait measures the solved toe relative to the solved hip. It projects
   the difference from the request onto the recent hip-relative swing tangent.
   The resulting signed phase error can affect the **next** tick only.

The slice directly populates `SolveProblem`. It has a fixed candidate set,
one placement owner and a small layer loop. It skips a general clip registry,
generic constraint language and full FSM migration. The 119 lines in PoseFit
duplicate production setup and emission for an independent comparison. Extract
that code into a shared implementation before adopting this in the game.

## Compatibility

[ClipSliceTests](ClipSliceTests.cs) compares against `CharacterAnimator` with
the new swing response off. Both sides receive the same terrain extracted from
the baseline. At 60 Hz and 25 px/s, **2,520 ticks matched exactly** on gait
phase, emitted root and every local bone transform.

| Input | Ticks | Additional checks |
| --- | ---: | --- |
| Walk, both directions, both rigs, repeated slash | 1,200 | Contact bone, target and weight |
| CrouchWalk with LowRun and repeated slash, both rigs | 600 | Same checks with three overlapping clips |
| Settled rightward walk from live Simulation input, both rigs | 720 | Predictor and terrain supplied through CharacterAnimSample.From |

The production tuck samples **entry phase**. Following the newly advanced
phase instead moved bone tips by up to 1.254 px on biped and 1.247 px on
biped_rabbit. Preserve entry time explicitly for this follower during migration.

In the live flat runs, the guarded observer applied zero corrections or resets.
The thread allocation counter recorded zero managed bytes inside its 300
measured updates per rig after 60 warmup ticks. This excludes setup, simulation,
terrain extraction and rendering. CPU cost and visual quality remain unmeasured.

## Forced swing experiment

For each rig, a clean walk supplies a reference path. At 15%, 40% or 65% of
swing, a synthetic plane pushes a single toe forward for seven ticks. Its
boundary follows the clean target offset by 5 or 9 px. All variants receive
the same plane. The planner still sees flat ground. This isolates an unexpected
solver correction from ordinary replanning. Two additional controls omit the
plane. These are repeatable stress cases, not a representative terrain sample.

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
- **Guarded** additionally rejects jumps into the final quarter of swing.
  On the late 9 px rabbit pulse, recovery reduced peak acceleration from
  5.816 to 4.868 but raised plant miss from 1.796 to 5.883 px and penetration
  from 2.663 to 3.069 px. The guard retained continuous feedback and restored
  1.781 px plant miss and 2.663 px penetration. The cutoff was chosen after
  seeing this failure. It needs independent validation.

Next, replay real stairs and uneven landings with per-variant terrain
extraction. Measure touchdown error and sustained drag across speeds, then
compare rendered motion. The slice covers a continuing supported gait.
Transitions between gait owners, flight, replay state and rendering remain
outside its scope.
