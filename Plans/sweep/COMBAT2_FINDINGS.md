# Combat sweep, round two — findings

Branch `worktree-agent-aa0372b777af9b26b` (based on `bug-sweep` @ 806e83d). Test prefix
`SweepCombat2`; files in `MTile.Tests/Sweep/`:
`SweepCombat2Rig.cs` (direct-drive two-player rig), `SweepCombat2FrameWindowTests.cs`
(one FrameData table for every attack; replaces the pilot's `SweepCombatSpecFrameDataTests`
and `SweepCombatFrameWindowTests`, both deleted), `SweepCombat2LeadTests.cs` (lead repros),
`SweepCombat2InteractionTests.cs`, `SweepCombat2FuzzTests.cs`.

All runs use **code-default tuning** (no shipped configs loaded); no process-wide static is
mutated. Run: `dotnet test MTile.Tests/MTile.Tests.csproj --no-build --filter
"FullyQualifiedName~SweepCombat2&FullyQualifiedName!~Zzz"` — 70 tests, 47 pass, 23 red, every
red is a finding below.

Classes: **bug** (grounded expectation, failing repro), **emergent** (probably unintended,
probe prints and passes), **design question** (no grounded expectation), **refuted**.

## Summary

| ID | Title | Class | Sev | Repro |
|---|---|---|---|---|
| C2-1 | Hitbox windows vs FrameData, every attack: 13 attacks run `Active+1`, Burst `Active+2`, grab latch `LatchWindow+1`, grab hold `Active+1` | bug | medium | `SweepCombat2FrameWindowTests.EveryAttack_…(row)` (16 red rows), `GrabLatchWindow_IsLatchWindowFramesLong` |
| C2-2 | CC-7 confirmed: an attacker frozen on the frame after its connect loses the connect's recoil | bug | medium | `SweepCombat2LeadTests.ArmoredConnectFrame_AttackerStillGetsItsConnectRecoil` |
| C2-3 | CC-8 confirmed: a void KO respawns with the live attack (old HitId box still published) | bug | medium | `SweepCombat2LeadTests.VoidKoMidAttack_RespawnsWithoutTheLiveAttack` |
| C2-4 | CC-8 confirmed: a void KO while holding a grab respawns still holding the victim | bug | medium | `SweepCombat2LeadTests.VoidKoWhileHolding_RespawnsWithoutTheHold` |
| C2-5 | CC-6 confirmed: crush registrations advance `HitstunChain`, and crush is reachable inside a real string | bug | low | `SweepCombat2LeadTests.CrushInsideAHitstunRun_…` (+ probe `Probe_WallSlamInsideHitstun_ChainCounter`) |
| C2-6 | A spike KO leaves the player dead for a whole frame (spikes resolve after the respawn block) | bug | low–medium | `SweepCombat2LeadTests.SpikeKo_RespawnsInTheSameStep_NotOneFrameLater` |
| C2-7 | Spawn protection does not cover the respawn frame: spikes tick the fresh player through its stale hurtbox | bug | medium | `SweepCombat2LeadTests.RespawnOntoEnemySpikes_SpawnProtectionCoversTheRespawnFrame` |
| C2-8 | A secondary player added by `AddSecondaryPlayer(spawn)` respawns at the world origin | bug | low–medium | `SweepCombat2InteractionTests.SecondaryAddedByApi_RespawnsAtItsOwnStart` |
| C2-9 | Bodies do not stop each other: two players walk straight through each other (doc says ~21 px) | design question (doc vs code) | low | `SweepCombat2LeadTests.Probe_OverlapReachableByMovement_AndSlashThere` |
| C2-10 | CS-8 refuted: overlapping players CAN slash; the box lands while the victim's centre is in front | refuted | — | same probe |
| C2-11 | Foam erases 4 armed enemy spikes (32 meter) for 0.20 meter in 4 frames | emergent / design question | low–medium | `SweepCombat2LeadTests.Probe_FoamOverwritesArmedSpikes_Cost` |
| C2-12 | CC-5 re-measured in the whole sim: perfect parry is 8 frames (ages 0–7) | design question | low | `SweepCombat2InteractionTests.Probe_PerfectParryWindow_Table` |
| C2-13 | Mirror (P0/P1 role-swap) symmetry breaks on contact frames in long bouts | emergent | low | `SweepCombat2FuzzTests.Probe_RoleSwapTrace`, NOTE lines of `Fuzz_CombatInvariantsHold` |
| C2-14 | Struggle maths, throw-regrab, guard-from-behind: behave as documented | negative result | — | `Struggle_BreaksTheGrabOnTheSixthConnect`, `Regrab_DuringThrownHitstun_DoesNotLatch`, `GuardAimedAway_TakesTheFullHit_AndBreaks` (all pass) |
| C2-15 | Fuzz: 24 bouts, 4 terrains — rollback, hit-once-per-HitId, no box outside an action, no stale flag, HP monotone, back to idle: all hold | negative result | — | `SweepCombat2FuzzTests.Fuzz_CombatInvariantsHold` (24 cases, pass) |

---

## C2-1 — Hitbox windows vs FrameData, every attack (one theory, one row per move)

- **Class:** bug. **Severity:** medium (every slash and the kick are live a frame longer than
  their frame data; Burst two frames). **Confidence:** high.
- **Repro:** `SweepCombat2FrameWindowTests.EveryAttack_HitboxWindowAndLengths_MatchFrameData`
  (24 rows; expected counts read from `FrameData` by reflection at test time,
  `ceil(x·60 − 1e-3)`), `GrabLatchWindow_IsLatchWindowFramesLong`; `PrintTable` prints the table.
  Measurement counts only frames on which the action's own clock advanced (hitstop excluded).
- **Grounding:** `FrameData.cs` header: every attack's startup/active/tails live there
  (CLAUDE.md "every attack's startup/active/tails live in FrameData"). CC-1 (round one) found
  this for 6 moves; this is the full table.

| row | startup fd/meas | active fd/meas | total | endlag | verdict |
|---|---|---|---|---|---|
| GroundSlash1 | 5/5 | 3/**4** | 12/12 | 20/20 | +1 |
| GroundSlash2 | 4/4 | 3/**4** | 11/11 | 26/26 | +1 |
| GroundSlash3 | 7/7 | 4/**5** | 17/17 | 24/24 | +1 |
| CrouchSlash | 7/7 | 3/**4** | 14/14 | 16/16 | +1 |
| AirSlash1 | 6/6 | 3/**4** | 12/12 | 14/14 | +1 |
| AirSlash2 | 7/7 | 4/**5** | 14/14 | 16/16 | +1 |
| AirTurnSlash | 7/7 | 3/**4** | 12/12 | 16/16 | +1 |
| DownAirSlash | 10/10 | 4/**5** | 17/17 | 16/16 | +1 |
| DashSlash | 8/8 | 4/**5** | 13/13 | 22/22 | +1 |
| GuardRetaliateAction | 8/8 | 3/**4** | 15/15 | 8/8 | +1 |
| AirWhipKick (+ sweet box) | 6/6 | 5/**6** (sweet 6) | 29/29 | 24/24 | +1 |
| BurstAction (+ charged) | 6/6 | 8/**10** | 26/26 | 18/18 | +2 |
| GrabAction latch window | 6 | 6/**7** (action frames 6–12) | | | +1 |
| GrabAction hold | 6 | 120/**121** after startup (127 total) | | 18/18 | +1 |
| StabAction (plain/sticky/charged) | 11/11 | 7/7 | 36/36 | 24/24 | ok |
| AirHammerAction | 15/15 | 4/4 | 38/38 | 24/24 | ok |
| PulseAction | 12/12 | 18/18 | 42/42 | 24/24 | ok |
| GrabbedSlash | — | — | 10/10 | 9/9 | ok |
| TntSummon tap / full | 8 | charge/release/spawn ok | | 8/8 | ok |

- **Causes:** (1) slashes: inclusive end on an accumulated float clock,
  `TimeInState >= start && TimeInState <= start + active` (`Character/Action/SlashActions.cs:351-353`;
  same shape `HeavyActions.cs:684-685` for the kick); float sums land at or just under the end
  value, so the end frame is live too. Stab/Hammer/Pulse happen to round the other way.
  (2) Burst: the window is `[Startup, FanStartTime + Active]` with `FanStartTime = Startup +
  NearDuration` (2 f) (`HeavyActions.cs` ~1144-1275), i.e. the near stage is added *outside*
  `Active`, although its comment says the near stage is "the first frames of the active window".
  (3) Grab latch: the latch runs in `Update` after the `CheckConditions` that closes the window
  (`DefenseAndGrabActions.cs` ~571-830), so it gets one frame past `LatchEndSeconds`.
  (4) Grab hold: the same float-clock inclusive end on `HoldEndSeconds` over 120 frames.
- **Refutation attempts:** hitstop excluded from the count (GuardRetaliate's 7 frozen frames
  are `z` in the timeline and not counted); startup/total/endlag all match, so the clock itself
  is right; TNT rows pass after fixing my own harness off-by-one.

## C2-2 — CC-7 confirmed: a frozen attacker loses its connect recoil

- **Class:** bug. **Severity:** medium (S3's armored trade is exactly when it fires; any
  attack that connects on a frame its owner is frozen loses its pushback/pogo). **Confidence:** high.
- **Repro:** `ArmoredConnectFrame_AttackerStillGetsItsConnectRecoil` (gap 34, string from f24;
  A stands on B's armed spikes, S1-S2-S3 into B; S3 connects on the frame A's armor tanks a
  spike tick). Observed: recoil credited (−297.6, 0); A's parked velocity (91.6, −22.1) is
  unchanged through the freeze, so the recoil is never applied. **Control** (same string, no
  spikes) prints parked (91.6, 0) → held (−206.0, 0) = parked + recoil.
- **Grounding:** `World/CombatSystem.cs:63`: the attacker reads its inboxes "at the END of its
  next Update (after recoil is applied, so the freeze can't eat the pogo)".
- **Cause:** recoil is read in `ApplyActionForces` (`SlashActions.cs:486`, `HeavyActions.cs:324/898/1326`)
  which `PlayerCharacter.cs:1276` skips while `hitstopFrozen`; the 1-frame inbox is cleared by
  the next `CombatSystem.Apply`. The armor branch of `OnHit` freezes the armored attacker
  immediately (ArmorHitstopSeconds), so the next Update is frozen.
- **Refutation:** melee-vs-melee trades could not produce it (they clank: boxes overlap), so
  the spike tick stands in for "any hit armor tanks on the connect frame"; the control run
  rules out the harness.

## C2-3 / C2-4 — CC-8 confirmed: a non-hit KO keeps the action

- **Class:** bug. **Severity:** medium. **Confidence:** high.
- **C2-3 repro:** `VoidKoMidAttack_RespawnsWithoutTheLiveAttack` — A falls into a pit
  mid-AirSlash1 (HitId 1). Respawn on f77; A is still `AirSlash1` on f77–85 and publishes the
  old HitId's box on f79–82 at the spawn point; then RecoveryAction.
- **C2-4 repro:** `VoidKoWhileHolding_RespawnsWithoutTheHold` — A latches B (f8), the floor
  under A goes, A falls past VoidY and respawns at f56 still in `GrabAction` with `GrabVictim`
  set; B stays `GrabbedState` and is dragged toward A's spawn for the rest of the hold.
- **Grounding:** `PlayerCharacter.Respawn` comment (`PlayerCharacter.cs:452-454`): "reset to a
  clean starting state"; requirement R7 (a KO ends the life). `Respawn` itself clears
  `HoldingBody`, i.e. the code already intends a hold not to survive.
- **Cause:** `PlayerCharacter.Respawn` (`PlayerCharacter.cs:455-470`) resets position, HP and a
  few combat fields but not `_currentAction` / `_actionVars` (HitId, GrabVictim). CC-2
  (round one) is the same function for hitstun/hitstop.

## C2-5 — CC-6 confirmed: crush advances the hitstun chain

- **Class:** bug (code vs its own comment). **Severity:** low. **Confidence:** high.
- **Repro:** unit `CrushInsideAHitstunRun_DoesNotSpendTheStringsFullWindowAllowance`: a 3-hit
  string expires at +64; with one crush between hits it reaches chain 4 and expires at +52.
  Whole-sim probe `Probe_WallSlamInsideHitstun_ChainCounter`: a sticky stab into a wall
  catches (chain 1, f30), the crush registers mid-run (chain 1→2, f31, +0.436 dmg, 12 f slam
  stun), the release hits (2→3, f35), so the next string hit is chain 4 and halved.
- **Grounding:** `CombatState.cs:612-615`: "`chains`: whether this hit counts toward the
  full-window allowance … a self-inflicted crush do[es] not".
- **Cause:** `CombatState.cs:637` increments `HitstunChain` unconditionally; `chains` only
  changes the halving test at :638. Crush calls with `chains: false` (`PlayerCharacter.cs:821,863,884`).

## C2-6 — A spike KO leaves the player dead for a frame

- **Class:** bug (ordering). **Severity:** low–medium. **Confidence:** high.
- **Repro:** `SpikeKo_RespawnsInTheSameStep_NotOneFrameLater` — victim at 0.2 HP on armed
  spikes, clicking: f104 ends with hp −0.05, still in GroundSlash2 with its box out; respawn
  on f105.
- **Grounding:** universal invariant / R7: a KO'd player respawns inside the Step that killed
  it (every hit KO does — `Simulation.cs:754-785` runs right after `_combat.Apply` at :729).
- **Cause:** `_spikes.Apply` (`Simulation.cs:810`) and `_crystals.Apply` (:812) run after the
  respawn block. For one Update the dead player acts, publishes a hurtbox (no `IsAlive`
  check in `PublishHurtboxes`, `PlayerCharacter.cs:213`) and can be hit again
  (`OnHit` has no `IsAlive` check either).

## C2-7 — Spawn protection misses the respawn frame

- **Class:** bug. **Severity:** medium (respawning onto enemy spikes costs 0.25 HP and a 25 f
  hitstun immediately). **Confidence:** high.
- **Repro:** `RespawnOntoEnemySpikes_SpawnProtectionCoversTheRespawnFrame` — P0's spawn is
  covered with P1's armed spikes; P0 is KO'd by P1's S1 at f7 and respawns at f7 with
  hp 4.75, `DamageTaken` 0.25, hitstun 25 (chain 2 — the killing hit's hitstun also
  survived, CC-2), then no further ticks for 20 frames.
- **Grounding:** `Respawn` sets `_hitInvulnRemaining = HitInvulnDuration` (0.4 s) and
  `PublishHurtboxes` suppresses the hurtbox while it runs (`PlayerCharacter.cs:208-215,460`):
  "CombatSystem doesn't even consider hits during the recovery window".
- **Cause:** `SpikeContactSystem.Apply` walks `_hurtboxes`, published at the start of the
  Step before the respawn (`Simulation.cs:709-711`), and tests contact with the body's
  *current* (respawned) position (`World/SpikeContactSystem.cs:92-125`). Crystal waves take the
  same list (`Simulation.cs:812`) — not separately tested. Also `FindSafeRespawn` does not
  avoid enemy spikes.

## C2-8 — `AddSecondaryPlayer(spawn)` respawns at the origin

- **Class:** bug (two code paths disagree). **Severity:** low–medium (debug stages; every
  test harness that KOs P1 — including the pilot's — gets a P1 respawn near (0,0)).
- **Repro:** `SecondaryAddedByApi_RespawnsAtItsOwnStart`: B starts at x 59.2, falls out,
  respawns at (0, 0).
- **Grounding:** `Simulation.cs:770-772`: "Otherwise a dead secondary comes back at its own start."
- **Cause:** `_secondSpawn` (`Simulation.cs:87`) is only written on the Stage path (:557);
  `AddSecondaryPlayer(Vector2 spawn)` (:645-660) doesn't record `spawn`, and the respawn uses
  `_secondSpawn` (:781). Callers: `Stage.cs:610` (training dummy), `ToyDummyStage`,
  `WallDummyStage`, `PlantShowStage`, `TutorialSurfaceStage`, `GroupDShowStage` (some set
  `SecondSpawn` or reset the dummy themselves). My fuzz sets `_secondSpawn` by reflection.

## C2-9 / C2-10 — Overlap (CS-8)

- **C2-9 (design question, doc vs code):** `Plans/PLAYER_AGENTS.md:89` "Two bodies stop each
  other at ~21 px centre-to-centre". Walk-in probe: dx goes 38.4 → −9 at 1 px/frame with no
  stop; dash-through reaches 0.5 px; there is no player–player body collision in
  `Physics/` or `Simulation.cs` (grep). Either the doc is stale or the feature is gone.
- **C2-10 (CS-8 refuted):** S1 started at every 2nd frame of a walk-through lands (0.25) for
  every start whose box comes out while B's centre is in front of A (dx 33.6 … 1.6), and
  whiffs once B is past A's centre (dx ≤ −1.4), which is the hitbox's facing, not a bug.

## C2-11 — Foam erases armed enemy spikes cheaply

- **Class:** emergent / design question. **Severity:** low–medium.
- **Repro:** `Probe_FoamOverwritesArmedSpikes_Cost`: 4 armed P0 spikes (placement 32.0
  meter at `MaterialStrengths.SpikeBuildCost`) erased by P1's Shift+RMB foam in 4 frames for
  0.20 meter. Confirms the audit lead. No written rule either way.

## C2-12 — Perfect-parry window, whole sim (CC-5)

- **Class:** design question (doc says 7 f). `Probe_PerfectParryWindow_Table`: B's S1 vs A
  raising guard k frames before the connect: ages 0–7 parry (8 frames), age ≥ 8 is a chip block,
  guard raised after the connect is hit. Matches CC-5's code reading
  (`age <= FromSeconds(0.12)`, `CombatState.cs` ResolveGuard). Side note: a block's hitstop
  pushes `GuardStartFrame` forward (`CombatState.cs:694`), so reading the age off the state
  after a block under-reports it.

## C2-13 — Mirror symmetry breaks on contact frames (emergent)

- **Class:** emergent. **Severity:** low. **Confidence:** medium (cause not located).
- In 12 of 24 fuzz bouts the role-swapped, mirrored run diverges. Discrete divergence is always
  preceded by a kinematic difference that appears on a single contact frame with identical
  prior state (to print precision): e.g. flat, turtle#1 vs rusher, f111: a stunned player
  landing gets vx −35.56 vs −36.35 mirrored (all earlier frames equal); by f118 one side is
  Standing, the other Falling. Corner bouts show the same on wall contact.
  `Probe_MirroredLanding_VelocityAsymmetry` (plain neutral landings, 48 launches) shows **no**
  asymmetry, so the source is in the stunned/launched landing or wall-contact path, not basic
  integration. The scripted pilot `RoleSwap_IsMirrorSymmetric` (17 gestures, 120 f) still passes.
- Not failed in the fuzz (reported as NOTE lines) because `2·MidX − x` is itself inexact.

## C2-14 — Interactions that behave as written (negative results)

- Struggle: 6 connecting `GrabbedSlash`es break a grab (`Character/Action/MAP.md:91`); the
  comments saying "the 3rd" (`SlashActions.cs:1166`, `DefenseAndGrabActions.cs:590-592`) are
  stale, as MAP already says. Mashing at 1 click / 4 f gives one connect per 20 f, so the
  6th lands well inside the 120 f hold.
- Throw then immediate regrab never latches a victim in thrown hitstun.
- Guard facing away (facing locks to entry): a hit from behind takes full S1 damage and breaks
  the guard. (A first version of this test aimed the cursor away while still facing B; the
  aim clamps to the facing hemisphere, so that was a block — documented behaviour.)

## C2-15 — Fuzz (item 4)

Two personality generators (rusher: closes, strings, stabs, grabs, air; turtle: holds
40–60 px, guards/parries, punishes), gestures from the PLAYER_AGENTS sheet, mirrored about self
so the generator is mirror-equivariant. Terrains (all symmetric): flat, walls ±8 tiles, an
8-tile box (corner), 4-tile ceiling. 3 pairings × 2 seeds × 4 terrains = 24 bouts of 900
frames + 300 neutral frames.

Per-frame checks, all **pass**: rollback (restore every third snapshot, newest first, replay
120 f; Checksum + every player field bit-identical); one HitId connects on a victim on one
frame only; no body hitbox from a player in Null/RecoveryAction; no hitstun/stun/hitstop/grabbed
flag set > 1 f past its expiry; HP never rises except by regen or respawn; nobody ends a frame
dead; both players idle and flag-free after 300 neutral frames.

Coverage (sum over 24 bouts): actions GroundSlash1–3, CrouchSlash, AirSlash1/2, AirTurnSlash,
DownAirSlash, DashSlash, AirWhipKick, AirHammer, Stab, Pulse, Grab, GrabbedSlash, Guard,
GuardRetaliate. Outcomes: hit 306, launch 119, clank 39, parry 26, grabbed 25, thrown 24,
block+chip 18, KO 4, trade 1, **tech 0**, plain (chipless) block 0.

Harness lesson worth keeping: restoring a *later* snapshot after an earlier one fails the
terrain checksum (the terrain journal only rewinds). That is not a game bug — RollbackSession
only restores backwards — but a rollback test must restore newest-first.

---

## Not covered

- Clank edge cases: two boxes sharing a HitId (publish order), clank after one side already
  connected, three-party clank with an entity.
- Sticky-stab catch then eviction before the release frame.
- GuardRetaliate follow-ups and re-guard after a parry; guard raised during hitstop (code:
  `CombatState.cs:754` defers the start to hitstop end — not tested).
- Hitstun decay on the 4th+ hit in a real string (unit-level only via C2-5), stun immunity,
  armor outside S3, double KO on one frame, co-op friendly fire, seed-bar/block-bar swap
  with a buffered input, all player-vs-entity paths (entity victim once-per-HitId, hitstop,
  knockback, launch; entity attacker vs guard/parry/armor).
- Audit leads: charging stab cancelling into parry on a 2-frame reaction; kerb vs crystal
  wave; walk-in vs plant channel.
- Enemy `ActionSpec` frame windows (half-open `[W, W+A)`).
- Tech (0 occurrences in the fuzz) and Burst/TNT in the fuzz gesture set.

## Could not verify

- C2-13's root cause (which contact path is asymmetric).
- Whether C2-7 also hits through crystal waves (same hurtbox list, untested).
- Whether the second spike tick a dead player can take in C2-6's dead frame changes anything
  beyond `DamageTaken` (which the respawn then resets).
- Shipped-config behaviour: everything ran on code-default tuning.
