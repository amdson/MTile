# Tactician

Modular 2D spatial + dual-track duelist built on [`Net/Bot/Tactical/`](../../Tactical/README.md)
(architecture: [`Plans/TACTICAL_BOT_ARCHITECTURE.md`](../../../../Plans/TACTICAL_BOT_ARCHITECTURE.md)).

Pick **Tactician** in the offline bot list, or set `"BotOpponent": "Tactician"` with
`"SpawnSecondPlayer": true` in `configs/game_config.json`. Void protection (`VoidGuard`)
is always wired in and is inert on stages without `Stage.VoidY`.

## How it works

Tactician separates perception, spatial valuation, tactical proposing, and 60 Hz execution
so new sensors, eval terms, proposers, and synchronized aerial tracks can be dropped in
without editing the core loop (`TacticalBrain`):

1. **Sensors (`Net/Bot/Tactical/Data/`):**
   - `LocalGridSensor` — 40×24 tile sliding window (solids, material, hostile spikes,
     rim distances, void-launch danger, backstop walls, SiegePod/TNT/projectile hazard map).
   - `TacticalNavSensor` — local stand-node graph extending `NavGrid`/`JumpTable` with
     `DoubleJump`, `AirDash`, `Breach`, and `StepBlock` transitions.
   - `SpaceFieldSensor` — dual-source Dijkstra (Voronoi territory + safe escape mobility),
     4-pass Bellman space-value DP (`ValMe`/`ValOpp`), and edge-sweep `BlockImpactMap`
     generating validated 2–4 tile block-constraint strokes (`CapLid`, `ChokeWall`,
     `BackstopWall`, `CoverKerb`, `StepEscape`).
   - `OpponentHabitsSensor` — exponentially-decayed conditional response table across
     discrete fight situations (strictly from the 6-frame delayed perception stream).
   - `EngagementModelSensor` — shared per-frame grounded engagement plan predicting both
     actors' motion (`GapAtContact`, `EngagementMode`, anti-grab threat envelope, and
     flat-melee jump suppression).
2. **2-Ply Intent Matrix + Composable `IEvalTerm[]`:**
   - Every proposal is evaluated across 4 opponent reply archetypes (`RushAttack`,
     `GuardParry`, `JumpCross`, `BackoffZone`) weighted by `OpponentHabits` and blended
     as `(1 - RiskAversion) * EV + RiskAversion * WorstCase` over 8 named eval terms.
3. **Proposers & Synchronized Dual-Track Execution:**
   - `DefenseProposer` — reactive interrupts (`EscapeGrab`, `SiegeDodge`, `TntReact`,
     `ClodDodge`, `CoverWall`, `Parry`, `FoamClear`, `PlantBury`).
   - `PositionalProposer` — Bellman-guided void/uneven-terrain positioning, continuous
     close-range footsies spacing, edge-guarding, anti-stall press, and abyss-aware
     `CrossUpCenterReclaim` (leaps over a cornering opponent toward center instead of
     backing into the void).
   - `BlockConstrainProposer` — surgical crater caps, choke walls, proactive 2-tile
     `SpikeStrip` traps, and 2-step `BackstopLaunch` plans (`TwoStepExecutor`: stone
     backstop → `Stab`/`Grab` confirmed by `BallisticProbes`).
   - `CoordinatedAerialProposer` — parallel `IMoveTrack` + `IActTrack` skills with
     overlapping 14-frame swipe pre-charge and clean mid-air bailout (`RarAirWhipKick`,
     `DoubleJumpAirHammer`, `CrossUpAirWhipKick`, `DownAirPogo`).
   - `CombatProposer` — full micro-combat arsenal (`StandingSlash` 3-hit strings,
     5–6 frame `SurgicalClodExecutor`, `Stab`, `PlannedGrabExecutor` with lift-before-slam,
     fissure-drop, spike-slam & outer-void pitch throws, `CrouchSlash`, `DashPunish`,
     `Pursuit`, `AvalancheEdgePush`, `ThornRotBreach`, bounded `Breach`/`WallClimb`), plus
     reserved `FissureCross` (`Jump → DoubleJump → AirDash`) in `PositionalProposer`.
4. **Fairness & Safety Guards:**
   - Strict 6-frame delayed opponent perception (`ApexSense.WaitForHistory = true`),
     aged projectiles (`>= 6f`), live HUD HP only, deterministic seeded RNG, zero mutable
     statics, and centralized `SeedBarGuard → SpikeInputGuard → VoidInputGuard → HumanRateCapGuard`
     backed by `InputScheduler` (`>= 5` frames between press edges on all 14 buttons,
     persisting across respawns).

## Held-out evaluation, 2026-12-18

Release build, shipped configs (`ZzzRosterEval.LoadShippedConfigs`), held-out seeds **11–14**
(never used during tuning; tuned on seeds 1–2), both spawn sides, 60 s per bout.

### Five standard arenas (`ZzzRosterEval`, 400 bouts)

| Opponent | Points / 40 | `hall_close` | `hall_far` | `plain_close` | `garden` | `garden_close` | HP dealt – taken |
|---|---:|---:|---:|---:|---:|---:|---:|
| **Brawler** | 40.0 | 8.0/8 | 8.0/8 | 8.0/8 | 8.0/8 | 8.0/8 | 596 – 235 |
| **Harrier** | 40.0 | 8.0/8 | 8.0/8 | 8.0/8 | 8.0/8 | 8.0/8 | 498 – 275 |
| **Ranger** | 37.5 | 7.5/8 | 8.0/8 | 8.0/8 | 8.0/8 | 6.0/8 | 535 – 369 |
| **Bulldog** | 37.0 | 8.0/8 | 6.0/8 | 8.0/8 | 8.0/8 | 7.0/8 | 590 – 386 |
| **Riposte** | 34.5 | 8.0/8 | 6.5/8 | 5.0/8 | 7.0/8 | 8.0/8 | 511 – 338 |
| **Vanguard** | 33.0 | 7.0/8 | 4.0/8 | 8.0/8 | 6.0/8 | 8.0/8 | 408 – 290 |
| **Rampart** | 28.0 | 6.0/8 | 4.5/8 | 5.5/8 | 4.0/8 | 8.0/8 | 380 – 311 |
| **Citadel** | 28.0 | 6.0/8 | 5.0/8 | 4.0/8 | 5.0/8 | 8.0/8 | 420 – 295 |
| **Apex** | 13.5 | 2.0/8 | 4.0/8 | 7.5/8 | 0.0/8 | 0.0/8 | 251 – 293 |
| **Pivot** | 10.0 | 2.0/8 | 0.0/8 | 0.0/8 | 4.0/8 | 4.0/8 | 301 – 412 |
| **Total** | **301.5 / 400 (75.4%)** | **78%** | **68%** | **78%** | **72%** | **81%** | **4,490 – 3,204** |

### Void stages (`island` and `fractured_island`, 96 held-out bouts, 2026-12-19)

Opponents: `ApexIsland`, `Pivot`, `Ranger+void`, `Bulldog+void`, `Citadel+void`, `Riposte+void`
(held-out seeds **11–14**, never used during tuning; tuned on seeds 1–4, both sides, 8 bouts per opponent per arena):

| Arena | W–D–L | KOs for / against | Void KOs for / against | HP dealt – taken | Per-opponent breakdown |
|---|---:|---:|---:|---:|---|
| **`island`** | **42–2–4** | **56 / 2** | **4 / 0** | **413.7 – 193.8** | **`Pivot` 8–0–0** (K/D 8/0, 60.0–27.5), **`ApexIsland` 4–0–4** (K/D 4/0, 36.2–24.5), `Ranger+void` 8–0–0, `Citadel+void` 8–0–0, `Riposte+void` 8–0–0, `Bulldog+void` 6–2–0 |
| **`fractured_island`** | **31–2–15** | **29 / 7** | **6 / 0** | **298.6 – 206.1** | **`Pivot` 4–0–4**, `Bulldog+void` 8–0–0 (vKO 4/0), `Riposte+void` 7–0–1, `Citadel+void` 6–2–0, `Ranger+void` 6–0–2 (vKO 2/0), `ApexIsland` 0–0–8 |
| **Combined** | **73–4–19** | **85 / 9** | **10 / 0** | **712.3 – 399.9** | **75.0 / 96 match points (78.1%)**; `ClodThrow` 241.0/13.7, `StandingSlash` 219.2/69.3, `Stab` 61.2/17.3, `ChokeWall` 14.7/1.9, `SpikeStrip` 18.5/7.4, `AvalancheEdgePush` 12.1/2.1 |

### Comparison vs `Astra` & `AstraEdge` (same 96 held-out void bouts, seeds 11–14)

| Bot | `island` (48) | `fractured_island` (48) | Combined (96) | K/D | Void KOs | HP dealt – taken |
|---|---:|---:|---:|---:|---:|---:|
| **`AstraEdge`** | **47–1–0** (99.0%) | **48–0–0** (100.0%) | **95–1–0 (99.5%)** | **103 / 0** | **55 / 0** | **723.8 – 211.1** |
| **`Astra`** | **48–0–0** (100.0%) | **44–0–4** (91.7%) | **92–0–4 (95.8%)** | **219 / 26** | **37 / 4** | **1,310.2 – 501.3** |
| **`Tactician`** | **42–2–4** (89.6%) | **31–2–15** (66.7%) | **73–4–19 (78.1%)** | **85 / 9** | **10 / 0** | **712.3 – 399.9** |

Head-to-head triangle on held-out seeds **11–14** (`island` + `fractured_island`, 16 bouts per pair):
- `AstraEdge` vs `Astra`: **12–0–4** (`island` 8–0–0, `fractured_island` 4–0–4 with 8/0 void KOs)
- `AstraEdge` vs `Tactician`: **12–0–4** (`island` 4–0–4 tie, `fractured_island` 8–0–0)
- `Astra` vs `Tactician`: **12–0–4** (`island` 8–0–0 with 12/12 K/D, `fractured_island` 4–0–4 tie with Tactician outdamaging 59.9–50.5)

## Ablations & known next tuning targets

Measured on tuning seeds 1–2 (`island`, `plain_close` vs `Pivot` + `ApexIsland`):
- Disabling **`aerials`** hurt both `island` (0–2 K/D vs 0–0) and `plain_close` (59–84 dmg vs 69–85); `RarAirWhipKick` traded positively across both arenas.
- Disabling **`habits`** hurt both `island` (33–30 vs 31–24) and `plain_close` (53–80 dmg, 5–11 K/D vs 69–85, 8–14 K/D).
- Disabling **`spacefield`** collapsed `island` (2–0–6, 0–2 K/D vs 4–2–2, 0–0 K/D), while exposing tile-quantization jitter on flat close-range footsies (fixed by using continuous spike/hazard-checked spacing in close level non-void exchanges).
- Remaining opportunities for future agents plugging into `Net/Bot/Tactical/`:
  1. `garden` / `garden_close` vs `Apex` (0/8): Apex's dirt-digging clod cadence + anti-fort pacing currently out-trades Tactician on soft dirt.
  2. `hall_far` / `plain_close` vs `Pivot`: `Parry` still takes ~45 HP across 20 close bouts (`Pivot`'s 3-hit string timing & grab mix-ups); tightening `Parry` vs `StandingSlash` arbitration should close the gap.
  3. `fractured_island` vs `Pivot` (0–0–8 on held-out seeds 11–14, though P1 outdamaged Pivot 7.9–6.3): `DoubleJumpAirHammer` (106 starts, 0.0/16.1) still over-commits on flat fractured slabs against Pivot's anti-air/punish game; restricting flat-ground `DoubleJumpAirHammer` strictly to helpless/stunned victims on fissured stages is a clean follow-up.

## Reproduce & ablate

```sh
# Regression tests (bot group)
scripts/test-group.py bot -c Release

# Full held-out standard roster
ROSTER_CHALLENGER=Tactician ROSTER_SEEDS=11-14 ROSTER_OUT=/tmp/tactician_roster.txt \
  dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter FullyQualifiedName~ZzzRosterEval

# Void stages + per-proposal diagnostics
APEX_MODE=diag APEX_A=Tactician APEX_ARENAS=island,fractured_island APEX_SEEDS=11,12,13,14 \
  APEX_OPPS=ApexIsland,Pivot,Ranger+void,Bulldog+void,Citadel+void,Riposte+void \
  dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter FullyQualifiedName~ZzzApexEdgeEval \
  --logger "console;verbosity=detailed"
```

Ablation knobs (`TacticianBot.Set(knob, false)` or `Tactician-<knob>`):
`spacefield`, `blockconstrain`/`blocks`, `aerials`, `habits`, `engagement`, `intentmatrix`,
`clod`, `avalanche`, `thornbreach`, or any sensor / eval term / proposer / proposal tag / guard name.
