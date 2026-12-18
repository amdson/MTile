# Combat requirements (spec-first sweep, 2026-12-18)

Derived from written intent only, before reading any action / hit-resolution code bodies.
Base commit `e02f5b8`. Sources: `CLAUDE.md`, `CODEBASE_OVERVIEW.md` (abbrev. OV),
`Character/Action/MAP.md` (AMAP), `World/MAP.md` (WMAP), `Sim/MAP.md` (SMAP),
`Plans/HIT_AIRLOCK_PLAN.md` (AIRLOCK), `Plans/PLAYER_AGENTS.md` (AGENTS),
`Plans/COMBAT_AND_CONTENT_ROADMAP.md` (ROADMAP), `BACKLOG.md`, and the data / declaration
comments of `Character/Action/FrameData.cs` (FD) and the const block of
`Character/Action/CombatState.cs` (CS-consts, read as data, lines 1-620).

Tags: **DOCUMENTED** (a doc states it), **INVARIANT** (must hold in any fighting game built to
these docs), **ASSUMED** (I think it should hold; nothing says so; designer question, probe only).

Tests live in `MTile.Tests/Sweep/SweepCombatSpec*.cs`. "Test" names the method that covers it.

## A. Damage and hit application

| # | Requirement | Tag | Source | Test |
|---|---|---|---|---|
| R1 | A landed, unguarded player hit takes exactly the published hitbox's `BodyDamage` off the victim's `Health` (direct HP damage, not escalation). | DOCUMENTED | CLAUDE.md "Combat is direct HP damage"; OV PlayerCharacter "`Health -= hit.BodyDamage * guard.DamageScale`" | `Slash1_Unguarded_TakesExactlyBodyDamage_Once` |
| R2 | A multi-frame hitbox lands on a given target at most once per attack (dedupe per (HitId, Target)). | DOCUMENTED | OV Combat "Deduped per (HitId, Target)"; WMAP:74 | `Slash1_Unguarded_TakesExactlyBodyDamage_Once`, `SlashString_IsATrueCombo` (exactly 3 HP drops for 3 slashes) |
| R3 | An attacker never damages itself; P1 hits P2 and vice versa (per-player factions). | DOCUMENTED | WMAP:77 faction gate; `TwoPlayerStepTests` | `Slash1_Unguarded_TakesExactlyBodyDamage_Once` |
| R4 | `MaxHealth` is 5. | DOCUMENTED | CLAUDE.md, OV | `Players_StartAtMaxHealthFive` |
| R5 | Knockback is a flat property of the attack: the same hit moves a hurt victim exactly as it moves a fresh one. | DOCUMENTED | CLAUDE.md "Knockback is a flat property of the attack"; OV escalation removed | `Knockback_IndependentOfVictimDamageTaken` |
| R6 | `Hitbox.Damage` is the tile number; HP loss reads `BodyDamage`. | DOCUMENTED | CLAUDE.md; OV; WMAP:73 | covered by R1 (asserts against `BodyDamage`) |
| R7 | A dead player takes no further hits; a dead player respawns inside `Step`, `DamageTaken` resets on respawn, and spawn protection follows. | INVARIANT + DOCUMENTED (respawn, reset: OV Step phase 7, AGENTS:91; spawn protection: OV "only spawn protection and tech i-frames remain") | | `Victim_KilledMidString_RespawnsFull_AndIsNotHitBySameAttack` |
| R8 | Player hits with `Coop` set never land player-on-player. | DOCUMENTED | WMAP:77 | not tested (needs a Coop stage; see untested) |

## B. Frame data

| # | Requirement | Tag | Source | Test |
|---|---|---|---|---|
| R9 | An attack's hitbox first exists on its `FrameData.Startup` frame and stays out for `FrameData.Active` (whiff, no hitstop). | DOCUMENTED | FD header "Startup first frame the hitbox exists; Active how long the hitbox stays out" | `FrameData_HitboxWindow_And_Length_MatchFrameData` (S1, S2, S3, CrouchSlash, AirSlash1/2, DashSlash, Stab, AirWhipKick, AirHammer, Pulse) |
| R10 | An action lasts `FrameData.Total` (it exits when TimeInState reaches it). | DOCUMENTED | FD header | `FrameData_HitboxWindow_And_Length_MatchFrameData` |
| R11 | After exit, `EndLag` of recovery: no new action until it runs out. | DOCUMENTED | FD header | `FrameData_EndLag_BlocksOpenerUntilItRunsOut` |
| R12 | End-lag never slows movement. | DOCUMENTED | FD header "(movement is never slowed by it)"; memory "no recovery movement penalty" | `EndLag_DoesNotSlowWalking` |
| R13 | An attack's hitbox does not outlive its action: no hitbox with the action's HitId is published after the action exits (including eviction). | INVARIANT | | `SweepChecks.NoHitboxOutlivesItsAction` (run in every scenario), `AttackerHitOutOfStartup_NeverPublishesItsHitbox` |
| R14 | S1 -> S2 -> S3 against an undefended victim is a true combo: the victim is in hitstun continuously from the first hit to the third. | DOCUMENTED | FD GroundSlash comment "S3's startup is 7 so the string stays a true combo"; OV "2nd and 3rd consecutive hits keep their full window so S1->S2->S3 is a true combo" | `SlashString_IsATrueCombo` |

## C. Hitstun / stun / launch / hitstop

| # | Requirement | Tag | Source | Test |
|---|---|---|---|---|
| R15 | Every hit sets hitstun on the victim. | DOCUMENTED | CS-consts header "Hitstun - every hit"; OV | `Slash1_Unguarded...` (asserts `HitstunActive`) |
| R16 | Stun is declared per hitbox, never inferred from knockback; the launchers (Stab, S3, kick) carry none; GuardRetaliate does. | DOCUMENTED | CLAUDE.md; CS-consts "launchers (Stab, kick, S3) carry none" | `Stab_Launches_ButDoesNotStun_AndIsSafeOnHit`, `PerfectParry_ArmsCounter_ClickFiresGuardRetaliate_WhichStuns` |
| R17 | Stab / AirWhipKick / AirHammer / S3 launch (`Combat.Launched`). | DOCUMENTED | CLAUDE.md "the heavies (Stab, AirWhipKick, AirHammer, GroundSlash3) launch" | `Stab_Launches_ButDoesNotStun_AndIsSafeOnHit`, `SlashString_IsATrueCombo` (S3); landing-clear wording probed by `Probe_LaunchedAfterLanding` |
| R18 | Hitstun does not block Jump; stun and a grab do. | DOCUMENTED | OV Combat condition state; CS-consts `BlocksJump` comment | `Hitstun_DoesNotBlockJump` |
| R19 | Getting hit evicts the victim's live action (universal flinch), except where armor applies (grounded Stab wind-up, S3 active window). | DOCUMENTED | AIRLOCK status IMPLEMENTED; AMAP armor | `AttackerHitOutOfStartup_NeverPublishesItsHitbox` |
| R20 | Trades are symmetric and order-free: two simultaneous connects resolve the same whichever player is P1. | DOCUMENTED + INVARIANT | AIRLOCK "Two simultaneous connects evict each other (CombatSystem applies both after both updates - symmetric, order-free)" | `MirroredTrade_IsSymmetric` |
| R21 | Hitstop is frame-neutral: a freeze changes nothing about who is actionable first; the attacker's action length in unfrozen frames equals `Total` on hit as on whiff. | DOCUMENTED | CLAUDE.md "hitstop is frame-neutral"; OV | `Hitstop_IsFrameNeutral_ForTheAttacker` |
| R22 | Hitstop freezes both bodies on a connect (symmetric hitlag). | DOCUMENTED | CS-consts hitstop comment "Smash freezes BOTH bodies ..."; `GuardBlockHitstopSeconds` "hands BOTH players" | `Hitstop_FreezesBothPlayersEqually` |
| R23 | Stab / kick / hammer are safe on hit: the attacker is actionable before the victim. | DOCUMENTED | CLAUDE.md "stab/kick/hammer are safe on hit through authored hitstun" | `Stab_Launches_ButDoesNotStun_AndIsSafeOnHit` |

## D. Guard / parry / counter

| # | Requirement | Tag | Source | Test |
|---|---|---|---|---|
| R24 | A hit inside the ~7f perfect window after guard comes up is absorbed: no damage, no knockback, no hitstun. Weight-blind (a heavy parries to zero too). | DOCUMENTED | CS-consts `GuardPerfectWindowSeconds` 0.12; OV; CLAUDE.md "7f perfect-window parry"; CS-consts `GuardChargeMaxDamage` comment "strong attacks parry to zero damage" | `PerfectParry_AbsorbsSlash`, `PerfectParry_AbsorbsStab` |
| R25 | A perfect parry of a hit with damage <= `GuardChargeMaxDamage` arms `GuardCharged`, which lets a Click fire `GuardRetaliateAction`. | DOCUMENTED | OV Action FSM "a weak in-cone hit parries to zero and arms GuardCharged, enabling GuardRetaliateAction" | `PerfectParry_ArmsCounter_ClickFiresGuardRetaliate_WhichStuns` |
| R26 | A HELD guard (outside the perfect window) blocks pokes and mids (body damage <= 0.5): chip only (0 < loss < BodyDamage), no hitstun, guard stays up. | DOCUMENTED | CLAUDE.md; OV; CS-consts `GuardHoldMaxDamage` | `HeldGuard_BlocksSlash1_WithChipAndNoHitstun`, `HeldGuard_vs_SlashString_PokesBlocked_FinisherGetsThrough` |
| R27 | Heavies beat a held guard (damage gets through; guard breaks). | DOCUMENTED | CLAUDE.md "heavies and grabs beat it"; OV | `HeldGuard_DoesNotStopStab`, `HeldGuard_vs_SlashString_PokesBlocked_FinisherGetsThrough` |
| R28 | Grabs beat guard (the grab field bypasses `OnHit`). | DOCUMENTED | CLAUDE.md; AMAP traps | `Grab_LatchesAGuardingVictim` |
| R29 | Guard covers only its cone (+-60 deg about the cursor aim); an out-of-cone hit is not blocked. | DOCUMENTED | OV "weak in-cone hit"; CS-consts `GuardConeCos`; AIRLOCK "An out-of-cone (unparried) hit evicts guard" | `Guard_AimedAway_DoesNotBlock` |
| R30 | Guard requires being on the ground with Shift held and no Left/Right. | DOCUMENTED | AGENTS gesture sheet; AMAP GuardAction | `Guard_NotRaisedInAir`; the no-Left/Right half is contradicted by the code's own design (findings CS-3), probed by `Probe_GuardWhileWalking` |
| R31 | Guard re-entry cooldown: mashing Shift does not hand out a perfect window per press. | DOCUMENTED | AGENTS:39; CS-consts `GuardCooldownExpireFrame` comment | covered by existing `GuardTests` (unit); not re-tested |
| R32 | Guard may be entered with up to a small amount of hit disadvantage left (the stun escape). Size of that window: AMAP says 5 frames; AIRLOCK says 0.2 s (12 f). | DOCUMENTED (contradictory) | AMAP traps; AIRLOCK §3 | reported as doc contradiction; probe `Probe_GuardEntryWindowAfterHit` |

## E. Clank

| # | Requirement | Tag | Source | Test |
|---|---|---|---|---|
| R33 | Two opposing melee hitboxes that overlap clank: within 20 % body damage both cancel. Two identical swings on the same frame do nothing (no HP lost). | DOCUMENTED | OV Combat "Clank"; AGENTS gotchas | `MirroredSimultaneousSlash1_Clanks_NoDamage` |
| R34 | A clanked hit lands on no entity for the rest of its broadcast. | DOCUMENTED | OV Clank | same test (watches the whole broadcast) |

## F. Grab

| # | Requirement | Tag | Source | Test |
|---|---|---|---|---|
| R35 | A grab never latches a Helpless victim (launched, stunned, or in a throw's hitstun). | DOCUMENTED | FD `GrabAction` comment; CS-consts `Helpless`; AMAP | `Grab_DoesNotLatchHelplessVictim_AfterThrow` |
| R36 | While grabbed, only the struggle slash may fire; jump is blocked. | DOCUMENTED | CS-consts `BlocksAttack`, `BlocksJump`; AMAP | `Grabbed_VictimCannotJumpOrSlash_ButCanStruggle` |
| R37 | Six struggle slashes break a grab (`GrabStrengthMax` 3 / 0.5 per hit). | DOCUMENTED | AMAP traps; BACKLOG §3 "grab breaks on the 6th hit" | not tested (scripting six connecting struggle clicks was not reached) |
| R38 | Hold lasts at most `FrameData.GrabAction.Active` (120 f) before the auto-throw; a throw stuns (`ThrowStunSeconds`) and launches. | DOCUMENTED | FD; CS-consts `RegisterThrown` | `Grab_AutoThrowsAfterActive_LaunchesAndStuns` |

## G. Determinism / rollback / symmetry

| # | Requirement | Tag | Source | Test |
|---|---|---|---|---|
| R39 | Same inputs -> same result (two runs bit-identical). | INVARIANT + DOCUMENTED | CLAUDE.md Deterministic sim | every scenario via `Scenario.RunTwiceIdentical` |
| R40 | Snapshot at any frame mid-action, restore, replay -> identical trace to the uninterrupted run (HP, pose, action, combat flags). | INVARIANT + DOCUMENTED | OV Snapshot/restore; CLAUDE.md | every scenario via `Scenario.AssertRollbackSafe` |
| R41 | Mirrored scenarios with P0/P1 swapped produce mirrored results. | INVARIANT | | `MirroredTrade_IsSymmetric` (6 shapes), `MirroredSimultaneousSlash1_Clanks_NoDamage`, `Mirror_Slash1Hit_SameDamageAndKnockback`, slot swap in every `Probe_*` |

## H. ASSUMED (designer questions; probes only, outcomes reported, never bug verdicts)

| # | Question | Probe |
|---|---|---|
| A1 | Does an F (block/seed bar swap) press mid-attack leave the attack untouched? | `Probe_FSwapMidSlash` |
| A2 | If the tile under a grounded attacker is destroyed mid-slash, does the slash finish (and its hitbox still land)? | `Probe_FloorRemovedMidSlash` |
| A3 | When two players overlap exactly (same position), does a slash still connect, and which way does knockback go? | `Probe_ExactOverlap_Slash` |
| A4 | Does a multi-segment hit during the victim's hitstop land more than once? | `Probe_PulseMultiHit_DuringHitstop` |
| A5 | Back-to-back players: a slash aimed at the cursor behind you — does it turn, or is it hemisphere-clamped (AMAP says clamped for ground slashes)? | `Probe_BackToBack_ClickBehind` |
| A6 | Guard raised on the exact frame the hit arrives: parry or not? | `Probe_GuardSameFrameAsHit` |
| A7 | Hit on the last active frame vs first recovery frame. | folded into the R9 window test |
| A8 | Can a grab latch an airborne (not helpless) victim? | `Probe_GrabAirborneVictim` |
| A9 | What does a KO'd player carry into the new life (hitstun, flinch, hitstop)? | `Probe_RespawnAfterKillingBlow_CarriedState` |
