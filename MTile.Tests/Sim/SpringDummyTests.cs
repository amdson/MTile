using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// SpringDummy (Entities/SpringDummy.cs): the free-practice spring-post dummy. Behaviour
// only — it takes real hits, wobbles back to its anchor without diverging, shows damage
// in stages, breaks and regenerates, and round-trips a Simulation snapshot mid-wobble.
// No feel numbers are pinned here (the stiffness / damping / health are tuned by feel).
public class SpringDummyTests
{
    private const float Dt = Simulation.FixedDt;
    private static readonly Hurtbox AnyHurt = new(new BoundingBox(0, 0, 1, 1), Faction.Neutral, default);
    private static int _hitId = 5000;

    private static Hitbox Hit(float bodyDamage, Vector2 impulse, float launchDecay = 0f)
        => new(new BoundingBox(0, 0, 1, 1), _hitId++, bodyDamage, impulse, Faction.Player1, default,
               launchDecay: launchDecay);

    private static void Tick(Entity e, int frames)
    {
        for (int i = 0; i < frames; i++) e.Update(Dt, null, null, null);
    }

    private static ChunkMap Arena()
    {
        var rows = new List<string>();
        for (int y = 0; y < 16; y++) rows.Add(new string(y >= 12 ? 'X' : 'O', 48));
        return SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);
    }

    private static readonly Vector2 Anchor = new(200f, 12 * Chunk.TileSize);

    // Player stands just left of the dummy, facing it.
    private static Simulation NewSim(out SpringDummy dummy, bool spawnDummy = true)
    {
        SpringDummy d = null;
        var sim = new Simulation(Arena(), new Vector2(178f, 12 * Chunk.TileSize - 30f), s =>
        {
            if (!spawnDummy) return;
            d = EntityFactory.SpringDummy(Anchor);
            s.SpawnEntity(d);
        });
        dummy = d;
        return sim;
    }

    private static PlayerInput SlashAt(int f, int period, Vector2 target)
        => new() { LeftClick = f % period < 2, MouseWorldPosition = target };

    [Fact]
    public void TakesDamageAndIsKnockedBack_ByARealPlayerSlash()
    {
        var sim = NewSim(out var d);
        var target = Anchor + new Vector2(0f, -16f);
        for (int f = 0; f < 30; f++) sim.Step(new PlayerInput { MouseWorldPosition = target });
        float hp0 = d.Health;

        float peak = 0f;
        for (int f = 0; f < 40; f++)
        {
            sim.Step(new PlayerInput { LeftClick = f < 2, MouseWorldPosition = target });
            peak = MathF.Max(peak, d.Displacement.Length());
        }

        Assert.True(d.HitGeneration > 0, "the slash must register on the dummy's hurtbox");
        Assert.True(d.Health < hp0, "a landed hit takes health off");
        Assert.True(peak > 1f, "a landed hit must visibly knock the bag off its anchor");
        Assert.True(d.LastHitDir.X > 0f, "knocked away from the attacker");
    }

    [Fact]
    public void ReturnsToAnchor_AndStaysBounded_UnderAnyKnockback()
    {
        // From a light tap to far past anything the game deals, in every direction, with
        // and without a launch: never diverges, never leaves the end stops, comes home.
        foreach (float mag in new[] { 50f, 600f, 5_000f, 1_000_000f })
        foreach (var dir in new[] { new Vector2(1, 0), new Vector2(-1, -1), new Vector2(0, 1), new Vector2(0.3f, -1) })
        foreach (float launch in new[] { 0f, 0.5f })
        {
            var d = new SpringDummy(Anchor);
            var rest = d.Body.Position;
            d.OnHit(Hit(0.1f, Vector2.Normalize(dir) * mag, launch), AnyHurt);
            for (int f = 0; f < 120; f++)
            {
                Tick(d, 1);
                var x = d.Displacement;
                Assert.False(float.IsNaN(x.X) || float.IsNaN(x.Y) || float.IsInfinity(x.X) || float.IsInfinity(x.Y));
                Assert.InRange(x.X, -SpringDummy.MaxSwing, SpringDummy.MaxSwing);
                Assert.InRange(x.Y, -SpringDummy.MaxStretch, SpringDummy.MaxSquash);
                Assert.Equal(rest + x, d.Body.Position);   // the hurtbox rides with the bag
            }
            Assert.True(d.Displacement.Length() < 0.5f && d.SwingVelocity.Length() < 20f,
                $"mag {mag} dir {dir} launch {launch}: still at {d.Displacement} / {d.SwingVelocity} after 2 s");
            Tick(d, 120);
            Assert.Equal(rest, d.Body.Position);           // settles exactly home
        }
    }

    [Fact]
    public void HitstopFreezesTheBag_ThenItSwings()
    {
        var d = new SpringDummy(Anchor);
        d.OnHit(Hit(0.6f, new Vector2(800f, 0f)), AnyHurt);   // a finisher-tier hit: has hitstop
        Assert.True(d.InHitstop);
        Tick(d, 1);
        Assert.Equal(Vector2.Zero, d.Displacement);
        int guard = 0;
        while (d.InHitstop && guard++ < 60) Tick(d, 1);
        Tick(d, 2);
        Assert.True(d.Displacement.X > 0f, "the stored knock releases after the freeze");
    }

    [Fact]
    public void DamageStage_AdvancesAsHealthFalls()
    {
        var d = new SpringDummy(Anchor);
        int stage = SpringDummySprite.StageFor(d.HealthFraction);
        Assert.Equal(0, stage);
        int seen = stage;
        while (!d.Broken)
        {
            float before = d.HealthFraction;
            d.OnHit(Hit(0.3f, new Vector2(200f, 0f)), AnyHurt);
            Assert.True(d.HealthFraction < before);
            int s = SpringDummySprite.StageFor(d.HealthFraction);
            Assert.True(s >= seen, "the damage stage never goes backwards while being hit");
            seen = s;
        }
        Assert.Equal(SpringDummySprite.StageCount - 1, seen);
    }

    [Fact]
    public void Destroyed_StaysInTheSim_ThenRegeneratesToFull()
    {
        var sim = NewSim(out var d);
        var id = d.Id;
        sim.Step(new PlayerInput());
        // Kill it through the real combat path's entry point.
        while (!d.Broken) d.OnHit(Hit(1f, new Vector2(300f, 0f)), AnyHurt);
        Assert.False(d.IsDead);
        Assert.Equal(1, d.BreakCount);

        var hurt = new HurtboxWorld();
        d.PublishHurtboxes(hurt);
        Assert.Empty(hurt.All);
        // A hit on a broken dummy does nothing.
        int gen = d.HitGeneration;
        d.OnHit(Hit(1f, new Vector2(300f, 0f)), AnyHurt);
        Assert.Equal(gen, d.HitGeneration);

        int total = SpringDummy.BrokenFrames + SpringDummy.RebuildFrames;
        for (int f = 0; f < total - 2; f++)
        {
            sim.Step(new PlayerInput());
            Assert.Contains(sim.Entities, e => e.Id == id);   // never swept while broken
            Assert.True(d.Broken);
        }
        for (int f = 0; f < 4; f++) sim.Step(new PlayerInput());
        Assert.False(d.Broken);
        Assert.Equal(d.MaxHealth, d.Health);
        Assert.Equal(1f, d.HealthFraction);
        hurt = new HurtboxWorld();
        d.PublishHurtboxes(hurt);
        Assert.Single(hurt.All);
    }

    [Fact]
    public void SnapshotRestore_MidWobble_ReplaysIdentically_InPlaceAndRehydrated()
    {
        var sim = NewSim(out var d);
        var target = Anchor + new Vector2(0f, -16f);
        int f = 0;
        for (; f < 30; f++) sim.Step(new PlayerInput { MouseWorldPosition = target });
        // Slash until the bag is mid-swing.
        while (f < 120 && d.Displacement.Length() < 2f) sim.Step(SlashAt(f++, 20, target));
        Assert.True(d.Displacement.Length() >= 2f, "setup: the dummy should be wobbling");

        var snap = sim.Snapshot();
        int k = f;
        string Probe(Simulation s, bool checksum = true)
        {
            var dd = s.Entities.OfType<SpringDummy>().Single();
            return $"{dd.Body.Position.X:R},{dd.Body.Position.Y:R}|{dd.Displacement.X:R},{dd.Displacement.Y:R}|"
                 + $"{dd.SwingVelocity.X:R}|{dd.Health:R}|{dd.Broken}|{dd.HitGeneration}" + (checksum ? $"|{s.Checksum()}" : "");
        }

        var live = new List<string>();
        for (int i = 0; i < 90; i++) { sim.Step(SlashAt(k + i, 20, target)); live.Add(Probe(sim)); }

        sim.Restore(snap);
        var replay = new List<string>();
        for (int i = 0; i < 90; i++) { sim.Step(SlashAt(k + i, 20, target)); replay.Add(Probe(sim)); }
        Assert.Equal(live, replay);

        // A sim that never had the dummy: restore must rebuild it through EntityFactory.
        // (A World only restores component stores it has registered, so the other sim
        // spawns and loses a throwaway entity first.)
        var other = NewSim(out _, spawnDummy: false);
        var placeholder = EntityFactory.Practice(new Vector2(60f, 40f));
        other.SpawnEntity(placeholder);
        other.Step(new PlayerInput());
        placeholder.Health = 0f;
        other.Step(new PlayerInput());
        Assert.Empty(other.Entities);
        other.Restore(snap);
        var rehydrated = new List<string>();
        for (int i = 0; i < 60; i++) { other.Step(new PlayerInput { MouseWorldPosition = target }); rehydrated.Add(Probe(other, checksum: false)); }
        // Compared on the dummy alone, with the player idle: whole-sim checksums and the
        // player's own attack state are not comparable across two sim instances (terrain
        // journal + id bookkeeping are instance-relative); the dummy's wobble is.
        var liveDummy = new List<string>();
        sim.Restore(snap);
        for (int i = 0; i < 60; i++) { sim.Step(new PlayerInput { MouseWorldPosition = target }); liveDummy.Add(Probe(sim, checksum: false)); }
        Assert.Equal(liveDummy, rehydrated);
    }
}
