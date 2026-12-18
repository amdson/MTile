using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Invariant (passes today): swapping which player index plays which gesture, mirrored
// about the arena centre, yields the mirrored trajectory frame for frame - no P0/P1
// asymmetry in hit order, clank, guard, grab or trade resolution for these pairs.
public class SweepCombatSymmetryTests(ITestOutputHelper output)
{
    // A gesture authored for a right-facing player whose opponent is at +x.
    // (frame, self, opp) -> input in world coordinates (un-mirrored).
    public delegate PlayerInput Gesture(int f, Vector2 self, Vector2 opp);

    public static readonly Dictionary<string, Gesture> Gestures = new()
    {
        ["idle"]   = (f, s, o) => new PlayerInput { MouseWorldPosition = o },
        ["click"]  = (f, s, o) => new PlayerInput { LeftClick = f == 2, MouseWorldPosition = o },
        ["click3"] = (f, s, o) => new PlayerInput { LeftClick = f == 2 || f == 14 || f == 30, MouseWorldPosition = o },
        ["stab"]   = (f, s, o) =>
        {
            var press = s + new Vector2(10f, 0f);
            var rel   = s + new Vector2(70f, 0f);
            return f < 2 ? new PlayerInput { MouseWorldPosition = press }
                 : f < 3 ? new PlayerInput { LeftClick = true, MouseWorldPosition = press }
                 : f < 19 ? new PlayerInput { LeftClick = true, MouseWorldPosition = Vector2.Lerp(press, rel, (f - 2) / 16f) }
                 : new PlayerInput { MouseWorldPosition = rel };
        },
        ["grab"]   = (f, s, o) => new PlayerInput { Shift = f >= 1 && f < 40, LeftClick = f >= 2 && f < 40, MouseWorldPosition = o },
        ["guard"]  = (f, s, o) => new PlayerInput { Shift = f >= 1, MouseWorldPosition = o },
        ["crouch"] = (f, s, o) => new PlayerInput { Down = f <= 4, LeftClick = f == 2, MouseWorldPosition = o },
        ["hop"]    = (f, s, o) => new PlayerInput { Space = f >= 1 && f < 6, LeftClick = f == 9, MouseWorldPosition = o },
        ["kick"]   = (f, s, o) => AirSwipe(f, s, new Vector2(-60f, 0f)),
        ["hammer"] = (f, s, o) => AirSwipe(f, s, new Vector2(0f, 60f)),
        ["pulse"]  = (f, s, o) =>
        {
            // press at f2, trace a 30px-radius loop over 24 frames (> click cap), release.
            if (f < 2) return new PlayerInput { MouseWorldPosition = s + new Vector2(30f, 0f) };
            int k = f - 2;
            if (k > 24) return new PlayerInput { MouseWorldPosition = s + new Vector2(30f, 0f) };
            float a = MathF.PI * 2f * k / 24f;
            return new PlayerInput { LeftClick = k < 24, MouseWorldPosition = s + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 30f };
        },
        ["walkin"] = (f, s, o) => new PlayerInput { Right = f < 20, LeftClick = f == 12, MouseWorldPosition = o },
    };

    // Jump (Space f1..6), then from f8 a 16-frame swipe by `delta`, released at f24.
    private static PlayerInput AirSwipe(int f, Vector2 s, Vector2 delta)
    {
        var i = new PlayerInput { Space = f >= 1 && f < 7, MouseWorldPosition = s + new Vector2(5f, 0f) };
        if (f >= 8 && f < 24) { i.LeftClick = true; i.MouseWorldPosition = s + new Vector2(5f, 0f) + delta * ((f - 8) / 15f); }
        if (f >= 24) i.MouseWorldPosition = s + new Vector2(5f, 0f) + delta;
        return i;
    }

    internal static List<(string p0, string p1)> Run(string g0, string g1, float gap, int frames, bool swapRoles)
    {
        var rig = SweepCombatRig.Make(gap);
        var log = new List<(string, string)>();
        for (int f = 0; f < frames; f++)
        {
            var a = Gestures[swapRoles ? g1 : g0];
            var b = Gestures[swapRoles ? g0 : g1];
            // P0 is authored directly; P1's gesture is authored in mirrored coordinates.
            var s0 = rig.P0.Body.Position; var s1 = rig.P1.Body.Position;
            var m1 = new Vector2(2f * SweepCombatRig.MidX - s1.X, s1.Y);
            var m0 = new Vector2(2f * SweepCombatRig.MidX - s0.X, s0.Y);
            var i0 = a(f, s0, s1);
            var i1 = SweepCombatRig.Mirror(b(f, m1, m0));
            rig.Step(i0, i1);
            log.Add((SweepCombatRig.Fingerprint(rig.P0, false), SweepCombatRig.Fingerprint(rig.P1, true)));
        }
        return log;
    }

    [Theory]
    [InlineData("click", "idle", 36f)]
    [InlineData("click", "click", 36f)]
    [InlineData("stab", "idle", 40f)]
    [InlineData("stab", "stab", 40f)]
    [InlineData("stab", "click", 40f)]
    [InlineData("grab", "idle", 24f)]
    [InlineData("grab", "grab", 24f)]
    [InlineData("grab", "click", 24f)]
    [InlineData("click", "guard", 36f)]
    [InlineData("stab", "guard", 40f)]
    [InlineData("click3", "idle", 36f)]
    [InlineData("click3", "click3", 36f)]
    [InlineData("crouch", "click", 40f)]
    [InlineData("hop", "click", 36f)]
    [InlineData("walkin", "click", 70f)]
    [InlineData("walkin", "walkin", 70f)]
    [InlineData("stab", "grab", 30f)]
    public void RoleSwap_IsMirrorSymmetric(string g0, string g1, float gap)
    {
        var a = Run(g0, g1, gap, 120, swapRoles: false);
        var b = Run(g0, g1, gap, 120, swapRoles: true);
        int firstDiff = -1;
        for (int f = 0; f < a.Count; f++)
        {
            // Run A's P0 played g0; run B's P1 played g0. Compare those, and the g1 sides.
            if (a[f].p0 != b[f].p1 || a[f].p1 != b[f].p0) { firstDiff = f; break; }
        }
        if (firstDiff >= 0)
        {
            for (int f = Math.Max(0, firstDiff - 2); f < Math.Min(a.Count, firstDiff + 4); f++)
            {
                output.WriteLine($"f{f} A.P0 {a[f].p0}");
                output.WriteLine($"f{f} B.P1 {b[f].p1}");
                output.WriteLine($"f{f} A.P1 {a[f].p1}");
                output.WriteLine($"f{f} B.P0 {b[f].p0}");
            }
        }
        output.WriteLine($"end A.P0 {a[^1].p0}\nend A.P1 {a[^1].p1}");
        Assert.True(firstDiff < 0, $"role-swap divergence at f{firstDiff}");
    }
}
