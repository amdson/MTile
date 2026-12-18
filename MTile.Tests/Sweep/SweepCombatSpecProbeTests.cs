using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepInputs;

namespace MTile.Tests.Sweep;

// Odd scenarios. The ASSUMED parts (Plans/sweep/COMBAT_REQUIREMENTS.md section H) are
// REPORTED, never asserted. What IS asserted here are the INVARIANTS every scenario owes:
// no hitbox outlives its action (R13), determinism (R39), rollback-safety (R40), and the
// P1/P2 slot swap (R41).
public class SweepCombatSpecProbeTests(ITestOutputHelper output)
{
    private static readonly Vector2 AtA = new(-15f, Y), AtB = new(15f, Y);

    private void Report(string name, SweepTrace t)
    {
        var acts = string.Join(" ", SweepCombatSpecFrameDataTests.Activations(t.A).Select(a => $"{a.Action}@{a.Entry}"));
        output.WriteLine($"{name}: A acts [{acts}]");
        output.WriteLine($"{name}: A hp {t.A[0].Health:F3}->{t.A[^1].Health:F3}, B hp {t.B[0].Health:F3}->{t.B[^1].Health:F3}, A hitbox frames {t.A.Count(r => r.Hitboxes.Count > 0)}");
    }

    private void Invariants(SweepScenario s, SweepTrace t, bool slotSwap = true)
    {
        SweepChecks.Standard(s, t, output);
        if (!slotSwap) return;
        var swapped = SweepRun.Run(s, aIsP1: false);
        var msg = SweepRun.CompareRoles(t, swapped);
        if (msg != null) { output.WriteLine("A=P1\n" + t.Dump(0, 50)); output.WriteLine("A=P2\n" + swapped.Dump(0, 50)); }
        Assert.True(msg == null, "slot swap: " + msg);
    }

    // A1: F (bar swap) pressed mid-slash.
    [Fact]
    public void Probe_FSwapMidSlash()
    {
        var plain = SweepRun.Run(new SweepScenario { A = Clicks(AtB, 5), B = Idle(AtA), Frames = 50 });
        var s = new SweepScenario
        {
            A = f => new PlayerInput { LeftClick = f == 5, F = f == 8, MouseWorldPosition = AtB },
            B = Idle(AtA), Frames = 50,
        };
        var t = SweepRun.Run(s);
        Report("plain", plain);
        Report("F@8", t);
        output.WriteLine($"identical in role terms: {SweepRun.CompareRoles(plain, t) ?? "yes"}");
        Invariants(s, t);
    }

    // A2: the floor under a grounded attacker is destroyed during S1's startup.
    [Fact]
    public void Probe_FloorRemovedMidSlash()
    {
        var s = new SweepScenario
        {
            A = Clicks(AtB, 5), B = Idle(AtA), Frames = 60,
            BeforeStep = (sim, f, mirrored) =>
            {
                if (f != 7) return;
                // Cells under A (canonical x in [-33, 0)): columns -3..-1, both floor rows.
                for (int gx = -3; gx <= -1; gx++)
                for (int gy = SweepCombatSpecHarness.AirRows; gy < SweepCombatSpecHarness.AirRows + 2; gy++)
                    sim.Chunks.BreakCell(mirrored ? -gx - 1 : gx, gy);
            },
        };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 25));
        Report("floor gone @7", t);
        Invariants(s, t);
    }

    // A3: the two players overlap exactly (same spawn x).
    [Fact]
    public void Probe_ExactOverlap_Slash()
    {
        var s = new SweepScenario { AX = 0f, BX = 0f, A = Clicks(new Vector2(30f, Y), 5), B = Idle(new Vector2(-30f, Y)), Frames = 50 };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 20));
        Report("overlap", t);
        // Mirroring is not meaningful for an exact overlap (no left/right); slot swap is.
        Invariants(s, t);
    }

    // A5: back to back, A clicks with the cursor BEHIND (at B). Is A turned, or clamped?
    [Fact]
    public void Probe_BackToBack_ClickBehind()
    {
        // Face away: A walks LEFT a few frames first, B walks RIGHT; then A clicks at B.
        var s = new SweepScenario
        {
            A = f => new PlayerInput { Left = f < 3, LeftClick = f == 12, MouseWorldPosition = AtB },
            B = f => new PlayerInput { Right = f < 3, MouseWorldPosition = new Vector2(80f, Y) },
            Frames = 50,
        };
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 25));
        Report("back-to-back", t);
        output.WriteLine($"A facing at click {t.A[12].Facing}, after {t.A[20].Facing}; B hit: {t.B.Any(r => r.Hitstun)}");
        Invariants(s, t);
    }

    // A4: a second hit arrives while the victim is in hitstop from the first (S1 then a
    // second attacker frame... with two players the only source is the same attacker, so we
    // use a pulse, a multi-segment move, and report how many hits land).
    [Fact]
    public void Probe_PulseMultiHit_DuringHitstop()
    {
        var s = new SweepScenario { A = SweepCombatSpecFrameDataTests.Circle(AtA, 5), B = Idle(AtA), Frames = 90 };
        var t = SweepRun.Run(s);
        int drops = Enumerable.Range(1, t.Count - 1).Count(f => t.B[f].Health < t.B[f - 1].Health - 1e-5f);
        Report("pulse", t);
        output.WriteLine($"pulse: B took {drops} HP drops");
        Invariants(s, t);
    }

    // Wall and ceiling: the slash string pinned into a wall, and an exchange under a 1-tile
    // gap ceiling. Asserts the invariants only.
    [Theory]
    [InlineData("wall")]
    [InlineData("ceiling")]
    public void Probe_TerrainPinned_Exchanges(string where)
    {
        var s = new SweepScenario { Frames = 80 };
        if (where == "wall")
        {
            // B right against a wall at x >= 33 (columns 3..5 solid on the air rows).
            s.Terrain = () => SweepCombatSpecHarness.Arena(wallFromTile: 3, wallToTile: 5);
            s.A = Clicks(AtB, 5, 14, 24);
            s.B = Clicks(AtA, 40);
        }
        else
        {
            s.Terrain = () => SweepCombatSpecHarness.Arena(ceilingRow: SweepCombatSpecHarness.AirRows - 4);
            s.A = StabAtB();
            s.B = Clicks(AtA, 30);
        }
        var t = SweepRun.Run(s);
        output.WriteLine(t.Dump(0, 60));
        Report(where, t);
        Invariants(s, t);
    }

    private static RoleScript StabAtB() => Stab(new Vector2(-10f, Y), new Vector2(50f, Y), 5);
}
