# Paragon (`ParagonBot`)

Flagship diverse grandmaster bot combining the strongest components across MTile's roster:

- **Micro-defense & reflexes:** `EscapeGrabManeuver`, `ApexParry` (3.5f projectile lead, core tracking), `ApexClodDodge`, `ApexSiegeDodge`, and `ApexTntReact` with clean preemption over setup maneuvers.
- **Void & fissure mobility:** Dedicated `AstraCrossing` chasm jumps (timed double-jump + midair dash) and dirt bridge extension, guarded by `VoidGuard` + `SpikeGuard` + projectile/attack-aware crossing checks.
- **Diverse offensive toolkit:**
  - `ParagonCrystalStrip`: 3–4 cell forward-rippling Shift+RMB crystal spike waves (with upward aerial tip against jumping/elevated targets, working over existing ground spikes).
  - `ParagonWallBuild`: 4-tile stone seal/constraint walls and 2–7 tile dirt fissure bridges.
  - `ParagonWave`: fast-charged (20–22f on the 1.4s ramp) dual-mode avalanches — **Spike Crystal Waves** against on-stage grounded/guarding targets and **Foam Ring-Out Waves** against off-stage/rim targets.
  - `EdgeThrow`: rim, pit, spike, and wall-slam grab-throws.
  - `EdgeSling` + `ApexClodThrow`: chest-height wall-rips and lead-predicted surface clods (`DigBehind` on void stages).
  - `ParagonAirSpike` + `EdgeKick` + `ApexAirCombat`: DownAir spikes, RAR back-kicks, and aerial follow-ups.
  - `PivotSlash` + `ApexStab` + `PivotPursuit` + `BreachManeuver`: full melee combos, guard retaliates, and wall breaching.
- **Healing (`AbsorbAction`):**
  - Its own (`ParagonHeal`): missing 0.9 HP or more, on good ground, with the opponent at least 1.2 s away (0.7 s when nearly dead) it crouches and eats. The shield only goes up for a hit it can time, since a perfect parry keeps the heal going; it breaks off to fight if they arrive with much still to go. It does not run away to make room (`getaway`, off: it cost more than it healed).
  - Theirs (`Goal.Deny`): once an opponent starts to heal and it can get there first, it dashes in and drops wall-building; clods from out of reach; grabs and stabs first if they are shielding. If it can not get there in time, it heals too.
  - Ablation: `Set("heal" | "getaway" | "deny", on)`.
- **Anti-repetition & combo synergy:** Tracks recent neutral/setup families (`CrystalStrip`, `WallTrap`, `Wave`, `Clod`) so neutral play rotates smoothly across all tools while rewarding follow-up synergies (`CrystalStrip → Grab/Melee`, `WallTrap → Wall-Rip/Grab`, `Wave → Aerial/Pursuit`) without ever throttling reflexes or lethal punishes.
- **Fairness:** 8-frame reaction delay (`ApexSense.WaitForHistory = true`), pure `PlayerInput` output, `SpikeGuard` + `VoidGuard` + seed-bar safety + strict 14-button 12 presses/s human rate cap.
