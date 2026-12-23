using System.Linq;
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// The direct-damage model, which replaced the escalation model this file used to
// test (it was EscalationTests).
//
// Under escalation, a landed hit cost no HP at all: it raised a monotonic
// DamagePercent, the percent multiplied incoming knockback, and HP only came off
// when the resulting launch slammed the victim into terrain. Now a hit takes HP
// straight off the victim — the rule Entity.OnHit always followed — knockback is a
// flat property of the attack, and crush impact is one more damage source rather
// than the only one.
//
// What these tests pin is the SHAPE of that model, not its tuning numbers: damage
// equals the hitbox's Damage, knockback is independent of how hurt you already are,
// a heal pays only when it is finished, and the stab is the launcher.
public class DirectDamageTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;
    private static readonly Vector2 Gravity = new(0f, 600f);

    private static ChunkMap FlatGround() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private const float HitDamage = 0.5f;   // a stock slash

    private static Hitbox MakeHit(PhysicsBody victimBody, Vector2 knockback) =>
        new Hitbox(victimBody.Bounds, hitId: 1, damage: HitDamage, knockbackImpulse: knockback,
                   owner: Faction.Player2, source: new EntityId(99), debugColor: Color.White);

    // A hit costs exactly its Damage in HP, every time, and the running tally follows.
    [Fact]
    public void EveryHit_ComesStraightOffHp()
    {
        var p  = new PlayerCharacter(new Vector2(40f, 20f));
        var hb = new Hurtbox(p.Body.Bounds, Faction.Player1, p.Id);
        float full = p.Health;

        for (int i = 1; i <= 5; i++)
        {
            p.OnHit(MakeHit(p.Body, new Vector2(120f, 0f)), hb);
            Assert.Equal(full - i * HitDamage, p.Health, 3);
            Assert.Equal(i * HitDamage, p.Combat.DamageTaken, 3);
        }
        output.WriteLine($"HP {full} → {p.Health} over 5 hits; tally {p.Combat.DamageTaken}.");
    }

    // The property that replaced escalation: an identical attack lands identically on
    // a fresh victim and a nearly-dead one. Knockback is the ATTACK's stat now, not a
    // function of how much punishment the target has already absorbed.
    [Fact]
    public void Knockback_IsIndependentOfDamageAlreadyTaken()
    {
        var knockback = new Vector2(300f, 0f);

        var fresh = new PlayerCharacter(new Vector2(40f, 20f));
        fresh.OnHit(MakeHit(fresh.Body, knockback),
                    new Hurtbox(fresh.Body.Bounds, Faction.Player1, fresh.Id));

        var battered = new PlayerCharacter(new Vector2(40f, 20f));
        battered.Health = 0.5f;                       // one hit from a KO
        battered.Combat.DamageTaken = 4.5f;
        battered.OnHit(MakeHit(battered.Body, knockback),
                       new Hurtbox(battered.Body.Bounds, Faction.Player1, battered.Id));

        output.WriteLine($"fresh dv {fresh.Body.Velocity.X:F1}, battered dv {battered.Body.Velocity.X:F1}");
        Assert.Equal(fresh.Body.Velocity.X, battered.Body.Velocity.X, 3);
    }

    // The heal (AbsorbAction): hurt, crouched on Down and still. Nothing is paid and no block is
    // touched until the ring is full. Every number comes from MovementConfig, never from here.
    private sealed class HealRig
    {
        public readonly PlayerCharacter P = new(new Vector2(150f, 20f));
        private readonly ChunkMap _terrain;
        private readonly Controller _ctrl = new();
        private readonly HitboxWorld _hbx = new();
        private readonly HurtboxWorld _hux = new();
        private readonly int _solid;

        public HealRig(int floorRows)
        {
            _terrain = SimTerrain.FromAscii(string.Concat(Enumerable.Repeat(new string('O', 28) + "\n", 3))
                + string.Join("\n", Enumerable.Repeat(new string('X', 28), floorRows)), originTileX: 0, originTileY: 0);
            _solid = Solid();
            Run(30, down: false);       // settle onto the floor first
            Hit(); Hit(); Hit(); Hit();
            Run(60, down: false);       // and out of the hitstun
        }

        public static int WindUp => SimFrames.FromSeconds(MovementConfig.Current.AbsorbSeconds, Dt);
        public int  Eaten => _solid - Solid();
        public void Hit() => P.OnHit(MakeHit(P.Body, Vector2.Zero), new Hurtbox(P.Body.Bounds, Faction.Player1, P.Id));
        // A light blow from the front, onto the shield if it is up.
        public void Strike() => P.OnHit(MakeHit(P.Body, new Vector2(-120f, 0f)), new Hurtbox(P.Body.Bounds, Faction.Player1, P.Id));
        public void Run(int frames, bool down, bool shield = false)
        {
            for (int f = 0; f < frames; f++)
            {
                _ctrl.InjectInput(new PlayerInput { Down = down, Shift = shield, MouseWorldPosition = P.Body.Position + new Vector2(100f, 0f) });
                _terrain.TickSprouts(Dt);
                P.Update(_ctrl, _terrain, _hbx, _hux, Dt);
                PhysicsWorld.StepSwept(new List<PhysicsBody> { P.Body }, _terrain, Dt, Gravity);
            }
        }
        private int Solid()
        {
            int n = 0;
            for (int x = 0; x < 28; x++) for (int y = 0; y < 16; y++) if (_terrain.GetCellState(x, y) == TileState.Solid) n++;
            return n;
        }
    }

    [Fact]
    public void Heal_PaysAndEatsTheBlocks_OnlyWhenTheRingIsFull_OncePerPress()
    {
        var r = new HealRig(floorRows: 8);
        float hurt = r.P.Health;

        r.Run(HealRig.WindUp * 3 / 4, down: true);
        output.WriteLine($"3/4: {r.P.CurrentActionName} hp {r.P.Health} showing {r.P.PendingHealth} eaten {r.Eaten} lit {AbsorbAction.TakenCount(r.P.Abilities.Absorb)}");
        Assert.Equal(hurt, r.P.Health);
        Assert.Equal(0, r.Eaten);
        Assert.True(r.P.PendingHealth > hurt);

        r.Run(HealRig.WindUp / 2, down: true);
        output.WriteLine($"done: hp {r.P.Health} eaten {r.Eaten}");
        Assert.Equal(hurt + MovementConfig.Current.AbsorbHeal, r.P.Health, 3);
        int eaten = r.Eaten;
        Assert.True(eaten > 0);

        r.Run(HealRig.WindUp * 2, down: true);      // still holding: that press is spent
        Assert.Equal(eaten, r.Eaten);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Heal_BrokenOffEarly_PaysAndEatsNothing(bool hit)
    {
        var r = new HealRig(floorRows: 8);
        r.Run(HealRig.WindUp * 3 / 4, down: true);
        if (hit) r.Hit();
        float hp = r.P.Health;
        r.Run(HealRig.WindUp / 2, down: hit);       // hit: keeps holding, and has to start over
        Assert.Equal(hp, r.P.Health);
        Assert.Equal(0, r.Eaten);
        Assert.True(r.P.PendingHealth < hp + 0.75f * MovementConfig.Current.AbsorbHeal, "the built-up part should be gone");
    }

    // The blocks in reach are worth part of a heal: the same wind-up, a smaller payout.
    [Fact]
    public void Heal_WithTooFewBlocksInReach_RunsItsCourse_AndPaysForWhatItGot()
    {
        var r = new HealRig(floorRows: 1);
        MovementConfig.Current.AbsorbDirtBlocks *= 4f;
        try
        {
            float hp = r.P.Health;
            r.Run(HealRig.WindUp * 3 / 4, down: true);
            Assert.Equal(-1, r.P.Abilities.Absorb.Next);     // nothing left to take...
            Assert.Equal(hp, r.P.Health);                           // ...but not done yet
            Assert.Equal(0, r.Eaten);
            float share = r.P.Abilities.Absorb.Fill;
            Assert.InRange(share, 0.01f, 0.9f);

            r.Run(HealRig.WindUp / 2, down: true);
            output.WriteLine($"share {share} paid {r.P.Health - hp} eaten {r.Eaten}");
            Assert.Equal(hp + share * MovementConfig.Current.AbsorbHeal, r.P.Health, 3);
            Assert.True(r.Eaten > 0);
        }
        finally { MovementConfig.Current.AbsorbDirtBlocks /= 4f; }
    }

    // The shield does not interrupt the heal, whether it goes up before or during it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Heal_CarriesOnUnderTheShield(bool fromTheStart)
    {
        var r = new HealRig(floorRows: 8);
        float hp = r.P.Health;
        r.Run(HealRig.WindUp / 2, down: true, shield: fromTheStart);
        r.Run(HealRig.WindUp / 4, down: true, shield: true);
        Assert.IsType<GuardAction>(r.P.CurrentAction);
        Assert.Equal(hp, r.P.Health);
        Assert.True(r.P.PendingHealth > hp + 0.5f * MovementConfig.Current.AbsorbHeal, "the first half should have been kept");

        r.Run(HealRig.WindUp / 2, down: true, shield: true);
        Assert.Equal(hp + MovementConfig.Current.AbsorbHeal, r.P.Health, 3);
        Assert.True(r.Eaten > 0);
    }

    // The hail mary: a perfect parry mid-heal costs neither HP nor the heal...
    [Fact]
    public void Heal_SurvivesAPerfectParry()
    {
        var r = new HealRig(floorRows: 8);
        float hp = r.P.Health;
        r.Run(HealRig.WindUp * 3 / 4, down: true);
        float built = r.P.PendingHealth;
        r.Run(2, down: true, shield: true);
        r.Strike();
        Assert.Equal(hp, r.P.Health);
        Assert.True(r.P.Combat.HitstopActive, "precondition: the hit was parried");
        r.Run(1, down: true, shield: true);
        Assert.True(r.P.PendingHealth >= built, "the parry should not touch the built-up part");

        int freeze = SimFrames.FromSeconds(CombatState.GuardParryHitstopSeconds, Dt);
        r.Run(HealRig.WindUp / 4 + freeze + 2, down: true, shield: true);
        Assert.Equal(hp + MovementConfig.Current.AbsorbHeal, r.P.Health, 3);
    }

    // ...while a held block's chip starts it over, under the same shield and the same Down press.
    [Fact]
    public void Heal_StartsOver_WhenAHeldBlockChips()
    {
        var r = new HealRig(floorRows: 8);
        r.Run(HealRig.WindUp * 3 / 4, down: true, shield: true);
        float before = r.P.Health;
        r.Strike();
        float hp = r.P.Health;
        Assert.InRange(before - hp, 0.001f, 0.5f * HitDamage);     // precondition: chip, not a clean hit

        r.Run(HealRig.WindUp / 2, down: true, shield: true);
        Assert.IsType<GuardAction>(r.P.CurrentAction);
        Assert.Equal(hp, r.P.Health);
        Assert.Equal(0, r.Eaten);

        r.Run(HealRig.WindUp, down: true, shield: true);
        Assert.Equal(hp + MovementConfig.Current.AbsorbHeal, r.P.Health, 3);
    }

    // A KO ends the life: full HP, a cleared tally, and — easy to miss — a cleared
    // heal clock, or the fatal hit would carry into the fresh life.
    [Fact]
    public void Respawn_ClearsTheTally_AndRefills()
    {
        var p = new PlayerCharacter(new Vector2(40f, 20f));
        p.OnHit(MakeHit(p.Body, Vector2.Zero), new Hurtbox(p.Body.Bounds, Faction.Player1, p.Id));
        p.Health = 0.1f;

        p.Respawn(new Vector2(40f, 20f));
        Assert.Equal(0f, p.Combat.DamageTaken);
        Assert.Equal(p.MaxHealth, p.Health);
    }

    // ── The stab is the launcher ─────────────────────────────────────────────────
    //
    // The headline of the knockback pass: every slash came down ~40% and the launch
    // floor halved, while StabAction's strike speed was deliberately left alone. The
    // stab is slow, committed and telegraphed by a whole wind-up, and it should be
    // the move that sends someone flying — so this asserts the GAP, not either number.

    private static readonly Vector2 AttackerStart = new(70f, 20f);
    private static readonly Vector2 VictimStart   = new(95f, 20f);

    // Press at f15 and release the same frame ⇒ Click ⇒ GroundSlash1.
    private static InputScript SlashScript()
    {
        var aim = new Vector2(180f, 28f);
        return new InputScript()
            .For   (15, new PlayerInput { MouseWorldPosition = aim })
            .For   ( 1, new PlayerInput { LeftClick = true, MouseWorldPosition = aim })
            .Forever   (new PlayerInput { MouseWorldPosition = aim });
    }

    // Press at f15, hold 16 frames at 60 Hz (> 0.2s click cap) while swiping outward, release ⇒ Stab.
    private static InputScript StabScript()
    {
        var press   = new Vector2(120f, 28f);
        var release = new Vector2(180f, 28f);
        return new InputScript()
            .For   (15, new PlayerInput { MouseWorldPosition = press })
            .For   ( 1, new PlayerInput { LeftClick = true, MouseWorldPosition = press })
            .For   (16, new PlayerInput { LeftClick = true, MouseWorldPosition = release })
            .Forever   (new PlayerInput { MouseWorldPosition = release });
    }

    // Peak horizontal speed the victim reaches, and what it cost them in HP.
    private (float peakVx, float damage, string move) RunAttack(InputScript attacker)
    {
        float peak = 0f, damage = 0f;
        string move = "";
        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = FlatGround(),
            Frames  = 60,
            Dt      = Dt,
            Gravity = Gravity,
            Players = new[]
            {
                new SimPlayer { StartPosition = AttackerStart, Script = attacker },
                new SimPlayer { StartPosition = VictimStart, Script = InputScript.Always(default),
                                Faction = Faction.Neutral },
            },
        },
        onFrame: (f, ps) =>
        {
            peak = MathF.Max(peak, MathF.Abs(ps[1].Body.Velocity.X));
            if (ps[0].CurrentActionName.Contains("Slash") || ps[0].CurrentActionName.Contains("Stab"))
                move = ps[0].CurrentActionName;
        },
        outPlayers: ps => damage = ps[1].Combat.DamageTaken);
        return (peak, damage, move);
    }

    [Fact]
    public void Stab_LaunchesFarHarderThanASlash()
    {
        var slash = RunAttack(SlashScript());
        var stab  = RunAttack(StabScript());

        output.WriteLine($"{slash.move}: peak vx {slash.peakVx:F0}, {slash.damage} HP");
        output.WriteLine($"{stab.move}: peak vx {stab.peakVx:F0}, {stab.damage} HP");

        Assert.True(slash.damage > 0f, "precondition: the slash should have connected");
        Assert.True(stab.damage  > 0f, "precondition: the stab should have connected");
        Assert.True(stab.peakVx > slash.peakVx * 2.5f,
            $"The stab should be in a different class from a light slash " +
            $"({stab.peakVx:F0} vs {slash.peakVx:F0} px/s).");
    }

    // …and a light slash is not itself a launch. 100 px/s is the MinLaunch floor; the
    // guard is that a poke stays around it rather than at the half-a-run-speed shove
    // (180) it used to hand out for merely connecting.
    [Fact]
    public void ALightSlash_ShovesRatherThanLaunches()
    {
        var slash = RunAttack(SlashScript());
        output.WriteLine($"{slash.move} peak vx {slash.peakVx:F0} px/s");
        Assert.True(slash.damage > 0f, "precondition: the slash should have connected");
        Assert.True(slash.peakVx < 160f,
            $"A light slash should not launch ({slash.peakVx:F0} px/s).");
    }
}
