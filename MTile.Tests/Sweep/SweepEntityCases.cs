using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;

namespace MTile.Tests.Sweep;

// Every entity kind the sweep can stand up on its own in SweepEntityArena, by name.
// `spawn(sim, mirror)` spawns it (mirrored about the arena centre when asked) and
// returns the entity the scripted P0 should attack.
internal static class SweepEntityCases
{
    public delegate Entity Spawn(Simulation sim, bool mirror);

    private static float X(bool m, float x) => m ? SweepEntityArena.Mx(x) : x;
    private static readonly float Mid = SweepEntityArena.MidX;
    private static readonly float Ts = Chunk.TileSize;

    private static Entity Enemy(Simulation s, EntityKind k, Vector2 p)
    {
        var e = EntityFactory.CreateEnemy(k, p, s.Blueprints);
        s.SpawnEntity(e);
        return e;
    }

    // An enemy stood on the floor 10 tiles right of the centre line (so P0 meets it first).
    private static Spawn EnemyAt(EntityKind k, float dyAboveFloor = 24f)
        => (s, m) => Enemy(s, k, new Vector2(X(m, Mid + 6f * Ts), SweepEntityArena.FloorTop - dyAboveFloor));

    public static readonly Dictionary<string, Spawn> All = Build();

    private static Dictionary<string, Spawn> Build()
    {
        var d = new Dictionary<string, Spawn>();
        // Every hand-written subclass and every registered blueprint kind.
        foreach (EntityKind k in Enum.GetValues(typeof(EntityKind)))
        {
            if (k is EntityKind.Stalker or EntityKind.Turret or EntityKind.Brute or EntityKind.Warden
                  or EntityKind.Wizard or EntityKind.Warlord or EntityKind.Prism or EntityKind.Quillback
                  or EntityKind.Stormcaller or EntityKind.Spearman or EntityKind.Pulser or EntityKind.Hopshot
                  or EntityKind.Frog or EntityKind.FrogMutant or EntityKind.DiveBird)
                d[k.ToString()] = EnemyAt(k, k is EntityKind.Stormcaller or EntityKind.Warlord or EntityKind.Quillback ? 40f : 24f);
            else if (EnemyFactory.IsRegistered(k) && (!EntityKinds.IsFighter(k) || k < EntityKind.FighterSlot0))
                d[k.ToString()] = EnemyAt(k, 24f);
        }
        d["Ball"]         = (s, m) => { var e = EntityFactory.Ball(new Vector2(X(m, Mid + 40f), 300f)); s.SpawnEntity(e); return e; };
        d["Balloon"]      = (s, m) => { var e = EntityFactory.Balloon(new Vector2(X(m, Mid + 40f), 380f)); s.SpawnEntity(e); return e; };
        d["PracticeBall"] = (s, m) => { var e = EntityFactory.Practice(new Vector2(X(m, Mid + 40f), 380f)); s.SpawnEntity(e); return e; };
        d["HoverTarget"]  = (s, m) => { var e = new HoverTarget(new Vector2(X(m, Mid + 40f), 400f), 8f, 1f, Color.White); s.SpawnEntity(e); return e; };
        d["SpawnerSkirmisher"] = (s, m) =>
        {
            var e = new EnemySpawner(new Vector2(X(m, Mid + 6f * Ts), SweepEntityArena.FloorTop - 10f), EntityKind.Skirmisher, 2, interval: 2f);
            s.SpawnEntity(e); return e;
        };
        d["Tnt"] = (s, m) =>
        {
            var e = new TntExplosive(new Vector2(X(m, Mid + 6f * Ts), SweepEntityArena.FloorTop - 10f), Vector2.Zero, s.HitIds.Next(), 0.5f);
            s.SpawnEntity(e); return e;
        };
        d["TutorialComboDummy"]  = (s, m) => { var e = TutorialComboDummy.Create(SweepEntityArena.Ground(X(m, Mid + 4f * Ts))); s.SpawnEntity(e); return e; };
        d["TutorialShieldDummy"] = (s, m) => { var e = TutorialShieldDummy.Create(SweepEntityArena.Ground(X(m, Mid + 4f * Ts))); s.SpawnEntity(e); return e; };
        d["TutorialThrowDummy"]  = (s, m) => { var e = TutorialThrowDummy.Create(SweepEntityArena.Ground(X(m, Mid + 4f * Ts))); s.SpawnEntity(e); return e; };
        d["TutorialBouncePod"]   = (s, m) => { var e = TutorialBouncePod.Create(new Vector2(X(m, Mid + 4f * Ts), 400f)); s.SpawnEntity(e); return e; };
        d["TutorialRegrowPod"]   = (s, m) => { var e = TutorialRegrowPod.Create(new Vector2(X(m, Mid + 4f * Ts), 400f), 3); s.SpawnEntity(e); return e; };
        d["TutorialDartTrap"]    = (s, m) =>
        {
            var e = new TutorialDartTrap(new Vector2(X(m, Mid + 10f * Ts), SweepEntityArena.FloorTop - 20f), new Vector2(m ? 1f : -1f, 0f));
            s.SpawnEntity(e); return e;
        };
        d["TutorialGrapeshot"]   = (s, m) =>
        {
            var e = new TutorialGrapeshot(new Vector2(X(m, Mid + 10f * Ts), SweepEntityArena.FloorTop - 20f), new Vector2(m ? 1f : -1f, 0f));
            s.SpawnEntity(e); return e;
        };
        // Plants, owned by P1 (the secondary player, added after populate: its id is
        // resolved lazily by the PlantOwner helper), rooted on the dirt floor right of centre.
        d["PlantSpitter"]  = (s, m) => Plant(s, m, SeedKind.Spitter);
        d["PlantSnapper"]  = (s, m) => Plant(s, m, SeedKind.Snapper);
        d["PlantSiegePod"] = (s, m) => Plant(s, m, SeedKind.SiegePod);
        return d;
    }

    // Plants need their owner's id; the arena's P1 does not exist during populate, so a
    // plant case is spawned by SweepEntityCases.SpawnLate after the arena is built.
    private static Entity Plant(Simulation s, bool m, SeedKind seed) => null;

    public static bool IsPlant(string name) => name.StartsWith("Plant");

    public static PlantEntity SpawnPlant(SweepEntityArena a, string name, bool mirror)
    {
        int cx = mirror ? SweepEntityArena.W - 1 - 54 : 54;
        var site = new PlantSite(cx, SweepEntityArena.FloorRow - 1, PlantRoot.Below);
        var o = a.P1;
        PlantEntity p = name switch
        {
            "PlantSpitter"  => new SpitterPlant(site, o.Id, o.Faction, o.Team),
            "PlantSnapper"  => new SnapperPlant(site, o.Id, o.Faction, o.Team),
            _               => new SiegePodPlant(site, o.Id, o.Faction, o.Team, new Vector2(mirror ? 1f : -1f, -0.2f) * 40f),
        };
        a.Sim.SpawnEntity(p);
        return p;
    }

    public static IEnumerable<object[]> Names() => All.Keys.OrderBy(x => x).Select(x => new object[] { x });

    // Build the arena with the case's entity; returns the arena and the target's id.
    public static (SweepEntityArena a, EntityId id) Make(string name, bool mirror = false, Action<MTile.ChunkMap> edit = null)
    {
        Entity spawned = null;
        var a = SweepEntityArena.Make(IsPlant(name) ? null : s => spawned = All[name](s, mirror), mirror, edit);
        if (IsPlant(name)) spawned = SpawnPlant(a, name, mirror);
        return (a, spawned.Id);
    }

    public static Func<Entity> Resolver(SweepEntityArena a, EntityId id)
        => () => a.Sim.Entities.FirstOrDefault(e => e.Id == id);
}
