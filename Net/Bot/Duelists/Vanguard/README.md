# Vanguard: fort + garden

`VanguardBot.Create` (`DuelBot`), namespace `MTile.Net`. Brain in `VanguardBot.cs` (adapted
from `RampartBot`, same legacy selector and `RampartSense`), gardener in `VanguardPlant.cs`.
Tests: `MTile.Tests/Sim/BotManeuverDuelistVanguardTests.cs`. Play it:
`"BotOpponent": "Vanguard"` in `configs/game_config.json`.

Built 2026-11-20 as the strongest bot against the roster as it stood after the plants
branch and that day's balance pass (stone 12 HP / 4.0 per block, shorter dash, longer
launches). Measured under the SHIPPED configs, not the code defaults the test host runs on.

## Strategy

Under the shipped tuning the fort is the dominant style: Rampart beat every other roster
bot (96% of points) because approaching a spiked home column costs HP and its hit-and-run
melee wins the exchanges that follow. Nothing in the roster answered a fort, and nothing
answered a plant. Vanguard is therefore Rampart's fort with the one thing a fort cannot
answer added on top: **a spitter that out-ranges it.**

| Piece | What it does | Why |
|---|---|---|
| Rampart's kit, unchanged | spike moat, level crystal wave, wall-up, enclose, pulse, guard, slash/stab, hit-and-run backoff, breach | It is what wins melee and the approach; every A/B that took meter or time away from it lost points. |
| **Spitter** behind home | 0.25 HP shots every 1.5 s out to 20 tiles | The decisive piece. A fort that sits within 20 tiles is chipped to death and has no ranged answer; removing it drops the Rampart matchup back to even. |
| **Dirt block under the spitter** on stone | one dirt block (2 units), spitter on top | Plants root only in dirt. Without this the garden is dirt-arena-only. |
| **Hold / return to the garden** | no advance while a spitter of ours reaches the opponent; no push while it is still growing; a fort that got moved (respawn, relocation) goes back to a spitter the opponent is in range of | A spitter left behind does nothing. |
| **Thorns** ahead and behind (dirt only) | a self-growing spike carpet, ten cells for the price of two hand-placed spikes | Small gain vs Rampart. |
| **Snapper** in front (dirt only) | 0.7 HP bite on whoever steps into melee range | Small gain vs Rampart. |
| Moat waits for the spitter | the spike moat yields while the pool is short of a spitter that has a legal site, and at a spot the fort is about to leave | Otherwise the moat spends the whole pool at spawn and the spitter comes 15 s late. |
| 6-frame perception | Rampart runs 8 | League minimum. |
| `PlantStrikeManeuver`, `SiegeDodgeManeuver` | swing at an opposing plant in reach; step off a siege line | Shared maneuvers; cheap. |

Garden build order: spitter, thorns ahead, snapper, thorns behind. Everything is planted
through the raw gesture (F, number key, hold RMB for the 0.6 s channel, F back), only at the
fort, only with the opponent 8 to 16.5 tiles away and not swinging. The brain forces the
block bar back whenever the gardener is not mid-script.

## Tried and dropped

- Two or three spitters: no gain over one.
- Laying dirt for thorns and the snapper on stone: no gain (slightly worse).
- Fort that never gardens at spawn but always saves for the spitter first: worse on dirt
  arenas until the saving rule was limited to "a legal site exists".

## Fairness

Same contract as Rampart: opponent position / velocity / action / grounded / helpless out
of a delay ring (6 frames); HP from the HUD; own state, terrain and plants read live
(plants are rooted and in plain sight). Raw `PlayerInput` only, seeded `System.Random`,
no mutable statics. Offline only, like every bot.

## Known weaknesses

- On stone it is Rampart plus one spitter; the Rampart matchup there is the closest it has.
- It never plants a siege pod or a block-eater, never buries an opposing plant, and does
  not go and kill an opposing spitter that is out of its reach.
- Inherits Rampart's: the carpet only covers the floor; a wave is stopped by any wall.

## Results

See the table in `Plans/DUELIST_LEAGUE.md` ("Vanguard, 2026-11-20"). Reproduce with
`ROSTER_OUT=/tmp/r.txt dotnet test MTile.Tests -c Release --filter FullyQualifiedName~ZzzRosterEval`.
