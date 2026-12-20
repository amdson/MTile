using System;

namespace MTile;

// Tag identifying an entity's concrete type for snapshot rehydration. The sim is
// polymorphic over Entity, so a restore that must *recreate* a despawned entity
// (one alive at the snapshot frame but gone now) needs to know which class to
// construct. Stored on each entity's EntityData component; consumed by
// EntityFactory.Rehydrate. (Restoring into a still-live entity uses the virtual
// RestoreState and doesn't consult this.)
public enum EntityKind
{
    Generic,        // balloons / balls (the base Entity class, parametrized by ctor)
    Stalker,
    Turret,
    Bullet,
    EnergyBall,
    SpitShot,       // the spitter plant's shot (SpitProjectile): an EnergyBall that hits like S1 and bursts
    LobbedArea,
    MassBall,       // eruption payload — coasting ball of build mass (see MassBall.cs)
    PullPoint,      // block-grab pulling point: owns the peel group + carried orb (see PullPointEntity.cs)
    Brute,          // MVP EnemyEntity subtype (see Plans/ENEMY_CAPABILITY_FRAMEWORK.md)
    PracticeBall,   // juggling target — breaks on tile contact, respawns at its spawn point

    // Factory-built enemy variants. Each blueprint registered with
    // EnemyFactory owns its own EntityKind so Rehydrate can dispatch to it.
    // Add new variants here as you draft new enemy types — names are the
    // single source of truth for snapshot identity across hosts and replays.
    Skirmisher,

    // Gauntlet trio (Levels/gauntlet.json, Stages "gauntlet"). Each is a
    // registered EnemyBlueprint — see EnemyFactory.RegisterBuiltIns.
    Bastion,        // rooted emplacement; charges a terrain-shredding rail shot
    Pouncer,        // hops surface to surface; damage scales with its fall speed
    Latcher,        // crawls walls/ceilings; telegraphed medium-range lash

    RailBolt,       // Bastion ordnance — fast, tile-breaking (see RailBoltProjectile)

    // Zeus — rooted statue boss on the "hill" stage. Three laser attacks
    // (heavy bolt / strike storm / raking sweep); see ZeusEnemy.cs.
    Zeus,

    // Bird — flying contact-damage hazard that patrols left and right. Pure
    // blueprint (no subclass); see EnemyFactory.RegisterBuiltIns.
    Bird,

    // Shrike — the bird's hunting cousin. Patrols like a Bird until the player
    // comes near, then hovers, dives, and detonates on whatever it reaches.
    // Pure blueprint; see Entities/Enemies/Types/ShrikeEnemy.cs.
    Shrike,

    // Copy-and-edit starting point for a new enemy — Entities/Enemies/Types/TemplateEnemy.cs.
    // Spawn it on the "sandbox" stage.
    Template,

    // Aspid — Primal Aspid homage: slow flier that holds range above the player
    // and fires fans of three slow fireballs. See Entities/Enemies/Types/AspidEnemy.cs.
    Aspid,
    AspidFireball,  // Aspid ordnance (AspidFireballProjectile)

    // Sparring — plain melee enemy for the "weights" stage: waits in place until the
    // player comes near (ProximityChaseController). The stage overrides Mass per slot.
    Sparring,

    // Warden — armored player-sized walker, open only while it swings its one heavy
    // smash. Subclass (custom body + armor); see Entities/Enemies/Types/WardenEnemy.cs.
    Warden,

    // Wizard — fragile caster: waves of slow terrain-passing orbs + raised dirt
    // pillars. See Entities/Enemies/Types/WizardEnemy.cs.
    Wizard,
    WizardOrb,      // Wizard ordnance (WizardOrbProjectile)

    // Warlord — mobile duelist boss: cleave combo, ram, leap-slam, and a foam cage
    // it leaps into. Subclass; see Entities/Enemies/Types/WarlordEnemy.cs.
    Warlord,

    // Prism — player-sized boss that moves only by dashing and plants ray emitters.
    // Subclass; see Entities/Enemies/Types/PrismEnemy.cs.
    Prism,
    RayEmitter,     // a planted cone-ray node (Entities/RayEmitter.cs)

    // Quillback — small fast armored hedgehog boss: shell over a tiny HP bar, close-range
    // flurry/spin/roll, digs and builds, a punishable quill storm at range.
    // Subclass; see Entities/Enemies/Types/QuillbackEnemy.cs.
    Quillback,

    // Spearman — minion-tier walker: a long telegraphed stab along a tracked-then-locked
    // line, a spear that regrows after every thrust (open until it does), and a snap
    // parry that stabs projectiles out of the air. Subclass; see
    // Entities/Enemies/Types/SpearmanEnemy.cs.
    Spearman,

    // Pulser — slow, tough surface-crawler (gravity off while touching terrain) with
    // one move: a long-charged, terrain-occluded pulse. Subclass; see
    // Entities/Enemies/Types/PulserEnemy.cs.
    Pulser,

    // Spawner — destructible nest that keeps up to N of one enemy kind alive near it.
    // See Entities/EnemySpawner.cs.
    Spawner,

    // ── Fighters (Plans/FIGHTER_DESIGN_PLAN.md) ─────────────────────────────
    // Compiled from FighterSpecs by FighterCompiler and registered with EnemyFactory.
    // KEEP THIS BLOCK CONTIGUOUS AND LAST: EntityKinds.IsFighter is a range check.
    //
    // The six stock archetypes (Entities/Enemies/Fighters/FighterRoster.cs), registered
    // at startup. The turret archetype is FighterTurret because `Turret` is the older
    // TurretEnemy's kind.
    Brick,
    Sprinter,
    Gunner,
    Flyer,
    Builder,
    FighterTurret,

    // Scratch slots for the arena / forge / tests: re-registrable at will, because
    // EnemyFactory.Register overwrites and both spawn and rehydrate go through the
    // registry. Nothing is registered here at startup — rehydrating an unregistered
    // slot throws rather than quietly making a generic entity.
    FighterSlot0,
    FighterSlot1,
    FighterSlot2,
    FighterSlot3,
    FighterSlot4,
    FighterSlot5,
    FighterSlot6,
    FighterSlot7,
    // 8..47: the fighter gauntlet gives each of its fighters its own kind, so a restore
    // rehydrates the right one from Simulation.Blueprints.
    FighterSlot8,  FighterSlot9,  FighterSlot10, FighterSlot11, FighterSlot12, FighterSlot13,
    FighterSlot14, FighterSlot15, FighterSlot16, FighterSlot17, FighterSlot18, FighterSlot19,
    FighterSlot20, FighterSlot21, FighterSlot22, FighterSlot23, FighterSlot24, FighterSlot25,
    FighterSlot26, FighterSlot27, FighterSlot28, FighterSlot29, FighterSlot30, FighterSlot31,
    FighterSlot32, FighterSlot33, FighterSlot34, FighterSlot35, FighterSlot36, FighterSlot37,
    FighterSlot38, FighterSlot39, FighterSlot40, FighterSlot41, FighterSlot42, FighterSlot43,
    FighterSlot44, FighterSlot45, FighterSlot46, FighterSlot47,

    // A fighter's mine (ActionKind.Mine, Entities/Projectiles/FighterMine.cs).
    FighterMine,
    GrabThrow,      // a player grab's released throw: carries the victim on (see GrabThrowEntity.cs)
    HoverTarget,    // weightless hit-physics target — despawns a few seconds after its first hit (see HoverTarget.cs)

    // Stormcaller — rooted boss at the far right of its stage: a stage-wide leftward
    // gale (push + a damaging gust every second), two telegraphed knockback strikes up
    // close, and bombs lobbed on a high slow arc. Subclass; see
    // Entities/Enemies/Types/StormcallerEnemy.cs.
    Stormcaller,
    StormBomb,      // Stormcaller ordnance (StormBombProjectile)
    StormBeam,      // Stormcaller run-phase beam of wind (StormBeam)
    StormIce,       // Stormcaller ice field (StormIceField)

    // Frog Swarm — a boss that is a crowd of one-block frogs that rest, hop and divide
    // (up to a cap). FrogMutant is the kamikaze variant a split sometimes produces.
    // Both are FrogEnemy; see Entities/Enemies/Types/FrogEnemy.cs.
    Frog,
    FrogMutant,

    // Plants (Plans/PLANT_SEEDS_PLAN.md) — rooted, owned, growable entities planted from
    // the seed bar. All five kinds exist from M1 so the parallel parcels never fight over
    // this enum; each is a PlantEntity subclass under Entities/Plants/. Thorns and the
    // block-eater may end up as tile tables (§9) — their kinds are reserved regardless.
    PlantSpitter,
    PlantSnapper,
    PlantSiegePod,

    // ── Tutorial props (Plans/TUTORIAL_PLAN.md, Entities/Tutorial/) ─────────────
    // All reserved up front so the parallel parcels never fight over this enum. Each is
    // rehydrated by one of the three per-parcel factories (TutorialGateFactory /
    // TutorialDummyFactory / TutorialTrapFactory), which EntityFactory.Rehydrate consults.
    // Gates
    TutorialDoor,         // tile-writing door: opens (clears its cells) when its channel fires, latches open
    TutorialCrystal,      // strike target; a signal source, optionally filtered by hit properties
    TutorialPlate,        // pressure plate; a signal source while a block or a body rests on it
    TutorialCheckpoint,   // moves Simulation.RespawnPoint when the player first enters it
    TutorialExit,         // end-of-stage trigger -> Simulation.OnStageExit
    // Dummies
    TutorialComboDummy,   // heals instantly unless three hits land as one chain
    TutorialShieldDummy,  // only a stunning hit (guard retaliate) hurts it
    TutorialThrowDummy,   // weighted grabbable body; returns home if lost
    TutorialBouncePod,    // rooted pogo target
    TutorialRegrowPod,    // pops and regrows; its group signals only while ALL are popped
    // Traps
    TutorialDartTrap,     // fires a guardable dart on a fixed rhythm
    TutorialDart,
    TutorialGrapeshot,    // slow-charging launcher: a guard-breaking fan that terrain stops
    TutorialPellet,

    // Hopshot — two-phase skirmisher: hops to a firing spot (creeping between hops),
    // then fires a fast burst. See Entities/Enemies/Types/HopshotEnemy.cs.
    // Spawn it on the "hopshot" stage. HopshotBolt is its round (bursts on blocks).
    Hopshot,
    HopshotBolt,

    // Player-summoned Minecraft-style timed explosive (RMB -> LMB in open air):
    // falls under gravity, pulses white ominously, can be batted around weakly by
    // either player, and detonates after a fuse to crater terrain and hurt everyone.
    // See Entities/TntExplosive.cs.
    TntExplosive,

    // DiveBird — flocking sky raptor with stylized 2-segment flapping animation:
    // alternates between soaring/swarming passes above the player and telegraphed
    // quadratic-Bezier swoop dives (high knockback, swattable via blade clank, 2 HP).
    // See Entities/Enemies/Types/DiveBirdEnemy.cs.
    DiveBird,

    // Stage-travel doorway (Entities/StagePortal.cs): the primary player entering it (Up,
    // EnterDoorAction) raises IEntitySpawner.RequestStage(destination). The home hub's doors and the
    // return-home door on stages reached from it. Offline adventure feature.
    StagePortal,

    // Free-practice training dummy: a weighted bag on a stiff spring post that wobbles
    // back after every hit, shows accumulated damage, breaks at zero and regenerates.
    // See Entities/SpringDummy.cs.
    SpringDummy,

    // The Hand — static block-placing boss (Entities/Enemies/Types/HandBossEnemy.cs, stage
    // "hand"), its arc head (lays a sinuous band of boss terrain) and its blast marker.
    HandBoss,
    HandArcHead,
    HandBlastMarker,
}

public static class EntityKinds
{
    // Every kind a FighterSpec can compile to. Rehydrate routes these to EnemyFactory
    // unconditionally so an unregistered one fails loudly.
    public static bool IsFighter(EntityKind k) => k >= EntityKind.Brick && k <= EntityKind.FighterSlot47;

    public const int FighterSlotCount = 48;

    public static EntityKind FighterSlot(int i)
    {
        if (i < 0 || i >= FighterSlotCount) throw new ArgumentOutOfRangeException(nameof(i), "Fighter slots are 0..47.");
        return EntityKind.FighterSlot0 + i;
    }
}
