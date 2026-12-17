# MTile gameplay visual polish

Implementation guide · 16 December 2026 · Companion to the [interactive visual review](GameplayVisualReview.html)

**Aim for an inked woodland duel.** The rabbit leaning into a single tapered white crescent is the reference pose. At play size you can see the ears, the reach of the arm and the direction of travel immediately. Preserve that clarity through charging, movement, impact and recovery.

This is a work plan. **Trial** means a setting was rendered in the review's temporary build. **Start with** means a proposed first tuning pass. The trials were captured on Island and include shortcuts for that particular scene. The implementation below accounts for other terrain, rigs and camera positions.

## Work order

| Pass | Deliverable | Section | Check before moving on |
|---|---|---|---|
| 1 | Clear cursor and debug overlays | 1 | A parked pointer leaves no streak during a jump. |
| 2 | Island forest | 3A | The trees are visible at spawn, and the void still reads as a drop. |
| 3 | Duel HUD and scoreboard as one strip | 6B | No label touches another at 1100×800. Names, KOs, time and both health bars read in one glance. |
| 4 | Website palette, then menu, rooms, pause and settings | 7 | Lobby, loading screen and in-match overlays look like the same game as the HUD. |
| 5 | Same view for every window size | 3B | Two different window widths show the same width of stage. |
| 6 | Two-player camera | 3C | Both players are visible at spawn, and a parked pointer never becomes a swipe. |
| 7 | Hand charge, planted stance and continuous release | 2 | A silent clip shows buildup, perfect timing, overhold and the start of the attack. |
| 8 | Reversal, takeoff and landing | 4 | Foot contact and travel direction are clear with particles hidden. |
| 9 | Swing, hit and terrain effects | 5 | A miss, a body hit and a terrain break look different at a glance. |
| 10 | Cutouts, turf and build feedback | 6A, 6C | Character identity and selected material survive a small viewport and a bright sky. |

Use separate changesets for the passes. Within pass 7, capture the cue, foot contact and release changes individually. If time is short, finish passes 1 to 4 first: they only change presentation. Pass 6 needs a human playtest before it ships, because camera movement feeds into mouse gestures.

**Agreed 16 December 2026.** Pose changes in sections 2B, 2C and 4 are in scope. Keep them small: prefer timing changes, blends and poses that already exist in neighboring clips over typing new joint angles, use the probe tools to measure the result, and keep the arms down in every jump clip.

## Who does what

Claude and Gemini work in the same folder at the same time (agreed 16 December 2026).

| Owner | Sections |
|---|---|
| Claude | 1 (cursor, trail, debug overlays), 6B (duel HUD), the terrain charge ring in 6C, 7 (website, menu, rooms, pause, settings) |
| Gemini | 2 (charge), 3 (forest, shared zoom, two-player camera), 4 (movement poses), 5 (effects), 6A (art, turf), the rest of 6C |

- `Drawing/HudRenderer.cs` and `MTile.Web/` belong to Claude. `Camera.cs`, `Drawing/` effects and backdrops, and `SkeletonStates/` belong to Gemini.
- `Game1.cs` is shared. Re-read it before editing and keep edits small.
- Do not stash, revert or reformat files you did not change.
- Everything in sections 2 to 6 is visual only: no change to hit timing, damage, movement speed or inputs.
- Gestures read `PlayerInput.MouseGesturePosition` and do not depend on zoom. Do not retune swipe distances to suit a camera change. The two-player camera must not move that position either: anchor it to a camera that follows only the local player.
- The screen shake and flash settings (7F) wait for section 5. The Garden menu background (7D) waits for section 3.

## Before editing

1. Save a baseline using [the capture checklist](#capture-and-verification). Use the current `island` stage, `Pivot` bot, `biped_rabbit` rig, rabbit and badger skins, `clipsheet` effects and 3.5× zoom. Repeat the charge alone on flat turf. Use the same viewport, pointer position and input sequence for each comparison.
2. Keep simulation rules intact. Leave hit windows, damage, charge durations, input parsing, movement speeds, collision shapes and rollback state alone. Adjust the rendered pose, camera and effects. Camera changes can affect mouse-derived inputs, so test live gestures separately.
3. Judge at gameplay size first, then inspect individual frames. All frame counts below assume 60 simulation steps per second. Use elapsed time or action progress in code, since the renderer can run at a different rate. Dimensions are world units for in-world effects and logical screen points for HUD elements.

## 1. Clear the face and pointer

[Reference — stationary pointer during a run and jump](GameplayVisualReview.html#motion)

1. Set `MouseTrail` and `DebugDrawStepPlanner` to `false` in [configs/game_config.json](../configs/game_config.json) and set the fallback defaults in [GameConfig.cs](../GameConfig.cs) to match. Leave the debug feature available. The planner itself must continue to run. The web build copies the shared config.
2. In [Drawing/CosmeticUpdateSystem.cs](../Drawing/CosmeticUpdateSystem.cs), the ribbon currently stores `mouseWorldPos`. [Game1.cs](../Game1.cs) draws that history in the world pass. Camera motion alone therefore makes a stationary pointer paint a line. Leave the trail off for the first review. If players need swipe feedback, sample actual changes to `_mouseScreen` while a gesture is held and render in the HUD pass. Start with a 1–2 point line fading in 60–80 ms. Clear on release, focus loss, stage change and discontinuous pointer jumps. Keep this history separate from input detection.
3. In [Drawing/HudRenderer.cs](../Drawing/HudRenderer.cs), replace the 5×5 solid red cursor in `Draw` with a hollow diamond, about 10 points across. Use a dark brown 2-point outer stroke and a 1-point ivory inner stroke. Leave the center empty. Draw from the supplied `mouseScreen` in the same coordinate system as the charge rings. Only apply DPI scaling once.
4. Check whether the OS pointer is also visible. Desktop currently enables `IsMouseVisible`. If using a custom play cursor, show only one pointer during play and restore the system pointer in menus and when focus leaves the game. Check web overlays independently.

**Pass when** a fixed pointer produces no streak while the camera moves, a deliberate swipe is still recognized, and the center of the cursor identifies the correct tile at 1× and 2× display scaling.

## 2. Make the whole charged action read as one movement

### 2A. Replace the body square with a hand cue

[Reference — drag the hold slider through the white flash](GameplayVisualReview.html#charge)

The current square oscillates around the body and changes from red to cyan with posture. A second effect on the hand changes from gold to purple. Both flash white. Give the timing signal to the hand alone.

1. Remove the normal-play rectangle emitted by `RecoveryAction.Telegraph` in [Character/Action/ActionState.cs](../Character/Action/ActionState.cs). If a diagnostic marker is still useful, put it behind a debug draw path. Leave guard, pulse, entity and terrain telegraphs intact. Update comments that still describe the charge dot.
2. Use [Drawing/AttackGlowSystem.cs](../Drawing/AttackGlowSystem.cs) → `RenderChargeGlow` for both players. Require `RecoveryAction` and `vars.Charging`. Resolve the anchor through `ChargeCenter` on that player's animator. Preserve its fallback for an unavailable rig. During a turn, check that the marker follows the **drawn** hand because the skin can be horizontally squashed independently.
3. Derive the phase from the action every draw. The following is pseudocode using the existing timing helpers.

   ```csharp
   float t = vars.TimeInState;
   float u = Math.Clamp(t / RecoveryAction.ChargeRampSeconds, 0f, 1f);
   bool perfect = RecoveryAction.InSweetSpot(t);
   bool overheld = t > RecoveryAction.ChargeRampSeconds + RecoveryAction.SweetSpotSeconds;
   float stored = RecoveryAction.ChargeFraction(t);
   ```

   Keep `u` for convergence and `stored` for strength. After the window, `stored` drops to 0.6. Using that value to position the marks would make them fly apart and suggest a second charge.

| Phase | Draw | Starting dimensions |
|---|---|---|
| Building, before 1.0 s | Four gold tapered marks close on a small diamond. End with the marks aligned to the four cardinal directions. | Radius `12 − 8u`. Each mark has half-length 1.8 and half-width 0.7. Center half-height grows from 1.45 to 2.7. |
| Perfect, 1.0 through 1.1 s | Join the four marks into one white four-point glint with a warm dark edge. Hold the shape through the window. | Vertical half-length 9, horizontal 7. Soft aura radius 8. |
| Overheld, after 1.1 s | One steady amber diamond. No orbit, refill or repeat flash. | Half-height 1.75. Aura radius 4 at about 65% intensity. |
| Released, cancelled or interrupted | Clear the cue as soon as the charge condition ends. Allow only a short residual sparkle on a successful release. | Check double jump, hitstun, grab and stage reload. |

4. Add a small glint drawing helper in [Drawing/GlowRenderer.cs](../Drawing/GlowRenderer.cs). Build a diamond from two triangles, then inset the fill about 0.4–0.5 units to leave an ink edge. Draw soft light first, solid marks last. Batch the marks together. Keep the existing orb helper for other abilities. The trial used half-length 2.4 for the outer marks. They looked too large early in the hold, hence 1.8 above.
5. In [Drawing/MotionFxSystem.cs](../Drawing/MotionFxSystem.cs), stop the continuous `Effects.ChargeMotes` emission for this cue. The particles aim at an old hand position for 0.25 s. A running character can move more than a tile in that time. Keep the edge-triggered flash if needed, starting at size 8 instead of 34 as in the trial. The main timing shape must work with `MotionParticles` off.
6. Keep the cue visually stable on landing. If posture color matters, tint only the outer marks in air. Keep the center and perfect shape identical. Never restart the charge clock when the stance changes.

**Pass when** a viewer can distinguish the three held states in grayscale and identify the perfect window without sound. Check overholding for three seconds, both facing directions, the second player, and simultaneous holds. No marker should cross the eyes or remain behind the character.

### 2B. Give the stance weight

1. Inspect [charge.json](../SkeletonStates/biped_rabbit/charge.json), [charge_run.json](../SkeletonStates/biped_rabbit/charge_run.json) and [charge_air.json](../SkeletonStates/biped_rabbit/charge_air.json). The standing and air loops last 1.2 s. The moving clip lasts 0.6 s and owns the upper body. Keep the variant bindings and looping metadata.
2. For the standing pose, use the first half of the authored loop as a starting progression. It reaches its deepest bend near normalized time 0.5. In [Animation/CharacterAnimator.cs](../Animation/CharacterAnimator.cs) → `TryActionOverlay`, after ordinary time selection, try mapping only the resolved `RecoveryAction.Charge` to `tau = 0.5f * u`, where `u` uses the sample's `ActionTime`. Hold through perfect. Ease back slightly over 0.12 s on overhold. Keep breathing small and in the shoulders. Check the actual pose before reauthoring the keys.
3. Preserve the current run variant selection above 25 world units/s and its upper-body mask. Let the gait own the legs. Test starting, stopping and crossing that threshold repeatedly. If switching chatters, add a small speed hysteresis local to the animation selection. Keep the air pose free of floor pins.
4. At 0.6 s, inspect the gap between boot, shadow and turf. First compare the support bone, skinned sole and actual surface. If the bone is planted but the drawing floats, correct the skin binding. If the bone also floats, address the composed pose. The locomotion clip supplies the current root reference, so editing a charge key's `com` alone may have little effect.
5. For a stationary grounded charge with real support, reuse the support-foot lookup and `SoftGroundContactConstraint` pattern in [Animation/MoveDriver.cs](../Animation/MoveDriver.cs) and [Animation/SolveConstraints.cs](../Animation/SolveConstraints.cs). Pick the boot with reliable terrain beneath it, keep that choice stable, and fade the constraint with overlay weight. Contribute it before the animator assembles the solve. Release on motion, loss of support or interruption. Leave the other knee free. Check offsets against the skinned boot on ledges and stairs.

**Trial limitation.** The flat test lowered the rendered root toward Y 440 by at most 5 world units. That demonstrated the missing weight. Do not ship a fixed floor coordinate, move the physics body, or adjust only the sprite while leaving the attachments behind.

### 2C. Bridge charge into the grounded attack

[Reference — step from capture 93 to 94](GameplayVisualReview.html#release)

The incoming [stab.json](../SkeletonStates/biped_rabbit/stab.json) starts nearly upright with the feet close together. [Animation/OverlayStack.cs](../Animation/OverlayStack.cs) carries the existing overlay weight across a key change and immediately samples the new pose. At full charge that exposes the upright key at full strength.

1. **Reproduce the proof on a scratch clip.** Copy the bones and pose additions from standing charge phases 0.875 and 0.75 into the first two attack keys, in that order. Preserve the destination key times, clip type, attachment clocks and all later keys. This was the visual trial. It removes the upright beat but assumes a specific outgoing pose.
2. **For the implementation**, detect the actual transition from a bound standing charge to a grounded `StabAction`. Save the outgoing local pose once, before slot 0 is rebound. Copy the transforms into reusable per-animator storage so sampling cannot overwrite them. Keep the ordinary incoming clip and its time.
3. For the first 2–3 simulation ticks, blend from that saved pose toward each newly sampled pose with `BoneTransform.Lerp`. Start close to the outgoing pose on the first tick. Reach the authored animation by roughly 0.05 s. Apply the transition to the sampled slot before composition so the solver, pose and hand attachment agree. Keep the normal action weight and aim solve. Do not advance the blend every time the solver evaluates the pose.
4. Keep this narrow. Direct attacks, air actions, running charges, ordinary combo changes and immediate hit recoil retain their existing behavior. Clear the saved pose on interruption, facing discontinuity, reload or completion. If the running version also snaps, treat its upper-body mask separately.
5. Verify the existing attack timing against [Character/Action/FrameData.cs](../Character/Action/FrameData.cs). The streak begins near normalized phase 0.3056 of the 0.6 s clip. Preserve the active window and the end of the follow-through.

**Pass when** the rear hand stays loaded and the lead foot stays believable on release. The torso should progress from brace into reach without an upright frame between them. Check early, perfect and late releases, level and angled swipes, and a fresh hit during the transition.

## 3. Restore the forest and frame the duel

[Reference — compare Current, Forest test and Softer forest, then the bot and impact views](GameplayVisualReview.html#scene-review)

### 3A. Anchor the backdrop to the stage

The current [tree backdrop](../Drawing/TreeParallaxBackground.cs) uses absolute camera Y. At Island spawn, Y ≈ 420 and zoom 3.5 produce about 1,470 screen units of vertical displacement before depth scaling. The solid brown field is the underground fill. The trees are already loaded.

1. Give the Island backdrop a surface reference from [Stages/IslandStage.cs](../Stages/IslandStage.cs) → `IslandSurface * Chunk.TileSize` (currently 440). Supply this as optional stage presentation data when selecting the backdrop in [Game1.cs](../Game1.cs). Reset it when the stage changes. A stage without a reference keeps its current underground behavior. Check Fractured Island separately before opting it in.
2. In `TreeParallaxBackground.Draw`, use one camera-relative vertical offset for the trees, ground bands and mist. For Island, start with the following equivalent of the softer trial at 840 logical points high and 3.5× zoom.

   ```text
   lift = screenH × 0.267
   camYTrack = (cameraY − surfaceY) × zoom × ParallaxY − lift
   groundY = HorizonFrac × screenH + (GroundDrop − camYTrack) × Proj(layer.Z)
   ```

   The trial subtracted 504 from camera Y. The additional 64 world units above the 440 reference correspond to 224 screen points of lift. Use the backdrop pass's logical height and zoom. The high-DPI path in `Game1.Draw` already converts them. Leave gameplay coordinates untouched.
3. First inspect the stationary view, then jump. If the canopy pumps vertically, reduce how strongly it follows changes from the resting camera height. Start at 60–75% of the current travel and preserve the resting composition. Use a stage-specific setting.
4. **Trial** — multiply ray strength by 0.64 and lay a 36% wash of RGB (145, 174, 181) over the backdrop before the playable terrain. Match this with the existing fog controls if practical. Keep warm rays away from peak white. Against the brightest shaft the glint must still read. Against the darkest tree the badger's hood and sleeve must stay separate.
5. On the floating island, soften the straight bands visible below the tree art into mist. Inspect the rim, both satellite heights and the descent toward the void. No background band should look like a surface the player could land on. Preserve the solid underground fills on digging stages.

### 3B. Show every player the same amount of stage

Zoom is a fixed 3.5 (`CameraZoom` in the config, applied in [Game1.cs](../Game1.cs)). A 1100-point window therefore shows 314 world units and a 1920-point window shows 549. In a ranked match the wider window simply sees more. The Island spawns are 297 units apart, so at 1100 points each player starts the match alone on screen.

1. For versus stages, derive zoom from the window: `zoom = viewportWidth / 420`, in logical points, then apply the existing DPI scale once. 420 world units is what the current full-screen window shows (1470 points at 3.5), which is the canonical view. It also fits both Island spawns with the 12% insets used in 3C (`0.76 × 420 = 319`).
2. Beyond 16:9, keep a centered 16:9 play area with ink bars at the sides. Otherwise a very wide window would crop the jump height. Taller windows may see extra sky and ground.
3. Keep `CameraZoom` for solo, co-op, creative, replay and fight-viewer modes. Recompute on resize and on `BeginMatch`, which swaps a bot warm-up for a live match in place.
4. Gestures no longer depend on zoom: swipes, circles and grab throws read `PlayerInput.MouseGesturePosition`, which is measured as if the camera were always at `Camera.CanonicalZoom` (3.5). Keep it that way. Aiming still reads the real world position.

**Pass when** two windows of different widths show the same stage columns at spawn, at 1× and 2× display scaling.

### 3C. Frame two players without disturbing aim

1. Reuse `Game1.DuelCameraTarget` as the initial midpoint test. The current callback selects it for duel replay. For live play, apply a separate target policy only on a versus stage with two active players. Get the current local seat each update, including when the local player is P2. Preserve solo, co-op, fight viewer, replay and creative camera paths.
2. Start with the midpoint in X, then move about 10% of the way back toward the local character. Keep Y close to the local player so the opponent's jump doesn't lift the floor. Smooth the change of target, especially at respawn. Constrain the center so the local character stays inside the viewport.
3. With the zoom from 3B, use an inset of about 12% of screen width on each side. Let `h = 0.38 × viewportWidth / zoom` in world units. If both players fit, clamp the desired camera X to the interval from `max(x1,x2) − h` through `min(x1,x2) + h`. Check the final camera position after the dead zone in [Camera.cs](../Camera.cs) → `TrackTarget`. In the trial, a buffer of 250 removed most free travel at the capture size. Derive that behavior from the viewport for production.
4. If the interval is empty, favor the local player and show a small direction marker for the distant opponent. Do not zoom out to follow a distant opponent: it would bring back the unequal view that 3B removes.
5. **Guard against false inputs.** [Character/Input/InputParser.cs](../Character/Input/InputParser.cs) measures the world pointer relative to the player. A camera pan during a stationary hold can change that vector. Keep `ScreenToWorld` based on the unshaken transform. Freeze or attenuate opponent-driven camera shifts and zoom while a gesture is held if a parked cursor can trigger a swipe. Preserve local tracking. Do not compensate by loosening gesture thresholds.

**Pass when** both starting positions and the first incoming projectile are visible at the reference size. Try a narrow window, a side swap, an offstage recovery, a KO, and a remote player moving while the local pointer stays fixed. Verify actual targeting and building during those movements.

## 4. Make movement feel planted and springy

[Reference — reversal and running jump strips](GameplayVisualReview.html#motion)

Work on the [rabbit clips](../SkeletonStates/biped_rabbit/) with particle emission temporarily hidden. Both illustrated characters share this rig. Check the badger's hem after each lower-body change.

| Beat | What to change | What to preserve |
|---|---|---|
| Charged reversal | In `GroundLocomotionDriver`, inspect the choice among `runturn.json`, `run_pivot.json` and `walk_pivot.json`. Bring the shoulders nearer vertical over the plant, then redirect the lean. Let the scarf follow a beat later. | Immediate movement response. No detour through idle or a walking frame. |
| Push-off | In `jump.json`, show the heel leaving the turf and keep a slight asymmetry between the legs. Inspect the takeoff support constraint in `AirborneDriver` before changing pose timing. | The current jump trajectory and immediate input response. |
| Early rise | Bring one knee up sooner. Try advancing the bent-knee pose by 2–3 ticks. Check the jump-to-leap handoff around 0.12 s. | A clear gap between the legs and a visible leading arm. |
| Apex | Keep the distinctive long stride in `leap.json` for a short accent. Bend the trailing knee as descent starts. | The ears and scarf should still indicate direction. |
| Descent | Reach the leading boot toward a nearby floor 3–5 ticks before predicted contact. Gate by downward velocity and available support. | Open drops must transition to fall naturally. Retain ledge tucks and ceiling handling. |
| Landing | Inspect `land.json`, `land_run.json` and `land_hard.json` separately. Show boot contact, then let the hips settle over about 2–3 ticks before the next stride. | Running landings keep momentum. Hard drops retain a deeper reaction. |

For the descent, inspect the 0.65 s leap window before shortening the clip globally. At 60 Hz, a useful initial proximity check is a descending gap smaller than roughly four ticks of downward travel, with a valid tread under the forward foot. Use the existing sample and read-only terrain queries. Check short hops and long falls separately.

The observed charged reversal switched facing at full width. A separate issue is possible in clips with `FlipAt`, where `CharacterAnimator.TurnMinScale` allows a 12% width. Inspect these turns in isolation. If a single sliver frame is visible, test a less extreme squash and a more centered pose. Draw a three-quarter head only if the flip is still distracting. Keep the hand cue, cloth and skin aligned.

**Restore particles last.** In [Drawing/MotionFxSystem.cs](../Drawing/MotionFxSystem.cs) and [Drawing/Effects.cs](../Drawing/Effects.cs), try reducing the running `JumpDust` scale from 1.25 to 0.9. Shift the emitter 2–3 units behind the push foot, reduce the central vertical cloud, and let the lateral puffs do most of the work. Emit landing dust on contact. Keep hard-drop debris proportional to impact. With `MotionParticles` disabled, `CosmeticUpdateSystem` still has a local landing puff, so account for it in diagnosis.

**Pass when** a viewer can point to the pushing foot and first landing foot at normal speed. Repeat left and right on flat ground, one-block steps, stairs, a ledge and under a low ceiling. A missed landing should never show an early puff.

## 5. Give each combat event a distinct shape

[Reference — swing and recoil comparisons](GameplayVisualReview.html#combat)

### 5A. Clean swings

1. Preserve the white [crescent](../Assets/AnimationEffects/cs_slash_crescent.png), the [double arc](../Assets/AnimationEffects/cs_slash_heavy.png) and their current attachment timing. The first two swings need one dominant shape each. Keep the double arc as the finisher cue.
2. In `MotionFxSystem`, isolate the `Effects.BladeSparks` call. **Trial** — switched the independent sparks off. The broken pink lines disappeared and the arm stayed visible. In production, suppress this extra emission when the swing already has a rendered arc. Use the existing effect availability and attachment replacement decisions in `Game1` and `AttackGlowSystem`. Preserve a readable fallback when an asset is missing or a different VFX style is selected.
3. Reset the trail's previous tip when emission stops, the action changes or facing flips. Never draw a connecting line from the old tip through the body. If contact needs more energy, start with 2–4 short tapered chips at the actual contact point for 50–90 ms. The current independent line particles can last 140–280 ms.
4. Isolate ankle debris by switching off `BraceGravel`, `SkidDust` and actual break effects one at a time. Reduce the offending cosmetic emitter on ordinary forward steps. Keep intentional sliding feedback and recognizable material fragments on a real terrain break. Leave [Presentation/GroundBrace.cs](../Presentation/GroundBrace.cs) alone because its signal also drives audio.

### 5B. Readable impacts

| Event | Dominant shape | Supporting accent |
|---|---|---|
| Miss | Clean white arc | Cloth follow-through |
| Body contact | Compact directional ink shards on the incoming side | Brief highlight and readable recoil |
| Guard or parry | Shield-facing fan or glint | Preserve the existing difference between block and parry |
| Tile break | Material-colored fragments with a clear hole in the terrain | Small ochre dust plume |
| Body and terrain together | Body contact wins | Reduce only the overlapping terrain flash and plume |

1. In [Drawing/HitFeelSystem.cs](../Drawing/HitFeelSystem.cs) → `React`, check the contact offset, emitter size and hit sprite together. The existing point sits about 0.6 player radii toward the incoming side. Start by moving the densest shards to 0.8–1.0 radii on that side. Keep the direction of knockback legible. Check each impact tier before changing a shared asset.
2. The review's lighter trial changed [HitFlashTracker](../Drawing/HitFlash.cs) peak from 0.9 to 0.52 and [SpriteSkin](../Drawing/SpriteSkin.cs) additive `FlashGain` from 2.5 to 0.9. Heavy and sweet sprite scales were reduced from `1.00 + 0.20t` and `1.15 + 0.15t` to `0.48 + 0.20t` and `0.60 + 0.15t`. Recoil became clearer. The impact still covered the head. Start with the contact offset and skin gain, then compare those scales. Check other users of the shared flash tracker before lowering its global peak.
3. Separate highlight duration from simulation hitstop. Keep a strong flash for roughly 17–33 ms of rendered time, then reduce it enough to reveal the scarf, ears and dark contour during the remaining freeze. Preserve per-entity stamp deduplication. If the tracker must hold its peak for existing consumers, shape the additive skin contribution separately.
4. If a terrain burst and body hit coincide, reduce the nearby secondary flash first. Leave distant simultaneous events alone. Preserve gameplay feedback for blocks, armor, parries, sweet hits and KOs. Keep ordinary attack misses quiet.

**Pass when** the victim and launch direction can be identified on the impact frame and the costume is recognizable again five ticks later. Test a miss, each combo stage, a blocked hit, a parry, an airborne hit, a thrown clod and a hit against terrain. Cycle clipsheet, sprite and spark styles with the shortcut in [CONTROLS.md](../CONTROLS.md).

## 6. Bring the art and interface together

[Reference — cutouts, palette and terrain charge](GameplayVisualReview.html#art)

Use these as starting swatches. Reserve pure white for very short timing and impact accents. Let the character silhouettes carry the strongest persistent dark edges.

| Color | Hex | Use |
|---|---|---|
| Warm ink | `#382C24` | Contours, panel backing and icon edges |
| Linen | `#E5D6AE` | Text and clothing highlights |
| Madder | `#A14C37` | Rabbit scarf and identity badge |
| Slate | `#526B81` | Badger hood trim and identity badge |
| Honey | `#D99E39` | Stored energy and selected items |
| Mist | `#92A9A9` | Atmospheric separation in the background |

### 6A. Clean up the existing PNGs and turf

1. Inspect [rabbit/head.png](../SpriteBindings/rabbit/head.png) on a checkerboard and on black. Remove isolated specks at the right and bottom margins. Keep the ear contours, whiskers and deliberate hatching. Preserve the 250×336 canvas, registration and transparent margins. Compare the binding in [rabbit.json](../SpriteBindings/rabbit.json) before and after. Cropping a layer changes its registration unless its offsets are adjusted.
2. Check the scarf at actual play size against both bark and sunlight. If it vanishes, give the trailing end a slightly longer visible shape, then check it during reversal, crouch and airborne charge. Strengthen the badger's blue shoulder edge where it merges with the trees. Keep far limbs slightly darker and cooler. Check [badger.json](../SpriteBindings/badger.json) for the actual layers before painting. Protect the rabbit's eye and the badger's face stripe.
3. In [Drawing/GrassField.cs](../Drawing/GrassField.cs) → `DrawTufts`, retain the continuous turf lip and seeded placement. Try keeping 60–70% of the current front tufts and alternating low patches every few tiles using the existing hash. Preserve the rear layer first. [Drawing/TerrainBiome.cs](../Drawing/TerrainBiome.cs) supplies a density shared by both passes, so avoid thinning every biome to solve one foreground issue.
4. Keep the loam texture. Compare intact and damaged stone at a distance. If the intact texture's seams look like active damage, lower the interior contrast while keeping exposed edges and fresh fractures sharp. Check tiles at chunk boundaries, on stairs, under a character and after rebuilding.

### 6B. Arrange the HUD around the duel

The browser now has a match scoreboard (names, KOs, timer, ranked tag) at top center, and Sound / Controls / Lobby buttons at bottom right. Both are HTML over the canvas, so the canvas HUD doesn't know they exist. Today the opponent's health is top left, the local player's is bottom left, the slot number `1` collides with `Dirt`, and `res` overlaps `mov`.

```text
 name ▰▰▰▰▰  ● ● ○        4:42         ○ ○ ●  ▰▰▰▰▱ name
 ───────────────────────────────────────────────────────


 [1][2][3][4][5]
 Dirt · 100
 Reserve ▰▰▰▰▰▱
 Ready   ▰▰▰▱▱▱                  (browser buttons stay here)
```

1. Draw the duel strip in [Drawing/HudRenderer.cs](../Drawing/HudRenderer.cs), so desktop and web share it. P1 is on the left and P2 on the right, matching their spawn sides and the existing scoreboard. Mark the local player with a honey edge and the word **You**. Show KOs as three pips per player and the timer in the center. A simultaneous KO at 2-2 plays on past three, so switch to numbers (`3 – 3`) when that happens. Start from the existing 132×12 health bar, five divisions at 5 HP and a 12-point outer inset. Keep damage ghost, shake, heal and respawn behavior. Solo, co-op and multi-player layouts stay as they are.
   - KOs, time and result come from `Game1.Match`. Add one property for the two display names, which the web page sets and the desktop leaves as P1 / P2. Displayed names use only letters, digits, `_` and `#`, so the loaded font covers them.
   - Once the strip is in, make the HTML scoreboard visually hidden instead of deleting it. Screen readers and `MTile.Web/smoke/quick_match.py` read `qm-score`. Keep the small ranked / casual tag and its reason visible below the timer.
   - Calculate the occupied rectangles before drawing, and leave the bottom-right 360×46 points free for the browser buttons.
2. Give each side a dark ink backing, a simple ear or stripe emblem, and the player's name. Derive identity from the actual binding and seat. Verify the local P2 view and duplicate skins. Keep low-health warning colors independent of character identity.
3. Group `DrawBlockPickerHud`, `DrawBuildMetersHud` and `DrawBlocksRow` at bottom left, whichever seat the local player has. Reuse the five keys, spike glyph, seed picker, counts and affordability logic. Sample the active biome's material texture where available, with a flat-color fallback. Mark selection with an ink edge and a bright inner outline. Keep unselected slots legible.
4. Measure labels with the loaded font. Try **Reserve** for `Build` and **Ready** for `BuildMove`. The second meter represents immediately available working capacity. Compare against the review's alternative **Flow** in a short playtest. Keep both label rows at least one font line apart. In narrow windows, stack the meters under the slots before shortening the words.
5. Check debug text, match score, stock indicators, tutorial prompts and network messages for overlaps. Recalculate after resize. Keep the text on dark backing across both bright and dark scenery.

### 6C. Keep building and hand charging distinct

The hand marks contract. The terrain ring expands. Give them a shared amber-to-white peak cue while preserving each mechanic's own timing.

1. Keep `DrawAvalancheCharge` at the screen pointer with its firing threshold, peak ring and overhold indication. Continue reading [BuildMeters](../Character/Action/BuildMeters.cs) for the 2.0 s terrain ramp. Keep the spike cooldown separate.
2. In [Character/Action/BuildActions.cs](../Character/Action/BuildActions.cs) → `BlockPaintAction.Telegraph`, the filled rectangles show `vars.BallPos`, the smoothed brush position. The brush can lag behind the pointer. Replace the rectangles with a small hollow marker at the brush position. For a discrete tile target, use short open corners on the affected cell. Avoid snapping a continuously moving brush to the pointer.
3. Drag slowly, then flick across multiple cells. Verify it is possible to tell where the brush is, which tile will change, and whether the release threshold has been crossed. Repeat with thorns and the seed bar.

## 7. Give the website the same palette

The lobby, loading screen and in-match overlays are a cold navy with light-blue accents. The game is warm ink, linen and bark. Players cross between them every match, and the result panel sits directly on top of the island, so the mismatch is visible in play.

The styles live in two places: a `<style>` block at the end of [Index.razor](../MTile.Web/Pages/Index.razor) and another in [index.html](../MTile.Web/wwwroot/index.html) for the loading screen. Between them they hard-code 89 different hex colors. Changing them one at a time would drift again, so start with shared tokens.

### 7A. One set of tokens

1. Add `MTile.Web/wwwroot/mtile-theme.css` with the variables below and link it from `index.html` before the loading-screen styles. Both the loading screen and the Razor page can then use it.
2. Replace every hard-coded color in the two style blocks with a variable. Keep all class names and element ids. The browser tests and the in-game input handling depend on them.
3. Do this as a change with no layout edits, then review it on its own.

| Token | Value | Use | Contrast |
|---|---|---|---|
| `--ink-900` | `#1B1512` | Page background, text on honey | 7.7 on honey |
| `--ink-800` | `#2A211B` | Panels, cards, overlays | |
| `--ink-700` | `#382C24` | Raised controls: buttons, inputs, key caps | |
| `--line` | `#6B5745` | Decorative dividers and card edges | 2.3 on panel |
| `--line-strong` | `#8A7259` | Edges of buttons, inputs and selectable cards | 3.5 on panel |
| `--linen` | `#E5D6AE` | Main text | 10.9 on panel |
| `--linen-dim` | `#B5A582` | Hints and secondary text | 6.5 on panel |
| `--honey` | `#D99E39` | Primary action, selection, focus, countdown | 6.7 on panel |
| `--honey-hi` | `#E6B154` | Hover on the primary action | 9.3 with ink text |
| `--madder` | `#A14C37` | Fills and edges for errors and danger | linen text only at large sizes (4.0) |
| `--madder-hi` | `#E08A70` | Error and warning text, duel tag | 6.0 on panel |
| `--slate-hi` | `#9DB6CB` | Versus tag, information | 7.5 on panel |
| `--moss` | `#A9BF7A` | Good connection, co-op tag, agreement | 7.8 on panel |

Ink, linen, madder and honey are the section 6 swatches. The others are lighter or darker relatives, added because madder (2.7) and slate are too dark to use as text on a panel. Normal text needs at least 4.5, and the edge of a control needs at least 3. Don't go dimmer than `--linen-dim` for text.

### 7B. What each color means

- **Honey means "this one".** Use it for one primary button per screen, the selected stage, keyboard focus and the countdown. In the game it marks stored energy and the selected block, so the meaning carries over. Nothing decorative is honey.
- **White stays rare.** In play it is reserved for perfect timing and impact. On the site, use linen instead.
- **Madder and slate are also player identities** (rabbit and badger). An error must never rely on red alone: keep the heading and the sentence.
- **The connection dot** uses moss, honey and madder, and always keeps its text (`42 ms · P2P`).

| Element | Today | Change to |
|---|---|---|
| Page background | Navy radial gradient | `--ink-900`, with a faint linen glow behind the title |
| Headings (`h2`, `h3`) | Light blue capitals | Linen, with a short honey rule beneath |
| Quick Match, Rematch | Blue fill, white text | Honey fill, `--ink-900` text |
| Host, Join, Play a bot | Dark blue | `--ink-700` fill, linen text, `--line-strong` edge |
| Quiet buttons | Grey-blue outline | No fill, `--linen-dim` text, underline on hover |
| Delete account | Crimson | `--ink-800` fill, `--madder` edge, `--madder-hi` text |
| Selected stage | Blue gradient and glow | `--ink-700` fill, 2-point honey edge, small check mark |
| Tags | Ochre, blue, green | Slate for versus, madder for duel, moss for co-op, linen outline for ranked |
| Room code, countdown | Light blue | Honey |
| Spinner | Blue ring | Four-point glint in honey, the same shape as the charge cue in 2A |
| Result panel | Navy card | `--ink-800` at 94%, linen edge. Headline in honey for a win, linen for a loss or draw |
| Overlay backdrop | Blue-black, blurred | `rgba(27, 21, 18, 0.72)`, so the island stays recognizable behind the result |
| Browser buttons in a match | Navy glass | Same ink backing and corner radius as the canvas HUD |

### 7C. Shape, art and type

1. Use a 4-point corner radius everywhere instead of the current mix of 4 to 10, and replace blurred blue shadows with a plain 2-point ink edge. The result should look cut out and inked, like the characters.
2. Put a dim strip of the game's own trees along the bottom of the lobby, behind the panel. Use the small tree images the game already downloads, at about 20% strength and tinted toward ink. Hide the strip on narrow screens. Text always sits on a solid panel, never directly on the art.
3. Show the rabbit and badger heads beside the two names on the result panel and the "Opponent found" card. Derive them from the actual skins, as in 6B.
4. Keep the system font for now. If a display face is added later, use it only for the title and headings, with a license that allows web and game use, and use the same one for the canvas HUD.

### 7D. The game menu

**Built 16 December 2026**, except the Garden background, which waits for section 3. Until then one dim tree stands at the right. Markup is in `MTile.Web/Pages/Index.razor`, logic in `Index.Menu.cs`.

**Agreed 16 December 2026.** Aim: a stranger who opens the link is in a fight within about 30 seconds. The page should feel like a game's title screen, not a launcher.

```text
 MTILE                                  alice · 1020 · 4-2

   ▶ QUICK MATCH      find an opponent, warm up on a bot
     PLAY A BOT       pick a difficulty
     PLAY A FRIEND    browse rooms, or open your own
     EXPLORE          solo and co-op stages

     Settings · Controls
```

1. **Order.** Quick Match leads. The tutorial is not linked anywhere until it is in better shape. New players get the Controls sheet and the easiest bot instead.
2. **Account** is one line: name, rating, record. Rename, Sign out and Delete account sit behind it, with Delete apart from Sign out.
3. The manual copy/paste connection is folded away at the bottom of Play a Friend, the full bot list is the Opponent choice in Explore, and the build number is in Settings. `?stage=` and `?room=` links keep working and skip the menu.
4. **Keyboard.** Up / Down moves, Enter selects, Esc goes back. Use real buttons so this and screen readers share one path.

**Background.** The live Garden stage with a tree in it, fairly zoomed in, behind the menu.

- Garden has no tree today, so add one to a menu-only variant. Do not change the Garden that people fight on.
- The menu must appear before the game has finished loading. Start on `--ink-900` and fade the stage in when it is ready. Never block a button on it.
- Keep the menu on a solid panel at the left and the tree in the right half. Hide the HUD, cursor and combat sounds. Suppress input to the stage.
- Draw a still frame when reduced motion is on, and drop to one if the menu cannot hold its frame rate.
- `Game1.BeginMatch` already swaps stages in place, so starting a game from the menu does not need a page reload. Returning to the menu should use the same path.

### 7E. Rooms

**Built 16 December 2026** (`wwwroot/rooms.js`, `lobby/{uid}` in `firestore.rules`). Browser test: `MTile.Web/smoke/rooms.py`.

Play a Friend opens a room list.

| Part | Behavior |
|---|---|
| Row | Host name, stage, a lock if it needs a code, and Join |
| Create | Choose the stage and whether to require a code. Guests may host and appear by their guest name |
| Enter a code | Always visible at the top, for invite links and locked rooms |
| Empty list | "No open rooms", with Open a room directly below |

1. **Keep listings apart from connection data.** An offer blob contains the host's IP address, and Firestore returns whole documents from a list. Add a small `lobby/{uid}` document holding only name, stage, locked, build and a heartbeat. `rooms/` stays unlistable.
2. **Open room.** The joiner claims the listing, as Quick Match claims a ticket, and the host then creates a private room addressed to that player. The IP address goes to one person who pressed Join, not to everyone browsing.
3. **Locked room.** The code is the room's existing secret id. The listing says only that the room is locked. The joiner types the code and uses today's invite flow, so no password is stored or checked. Show the code to the host with a copy-link button.
4. **Keep it clean.** One listing per player, deleted on close or start, hidden after 30 seconds without a heartbeat, and deletable by anyone after two minutes. Read at most 20 at a time, refresh every few seconds only while the list is open, and hide rooms running another build. A guest who backs out keeps the claim and can join again.
5. Room games are casual: no record or rating change, whatever the stage.
6. This needs new security rules and emulator tests beside the existing ones in `MTile.Web/firebase-tests/`. The site must work, without the list, until the new rules are published.

### 7F. Esc, pause and settings

**Built 16 December 2026**, except screen shake and reduced flashes, which wait for section 5.

| Where | Esc does |
|---|---|
| Solo, bot game, warm-up | Opens the menu and pauses the simulation |
| Online match | Opens the same menu while the match keeps running, with a "Match still running" line. Local input is released, not left held |
| Warm-up, when an opponent is found | The menu closes and the match countdown takes over |

The menu offers **Resume, Settings, Controls, Leave**. Esc again resumes. Leaving an online match asks once. The page sets `Game1.Paused`, which stops stepping and discards the elapsed time so the game doesn't jump forward on resume. It has no effect online.

| Setting | Default |
|---|---|
| Volume | 70% |
| Mute | Off. `M` still toggles it |
| Sharp rendering | On |
| Screen shake | 100%, adjustable to 0 |
| Reduced flashes | Off, or on when the system asks for reduced motion |

- Remember settings in `localStorage`. They are never sent anywhere or read by the simulation.
- The slider is squared (`Audio/AudioVolume.cs`), because a straight scale bunches all the useful change at the bottom. 70% equals the old fixed loudness. It still needs a listening check.
- There is one slider because the game has only effects. Add a second when there is music or menu sound.

### 7G. Words on the site

Player-facing text was rewritten on 16 December 2026. Hold new text to the same rules.

- Say only what the player needs to choose or act. If a label is clear, it needs no description and no hover tip.
- No taglines, no selling, no explaining how the site works inside (WebRTC, peers, blobs, builds). Technical detail goes to the console.
- Errors say what happened and what to do next, in one or two short sentences.
- No dashes joining clauses, no "X & Y" blurbs, no reassurance.
- Bot lists show names only.

### 7H. Check

- Text and control contrast against the table above, with one grayscale screenshot of the menu, result panel and an error.
- Tab through the whole menu. The honey focus ring must be visible on every control, including on the honey button, where it needs an ink gap.
- Menu, searching, warm-up, countdown, scoreboard, win, loss, draw, disconnect and desync screens at 1100×800, 1920×1080 and a 420-point-wide window.
- With reduced motion turned on, the spinner fades instead of turning.
- Two browsers: open room, locked room with a wrong and a right code, host leaves before the join, and two people joining at once.
- Esc during a solo game, a warm-up and an online match. The online opponent must see no stall.
- Re-run `web_smoke.py`, `pvp_move.py` and `quick_match.py` from [MTile.Web/smoke](../MTile.Web/smoke/README.md).

**Pass when** a screenshot of the lobby, one of the match and one of the result panel look like three screens of the same game.

## Capture and verification

### Capture a comparable set

Run these commands from the repository root. The desktop game and demo strips require a graphical session. Use a fresh output directory for each pass.

```sh
dotnet build MTile.Demo/MTile.Demo.csproj
shots=$(mktemp -d)
echo "$shots"
dotnet run --project MTile.Demo --no-build -- --scenario charge --usebind rabbit --strip "$shots/charge.png" --start 8 --end 92 --frames 22 --columns 6 --size 240
dotnet run --project MTile.Demo --no-build -- --scenario stab --usebind rabbit --strip "$shots/release.png" --start 46 --end 63 --frames 18 --columns 6 --size 240
dotnet run --project MTile.Demo --no-build -- --scenario jump-run --usebind rabbit --strip "$shots/jump.png" --start 36 --end 90 --frames 19 --columns 5 --size 240
dotnet run --project MTile.Demo --no-build -- --scenario run-turn --usebind badger --strip "$shots/turn.png" --start 84 --end 101 --frames 18 --columns 6 --size 240
dotnet run --project MTile.Desktop
```

The [strip exporter](../MTile.Demo/STRIPS.md) is for poses. Its `stab` scenario presses at frame 10 and releases at 50, an early release. The review's 93–94 comparison used a different scripted hold. For a perfect release, hold in the game until the glint and swipe. Also try `charge-run`, `charge-air`, `stab-run`, `stab-up`, `stab-down`, `stairs` and `--facing -1`.

For effects, inspect live desktop rendering. Use **F12** for a still, **F7** or **.** to step and **Ctrl+S** outside creative mode to save a match. Replay with `dotnet run --project MTile.Desktop -- --replay Takes/match_<stamp>.mreplay` using the saved filename. Check the replay checksum message. **Ctrl+P** is useful for pose inspection but the scrubber skips the live glow and attachment passes. Check flash duration at normal speed too, since rendered-time effects can decay during stepping.

### Regression tests

Use the existing suites as a baseline. These commands are for the implementation pass.

```sh
dotnet test MTile.Tests/MTile.Tests.csproj --filter 'FullyQualifiedName~RecoveryTransitionTests|FullyQualifiedName~ActionOverlayTests|FullyQualifiedName~ClipBindingTests|FullyQualifiedName~AnimSeamlessContinuityTests|FullyQualifiedName~JumpUnderCeilingTests'
dotnet test MTile.Tests/MTile.Tests.csproj --filter 'FullyQualifiedName~InputParserGestureTests|FullyQualifiedName~BlockChargeTests|FullyQualifiedName~HitFlashTests|FullyQualifiedName~CombatHitFeelOverhaulTests|FullyQualifiedName~KoAndHudCombatFeedbackTests|FullyQualifiedName~TelegraphListTests'
```

Add focused checks alongside each change.

- **Charge** — cover just before, exactly at and just after both timing boundaries, a prolonged hold, cancellation and independent players. Assert that the cue is absent outside charging and the old rectangle is gone.
- **Pose continuity** — log the planted foot, hand and chest angle for the final held tick and first six attack ticks. Compare against the corresponding uncharged attack. Assert the first charged pose stays closer to the outgoing brace than to the old upright key and that the transition ends before contact. Test both facings and a fresh hit.
- **Shared view** — compute the visible world width at several window sizes and display scales on a versus stage, and confirm it is the same up to 16:9.
- **Camera and cursor** — hold the screen pointer fixed through a pan, resize and opponent jump. Check zero visual trail and no new gesture caused by camera movement. Verify screen-to-world round trips without shake and local P2 tracking.
- **Effects and HUD** — verify repeated hit stamps do not restart flashes, consecutive real hits still register, and no stale tip connects across a flip. Check shake, health ghosts and both material bars after a KO.
- **Final visual review** — compare desktop and web at a small window, a wide window and high DPI. Save a full duel frame and tight crops for buildup, perfect, overhold, release, jump, landing, miss, body contact and terrain break. Check the face, the supporting foot and the main action in that order. Include one grayscale view and one full-speed clip without audio.
