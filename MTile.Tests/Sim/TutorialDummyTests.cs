using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// Tutorial training props (Entities/Tutorial/, parcel C): combo / shield / throw dummies
// and the bounce / regrow pods. Rules only - no tuning numbers.
public class TutorialDummyTests
{
    private const float Dt = Simulation.FixedDt;
    private static readonly Hurtbox AnyHurt = new(new BoundingBox(0, 0, 1, 1), Faction.Enemy, default);
    private static int _hitId = 1000;

    private static Hitbox Hit(float stun = 0f)
        => new(new BoundingBox(0, 0, 1, 1), _hitId++, 0.3f, new Vector2(60f, 0f), Faction.Player1, default,
               stunSeconds: stun);

    private static void Tick(Entity e, int frames)
    {
        for (int i = 0; i < frames; i++) e.Update(Dt, null, null, null);
    }

    private static int Frames(float seconds) => SimFrames.FromSeconds(seconds, Dt);

    private static ChunkMap Arena()
    {
        var rows = new List<string>();
        for (int y = 0; y < 16; y++)
            rows.Add(new string(y >= 12 ? 'X' : 'O', 48));
        return SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);
    }

    private static Simulation NewSim(params Entity[] ents)
        => new(Arena(), new Vector2(40f, 12 * Chunk.TileSize - 30f), s => { foreach (var e in ents) s.SpawnEntity(e); });

    // ── Combo dummy ──────────────────────────────────────────────────────────────

    [Fact]
    public void ComboDummy_DiesOnThirdChainedHit()
    {
        var d = TutorialComboDummy.Create(new Vector2(100, 100), channel: 3);
        for (int i = 0; i < 3; i++)
        {
            Assert.False(d.SignalActive);
            d.OnHit(Hit(), AnyHurt);
            Tick(d, 15);   // well inside the window
        }
        Assert.True(d.Defeated);
        Assert.True(d.SignalActive);
        Assert.False(d.IsDead, "a defeated dummy must stay in the sim as a husk");
    }

    [Fact]
    public void ComboDummy_HealsToFull_AfterAGap()
    {
        var d = TutorialComboDummy.Create(new Vector2(100, 100));
        d.OnHit(Hit(), AnyHurt);
        d.OnHit(Hit(), AnyHurt);
        Assert.Equal(1, d.PipsLeft);
        Tick(d, Frames(TutorialComboDummy.WindowSeconds) + 2);
        Assert.Equal(TutorialComboDummy.Pips, d.PipsLeft);
        // Three separate, slow hits never defeat it.
        for (int i = 0; i < 3; i++)
        {
            d.OnHit(Hit(), AnyHurt);
            Tick(d, Frames(TutorialComboDummy.WindowSeconds) + 2);
        }
        Assert.False(d.Defeated);
    }

    [Fact]
    public void ComboDummy_DefeatedPublishesNoHurtbox_AndStaysPut()
    {
        var d = TutorialComboDummy.Create(new Vector2(100, 100));
        var world = new HurtboxWorld();
        d.PublishHurtboxes(world);
        Assert.Single(world.All);
        for (int i = 0; i < 3; i++) d.OnHit(Hit(), AnyHurt);
        world = new HurtboxWorld();
        d.PublishHurtboxes(world);
        Assert.Empty(world.All);
        Assert.Equal(new Vector2(100, 100), d.Body.Position);
    }

    // ── Shield dummy ─────────────────────────────────────────────────────────────

    [Fact]
    public void ShieldDummy_IgnoresPlainHits_AndEchoesImpulse_DefeatedByStun()
    {
        var d = TutorialShieldDummy.Create(new Vector2(100, 100));
        var plain = Hit();
        var echoed = d.OnHit(plain, AnyHurt);
        Assert.Equal(plain.KnockbackImpulse, echoed);
        Assert.False(d.Defeated);
        Assert.False(d.SignalActive);

        d.OnHit(Hit(stun: 0.6f), AnyHurt);
        Assert.True(d.Defeated);
        Assert.True(d.SignalActive);
        Assert.False(d.IsDead);
    }

    // ── Regrow pod ───────────────────────────────────────────────────────────────

    [Fact]
    public void RegrowPod_ActiveOnlyWhilePopped_AndRegrows()
    {
        var p = TutorialRegrowPod.Create(new Vector2(100, 100), channel: 5, regrowSeconds: 0.5f);
        Assert.False(p.SignalActive);
        p.OnHit(Hit(), AnyHurt);
        Assert.True(p.SignalActive);
        var world = new HurtboxWorld();
        p.PublishHurtboxes(world);
        Assert.Empty(world.All);
        Tick(p, Frames(0.5f) + 2);
        Assert.False(p.SignalActive);
        p.PublishHurtboxes(world);
        Assert.Single(world.All);
    }

    [Fact]
    public void RegrowPods_OnOneChannel_FireOnlyWhileBothPopped()
    {
        var a = TutorialRegrowPod.Create(new Vector2(60, 100), channel: 7, regrowSeconds: 0.5f);
        var b = TutorialRegrowPod.Create(new Vector2(120, 100), channel: 7, regrowSeconds: 0.5f);
        var sim = NewSim(a, b);

        Assert.False(TutorialSignals.Active(sim, 7));
        a.OnHit(Hit(), AnyHurt);
        Assert.False(TutorialSignals.Active(sim, 7));
        // Pop b one beat after a: still inside a's regrow delay -> both popped.
        Tick(a, 10);
        b.OnHit(Hit(), AnyHurt);
        Assert.True(TutorialSignals.Active(sim, 7));
        // Pop them too far apart: a regrows before b pops.
        Tick(a, Frames(0.5f) + 2);
        Tick(b, Frames(0.5f) + 2);
        Assert.False(TutorialSignals.Active(sim, 7));
        a.OnHit(Hit(), AnyHurt);
        Tick(a, Frames(0.5f) + 2);
        b.OnHit(Hit(), AnyHurt);
        Assert.False(TutorialSignals.Active(sim, 7));
    }

    // ── Bounce pod ───────────────────────────────────────────────────────────────

    [Fact]
    public void BouncePod_NeverDies_AndTakesRepeatedHits()
    {
        var p = TutorialBouncePod.Create(new Vector2(100, 100));
        for (int i = 0; i < 50; i++)
        {
            var r = p.OnHit(Hit(), AnyHurt);
            Assert.NotEqual(Vector2.Zero, r);
            Tick(p, 2);
        }
        Assert.False(p.IsDead);
        var world = new HurtboxWorld();
        p.PublishHurtboxes(world);
        Assert.Single(world.All);
    }

    // ── Throw dummy ──────────────────────────────────────────────────────────────

    [Fact]
    public void ThrowDummy_ReturnsHome_WhenFarBelow_AndNeverDies()
    {
        var home = new Vector2(100, 100);
        var d = TutorialThrowDummy.Create(home);
        d.Body.Position = home + new Vector2(0, 5000f);
        d.Body.Velocity = new Vector2(30, 900);
        d.OnHit(Hit(), AnyHurt);
        Tick(d, 1);
        Assert.Equal(home, d.Body.Position);
        Assert.Equal(Vector2.Zero, d.Body.Velocity);
        Assert.False(d.IsDead);
    }

    [Fact]
    public void ThrowDummy_IsAValidGrabVictim_ThroughTheGrabFieldPath()
    {
        // The pieces GrabAction relies on: a published non-player hurtbox the grab field's
        // single-target lock can find, and a body ResolveBody reaches.
        var d = TutorialThrowDummy.Create(new Vector2(100, 100));
        var sim = NewSim(d);
        Assert.Same(d.Body, ((IEntitySpawner)sim).ResolveBody(d.Id));

        var hurts = new HurtboxWorld();
        d.PublishHurtboxes(hurts);
        var hb = Assert.Single(hurts.All);
        Assert.False(Factions.IsPlayer(hb.Owner));
        Assert.False(hb.Helpless);

        var fields = new ForceFieldWorld();
        fields.Publish(new ForceField(new BoundingBox(0, 0, 300, 300), new Vector2(200, 100), 0f, 5000f,
            Faction.Player1, default, Color.Magenta, isGrab: true, only: d.Id,
            trackSmoothTime: 0.1f, trackMaxSpeed: 500f));
        d.Body.AppliedForce = Vector2.Zero;
        ForceFieldSystem.Apply(fields, hurts, id => id == d.Id ? d.Body : null, Dt, gravity: new Vector2(0, 600));
        Assert.True(d.Body.AppliedForce.X > 0f, "the grab field must pull the dummy toward its focus");
    }

    // ── Snapshot / rehydrate ─────────────────────────────────────────────────────

    [Fact]
    public void EveryKind_SurvivesSnapshotAndRehydrate()
    {
        var combo  = TutorialComboDummy.Create(new Vector2(60, 100), channel: 4);
        var shield = TutorialShieldDummy.Create(new Vector2(90, 100), channel: 5);
        var pod    = TutorialRegrowPod.Create(new Vector2(120, 100), channel: 6, regrowSeconds: 2f);
        var bounce = TutorialBouncePod.Create(new Vector2(150, 100));
        var thrower = TutorialThrowDummy.Create(new Vector2(180, 100));
        combo.OnHit(Hit(), AnyHurt);
        combo.OnHit(Hit(), AnyHurt);
        shield.OnHit(Hit(stun: 0.6f), AnyHurt);
        pod.OnHit(Hit(), AnyHurt);
        bounce.OnHit(Hit(), AnyHurt);

        // Capture each prop into a standalone World, then rebuild it through
        // EntityFactory.Rehydrate + RestoreState - the path Simulation.Restore takes for an
        // entity that despawned since the snapshot (props refill their own Health, so they
        // cannot be killed to force it in place).
        var world = new World();
        var hitIds = new HitIdAllocator();
        T Roundtrip<T>(T e) where T : Entity
        {
            var id = world.Create();
            e.Id = id;
            world.Add<EntityData>(id);
            world.Add<BodyStateComp>(id);
            e.CaptureState(world);
            var body = world.Get<BodyStateComp>(id).State;
            var back = EntityFactory.Rehydrate(in world.Get<EntityData>(id), in body, hitIds);
            back.Id = id;
            back.RestoreState(world);
            return Assert.IsType<T>(back);
        }
        var combo2  = Roundtrip(combo);
        var shield2 = Roundtrip(shield);
        var pod2    = Roundtrip(pod);
        var bounce2 = Roundtrip(bounce);
        var throw2  = Roundtrip(thrower);

        Assert.Equal(1, combo2.PipsLeft);
        Assert.Equal(4, combo2.SignalChannel);
        Assert.True(shield2.Defeated);
        Assert.Equal(5, shield2.SignalChannel);
        Assert.True(pod2.IsPopped);
        Assert.Equal(6, pod2.SignalChannel);
        Assert.True(bounce2.Squashing);
        Assert.Equal(new Vector2(180, 100), throw2.Home);

        // The restored pod still regrows on its own per-instance delay (2 s, not the default).
        Tick(pod2, Frames(TutorialRegrowPod.DefaultRegrowSeconds) + 2);
        Assert.True(pod2.IsPopped);
        Tick(pod2, Frames(2f));
        Assert.False(pod2.IsPopped);
    }
}
