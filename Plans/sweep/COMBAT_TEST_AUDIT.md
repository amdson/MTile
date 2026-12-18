# Combat test audit (pilot)

Base commit `e02f5b8`. Scope: the player-combat classes of the `combat` group in `scripts/test-group.py`, which covers attacks, frame data, hitboxes, hit resolution, guard/parry/grab, hitstun/launch/stun, hitstop, input gestures, dash-slash and recovery. Out of scope: `Bot*`, plants, enemy types, the `Animation/` and `Presentation/` classes, the impact and terrain-layer classes, and `Zzz*` harnesses.

Each test method (`[Fact]`/`[Theory]`) got exactly one category:
- **KEEP-INVARIANT:** holds whatever the tuning is.
- **KEEP-DOCUMENTED:** asserts a rule written in CLAUDE.md, the overview, a `Plans/*.md`, a MAP.md or todo.txt, or reads its numbers from FrameData or config.
- **KEEP-REGRESSION:** pins a fixed bug and survives retuning.
- **SUSPECT-PINNED-NUMBER:** a hard-coded tuning value.
- **SUSPECT-SNAPSHOT:** incidental behaviour the code happened to produce.
- **SUSPECT-ASSUMED-DESIGN:** an unwritten design opinion.
- **SUSPECT-VACUOUS:** cannot fail, tests the harness, or duplicates another test.

Three Opus classifiers each read a third of the files in full. The auditor re-read every high-confidence row before deleting anything. Red and skipped status comes from one `scripts/test-group.py combat` run on `e02f5b8` (1366 passed / 26 failed / 5 skipped).

**Totals:**

| Measure | Count |
|---|---|
| Methods in scope | 264 |
| Kept | 212 (52 invariant, 134 documented, 26 regression) |
| Suspect | 52 |
| Suspects deleted | 6, in a separate commit |
| Rewrite candidates | 28 (pinned numbers whose relation is legitimate) |
| Flagged only | 18 |

**Deletion rules:**
- Only high-confidence SNAPSHOT, ASSUMED-DESIGN and VACUOUS rows were deleted.
- Not deleted, even at high confidence:
  - anything `Skip`ped or listed in BACKLOG §5;
  - `Zzz*` probes;
  - high-confidence rows that a doc records as an observation: `TwoTileStoneKerb`, which was downgraded to medium.
- Pinned numbers were never deleted.

## Counts per class

| File | Class | Methods | INV | DOC | REG | PINNED | SNAP | ASSUMED | VACUOUS |
|---|---|---|---|---|---|---|---|---|---|
| `InputParserGestureTests.cs` | InputParserGestureTests | 21 | 8 | 5 | 6 | 0 | 0 | 1 | 1 |
| `Sim/GuardTests.cs` | GuardTests | 31 | 7 | 18 | 0 | 5 | 0 | 0 | 1 |
| `Sim/GrabTests.cs` | GrabTests | 17 | 1 | 12 | 3 | 1 | 0 | 0 | 0 |
| `Sim/GrabAimTests.cs` | GrabAimTests | 7 | 2 | 5 | 0 | 0 | 0 | 0 | 0 |
| `Sim/GrabLockoutTests.cs` | GrabLockoutTests | 5 | 1 | 1 | 2 | 1 | 0 | 0 | 0 |
| `Sim/ClodGrabTests.cs` | ClodGrabTests | 8 | 0 | 5 | 1 | 1 | 0 | 1 | 0 |
| `Sim/DashTests.cs` | DashTests | 12 | 0 | 11 | 0 | 0 | 0 | 0 | 1 |
| `CombatClankTests.cs` | CombatClankTests (8) + CombatClankSimTests (1) | 9 | 1 | 8 | 0 | 0 | 0 | 0 | 0 |
| `Sim/CombatFeelTests.cs` | CombatFeelTests | 2 | 0 | 0 | 1 | 0 | 0 | 1 | 0 |
| `Sim/CombatHitstunTests.cs` | CombatHitstunTests | 5 | 0 | 4 | 0 | 0 | 0 | 0 | 1 |
| `Sim/CombatSensorTests.cs` | CombatSensorTests | 7 | 7 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Physics/HitResolverTests.cs` | HitResolverTests | 14 | 3 | 11 | 0 | 0 | 0 | 0 | 0 |
| `HitResolverStrengthTests.cs` | HitResolverStrengthTests | 3 | 0 | 3 | 0 | 0 | 0 | 0 | 0 |
| `Sim/HitboxOcclusionTests.cs` | HitboxOcclusionTests | 13 | 5 | 8 | 0 | 0 | 0 | 0 | 0 |
| `Sim/HitEvictionTests.cs` | HitEvictionTests | 12 | 0 | 8 | 0 | 1 | 0 | 3 | 0 |
| `Sim/HitFlashTests.cs` | HitFlashTests | 6 | 5 | 0 | 1 | 0 | 0 | 0 | 0 |
| `Sim/DirectDamageTests.cs` | DirectDamageTests | 6 | 1 | 3 | 0 | 2 | 0 | 0 | 0 |
| `Sim/HitFeelOverhaulTests.cs` | CombatHitFeelOverhaulTests | 9 | 1 | 3 | 0 | 4 | 0 | 1 | 0 |
| `Sim/CombatNeutralInteractionTests.cs` | CombatNeutralInteractionTests | 18 | 0 | 5 | 0 | 3 | 6 | 3 | 1 |
| `Sim/CombatGroundAdvantageTests.cs` | CombatGroundAdvantageTests | 2 | 0 | 2 | 0 | 0 | 0 | 0 | 0 |
| `Sim/AttackRecoilTests.cs` | AttackRecoilTests | 19 | 7 | 7 | 2 | 3 | 0 | 0 | 0 |
| `CommitmentRecoveryStampTests.cs` | CommitmentRecoveryStampTests | 3 | 0 | 3 | 0 | 0 | 0 | 0 | 0 |
| `Sim/CommitmentSpectrumTests.cs` | CommitmentSpectrumTests | 2 | 1 | 0 | 0 | 0 | 0 | 1 | 0 |
| `Sim/DownAirSlashTests.cs` | DownAirSlashTests | 5 | 1 | 2 | 1 | 1 | 0 | 0 | 0 |
| `Sim/BurstPogoTests.cs` | BurstPogoTests | 2 | 1 | 0 | 0 | 1 | 0 | 0 | 0 |
| `Sim/BurstChargeTests.cs` | BurstChargeTests | 4 | 0 | 1 | 2 | 1 | 0 | 0 | 0 |
| `Sim/AirHammerTests.cs` | AirHammerTests | 4 | 0 | 4 | 0 | 0 | 0 | 0 | 0 |
| `Sim/AirWhipKickTests.cs` | AirWhipKickTests | 4 | 0 | 3 | 0 | 1 | 0 | 0 | 0 |
| `Sim/RecoveryTransitionTests.cs` | RecoveryTransitionTests | 8 | 0 | 2 | 2 | 3 | 0 | 1 | 0 |
| `Sim/GroundedForActionsTests.cs` | GroundedForActionsTests | 6 | 0 | 0 | 5 | 0 | 0 | 1 | 0 |
| **Total** | | **264** | **52** | **134** | **26** | **28** | **6** | **13** | **5** |

## Every SUSPECT

| file:line | method | class | kind | conf | assertion | reason | action |
|---|---|---|---|---|---|---|---|
| `MTile.Tests/InputParserGestureTests.cs:258` | BareDrag_StillStabs | InputParserGestureTests | VACUOUS | high | `Assert.True(buf.Peek(IntentType.Stab…), "an unmodified LMB drag is still a stab")` | input script is byte-for-byte the one in StationaryPlayerSwipe_StillStabs (line 134), which asserts the same thing plus direction; also re-covered by line 443. Exact duplicate | **deleted** |
| `MTile.Tests/InputParserGestureTests.cs:335` | FastRimCircle_UnderClickHoldWindow_BeatsClick | InputParserGestureTests | ASSUMED-DESIGN | low | `"a quick full loop under 0.2s should beat Click and emit Circle"` | Circle-vs-Click arbitration for a 7-frame hold is an undocumented call (no doc found); plausible, but nobody wrote it down. Also implicitly pins `ClickMaxHoldSeconds` ≥ 8f | flagged |
| `MTile.Tests/Sim/GuardTests.cs:150` | PenetrationRampsWithHowLongGuardWasHeld | GuardTests | PINNED-NUMBER | medium | `Assert.InRange(gMid.DamageScale, 0.30f, 0.45f); Assert.InRange(gMid.KnockbackScale, 0.20f, 0.30f)` | bands derived from private consts 0.75/0.50 and the mirrored 36f falloff. Monotonic ramp claim is fine; the bands break on any retune. Rewrite candidate: yes (expose the consts, assert ≈ half of saturation) | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/GuardTests.cs:169` | HoldingGuardIndefinitelySaturates | GuardTests | PINNED-NUMBER | high | `Assert.Equal(0.75f, g.DamageScale, 3); Assert.Equal(0.50f, g.KnockbackScale, 3)` | exact copies of private GuardMaxDamagePenetration / GuardMaxKnockbackPenetration; no doc number. Rewrite candidate: yes (assert saturates = value at +600 equals value at +300, < 1) | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/GuardTests.cs:202` | JustLateBlockStampsANearZeroLeak | GuardTests | PINNED-NUMBER | medium | `Assert.Equal(1f / FalloffFrames, c.LastBlockLeak, 3); Assert.Equal(g.DamageScale, 0.75f * c.LastBlockLeak, 4)` | mirrored 36f falloff and the 0.75 saturation. Claim ("near zero", "same t") is legit. Rewrite candidate: yes (assert leak < small ε and DamageScale/leak equals the saturated DamageScale) | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/GuardTests.cs:345` | BreakRecoveryNeedsBothTheCountdownAndAReleasedButton | GuardTests | PINNED-NUMBER | medium | `c.Tick(breakFrame + BreakRecoveryFrames - 1, guardHeld: true)` | the both-halves rule is legit (code+commit 70f457f) but is probed at the mirrored 30f boundary; a retune of the private 0.5 s fails it. Rewrite candidate: yes (expose `GuardBreakExpireFrame`, already public, and use it instead of the literal) | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/GuardTests.cs:397` | DeactivatingGuardStartsAReEntryCooldown | GuardTests | PINNED-NUMBER | high | `Assert.False(c.GuardOnCooldown(releaseFrame + CooldownFrames))` | exact boundary on the mirrored private 9f (0.15 s). Rule itself is code+commit 691a2d9. Rewrite candidate: yes (read `GuardCooldownExpireFrame`, assert on-cooldown at release and off afterwards) | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/GuardTests.cs:412` | CooldownOutlastsThePerfectWindow | GuardTests | VACUOUS | high | `Assert.True(CooldownFrames > PerfectWindowFrames)` | compares two test-local literals (9 > 7); never touches the code, cannot fail unless the test file is edited | **deleted** |
| `MTile.Tests/Sim/GrabTests.cs:499` | Grab_StepsForwardToCatchJustOutsideStaticReach | GrabTests | PINNED-NUMBER | medium | `Assert.True(sawGrabbed, "…should catch a target 52 px ahead.")` | 52 px is a reach number (lunge + latch box), from checkpoint 0d31a44; no doc for the lunge. Rewrite candidate: yes (place the target at static-box edge + half the lunge, read from GrabAction) | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/GrabLockoutTests.cs:158` | Grab_MissesBeyondShortRange | GrabLockoutTests | PINNED-NUMBER | medium | `Assert.False(Grabs(68f), "…beyond its lunge + latch reach (68 px).")` | began as the a04a76c regression ("must not reach as far as Slash 1"), but checkpoint 0d31a44 added a lunge that deliberately reaches past Slash 1's tip and edited this test to a new literal 68 px. The 2×Slash1 and behind checks are fine. Rewrite candidate: yes (derive from lunge + LatchHalfX) | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/ClodGrabTests.cs:107` | CursorOnEnemyBody_OverTerrain_IsEntityGrab | ClodGrabTests | ASSUMED-DESIGN | medium | `Assert.Contains("GrabAction", seen)` | the test comment says "Judgement call: a cursor directly on the body beats the terrain under it". It is implemented in PressIsBlockGrab's comment, but no doc or owner statement backs it | flagged |
| `MTile.Tests/Sim/ClodGrabTests.cs:218` | HeldClod_FollowsCursorUpAndDown | ClodGrabTests | PINNED-NUMBER | medium | `Assert.True(dyUp < -40f…); Assert.True(dyDown - dyUp > 60f…)` | the follow-the-cursor rule is code+commit, but the −40 / 60 px bands are feel numbers (the reach cap correctly reads `GrabHoldReach`). Rewrite candidate: yes (express as fractions of GrabHoldReach). Red: triage before rewriting | rewrite candidate (read from FrameData/config) (red now) |
| `MTile.Tests/Sim/DashTests.cs:228` | ZzzProbe_ClickWithShiftStillHeld | DashTests | VACUOUS | high | (no Assert; only `output.WriteLine`) | debug probe left in as a [Fact]; cannot fail; its scenario is covered by line 243 with assertions. Its `Zzz` prefix also keeps it out of `full` — Not deleted: `Zzz*` harnesses are outside this pilot's scope. | flagged |
| `MTile.Tests/Sim/CombatFeelTests.cs:96` | HoldField_Slash1_KeepsVictimInRange_DespiteWalkingAway | CombatFeelTests | ASSUMED-DESIGN | high | `xAtHoldEnd <= victimStart.X + 1f` | Its own Skip reason says it "asserts the behaviour that was deliberately removed" (HoldVictims is off, and the combo-gap continuation is gone). It is dead weight: delete it, or rewrite it against HoldVictims if retention ever returns. — Not deleted: `Skip`ped and listed in BACKLOG §5 'Deliberately skipped tests'. | flagged |
| `MTile.Tests/Sim/CombatHitstunTests.cs:136` | Hitstun_Sanity_VictimJumpsWhenNotHit | CombatHitstunTests | VACUOUS | low | `Assert.True(sawJump, …)` | It was the anti-vacuity partner of the old "no jump in hitstun" assertion. Now that the main test asserts the victim DOES jump, its stated purpose is gone, and it only re-checks that a jump works, which many movement tests already cover. | flagged |
| `MTile.Tests/Sim/HitEvictionTests.cs:226` | CleanBlock_DropsGuardThenRearmsImmediately | HitEvictionTests | ASSUMED-DESIGN | low | `back - lastOfRun <= 2` | "Clean block refunds the cooldown" is in no doc. It comes only from feature commit 89dac5d plus the `GuardBlockRefund` code comment. It is clearly deliberate, so it is probably a keep, but it is a design choice the docs don't record. The `<= 2` frames is magic. | flagged |
| `MTile.Tests/Sim/HitEvictionTests.cs:394` | StabWithinPassiveStepOffCoyote_TanksLightSlash_NoFlinch | HitEvictionTests | PINNED-NUMBER | medium | `releaseAirFrames: 3`; `Assert.Equal(1f, boost, 3)`; `frames >= 32` | Coyote armor grace is documented only in a code comment (HeavyActions.cs:193-255, `ArmorCoyoteSeconds = 5f/60`). The docs say only that stab armor is grounded-only. "3 airborne frames" is pinned to the 5f const. Rewrite candidate: yes (derive from `StabAction.ArmorCoyoteSeconds`). The `boost == 1` assertion is extra pinning. | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/HitEvictionTests.cs:434` | GroundSlash3WithinPassiveStepOffCoyote_FiresAndTanksLightSlash | HitEvictionTests | ASSUMED-DESIGN | medium | `Assert.False(sawAirSlash)`; `LastArmorHitFrame > 0` | No doc says S3 carries superarmor, or that S3 should fire from FallingState (instead of AirSlash1) during step-off coyote. The rule lives only in SlashActions.cs:133 `GroundCoyoteSeconds`. The heavily choreographed script (teleporting P1 mid-step) adds snapshot fragility. | flagged |
| `MTile.Tests/Sim/HitEvictionTests.cs:522` | JumpAfterGroundSlash2_DoesNotGetCoyote_BlocksGroundSlash3 | HitEvictionTests | ASSUMED-DESIGN | low | `Assert.False(sawS3)` | No doc says jumping out of S2 should forfeit S3. It follows from S3 being a ground move plus the code-comment coyote rule, so it is plausible, but it is a design opinion. | flagged |
| `MTile.Tests/Sim/DirectDamageTests.cs:82` | Regen_WaitsOutTheDelay_ThenTricklesBack | DirectDamageTests | PINNED-NUMBER | medium | `Idle(120)` inside "the 3 s delay"; `Health < hurt + HitDamage` after 2 s | Regen delay and rate are private consts (`PlayerCharacter.RegenDelaySeconds = 3.0`). No doc describes regen. "2 s of regen must not buy back a slash" is a feel opinion (commit 809c31c). Rewrite candidate: yes for the delay half (expose the const and derive the frame counts). The rate bound is an opinion. The `Health <= MaxHealth` half is an invariant. | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/DirectDamageTests.cs:211` | ALightSlash_ShovesRatherThanLaunches | DirectDamageTests | PINNED-NUMBER | medium | `slash.peakVx < 160f` | 160 px/s is a hand-picked bound tied to S1's MinLaunch (100) and its old 180 shove. "Pokes don't launch" is documented (only the heavies carry LaunchDecay). Rewrite candidate: yes (`Assert.False(victim.Combat.Launched)`, or a bound read from S1's FrameData/MinLaunch). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/HitFeelOverhaulTests.cs:46` | HitstopLadder_ScalesByBodyDamageAndSweetSpot | CombatHitFeelOverhaulTests | PINNED-NUMBER | medium | `PokeHitstop == ForBodyDamage(0.30f)`, `Mid == ForBodyDamage(0.55f)`, `Heavy == …(1.25f)` | It mirrors the function's if-chain boundaries (0.30/0.55/0.75/1.25) literally, so any tier retune breaks it, and no doc states the tiers. Rewrite candidate: yes. Assert monotonicity, the zero-damage → 0 case, and the sweet flag → top tier. Keep the `hitstopSecondsOverride` and struggle-exemption halves as they are (legit contracts). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/HitFeelOverhaulTests.cs:89` | GroundSlash1AndCrouchSlash_Produce3FrameSymmetricHitstop | CombatHitFeelOverhaulTests | PINNED-NUMBER | medium | `Assert.Equal(3, p2Frozen)` | The literal 3 frames is pinned. The attacker/victim symmetry (`p2Frozen == p1Frozen`) is the real invariant, and S1 being a poke is documented (CLAUDE.md pokes 0.20–0.30). Rewrite candidate: yes (expected = `SimFrames.FromSeconds(HitstopSecondsForHit(...))`, as the guard tests already do). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/HitFeelOverhaulTests.cs:280` | PerfectChargeStab_SetsLastHitWasSweet_And15FrameSymmetricHitstop | CombatHitFeelOverhaulTests | PINNED-NUMBER | medium | `LeftClick = f >= 1 && f <= 62` ("inside ChargeRampSeconds 1.0s + SweetSpotSeconds 0.1s") | The hold length is hand-pinned to the charge ramp and sweet-spot window, and the 15f tier is undocumented. It is red, plausibly because the window moved. Rewrite candidate: yes (derive the hold from `RecoveryAction.ChargeRampSeconds`/`InSweetSpot`). The `LastHitWasSweet` stamp itself is a fair contract. | rewrite candidate (read from FrameData/config) (red now) |
| `MTile.Tests/Sim/HitFeelOverhaulTests.cs:323` | StandstillGroundCombo_S1_S2_S3_AllThreeConnect (Theory 28/36/44) | CombatHitFeelOverhaulTests | PINNED-NUMBER | medium | `InRange(DamageTaken, 1.10f, 1.20f) // 0.25+0.30+0.60`; `attackerAdvance > 5f && < 38f` | The main claim (S1→S2→S3 is a true combo) is documented in OVERVIEW:220. But the damage sum is hand-typed from FrameData, and the 5–38 px "micro-step shouldn't feel like a dash" window is a feel opinion. Rewrite candidate: yes (sum the BodyDamage values from source and drop or loosen the advance window). The finisher hitstop is read from the const. | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/HitFeelOverhaulTests.cs:365` | HoldingBackDuringGroundSlash_SuppressesForwardMicroStep | CombatHitFeelOverhaulTests | ASSUMED-DESIGN | medium | `dx <= 0.5f` | Character/Action/MAP.md:82 only says the S1 follow-through micro-step exists. Nothing says holding back must cancel it. The checkpoint commit added it with no plan. | flagged |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:72` | CrouchSlash_VsGroundSlash1_AtTipRange_OutrangesAndRecoversFaster | CombatNeutralInteractionTests | SNAPSHOT | high | `Assert.Equal(0f, dmgByS1, 3); Assert.True(p1FirstFree < p2FirstFree)` + `InRange(dmgByCrouch, 0.20f, 0.30f)` | Matchup outcome at a hand-chosen 54 px gap with inputs timed around a clank ("so the two equal-tier pokes don't clank on f8"). No doc says CrouchSlash outranges or out-recovers S1. Also pins damage 0.25 (CrouchSlash `BodyDamageScale` 0.5, "poke"). Side finding: CODEBASE_OVERVIEW:220 lists "crouch" among mids 0.35–0.50, but the code and this test say 0.25. One of them is stale. | **deleted** |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:119` | CrouchSlash_VsShortHop_MeasuresWhetherJumpClearsHitbox | CombatNeutralInteractionTests | SNAPSHOT | high | `Assert.Equal(0f, dmg, 3)` | The name says "measures whether", but the test asserts one answer (the jump clears) at 46 px with a 7f hop. Neither the doc nor the comments give a rule that a short hop must beat a low slash. | **deleted** |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:155` | CrouchSlash_FullyCrouched_HitsStandingOpponent | CombatNeutralInteractionTests | PINNED-NUMBER | medium | `Assert.InRange(dmg, 0.20f, 0.30f)` | The legit claim is that a crouch slash from full crouch hits a standing adjacent body. The damage band is hard-coded. Rewrite candidate: yes (assert dmg > 0, or read the damage from the slash). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:182` | ChargedStabWalkIn_CanCancelDirectlyIntoGuardToParryInterrupt | CombatNeutralInteractionTests | SNAPSHOT | medium | `Assert.True(sawGuard, "P1 can currently cancel a walking stab charge directly into GuardAction"); Assert.True(parried, ...)` | The message says "currently". Guard-out-of-charge is plausibly covered by the airlock (HIT_AIRLOCK_PLAN), but the parry depends on a 2-frame reaction landing inside the 7f window at a 36 px trigger. That timing is incidental. | flagged |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:404` | GroundSlash1_OnHeldBlock_ChainToS2_FrameTraps250msShieldGrab | CombatNeutralInteractionTests | ASSUMED-DESIGN | medium | `Assert.True(p2HitDuringGrab && !grabbed, "S1->S2 should frame-trap a 250 ms (15f) shield-grab attempt")` | The RPS counterpart to the documented 250 ms rule ("S1->S2 frame-traps the grab") is not written anywhere. FrameData only says that S2's longer tail makes stopping at S2 cost more. The test depends on S2 startup versus Grab's 6f startup. | flagged |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:444` | GuardBounce_GroundedBlock_HaltsForwardMomentum_LocksJumpBriefly_KeepsGrabbable | CombatNeutralInteractionTests | PINNED-NUMBER | medium | `lockedFramesFromBlock >= 11`; `maxGapPostBlock - gapAtBlock <= 14f` | Guard recoil (`CombatState.BeginGuardRecoil`) is not documented in any doc. Only the code and this test describe it. MIX: "must NOT set Helpless / stun" follows from the documented shield-grab rule (FrameData 250 ms; Helpless blocks grab latching, CODEBASE_OVERVIEW:220), so it is legit. The 11f lock and 14 px pushback are pinned. Rewrite candidate: partial (keep the Helpless/stun/velocity-sign clauses, derive the lock from the recoil seconds). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:512` | GuardBounce_AirborneAttack_ReflectsByShieldAngle_AndLocksAirEscape | CombatNeutralInteractionTests | ASSUMED-DESIGN | low | `velAtThaw.X < -20f && velAtThaw.Y < -20f`; `Assert.False(sawDashDuringRecoil)` | Shield-angle reflection and the air-escape lock exist only in code, added in the 0d31a44 checkpoint. The pure `ComputeGuardBounceDir` checks are a reasonable spec of that function. The sim half (an up-angled shield bounces the attacker up-back, and dash/DJ stay locked) is an undocumented design choice. | flagged |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:590` | WhiffedGrab_PunishWindow_BeforeGuardComesUp | CombatNeutralInteractionTests | PINNED-NUMBER | low | `Assert.True(vulnerableFrames >= 18, ...)` | 18 = `FrameData.GrabAction.EndLag` in frames, typed in by hand. Guard's 0.2 s MaxEntry (HIT_AIRLOCK_PLAN:99) is ignored. Rewrite candidate: yes (derive from FrameData.GrabAction Startup+LatchWindow+EndLag − guard MaxEntry). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:617` | WalkForwardSlash_VsPureBackWalk_RetreatCannotOutpaceApproach | CombatNeutralInteractionTests | ASSUMED-DESIGN | medium | `Assert.True(hits >= 1, "At equal walk speed, back-walking alone should not escape S1 from 46px")` | A balance opinion ("retreat cannot outpace approach") that no doc states. It holds only because both share MaxWalkSpeed and 46 px sits inside S1 reach. | flagged |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:643` | JumpCrossUp_AirWhipKick_BypassesFrontFacingGuardCone | CombatNeutralInteractionTests | VACUOUS | medium | `Assert.True(dmg > 0.4f \ | \; guardBroken, "Cross-up behind the ±60° guard cone should break guard / deal full damage")`; The guard cone is documented (COMBAT_AND_CONTENT_ROADMAP:91, 120° cone). But AirWhipKick is a heavy, and heavies break a held guard in-cone anyway (CLAUDE.md). So this cannot tell a cross-up from a front hit, and the cone claim is untested. It still checks that the kick fires after crossing over and connects. | flagged |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:688` | FoamOverwrite_ErasesArmedSpikes_AtFractionOfSpikeMeterCost | CombatNeutralInteractionTests | SNAPSHOT | high | `Assert.True(meterSpent < spikeCostTotal * 0.25f, "Foam currently erases spikes at a tiny fraction of spike cost")` | Pins what reads as a balance exploit, with the word "currently". No doc says foam should cheaply erase spikes. This may be an emergent-behaviour finding for the bug list rather than a requirement. | **deleted** |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:724` | TwoTileStoneKerb_StopsLevelCrystalWaveCompletely | CombatNeutralInteractionTests | SNAPSHOT | medium | `Assert.Equal(0f, dmg2, 3)` | A bot-scripted (`RampartCrystalWave`) matchup outcome over 220 f. No doc. Already red. — Downgraded from high by the auditor: Plans/DUELIST_LEAGUE.md:81 records 'a 2-tall kerb is enough… maybe fine — it's the intended counter' as an observation. Red now, so the matchup has shifted; owner decides whether it is a rule. | flagged (red now) |
| `MTile.Tests/Sim/CombatNeutralInteractionTests.cs:779` | PlantChannel_AtSixTiles_VsWalkOrDashInterrupt (Theory ×2) | CombatNeutralInteractionTests | SNAPSHOT | high | `if (!useDash) Assert.True(planted, "Plain walking (60 px/s) is too slow to stop a 0.6s channel from 6 tiles away")` | A balance observation at a hand-picked 6-tile gap and 6f reaction. The useDash=true row asserts nothing (VACUOUS: it can only fail by throwing). The useDash=false row is red. | **deleted** (was red) |
| `MTile.Tests/Sim/AttackRecoilTests.cs:259` | MaxRecoilSpeed_ZeroMeansUncapped | AttackRecoilTests | PINNED-NUMBER | medium | `Assert.Equal(-340f, combat.PeekRecoil(23).X, 2)` | The claim (0 = uncapped) is legit. The −340 depends on Stone `Restitution = 0.70f` (World/MaterialStrengths.cs:113, also `configs/material_strengths.json`). Rewrite candidate: yes (compute −(1+e)·400·0.5 from `MaterialStrengths`). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/AttackRecoilTests.cs:279` | CollisionMode_StoneCell_ReflectsApproachSpeed | AttackRecoilTests | PINNED-NUMBER | medium | `Assert.Equal(-340f, combat.PeekRecoil(11).X, 2)` | The formula is legit; stone restitution is hard-coded. Rewrite candidate: yes. | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/AttackRecoilTests.cs:299` | CollisionMode_TwoStoneCells_OneSurfaceOneBounce | AttackRecoilTests | PINNED-NUMBER | low | `Assert.Equal(-340f, ..., 2); // same as one cell` | The main claim is an invariant (one surface, one bounce). Asserting it as −340 ties it to restitution. Rewrite candidate: yes (compare against the single-cell result). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/CommitmentSpectrumTests.cs:92` | Whiff_NoConfirm_ButStillChains | CommitmentSpectrumTests | ASSUMED-DESIGN | medium | `Assert.True(sawS2, "Chaining is ungated right now — a whiffed S1 still chains into S2.")` | "right now" marks this as a judgment call. The cited plan is missing. FrameData only says that hit/block/whiff share one EndLag rhythm. MIX: `Assert.False(sawConnected)` on a whiff is an invariant worth keeping. Rewrite candidate: drop the sawS2 clause. | flagged |
| `MTile.Tests/Sim/DownAirSlashTests.cs:142` | DownAirOntoEntity_PogosAttackerUpward | DownAirSlashTests | PINNED-NUMBER | medium | `minVy <= -140f`; `minVy >= -300f` | The purpose is legit (a connect turns a dive into a bounce, HIT_MOMENTUM_PLAN:153 "both ends to a jump's worth (280)"). The band is hard-coded and already stale: the comment says [140, 270], the code has `PogoSpeed = 200`, `PogoMaxSpeed = 280` (SlashActions.cs:884-885). Rewrite candidate: yes (expose the constants, or assert vy < 0 plus vy ≥ −jump speed). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/BurstPogoTests.cs:60` | DownAimedAirBurst_OntoEntity_Pogos | BurstPogoTests | PINNED-NUMBER | medium | `minVy <= -45f`; `minVy >= -80f` | Hard-codes 0.25 × the down-air band. The comment's "50–70" was computed from the old 200/280 → actual 50–70 still bracketed. The behaviour (the burst shares `ApplyEntityPogo`, Character/Action/MAP.md:32) is documented. Rewrite candidate: yes (derive from the pogo constants × burst scale, or assert sign only). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/BurstChargeTests.cs:83` | ChargedBurst_ReachesFurther | BurstChargeTests | PINNED-NUMBER | low | `Run(3, 5R).victimVx < 1f` and `Run(62, 5R).victimVx > 50f` | The claim (charge scales reach) is documented in the commit. The 5R probe gap is hand-picked between the two rims, so a reach retune breaks it. Rewrite candidate: yes (place the victim between the computed tap and full-charge rims). User-authored, so the owner should decide. | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/AirWhipKickTests.cs:160` | SteepBackwardSwipe_IsClampedToTheAimCone | AirWhipKickTests | PINNED-NUMBER | low | `Assert.InRange(angle, 0.3f, 0.45f)` | The ±25° cone (0.436 rad) appears only in the test header comment, and the range is hand-built around it. Rewrite candidate: yes (read the cone constant and assert angle ≈ cone). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/RecoveryTransitionTests.cs:76` | GuardDuringStabWindup_EvictsThroughRecovery_WithinAFewFrames | RecoveryTransitionTests | PINNED-NUMBER | low | `stabFrames <= 6`; `guardFirst - stabFirst <= 10` | The scenario is documented (HIT_AIRLOCK_PLAN, cheap wind-up evict). The 6/10 bounds are handwritten versions of Evict (6f) + Startup. Rewrite candidate: yes (derive from FrameData.StabAction.Evict/Startup). | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/RecoveryTransitionTests.cs:107` | GuardDuringStabStrike_EvictsAtFullTailPrice | RecoveryTransitionTests | PINNED-NUMBER | medium | `stabFrames >= 12 && stabFrames <= 20`; `Δ >= 20 && Δ <= 35` | Documented intent (full tail price, Passive 40 > Active 30). The windows are hard-coded around EndLag 24 and the 0.2 s guard entry. Rewrite candidate: yes. | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/RecoveryTransitionTests.cs:167` | MashedClickDuringStabStrike_DoesNotEvict | RecoveryTransitionTests | PINNED-NUMBER | medium | `stabFrames >= 34`; `slashFirst - stabFirst >= 55` | Documented intent (mash loses the priority race, CLAUDE.md Passive-vs-Active). 34 and 55 are hand-copied from Stab Total 36 / Total+EndLag 60. Rewrite candidate: yes. | rewrite candidate (read from FrameData/config) |
| `MTile.Tests/Sim/RecoveryTransitionTests.cs:277` | DoubleJump_DisruptsCharge_HeldButtonDoesNotRelatch | RecoveryTransitionTests | ASSUMED-DESIGN | low | `Assert.NotEqual(nameof(RecoveryAction), p.CurrentActionName)` for 20 f after the DJ | "A new charge needs a new press" is not written in any doc. GAMEPLAY_VISUAL_POLISH:88 only implies a double jump interrupts the charge. It is plausibly intended (added with 8aedc7d), so confidence is low. | flagged |
| `MTile.Tests/Sim/GroundedForActionsTests.cs:164` | SlashDuringJumpTakeoff_IsAirSlashNotGroundSlash | GroundedForActionsTests | ASSUMED-DESIGN | low | `Assert.Equal(nameof(AirSlash1), p.CurrentActionName)` | No bug is cited. Whether a click released on the takeoff frame should be a ground or an air slash is a design call. It is the converse of the vault rule, and no doc states the takeoff half. | flagged |

## General patterns (for extending the audit to other subsystems)

1. **Some suites say they are change detectors.** `CombatNeutralInteractionTests` says in its header that it "pins the current sim behavior so balance passes … immediately show what changed". Several of its assertion messages say "currently" or "right now". Each method plays one hand-tuned matchup, fixing the gap in px, the reaction frames or a bot script, and asserts the single outcome. Grep other subsystems for "currently", "right now", "pins the current" and "Judgement call" first. Those strings were the most reliable signal in this pass, and `ClodGrabTests` line 107 literally says "Judgement call".
2. **Tests mirror private constants.** `GuardTests` copies private `CombatState` consts into test literals (7/36/30/9 frames, 0.75/0.50 saturations). `CooldownOutlastsThePerfectWindow` compared two of those mirrors and touched no game code. Making the consts `internal` and reading them turns these into KEEP-DOCUMENTED. `GuardHoldMaxDamage` and `GuardConeCos` already work that way.
3. **A sound claim often carries a feel-number floor.** Many keepers pair a real rule ("dash goes toward the cursor", "a throw flings", "a slam bounces") with an extra `> N px` or `> N px/s` floor tied to a private speed. Stale comments such as "~37 px over the 10f burst" show these floors being bent at each retune. Removing just those lines keeps the test and drops the pin. The same applies to FrameData that tests copy by hand: `<= 6`, `>= 34`, `>= 55`, `>= 18`, `>= 11` and `StabLand = 43`.
4. **Some tests were edited to follow the code.** `Grab_MissesBeyondShortRange` began as a regression test ("the box reaches as far as Slash 1"). When the lunge was added, it was rewritten to a fresh literal (68 px) instead of being re-derived, so it now pins the lunge. `git log -p` on a test file shows this pattern quickly.
5. **Many rules exist only in code comments and commits.** These include the guard timing model, coyote armor, S3 armor, the clean-block refund, the back-hold micro-step cancel, the body-damage hitstop ladder, the dash rule set and clod press arbitration. They are the weakest KEEPs. The owner should either write them into a plan or MAP, which settles the tests, or drop the tests.
6. **The pure-function layer is clean.** `HitResolver`, `HitResolverStrength`, `HitboxOcclusion`, `CombatSensor`, the `CombatClank` unit tests and `HitFlash` all test formulas and geometry against written plans. Suspects cluster in whole-sim, frame-scripted scenarios. Start the audit of other subsystems there.
7. **Weak assertions hide the claim.** `dmg > 0.4f || guardBroken` on a heavy cannot isolate the cross-up rule it is named for. `PlantChannel(useDash: true)` asserted nothing.

## Findings to route to the bug sweep (from tests, not acted on)

- **Foam erases armed spikes cheaply.** It costs under 25% of what the spikes cost: 4 spikes are wiped in 4 frames. The deleted `FoamOverwrite_…` test asserted this "currently". It looks like an exploit, not a rule.
- **A charging stab cancels straight into a parry on a 2-frame reaction.** See `ChargedStabWalkIn_…`, flagged.
- **The kerb no longer stops the crystal wave.** `TwoTileStoneKerb_StopsLevelCrystalWaveCompletely` is red now. Plans/DUELIST_LEAGUE.md:81 recorded that a 2-tall kerb used to stop it.
- **A walk-in now beats the plant channel.** `PlantChannel_…(useDash: false)` was red before deletion: a 6-tile walk-in interrupts a 0.6 s SiegePod channel. The owner should decide whether that is a balance question.
- **Doc contradictions:**
  - Plans/COMBAT_AND_CONTENT_ROADMAP.md:343 ("guard should not activate when holding left or right") and Character/Action/MAP.md:36 ("no L/R") disagree with `GuardTests` lines 522 and 581 and with the current code, which guards with Left held and facing locked.
  - CODEBASE_OVERVIEW.md:220 says hitstop keys on `ImpactStrength`, but `CombatState.cs` uses a body-damage ladder.
  - The overview lists CrouchSlash as a mid (0.35–0.50), but the code uses 0.25.
  - The DownAirSlash pogo comment says [140, 270], but the code uses 200/280.
  - todo.txt K3 says grounded knockback reduction is "already in", but it was removed on 2026-11-13.
  - `CommitmentSpectrumTests` cites a nonexistent `COMBAT_FEEL_PLAN`.
- **Red tests that look like harness rot rather than rule violations:**
  - `CombatHitstunTests.Crush_HardFallDealsDamage` drives the player with a hand-rolled loop, not `Simulation`.
  - `PerfectChargeStab_…` hard-codes a 62-frame hold against the charge window.

## Appendix: full per-test classification

The classifier tables, verbatim. Batch B paths are relative to `MTile.Tests/`. Where they differ from the SUSPECT table above (for example the `TwoTileStoneKerb` confidence), the table above is the auditor's final call.

### MTile.Tests/InputParserGestureTests.cs — class InputParserGestureTests — 21 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 35 | StillCursorWhilePlayerRuns_IsNotAStab | KEEP-REGRESSION | - | no | `Assert.False(buf.Peek(IntentType.Stab…), "player motion alone must not register as a swipe")` | commit c0a4a3a "measure stab/circle gestures relative to the player"; header comment states the bug |
| 65 | HandMovement_ReadsTheSameAtAnyZoom (Theory x4) | KEEP-INVARIANT | - | no | `Assert.Equal(want.X, got.X, 3)` | zoom/DPI independence of gesture space (commit 0d31a44 "zoom-independent gestures"); relational, thresholds read `StabSwipeThreshold` |
| 109 | SwipeWhilePlayerRuns_StabDirectionFollowsTheHandNotThePlayer | KEEP-REGRESSION | - | no | `Assert.Equal(-1f, stab.Direction.Y, 3)` | same bug as line 35 (c0a4a3a) |
| 134 | StationaryPlayerSwipe_StillStabs | KEEP-DOCUMENTED | - | no | `Assert.Equal(1f, stab.Direction.X, 3)` | AMAP:65 "Stab swipe -> Stab"; positive control for 35/109 |
| 168 | ShiftHeldDrag_EmitsNoStab | KEEP-REGRESSION | - | no | `"releasing Shift after the throw must not resurrect a stab"` | reported bug, commit 6197f67 "a Shift-owned press can't also emit a stab"; CMAP:39 "not while a Shift-opened LMB press is held" |
| 201 | ShiftReleasedMidDrag_StillEmitsNoStab | KEEP-REGRESSION | - | no | `"the press opened under Shift, so it stays a Shift gesture"` | 6197f67, press-edge ownership |
| 227 | ShiftHeldCircle_EmitsNoCircle | KEEP-REGRESSION | - | no | `Assert.False(buf.Peek(IntentType.Circle…))` | same bug via Pulse (6197f67) |
| 258 | BareDrag_StillStabs | SUSPECT-VACUOUS | high | no | `Assert.True(buf.Peek(IntentType.Stab…), "an unmodified LMB drag is still a stab")` | input script is byte-for-byte the one in StationaryPlayerSwipe_StillStabs (line 134), which asserts the same thing plus direction; also re-covered by line 443. Exact duplicate |
| 282 | ShiftTap_StillEmitsClick | KEEP-DOCUMENTED | - | no | `"Shift+LMB tap must still reach EnergyBallAction"` | still needed: GuardRetaliate consumes Click (AMAP:38). Comment is stale: OV says EnergyBallAction is removed from the player |
| 303 | RimStartedCircle_EmitsCircle | KEEP-REGRESSION | - | no | `"a natural rim-started circle must emit Circle"` | comment: rim-started loops "previously capped out at <= 180 deg … could never fire Circle" |
| 335 | FastRimCircle_UnderClickHoldWindow_BeatsClick | SUSPECT-ASSUMED-DESIGN | low | no | `"a quick full loop under 0.2s should beat Click and emit Circle"` | Circle-vs-Click arbitration for a 7-frame hold is an undocumented call (no doc found); plausible, but nobody wrote it down. Also implicitly pins `ClickMaxHoldSeconds` ≥ 8f |
| 362 | BackAndForthWiggle_DoesNotEmitCircle | KEEP-INVARIANT | - | no | `"straight back-and-forth reversals must not register as a Circle"` | a straight line is not a circle, whatever the tuning |
| 385 | SnapshotRestoreMidCircle_StillEmitsCircle | KEEP-INVARIANT | - | no | `"circle accumulators must round-trip cleanly through InputParserState"` | snapshot round trip |
| 421 | LongBareHoldStationaryRelease_EmitsLongClick_NotClickOrStab | KEEP-DOCUMENTED | - | no | `Assert.True(buf.Peek(IntentType.LongClick…))` | HEAD commit e02f5b8 "long-LMB release slash" (code+commit only; no Plans/MAP text yet) |
| 443 | LongBareHoldWithSwipe_EmitsStab_NotLongClick | KEEP-INVARIANT | - | no | `"a swiped long hold belongs to Stab and must not also emit LongClick"` | one release → one gesture (exclusivity) |
| 466 | LongBareHoldWithCircle_EmitsCircle_NotLongClick | KEEP-INVARIANT | - | no | `Assert.False(buf.Peek(IntentType.LongClick…))` | exclusivity, same as 443 |
| 490 | LongShiftHoldStationaryRelease_EmitsNoLongClick | KEEP-DOCUMENTED | - | no | `"a Shift-opened long hold … must not emit LongClick"` | press-edge Shift ownership (6197f67, CMAP:39) |
| 510 | LongBareHold_CancelledByShiftOnReleaseFrame_EmitsNoLongClick | KEEP-DOCUMENTED | - | no | `"guard-cancelling a bare charge on the release frame must not emit LongClick"` | code+commit: GuardAction.Enter comment "Cancelling a bare LMB wind-up into Guard claims that hold". Weak cite; the parser-level rule (Shift on the release frame alone suppresses) is narrower than the doc |
| 531 | ClaimActivePress_SuppressesReleaseIntent_AndNextFreshPressStillWorks | KEEP-INVARIANT | - | no | `"claim must reset on the next fresh LMB press"` | API contract of ClaimActivePress |
| 563 | ClaimBareActivePress_SuppressesBareHold_ButLeavesShiftTapIntact | KEEP-INVARIANT | - | no | `Assert.True(buf.Peek(IntentType.Click…))` | API contract (bare vs Shift press claim) |
| 592 | SnapshotRestoreMidHold_PreservesClaimedState | KEEP-INVARIANT | - | no | `"ActivePressClaimed must round-trip through InputParserState"` | snapshot round trip |

### MTile.Tests/Sim/GuardTests.cs — class GuardTests — 31 methods

Note: the class mirrors four PRIVATE CombatState constants as test literals (`PerfectWindowFrames = 7`, `FalloffFrames = 36`, `BreakRecoveryFrames = 30`, `CooldownFrames = 9`). Only the 7f window is in CLAUDE.md/OV. The timing model (refund, re-entry cooldown, break-needs-release, linear falloff to 0.75/0.5) is documented only in CombatState.cs comments and feature commits 70f457f / 89dac5d / 691a2d9 — not in any Plans/MAP doc.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 61 | HitInsideTheWindowIsAbsorbedCompletely | KEEP-DOCUMENTED | - | no | `Assert.True(g.Absorbed); Assert.Equal(0f, g.DamageScale)` | CLAUDE.md "7f perfect-window parry"; OV:220. Mirrors the 7 as a literal (fine, it is the documented number). Refund assertion is code+commit (89dac5d) |
| 78 | CleanBlockRefundsTheReEntryCooldown | KEEP-DOCUMENTED | - | no | `Assert.False(c.GuardOnCooldown(blockFrame + 1))` | code+commit 89dac5d "a clean block spends the stance but refunds the cooldown" |
| 96 | RefundDoesNotCarryPastTheDeactivationItPaysFor | KEEP-DOCUMENTED | - | no | `Assert.True(c.GuardOnCooldown(GuardFrame + 5))` | code+commit 89dac5d; one refund per block |
| 110 | BreakingTheGuardCostsTheCooldownToo | KEEP-DOCUMENTED | - | no | `Assert.False(c.GuardBlockRefund)` | code+commit (BreakGuard "a break is never free") |
| 121 | AbsorbedHitStampsFrameAndIncomingDirection | KEEP-INVARIANT | - | no | `Assert.Equal(1f, c.LastParryDir.Length(), 3)` | cue stamp contract (unit vector toward attacker) |
| 133 | ChargedFlagTracksWhetherRetaliateWasArmed | KEEP-DOCUMENTED | - | no | `Assert.False(strong.GuardCharged)` | OV:302 "a weak in-cone hit parries … and arms GuardCharged"; COMBAT_AND_CONTENT_ROADMAP §1.5 charge condition. 0.5 vs 3.0 straddle the 1.0 threshold widely |
| 150 | PenetrationRampsWithHowLongGuardWasHeld | SUSPECT-PINNED-NUMBER | medium | no | `Assert.InRange(gMid.DamageScale, 0.30f, 0.45f); Assert.InRange(gMid.KnockbackScale, 0.20f, 0.30f)` | bands derived from private consts 0.75/0.50 and the mirrored 36f falloff. Monotonic ramp claim is fine; the bands break on any retune. Rewrite candidate: yes (expose the consts, assert ≈ half of saturation) |
| 169 | HoldingGuardIndefinitelySaturates | SUSPECT-PINNED-NUMBER | high | no | `Assert.Equal(0.75f, g.DamageScale, 3); Assert.Equal(0.50f, g.KnockbackScale, 3)` | exact copies of private GuardMaxDamagePenetration / GuardMaxKnockbackPenetration; no doc number. Rewrite candidate: yes (assert saturates = value at +600 equals value at +300, < 1) |
| 185 | LeakedHitStampsTheBlockCueNotTheParryCue | KEEP-INVARIANT | - | no | `Assert.Equal(0, c.LastParryFrame)` | the two cues are exclusive; leak=1 at saturation is definitional |
| 202 | JustLateBlockStampsANearZeroLeak | SUSPECT-PINNED-NUMBER | medium | no | `Assert.Equal(1f / FalloffFrames, c.LastBlockLeak, 3); Assert.Equal(g.DamageScale, 0.75f * c.LastBlockLeak, 4)` | mirrored 36f falloff and the 0.75 saturation. Claim ("near zero", "same t") is legit. Rewrite candidate: yes (assert leak < small ε and DamageScale/leak equals the saturated DamageScale) |
| 216 | PerfectBlockLeavesNoLateBlockCue | KEEP-INVARIANT | - | no | `Assert.Equal(0, c.LastBlockFrame)` | cue exclusivity |
| 229 | AnythingThatGetsThroughBreaksTheGuard | KEEP-DOCUMENTED | - | no | `Assert.True(c.GuardBroken)` | OV:220 "heavies leak through and break it" |
| 244 | HeldGuardBlocksALightHitLate_WithoutBreaking | KEEP-DOCUMENTED | - | no | `Assert.True(g.Blocked); Assert.InRange(g.DamageScale, 0.05f, 0.30f)` | CLAUDE.md "held guard blocks pokes and mids (≤0.5) with chip"; OV:220 "15% chip". Range is wide around the doc's 15%. WeakDamage literal 0.5 could read public `GuardHoldMaxDamage` |
| 260 | HeldGuardLeaksAndBreaksOnAHeavyHitLate | KEEP-DOCUMENTED | - | no | `Assert.False(g.Blocked); Assert.True(c.GuardBroken)` | CLAUDE.md "heavies … beat it". LeakDamage 0.6 literal = first value over GuardHoldMaxDamage |
| 271 | HitFromBehindIsUnfilteredAndStillBreaksTheGuard | KEEP-DOCUMENTED | - | no | `Assert.Equal(1f, g.DamageScale); Assert.True(c.GuardBroken)` | Plans/HIT_AIRLOCK_PLAN.md:89 "Getting hit from behind breaks your stance" |
| 290 | AimedGuardBlocksWhereItPointsRegardlessOfFacing | KEEP-DOCUMENTED | - | no | `Assert.True(g.Absorbed)` | code+commit: CombatState.GuardDir comment, cone centred on aim (`GuardConeCos` public) |
| 303 | AimedGuardLeavesTheFacingSideOpen | KEEP-DOCUMENTED | - | no | `Assert.Equal(1f, g.DamageScale)` | same rule, the negative side |
| 316 | GuardAimSurvivesSnapshotRestore | KEEP-INVARIANT | - | no | `Assert.Equal(new Vector2(0f, -1f), c.GuardDir)` | snapshot |
| 329 | UnguardedHitIsUnfiltered | KEEP-INVARIANT | - | no | `Assert.Equal(1f, g.DamageScale)` | no guard → no filter |
| 345 | BreakRecoveryNeedsBothTheCountdownAndAReleasedButton | SUSPECT-PINNED-NUMBER | medium | no | `c.Tick(breakFrame + BreakRecoveryFrames - 1, guardHeld: true)` | the both-halves rule is legit (code+commit 70f457f) but is probed at the mirrored 30f boundary; a retune of the private 0.5 s fails it. Rewrite candidate: yes (expose `GuardBreakExpireFrame`, already public, and use it instead of the literal) |
| 366 | ReleasingEarlyDoesNotSkipTheCountdown | KEEP-DOCUMENTED | - | no | `Assert.True(c.GuardBroken)` | code+commit; checked at +1 frame, survives any retune |
| 379 | ReGuardingAfterRecoveryRestoresThePerfectWindow | KEEP-DOCUMENTED | - | no | `Assert.True(HitAt(c, reGuardFrame + 1).Absorbed)` | fresh stance = fresh 7f window (CLAUDE.md). Uses the mirrored 30f only to clear the break; would still pass after a retune because BeginGuard is direct |
| 397 | DeactivatingGuardStartsAReEntryCooldown | SUSPECT-PINNED-NUMBER | high | no | `Assert.False(c.GuardOnCooldown(releaseFrame + CooldownFrames))` | exact boundary on the mirrored private 9f (0.15 s). Rule itself is code+commit 691a2d9. Rewrite candidate: yes (read `GuardCooldownExpireFrame`, assert on-cooldown at release and off afterwards) |
| 412 | CooldownOutlastsThePerfectWindow | SUSPECT-VACUOUS | high | no | `Assert.True(CooldownFrames > PerfectWindowFrames)` | compares two test-local literals (9 > 7); never touches the code, cannot fail unless the test file is edited |
| 423 | GuardStateSurvivesSnapshotRestore | KEEP-INVARIANT | - | no | `Assert.True(c.GuardBroken); Assert.Equal(GuardFrame + 600 + BreakRecoveryFrames, c.GuardBreakExpireFrame)` | snapshot round trip. Mix: one line uses the mirrored 30f (would break on retune; compare to the pre-restore value instead) |
| 458 | CooldownSurvivesSnapshotRestore | KEEP-INVARIANT | - | no | `Assert.True(c.GuardOnCooldown(GuardFrame + 21))` | snapshot |
| 477 | MashingShiftCannotKeepGuardUp | KEEP-DOCUMENTED | - | no | `Assert.True(back - lastOfFirstRun > cooldown)` | wiring test: GuardAction reads the cooldown (code+commit 691a2d9). Mix: `cooldown` is recomputed from a 0.15 literal duplicating the private const, and the comment "dt is 1/30 here" is stale |
| 522 | GuardAllowsWalkingBackwardsWithLockedFacingAndFrontHemisphereAim | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, p.Facing); Assert.True(sawWalkBackSample)` | code+commit 0d31a44 (GuardAction: facing locked, half walk, ClampAimToFacing). Conflicts with older docs: AMAP:36 "Shift held, grounded, no L/R" and COMBAT_AND_CONTENT_ROADMAP:343 user answer "guard should not activate when player is holding down left or right". Docs look stale, but confirm with the owner. Mix: the WalkBack-band assertion couples 0.5× walk to the animation driver's speed thresholds |
| 581 | PressingShiftAndOppositeDirectionTogether_KeepsOriginalFacing | KEEP-DOCUMENTED | - | no | `Assert.Equal("GuardAction", …); Assert.Equal(1, ps[0].Facing)` | same as 522, and the same conflict with ROADMAP:343 ("should not activate when … holding left or right"). This one asserts guard ENTERS under Shift+Left, which is the exact case the roadmap answer forbids |
| 614 | GuardSurvivesDescendingStepsWithoutDropping | KEEP-DOCUMENTED | - | no | `Assert.Equal("GuardAction", p.CurrentActionName)` for f≥20 | code+commit: `AirborneDropGraceSeconds` comment "descending a step doesn't break guard". Mix: `sawFallingWhileGuarding` requires the movement layer to drop to FallingState on a 1-tile step, which is incidental (better step-down handling would fail it) |
| 665 | GuardStillDropsAfterFallingOffATallCliff | KEEP-DOCUMENTED | - | no | `Assert.True(guardDropped > firstFall + 5)` | same code comment ("walking off a real cliff still drops it"). The +5 is a loose lower bound |

### MTile.Tests/Sim/GrabTests.cs — class GrabTests — 17 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 54 | Grab_HoldsVictim_SetsGrabbedActive | KEEP-DOCUMENTED | - | no | `Assert.True(sawGrabbed…)` | OV:303 grab / OV:309 grabbed flag |
| 65 | Grab_PutsVictimInGrabbedState | KEEP-INVARIANT | - | no | `Assert.False(grabbedFlagWithoutState…)` | flag/state consistency (grabbed flag ⇒ GrabbedState) |
| 85 | Hold_AimedIntoFloor_DrivesVictimIntoIt | KEEP-DOCUMENTED | - | no | `Assert.True(maxImpulse > 100f…)` | commit 4448e28 "drop the terrain clearance clamp on the carry target"; OV:220 slam stun. 100 is a "real impact vs ≈0" floor. Low risk, but it is a magic number |
| 112 | Grab_HoldsNobody_DuringStartup | KEEP-DOCUMENTED | - | no | `firstGrabbedFrame - grabStartFrame >= SimFrames.FromSeconds(FrameData.GrabAction.Startup, Dt) - 1` | reads FrameData at test time |
| 134 | Hold_AimedIntoFloor_StunsTheVictim | KEEP-DOCUMENTED | - | no | `Assert.True(sawStun…)` | OV:220 stun from "a wall slam or moving-terrain crush" / crush-stun when held |
| 154 | Grab_NeverLatchesAThrownVictim | KEEP-DOCUMENTED | - | no | `Assert.False(sawGrabbed…)` | AMAP:91 "GrabAction never latches a Helpless victim"; OV:220 |
| 170 | Grab_LatchesAVictimInSlashHitstun | KEEP-DOCUMENTED | - | no | `Assert.True(sawGrabbed…)` | AMAP:91: Helpless = Launched/Stunned/thrown hitstun only, so plain hitstun is grabbable |
| 187 | Throw_IntoFloor_BouncesTheVictimUp | KEEP-DOCUMENTED | - | no | `Assert.True(maxUpAfterImpact > 120f…)` | code+commit 75a4897 "Slams bounce the victim up". Mix: 120 px/s floor tracks the private `ThrowLaunchBounce`; rewrite to "> 0 / comes back up" would be safer |
| 214 | Grab_EvictsTheVictimsLiveAttack | KEEP-DOCUMENTED | - | no | `Assert.True(slashLastWhileGrabbed <= grabbedFirst + 1…)` | code+commit 5c707f3; AMAP:63 OnHit/eviction. The `< slashFirst + 12` setup guard depends on S1 length but is a precondition check |
| 243 | Grab_IgnoresGuard | KEEP-DOCUMENTED | - | no | `Assert.True(sawGrabbed, "Guard must not prevent a grab…")` | CLAUDE.md "heavies and grabs beat it"; AMAP:91 |
| 257 | StruggleSlash_ErodesGrabStrength_AndBreaksGrab_WithoutStunningGrabber | KEEP-DOCUMENTED | - | no | `Assert.False(grabberHitstun…); Assert.True(minGrabStrength <= 0f)` | OV:303 "GrabbedSlash … erodes GrabStrength rather than dealing knockback". Script mash rate is sized to 6 hits within the 120f cap (comment), so a GrabStrength retune (todo.txt:48 "nerf struggle further") could make it time out; worth noting |
| 325 | Throw_FlingsVictim | KEEP-DOCUMENTED | - | no | `Assert.True(maxVx > 200f…); Assert.True(sawStun…)` | OV:220 "a throw (0.25 s)" stun; OV:303 "Throws stun the victim". 200 px/s is a loose floor on a 750 px/s swipe. `SwipeStepPx` comment still says "at Dt 1/30" (BACKLOG 5.20) |
| 370 | Grab_HoldsOnlyOneVictim | KEEP-REGRESSION | - | no | `Assert.False(farGrabbed…)` | commit ff3f899 "Grab holds one victim, not everyone in the field" |
| 388 | Throw_FlingsOnlyTheHeldVictim | KEEP-REGRESSION | - | no | `Assert.True(farVx < 50f…); Assert.False(farStunned…)` | same bug, ff3f899 |
| 417 | Throw_IntoWall_Bounces_NotPinned | KEEP-REGRESSION | - | **yes** | `Assert.True(reboundFrames >= 4…)` | commit 5dfa4f9 "let go on impact so the wall bounce stands". Thresholds (impulse > 300, Vx < −50 for 4/6 frames) depend on the swipe → impact speed and on stone not breaking; red now. Triage whether the bug came back or the fixture's impact speed changed |
| 466 | WhiffedGrab_CannotBeHeldPastLatchWindow | KEEP-DOCUMENTED | - | no | `Assert.InRange(grabFrames, 8, expectedMax)` (FrameData) and `endX - startX >= 14f && <= 30f` | main claim reads FrameData.Startup+LatchWindow. Mix: the lunge band 14–30 px and the lower bound 8 are pinned feel numbers (added in checkpoint 0d31a44); strip or derive |
| 499 | Grab_StepsForwardToCatchJustOutsideStaticReach | SUSPECT-PINNED-NUMBER | medium | no | `Assert.True(sawGrabbed, "…should catch a target 52 px ahead.")` | 52 px is a reach number (lunge + latch box), from checkpoint 0d31a44; no doc for the lunge. Rewrite candidate: yes (place the target at static-box edge + half the lunge, read from GrabAction) |

### MTile.Tests/Sim/GrabAimTests.cs — class GrabAimTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 70 | Grab_AimedAtVictimAbove_Latches | KEEP-DOCUMENTED | - | no | `Assert.True(got…)` | user todo "make grab box location move with mouse angle" (quoted in header), commit f986f32 |
| 77 | Grab_AimedStraightAhead_MissesVictimAbove | KEEP-DOCUMENTED | - | no | `Assert.False(got…)` | same rule. Fixture relies on a 2-tile ledge being just outside the box height, so a bigger box would fail it |
| 84 | Grab_AimedStraightAhead_StillLatchesLevelVictim | KEEP-DOCUMENTED | - | no | `Assert.True(got…)` | same rule (control) |
| 92 | Grab_AimedUpAtLevelVictim_Misses | KEEP-DOCUMENTED | - | no | `Assert.False(got…)` | same rule |
| 101 | Grab_CursorBehind_NeverReachesBackwards | KEEP-DOCUMENTED | - | no | `Assert.False(got…)` | hemisphere clamp "like the slash/stab aim" (header); GrabLockout bug 2 ("and from behind") |
| 112 | LatchRegion_FollowsAim_HemisphereClamped | KEEP-INVARIANT | - | no | `Assert.True(back.CenterX >= me.X - 1e-3f…)` | pure geometry rule, no numbers |
| 128 | GrabManeuver_AimFor_LandsTheBoxOnTheTarget | KEEP-INVARIANT | - | no | `Assert.True(r.Left < hb.Right && …)` | bot aim picker agrees with LatchRegion. Offsets (≤34 px) are hard-coded, so a shrunken reach would fail it |

### MTile.Tests/Sim/GrabLockoutTests.cs — class GrabLockoutTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 85 | Grabbed_Victim_CannotStartNonStruggleActions | KEEP-REGRESSION | - | no | `Assert.True(AllowedWhileGrabbed.Contains(cur)…)` | commit a04a76c bug 1 (header); OV:309 "BlocksAttack is grabbed-only" |
| 111 | Ungrabbed_SameInput_StartsBlockPaint | KEEP-INVARIANT | - | no | `Assert.True(sawPaint…)` | control that keeps 85 from being vacuous |
| 121 | Grabbed_Victim_CanStillStruggle | KEEP-DOCUMENTED | - | no | `Assert.True(sawStruggle…)` | OV:303 GrabbedSlash |
| 151 | Grab_CatchesAtCloseRange | KEEP-REGRESSION | - | no | `Assert.True(Grabs(16f)); Assert.True(Grabs(30f))` | control for the latch-box shrink (a04a76c). 16 px is body contact; 30 px is a mild reach pin |
| 158 | Grab_MissesBeyondShortRange | SUSPECT-PINNED-NUMBER | medium | no | `Assert.False(Grabs(68f), "…beyond its lunge + latch reach (68 px).")` | began as the a04a76c regression ("must not reach as far as Slash 1"), but checkpoint 0d31a44 added a lunge that deliberately reaches past Slash 1's tip and edited this test to a new literal 68 px. The 2×Slash1 and behind checks are fine. Rewrite candidate: yes (derive from lunge + LatchHalfX) |

### MTile.Tests/Sim/ClodGrabTests.cs — class ClodGrabTests — 8 methods

Rules come from commit c9ce073 ("terrain under the cursor wins the grab; held clod follows the cursor and bursts on enemies") and the `PressIsBlockGrab` comment. Plans/BLOCK_THROW_PLAN.md §4 predates them and describes the older pinned-to-hand radius. All four held-clod tests are red.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 72 | CursorOnBlock_WithEnemyNearby_IsBlockGrab | KEEP-REGRESSION | - | no | `Assert.DoesNotContain("GrabAction", seen)` | "The bug: a grabbable body nearby used to win a press aimed straight at a block" (c9ce073) |
| 83 | CursorInOpenAir_NextToEnemy_IsEntityGrab | KEEP-DOCUMENTED | - | no | `Assert.True(grabbed…)` | PressIsBlockGrab rule (code+commit c9ce073); OV:303 GrabAction 48/48 |
| 107 | CursorOnEnemyBody_OverTerrain_IsEntityGrab | SUSPECT-ASSUMED-DESIGN | medium | no | `Assert.Contains("GrabAction", seen)` | the test comment says "Judgement call: a cursor directly on the body beats the terrain under it". It is implemented in PressIsBlockGrab's comment, but no doc or owner statement backs it |
| 119 | CursorOnWallAboveEnemy_IsBlockGrab | KEEP-DOCUMENTED | - | no | `Assert.Contains("BlockGrabAction", seen)` | core rule of c9ce073: terrain under the cursor wins |
| 218 | HeldClod_FollowsCursorUpAndDown | SUSPECT-PINNED-NUMBER | medium | **yes** | `Assert.True(dyUp < -40f…); Assert.True(dyDown - dyUp > 60f…)` | the follow-the-cursor rule is code+commit, but the −40 / 60 px bands are feel numbers (the reach cap correctly reads `GrabHoldReach`). Rewrite candidate: yes (express as fractions of GrabHoldReach). Red: triage before rewriting |
| 243 | HeldClod_PressedIntoTerrain_DoesNotBurst | KEEP-DOCUMENTED | - | **yes** | `Assert.Equal(-1, t.DetonateFrame)` | BLOCK_THROW_PLAN.md:315 "a held clod is a physical object, it can't be dragged into the floor"; c9ce073 "Terrain contact never bursts a held clod" |
| 259 | HeldClod_TouchingEnemy_BurstsAndDamages | KEEP-DOCUMENTED | - | **yes** | `Assert.True(t.EnemyHealth < t.MaxHealth…); Assert.Equal(t.MaxHealth, t.HolderHealth)` | code+commit c9ce073. Watch todo.txt:11 "Following the initial throw, clods should hurt self". That is about thrown clods, not held ones, but the holder-untouched assertion may need revisiting with it |
| 274 | ThrownClod_StillBurstsOnTerrain | KEEP-DOCUMENTED | - | **yes** | `Assert.True(t.DetonateFrame > GrabFrames + 20…)` | BLOCK_THROW_PLAN / OV terrain-building: "a still release drops the clod" into the ordinary lob |

### MTile.Tests/Sim/DashTests.cs — class DashTests — 12 methods

Rules: Character/MAP.md:29 (HasDashed refills grounded/WallSliding/LedgeGrab), :39 (Dash intent = Space under Shift or Shift ≤3f after Space), :62 (Dash 56/60, airborne, not HasDashed); AMAP:37 (DashSlash only while DashState); commit ab781b7 (once per airtime, replaces the double jump without spending it, slice doesn't shorten the burst, outranks Grab/BlockGrab, guard ground-only). Dash burst constants are private hard-coded consts (CMAP:91), retuned 270→220 on 2026-11-19.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 72 | AirChord_DashesTowardTheCursor | KEEP-DOCUMENTED | - | no | `Assert.True(Vector2.Dot(dir, aim) > 0.98f…)` | ab781b7 "throws the body toward the cursor". Mix: `travel > 25f` over 9f is a BurstSpeed pin (comment already stale: "10f burst, ~37 px") |
| 96 | SecondChordInTheSameAirtime_DoesNothing | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, t.Dashes)` | CMAP:62 "not HasDashed" |
| 111 | ShiftAlone_GuardsOnTheGround_AndNeverInTheAir | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain(nameof(GuardAction), air.Actions)` | AMAP:36 "grounded"; ab781b7 "Guard is now ground-only" |
| 126 | AirSpaceAlone_StillDoubleJumps_AndTheChordDoesNotSpendIt | KEEP-DOCUMENTED | - | no | `Assert.True(dash >= 0 && dj > dash + 20…)` | ab781b7 "replacing the double jump rather than spending it" (+20 is just the script gap) |
| 146 | SpaceUnderAHeldGroundGuard_JumpsAndDashes | KEEP-DOCUMENTED | - | no | `Assert.True(guard >= 0 && dash >= 50 && dash <= 52…)` | CMAP:39 "Space under Shift" → Dash. Window 50–52 is tied to the script's press frame (50), i.e. "at once", not a tuning number |
| 160 | ShiftWithTheJumpPress_DashesOffTheTakeoff | KEEP-DOCUMENTED | - | no | `Assert.True(f >= 40 && f <= 44…); Assert.True(t.Vel[f].X > 200f…)` | CMAP:39/62 take-off dash. Mix: `Vel.X > 200` is ~95% of the private BurstSpeed 220, so any burst nerf breaks it. Strip it or read the constant |
| 177 | Landing_HandsTheDashBack | KEEP-DOCUMENTED | - | no | `Assert.Equal(2, t.Dashes)` | CMAP:29 HasDashed refill on ground |
| 192 | ClickDuringDash_Slices_ThenPaysTheTail | KEEP-DOCUMENTED | - | no | `Assert.Equal(nameof(RecoveryAction), t.Actions[end])`; tail from `FrameData.DashSlash.EndLag` | AMAP:37 + FrameData read at test time. Mix: `Vel[cut].X > 150f` pins momentum against BurstSpeed; `cut <= dash + 8` is loose |
| 216 | ClickWithoutADash_IsAnOrdinaryAirSlash | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain(nameof(DashSlash), t.Actions)` | AMAP:37 "only while ctx.CurrentMovement is DashState" |
| 228 | ZzzProbe_ClickWithShiftStillHeld | SUSPECT-VACUOUS | high | no | (no Assert; only `output.WriteLine`) | debug probe left in as a [Fact]; cannot fail; its scenario is covered by line 243 with assertions. Its `Zzz` prefix also keeps it out of `full` |
| 243 | ClickWithShiftStillHeld_IsTheDashSlash_NotAGrab | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain(nameof(GrabAction), …); Assert.True(cut == dash + 3…)` | ab781b7 "outranks Grab/BlockGrab so a press with Shift still held is the slice". Mix: the exact `cut == dash + 3` pins input-to-action latency; `<=` would carry the claim |
| 262 | SliceDoesNotShortenTheDash | KEEP-DOCUMENTED | - | no | `Assert.Equal(plain.DashFrames, cut.DashFrames); |Δx| < 1` | ab781b7 "without shortening the burst"; relational. Mix: the last line `> 42f` over 14f is a BurstSpeed pin (comment "~48 px" is already off after the 11-19 retune) |


### CombatClankTests.cs — class CombatClankTests (8) + CombatClankSimTests (1) — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 54 | EvenSwings_CancelEachOther | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, r.P1.Hits); Assert.Single(r.Clanks)` | CODEBASE_OVERVIEW:340 "within 20% both are cancelled". Damage values are test-authored, not game tuning. |
| 65 | WithinBand_StillCancelsBoth | KEEP-DOCUMENTED | - | no | 0.5 vs 0.6 → both 0 hits | OVERVIEW:340 20% band (`ClankDamageBand` 0.2; 0.1 ≤ 0.12). Sits near the band edge, so a band retune could flip it; could read `CombatSystem.ClankDamageBand` to build the pair. |
| 74 | StrongerSwing_WinsTheClank | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, r.P1.Hits)` | OVERVIEW:340 "otherwise only the weaker". The `Metal == false` for Blade-vs-Blunt sub-assert matches the ClankMetal/ClankBlast split in the same paragraph. |
| 85 | NonMelee_PassesThrough | KEEP-DOCUMENTED | - | no | `Assert.Empty(r.Clanks)` | OVERVIEW:340 "projectiles, fields … are `None`". |
| 95 | SameSide_DoesNotClank | KEEP-INVARIANT | - | no | `Assert.Equal(2, r.P2.Hits)` | Clank is only between opposing hitboxes. |
| 106 | Cancellation_PersistsAcrossFrames_AndSnapshot | KEEP-DOCUMENTED | - | no | `restored.P2.Hits == 0` after `RestoreDedupe` | OVERVIEW:340 ClankedMark "lands on no entity for the rest of its broadcast … snapshots for free". Also a rollback invariant. |
| 124 | WallBetweenOrigins_NoClank | KEEP-DOCUMENTED | - | no | `Assert.Empty(r.Clanks)` | OVERVIEW:340 "contact point in sight of both origins". |
| 136 | ClankedAttacker_GetsRecoilAndHitstop_LikeAParry | KEEP-DOCUMENTED | - | no | `Assert.Equal(stop, r.Combat.PeekHitstop(10))` | OVERVIEW:340 "its attacker gets what a parried one gets (recoil + hitstop off its authored impulse)". Expected value is computed from `CombatState.HitstopSecondsFor` at test time. |
| 187 | SimultaneousSlashes_Clank_NobodyHurt (Theory 22/28) | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, both.Clanks); D1==0; D2==0` | End-to-end version of OVERVIEW:340. A solo-swing precondition guards against passing for the wrong reason. The gaps are scenario setup, not tuning. |

### Sim/CombatFeelTests.cs — class CombatFeelTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 35 | Hitstun_KnockbackDisplaces_DespiteHoldingAgainstIt | KEEP-REGRESSION | - | no | `maxX >= baseX + 8f` | The file header calls these "regression tests": before Phase 1 the walk brake erased knockback. Also backed by LATTICE_SCENARIOS.md row 14 ("the fold does not fight combat momentum"). The 8 px threshold is loose. |
| 96 | HoldField_Slash1_KeepsVictimInRange_DespiteWalkingAway | SUSPECT-ASSUMED-DESIGN | high | skip | `xAtHoldEnd <= victimStart.X + 1f` | Its own Skip reason says it "asserts the behaviour that was deliberately removed" (HoldVictims is off, and the combo-gap continuation is gone). It is dead weight: delete it, or rewrite it against HoldVictims if retention ever returns. |

### Sim/CombatHitstunTests.cs — class CombatHitstunTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 22 | Hitstun_AllowsJumpAfterSlashLands | KEEP-DOCUMENTED | - | no | `Assert.True(jumpedInHitstun, …)` | OVERVIEW:220 "Hitstun does not block the jump". Its comments still describe the old "gate" (stale prose, correct assertion). The frame-pinned script (click at f13, jumps from f17) is setup. |
| 136 | Hitstun_Sanity_VictimJumpsWhenNotHit | SUSPECT-VACUOUS | low | no | `Assert.True(sawJump, …)` | It was the anti-vacuity partner of the old "no jump in hitstun" assertion. Now that the main test asserts the victim DOES jump, its stated purpose is gone, and it only re-checks that a jump works, which many movement tests already cover. |
| 196 | Launch_StabHit_LaunchesVictim_WithoutStun | KEEP-DOCUMENTED | - | no | `Assert.False(sawStunActive)`, `sawLaunched` | CLAUDE.md: stun is declared per hitbox and never inferred; the heavies (Stab) launch. `maxVx > 100f` is a loose sanity floor. |
| 264 | Crush_HardFallDealsDamage | KEEP-DOCUMENTED | - | yes | `minHealth < startHealth` | OVERVIEW:224 "a hard fall or a slam into a wall still bills you". Listed red in BACKLOG §5 (2026-10-19 slowdown list). Note: it hand-rolls a loop (`player.Update` + `PhysicsWorld.StepSwept`, no `Simulation`), so the red may be the harness, not the rule. Worth investigating as a bug rather than deleting. |
| 343 | Stun_Slash1_DoesNotStun | KEEP-DOCUMENTED | - | no | `Assert.False(sawStun)` | CLAUDE.md: stun is declared per hitbox; S1 declares none. The comments still cite a dead "350 stun threshold" (stale prose). |

### Sim/CombatSensorTests.cs — class CombatSensorTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 66 | Falling_TouchesTheFloorFace | KEEP-INVARIANT | - | no | `Assert.Equal(0.2f, c.Value.T, 3)` | Pure sweep geometry: 2 px gap over a 10 px sweep gives T 0.2. Not tuning. |
| 77 | FastSweep_DoesNotTunnelAThinWall | KEEP-INVARIANT | - | no | `Center.X == 2*Ts - Half` | Anti-tunnelling. |
| 86 | StartingOverlap_CountsOnlyAheadOfTheMotion | KEEP-INVARIANT | - | no | `Assert.Null(Sense(..., (0,-10)))` | Sweep semantics. |
| 97 | Buried_FliesOutWithoutTouching | KEEP-INVARIANT | - | no | `Assert.Null(...)` | Sweep semantics (a buried clod can escape). |
| 104 | Body_TouchedFirst_AndNothingIsApplied | KEEP-INVARIANT | - | no | `foe.Hits == 0`, own faction passed through | World/MAP.md:25 SensorContact ("swept first-contact reports"); a sensor applies nothing. |
| 122 | RoundShape_ReachesACornerAtItsRadius | KEEP-INVARIANT | - | no | `InRange(dist, 0.95*Half, 1.01*Half)` | Polygon geometry; the bound is the 12-gon inradius. |
| 138 | TerrainUnderASensor_TakesNoDamage | KEEP-INVARIANT | - | no | `Assert.Empty(chunks.Damage.Damaged)` | A sensor applies nothing (file header, World/MAP). |

### Physics/HitResolverTests.cs — class HitResolverTests — 14 methods

All inputs (masses, speeds, e) are authored by the test. None are game tuning. The plan's formulas are the spec.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 33 | Impulse_MatchesLegacyDivision_AndEchoesAuthoredImpulse | KEEP-INVARIANT | - | no | `TargetDeltaV == (400,-200)` | Impulse mode is impulse/mass by definition; HIT_MOMENTUM_PLAN "Impulse mode must reproduce the legacy". |
| 44 | Impulse_ScaleMultipliesDeltaVAndStrength_NotRecoil | KEEP-DOCUMENTED | - | no | `res.Impulse.X == 100` (unscaled) | Legacy parity ("as CombatSystem did"); HIT_MOMENTUM_PLAN. |
| 55 | Impulse_ImmovableTarget_NoDeltaV | KEEP-INVARIANT | - | no | `TargetDeltaV == Zero` | mass ≤ 0 means immovable. |
| 67 | Collision_LightTarget_PingsOffWithReflectedApproach | KEEP-DOCUMENTED | - | no | `expected = 1.5*mu*400/0.1` | HIT_MOMENTUM_PLAN §2, "m_t ≪ m_s … ping-pong". |
| 85 | Collision_EqualMass_BouncesAtHalfClosingSpeedScale | KEEP-DOCUMENTED | - | no | `(1+e)·u/2` | HIT_MOMENTUM_PLAN §2, equal-mass regime. |
| 99 | Collision_HeavyTarget_BarelyMoves_RecoilExceedsEqualMassCase | KEEP-DOCUMENTED | - | no | `heavy.Impulse.X > equal.Impulse.X` | HIT_MOMENTUM_PLAN §2, heavy regime. |
| 116 | Collision_TangentialVelocityUntouched | KEEP-DOCUMENTED | - | no | `TargetDeltaV.Y == 0` | HIT_MOMENTUM_PLAN "tangential velocity untouched". |
| 127 | Collision_AttackerVelocityAddsToClosingSpeed | KEEP-DOCUMENTED | - | no | `rp.Strength == rs.Strength + 150` | HIT_MOMENTUM_PLAN `v_s = attackerVel + n*StrikeSpeed`. |
| 142 | Collision_FleeingTarget_ClampsToZero_MinLaunchFloors | KEEP-DOCUMENTED | - | no | `TargetDeltaV.X == 80` | HIT_MOMENTUM_PLAN `max(u,0)` + "Launch floor". |
| 155 | Collision_ImmovableTarget_NoDeltaV_FullRecoil | KEEP-DOCUMENTED | - | no | `Impulse.Y == -1.5*m_s*400` | HIT_MOMENTUM_PLAN m_t→∞ limit. |
| 179 | TileRecoil_ReflectsApproachWithMaterialRestitution | KEEP-DOCUMENTED | - | no | `-1.7*400*0.5` | HIT_MOMENTUM_PLAN §3 item 3 TileRecoil formula. |
| 192 | TileRecoil_Retreating_NoRecoil_EvenWithFloor | KEEP-DOCUMENTED | - | no | `== Vector2.Zero` | Same section, "zero when retreating". |
| 202 | TileRecoil_SlowApproach_FloorGuaranteesPogo | KEEP-DOCUMENTED | - | no | `recoil.Y == -380` | Same section, "floored at MinRecoilSpeed". The 380 here is a test input, not read from StabAction. |
| 213 | Resolve_IsPure | KEEP-INVARIANT | - | no | `a.TargetDeltaV == b.TargetDeltaV` | Determinism. It is close to trivially true for a static pure function, but it is cheap and it is the stated invariant. |

### HitResolverStrengthTests.cs — class HitResolverStrengthTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 17 | PlayerVictim_ImpactStrengthEqualsDv | KEEP-DOCUMENTED | - | no | `ImpactStrength(res.Impulse) == |dv|` | OVERVIEW:220 "Hitstop reads ImpactStrength — the delivered impulse ÷ the player's mass". |
| 24 | HeavierTarget_MovesLess_ButHitsHarder | KEEP-DOCUMENTED | - | no | `heavy dv < light dv; heavy strength > light` | HIT_MOMENTUM_PLAN §2 regimes. |
| 34 | HeavyStriker_CapsTheLaunchNear_OnePlusE_TimesSpeed | KEEP-DOCUMENTED | - | no | `InRange(dv, (1+e)*speed*0.99, (1+e)*speed)` | HIT_MOMENTUM_PLAN `Δv_t ≈ (1+e)·u` limit. |

### Sim/HitboxOcclusionTests.cs — class HitboxOcclusionTests — 13 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 58 | Entity_BehindWall_NotHit_WhenOccluded | KEEP-DOCUMENTED | - | no | `target.Hits == 0`; legacy (no origin) `== 1` | World/MAP.md:54 entity pass "occlusion tests"; OVERVIEW clank/origin sightline. |
| 71 | Entity_NoWall_Hit_WhenOccluded | KEEP-INVARIANT | - | no | `Hits == 1` | Control case: occlusion must not block a clear line. |
| 86 | Entity_PeekingAroundCover_Hit | KEEP-INVARIANT | - | no | `target.Hits == 1; hidden.Hits == 0` | Line-of-sight geometry (corner sampling). Only the file header documents the corner-sampling choice, but it is a correctness property. |
| 105 | Entity_BehindWall_Hit_WhenSameHitBreaksWall | KEEP-DOCUMENTED | - | no | cell empty + `Hits == 1` | World/MAP.md:52-54: the tile pass runs before the entity pass. |
| 120 | Tiles_AirGap_WeakHit_OnlyFrontCellDamaged | KEEP-DOCUMENTED | - | no | `Damage.Get(2,0) == 0` | World/MAP.md:53 "sort nearest-first and filter by … reachable". |
| 132 | Tiles_AirGap_StrongHit_PunchesThrough | KEEP-DOCUMENTED | - | no | both cells Empty | Same, nearest-first propagation within one pass. `StoneHP` derives from `TileDamage.TileMaxHP`. |
| 145 | Tiles_TwoDeep_HalfHits_BreakFrontThenBack | KEEP-DOCUMENTED | - | no | back cell damaged the frame the front breaks | Same. |
| 167 | Tiles_NoOrigin_DamagesHiddenCells | KEEP-DOCUMENTED | - | no | both cells 0.5 | The legacy no-origin path ("optionally … if Occluded"). |
| 179 | Tiles_FloorFromAbove_WholeTopSurfaceReachable | KEEP-INVARIANT | - | no | all 6 cells 0.5 | Grazing-angle reachability (no false occlusion). |
| 190 | Tiles_FloorFromAbove_SecondRowShielded | KEEP-INVARIANT | - | no | row 1 == 0 | Occlusion correctness. |
| 206 | Tiles_HoleInFloor_ExposesCellBeneath | KEEP-INVARIANT | - | no | `(1,1)==0.5`, neighbours 0 | Occlusion correctness. |
| 223 | DamageDisc_DamagesExposedRing_NotBehind | KEEP-DOCUMENTED | - | no | face cells 0.5, diagonals 0 | World/MAP.md:94 `TileReach.DamageDisc`. |
| 248 | DamageDisc_StrongBlast_CascadesOutward | KEEP-DOCUMENTED | - | no | `broken >= 8` | Same; a lower bound, not a pinned count. |

### Sim/HitEvictionTests.cs — class HitEvictionTests — 12 methods

Shared trap: every scenario rides a frame-pinned script (`StabLand = 43`, a 16-frame swipe, `idleFrames`). A stab startup retune silently moves the hit frame. The guard-timing tests then stop testing what their names say: for example, `GuardRaisedJustInTime` may no longer be inside the 7f window. Read the land frame from `FrameData`/`StabAction` instead.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 110 | ArmoredStab_TanksLightSlash_NoFlinch | KEEP-DOCUMENTED | - | no | `DoesNotContain(true, hitstun)`; `stabFrames >= 34` | HIT_AIRLOCK_PLAN §4 (armored hit: damage lands, no hitstun, no eviction); OVERVIEW:220 "the stab's armor is grounded-only". Mix: the `>= 34` is pinned to the 36f activation; derive it from FrameData. |
| 137 | HeavyHit_EvictsVictimsStab_MidSwing | KEEP-DOCUMENTED | - | no | `stabFrames >= 2 && <= 16`; recovery within hit+2 | HIT_AIRLOCK_PLAN §2 (involuntary eviction through Recovery). The 16 bound is a magic window. |
| 168 | GuardBrokenByHit_StaysDownWhileShiftIsHeld | KEEP-DOCUMENTED | - | no | `guardBack < 0` | OVERVIEW:220 "heavies leak through and break it"; HIT_AIRLOCK_PLAN "out-of-cone hit evicts guard". The release-gated half is documented only in CombatState.cs:286 and commit 70f457f. |
| 208 | GuardRaisedJustInTime_AbsorbsCompletely | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, damage)` | CLAUDE.md "7f perfect-window parry". Depends on the pinned `StabLand` (see trap). |
| 226 | CleanBlock_DropsGuardThenRearmsImmediately | SUSPECT-ASSUMED-DESIGN | low | no | `back - lastOfRun <= 2` | "Clean block refunds the cooldown" is in no doc. It comes only from feature commit 89dac5d plus the `GuardBlockRefund` code comment. It is clearly deliberate, so it is probably a keep, but it is a design choice the docs don't record. The `<= 2` frames is magic. |
| 249 | GuardHeldSinceLongBefore_LeaksTheHitThrough | KEEP-DOCUMENTED | - | no | `damage > 0`; `guardBack < 0` | OVERVIEW:220, a heavy (stab) leaks through a held guard and breaks it. The name and rationale ("stale guard", parking on Shift) encode the superseded penetration-falloff model, but the assertion still matches the current rule. Rename it. |
| 269 | GuardReturnsAfterReleasingTheButton | KEEP-DOCUMENTED | - | no | `guardBack >= 85` | CombatState release gate (see 168); 85 is the script's own release + re-press frame. Mix: the 30-frame release gap assumes the 0.5 s break recovery. |
| 394 | StabWithinPassiveStepOffCoyote_TanksLightSlash_NoFlinch | SUSPECT-PINNED-NUMBER | medium | no | `releaseAirFrames: 3`; `Assert.Equal(1f, boost, 3)`; `frames >= 32` | Coyote armor grace is documented only in a code comment (HeavyActions.cs:193-255, `ArmorCoyoteSeconds = 5f/60`). The docs say only that stab armor is grounded-only. "3 airborne frames" is pinned to the 5f const. Rewrite candidate: yes (derive from `StabAction.ArmorCoyoteSeconds`). The `boost == 1` assertion is extra pinning. |
| 408 | StabAfterPassiveStepOffCoyoteExpires_FlinchesToLightSlash | KEEP-DOCUMENTED | - | no | `Assert.False(grounded)`; `hitstun` | OVERVIEW:220 "stab's armor is grounded-only": an airborne stab flinches. Mix: `releaseAirFrames: 7` is pinned to the 5f coyote window, and `frames <= 18` is magic; derive both. |
| 421 | StabAfterJumpTakeoff_NoCoyoteArmor_FlinchesToLightSlash | KEEP-DOCUMENTED | - | no | `Assert.False(grounded)`; `hitstun` | Same doc: a jump-stab is airborne, so it has no armor. `frames <= 18` is magic. |
| 434 | GroundSlash3WithinPassiveStepOffCoyote_FiresAndTanksLightSlash | SUSPECT-ASSUMED-DESIGN | medium | no | `Assert.False(sawAirSlash)`; `LastArmorHitFrame > 0` | No doc says S3 carries superarmor, or that S3 should fire from FallingState (instead of AirSlash1) during step-off coyote. The rule lives only in SlashActions.cs:133 `GroundCoyoteSeconds`. The heavily choreographed script (teleporting P1 mid-step) adds snapshot fragility. |
| 522 | JumpAfterGroundSlash2_DoesNotGetCoyote_BlocksGroundSlash3 | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.False(sawS3)` | No doc says jumping out of S2 should forfeit S3. It follows from S3 being a ground move plus the code-comment coyote rule, so it is plausible, but it is a design opinion. |

### Sim/HitFlashTests.cs — class HitFlashTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 16 | Stamp_FiresOnce_AndDecaysToZero | KEEP-INVARIANT | - | no | re-stamp the same id → decays; a new id → relit | Edge-detect contract. The tracker Seconds/Peak are set by the test, so a retune can't break it. |
| 44 | OldStamp_NeverRefires_WhileTheTargetKeepsBeingStamped | KEEP-REGRESSION | - | no | `Intensity == 0` for 20 s | The comment names the bug: "It used to prune 5 s after … and re-fire … forever". |
| 56 | Targets_AreIndependent_AndZeroStampIsIgnored | KEEP-INVARIANT | - | no | `Intensity(B) == 0` | Per-target isolation. |
| 68 | HitFlashSystem_LightsThePlayerThatWasHit | KEEP-INVARIANT | - | no | `lit > 0`; thrower 0; 0 after 30 frames | Right target flashes and it fades. Mild dependency: the shipped flash duration must stay under 0.5 s (GAMEPLAY_VISUAL_POLISH may retune it). |
| 108 | Whiten_BrightensWithoutTouchingAlpha | KEEP-INVARIANT | - | no | `faded.R <= faded.A` | Premultiplied-alpha validity. |
| 123 | EntityHitStamp_IsSetOnHit_AndSurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `restored.HitGeneration == 1` | Snapshot round trip (CLAUDE.md rollback rules). |

### Sim/DirectDamageTests.cs — class DirectDamageTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 41 | EveryHit_ComesStraightOffHp | KEEP-DOCUMENTED | - | no | `Health == full - i*HitDamage` | CLAUDE.md "a hit takes `Hitbox.BodyDamage` straight off". HitDamage is the test's own hitbox value. |
| 60 | Knockback_IsIndependentOfDamageAlreadyTaken | KEEP-DOCUMENTED | - | no | fresh vx == battered vx | CLAUDE.md "Knockback is a flat property of the attack". |
| 82 | Regen_WaitsOutTheDelay_ThenTricklesBack | SUSPECT-PINNED-NUMBER | medium | no | `Idle(120)` inside "the 3 s delay"; `Health < hurt + HitDamage` after 2 s | Regen delay and rate are private consts (`PlayerCharacter.RegenDelaySeconds = 3.0`). No doc describes regen. "2 s of regen must not buy back a slash" is a feel opinion (commit 809c31c). Rewrite candidate: yes for the delay half (expose the const and derive the frame counts). The rate bound is an opinion. The `Health <= MaxHealth` half is an invariant. |
| 120 | Respawn_ClearsTheTally_AndRefills | KEEP-INVARIANT | - | no | `DamageTaken == 0; Health == MaxHealth` | A new life resets. The comment mentions clearing the regen delay but the test doesn't assert it (a possible gap). |
| 192 | Stab_LaunchesFarHarderThanASlash | KEEP-DOCUMENTED | - | no | `stab.peakVx > slash.peakVx * 2.5f` | CLAUDE.md "the heavies (Stab, …) launch". Mix: the 2.5× factor is a judgment threshold. A sturdier rewrite asserts `Combat.Launched` for the stab and not for the slash. |
| 211 | ALightSlash_ShovesRatherThanLaunches | SUSPECT-PINNED-NUMBER | medium | no | `slash.peakVx < 160f` | 160 px/s is a hand-picked bound tied to S1's MinLaunch (100) and its old 180 shove. "Pokes don't launch" is documented (only the heavies carry LaunchDecay). Rewrite candidate: yes (`Assert.False(victim.Combat.Launched)`, or a bound read from S1's FrameData/MinLaunch). |

### Sim/HitFeelOverhaulTests.cs — class CombatHitFeelOverhaulTests — 9 methods

Provenance: the whole file arrived in one checkpoint commit (0d31a44) citing "todo.txt N.1 + O". Those items no longer exist in todo.txt (91 lines), and no Plans doc describes the body-damage hitstop ladder. The only doc trace is todo.txt:49 "4f/10f hitstop" (block/parry). OVERVIEW:220 still says hitstop reads `ImpactStrength`, which contradicts this ladder. Either the overview is stale or the ladder is undocumented.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 46 | HitstopLadder_ScalesByBodyDamageAndSweetSpot | SUSPECT-PINNED-NUMBER | medium | no | `PokeHitstop == ForBodyDamage(0.30f)`, `Mid == ForBodyDamage(0.55f)`, `Heavy == …(1.25f)` | It mirrors the function's if-chain boundaries (0.30/0.55/0.75/1.25) literally, so any tier retune breaks it, and no doc states the tiers. Rewrite candidate: yes. Assert monotonicity, the zero-damage → 0 case, and the sweet flag → top tier. Keep the `hitstopSecondsOverride` and struggle-exemption halves as they are (legit contracts). |
| 89 | GroundSlash1AndCrouchSlash_Produce3FrameSymmetricHitstop | SUSPECT-PINNED-NUMBER | medium | no | `Assert.Equal(3, p2Frozen)` | The literal 3 frames is pinned. The attacker/victim symmetry (`p2Frozen == p1Frozen`) is the real invariant, and S1 being a poke is documented (CLAUDE.md pokes 0.20–0.30). Rewrite candidate: yes (expected = `SimFrames.FromSeconds(HitstopSecondsForHit(...))`, as the guard tests already do). |
| 129 | HeldBlock_ProducesExact4FrameSymmetricHitstop_NotOverwrittenByConnectHitstop | KEEP-DOCUMENTED | - | no | `Assert.Equal(expected, p2Frozen)` where expected reads `GuardBlockHitstopSeconds` | todo.txt:49 "4f/10f hitstop"; OVERVIEW:220 held guard blocks pokes, no hitstun. It reads the const at test time. `LastBlockLeak == 0` sits oddly beside the documented "15% chip". Check whether leak ≠ chip. |
| 176 | PerfectParry_OfHeavyStab_ProducesExact10FrameSymmetricHitstop | KEEP-DOCUMENTED | - | no | expected from `GuardParryHitstopSeconds` | todo.txt:49 + CLAUDE.md 7f parry. The guard-at-`stabEntered + 7` timing assumes the stab's startup (mild pin). |
| 218 | ArmoredHit_StampsArmorCue_Applies2FrameSymmetricMicroFreeze_NoFlinch | KEEP-DOCUMENTED | - | no | `Assert.False(p2EverHitstun)`; expected from `ArmorHitstopSeconds` | HIT_AIRLOCK_PLAN §4 + OVERVIEW "superarmor reads dv". Mix: `p2StabFrames >= 30` is pinned. |
| 280 | PerfectChargeStab_SetsLastHitWasSweet_And15FrameSymmetricHitstop | SUSPECT-PINNED-NUMBER | medium | yes | `LeftClick = f >= 1 && f <= 62` ("inside ChargeRampSeconds 1.0s + SweetSpotSeconds 0.1s") | The hold length is hand-pinned to the charge ramp and sweet-spot window, and the 15f tier is undocumented. It is red, plausibly because the window moved. Rewrite candidate: yes (derive the hold from `RecoveryAction.ChargeRampSeconds`/`InSweetSpot`). The `LastHitWasSweet` stamp itself is a fair contract. |
| 323 | StandstillGroundCombo_S1_S2_S3_AllThreeConnect (Theory 28/36/44) | SUSPECT-PINNED-NUMBER | medium | no | `InRange(DamageTaken, 1.10f, 1.20f) // 0.25+0.30+0.60`; `attackerAdvance > 5f && < 38f` | The main claim (S1→S2→S3 is a true combo) is documented in OVERVIEW:220. But the damage sum is hand-typed from FrameData, and the 5–38 px "micro-step shouldn't feel like a dash" window is a feel opinion. Rewrite candidate: yes (sum the BodyDamage values from source and drop or loosen the advance window). The finisher hitstop is read from the const. |
| 365 | HoldingBackDuringGroundSlash_SuppressesForwardMicroStep | SUSPECT-ASSUMED-DESIGN | medium | no | `dx <= 0.5f` | Character/Action/MAP.md:82 only says the S1 follow-through micro-step exists. Nothing says holding back must cancel it. The checkpoint commit added it with no plan. |
| 383 | NewCombatStateFields_SurviveCopyFromAndSimulationSnapshot | KEEP-INVARIANT | - | no | `LastArmorHitFrame == 123` after Restore | Snapshot round trip. Character/Action/MAP.md:84 says hand-listed `CopyFrom` fields silently fail rollback. |


### MTile.Tests/Sim/CombatNeutralInteractionTests.cs — class CombatNeutralInteractionTests — 18 methods

File header states the intent outright: "pins the current sim behavior so balance passes ... immediately show what changed". Several assertion messages say "currently". All added in c08c0d5 ("neutral tests and guard/crouch-slash/charge balance") or the 0d31a44 checkpoint. No fixed bug is cited anywhere in the file.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 72 | CrouchSlash_VsGroundSlash1_AtTipRange_OutrangesAndRecoversFaster | SUSPECT-SNAPSHOT | high | no | `Assert.Equal(0f, dmgByS1, 3); Assert.True(p1FirstFree < p2FirstFree)` + `InRange(dmgByCrouch, 0.20f, 0.30f)` | Matchup outcome at a hand-chosen 54 px gap with inputs timed around a clank ("so the two equal-tier pokes don't clank on f8"). No doc says CrouchSlash outranges or out-recovers S1. Also pins damage 0.25 (CrouchSlash `BodyDamageScale` 0.5, "poke"). Side finding: CODEBASE_OVERVIEW:220 lists "crouch" among mids 0.35–0.50, but the code and this test say 0.25. One of them is stale. |
| 119 | CrouchSlash_VsShortHop_MeasuresWhetherJumpClearsHitbox | SUSPECT-SNAPSHOT | high | no | `Assert.Equal(0f, dmg, 3)` | The name says "measures whether", but the test asserts one answer (the jump clears) at 46 px with a 7f hop. Neither the doc nor the comments give a rule that a short hop must beat a low slash. |
| 155 | CrouchSlash_FullyCrouched_HitsStandingOpponent | SUSPECT-PINNED-NUMBER | medium | no | `Assert.InRange(dmg, 0.20f, 0.30f)` | The legit claim is that a crouch slash from full crouch hits a standing adjacent body. The damage band is hard-coded. Rewrite candidate: yes (assert dmg > 0, or read the damage from the slash). |
| 182 | ChargedStabWalkIn_CanCancelDirectlyIntoGuardToParryInterrupt | SUSPECT-SNAPSHOT | medium | no | `Assert.True(sawGuard, "P1 can currently cancel a walking stab charge directly into GuardAction"); Assert.True(parried, ...)` | The message says "currently". Guard-out-of-charge is plausibly covered by the airlock (HIT_AIRLOCK_PLAN), but the parry depends on a 2-frame reaction landing inside the 7f window at a 36 px trigger. That timing is incidental. |
| 231 | WhiffedSlash_GuardOutOfRecovery_PunishOutcomes (Theory ×3) | KEEP-DOCUMENTED | - | no | `"Grab should beat Guard-out-of-recovery"` / `"Charged Stab should break P1's late guard"` | Grab and Stab rows: CLAUDE.md "heavies and grabs beat it [guard]". MIX: the "Slash" row only asserts `p1Guarded` (guard rose at some point in 90 f). That is a weak snapshot of S1 EndLag versus walk-in timing. Consider dropping that row. |
| 303 | MisspacedSlash_OnHeldBlock_GrabbableAt250msReaction (Theory ×3) | KEEP-DOCUMENTED | - | no | `Assert.True(grabbed, "P2 should shield-grab misspaced {move} on a 250 ms (15f) reaction")` | FrameData.cs ground-slash header: "misspaced shield hits stay grabbable on ~250 ms human reaction". Also `Assert.False(sawConnectedOnBlock)` is an invariant. Note: the gap (30 px) is hard-coded. |
| 404 | GroundSlash1_OnHeldBlock_ChainToS2_FrameTraps250msShieldGrab | SUSPECT-ASSUMED-DESIGN | medium | no | `Assert.True(p2HitDuringGrab && !grabbed, "S1->S2 should frame-trap a 250 ms (15f) shield-grab attempt")` | The RPS counterpart to the documented 250 ms rule ("S1->S2 frame-traps the grab") is not written anywhere. FrameData only says that S2's longer tail makes stopping at S2 cost more. The test depends on S2 startup versus Grab's 6f startup. |
| 444 | GuardBounce_GroundedBlock_HaltsForwardMomentum_LocksJumpBriefly_KeepsGrabbable | SUSPECT-PINNED-NUMBER | medium | no | `lockedFramesFromBlock >= 11`; `maxGapPostBlock - gapAtBlock <= 14f` | Guard recoil (`CombatState.BeginGuardRecoil`) is not documented in any doc. Only the code and this test describe it. MIX: "must NOT set Helpless / stun" follows from the documented shield-grab rule (FrameData 250 ms; Helpless blocks grab latching, CODEBASE_OVERVIEW:220), so it is legit. The 11f lock and 14 px pushback are pinned. Rewrite candidate: partial (keep the Helpless/stun/velocity-sign clauses, derive the lock from the recoil seconds). |
| 512 | GuardBounce_AirborneAttack_ReflectsByShieldAngle_AndLocksAirEscape | SUSPECT-ASSUMED-DESIGN | low | no | `velAtThaw.X < -20f && velAtThaw.Y < -20f`; `Assert.False(sawDashDuringRecoil)` | Shield-angle reflection and the air-escape lock exist only in code, added in the 0d31a44 checkpoint. The pure `ComputeGuardBounceDir` checks are a reasonable spec of that function. The sim half (an up-angled shield bounces the attacker up-back, and dash/DJ stay locked) is an undocumented design choice. |
| 590 | WhiffedGrab_PunishWindow_BeforeGuardComesUp | SUSPECT-PINNED-NUMBER | low | no | `Assert.True(vulnerableFrames >= 18, ...)` | 18 = `FrameData.GrabAction.EndLag` in frames, typed in by hand. Guard's 0.2 s MaxEntry (HIT_AIRLOCK_PLAN:99) is ignored. Rewrite candidate: yes (derive from FrameData.GrabAction Startup+LatchWindow+EndLag − guard MaxEntry). |
| 617 | WalkForwardSlash_VsPureBackWalk_RetreatCannotOutpaceApproach | SUSPECT-ASSUMED-DESIGN | medium | no | `Assert.True(hits >= 1, "At equal walk speed, back-walking alone should not escape S1 from 46px")` | A balance opinion ("retreat cannot outpace approach") that no doc states. It holds only because both share MaxWalkSpeed and 46 px sits inside S1 reach. |
| 643 | JumpCrossUp_AirWhipKick_BypassesFrontFacingGuardCone | SUSPECT-VACUOUS | medium | no | `Assert.True(dmg > 0.4f \|\| guardBroken, "Cross-up behind the ±60° guard cone should break guard / deal full damage")` | The guard cone is documented (COMBAT_AND_CONTENT_ROADMAP:91, 120° cone). But AirWhipKick is a heavy, and heavies break a held guard in-cone anyway (CLAUDE.md). So this cannot tell a cross-up from a front hit, and the cone claim is untested. It still checks that the kick fires after crossing over and connects. |
| 688 | FoamOverwrite_ErasesArmedSpikes_AtFractionOfSpikeMeterCost | SUSPECT-SNAPSHOT | high | no | `Assert.True(meterSpent < spikeCostTotal * 0.25f, "Foam currently erases spikes at a tiny fraction of spike cost")` | Pins what reads as a balance exploit, with the word "currently". No doc says foam should cheaply erase spikes. This may be an emergent-behaviour finding for the bug list rather than a requirement. |
| 724 | TwoTileStoneKerb_StopsLevelCrystalWaveCompletely | SUSPECT-SNAPSHOT | high | yes | `Assert.Equal(0f, dmg2, 3)` | A bot-scripted (`RampartCrystalWave`) matchup outcome over 220 f. No doc. Already red. |
| 779 | PlantChannel_AtSixTiles_VsWalkOrDashInterrupt (Theory ×2) | SUSPECT-SNAPSHOT | high | yes (useDash: False) | `if (!useDash) Assert.True(planted, "Plain walking (60 px/s) is too slow to stop a 0.6s channel from 6 tiles away")` | A balance observation at a hand-picked 6-tile gap and 6f reaction. The useDash=true row asserts nothing (VACUOUS: it can only fail by throwing). The useDash=false row is red. |
| 821 | RangedDirtBlock_BuriesOpposingSpitterImmediately | KEEP-DOCUMENTED | - | no | `Assert.True(spitter.Dormant, ...)` | CODEBASE_OVERVIEW:381 Burial: "Own cell becomes Solid → Dormant ... Blocks can be built over a plant". PLANT_SEEDS_PLAN:188. |
| 848 | ParryingSpitterShot_AbsorbsDamageAndArmsGuardRetaliate | KEEP-DOCUMENTED | - | no | `Assert.True(parriedAndCharged, "Parrying a Spitter shot currently arms GuardCharged ...")` | CODEBASE_OVERVIEW:220: "a hit inside the 7f perfect window is a parry that arms the counter" (general rule, any hit). PLANT_SEEDS_PLAN:102 (Spitter "forces guard"). The "currently" wording makes it borderline. The guard is raised by a 30 px distance trigger, which is a little timing-fragile. |
| 887 | SiegePod_OnStoneDirtPedestal_PiercesTwoTileWallAndHitsOpponent | KEEP-DOCUMENTED | - | no | `Assert.True(wallPierced, ...)`; `Assert.True(dmg2 >= 1.5f, ...)` | PLANT_SEEDS_PLAN §4.4: the lance gets through 3 stone cells and is heavy tier on bodies. MIX: `dmg2 >= 1.5` is a pinned body-damage number (rewrite: read the pod's body damage). The `p2Stunned` requirement was not found in the plan. |

### MTile.Tests/Sim/CombatGroundAdvantageTests.cs — class CombatGroundAdvantageTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 66 | GroundedVictim_TakesSameVelocityAsAirborne_AfterK3Removal | KEEP-DOCUMENTED | - | no | `Assert.InRange(gnd.vx, air.vx - 5f, air.vx + 5f)` | Decision recorded in Character/PlayerCharacter.cs:327 ("No grounded reduction (todo K3 removed 2026-11-13)"). It is relational (grounded == airborne). Note: todo.txt:54 still says "grounded knockback reduction is already in", and BACKLOG §5 (2026-11-05 pass) lists it as a live knob. That is doc drift, worth fixing. |
| 82 | FallGravityScale_SlowsTheDescentOnly | KEEP-DOCUMENTED | - | no | `Assert.InRange(fallVy, fullG * scale * 0.85f, fullG * scale * 1.15f)` | It reads `MovementConfig.Current.FallGravityScale`. Character/MAP.md:35 and BACKLOG §5 ("descent gravity 0.7") document descent-only scaling. |

### MTile.Tests/Sim/AttackRecoilTests.cs — class AttackRecoilTests — 18 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 36 | StoneCell_ContributesFullRecoil | KEEP-INVARIANT | - | no | `Assert.Equal(-1000f, recoil.X, 3)` | Legacy-mode recoil = −impulse × scale. Every number is a test input. |
| 58 | BreakableCell_BreakProtected_NoRecoil | KEEP-DOCUMENTED | - | no | `Assert.Equal(Vector2.Zero, recoil)` | HIT_FEEL_PLAN:193 `RecoilBreakProtected`. World/MAP.md:53. |
| 83 | BreakableCell_NotBreakProtected_StillContributesRecoil | KEEP-DOCUMENTED | - | no | `Assert.Equal(-1000f, recoil.X, 3)` | Control for the BreakProtected gate. |
| 105 | TwoStoneCells_RecoilSums | KEEP-INVARIANT | - | no | `Assert.Equal(-2000f, recoil.X, 3)` | Legacy per-cell accumulation, built from inputs only. Note: it is the deliberate contrast to collision mode's one-surface rule. |
| 131 | EmptyCells_DoNotContributeRecoil | KEEP-INVARIANT | - | no | `Assert.Equal(-1000f, recoil.X, 3)` | Empty cells give nothing to push off. |
| 157 | DefaultRecoilScale_NoRecoilAccumulated | KEEP-INVARIANT | - | no | `Assert.Equal(Vector2.Zero, combat.PeekRecoil(4))` | The opt-in default. |
| 180 | RecoilTally_ClearedBetweenApplies | KEEP-INVARIANT | - | no | `Assert.Equal(Vector2.Zero, combat.PeekRecoil(5))` | One-frame inbox semantics. |
| 216 | CollisionMode_MaxRecoilSpeed_CapsTheBounce | KEEP-DOCUMENTED | - | no | `Assert.Equal(-200f, ...X, 2)` | The cap is a test input. HIT_MOMENTUM_PLAN:151-153 (`Hitbox.MaxRecoilSpeed`). |
| 237 | LegacyMode_MaxRecoilSpeed_CapsTheSummedTally | KEEP-DOCUMENTED | - | no | `Assert.Equal(-1500f, ...X, 2)` | Same doc. The cap applies to the tally. |
| 259 | MaxRecoilSpeed_ZeroMeansUncapped | SUSPECT-PINNED-NUMBER | medium | no | `Assert.Equal(-340f, combat.PeekRecoil(23).X, 2)` | The claim (0 = uncapped) is legit. The −340 depends on Stone `Restitution = 0.70f` (World/MaterialStrengths.cs:113, also `configs/material_strengths.json`). Rewrite candidate: yes (compute −(1+e)·400·0.5 from `MaterialStrengths`). |
| 279 | CollisionMode_StoneCell_ReflectsApproachSpeed | SUSPECT-PINNED-NUMBER | medium | no | `Assert.Equal(-340f, combat.PeekRecoil(11).X, 2)` | The formula is legit; stone restitution is hard-coded. Rewrite candidate: yes. |
| 299 | CollisionMode_TwoStoneCells_OneSurfaceOneBounce | SUSPECT-PINNED-NUMBER | low | no | `Assert.Equal(-340f, ..., 2); // same as one cell` | The main claim is an invariant (one surface, one bounce). Asserting it as −340 ties it to restitution. Rewrite candidate: yes (compare against the single-cell result). |
| 319 | CollisionMode_MultiFrameOverlap_BouncesOncePerAttack | KEEP-INVARIANT | - | no | `Assert.Equal(Vector2.Zero, combat.PeekRecoil(14))` | Bounces once per attack (World/MAP.md:53, the tile-pogo latch). The frame-1 −340 check is incidental and carries the same restitution pin. |
| 343 | CollisionMode_BrokenCell_BreakProtected_NoRecoil | KEEP-DOCUMENTED | - | no | `Assert.Equal(Vector2.Zero, ...)` | BreakProtected gate in collision mode. |
| 370 | StabIntoStoneWall_PlayerPogosBackward | KEEP-DOCUMENTED | - | no | `minVxObserved < 0f` | HIT_MOMENTUM_PLAN:71/165 (stab tile pogo). Written to survive retuning (sign only). |
| 432 | StabIntoSandWall_NoBackwardPogo | KEEP-DOCUMENTED | - | no | `minVxObserved > -20f` | BreakProtected: the stab ploughs through soft terrain. The −20 tolerance is explained. |
| 501 | HeldHitId_SurvivesFramesWithoutBroadcast (Theory ×2) | KEEP-REGRESSION | - | no | `Assert.Equal(expectedHits, dummy.Hits)` | Commit 9c569e8 "Stab: no re-hit after hitstop". The comment describes the bug. |
| 530 | HeldHitId_ExpiresAfterOneApply | KEEP-INVARIANT | - | no | `(combat.CaptureDedupe()?.Count ?? 0) == 0` | The hold lasts one Apply, so a real end-of-attack prune still happens. |
| 557 | DownStabOntoPlayer_HitsOnce_RiseCapped | KEEP-REGRESSION | - | no | `Assert.Equal(1, hits); Assert.True(minVy >= -300.5f, ...)` | Commit 9c569e8 ("cap the recoil rise at 300"). MIX: −300.5 hard-codes `StabAction.MaxRecoilRiseSpeed`. Rewrite: read the constant. |

### MTile.Tests/CommitmentRecoveryStampTests.cs — class CommitmentRecoveryStampTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 10 | ShorterStamp_KeepsThePendingTail | KEEP-DOCUMENTED | - | no | `Assert.Equal(136, c.RecoveryExpireFrame)` | Max-merge of recovery stamps: HIT_AIRLOCK_PLAN:56 ("max-merge"), commit 9f7b8a0 "recovery keeps the later expiry". The numbers are inputs. |
| 20 | LongerStamp_Extends | KEEP-DOCUMENTED | - | no | `Assert.Equal(140, c.RecoveryExpireFrame)` | Same. |
| 29 | ClearedRecovery_StampsFresh | KEEP-DOCUMENTED | - | no | `Assert.Equal(120, c.RecoveryExpireFrame)` | Same. Combo-step Enter clears it. |

### MTile.Tests/Sim/CommitmentSpectrumTests.cs — class CommitmentSpectrumTests — 2 methods

The header cites "COMBAT_FEEL_PLAN Phase 3", but no such file exists in Plans/. BACKLOG §5 table (line ~152) lists both as "seen red on 87ef309, cause not investigated". They are not in the current reds_before.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 81 | HitConnects_ConfirmLatches_AndChains | KEEP-INVARIANT | - | no | `Assert.True(sawConnected, "AttackConnected should latch when the slash lands.")` | Hit-confirm machinery: a landed hit (HP lost) latches AttackConnected, and the combo chain fires. |
| 92 | Whiff_NoConfirm_ButStillChains | SUSPECT-ASSUMED-DESIGN | medium | no | `Assert.True(sawS2, "Chaining is ungated right now — a whiffed S1 still chains into S2.")` | "right now" marks this as a judgment call. The cited plan is missing. FrameData only says that hit/block/whiff share one EndLag rhythm. MIX: `Assert.False(sawConnected)` on a whiff is an invariant worth keeping. Rewrite candidate: drop the sawS2 clause. |

### MTile.Tests/Sim/DownAirSlashTests.cs — class DownAirSlashTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 104 | AirClickBelow_SelectsDownAirSlash | KEEP-DOCUMENTED | - | no | `Assert.True(sawDownAir, ...)` | Character/Action/MAP.md:32 "air click within 30 deg of straight down". |
| 122 | AirClickSideways_StillSelectsOrdinaryAirSlash | KEEP-DOCUMENTED | - | no | `Assert.True(sawAirSlash1, ...)` | Other half of the routing gate. |
| 142 | DownAirOntoEntity_PogosAttackerUpward | SUSPECT-PINNED-NUMBER | medium | no | `minVy <= -140f`; `minVy >= -300f` | The purpose is legit (a connect turns a dive into a bounce, HIT_MOMENTUM_PLAN:153 "both ends to a jump's worth (280)"). The band is hard-coded and already stale: the comment says [140, 270], the code has `PogoSpeed = 200`, `PogoMaxSpeed = 280` (SlashActions.cs:884-885). Rewrite candidate: yes (expose the constants, or assert vy < 0 plus vy ≥ −jump speed). |
| 173 | DownAirWhiff_NoPogo | KEEP-INVARIANT | - | no | `minVy > -1f` | Control: a whiff into open air never bounces. |
| 269 | DiveSpeed_ScalesKnockback_ButDoesNotDominateIt | KEEP-REGRESSION | - | no | `dive > hover * 1.05f`; `dive < hover * 1.65f` | Commit 88ee785 "fall speed stops dominating the knockback". Ratio form by design. The 1.65 ceiling is a reasoned magic number (explained in the comment). |

### MTile.Tests/Sim/BurstPogoTests.cs — class BurstPogoTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 60 | DownAimedAirBurst_OntoEntity_Pogos | SUSPECT-PINNED-NUMBER | medium | no | `minVy <= -45f`; `minVy >= -80f` | Hard-codes 0.25 × the down-air band. The comment's "50–70" was computed from the old 200/280 → actual 50–70 still bracketed. The behaviour (the burst shares `ApplyEntityPogo`, Character/Action/MAP.md:32) is documented. Rewrite candidate: yes (derive from the pogo constants × burst scale, or assert sign only). |
| 73 | SideAimedAirBurst_DoesNotPogo | KEEP-INVARIANT | - | no | `minVy > -100f` | Control: no recoil outside the wedge. The threshold is loose. |

### MTile.Tests/Sim/BurstChargeTests.cs — class BurstChargeTests — 4 methods

Single commit a09468e "Burst scales with charge and fires from a held charge (todo #3; user's work)".

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 58 | Burst_FiresAnywhereInTheCharge (Theory ×4) | KEEP-REGRESSION | - | no | `Run(chargeFrames).burst` | The header names the bug (the PressEdge 20-frame lookback made long charges unburstable). |
| 62 | ChargedBurst_ThrowsHarderThanATap | KEEP-DOCUMENTED | - | no | `full > tap * 1.4f` | Commit a09468e plus header ("charge fraction scales its knockback"). The 1.4× ratio is an unexplained magic number, but relational. |
| 77 | Burst_HitsABodyRightInFront (Theory ×4) | KEEP-REGRESSION | - | no | `victimVx > 50f` | Point-blank coverage by the near box. A missed touching body would be a bug. Expressed relative to R. |
| 83 | ChargedBurst_ReachesFurther | SUSPECT-PINNED-NUMBER | low | no | `Run(3, 5R).victimVx < 1f` and `Run(62, 5R).victimVx > 50f` | The claim (charge scales reach) is documented in the commit. The 5R probe gap is hand-picked between the two rims, so a reach retune breaks it. Rewrite candidate: yes (place the victim between the computed tap and full-charge rims). User-authored, so the owner should decide. |

### MTile.Tests/Sim/AirHammerTests.cs — class AirHammerTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 67 | AirDownSwipe_SelectsHammer_NotStab | KEEP-DOCUMENTED | - | no | `Assert.True(hammer, ...)` | Character/Action/MAP.md:35/65 (swipe within 30° of down → AirHammer). |
| 75 | AirSidewaysSwipe_StillStabs | KEEP-DOCUMENTED | - | no | `Assert.True(stab, ...)` | Same routing rule. |
| 83 | GroundedDownSwipe_StillStabs | KEEP-DOCUMENTED | - | no | `Assert.False(hammer, "The hammer is air-only.")` | Same. |
| 153 | SweetSpot_DoublesDamage_WithoutStacking_AndLaunchesHarder | KEEP-DOCUMENTED | - | no | `Assert.Equal(0.8f * charge, outer.hpLost, 3)`; `core.launch > 2f * outer.launch` | CODEBASE_OVERVIEW:220 "sweet spots (... hammer 1.6)". The charge multipliers come from RecoveryAction. MIX: 0.8 is typed in by hand (rewrite: read the hammer's body damage). "Without stacking" is a real invariant (shared HitId). |

### MTile.Tests/Sim/AirWhipKickTests.cs — class AirWhipKickTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 62 | BackwardAirSwipe_FiresKick_AndFlipsFacing | KEEP-DOCUMENTED | - | no | `Assert.Equal(-o.FacingBefore, o.FacingInKick)` | Character/Action/MAP.md:34/92 (air backward swipe; AirWhipKick flips Facing in Enter). |
| 72 | ForwardAirSwipe_StillStabs | KEEP-DOCUMENTED | - | no | `Assert.True(o.Stab)` | Same routing. |
| 137 | TipSweetSpot_DoublesDamage_WithoutStacking_AndLaunchesHarder | KEEP-DOCUMENTED | - | yes | `Assert.Equal(0.6f * charge, line.hpLost, 3)`; `tip.launch > 2f * line.launch` | CODEBASE_OVERVIEW:220 (kick sweet spot 1.2). Commit f7ff8a7 "tip sweet spot, 2x damage and 3x launch". MIX: 0.6 is typed in by hand, and the hurtbox geometry (3.7R / 1.8R, hip 0.83R) is pinned to the current line length. That geometry is the most likely cause of the red. Rewrite: read the line length and sweet-spot fraction from AirWhipKick. |
| 160 | SteepBackwardSwipe_IsClampedToTheAimCone | SUSPECT-PINNED-NUMBER | low | no | `Assert.InRange(angle, 0.3f, 0.45f)` | The ±25° cone (0.436 rad) appears only in the test header comment, and the range is hand-built around it. Rewrite candidate: yes (read the cone constant and assert angle ≈ cone). |

### MTile.Tests/Sim/RecoveryTransitionTests.cs — class RecoveryTransitionTests — 7 methods

Plans/HIT_AIRLOCK_PLAN.md:4-5 names this class as the pin for the airlock transition design, so the scenarios are documented. Their frame windows are typed in by hand rather than taken from FrameData.StabAction (Total 36, EndLag 24, Evict 6).

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 76 | GuardDuringStabWindup_EvictsThroughRecovery_WithinAFewFrames | SUSPECT-PINNED-NUMBER | low | no | `stabFrames <= 6`; `guardFirst - stabFirst <= 10` | The scenario is documented (HIT_AIRLOCK_PLAN, cheap wind-up evict). The 6/10 bounds are handwritten versions of Evict (6f) + Startup. Rewrite candidate: yes (derive from FrameData.StabAction.Evict/Startup). |
| 107 | GuardDuringStabStrike_EvictsAtFullTailPrice | SUSPECT-PINNED-NUMBER | medium | no | `stabFrames >= 12 && stabFrames <= 20`; `Δ >= 20 && Δ <= 35` | Documented intent (full tail price, Passive 40 > Active 30). The windows are hard-coded around EndLag 24 and the 0.2 s guard entry. Rewrite candidate: yes. |
| 137 | PressHeldThroughRecovery_ChargesAtIndexZero_AndFiresOnRelease | KEEP-DOCUMENTED | - | no | `names[f] is "GroundSlash1" or "RecoveryAction"`; `stabFirst - releaseFrame <= 2` | HIT_AIRLOCK scenario 3. releaseFrame 73 is derived from the script. Note: the 52f hold implicitly assumes the S1 tail ends before f69. |
| 167 | MashedClickDuringStabStrike_DoesNotEvict | SUSPECT-PINNED-NUMBER | medium | no | `stabFrames >= 34`; `slashFirst - stabFirst >= 55` | Documented intent (mash loses the priority race, CLAUDE.md Passive-vs-Active). 34 and 55 are hand-copied from Stab Total 36 / Total+EndLag 60. Rewrite candidate: yes. |
| 199 | ChargeFraction_RampsSpikesAndSettles | KEEP-DOCUMENTED | - | no | `Assert.Equal(RecoveryAction.SettleFraction, RecoveryAction.ChargeFraction(10f))` | Reads every constant from RecoveryAction. Commit 7ef57b2 "ramp 1s, spike 0.1s, settle at 0.6". |
| 222 | OverheldCharge_KeepsReadyPosture_AndStillFiresStabOnRelease | KEEP-REGRESSION | - | no | `names[f] == "RecoveryAction"` across the hold | The comment names the removed 1 s MaxChargeHold bug. Note: the comment says "2.5s at 30fps" but the test runs at 60 (1.25 s, still past ramp+sweet). |
| 248 | GroundedCharge_StaysPlanted_NoStateFlicker | KEEP-REGRESSION | - | no | `Assert.True(p.IsGrounded, ...)`; `maxRise < 1f` | The comment names the bug (the 0.3× gravity dip on the ground caused Standing↔Falling flicker). |
| 277 | DoubleJump_DisruptsCharge_HeldButtonDoesNotRelatch | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.NotEqual(nameof(RecoveryAction), p.CurrentActionName)` for 20 f after the DJ | "A new charge needs a new press" is not written in any doc. GAMEPLAY_VISUAL_POLISH:88 only implies a double jump interrupts the charge. It is plausibly intended (added with 8aedc7d), so confidence is low. |

### MTile.Tests/Sim/GroundedForActionsTests.cs — class GroundedForActionsTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 13 | SlashDuringVault_IsAGroundSlash | KEEP-REGRESSION | - | no | `Assert.Equal(nameof(GroundSlash1), action)` | The comment says "A slash mid-vault used to come out as AirSlash1". Commit 8aedc7d. Character/MAP.md (`GroundedForActions`). |
| 49 | SameFrameDownAndClick_FiresCrouchSlash | KEEP-REGRESSION | - | no | `Assert.Equal(nameof(CrouchSlash), p.CurrentActionName)` | Pins the stale-`PreviousState(0)` read bug ("must read CurrentMovement"). |
| 75 | ReleasingDownOnClickFrame_FiresGroundSlashNotCrouchSlash | KEEP-REGRESSION | - | no | `Assert.Equal(nameof(GroundSlash1), ...)` | Mirror of the same stale-state bug. |
| 100 | SlashAtStepLip_WhereLegsHoldStanding_FiresGroundAndCrouchSlash_EvenAimingDown | KEEP-REGRESSION | - | no | `Assert.Equal(nameof(CrouchSlash), ...)` | Lip case where the inset ground strip misses but ctx.Legs holds Standing. The 55-frame recovery wait is incidental. |
| 140 | HoldingDownWhileLandingAndClicking_FiresCrouchSlashImmediately | KEEP-REGRESSION | - | no | `Assert.Equal(nameof(CrouchSlash), ...)` | Landing-frame variant of the same consistency rule. |
| 164 | SlashDuringJumpTakeoff_IsAirSlashNotGroundSlash | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.Equal(nameof(AirSlash1), p.CurrentActionName)` | No bug is cited. Whether a click released on the takeoff frame should be a ground or an air slash is a design call. It is the converse of the vault rule, and no doc states the takeoff half. |

