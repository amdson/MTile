# Apex: adaptive all-range duelist

`ApexBot.Create` (`DuelBot`), namespace `MTile.Net`.
Files:
- `ApexBot.cs` — brain, reactive interrupt layer (including `ApexTntReact`), hybrid fort/footsies locomotion with fissure-crossing hop logic, human press-rate cap, seed-bar safety invariant.
- `ApexSense.cs` — 6-frame delayed opponent perception ring, habit model (aggression, camping, guard rate), live terrain/plant/aged-projectile/aged-`TntExplosive` sensing.
- `ApexCombat.cs` — `ApexParry` (melee + dash + aged spitter shots + aged thrown clods including chasing/terrain-contact detonations), `ApexClodDodge` (jump + air-dash evasion for airborne/unshieldable/charged clods), `ApexCrouchSlash`, `ApexStab` (quick armored + sweet-spot charged), `ApexGrab` (6f lunge guard-breaker + wall/spike throw), `ApexClodThrow` (surface peel + aimed outward/upward yank honoring push-blocking resistance + ballistic lead + plant sniping), `ApexBlockCharge` (safe-range tile charging for 2.56–3.52+ HP demolition clods), `ApexAirCombat` (`DownAirSlash` pogo + anti-air), `ApexDashPunish` (long-recovery + `BlockGrabAction` peeler punish + `GuardCharged` dash-in retaliate), `ApexRetreat`.
- `ApexFort.cs` — `ApexGarden` (SiegePod, Spitter, Thorns, Snapper, dirt-rooting on stone), `ApexSpikeMoat`, `ApexCoverWall` (crystal-wave kerb + spitter cover), `ApexFoamClear` (underfoot + ahead spike deletion), `ApexPlantBury` (1-block dirt burial), `ApexSiegeDodge` (non-freezing blast/lance exit), `ApexTntReact` (non-freezing blast evasion + early-fuse bat-away for live `TntExplosive`).
- Shared tactical maneuvers wired into Apex:
  - `Net/Bot/Maneuvers/AvalancheEdgePushManeuver.cs` (knob `avalanche`) — launches fast Foam waves to shove/carry rim-pinned & guarding opponents off-stage on void stages, sweeps the lip to edge-guard off-stage recoveries, and exploits Dirt wall-pocket pins / spike shoves / standoff disruptions on non-void arenas.
  - `Net/Bot/Maneuvers/ThornRotBreachManeuver.cs` (knob `thornbreach`) — deploys rooting thorns (`Num5` + `Shift+RMB` at close range, level `CrystalWave` at mid range) at the foot of player-built walls, towers, and over-void bridges, protects its own unrooted thorns from `BreachManeuver`, and smashes through -80% durability infested walls once rooted.

Tests: `MTile.Tests/Sim/BotManeuverDuelistApexTests.cs`, `BotManeuverVoidGuardTests.cs`, `BotManeuverAvalancheEdgeTests.cs`, `BotManeuverSpikeTerrainTests.cs` (`bot` group).

**Island version** (`ApexBot.CreateIsland`, roster name `ApexIsland`): the same brain with a `VoidGuard` (`Net/Bot/VoidGuard.cs`) for stages that have a kill plane (`Stage.VoidY`, e.g. `island`). The guard is a last-pass input filter: it stops walks, slides and dashes at the last column with floor, keeps `HomeX` on the stage, makes a drop behind count as a wall for spacing and retreats, and when the bot is airborne with no floor under its arc it takes over the input to recover (steer, double jump, air dash at the rim, climb the face). On a stage without a void it plays input-for-input like stock Apex. `Game1` substitutes it for `Apex` on any void stage. Tests: `BotManeuverVoidGuardTests`.

**Edge play** (island version only, `ApexBot.EdgePlay`; inert without a void). `ApexBot.UpdateEdge` fills `ApexSense` with the walkable distance to each rim, the distance from the target to the rim behind it, and whether the target is off stage. Four behaviours read it, each with an ablation knob (`ApexBot.Set`):
- `throw`: a grab with a rim within 16 tiles throws the victim off the stage, and a rim that close counts as a throw hazard for point-blank grabs.
- `home`: the fort column stays at least `HomeRimTiles` (10) in from either rim, so mid-range play happens at centre stage.
- `guard`: with the target off stage, walk to the rim they must come back over (the void guard stops Apex there).
- `pin`: a target off stage or with its back within 9 tiles of the rim raises the launching stab and the clod throw.

**Press** (`ApexBot.Press`, knob `press`; void stages only). `UpdatePress` counts frames in which the target is on stage, further than 4 tiles away and not closing. After `PressPatience` (45 frames) the home column moves to `PressGap` (8 tiles) in front of the target and loses its `HomeRimTiles` clamp, so Apex walks a retreating opponent down to the rim; within 9 tiles of the rim it holds `PressSpacing` (80 px, outside a grab lunge). While pressing, or while the target is off stage, the setup maneuvers (`ApexSpikeMoat`, `RampartCrystalWave`, `ApexBlockCharge`, `ApexGarden`) are skipped. Two related rules are always on for the island version: Apex stops `RimStandPx` short of a rim it is walking toward instead of pushing into the void guard, and `ApexClodThrow` digs its crater on the side away from the target (knob `behind`), so it does not pit the ground it is about to cross.

**Plants are off by default** for every bot (`BotRoster.PlantsByDefault = false`, 2026-12-15). `ApexBot.Plants` / `VanguardBot.Plants` / `BulldogBot.Plants` turn them back on per bot (set before the first `Poll`); the knob is `plants`. With planting off Apex no longer saves meter for a plant or waits for a garden before throwing clods and charging blocks. The Strategy table's garden row describes `Plants = true`.

## Results, 2026-12-16 (Group B gameplay update — shipped configs, Release `ZzzApexEdgeEval`)

After Group A/B mechanics landed (directional clod push-blocking peel resistance + 0.085 s shallow terrain grace, block-eating thorns with -80% infested durability, 4 satellite islands on `island`, `fractured_island` stepped slabs/fissures, and live `TntExplosive`):
- Default `ZzzApexEdgeEval` (`ApexIsland` vs `Ranger`, `Bulldog`, `Citadel`, seeds 1–2, both sides, 12 bouts per arena = 36 bouts):
  - `island` (with satellites): **12-0-0**, K/D **34 / 6** (void **23 / 1**), dmg 138.0 / 79.5; clods 104 / 109 thrown (**0** `BailPull`); `AvalancheEdgePushManeuver` 25 starts (3.7 dmg, 0.0 taken); `ThornRotBreachManeuver` 29 starts (0.2 dmg, 0.0 taken).
  - `garden_close`: **12-0-0**, K/D **27 / 7**, dmg 166.0 / 89.4; clods 96 / 98 thrown (**0** `BailPull`); `AvalancheEdgePushManeuver` 11 starts (6.2 dmg, 0.0 taken); `ThornRotBreachManeuver` 20 starts.
  - `plain_close`: **12-0-0**, K/D **31 / 7**, dmg 191.6 / 81.0; clods 87 / 89 thrown (**0** `BailPull`); `AvalancheEdgePushManeuver` 30 starts (7.0 dmg, 0.0 taken); `ThornRotBreachManeuver` 24 starts.
- Void-guarded 6-opponent `island` ablation (36 bouts, seeds 1–3, against `Ranger+void`, `Bulldog+void`, `Harrier+void`, `Riposte+void`, `Citadel+void`, `Vanguard+void` with upgraded satellite-aware `VoidGuard`):
  - Without `avalanche` or `thornbreach`: 33-0-3, K/D 26 / 1 (void 1 / 0), dmg 273 / 110 (note lower recovery islets absorb many ring-outs when opponents are also void-guarded).
  - Adding `thornbreach` alone boosted total damage (273 -> 292) and kills (26 -> 29, Citadel 5-0-1 with 5 kills vs 0 kills without).
  - Initial untuned `avalanche` (16-tile rim reach, 1.72 utility) fired 112 times and cannibalized clod throws & stabs (30-3-3, dmg 260); tightening `EdgeRimMaxPx` to 12 tiles, gating `EdgePush` on grounded targets, and prioritizing `EdgePush` over clods specifically against guarding targets (and `EdgeGuard` against below-lip recoveries) eliminated mid-stage interference while preserving full ring-out power.

## Results, 2026-12-15 (`ZzzApexEdgeEval`, shipped configs)

Press, plants off, same day. Against three scripted passive opponents (stand still, hold guard, back away and guard; five start columns each, 30 s, void-guarded): press off and crater in front 17 KOs, a KO in 10 of 15 bouts; crater behind 25 KOs, 15 of 15; crater behind plus press 22 KOs, 14 of 15. Against the six void-guarded roster bots (36 bouts): shipped 35-0-1, 113 / 7; without `press` 36-0-0, 120 / 9; without `behind` 36-0-0, 124 / 8. So the crater rule is what punishes a passive opponent; the walk-down itself measured neutral, because the clod already reaches a camper from 285 px. The rows below were measured with plants on.


Island, 36 bouts against six roster bots (Ranger, Bulldog, Harrier, Riposte, Citadel, Vanguard) each wrapped in a `VoidGuard` so they do not walk off by themselves:

| Build | W-D-L | Kills / deaths | of which void |
|---|---:|---:|---:|
| Apex without clods (how it played before the clod fix) | 29-0-7 | 66 / 42 | 21 / 38 |
| Apex, clod throw fixed | 35-0-1 | 98 / 37 | 12 / 34 |
| ApexIsland, edge play off | 35-0-1 | 81 / 9 | 15 / 7 |
| **ApexIsland** | 36-0-0 | 107 / 5 | 78 / 3 |

Ablating one edge behaviour at a time (measured on a build that still had a fifth rule, "never back up within 5 tiles of the rim", scoring 104 / 6; that rule was dropped because removing it gave the 107 / 5 above): without `throw` 71 / 9, without `home` 104 / 9 (void kills 41), without `guard` 98 / 7, without `pin` 105 / 6 (no measurable effect against bots).

Clod fix alone, Apex against Apex with `ApexClodThrow` disabled, 8 bouts per arena: `plain_close` 5-1-2, `garden_close` 8-0, `hall_close` 5-1-2, `hall_far` 8-0. Two identical Apex bots on the island mostly stand off, so mirror matches there say nothing.

The roster table below predates this work; the held-out rerun after it scored 319 / 320.
Play it: set `"BotOpponent": "Apex"` in `configs/game_config.json` (or pick **Apex** in the lobby dropdown).

## Strategy

Every previous roster bot specialized in one dimension and got exploited in another (fort bots lacked melee & anti-fort tools; footsies bots had no terrain/plant answers; rushdown bots walked into spikes and parries). Apex unifies the strongest mechanics across all ranges:

| Layer | Mechanism | Why it works |
|---|---|---|
| **Siege & Garden** (`ApexGarden`) | **SiegePod** (6 s growth, 120-tile 2-lane lance piercing 3 stone / 12 dirt, 1.6 HP + stun + launch), **Spitter** behind home (with a 1-tile dirt root on stone), plus **Thorns** & **Snapper** on dirt. | Destroys opposing forts, spitters, snappers, and spike carpets from across the arena while forcing fort bots off their home column. Requires ≥ 8.5 tiles of clear retreat behind the pod so Apex never self-blasts. |
| **Non-freezing siege dodge** (`ApexSiegeDodge`) | Exits imminent blast/lance footprints (2 s window, 1.6-tile margin), then immediately releases control once safe while locomotion/lunges refuse to step back in. | Avoids the stock `SiegeDodgeManeuver`'s 2-second motionless freeze that gave rushdown opponents free melee hits. |
| **Anti-fort & anti-plant** (`ApexFoamClear`, `ApexCoverWall`, `ApexPlantBury`) | Cheap **Foam** (0.35 meter/tile) overwrites opposing spikes directly underfoot and ahead; a 2-tall Dirt/Stone kerb shatters Crystal Waves and blocks opposing Spitter sightlines; 1 Dirt block buries an opposing plant in reach (`Dormant`). | Neutralizes spike carpets, crystal waves, and opposing spitters without draining the build pool. |
| **Footsies & Melee** (`ApexCrouchSlash`, `ApexStab`, `ApexGrab`, `ApexRetreat`) | `CrouchSlash` (0.40 HP, 1.45× reach ≈ 75 px, 6f hit-lag / 9f whiff-lag, 1-hit spike clear) at tip spacing; armored & sweet-spot charged `StabAction` (0.90–2.34 HP + launch into spikes/walls); 6f lunge `GrabAction` vs guards/blocks; `DownAirSlash` pogo overhead. | Out-ranges standing slashes, stays virtually unpunishable by counter-fighters, breaks guards, and converts hits into wall/spike slams. |
| **Clod offense & Charged nukes** (`ApexClodThrow`, `ApexBlockCharge`) | Paints a few exposed surface cells (never own footing or allied plant roots), then yanks the cursor out of the crater along the low ballistic arc to the led target at over 400 px/s. The clod auto-throws on break-out along that pull line (`GrabAutoThrowOnBreakout`), so the yank is the aim. Charges a surface tile at 180–270 px (`ApexBlockCharge`) for a charged clod. | Zero-meter 0.2 HP per block with a 48 px splash and a core launch. About two thirds of thrown clods hit a roster bot. |
| **Reactive defense** (`ApexParry`, `ApexClodDodge`, `ApexDashPunish` + interrupt layer) | `EscapeGrab`, `ApexSiegeDodge`, `ApexClodDodge`, `ApexCoverWall`, and `ApexParry` preempt non-defensive work. Parries slow melee wind-ups, dash-ins, combo follow-ups, AND incoming aged `SpitProjectile` / `LobbedAreaProjectile` shots (including chasing and terrain-contact detonation frames); jumps/air-dashes out of unparryable or charged clods; converts banked `GuardCharged` into `GuardRetaliateAction` dash-ins. | Turns opposing pokes, spitters, and thrown clods into zero-damage parries and 0.60 HP stunning counters while safely evading lethal charged blasts. |

## Fairness contract

Follows the duelist league rules (`Plans/DUELIST_LEAGUE.md`):
- **Raw `PlayerInput` only** — all attacks, builds, and plantings go through human gestures.
- **6-frame delayed opponent perception** (`ApexSense.ReactionFrames = 6`, matching Bulldog/Ranger/Vanguard); opponent HP is read from the HUD. Projectiles (`SpitProjectile`, `LobbedAreaProjectile`) are gated on being visible for ≥ 6 frames before reacting.
- **Human press-rate cap** — press edges on LMB, RMB, and Space are capped at ≤ 12/s (≥ 5 frames apart).
- **Deterministic & offline-only** — seeded `System.Random`, zero mutable statics, zero sim edits.
- **No stalling** — relocates toward passive opponents and pushes into melee after `QuietFrames` (4.5 s) without damage.

## Roster results, before 2026-12-15 (shipped configs, `ZzzRosterEval`)

Held-out seeds **11–14** (never tuned on; tuned on seeds 1–4), 5 arenas (`hall_close`, `hall_far`, `plain_close`, `garden`, `garden_close`), both spawn sides, 40 bouts per opponent (**320 bouts total**):

| Opponent | Apex score | Win share | HP dealt – taken |
|---|---:|---:|---:|
| **Vanguard** | 40.0 / 40 | 100.0% | 626 – 147 |
| **Bulldog** | 40.0 / 40 | 100.0% | 684 – 188 |
| **Harrier** | 40.0 / 40 | 100.0% | 653 – 184 |
| **Citadel** | 40.0 / 40 | 100.0% | 654 – 155 |
| **Riposte** | 40.0 / 40 | 100.0% | 661 – 199 |
| **Brawler** | 40.0 / 40 | 100.0% | 602 – 192 |
| **Rampart** | 39.5 / 40 | 98.8% | 633 – 170 |
| **Ranger** | 39.0 / 40 | 97.5% | 547 – 267 |
| **Total** | **318.5 / 320** | **99.5%** | **5,060 – 1,502** |

By arena (held-out seeds 11–14): `hall_close` 100%, `hall_far` 100%, `plain_close` 100%, `garden_close` 100%, `garden` 98%.

Reproduce:
```bash
ROSTER_CHALLENGER=Apex ROSTER_SEEDS=11-14 ROSTER_OUT=/tmp/apex_heldout.txt \
  dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter FullyQualifiedName~ZzzRosterEval
```
