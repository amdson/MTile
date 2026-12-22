using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// A Stage bundles "what to load when the game starts": which terrain file to
// read, where to drop the player, and a Populate delegate that spawns entities
// and registers per-frame tickers (moving platforms, etc.) on Game1.
//
// Stages are defined in code rather than data because their content includes
// behavior (moving platforms have update logic). game_config.json selects which
// stage to load by name; the registry below is the canonical list.
public sealed class Stage
{
    public string             Name;
    public string             TerrainConfig;   // filename inside Levels/ — TerrainLoader handles the rest
    // Alternative to TerrainConfig: build the terrain in code (a saved fight carries its
    // arena as ascii). When set, TerrainConfig is ignored.
    public Func<ChunkMap>     Terrain;
    public Vector2            PlayerSpawn;
    // Where a second player (netplay / SpawnSecondPlayer) starts. Null = PlayerSpawn plus
    // the config's SecondPlayerOffset, which is a blind offset a cave can put in rock.
    public Vector2?           SecondSpawn;
    public Action<Simulation> Populate;
    // Co-op stage: players can't hurt each other, and every player (not just the
    // primary) respawns at Simulation.RespawnPoint. See Simulation.Coop.
    public bool               Coop;
    // Versus stage: every player respawns at their own start — the primary at
    // PlayerSpawn, the others at SecondSpawn — instead of a dead secondary staying dead.
    public bool               Versus;
    // The second player is a training prop: offline, Game1 leaves its controller
    // undriven (no BotInputSource), so it stands AFK. See Stages/WallDummyStage.cs.
    public bool               IdleSecondary;

    // ── Tutorial (Plans/TUTORIAL_PLAN.md) ──
    // Floating explanations: render-only, read by Drawing/Tutorial/MarkerRenderer. Null = none.
    public IReadOnlyList<TutorialMarker> Markers;
    // Stage Game1 loads when the sim raises Simulation.OnStageExit (a TutorialExit was
    // reached). Null = the exit does nothing.
    public string             NextStage;
    // Offline bot for this stage's second player, overriding GameConfig.BotOpponent.
    // Null = use the config.
    public string             BotOpponent;
    // Multiplier on that bot's ATTACK cooldowns (movement and defence untouched).
    // 1 = stock; the tutorial's surface duel runs it well above 1.
    public float              BotAttackCooldownScale = 1f;
    // Single-player stage: no second player even when GameConfig.SpawnSecondPlayer is on
    // (a bot wandering the tutorial rooms would trip plates and eat the lessons).
    public bool               Solo;
    // Kill plane for stages that float over nothing: a player whose body centre drops
    // below this world Y (px, Y-down) is KO'd and respawns like any other death.
    // Null = no void. See Simulation.VoidY, Stages/IslandStage.cs.
    public float?             VoidY;
    // Where the high wind starts (world Y, px): a player above it is blown toward the middle
    // of the stage and, if they stay, hurt. Null = none. See World/HighWind.cs.
    public float?             WindY;
    // Background light: a render-only light floor, 0..1 (TerrainLightField.Ambient). Terrain,
    // the back wall and characters are never drawn darker than this, so it is what a roofed
    // stage looks like away from any sky or Glowstone ('Y' in a level file). 0 = sky and
    // light blocks only (right for outdoor stages and for caves meant to be dark);
    // ~0.55 and up also stops the dark cave back wall being painted (BackWallRenderer.DarkStart).
    public float              AmbientLight;
    // What the roofed boss / demo halls use (Levels/*.json with a ceiling rule): bright
    // enough to fight in, still a touch dimmer than daylight. Tune per stage by eye.
    public const float        SealedHallLight = 0.75f;
    // Optional render-only backdrop presentation overrides (surface Y anchor, vertical
    // parallax damping, ray attenuation, atmospheric wash, and floating-stage void mist).
    // Null keeps the default underground tree-parallax behavior.
    public StageBackdrop      Backdrop;
    // Optional render-only camera zoom override for stages that want wider sky framing
    // (e.g. bird_cliff so swarming birds stay comfortably inside the viewport). Null = GameConfig.CameraZoom.
    public float?             CameraZoom;
    // Render-only fixed shot (the website's menu picture). Null = a normal stage.
    public StageScene         Scene;
}

// Render-only per-stage backdrop tuning consumed by Drawing/TreeParallaxBackground.
// Never read by the simulation or folded into rollback snapshots.
public sealed class StageBackdrop
{
    public float SurfaceY;
    public float LiftFrac         = 0.267f;
    public float ParallaxYScale   = 0.68f;
    public float RayStrength      = 0.64f;
    public Color WashColor        = new Color(145, 174, 181);
    public float WashAlpha        = 0.36f;
    public bool  FloatingVoidMist;
}

public static partial class Stages
{
    private static readonly Dictionary<string, Stage> _registry = new(StringComparer.OrdinalIgnoreCase);

    // The highest ground in the garden's generated hills (WorldGenerator.SurfaceY between its
    // walls); GardenStageWorldTests checks it against the level file.
    private const int GardenHilltopRow = -2;

    static Stages()
    {
        // ─── start ────────────────────────────────────────────────────────────
        // Original test world. Hand-authored intro chunks (start.txt, course.txt)
        // bleed into Perlin-generated terrain at the edges. Includes the moving
        // platform, ferris-wheel cluster, a few balloons / balls / floating balls,
        // and one stalker NPC for combat smoke-testing.
        Register(new Stage {
            Name          = "start",
            TerrainConfig = "terrain.json",
            PlayerSpawn   = new Vector2(0f, -200f),
            Populate      = PopulateStart,
        });

        // ─── arena ────────────────────────────────────────────────────────────
        // Bounded combat room. Walls on all four sides, flat floor, a handful of
        // stalkers and a couple of ammo balls. No moving platforms — focus is
        // pure encounter testing.
        Register(new Stage {
            Name          = "arena",
            TerrainConfig = "arena.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = AtTile(4f, 6f, -30f),
            Populate      = PopulateArena,
        });

        // ─── plain ────────────────────────────────────────────────────────────
        // Flat open plain flanked by stepped hills on either side. Smoke-test
        // stage for the MVP EnemyEntity framework — two BruteEnemy spawns on
        // the flat section so the player can engage the new melee AI without
        // other terrain distractions. Open sky (no ceiling) so the hills read
        // as outdoor terrain rather than a bounded room.
        Register(new Stage {
            Name          = "plain",
            TerrainConfig = "plain.json",
            PlayerSpawn   = new Vector2(16f, 0f),
            Populate      = PopulatePlain,
        });

        // ─── training ─────────────────────────────────────────────────────────
        // Combat-feel testbed (COMBAT_FEEL_PLAN): a plateau over void with a
        // training dummy — a secondary PlayerCharacter parked at the center that
        // periodically slashes or stabs without moving. The dummy auto-resets to
        // its home spot when killed or displaced too far (knocked off the edge),
        // and the primary player respawns if they fall into the void.
        Register(new Stage {
            Name          = "training",
            TerrainConfig = "training.json",
            PlayerSpawn   = TrainingPlayerSpawn,
            VoidY         = 320f,
            Populate      = PopulateTraining,
        });

        // ─── corridor ─────────────────────────────────────────────────────────
        // Ambient-corrector stress harness: flat runway (floor tile y = 6, top at
        // 66 px) feeding into a 64-tile bumpy tunnel (4 chunks, world x 176..880).
        // Rebuilt for the 11 px grid — the old 3-tile interior was 33 px against a
        // 32.8 px standing body, which is what broke the run.
        //   interior  rows y 2..5, 4 tiles = 44 px, slab ceiling at y = 1
        //   floor bumps   (row y 5) at global col ≡ 0 (mod 6)
        //   ceiling bumps (row y 2) at global col ≡ 3 (mod 6)
        // The period-6 pattern does NOT divide the 16-wide chunk, so the tunnel is
        // three phase variants cycling every 3 chunks (chunk start x mod 6 is 4, 2,
        // 0, then 4 again) — that is the only reason there are three files rather
        // than one tiled four times. Full state machine; the fall/stand-only
        // acceptance traces apply RestrictToFallAndStand themselves
        // (BumpyTunnelSpeedTests, which still encodes the OLD 3-tile mod-4 shape).
        Register(new Stage {
            Name          = "corridor",
            TerrainConfig = "corridor.json",
            // Feet sit at center + 2*Radius = 60 px, a 6 px drop onto the 66 px floor.
            PlayerSpawn   = new Vector2(0f, 36f),
            Populate      = _ => { },
        });

        // ─── warlord ──────────────────────────────────────────────────────────
        // WarlordEnemy boss fight (Levels/warlord.json): a wide walled hall, floor at
        // tile row 12, with a low dirt ledge on each side for the player to use as
        // high ground (and for the boss to leap onto). One Warlord to your right; it
        // respawns 4 s after dying. See Entities/Enemies/Types/WarlordEnemy.cs.
        Register(new Stage {
            Name          = "warlord",
            TerrainConfig = "warlord.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = WarlordPlayerSpawn,
            Populate      = PopulateWarlord,
        });

        // ─── prism ────────────────────────────────────────────────────────────
        // PrismEnemy boss fight (Levels/prism.json — a 60x20 hall: floor at tile
        // row 12, a dirt ledge each side). One Prism to your right; it respawns 4 s
        // after dying. See Entities/Enemies/Types/PrismEnemy.cs.
        Register(new Stage {
            Name          = "prism",
            TerrainConfig = "prism.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = WarlordPlayerSpawn,
            Populate      = PopulatePrism,
        });

        // ─── quillback ────────────────────────────────────────────────────────
        // QuillbackEnemy boss fight (Levels/quillback.json — the Warlord hall: floor at
        // tile row 12, a dirt ledge each side, which it digs through or builds up to).
        // One Quillback to your right; it respawns 4 s after dying. See
        // Entities/Enemies/Types/QuillbackEnemy.cs.
        Register(new Stage {
            Name          = "quillback",
            TerrainConfig = "quillback.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = WarlordPlayerSpawn,
            Populate      = PopulateQuillback,
        });

        // ─── stormcaller ──────────────────────────────────────────────────────
        // StormcallerEnemy boss fight (Levels/stormcaller.json — a long hall, floor at
        // tile row 12). The boss stands at the far right end and its gale blows left the
        // whole way down; you start near the left wall and have to walk into it. It
        // respawns 4 s after dying. See Entities/Enemies/Types/StormcallerEnemy.cs.
        Register(new Stage {
            Name          = "stormcaller",
            TerrainConfig = "stormcaller.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = new Vector2(-40 * Chunk.TileSize, WarlordFloorTopY - 30f),
            Populate      = PopulateStormcaller,
        });

        // ─── frogs ────────────────────────────────────────────────────────────
        // The Frog Swarm (the Warlord hall): 24 frogs that hop about and divide, up to
        // FrogEnemy.Cap alive at once; a split sometimes makes a kamikaze mutant, and
        // always does once more than 24 are alive. Kill them all — a fresh 24 arrive 4 s
        // later. See Entities/Enemies/Types/FrogEnemy.cs.
        Register(new Stage {
            Name          = "frogs",
            TerrainConfig = "warlord.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = WarlordPlayerSpawn,
            Populate      = PopulateFrogs,
        });

        // ─── spearman ─────────────────────────────────────────────────────────
        // SpearmanEnemy demo, on the Warden's terrain (Levels/warden.json). One
        // Spearman holds the 3-block ledge to your right — it won't walk off it, so
        // standing under the lip is the "come at it from below" answer. A second one
        // walks at you across the left floor. Dead Spearmen come back on a 3 s beat.
        Register(new Stage {
            Name          = "spearman",
            TerrainConfig = "warden.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = WardenPlayerSpawn,
            Populate      = PopulateSpearman,
        });

        // ─── pulser ───────────────────────────────────────────────────────────
        // PulserEnemy demo, on the Warden's terrain (Levels/warden.json): one on the
        // 3-block ledge to your right, one on the left floor in front of the 3-block
        // wall. The ledge lip and the wall are the cover its pulse can't see through,
        // and both are surfaces it crawls over. Dead Pulsers come back on a 3 s beat.
        Register(new Stage {
            Name          = "pulser",
            TerrainConfig = "warden.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = WardenPlayerSpawn,
            Populate      = PopulatePulser,
        });

        // ─── depths ───────────────────────────────────────────────────────────
        // Two-player co-op gauntlet through underground stone rooms. Stages/DepthsStage.cs.
        RegisterDepths();
        RegisterDuels();
        RegisterHandBoss();    // Stages/HandBossStage.cs
        RegisterIsland();
        RegisterFracturedIsland();
        RegisterBirdCliff();   // Stages/BirdCliffStage.cs
        RegisterTutorial();    // Stages/TutorialStage.cs
        RegisterWallDummy();
        RegisterToyDummy();
        RegisterTutorialSurface();   // tutorial final duel (Stages/TutorialSurfaceStage.cs)
        RegisterPlantShow();   // debug: plant visual QA (Stages/PlantShowStage.cs)
        RegisterMarkerShow();
        RegisterGroupDShow();  // debug: TODO Group D QA showcase (Stages/GroupDShowStage.cs)
        RegisterMenu();        // website menu background (Stages/MenuStage.cs)
        RegisterHome();        // adventure hub with stage-travel doors (Stages/HomeStage.cs)

        // ─── weights ──────────────────────────────────────────────────────────
        // Knockback-by-mass testbed: a flat walled hall with a row of passive balls
        // (left) and a row of proximity-triggered melee enemies (right), one per
        // mass in WeightMasses, lightest nearest the spawn. Anything killed respawns
        // at its slot. See PopulateWeights.
        Register(new Stage {
            Name          = "weights",
            TerrainConfig = "weights.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = new Vector2(0f, 30f),
            Populate      = PopulateWeights,
        });

        // ─── hover_targets ────────────────────────────────────────────────────
        // Hit-physics testbed: the weights hall with three weightless balls floating at
        // head height — ¼×, 1× and 4× the player's mass. A hit turns gravity on; each
        // despawns a few seconds after its first hit and reappears at its slot.
        // See PopulateHoverTargets.
        Register(new Stage {
            Name          = "hover_targets",
            TerrainConfig = "weights.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = new Vector2(0f, 30f),
            Populate      = PopulateHoverTargets,
        });

        // ─── warden ───────────────────────────────────────────────────────────
        // WardenEnemy demo (Levels/warden.json). You spawn on the left floor. To the
        // right, a Warden has to hop a 1-block and then a 2-block step and drop off a
        // ledge to reach you; to the left, a second one sits behind a 3-block wall it
        // cannot hop — walk over it to fight that one. Dead Wardens come back.
        Register(new Stage {
            Name          = "warden",
            TerrainConfig = "warden.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = WardenPlayerSpawn,
            Populate      = PopulateWarden,
        });

        // ─── wizard ───────────────────────────────────────────────────────────
        // WizardEnemy demo (Levels/wizard.json): a flat walled hall — the only cover
        // is the pillars the Wizard raises. One Wizard to your right; it respawns
        // 3 s after dying.
        Register(new Stage {
            Name          = "wizard",
            TerrainConfig = "wizard.json",
            AmbientLight  = Stage.SealedHallLight,
            PlayerSpawn   = new Vector2(0f, 12 * Chunk.TileSize - 30f),
            Populate      = PopulateWizard,
        });

        // ─── gym ──────────────────────────────────────────────────────────────
        // Channel-scenario proving ground: flat floor (tile y = 8) with a
        // repeating 1-high ledge (up at col 6, down at col 12, every 16 tiles).
        // Full state machine; scenario tests restrict to fall/stand themselves.
        // Pick the channel set via movement_config.json "CorrectorScenario" —
        // hot-reloads live.
        Register(new Stage {
            Name          = "gym",
            TerrainConfig = "gym.json",
            PlayerSpawn   = AtTile(1.5f, 8f, -30f),
            Populate      = _ => { },
        });

        // ─── stairs ───────────────────────────────────────────────────────────
        // Rise-1/run-1 staircase testbed (Levels/stairs.json): flat approach
        // (floor top at tile y 13), ten one-tile risers at tile x 8..17, long
        // flat landing at y 3. Same geometry as the strip exporter's
        // --scenario stairs, so the in-game feel and the headless animator
        // rehearsal are looking at the same climb. Testing/stairs_freeze.json
        // freezes the corrector at the stair base.
        Register(new Stage {
            Name          = "stairs",
            TerrainConfig = "stairs.json",
            // Feet land on the approach floor (top at tile y 13, flat cols 0..7).
            PlayerSpawn   = AtTile(3f, 13f, -30f),
            SecondSpawn   = AtTile(6f, 13f, -30f),
            Populate      = _ => { },
        });

        // ─── gauntlet ─────────────────────────────────────────────────────────
        // Left-to-right combat run: eight authored chunks (tile x 0..127)
        // strung as gallery → terraces → tunnel → chamber, each section built
        // around one of the three gauntlet enemies and the last mixing all
        // three. See Levels/gauntlet.json for the terrain and PopulateGauntlet
        // below for who stands where and why.
        Register(new Stage {
            Name          = "gauntlet",
            TerrainConfig = "gauntlet.json",
            PlayerSpawn   = AtTile(3.5f, 12f, -24f),
            Populate      = PopulateGauntlet,
        });

        // ─── sandbox ──────────────────────────────────────────────────────────
        // One Template enemy on empty flat ground, and nothing else. The edit
        // loop for Entities/Enemies/Types/TemplateEnemy.cs: change a number, `dotnet run
        // --project MTile.Desktop`, watch what it does. Reuses flat.json (floor
        // at world tile y = 6), so there's no terrain to read around the
        // behaviour. Turn on "DebugDrawHitboxes" in game_config.json to see the
        // damage volume the attack publishes.
        Register(new Stage {
            Name          = "sandbox",
            TerrainConfig = "flat.json",
            PlayerSpawn   = new Vector2(-80f, 40f),
            Populate      = PopulateSandbox,
        });

        // ─── hopshot ──────────────────────────────────────────────────────────
        // Two Hopshots on the gauntlet terrain (galleries, terraces, cover), so the
        // hop planner has ledges and sightlines to work with. See
        // Entities/Enemies/Types/HopshotEnemy.cs.
        Register(new Stage {
            Name          = "hopshot",
            TerrainConfig = "gauntlet.json",
            // Floor top is tile y 12; bodies drop a few px onto it.
            PlayerSpawn   = new Vector2(40f, 12 * Chunk.TileSize - 30f),
            Populate      = g =>
            {
                // Open floor in the gallery (between its pillars) and under the perch.
                float y = 12 * Chunk.TileSize - 14f;
                g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Hopshot, new Vector2(24.5f * Chunk.TileSize, y)));
                g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Hopshot, new Vector2(38.5f * Chunk.TileSize, y)));
            },
        });

        // ─── aspid ────────────────────────────────────────────────────────────
        // Aspid fight room (Levels/aspid.json): a wide walled hall, two jump-up
        // platforms and a line-of-sight-breaking pillar, three Aspids overhead.
        // Kill them all and a fresh wave of three arrives on the next 4-second
        // beat. See Entities/Enemies/Types/AspidEnemy.cs.
        Register(new Stage {
            Name          = "aspid",
            TerrainConfig = "aspid.json",
            AmbientLight  = Stage.SealedHallLight,
            // Floor top at tile y 8 → world y 88; drops a few px onto it.
            PlayerSpawn   = new Vector2(0f, 50f),
            Populate      = PopulateAspid,
        });

        // ─── fighters ─────────────────────────────────────────────────────────
        // The six fighter archetypes (Plans/FIGHTER_DESIGN_PLAN.md §8.2) on flat.json,
        // in a row, spaced wider than every brain's AlertRange overlap so walking up to
        // one does not wake the whole line. See PopulateFighters.
        Register(new Stage {
            Name          = "fighters",
            TerrainConfig = "flat.json",
            PlayerSpawn   = new Vector2(-480f, 30f),
            Populate      = PopulateFighters,
        });

        // ─── fighter_gauntlet ─────────────────────────────────────────────────
        // Every league fighter, one at a time, weakest first and the league champion
        // last (GauntletOrder: the 40-bot league of 2026-10-02, by Elo). A walled, roofed
        // room; the next fighter walks in 1.5 s after the last one dies. Die and the run
        // starts over from the first fighter. See PopulateFighterGauntlet.
        Register(new Stage {
            Name          = "fighter_gauntlet",
            Terrain       = GauntletRoom,
            PlayerSpawn   = new Vector2(8 * Chunk.TileSize, GauntletFloorRow * Chunk.TileSize - 30f),
            Populate      = PopulateFighterGauntlet,
        });

        // ─── hill ─────────────────────────────────────────────────────────────
        // Boss approach, as a 150-tile spire (Levels/hill.json, generated by
        // scripts/gen-tower.py). 37 tiles across where it meets the plain, tapering three
        // rows of rise per tile of run per side until it is 11 across, then easing off and
        // dwindling the rest of the way to the single tile Zeus is rooted on. There is no
        // interior and no stair — the outside face IS the route, climbed and/or built up.
        //
        // The spire is HARDENED ROCK, and that choice is what makes the climb a climb:
        // hardened is ungrabbable and unplaceable at 10x stone HP, so the face cannot be
        // ripped into a staircase or peeled into throwable clods the way any ordinary
        // stone wall can. The terrain is the thing you move through here, not the thing
        // you fight with — the one stage where the build/throw kit is answered by the
        // material itself. The plain around it stays ordinary dirt-over-stone.
        //
        // The climb is deliberately the birds' half of the encounter, not Zeus's:
        // ZeusController.AlertRange is 620px ≈ 39 tiles, so from the summit the statue
        // cannot even see the lower two-thirds of its own spire, and below the taper the
        // shaft itself breaks line of sight to the far face (every laser gates on
        // EnemyAim.HasLineOfSight). Zeus is the summit; the tower is the birds — patrol
        // flocks you route around at five heights, and shrike pairs that dive at you in
        // the gaps between them.
        Register(new Stage {
            Name          = "hill",
            TerrainConfig = "hill.json",
            PlayerSpawn   = AtTile(-30f, 13f, -30f),
            Populate      = PopulateHill,
        });

        // ─── flat ─────────────────────────────────────────────────────────────
        // Empty, perfectly flat plain (floor at world tile y = 6, open sky, no
        // hills/chunk art, no entities or platforms). A clean testbed for the
        // locomotion/cadence work: walk back and forth and watch the skeleton's
        // foot-plant against featureless ground. Select via game_config "Stage":"flat".
        Register(new Stage {
            Name          = "flat",
            TerrainConfig = "flat.json",
            PlayerSpawn   = new Vector2(0f, -200f),
            Populate      = _ => { },
        });

        // ─── spires ───────────────────────────────────────────────────────────
        // Endless procedural world (Levels/spires.json): rolling ground, spiky
        // hills, and rare mega-spires running to thousands of tiles, in mixed
        // sand / dirt / stone. Chunks stream in around the player as they travel,
        // so there is no edge of the world in any direction.
        //
        // The spawn Y here is nominal: an endless level has no authored ground, so
        // Simulation drops the spawn onto whatever surface the generator puts under
        // this X. Only the X matters, and it picks the neighbourhood you start in.
        Register(new Stage {
            Name          = "spires",
            TerrainConfig = "spires.json",
            PlayerSpawn   = new Vector2(0f, 0f),
            Populate      = _ => { },
        });

        // ─── adventure ────────────────────────────────────────────────────────
        // Endless gentle world (Levels/adventure.json): the spires generator with
        // only its rolling base left on — low dirt hills, ten tiles of dirt over
        // stone, no end in either direction. The web lobby's first/default stage.
        // Spawn Y is nominal, as for spires.
        Register(new Stage {
            Name          = "adventure",
            TerrainConfig = "adventure.json",
            PlayerSpawn   = new Vector2(0f, 0f),
            Populate      = _ => { },
        });

        // garden: the adventure terrain closed by Hardened walls at +-90 tiles
        // (Plans/PLANT_SEEDS_PLAN.md 8a), a bounded duel arena for plants.
        Register(new Stage {
            Name          = "garden",
            TerrainConfig = "garden.json",
            PlayerSpawn   = new Vector2(-300f, 0f),
            SecondSpawn   = new Vector2(300f, 0f),
            Versus        = true,
            WindY         = HighWind.LineAbove(GardenHilltopRow),
            Populate      = _ => { },
        });

        // ─── biome showcases ──────────────────────────────────────────────────
        // Endless worlds like adventure, one per painted terrain biome
        // (Drawing/TerrainBiome.cs picks the skin from the stage NAME). Forest adds
        // lush hilly terrain, climbable trees (wood + leaves), plank canopy bridges,
        // cobblestone ruins, muddy hollows, and deep gravel/ore veins; desert, tundra
        // and wasteland shape Sand / Dirt / Stone layers to suit their skins.
        foreach (var biome in new[] { "forest", "desert", "tundra", "wasteland" })
            Register(new Stage {
                Name          = biome,
                TerrainConfig = biome + ".json",
                PlayerSpawn   = new Vector2(0f, 0f),
                Populate      = _ => { },
            });

        // forest_lake: the forest world plus the water test feature — a source lake to
        // the right of spawn, a waterfall cliff on its far side, a loose spring to the
        // left (World/WorldGenerator.Lake.cs).
        Register(new Stage {
            Name          = "forest_lake",
            TerrainConfig = "forest_lake.json",
            PlayerSpawn   = new Vector2(0f, 0f),
            Populate      = _ => { },
        });
    }

    public static void Register(Stage s) => _registry[s.Name] = s;

    public static bool Exists(string name) => name != null && _registry.ContainsKey(name);

    public static Stage Get(string name) =>
        _registry.TryGetValue(name, out var s) ? s : _registry["start"];

    // ─── populate implementations ─────────────────────────────────────────────

    private static void PopulateStart(Simulation g)
    {
        // Sinusoidal vertical bobber — tests landing on a vertically-moving surface.
        const float baseX = 180f, baseY = -140f, amp = 40f, period = 3f;
        // Size in body-relative px, not tiles: this is a platform the player stands on,
        // so it scales with the character, not with the terrain grid.
        var movingRect = new MovingRectangle(new Vector2(baseX, baseY), 64f, 16f);
        g.AddPlatform(movingRect, Color.SteelBlue);
        // Ticker receives ABSOLUTE elapsed sim time (not dt) so platform motion is a
        // pure function of time — snapshot/restore just records the elapsed clock and
        // platform pose, with no hidden closure accumulator (roadmap goal 4 §H).
        g.AddTicker(t => {
            float y = baseY + amp * MathF.Sin(t * MathHelper.TwoPi / period);
            movingRect.SetPosition(new Vector2(baseX, y), Simulation.FixedDt);
        });

        // Ferris-wheel cluster — four blocks rotating 90° apart around a shared
        // center. Each is its own provider so the solver sees them independently.
        // fw/fh are body-relative px (the 32x16 they were on the old 16 px grid), not tile multiples.
        const float cx = -120f, cy = -150f, radius = 80f, fw = 32f, fh = 16f, fperiod = 6f;
        const int count = 4;
        var blocks = new MovingRectangle[count];
        for (int i = 0; i < count; i++)
        {
            float angle = i * MathHelper.TwoPi / count;
            var pos = new Vector2(cx + radius * MathF.Cos(angle), cy + radius * MathF.Sin(angle));
            blocks[i] = new MovingRectangle(pos, fw, fh);
            g.AddPlatform(blocks[i], Color.DarkOrange);
        }
        g.AddTicker(t => {
            float wheelAngle = t * MathHelper.TwoPi / fperiod;
            for (int i = 0; i < count; i++)
            {
                float angle = wheelAngle + i * MathHelper.TwoPi / count;
                var pos = new Vector2(cx + radius * MathF.Cos(angle), cy + radius * MathF.Sin(angle));
                blocks[i].SetPosition(pos, Simulation.FixedDt);
            }
        });

        g.SpawnEntity(EntityFactory.Balloon(new Vector2( 60f, -240f)));
        g.SpawnEntity(EntityFactory.Balloon(new Vector2(100f, -260f)));
        g.SpawnEntity(EntityFactory.Balloon(new Vector2(-60f, -250f)));
        g.SpawnEntity(EntityFactory.Ball   (new Vector2( 40f, -160f)));
        g.SpawnEntity(EntityFactory.Ball   (new Vector2(-40f, -160f)));

        g.SpawnEntity(EntityFactory.FloatingBall(new Vector2(140f, -208f)));
        g.SpawnEntity(EntityFactory.FloatingBall(new Vector2(100f, -216f)));
        g.SpawnEntity(EntityFactory.FloatingBall(new Vector2( 60f, -212f)));

        g.SpawnEntity(EntityFactory.Stalker(new Vector2(180f, -200f)));
    }

    // Tile-grid position helper: world coords from (col, row) in Chunk.TileSize units plus
    // an optional pixel vertical offset (e.g. body radius above a floor row or below a ceiling).
    private static Vector2 AtTile(float col, float row, float dyPx = 0f)
        => new(col * Chunk.TileSize, row * Chunk.TileSize + dyPx);

    private static void PopulateArena(Simulation g)
    {
        // Bounded room (Levels/arena.json): floor at tile y = 6, walls at x <= -12 and
        // x >= 20, ceiling at y <= -10 (open interior x ∈ [-11..19], y ∈ [-9..5]).
        g.SpawnEntity(EntityFactory.Stalker(AtTile(-6f,  6f, -Chunk.TileSize)));
        g.SpawnEntity(EntityFactory.Stalker(AtTile( 4f,  6f, -Chunk.TileSize)));
        g.SpawnEntity(EntityFactory.Stalker(AtTile(14f,  6f, -Chunk.TileSize)));

        // Ammo. Coral floating balls the player can slash into stalkers for big
        // chip damage; the impact system will dent the walls if they ricochet hard.
        g.SpawnEntity(EntityFactory.FloatingBall(AtTile(-5f,  -2.5f)));
        g.SpawnEntity(EntityFactory.FloatingBall(AtTile( 9.5f, -2.5f)));

        // A pair of turrets perched inside the upper corners below the ceiling (y = -9).
        g.SpawnEntity(EntityFactory.Turret(AtTile(-9.5f, -9f, 14f)));
        g.SpawnEntity(EntityFactory.Turret(AtTile(18.0f, -9f, 14f)));
    }

    // Plateau floor at tile y = 6 (x ∈ [-18, 18]).
    private static readonly Vector2 TrainingPlayerSpawn = AtTile(-8f, 6f, -24f);

    private static void PopulateTraining(Simulation g)
    {
        // Plateau: solid for tile x ∈ [-18, 18], top at tile y = 6.
        // Dummy home is the plateau center, body resting on the floor.
        var home = AtTile(0.5f, 6f, -24f);
        const float MaxDrift = 150f;   // px from home before the dummy auto-resets

        var (dummy, ctrl) = g.AddSecondaryPlayer(home);

        // Juggling drill: a ball that breaks on any tile contact and reappears at
        // its spawn point, five tiles above the plateau floor (floor top at tile
        // y = 6). Off to the player-spawn side so the rally has open air away
        // from the dummy's attack cycle.
        g.SpawnEntity(EntityFactory.Practice(AtTile(-4f, 1f)));

        // Free-practice spring dummy on the far side of the sparring dummy (plateau floor
        // top at tile y = 6), clear of its attack cycle.
        g.SpawnEntity(SpringDummy.OnTile(9, 6));

        // Dummy attack script, driven as a pure function of the sim clock + sim
        // state (positions, facing) — deterministic and rollback-safe for the same
        // reason entity AI is: it reads only sim state and is re-derived on replay.
        // Cycle: face the player → attack (alternating slash / stab) → idle.
        //
        // NOTE: this stage drives secondary player 0's controller from the ticker.
        // Don't combine it with the two-input Step(p0, p1) netcode path — both
        // would inject into the same controller each frame.
        const int CycleFrames    = 150;  // 2.5 s at 60 fps
        const int AttackStart    = 30;   // cycle frame the button goes down
        const int StabHoldFrames = 20;   // > the 0.2 s click window ⇒ reads as a stab

        g.AddTicker(t =>
        {
            // Auto-reset: killed, knocked off the plateau, or otherwise displaced.
            // Void falls for all players (P1, config P2, dummy) go through Stage.VoidY.
            if (!dummy.IsAlive || Vector2.Distance(dummy.Body.Position, home) > MaxDrift)
                dummy.Respawn(home);

            var hero = g.Player;

            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            int cf        = frame % CycleFrames;
            bool stabTurn = (frame / CycleFrames) % 2 == 1;

            Vector2 toPlayer = hero.Body.Position - dummy.Body.Position;
            int wantFacing = toPlayer.X >= 0f ? 1 : -1;
            Vector2 dir = toPlayer.LengthSquared() < 1f
                ? new Vector2(wantFacing, 0f)
                : Vector2.Normalize(toPlayer);

            var input = new PlayerInput
            {
                // Default aim: at the player. Slash direction comes from
                // mouse-relative-to-body; the stab frames override this below.
                MouseWorldPosition = dummy.Body.Position + dir * 60f,
            };

            // One frame of directional input right before the attack flips Facing
            // toward the player (ground facing tracks horizontal input). Gated on
            // a mismatch so the dummy doesn't creep — a single frame of walk accel
            // is ~1 px, and MaxDrift catches any slow accumulation.
            if (cf == AttackStart - 1 && dummy.Facing != wantFacing)
            {
                if (wantFacing > 0) input.Right = true; else input.Left = true;
            }

            // Walk back to the post between attacks. The stab's grounded lunge
            // glides the dummy ~25 px toward its target each stab turn — rather
            // than letting that accumulate into a MaxDrift reset, the dummy
            // re-centers itself outside the attack window.
            //
            // BUT not while it's recently been hit: otherwise the re-center input
            // fights the player's knockback every frame and the dummy reads as
            // "stuck in place" — it strolls back the instant a hit displaces it.
            // Hold off until it's been un-hit for ReturnDelaySeconds so the
            // knockback (and the percent-scaled launches at higher %) actually land.
            const float ReturnDelaySeconds = 0.9f;
            int returnDelayFrames = SimFrames.FromSeconds(ReturnDelaySeconds, Simulation.FixedDt);
            bool recentlyHit = dummy.Combat.HitstunActive || dummy.Combat.StunActive
                || (dummy.Combat.LastHitFrame > 0
                    && dummy.Frame - dummy.Combat.LastHitFrame < returnDelayFrames);

            bool inAttackWindow = cf >= AttackStart - 1 && cf < AttackStart + StabHoldFrames + 8;
            float dxHome = home.X - dummy.Body.Position.X;
            if (!inAttackWindow && !recentlyHit && MathF.Abs(dxHome) > 4f)
            {
                if (dxHome > 0f) input.Right = true; else input.Left = true;
            }

            if (!stabTurn)
            {
                // Slash: 1-frame click (release next frame ⇒ Click intent).
                input.LeftClick = cf == AttackStart;
            }
            else
            {
                // Stab: hold past the click window while the cursor swipes outward
                // toward the player; the release frame's default mouse position
                // still sits along `dir`, so the press→release swipe reads as a
                // clean stab gesture in that direction.
                int hold = cf - AttackStart;
                if (hold >= 0 && hold < StabHoldFrames)
                {
                    input.LeftClick = true;
                    input.MouseWorldPosition = dummy.Body.Position
                        + dir * (10f + 80f * hold / (StabHoldFrames - 1f));
                }
            }

            ctrl.InjectInput(input);
        });
    }

    private static void PopulateSandbox(Simulation g)
    {
        // flat.json's floor surface is world tile y = 6; a body rests one radius
        // above it. Spawned to the player's right, far enough out that you can
        // watch it close the distance before it starts swinging.
        const float floorTopY = 6 * Chunk.TileSize;
        g.SpawnEntity(EnemyFactory.Create(EntityKind.Template,
                                          new Vector2(120f, floorTopY - 11f)));
    }

    // The fighter roster, left to right in FighterRoster.All order, starting well to the
    // player's right. 170 px apart is under the brains' alert ranges (240..540), so the
    // nearest one or two engage as you approach while the far end of the row waits —
    // except the Turret, whose rail reach is the point of it. flat.json spans world x
    // −528..704 (Extents 3), so the row stays on the floor.
    private static readonly EntityKind[] FighterRow =
    {
        EntityKind.Brick, EntityKind.Sprinter, EntityKind.Gunner,
        EntityKind.Flyer, EntityKind.Builder,  EntityKind.FighterTurret,
    };

    // The fighter gauntlet's order: Fights/wave4_gatecrash_league.md's ratings (40 fighters,
    // 2026-10-02, sampled 16 a pair), lowest first. Names are league participant names (roster or package).
    private static readonly string[] GauntletOrder =
    {
        "Sprinter", "ExampleBrawler", "Flyer", "Kestrel", "Builder", "Turret", "Bulwark", "Gunner",
        "Skirmish", "Gravemantle", "Sapper", "Wraith", "Brick", "Breacher", "Vanguard", "Sentinel",
        "Mason", "Harrier", "Ironshot", "Lancer", "Phalanx", "Arrowhawk", "Twinbarrel",
        "Stonecreep", "Ironmaw", "Thornback", "Hollowstep", "Thornrush", "Tripwire", "Thornbull",
        "Bullrush", "Gritmaul", "Ironwing", "Gatecrash", "Wardstep", "Ironhide", "Cinderhoof",
        "Bramblehorn", "Brambleram", "Gravemarch",
    };
    private const int GauntletRoomTiles = 64, GauntletFloorRow = 14;

    // A closed box: two-tile walls, a two-tile roof, a flat floor. Closed so nobody
    // (player, fighter, flyer) can leave the fight by falling or flying off an edge.
    private static ChunkMap GauntletRoom()
    {
        var sb = new System.Text.StringBuilder();
        for (int row = 0; row < GauntletFloorRow + 2; row++)
        {
            sb.Append('\n');
            for (int col = 0; col < GauntletRoomTiles; col++)
                sb.Append(row < 2 || row >= GauntletFloorRow || col < 2 || col >= GauntletRoomTiles - 2 ? 'X' : 'O');
        }
        return AsciiTerrain.FromAscii(sb.ToString());
    }

    // Each fighter compiles under its own slot kind into the sim's blueprint table (so a
    // restore rehydrates the right one) on Teams.Enemies, so fighters never target or hit
    // each other. Progress lives in g.StageVars, never in closure fields, so it rolls back:
    //   [0] index of the next fighter, [1] player deaths already handled,
    //   [2] frame the next fighter may enter, [3] 1 while a fighter is in the room.
    private static void PopulateFighterGauntlet(Simulation g)
    {
        var all   = FighterLeague.AllParticipants();
        var model = new PhysicsCostModel();
        var kinds = new List<EntityKind>(GauntletOrder.Length);
        foreach (var name in GauntletOrder)
        {
            // A fighter that is not in this checkout is skipped: competition base branches
            // hide the holdout packages, and the run should still play without them.
            var p = all.Find(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (p == null) continue;
            var spec = p.Make();
            spec.Kind = EntityKinds.FighterSlot(kinds.Count);
            spec.Team = Teams.Enemies;
            // The room is the whole world: every fighter knows where the player is.
            spec.AlertRange = MathF.Max(spec.AlertRange, GauntletRoomTiles * Chunk.TileSize);
            var r = FighterCompiler.Compile(spec, model);
            if (!r.IsValid)
                throw new InvalidOperationException($"fighter_gauntlet: '{spec.Name}' is invalid:\n{r.Report()}");
            g.Blueprints[spec.Kind] = r.Blueprint;
            kinds.Add(spec.Kind);
        }

        var v      = g.StageVars;
        int delay  = SimFrames.FromSeconds(1.5f, Simulation.FixedDt);
        var enter  = new Vector2((GauntletRoomTiles - 16) * Chunk.TileSize, GauntletFloorRow * Chunk.TileSize - 14f);
        v[0] = 0; v[1] = g.PlayerDeaths; v[2] = delay; v[3] = 0;

        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            Entity current = null;
            foreach (var e in g.Entities)
                if (!e.IsDead && EntityKinds.IsFighter(e.Kind)) current = e;

            // The player died (and has already respawned at the start): clear the room
            // and start over from the first fighter.
            if (g.PlayerDeaths != v[1])
            {
                v[1] = g.PlayerDeaths;
                if (current != null) current.Health = 0f;
                current = null;
                v[0] = 0; v[2] = frame + delay; v[3] = 0;
            }
            if (current != null) return;
            // The fighter in the room just died: queue the next one.
            if (v[3] == 1) { v[0]++; v[3] = 0; v[2] = frame + delay; }
            if (v[0] >= kinds.Count || frame < v[2]) return;

            var f = new BlueprintEnemy(g.Blueprints[kinds[v[0]]], enter);
            f.SeedBrain(BrainRandom.Mix((ulong)v[1], (ulong)v[0] + 1));
            g.SpawnEntity(f);
            v[3] = 1;
        });
    }

    private static void PopulateFighters(Simulation g)
    {
        const float floorTopY = 6 * Chunk.TileSize;
        for (int i = 0; i < FighterRow.Length; i++)
        {
            float x = -300f + i * 170f;
            // Dropped from a little above the floor; the flyer starts at its hover height.
            float y = FighterRow[i] == EntityKind.Flyer ? floorTopY - 90f : floorTopY - 20f;
            g.SpawnEntity(EnemyFactory.Create(FighterRow[i], new Vector2(x, y)));
        }
    }

    // Where each Aspid wave appears: high, spread across the hall, and never
    // right on top of the spawn point. Three is enough to watch the separation
    // steering spread them out and to layer fans from different angles.
    private static readonly Vector2[] AspidSpawns =
    {
        new(-190f, -90f), new(150f, -120f), new(330f, -60f),
    };
    private const float AspidWaveSeconds = 4f;

    private static void PopulateAspid(Simulation g)
    {
        SpawnAspidWave(g);

        // Respawn: on each 4 s beat, if every Aspid is dead, send the next wave.
        // A pure function of sim time + live entities — no closure counter — so
        // it replays identically under rollback.
        int waveFrames = SimFrames.FromSeconds(AspidWaveSeconds, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % waveFrames != 0) return;
            foreach (var e in g.Entities)
                if (e.Kind == EntityKind.Aspid && !e.IsDead) return;
            SpawnAspidWave(g);
        });

        // Ammo: weightless balls to slash up into an Aspid.
        const float floorTopY = 8 * Chunk.TileSize;
        g.SpawnEntity(EntityFactory.FloatingBall(new Vector2(-60f, floorTopY - 40f)));
        g.SpawnEntity(EntityFactory.FloatingBall(new Vector2( 90f, floorTopY - 40f)));
    }

    private static void SpawnAspidWave(Simulation g)
    {
        foreach (var p in AspidSpawns)
            g.SpawnEntity(EnemyFactory.Create(EntityKind.Aspid, p));
    }

    // Gauntlet encounter layout in tile coordinates (eight chunks, tile x 0..127;
    // every chunk shares a floor whose top surface is tile row 12).
    //   cx 0..2  (tile x   0.. 47) gallery   — one Bastion, two consumable pillars
    //   cx 3..4  (tile x  48.. 79) terraces  — three Pouncers on stacked platforms
    //   cx 5..6  (tile x  80..111) tunnel    — Latchers on a ceiling, then a pinch point
    //   cx 7     (tile x 112..127) chamber   — one of each, in a walled room
    private static void PopulateGauntlet(Simulation g)
    {
        // ── Gallery (cx 1-2) ────────────────────────────────────────────────
        // Bastion perches on the cx=2 platform (tile x 41..47, top row 8).
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Bastion, AtTile(44.5f, 8f, -14f)));

        // ── Terraces (cx 3-4) ───────────────────────────────────────────────
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Pouncer, AtTile(51.5f, 5f, -11f)));  // cx3 upper terrace
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Pouncer, AtTile(62.0f, 8f, -11f)));  // cx3 lower terrace
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Pouncer, AtTile(68.0f, 6f, -11f)));  // cx4 terrace

        // ── Tunnel (cx 5-6) ─────────────────────────────────────────────────
        // Spawned just under the corridor ceiling (underside at row 7) so they latch on frame 1.
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Latcher, AtTile( 87.5f,  7f,  11f)));
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Latcher, AtTile( 97.5f,  7f,  11f)));
        // Floor-level crawler by the pinch point.
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Latcher, AtTile(106.25f, 12f, -10f)));

        // ── Final chamber (cx 7) ────────────────────────────────────────────
        // Bastion on elevated platform (tile x 122..126, top row 7); cover stub at tile x 117.
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Bastion, AtTile(124.5f,  7f, -14f)));
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Pouncer, AtTile(119.0f, 12f, -11f)));
        g.SpawnEntity(EntityFactory.CreateEnemy(EntityKind.Latcher, AtTile(121.5f, 12f, -10f)));

        // Ammo: weightless balls in open air above the floor (row 12).
        g.SpawnEntity(EntityFactory.FloatingBall(AtTile( 18.5f, 9.5f)));
        g.SpawnEntity(EntityFactory.FloatingBall(AtTile( 72.0f, 8.5f)));
        g.SpawnEntity(EntityFactory.FloatingBall(AtTile(119.5f, 9.5f)));
    }

    // Zeus on the spire. The statue's position has to be exact rather than
    // approximately-above-the-summit: the blueprint sets GravityScale 0 (the statue must
    // not fall into the crater its own beams dig), so nothing settles it onto the
    // surface. It is derived from the geometry below instead of written as a literal.
    //
    // Tower geometry, mirrored from scripts/gen-tower.py. These numbers are the contract
    // between the generated terrain and everything placed on it — change them in the
    // generator and they must change here too, or the statue ends up buried in the summit
    // and the flocks spawn inside the stonework. ZeusHillTests pins the pairing.
    private const int TowerGroundTileY = 13;
    private const int TowerHeight      = 150;
    private const int TowerTopTileY    = TowerGroundTileY - TowerHeight;  // -137, summit surface
    private const int TowerBaseHalf    = 18;   // 37 tiles across where it meets the plain
    private const int TowerSpireHalf   = 5;    // 11 tiles across where the taper hands over
    private const int TowerTaperRise   = 3;    // rows of rise per tile of run per side (3:1)
    private const int TowerSpireRise   = (TowerBaseHalf - TowerSpireHalf) * TowerTaperRise;
    private const int TowerTopRise     = TowerHeight - 1;

    // Rows above the ground surface at which a flock holds station. Evenly spaced over
    // the 150-tile climb rather than tied to any feature of the stonework — the spire has
    // no decks to hang them off, so the only thing left to be periodic in is height.
    private static readonly int[] FlockRises = { 25, 50, 75, 100, 125 };

    // Shrike stations, sitting in the gaps BETWEEN the flock heights — 50 apart, offset
    // from the flocks by ~12 tiles — so the climb alternates between the two hazards
    // instead of stacking them. The player meets a shrike alone, in clear air, before
    // ever meeting one while a flock is already on them.
    private static readonly int[] ShrikeRises = { 37, 87, 137 };

    // Half-width of the spire at world row gty — the same function the generator draws
    // with. Everything placed against the tower's FACE has to ask this rather than assume
    // a width, because the face moves as you climb.
    private static int TowerHalfAt(int gty)
    {
        int rise = (TowerGroundTileY - 1) - gty;      // 0 for the first row above ground
        if (rise < TowerSpireRise) return TowerBaseHalf - rise / TowerTaperRise;
        int span = TowerTopRise - TowerSpireRise;     // the spire eases to 0 over this
        return (TowerSpireHalf * (TowerTopRise - rise) * 2 + span) / (2 * span);
    }

    private static void PopulateHill(Simulation g)
    {
        // Summit. The statue sits half a body above the top face, the same 16px offset
        // the old crown used.
        float summitTop = TowerTopTileY * Chunk.TileSize;
        g.SpawnEntity(EnemyFactory.Create(EntityKind.Zeus, new Vector2(0f, summitTop - 16f)));

        // Flocks at five heights up the spire, alternating sides so neither face is the
        // safe one to climb. The old tower hung them over its decks; a solid spire has no
        // decks, so they hold open air beside the face instead — which is also the only
        // place they CAN hold, since the stonework is solid all the way through.
        for (int i = 0; i < FlockRises.Length; i++)
            SpawnBirdFlock(g, TowerGroundTileY - 1 - FlockRises[i], leftSide: i % 2 == 0);

        // Shrikes between the flock heights, so the climb alternates between the hazard
        // you route around and the one that comes to you. Sides alternate the opposite
        // way to the flocks (flock 0 is west, shrike 0 is east), which keeps a station
        // and its neighbouring flock off the same face.
        for (int i = 0; i < ShrikeRises.Length; i++)
            SpawnShrikePair(g, TowerGroundTileY - 1 - ShrikeRises[i], leftSide: i % 2 == 1);

        // Ammo on the plain either side of the tower, clear of the footprint — the same
        // reason the other stages carry it, and a free readout of where a beam is.
        float groundTop = TowerGroundTileY * Chunk.TileSize;
        g.SpawnEntity(EntityFactory.FloatingBall(new Vector2(-480f, groundTop - 48f)));
        g.SpawnEntity(EntityFactory.FloatingBall(new Vector2( 480f, groundTop - 48f)));
    }

    // Three birds holding the airspace beside the spire at one height. The lane is
    // measured OUT from the tower's face at that row, not from world zero: at the base
    // the face is 18 tiles out and at the needle it is 5, so a fixed x that reads as open
    // sky up top is buried in stone at the bottom.
    //
    // A patrol leg covers ~190px ≈ 12 tiles and PatrolController always opens by flying
    // right, so a flock is placed at the end of its lane that makes the first sweep run
    // through the useful air: the west flock starts far out and sweeps in toward the
    // face, the east flock starts at the face and sweeps out. Either way the birds stay
    // inside LaneNear..LaneFar and never stall against the stonework.
    private const int LaneNear = 4;    // tiles of clearance from the tower's face
    private const int LaneFar  = 16;   // ...to the far end of the patrol lane

    private static void SpawnBirdFlock(Simulation g, int flockTileY, bool leftSide)
    {
        int half = TowerHalfAt(flockTileY);
        float y = flockTileY * Chunk.TileSize;
        float laneStart = leftSide
            ? -(half + LaneFar)  * Chunk.TileSize     // sweeping in toward the west face
            :  (half + LaneNear) * Chunk.TileSize;    // sweeping out from the east face

        for (int i = 0; i < 3; i++)
            g.SpawnEntity(EnemyFactory.Create(EntityKind.Bird,
                new Vector2(laneStart + i * 18f, y + (i % 2 == 0 ? 0f : -20f))));
    }

    // Two shrikes holding station beside the spire, placed with exactly the same
    // face-relative lane maths as a bird flock — same lane, same altitude — because the
    // point is that a shrike LOOKS like one more bird until it turns and hovers. Reusing
    // TowerHalfAt here rather than a fixed x is not cosmetic: the face is 18 tiles out at
    // the base and 5 at the needle, so a literal that reads as open sky up top is buried
    // in stonework at the bottom. See Entities/Enemies/Types/ShrikeEnemy.cs.
    //
    // Two rather than three: a shrike craters what it goes off over, and the spire is
    // hardened rock — the blast won't open the face, so a third would only add noise to
    // a read the player is meant to be able to make.
    private static void SpawnShrikePair(Simulation g, int shrikeTileY, bool leftSide)
    {
        int half = TowerHalfAt(shrikeTileY);
        float y = shrikeTileY * Chunk.TileSize;
        float laneStart = leftSide
            ? -(half + LaneFar)  * Chunk.TileSize      // sweeping in toward the west face
            :  (half + LaneNear) * Chunk.TileSize;     // sweeping out from the east face

        for (int i = 0; i < 2; i++)
            g.SpawnEntity(EnemyFactory.Create(EntityKind.Shrike,
                new Vector2(laneStart + i * 26f, y + (i % 2 == 0 ? 0f : -20f))));
    }

    // Masses for both "weights" rows, lightest first. Spans the roster (Aspid-light
    // 0.3 → player 2.5 → Bastion 40) so a knockback change can be read across it.
    private static readonly float[] WeightMasses = { 0.3f, 0.6f, 1f, 1.5f, 2.5f, 4f, 8f, 40f };
    private const float WeightSlotSpacing = 50f;
    private const float WeightRowInset    = 60f;   // first slot's distance from spawn

    // Slot i's spawn point on the given side (−1 passive row, +1 active row), resting
    // a body of `radius` just above the floor.
    private static Vector2 WeightSlot(int i, int side, float radius)
    {
        const float floorTopY = 6 * Chunk.TileSize;
        return new Vector2(side * (WeightRowInset + i * WeightSlotSpacing), floorTopY - radius - 1f);
    }

    private static void PopulateWeights(Simulation g)
    {
        for (int i = 0; i < WeightMasses.Length; i++)
        {
            g.SpawnEntity(WeightBall(i));
            g.SpawnEntity(WeightSparrer(i));
        }

        // Respawn anything killed, at its slot. Slots are identified by (kind, mass) —
        // each mass appears once per row — so this is a pure function of sim state and
        // replays identically under rollback. Checked every 2 s, not every frame, so a
        // kill reads as a kill before the replacement drops in.
        int period = SimFrames.FromSeconds(2f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            for (int i = 0; i < WeightMasses.Length; i++)
            {
                bool ball = false, sparrer = false;
                foreach (var e in g.Entities)
                {
                    if (e.IsDead || e.Mass != WeightMasses[i]) continue;
                    if (e.Kind == EntityKind.Generic)  ball    = true;
                    if (e.Kind == EntityKind.Sparring) sparrer = true;
                }
                if (!ball)    g.SpawnEntity(WeightBall(i));
                if (!sparrer) g.SpawnEntity(WeightSparrer(i));
            }
        });
    }

    // Passive: a plain ball, radius growing with the cube root of mass (so the row
    // reads light → heavy at a glance), shaded pale → dark the same way. No drag and
    // no impact profile — a passive prop, and it shouldn't dig through the walls.
    private static Entity WeightBall(int i)
    {
        float m = WeightMasses[i];
        float r = 3f + 3f * MathF.Cbrt(m / WeightMasses[0]);   // 6 px … ~18 px
        float shade = (float)i / (WeightMasses.Length - 1);
        return new Entity(new PhysicsBody(Polygon.CreateRegular(r, 8), WeightSlot(i, -1, r)), health: 5f)
        {
            Mass    = m,
            Color   = Color.Lerp(new Color(170, 210, 255), new Color(20, 40, 110), shade),
            Faction = Faction.Neutral,
            Sprite  = Sprites.Ball(r),
        };
    }

    // Active: the Sparring blueprint with this slot's mass.
    private static Entity WeightSparrer(int i)
    {
        var e = EnemyFactory.Create(EntityKind.Sparring, WeightSlot(i, +1, 10f));   // blueprint Radius
        e.Mass = WeightMasses[i];
        return e;
    }

    // hover_targets slots: (x, radius, mass as a multiple of the player's), lightest
    // nearest spawn. Centers sit at standing head height on the weights.json floor.
    private static readonly (float X, float Radius, float MassRatio)[] HoverSlots =
    {
        ( 60f,  5f, 0.25f),
        (120f,  8f, 1f),
        (200f, 13f, 4f),
    };
    private const float HoverTargetY = 6 * Chunk.TileSize - 28f;

    private static HoverTarget HoverTargetAt(int i)
    {
        var (x, r, ratio) = HoverSlots[i];
        float shade = (float)i / (HoverSlots.Length - 1);
        return new HoverTarget(new Vector2(x, HoverTargetY), r, ratio * PlayerMass,
            Color.Lerp(new Color(255, 220, 120), new Color(170, 40, 40), shade));
    }

    private const float PlayerMass = 2.5f;   // PlayerCharacter.Mass's default

    private static void PopulateHoverTargets(Simulation g)
    {
        // Refill any empty slot every frame — the target's own countdown is the delay.
        // Slots are identified by mass (each appears once), so this is a pure function
        // of sim state and replays identically under rollback.
        var live = new bool[HoverSlots.Length];
        g.AddTicker(_ =>
        {
            System.Array.Clear(live);
            foreach (var e in g.Entities)
            {
                if (e.IsDead || e.Kind != EntityKind.HoverTarget) continue;
                for (int i = 0; i < HoverSlots.Length; i++)
                    if (e.Mass == HoverSlots[i].MassRatio * PlayerMass) live[i] = true;
            }
            for (int i = 0; i < HoverSlots.Length; i++)
                if (!live[i]) g.SpawnEntity(HoverTargetAt(i));
        });
    }

    // Warden stage geometry (Levels/warden.json): floor surface at tile row 12.
    private const float WardenFloorTopY = 12 * Chunk.TileSize;
    private static readonly Vector2 WardenPlayerSpawn = new(6 * Chunk.TileSize, WardenFloorTopY - 30f);
    private static readonly Vector2[] WardenSpawns =
    {
        new(58 * Chunk.TileSize, WardenFloorTopY - 16f),    // right: must climb the 1- and 2-block steps
        new(-28 * Chunk.TileSize, WardenFloorTopY - 16f),   // left: stuck behind the 3-block wall
    };

    private static void PopulateWarden(Simulation g)
    {
        foreach (var p in WardenSpawns) g.SpawnEntity(new WardenEnemy(p));

        // Respawn a slot's Warden (on the 3 s beat) once it is dead. A slot is "empty"
        // when no live Warden is on its side of the 3-block wall — which neither of
        // them can cross, so the split holds however far they chase. A pure function
        // of sim state, so it replays identically under rollback.
        const float wallX = -19.5f * Chunk.TileSize;
        int period = SimFrames.FromSeconds(3f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            foreach (var spawn in WardenSpawns)
            {
                bool left = spawn.X < wallX, alive = false;
                foreach (var e in g.Entities)
                    if (e.Kind == EntityKind.Warden && !e.IsDead
                        && (e.Body.Position.X < wallX) == left) alive = true;
                if (!alive) g.SpawnEntity(new WardenEnemy(spawn));
            }
        });
    }

    private static readonly Vector2[] SpearmanSpawns =
    {
        new(20 * Chunk.TileSize, WardenFloorTopY - 3 * Chunk.TileSize - SpearmanEnemy.HalfHeight - 1f),   // the ledge
        new(-12 * Chunk.TileSize, WardenFloorTopY - SpearmanEnemy.HalfHeight - 1f),                        // the left floor
    };

    private static void PopulateSpearman(Simulation g)
        => KeepStocked(g, EntityKind.Spearman, SpearmanSpawns, p => new SpearmanEnemy(p));

    private static readonly Vector2[] PulserSpawns =
    {
        new(28 * Chunk.TileSize, WardenFloorTopY - 3 * Chunk.TileSize - PulserEnemy.BodyRadius - 1f),   // the ledge
        new(-12 * Chunk.TileSize, WardenFloorTopY - PulserEnemy.BodyRadius - 1f),                        // the left floor
    };

    private static void PopulatePulser(Simulation g)
        => KeepStocked(g, EntityKind.Pulser, PulserSpawns, p => new PulserEnemy(p));

    // Spawn one `kind` at each of `spawns`, then keep that many alive: on the 3 s beat,
    // refill the spawn point farthest from every live one. A pure function of sim
    // state, so it replays under rollback.
    private static void KeepStocked(Simulation g, EntityKind kind, Vector2[] spawns, Func<Vector2, Entity> make)
    {
        foreach (var p in spawns) g.SpawnEntity(make(p));

        int period = SimFrames.FromSeconds(3f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            var live = new List<Vector2>();
            foreach (var e in g.Entities)
                if (e.Kind == kind && !e.IsDead) live.Add(e.Body.Position);
            while (live.Count < spawns.Length)
            {
                Vector2 best = spawns[0];
                float bestD = -1f;
                foreach (var spawn in spawns)
                {
                    float d = float.MaxValue;
                    foreach (var l in live) d = MathF.Min(d, Vector2.DistanceSquared(l, spawn));
                    if (d > bestD) { bestD = d; best = spawn; }
                }
                g.SpawnEntity(make(best));
                live.Add(best);
            }
        });
    }

    // Warlord stage geometry (Levels/warlord.json): floor surface at tile row 12.
    private const float WarlordFloorTopY = 12 * Chunk.TileSize;
    private static readonly Vector2 WarlordPlayerSpawn = new(-10 * Chunk.TileSize, WarlordFloorTopY - 30f);
    private static readonly Vector2 WarlordSpawn       = new( 18 * Chunk.TileSize, WarlordFloorTopY - WarlordEnemy.Radius - 2f);

    private static void PopulateWarlord(Simulation g)
    {
        g.SpawnEntity(new WarlordEnemy(WarlordSpawn));

        // Respawn on the 4 s beat once no Warlord is alive. Pure function of sim state.
        int period = SimFrames.FromSeconds(4f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            foreach (var e in g.Entities)
                if (e.Kind == EntityKind.Warlord && !e.IsDead) return;
            g.SpawnEntity(new WarlordEnemy(WarlordSpawn));
        });
    }

    private static readonly Vector2 PrismSpawn = new(18 * Chunk.TileSize, WarlordFloorTopY - PrismEnemy.FootDrop - 2f);

    private static void PopulatePrism(Simulation g)
    {
        g.SpawnEntity(new PrismEnemy(PrismSpawn));

        // Respawn on the 4 s beat once no Prism is alive. Pure function of sim state.
        int period = SimFrames.FromSeconds(4f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            foreach (var e in g.Entities)
                if (e.Kind == EntityKind.Prism && !e.IsDead) return;
            g.SpawnEntity(new PrismEnemy(PrismSpawn));
        });
    }

    private static readonly Vector2 QuillbackSpawn = new(18 * Chunk.TileSize, WarlordFloorTopY - QuillbackEnemy.HalfHeight - 2f);

    private static void PopulateQuillback(Simulation g)
    {
        g.SpawnEntity(new QuillbackEnemy(QuillbackSpawn));

        // Respawn on the 4 s beat once no Quillback is alive. Pure function of sim state.
        int period = SimFrames.FromSeconds(4f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            foreach (var e in g.Entities)
                if (e.Kind == EntityKind.Quillback && !e.IsDead) return;
            g.SpawnEntity(new QuillbackEnemy(QuillbackSpawn));
        });
    }

    // Four tiles off the right wall (tile x 62), so there is room to get behind it.
    private static readonly Vector2 StormcallerSpawn = new(58 * Chunk.TileSize, WarlordFloorTopY - StormcallerEnemy.HalfHeight - 2f);

    private static void PopulateStormcaller(Simulation g)
    {
        g.SpawnEntity(new StormcallerEnemy(StormcallerSpawn));

        // Respawn on the 4 s beat once no Stormcaller is alive. Pure function of sim state.
        int period = SimFrames.FromSeconds(4f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            foreach (var e in g.Entities)
                if (e.Kind == EntityKind.Stormcaller && !e.IsDead) return;
            g.SpawnEntity(new StormcallerEnemy(StormcallerSpawn));
        });
    }

    private const int FrogSeedCount = 24;

    private static void SpawnFrogs(Simulation g)
    {
        // Two tiles apart, from just right of the player's spawn to near the right wall.
        for (int i = 0; i < FrogSeedCount; i++)
            g.SpawnEntity(new FrogEnemy(new Vector2((2 + 2 * i) * Chunk.TileSize,
                                                    WarlordFloorTopY - FrogEnemy.Height * 0.5f - 2f)));
    }

    private static void PopulateFrogs(Simulation g)
    {
        SpawnFrogs(g);

        // A new swarm on the 4 s beat once no frog is alive. Pure function of sim state.
        int period = SimFrames.FromSeconds(4f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            foreach (var e in g.Entities)
                if (e is FrogEnemy && !e.IsDead) return;
            SpawnFrogs(g);
        });
    }

    private static readonly Vector2 WizardSpawn = new(220f, 12 * Chunk.TileSize - 12f);

    private static void PopulateWizard(Simulation g)
    {
        g.SpawnEntity(new WizardEnemy(WizardSpawn));

        // Respawn on the 3 s beat once no Wizard is alive. Pure function of sim state.
        int period = SimFrames.FromSeconds(3f, Simulation.FixedDt);
        g.AddTicker(t =>
        {
            int frame = (int)MathF.Round(t / Simulation.FixedDt);
            if (frame == 0 || frame % period != 0) return;
            foreach (var e in g.Entities)
                if (e.Kind == EntityKind.Wizard && !e.IsDead) return;
            g.SpawnEntity(new WizardEnemy(WizardSpawn));
        });
    }

    private static void PopulatePlain(Simulation g)
    {
        // Floor sits at world tile y = 6; a standing body centers roughly one
        // tile above the floor surface. Skirmishers spawn on the
        // flat section, one to each side of the player so the engagement reads
        // immediately on stage load. Built via EnemyFactory so the blueprint
        // (radius / health / FSM lists) is the single source of truth — swap
        // EntityKind here to test other registered enemies.
        const float floorY = 6 * Chunk.TileSize - Chunk.TileSize;
        g.SpawnEntity(EnemyFactory.Create(EntityKind.Skirmisher, new Vector2(-100f, floorY)));
        g.SpawnEntity(EnemyFactory.Create(EntityKind.Skirmisher, new Vector2( 140f, floorY)));

        // One shrike holding the air above them — the flat plain is the clearest
        // place to read a dive, since there is no terrain for it to clip on the
        // way in. Spawned to the right so its opening patrol leg carries it away
        // from the player before it turns back and notices them.
        g.SpawnEntity(EnemyFactory.Create(EntityKind.Shrike, new Vector2(180f, floorY - 90f)));

        // A couple of ammo balls so the player has something to chuck at the
        // brutes — mirrors the arena setup.
        g.SpawnEntity(EntityFactory.FloatingBall(new Vector2(-40f, 40f)));
        g.SpawnEntity(EntityFactory.FloatingBall(new Vector2( 80f, 40f)));
    }
}
