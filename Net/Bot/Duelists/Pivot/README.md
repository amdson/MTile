# Pivot

Pick **Pivot** in the offline bot list, or set `"BotOpponent": "Pivot"` with
`"SpawnSecondPlayer": true` in `configs/game_config.json`. A stage can override the
opponent. The default stays Apex. On a stage with a kill plane Pivot automatically
uses `VoidGuard`. For the toughest opponent on `island`, pick **Apex Island**.

## How it fights

Pivot shares [Apex](../Apex/README.md)'s senses, defensive interrupts, attack pacing
and terrain tools. Its own plan answers two questions each frame.

* **Where can I stand when my next attack starts?** Estimate the gap from the
  opponent's delayed movement. Give a stab more room than a slash. Step in when a
  guard, missed swing or nearby rim offers an opening. Score nearby columns for
  height, headroom, sightlines, spikes, siege blasts and room to back up. Prefer
  digging behind the approach. After two seconds without dealing damage, close
  in. Leave a ledge that puts the opponent below swing height.
* **What can still connect?** Dash to catch a fleeing opponent or cross a long
  hall. Save standing follow-ups for targets still in reach, grab guards and skip
  uphill sweeps. A visible block grab buys a brief pause at throwing range so
  Pivot can parry the incoming clod. After throwing its own clod, hold through
  the short-click window to avoid queuing an accidental slash.

The bot only emits `PlayerInput`. It waits six frames for opponent history, uses
live HUD health and only reacts to projectiles after six visible frames. The
final filter spaces button presses at least five frames apart, including inputs
from spike and void protection. Plants follow `BotRoster.PlantsByDefault` (off).

## Held-out evaluation, 2026-12-15

Release, shipped configs, seeds 11–14, both spawn sides, 60 seconds per bout.
More KOs wins. A tie goes to the bot ahead by at least 0.5 HP dealt, otherwise
each gets half a point. Repeated outcomes across seeds reduce the effective
sample size. These matches measure play against bots.

### Five standard arenas

`ZzzRosterEval` ran 680 bouts. Pivot earned **351/360 points** (349 wins, 4
draws, 7 losses). Apex earned 327.5/360. The direct match accounted for most of
the difference.

| Pivot vs Apex | Wins | Draws | Losses | KOs for / against |
|---|---:|---:|---:|---:|
| `hall_close` | 8 | 0 | 0 | 15 / 3 |
| `hall_far` | 8 | 0 | 0 | 16 / 8 |
| `plain_close` | 7 | 0 | 1 | 12 / 9 |
| `garden` | 2 | 4 | 2 | 8 / 10 |
| `garden_close` | 4 | 0 | 4 | 19 / 16 |
| **Total** | **29** | **4** | **7** | **70 / 46** |

Each also faced Vanguard, Ranger, Bulldog, Harrier, Rampart, Citadel, Riposte
and Brawler 40 times each on those arenas. Pivot won all 320 with 1,199 KOs and
193 deaths. Apex went 318–1–1 with 900 KOs and 97 deaths. Pivot's pressure
produced more KOs in both directions. The difference in points against those
eight opponents is too small to establish an advantage.

### Island

`ZzzApexEdgeEval` counted actual KO events. Opponents used their own island
protection or the harness's `+void` wrapper.

| Matchup | Bouts | W–D–L | KOs for / against | Ring-outs for / against |
|---|---:|---:|---:|---:|
| Pivot vs ApexIsland | 8 | 0–0–8 | 0 / 40 | 0 / 40 |
| Pivot vs seven guarded bots | 56 | 51–0–5 | 163 / 31 | 88 / 14 |
| ApexIsland vs the same seven | 56 | 56–0–0 | 168 / 6 | 132 / 5 |

Pivot lost four bouts to Riposte and one to Ranger. It swept Bulldog, Citadel,
Vanguard, Rampart and Brawler. Against ApexIsland all four seeds repeated the
same 0–6 and 0–4 KO results by side. Ring-outs are the main weakness.

Across Pivot's 64 island bouts, 253 of 257 pursuit attempts entered a dash,
251 of 372 standing taps registered a connection and 54 started the third swing.
The clod script recorded 996 throws in 1,070 starts. These are execution
counters. The brain credits damage to the most recent maneuver, which can
change while a projectile is in flight.

### Sensitivity to starting position

In a separate check on seed 11, P2 started 2, 4, 6 or 8 tiles to either side
of the usual spawn. Respawns stayed at their normal locations. Both bots
played each side for 60 seconds at each offset. Pivot went **53–4–23** against
Apex across the five standard arenas (80 bouts) and **8–0–8** against
ApexIsland on `island` (16 bouts). The standard-arena advantage held up.
The island matchup depended heavily on the opening positions.

## What changed during tuning

All comparisons below used the same Release configs, five standard arenas,
both spawn sides and 60-second bouts. Only seeds 1–4 were used for tuning.

* On seeds 1–2 the first build scored 6/20 points against Apex. Traces exposed
  early guards and unintended swings after clod throws. Allowing extra block
  charging during lulls later scored 9/20 against Apex compared with 16/20
  with charging restricted. Both builds swept Ranger, Vanguard and Bulldog
  (60 bouts each). The extra charging rule was removed.
* Against Apex, Vanguard and Ranger on seeds 1–2 the final build scored 55/60.
  Disabling moving spacing scored 53.5, disabling the close-in rule 54,
  dodging charged clods 56 and restoring the earlier guard timing 57. On seeds
  3–4 an earlier build scored 55/60 with or without the direct-hit shield aim
  correction and 56/60 without rapid repeat throws. Those small differences
  give no clear evidence of a win-rate gain from any single rule.
* A separate 30-second check varied P2's first spawn by −8, −4, 0, 4 or 8 tiles.
  Pivot played P1 (bot seed 3) against idle, hold-guard and back-away-with-guard
  inputs, with void protection. Before the ledge fix it could stand above an
  opponent for most of a bout. Afterward it scored at least one KO in all
  15 `plain_close` and 15 `island` bouts. Holding guard can yield the same
  outcome as standing still.

## Reproduce

Run the harnesses separately so each can load the shipped tuning. Use
`APEX_A=ApexIsland` and omit ApexIsland from the opponent list for the island
reference row.

```sh
ROSTER_CHALLENGER=Pivot,Apex ROSTER_CHAL_VS_CHAL=1 ROSTER_SEEDS=11-14 \
  ROSTER_OUT=/tmp/pivot-results.txt dotnet test MTile.Tests/MTile.Tests.csproj \
  -c Release --filter FullyQualifiedName~ZzzRosterEval

APEX_MODE=diag APEX_A=Pivot APEX_ARENAS=island APEX_SEEDS=11,12,13,14 \
  APEX_OPPS=ApexIsland,Ranger+void,Bulldog+void,Riposte+void,Citadel+void,Vanguard+void,Rampart+void,Brawler+void \
  dotnet test MTile.Tests/MTile.Tests.csproj -c Release \
  --filter FullyQualifiedName~ZzzApexEdgeEval --logger 'console;verbosity=detailed'
```

For a single change use `PivotBot.Set("spacing", false)` or a challenger name
such as `Pivot-spacing`. With `ROSTER_CHALLENGER=Pivot,Pivot-spacing` and
`ROSTER_BOTS=Pivot,Pivot-spacing,Apex,Ranger,Vanguard`, leave
`ROSTER_CHAL_VS_CHAL` unset to compare both against the field on tuning seeds.
Pivot accepts `spacing`, `terrain`, `close`, `pursuit`, `punish`, `slash`, `dig`,
`drag`, `repeat`, `read`, `parry`, `lead` and `core`. Run the regressions with
`python3 scripts/test-group.py bot -c Release`.
