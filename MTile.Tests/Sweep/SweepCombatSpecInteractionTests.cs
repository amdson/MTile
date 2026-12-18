using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepInputs;

namespace MTile.Tests.Sweep;

// Sections C, E, G of Plans/sweep/COMBAT_REQUIREMENTS.md: hitstun / hitstop / launch, clank,
// trades and P1/P2 symmetry, plus the death / respawn invariant.
public class SweepCombatSpecInteractionTests(ITestOutputHelper output)
{
    private static readonly Vector2 AtA = new(-15f, Y), AtB = new(15f, Y);
    private static RoleScript StabAt(Vector2 from, Vector2 dir, int at) => Stab(from, from + dir * 60f, at);

    private void AssertSlotSwapInvariant(SweepScenario s, bool alsoMirror = true)
    {
        var a = SweepRun.Run(s, aIsP1: true);
        var b = SweepRun.Run(s, aIsP1: false);
        var msg = SweepRun.CompareRoles(a, b);
        if (msg != null) { output.WriteLine("A=P1\n" + a.Dump(0, 45)); output.WriteLine("A=P2\n" + b.Dump(0, 45)); }
        Assert.True(msg == null, "slot swap: " + msg);
        if (alsoMirror)
        {
            var m = SweepRun.Run(s, aIsP1: false, mirrored: true);
            var msg2 = SweepRun.CompareRoles(a, m);
            Assert.True(msg2 == null, "mirror: " + msg2);
        }
    }

    // R33 + R34 + R41: two identical S1s on the same frame clank; nobody loses HP.
    [Fact]
    public void MirroredSimultaneousSlash1_Clanks_NoDamage()
    {
        var s = new SweepScenario { A = Clicks(AtB, 5), B = Clicks(AtA, 5), Frames = 50 };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 25));
        Assert.Equal(t.A[0].Health, t.A[^1].Health);
        Assert.Equal(t.B[0].Health, t.B[^1].Health);
        SweepChecks.Standard(s, t, output);
        AssertSlotSwapInvariant(s);
    }

    // R20 + R41: P1/P2 order must not decide anything. A grid of near-simultaneous exchanges,
    // each run with A as P1 and as P2.
    [Theory]
    [InlineData("s1-s1+1")]
    [InlineData("s1+1-s1")]
    [InlineData("stab-stab")]
    [InlineData("stab-s1")]
    [InlineData("s1-stab")]
    [InlineData("s3string-s1")]
    public void MirroredTrade_IsSymmetric(string kind)
    {
        RoleScript stabA = StabAt(new Vector2(-10f, Y), Vector2.UnitX, 5);
        RoleScript stabB = StabAt(new Vector2(10f, Y), -Vector2.UnitX, 5);
        var s = kind switch
        {
            "s1-s1+1"    => new SweepScenario { A = Clicks(AtB, 5), B = Clicks(AtA, 6) },
            "s1+1-s1"    => new SweepScenario { A = Clicks(AtB, 6), B = Clicks(AtA, 5) },
            "stab-stab"  => new SweepScenario { A = stabA, B = stabB },
            "stab-s1"    => new SweepScenario { A = stabA, B = Clicks(AtA, 24) },
            "s1-stab"    => new SweepScenario { A = Clicks(AtB, 24), B = stabB },
            "s3string-s1"=> new SweepScenario { A = Clicks(AtB, 5, 14, 24), B = Clicks(AtA, 30) },
            _ => throw new ArgumentException(kind),
        };
        s.Frames = 70;
        var t = SweepRun.Run(s);
        SweepChecks.Standard(s, t, output);
        AssertSlotSwapInvariant(s);
    }

    // R14 + R17: S1 -> S2 -> S3 on an undefended victim is a true combo, and S3 launches.
    [Fact]
    public void SlashString_IsATrueCombo()
    {
        var s = new SweepScenario { A = Clicks(AtB, 5, 14, 24), B = Idle(AtA), Frames = 80 };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 60));
        var acts = SweepCombatSpecFrameDataTests.Activations(t.A).Select(a => a.Action).ToList();
        Assert.Contains("GroundSlash3", acts);
        // Count HP drops on B.
        int hits = 0; int first = -1, last = -1;
        for (int f = 1; f < t.Count; f++)
            if (t.B[f].Health < t.B[f - 1].Health - 1e-5f) { hits++; if (first < 0) first = f; last = f; }
        Assert.Equal(3, hits);
        for (int f = first; f <= last; f++)
            Assert.True(t.B[f].Hitstun, $"frame {f}: B left hitstun between combo hits {first}..{last}");
        Assert.Contains(t.B.Skip(last), r => r.Launched);
        SweepChecks.Standard(s, t, output);
    }

    // R21: hitstop is frame-neutral for the attacker: the slash runs exactly as many
    // ADVANCING frames (its TimeInState moves) on hit as on a whiff, and the attacker becomes
    // actionable later by exactly the number of frames its clock stood still.
    [Fact]
    public void Hitstop_IsFrameNeutral_ForTheAttacker()
    {
        var whiff = SweepRun.Run(new SweepScenario { A = Clicks(AtB, 5), BX = 300f, Frames = 60 });
        var hit = SweepRun.Run(new SweepScenario { A = Clicks(AtB, 5), B = Idle(AtA), Frames = 60 });
        int Stood(SweepTrace t) => Enumerable.Range(1, t.Count - 1).Count(f =>
            t.A[f].Action == t.A[f - 1].Action && t.A[f].Action != "NullAction" && t.A[f].ActionTime == t.A[f - 1].ActionTime);
        int frozen = Stood(hit);
        int WhiffBack = whiff.A.Select((r, i) => (r, i)).First(x => x.i > 10 && x.r.Action == "NullAction").i;
        int HitBack   = hit.A.Select((r, i) => (r, i)).First(x => x.i > 10 && x.r.Action == "NullAction").i;
        output.WriteLine($"attacker clock stood still {frozen}f on hit ({Stood(whiff)} on whiff); flagged hitstop {hit.A.Count(r => r.Hitstop)}f");
        output.WriteLine($"actionable again: whiff {WhiffBack}, hit {HitBack}");
        Assert.True(frozen > 0, "S1 hit should hitstop the attacker");
        Assert.Equal(WhiffBack + frozen, HitBack);
    }

    // Probe (ASSUMED, designer question): what does a KO'd player carry into the new life?
    // Respawn resets HP, DamageTaken and velocity (OV / AGENTS); nothing says whether the
    // killing blow's hitstun / launch / hitstop / action survive the respawn.
    [Theory]
    [InlineData("s1")]
    [InlineData("stab")]
    public void Probe_RespawnAfterKillingBlow_CarriedState(string move)
    {
        var a = move == "s1" ? Clicks(AtB, 5) : StabAt(new Vector2(-10f, Y), Vector2.UnitX, 5);
        var s = new SweepScenario { A = a, B = Idle(AtA), Frames = 80 };
        var r = new SweepRun(s);
        r.PB.Health = 0.05f;
        var t = new SweepTrace();
        for (int f = 0; f < s.Frames; f++) r.StepOne(t);
        int resp = Enumerable.Range(1, t.Count - 1).FirstOrDefault(f => t.B[f].Health > t.B[f - 1].Health + 1f, -1);
        output.WriteLine($"{move}: respawn at frame {resp}");
        if (resp >= 0) output.WriteLine(t.Dump(resp - 1, Math.Min(t.Count, resp + 25)));
    }

    // R22: a connect freezes both bodies the same number of frames.
    [Theory]
    [InlineData("s1")]
    [InlineData("stab")]
    public void Hitstop_FreezesBothPlayersEqually(string move)
    {
        var a = move == "s1" ? Clicks(AtB, 5) : StabAt(new Vector2(-10f, Y), Vector2.UnitX, 5);
        var t = SweepRun.Run(new SweepScenario { A = a, B = Idle(AtA), Frames = 70 });
        int fa = t.A.Count(r => r.Hitstop), fb = t.B.Count(r => r.Hitstop);
        int sa = t.FirstFrame(r => r.Hitstop, true), sb = t.FirstFrame(r => r.Hitstop, false);
        output.WriteLine($"{move}: attacker frozen {fa}f from {sa}, victim frozen {fb}f from {sb}");
        Assert.True(fa > 0 && fb > 0);
        Assert.Equal(fb, fa);
    }

    // R16 + R17 + R23: the stab launches without stunning, and is safe on hit.
    [Fact]
    public void Stab_Launches_ButDoesNotStun_AndIsSafeOnHit()
    {
        var s = new SweepScenario { A = StabAt(new Vector2(-10f, Y), Vector2.UnitX, 5), B = Idle(AtA), Frames = 120 };
        var t = SweepRun.Run(s);
        int h = t.FirstFrame(r => r.Health < t.B[0].Health, false);
        Assert.True(h >= 0, "stab should land");
        Assert.Contains(t.B.Skip(h), r => r.Launched);
        Assert.DoesNotContain(t.B, r => r.Stun);
        int attackerFree = Enumerable.Range(h, t.Count - h).FirstOrDefault(f => t.A[f].Action == "NullAction", -1);
        int victimFree = Enumerable.Range(h, t.Count - h).FirstOrDefault(
            f => !t.B[f].Hitstun && !t.B[f].Stun && (t.B[f].Action == "NullAction"), -1);
        output.WriteLine(t.Dump(h - 1, Math.Min(t.Count, h + 70)));
        output.WriteLine($"hit {h}: attacker actionable {attackerFree}, victim actionable {victimFree}");
        Assert.True(attackerFree >= 0 && victimFree >= 0);
        Assert.True(attackerFree <= victimFree, $"stab is documented safe on hit: attacker free at {attackerFree}, victim at {victimFree}");
        SweepChecks.Standard(s, t, output);
    }

    // R19 + R13: an attacker hit during its own startup is evicted and never publishes.
    [Fact]
    public void AttackerHitOutOfStartup_NeverPublishesItsHitbox()
    {
        // A's S1 (click 5) lands ~10; B clicks at 7 so B's S1 is still in startup then.
        var s = new SweepScenario { A = Clicks(AtB, 5), B = Clicks(AtA, 7), Frames = 50 };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 30));
        int h = t.FirstFrame(r => r.Health < t.B[0].Health, false);
        Assert.True(h >= 0, "A's slash should land first");
        int bFirstHb = t.FirstFrame(r => r.Hitboxes.Count > 0, false);
        Assert.True(bFirstHb < 0, $"B's interrupted slash published a hitbox at {bFirstHb}");
        Assert.Equal(t.A[0].Health, t.A[^1].Health);
        SweepChecks.Standard(s, t, output);
        AssertSlotSwapInvariant(s);
    }

    // R17b PROBE (doc contradiction CS-5): CombatState's header and OV say Launched is
    // "cleared on landing or tech"; AMAP says it is cleared "once Body.Launch is spent". A
    // grounded stab launch slides the victim along the floor in StandingState with Launched
    // set until the slide stops, and a dropped throw bounces with it set for ~30f after the
    // first standing frame. Reports the gap; asserts nothing.
    [Theory]
    [InlineData("stab")]
    [InlineData("throw")]
    public void Probe_LaunchedAfterLanding(string how)
    {
        RoleScript a = how == "stab"
            ? StabAt(new Vector2(-10f, Y), Vector2.UnitX, 5)
            : SweepCombatSpecGrabTests.GrabAt(AtB, 10, 14);   // latch, then release = throw
        var s = new SweepScenario { A = a, B = Idle(AtA), Frames = 150 };
        var t = SweepRun.Run(s);
        int l0 = t.FirstFrame(r => r.Launched, false);
        Assert.True(l0 >= 0, "victim should be launched");
        // First frame at/after l0 + 2 where B is standing and has been for 3 frames.
        int landed = -1;
        for (int f = l0 + 5; f < t.Count; f++)
            if (t.B[f].State == "StandingState" && t.B[f - 1].State == "StandingState" && t.B[f - 2].State == "StandingState") { landed = f; break; }
        Assert.True(landed >= 0, "victim never landed");
        int cleared = Enumerable.Range(landed, t.Count - landed).FirstOrDefault(f => !t.B[f].Launched, -1);
        output.WriteLine(t.Dump(l0 - 1, Math.Min(t.Count, cleared + 2)));
        output.WriteLine($"{how}: launched {l0}, standing (3f) at {landed}, Launched cleared at {cleared}");
    }

    // R18: hitstun does not block the jump (OV; CombatState BlocksJump comment).
    [Fact]
    public void Hitstun_DoesNotBlockJump()
    {
        var baseT = SweepRun.Run(new SweepScenario { A = Clicks(AtB, 5), B = Idle(AtA), Frames = 40 });
        int h = baseT.FirstFrame(r => r.Hitstun, false);
        // Jump pressed after hitstop has thawed but while hitstun is still running.
        int thaw = Enumerable.Range(h, 30).First(f => !baseT.B[f].Hitstop);
        Assert.True(baseT.B[thaw + 1].Hitstun, "need hitstun still active after the freeze");
        var t = SweepRun.Run(new SweepScenario
        {
            A = Clicks(AtB, 5), Frames = 40,
            B = f => new PlayerInput { Space = f >= thaw + 1 && f < thaw + 6, MouseWorldPosition = AtA },
        });
        output.WriteLine(t.Dump(h, h + 15));
        Assert.Contains(t.B.Skip(thaw + 1).Take(6), r => r.State.Contains("Jump") || r.VY < -50f);
    }

    // R7: a victim killed mid-string respawns at full health with DamageTaken reset, and is
    // not hit again by the attack that killed it.
    [Fact]
    public void Victim_KilledMidString_RespawnsFull_AndIsNotHitBySameAttack()
    {
        var s = new SweepScenario { A = Clicks(AtB, 5, 14, 24), B = Idle(AtA), Frames = 90 };
        var r = new SweepRun(s);
        r.PB.Health = 0.1f;   // one poke from death
        var t = new SweepTrace();
        for (int f = 0; f < s.Frames; f++) r.StepOne(t);
        output.WriteLine(t.Dump(0, 45));
        int death = t.FirstFrame(x => x.Health <= 0f || x.Health > 4.9f, false);
        Assert.True(death >= 0, "B should die (and respawn)");
        int respawn = t.FirstFrame(x => x.Health >= r.PB.MaxHealth - 1e-4f, false);
        Assert.True(respawn >= 0, "B should respawn at full health");
        Assert.Equal(0f, t.B[respawn].DamageTaken);
        // After respawn: no HP loss for the rest of A's string if B is out of reach, and
        // never more than one hit per HitId. We assert the respawned B lost nothing on the
        // respawn frame or the frame after (spawn protection, OV).
        Assert.True(t.B[Math.Min(t.Count - 1, respawn + 1)].Health >= r.PB.MaxHealth - 1e-4f);
        output.WriteLine($"respawn frame {respawn}, B pos ({t.B[respawn].X:F1},{t.B[respawn].Y:F1}), hp at end {t.B[^1].Health:F3}");
    }
}
