# Red baseline: every currently-red test, triaged (2026-12-18)

Base: branch `bug-sweep` at `806e83d`. Two `scripts/test-group.py full` runs (Zzz* and
`BuriedInIntactTiles` excluded, as `full` does), each ~22 min under a heavily loaded machine.
The test host runs **code-default tuning**; code defaults now equal `configs/movement_config.json`
except `ParkourEnabled` (C# true, JSON false), so every Parkour-dependent fixture exercises a path
players do not hit.

| Run | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| 1 | 3012 | 151 | 14 | 3177 |
| 2 | 3011 | 152 | 14 | 3177 |

Of run 1's 151 reds, **28 are the sweep's own repros** (namespace `MTile.Tests.Sweep`, catalogued
in the other `*_FINDINGS.md`) and are excluded here. That leaves **123 red rows** (xUnit theory
rows counted separately) and **14 skipped**. Run 2 added exactly one red, a flaky test (below).
No test was green in run 2 and red in run 1.

Method: every red row was checked by name against BACKLOG §5 and against the repo's other red
lists: `Plans/TODO_CAMPAIGN_full_reds.txt` (the full-suite red list of 2026-11-03, written after
TODO_CAMPAIGN #9's 25% slowdown, about which `Plans/TODO_CAMPAIGN.md:29` records the owner's
"let speed-calibrated tests go red for now") and `Plans/MOVEMENT_RESOURCE_MODEL.md:1018-1037`.
**76 of the 123 rows are on the 2026-11-03 list**; 47 turned red after it. The rows not named in
BACKLOG were traced from code and `git log -S/-L` diffs (no old commits checked out), in four
parallel triage passes (movement, combat/terrain, bot, animation), plus single-class re-runs.

Note on the `sweep` test group: its term `Sweep` also matches `JumpExitSweepTests`,
`MantleVaultArcSweepTests` and `OneBlockTriggerSweepTests`, so `test-group.py sweep` runs three
pre-existing classes too. Filter on namespace `MTile.Tests.Sweep.` to isolate the sweep's repros.

## Totals by verdict

| Verdict | Rows | Meaning |
|---|---|---|
| LISTED | 59 | Named red in BACKLOG §5 (some with a changed symptom, noted) |
| HELD | 17 | Not in BACKLOG, but deliberately left red per a repo doc (mostly TODO_CAMPAIGN #9 "let speed-calibrated tests go red"; on the 2026-11-03 red list) |
| STALE-TEST | 34 | The game follows current code/docs; the test pins an old number, tile size, removed mechanism, or a bot calibration (33, +1 marked weak) |
| STALE-TEST + UNCLEAR | 1 | `PerfectChargeStab`: the pinned 15 is stale, but the observed 0 needs a trace |
| UNCLEAR | 8 | What would decide each is in the row |
| REAL-BUG | 4 rows | 3 findings: RB-1, RB-2, RB-3 |
| (skipped) | 14 | All carry a `Skip` reason; 11 are in BACKLOG's skipped table, 3 are self-documented in code |

Commits behind most of the post-11-03 reds:
- **`0d31a44` (2026-12-16 checkpoint)** aligned code defaults to the shipped JSON
  (`FoldHoverOffset` 14.8 to 13.0, `FoldLegForce` 6000 to 2500: standing rest 22.0 to 20.2 px above
  the floor), made `GrabAutoThrowOnBreakout` default true, and retuned combat
  (`SweetKnockbackMult` 3 to 1.5, `StickCatchHitstop` 0). Its own message says "30 combat/simcore
  tests are red at this point". Stale rows: ClodGrab x4, HardenedBlock x2, AirWhipKick tip,
  JumpExitSweep LedgeGrab/LedgePull, DeliberateClimb RunningIn_WithUpHeld, StandingJitter, ExitCrouch.
- **`f97395e` (clod peel retune)**: BlockOwnership, BlockPeel.Painting, and the two block-throw bot classes.
- **`6ec7a6f` (`FindSafeRespawn` on every respawn)**: RB-1 and CoopMode.
- **`96d7211` (TODO_CAMPAIGN #9 slowdown)** and **`02f7708` (2026-10-19 slowdown)**: most HELD rows.
- **`59ddb62` (tile size 16 to 11)**: BACKLOG clusters B and C.

## Every red test

`[11-03 list]` = also on `Plans/TODO_CAMPAIGN_full_reds.txt`. "Turned red by" is the commit the
evidence points at; `?` = not found cheaply.

| # | Test | Group | Verdict | Evidence | Turned red by | Finding |
|---|---|---|---|---|---|---|
| 1 | `AnimSceneOverlayTests.Bake_AndCheck_IgnoreOverlays` | animation | REAL-BUG | Fixture is biped stepup, which has no contact spans (data vs code). On the 11-03 list [11-03 list] | d196b65 | RB-3 |
| 2 | `AnimStepUpSceneTests.ShippedStepUp_HasMotionIntent_KeepsStanceFeetFixed_AndClearsItsSteps(rig: "biped")` | animation | REAL-BUG | Biped stepup.json has 0 contact spans; the rabbit copy has them and its row passes. On the 11-03 list [11-03 list] | d196b65 | RB-3 |
| 3 | `MantleVaultArcSweepTests.EveryClimbThatFires_DeliversOnTopStraightIntoStanding(dt: 0.0166666675)` | movement | REAL-BUG | ArcJump (2-tile, gap 25) hits the 0.5 s MaxLipManeuverTime; Parkour hands to Falling | 0d31a44 (probable) | RB-2 |
| 4 | `TutorialDuelTests.StageAddedSecondPlayerRespawnsAtItsSpawn` | combat | REAL-BUG | P2 respawns at (0,-10.7) instead of SecondSpawn (1237.5,464) | 6ec7a6f | RB-1 |
| 5 | `BotManeuverAvalancheCrushTests.WallPocket_CrushesP1(roofRow: 3, gapPx: 11, tiles: 6)` | movement,terrain,bot | UNCLEAR | New third red: fails only on DamageToP2==0; the bot took 0.0957 from its own wave (TerrainCarried→Stunned into the roof). Decide with a per-frame damage-source trace | ? |  |
| 6 | `BotManeuverBarrierTests.Enclose_AfkTarget_IsWalledInAndSpiked` | bot | UNCLEAR | Only the far flank builds; blocks appear at (18,5)/(18,6) inside AFK P1 though the cursor row was 4; P1 is shoved out. Decide with a per-frame CellWalk/TryRequestTile trace | ? | near FZ-7 |
| 7 | `BotManeuverRouteTests.Climb_UpAFace(c0: 25, c1: 25, h: 15)` | bot | UNCLEAR | 1-wide 15-high column climb fails twice in RunningJumpState; cliff variant passes; wall-state code changed in 0d31a44/3d18d51/d44f8aa/27c5260. Decide with a wall-jump trace | ? |  |
| 8 | `CombatNeutralInteractionTests.TwoTileStoneKerb_StopsLevelCrystalWaveCompletely` | combat | UNCLEAR | Audit: SUSPECT-SNAPSHOT. kerbBuilt is set after 3 scripted frames whether or not a tile was placed; check the kerb cells are solid. DUELIST_LEAGUE.md:81 recorded the kerb stopping the wave | ? |  |
| 9 | `SlashComboPresentationTests.RuntimeAnimatorMakesAlternatingCuts_AndEndsWithoutAttachment(facing: -1)` | combat,animation | UNCLEAR | Rabbit groundslash re-authored (c08c0d5): fast cut keyed at progress 0.25–0.42, before the hitbox opens (f5); inside the active window the knife turns ~0.25 rad < 0.5. Presentation call. Both facings are on the 11-03 list, so not new [11-03 list] | pre-11-03, worsened c08c0d5 |  |
| 10 | `SlashComboPresentationTests.RuntimeAnimatorMakesAlternatingCuts_AndEndsWithoutAttachment(facing: 1)` | combat,animation | UNCLEAR | Rabbit groundslash re-authored (c08c0d5): fast cut keyed at progress 0.25–0.42, before the hitbox opens (f5); inside the active window the knife turns ~0.25 rad < 0.5. Presentation call. Both facings are on the 11-03 list, so not new [11-03 list] | pre-11-03, worsened c08c0d5 |  |
| 11 | `TerrainLeafAlphaTests.LeavesPng_IsRgbaWithAiryOpeningsAndTranslucentClumps` | terrain | UNCLEAR | leaves.png replaced by new art (7.8% openings vs test 15–45%, plan TODO_GROUP_D_PLAN.md:328 asks 25–30%); scripts/gen-tile-textures.py still generates the old 30% art, so the PNG cannot be rebuilt from the repo | 27c5260 |  |
| 12 | `TutorialDuelTests.ScaleAboveOneStartsFewerAttacks` | combat | UNCLEAR | One seed, 1200 f: stock 8 starts vs slowed 12; Starts counts aborted starts. Decide with multi-seed, completed-vs-aborted counts | ? (Net/Bot reworked in 0d31a44) |  |
| 13 | `CombatHitFeelOverhaulTests.PerfectChargeStab_SetsLastHitWasSweet_And15FrameSymmetricHitstop` | combat | STALE-TEST + UNCLEAR | Expected 15 is stale (HeavyActions.cs:80 StickCatchHitstop=0 "experiment 2026-12-10" → 5 f by code). Observed 0 with LastHitStop 0: sticky release never registered; COMBAT_TEST_AUDIT flags the hand-coded 62 f hold. Decide with a per-frame StuckHitId trace | 0d31a44 | CC "not covered" |
| 14 | `AirWhipKickTests.TipSweetSpot_DoublesDamage_WithoutStacking_AndLaunchesHarder` | combat | STALE-TEST | HeavyActions.cs:589 SweetKnockbackMult = 1.5 "was 3 (2026-12-15)": deliberate; ratio 1.3 vs pinned >2; damage asserts pass | 0d31a44 |  |
| 15 | `AnimGaitTimingTests.CycleDistance_FromContactLabels_IsPlausible(rig: "biped", clipName: "walk")` | animation | STALE-TEST | Baked body_path 19.80 px vs label sweeps 19.39 px compared as rounded integers (straddle 19.5); sibling Bake test accepts 5%. On the 11-03 list [11-03 list] | 10fa416 |  |
| 16 | `AttachmentTests.ActualRabbitSlashes_UseSameClockAsSkeleton_AndVanishOnInterruption` | animation | STALE-TEST | Pins 9 rabbit "Slash" clips; dashslash.json added → 10. On the 11-03 list [11-03 list] | 4e34142 |  |
| 17 | `AttachmentTests.ActualRabbitStabs_GenerateTheLanceAcrossTheAuthoredPhases` | animation | STALE-TEST | airspinstab.json deleted, re-authored airwhipkick.json has no Attachments; "lance" no longer exists anywhere. On the 11-03 list [11-03 list] | 4e34142 |  |
| 18 | `BlockOwnershipTests.Grab_OwnFreshWall_BreaksOutSooner` | combat,terrain | STALE-TEST | Unowned 2x3 stone baseline no longer breaks out in 80 f after the peel retune (SpringMax 60→16.2, Coeff 4→1.85, GlueFloor 0.15→0.66); the own-wall half still breaks at f30 | f97395e |  |
| 19 | `BlockPeelTests.Painting_CapsGroupAtCapacity` | terrain | STALE-TEST | 16 px-grid cursor y=76 is below DeepGround rows 3-5; in air the spring stretch (~80 px) exceeds the new ~68 px snap → group snaps at 8 | f97395e | EM-2 |
| 20 | `BotDifficultyLadderTests.Novice_OnIsland_StaysOnStageFightsAndRecoversWithoutSuiciding` | bot | STALE-TEST | Judgement threshold: dealt 0.75 vs ≥0.8, 0 void deaths; IslandStage is code-generated (no FZ-6). Arrived red in 0d31a44 | 0d31a44 |  |
| 21 | `BotManeuverAntiAirStabTests.AntiAirStab_HitsOpponent_FallingStraightDown` | bot | STALE-TEST | Bot timing: releases the stab at f17 with P1 still ~88 px above | ? |  |
| 22 | `BotManeuverBrainTests.FullBrain_BeatsUpAnAfkTarget` | bot | STALE-TEST | Judgement pin: first hit at 329 vs <240; damage and maneuver mix asserts pass | ? |  |
| 23 | `BotManeuverCrystalWaveTests.WallUp_SeesCrystalWave_WallsUp_AndIsNotHit` | bot | STALE-TEST | Bot builds the wall and the wave stops; SpikeGuard (Net/Bot/SpikeGuard.cs:124-131) then carves its own wall and walks into the crystals | ? |  |
| 24 | `BotManeuverGrabTests.BlockThrowManeuver_PeelsAndFlingsClod_AtTarget` | combat,terrain,bot | STALE-TEST | Same as RangerBlockThrow (probe: group 4, strain 0.65 at 48 px, no ball) | f97395e | EM-1 |
| 25 | `BotManeuverMovementTests.Dash_ClosesGap_AndDashSlashes` | bot | STALE-TEST | Dash covers ~42 px (DashState cut to 220 px/s, 0.17 s); DashManeuver assumes 360 px/s / 86 px. On the 11-03 list [11-03 list] | f87b350 / #9 |  |
| 26 | `BotManeuverRangerBlockThrowTests.Throw_HitsStandingOpponent_AtRange(gap: 120)` | terrain,bot | STALE-TEST | Peel retune: a single paint admits 4 stone cells (glue ≈15.8); the bot's 48 px pull (~9.6) can never break it out | f97395e | EM-1 |
| 27 | `BotManeuverRangerBlockThrowTests.Throw_HitsStandingOpponent_AtRange(gap: 180)` | terrain,bot | STALE-TEST | Peel retune: a single paint admits 4 stone cells (glue ≈15.8); the bot's 48 px pull (~9.6) can never break it out | f97395e | EM-1 |
| 28 | `BotManeuverRangerBlockThrowTests.Throw_HitsStandingOpponent_AtRange(gap: 250)` | terrain,bot | STALE-TEST | Peel retune: a single paint admits 4 stone cells (glue ≈15.8); the bot's 48 px pull (~9.6) can never break it out | f97395e | EM-1 |
| 29 | `BotManeuverStabTests.AirHammer_Slams_TargetBelow` | combat,bot | STALE-TEST | Maneuver holds Space only while grounded → ~8 px hop, hammer starts ~24 px above P1 and whiffs; also asserts ≥1.0 body damage vs heavies 0.6–0.9 (CLAUDE.md) | ? (1102c77 suspected) |  |
| 30 | `BotManeuverStabTests.AirWhipKick_CrossUp_KicksBackward` | combat,bot | STALE-TEST | BACKLOG says green 2026-11-05; red again (also on 11-03 list, so the BACKLOG record is wrong). Maneuver presses Space only while grounded → 1-frame tap ≈8 px hop, never crosses [11-03 list] | ? (jump channel 1102c77 suspected) |  |
| 31 | `ClodGrabTests.HeldClod_FollowsCursorUpAndDown` | combat | STALE-TEST | 0d31a44 made GrabAutoThrowOnBreakout default true (MovementConfig.cs:523, JSON:126): clod is thrown at break-out, never held. BlockPeelTests pins it false, ClodGrabTests does not | 0d31a44 | EM-1 |
| 32 | `ClodGrabTests.HeldClod_PressedIntoTerrain_DoesNotBurst` | combat,terrain | STALE-TEST | 0d31a44 made GrabAutoThrowOnBreakout default true (MovementConfig.cs:523, JSON:126): clod is thrown at break-out, never held. BlockPeelTests pins it false, ClodGrabTests does not | 0d31a44 | EM-1 |
| 33 | `ClodGrabTests.HeldClod_TouchingEnemy_BurstsAndDamages` | combat | STALE-TEST | 0d31a44 made GrabAutoThrowOnBreakout default true (MovementConfig.cs:523, JSON:126): clod is thrown at break-out, never held. BlockPeelTests pins it false, ClodGrabTests does not | 0d31a44 | EM-1 |
| 34 | `ClodGrabTests.ThrownClod_StillBurstsOnTerrain` | combat,terrain | STALE-TEST | 0d31a44 made GrabAutoThrowOnBreakout default true (MovementConfig.cs:523, JSON:126): clod is thrown at break-out, never held. BlockPeelTests pins it false, ClodGrabTests does not | 0d31a44 | EM-1 |
| 35 | `CoopModeTests.Coop_DeadSecondaryRespawnsAtRespawnPoint_AndCountsADeath` | simcore | STALE-TEST | Fixture spawns at y=38 inside the floor (top 33 at TS 11). Since 6ec7a6f only the respawned P2 is lifted (FindSafeRespawn) while the primary stays at its raw embedded spawn (FZ-1 path), so the relative premise breaks | 6ec7a6f | FZ-1 |
| 36 | `DeliberateClimbTests.RunningIn_WithUpHeld_ArcJumpsTheStep` | movement | STALE-TEST | ArcJump fires and lands on top (y=46.0 = 66−20.2); OnTop assumes a 2R = 24 rest. Rest dropped 22.0→20.2 when 0d31a44 aligned FoldHoverOffset 14.8→13.0, FoldLegForce 6000→2500 | 0d31a44 |  |
| 37 | `HardenedBlockTests.HardenedNeighbor_DoesNotProtectAdjacentStone` | terrain | STALE-TEST | Same auto-throw default; HardenedBlockTests.WithPeel (:81-87) does not pin it. LegacyDragRip: clod launched and redeposits ~3 cells (medium confidence) | 0d31a44 | EM-1 |
| 38 | `HardenedBlockTests.LegacyDragRip_SkipsHardenedRock` | terrain | STALE-TEST | Same auto-throw default; HardenedBlockTests.WithPeel (:81-87) does not pin it. LegacyDragRip: clod launched and redeposits ~3 cells (medium confidence) | 0d31a44 | EM-1 |
| 39 | `JumpExitSweepTests.JumpPress_OutOfState_LaunchesPromptly(name: "LedgeGrab")` | combat,movement | STALE-TEST | 44 px lip at y=132 is 0.8 px outside LipRange(Grab)=(head−11, head] (MovementLadder.cs:85-88) at the new 20.2 rest; ladder says ">43.2 px: nothing from the ground" (:30) | 0d31a44 |  |
| 40 | `JumpExitSweepTests.JumpPress_OutOfState_LaunchesPromptly(name: "LedgePull")` | movement | STALE-TEST | Same fixture as LedgeGrab: never grabs | 0d31a44 |  |
| 41 | `LatticePathPlannerTests.SeedVelocity_FixesInitialDirection` | corrector | STALE-TEST | FoldRiseCost 16→120/px (MovementConfig.cs:285) prices the forced seed run (~516) past the prune bound (392); feature off by default (LatticeSeedRunPx=0) | 4e34142 |  |
| 42 | `SimulationTests.ExitCrouch_ThenVault_DoesNotStick` | simcore | STALE-TEST | Not stuck: on the step walking at 60 px/s, ends x=140.2; "corner X=144" is a 16 px-grid number. Trace shows the RB-2 Mantle→Falling hand-off | 0d31a44 (probable) | RB-2 |
| 43 | `StandingJitterTests.StackedSproutChain_GrowsUpUnderStandingPlayer_NoYJitter` | movement,terrain | STALE-TEST | Window written for SproutLifetime 0.1 at 1/30; chain now lifts at ~157 px/s and the body is still airborne at f44. Listed newly red in MOVEMENT_RESOURCE_MODEL.md:1037 | 2026-11-10..24 refactor |  |
| 44 | `StandingJitterTests.StandingPlayer_NoSprouts_BodyYIsFlat` | movement,terrain | STALE-TEST | Spawns at the old 22.39 rest and sinks 2.2 px to 20.2 (τ≈6 f); Δy 0.052 at f11 vs 0.05 | 0d31a44 |  |
| 45 | `TumbleTechTests.Launch_IntoWall_TechsOffIt_OnlyWithABufferedJump(jump: True)` | movement | STALE-TEST | Tech removed on purpose: commit 6279b21 says "Red by design: TumbleTechTests (2)"; ReactionStates.cs "No tech (removed 2026-11-13)" | 6279b21 |  |
| 46 | `TumbleTechTests.Tumble_JumpNearGround_TechsWithInvulnBounce` | movement | STALE-TEST | Tech removed on purpose: commit 6279b21 says "Red by design: TumbleTechTests (2)"; ReactionStates.cs "No tech (removed 2026-11-13)" | 6279b21 |  |
| 47 | `BotManeuverMovementTests.CrouchSlash_PokesFromCrouch` | bot | STALE-TEST (weak) | Scripted CrouchSlash connects; the bot crouches on the ledge lip and drops off mid-crouch. CrouchSlash reach 1.45→1.15 | c08c0d5 |  |
| 48 | `CorrectorExperimentsTests.FlagOff_NoCorrectorVault_BodyStallsAtStep` | corrector | HELD | 11-03 red list (#9): needs x>140 in 120 f; max ≈132 at 60 px/s [11-03 list] | 96d7211 |  |
| 49 | `CorrectorHoleJumpTests.NeutralJump_OffCenter_ThreadsHole(dx: -2.5)` | movement,corrector | HELD | 11-03 red list; TODO_CAMPAIGN.md:152 names CorrectorHoleJump; jump height ×0.75 (rise 44.7→33) [11-03 list] | 96d7211 |  |
| 50 | `CorrectorHoleJumpTests.NeutralJump_OffCenter_ThreadsHole(dx: 0)` | movement,corrector | HELD | 11-03 red list; TODO_CAMPAIGN.md:152 names CorrectorHoleJump; jump height ×0.75 (rise 44.7→33) [11-03 list] | 96d7211 |  |
| 51 | `CorrectorHoleJumpTests.NeutralJump_OffCenter_ThreadsHole(dx: 1)` | movement,corrector | HELD | 11-03 red list; TODO_CAMPAIGN.md:152 names CorrectorHoleJump; jump height ×0.75 (rise 44.7→33) [11-03 list] | 96d7211 |  |
| 52 | `CorrectorHoleJumpTests.NeutralJump_OffCenter_ThreadsHole(dx: 2.5)` | movement,corrector | HELD | 11-03 red list; TODO_CAMPAIGN.md:152 names CorrectorHoleJump; jump height ×0.75 (rise 44.7→33) [11-03 list] | 96d7211 |  |
| 53 | `CorrectorHoleJumpTests.NeutralJump_OffCenter_ThreadsHole(dx: 4)` | movement,corrector | HELD | 11-03 red list; TODO_CAMPAIGN.md:152 names CorrectorHoleJump; jump height ×0.75 (rise 44.7→33) [11-03 list] | 96d7211 |  |
| 54 | `JumpExitSweepTests.JumpPress_OutOfState_LaunchesPromptly(name: "Mantle")` | movement | HELD | On the 11-03 red list after the #9 slowdown (TODO_CAMPAIGN.md:29 "let speed-calibrated tests go red"); Parkour takes the step first [11-03 list] | 96d7211 |  |
| 55 | `LatticeScenarioTests.Row08_LedgeDrop_FullCarry_NoDive_Rebinds` | movement,corrector | HELD | 11-03 red list (#9): asserts a 100 px/s walk [11-03 list] | 96d7211 |  |
| 56 | `LatticeScenarioTests.Row13_Landing_ImpactHonest_ThenRebinds` | corrector | HELD | 11-03 red list (#9): asserts vx>70 vs MaxWalkSpeed 60 [11-03 list] | 96d7211 |  |
| 57 | `MantleStateTests.FlushAgainstStep_HoldToward_MantlesOntoTop` | movement | HELD | 11-03 red list (#9). Slow-entry trick assumed a 60 px/s gate (now 36); Parkour takes it at vx 38.6, f5. Parkour on in code, off in shipped JSON [11-03 list] | 96d7211 |  |
| 58 | `MantleVaultArcSweepTests.EveryClimbThatFires_DeliversOnTopStraightIntoStanding(dt: 0.0333333351)` | movement | HELD | 11-03 red list (#9) [11-03 list] | 96d7211 | RB-2 (same symptom) |
| 59 | `SimulationTests.HoldSpaceRight_CoveredJumpOutOfTunnel` | movement,simcore | HELD | 11-03 red list (#9). BACKLOG §5 records it as went-green 2026-09-04: stale record. Target x=256 is past the 220 px terrain [11-03 list] | 96d7211 |  |
| 60 | `SproutLiftJumpTests.DiagonalGrowth_CarriesPlayerUpAndRight` | movement,terrain | HELD | TODO_CAMPAIGN.md:71-79 "Decisions needed": faster sprouts, riding retune off-limits; on the 11-03 list [11-03 list] | c86fc15 |  |
| 61 | `StairAnimationTests.StairTraversal_KeepsOneCycleAcrossMovementTransitions_ThenExits(direction: -1, rig: "biped")` | animation | HELD | On the 11-03 list (#9). Fixture walks 214 px in 200 frames; impossible at MaxWalkSpeed 60. BACKLOG names a different method (RenderedStairs…, now green) [11-03 list] | 96d7211 |  |
| 62 | `StairAnimationTests.StairTraversal_KeepsOneCycleAcrossMovementTransitions_ThenExits(direction: -1, rig: "biped_rabbit")` | animation | HELD | On the 11-03 list (#9). Fixture walks 214 px in 200 frames; impossible at MaxWalkSpeed 60. BACKLOG names a different method (RenderedStairs…, now green) [11-03 list] | 96d7211 |  |
| 63 | `StairAnimationTests.StairTraversal_KeepsOneCycleAcrossMovementTransitions_ThenExits(direction: 1, rig: "biped")` | animation | HELD | On the 11-03 list (#9). Fixture walks 214 px in 200 frames; impossible at MaxWalkSpeed 60. BACKLOG names a different method (RenderedStairs…, now green) [11-03 list] | 96d7211 |  |
| 64 | `StairAnimationTests.StairTraversal_KeepsOneCycleAcrossMovementTransitions_ThenExits(direction: 1, rig: "biped_rabbit")` | animation | HELD | On the 11-03 list (#9). Fixture walks 214 px in 200 frames; impossible at MaxWalkSpeed 60. BACKLOG names a different method (RenderedStairs…, now green) [11-03 list] | 96d7211 |  |
| 65 | `BotManeuverAvalancheChargeTests.OpenGround_RidesJumpsAndHits(tiles: 11)` | movement,terrain,bot | LISTED | BACKLOG 5.23 (×7 then, ×4 now): wave-ride hop no longer reaches at air 42 | 2026-11-05 |  |
| 66 | `BotManeuverAvalancheChargeTests.OpenGround_RidesJumpsAndHits(tiles: 13)` | movement,terrain,bot | LISTED | BACKLOG 5.23 (×7 then, ×4 now): wave-ride hop no longer reaches at air 42 | 2026-11-05 |  |
| 67 | `BotManeuverAvalancheChargeTests.OpenGround_RidesJumpsAndHits(tiles: 16)` | movement,terrain,bot | LISTED | BACKLOG 5.23 (×7 then, ×4 now): wave-ride hop no longer reaches at air 42 | 2026-11-05 |  |
| 68 | `BotManeuverAvalancheChargeTests.OpenGround_RidesJumpsAndHits(tiles: 9)` | movement,terrain,bot | LISTED | BACKLOG 5.23 (×7 then, ×4 now): wave-ride hop no longer reaches at air 42 | 2026-11-05 |  |
| 69 | `BotManeuverAvalancheCrushTests.FreeRoof_CrushesP1(roofRow: 2, col: 29)` | movement,terrain,bot | LISTED | §5 2026-11-19 table (2 reds); test header: red since avalanche sprouts went to 0.04 s/cell [11-03 list] | c86fc15 |  |
| 70 | `BotManeuverAvalancheCrushTests.FreeRoof_CrushesP1(roofRow: 3, col: 26)` | movement,terrain,bot | LISTED | §5 2026-11-19 table (2 reds); test header: red since avalanche sprouts went to 0.04 s/cell | c86fc15 |  |
| 71 | `BotManeuverAvalancheRideTests.PitLedge_RidesAcrossAndHits(botCol: 8, ledgeTop: 13, pitFrom: 14, pitTo: 22, mirror: False)` | movement,terrain,bot | LISTED | BACKLOG 5.23 "AvalancheRideTests ×1"; message now "never erupted", trace shows TerrainCarried at f120 | 2026-11-05 |  |
| 72 | `BotManeuverMovementTests.DownAir_ChopsFromAbove` | bot | LISTED | BACKLOG 5.23 ("can't get above the target") | 2026-11-05 |  |
| 73 | `BounceTests.VerticalBounce_BareBodyOnStone_ReachesTwoDistinctApexes` | movement | LISTED | §5 2026-10-19 60 fps note [11-03 list] | 89bcdb1 |  |
| 74 | `CaveMouthTests.AimedWellAboveTheMouth_BonksHonestly` | corrector | LISTED | §5 cluster A row (redirect) [11-03 list] | pre-2026-08-30 |  |
| 75 | `CaveMouthTests.NearMiss_DucksUnderTheLip_AndEntersClean` | corrector | LISTED | §5 cluster A row (redirect) [11-03 list] | pre-2026-08-30 |  |
| 76 | `ClearanceConstraintTests.Staircase_SideOfStep_EmitsSideRow_NotInteriorFaces` | corrector | LISTED | §5 cluster B row [11-03 list] | 59ddb62 era |  |
| 77 | `ClearanceConstraintTests.Tunnel_CeilingGraze_EmitsDownwardRow` | corrector | LISTED | §5 cluster B row [11-03 list] | 59ddb62 era |  |
| 78 | `CombatHitstunTests.Crush_HardFallDealsDamage` | combat | LISTED | §5 60 fps + slowdown notes; COMBAT_TEST_AUDIT: hand-rolled loop, harness rot [11-03 list] | 89bcdb1 |  |
| 79 | `ConfigLayoutTests.ShippedMovementConfigMatchesTheCodeDefaultsTestsRunOn` | simcore | LISTED | §5 slowdown note: ParkourEnabled JSON false vs C# true (the only divergence of 213 keys) [11-03 list] | pre-2026-10-19 |  |
| 80 | `CorrectorAnchorTests.TunnelVault_FlattenedArc_ClearsBothAndLandsInGate` | corrector | LISTED | §5 cluster B row [11-03 list] | 59ddb62 era |  |
| 81 | `CorrectorExperimentsTests.AmbientAirGraze_PreservesSpeedThroughCorner` | corrector | LISTED | §5 cluster A row; message now fails the control ("baseline should bonk: minVx=142") [11-03 list] | pre-2026-08-30 |  |
| 82 | `CorrectorExperimentsTests.Vault_DtInvariantDelivery(dt: 0.0166666675)` | corrector | LISTED | §5 cluster A row; asserts a 16 px-grid rest y≈8, real rest is 1.80 [11-03 list] | 59ddb62 era |  |
| 83 | `CorrectorExperimentsTests.Vault_DtInvariantDelivery(dt: 0.0333333351)` | corrector | LISTED | §5 cluster A row (row note says only the 1/60 row fails; both do; on the 11-03 red list) [11-03 list] | 59ddb62 era |  |
| 84 | `CorrectorOperationsTests.DropIntoTunnelMouth_LandsAndTraverses` | corrector | LISTED | §5 cluster B row (CorrectorOperationsTests ×5) [11-03 list] | 59ddb62 era |  |
| 85 | `CorrectorOperationsTests.DuckUnderProtrusion_AtSpeed_PassesThrough` | corrector | LISTED | §5 cluster B row (CorrectorOperationsTests ×5) [11-03 list] | 59ddb62 era |  |
| 86 | `CorrectorOperationsTests.Staircase_ThreeRises_ClimbedWithoutStall` | corrector | LISTED | §5 cluster B row (CorrectorOperationsTests ×5) [11-03 list] | 59ddb62 era |  |
| 87 | `CorrectorOperationsTests.TunnelRun_TwoHigh_EnterTraverseExit` | corrector | LISTED | §5 cluster B row (CorrectorOperationsTests ×5) [11-03 list] | 59ddb62 era |  |
| 88 | `CorrectorOperationsTests.VaultChain_TwoSteps_BothTakenInStride` | corrector | LISTED | §5 cluster B row (CorrectorOperationsTests ×5) [11-03 list] | 59ddb62 era |  |
| 89 | `CorrectorSnapshotTests.CorrectorCost_VaultHeavyCourse_StaysUnderBudget` | corrector,simcore | LISTED | §5 cluster B row (Debug perf budget); 982 µs/tick under a 10-agent load, so also load-dependent [11-03 list] | 59ddb62 era |  |
| 90 | `CorridorProbeTests.Staircase45_RiseCornerPerColumn` | movement | LISTED | §5 cluster B row [11-03 list] | 59ddb62 era |  |
| 91 | `CorridorProbeTests.ThreeBlockWall_TruncatesTallRise` | movement,terrain | LISTED | §5 cluster B row [11-03 list] | 59ddb62 era |  |
| 92 | `DeliberateClimbTests.StandingFlushAtAnUnhangableStep_UpHeld_ArcsOverIt` | movement | LISTED | §5 cluster C row (design pinch) [11-03 list] | 59ddb62 |  |
| 93 | `FighterBlockActionTests.SpawnBlockInAir_LandsAtTheAimLockedAtEnter` | combat,terrain | LISTED | §5 slowdown note ("only moved 14→12") [11-03 list] | 02f7708 |  |
| 94 | `FighterDashMineTests.Mine_AimedTooFar_IsPulledInToMaxRange_AndInsideRockFizzles` | combat | LISTED | §5 2026-11-19 table; aim clamped from the Enter position (EnemyDashMineActions.cs:118), test measures from the body after a 0.23 px drift at 1-decimal tolerance [11-03 list] | pre-87ef309 |  |
| 95 | `FoldScenarioTests.OneHighLedgeUnderCeiling_HoldRight_HonestBonk_NoHalfScramble` | movement,corrector | LISTED | §5 cluster B row [11-03 list] | 59ddb62 era |  |
| 96 | `FoldScenarioTests.TwoHighWall_HoldRight_BonksNoHeightGain` | corrector | LISTED | §5 cluster B row [11-03 list] | 59ddb62 era |  |
| 97 | `GrabTests.Throw_IntoWall_Bounces_NotPinned` | combat,movement | LISTED | §5 slowdown note "GrabTests (Throw ×2, StruggleSlash)" (methods not named; the only red Throw test) | 2026-10-19 |  |
| 98 | `JumpExitSweepTests.JumpPress_OutOfState_LaunchesPromptly(name: "Parkour")` | movement | LISTED | §5 slowdown note [11-03 list] | 02f7708/96d7211 |  |
| 99 | `JumpExitSweepTests.JumpPress_OutOfState_LaunchesPromptly(name: "Parkour(long run-in)")` | movement | LISTED | §5 slowdown note [11-03 list] | 02f7708/96d7211 |  |
| 100 | `JumpExitSweepTests.JumpPress_OutOfState_LaunchesPromptly(name: "Running")` | movement | LISTED | §5 slowdown note names JumpExitSweepTests (Running…); needs vx>90, MaxWalkSpeed is 60 [11-03 list] | 02f7708/96d7211 |  |
| 101 | `JumpingStateTests.Jump_OnExit_RemovesSourceFsd` | movement | LISTED | §5 cluster C row (undiagnosed) [11-03 list] | 59ddb62 |  |
| 102 | `LandingContinuityTests.SteadyRun_DrawnRootNeverJumps_AndContactsRampIn` | movement | LISTED | §5 slowdown note. Two code comments disagree: StepPlanner.cs:148-149 engage rate vs AnimSolverConfig.cs:133-138 "rises over at least ContactEngageTime" [11-03 list] | 02f7708 |  |
| 103 | `LatticePathPlannerTests.BlockAhead_PathClimbsOver` | corrector,terrain | LISTED | §5 cluster B row; real cause: hard-coded seed y=75 is inside the floor (top 66 at TS 11), Solve returns 0 [11-03 list] | 59ddb62 era |  |
| 104 | `LatticePathPlannerTests.CeilingAhead_PathDucksUnder` | corrector | LISTED | §5 cluster B row; same seed-inside-floor cause [11-03 list] | 59ddb62 era |  |
| 105 | `LatticePathPlannerTests.FreeStandingTwoHighWall_NotWorthClimbing` | corrector | LISTED | §5 cluster B row; same seed-inside-floor cause [11-03 list] | 59ddb62 era |  |
| 106 | `LatticeScenarioTests.Row03_CoveredJump_FarFromEdge_BonksWithoutShuffling` | movement,corrector | LISTED | §5 cluster B row [11-03 list] | 59ddb62 era |  |
| 107 | `LedgePullExitTests.JumpFromHang_PowersOffTheCorner(inward: True)` | movement | LISTED | §5 2026-11-24 note: "Still red, not investigated: UpPressedAboveTheHang(2), JumpFromHang(inward), JumpPlusAwayMidPull" [11-03 list] | 2026-11-24 |  |
| 108 | `LedgePullExitTests.JumpPlusAwayMidPull_BailsAsWallJump` | movement | LISTED | §5 2026-11-24 note: "Still red, not investigated: UpPressedAboveTheHang(2), JumpFromHang(inward), JumpPlusAwayMidPull" [11-03 list] | 2026-11-24 |  |
| 109 | `LedgePullExitTests.UpPressedAboveTheHang_PullsDirectly(pressFrame: 2)` | movement | LISTED | §5 2026-11-24 note: "Still red, not investigated: UpPressedAboveTheHang(2), JumpFromHang(inward), JumpPlusAwayMidPull" [11-03 list] | 2026-11-24 |  |
| 110 | `LedgeRegrabDriftTests.ReleaseMidPull_AcrossPullDurations_SettlesAtHang_NoDrift(pullFrames: 10)` | movement | LISTED | §5 2026-11-24 note: ReleaseMidPull 8/10/12 red from the crawl-over rule (LedgePullState.CrawlsOver) [11-03 list] | 2026-11-24 |  |
| 111 | `LedgeRegrabDriftTests.ReleaseMidPull_AcrossPullDurations_SettlesAtHang_NoDrift(pullFrames: 12)` | movement | LISTED | §5 2026-11-24 note: ReleaseMidPull 8/10/12 red from the crawl-over rule (LedgePullState.CrawlsOver) [11-03 list] | 2026-11-24 |  |
| 112 | `LedgeRegrabDriftTests.ReleaseMidPull_AcrossPullDurations_SettlesAtHang_NoDrift(pullFrames: 8)` | movement | LISTED | §5 2026-11-24 note: ReleaseMidPull 8/10/12 red from the crawl-over rule (LedgePullState.CrawlsOver) [11-03 list] | 2026-11-24 |  |
| 113 | `PlayerImpactByVelocityTests.HighDrop_OntoSandStack_BreaksMultipleLayers_NoPlayerDamage` | combat | LISTED | §5 2026-11-05 note (descent gravity 0.7) | 2026-11-05 |  |
| 114 | `ReferencePathTests.LedgePull_ClipDriven_DeliversStandingOnTop` | movement,corrector | LISTED | §5 60 fps + 2026-11-24 notes (pull times out at 23 f) [11-03 list] | 89bcdb1 |  |
| 115 | `SimulationTests.HoldDownRight_DropsOffPlatformEdge` | simcore | LISTED | §5 60 fps note [11-03 list] | 89bcdb1 |  |
| 116 | `SlashComboPresentationTests.ChainedAttacksShareTheirHandoffPose` | combat,animation | LISTED | §5 2026-11-19 table (3 reds); handoff-pose matching is an authoring call (chest Δ0.869) [11-03 list] | pre-87ef309 |  |
| 117 | `SlashComboPresentationTests.ExistingHitWindowsHaveFullBlade_AndTrail(index: 3, duration: 0.270000011, startup: 8, active: 4)` | combat,animation | LISTED | §5 2026-11-19 table; InlineData pins S3 startup 8, FrameData.cs:28-32 deliberately 7 since 26aea58 [11-03 list] | 26aea58 |  |
| 118 | `SmoothingTests.UnconstrainedBone_FollowsTarget_WithTheRetiredEaseRate` | animation | LISTED | §5 60 fps note [11-03 list] | 89bcdb1 |  |
| 119 | `SproutCrushTests.SproutGrowingIntoPinnedBody_IsDestroyed` | terrain | LISTED | §5 cluster C row (undiagnosed) [11-03 list] | 59ddb62 |  |
| 120 | `SproutGraphTests.Request_WithTwoSolidNeighbours_GrowsOutOfBothFaces` | terrain | LISTED | §5 cluster C row (undiagnosed) [11-03 list] | 59ddb62 |  |
| 121 | `SproutLiftJumpTests.DiagonalEruptionStream_CarriesPlayerTwentyTilesUpAndRight` | movement,terrain | LISTED | §5 cluster C row [11-03 list] | 59ddb62 |  |
| 122 | `SproutLiftJumpTests.SingleDiagonalBlock_CarriesSmoothly` | movement,terrain | LISTED | §5 cluster C row [11-03 list] | 59ddb62 |  |
| 123 | `TrainingStageTests.Dummy_SlashesAndStabs_WithoutWandering` | simcore | LISTED | §5 cluster C: PopulateTraining dummy home (8,75) is inside the floor (top 66). Symptom changed: the ejected, airborne dummy now uses AirSlash1/AirHammer, never GroundSlash1 [11-03 list] | 59ddb62 | FZ-1 (same class) |

### Skipped (14)

| Test | Skip reason (abridged) | In BACKLOG skipped table |
|---|---|---|
| `PlayerImpactByVelocityTests` DoubleJump_OntoSand, Terminal_OntoDirt, Terminal_OntoSand | impact-break tuning pending rework | yes |
| `SandImpactDamageTests.StoneCenter_SandSides_…` | same | yes |
| `CorrectorOperationsTests.DropIntoTunnelMouth_TightMouth_…` | needs the StandServo root | yes |
| `SimulationTests.HoldRight_CourseCorridor_RunsThrough` | benchmark not yet passable | yes |
| `OneBlockTriggerSweepTests.HoldRight_FromStandstill_…` | assert-free diagnostic | yes |
| `CombatFeelTests.HoldField_Slash1_…` | asserts removed behaviour | yes |
| `LatticeCorridorEntryTests.HoldRight_EntersPlanned_…` x2 | §1.12 open dynamics question | yes |
| `DiveDrillTests.DivingDoesNotBuryThePlayer` | impact/drill depth not codified yet | yes |
| `LatticeScenarioTests.Row11_CrouchAtBlock_…` | MantleState fires from the crouch | no (reason in code) |
| `LatticeScenarioTests.Row18_RiseCeiling_…` | double jump over a pillar | no (reason in code) |
| `LatticePathPlannerTests.SeedVelocity_BlockedRunFallsBack` | marginal by 0.4 px | no (reason in code) |

## Flaky

| Test | Run 1 (full) | Run 2 (full) | Alone x3 | Probable cause |
|---|---|---|---|---|
| `Sim.BallisticPredictorTests.GroundRun_WalksAtConfiguredSpeed_QuirkRetired` | pass | FAIL | FAIL, FAIL, FAIL | Order-dependent on leaked static state. Under code defaults it fails deterministically: `quirk = MaxWalkSpeed + WalkAccel·dt = 60 + 450/60 = 67.5` and it asserts `vx < quirk − 10 = 57.5` while the walk equilibrium is 59.97. So the assertion's 10 px margin is stale since the #9 slowdown (WalkAccel·dt used to exceed 10). It passes only when a previous class has left `MovementConfig.Current` with a larger `WalkAccel`. Prime suspect: `GroundFrictionTests.MovementConfig_LoadFromStaleJson_KeepsGroundFrictionDefault` (`MTile.Tests/GroundFrictionTests.cs:151-162`) calls `MovementConfig.Load` on a temp JSON with `WalkAccel: 3000` and never restores `Current`; with 3000 the quirk is 110 and the test passes. xUnit's class order differed between the two runs (BallisticPredictor was class #288 of 372 in run 1, #243 in run 2; GroundFriction ran earlier in both, so some class in between resets `Current` in run 2). Not bisected further. Already LISTED as BACKLOG cluster D (with an older symptom, 102.1 vs 100). |

The leak itself is a test-hygiene defect worth one line: any class that runs after
`GroundFrictionTests` and before a class that resets the config runs with `WalkAccel` 3000, which
can mask or create reds elsewhere. CLAUDE.md's parallelisation note says sim tests mutate
`MovementConfig.Current`; this one does not restore it.

## REAL-BUG findings

### RB-1: a stage-added second player respawns near the world origin

- **Class / severity:** bug (regression); high on the tutorial duel stage, possibly on the dummy stages.
- **Repro:** `Sim.TutorialDuelTests.StageAddedSecondPlayerRespawnsAtItsSpawn` (red today).
- **Observed vs expected:** after dying, P2 comes back at (0, -10.7) instead of near the stage's
  `SecondSpawn` (1237.5, 464).
- **Grounding:** (c) code disagreeing with its own data. `Stages/TutorialSurfaceStage.cs:60-63`
  documents that a stage-added P2 "has no sim-side second spawn ... so the sim's death respawn puts
  it at the world origin", and repairs it with a ticker that fires only when
  `opp.Body.Position == Vector2.Zero`. The stage declares `SecondSpawn = p2`.
- **Cause:** `6ec7a6f` changed `Simulation.cs:781` from `p.Respawn(_secondSpawn)` to
  `p.Respawn(FindSafeRespawn(Coop ? CoopRespawnSpot() : _secondSpawn, p.Body))`. `_secondSpawn` is
  only assigned at `Simulation.cs:557`, when the config spawns P2; for a stage-added P2 it stays
  `default`, and `FindSafeRespawn` lifts the body out of terrain at the origin to (0, -10.7). The
  exact `== Vector2.Zero` sentinel never matches again, so the fix-up never runs. Underlying defect:
  `AddSecondaryPlayer` records no respawn spot, and the sim ignores `stage.SecondSpawn` in that path.
- **Likely siblings (unverified):** `Stages/WallDummyStage.cs:36-41` and `Stages/ToyDummyStage.cs:37-43`
  add their dummy the same way; their tickers check `!dummy.IsAlive`, but tickers run before the
  respawn block in `Step`, so a dummy killed by combat may be respawned at the origin by the sim
  before the ticker sees it dead (pre-existing if so).
- **Confidence:** high (cause read from the `6ec7a6f` diff and the stage comment).

### RB-2: climbs hand off to Falling, or time out, instead of finishing in Standing (60 Hz)

- **Class / severity:** bug; medium-low confidence; movement (find only, per the owner).
- **Repro:** `MantleVaultArcSweepTests.EveryClimbThatFires_DeliversOnTopStraightIntoStanding(dt: 1/60)`
  (red today, not on the 2026-11-03 or 2026-11-24 red lists; the 1/30 row is). Also visible in
  `SimulationTests.ExitCrouch_ThenVault_DoesNotStick`'s trace: Mantle hands to Falling for 11 frames
  (f53-f64) before Standing.
- **Observed:** 2-tile step, gap 25, entry speed 0 and 50: ArcJump runs into the 0.5 s
  `MaxLipManeuverTime` timeout (the body still ends on top). 1-tile, several speeds and gaps:
  Parkour hands to `FallingState`, or times out at gap 25.
- **Expected:** `Plans/PATH_TRACKER_UNIFICATION_PLAN.md:304`: "no climb times out at
  `MaxLipManeuverTime`"; `Character/Movement/ClimbStates.cs:208-215`: "A climb that crests high
  stays in the climb until it is standable: completing in mid-air left Falling hovering it there."
- **Suspected cause:** the climb's "delivered" test (`ClimbStates.cs:216-219`: past the lip,
  `ctx.TryGetGround`, rise speed within limit) disagrees with what `StandingState` accepts on the
  next frame, so Falling takes the body; the timeouts are the same test never becoming true. The
  climb family was rewritten in `0d31a44`, which also cut `FoldLegForce` 6000 to 2500 and the hover
  offset 14.8 to 13.0.
- **Shipped config:** Parkour is off in the JSON, so in play only the ArcJump and Mantle cases apply.
- **Refutation attempted:** checked the earlier red lists (absent); code defaults now equal the
  JSON for hover and leg force, so it is not a tuning-mismatch artefact. Not traced per frame:
  deciding it needs a run of the ArcJump gap-25 case logging `past`, `standable` and StandingState's
  preconditions. No FZ/CC/CS finding covers it.

### RB-3: the biped `stepup` clip has no contact spans

- **Class / severity:** bug (data out of step with code); low (render-only).
- **Repro:** `AnimStepUpSceneTests.ShippedStepUp_HasMotionIntent_KeepsStanceFeetFixed_AndClearsItsSteps(rig: "biped")`
  and `AnimSceneOverlayTests.Bake_AndCheck_IgnoreOverlays`: "'stepup' has no contact labels".
- **Observed vs expected:** `SkeletonStates/biped/stepup.json` has `Motion: Track`, scene guides
  and a `body_path` but no `Contacts`, so `ClipSceneBake.TryBake`/`TryCheck` refuse it
  (`Animation/ClipSceneBake.cs:117,175`). The rabbit `stepup.json` has its spans and its row passes.
  `Plans/ANIMATION_BINDING_MAP.md:30` binds `stepup.json` (both rigs) to StepUp,
  `CharacterAnimator.cs:135` treats StepUp as a cadence clip, and
  `Plans/BIPED_SCENE_MIGRATION_PLAN.md:13` plans a clip over terrain only if it has contact spans.
- **Cause:** `d196b65` (2026-09-20 WIP snapshot) re-authored the clip and dropped its two
  `PlannedSupport` spans. Effect: during a biped StepUp the step planner has no stance to plant.
- **Confidence:** medium. It could be read as unfinished re-authoring under BACKLOG §5.0, but the
  clip has 7 real keys, not a stub. Red since at least 2026-11-03.

## Emergent / design notes surfaced by the triage (not bugs)

- **EM-1: the clod carry phase is unreachable at shipped defaults.** `0d31a44` made
  `GrabAutoThrowOnBreakout` true (`MovementConfig.cs:523`, JSON line 126): a peeled clod is thrown
  the instant it breaks out, so "hold a clod, steer it with the cursor, burst it on an enemy"
  (ClodGrabTests' subject) cannot happen in play. Separately, after `f97395e` a single paint at
  TS 11 admits 4 stone cells (`PeelKernelSigma` 7.7, join threshold 0.25), glue ≈15.8, which the
  Ranger/Brawler block-throw maneuvers' 48 px pull (~9.6) never beats: those bot maneuvers are dead
  on flat stone in real play.
- **EM-2: a painted peel group cannot reach `PeelMemberBuffer.Capacity` with the cursor in air.**
  After `f97395e` the spring snaps at ~68 px, and a long row's ends lie farther than that from its
  centre of mass, so the group snaps (8 members in `BlockPeelTests.Painting_CapsGroupAtCapacity`).
- **Bot air-stab maneuvers press Space only while grounded** (`Net/Bot/Maneuvers/AirStabManeuvers.cs`),
  a 1-frame tap (≈8 px hop) under the jump channel; their comment assumes `IsGrounded` lingers after
  takeoff, but it is state-based (`PlayerCharacter.cs:1330`). Bot defect, not game.
- **Crouch at a ledge lip:** in the CrouchSlash bot fixture a CrouchedState body drops off the lip
  with vy up to +228 while still "crouched", then StandingState pops it up at vy -79 (frames 6-19).
  Unverified as a bug; a movement-sweep lead.
- **Block placement one row below the cursor** inside an AFK player's body in
  `BotManeuverBarrierTests.Enclose_…` (f63-69, cells (18,5)/(18,6), cursor row 4), shoving the
  player out. Unverified; near FZ-7.
- **Doc nits:** `MovementLadder.cs:30` labels the ground-grab band "3-4 tiles" but a 4-tile lip
  (44 px) is outside its 43.2 px ceiling at the new rest height; `StepPlanner.cs:148-149` and
  `AnimSolverConfig.cs:133-138` disagree on the contact-engage floor; BACKLOG records
  `BotManeuverStabTests.AirWhipKick_CrossUp_KicksBackward` and
  `SimulationTests.HoldSpaceRight_CoveredJumpOutOfTunnel` as green, but both are red and on the
  2026-11-03 list; cluster A says only the dt=1/60 `Vault_DtInvariantDelivery` row fails, both do.

## Now green: rows to drop from BACKLOG §5

Named in §5's known-failing tables/notes and passing in run 1: `ActionOverlayTests.ActionEnd_FadesOut_FromLastPose`,
`AnimSolverTests.Solver_AngleCorrections_…`, `BallisticPredictorTests` GroundRun_SteadyState_HoldsHoverBand and
Landing_FallOntoFlat (cluster B; GroundRun_WalksAtConfiguredSpeed is flaky, above),
`CorrectorHoleJumpTests.CrouchedInCorridor_DownOverHole_DropsThrough`, `DeliberateClimbTests.RunningIn_WithoutUp_TheArcStaysHome`,
`LatticeScenarioTests` Row02 and Row17, `SproutLiftJumpTests.SproutLift_CarriesStandingPlayer_SmoothlyOneTile`,
`HitEvictionTests` (all 12 pass), `RecoveryTransitionTests` (all), `DirectDamageTests` (all), `CombatHitstunTests`
except Crush, `GrabTests.StruggleSlash_…`, `QuillbackEnemyTests` (all), `SpearmanEnemyTests` (all), `AttackRecoilTests`
(all), `LedgeGrabFlickerTests` (all), `StairClimbTests` (all), `CorrectorLedgerTests`, `ClimbArbitrationTests`,
`GauntletStageTests` (all), `InfiniteTerrainTests`, `PlayerImpactByVelocityTests.Terminal_OntoStone_BouncesNoBreak`,
the 2026-11-19 table's `BotManeuverPulseGuardTests`, `CombatGroundAdvantageTests`, `CommitmentSpectrumTests`,
`DashTests`; 5.23's `BotManeuverSpikeGuardTests`, `BotManeuverAntiAirSidestepTests`,
`BotManeuverBrainTests.FullBrain_HoldsItsOwnAgainstADuelist`. `FoldRefEngineTests`/`FoldLmEngineTests` no longer
exist (engines deleted 2026-11-09); `ClimbArbitrationTests.FullRegistry_BumpyCorridor…`,
`FoldScenarioTests.BumpyCorridor_HoldRight…`, `LedgePullExitTests.PullTimeout_Regrabs…` and
`HitEvictionTests.GuardReturnsAfterReleasingTheButton` no longer exist under those names.

## Ready-to-paste replacement for BACKLOG §5 "Known-failing tests"

```markdown
### Known-failing tests (pre-existing baseline)

**A clean `scripts/test-group.py full` run on 2026-12-18 (bug-sweep 806e83d) is
3012 passed / 151 failed / 14 skipped (3177).** 28 of the reds are the bug sweep's own repros
(namespace `MTile.Tests.Sweep`, see Plans/sweep/*_FINDINGS.md); the other 123 are below, triaged in
Plans/sweep/RED_BASELINE.md. Match on the test name, not the counts. Code defaults now equal the
shipped JSON except `ParkourEnabled` (C# true, JSON false).

**Real bugs (fix the game, not the test):** `TutorialDuelTests.StageAddedSecondPlayerRespawnsAtItsSpawn`
(RB-1: stage-added P2 respawns at the origin since 6ec7a6f); `MantleVaultArcSweepTests.EveryClimbThatFires…(dt 1/60)`
(RB-2: climbs hand to Falling / time out); `AnimStepUpSceneTests.ShippedStepUp…(biped)`,
`AnimSceneOverlayTests.Bake_AndCheck_IgnoreOverlays` (RB-3: biped stepup.json has no contact spans).

**Flaky (order-dependent):** `BallisticPredictorTests.GroundRun_WalksAtConfiguredSpeed_QuirkRetired`: red alone,
green after `GroundFrictionTests.MovementConfig_LoadFromStaleJson…` leaks `WalkAccel` 3000 into
`MovementConfig.Current`. Its `quirk − 10` margin is stale since the 11-03 slowdown.

**A. Tile-size 16→11 (59ddb62), awaiting the owner's manual corrector pass — do not auto-fix:**
`CorrectorOperationsTests` ×5 (VaultChain, Staircase_ThreeRises, DuckUnderProtrusion, TunnelRun_TwoHigh,
DropIntoTunnelMouth_LandsAndTraverses); `LatticeScenarioTests.Row03`; `LatticePathPlannerTests` BlockAhead,
CeilingAhead, FreeStandingTwoHighWall (seed y=75 is inside the 66 px floor); `FoldScenarioTests` TwoHighWall,
OneHighLedgeUnderCeiling; `ClearanceConstraintTests` ×2; `CorridorProbeTests` ×2; `CorrectorAnchorTests.TunnelVault…`;
`CorrectorSnapshotTests.CorrectorCost…` (Debug perf budget, also load-dependent); `CaveMouthTests` ×2 and
`CorrectorExperimentsTests.AmbientAirGraze…` (redirect audit); `CorrectorExperimentsTests.Vault_DtInvariantDelivery`
(both dt rows); `DeliberateClimbTests.StandingFlush…`; `JumpingStateTests.Jump_OnExit_RemovesSourceFsd`;
`SproutCrushTests.SproutGrowingIntoPinnedBody…`; `SproutGraphTests.Request_WithTwoSolidNeighbours…`;
`SproutLiftJumpTests` SingleDiagonalBlock, DiagonalEruptionStream; `TrainingStageTests.Dummy_SlashesAndStabs…`
(`PopulateTraining` home (8,75) is inside the floor).

**B. Speed/jump retunes (2026-10-19 slowdown, 2026-11-03 #9 "let speed-calibrated tests go red"),
left red until the pace is felt in play:** `JumpExitSweepTests` (Running, Parkour, Parkour(long run-in), Mantle);
`MantleStateTests.FlushAgainstStep…`; `MantleVaultArcSweepTests.EveryClimbThatFires…(dt 1/30)`;
`CorrectorExperimentsTests.FlagOff…`; `CorrectorHoleJumpTests.NeutralJump_OffCenter_ThreadsHole` ×5;
`LatticeScenarioTests` Row08, Row13; `SimulationTests.HoldSpaceRight_CoveredJumpOutOfTunnel`;
`FighterBlockActionTests.SpawnBlockInAir…`; `LandingContinuityTests.SteadyRun…`;
`StairAnimationTests.StairTraversal_KeepsOneCycle…` ×4; `GrabTests.Throw_IntoWall_Bounces_NotPinned`;
`ConfigLayoutTests.ShippedMovementConfigMatches…` (ParkourEnabled only).

**C. 60 fps conversion / ledge fixtures (not investigated):** `BounceTests.VerticalBounce…`;
`CombatHitstunTests.Crush_HardFallDealsDamage`; `SmoothingTests.UnconstrainedBone…`;
`SimulationTests.HoldDownRight_DropsOffPlatformEdge`; `ReferencePathTests.LedgePull_ClipDriven…`;
`LedgePullExitTests` UpPressedAboveTheHang(2), JumpFromHang(inward), JumpPlusAwayMidPull;
`LedgeRegrabDriftTests.ReleaseMidPull` 8/10/12 (crawl-over rule).

**D. Stale tests: the game follows a deliberate later change; rewrite or delete the test.**
`0d31a44` (rest height 22.0→20.2, auto-throw on, combat retunes): `ClodGrabTests` ×4, `HardenedBlockTests` ×2
(neither pins `GrabAutoThrowOnBreakout` off), `AirWhipKickTests.TipSweetSpot…` (SweetKnockbackMult 3→1.5),
`CombatHitFeelOverhaulTests.PerfectChargeStab…` (StickCatchHitstop 0; observed 0 still wants a trace),
`JumpExitSweepTests` LedgeGrab, LedgePull, `DeliberateClimbTests.RunningIn_WithUpHeld…`,
`StandingJitterTests` ×2, `SimulationTests.ExitCrouch_ThenVault…`, `BotDifficultyLadderTests.Novice_OnIsland…`.
`f97395e` (peel retune): `BlockOwnershipTests.Grab_OwnFreshWall…`, `BlockPeelTests.Painting_CapsGroupAtCapacity`,
`BotManeuverRangerBlockThrowTests` ×3, `BotManeuverGrabTests.BlockThrowManeuver…`.
`6ec7a6f`: `CoopModeTests.Coop_DeadSecondaryRespawns…` (fixture spawns inside its floor).
`6279b21` (tech removed by design): `TumbleTechTests` ×2. `4e34142`: `AttachmentTests` ActualRabbitSlashes,
ActualRabbitStabs; `LatticePathPlannerTests.SeedVelocity_FixesInitialDirection` (RiseCost 120; feature off).
`26aea58`: `SlashComboPresentationTests.ExistingHitWindows…(index 3)` (pins S3 startup 8).
`10fa416`: `AnimGaitTimingTests.CycleDistance…(biped, walk)` (rounding straddle).
`StandingJitterTests.StackedSproutChain…`, `SproutLiftJumpTests.DiagonalGrowth…` (sprout speeds; TODO_CAMPAIGN "decisions needed").
Pre-existing table rows kept: `FighterDashMineTests.Mine_AimedTooFar…` (measures from a drifted body),
`SlashComboPresentationTests.ChainedAttacksShareTheirHandoffPose`.

**E. Bot calibration (BACKLOG 5.23 / phase-2 migration):** `BotManeuverAvalancheChargeTests` ×4,
`BotManeuverAvalancheRideTests` ×1, `BotManeuverAvalancheCrushTests` FreeRoof ×2 (red since c86fc15),
`BotManeuverMovementTests` DownAir, Dash (dash cut to ~42 px), CrouchSlash; `BotManeuverStabTests` AirWhipKick_CrossUp,
AirHammer (Space held only while grounded); `BotManeuverAntiAirStabTests`; `BotManeuverCrystalWaveTests`
(SpikeGuard carves its own wall); `BotManeuverBrainTests.FullBrain_BeatsUpAnAfkTarget` (first hit 329 vs <240).

**F. Unclear, needs a decision or a trace:** `TutorialDuelTests.ScaleAboveOneStartsFewerAttacks` (one seed;
count completed vs aborted starts over seeds); `CombatNeutralInteractionTests.TwoTileStoneKerb…` (check the kerb
exists); `BotManeuverAvalancheCrushTests.WallPocket…` (bot hurt by its own wave); `BotManeuverBarrierTests.Enclose…`
(blocks placed below the cursor row); `BotManeuverRouteTests.Climb_UpAFace(25,25,15)` (1-wide column);
`TerrainLeafAlphaTests.LeavesPng…` (new leaves.png art vs the 25-30% plan; the generator can't rebuild it);
`SlashComboPresentationTests.RuntimeAnimatorMakesAlternatingCuts…` ×2 (re-authored cut lands before the hitbox opens).
```
