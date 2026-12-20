# Tactical Bot Architecture (`Net/Bot/Tactical/`)

A modular, non-nested, agent-extensible AI architecture for MTile bots. Designed so future
contributors can add new spatial information (`ISensor`), new positional valuation terms
(`IEvalTerm`), new tactical behaviors (`IProposer`), or new synchronized aerial/movement
primitives (`IMoveTrack` / `IActTrack`) in a single self-contained file without editing the
core loop.

## Design goals & non-goals

- **Fairness contract preserved centrally** (see `Net/Bot/ONBOARDING.md`): raw `PlayerInput`
  only, strict 6-frame delayed opponent perception, aged projectiles (`>= 6` frames visible),
  live HUD HP, `<= 12` press edges/sec per button, deterministic seeded RNG, zero mutable
  statics, zero sim writes, DesktopGL + KNI/WASM compatible.
- **Zero nested simulation:** No cloning or rolling out `Simulation` inside `Poll()`.
  Instead, combines a local 2D `LocalGrid`, calibrated `NavGrid` / `JumpTable` reachability,
  4-pass Bellman space-value DP, read-only `BallisticProbes`, and a 2-ply Intent Matrix.
- **Existing bots untouched:** `Apex`, `Pivot`, `Bulldog`, `Ranger`, `Vanguard`, `Rampart`,
  `Citadel`, `Riposte`, and `Brawler` stay frozen as the permanent benchmark league.

## Pipeline (one `Poll` frame)

```text
BotView (strict 6f delayed opponent + live self/terrain)
  │
  ▼
1. ISensor[]        ─► writes typed facts onto BotBlackboard (cadence 1f..6f)
  │                    (CorePerception, LocalGrid, TacticalNavGraph, SpaceField, OpponentHabits)
  ▼
2. IProposer[]      ─► inspects Blackboard, emits 0..N TacticProposals
  │                    (Defense, Combat, CoordinatedAerial, BlockConstrain, Positional)
  ▼
3. IntentMatrix     ─► scores proposals across opponent replies (weighted by OpponentHabits)
   + IEvalTerm[]       via 0.65 * EV + 0.35 * WorstCase; arbitrates Reflex / Act / Move / Plan
  │
  ▼
4. Execution        ─► runs active IExecutor, TwoStepPlan, or synchronized (IMoveTrack + IActTrack)
  │
  ▼
5. IInputGuard[]    ─► SeedBarGuard → SpikeGuard → VoidGuard → HumanRateCapGuard
```

## Five extension points for future agents

| Want to add… | Implement | Register on `TacticalBrain` |
|---|---|---|
| New derived information (2D field, probes, reads) | `ISensor` + publish typed data on `BotBlackboard` | `brain.AddSensor(...)` |
| New positional/strategic preference | `IEvalTerm` (reads `TacticalState`) | `brain.AddEvalTerm(...)` |
| New tactical decision, block trap, or 2-step combo | `IProposer` (emits `TacticProposal`) | `brain.AddProposer(...)` |
| New reusable movement setup (RAR, wall-kick, etc.) | `IMoveTrack` | Pass in `CoordinatedProposal` |
| New reusable gesture/attack with pre-charge overlap | `IActTrack` / `IExecutor` | Pass in `TacticProposal` |

Every sensor, eval term, proposer, and guard has a `Name` and is automatically wired into:
- `brain.Set(name, bool on)` ablation knobs (works with `-knob` suffixes in eval harnesses)
- Automatic diagnostics (`Proposed`, `Chosen`, `Completed`, `Aborted`, `Dealt`, `Taken`).

## Key data structures (`Net/Bot/Tactical/Data/`)

1. **`LocalGrid`**: Reusable 40×24 tile window around the fight midpoint (`Solid`, `TileType`,
   `HostileSpike`, `FloorDist`, `RimLeft`, `RimRight`, `HazardDanger`, `VoidLaunchDanger`,
   `BackstopDist`).
2. **`GenericAStar`**: Zero-alloc reusable `AStar<TNode, TEdge>` and Dijkstra utilities.
3. **`TacticalNavGraph`**: Local stand-node graph extending `NavGrid` (`Jump`, `Climb`, `Build`)
   with `DoubleJump`, `AirDash`, `Breach` (dig 1–2 dirt/rot tiles), and `StepBlock` edges.
4. **`SpaceField`**:
   - Dual-source Dijkstra (`DistMe`, `DistOpp`, Voronoi control, safe escape mobility counts).
   - 4-pass Bellman value iteration (`ValMe`, `ValOpp`) propagating rim/corner risk and
     center/height value along graph edges.
   - Edge-sweep cut index (`BlockImpactMap`): uses `JumpTable` swept cells along opponent
     escape edges to rank buildable cells by mobility-cut and wall-slam backstop impact.
5. **`BallisticProbes`**: Read-only launch trajectory probes (wall-slam / spike / void checks,
   including hypothetical wall-solidification checks).
6. **`OpponentHabits`**: Exponentially-decayed conditional response table keyed by discrete
   fight situations (feeds Intent Matrix column weights).
