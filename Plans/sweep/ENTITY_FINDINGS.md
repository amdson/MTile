# Entity / plant sweep: findings (2026-12-18)

Parcel: `Entities/` (Entity base, EnemyEntity FSMs, every enemy type, spawner, projectiles,
practice/tutorial props), `Entities/Plants/`, `World/ThornPatches.cs`,
`World/BlockEaterInfection.cs`, `SeedPlanting.TryPlant`, and entity life in the ECS
(spawn, dead sweep, snapshot/restore). No game source was changed.

## Harness

- `MTile.Tests/Sweep/SweepEntityHarness.cs`: `SweepEntityArena`, a closed, mirror-symmetric
  96x48-tile box (Hardened walls, ceiling and bedrock, a Dirt surface row over Stone), built
  through a `Stage` so P1 has a real respawn point; P0 at col 24, P1 at col 72, both turned
  to face the centre line. `SweepEntityPrint` takes a reflection fingerprint of every field
  of every entity (walking nested objects, lists, FSM state objects and shared controllers).
  `SweepEntityRollback` runs a reference program with snapshots, then for each snapshot
  (descending, see the note below) plays a wrong branch of 6-150 frames, restores, compares
  every entity field against the reference at that frame, and replays 60 frames comparing
  checksum + every entity's pose/velocity/HP/action, and the full field print.
- `SweepEntityCases.cs`: 47 cases: every hand-written enemy subclass, every registered
  blueprint (Skirmisher, Sparring, Bastion, Pouncer, Latcher, Bird, Shrike, Zeus, Template,
  Aspid, the six stock fighters), Stalker, Turret, Frog, FrogMutant, DiveBird, Hopshot, ball,
  balloon, practice ball, hover target, an enemy spawner, TNT, seven tutorial props, and the
  three entity plants (owned by P1).
- Program: 240 idle frames, 540 frames of P0 walking at the entity and clicking every 12
  frames, 240 idle frames.

Tests (all class names start `Sweep`, so they are in the `sweep` group):
`SweepEntityRollbackTests` (asserting), `SweepEntityMirrorTests` (probe), `SweepEntityLifecycleTests`
(asserting), `SweepEntityReproTests` and `SweepPlantInteractionTests` (repros + probes).
Tuning: code defaults unless a test says otherwise; EN-3 is run both ways.

Harness note for other sweep parcels: restoring snapshots in ASCENDING frame order after a
long reference run (as `SweepCombatRollbackTests` does) jumps into a future the terrain
journal has already discarded; with any terrain change in the run, the replay diverges on
the first frame for reasons that are not a game bug. Restore in descending order.

## Findings

| ID | Title | Class | Severity | Repro |
|---|---|---|---|---|
| EN-1 | Thorn patches grow into a live plant's own cell | bug (two rules disagree) | low-medium | `SweepPlantInteractionTests.ThornGrowth_NeverEntersALivePlantsCell` |
| EN-2 | A TNT blast instantly kills any plant it grazes (the "Hazard kills plants" rule) | doc contradiction / bug | medium | `SweepPlantInteractionTests.TntRim_DealsItsDamage_NotAnInstantKill_ToAMaturePlant` |
| EN-3 | "Unbreakable" Hardened walls break under ordinary tile damage; Bastion bolts tunnel out of a sealed room | bug (doc contradiction) | medium-high | `SweepEntityReproTests.RailBolts_DoNotBreakHardenedWalls(false/true)`, `.DamageCell_DoesNotBreakAnUnbreakableWall` |
| EN-4 | Co-op partners' spikes and thorns hurt each other | bug (comment vs code) | medium (co-op stage `depths`) | `SweepPlantInteractionTests.CoopPartnersThorns_DoNotHurt(coop: True)` |
| EN-5 | Enemy spikes/thorns never damage a plant, even grown into its cell | emergent | low | `SweepPlantInteractionTests.Probe_OwnThornsIntoOwnPlant_AndEnemyThornsBesideAPlant` |
| EN-6 | Collision at a tile seam breaks left/right mirror symmetry | bug (physics, met via Quillback) | low | `SweepEntityReproTests.SeamLanding_IsMirrorSymmetric(8)` |
| EN-7 | A rolled-back Generic entity (ball, balloon) comes back without its sprite | bug (render-only) | low | `SweepEntityReproTests.RehydratedBall_KeepsItsSprite` |
| EN-8 | Prism's ray emitters keep firing (and exploding) after the Prism dies | design question | info | `SweepEntityLifecycleTests.KilledAtAnyPhase_LeavesNothingOfItself("Prism")` output |

Negative results (asserting, all pass, kept as regression guards):

- **Rollback, 47 kinds** (`SweepEntityRollbackTests.Rollback_ReplaysTheSameSim`): 14 snapshot
  frames each, wrong branches of 6/20/90/150 frames (long enough for projectiles to die and be
  rehydrated, enemies to be killed and rehydrated), 60-frame replays. Zero sim divergences.
  Field-level restore mismatches found were all per-step scratch or render caches, checked by
  reading the code: `PhysicsBody.Frozen`/`CrushDvThisStep`/`ContactEvents`/`PinStaticNormals`
  (rewritten every StepSwept), `EnemyEntity._senses` (lazily rebuilt per Decide), Stormcaller/
  StormBeam `_lanes`, RayEmitter `_reach/_stopX/_stopY/_wedges` (re-derived each Update before
  use), StormIce `_circles/_gaps` (a pure function of seed + position), TutorialShieldDummy
  `_clankGen/_clankDir` ("render-only"), EnemySpawner `LiveCount` (recounted each Update),
  SiegePod `_terrain` (render handle), and the Generic `Sprite` (EN-7). Every plant's
  scratch round-trips; every enemy FSM index/vars/Scratch/Energy/RNG round-trips.
- **Lifecycle, 47 kinds** (`SweepEntityLifecycleTests`): a minute idle with no NaN, no runaway
  entity count (max: Frog 23 under its documented cap of 36; Wizard 22 incl. 7-s orbs), no
  non-rooted entity buried in solid for 2 s, nothing leaving the box except via EN-3; a kill
  (a 10000-damage hitbox through the real CombatSystem, after the entity's own Update) at 30
  points of each entity's life leaves no hitbox sourced from the dead entity on any later frame.
- **Thorn spend** (`ThornSpend_IsNeverLost_WhenEvaluateAccepts`): `TryPlant` spends before
  `TryPlantThornPatch`, but over every cell the evaluator accepts the plant succeeds, so the
  meter is never taken for nothing.
- **Static state**: no mutable statics in `Entities/` except render caches
  (`SnapperPlant._silhouette`) and the load-once `FighterCosts.Current`.

---

### EN-1: thorn patches grow into a live plant's own cell

- **Class / severity:** bug (two code paths disagree); low-medium.
- **Repro:** `SweepPlantInteractionTests.ThornGrowth_NeverEntersALivePlantsCell`. P1's spitter at
  (50,39) on the dirt floor; a P0 thorn patch seeded at (51,39). After one spread interval
  (90 frames) the first offshoot is written into (50,39), the spitter's cell:
  `row 39 cols 46..56: ....*^.....` (`*` = plant inside a spike tile). The spitter lives on,
  awake, inside an armed enemy spike.
- **Expected:** planting treats a plant's cell as taken (`PlantRules.Occupied`) and a spike cell
  as not open (`PlantRules.CellOpen`, "not a spike tile"); the plan places a plant "in an open
  cell against a dirt face" (§4). `ThornPatches.PickGrowthCell` (World/ThornPatches.cs:171)
  checks only tile state and the build graph, so growth produces a cell state that no
  planting path may produce. The owner's own thorns do the same to the owner's plants
  (probe test, `*` at col 30).
- **Knock-on:** EN-5 (the spike never hurts the plant it grew into) and the plant now cannot be
  buried in that cell by the usual rules (the cell is Spike, not Solid).
- **Confidence:** high. **Refuted?** Tried both teams; it happens for any plant next to a seed
  or offshoot, since nearest-first growth picks the cell beside the seed.

### EN-2: a TNT blast instantly kills any plant it grazes

- **Class / severity:** doc contradiction with gameplay effect; medium (TNT is a stock player
  tool: RMB then LMB in open air).
- **Repro:** `SweepPlantInteractionTests.TntRim_DealsItsDamage_NotAnInstantKill_ToAMaturePlant`.
  A mature snapper (2.2 HP) one blast radius from an uncharged TNT, root cell outside the
  crater. The detonation's outer-rim box (1.2 body damage; even the core is only 1.6) kills it
  outright: `f5 tnt det=True snapper hp=0.000 dead=True root=Solid`.
- **Cause:** `PlantEntity.OnHit` (Entities/Plants/PlantEntity.cs:122, 130) sets Health to 0 for
  any `hit.Owner == Faction.Hazard`, on the stated assumption "SiegeBlast — the only Hazard
  source". `TntExplosive` (Entities/TntExplosive.cs:208, 251) also publishes
  `Faction.Hazard` boxes (added 2026-12-16/17, after the plant rule of 2026-11-19).
- **Expected:** the comment's own premise; the plan gives plants "a real health pool"
  (§4 "Hittable") and reserves the instant kill for the siege shot (§4.4 "kills plants it
  touches"). As built, one TNT clears every plant in its rim, owner's included.
- **Confidence:** high.

### EN-3: "unbreakable" Hardened walls break under ordinary tile damage

- **Class / severity:** bug (doc contradiction); medium-high: it opens sealed stages.
- **Repros:** `SweepEntityReproTests.RailBolts_DoNotBreakHardenedWalls`: stock rail bolts fired
  at a two-cell Hardened wall every 1.5 s break the inner cell after 3 bolts on code-default
  tuning (Hardened 20 HP) and after **16 bolts (~24 s of fire)** on shipped
  `material_strengths.json` (120 HP). `DamageCell_DoesNotBreakAnUnbreakableWall`: one
  `ChunkMap.DamageCell(…, 200)` empties a Hardened cell.
- **Seen in the idle sweep:** a Bastion in the sealed arena tunnels through both side walls in
  under 30 s (code defaults) and its bolts fly out of the world
  (`IdleMinute…("Bastion")`, `("FighterTurret")`); Prism's ray emitters eat the floor down
  through the Hardened bedrock and the Prism falls out of the box (`IdleMinute…("Prism")`).
- **Expected:** `TileTypes.IsUnbreakableWall` (World/Tile.cs:179-180, "the bedrock-grade wall
  materials"); TUTORIAL_PLAN §1 ("The bulk of the level is unbreakable: Hardened") and §5
  (Root "unbreakable … same rules as Hardened"); material_strengths.json ("lance-proof, never
  eaten"); PLANT_SEEDS_PLAN §8a (the garden's "steep cliffs of indestructible rock … so nobody
  can walk away"). Only the block-eater, the thorn rot, the picker and the grab consult
  `IsUnbreakableWall`; `ChunkMap.DamageCell` (World/ChunkMap.cs:1756-1778) and
  `DamageCellAtLayer` do not, so every tile-damage source (rail bolts, ray emitters, TNT
  craters, slashes, impacts) wears Hardened down like any 120-HP block.
- **Refutation attempts:** run on both tunings; the plan table's "Hardened: nothing — stops at
  the first cell" for the siege lance is honoured (PlantSiegeBlastTests), so the lance has its
  own exemption and the general path does not. Not in BACKLOG.
- **Confidence:** high that code and docs disagree; which one is intended is the owner's call
  (the 120 HP and the "10x stone" comment in MaterialStrengths suggest "very hard" was meant
  at one point).

### EN-4: co-op partners' spikes and thorns hurt each other

- **Class / severity:** bug (comment vs code); medium on the co-op stage `depths`.
- **Repro:** `SweepPlantInteractionTests.CoopPartnersThorns_DoNotHurt(coop: True)`: a Stage with
  `Coop = true`, P0's thorn patch under P1: P1 loses 1.0 HP in two seconds, exactly as in
  versus (`coop: False`, the control, passes).
- **Cause:** `SpikeContactSystem.Opposes` (World/SpikeContactSystem.cs) is a pure team test and
  its comment says "Co-op players who shouldn't hurt each other share a team". They do not:
  `Teams.ForPlayerIndex` gives 0 and 1 regardless of `Stage.Coop`, nothing reassigns teams in
  co-op, spike contact calls `OnHit` directly (bypassing CombatSystem's co-op gate,
  World/CombatSystem.cs:309), and `Simulation.Step` passes `Coop` to `_crystals.Apply` but
  not to `_spikes.Apply`. Applies to hand-placed spikes (block-bar key 5) and crystal-wave
  thorns too, since they use the same contact system.
- **Expected:** Simulation.cs:81 ("Co-op: no player-vs-player hits") and the Opposes comment.
- **Confidence:** high.

### EN-5: enemy spikes and thorns never damage plants

- **Class / severity:** emergent; low.
- **Probe:** `SweepPlantInteractionTests.Probe_OwnThornsIntoOwnPlant_AndEnemyThornsBesideAPlant`:
  P0 thorns grow beside and then INTO P1's spitter (`*` at col 61 from t=5 s); after 8 s the
  spitter has lost nothing.
- **Cause:** `SpikeContactSystem.Apply` skips any body with `IgnoreTiles`
  (World/SpikeContactSystem.cs:102), and `Entity.Rooted` sets `IgnoreTiles`, so every plant
  (and every rooted prop) is immune to spike contact.
- **Why probably unintended:** thorns are "owned … hurts every other team (the spike rule)"
  (plan §4 shared rules) and a plant is an other-team body; combined with EN-1 the enemy
  thorn sits inside the plant doing nothing. Possibly intended (thorns are "area denial" for
  players); the plan does not say.

### EN-6: collision at a tile seam breaks mirror symmetry

- **Class / severity:** bug (universal invariant), low; Physics/, met here.
- **Repro:** `SweepEntityReproTests.SeamLanding_IsMirrorSymmetric(8)`: an octagon (the
  Quillback's body shape) dropped with its bottom vertex exactly on the seam between two floor
  tiles drifts -0.323 px; the mirror-image drop on the mirrored seam also drifts -0.323 px
  (mirror symmetry wants +0.323). The seam contact's tie-break picks the same world side
  either way. With the Quillback itself (friction 0.12) the effect is +1.9 px and
  47 px/s sideways on landing in one run and nothing in the mirrored one
  (`SweepEntityMirrorTests.Mirror_GivesMirroredRun("Quillback")`, f18).
- **Confidence:** high that the asymmetry is real (both runs printed); its size is small.

### EN-7: a rolled-back ball or balloon comes back without its sprite

- **Class / severity:** bug, render-only; low.
- **Repro:** `SweepEntityReproTests.RehydratedBall_KeepsItsSprite`: snapshot, ball dies, restore
  rehydrates it: `original sprite Sprite; rehydrated sprite null`.
- **Cause:** `EntityFactory.Rehydrate`'s Generic case (Entities/EntityFactory.cs:119) builds a
  bare `Entity` from Polygon + Impact; `RestoreState` carries Mass/Color/GravityScale but no
  Sprite. After any rollback that had to recreate a ball, balloon or floating ball (a death
  predicted then rolled back, which is routine in netplay), it draws as its polygon outline.
  Also seen in `SweepEntityRollbackTests("Ball")` (the ball dies in a wrong branch; after
  restore its `Sprite` is null); the sim state itself replays identically.

### EN-8: Prism's ray emitters outlive the Prism

- **Class:** design question; info. Killing the Prism leaves every planted `RayEmitter` running
  to its 7-s life and end-of-life blast (16 of 30 kill points). RayEmitter's header documents
  "killing it early removes it quietly" for the emitter itself; neither file says what the
  boss's death should do to them. Same shape for the enemy spawner (documented: spawnees
  outlive the nest) and Wizard orbs (7-s lifetime).

## Cross-parcel observations (not entity bugs; one line each for the owning parcel)

- Player mirror asymmetry: in `SweepEntityArena`, P0 walking right and clicking from frame 0
  vs the mirrored run diverges by frame 4 (GroundSlash1, x 273.778 vs 273.789, vx 53.83 vs
  54.28), on stone or dirt floors, code-default tuning. The combat parcel's
  `SweepCombatSymmetryTests` (players placed by hand after a facing tap) passes, so the
  difference is in walking + slashing from a fresh spawn. Not pursued (movement scope).
- Training stage dummies: a secondary player added in `Populate` (Stage.cs:610, ToyDummyStage,
  TutorialSurfaceStage) has no `_secondSpawn` unless the stage is versus; the sim's own respawn
  path then respawns it at `FindSafeRespawn((0,0))` before the stage ticker sees it dead.
  Close to FZ-9.

## Not covered

- Fighter league/forge/competition tooling, `FighterArena` runners (tools, not sim entities
  in play); `PullPointEntity`, `GrabThrowEntity`, `MassBall`, `LobbedAreaProjectile`,
  `ChargedBlast` lifetimes (they are player-action children; rollback of them was covered by
  the combat/terrain parcels and only indirectly here).
- Boss multi-phase scripts beyond what a minute of idle + a minute of approach-and-click
  reaches (Stormcaller's later phases, Warlord's cage, Quillback dig/pillar).
- Entities at chunk seams and in streaming (endless) terrain; plants on stages other than the
  test arena; bot planting.
- Block-eater beyond the existing PlantBlockEaterTests (whose coverage of spread, firebreaks,
  lapse, every break path and rollback is already thorough); nothing new found by reading.

## Could not verify (code reading only)

- `EnemyEntity.TriggerStagger` runs `Exit`/`Enter` with a context holding only Self + Facing
  (EnemyEntity.cs:249-260); any movement state whose Exit/Enter reads more (Target, Chunks, Spawner)
  would misbehave. Not checked state by state; no failure seen in the kill sweep.
- Whether EN-3's intent is "unbreakable" (docs, `IsUnbreakableWall`) or "very hard" (the 120-HP
  number): the code cannot say; both readings are cited.
