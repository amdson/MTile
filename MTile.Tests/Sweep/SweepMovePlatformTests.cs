using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Moving platforms (MovingRectangle providers + tickers, the stage API) beside walls,
// ledges and ceilings. Universal checks only: NaN, sustained burial in tiles, teleports,
// mirror symmetry (the platform's path is mirrored too, x -> -x).
public class SweepMovePlatformTests(ITestOutputHelper output)
{
    // Platform motion: centre (x(t), y(t)) in AUTHORED world coordinates.
    internal delegate Vector2 PlatPath(float t);

    internal static SweepMoveRig Make(string piece, PlatPath path, float w, float h, bool mirror)
    {
        return SweepMoveRig.Make(piece, mirror: mirror, populate: sim =>
        {
            Vector2 W(Vector2 a) => new(mirror ? -a.X : a.X, a.Y);
            var rect = new MovingRectangle(W(path(0f)), w, h);
            sim.AddPlatform(rect, Color.SteelBlue);
            sim.AddTicker(t => rect.SetPosition(W(path(t)), Simulation.FixedDt));
        });
    }

    public static IEnumerable<object[]> Cases() => new[]
    {
        // name, piece, platform path, w, h, script
        new object[] { "shuttle-neutral", "shuttle", "shuttle", 44f, 11f, "idle" },
        new object[] { "shuttle-into-wall", "shuttle_wall", "shuttle", 44f, 11f, "idle" },
        new object[] { "shuttle-into-wall-walk", "shuttle_wall", "shuttle", 44f, 11f, "right" },
        new object[] { "lift-into-ceiling", "lift_ceiling", "lift", 44f, 11f, "idle" },
        new object[] { "lift-past-ledge-right", "lift_ledge", "lift", 33f, 11f, "right" },
        new object[] { "lift-past-ledge-rightup", "lift_ledge", "lift", 33f, 11f, "right_up" },
        new object[] { "lift-past-ledge-jumpspam", "lift_ledge", "lift", 33f, 11f, "right_jumpspam" },
        new object[] { "lift-open", "shuttle", "lift", 44f, 11f, "idle" },
        new object[] { "lift-open-slow", "shuttle", "liftslow", 44f, 11f, "idle" },
        new object[] { "lift-open-walk", "shuttle", "liftslow", 44f, 11f, "right_then_left" },
        new object[] { "sink-open", "shuttle", "sink", 44f, 11f, "idle" },
        new object[] { "shuttle-crouch", "shuttle", "shuttle", 44f, 11f, "down" },
        new object[] { "shuttle-jumpspam", "shuttle", "shuttle", 44f, 11f, "right_jumpspam" },
    };

    internal static readonly Dictionary<string, string> Pieces = new()
    {
        ["shuttle"] = @"
            ....................
            .........p..........
            ....................
            ....................
            ....................
            ....................
            XXXXXXXXXXXXXXXXXXXX",
        ["shuttle_wall"] = @"
            ................XXXX
            .........p......XXXX
            ................XXXX
            ................XXXX
            ................XXXX
            ................XXXX
            XXXXXXXXXXXXXXXXXXXX",
        ["lift_ceiling"] = @"
            XXXXXXXXXXXXXXXXXXXX
            ....................
            ....................
            ....................
            .........p..........
            ....................
            ....................
            ....................
            XXXXXXXXXXXXXXXXXXXX",
        ["lift_ledge"] = @"
            ....................
            ....................
            ............XXXXXXXX
            ............XXXXXXXX
            .........p..XXXXXXXX
            ............XXXXXXXX
            ............XXXXXXXX
            ............XXXXXXXX
            XXXXXXXXXXXXXXXXXXXX",
    };

    internal static PlatPath Path(string kind, string piece)
    {
        float ts = SweepMoveRig.Ts;
        // body spawn cell centre for 'p' (row index of 'p' in the piece + Top offset)
        var rows = SweepMoveRig.Parse(Pieces[piece]);
        int pr = Array.FindIndex(rows, r => r.Contains('p')), pc = rows[pr].IndexOf('p');
        float cx = (pc + 0.5f) * ts, under = (pr + 1) * ts + 8f;   // a little below the body
        return kind switch
        {
            "shuttle" => t => new Vector2(cx + 50f * MathF.Sin(t * MathHelper.TwoPi / 3f), under),
            "lift" => t => new Vector2(cx, under - 25f * t),   // rises steadily at 25 px/s
            "liftslow" => t => new Vector2(cx, under - 8f * t),
            "still" => t => new Vector2(cx, under),
            "sink" => t => new Vector2(cx, under + 15f * t),
            _ => throw new ArgumentException(kind),
        };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Platform(string name, string piece, string kind, float w, float h, string script)
    {
        var path = Path(kind, piece);
        var s = SweepMoveScripts.All[script];
        var a = Make(Pieces[piece], path, w, h, false); a.Run(s, 360);
        var m = Make(Pieces[piece], path, w, h, true); m.Run(s, 360);
        output.WriteLine(name + ": " + SweepMoveRig.Runs(a.Trace));
        output.WriteLine(a.Ascii());
        var va = SweepMoveRig.Check(a.Trace);
        foreach (var v in va.Take(6)) output.WriteLine("VIOLATION " + v);
        int d = SweepMoveRig.FirstDivergence(a.Trace, m.Trace, 0.001f);
        output.WriteLine($"mirror first divergence: {d}");
        if (d >= 0)
        {
            output.WriteLine("M " + SweepMoveRig.Runs(m.Trace));
            for (int i = Math.Max(0, d - 2); i < Math.Min(a.Trace.Count, d + 6); i++) output.WriteLine($"A {a.Trace[i]}\nM {m.Trace[i]}");
        }
        output.WriteLine(SweepMoveRig.Dump(a.Trace, 0, 360));
        Assert.Empty(va.Where(v => v.Kind is "nan" or "burial"));
    }

    // MV-4. A player resting on a platform (a ChunkMap provider shape) never reaches
    // StandingState: Standing requires the Legs probe, which reads EnvironmentContext.Floor
    // = AmbientCorrector.FloorEnvelope, and that envelope scans tiles and growing sprouts
    // only (AmbientCorrector.cs:103-150). GroundChecker - TryGetGround, the jump's ground
    // source - does include provider shapes (Character/MAP.md "Sensing"). So the two
    // floor probes disagree about the platform and the player rides it in FallingState.
    [Theory]
    [InlineData("still")]
    [InlineData("liftslow")]
    [InlineData("sink")]
    public void PlayerRestingOnPlatform_IsStanding(string kind)
    {
        var path = Path(kind, "shuttle");
        var rig = Make(Pieces["shuttle"], path, 44f, 11f, false);
        rig.Run((f, _) => new PlayerInput(), 120);
        output.WriteLine(rig.Ascii());
        output.WriteLine(SweepMoveRig.Runs(rig.Trace));
        output.WriteLine(SweepMoveRig.Dump(rig.Trace, 0, 12));
        output.WriteLine(SweepMoveRig.Dump(rig.Trace, 100, 120));
        var plat = rig.Sim.Platforms[0].Rect;
        var last = rig.Trace[^1];
        output.WriteLine($"platform top {plat.Top:F2}, body y {last.Pos.Y:F2} (bottom {rig.P.Body.Bounds.Bottom:F2}), body vy {last.Vel.Y:F2}, platform vy {plat.Velocity.Y:F2}");
        Assert.True(rig.P.Body.Bounds.Bottom >= plat.Top - 25f && rig.P.Body.Bounds.Bottom <= plat.Top + 1f, "setup: the body should be on the platform");
        Assert.Equal(nameof(StandingState), last.State);
    }

    // Companion: jumping off a resting-on-platform body (Space tap). Prints what happens.
    [Fact]
    public void Probe_JumpOffStillPlatform()
    {
        var rig = Make(Pieces["shuttle"], Path("still", "shuttle"), 44f, 11f, false);
        rig.Run((f, _) => new PlayerInput { Space = f is >= 30 and < 40 }, 80);
        output.WriteLine(SweepMoveRig.Runs(rig.Trace));
        output.WriteLine(SweepMoveRig.Dump(rig.Trace, 25, 50));
    }
}
