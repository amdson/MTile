using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Factory constructors for the V1 entity zoo. Balloons + balls share the Entity
// class; they differ only in initial parameters (Mass, GravityScale, Health, Color).
// Add more constructors here as new entity flavors land.
public static class EntityFactory
{
    public static Entity Balloon(Vector2 pos) => new(
        new PhysicsBody(Polygon.CreateRegular(8f, 8), pos), health: 0.5f)
    {
        Mass         = 0.5f,
        GravityScale = 0f,
        Color        = Color.HotPink,
        Faction      = Faction.Neutral,
        Sprite       = Sprites.Balloon(8f),
    };

    public static Entity Ball(Vector2 pos) => MakeBall(pos, gravityScale: 1f, Color.SteelBlue);

    // Juggling drill target — see PracticeBall (breaks on tile contact, respawns).
    public static PracticeBall Practice(Vector2 spawn) => new(spawn);
    // Free-practice spring dummy standing on `anchor` (a floor point) — see SpringDummy.
    public static SpringDummy SpringDummy(Vector2 anchor) => new(anchor);

    // First active NPC. Walks toward the player on the ground and commits to a
    // telegraph→lunge attack when in range. See StalkerEnemy for the AI.
    public static StalkerEnemy Stalker(Vector2 pos) => new(pos);

    // Stationary ranged enemy. See TurretEnemy for the charge → fire cycle.
    public static TurretEnemy Turret(Vector2 pos) => new(pos);

    // Same crasher config as Ball but weightless — for the impact-damage test
    // chamber, where the player slashes balls into a wall without gravity
    // dropping them to the floor first.
    public static Entity FloatingBall(Vector2 pos) => MakeBall(pos, gravityScale: 0f, Color.Coral);

    private static Entity MakeBall(Vector2 pos, float gravityScale, Color color)
    {
        var body = new PhysicsBody(Polygon.CreateRegular(6f, 8), pos)
        {
            // Crasher config: terminal-ish falls (~400-500 px/s) break Dirt,
            // harder throws break Stone. Tuning lives in impact_profiles.json
            // under the "ball" key.
            Impact = ImpactProfiles.Build(ImpactProfiles.Ball),
        };
        return new Entity(body, health: 1.0f)
        {
            Mass         = 1.5f,
            GravityScale = gravityScale,
            Color        = color,
            Faction      = Faction.Neutral,
            Sprite       = Sprites.Ball(6f),
        };
    }

    // A fresh, live enemy of `kind` at `pos`, for anything that spawns enemies by kind at
    // runtime (EnemySpawner, stage scripts): a hand-written subclass (Spearman, Pulser,
    // Warlord, …), a blueprint in the sim's own table `local` (compiled league fighters in
    // their slot kinds), or one registered with EnemyFactory, in that order of lookup.
    public static Entity CreateEnemy(EntityKind kind, Vector2 pos,
                                     IReadOnlyDictionary<EntityKind, EnemyBlueprint> local = null)
    {
        if (local != null && local.TryGetValue(kind, out var bp)) return new BlueprintEnemy(bp, pos);
        var sub = SubclassEnemy(kind, pos);
        if (sub != null) return sub;
        if (EnemyFactory.IsRegistered(kind) || EntityKinds.IsFighter(kind)) return EnemyFactory.Create(kind, pos);
        throw new System.InvalidOperationException(
            $"EntityFactory.CreateEnemy: {kind} is not an enemy kind (no local blueprint, subclass, or registered blueprint).");
    }

    // The hand-written EnemyEntity subclasses, by kind (null for anything else). One
    // table shared by CreateEnemy and Rehydrate so a new subclass is added in one place.
    private static Entity SubclassEnemy(EntityKind kind, Vector2 pos) => kind switch
    {
        EntityKind.Stalker   => new StalkerEnemy(pos),
        EntityKind.Turret    => new TurretEnemy(pos),
        EntityKind.Brute     => new BruteEnemy(pos),
        EntityKind.Warden    => new WardenEnemy(pos),
        EntityKind.Wizard    => new WizardEnemy(pos),
        EntityKind.Warlord   => new WarlordEnemy(pos),
        EntityKind.Prism     => new PrismEnemy(pos),
        EntityKind.Quillback => new QuillbackEnemy(pos),
        EntityKind.Stormcaller => new StormcallerEnemy(pos),
        EntityKind.Spearman  => new SpearmanEnemy(pos),
        EntityKind.Pulser    => new PulserEnemy(pos),
        EntityKind.Hopshot   => new HopshotEnemy(pos),
        // Random stream, timers and state come back through ReadState.
        EntityKind.Frog       => new FrogEnemy(pos),
        EntityKind.FrogMutant => new FrogEnemy(pos, mutant: true),
        EntityKind.DiveBird   => new DiveBirdEnemy(pos),
        EntityKind.HandBoss   => new HandBossEnemy(pos),
        _ => null,
    };

    // Construct a fresh entity of the captured Kind from the snapshot components, for
    // restore of an entity that despawned since the snapshot frame (a live entity is
    // restored in place by RestoreState instead). The gameplay ctor runs (sprite,
    // immutable Impact/config); the caller then calls RestoreState to overwrite every
    // dynamic field from the components, so post-ctor transients don't leak. `hitIds`
    // is only consulted by Bullet (re-deflect allocator); its counter is restored
    // separately by SimSnapshot. Falls through to a Generic entity for any kind not
    // registered with EnemyFactory — the same path the old EntitySnapshot.Rehydrate took.
    // `local` is the sim's own blueprint table (Simulation.Blueprints), consulted before the registry.
    public static Entity Rehydrate(in EntityData d, in BodyState body, HitIdAllocator hitIds,
                                   IReadOnlyDictionary<EntityKind, EnemyBlueprint> local = null)
    {
        if (local != null && local.TryGetValue(d.Kind, out var bp)) return new BlueprintEnemy(bp, body.Position);
        var sub = SubclassEnemy(d.Kind, body.Position);
        if (sub != null) return sub;
        // Tutorial props (Plans/TUTORIAL_PLAN.md): one factory per build parcel, each
        // returning null for kinds it does not own.
        var prop = TutorialGateFactory.Rehydrate(in d, in body, hitIds)
                ?? TutorialDummyFactory.Rehydrate(in d, in body, hitIds)
                ?? TutorialTrapFactory.Rehydrate(in d, in body, hitIds);
        if (prop != null) return prop;
        return d.Kind switch
        {
            EntityKind.Generic       => new Entity(new PhysicsBody(d.Polygon, body.Position) { Impact = d.Impact }, d.MaxHealth) { Sprite = d.Sprite },
            EntityKind.Bullet        => new BulletProjectile(body.Position, body.Velocity, hitIds),
            // Speed rides in body.Velocity; damage comes back through ProjDamage.
            EntityKind.EnergyBall    => new EnergyBallProjectile(body.Position, body.Velocity, d.HitId, d.Faction, damage: d.ProjDamage,
                                                                 pierce: d.Impact != null),
            EntityKind.SpitShot      => new SpitProjectile(body.Position, body.Velocity, d.HitId, d.Faction, damage: d.ProjDamage),
            EntityKind.FighterMine   => FighterMine.FromState(in d, body.Position),
            EntityKind.LobbedArea    => new LobbedAreaProjectile(body.Position, body.Velocity, d.Budget, d.TileType, d.HitId, d.Faction),
            EntityKind.MassBall      => new MassBall(body.Position, body.Velocity, d.BuildMass, d.TileType, d.Faction, d.BallCrystal),
            // Driven/orb/group state is overwritten by RestoreState (incl. the sparse
            // PeelGroupComp) right after construction.
            EntityKind.PullPoint     => new PullPointEntity(body.Position, d.Faction, d.TileType),
            // Victim and chase clock come back through ReadState.
            EntityKind.GrabThrow     => new GrabThrowEntity(body.Position, body.Velocity, EntityId.None, d.Faction),
            // Budget is the penetration counter, restored through the same
            // EntityData slot LobbedArea uses (disjoint kinds, one slot).
            EntityKind.RailBolt      => new RailBoltProjectile(body.Position, body.Velocity, d.HitId, d.Faction, d.Budget, bodyDamage: d.ProjDamage),
            EntityKind.AspidFireball => new AspidFireballProjectile(body.Position, body.Velocity, d.HitId, d.Faction),
            // The burst flag and its linger clock come back through ReadState.
            EntityKind.HopshotBolt   => new HopshotBolt(body.Position, body.Velocity, d.HitId, d.Faction),
            // The landing point rides in the Aim slot; the fuse flag comes back through ReadState.
            EntityKind.StormBomb     => new StormBombProjectile(body.Position, body.Velocity, d.Aim, d.HitId, d.Faction, d.Budget),
            // Heading and power ride in StateTime / ProjDamage; the seed in Budget.
            EntityKind.StormBeam     => new StormBeam(body.Position, d.StateTime, d.ProjDamage, d.Faction),
            EntityKind.StormIce      => new StormIceField(body.Position, d.Budget, d.Faction),
            EntityKind.WizardOrb     => new WizardOrbProjectile(body.Position, d.Aim.X, d.Aim.Y, d.HitId, d.Faction),
            EntityKind.RayEmitter    => RayEmitter.FromState(in d, body.Position),
            EntityKind.Spawner       => EnemySpawner.FromState(in d, body.Position),
            // Spawn-point placeholder — RestoreState's ReadState overwrites it from
            // the snapshotted Aim slot right after construction.
            EntityKind.PracticeBall  => new PracticeBall(body.Position),
            // Mass/Color/Health and the despawn countdown come back through RestoreState.
            EntityKind.HoverTarget   => HoverTarget.FromState(in d, body.Position),
            // Anchor rides in EntityData.SpringDummy; the rest comes back through RestoreState.
            EntityKind.SpringDummy   => new SpringDummy(d.SpringDummy.Anchor),
            // Fuse, charge, owner, and detonated flag come back through RestoreState.
            EntityKind.TntExplosive  => TntExplosive.FromState(in d, body.Position, body.Velocity),
            // Hand boss ordnance: construction inputs from EntityData, the rest via RestoreState.
            EntityKind.HandArcHead     => HandArcHead.FromState(in d, body.Position),
            EntityKind.HandBlastMarker => HandBlastMarker.FromState(in d, body.Position),
            // Plants (Entities/Plants): the site/owner come back from EntityData.Plant, the
            // rest through RestoreState.
            EntityKind.PlantSpitter    => SpitterPlant.FromState(in d, body.Position),
            EntityKind.PlantSnapper    => SnapperPlant.FromState(in d, body.Position),
            EntityKind.PlantSiegePod   => SiegePodPlant.FromState(in d, body.Position),
            _ when EnemyFactory.IsRegistered(d.Kind) => EnemyFactory.Create(d.Kind, body.Position),
            // A fighter kind that is NOT registered (an arena slot the caller never
            // filled) must not fall through to a generic entity — Create throws with
            // the kind's name, which is the loud failure a missing blueprint deserves.
            _ when EntityKinds.IsFighter(d.Kind)     => EnemyFactory.Create(d.Kind, body.Position),
            _ => throw new InvalidOperationException($"EntityFactory.Rehydrate: unhandled EntityKind.{d.Kind}."),
        };
    }
}
