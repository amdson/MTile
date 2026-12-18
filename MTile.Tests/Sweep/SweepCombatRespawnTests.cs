using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// CC-2 (Plans/sweep/COMBAT_CODE_FINDINGS.md). PlayerCharacter.Respawn is documented as
// "reset to a clean starting state" and already clears part of the hit state
// (HoldingBody, HeldVelocity, GuardRecoilJumpLocked), but not the killing hit's hitstun,
// hitstop or flinch: the fresh spawn arrives frozen in hitstop and then spends the rest
// of that hit's hitstun muted in a flinch RecoveryAction.
public class SweepCombatRespawnTests(ITestOutputHelper output)
{
    [Fact]
    public void RespawnAfterAKoByAHit_StartsFreeOfThatHitsDisadvantage()
    {
        var rig = SweepCombatRig.Make(36f);
        rig.P1.Health = 0.05f;   // one S1 is lethal
        var click = SweepCombatSymmetryTests.Gestures["click"];
        int respawnFrame = -1;
        for (int f = 0; f < 40 && respawnFrame < 0; f++)
        {
            float before = rig.P1.Health;
            rig.Step(click(f, rig.P0.Body.Position, rig.P1.Body.Position), SweepCombatRig.Idle(rig.P0.Body.Position));
            if (rig.P1.Health > before + 1f) respawnFrame = f;   // Respawn refilled HP this step
        }
        Assert.True(respawnFrame >= 0, "the S1 should KO P1 and respawn it");
        var c = rig.P1.Combat;
        output.WriteLine($"respawned at f{respawnFrame}: hitstun={c.HitstunActive} hitstop={c.HitstopActive} stun={c.StunActive} launched={c.Launched} action={rig.P1.CurrentActionName}");

        Assert.False(c.HitstopActive, "a fresh spawn should not be frozen in the killing hit's hitstop");
        Assert.False(c.HitstunActive, "a fresh spawn should not carry the killing hit's hitstun");

        // And on the first frame of the new life it is not flinching from the old one.
        rig.Step(SweepCombatRig.Idle(rig.P1.Body.Position), SweepCombatRig.Idle(rig.P0.Body.Position));
        output.WriteLine($"next frame: action={rig.P1.CurrentActionName}");
        Assert.NotEqual(nameof(RecoveryAction), rig.P1.CurrentActionName);
    }
}
