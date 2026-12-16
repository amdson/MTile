# Building a strong bot: onboarding for agents

Read this before you try to make a player AI stronger. It is the working method and the
traps, learned mostly on Apex (2026-12). Architecture is in [`Net/MAP.md`](../MAP.md); the
rules of the league are in [`Plans/DUELIST_LEAGUE.md`](../../Plans/DUELIST_LEAGUE.md); the
strongest worked example is [`Duelists/Apex/`](Duelists/Apex/README.md).

## 1. What a bot is

- An `IRemoteInputSource`: `Poll(Simulation, frame)` returns one raw `PlayerInput` per
  step. The bot presses the same buttons a human does and aims with the same cursor.
- Offline only (no rollback), so a bot may hold ordinary mutable state. It must be
  deterministic: one seeded `System.Random`, no statics, no sim writes.
- A brain is a list of `BotManeuver`s (`Score` / `Begin` / `Step` / `Abort`). The highest
  score starts; `Step` writes input until it returns false. Locomotion runs underneath
  unless the maneuver sets `OwnsLocomotion`.
- Last-pass input filters run after the brain and can veto what it pressed: `SpikeGuard`
  (opposing spikes) and `VoidGuard` (stages with a kill plane).
- Two brain styles exist. Legacy: your own `Poll` loop with an argmax over maneuvers
  (Apex, Rampart, Vanguard, Riposte, Citadel, Brawler). Controller: `BotController` with
  stances and bets (Bulldog, Harrier, Ranger). Either can be strong; Apex is legacy.
- Register a new bot in `BotRoster.cs`, and in `ZzzRosterEval.Roster` if it should be
  measured against the field.

## 2. Fairness contract (non-negotiable)

1. Raw `PlayerInput` only. No calling actions, no editing game code to help the bot.
2. Everything about the opponent comes through a view at least 6 frames old
   (`BotView.TargetPos`, `TargetAction`, ...). Never read `v.Target`'s live fields. HP is
   allowed live (it is on the HUD). Projectiles must have been visible 6 frames.
3. At most about 12 press edges per second per button.
4. No stalling: a bot that is not being hit must go and fight.
5. Deterministic for a given seed.

If you find the game itself makes something impossible for the bot, say so; do not patch
the sim to suit it.

## 3. Learn the mechanic before scripting it

The largest single gain on Apex came from discovering that its clod throw **had never
completed once**. The gesture had changed (`GrabAutoThrowOnBreakout` launches the clod
when the cursor breaks the tether) and the old carry-then-swipe script silently did
nothing. The bot still won, so nobody noticed.

- Read the action's source and the config values it reads before writing a maneuver.
  Movement and combat numbers live in `configs/movement_config.json` and `FrameData` in
  `Character/Action/ActionStates.cs`; code defaults are often not what ships.
- Give every nontrivial maneuver completion counters (`Thrown`, `BailNoGrab`, ...) and
  look at them. A maneuver that starts 140 times and deals 0 is broken, not unlucky.
- The brain keeps `Starts` and `Dealt` per maneuver. Print them after a batch of bouts
  and read the list top to bottom. This is the cheapest diagnostic you have.

## 4. Measuring

Strength claims come from Release runs on shipped configs, nothing else.

```bash
# Field strength: held-out seeds, 5 arenas, both sides
ROSTER_CHALLENGER=Apex ROSTER_SEEDS=11-14 ROSTER_OUT=<scratch>/out.txt \
  dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter FullyQualifiedName~ZzzRosterEval

# One build's per-maneuver usage, or A against B with knobs turned off by "-knob"
APEX_MODE=diag APEX_A=ApexIsland APEX_ARENAS=island APEX_SEEDS=1,2,3 \
  dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter FullyQualifiedName~ZzzApexEdgeEval \
  --logger "console;verbosity=detailed"
```

Rules that were each learned by getting a wrong answer first:

- **Load shipped configs.** The test host runs code-default tuning. Call
  `ZzzRosterEval.LoadShippedConfigs()` in any harness that measures strength.
- **Tune on seeds 1-4, report on 11-14.** Never look at held-out seeds while tuning.
- **Both spawn sides, several arenas.** Arena geometry decides a lot.
- **Mirror matches lie.** Two copies of the same bot tend to stand off (identical Apex
  bots on `island`: 0 kills). One edge-play A/B went 12-0, then 6-6, then 20-20 as the
  seed set grew. Measure a change against the roster, not against the previous self.
- **Know your noise.** Over 36 bouts, 113/7 against 120/9 kills/deaths is the same
  result. Do not ship or drop a feature on a gap that size, and say so when you report.
- **Seeds may not vary what you think.** Some setups come out identical across seeds
  (the same line repeated eight times is one sample). Vary start positions too.
- **Ablate one thing at a time.** Give each behaviour a knob (`ApexBot.Set("throw",
  false)`) so you can turn it off alone. Without `throw`, island kills fell 107 to 71;
  without `pin`, nothing moved. You cannot know which features carry weight otherwise.
- **Expect to be wrong.** The "press" (walk a camper to the rim) was built to punish
  passive play and measured neutral. The real fix was found in a trace. A rule that
  sounded right ("never back up near the rim") measured slightly worse and was removed.
- Zzz harnesses are hand-run and slow. A hand-written `--filter` on anything else needs
  `&FullyQualifiedName!~Zzz`. Regression tests are `scripts/test-group.py bot`.

## 5. Read a trace

Aggregates tell you something is off; a trace tells you what. Print one line every 20
frames: both positions in tiles, HP, movement state, action, the active maneuver, the
brain's target column, and the buttons held. Run it against an opponent that stands
still. Things found this way in an afternoon:

- Apex dug clods out of the ground in front of itself, walked into the crater, and
  crouch-slashed the pit wall for 15 seconds.
- At the rim it pushed into the void guard, read the blocked walk as "stuck", and hopped
  in place.
- With the opponent off stage and recovering, it stopped to build spikes.
- Idle (no maneuver) 56% of frames against a passive opponent.

Never launch the game window to check a bot. Headless runs and text only.

## 6. Scratch opponents

Three ten-line scripted inputs (stand still, hold guard, back away and guard) are enough
to expose passivity bugs, and they belong in a scratch `Zzz*` file you delete afterwards.
Do not build a training opponent, a benchmark suite, or a learner unless asked; measure
against the roster.

## 7. What actually wins in this game

- **Use every range.** Each specialist in the roster loses to something. Apex wins by
  having an answer at each distance, not by doing one thing better.
- **Clods are free damage.** No meter, 0.2 HP per block with splash, reach about 285 px.
  Aim by solving the low ballistic arc to a led target. Dig the crater where you will
  not need to walk.
- **Position is a weapon where the stage has one.** On `island`, a grab near a rim
  throws the opponent off: most of Apex's kills there are ring-outs. Hold centre, treat
  a drop behind you as a wall, and guard the rim an opponent must recover over.
- **Reactive defence preempts everything.** Parry, grab escape and dodges interrupt
  whatever else is running. A bot that finishes its build while being hit loses.
- **Setup is for quiet moments.** Spikes, walls and charges are skipped while pressing
  or edge-guarding.
- **Do not freeze.** Any maneuver that holds still for seconds is a free hit for a
  rushdown opponent. Leave danger, then hand control back.
- **Respect your own hazards.** Check line of sight before a melee swing, and never
  paint the cell you stand on.
- **Plants are off** for all bots by default (`BotRoster.PlantsByDefault`). Do not make
  a strategy depend on them, and gate anything that waits for a plant on the bot's
  `Plants` flag.

## 8. Stage awareness

A stage with `Stage.VoidY` kills anything that falls past it. A bot with no
`VoidGuard` walks and dashes off by itself, which makes every measurement on that stage
meaningless (wrap roster opponents with the `+void` suffix in `ZzzApexEdgeEval`).
`Game1` swaps `Apex` for `ApexIsland` on void stages; a new bot needs the same
treatment. On a stage without a void the guarded bot must play input-for-input like the
unguarded one, and there is a parity test for that (`BotManeuverVoidGuardTests`).

## 9. Reporting

- State the bouts, seeds, arenas and opponents behind every number.
- Report features that did not help, and what you removed.
- A test that goes red because behaviour changed is a finding. Check BACKLOG.md section 5
  before assuming you broke it, and do not retune a test to make a strength change pass.
- Update the bot's README with dated results. Do not commit unless asked.
