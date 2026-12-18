# Terrain / physics / simcore test audit (plus the combat-group classes the pilot skipped)

Base commit `806e83d` (bug-sweep head). This audit repeats the method, categories and table format of
[COMBAT_TEST_AUDIT.md](COMBAT_TEST_AUDIT.md).

**Scope.** Every test class that `scripts/test-group.py` matches at the class level (namespace + class
name) for the `terrain`, `physics` and `simcore` groups. Added to that: the `combat`-group classes the
pilot left out:
- plants (`Plant*`, `TutorialBlight`);
- every enemy type, including `Fighter*` and the spawner;
- impact, KO/HUD, presentation, audio, telegraph;
- tutorial;
- the combat-named overlay/clip-binding classes.

A class that also sits in movement/corrector (`Avalanche*`, `*Fluid*`, `SproutLiftJump`,
`CorrectorSnapshot`) is audited here.

**Out of scope:**
- `Bot*`, `Zzz*`, and `MTile.Tests/Sweep/`;
- the pilot's 30 files;
- animation-group classes (`TerrainNoPen*`, `NoPenetrationSolver`, `SlashComboPresentation`);
- classes matched only through a METHOD name. A term such as `Block` or `World` in a method name pulls
  single methods of movement/animation classes into these groups: `ArcJumpState`, `Ledge*`, `Lattice*`,
  `CharacterAnimator`, `LongLmbReleaseSlash`, `FighterGuardShove`'s cousins and so on. Their owners
  audit them.
  - `LongLmbReleaseSlashTests` (8 results) is a player-combat class that neither audit covers. Pick it
    up with the next combat pass.

**Method.** Each `[Fact]`/`[Theory]` got exactly one category, the pilot's seven plus SUSPECT-STALE:
- **SUSPECT-STALE:** tests of removed or dead machinery, and fixtures written for 16 px tiles that no
  longer reach their scenario at `TileSize` 11.
- **SUSPECT-VACUOUS** also covers setup that dodges the real path: a spawn inside solid terrain, a
  stage built without its boot path, or an early `return` that passes.

Twelve Opus classifiers each read 59 to 141 methods in full, with the docs, MAP.md files and
`git log -p`. Their tables are the appendix, verbatim. The auditor:
- re-read the source of every high-confidence row before deleting;
- downgraded two of those rows;
- held back the high-confidence STALE rows whose claim is a real regression or invariant (see
  "Deletion rules").

**Colour.** Colour comes from one `scripts/test-group.py terrain physics simcore combat` run on
`806e83d`: **2172 passed / 79 failed / 9 skipped (2260)**, 7 m 39 s on a loaded machine. In scope there
were 22 failed and 6 skipped test results (Theory rows counted separately). The `red` column of every
table gives the colour, and whether BACKLOG §5 names the test.

## Totals

| Measure | Count |
|---|---|
| Methods in scope (Theory = 1) | 1193, in 157 files / 171 classes |
| Kept | 1085: 315 invariant, 716 documented, 54 regression |
| Suspect | 108: 31 pinned-number, 5 snapshot, 20 assumed-design, 18 vacuous, 34 stale |
| Suspects with high confidence | 27: 11 vacuous, 16 stale |
| Deleted (separate commit 2de80be) | 7 methods (5 `[Fact]` + 2 `[Theory]` with 14 rows = 19 test results). Re-run after deletion: 2153 passed / 79 failed / 9 skipped (2241); no surviving test changed colour |
| Rewrite candidates | 32 (20 pinned numbers with a legitimate relation + 12 high-confidence stale fixtures guarding a real claim) |
| Flagged only | 69: 7 red now, 4 skipped, 5 named in §5 though green, the rest medium/low |

Compared with the pilot (52 of 264 suspect), this area is much cleaner: 108 of 1193 are suspect. Two
earlier passes explain most of the difference:
- commit 87bd7dd ("Plant tests: assert rules, not tuning") stripped feel numbers from the plant
  files;
- the Fighter framework was written test-first against `Plans/FIGHTER_DESIGN_PLAN.md` §9's named
  gates.

The suspects cluster in old whole-sim scenario files that predate the 16→11 px tile change.

## Deletion rules (as applied)

- **Deleted:** high-confidence SNAPSHOT / ASSUMED-DESIGN / VACUOUS / STALE rows that are green, not
  `Skip`ped, and not named in BACKLOG §5, after the auditor re-read the source.
- **Not deleted at high confidence:**
  - **Red, skipped or §5-listed rows.** `SandImpactDamageTests.StoneCenter_SandSides_…` (skip, §5),
    `OneBlockTriggerSweepTests` (skip, §5) and `SimulationTests.HoldSpaceRight_CoveredJumpOutOfTunnel`
    (red, §5) are flagged for the red-triage agent.
  - **High-confidence STALE fixtures whose claim is a real regression or invariant.** These pass only
    because a 16 px spawn now starts inside solid terrain or misses the obstacle, so today they prove
    nothing. Their names still record fixed bugs, and the claims are invariants (no phasing through a
    wall, a vault does not stick, a growing sprout pushes a body out). Rebuilding the fixture on
    `Chunk.TileSize` recovers a real test, which is worth more than deleting it. This is the
    STALE-geometry analogue of "pinned number with a legitimate relation: rewrite, leave alone". The
    12 rows:
    - `SimulationTests` ×7: the "vault does not stick" family plus `HoldRight_TallWall_…`;
    - `PhysicsTests` ×2;
    - `SproutPushTests` ×3.
  - **`SandImpactDamageTests.WalkingOnSand_NoBreaksAlongTheWay`** (vacuous by setup: it spawns below
    the platform). Its claim is BACKLOG 1.9 ("normal movement should never break blocks"), so it is
    kept as a rewrite candidate.
  - **`ExposedCornerEdgeSelectionTests.LowerCorner_WideSlab_*` ×2.** The classifier called these STALE
    because `ExposedLowerCornerChecker` has no sim caller (Character/MAP.md:95). The checker still
    exists and these are correct contract tests for it. They should go with the checker or not at all,
    so they were downgraded to medium and kept.
  - **`TraceExportTests` ×2.** They assert nothing, but they are the CSV exporter for
    `notebooks/anim_traces.ipynb`. They should move to a `Zzz` harness, not be deleted.
- **Pinned numbers** were never deleted.

## Counts per class

| File | Class | Methods | INV | DOC | REG | PINNED | SNAP | ASSUMED | VACUOUS | STALE |
|---|---|---|---|---|---|---|---|---|---|---|
| `PlantBlockEaterTests.cs` | PlantBlockEaterTests | 11 | 3 | 7 | 0 | 1 | 0 | 0 | 0 | 0 |
| `Sim/PlantChannelTests.cs` | PlantChannelTests | 10 | 1 | 9 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PlantLifecycleTests.cs` | PlantLifecycleTests | 8 | 3 | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PlantRulesTests.cs` | PlantRulesTests | 11 | 0 | 10 | 0 | 0 | 0 | 0 | 1 | 0 |
| `Sim/PlantSeedBarTests.cs` | PlantSeedBarTests | 6 | 1 | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PlantSiegeBlastTests.cs` | PlantSiegeLanceTests (6) + PlantSiegeBodyTests (7) | 13 | 2 | 11 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PlantSiegePodTests.cs` | PlantSiegePodTests | 15 | 2 | 11 | 0 | 0 | 0 | 1 | 1 | 0 |
| `Sim/PlantSnapperTests.cs` | PlantSnapperTests | 9 | 1 | 8 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PlantSpitterTests.cs` | PlantSpitterTests | 10 | 2 | 8 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PlantThornTests.cs` | PlantThornTileTests (11) + PlantThornCombatTests (5) | 16 | 5 | 11 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TutorialBlightTests.cs` | TutorialBlightTests | 9 | 3 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/AspidEnemyTests.cs` | AspidEnemyTests | 4 | 1 | 2 | 0 | 1 | 0 | 0 | 0 | 0 |
| `Sim/BirdCliffStageTests.cs` | BirdCliffStageTests | 11 | 3 | 8 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/CreatureStunCombatTests.cs` | CreatureStunCombatTests | 4 | 0 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/DiveBirdTests.cs` | DiveBirdTests | 12 | 1 | 6 | 0 | 0 | 0 | 5 | 0 | 0 |
| `Sim/EnemySpawnerTests.cs` | EnemySpawnerTests | 10 | 7 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FrogEnemyTests.cs` | FrogEnemyTests | 10 | 1 | 9 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/GauntletEnemyTests.cs` | GauntletEnemyTests | 11 | 1 | 6 | 3 | 0 | 0 | 1 | 0 | 0 |
| `Sim/HopshotEnemyTests.cs` | HopshotEnemyTests | 4 | 1 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PrismEnemyTests.cs` | PrismEnemyTests | 6 | 1 | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PulserEnemyTests.cs` | PulserEnemyTests | 4 | 0 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/QuillbackEnemyTests.cs` | QuillbackEnemyTests | 15 | 2 | 10 | 1 | 2 | 0 | 0 | 0 | 0 |
| `Sim/SpearmanEnemyTests.cs` | SpearmanEnemyTests | 6 | 1 | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/StormcallerEnemyTests.cs` | StormcallerEnemyTests | 15 | 2 | 13 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TemplateEnemyTests.cs` | TemplateEnemyTests | 2 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/WardenEnemyTests.cs` | WardenEnemyTests | 4 | 1 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/WarlordEnemyTests.cs` | WarlordEnemyTests | 5 | 1 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/WizardEnemyTests.cs` | WizardEnemyTests | 3 | 1 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ZeusBlindFireTests.cs` | ZeusBlindFireTests | 8 | 0 | 7 | 0 | 0 | 0 | 0 | 1 | 0 |
| `Sim/ZeusHillTests.cs` | ZeusHillTests | 7 | 1 | 5 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterActionSpecTests.cs` | FighterActionSpecTests | 5 | 1 | 3 | 0 | 1 | 0 | 0 | 0 | 0 |
| `Sim/FighterArenaRulesTests.cs` | FighterArenaRulesTests | 5 | 0 | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterArenaTests.cs` | FighterArenaTests | 5 | 2 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterBlockActionTests.cs` | FighterBlockActionTests | 7 | 1 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterCombatTests.cs` | FighterCombatTests | 7 | 1 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterCompetitionTests.cs` | FighterCompetitionTests | 11 | 4 | 7 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterCostTests.cs` | FighterCostTests | 20 | 2 | 18 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterDashMineTests.cs` | FighterDashMineTests | 12 | 1 | 10 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterDeterminismTests.cs` | FighterDeterminismTests | 7 | 1 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterForgeTests.cs` | FighterForgeTests | 4 | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterGauntletStageTests.cs` | FighterGauntletStageTests | 5 | 2 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterGuardShoveTests.cs` | FighterGuardShoveTests | 12 | 1 | 11 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterLeagueSampleTests.cs` | FighterLeagueSampleTests | 4 | 3 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterLeagueTests.cs` | FighterLeagueTests | 3 | 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterPackageTests.cs` | FighterPackageTests | 7 | 3 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterPerceptionTests.cs` | FighterPerceptionTests | 6 | 1 | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterRandomTests.cs` | FighterRandomTests | 7 | 5 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterRatingTests.cs` | FighterRatingTests | 4 | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterRecordTests.cs` | FighterRecordTests | 4 | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FighterRollbackKillTests.cs` | FighterRollbackKillTests | 3 | 0 | 0 | 3 | 0 | 0 | 0 | 0 | 0 |
| `Animation/ActionAimSolverTests.cs` | ActionAimSolverTests | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Animation/ActionOverlayTests.cs` | ActionOverlayTests | 14 | 4 | 9 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Animation/ClipBindingTests.cs` | ClipBindingTests | 6 | 0 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Animation/ClipBindingsTests.cs` | ClipBindingsTests | 9 | 7 | 0 | 0 | 1 | 1 | 0 | 0 | 0 |
| `Presentation/AudioMixerAndPolicyTests.cs` | AudioMixerAndPolicyTests | 24 | 3 | 15 | 1 | 2 | 0 | 3 | 0 | 0 |
| `Presentation/AudioVolumeTests.cs` | AudioVolumeTests | 6 | 2 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Presentation/BlockBreakCombatEffectsTests.cs` | BlockBreakCombatEffectsTests | 11 | 8 | 0 | 0 | 2 | 0 | 1 | 0 | 0 |
| `Presentation/CombatEffectsPolishTests.cs` | CombatEffectsPolishTests | 12 | 0 | 11 | 0 | 1 | 0 | 0 | 0 | 0 |
| `Presentation/TelegraphListTests.cs` | TelegraphListTests | 11 | 8 | 1 | 0 | 0 | 0 | 2 | 0 | 0 |
| `Sim/PresentationEventLogTests.cs` | PresentationEventLogTests | 4 | 2 | 0 | 2 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ImpactCraterTests.cs` | ImpactCraterTests | 8 | 3 | 2 | 1 | 2 | 0 | 0 | 0 | 0 |
| `Sim/KoAndHudFeedbackTests.cs` | KoAndHudCombatFeedbackTests | 10 | 3 | 5 | 0 | 1 | 1 | 0 | 0 | 0 |
| `Sim/PlayerImpactByVelocityTests.cs` | PlayerImpactByVelocityTests | 12 | 0 | 8 | 0 | 4 | 0 | 0 | 0 | 0 |
| `Sim/RunningOverUnderImpactTests.cs` | RunningOverUnderImpactTests | 6 | 0 | 2 | 0 | 0 | 0 | 0 | 2 | 2 |
| `Sim/SandImpactDamageTests.cs` | SandImpactDamageTests | 6 | 0 | 0 | 0 | 0 | 0 | 0 | 5 | 1 |
| `Sim/TutorialDuelTests.cs` | TutorialDuelTests | 5 | 2 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TutorialDummyTests.cs` | TutorialDummyTests | 10 | 1 | 9 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TutorialGateTests.cs` | TutorialGateTests | 8 | 1 | 7 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TutorialStageTests.cs` | TutorialStageTests | 7 | 4 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TutorialTrapTests.cs` | TutorialTrapTests | 6 | 2 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `TutorialMarkerTests.cs` | TutorialMarkerTests | 8 | 2 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `BlockEruptionTests.cs` | BlockEruptionTests | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Presentation/BlockBuildBrushAndTurfTests.cs` | BlockBuildBrushAndTurfTests | 6 | 0 | 4 | 0 | 1 | 1 | 0 | 0 | 0 |
| `Sim/BlockChargeTests.cs` | BlockChargeTests | 10 | 1 | 8 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockClodSelfDamageTests.cs` | BlockClodSelfDamageTests | 7 | 1 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockClodTerrainTests.cs` | BlockClodTerrainTests | 10 | 1 | 2 | 7 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockCombatTntExplosiveTests.cs` | BlockCombatTntExplosiveTests | 13 | 1 | 10 | 0 | 2 | 0 | 0 | 0 | 0 |
| `Sim/BlockOwnershipTests.cs` | BlockOwnershipTests | 9 | 2 | 7 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockPaintTests.cs` | BlockPaintTests | 4 | 1 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockPeelTests.cs` | BlockPeelTests | 14 | 0 | 13 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockSproutOrderTests.cs` | BlockSproutOrderTests | 9 | 1 | 8 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockStrokeSweepTests.cs` | BlockStrokeSweepTests | 2 | 0 | 0 | 2 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockThrowTests.cs` | BlockThrowTests | 19 | 1 | 6 | 2 | 0 | 0 | 1 | 0 | 9 |
| `Sim/BlockThrowWallStrikeTests.cs` | BlockThrowWallStrikeTests | 1 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 |
| `FoamDecayTests.cs` | FoamDecayTests | 2 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ChargedBlastTests.cs` | ChargedBlastTests | 7 | 2 | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ChargedBlockUseTests.cs` | ChargedBlockUseTests | 7 | 0 | 7 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/EruptionPillarTests.cs` | EruptionPillarTests | 2 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ExposedCornerEdgeSelectionTests.cs` | ExposedCornerEdgeSelectionTests | 9 | 0 | 3 | 4 | 0 | 0 | 0 | 0 | 2 |
| `Sim/HardenedBlockTests.cs` | HardenedBlockTests | 7 | 1 | 5 | 0 | 0 | 0 | 0 | 0 | 1 |
| `Sim/OneBlockTriggerSweepTests.cs` | OneBlockTriggerSweepTests | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 0 |
| `Sim/SproutCrushTests.cs` | SproutCrushTests | 4 | 2 | 0 | 1 | 0 | 0 | 0 | 0 | 1 |
| `Sim/SproutGraphTests.cs` | SproutGraphTests | 9 | 2 | 6 | 0 | 0 | 0 | 0 | 0 | 1 |
| `Sim/SproutLiftJumpTests.cs` | SproutLiftJumpTests | 8 | 0 | 8 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SproutPushTests.cs` | SproutPushTests | 4 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 3 |
| `Sim/SproutSpeedTests.cs` | SproutSpeedTests | 4 | 1 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TileMassFieldTests.cs` | TileMassFieldTests | 3 | 0 | 1 | 2 | 0 | 0 | 0 | 0 | 0 |
| `Drawing/TerrainLayerRenderTests.cs` | TerrainLayerRenderTests | 9 | 2 | 7 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Drawing/TerrainLeafAlphaTests.cs` | TerrainLeafAlphaTests | 3 | 1 | 1 | 0 | 1 | 0 | 0 | 0 | 0 |
| `Sim/TerrainBlendAndThornTests.cs` | TerrainBlendAndThornTests | 6 | 1 | 0 | 0 | 3 | 0 | 2 | 0 | 0 |
| `Sim/TerrainCreativeLayerTests.cs` | TerrainCreativeLayerTests | 4 | 1 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TerrainFluidTests.cs` | TerrainFluidTests | 20 | 6 | 14 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TerrainForestTrunkTests.cs` | TerrainForestTrunkTests | 2 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TerrainGroupDShowTests.cs` | TerrainGroupDShowTests | 3 | 2 | 0 | 0 | 0 | 1 | 0 | 0 | 0 |
| `Sim/TerrainLayerBuildTests.cs` | TerrainLayerBuildTests | 4 | 0 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TerrainLayerCombatTests.cs` | TerrainLayerCombatTests | 15 | 0 | 13 | 2 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TerrainLayerRollbackTests.cs` | TerrainLayerRollbackTests | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TerrainLivingRootRotLavaTests.cs` | TerrainLivingRootRotLavaTests | 13 | 3 | 7 | 0 | 0 | 0 | 3 | 0 | 0 |
| `Sim/TerrainMenuStageTests.cs` | TerrainMenuStageTests | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TerrainRollbackTests.cs` | TerrainRollbackTests | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TerrainZLayerTests.cs` | TerrainZLayerTests | 22 | 6 | 16 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Animation/DenseTerrainScrubTests.cs` | DenseTerrainScrubTests | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Animation/FixedPointSolverTests.cs` | FixedPointSolverTests | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Animation/OpenTailLoopTests.cs` | OpenTailLoopTests | 9 | 6 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Animation/QrStepTests.cs` | QrStepTests | 2 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Animation/SeamGuardTests.cs` | SeamGuardTests | 5 | 3 | 1 | 1 | 0 | 0 | 0 | 0 | 0 |
| `PhysicsTests.cs` | PhysicsTests | 8 | 6 | 0 | 0 | 0 | 0 | 0 | 0 | 2 |
| `Sim/ECS/WorldTests.cs` | WorldTests | 13 | 11 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/HighSpeedTunnelingTests.cs` | HighSpeedTunnelingTests | 3 | 0 | 0 | 3 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PhysicsContactImpulseTests.cs` | PhysicsContactImpulseTests | 2 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PhysicsLaunchTests.cs` | PhysicsLaunchTests | 7 | 1 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SwimmingFluidTests.cs` | SwimmingFluidTests | 20 | 2 | 16 | 1 | 1 | 0 | 0 | 0 | 0 |
| `Sim/AvalancheForecastTests.cs` | AvalancheForecastTests (2) + ZzzAvalancheForecastCost (1) | 2 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/AvalancheOrderingTests.cs` | AvalancheOrderingTests | 4 | 1 | 2 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/AvalancheRideTests.cs` | AvalancheRideTests | 9 | 2 | 3 | 1 | 1 | 0 | 0 | 2 | 0 |
| `Sim/AvalancheWallTests.cs` | AvalancheWallTests | 9 | 1 | 8 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/ForestWorldTests.cs` | ForestWorldTests | 10 | 5 | 4 | 0 | 1 | 0 | 0 | 0 | 0 |
| `Sim/GardenStageWorldTests.cs` | GardenStageWorldTests | 5 | 2 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/InfiniteTerrainTests.cs` | InfiniteTerrainTests | 15 | 11 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/LevelWriterTerrainTests.cs` | LevelWriterTerrainTests | 2 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SpikeOverlayCrystalTests.cs` | SpikeOverlayCrystalTests | 8 | 3 | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SpikeOverlayCrystalWaveTests.cs` | SpikeOverlayCrystalWaveTests | 14 | 1 | 12 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SpikeOverlayRotTests.cs` | SpikeOverlayRotTests | 12 | 2 | 9 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SpikeOverlayTests.cs` | SpikeOverlayTests | 17 | 3 | 14 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Animation/TraceExportTests.cs` | TraceExportTests | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 2 | 0 |
| `ConfigLayoutTests.cs` | ConfigLayoutTests | 4 | 0 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `LobbyHelloTests.cs` | LobbyHelloTests | 8 | 7 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `LobbyStageCatalogTests.cs` | LobbyStageCatalogTests | 2 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/CorrectorSnapshotTests.cs` | CorrectorSnapshotTests | 2 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/InputCodecTests.cs` | InputCodecTests | 4 | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/MatchRollbackTests.cs` | MatchRollbackTests | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/MatchRulesSimulationTests.cs` | MatchRulesSimulationTests | 9 | 1 | 8 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/NetSoakTests.cs` | NetSoakTests | 4 | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/PullPointSnapshotTests.cs` | PullPointSnapshotTests | 3 | 3 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/RollbackHarnessTests.cs` | RollbackHarnessTests | 9 | 7 | 0 | 2 | 0 | 0 | 0 | 0 | 0 |
| `Sim/RollbackNetSweepTests.cs` | RollbackNetSweepTests | 4 | 4 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/RtcConnectionTests.cs` | RtcConnectionTests | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SimulationCameraViewTests.cs` | SimulationCameraViewTests | 15 | 2 | 13 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SimulationInputTakeTests.cs` | SimulationInputTakeTests | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/SimulationTests.cs` | SimulationTests | 16 | 0 | 1 | 1 | 2 | 0 | 0 | 0 | 12 |
| `Sim/SnapshotRoundTripTests.cs` | SnapshotRoundTripTests | 5 | 4 | 0 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/StageSaverTests.cs` | StageSaverTests | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TwoPlayerStepTests.cs` | TwoPlayerStepTests | 8 | 4 | 0 | 1 | 1 | 1 | 0 | 1 | 0 |
| `Presentation/IslandStageBackdropTests.cs` | IslandStageBackdropTests | 5 | 0 | 5 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/CoopModeTests.cs` | CoopModeTests (6) + CoopLegacyEnemyTargetTests (3) | 9 | 2 | 6 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/DepthsDeterminismTests.cs` | DepthsDeterminismTests | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/DepthsLayoutTests.cs` | DepthsLayoutTests | 7 | 2 | 4 | 0 | 0 | 0 | 0 | 1 | 0 |
| `Sim/DepthsStageTests.cs` | DepthsStageTests | 9 | 2 | 6 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/DuelStageTests.cs` | DuelStageTests | 4 | 0 | 3 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/FracturedIslandStageTests.cs` | FracturedIslandStageTests | 6 | 2 | 4 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/GauntletStageTests.cs` | GauntletStageTests | 3 | 1 | 1 | 0 | 0 | 0 | 0 | 1 | 0 |
| `Sim/HoverTargetStageTests.cs` | HoverTargetStageTests | 3 | 1 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/IslandStageTests.cs` | IslandStageTests | 7 | 3 | 3 | 0 | 0 | 0 | 1 | 0 | 0 |
| `Sim/PracticeBallTests.cs` | PracticeBallTests | 2 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/TrainingStageTests.cs` | TrainingStageTests | 2 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/WallDummyStageTests.cs` | WallDummyStageTests | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| **Total** | | **1193** | **315** | **716** | **54** | **31** | **5** | **20** | **18** | **34** |

## Every SUSPECT

Sorted: deleted first, then by confidence. `red` column: today's colour and whether BACKLOG §5 names the test.

| file:line | method | kind | conf | red | assertion | reason | action |
|---|---|---|---|---|---|---|---|
| `MTile.Tests/Sim/DepthsLayoutTests.cs:165` | DumpAscii | VACUOUS | high | no | (no assertion; `output.WriteLine(DepthsLayout.ToAscii(m))`) | Debug dump that asserts nothing. A builder crash is already covered by every other test in the class. | **deleted** |
| `MTile.Tests/Sim/PlantRulesTests.cs:110` | UnbuiltSeeds_AreRefused_AsNotImplemented | VACUOUS | high | no | `foreach (var k in …Where(k => !SeedPlanting.IsImplemented(k))) Assert.Equal(PlantVerdict.NotImplemented, …)`; `Assert.Empty(Plants(sim))` | `IsImplemented` is true for all five SeedKinds (Entities/Plants/SeedPlanting.cs:17-25), so the loop body never runs and the remaining `Assert.Empty` is trivially true. Scaffolding from M0/M1 | **deleted** |
| `MTile.Tests/Sim/RunningOverUnderImpactTests.cs:224` | RunningUnder_SandProtrusion_InvestigationOnly | VACUOUS | high | no | `_out.WriteLine($"Sand under: {r.Broken.Count} cells broke. (informational; no assert)")` | No assertion at all. | **deleted** |
| `MTile.Tests/Sim/SandImpactDamageTests.cs:100` | SandPlatform_PlayerDropStraightDown_ReportBreaks | VACUOUS | high | no | `Report("sand drop straight down", broke, residual)` | No assertion; diagnostic logging only. Stale 16 px geometry. | **deleted** |
| `MTile.Tests/Sim/SandImpactDamageTests.cs:169` | SingleSandCellInStoneField_PlayerDropOnIt_ReportBreaks | VACUOUS | high | no | `Report("single sand at (10,20), drop centered", …)` | No assertion ("Diagnostic / observational only"). It also lands on column 15, not the sand cell. | **deleted** |
| `MTile.Tests/Sim/SandImpactDamageTests.cs:195` | SandPlatform_PlayerDropHeightSweep_ReportBreaks (Theory x8) | VACUOUS | high | no | `Report($"h={dropHeight}", broke, residual)` | No assertion. The comment says "6 sec @ 30fps" (stale step). The 20, 40 and 80 px rows spawn at y 300/280/240, so the first two start below the floor and the third inside it (220–275). | **deleted** |
| `MTile.Tests/Sim/SandImpactDamageTests.cs:218` | StoneCenter_SandSides_HeightSweep_ReportLeaks (Theory x6) | VACUOUS | high | no | `if (leaked.Count > 0) _out.WriteLine("  !! LEAKED …")` | It logs leaks and never asserts. Stale geometry as in line 118. | **deleted** |
| `MTile.Tests/Animation/TraceExportTests.cs:26` | Export_SimDriven_HoldRightFlat | VACUOUS | high | no | (no Assert; `Save("holdright_flat.csv", csv)`) | A standing CSV-export tool for notebooks/anim_traces.ipynb that asserts nothing. Don't delete the tool: move it to a `Zzz*` or tool harness so it stops counting as a test. | flagged (a CSV export tool for notebooks/anim_traces.ipynb; move to a Zzz harness rather than delete) |
| `MTile.Tests/Animation/TraceExportTests.cs:60` | Export_ConstantVelocity (Theory x2) | VACUOUS | high | no | (no Assert; `Save($"constant_{label}_{(int)vx}.csv", csv)`) | Same: an export tool with no assertion. It also writes `.probe/traces/` on every full run. | flagged (a CSV export tool for notebooks/anim_traces.ipynb; move to a Zzz harness rather than delete) |
| `MTile.Tests/PhysicsTests.cs:190` | HexagonMovingLeftIntoGame1SolidWall_ShouldNotPhase | STALE | high | no | `Assert.True(body.Position.X >= -222f, ...)` | The geometry assumes 32px tiles ("wall at X = -256", "-512 + 256"), and 59ddb62 did not rebuild this test. At TileSize=11 the cx=-2 chunk is all solid over X∈[-352,-176], so the hex at (-200,-200) already overlaps solid at frame 0. The -222 bound refers to a wall that no longer exists, so the test passes without testing anything. | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/PhysicsTests.cs:227` | HexagonMovingLeftWhileOnGround_ShouldNotPhaseThroughWall | STALE | high | no | `Assert.True(body.Position.X >= 80f, ...)` | The comment says "16×16 tiles (16 px each)" and 59ddb62 did not rebuild it. At TS=11 the floor row 15 is Y∈[165,176], but the hex spans Y∈[160,240], so it starts buried in the floor. The wall's right edge is 33, not 48, so a correct rest would be X≈67.6 and fail `>= 80`. The test passes only because the buried body never reaches the wall. | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/ExposedCornerEdgeSelectionTests.cs:172` | LowerCorner_WideSlab_FromRight_PicksRightEdge | STALE | high | no | `Assert.Equal(slabRight, corner.InnerEdge.X)` | `ExposedLowerCornerChecker` has no sim caller (Character/MAP.md:95, "Dead or near-dead … tests only"; grep confirms that `TryGetExposedLowerCorner` is uncalled). The test only covers dead code. | flagged (downgraded to medium by auditor: the checker still exists; delete it and these together or not at all) |
| `MTile.Tests/Sim/ExposedCornerEdgeSelectionTests.cs:291` | LowerCorner_WideSlab_FromLeft_PicksLeftEdge | STALE | high | no | `Assert.Equal(slabLeft, corner.InnerEdge.X)` | Mirror of the line-172 test. Covers only dead `ExposedLowerCornerChecker`. | flagged (downgraded to medium by auditor: the checker still exists; delete it and these together or not at all) |
| `MTile.Tests/Sim/OneBlockTriggerSweepTests.cs:28` | HoldRight_FromStandstill_DistanceSweep_ReportClaimingState | VACUOUS | high | skip, §5 | `Assert.True(true)` | Assert-free diagnostic sweep, Skip'ped. BACKLOG §5 row 182 calls it "manual only — not a defect". The skip and the §5 listing exclude it from deletion; it could move to a Zzz harness. | flagged (skipped) §5 |
| `MTile.Tests/Sim/SandImpactDamageTests.cs:118` | StoneCenter_SandSides_PlayerLandsOnStone_SandCellsTakeDamage | STALE | high | skip §5 | `Assert.True(leaked.Count == 0, "sand columns adjacent … took damage …")` | Flag only (Skip, BL:179). At TS=11, spawnX 168 is column 15, five columns from the sand at 9/11, so un-skipped it would pass vacuously. The skip reason itself says "the R=12 body … genuinely contact[s] the neighboring sand columns". | flagged (skipped) §5 |
| `MTile.Tests/Sim/SandImpactDamageTests.cs:148` | WalkingOnSand_NoBreaksAlongTheWay | VACUOUS | high | no | `Assert.True(broke.Count == 0, "walking shouldn't break any sand tile …")` | The setup dodges the scenario: spawn y = 320 − 8 = 312, below the platform's bottom (275), so the player falls through empty space and never touches sand. It cannot fail. The claim is legitimate (BL item 1.9). Rewrite candidate: yes, using Chunk.TileSize. | flagged |
| `MTile.Tests/Sim/SimulationTests.cs:111` | HoldRight_VaultFromTouchingBlock_DoesNotStick | STALE | high | no | `Assert.True(last.X > 144f, "Body got stuck — …")` | Spawn `(116,36)` is inside the floor row and already 28 px past the wall face (88). It cannot exercise the touching-wall case. | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/SimulationTests.cs:146` | HoldRight_VaultFromVeryClose_DoesNotStick | STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(112,36)`: same stale 16 px geometry ("4 px gap" is now −24 px). | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/SimulationTests.cs:179` | RunRight_VaultFromInsideCornerRange_DoesNotStick | STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(114,24)` is inside the platform block. It names a fixed player bug (a regression intent), but the fixture no longer reaches it. Rewrite candidate: yes (TileSize-derived). | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/SimulationTests.cs:216` | RunRight_VaultFromTouchingWithMomentum_DoesNotStick | STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(116,24)` is inside the platform. | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/SimulationTests.cs:249` | SlowRight_VaultFromShortDistance_DoesNotStick | STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(114,24)` is inside the platform. | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/SimulationTests.cs:325` | FastRunRight_VaultAtHighSpeed_DoesNotStick | STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(116,24)` is inside the platform. | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/SimulationTests.cs:614` | HoldSpaceRight_CoveredJumpOutOfTunnel | STALE | high | red §5 | `Assert.True(last.X > 256f, …); Assert.True(minY < 40f, …)` | Entirely 16 px: spawn `(136,60.5)` is inside the floor row (55..66), and `X > 256` is past the 220 px-wide map. BACKLOG §5 mentions it (went green at the 2026-09-04 shrink, now red again). 59ddb62 noted "covered-jump gap … has no 11px equivalent". | flagged (red now) §5 |
| `MTile.Tests/Sim/SimulationTests.cs:754` | HoldRight_TallWall_StaysInFreeStates | STALE | high | no | `Assert.False(visitedParkour, "ParkourState fired against unreachable corner")` | Spawn `(12,68)` is below the floor row (55..66) at TileSize 11, so the body never meets the wall and the assert cannot fail (vacuous-by-setup). Rewrite candidate: yes. | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/SproutPushTests.cs:37` | SproutGrowsRight_OutOfUpperLeftCornerStack_PushesPlayerRight | STALE | high | no | `Assert.True(last.X >= 163.5f…)` | Pre-TS pixel geometry (header: "tile = 16 px, Radius = 9.5"). `TrySpawnSprout(152f, 40f)` now lands in cell (13,3), on the floor and 5 columns from the col-8 stack. The sprout grows UP from the floor, not sideways out of the stack, and the start `(154,52)` is inside the floor row. The sideways-push rule is not exercised; the green is incidental. Rewrite candidate: yes (derive from TileSize as the line-168 test does). | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/SproutPushTests.cs:83` | SproutGrowsLeft_OutOfUpperRightCornerStack_PushesPlayerLeft | STALE | high | no | `Assert.True(last.X <= 156.5f…)` | Same pre-TS geometry: `(168f, 40f)` is cell (15,3), on the floor and away from the col-11 stack. The scenario no longer matches its name. | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Sim/SproutPushTests.cs:126` | SproutGrowsRight_WithSmallGap_StillPushesPlayer | STALE | high | no | `Assert.True(last.X >= 163.5f…)` | Same pre-TS geometry as the line-37 test. The "late-contact swept catch" is not exercised. | rewrite candidate (kept: the claim is a real regression/invariant; the fixture predates TileSize 11) |
| `MTile.Tests/Animation/ClipBindingsTests.cs:422` | SeededBipedGroundSlashes_DriveAimPivotAndSampleSwingAttachment (Theory x3) | PINNED-NUMBER | medium | no | `[InlineData("GroundSlash1", "slash_crescent", 23.625f, 1.0f, true)]` → `Assert.Equal(expectedOffsetX, swing.Attachment.OffsetX, 3)` | Golden copies of authored clip fields (OffsetX/Scale/Mirror) in `SkeletonStates/biped`. Any editor re-author breaks it. MIX: the aim_pivot alignment and "no legacy hand-IK" checks are invariants. Rewrite candidate: yes (keep the effect, point and aim-alignment checks; drop the offset, scale and mirror literals). | rewrite candidate |
| `MTile.Tests/Animation/ClipBindingsTests.cs:462` | SeededDrafts_LoadCleanlyAndResolveAttachments (Theory x4) | SNAPSHOT | medium | no | `Assert.Single(drafts, d => d.Name == clipName)` for `gs1_sharp`/`stab_sharp`... | Pins the existence and contents of scratch drafts in `SkeletonDrafts/biped`, the sprite-anim skill's draft area. No doc names these drafts (only MTile.Demo/CONTROLS.md mentions one). Deleting or renaming a draft fails it. | flagged |
| `MTile.Tests/Drawing/TerrainLeafAlphaTests.cs:29` | LeavesPng_IsRgbaWithAiryOpeningsAndTranslucentClumps | PINNED-NUMBER | medium | red | `Assert.True(open / n is > 0.15f and < 0.45f)` (got 7.8%) | Pins pixel statistics of an art asset. The owner's polish commit 27c5260 repainted leaves.png ("polygon-dappled translucent leaves"), so the openings fell from the plan D4 target (~25–30%) to 7.8%. Red because a pinned number moved, not a code regression. Rewrite candidate: yes (keep the RGBA, partial-alpha-share and leaf-green-average checks; drop the opening-share band or let the owner restate D4) | flagged (red now) |
| `MTile.Tests/PlantBlockEaterTests.cs:233` | OwnershipLapse_KillsTheInfectionOnThatCell_BlockSurvives | PINNED-NUMBER | medium | no | `Solid(m, 0, 0, TileType.Stone, P2, placedFrame: -11950)` then `Tick(m, 20); Assert.False(m.BlockEater.Has(0, 0))` | lapse rule is code-header only; `-11950` silently encodes `BlockOwnership.HalfLifeFrames`=3600 × log2(1/MinStrength 0.1) ≈ 11960 — retune half-life and the claim no longer fades within 20 frames. Rewrite candidate: yes (derive placedFrame from HalfLifeFrames/MinStrength, or binary-search the fade frame via `Ownership.TryGet`) | rewrite candidate |
| `MTile.Tests/Presentation/AudioMixerAndPolicyTests.cs:839` | ThornCrumble_KeepsPitchNaturallyBoundedAcrossMaterialsAndStages | PINNED-NUMBER | medium | no | `Assert.Contains(SoundManifest.Entries, e => e.Stem == "thorn_crumble" && e.Variants == 4)`; `InRange(v.InitialPitch, -0.20f, 0.25f)` | `Variants == 4` snapshots today's asset count; adding a fifth clip fails it. The pitch band is hand-picked. Rewrite candidate: yes (assert pitch within the backend's legal [-1,1] and `Variants >= 1`). | rewrite candidate |
| `MTile.Tests/Presentation/BlockBreakCombatEffectsTests.cs:253` | EffectsTileBreak_BiasesDebrisVelocityAlongAttackDir_AndSpawnsShockwaveOnlyForBigHits | PINNED-NUMBER | medium | no | `Assert.Equal(8, legacyPs.Count)`; `bigLines >= 6`; `bigGlows >= 4`; `bigAvgSpeed > lightAvgSpeed * 1.4f` | Particle counts and the speed ratio are emitter tuning; no doc gives them. Rewrite candidate: yes (assert forward bias, zero rings below the threshold and ≥1 ring at or above it). | rewrite candidate |
| `MTile.Tests/Presentation/BlockBuildBrushAndTurfTests.cs:222` | MossStoneTexture_Preserves512TileableCanvasWithCalmInteriorSeams | PINNED-NUMBER | medium | no | `Assert.InRange(p50 - p01, 16f, 35f)`; `seamDiff / stone.Height < 6.0` | GVP §6A.4 says "lower the interior contrast"; the 16–35 band is a one-off measurement of the repainted PNG. The tileable-seam half is a fair invariant. Rewrite candidate: no (keep only the seam check) | flagged |
| `MTile.Tests/Presentation/CombatEffectsPolishTests.cs:97` | SpriteSkin_FlashGainIsLowered_AndReducedFlashesCapsAdditiveDiffuse | PINNED-NUMBER | medium | no | `Assert.Equal(0.9f, SpriteSkin.FlashGain, 3)`; `Assert.Equal(0.81f, normal, 3)` | GVP §5B.2 names 0.9 only as "the review's lighter trial" value to start from, so it is a tuning knob. The reduced < normal and cap checks are legitimate. Rewrite candidate: yes (drop the exact 0.9 and 0.81; keep the cap and ratio). | rewrite candidate |
| `MTile.Tests/Sim/AspidEnemyTests.cs:24` | Aspid_HoldsItsStandOffAboveThePlayer | PINNED-NUMBER | medium | no | `Assert.InRange(dist, 75f, 150f); // around PreferredRange (110)`; `to.Y < -30f` | The rule (hover diagonally above at a stand-off) is in hdr only. The band hand-copies the public `AspidController.PreferredRange` 110 ±35. Rewrite candidate: yes (read `PreferredRange`; assert \|dist−PR\| < SlowRadius and to.Y < 0) | rewrite candidate |
| `MTile.Tests/Sim/AvalancheRideTests.cs:173` | RelativeSteering_HoldRight_ShiftsAlongWaveFrame | VACUOUS | medium | no | `Assert.False(float.IsNaN(dNeutral.X) \|\| float.IsNaN(dSteered.X))` | The only assertion is NaN on the final displacement, which the sweep already covers. Steering itself (V2:109) is never checked. It is a doc'd scaffold awaiting the feel pass, hence medium. Rewrite candidate: assert that steered-minus-neutral displacement is positive along the wave frame. | flagged |
| `MTile.Tests/Sim/AvalancheRideTests.cs:211` | JumpInheritance_FlatVsLiveRide_ReportsVelocity | VACUOUS | medium | no | `foreach (var s in flat) Assert.False(float.IsNaN(s.Vel.X) \|\| float.IsNaN(s.Vel.Y))` | Asserts only finiteness. The real claim (V2:111) is checked by JumpMidRide_LaunchesInCarrierFrame (268) and JumpNearEndOfWave (455), so this is diagnostic-only and superseded. | flagged |
| `MTile.Tests/Sim/AvalancheRideTests.cs:455` | JumpNearEndOfWave_AddsJumpOntoAvalancheVelocity (Theory x6) | PINNED-NUMBER | medium | no | `Assert.True(addedUp >= 100f, ...)` ("flat-ground held jump adds ~145 px/s") | The relation launch = carrier + jump is documented (PLAN.md:352, V2:228), but 100 px/s is a hand number tied to jump tuning, which the 2026-11-03 x0.75 jump change already moved once. Rewrite candidate: yes, measure a flat-ground jump in the same test, as line 268 does. Also fragile: `Assert.Equal("TerrainCarriedState", probeSamples[jf - 1].State)`. | rewrite candidate |
| `MTile.Tests/Sim/DiveBirdTests.cs:256` | InvincibleDuringDive_WhileVulnerableDuringSwarmAndWindup | ASSUMED-DESIGN | medium | no | `Assert.Empty(hurtboxes.All)` during the plunge; `glideSpeed < climbStartSpeed * 0.65f`; `peakSpeed > launchSpeed + 120f` | Dive invulnerability and a vulnerable glide-out are written nowhere: todo.txt:19 only says birds can be hit away by a correctly timed slash. Commit e02f5b8 is a "Backup". MIX: physics-shape ratios pinned | flagged |
| `MTile.Tests/Sim/DiveBirdTests.cs:659` | JumpingOverDiveArc_ClearsSwoopCleanly_AndEntersLowVulnerableGlideOut | ASSUMED-DESIGN | medium | no | `"A Low dive should hit a crouched player (jumping is required to clear it)."`; `climbMinSpeed < climbEntrySpeed * 0.40f` | The Low (jump-only) / High (duck-only) dive split is written nowhere; todo.txt:19 says only "slow enough to dodge, but not easy to dodge". MIX: pinned climb ratios | flagged |
| `MTile.Tests/Sim/DiveBirdTests.cs:765` | DuckingUnderHighDive_ClearsSwoopCleanly_WhileStandingPlayerIsHit | ASSUMED-DESIGN | medium | no | `"A High dive should hit a standing player cleanly."`; crouched branch `DamageTaken == 0` | Same unwritten Low/High split as line 659 | flagged |
| `MTile.Tests/Sim/DiveBirdTests.cs:834` | FlockExecutesVariedDiveHeights_LowJumpableAndHighDuckable | ASSUMED-DESIGN | medium | no | `InRange(c, LowDiveMinClearance - 1f, LowDiveMaxClearance + 1f)`; `highClearances.Min() - lowClearances.Max() >= 7.5f` | Reads the bands from DiveBirdEnemy constants, but the two-band design is unwritten. The 7.5 px separation is pinned | flagged |
| `MTile.Tests/Sim/DiveBirdTests.cs:888` | FlockExecutesVariedDiveAngles_FlatSkimsAndAngledStoops | ASSUMED-DESIGN | medium | no | `minAngle < 0.12f` (<7°), `maxAngle > 0.22f` (>12.5°) | "Flock should produce flat skims and angled stoops" is unwritten, and both angle thresholds are hard-coded | flagged |
| `MTile.Tests/Sim/GauntletStageTests.cs:99` | PlayerCanWalkFromSpawnToTheFarWall | VACUOUS | medium | no (§5) | `PlayerInput At(int f) => new() { Right = true, Space = f % 30 < 8 }` … `Assert.True(arrivedAt > 0, …)` | **Boot-path dodge**: `stage.PlayerSpawn` (40,150) sits inside the floor (top 12×11 = 132; the `FloorTopY` comment still says 192). The test holds jump from frame 0 and skips Populate, so the player pops out. Under neutral input in the real stage the player stays buried (FZ-1, `SweepFuzzRepro_StageSpawnInsideTerrain`). The cadence was also retuned to pass at the 11 px triage (59ddb62: `f % 24 < 4` → `f % 30 < 8`, "breaks the resonance"). Listed in BACKLOG §5 (line 195, air-cap 54 note). Rewrite candidate: yes (boot via `Simulation(config, stage)`, settle ~60 neutral frames, assert not buried, then traverse; this goes red until FZ-1 is fixed) | flagged (§5-listed) |
| `MTile.Tests/Sim/HardenedBlockTests.cs:232` | LegacyDragRip_SkipsHardenedRock | STALE | medium | red | `Assert.Equal(before - 11, atRelease)` | Drives the `BlockPeelEnabled=false` legacy rip. Shipped config and code default are both `true` (configs/movement_config.json:105), so the live game never reaches this path. MIX: pins an exact count of 11, which was re-derived at the TS triage (59ddb62). The two "hardened cell still Solid" asserts carry the real rule. Red guess: the 2026-12-17 rip/z-layer change moved the count. | flagged (red now) |
| `MTile.Tests/Sim/ImpactCraterTests.cs:118` | AHardImpactOpensACraterWiderThanTheBody | PINNED-NUMBER | medium | no | `Assert.True(hole.Width >= 7 …)`; `Assert.True(hole.Broken >= 24 …)` | The claim "wider than the body" is legitimate (commit 90c650d; OV:153 ImpactSpringField). But 7 wide and 24 cells at 2400 px/s are crater-size goldens for the shipped profile and dirt MaxHP. Rewrite candidate: yes. Assert width > ceil(body width / TileSize) + 1 and drop the cell count. The header comment still says "16px tiles". | rewrite candidate |
| `MTile.Tests/Sim/KoAndHudFeedbackTests.cs:90` | HudHealthBar_ShakeScalesWithDamageChunkSize | PINNED-NUMBER | medium | no | `Assert.True(pokeMag > 0.2f && pokeMag < 1.6f …)`; `heavyMag > pokeMag * 2.0f` | "Scales with damage" is documented (TD:95). The 0.2–1.6 px band and the 2x factor are feel numbers that mirror MinShakePx 0.8 / MaxShakePx 3.2 (HudRenderer.cs:37-38). Rewrite candidate: yes. Assert heavy > poke and read the consts. | rewrite candidate |
| `MTile.Tests/Sim/KoAndHudFeedbackTests.cs:352` | GameAudio_PlayerKo_FiresDeepLayeredImpact | SNAPSHOT | medium | no | `Assert.Contains(backend.Started, v => v.Kind == SoundKind.CrushDamage && v.InitialPitch <= -0.25f)`; `… SoundKind.ChargedBlast` | A golden copy of the switch case at Audio/GameAudio.cs:183-190 (CrushDamage pitch -0.30 plus ChargedBlast). It breaks on any re-sound and proves only that the code says what it says. No doc names these layers. | flagged |
| `MTile.Tests/Sim/PlantSiegePodTests.cs:371` | Rehydrates_FromItsEntityData | VACUOUS | medium | no | `sim.Restore(snap)` straight after `sim.Snapshot()`; `Assert.Equal(pod.Aim, back.Aim)` | the pod is still alive at restore, so `Simulation.Restore` reuses the live instance (Simulation.cs:1043 `if (live.TryGetValue(id, out var existing)) e = existing`) — no rehydration happens despite the name; `pod` and `back` are the same object. Real rehydration of a pod is covered by `SnapshotRestore_ReplaysIdentically` (pod gone after firing, line 357-360) | flagged |
| `MTile.Tests/Sim/PlayerImpactByVelocityTests.cs:165` | DoubleJump_OntoStone_BouncesNoBreak | PINNED-NUMBER | medium | no §5 | `Assert.True(r.Bounced, "double jump should bounce off stone")` | Whether a 110 px fall bounces depends on the pair BounceImpulseThreshold 300 (configs/impact_profiles.json) vs impact speed, and on the 0.7 fall gravity. BL:195 lists it as "left red on purpose" after the gravity change, so it flips with tuning. Green today. Rewrite candidate: yes. Derive the drop speed from BounceImpulseThreshold and assert a bounce just above it. | flagged (§5-listed) |
| `MTile.Tests/Sim/PlayerImpactByVelocityTests.cs:174` | DoubleJump_OntoDirt_BouncesNoBreak | PINNED-NUMBER | medium | no §5 | `Assert.True(r.Bounced, "double jump should bounce off dirt")` | Same as line 165 (BL:195). | flagged (§5-listed) |
| `MTile.Tests/Sim/PlayerImpactByVelocityTests.cs:245` | HighDrop_OntoSandStack_BreaksMultipleLayers_NoPlayerDamage | PINNED-NUMBER | medium | red §5 | `Assert.True(sandBroken >= 3, …)` (fails: "got 0"); `Assert.Equal(startHealth, healthThroughSand)` | The sound rule (OV:153: per-hit Δv capped by what the tile face absorbs, so ploughing sand is free) is mixed with ">= 3 layers from 800 px", and the comments carry stale numbers (16 px tile, "Mass=2.5", "cap ≈ 290 px/s", "16.46 px wide"). BL:195 records it left red after the descent-gravity change. Red because 0 sand broke at ~980 px/s; output finalY=172 (pillar top 220), so the body stops about 36 px above the pillar without breaking anything. That could be a pinned number that moved, or the same no-break behaviour as the Skip rows. Rewrite candidate: yes. Assert healthThroughSand == start whenever sandBroken > 0, and derive the height from the break threshold. | flagged (red now) §5 |
| `MTile.Tests/Sim/QuillbackEnemyTests.cs:105` | HoversBeforeItCommitsToTheDive | PINNED-NUMBER | medium | no | `distAt(27)`, `distAt(18)`; `d0 - dHover < 20f`; `dHover - dCommit > 25f` | The rule (wind-up is the tell) is sound, but the sample frames mirror the private WindupSeconds. `git log -p` shows the literals edited 18→27 and the comment 0.35→0.5 when the windup moved: a test edited to follow the code. Line 195's comment still says "hover (0.35)": stale. Rewrite candidate: yes (read WindupSeconds off ShrikeDiveState) | rewrite candidate |
| `MTile.Tests/Sim/QuillbackEnemyTests.cs:111` | Quillback_MaulsAPlayerInReach | PINNED-NUMBER | medium | §5 | `Assert.True(sim.Player.Combat.DamageTaken >= 1f, "It barely touched a player standing in reach.")` | "≥ 1 HP in 4 s" is a feel threshold. BACKLOG §5 (line ~213, "QuillbackEnemyTests (Mauls, BuildsUp)") records it going red when the pace moved. The no-storm-at-close-range half is documented (hdr). Rewrite candidate: yes (assert `> 0` + `DoesNotContain(Storm)`) | flagged (§5-listed) |
| `MTile.Tests/Sim/RunningOverUnderImpactTests.cs:191` | RunningOver_SandStep_InvestigationOnly | VACUOUS | medium | no | `Assert.True(r.VisitedParkour, "… (fixture sanity)")`; break count only logged | Asserts nothing about impact. The only assert is a fixture check already made by lines 169/179, and the comment says "never asserts". | flagged |
| `MTile.Tests/Sim/RunningOverUnderImpactTests.cs:203` | RunningUnder_StoneProtrusion_DoesNotBreakStone | STALE | medium | no | `Assert.Empty(r.Broken)` | The spawn `new Vector2(12f, 52f)` is old 16 px geometry ("Floor at row 4 (top y=64)"); commit 59ddb62 converted the vault start but not this one. At TS=11 the floor top is 44, so center y 52 starts the body inside the floor row, and the 2-row corridor is 22 px for a 24 px body. The duck-under probably never happens as described. The claim (BL 1.9) is good. Rewrite candidate: yes. Derive from TS and widen the corridor. | flagged |
| `MTile.Tests/Sim/RunningOverUnderImpactTests.cs:215` | RunningUnder_DirtProtrusion_DoesNotBreakDirt | STALE | medium | no | `Assert.Empty(r.Broken)` | Same as line 203. | flagged |
| `MTile.Tests/Sim/SimulationTests.cs:20` | HoldRight_FlatGround_ReachesWalkSpeed | STALE | medium | no | `Assert.Contains("Standing", midRun.State); Assert.True(midRun.Vx > 50f, …)` | 16 px comments; spawn `(12,20)` overlaps the floor top at y=22. The claim is basic and fine. Rewrite candidate: yes (spawn at `2*TileSize - rest`, assert Vx > 0.5·MaxWalkSpeed read from config). | flagged |
| `MTile.Tests/Sim/SimulationTests.cs:282` | Drop_OntoBlockEdge_DoesNotStick | STALE | medium | no | `Assert.True(last.X > 144f, …)` | Spawn `(120,-4)` is past the high platform (ends at x=88), so this is just a fall onto mid-platform. The "corner X=144" geometry is 16 px. | flagged |
| `MTile.Tests/Sim/SimulationTests.cs:399` | ExitCrouch_ThenVault_DoesNotStick | STALE | medium | red | `Assert.True(last.X > 144f, …)` | "BUG:" regression intent, but the spawn `(40,24)` and the 144 literal are 16 px. Red guess: stale geometry, or the real crouch-band vault blindness noted at line 442 (a real bug worth a TileSize-derived rewrite). Parkour ships disabled. | flagged (red now) |
| `MTile.Tests/Sim/SimulationTests.cs:458` | HoldRight_CourseCorridor_RunsThrough | STALE | medium | skip §5 | `Assert.True(avgVx > 60f, …)` | Skipped. The 16 px corridor mirror ("floor top y=224", spawn y=200 is below the whole 11 px map). §5-listed, so don't delete; it needs a rebuild or retirement. | flagged (skipped) §5 |
| `MTile.Tests/Sim/SimulationTests.cs:522` | HoldRight_VaultOneBlock_VelocityProfile | PINNED-NUMBER | medium | no | `Assert.True(troughSpeed >= entrySpeed * 0.7f, …); exitSpeed … entrySpeed * 0.8f … 1.3f` | "Roughly speed-preserving" ratios are not in any doc. The comment shows the old 1.4× bar being re-bent at a retune. The hop budget is derived from config (good). Rewrite candidate: partial (keep the peak ≤ hop-budget bound, drop the ratio pins). | flagged |
| `MTile.Tests/Sim/SimulationTests.cs:684` | HoldDownRight_DropsOffPlatformEdge | PINNED-NUMBER | medium | red §5 | `Assert.True(last.Y > 200f, …)` | Core claim Dropdown→Falling is documented (overview:290). `Y > 200` absolute over 60 frames. Red since the 60 fps conversion (BACKLOG §5 list): 60 frames is now half the fall time. Rewrite candidate: yes (assert falling and Y > platformTop + k·TileSize, or more frames). | flagged (red now) §5 |
| `MTile.Tests/Sim/SproutCrushTests.cs:143` | SproutTouchingUnpinnedBody_Survives | STALE | medium | no | `Assert.Equal(0, crushes)` | Pre-TS pixel geometry: start `(40f, 52f)` is inside floor row 4 (y 44–55), and the body (x 35–45) never touches the sprout cell (2,3) (x 22–33). So "a sprout touching me survives" is not exercised and the pass is vacuous. Rewrite candidate: yes (derive from TileSize). | flagged |
| `MTile.Tests/Sim/SproutGraphTests.cs:96` | Request_WithTwoSolidNeighbours_GrowsOutOfBothFaces | STALE | medium | red, §5 | `Assert.Equal(<cell (0,3) centre>, n.VolumeStart(SproutFaces.Left))`; opposing per-face velocities | Asserts the pre-BACKLOG-5.8 per-face volumes. 5.8 made multi-face sprouts emit ONE combined volume (`TileSproutNode.TryCombinedOffset`), and `SproutLiftJumpTests.DiagonalSprout_MovesAsOneDiagonalSquare` pins the new geometry. Red cause is this design change, not "undiagnosed" as §5 says. Velocity also uses the test's 0.1 s against the node's 0.07 s. Rewrite candidate: yes (keep `Faces == Left|Below`, drop the per-face geometry). | flagged (red now) §5 |
| `MTile.Tests/Sim/SwimmingFluidTests.cs:418` | SurfaceJumpTap_IsNotSlammedDownByIdleSurfaceDamping | PINNED-NUMBER | medium | no | `vyBefore < -50f`; `vyAfter <= vyBefore * 0.80f`; `y0 - minY > 6.5f, "surface tap should coast cleanly upward"` | MIX: the underlying claim is a regression (27c5260 "gate IdleSurfaceDamping on vy > 0"), but -50 px/s, 0.80 and a 6.5px rise are tied to WaterDoubleJumpSpeed 96 and drag 6.0, and a retune breaks them. Rewrite candidate: yes (compare one-step vy loss against the plain drag factor; assert rise > 0). | rewrite candidate |
| `MTile.Tests/Sim/TerrainBlendAndThornTests.cs:150` | CanBlendBoundary_AllowsNaturalGeologicalTransitions (Theory x13) | ASSUMED-DESIGN | medium | no | `Assert.True(ChunkRenderer.CanBlendBoundary(a, b))` | Copies the switch at ChunkRenderer.Ink.cs:124-136 row for row. todo.txt:17 names only "stone/dirt, dirt/sand, etc"; the other 11 pairs are a look choice nobody wrote down | flagged |
| `MTile.Tests/Sim/TerrainBlendAndThornTests.cs:177` | CanBlendBoundary_RejectsArtificialFoliageAndSameMaterialPairs (Theory x20) | ASSUMED-DESIGN | medium | no | `Assert.False(ChunkRenderer.CanBlendBoundary(a, b))` | Same-material rows duplicate the invariant above. The rest (e.g. Stone/Obsidian blends but Dirt/Obsidian must not; Stone/Hardened) are an undocumented look choice | flagged |
| `MTile.Tests/Sim/TerrainBlendAndThornTests.cs:184` | InteriorSeamScale_SoftensBlendedBoundariesAndCohesiveStoneSeams | PINNED-NUMBER | medium | no | `Assert.InRange(blended, 0.15f, 0.40f)`; `Assert.InRange(stone, 0.40f, 0.75f)` | Bands around private consts 0.28/0.52 (ChunkRenderer.Ink.cs:36-37). Rewrite candidate: yes (keep only `blended < stone < crisp == 1`) | rewrite candidate |
| `MTile.Tests/Sim/TerrainBlendAndThornTests.cs:202` | MossStoneTexture_Is512SeamlessRgbWithCohesiveCalmContrast | PINNED-NUMBER | medium | no | `Assert.InRange(p50 - p01, 16f, 35f)` | Contrast band on an art asset (todo.txt:17 says only "more cohesive"). MIX: the seamless-wrap check is a real tiling invariant. Rewrite candidate: yes (keep wrap and size, drop the contrast band) | rewrite candidate |
| `MTile.Tests/Sim/TerrainBlendAndThornTests.cs:233` | SurfaceThornAtlases_AreValid1408x128RgbaWithBoldSpikesAcrossAll11Slots | PINNED-NUMBER | medium | no | `Assert.True(baseFill[s] >= 0.25f, ...)`; `accFill[s] >= 0.08f`; `>= 0.40f` | Coverage floors on art (todo.txt:16 "more easily visible … obviously spiky" gives no numbers). MIX: the slot dims from ThornArt consts, the 2px margin and non-empty slots are legitimate atlas invariants. Rewrite candidate: yes (keep the layout and margin checks, drop the fill floors) | rewrite candidate |
| `MTile.Tests/Sim/TerrainGroupDShowTests.cs:39` | AllFiveStations_HaveExpectedLayersWaterAndWaterfall | SNAPSHOT | medium | no | `Assert.True(c.IsSolidCell(20, 40, TileZLayer.Foreground))` … ~35 golden coordinates | Golden cell coordinates of a hand-built QA showcase stage; any layout edit breaks it. MIX: "waterfall must not flood Station 4" is a real stage property worth keeping as a smaller test | flagged |
| `MTile.Tests/Sim/TwoPlayerStepTests.cs:240` | Brawler_WalksUpAndHits_OnFlatGround | PINNED-NUMBER | medium | no | `Assert.True(r.FirstHitOnP1 is >= 0 and < 240, …); Assert.True(r.DamageToP1 >= 1.5f, …)` | The legacy brawler brain (BACKLOG 5.21). The 240f and 1.5 HP depend on walk speed, slash damage and the bot's script. Rewrite candidate: yes (drop the frame/damage floors; keep "lands a hit within N"). Arguably belongs in the bot group. | rewrite candidate |
| `MTile.Tests/Presentation/AudioMixerAndPolicyTests.cs:510` | HeavySwings_DelayWhooshUntilNearActiveFrames_AndSilentIfCancelledInWindup | ASSUMED-DESIGN | low | no | `Assert.InRange(stabTrigger, 0.10f, FrameData.StabAction.Startup)`; `Assert.Equal(0f, SwingTriggerSeconds(new GroundSlash1()))` | The heavy-delay policy appears in no doc. Plans/HIT_FEEL_PLAN.md §3b specifies firing on the action-entry edge. It reads FrameData, but the 0.10 floor is pinned. A plausible policy that nobody wrote down. | flagged |
| `MTile.Tests/Presentation/AudioMixerAndPolicyTests.cs:603` | ThornSoundKinds_HaveExpectedStemsVariantsCapsAndCooldowns | PINNED-NUMBER | low | no | `Assert.Equal(1, SoundKinds.MaxPerFrame(SoundKind.ThornGrow))`; `e.Variants >= 3` | The cap and variant count are hard-coded. The cooldown half reads `GameAudio.ThornGrowCooldownFrames`, which is fine. AAL:64 still lists thorns as unwired. Rewrite candidate: yes (drop the MaxPerFrame and Variants literals; keep the coalesce and cooldown behaviour). | rewrite candidate |
| `MTile.Tests/Presentation/AudioMixerAndPolicyTests.cs:638` | ThornCrumble_EscalatesAcrossFractureStages_AndDedupsRollbacks | ASSUMED-DESIGN | low | no | `crumbles[0].LastVolume < crumbles[1].LastVolume && crumbles[1].LastVolume < crumbles[2].LastVolume` | Escalation by stage is an undocumented sound-design call. MIX: the replay dedup half is a documented invariant (AP §4). | flagged |
| `MTile.Tests/Presentation/AudioMixerAndPolicyTests.cs:797` | AmbientLoops_ModulateWithOpenSkyAndAltitude | ASSUMED-DESIGN | low | no | `openWind.LastVolume > caveWind.LastVolume`; `openNature.LastVolume > caveNatureVol` | "Caves are quieter than open sky" appears in no doc (code and commit 53b779d only). Sensible, but an unwritten sound-design opinion. | flagged |
| `MTile.Tests/Presentation/BlockBreakCombatEffectsTests.cs:52` | CombatSystem_LightVsBigHit_PropagatesDirectionAndHigherIntensity | PINNED-NUMBER | low | no | `light.intensity > 0.15f && light.intensity < Effects.BigHitThreshold`; `heavy.intensity > light.intensity * 1.5f` | The direction propagation (`Dot > 0.99`) is an invariant. Whether a 0.5-damage hitbox lands below the big-hit tier, and the 0.15 and 1.5x margins, are tuning. Code and commit only. Rewrite candidate: yes (keep direction plus heavy > light). | rewrite candidate |
| `MTile.Tests/Presentation/BlockBreakCombatEffectsTests.cs:365` | PresentTileBreaks_DirectionalCluster_EmitsForwardSurgingShockwave | ASSUMED-DESIGN | low | no | `Vector2.Dot(p.Velocity, dir) > 10f` | That a directional ring drifts forward is an unwritten VFX style choice (code and commit only). | flagged |
| `MTile.Tests/Presentation/BlockBuildBrushAndTurfTests.cs:189` | ScarfAndBadgerCutouts_PreserveExactCanvasDimensionsAndCoolerFarLimbs | SNAPSHOT | low | no | `Assert.Equal(152, scarf.Width); Assert.Equal(169, scarf.Height); … Assert.Equal(274, badgerTorso.Width)` | The canvas sizes are today's files; GVP §6A.2 asks only that the scarf stay visible. MIX: `b > r && r < 200` on `_far` tints is documented (GVP §6A.2 "Keep far limbs slightly darker and cooler") | flagged |
| `MTile.Tests/Presentation/TelegraphListTests.cs:155` | PulseActionTelegraphsNothingOutsideItsHitboxWindow | ASSUMED-DESIGN | low | no | `Assert.Equal(0, t.Count)` at TimeInState 0 | "No telegraph before the hitbox window" is a code-only opinion. Adding a wind-up tell (normal for a telegraph) would fail it. | flagged |
| `MTile.Tests/Presentation/TelegraphListTests.cs:165` | BurstActionTelegraphsNothingOutsideItsHitboxWindow | ASSUMED-DESIGN | low | no | `Assert.Equal(0, t.Count)` at TimeInState 0 | Same as line 155. | flagged |
| `MTile.Tests/Sim/BlockCombatTntExplosiveTests.cs:159` | AntiSpam_TapTakesStartupAndRelease_AndEmptyMeterBlocksSummon | PINNED-NUMBER | low | no | `Assert.True(spawnStep >= 10, …)` | The anti-spam rule exists only in a code comment (ExplosiveActions.cs:9-10). The literal 10 approximates Startup 8f + ReleaseSpawn 3f. Rewrite candidate: yes (read `TntSummonAction.StartupSeconds + ReleaseSpawnTime` from FrameData). The meter half reads `BaseMeterCost` and is fine | rewrite candidate |
| `MTile.Tests/Sim/BlockCombatTntExplosiveTests.cs:539` | PullArcStreak_IsLongerHighContrastAndEmitsTrajectoryBeads | PINNED-NUMBER | low | no | `ArcPreviewFrames >= 18; maxFringeAlpha >= 0.55f; maxCoreWidth >= 2.4f; beadCount >= 4` | Intent is documented (TODO-0d31a44 "make sure arc streak for clods is easily visible"; TD:23), but every number is a visual-tuning floor. A clod-arc test in the TNT file. Rewrite candidate: no | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:109` | StillRelease_DropsTheClod | STALE | low | no | `Assert.True(MathF.Abs(t.DetachVel.X) < 30f…); t.DetachFrame - 55 <= 6` | BTP §6 Phase 2 rule "static release ⇒ … falls", but the held carry phase it drives is off in the live game (`GrabAutoThrowOnBreakout`=true in code and JSON) | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:129` | SwipeRelease_ThrowsAtSwipeVelocity | STALE | low | no | `Assert.True(t.DetachVel.X < -220f && t.DetachVel.X > -380f…)` | BTP T4 "swipe IS the throw" (measured −322 in BTP header); carry path only, off by default | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:156` | HeldClod_StaysWithinHoldReach | STALE | low | no | `Assert.True(settledDist <= limit…)` with `limit = cfg.GrabHoldReach + 12f` | BTP §5 held rest position; held phase unreachable with auto-throw on. The +12 px slack is pinned | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:215` | FastFlick_DetachesPromptly_WithClodGravity | STALE | low | no | `detachFrame - releaseFrame <= 5; detachSpeed <= cap + 25f; Assert.Equal(cfg.GrabClodGravityScale, detachGrav, 3)` | carry-path hand-off/chase only; code+commit rule; off by default | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:264` | OutsideControlZone_TransitionsToLowAccel_AndDetachesOnRelease | STALE | low | no | `Assert.Equal(0f, ComputeOutsideT(...)); Assert.True(heavyOuterA < lightOuterA…)` | pure-function contract for the held tracker's control zone, which runs only in the carry phase. The name claims "detaches on release", which is never exercised | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:486` | ReleaseBeforeBreakout_StillThrows_AtTheHeldThrowsSpeed | STALE | low | no | `Abs(b.DetachVel.X - a.DetachVel.X) < 60f; b.DetachVel.X < -220f` | BTP T5 uniformity test (Phase 3), compared against the held throw; carry path only, off by default | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:528` | ReleaseBeforeBreakout_AnchoredStone_DiesEmpty | STALE | low | no | `Assert.False(sawBall…); pointGone <= 60 + cap` | BTP Phase 3 "anchored stone ⇒ point dies empty within cap"; post-release contest on the carry path. The cap is read from config | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:740` | ThrownClod_BurstsOnAWallHitDuringTheChase | STALE | low | no | `Assert.True(hitWhileChasing…); goneFrame - hitFrame <= 3; lastAt.Y < floorTop - 1f` | Regression for a bug that exists only in the post-release chase. The chase is carry-path machinery; auto-throw spawns a ballistic clod with no chase | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:975` | PullArcStreak_ShowsFullOutwardSweepArcEvenWhenCursorHeldStill | ASSUMED-DESIGN | low | no | `Assert.Equal(simulatedFullSweepVel.Value.X, guideVel.Value.X, 3); guideVel.Length() > liveVel.Length() * 1.15f` | "Guide = full-speed sweep, not the live release velocity" is an unwritten presentation choice (6ec7a6f, code only). The equality half re-derives the code's own formula | flagged |
| `MTile.Tests/Sim/BlockThrowTests.cs:1039` | PullArcStreak_OmittedWhenAutoThrowDisabled | STALE | low | no | `Assert.Equal(1, maxLinesDuringPull)` | Pins telegraph output for the auto-throw-off configuration, which the live game never runs | flagged |
| `MTile.Tests/Sim/FighterActionSpecTests.cs:85` | Default_ReproducesTheStockConstants (Theory x8) | PINNED-NUMBER | low | no | `[InlineData(ActionKind.Melee, 0.45f, 0.12f, 0.40f, 1.0f, 30, 25)] … Assert.Equal(windup, s.Windup)` | A golden table of every kind's defaults. MIX: the windup/recovery columns match guide §2:99-101, which publishes them as the arena's fixed timing, and plan §4 / §9.1 want "Default = the old constants" as the phase-1 gate. The Active, Damage and priority columns are undocumented literals. Any retune edits this table too. Rewrite candidate: no (it is a golden table by design; at most, drop the undocumented columns). | flagged |
| `MTile.Tests/Sim/ForestWorldTests.cs:312` | ForestSpawnSpots_HaveOpenHeadroomAboveGround | PINNED-NUMBER | low | no | `foreach (int spawnX in new[] { 0, 9 }) ... Assert.False(ch.Tiles[lx, ly].IsSolid, ...)` | The P2 column 9 is a hand mirror of PlayerSpawn plus SecondPlayerOffset. If either moves, the test silently checks the wrong column. Largely redundant with line 283. Rewrite candidate: yes, derive the columns from `Stages.Get("forest").PlayerSpawn` and the config offset. | rewrite candidate |
| `MTile.Tests/Sim/GauntletEnemyTests.cs:99` | Bastion_HoldsFireThroughAWallAndOpensUpWhenItIsGone | ASSUMED-DESIGN | low | no | `"Bastion fired through a solid wall on frame {f}."`; then `fired` after BreakCell | The line-of-sight gate is code+test only. ECF §7b says the bolt "eats terrain … so cover is a timer, not a solution", while this test makes full cover a permanent solution. Possible doc contradiction; low because the rationale ("otherwise it excavates its own room") is sensible | flagged |
| `MTile.Tests/Sim/ImpactCraterTests.cs:153` | SustainedTravelBoresAWideTunnel | PINNED-NUMBER | low | no | `Assert.True(hole.Width >= 3 …)` | Comment: "not a one-tile chimney". At TS=11 the body is under 1 tile wide, so >=2 is the relation and 3 is a margin. Rewrite candidate: yes, derive from body width in tiles. Commit c1c77a2. | rewrite candidate |
| `MTile.Tests/Sim/IslandStageTests.cs:116` | DirtStoneBoundary_IsWavySmoothAndDeterministic | ASSUMED-DESIGN | low | no | `Assert.InRange(delta, -1, 1); distinct.Count >= 3; rises >= 2 && falls >= 2` | The "wavy, smooth" soil contour is an aesthetic spec found only in the IslandStage.cs:72-75 code comment, written in the same commit as the test (0d31a44). MIX: it also contains a construction-determinism check and the documented dirt-over-stone order (keep those lines). | flagged |
| `MTile.Tests/Sim/PlantSiegePodTests.cs:243` | HorizontalShot_FromAFloorPod_DoesNotEatTheGroundRow | ASSUMED-DESIGN | low | no | `Assert.True(Solid(sim, c, FloorRow), $"ground ({c},{FloorRow}) was eaten")` | no doc says a floor pod's level shot must spare the floor; it pins the muzzle choice (`MuzzleFor` = cell centre + half a tile up) that SiegeBlast.cs's header leaves open ("nudge it if that matters"). Plausible intent, unwritten; born with the entity (e069a49), not a fixed bug | flagged |
| `MTile.Tests/Sim/PlayerImpactByVelocityTests.cs:185` | DoubleJump_OntoSand_BreaksSand | PINNED-NUMBER | low | skip §5 | `Assert.True(r.BrokeAnyCell, "double jump should break sand")` | Flag only (Skip, BL:179). The header spec contradicts BL item 1.9 "normal movement should never break blocks": a double-jump landing is normal movement. | flagged (skipped) §5 |
| `MTile.Tests/Sim/TerrainLivingRootRotLavaTests.cs:137` | LivingRoot_CancelsConflictingSprout_WhenRegenerating | ASSUMED-DESIGN | low | no | `Assert.Equal(TileType.Dirt, c.GetCellType(5, 10))` (sprout overridden) | Root regen beating a player's in-progress sprout is not written anywhere (todo.txt:14 is silent). MIX: the no-leaked-ownership/sprout part is invariant-like | flagged |
| `MTile.Tests/Sim/TerrainLivingRootRotLavaTests.cs:311` | AsciiTerrain_PercentPlacesLavaSource_AndLavaWaterDoNotOverwriteEachOther | ASSUMED-DESIGN | low | no | `Assert.True(Fluid.IsWater(c.GetCellFluid(2, 8)))` "never overwrite each other" | The `%` parse is an API contract. "Lava and water never interact" is undocumented (Minecraft-style lava, todo.txt:36, would make stone/obsidian) | flagged |
| `MTile.Tests/Sim/TerrainLivingRootRotLavaTests.cs:391` | EntityInLava_BurnsRapidly_WhileRootedEntityIsImmune | ASSUMED-DESIGN | low | no | `Assert.Equal(5.0f, rooted.Health)` | The rooted-immunity rule is code-comment only (Simulation.cs:814-818); todo.txt:18 mentions only the player. Victim HP 1.2 dying in 60f pins the burn rate | flagged |
| `MTile.Tests/Sim/TwoPlayerStepTests.cs:85` | Bot_ActuallyMovesAndAttacks | VACUOUS | low | no | `Assert.True(maxDrift > 8f, …); Assert.True(sawAttack, …)` | Tests the random bring-up stub `BotInputSource` (BACKLOG 5.6: "the random stub kept for bring-up tests"), not game behaviour. Its only value is keeping the sibling determinism tests non-trivial. | flagged |
| `MTile.Tests/Sim/TwoPlayerStepTests.cs:251` | Brawler_JumpsUpAStep_ToReachTarget | SNAPSHOT | low | no | `Assert.True(r.FirstHitOnP1 >= 0, "The brawler should climb the step and land a slash.")` | One hand-tuned spawn pair (px literals 350/150, 48/70) on the legacy brain. BACKLOG 5.23 shows step/ride bot scenarios breaking on air-physics retunes. | flagged |
| `MTile.Tests/Sim/ZeusBlindFireTests.cs:119` | TheWallBreaksLineOfSight | VACUOUS | low | no | `Assert.False(EnemyAim.HasLineOfSight(ZeusPos, Hidden, chunks, 16f), "the wall does not occlude the hidden spot")` | It tests the test's own fixture (a "the course is right" precondition), not game behaviour. Low because it guards the file's other asserts; it belongs as a precondition inside them, not as a separate Fact | flagged |
## Patterns

1. **Pre-tile-size fixtures that now prove nothing are the biggest problem.** Commit 59ddb62 rescaled
   some fixtures after `TileSize` went from 16 to 11 and missed others. The missed ones mostly still
   pass, for the wrong reason: the 16 px spawn now sits inside the floor or the block, below the
   platform, or several columns off the obstacle, so the scenario never happens. Files affected:
   - `SimulationTests` (the vault family), `PhysicsTests` ×2, `SproutPushTests` ×3,
     `SproutCrushTests.…Unpinned…`;
   - all of `SandImpactDamageTests`;
   - the duck-under half of `RunningOverUnderImpactTests`.

   A literal `16f`, `* 16`, `>> 4` or "tile = 16 px" comment in a test file is a reliable tell.
   Grepping `MTile.Tests` for those finds the rest. The fix is a `Chunk.TileSize`-derived fixture plus
   a precondition assert that the body starts free and touches the obstacle. That precondition would
   have turned every one of these red.
2. **Diagnostics left as `[Fact]`s.** Five assert-free "report" or "InvestigationOnly" methods, plus a
   `DumpAscii` and two CSV exporters, run in every group pass, cost wall clock and count as coverage.
   The repo already has a convention for these (`Zzz*`, excluded from groups). Use it.
3. **Setups that dodge the real boot path.** The pilot's finding repeats:
   - `GauntletStageTests` (flagged, medium) and three Zeus/hill tests construct the sim with the
     test-only constructor instead of the lobby's populate path;
   - several tests `return` early and pass when `Levels/` or the Desktop output folder is missing
     (`FighterCostTests.FightersStage_…`, `ConfigLayoutTests.DesktopHostCopies…`, some enemy-stage
     tests);
   - `TrainingStageTests.Dummy_RespawnsOnDeath_AndOnDisplacement` measures distance to a home point
     that is itself buried.

   No test boots each lobby stage, settles it under neutral input and asserts that nobody is buried or
   dead. That test would be red today for gauntlet and training.
4. **Rules that live only in code comments and commits.** Most enemy behaviour (every enemy except the
   gauntlet trio, Template, bird_cliff/DiveBird, Stormcaller and creature stun) is specified only by
   the header comment of its own source file. These are the weakest KEEP-DOCUMENTED rows. The same
   holds for:
   - the swimming auto-mantle and wet wall-slide;
   - two group-D terrain decisions (below).
5. **Art-statistics tests.** `TerrainLeafAlpha`, the moss/thorn atlases and the seam scales each pair
   a sound structural check (size, RGBA, wraps seamlessly) with a percentage band that breaks on any
   repaint. `LeavesPng_IsRgbaWithAiryOpeningsAndTranslucentClumps` is red for exactly that reason:
   7.8 % open against a 15–45 % band.
6. **The pure-function and data layers are clean.** That covers ECS `World`, snapshot/rollback/net,
   input codec, terrain journal, Fighter rating/record/package, `TelegraphList` and the plant rules
   (which read their numbers from tuning). Suspects cluster in frame-scripted whole-sim scenarios, as
   in the pilot.
7. **Tests that cannot reach their own name** (flagged, not deleted):
   - `HoverTargetStageTests.DespawnCountdown_SurvivesASnapshotRoundTrip` never compares the countdown.
   - `MotionFx_LiveFacingFlipBetweenSwings` never checks that the flip happened.
   - `TutorialContraptionsSoundOnStateEdges` never triggers the plate or the door.
   - `AsymmetricLink_StallsTheFastSide_ButStillConverges` checks only convergence.
   - `BlockChargeTests:108`: `meterAtEnd > 0` can no longer fail.
   - `EndOfWave_PreservesMomentumIntoCoast` skips its check when the end speed is ≤ 30.
   - `PlantSiegePodTests.Rehydrates_FromItsEntityData` restores onto the live object, so nothing is
     rehydrated.

## Findings to route to the bug sweep (from tests, not acted on)

**Likely real bugs or regressions**
- **A second player added by a stage respawns at the world origin.** `Simulation.cs:557` sets
  `_secondSpawn` only when `config.SpawnSecondPlayer` is set. A P2 added by a stage's populate step
  respawns near (0, −10.7) after a KO (`Simulation.cs:781`). This affects:
  - the tutorial duel bot;
  - the ToyDummy, WallDummy, GroupDShow and plant_show stages.

  `TutorialDuelTests.StageAddedSecondPlayerRespawnsAtItsSpawn` is red.
- **The tutorial bot's attack-pacing scale does the opposite.** With the cooldown scale above 1, the
  bot started 12 attacks against stock's 8 (`TutorialDuelTests.ScaleAboveOneStartsFewerAttacks`,
  red). That is one seed, so it needs a multi-seed check.
- **Player landings barely break terrain any more.** `PlayerImpactByVelocityTests.HighDrop_OntoSandStack_…`
  is red: 0 sand broke at about 980 px/s, and the body stopped about 36 px above the pillar. The three
  skipped break tests point the same way. `ImpactCraterTests` shows the crater field works, so the gap
  is in the player-landing path.
- **Two peel tests went red after the peel retune.** `BlockOwnershipTests.Grab_OwnFreshWall_BreaksOutSooner`
  and `BlockPeelTests.Painting_CapsGroupAtCapacity` turned red after f97395e (`PeelSpringMax` 60 → 16.2).
  `HardenedBlockTests.HardenedNeighbor_DoesNotProtectAdjacentStone` is also red. None of the three is
  in §5. The rules look intact, the scenarios need new geometry, and the HardenedNeighbor case
  deserves a real look.
- **`FighterRating.cs:80-84` scores a draw as 0.5 in the rating fit.** The settled plan rule
  (`FIGHTER_DESIGN_PLAN` §11.2) is 0.5 − d. Competition scores use 0.4; ratings do not, and no test
  covers it.
- **The `GrabWhiff` sound plays on every grab, hits included.** `GrabLatchFiresOnce…` asserts this.
  If "whiff" means a miss, this is a bug.
- **One lane of the siege lance trenches the floor row** when fired from a cell-centre muzzle. The pod
  avoids it only because its muzzle sits half a tile up.
- **Shipped config versus test config.** `ParkourEnabled` is false in `configs/movement_config.json:56`
  and true as the code default (`MovementConfig.cs:217`), so every test runs with parkour on and the
  shipped game runs with it off (`ConfigLayoutTests.ShippedMovementConfig…`, red).
- **The held-clod carry phase is unreachable in the live game.** `GrabAutoThrowOnBreakout` is true in
  both the code and the JSON. Nine `BlockThrowTests` exercise only the carry phase (low-confidence
  STALE). `BLOCK_THROW_PLAN.md` and the overview still describe it as live.

**Red tests whose cause the classifiers identified (for the red-triage agent)**
- **`SproutGraphTests.Request_WithTwoSolidNeighbours_GrowsOutOfBothFaces`** (§5 "undiagnosed"). It
  asserts the old one-volume-per-face geometry, which BACKLOG 5.8 replaced with one combined volume.
  STALE.
  - Oddly, `AvalancheOrderingTests.ManualSprouts_UntaggedRequest_KeepsSymmetricShellSemantics` asserts
    the same two-face rule and is green.
- **`SproutCrushTests.SproutGrowingIntoPinnedBody_IsDestroyed`** (§5 "undiagnosed"). Its spawn
  `x = 40f` was set for 16 px tiles, so the body and the sprout never touch. That leaves "never
  embedded in a grown block" untested.
- **`CoopModeTests.Coop_DeadSecondaryRespawnsAtRespawnPoint_AndCountsADeath`.** The fixture puts both
  players' centres inside the floor, and the new `FindSafeRespawn` (6ec7a6f) is involved. Probably
  fixture rot.
- **`FighterBlockActionTests.SpawnBlockInAir_…`.** It needs a 3-tile walk that the 2026-10-19 slowdown
  cut short.
- **`FighterDashMineTests.Mine_AimedTooFar_…`.** It measures range from the body's current position,
  while the game measures from where the body was when the summon started.
- **`HardenedBlockTests.LegacyDragRip_SkipsHardenedRock`.** It drives the legacy drag-rip, which runs
  only with `BlockPeelEnabled` off, and pins a count of 11. STALE, medium.
- **`TerrainLeafAlphaTests.LeavesPng_…`.** Commit 27c5260 repainted the art. The owner decides whether
  the D4 "see-through" target still holds.
- **`SimulationTests.ExitCrouch_ThenVault_DoesNotStick`.** The fixture is stale, but a comment in the
  same file documents a live bug: a crouched vault cannot detect steps. Rebuilding the fixture would
  show whether that bug is still there.
- **BACKLOG §5 is out of date in both directions:**
  - `SproutLift_CarriesStandingPlayer_SmoothlyOneTile`, Quillback `Mauls`/`BuildsUp` and the two
    Spearman skewer tests are listed red but pass today;
  - `SproutLiftJumpTests.DiagonalGrowth_CarriesPlayerUpAndRight` is red but not listed.

**Doc contradictions (the tests follow the newer rule)**
- **Spikes:** `World/MAP.md:100` and BACKLOG 3.19(3) say hand-placed spikes never come off. The
  settled `PLANT_SEEDS_PLAN.md:373` (2026-11-20, `TileSpikeWear`) says they do.
- **Siege pod:** `CODEBASE_OVERVIEW.md:382` says the pod grows for 20 s (it is 6 s). `:384` gives seed
  costs as multiples of stone's block price (they are build-meter units). BACKLOG 3.19(5) gives pod
  health as 0.5 (it is 1.5).
- **Group-D decisions changed in code by 27c5260 but not in `Plans/TODO_GROUP_D_PLAN.md` or
  `World/MAP.md`:**
  - D8: clods peel all three layers in the plan, but only z = 0 in the code;
  - D6: leaves bounce weapons lightly in the plan, never in the code.

  Six tests pin the code's version.
- **Swimming:** `TODO_GROUP_D_PLAN.md` §3.4 allows a floor push-off from anywhere within ground-check
  reach. `FloorPush_DoesNotChainInMidWater_…` asserts the tighter rule from 27c5260.
- **Tile types:** `World/MAP.md:9,:81` say 6 tile types; there are 17. `CODEBASE_OVERVIEW.md:173,:189`
  still describe four materials, parent-edge sprouts and the eruption planner.
- **Recruit radius:** BACKLOG 3.12 gives 4.5 tiles; the code uses 72 px, which is 6.5 tiles.
- **Fighter plan:** it calls for Glicko-2 with archetype anchors, but the code uses Bradley–Terry
  anchored at 1500. §5.3 says friendly fire is on; the campaign log and a test say off. A test header
  cites `Plans/FIGHTER_GUIDE.md`, which does not exist.
- **Audio and actions:**
  - BACKLOG 7.4 describes `MaxVoicesPerKind = 8`; the code caps voices per kind per frame.
  - `AUDIO_ASSET_LIST.md` lists guard raise, siege pod and thorns as unwired; all three are wired.
  - `HIT_FEEL_PLAN` §3b says the whoosh fires at start; heavies now delay it.
  - `CODEBASE_OVERVIEW.md:298` says there is no `ReadyAction`, but the MAP and the tests still use it.
- **BACKLOG 1.9** ("normal movement should never break blocks") conflicts with the
  PlayerImpactByVelocity header ("double jump breaks sand") and with the owner's allowance for
  running under sand.
- **Bastion:** `Bastion_HoldsFireThroughAWall` makes full cover permanent, but
  `ENEMY_CAPABILITY_FRAMEWORK` §7b says the rail bolt makes cover "a timer, not a solution".
- **Zeus:** the "roof" rule was reversed between two commits and lives only in commits and test
  comments.

**Rules with no test (gaps noticed while classifying)**
- **Plants:** the per-team thorn cell cap; how fast a buried plant drains; a block-eater chewing a
  thorn-reinforced block.
- **Mines:** "own body never sets off own mine" (the guide). The mine test also arms by editing health
  directly.
- **Avalanche V2:** no-proximity-theft at 1 tile (it is tested at 8), shape-invariance, and a rollback
  mid-ride with live carry state.
- **Stages:** no test settles player 1 at the depths spawn point. No test covers lobby training with
  the shipped `SpawnSecondPlayer: true`.
- **Fragile test:** `FighterGuardShoveTests.ARammersTouch_…` calls `FighterPackages.Find("Thornbull")`,
  which is null on competition branches where Thornbull is a holdout, so the test crashes there.

## Appendix: full per-test classification

The classifier tables follow verbatim, one section per batch, each ending with its batch notes. Where a
row disagrees with the SUSPECT table above, the table above is the auditor's final call. That applies
to the downgraded `ExposedCorner` rows and the stale rows held back as rewrite candidates.
`AvalancheForecastTests`' file also holds `ZzzAvalancheForecastCost`, which batch G2 classified (vacuous)
but which is out of scope as a `Zzz` harness.

### Batch A — plant tests + TutorialBlightTests

Classifier A. 11 files, 118 methods (Theory = one row). None red, none skipped, none named in BACKLOG §5
(checked against `.sweepscratch/red.txt`, `skipped.txt`, and a grep of BACKLOG.md for every method name).
Context: commit 87bd7dd ("Plant tests: assert rules, not tuning") already stripped the feel numbers from
these files, and it shows: nearly every assertion reads its numbers from `PlantTuning`, `SiegeBlast`,
`ThornPatches`, `BlockEaterInfection`, `RootBlight` or `TileSpikeWear` at test time.

Doc shorthand: **PLAN** = Plans/PLANT_SEEDS_PLAN.md; **OV** = CODEBASE_OVERVIEW.md "Plants" (lines 376-388);
**WMAP** = World/MAP.md; **TUT** = Plans/TUTORIAL_PLAN.md.

#### MTile.Tests/PlantBlockEaterTests.cs — class PlantBlockEaterTests — 11 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 54 | Plant_OnlyOnEnemyOwnedSolid_AnyPlaceableMaterial | KEEP-DOCUMENTED | - | no | `Assert.False(m.CanPlantBlockEater(6, 0, P1))` (own) / `(8,0)` (unowned) / `(10,0)` (Hardened) | PLAN §4 shared rules ("block-eater roots on an enemy-owned block of any material"), §4.5; Hardened exclusion from BlockEaterInfection.cs header (code only) |
| 89 | Plant_CapIsPerTeam_AndFreesWhenThePatchDies | KEEP-DOCUMENTED | - | no | `Assert.Equal(cap, m.BlockEater.LivePatches(P1))` | reads `MaxLivePatchesPerTeam`; WMAP:22 "1 live patch/team" |
| 117 | Infection_BreaksTheCellThroughTheNormalPath_OnSchedule (Theory x2) | KEEP-DOCUMENTED | - | no | `Tick(m, frames - 1); Assert.Equal(TileState.Solid…); Tick(m,1); Assert.Equal(TileState.Empty…)` | frames read from `EatSecondsFor(type)`; PLAN §4.5 "damaging each through DamageCell so OnTileBroken… behave as for any other break" |
| 139 | Spread_WalksContiguousEnemyCells_OneCellPerInterval | KEEP-DOCUMENTED | - | no | `Tick(m, I - 1); Assert.False(Has(1,5)); Tick(m,1); Assert.True(Has(1,5))` | reads `SpreadIntervalFrames`; PLAN §4.5 spread; `From == FromLeft` is a render field (code only), minor |
| 160 | Spread_StopsAtUnownedOwnAndHardenedCells_AndAtAGap | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, m.BlockEater.Count)` | PLAN §4.5 "Stops at unowned or own terrain — a gap is a firebreak"; Hardened = code header |
| 184 | Spread_ReachesEnemyBlocksPlacedNextToTheInfectionLater | KEEP-DOCUMENTED | - | no | `Assert.True(m.BlockEater.Has(1, 5))` | PLAN §4.5 contiguous enemy-owned spread; also BlockEaterInfection header "patch-up" (code) |
| 197 | BreakingAnInfectedCell_StopsSpreadPastIt | KEEP-DOCUMENTED | - | no | `Assert.False(m.BlockEater.Has(2, 5))` | PLAN §4 table "Cut a gap, break the infected blocks yourself" |
| 215 | ForeignBreaks_ClearTheEntry_EveryPath | KEEP-INVARIANT | - | no | `Assert.Equal(0, m.BlockEater.Count)` after DamageCell/HarvestCell/EditorSetCell | no leaked side-table state on any break path (WMAP:98 cleanup list) |
| 233 | OwnershipLapse_KillsTheInfectionOnThatCell_BlockSurvives | SUSPECT-PINNED-NUMBER | medium | no | `Solid(m, 0, 0, TileType.Stone, P2, placedFrame: -11950)` then `Tick(m, 20); Assert.False(m.BlockEater.Has(0, 0))` | lapse rule is code-header only; `-11950` silently encodes `BlockOwnership.HalfLifeFrames`=3600 × log2(1/MinStrength 0.1) ≈ 11960 — retune half-life and the claim no longer fades within 20 frames. Rewrite candidate: yes (derive placedFrame from HalfLifeFrames/MinStrength, or binary-search the fade frame via `Ownership.TryGet`) |
| 257 | Determinism_IndependentOfInsertionOrder | KEEP-INVARIANT | - | no | `Assert.Equal(Signature(a), Signature(b))` | determinism (dictionary order must not leak, WMAP:98) |
| 286 | SnapshotRestore_MidSpread_ReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.Equal(first, Signature(m))` | rollback round trip |

#### MTile.Tests/Sim/PlantChannelTests.cs — class PlantChannelTests — 10 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 39 | RmbAlone_OnALegalSite_Crouches_Channels_AndPlantsExactlyOne | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantTuning.SeedChannelFrames, plantedAt)`; `Assert.False(Crouched(sim), "the seed crouch ends once the plant is down")` | OV:378 "Press-to-plant is 36 frames from standing (the crouch lands on the press frame)", "once per hold", "after the plant… the player stands"; PLAN §3 |
| 67 | AlreadyCrouchingWithDown_StillPlants | KEEP-DOCUMENTED | - | no | `Assert.True(Crouched(sim), "Down keeps the player low")` | PLAN §3 "the seed crouch then lets go (hold Down to stay low)" |
| 82 | RmbOnAnIllegalCell_DoesNotCrouch (Theory x3) | KEEP-DOCUMENTED | - | no | `Assert.False(Crouched(sim), …); Assert.True(Progress(sim) < 0f)` | PLAN §3 "a non-legal cell does not crouch them"; reach rule OV:379 |
| 95 | RmbOnStone_DoesNotCrouch | KEEP-DOCUMENTED | - | no | `Assert.False(Crouched(sim))` | PLAN §2.10 dirt only + §3 non-legal cell does not crouch |
| 105 | RmbOnTheBlockBar_NeverCrouches | KEEP-DOCUMENTED | - | no | `Assert.False(Crouched(sim))` | PLAN §3: seed crouch is seed-bar-only |
| 116 | AirborneRmb_DoesNothing | KEEP-DOCUMENTED | - | no | `Assert.False(Crouched(sim)…); Assert.Empty(Plants(sim))` | PLAN §3 "RMB in the air does nothing"; the "not on landing either, rest of the hold" extension is code+comment only |
| 142 | Interrupted_Channel_PlantsNothing_AndSpendsNothing (Theory x3) | KEEP-DOCUMENTED | - | no | `Assert.True(Progress(sim) < 0f, "channel cancelled")`; `Assert.True(Pool(sim) >= before, "nothing spent")` | PLAN §3 / OV:378 cancel list (release, jump, hit) "with nothing planted or spent" |
| 179 | SeedCrouch_DoesNotDropOffALedge | KEEP-DOCUMENTED | - | no | `Assert.IsNotType<DropdownState>(…)` | OV:378 "dropdown / fast-fall / ledge & wall drops / tumble DI stay Down-only" |
| 202 | SeedCrouch_Lmb_IsNotACrouchSlash (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(holdDown, crouchSlash)` | OV:378 "`CrouchSlash` declines a crouch held only by it"; with control row |
| 221 | SnapshotRestore_MidChannel_ReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.Equal(first, sim.Checksum())` | rollback round trip of the latched channel |

#### MTile.Tests/Sim/PlantLifecycleTests.cs — class PlantLifecycleTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 32 | Seedling_GrowsToMature_AndMaturingAddsHealthWithoutHealing | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantTuning.SpitterHealth - hit, plant.Health, 3)` | OV:380 "maturing adds MaxHealth − SeedlingHealth, so damage taken growing never heals"; PlantTuning.cs comment |
| 48 | RootBreaking_KillsThePlant | KEEP-DOCUMENTED | - | no | `Assert.True(plant.IsDead)` | PLAN §4 "When its rooting tile breaks, the plant dies" |
| 59 | Burial_IsDormant_Drains_AndLostHealthNeverRecovers | KEEP-DOCUMENTED | - | no | `Assert.True(plant.Health <= drained + 1e-3f, "no regrowth of lost health")` | PLAN §2.4, §2.11, §5 |
| 85 | Burial_FreezesGrowth | KEEP-DOCUMENTED | - | no | `Assert.Equal(g, plant.Growth, 3)` | PLAN §5 "dormant: no growth" |
| 96 | OwnersHits_DoNotLand_OpponentsDo | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantTuning.SeedlingHealth, plant.Health)` then `SeedlingHealth - 0.3f` | PLAN §4 "Its owner's attacks do not damage it"; 0.3 is the test's own hitbox damage, not tuning |
| 120 | SnapshotRestore_RewindsGrowthAndDormancy | KEEP-INVARIANT | - | no | `Assert.Equal(g, after.Growth, 4)` | rollback round trip |
| 138 | SnapshotRestore_RehydratesAPlantThatDiedAfterTheSnapshot | KEEP-INVARIANT | - | no | `Assert.IsType<SpitterPlant>(…); Assert.Equal(EntityKind.PlantSpitter, back.Kind)` | real rehydration path (entity gone at restore) — PLAN §9 Rehydrate entry |
| 164 | ReplayAfterRestore_IsDeterministic | KEEP-INVARIANT | - | no | `Assert.Equal(a, sim.Checksum())` | determinism |

#### MTile.Tests/Sim/PlantRulesTests.cs — class PlantRulesTests — 11 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 14 | DirtFloor_IsLegal_StoneFloor_IsNot | KEEP-DOCUMENTED | - | no | `Assert.False(PlantRules.TryDirtSite(c, 32, Row, out _))` | PLAN §2.10 "Plants root in dirt only" |
| 25 | DirtWall_RootsSideways | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantRoot.Left, right.Root)` | OV:380 root face Below/Left/Right/Above |
| 36 | TryPlant_OnStone_Fails_AndSpendsNothing | KEEP-DOCUMENTED | - | no | `Assert.False(SeedPlanting.TryPlant(…)); Assert.Equal(before, …)` | PLAN §2.10 + §3 nothing spent. Note: never checks the verdict, so a reach/other refusal would also pass; asserting `PlantVerdict` would make it sharper |
| 50 | TryPlant_OnDirt_SpawnsSpitter_AndPaysItsCost | KEEP-DOCUMENTED | - | no | `Assert.Equal(before - PlantTuning.CostFor(SeedKind.Spitter), …, 3)` | PLAN §6.1 one meter; reads CostFor |
| 68 | TryPlant_Refuses_OccupiedCell_OutOfReach_AndUnaffordable | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantVerdict.CantAfford, …)` | OV:377 Evaluate (reach, root, occupancy, cap, cost) |
| 85 | Cap_LivePlantsPerPlayer_Enforced_AndFreesOnDeath | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantVerdict.CapReached, …)` | PLAN §2.1, reads PlantCapPerPlayer |
| 110 | UnbuiltSeeds_AreRefused_AsNotImplemented | SUSPECT-VACUOUS | high | no | `foreach (var k in …Where(k => !SeedPlanting.IsImplemented(k))) Assert.Equal(PlantVerdict.NotImplemented, …)`; `Assert.Empty(Plants(sim))` | `IsImplemented` is true for all five SeedKinds (Entities/Plants/SeedPlanting.cs:17-25), so the loop body never runs and the remaining `Assert.Empty` is trivially true. Scaffolding from M0/M1 |
| 125 | Thorns_PlantThroughTheEntryPoint_AsATilePatch_NotAnEntity | KEEP-DOCUMENTED | - | no | `Assert.True(sim.Chunks.Thorns.IsSeedCell(5, Row)); Assert.Empty(Plants(sim))` | OV:382 thorns are tile state, not entities |
| 140 | BlockEater_PlantsOnAnEnemyOwnedBlock_NotOnOwnOrUnownedOnes | KEEP-DOCUMENTED | - | no | `Assert.True(sim.Chunks.BlockEater.Has(8, FloorRow))` | PLAN §4.5 |
| 165 | Reach_BesideAndBeneath_Accepted_TwoTilesOff_AboveTheHead_AndCeilings_Refused | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantVerdict.OutOfReach, V(6, Row, out _))` | PLAN §3 reach; OV:379 (margin one tile, never above head, no ceiling roots) |
| 194 | Blocks_CanBePlacedOverAPlant | KEEP-DOCUMENTED | - | no | `Assert.True(plant.Dormant); Assert.Equal(pos, plant.Body.Position)` | PLAN §2.4 "Blocks may be placed over a plant"; OV:381 |

#### MTile.Tests/Sim/PlantSeedBarTests.cs — class PlantSeedBarTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 28 | F_TogglesOnPressEdge_AndHoldingDoesNotRepeat | KEEP-DOCUMENTED | - | no | `Assert.True(sim.Player.SeedBarActive)` after 20 held frames | PLAN §3 "Edge-triggered (press, not hold)" |
| 41 | EachBar_RemembersItsOwnSelection | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Foam, sim.Player.ActiveBlockType)` | PLAN §3 "the block selection is remembered across swaps"; Num4 = Foam per OV:181 |
| 63 | BarAndSeed_SurviveSnapshotRestore | KEEP-INVARIANT | - | no | `Assert.Equal(SeedKind.BlockEater, sim.Player.SelectedSeed)` after Restore | rollback round trip (PLAN §9) |
| 83 | SeedBar_CrouchedChannel_PlantsOneSeed_AndNeverPaintsOrCharges (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Single(Plants(sim)); Assert.Equal(0f, m.EruptMove)` | PLAN §3 plain RMB and Shift+RMB plant one seed per channel |
| 113 | SeedBar_EachChannelPlantsOne_UpToTheCap | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantTuning.PlantCapPerPlayer, Plants(sim).Count)` | PLAN §2.1. MIX: setup waits `Crouch(sim, 4.5f)` for meter regen — if seed cost outruns regen this goes red for an economy reason, not a cap one |
| 142 | BlockBar_PlainRmb_StillPaints | KEEP-DOCUMENTED | - | no | `Assert.NotEqual(TileState.Empty, …GetCellState(6, Row))` | PLAN §3 only the seed bar changes RMB |

#### MTile.Tests/Sim/PlantSiegeBlastTests.cs — classes PlantSiegeLanceTests (6) + PlantSiegeBodyTests (7) — 13 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 75 | Hardened_StopsAtTheFirstCell_AndItSurvives | KEEP-DOCUMENTED | - | no | `AssertThrough(map, reach, 0, "hardened")` | PLAN §4.4 table "Hardened — nothing" |
| 87 | PreDamagedCells_CostLess | KEEP-DOCUMENTED | - | no | `Assert.True(reach[0].Broken > freshBroken)` | PLAN §4.4 "an already-damaged block absorbs less" |
| 103 | ScaledDownIncomingDamage_CostsMore | KEEP-DOCUMENTED | - | no | `Assert.True(reach[0].Broken < plainBroken)` | PLAN §4.3/§4.4 "thorned wall absorbs more", reads ReinforceDamageScale |
| 117 | Lanes_SpendIndependently | KEEP-DOCUMENTED | - | no | `Assert.True(reach[1].Broken > reach[0].Broken)` | SiegeBlast.cs header "Each lane carries its OWN full budget" (code only) |
| 128 | Preview_EqualsActualReach_AndDoesNotMutate | KEEP-INVARIANT | - | no | `Assert.Equal(before, Fingerprint(map))`; `Assert.Equal(fired[j].StopX, preview[j].StopX)` | preview is pure and agrees with the real shot |
| 159 | Fire_IsDeterministic | KEEP-INVARIANT | - | no | `Assert.Equal(a, b)` | determinism |
| 262 | Lance_HitsABodyOnTheLine | KEEP-DOCUMENTED | - | no | `Assert.Equal(SiegeBlast.LanceBodyDamage, dmg, 3)` | PLAN §4.4 lance hits bodies; reads constant |
| 271 | Lance_DoesNotHitABodyBehindAVeryThickStoneWall | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, sim.Player.Combat.DamageTaken)` | PLAN §4.4 "more than three layers of stone in the line" is cover; SiegeBlast header "nothing past where it stopped" |
| 280 | Lance_DoesNotHitABodyOffTheLine | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, …DamageTaken)` | PLAN §4 table "step off the line" |
| 288 | Blast_HitsTheOwnerStandingNextToThePod | KEEP-DOCUMENTED | - | no | `Assert.Equal(SiegeBlast.BlastBodyDamage, …, 3)` | PLAN §2.9 not team-filtered |
| 297 | Shot_HitsAnEntityOfAnyFaction_Once | KEEP-DOCUMENTED | - | no | `Assert.Equal(10f - SiegeBlast.BlastBodyDamage, neutral.Health, 3)` | PLAN §2.9 + one HitId per shot (one effect applied once) |
| 318 | Blast_ClearsDirtInTheDisc_AndIsOccludedForBodies | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Empty, map.GetCellState(2, FloorRow))`; `Assert.Equal(0f, …DamageTaken)` | SiegeBlast.cs header "eats dirt and sand outright", "occluded from the muzzle" (code only) |
| 339 | Blast_ReachesTheSameSpotWithoutTheWall | KEEP-DOCUMENTED | - | no | `Assert.Equal(SiegeBlast.BlastBodyDamage, …, 3)` | control for line 318 |

#### MTile.Tests/Sim/PlantSiegePodTests.cs — class PlantSiegePodTests — 15 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 37 | GrowingPod_HasItsOwnHealth_AboveTheSharedSeedling | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantTuning.SiegePodSeedlingHealth, pod.Health)` | PLAN "Decisions needed: Settled 2026-11-20 — siege pod health" |
| 82 | PlantsOnChannelCompletion_AimedAtTheCursor (Theory x3) | KEEP-DOCUMENTED | - | no | `Assert.Equal(ax, pod.Aim.X, 3)` | PLAN §3 "followed during the channel and locked at completion (a cursor within SiegePodMinDrag: the default aim)" |
| 119 | OneAlivePerPlayer_AndTheSlotFreesWhenItFires | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantVerdict.CapReached, …)`; `Assert.Equal(PlantVerdict.Ok, …)` after firing | PLAN §4.4 "one siege pod alive per player"; OV:380 counted separately |
| 153 | FiresExactlyOnce_AfterGrowth_AndIsGoneAfterwards | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, hazardFrames)` | PLAN §2.5 / §4.4 "Fires once … then is gone" |
| 172 | FiredPod_IsUnhittable_AndDoesNotHoldItsCell | KEEP-DOCUMENTED | - | no | `Assert.Empty(hurt.All)` | OV:382 "lingers 0.35 s Spent, unhittable" |
| 184 | Burial_FreezesGrowth_AndDelaysTheShot | KEEP-DOCUMENTED | - | no | `Assert.False(pod.HasFired, "buried time must not count toward ripening")` | PLAN §5 "dormant: no growth, no firing, no ripening" |
| 204 | KilledEarly_NoShot_TerrainUntouched (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, hazard); Assert.Equal(before, TerrainHash(…))` | PLAN §4.4 "Killing the seed early removes it with no blast" + root-death rule |
| 223 | Lance_FromAPlantedPod_AVeryThickStoneWallIsCover | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, p2.Combat.DamageTaken)` | PLAN §4.4 stone-layer cover |
| 243 | HorizontalShot_FromAFloorPod_DoesNotEatTheGroundRow | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.True(Solid(sim, c, FloorRow), $"ground ({c},{FloorRow}) was eaten")` | no doc says a floor pod's level shot must spare the floor; it pins the muzzle choice (`MuzzleFor` = cell centre + half a tile up) that SiegeBlast.cs's header leaves open ("nudge it if that matters"). Plausible intent, unwritten; born with the entity (e069a49), not a fixed bug |
| 262 | Owner_StandingOnTheLine_IsHit | KEEP-DOCUMENTED | - | no | `Assert.Equal(SiegeBlast.LanceBodyDamage, …, 3)` | PLAN §2.9 |
| 275 | APlant_InTheBlastOrOnTheLine_Dies (Theory x4) | KEEP-DOCUMENTED | - | no | `Assert.True(spitter.IsDead, …)` | PLAN §4.4 "kills plants it touches", §2.9; OV:383 PlantEntity.OnHit Hazard rule |
| 303 | TelegraphReach_EqualsTheFiredReach | KEEP-INVARIANT | - | no | `Assert.Equal(shown.Reach, pod.ShotReach, 3)` | what is telegraphed is what fires |
| 333 | ChargingTell_OnlyInTheLastStretch | KEEP-DOCUMENTED | - | no | `Assert.False(pod.Charging)` … `Assert.True(pod.Charging)` | reads SiegePodGrowSeconds/ChargeSeconds; PlantTuning comment "last stretch of growth: the urgent tell" (code only) |
| 347 | SnapshotRestore_ReplaysIdentically (Theory x2) | KEEP-INVARIANT | - | no | `Assert.Equal(a, sim.Checksum())` | rollback incl. the frame before firing |
| 371 | Rehydrates_FromItsEntityData | SUSPECT-VACUOUS | medium | no | `sim.Restore(snap)` straight after `sim.Snapshot()`; `Assert.Equal(pod.Aim, back.Aim)` | the pod is still alive at restore, so `Simulation.Restore` reuses the live instance (Simulation.cs:1043 `if (live.TryGetValue(id, out var existing)) e = existing`) — no rehydration happens despite the name; `pod` and `back` are the same object. Real rehydration of a pod is covered by `SnapshotRestore_ReplaysIdentically` (pod gone after firing, line 357-360) |

#### MTile.Tests/Sim/PlantSnapperTests.cs — class PlantSnapperTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 43 | BitesAnOpponentInRange_AfterTheWindup_NeverTheOwner | KEEP-DOCUMENTED | - | no | `Assert.True(minHp < hp0, …); Assert.Equal(sim.Player.MaxHealth, sim.Player.Health)` | PLAN §4.2 telegraphed bite; §4 owned |
| 65 | OwnerAlone_IsNeverBitten | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, plant.Phase)` | PLAN §4 owned (spike rule) |
| 81 | NoBiteThroughAWall | KEEP-DOCUMENTED | - | no | `Assert.Equal(p2.MaxHealth, p2.Health)` with control | OV:382 / file header sightline; plan answers "wall" |
| 100 | SteppingOutDuringWindup_DodgesTheBite | KEEP-DOCUMENTED | - | no | `Assert.Equal(p2.MaxHealth, p2.Health)` | PLAN §4.2 "a baited bite is a real opening"; "bait the bite" |
| 111 | AfterABite_ItIsSpentUntilTheRearm | KEEP-DOCUMENTED | - | no | `Assert.Equal(p2.MaxHealth, p2.Health)` through `SnapperRearm - 0.4f` | PLAN §4.2 long re-arm; reads SnapperRearm |
| 140 | Burial_ResetsTheWindup_AndNothingBites | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, plant.WindupProgress)` | PLAN §5 dormant = no acting (reset-vs-pause is code-only detail) |
| 155 | Seedling_DoesNothing | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, plant.Phase)` | PLAN §4 "A seedling does nothing" |
| 173 | SnapshotRestore_ReplaysIdentically (Theory x2) | KEEP-INVARIANT | - | no | `Assert.Equal(a, sim.Checksum())` | rollback |
| 190 | Plantable_ThroughTryPlant_AndCountsTowardTheCap | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantTuning.PlantCapPerPlayer, Plants(sim).Count)` | PLAN §2.1 |

#### MTile.Tests/Sim/PlantSpitterTests.cs — class PlantSpitterTests — 10 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 30 | Mature_SpitsAtTheOpponent_AndHurtsThem | KEEP-DOCUMENTED | - | no | `Assert.True(minHp < p2.MaxHealth, "the spit should land on P2")` | PLAN §4.1. MIX: P2 parked at 14 tiles assumes `SpitterRangeTiles` ≥ 14 (now 20) |
| 52 | FiresNoMoreThanOnceAPeriod | KEEP-DOCUMENTED | - | no | `Assert.True(spawned <= (int)(window / SpitterShotPeriod) + 1)` | PLAN §4.1 one shot / period; reads constant |
| 70 | OwnerAlone_IsNeverTargeted | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, Spits(sim))` | PLAN §4 owned |
| 81 | OpponentOutOfRange_OrBehindAWall_IsNotTargeted | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, Spits(sim))` (P2 at 30 tiles; walled) | PLAN §4.1 "in range with line of sight". MIX: "30 tiles: out of range" pins range < 30 tiles; could read SpitterRangeTiles |
| 94 | Buried_DoesNotSpit | KEEP-DOCUMENTED | - | no | `Assert.False(plant.IsMature); Assert.Equal(0, Spits(sim))` | PLAN §5 |
| 122 | Shot_EndsTheFrameItHitsTheOpponent_WithKnockback_Hitstun_AndShotDamage | KEEP-DOCUMENTED | - | no | `Assert.Equal(PlantTuning.SpitterShotDamage, p2.MaxHealth - p2.Health, 3); Assert.True(p2.Combat.HitstunActive)` | PLAN §4.1 poke tier; reads constant |
| 145 | Shot_StoppedByTerrain_IsRemoved | KEEP-DOCUMENTED | - | no | `Assert.True(shot.IsDead || !sim.Entities.Contains(shot))` | PLAN §4 table "Wall its sightline" |
| 155 | Shot_NeverHitsOrBurstsOnItsOwner | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, bursts)` | PLAN §4 owned |
| 168 | Shot_RaisesOneBurstOnImpact | KEEP-INVARIANT | - | no | `Assert.Equal(1, bursts)` | one effect raised once |
| 178 | Shot_SnapshotRestoreInFlight_ReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.Equal(a[i], (sim.Checksum(), p2.Health))` | rollback |

#### MTile.Tests/Sim/PlantThornTests.cs — classes PlantThornTileTests (11) + PlantThornCombatTests (5) — 16 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 64 | Plant_NeedsAnOpenCellAgainstDirt_AndIllegalHasNoSideEffects | KEEP-DOCUMENTED | - | no | `Assert.False(stone.TryPlantThornPatch(10, FloorRow - 1, P1))`; `Assert.Equal(h0, stone.TerrainHash)` | PLAN §4 "a thorn patch needs dirt only for its seed cell" |
| 101 | Spreads_OneCellPerInterval_NearestFirst_OnAnySolidFace | KEEP-DOCUMENTED | - | no | `Assert.Equal(2, map.Thorns.CellCount)` at `Interval`; `IsThornCell(19, …) // nearest, left on ties` | PLAN §4.3 one per ~1.5 s; offshoots follow the spike rule (§4). The left-first tie-break is code-only |
| 128 | Spreading_IsDeterministic | KEEP-INVARIANT | - | no | `Assert.Equal(a.TerrainHash, b.TerrainHash)` | determinism |
| 148 | Patch_StaysWithinRadius_OfItsSeed | KEEP-DOCUMENTED | - | no | `<= ThornPatches.MaxRadius` | PLAN §4.3 cap R; reads constant |
| 160 | Patch_StopsAtMaxCells | KEEP-DOCUMENTED | - | no | `Assert.Equal(ThornPatches.MaxCellsPerPatch, map.Thorns.CellCount)` | PLAN §4.3 cap N |
| 171 | Team_LivePatches_AreCapped_PerTeam_AndFreeWhenTheSeedDies | KEEP-DOCUMENTED | - | no | `Assert.False(map.CanPlantThornPatch(X(cap), …, P1))` | PLAN §4.3 "limited number of patches (start 2)"; reads MaxPatchesPerTeam |
| 189 | SeedKnockedOff_StopsSpreading_OffshootsRemain | KEEP-DOCUMENTED | - | no | `Assert.False(map.Thorns.Patches[0].Spreading)` | PLAN §4.3 "a patch whose seed cell is knocked off stops spreading" |
| 209 | ClearedThornCells_LeaveTheTable_ByEveryPath | KEEP-INVARIANT | - | no | `Assert.Equal(0, map.Thorns.PatchCount)` | no leaked side-table state (WMAP:98) |
| 243 | ThornedBlock_TakesHalfDamage_OnlyWhileTheThornStands | KEEP-DOCUMENTED | - | no | `Assert.Equal(0.4f * ThornPatches.ReinforceDamageScale, …, 4)` | PLAN §4.3 reinforcement, any face, only while the thorn stands |
| 266 | HandPlacedSpike_DoesNotReinforce | KEEP-DOCUMENTED | - | no | `Assert.Equal(0.4f, map.Damage.Get(20, FloorRow), 4)` | PLAN §4.3 "only thorn-grown spikes reinforce" |
| 279 | Table_RoundTripsThroughTerrainSnapshot_MidSpread | KEEP-INVARIANT | - | no | `Assert.Equal(hash0, map.TerrainHash)`; `Assert.Equal(cellsA, CellsOf(map))` | rollback |
| 341 | ThornPatch_HurtsTheOtherTeam_NotItsOwner | KEEP-DOCUMENTED | - | no | `Assert.True(p2.Health < h2); Assert.Equal(p1.MaxHealth, p1.Health)` | PLAN §4 table "hurts the other team" |
| 361 | Sim_SnapshotRestore_ReplaysThornGrowthIdentically | KEEP-INVARIANT | - | no | `Assert.Equal(sums[f], sim.Checksum())` | rollback |
| 382 | Checksum_SeesTheThornTable | KEEP-INVARIANT | - | no | `Assert.NotEqual(a.Checksum(), b.Checksum())` | checksum covers the table (WMAP:22/98) |
| 405 | Swing_OverThornAndBlock_DealsReducedDamage_ThenStripsTheThorn | KEEP-DOCUMENTED | - | no | `Assert.Equal(0.4f * ReinforceDamageScale, …)` then `+ 0.4f` | WMAP:99 + PLAN campaign log M4 "Same-swing rule". MIX: one swing of 0.4 stripping the thorn silently needs 0.4 ≥ `TileSpikeWear.Toughness` (0.35) |
| 424 | Swing_OverHandPlacedSpike_WearsItLikeAThorn | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Spike, …)` after two frames of one attack, `Empty` after a second attack | PLAN "Settled 2026-11-20 — every spike comes off to attacks, by one rule"; reads `TileSpikeWear.Toughness` |

#### MTile.Tests/Sim/TutorialBlightTests.cs — class TutorialBlightTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 38 | Zone_Membership_IsTheRectangle | KEEP-INVARIANT | - | no | `Assert.False(m.Blight.InZone(20, 5))` | API contract of a pure rect test (exclusive right/bottom edge) |
| 48 | PlayerBlock_InZone_IsEatenShortlyAfterTurningSolid | KEEP-DOCUMENTED | - | no | `Tick(m, RootBlight.EatDelayFrames)… Solid`; `Tick(m,1)… Empty` | TUT §5 "player-owned block … inside a zone is eaten in a fraction of a second"; reads EatDelayFrames |
| 62 | PlayerBlock_OutsideZone_Stays | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Solid, …(30, Floor - 1))` | TUT §5 zones are rects |
| 72 | NaturalTerrain_InZone_Stays | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, m.Blight.DoomedCount)` | TUT §5 "player-owned"; RootBlight.cs header "Unowned terrain … is never touched" |
| 85 | PlayerSprout_InZone_NeverStands_OutsideItGrows | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Empty, …(5, Floor - 1))` | TUT §5 "Growing sprouts inside a zone are eaten too, so a half-grown block is not a foothold" |
| 102 | CancelledSprout_LeavesSnatch_ThatExpires_CellNeverSolid | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, m.Blight.SnatchedCount)`; `Assert.Equal(0, breaks)` | RootBlight.cs header (code only): quiet cancel, keyed by cell, lives SnatchLifetimeFrames; reads constant |
| 134 | Root_ResistsDamageThatBreaksStone_AndFollowsHardenedRules | KEEP-DOCUMENTED | - | no | `Assert.False(m.DamageCell(27, Floor - 1, stoneHP * 2f))`; `Assert.Equal('R', StageSaver.TileChar(in t))` | TUT §5 "unbreakable, unplaceable, ungrabbable … Level char R" |
| 151 | Snapshot_MidEat_ReplaysToSameChecksum | KEEP-INVARIANT | - | no | `Assert.Equal(sums[i], sim.Checksum())` | rollback; TUT §5 "Snapshot-safe and folded into the checksum" |
| 180 | Snapshot_MidSnatch_ReplaysToSameChecksum | KEEP-INVARIANT | - | no | `Assert.Equal(at, sim.Checksum())` | rollback |

#### Batch notes

**Counts.** 118 methods: KEEP-INVARIANT 23, KEEP-DOCUMENTED 91, KEEP-REGRESSION 0, SUSPECT-PINNED-NUMBER 1,
SUSPECT-SNAPSHOT 0, SUSPECT-ASSUMED-DESIGN 1, SUSPECT-VACUOUS 2, SUSPECT-STALE 0. The only high-confidence
suspect is `PlantRulesTests.UnbuiltSeeds_AreRefused_AsNotImplemented`.

**Patterns.**
- The 87bd7dd pass worked: numbers are read from `PlantTuning` / `SiegeBlast` / `ThornPatches` /
  `BlockEaterInfection` / `RootBlight` / `TileSpikeWear` almost everywhere, and the siege lance tests assert
  material *orderings* (more/less/equal) rather than cell counts.
- Residual implicit pins, all low-risk, noted inline as MIX: spitter range vs. 14-tile and 30-tile P2 parking
  (PlantSpitterTests:30, :81); a 0.4 tile hit being ≥ `TileSpikeWear.Toughness` (PlantThornTests:405); the
  4.5 s meter-regen wait in PlantSeedBarTests:113; and the ownership-fade literal `-11950` (PlantBlockEaterTests:233,
  the one PINNED row).
- Snapshot tests here all go through real `Simulation.Restore`, apart from the misnamed
  `Rehydrates_FromItsEntityData` (live instance reused, so nothing is rehydrated).

**Coverage gaps (not bugs, just untested rules).**
- `ThornPatches.MaxCellsPerTeam` (24, PLAN §4.3 "per player: at most M thorn cells") has no test. Each test
  stays under it.
- Nothing tests the §5 burial drain *rate* (a full pool dies in `BuryKillSeconds`). `Burial_IsDormant_Drains…`
  only asserts that it eventually dies within 120 s.
- Nothing covers a block-eater infection on a thorn-reinforced block, which is the §4.3 "covers … the
  block-eater alike" claim.

**Doc contradictions (the tests follow the newer rule; the docs are stale).**
- World/MAP.md:100 says hand-placed spikes are never knocked off by hits, and BACKLOG.md 3.19 item (3) says the
  same. The PLAN's "Settled 2026-11-20 — every spike comes off" and `TileSpikeWear` replaced that rule, and
  `Swing_OverHandPlacedSpike_WearsItLikeAThorn` asserts the new one.
- BACKLOG.md 3.19 item (5) says the siege pod has only 0.5 seedling health. That was superseded by
  `SiegePodSeedlingHealth` 1.5 (PLAN, settled 2026-11-20), which `GrowingPod_HasItsOwnHealth…` asserts.
- CODEBASE_OVERVIEW.md:382 says the siege pod has a "whole 20 s growth". It is 6 s (`SiegePodGrowSeconds`, PLAN §4.4
  "retuned from 20 s on 2026-11-19"). The PLAN campaign log line for M3 also still says 20 s.
- CODEBASE_OVERVIEW.md:384 says seed prices are "costs in stone-equivalents … × stone's BuildCost". PlantTuning.cs
  says they are plain meter units since 2026-11-20 (and the PLAN "Prices" entry agrees).

**Possible real issues papered over / emergent behaviour.**
- `Blocks_CanBePlacedOverAPlant`: a buried plant stays hittable through its covering block. PLAN "Decisions
  needed" leaves this open and no test pins either answer, which is correct while it is undecided.
- `PlantSiegePodTests.FiresExactlyOnce…` asserts `Assert.False(Solid(sim, 10, FloorRow)) // the blast ate its
  root`. A floor pod always destroys its own root cell when it fires. That is harmless today because the pod is
  gone anyway, but it means any future "pod survives / re-arms" variant would die to its own root rule.
- `APlant_InTheBlastOrOnTheLine_Dies` needs a Hardened root and a comment about spawn order ("the spitter also
  updates before it each frame, so the fire frame's root check has already passed"). So a plant whose dirt root
  the blast breaks dies either by root or by hit, depending on entity update order. The outcome is the same,
  but the cause depends on the order.
- `HorizontalShot_FromAFloorPod_DoesNotEatTheGroundRow` shows that from a cell-centre muzzle one lane runs along
  the floor row and would trench the ground. The pod avoids this only because of `MuzzleFor`'s half-tile lift.
  Any other `SiegeBlast.Fire` caller (bots' preview, future sources) placed on a cell centre gets the trench.

**Helpers a deletion would orphan.** Deleting `UnbuiltSeeds_AreRefused_AsNotImplemented` leaves
`PlantVerdict.NotImplemented` and `SeedPlanting.IsImplemented`'s false branch with no test. Both are dead while all
five seeds are built. Deleting `Rehydrates_FromItsEntityData` orphans nothing.


### Batch B — enemy-type tests (classifier output)

Scope: the 21 files in `.sweepscratch/files_B.txt`, 141 `[Fact]`/`[Theory]` methods. None of them is in today's `red.txt` or `skipped.txt`. Four are named in BACKLOG §5 (the "Known-failing" baseline), but all four are green now.

Where rules live for this batch. Three sources are real docs:
- **Plans/ENEMY_CAPABILITY_FRAMEWORK.md §7b** covers the gauntlet trio and the Template.
- **Entities/MAP.md** covers the snapshot and cling invariants and `CreateEnemy` dispatch.
- **todo.txt:1-19** covers the bird_cliff minigame and the dive bird.

Two more are weaker:
- **todo_done.txt:111-115** covers Stormcaller.
- **BACKLOG 3.20** covers the creature stun split.

Every other enemy's rules exist only in the long header comment of its own source file (`Entities/Enemies/Types/<X>Enemy.cs`). The brief calls that "code+commit only" (weak). It is cited as `hdr` below.

Abbreviations: `E-MAP` = Entities/MAP.md; `ECF` = Plans/ENEMY_CAPABILITY_FRAMEWORK.md; `hdr` = the enemy source file's header comment (code-only).

#### MTile.Tests/Sim/AspidEnemyTests.cs — class AspidEnemyTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 24 | Aspid_HoldsItsStandOffAboveThePlayer | SUSPECT-PINNED-NUMBER | medium | no | `Assert.InRange(dist, 75f, 150f); // around PreferredRange (110)`; `to.Y < -30f` | The rule (hover diagonally above at a stand-off) is in hdr only. The band hand-copies the public `AspidController.PreferredRange` 110 ±35. Rewrite candidate: yes (read `PreferredRange`; assert \|dist−PR\| < SlowRadius and to.Y < 0) |
| 42 | Aspid_FiresFansOfThreeAndHitsAStandingPlayer | KEEP-DOCUMENTED | - | no | `maxBalls >= 3`; `DamageTaken > 0f` | E-MAP "fireball fans"; hdr "fans of three". Code+MAP only. The count of 3 is a private constant |
| 60 | Aspid_SpreadsOutFromOtherEnemies | KEEP-DOCUMENTED | - | no | `minGap > 30f` | hdr "Several of them spread out rather than stacking" (code-only). 30 is under `SeparationRadius` 52 |
| 85 | Aspid_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[f - K], replay)` | Rollback round trip |

#### MTile.Tests/Sim/BirdCliffStageTests.cs — class BirdCliffStageTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 17 | PillarGeometry_IsHighNarrowStoneWithThickDirtCap_AndBothOverlays | KEEP-DOCUMENTED | - | no | `Assert.Equal(Stages.BirdCliffHalfTop * 2, topWidth)`; `LivingRoots.Has` && `RotOverlay.Has` | todo.txt:19 "high, narrow, stone pillar, capped by a thicker layer of dirt … living wood regeneration and rot". Reads the Stages constants. MIX: `stoneRows >= 45` is pinned, and "monotone taper / zero standable ledges" is an unwritten extra |
| 96 | CliffOverlays_RegenerateBrokenDirtAndDecayBlocksPlacedOnTop | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Dirt, …)` after `DefaultRegenFrames`; placed block Empty after `DecayFrames` | todo.txt:15-16 (living root regenerates; rot destroys blocks placed on top). Durations are read from config |
| 128 | FlockEscalatesOverTime_AndVoidKnockOffResetsRunWhileKeepingBest | KEEP-DOCUMENTED | - | no | `escalatedBirds >= 4`; `Assert.Equal(2, resetBirds)`; `StageVars[2] >= bestBeforeFall` | todo.txt:19 "over time, more and more birds"; todo.txt:7 "reset birds on player death". MIX: an initial flock of 2, ≥4 by frame 1600, and raw `StageVars[i]` index semantics are pinned. The player is teleported every frame, not driven |
| 186 | SnapshotRestore_ReproducesBirdCliffDeterministically | KEEP-INVARIANT | - | no | `Assert.Equal(hashA, hashB); Assert.Equal(varsA, g.StageVars)` | Rollback determinism |
| 221 | BirdCliffBirds_AreOneHitFragile_AndExplodeWithInstantDeathAndImmediateFlockReset | KEEP-DOCUMENTED | - | no | `b.OneHitKill`, `b.ExplosiveDive`, `Health <= 0.05f`; `deathFrame >= 0`; `Assert.Equal(2, newBirds.Count)` | todo.txt:5 "lower bird HP to zero in bird_cliff", :9 "explode and cause instant death on hit", :1 "bounce … before dying", :7 reset. MIX: bounce `> 20f` px |
| 299 | PlayerRespawn_WhenSpawnBlockedByBlocks_LineSearchesUpToFirstEmptySpace | KEEP-DOCUMENTED | - | no | `Bounds.Bottom <= highestPlacedRow*TileSize + 0.5f`; no solid cell overlaps the body | todo.txt:8 "never spawn inside blocks (line search up from default spawn to first empty space)". Also a regression gate |

#### MTile.Tests/BirdTests.cs (path MTile.Tests/Sim/BirdTests.cs, namespace MTile.Tests) — class BirdTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 58 | PatrolsBackAndForthAtAConstantAltitude | KEEP-DOCUMENTED | - | no | `reversals >= 3`; `maxY - minY < 1f` | The patrol + GravityScale-0 contract is in the test header and the blueprint (code-only; FIGHTER_DESIGN_PLAN lists Bird). MIX: `InRange(maxX - minX, 100f, 420f)` mirrors LegSeconds 2.4 × 80 px/s |
| 98 | DamagesThePlayerOnContact | KEEP-DOCUMENTED | - | no | `hp > 0f` "Touching the bird should cost the player HP." | Contact-hazard blueprint (code-only). A smoke gate |
| 113 | ContactDamageRepeatsOnItsCooldownAndNotEveryFrame | KEEP-DOCUMENTED | - | no | `hitFrames.Count >= 2`; `Assert.InRange(gap, 40, 80)` | Contract "fresh HitId per Enter so contact repeats" (test header + EnemyContactAction; code-only). MIX: the gap band mirrors ActiveWindow 0.10 + Cooldown 0.85. Rewrite: read `ActionSpec.Default(Contact)` |
| 148 | KeepsFlyingAfterLandingAContactHit | KEEP-INVARIANT | - | no | `travelled > 20f` "is it setting Committed?" | Guards the "contact action must not set Committed" trap. Holds under any tuning (the 20 px floor is loose) |
| 168 | HillStageSpawnsPatrollingBirds | KEEP-INVARIANT | - | no | `Assert.False(TileQuery.IsSolidAt(chunks, b.Body.Position…))`; `maxDrift > 30f` | No spawn inside terrain. MIX: `birds.Count >= 2` is stage content. Note: it builds `new Simulation(chunks, stage.PlayerSpawn, stage.Populate)`, not the real stage boot, and silently `return`s if `Levels/` is missing |

#### MTile.Tests/Sim/CreatureStunCombatTests.cs — class CreatureStunCombatTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 29 | HeavyCreatureHit_Pulser_StillStuns | KEEP-DOCUMENTED | - | no | `Assert.True(sim.Player.Combat.StunActive, "The Pulser's pulse (dv 260) must still stun the player.")` | BACKLOG.md:102 (3.20) lists Pulser among the declared stuns |
| 44 | LightCreatureHit_TemplateSwing_DoesNotStun | KEEP-DOCUMENTED | - | no | `Assert.False(stunned, "A light creature swing must not stun.")` | BACKLOG.md:102 (3.20); CLAUDE.md "stun is declared per hitbox, never inferred" |
| 74 | SpecActions_StunWhereTheOldLineDid | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, CombatState.CreatureStunFor(new Vector2(524f, 0f)))` / `…(525f…) == DefaultStunSeconds` | BACKLOG.md:102 "stock shove 716 and Wardstep's melee 579 stun … the old dv-210 line moved". The 525 boundary is the documented dv-210 line |
| 91 | CreatureHit_StunsOnlyWhenDeclared | KEEP-DOCUMENTED | - | no | `Assert.False(bare.Combat.StunActive, "An undeclared creature hit must not stun, however hard.")` | CLAUDE.md conventions "stun is declared per hitbox (`StunSeconds`), never inferred"; BACKLOG 3.20 |

#### MTile.Tests/Sim/DiveBirdTests.cs — class DiveBirdTests — 12 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 68 | SwarmingMode_PatrolsBackAndForthAbovePlayerAtClearDistance | KEEP-DOCUMENTED | - | no | `minAltitudeClearance > 40f`; `reversals >= 2`; `maxX - minX > 140f` | todo.txt:19 "swarming mode, in which they fly back and forth a decent distance away". MIX: `InRange(maxSimultaneousDivers, 1, 2)` is an unwritten flock cap (code-only), plus the px floors and a sprite-sync check |
| 149 | DiveAndMissRecovery_TransitionsThroughWindupAndSwoopArcBackToSwarm | KEEP-DOCUMENTED | - | no | `sawWindupTelegraph`; `recoveredToSwarm`; `DamageTaken == 0` | todo.txt:19 "if they miss, they should go back to swarming"; todo.txt:6 telegraph. MIX: arc-shape floors `nadirY > start + 35f`, `endY < nadir - 8f` |
| 214 | UnblockedDive_ConnectsOnStationaryPlayerWithHighKnockback | KEEP-DOCUMENTED | - | no | `peakSpeed > 200f`; `sawLaunch`; `displacedX > 25f` | todo.txt:19 "on impact, the birds should do fairly high knockback". MIX: 200 px/s and 25 px floors |
| 256 | InvincibleDuringDive_WhileVulnerableDuringSwarmAndWindup | SUSPECT-ASSUMED-DESIGN | medium | no | `Assert.Empty(hurtboxes.All)` during the plunge; `glideSpeed < climbStartSpeed * 0.65f`; `peakSpeed > launchSpeed + 120f` | Dive invulnerability and a vulnerable glide-out are written nowhere: todo.txt:19 only says birds can be hit away by a correctly timed slash. Commit e02f5b8 is a "Backup". MIX: physics-shape ratios pinned |
| 340 | ClodHitAndTwoHpDeath_KillsDiveBird | KEEP-DOCUMENTED | - | no | `Assert.Equal(2f, bird.MaxHealth)`; `InRange(bird2.Health, 0.7f, 0.9f)` | todo.txt:19 "hitable by clods … die after say 2 hp of damage". MIX: the 0.2 HP per clod block is pinned through budgets 10/6 |
| 394 | SnapshotRestoreRoundTrip_IsBitExactAcrossAllFourModes | KEEP-INVARIANT | - | no | `Assert.Equal(live[i], Probe(s))` | Rollback round trip, including despawn + Rehydrate |
| 479 | WindupTelegraph_StopsCruiseFlapsUpAndFlashesBeforeSwoop | KEEP-DOCUMENTED | - | no | `windupMinY <= windupStartY - 8f`; `poisedSpeed < 20f`; `sawFlashCue` | todo.txt:6 "visible stop to flight, a flap up, a subtle flash …, and then the arc". MIX: 8 px / 20 px/s / `t.Count >= 10` |
| 535 | LethalHit_EntersDyingBounce_UntargetableHarmlessAndBouncesOffTerrain_ThenDespawns | KEEP-DOCUMENTED | - | no | `Assert.Equal(DiveBirdMode.Dying, bird.Mode)`; `movingFrames >= 12`; `maxSpinDelta > 1.0f`; floor ricochet `Velocity.Y < -40f` | todo.txt:1 "bounce off of hit a little bit before dying". MIX: the alpha fade bands (0.25–0.90), spin and displacement floors, and the terrain ricochet are unwritten detail |
| 659 | JumpingOverDiveArc_ClearsSwoopCleanly_AndEntersLowVulnerableGlideOut | SUSPECT-ASSUMED-DESIGN | medium | no | `"A Low dive should hit a crouched player (jumping is required to clear it)."`; `climbMinSpeed < climbEntrySpeed * 0.40f` | The Low (jump-only) / High (duck-only) dive split is written nowhere; todo.txt:19 says only "slow enough to dodge, but not easy to dodge". MIX: pinned climb ratios |
| 765 | DuckingUnderHighDive_ClearsSwoopCleanly_WhileStandingPlayerIsHit | SUSPECT-ASSUMED-DESIGN | medium | no | `"A High dive should hit a standing player cleanly."`; crouched branch `DamageTaken == 0` | Same unwritten Low/High split as line 659 |
| 834 | FlockExecutesVariedDiveHeights_LowJumpableAndHighDuckable | SUSPECT-ASSUMED-DESIGN | medium | no | `InRange(c, LowDiveMinClearance - 1f, LowDiveMaxClearance + 1f)`; `highClearances.Min() - lowClearances.Max() >= 7.5f` | Reads the bands from DiveBirdEnemy constants, but the two-band design is unwritten. The 7.5 px separation is pinned |
| 888 | FlockExecutesVariedDiveAngles_FlatSkimsAndAngledStoops | SUSPECT-ASSUMED-DESIGN | medium | no | `minAngle < 0.12f` (<7°), `maxAngle > 0.22f` (>12.5°) | "Flock should produce flat skims and angled stoops" is unwritten, and both angle thresholds are hard-coded |

#### MTile.Tests/Sim/EnemySpawnerTests.cs — class EnemySpawnerTests — 10 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 47 | Spawner_CapsAtMaxLive_NeverExceeds | KEEP-INVARIANT | - | no | `Assert.Equal(3, max)` with `cap: 3` | API contract: the cap is a ctor argument |
| 57 | Spawner_FirstSpawnAfterShortDelay_NotAtFrameZero | KEEP-DOCUMENTED | - | no | `Assert.Empty(Turrets(sim))` at frame 1; `Assert.Single` after 1.2 s | EnemySpawner.cs header "It starts at FirstDelay" (public const 1 s; code-only). The 1.2 s window implicitly mirrors FirstDelay. Rewrite: use `EnemySpawner.FirstDelay` |
| 67 | Spawner_KillOne_ResumesButNotInstantly | KEEP-INVARIANT | - | no | `Assert.Single(Turrets(sim)); // half an interval later: still waiting` | Interval contract, relative to the test's own `interval: 2f` (hdr "a kill never refills instantly") |
| 83 | Spawner_Destroyed_StopsForGoodAndDespawns | KEEP-INVARIANT | - | no | `Assert.Null(Nest(sim)); … Assert.Empty(Turrets(sim))` | hdr "stops for good once destroyed" |
| 98 | Spawner_PlayerHitDestroysIt | KEEP-DOCUMENTED | - | no | `Assert.Null(Nest(sim))` after a 5-dmg hit | E-MAP "EnemySpawner.cs rooted nest"; hdr "Players hit it through its ordinary hurtbox". Code-only |
| 111 | Spawner_StaysPut_AndSpawneesStartInOpenSpace | KEEP-INVARIANT | - | no | `Assert.Equal(NestPos, …)`; spawnees not in solid | Rooted + no spawn in terrain |
| 121 | Spawner_IgnoresSameKindOutsideLocalRadius | KEEP-INVARIANT | - | no | `Assert.Equal(2, near.Count); Assert.Equal(5, Turrets(sim).Count)` | Radius contract (ctor arg) |
| 137 | Spawner_SnapshotRestore_RecreatesDestroyedNestWithConfig | KEEP-INVARIANT | - | no | `Assert.Equal(0.7f, nest.Interval); Assert.Equal(timerAtSnap, nest.Timer)` | Rehydrate round trip (E-MAP: EnemySpawner packs its config into EntityData slots) |
| 170 | Spawner_ReplayAfterRestore_IsDeterministic | KEEP-INVARIANT | - | no | `Assert.Equal(ca, a.Checksum())` | Determinism |
| 183 | CreateEnemy_SubclassRegisteredAndLocalBlueprint | KEEP-DOCUMENTED | - | no | `Assert.Throws<InvalidOperationException>(() => EntityFactory.CreateEnemy(EntityKind.Bullet, p))` | E-MAP "Dispatch order: … local Blueprints, then SubclassEnemy … CreateEnemy throws for any kind none of them resolve" |

#### MTile.Tests/Sim/FrogEnemyTests.cs — class FrogEnemyTests — 10 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 54 | Frog_IsOneBlockTall_AndAlternatesRestingAndHopping | KEEP-DOCUMENTED | - | no | `Assert.Equal(Chunk.TileSize, frog.Body.Bounds.Height, 3)`; `hops >= 2`; `DamageTaken == 0` | hdr "Each frog is one block tall … rest, then hop … harmless" (code-only). MIX: `restFrames > n/4`, apex `> 2 tiles` |
| 79 | Frogs_SpreadApart | KEEP-DOCUMENTED | - | no | `span > 100f` | hdr "biased away from the frogs crowding it, so the swarm spreads" (code-only). 100 px floor |
| 94 | Swarm_DividesPastTwentyFour_ThenOnlyMakesMutants_AndStaysUnderTheCap | KEEP-DOCUMENTED | - | no | `max <= FrogEnemy.Cap`; `Assert.Equal(0, normalsBornAbove)` | hdr "splits … up to SwarmCap". Reads Cap/MutantsAbove. "Only mutants above 24" is code-only. MIX: `mutantsBorn > 4` in 90 s |
| 126 | MutantBurst_BarelyMarksDirt | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Solid, sim.Chunks.GetCellState(gx, gy))` | FrogEnemy.cs:90 "BlastTileDamage: a tenth of a dirt tile's health … Ten bursts … to break it" (code-only). Relative to the material table |
| 143 | Mutant_LeapsOntoAStandingPlayerAndBursts | KEEP-DOCUMENTED | - | no | `Assert.Equal(FrogEnemy.BlastDamage, dmg, 3)`; `Assert.Empty(Frogs(sim))` | hdr "leaps at the nearest player … bursts on the first body it touches, and dies with the burst". Reads BlastDamage |
| 164 | Frogs_SurviveASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[f - K], Probe(live))`; `grown > 6` | Rollback round trip (the split must happen inside the window) |
| 212 | Mutant_AimsAtThePlayer_OrAheadOfThem | KEEP-DOCUMENTED | - | no | `current > 0`; `ahead > 0` | hdr "half the time at where they stand, half the time at where their speed will have carried them". MIX: inverts the private LeapVelocity formula (`0.75f * L / (1f - L / 600f)`) in the test, a mirror of private math |
| 254 | Frog_ClimbsOntoAHigherLedge | KEEP-DOCUMENTED | - | no | `onTop >= 0` "No frog got onto a 3-high ledge beside it in 12 s." | hdr "It wants to climb: a ledge within reach … pulls the hop onto it" (code-only) |
| 279 | Wall_StopsFrogs_UntilTonguesEatIt_AndFlushBlocksAreLeftAlone | KEEP-DOCUMENTED | - | no | `leftmost > 32*TileSize`; `late < early`; `Assert.Equal(12, level); Assert.Equal(14, floor)` | hdr "Walls stop it … eats a block … only one a player built, and only one that is not flush with the ground" (code-only). MIX: `early >= 10` after 2 s |
| 314 | Mutant_HaltedByAWall_BurstsAgainstIt | KEEP-DOCUMENTED | - | no | `InRange(at.X, 32*TileSize, 32*TileSize + FrogEnemy.Width)`; player dmg 0 | hdr "or against a wall that halts its leap" |

#### MTile.Tests/Sim/GauntletEnemyTests.cs — class GauntletEnemyTests — 11 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 58 | Bastion_ChargesThenFiresARailBolt | KEEP-DOCUMENTED | - | no | `Assert.InRange(firstBoltFrame, 60, 120)` | ECF §7b "1.35s windup draws the exact firing line". MIX: the frame band mirrors 81f. Rewrite: read the rail-shot windup from ActionSpec |
| 82 | Bastion_DoesNotChargeWhenThePlayerIsInsideItsGuard | KEEP-DOCUMENTED | - | no | `Assert.False(HasKind(sim, EntityKind.RailBolt), "Bastion fired at point-blank range…")` | ECF §7b "the counterplay is to … close inside `MinRange`" |
| 99 | Bastion_HoldsFireThroughAWallAndOpensUpWhenItIsGone | SUSPECT-ASSUMED-DESIGN | low | no | `"Bastion fired through a solid wall on frame {f}."`; then `fired` after BreakCell | The line-of-sight gate is code+test only. ECF §7b says the bolt "eats terrain … so cover is a timer, not a solution", while this test makes full cover a permanent solution. Possible doc contradiction; low because the rationale ("otherwise it excavates its own room") is sensible |
| 136 | RailBolt_ChewsThroughTerrainButOnlyForItsBudget | KEEP-DOCUMENTED | - | no | `solidAfter < solidBefore`; `CountSolid(chunks, 0, 15, FloorTy, FloorTy) == 16` | ECF §7b "eats terrain (`HitTargets.All`)". The name says "only for its budget" but nothing asserts the budget cap: the weak-assertion pattern |
| 183 | Pouncer_HopsOffTheGroundAndClosesOnThePlayer | KEEP-DOCUMENTED | - | no | `rise > 24f`; `Δx > 60f` | ECF §7b Pouncer "hops surface to surface". Floors are loose |
| 207 | PounceSlam_HitsHarderFromHigherUp | KEEP-DOCUMENTED | - | no | `deep > shallow * 1.25f` | ECF §7b "damage and knockback scale with live fall speed, so height *is* the damage stat" |
| 247 | Latcher_HangsFromTheCeilingIndefinitely | KEEP-DOCUMENTED | - | no | `worstY < TunnelMidpointY` | ECF §7b Latcher "crawls floors, walls and ceilings" |
| 270 | Latcher_LashesFromTheCeilingWithoutLettingGo | KEEP-REGRESSION | - | no | `"Latcher fell off the ceiling while attacking"` | ECF §7b framework change 3 (the cling dropped on commit) |
| 300 | WantAttack_False_SuppressesActionSelection | KEEP-REGRESSION | - | no | `"A vetoed brain still fired on frame {f}."` | ECF §7b framework change 2 ("WantAttack is now actually read") |
| 325 | Latcher_RestoredMidCling_GetsItsGravityBackWhenItLetsGo | KEEP-REGRESSION | - | no | `"Latcher let go of the ceiling with GravityScale still 0."` | E-MAP invariants: "before the slot existed, a restore mid-cling left Pulser/Latcher … weightless"; E-MAP Tests names this test |
| 363 | GauntletTrio_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback round trip (ECF §8 gate) |

#### MTile.Tests/Sim/HopshotEnemyTests.cs — class HopshotEnemyTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 33 | Hopshot_HopsBeforeItFires_ThenHitsAStandingTarget | KEEP-DOCUMENTED | - | no | `firstAir < firstShot`; `shots >= HopshotTuning.Shots` | hdr RELOCATE→BARRAGE loop; E-MAP Hopshot entry. Reads tuning |
| 64 | Hopshot_CrowdedByTheTarget_HopsAwayInsteadOfFiring | KEEP-DOCUMENTED | - | no | `dist > HopshotTuning.ShootMinRange` | hdr "closer than this it won't fire — it wants out". Reads tuning |
| 78 | Hopshot_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `liveTrace[f - k] == Probe(live)` at 6 snapshot points | Rollback round trip |
| 104 | Bolt_BurstsOnABlock_AndEnoughOfThemBreakIt | KEEP-DOCUMENTED | - | no | `Assert.False(sim.Chunks.IsSolidCell(gtx, gty))`; no HopshotBolt left | E-MAP "burst on blocks: tile blast + linger"; hdr "bursts on the first block it touches" |

#### MTile.Tests/Sim/PrismEnemyTests.cs — class PrismEnemyTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 48 | Ray_IsStoppedByAWallAndThenEatsThroughIt | KEEP-DOCUMENTED | - | no | `breakFrame > firing + 10`; `damageFrame >= breakFrame` | hdr "a long ray that blocks stop — and that slowly eats the blocks that stop it" (code-only) |
| 76 | Prism_DashesTowardThePlayer | KEEP-DOCUMENTED | - | no | `dashed`; `startX - x > 60f`; `DamageTaken > 0f` | hdr "DASH … its only way of moving … AT you … The body is the hitbox" |
| 103 | Prism_DashesUpToAPlayerOnALedge | KEEP-DOCUMENTED | - | no | `minY < groundY - 12f`; `dashHit` | hdr "along the floor, up a ledge" |
| 128 | Prism_BoxesThePlayerWithARayOnEachSide | KEEP-DOCUMENTED | - | no | `Assert.True(boxed, …)` | hdr "Two slots — the far side … and the near side … the box" |
| 148 | Prism_PlantsARayThatExplodesAtEndOfLife | KEEP-DOCUMENTED | - | no | `blasts >= 1`; `goneFrame > spawnFrame + FromSeconds(life*0.9f)` | hdr "if it lives out its life it explodes". Reads LifeLeft |
| 177 | Prism_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback round trip |

#### MTile.Tests/Sim/PulserEnemyTests.cs — class PulserEnemyTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 45 | PulserEnemy_PulseHurtsAndThrowsAPlayerInTheOpen | KEEP-DOCUMENTED | - | no | `DamageTaken >= 1.5f`; `f >= 60`; `hitX - minX > 20f`; `!p.PulseReady` | hdr "a ring grows … over a long windup. On release, everything inside … is hurt and thrown outward" (code-only). MIX: the 1.5 HP damage and the 60f windup floor are pinned. Rewrite: read the pulse damage and windup constants |
| 62 | PulserEnemy_TerrainBetweenThemIsFullCover | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, sim.Player.Combat.DamageTaken)` after a wall goes up mid-charge | hdr "Put terrain between you and it … a wall you just placed is full cover" |
| 79 | PulserEnemy_CrawlsUpAWallTowardAPlayerAbove | KEEP-DOCUMENTED | - | no | `p.Body.Position.Y < plateauTop`; `X > 30*TileSize` | hdr "sticks to whatever ground it touches — floor, wall, ceiling, around corners" |
| 102 | PulserEnemy_CrawlsOverABarrierToAPlayerBeyondIt (Theory x3) | KEEP-DOCUMENTED | - | no | `crossed >= 0` "should crawl over a {height}-tile barrier" | Same hdr rule. Heights 2/5/8 |

#### MTile.Tests/Sim/QuillbackEnemyTests.cs — class QuillbackEnemyTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 37 | Shell_SoaksHitsThenSpillsIntoHpAndRefills | KEEP-DOCUMENTED | - | no | `Assert.Equal(QuillbackEnemy.ShieldMax - 1f, boss.Shield, 3)`; refill to ShieldMax after BrokenDelay | hdr SHELL "drains the shell first; whatever the shell can't hold spills into HP … stays down for BrokenDelay". Reads constants |
| 62 | Storm_FiresOnlyAtRange_AndHitsThePlayer | KEEP-DOCUMENTED | - | no | `d >= brain.FarRange - 2f`; `stormDamage > 0f` | hdr STORM "ONLY when you're far away". Reads FarRange |
| 89 | Storm_HitWhileOpen_TakesMassiveDamageAndIsDazed | KEEP-DOCUMENTED | - | no | `Assert.Equal(hp - 0.5f * QuillbackEnemy.VulnerableMultiplier, boss.Health, 3)`; `IsDazed` | hdr "any hit lands at VulnerableMultiplier × damage, shatters the shell, and knocks it into a long daze" |
| 111 | Quillback_MaulsAPlayerInReach | SUSPECT-PINNED-NUMBER | medium | §5 | `Assert.True(sim.Player.Combat.DamageTaken >= 1f, "It barely touched a player standing in reach.")` | "≥ 1 HP in 4 s" is a feel threshold. BACKLOG §5 (line ~213, "QuillbackEnemyTests (Mauls, BuildsUp)") records it going red when the pace moved. The no-storm-at-close-range half is documented (hdr). Rewrite candidate: yes (assert `> 0` + `DoesNotContain(Storm)`) |
| 135 | Quillback_BuildsUpToAPlayerOnALedge | KEEP-DOCUMENTED | - | §5 | `pillared`; `reachedAt >= 0`; `DamageTaken > 0f` | hdr PILLAR "grows dirt under its own feet … to climb up to a target it can't reach". In BACKLOG §5 (lines 195, 213) as a past red, green now |
| 172 | Quillback_DigsThroughAWallToReachThePlayer | KEEP-DOCUMENTED | - | no | `openAt >= 0`; `throughAt >= 0` | hdr DIG "claws a two-tile bite out of whatever terrain is between it and you" |
| 234 | Quillback_DigsOrBuildsToAHiddenPlayer (Theory x6) | KEEP-DOCUMENTED | - | no | `hitAt >= 0` "It never reached the player in the {hideout}" | hdr "anything taller it digs through or builds over" (code-only). 25 s limit per hideout |
| 259 | Quillback_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback round trip |

#### MTile.Tests/ShrikeTests.cs (path MTile.Tests/Sim/ShrikeTests.cs, namespace MTile.Tests) — class ShrikeTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 64 | PatrolsBackAndForthWhileThePlayerIsOutOfRange | KEEP-DOCUMENTED | - | no | `Assert.False(shrike.IsDead…)`; `reversals >= 3`; `maxY - minY < 1f` | ShrikeEnemy hdr: patrol until DetectRange (code-only). MIX: `InRange(maxX - minX, 90f, 400f)` mirrors LegSeconds 2.0 × 80 |
| 105 | HoversBeforeItCommitsToTheDive | SUSPECT-PINNED-NUMBER | medium | no | `distAt(27)`, `distAt(18)`; `d0 - dHover < 20f`; `dHover - dCommit > 25f` | The rule (wind-up is the tell) is sound, but the sample frames mirror the private WindupSeconds. `git log -p` shows the literals edited 18→27 and the comment 0.35→0.5 when the windup moved: a test edited to follow the code. Line 195's comment still says "hover (0.35)": stale. Rewrite candidate: yes (read WindupSeconds off ShrikeDiveState) |
| 144 | PullsUpAndTelegraphsAgainBetweenPasses | KEEP-REGRESSION | - | no | `hoversAfterADive >= 1` "is the wind-up still one-shot?" | Commit 4aa180b "Shrikes telegraph every pass, not just the first". MIX: `peak > 250f` dive-speed floor |
| 189 | DivesIntoThePlayerAndDetonates | KEEP-DOCUMENTED | - | no | `pct > 0f`; `shrike.IsDead` | ShrikeEnemy hdr "dives … and detonates"; FIGHTER_DESIGN_PLAN.md:49 "Shrike detonate" |
| 211 | CratersTheGroundWhereItGoesOff | KEEP-DOCUMENTED | - | no | `broken > 0` | Test header + ShrikeEnemy hdr "explodes on impact" (code-only) |
| 240 | DoesNotDetonateBrushingTerrainWhileOnPatrol | KEEP-DOCUMENTED | - | no | `Assert.False(shrike.IsDead, "Shrike detonated against terrain with no player in range.")` | ArmRange proximity fuse (code-only, ShrikeDetonateAction). Protects the hill stage from self-demolition |
| 260 | HillStageSpawnsShrikesInOpenAir | KEEP-INVARIANT | - | no | `Assert.False(TileQuery.IsSolidAt(…))`; `Assert.False(s.IsDead, …)` | No spawn in terrain + no detonation at load. MIX: `shrikes.Count >= 2`. Uses `stage.Populate` over a fresh Simulation (not the real boot) and silently returns if `Levels/` is missing |

#### MTile.Tests/Sim/SpearmanEnemyTests.cs — class SpearmanEnemyTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 70 | Spearman_SkewersAPlayerWhoRunsAtIt_AndThrowsThemBack | KEEP-DOCUMENTED | - | §5 | `dmg >= 1f`; `hitX - minX > Spear.Reach` | hdr "simply running … at it gets you skewered and thrown back to where you started". BACKLOG §5 line 195 ("SpearmanEnemyTests ×2 … throw-back no longer clears its reach on a grounded victim"); green since grounded KB reduction was removed. MIX: `dmg >= 1f` pins stab damage |
| 80 | Spearman_SkewersAPlayerWhoJumpsAtIt | KEEP-DOCUMENTED | - | §5 | `dmg >= 1f`; `hitX - minX > Spear.Reach` | Same hdr rule ("or jumping"); same §5 entry. MIX: `dmg >= 1f` |
| 95 | Spearman_GuardsItsArc_UntilTheSpearIsSpent | KEEP-DOCUMENTED | - | no | `Assert.Equal(hp, s.Health)` while armed; `hp - 0.5f` after `SpendSpear` | hdr "while it holds a spear, the spear is its guard … until it regrows the spearman is open from every side" |
| 119 | Spearman_CannotReachOrGuardSteeplyBelow | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, DamageTaken)`; `s.Health < hp` from below | hdr "Come at it from below. The spear cannot point steeply downward" |
| 140 | Spearman_StabsAProjectileOutOfTheAir_AndIsLeftOpen | KEEP-DOCUMENTED | - | no | `parried`; `Assert.False(s.SpearReady, "A parry should spend the spear.")` | hdr "It stabs projectiles out of the air — which spends the spear" |
| 165 | Spearman_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(trace[i], Probe(live))` | Rollback round trip |

#### MTile.Tests/Sim/StormcallerEnemyTests.cs — class StormcallerEnemyTests — 15 methods

`TDONE` = todo_done.txt:111-115 (the shipped wind-boss entry: 15 s shelter/gale phase that tiles block but gusts wear down, ice fields, wind columns; 10 s run phase with calm, terrain-drilling beams and bigger bombs; lobbed bombs; palm/updraft throw you back; original ask "wind blowing to the left … lob explosives").

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 57 | Gale_HurtsAndPushesAPlayerAcrossTheHall | KEEP-DOCUMENTED | - | no | `dmg > 0f`; `dmg <= GustDamage(Moderate) * 2f`; `dx < -3f` | TDONE "damaging … wind … blowing to the left". Reads GustDamage |
| 74 | Gale_IsBlockedByAWall | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, DamageTaken)`; `Exposure == 0` | TDONE "lane-based leftward gale that tiles block" |
| 91 | Gale_ErodesTheWallItBreaksOn | KEEP-DOCUMENTED | - | no | `brokeFrame >= 0`; `brokeFrame > 60 * 4`; floor below intact | TDONE "but gusts wear down". MIX: the 4 s "still shelter" floor is pinned |
| 113 | Gale_CyclesModerateCalmIntense | KEEP-DOCUMENTED | - | no | `calm >= 60*2*8`; `headingChangesWhileBlowing == 0`; `perSecHard > perSecMod * 2f` | TDONE 15 s shelter / 10 s run alternation. MIX: moderate/intense alternation, heading-only-at-calm and the 2× intense rate are code-only; the 8 s calm floor sits under the documented 10 s |
| 163 | Jet_ColumnIsAimedAtThePlayerAndBlowsThemAway | KEEP-DOCUMENTED | - | no | `started > 60` "semi-rare, not an opener"; damage `>= StormcallerJetAction.Damage` | TDONE "wind columns". The name says "blows them away" but the throw is explicitly not asserted (comment): a weak assertion. MIX: "not an opener" is unwritten |
| 186 | Ice_CoversMostOfTheScreenAndLeavesGaps | KEEP-DOCUMENTED | - | no | `share > 0.62f && share < 0.80f`; `In(centre)`; `Assert.Equal(2, gaps.Length)`; gaps clear to GapRadius | TDONE "ice fields". Pure-function layout contract (cast point covered, gaps clear). MIX: the 62–80 % coverage band and the near gap `< 150f` px are code-only pins |
| 216 | Ice_HitsAPlayerWhoStaysPutThroughWalls | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, …)` before FormSeconds; `DamageTaken >= 1.4f` after | Ice field, cover irrelevant (code-only). Reads FormSeconds. MIX: the 1.4 HP threshold is pinned. Rewrite: read the ice damage constant |
| 231 | Ice_IsCastAsAnIntenseBlowBegins | KEEP-DOCUMENTED | - | no | `Assert.Equal(StormPhase.Intense, StormWind.At(castFrame).Phase)` | Code-only schedule rule; reads StormWind |
| 246 | Run_CalmHasBeamsAndBigBombs | KEEP-DOCUMENTED | - | no | `most >= 1 && most <= 2`; `share > 0.25f && share < 0.6f` "want about 40 %"; `smallBombsInCalm == 0` | TDONE "RUN phase (calm, terrain-drilling wind beams, bigger bombs)". MIX: the 1–2 beams at once and the 25–60 % no-beam share are pinned |
| 294 | Run_BeamDrillsThroughDirtAndHitsBehindIt | KEEP-DOCUMENTED | - | no | `DamageTaken >= 0.3f`; `Assert.Equal(TileState.Empty, …(14, 2))` | TDONE "terrain-drilling wind beams". MIX: 0.3 HP |
| 304 | Run_BeamIsStoppedByRockAndBarelyMarksIt | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, DamageTaken)`; stone intact after 10 beams | Code-only ("close to permanent"); per-material, relative to the material table |
| 325 | Gale_StopsWhenTheBossDies | KEEP-INVARIANT | - | no | `Assert.Equal(before, sim.Player.Combat.DamageTaken)` | No leaked effect after the source dies |
| 338 | Lob_BombComesDownOnAPlayerWhoStandsStill | KEEP-DOCUMENTED | - | no | `nearest < BlastRadius`; `burstFrame - spawnFrame > 90`; `apexY < FloorTopY - 100f`; `DamageTaken >= 0.8f` | TDONE "lobbed storm bombs at range" / "lob explosives". MIX: airtime 90f, apex 100 px and 0.8 HP are pinned feel numbers |
| 369 | Palm_ThrowsAPlayerInFrontOfItBackDownTheHall | KEEP-DOCUMENTED | - | no | `palmed`; `DamageTaken >= 0.6f`; `minX < 810f - 60f` | TDONE "gale palm / updraft strikes up close throw you back". MIX: 0.6 HP and 60 px |
| 388 | Stormcaller_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback round trip |

#### MTile.Tests/Sim/TemplateEnemyTests.cs — class TemplateEnemyTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 39 | Template_ClosesTheDistanceAndLandsAHit | KEEP-DOCUMENTED | - | no | `startX - x > 100f`; `DamageTaken > 0f` | ECF §7b "TemplateEnemyTests.cs is the matching pair of tests (one behaviour gate, one determinism gate)"; E-MAP "Add a new enemy" step 7 |
| 69 | Template_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback round trip |

#### MTile.Tests/Sim/WardenEnemyTests.cs — class WardenEnemyTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 38 | Warden_HopsOneAndTwoBlockSteps_AndLandsItsSmash | KEEP-DOCUMENTED | - | no | `Y < Top(3) - 10f`; `DamageTaken >= 2f` | hdr "hops steps up to two blocks … a smash that hits very hard" (code-only). MIX: `>= 2f` copies the protected `Damage => 2.0f` |
| 61 | Warden_CannotHopAThreeBlockWall | KEEP-DOCUMENTED | - | no | `X > 22*TileSize` && `X < 26*TileSize`; damage 0 | hdr "up to two blocks" (the converse) |
| 78 | Warden_IsArmored_UntilItSwings | KEEP-DOCUMENTED | - | no | `Assert.Equal(new Vector2(300f, 0f), echoed)`; `Assert.Equal(0.5f, w.Health)`; `w.IsDead` after one slash | hdr "untouchable until it commits … at 0.5 HP any hit kills it … returning the authored impulse, exactly like a parry". The 0.5 HP is a hdr number |
| 108 | Warden_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], Probe(live))` | Rollback round trip |

#### MTile.Tests/Sim/WarlordEnemyTests.cs — class WarlordEnemyTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 33 | Warlord_ClosesTheDistanceAndLandsAHit | KEEP-DOCUMENTED | - | no | `startX - x > 120f`; `DamageTaken > 0f` | hdr "a heavy, mobile duelist" (code-only). 120 px floor |
| 54 | Warlord_LeapsAcrossAGapAndSlams | KEEP-DOCUMENTED | - | no | `leapt`; `airborne`; `dx < 140f` | hdr LEAP "long range … solves a ballistic arc onto it". MIX: 140 px landing tolerance |
| 82 | Warlord_CagesThePlayerInFoamThatDecays | KEEP-DOCUMENTED | - | no | `Wall(-1) && Wall(+1)` foam; `gone >= 0` | hdr CAGE "two foam walls either side of you … The walls are temporary". Primes `Scratch.I1 = 3` (mirrors CageEvery) |
| 127 | Warlord_RestsAtHalfHealthThenEnrages | KEEP-DOCUMENTED | - | no | `boss.Exhausted`, `boss.Enraged`; `Assert.InRange(restFrames, 60, 120); // ≈ RestSeconds (1.5 s)` | hdr "At half health it stalls for a moment … then enters phase two". MIX: the frame band mirrors public `RestSeconds`. Rewrite: read it |
| 156 | Warlord_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback round trip |

#### MTile.Tests/Sim/WizardEnemyTests.cs — class WizardEnemyTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 40 | Wizard_WavesDriftThroughAWall_AndHitThePlayer | KEEP-DOCUMENTED | - | no | `seen.Count >= 9` "three waves of three orbs"; `DamageTaken > 0f` | hdr "three columns … they pass THROUGH terrain". MIX: 9 = protected Waves × OrbsPerWave |
| 57 | Wizard_RaisesAPillar_WhenThePlayerClosesIn | KEEP-DOCUMENTED | - | no | `Assert.Equal(3, solidAbove)` | hdr "raises a 3-block dirt pillar" |
| 86 | Wizard_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | trace equality | Rollback round trip |

#### MTile.Tests/Sim/ZeusBlindFireTests.cs — class ZeusBlindFireTests — 8 methods

Every rule here is code + commit only: e856ac5 "a statue that keeps fighting what it cannot see", 3896605 "a roof is cover, a wall still isn't", then **reversed** by 4298848 "it eats terrain — a roof is spent, not held", 7b9d3bf "unbounded range", 72c6055 "stand down when the beams can take the shot". No Plans/ doc covers Zeus.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 119 | TheWallBreaksLineOfSight | SUSPECT-VACUOUS | low | no | `Assert.False(EnemyAim.HasLineOfSight(ZeusPos, Hidden, chunks, 16f), "the wall does not occlude the hidden spot")` | It tests the test's own fixture (a "the course is right" precondition), not game behaviour. Low because it guards the file's other asserts; it belongs as a precondition inside them, not as a separate Fact |
| 131 | ThunderColumnOpensWithNoLineOfSight | KEEP-DOCUMENTED | - | no | `Assert.Contains("ZeusThunderColumnAction", seen)` | Commit e856ac5 (code+commit only) |
| 147 | ThunderColumnDamagesAPlayerBehindCover | KEEP-DOCUMENTED | - | no | `damage > 0f` "cover is still free" | Commits e856ac5 and 3896605 (code+commit only) |
| 174 | ColumnEatsThroughARoofRatherThanBeingStoppedByIt | KEEP-DOCUMENTED | - | no | `roofLeft < 7`; `damage > 0f` | Commit 4298848 (code+commit only). The design flipped once (3896605 said a roof was cover), so this is an owner-level call worth writing down |
| 207 | TheColumnReachesFarBeyondTheOldAlertRange | KEEP-DOCUMENTED | - | no | `Assert.Contains("ZeusThunderColumnAction", seen)`; beams `DoesNotContain` | Commit 7b9d3bf (code+commit only). The beam bands in the comment are a mirror |
| 251 | ColumnStandsDownWhenTheBeamsCanTakeTheShot | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain("ZeusThunderColumnAction", seen)` + some beam seen | Commit 72c6055 (code+commit only) |
| 268 | BeamsKeepFiringAtTheLastSeenPositionAfterSightIsBroken | KEEP-DOCUMENTED | - | no | `Assert.Contains(beams, b => whileHidden.Contains(b))` | Target memory (E-MAP "UpdateTargetMemory"; commit e856ac5) |
| 290 | TheRememberedPositionIsWhereThePlayerWasNotWhereTheyAre | KEEP-DOCUMENTED | - | no | `toOld < toNew`; `LastSeenAge > 0.5f` | Memory is not clairvoyance (commit e856ac5; code-only) |

#### MTile.Tests/Sim/ZeusHillTests.cs — class ZeusHillTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 93 | HillChunkFilesAreExactlySixteenBySixteen | KEEP-INVARIANT | - | no | `lines[i].Length == Chunk.Size` | Level-file format contract. Silently returns if `Levels/` is missing |
| 110 | SpireIsOneHundredAndFiftyTilesTallWithASolidSummit | KEEP-DOCUMENTED | - | no | `Assert.Equal(Height, GroundTileY - surface)`; solid axis | Mirrors scripts/gen-tower.py's constants by design ("this IS the mirrored contract"); commit c9e7c7d "a 150-tile climb". Generator-vs-files consistency |
| 138 | TaperNarrowsEveryStepFromThirtySevenWideToASingleTile | KEEP-DOCUMENTED | - | no | `half == HalfAt(gty)`; `prev - half <= 1`; `longest < Height / 4` | gen-tower.py mirror; commit e1befdb "The spire dwindles to a single tile instead of standing up as a pillar" (also a regression gate for the pillar) |
| 186 | NothingIsBuiltAboveTheSummitRow | KEEP-REGRESSION | - | no | `"something is built above the summit at ({gtx},{gty})"` | The old rim parapet blinded Zeus's LOS-gated lasers (test comment; commits e1befdb/3538bf2) |
| 210 | ZeusDoesNotMoveHoweverHardItIsShoved | KEEP-DOCUMENTED | - | no | `zeus.Body.Position == start` each frame; `Assert.Equal(Vector2.Zero, zeus.Body.Velocity)` | E-MAP invariants "Rooted … PreStep zeroes velocity and cancels gravity every frame for rooted bodies". Uses a hand-built `new Simulation(chunks, vantage, Populate)` |
| 246 | ZeusOpensAllThreeLaserAttacksWithinOneCycle | KEEP-DOCUMENTED | - | no | `Assert.Contains("ZeusBoltAction"/"ZeusStrikeAction"/"ZeusSweepAction", seen)` | Zeus schedule (code-only). MIX: `ZeusBeamWindows.CycleFrames = 600` mirrors an internal constant (the pilot's mirrored-private-const pattern); BlindFire's `CycleFrames = 600` duplicates it |
| 322 | SpireIsHardenedRock_AndTheGroundPlainIsNot | KEEP-DOCUMENTED | - | no | `type == TileType.Hardened`; plain `!= Hardened` | Commit 3538bf2 "Hill: a hardened spire"; Hardened = ungrabbable/unplaceable (CLAUDE.md "garden … walled with Hardened"). Unlike its siblings it has no `levels == null` guard (it would NRE rather than skip) |

#### Batch notes

**Totals (141 methods):**

| Category | Count |
|---|---|
| KEEP-INVARIANT | 26 |
| KEEP-DOCUMENTED | 100 |
| KEEP-REGRESSION | 5 |
| SUSPECT-PINNED-NUMBER | 3 |
| SUSPECT-SNAPSHOT | 0 |
| SUSPECT-ASSUMED-DESIGN | 6 |
| SUSPECT-VACUOUS | 1 |
| SUSPECT-STALE | 0 |

Theory rows count once: the Pulser barrier test (x3) and Quillback hideouts (x6). No SUSPECT row is high confidence, so this batch has no deletion candidates under the pilot's rules.

**Patterns.**
1. **The KEEP-DOCUMENTED count is inflated by header comments.** Every enemy type (Aspid, Frog, Hopshot, Prism, Pulser, Quillback, Shrike, Spearman, Warden, Warlord, Wizard, Zeus) states its design in a long header comment, and the tests assert that header almost clause by clause. Under the brief these are "code+commit only", the weakest kind of KEEP. Only these have a real doc: the gauntlet trio and Template (ECF §7b), bird_cliff and the dive bird (todo.txt), Stormcaller (todo_done.txt), and creature stun (BACKLOG 3.20). If the owner wants these settled, the fastest route is a short per-enemy "design contract" line in Entities/MAP.md.
2. **These suites are much cleaner than the combat pilot.** The enemy test files mostly read named constants (`HopshotTuning.*`, `QuillbackEnemy.ShieldMax`, `FrogEnemy.Cap`, `Spear.Reach`, `StormWind.GustDamage`) rather than literals, and their headers say they pin "rules, not tuning numbers". No "currently" or "right now" language and no change-detector suites.
3. **Remaining pins are feel floors stuck onto real rules (MIX).** Examples: HP thresholds (`>= 1f`, `>= 1.5f`, `>= 1.4f`, `>= 0.8f`, `>= 0.6f`, `>= 2f`), px floors, and frame bands that mirror a constant (Bastion 60–120, Warlord rest 60–120, Bird contact gap 40–80, Aspid 75–150, Shrike 27/18). Dropping the threshold or reading the constant keeps the test. `ZeusBeamWindows.CycleFrames = 600` is a mirrored internal constant in two files.
4. **One test was edited to follow the code.** `ShrikeTests.HoversBeforeItCommitsToTheDive` moved its sample frames 18→27 and its comment 0.35→0.5 when the windup changed. `DivesIntoThePlayerAndDetonates` still says "hover (0.35)", which is stale.
5. **The DiveBird tests hold most of the assumed design.** The files came in two "Backup" commits (6ec7a6f, e02f5b8). todo.txt:19 covers swarm, dive, miss→swarm, knockback, clods and 2 HP. It does not cover: dive invulnerability, the vulnerable glide-out, a jump-only Low / duck-only High dive split, dive-angle variety, the ≤2 simultaneous-divers cap, or the alpha-fade / ricochet detail. Those five methods are the batch's ASSUMED-DESIGN rows (all medium).

**Doc contradictions / weak assertions.**
- **Bastion and cover.** `GauntletEnemyTests.Bastion_HoldsFireThroughAWall…` makes full cover a permanent answer: Bastion will not wind up without line of sight. ECF §7b says the rail bolt "eats terrain … so cover is a timer, not a solution". Both can't be the intended read; the owner should pick one.
- **Zeus roof vs. wall.** Zeus's roof rule flipped between commits (3896605 "a roof is cover" → 4298848 "a roof is spent"). The design lives only in commits and the test comment.
- **Spawner names that over-claim:** `RailBolt_ChewsThroughTerrainButOnlyForItsBudget` never asserts the budget cap, and `Jet_ColumnIsAimedAtThePlayerAndBlowsThemAway` explicitly does not assert the throw. Both titles promise more than the asserts deliver (pilot pattern 7).
- **Stale header.** E-MAP already flags `TemplateEnemy.cs`'s header rules 4–5 as stale. The tests do not depend on them.

**Possible bugs or emergent behaviour that tests paper over.**
- **The DiveBird and bird_cliff suites drive the player by teleporting.** `FlockEscalatesOverTime…` sets `Player.Body.Position` and `Health = MaxHealth` every frame and `SnapshotRestore_ReproducesBirdCliff…` pins the position every frame. So escalation is never tested against a real, killable player, and the respawn interaction is only partly covered.
- **Three hill tests use a hand-built `new Simulation(chunks, …, stage.Populate)` instead of the real stage boot.** These are `BirdTests.HillStageSpawnsPatrollingBirds`, `ShrikeTests.HillStageSpawnsShrikesInOpenAir` and the `ZeusHillTests` sim tests. This is the pilot's GauntletStage pattern: they would not catch a boot-path spawn bug, such as the player spawning inside terrain.
- **Missing `Levels/` makes four tests silently vacuous.** `BirdTests.HillStage…`, `ShrikeTests.HillStage…` and four of the `ZeusHillTests` methods `return` early with a log line instead of failing or skipping.
- **Zeus tests pin the player's position every frame and the comment says why.** A real player standing on the summit is knocked off the rim by the first bolt and falls 150 tiles out of alert range. That is real emergent behaviour, documented only in a test comment.
- **Stormcaller sim tests run with a 1000-HP player.** The comment says "an idle player does not survive this fight for long"; the boss is lethal to an idle player, and no doc says whether that is intended.

**Helpers a deletion would orphan.** In DiveBirdTests, deleting the ASSUMED-DESIGN rows orphans nothing: `FlatArena`, `StandY`, `SpawnDiveBird`, `Probe` and `FireClodAt` all stay in use. Deleting `TheWallBreaksLineOfSight` leaves its `Course`/`ZeusPos`/`Hidden`/`InTheOpen` fixtures in use. No helper in this batch is used by suspects alone.


### Batch C: Fighter* test classification

Scope: the 20 `MTile.Tests/Sim/Fighter*Tests.cs` files, 138 `[Fact]`/`[Theory]` methods.
Doc abbreviations: **plan** = `Plans/FIGHTER_DESIGN_PLAN.md` (the §16 campaign log, lines 922-974, records each test class's gate claims); **guide** = `Plans/FIGHTER_PACKAGE_GUIDE.md`; **comp** = `Plans/FIGHTER_COMPETITION.md`.
Red and skip status comes from `.sweepscratch/red.txt` and `.sweepscratch/skipped.txt`: 2 red, 0 skipped.

#### MTile.Tests/Sim/FighterActionSpecTests.cs — class FighterActionSpecTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 85 | Default_ReproducesTheStockConstants (Theory x8) | SUSPECT-PINNED-NUMBER | low | no | `[InlineData(ActionKind.Melee, 0.45f, 0.12f, 0.40f, 1.0f, 30, 25)] … Assert.Equal(windup, s.Windup)` | A golden table of every kind's defaults. MIX: the windup/recovery columns match guide §2:99-101, which publishes them as the arena's fixed timing, and plan §4 / §9.1 want "Default = the old constants" as the phase-1 gate. The Active, Damage and priority columns are undocumented literals. Any retune edits this table too. Rewrite candidate: no (it is a golden table by design; at most, drop the undocumented columns). |
| 99 | ParameterlessCtor_IsTheDefaultSpec | KEEP-DOCUMENTED | - | no | `Assert.Equal(ActionKind.Melee, new EnemyMeleeAction().Spec.Kind)` | plan §4 (parameterless ctor = `ActionSpec.Default(kind)`); also an API contract |
| 116 | ShorterWindup_LandsTheFirstHitSooner | KEEP-DOCUMENTED | - | no | `Assert.True(quickHit < stockHit - 10, …)` | plan §9.1 gate: "a blueprint with a modified spec produces the modified behaviour". A relative claim. |
| 133 | RangedSpec_SetsProjectileSpeedAndDamage | KEEP-DOCUMENTED | - | no | `Assert.InRange(ball.Body.Velocity.Length(), 219f, 221f)` | The numbers are the test's own spec inputs; plan log :926 (ranged Speed/Damage threaded into the projectiles) |
| 158 | SnapshotMidWindup_ReplaysWithTheSpecsDurations | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Snapshot round trip; plan §9.1 |

#### MTile.Tests/Sim/FighterArenaRulesTests.cs — class FighterArenaRulesTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 29 | Priorities_AreFixedPerKind_AndReported | KEEP-DOCUMENTED | - | no | `Assert.Equal(d.PassivePriority - FighterCompiler.PassiveOffset, a.Spec.PassivePriority)` | plan :973(a) and :974(a); guide §2:99. Reads Default and PassiveOffset; the note-text match is slightly brittle. |
| 54 | CompiledFighter_ActionsAreNeverPreempted_EvenAcrossKinds | KEEP-DOCUMENTED | - | no | `Assert.True(maxPassive < minActive, …)` | plan :974(a) "no passive ever beats an incumbent's active; candidate order unchanged" |
| 77 | EveryKind_PassiveBelowOwnActive | KEEP-DOCUMENTED | - | no | `Assert.True(d.PassivePriority < d.ActivePriority, …)` | plan :973(a) "with the defaults no kind's Passive beats its own Active" |
| 90 | ContactBox_IsTheBody_WhateverTheSpecSaid_AndCostIgnoresIt | KEEP-DOCUMENTED | - | no | `Assert.Equal(expect, a2.Spec.HalfWidth, 3)` | plan :973(b); guide §2 Contact row. Reads ContactMargin from config. The extra `expect < 40f` is a minor pin. |
| 125 | ContactBox_FollowsTheBody_NotTheGeometryScale | KEEP-DOCUMENTED | - | no | `Assert.Equal(eb, rb.Blueprint.Actions().Single().Spec.HalfWidth, 3)` | plan :973(b) "radius + ContactMargin after geometry scaling" |

#### MTile.Tests/Sim/FighterArenaTests.cs — class FighterArenaTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 42 | Match_ReplaysToTheIdenticalResult | KEEP-INVARIANT | - | no | `Assert.Equal(a.DamageDealt, b.DamageDealt)` | Determinism; plan §9.5 |
| 60 | Timeout_IsADraw_WhateverTheHealthLeft | KEEP-DOCUMENTED | - | no | `Assert.True(cut.Draw, …); Assert.NotEqual(cut.HealthLeft[0], cut.HealthLeft[1])` | plan §11.1 ("a draw, always") and log :967. A settled plan rule. It guards its own scenario (`Assert.False(full.Draw, "…pick another pair")`). |
| 76 | SwappedSides_IsADifferentMatchButStillDeterministic | KEEP-INVARIANT | - | no | `AssertSame(a1, a2); AssertSame(b1, b2)` | Determinism |
| 97 | EveryArchetypeLandsDamage_OnEveryTerrain | KEEP-DOCUMENTED | - | no | `Assert.True(never.Count == 0, …)` | plan log :958 (phase-5 gate). A weak, roster-outcome sanity check, already loosened to "somewhere". |
| 136 | RoundRobin_NoArchetypeWinsEverything | KEEP-DOCUMENTED | - | no | `Assert.True(perfect.Length == 0, …)` | plan §9.5 states this balance smoke test as the gate ("allowed to be red while k_* is tuned"). It is a balance claim, but a written one. |

#### MTile.Tests/Sim/FighterBlockActionTests.cs — class FighterBlockActionTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 79 | PlaceBlock_LaysMaterialAtTheAimedCellOnTheTransition | KEEP-DOCUMENTED | - | no | `Assert.InRange(placedAt, windupFrames - 1, windupFrames + 1)` | plan log :928; guide §2 PlaceBlock. Reads Windup from the spec. The 30-frame wait for Solid implicitly pins SproutLifetime. |
| 117 | PlaceBlock_SpendsExactCostAtEnter_AndStopsWhenUnaffordable | KEEP-DOCUMENTED | - | no | `Assert.Equal(before - cost, bot.Energy); Assert.Equal(2, enters.Count)` | plan log :928; guide §2 (0.3 × build cost, read via PlaceDiscount). MIX: `lastActive < 120` assumes two uses take about 84 frames. |
| 160 | SpawnBlockInAir_LandsAtTheAimLockedAtEnter | KEEP-DOCUMENTED | - | red §5 | `Assert.True(gtx - nowX >= 3, $"player only moved …")` | plan log :928; guide §2 ("wherever you aim"). Red since the 2026-10-19 movement slowdown (BACKLOG §5: "only moved 14→12"). The cause is harness rot: the precondition pins the player's walk speed. Rewrite: lengthen the hold or measure the walk. |
| 202 | SpawnBlockInAir_RefusesAnOccupiedDestination | KEEP-DOCUMENTED | - | no | `Assert.Equal(energy, bot.Energy)` | plan log :928 ("occupied destination refused") |
| 219 | SpawnBlockInAir_AimedAtABody_NeverFires | KEEP-DOCUMENTED | - | no | `Assert.Empty(AirTiles(sim.Chunks))` | guide §2 ("refused if the cell overlaps a body") |
| 233 | SpawnBlockInAir_AimedPastMaxRange_IsPulledIn | KEEP-DOCUMENTED | - | no | `Assert.InRange(Vector2.Distance(centre, body), spec.MaxRange - Chunk.TileSize, …)` | guide §2 ("pulled in to MaxRange 260"); reads the spec |
| 254 | SnapshotMidWindup_ReplaysTheTileOnTheSameFrame (Theory x2) | KEEP-INVARIANT | - | no | `Assert.Equal(liveSums[i], replaySums[i])` | Rollback round trip, terrain included |

#### MTile.Tests/Sim/FighterCombatTests.cs — class FighterCombatTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 32 | OpposingTeams_CloseAndDamageEachOther | KEEP-DOCUMENTED | - | no | `Assert.True(frame >= 0, …opposing fighters did not engage.")` | plan §9.4 gate. A clank also counts as engaging. |
| 65 | SameTeam_IgnoreEachOther | KEEP-DOCUMENTED | - | no | `Assert.Equal(sim.Player.Id, a.CurrentTargetId)` | plan §5.3 and §9.4 gate |
| 88 | SameTeam_SwingThroughTeammateDoesNotHurtIt | KEEP-DOCUMENTED | - | no | `Assert.Equal(4f, mate.Health)` | plan log :929 records "friendly fire OFF" as a deliberate divergence from §5.3's "leave it on" (see notes) |
| 102 | TargetsNearestOpposing_PlayerOrFighter | KEEP-DOCUMENTED | - | no | `Assert.Equal(far.Entities[1].Id, a2.CurrentTargetId)` | plan §5.3; log :929 |
| 122 | Stickiness_KeepsTargetUntilChallengerIsQuarterCloser | KEEP-DOCUMENTED | - | no | `Assert.Equal(expectKeep ? b.Id : sim.Player.Id, kept.Id)` | plan log :929 ("kept unless the nearest is under 75% of its distance") |
| 148 | Stickiness_RoundTripBitIdentical | KEEP-INVARIANT | - | no | `Assert.Equal(b.Id, a.CurrentTargetId); // restored, not recomputed` | Rollback; plan §5.3 (TargetId snapshotted) |
| 202 | TargetDies_RetargetsNextOpposingDeterministically | KEEP-DOCUMENTED | - | no | `Assert.Equal(c1, first); Assert.Equal(s1, s2)` | plan log :929 ("ties to the earlier"; "nothing opposing ⇒ the primary player") |

#### MTile.Tests/Sim/FighterCompetitionTests.cs — class FighterCompetitionTests — 11 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 53 | Split_IsDeterministic_SnakeDealt_FixedDevNotDealt | KEEP-DOCUMENTED | - | no | `Assert.Equal(7, fixedDev.Count); Assert.Contains(dealt[1], a.Holdout)` | comp §2:47-51 (six roster bots + ExampleBrawler always Dev, then the snake deal, with the named hand-check list) |
| 96 | Split_SortsByScore_TiesKeepInputOrder | KEEP-INVARIANT | - | no | `Assert.Contains(n2, t2.Dev); Assert.Contains(n1, t2.Holdout)` | Order-independence and a stable tie rule (a pure-function contract) |
| 126 | Split_UnknownOrDuplicateName_Throws | KEEP-INVARIANT | - | no | `Assert.Throws<ArgumentException>(…("lancer", 0.1)…)` | API contract |
| 136 | Pool_SaveLoad_RoundTrips | KEEP-INVARIANT | - | no | `Assert.Equal(p.FirstSeed, q.FirstSeed)` | Serialization round trip |
| 165 | LadderFile_ParsesWave2Ladder_AndRejectsNoLadder | KEEP-INVARIANT | - | no | `Assert.Equal(19, rows.Count); Assert.Equal(0.887, rows[0].Score, 6)` | A parser run on a committed historical fixture (comp §6: published results are never recomputed), so the golden values cannot drift with tuning |
| 180 | HoldoutFiles_ExistingPackageFiles_BogusThrows | KEEP-DOCUMENTED | - | no | `Assert.ThrowsAny<Exception>(() => bad.HoldoutFiles(root))` | comp §2:63-64 ("throws if a holdout package does not live in Packages/<Name>.cs") |
| 194 | Submissions_AreParticipantsMinusPool | KEEP-DOCUMENTED | - | no | `Assert.Equal(expect, subs)` | comp §5:241 |
| 205 | Score_OneVersusPool_IsBitIdentical | KEEP-DOCUMENTED | - | no | `Assert.Equal(1 * 2 * 1 * 2, a.Holdout.Played); Assert.Equal(a.HoldoutScore, b.HoldoutScore)` | comp §3 (one versus the pool, gap = dev − holdout) and §2:112-114 (deterministic) |
| 230 | Run_TwoSubmissions_HeadToHead_AndStableMarkdown | KEEP-DOCUMENTED | - | no | `Assert.Equal(md, r2.Markdown())` | comp §3 (head-to-head when there are ≥2 submissions; report contents; byte-identical) |
| 254 | Run_OneSubmission_NoHeadToHead | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain("Head-to-head ladder", md)` | comp §3 ("run when there are at least two") |
| 269 | Roll_PoolGrowsBySubmissions_AndReSplits | KEEP-DOCUMENTED | - | no | `Assert.Equal(4, next.Wave); Assert.Empty(next.Submissions())` | comp §6 (pool N+1 = pool N ∪ submissions, re-split) |

#### MTile.Tests/Sim/FighterCostTests.cs — class FighterCostTests — 20 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 36 | EveryArchetypeCompilesUnderBudget (Theory x6) | KEEP-DOCUMENTED | - | no | `Assert.Empty(r.Violations)` | plan §9.3 gate |
| 49 | BruteShapedBody_CompilesToTheBrutesMass | KEEP-DOCUMENTED | - | no | `Assert.InRange(r.Total.Mass, 0.80f, 0.90f); Assert.InRange(r.Blueprint.Radius, 9.5f, 10.5f)` | The calibration anchor in plan's k_* table (:936-944, Brute total ≈1.2 minus its 0.36 body term) and in code at FighterCosts.cs:17 ("must compile to the Brute's Mass"). A band on an anchor that is itself documented; it would move if the coefficients were retuned. |
| 72 | FlyerThatBuysHealth_IsTooHeavyToFly | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "fly")` | plan §9.3 (each hard constraint has a failing spec); guide §2 (thrust/mass must exceed 600). It relies on the roster Flyer's thin margin. |
| 80 | WeakJump_IsRefused | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "jump")` | guide §2 (≥150 px/s or refused); plan §9.3 |
| 88 | WeakLegs_AreRefused | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "walk")` | guide §2 (≥40 px/s²); plan §9.3 |
| 96 | RootedWithGroundPower_IsRefused | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "Rooted")` | guide §2 Rooted; plan §9.3 (rooted exclusions) |
| 104 | RootedWithThrust_IsRefused | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "Rooted")` | as above |
| 112 | StrengthBelowFloor_IsRefused | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "Strength")` | guide §2 Strength (min 0.25) |
| 120 | MeleeTriggerBeyondItsReach_FailsTheOrderingRule | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "ordering")` | guide §2 ordering rule; plan §4 |
| 130 | ActionCostingMoreThanTheReserve_IsRefused | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "unaffordable")` | plan §3.4 (validation) |
| 140 | OverMass_IsRefused | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "mass budget")` | plan §9.3 ("a spec over any single currency is refused") |
| 150 | OverSlots_IsRefused | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "slot budget")` | plan §9.3 |
| 161 | OverPoints_IsRefused | KEEP-DOCUMENTED | - | no | `AssertRefused(s, "points budget")` | plan §9.3 |
| 185 | ReportPartsSumToTheTotal (Theory x6) | KEEP-INVARIANT | - | no | `Assert.Equal(r.Total.Mass, sum.Mass, 5)` | Conservation: the parts sum to the total |
| 198 | CompilingTwiceGivesIdenticalCosts (Theory x6) | KEEP-INVARIANT | - | no | `Assert.Equal(a.Total, b.Total)` | Determinism |
| 208 | CompiledActionsChargeThePricedEnergy | KEEP-DOCUMENTED | - | no | `Assert.Equal(1.0f, act.Spec.EnergyCost, 3)` | guide §2 Ranged price (0.002 × speed × damage) and plan k_shot (stock ball = 1.0). MIX: the second assert is the documented stock value. |
| 221 | MovementListFollowsWhatWasBought | KEEP-DOCUMENTED | - | no | `Assert.Single(turret); Assert.DoesNotContain(flyer, m => m is EnemyAttackHoldState)` | guide §2 (Rooted cannot move; movement modes are bought). The "flyer has no AttackHold" part is code-only. |
| 265 | BrickIsHeavierAndSlowerThanSprinter | KEEP-DOCUMENTED | - | no | `Assert.True(dSprint > dBrick * 1.5f, …)` | plan §3.2 / class header ("the physics the prices claim shows up in the sim"). The 1.5× factor is a soft pin. |
| 281 | FighterSlot_ReRegistersThroughTheCompiler | KEEP-DOCUMENTED | - | no | `Assert.Equal(r.Total.Mass, e.Mass)` | plan log :932 (FighterSlot0..7); also an API contract |
| 307 | FightersStage_SpawnsTheSixArchetypes | KEEP-DOCUMENTED | - | no | `Assert.Equal(6, kinds.Count)` | plan log :932 (`fighters` stage). It silently returns, and passes vacuously, if Levels/ is not found. Its 120-frame smoke loop asserts nothing. |

#### MTile.Tests/Sim/FighterDashMineTests.cs — class FighterDashMineTests — 12 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 71 | Dash_IsNeverPickedUnlessRequested | KEEP-DOCUMENTED | - | no | `Assert.Equal(ActionKind.Special, bots[0].TellKind)` | guide §2 ("Dash and Mine are request-only") |
| 82 | Dash_CoversItsDistance_InTheRequestedDirection_AndIsUntouchableBriefly | KEEP-DOCUMENTED | - | no | `Assert.InRange(moved, d.Speed * d.Active * 0.8f, d.Speed * d.Active * 2f); Assert.InRange(intangible, 1, 6)` | guide §2 Dash (Speed × Active; no hurtbox for Intangible, stock 5 frames). Reads the spec, apart from the 1..6 band. |
| 116 | Mine_IsSummonedAtTheAimedPoint_AfterAPublicWarning_AndArms | KEEP-DOCUMENTED | - | no | `Assert.True(views[0].Pending); Assert.True(views[0].Armed)` | guide §2 ("The summon is public", Pending/AppearsIn, never falls) |
| 144 | Mine_AimedTooFar_IsPulledInToMaxRange_AndInsideRockFizzles | KEEP-DOCUMENTED | - | red §5 | `Assert.Equal(m.MaxRange, Vector2.Distance(mine.Body.Position, bots[0].Body.Position), 1)` | guide §2 (pulled in to MaxRange; aimed into solid it fizzles). BACKLOG §5 2026-11-19 table lists "FighterDashMineTests 1". Guess: harness. The distance is measured from the body's CURRENT position, but the destination is locked from the Enter position (EnemyDashMineActions.cs:118), so any body drift over 0.05 px fails at precision 1. |
| 160 | Mine_GoesOffOnItsFuse_AndHurtsItsOwner | KEEP-DOCUMENTED | - | no | `Assert.True(bots[0].Health < hp, …)` | guide §2 (the blast hits everyone, you included; fuse) |
| 174 | Mine_OpposingContactSetsItOff_OwnerContactDoesNot | KEEP-DOCUMENTED | - | no | `Assert.True(gone < m.Fuse * 60, "went off on the fuse, not on contact")` | guide §2 (opposing touch once armed; "Your own body never sets your mine off"). The owner-contact half is not actually exercised: the mine is 50 px ahead of the owner's feet (see notes). |
| 197 | Mine_AnyHitSetsItOff_EvenUnarmed | KEEP-DOCUMENTED | - | no | `mine.Health -= 0.1f; … Assert.Empty(Mines(sim))` | guide §2 ("any hit at all … armed or not"). Weak: the "hit" is a direct Health write that bypasses the combat pass. |
| 210 | Mine_AtMostMaxLivePerFighter_SummonsIncluded | KEEP-DOCUMENTED | - | no | `Assert.Equal(m.MaxLive, most)` | guide §2 (at most MaxLive, summons included); reads the spec |
| 228 | SnapshotWithALiveMineAndADash_ReplaysBitIdentically | KEEP-INVARIANT | - | no | `Assert.True(sim.Checksum() == live[f], …)` | Rollback round trip |
| 261 | EveryActionSpecField_SurvivesTheFightRecord | KEEP-REGRESSION | - | no | `Assert.True(Equals(f.GetValue(a), f.GetValue(back)), $"ActionSpec.{f.Name} is lost by the fight record")` | The comment records the bug: every Dash/Mine knob was dropped through wave 4's scoring. Reflection-driven, so it survives any retune. |
| 289 | StockDashAndMine_CompileAndAreSensiblyPriced | KEEP-DOCUMENTED | - | no | `Assert.InRange(r.ActionCosts[0].Cost.Energy, 0.4f, 0.8f); Assert.InRange(…[1]…, 0.9f, 1.5f)` | guide §2 price formulas (stock dash ≈0.6, mine ≈1.2; slower arm cheaper, longer fuse dearer). MIX: the bands bracket the documented stock values. |
| 312 | OutOfBoundsTools_AreRefused (Theory x6) | KEEP-DOCUMENTED | - | no | `Assert.False(r.IsValid)` | guide §2 caps (distance cap 120, MaxLive cap 3, MaxRange cap 260 …). It does not check which violation fired. |

#### MTile.Tests/Sim/FighterDeterminismTests.cs — class FighterDeterminismTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 95 | StatefulBrainAndDrainingMeter_RoundTripBitIdentical | KEEP-INVARIANT | - | no | `Assert.Equal(liveSums[i], replaySums[i])` | plan §9.2 rollback gate |
| 135 | RequestedAction_ConsidersOnlyThatCandidate | KEEP-DOCUMENTED | - | no | `Assert.Equal("", FirstAction(wait))` | plan §5.1; guide §4 ("A request is a restriction") |
| 152 | EnergyGate_UnaffordableActionWaitsForRegen | KEEP-DOCUMENTED | - | no | `Assert.True(gap >= 235, …)` | plan §6; log :927. The gap is derived from the test's own regen numbers. |
| 180 | ZeroCostActions_IgnoreAMissingMeter | KEEP-DOCUMENTED | - | no | `Assert.Equal(nameof(EnemyRangedAction), FirstAction(sim))` | plan log :927 ("all default off = legacy behaviour") |
| 188 | GroundPower_HeavierBodyIsSlowerOffTheLine | KEEP-DOCUMENTED | - | no | `Assert.True(dl > dh + 4f, …); Assert.InRange(legacy…Velocity.X, 69f, 71f)` | plan §7 (power ÷ mass). MIX: the legacy-path 69-71 band pins EnemyChaseState's fixed 70 px/s. |
| 211 | FlightDrain_EmptiesTheMeterAndDropsTheFlyer | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, bot.Energy); Assert.True(bot.Body.Position.Y > start.Y + 20f, …)` | plan §6 and log :927 (FlightDrain) |
| 244 | Strength_ScalesPublishedDamage_AndArmorResistsShoves | KEEP-DOCUMENTED | - | no | `Assert.InRange(FirstDamage(strong), 1.99f, 2.01f)` | plan §4 ("Strength applied at hitbox publish"); guide §2 Armor. Relies on the stock melee damage being 1.0. |

#### MTile.Tests/Sim/FighterForgeTests.cs — class FighterForgeTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 23 | RandomFeasibleSpec_CompilesAndIsReproducible | KEEP-INVARIANT | - | no | `Assert.True(r.IsValid, …); Assert.Equal(ToCSharp(a), ToCSharp(b))` | Determinism and feasibility of the search core (plan log :959) |
| 40 | Mutation_NeverTouchesTheParent_AndFeasibleChildrenCompile | KEEP-INVARIANT | - | no | `Assert.Equal(r.IsValid, r.Blueprint != null); Assert.Equal(before, ToCSharp(parent))` | No half state, no aliasing |
| 68 | Fitness_OfAnArchetype_IsInUnitRange_AndDeterministic | KEEP-INVARIANT | - | no | `Assert.InRange(a.Fitness, 0f, 1f); Assert.True(a.SameAs(b))` | Range and determinism |
| 81 | ShortSearch_NeverEndsBelowItsStart | KEEP-INVARIANT | - | no | `Assert.True(run.EndScore.CompareTo(run.StartScore) >= 0, …)` | Hill-climb monotonicity |

#### MTile.Tests/Sim/FighterGauntletStageTests.cs — class FighterGauntletStageTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 26 | FightersEnterOneAtATime_InOrder | KEEP-DOCUMENTED | - | no | `Assert.Equal(EntityKinds.FighterSlot(1), Assert.Single(Fighters(g)).Kind)` | guide §14:431 ("weakest first"); Stage.cs:401-405 (1.5 s entry delay, code+commit only). The `Delay = 90` mirrors the code. |
| 44 | PlayerDeath_RestartsFromTheFirstFighter | KEEP-DOCUMENTED | - | no | `Assert.Equal(EntityKinds.FighterSlot(0), …)` | Stage.cs:405 ("Die and the run starts over"; code+commit 5c80a1a) |
| 61 | FightersTargetThePlayer | KEEP-DOCUMENTED | - | no | `Assert.True(closest < enterX - 300f, …)` | plan §5.3 targeting. A smoke test; 300 px is a soft pin on room geometry. |
| 80 | EveryFighterCompiles_AndTheOrderEndsWithTheChampion | KEEP-INVARIANT | - | no | `Assert.True(present >= 18); Assert.Equal(present, g.Blueprints.Count)` | Every listed fighter gets a slot (the stage throws on an invalid spec). MIX: `>= 18` is a pinned floor, and the "champion last" in the name is never asserted. |
| 92 | SnapshotAcrossAKillAndADeath_ReplaysBitIdentically | KEEP-INVARIANT | - | no | `Assert.True(g.Checksum() == live[f], …)` | Rollback, including StageVars |

#### MTile.Tests/Sim/FighterGuardShoveTests.cs — class FighterGuardShoveTests — 12 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 79 | FrontalHit_IsBlockedForEnergy_NoDamage_NoStagger | KEEP-DOCUMENTED | - | no | `Assert.Equal(e - (k.GuardCostPerHit + k.GuardCostPerDamage * 3f), g.Energy, 4)` | guide §2 Guard; reads FighterCosts |
| 94 | HitFromBehind_Lands_AndLowersTheGuard | KEEP-DOCUMENTED | - | no | `Assert.Equal(hp - 1f, g.Health, 4); Assert.False(g.IsGuarding)` | guide §2 ("Anything from behind … breaks it") |
| 106 | AnAttackerOnTopOfTheGuard_CountsAsFront | KEEP-DOCUMENTED | - | no | `Assert.Equal(hp, g.Health); Assert.True(g.IsGuarding)` | Code+commit only: EnemyEntity.cs:212-224 ("an attacker standing ON you … is in front", the −0.5·radius slack). Weak; nearest to a judgement call in this file. |
| 119 | Shove_BreaksTheGuard_EvenFromTheFront | KEEP-DOCUMENTED | - | no | `Assert.Equal(hp - 0.3f, g.Health, 4)` | guide §2 Shove ("Breaks a raised guard") |
| 131 | AHitTheMeterCannotPayFor_BreaksTheGuard | KEEP-DOCUMENTED | - | no | `Assert.Equal(hp - 2f, g.Health, 4)` | guide §2 ("a hit your meter cannot pay for breaks it") |
| 144 | Guard_IsHeldWhileAsked_DrainsTheMeter_SlowsTheWalk_AndLowersOnRelease | KEEP-DOCUMENTED | - | no | `Assert.True(g.Body.Velocity.X > vGuard * 1.8f, …)` | guide §2 Guard (0.4/s held, walk 35%, lowered through recovery). The 1.8× check is relational. |
| 168 | AShoveIntoARaisedGuard_PushesItFarAndStaggersIt | KEEP-DOCUMENTED | - | no | `Assert.True(staggered, …); Assert.True(x0 - g.Body.Position.X > 30f, …)` | guide §2 ("it lands in full and staggers"). The 30 px is a soft pin. |
| 190 | SnapshotWhileGuarding_ReplaysBitIdentically_ThroughAShove | KEEP-INVARIANT | - | no | `Assert.True(sim.Checksum() == live[f], …)` | Rollback |
| 213 | AShovesDamage_IsNotScaledByStrength | KEEP-DOCUMENTED | - | no | `Assert.Equal(hp - ActionSpec.Default(ActionKind.Shove).Damage, bots[0].Health, 4)` | guide §2 and guide:442 ("not scaled by Strength") |
| 229 | ARammersTouch_OnARaisedGuard_DoesNothing | KEEP-DOCUMENTED | - | no | `Assert.Equal(hp, g.Health); Assert.True(g.IsGuarding)` | guide §2 ("A guard stops a touch"). Depends on the Thornbull package: `FighterPackages.Find` returns null, so this NREs on a competition base that hides Thornbull. |
| 250 | KnockbackAboveStock_IsPricedOnEveryKind_BelowStockIsFree | KEEP-DOCUMENTED | - | no | `Assert.True(model.ActionCost(hard, s).Mass > m0 + 0.1f); Assert.Equal(m0, …soft…, 5)` | guide:438-441 ("Knockback is priced … less than stock stays free") |
| 264 | StockGuardAndShove_Compile_AndOutOfBoundsKnobsAreRefused | KEEP-DOCUMENTED | - | no | `Assert.False(…heavy…IsValid) // over the cap` | guide §2 (guard hold cap 3; shove damage cap 1; ordering) and guide:442 |

#### MTile.Tests/Sim/FighterLeagueSampleTests.cs — class FighterLeagueSampleTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 32 | PlaysExactlyTheBudget_EveryPairFromBothSides_Evenly | KEEP-DOCUMENTED | - | no | `Assert.Equal(30, r.Bouts.Count); Assert.True(counts.Values.Max() - counts.Values.Min() <= 1, …)` | comp §2:128-132 (`--per-pair`: even sampling on terrain/seed/side) |
| 51 | IsDeterministic | KEEP-INVARIANT | - | no | `Assert.Equal(Sig(…Small(26)), Sig(…Small(26)))` | Determinism |
| 59 | ABudgetUnderTwoAPair_PlaysOneAPair | KEEP-INVARIANT | - | no | `Assert.All(PairCounts(r).Values, n => Assert.Equal(1, n))` | Sampler API contract (code-only) |
| 67 | NoSample_IsTheFullLeague | KEEP-INVARIANT | - | no | `Assert.Equal(r.Possible, r.Bouts.Count)` | API contract |

#### MTile.Tests/Sim/FighterLeagueTests.cs — class FighterLeagueTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 23 | League_SameLadderTwice | KEEP-INVARIANT | - | no | `Assert.Equal(a.LadderText(timing: false), b.LadderText(timing: false))` | Determinism |
| 38 | League_FieldIsPackagesThenRoster_AndOnlyRestrictsBouts | KEEP-INVARIANT | - | no | `Assert.Equal(2 * (all.Count - 1), r.Bouts.Count)` | API contract; comp §2:36 (the field = packages + roster) |
| 54 | League_SavedBoutReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.True(rep.Identical, …)` | Record/replay determinism |

#### MTile.Tests/Sim/FighterPackageTests.cs — class FighterPackageTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 39 | Discover_FindsTheExample_SortedByName | KEEP-INVARIANT | - | no | `Assert.Equal(sorted, names)` | Discovery contract (sorted and unique) |
| 51 | Spec_CompilesUnderTheDefaultBudget (Theory xN packages) | KEEP-DOCUMENTED | - | no | `Assert.True(r.IsValid, …)` | guide §1, §5; comp §5:235-237 (package gate) |
| 60 | Spec_IsFreshEachCall (Theory xN) | KEEP-DOCUMENTED | - | no | `Assert.NotSame(a.Actions, b.Actions); Assert.NotEqual(7, b.Team)` | guide §1 contract (the class header cites it) |
| 76 | Match_IsDeterministic_AndRecordsToTheSameFight (Theory xN) | KEEP-INVARIANT | - | no | `Assert.Equal(sumsA, rec.Checksums)` | Determinism; guide §5 |
| 103 | Rollback_SnapshotRunRestoreReplay_IsBitIdentical (Theory xN) | KEEP-INVARIANT | - | no | `Assert.True(c == live[f], …)` | Rollback; guide §5 |
| 125 | Brain_HasNoWritableFields (Theory xN) | KEEP-DOCUMENTED | - | no | `Assert.True(bad.Count == 0, …)` | guide §5 ("Any mutable field on your controller", no statics) |
| 148 | Brain_StaysUnderTheComputeBudget (Theory xN) | KEEP-DOCUMENTED | - | no | `Assert.True(timer.MeanMicros < budget, …)` | guide §5 (DecideBudgetMicros read from config). Wall-clock, so it can flake on a loaded machine. |

#### MTile.Tests/Sim/FighterPerceptionTests.cs — class FighterPerceptionTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 109 | Tell_ShowsTheOpponentsWindup | KEEP-DOCUMENTED | - | no | `Assert.True(sawWindup, …)` | guide §3 (`Tell` via the exact read) |
| 145 | ReactionFrames_ServeTheViewThatManyFramesOld | KEEP-DOCUMENTED | - | no | `Assert.Equal(R, bot.Scratch.I0); Assert.InRange(bot.Scratch.F0, playerX[f - R - 1] - 0.01f, …)` | guide §3 ("exact position … ReactionFrames old") |
| 174 | ExactRead_CostsEnergy_AndUnpaidReadsGoStale | KEEP-DOCUMENTED | - | no | `Assert.Equal(i, bot.Scratch.I0); Assert.Equal(boughtX, bot.Scratch.F0)` | guide §3 (paid reads; an unpaid read returns the stale value; coarse is free and snapped). Reads costs from config. |
| 205 | HiddenTarget_FreezesWithoutMemory_TracksCoarselyWithIt | KEEP-DOCUMENTED | - | no | `Assert.InRange(mb.Scratch.F0, px - Chunk.TileSize, px + Chunk.TileSize)` | guide §3 Sight |
| 235 | Probe_ReportsDropWallAndHeadroom | KEEP-DOCUMENTED | - | no | `Assert.Equal(FighterSenses.ProbeRangePx, rb.Scratch.F1); Assert.Equal(4, rb.Scratch.I0)` | guide §3 Probe. MIX: `4` for open sky is the probe's headroom cap as a literal. |
| 262 | SensesAndHistory_RoundTripBitIdentical | KEEP-INVARIANT | - | no | `Assert.Equal(liveSum[i], replaySum[i])` | Rollback |

#### MTile.Tests/Sim/FighterRandomTests.cs — class FighterRandomTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 53 | BrainRandom_UnitIsInRange_AndSpread | KEEP-INVARIANT | - | no | `Assert.InRange(u, 0f, 0.99999994f); Assert.InRange(sum / N, 0.48, 0.52)` | PRNG contract: [0,1) and roughly uniform |
| 71 | Stream_IsAFunctionOfTheBoutSeed_AndDiffersPerSide | KEEP-DOCUMENTED | - | no | `Assert.NotEqual(botsA[0].Scratch.F1, botsA[1].Scratch.F1)` | guide §3 (seeded; "your two sides of a mirror match never share it") |
| 91 | Unseeded_StreamSeedsItselfFromTheEntityId_Deterministically | KEEP-INVARIANT | - | no | `Assert.Equal(a, b2)` | Determinism |
| 111 | Rollback_StreamRewindsWithTheSnapshot | KEEP-INVARIANT | - | no | `Assert.True(live[f] == replay[f], …)` | Rollback (guide §3: "a rollback rewinds it") |
| 131 | Condition_SeedZeroIsCanonical_DrawsStandOnTheGround | KEEP-INVARIANT | - | no | `Assert.True(map.GetCellState(gtx, row - 1) != TileState.Solid, …"is inside the ground")` | No burial at spawn; seed 0 is canonical (plan log :965). The `+14f` row offset is a harness constant. |
| 169 | Record_SeedSurvivesSaveLoad_AndReplays | KEEP-INVARIANT | - | no | `Assert.Equal(9UL, loaded.Seed); Assert.True(rep.Identical, …)` | Round trip, and the viewer stage matches the arena |
| 206 | League_SeedsMultiplyBouts_AndRankDeterministically | KEEP-DOCUMENTED | - | no | `Assert.Equal(6, a.Bouts.Count); Assert.Equal(a.SeedTableText(), b.SeedTableText())` | plan log :965 (the seeded league; ±se); determinism |

#### MTile.Tests/Sim/FighterRatingTests.cs — class FighterRatingTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 22 | Dominance_OrdersRatings_AndAnchorMeanIs1500 | KEEP-INVARIANT | - | no | `Assert.True(r["A"] > r["B"] && r["B"] > r["C"]); Assert.Equal(1500, …mean…, 6)` | Ordering and anchoring of a pure function. The `> 300` spread follows from the math of the fixed input. |
| 33 | Symmetric_IsEqual_DrawsCountHalf_AndDeterministic | KEEP-INVARIANT | - | no | `Assert.Equal(r1["A"], r1["B"], 6)` | Symmetry and determinism (see notes on draws at 0.5 versus plan §11.2) |
| 45 | NeverWins_StillFinite_AndAnchorIgnoresUnknownNames | KEEP-INVARIANT | - | no | `Assert.True(double.IsFinite(r["B"]) && r["B"] < r["A"])` | No NaN/inf; API contract |
| 56 | Competition_Run_FitsRatings_PoolMean1500_AndNoRatingSkips | KEEP-INVARIANT | - | no | `Assert.Equal(1500, (rep.Ratings["Brick"] + rep.Ratings["Sprinter"]) / 2, 6); Assert.Equal(md, …Markdown())` | Wiring contract and determinism |

#### MTile.Tests/Sim/FighterRecordTests.cs — class FighterRecordTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 24 | SpecDto_RoundTripsToTheSameCompiledFighter | KEEP-INVARIANT | - | no | `Assert.Equal(spec.Actions[i], back.Actions[i])` | Serialization round trip |
| 44 | SaveLoadReplay_IsBitIdentical | KEEP-INVARIANT | - | no | `Assert.True(report.Identical, …)` | Round trip and determinism |
| 68 | Replay_NamesTheFirstDivergentFrame | KEEP-INVARIANT | - | no | `Assert.Equal(60, report.FirstDivergence)` | Contract of the divergence finder (corrupted on purpose at frame 60) |
| 79 | GameStage_ProducesTheSameFightAsTheArena | KEEP-INVARIANT | - | no | `Assert.Fail($"stage sim diverged from the arena at frame {f + 1}")` | The real viewer path (`Simulation(GameConfig, Stage)`) equals the headless arena; plan log :960 calls it "load-bearing" |

#### MTile.Tests/Sim/FighterRollbackKillTests.cs — class FighterRollbackKillTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 75 | SnapshotDuringTheTouchsRecovery_AfterAKill_ReplaysBitIdentically (Theory x3) | KEEP-REGRESSION | - | no | `Assert.True(c == live[f], …); Assert.False(bots[0].IsActionCommitted, …)` | plan log :974(b): ActionCommitted was not snapshotted (Thornbull's report); "fail on the old sim, pass now" |
| 82 | SnapshotDuringTheTouchsRecovery_NoKill_ReplaysBitIdentically (Theory x3) | KEEP-REGRESSION | - | no | as above | the same bug, no-kill variant |
| 86 | SnapshotLongAfterTheKill_ReplaysBitIdentically | KEEP-REGRESSION | - | no | as above | the same bug, late snapshot |

#### Batch notes

**Totals:** 138 methods. KEEP-INVARIANT 43, KEEP-DOCUMENTED 90, KEEP-REGRESSION 4, SUSPECT-PINNED-NUMBER 1. No SNAPSHOT, ASSUMED-DESIGN, VACUOUS or STALE rows.

**Patterns.**
- This is the best-documented test area seen so far. Each class is a numbered phase gate in plan §9, and the plan's §16 campaign log names what each class pins. Guide §2-§5 spells out nearly every mechanic and cap the tests probe.
- Most numbers are read from `ActionSpec.Default`, `FighterCosts.Current` or the test's own inputs, not hard-coded.
- The only real golden table is `Default_ReproducesTheStockConstants`.
- Soft pins, flagged inline as MIX:
  - `BruteShapedBody` mass band (a documented anchor).
  - `GroundPower` legacy 69-71 px/s.
  - `lastActive < 120`.
  - `present >= 18`.
  - the open-sky headroom of 4.
  - the dash intangible band 1..6.
  - the stock price bands, which bracket the guide's ≈0.6 and ≈1.2.

**Doc contradictions and possible real bugs.**
- **Draws in ratings are scored 0.5, not `0.5 − d`.**
  - `FighterRating.cs:80-84` turns a draw into 0.5 for the Bradley–Terry fit.
  - Plan §11.2, a settled rule, says a draw scores `0.5 − d` (0.4, which is `FighterCosts.DrawScore`, per comp §3) and drains rating from the pool.
  - Competition scores use 0.4, but the fitted ratings do not penalise draws. `Symmetric_IsEqual_DrawsCountHalf` passes 0.5 in itself, so no test sees this.
  - Either the plan's rating rule was dropped on purpose or this is a bug. Worth an owner decision.
- **Rating model differs from the plan.** Plan §11.3 and the §9.6 gate call for Glicko-2 with fixed archetype anchors (Brick 1300 …), and a gate that a draw lowers both equal-rated sides. The code and `FighterRatingTests` are Bradley–Terry anchored at a pool mean of 1500. The plan is stale here, or the gate was never built.
- **Friendly fire.** Plan §5.3 says "leave it on". Log :929 records that it was implemented OFF, and `SameTeam_SwingThroughTeammateDoesNotHurtIt` pins OFF. The plan body was never updated.
- **Timeout rule history.** Plan log :958 ("draw scored on health fraction") is superseded by :967 (timeout = draw). The test pins the settled rule.
- **Mine owner-contact is untested.** `Mine_OpposingContactSetsItOff_OwnerContactDoesNot` places the mine 50 px from the owner, so the owner never touches it. `Mine_GoesOffOnItsFuse` checks the mine at frame 75, which is about 5 frames after it appears and before its 0.3 s arm delay. So the guide rule "your own body never sets your mine off" has no test once the mine is armed.
- **A non-hit "hit".** `Mine_AnyHitSetsItOff_EvenUnarmed` writes `mine.Health -= 0.1f` directly, so the combat path that is supposed to trigger it is not exercised.
- **Breaks on competition base branches.** `ARammersTouch_OnARaisedGuard_DoesNothing` uses `FighterPackages.Find("Thornbull").Spec()`. `Find` returns null, so this NREs on any competition base where Thornbull is a holdout. `FighterCompetitionTests` and `FighterGauntletStageTests` are written to tolerate missing packages; this test is not.
- **Silent vacuous pass.** `FightersStage_SpawnsTheSixArchetypes` returns early and passes if `Levels/` is not found.
- **Stale comments.**
  - `FighterDashMineTests` cites `Plans/FIGHTER_GUIDE.md`, which does not exist; it should be `FIGHTER_PACKAGE_GUIDE.md`.
  - The `FloorTopY` comments `// 48` and `// 128` in ActionSpec, Determinism and Perception date from before the 16→11 tile change. They are harmless, since the code uses `Chunk.TileSize`.
  - `ReactionFrames_ServeTheViewThatManyFramesOld` has two contradictory comments at lines 159-163.

**Red rows.** Both are in BACKLOG §5.
- `SpawnBlockInAir_LandsAtTheAimLockedAtEnter`: harness rot. The "player moved ≥3 cells" precondition broke with the 2026-10-19 walk slowdown. The mechanic under test is probably fine.
- `Mine_AimedTooFar_IsPulledInToMaxRange_AndInsideRockFizzles`: likely harness. The distance is checked against the body's current position at precision 1 (±0.05 px), but the destination is locked from the Enter position. Body drift since commit c08c0d5's action refactor is a plausible cause. Not verified.

**Orphaned helpers.** Deleting `Default_ReproducesTheStockConstants`, the only suspect, would orphan nothing. It uses no helper.


### Batch D1 — presentation / audio / telegraph / action-overlay / clip-binding tests

Classifier: read-only. No test in this batch appears in `.sweepscratch/red.txt` or `.sweepscratch/skipped.txt`, so every `red` cell is `no`. The `§5` marks: `ActionOverlayTests.LowerBody_Untouched_ByUpperBodyOverlay` appears in BACKLOG §5's "Resolved from this table 2026-08-30" record, and BACKLOG 5.14 (FIXED) cites `MTile.Tests/Sim/PresentationEventLogTests.cs` by file.

Abbreviations: GVP = `Plans/GAMEPLAY_VISUAL_POLISH.md`. AAL = `Plans/AUDIO_ASSET_LIST.md`. AP = `Plans/AUDIO_PLAN.md`. ABM = `Plans/ANIMATION_BINDING_MAP.md`. AMAP = `Animation/MAP.md`.

#### MTile.Tests/Animation/ActionAimSolverTests.cs — class ActionAimSolverTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 24 | Solver_ActionAim_ReAimsStabAlongInput (Theory x3) | KEEP-DOCUMENTED | - | no | `lastErrDeg < 6f`; `maxArm < AnimSolverConfig.Current.AngleCorrLimit - 0.01f`; `maxJacErr < 0.05f` | Plans/STAB_AIM_PLAN.md (aim constraint) + AMAP:15,24 (`ResolveActionAim`, ActionAim row). It reads the box limit from config. MIX: the 6 deg and 0.02 thresholds are hand-set, and it runs on the authored `StabAction` clip, so a clip re-author can move it. |

#### MTile.Tests/Animation/ActionOverlayTests.cs — class ActionOverlayTests — 14 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 28 | WalkPlusSlash_ArmsOverridden_LegsKeepCycling | KEEP-DOCUMENTED | - | no | `"legs froze while slashing — cadence should keep cycling under an UpperBody overlay"` | ABM:90 (UpperBody = chest subtree, region-masked overlay). Synthetic clips, so retune-proof. |
| 65 | LowerBody_Untouched_ByUpperBodyOverlay | KEEP-INVARIANT | - | no §5 | `worst < UntouchedTolerance` | Masked bones are untouched (FP tolerance). In BACKLOG §5's resolved record (equality changed to 1e-3 tolerance). |
| 108 | GradedOverlay_PartiallyDrives_OffRegionBones | KEEP-DOCUMENTED | - | no | `|leg - lerp(base,overlay,0.3)| < 0.03f` | ABM:90 and Plans/ANIMATION_OWNERSHIP_CONTRACT.md:24 (OffRegionWeight grades off-region bones). Synthetic values. |
| 139 | GradedOverlay_ZeroOff_IsHardMask | KEEP-REGRESSION | - | no | `Assert.Equal(control...Rotation, graded...Rotation)` | Comment: "Regression guard for the legacy binary-mask behavior". Note: it uses exact float equality, the same pattern that made line 65 flaky (BACKLOG §5 record). |
| 165 | GradedOverlay_OverWalk_CadenceStillAdvances | KEEP-INVARIANT | - | no | `Assert.False(float.IsNaN(a))`; `"legs froze under a graded overlay"` | No NaN, no freeze. |
| 191 | InactiveActions_NoOverlay (Theory x4) | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, anim.State.ActionWeight)` | AMAP:67 (`IsOverlayAction` excludes None/NullAction/ReadyAction/RecoveryAction). The `ReadyAction` row is a phantom: CODEBASE_OVERVIEW.md:298 says "There is no ReadyAction" (see notes). |
| 204 | VariantOnlyAction_BindsItsPhaseClip_ButNotOverASettle | KEEP-DOCUMENTED | - | no | `"the settle tail, not the charge stance, should be drawn through the end-lag"` | AMAP:68-69 (variant-only phase clips; SettleShare/SettleClip through the recovery countdown). |
| 235 | MissingClip_NoOverlay | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, anim.State.ActionWeight)` | AMAP:66 ("A missing action clip silently draws no overlay"); ABM:80 "No aliases, no fallback". |
| 247 | ActionEnd_FadesOut_FromLastPose | KEEP-INVARIANT | - | no | `w <= prevW + 1e-6f`; `!IsNaN`; `dEnd < dSlash` | Monotonic fade, no NaN, eases back. |
| 281 | ComboRebind_NoWeightDip | KEEP-INVARIANT | - | no | `ActionWeight > 0.9f` during rebind | Continuity: no pop when one overlay clip swaps for another. Synthetic clips. |
| 307 | ClipOutlasted_HoldsFinalPose | KEEP-DOCUMENTED | - | no | `|arm - SlashArm| < 0.2f` | AMAP:69 (progress < 0 means the clip's own normalized ActionTime, clamped). |
| 326 | Overlay_TimeRemapsToReportedProgress | KEEP-DOCUMENTED | - | no | `"clip should sit at its midpoint"` | AMAP:69; ABM:93 (AnimationProgress remaps the clip onto [0,1]). |
| 354 | Overlay_SettlePlaysThroughRecoveryCountdown | KEEP-DOCUMENTED | - | no | `Assert.True(anim.OverlayActive, "the settle should keep the overlay bound through recovery")` | AMAP:69 (SettleShare scales τ; settle plays down the recovery countdown). Commit d50582c. |
| 397 | Overlay_PhaseVariantBindsItsClip_AndSettleClipPicksTheEnding | KEEP-DOCUMENTED | - | no | `"throw successor expected"`; `"whiff successor expected"` | AMAP:68-69 (`<Action>.<Variant>`, SettleClip successor); Plans/TODO_CAMPAIGN.md:101 (Grab phases). |

#### MTile.Tests/Animation/ClipBindingTests.cs — class ClipBindingTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 40 | EveryAnimClip_HasAnAuthoredFile (Theory x2) | KEEP-DOCUMENTED | - | no | `"AnimClip values with no clip file"` | AMAP:66 (a missing movement clip throws); CODEBASE_OVERVIEW.md:416. |
| 53 | GuidedLipManeuvers_EachBindADistinctClip | KEEP-DOCUMENTED | - | no | `Assert.Equal(names.Count, names.Distinct(...).Count())` | ABM:50-54: "`ClipBindingTests` pins that they stay distinct." |
| 65 | EveryOverlayAction_HasAClipWithMatchingType | KEEP-DOCUMENTED | - | no | `"action states with no clip whose Type matches their class name"` | CLAUDE.md ("Adding an ActionState subclass requires an authored clip"); CODEBASE_OVERVIEW.md:481. |
| 77 | EveryActionTypedClip_HasAnActionClass | KEEP-DOCUMENTED | - | no | `"clips typed for an action class that does not exist (dead clips)"` | ABM:173-184 (dead bindings `Misc`/`wave.json`, fixed 2026-08-04). The hand-kept exemption list (ClimbHands, LandRun...) needs upkeep. |
| 104 | EveryOverlayAction_ReportsProgress_OrHasALoopingClip | KEEP-DOCUMENTED | - | no | `"actions that neither report AnimationProgress nor loop"` | CLAUDE.md ("an action that declines AnimationProgress needs a looping clip"); CODEBASE_OVERVIEW.md:418. |
| 141 | SettleClips_Resolve_AndGrabBindsAllFourPhases | KEEP-DOCUMENTED | - | no | `Assert.Equal("GrabAction.Whiff", byType["GrabAction"].SettleClip)` | Dangling-settle check is an invariant. Grab phases: TODO_CAMPAIGN.md:101. Charge stances: AMAP:68. MIX: pins today's clip names. |

#### MTile.Tests/Animation/ClipBindingsTests.cs — class ClipBindingsTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 23 | DrivenExtraBone_RoundTripsThroughJsonAndComposition_AndOmitsNull | KEEP-INVARIANT | - | no | `Assert.DoesNotContain("\"Driver\": null", json)`; `Assert.Equal("aim", reloadedRig...Driver)` | Serialization round trip. |
| 83 | ApplyDrivenBones_AimDriver_AlignsWorldForwardForBothFacingsAndTiltedParent (Theory x11) | KEEP-INVARIANT | - | no | `Assert.Equal(aimDir.X, worldForward.X, 4)` | Pure-function math contract, mirror symmetry. |
| 113 | ApplyDrivenBones_NullOrZeroAim_DefaultsToHorizontalFacing (Theory x2) | KEEP-INVARIANT | - | no | `Assert.Equal(facing, fwd.X, 4)` | Degenerate-input contract. |
| 136 | AimSpan_RoundTripsClonesAndWindowGates | KEEP-INVARIANT | - | no | `Assert.False(span.IsActiveAt(0.76f))`; `Assert.Equal(2, span.To.Count)` | Window boundaries, deep clone, JSON round trip. |
| 194 | CharacterAnimator_AimSpanWindowGatesAndSupportsMultiTip_AndLegacyFallbackWorks | KEEP-INVARIANT | - | no | `Assert.False(animator.SolvedThisFrame)` outside the window, `True` inside | API contract of the AimSpan window and the legacy AimFrom/AimTo gate. Synthetic clips. |
| 302 | AnimAttachment_OffsetAndMirror_RoundTripAndTransformCorrectly | KEEP-INVARIANT | - | no | `Assert.Equal(facing == 1 ? -1f : 1f, det, 4)` | Round trip, default omission, transform parity. The 23.625 is a fixture value, not a tuning. |
| 385 | CopyFilteringEffect_SuppressesMatchingSpriteAndFallback_KeepsEverythingElse | KEEP-INVARIANT | - | no | `Assert.Equal(4, dst.Count)` | Pure-function contract of the filter. |
| 422 | SeededBipedGroundSlashes_DriveAimPivotAndSampleSwingAttachment (Theory x3) | SUSPECT-PINNED-NUMBER | medium | no | `[InlineData("GroundSlash1", "slash_crescent", 23.625f, 1.0f, true)]` → `Assert.Equal(expectedOffsetX, swing.Attachment.OffsetX, 3)` | Golden copies of authored clip fields (OffsetX/Scale/Mirror) in `SkeletonStates/biped`. Any editor re-author breaks it. MIX: the aim_pivot alignment and "no legacy hand-IK" checks are invariants. Rewrite candidate: yes (keep the effect, point and aim-alignment checks; drop the offset, scale and mirror literals). |
| 462 | SeededDrafts_LoadCleanlyAndResolveAttachments (Theory x4) | SUSPECT-SNAPSHOT | medium | no | `Assert.Single(drafts, d => d.Name == clipName)` for `gs1_sharp`/`stab_sharp`... | Pins the existence and contents of scratch drafts in `SkeletonDrafts/biped`, the sprite-anim skill's draft area. No doc names these drafts (only MTile.Demo/CONTROLS.md mentions one). Deleting or renaming a draft fails it. |

#### MTile.Tests/Presentation/AudioMixerAndPolicyTests.cs — class AudioMixerAndPolicyTests — 24 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 66 | FireDedupDropsReplayedFrameAndId | KEEP-DOCUMENTED | - | no | `Assert.Single(backend.Started)` after replaying frame 20 | AP:155-159 ("Dedup subsumes replay suppression"). |
| 85 | FireCoalescesTileBreakBurstIntoOneLouderCentroidVoice | KEEP-DOCUMENTED | - | no | `Assert.Single(burstBackend.Started)`; `InRange(LastPan, 94f/700f, 96f/700f)` | AP:174-181 (fold into gain plus centroid); AAL:40. MIX: `/700` mirrors a private PanWidth and `MaxPerFrame==1` is assumed. Contradicts BACKLOG 7.4 (`MaxVoicesPerKind = 8`). |
| 108 | FireBeforeBeginFrameStillFlushesInEndFrame | KEEP-REGRESSION | - | no | `Assert.Single(backend.Started)` (DevTone fired before BeginFrame) | Pins the F9 dev-tone ordering in Game1 (AP:527). |
| 123 | SustainRetargetsWithoutRestartAndFadesOutOnDeparture | KEEP-DOCUMENTED | - | no | `Assert.Single(backend.Started)`; `Assert.True(voice.Stopped)` after fade | AP:167-171 ("Retarget, don't restart"; "Fade out on departure"). MIX: the 6x0.02 s loop implicitly bounds FadeSeconds ≤ 0.12. |
| 156 | EntityHitsSoundOnceAndSurviveRollback | KEEP-DOCUMENTED | - | no | `Assert.Single(backend.Started, v => v.Kind == SoundKind.HitConnect)` across re-collect and rollback | AAL:35 (HitGeneration-driven); AP §4 rollback dedup. |
| 200 | ThrowPlaysThrowSoundNotHitConnect | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain(..., SoundKind.HitConnect)` on a throw | AAL:34 ("wired GameAudio.Throw (excluded from HitConnect)"). |
| 230 | PresentationEventsRouteShotBurstMassLandAndSimultaneousRespawns | KEEP-DOCUMENTED | - | no | `Assert.Equal(2, ...Respawn).Count)` | AAL:37 (ShotBurst, MassLand) and AAL:40 ("simultaneous PlayerRespawn dedup"). The MassLandBodyHitBit→ClodBurst mapping is code-only. |
| 250 | GroundBraceTriggersAudioAndGravelOnGroundedShoveNotNormalWalk | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain(..., GroundBrace)` while walking; `Assert.True(brace.Loop)` | AAL:37 (GroundBrace plus BraceGravel); GVP §5A.4. MIX: `intensity > 0.25f` is pinned, and the shove is hand-injected (velocity and LastHitDir written directly). |
| 295 | TileBreakShapesPitchAndGainByMaterial | KEEP-DOCUMENTED | - | no | `hardened.InitialPitch < stone.InitialPitch && stone.InitialPitch < foam.InitialPitch` | AAL:37,45 ("TileBreak per-material pitch/gain shaping off TileType"). The direction of the ordering is code-only, but it matches the material-strength order. |
| 326 | CombatChargeSustainsLoopAndPingsOnceOnSweetSpot | KEEP-DOCUMENTED | - | no | `Assert.Single(..., SoundKind.SweetSpotPing)`; `chargeLoop.Loop` | AAL:36 (ChargeLoop, SweetSpotPing). MIX: the 75-frame hold is hard-coded from a ChargeRampSeconds of 1.0 s. |
| 350 | HeavyHitstopBoostsHitConnectGainAndLowersPitch | KEEP-DOCUMENTED | - | no | `heavy.LastVolume > normal.LastVolume`; `heavy.InitialPitch < normal.InitialPitch` | AAL:35 ("boosts gain and lowers pitch on heavy hitstop (LastHitStopSeconds >= 0.08s)"). |
| 377 | PeelSnapFiresOnceForNewlySpawnedLobbedAreaProjectile | KEEP-DOCUMENTED | - | no | `Assert.Single(backend.Started, v => v.Kind == SoundKind.PeelSnap)` | AAL:37 ("PeelSnap on LobbedAreaProjectile spawn"); replay dedup. |
| 401 | TutorialContraptionsSoundOnStateEdges | KEEP-DOCUMENTED | - | no | `Assert.Contains(..., ClankMetal)`; `Assert.Single(..., TutorialCrystal)` | AAL:37 (tutorial cues plus "rejected-hit ClankMetal"). Weakness: the plate and door are spawned but never toggled, so their cues are untested despite the name. |
| 438 | GrabLatchFiresOnceWhenGrabActionCatchesVictim | KEEP-DOCUMENTED | - | no | `Assert.Single(..., GrabWhiff)`; `Assert.Single(..., GrabLatch)` | AAL:36 (GrabWhiff, GrabLatch). The "6f startup" comment matches FrameData.GrabAction.Startup=6. Note: GrabWhiff fires on every grab entry, including successful ones (see notes). |
| 470 | GuardRaiseAndSiegePodPlantsFireAudioCues | KEEP-DOCUMENTED | - | no | `Assert.Single(..., GuardRaise)`; `Assert.Single(..., SiegeBlast)` | Code and commit only, so weak. AAL:49 and :63 still list guard raise and siege pod as unwired `[ ]`, so the doc is stale. Reads PlantTuning.SiegePodGrowSeconds. |
| 510 | HeavySwings_DelayWhooshUntilNearActiveFrames_AndSilentIfCancelledInWindup | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.InRange(stabTrigger, 0.10f, FrameData.StabAction.Startup)`; `Assert.Equal(0f, SwingTriggerSeconds(new GroundSlash1()))` | The heavy-delay policy appears in no doc. Plans/HIT_FEEL_PLAN.md §3b specifies firing on the action-entry edge. It reads FrameData, but the 0.10 floor is pinned. A plausible policy that nobody wrote down. |
| 593 | EveryManifestStemMapsToAKnownSoundKind | KEEP-INVARIANT | - | no | `Assert.Contains(stem, known)` | Consistency between the manifest and the SoundKind enum (AAL: "zero untracked clips"). |
| 603 | ThornSoundKinds_HaveExpectedStemsVariantsCapsAndCooldowns | SUSPECT-PINNED-NUMBER | low | no | `Assert.Equal(1, SoundKinds.MaxPerFrame(SoundKind.ThornGrow))`; `e.Variants >= 3` | The cap and variant count are hard-coded. The cooldown half reads `GameAudio.ThornGrowCooldownFrames`, which is fine. AAL:64 still lists thorns as unwired. Rewrite candidate: yes (drop the MaxPerFrame and Variants literals; keep the coalesce and cooldown behaviour). |
| 638 | ThornCrumble_EscalatesAcrossFractureStages_AndDedupsRollbacks | SUSPECT-ASSUMED-DESIGN | low | no | `crumbles[0].LastVolume < crumbles[1].LastVolume && crumbles[1].LastVolume < crumbles[2].LastVolume` | Escalation by stage is an undocumented sound-design call. MIX: the replay dedup half is a documented invariant (AP §4). |
| 680 | ThornEvents_WireEndToEnd_FromChunkMapThroughPresentationLogToGameAudio | KEEP-INVARIANT | - | no | `Assert.Contains(..., ThornGrow)`; `Assert.Contains(..., ThornCrumble)` | ChunkMap thorn events reach GameAudio. Caveat: "end to end" is overstated. The test re-implements Game1.cs:994-1005's subscription lambdas instead of using them, so drift in Game1's wiring would stay green. |
| 722 | AmbientSoundKinds_AreLoopsWithMappedManifestEntries | KEEP-INVARIANT | - | no | `Assert.True(SoundKinds.IsLoop(SoundKind.AmbientWind))` | Stem, manifest and loop-flag consistency. Ambient beds are code and commit only (53b779d); no plan mentions them. |
| 733 | AmbientLoops_SustainCenteredNonSpatial_FadeOnPause_AndStopOnStopAllOrMute | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, wind.LastPan, 4)`; `Assert.True(wind.Stopped)`; `LiveVoices == 0` after Mute | Fade on departure: AP:171. Pause and mute: GVP §7F. MIX: `InRange(wind.LastVolume, 0.04f, 0.25f)` is a pinned loudness band. |
| 797 | AmbientLoops_ModulateWithOpenSkyAndAltitude | SUSPECT-ASSUMED-DESIGN | low | no | `openWind.LastVolume > caveWind.LastVolume`; `openNature.LastVolume > caveNatureVol` | "Caves are quieter than open sky" appears in no doc (code and commit 53b779d only). Sensible, but an unwritten sound-design opinion. |
| 839 | ThornCrumble_KeepsPitchNaturallyBoundedAcrossMaterialsAndStages | SUSPECT-PINNED-NUMBER | medium | no | `Assert.Contains(SoundManifest.Entries, e => e.Stem == "thorn_crumble" && e.Variants == 4)`; `InRange(v.InitialPitch, -0.20f, 0.25f)` | `Variants == 4` snapshots today's asset count; adding a fifth clip fails it. The pitch band is hand-picked. Rewrite candidate: yes (assert pitch within the backend's legal [-1,1] and `Variants >= 1`). |

#### MTile.Tests/Presentation/AudioVolumeTests.cs — class AudioVolumeTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 36 | DefaultSliderGivesTheShippedLoudness | KEEP-DOCUMENTED | - | no | `Assert.Equal(0.8f, AudioVolume.ToMasterVolume(AudioVolume.DefaultSlider), 4)` | GVP:400 ("70% equals the old fixed loudness") and the §7F table (Volume default 70%). The 0.8 comes from AudioVolume.cs's ReferenceMaster. |
| 43 | CurveIsSquareOfSlider | KEEP-DOCUMENTED | - | no | `Assert.Equal(full * 0.25f, ToMasterVolume(0.5f), 5)` | GVP:400 ("The slider is squared"). |
| 53 | CurveIsMonotonic | KEEP-INVARIANT | - | no | `Assert.True(g > prev ...)` | Monotonic. |
| 69 | OutOfRangeSlidersAreClamped (Theory x4) | KEEP-INVARIANT | - | no | `Assert.Equal(expectedSlider, AudioVolume.ClampSlider(slider))` | Clamp and NaN/infinity contract of a pure function. |
| 76 | MasterVolumeChangeReachesAPlayingLoop | KEEP-DOCUMENTED | - | no | `Assert.Single(backend.Started)`; `Assert.Equal(0.5f * 0.2f, LastVolume, 4)` | AP:167 (retarget, don't restart) plus GVP:400 (the squared curve, so half the slider gives a quarter of the gain). |
| 96 | UnsustainedLoopStopsWithinAFewFrames | KEEP-DOCUMENTED | - | no | `Assert.True(backend.Started[0].Stopped)` | AP:171 (fade on departure); GVP §7F (pause). Overlaps AudioMixerAndPolicyTests:123's fade half, but is not an exact duplicate. |

#### MTile.Tests/Presentation/BlockBreakCombatEffectsTests.cs — class BlockBreakCombatEffectsTests — 11 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 30 | PlainBreakAndDamageCell_KeepZeroDirectionAndFireBothEvents | KEEP-INVARIANT | - | no | `Assert.Equal(2, legacyCount)`; `Assert.Equal(Vector2.Zero, imp.dir)` | One event per break on both channels; undirected breaks carry zero direction. CLAUDE.md: "World reactions go through events". |
| 52 | CombatSystem_LightVsBigHit_PropagatesDirectionAndHigherIntensity | SUSPECT-PINNED-NUMBER | low | no | `light.intensity > 0.15f && light.intensity < Effects.BigHitThreshold`; `heavy.intensity > light.intensity * 1.5f` | The direction propagation (`Dot > 0.99`) is an invariant. Whether a 0.5-damage hitbox lands below the big-hit tier, and the 0.15 and 1.5x margins, are tuning. Code and commit only. Rewrite candidate: yes (keep direction plus heavy > light). |
| 107 | CombatSystem_TilesOnlyOccludedBurst_UsesOutwardOriginDirectionAndBigHitIntensity | KEEP-INVARIANT | - | no | `Vector2.Dot(imp.dir, expected) > 0.98f` | Burst breaks point away from the origin. MIX: "burst is always big-hit" (`>= BigHitThreshold`) is a code-only tier choice. |
| 149 | ImpactSpringField_BigCrater_EmitsDirectionalHighIntensityBreaks | KEEP-INVARIANT | - | no | `imp.dir.Length() > 0.99f`; `Dot(avgDir, strikeDir) > 0.80f` | Normalized and aligned. MIX: `impacts.Count >= 3` and the big-hit tier are mildly pinned. |
| 177 | ChargedBlast_EmitsRadialOutwardHighIntensityBreaks | KEEP-INVARIANT | - | no | `Vector2.Dot(imp.dir, outward) > 0.98f` | Radial-outward direction. MIX: `impacts.Count >= 6` is pinned to the blast radius. |
| 209 | SiegeBlast_EmitsRadialDiscAndAimedLanceBigHitBreaks | KEEP-INVARIANT | - | no | lance `Dot(imp.dir, aim) > 0.99f`; disc radial `> 0.95f` | Direction semantics read `SiegeBlast.BlastRadius`. MIX: `lanceChecked >= 4` is pinned. |
| 253 | EffectsTileBreak_BiasesDebrisVelocityAlongAttackDir_AndSpawnsShockwaveOnlyForBigHits | SUSPECT-PINNED-NUMBER | medium | no | `Assert.Equal(8, legacyPs.Count)`; `bigLines >= 6`; `bigGlows >= 4`; `bigAvgSpeed > lightAvgSpeed * 1.4f` | Particle counts and the speed ratio are emitter tuning; no doc gives them. Rewrite candidate: yes (assert forward bias, zero rings below the threshold and ≥1 ring at or above it). |
| 320 | PresentTileBreaks_ClustersLargeRadialBlastWithoutRingSpam | KEEP-INVARIANT | - | no | `Assert.InRange(rings, 1, 2)`; ring centred at the epicentre | No ring spam; a bounded particle budget. MIX: `ps.Count < 260` is a pinned budget. |
| 365 | PresentTileBreaks_DirectionalCluster_EmitsForwardSurgingShockwave | SUSPECT-ASSUMED-DESIGN | low | no | `Vector2.Dot(p.Velocity, dir) > 10f` | That a directional ring drifts forward is an unwritten VFX style choice (code and commit only). |
| 397 | PresentationEventLog_PreservesBreakDirectionAndDedupesAcrossRollback | KEEP-INVARIANT | - | no | `Assert.Equal(dir, ev.Direction)`; `Assert.Empty(log.Pending)` after replay | Payload round trip plus replay dedup (AP §4). |
| 417 | StackedMultiLayerBreakAndPlace_EmitDistinctLayerEventsAndPresentationIds | KEEP-INVARIANT | - | no | `Assert.Equal(3, brokenLayers.Count)`; `Assert.Equal(3, log.Pending.Count)` | One event per layer; layers stay distinct under dedup. Caveat: the emit lambdas copy Game1.cs:980-993 instead of exercising them. |

#### MTile.Tests/Presentation/CombatEffectsPolishTests.cs — class CombatEffectsPolishTests — 12 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 56 | HitFlash_DecouplesPeakDurationFromLongHitstop_AndPreservesDedupAndConsecutiveHits | KEEP-DOCUMENTED | - | no | `afterPeak > 0f && afterPeak < 0.35f`; `Assert.Equal(0.9f, tracker.Intensity(EntityA), 3)` on a new stamp | GVP §5B.3 ("strong flash for roughly 17–33 ms... Preserve per-entity stamp deduplication") plus the §Regression tests bullet ("repeated hit stamps do not restart flashes, consecutive real hits still register"). MIX: the 0.35 threshold. |
| 97 | SpriteSkin_FlashGainIsLowered_AndReducedFlashesCapsAdditiveDiffuse | SUSPECT-PINNED-NUMBER | medium | no | `Assert.Equal(0.9f, SpriteSkin.FlashGain, 3)`; `Assert.Equal(0.81f, normal, 3)` | GVP §5B.2 names 0.9 only as "the review's lighter trial" value to start from, so it is a tuning knob. The reduced < normal and cap checks are legitimate. Rewrite candidate: yes (drop the exact 0.9 and 0.81; keep the cap and ratio). |
| 114 | HitFlashSystem_ReducedFlashes_ScalesAndCapsIntensity_DuringLiveSimHit | KEEP-DOCUMENTED | - | no | `r0 <= HitFlashSystem.ReducedFlashPeakCap + 1e-4f`; `Intensity(p2) < n0 * 0.25f` | GVP §7F (Reduced flashes) plus §5B.3 (decay during the freeze). It reads the cap constant. MIX: `n0 > 0.7f`. |
| 150 | MotionFx_BladeSparks_SuppressedWhenArcRenders_PreservedForFallbackOrSparksStyle | KEEP-DOCUMENTED | - | no | `Assert.False(ShouldEmitBladeSparks(hasRenderedSwingArc: true, VfxRenderStyle.Clipsheet))` | GVP §5A.2 ("suppress this extra emission when the swing already has a rendered arc... Preserve a readable fallback"). |
| 161 | MotionFx_LiveSwing_SuppressesBladeSparksWhenArcReplacesSlash_AndKeepsShortFallbackInSparksStyle | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, clipsheetWithArc)`; `InRange(missingMaxLife, 0.045f, 0.095f)` | GVP §5A.2-3. MIX: the life band borrows §5A.3's 50–90 ms chip window for the fallback sparks. It mutates the static `VfxVariants.Style` (restored in finally). |
| 227 | MotionFx_TipContinuity_ResetsOnStopActionChangeFacingFlipRewindAndJump | KEEP-DOCUMENTED | - | no | `Assert.False(IsTipSegmentContinuous(... -1 ...))` | GVP §5A.3 ("Reset the trail's previous tip when emission stops, the action changes or facing flips"). |
| 264 | MotionFx_LiveFacingFlipBetweenSwings_NeverSpawnsConnectingSparksAcrossBody | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, flipLines)` (only inside `if (anim.DisplayFacing != prevFacing)`) | GVP §5A.3 plus §Regression tests ("no stale tip connects across a flip"). Vacuity risk: nothing asserts that a flip happened, so it passes trivially if DisplayFacing never changes. |
| 316 | MotionFx_SuppressesAnkleGravelOnOrdinaryForwardAttackSteps_KeepsRealShoveBack | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, attackerGravelSquares)`; `Assert.True(externalShove)` | GVP §5A.4 ("Reduce the offending cosmetic emitter on ordinary forward steps. Keep intentional sliding feedback"). MIX: the 105 and 160 px/s probes bracket a code-only 135 px/s threshold. |
| 367 | HitFeel_OffsetsContactToIncomingSide_ScalesHeavyAndSweetCompactly_AndEmitsShortChips | KEEP-DOCUMENTED | - | no | `InRange(offsetRadii, 0.8f, 1.0f)`; `InRange(p.MaxLife, 0.050f, 0.090f)` | GVP §5B.1 (0.8–1.0 radii), §5A.3 (2–4 chips, 50–90 ms), §5B.2 (reduced heavy and sweet scales). MIX: `InRange(heavy, 0.50f, 0.75f)` and the sweet band are pinned around the doc's trial formulas. |
| 398 | PresentTileBreaks_AttenuatesOnlyNearbyOverlappingTerrainFlashAndPlume_LeavesDistantBreaksCrisp | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, nearOvl.additiveFlashGlows)`; `Assert.Equal(farBase.dustClouds, farOvl.dustClouds)` | GVP §5B.4 and the table row "Body and terrain together: Body contact wins. Reduce only the overlapping terrain flash and plume". |
| 459 | HitFeel_ShakeScale_ScalesCameraShakeAndZoomPunchSmoothlyToZero | KEEP-DOCUMENTED | - | no | `Assert.Equal(full.zoomPunch * 0.5f, half.zoomPunch, 4)`; `Assert.Equal(0f, zero.shakeMag, 5)` | GVP §7F ("Screen shake 100%, adjustable to 0"). MIX: `full.shakeMag > 2.0f`. |
| 505 | HitFeel_ReducedFlashes_DimsAndShrinksAdditiveImpactFlashes | KEEP-DOCUMENTED | - | no | `reduced.maxFlashSize < normal.maxFlashSize * 0.75f`; `normal.maxFlashSize > 25f && normal.maxFlashRgb >= 250` | GVP §7F (Reduced flashes). MIX: the 25 px and 250 RGB floors are pinned emitter values. |

#### MTile.Tests/Presentation/TelegraphListTests.cs — class TelegraphListTests — 11 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 14 | RecordsShapesInOrderAndClears | KEEP-INVARIANT | - | no | `Assert.Equal(4, t.Count)`; `Assert.Equal(0, t.Count)` after Clear | API contract of the sim→render seam (CLAUDE.md "Sim-side code never draws"; Drawing/MAP.md:7,30). |
| 40 | CentredRectAndRayDeriveFromBoxAndLine | KEEP-INVARIANT | - | no | `Assert.Equal(new Vector2(8, 18), t[0].A)` | Pure geometry contract. |
| 55 | TrailEmitsFadingLineSegmentsWithoutGraphics | KEEP-INVARIANT | - | no | `Assert.Equal(30f, t[0].A.X, 3)` | Ordering and width-bound contract. |
| 74 | ArcSpansTheRequestedWedgeAsLineSegments | KEEP-INVARIANT | - | no | `Assert.Equal(10f, (t[i].A - centre).Length(), 3)`; `Assert.Equal(t[0].B, t[1].A)` | Geometry: points on the circle, a contiguous chain. |
| 99 | GuardActionTelegraphsAShieldInsideTheCoveredCone | KEEP-INVARIANT | - | no | `Dot(dir, UnitX) >= cos(CombatState.GuardConeHalfAngle) - 1e-3f` | The drawn shield matches the mechanic; it reads the cone constant. Commit d68d4aa "draw the cone it actually protects". |
| 122 | GuardShieldTelegraphMirrorsWithFacing | KEEP-INVARIANT | - | no | `left[i].A.X <= body.Position.X + 1e-3f` | Mirror symmetry. |
| 135 | GuardShieldTelegraphRotatesWithTheAim | KEEP-INVARIANT | - | no | `Dot(dir, aim) >= cos - 1e-3f` | Drawn cone equals the aimed block cone (commit e88a61c). |
| 155 | PulseActionTelegraphsNothingOutsideItsHitboxWindow | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.Equal(0, t.Count)` at TimeInState 0 | "No telegraph before the hitbox window" is a code-only opinion. Adding a wind-up tell (normal for a telegraph) would fail it. |
| 165 | BurstActionTelegraphsNothingOutsideItsHitboxWindow | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.Equal(0, t.Count)` at TimeInState 0 | Same as line 155. |
| 177 | Sprite_RecordsArtAndCountsItsFallbackShapes | KEEP-INVARIANT | - | no | `Assert.Equal(2, t[1].Fallback)` | API contract of Sprite/EndFallback. |
| 196 | DistinctCombatMoves_EmitTheirDefaultSwingSprites | KEEP-DOCUMENTED | - | no | `Assert.Equal(SlashLikeAction.CrescentEffect, ...Art)`; `Assert.Equal(SlashLikeAction.HeavyEffect, t[0].Art)` | GVP §5A.1 (crescent for the first swings, double arc as the finisher cue). It reads FrameData startups and effect constants. MIX: the crouch, dair, kick, hammer, pulse and burst mappings are code-only, and `t[0].Scale > 1.3f` is pinned. |

#### MTile.Tests/Sim/PresentationEventLogTests.cs — class PresentationEventLogTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 15 | ReplayedFrameIsNotPresentedTwice | KEEP-REGRESSION | - | no §5(file) | `Assert.Empty(log.Pending)` on replay | BACKLOG 5.14 FIXED (duplicate particles during rollback re-sim) cites this file; AP §4. |
| 28 | RepeatedRollbacksOverTheSameFrameStayDeduped | KEEP-REGRESSION | - | no §5(file) | `Assert.Single(log.Pending)` after 5 emits | BACKLOG 5.14. |
| 36 | DistinctTilesAndFramesArePresentedSeparately | KEEP-INVARIANT | - | no §5(file) | `Assert.Equal(3, log.Pending.Count)` | The dedup key is exactly (frame, id); no over-dedup. |
| 46 | ResetForgetsTheOldTimeline | KEEP-INVARIANT | - | no §5(file) | `Assert.Single(log.Pending)` after Reset | No leaked state across a stage reload. |

#### Batch notes

**Totals (98 methods):**

| Category | Count |
|---|---|
| KEEP-INVARIANT | 34 |
| KEEP-DOCUMENTED | 47 |
| KEEP-REGRESSION | 4 |
| SUSPECT-PINNED-NUMBER | 6 (medium 4, low 2) |
| SUSPECT-SNAPSHOT | 1 (medium) |
| SUSPECT-ASSUMED-DESIGN | 6 (all low) |
| SUSPECT-VACUOUS | 0 |
| SUSPECT-STALE | 0 |

No high-confidence suspects. Nothing in this batch is red or skipped.

**Patterns:**
- **Overlay and binding tests are healthy.** `ActionOverlayTests` uses synthetic clips (`BuildSlashClip`/`GradedCast`/`Phase`), so it tests animator contracts without depending on authored content. Almost all of its claims trace to Animation/MAP.md:66-69 or ANIMATION_BINDING_MAP.md. `ClipBindingTests` is the CLAUDE.md-mandated guard. Keep both.
- **The suspects are clustered.** They sit in `ClipBindingsTests` (rows that pin authored clip and draft content), in the newest audio additions (thorn and ambient, commit 53b779d, 2026-12-16), and in the particle-emitter tests (counts and ratios).
- **The visual-polish tests are doc-driven.** `CombatEffectsPolishTests` follows GVP §5A/§5B/§7F almost line by line. Several of its assertions are bands around GVP's own trial numbers (FlashGain 0.9, the sprite-scale formulas, 50–90 ms), so they are documented-ish but will need updating when those trials are retuned.

**Doc contradictions and stale docs:**
- **ReadyAction is a phantom.** CODEBASE_OVERVIEW.md:298 says "There is no `ReadyAction`". Yet Animation/MAP.md:67, `CharacterAnimator.cs:1154,1480`, `ClipBindingTests.NoOverlay` and the `ActionOverlayTests.InactiveActions_NoOverlay("ReadyAction")` row all still name it. That theory row tests a string no live action produces (harmless, but stale).
- **Per-frame voice cap.** BACKLOG 7.4 says `AudioMixer.Fire` uses `MaxVoicesPerKind = 8` and is "Untuned and unexercised". The tests assert a per-kind `SoundKinds.MaxPerFrame` (TileBreak = 1, Thorn* = 1), and AAL:40 says coalescing shipped. BACKLOG 7.4 is stale.
- **The audio asset list lags the code.** AAL:49 (guard raise), :63 (siege pod) and :64 (thorns) are still unchecked `[ ]`, but `GuardRaise`, `SiegeCharge`, `SiegeBlast`, `ThornGrow` and `ThornCrumble` are wired and tested.
- **Swing whoosh timing.** Plans/HIT_FEEL_PLAN.md §3b specifies the swing whoosh on the action-entry edge. The code (and `HeavySwings_Delay...`) delays heavies to near their active frames. No doc records that change.

**Possible bugs or emergent behaviour papered over:**
- **GrabWhiff plays on every grab.** `GameAudio.GrabWhiff` fires on every `GrabAction` entry (`Audio/GameAudio.cs:777-781`), including grabs that latch. `GrabLatchFiresOnce...` asserts both a Whiff and a Latch on a successful grab, which enshrines "whiff" playing on a hit. If "whiff" is meant to mean "missed", this is a naming or semantics bug.
- **Copied wiring.** `ThornEvents_WireEndToEnd...` and `StackedMultiLayerBreakAndPlace...` copy Game1.cs:980-1005's subscription lambdas instead of exercising them. The real Game1 wiring (layer in `Id.C`, the thorn kinds) has no test. Drift in Game1 stays green.
- **Possibly vacuous flip check.** `MotionFx_LiveFacingFlipBetweenSwings...` asserts only inside `if (DisplayFacing != prevFacing)` and never asserts that a flip occurred. A one-line `Assert.True(sawFlip)` would fix it.
- **Exact float equality.** `GradedOverlay_ZeroOff_IsHardMask` uses exact float equality, which is the same failure mode BACKLOG §5 recorded for `LowerBody_Untouched` (FP noise). It could go flaky on solver changes.
- **Untested cues.** `TutorialContraptionsSoundOnStateEdges` spawns a plate and a door but never triggers them, so the plate and door cues have no test despite the name.

**Helpers a deletion would orphan:**
- Deleting both `ClipBindingsTests.SeededBipedGroundSlashes...` and `SeededDrafts...` orphans `ClipBindingsTests.Root()`, unless `CharacterAnimator_AimSpanWindowGates...` keeps it. It does (line 197), so nothing is orphaned.
- Deleting `ThornCrumble_KeepsPitchNaturallyBounded...` orphans nothing.
- The ambient tests share `MakeSimWithTarget` with many keepers.
- Deleting both Pulse/Burst "nothing outside window" tests orphans nothing.


### Batch D2: impact damage, KO/HUD feedback, tutorial

Classifier: D2. Read-only. Abbreviations: OV = CODEBASE_OVERVIEW.md, BL = BACKLOG.md, TP = Plans/TUTORIAL_PLAN.md, TD = todo_done.txt.

#### MTile.Tests/Sim/ImpactCraterTests.cs — class ImpactCraterTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 118 | AHardImpactOpensACraterWiderThanTheBody | SUSPECT-PINNED-NUMBER | medium | no | `Assert.True(hole.Width >= 7 …)`; `Assert.True(hole.Broken >= 24 …)` | The claim "wider than the body" is legitimate (commit 90c650d; OV:153 ImpactSpringField). But 7 wide and 24 cells at 2400 px/s are crater-size goldens for the shipped profile and dirt MaxHP. Rewrite candidate: yes. Assert width > ceil(body width / TileSize) + 1 and drop the cell count. The header comment still says "16px tiles". |
| 132 | CraterGrowsWithImpactEnergy | KEEP-INVARIANT | - | no | `Assert.True(counts[1] > counts[0] && counts[2] > counts[1] …)` | Crater size grows with energy whatever the tuning. Strictly-greater could saturate at extreme tunings, but the relation is the claim. |
| 153 | SustainedTravelBoresAWideTunnel | SUSPECT-PINNED-NUMBER | low | no | `Assert.True(hole.Width >= 3 …)` | Comment: "not a one-tile chimney". At TS=11 the body is under 1 tile wide, so >=2 is the relation and 3 is a margin. Rewrite candidate: yes, derive from body width in tiles. Commit c1c77a2. |
| 167 | AHardImpactOpensOutRatherThanBurrowing | KEEP-DOCUMENTED | - | no | `Assert.True(hole.Width > hole.Depth …)` | Code+commit only: commit c1c77a2 "Widen impact craters: lateral coupling bias", plus the LateralBias comment. Single velocity (2400). Weak keep. |
| 180 | SofterMaterialCratersMoreEasily | KEEP-INVARIANT | - | no | `Assert.True(sand.Broken > stone.Broken …)` | Material strength must reach the crater; sand < stone MaxHP (configs/material_strengths.json:22-24). Relational. |
| 194 | AGentleLandingBarelyMarksTheGround | KEEP-DOCUMENTED | - | no | `Assert.True(hole.Broken == 0, "a 300px/s landing on Stone broke …")` | BL:30 item 1.9 "Normal movement should never break blocks". MIX: 300 px/s is a hand-picked "gentle" speed. |
| 210 | AChippedCellStillBreaksUnderAHardImpact (Theory x2) | KEEP-REGRESSION | - | no | `Assert.True(map.GetCellState(15, 15) != TileState.Solid …)` | Commit ca6f45b "judge yield on the offered load, before the HP cap". The comment states the bug: "a cell chipped below YieldFraction … could never yield again". |
| 226 | AChippedCellIgnoresASubYieldTap | KEEP-INVARIANT | - | no | `Assert.Equal(before, map.Damage.Get(15, 15))` | A 0.01-energy tap does nothing; negative control for line 210. |

#### MTile.Tests/Sim/KoAndHudFeedbackTests.cs — class KoAndHudCombatFeedbackTests — 10 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 33 | HudHealthBar_HoldsGhostChunkThenDrainsSmoothly | KEEP-DOCUMENTED | - | no | `Assert.Equal(1.0f, midHold.GhostFrac, 3)`; `draining.GhostFrac < 1.0f && > 0.7f` | TD:95 "delayed HUD damage-chunk bar & hit shake (HudHealthBarTracker)"; Plans/GAMEPLAY_VISUAL_POLISH.md:251 "Keep damage ghost, shake, heal and respawn behavior". MIX: 10-frame and 22-frame probes assume HoldSeconds 0.22 and the drain rate (Drawing/HudRenderer.cs:31-33). Render-only. |
| 90 | HudHealthBar_ShakeScalesWithDamageChunkSize | SUSPECT-PINNED-NUMBER | medium | no | `Assert.True(pokeMag > 0.2f && pokeMag < 1.6f …)`; `heavyMag > pokeMag * 2.0f` | "Scales with damage" is documented (TD:95). The 0.2–1.6 px band and the 2x factor are feel numbers that mirror MinShakePx 0.8 / MaxShakePx 3.2 (HudRenderer.cs:37-38). Rewrite candidate: yes. Assert heavy > poke and read the consts. |
| 115 | HudHealthBar_HealAndRespawnSnapGhostUpCleanly | KEEP-INVARIANT | - | no | `Assert.Equal(1f, respawned.GhostFrac, 3)` | The ghost never sits below live HP after a heal. Also GAMEPLAY_VISUAL_POLISH.md:251 "heal and respawn behavior". |
| 139 | HudHealthBar_TracksMultiplePlayersIndependently_AndPrunesUnseen | KEEP-INVARIANT | - | no | `Assert.Equal(0f, v1.FlashAlpha, 3)`; `Assert.Equal(1, tracker.Count)` | Per-player independence and no leaked state. |
| 172 | PlayerKo_FiresPreRespawnDeathPosition_AndKeepsRespawnImmediate | KEEP-DOCUMENTED | - | no | `Vector2.Distance(koEvents[0].Pos, deathSpot) < 1f`; `Assert.Equal(1, sim.PlayerDeaths)` | TD:96 "KO punctuation (PresentationKind.PlayerKo …)". Respawn stays on the death frame (sim invariant). |
| 204 | SecondaryPlayerKo_FiresWithIndexOneAndPreRespawnDeathSpot | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, koEvents[0].PlayerIndex)`; `Distance(p2.Body.Position, p2Start) < 3 * Chunk.TileSize` | Same doc as line 172. It passes only because duel_plain's P2 comes from config (`SpawnSecondPlayer = true`); see TutorialDuelTests:42 for the stage-added case, which fails. |
| 226 | LethalHitboxKo_FiresOnPlayerKoAtImpactPositionBeforeRespawn | KEEP-DOCUMENTED | - | no | `Distance(koEvents[0].Pos, fightSpot) < 2f`; `p2.Combat.LastHitDir.X > 0.5f` | TD:96. LastHitDir must survive for the KO burst direction (code comment). |
| 256 | PlayerKo_PresentationEventLogDedupesAcrossRollbackReplay | KEEP-INVARIANT | - | no | `Assert.Equal(liveChecksum, sim.Checksum())`; `Assert.Empty(log.Pending)` | Rollback determinism plus presentation dedupe. |
| 290 | KoSlowMo_HoldsNearFreezeThenRampsSmoothlyBackToOne | KEEP-DOCUMENTED | - | no | `Assert.Equal(KoSlowMoController.FreezeScale, slowMo.TimeScale, 4)`; `mid2 > mid1 && mid2 < 1f` | TD:96 KoSlowMoController. Reads FreezeScale. MIX: the elapsed literals (10f, +0.10, +0.15, +0.30) assume HoldSeconds 0.2 and RampSeconds 0.35 (Presentation/PresentationEvents.cs:139-141). |
| 352 | GameAudio_PlayerKo_FiresDeepLayeredImpact | SUSPECT-SNAPSHOT | medium | no | `Assert.Contains(backend.Started, v => v.Kind == SoundKind.CrushDamage && v.InitialPitch <= -0.25f)`; `… SoundKind.ChargedBlast` | A golden copy of the switch case at Audio/GameAudio.cs:183-190 (CrushDamage pitch -0.30 plus ChargedBlast). It breaks on any re-sound and proves only that the code says what it says. No doc names these layers. |

#### MTile.Tests/Sim/PlayerImpactByVelocityTests.cs — class PlayerImpactByVelocityTests — 12 methods

The header "Spec" (single jump: nothing; double: bounce stone/dirt, break sand; terminal: bounce stone, break dirt/sand) lives only in the test comment. BL §5 (:179, :195, :271) treats it as the retune target. The drop heights 55/110/600 px are derived in the header from stale MovementConfig values; descent gravity is now 0.7× (BL:195). The bounce bar `vy < -60f` is a test-local number.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 136 | SingleJump_OntoStone_NoBounceNoBreak | KEEP-DOCUMENTED | - | no | `Assert.False(r.BrokeAnyCell, "single jump should not break stone")` | BL:30 item 1.9 "Normal movement should never break blocks". MIX: 55 px height and the -60 bounce bar are pinned. |
| 145 | SingleJump_OntoDirt_NoBounceNoBreak | KEEP-DOCUMENTED | - | no | `Assert.False(r.BrokeAnyCell, "single jump should not break dirt")` | Same as line 136. |
| 154 | SingleJump_OntoSand_NoBounceNoBreak | KEEP-DOCUMENTED | - | no | `Assert.False(r.BrokeAnyCell, "single jump should not break sand")` | Same as line 136. |
| 165 | DoubleJump_OntoStone_BouncesNoBreak | SUSPECT-PINNED-NUMBER | medium | no §5 | `Assert.True(r.Bounced, "double jump should bounce off stone")` | Whether a 110 px fall bounces depends on the pair BounceImpulseThreshold 300 (configs/impact_profiles.json) vs impact speed, and on the 0.7 fall gravity. BL:195 lists it as "left red on purpose" after the gravity change, so it flips with tuning. Green today. Rewrite candidate: yes. Derive the drop speed from BounceImpulseThreshold and assert a bounce just above it. |
| 174 | DoubleJump_OntoDirt_BouncesNoBreak | SUSPECT-PINNED-NUMBER | medium | no §5 | `Assert.True(r.Bounced, "double jump should bounce off dirt")` | Same as line 165 (BL:195). |
| 185 | DoubleJump_OntoSand_BreaksSand | SUSPECT-PINNED-NUMBER | low | skip §5 | `Assert.True(r.BrokeAnyCell, "double jump should break sand")` | Flag only (Skip, BL:179). The header spec contradicts BL item 1.9 "normal movement should never break blocks": a double-jump landing is normal movement. |
| 195 | Terminal_OntoStone_BouncesNoBreak | KEEP-DOCUMENTED | - | no §5 | `Assert.False(r.BrokeAnyCell, "terminal velocity should not break stone")` | BL:271 calls stone breaking here "real over-breaking", and BL:195 records it went green. MIX: 600 px height pinned. |
| 204 | Terminal_OntoDirt_BreaksDirt | KEEP-DOCUMENTED | - | skip §5 | `Assert.True(r.BrokeAnyCell, "terminal velocity should break dirt")` | Flag only. Header spec plus BL:179 "re-enable when impact_profiles.json is retuned" (the retune target). Weak. |
| 212 | Terminal_OntoSand_BreaksSand | KEEP-DOCUMENTED | - | skip §5 | `Assert.True(r.BrokeAnyCell, "terminal velocity should break sand")` | Flag only. Same as line 204. |
| 245 | HighDrop_OntoSandStack_BreaksMultipleLayers_NoPlayerDamage | SUSPECT-PINNED-NUMBER | medium | red §5 | `Assert.True(sandBroken >= 3, …)` (fails: "got 0"); `Assert.Equal(startHealth, healthThroughSand)` | The sound rule (OV:153: per-hit Δv capped by what the tile face absorbs, so ploughing sand is free) is mixed with ">= 3 layers from 800 px", and the comments carry stale numbers (16 px tile, "Mass=2.5", "cap ≈ 290 px/s", "16.46 px wide"). BL:195 records it left red after the descent-gravity change. Red because 0 sand broke at ~980 px/s; output finalY=172 (pillar top 220), so the body stops about 36 px above the pillar without breaking anything. That could be a pinned number that moved, or the same no-break behaviour as the Skip rows. Rewrite candidate: yes. Assert healthThroughSand == start whenever sandBroken > 0, and derive the height from the break threshold. |
| 352 | Crush_BreakingMaterialCushionsTheHit | KEEP-DOCUMENTED | - | no | `Assert.True(stone < hardened …)`; `Assert.True(sand < stone …)` | OV:153 "cells that break cushion the crush Δv"; commit 91459a3. Relational. |
| 366 | Crush_TwentyTileDropHurts_DoubleJumpHeightDoesNot | KEEP-DOCUMENTED | - | no | `Assert.True(twenty > 0f …)`; `Assert.Equal(0f, ten)` | Commit 91459a3 "20-tile falls now bite … double-jump height stays free"; TD:190 "fall-damage calibration"; TD:488 "20-tile landing 0.1 HP"; OV:224. MIX: the 20 and 10 tile counts are the calibration points. |

#### MTile.Tests/Sim/RunningOverUnderImpactTests.cs — class RunningOverUnderImpactTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 169 | RunningOver_StoneStep_DoesNotBreakAnyStone | KEEP-DOCUMENTED | - | no | `Assert.Empty(r.Broken)` (+ `Assert.True(r.VisitedParkour …)`) | BL:30 item 1.9 cites this file as DONE. The VisitedParkour fixture check couples it to the ParkourState name. |
| 179 | RunningOver_DirtStep_DoesNotBreakAnyDirt | KEEP-DOCUMENTED | - | no | `Assert.Empty(r.Broken)` | BL:30 item 1.9. |
| 191 | RunningOver_SandStep_InvestigationOnly | SUSPECT-VACUOUS | medium | no | `Assert.True(r.VisitedParkour, "… (fixture sanity)")`; break count only logged | Asserts nothing about impact. The only assert is a fixture check already made by lines 169/179, and the comment says "never asserts". |
| 203 | RunningUnder_StoneProtrusion_DoesNotBreakStone | SUSPECT-STALE | medium | no | `Assert.Empty(r.Broken)` | The spawn `new Vector2(12f, 52f)` is old 16 px geometry ("Floor at row 4 (top y=64)"); commit 59ddb62 converted the vault start but not this one. At TS=11 the floor top is 44, so center y 52 starts the body inside the floor row, and the 2-row corridor is 22 px for a 24 px body. The duck-under probably never happens as described. The claim (BL 1.9) is good. Rewrite candidate: yes. Derive from TS and widen the corridor. |
| 215 | RunningUnder_DirtProtrusion_DoesNotBreakDirt | SUSPECT-STALE | medium | no | `Assert.Empty(r.Broken)` | Same as line 203. |
| 224 | RunningUnder_SandProtrusion_InvestigationOnly | SUSPECT-VACUOUS | high | no | `_out.WriteLine($"Sand under: {r.Broken.Count} cells broke. (informational; no assert)")` | No assertion at all. |

#### MTile.Tests/Sim/SandImpactDamageTests.cs — class SandImpactDamageTests — 6 methods

The whole file is on the 16 px grid: `FloorTopY = FloorRow * 16f`, `spawnX = 10 * 16f + 8f`, `wc.X / 16f`. Chunk.TileSize is 11. The platform's rows 20–24 span y 220–275, yet the file believes the floor top is at 320, and "column 10" (x 168) is actually column 15. Five of the six methods assert nothing.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 100 | SandPlatform_PlayerDropStraightDown_ReportBreaks | SUSPECT-VACUOUS | high | no | `Report("sand drop straight down", broke, residual)` | No assertion; diagnostic logging only. Stale 16 px geometry. |
| 118 | StoneCenter_SandSides_PlayerLandsOnStone_SandCellsTakeDamage | SUSPECT-STALE | high | skip §5 | `Assert.True(leaked.Count == 0, "sand columns adjacent … took damage …")` | Flag only (Skip, BL:179). At TS=11, spawnX 168 is column 15, five columns from the sand at 9/11, so un-skipped it would pass vacuously. The skip reason itself says "the R=12 body … genuinely contact[s] the neighboring sand columns". |
| 148 | WalkingOnSand_NoBreaksAlongTheWay | SUSPECT-VACUOUS | high | no | `Assert.True(broke.Count == 0, "walking shouldn't break any sand tile …")` | The setup dodges the scenario: spawn y = 320 − 8 = 312, below the platform's bottom (275), so the player falls through empty space and never touches sand. It cannot fail. The claim is legitimate (BL item 1.9). Rewrite candidate: yes, using Chunk.TileSize. |
| 169 | SingleSandCellInStoneField_PlayerDropOnIt_ReportBreaks | SUSPECT-VACUOUS | high | no | `Report("single sand at (10,20), drop centered", …)` | No assertion ("Diagnostic / observational only"). It also lands on column 15, not the sand cell. |
| 195 | SandPlatform_PlayerDropHeightSweep_ReportBreaks (Theory x8) | SUSPECT-VACUOUS | high | no | `Report($"h={dropHeight}", broke, residual)` | No assertion. The comment says "6 sec @ 30fps" (stale step). The 20, 40 and 80 px rows spawn at y 300/280/240, so the first two start below the floor and the third inside it (220–275). |
| 218 | StoneCenter_SandSides_HeightSweep_ReportLeaks (Theory x6) | SUSPECT-VACUOUS | high | no | `if (leaked.Count > 0) _out.WriteLine("  !! LEAKED …")` | It logs leaks and never asserts. Stale geometry as in line 118. |

#### MTile.Tests/Sim/TutorialDuelTests.cs — class TutorialDuelTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 26 | StageBuildsADuelAndSteps (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.True(stage.Versus)`; `Assert.True(stage.BotAttackCooldownScale > 1f)`; `Assert.Single(sim.SecondaryPlayers)` | TP:130-135 §7 (Versus, BotOpponent, cooldown scale). |
| 42 | StageAddedSecondPlayerRespawnsAtItsSpawn | KEEP-INVARIANT | - | red | `Distance(p2.Body.Position, stage.SecondSpawn.Value) < 2f * Chunk.TileSize` (fails: "P2 respawned at {X:0 Y:-10.7}, expected near {X:1237.5 Y:464}") | A player respawns at its stage's declared spawn. **Real bug:** Simulation.cs:557 sets `_secondSpawn` only inside `if (config.SpawnSecondPlayer && !stage.Solo)`. A P2 added by the stage's Populate (TutorialSurfaceStage.cs:59; also ToyDummy, WallDummy, GroupDShow, PlantShow) keeps `_secondSpawn = (0,0)`, and Simulation.cs:781 respawns it at the world origin. |
| 74 | ScaleOneIsBitIdenticalToStock | KEEP-INVARIANT | - | no | `InputCompare.Equal(stock.Inputs[f], one.Inputs[f])` | Scale 1 must be a no-op; determinism. |
| 86 | ScaleAboveOneStartsFewerAttacks | KEEP-DOCUMENTED | - | red | `Assert.True(slowed.AttackStarts < stock.AttackStarts)` (stock 8, slowed 12) | TP:133-135 "stretches the cooldown on its attack maneuvers only". One seed and one 1200-frame bout against a standing P1, so the outcome is chaotic, but the slowed bot attacking 50% MORE is worth triage. The pacing may not throttle attack starts (e.g. it counts the gap from the finish while non-attack maneuvers re-open it), or the stretched gaps may let the bot reach better attack positions. Probably a real regression or a measurement-design flaw, not harness rot. |
| 96 | PacingOnlyStretchesAttacks | KEEP-DOCUMENTED | - | no | `Assert.Equal(20, p.CooldownOnFinish(20, isAttack: false))`; `Assert.False(p.Blocks(isAttack: false))` | TP:134 "leaving movement, spacing and defence at full strength". Pure-function contract. |

#### MTile.Tests/Sim/TutorialDummyTests.cs — class TutorialDummyTests — 10 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 42 | ComboDummy_DiesOnThirdChainedHit | KEEP-DOCUMENTED | - | no | `Assert.True(d.Defeated)`; `Assert.False(d.IsDead, "… stay in the sim as a husk")` | TP:96 Combo dummy "Dies on the third chained hit. Signal source once dead". WindowSeconds is derived from FrameData (TutorialComboDummy.cs:40). |
| 57 | ComboDummy_HealsToFull_AfterAGap | KEEP-DOCUMENTED | - | no | `Assert.Equal(TutorialComboDummy.Pips, d.PipsLeft)`; `Assert.False(d.Defeated)` | TP:96 "heals to full at once" if the gap exceeds the window. Reads WindowSeconds. |
| 75 | ComboDummy_DefeatedPublishesNoHurtbox_AndStaysPut | KEEP-DOCUMENTED | - | no | `Assert.Empty(world.All)`; `Assert.Equal(new Vector2(100, 100), d.Body.Position)` | Code-only detail (the husk is unhittable and rooted); TP:96 "Signal source once dead". Weak. |
| 91 | ShieldDummy_IgnoresPlainHits_AndEchoesImpulse_DefeatedByStun | KEEP-DOCUMENTED | - | no | `Assert.False(d.Defeated)`; `Assert.True(d.Defeated)` after `Hit(stun: 0.6f)` | TP:97 "Ignores every hit except one that stuns (`Hitbox.StunSeconds > 0`)". The impulse echo is code-only. |
| 109 | RegrowPod_ActiveOnlyWhilePopped_AndRegrows | KEEP-DOCUMENTED | - | no | `Assert.True(p.SignalActive)`; `Assert.False(p.SignalActive)` after regrow | TP:100 Regrow pod. The regrow delay is a test argument, not tuning. |
| 125 | RegrowPods_OnOneChannel_FireOnlyWhileBothPopped | KEEP-DOCUMENTED | - | no | `Assert.True(TutorialSignals.Active(sim, 7))`; `Assert.False(TutorialSignals.Active(sim, 7))` | TP:100 "fires only when all are popped at the same time"; TP:68-70 §3. |
| 151 | BouncePod_NeverDies_AndTakesRepeatedHits | KEEP-DOCUMENTED | - | no | `Assert.False(p.IsDead)`; `Assert.NotEqual(Vector2.Zero, r)` | TP:99 "Rooted pogo target. Never dies." |
| 169 | ThrowDummy_ReturnsHome_WhenFarBelow_AndNeverDies | KEEP-DOCUMENTED | - | no | `Assert.Equal(home, d.Body.Position)` | TP:98 "Returns to its home if it falls out of the room". 5000 px is far past any FallDistance. |
| 183 | ThrowDummy_IsAValidGrabVictim_ThroughTheGrabFieldPath | KEEP-DOCUMENTED | - | no | `Assert.True(d.Body.AppliedForce.X > 0f, "the grab field must pull the dummy toward its focus")` | TP:98 "the player can grab and throw". Relational. |
| 209 | EveryKind_SurvivesSnapshotAndRehydrate | KEEP-INVARIANT | - | no | `Assert.Equal(1, combo2.PipsLeft)`; `Assert.True(pod2.IsPopped)` | Snapshot and rehydrate round trip (TP:79 "snapshot-safe"). |

#### MTile.Tests/Sim/TutorialGateTests.cs — class TutorialGateTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 87 | Door_SolidUntilChannelFires_ThenClearsAndStaysClear | KEEP-DOCUMENTED | - | no | `Assert.True(DoorCellsEmpty(sim), "an opened door stays open")`; `Assert.Equal(0f, …Damage.Get(DoorX, DoorY))` | TP:86 Door "latches open. Unbreakable while shut"; TP:71 latch. |
| 114 | TwoCrystals_OnOneChannel_NeedBoth | KEEP-DOCUMENTED | - | no | `Assert.True(DoorCellsSolid(sim), "one of two crystals lit: door stays shut")` | TP:69-70 "several crystals on one channel mean 'all of them'". |
| 138 | FilteredCrystal_IgnoresHitsBelowItsFilter | KEEP-DOCUMENTED | - | no | `Assert.False(dmg.Lit)` then `Assert.True(dmg.Lit)`; `Assert.Equal(Vector2.Zero, c.Body.Velocity)` | TP:87 Crystal filters (min body damage, must stun, must launch). The 0.6 filter and 0.3/0.7 hits are test-local. The clank flash is code-only. |
| 182 | Plate_FiresWhileABlockSitsOnIt_AndStopsWhenCleared | KEEP-DOCUMENTED | - | no | `Assert.False(plate.Pressed, "a plate is momentary")`; `Assert.True(DoorCellsEmpty(sim))` | TP:88 Plate "Momentary"; TP:71 consumers latch. |
| 206 | Plate_FiresUnderAStandingPlayer | KEEP-DOCUMENTED | - | no | `Assert.True(under.Pressed)`; `Assert.False(away.Pressed)` | TP:88 "or a body rests on it". |
| 220 | Checkpoint_MovesTheRespawnPoint_Once | KEEP-DOCUMENTED | - | no | `Assert.Equal(home, sim.RespawnPoint)` | TP:89 Checkpoint. The name says "Once", but re-entry is not exercised. |
| 237 | Exit_RaisesStageExitOnce | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, fired)` | TP:90 Exit raises `Simulation.OnStageExit`; "once" over 60 frames inside the region. |
| 252 | SnapshotRestore_MidOpen_ReproducesChecksum | KEEP-INVARIANT | - | no | `Assert.Equal(trace, Trace(sim, 60))` (in place and after rehydrate) | Rollback determinism. |

#### MTile.Tests/Sim/TutorialStageTests.cs — class TutorialStageTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 47 | Registered_SinglePlayer_LeadsToTheSurface | KEEP-DOCUMENTED | - | no | `Assert.Equal("tutorial_surface", s.NextStage)` | TP:8-9 §1 (stage `tutorial` → `tutorial_surface`). |
| 58 | Steps_WithNeutralInput_WithoutThrowing | KEEP-DOCUMENTED | - | no | `Assert.True(g.Player.IsAlive)` | TP:147 smoke test "the stage loads and steps". NewSim rebuilds the Stage and drops `Solo`/`AmbientLight` (TutorialStage.cs:87-88), a slight detour from the registered boot path that does not matter under the default GameConfig. |
| 66 | DoorsAreShut_AfterTheFirstFrames | KEEP-DOCUMENTED | - | no | `Assert.True(doors.Count >= 8 …)`; `Assert.Equal(TileType.Hardened, …)` | TP:86 doors are shut and unbreakable; TP:10 Hardened. MIX: the `>= 8` door count is a level-layout pin. |
| 83 | GateWiring_HasNoOrphans | KEEP-INVARIANT | - | no | `foreach (int ch in doorChannels) Assert.Contains(ch, sourceChannels)` | Wiring integrity (TP §3). |
| 96 | PropsAndMarkers_SitInOpenSpace | KEEP-INVARIANT | - | no | `Assert.True(bad.Count == 0, …)` | No prop or marker sits buried. |
| 141 | PlayerSpawn_IsInOpenSpace_OverFloor | KEEP-INVARIANT | - | no | `Assert.False(Solid(g, x, y))`; `Distance(… PlayerSpawn) < 3f * T` | Checks the real registered spawn, the opposite of the Gauntlet dodge the pilot found. |
| 153 | SnapshotRestore_ReproducesChecksum | KEEP-INVARIANT | - | no | `Assert.Equal(trace, Trace(g, 90))` | Rollback determinism (TP:147). |

#### MTile.Tests/Sim/TutorialTrapTests.cs — class TutorialTrapTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 61 | DartTrap_FiresOnItsPeriod | KEEP-DOCUMENTED | - | no | `Assert.InRange(spawned, 5, 7)` | TP:106 "fires … on a fixed rhythm". The count is derived from the test's own period and phase args, not tuning. `lastId` is unused. |
| 79 | Dart_UnguardedHurts_GuardedBarelyAndNoHitstun | KEEP-DOCUMENTED | - | no | `Assert.True(heldDmg < openDmg * 0.5f …)`; `Assert.False(heldStun …)` | TP:106 "a held guard blocks it"; OV:220 held guard: chip and no hitstun for ≤ 0.5 body damage. |
| 98 | Grapeshot_HurtsInTheOpen_EvenWhileGuarding | KEEP-DOCUMENTED | - | no | `Assert.True(heldDmg > TutorialDart.BodyDamage * 0.5f)` | TP:107 "pellets that break guard". Relational to the dart. |
| 116 | Grapeshot_OneVolleyIsOneHitNotOnePerPellet | KEEP-INVARIANT | - | no | `Assert.InRange(dmg, 0.01f, TutorialPellet.BodyDamage * 1.5f)` | One effect applied once (shared HitId, TutorialPellet.cs:18). Reads BodyDamage. |
| 127 | Grapeshot_BlockIsFullCover_AndSurvives | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, sim.Player.Combat.DamageTaken)`; wall `IsSolidAt` | TP:107 "stopped by any solid tile". "Survives" (pellets don't chip stone) is code-only. The comment muddle "Wall at column 60 -> world x 220? No" is harmless. |
| 144 | DartAndVolleyInFlight_RollBackToTheSameChecksum | KEEP-INVARIANT | - | no | `Assert.Equal(a, b)` | Rollback determinism. |

#### MTile.Tests/TutorialMarkerTests.cs — class TutorialMarkerTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 11 | Tokens_SplitIntoTextAndIconRuns | KEEP-DOCUMENTED | - | no | `Assert.Equal(new[] { GlyphKind.Text, GlyphKind.LmbHold, … })` | TP:123 "`{lmb_hold}` and `{shift}` are drawn as icons". |
| 22 | UnknownToken_FallsBackToLiteralText | KEEP-INVARIANT | - | no | `Assert.Equal("a {bogus} b", run.Label)` | Pure-function API contract. |
| 31 | Newline_SplitsLines | KEEP-INVARIANT | - | no | `Assert.Equal(2, lines.Count)` | Pure-function API contract. |
| 43 | EveryDocumentedTokenParses (Theory x16) | KEEP-DOCUMENTED | - | no | `Assert.True(InputGlyphs.TryToken(tok, out _))` | TP:123 tokens. The token list mirrors the InputGlyphs vocabulary. |
| 55 | GesturePath_IsNonEmptyAndHeldLongerThanAClick (Theory x6) | KEEP-DOCUMENTED | - | no | `Assert.True(e - s > InputParser.ClickMaxHoldSeconds)` | TP:126-127 "Path lengths come from InputParser's thresholds so that copying the diagram produces the gesture". Reads the parser const. |
| 68 | Swipes_MeetTheStabThreshold (Theory x3) | KEEP-DOCUMENTED | - | no | `(pts[^1] - pts[0]).Length() >= InputParser.StabSwipeThreshold` | TP:126-127. Reads the const. |
| 75 | Circle_SweepsPastThresholdOutsideMinRadius | KEEP-DOCUMENTED | - | no | `MathF.Abs(cum) >= InputParser.CircleAngleThreshold` | TP:126-127. Re-implements the parser's accumulation; it would drift if the parser's rule changed. |
| 94 | Drags_TravelAwayFromThePress (Theory x2) | KEEP-DOCUMENTED | - | no | `>= InputParser.StabSwipeThreshold`; `Assert.Equal(g == TutorialGesture.HoldDragRelease, path.RightButton)` | TP:126-127; the gesture → button mapping is the enum comment (Presentation/TutorialMarker.cs:27-28). |

#### Batch notes

**Counts:** 86 methods. KEEP-INVARIANT 18, KEEP-DOCUMENTED 49, KEEP-REGRESSION 1, SUSPECT-PINNED-NUMBER 7, SUSPECT-SNAPSHOT 1, SUSPECT-ASSUMED-DESIGN 0, SUSPECT-VACUOUS 7, SUSPECT-STALE 3.

**Patterns**
- **SandImpactDamageTests is wholly stale and almost wholly vacuous.** It hard-codes 16 px everywhere (`FloorRow * 16f`, `10 * 16f + 8f`, `wc.X / 16f`). Commit 59ddb62 (the 11 px triage) never touched it. Five of six methods assert nothing. The one real assertion (`WalkingOnSand`) spawns the player under the platform, so it can never fail. The skipped `StoneCenter_SandSides…` would pass vacuously if un-skipped, because the drop lands five columns from the sand. Every method here is a delete-or-rewrite candidate. The live claim in the file ("walking/landing never breaks blocks", BL item 1.9) is already covered by RunningOverUnderImpactTests and the single-jump rows of PlayerImpactByVelocityTests.
- **RunningOverUnderImpactTests:** the vault half was converted to TS=11, but the duck-under half still spawns at `(12f, 52f)`, the old 16 px value. Both "InvestigationOnly" methods are assert-free or fixture-only.
- **The PlayerImpactByVelocity spec lives in a test header.** The single, double and terminal heights are px constants derived from an old MovementConfig (JumpVelocity −100, no FallGravityScale). BL:195 shows the double-jump bounce rows flipping red and green with the 0.7 descent-gravity change. Reading the drop height from the bounce or break thresholds would turn these into keepers.
- **The HUD and KO tests are render-only feel code.** Per the user's memory rule (don't pin feel numbers), the shake band and the KO audio-layer golden are the weakest rows. The tracker shape tests are fine.
- **The tutorial suite is clean.** Every rule traces to Plans/TUTORIAL_PLAN.md §3–§7. The headers say "Rules only — no tuning numbers", and the tests mostly read consts (WindowSeconds, BodyDamage, InputParser thresholds).

**Real bugs and emergent behaviour that tests expose (route to the bug sweep)**
1. **A stage-added second player respawns at the world origin.** Simulation.cs:557 assigns `_secondSpawn` only inside `if (config.SpawnSecondPlayer && !stage.Solo)`. A stage whose Populate calls `AddSecondaryPlayer` leaves it at `(0,0)`: TutorialSurfaceStage.cs:59, ToyDummyStage.cs:41, WallDummyStage.cs:40, GroupDShowStage.cs:104, PlantShowStage.cs:150. When that P2 dies, Simulation.cs:781 respawns it via `FindSafeRespawn(_secondSpawn)`, i.e. near (0, −10.7). This affects the tutorial duel's bot after every KO. Test: TutorialDuelTests:42 (red).
2. **Tutorial bot attack pacing does not reduce attacks.** With scale > 1 the bot started 12 attacks against stock's 8 in a 1200-frame bout (TutorialDuelTests:86, red). Either AttackPacing fails to throttle attack starts in practice (for example, non-attack maneuvers finishing let attacks restart), or one bout is too chaotic to measure. Needs a multi-seed check before trusting either answer.
3. **A ~980 px/s landing on a sand pillar breaks no sand.** HighDrop (red) reports `sandBroken=0`, `finalY=172.2`. The pillar top is at 220, so the body comes to rest about 36 px above it, which suggests the landing catch stops the fall without the impact ever reaching the sand. The three Skip rows (terminal onto dirt/sand, double jump onto sand) point the same way: player falls barely break terrain any more. If craters are wanted from falls, ImpactCraterTests shows the spring field works (2400 px/s bare body), so the gap is upstream in the player path (catch servo or hover), not in ImpactSpringField.
4. **`TileImpactAccumulator` is dead.** World/MAP.md:78 confirms it. The SandImpact header comments ("impact accumulator persists … 0.23s half-life") describe machinery that no longer feeds anything; c08c0d5 removed `Impact.Tick` from these tests.

**Doc contradictions**
- BL:30 item 1.9 ("Normal movement should never break blocks") contradicts the PlayerImpactByVelocity header spec ("double jump … break Sand") and RunningOverUnder's "Sand [under]: may break (allowed by the user)". The skipped `DoubleJump_OntoSand_BreaksSand` encodes the contradicting side.
- OV:444 says "7 are Skipped … 4 pending an impact-break retune". This batch alone has 4 such skips (3 in PlayerImpactByVelocity, 1 in SandImpact), and BL:186 adds DiveDrill, so the count is stale or ambiguous.
- Stale comment numbers in tests that still compile: "16px tiles" (ImpactCraterTests:16), "16.46 px wide … Mass=2.5 … cap ≈ 290 px/s" (PlayerImpactByVelocity:221-243; impact_profiles.json says player Mass 5.5), "6 sec @ 30fps" (SandImpact:200).

**Helpers a deletion would orphan**
- SandImpactDamageTests: `WidePlatform(Func<…>)`, `DropAndCollect`, `Report` and the `BrokenCell` record are file-private. Deleting all six methods removes the file cleanly.
- RunningOverUnderImpactTests: `DuckTerrain` serves only the three RunningUnder methods; `RunRightward` and `VaultTerrain` are shared with the keepers.
- PlayerImpactByVelocityTests: `RunDrop`, `WidePlatform` and `LogResult` serve all spec rows, and `CrushHpAt`/`RunAndMeasureHpLoss` serve only the two Crush keepers.
- KoAndHud: the `RecordingVoice`/`RecordingAudioBackend` nested classes serve only `GameAudio_PlayerKo_FiresDeepLayeredImpact`.


### Batch E1 — Block* tests (terrain building, clods, throw, TNT, ownership)

Classifier: E1. Read-only. Red/skip from `.sweepscratch/red.txt` / `skipped.txt`: only 2 of 105 methods are red, none skipped, none named in BACKLOG §5.

Doc shorthand: OVR = CODEBASE_OVERVIEW.md; WMAP = World/MAP.md; AMAP = Character/Action/MAP.md; BTP = Plans/BLOCK_THROW_PLAN.md; BOS = Plans/BLOCK_OWNERSHIP_SPIKES.md; TD = todo_done.txt; TODO-0d31a44 = the todo.txt text added in commit 0d31a44 (the TNT, clod, sprout-order and arc-streak asks, since archived to TD); GVP = Plans/GAMEPLAY_VISUAL_POLISH.md.

**STALE check.** I grepped for removed machinery: `BlockBurstAction`, `EruptionPlanner`, `MassBallPlanner`, `BlockReadyAction`, `BlockEruptionAction`, `EruptionMode`. None of the 13 files drives any of them. `BlockEruptionTests` drives the live `BlockPaintAction`. The `BurstAction` in the TNT file is the live LMB-charge → RMB burst (AMAP:40), not the removed `BlockBurstAction`. Every test runs at 1/60, and grid geometry is derived from `Chunk.TileSize` everywhere.

The real staleness is different. **`GrabAutoThrowOnBreakout` is `true` in both the code default (MovementConfig.cs:523) and configs/movement_config.json:126**, so the held-clod carry phase is never reached in the live game: the tracking ball, held rest orbit, swipe-release hand-off, post-release chase and T5 contest are all unreachable. That phase is BTP's T4/T5 design, which OVR:320 still describes as live. Tests whose claim exists only on that path are marked SUSPECT-STALE (low). The design is written down, so these are the owner's call: retire the carry path, or keep it as an A/B option like the legacy drag-rip.

#### MTile.Tests/BlockEruptionTests.cs — class BlockEruptionTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 29 | ChargeUnderground_SweepUp_StaysOnePaintAction | KEEP-DOCUMENTED | - | no | `Assert.Equal("BlockPaintAction", player.CurrentActionName)` across charge→sweep; `Assert.False(player.CurrentAction is BlockPaintAction)` after release | OVR:317 "Eruption is now a release-time upgrade of the paint stroke, not a separate action". The harness is old (drives `player.Update` + `PhysicsWorld.StepSwept` directly, with an empirical `floorTopY - 19f` rest), but the claim stands. Not stale: no removed class is touched |

#### MTile.Tests/Presentation/BlockBuildBrushAndTurfTests.cs — class BlockBuildBrushAndTurfTests — 6 methods

Four of these are art-asset and grass tests that only share a file with the build brush. Because the class name contains "Block", they run in the `terrain` group.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 161 | RabbitHeadPng_Preserves250x336CanvasAndHasZeroIsolatedMarginSpecks | KEEP-DOCUMENTED | - | no | `Assert.Equal(250, head.Width); Assert.Equal(336, head.Height); Assert.Single(comps)` | GVP §6A.1 "Preserve the 250×336 canvas, registration". MIX: `count > 22000`, the bbox bands `InRange(maxX,175,190)` and the offsets `480/34` snapshot today's art and break on any repaint |
| 189 | ScarfAndBadgerCutouts_PreserveExactCanvasDimensionsAndCoolerFarLimbs | SUSPECT-SNAPSHOT | low | no | `Assert.Equal(152, scarf.Width); Assert.Equal(169, scarf.Height); … Assert.Equal(274, badgerTorso.Width)` | The canvas sizes are today's files; GVP §6A.2 asks only that the scarf stay visible. MIX: `b > r && r < 200` on `_far` tints is documented (GVP §6A.2 "Keep far limbs slightly darker and cooler") |
| 222 | MossStoneTexture_Preserves512TileableCanvasWithCalmInteriorSeams | SUSPECT-PINNED-NUMBER | medium | no | `Assert.InRange(p50 - p01, 16f, 35f)`; `seamDiff / stone.Height < 6.0` | GVP §6A.4 says "lower the interior contrast"; the 16–35 band is a one-off measurement of the repainted PNG. The tileable-seam half is a fair invariant. Rewrite candidate: no (keep only the seam check) |
| 251 | GrassField_FrontPassThinning_StaysWithin60To70PercentAndPreservesRearAndBiome | KEEP-DOCUMENTED | - | no | `Assert.InRange(keepRatio, 0.60, 0.70); Assert.Equal(GrassField.TuftsPerCell, rearCount); Assert.Equal(1f, TerrainBiome.Forest.TuftDensity)` | GVP §6A.3 "keeping 60–70% of the current front tufts … Preserve the rear layer … avoid thinning every biome". Determinism is checked too |
| 320 | BlockPaintTelegraph_EmitsHollowRingAndOpenCellCorners_NoFilledBoxes | KEEP-DOCUMENTED | - | no | `Assert.NotEqual(TelegraphKind.Box, s.Kind)`; `len < Chunk.TileSize * 0.5f` | GVP §6C.2 "Replace the rectangles with a small hollow marker … short open corners". MIX: `Assert.Equal(16, lines); Assert.Equal(2, ringsAtBall)` pins the draw-list layout |
| 388 | BlockPaintTelegraph_SupportsSpikeModeNegativeCoordsAndChargeThresholdCue | KEEP-DOCUMENTED | - | no | `Assert.Equal((-2, -1), BlockPaintAction.TargetCell(negPos))`; `armedRadius > preRadius` | GVP §6C.3: tell "whether the release threshold has been crossed. Repeat with thorns". `TargetCell` on negative coordinates is an invariant |

#### MTile.Tests/Sim/BlockChargeTests.cs — class BlockChargeTests — 10 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 79 | DoubleClickOnBlock_WithFullMeter_ChargesItAndSpendsTheMeter | KEEP-DOCUMENTED | - | no | `Assert.True(terrain.Charge.IsCharged(TargetGtx, TargetGty)); Assert.True(meterAtEnd < BuildMeters.BlockChargeMin)` | BACKLOG 3.12/3.13 (gesture + double-click window); thresholds read from `BuildMeters` |
| 108 | DoubleClickOnBlock_WithShortMeter_DoesNothing | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, terrain.Charge.Count); Assert.True(meterAtEnd > 0f, …)` | BACKLOG 3.13 gate. The `meterAtEnd > 0` half is now near-vacuous: release empties the meter (4b818db), and the script's final `Forever(Rmb(true))` buried hold recharges it whatever happened |
| 126 | SingleClickAfterALongHold_DoesNotCharge | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, terrain.Charge.Count)` | BACKLOG 3.13 "reject the hold→release→press shape that charging itself produces" |
| 149 | HeldRmbOutOfGround_KeepsChargingInsteadOfPainting | KEEP-DOCUMENTED | - | no | `Assert.True(meterAtEnd > meterOnLeaving); Assert.Equal(before, after)` | BACKLOG 3.13 `PaintLockoutMin` ("stops a banked charge being painted away … applies within a live hold") |
| 179 | HeldRmbOutOfGround_StillPaints_WhenNothingIsBanked | KEEP-DOCUMENTED | - | no | `Assert.True(after > before, "An uncharged hold in open air must still paint.")` | BACKLOG 3.13 (the lockout gates only the charged case); OVR:317 paint |
| 203 | ReleasingTheButton_EmptiesTheMeterAtOnce | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, oneFrameLater); Assert.False(locksPaintAfter)` | BACKLOG 3.13 "RMB up now empties the meter (`BuildMeters.RetireChargeOnRelease`)"; regression for 4b818db |
| 234 | AfterAFullCharge_TheNextStrokePaintsImmediately | KEEP-REGRESSION | - | no | `Assert.True(after > before, "A stroke started right after releasing a full charge must paint.")` | 4b818db: a 3.7 s painter lockout after a full charge; BACKLOG 3.13 |
| 256 | ThePaintStrokeAfterARelease_CannotSpendTheReserve | KEEP-DOCUMENTED | - | no | `Assert.True(reserveAtEnd >= BuildMeters.BlockChargeMin)` | BACKLOG 3.13/3.16 `BankedCharge` and its grace window. The sample at frame 170 assumes `BankedGraceSeconds` = 1.0 s; mild pin |
| 280 | TheReserve_ExpiresAfterItsWindow | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, reserve)` at f260 | BACKLOG 3.13/3.16 (`BankedGraceSeconds` 1.0 s); the f260 margin is generous |
| 299 | Charge_SnapshotsAndClearsOnBreak | KEEP-INVARIANT | - | no | `Assert.True(terrain.Charge.IsCharged(...))` after restore; `Assert.False(...)` after `BreakCell` | snapshot round trip + WMAP:45/69 (`BreakCell` clears Charge) |

#### MTile.Tests/Sim/BlockClodSelfDamageTests.cs — class BlockClodSelfDamageTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 87 | ClodGrab_ThrownStraightUp_ClearsAndFallsBack_DealsSelfDamageAndKnockback | KEEP-DOCUMENTED | - | no | `Assert.False(clod.SelfHarmArmed)` f<5; `Assert.True(p.Health < hpInit)`; `knockbackMag > 40f` | todo.txt:11 "Following the initial throw, clods should hurt self" (built in 6ec7a6f; still listed open in todo.txt) |
| 144 | ClodGrab_SwipedThroughThrower_PassesCleanlyWithoutSelfDamage | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, selfDamage)`; `Assert.True(passedLeft); Assert.True(armedAfterExit)` | todo.txt:11 ("following the initial throw"). Part (a) uses the carry path (autoThrow false) and nearly duplicates BlockThrowTests.ThrownClod_PassesThroughItsOwnThrower; part (b) is the live auto-throw case |
| 231 | ClodGrab_HeldAcrossBodyAndBurstOnAdjacentEnemy_DoesNotHurtHolder | KEEP-DOCUMENTED | - | no | `Assert.False(armedWhileHeld); Assert.Equal(0f, holderDmgCarry); Assert.Equal(holderMax, holderHp)` | todo.txt:11 (only after the throw). Held phase is off by default (autoThrow=true), so this is carry-path-only; (b) overlaps ClodGrabTests.HeldClod_TouchingEnemy (pilot audit:279) |
| 327 | ClodGrab_ArmedBurstOnAdjacentFloorOrWall_HurtsThrower | KEEP-DOCUMENTED | - | no | `Assert.True(p.Health < p.MaxHealth, "armed clod bursting on floor beside thrower should hurt thrower")` | todo.txt:11. Fragile hand geometry (`+13.5f`, `wallX - 7.0f`, comments quote DrawRadius 7.2/5.09 px and the 10 px core) breaks on a `CoreMinHalfSize` or orb-radius retune |
| 406 | ClodGrab_CoopPartner_NotHurtByThrowersArmedClod | KEEP-DOCUMENTED | - | no | `Assert.Equal(p2.MaxHealth, p2.Health); Assert.True(p1.Health < p1.MaxHealth)` | WMAP:77 "`Coop` blocks player-on-player" + todo.txt:11 |
| 473 | ClodGrab_SnapshotRestore_PreservesThrowerIdAndSelfHarmArmed | KEEP-INVARIANT | - | no | `Assert.Equal(liveChecksum, sim.Checksum())` after restoring armed and unarmed snapshots (with rehydrate) | rollback round trip |
| 554 | ClodGrab_EndToEndPeelAutoThrowUp_FallsBackAndHurtsThrower | KEEP-DOCUMENTED | - | no | `Assert.Equal(p.Id, restoredPoint.ThrowerId)`; `Assert.True(p.Health < p.MaxHealth)` | todo.txt:11, end to end through the live auto-throw path, plus a mid-peel snapshot check |

#### MTile.Tests/Sim/BlockClodTerrainTests.cs — class BlockClodTerrainTests — 10 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 34 | ClodThrownIntoGround_LandsNearSurface_DoesNotTunnel | KEEP-REGRESSION | - | no | `Assert.True(burstY < floorTop + 3f * Chunk.TileSize, "clod tunnelled into the floor…")` | TD:43 "Clods passing through terrain: land at the launch grace's end"; TD:17 |
| 94 | ClodBuriedMidFlight_Lands_DoesNotFlyThroughTheMass | KEEP-REGRESSION | - | no | `Assert.True(clod.Detonated, "a clod buried mid-flight should land at once")` | TD:43 "…and whenever terrain later buries their center"; grace read from config |
| 142 | AutoThrownClod_IntoWall_NeverPassesThrough (Theory x4) | KEEP-REGRESSION | - | no | `Assert.True(maxX < wallFarX…); Assert.True(burstX <= wallNearX + 1f…)` | TD:17 "Clods no longer throwable through terrain"; a no-tunnel invariant |
| 179 | PeeledClod_AutoThrownStraightIntoWall_ImpactsNearFace (Theory x3) | KEEP-REGRESSION | - | no | `Assert.True(maxX < wallFarX…); burstX <= wallNearX + 1f` | TD:17, through the live peel→auto-throw path (frame-0 integration) |
| 249 | AutoThrownClod_IntoThinFloor_NeverPassesThroughUnderneath (Theory x4) | KEEP-REGRESSION | - | no | `Assert.True(maxY < floorBottomY…); burstY <= floorTopY + 1f` | TD:17/43; no-tunnel |
| 283 | AutoThrownClod_StraightUpIntoThinCeiling_NeverPassesThrough | KEEP-REGRESSION | - | no | `Assert.True(minY > ceilTopY…); burstY >= ceilBottomY - 1f` | TD:17/43; no-tunnel |
| 323 | AutoThrownClod_PointBlankFromWallCraterIntoBackingWall_ImpactsNearFace | KEEP-REGRESSION | - | no | `Assert.True(maxX < backingFarX…)` | TD:17/43 |
| 358 | ClodPeeledFromFloor_ShallowAngleThrow_EscapesCraterAndFliesCleanly (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.True(travelTiles >= 6f, …)` | TODO-0d31a44 / TD:17 "no-clip is strictly for … shallow angle from surfaces". MIX: the 6-tile floor depends on auto-throw speed tuning. Rewrite candidate: yes (assert it bursts outside the crater's 1-cell neighbourhood) |
| 426 | ClodPeeledFromWall_ShallowAngleThrow_EscapesCleanly | KEEP-DOCUMENTED | - | no | `Assert.True(riseTiles >= 5f, …)` | as above; MIX pinned 5 tiles |
| 499 | ShallowGraceFlight_SnapshotRestore_ReproducesBitForBit | KEEP-INVARIANT | - | no | `Assert.Equal(live[i], Sig(sim))` bitwise | rollback determinism |

#### MTile.Tests/Sim/BlockCombatTntExplosiveTests.cs — class BlockCombatTntExplosiveTests — 13 methods

TNT spec: the TODO-0d31a44 text, verbatim: "make RMB followed by LMB in air summon a powerful explosive … like TNT in minecraft, falling on creation and pulsing white ominously … appear in the player's hands on LMB down … visibly charge while they hold LMB, only released at a preset time, or after LMB release … hit it around with moves, but only fairly weakly (effective mass higher than the players, and high air resistance and friction) … small amount of momentum determined by player mouse position". Archived at TD:25. Timings come from `FrameData.TntSummonAction`.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 46 | RmbThenLmb_InOpenAir_ChargesInHands_ReleasesWithNoPhantomSlash | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, earlySpawned); Assert.True(sawTelegraph…); Assert.False(sawPhantomAttack…)` | TNT spec (hands, charge, release). MIX: `f < 7` and `ChargeTime > 0.35f` are literals rather than FrameData reads |
| 106 | RmbThenLmb_WithCursorInSolid_DoesNotSummonTnt | KEEP-DOCUMENTED | - | no | `Assert.NotEqual("TntSummonAction", …); Assert.Empty(sim.Entities.OfType<TntExplosive>())` | TNT spec "in air" |
| 129 | RmbThenLmb_AutoReleasesAtMaxChargeTime | KEEP-DOCUMENTED | - | no | `Assert.True(spawnFrame >= 60…); spawned.Charge >= 0.95f` | TNT spec "released at a preset time". MIX: literal 60 mirrors `FrameData.TntSummonAction.Active` |
| 159 | AntiSpam_TapTakesStartupAndRelease_AndEmptyMeterBlocksSummon | SUSPECT-PINNED-NUMBER | low | no | `Assert.True(spawnStep >= 10, …)` | The anti-spam rule exists only in a code comment (ExplosiveActions.cs:9-10). The literal 10 approximates Startup 8f + ReleaseSpawn 3f. Rewrite candidate: yes (read `TntSummonAction.StartupSeconds + ReleaseSpawnTime` from FrameData). The meter half reads `BaseMeterCost` and is fine |
| 194 | ReleaseMomentum_ReflectsMousePositionAndDistance | KEEP-DOCUMENTED | - | no | `velRightFar.X > velRightNear.X + 60f; velLeftFar.X < -100f; Length() <= MaxTossSpeed + 35f` | TNT spec "momentum determined by player mouse position". MIX: the +60 / -100 margins are pinned |
| 207 | BurstAction_LmbThenRmb_StillWorksWithoutCollidingWithTnt | KEEP-DOCUMENTED | - | no | `Assert.True(sawBurst…); Assert.False(sawTnt…)` | AMAP:40/65 (Burst = RMB edge in a charging wind-up) + ExplosiveActions.cs header. This is the live `BurstAction`, not the removed `BlockBurstAction` |
| 232 | LiveTnt_FallsUnderGravity_RestsOnFloor_AndPulsesWhiteUntilDetonation | KEEP-DOCUMENTED | - | no | `Assert.True(restedOnFloor…); maxWhiteAlphaSeen > 0.85f; tnt.Detonated && tnt.IsDead` | TNT spec (falling, pulsing white); fuse read from `DefaultFuseSeconds` |
| 273 | LiveTnt_BothPlayersCanHitItAroundWeakly_WithHighDragAndNoEarlyDeath | KEEP-DOCUMENTED | - | no | `Assert.True(maxRightVx > 20f); maxRightVx < 140f; tnt.Mass > sim.Player.Mass * 2f; dvTnt < dvPlayer * 0.5f` | TNT spec "hit it around … fairly weakly (effective mass higher … high air resistance and friction)". MIX: the 20/140 px/s and 0.35 decay bands are pinned |
| 333 | Detonation_HurtsBothPlayers_CratersTerrain_AndScalesWithCharge | KEEP-DOCUMENTED | - | no | `uncharged.p1Dmg >= 1.2f; uncharged.tilesRemoved >= 12; charged.p1Dmg > uncharged.p1Dmg * 1.4f` | TNT spec "charged explosive should be quite powerful". Self-damage / friendly fire is code-comment only (TntExplosive.cs header). MIX: 1.2 HP and 12 tiles are pinned (`MinBodyDamage` 1.6). Rewrite candidate: yes (read `MinBodyDamage`) |
| 373 | InterruptDuringCharge_DropsLiveTntAfterStartup_CancelsDuringEarlyStartup | KEEP-DOCUMENTED | - | no | `Assert.Empty(...)` (early); `Assert.Single(...); dropped.Charge > 0.1f` (late) | code comment only (ExplosiveActions.cs:21-24 "Interrupt rule"); weak |
| 423 | SnapshotRoundTrip_TntChargeReleaseAndDetonation_ReproducesBitForBit | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])`; rehydrate after despawn | rollback round trip |
| 511 | TntAnimations_BindCreationAndReleaseOnBothRigs (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Contains(clips, c => c.Type == "TntSummonAction.Release"); anim.State.ActionWeight > 0f` | CLAUDE.md "Adding an ActionState subclass requires an authored clip". Partly overlaps ClipBindingTests |
| 539 | PullArcStreak_IsLongerHighContrastAndEmitsTrajectoryBeads | SUSPECT-PINNED-NUMBER | low | no | `ArcPreviewFrames >= 18; maxFringeAlpha >= 0.55f; maxCoreWidth >= 2.4f; beadCount >= 4` | Intent is documented (TODO-0d31a44 "make sure arc streak for clods is easily visible"; TD:23), but every number is a visual-tuning floor. A clod-arc test in the TNT file. Rewrite candidate: no |

#### MTile.Tests/Sim/BlockOwnershipTests.cs — class BlockOwnershipTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 55 | ShiftRmbPlace_StampsPlacerAsOwner | KEEP-DOCUMENTED | - | no | `Assert.Equal(BlockOwnership.Player2, owner); s > 0.99f; Assert.Equal(1, terrain.Ownership.Count)` | BOS §1 "Any cell a player creates … owned … Pre-existing terrain is unowned" |
| 78 | Paint_StampsEveryPaintedCell | KEEP-DOCUMENTED | - | no | `Assert.Equal(BlockOwnership.Player1, owner); Assert.Equal(placed, terrain.Ownership.Count)` | BOS §1 |
| 110 | ChunkMapPaths_CarryOwner_DefaultIsUnowned | KEEP-DOCUMENTED | - | no | `Assert.False(map.Ownership.TryGet(2, 1, …))` ghost before promote; `AssertOwner(...)` after | BOS §1 (enemy builds / level terrain unowned) |
| 140 | Claim_HalvesAtSixtySeconds_GoneAfterAboutThreePointThreeMinutes | KEEP-DOCUMENTED | - | no | `Assert.InRange(half, 0.49f, 0.51f); Assert.InRange(edge, 0.1f, 0.102f); Assert.Equal(0, map.Ownership.Count)` | BOS §1 "s = 0.5^(age / 60 s) … Below s < 0.1 (~3.3 min) the claim is gone"; WMAP:83 |
| 163 | BreakingClearsOwner_ReplacingRestamps | KEEP-DOCUMENTED | - | no | `Assert.False(map.Ownership.TryGet(6, 2, …))` after break; `AssertOwner(map, 6, 2, Player2)` | BOS §1 "Breaking or digging a cell clears its owner. Re-placing … re-stamps"; WMAP:45 |
| 237 | Grab_OwnFreshWall_BreaksOutSooner | KEEP-DOCUMENTED | - | **red** | `Assert.True(unowned.breakFrame >= 0, "baseline: the small wall does come out unowned")` | BOS §1 "Owned walls rip out sooner". Red because the scenario is stale, not the rule: the 2×3 wall is 6 stone, which f97395e made impossible to pull (TD:10 "5+ impossible"), so the unowned baseline never breaks out. Rewrite with a dirt wall or ≤4 stone. Not in §5 |
| 251 | Grab_OwnFreshWall_PullsOutMassAnUnownedWallHolds | KEEP-DOCUMENTED | - | no | `Assert.True(own.blocks > unowned.blocks); Assert.Equal(unowned, enemy)` | BOS §1 "bigger groups … Enemy-owned cells resist normally". Passes now partly because unowned yields 0 (see above) |
| 288 | Ownership_SurvivesSnapshotRestore_AndReplayMatchesChecksums | KEEP-INVARIANT | - | no | `Assert.Equal(atSnap, Claims(sim.Chunks)); Assert.Equal(liveSums, replaySums)` | rollback; BOS §1 "Must survive rollback" |
| 316 | Checksum_FoldsOwnership | KEEP-INVARIANT | - | no | `Assert.NotEqual(bare, p1); Assert.NotEqual(p1, p2)` | WMAP:69 (sparse tables must be checksummed) |

#### MTile.Tests/Sim/BlockPaintTests.cs — class BlockPaintTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 53 | PlainRmbHeld_PaintsMultipleTiles | KEEP-DOCUMENTED | - | no | `Assert.Equal("BlockPaintAction", action); Assert.True(after - before > 1…)` | OVR:315/317 (paint deposits into the mass field; the spill cascade builds a mound) |
| 76 | RmbPressedInSolid_ChargesInsteadOfPainting | KEEP-DOCUMENTED | - | no | `Assert.True(peakCharge > 0f…); Assert.Equal(before, SolidCount(...))` | OVR:317 "holding charges `EruptMove`". The class header's "Shift+RMB … charges an eruption" is a stale comment |
| 96 | ShiftRmb_PlacesASingleBlock | KEEP-DOCUMENTED | - | no | `Assert.False(sawGuard…); Assert.Equal(before + 1, after)` | OVR:318 "Place (Shift+RMB) — all-or-nothing single block". Also a regression for Guard burying the build actions |
| 123 | Ball_TrailsTargetWithoutOvershooting | KEEP-INVARIANT | - | no | `Assert.True(pos.X <= target.X + 1e-3f…); pos.X >= prev - 1e-3f` | API contract of the pure function `SmoothPen.CriticallyDampedStep` |

#### MTile.Tests/Sim/BlockPeelTests.cs — class BlockPeelTests — 14 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 87 | FreeHangingBlock_OneSweep_GrabsAndThrows | KEEP-DOCUMENTED | - | no | `Assert.True(sawOrb…); Assert.True(sawThrow…); Assert.Equal(24, floorAtRelease)` | BTP §6 Phase 1 ("the throw in …GrabsAndThrows now actually asserted"). Runs the carry path (autoThrow forced false), but the break-out claim is path-independent |
| 132 | WeakEarth_SweptThroughUnderground_BreaksOnlyOnceTheCursorIsInAir | KEEP-REGRESSION | - | no | `Assert.Equal(before, afterSweep); Assert.True(orbFrame > 40…)` | 4442524 (popping cells mid-sweep was fixed); the rule is code+commit only |
| 179 | AnchoredStone_GentlePull_TakesNothing | KEEP-DOCUMENTED | - | no | `Assert.False(sawOrb…); Assert.Equal(before, SolidCount(...))` | BTP §2 / OVR:320 (glue vs spring); BTP Phase 1 test list |
| 215 | Overpull_SnapsSpring_CancelsAttempt | KEEP-DOCUMENTED | - | no | `Assert.NotEqual("BlockGrabAction", lastAction); Assert.Equal(before, …)` | BTP §2 "snaps above `PeelSpringMax` (attempt dies)"; OVR:320 |
| 250 | Painting_CapsGroupAtCapacity | KEEP-DOCUMENTED | - | **red** | `Assert.Equal(PeelMemberBuffer.Capacity, maxPeel)` | BTP §2 "the group, ≤25 members". Red is likely harness/tuning rot: f97395e cut `PeelSpringMax` 60→16.2 (and GrabReach is 56 px), so the 160 px-wide sweep snaps or out-reaches before 25 cells join. Rewrite: paint a compact patch near the body. Not in §5 |
| 279 | SandOnStone_SameGentlePull_PeelsFree | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Empty, atBreak[i])` | OVR:320 "glue derived from material weight × outward solid edges"; BACKLOG 3.9 |
| 344 | FlagOff_LegacyDragRip_StillWorks | KEEP-DOCUMENTED | - | no | `Assert.Equal(before - expectedRipped, atRelease)` | BACKLOG 3.9 "legacy rip is the A/B baseline via `BlockPeelEnabled: false`"; OVR:320. The test mirrors `LegacyRipRadiusPx = 25.6` locally instead of reading it |
| 459 | PushingIntoWall_ResistsBreakaway_WhilePullingOutwardBreaksCleanly (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.True(outward.brokeOut…); Assert.False(inward56.brokeOut…); Assert.False(inward80.brokeOut…)` | TD:17 "pushing into blocks resists breakaway (`PeelPushResistance`)"; TODO-0d31a44 |
| 495 | PushingIntoFloorBelow_ResistsBreakaway_EvenForSandOrOwnedBlocks (Theory x3) | KEEP-DOCUMENTED | - | no | `Assert.True(upward.brokeOut…); Assert.False(downward.brokeOut…); Assert.False(hardDown.brokeOut…)` | TD:17. The owned-row case pins push resistance beating ownership; that interaction is unwritten (BOS §1 says owned cells have (1-s) glue) |
| 534 | ShallowAnglePull_OffFloorAndWall_StillBreaksAwayCleanly | KEEP-DOCUMENTED | - | no | `Assert.True(floorShallow.brokeOut…); Assert.True(wallShallow.brokeOut…)` | TODO-0d31a44 "no-clip is strictly for … shallow angle from surfaces" |
| 672 | Calibration_OneDirtFromFlatGround_BreaksOutFast | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, oneDirtRes.Harvested); PullFrames <= 10; Assert.Equal(3, flatDirtRes.Harvested)` | TD:10 "1 dirt fast" (f97395e). MIX: the 10-frame ceiling is pinned |
| 715 | Calibration_ThreeToFourStoneFromFlatGround_PossibleButTakesSignificantTime | KEEP-DOCUMENTED | - | no | `res3.BrokeOut; res3.PullFrames >= 18; res4sq.PullFrames >= 24; res4row.PullFrames >= 30` | TD:10 "3-4 embedded stone is slow". MIX: the 18/24/30-frame floors are pinned; snap distance derived from config |
| 775 | Calibration_MoreThanFourStoneFromFlatGround_IsImpossible | KEEP-DOCUMENTED | - | no | `Assert.True(floor5Stone > cfg.PeelSpringMax…); Assert.False(res5.BrokeOut…)` | TD:10 "5+ impossible"; the glue-floor check reads config |
| 852 | Calibration_TenStoneDisconnectedOrFewConnections_RemainsPullable | KEEP-DOCUMENTED | - | no | `Assert.Equal(10, res0.Harvested); Assert.Equal(10, res1.Harvested); Assert.Equal(10, res2.Harvested)` | TD:10 "10 loose or barely attached stone still pullable" |

#### MTile.Tests/Sim/BlockSproutOrderTests.cs — class BlockSproutOrderTests — 9 methods

Rule: TODO-0d31a44 "if sprout outlines make contact with a surface, blocks grow backwards along sprout path. enforce that sprouts must grow in player placement order"; TD:22.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 84 | BridgeOutlinesContactingFarWall_GrowStrictlyInPlacementOrder (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(SproutFaces.Left, growFaces[c]); growFrame[c] > growFrame[prev]` | TD:22 placement-order rule |
| 126 | TwoCellBridge_BetweenOppositeWalls_GrowsInPlacementOrder | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileSproutStatus.Pending, n2.Status); growFrame[(2,2)] > growFrame[(1,2)]` | TD:22 |
| 148 | ArchContactingFloorMidwayAndContinuing_GrowsStrictlyInPlacementOrder | KEEP-DOCUMENTED | - | no | `Assert.Equal(SproutFaces.Above, growFaces[(4, 5)])`; strict order | TD:22 |
| 191 | SelfTouchingHairpinLoop_StillGrowsStrictlyInPlacementOrder | KEEP-DOCUMENTED | - | no | `growFrame[path[i]] > growFrame[path[i - 1]]` | TD:22 |
| 219 | BreakingBridgeRoot_PrunesContactingTail_NoBackwardsGrowthFromFarWall | KEEP-DOCUMENTED | - | no | `Assert.Empty(map.Graph.Pending); Assert.Empty(map.Graph.Growing)` | TD:22 + WMAP:15 (`DropSupportFor`/`PruneOrphanedGhosts`) |
| 245 | LaterSolidifyingBlock_NeverPromotesEarlierOutlineBackwards | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileSproutStatus.Pending, p2.Status); Assert.Equal(SproutFaces.Left, growFaces[(2, 2)])` | TD:22 |
| 283 | ShiftRmbArchSweep_GrowsInPlayerPlacementOrderEndToEnd | KEEP-DOCUMENTED | - | no | `placementOrder.Count >= 18`; `growFrame[cur] >= growFrame[prev]` | TD:22, end to end (relies on `CellWalk`) |
| 359 | PlainRmbPaintBridge_ContactingFarWall_DoesNotGrowBackwards | KEEP-DOCUMENTED | - | no | `Assert.True(growFrame[farCell] >= growFrame[midCell], …)` | TD:22 via the paint path |
| 427 | SnapshotRestore_PreservesSproutOrderAndDeferredFaces_BitForBit | KEEP-INVARIANT | - | no | `Assert.Equal(snapChecksum, sim.Checksum()); Assert.Equal(liveChecksums, replayChecksums)` | rollback round trip of `PlaceOrder` / `DeferredSolidFaces` |

#### MTile.Tests/Sim/BlockStrokeSweepTests.cs — class BlockStrokeSweepTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 95 | ShiftPlace_FastSweepLaysTheSameLineAsSlow | KEEP-REGRESSION | - | no | `Assert.Empty(path.Except(fast)); Assert.Equal(slow.OrderBy(c => c), fast.OrderBy(c => c))` | TD:50 "Swept block placement truncation (`CellWalk` + `InBuildReach`)". Also a speed-invariance invariant |
| 116 | Paint_LongArcReachesItsEnd (Theory x2) | KEEP-REGRESSION | - | no | `Assert.True(nearEnd > 0, "Stroke stopped short…")` | TD:50; TODO-0d31a44 "block placement getting truncated when mouse is swept on a long arc" |

#### MTile.Tests/Sim/BlockThrowTests.cs — class BlockThrowTests — 19 methods

`WithPeel` forces `GrabAutoThrowOnBreakout = false`, so every test that uses it runs the carry path, which is disabled in the live config.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 109 | StillRelease_DropsTheClod | SUSPECT-STALE | low | no | `Assert.True(MathF.Abs(t.DetachVel.X) < 30f…); t.DetachFrame - 55 <= 6` | BTP §6 Phase 2 rule "static release ⇒ … falls", but the held carry phase it drives is off in the live game (`GrabAutoThrowOnBreakout`=true in code and JSON) |
| 129 | SwipeRelease_ThrowsAtSwipeVelocity | SUSPECT-STALE | low | no | `Assert.True(t.DetachVel.X < -220f && t.DetachVel.X > -380f…)` | BTP T4 "swipe IS the throw" (measured −322 in BTP header); carry path only, off by default |
| 156 | HeldClod_StaysWithinHoldReach | SUSPECT-STALE | low | no | `Assert.True(settledDist <= limit…)` with `limit = cfg.GrabHoldReach + 12f` | BTP §5 held rest position; held phase unreachable with auto-throw on. The +12 px slack is pinned |
| 196 | MassScaling_HeavierClodHasLowerMaxSpeed | KEEP-DOCUMENTED | - | no | `Assert.True(smallDirt > bigDirt…); Assert.True(bigDirt > bigStone…); tinySand <= cfg.GrabBallMaxSpeed` | TD:98 "mass- … modulated launch speed". Monotonicity of a pure function; feeds the live auto-throw too |
| 215 | FastFlick_DetachesPromptly_WithClodGravity | SUSPECT-STALE | low | no | `detachFrame - releaseFrame <= 5; detachSpeed <= cap + 25f; Assert.Equal(cfg.GrabClodGravityScale, detachGrav, 3)` | carry-path hand-off/chase only; code+commit rule; off by default |
| 264 | OutsideControlZone_TransitionsToLowAccel_AndDetachesOnRelease | SUSPECT-STALE | low | no | `Assert.Equal(0f, ComputeOutsideT(...)); Assert.True(heavyOuterA < lightOuterA…)` | pure-function contract for the held tracker's control zone, which runs only in the carry phase. The name claims "detaches on release", which is never exercised |
| 281 | AutoThrowOnBreakout_MouseSpeedAndDirectionModulateThrow | KEEP-DOCUMENTED | - | no | `cap.vel.Length() > slow.vel.Length() * 1.4f; Abs(super − cap) < 15f; Dot(dir, …) > 0.95f; heavyRange >= 20f * Chunk.TileSize` | TD:98 "auto-throws in mouse direction … clamped so max mouse speed attains a ~20-block large-clod arc"; config-read |
| 362 | AutoThrow_TerrainGrace_ClearsAdjacentOutcrop_ThenBurstsNormally | KEEP-DOCUMENTED | - | no | `Assert.True(burstX > outcropRightX, …)` | TD:99-100 "10-frame post-release terrain intangibility". Tension with TD:17 / TODO-0d31a44 "no-clip is strictly for … shallow angle from surfaces": this pins flying through a separate one-tile outcrop (a ~14° throw) |
| 486 | ReleaseBeforeBreakout_StillThrows_AtTheHeldThrowsSpeed | SUSPECT-STALE | low | no | `Abs(b.DetachVel.X - a.DetachVel.X) < 60f; b.DetachVel.X < -220f` | BTP T5 uniformity test (Phase 3), compared against the held throw; carry path only, off by default |
| 528 | ReleaseBeforeBreakout_AnchoredStone_DiesEmpty | SUSPECT-STALE | low | no | `Assert.False(sawBall…); pointGone <= 60 + cap` | BTP Phase 3 "anchored stone ⇒ point dies empty within cap"; post-release contest on the carry path. The cap is read from config |
| 576 | SlashRightAfterRelease_EntersAndTheThrowStillLands | KEEP-REGRESSION | - | no | `Assert.False(t.Actions[f].Contains("Stab"), "the block throw's drag must not parse as a stab…")`; `attackFrame > 0` | 6197f67 Shift-owned press emitted a phantom stab (InputParser), a live-path regression. MIX: the throw-lands half is BTP Phase 3 on the carry path |
| 620 | ThrownClod_BurstsOnAnOpponent | KEEP-DOCUMENTED | - | no | `Assert.True(hurtFrame > 0…); shove < -50f; ballGoneFrame - hurtFrame <= 2` | c9ce073 contact fuse; TD:44 (core hit only). The claim holds on both paths, but this test reaches it through the carry path |
| 694 | ThrownClod_BurstsWhereItStrikesTheGround | KEEP-REGRESSION | - | no | `burstSpeed > 100f; Abs(burstY + burstR - floorTop) < 4f` | 2026-11-16 fix (the old solver-contact fuse skidded); 693c587. Carry-path throw, path-independent claim |
| 740 | ThrownClod_BurstsOnAWallHitDuringTheChase | SUSPECT-STALE | low | no | `Assert.True(hitWhileChasing…); goneFrame - hitFrame <= 3; lastAt.Y < floorTop - 1f` | Regression for a bug that exists only in the post-release chase. The chase is carry-path machinery; auto-throw spawns a ballistic clod with no chase |
| 812 | ThrownClod_PassesThroughItsOwnThrower | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, selfHurt)` | todo.txt:11 (no self-hit during the initial throw). Near-duplicate of BlockClodSelfDamageTests.ClodGrab_SwipedThroughThrower part (a), which asserts more |
| 838 | Release_ExitsActionThatFrame_AndPointDies | KEEP-DOCUMENTED | - | no | `Assert.Equal("BlockGrabAction", actions[54]); Assert.NotEqual("BlockGrabAction", actions[55]); Assert.Equal(1, ballsWhenPointGone)` | BTP §5 "the action is finished the frame the button comes up"; memory rule "no post-release state in actions". The point/ball bookkeeping half is carry-path |
| 876 | PullArcStreak_EmitsWhilePullingAndMatchesBreakoutTrajectory | KEEP-INVARIANT | - | no | `Assert.Equal(simPos.X, capturedCorePts[k].X, precision: 3)` | the preview equals the semi-implicit Euler trajectory the clod launches on. MIX: `Assert.Equal(ArcPreviewFrames * 2 + 1, pullingArcLines)` pins the draw layout |
| 975 | PullArcStreak_ShowsFullOutwardSweepArcEvenWhenCursorHeldStill | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.Equal(simulatedFullSweepVel.Value.X, guideVel.Value.X, 3); guideVel.Length() > liveVel.Length() * 1.15f` | "Guide = full-speed sweep, not the live release velocity" is an unwritten presentation choice (6ec7a6f, code only). The equality half re-derives the code's own formula |
| 1039 | PullArcStreak_OmittedWhenAutoThrowDisabled | SUSPECT-STALE | low | no | `Assert.Equal(1, maxLinesDuringPull)` | Pins telegraph output for the auto-throw-off configuration, which the live game never runs |

#### MTile.Tests/Sim/BlockThrowWallStrikeTests.cs — class BlockThrowWallStrikeTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 30 | PointBlankThrow_BurstsAtTheWall (Theory x6) | KEEP-REGRESSION | - | no | `Assert.True(burst <= 10, …); ball.Body.Position.Y < Row * T + T` | TD:121-122 "a rim overlap keeps contact so a point-blank throw still bursts on the wall (BlockThrowWallStrikeTests)"; 4442524 arm-delay bug |

#### Batch notes

**Counts.** 105 methods: 91 KEEP (9 invariant, 68 documented, 14 regression) and 14 SUSPECT (9 stale, 3 pinned-number, 1 snapshot, 1 assumed-design, 0 vacuous). All 14 suspects are low or medium confidence; none is high. Per file:

| File | Methods | INV | DOC | REG | PINNED | SNAP | ASSUMED | VACUOUS | STALE |
|---|---|---|---|---|---|---|---|---|---|
| `BlockEruptionTests.cs` | 1 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Presentation/BlockBuildBrushAndTurfTests.cs` | 6 | 0 | 4 | 0 | 1 | 1 | 0 | 0 | 0 |
| `Sim/BlockChargeTests.cs` | 10 | 1 | 8 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockClodSelfDamageTests.cs` | 7 | 1 | 6 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockClodTerrainTests.cs` | 10 | 1 | 2 | 7 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockCombatTntExplosiveTests.cs` | 13 | 1 | 10 | 0 | 2 | 0 | 0 | 0 | 0 |
| `Sim/BlockOwnershipTests.cs` | 9 | 2 | 7 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockPaintTests.cs` | 4 | 1 | 3 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockPeelTests.cs` | 14 | 0 | 13 | 1 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockSproutOrderTests.cs` | 9 | 1 | 8 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockStrokeSweepTests.cs` | 2 | 0 | 0 | 2 | 0 | 0 | 0 | 0 | 0 |
| `Sim/BlockThrowTests.cs` | 19 | 1 | 6 | 2 | 0 | 0 | 1 | 0 | 9 |
| `Sim/BlockThrowWallStrikeTests.cs` | 1 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 |
| **Total** | **105** | **9** | **68** | **14** | **3** | **1** | **1** | **0** | **9** |

No row in this batch qualifies for the pilot's deletion rule (high-confidence SNAPSHOT/ASSUMED/VACUOUS).

**Patterns.**
- **The carry path is unreachable in the live game.** `GrabAutoThrowOnBreakout` defaults to true in both code and JSON, yet the `MovementConfig` comment still calls it "Experimental", and OVR:320 and BTP still describe the held, tracking and swipe-throw model as the behaviour. About 25 tests across BlockThrowTests, BlockPeelTests (`WithPeel` forces autoThrow off), and BlockClodSelfDamageTests (2a, 3) run only the carry path. I marked as STALE (low) only those whose claim exists solely on that path. Owner decision: either retire the carry phase (and these tests) or keep it as a documented A/B option like `BlockPeelEnabled: false`. Fix OVR:320 either way.
- **Both reds are scenario rot from one later, documented retune, not regressions.** f97395e (TD:10) made 5+ embedded stone unpullable and cut `PeelSpringMax` 60→16.2. `Grab_OwnFreshWall_BreaksOutSooner` uses a 6-stone wall as its "unowned does come out" baseline. `Painting_CapsGroupAtCapacity` sweeps 160 px with the spring live. Both need new geometry; the rules they test still hold. Neither is in BACKLOG §5's known-failing table, so §5 should list them.
- **`Grab_OwnFreshWall_PullsOutMassAnUnownedWallHolds` now passes partly vacuously.** The unowned 3×3 wall yields 0 blocks under the new tuning, so `own.blocks > unowned.blocks` cannot fail as long as the own wall moves at all.
- **Several calibration and visual tests mix a documented relation with pinned frame or alpha floors:** Calibration 18/24/30 frames, TNT 1.2 HP and 12 tiles, arc-streak alpha 0.55/0.75, shallow-throw 6 and 5 tiles. These are all rewrite candidates for reading from config or `FrameData`.
- **The art-asset tests** (BlockBuildBrushAndTurfTests:161/189/222) pin pixel counts, bboxes, canvas sizes and a luminance band of committed PNGs. Any repaint turns them red. They also sit in the `terrain` group only because the class name contains "Block".

**Doc contradictions and tension.**
- `AutoThrow_TerrainGrace_ClearsAdjacentOutcrop` (passing through a separate outcrop during the 10-frame grace, TD:99) against the later ask (TODO-0d31a44, TD:17): "no-clip is strictly for when clods are being thrown at a shallow angle from surfaces". The outcrop test is a ~14° throw, so both hold today. A future tightening of the no-clip rule would legitimately break it.
- `PushingIntoFloorBelow` (Theory row `Stone, Stone, true`) pins push-resistance beating a fresh ownership claim. BOS §1 says owned cells have (1−s) glue, so with s≈1 the glue is near zero and only `PeelPushResistance` holds it. The interaction is not written down.
- The BlockPaintTests class header says "Shift+RMB does NOT paint (it charges an eruption instead)". That is stale: Shift+RMB is now single-block Place, as the test body asserts.
- todo.txt:11 ("clods should hurt self") is still listed open but shipped in 6ec7a6f; it should move to todo_done.

**Possible real bugs or emergent behaviour.**
- BlockChargeTests:108 `meterAtEnd > 0f` (a vacuous half of an otherwise documented test) can no longer detect a swallowed charge, because release clears the meter and the trailing buried hold recharges it. The "failed gesture keeps the banked reserve" rule is unguarded; it should check `BankedCharge` before the second click instead.
- `ClodGrab_ArmedBurstOnAdjacentFloorOrWall` relies on the clod's `CoreMinHalfSize` 10 px core box reaching a thrower who was never touched (a 13.5 px offset). That is a de facto 10 px splash. TODO-0d31a44 asked to "remove aoe damage of clods, just keep the hitbox", and TD:44 says no splash. The test may be encoding a residual AoE the owner meant to remove; worth a design check.
- `Detonation_HurtsBothPlayers` asserts the TNT hurts its own summoner (friendly fire). The spec never says so; it is code-comment only (TntExplosive.cs header).

**Helpers orphaned by deletions.**
- BlockThrowTests: if every carry-path test goes, `GrabThenHold`, `BallTrace`/`Run`, `ContestTrace`/`RunContest`, `PaintThenSwipeAndRelease`, `WithWeakSpring` and `WithPeel` become unused. `WithPeel` is still used by ThrownClod_BurstsOnAnOpponent, BurstsWhereItStrikesTheGround, PassesThroughItsOwnThrower and Release_ExitsActionThatFrame; those could switch to the live auto-throw path.
- BlockPeelTests: `CountWithinLegacyRadius` is used only by `FlagOff_LegacyDragRip_StillWorks`.
- BlockBuildBrushAndTurfTests: the PNG decoder and `AlphaComponents8` serve the three art tests only.


### Batch E2: sprouts, eruption, charged blocks, corners, foam, hardened, mass field

Classifier: read-only. Red and skip status comes from `.sweepscratch/red.txt` and `skipped.txt`. `§5` means the method name appears in BACKLOG.md §5.
Live-machinery check: `BlockPaintAction.Exit` (BuildActions.cs:191-228) is the live eruption, a release-time upgrade that spawns a MassBall. `BlockEruptionHelpers` (TryChargeBlock, RecruitChargedBlocks, CursorCell) is still called from BuildActions, DefenseAndGrabActions and ExplosiveActions. `ChargedBlast` is spawned from Simulation.cs:850. `TrySpawnSprout` (ChunkMap.cs:1051) has test callers only. `ExposedLowerCornerChecker` has no sim caller: Character/MAP.md:95 says so, and grep confirms that `EnvironmentContext.TryGetExposedLowerCorner` is never called. No test in this batch drives `EruptionPlanner`, `MassBallPlanner`, `BlockEruptionAction` or `BlockBurstAction`.

#### MTile.Tests/FoamDecayTests.cs — class FoamDecayTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 13 | FoamDecay_Tick_ExpiresAfterLifetime | KEEP-INVARIANT | - | no | `Assert.Equal(5, expiredX)` after 1.2 s of a 1.0 s lifetime | API contract of the pure timer: an explicit lifetime passed in expires once and on the right cell. |
| 33 | FoamSprout_FinalizesThenAutoBreaks | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Empty, chunks.GetCellState(2, 4))` after 7 s | CODEBASE_OVERVIEW.md:177 ("expires Foam timers via FoamDecay") and World/MAP.md:43,70. Uses chunky 0.5 s ticks, so it survives a retune unless DefaultLifetime goes above about 5 s. Comment "~0.3-0.4s" sprout lifetime is stale (now 0.07). |

#### MTile.Tests/Sim/ChargedBlastTests.cs — class ChargedBlastTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 71 | DestroyingAChargedBlock_TakesItsNeighboursWithIt | KEEP-DOCUMENTED | - | no | `Assert.Equal(-1, plain); Assert.True(charged < -1, …)` | BACKLOG 3.15: destroying a charged cell by any means arms a blast that craters. Has its own plain control. |
| 86 | TheBlast_HitsABodyStandingNextToIt | KEEP-DOCUMENTED | - | no | `Assert.True(after > before…)`; `Assert.InRange(dealt, 1.0f, 2.5f)` | BACKLOG 3.15(c): Faction.Neutral hits the charger. MIX: the 1.0–2.5 band brackets the first-guess BlastDamage of 1.5 and guards against a double hit. Rewrite candidate: yes (read ChargedBlast's damage constant and assert one hit). |
| 113 | TheBlast_LeavesADistantBodyAlone | KEEP-INVARIANT | - | no | `Assert.Equal(before, sim.Player.Combat.DamageTaken)` | Control with a radius bound: a body about 17 tiles away takes nothing. |
| 130 | TheBlast_WaitsAFuseBeforeGoingOff | KEEP-DOCUMENTED | - | no | `Assert.Equal(atBreak, oneFrameLater)` | BACKLOG 3.15(a): FuseSeconds 0.10. Asserts only "not on the break frame", so it survives any fuse longer than one frame. |
| 155 | ChargedBlocks_ChainOffEachOther | KEEP-DOCUMENTED | - | no | `Assert.False(secondStillCharged…)`, `Assert.Equal(0, terrain.Charge.Count)` | BACKLOG 3.15(d): "a charged wall now chain-detonates". Also checks termination (no cell arms twice). |
| 183 | DischargingABlock_DoesNotArmABlast | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Solid, terrain.GetCellState(19, 5))` | BACKLOG 3.14(1): "Recruitment DISCHARGES the block but does not break it". |
| 202 | TheBreakQueue_NeverSurvivesAFrameBoundary | KEEP-INVARIANT | - | no | `Assert.Empty(terrain.ChargedBreaks)` after one Step | Rollback invariant: World/MAP.md:45,75 say ChargedBreaks is drained in-step and not snapshotted by design. |

#### MTile.Tests/Sim/ChargedBlockUseTests.cs — class ChargedBlockUseTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 71 | PeelingAChargedBlock_ProducesAChargedClod | KEEP-DOCUMENTED | - | no | `Assert.True(maxCharged > 0…)`; `Assert.Empty(terrain.ChargedBreaks)` | BACKLOG 3.12(a). Also a regression guard for the read-before-BreakCell ordering (HarvestCell, World/MAP.md:72). |
| 104 | PeelingAPlainBlock_ProducesAPlainClod | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, maxCharged)` | Control for the test above. BACKLOG 3.12(a). |
| 183 | AChargedClod_CratersWhereAPlainOneMounds | KEEP-DOCUMENTED | - | no | `Assert.True(plain > 0…)`; `Assert.True(boosted < 0…)` | BACKLOG 3.12(a) and 3.14(2): the charged clod craters and suppresses its mound. A sign-only assertion. |
| 244 | EruptionNearAChargedBlock_ExceedsTheMeter | KEEP-DOCUMENTED | - | no | `Assert.True(boosted > plain * 2f…)`; `Assert.Equal(0, terrain.Charge.Count)` | BACKLOG 3.12(b): each recruit adds a whole EruptMax (141 → 573 measured). The 2x bar is looser than the rule's 3x. |
| 265 | Recruitment_OnlyTakesBlocksInRadius | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, taken)` (block at +20 cells untouched) | BACKLOG 3.12(b) recruit radius. Doc contradiction: BACKLOG says `EruptRecruitRadiusTiles` 4.5, but the code is `EruptRecruitRadiusPx` 72 px (6.5 tiles at TS=11). The test survives either value. |
| 283 | AReleaseThatDoesNotErupt_LeavesChargedBlocksAlone | KEEP-DOCUMENTED | - | no | `Assert.True(chunks.Charge.IsCharged(OriginGtx, GroundTop)…)` | Weak: code comment only (BuildActions.cs:219-221, "a release that doesn't erupt never silently discharges"). |
| 311 | ConsumeEruptionMass_CapScalesWithRecruitedCharge | KEEP-DOCUMENTED | - | no | `Assert.Equal(BuildMeters.MaxBallMass, plain, 1)`; `boosted > plain * 2.5f` | Weak: code comment only (BuildMeters.cs:317). Reads MaxBallMass and EruptMax live. Pure function. |

#### MTile.Tests/Sim/EruptionPillarTests.cs — class EruptionPillarTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 113 | ReleasedInMotion_CarriesFartherThanReleasedFromRest | KEEP-DOCUMENTED | - | no | `Assert.True(moving.reach > parked.reach…)`; stays `BlockPaintAction` | CODEBASE_OVERVIEW.md:317: eruption is a release-time upgrade of the paint stroke. Not stale: drives the live `BlockPaintAction.Exit`. It is an A/B comparison, not a pinned number. |
| 133 | FastReleaseWithoutCharge_DoesNotErupt | KEEP-DOCUMENTED | - | no | `Assert.True(reach <= 9…)` | OVERVIEW:317 (charge is required) and BLOCK_ERUPTION_NOTES.md:11 (charge comes from the cursor in solid). MIX: the `<= 9` cells bound is pinned to "BuildReach 64px = 4 cells x2", and the comment is pre-TS (64 px is 5.8 cells at TS=11). Rewrite candidate: yes (derive from BuildReach / TileSize, or assert that no MassBall spawned). |

#### MTile.Tests/Sim/ExposedCornerEdgeSelectionTests.cs — class ExposedCornerEdgeSelectionTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 70 | UpperCorner_WidePlatform_FromRight_PicksRightEdge | KEEP-REGRESSION | - | no | `Assert.Equal(platformRight, corner.InnerEdge.X)` | The header describes the fixed tie-break bug (inset tile picked by iteration order). Plans/MOVEMENT_RESOURCE_MODEL.md:986 says "nearest lip wins, never iteration order". |
| 110 | UpperCorner_WidePlatform_FromLeft_PicksLeftEdge | KEEP-REGRESSION | - | no | `Assert.Equal(platformLeft, corner.InnerEdge.X)` | Mirror of the line-70 test. Mirror symmetry. |
| 136 | UpperCorner_AboveHead_WidePlatform_FromRight_PicksRightEdge | KEEP-REGRESSION | - | no | `Assert.Equal(platformRight, corner.InnerEdge.X)` | Same bug on the Grab band. Note: `centerY: 30f` is a hard-coded pre-TS pixel value. It still lands the head in row 1 at TS=11. |
| 172 | LowerCorner_WideSlab_FromRight_PicksRightEdge | SUSPECT-STALE | high | no | `Assert.Equal(slabRight, corner.InnerEdge.X)` | `ExposedLowerCornerChecker` has no sim caller (Character/MAP.md:95, "Dead or near-dead … tests only"; grep confirms that `TryGetExposedLowerCorner` is uncalled). The test only covers dead code. |
| 211 | UpperCorner_OneTileStep_FiresAtStandingHeight | KEEP-DOCUMENTED | - | no | `Assert.True(found…)`; corner = (stepLeft, stepTop) | Character/Movement/MovementLadder.cs table: Vault band 8–19.2 px; a 1-tile rise of 11 px fires. Character/MAP.md:74. The comment's "0.5..1.2-tile band" is stale wording. |
| 239 | UpperCorner_TwoTileWall_DoesNotFire | KEEP-DOCUMENTED | - | no | `Assert.False(found, "2-tile-tall wall must NOT fire…")` | MovementLadder: 22 px is above VaultMaxRise 19.2, so the 2-tile rise belongs to ArcJump. |
| 267 | UpperCorner_StepAtOrAboveStandingHeight_DoesNotFire | KEEP-DOCUMENTED | - | no | `Assert.False(found…)` | MovementLadder: a rise below VaultMinRise (8) is walked over. |
| 291 | LowerCorner_WideSlab_FromLeft_PicksLeftEdge | SUSPECT-STALE | high | no | `Assert.Equal(slabLeft, corner.InnerEdge.X)` | Mirror of the line-172 test. Covers only dead `ExposedLowerCornerChecker`. |
| 369 | AboveHead_CornerBehindABlockTheBodyIsAgainst_IsNotAGrab (Theory x2) | KEEP-REGRESSION | - | no | `Assert.False(foundBlocked, "grabbed a corner behind the block…")` | The comment describes the fixed reach bug at TS=11. MOVEMENT_RESOURCE_MODEL deliver-or-don't-bid. Geometry is derived from the body. Has an open control. Mirror pair. |

#### MTile.Tests/Sim/HardenedBlockTests.cs — class HardenedBlockTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 95 | HardenedRock_SurvivesDamageThatShattersStone | KEEP-DOCUMENTED | - | no | `Assert.True(hardHP >= 5f * stoneHP…)`; breaks once full HP is paid | Plans/FIGHTER_DESIGN_PLAN.md:535 ("tough, not immune"); configs/material_strengths.json:27 and MaterialStrengths.cs:117 ("10x stone"). Reads MaxHP live; the 5x bar sits under the documented 10x. |
| 129 | HardenedRock_IsNotSelectable | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Stone, player.ActiveBlockType)` after assigning Hardened | World/MAP.md:80 and FIGHTER_DESIGN_PLAN.md:540 (IsPlaceable refuses). |
| 152 | FreeHangingHardened_OneSweep_TakesNothing | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, maxPeel)`, `Assert.False(sawOrb…)` | World/MAP.md:80 (IsGrabbable) and PLANT_SEEDS_PLAN.md:239 ("ungrabbable"). |
| 195 | HardenedNeighbor_DoesNotProtectAdjacentStone | KEEP-DOCUMENTED | - | red | `Assert.True(sawOrb, "The stone half of the pair should still peel out.")` | Weak: code+commit only (74a4321 "fights within, not with"). Red guess: peel mechanics were reworked 2026-12-17 (`PullPointEntity` afeeafd/6ec7a6f, z-layer clod peeling). Either the fixed `4*16` px pull no longer beats seam glue, or this is a real regression; sibling `BlockPeelTests.Painting_CapsGroupAtCapacity` is also red. |
| 232 | LegacyDragRip_SkipsHardenedRock | SUSPECT-STALE | medium | red | `Assert.Equal(before - 11, atRelease)` | Drives the `BlockPeelEnabled=false` legacy rip. Shipped config and code default are both `true` (configs/movement_config.json:105), so the live game never reaches this path. MIX: pins an exact count of 11, which was re-derived at the TS triage (59ddb62). The two "hardened cell still Solid" asserts carry the real rule. Red guess: the 2026-12-17 rip/z-layer change moved the count. |
| 278 | TileTypesCount_MatchesTheEnum | KEEP-INVARIANT | - | no | `Assert.Equal(TileTypes.Count, values.Length)`; contiguous | World/MAP.md:81. Holds for any enum. (The doc's "(6)" is stale: Count is now 17.) |
| 289 | HardenedRock_SavesAsItsOwnAsciiChar | KEEP-DOCUMENTED | - | no | `Assert.Equal('H', StageSaver.TileChar(in t))` | World/MAP.md:27 (H = Hardened in the level txt format). Round-trip contract. The comment "nothing in game generates it" is stale: WorldGenerator now emits Hardened boundary walls (MAP.md:26). |

#### MTile.Tests/Sim/OneBlockTriggerSweepTests.cs — class OneBlockTriggerSweepTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 28 | HoldRight_FromStandstill_DistanceSweep_ReportClaimingState | SUSPECT-VACUOUS | high | skip, §5 | `Assert.True(true)` | Assert-free diagnostic sweep, Skip'ped. BACKLOG §5 row 182 calls it "manual only — not a defect". The skip and the §5 listing exclude it from deletion; it could move to a Zzz harness. |

#### MTile.Tests/Sim/SproutCrushTests.cs — class SproutCrushTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 43 | BreakCell_DestroysAGrowingSprout | KEEP-REGRESSION | - | no | `Assert.True(terrain.BreakCell(1, 2)…)`; `Assert.Empty(terrain.Graph.Growing)` | The comment names the fixed oversight (BreakCell guarded on IsSolid). World/MAP.md:71 ("BreakCell also cancels a Sprouting cell"). |
| 72 | SproutGrowingIntoPinnedBody_IsDestroyed | KEEP-INVARIANT | - | red, §5 | `Assert.True(crushes > 0…)`; `Assert.Equal(0f, MaxOverlap(body, terrain))` | Invariant: a body is never left embedded in a block that grew into it (todo_done.txt:400 "sprout crush"). Red is NOT undiagnosed, as §5 says, but harness rot: spawn `x = 40f` is pre-TS. The body hull (half-width about 5.0 px) spans x 35–45 in column 3, while the sprout is column 2 (x 22–33), so the sprout never touches the body. Fix by deriving x from TileSize. |
| 120 | StaticWedge_DoesNotBreakTerrain | KEEP-INVARIANT | - | no | `Assert.Equal(0, body.SproutCrushCount)`; four pocket walls Solid | Exploit guard: committed tiles are never crushed. Setup is stale: body at (40,40) sits buried inside solid cell (3,3), not in the pocket (2,2) at x/y 22–33. It still exercises "the solver gives up in committed terrain, so nothing breaks", but not the described wedge. |
| 143 | SproutTouchingUnpinnedBody_Survives | SUSPECT-STALE | medium | no | `Assert.Equal(0, crushes)` | Pre-TS pixel geometry: start `(40f, 52f)` is inside floor row 4 (y 44–55), and the body (x 35–45) never touches the sprout cell (2,3) (x 22–33). So "a sprout touching me survives" is not exercised and the pass is vacuous. Rewrite candidate: yes (derive from TileSize). |

#### MTile.Tests/Sim/SproutGraphTests.cs — class SproutGraphTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 41 | Chain_OffSolidAnchor_PromotesOneRingPerLifetime | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileSproutStatus.Growing, n2.Status)` after one tick, etc. | CODEBASE_OVERVIEW.md:321 (two passes: commit the ring, then promote ghosts), World/MAP.md:42-43,70. Relies on the test's `Lifetime = 0.1f` tick being at least SproutLifetime; the comment "Default 0.1s" is stale (now 0.07). |
| 96 | Request_WithTwoSolidNeighbours_GrowsOutOfBothFaces | SUSPECT-STALE | medium | red, §5 | `Assert.Equal(<cell (0,3) centre>, n.VolumeStart(SproutFaces.Left))`; opposing per-face velocities | Asserts the pre-BACKLOG-5.8 per-face volumes. 5.8 made multi-face sprouts emit ONE combined volume (`TileSproutNode.TryCombinedOffset`), and `SproutLiftJumpTests.DiagonalSprout_MovesAsOneDiagonalSquare` pins the new geometry. Red cause is this design change, not "undiagnosed" as §5 says. Velocity also uses the test's 0.1 s against the node's 0.07 s. Rewrite candidate: yes (keep `Faces == Left|Below`, drop the per-face geometry). |
| 118 | Ghost_PromotesSymmetrically_WhenTwoNeighboursFinalizeTogether | KEEP-DOCUMENTED | - | no | `Assert.Equal(SproutFaces.Above \| SproutFaces.Below, mid.Faces)`; symmetric volume centres | OVERVIEW:321 and World/MAP.md:70 ("so shells grow symmetrically"). Opposed faces still use per-face volumes (BACKLOG 5.8). |
| 157 | Request_DedupesAgainstExistingNode | KEEP-DOCUMENTED | - | no | `Assert.Null(second)` | World/MAP.md:42 (rejects already-requested cells). |
| 168 | Request_DedupesAgainstPendingNode | KEEP-DOCUMENTED | - | no | `Assert.Null(dup)` | World/MAP.md:42. |
| 181 | Request_NoCandidateParent_Rejected | KEEP-DOCUMENTED | - | no | `Assert.Null(terrain.TryRequestTile(3, 1))` | World/MAP.md:42 ("Neither: null"). |
| 190 | BreakingLastParent_CancelsSprout_AndPrunesStrandedGhosts | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Empty, …(1, 2))`; `Assert.Empty(terrain.Graph.Pending)` | World/MAP.md:43,45,71 (`DropSupportFor`, `PruneOrphanedGhosts`, BreakCell cancels a Sprouting cell). |
| 215 | BreakingOneOfTwoParents_KeepsSproutGrowingOnTheOther | KEEP-INVARIANT | - | no | `Assert.Equal(SproutFaces.Below, n.Faces)`; finalizes | Support-loss consistency. Holds for any tuning. |
| 232 | GhostsChainedToALiveSprout_SurviveThePrune | KEEP-INVARIANT | - | no | `Assert.Equal(2, terrain.Graph.Pending.Count)` | The prune must not drop ghosts that are still connected. |

#### MTile.Tests/Sim/SproutLiftJumpTests.cs — class SproutLiftJumpTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 85 | SproutLift_CarriesStandingPlayer_SmoothlyOneTile | KEEP-DOCUMENTED | - | no, §5 | `Abs((before-after) - Ts) < 2f`; per-frame `dy < SproutRiseSpeed*Dt + 1.5f` | BACKLOG 5.8 (surface-relative standing). Bounds derive from TileSize and config. Green, but §5 cluster C (BACKLOG:269) still lists it as red: a stale §5 row. |
| 140 | SproutChain_CarriesPlayerContinuously_NoPerBlockBounce | KEEP-DOCUMENTED | - | no | `maxVy < 20f`, `maxBack < 2.5f`, `maxDdy < 1.1f`, not TerrainCarriedState | BACKLOG 5.8 ("the chain test pins the old gravity-fight sawtooth at 1.5px/frame lurch vs 0.82 now"). MIX: 1.1/20/2.5 px are feel bars placed between measured old and new values. |
| 230 | DiagonalGrowth_CarriesPlayerUpAndRight | KEEP-DOCUMENTED | - | red | `sawCarried`; `dx > 6f`; `dy > Ts*0.6f`; ends Standing/Crouched | BACKLOG 5.8 (TerrainCarriedState multi-directional carry). MIX: `dx > 6f` is a px floor. Red and NOT in §5: either new red from the actively tuned anchor servo or a real regression. Worth a triage look. |
| 297 | DiagonalSprout_MovesAsOneDiagonalSquare | KEEP-DOCUMENTED | - | no | `Assert.Equal(new Vector2(speed, -speed), n.VolumeVelocity(face))` | BACKLOG 5.8 (`TryCombinedOffset`, opposed faces fall back to per-face). Pure geometry. Supersedes SproutGraphTests:96. |
| 326 | AggregateCarry_FullVelocity_OncePerMover | KEEP-DOCUMENTED | - | no | `Assert.Equal(diag, TerrainCarriedState.AggregateCarry(body))` | BACKLOG 5.8 ("a pushing contact's FULL surface velocity, deduped per mover"). Pure function. |
| 356 | SingleDiagonalBlock_CarriesSmoothly | KEEP-DOCUMENTED | - | red, §5 | `maxDd < 2.5f`; `dx > 4f && dy > -1f` | BACKLOG 5.8 ("bounded at 0.86px measured (2.5px bar)"). §5 cluster C says the ride dynamics changed (actively tuned). |
| 411 | DiagonalEruptionStream_CarriesPlayerTwentyTilesUpAndRight | KEEP-DOCUMENTED | - | red, §5 | `dx >= 17f*Ts`, `dyPeak >= 17f*Ts`, `carriedRuns <= 3`, `Health > 0` | BACKLOG 5.8 macro ride ("~22 tiles up-and-right", "carried runs: 1"). MIX: the tile-count floors are feature-scale pins. §5 cluster C. Movement-refactor-suspect per owner memory, but the plan text documents it. |
| 513 | JumpOffRisingSprout_InheritsFloorVelocity | KEEP-DOCUMENTED | - | no, §5 (note) | `liftVy < flatVy - SproutRiseSpeed*0.6f`; `flatVy < -50f` | BACKLOG 5.8 ("Jumps already launched source-relative"). §5 mentions it only as "went green". `-50f` is a loose sanity floor. |

#### MTile.Tests/Sim/SproutPushTests.cs — class SproutPushTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 37 | SproutGrowsRight_OutOfUpperLeftCornerStack_PushesPlayerRight | SUSPECT-STALE | high | no | `Assert.True(last.X >= 163.5f…)` | Pre-TS pixel geometry (header: "tile = 16 px, Radius = 9.5"). `TrySpawnSprout(152f, 40f)` now lands in cell (13,3), on the floor and 5 columns from the col-8 stack. The sprout grows UP from the floor, not sideways out of the stack, and the start `(154,52)` is inside the floor row. The sideways-push rule is not exercised; the green is incidental. Rewrite candidate: yes (derive from TileSize as the line-168 test does). |
| 83 | SproutGrowsLeft_OutOfUpperRightCornerStack_PushesPlayerLeft | SUSPECT-STALE | high | no | `Assert.True(last.X <= 156.5f…)` | Same pre-TS geometry: `(168f, 40f)` is cell (15,3), on the floor and away from the col-11 stack. The scenario no longer matches its name. |
| 126 | SproutGrowsRight_WithSmallGap_StillPushesPlayer | SUSPECT-STALE | high | no | `Assert.True(last.X >= 163.5f…)` | Same pre-TS geometry as the line-37 test. The "late-contact swept catch" is not exercised. |
| 168 | SproutGrowsLeft_AgainstRightInput_BlocksAdvance | KEEP-INVARIANT | - | no | `Assert.True(maxX <= faceX - 4f…)` | Non-penetration: a body cannot walk through a growing face. Geometry is TileSize-derived (rebuilt 2026-09-05). The 4 px allowance is body geometry. |

#### MTile.Tests/Sim/SproutSpeedTests.cs — class SproutSpeedTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 22 | Lifetime_IsPerSource_AvalancheFastest_PlaceSlowest | KEEP-DOCUMENTED | - | no | `Assert.True(c.AvalancheSproutLifetime < c.SproutLifetime && c.SproutLifetime < c.PlaceSproutLifetime)` | todo.txt item 2 as of c86fc15 ("faster for avalanche than for normal placement, faster for normal than shift placement"). Reads config. |
| 41 | ChainedColumn_FrontIsContinuous_NoPerCellRounding (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.InRange(frames, ideal - 1f, ideal + 1.5f)` | todo.txt item 2 (c86fc15, overshoot carry to the next tile). `ideal` is computed from the live lifetime. |
| 62 | SnapshotRestore_KeepsAGhostsSource | KEEP-INVARIANT | - | no | `Assert.Equal(SproutSource.Place, ghost.Source)` | Snapshot round trip of a sparse field (World/MAP.md:69 rule). |
| 82 | ChainReach_IsUnlimited_OffYourOwnSprout (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(own, placed)` | todo.txt item 5 (c86fc15, "build distance when building from a tile sprout effectively infinite"). The `own=false` half (a stranger's sprout keeps 2x reach) is code+commit only. |

#### MTile.Tests/Sim/TileMassFieldTests.cs — class TileMassFieldTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 37 | Trickle_GrowsAMound | KEEP-REGRESSION | - | no | `Assert.True(SolidAbove(c) > 1…)` | The header says this was a bug once (bucket brigade). CODEBASE_OVERVIEW.md:315 (threshold, spill cascade). |
| 54 | LumpDeposit_SpendsEveryUnit | KEEP-REGRESSION | - | no | `Assert.True(committed >= 4…)` of a 6-unit lump | The header says this was a bug once (drain loop). `>= 4` of 6 allows spill loss; mildly pinned. |
| 65 | UnsupportedAir_CommitsNothing | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, committed)` | OVERVIEW:315 (an unsupported cell forwards, and only a supported empty cell commits) and World/MAP.md:42. |

#### Batch notes

**Patterns.**
- **Pre-tile-size pixel literals are the main rot in this batch.** The tests still run but no longer test their scenario. The SproutPushTests 1–3 coordinates (152/40, 168/40, start y 52) and all three SproutCrushTests body spawns (x = 40) were authored for TS=16 and a full-width body. At TS=11, with the 0.485-width hull (half-width about 5.0 px), the sprouts land in different cells or never touch the body. Two of these are green by accident (SproutPush 1–3, SproutTouchingUnpinnedBody). One is red for this reason, though §5 calls it undiagnosed (SproutGrowingIntoPinnedBody).
- **The ExposedCorner harness uses `Polygon.CreateRegular(Radius, 6)`, a full-width hexagon (half-width about 10.4 px), not `PlayerCharacter.CreateBodyPolygon()` (about 5.0 px).** "Flush against the wall" geometry in that file is not the live body's. The lip-selection assertions are relative to body bounds, so they stay meaningful, but the "18 px probe covers two tiles" premise is about a body the game no longer has.
- **The machinery is live, except in three places.** Everything eruption-related here drives the live `BlockPaintAction` release-time upgrade and `BlockEruptionHelpers`; no test touches EruptionPlanner, MassBallPlanner, BlockEruptionAction or BlockBurstAction. The stale paths are:
  - the legacy drag-rip (flag off in the shipped config);
  - `ExposedLowerCornerChecker` (dead per Character/MAP.md:95);
  - the TS=16 sprout geometry.
- **Charged-block tests are well anchored.** BACKLOG 3.12/3.14/3.15 document every claim. Two rules are code-comment-only: the release-gate discharge (ChargedBlockUseTests:283) and the cap scaling (ChargedBlockUseTests:311).

**Doc contradictions / stale docs.**
- BACKLOG 3.12 says `EruptRecruitRadiusTiles` (4.5). The code is `EruptRecruitRadiusPx = 72f` (BuildActions.cs:809), which is 6.5 tiles at TS=11.
- BACKLOG §5 cluster C lists `SproutLift_CarriesStandingPlayer_SmoothlyOneTile` as red, but it is green today. The same cluster calls `SproutGraphTests.Request_WithTwoSolidNeighbours…` and `SproutCrushTests.SproutGrowingIntoPinnedBody…` "undiagnosed". Diagnoses:
  - The first contradicts BACKLOG 5.8's combined-volume change.
  - The second is a pre-TS spawn x that misses the sprout column.
- World/MAP.md:9,81 say `TileTypes.Count` is 6; it is 17.
- HardenedBlockTests:286 says "nothing in game generates" Hardened; WorldGenerator's boundary walls do (MAP.md:26).
- CODEBASE_OVERVIEW.md:173 lists the cell types as `Stone | Dirt | Sand | Foam`, which is stale. CODEBASE_OVERVIEW.md:189 says the sprout graph is "first parent to finalize promotes a child … Used by … the eruption planner", which contradicts its own :321 (no parent edges, planner deleted).
- Code default Hardened MaxHP is 20 (10x Stone's 2.0); the JSON is 120 (10x Stone's 12). The ratio is consistent.

**Possible real bugs / emergent behaviour papered over.**
- **`HardenedBlockTests.HardenedNeighbor_DoesNotProtectAdjacentStone` is red and not in §5.** Peel/PullPointEntity was reworked 2026-12-17 (z-layer clod peeling), and `BlockPeelTests.Painting_CapsGroupAtCapacity` is also red. Possibly a hardened cell now anchors or shields its neighbour's peel group, or the fixed `4*16` px pull no longer suffices. Worth a bug-sweep look.
- **`SproutLiftJumpTests.DiagonalGrowth_CarriesPlayerUpAndRight` is red and not in §5** (its siblings are). Either a new carry regression or an unrecorded tuning drift.
- **The sprout-crush invariant is currently untested.** SproutGrowingIntoPinnedBody never wedges the body, so a real wedge bug could hide behind the red.

**Helpers a deletion would orphan.**
- Deleting SproutPushTests 1–3 leaves `ChunkMap.TrySpawnSprout` with one caller, SproutPushTests:193; it has no non-test caller.
- Deleting both LowerCorner tests leaves `ExposedLowerCornerChecker` / `EnvironmentContext.TryGetExposedLowerCorner` with no test or sim caller. That is dead code, and a deletion candidate in its own right.
- `WorldCoords` (FoamDecayTests.cs:80) is used only by FoamDecayTests.
- Deleting LegacyDragRip_SkipsHardenedRock leaves the hardened skip in `PullPointEntity.RipBlocks` covered by nothing in this batch; `BlockPeelTests.FlagOff_LegacyDragRip_StillWorks` still drives the rip.


### Batch F: terrain layers, fluids, living root / rot / lava, forest trunks, creative layer, terrain rollback, terrain render

Classifier: read-only. Red/skip status comes from `.sweepscratch/red.txt` and `skipped.txt`. Only one method in this batch is red, and none is skipped. No method name appears in BACKLOG.md §5.
Main rule source: `Plans/TODO_GROUP_D_PLAN.md` (the plan). D1–D9 are its locked decisions. The other sections cited are §2.x, §4, the Phase 1–6 test lists, and the "Campaign log".
Other sources: `World/MAP.md:60` (z layers), `Drawing/MAP.md:17,20,110`, and `todo.txt:14-18,30` (living root, rot, thorn art, stone blend, lava, swimming).
Commit `27c5260` ("Group D polish") changed several plan decisions in code. Its commit message is the only record of those changes. Tests that follow it are marked "code+commit only".

#### MTile.Tests/Drawing/TerrainLayerRenderTests.cs — class TerrainLayerRenderTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 30 | EdgeFlags_CountOnlySameLayerNeighbours | KEEP-DOCUMENTED | - | no | `Assert.Equal(L \| R, LayerEdgeFlags(f, 5, 6, Background))` | Drawing/MAP.md:17 "Neighbour flags are same-layer only"; plan §2.7 Phase 3b "Ink flags per layer" |
| 52 | EdgeFlags_JoinAcrossChunkBorders | KEEP-INVARIANT | - | no | `Assert.Equal(0, LayerEdgeFlags(f, 15, 3, Foreground) & R)` | Contours must not break at a chunk seam |
| 67 | EdgeFlags_UnloadedChunkIsNotOutlined_LoadedEmptyChunkIs | KEEP-DOCUMENTED | - | no | `Assert.NotEqual(0, LayerEdgeFlags(f, 3, 15, Background) & B)` | Drawing/MAP.md:17 "unloaded = solid"; plan Phase 3b "count unloaded chunks as solid" |
| 79 | ChunkLayerFlags_MarkOnlyChunksHoldingThatLayer | KEEP-DOCUMENTED | - | no | `Assert.False(f.ChunkHasLayer(new Point(1, 0), LayerFront))` | Drawing/MAP.md:20 per-chunk bits for `AnyLayer`/`ChunkHasLayer` early-outs |
| 104 | Canopy_ShadesTheGroundBelow_TrunkAlmostNot | KEEP-DOCUMENTED | - | no | `Assert.True(l < b)`; `b - t < (b - l) / 3f` | Plan §2.7 "Lighting Decoupling" (canopies cast shade). MIX: the `/3f` ratio pins LeafShade 0.95 against TrunkShade 0.99 (TerrainLayerLook.cs:50-51) |
| 129 | Canopy_ThickCrownNeverDarkensTheBackWallInput | KEEP-DOCUMENTED | - | no | `Assert.True(c.LightAt(x, y) >= BackWallRenderer.DarkStart)` | Plan Phase 3b "Canopies can still go dark enough for back wall"; Drawing/MAP.md:20; reads CanopyFloor/DarkStart |
| 159 | NoLayerBlocks_ZeroShadingIsThePlainSkyLightFormula | KEEP-INVARIANT | - | no | `Assert.Equal(f.ShadeAt(x, y), g.ShadeAt(x, y))` | z = 0 shading unchanged when no layer blocks are present (Drawing/MAP.md:110) |
| 185 | LayerShade_OpenAirIsTheAirsLight_NotTheSolidTileFormula | KEEP-DOCUMENTED | - | no | `Assert.Equal(g.ShadeAt(20, 30), g.LayerShadeAt(20, 30))` | Plan Phase 3b "Layer shading needs its own function"; Drawing/MAP.md:20 "air's own light in open cells" |
| 206 | Damage_NeverMakesALayerTileMoreOpaque | KEEP-DOCUMENTED | - | no | `Assert.Equal(clean.A, hurt.A)` | Plan Phase 3b "Damage before alpha" and "Flat fallback"; BackTint matches BgBrightness/BgDesaturate in §2.7 |

#### MTile.Tests/Drawing/TerrainLeafAlphaTests.cs — class TerrainLeafAlphaTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 29 | LeavesPng_IsRgbaWithAiryOpeningsAndTranslucentClumps | SUSPECT-PINNED-NUMBER | medium | red | `Assert.True(open / n is > 0.15f and < 0.45f)` (got 7.8%) | Pins pixel statistics of an art asset. The owner's polish commit 27c5260 repainted leaves.png ("polygon-dappled translucent leaves"), so the openings fell from the plan D4 target (~25–30%) to 7.8%. Red because a pinned number moved, not a code regression. Rewrite candidate: yes (keep the RGBA, partial-alpha-share and leaf-green-average checks; drop the opening-share band or let the owner restate D4) |
| 53 | AlphaWeightedAverage_IgnoresTransparentTexels_AndIsSafeWhenAllClear | KEEP-INVARIANT | - | no | `Assert.Equal(new Color(0, 150, 0, 255), AlphaWeightedAverage(data))` | Pure-function contract; also plan D4 (alpha-weighted Average) |
| 73 | Premultiply_LeavesOpaqueTexelsBitIdentical_AndScalesTranslucentOnes | KEEP-DOCUMENTED | - | no | `Assert.Equal(opaque.PackedValue, Premultiply(opaque).PackedValue)` | Plan D4 / §2.7 WriteSlot: "Opaque textures remain bit-for-bit identical" |

#### MTile.Tests/Sim/TerrainBlendAndThornTests.cs — class TerrainBlendAndThornTests — 6 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 121 | CanBlendBoundary_IsSymmetricAndNeverBlendsSameMaterial | KEEP-INVARIANT | - | no | `Assert.Equal(CanBlendBoundary(a, b), CanBlendBoundary(b, a))` | Symmetry and irreflexivity of a pair predicate |
| 150 | CanBlendBoundary_AllowsNaturalGeologicalTransitions (Theory x13) | SUSPECT-ASSUMED-DESIGN | medium | no | `Assert.True(ChunkRenderer.CanBlendBoundary(a, b))` | Copies the switch at ChunkRenderer.Ink.cs:124-136 row for row. todo.txt:17 names only "stone/dirt, dirt/sand, etc"; the other 11 pairs are a look choice nobody wrote down |
| 177 | CanBlendBoundary_RejectsArtificialFoliageAndSameMaterialPairs (Theory x20) | SUSPECT-ASSUMED-DESIGN | medium | no | `Assert.False(ChunkRenderer.CanBlendBoundary(a, b))` | Same-material rows duplicate the invariant above. The rest (e.g. Stone/Obsidian blends but Dirt/Obsidian must not; Stone/Hardened) are an undocumented look choice |
| 184 | InteriorSeamScale_SoftensBlendedBoundariesAndCohesiveStoneSeams | SUSPECT-PINNED-NUMBER | medium | no | `Assert.InRange(blended, 0.15f, 0.40f)`; `Assert.InRange(stone, 0.40f, 0.75f)` | Bands around private consts 0.28/0.52 (ChunkRenderer.Ink.cs:36-37). Rewrite candidate: yes (keep only `blended < stone < crisp == 1`) |
| 202 | MossStoneTexture_Is512SeamlessRgbWithCohesiveCalmContrast | SUSPECT-PINNED-NUMBER | medium | no | `Assert.InRange(p50 - p01, 16f, 35f)` | Contrast band on an art asset (todo.txt:17 says only "more cohesive"). MIX: the seamless-wrap check is a real tiling invariant. Rewrite candidate: yes (keep wrap and size, drop the contrast band) |
| 233 | SurfaceThornAtlases_AreValid1408x128RgbaWithBoldSpikesAcrossAll11Slots | SUSPECT-PINNED-NUMBER | medium | no | `Assert.True(baseFill[s] >= 0.25f, ...)`; `accFill[s] >= 0.08f`; `>= 0.40f` | Coverage floors on art (todo.txt:16 "more easily visible … obviously spiky" gives no numbers). MIX: the slot dims from ThornArt consts, the 2px margin and non-empty slots are legitimate atlas invariants. Rewrite candidate: yes (keep the layout and margin checks, drop the fill floors) |

#### MTile.Tests/Sim/TerrainCreativeLayerTests.cs — class TerrainCreativeLayerTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 32 | Materials_StampOnTheirDefaultLayer_AndStack | KEEP-DOCUMENTED | - | no | `Assert.Equal("Wood/Dirt/Leaves/0", Cell(m, 1, 1))` | Plan D3 (CreativeMode auto-places by material default) |
| 46 | Erase_PeelsTopFirstOneLayerPerStroke_ThenWater | KEEP-DOCUMENTED | - | no | `Assert.Equal("Wood/Stone/-/0", Cell(m, 1, 1))` | World/MAP.md:60 "CreativeMode erase peels one layer per cell per stroke (`EditorEraseTop`, then fluid)"; plan Phase 2b departures |
| 73 | Undo_RestoresEveryLayerTheStrokeTouched | KEEP-DOCUMENTED | - | no | `Assert.Equal(start, Cell(m, 3, 3))` | World/MAP.md:60 "its undo records all three layers"; plan §2.4 |
| 113 | SavedForestStage_LoadsBackWithIdenticalLayers | KEEP-INVARIANT | - | no | `Assert.Equal(TileChar(c.BackTiles[..]), TileChar(lc.BackTiles[..]))` | Save/load round trip (plan §2.4 #BG/#FG). Mild pin: `back > 20 && front > 50` tree counts |

#### MTile.Tests/Sim/TerrainFluidTests.cs — class TerrainFluidTests — 20 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 33 | Source_OnAFloor_SpreadsSevenCellsEachWay_AndSettles | KEEP-DOCUMENTED | - | no | `Assert.Equal(Fluid.MaxStrength - d, Strength(...))` | Minecraft-style water (todo_done.txt:36; Fluids.cs header). Reads MaxStrength. Weak: the rule lives in code + todo only |
| 50 | RemovingTheSource_DriesTheFlow | KEEP-INVARIANT | - | no | `Assert.Equal(Fluid.None, c.GetCellFluid(x, 9))` | Flow with no source must drain; no leaked active cells |
| 62 | Source_InMidAir_FallsOneWide_ThenSpreadsFromTheLanding | KEEP-DOCUMENTED | - | no | `Assert.Equal(Fluid.None, c.GetCellFluid(21, 3))` | Minecraft fall rule (todo_done.txt:36). Weak (code+todo) |
| 82 | Source_NearADropOff_FlowsOnlyTowardTheCloserDrop | KEEP-DOCUMENTED | - | no | `Assert.Equal(Fluid.None, c.GetCellFluid(19, 9))` | Minecraft slope search (code-only `SlopeSearchDistance`). Weak |
| 101 | BreakingFloor_WithinSlopeRange_RedirectsExistingFlow | KEEP-DOCUMENTED | - | no | `Assert.Equal(Fluid.None, c.GetCellFluid(19, 9))` | Same slope rule, applied after a terrain edit. Weak |
| 119 | LakeRimBreach_SpillsOutOfSourcePool | KEEP-DOCUMENTED | - | no | `Assert.Equal(7, Strength(c.GetCellFluid(15, 8)))` | Minecraft spread from source. Weak |
| 139 | DrainingFlow_DecaysMonotonicallyWithoutOscillation | KEEP-INVARIANT | - | no | `Assert.True(cur <= prev[x], "bounced UP")` | No oscillation while draining (likely also a regression) |
| 167 | FlowVector_PointsDownstream_AndDownWaterfalls_AndZeroInCalmLake | KEEP-INVARIANT | - | no | `Assert.Equal(Vector2.Zero, GetFlow(c, 6, 9))` | Flow direction is geometric; a calm pool has zero flow |
| 187 | StageSaver_RoundTripsWaterSources_AndDropsFlowingCells | KEEP-INVARIANT | - | no | `Assert.True(Fluid.IsSource(reloaded...GetCellFluid(5, 5)))` | Save/load round trip |
| 241 | IdlePlayerInLake_HoversWithNeutralBuoyancy | KEEP-DOCUMENTED | - | no | `Assert.True(MathF.Abs(frames[^1].Y - startY) < 1f)` | todo.txt:30 "hover in water with neutral buoyancy"; plan §3.2 and §4.5 (renamed test) |
| 261 | HoldingUpInLake_SwimsUpward_AndTreadsAtSurface | KEEP-DOCUMENTED | - | no | `Assert.True(endY < startY - 3 * TileSize)` | Plan D7 "Up = swim up"; Phase 5 list. MIX: the steady-tread `< 1f` band |
| 289 | HeldBankHop_FromAnIdleSurfaceFloat_LandsOnTheBank | KEEP-DOCUMENTED | - | no | `Assert.Equal(nameof(WaterJumpState), frames[450].State)` | Plan Phase 5 "A held bank hop from an idle surface float lands on a 1-tile bank" |
| 315 | FlowingStream_PushesIdleBodyDownstream | KEEP-DOCUMENTED | - | no | `Assert.True(body.Position.X > startX + TileSize)` | Plan §3.2 :393 "Water currents still push hovering swimmers smoothly downstream" |
| 337 | Waterfall_PushesDownward_YetHoldingUpClimbsIt | KEEP-DOCUMENTED | - | no | `Assert.True(climbFrames[^1].Y < startY - 3 * TileSize)` | Plan Phase 5 "`Up` climbs waterfalls"; §3.2 :393 |
| 371 | FallingIntoShallowWater_BreaksFallWithZeroCrushDamage | KEEP-DOCUMENTED | - | no | `Assert.Equal(player.MaxHealth, player.Health)` | Code only: FluidForces.cs:41,168 "1-tile-deep water breaks a fall before crush damage" |
| 403 | ProjectileInWater_SlowsDownWithoutFloatingUpward | KEEP-DOCUMENTED | - | no | `Assert.True(body.Velocity.Y > 0f)`; `vx < 150f` | Code only: `FluidResponse.Projectile` (FluidForces.cs:145). Mild pin on vx |
| 424 | ABlock_DisplacesWater_AndAGapBetweenSources_Heals | KEEP-DOCUMENTED | - | no | `Assert.True(Fluid.IsSource(c.GetCellFluid(20, 9)))` | Minecraft infinite-source rule. Weak (code+todo) |
| 438 | FluidWrites_RollBackThroughTheJournal | KEEP-INVARIANT | - | no | `Assert.Equal(mid, c.ChecksumTerrain())` | Rollback |
| 472 | ForestLake_HasALake_AndAWaterfallThatReachesIt | KEEP-DOCUMENTED | - | no | `Assert.True(Fluid.IsFalling(c.GetCellFluid(x1, y)))` | Stage feature read from `gen.Config`; World/MAP.md:60 lake feature; plan §2.7 Lake |
| 511 | ForestLake_StepsDeterministically_AcrossASnapshotRestore | KEEP-INVARIANT | - | no | `Assert.Equal(a, sim.Checksum())` | Determinism |

#### MTile.Tests/Sim/TerrainForestTrunkTests.cs — class TerrainForestTrunkTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 63 | GeneratedTrunks_CanBeClimbedByRepeatedJumps | KEEP-DOCUMENTED | - | no | `Assert.True(stuck.Count == 0, "could not climb: ...")` | Plan D5 (jump-climb); Phase 4 list; Campaign log "all 7 clear trunks … can be climbed". Mild pins `trees.Count >= 5`, `ClimbRows - 4` |
| 92 | Walking_IsNotBlockedOrGrabbedByTrunks | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain(nameof(ZTrunkSlideState), states)` | Plan Phase 4 "runs freely past -1 trunks without getting snagged"; D1 (only mid blocks) |

#### MTile.Tests/Sim/TerrainGroupDShowTests.cs — class TerrainGroupDShowTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 15 | ShowcaseStages_RegisterAndSpawnCleanly | KEEP-INVARIANT | - | no | `Assert.True(MathF.Abs(sim.Player.Body.Velocity.Y) < 5f)` | Real `Stages.Get` boot path: stage registers, players live and settle (not spawned in the air or inside the floor) |
| 39 | AllFiveStations_HaveExpectedLayersWaterAndWaterfall | SUSPECT-SNAPSHOT | medium | no | `Assert.True(c.IsSolidCell(20, 40, TileZLayer.Foreground))` … ~35 golden coordinates | Golden cell coordinates of a hand-built QA showcase stage; any layout edit breaks it. MIX: "waterfall must not flood Station 4" is a real stage property worth keeping as a smaller test |
| 95 | GroupDShow_IsDeterministicAcrossSnapshotsAndFreshBuilds | KEEP-INVARIANT | - | no | `Assert.Equal(live[f], got)` | Determinism / rollback |

#### MTile.Tests/Sim/TerrainLayerBuildTests.cs — class TerrainLayerBuildTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 55 | PaintOverTrunk_PaintsMidBlocksInsteadOfCharging | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, peakCharge)`; `Assert.Equal(TileType.Dirt, terrain.GetCellType(4, 2))` | Plan §2.4 "IsCursorInSolid … paints cleanly onto z = 0 … instead of falsely triggering eruption charge" |
| 89 | Deposit_DirtLandsOnMidOverTrunkAndBehindLeaf | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Leaves, m.GetCellType(3, 0, Foreground))` | Plan §2.4 Deposit forwards layer; World/MAP.md:60 TileMassField |
| 111 | Deposit_LeavesUseTheFrontLayer | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Leaves, m.GetCellType(2, 3, Foreground))` | Plan D3 and D8 "DepositAt's 'is this cell free' test must use the target layer". MIX: `Deposit(...) == 0` pins the quarter-share mass detail |
| 128 | Wood_CannotBePlacedByAnyBuildPath | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, committed)`; `Assert.Equal(TileType.Dirt, p.ActiveBlockType)` | Plan D9 "IsPlaceable(Wood) returns false, so nothing (e.g. StartingBlockType) can select it"; World/MAP.md:60 |

#### MTile.Tests/Sim/TerrainLayerCombatTests.cs — class TerrainLayerCombatTests — 15 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 42 | Attack_WeakHitStopsAtTheLeaf_StrongHitCarriesIntoTheDirt | KEEP-DOCUMENTED | - | no | `Assert.Equal(extra, strong.Damage.Get(2, 2), 3)` | Plan D2 cascade; reads MaterialStrengths |
| 70 | Attack_LayerBlocksInOpenAir_AreHit_AndOccludeNothing | KEEP-DOCUMENTED | - | no | `Assert.True(TileReach.SegmentClear(m, ...))` | Plan §2.5 "SegmentClear remains strictly z = 0"; World/MAP.md:60 |
| 88 | Attack_LeafInFrontOfBuriedGround_OpensNoPathIntoIt | KEEP-DOCUMENTED | - | no | `Assert.True(m.IsSolidCell(2, 2), "the buried dirt must survive")` | World/MAP.md:60 "a leaf never opens a path into buried ground"; plan §2.5 TileReach |
| 119 | Blasts_ClearEveryLayerOfAStackedCell | KEEP-DOCUMENTED | - | no | `Assert.False(m.IsSolidCell(5, 6, z), ...)` | Plan D2 "leaves never armor dirt"; MAP:60 (TNT, charged blast and disc all use DamageCellStack) |
| 160 | Bounce_TrunkBouncesLikeWood_LeafBrokenInFrontOfStoneBouncesOffTheStone | KEEP-DOCUMENTED | - | no | `Assert.Equal(want.X, got.X, 3)` (want = `TileRecoil(..., RestitutionFor(Wood))`) | Plan D6 and §2.5 weapon bounce; numbers come from HitResolver and MaterialStrengths |
| 192 | Bounce_LeavesNeverBounce_AndWeakLeafHitDoesNotStealStoneBounceOnNextFrame | KEEP-DOCUMENTED | - | no | `Assert.Equal(Vector2.Zero, Apply(leaf, Bounce(...)).PeekRecoil(10))` | Code+commit only (27c5260 "skip leaf weapon bounce"). CONTRADICTS plan D6 (leaves bounce at Restitution 0.10). The dedupe-latch half is a regression guard |
| 276 | TerrainStrike_SkipsLeaves_AndDoesNotStealBestStrikeFromStoneOrWood | KEEP-DOCUMENTED | - | no | `Assert.Empty(strikes)`; `strikes[0].pos.X >= 2f * T` | Code+commit only (27c5260 "skip leaf … rock sparks"). MIX: the bestStrike-stealing check is a regression guard |
| 326 | DamageCellStack_ZeroDamage_ReturnsFalse_RecordsNoDamage_AndTriggersNoRecoil | KEEP-REGRESSION | - | no | `Assert.Empty(m.Damage.Damaged)` | 27c5260 "DamageCellStack <= 0 guard"; no ghost entries |
| 350 | CanRequestTile_ReturnsTrue_ForOpenMidOverWoodOrLeafAnchor | KEEP-REGRESSION | - | no | `Assert.True(m.CanRequestTile(5, 5))` | 27c5260 "CanRequestTile anchor check" (must agree with TryRequestTile; plan §2.4 anchor) |
| 370 | ImpactCrater_IgnoresTheLeavesInFrontOfTheGround | KEEP-DOCUMENTED | - | no | `Assert.True(m.IsSolidCell(4, 4, Foreground), ...)` | Plan §2.5 list (ImpactSpringField z = 0 only); MAP:60 |
| 387 | SiegeLance_ShredsLeaves_WithoutSpendingItsBudget | KEEP-DOCUMENTED | - | no | `Assert.Equal(bare[j].Broken, leafy[j].Broken)` | Plan §2.5 SiegeBlast "shreds overlapping +1 leaves without spending stone-penetration budget" |
| 466 | Peel_IgnoresLeavesAndWood_PeelsMidDirtFromStackedCell | KEEP-DOCUMENTED | - | no | `Assert.Empty(second)`; `"+1 leaf must stay intact"` | Code+commit only (27c5260 "revert clod peeling to z = 0 only"). CONTRADICTS plan D8 (clods pull trunks and leaves, topmost first) |
| 498 | Peel_MidDirtGround_PeelsCleanlyThroughOverhangingLeavesAndTrunk | KEEP-DOCUMENTED | - | no | `Assert.True(map.IsSolidCell(11, 10, Foreground), ...)` | Code+commit only (27c5260); contradicts D8 like the row above |
| 529 | Peel_BareLeavesOrWood_NeverHijacksOpponentGrab (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain("BlockGrabAction", seen)`; `Assert.True(victimGrabbed)` | Code+commit only (27c5260). Answers the plan's open "Decisions needed: grabs under a tree … near miss now pulls leaves", but the plan was never updated |
| 573 | LegacyRip_HarvestsMidOnly_LeavesAndWoodUntouched | KEEP-DOCUMENTED | - | no | `Assert.True(map.IsSolidCell(11, 10, Foreground))` | Code+commit only (z = 0-only peel). The legacy path is still reachable via `BlockPeelEnabled=false` |

#### MTile.Tests/Sim/TerrainLayerRollbackTests.cs — class TerrainLayerRollbackTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 83 | LayeredFight_RolledBackEveryFrame_MatchesTheUntouchedRun | KEEP-INVARIANT | - | no | `Assert.True(sim.Checksum() == sums[f], ...)` | Rollback determinism (plan §4.1). Also asserts `DoesNotContain(TileType.Leaves, clods)`, which follows the z = 0-only peel revert |

#### MTile.Tests/Sim/TerrainLivingRootRotLavaTests.cs — class TerrainLivingRootRotLavaTests — 13 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 56 | LivingRoot_PersistsOnBreak_AdvancesRegenProgress_AndRestoresOriginalMaterial | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Brick, c.GetCellType(5, 10))` | todo.txt:14 "vine overlay should remain, and it should rapidly … regenerate the broken block"; reads DefaultRegenFrames |
| 107 | LivingRoot_RespectsCustomPerCellAndDefaultRegenFrames | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Solid, c.GetCellState(4, 10))` at frame 10 | todo.txt:14 "regeneration speed should be tunable". Sets its own frames, no pin |
| 137 | LivingRoot_CancelsConflictingSprout_WhenRegenerating | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.Equal(TileType.Dirt, c.GetCellType(5, 10))` (sprout overridden) | Root regen beating a player's in-progress sprout is not written anywhere (todo.txt:14 is silent). MIX: the no-leaked-ownership/sprout part is invariant-like |
| 160 | RotOverlay_SparesNaturalTerrain_AndRapidlyDestroysPlacedBlocksAndStacks | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Empty, c.GetCellState(10, 7))` | todo.txt:15 "blocks placed on top of rot-infested blocks … rapidly destroyed". MIX: `Tick(c, 18)` + `pMid > 0.4f && < 0.6f` pins InitialDecayFrames = 36 (use DecayFrames/2). Transitive spread to the side block (11,9) is not documented |
| 209 | LivingRootAndRot_ComposeSimultaneouslyOnSameCell | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Solid, c.GetCellState(12, 10))` after rot window | todo.txt:15 "rot and living root should be able to apply to a block simultaneously" |
| 246 | Lava_FollowsWaterGeometry_AtStrictlySlowerSpeed | KEEP-DOCUMENTED | - | no | `Assert.True(Fluids.LavaStepFrames > Fluids.StepFrames)` | todo.txt:18 "lava as a direct copy of water with slower propagation rules"; uses the step constants |
| 285 | Lava_MidAirFallsOneWide_AndSlopeSeeksCloserDropOff | KEEP-DOCUMENTED | - | no | `Assert.Equal(Fluid.None, slope.GetCellFluid(19, 9))` | todo.txt:18 (same rules as water) |
| 311 | AsciiTerrain_PercentPlacesLavaSource_AndLavaWaterDoNotOverwriteEachOther | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.True(Fluid.IsWater(c.GetCellFluid(2, 8)))` "never overwrite each other" | The `%` parse is an API contract. "Lava and water never interact" is undocumented (Minecraft-style lava, todo.txt:36, would make stone/obsidian) |
| 332 | PlayerInLava_SwimsAndTakesRapidBurnDamage_UntilEscapingOrDying | KEEP-DOCUMENTED | - | no | `Assert.Equal(afterFirstTick, sim.Player.Health, 4)` | todo.txt:18 "swimmable, but … rapidly damage the player"; reads LavaDamagePerTick/IntervalFrames. Mild pin: death within 160 frames |
| 391 | EntityInLava_BurnsRapidly_WhileRootedEntityIsImmune | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.Equal(5.0f, rooted.Health)` | The rooted-immunity rule is code-comment only (Simulation.cs:814-818); todo.txt:18 mentions only the player. Victim HP 1.2 dying in 60f pins the burn rate |
| 415 | SnapshotRestore_MidRegenMidDecayMidLavaFlowAndBurn_ReplaysBitForBit | KEEP-INVARIANT | - | no | `Assert.Equal(expected[i], sim.Checksum())` | Rollback determinism |
| 494 | DenseChunkAttributes_LargeScale_ZeroIdleSnapshotCopy_AndExactJournalRewind | KEEP-INVARIANT | - | no | `Assert.Equal(snapChecksum, c.ChecksumTerrain())`; `Assert.Null(snap.LivingRoots)` | Journal rewind, hash parity, zero-copy idle capture |
| 580 | DenseTerrainCapture_PreservesFlagsRegenAndMultiLayerDamageAcrossScrubbing | KEEP-INVARIANT | - | no | `Assert.Equal(hashA, c.TerrainHash)` | Dense capture round trip |

#### MTile.Tests/Sim/TerrainMenuStageTests.cs — class TerrainMenuStageTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 21 | MenuStage_HasOneTree_AndThePlayerStandsBesideIt | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, midTree)`; `Assert.InRange(px, MenuTreeX + 3, MenuTreeX + 9)` | Plan §4.5 names this test ("point them at the -1/+1 layers"); D1. Mild stage pin: player within 3..9 cells of the tree; counts `wood > 20 && leaves > 60` |

#### MTile.Tests/Sim/TerrainRollbackTests.cs — class TerrainRollbackTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 110 | BuildingAndAvalanches_StayDeterministic_UnderRollbackAndSnapshotRoundTrip (Theory x7) | KEEP-INVARIANT | - | no | `Assert.True(refSigs[f - f0] == Sig(b), "rollback desync ...")` | Rollback and round-trip determinism; the coverage asserts guard against a quiet pass. Phase 2's comment "block burst into air" is stale (BlockBurstAction removed 2026-11-13), but no assertion depends on it |

#### MTile.Tests/Sim/TerrainZLayerTests.cs — class TerrainZLayerTests — 22 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 59 | ThreeLayersStackInOneCell_TopIsForeground | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileZLayer.Foreground, top)` | Plan D1, §2.4 TryGetTopSolid / EditorEraseTop |
| 90 | MidOnlyCell_HardenedTop_IsNotGrabbable | KEEP-DOCUMENTED | - | no | `Assert.False(m.TryGetTopGrabbable(1, 1, out _, out _))` | Plan D8 "returns false if that block isn't grabbable" |
| 99 | WoodAndLeaves_RouteToTheirLayers_AndAreRefusedOnMid | KEEP-DOCUMENTED | - | no | `Assert.False(TileTypes.IsPlaceable(TileType.Wood))` | Plan D9 and §2.4; World/MAP.md:60 `AllowedOn` |
| 123 | BackLayerSprout_GrowsOnItsLayer_AndNeverCollides | KEEP-DOCUMENTED | - | no | `Assert.False(WorldQuery.IsSolidAt(m, c.X, c.Y))` | Plan §2.2 "CRITICAL … skip Graph.Growing nodes where Layer != Mid"; MAP:60 |
| 164 | SameCellAnchor_HoldsSprout_AndCancelsItWhenTheAnchorBreaks | KEEP-DOCUMENTED | - | no | `Assert.Empty(m.Graph.Growing)` | Plan §2.4 cross-layer anchor ("visual Faces must not count as support") |
| 190 | SameCellAnchor_MovesToAnotherSolidLayer | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileZLayer.Background, leaf.AnchorLayer)` | Plan Campaign log Phase 1: anchor "moves to another solid layer before the sprout is cancelled" |
| 205 | MidSprout_AnchoredOnTrunk_GrowsAndCancelsWithTheTrunk | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileZLayer.Background, dirt.AnchorLayer)` | Plan §2.4 (z = 0 block on a -1 trunk) |
| 220 | BreakingForeground_LeavesMidSideTablesAlone | KEEP-DOCUMENTED | - | no | `Assert.True(m.Charge.IsCharged(X, Y))`; `Assert.True(m.Rot.Has(X, Y))` | Plan §2.5 "Breaking a -1/+1 cell … must NOT touch the z = 0 tables"; MAP:60 |
| 256 | HarvestOffMid_NeverCarriesCharge | KEEP-DOCUMENTED | - | no | `Assert.False(charged)` | Plan §2.2 (TileCharge is z = 0 only) |
| 269 | FoamOnALayer_ExpiresOnThatLayerOnly | KEEP-DOCUMENTED | - | no | `Assert.True(m.IsSolidCell(5, 5))` after foam expiry | Plan §2.2 FoamDecay keyed `(gtx, gty, z)`; reads DefaultLifetime |
| 286 | WeakHit_StopsAtTheLeaf | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, m.Damage.Get(5, 5))` | Plan D2 |
| 301 | StrongHit_BreaksTheLeaf_AndCarriesTheRestIntoDirt | KEEP-DOCUMENTED | - | no | `Assert.Equal(extra, m.Damage.Get(5, 5), 3)` | Plan D2 and the §2.5 summary |
| 326 | StackHit_ThornReinforcesMidOnly_AndCapAndReachStopIt | KEEP-DOCUMENTED | - | no | `Assert.Equal(extra * ThornPatches.ReinforceDamageScale, ...)` | Plan §2.5 (effectiveScale for Mid only; per-layer cap); MAP:60 midReachable |
| 358 | StackHit_OnAMidOnlyCell_MatchesDamageCell | KEEP-INVARIANT | - | no | `Assert.Equal(a.ChecksumTerrain(), b.ChecksumTerrain())` | Equivalent to the legacy path |
| 408 | IncrementalTerrainHash_MatchesRecompute_AfterEditsOnAllLayers | KEEP-INVARIANT | - | no | `Assert.Equal(live, m.TerrainHash)` | Hash parity |
| 418 | EmptyLayers_AddNothingToTheHash_AndTheLayerIsPartOfIt | KEEP-INVARIANT | - | no | `Assert.NotEqual(a.TerrainHash, b.TerrainHash)` | Hash contract (plan §2.2 layer salt) |
| 437 | JournalRewind_RestoresEveryLayerBitForBit | KEEP-INVARIANT | - | no | `Assert.Equal(sig, Sig(m))` | Journal rewind |
| 467 | ChecksumTerrain_SeesNonMidSideTables | KEEP-INVARIANT | - | no | `Assert.NotEqual(a.ChecksumTerrain(), b.ChecksumTerrain())` | Checksum coverage |
| 477 | DenseCapture_ScrubsBothWays_AndNullLayersClear | KEEP-INVARIANT | - | no | `Assert.False(m.IsSolidCell(2, 2, Background))` after restoring empty | Plan §2.2 "restoring null must CLEAR the live layer" |
| 527 | ChunkFile_StackedCells_RoundTripThroughLayerSections | KEEP-DOCUMENTED | - | no | `Assert.Contains("#BG", text)`; `SameLayers(chunk, loaded)` | Plan §2.4 Level Serialization |
| 555 | ChunkFile_UnstackedTreesStayInTheSingleGrid | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain("#", text)` | Plan §2.4 (sections only when stacked or off the default layer) |
| 582 | ChunkFile_LegacyGridLoadsAsBefore | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Wood, m.GetCellType(2, 13, Background))` | Plan §2.4 "100% backward compatible … W routes to BackTiles" |

#### Batch notes

**Totals:** 104 methods.

| Category | Count |
|---|---|
| KEEP-INVARIANT | 24 |
| KEEP-DOCUMENTED | 68 |
| KEEP-REGRESSION | 2 |
| SUSPECT-PINNED-NUMBER | 4 |
| SUSPECT-ASSUMED-DESIGN | 5 |
| SUSPECT-SNAPSHOT | 1 |
| SUSPECT-VACUOUS | 0 |
| SUSPECT-STALE | 0 |

No high-confidence suspects.

**Patterns**
- The z-layer suites (TerrainZLayer, LayerCombat, LayerBuild, CreativeLayer, LayerRender) are unusually clean. They were written against a detailed plan (`TODO_GROUP_D_PLAN.md`) and read their numbers from `MaterialStrengths`, `TerrainLayerLook` and the HitResolver formulas.
- The suspects cluster in two places:
  - art-asset statistics tests (leaves.png, moss_stone.png, the thorn atlases, seam scales), which pin percentages on hand-made or generated images;
  - a few unwritten rules in the living-root/lava file.
- Art-asset tests are where "pinned number on content" lives in this batch. Each has a legitimate structural core (size, RGBA, seamless wrap, atlas margin) plus a band that breaks when the art is repainted. That is exactly what happened to leaves.png.

**Doc contradictions** (commit 27c5260 overrode the plan; the plan text and World/MAP.md were not updated)
- **D8, clods peel all three layers.** The code now peels z = 0 only (27c5260 "revert clod peeling to z = 0 only"). Five LayerCombat peel tests plus `TerrainLayerRollbackTests` (`DoesNotContain(TileType.Leaves, clods)`) pin the revert.
  - The plan still has "Decisions needed: grabs under a tree, where a near miss on an opponent now pulls leaves". The code resolved it, and `Peel_BareLeavesOrWood_NeverHijacksOpponentGrab` pins the resolution.
  - The owner should restate D8 in the plan or MAP so these become properly documented.
- **D6, leaves bounce at Restitution 0.10.** The code skips leaf bounce and rock sparks entirely (27c5260). `Bounce_LeavesNeverBounce…` and `TerrainStrike_SkipsLeaves…` pin the new rule.
- **D4, leaves.png openings ~25–30%.** The repainted asset has 7.8% openings, which is why `LeavesPng_IsRgbaWithAiryOpeningsAndTranslucentClumps` is red. Either the repaint lost the "player reads through the canopy" goal (a look regression worth a playtest check) or D4's number is stale. The owner decides; don't just widen the band.
- **Plan §2.3 gives `Leaves.ZFriction` 3.20; the config has 1.50** (27c5260). No test in this batch pins it.

**Possible emergent behaviour / undecided rules that tests paper over**
- Lava and water meeting never interact (`AsciiTerrain_PercentPlacesLavaSource_AndLavaWaterDoNotOverwriteEachOther`). Minecraft-style lava would form stone or obsidian. Worth an owner decision.
- Rooted entities are immune to lava (`EntityInLava_…RootedEntityIsImmune`). This is a code-comment rule only (Simulation.cs:814-818), so a rooted plant or turret sitting in lava never burns.
- Living-root regeneration silently cancels a player's in-progress sprout and its ownership claim (`LivingRoot_CancelsConflictingSprout_WhenRegenerating`). That is plausible but undocumented.
- Rot spreads transitively to a placed block that sits only *beside* another placed block (11,9 in `RotOverlay_…`). todo.txt:15 says only "placed on top of".
- `TerrainRollbackTests` phase 2 is commented "block burst into air", but `BlockBurstAction` was removed. That phase now exercises whatever RMB+LMB does, and the coverage asserts don't notice. It is harmless to determinism, but the phase comment is stale.

**Helpers a deletion would orphan**
- `TerrainLeafAlphaTests.DecodeRgba8` / `Paeth`: used only by `LeavesPng_…`. Keep them if that test is rewritten rather than deleted.
- `TerrainBlendAndThornTests.DecodePng` / `Paeth` / `PngImage`: used only by `MossStoneTexture_…` and `SurfaceThornAtlases_…`.
- `TerrainGroupDShowTests.NewSim`: shared by all 3 methods, so it is safe if only `AllFiveStations_…` goes.


### Batch G1: physics, ECS World, swimming/fluid, Animation solver/sampler tests

Red/skip status comes from `.sweepscratch/red.txt` and `.sweepscratch/skipped.txt`. No test in this batch is red or skipped, and none is named in BACKLOG.md §5.

#### MTile.Tests/Animation/DenseTerrainScrubTests.cs — class DenseTerrainScrubTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 17 | RestoreDense_IsOrderIndependent | KEEP-INVARIANT | - | no | `map.RestoreDense(capA); Assert.Equal(Sig(capA), Sig(map.CaptureDense()))` (A,B,A,B) | Restoring dense captures in any order reproduces the exact grid. This is the property the recorder's scrub relies on. |

#### MTile.Tests/Animation/FixedPointSolverTests.cs — class FixedPointSolverTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 28 | Solver_FixedPoint_ReachesViaBoundedAngleCorrection (Theory x2) | KEEP-DOCUMENTED | - | no | `maxReach < 1.5f`; `maxArm > 0.02f`; `maxChest < 0.2f`; `maxArm < 1.0f` | Plans/ANIMATION_SOLVER_PLAN.md:544-554 (§11.6 Phase 2: "reach, **torso-stable**, arm engaged + bounded"). MIX: the thresholds are hand-picked against empirical weights (the plan says "weights are EMPIRICAL") and the shipped walk.json clip, so an AnimSolverConfig or clip re-author could move them. |

#### MTile.Tests/Animation/OpenTailLoopTests.cs — class OpenTailLoopTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 59 | OpenTailLocomotion_IsCyclic | KEEP-DOCUMENTED | - | no | `Assert.True(AnimationSampler.IsCyclic(OpenRun()))` | Animation/MAP.md:88: the open-tail loop rule applies to Walk/WalkBack/Run/Idle/CrouchWalk. |
| 63 | ActionClipWithOpenTail_StaysOneShot | KEEP-DOCUMENTED | - | no | `Assert.False(AnimationSampler.IsCyclic(Clip("GroundSlash1", true, ...)))` | Animation/MAP.md:88: the rule is restricted to locomotion Types. |
| 69 | WrapSegment_InterpolatesLastToFirst | KEEP-INVARIANT | - | no | `Assert.InRange(mid, 0.45f, 0.95f)` | The keys are chosen by the test (0.4 to 1.0). The test only checks "strictly between, not held". |
| 79 | PoseIsContinuousAcrossSeam | KEEP-INVARIANT | - | no | `MathF.Abs(MathHelper.WrapAngle(atZero - before)) < 0.02f` | C0 continuity across the wrap, on test-authored data. |
| 89 | VelocityIsContinuousAcrossSeam | KEEP-INVARIANT | - | no | `MathF.Abs(after - before) < 0.35f`; `MathF.Abs(before) > 0.1f` | C1 continuity of the sampler on test-authored keys. |
| 102 | VelocityMatchesFiniteDifference_InWrapSegment | KEEP-INVARIANT | - | no | `MathF.Abs(fd - Vel(doc, t)) < 0.05f` | The analytic derivative equals the finite difference. A pure-function contract. |
| 115 | SeamMismatch_ExemptsOpenTail | KEEP-DOCUMENTED | - | no | `Assert.False(AnimationSampler.SeamMismatch(OpenRun(), ...))` | Animation/MAP.md:21 (`IsCyclic`/`HasOpenTail`/`SeamMismatch`), plus the class header contract. |
| 119 | SeamMismatch_StillFlagsEndpointDrift | KEEP-INVARIANT | - | no | `SeamMismatch(Clip("Run", true, (0,1.0),(0.5,1.8),(1,1.45)), out bone, ...) && bone == BONE` | The detector catches drift on test-authored data. |
| 125 | LinearSampler_AlsoWraps | KEEP-INVARIANT | - | no | `Assert.Equal(0.7f, mid, 2)   // exact lerp midpoint of 0.4 -> 1.0` | The exact lerp of test-chosen keys. This is not a tuning number. |

#### MTile.Tests/Animation/QrStepTests.cs — class QrStepTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 28 | QrAndCholesky_AgreeOnAWellConditionedProblem | KEEP-INVARIANT | - | no | `MathF.Abs(cQr - cChol) <= 1e-3f * MathF.Max(1f, cChol)`; `MathF.Abs(xQr[j] - xChol[j]) <= 1e-2f` | Two solvers agree on the same linear least-squares problem. Also described in Plans/PERF_AUDIT.md:326-333 (Finding 1b). |
| 60 | Qr_RespectsBoxBounds | KEEP-INVARIANT | - | no | `Assert.InRange(x[j], lo[j], hi[j])` | The box-bound API contract. |

#### MTile.Tests/Animation/SeamGuardTests.cs — class SeamGuardTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 33 | DriftedSeamOnLoopingRun_IsFlagged | KEEP-INVARIANT | - | no | `Assert.Equal("leg_l_upper", bone); Assert.Equal(0.45f, d, 2)` | 0.45 = 1.45 − 1.0, both from test-authored keys. A detector contract. |
| 41 | MatchedSeam_IsClean | KEEP-INVARIANT | - | no | `Assert.False(SeamMismatch(Clip("Run", true, 1.0f), ...))` | No false positive on matched endpoints. |
| 45 | ActionClipWithLoopFlag_IsIgnored | KEEP-DOCUMENTED | - | no | `Assert.False(SeamMismatch(Clip("GroundSlash1", true, 9.9f), ...))` | Animation/MAP.md:88 (the loop rule covers locomotion Types only), plus the class header. |
| 51 | NonLoopingClip_IsIgnored | KEEP-INVARIANT | - | no | `Assert.False(SeamMismatch(Clip("Run", false, 9.9f), ...))` | A non-looping clip has no seam. |
| 55 | ShippedLocomotionClips_HaveCleanSeams | KEEP-REGRESSION | - | no | `Assert.False(SeamMismatch(doc, out bone, out d), "... copy the first keyframe pose onto the last")` | The class header cites "the run.json incident" (pose pop + cadence stall). This is a content guard over every shipped biped clip. |

#### MTile.Tests/PhysicsTests.cs — class PhysicsTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 14 | HexagonCollidingWithTileRightSide_ShouldPushHexagonRight | KEEP-INVARIANT | - | no | `result.MTV.X > 0`; `Math.Abs(result.MTV.Y) < 0.1f` | The SAT MTV direction contract of `Collision.Check`, a pure function. |
| 39 | HexagonCollidingWithTileLeftSide_ShouldPushHexagonLeft | KEEP-INVARIANT | - | no | `result.MTV.X < 0` | The mirror of the test above. |
| 64 | HexagonGetBounds_WithNegativeCoords_ShouldEncompassLeftmostVertex | KEEP-INVARIANT | - | no | `v.X >= bounds.Left` (all four sides, all vertices) | The bounding box contains every vertex, including after negative truncation. |
| 87 | HexagonMovingLeftIntoSolidChunk_ShouldNotPhaseThrough | KEEP-INVARIANT | - | no | `body.Position.X >= minAllowedX` (34.64−1) | No tunnelling. The geometry is TileSize-agnostic: the chunk ends at X=0 and 34.64 is the hex apothem. |
| 123 | HexagonMovingLeftIntoWallOfTiles_ShouldStopAndNotSlideUpOrPhase | KEEP-INVARIANT | - | no | `body.Position.X >= wallRight + 34.64f - 1f`; `Math.Abs(body.Position.Y - midY) < 0.1f` | No tunnelling and no vertical slide. Rebuilt in 59ddb62 from `Chunk.TileSize`. |
| 156 | HexagonMovingLeftIntoFullChunk_ShouldStopAndNotPhase | KEEP-INVARIANT | - | no | `body.Position.X >= chunkWidth + 34.64f - 1f` | No tunnelling. Rebuilt from TileSize in 59ddb62. |
| 190 | HexagonMovingLeftIntoGame1SolidWall_ShouldNotPhase | SUSPECT-STALE | high | no | `Assert.True(body.Position.X >= -222f, ...)` | The geometry assumes 32px tiles ("wall at X = -256", "-512 + 256"), and 59ddb62 did not rebuild this test. At TileSize=11 the cx=-2 chunk is all solid over X∈[-352,-176], so the hex at (-200,-200) already overlaps solid at frame 0. The -222 bound refers to a wall that no longer exists, so the test passes without testing anything. |
| 227 | HexagonMovingLeftWhileOnGround_ShouldNotPhaseThroughWall | SUSPECT-STALE | high | no | `Assert.True(body.Position.X >= 80f, ...)` | The comment says "16×16 tiles (16 px each)" and 59ddb62 did not rebuild it. At TS=11 the floor row 15 is Y∈[165,176], but the hex spans Y∈[160,240], so it starts buried in the floor. The wall's right edge is 33, not 48, so a correct rest would be X≈67.6 and fail `>= 80`. The test passes only because the buried body never reaches the wall. |

#### MTile.Tests/Sim/ECS/WorldTests.cs — class WorldTests — 13 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 17 | Create_ProducesDistinctLiveIds | KEEP-INVARIANT | - | no | `Assert.NotEqual(a, b)`; `Assert.False(w.IsAlive(EntityId.None))` | ECS API contract. Sim/MAP.md:23 (slot 0 is reserved for None). |
| 31 | AddGetHasRemove_RoundTrips | KEEP-INVARIANT | - | no | `Assert.Equal(99, w.Get<Position>(e).X)` after ref mutation | API contract. |
| 51 | Destroy_ClearsComponents_AndFreesEntity | KEEP-INVARIANT | - | no | `Assert.False(w.Has<Position>(e)); Assert.Equal(0, w.Count)` | API contract. |
| 67 | RecycledSlot_BumpsGeneration_StaleIdNotAlive | KEEP-INVARIANT | - | no | `Assert.NotEqual(first.Generation, second.Generation); Assert.False(w.IsAlive(first))` | The generation contract (Sim/MAP.md:23). |
| 81 | StaleId_ComponentAccessIsSafe | KEEP-INVARIANT | - | no | `Assert.Throws<InvalidOperationException>(() => w.Add<Position>(e))` | API contract on a dead id. |
| 94 | Query_SingleComponent_VisitsAllAndAllowsMutation | KEEP-INVARIANT | - | no | `Assert.Equal(5, visited)` | Query contract. |
| 116 | Query_TwoComponents_OnlyVisitsEntitiesWithBoth | KEEP-INVARIANT | - | no | `Assert.Single(seen); Assert.Equal(both, seen[0])` | Query intersection contract. |
| 131 | Query_ThreeComponents_Intersects | KEEP-INVARIANT | - | no | `Assert.Single(seen)` | Query intersection contract. |
| 145 | Query_IterationOrder_IsInsertionOrder_StableAfterMiddleRemoval | KEEP-DOCUMENTED | - | no | `Assert.Equal(new[] { 0, 1, 3, 4 }, order)` | Plans/ECS_MIGRATION_PLAN.md:254 ("removal is order-preserving (shift, not swap-with-last)") and Sim/MAP.md:100. A determinism rule. |
| 162 | MarkLiveOnly_StoreIsSkippedBySnapshot_AndClearedOnRestore | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, w.Get<Position>(e).X); Assert.False(w.Has<Tag>(e))` | Plans/ECS_MIGRATION_PLAN.md:261 and Sim/MAP.md:102 (`MarkLiveOnly` stores are skipped by Capture). |
| 181 | Snapshot_RoundTrips_AndIsIndependentOfLaterMutation | KEEP-INVARIANT | - | no | `Assert.True(w.IsAlive(a)); Assert.False(w.IsAlive(c)); Assert.Equal(2, w.Count)` | Snapshot round trip. |
| 208 | Snapshot_CanRestoreRepeatedly | KEEP-INVARIANT | - | no | `Assert.Equal(10, w.Get<Position>(e).X)` x3 | One snapshot can be restored repeatedly (Sim/MAP.md:102). |
| 228 | RandomizedCreateDestroy_MultiComponent_MatchesModel | KEEP-INVARIANT | - | no | `AssertMatchesModel(w, model, dead)` (20k seeded ops plus a snapshot wipe/restore) | Model-oracle fuzz of the ECS core. |

#### MTile.Tests/Sim/HighSpeedTunnelingTests.cs — class HighSpeedTunnelingTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 100 | FastBodyNeverEndsInsideSolidTerrain (Theory x3) | KEEP-REGRESSION | - | no | `Assert.True(pen < 1f, "body ended embedded ...")` | Repro in 82dc418, fixed in 61bd2db ("never apply unchecked residual displacement in the swept solver"). The no-burial invariant. |
| 134 | SingleStepNeverLandsInsideSolid | KEEP-REGRESSION | - | no | `Assert.True(offenders.Length == 0, "steps that landed inside solid terrain...")` | Same bug as above, swept over 2000–24000 px/s. A no-burial invariant. |
| 166 | EmbedThresholdIsAboveNormalPlaySpeeds | KEEP-REGRESSION | - | no | `Assert.True(firstEmbed < 0 \|\| firstEmbed > 3200, ...)` | Same fix, extended to Dirt/Sand/Foam. MIX: the 3200 px/s "reachable ceiling" is a pinned estimate. Post-fix, the only honest form is `firstEmbed < 0`. Rewrite candidate: fold the materials into SingleStepNeverLandsInsideSolid with no threshold. |

#### MTile.Tests/Sim/PhysicsContactImpulseTests.cs — class PhysicsContactImpulseTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 26 | RestingBodyOnFloor_FloorContact_ReportsGravityImpulse | KEEP-INVARIANT | - | no | `Assert.InRange(-floor.LastImpulse.Y, expected * 0.5f, expected * 2.0f)` (expected = g·dt) | Newton's third law at rest, against a wide tolerance. The comment "Floor top at y = 4*16 = 64" is stale (it is 44 at TS=11, so the body starts 4px into the floor), but the test still settles and stays meaningful. |
| 67 | BodyMovingIntoWall_WallContact_AccumulatesHorizontalImpulse | KEEP-INVARIANT | - | no | `Assert.InRange(-wall.LastImpulse.X, 100f, 200f)` with inbound vx 150 | Momentum absorbed equals inbound momentum. The test chooses vx itself. |

#### MTile.Tests/Sim/PhysicsLaunchTests.cs — class PhysicsLaunchTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 54 | Launch_DecaysLinearly_AndLeavesOwnVelocityAlone | KEEP-DOCUMENTED | - | no | `Assert.Equal(180f, body.Velocity.X, 1); Assert.Equal(-100f, body.Velocity.Y, 2)` | CODEBASE_OVERVIEW.md:156 ("decays only that share") and Physics/Launch.cs:7-19 ("Decay px/s², linear"). 180 = 300 − 1200·0.1 is derived from inputs the test chooses. |
| 72 | Launch_IntoBouncyWall_ReflectsAndKeepsDecaying | KEEP-DOCUMENTED | - | no | `body.Launch.Vel.X <= 0f` while rebounding; `minVx < -100f` | CODEBASE_OVERVIEW.md:156 ("reflects it on recorded bounces after"). |
| 96 | Launch_IntoDeadWall_Ends | KEEP-DOCUMENTED | - | no | `Assert.False(body.Launch.Active)`; `\|vx\| < 1f` | CODEBASE_OVERVIEW.md:156 (clamp fallback: "wall stops"). |
| 108 | Launch_Frozen_DoesNotDecay | KEEP-DOCUMENTED | - | no | `Assert.Equal(300f, body.Launch.Vel.X, 3)` | CODEBASE_OVERVIEW.md:156 ("Bodies held in hitstop set `Frozen`, which pauses the launch"). |
| 121 | SecondHit_ReplacesTheRemainingLaunch | KEEP-DOCUMENTED | - | no | `Assert.Equal(new Vector2(0f, -150f), body.Velocity)` | Physics/Launch.cs:40-44 Hit comment ("replacing any launch already running ... as Smash does"). Code only. |
| 133 | ImpactMassScale_FadesWithTheLaunch | KEEP-DOCUMENTED | - | no | `Assert.Equal(2.5f, body.ImpactMassScale, 3)` at half-spent with mass 4 | CODEBASE_OVERVIEW.md:156 ("`ImpactMassScale` (fades with the launch)"). The linear fade is code-only. |
| 151 | BodyState_RoundTripsTheLaunch | KEEP-INVARIANT | - | no | `Assert.Equal(new Vector2(400f, 0f), body.Launch.Vel)` after Capture/Restore | Rollback round trip. |

#### MTile.Tests/Sim/SwimmingFluidTests.cs — class SwimmingFluidTests — 20 methods

The plan is Plans/TODO_GROUP_D_PLAN.md: the D7 table at line 38 and §3 from line 363. The class header says "Behaviour only: no swim speeds, heights or cooldown lengths are pinned", and cooldowns are read from `MovementConfig` at test time.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 86 | IdleAtTheSurface_FloatsHeadOut_WithoutLeavingTheWater | KEEP-DOCUMENTED | - | no | `Assert.False(s.Fluid.HeadSubmerged)`; `MathF.Abs(y - y0) < 0.5f, "without bobbing"` | GROUP_D_PLAN §3.2 lines 389-391 ("neutral buoyancy hover (no sinking, no bobbing)", "a surface swimmer rests head-out"). |
| 102 | SpaceWhileFallingIn_NeverDryDoubleJumpsInTheWater | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, s.Count(nameof(DoubleJumpingState)))`; `waterJumps > 0` | GROUP_D_PLAN line 442 (SwimmingState suppresses DoubleJumpingState; "WaterJumpState owns every jump while swimming"). |
| 121 | DryJumpRisingIntoWater_BecomesSwimming | KEEP-DOCUMENTED | - | no | `Assert.Equal(nameof(SwimmingState), s.State)` | GROUP_D_PLAN §3.4 lines 435-436 ("Dry JumpingState must NOT run underwater"). Commit 178725b. |
| 140 | HoldingDown_Dives | KEEP-DOCUMENTED | - | no | `s.P.Body.Position.Y > y0 + T` | D7 (line 38): "Down = dive down". |
| 150 | HoldingSpace_IsOneJump_NeverAContinuousSwimUp | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, s.Count(nameof(WaterJumpState)))`; `\|Δy\| < 1f, "held Space must not keep swimming up"` | D7: "never continuous upward swim". |
| 164 | LeftRightOnTheLakebed_SwimsInsteadOfWalking | KEEP-DOCUMENTED | - | no | `Assert.All(s.States, st => Assert.Equal(nameof(SwimmingState), st))` | todo.txt:30 ("should not be able to walk forward using them") and GROUP_D_PLAN:371,445. |
| 177 | FloorPushOff_LaunchesAndHandsBack_WithoutACooldown | KEEP-DOCUMENTED | - | no | `Assert.Equal(before, ...WaterDoubleJumpReadyFrame)`; `held > tap`; `Assert.DoesNotContain(nameof(JumpingState), s.States)` | GROUP_D_PLAN §3.4 (floor push "no cooldown", hold-variable, "never stalls on zero-g vy < 0"). |
| 209 | WaterDoubleJump_RefiresOnlyOffItsCooldown_AndKeepsTheAirDoubleJump | KEEP-DOCUMENTED | - | no | `Assert.NotEqual(nameof(WaterJumpState), s.State)` at cd/2; `Assert.False(s.P.Abilities.HasDoubleJumped)` | Reads `WaterDoubleJumpCooldown` from config. GROUP_D_PLAN §3.4 ("Does NOT consume dry-land HasDoubleJumped"). |
| 227 | WadingBelowEntrySubmersion_JumpsLikeOnDryLand | KEEP-DOCUMENTED | - | no | `Assert.Contains(nameof(JumpingState), s.States)` | GROUP_D_PLAN:444 and Phase 5 test list ("Wading ... still gives an ordinary dry jump"). |
| 250 | ShiftDash_RunsItsFullCourseAlongTheLakebed_AndAimsDown | KEEP-DOCUMENTED | - | no | `Assert.Equal(openFrames, CountRun(bed.States, nameof(DashState)))`; `Velocity.Y > 0f` | GROUP_D_PLAN:374 ("no premature lakebed cancel, downward/horizontal aiming allowed"). The check is relational: bed dash equals open-water dash. |
| 291 | ShiftDash_InWater_WaitsOutItsCooldown | KEEP-DOCUMENTED | - | no | `Assert.NotEqual(nameof(DashState), s.State)` then dash after `cd` | Reads `WaterDashCooldown` from config. D7. |
| 309 | Swimming_IsSlowerThanMovingOnLand | KEEP-DOCUMENTED | - | no | `water.Velocity.X < land.Velocity.X` | todo.txt:30 ("movement is slightly sluggish") and GROUP_D_PLAN:373. Relational. |
| 322 | LooseObjects_StillSinkInWater | KEEP-DOCUMENTED | - | no | `body.Position.Y > y0 + T, "a standard body is less buoyant than a swimmer"` | GROUP_D_PLAN:392 (`WaterObjectBuoyancy 0.82` "so heavy items/TNT still sink"). |
| 337 | SwimmingWaterJumpsAndDashes_ReplayBitForBit_AcrossASnapshotRestore | KEEP-INVARIANT | - | no | `live[i] == Probe(sim)` (bitwise) | Rollback determinism. Also in the GROUP_D_PLAN Phase 5 list. |
| 377 | FloorPush_DoesNotChainInMidWater_AndShallowSurfaceUsesDoubleJump | KEEP-REGRESSION | - | no | `Assert.Equal(WaterJumpKind.DoubleJump, ...)` at `bedGap > T`; shallow pool surface is not FloorPush | Commit 27c5260 ("tighten HasUnderwaterFloor"). Code+commit only. Doc conflict: GROUP_D_PLAN §3.4 defines `HasUnderwaterFloor` as `ctx.Legs \|\| ctx.TryGetGround(out _)`, while this test asserts that a body inside TryGetGround's ~22px reach must NOT floor-push. See notes. |
| 418 | SurfaceJumpTap_IsNotSlammedDownByIdleSurfaceDamping | SUSPECT-PINNED-NUMBER | medium | no | `vyBefore < -50f`; `vyAfter <= vyBefore * 0.80f`; `y0 - minY > 6.5f, "surface tap should coast cleanly upward"` | MIX: the underlying claim is a regression (27c5260 "gate IdleSurfaceDamping on vy > 0"), but -50 px/s, 0.80 and a 6.5px rise are tied to WaterDoubleJumpSpeed 96 and drag 6.0, and a retune breaks them. Rewrite candidate: yes (compare one-step vy loss against the plain drag factor; assert rise > 0). |
| 455 | UnderwaterSteps_StaySwimming_NeverMantleOrStairClimb | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain(nameof(MantleState), s.States)`; `...StairClimbState...` | todo.txt:30 and GROUP_D_PLAN:371,445 (never walk on underwater blocks). 27c5260 "keeping underwater steps pure swimming". |
| 478 | SwimmingIntoDryBank_FromDeepWater_AutoMantlesOutOntoShore | KEEP-DOCUMENTED | - | no | `Assert.Contains(nameof(MantleState), s.States); Assert.Equal(nameof(StandingState), s.State)` | Weak, code+commit only: 27c5260 ("deep-water dry-bank MantleState exit"). The plan's bank exit is the Space shoreline hop, and nowhere does a plan say "swimming into a bank auto-mantles". Low-grade ASSUMED-DESIGN risk. |
| 515 | WaterfallCliff_EntersWaterWallSlide_AndWallJumpsToSummit | KEEP-DOCUMENTED | - | no | `Assert.True(sawWaterWallSlide)`; `wallJumps >= 3`; crest `bottom <= 29*T` | Weak, code+commit only: d44f8aa ("WaterWallSlideState ... unlock WallJumpingState on waterfall cliffs"). Fragile: it hard-codes group_d_show coordinates (183*T, row 29, column 185) and an 18-frame press cadence, so a showcase-stage edit breaks it. It teleports the player, so it does not exercise the stage spawn. |
| 555 | WaterWallSlideAndWallJump_ReplayBitForBit_AcrossSnapshotRestore | KEEP-INVARIANT | - | no | `live[i] == Probe(sim)` | Rollback determinism. Its setup precondition `Assert.Equal(nameof(WaterWallSlideState), ...)` depends on the same stage coordinates. |

#### Batch notes

- **Totals: 71 methods.** KEEP-INVARIANT 34, KEEP-DOCUMENTED 29, KEEP-REGRESSION 5, SUSPECT-PINNED-NUMBER 1, SUSPECT-STALE 2, SUSPECT-SNAPSHOT 0, SUSPECT-ASSUMED-DESIGN 0, SUSPECT-VACUOUS 0. None of the 71 is red, skipped, or listed in BACKLOG §5.
- **Patterns.** The ECS, physics-primitive and Animation sampler/solver files are clean pure-function and invariant tests built on test-authored data. The swimming file follows its own header rule ("no swim speeds ... pinned") well: cooldowns come from `MovementConfig`, and the comparisons are relational. The exception is `SurfaceJumpTap`.
- **Pre-TileSize geometry the 59ddb62 triage missed:** `PhysicsTests.HexagonMovingLeftIntoGame1SolidWall_ShouldNotPhase` (line 190) and `HexagonMovingLeftWhileOnGround_ShouldNotPhaseThroughWall` (line 227). Both now start the hex overlapping solid terrain.
  - In the OnGround case, a correctly working resolver would put the hex at about X=67.6 against the wall's real face at X=33, and that fails the `>= 80` assertion. So the test passes because the body is stuck in the floor, not because the wall stops it.
  - Possible emergent behaviour this hides: a body that starts embedded in a floor slab does not move horizontally at all over 0.1 s at -1000 px/s. That fits the "depenetration pre-pass cycles without escaping" note in HighSpeedTunnelingTests. It is worth a direct probe: a body overlapping the floor and driven sideways never gets free.
  - Rewrite candidate for both: rebuild the geometry from `Chunk.TileSize`, as was done for the sibling tests.
- **Stale comments (they do not change the classification):**
  - The HighSpeedTunnelingTests header (lines 10-45) still describes the residual-displacement defect as live, but it was fixed in 61bd2db.
  - The EmbedThreshold failure message still tells the reader to "fix ResolveChunkCollisionsSwept's residual displacement".
  - PhysicsContactImpulseTests says "Floor top at y = 4*16 = 64".
- **Doc contradiction:** GROUP_D_PLAN §3.4 defines `HasUnderwaterFloor(ctx)` as `ctx.Legs || ctx.TryGetGround(out _)`. Commit 27c5260 tightened it, and `FloorPush_DoesNotChainInMidWater_AndShallowSurfaceUsesDoubleJump` asserts the tightened rule: within TryGetGround's reach but 1+ tile off the bed, the press is a DoubleJump. The plan should be updated, or the owner should confirm the tightening.
- **Behaviours resting on commit messages only (no plan text):**
  - auto-mantling out of deep water by swimming into a bank (`SwimmingIntoDryBank...`)
  - WaterWallSlideState on waterfall cliffs (`WaterfallCliff...`)

  The owner may want to confirm both as design, or demote them to ASSUMED-DESIGN (low).
- **Stage-coordinate fragility:** the two `group_d_show` tests (lines 515 and 555) hard-code stage cells. A showcase-stage edit would turn them red without any regression in behaviour.
- **FixedPointSolverTests:** its bounds depend on the shipped `walk.json` clip and on `AnimSolverConfig`. A clip re-author (clips were re-authored 2026-11-14) could move `maxArm`/`maxChest` without any solver regression.
- **Helpers a deletion would orphan:**
  - In PhysicsTests, deleting only the two STALE methods orphans nothing; `CreateTile`/`CreateHexagon` are shared.
  - In SwimmingFluidTests, `CountRun` is used only by `ShiftDash_RunsItsFullCourseAlongTheLakebed_AndAimsDown`.


### Batch G2: avalanche, spikes/crystals/rot, streamed/forest/garden worlds, level writer

Red/skip status: none of the 108 methods appear in `.sweepscratch/red.txt` or `.sweepscratch/skipped.txt`. The `§5` column marks a method only if BACKLOG.md §5 names it.

#### MTile.Tests/Sim/AvalancheForecastTests.cs — class AvalancheForecastTests (2) + ZzzAvalancheForecastCost (1) — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 47 | Forecast_MatchesReality_AndRewindsExactly (Theory x3) | KEEP-INVARIANT | - | no | `Assert.Equal(twin.Checksum(), sim.Checksum()); Assert.Equal(actual.Count, predicted.Count)` | Render-side look-ahead leaves no sim trace and predicts the cells the wave really claims. CLAUDE.md says render-only code must never feed back into the sim. |
| 73 | Update_MutesPresentationWhileForecasting | KEEP-INVARIANT | - | no | `Assert.Empty(log.Pending); Assert.False(log.Muted)` | The forecast must not leak presentation events, and it must restore the mute flag. |
| 90 | ZzzAvalancheForecastCost.Cost_OnDuelStage | SUSPECT-VACUOUS | high | no | (no assertion; only `output.WriteLine(... ms ...)`) | Stopwatch probe that asserts nothing. It is a `Zzz*` harness, excluded from groups and from `full`, so the audit rules say do not delete it. |

#### MTile.Tests/Sim/AvalancheOrderingTests.cs — class AvalancheOrderingTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 44 | BackIgnitionRepro_GrowthNeverStartsAheadOfDepositorPassage | KEEP-DOCUMENTED | - | no | `Assert.True(worstAhead <= ToleranceTiles * Ts, ...)` | The plan's own spec test: Plans/AVALANCHE_RIDING_V2.md:125-131 (back-ignition repro) and AVALANCHE_RIDING_PLAN.md:410. The tolerance of "a couple of tiles" comes from the doc. Now also a regression. |
| 104 | PaintedStroke_ThenWave_FrontStaysMonotone | KEEP-REGRESSION | - | no | `Assert.True(worstAhead <= ToleranceTiles * Ts, "pre-seeded untagged stroke re-opened the back-ignition race...")` | Pins the None-claim fix from commit abb6ec8 ("wave-claimed strokes"). Survives retuning. |
| 161 | ManualSprouts_UntaggedRequest_KeepsSymmetricShellSemantics | KEEP-DOCUMENTED | - | no | `Assert.Equal(SproutFaces.Below \| SproutFaces.Left, sprout.Faces)` | Sources: AVALANCHE_RIDING_V2.md:132 ("pin current behavior"), V2:24-25 invariant 5, PLAN.md:417, World/MAP.md:70 (symmetric shells). Reads SproutLifetime from config. |
| 205 | ShapeInvariance_TwoIdenticalRuns_ProduceIdenticalCommittedSets | KEEP-INVARIANT | - | no | `Assert.True(a.SetEquals(b), ...)` | Determinism only. The doc's actual lever-on vs lever-off shape test (V2:133-134) never landed; see the notes. |

#### MTile.Tests/Sim/AvalancheRideTests.cs — class AvalancheRideTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 45 | AngleSweep_ReportsMetricTable (Theory x24) | KEEP-INVARIANT | - | no | `Assert.False(float.IsNaN(s.Pos.X)...); Assert.True(s.Pos.Y < (FloorRow + 2) * Ts, "player tunneled...")` | No NaN, no tunnelling, and the wave commits tiles. Structural-only by design (V2:136-142, "Two-stage pinning"). The jerk cap of 5000 is a deliberately loose teleport guard. |
| 80 | RealMassBall_RidesComparablyToScriptedWave | KEEP-INVARIANT | - | no | `Assert.True(ballCommitted.Count > 0...); Assert.False(float.IsNaN(s.Pos.X)...)` | The real MassBall builds, and the rider never NaNs or tunnels. The name promises a comparison it does not assert (intended per V2, "loose comparison"). |
| 173 | RelativeSteering_HoldRight_ShiftsAlongWaveFrame | SUSPECT-VACUOUS | medium | no | `Assert.False(float.IsNaN(dNeutral.X) \|\| float.IsNaN(dSteered.X))` | The only assertion is NaN on the final displacement, which the sweep already covers. Steering itself (V2:109) is never checked. It is a doc'd scaffold awaiting the feel pass, hence medium. Rewrite candidate: assert that steered-minus-neutral displacement is positive along the wave frame. |
| 211 | JumpInheritance_FlatVsLiveRide_ReportsVelocity | SUSPECT-VACUOUS | medium | no | `foreach (var s in flat) Assert.False(float.IsNaN(s.Vel.X) \|\| float.IsNaN(s.Vel.Y))` | Asserts only finiteness. The real claim (V2:111) is checked by JumpMidRide_LaunchesInCarrierFrame (268) and JumpNearEndOfWave (455), so this is diagnostic-only and superseded. |
| 268 | JumpMidRide_LaunchesInCarrierFrame | KEEP-DOCUMENTED | - | no | `Assert.True(rideVy <= flatVy - Margin, "...carrier momentum was not inherited")` | Sources: AVALANCHE_RIDING_PLAN.md:36-37 and §6 (:345-357), V2:23 invariant 4. The 25 px/s margin is loose and relative to a flat-ground control. |
| 328 | NoProximityTheft_WavePassingBeside_NeverEntersCarried | KEEP-DOCUMENTED | - | no | `Assert.False(metrics.CatchRate, "...proximity theft")` | Source: V2:24 invariant 5 and V2:115. The doc asks for a wave one tile beside the player; the test uses 8 tiles (`OffsetTiles = 8`), a much weaker probe. |
| 352 | EndOfWave_SmallBudgetDiesMidRide_ReturnsToLocomotion | KEEP-DOCUMENTED | - | no | `Assert.True(finalState is "StandingState" or "FallingState" or "CrouchedState", ...)` | Source: V2:117 and PLAN.md:437 (decays into falling or standing). The doc's "bound post-wave AppliedForce" is not asserted here. |
| 395 | EndOfWave_PreservesMomentumIntoCoast (Theory x5) | KEEP-REGRESSION | - | no | `Assert.True(afterEnd.Vel.X >= endVx - 40f, ...); Assert.True(samples[i].Force.Y <= 1f, ...)` | Pins the grace-servo braking fix (the comment says it was "previously braked near zero by the grace servo"). Also covers V2:117 "no stale carry force". MIX: the 40 px/s tolerance hand-mirrors AirDrag 300; a rewrite could read the drag from MovementConfig. Weakness: the horizontal check is skipped when `endVx <= 30`. |
| 455 | JumpNearEndOfWave_AddsJumpOntoAvalancheVelocity (Theory x6) | SUSPECT-PINNED-NUMBER | medium | no | `Assert.True(addedUp >= 100f, ...)` ("flat-ground held jump adds ~145 px/s") | The relation launch = carrier + jump is documented (PLAN.md:352, V2:228), but 100 px/s is a hand number tied to jump tuning, which the 2026-11-03 x0.75 jump change already moved once. Rewrite candidate: yes, measure a flat-ground jump in the same test, as line 268 does. Also fragile: `Assert.Equal("TerrainCarriedState", probeSamples[jf - 1].State)`. |

#### MTile.Tests/Sim/AvalancheWallTests.cs — class AvalancheWallTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 69 | WaveStopsAtWall_NothingBeyondOrInside | KEEP-DOCUMENTED | - | no | `Assert.True(ball.StoppedAtWall...); Assert.DoesNotContain(dirt, c => c.x >= 22)` | Plans/TODO_CAMPAIGN.md:34-35 (#4: the MassBall stops on entering solid it did not create, and dumps at the face). `dirt.Count > 10` is a loose sanity floor. |
| 93 | NoWall_SameLaunchFliesPastTheWallLine | KEEP-DOCUMENTED | - | no | `Assert.False(ball.StoppedAtWall); Assert.Contains(dirt, c => c.x >= 24)` | Control for the test above (TODO_CAMPAIGN.md:34). Proves the stop is caused by the wall. |
| 107 | OwnBarricade_StopsTheWave_NoLeakThroughOneThickWall | KEEP-DOCUMENTED | - | no | `Assert.DoesNotContain(dirt, c => c.x >= 20)` | TODO_CAMPAIGN.md:34 ("anyone's barricade"), :150 (foreign-solid spill dropped). |
| 130 | GrowingBarricade_StopsTheWave | KEEP-DOCUMENTED | - | no | `Assert.True(stopped); Assert.DoesNotContain(dirt, c => c.x >= 20 && c.y >= FloorRow - 3)` | A sprouting barricade counts as occupied. Weak source: code+commit only (2f47da3). |
| 153 | OwnDeposits_AndLaunchSolid_DoNotStopIt | KEEP-DOCUMENTED | - | no | `Assert.False(everStopped); Assert.True(span >= 10, ...)` | The ball ignores its own wave's cells and its launch solid. Weak source: code+commit only (2f47da3, "arms once it has been in a non-foreign cell"). `span >= 10` is loose. |
| 175 | SnapshotMidFlight_ReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.Equal(first[f], sim.Checksum())` | Rollback round trip across the wall stop. |
| 201 | NonRider_PinnedAgainstWall_TakesHeavyCrush (Theory x4) | KEEP-DOCUMENTED | - | no | `Assert.False(rode...); Assert.True(lost >= 1.5f, ...)` | TODO_CAMPAIGN.md:83-87 records the flat 1.5 HP pin for non-riders only, as an agent's call that stays "in force". MIX: 1.5 equals the pin constant, not read from code. The stun is injected directly through `Combat.OnHitRegistered`. |
| 226 | RiderAtWall_IsNotBilledThePin | KEEP-DOCUMENTED | - | no | `Assert.True(rode); Assert.True(lost < 1.5f, ...)` | TODO_CAMPAIGN.md:67 and :83 (rider exempt while riding is off-limits). Will flip by design when riders get crush ("extending to riders is a one-line gate"). |
| 247 | UntaggedBuild_AgainstWall_IsNotAWavePin | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, pinned)` | V2:24-25 invariant 5 (untagged building keeps today's behaviour) and TODO_CAMPAIGN.md:150. |

#### MTile.Tests/Sim/ForestWorldTests.cs — class ForestWorldTests — 10 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 81 | ForestStage_IsRegisteredAndUsesForestWorldGenerator | KEEP-DOCUMENTED | - | no | `Assert.Equal("forest.json", stage.TerrainConfig); Assert.True(gen.Config.ForestFeatures)` | Stage.cs:492-503 registry comment, and World/MAP.md:60 (Forest worldgen). |
| 93 | ForestGenerator_IsPureAndChunkOrderIndependent | KEEP-INVARIANT | - | no | `Assert.Equal(Signature(Make(genA, cx, cy)), Signature(Make(genB, cx, cy)))` | Generator purity contract: WorldGenerator.cs:10-14 and World/MAP.md:65. |
| 111 | ForestGenerator_SameWorldInAnyChunkOrder_AllLayers (Theory x3) | KEEP-INVARIANT | - | no | `Assert.Equal(fwd.TerrainHash, rev.TerrainHash)` | Streaming-order independence on all three layers, which rollback depends on. |
| 149 | ForestGenerator_SlotWindowMissesNothingAtChunkBorders (Theory x4) | KEEP-INVARIANT | - | no | `Assert.Equal(Signature(Make(wide, cx, cy)), Signature(Make(narrow, cx, cy)))` | Seam invariant. MAP.md:60 documents `ForestSlotPad` for exactly this. |
| 161 | ForestLevel_HasRollingHillsAndLushVarietyOfNewBlockTypes | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, counts[(int)TileType.Wood]); Assert.Equal(front[(int)TileType.Leaves], Sum(front))` | Layer rule (Wood on -1 only, Leaves on +1 only, neither on mid): TODO_GROUP_D_PLAN.md:518 and MAP.md:60. MIX: seed-specific count floors are snapshot-ish (`maxSurf - minSurf >= 12`, `Planks > 10`, `Leaves > 250`, `both > 20`). Rewrite candidate: keep the layer asserts and drop or loosen the counts. |
| 220 | ForestTrees_LeaveTheGroundUnderThemIntact (Theory x3) | KEEP-DOCUMENTED | - | no | `Assert.Equal(b.Tiles[tx, ty].State, a.Tiles[tx, ty].State)` | MAP.md:60 ("the mid plane under a tree is the bare heightfield"), TODO_GROUP_D_PLAN.md:518. |
| 252 | ForestLake_CarveLeavesNoTreesOrLeavesBehind | KEEP-DOCUMENTED | - | no | `Assert.False(any, "layer block left ... in the carved lake/cliff columns")` | MAP.md:60 (the lake clears both non-mid layers, and no tree slot lands in its span). MIX: the literal `12 = WorldGenerator.CliffWidth` is mirrored, not read. |
| 283 | ForestSpawn_PlayerStandsOnTheGround (Theory x2) | KEEP-INVARIANT | - | no | `Assert.True(p.IsGrounded...); Assert.True(ground <= gen.SurfaceY(gx) && ground >= gen.SurfaceY(gx) - 2, ...)` | Both players land on ground and not on a trunk, canopy or deck. Uses the registered stage fields and steps from frame 0, so it does not dodge the boot path. |
| 312 | ForestSpawnSpots_HaveOpenHeadroomAboveGround | SUSPECT-PINNED-NUMBER | low | no | `foreach (int spawnX in new[] { 0, 9 }) ... Assert.False(ch.Tiles[lx, ly].IsSolid, ...)` | The P2 column 9 is a hand mirror of PlayerSpawn plus SecondPlayerOffset. If either moves, the test silently checks the wrong column. Largely redundant with line 283. Rewrite candidate: yes, derive the columns from `Stages.Get("forest").PlayerSpawn` and the config offset. |
| 336 | NewTileTypes_RoundTripThroughStageSaverAndTerrainLoader | KEEP-INVARIANT | - | no | `Assert.Equal(cases[i].Type, loaded.GetCellType(i, 0, z))` | Save/load round trip, including W/L layer routing (MAP.md:60 "chunk files route W/L by material"). |

#### MTile.Tests/Sim/GardenStageWorldTests.cs — class GardenStageWorldTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 46 | Garden_IsRegistered_WithSpawnsInsideTheArena | KEEP-DOCUMENTED | - | no | `Assert.Equal(90, half); Assert.InRange(s.PlayerSpawn.X / Chunk.TileSize, -half, half)` | CODEBASE_OVERVIEW.md:386 (`BoundaryHalfWidth` 90, two spawns) and World/MAP.md:35. The 90 is a doc'd value, though PLANT_SEEDS_PLAN.md:243 calls the width "a tuning number". |
| 58 | Inside_IsDirtOverStone_LikeAdventure | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Dirt, ...top + d) ... Assert.Equal(TileType.Stone, ...)` | PLANT_SEEDS_PLAN.md:234-237 ("a flat ten tiles of dirt (`DirtMin` 10) and solid stone beneath"). |
| 71 | Beyond_IsHardened_FromHighAboveToDeepBelow | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Hardened, t.Type)` | PLANT_SEEDS_PLAN.md:239-242 ("beyond ±N tiles, emit Hardened from well above the tallest hill down") and OVERVIEW:198. |
| 95 | AdventureGeneration_IsUnchanged_WhenBoundaryAbsent | KEEP-INVARIANT | - | no | `Assert.Equal(a.Tiles[x, y].Type, b.Tiles[x, y].Type)` | The boundary option is additive: it changes nothing inside, and is off by default. |
| 119 | Generation_IsDeterministic | KEEP-INVARIANT | - | no | `Assert.Equal(ca.Tiles[x, y].State, cb.Tiles[x, y].State)` | Purity and determinism. |

#### MTile.Tests/Sim/InfiniteTerrainTests.cs — class InfiniteTerrainTests — 15 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 47 | SameSeed_GeneratesTheSameChunk_EveryTime | KEEP-INVARIANT | - | no | `Assert.Equal(Signature(Make(a, cx, cy)), Signature(Make(b, cx, cy)))` | Purity (WorldGenerator.cs:10-14). |
| 59 | DifferentSeeds_GenerateDifferentWorlds | KEEP-INVARIANT | - | no | `Assert.True(differing >= 15, ...)` | The seed actually matters. The 15/17 threshold is loose. |
| 72 | EveryColumn_IsSolidBelowItsSurfaceAndOpenAbove | KEEP-INVARIANT | - | no | `Assert.Equal(worldY >= surfaceY, chunk.Tiles[tx, ty].IsSolid)` | Closed heightfield (OVERVIEW:198 "Shape is a heightfield"). |
| 92 | NeighbouringChunks_AgreeAcrossTheirSeam | KEEP-INVARIANT | - | no | `Assert.True(lower.Tiles[tx, 0].IsSolid, "...re-opened below the chunk seam")` | Seam consistency. |
| 125 | SomeSpires_RiseThousandsOfTiles_AndMostOfTheWorldDoesNot | KEEP-DOCUMENTED | - | no | `Assert.True(max > 2000f...); Assert.True(plainColumns > span * 0.7f...)` | OVERVIEW:198 ("most of the map is plain-and-hill and thousand-tile towers"). MIX: the 2000 / 70% / 5% thresholds are hand numbers on default WorldGenConfig. |
| 148 | HeightIsClampedToMaxHeight | KEEP-INVARIANT | - | no | `Assert.True(gen.HeightAt(x) <= 400f)` | API contract of the MaxHeight config field. |
| 156 | TerrainMixes_Stone_Dirt_And_Sand | KEEP-DOCUMENTED | - | no | `Assert.True(tally[(int)TileType.Sand] > total * 0.01f...); Assert.Equal(0, tally[(int)TileType.Hardened])` | OVERVIEW:198 ("sand over dirt over stone"). MIX: the percentage floors are hand numbers. The "never Foam/Hardened without a boundary" part is invariant. |
| 182 | SpireFlanks_AreBareStone_WhilePlainsCarrySoil | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Stone, CrustAt(gen, peakX)); Assert.NotEqual(TileType.Stone, CrustAt(gen, flatX))` | OVERVIEW:198 ("spire flanks are bare rock"). |
| 217 | StreamAround_FillsTheNeighbourhood_AndSkipsWhatIsAlreadyThere | KEEP-INVARIANT | - | no | `Assert.Equal(5 * 3, chunks.LoadedChunkCount)` | API contract: the radius arguments map to a (2r+1) box, and the call is idempotent. |
| 235 | AlreadyLoadedChunks_AreNeverOverwrittenByTheGenerator | KEEP-INVARIANT | - | no | `Assert.Same(authored, chunks[new Point(0, 0)])` | The generator never clobbers authored chunks. |
| 252 | TerrainHash_TracksStreamedChunks_AndRewindsWithThem | KEEP-INVARIANT | - | no | `Assert.Equal(before, chunks.TerrainHash); Assert.Equal(incremental, chunks.TerrainHash)` | Hash and journal round trip (MAP.md:64, EnsureChunk/DropChunk XOR). Its comment names the bug it guards. |
| 281 | SimStep_StreamsAheadOfAWalkingPlayer_AndTheGroundIsAlwaysThere | KEEP-INVARIANT | - | no (§5 history) | `Assert.Equal(TileState.Solid, chunks.GetCellState(gtx, gen.SurfaceY(gtx)))` | Ground is always loaded under the player. BACKLOG §5 (around :220 and :277) records that it went green 2026-09-04 and was removed from the table. |
| 313 | RollbackAcrossAStreamingBoundary_ReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.True(live[i] == replay[i], ...)` | Rollback determinism across streaming. |
| 359 | SpiresStage_LoadsEndless_AndDropsThePlayerOnTheSurface | KEEP-INVARIANT | - | no | `Assert.InRange(above, 0f, 20f * Chunk.TileSize); Assert.True(sim.Player.Body.Position.Y < surfacePx + 4f * Chunk.TileSize, ...)` | Spawns above ground and does not sink. Goes through the real Simulation(GameConfig, Stage) ctor. MIX: `LoadedChunkCount > 100` mirrors the stream radius. |
| 391 | AdventureStage_IsGentleDirtHills_OverStone | KEEP-DOCUMENTED | - | no | `Assert.True(maxStep <= 1, ...); Assert.InRange(hi - lo, 6, 30); Assert.Equal(depth < 10 ? TileType.Dirt : TileType.Stone, t.Type)` | PLANT_SEEDS_PLAN.md:43 and :234-237 (rolling dirt hills, ten tiles of dirt over stone). MIX: the 6..30 relief band is a hand number. |

#### MTile.Tests/Sim/LevelWriterTerrainTests.cs — class LevelWriterTerrainTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 20 | EditorSetCell_IsInstantAndReportsChanges | KEEP-DOCUMENTED | - | no | `Assert.False(broke); // an edit, not a break` | World/MAP.md:46 (`OnTileBroken` is not fired by `EditorSetCell`) and TODO_GROUP_D_PLAN.md:153 (instant edit). The return-value contract is the API. |
| 40 | Overwrite_RoundTripsEditsAndKeepsUntouchedChunksProcedural | KEEP-INVARIANT | - | no | `Assert.Equal(solid, reloaded.GetCellState(gtx, gty) == TileState.Solid); Assert.False(files.ContainsKey("1,1"))` | Save/reload round trip: unknown JSON keys survive and untouched rule chunks stay procedural. |

#### MTile.Tests/Sim/SpikeOverlayCrystalTests.cs — class SpikeOverlayCrystalTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 52 | Lifecycle_SpikePreset_IsOneSecondSeed_QuarterSecondFlash_PermanentGrown | KEEP-DOCUMENTED | - | no | `Assert.Equal(60, l.SeedFrames); Assert.Equal(15, l.FlashFrames)` | The numbers are pinned but doc'd: BLOCK_OWNERSHIP_SPIKES.md:31 ("1.0 s seed + 0.25 s flash"), TODO_CAMPAIGN.md:131-132, OVERVIEW:185 ("1.25 s arming timer"). |
| 67 | Lifecycle_FiniteGrown_ReachesGone | KEEP-INVARIANT | - | no | `Assert.Equal(CrystalPhase.Gone, l.PhaseAt(20)); Assert.Equal(0.5f, l.PhaseProgress(5), 4)` | Pure-function contract of CrystalLifecycle with arbitrary arguments. |
| 81 | SeedAndFlash_AreHarmless_GrownSpikeDamages | KEEP-DOCUMENTED | - | no | `Assert.Equal(p2.MaxHealth, p2.Health)` while not grown; `Assert.Equal(life.FramesToGrown, firstHurtElapsed)` | Only an armed spike damages (OVERVIEW:185, TODO_CAMPAIGN.md:28-30 #8). Reads FramesToGrown. |
| 117 | SeedPhase_IsVisibleAsSeedThenFlash | KEEP-DOCUMENTED | - | no | `Assert.Equal(59, phases.FindAll(p => p == CrystalPhase.Seed).Count); Assert.Equal(15, ...Flash...)` | Same doc'd 1.0 + 0.25 s. MIX: 59/15 are literal mirrors. Rewrite candidate: read them from `SpikePlacement`. |
| 136 | Input_RmbWithSpikesSelected_SeedsThenGrows | KEEP-DOCUMENTED | - | no | `Assert.True(sim.Chunks.SpikeSeeds.Has(gx, Spot)); Assert.True(sim.Chunks.IsArmedSpike(gx, Spot))` | Shift+RMB places a seeding spike (todo_done.txt:158-166, OVERVIEW:185). Holding does not re-charge. |
| 161 | BreakingTheBlockUnderASeed_RemovesIt_NoSpikeEverGrows | KEEP-DOCUMENTED | - | no | `Assert.False(chunks.SpikeSeeds.Has(7, Spot)); Assert.Equal(0, SpikeTiles.Count(chunks))` | Spikes fall with their support and any hit knocks them off (BLOCK_OWNERSHIP_SPIKES.md:28-31, TODO_CAMPAIGN.md:128, PLANT_SEEDS_PLAN.md:377). |
| 191 | SnapshotMidSeed_RestoresAndReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.Equal(sums[f], sim.Checksum())` | Rollback round trip. |
| 222 | Checksum_SeesSeedAndItsClock | KEEP-INVARIANT | - | no | `Assert.NotEqual(a, b); Assert.NotEqual(b, c)` | The checksum covers the sparse table (MAP.md:69 rule). |

#### MTile.Tests/Sim/SpikeOverlayCrystalWaveTests.cs — class SpikeOverlayCrystalWaveTests — 14 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 86 | Wave_RootWarnsAboutOneSecond_ThenFrontPropagatesFast | KEEP-DOCUMENTED | - | no | `Assert.InRange(firstGrown - firstSeed, CrystalWave.Root.FramesToGrown - 1, ...); Assert.InRange(frontFrame20 - frontFrame10, 10 * CrystalWave.FollowFramesPerCell - 6, ...)` | TODO_CAMPAIGN.md:104-106 (root warning 0.8 + 0.2 s, front 3 frames/cell). Reads its constants from code. |
| 116 | Wave_LeavesRootingThorns_OnTheSurfacesItTouched_AndNoBlocks | KEEP-DOCUMENTED | - | no | `Assert.Empty(sim.Chunks.ActiveSprouts); Assert.True(rooting > 3)` | OVERVIEW:186 and todo_done.txt:42 (the spike avalanche leaves rooting thorns); MAP.md:63 (crystals are not tiles). MIX: `peak > 20` is a loose floor. |
| 140 | SeedAndFlash_Harmless_GrownDamages_CrystalBreaks_CapHolds | KEEP-DOCUMENTED | - | no | `Assert.True(brokenAfter > brokenBefore...); Assert.True(hp0 - p2.Health - thornLoss <= CrystalWave.WaveDamageCap + 1e-3f...)` | TODO_CAMPAIGN.md:62-63 (a crystal breaks when it hurts; per-wave cap per victim; no damage while forming). |
| 182 | Launcher_IsImmune_StandingInItsOwnWave | KEEP-DOCUMENTED | - | no | `Assert.Equal(sim.Player.MaxHealth, sim.Player.Health)` | BLOCK_OWNERSHIP_SPIKES.md:41-42 (the placer's side never takes damage); TODO_CAMPAIGN.md:120 (affects opposing bodies only). |
| 191 | FormingCrystals_PushBodyOut_WithoutDamage | KEEP-DOCUMENTED | - | no | `Assert.Equal(p2.MaxHealth, p2.Health); Assert.True(minVy <= -CrystalWave.PushSpeed * 0.5f \|\| minY < y0 - 3f, ...)` | TODO_CAMPAIGN.md:63 ("While forming, crystals push bodies out (no damage while growing)"). Reads PushSpeed from code. |
| 216 | WallStopsTheWave_NothingBeyond | KEEP-DOCUMENTED | - | no | `Assert.True(ball.StoppedAtWall); Assert.True(maxX < 20, ...)` | TODO_CAMPAIGN.md:64 and :112-114 (stops at barricades; banks at walls like an avalanche). |
| 233 | WallRaisedAcrossPendingWave_CutsIt | KEEP-DOCUMENTED | - | no | `Assert.True(maxGrownX < 16, ...)` | TODO_CAMPAIGN.md:120-121 ("building over a pending crystal evicts it (lets a wall built in the path cut the wave)"). |
| 255 | SnapshotMidWave_RestoreReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.Equal(sums[f], sim.Checksum())` | Rollback round trip. |
| 294 | TapInSolid_IsAChargePress_NoSpike_NoWave | KEEP-DOCUMENTED | - | no | `Assert.True(sim.Player.CurrentActionVars.ChargeGesture); Assert.Equal(0, SpikeTiles.Count(sim.Chunks))` | todo_done.txt:158-166 (a press in solid is a charge; a plain-RMB tap no longer spikes). |
| 311 | ChargePress_SurvivesAHandDriftAcrossACellEdge | KEEP-REGRESSION | - | no | `Assert.True(sim.Player.Abilities.Meters.EruptMove > 60f, ...); Assert.Equal(0, sim.Chunks.SpikeSeeds.Count)` | The "can't charge the wave the second time" bug (todo_done.txt:159-166, efa55b6). MIX: the `> 60` meter floor is a hand number. |
| 329 | Stroke_FromAir_SpikesTheSurfaceItSkims | KEEP-DOCUMENTED | - | no | `Assert.True(onFloor >= 3...); Assert.Equal(0f, sim.Player.Abilities.Meters.EruptMove)` | todo_done.txt:162-166 (a press in air is a stroke that never charges), BLOCK_OWNERSHIP_SPIKES.md:24-25 (painted spike mass seeks a surface). The test was renamed from `..._SpikesEachSolidCellTheBallCrosses`, the name todo_done.txt:166 still cites. |
| 350 | HoldAboveTheFloor_SpikesSpreadOverTheSurfaceBelow | KEEP-DOCUMENTED | - | no | `Assert.True(late >= 2...); Assert.True(late > early, ...)` | Spike mass seeks the surface through TileMassField spill (BLOCK_OWNERSHIP_SPIKES.md:24-25, MAP.md:41). Monotone claim. |
| 365 | ShiftRmb_PlacesOneSpike_OnTheOpenCellBesideSolid | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, SpikeTiles.Count(sim.Chunks)); Assert.Equal(0f, sim.Player.Abilities.Meters.EruptMove)` | todo_done.txt:165 ("Shift+RMB is the deliberate spike"); TODO_CAMPAIGN.md:117. |
| 389 | ChargedFastRelease_LaunchesWave_NoSpikes_AndASecondRightAway | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, CrystalBalls(sim)); Assert.True(m.CrystalWaveReady)` | todo_done.txt:139 ("Remove the cooldown from spike avalanche", 8 -> 0). |

#### MTile.Tests/Sim/SpikeOverlayRotTests.cs — class SpikeOverlayRotTests — 12 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 46 | ThornOnNaturalGround_EatsItsBlock_AndNeverPastItsReach | KEEP-DOCUMENTED | - | no | `Assert.Equal(W * (Deep - 1), Solid(...)); Assert.InRange(lost, 1, 1 + 2 * ThornRot.MaxSetSide)` | OVERVIEW:186 and todo_done.txt:40-42 (natural blocks rot only within 1 sideways / 2 up of the source). Reads its constants from ThornRot. |
| 64 | ThornAtTheFootOfAFreshTower_RotsUpThroughIt_WhoeverBuiltIt (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.True(left < 10)` | OVERVIEW:186 ("Into player blocks under 30 s old (either player's) it spreads without limit"). |
| 78 | SolidifiedBuild_RotsOnlyWithinReachOfTheThorn | KEEP-DOCUMENTED | - | no | `Assert.True(m.IsSolidCell(x, y), $"({x},{y}) rotted")` | OVERVIEW:186 (solidified blocks rot only within reach). Reads SolidifyFrames and MaxSetUp. |
| 92 | OnlyRootingThorns_OnBreakableBlocks_Rot | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, m.Rot.Count)` | OVERVIEW:186 and MAP.md:21 (only `rooting: true` roots; stage spikes do not). The Hardened/bedrock half is code-only. |
| 105 | KnockingAThornOffBeforeItRoots_SavesTheBlock | KEEP-INVARIANT | - | no | `Assert.False(m.Rot.IsRooting(...)); Assert.Equal(0, m.Rot.Count)` | No leaked state: a removed thorn must not keep rooting. |
| 117 | SnapshotMidRot_ReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.Equal(sums[i], m.ChecksumTerrain())` | Rollback round trip. |
| 135 | StrengthTable_ThornInfestedBlocks_Lose80PercentDurability | KEEP-DOCUMENTED | - | no | `Assert.Equal(0.2f, MaterialStrengths.ThornInfestedDurabilityScale, 4)` | todo_done.txt:16 ("Thorn-infested blocks lose 80% durability"). The 0.2 is doc'd. |
| 157 | InfestedBlock_BreaksAt20PercentNormalDamage_WhileUninfestedRequires100Percent (Theory x3) | KEEP-DOCUMENTED | - | no | `Assert.True(m.DamageCell(10, FloorRow, normalMax * 0.11f)); Assert.False(m.DamageCell(30, FloorRow, normalMax * 0.95f))` | Same rule, todo_done.txt:16. |
| 185 | PreDamagedBlock_Above20Percent_BreaksCleanlyOnceInfested | KEEP-DOCUMENTED | - | no | `Assert.False(m.IsSolidCell(20, FloorRow)); Assert.False(m.Rot.Has(20, FloorRow))` | Consequence of the 80% rule (todo_done.txt:16, ThornRot.cs:106-108 comment). |
| 205 | ThornRot_SelfEatDuration_MatchesEatSeconds_Not5xFaster (Theory x3) | KEEP-REGRESSION | - | no | `Assert.True(m.IsSolidCell(10, 10), "Block broke too fast ...")` | Pins the 5x-too-fast eat bug that came in with the 0.2 scale (ThornRot.cs:106-110). Reads EatSeconds. |
| 235 | CombatSystem_RespectsInfestedEffectiveMaxHP_ForMaterialCapAndRecoilGates | KEEP-DOCUMENTED | - | no | `Assert.Equal(0f, m.Damage.Get(25, FloorRow)); Assert.Equal(Vector2.Zero, combat.PeekRecoil(4))` | Extends the 80% rule (todo_done.txt:16) to the TileMaxMaterialHP and recoil gates. That extension is weak: code comment only (ThornRot.cs:108). |
| 284 | ThornRot_EmitsGrowAndCrumbleEvents_AcrossLifecycle | KEEP-DOCUMENTED | - | no | `Assert.Contains(grows, g => g.kind == ThornRot.GrowKindSpread); Assert.Contains(crumbles, c => c.stage == ThornRot.CrumbleStageBreak ...)` | todo_done.txt:15 (thorn growth and crumble sounds); a presentation event contract. |

#### MTile.Tests/Sim/SpikeOverlayTests.cs — class SpikeOverlayTests — 17 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 88 | Num5_SelectsSpikes_AndNumberKeysReturnToMaterial | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Spike, sim.Player.ActiveBlockType)` | OVERVIEW:133 and :230 ("1-4 materials, 5 = Spike material"). |
| 100 | Spikes_CannotBePlacedInUnsupportedAir | KEEP-DOCUMENTED | - | no | `Assert.Equal(0, SpikeTiles.Count(sim.Chunks))` | BLOCK_OWNERSHIP_SPIKES.md:23-24 ("open cell touching solid on any face") and OVERVIEW:185. |
| 117 | Spikes_OnAnyFace_CostTwiceStone_AndCarryPlacerTeam | KEEP-DOCUMENTED | - | no | `Assert.Equal(2f * stone, MaterialStrengths.SpikeBuildCost, 4); Assert.InRange(spent, 2f * stone - 0.6f, ...)` | BLOCK_OWNERSHIP_SPIKES.md:37-38 (2x stone) and OVERVIEW:185. Reads costs from MaterialStrengths. The -0.6 slack on spend is unexplained. |
| 153 | TryRequestSpike_NeedsAnOpenCellTouchingSolid_OnAnyFace | KEEP-DOCUMENTED | - | no | `Assert.False(chunks.TryRequestSpike(3, FloorRow - 3, Teams.Player)); Assert.Equal(3, chunks.GetCellTeam(5, FloorRow + 2))` | BLOCK_OWNERSHIP_SPIKES.md:23-27 (any face; team up to four). |
| 167 | SpikeTile_DoesNotBlock_AndABlockOverwritesIt | KEEP-DOCUMENTED | - | no | `Assert.False(TileQuery.IsSolidAt(...)); Assert.Equal(TileState.Sprouting, ...)` | BLOCK_OWNERSHIP_SPIKES.md:23,26 (non-blocking; "a block built onto a spike replaces it like air"). |
| 181 | SpikeTile_RawTileDamageKnocksItOff_AndItFallsWithItsSupport | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Empty, chunks.GetCellState(5, FloorRow - 1)); Assert.Equal(TileState.Spike, chunks.GetCellState(35, FloorRow - 1))` | BLOCK_OWNERSHIP_SPIKES.md:29-30 and PLANT_SEEDS_PLAN.md:377-378 (raw tile damage clears outright; a spike falls when its last support breaks). |
| 204 | SpikeTile_TakesTwoPokes_OrOneHeavierHit | KEEP-DOCUMENTED | - | no | `Assert.False(chunks.HitSpike(5, y, hitId: 11, poke)); Assert.True(chunks.HitSpike(5, y, hitId: 12, poke))` | PLANT_SEEDS_PLAN.md:373-377 ("Settled 2026-11-20"; comes off at 0.35; once per attack). Reads Toughness. |
| 233 | SpikeTile_HandPlaced_ComesOffToASecondSlash | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Spike, ...)` after one swing; `Assert.Equal(TileState.Empty, ...)` after two | PLANT_SEEDS_PLAN.md:373-376 ("Hand-placed and thorn-grown spikes alike"). It contradicts World/MAP.md:100 and BACKLOG 3.19(3); see the notes. |
| 259 | SpikeWear_SurvivesSnapshotRestore | KEEP-INVARIANT | - | no | `Assert.Equal(sum, sim.Checksum()); Assert.Equal(poke, sim.Chunks.SpikeWear.WearAt(20, y), 4)` | Rollback and checksum coverage of the wear table. |
| 279 | OpposingPlayer_StandingOnSpikes_TakesTickingDamage | KEEP-DOCUMENTED | - | no | `Assert.InRange(drops.Count, 3, 5); Assert.Equal(SpikeContactSystem.ContactDamage, d, 2)` | BLOCK_OWNERSHIP_SPIKES.md:39-46 (opposing side only; per-victim cooldown about 0.5 s). MIX: the 3..5 count mirrors the 0.5 s cooldown over 2 s instead of reading the constant. |
| 295 | Placer_AndOwnSide_TakeNoSpikeDamage | KEEP-DOCUMENTED | - | no | `Assert.Equal(p1.MaxHealth, p1.Health)` | BLOCK_OWNERSHIP_SPIKES.md:27-28 and :41-42. |
| 311 | SpikeDamage_IsAPureTeamTest_EvenInCoop | KEEP-DOCUMENTED | - | no | `Assert.True(p2.Health < p2.MaxHealth); ... Assert.Equal(hp, p2.Health)` | BLOCK_OWNERSHIP_SPIKES.md:27-28 ("a pure team test, no co-op exemption"). |
| 328 | KnockedIntoSpikes_AtSpeed_HurtsMuchMore | KEEP-DOCUMENTED | - | no | `Assert.True(firstTick >= 4f * SpikeContactSystem.ContactDamage...); Assert.Equal(SpikeContactSystem.DamageForSpeed(vyAtLanding), firstTick, 1)` | BLOCK_OWNERSHIP_SPIKES.md:43-45 (scaled by impact velocity, ~0.25 -> ~1.5 HP). MIX: the 4x floor and the >300 px/s drop are hand numbers, but the doc's ratio is 6x. |
| 356 | LaunchedSideways_IntoSpikedWall_HurtsMoreThanWalking | KEEP-DOCUMENTED | - | no | `Assert.True(firstTick > SpikeContactSystem.ContactDamage, ...)` | BLOCK_OWNERSHIP_SPIKES.md:43-44 ("knocked into spikes hurts a lot more"). |
| 380 | OpposingEntity_OnSpikes_TakesDamage_SameSideEntityDoesNot | KEEP-DOCUMENTED | - | no | `Assert.True(enemy.Health < e0); Assert.Equal(f0, friendly.Health)` | BLOCK_OWNERSHIP_SPIKES.md:40-41 ("Bodies of an opposing faction/team"); OVERVIEW:185. |
| 403 | SpikeState_SurvivesSnapshotRestore_AndReplaysIdentically | KEEP-INVARIANT | - | no | `Assert.Equal(sums[f], sim.Checksum()); Assert.Equal(hp[f], p2.Health)` | Rollback across a placement and contact ticks. |
| 442 | Checksum_SeesSpikeTiles_AndTheirTeam | KEEP-INVARIANT | - | no | `Assert.NotEqual(a.TerrainHash, b.TerrainHash)` | The hash includes the team (OVERVIEW:185, "journaled + hashed with the cell"). |

#### Totals

| Category | Count |
|---|---|
| KEEP-INVARIANT | 34 |
| KEEP-DOCUMENTED | 65 |
| KEEP-REGRESSION | 4 |
| SUSPECT-PINNED-NUMBER | 2 |
| SUSPECT-SNAPSHOT | 0 |
| SUSPECT-ASSUMED-DESIGN | 0 |
| SUSPECT-VACUOUS | 3 |
| SUSPECT-STALE | 0 |
| **Total methods** | **108** |

Red in today's run: 0. Skipped: 0.

#### Batch notes

**Patterns**
- These areas are unusually well documented. Most numbers come from settled plans:
  - AVALANCHE_RIDING_V2;
  - TODO_CAMPAIGN #4/#7/#8, whose "Decisions" and "agent's calls (defaults in force)" sections are recorded in a plan, so they count as decided;
  - BLOCK_OWNERSHIP_SPIKES, including its 2026-11-07 superseded note;
  - PLANT_SEEDS_PLAN's 2026-11-20 settlement;
  - todo_done.txt;
  - OVERVIEW:185-186 and :198.
- Many tests read their constants from code (`CrystalWave.*`, `ThornRot.*`, `SpikeContactSystem.*`, `MaterialStrengths.*`).
- Pinned numbers are mostly loose sanity floors, recorded as MIX notes.
- The only real suspects are the two avalanche ride diagnostics that assert only NaN (`RelativeSteering`, `JumpInheritance`), and `JumpNearEndOfWave`'s hard 100 px/s jump boost.

**Doc contradictions**
- **World/MAP.md:100 and BACKLOG.md:101 (3.19 item 3) are stale.** Both say hand-placed spikes are never knocked off by hits, because CombatSystem's tile pass collects Solid cells only.
  - PLANT_SEEDS_PLAN.md:373-377 (settled 2026-11-20, `TileSpikeWear`) says every spike comes off to attacks.
  - The green test `SpikeOverlayTests.SpikeTile_HandPlaced_ComesOffToASecondSlash` shows a real ground slash removing a hand-placed spike.
  - OVERVIEW:185 ("knocked off by any hit in `DamageCell`") is also half-stale: attacks now wear spikes (two pokes), and only raw tile damage clears them outright.
- **World/MAP.md:9 and :81 are stale on TileType.** They list a 6-type `TileType` and `TileTypes.Count (6)`. TODO_GROUP_D_PLAN.md:15 says 17, and the forest tests use Wood, Leaves, Planks, Ore and others.
- **todo_done.txt:166 cites a renamed test.** It names `Stroke_FromAir_SpikesEachSolidCellTheBallCrosses`; the test is now `Stroke_FromAir_SpikesTheSurfaceItSkims`.
- **The "AvalancheRideTests ×1" in BACKLOG §5.23 is ambiguous.** It sits under the bot group, so it is most likely `BotManeuverAvalancheRideTests`, a substring match, and not this class. None of this class's methods are red today, so I left `§5` unmarked.

**Possible bugs and emergent behaviour**
- **Two tests disagree on sprout faces.**
  - `AvalancheOrderingTests.ManualSprouts_UntaggedRequest_KeepsSymmetricShellSemantics` is green. It asserts that a cell with solid below and solid to the left gets `Below | Left` faces.
  - `SproutGraphTests.Request_WithTwoSolidNeighbours_GrowsOutOfBothFaces` asserts the same rule. It is red today, and BACKLOG §5 calls it "undiagnosed".
  - The green twin suggests the red one is harness rot (its `Wall()` fixture or coordinates) and not a regression in shell semantics. Worth a look by the triage agent.
- **NoProximityTheft probes much further out than the plan asks.** It runs the wave 8 tiles from the player; V2:115 specifies one tile. The edge case the plan cares about is untested.
- **Several V2 Part 1 items exist only as scaffolds or not at all.**
  - The shape-invariance lever test (V2:133-134) never landed; `ShapeInvariance_*` only checks determinism.
  - No rollback-mid-ride test with live carry `MovementVars` (V2:119-121) exists in these files. `AvalancheWallTests.SnapshotMidFlight` has no rider in `TerrainCarried`.
  - Continuity ("one ride, one run", V2:18) is not asserted anywhere in this batch.
- **`EndOfWave_PreservesMomentumIntoCoast` can pass without checking momentum.** Its horizontal check is skipped when `endVx <= 30`. For some rows (75 deg, small budget) the momentum half may never run.
- **`NonRider_PinnedAgainstWall_TakesHeavyCrush` fakes its stun.** It calls `p1.Combat.OnHitRegistered` directly every 30 frames instead of landing a real hit. A real stun-then-pin combo is never exercised.
- **`ForestSpawnSpots` checks a hand-mirrored column.** It hard-codes P2 at tile 9. If `SecondPlayerOffset` changes, it silently checks the wrong column.

**Helpers a deletion would orphan**
- Deleting `RelativeSteering_*` or `JumpInheritance_*` orphans nothing; `AvalancheHarness` and `RunScriptedRide` are used by the other ride tests.
- `RunWithMassBall` (AvalancheRideTests:131) is used only by `RealMassBall_RidesComparablyToScriptedWave`.
- `ZzzAvalancheForecastCost` is self-contained.


### Batch H1: simcore (sim, snapshot, rollback, net, lobby, config layout, camera, match rules)

Classifier: read-only. Red/skip status comes from `.sweepscratch/red.txt` and `skipped.txt`. Geometry facts: `Chunk.TileSize = 11` (World/Chunk.cs:8, was 16), `PlayerCharacter.Radius = 12`, and `ParkourEnabled` is **false** in `configs/movement_config.json:56` but **true** as the C# default (`MovementConfig.cs:217`), which is the default every test runs on.

#### MTile.Tests/Animation/TraceExportTests.cs — class TraceExportTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 26 | Export_SimDriven_HoldRightFlat | SUSPECT-VACUOUS | high | no | (no Assert; `Save("holdright_flat.csv", csv)`) | A standing CSV-export tool for notebooks/anim_traces.ipynb that asserts nothing. Don't delete the tool: move it to a `Zzz*` or tool harness so it stops counting as a test. |
| 60 | Export_ConstantVelocity (Theory x2) | SUSPECT-VACUOUS | high | no | (no Assert; `Save($"constant_{label}_{(int)vx}.csv", csv)`) | Same: an export tool with no assertion. It also writes `.probe/traces/` on every full run. |

#### MTile.Tests/ConfigLayoutTests.cs — class ConfigLayoutTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 60 | EveryRuntimeConfigLivesUnderConfigsAndParses | KEEP-DOCUMENTED | - | no | `Assert.True(File.Exists(path), $"Missing {…}")` | CLAUDE.md "Config & assets at runtime" (all configs live in `configs/`; "ConfigLayoutTests guards the pairing"). |
| 83 | NoConfigIsLeftBehindAtTheRepoRoot | KEEP-DOCUMENTED | - | no | `Assert.False(File.Exists(Path.Combine(root, name)), …)` | CLAUDE.md config section: edit the `configs/` originals. |
| 98 | DesktopHostCopiesConfigsToTheSameSubPathTheLoaderUses | KEEP-DOCUMENTED | - | no | `Assert.True(File.Exists(Path.Combine(outDir, "configs", name)), …)` | CLAUDE.md: each host copies `configs/` "at the same sub-path", and that match is load-bearing. NOTE: it silently returns when `MTile.Desktop/bin/Debug/net8.0` is absent (it is absent in this worktree), so it is green-by-skip in any test-only build. |
| 128 | ShippedMovementConfigMatchesTheCodeDefaultsTestsRunOn | KEEP-DOCUMENTED | - | red §5 | `Assert.True(diffs.Count == 0, "…testing tuning the game does not ship: …")` | Its rationale is in the code comment and in memory "bot-evals-load-shipped-configs". BACKLOG §5 notes it is red on `ParkourEnabled` alone (JSON false, C# true). The red is a real finding and not rot: the suite validates parkour, which does not ship. |

#### MTile.Tests/LobbyHelloTests.cs — class LobbyHelloTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 11 | HelloRoundTrips | KEEP-INVARIANT | - | no | `Assert.Equal("depths", stage)` | Codec round trip. |
| 22 | AckIsLobbyPacketButNotHello | KEEP-INVARIANT | - | no | `Assert.False(LobbyHello.TryDecodeHello(ack, out _, out _))` | Tag disambiguation (API contract). |
| 30 | InputPacketsAreNeverLobbyPackets | KEEP-INVARIANT | - | no | `Assert.False(LobbyHello.IsLobbyPacket(InputCodec.Encode(in pkt)))` | The two packet families share a channel and must never alias. |
| 42 | BuildIdIsStable | KEEP-DOCUMENTED | - | no | `Assert.NotEqual("unknown", LobbyHello.BuildId)` | CLAUDE.md rollback section: both peers must run the same build, so a real build id is load-bearing. The first line, `Equal(BuildId, BuildId)`, is near-vacuous. |
| 49 | RematchRoundTripsAndIsNotHelloOrAck | KEEP-INVARIANT | - | no | `Assert.Equal(7, round)` | Codec round trip plus disambiguation. |
| 61 | RoundZeroIsSentBare | KEEP-INVARIANT | - | no | `Assert.Same(bytes, LobbyHello.WrapRound(0, bytes))` | Wire-compat contract: round 0 stays the old bare format. |
| 72 | LaterRoundsArePrefixedAndUnwrapToTheSamePacket | KEEP-INVARIANT | - | no | `Assert.Equal(bytes, inner)` | Wrap/unwrap round trip. |
| 90 | LobbyPacketsAndTruncatedPrefixesDoNotUnwrap | KEEP-INVARIANT | - | no | `Assert.False(LobbyHello.TryUnwrapRound(new byte[] { LobbyHello.RoundTag, 1 }, …))` | Malformed input is rejected. |

#### MTile.Tests/LobbyStageCatalogTests.cs — class LobbyStageCatalogTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 14 | EveryLobbyStageIsRegisteredWithMatchingFlags | KEEP-INVARIANT | - | no | `Assert.True(stage.Coop == entry.Coop, …)` | Consistency between two hand-written tables (no tuning). |
| 32 | NamesAreUniqueAndFindIsCaseInsensitive | KEEP-INVARIANT | - | no | `Assert.Null(LobbyStages.Find("no-such-stage"))` | API contract. |

#### MTile.Tests/Sim/CorrectorSnapshotTests.cs — class CorrectorSnapshotTests — 2 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 39 | SnapshotMidVault_RestoreReplaysBitForBit | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback bit-identity mid-maneuver. Caveat: it needs ParkourState, which the shipped config disables. |
| 82 | CorrectorCost_VaultHeavyCourse_StaysUnderBudget | KEEP-DOCUMENTED | - | red §5 | `Assert.True(msPerTick < 0.5, …)` | Plans/BALLISTIC_CORRECTOR_PLAN.md:348 ("well under 0.1 ms/player/tick"). BACKLOG 5.9 and the §5 table say it is always marginal in Debug (0.8–1.2 ms). Red = wall-clock perf gate in a Debug test host. Triage: move it to MTile.Bench or make it Release-only rather than delete. |

#### MTile.Tests/Sim/InputCodecTests.cs — class InputCodecTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 37 | RoundTrips_AllFieldsAndWindow | KEEP-INVARIANT | - | no | `Assert.True(InputCompare.Equal(inputs[i], back.Inputs[i]), …)` | Wire codec round trip; screen pos dropped (GGPO_PLAN §E). |
| 72 | EachFlagBit_RoundTripsAlone | KEEP-INVARIANT | - | no | `"flag bit {bit} lost on the wire"` | Each bit survives. |
| 85 | Decode_RejectsTruncatedAndMalformed | KEEP-INVARIANT | - | no | `Assert.False(InputCodec.TryDecode(bytes[..^1], out _))` | Malformed input is rejected without throwing. |
| 100 | EmptyWindow_RoundTrips | KEEP-INVARIANT | - | no | `Assert.Equal(InputCodec.HeaderBytes, bytes.Length)` | Edge case of the codec. |

#### MTile.Tests/Sim/MatchRollbackTests.cs — class MatchRollbackTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 32 | BothPeers_AgreeOnTheFinalVerifiedResult | KEEP-DOCUMENTED | - | no | `Assert.True(a.Final && a.Verified, …); Assert.Equal(a.EndChecksum, b.EndChecksum)` | Plans/QUICK_MATCH_PLAN.md §4 (Final/Verified semantics), lines 60-61. `KosP2 == 3` follows from first-to-3 (line 7). |

#### MTile.Tests/Sim/MatchRulesSimulationTests.cs — class MatchRulesSimulationTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 27 | VoidDeath_IsCreditedToTheOpponent | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, g.KosScored(1))` | QUICK_MATCH_PLAN.md:7 "ring-outs are KOs". |
| 43 | FirstToThree_WinsOnTheThirdKo | KEEP-DOCUMENTED | - | no | `Assert.Equal(MatchResult.P1Win, g.Result)` | QUICK_MATCH_PLAN.md:7 and §4 `Duel => new(3, …)`. |
| 58 | SimultaneousKosAtTwoAll_PlayOnUntilSomeoneLeads | KEEP-DOCUMENTED | - | no | `Assert.Equal(MatchResult.Running, g.Result)` at 3-3 | QUICK_MATCH_PLAN.md:8. |
| 72 | FrameLimit_IsADrawWhateverTheScore | KEEP-DOCUMENTED | - | no | `Assert.Equal(MatchResult.Draw, g.Result)` | QUICK_MATCH_PLAN.md:7 "then a draw whatever the score". |
| 84 | WinOnTheLimitFrame_IsAWin | KEEP-DOCUMENTED | - | no | `Assert.Equal(MatchResult.P2Win, g.Result)` at frame 40 | Boundary of the same rule. Win precedence on the limit frame is implied by the plan, not stated: weakest row here. |
| 94 | AfterTheEnd_ScoreFreezesButPlayGoesOn | KEEP-DOCUMENTED | - | no | `Assert.Equal(end, g.MatchEndFrame)` | QUICK_MATCH_PLAN §4 (MatchEndFrame/Result). Freeze-after-end is from the test header; the plan implies it. |
| 110 | NoRules_NeverScores_AndRulesLockAfterTheFirstStep | KEEP-DOCUMENTED | - | no | `Assert.Throws<InvalidOperationException>(() => g.Rules = MatchRules.Duel)` | QUICK_MATCH_PLAN §4 "Rules (set once before the first Step)", "0 = that limit is off". |
| 122 | MatchState_SurvivesSnapshotRestore | KEEP-INVARIANT | - | no | `Assert.Equal(sum, g.Checksum())` | Rollback round trip. |
| 145 | OfflineTracker_IsFinalAndVerifiedAtTheEnd | KEEP-DOCUMENTED | - | no | `Assert.True(v.Final && v.Verified)` | QUICK_MATCH_PLAN.md:61 "Offline, both are true as soon as the match ends". `SecondsLeft == 10` is derived from the 600f limit. |

#### MTile.Tests/Sim/NetSoakTests.cs — class NetSoakTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 25 | ShippedConfigs_AreUndoneAfterASoak | KEEP-INVARIANT | - | no | `Assert.Equal(stone, MaterialStrengths.MaxHPFor(TileType.Stone))` | No leaked process-wide state (CLAUDE.md parallelization note). |
| 222 | EveryFrameRolledBack_MatchesTheUntouchedRun | KEEP-INVARIANT | - | no | `Assert.True(bad.Count == 0, …)` | Rollback equals the untouched run on shipped stages. |
| 250 | TwoPeersOnABadLink_MatchTheUntouchedRun | KEEP-INVARIANT | - | no | `Assert.True(bad.Count == 0, …)` | Determinism through the real wire format. |
| 281 | EarlierAndParallelMatches_LeaveNothingBehind | KEEP-INVARIANT | - | no | `Assert.True(bad.Count == 0, …)` | No cross-sim leakage (CLAUDE.md determinism rule "no sim-affecting static mutable state"). |

#### MTile.Tests/Sim/PullPointSnapshotTests.cs — class PullPointSnapshotTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 71 | MidPeel_SnapshotRestore_ReproducesGroupBitForBit | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback gate (BLOCK_THROW_PLAN Phase 1). Its preconditions guard against a vacuous pass. |
| 150 | HeldBallAndThrow_SnapshotRestore_ReproducesBitForBit (Theory x3) | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Same, for the ball/release phases. |
| 195 | PointDeadAfterSnapshot_IsRehydratedWithItsGroup | KEEP-INVARIANT | - | no | `Assert.Equal(atK, Probe(sim))` | Rehydrate path. |

#### MTile.Tests/Sim/RollbackHarnessTests.cs — class RollbackHarnessTests — 9 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 201 | ZeroLatency_NeverRollsBack_PeersAgree | KEEP-INVARIANT | - | no | `Assert.Equal(0, h.A.RollbackCount)` | Input delay hides 1-tick delivery (protocol property). |
| 217 | LatencyAndLoss_RollsBack_AndReconstructsTheReference | KEEP-INVARIANT | - | no | `Assert.Equal(truth, lossyA)` | Rollback reconstructs the true timeline. |
| 322 | LatencyAndLoss_TerrainAlsoReconstructsTheReference | KEEP-INVARIANT | - | no | `Assert.Equal(truth, lossyA)` | Same, with a terrain signature. |
| 494 | BurstLoss_ShowsWhereTheProtocolBreaks (Theory x10) | KEEP-INVARIANT | - | no | `Assert.True(h.A.WorstRollbackDepth < RollbackSession.BufferLen …)` | Mostly a printed measurement. The one assert is structural (never deeper than the ring). |
| 523 | OneDirectionalBurst_PastRedundancyWindow_StillConverges | KEEP-REGRESSION | - | no | `Assert.Equal(ProbeFull(h.A.Sim), ProbeFull(h.B.Sim))` | Its comment says "This diverged permanently before the stall gate moved onto _confirmedThrough". |
| 546 | DeadPeer_StallsRatherThanForking_AndReportsIt | KEEP-INVARIANT | - | no | `Assert.True(ahead <= RollbackSession.InputFrameDelay + RollbackSession.StallSlack, …)` | Reads its bounds from session constants. |
| 579 | Checksum_CatchesATerrainOnlyDifference | KEEP-REGRESSION | - | no | `Assert.NotEqual(a.Checksum(), b.Checksum())` | "The guard used to fingerprint bodies/health/entities only". `BreakCell(19, 3)` relies on Floor() geometry, but that is self-checked by the `Assert.True`. |
| 606 | TerrainHash_IsOrderIndependentAndRestores | KEEP-INVARIANT | - | no | `Assert.Equal(s1.Chunks.TerrainHash, s2.Chunks.TerrainHash)` | Hash algebra. |
| 634 | DesyncGuard_FiresWhenSimsDiverge | KEEP-INVARIANT | - | no | `Assert.True(h.A.DesyncCount > 0 \|\| h.B.DesyncCount > 0, …)` | The guard is not vacuous. |

#### MTile.Tests/Sim/RollbackNetSweepTests.cs — class RollbackNetSweepTests — 4 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 65 | Sweep_EveryProfile_ConvergesOnTheCleanTimeline | KEEP-INVARIANT | - | no | `Assert.True(st.DesyncA + st.DesyncB == 0, …)` | Convergence across link profiles. |
| 108 | IndependentLoss_NeverOutrunsTheRedundancyWindow | KEEP-INVARIANT | - | no | `Assert.True(st.MissedA + st.MissedB == 0, …)` | Redundancy property. It is probabilistic in principle but seeded. |
| 127 | AsymmetricLink_StallsTheFastSide_ButStillConverges | KEEP-INVARIANT | - | no | `Assert.Equal(truth, Probe(h.A.Sim))` | Convergence. Despite the name, nothing asserts the "stalls the fast side" half. |
| 148 | BurstLoss_EitherRecovers_OrIsCaughtByTheDesyncGuard | KEEP-INVARIANT | - | no | `Assert.True(st.Converged \|\| st.DesyncA + st.DesyncB > 0, …)` | No silent drift. |

#### MTile.Tests/Sim/RtcConnectionTests.cs — class RtcConnectionTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 20 | TwoPeers_Connect_AndRoundTripInputPacket | KEEP-INVARIANT | - | no | `Assert.True(InputCodec.TryDecode(received.Task.Result, out var got))` | The transport works over loopback (GGPO_PLAN stage 4). Network/timing-dependent (20 s timeout), so it could flake on CI. |

#### MTile.Tests/Sim/SimulationCameraViewTests.cs — class SimulationCameraViewTests — 15 methods

The plan for all rows here is Plans/GAMEPLAY_VISUAL_POLISH.md §3B (lines 142-147), §3C (lines 153-159) and line 41 (gestures are zoom-independent and anchored to a local-only camera).

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 22 | VersusView_ShowsIdentical420WorldUnitsAtEverySizeAndDpi (Theory x10) | KEEP-DOCUMENTED | - | no | `Assert.InRange(visibleWidth, Camera.VersusVisibleWorldWidth - 0.5f, …)` | §3B.1 `zoom = viewportWidth / 420`. The ±210 literals equal 420/2. |
| 44 | VersusView_UltrawideUsesCentered16By9PlayAreaWithPillarbox | KEEP-DOCUMENTED | - | no | `Assert.Equal(320, ultra.PlayAreaPx.Left)` | §3B.2 (16:9 with ink bars). 320 = (2560-1920)/2 is derived geometry. |
| 64 | VersusView_FitsBothIslandSpawnsWithin12PercentInsets | KEEP-DOCUMENTED | - | no | `Assert.True(span < usableWidth, …)` | §3B.1 "fits both Island spawns with the 12% insets". |
| 73 | ScreenToGesture_RemainsIndependentOfDerivedVersusZoom | KEEP-DOCUMENTED | - | no | `Assert.Equal(70f / Camera.CanonicalZoom, g1.X, precision: 4)` | Line 41: gestures don't depend on zoom. |
| 107 | DuelCamera_FitsBothIslandSpawnsInside12PercentInsets_ForBothSeats (Theory x10) | KEEP-DOCUMENTED | - | no | `Assert.InRange(p1Screen.X, minSafePx, maxSafePx)` | §3C.3. |
| 151 | DuelFrame_Biases10PercentTowardLocalSeat_WhenSlackAvailable (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(expectedX, frame.DesiredTarget.X, precision: 3)` | §3C.2 "about 10% of the way back toward the local character". Reads `Camera.DuelLocalBias`. |
| 171 | DuelCamera_OpponentJump_DoesNotLiftCameraY (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(baselineY, cam.Position.Y, precision: 4)` | §3C.2 "opponent's jump doesn't lift the floor". |
| 200 | DuelCamera_WideSeparation_FavorsLocal_NeverZoomsOut_AndPopulatesOffscreenIndicator (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(view.PixelZoom, cam.Zoom, precision: 4)` | §3C.4 (favor local, show a marker, don't zoom out). `ScreenYFraction 0.12..0.88` is a minor pin. |
| 243 | DuelFrame_IsContinuousAcrossTwoHBoundary | KEEP-INVARIANT | - | no | `Assert.InRange(MathF.Abs(justOutside.DesiredTarget.X - justInside.DesiredTarget.X), 0f, 0.25f)` | No discontinuity at the fit/no-fit switch. |
| 258 | DuelCamera_SmoothsTransitionsOnOpponentAndLocalRespawnTeleports | KEEP-DOCUMENTED | - | no | `Assert.True(firstFrameStepX <= Camera.DuelMaxPanSpeedWorld * Simulation.FixedDt + 0.05f, …)` | §3C.2 "Smooth the change of target, especially at respawn". Reads its bounds from Camera constants. |
| 299 | ParkedPointerDuringOpponentMotionRespawnAndResize_ProducesZeroGestureDriftAndNoFalseSwipe | KEEP-DOCUMENTED | - | no | `Assert.False(buf.Peek(IntentType.Stab, frameIdx, out _), …)` | §3C.5 and the pass criterion at line 18 "a parked pointer never becomes a swipe". |
| 404 | DeliberateSwipeDuringOpponentMovement_StillRegistersStabInHandDirection | KEEP-DOCUMENTED | - | no | `Assert.Equal(-1f, stab.Direction.Y, precision: 3)` | §1 pass criterion "a deliberate swipe is still recognized" plus §3C.5. |
| 452 | DuelCamera_HoldFreezesOpponentShift_WhilePreservingLocalTracking | KEEP-DOCUMENTED | - | no | `Assert.Equal(localPos.X + initialOffset, cam.Position.X, precision: 3)` | §3C.5 "Freeze … opponent-driven camera shifts … while a gesture is held. Preserve local tracking." |
| 479 | ScreenToWorld_RoundTripsCleanlyWithoutShakeOrZoomPunch (Theory x3) | KEEP-DOCUMENTED | - | no | `Assert.Equal(unshakenWorld.X, shakenRead.X, precision: 4)` | §3C.5 "Keep ScreenToWorld based on the unshaken transform". |
| 508 | ArmDuelFrame_RunsDuelStepViaTrackTarget_AndDisarmsForNonVersusPaths | KEEP-INVARIANT | - | no | `Assert.Null(cam.OffscreenOpponent)` after ClearDuelFrame | API contract (arm/disarm). The `±50f` band is loose. |

#### MTile.Tests/Sim/SimulationInputTakeTests.cs — class SimulationInputTakeTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 32 | SavedMatch_ReplaysToTheSameChecksum | KEEP-INVARIANT | - | no | `Assert.Equal(loaded.SavedChecksum, replay.Checksum())` | Replay determinism (the Ctrl+S / `--replay` contract). `600` is the script length, not tuning. |

#### MTile.Tests/Sim/SimulationTests.cs — class SimulationTests — 16 methods

Most fixtures here still use **16 px-grid pixel literals** that the 59ddb62 triage (TileSize 16→11) did not rescale: wall at "x=128", "past corner X=144", spawns `(116,36)`, `(114,24)` and so on. At TileSize 11 the step platform (cols 8-15, row 2) spans x 88..176, y 22..33, and the floor (row 3) spans y 33..44. So:
- Spawns at y=24 land inside the platform; spawns at y=36 land inside the floor.
- Every spawn x is already past the wall face (88).
- `X > 144` is the middle of the platform top.

The "does not stick against the wall" claims are therefore no longer exercised. Only the `Chunk.TileSize`-derived rows (56, 358, 522, 684) were rebuilt.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 20 | HoldRight_FlatGround_ReachesWalkSpeed | SUSPECT-STALE | medium | no | `Assert.Contains("Standing", midRun.State); Assert.True(midRun.Vx > 50f, …)` | 16 px comments; spawn `(12,20)` overlaps the floor top at y=22. The claim is basic and fine. Rewrite candidate: yes (spawn at `2*TileSize - rest`, assert Vx > 0.5·MaxWalkSpeed read from config). |
| 56 | HoldRight_VaultOneBlock_LandsOnTop | KEEP-DOCUMENTED | - | no | `Assert.True(visitedParkour, "Expected ParkourState during vault")` | CODEBASE_OVERVIEW.md:420 (ParkourState is the at-speed one-block climb). Rescaled in 59ddb62. Caveat: `ParkourEnabled` ships false, so this tests a disabled feature. |
| 111 | HoldRight_VaultFromTouchingBlock_DoesNotStick | SUSPECT-STALE | high | no | `Assert.True(last.X > 144f, "Body got stuck — …")` | Spawn `(116,36)` is inside the floor row and already 28 px past the wall face (88). It cannot exercise the touching-wall case. |
| 146 | HoldRight_VaultFromVeryClose_DoesNotStick | SUSPECT-STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(112,36)`: same stale 16 px geometry ("4 px gap" is now −24 px). |
| 179 | RunRight_VaultFromInsideCornerRange_DoesNotStick | SUSPECT-STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(114,24)` is inside the platform block. It names a fixed player bug (a regression intent), but the fixture no longer reaches it. Rewrite candidate: yes (TileSize-derived). |
| 216 | RunRight_VaultFromTouchingWithMomentum_DoesNotStick | SUSPECT-STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(116,24)` is inside the platform. |
| 249 | SlowRight_VaultFromShortDistance_DoesNotStick | SUSPECT-STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(114,24)` is inside the platform. |
| 282 | Drop_OntoBlockEdge_DoesNotStick | SUSPECT-STALE | medium | no | `Assert.True(last.X > 144f, …)` | Spawn `(120,-4)` is past the high platform (ends at x=88), so this is just a fall onto mid-platform. The "corner X=144" geometry is 16 px. |
| 325 | FastRunRight_VaultAtHighSpeed_DoesNotStick | SUSPECT-STALE | high | no | `Assert.True(last.X > 144f, …)` | Spawn `(116,24)` is inside the platform. |
| 358 | CrouchAndWalkIntoWall_DoesNotEnterWallSliding | KEEP-REGRESSION | - | no | `Assert.False(sawWallSlide, "Crouching player against wall entered WallSlidingState")` | Its header says "BUG:" (a fixed bug). Rescaled in 59ddb62. Wall-slide is airborne-only (overview:287). |
| 399 | ExitCrouch_ThenVault_DoesNotStick | SUSPECT-STALE | medium | red | `Assert.True(last.X > 144f, …)` | "BUG:" regression intent, but the spawn `(40,24)` and the 144 literal are 16 px. Red guess: stale geometry, or the real crouch-band vault blindness noted at line 442 (a real bug worth a TileSize-derived rewrite). Parkour ships disabled. |
| 458 | HoldRight_CourseCorridor_RunsThrough | SUSPECT-STALE | medium | skip §5 | `Assert.True(avgVx > 60f, …)` | Skipped. The 16 px corridor mirror ("floor top y=224", spawn y=200 is below the whole 11 px map). §5-listed, so don't delete; it needs a rebuild or retirement. |
| 522 | HoldRight_VaultOneBlock_VelocityProfile | SUSPECT-PINNED-NUMBER | medium | no | `Assert.True(troughSpeed >= entrySpeed * 0.7f, …); exitSpeed … entrySpeed * 0.8f … 1.3f` | "Roughly speed-preserving" ratios are not in any doc. The comment shows the old 1.4× bar being re-bent at a retune. The hop budget is derived from config (good). Rewrite candidate: partial (keep the peak ≤ hop-budget bound, drop the ratio pins). |
| 614 | HoldSpaceRight_CoveredJumpOutOfTunnel | SUSPECT-STALE | high | red §5 | `Assert.True(last.X > 256f, …); Assert.True(minY < 40f, …)` | Entirely 16 px: spawn `(136,60.5)` is inside the floor row (55..66), and `X > 256` is past the 220 px-wide map. BACKLOG §5 mentions it (went green at the 2026-09-04 shrink, now red again). 59ddb62 noted "covered-jump gap … has no 11px equivalent". |
| 684 | HoldDownRight_DropsOffPlatformEdge | SUSPECT-PINNED-NUMBER | medium | red §5 | `Assert.True(last.Y > 200f, …)` | Core claim Dropdown→Falling is documented (overview:290). `Y > 200` absolute over 60 frames. Red since the 60 fps conversion (BACKLOG §5 list): 60 frames is now half the fall time. Rewrite candidate: yes (assert falling and Y > platformTop + k·TileSize, or more frames). |
| 754 | HoldRight_TallWall_StaysInFreeStates | SUSPECT-STALE | high | no | `Assert.False(visitedParkour, "ParkourState fired against unreachable corner")` | Spawn `(12,68)` is below the floor row (55..66) at TileSize 11, so the body never meets the wall and the assert cannot fail (vacuous-by-setup). Rewrite candidate: yes. |

#### MTile.Tests/Sim/SnapshotRoundTripTests.cs — class SnapshotRoundTripTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 95 | Snapshot_Then_Restore_ReproducesRunBitForBit | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Determinism gate (CLAUDE.md; SnapshotRoundTrip is named there). |
| 131 | Restore_To_FreshSnapshot_OnSecondSim_Matches | KEEP-INVARIANT | - | no | `Assert.Equal(aTrace[i], bTrace[i])` | No instance-identity dependence. |
| 171 | Snapshot_WithTerrainEdits_RoundTrips | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Terrain journal round trip. The `solidAtEnd > solidAtK` precondition guards against vacuity. |
| 225 | Snapshot_DuringPassiveStepOff_PreservesArmorCoyoteWindow | KEEP-INVARIANT | - | no | `Assert.True(restoredGrounded, "…must preserve coyote.")` | MIX: the dominant claim is that the snapshot carries PassiveAirFrames. It also pins the 5f coyote window and the ≥18f hold (coyote armor is code+commit only, per the pilot's pattern 5). A coyote retune would break it. |
| 319 | Restore_RehydratingDeadBullet_PreservesHitIdCounterAndChecksum | KEEP-REGRESSION | - | no | `Assert.Equal(snapChecksum, sim.Checksum())` | "Regression for a real PvP desync on Arena". |

#### MTile.Tests/Sim/StageSaverTests.cs — class StageSaverTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 15 | SaveThenLoad_RoundTripsTilesMaterialsAndSpawn | KEEP-INVARIANT | - | no | `Assert.Equal(chunks.GetCellType(gtx, gty), loaded.GetCellType(gtx, gty))` | Save/load round trip; far chunk dropped. |

#### MTile.Tests/Sim/TwoPlayerStepTests.cs — class TwoPlayerStepTests — 8 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 56 | TwoBots_RunIdentically_AcrossRepeatedRuns | KEEP-INVARIANT | - | no | `Assert.Equal(a[i], b[i])` | Determinism. |
| 85 | Bot_ActuallyMovesAndAttacks | SUSPECT-VACUOUS | low | no | `Assert.True(maxDrift > 8f, …); Assert.True(sawAttack, …)` | Tests the random bring-up stub `BotInputSource` (BACKLOG 5.6: "the random stub kept for bring-up tests"), not game behaviour. Its only value is keeping the sibling determinism tests non-trivial. |
| 112 | Players_DamageEachOther_ButNotThemselves | KEEP-INVARIANT | - | no | `Assert.Equal(0f, p1.Combat.DamageTaken)` | Faction/self-immunity. |
| 144 | SecondaryPlayer_CanBlockGrab_LikeThePrimary | KEEP-REGRESSION | - | no | `Assert.True(point != null, "P2's Shift+LMB on a block should spawn a pulling point.")` | "Regression: Simulation.Step handed the secondary player a NULL IEntitySpawner". |
| 194 | TwoPlayerPath_SnapshotRestore_RoundTrips | KEEP-INVARIANT | - | no | `Assert.Equal(liveTrace[i], replayTrace[i])` | Rollback round trip, two-player path. |
| 240 | Brawler_WalksUpAndHits_OnFlatGround | SUSPECT-PINNED-NUMBER | medium | no | `Assert.True(r.FirstHitOnP1 is >= 0 and < 240, …); Assert.True(r.DamageToP1 >= 1.5f, …)` | The legacy brawler brain (BACKLOG 5.21). The 240f and 1.5 HP depend on walk speed, slash damage and the bot's script. Rewrite candidate: yes (drop the frame/damage floors; keep "lands a hit within N"). Arguably belongs in the bot group. |
| 251 | Brawler_JumpsUpAStep_ToReachTarget | SUSPECT-SNAPSHOT | low | no | `Assert.True(r.FirstHitOnP1 >= 0, "The brawler should climb the step and land a slash.")` | One hand-tuned spawn pair (px literals 350/150, 48/70) on the legacy brain. BACKLOG 5.23 shows step/ride bot scenarios breaking on air-physics retunes. |
| 262 | Brawler_IsDeterministic | KEEP-INVARIANT | - | no | `Assert.Equal(Run(), Run())` | Determinism of a seeded brain. |

#### Batch notes

**Counts:** 99 methods.

| Category | Count |
|---|---|
| KEEP-INVARIANT | 46 |
| KEEP-DOCUMENTED | 29 |
| KEEP-REGRESSION | 5 |
| SUSPECT-PINNED-NUMBER | 3 |
| SUSPECT-SNAPSHOT | 1 |
| SUSPECT-ASSUMED-DESIGN | 0 |
| SUSPECT-VACUOUS | 3 |
| SUSPECT-STALE | 12 |

**Patterns**
- **The net and rollback layer is clean.** Codec, lobby, harness, sweep, soak, snapshot, pull point, match rules and replay are invariants or plan rules, as expected. Match scoring maps one-to-one onto QUICK_MATCH_PLAN §1/§4, and the camera tests map one-to-one onto GAMEPLAY_VISUAL_POLISH §3B/§3C.
- **SimulationTests is the problem file.**
  - 59ddb62 ("194 rebuilt") rescaled only four of its fixtures (lines 56, 358, 522, 684).
  - The remaining "does not stick" vault family still uses 16 px literals. At TileSize 11, every one spawns the body inside solid terrain or already past the wall face, and `X > 144` lands mid-platform.
  - They are green but test nothing about the wall/corner. `HoldRight_TallWall_StaysInFreeStates` spawns below the floor and cannot fail.
  - These are the same "stage/scenario dodges the real path" shape the pilot found in GauntletStageTests.
  - Several (179, 216, 399) began as real-bug regressions ("Matches the player's reported bug"), so they are rewrite candidates, not plain deletions.
- **A sound claim paired with pinned numbers:** VelocityProfile ratios, Dropdown `Y > 200`, Brawler `< 240f / >= 1.5`.

**Doc contradictions and real findings to route**
1. **Parkour ships disabled, but the suite tests it enabled.** `configs/movement_config.json:56` sets `"ParkourEnabled": false` while `MovementConfig.cs:217` defaults to true. Every Parkour-asserting test runs on the C# default: SimulationTests 56/522, CorrectorSnapshotTests 39/82 and the vault family. `ConfigLayoutTests.ShippedMovementConfigMatches…` is red for exactly this reason (BACKLOG §5 already notes it), so the owner needs to decide which value is canonical. Until then, Parkour tests validate a state players never see.
2. **ConfigLayout's Desktop check is green-by-skip in this worktree.** `DesktopHostCopiesConfigsToTheSameSubPathTheLoaderUses` silently returns when `MTile.Desktop/bin/Debug/net8.0` is absent, which it is here, so in test-only builds it gives no coverage.
3. **The corrector cost test is a perf gate, not a correctness test.** `CorrectorCost_VaultHeavyCourse_StaysUnderBudget` is permanently red in Debug (BACKLOG 5.9); it belongs in MTile.Bench.
4. **A possible real bug behind a stale fixture.** `ExitCrouch_ThenVault_DoesNotStick` is red. Its fixture is stale, but the SimulationTests:442 comment documents a live bug: the reflex vault is blind while crouched because the band is keyed off the standing base. A TileSize-correct rebuild would tell whether that bug is still real.
5. **A name over-promises.** `AsymmetricLink_StallsTheFastSide_ButStillConverges` asserts nothing about stalling, only convergence.
6. **Possible flake.** `RtcConnectionTests` depends on loopback networking with a 20 s timeout.

**Helpers a deletion would orphan**
- Deleting the 16 px vault family orphans nothing: `SimRunner` and `SimReport` are shared, though their `SimReport.WriteCsv` names (`vault_*.csv`) go away.
- `TraceExportTests` is self-contained. Its CSV output feeds `notebooks/anim_traces.ipynb`, so relocate it rather than delete it.
- `BotInputSource` (`Net/`) is used by `Bot_ActuallyMovesAndAttacks`, `TwoBots_RunIdentically` and `TwoPlayerPath_SnapshotRestore`. Removing only the first leaves the stub in use.


### Batch H2: stage tests

Real boot path, for reference: the lobby and Game1 build a stage with `Game1.LoadStage` → `new Simulation(_config, stage)` (`Game1.cs:915`, `Simulation.cs:515`). On an authored (non-generator) level that ctor uses `stage.PlayerSpawn` **raw**: there is no surface snap and no depenetration (`Simulation.cs:539-546`). The headless ctor `new Simulation(chunks, spawn, populate)` (`Simulation.cs:497`) skips GameConfig, Coop/Versus/VoidY and the config P2. The shipped `configs/game_config.json:47` sets `SpawnSecondPlayer: true` with offset 96. Every test here uses either code defaults (false) or sets the flag itself.

Abbreviations: OV = CODEBASE_OVERVIEW.md; WC = Plans/WEB_COOP.md; GVP = Plans/GAMEPLAY_VISUAL_POLISH.md; QMP = Plans/QUICK_MATCH_PLAN.md.

#### MTile.Tests/Presentation/IslandStageBackdropTests.cs — class IslandStageBackdropTests — 5 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 17 | FloatingIslandStages_AnchorBackdropToSurfaceWithVoidMist (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(40 * Chunk.TileSize, stage.Backdrop.SurfaceY); … Assert.Equal(new Color(145, 174, 181), …WashColor)` | GVP:128 (surface reference = `IslandSurface*TileSize`), GVP:137 (wash RGB (145,174,181) at 36%, ray ×0.64), GVP:140 (void mist). MIX: the `40` literal mirrors a private const, and GVP marks these values "Trial"/"start with", so the exact WashColor will break on a by-feel retune. The ranges are loose. |
| 35 | DiggingAndNonIslandStages_KeepDefaultNullBackdrop (Theory x5) | KEEP-DOCUMENTED | - | no | `Assert.Null(stage.Backdrop)` | GVP:128 "A stage without a reference keeps its current underground behavior"; GVP:140 "Preserve the solid underground fills on digging stages" |
| 42 | IslandSpawn_PlacesForestLayersInViewInsteadOfUnderground | KEEP-DOCUMENTED | - | no | `Assert.InRange(nearY, screenH * 0.80f, screenH * 1.10f); farY < midY && midY < nearY` | GVP:14 ("trees are visible at spawn") and GVP:126-133 (camera-relative track). Render-only. MIX: the screen-fraction bands are pinned. The layer-order and legacy-off-top claims are sound. |
| 68 | JumpTravelIsDamped_AndVoidDescentOpensBelowTrees | KEEP-DOCUMENTED | - | no | `Assert.InRange(ratio, 0.60f, 0.75f); voidNear < restNear - 200f` | GVP:135 "Start at 60–75% of the current travel"; GVP:140 (descent toward the void). MIX: the 200 px margin is a pin. |
| 91 | RayScale_AttenuatesOnIslandAndPreservesFullStrengthByDefault | KEEP-DOCUMENTED | - | no | `Assert.Equal(0.64f, …ComputeRayScale(island.Backdrop), precision: 3)` | GVP:137 "multiply ray strength by 0.64". It is labelled a **Trial** value, so this is effectively a pinned number until the owner settles it by feel. |

#### MTile.Tests/Sim/CoopModeTests.cs — class CoopModeTests (6) + CoopLegacyEnemyTargetTests (3) — 9 methods

The fixture `Floor()` is 3 air rows over solid, so the floor top is at y = 33. Both players are placed at y = 38, with their **centres inside the floor**: stale or never-valid geometry. It does not matter for the `Swing` tests, which call `CombatSystem` directly. It matters for the respawn test.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 52 | Coop_PartnerSlashDoesNotHurt | KEEP-DOCUMENTED | - | no | `Assert.Equal(full, p2)` | WC:9-11 "honours Stage.Coop (no friendly fire…)"; World/MAP.md:77 "`Coop` blocks player-on-player" |
| 61 | Pvp_PartnerSlashStillHurts | KEEP-DOCUMENTED | - | no | `Assert.True(p2 < MaxHealth)` | World/MAP.md:77 faction gate (player factions differ). Control for line 52. |
| 68 | Coop_EnemyStillHurtsBothPlayers | KEEP-DOCUMENTED | - | no | `Assert.True(p1 < full); Assert.True(p2 < full)` | CoopModeTests header; WC:9-11 (co-op still fights enemies) |
| 77 | Coop_DeadSecondaryRespawnsAtRespawnPoint_AndCountsADeath | KEEP-DOCUMENTED | - | **red** | `Assert.InRange(p2.Body.Position.X - sim.Player.Body.Position.X, 40f, 48f)` | WC:11 "checkpoint respawn for both". MIX: the band mirrors private `CoopRespawnOffsetX = 24` (Simulation.cs:94). Red guess, harness rot: both bodies start inside the floor (y 38, top 33), so `BodyBoxClear(RespawnPoint)` fails and the frame-1 depenetration of the embedded primary moves X. `FindSafeRespawn` is new (6ec7a6f, 2026-12-17). Rewrite candidate: yes (floor below the bodies; assert respawn within a small distance of `RespawnPoint`, beside it and clear) |
| 93 | NonCoop_DeadSecondaryRespawns | KEEP-REGRESSION | - | no | `Assert.True(p2.IsAlive); Assert.Equal(p2.MaxHealth, p2.Health)` | commit 08b860f "Dead secondary players respawn on every non-co-op stage"; Simulation.cs:773-776 ("a bot opponent kept fighting on negative HP") |
| 105 | RespawnPoint_RoundTripsThroughSnapshot | KEEP-INVARIANT | - | no | `Assert.Equal(before, sim.RespawnPoint)` after Restore | snapshot round trip of a sim-state field (Simulation.cs:972/995) |
| 140 | Stalker_ChasesNearerPlayer_ThenTheLivingOne | KEEP-DOCUMENTED | - | no | `Assert.True(s.Body.Velocity.X > 0f, "should head toward P2…")` | WC:27 "Stalker/Turret target the nearest living player"; Entities/MAP.md:153 |
| 156 | Turret_AimsAtNearerPlayer | KEEP-DOCUMENTED | - | no | `Assert.True(t.Aim.X > 0f)` | WC:27 |
| 167 | NearestPlayer_FallsBackWhenNobodyAlive | KEEP-INVARIANT | - | no | `Assert.Same(sim.Player, sim.NearestPlayer(Vector2.Zero, sim.Player))` | API contract of the `fallback` parameter (Simulation.cs:293) |

#### MTile.Tests/Sim/DepthsDeterminismTests.cs — class DepthsDeterminismTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 97 | Depths_StaysDeterministic_UnderRollbackAndSnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.True(refSigs[f - f0] == Sig(b), "rollback desync…")` | Rollback and snapshot determinism; WC:29-30 step 5 names this test; Net/MAP.md:140. Real boot (`Simulation(config, stage)` with P2). The trailing `maxEnt > 3` is a sanity floor. |

#### MTile.Tests/Sim/DepthsLayoutTests.cs — class DepthsLayoutTests — 7 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 44 | SameSeedIsIdentical_DifferentSeedDiffers | KEEP-INVARIANT | - | no | `Assert.Equal(ToAscii(a), ToAscii(b)); Assert.NotEqual(…a, …c)` | seed determinism; World/MAP.md:84 "build deterministically from a seed … so both peers match" |
| 57 | SpotsAreClearAndInsideInterior (Theory x4) | KEEP-DOCUMENTED | - | no | `BoxClear(m, p, rad)`, `box.Contains(p)`, `Distance(p, r.Entry) >= 6 * T` | DepthsStage.cs:19 "6+ tiles from its entrance"; spots must be free of rock (invariant). MIX: the floors on spot counts (`>= 8` floor/ceiling/air, `>= 4` wall) are content pins with no written rule. |
| 84 | DoorsBlockUntilBroken (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Hardened, …)`; `Assert.Equal(j <= i, Reaches(f, …Entry))` | DepthsLayout.cs:5-7 "each tunnel plugged by a Hardened door that the stage opens" (code+commit only); WC/DepthsStage.cs:21-22 |
| 107 | MapIsEnclosed (Theory x2) | KEEP-INVARIANT | - | no | `Assert.True(Solid(m, x, 0))…; Assert.Contains(new Point(x, y), f)` | map border closed and no sealed air pockets (DepthsLayout.cs:411-413). The hardened-gap check is code-comment only. |
| 129 | EveryShape_HasARouteFromEntranceToExit (Theory x4) | KEEP-DOCUMENTED | - | no | `Assert.True(reach.Contains(exit), "…no route to exit")` | DepthsLayout.cs:14-16 (plain-jump route checked per room). Caveat: this reuses the generator's own `Reach` predicate, so it catches the `return last` fallback (DepthsLayout.cs:408) but never validates `Reach` against real jump physics. |
| 147 | ShapesHaveTheirCharacter | KEEP-DOCUMENTED | - | no | `shaft.Interior.Height >= 40 && …Width <= 24`; `massive.Interior.Width >= 100` | DepthsLayout.cs:27-31 shape comments ("~22 wide, ~50 tall", "~125x38", "~72x9", "3-4 floors stepping up"). Code-comment only. The thresholds are loosened copies of those approximate dimensions and would break on a re-author. |
| 165 | DumpAscii | SUSPECT-VACUOUS | high | no | (no assertion; `output.WriteLine(DepthsLayout.ToAscii(m))`) | Debug dump that asserts nothing. A builder crash is already covered by every other test in the class. |

#### MTile.Tests/Sim/DepthsStageTests.cs — class DepthsStageTests — 9 methods

The fixture boots through `new Simulation(new GameConfig(), stage)`, the real ctor, but with no P2 (`SpawnSecondPlayer` defaults to false, while the networked co-op path forces one, WC:9-10). The room tests then **teleport** P1 into each room instead of walking there. That is acceptable for testing the encounter script, but nothing here checks that P1's own `PlayerSpawn` is clear and standable after a neutral settle. `SecondSpawn_IsExplicit…` covers P2 only, statically.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 39 | Registers_AndBuildsASim | KEEP-DOCUMENTED | - | no | `Assert.True(stage.Coop); Assert.True(g.Coop); Assert.Equal(0, g.StageVars[0])` | WC:9-11 (depths is the co-op stage); DepthsStage.cs:23 StageVars[0]. A weak smoke test. |
| 50 | EveryPlanEntry_IsCreatable | KEEP-INVARIANT | - | no | `Assert.NotNull(EntityFactory.CreateEnemy(kind, …))` | data-table integrity: every plan row names a creatable enemy or a known-missing holdout |
| 75 | EnteringRoom0_SpawnsWave0_AndSetsCheckpoint | KEEP-DOCUMENTED | - | no | `Assert.Equal(r.Entry, g.RespawnPoint); Live(...) >= …Waves[0]…Count` | DepthsStage.cs:19-20 "the room activates, RespawnPoint moves to its Entry, wave 0 spawns" |
| 90 | ClearingRoom0_AdvancesWaves_OpensDoor_AndRoom1ActivatesCheckpoint | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileState.Empty, g.Chunks.GetCellState(c.X, c.Y))` per door cell | DepthsStage.cs:21-22 "next wave enters 1.5 s later; after the last wave the exit door is broken open". The 120-frame wait is a loose margin over 1.5 s. |
| 117 | EveryRoom_ActivatesAndSpawnsEveryWave | KEEP-DOCUMENTED | - | no | `Assert.True(Live(g, r.Interior) > 0, "room {i} wave {w} empty")` | DepthsStage.cs:13-22 plan-driven flow. Jumps straight to the room by writing `StageVars[0]`, which is fine for content coverage. |
| 150 | SecondSpawn_IsExplicit_Clear_AndStandsOnFloor | KEEP-DOCUMENTED | - | no | `Assert.True(BodyClear(g.Chunks, p2.Body.Position), "P2 spawn overlaps rock")` | WC:26 "Explicit second spawn per stage"; commit 58c108d. A static check at construction, with no settle. |
| 165 | EntryPoints_AreClear_InEveryRoom | KEEP-INVARIANT | - | no | `Assert.True(BodyClear(chunks, r.Entry), …)` | checkpoint and respawn anchors must not be in rock |
| 177 | Terrain_IsFreshPerCall_AndMapBuiltOnce | KEEP-DOCUMENTED | - | no | `Assert.NotSame(a, b)`; `Assert.Same(DepthsMapCached, DepthsMapCached)` | WC:28 "build the depths map once at boot". A fresh terrain per call is a no-leaked-state invariant. |
| 192 | CoopRespawn_OfPartner_IsNeverInRock_InAnyRoom | KEEP-REGRESSION | - | no | `Assert.True(BodyClear(g.Chunks, p2.Body.Position), "partner respawned in rock")` | commit 58c108d "clear partner respawn"; `CoopRespawnSpot` (Simulation.cs:96-110) |

#### MTile.Tests/Sim/DuelStageTests.cs — class DuelStageTests — 4 methods

Real boot: `new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get(name))`, with a neutral settle before the asserts.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 16 | HasTwoPlayers_AndNoEntities (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Empty(live entities); …Abs(p1.Y - p0.Y) < 4f; Abs(Velocity.Y) < 5f` | DuelStages.cs:6-9 ("terrain and two players, no other entities"); the test header "standing on clear floor". Boots for real and settles 120 neutral frames: the model the other stage tests should follow. The `> 40 tiles apart` threshold is loose. |
| 34 | BlockPicker_IsPerPlayer | KEEP-REGRESSION | - | no | `Assert.Equal(TileType.Sand, p1.ActiveBlockType)`; P2's key leaves P1 alone | Simulation.cs:562-563 "P2 used to keep the Dirt default"; commit 8aedc7d. MIX: pins the number-row binding Num1→Stone, Num5→Spike. The Num5 line was edited in b983d60 when spikes became a tile, a design change rather than a retune. |
| 52 | HallHasARoof_PlainIsOpen | KEEP-DOCUMENTED | - | no | `Assert.True(RoofAbove(hall)); Assert.False(RoofAbove(plain))` | DuelStages.cs:8-9 ("roofed stone hall" / "under open sky"); LobbyStages.cs:22-23 labels |
| 67 | KilledSecondPlayer_RespawnsAtItsStart (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.True(Vector2.Distance(p1.Body.Position, start) < 3 * Chunk.TileSize)` | DuelStages.cs:6-7 "Both are Versus stages, so either player respawns at their own start" |

#### MTile.Tests/Sim/FracturedIslandStageTests.cs — class FracturedIslandStageTests — 6 methods

Real boot (`Simulation(config, stage)` with P2), with a neutral settle in the spawn test. The layout tests mirror the stage's own header comment. They were written in the same commit as the generator (0d31a44), and no plan or BACKLOG entry describes this stage beyond todo_done.txt:27.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 20 | BothPlayersSpawnSafelyAndStayGrounded | KEEP-INVARIANT | - | no | `Assert.Equal(0, g.PlayerDeaths); Assert.True(p0.IsGrounded && p1.IsGrounded)` | fresh players stand on their spawn after a neutral settle (FZ-1 requirement); real boot path. The same-height check is symmetric-deck design (FracturedIslandStage.cs:19-20). |
| 41 | HasMultipleSeparatedSlabsThroughFissuresAndCrumbledMaterials | KEEP-DOCUMENTED | - | no | `Assert.Equal(5, majorSlabs.Count)`; `Assert.Equal(TileState.Empty, GetCellState(x, 38))` for x 67..70 | FracturedIslandStage.cs:5-11 ("five stepped slabs", fissures "cutting all the way through", Cobblestone/Gravel). Code-comment only. MIX: the fissure columns 67-70 mirror private `LeftInnerFissure`, and `>= 10` components / `> 20` rows are content pins. Breaks on any re-author. |
| 146 | FaultLinesCarryValidPreDamagedCrackedBlocks | KEEP-DOCUMENTED | - | no | `Assert.InRange(frac, 0.34f, 0.71f)`; `damaged.Count >= 60` | FracturedIslandStage.cs:10-11 "pre-damaged HP (35%-70% of MaxHP)", :296 "Never weaken the flat spawn pads". Code-comment only. MIX: `>= 60` and the `>= 0.55` sample are pins. |
| 189 | FallingIntoTheVoid_KillsAndRespawnsAtOwnStart (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, kos); Assert.Equal(who, koIndex); … Distance(p.Body.Position, start) < 3 * TileSize` | OV:141 (VoidY zeroes health, so the ordinary KO/respawn path runs); QMP:7 "ring-outs are KOs" |
| 216 | FallingDownInnerFissure_DropsCleanlyToVoidKo | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, kos)` | FracturedIslandStage.cs:31-33 "players can … fall cleanly through" (code-only). The drop point (68.5, 39) mirrors the private fissure columns. |
| 235 | ConstructionAndSnapshotRestore_AreBitForBitDeterministic | KEEP-INVARIANT | - | no | `Assert.Equal(expectedSum, a.Checksum())`; per-tile damage bits equal | construction determinism plus snapshot/replay of the sparse Damage table |

#### MTile.Tests/Sim/GauntletStageTests.cs — class GauntletStageTests — 3 methods

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 46 | EveryChunkFileIsExactlySixteenBySixteen | KEEP-INVARIANT | - | no | `Assert.True(lines[i].Length == Chunk.Size, …)` | level-file integrity (TerrainLoader silently truncates). It returns green if `Levels/` is not found, a soft escape that never triggers in-repo. |
| 66 | FloorLineIsUnbrokenAcrossTheWholeRun | KEEP-DOCUMENTED | - | no | `Assert.True(chunks.GetCellState(tx, FloorTileY) == TileState.Solid, "Floor gap…")` | Levels/gauntlet.json "//" comment: "Every chunk shares the same floor line (tile y 12-13 …) … chunk rows >= 1 are solid bedrock" |
| 99 | PlayerCanWalkFromSpawnToTheFarWall | SUSPECT-VACUOUS | medium | no (§5) | `PlayerInput At(int f) => new() { Right = true, Space = f % 30 < 8 }` … `Assert.True(arrivedAt > 0, …)` | **Boot-path dodge**: `stage.PlayerSpawn` (40,150) sits inside the floor (top 12×11 = 132; the `FloorTopY` comment still says 192). The test holds jump from frame 0 and skips Populate, so the player pops out. Under neutral input in the real stage the player stays buried (FZ-1, `SweepFuzzRepro_StageSpawnInsideTerrain`). The cadence was also retuned to pass at the 11 px triage (59ddb62: `f % 24 < 4` → `f % 30 < 8`, "breaks the resonance"). Listed in BACKLOG §5 (line 195, air-cap 54 note). Rewrite candidate: yes (boot via `Simulation(config, stage)`, settle ~60 neutral frames, assert not buried, then traverse; this goes red until FZ-1 is fixed) |

#### MTile.Tests/Sim/HoverTargetStageTests.cs — class HoverTargetStageTests — 3 methods

These use the real `Populate` but substitute an ASCII floor for `weights.json` and pass the spawn raw through the headless ctor. That suits entity behaviour, but nothing checks the targets against the real hall geometry.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 31 | Targets_Float_ThenDespawnAndRespawnAfterAHit | KEEP-DOCUMENTED | - | no | `Assert.Equal(home, t[1].Body.Position)` (weightless); `Assert.True(t[1].IsDead)` after `RespawnSeconds`; fresh one at home | HoverTarget.cs:5-10 and Stage.cs:270-272 (¼×, 1×, 4× player mass; despawn `RespawnSeconds` after the first hit; ticker refills). Reads `RespawnSeconds`. MIX: `t[1].Mass == 2.5f` pins player mass. |
| 62 | Target_DrivenIntoTheFloor_Bounces | KEEP-DOCUMENTED | - | no | `Assert.True(bounced, "a hard downward hit should rebound off the floor")` | HoverTarget.cs:12-14 "Terrain impacts use the player's impact profile … without one, physics' bounce gate never opens" (code+commit e0ad4fb) |
| 82 | DespawnCountdown_SurvivesASnapshotRoundTrip | KEEP-INVARIANT | - | no | `Assert.True(restored.Hit); Assert.Equal(1f, restored.GravityScale)` | Snapshot round trip. Weak: despite the name it never compares the countdown frames (`_despawnFrames`), only Hit, GravityScale and Mass. |

#### MTile.Tests/Sim/IslandStageTests.cs — class IslandStageTests — 7 methods

Real boot (`Simulation(config, stage)` with P2), with a neutral 120-frame settle in the stand test.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 19 | BothPlayersStandOnTheIsland | KEEP-INVARIANT | - | no | `Assert.Equal(0, g.PlayerDeaths); Abs(Velocity.Y) < 5f` | players stand on their spawn after a neutral settle; real boot of the quick-match stage (QMP:7) |
| 34 | IsDirtOverStone_WithNothingBesideOrBeneath | KEEP-DOCUMENTED | - | no | `Assert.Equal(TileType.Dirt, …top)`; `Assert.Equal(TileState.Empty, …)` below the keel to the void | OV:141 "a small dirt-over-stone island floating in open air". MIX: the gap columns {-4,10,46,114,150,164} mirror private satellite placements, so a re-author breaks them. |
| 64 | FallingIntoTheVoid_KillsAndRespawnsAtOwnStart (Theory x2) | KEEP-DOCUMENTED | - | no | `Assert.Equal(1, kos); Assert.Equal(who, koIndex); …Distance(…, start) < 3 * TileSize` | OV:141 VoidY → KO/respawn; QMP:7 "ring-outs are KOs" |
| 92 | StagesWithoutAVoid_NeverKillByDepth | KEEP-INVARIANT | - | no | `Assert.True(float.IsPositiveInfinity(g.VoidY))` | default contract of `Stage.VoidY` being null (Simulation.cs:538). Near-trivial. |
| 99 | VoidKill_SurvivesSnapshotRestore | KEEP-INVARIANT | - | no | `Assert.Equal(first, second); Assert.Equal(posA, g.Player.Body.Position)` | rollback determinism of the void KO |
| 116 | DirtStoneBoundary_IsWavySmoothAndDeterministic | SUSPECT-ASSUMED-DESIGN | low | no | `Assert.InRange(delta, -1, 1); distinct.Count >= 3; rises >= 2 && falls >= 2` | The "wavy, smooth" soil contour is an aesthetic spec found only in the IslandStage.cs:72-75 code comment, written in the same commit as the test (0d31a44). MIX: it also contains a construction-determinism check and the documented dirt-over-stone order (keep those lines). |
| 178 | SatelliteIslands_MatchRadiusRangeMaterialsSymmetryAndDeterminism | KEEP-DOCUMENTED | - | no | `Assert.Equal(4, satellites.Count); Assert.InRange(radius, 5f, 9f); Assert.InRange(gap, 12, 25)` | IslandStage.cs:7-9 ("four small floating satellite islands (two symmetric pairs …) 12-25 blocks out"), :31 "radius in blocks (5..9)". Code-comment only, but it reads as a recorded spec. MIX: whole-box determinism (invariant). |

#### MTile.Tests/Sim/PracticeBallTests.cs — class PracticeBallTests — 2 methods

These use a hand-rolled `ball.Update` + `PhysicsWorld.StepSwept` loop, not `Simulation`. They are not a stage-boot test: the training stage spawns the ball and nothing here touches the stage.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 56 | FallsToFloor_BreaksAndRespawnsAtSpawn | KEEP-DOCUMENTED | - | no | `Assert.True(respawned, …); Assert.True(maxConsecutiveRestFrames <= 1, …)` | PracticeBall.cs:6-15 ("shatters the moment it touches any solid tile and immediately respawns"). Geometry derives from TileSize. |
| 115 | Break_RefillsHealth | KEEP-DOCUMENTED | - | no | `Assert.Equal(ball.MaxHealth, ball.Health)` | PracticeBall.cs:65-73 (Break resets health). Stale geometry: `10 * 16f + 8f`, `5 * 16f` are pre-11 px literals. Harmless here (the ball still falls onto the floor), but they should be TileSize-derived. |

#### MTile.Tests/Sim/TrainingStageTests.cs — class TrainingStageTests — 2 methods

A hand-built plateau, 16 tiles wide, stands in for `Levels/training.json` (37 wide, same floor row 6, top y = 66). It goes through the headless ctor with the real `Populate`. The header's excuse ("TitleContent isn't available headless") is contradicted by GauntletStageTests, which loads `Levels/` directly. Because there is no config P2, the dummy is secondary 0. In the lobby, the shipped `SpawnSecondPlayer: true` makes the config P2 secondary 0 and the dummy secondary 1 (Sim/MAP.md:109). The test cannot see that configuration.

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 36 | Dummy_SlashesAndStabs_WithoutWandering | KEEP-DOCUMENTED | - | **red** §5 | `Assert.Contains("GroundSlash1", actions); Assert.True(maxDriftSeen < 40f, …)` | Stage.cs:124-128 ("periodically slashes or stabs without moving", auto-reset); OV:141. Red because of a real game bug, recorded in BACKLOG §5 C (line 270): `PopulateTraining` homes the dummy at (8,75), inside the 66 px floor top. The test is doing its job. The 40 px drift bound is loose. |
| 62 | Dummy_RespawnsOnDeath_AndOnDisplacement | KEEP-DOCUMENTED | - | no | `Assert.True(Vector2.Distance(dummy.Body.Position, DummyHome) < 20f, …)` | Stage.cs:124-128 "auto-resets to its home spot when killed or displaced". Papers over the §5 bug: it measures distance to `DummyHome`, which is itself inside the floor, so a respawn into rock passes. |

#### MTile.Tests/Sim/WallDummyStageTests.cs — class WallDummyStageTests — 1 method

| line | method | category | conf | red | quoted assertion | reason / doc cite |
|---|---|---|---|---|---|---|
| 11 | Dummy_StandsAfk_BesideTheWall | KEEP-DOCUMENTED | - | no | `Assert.True(dummy.IsGrounded…); Distance(start, …) < 8f; Assert.InRange(wallFace - dummy.Body.Position.X, 10f, 50f)` | WallDummyStage.cs:5-13 ("an AFK second player parked a step away from the wall"; cols 60-63 wall face). Real boot (`Simulation(GameConfig, stage)`) with a 120-frame neutral settle. The 10-50 band is loose. |

#### Batch notes

**Totals:** 59 methods. KEEP-INVARIANT 14, KEEP-DOCUMENTED 39, KEEP-REGRESSION 3, SUSPECT-VACUOUS 2, SUSPECT-ASSUMED-DESIGN 1, SUSPECT-PINNED-NUMBER 0, SUSPECT-SNAPSHOT 0, SUSPECT-STALE 0.

**Boot-path audit:**
- These boot through the real `Simulation(config, stage)` ctor and settle under neutral input before asserting: DuelStage, Island, FracturedIsland, WallDummy and DepthsDeterminism.
- Depths uses the real ctor but teleports the player into each room.
- These use the headless ctor with a substituted terrain:
  - Gauntlet: real level file, but no Populate and jump input from frame 0.
  - Training: hand plateau.
  - HoverTarget: hand floor in place of weights.json.
- Only Gauntlet's substitution hides a known bug (FZ-1). Training's substitution matches the real floor row, so it does surface the §5 bug.
- No test here checks, for the **lobby** stages `gauntlet`, `training` or `depths`, that P1 boots via `Simulation(config, stage)` and stands clear after a neutral settle. DuelStage and Island do this for their own stages. That generic "every LobbyStages entry: boot, settle 60 neutral frames, nobody buried, nobody dead" test is the missing invariant. It would go red today for gauntlet (FZ-1) and, via the dummy, for training.

**Bugs and emergent behaviour that tests paper over:**
1. Gauntlet spawn buried (FZ-1). `PlayerCanWalkFromSpawnToTheFarWall` stays green only because of the frame-0 jump, and its `FloorTopY` comment ("// 192") is stale from the 16 px grid.
2. Training dummy home (8,75) is inside the floor (BACKLOG §5 C). `Dummy_RespawnsOnDeath_AndOnDisplacement` measures against that buried home, so a respawn into rock passes.
3. CoopModeTests fixture: both players are placed at y = 38 under a floor top of 33, so every co-op body test starts embedded. The red `Coop_DeadSecondaryRespawnsAtRespawnPoint_AndCountsADeath` is most likely this harness rot combined with the new `FindSafeRespawn` (6ec7a6f), not a co-op regression. Worth a quick trace, though: `CoopRespawnSpot` falls back to `+24 px` when the checkpoint itself is not clear (Simulation.cs:102), and then `FindSafeRespawn` only searches straight up.
4. DepthsStage covers P2's explicit spawn statically and the partner's respawn per room, but nothing settles P1 at `depths` `PlayerSpawn`. `Terrain_IsFreshPerCall` only asserts that rock lies two rows below it.
5. The training lobby boot with the shipped `SpawnSecondPlayer: true` puts the dummy at secondary index 1. Its controller then stays unique, but bots and `Step(p0,p1)` drive the config P2, not the dummy (Sim/MAP.md:109). No test covers this configuration.

**Doc contradictions and stale text:**
- The TrainingStageTests header says TitleContent is unavailable headless, but GauntletStageTests loads `Levels/` fine.
- `PopulateTraining`'s comment says "top at tile y = 6 (world y = 96)", but the top is 66 at 11 px.
- PracticeBallTests `Break_RefillsHealth` uses 16 px literals.
- OV:141 still says "Eight stages today" while listing more.

**Patterns:**
- The island and fractured_island layout tests were written in the same commit as their generators. They assert the generator's own header comment: slab counts, fissure columns, satellite gaps, damage bands. That is the weakest kind of KEEP-DOCUMENTED (code-only), and every one of them breaks on a re-author of the level. The owner should decide whether those comments are the spec.
- IslandStageBackdropTests pin GVP §3A values that the plan itself labels "Trial"/"start with".

**Helpers a deletion would orphan:**
- Deleting `DumpAscii` orphans nothing. `DepthsLayout.ToAscii` is still used by `SameSeedIsIdentical`.
- Deleting or rewriting `PlayerCanWalkFromSpawnToTheFarWall` leaves `FloorTopY` unused, but `LoadGauntlet`/`LevelsDir` are still used by the other two Gauntlet tests.
