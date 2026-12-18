using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepInputs;

namespace MTile.Tests.Sweep;

// Section F of Plans/sweep/COMBAT_REQUIREMENTS.md: grab. Grab = Shift+LMB press with the
// cursor NOT in solid (AMAP GrabAction; BlockGrab claims a press into terrain).
public class SweepCombatSpecGrabTests(ITestOutputHelper output)
{
    private static readonly Vector2 AtA = new(-15f, Y), AtB = new(15f, Y);

    // Press at `at`, hold LMB+Shift for `hold` frames, then release both.
    internal static RoleScript GrabAt(Vector2 cursor, int at, int hold)
        => f => new PlayerInput { Shift = f >= at && f < at + hold, LeftClick = f >= at && f < at + hold, MouseWorldPosition = cursor };

    // R28: a grab beats a guarding victim (the grab field bypasses OnHit).
    [Fact]
    public void Grab_LatchesAGuardingVictim()
    {
        var s = new SweepScenario { A = GrabAt(AtB, 10, 30), B = Guard(AtA, 0), Frames = 60 };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 50));
        Assert.Contains(t.B, r => r.Action == "GuardAction");
        Assert.Contains(t.A, r => r.Action == "GrabAction");
        Assert.Contains(t.B, r => r.Grabbed);
        SweepChecks.Standard(s, t, output);
    }

    // R36: while grabbed, the victim cannot jump or open with a normal slash; the struggle
    // slash is the one attack that may fire.
    [Fact]
    public void Grabbed_VictimCannotJumpOrSlash_ButCanStruggle()
    {
        var s = new SweepScenario
        {
            A = GrabAt(AtB, 10, 60), Frames = 80,
            B = f => new PlayerInput { Space = f >= 25 && f < 28, LeftClick = f == 35 || f == 45, MouseWorldPosition = AtA },
        };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 75));
        int g0 = t.FirstFrame(r => r.Grabbed, false);
        Assert.True(g0 >= 0, "grab should latch");
        for (int f = g0; f < t.Count && t.B[f].Grabbed; f++)
        {
            Assert.DoesNotContain("Jump", t.B[f].State);
            Assert.True(t.B[f].Action is "NullAction" or "RecoveryAction" or "GrabbedSlash",
                $"frame {f}: grabbed victim in {t.B[f].Action}");
        }
        Assert.Contains(t.B, r => r.Action == "GrabbedSlash");
        SweepChecks.Standard(s, t, output);
    }

    // R38: a hold lasts at most FrameData.GrabAction.Active once latched, then throws; the
    // throw launches and stuns (CombatState.RegisterThrown).
    [Fact]
    public void Grab_AutoThrowsAfterActive_LaunchesAndStuns()
    {
        int active = SweepCombat2FrameWindowTests.Fr("GrabAction", "Active").Value;
        var s = new SweepScenario { A = GrabAt(AtB, 10, active + 60), B = Idle(AtA), Frames = active + 90 };
        var t = SweepRun.Run(s);
        int g0 = t.FirstFrame(r => r.Grabbed, false);
        Assert.True(g0 >= 0, "grab should latch");
        int g1 = Enumerable.Range(g0, t.Count - g0).First(f => !t.B[f].Grabbed);
        output.WriteLine(t.Dump(g1 - 3, Math.Min(t.Count, g1 + 15)));
        output.WriteLine($"latched {g0}, released {g1} ({g1 - g0}f), Active {active}f");
        Assert.True(g1 - g0 <= active + 3, $"held {g1 - g0}f > Active {active}f");
        Assert.Contains(t.B.Skip(g1 - 1).Take(10), r => r.Launched);
        Assert.Contains(t.B.Skip(g1 - 1).Take(10), r => r.Stun);
        SweepChecks.Standard(s, t, output);
    }

    // R35: a grab never latches a Helpless victim. Throw B, then re-grab immediately: the
    // thrown victim is Helpless (launched / stunned / thrown hitstun) and must not be latched.
    [Fact]
    public void Grab_DoesNotLatchHelplessVictim_AfterThrow()
    {
        // Release after 8 held frames = a throw; re-press as soon as the attacker can act and
        // keep re-pressing every 4 frames with the cursor on B.
        int firstHold = 8;
        var s = new SweepScenario { B = Idle(AtA), Frames = 120 };
        s.A = f =>
        {
            if (f >= 10 && f < 10 + 6 + firstHold) return new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = AtB };
            bool press = f >= 30 && (f % 4 == 0);
            return new PlayerInput { Shift = f >= 30, LeftClick = press, MouseWorldPosition = AtB };
        };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 90));
        int g0 = t.FirstFrame(r => r.Grabbed, false);
        Assert.True(g0 >= 0, "first grab should latch");
        int g1 = Enumerable.Range(g0, t.Count - g0).First(f => !t.B[f].Grabbed);
        // While B is helpless (thrown hitstun / launched / stun), no new latch.
        for (int f = g1; f < t.Count; f++)
        {
            bool helpless = t.B[f - 1].Launched || t.B[f - 1].Stun;
            if (helpless) Assert.False(t.B[f].Grabbed, $"frame {f}: helpless victim re-grabbed");
        }
    }

    // Probe (ASSUMED): a grab on an airborne (not helpless) victim. Nothing documents
    // whether grabs reach jumpers; reported only.
    [Fact]
    public void Probe_GrabAirborneVictim()
    {
        var s = new SweepScenario
        {
            A = f => new PlayerInput { Shift = f >= 12 && f < 40, LeftClick = f >= 12 && f < 40, MouseWorldPosition = new Vector2(15f, Y - 25f) },
            B = f => new PlayerInput { Space = f >= 5 && f < 9, MouseWorldPosition = AtA },
            Frames = 60,
        };
        var t = SweepRun.Run(s);
        int g = t.FirstFrame(r => r.Grabbed, false);
        output.WriteLine($"airborne victim grabbed at {g} (state then {(g >= 0 ? t.B[g].State : "-")})");
        SweepChecks.Standard(s, t, output);
    }
}
