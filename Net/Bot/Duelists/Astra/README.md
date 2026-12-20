# Astra

Copy this directory into `Net/Bot/Duelists/` and register `AstraBot.Create` for both ground and void stages. The constructor takes `(seed, selfIndex)`. The duel factory takes `(self, seed)`. All four C# files compile in the game assembly, including the Web build, so they can use the internal members of `ApexSense` and `BarrierPlanner`.

## How it plays

* **AstraBot** waits for six complete frames of history before moving. It predicts short-term separation from delayed samples and reserves the next few frames for a likely projectile when it sees a block grab. Guard aim follows the velocity of an aged incoming clod. A click is held for its press frame, then released before the next decision. Throws follow the action that actually started. Attack pacing sets both per-attack cooldowns and a shared gap. A final filter limits all 16 Boolean input fields, including R and P, after terrain protection. Its clocks persist across lives.
* **AstraSling** starts at a seam between two surface tiles. On stone the short pull can detach just the top pair. On suitable dirt it sweeps a deeper pair of columns before the surface pair for a six-block launcher. It leads the shot with a low ballistic arc. Against a distant opponent it can stop digging and dash over intact ground.
* **AstraThrow** tracks the latch by Astra's own action variables. It lifts the victim and swipes down for impact damage, or throws outward near a drop. It favors slams over throwing across a jumpable crack.
* **AstraCrossing** checks for a landing before scheduling jump, double jump and dash. The crossing owns steering while in progress. This keeps a midair recovery prediction from turning Astra back before the planned dash. For longer gaps it requests supported dirt extensions one cell at a time. Only solid floor counts as walkable.

All movement, building, strikes and throws are raw input. The controller owns a seeded random stream but currently makes deterministic choices without sampling it. Identical opening situations can repeat across seeds. The bot uses no opponent identity, stage name or seed to select strategies.

## Tuning results, 2026-12-19

Release, shipped configs, seeds 1–4, both sides, 3,600 frames per bout. Each arena has ten opponents and eight bouts per opponent. A KO tie is decided by a damage advantage of at least 0.5 HP. A draw counts as half a point.

| Arena | W–D–L | KOs for / against | Ring-outs for / against |
|---|---:|---:|---:|
| hall_close | 75–5–0 | 318 / 87 | — |
| hall_far | 76–3–1 | 288 / 84 | — |
| plain_close | 80–0–0 | 315 / 96 | — |
| garden | 80–0–0 | 307 / 68 | — |
| garden_close | 80–0–0 | 340 / 67 | — |
| island | 80–0–0 | 214 / 19 | 35 / 0 |
| fractured_island | 75–1–4 | 162 / 17 | 26 / 7 |

The standard run used the roster evaluator's damage counter. The void run counted KO events. Both used Pivot and eight other opponents (Brawler, Harrier, Ranger, Bulldog, Riposte, Vanguard, Rampart and Citadel). Those eight used the evaluator's +void wrapper on void stages. Apex played on the five standard arenas and ApexIsland played on both void stages.

Astra went 56–0–0 against Pivot, 32–8–0 against Apex and 16–0–0 against ApexIsland. Astra's only standard loss came against Vanguard on hall_far. All four void losses were on fractured_island, three against Rampart and one against Ranger. These are tuning results with repeated outcomes across seeds. They do not estimate unseen-seed performance.

An early version aimed long throws from deep inside the island and often sent the opponent safely onto another platform. Restricting outward throws, extending walkable floor and steering toward a checked landing kept the fight going. On standard stages, limiting long-range digging during a chase and keeping short-range shots available improved the score against Pivot, Apex and Vanguard from 109 to 115 points over 120 bouts. That comparison used all five standard arenas and the same seeds and sides.

## Reproduction

These commands use the optional roster and evaluator wiring in this worktree. Run the harnesses separately so each loads the shipped configs.

```sh
dotnet build --no-restore -c Release -m:1 -nr:false MTile.Tests/MTile.Tests.csproj
APEX_MODE=check APEX_SEEDS=1 dotnet test MTile.Tests/MTile.Tests.csproj --no-build -c Release --filter FullyQualifiedName~ZzzApexEdgeEval --logger 'console;verbosity=detailed'
ROSTER_CHALLENGER=Astra ROSTER_SEEDS=1-4 ROSTER_OUT=/tmp/astra-results.txt dotnet test MTile.Tests/MTile.Tests.csproj --no-build -c Release --filter FullyQualifiedName~ZzzRosterEval
APEX_A=Astra APEX_ARENAS=island,fractured_island APEX_SEEDS=1,2,3,4 \
  APEX_OPPS=Pivot,ApexIsland,Brawler+void,Harrier+void,Ranger+void,Bulldog+void,Riposte+void,Vanguard+void,Rampart+void,Citadel+void \
  dotnet test MTile.Tests/MTile.Tests.csproj --no-build -c Release --filter FullyQualifiedName~ZzzApexEdgeEval --logger 'console;verbosity=detailed'
```
