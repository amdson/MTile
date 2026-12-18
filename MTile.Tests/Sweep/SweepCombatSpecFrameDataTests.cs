using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepInputs;

namespace MTile.Tests.Sweep;

// Section B of Plans/sweep/COMBAT_REQUIREMENTS.md: frame data, measured on WHIFFS (B is far
// away, so there is no hitstop) and compared against FrameData read at test time.
public class SweepCombatSpecFrameDataTests(ITestOutputHelper output)
{
    internal static float FD(string action, string field)
    {
        var t = typeof(FrameData).GetNestedType(action) ?? throw new ArgumentException(action);
        var f = t.GetField(field) ?? throw new ArgumentException($"{action}.{field}");
        return (float)f.GetValue(null);
    }
    // FrameData authors seconds = frames / 60; some are decimal frames that "still land on the
    // same frame" (FrameData header). The sim compares a time accumulator, so a decimal
    // value lands on the next whole frame.
    internal static int Frames(string action, string field) => (int)MathF.Ceiling(FD(action, field) * 60f - 1e-3f);

    public record Activation(string Action, int Entry, int Exit, List<int> HitboxFrames)
    {
        public int Length => Exit - Entry;
    }

    internal static List<Activation> Activations(List<RoleFrame> list)
    {
        var res = new List<Activation>();
        for (int f = 0; f < list.Count; f++)
        {
            if (f > 0 && list[f].Action == list[f - 1].Action) continue;
            int e = f; int x = f;
            while (x < list.Count && list[x].Action == list[e].Action) x++;
            var hb = new List<int>();
            for (int i = e; i < x; i++) if (list[i].Hitboxes.Count > 0) hb.Add(i - e);
            res.Add(new Activation(list[e].Action, e, x, hb));
        }
        return res;
    }

    private static readonly Vector2 Right = new(60f, Y);

    // Whiff scenarios. A at -15 facing right; B parked far away at +300.
    public static IEnumerable<object[]> Moves() => new[]
    {
        new object[] { "GroundSlash1" },
        new object[] { "GroundSlash2" },
        new object[] { "GroundSlash3" },
        new object[] { "StabAction" },
        new object[] { "CrouchSlash" },
        new object[] { "AirSlash1" },
        new object[] { "AirSlash2" },
        new object[] { "DashSlash" },
        new object[] { "AirWhipKick" },
        new object[] { "AirHammerAction" },
        new object[] { "PulseAction" },
    };

    // Pulse: hold LMB and sweep the cursor >= 270 deg around the press point at radius >= 16 px
    // (AGENTS gesture sheet). 24 frames for a full circle of radius 30 about the body.
    internal static RoleScript Circle(Vector2 centre, int at)
        => f =>
        {
            if (f < at) return new PlayerInput { MouseWorldPosition = centre + new Vector2(30f, 0f) };
            int k = f - at;
            if (k > 26) return new PlayerInput { MouseWorldPosition = centre + new Vector2(30f, 0f) };
            float ang = MathF.Min(k, 24) / 24f * MathF.Tau;
            return new PlayerInput { LeftClick = k <= 25, MouseWorldPosition = centre + 30f * new Vector2(MathF.Cos(ang), MathF.Sin(ang)) };
        };

    internal static SweepScenario Whiff(string move)
    {
        var s = new SweepScenario { BX = 300f, Frames = 90, B = Idle(new Vector2(0f, Y)) };
        s.A = move switch
        {
            "GroundSlash1" => Clicks(Right, 5),
            // S2 / S3: chain clicks, each buffered inside the previous slash.
            "GroundSlash2" => Clicks(Right, 5, 14),
            "GroundSlash3" => Clicks(Right, 5, 14, 24),
            "StabAction"   => Stab(new Vector2(-10f, Y), new Vector2(50f, Y), 5),
            // Crouch (Down held), then click while crouched.
            "CrouchSlash"  => f => new PlayerInput { Down = f >= 2 && f < 12, LeftClick = f == 10, MouseWorldPosition = Right },
            // Jump, then click on the way up.
            "AirSlash1"    => f => new PlayerInput { Space = f >= 2 && f < 6, LeftClick = f == 10, MouseWorldPosition = Right + new Vector2(0, -30f) },
            "AirSlash2"    => f => new PlayerInput { Space = f >= 2 && f < 6, LeftClick = f == 10 || f == 19, MouseWorldPosition = Right + new Vector2(0, -30f) },
            // Space + Shift on the same frame dashes toward the cursor; a click during it.
            "DashSlash"    => f => new PlayerInput { Space = f == 5, Shift = f == 5, LeftClick = f == 8, MouseWorldPosition = Right },
            // Air swipes: jump, then a stab gesture backward (kick) or downward (hammer).
            "AirWhipKick"  => AirSwipe(new Vector2(-60f, 0f)),
            "AirHammerAction" => AirSwipe(new Vector2(0f, 60f)),
            "PulseAction"  => Circle(new Vector2(-15f, Y), 5),
            _ => throw new ArgumentException(move),
        };
        return s;
    }

    // Jump at frame 2, then a stab-shaped hold+swipe whose direction is `swipe` relative to the body.
    private static RoleScript AirSwipe(Vector2 swipe)
        => f =>
        {
            var basePos = new Vector2(-15f, Y - 40f);
            var i = new PlayerInput { Space = f >= 2 && f < 8, MouseWorldPosition = basePos + new Vector2(30f, 0f) };
            if (f >= 6 && f <= 22) { i.LeftClick = true; i.MouseWorldPosition = basePos + (f == 6 ? new Vector2(0f, 0f) : swipe); }
            if (f > 22) i.MouseWorldPosition = basePos + swipe;
            return i;
        };

    // R9 + R10: hitbox window and action length match FrameData.
    [Theory]
    [MemberData(nameof(Moves))]
    public void FrameData_HitboxWindow_And_Length_MatchFrameData(string move)
    {
        var s = Whiff(move);
        var t = SweepRun.Run(s);
        var acts = Activations(t.A);
        foreach (var a in acts) output.WriteLine($"{a.Action} entry {a.Entry} len {a.Length} hb [{string.Join(",", a.HitboxFrames)}]");
        var act = acts.FirstOrDefault(a => a.Action == move);
        Assert.NotNull(act);

        int startup = Frames(move, "Startup"), active = Frames(move, "Active"), total = Frames(move, "Total");
        output.WriteLine($"FrameData {move}: startup {startup} active {active} total {total}");
        // "Startup: first frame the hitbox exists" (1-based: the entry frame is frame 1).
        Assert.True(act.HitboxFrames.Count > 0, "no hitbox published");
        Assert.Equal(startup, act.HitboxFrames[0] + 1);
        Assert.Equal(active, act.HitboxFrames.Count);
        Assert.Equal(Enumerable.Range(act.HitboxFrames[0], active), act.HitboxFrames);
        // A combo step is allowed to cut its predecessor short; only the LAST move in the
        // chain runs to its natural end.
        Assert.Equal(total, act.Length);

        SweepChecks.Standard(s, t, output);
    }

    // R11: after the move's natural end, no opener fires until EndLag has run out.
    [Fact]
    public void FrameData_EndLag_BlocksOpenerUntilItRunsOut()
    {
        // Click S1, then mash Click every frame after it ends... but a click during the combo
        // gap chains S2 (by design). Use a crouch slash: one-and-done, no chain. Instead keep
        // it simple: S1 then a STAB gesture pressed right after S1 ends; the stab may not
        // enter before S1's EndLag has elapsed.
        int s1Total = Frames("GroundSlash1", "Total"), endLag = Frames("GroundSlash1", "EndLag");
        var s = new SweepScenario { BX = 300f, Frames = 90, B = Idle(new Vector2(0f, Y)) };
        var stab = Stab(new Vector2(-10f, Y), new Vector2(50f, Y), 8);   // releases at 8+17 = 25
        s.A = f => f == 5 ? new PlayerInput { LeftClick = true, MouseWorldPosition = Right } : stab(f);
        var t = SweepRun.Run(s);
        var acts = Activations(t.A);
        foreach (var a in acts) output.WriteLine($"{a.Action} entry {a.Entry} len {a.Length}");
        var s1 = acts.First(a => a.Action == "GroundSlash1");
        var st = acts.FirstOrDefault(a => a.Action == "StabAction");
        Assert.NotNull(st);
        Assert.True(st.Entry >= s1.Exit + endLag,
            $"stab entered at {st.Entry}, S1 ended at {s1.Exit}, EndLag {endLag} => earliest {s1.Exit + endLag}");
    }

    // R12: end-lag never slows movement. Walking speed during RecoveryAction equals the
    // walking speed reached without having attacked.
    [Fact]
    public void EndLag_DoesNotSlowWalking()
    {
        var walkOnly = new SweepScenario { BX = 300f, Frames = 60, A = f => new PlayerInput { Right = f >= 20, MouseWorldPosition = Right } };
        var walkAfterSlash = new SweepScenario
        {
            BX = 300f, Frames = 60,
            A = f => new PlayerInput { Right = f >= 20, LeftClick = f == 5, MouseWorldPosition = Right },
        };
        var a = SweepRun.Run(walkOnly);
        var b = SweepRun.Run(walkAfterSlash);
        var recov = Activations(b.A).FirstOrDefault(x => x.Action == "RecoveryAction" && x.Entry < 40);
        Assert.NotNull(recov);
        output.WriteLine($"recovery {recov.Entry}..{recov.Exit}");
        for (int f = Math.Max(20, recov.Entry); f < recov.Exit; f++)
        {
            output.WriteLine($"{f}: walk {a.A[f].VX:F2}  after-slash {b.A[f].VX:F2}  {b.A[f].Action}");
            Assert.True(b.A[f].VX >= a.A[f].VX - 0.5f,
                $"frame {f}: speed during recovery {b.A[f].VX:F2} < plain walk {a.A[f].VX:F2}");
        }
    }
}
