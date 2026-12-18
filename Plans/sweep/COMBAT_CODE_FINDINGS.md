# Combat code-first audit — findings

Sweep pilot, combat parcel (code-first). Base commit `e02f5b8`. Every repro lives in
`MTile.Tests/Sweep/` and runs in the `combat` group (class names start `SweepCombat`):

```
dotnet test MTile.Tests/MTile.Tests.csproj --no-build --filter "FullyQualifiedName~SweepCombat"
```

Shared harness: `SweepCombatRig.cs` — a real two-player `Simulation` on a flat Hardened floor
that is left/right symmetric about `MidX`, so a scenario can be mirrored and P0/P1 compared.
Whole-sim tests here run code-default tuning (no shipped configs loaded); nothing below
depends on a tuned number — expected values are read from `FrameData` at test time.

Classes: **bug** (grounded expectation, failing repro), **emergent** (probably unintended,
reasoned, repro tagged `SweepClass=emergent`), **design question** (no grounded expectation;
no failing test), **unconfirmed** (code reading only).

| ID | Title | Class | Severity | Repro |
|---|---|---|---|---|
| CC-1 | Hitbox active length is FrameData `Active` or `Active + 1`, decided by float rounding | bug | medium | `SweepCombatFrameWindowTests` (6 red cases, 3 green controls) |
| CC-2 | A respawned player keeps the killing hit's hitstop, hitstun and flinch | bug | medium | `SweepCombatRespawnTests` |
| CC-3 | A Shift-opened LMB tap in recovery fires a combo slash with Shift still held | emergent | low–medium | `SweepCombatShiftTapTests` |
| CC-4 | `Hitbox.GuardBreak` is ignored by the player guard (EnemyEntity honours it) | design question | low | none (grep) |
| CC-5 | The "7f perfect window" parries for 8 frames | design question | low | none (GuardTests pins 8) |
| CC-6 | Crush registrations advance `HitstunChain` inside a combat string | unconfirmed | low | none |
| CC-7 | An attacker frozen on the frame after its connect drops its 1-frame inboxes | unconfirmed | low | none |
| CC-8 | Non-hit KOs (void, lava, crush) respawn with the live action still running | unconfirmed | low–medium | none |

Invariant tests added that PASS today (negative results, kept as regression guards):

- `SweepCombatSymmetryTests.RoleSwap_IsMirrorSymmetric` — 17 gesture pairs (click, 3-click
  string, stab, grab, guard, crouch slash, hop slash, walk-in slash; simultaneous trades
  included). Swapping which player index plays which side, mirrored, gives the mirrored
  per-frame state (position, velocity, HP, action, movement state, hitstun/stun/hitstop/
  launched/grabbed/guard flags) for 120 frames. No P0/P1 asymmetry found.
- `SweepCombatRollbackTests.RestoreAnyFrame_ReplaysBitIdentically` — two 280-frame
  exchanges (string into guard, stab, walk-in, grab/throw, hop). Snapshot at every frame,
  restore, replay 60 frames; compares `Checksum()` plus a reflection dump of every field of
  both players' `ActionVars`, `PlayerAbilityState`, `ConditionState`, `CombatState`,
  `BuildMeters` (private fields included) and exact body bits. No divergence.

---

## CC-1 — Hitbox active length is `Active` or `Active + 1`, decided by float rounding

- **Class:** bug. **Severity:** medium (every slash and the kick are out one frame longer than
  their authored frame data; clank/trade/whiff-punish windows and the "true combo" arithmetic in
  FrameData comments are all off by that frame, and which moves are affected is arbitrary).
- **Repro:** `SweepCombatFrameWindowTests.HitboxIsOutForExactlyFrameDataActiveFrames` and
  `.ComboStepHitboxIsOutForExactlyFrameDataActiveFrames`.
- **Observed** (action-relative frames, Enter frame = 1, opponent out of reach so no hitstop):

  | Action | FrameData Startup / Active | Hitbox frames | Count |
  |---|---|---|---|
  | GroundSlash1 | 5 / 3 | 5–8 | **4** |
  | GroundSlash2 | 4 / 3 | 4–7 | **4** |
  | GroundSlash3 | 7 / 4 | 7–11 | **5** |
  | CrouchSlash | 7 / 3 | 7–10 | **4** |
  | AirSlash1 | 6 / 3 | 6–9 | **4** |
  | AirWhipKick | 6 / 5 | 6–11 | **6** |
  | AirHammerAction (control) | 15 / 4 | 15–18 | 4 |
  | PulseAction (control) | 12 / 18 | 12–29 | 18 |
  | StabAction (control) | 10.8 / 7 | 11–17 | 7 |

  Startup is honoured everywhere; only the end frame is wrong, and only for some moves.
- **Expected:** exactly `Active` frames. Grounding: `Character/Action/FrameData.cs:9-11`
  ("Startup first frame the hitbox exists / Active how long the hitbox stays out"), and (c) the
  same comparison yields `Active` for AirHammer / Pulse / Stab but `Active + 1` for the others.
- **Cause:** every window test is `TimeInState >= start && TimeInState <= start + active`
  with an inclusive end, against a `TimeInState` accumulated by `+= ctx.Dt` each frame:
  `SlashActions.cs:351-353`, `HeavyActions.cs:372-373` (Stab), `:890` (AirHammer),
  `:1115` (Pulse), `:1350` (Burst), and AirWhipKick's negated form at `HeavyActions.cs:684-685` (`< start || > start + active` → skip). With integer
  start + active, the frame whose clock reads ≈ start + active is in or out depending on
  whether the float sum of N `1/60` steps lands just under or just over `N/60f`. Stab escapes
  only because its 10.8f startup puts the boundary between frames.
- **Confidence:** high. **Refutation tried:** checked the count is not inflated by hitstop or
  a second HitId (opponent 300 px away, only `vars.HitId`, TilesOnly boxes excluded); checked
  BACKLOG §3/§5 and `todo.txt` (no entry); the two other moves on the same comparison that
  come out exact show the intended reading is "Active frames". Note that FrameData comments
  elsewhere reason from the authored numbers (e.g. S3 "the string stays a true combo"), so a
  fix to integer frame counters will shift measured feel; the tuning tests the memory notes
  as frame-pinned may move with it.

## CC-2 — A respawned player keeps the killing hit's hitstop, hitstun and flinch

- **Class:** bug. **Severity:** medium (every KO by a hit; the new life starts frozen in the
  air for the hit's hitstop, then muted in a flinch for the remaining hitstun — measured ~52
  frames of hitstun after a stab KO in exploration, 3 frames of hitstop + the rest of an S1's
  hitstun in the repro).
- **Repro:** `SweepCombatRespawnTests.RespawnAfterAKoByAHit_StartsFreeOfThatHitsDisadvantage`.
- **Observed:** on the respawn frame `HitstopActive = true`, `HitstunActive = true`
  (`HoldingBody` re-stashed by `PreStep`), and the next frame the action is `RecoveryAction`
  (flinch eviction driven by the old hit).
- **Expected:** a clean start. Grounding: (b) `PlayerCharacter.Respawn`'s own doc comment,
  "Called by Game1 on Health <= 0 to reset to a clean starting state"
  (`Character/PlayerCharacter.cs:452`), and the method already clears part of the hit
  state (`HoldingBody`, `HeldVelocity`, `GuardRecoilJumpLocked`, `DamageTaken`, regen anchor)
  — the missing pieces are the rest of the same group.
- **Cause:** `Character/PlayerCharacter.cs:455` (`Respawn`) never touches
  `CombatState.HitstunActive/HitstunExpireFrame/HitstunChain`, `HitstopActive`,
  `StunActive`, `Launched`, `Thrown`, `GrabbedActive`, `StuckHitId`, nor `Body.Launch`, nor
  the action FSM / `ActionVars` / intent buffer. `Simulation.Step` calls it right after
  `CombatSystem.Apply` (Simulation.cs:761-785), so the killing hit's `OnHitRegistered` has
  just stamped all of them.
- **Confidence:** high. **Refutation tried:** the respawn i-frames (`_hitInvulnRemaining`)
  only suppress the hurtbox; they do not touch hitstun/hitstop. Not in BACKLOG. The test
  harness respawns P1 at `(0,0)` because `AddSecondaryPlayer` does not set `_secondSpawn`
  (only the config constructor does, Simulation.cs:557) — that affects where, not the flags.

## CC-3 — A Shift-opened LMB tap in recovery fires a combo slash with Shift still held

- **Class:** emergent (probably unintended). **Severity:** low–medium (a slightly early
  Shift+LMB grab out of S1's end-lag throws S2 instead; the parser's ownership rule exists
  precisely to stop this class of stale-intent misfire).
- **Repro:** `SweepCombatShiftTapTests.ShiftOpenedTapInRecovery_DoesNotStartASlash`
  (`[Trait("SweepClass","emergent")]`). Whiffed S1, then Shift down f21–f23 with an LMB tap
  at f22 (S1's end-lag, deeper than Guard's 5f entry window). Observed: `GroundSlash2` at
  f23 with Shift still held.
- **Why probably unintended:** `Character/Input/InputParser.cs:58-62` — "Ownership of a
  gesture is decided by how it BEGAN"; a Shift-opened press emits only a short Click, kept so
  a charged parry's GuardRetaliate can read it ((`:242`) "Short Click is shared (GuardRetaliate on a
  charged parry), while … a Shift+LMB hold belongs to the Grab/BlockGrab/Guard family").
  `SlashLikeAction.CheckPreConditions` (`SlashActions.cs:281`) never looks at where the
  Click came from, and GrabAction refuses the press because `RecoveryActive`
  (`DefenseAndGrabActions.cs:673`), so nothing claims it.
- **Why not "bug":** the comment calls the short Click "shared" and names only one sharer;
  whether every slash may share it is the owner's call.
- **Confidence:** high that it happens; medium that it is unintended.

## CC-4 — `Hitbox.GuardBreak` is ignored by the player guard

- **Class:** design question. **Severity:** low.
- **Evidence:** `World/Hitbox.cs:159-161` documents the flag as "against a raised guard it is
  not blocked — it breaks the guard and lands in full (EnemyEntity.OnHit)".
  `EnemyEntity.TryBlock` honours it (`Entities/Enemies/EnemyEntity.cs:227`).
  `PlayerCharacter.OnHit` / `CombatState.ResolveGuard` never read it (grep), so a
  fighter's shove (`EnemyGuardShoveActions.cs:85-95`, light damage) is simply *blocked* by a
  player's held guard. `Entities/Tutorial/TutorialPellet.cs:12-15` acknowledges the split
  ("the player path keys on the damage number").
- The two guards also judge "from the front" differently: the enemy guard by the attacker's
  origin/position (`EnemyEntity.cs:223-224`), the player guard by `-KnockbackImpulse`
  (`CombatState.cs` `ResolveGuard`). They agree for every current player attack; they would
  disagree for a hit whose knockback does not point away from its source.
- **Question for the owner:** should shoves break a player's guard as they break a fighter's?

## CC-5 — The "7f perfect window" parries for 8 frames

- **Class:** design question (doc vs code). **Severity:** low.
- **Evidence:** CLAUDE.md and CODEBASE_OVERVIEW.md say "the 7f perfect-window parry".
  `ResolveGuard` parries while `age <= SimFrames.FromSeconds(0.12)` = `age <= 7`, and a hit on
  the guard's Enter frame has age 0, so ages 0–7 parry: 8 frames.
  `MTile.Tests/Sim/GuardTests.cs:28,65,154` pins exactly that (`GuardFrame + 7` parries,
  `+ 8` does not). Same inclusive-end pattern as CC-1, but here a test already encodes it.
- **Question:** is the window 7 frames (fix `<` vs `<=`) or 8 (fix the docs)?

## CC-6 — Crush registrations advance `HitstunChain` inside a combat string (unconfirmed)

- **Reasoning:** `CombatState.OnHitRegistered` (`CombatState.cs:616`) does
  `HitstunChain = HitstunActive ? HitstunChain + 1 : 1` for every caller, including the
  crush, wave-pin and sprout-crush paths (`PlayerCharacter.cs:820, 862, 883`, `chains:false`).
  CODEBASE_OVERVIEW says the 2nd and 3rd hits of a run keep their full window and "hazard
  ticks and crushes never get the allowance" — but a crush that lands mid-string also
  consumes a chain slot, so S1 → (wall slam crush) → S2 → S3 would halve S3's hitstun as the
  4th registration. Not reproduced (needs a launch into a wall mid-string).

## CC-7 — An attacker frozen on the frame after its connect drops its 1-frame inboxes (unconfirmed)

- **Reasoning:** recoil (`PeekRecoil`), hit-confirm (`PeekHits` → `AttackConnected`, the
  DownAirSlash/Burst pogo) are read the frame after the connect inside `ApplyActionForces`
  / `Update`, both skipped when `hitstopFrozen` (`PlayerCharacter.cs:1276, 1287`), and
  `CombatSystem.Apply` clears the inboxes every frame (`CombatSystem.cs:119-123`). In the
  normal case the attacker is not frozen yet (its own hitstop is stamped at the END of the
  next Update, `PlayerCharacter.cs:1308-1316`), but if it was itself hit on the connect frame
  — a trade into armor (2f armor micro-freeze) or any trade — the inbox is gone before it is
  read. `PeekHitstop` is not gated, so the freeze itself survives. Not reproduced (needs
  frame-exact armored trade).

## CC-8 — Non-hit KOs respawn with the live action still running (unconfirmed)

- **Reasoning:** same `Respawn` gap as CC-2, other half: a void/lava/crush KO has no hit to
  flinch the action, and `Respawn` does not reset the action FSM, `ActionVars`, or the intent
  buffer. A player KO'd by the void while holding `GrabAction` keeps the hold (and its field,
  now centred on the spawn point) for as long as LMB stays down; a buffered Click less than
  12 frames old can fire on the spawn. Severity depends on whether players commonly fall
  holding something. Not reproduced.

---

## Doc nits seen in passing (not findings)

- `FrameData.cs:67-68` says a grab never latches a victim "in hitstun"; the code's rule is
  `Helpless = Launched || Stun || (Hitstun && Thrown)` (`CombatState.cs:243`) and
  CombatState's own comment says slash-hitstun victims stay grabbable. Character/Action
  MAP.md already describes the code's rule.
- `CONTROLS.md` does not list Shift+LMB (grab / block grab) at all.

## In scope but NOT covered

- Clank edge cases beyond simultaneous mirrored S1/stab: multi-box attacks (sweet spot +
  outer) against a single box where publish order decides which box is compared first
  (`CombatSystem.ResolveClanks`, cancelled-by-HitId), clank after one side already connected,
  three-party clank chains.
- Sticky stab (`StickPhase.Hold/Release`, on in shipped config): a catch whose stab is
  evicted before the release frame (victim never thrown, `StuckHitId` left set).
- GuardRetaliate / charged parry / parry-refund re-guard frame; guard break recovery; guard
  during hitstop (`GuardStartFrame` shifting).
- GrabbedSlash struggle maths, throw → regrab immunity, grab of a victim mid-tech.
- DashSlash, AirTurnSlash, DownAirSlash pogo, AirSlash2, Burst, TNT, LobbedArea — not driven
  by any test here (DownAir/AirSlash2/AirTurnSlash/DashSlash/Burst presumably share CC-1's
  comparison; not measured).
- Player-vs-entity paths (Entity.OnHit, sensors, `AcrossTeams`).
- Recovery/end-lag length vs FrameData `EndLag` — an exploration probe was inconclusive
  (the tap cadence put an LMB press on the expiry frame, which the wind-up airlock claims),
  so no finding either way.
- Seed-bar / block-bar swap against buffered intents (RMB is not an intent-buffer gesture,
  so judged low risk; not tested).
- Mid-hitstop hits from a second attacker, hits on an already-dead player in the same Apply
  (over-counting `DamageTaken`).

## Combat group run at the end (for the coordinator)

`scripts/test-group.py combat` on this branch: 1427 tests, 34 failed, 5 skipped. 8 of the 34 are
this sweep's intentional repros (CC-1 ×6, CC-2, CC-3). The other 26 are pre-existing — this
branch changes no game source, and a filtered run of 15 of them with no sweep test in the
process fails the same way. Several are NOT in BACKLOG §5's known-failing table:
`ClodGrabTests` (4), `TutorialDuelTests.StageAddedSecondPlayerRespawnsAtItsSpawn` and
`.ScaleAboveOneStartsFewerAttacks`, `AirWhipKickTests.TipSweetSpot_DoublesDamage_…`,
`GrabTests.Throw_IntoWall_Bounces_NotPinned`, `BlockOwnershipTests.Grab_OwnFreshWall_BreaksOutSooner`,
`CombatHitFeelOverhaulTests.PerfectChargeStab_…`, `FighterDashMineTests.Mine_AimedTooFar_…`,
`BotManeuverStabTests.AirHammer_Slams_TargetBelow`, `BotManeuverGrabTests.BlockThrowManeuver_…`,
`CombatNeutralInteractionTests.PlantChannel_AtSixTiles_…` / `.TwoTileStoneKerb_…`. Not triaged here.
