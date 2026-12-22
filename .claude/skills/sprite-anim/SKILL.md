---
name: sprite-anim
description: >-
  Use when asked to generate/draft an animation clip from a description ("make a
  heavy overhead slash", "draft a better air hammer") for any MTile rig. An image
  model (GPT via codex) draws the move as an 8-frame colour-coded stick sheet with
  dots at hands, feet, blade tip, hip and neck; code detects those joints, a
  hard-masked solver fills the rest, you fix only flagged frames by editing JSON,
  then the draft is assembled (moving com, GPT's timing) into SkeletonDrafts/<rig>/
  and verified in-engine. You never author joint angles yourself. Wiring the clip
  into the game is out of scope.
allowed-tools: [Read, Write, Edit, Bash, Glob, Grep]
shell: bash
---

# sprite-anim: one-shot animation drafts

Code: `scripts/sprite_pose/` (`sprite_anim.py` is the CLI). Design + history:
`Plans/SPRITE_ANIM_SKILL_PLAN.md`, `scripts/sprite_pose/README.md`.

**Setup (once per checkout), from the repo root:**
```bash
python3 -m venv .probe/venv && .probe/venv/bin/pip install pillow numpy scipy
dotnet build MTile.Probe && dotnet build MTile.Demo        # verify needs both
```
Skip the builds when `MTile.Probe/bin/Debug/net8.0/MTile.Probe.dll` already exists — never
rebuild while other agents may be running `verify`.
Run every command from the repo root and type the CLI out in full each time
(`.probe/venv/bin/python scripts/sprite_pose/sprite_anim.py ...`): the worktree command guard
refuses a command whose name comes from a shell variable (`SA=...; $SA refs ...`), and it may refuse a
long inline `python - <<EOF` heredoc, so put throwaway helpers in a script file under the job's
tmp dir. A run lives in `.probe/sprite/NAME/` (gitignored).

## Budget — read first

Luna image calls are cheap: about 16 per task is fine, including regenerations that
improve the result. Ask the user before going past that. `gen` makes **exactly one**
`codex exec -m gpt-6-luna` call and caches the image as `sheet.png`; never loop it.
Fix a few bad frames in `state.json`; regenerate when the sheet is unusable as a whole
(wrong move, broken format in most frames). The allowance is for luna only: with any other
model, regenerate at most once per clip without asking.

## The workflow

**0. Read the action first.** Find the clip's ActionState (`Type` in
`SkeletonStates/<rig>/<clip>.json`; classes in `Character/Action/`, timings in its `FrameData.cs`) and note:
- grounded or airborne (`RequireAir`) → `--airborne` at assemble;
- `Duration` → `--duration`;
- the hitbox window (start frame / active frames at 60 fps) as a phase range;
- whether it drives `AnimationProgress` (`TimeInState / Duration` → a one-shot clip, no
  `--loop`) or declines it (needs a looping clip).
With N evenly spaced keys, key k sits at phase (k-1)/(N-1); pick `--keep` (1-based sheet
frames, e.g. `--keep 2-8`) so the impact frame lands inside the hit window. Put the
anticipation / impact / follow-through beats into the `gen` description to match.

**1. refs** — the inputs GPT gets, all rendered from the rig by code:
```bash
.probe/venv/bin/python scripts/sprite_pose/sprite_anim.py refs --run NAME --rig biped --from backup:idle@0 --weapon \
         --markers ends_torso --example backup:groundslash3
```
- `--from CLIP@T` is the start pose (`idle@0` = live pool, `backup:idle@0` = the
  pre-wipe tarball; the live library may be rest-pose stubs).
- `--weapon` draws a violet blade from the near hand (decoded into a `knife` bone). Omit it
  for unarmed moves.
- `--markers ends_torso` is the tested format: filled dots at each hand and foot (in the
  lower bone's colour), a violet blade-tip dot, a **pink hip dot** and a **brown neck dot**.
  Elbows/knees get no dot (read from where two stroke colours meet).
- `--example CLIP` renders a DIFFERENT authored move in the exact format as `example.png`;
  GPT copies the style from it. Always pass one; for unarmed moves pick an unarmed clip
  (`backup:pulse` worked for the air hammer).

**2. gen** — one GPT call, 8 frames on a 4×2 grid:
```bash
.probe/venv/bin/python scripts/sprite_pose/sprite_anim.py gen --run NAME --frames 8 --move "<description>"
```
**Gemini backend.** `--model-backend gemini` (or env `SPRITE_ANIM_BACKEND=gemini`) draws the
sheet with Gemini instead of luna: one `agy -p` call (model `--gemini-model`, default
`gemini-4-neon-high`) told to relay the same prompt + refs to its image-generator subagent and save
`gemini_K.png` in the run dir, which becomes `sheet.png`. One call, cached; the luna allowance doesn't apply. Used
for `upswipe` / `backswipe` (2026-12-20): both sheets came back in the 4×2 format, all dots present.

Write the move like a director: anticipation, the strike, follow-through, what legs and
torso do. Add "the far arm only moves a little for balance" and, for attacks, "end at
the follow-through — do NOT return to the starting pose". For airborne moves (assemble them with `--airborne`) say the feet
never touch the ground line. Then LOOK at `sheet.png`: 4×2 grid, legend colours, the dots
present, the move readable and with impact.

**3. detect** — the drawn dots become FIXED joints in `state.json`:
```bash
.probe/venv/bin/python scripts/sprite_pose/sprite_anim.py detect --run NAME          # -> state.json, joints_review.png
```
Expect "11 joints found" per frame (10 without `--weapon`). Look at `joints_review.png`:
every label should sit on its dot / stroke junction.

**4. solve** — fixed values are kept exactly, only free values are optimised (per frame,
warm-started from the previous one):
```bash
.probe/venv/bin/python scripts/sprite_pose/sprite_anim.py solve --run NAME           # -> state.json (solved), decoded.json, decode_overlay.png
```
Read `decode_overlay.png` for EVERY frame (fitted rig in black over GPT's drawing), not
just flagged ones. The overlay draws the sheet's calibrated proportions (`run.json`
`lengths`, kept across re-solves; `solve --recalibrate` recomputes them); the clip plays on
the rig's true lengths, so foot contact is judged from the digest and `playback.gif`, not
the overlay.

**5. Fix flagged frames — the agent's job.** Edit `.probe/sprite/NAME/state.json`, then
re-solve only those frames: `.probe/venv/bin/python scripts/sprite_pose/sprite_anim.py solve --run NAME --frames 3,5`. The file is `{"frames": {"1": {...}, "2": {...}}}` (string keys = 1-based sheet frames);
one frame's state:
```json
{"root":  {"pos": [212, 245], "fixed": true},
 "bones": {"arm_r_upper": {"tip": [270, 230], "fixed": ["tip"]},
           "arm_r_lower": {"rot": -0.4, "stretch": 0.8},
           "leg_l_upper": {"hidden": true}},
 "knife": {"tip": [366, 422], "fixed": ["tip"]},
 "reject": false}
```
A bone's key is its TIP (`arm_r_upper` = near elbow, `arm_r_lower` = near hand,
`leg_*_upper` = knee, `leg_*_lower` = foot, `chest` = neck; `root` = hip; `_r` = near,
`_l` = far). Allowed edits, each with a stated reason (add a `"note"`):
- **move a mark**: set `tip` to the right pixel. Read pixel coordinates off `cells/NN.png`
  only — `joints_review.png` is ~1.9× (not exactly 2×) and image viewers downscale it again;
- **free a mark**: remove `"fixed"` — the solver then places that joint by IK (use it when
  a mark is right but GPT drew that bone out of proportion);
- **hidden**: `"hidden": true` for a bone with no usable pixels (stays smooth with its
  neighbours);
- **fix a rotation/stretch** only when you're certain of it (e.g. a forearm pointing at
  the camera → `"stretch": 0.5, "fixed": ["stretch"]`);
- **reject** the frame (`"reject": true`) when it is unusable — its neighbours carry the pose.

**Limb drawn in the wrong colour.** GPT sometimes draws both upper arms (or thighs) in one
colour; `detect` then misses that elbow/knee and the solver guesses. Find the junction where
the two stroke colours meet in `cells/NN.png` and set that bone's `tip` there, with a note.

**Blade tip.** `detect` reports 11 joints but `solve` says `fixed 10`: the blade-tip dot sets
the knife's direction, not its length (the rig's knife length is used), so the black blade
may run past the violet dot in the overlay. That's expected.

**Elbow drawn bent backwards.** GPT often draws the far elbow flared behind the arm (a 3D
pose flattened into 2D), which reads as a hyperextended elbow → `joint_limit` on the forearm.
Freeing the elbow mark does NOT fix it: the solve is warm-started and stays on the illegal
side. Instead MOVE the elbow mark to its mirror image across the shoulder-to-hand line (for a
clasped two-hand pose, near the other elbow), with a note. One round is usually enough.

Flags: `conflict` — a fixed mark is impossible for that bone (too far/near: a misplaced
mark, or GPT drew the bone out of proportion → free it); `joint_limit` — an elbow/knee
outside its range (elbow range -2.6..+0.9, so authored start poses pass; on an
elbow see "Elbow drawn bent backwards" above); `poor_fit` — a free bone far off its stroke; `jump` — a bone flipped
since the previous frame.

**Rules for the loop (don't chase numbers):** there is no score to optimise. A frame is
done when its overlay matches the drawing and it has no flags. At most two edit rounds per
frame, then reject it. Never pin a joint onto a GPT drawing error just to make it fit —
the clip should show the pose GPT *meant*.

**6. assemble** — the clip:
```bash
.probe/venv/bin/python scripts/sprite_pose/sprite_anim.py assemble --run NAME --duration S [--loop] [--contacts]
```
Defaults: every frame becomes an evenly spaced key (GPT's timing); light temporal smoothing
(`--no-smooth` to skip); a **moving com** — `Motion: Track` + per-key `body_path` (the hip
measured against the planted foot) + ground guide, with the per-key `com` anchor sinking
crouches (`--no-motion` for a stationary clip). Also automatic: **stretch renormalisation**
(GPT draws the torso at ~0.6-0.8 and forearms/shins at ~0.8 in every frame — a style, not
foreshortening — so each bone's Stretch is divided by its sheet-typical value; printed as
`stretch renormalised`), and for grounded clips **planted-feet levelling** (frames where the
drawing plants both feet get leg IK so both soles share one floor on the true-length rig).

**DIP lines.** Angle interpolation between two keys far apart in shoulder angle can swing the
hand/blade through the body (the blade dipping under the feet mid-thrust). assemble prints
`DIP keys K-K+1` for every interval where the near hand or blade tip strays outside its two
keys. Judge it against the drawing: a slash sweeping through that arc is right — leave it; a
thrust, poke or stab meant a straight path — re-assemble with `--straighten K-K+1` (adds an
IK in-between with the hand on the straight line). DIP key numbers are clip keys (after
`--keep`), not sheet frames. Opt-ins:
`--airborne` for a move with no planted foot (air attacks, falls) — it implies `--no-motion
--no-ground`, since both the body_path and the com anchor measure against a planted foot (on
the air hammer they invented a 13-unit hip rise), and `verify` then marks the digest's
PLANTED/swing labels as meaningless; `--key-tol 0.12` (key
reduction), `--steep-limit 7` (stretch intervals to satisfy the digest's STEEP rule),
`--keep A-B` (trim frames). Keys stay evenly spaced; to move the impact to a
target phase, trim with `--keep` or retime keys afterwards with Probe
(`dotnet run --project MTile.Probe -- retime <clip> <t> <newT>`) — don't add retiming here. Output: `.probe/sprite/NAME/NAME.json` and
`SkeletonDrafts/<rig>/NAME.json` (`Type: "Draft"`; outside `SkeletonStates/`, so no host
copies or loads it).

**Review the motion.** `assemble` writes `playback.gif` (left: GPT's frames, right: the
clip). A viewer shows only its first frame, so tile its frames into one PNG with a small
script saved under the run dir (`.probe/sprite/NAME/tmp/`) and look at the in-betweens too,
not just the keys.

**7. verify** — `.probe/venv/bin/python scripts/sprite_pose/sprite_anim.py verify --run NAME`: copies the clip into the pool as `zzdraft_NAME`
only for the command, runs Probe `digest` (→ `digest.txt`) and `motion` (→ `motion.txt`)
and MTile.Demo `--strip` (→ `engine_strip.png`, hip-pinned so travel isn't visible), then
deletes the copy. The strip briefly opens an MTile.Demo window; pass `--no-strip` when
the user doesn't want windows popping up (digest + motion still run). Pose flags (recurvatum etc.) must be 0. STEEP lines are informational —
that rule is calibrated for walk cycles, not attacks.

**8. report** — `.probe/venv/bin/python scripts/sprite_pose/sprite_anim.py report --run NAME` → `.probe/sprite/NAME/index.html`. Hand the user
that path, the number of GPT calls and agent edits, and your verdict.

## Out of scope (leave for the user)

Binding `Type` to an ActionState, `Region` (recommend `UpperBody` for attacks), promoting
into `SkeletonStates/<rig>/`, ClipBindingTests, attachment `FrameTimes`/trail tuning. Never
hand-edit joint angles in the clip to "improve" it (memory: no manual limb angles) — fix the
frame state, or regenerate.

## Known limits

- Tested on 5 ground slashes + a lunge + one airborne move (airhammer_v2) on `biped`;
  locomotion loops, other airborne moves and
  `biped_rabbit` are less proven (the rabbit's struts/feet hold the start pose; run Probe
  `bakeyaw` on strutted drafts).
- GPT's proportions vary between frames; `solve` reads a per-sheet proportion estimate, so a
  pose drawn very differently (a standing frame among lunges) can come out slightly short or
  long — check the first and last frames.
- `body_path` travel is what GPT drew relative to the planted foot (e.g. it may lunge by
  dropping the hips back instead of stepping forward).
- Older paths still in the CLI (`decode`, `joints`, `--markers dots|shapes|ends`) are the
  pre-dot workflow; use `detect` + `solve` with `ends_torso`.
