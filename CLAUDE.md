# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A 2D platformer in C#/MonoGame built around free movement and editable terrain. The player slashes, stabs, pulses, and erupts blocks to reshape a chunked tile world while moving through it. Fixed timestep of 60 fps (`Simulation.FixedDt`).

**Read [CODEBASE_OVERVIEW.md](CODEBASE_OVERVIEW.md) first** — it is the authoritative architecture doc (sim/ECS/rollback, physics, character FSMs, combat, world/tiles, animation, drawing). This file covers build/run/test mechanics, project layout, and the conventions that bite hardest. One level below the overview, each source area has a stamped `MAP.md` beside its code (file index, per-frame flow with `file:line`, traps, tests) — read the area's map before opening its files; the table is in the overview's "Per-area maps" section, and `scripts/check-maps.py` lists the ones that have gone stale. Design notes and roadmaps live in [Plans/](Plans/).

## Project layout

Game source lives **at the repo root** (`Character/`, `Physics/`, `World/`, `Entities/`, `Drawing/`, `Game1.cs`, etc.). It is compiled into the `MTile.Core` library and reused by three hosts:

`Character/` is split into `Input/`, `Movement/`, `Action/`, `Corrector/`, and `Sensing/` (with
`PlayerCharacter.cs` + `SimFrames.cs` at its root) — see the table in
[CODEBASE_OVERVIEW.md](CODEBASE_OVERVIEW.md#character-character). **Every file there is still
`namespace MTile;`**: the subdirs are for navigation only, so a file can move between them without
touching a single `using`. Keep it that way — folder-scoped namespaces would turn a rename into a
codebase-wide edit.

| Project | Role |
|---|---|
| `MTile.Core.csproj` (root) | The library. Globs the root `.cs` files; excludes `MTile.Tests/`, `MTile.Desktop/`, `MTile.Web/`. Compiles against `MonoGame.Framework.DesktopGL`. |
| `MTile.Desktop/` | `WinExe` desktop host (`AssemblyName` = `MTile`). DesktopGL. The normal way to run the game. |
| `MTile.Web/` | Blazor WebAssembly host via the **KNI** MonoGame variant (`nkast.Xna.Framework`). Does **not** ProjectReference Core — KNI is a different assembly identity, so it re-globs the same root `.cs` and compiles them a second time. Also excludes `MTile.Rtc/`; the browser transport is `wwwroot/mtileRtc.js`. **Now runtime-verified and deployed** — browser PvP works over WebRTC with Firestore room codes. See `Plans/WEB_PVP.md` (operator guide) and `Plans/INTERNET_READY_PLAN.md` (what's left). |
| `MTile.Tests/` | xUnit. ProjectReferences `MTile.Core`. |
| `MTile.Probe/` | Headless animation CLI — the clip-authoring workhorse (`list/digest/diff/new/addkey/ik/contact/rot/retime/stretch/…`, `--rig`). Writes clips in place. |
| `MTile.Demo/` | Windowed tooling: animation editor, sprite-bind editor (`--bind`), art import (`--import`), take viewer (`--load Takes/*.take.json`), reference-arc editor (`--ref`), strip exporter (`--strip`), tree viewer (`--trees`). Not in `MTile.sln`; build it by project. |
| `MTile.Rtc/` | WebRTC transport for the rollback netcode. |
| `MTile.Bench/`, `MTile.FxLab/` | Perf harness; shader/VFX lab. |

`MTile.sln` contains Core + Desktop + Tests + Rtc. `MTile.Web.sln` is separate **by design** — including Web would pull KNI's emcc native build into every desktop build.

Because the same source compiles under both DesktopGL and KNI, **don't use APIs that exist in only one variant.** A change that builds via `MTile.Core` can still break the web build.

## Commands

```bash
# Build / run the desktop game
dotnet build MTile.sln
dotnet run --project MTile.Desktop          # launches the game window

# Tests — run the GROUP your change touches, not the whole suite (see below)
scripts/test-group.py combat                # one group, ~2 s
scripts/test-group.py combat animation      # several groups
scripts/test-group.py list                  # what the groups contain
scripts/test-group.py full                  # the periodic sweep, ~10 min
dotnet test MTile.Tests/MTile.Tests.csproj --filter "FullyQualifiedName~SnapshotRoundTrip"   # single class/test
dotnet watch test --project MTile.Tests/MTile.Tests.csproj   # re-run on change
```

## Which tests to run

The full sweep takes about 10 minutes. **Default to the group(s) your change touches**
(`scripts/test-group.py <group>`) — that is seconds to a minute, and a spot change to one subsystem cannot
break the others. Reach for `full` at the END of a piece of work, before committing, or when a
change is genuinely cross-cutting (a shared base class, `Hitbox`/`HitResolver`, the ECS, a config
loader). Do not run the whole suite after every edit.

| Group | Run it when you touched |
|---|---|
| `combat` | `Character/Action/`, `Character/Input/`, `Entities/`, `World/Hitbox.cs`, `World/CombatSystem.cs`, `Physics/HitResolver.cs`, `Presentation/` |
| `movement` | `Character/Movement/`, `Character/Sensing/` |
| `corrector` | `Character/Corrector/` (incl. the lattice + fold engines) |
| `terrain` | `World/` tiles + chunks, the block build/paint/burst/peel actions |
| `physics` | `Physics/` |
| `animation` | `Animation/`, `Skeletons/`, `SkeletonStates/`, `Drawing/` rig code |
| `simcore` | `Simulation.cs`, `Sim/`, `Net/`, `configs/`, `Stage.cs` |
| `bot` | `Net/Bot/` |
| `sweep` | `MTile.Tests/Sweep/` (bug-sweep repros, red until their bug is fixed) |

Groups overlap on purpose. A term is matched as a substring of the test's fully-qualified name
(`FullyQualifiedName~term`), so it hits the class name wherever the class lives (`GrabTests` is in
`MTile.Tests`, `CaveMouthTests` in `MTile.Tests.Sim`) — and also any test METHOD whose name contains
the term, which is how a few tests of a class run in a group the class is not in. **When you add a test class, make sure its
name matches a term in `scripts/test-group.py`** — a class matching nothing runs only in the full
sweep, which is how group coverage silently rots.

`full` excludes two slow outliers (`Zzz*` scratch harnesses and `BuriedInIntactTiles` — 2 tests that
are most of the suite's wall clock). `full --slow` is the true everything-run; it takes minutes and
is rarely what you want. Before declaring work done, check red tests against BACKLOG.md §5's
known-failing table rather than assuming you broke them.

Task-specific workflows live in skills under `.claude/skills/`, loaded on demand — invoke by name:
`/web-publish` (KNI/Blazor build, publish to GitHub Pages, browser smoke tests), `/audio-pipeline`
(SFX conversion and wiring a clip in), `/perf-profiling` (`MTile.Bench`, in-game frame profiler),
`/test-slices` (the test grouping above in more detail, plus one-off `--filter` recipes),
`/screenshot` (PNG frame captures for visual review — `MTILE_SCREENSHOT` on the game,
`MTILE_SHOT` on the demo tools, freeze-frame scenario configs, the `--strip` exporter).

**Never plain-`dotnet publish` the web build** — it ships the 2.7 fps interpreted build instead of
the ~40 fps AOT one. Always use your platform's publish script (`scripts/publish-web.sh` on
macOS/Linux, `scripts/publish-web.ps1` on Windows). Details: `/web-publish`.

**Don't hand-edit** the `GENERATED SOUNDS` region of `Content/Content.mgcb` or
`Audio/SoundManifest.g.cs` — `scripts/sync-sounds.ps1` regenerates both. Adding a clip:
`/audio-pipeline`.

All operational tooling is indexed in [scripts/README.md](scripts/README.md) (publish, SFX
conversion, headless build VM).

Quickest correctness check while iterating on game logic: `dotnet build MTile.Core.csproj`.

Parallelization is disabled assembly-wide on purpose (`MTile.Tests/TestAssemblySetup.cs`) — sim tests
mutate `MovementConfig.Current`, so classes race. Many test files touch process-wide statics.
Don't re-enable it without moving those into a shared `[Collection]` first.

**Adding an `ActionState` subclass requires an authored clip** whose `Type` equals the class name, or
`ClipBindingTests` fails — and an action that declines `AnimationProgress` needs a *looping* clip.
Create it with `dotnet run --project MTile.Probe -- new <name> <ClassName> --from <clip>@<t>`, then set
`Region` by hand (`probe new` defaults to `FullBody`, wrong for an overlay).

**Gotcha:** while the game is running, `MTile.exe` is file-locked, so a Desktop/Tests build's final copy step fails even though the C# compile + test dll succeed. Use `dotnet test --no-build` against the already-built `MTile.Tests.dll` in that case, or close the game first.

Content (`.xnb`) is built from `Content/Content.mgcb` by `MonoGame.Content.Builder.Task`; the `dotnet-mgcb` tool is pinned in `.config/dotnet-tools.json` (`dotnet tool restore`).

## Config & assets at runtime

The runtime configs live in **`configs/`**:

- `configs/movement_config.json` — movement tuning, **hot-reloaded** via `FileSystemWatcher` (gated by `GameConfig.HotReloadMovementConfig`, and forced off whenever `Game1` has a `NetSetup`). Edit while the game runs to retune.
- `configs/game_config.json` — match/stage config (`GameConfig`).
- `configs/anim_solver_config.json` — animation-solver weights/limits. Render-only, so hot-reload is always safe (no multiplayer gate).
- `configs/impact_profiles.json`, `configs/material_strengths.json` — per-body impact tuning and per-tile-type strength/build cost. Loaded once at boot: both are sim-affecting, so a mid-match reload would desync rollback peers.
- `configs/fighter_costs.json` — the fighter cost table (`FighterCosts`), loaded at boot.
- `Levels/*.json` — terrain: chunk-position → ASCII-file map + Perlin params, loaded by `TerrainLoader`.

Each host copies `configs/` into its own output, **at the same sub-path** (Desktop: `configs/` beside the binary; Web: `wwwroot/configs/`). That match is load-bearing rather than cosmetic: every config is loaded by one string that resolves CWD-relative first — so launching from the repo root reads the file you actually edit, which is what makes hot-reload work — and falls back to title-relative, which reads the host copy. Move the source without updating a host's copy rule and it still compiles; the game just boots with silently-defaulted tuning, because every loader no-ops on a missing file. `MTile.Tests/ConfigLayoutTests.cs` guards the pairing.

**The website does not ship `configs/game_config.json`.** `configs/release/` holds the release configs: the
publish scripts copy every file there over its same-named twin in the publish output, so the working
`configs/*.json` are free local scratch (debug overlays, a test stage, an experimental bot). Today that is
`configs/release/game_config.json` only; drop another config beside it to pin that one for release too. A release
file replaces its twin whole, so it must carry the same keys — `ConfigLayoutTests` fails when the two drift. Desktop
and `dotnet run --project MTile.Web` still read the dev files.

Edit the **`configs/` originals** — the per-host copies under `bin/` and `MTile.Web/wwwroot/` are generated and gitignored.

## Deterministic sim + rollback netcode (shipped)

The sim extraction is **done and committed**, as is rollback multiplayer on top of it. Treat this as the settled architecture, not work in progress.

- **`Simulation.cs`** is the deterministic core: players, entities, chunks, combat registries, force fields, and platforms, advanced by `Step(PlayerInput)` (or `Step(p0, p1)`) on a fixed `Simulation.FixedDt` (1/60). Particles, trail, camera, sprites, and everything in `Animation/` are **render-only and must never feed back into the sim**.
- Bodies and entities live in the sparse-set ECS `World` under `Sim/ECS/`. `Snapshot()` is essentially `_world.Capture()` plus terrain and a few side tables — there are no per-player/per-entity snapshot struct arrays anymore. Terrain uses an inverse-delta **journal** (`World/TerrainJournal.cs`); sparse per-tile structures are value-snapshotted. Verified by `MTile.Tests/Sim/SnapshotRoundTripTests.cs`.
- `Net/` holds a working rollback session (predict → reconcile → replay, checksum desync detection). `NetSetup` (`LocalPlayerIndex` + `Send` + a delivery queue) is the transport-agnostic seam, and it held up: **adding browser multiplayer required zero changes under `Net/`.** Two parallel transports — desktop `MTile.Rtc` (`MTile.Desktop -- host` / `-- join`) and browser `MTile.Web/wwwroot/mtileRtc.js`. Wire-compatible but **never cross-play**: float determinism doesn't hold across runtimes, so both peers must run the same build.
- **Determinism rules** when touching sim code: no sim-affecting `static` mutable state (HitIds flow through `World/HitIdAllocator.cs` and `EnvironmentContext.HitIds`); no polling hardware mid-step (all input must arrive via `PlayerInput`); same iteration order on restore. Anything added to a live object that must survive a rollback belongs in an ECS value component.

Note that `Plans/ROLLBACK_ROADMAP.md`'s checklist is **stale** — several unchecked goals are plainly done.

## Where the live work is

**[BACKLOG.md](BACKLOG.md) is the tracked list of outstanding work** — movement, animation, combat, engineering debt, and the deliberately-skipped tests, each with a verified status and file evidence. `todo.txt`, `todo_movement.txt` and `todo_stages.txt` also hold live items; add new ones to BACKLOG.md.

- **The corrector** (`Character/Corrector/LatticePathPlanner.cs`, `LatticeTracker.cs`, `PathTracker.cs`, `CorrectorChannels.cs`, `CorrectionSolver.cs`, …) — free-state locomotion is solver-driven on ONE fold engine, the lattice (the `qp`/`ref`/`lm` engines and the `FoldEngine` knob were removed 2026-11-09), and this is the actively-tuned area. The climb family checks feasibility with the same clip-or-lattice planner it executes; `ManeuverCorrector` has no callers. `BallisticPredictor` survives for the climb family's launch-speed math and captured arc, and for its reach and horizon constants, which `EnvironmentContext.Support`, the trackers and the lattice planner still read. Ablation knobs: `CorrectorClimbEnabled`, `FoldRedirectEnabled` (both in `configs/movement_config.json`). The refactor toward environment → resources → states is built; design and build log in `Plans/MOVEMENT_RESOURCE_MODEL.md` (goals in `todo_movement.txt`).
- **The animation solver** (`Animation/`) — vertical cadence/constraints shipped; horizontal `d.x`/ComOffset, joint limits, and local-SDF non-penetration are still open (`Plans/ANIMATION_SOLVER_PLAN.md` §11.6 Phase 4).
- **Clip annotations** (points / elements / contacts / curves, and the `MTile.Demo` editor that authors them) — **read [Plans/ANIMATION_ANNOTATIONS.md](Plans/ANIMATION_ANNOTATIONS.md) first.** It covers the data model, how `ContactSource` becomes a solver row, the invariants that bite (a shared-static default curve, a resolver that throws in the solve path but must not in draw paths, loop-seam spans), and the clip-content reds in BACKLOG §5.0. That section still describes the clip library as blank stubs; the clips have since been re-authored, so check which clip tests are red now instead of using its counts.
- **Browser PvP** — works end to end (WebRTC + Firestore room codes, deployed to GitHub Pages). What's left before strangers can play: TURN (STUN-only by default, so symmetric NAT/CGNAT fails). Desyncs and disconnects are shown to the players, but a match can't resync or reconnect. The Firestore-path smokes are `MTile.Web/smoke/rooms.py` and `quick_match.py`, run against local emulators. `Plans/INTERNET_READY_PLAN.md`.
- **Terrain building** — the paint/place/burst/peel + mass-economy rework replaced the old eruption planners. Actively evolving.
- **Plants** (`Entities/Plants/`, `World/ThornPatches.cs`, `World/BlockEaterInfection.cs`) — owned, growable threats planted from a seed bar. `F` (`PlayerInput.F`, now read in `PlayerCharacter.Update`) swaps the number row between the block bar and the seed bar; plain RMB then plants through `SeedPlanting.TryPlant`. The `garden` stage (adventure terrain walled with `Hardened`) is the duel arena; `plant_show*` are debug stages, not in the lobby. Overview section "Plants"; design in `Plans/PLANT_SEEDS_PLAN.md`; open items BACKLOG 3.19. Plant tests match the `Sim.Plant` / `Tests.Plant` terms in `scripts/test-group.py` (they run in the combat, terrain and simcore groups); name new plant test classes `Plant*`.
- Known gaps worth not rediscovering: some tests are deliberately `Skip`ped, each with its reason; `Game1.cs` render/HUD extraction is half-done.

`MTile.Tests/Sim/` (`SimRunner`, `SimTerrain`, `InputScript`, `SimReport`) is the headless analogue of the sim — scenario tests with ascii terrain + scripted input, following the same phase ordering as `Simulation.Step` but only a partial mirror of it (`Run` has no entities or combat; `RunMulti` skips terrain streaming, tickers, respawn, spikes, crystals and charged blasts — `Sim/MAP.md`). Use it for deterministic gameplay tests; build a real `Simulation` when the test needs the whole loop.

## Key conventions (see CODEBASE_OVERVIEW.md for the full set)

- **Y-down coords** (MonoGame default); world gravity `(0, 600)` px/s². Tile coords `gtx/gty` are integer cell indices; cell center world pos is `gtx*Chunk.TileSize + Chunk.TileSize/2` (the codebase is parameterized on `Chunk.TileSize`, but px overrides in `configs/movement_config.json` do not scale with it).
- **Forces are accelerations** — `PhysicsBody` has no mass (`Velocity += AppliedForce * dt`); mass appears only in `ImpactDamage`/`Entity` knockback.
- **Movement must not read action state.** Actions may read movement; the only channels the other way are `MovementModifiers` (multiplicative scalars on baseline config) and `Body.AppliedForce`.
- **State priorities**: `Character/Movement/MovementPriorities.cs` is the single source of truth — read it rather than trusting a band summary. Preemption compares the **candidate's Passive** to the **current state's Active**; getting that backwards is how the climb family sat at an unbeatable 46/46 for a while.
- **Combat is direct HP damage** (changed 2026-08-30 from a Smash-style escalation percent). `MaxHealth` 4; there is no regen: the only heal is `AbsorbAction` (2026-12-22, a draft being playtested) — hurt, crouched on Down and still, nearby blocks are claimed nearest first and after ~2 s all torn out at once for 1.5 HP (less if the blocks in reach were not enough); anything that ends it early pays nothing and leaves the blocks alone. The shield may be up meanwhile: a perfect parry leaves the heal alone, any HP lost, chip included, starts it over (state in `PlayerAbilityState.Absorb`, look in `Drawing/AbsorbRenderer.cs`, numbers in `MovementConfig.Absorb*`; `PlayerCharacter.PendingHealth` is display only and protects from nothing); a hit takes `Hitbox.BodyDamage` straight off — tiered since 2026-11-05: pokes 0.20–0.30 (S1/S2/DashSlash), mids 0.35–0.50, finishers 0.60, heavies 0.6–1.3 (+ sweet spots, charge); every attack's startup/active/tails live in `FrameData` (`Character/Action/FrameData.cs`). `Hitbox.Damage` is the TILE number and `BodyDamage` defaults to it — they differ only for attacks that must carve stone to work (Zeus's beams, the rail bolt). Crush impact into terrain is a second HP channel, not the only one. Knockback is a flat property of the attack; the heavies (Stab, AirWhipKick, AirHammer, GroundSlash3) launch (`Hitbox.LaunchDecay`); stab/kick/hammer are safe on hit through authored hitstun, S3 is a few frames minus but launches its victim out of reach. A held guard blocks pokes and mids (≤ 0.5 body damage), Slash 3 and thrown clods of any size (`Hitbox.GuardHolds`) with chip; other heavies and grabs beat it; a grab's holder is rooted and its backward throw is weak (`GrabAction.ThrowVelocity`); the 7f perfect-window parry arms the counter. Hitstun / launched / stun are three separate `CombatState` flags — stun is declared per hitbox (`StunSeconds`), never inferred from knockback — and hitstop is frame-neutral.
- **World reactions go through events** (`ChunkMap.OnTileBroken`), not polling.
- **Sim-side code never draws.** `ActionState`, `EnemyState<TVars>`, and `ITelegraphSource` entities declare overlay shapes via `Telegraph(TelegraphList t, …)` (`Presentation/TelegraphList.cs` — no graphics types); `Drawing/TelegraphRenderer` draws the list. Don't hand a `SpriteBatch` into `Character/` or `Entities/`, and don't add a second primitive helper — `DrawContext` is the one immediate API.
- **Core gameplay attributes are read-only** unless explicitly asked: `PlayerCharacter.Radius`/`BodyWidthScale`, `Simulation.Gravity`, `Chunk.TileSize`, `FixedDt`. Everything tuned in the corrector and impact stacks is calibrated against them.
