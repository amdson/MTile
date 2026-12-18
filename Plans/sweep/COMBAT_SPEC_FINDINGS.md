# Combat spec-first findings (2026-12-18)

Black-box pass over combat at `e02f5b8`. Requirements: `Plans/sweep/COMBAT_REQUIREMENTS.md`.
Tests: `MTile.Tests/Sweep/SweepCombatSpec*.cs` (59 cases; class names contain "Combat", so they
run in `scripts/test-group.py combat`). Harness: `SweepCombatSpecHarness.cs` drives a real
`Simulation` with two players through `Step(p0, p1)`; every scenario can run with role A in
either player slot and in an x-mirrored world, and `SweepChecks.Standard` checks determinism,
snapshot/restore mid-action (five snapshot points, with divergent junk input between snapshot
and restore), and that no hitbox outlives its action.

All tests run on code-default tuning (the test host does not load `configs/`). Nothing found
here depends on tunables: the one bug is in frame-count logic over `FrameData` consts.

Result: 51 pass, 8 red. All 8 reds are CS-1.

## Findings

### CS-1: Slash and kick hitboxes stay out one frame longer than `FrameData.Active`
- **Class**: bug. **Severity**: medium. **Confidence**: high.
- **Repro**: `SweepCombatSpecFrameDataTests.FrameData_HitboxWindow_And_Length_MatchFrameData`,
  cases GroundSlash1/2/3, CrouchSlash, AirSlash1, AirSlash2, DashSlash, AirWhipKick (red).
  StabAction, AirHammerAction and PulseAction pass.
- **Observed vs expected** (whiff, no hitstop; frames the hitbox is published):
  S1 4 vs 3, S2 4 vs 3, S3 5 vs 4, CrouchSlash 4 vs 3, AirSlash1 4 vs 3, AirSlash2 5 vs 4,
  DashSlash 5 vs 4, AirWhipKick 6 vs 5. Startup (first hitbox frame) and Total (action length)
  match `FrameData` for every move tested, and so does EndLag (S1/S2/S3/Stab).
- **Requirement**: R9. `FrameData.cs` header: "Startup: first frame the hitbox exists;
  Active: how long the hitbox stays out".
- **Cause**: the active-window test is closed at both ends on a float clock:
  `vars.TimeInState >= windowStart && vars.TimeInState <= windowEnd`
  (`Character/Action/SlashActions.cs:353`). `AirWhipKick` has the same shape
  (`TimeInState > start + active` rejects, `Character/Action/HeavyActions.cs:684-685`), as does
  the Stab (`HeavyActions.cs:372-373`). When start+active lands on a whole frame, the closing frame
  counts too and the box is out for Active+1 frames. The Stab escapes only because its
  10.8-frame startup puts the end between frames; the AirHammer (15 + 4, also inclusive) gets 4
  only because the accumulated float sum lands just past 19/60. So the active length of an
  inclusive-bound move depends on float round-off, which also means it can change with `dt`.
- **Effect**: every poke and mid in the slash kit is a third longer than authored (3f -> 4f),
  which makes them easier to land, harder to whiff-punish, and changes how often they meet a
  perfect guard window. `FrameData` stops being the single source of truth it says it is.
- **Refutation tried**: (1) The startup convention: if "Startup" meant 0-based, every startup would
  be off by one; they all match with the 1-based reading, and with either reading the COUNT of
  active frames is Active+1. (2) Whiffs only (B parked 300 px away), so hitstop cannot stretch the
  window. (3) Stab, hammer and pulse measured with the same harness come out exact, so the
  harness's counting is not off by one. (4) Read the window code (above) to confirm the inclusive
  bound is the cause rather than a measurement artefact.

### CS-2: A KO'd player carries the killing blow's hitstun, flinch and hitstop into the new life
- **Class**: emergent (probably unintended). **Severity**: low-medium. **Confidence**: high
  for the behaviour, medium on intent.
- **Repro**: `SweepCombatSpecInteractionTests.Probe_RespawnAfterKillingBlow_CarriedState` (s1, stab).
- **Observed**: B is killed by an S1 at frame 10 and respawned in the same `Step` (HP 5,
  `DamageTaken` 0, velocity 0, hurtbox suppressed by spawn protection: all as documented). But the
  respawned B is still in hitstun and hitstop, and is flinched into `RecoveryAction`. Through the
  first ~25 frames of the new life it falls from the respawn point control-muted. Same with a stab
  kill: about 25 frames of hitstun after the respawn.
- **Expected**: nothing says so explicitly (so this is not a bug verdict), but
  `PlayerCharacter.Respawn`'s own comment says "A KO ends the life" and resets the damage tally and
  regen delay for that reason. The disadvantage state of the killing hit is the clearest piece of
  "the last life" that survives.
- **Cause**: `PlayerCharacter.Respawn` (`Character/PlayerCharacter.cs:455-470`) resets position,
  velocity, HP, invulnerability, `DamageTaken`, regen and lava stamps, and
  `HoldingBody`/`HeldVelocity`/`GuardRecoilJumpLocked`. It does not reset `Combat` hitstun, stun,
  hitstop, `Launched`/`Thrown`, guard, or grabbed flags, the action FSM, `ConditionState`, or
  `Body.Launch`.
- **Refutation tried**: checked that the respawn happened (HP jumped back to max on the same frame)
  and that the hitstun is not a new hit (spawn protection suppresses the hurtbox, and HP stays at 5).

### CS-3: Docs say guard needs "no Left/Right"; the game lets you walk while guarding
- **Class**: doc contradiction. **Severity**: low (docs). **Confidence**: high.
- **Repro**: `SweepCombatSpecGuardTests.Probe_GuardWhileWalking`. Shift+Right raises `GuardAction`.
- **Docs**: `CODEBASE_OVERVIEW.md` Action FSM ("`GuardAction` (35/40, Shift held + no L/R)"),
  `Character/Action/MAP.md` ("Shift held, grounded, no L/R, no RMB"),
  `Plans/PLAYER_AGENTS.md` gesture sheet ("Shift held on the ground, no Left/Right").
- **Versus**: `GuardAction`'s header (`Character/Action/DefenseAndGrabActions.cs:9-11`, "movement is
  allowed at half walk speed, with facing locked ... so the player can walk backwards while
  shielding forwards") and `PlayerCharacter.cs:1048-1050`. The code comment looks like the newer
  intent, so the three docs are probably stale.

### CS-4: Guard's stun-escape entry window is 5f in one doc and 0.2s (12f) in another
- **Class**: doc contradiction (stale doc). **Severity**: low. **Confidence**: high.
- **Repro**: `SweepCombatSpecGuardTests.Probe_GuardEntryWindowAfterHit`: after a stab, a held Shift
  raises the guard 4 frames before the last hitstun frame (5 frames of disadvantage left, counting
  the entry frame).
- **Docs**: `Character/Action/MAP.md` ("a 5-frame hit-disadvantage cap") matches the game and the
  code comment ("5f (was 0.2 s / 12f until 2026-11-06)", `DefenseAndGrabActions.cs:41`).
  `Plans/HIT_AIRLOCK_PLAN.md` §3 ("guard may fire once <= 0.2 s of disadvantage remains") is stale.

### CS-5: "Launched is cleared on landing" vs "cleared once Body.Launch is spent"
- **Class**: doc contradiction, with an emergent side. **Severity**: low. **Confidence**: high.
- **Repro**: `SweepCombatSpecInteractionTests.Probe_LaunchedAfterLanding` (stab, throw).
- **Observed**: a grounded stab "launch" never leaves the floor. The victim slides in
  `StandingState` with `Launched` set for about 20 frames, until the slide stops. A dropped throw bounces, and the flag stays
  set for ~30 frames after the first standing frame.
- **Docs**: `CombatState.cs` header and `CODEBASE_OVERVIEW.md` ("cleared on landing or tech")
  vs `Character/Action/MAP.md` ("cleared once `Body.Launch` is spent"). The game does the latter.
- **Why it matters**: `Launched` feeds `Helpless`, which makes the victim ungrabbable (FD
  `GrabAction`). In the cases measured, hitstun (and thrown-hitstun) covered the same window, so I
  found no case where it changed an outcome.

### CS-6: Comments on the parry-charge threshold are stale
- **Class**: doc contradiction (code comment). **Severity**: low. **Confidence**: high.
- **Repro**: `SweepCombatSpecGuardTests.PerfectParry_AbsorbsStab` (output line): perfect-parrying a
  held-swipe stab (BodyDamage 1.14, tile Damage 0.633) absorbs it fully but does not arm the counter.
- **Docs**: the `GuardChargeMaxDamage` comment (`CombatState.cs` ~line 312) says the threshold
  "compares against `Hitbox.Damage` (HP off the victim)" and that "a plain stab (0.75) ... charge[s]".
  CLAUDE.md says `Damage` is the TILE number and HP reads `BodyDamage`. The behaviour (no charge at
  BodyDamage 1.14 while Damage is 0.633) shows the threshold reads body damage. Only the comment is
  wrong. (Whether a stab with no charge stays under 1.0 was not measured: the stab gesture's hold
  charges it.)

### CS-7: `CODEBASE_OVERVIEW.md`'s PlayerCharacter combat paragraph is stale in three places
- **Class**: doc contradiction. **Severity**: low. **Confidence**: high (each number checked against
  the newer source named).
- "Slashes stamp a shorter tail on a connect (`FrameData.*.HitEndLag`) than on a whiff" vs
  `FrameData.cs` ("One fixed EndLag per move ... no hit-confirm recovery discount") and BACKLOG §3
  ("`HitEndLag` has been removed"). Measured: S1's recovery is 20f on hit and on whiff
  (`Hitstop_IsFrameNeutral_ForTheAttacker` output).
- "a throw (0.25 s)" stun vs `CombatState.ThrowStunSeconds` 0.15 ("was 0.25 before the
  2026-12-15 stun cut").
- "A crush stuns (0.33 s)" vs the 2026-12-15 comment that `CrushStunSeconds` was cut by the
  same ~40% (crush not tested).

### CS-8: Overlapping players cannot slash each other
- **Class**: emergent. **Severity**: low. **Confidence**: medium. Not reproduced from a real
  approach, only from an overlapped spawn.
- **Repro**: `SweepCombatSpecProbeTests.Probe_ExactOverlap_Slash`. With both players spawned on the
  same x, they rest 1.6 px apart and are not pushed apart. A's S1 publishes its full window and
  B takes nothing.
- **Why**: the slash capsule starts at the attacker's body edge ("hugs the attacker with no dead
  band", `SlashActions.cs` comment near :355), so a victim whose hurtbox lies inside the attacker's
  body never meets it. AGENTS says bodies stop each other at ~21 px, so this needs a way to end
  up overlapped (a spawn, or a drop onto the opponent). I did not test whether a jump-in can reach
  that overlap.

### CS-9 (observation, not a finding): victim and attacker hitstop are offset by one frame
- Measured by `Hitstop_FreezesBothPlayersEqually` and `Hitstop_IsFrameNeutral_ForTheAttacker`. Both
  players freeze the same number of frames (3 for S1, 4 for the stab), so R22 holds. But the victim
  freezes from the hit frame and the attacker from the frame after, because the attacker reads its
  hitstop from the 1-frame inbox. The attacker publishes one active frame while the victim is
  frozen, and the victim thaws a frame before the attacker. The FSM clock stands still for N-1
  frames of an N-frame hitstop (the hit frame already ran), and frame neutrality holds against that
  measure. Logged for the designer. It does not break any documented rule.

## Requirements that held (regression coverage, green)
R1-R5, R7 (respawn: HP, `DamageTaken` reset, spawn protection), R10-R18, R19 (eviction out of
startup), R20/R41 (slot swap and mirror across six exchange shapes: S1/S1 offset both ways,
stab/stab, stab/S1, S1/stab, S1-S2-S3 string vs S1), R21-R30, R33-R36, R38, R39, R40 (snapshot
/ restore at five points in every scenario), R13 (no hitbox outlives its action in every scenario).
Odd cases checked green on the invariants: floor removed under a grounded attacker mid-slash, F
bar-swap mid-slash, wall-pinned string, an exchange under a low ceiling, pulse multi-segment,
back-to-back players.

## Designer questions (ASSUMED items: what the game does now)
1. **A1, F bar-swap mid-attack.** No effect on the attack. The trace is identical to the run
   without F.
2. **A2, floor destroyed under a grounded slash.** The slash continues in `FallingState`, its
   hitbox still lands, and the attacker falls through.
3. **A3, exact overlap.** No hit either way (CS-8).
4. **A4, multi-segment hit during hitstop.** A pulse's ring is one HitId, so it lands once (one
   HP drop, 0.4).
5. **A5, back to back, click aimed behind.** The ground slash swings the way the player faces
   (hemisphere clamp, as AMAP documents). It does not turn, and the target behind is not hit.
   AGENTS' "a player facing away from the target turns with a slower turn-slash" is true only in
   the air (`AirTurnSlash`). Should a ground click behind you turn you?
6. **A6, guard pressed on the exact frame the hit arrives.** It is a perfect parry (0 damage,
   counter armed). Same result 1 and 2 frames early.
7. **Respawn state (CS-2).** Should a respawn clear hitstun, stun, hitstop, launch, flinch and
   combo state?
8. **Grab on an airborne victim (probe).** It latches a jumping victim (`JumpingState`). Nothing
   documents whether that is intended.
9. **Guard walking (CS-3).** Confirm that walking while guarding is the intended design, so the
   three docs can be corrected.

## Requirements not tested
- R8 (Coop blocks player-on-player): needs a Coop stage. The headless constructor has no `Coop`
  switch.
- R31 (guard re-entry cooldown against mashing): left to the existing unit tests in
  `GuardTests`, not re-tested whole-sim.
- R37 (six struggle slashes break a grab): the struggle-slash test only shows the struggle slash
  fires. Landing six of them inside one hold was not scripted.
- The perfect-window boundary (exact frame 7 vs 8): the private constant is covered by
  `GuardTests`. The sweep only probed well inside (3f) and well outside (14f).
- Hitstun diminishing on the 4th+ hit of a run, stun first-wins and immunity, armor (grounded stab
  and S3 tanking a poke), a guard broken from behind, `GuardRetaliate` vs a held guard, `Burst`,
  `DownAirSlash`, `AirTurnSlash`, `GuardRetaliate` frame data, and a double KO.
- Shipped-config runs: everything ran on code-default tuning. A spot run on
  `ZzzRosterEval.LoadShippedConfigs()` was not done, and the guard/knockback numbers differ there.
