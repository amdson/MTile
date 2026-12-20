# AstraEdge

Use `AstraEdgeBot.Create(self, seed)` with the duel convention of −1 for P1 and 0 for P2.
The bot depends on the shared bot library in this tree. The roster entry and
evaluation hooks are optional when copying this directory.

## Decisions

* The controller estimates the gap at the next opening from six-frame-old samples.
  It presses toward a cornered target, declines retreats into a drop, and leaves
  time to parry when it sees a peel. Shared Apex defenses, Pivot's standing
  slash and pursuit, and the spike and void guards run alongside the new moves.
  The final output filter keeps a five-frame deadline for every button across lives.
* EdgeBuild lays supported dirt across short gaps and puts a stone column on
  the inside of a rim or depression. Spike strips go on likely escape and
  landing cells ahead of contact, allowing for the 75-frame arming delay.
  All three use Shift + RMB. The picker maps stone to 1, dirt to 2 and spikes to 5.
* EdgeSling peels a thin strip of exposed ground or reuses a stone wall after
  it has served as cover. It leads a low arc using mass-dependent launch speed.
  The shared Apex clod script handles other dig sites.
* EdgeWave seeks a buried run-up behind the projected point of contact.
  It launches foam with the shared avalanche launcher, including on remote
  shelves. The temporary surface can also help a recovering opponent.
* EdgeThrow searches both ways past craters for open shafts and outer drops.
  The hand lifts and swipes through a chosen trajectory. A short seam can
  take a downward throw, a farther wing needs a flatter shot. If neither
  works, the alternatives are a friendly spike, a wall, or a lifted floor slam.
  The seeded random stream breaks close directional choices.

## Reproduce the tuning run

Run the hand harness in isolation with the worktree's roster and evaluation changes.
It loads shipped tuning, swaps sides, and scores 3,600 frames per bout. A tie
on KOs goes to the side dealing at least 0.5 more HP.

```sh
APEX_A=AstraEdge APEX_ARENAS=island,fractured_island APEX_SEEDS=1,2,3,4 \
APEX_OPPS=Pivot,ApexIsland,Ranger+void,Bulldog+void,Citadel+void,Riposte+void,Rampart+void,Vanguard+void \
dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter FullyQualifiedName~ZzzApexEdgeEval --logger 'console;verbosity=detailed'

APEX_MODE=verify dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter FullyQualifiedName~ZzzApexEdgeEval --logger 'console;verbosity=detailed'
```

The verification mode compares same-seed controllers on each observation, checks
sample delay, projectile visibility and all button edges, and tests activity and
pacing. One case supplies walking input to the simulation until a ring-out while
continuing to sample the controllers, so the edge check spans an own respawn.

## Release results on 2026-12-19

The tuning run used seeds 1–4 and both sides against the eight opponents above.
The harness counted 32 bouts per seed. Of 126 wins, 34 used the damage
tiebreaker in bouts without a KO. There were 96 distinct printed bout results
after removing seed labels, including just four each for Pivot and ApexIsland.
These tuning results give limited evidence about generalization.

| Arena | W–D–L | KOs | VoidKills | Deaths | Void deaths |
| --- | --- | ---: | ---: | ---: | ---: |
| island | 64–0–0 | 58 | 25 | 0 | 0 |
| fractured_island | 62–0–2 | 65 | 40 | 2 | 1 |
| Combined | 126–0–2 | 123 | 65 | 2 | 1 |

| Opponent | W–D–L | KOs | VoidKills |
| --- | --- | ---: | ---: |
| Pivot | 16–0–0 | 12 | 4 |
| ApexIsland | 16–0–0 | 12 | 12 |
| Ranger+void | 15–0–1 | 15 | 9 |
| Bulldog+void | 16–0–0 | 18 | 10 |
| Citadel+void | 16–0–0 | 18 | 7 |
| Riposte+void | 16–0–0 | 21 | 12 |
| Rampart+void | 15–0–1 | 12 | 6 |
| Vanguard+void | 16–0–0 | 15 | 5 |

| Arena | Stone | Dirt | Spike tiles | Waves | Grab latches | Throw entities | Clods |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| island | 416 | 11 | 474 | 424 | 111 | 109 | 1972 |
| fractured_island | 703 | 304 | 544 | 422 | 172 | 170 | 1460 |
| Combined | 1119 | 315 | 1018 | 846 | 283 | 279 | 3432 |

Stone and dirt count paid tiles for walls and gap crossings. The harness infers
accepted placements from the change in BuildMove divided by material cost during
BlockPlaceAction. Some sprouts may subsequently break. Waves count distinct
non-crystal MassBalls. Throw entities include slam handoffs. VoidKills count
all opposing deaths below the kill plane regardless of the last move.

Across the same 128 bouts, opponents lost approximately 93.02 HP on 202 spike
contact frames and 28.16 HP on body-hit frames from clods peeled from owned
stone. There were 242 such launches. The observer credited 83.21 HP of crush
damage during grabs or within 42 frames of throws and 47.76 HP within 80 frames
of waves. The separate wall window received no direct crush credit. These
timing estimates can include simultaneous hits and miss lethal damage when
respawns reset HP immediately. They should not be summed as causal attribution.

A separate seed-1 check on plain_close against the same opponents on both sides
finished 16–0–0 with 44 KOs and 7 deaths. The two void arenas had no held-out runs.
