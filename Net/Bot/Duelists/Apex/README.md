# Apex: adaptive all-range duelist

`ApexBot.Create` (`DuelBot`), namespace `MTile.Net`.
Files:
- `ApexBot.cs` — brain, reactive interrupt layer, hybrid fort/footsies locomotion, human press-rate cap, seed-bar safety invariant.
- `ApexSense.cs` — 6-frame delayed opponent perception ring, habit model (aggression, camping, guard rate), live terrain/plant/aged-projectile sensing.
- `ApexCombat.cs` — `ApexParry` (melee + dash + aged spitter shots + aged thrown clods), `ApexCrouchSlash`, `ApexStab` (quick armored + sweet-spot charged), `ApexGrab` (6f guard-breaker + wall/spike throw), `ApexAirCombat`, `ApexDashPunish`, `ApexRetreat`.
- `ApexFort.cs` — `ApexGarden` (SiegePod, Spitter, Thorns, Snapper, dirt-rooting on stone), `ApexSpikeMoat`, `ApexCoverWall` (crystal-wave kerb + spitter cover), `ApexFoamClear` (underfoot + ahead spike deletion), `ApexPlantBury` (1-block dirt burial), `ApexSiegeDodge` (non-freezing blast/lance exit).

Tests: `MTile.Tests/Sim/BotManeuverDuelistApexTests.cs` (`bot` group).
Play it: set `"BotOpponent": "Apex"` in `configs/game_config.json` (or pick **Apex** in the lobby dropdown).

## Strategy

Every previous roster bot specialized in one dimension and got exploited in another (fort bots lacked melee & anti-fort tools; footsies bots had no terrain/plant answers; rushdown bots walked into spikes and parries). Apex unifies the strongest mechanics across all ranges:

| Layer | Mechanism | Why it works |
|---|---|---|
| **Siege & Garden** (`ApexGarden`) | **SiegePod** (6 s growth, 120-tile 2-lane lance piercing 3 stone / 12 dirt, 1.6 HP + stun + launch), **Spitter** behind home (with a 1-tile dirt root on stone), plus **Thorns** & **Snapper** on dirt. | Destroys opposing forts, spitters, snappers, and spike carpets from across the arena while forcing fort bots off their home column. Requires ≥ 8.5 tiles of clear retreat behind the pod so Apex never self-blasts. |
| **Non-freezing siege dodge** (`ApexSiegeDodge`) | Exits imminent blast/lance footprints (2 s window, 1.6-tile margin), then immediately releases control once safe while locomotion/lunges refuse to step back in. | Avoids the stock `SiegeDodgeManeuver`'s 2-second motionless freeze that gave rushdown opponents free melee hits. |
| **Anti-fort & anti-plant** (`ApexFoamClear`, `ApexCoverWall`, `ApexPlantBury`) | Cheap **Foam** (0.35 meter/tile) overwrites opposing spikes directly underfoot and ahead; a 2-tall Dirt/Stone kerb shatters Crystal Waves and blocks opposing Spitter sightlines; 1 Dirt block buries an opposing plant in reach (`Dormant`). | Neutralizes spike carpets, crystal waves, and opposing spitters without draining the build pool. |
| **Footsies & Melee** (`ApexCrouchSlash`, `ApexStab`, `ApexGrab`, `ApexRetreat`) | `CrouchSlash` (0.40 HP, 1.45× reach ≈ 75 px, 6f hit-lag / 9f whiff-lag, 1-hit spike clear) at tip spacing; armored & sweet-spot charged `StabAction` (0.90–2.34 HP + launch into spikes/walls); 6f `GrabAction` vs guards. | Out-ranges standing slashes, stays virtually unpunishable by counter-fighters, breaks guards, and converts hits into wall/spike slams. |
| **Reactive defense** (`ApexParry` + interrupt layer) | `EscapeGrab`, `ApexSiegeDodge`, `ApexCoverWall` (crystal waves), and `ApexParry` preempt non-defensive work. Parries slow melee wind-ups, dash-ins, combo follow-ups, AND incoming aged `SpitProjectile` / `LobbedAreaProjectile` shots. | Turns opposing pokes, spitters, and thrown clods into zero-damage parries and 0.60 HP `GuardRetaliateAction` counters. |

## Fairness contract

Follows the duelist league rules (`Plans/DUELIST_LEAGUE.md`):
- **Raw `PlayerInput` only** — all attacks, builds, and plantings go through human gestures.
- **6-frame delayed opponent perception** (`ApexSense.ReactionFrames = 6`, matching Bulldog/Ranger/Vanguard); opponent HP is read from the HUD. Projectiles (`SpitProjectile`, `LobbedAreaProjectile`) are gated on being visible for ≥ 6 frames before reacting.
- **Human press-rate cap** — press edges on LMB and Space are capped at ≤ 12/s (≥ 5 frames apart).
- **Deterministic & offline-only** — seeded `System.Random`, zero mutable statics, zero sim edits.
- **No stalling** — relocates toward passive opponents and pushes into melee after `QuietFrames` (4.5 s) without damage.

## Results (shipped configs, `ZzzRosterEval`)

Held-out seeds **11–14** (never tuned on; tuned on seeds 1–4), 5 arenas (`hall_close`, `hall_far`, `plain_close`, `garden`, `garden_close`), both spawn sides, 40 bouts per opponent (**320 bouts total**):

| Opponent | Apex score | Win share | HP dealt – taken |
|---|---:|---:|---:|
| **Bulldog** | 40.0 / 40 | 100.0% | 659 – 188 |
| **Harrier** | 40.0 / 40 | 100.0% | 630 – 163 |
| **Rampart** | 40.0 / 40 | 100.0% | 563 – 174 |
| **Citadel** | 40.0 / 40 | 100.0% | 581 – 168 |
| **Riposte** | 40.0 / 40 | 100.0% | 535 – 153 |
| **Ranger** | 39.0 / 40 | 97.5% | 530 – 293 |
| **Brawler** | 39.0 / 40 | 97.5% | 556 – 197 |
| **Vanguard** | 38.5 / 40 | 96.3% | 473 – 199 |
| **Total** | **316.5 / 320** | **98.9%** | **4,527 – 1,535** |

By arena (held-out seeds 11–14): `plain_close` 100%, `garden_close` 100%, `hall_close` 98%, `hall_far` 98%, `garden` 98%.
(Tuning seeds 1–4: **317.0 / 320 = 99.1%**.)

Reproduce:
```bash
ROSTER_CHALLENGER=Apex ROSTER_SEEDS=11-14 ROSTER_OUT=/tmp/apex_heldout.txt \
  dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter FullyQualifiedName~ZzzRosterEval
```
