# Bot Difficulty Ladder (`Net/Bot/Ladder/`)

A **bot-agnostic, 4-tier difficulty ladder** (`Novice`, `Fighter`, `Veteran`, `Master`) that wraps any `IRemoteInputSource` / `DuelBot` champion (defaulting to `Apex` / `ApexIsland`) behind principled, human-feeling strength limiters.

## Upgrading the Champion Bot in One Line

Swap `DefaultChampion` / `DefaultVoidChampion` in [BotDifficultyLadder.cs](BotDifficultyLadder.cs) — all 4 ladder tiers inherit the new champion automatically:

```csharp
public static readonly DuelBot DefaultChampion     = MyNewChampionBot.Create;
public static readonly DuelBot DefaultVoidChampion = MyNewChampionBot.CreateIsland;
```

Or wrap any bot ad-hoc at any tier without changing the default:

```csharp
var mediumPivot   = BotDifficultyLadder.Create(BotDifficulty.Fighter, selfIndex: 0, seed: 42, championOverride: PivotBot.Create);
var easyBrawler   = BotDifficultyLadder.Create(BotDifficulty.Novice,  selfIndex: 0, seed: 42, championOverride: BotDuel.Brawler);
var hardMasterFac = BotDifficultyLadder.Factory(BotDifficulty.Veteran, voidAware: true);
```

## The 4 Ladder Tiers

| Tier | Enum / Roster Key | Total Reaction | Attack Pacing | Readable Habits & Defense | Aim & Builds |
|---|---|---:|---|---|---|
| **Tier 1** | `BotDifficulty.Novice` (`LadderNovice`) | ~24f (~400 ms) | `2.6×` CD, `34f` min gap, burst `2` → `44f` rest | `42%` habit lock (`34f`), `70%` guard drop, `40%` Shift-chord soften | `0.24` lag, `20 px` drift, `25%` builds |
| **Tier 2** | `BotDifficulty.Fighter` (`LadderFighter`) | ~15f (~250 ms) | `1.55×` CD, `16f` min gap, burst `4` → `20f` rest | `18%` habit lock (`20f`), `32%` guard drop, `10%` Shift-chord soften | `0.55` lag, `9 px` drift, `65%` builds |
| **Tier 3** | `BotDifficulty.Veteran` (`LadderVeteran`) | ~9f (~150 ms) | `1.18×` CD, `6f` min gap, burst `6` → `8f` rest | `6%` habit lock (`10f`), `10%` guard drop, full Shift kit | `0.84` lag, `3 px` drift, `88%` builds |
| **Tier 4** | `BotDifficulty.Master` (`LadderMaster`) | 6f (100 ms) | `1.0×` uncapped | None (0% handicap, bit-identical to champion) | Exact (`1.0` lag, `0 px` drift, `100%` builds) |

## Principled Strength-Capping Mechanisms (`SkillCappedBot`)

`SkillCappedBot` sits strictly at the `IRemoteInputSource` seam (zero sim edits, seeded `System.Random`, zero mutable statics, KNI + DesktopGL safe):

1. **Reflex & Reaction Latency (`ExtraReactionFrames`, `DecisionHoldFrames`)**
   - Uses a stimulus-armed 3-state hesitation gate (`Armed → Hesitating → Ready → Armed`) that delays reaction onset by `ExtraReactionFrames` whenever the bot initiates a reactive attack, guard, close jump/dash, crouch, or walk reversal — and re-arms on new opponent stimuli (attacks, dashes, jumps, cross-ups, projectiles, live `TntExplosive`) or after an action completes.
   - Because hands connect cleanly once the reaction window elapses, multi-frame closed-loop gestures (`CrouchSlash`, `Grab`, `ClodThrow`, `Avalanche`, `ThornRotBreach`) execute intact rather than aborting mid-script, while fast incoming opponent attacks land cleanly without getting frame-perfectly parried.
   - Plain far-range platforming jumps (`Space` without `Shift`, distance > 110 px) bypass combat hesitation so lower tiers navigate steps and `fractured_island` fissures naturally.
   - `DecisionHoldFrames` quantizes horizontal direction changes into human-cadence movement chunks rather than 60 Hz micro-footsies.
2. **Move-Spam Limiting (`AttackCooldownScale`, `MinAttackGapFrames`, `MaxBurstAttacks`, `BurstRestFrames`)**
   - Sets `IAttackPacedBot.AttackCooldownScale` on the inner bot when supported (composing multiplicatively with `Stage.BotAttackCooldownScale` so a stage's default `1.0f` never erases tier pacing).
   - Enforces a stateful input-layer gate (`Idle` / `Allowed` / `Suppressed`) on `LeftClick` and `RightClick` rising edges so even bots that do **not** implement `IAttackPacedBot` are cleanly paced without slicing an already-accepted hold (like a Stab or Clod peel) in half.
   - After `MaxBurstAttacks` accepted presses within `BurstWindowFrames`, inserts a natural `BurstRestFrames` breathing pause where movement continues but attack buttons rest.
3. **Repetitive / Readable Behavior Patterns (`HabitLockChance`, `HabitRepeatFrames`, `HabitCooldownFrames`, `DefenseDropChance`, `ShiftChordSuppressChance`)**
   - On combat transitions (guard release, attack release, walk start), lower tiers probabilistically enter one of three organic, punishable habits:
     - **LinearDrift**: marches steadily without micro-feints or instant parries.
     - **OverHoldGuard**: holds shield too long after a threat passes — readable and grabbable.
     - **PostAttackPause**: brief post-swing hesitation — clear whiff-punish window.
   - Habits break immediately if the bot takes damage, enters hitstun/grab, or needs void recovery.
   - `DefenseDropChance` drops a fraction of reactive pure guards (`Shift` alone) so human pokes land cleanly instead of getting frame-perfectly parried.
   - `ShiftChordSuppressChance` softens advanced Shift chords (`Shift+Space` dash → plain jump; `Shift+LMB` grab/clod peel suppressed) on the lowest rungs.
4. **Aim & Precision Softening (`AimLagAlpha`, `AimJitterPx`, `BlockBuildRateScale`)**
   - Low-pass exponential cursor tracking plus a slowly wandering deterministic offset (`AimJitterPx`, never frame-to-frame noise) softens clod throws, stabs, and builds naturally.
   - `BlockBuildRateScale` throttles `RightClick` block/terrain starts on lower tiers.
5. **Void / Cliff Safety Pass (Outer `VoidGuard`)**
   - When `voidAware: true`, an outer `VoidGuard` runs **last on live simulation state** (bypassing all hesitation and canceling active habits when near a rim or off-stage). Lower-tier bots lose because they fight slower and more predictably, never by walking off `island` or `fractured_island` on their own. Inert on stages without `VoidY`.

## `BotRoster.cs` Wiring Snippet

Add `BotDifficultyLadder.RosterChoices` to `BotRoster.Choices` and check `TryCreateByRosterName` at the top of `BotRoster.Create`:

```csharp
// In BotRoster.Choices:
("LadderNovice",  BotDifficultyProfile.Novice.RosterLabel),
("LadderFighter", BotDifficultyProfile.Fighter.RosterLabel),
("LadderVeteran", BotDifficultyProfile.Veteran.RosterLabel),
("LadderMaster",  BotDifficultyProfile.Master.RosterLabel),

// At the top of BotRoster.Create(string name, int selfIndex = 0, int seed = 1234):
if (BotDifficultyLadder.TryCreateByRosterName(name, out var ladderBot, selfIndex, seed))
    return ladderBot;
```

## Empirical Calibration Results (2026-12-16)

Measured in Release mode with **shipped configs** (`ZzzRosterEval.LoadShippedConfigs()`) against the upgraded `Apex` / `ApexIsland` champion (with `AvalancheEdgePushManeuver`, `ThornRotBreachManeuver`, `TntExplosive` awareness, and multi-island `VoidGuard`). Tuned on seeds `1–5`; reported below on **held-out seeds `11–15`**, both spawn sides, full 60-second bouts across 4 arenas (`plain_close`, `hall_close`, `island` with satellites, `fractured_island` — **40 bouts per matchup, 410 bouts total**):

### Head-to-Head Ladder Matrix (Held-Out Seeds 11–15)

| Matchup | Win Share | W–D–L | K / D | Damage Dealt / Taken | `plain_close` | `hall_close` | `island` | `fractured_island` |
|---|---:|---|---:|---:|---:|---:|---:|---:|
| **Master vs Veteran** | **88.8%** (`35.5/40`) | 34–3–3 | 40 / 3 | 331 / 125 | 90% | 100% | 100% | 65% |
| **Veteran vs Fighter** | **75.0%** (`30.0/40`) | 24–12–4 | 19 / 1 | 211 / 110 | 75% | 85% | 90% | 50% |
| **Fighter vs Novice** | **82.5%** (`33.0/40`) | 28–10–2 | 19 / 0 | 205 / 46 | 100% | 100% | 80% | 50% |
| **Master vs Fighter** | **97.5%** (`39.0/40`) | 38–2–0 | 39 / 0 | 337 / 92 | 100% | 100% | 100% | 90% |
| **Veteran vs Novice** | **87.5%** (`35.0/40`) | 30–10–0 | 40 / 0 | 299 / 27 | 100% | 100% | 100% | 50% |
| **Master vs Novice** | **100.0%** (`40.0/40`) | 40–0–0 | 74 / 0 | 507 / 22 | 100% | 100% | 100% | 100% |

### External Benchmark vs Stock `Brawler` (Void-Guarded, Held-Out Seeds 11–15)

| Tier | Score vs `Brawler` | Win Share | W–D–L | K / D | Damage Dealt / Taken |
|---|---:|---:|---|---:|---:|
| **Tier 4 · Master** | `39.5 / 40` | **98.8%** | 39–1–0 | 67 / 6 | 459 / 163 |
| **Tier 3 · Veteran** | `28.5 / 40` | **71.2%** | 26–5–9 | 29 / 9 | 267 / 196 |
| **Tier 2 · Fighter** | `15.0 / 40` | **37.5%** | 13–4–23 | 15 / 19 | 195 / 250 |
| **Tier 1 · Novice** | `1.0 / 40` | **2.5%** | 1–0–39 | 0 / 39 | 97 / 319 |

### Void-Safety Check (`Novice` vs Idle `AFK`, Held-Out Seeds 11–15)

- **0 Novice void suicides** across all 10 bouts on `island` (5/5) and `fractured_island` (5/5).
- **`island` score**: `4.5 / 5` (`90%`), `10–0` HP dealt/taken across void stages.

## Tests

- [BotDifficultyLadderTests.cs](../../../MTile.Tests/Sim/BotDifficultyLadderTests.cs) — runs in `scripts/test-group.py bot` (`BotManeuver` filter) and `--filter FullyQualifiedName~BotDifficultyLadderTests`.
