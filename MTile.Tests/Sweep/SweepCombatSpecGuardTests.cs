using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepInputs;

namespace MTile.Tests.Sweep;

// Section D of Plans/sweep/COMBAT_REQUIREMENTS.md: guard / parry / counter, whole-sim.
// A (left) attacks, B (right) defends. Hit frames are measured from an unguarded baseline
// run of the same attack, never hard-coded.
public class SweepCombatSpecGuardTests(ITestOutputHelper output)
{
    private static readonly Vector2 AtA = new(-15f, Y), AtB = new(15f, Y);
    // Perfect window: CombatState.GuardPerfectWindowSeconds is private; CLAUDE.md / OV / AGENTS
    // all say "7f". We only ever probe well inside (<= 3f) or well outside (>= 12f) it.
    private const int SafelyInside = 3, SafelyOutside = 14;

    // Late enough that a guard raised SafelyOutside before the hit starts after frame 0.
    internal static RoleScript Slash1 => Clicks(AtB, 25);
    internal static RoleScript StabAtB => Stab(new Vector2(-10f, Y), new Vector2(50f, Y), 5);

    // First frame B is hit in an unguarded run (B idle).
    private static int HitFrame(RoleScript attack, out float bodyDamage)
    {
        var t = SweepRun.Run(new SweepScenario { A = attack, B = Idle(AtA), Frames = 60 });
        int h = t.FirstFrame(r => r.Health < t.B[0].Health, roleA: false);
        Assert.True(h >= 0, "baseline attack never landed");
        bodyDamage = t.B[0].Health - t.B[h].Health;
        return h;
    }

    private SweepTrace RunGuarded(RoleScript attack, int guardFrom, Vector2 aim, int frames = 70, RoleScript bOverride = null)
    {
        var s = new SweepScenario { A = attack, B = bOverride ?? Guard(aim, guardFrom), Frames = frames };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 40));
        SweepChecks.Standard(s, t, output);
        return t;
    }

    // R24 (slash)
    [Fact]
    public void PerfectParry_AbsorbsSlash()
    {
        int h = HitFrame(Slash1, out _);
        var t = RunGuarded(Slash1, h - SafelyInside, AtA);
        Assert.Equal(t.B[0].Health, t.B[^1].Health);
        Assert.DoesNotContain(t.B, r => r.Hitstun);
    }

    // R24 (heavy): the perfect window is weight-blind.
    [Fact]
    public void PerfectParry_AbsorbsStab()
    {
        int h = HitFrame(StabAtB, out _);
        var t = RunGuarded(StabAtB, h - SafelyInside, AtA);
        Assert.Equal(t.B[0].Health, t.B[^1].Health);
        Assert.DoesNotContain(t.B, r => r.Hitstun || r.Launched);
        var hb = t.A.SelectMany(r => r.Hitboxes).Where(h => h.BodyDamage > 0).ToList();
        output.WriteLine($"stab boxes (BodyDamage/Damage): {string.Join(" ", hb.Select(h => $"{h.BodyDamage:F3}/{h.Damage:F3}").Distinct())}; parry charged counter: {t.B.Any(r => r.GuardCharged)}");
    }

    // R26 across a string: a held guard blocks all three slashes with chip and keeps the stance
    // (S3 is over GuardHoldMaxDamage but declares Hitbox.GuardHolds, 2026-12-21).
    [Fact]
    public void HeldGuard_vs_SlashString_AllThreeBlocked()
    {
        var unguarded = SweepRun.Run(new SweepScenario { A = Clicks(AtB, 25, 34, 44), B = Idle(AtA), Frames = 90 });
        var s = new SweepScenario { A = Clicks(AtB, 25, 34, 44), B = Guard(AtA, 0), Frames = 90 };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 80));
        var drops = Enumerable.Range(1, t.Count - 1).Where(f => t.B[f].Health < t.B[f - 1].Health - 1e-5f)
                              .Select(f => (f, d: t.B[f - 1].Health - t.B[f].Health, act: t.A[f].Action)).ToList();
        foreach (var d in drops) output.WriteLine($"frame {d.f}: lost {d.d:F3} to {d.act}");
        var full = Enumerable.Range(1, unguarded.Count - 1).Where(f => unguarded.B[f].Health < unguarded.B[f - 1].Health - 1e-5f)
                             .Select(f => unguarded.B[f - 1].Health - unguarded.B[f].Health).ToList();
        output.WriteLine($"unguarded hits: {string.Join(", ", full.Select(x => x.ToString("F3")))}");
        int s3 = t.FirstFrame(r => r.Action == "GroundSlash3", true);
        Assert.True(s3 >= 0, "the string should reach S3 against a guard");
        Assert.Contains(drops, d => d.f >= s3);
        foreach (var d in drops)
            Assert.True(d.d < 0.5f * full[0], $"frame {d.f}: {d.d} is not chip");
        Assert.DoesNotContain(t.B, r => r.Hitstun);
        SweepChecks.Standard(s, t, output);
    }

    // R25 + R16: a parried slash arms the counter; a click fires GuardRetaliateAction, which stuns.
    [Fact]
    public void PerfectParry_ArmsCounter_ClickFiresGuardRetaliate_WhichStuns()
    {
        int h = HitFrame(Slash1, out _);
        int g = h - SafelyInside;
        // B: guard from g; after the parry, release Shift? No - the docs say the counter is a
        // Click while GuardCharged (OV). Keep Shift held and click 4 frames after the parry.
        RoleScript b = f => new PlayerInput { Shift = f >= g, LeftClick = f == h + 4, MouseWorldPosition = AtA };
        var t = RunGuarded(Slash1, g, AtA, frames: 80, bOverride: b);
        Assert.Contains(t.B, r => r.GuardCharged);
        Assert.Contains(t.B, r => r.Action == "GuardRetaliateAction");
        Assert.True(t.A[^1].Health < t.A[0].Health, "the counter should land on A");
        Assert.Contains(t.A, r => r.Stun);
    }

    // R26: a HELD guard (outside the perfect window) blocks a poke: chip only, no hitstun,
    // and the stance stays up.
    [Fact]
    public void HeldGuard_BlocksSlash1_WithChipAndNoHitstun()
    {
        int h = HitFrame(Slash1, out float bd);
        Assert.True(bd <= 0.5f, $"S1 body damage {bd} is documented as a poke (<= 0.5)");
        var t = RunGuarded(Slash1, Math.Max(0, h - SafelyOutside), AtA);
        float lost = t.B[0].Health - t.B[^1].Health;
        output.WriteLine($"S1 body damage {bd}, lost through held guard {lost}");
        Assert.True(lost > 0f && lost < bd, $"chip expected: 0 < {lost} < {bd}");
        Assert.DoesNotContain(t.B, r => r.Hitstun);
        Assert.True(t.B.Skip(h).Take(10).All(r => r.Action == "GuardAction"), "guard should stay up after a held block");
    }

    // R27: a heavy (stab) gets through a held guard.
    [Fact]
    public void HeldGuard_DoesNotStopStab()
    {
        int h = HitFrame(StabAtB, out float bd);
        Assert.True(bd > 0.5f, $"stab body damage {bd} is documented as a heavy (> 0.5)");
        var t = RunGuarded(StabAtB, Math.Max(0, h - 20), AtA);
        float lost = t.B[0].Health - t.B[^1].Health;
        output.WriteLine($"stab body damage {bd}, lost through held guard {lost}");
        Assert.True(lost > 0f, "a heavy should get through a held guard");
    }

    // R29: guard aimed AWAY from the attacker does not block.
    [Fact]
    public void Guard_AimedAway_DoesNotBlock()
    {
        int h = HitFrame(Slash1, out float bd);
        var t = RunGuarded(Slash1, h - SafelyInside, new Vector2(80f, Y));   // cone points right, A is left
        float lost = t.B[0].Health - t.B[^1].Health;
        Assert.Equal(bd, lost, 4);
    }

    // R30: guard is a ground stance. Holding Shift in the air does not raise it (jump first,
    // Shift a few frames later so it is not the Space+Shift dash chord).
    [Fact]
    public void Guard_NotRaisedInAir()
    {
        var s = new SweepScenario
        {
            A = Idle(AtB), Frames = 40,
            B = f => new PlayerInput { Space = f >= 2 && f < 8, Shift = f >= 8 && f < 20, MouseWorldPosition = AtA },
        };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 25));
        for (int f = 8; f < 20; f++)
            if (t.B[f].State != "StandingState" && t.B[f].State != "CrouchedState")
                Assert.False(t.B[f].Action == "GuardAction", $"frame {f}: guard up while {t.B[f].State}");
    }

    // R30 (second half) is a DOC CONTRADICTION, not a bug (COMBAT_SPEC_FINDINGS CS-3): OV,
    // AMAP and AGENTS say guard needs "no Left/Right", but GuardAction's own header
    // (DefenseAndGrabActions.cs:9-11) designs walking backward at half speed while shielding,
    // and that is what the game does. This probe reports the behavior; it asserts nothing.
    [Fact]
    public void Probe_GuardWhileWalking()
    {
        var s = new SweepScenario
        {
            A = Idle(AtB), Frames = 30, AX = -100f, BX = 100f,
            B = f => new PlayerInput { Right = f >= 2, Shift = f >= 2, MouseWorldPosition = new Vector2(-100f, Y) },
        };
        var t = SweepRun.Run(s);
        int g = t.FirstFrame(r => r.Action == "GuardAction", roleA: false);
        output.WriteLine($"Shift+Right: guard up at frame {g}; B vx at end {t.B[^1].VX:F1}, facing {t.B[^1].Facing}");
    }

    // A6 probe (ASSUMED): guard pressed on the very frame the hit arrives. Reported, not asserted.
    [Fact]
    public void Probe_GuardSameFrameAsHit()
    {
        int h = HitFrame(Slash1, out float bd);
        foreach (int k in new[] { 0, 1, 2 })
        {
            var t = SweepRun.Run(new SweepScenario { A = Slash1, B = Guard(AtA, h - k), Frames = 50 });
            output.WriteLine($"guard {k}f before the hit frame: lost {t.B[0].Health - t.B[^1].Health:F3} of {bd}, hitstun {t.B.Any(r => r.Hitstun)}, charged {t.B.Any(r => r.GuardCharged)}");
        }
    }

    // R32 probe: how soon after being hit can the victim raise guard? AMAP says a 5-frame
    // hit-disadvantage cap; AIRLOCK says 0.2 s. Reports the measured gap.
    [Fact]
    public void Probe_GuardEntryWindowAfterHit()
    {
        int h = HitFrame(StabAtB, out _);
        var t = SweepRun.Run(new SweepScenario
        {
            A = StabAtB, Frames = 120,
            B = f => new PlayerInput { Shift = f >= h + 1, MouseWorldPosition = AtA },
        });
        int lastDisadv = -1, guardUp = t.FirstFrame(r => r.Action == "GuardAction", roleA: false);
        for (int f = h; f < t.Count; f++) if (t.B[f].Hitstun || t.B[f].Stun) lastDisadv = f;
        output.WriteLine(t.Dump(h - 2, h + 60));
        output.WriteLine($"hit {h}, guard up {guardUp}, last hitstun/stun frame {lastDisadv}");
    }
}
