# MTile — Codebase Overview

A 2D platformer in C#/MonoGame where the player slashes, stabs, pulses, fires, and erupts blocks to shape the battlefield while moving through chunked tile terrain. 

The game logic lives at the repo root and is compiled by several hosts (see `CLAUDE.md` for the project layout and build commands): `MTile.Core` (the library), `MTile.Desktop` (DesktopGL host), `MTile.Web` (KNI/Blazor WASM host), `MTile.Tests` (xUnit), plus the tooling projects `MTile.Probe`, `MTile.Demo`, `MTile.Bench`, `MTile.FxLab` and the `MTile.Rtc` transport. Fixed timestep of 60 fps (`Simulation.FixedDt = 1/60`).

> **Architecture in one sentence:** [`Simulation`](Simulation.cs) is the deterministic game world that advances on inputs alone via `Step(PlayerInput)`; [`Game1`](Game1.cs) is the render/input shell around it; snapshot/restore and the rollback session on top of it are **built and running** (`Net/`). 

## Per-area maps

This file is the architecture level. One level down, each source area has a `MAP.md` beside its code: a file-by-file index (with section indexes for the big files), the per-frame flow with `file:line` anchors, the invariants and traps, "where to change X", and which tests cover it. **Read the map for an area before opening its files.**

| Area | Map |
|---|---|
| Sim core: `Simulation.cs`, `Stage.cs`, `Sim/` (ECS), `Physics/` | [Sim/MAP.md](Sim/MAP.md) |
| `World/` tiles, chunks, journal, hitboxes; `Levels/`, `Stages/` | [World/MAP.md](World/MAP.md) |
| `Character/` core: `PlayerCharacter`, `Movement/`, `Sensing/`, `Input/` | [Character/MAP.md](Character/MAP.md) |
| `Character/Action/` (index of every action in `ActionStates.cs`) | [Character/Action/MAP.md](Character/Action/MAP.md) |
| `Character/Corrector/` (lattice planner, trackers, solver) | [Character/Corrector/MAP.md](Character/Corrector/MAP.md) |
| `Entities/` and the enemy framework ("add an enemy" recipes) | [Entities/MAP.md](Entities/MAP.md) |
| `Net/` rollback session and bots; `MTile.Rtc/` | [Net/MAP.md](Net/MAP.md) |
| `Animation/`, rigs and clip format | [Animation/MAP.md](Animation/MAP.md) |
| `Drawing/`, `Presentation/`, the `Game1.cs` draw path | [Drawing/MAP.md](Drawing/MAP.md) |
| Tooling: `MTile.Demo/`, `MTile.Probe/` (full command table) | [MTile.Demo/MAP.md](MTile.Demo/MAP.md) |

Each map is stamped `Verified against: <commit> (<date>)` and lists the paths it `Covers:`. `scripts/check-maps.py` lists the maps whose covered code has commits newer than the stamp; a stale map still helps with navigation, but re-check its line numbers and traps against the code before relying on them, and update the stamp when you re-verify one. Where a map and this overview disagree, the map is the more recently checked.

## Top-level architecture

```
              ┌──────────────────────────────────────────┐
              │  Game1  (render + hardware-input shell)   │
              │  gather PlayerInput → Step → render        │
              │  particles · cursor trail · camera · sprites (cosmetic-only)
              └───────────────────┬──────────────────────┘
                                  │ Step(PlayerInput)
              ┌───────────────────▼──────────────────────┐
              │  Simulation  (deterministic world)        │
              │  players · entities · chunks · combat ·   │
              │  platforms · combat dedupe · id counters  │
              └──┬──────────┬───────────┬──────────┬──────┘
                 ▼          ▼           ▼          ▼
          Player FSMs   Entity AI   Physics     Combat
          (movement +   + projec-   (StepSwept  (hitbox ↔ hurtbox
           action)      tiles       resolves    SAT, tile damage)
                                    bodies)
```

**The sim/render split is the load-bearing invariant.** `Simulation.Step` is the only thing that mutates game state, runs on a fixed `dt`, and reads input solely from the `PlayerInput` it's handed. `Game1`'s cosmetic systems (particles, `_cursorTrail`, sprite animation, `Camera`) read sim state but **must never write back into it** — they're downstream of `Step`. This is what makes the sim deterministically replayable.

The data lattice tying the subsystems together: 

| Channel | Producer | Consumer |
|---|---|---|
| `EnvironmentContext` | `PlayerCharacter.Update` builds it once/frame | Both FSMs + checkers query it |
| `MovementModifiers` | Current `ActionState.ApplyMovementModifiers` | `MovementState` config reads (WalkAccel, GravityScale, …) |
| `PhysicsBody.AppliedForce` | `MovementState.Update` writes; `ActionState.ApplyActionForces` augments | `PhysicsWorld.StepSwept` integrates |
| `HitboxWorld` (offensive) | Action states + entity AI publish during frame | `CombatSystem.Apply` reads at end of frame |
| `HurtboxWorld` (defensive) | `IHittable.PublishHurtboxes` at frame start | `CombatSystem.Apply` reads |
| `IntentBuffer` (gestures) | `InputParser.Detect` (Click/Stab/Circle/PressEdge) | Action preconditions Peek + Consume |
| `ConditionState` (offensive flags) | Action `Enter`/`Exit` set Slash2Ready/RecoveryActive/etc | Action preconditions; `Tick` expires by frame |
| `CombatState` (defensive flags) | `PlayerCharacter.OnHit` + crush check set Hitstun/Launched/Stun/Guard | Jump/attack preconditions |
| `HitIdAllocator` | One per `Simulation`, threaded via `EnvironmentContext.HitIds` / `IEntitySpawner.HitIds` | All hitbox-publishing code mints `HitId`s |
| `ForceFieldWorld` (fields) | Action states publish during frame (hold/push/grab/throw) | `ForceFieldSystem.Apply`, **before** physics |
| `OnTileBroken` / `OnPlayerRespawn` events | `ChunkMap.BreakCell` / `Simulation.Step` | `Game1` spawns cosmetic particles |

**Coupling rule**: Actions may read movement state; movement code MUST NOT read action state. `MovementModifiers` and `AppliedForce` are the only channels in that direction.

## Simulation & determinism ([Simulation.cs](Simulation.cs))

`Simulation` owns every piece of state the world reads or writes and advances it one fixed step via `Step(PlayerInput)`. Two constructors: a headless one (terrain supplied directly + a `populate` delegate — used by tests) and the real one (`GameConfig` + `Stage`). It implements `IEntitySpawner` (AI/projectiles spawn children) and `IChunkProvider` (entities mutate terrain).

There are two entry points: `Step(PlayerInput)` for solo and `Step(p0, p1)` for two players (injects `p1` into the first secondary's `Controller`, then falls through to the same body). Drag-to-build is no longer a `Step` phase — it moved per-player into the terrain-building actions.

**`Step` phase order** (line anchors and the physics sub-steps are in [Sim/MAP.md](Sim/MAP.md); the headless `SimRunner` follows the same order but is only a partial mirror — see Testing):
1. Inject `input` (`Step(p0, p1)` first injects `p1` into the first secondary's `Controller`); advance the absolute sim clock `_elapsed += FixedDt` and the frame counter.
2. `StreamTerrain` — endless (`WorldGen`) levels only, from last frame's player positions.
3. Stage tickers, incl. dynamic surfaces (`MovingRectangle` platforms) as a **pure function of `_elapsed`** — no hidden accumulator, so they snapshot cleanly.
4. `ChunkMap.TickSprouts(dt)` + `ChunkMap.Impact.Tick(dt)`.
5. Combat frame: clear hitbox/hurtbox/**force-field** registries → every `IHittable.PublishHurtboxes` (primary, secondaries, entities in World order) → `_player.Update` (publishes hitboxes + fields) → secondary players → entity AI `Update` → `CombatSystem.Apply`. Hitboxes resolve here, **before** physics.
6. `ForceFieldSystem.Apply` — after every publisher has updated, also before physics. `onGrabHeld`/`onThrown` callbacks flag victims via `CombatState.MarkGrabbed`/`RegisterThrown`.
7. Player respawn on death (deterministic, inside `Step`; fires `OnPlayerRespawn`) — primary, then secondaries.
8. `PreStep` on entities, then players (hitstop/rooted bodies are parked here) → spike pre-step capture → `LaunchSystem.StepSwept`, which wraps `PhysicsWorld.StepSwept` with the launch decay/reflect bookkeeping.
9. Spike and crystal contact passes (`_spikes.Apply`, `_crystals.Apply`). These land after the respawn check, so a player they kill is dead for the next frame's tickers.
10. Sweep up dead entities.

`Checksum()` is a cheap order-stable FNV-1a fingerprint over the players' pose/velocity/health, the entity set (index, pose/velocity, health) in World order, the id counters, and terrain plus its sparse tables. Enemy AI state (FSM indices, vars, scratch) is not in it. It's the netcode desync guard, not a snapshot — a mismatch between peers at the same frame is a hard desync.

### The ECS substrate ([Sim/ECS/](Sim/ECS/))

`Simulation` no longer holds `_bodies`/`_entities`/`_hittables` lists. Bodies and entities live in a hand-rolled sparse-set `World` ([Sim/ECS/World.cs](Sim/ECS/World.cs), `ComponentStore.cs`, `Query.cs`, `WorldSnapshot.cs`, `Components/EcsComponents.cs`) keyed by generational `EntityId`s. Stores are marked at construction (`MarkWorldStores`) as either:

- **live-only** — `PlayerRef`, `EntityRef`, `PhysicsBodyComponent`: skipped by capture, re-registered in canonical order on restore.
- **snapshotted value stores** — `PlayerData`, `EntityData`, `BodyStateComp`: plain data, the latter two with deep-clone hooks.

Per step the World is projected into `_bodyScratch`/`_entityScratch` for the solver. The public `Entities`/`Bodies` properties allocate fresh lists per access — render/test-only, off the hot path.

### Snapshot / restore

[`SimSnapshot`](SimSnapshot.cs) is small because the ECS World *is* the player+entity snapshot: `HitIdValue`, `World`, `Elapsed`, primary + secondary `ControllerState`s, `Dedupe`, `HitConfirm`, `Recoil`, `Platforms`, `Terrain`, plus match scoring (`KosP1/KosP2`, `MatchResult`, `MatchEndFrame`; rules in `MatchRules.cs`, mixed into `Checksum()` only when `Simulation.Rules` is active). The old `PlayerSnapshot[]`/`EntitySnapshot[]` arrays are gone.

`Snapshot()` first syncs every live player and entity's serializable state into its World value components (`CaptureState(_world)`), then calls `_world.Capture()`. `Restore(snap)` restores the World's id bookkeeping, rewinds terrain, re-registers the live-only refs in canonical order (primary, secondaries, then entities in `EntityData` order), and rehydrates entities that no longer exist via `EntityFactory.Rehydrate`. **Caveat:** that canonical order equals the pre-restore registration order only when every secondary player was registered before any entity. All shipped stages do that (P2 is added in the constructor or first in `Populate`); a stage that calls `AddSecondaryPlayer` after `SpawnEntity` would step bodies in a different order after a rollback than before it.

- **Bodies** → [`BodyState`](Physics/BodyState.cs): pose + kinematics + **every** constraint, deep-cloned in order with its `LastImpulse` (soft state-owned contacts such as `FloatingSurfaceDistance`/`PointForceContact` included). After a restore the owning state's `ResetTransient` re-takes its cloned contact by Owner tag.
- **Players** → `PlayerData`: FSM selection as **registry indices** (states/actions are flyweights constructed in fixed order), per-activation data as the [`MovementVars`](Character/Movement/MovementVars.cs)/[`ActionVars`](Character/Action/ActionVars.cs) value structs, helper objects deep-cloned (`PlayerAbilityState.Clone`, parser/intents capture, eruption gesture deep-copy).
- **Combat** → dedupe table by `HittableId`, plus the two 1-frame inboxes (`HitConfirm`, `Recoil`).
- **Terrain** → [`TerrainSnapshot`](World/TerrainSnapshot.cs): the dense tile grid is too large to copy, so it's rolled back via an inverse-delta journal ([`TerrainJournal`](World/TerrainJournal.cs)) — a snapshot stores `Mark`, restore replays entries past it in reverse. Sparse side-structures (sprout graph, per-cell HP, foam timers, impact accumulator) tick every frame so they're value-snapshotted instead. **Caveat:** journal marks are instance-relative, so terrain restore is same-instance only (the rollback case). [`DenseTerrainCapture`](World/DenseTerrainCapture.cs) provides a portable full-grid alternative for tooling/tests.

### Rollback netcode ([Net/](Net/))

Built and running, not planned. [`RollbackSession`](Net/RollbackSession.cs) does predict → snapshot-ring → reconcile → replay with `InputFrameDelay = 3`, `StallSlack = 3`, `BufferLen = 60`, and piggybacked `Checksum()` desync detection. Around it: `InputRing`, `SnapshotRing`, `InputCodec`/`InputPacket`, `IRemoteInputSource`, the offline P2 bots (`GameConfig.BotOpponent` picks one; `Net/Bot/BrawlerBotInputSource` is the code default — a utility brain over raw-`PlayerInput` maneuvers, `Plans/BOT_AI_PLAN.md`), `BotInputSource` (seeded-random stub, not used by `Game1`), `NetSetup`. Transport is `MTile.Rtc` (WebRTC, manual copy/paste SDP signaling via `MTile.Desktop -- host|join`).


**Bot controller** ([`Net/Bot/Control/`](Net/Bot/Control/), design in [Plans/BOT_BEHAVIOR_ARCHITECTURE.md](Plans/BOT_BEHAVIOR_ARCHITECTURE.md)). The Bulldog family (`BulldogBot`, `HarrierBot`, `RangerBot`) runs on `BotController`: perception builds a `BotView`, then two parallel selectors pick the **Move** holder (reflex, else a committed action's Move claim, else the current stance) and the **Act** holder (an action or the Idle arm), and constraints (`SpikeGuardConstraint`) mask the final `PlayerInput`. A `BotBehaviour` has a category (stance / reflex / action / constraint), a `MoveClaim` (`None`, `Exclusive`, `Forbid(keys)`; `Forbid(all)` is hold-still) and a `Bet(view)` of `(dealt, taken, horizon)` in HP. Stances (`ChaseStance`, `StepOutStance`, Ranger's `HoldRangeStance`) return a target relative to the opponent; `MoveExecutor` turns it into keys (walk, stuck hop, air steer) and hands detours to `RoutePlanner`. `BetLedger` keeps additive per-(behaviour, `Situation` bucket) offsets that settle each bet toward realised HP; it is off for plain Bulldog and on for Ranger. `ControllerTrace` records occupancy, acquisitions, preemptions and oscillation counts, printed by `ZzzDuelistLeague` and `ZzzRangerEval` via `BotTraceReport`. `BotManeuver` remains the shared base and declares its own `Category`/`Move`. `BrawlerBotInputSource`, `CitadelBot`, `RiposteBot`, `RampartBot` and `CamperBot` still run the legacy `Poll`/`Locomote` loop (phase 2, BACKLOG 5.21).

`Game1` takes an optional `NetSetup`; with one present it drives `_session.TryStep()` instead of stepping the sim directly, and `LocalPlayer` follows `_net.LocalPlayerIndex`. Offline-with-a-second-player polls the bot chosen by `GameConfig.BotOpponent` for P2's input (bots never run in a networked match, so none of their state is snapshotted). Stage save (Ctrl+M) and reload (F5) are gated off whenever a session exists.

**`NetSetup` is the transport-agnostic seam** — just `LocalPlayerIndex`, an `Action<byte[]> Send`, and a `ConcurrentQueue` for delivery. This paid off: adding browser multiplayer required **zero changes under `Net/`** (verified — `git diff` over `Net/` across the entire browser-PvP effort is empty). Two transports now meet the sim at that seam:

- **Desktop** — `MTile.Rtc/RtcConnection.cs`, driven by `MTile.Desktop -- host` / `-- join`.
- **Browser** — `MTile.Web/wwwroot/mtileRtc.js`, a hand-written twin. `MTile.Web.csproj` explicitly *excludes* `MTile.Rtc/` from compilation, so these are parallel implementations, not shared code. They are wire-compatible (same blob format, same `"mtile"` channel, `{ordered:false, maxRetransmits:0}`, non-trickle ICE) — but **cross-play is forbidden anyway**, because float determinism doesn't hold across runtimes. Same build on both ends, always. Only the browser lobby enforces it (its hello carries `LobbyHello.BuildId` and a mismatch fails the lobby); the desktop host has no version check.

### Browser PvP ([MTile.Web/](MTile.Web/))

- **Lobby/signaling** — two paths. *Room code*: `wwwroot/signaling.js` writes to Firestore, where the room doc id **is** the code (5 chars from an unambiguous alphabet, no `0/O/1/I/L`), schema `rooms/{CODE} = { offer, createdAt, expireAt }` with the joiner adding `answer`; 1h TTL; `?room=CODE` deep-links into join. *Manual*: the original copy/paste blob exchange, kept as a fallback and as the path the smoke test drives. The Firebase SDK is lazily dynamic-imported, so the page still works offline in solo/manual mode.
- **Security** — `MTile.Web/firestore.rules` allows `get` but not `list` (no room enumeration), restricts `create` to exactly the three expected fields with an 8KB offer cap, and permits exactly one `update` that may only add `answer`. No deletes. Setup steps in `MTile.Web/FIREBASE_SETUP.md`.
- **Interop** — `MTile.Web/Pages/Index.razor.cs` runs a lobby FSM (`Menu → HostGathering/JoinEnterCode → … → Playing/Failed`). JS→C# via `[JSInvokable]` (`OnRtcOpen`, `OnRtcMessage(byte[])`, `OnRtcState`, `TickDotNet`); the send hot path prefers synchronous `IJSInProcessRuntime.InvokeVoid` and latches to base64 if `byte[]` marshaling throws.
- **STUN only, no TURN** — `iceServers` is built with `{urls}` and no credentials, so symmetric-NAT/CGNAT pairs still fail to connect. This is the main thing standing between the current state and "send a stranger a link" (`Plans/INTERNET_READY_PLAN.md` Phase 2).

### Determinism rules (when touching sim code)
- **No sim-affecting mutable statics.** `HitId`s come from the per-`Simulation` [`HitIdAllocator`](World/HitIdAllocator.cs); block type is per-`PlayerCharacter` (driven by that player's own input), not global.
- **All input arrives via `PlayerInput`** — no polling hardware mid-step. The block-picker (1-4 materials, 5 = Spike material) is interpreted inside `PlayerCharacter.Update`. (`PlayerInput.F` is the seed-bar swap — edge-triggered in `PlayerCharacter.Update`; `R`/`P` have no gameplay reader any more, but the netcode still carries and compares them.)
- **Same iteration order on restore.** Lists are rebuilt deterministically (see the registration-order caveat under Snapshot / restore).
- `MovementConfig` and reference-clip hot-reload are gated behind `GameConfig.HotReloadMovementConfig` (default on) **and** forced off whenever `Game1` has a `NetSetup`.

Topology target is **same-build P2P** (desktop↔desktop or WASM↔WASM), so `float`/`MathF` determinism is a non-issue (same binary). See `Plans/ROLLBACK_ROADMAP.md`, `Plans/STATE_SNAPSHOT_PLAN.md`, `Plans/GGPO_PLAN.md`.

## Stages ([Stage.cs](Stage.cs))

A `Stage` bundles "what to load at start": `TerrainConfig` (filename in `Levels/`), `PlayerSpawn`, and a `Populate(Simulation)` delegate that spawns entities + registers platform tickers. `Stages` is a code registry (stages contain behavior, not just data); `configs/game_config.json`'s `Stage` field selects one by name. Eight stages today: `spires` (the endless procedural world — see `WorldGenerator` below), `start` (the original test world — moving platform, ferris-wheel cluster, balloons/balls, one stalker), `arena` (bounded combat room — stalkers, turrets, ammo balls), `plain`, `training`, `corridor` (the corrector stress harness — pairs with `PlayerCharacter.RestrictToFallAndStand()`, which strips the movement registry to Falling+Standing), `gym`, and `flat`. `island` (`Stages/IslandStage.cs`, in the lobby) is a small dirt-over-stone island floating in open air; it sets `Stage.WindY` (the high wind, [World/HighWind.cs](World/HighWind.cs): from 25 rows over the ground of every open duel stage a gale pushes players toward the middle, eats blocks and hurts those who stay, so a tower is not an escape) and `Stage.VoidY`, a kill plane — `Simulation.Step` zeroes the health of any player whose body centre is below it, so the ordinary KO → respawn path takes over. Bots other than `ApexIsland` (`Net/Bot/VoidGuard.cs`) do not know about the void. `home` (`Stages/HomeStage.cs`, `Levels/home.json` + `home_*.txt`) is the adventure hub — the web lobby's "Adventure" entry (the old endless `adventure` world is now the lobby's "Endless Hills"): meadows with trees, a lake, a cave through a cliff foot, and a ledge climb to the cliff top. Its doors are `StagePortal` entities from the `HomePortals` table (one line per destination; a null destination is the sealed spare slot): standing in one and pressing Up plays `EnterDoorAction` (a short step into the dark), whose last frame raises `IEntitySpawner.RequestStage` → `Simulation.OnStageTravel`, which `Game1` consumes after `Step` by loading that stage — offline only (no subscription with a `NetSetup`). Once you leave home every stage reached by travel gets a return door beside its spawn (`StagePortal.PlaceReturn`, same cell every visit), and a door trip arrives standing in the new stage's door back (`StagePortals.ArrivalDoor`), so a door pair is the same two spots every time. Doors are drawn by `Drawing/DoorRenderer.cs` (a flat dark fill; the frame is real background-layer `Doorframe` blocks, `StagePortal.BuildFrame`) with no label unless `StagePortal.ShowLabel`. Plants add `garden` (the `adventure` terrain walled in with `Hardened`; the plant duel arena, in the lobby) and a family of debug showcase stages `plant_show*` (not in the lobby) — see [Plants](#plants-entitiesplants). `hand` (`Stages/HandBossStage.cs`, in the lobby next to `prism`) is the Hand boss arena: a closed 44 x 28 Hardened box with the boss hanging in the middle (`Stage.CameraZoom` 2.0 so the whole arena is on screen).

## Physics ([Physics/](Physics/))

### `PhysicsBody`
Pure kinematic data: `Position, Velocity, AppliedForce, Polygon, Constraints, Impact, FrictionScale, LastImpulseMagnitude`. `AppliedForce` is treated as direct acceleration (no mass term inside the integrator). `Constraints` holds `PhysicsContact`s. `Impact` is nullable — when non-null, the body damages tiles it crashes into ([Physics/ImpactDamage.cs](Physics/ImpactDamage.cs)). `LastImpulseMagnitude` records the largest `|vnRel|` absorbed last step (read by player crush-damage). `FrictionScale` is captured/restored with the body.

### `PhysicsWorld` ([Physics/PhysicsWorld.cs](Physics/PhysicsWorld.cs))
Two integrators:
- **`Step`** — discrete: move by `velocity * dt`, then push the body out of overlapping shapes via MTV. **Dead code: nothing calls it, tests included.**
- **`StepSwept`** — used by the main loop. Sweeps the body's displacement against all shapes via swept-SAT, picks earliest `T`, advances `(1-T)` along the residual displacement, loops up to 4 bounces. Plus a discrete depenetration pre-pass (up to 12 deepest-first push-outs) for any sprout that flipped solid mid-overlap.

At every impulse site it computes `vnRel = (body.V - shape.V) · normal` and applies `body.V -= vnRel · normal` to zero relative normal velocity — **capped by how much impulse the impacted tile face can absorb** (excess carries through instead of being eaten). Tile damage from an impact goes through `ImpactSpringField.Apply` (kinetic energy `½·Impact.Mass·ImpactMassScale·vn²` spent against the pressed cells; cells that break cushion the crush Δv). There is no `TryApplyImpactDamage`, and the `ImpactDamage` fields `ImpulseThreshold`/`DamagePerUnitImpulse`/`BreakThreshold`/`NormalRetainOnBreak` are never read. Friction (`SurfaceContact.Friction`) is Coulomb-ish: caps per-step tangential velocity change at `friction · dt`, gated off when the state pushed along the same tangent.

### Launches ([Physics/Launch.cs](Physics/Launch.cs))
Bookkeeping over `Body.Velocity`, not a second velocity: a hit with `Hitbox.LaunchDecay > 0` (or a grab-throw release) records its Δv as `PhysicsBody.Launch`, and `LaunchSystem.StepSwept` — what every sim loop calls instead of `PhysicsWorld.StepSwept` — decays only that share before the sweep, reflects it on recorded bounces after, then clamps it to the real velocity along its direction (the fallback for every other case: wall stops, break-throughs, opposing input). Physics stays launch-agnostic: its only inputs are `ImpactMassScale` (fades with the launch, so a launched body breaks walls as if heavier) and its only outputs the per-step `PhysicsBody.ContactEvents` record. Bodies held in hitstop set `Frozen`, which pauses the launch. Decay rates live in `movement_config.json` (`WhipKickLaunchDecay`, `ThrowLaunchDecay`). Gates: `PhysicsLaunchTests`.

### `PhysicsContact` hierarchy
- `SurfaceContact` (abstract): position, normal, minDistance, surface velocity, friction. The `Maintained` flag marks hard contacts that survive a snapshot.
- `SurfaceDistance` — hard, stamped by collision resolution to prevent re-penetration (`Maintained == true`). Pruned next frame if the source surface is gone.
- `FloatingSurfaceDistance` — soft, owned by movement states (Standing's `_ground`, ledge states' `_wall`/`_floor`). Spring force toward the floor; soft (not maintained), so it's rebuilt after a restore.
- `PointForceContact` — soft, also rebuilt after restore.

### `SolidShapeRef` ([World/SolidShapeProvider.cs](World/SolidShapeProvider.cs))
Provider-agnostic shape view: AABB + position + velocity + polygon. `ChunkMap` is the first `ISolidShapeProvider`; moving platforms register additional providers. `WorldQuery.SolidShapesInRect` fans out across all of them.

> **`SteeringRamp` is gone.** The steering-ramp stack that once drove parkour/vault was removed wholesale by the ballistic corrector (`Plans/BALLISTIC_CORRECTOR_PLAN.md`); only stale comments still name it. Corner clearance is now solver rows against exact C-space geometry — see the corrector note under the Movement FSM.

## World / Tiles ([World/](World/))

### `ChunkMap` ([World/ChunkMap.cs](World/ChunkMap.cs))
Dictionary of `Point → Chunk`. Each chunk = 16×16 tiles (`Chunk.Size`); each tile = 11px (`Chunk.TileSize`, was 16). API surface:
- **Cell state** — `GetCellState` returns `Empty | Sprouting | Solid`; `GetCellType` returns `Stone | Dirt | Sand | Foam`.
- **Sprouts** — `TryRequestTile(gtx, gty, type)` builds a Growing or Pending `TileSproutNode` in `Graph`.
- **Damage** — `DamageCell` → `TileDamage.ApplyDamage` accumulates per-cell HP; on threshold the cell breaks. `BreakCell` flips to Empty and fires `OnTileBroken(center, type)`.
- **Mutation funnels** — `WriteTile` and `GetOrCreateChunk` are the *only* paths that mutate the dense grid, and both record to the `TerrainJournal`. Everything (break, damage→break, sprout finalize/promote, foam decay) goes through them, so "nothing mutates a chunk outside the journaled path."
- **TickSprouts(dt)** — ages Growing sprouts; finalizes complete ones; promotes Pending children; expires Foam timers via `FoamDecay`.
- **Snapshot** — `CaptureTerrain`/`RestoreTerrain` (journal mark + value-copied sparse structures).

### Tile types & decay
`TileType` (`World/Tile.cs`): `Stone`, `Dirt`, `Sand`, and **`Foam`** — a cheap throwaway material (half Dirt's HP) that decays back to Empty after `FoamDecay.DefaultLifetime` (4s). Foam is player-selectable (block picker key 4) but never produced by terrain gen; useful as temporary scaffolding/cover. [`FoamDecay`](World/FoamDecay.cs) is a sparse per-cell timer map off the normal damage path. The same table also times boss-laid cells (`SproutSource.Boss`, registered at finalize for `ChunkMap.BossTileLifetime`), so `BreakCell` now clears a cell's timer whatever its type.

### Side-structures
- [`TileDamage`](World/TileDamage.cs) — per-cell HP accumulator; `MaxHPFor(type)`.
- **Spike tiles** (`TileState.Spike` / `TileType.Spike`, Plans/BLOCK_OWNERSHIP_SPIKES.md §2) — a non-blocking tile in an open cell touching solid on any face; `Tile.Team` holds the placer's team (≤ 4, journaled + hashed with the cell). Placed by `ChunkMap.TryRequestSpike` (spike mass in `TileMassField`, or Shift+RMB; 2× stone's build cost), treated as open air by placement (`TileStates.IsOpen`) so a block overwrites it, knocked off by any hit in `DamageCell`, dropped when its last solid support breaks. [`TileSpikeSeeds`](World/TileSpikeSeeds.cs) is its 1.25 s arming timer. [`SpikeContactSystem`](World/SpikeContactSystem.cs) (Simulation-owned, runs right after `StepSwept`) damages bodies of every other team overlapping an armed spike, scaled by pre-sweep approach speed against the spike's away-from-support normal, through `IHittable.OnHit`, with a snapshotted per-victim cooldown.
- **Thorn rot** ([`ThornRot`](World/ThornRot.cs), `ChunkMap.Rot`) — player-placed spikes are block-eating thorns ("Thorns" on the HUD). A spike placed with `TryRequestSpike(rooting: true)` (the build gestures, and the thorns a crystal wave leaves on the surfaces it touched) infects the block it clings to; the infected block is eaten through `DamageCell` and spreads sideways and, twice as fast, up. Into player blocks under 30 s old (either player's) it spreads without limit; into natural or solidified blocks only within 1 sideways / 2 up of its source. Spikes laid by stages, grown by the rot, or grown by a thorn patch do not root.
- **Thorn patches** ([`ThornPatches`](World/ThornPatches.cs), `ChunkMap.Thorns`) and **block-eater infections** ([`BlockEaterInfection`](World/BlockEaterInfection.cs), `ChunkMap.BlockEater`) — two plant kinds that are *tile state, not entities* (see [Plants](#plants-entitiesplants)). Sparse per-cell tables with `Capture`/`Restore`, ticked from `ChunkMap.TickSprouts`, cleared in `WriteTile`/`BreakCell`, folded into `Simulation.Checksum`. A thorn patch grows ordinary spike tiles under caps and makes the blocks it touches take ×0.5 tile damage (`ChunkMap.DamageCell`); an infection chews enemy-owned blocks through `DamageCell` and spreads across them.
- [`TileImpactAccumulator`](World/TileImpactAccumulator.cs) (`ChunkMap.Impact`) — per-cell impact buildup that bleeds off via `Tick(dt)`.
- [`TileSproutGraph`](World/TileSproutGraph.cs) — DAG of pending/growing sprouts; first parent to finalize promotes a child to Growing and decides its growth direction. Used by drag-build and the eruption planner.

### `TileQuery` / `WorldQuery`
`TileQuery` walks `ChunkMap`'s tile storage directly (cell-aligned, integer-column scans for surface checkers). `WorldQuery` fans out across all `ISolidShapeProvider`s — used by the physics sweep and any code that needs tiles + sprouts + moving rects uniformly.

### `TerrainLoader`
Reads `Levels/*.json` (chunk-position → ASCII filename map + Perlin config). ASCII files use `X` for solid (Stone), anything else empty. Procedural chunks use 1D Perlin height + depth-layered types (Sand crust → Dirt mid → Stone deep).

### `WorldGenerator` — endless streamed terrain
A level that carries a `WorldGen` block (`Levels/spires.json`, stage `spires`) is **infinite** instead of an `Extents` box: `TerrainLoader` installs a `WorldGenerator` on the `ChunkMap` and `Simulation.Step` calls `ChunkMap.StreamAround` for each player, materializing chunks ahead of them forever. Shape is a heightfield summing three noise channels — rolling base, ridged spiky hills, and rare mega-spires whose amplitude is gated by a slower rarity mask, so most of the map is plain-and-hill and thousand-tile towers arrive every few thousand tiles. Materials layer sand over dirt over stone, thinning out with elevation and slope (spire flanks are bare rock), with dirt/sand pockets through the deep stone from `ValueNoise2D`. An optional boundary (`WorldGen.BoundaryHalfWidth` > 0, `BoundaryHeadroom`) emits `Hardened` beyond ±N tiles from well above the tallest hill down, closing the world into an arena — used by `Levels/garden.json`.

Two invariants make this safe under rollback. **Generation is pure** — a chunk depends only on its position and the immutable config, so when a restore drops streamed chunks the replay regenerates them identically. And **height is a function of x alone**, so there are no overhangs and neighbouring chunks agree at their seam without either one consulting the other. The generated cells are written outside the terrain journal (256 inverse-deltas per chunk would swamp the log; the journaled chunk *creation* already undoes them wholesale), which is why `ChunkMap.EnsureChunk`/`DropChunk` fold the chunk's `TerrainHash` contribution in and out by hand. Gates: `MTile.Tests/Sim/InfiniteTerrainTests.cs`.

## Character ([Character/](Character/))

Grouped into five subdirectories. **The namespace is still flat `MTile`** for every file — the
directories are organizational only, so moving a file between them needs no `using` and no
namespace edit, and both compile globs (`MTile.Core`, and `MTile.Web`'s `..\**\*.cs`) are recursive.

| Dir | What lives there |
|---|---|
| `Character/` (root) | [`PlayerCharacter`](Character/PlayerCharacter.cs) — the hub owning both FSMs — and `SimFrames` (seconds→frames, used by both). |
| [`Input/`](Character/Input/) | Raw hardware → intent: `Controller` (+`PlayerInput`), `InputParser`, `IntentBuffer`, `InputIntent`, `SmoothPen`. |
| [`Movement/`](Character/Movement/) | The movement FSM (`Movement`, the six `*States.cs` families, `MovementPriorities`) plus its plumbing (`MovementConfig`, `MovementVars`, `MovementModifiers`, `MovementCapability`, `AirControl`, `JumpServo`). |
| [`Action/`](Character/Action/) | The action/combat FSM: `ActionStates` (+`ActionVars`), `CombatState`, `ConditionState`, `PlayerAbilityState`, `BuildMeters`, `IHittable`. |
| [`Corrector/`](Character/Corrector/) | The ballistic corrector stack — `AmbientCorrector`, `CorrectionSolver`, `BallisticPredictor`, the `Corrector*` support types, the path tracker (`PathTracker` + its policies `GripPathPolicy` / `SlidePathPolicy`), and the geometry/path helpers (`CObstacle`, `CorridorProbe`, `ClearanceConstraints`, `ReferencePath` — clip retargeting + `ReferenceClipRegistry`, `HermiteClip`). `GuidedPath` is unreferenced and `LatticePlanner` is a prototype used only by Game1's freeze-frame view; the live planner is `LatticePathPlanner`. See [Character/Corrector/MAP.md](Character/Corrector/MAP.md). |
| [`Sensing/`](Character/Sensing/) | `EnvironmentContext` and the five terrain checkers it caches (`Ground`/`Ceiling`/`Wall`/`ExposedUpperCorner`/`ExposedLowerCorner`). |

### `PlayerCharacter` ([Character/PlayerCharacter.cs](Character/PlayerCharacter.cs))
Owns two parallel FSMs (movement + action), the ability state, intent buffer, and input parser. Body is a half-width hexagon: `Radius = 12f`, `BodyWidthScale = 0.5f` (both carry do-not-change notes — they are load-bearing for every tuned constant in the corrector and impact stacks).

**The combat model is direct HP damage** (changed 2026-08-30; it was Smash-style escalation before, see below). `OnHit` runs, in order: tech i-frames → Guard (`CombatState.ResolveGuard`: a hit inside the 7f perfect window is a parry that arms the counter and puts 45f of end-lag on the attacker, combo steps included (`CombatState.ParriedRecoverySeconds`); outside it a HELD guard blocks pokes and mids (body damage ≤ 0.5), plus any hit declaring `Hitbox.GuardHolds` (Slash 3, thrown clods of any size), for 15% chip and no hitstun, while other heavies leak through and break it and grabs bypass it — rock-paper-scissors against slash spam, 2026-11-05) → grab-struggle (`GrabStrengthDamage` erodes the grabber's hold instead of dealing anything) → otherwise `Health -= hit.BodyDamage * guard.DamageScale` and flat knockback via `HitResolver.Resolve`. **There is no regen; the only heal is [`AbsorbAction`](Character/Action/AbsorbAction.cs)** (2026-12-22, draft): hurt, crouched on the Down key and doing nothing else but shielding, blocks are claimed nearest first until they add up to a full heal, then all break at once and pay `MovementConfig.AbsorbHeal`. If the blocks in reach run out first, the wind-up still runs its course and pays in proportion. How much a block is worth comes from its `PeelWeight`; light and own fresh blocks are worth less but go in faster. The heal is player state (`PlayerAbilityState.Absorb`, advanced by `AbsorbAction.Tick`), so it runs under `AbsorbAction` (the pose) and `GuardAction` alike. Any HP lost starts it over, which is why a perfect parry keeps it and a held block's chip does not; hitstun, a grab, moving or any button but Shift ends it with nothing paid and nothing broken. One gulp per Down press. [`Drawing/AbsorbRenderer.cs`](Drawing/AbsorbRenderer.cs) draws it. `PendingHealth` is the display value. Health can jump up without a respawn (use `Combat.DamageTaken` falling to detect one). **Three disadvantage flags** (2026-11-05, `CombatState`): **hitstun** on every hit (authored per move via `Hitbox.HitstunSecondsOverride`, else from the victim's dv; the 2nd and 3rd consecutive hits keep their full window so S1→S2→S3 is a true combo, the 4th on is halved — hazard ticks and crushes never get the allowance), **launched** (`Combat.Launched`: flying from a `LaunchDecay` hit or a throw; drives `TumbleState` while hitstun lasts, blocks a grab from latching via `Hurtbox.Helpless`, cleared on landing or tech, blocks nothing by itself), and **stun** (declared by the hitbox, `Hitbox.StunSeconds` — GuardRetaliate, the AirHammer sweet spot, a throw (0.25 s), a wall slam or moving-terrain crush; never inferred from dv for player attacks; first-wins, then a 0.5 s immunity). Un-audited creature/projectile Impulse hits keep the old line (`CreatureStunDv` 210 px/s). **Superarmor reads dv**; the stab's armor is grounded-only. **Hitstop is frame-neutral**: `ApplyHitstop` pushes the frozen player's hitstun/stun expiry and `ConditionState` stamps out by the frames it adds, so a freeze changes nothing about who is actionable first. **Hitstop reads `HitResolver.ImpactStrength`** — the delivered impulse ÷ the player's mass, computed identically by victim and `CombatSystem`. `MaxHealth` is 4; body damage is tiered (`SlashLikeAction.BodyDamageScale`, body only — tile dig is unchanged): pokes 0.20–0.30 (S1, S2, DashSlash), mids 0.35–0.50 (air slashes, crouch, pulse), finishers 0.60 (S3, counter), heavies 0.6–1.3 plus sweet spots (kick 1.2, hammer 1.6, back-swipe ~1.05, up-swipe 0.85 flat, stab 1.3 base with dive×charge capped at 2.5× and a perfect release 1.3× on top); a creature's melee swing 1.0. Slashes stamp a shorter tail on a connect (`FrameData.*.HitEndLag`) than on a whiff; the heavies (stab, kick, hammer, pulse) are safe on hit through their hitstun overrides and launch past slash reach, while the slash string's finisher is a few frames minus but launches its victim out of reach (`FrameData`, todo.txt items F–J). Hitstun does not block the jump (only stun and a grab do; a launched victim rides `TumbleState` for its hitstun), and a jump keeps the lateral speed it took off with — `MaxAirSpeed` (0.9× walk) caps only what air control can add. `Combat.DamageTaken` is a monotonic tally of HP lost this life (nothing in the sim branches on it — it exists because `Health` regenerates and so cannot answer "was this player hurt").

`Hitbox.Damage` is what a hit carves out of a **tile**; `Hitbox.BodyDamage` is what it takes off a **body**, and it defaults to `Damage`. Only the attacks whose tile number is pinned from below by a material's MaxHP set them apart — Zeus's bolt/sweep/column and the rail bolt all have to carve at 2.1–3.6 to clear a stone cell, which is most of a player's health bar.

**Crush** is the second HP channel, not the only one any more: `PhysicsBody.LastCrushImpulse` above `CrushImpulseThreshold` (400) converts the excess into HP loss + a short hitstun, so a hard fall or a slam into a wall still bills you. A crush **stuns** (0.33 s) only when it is terrain attacking you or a slam you were sent into: the body was launched / in combat hitstun, or the surface was moving (`PhysicsBody.LastCrushMovingSurface`, a wave pin, a sprout crush), above `CrushStunImpulse` 200 — a plain landing never stuns. A launched body can **wall tech** (`TumbleState`, buffered jump with solid within 60 px along its flight). HP trickles back at 0.15/s once you have been clear of damage (any source) for 3s. Post-hit invulnerability was **removed** (it made combos impossible) — only spawn protection and tech i-frames remain.

*What escalation was, and why it went:* a direct hit chipped no HP at all — it raised a monotonic `DamagePercent`, the percent multiplied incoming knockback (2.5× at 100%), and HP only came off when the resulting launch slammed you into terrain. Two things went wrong in play: knockback everywhere ended up enormous, and damage became indirect enough that a clean hit read as nothing happening. Removing it took the knockback multiplier with it; the authored strike speeds then came down ~40% on top of that (`StunImpulseThreshold` and `HitstunSecondsPerImpulse` were rescaled to match, so the same moves stun and the disadvantage windows are unchanged), with `StabAction` deliberately left alone so it reads as the kit's one launcher.

Each `Update`:
1. `_frame++`; tick invuln; apply crush damage.
2. Interpret this player's own block-picker (1-4, 5 = Spike) input → `_activeBlockType`.
3. Tick `ConditionState` (combo windows) + `CombatState` (hitstun/stun) flags.
4. `InputParser.Detect` enqueues gesture intents.
5. Build a fresh `EnvironmentContext` (input + buffers + chunks + spawner + HitIds + condition/combat + frame + dt + `Modifiers = Identity`).
6. Movement FSM: if current state's `CheckConditions` fails → exit + fall back to Falling. Then scan registry for the highest-`PassivePriority` candidate passing `CheckPreConditions` (first registered wins a tie); transition only if its Passive is strictly greater than the current state's `ActivePriority`. Two further gates apply: a candidate's `RequiredCapabilities` must not intersect `CombatState.BlockedCapabilities`, and last frame's state holds a one-frame veto via `owner.Suppresses(state, ctx)`.
7. **Action FSM selection runs *before* `MovementState.Update`** so the newly-selected action's `ApplyMovementModifiers` is in effect when movement reads physics knobs.
8. `MovementState.Update` writes `Body.AppliedForce`; `ActionState.ApplyActionForces` augments it; gravity-scale modifier applied as counter-force.
9. `ActionState.Update` does its FSM work (publishing hitboxes, advancing timers).

**Per-activation FSM state is plain data.** The FSM state/action instances are flyweights (one per registry entry, shared across activations); all mutable per-activation fields live in the [`MovementVars`](Character/Movement/MovementVars.cs)/[`ActionVars`](Character/Action/ActionVars.cs) value structs on the player, passed `ref` into lifecycle methods (`Enter`/`Update`/`Exit`/`CheckConditions`) and `in` into the read-only hooks. This is the snapshot unit — a struct copy. The eruption rework removed the last reference-typed action buffer, so there is no longer any per-action deep-copy special case. `BlockGrabAction` keeps only an `EntityId` in `ActionVars`: its peel group lives on a [`PullPointEntity`](Entities/PullPointEntity.cs) as a sparse `[InlineArray(25)]` `PeelGroupComp` value component (only point entities carry one), marshalled in the entity's `CaptureState`/`RestoreState` overrides — the pattern for anything that must outlive a button release (see `Plans/BLOCK_THROW_PLAN.md` §4.3). `PlayerAbilityState` holds the rest: `Facing`, `HasDoubleJumped`, ledge-grab flags, the [`BuildMeters`](Character/Action/BuildMeters.cs), and the nested `Condition`/`Combat` states.

### Movement FSM ([Character/Movement/Movement.cs](Character/Movement/Movement.cs))

`MovementStates.cs` no longer exists — the states are split by family across [LocomotionStates.cs](Character/Movement/LocomotionStates.cs), [JumpStates.cs](Character/Movement/JumpStates.cs), [WallStates.cs](Character/Movement/WallStates.cs), [LedgeStates.cs](Character/Movement/LedgeStates.cs), [ClimbStates.cs](Character/Movement/ClimbStates.cs), and [ReactionStates.cs](Character/Movement/ReactionStates.cs). **All arbitration numbers live in [MovementPriorities.cs](Character/Movement/MovementPriorities.cs), which is the single source of truth** — prefer it over the band summaries in this doc.

> **The corrector era** (Plans/LATTICE_PATH_PLANNER.md; history in
> Plans/BALLISTIC_CORRECTOR_PLAN.md + Plans/CORRECTOR_CONSOLIDATION_PLAN.md):
> free-state locomotion is solver-driven — "the solver IS the locomotion
> controller". The FOLD states (Standing/Falling/Crouched, and the jumps via
> their own profiles) attach **no** ground constraint and no spring; they
> apply only a baseline (`StandingState.FoldBaseline`: gravity hold +
> station friction; air control in flight) and hand `ApplyAmbient` a
> `FoldProfile` (hover offset, speed, rise cost, rising, legs). There is ONE
> fold engine: `LatticePathPlanner` (a spatial DP over a lattice around the
> body) gives the path's shape, and `LatticeTracker` — a 5-tick channel QP on
> `PathTracker` + `CorrectionSolver` — picks this tick's forces: hard band
> rows around the path, a soft progress row, speed rows, and clearance rows
> against exact per-tile C-space geometry (`CObstacle`,
> `ClearanceConstraintBuilder`), solved over the channel stack
> (`CorrectorChannels.BuildFold`: LegServo/Drive/Redirect/Tuck/ContactPush,
> with `LatticeTracker` rewriting the forward slot's axis, cap, lever and weight — masks come only from `BuildFold`). Hover, walking, landing catch,
> 1-high climbs and ducks are solver output. A state that passes
> `FoldProfile.None` owns its own forces and gets nothing from the ambient
> layer. The `qp`, `ref` and `lm` fold engines, `AmbientPolicy` and the
> `FoldEngine` knob were removed 2026-11-09; `BallisticPredictor` and
> `ManeuverCorrector` remain only as the climb family's trigger probe
> (`BuildManeuver`). Known disagreements between what a state assumes and
> what the channels do, and the planned environment → resources → states
> refactor: Plans/MOVEMENT_RESOURCE_MODEL.md.
>
> **Path tracking** (Plans/PATH_TRACKER_UNIFICATION_PLAN.md, 2026-10-16):
> `PathTracker` is the lattice tracker's bead / band / progress solve made
> reusable behind `IPathTrackPolicy` — `LatticeTracker` runs on it, and the
> authored moves follow their `ReferenceClips/` clips as geometric paths
> through it (`BuildClipPolyline` + `FollowPolyline`; no clock — the pace is
> the channels' fade speed, so arriving momentum carries). Each move brings
> only its physical actuators: `LedgePull` and the climb family
> (`Parkour`/`Mantle`/`ArcJump`, whose trigger still runs the old
> `ManeuverCorrector` probe) use the grip (`BuildGrip`: lift / pull / hold /
> brace on the corner); `Dropdown` the feet (`BuildSlide`). The ground and
> running jumps are the jump channel (Plans/MOVEMENT_RESOURCE_MODEL.md §11:
> a solver push created by the press, live while held); the double and wall
> jumps stay velocity writes with the tracker riding a jump profile; the
> covered and ledge jumps run with no fold profile. Channel masks are the resource layer's (`MovementResource`:
> probes on `EnvironmentContext` ∧ the state's `Uses`).
> `TerrainCarried` runs with the corrector off.

**Fold states**: `FallingState` (0/0, fallback), `StandingState` (10/10), `CrouchedState` (15/15) — support/locomotion via the ambient fold (above). **Wall**: `WallSlidingState(dir)` (owned contacts; rides `FoldProfile.Fall`).
**Stun**: `StunnedState` (25/25) — heavy-hit lockout; muted air control while `Combat.StunActive`. Preempts free air but not active jumps. `TumbleState` (**51 active / 26 passive**) — airborne while stunned, or launched and still in hitstun (`TumbleState.Tumbling`); a launch past its hitstun gives air control and jump back mid-flight: its high Active keeps it in the launch band so nothing steals the body mid-launch, while its low Passive lets a player hit mid-jump finish the arc first.
**Launch states**: `JumpingState`, `RunningJumpState`, `DoubleJumpingState`, `WallJumpingState(dir)`, `CoveredJumpState` (under low overhangs) — set vY once, hold while button held. Actives 50–60, but **passives are only 30–48** (they're trigger-driven, not assertive).
**Guided traversals**: the corrector climb family above at **29/29** — trigger-by-feasibility, a maneuver fires iff its corrected arc provably delivers. 29 deliberately sits *below* every launch's passive (Jump 30 … CoveredJump 48) so a player's own jump input always wins the same-frame race at a lip, while still outbidding every free state and the stun band. (The old 46/46 was a genuine bug: preemption compares candidate Passive to current Active, so climbs were in fact unbeatable.) Holds are 42–44 (`LedgeGrabState`/`LedgePullState`, wall corners via `FloatingSurfaceDistance` + ability flags), `LedgeJumpState` is 55/44, and `DropdownState` (Down+platform-drop) sits at 20/20 in the free band.

`MovementState` lifecycle methods take `ref MovementVars`; `ResetTransient()` re-takes the state's soft contact from the restored body by Owner tag (contacts are snapshotted with the body). Cross-frame corrector state lives in `MovementVars` — snapshot-covered; the Δu anchors there are written but no longer read (`PathTracker` zeroes `PrevApplied`/`DeltaWeight`).

### Action FSM ([Character/Action/ActionStates.cs](Character/Action/ActionStates.cs))

Same FSM shape, separate registry/history, lifecycle takes `ref ActionVars`. Each action overrides `ApplyMovementModifiers(ref MovementModifiers, in ActionVars)` (declarative multiplicative scalars) and `ApplyActionForces(ctx, in ActionVars)` (direct `AppliedForce` writes). Registered actions (Active/Passive priority):

- `NullAction` (0/0) fallback; `RecoveryAction` (Active 10, Passive set per frame from its bid) post-attack lockout gating combos. There is no `ReadyAction`. The full per-class index with priorities is [Character/Action/MAP.md](Character/Action/MAP.md).
- **Slashes** — `SlashLikeAction` base parametrizes arc shape + damage window. `GroundSlash1/2/3` (combo via `Slash2Ready`/`Slash3Ready`), `CrouchSlash` (Down held), `AirSlash1/2`, `AirTurnSlash` (air backward-click turnaround), `GuardRetaliateAction` (counter after a charged parry).
- `StabAction` (30/30) — long thrust with air-stab dive boost; `AirWhipKick` (air backward-swipe: flips facing, thin fast long kick, ±25° aim). The same swipe is routed by direction (`Character/Action/SwipeActions.cs`, 2026-12-20): within 30° of straight up → `UpSwipeAction` (30/37, ground or air; replaced the upward stab: two-fist up-snap, one wide box over the head, upward launch, grounded armor like the stab); grounded and behind `Facing` → `BackSwipeAction` (30/36: flips facing and holds it via `ActionState.LocksFacing`, slash-range box with a harder sweet spot hugging the body); air down → `AirHammerAction`.
- `PulseAction` (30/30) — Circle gesture; 12-segment expanding knockback ring that carries the caster's momentum.
- **Guard** — `GuardAction` (35/40, Shift held + no L/R) sets `GuardActive`; a weak in-cone hit parries to zero and arms `GuardCharged`, enabling `GuardRetaliateAction`.
- **Grab / throw** — `GrabAction` (48/48) publishes a hold force field; `GrabbedSlash` (30/36) is the victim's exempt struggle attack, which erodes `GrabStrength` rather than dealing knockback. Throws stun the victim into Tumble. While someone is held the holder is rooted (`CombatState.HoldingVictim` blocks jump and dash, the walk and air caps go to 0, `LocksFacingNow` keeps the facing) and the victim is kept in front; `GrabAction.ThrowVelocity` caps a throw from `PlayerGrabMaxSpeed` down to `PlayerGrabBackThrowSpeed` the further backward it goes.
- **Ranged** — the player's `EnergyBallAction`, `BeamAction` and `GrenadeAction` are removed. `LobbedAreaAction` still exists as a class but is **not in the player's action registry** (a few bot files name it); it still needs its clip because `ClipBindingTests` enumerates every concrete `ActionState`.
- **Terrain building** — see the section below. `BlockPaintAction` (8/10, plain RMB), `BlockPlaceAction` (8/10, Shift+RMB), `BlockGrabAction` (46/46, Shift+LMB into solid). `GrabAction` moved to 48/48 so grabbing a *player* outranks grabbing *terrain*.

### Combat condition state
[`ConditionState`](Character/Action/ConditionState.cs) — *offensive* combo/recovery flags, each with an expire frame; `Tick` closes windows.
[`CombatState`](Character/Action/CombatState.cs) — *defensive*: `Hitstun` (with diminishing extensions so stun-locks can't grow unbounded; it blocks WallCling and LedgeGrab but **not** Jump or Dash), `Stun` (declared per hitbox via `StunSeconds`, never inferred from knockback; stun or a grab also blocks Jump), `Launched`, and Guard (`ResolveGuard`). `BlockedCapabilities` is the movement gate; `BlocksAttack` is grabbed-only.

### Terrain building — paint, place, burst, peel

**This replaced the old two-phase Block Eruption model.** `EruptionPlanner.cs` and `MassBallPlanner.cs` are **deleted**, along with `BlockReadyAction`/`BlockEruptionAction`, the per-player `EruptionMode`, and the `P` planner toggle. Building is now a continuous *mass economy* rather than a one-shot plan.

- **The mass field** ([World/TileMassField.cs](World/TileMassField.cs), reachable as `ChunkMap.Mass`) — a sparse per-cell "build mass" table with an N/E/S/W spill cascade (threshold 1, spill share 0.25, max depth 8, exponential decay with prune). A cell that is empty *and* supported commits a sprout via `TryRequestTile`; a cell that is occupied or unsupported **forwards** its unit to neighbours instead. That forwarding is the deliberate change from the old planner: mass flows until it finds somewhere legal to land. It **is** snapshotted (`ChunkMap.CaptureTerrain`/`RestoreTerrain`).
- **The economy** ([Character/Action/BuildMeters.cs](Character/Action/BuildMeters.cs), on `PlayerAbilityState.Meters`, stepped once per frame after the action runs) — three pools: `Build` (reservoir 200, regen 24/s), `BuildMove` (working pool 48, refills from Build at 12/s), and `EruptMove` (charge, max 240, bought from Build at 2:1). Charging ramps to max over 2s, plateaus 0.25s, then overheld charge decays at 60/s while Build bleeds. Per-tile cost comes from `MaterialStrengths.BuildCostFor` — Stone 4.0, Dirt 1.0, Sand 0.5, Foam 0.25 (a 16× spread, vs only 4× on MaxHP). Snapshot-safe via `Clone`/`CopyFrom`.
- **Paint** (`BlockPaintAction`, plain RMB) — spends proportionally and deposits into the mass field. **Eruption is now a release-time upgrade of the paint stroke**, not a separate action: holding charges `EruptMove`, and release spawns a [`MassBall`](Entities/MassBall.cs) — a gravity-free, tile-ignoring projectile that leaks mass into the field as it flies.
- **Place** (`BlockPlaceAction`, Shift+RMB) — all-or-nothing single block. On the **seed bar** (`F`) plain RMB lands here too in *seed mode*: a crouched `PlantTuning.SeedChannelFrames` (0.6 s) channel — the right-click crouches the player itself — one `SeedPlanting.TryPlant` at completion (see [Plants](#plants-entitiesplants)). Seeds pay from the same `BuildMeters` working pool as blocks.
- **Peel + throw** (`BlockGrabAction`, Shift+LMB with the cursor in solid, 6-tile reach) — the block-peel tether. The action is thin: on the press it spawns a [`PullPointEntity`](Entities/PullPointEntity.cs) and *drives* it while LMB is held (cursor → `TargetPos`, body → `OwnerPos`), then *hands it off* on release at the cursor's swipe velocity (an EMA in `ActionVars`) and exits that frame. The point owns the mechanics: a Gaussian kernel around the target admits cells into a group; a spring from target to group centre-of-mass pulls with `force = coeff · (dist/TileSize)^power`; force is divided among tether shares, wearing down per-member glue derived from material weight × outward solid edges. The force is capped at `PeelSpringMax` (a harder yank is just the hardest pull; nothing cancels the attempt); enough force breaks the group out into a `LobbedAreaProjectile` in its **Tracking** phase — a body of its own (tiles on, gravity off, no hurtbox) following the point with a velocity-matching `SmoothPen` tracker, resting near the hand (orbit at `GrabHandDistance` + tanh lean) and bleeding its budget over `GrabDissipateSeconds`. After hand-off the point flies straight (no drag) and finishes any live contest; the ball converges to the point's velocity and detaches into the ordinary lob — so a still release drops the clod and a swipe throws it at swipe speed, whether the blocks were in hand or still in the ground when the button came up. Point↔ball are linked by `EntityId`, resolved through `IEntitySpawner.Resolve`. A clod leaving the hand tells its thrower (`PlayerCharacter.OnClodThrown`), who can't start another block grab for `GrabRepeatSeconds` unless that clod lands a hit (`ConditionState.BlockGrabReadyFrame`; a guarded clod doesn't count). A `GrabAction` with nobody to catch hands its press over when the cursor is swept onto a block. Gated by `MovementConfig.BlockPeelEnabled` (default true; off = legacy drag-rip, also routed through the point). Design + critique: `Plans/BLOCK_THROW_PLAN.md`.

Sprout topology changed to match: parent/child edges are **gone** from [`TileSproutGraph`](World/TileSproutGraph.cs)/`TileSproutNode`, replaced by a `SproutFaces` bitflag — a growing sprout emits one volume per supporting face, with geometry derived rather than stored. `TickSprouts` now runs two passes (commit the whole ring, then promote ghosts) so builds expand as a symmetric shell.

### Input parsing
- [`Controller`](Character/Input/Controller.cs) — 32-frame ring buffer of `PlayerInput` (Left/Right/Up/Down/Space/Shift/F (seed-bar swap)/Num1-5/P/LeftClick/RightClick/MousePosition/MouseWorldPosition). `Poll(mouseWorldPos)` builds one from hardware; `InjectInput` feeds a supplied one (sim/tests). `Capture`/`Restore` for snapshots.
- [`InputParser`](Character/Input/InputParser.cs) — edge-triggered gesture detection: `Click`, `Stab`, `Circle`, `PressEdge`. Snapshot-able (`InputParserState`).
- [`IntentBuffer`](Character/Input/IntentBuffer.cs) — short queue of `ActionIntent`; Peek + explicit Consume, pruned by age.
- [`InputIntent`](Character/Input/InputIntent.cs) — lightweight per-frame intent struct (HeldHorizontal, JumpJustPressed, …) for movement-side use.
- [`SmoothPen`](Character/Input/SmoothPen.cs) — spring-pulled cursor smoother for build-stroke path sampling.

### Surface checkers
[`GroundChecker`](Character/Sensing/GroundChecker.cs), `CeilingChecker`, `WallChecker`, `ExposedUpperCornerChecker`, `ExposedLowerCornerChecker` — build strip regions via `body.Bounds.StripXxx(thickness)`, call `WorldQuery.SolidShapesInRect`. `EnvironmentContext` caches results within a frame.

### Config
[`MovementConfig`](Character/Movement/MovementConfig.cs) hot-reloaded from `configs/movement_config.json` (desktop only, gated by `GameConfig.HotReloadMovementConfig`). Walk/jump speeds, accelerations, frictions, spring constants, sprout lifetime.

## Combat ([World/HitboxWorld.cs](World/HitboxWorld.cs), [HurtboxWorld.cs](World/HurtboxWorld.cs), [CombatSystem.cs](World/CombatSystem.cs), [Hitbox.cs](World/Hitbox.cs), [Hurtbox.cs](World/Hurtbox.cs))

Hitbox-vs-hurtbox model. Per frame: both registries cleared → `IHittable.PublishHurtboxes` populates defensive boxes → action FSM + entity AI publish offensive hitboxes → `CombatSystem.Apply` walks every hitbox × hurtbox; on AABB overlap + faction mismatch + (optional polygon-vs-AABB SAT refinement), dispatches `IHittable.OnHit`. Deduped per `(HitId, Target)` across the broadcast window so a multi-frame slash hits an entity once. The same hitbox also damages tiles via `chunks.DamageCell` — cumulatively, no dedup, so a multi-frame slash progressively chips a tile.

**Clank** runs first (`ResolveClanks`): two opposing melee hitboxes (`Hitbox.Clank` = `Blade`/`Blunt`; projectiles, fields, Burst, body contact and the struggle slash are `None`) that overlap, with the contact point in sight of both origins, compare `BodyDamage` — within 20% both are cancelled, otherwise only the weaker. A cancelled HitId gets a `ClankedMark` pseudo-target in its dedupe set, so it lands on no entity for the rest of its broadcast (tiles still take damage) and snapshots for free; its attacker gets what a parried one gets (recoil + hitstop off its authored impulse). `OnClank` → `PresentationKind.Clank` → sparks + `ClankMetal`/`ClankBlast` (fallback clips: parry ping / charged-block boom).

`CombatSystem` is **instance-owned by `Simulation`** (the dedupe table is cross-frame sim state); `CaptureDedupe`/`RestoreDedupe` snapshot it by `HittableId`. `HitTargets.{All, TilesOnly, EntitiesOnly}` filters dispatch.

It also carries two **1-frame inboxes**, both snapshotted alongside the dedupe table:
- `_recoilByHitId` (`PeekRecoil`) — Newton's-third-law back-impulse, so a stab that pogoes off a target recoils the attacker.
- `_entityHitsByHitId` (`PeekHits`) — hit-confirm gating (actions can branch on whether they actually connected).

**Force fields** ([World/ForceField.cs](World/ForceField.cs) + `ForceFieldWorld`) are a third frame-scoped registry — hold/push/grab/throw. Cleared every `Step`, resolved by `ForceFieldSystem.Apply` before physics, and **never snapshotted** (nothing survives the frame).

## Entities ([Entities/](Entities/))

[`Entity`](Entities/Entity.cs) — `IHittable` non-player wrapper around a `PhysicsBody`. Fields: `Health, MaxHealth, Mass, GravityScale, Rooted, Color, Faction, Sprite, Id`. `PreStep(gravity)` cancels/amplifies gravity by `(GravityScale - 1)` — or, for a `Rooted` body, zeroes velocity and cancels gravity outright and takes the depenetration solver out of the loop via `IgnoreTiles`, so the body never moves and needs nothing on the snapshot. `OnHit` applies damage + knockback `impulse / Mass`. `Update(dt, player, hitboxes, spawner)` is the AI hook (no-op for passive props). Snapshot via `CaptureState`/`RestoreState` into the `EntityData` value component + virtual `WriteState`/`ReadState`; `Kind` (`EntityKind`) tags the concrete type so `EntityFactory.Rehydrate` can reconstruct a despawned entity on restore.

`IEntitySpawner` (implemented by `Simulation`) lets AI spawn children mid-update and shares the `HitIdAllocator`.

`Entities/` is laid out by role: the base `Entity`/`EntityKind`/`EntityFactory` sit at its root,
`Entities/Enemies/` holds the reusable enemy machinery (host, states, brains, blueprints) plus the
stateless helpers `SurfaceProbe` (terrain anchoring) and `EnemyAim` (aiming + line of sight);
enemy states declare their wind-up tells via `EnemyState<TVars>.Telegraph` into the frame's
`TelegraphList` (see [Drawing](#drawing-drawing)). `Entities/Enemies/Types/` holds the concrete enemies, and
`Entities/Projectiles/` holds the projectile family. Namespaces are flat (`MTile`), so the folders
are organisational only — moving a file between them needs no other change.

**The enemy layer is now data-driven.** [`EnemyEntity`](Entities/Enemies/EnemyEntity.cs) runs the same two-FSM shape as the player (movement + action, priority selection) over [`EnemyMovementStates`](Entities/Enemies/EnemyMovementStates.cs)/[`EnemyActions`](Entities/Enemies/EnemyActions.cs), driven by a stateless swappable [`EnemyController`](Entities/Enemies/EnemyController.cs) brain that emits an `EnemyInput`. A new enemy is an [`EnemyBlueprint`](Entities/Enemies/EnemyBlueprint.cs) + an `EntityKind` registration — **no subclass required**. `BruteEnemy` is kept as the hand-written reference implementation; `StalkerEnemy`/`TurretEnemy` predate the framework and remain as-is.

- [`EntityFactory`](Entities/EntityFactory.cs) — `Balloon` (floating passive target), `Ball` (gravity "crasher" that chips terrain on hard impact), `FloatingBall` (weightless crasher / combat ammo), `PracticeBall`, `SpringDummy` (free-practice bag on a stiff spring post: wobbles back after every hit, shows damage in stages, breaks at zero and regenerates — [SpringDummy.cs](Entities/SpringDummy.cs)), plus `Stalker`/`Turret`/blueprint enemies.
- [`StalkerEnemy`](Entities/Enemies/Types/StalkerEnemy.cs) — ground chaser: Chase → Telegraph (visible wind-up) → Lunge (forward hitbox) → Recover, with a Stagger state on hit so knockback isn't clobbered by the AI.
- [`HandBossEnemy`](Entities/Enemies/Types/HandBossEnemy.cs) — "The Hand" (stage `hand`): a static hand silhouette with extreme block placing — undulating arcs of boss stone/dirt that stop at your tiles like an avalanche, telegraphed blasts on your position, a downward spike from the ceiling, floor+ceiling crushing foam waves with a marked safe column, and a pulse that shoves bombs/entities away. Boss-laid tiles are `SproutSource.Boss` and decay after `ChunkMap.BossTileLifetime`. Gesture id/phase only on the sim side; `Drawing/HandBossFigure.cs` builds the triangle silhouette, drawn with `DrawContext.FillTriangle`.
- [`TurretEnemy`](Entities/Enemies/Types/TurretEnemy.cs) — stationary: Idle → Charging (aim locks, dodgeable line of fire) → fires a `BulletProjectile` at the player's current position → Cooldown; Stagger on hit.
- [`MassBall`](Entities/MassBall.cs) — the eruption payload. A `Projectile` with `IgnoreTiles`, zero gravity and light drag, leaking build mass into `ChunkMap.Mass` every frame. Spawned only from `BlockPaintAction.Exit`.
- [`Projectile`](Entities/Projectiles/Projectile.cs) base + concrete `BulletProjectile`, `EnergyBallProjectile`, `StickyGrenadeProjectile`, `LobbedAreaProjectile` — travel + publish hitboxes; lifetime/fuse handled by the base. `LobbedAreaProjectile` captures eruption mode + block type at launch and runs a planner on detonation.

## Plants ([Entities/Plants/](Entities/Plants/), [Plans/PLANT_SEEDS_PLAN.md](Plans/PLANT_SEEDS_PLAN.md))

Owned, growable threats that make terrain matter in a duel: a plant is rooted in a tile, takes time to grow, and is answered by digging, walling, burying and throwing. Built on branch `plants` (2026-11-19); the plan is the design record, this section is what the code does.

- **Seed bar.** `F` flips the number row between the block bar and the seed bar (`PlayerCharacter._seedBarActive`, `_selectedSeed`; snapshotted in `PlayerData`). On the seed bar `Num1..Num5` = `SeedKind` Spitter, Snapper, Thorns, SiegePod, BlockEater; the block selection is remembered across swaps. `Drawing/HudRenderer.DrawSeedPickerHud` draws the active bar; `Drawing/Plants/PlantGhost` (called from `Game1`) draws the cursor ghost, tinted by the sim's own `PlantRules.Evaluate` (the same legal-from-a-crouch answer as the gate; red in the air), and only when the cursor is within `PlantGhost.GroundProximityTiles` of a solid cell (a live channel's ghost always shows).
- **One entry point.** Every planting, a player's or a bot's, goes through `SeedPlanting.TryPlant(PlantRequest, BuildMeters, ChunkMap, IEntitySpawner)`: `PlantRules.Evaluate` (reach, root, occupancy, cap, cost → `PlantVerdict`), then one `case` per seed, then the shared spend + spawn. `BlockPlaceAction` (seed mode, `Character/Action/ActionStates.cs`) is the human caller; no new `ActionState`, so no new clip.
- **Planting is a crouched channel, one input.** An RMB press on the seed bar while on the feet latches the cursor cell twice: `PlayerCharacter` (`_seedCrouchLatched/_seedCrouchCell`, in `PlayerData`) sets `EnvironmentContext.SeedCrouch` every frame the hold lasts and the cell is legal from a crouch (`SeedPlanting.CrouchRequest` + `LegalFromCrouch`, shared with the action, ghost and bots); `CrouchedState` treats it like Down, but nothing else reads it, so dropdown / fast-fall / ledge & wall drops / tumble DI stay Down-only, and `CrouchSlash` declines a crouch held only by it. Any frame the request fails drops the latch for the hold — so after the plant (cell now occupied) the player stands. `BlockPlaceAction` arms at the same press (`ActionVars.OriginCell`, `SeedArmed`), starts counting on the first crouched frame (`SeedStarted`, `SeedChannelFrames`) and after `PlantTuning.SeedChannelFrames` (36) plants and pays, once per hold. Press-to-plant is 36 frames from standing (the crouch lands on the press frame). Leaving the crouch (stand, jump, fall, dash), a hit/stun/grab (`CombatState` flags or `LastHitFrame` after the press), releasing, a bar swap, or `PlantRules.Evaluate` failing on any frame (crouch-walked out of reach, cell filled, cap, cost) cancels with nothing spent. The siege pod's aim is cell centre → cursor at completion. `BlockPlaceAction.Telegraph` draws the filling progress ring at the site for both players.
- **Reach** (`PlantRules.InReach`): the ROOT cell (block-eater: the target block) must overlap the body box grown by `PlantTuning.PlantReachMargin` (1 tile) left/right/below, its centre not above the body top; ceiling roots are refused (`TryDirtSiteInReach`). Requests use `PlantRules.CrouchedBounds` — the box with its feet on the floor below, as a settled crouch has it — since a standing body hovers ~15 px above the floor. `PlantRequest.OwnerBounds` carries the box (default: the standing polygon at `OwnerPos`).
- **`PlantEntity` base rules** (`Entities/Plants/PlantEntity.cs`, header comment is the subclass contract). A `Rooted` entity in its own open cell against a root tile on face `PlantRoot` (Below/Left/Right/Above). Root must be **dirt** (`PlantRules.TryDirtSite`) except the block-eater. Root tile not `Solid` → the plant dies (checked in `Update`, not via `OnTileBroken`). Seedling (`SeedlingHealth` 0.5) → mature over `GrowSeconds`; maturing adds `MaxHealth − SeedlingHealth`, so damage taken growing never heals. Hurtbox carries the owner's faction/team, so the owner's own attacks pass through it. Per-player cap 3 live plants (`PlantTuning.PlantCapPerPlayer`), thorns and the siege pod counted separately. State rides `EntityData.Plant` (`PlantData`); each kind needs an `EntityKind` + `EntityFactory.Rehydrate` line.
- **Burial** (plan decision 4/11). Own cell becomes `Solid` → `Dormant`: no growth, no acting, health drains so a full pool dies in `BuryKillSeconds` (10 s); lost health never returns. Blocks can be built over a plant (it is `IgnoreTiles`). The overlay outlines a buried plant's cell with a health tick so it stays visible.
- **The five kinds.** Entities: **Spitter** (slow poke-tier shot at the nearest opposing player in range with a sightline; `EnergyBallProjectile`), **Snapper** (telegraphed heavy bite within ~2 tiles, 4 s re-arm), **Siege pod** (one alive per player; aim fixed by the cell→cursor direction at channel completion and telegraphed for its whole 20 s growth; fires once on ripening via `SiegeBlast`, then lingers 0.35 s `Spent`, unhittable). Tile state, **not entities**: **Thorns** (`World/ThornPatches.cs`: a seed spike cell rooted on dirt that spreads spike tiles under per-patch/per-team caps and reinforces the blocks under it) and **Block-eater** (`World/BlockEaterInfection.cs`: planted ON an enemy-owned block of any material, eats and spreads through enemy-owned blocks; unowned/own blocks are firebreaks). `EntityKind.PlantThorns`/`PlantBlockEater` exist but nothing spawns them.
- **`Faction.Hazard`** (`World/Hitbox.cs`). A hitbox-only faction no hurtbox carries, so the "same faction ⇒ skip" gate never fires. `SiegeBlast` (broad 55 px disc + a 2-lane, 120-tile lance carrying a per-material damage budget through `ChunkMap.DamageCell`: stone 3 cells, dirt 12, sand/foam ~unlimited, hardened none) is its only source, so the shot hurts its owner, the owner's plants and blocks; `PlantEntity.OnHit` kills any plant a Hazard hit lands on.
- **Tuning lives in** `Entities/Plants/PlantTuning.cs` (caps, costs in stone-equivalents, per-plant growth/health/range/damage), `SiegeBlast`'s constants (lance costs per material, blast), and the `const`s atop `ThornPatches` / `BlockEaterInfection`. Prices actually charged come from `PlantTuning.CostFor` (× stone's `BuildCost` in `configs/material_strengths.json`), not from the `BuildCost` constants in the two tile-state classes (those are unused).
- **Render.** Plant figures are code-built polygon sprites in `Drawing/Plants/*Figure.cs`, drawn upright in the cell frame; `PlantEntity.SyncSprite` rotates the sprite onto the root face. Thorns and the eater are tile art in `Drawing/ThornRenderer.cs` / `Drawing/BlockEaterRenderer.cs`, called from `ChunkRenderer`.
- **Stages.** `garden` (`Stage.cs`, `Levels/garden.json`): the `adventure` terrain with `BoundaryHalfWidth` 90, two spawns, versus; in the lobby. `plant_show*` (`Stages/PlantShowStage.cs`): debug rooms for visual QA, not in the lobby.
- **Bots.** `Net/Bot/Maneuvers/PlantManeuvers.cs` (`PlantSpitterManeuver`, `PlantStrikeManeuver`, `SeedBarReturnConstraint`) and `SiegeDodgeManeuver.cs`, on the Bulldog family. They only fire on dirt arenas (`garden`); the league arenas are stone.
- **Tests** are named `Plant*` / `GardenStage*` / `BotManeuverPlant*` so the `Sim.Plant` / `Tests.Plant` terms in `scripts/test-group.py` (combat, terrain, simcore groups) pick them up.

## Drawing ([Drawing/](Drawing/))

[`DrawContext`](Drawing/DrawContext.cs) wraps `SpriteBatch` + 1×1 pixel and is **the** immediate primitive API — `Line/Box/Rect/RotatedRect/Ring/Disc`; nothing else does rotated/transform math by hand (several renderers and HUDs still draw axis-aligned pixel rectangles straight through `SpriteBatch`). [`Sprite`](Drawing/Sprite.cs) is a `Pose`-based vector sprite; `AnimatedSprite` adds frame timing. [`ParticleSystem`](Drawing/ParticleSystem.cs) is a fixed-capacity pool (2048 in Game1). [`Trail`](Drawing/Trail.cs) is a fading ribbon (cursor trail + slash tip trails); it can `Draw` immediately or `Emit` into a telegraph list. [`Effects`](Drawing/Effects.cs) — preset spawners (`TileBreak`, `Puff`). **All drawing is cosmetic and downstream of the sim.**

**Sim-side code never draws.** Player actions (`ActionState.Telegraph`), enemy FSM states (`EnemyState<TVars>.Telegraph`), and entities that implement `ITelegraphSource` *declare* their world-space overlay shapes — charge dots, pulse rings, wind-up tells, the block-grab tether tint — by appending to the frame's [`TelegraphList`](Presentation/TelegraphList.cs), a graphics-free shape buffer. `Game1.Draw` clears it, collects from the players' current actions then the entities, and [`TelegraphRenderer`](Drawing/TelegraphRenderer.cs) draws it through `DrawContext` in the world pass. Emission order is draw order. Because the list has no `Microsoft.Xna.Framework.Graphics` dependency, an action's visual is unit-testable headless (`MTile.Tests/Presentation/TelegraphListTests.cs`). Adding a telegraph to a new action or enemy means overriding `Telegraph` and calling `t.Rect/Box/Line/Ray/Ring` — never reaching for a `SpriteBatch`.

The stack has grown well past that base layer:

- **Character rendering** — characters are drawn by `SpriteSkin` from the animator's pose (or the debug stick figure via `SkeletonRenderer`). `SkeletonMetaballRenderer` + `DensityField` + `PrimitiveBatch` (the segment-metaball shaders `Content/CapsuleSplat.fx`, `Content/MetaballComposite.fx`) now run only as dev previews behind the `DebugDraw*Demo` flags.
- **Sprite skin** — [`SpriteSkin`](Drawing/SpriteSkin.cs) + [`SpriteBinding`](Drawing/SpriteBinding.cs) + [`MlsDeformer`](Drawing/MlsDeformer.cs): hand-drawn multi-layer PNG artwork MLS-deformed over the rig, per-player bindings (see `SpriteBindings/`, art in `SkeletonAssets/`).
- **Glow / VFX** — `GlowRenderer`, `GlowTrailField`, `AttackGlowSystem`.
- **World & UI** — `ChunkRenderer`, `TilePalette`/`TileTextureAtlas`, `ParallaxBackground`, `HudRenderer`, `DebugOverlayRenderer`, `DevDemoRenderer`, `ScreenshotSystem`.
- **`CosmeticUpdateSystem`** — the extracted per-frame cosmetic update (sprite sync, secondary animators), keeping that logic out of `Game1`.

## Animation ([Animation/](Animation/))

Render-only, and hot-reloadable freely for that reason. The rig is a pure joint chain (`Drawing/Skeleton.cs`, rigs in `Skeletons/*.json`, clips in `SkeletonStates/<rig>/`, loaded by `SkeletonStore`).

[`CharacterAnimator`](Animation/CharacterAnimator.cs) is the hub (plus `.Diagnostics` and `.Baseline` partials; the constraints live in `SolveConstraints.cs`): it selects and blends clips (`AnimationSampler`, `AnimAdditionSampler`, `OverlayStack`, `BoneMask`, `SkeletonComposition`) and then runs a **generalized box-bounded Levenberg–Marquardt least-squares solve** ([`LeastSquaresSolver`](Animation/LeastSquaresSolver.cs)) over CoM offset and joint corrections (the clip-time variable is box-locked to zero in both solves). Constraints are a composable `ISolveConstraint` library — `PlantedContactsConstraint` (foot plants), `FixedPoint`/`ExternalPin` (e.g. climb hand grip), half-plane `NoPenetration` against `TerrainSurfaces`, and `ActionAimConstraint` (re-aims the stab overlay along the runtime input direction). `MoveDriver` sits alongside (`PoseIk` is authoring-only: Probe, Demo, `ClipSceneBake`); tuning lives in `configs/anim_solver_config.json`.

### Clip binding

Clips are selected by the JSON **`Type`** field — never the filename or `Name` (`climbhands.json` plays as the `ClimbHands` overlay). Movement goes `MovementState.AnimationTag → AnimTag → IMoveDriver → AnimClip → clip`, where tag→clip is a hardcoded table ([MoveDriver.cs:192-217](Animation/MoveDriver.cs#L192-L217)) and *not* name matching; actions bind by exact ordinal match of the ActionState **class name** to `Type`. **[Plans/ANIMATION_BINDING_MAP.md](Plans/ANIMATION_BINDING_MAP.md) is the full state→clip→arc table** — read it before renaming anything, and note that the old `Vault` naming overload was retired 2026-08-04 (there is no `VaultState`; the clip is `parkour.json`).

[`MotionProbe`](Animation/MotionProbe.cs) converts joint angles to world positions — **use it rather than eyeballing angles** when debugging clips (this is what the `anim-probe` skill and `MTile.Probe` drive).

**Clip binding is by the JSON `Type` field, not the filename** — `Type` either parses as an `AnimClip` enum member (movement clip) or matches an `ActionState` class name exactly (upper-body overlay). There is no compile-time link, so [ClipBindingTests.cs](MTile.Tests/Animation/ClipBindingTests.cs) enforces it in both directions: every `AnimClip` member needs a file **in every rig** (a missing one throws the first frame a driver selects it), every concrete `ActionState` needs a matching clip (a missing one *silently* drops the overlay; the test's `NoOverlay` set exempts a few actions), and every action-typed clip needs a class. It also enforces the pacing contract: an action must either override `AnimationProgress` or bind a looping clip. [Plans/ANIMATION_BINDING_MAP.md](Plans/ANIMATION_BINDING_MAP.md) is the authoritative map of all three namespaces.

**Action/movement progress** are two mirrored render-only channels: `ActionState.AnimationProgress` (default `-1f` = decline, requires a looping clip) and `MovementState.AnimationProgress`. Both land in `CharacterAnimSample`; the animator remaps the overlay clip onto `ActionProgress`, and `ClipTimeMode.Progress` maps onto `MovementProgress`.

> **"Vault" is retired as a name.** `VaultState` never existed — the at-speed one-block climb is `ParkourState`, and `MantleState` is its at-rest complement. Clips renamed accordingly (`vault.json` → `mantle.json`, `vaulthands.json` → `climbhands.json`), along with config keys (`VaultLiftForce` → `LipLiftForce`, `CorrectorVault*` → `CorrectorClimb*`). Sim test fixture names deliberately kept "vault".

## Recording ([Recording/](Recording/))

`GameRecorder` — in-game animation take capture and scrub (Ctrl+R record, Ctrl+P playback). `AnimTake` serializes the `CharacterAnimSample` stream to `Takes/*.take.json` for replay in the standalone viewer (`MTile.Demo -- --load`). `AnimTraceLogger` (Ctrl+L) dumps CSV traces. `InputTake` is the match replay: Game1 logs every stepped input pair from stage load, Ctrl+S writes it to `Takes/match_*.mreplay`, and `MTile.Desktop -- --replay <file>` re-simulates it (same build and configs only; the file carries the frame and checksum to check against).

## Render shell ([Game1.cs](Game1.cs))

`Initialize`: load `GameConfig`, resolve the `Stage`, load `MovementConfig` (+ desktop hot-reload watcher), construct `Simulation`, subscribe `OnPlayerRespawn`/`OnTileBroken` to cosmetic particle spawners.

`Update`: read keyboard/mouse, compute `mouseWorldPos` from the camera, `Controller.Poll` → `_sim.Step(input)` (offline with a bot: `_sim.Step(input, _botInput.Poll(...))`; with a `NetSetup`: `_session.TryStep()`). Then **cosmetic-only**: cursor trail, sync sprites to bodies + advance animations, air→ground landing puff, particles, camera tracking. None of this writes sim state.

Also in the shell: a `TimeScale` slow-mo accumulator, a freeze-frame corrector inspector driven by `Testing/freeze.json`, Ctrl+M stage save / F5 reload via `StageSaver.cs` (both disabled under a rollback session), and a worst-of-60-frames timing probe. **`Game1` is not actually thin** — ~1,660 lines, mostly render and HUD; `Plans/GAME1_REFACTOR_PLAN.md` tracks the remaining extraction.

`Draw`: backdrop → world batch: chunks (damage-darkened) → entities' sprites → player sprites → (batch split) sprite skins → debug skeleton/bodies → particles/cursor trail → **telegraph pass** (the players' `CurrentAction.Telegraph` + every `ITelegraphSource` entity into one `TelegraphList`, drawn by `TelegraphRenderer`) → debug overlays (hitboxes, hurtboxes, orientation, constraints, corrector/lattice trajectories, health bars, gated by `GameConfig` toggles) → batch `End` → dev demos → glow pass (`AttackGlowSystem`; the primary player's goes through the `GlowTrailField` render-target pipeline when that flag is on) plus sprite attachments and VFX → screen-space HUD passes → screenshot capture. The exact 15-step order with line anchors and gating flags is in [Drawing/MAP.md](Drawing/MAP.md).

## Tests ([MTile.Tests/](MTile.Tests/))

xUnit. Categories:
- `PhysicsTests`, `GroundFrictionTests`, `MovingPlatformTests`, `JumpingStateTests` — physics/movement units.
- `Sim/` — scenario-driven simulation tests with deterministic ascii-terrain + scripted input (`SimRunner`, `SimTerrain`, `InputScript`, `SimReport` CSV diffing). `SimRunner` follows `Simulation.Step`'s phase order but is a **partial** mirror: `Run` has no hurtboxes, entities or combat, and `RunMulti` (multiple players sharing terrain + combat registries) leaves out terrain streaming, stage tickers, `Impact.Tick`, respawn, spikes and crystals. For the whole loop, drive a real `Simulation`.
- `SnapshotRoundTripTests` — the rollback gate: snapshot at frame K, run to N, restore K, re-run to N, assert identical traces (incl. terrain — a ball chipping the floor and a foam build straddling the snapshot both replay bit-for-bit). Alongside it: `RollbackHarnessTests`, `InputCodecTests`, `RtcConnectionTests`, `TwoPlayerStepTests`.
- `Animation/` — ~25 files covering the solver (`AnimSolverTests`, `FixedPointSolverTests`, `NoPenetrationSolverTests`, `ParkourGripSolverTests`, `ActionAimSolverTests`), blending/overlays, rig/IK, and sprite skin. Files prefixed `Zzz` are slow soak tests, named to run last.

~470–480 cases across ~100 files. **7 are `Skip`ped, all deliberately**: 4 pending an impact-break retune (the R=12 body impact spread), 1 needing the StandServo root, 1 on the crouched reflex-vault band bug, 1 an assert-free diagnostic sweep.

See `CLAUDE.md` for build/run/test commands and the file-lock gotcha.

## Key conventions

- **Right-handed coords with Y-down** (MonoGame default). World gravity `(0, 600)` px/s² (`Simulation.Gravity`). Tile coords `gtx, gty` are integer global cell indices; cell centers are `gtx * Chunk.TileSize + Chunk.TileSize/2` (11px tiles — the codebase is parameterized on `Chunk.TileSize`, but px overrides in `configs/movement_config.json` do NOT scale with it).
- **Forces are accelerations**: `PhysicsBody` has no mass; `body.Velocity += body.AppliedForce * dt`. Mass appears only in `ImpactDamage` and `Entity`/player knockback.
- **Modifier scalars are multiplicative on baseline config**, not absolute (`m.MaxWalkSpeed *= 0.6f`).
- **Priorities form bands** — see [MovementPriorities.cs](Character/Movement/MovementPriorities.cs) for the authoritative numbers. Roughly: free/ground 0–20, stun 25, Tumble 51/26, climb family 29/29, jump passives 30–48, holds 42–44, launch actives 50–60. Preemption compares the **candidate's Passive** to the **current state's Active** — get that backwards and bands look right while behaving wrong.
- **Per-activation FSM state is plain data** in `MovementVars`/`ActionVars`; the state/action objects are stateless flyweights. This is what makes snapshot a struct copy.
- **`HitId` is monotonic per `Simulation`** via `HitIdAllocator`. CombatSystem dedupes by `(HitId, Target)` so multi-frame hitboxes land once per entity but apply cumulatively to tiles.
- **The sim is deterministic and snapshot-restorable**; render systems are strictly downstream and must never feed back. Terrain mutations funnel through `ChunkMap.WriteTile`/`GetOrCreateChunk` so the journal stays complete.
- **World reactions go through events** (`OnTileBroken`, `OnPlayerRespawn`), not polling.

## Where to start when extending

| I want to… | Look at |
|---|---|
| Add a new player ability | New `ActionState` subclass; add to `_actionRegistry` in [PlayerCharacter.cs](Character/PlayerCharacter.cs); put per-activation fields in `ActionVars`; pick priorities in the right band |
| Add a new movement state | Subclass `MovementState`, add to `_stateRegistry`, put per-activation fields in `MovementVars`, null any soft-contact cache in `ResetTransient`; **add its priorities to [MovementPriorities.cs](Character/Movement/MovementPriorities.cs)** and reason about Passive-vs-current-Active, not band membership |
| Add a new enemy | Prefer an [`EnemyBlueprint`](Entities/Enemies/EnemyBlueprint.cs) + `EntityKind` — no subclass. A hand-written subclass also needs its `SubclassEnemy` line in `EntityFactory`. Step-by-step recipes for each path: [Entities/MAP.md](Entities/MAP.md) |
| Add a new projectile | Subclass `Projectile`, add an `EntityKind` + `Rehydrate` case + `WriteState`/`ReadState`; spawn via `Stage.Populate` or `ctx.Spawner` |
| Tune how a hit *feels* | Percent contribution is the hitbox's `Damage`; knockback shape is `HitResolver` + `configs/impact_profiles.json`; HP loss is the crush path (`CrushImpulseThreshold`) |
| Author or debug an animation clip | `MTile.Probe` CLI (`list/new/addkey/ik/contact/rot/retime/…`) against `SkeletonStates/<rig>/`; read geometry with `MotionProbe`, never by eyeballing angles |
| Add a snapshotted per-entity field | Put it in the `EntityData`/`PlayerData` value component in `Sim/ECS/Components/`, not on the live object |
| Make an entity crashable | Set `body.Impact = new ImpactDamage { … }` in its factory |
| Add a new tile type | Extend `TileType`, add HP in `TileDamage.MaxHPFor`, color in `Game1.GetTileBaseColor` (+ picker key if player-selectable) |
| Add a new dynamic surface | Implement `ISolidShapeProvider`, register via `Simulation.AddPlatform`; provide `.Velocity`; drive motion from `_elapsed` for snapshot safety |
| Add a new stage | Register a `Stage` in `Stages` with a `Populate` delegate; add its `Levels/*.json` |
| Make a change snapshot-safe | Put mutable state in a value struct or a `Capture`/`Restore` pair; route terrain writes through `ChunkMap`; verify with a `SnapshotRoundTripTests` case |
| Add a feedback effect on a game event | Fire an event from the sim, subscribe in `Game1`, spawn via `Effects` (never mutate sim from the handler) |
| Tune movement | Edit `configs/movement_config.json` — hot-reload picks it up (desktop) |
| Tune plants (growth, health, cost, caps, ranges) | [PlantTuning.cs](Entities/Plants/PlantTuning.cs); the siege lance/blast in [SiegeBlast.cs](Entities/Plants/SiegeBlast.cs); thorn/eater caps and rates at the top of [ThornPatches.cs](World/ThornPatches.cs) / [BlockEaterInfection.cs](World/BlockEaterInfection.cs) |
| Add a plant | Subclass `PlantEntity` (contract in its header), add a `SeedKind`/`EntityKind`/`Rehydrate` line, a `case` in `SeedPlanting.TryPlant` + `IsImplemented`, and a figure in `Drawing/Plants/`. A tile-state plant follows `ThornPatches` (table on `ChunkMap` with `Capture`/`Restore`, checksum line) instead |
| Tune building / eruption | [BuildMeters.cs](Character/Action/BuildMeters.cs) for the economy, [TileMassField.cs](World/TileMassField.cs) for spill/decay, `BuildCost` in `configs/material_strengths.json` for per-material cost |
| Tune the block peel / throw | `Peel*` and `Grab*` knobs in `configs/movement_config.json` (hot-reload); mechanics in [PullPointEntity.cs](Entities/PullPointEntity.cs) + the Tracking phase of [LobbedAreaProjectile.cs](Entities/Projectiles/LobbedAreaProjectile.cs); `MovementConfig.BlockPeelEnabled` toggles legacy drag-rip |
| Add an `ActionState` | You **must** author a clip whose `Type` equals the class name, or `ClipBindingTests` fails; an action that declines `AnimationProgress` needs a *looping* clip |
| Tune impact / crush damage | `configs/impact_profiles.json` + `ImpactSpringField` ([Physics/](Physics/)); the player's crush path and `CrushImpulseThreshold` in [PlayerCharacter.cs](Character/PlayerCharacter.cs) |
