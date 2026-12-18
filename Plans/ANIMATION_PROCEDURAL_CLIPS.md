# Procedural animation with parameterized clips and pose feedback

**Design proposal · 2026-12-18 · MTile character animation**

**Decision.** A runtime clip is a stateful generator of skeletal constraints.
A resource-based animation FSM selects a compatible set of clips. Each clip advances
its own motion, then all clips contribute to one frozen pose problem. The solver
chooses the skeleton for this tick. Each clip can observe the result and adapt on
the next tick. A clip may also propose a costly, discrete change to its internal
state when continuous adaptation fails.

This document specifies a target architecture. It builds on the
[ownership contract](ANIMATION_OWNERSHIP_CONTRACT.md), the
[timing stage](ANIMATION_TIMING_STAGE.md) and the
[runtime simplification plan](ANIMATION_RUNTIME_SIMPLIFICATION_PLAN.md).
The initial refactor preserves current motion. New feedback and recovery behavior
are separate experiments. The interfaces below are pseudocode.

**Reading guide** · [Frame loop](#3-one-animation-tick) ·
[Resource selection](#5-selection-resources-and-handoff) ·
[Solver inputs](#6-what-a-clip-sends-to-the-solver) ·
[Feedback](#8-previous-tick-feedback) ·
[Recovery](#9-optional-recovery-with-a-transition-penalty) ·
[Migration](#12-migration-and-acceptance)

## 1. What should get easier

Consider a character running under a low ceiling while charging a weapon. The run
provides a full-body stride and plans the next landing. The ceiling changes the
preferred torso pose. The charge can recruit the shoulders, hips and legs. A
terrain correction can push the swing foot farther along its path. On the next
tick the run can use that observation to adjust cadence. None of these behaviors
needs to know the names of the other three.

A new motion should usually require a clip definition, a selection rule and tests.
If it uses existing geometric primitives, it should require **no changes to the
frame coordinator or numerical solver**.

| Responsibility | Owner |
|---|---|
| Gameplay outcomes, movement, hit windows, authoritative progress | Simulation |
| Availability, competing requests, continuity of ownership | Animation FSM |
| Phase, stride planning, gesture timing, feedback and recovery | Runtime clip and its reusable components |
| Named masks, fades, preferred pose and frozen geometric targets | Per-character frame assembly |
| Root and joint corrections, bounds and geometric error | Existing pose solver |
| Skin, attachments, draw order and visual effects | Presentation using the emitted pose and resolved clip times |

Movement and action remain useful input categories. Neither reserves a layer,
body region or clock in the engine. Several active clips may influence the same bone.
All state here is cosmetic. A rejected visual can never cancel an attack, move a
physics body or alter rollback state.

## 2. Starting point and scope

In the current [animator](../Animation/CharacterAnimator.cs), the first matching
[move driver](../Animation/MoveDriver.cs) selects a base clip. The
[overlay stack](../Animation/OverlayStack.cs) gives slot zero to the action and
two slots to other requests. The animator also handles charge support, building,
transitions, foot transfers, timing, solver setup and emission. Adding a motion
often requires editing several of these decisions together.

Keep the existing [sample boundary](../Animation/CharacterAnimSample.cs), rigs,
JSON, sampling code, [stride tracks](../Animation/ClipStrideTrack.cs),
[planner](../Animation/StepPlanner.cs), analytic Jacobians and bounded solver.
The design changes who supplies the inputs to those systems. It requires no
general graph editor, scripting language, replacement gameplay FSM, differentiable
clip programs or additional nonlinear optimization pass.

The [movement resource model](MOVEMENT_RESOURCE_MODEL.md) provides a useful
lifecycle. Its current `Requires` and `Uses` gate movement and correction channels.
The multi-winner visual selection described below is new. Keep the two resource
sets independent.

## 3. One animation tick

An animation tick is one call with advancing animation time from
[CosmeticUpdateSystem](../Drawing/CosmeticUpdateSystem.cs). Draw calls never
advance state. A paused host may redraw the last output without a second observation.

```csharp
void Update(in CharacterAnimSample sample)
{
    var ctx = BeginTick(sample, previousOutput, configSnapshot);
    var change = fsm.Select(ctx);                  // read-only proposals
    fsm.Commit(change, ctx);                      // transfers, exits and entries
    frame.Clear();

    foreach (var clip in fsm.Active)
        clip.Advance(ctx, frame.Clocks);          // consumes prior feedback once
    frame.Clocks.Freeze();

    foreach (var clip in fsm.Active)
        clip.Evaluate(ctx, frame.Clocks, frame.WriterFor(clip));

    layers.Update(frame.Poses, ctx.Dt);           // includes visual fade tails
    var basis = layers.Compose(frame.Placement);
    var problem = Freeze(basis, frame, ctx);      // resolve relative aims, add globals
    var output = SolveOrEase(problem, previousOutput);
    var observation = EmitAndMeasure(output, basis, frame, ctx);

    foreach (var clip in fsm.Active)
        clip.Observe(observation.For(clip));      // writes private next-tick state

    EndTick(ctx, output);
}
```

Three ordering rules matter.

1. Resolve ownership **before** updating any planner or publishing a target.
2. Publish all clocks **before** sampling any dependent layer. A low-ceiling
   layer and its running reference must see the same phase. Today
   `driver.Contribute` precedes `GaitTiming.Advance`. Treat correcting that
   discrepancy as an explicit behavior change after the parity pass.
3. Freeze inputs once. Residual and Jacobian evaluation cannot advance a clock,
   replan a foot, run a clip callback or change row count. Feedback runs once on
   the accepted result, including the closed-form path. Discarded solver trials
   never enter history.

## 4. Clips, assets and state

An [AnimationDocument](../Animation/AnimationDocument.cs) remains an authored
asset. A runtime clip can sample zero, one or several documents. Walk, run and
stairs can instantiate the same gait algorithm with different tracks and tuning.
A procedural reach can emit just a target. An authored one-shot can use a small
adapter with an empty observation method.

| Lifetime | Data |
|---|---|
| Shared by compatible rigs and asset versions | Read-only documents, resolved points and masks, compiled stride tracks and transition data |
| Per character | Active set, last emitted pose and root, history, clocks, preallocated buffers and solver scratch |
| Per activation | Local progress, planner commitments, controller state, previous measurements and recovery cooldown |
| Per tick | Candidate decisions, sampled poses, weighted targets, frozen problem and observation views |

Key a live instance by stable behavior identity plus an activation generation.
Use an additional local key for each of its pose contributions. Changing a
weight preserves identity. Restarting the same attack increments the generation
even when its asset name is unchanged. Explicit handoffs are the only way to
carry state across generations. Shared assets never hold per-player state.

**Clip lifecycle**

- `CanEnter` and `CanContinue` inspect the sample, previous output and immutable
  capabilities. They can propose alternatives without mutating the active set.
- `Enter` initializes private state from the sample, previous pose and any
  accepted handoff. `Exit` releases the departing activation's remaining state.
- `Advance` owns temporal evolution and optional recovery. A clip publishes
  only clocks it owns. A follower reads a published clock in `Evaluate`.
- `Evaluate` samples the clip, runs any planning needed for this tick and emits
  a bounded set of contributions. Its writer carries the activation's identity
  and permissions. No clip can read another clip's partially built output.
- `Observe` reads the realized skeleton and its own contribution records. It
  stores compact measurements for the next tick. It cannot change this pose.

Keep animation code reusable through composition. A gait instance uses
[GaitTiming](../Animation/GaitTiming.cs), `ClipStrideTrack` and `StepPlanner`.
It can reuse a per-character planner through an exclusive handoff. Only the
admitted owner advances it. The frame coordinator has no gait-specific branch.

## 5. Selection, resources and handoff

### What is exclusive

Start with four visual resources. Add one only when two behaviors could
otherwise make incompatible authoritative decisions.

| Resource | Authority it grants |
|---|---|
| `BodyPlacement` | Select the reference transform that hangs the rig off the simulated body |
| `FootSupportPlan` | Establish, transfer and release foot plants and swing commitments through one plan |
| `LeftHand`, `RightHand` | Direct the respective hand for an exclusive task such as a grip or weapon use |

Eligibility predicates cover support, clearance, gameplay intent and available
assets. **Claims** reserve authority. A mandatory claim set succeeds or fails as
a unit. Optional features request an explicit optional grant after all mandatory
claims have been resolved. Never issue a target merely because a resource looked
free during a precondition check.

Masks govern pose influence. They carry no reservation. A soft leg pose can
coexist with a planned plant. A second independent landing target for that foot
requires taking over the plan. Shared environmental inequalities and anatomical
bounds always apply. A soft vertical grounding preference must yield to an
existing support target on the same endpoint unless its owner incorporates it.

| Example candidate | Required claims | Possible output |
|---|---|---|
| Run | Body placement, foot support plan | Full-body pose, gait clock, stance and swing targets |
| Low ceiling tuck | None | Upper-body pose following the gait clock |
| One-handed slash | Weapon hand | Upper-body pose, aim and attachments |
| Two-handed charge | Both hands | Pose across any mask, optional foot support when available |
| Ledge pull using both hands | Body placement, both hands, foot support plan | Maneuver pose, grips, replacement support policy |
| Head reaction | None | Fading head pose |

These are examples. Actual hand usage belongs to each motion definition.
When a charge must own the feet, author a committed variant with mandatory
support claims and a compatible placement policy. A moving variant can let
the gait keep both duties.

### Selection algorithm

1. Gather viable continuations and new candidates. Drop lost supports, invalid
   targets and forced interruptions. Treat variants of one behavior as mutually
   exclusive alternatives. A failed variant leaves the others eligible.
2. Order by explicit interruption policy and priority. Retain a valid incumbent
   on ties, then use stable definition order. Give continuous behaviors a
   switching margin or minimum commitment where measurements show chatter.
   Physical impossibility and mandatory gameplay transitions override that hold.
3. Reserve required resources in a temporary set in order. Admit or reject the
   entire candidate. A failed two-hand request leaves both hands available to
   other candidates. Resolve optional grants in a second pass. Check clock
   dependencies against the winners and provide a declared fallback for missing
   providers. Initially only claim-free followers may depend on another clip's
   clock. They acquire no resources that would need a second arbitration pass.
4. Require one placement reference. Use the existing idle or airborne fallback
   appropriate to the sample if no placement candidate wins. Validate required
   assets at bind time. Report any authoritative gameplay request left without
   a compatible visual and use its safe fallback.
5. Commit once. Snapshot eligible transfers, exit losing owners and enter new
   owners with the accepted state. Release only claims belonging to the outgoing
   generation. A continuing activation is notified if an optional grant changes.

Admission order and pose paint order are independent. Stable priorities suffice
for the initial small candidate set. A global search over combinations would
make selection harder to reason about and tune.

**Logical exit is immediate.** A departing layer may retain its last sampled
pose and fade weight. It cannot drive time, issue pins, adapt, or fire events.
An authored follow-through that still needs time or aim is a continuing motion
with explicit permissions. Preserve the current attachment interruption behavior.

**Foot handoff.** Transfer a plant only if the incoming endpoint is the same,
the entry phase is in stance, the target is reachable and the tread is still
valid. Carry its target and weight. Release everything else and let the new plan
acquire support. For compatible same-clip loop-backs preserve valid swings as
well. Reuse `TransferContacts`, `StepPlanner.Rebind` and
[transition compatibility](../Animation/ClipTransitionGraph.cs). A gait without
usable terrain or a compiled track retains the current self-plant fallback.

## 6. What a clip sends to the solver

Use a small, typed set of operations. Clips choose the desired geometry. The
engine implements residuals, derivatives, units and global safeguards.

| Writer operation | Meaning | Current equivalent |
|---|---|---|
| `PreferPose(sample, mask, opacity, order)` | Local rotation and stretch preferences | Base sampling and overlay composition |
| `Place(anchor)` | Supply the placement reference under the placement grant | `BodyPath.RootOffset` |
| `Position(point, target, weight, role)` | Two world-space position rows | Plant, swing or fixed pin |
| `Height(point, y, weight)` | One world-space vertical row | Soft ground contact |
| `Direction(from, to, target, weight)` | Signed angle between a skeletal vector and target | Action aim |

Carry source identity, endpoint identity and semantic role alongside geometric
data. A plant, swing and grip can share a point residual while retaining
different behavior. For instance, a planted foot suppresses its supporting
terrain face in `NoPenetrationConstraint.SkipPair`. A swing at the same position
does not. Record the requested target separately from the realized tip.

Bind named points through the [endpoint resolver](../Animation/Endpoints.cs).
Initially accept the exact tips supported by each current solver path. Reject
unsupported offsets at bind time with the rig, clip and point name. Extending
point Jacobians to arbitrary offsets is an independent feature. Resolve aim
relative to the **composed** reference pose where current clips require it.
The writer can record a deferred reference direction that frame assembly
resolves once before freezing. Skip degenerate zero-length directions.

Terrain avoidance, bounds, root regularization and temporal continuity belong to
the engine. Keep existing tuning in [the solver config](../configs/anim_solver_config.json).
During migration route current per-frame overrides through the same snapshot.
Give each override a declared owner or combination rule. Reject ambiguous
writes in development builds. Execution order must never decide tuning.

### Example implementation of a gait clip

The gait clip owns a single continuous phase. It can use a different authored
document when the stride changes. The helper that builds timing inputs reads
the stance servo and any valid prior swing measurement. The planner retains
its separate travel-rate estimate. All identifiers below are illustrative.

```csharp
void Advance(ctx, clocks)
{
    var input = MakeTimingInputs(ctx, phase, feedback.TakeOnce());
    var step = GaitTiming.Advance(input);
    entryPhase = phase;
    phase = Wrap01(phase + step.DeltaPhase);
    if (recovery.TryReenter(ctx, phase, out var candidate))
    {
        phase = entryPhase = candidate.Phase;
        AdoptCompatibleContacts(candidate);
        feedback.Clear();
    }
    clocks.Publish(Gait, phase);
}

void Evaluate(ctx, clocks, writer)
{
    var pose = Sample(motion, phase);
    writer.Place(pose.Anchor);
    writer.PreferPose(pose, FullBody, 1, BaseOrder);
    planner.Update(MakePlannerInputs(ctx, phase, TravelRate(ctx)));
    foreach (var foot in SupportedPlans(planner))
        writer.Position(foot.Bone, foot.Target, WeightFor(foot), RoleFor(foot));
}

void Observe(result)
{
    feedback.Store(MeasureSwing(result, planner, phase));
    recovery.RecordMismatch(result, phase);
}
```

Here the gait owns both placement and support. The placement record also
retains the entry reference needed for smoothing. A tuck can independently
request `PreferPose(Sample(lowRun, clocks[Gait]), UpperBody, opacity, TuckOrder)`.
Changing the tuck never advances the gait. An attack can sample gameplay
progress and request a direction while both gait and tuck remain active.

### Constant named masks

Resolve masks once on the composed rig, including extra bones. Preserve the
existing [BoneMask](../Animation/BoneMask.cs) definitions and JSON defaults.

| Name | Membership |
|---|---|
| `FullBody` | All bones, including hip and extra bones |
| `UpperBody` | Chest and its descendants |
| `LowerBody` | Complement of UpperBody |

Use constant binary membership and a scalar layer opacity. Retain
`OffRegionWeight` for existing clips. A new named mask is a rig definition
when a real motion needs it. No animated per-bone mask tracks are required.
Keep observation masks separate from paint masks.

Start from the placement owner's reference pose. Apply layers in stable
back-to-front order with the existing shortest-path rotation and stretch
interpolation. On bone $i$, layer $k$ has opacity
$a_{ki}=w_k[m_{ki}+(1-m_{ki})o_k]$, where $o_k$ is its off-region weight.
An opaque foreground pose can fully replace an arm while IK still corrects it.

**Influence and stiffness are independent.** Compose one reference pose, then
apply the existing per-bone stiffness once. Stacking three gestures must not
triple resistance to a grip. For unwrapped scalar angles, ordered blending
gives layer $k$ an effective influence $a_{ki}\prod_{j>k}(1-a_{ji})$.
Keep the sequential implementation for wrapping and compatibility. Independent
pose residuals with raw layer weights would change both priority and stiffness.

### Placement and presentation

The reference root is the simulated body position plus the reflected, scaled
negative `com` anchor. Add the solved displacement exactly once. The authored
`body_path` can guide pace but never adds travel to the simulated body. Retain
the bounded root-offset handoff on clip changes and the existing missing-anchor
fallback during migration. Check solve and draw placement together.

Keep `FlipAt`, displayed facing, turn scale, front-bone windows, attachment
times and trail eligibility on the same resolved timeline as their source.
Resolve displayed facing before world-space targets are generated. Specify a
single facing authority per tick and preserve existing flip precedence in the
adapter. Post-solve driven presentation bones retain their current behavior.
Observe physical endpoints in the emitted skeleton's world transform, excluding
skin deformation, turn squash and camera shake.

## 7. The numerical contract

For each tick freeze the composed pose $\bar q$, placement reference, masks,
current and entry times, targets, weights, terrain, bounds and history. The
unknowns remain exactly those in [SolveProblem](../Animation/SolveProblem.cs).

$$
x=(d_y,d_x,\Delta\theta_0,\ldots,\Delta\theta_{N-1}),\qquad
\min_{l\le x\le h} \sum_j r_j(x)^2.
$$

The solver sees $N+2$ variables regardless of clip count. Stretch, phase,
planner decisions, target choice and feedback state are fixed during this solve.
For a point at position $p_b$ under forward kinematics, a target $t$, character
length $L$ and objective weight $w$, the two position rows are

$$
r_b(x)=\frac{\sqrt{w}}{L}
\left[p_b(\bar q+\Delta\theta)+(d_x,d_y)-t\right].
$$

Use the existing character-length normalization. Height takes the vertical row.
Preserve `TierContact × contactWeight`, `TierContact × SwingTargetShare` and
`TierHard` for plants, swings and pins. A high-weight pin remains a soft
objective. Direction uses the existing signed `atan2(cross, dot)` error.
Retain the current terrain potential and anatomical box bounds.

Preserve the two angular priors per bone in
[SolveConstraints](../Animation/SolveConstraints.cs). They penalize correction
and deviation from the previous emitted correction. In particular,

$$
t_i=\operatorname{wrap}(\theta^{prev}_i-\bar\theta^{entry}_i),\qquad
E_i=\lambda_i\Delta\theta_i^2+
\lambda_{s,i}(\Delta\theta_i-t_i)^2.
$$

Use the composed **entry** phase for the smoothness reference on advancing
gaits. Penalizing the entire change in absolute pose would resist ordinary
playback. Keep the current stiffness multipliers, root smoothing and special
snap rules. Retain closed-form easing on unconstrained frames and the terrain
dormancy check. Otherwise use at most one [LM solve](../Animation/LeastSquaresSolver.cs)
with the existing [forward pass and analytic Jacobians](../Animation/SolveObjective.cs).

First preserve block order, bounds, seeds, numeric weights and solver settings.
Only then consolidate identical position row implementations. Keep per-source
diagnostics even after consolidation. Distinguish exact parity for identical row
order from tolerance-based comparison after floating-point reordering.

## 8. Previous-tick feedback

### Approximation and data flow

Let $z_i$ be a clip's private state and $u_t$ the current read-only inputs.

$$
z_{i,t}=f_i(z_{i,t-1},u_t,y_{i,t-1}),\qquad
q_t=\operatorname{Solve}(u_t,\{z_{i,t}\}),\qquad
y_{i,t}=\operatorname{Observe}_i(q_t).
$$

The solve couples all skeletal objectives immediately. One clip can learn the
effect of another on its private parameters one animation tick later. At 60 Hz
this is about 16.7 ms. The controller may have no single global energy that it
minimizes. Treat stability as a measured property. Immediate clearance, bounds
and contact validity must work even with feedback disabled.

Each observer receives an immutable view of the final pose, placed root, its
own requested pose and targets, realized endpoint positions, final influence,
grant status, actual elapsed time and discontinuity flags. Retain only the
measurements needed for the next tick. Never retain live sample scratch arrays,
predictor callbacks or solver trial buffers. An error says what moved. It does
not identify which other clip or constraint caused it.

### First experiment — a swing foot pushed ahead

[GaitTiming.Observe](../Animation/GaitTiming.cs) already infers phase from the
previous planner-held **stance targets** relative to the current body. Keep that
path as the reference. The new experiment measures how the **realized swing**
differs from its requested trajectory on the same tick.

1. Select the current swing's toe and optionally knee. Use facing-normalized
   coordinates in rig units for both reference and observation. Start with the
   **foot relative to the hip**. Subtract the realized hip from the realized
   foot and the reference hip from the requested foot. This cancels a common
   whole-rig translation. If the hip itself is dominated by another motion,
   lower confidence or discard the reading.
2. Let $p(\phi)$ be the requested features and $p^*$ the observed features.
   Use the committed swing path when the planner reshaped it. A planned lift
   over a riser is already intentional. Compute $v=dp/d\phi$ on that same
   path using cached trajectory samples or nearby samples within this swing.
   Keep the landing and branch fixed. Do not run the planner for those samples.
3. Estimate the local phase offset in cycles by a regularized projection, with
   diagonal confidence weights $W$ and $\epsilon>0$ in squared tangent units.

   $$
   e_{swing}=\frac{v^T W(p^*-p(\phi))}{v^T W v+\epsilon}.
   $$

   A toe displaced along the tangent gives a positive error. A perpendicular
   correction offers no direct timing evidence. Near a turning point the tangent
   may be too small to interpret. Drop the observation there.

4. Store a bounded signed error tagged with activation, foot, swing identity
   and tick. Consume it once on the next compatible tick. Discard on entry,
   facing reversal, replan, support change, loop-back, large time gap or loss
   of influence. Ignore it while settling, holding or idle.
5. Start with the existing stance observation when reliable and use swing
   feedback only when stance evidence is absent. Log both estimates. A later
   experiment can combine them using a confidence-weighted mean of signed
   errors. Never add two full-strength corrections for the same displacement.

Use the existing bounded rate servo in one place. With $e$ in cycles, $K$ in
inverse seconds and $r$ in cycles per second, the traveling branch is

```text
nominal = projectedBodyTravel / (cycleDistance * dt)
adjustment = clamp(K * e, -maxCorrection, +maxCorrection)
rate = max(0, slewLimit(previousRate, nominal + adjustment, dt))
advance = min(rate * dt, MaxPhaseStep)
```

Keep `GaitTiming.Advance` in charge of special cases, stopping and restart.
Keep the planner's travel-based landing prediction separate from short servo
bursts. A foot moving ahead should not shrink the other foot's landing distance
automatically. Gameplay-progress clocks remain externally controlled.

**Stability policy.** Start with proportional feedback and no integrator.
Ignore low-confidence readings, limit rate and acceleration, and decay stale
controller memory. If a clip later needs integral action, clamp it and suspend
integration when saturated or blocked. Never wait indefinitely for the skeleton
to achieve a pose that requires the clip to advance. Track sustained mismatch
for recovery separately from the rate correction.

## 9. Optional recovery with a transition penalty

Recovery changes a clip's private state without restarting gameplay or snapping
the emitted skeleton. A typical case is a leg held behind an obstacle for many
ticks. On release, the requested phase would pull it across a large gap. Another
phase may describe the realized leg well enough to continue smoothly.

**Trigger.** Enable recovery per clip. Track a filtered, normalized mismatch
over reliable observations. Require sustained error above an entry threshold
or lack of progress while travel demands it. Rearm below a lower threshold
and enforce a cooldown. A lost support invalidates a contact immediately,
independently of this optional search. A mandatory interruption goes to the FSM.

**Candidates.** At the next `Advance`, include the normally advanced state
and a small bounded set of alternatives. For gait, use nearby compatible
phases, the measured phase and entries from the existing transition graph.
Reuse cached samples or the coarse scan behind `BestMatchingPhase`. Score
read-only candidates with the same available observations. Never run LM per
candidate. Reject unreachable support, invalid clearance, wrong stance identity,
lost grants and any jump that skips a required contact or gameplay event.

**Cost.** Use normalized feature distances so changing rig scale does not change
the penalty. Compare every prediction at the same instant. For a next-tick
candidate, advance the previous observed features by a bounded velocity estimate,
or compare all candidates at the previous tick and advance the winner once.
Let $z_0$ be normal continuation and $z$ a feasible alternative.

$$
J(z)=E_{fit}(z)+P_{reset}\,\mathbf{1}[z\ne z_0]
+k_p d(z,z_0)^2+k_v E_{velocity}(z).
$$

Use a weighted mean squared endpoint error divided by squared character length
for $E_{fit}$. Use the same normalization for velocity error over one tick.
For cyclic phase use shortest wrapped distance within the allowed transition.
The fixed positive penalty makes small gains insufficient. Prefer continuation
on ties. Start with a moderate to high penalty relative to measured ordinary
error and calibrate it from blocked and unblocked traces. No numeric threshold
is established yet.

For example, in illustrative cost units, continuation at 42 loses to a valid
alternative with fit 5 and total transition cost 20. Continuation at 4 beats
an alternative with fit 1 and transition cost 20. A candidate that abandons a
required grip loses even at zero fit error.

**Commit.** Choose at most one discontinuous change for a clip in one tick.
Give scheduled entry and loop-back precedence over optional recovery. Route
the existing `PhaseReentryError` behavior through the same decision or leave it
disabled during the experiment. On acceptance, revalidate contacts, retain
compatible commitments, rebase the smoothing reference at the new entry,
clear stale feedback, seed a bounded rate and start the cooldown. Keep the
previous emitted pose and root as continuity anchors. A recovery never refires
an attachment event. If no alternative wins, keep the legal continuation and
report persistent mismatch. After repeated failed attempts, back off searches
and let the existing fallback or FSM handle a genuinely invalid motion.

## 10. Worked trace — run, tuck and a weapon

| Tick | What happens |
|---|---|
| 100 | Run owns placement and support. A tuck follows its phase. A one-handed attack owns the right hand. Three clips paint the chest in declared order. Only Run sets foot targets. |
| 101 | Terrain displaces the swing toe along its requested path. The solve corrects it immediately. Run records a positive projected error. The attack keeps its gameplay time. |
| 102 | If the swing is still valid and no reliable stance reading supersedes it, Run applies a bounded rate increase. The tuck samples the new phase. The planner still predicts travel from body motion. |
| 103 | A two-handed traversal becomes mandatory. Selection resolves all claims, releases the attack grip and hands off support. The old arm pose may fade, but it cannot aim or pin the hand. |
| 104 | Traversal samples maneuver progress and generates its own grips. Run's old phase error cannot affect this activation. Gameplay decides the actual outcome of the attack. |

The trace is an example of the proposed behavior. The existing game rules
determine which combinations can arise during play.

## 11. Runtime safeguards and diagnostics

- Preallocate per-character scratch for layers, targets, observations and rows.
  Validate bounds from the rig, declared contributions and maximum concurrent
  fades when binding. Preserve current surface and pin limits until the tests
  cover expansion. In development, flag overflow with source and capacity. In
  release, reject the lowest-priority optional contribution as a whole and
  record the reason. Reserve space for mandatory rows and a safe base pose.
- Keep input and config snapshots coherent for the whole tick. Rebuild cached
  bindings and invalidate incompatible history on rig or asset changes. On a
  teleport, respawn, time discontinuity or replay seek, restore a complete
  matching snapshot or reset visual history and warm up from a known tick.
- Reject nonfinite inputs and zero-length directions before freezing. On a
  nonfinite solve result, report the source, emit a bounded finite fallback
  using the existing easing path and suppress feedback for that tick. Recheck
  supports before reuse.
- Extend [animator diagnostics](../Animation/CharacterAnimator.Diagnostics.cs)
  with candidate rejections, grants, transfers, clock sources, mask weights,
  target versus realized positions, row source, servo contribution, confidence,
  recovery trigger, candidate costs and cooldown. Capture detailed arrays only
  on demand. Keep the numerical finite-difference oracle.

**Replay fidelity matters for feedback.** The current
[recorder](../Recording/GameRecorder.cs) reconstructs a partial sample,
[AnimTake](../Recording/AnimTake.cs) omits newer fields and the
[viewer](../MTile.Demo/ViewerGame.cs) chooses the plain biped. A synthetic
round-trip cannot establish equivalence with live planned gait.

For exact comparisons, drive two animators from the same scripted simulation
and give each its own previous-pose terrain extraction. To make saved takes
equivalent, capture the actual animation tick, rig and asset/config versions,
action variants and progress, recoil and hitstop, aim, recovery, terrain state
and prediction inputs. Copy only valid surface entries with masks and extents.
Reconstruct terrain queries and prediction from recorded data or replay the
simulation inputs. Supply preceding history for a mid-motion recording.
Version the format and label legacy takes as approximate when data is missing.

## 12. Migration and acceptance

Keep `CharacterAnimator.Update` and its public output surface stable. Migrate
one responsibility at a time. Each step should remove the superseded path
after comparison. Avoid maintaining two permanent animation runtimes.

| Step | Implementation | Evidence before proceeding |
|---|---|---|
| 0. Baseline | Pin source, content, configs, rig, fixed inputs and platform. Record existing failures separately. | Repeatable traces for both rigs, including rejected trials and motion metrics |
| 1. Constraint writer | Adapt current contacts, swings, pins, aim and pose priors into the existing frozen problem. Share cadence and static solve setup while retaining separate activation checks. | Same targets, residuals, analytic Jacobians, bounds and emissions for identical inputs |
| 2. First procedural clip | Wrap Walk with its timing and planner, keeping the existing selection path. Migrate Run, crouch and stairs through the same component. | Matching phases, selected supports and rendered endpoints across transfers and stops |
| 3. General layers | Adapt existing action, driver and base samples to named masks and stable identities. Preserve existing paint order, fades, overrides and presentation clocks first. | Same pose, stretch, facing, attachments and effects with feedback off |
| 4. Resource selection | Move selection and handoffs into the visual FSM. Migrate charge, grip, attack, build and reaction rules. Resolve shared clocks before sampling. | Compatible combinations coexist, impossible ones fall back, no duplicate targets. Review intentional timing changes separately |
| 5. Feedback | Log swing estimates before applying them. Compare stance-only with stance plus gated swing observations. | Reduced sustained phase mismatch without oscillation, increased slip or loss of support |
| 6. Recovery | Enable for one gait behind an independent toggle. Compare against continuous feedback alone. | Faster recovery from obstruction, no repeated resets in steady travel and no contact or event violations |
| 7. Consolidation | Delete obsolete special cases, unused phase-derivative machinery and duplicate row code after a caller audit. Update the animation map and clip authoring notes. | A new motion using existing primitives needs no new animator branch or solver block |

### Test matrix

| Area | Required cases and checks |
|---|---|
| Resource arbitration | Run + slash + tuck, climb versus a two-hand action, competing gestures, equal-priority ties, failed atomic grants, optional grant loss and an interrupted fade. Check invariance to request enumeration. |
| Pose composition | Both rigs and facings, off-region weights, extra bones, full replacement, angle wrap, stretch, simultaneous layers and an unchanged prior stiffness when adding an identical layer. |
| Solver | Compare residuals and Jacobians at zero and nonzero corrections. Exercise planted terrain exclusion, dormant geometry, shifts of origin, joint limits, finite fallback and no-solve frames. |
| Feedback | Zero discrepancy, forward and backward displacement, perpendicular displacement, a stationary tangent, whole-body translation, an unrelated attack, disabled feedback and a missed tick. Verify zero same-tick adaptation and exactly one next-tick consumption. |
| Recovery | Sustained obstruction then release, small ordinary noise, cyclic seams, alternating errors, failed feasibility, no candidates, lost support, loop-back and restart during cooldown. Record resets, time to settle and worst emitted jump. |
| Gameplay boundary | Identical gameplay checksums with animation enabled or disabled. Hit windows and event counts unchanged under reset, interruption and replay. Verify independent state for multiple characters. |

Use [phase servo tests](../MTile.Tests/Animation/AnimPhaseServoTests.cs),
[contact transfer tests](../MTile.Tests/Animation/AnimContactTransferTests.cs)
and the [stress suite](../MTile.Bench/AnimStressSuite.cs) as starting points.
Run from the repository root with separate output files for each revision.

```sh
dotnet test MTile.Tests/MTile.Tests.csproj --filter 'FullyQualifiedName~AnimPhaseServoTests|FullyQualifiedName~AnimContactTransferTests|FullyQualifiedName~AnimSolverTests'
dotnet run -c Release --project MTile.Bench -- --anim-baseline --save /tmp/mtile-anim-before.txt
dotnet run -c Release --project MTile.Bench -- --anim-stress --rig both --save /tmp/mtile-stress-before.txt
dotnet run -c Release --project MTile.Bench -- --anim-baseline --compare /tmp/mtile-anim-before.txt
dotnet run -c Release --project MTile.Bench -- --anim-stress --rig both --compare /tmp/mtile-stress-before.txt
```

Run the save commands on the baseline and the compare commands after each
change. Read individual scorecard rows, including clip mix and frames covered.
A scenario named for stairs can spend its entire measurement window in Walk
and Run. Require nonempty measurement windows and check the intended transitions
actually occurred. Compare like-for-like samples before relying on aggregate scores.

For behavior-preserving steps, aim for identical output on the same build
with unchanged arithmetic. Document any numeric tolerance and its reason before
accepting differences. For behavioral experiments, require no newly failing
stress gates, no new steady-state allocations and a measured improvement in
the target case. Compare update p50/p95/p99, worst frames, solve frequency,
row counts, evaluations and rejected trials on desktop and the target browser.
Review playback alongside root and foot acceleration, slip, penetration, clip
switches, replan causes and event timing. A lower objective alone cannot
establish better motion.

## 13. Decisions left to measurement

The initial design keeps one support planner, one placement reference, constant
named masks and one spatial solve. Start with previous-tick feedback. Leave
new swing feedback and penalized recovery independently disabled until tested.
Select confidence thresholds, search size, penalties and cooldown from traces.
Prioritize intermittent stair input, the Run to CrouchWalk corridor transition
and a forced swing displacement followed by release. Include steady travel as
a control.

Reconsider same-tick coupling only if a reproducible case still fails after
validating ownership, geometry and controller stability. Try a bounded local
parameter fit inside that clip first. A second pose solve or a new global
variable needs a specific quality gain, performance measurements and derivative
tests. Keep arbitrary clip state outside the global optimization.
