using System;
using System.Collections.Generic;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// CC-1 (Plans/sweep/COMBAT_CODE_FINDINGS.md). FrameData's header defines Active as "how
// long the hitbox stays out" and Startup as "first frame the hitbox exists". Every
// action tests its window as `TimeInState >= start && TimeInState <= start + active` on
// an ACCUMULATED float clock, so whether the frame at exactly start+active is included
// is decided by float rounding: some moves publish Active frames, others Active + 1.
// Expected values are read from FrameData at test time, never pinned here.
public class SweepCombatFrameWindowTests(ITestOutputHelper output)
{
    private static int Frames(float seconds) => (int)MathF.Round(seconds * 60f);

    public static IEnumerable<object[]> Cases() => new[]
    {
        new object[] { "click",  nameof(GroundSlash1),   Frames(FrameData.GroundSlash1.Startup),   Frames(FrameData.GroundSlash1.Active) },
        new object[] { "crouch", nameof(CrouchSlash),    Frames(FrameData.CrouchSlash.Startup),    Frames(FrameData.CrouchSlash.Active) },
        new object[] { "hop",    nameof(AirSlash1),      Frames(FrameData.AirSlash1.Startup),      Frames(FrameData.AirSlash1.Active) },
        new object[] { "kick",   nameof(AirWhipKick),    Frames(FrameData.AirWhipKick.Startup),    Frames(FrameData.AirWhipKick.Active) },
        // Controls that currently match FrameData (same comparison, float noise lands the other way).
        new object[] { "hammer", nameof(AirHammerAction), Frames(FrameData.AirHammerAction.Startup), Frames(FrameData.AirHammerAction.Active) },
        new object[] { "pulse",  nameof(PulseAction),    Frames(FrameData.PulseAction.Startup),    Frames(FrameData.PulseAction.Active) },
        new object[] { "stab",   nameof(StabAction),     (int)MathF.Ceiling(FrameData.StabAction.Startup * 60f), Frames(FrameData.StabAction.Active) },
    };

    // Action-relative frames (the Enter frame is 1) on which `action` had a body-reaching
    // hitbox of its own HitId published. Opponent far away: a whiff, so no hitstop.
    internal static List<int> HitboxFrames(string gesture, string action)
    {
        var rig = SweepCombatRig.Make(300f);
        var g = SweepCombatSymmetryTests.Gestures[gesture];
        var frames = new List<int>();
        int enter = -1;
        for (int f = 0; f < 90; f++)
        {
            rig.Step(g(f, rig.P0.Body.Position, rig.P1.Body.Position), SweepCombatRig.Idle(rig.P0.Body.Position));
            if (rig.P0.CurrentActionName != action) { if (enter >= 0) break; continue; }
            if (enter < 0) enter = f;
            int id = rig.P0.CurrentActionVars.HitId;
            foreach (var h in rig.Sim.Hitboxes.All)
                if (h.HitId == id && h.Targets != HitTargets.TilesOnly) { frames.Add(f - enter + 1); break; }
        }
        return frames;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void HitboxIsOutForExactlyFrameDataActiveFrames(string gesture, string action, int startup, int active)
    {
        var frames = HitboxFrames(gesture, action);
        output.WriteLine($"{action}: hitbox on action-frames [{string.Join(",", frames)}]; FrameData startup {startup}, active {active}");
        Assert.NotEmpty(frames);
        Assert.Equal(startup, frames[0]);
        Assert.Equal(active, frames.Count);
    }

    // The ground string's S2 and S3 come from the same base class (SlashLikeAction).
    [Theory]
    [InlineData(nameof(GroundSlash2))]
    [InlineData(nameof(GroundSlash3))]
    public void ComboStepHitboxIsOutForExactlyFrameDataActiveFrames(string action)
    {
        int active = action == nameof(GroundSlash2) ? Frames(FrameData.GroundSlash2.Active) : Frames(FrameData.GroundSlash3.Active);
        var frames = HitboxFrames("click3", action);
        output.WriteLine($"{action}: hitbox on action-frames [{string.Join(",", frames)}]; FrameData active {active}");
        Assert.NotEmpty(frames);
        Assert.Equal(active, frames.Count);
    }
}
