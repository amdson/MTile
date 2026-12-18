using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepInputs;

namespace MTile.Tests.Sweep;

// Section A of Plans/sweep/COMBAT_REQUIREMENTS.md: damage and hit application.
public class SweepCombatSpecDamageTests(ITestOutputHelper output)
{
    private static readonly Vector2 AtB = new(15f, Y);

    internal static SweepScenario Slash1Hit(int frames = 60) => new()
    {
        A = Clicks(AtB, 5),
        B = Idle(new Vector2(-15f, Y)),
        Frames = frames,
    };

    // R4
    [Fact]
    public void Players_StartAtMaxHealthFive()
    {
        var r = new SweepRun(new SweepScenario());
        Assert.Equal(5f, r.PA.MaxHealth);
        Assert.Equal(r.PA.MaxHealth, r.PA.Health);
        Assert.Equal(r.PB.MaxHealth, r.PB.Health);
    }

    // R1, R2, R3, R15 + standard checks (R13, R39, R40)
    [Fact]
    public void Slash1_Unguarded_TakesExactlyBodyDamage_Once()
    {
        var s = Slash1Hit();
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 40));

        int s1 = t.FirstFrame(r => r.Action == "GroundSlash1", roleA: true);
        Assert.True(s1 >= 0, "click should fire GroundSlash1");
        var ids = t.A.SelectMany(r => r.Hitboxes).Where(h => h.BodyDamage > 0).Select(h => h.HitId).Distinct().ToList();
        Assert.Single(ids);
        float bodyDamage = t.A.SelectMany(r => r.Hitboxes).First(h => h.HitId == ids[0]).BodyDamage;

        float lost = t.B[0].Health - t.B[^1].Health;
        Assert.Equal(bodyDamage, lost, 4);                         // R1 + R2 (once, not per active frame)
        Assert.Equal(t.A[0].Health, t.A[^1].Health);               // R3 attacker untouched
        Assert.Contains(t.B, r => r.Hitstun);                      // R15

        SweepChecks.Standard(s, t, output);
    }

    // R5: knockback is a flat property of the attack, independent of the victim's damage tally.
    [Fact]
    public void Knockback_IndependentOfVictimDamageTaken()
    {
        var fresh = SweepRun.Run(Slash1Hit());

        // Same scenario, but the victim has already lost HP (set directly: we want only the
        // tally to differ, not position or state).
        var s = Slash1Hit();
        var r = new SweepRun(s);
        r.PB.Health -= 2f;
        r.PB.Combat.AddDamage(2f);
        var hurt = new SweepTrace();
        for (int f = 0; f < s.Frames; f++) r.StepOne(hurt);

        int hit = fresh.FirstFrame(x => x.Hitstun, roleA: false);
        Assert.True(hit >= 0);
        for (int f = hit; f < hit + 15; f++)
        {
            Assert.Equal(fresh.B[f].VX, hurt.B[f].VX, 3);
            Assert.Equal(fresh.B[f].X,  hurt.B[f].X,  3);
        }
    }

    // R41 for the plain hit: A in either slot, and the mirrored world, give the same result.
    [Fact]
    public void Mirror_Slash1Hit_SameDamageAndKnockback()
    {
        var s = Slash1Hit();
        var baseT = SweepRun.Run(s, aIsP1: true);
        var swapped = SweepRun.Run(s, aIsP1: false);
        var mirrored = SweepRun.Run(s, aIsP1: false, mirrored: true);
        var msg1 = SweepRun.CompareRoles(baseT, swapped);
        var msg2 = SweepRun.CompareRoles(baseT, mirrored);
        output.WriteLine("swap: " + (msg1 ?? "ok"));
        output.WriteLine("mirror: " + (msg2 ?? "ok"));
        Assert.Null(msg1);
        Assert.Null(msg2);
    }
}
