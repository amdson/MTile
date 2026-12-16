# Audio Sourcing & Audition Report (2026-12-02)

Companion to [`AUDIO_PLAN.md`](AUDIO_PLAN.md) (architecture) and [`AUDIO_ASSET_LIST.md`](AUDIO_ASSET_LIST.md) (gap checklist).
All local files in `Audio/candidates/` and `Audio/raw/` were probed and ear-verified by listening directly.
External packs are restricted to **CC0 / CC-BY / OGA-BY / Sonniss Royalty-Free Commercial** (zero BBC RemArc).

Sonic target: grounded, tactile, organic/earthy foley and crisp physical combat (matching `footstep_01/02.ogg`, `swing_heavy_01.ogg`, `dash_01.ogg`, `tile_break_01/02.ogg`, `clod_burst_01.ogg`) — no 8-bit/arcade synth boings, sci-fi lasers, comedic cartoon swoops, or adult male yells.

---

## A. Ready-to-Cut Local Picks (`Audio/candidates/` & `Audio/raw/`)

### Local candidate provenance & licenses
- **`Audio/candidates/swoshes/`** (`swosh-01..43.flac`): *Swish - bamboo stick weapon swhoshes* by `qubodup` (Iwan Gabovitch) — **CC0** (`https://opengameart.org/content/swish-bamboo-stick-weapon-swhoshes`).
- **`Audio/candidates/hits/`** (`hit01..37.mp3.flac`): *37 Hits/Punches* by `qubodup` — **CC0** (`https://opengameart.org/content/37-hitspunches`). Most files have 100–220 ms leading silence; `scripts/build-sfx.sh` trims them to ~230–350 ms active impacts.
- **`Audio/candidates/launches/`** (`flaunch`, `iceball`, `rlaunch`, `slimeball.wav`): Michel Baradari (`apollo-music.de`, OpenGameArt) — **CC-BY 3.0**.
- **`Audio/candidates/laser_blast/rock_breaking.flac`** (`rock_breaking.ogg` & `rock_explosion.ogg` are identical re-encodes): *rock_breaking* (Yo Frankie! / Blender Foundation) — **CC-BY 3.0** (`https://opengameart.org/content/rockbreaking`).
- **`Audio/candidates/monster_sfx_pack/` & `Monster-Sounds-Volume-2/`**: No license file inside either folder — verify download provenance before shipping.
- **`Audio/raw/guard_parry/` & `guard_block/`**: In-house synth (`scripts/gen-guard-sfx.py`).

### Mapped drop-in picks by `SoundKind`

| SoundKind | Recommended Local Picks | Raw / Active Dur | Ear-Verified Notes & Trim Recipe |
|---|---|---|---|
| **`hit_connect`** (replace wood-break `04`, unify timbre) | `Audio/candidates/hits/hit19.mp3.flac`, `hit23.mp3.flac`, `hit24.mp3.flac`, `hit25.mp3.flac`, `hit31.mp3.flac`, `hit33.mp3.flac` *(heavy bonus: `hit35`, `hit36.mp3.flac`)* | Raw 0.73–1.18 s → **0.25–0.48 s** | Cohesive, meaty physical melee thwacks with crisp attack and solid body. Trim leading 100–160 ms silence and fade tail around 320–380 ms. Use `hit35`/`hit36` if splitting a heavy-connect layer. |
| **`swing`** (replace tiny 66 ms `01/02` flicks) | `Audio/candidates/swoshes/swosh-01.flac`, `swosh-02.flac`, `swosh-06.flac`, `swosh-09.flac`, `swosh-10.flac` | **0.19–0.30 s** | Crisp, agile blade/staff air-cuts with real body. Ready for `build-sfx.sh`. |
| **`dash_slash`** (replace 1.48 s cartoon swoop) | `Audio/candidates/swoshes/swosh-17.flac` *(top)*, `swosh-40.flac` *(alt)* | Active **0.20–0.23 s** | Razor-sharp high-velocity piercing whip-slash (`swosh-17`); `swosh-40` is slightly fuller. |
| **`stab`** (distinct tight thrust) | Keep `Assets/Sounds/stab_01.ogg` (`swosh-04.flac`) + add `Audio/candidates/swoshes/swosh-12.flac` | Active **0.14–0.25 s** | Tight, focused forward thrust — narrower and snappier than `swing_heavy`. |
| **`whip_kick`** (distinct crisp whip-snap) | `Audio/candidates/swoshes/swosh-08.flac` *(optional snap layer: `hits/hit16.mp3.flac`)* | Active **0.12 s** | Fast percussive snap-whoosh, distinct from light slash and heavy hammer. |
| **`air_hammer`** (replace 110 ms `pft`) | `Audio/candidates/swoshes/swosh-43.flac` *(top)*, `swosh-42.flac`, `swosh-03.flac`, `swosh-20.flac` | **0.41–0.58 s** | Thick, bassy, muscular downward hammer air-displacement (`swosh-43` massive peak; `swosh-03` deepest). |
| **`swing_heavy`** (expand existing 1 clip) | Keep `Assets/Sounds/swing_heavy_01.ogg` + add `Audio/candidates/swoshes/swosh-05.flac`, `swosh-13.flac`, `swosh-36.flac` | **0.38–0.58 s** | Broad, low-mid sweeping whooshes that sit beside `swing_heavy_01.ogg`. |
| **`dash`** (replace plastic-tube `dash_02.ogg`) | Keep `Assets/Sounds/dash_01.ogg` (`swosh-22.flac`) + add `Audio/candidates/swoshes/swosh-11.flac`, `swosh-18.flac` | **0.32 s** (active 0.20 s) | Direct sonic siblings to `dash_01.ogg` — clean wind bursts, zero tube resonance. |
| **`throw`** (grab throw / orb toss) | `Audio/candidates/swoshes/swosh-25.flac`, `swosh-26.flac` *(heavy alt: `launches/flaunch.wav`)* | **0.26–0.43 s** | Clean organic toss whooshes. *(Note: `swosh-27.flac` at 0.21 s is also a soft air-puff usable for `double_jump`.)* |
| **`eruption`** (replace 4.7 s `01`, sci-fi `02/03`, 3.5 s `07`) | Keep `eruption_04.ogg`, `eruption_05.ogg`, `eruption_06.ogg` + slice `Audio/candidates/laser_blast/rock_breaking.flac` (`0.00–1.40 s`, fade out `0.95–1.40 s`) | **0.89–1.40 s** | Grounded seismic blasts + boulder rubble eruption, zero sci-fi. |
| **`tile_break`** (extra stone crumble) | Slice `Audio/candidates/laser_blast/rock_breaking.flac` (`1.55–2.35 s`, fade in 0.03 s, out 0.25 s) | **0.80 s** | Tumbling stone rubble variant alongside `tile_break_01/02.ogg`. Still needs external material sets for dirt/sand/foam. |
| **`guard_block`** (replace synth `gen-guard-sfx.py`) | `Audio/candidates/hits/hit20.mp3.flac`, `hit21.mp3.flac`, `hit27.mp3.flac`, `hit28.mp3.flac`, `hit29.mp3.flac` | Active **0.22–0.35 s** | Deep, solid padded leather/wood thuds — immediate upgrade over hollow synth woodblocks. |
| **`guard_parry`** (interim upgrade) | `Audio/raw/guard_parry/guard_parry_01..03.wav` | **0.70 s** | Much fuller/brighter harmonic bell ring than current thin `guard_parry_01.ogg`; good interim parry (or `sweet_spot_ping`!) until layered with real steel clash below. |
| **Plants** (`spitter`, `siege_pod`, `snapper`) | `launches/slimeball.wav` (`spitter` shot), `launches/flaunch.wav` (`siege_pod` launch), `hits/hit12`/`hit13.mp3.flac` (`snapper` transient) | **0.20–0.69 s** | `slimeball.wav` is an organic wet squelch-pop; `flaunch.wav` is a warm heavy pneumatic thump-whoosh. |
| **Enemies** (hurt / telegraph — verify pack license first) | `Monster-Sounds-Volume-2/Monster-1..3.wav` (telegraph), `Monster-4..8.wav` (hurt); `monster_sfx_pack/monster-2,3,5,7.wav` (brute hurt) | **0.28–0.88 s** | Sharp feral/predator hisses & snaps. **Skip** `monster-9..18.wav` (cartoon frogs) and `monster-4,6,9,10.wav` (cheesy bedroom-mic male yells). |

---

## B. Verified External Anchor Packs (Download These First)

1. **Kenney — *Impact Sounds*** (**CC0**, ~130 clips) — `https://kenney.nl/assets/impact-sounds`
   - Covers `terrain_strike`, `clank_metal`, `guard_block`, `land`, `tile_place`, `plate`, `crystal`.
2. **Kenney — *RPG Audio* & *Interface Sounds*** (**CC0**) — `https://kenney.nl/assets/rpg-audio`, `https://kenney.nl/assets/interface-sounds`
   - Covers `jump` / `wall_jump` / `ledge_grab` / `climb_effort` (`cloth1..4`), `peel_tension` (`creak1..3`), `door`, `meter_empty`, `checkpoint`.
3. **`rubberduck` — *75 CC0 Breaking / Falling / Hit SFX*, *100 CC0 SFX*, *80 CC0 RPG SFX*** (**CC0**)
   - `https://opengameart.org/content/75-cc0-breaking-falling-hit-sfx`
   - `https://opengameart.org/content/100-cc0-sfx`
   - `https://opengameart.org/content/80-cc0-rpg-sfx`
   - Covers `tile_break`, `tile_place`, `land`, `terrain_strike`, `clank_metal`, `peel_snap`, `door`/`plate`.
4. **StarNinjas — *20 Sword Sound Effects (Attacks and Clashes)* & *10 Impact/Shield Blocks*** (**CC0**)
   - `https://opengameart.org/content/20-sword-sword-sound-effects-attacks-and-clashes`
   - `https://opengameart.org/content/10-impactshield-blocks`
   - Covers real steel `guard_parry`, `clank_metal`, `guard_block`, `terrain_strike`.
5. **Blender Foundation / `lamoot` — *Bone, Fall, Ledge Climbing, Impact (Yo Frankie!)*** (**CC-BY 3.0**)
   - `https://opengameart.org/content/bone-fall-ledge-climbing-impact-yo-frankie`
   - Covers `ledge_grab`, `climb_effort`, cohesive `land` body thuds.
6. **Natural Ground Footstep/Material Packs (OGA)**
   - *Fantozzi's Footsteps: Grass, Sand, Stone* (**CC0**): `https://opengameart.org/content/fantozzis-footsteps-grasssand-stone`
   - *Different Steps on Wood, Stone, Leaves, Gravel, and Mud* (**CC0**): `https://opengameart.org/content/different-steps-on-wood-stone-leaves-gravel-and-mud`
   - *Footsteps on Different Surfaces* (**CC-BY 3.0**): `https://opengameart.org/content/footsteps-on-different-surfaces`
   - Covers `footstep` (6–8 variants), `land`, `jump`/`wall_jump` scuff push-offs, `dirt`/`sand` breaks & `seed_plant`.
7. **Sonniss — *GDC Game Audio Bundles*** (**Royalty-Free Commercial, Free**) — `https://gdc.sonniss.com/`
   - Studio multi-take foley for continuous drags, pickaxe-on-stone, foam crushes, boot gravel skids, cloth parkour, wet squelches.

### Targeted Freesound CC0 & OGA Fills

| SoundKind | Clip / Pack | Author | License | URL / Notes |
|---|---|---|---|---|
| **`wall_scrape`** (2–3 s seamless stone loop) | *Heavy Stone Scraping, Being Dragged* | `CheatinSloth` | **CC0** | `https://freesound.org/s/739196/` — slice steady 2.5 s core & equal-power crossfade loop. |
| **`ground_brace`** (gritty dirt/gravel skid) | *Dirt drag* (`782298`), *Grab Gravel 2.wav* (`567252`), *Rocks Sliding* (`400858`) | `C-V`, `iwanPlays`, `yatoimtop` | **CC0** | `https://freesound.org/people/C-V/sounds/782298/`, `https://freesound.org/people/iwanPlays/sounds/567252/`, `https://freesound.org/people/yatoimtop/sounds/400858/`. Keep rougher 250 Hz–3.5 kHz gravel texture so it stays distinct from brighter stone `wall_scrape`. *(Local prototype: `footstep_01.ogg` onset + high-passed pebble tail of `rock_breaking.flac` `2.60–3.25 s`.)* |
| **`clank_metal` / `guard_parry`** | *Sword Clash* | `loudernoises` | **CC0** | `https://freesound.org/s/334260/` |
| **`peel_snap` / `peel_tension`** | *dry branches cracking.aiff* (`SoundCollectah`), rope creaks | `SoundCollectah` | **CC0** | Freesound CC0 search (`dry branches cracking`, `rope creak`). |
| **`mass_land` / `shot_burst` / `seed_plant`** | *Mud Splat* | `Breviceps` | **CC0** | Freesound CC0 search (`Breviceps Mud Splat`, `hand digging dirt`). |
| **`door`** | *Stone Door* | `bonebrah` | Check OGA badge | `https://opengameart.org/content/stone-door` |

---

## C. Minimal DIY / Layering Recipes (Where Libraries Are Weak)

1. **Seamless loops (`wall_scrape`, `ground_brace`, `paint_hiss`, `peel_tension`)**: Slice a steady 2.0–2.5 s core from a real CC0 recording, split at the midpoint, swap halves, and apply a 250–400 ms equal-power crossfade (`ffmpeg acrossfade=d=0.3:c1=tri:c2=tri`) so loop wrap is click- and pulse-free.
2. **`charge` & `sweet_spot_ping`**: Synthesize `charge` as a subtle filtered resonant air/bowed-stone hum rising smoothly over 0.8–1.2 s; for `sweet_spot_ping`, shorten/high-pass `Audio/raw/guard_parry/guard_parry_01.wav` (~300 ms) or synthesize a crisp 2-harmonic steel-tine ping (~180 ms decay).
3. **`clank_blast`, `pulse`, `burst`**: Layer a metallic impact (Kenney/StarNinjas) + heavy punch (`hits/hit35.mp3.flac` or trimmed `eruption_04.ogg`) + subtle sub-drop (120→45 Hz over 220 ms).
4. **Organic movement (`jump`, `double_jump`, `wall_jump`, `climb_effort`)**: Layer Kenney RPG `cloth1..4` + a 90 ms boot/dirt push-off scuff (`Fantozzi` / `footstep_01`) for ground/wall jumps; pair `swoshes/swosh-27.flac` + light cloth for `double_jump`; use Yo Frankie! `ledge`/`climb` + quiet cloth scuff (no vocals) for climbs.
