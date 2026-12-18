using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// CC-3 (Plans/sweep/COMBAT_CODE_FINDINGS.md), classified EMERGENT, not a confirmed bug.
// InputParser says a press's ownership is decided by how it began, and that a Shift-opened
// press belongs to the Grab/BlockGrab/Guard family; its short Click is emitted only so a
// charged parry's GuardRetaliate can read it. But no slash checks where a Click came from.
// A Shift+LMB tap made during GroundSlash1's recovery - too deep for Guard's 5f entry
// window, and refused by GrabAction because RecoveryActive - leaves a Click that
// GroundSlash2 consumes on the very next frame, with Shift still held.
//
// This test asserts the probably-intended reading (a Shift-opened tap does not start a
// slash). It is tagged so it can be filtered out if the owner decides the shared Click is
// fine for every slash.
public class SweepCombatShiftTapTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("SweepClass", "emergent")]
    public void ShiftOpenedTapInRecovery_DoesNotStartASlash()
    {
        var rig = SweepCombatRig.Make(300f);   // opponent far away: S1 whiffs, nothing else interferes
        const int TapAt = 22;                  // inside S1's end-lag, deeper than Guard's entry window
        string slashWhileShiftHeld = null;
        for (int f = 0; f < 60; f++)
        {
            var aim = rig.P0.Body.Position + new Vector2(40f, 0f);
            var i = new PlayerInput { MouseWorldPosition = aim, LeftClick = f == 2 };   // plain S1 tap
            if (f >= TapAt - 1 && f <= TapAt + 1) i.Shift = true;                          // Shift wraps the tap
            if (f == TapAt) i.LeftClick = true;
            rig.Step(i, SweepCombatRig.Idle(rig.P0.Body.Position));
            string a = rig.P0.CurrentActionName;
            output.WriteLine($"f{f} shift={i.Shift} lmb={i.LeftClick} action={a}");
            if (f > TapAt && f <= TapAt + 15 && a is nameof(GroundSlash1) or nameof(GroundSlash2) or nameof(GroundSlash3))
                slashWhileShiftHeld ??= $"f{f}: {a} (shift held: {i.Shift})";
        }
        Assert.True(slashWhileShiftHeld == null, $"a Shift-opened LMB tap started a slash: {slashWhileShiftHeld}");
    }
}
