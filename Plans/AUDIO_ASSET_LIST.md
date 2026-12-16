# Audio asset list — what to actually source

The **acquisition** companion to [`AUDIO_PLAN.md`](AUDIO_PLAN.md). That doc's §9 answers
*what sim state drives each sound*; this one answers *what files do we need, how many
variants, and what does it sound like*. Nothing here is implemented — this is a shopping
list, ordered so that the first tier alone makes the game feel alive.

## How to read the columns

- **Kind** — `loop` (level-triggered, needs a seamless sustain) or `one-shot`. From
  `AUDIO_PLAN.md` §2. This determines the *file*, not just the code: a loop must be
  loop-point clean, a one-shot must be transient-forward with no lead-in silence.
- **Var** — how many distinct variants to source. **This is the number people get wrong.**
  High-frequency events need 4–8 or they machine-gun by the fourth trigger; a sound that
  fires once per life needs 1. Round-robin + ±5% pitch jitter on top (render-side RNG,
  never anything the sim can see).
- **Len** — rough target duration after editing.

---

## TODO — gap audit (2026-12-02)

Every sound the game needs that is missing, broken, or placeholder, audited against
`Audio/GameAudio.cs`, `Audio/SoundKind.cs`, `Assets/Sounds/` (111 clips across 44 stems,
all verified by `ffprobe` and auditioned by ear — 100% licensed CC0/CC-BY recordings with
zero synthesized gameplay audio and zero untracked clips), and the current sim (including
plants, tutorial, clank, spikes, and the combat refactor). Supersedes the older tier
tables below where they overlap. Hook labels: *event* = a `PresentationKind` already
exists; *derivable* = readable off snapshotted sim state/stamps; *needs stamp* = needs a
small sim-side stamp or event first.

### Completed (2026-12-02)
- [x] **Laser blast** — removed orphaned `laser_blast_01.ogg` and `SoundKind.LaserBlast`.
- [x] **Throw** — stamped `CombatState.LastThrowFrame`, wired `GameAudio.Throw` (excluded from `HitConnect`), and built `throw_01..02.ogg` (`qubodup` CC0).
- [x] **Hit on enemy / object, enemy death & heavy hitstop boost** — wired `GameAudio.EntityHitsAndDeaths` off `Entity.HitGeneration` + `EnemyEntity.IsDead`/despawn (`enemy_death_01.ogg`, `rubberduck` CC0); `HitConnect` boosts gain and lowers pitch on heavy hitstop (`LastHitStopSeconds >= 0.08s`).
- [x] **Combat & movement wiring + real CC0/CC-BY clips** — wired `GuardRetaliate` (`guard_retaliate_01..03.ogg`, real steel blades), `Pulse` (`pulse_01.ogg`), `Burst` (`burst_01.ogg`), `GrabWhiff`, `GrabLatch`, `CrushDamage` (`crush_damage_01..03.ogg`, exposed `PlayerCharacter.LastCrushFrame`/`LastWavePinFrame`), `LedgeGrab` (`ledge_grab_01..02.ogg`, Yo Frankie!), `Tumble`, `WallJump`, `LedgeJump`, `WhipKick` (`whip_kick_01.ogg`), `ChargeLoop` (`charge_loop_01.ogg`, real CC0 `spell_fire_03` crossfaded loop), and `SweetSpotPing` (`sweet_spot_ping_01.ogg`, real CC0 `bell_01` trim).
- [x] **Terrain, building & tutorial wiring + real CC0/CC-BY clips** — wired `GroundBrace` (`ground_brace_01.ogg` + `Effects.BraceGravel`), `MassLand` (`mass_land_01..02.ogg`), `ShotBurst` (`shot_burst_01.ogg`), `EruptCharge` (`erupt_charge_01.ogg`, real `stone_door` crossfaded loop shaped across `Ramping`/`Peak`/`Overheld`), `PaintHiss` (`paint_hiss_01.ogg`), `PeelTension` (`peel_tension_01.ogg` riding `ActionVars.PeelStrain`), `PeelSnap` (`peel_snap_01.ogg` on `LobbedAreaProjectile` spawn), `TileBreak` per-material pitch/gain shaping off `TileType`, and `TutorialPlate` (`01..02`), `TutorialDoor` (`01`), `TutorialCrystal` (`01..03` + rejected-hit `ClankMetal`).
- [x] **Stride-phase footsteps** — `GameAudio.Footsteps` now syncs directly to `CharacterAnimator.State.Phase` (0.0 / 0.5 gait crossings, passed from `Game1.cs`), with headless distance-bucket fallback; expanded bank to 8 natural L/R Fantozzi CC0 steps (`footstep_01..08.ogg`).
- [x] **AudioMixer coalescing & policy fixes** — `AudioMixer` folds per-frame bursts past `SoundKinds.MaxPerFrame` into centroid + sublinear gain boost; fixed `Land` false positives (stairs/mantle/ledge/grab), `Swing` back-to-back chaining, and simultaneous `PlayerRespawn` dedup.
- [x] **Full external CC0/CC-BY clip refresh** — replaced `land` (`01..05` cohesive dry body thuds), `guard_parry` (`01..03` StarNinjas steel sword clashes), `clank_metal` (`01..03` StarNinjas blade clashes), `clank_blast` (`01..03` StarNinjas/rubberduck heavy impacts), `terrain_strike` (`01..04` rock/metal strike clinks, no longer duplicating `tile_break`), `tile_break` (`01..07` cohesive rock/rubble breaks, eliminating the last untracked placeholder), `tile_place` (`01..04` real stone thunks), `hit_connect` (`01..06`), `guard_block` (`01..05`), `swing` (`01..05`), `swing_heavy` (`01..04`), `stab` (`01..02`), `dash_slash` (`01..02`), `air_hammer` (`01..03`), `dash` (`01..03`), `eruption` (`01..03`), `jump` (`01..02`), `double_jump` (`01..02`), `grunt` (`01..02`), and `wall_scrape` (`01`, seamless 2.0 s stone-grit loop). Updated `Audio/CREDITS.md` (100% provenance) and hardened `scripts/build-sfx.sh` (`ffmpeg-full` fallback + `ffprobe` validation).
- [x] **Web & mute UX parity** — added plain `M` mute hotkey alongside `F10` in `Game1.cs` (not intercepted by Chrome), Web `AudioContext` gesture unlock in `MTile.Web/wwwroot/index.html`, and audio console-error assertions in `MTile.Web/smoke/web_smoke.py`.

### Optional polish / remaining unwired systems
#### Clip polish (optional)
- [ ] **Per-material `tile_break` clips** — `tile_break_01..07.ogg` already shapes pitch/gain by `TileType`; optionally split dedicated dirt/sand/foam/spike clip sets later.
- [ ] **Movement variant polish** — optionally add dedicated `wall_jump` / `ledge_jump` clips (currently cleanly falling back to `jump` with pitch offset) or swap `wall_scrape`/`ground_brace` with Freesound CC0 stone/gravel drag recordings.

#### Combat
- [ ] **Guard raise / break & stun onset** — subtle `GuardAction` stance-up cue, guard-break shatter, and `StunnedState` onset.
- [ ] **Grab struggle** — subtle loop/periodic foley while held in `GrabbedState`.

#### Terrain & building
- [ ] **Mass ball in flight + extinguish** — whoosh loop (voice-capped) + fizzle.
- [ ] **Foam decay pop / Spikes impale / Crystal wave** — `FoamDecay`, `SpikeContactSystem`, `CrystalWaveField`.
- [ ] **Sprout growth / terrain-carried rumble** — low loop (`TileSproutGraph`, `TerrainCarriedState`).
- [ ] **Meter empty** — dry "out of material" click when a build/plant input is refused.
- [ ] **Charged block detonates (optional)** — `charged_blast_01.ogg` is no longer duplicated by `eruption`; optional punchier crack-detonation upgrade.

### Plants & seeds (`ShotBurst` wired & voiced; rest silent)
- [ ] **Seed channel & plant** — `BlockPlaceAction` seed mode + `SeedPlanting.TryPlant` (5 `SeedKind`s: `Spitter`, `Snapper`, `Thorns`, `SiegePod`, `BlockEater`).
- [ ] **Spitter fire** — `SpitterPlant` launch cue (`PresentationKind.ShotBurst` already wired & voiced with `shot_burst_01.ogg`).
- [ ] **Snapper lunge / bite** — `SnapperPlant`.
- [ ] **Siege pod grow telegraph + lance fire** — `SiegePodPlant` & `SiegeBlast`.
- [ ] **Thorns & Block eater** — `ThornPatches` grow/contact; `BlockEaterInfection` spread/eat.

### Enemies (hurt hits + `EnemyDeath` wired; telegraphs & signatures remain)
- [ ] **Enemy stagger / vocalizations** — size-pitched hurt/stagger accents.
- [ ] **Attack telegraph** — wind-up cue driven off `ITelegraphSource` / enemy action states.
- [ ] **Signature attacks** — Zeus thunder column/bolts, Stormcaller beam/bomb/ice/updraft, Warlord cleave/ram/leap/cage, Quillback quills, Prism dash, Pulser, Spearman, Wizard, Warden, Shrike, Aspid, Frog, Turret/RailBolt, FighterMine (beep → blast), RayEmitter.

### Tutorial contraptions (`Plate`/`Door`/`Crystal` wired & voiced; rest remain)
- [ ] **Checkpoints / exit** — `TutorialCheckpoint`, `TutorialExit`.
- [ ] **Pods / traps / dummies** — `TutorialBouncePod`, `TutorialRegrowPod`, `TutorialDartTrap`/`Dart`/`Pellet`/`Grapeshot`, `TutorialShieldDummy` block.

### Match / UI / Web
- [ ] **Death / stock lost** — distinct KO sting before `Respawn`.
- [ ] **Low-HP warning** — optional subtle pulse/bed below ~1.5 HP.
- [ ] **Match start / victory** — countdown, victory sting (`DepthsHud` / `TutorialExit`).
- [ ] **Menu / lobby / volume UI** — clicks, room-join chime, on-screen volume control (`M` now mutes alongside `F10` so Chrome doesn't intercept it).
- [ ] **Web / KNI parity** — `AudioContext` gesture unlock (`index.html`) and `web_smoke.py` audio-error assertion are in place; still verify live `Volume`/`Pitch`/`Pan`/`IsLooped` in Chrome/Safari and settle `Content.mgcb` `/compress` policy.

---

## Tier 1 — the vertical slice and the core loop

If only these existed, the game would already feel dramatically better. Roughly in the
order I'd acquire them.

| Sound | Kind | Var | Len | Character | Search terms |
|---|---|---|---|---|---|
| **Tile break** | one-shot | 6–8 | 150–300 ms | Sharp crack + gravel scatter tail. The single most-heard sound in the game — the terrain *is* the weapon. Worth over-investing in. | `rock break`, `stone impact`, `debris scatter`, `concrete crack`, `rubble` |
| **Wall-slide scrape** | loop | 1–2 | 2–3 s | Continuous grit-on-stone friction, no rhythmic artifacts. Gain + pitch ride slide speed, so source it *neutral* and let the mixer shape it. | `stone scrape loop`, `friction drag`, `gravel slide`, `grinding loop` |
| **Landing thud** | one-shot | 4–6 | 100–250 ms | Body-weight impact, dry. Needs a soft→hard set (or one sample the mixer shapes by `LastImpulseMagnitude`), since landings span a huge energy range. | `body fall impact`, `thud dry`, `footstep land heavy` |
| **Footsteps** | one-shot | 6–8 | 80–150 ms | Light, dry, low-mid. Fires constantly — the most repetition-sensitive sound on the list. Get 8. | `footstep gravel`, `footstep dirt`, `foley step` |
| **Hit connect** | one-shot | 4–6 | 150–300 ms | Meaty impact + a bright transient. Should read as *escalation* — see the layer note below. | `punch impact`, `body hit`, `meat impact`, `whoosh hit` |
| **Jump** | one-shot | 3–4 | 100–200 ms | Effort exhale + cloth/scuff. Keep it quiet; it fires constantly. | `jump grunt`, `effort exhale`, `cloth movement` |

## Tier 2 — the building and combat systems

Where MTile stops sounding like a generic platformer.

| Sound | Kind | Var | Len | Character | Search terms |
|---|---|---|---|---|---|
| **Mass-ball paint hiss** | loop | 1–2 | 2–3 s | Granular pour / sand-stream. Gain rides the *funded* deposition rate, so it naturally stutters when the meter starves — that's a feature, don't smooth it. | `sand pour loop`, `granular flow`, `gravel pour`, `spray loop` |
| **Charge whine** | loop | 1 per phase | 2–4 s | Rising tonal. Needs three colours for `Ramping` / `Peak` / `Overheld` — the last should be actively unpleasant so overholding is audibly a mistake. | `charge up`, `energy whine`, `capacitor whine`, `rising tone` |
| **Peel tether tension** | loop | 1–2 | 2–3 s | Rope/cable creak under strain. `PeelStrain` is already 0..1, which maps directly to pitch+gain — an unusually clean parameter. | `rope creak`, `cable tension`, `stretch strain loop` |
| **Peel snap** | one-shot | 2–3 | 200–400 ms | Whip-crack release. The payoff for the tension loop; make it satisfying. | `rope snap`, `whip crack`, `cable break` |
| **Eruption fire** | one-shot | 3–4 | 400–800 ms | Low percussive whump + debris. The big one — should feel expensive. | `explosion debris`, `earth rumble`, `impact boom`, `rockfall` |
| **Tile place / commit** | one-shot | 4–6 | 100–200 ms | Soft set / click. Fires in bursts, so it must coalesce cleanly (`Deposit` returns a *count* — use it). | `stone place`, `block set`, `soft impact` |
| **Mass-ball whoosh** | loop | 1–2 | 1–2 s | Airy pass-by. Per-ball, so several can be live at once — cap it. | `whoosh loop`, `air movement`, `projectile fly` |
| **Crush damage** | one-shot | 2–3 | 300–500 ms | Heavy, sickening. This is the *only* HP loss in the game — it should be the scariest sound in the bank. | `bone crunch`, `heavy crush`, `impact damage` |

## Tier 3 — movement texture and polish

Each is small; collectively they're most of the "feel".

| Sound | Kind | Var | Len | Character | Search terms |
|---|---|---|---|---|---|
| **Wall jump** | one-shot | 3–4 | 150–250 ms | Scuff + push-off. | `wall kick`, `scuff push` |
| **Ledge grab** | one-shot | 3–4 | 100–200 ms | Hand slap on stone. | `hand slap stone`, `grab impact` |
| **Ledge pull / climb effort** | loop or one-shot | 2–3 | 400–800 ms | Exertion grunt + fabric. Drive the envelope off `AnimationProgress`. | `effort grunt`, `climb exertion` |
| **Double jump** | one-shot | 2–3 | 150–250 ms | Distinct from ground jump — airier, slight tonal lift. | `air jump`, `swoosh short` |
| **Crouch / dropdown** | one-shot | 2–3 | 100–200 ms | Cloth + light scuff. | `cloth rustle`, `crouch foley` |
| **Attack whiff** | one-shot | 4–6 | 200–400 ms | Whoosh, pitch-varied by attack type. | `whoosh swing`, `air swipe`, `blade whoosh` |
| **Stun / tumble** | loop | 1–2 | 1–2 s | Disoriented tonal wobble or body-tumble foley. | `dizzy tone`, `body tumble` |
| **Sprout growth hum** | loop | 1 | 2–3 s | Low organic/crystalline hum, gain by growing-count. | `growth hum`, `crystal resonance`, `low drone` |
| **Respawn** | one-shot | 1 | 500–800 ms | Bright reset. | `respawn`, `power up`, `materialize` |
| **Build reservoir empty** | one-shot | 1–2 | 150–300 ms | Dry click / negative. Must be unmissable but not annoying — it fires on player error. | `error click`, `empty click`, `denied` |
| **Mass-ball extinguish** | one-shot | 2–3 | 200–400 ms | Fizzle-out. | `fizzle`, `extinguish`, `dissipate` |

## Non-clip layers

Two things on `AUDIO_PLAN.md` §9's list are **not** sample-shaped and shouldn't be sourced
as clips:

- **Escalation tension layer** — driven by monotonic `DamagePercent`. Better as a
  continuous tonal bed whose filter/gain rise with damage, or as a global pitch offset
  applied to hit sounds, than as a clip. Cheapest real version: bias hit-connect pitch
  upward with `DamagePercent`, which gets the escalation read for zero new assets.
- **Hitstun / guard / grabbed** — states, better served by ducking/filtering the existing
  mix than by their own sounds. Defer until there's a bus structure. (The guard *events*
  are a different matter and do have clips: `guard_block` for a late block that broke the
  stance and `guard_parry` for a perfect one, both synthesized by
  `scripts/gen-guard-sfx.py` and wired in `Audio/GameAudio.cs`.)

---

## Sourcing

**Sonniss GDC Game Audio Bundle** — the primary recommendation. Free annual release,
professionally recorded, royalty-free, commercial use, no attribution required. Back
catalogue spans roughly 2015→present, tens of GB per year, heavy on exactly this palette
(impacts, debris, stone, rockfall, whoosh, metal). Caveat: raw library material — you're
slicing a 200 ms hit out of a 40-second field recording.

**Freesound.org** — huge and searchable, good for one-off oddities. **Filter to CC0** unless
you want to maintain an attribution ledger; licenses are per-file and quality varies a lot.

**Kenney.nl** — CC0, zero friction, stylized/generic. The right choice for **placeholder**
audio so Phase 0 isn't blocked on curation. Not your final sound.

**Avoid the BBC Sound Effects archive** despite frequent recommendation — the RemArc license
is personal/educational/research only, **not commercial**. This repo is public and deployed;
don't let those files in at all.

**Paid** if you want to skip curation: ZapSplat (cheap, drops attribution), Soundly,
A Sound Effect. Probably unnecessary at this stage.

**Record your own crunch.** For a terrain-destruction game the signature sounds — chipping,
crumbling, cascade, mass settling — are unusually easy to foley. Gravel in a tray, breaking
celery, crushed ice, a bag of sand dropped on concrete. A phone recording of the *right
physical action* beats a well-recorded generic "rock break", and it's the one area where DIY
plausibly outperforms the library.

> Licensing terms and download availability change. Confirm current Sonniss terms and which
> years are still hosted before building a pipeline on them.

## Workflow

**Cut by hand, convert by script.** Slicing is a judgement call per file; everything after it
is mechanical and should never be done by hand across 150 files.

1. **Slice** in [Audacity](https://www.audacityteam.org/) (free — fine for trim/fade/export,
   which is the whole job) or [Reaper](https://www.reaper.fm/) ($60, 60-day full eval — worth
   it at this file count for its batch converter and render matrix). Cut tight to the
   transient: for a one-shot the first sample should be nearly the loudest, or every trigger
   feels late. Leave the tail — that is where the character is.
2. **Drop the slices in `Audio/raw/`.**
3. **Convert** with [`scripts/build-sfx.ps1`](../scripts/build-sfx.ps1) (needs ffmpeg —
   `winget install Gyan.FFmpeg`):

   ```powershell
   pwsh scripts/build-sfx.ps1 -Name tile_break -DryRun   # print the plan + filter chain
   pwsh scripts/build-sfx.ps1 -Name tile_break           # -> tile_break_01.ogg, _02, ...
   pwsh scripts/build-sfx.ps1 -Loop -Name wall_scrape    # loops: no trim, no end fade
   ```

   Per file it strips leading silence, loudness-matches to −16 LUFS, applies a 5 ms tail fade,
   and writes mono 22.05 kHz Ogg to `Assets/Sounds/`. `-Loop` disables the trim and the fade,
   both of which would move or break the loop point.

**Loop points are the one fiddly part.** `IsLooped` just wraps to the start, so any
discontinuity clicks once per cycle and no amount of ffmpeg fixes it. Crossfade the file onto
itself in the editor: take the last ~200 ms, overlap onto the head, crossfade, trim. Audition
looped for ~30 s — a click you cannot hear once is obvious after ten repeats. Sourcing tip
that sidesteps this: take a *steady* section from the middle of a long recording rather than
one with an obvious contour; steady material crossfades invisibly.

**Layer offline only when the mix is fixed.** A tile break is always crack + debris tail —
bake it into one file. A landing wants its thud and impact-crunch balanced differently by
impact hardness — keep those separate and let the mixer blend. Baking a mix you later need to
vary is the expensive mistake.

**Pitch is a runtime concern**, via `SoundEffectInstance.Pitch`. Two caveats: the range is
−1..1 (one octave down/up), and it is implemented as resampling, so it changes *duration*
too. Fine for the ±5% jitter that defeats repetition; wrong if you need a pitched sound to
keep its length — for that, shift offline with SoX (`sox in.wav out.wav pitch 200`, cents,
duration-preserving). Pitch is also on the KNI-unverified list (`AUDIO_PLAN.md` §7 risk 1),
so keep it behind the narrow mixer interface.

## Format

Decided by `AUDIO_PLAN.md` §8's open pipeline-vs-raw question, but independent of it:

- **Mono** for anything positional. Stereo doubles size for nothing on a panned point source.
- **22–32 kHz** for short impacts; nobody will hear the difference and it's a straight
  halving.
- **Ogg Vorbis on web.** `Content.mgcb:9` is `/compress:False`, so pipeline-built `.xnb`
  audio ships as uncompressed PCM — a few MB of that is not noise against the payload.
- **`SoundEffect.FromStream`, never `FromFile`** — `FromFile` does not exist in KNI
  (`AUDIO_PLAN.md` §7a). Applies to the raw-asset route.
- Keep raw/uncompressed masters out of the shipping path.

## Budget

Tier 1 alone is ~30 files. All three tiers plus variants is ~120–150 files. At Ogg mono
22 kHz that is a few hundred KB total — negligible against the ~59 MB published wwwroot.
**Sourcing time, not payload size, is the real cost.**
