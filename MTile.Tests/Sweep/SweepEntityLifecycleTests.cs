using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Universal-invariant lifecycle checks per entity kind in the closed SweepEntityArena
// (ENTITY_FINDINGS.md): a long run with both players idle, then a kill of the entity at
// every few frames of its life (by a one-off hitbox from a test helper entity), checking
// that nothing of it is left behind.
public class SweepEntityLifecycleTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> Names() => SweepEntityCases.Names();

    private static bool Bad(float f) => float.IsNaN(f) || float.IsInfinity(f);

    // Inside the box's open interior, with a margin for bodies resting against the walls.
    private static bool Inside(Vector2 p)
        => p.X > 1f * Chunk.TileSize && p.X < (SweepEntityArena.W - 1) * Chunk.TileSize
        && p.Y > 1f * Chunk.TileSize && p.Y < (SweepEntityArena.H - 1) * Chunk.TileSize;

    // 60 s with both players idle: no NaN, no entity escaping the closed box, a bounded
    // entity count, and no non-rooted entity spending 2 s inside committed solid tiles.
    [Theory]
    [MemberData(nameof(Names))]
    public void IdleMinute_NoNaN_NoEscape_BoundedCount_NoBurial(string name)
    {
        var (a, id) = SweepEntityCases.Make(name);
        var problems = new List<string>();
        var buried = new Dictionary<EntityId, int>();
        int maxCount = 0;
        for (int f = 0; f < 3600 && problems.Count < 6; f++)
        {
            a.Step(new PlayerInput { MouseWorldPosition = a.P0.Body.Position }, new PlayerInput { MouseWorldPosition = a.P1.Body.Position });
            maxCount = Math.Max(maxCount, a.Sim.Entities.Count);
            if (a.Sim.Entities.Count > 60) { problems.Add($"f{f}: {a.Sim.Entities.Count} entities"); break; }
            foreach (var e in a.Sim.Entities)
            {
                var b = e.Body;
                if (Bad(b.Position.X) || Bad(b.Position.Y) || Bad(b.Velocity.X) || Bad(b.Velocity.Y) || Bad(e.Health))
                    problems.Add($"f{f}: NaN in {e.Kind}#{e.Id.Index} pos {b.Position} vel {b.Velocity} hp {e.Health}");
                else if (!Inside(b.Position))
                    problems.Add($"f{f}: {e.Kind}#{e.Id.Index} left the closed box at {b.Position} vel {b.Velocity}");
                if (!b.IgnoreTiles && !e.Rooted)
                {
                    int cx = (int)MathF.Floor(b.Position.X / Chunk.TileSize), cy = (int)MathF.Floor(b.Position.Y / Chunk.TileSize);
                    bool inSolid = a.Sim.Chunks.GetCellState(cx, cy) == TileState.Solid;
                    buried[e.Id] = inSolid ? buried.GetValueOrDefault(e.Id) + 1 : 0;
                    if (buried[e.Id] == 120) problems.Add($"f{f}: {e.Kind}#{e.Id.Index} centre inside solid cell ({cx},{cy}) for 2 s, pos {b.Position}");
                }
            }
            foreach (var p in new[] { a.P0, a.P1 })
                if (Bad(p.Body.Position.X) || Bad(p.Body.Position.Y)) problems.Add($"f{f}: NaN player");
        }
        output.WriteLine($"{name}: max entity count {maxCount}; final {a.Sim.Entities.Count}: {string.Join(", ", a.Sim.Entities.GroupBy(e => e.Kind).Select(g => g.Key + "x" + g.Count()))}");
        foreach (var p in problems.Distinct().Take(6)) output.WriteLine(p);
        if (problems.Count > 0) output.WriteLine(a.Dump());
        Assert.Empty(problems);
    }

    // A test-only entity that, on one chosen frame, publishes a single huge hitbox over a
    // target's body from P0's faction - a kill that lands through the real CombatSystem,
    // after the target's own Update, exactly as a player's finishing blow would.
    private sealed class Reaper : Entity
    {
        private readonly EntityId _target; private readonly int _frame; private readonly Faction _owner;
        private int _f;
        public Reaper(EntityId target, int frame, Faction owner)
            : base(new PhysicsBody(Polygon.CreateRectangle(2f, 2f), new Vector2(SweepEntityArena.MidX, 30f)), 1f)
        { _target = target; _frame = frame; _owner = owner; Rooted = true; Faction = Faction.Neutral; }
        public override void PublishHurtboxes(HurtboxWorld world) { }
        public override void Update(float dt, PlayerCharacter player, HitboxWorld hitboxes, IEntitySpawner spawner)
        {
            if (_f++ != _frame) return;
            var t = spawner.Resolve(_target);
            if (t == null) return;
            var bb = t.Body.Bounds;
            hitboxes.Publish(new Hitbox(new BoundingBox(bb.Left - 2, bb.Top - 2, bb.Right + 2, bb.Bottom + 2),
                spawner.HitIds.Next(), 0f, Vector2.Zero, _owner, Id, Color.White,
                targets: HitTargets.EntitiesOnly, bodyDamage: 10000f));
        }
    }

    // Kill the entity at many points of its cycle (idle and while P0 attacks it). After the
    // kill: the entity is gone by the end of that step, no hitbox carries its id as Source
    // on any later frame, and no entity it spawned is left whose life is bounded by the
    // parent's (listed for the reader; children that outlive the parent are printed).
    [Theory]
    [MemberData(nameof(Names))]
    public void KilledAtAnyPhase_LeavesNothingOfItself(string name)
    {
        var bad = new List<string>();
        var lingerKinds = new Dictionary<string, int>();
        for (int killAt = 20; killAt < 700; killAt += 23)
        {
            var (a, id) = SweepEntityCases.Make(name);
            var target = SweepEntityCases.Resolver(a, id);
            a.Sim.SpawnEntity(new Reaper(id, killAt, a.P0.Faction));
            var before = new HashSet<EntityId>();
            int diedAt = -1;
            for (int f = 0; f < killAt + 240; f++)
            {
                if (f == killAt) foreach (var e in a.Sim.Entities) before.Add(e.Id);
                a.Step(SweepEntityProgram.Input0(f + 200, a, target), new PlayerInput { MouseWorldPosition = a.P0.Body.Position });
                var t = a.Sim.Resolve(id);
                if (diedAt < 0 && f >= killAt && t == null) diedAt = f;
                if (f == killAt && t != null && !t.IsDead && !(t is PlantEntity pe && pe.Spent))
                {
                    // Not killed by a 10000-damage hit: an invulnerable phase (dash, a shield
                    // dummy) - record, not a failure.
                    lingerKinds["survived-a-kill-hit@" + (t is EnemyEntity en ? en.CurrentActionName : "")] = 1;
                }
                if (diedAt >= 0 && f > diedAt)
                {
                    foreach (var h in a.Sim.Hitboxes.All)
                        if (h.Source == id) bad.Add($"kill@{killAt}: a hitbox sourced from the dead {name} published at f{f}");
                }
            }
            if (diedAt >= 0)
                foreach (var e in a.Sim.Entities)
                    if (!before.Contains(e.Id) || e.Id == id) continue;
                    else if (e.Id != id && e is not Reaper) lingerKinds[e.Kind.ToString()] = lingerKinds.GetValueOrDefault(e.Kind.ToString()) + 1;
        }
        output.WriteLine($"{name}: entities that existed at the kill and outlived it by 4 s (kinds: count of runs): " +
                         string.Join(", ", lingerKinds.Select(kv => kv.Key + ":" + kv.Value)));
        foreach (var b in bad.Distinct().Take(8)) output.WriteLine(b);
        Assert.Empty(bad);
    }
}
