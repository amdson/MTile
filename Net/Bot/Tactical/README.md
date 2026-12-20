# Modular Tactical Bot Framework (`MTile.Net.Tactical`)

A decoupled, deterministic, human-fair bot architecture (`TacticalBrain` + `TacticianBot`) designed for rapid experimentation, ablation, and adding new combat/spatial skills in a single file.

## Fairness & Engineering Invariants
- **Strict 6-frame delayed opponent perception**: all opponent reads go through `ctx.Sense` / `v.TargetPos` / `v.TargetVel` / `v.TargetAction` (`ApexSense.WaitForHistory = true`). Never read live `v.Target` body/action state.
- **Zero mutable statics, zero sim writes**: all per-bot state lives on the instance or `BotBlackboard`; randomness uses `v.Rng`.
- **Input fairness**: `SeedBarGuard -> SpikeInputGuard -> VoidInputGuard -> HumanRateCapGuard` (14-button 12 presses/s cap runs last).

## The 5-Seam 60 Hz Tick Loop (`TacticalBrain.Poll`)
1. **Perceive & Sensors (`ISensor`)**: `ApexSense.Record` updates the 6f ring. Enabled sensors run on their `CadenceFrames` (`LocalGrid` 2f -> `TacticalNav` 4f -> `SpaceField` 4f -> `OpponentHabits` 1f) and publish typed data into `BotBlackboard`.
2. **Propose (`IProposer`)**: Each enabled proposer inspects `BotContext` and appends `TacticProposal`s on one of 4 `ResourceChannel`s (`Move`, `Act`, `ActAndMove`, `Reflex`), optionally with a 4-column `OpponentReply` matrix (`RushAttack`, `GuardParry`, `JumpCross`, `BackoffZone`).
3. **2-Ply Intent Matrix (`IEvalTerm`)**: Each proposal is scored across `IEvalTerm[]` weighted by `ReplyWeightProvider` (`OpponentHabits`):
   `Score = (1 - RiskAversion) * EV + RiskAversion * WorstCase`.
4. **Arbitrate & Execute (`IExecutor`)**:
   - `Reflex` preempts lower-priority/non-reflex executors immediately.
   - `Act` / `ActAndMove` starts when idle and `score > ActionThreshold`.
   - `Move` runs `NavMoveExecutor` whenever no active executor claims locomotion.
   - Supports `ManeuverExecutor`, `BuildCellsExecutor`, `CoordinatedExecutor` (parallel `IMoveTrack` + `IActTrack`), and `TwoStepExecutor` (Setup -> premise check -> Payoff).
5. **Input Guards (`IInputGuard`)**: Safety & fairness filters finalize `PlayerInput`.

## Extending in 1 File
- **Add an `ISensor`**: Implement `ISensor`, publish a data class via `ctx.Board.GetOrCreate<MyData>()`, and call `AddSensor(...)` in `TacticianBot`.
- **Add an `IEvalTerm`**: Implement `IEvalTerm` (`Name`, `Weight`, `Evaluate(in TacticalState s, BotContext ctx)`) and call `AddEvalTerm(...)`.
- **Add an `IProposer`**: Implement `IProposer`, emit `TacticProposal`s with a distinct `Tag` and `CooldownFrames`, and call `AddProposer(...)`.
- **Add a Synchronized Aerial/Combo Skill**: Implement `IMoveTrack` (`FramesToEnvelope`, `InEnvelope`, `Step`) + `IActTrack` (`ChargeLeadFrames`, `CanStillConnect`, `Step`), pair them in `new CoordinatedExecutor(name, move, act)` (with automatic charge overlap and zero-lag bailout), and emit from a proposer.

## Ablation Knobs (`Set(knob, false)` / `-knob`)
`TacticalBrain.Set(name, on)` toggles **any** `ISensor`, `IEvalTerm`, `IProposer`, proposal `Tag`, or `IInputGuard` by name (case-insensitive). `TacticianBot` adds friendly aliases:
- `-spacefield`, `-blockconstrain` / `-blocks`, `-aerials`, `-habits`, `-intentmatrix`
- `-clod`, `-avalanche`, `-thornbreach`, `-void`, `-spikes`, `-edge`

## Diagnostics (`brain.Stats`)
Every proposal `Tag` automatically tracks `ProposalStats`:
- `Proposed`: frames the tag was emitted and passed cooldown/pacing checks
- `Chosen`: times selected and started
- `Completed` / `Aborted`: clean finishes vs hit/preempt/bailout aborts
- `Dealt` / `Taken`: HP deltas credited while active (and within 90f follow-through)
