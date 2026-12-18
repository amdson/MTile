# Bug sweep: status and what is left (written 2026-12-18, session ran out of budget)

Branch `bug-sweep`. Rules for any sweep agent: `AGENT_BRIEF.md`. Find only, never fix.

## Merged (findings file → what it covers)
- `FUZZ_FINDINGS.md` (FZ), `FUZZ2_FINDINGS.md` (F2): whole-sim invariant fuzz, two rounds
- `COMBAT_CODE_FINDINGS.md` (CC), `COMBAT_SPEC_FINDINGS.md` (CS), `COMBAT2_FINDINGS.md` (C2), `COMBAT_REQUIREMENTS.md`
- `PHYSICS_FINDINGS.md` (PH), `TERRAIN_FINDINGS.md` (TR), `SIMCORE_FINDINGS.md` (SC), `ENTITY_FINDINGS.md` (EN)
- `RED_BASELINE.md` (RB): every red test in the suite triaged, with a replacement BACKLOG §5 table
- Test audits (suspect tests flagged; 21 deleted in their own commits dc7313b, 05d8d95, 2de80be):
  `COMBAT_TEST_AUDIT.md`, `MOVEMENT_TEST_AUDIT.md`, `TERRAIN_PHYSICS_SIM_TEST_AUDIT.md`

## Merged late (both agents were stopped early; each findings file ends with "Notes for a later session")
- `MOVEMENT_FINDINGS.md` (MV): movement states. Never run: `SweepMoveFuzzTests.Fuzz`
  (`SWEEP_MOVE_SEEDS=40`); never finished: `SweepMoveJumpWindowTests.Sweep` (`SWEEP_MOVE_EXPLORE=1`).
  All on code-default tuning.
- `CORRECTOR_FINDINGS.md` (CR): corrector on generated terrain, shipped configs only.
  CR-1 / MV-2 (solver stops unconverged, Drive +x/-x in different channel slots) is the
  likely root of the mirror asymmetries other parcels saw.

## Still to do
1. Single index `FINDINGS.md`: one row per distinct bug, merging duplicates. Known duplicate
   clusters: hitbox window +1 frame (CS-1, CC-1, C2-1); respawn keeps combat/action state
   (CS-2, CC-2, CC-8, C2-3, C2-4); spikes applied after respawn/DecideMatch (FZ-3, SC-2,
   C2-6, C2-7, F2-7); stage-added P2 has no respawn point (SC-6, C2-8, RB-1); stale 16 px
   stage coordinates (FZ-1, FZ-5, SC-4, SC-5, F2-1, F2-9); entombment and push-out (FZ-2,
   FZ-7, PH-3, PH-4, F2-6: F2-6 is FZ-7's real cause); mass field conservation and spill
   order (TR-7, TR-8, F2-3, F2-4); falling forever (FZ-4, F2-2, F2-8); mirror asymmetry
   (PH-1, PH-2, EN-6, F2-5, C2-13); foam vs spikes (TR-4, C2-11).
2. Owner decisions pending: restore the deleted `CrouchSlash_VsGroundSlash1_...` test or not;
   EN-3 (Hardened: unbreakable or very hard); guard while walking; 7f vs 8f parry; ground
   click behind; grab on a jumping victim; players passing through each other; SC-7
   (checksum covers only position, velocity, HP).
3. Housekeeping: paste RED_BASELINE's table into BACKLOG §5 (owner's file, not edited);
   fix docs/test-group terms naming deleted classes (`Character/MAP.md`,
   `Character/Corrector/MAP.md`, `HardLandingRepro` / `SolverRestEquilibrium` terms);
   check `SweepCombatRollbackTests` restores newest-first (two agents hit false
   divergences restoring oldest-first; the terrain journal only rewinds);
   `GroundFrictionTests.MovementConfig_LoadFromStaleJson` leaks `WalkAccel` 3000 into
   `MovementConfig.Current` (test-order hazard); ~30 green tests with stale 16 px fixtures
   test nothing (rewrite candidates listed in the audits).
4. Coverage never reached: player-vs-entity combat paths, clank edge cases, co-op stages
   and friendly fire, ParkourState, later boss phases, real transports/disconnects,
   shipped-config re-runs of the combat findings (most ran on code defaults).
5. Verification depth: the coordinator checked the cited code for roughly a third of the
   findings (noted per finding in the session reports); the rest rest on the agents'
   failing repro tests alone.
