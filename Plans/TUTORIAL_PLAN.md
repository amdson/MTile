# Tutorial plan

Written 2026-11-23. A set of tutorial rooms that takes the player through every major
move, where each room can only be passed by using the move it teaches.

## 1. Shape

- **One climb, three zones:** dungeon → deep roots → upper roots, then a separate surface
  stage. Stage `tutorial` holds every room; stage `tutorial_surface` is the final duel.
- **The bulk of the level is unbreakable:** `Hardened` for dungeon stone, a new `Root`
  tile (root wood, same rules as Hardened, different look) for the root zones. Soft soil
  (`Dirt`) appears only where a lesson needs digging or peeling.
- **Rooms are ordered by how hard the verb is to execute**, not by category: one button,
  then a second press or a choice, then aiming and timing. Guard sits with the first
  attack lessons.
- **Doors** open when the room's prop is satisfied and stay open. **Side doors** lead to
  optional rooms for the advanced verbs and unlock once their prerequisite room is cleared.
- **Roots eat blocks.** In marked zones, anything the player builds is eaten within a
  moment (a fast cousin of the block-eater plant). This replaces locking the build kit.
- **Props are purpose-built and simple.** No existing enemy is reused as a teacher.
- **Explanations are floating markers:** stand on a spot and text fades in; walk back any
  time to re-read. Inputs are drawn as glyphs, gestures as looping cursor paths.

## 2. Rooms

### Main path

| # | Zone | Teaches | Room | Opens the door |
|---|---|---|---|---|
| 1 | Dungeon | Walk, jump height | Cell; steps of rising height | nothing (open exit) |
| 2 | Dungeon | Slash; slashes dig | Soil plug in the corridor, then a crystal | Crystal |
| 3 | Dungeon | Guard | Dart trap down a low corridor; roots eat cover | Crystal past the darts |
| 4 | Dungeon | Three-hit combo | Combo dummy | Dummy dies |
| 5 | Dungeon | Double jump, wall jump | Shaft out of the dungeon | nothing (the climb) |
| 6 | Deep roots | Paint | Chasm between two roots | nothing (the bridge) |
| 7 | Deep roots | Ledge grab and pull, crouch | Root ledges, then a crawl gap | nothing |
| 8 | Deep roots | Place, materials | Drop one block onto a plate through a hole; then a span only a cheap material affords | Plate |
| 9 | Deep roots | Parry and retaliate | Dart trap beside a shielded dummy | Dummy dies |
| 10 | Deep roots | Air dash | Gap past double-jump reach, then dash → wall → dash | nothing |
| 11 | Upper roots | Stab and charge | Crystal down a narrow slot; then one only a full charge breaks | Both crystals |
| 12 | Upper roots | Barricade | Flat hall, grapeshot launcher at the far end, low ceiling | Crystal behind the launcher |
| 13 | Upper roots | Down-air pogo | Thorn pit crossed on bounce pods | nothing |
| 14 | Upper roots | Grab and throw | Throw a weighted dummy onto a plate across a gap | Plate |
| 15 | Surface | Everything | Duel against a bot with stretched attack cooldowns | — |

### Side doors

| Unlocks after | Teaches | Room | Opens the door |
|---|---|---|---|
| 10 | Dash slash | Crystals hanging mid-gap | All crystals |
| 8 | Eruption | Plate on a far ledge, out of paint reach | Plate |
| 11 | Pulse | Ring of regrowing pods around a pedestal | All pods popped at once |
| 11 | Burst | Wide curtain of regrowing pods | All popped at once |
| 13 | Air hammer, whip kick | Crystal under you that only a slam breaks; a crystal behind you in a shaft | Both |
| 14 | Peel and throw | Soil bed, and a crystal behind a slit | Crystal |

Side rooms are dead ends: the reward is the lesson, and the way back is the way in.

Plants are **not** in this plan. They belong on the surface as their own short garden,
after the duel, and are a follow-up.

## 3. Gating: channels

Props talk through integer **channels** (`Entities/Tutorial/TutorialSignals.cs`):

- A **source** (`ISignalSource`: crystal, plate, dummy, pod) reports whether it is
  satisfied this frame.
- A **consumer** (door) asks `TutorialSignals.Active(spawner, channel)`, which scans the
  live entities. A channel is active when it has at least one source and all of its
  sources are active, so several crystals on one channel mean "all of them".
- There is no signal table, so there is nothing to snapshot. Consumers **latch**: an
  opened door stays open, which lets sources be momentary.

Each prop keeps its rollback state in `EntityData.Tutorial` (`TutorialData`, generic
slots; each class documents its own use).

## 4. Props

All sim-side, deterministic, snapshot-safe, in `Entities/Tutorial/`. Entity kinds are
already reserved in `EntityKind.cs`.

### Gates (parcel B)

| Prop | Behaviour |
|---|---|
| Door | Occupies a rect of tiles. On its channel firing it clears them through the journaled tile path and latches open. Unbreakable while shut. |
| Crystal | Strike target and signal source. Stays lit once struck. Optional filters on the hit: minimum body damage (charged stab), must stun (retaliate), must be a launch/slam. Filters use existing `Hitbox` fields only. |
| Plate | Signal source while a solid block sits in its cell or a body rests on it. Momentary. |
| Checkpoint | First time the player enters its region, moves `Simulation.RespawnPoint` there. |
| Exit | When the player enters its region, raises `Simulation.OnStageExit`; Game1 loads `Stage.NextStage`. |

### Dummies (parcel C)

| Prop | Behaviour |
|---|---|
| Combo dummy | Three pips. Each hit removes one; if the gap to the next hit exceeds the slash chain's window it heals to full at once. Dies on the third chained hit. Signal source once dead. |
| Shield dummy | Ignores every hit except one that stuns (`Hitbox.StunSeconds > 0`), which kills it. Signal source once dead. |
| Throw dummy | Weighted body the player can grab and throw. Returns to its home if it falls out of the room or sits lost too long. |
| Bounce pod | Rooted pogo target. Never dies. |
| Regrow pod | Pops when hit and regrows after a short delay. A pod is "active" while popped, so a channel of pods fires only when all are popped at the same time. |

### Traps (parcel D)

| Prop | Behaviour |
|---|---|
| Dart trap | Rooted, indestructible, fires a dart along a fixed direction on a fixed rhythm. The dart's body damage is under the guard cutoff, so a held guard blocks it. |
| Grapeshot launcher | Rooted, indestructible. Long visible windup (telegraphed), then a wide fan of pellets that break guard and are stopped by any solid tile. Long cooldown. |

## 5. World changes (parcel A)

- **`TileType.Root`**: unbreakable, unplaceable, ungrabbable, same rules as `Hardened`,
  its own colour. Level char `R`. Available in the creative-mode palette.
- **Blight zones**: rects in tile coordinates on the `ChunkMap`. A player-owned block
  that becomes solid inside a zone is eaten in a fraction of a second, with the
  block-eater's vine look sped up. Growing sprouts inside a zone are eaten too, so a
  half-grown block is not a foothold. Snapshot-safe and folded into the checksum.

## 6. Markers, glyphs, gesture loops (parcel E, render-only)

- `Stage.Markers` is a list of `TutorialMarker` (`Presentation/TutorialMarker.cs`):
  position, text, optional gesture, radius.
- A small glyph marks the spot. Within the radius the text fades in above it.
- Text tokens such as `{lmb_hold}` and `{shift}` are drawn as icons built from code
  shapes (no content pipeline, identical on desktop and web).
- A gesture marker also shows a looping panel: a small figure, a cursor dot tracing the
  path, and the button icon lit while held. Path lengths come from `InputParser`'s
  thresholds so that copying the diagram produces the gesture.
- Nothing here touches the sim.

## 7. The surface duel (parcel F)

- Stage `tutorial_surface`: open sky, a code-built arena, `Versus`.
- `Stage.BotOpponent` picks the duelist; `Stage.BotAttackCooldownScale` stretches the
  cooldown on its attack maneuvers only, leaving movement, spacing and defence at full
  strength.
- The duelist should be one that uses a broad kit. Vanguard is unfinished work in
  progress and is not a candidate.

## 8. Level and wiring (parcel G, after A–F merge)

- `Levels/tutorial.json` plus chunk files, so the layout can be hand-tuned in creative
  mode (Tab) and saved.
- `Stages/TutorialStage.cs` places props by tile coordinate, sets channels, blight
  zones, checkpoints and marker text.
- Gap widths and heights are a first draft from the movement config's reach numbers.
  They are expected to need a hand pass.
- Smoke tests: the stage loads and steps; every prop kind survives a snapshot round trip.

## 9. Build order

| Wave | Parcel | Owns |
|---|---|---|
| 0 | Foundation (done) | Reserved kinds, `ISignalSource`, `TutorialData`, factory stubs, `Stage` fields, `TutorialMarker` |
| 1 | A World | `Root` tile, blight zones |
| 1 | B Gates | Door, crystal, plate, checkpoint, exit, stage-exit hook |
| 1 | C Dummies | Combo, shield, throw, bounce pod, regrow pod |
| 1 | D Traps | Dart trap, grapeshot launcher and their projectiles |
| 1 | E Markers | Marker renderer, glyphs, gesture loops |
| 1 | F Duel | Surface stage, bot override, cooldown scale |
| 2 | G Level | Level file, stage wiring, marker text, smoke tests |

## 10. Not in scope

- Saving tutorial progress between sessions (checkpoints hold within a session).
- Plants garden on the surface.
- Key rebinding in marker text.
