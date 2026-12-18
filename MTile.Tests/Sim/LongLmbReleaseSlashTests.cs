using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// End-to-end simulation tests for long LMB press → release fallback to Slash
// (when no higher-priority / competing move claims the hold or release), plus
// regression guards verifying Stab, Pulse/Circle, Burst, Grab, BlockGrab, Guard,
// TNT, and DashSlash never trigger a spurious slash on release.
public class LongLmbReleaseSlashTests(ITestOutputHelper output)
{
    private const float Dt = Simulation.FixedDt;
    private static readonly int LongHoldFrames = SimFrames.FromSeconds(InputParser.ClickMaxHoldSeconds, Dt) + 12;

    private static ChunkMap FlatGround(int width = 36, int airRows = 12, int solidRows = 6)
    {
        var rows = new List<string>(airRows + solidRows);
        for (int y = 0; y < airRows; y++) rows.Add(new string('O', width));
        for (int y = 0; y < solidRows; y++) rows.Add(new string('X', width));
        return SimTerrain.FromAscii(string.Join("\n", rows), originTileX: 0, originTileY: 0);
    }

    private static float StandY(int airRows = 12)
        => airRows * Chunk.TileSize - PlayerCharacter.Radius - MovementConfig.Current.FoldHoverOffset;

    private static bool IsAnySlash(string actionName)
        => actionName is nameof(GroundSlash1) or nameof(GroundSlash2) or nameof(GroundSlash3)
                      or nameof(CrouchSlash)
                      or nameof(AirSlash1) or nameof(AirSlash2) or nameof(AirTurnSlash) or nameof(DownAirSlash)
                      or nameof(DashSlash) or nameof(GuardRetaliateAction) or nameof(GrabbedSlash);

    // ── 1. Long bare LMB press → stationary release triggers Slash ──────────────

    [Theory]
    [InlineData(20)]
    [InlineData(65)]
    public void LongBareHold_StationaryRelease_Grounded_TriggersGroundSlash1(int holdFrames)
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        var aim = sim.Player.Body.Position + new Vector2(60f, 0f);
        bool sawCharging = false;
        for (int f = 0; f < holdFrames; f++)
        {
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aim });
            if (sim.Player.CurrentActionName == nameof(RecoveryAction) && sim.Player.CurrentActionVars.Charging)
                sawCharging = true;
        }
        Assert.True(sawCharging, "long hold should enter RecoveryAction charge stance");

        // Release stationary: should trigger GroundSlash1 immediately (and only once).
        int slashCount = 0;
        string prevAction = sim.Player.CurrentActionName;
        for (int f = 0; f < 50; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = aim });
            var cur = sim.Player.CurrentActionName;
            if (cur == nameof(GroundSlash1) && prevAction != nameof(GroundSlash1)) slashCount++;
            prevAction = cur;
        }

        output.WriteLine($"hold={holdFrames}f -> GroundSlash1 entries={slashCount}");
        Assert.Equal(1, slashCount);
    }

    [Fact]
    public void LongBareHold_StationaryRelease_WithDown_TriggersCrouchSlash()
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        // Keep cursor at a fixed player-relative screen offset (as Game1._gestureCamera does)
        // so crouching down doesn't synthesize a fake upward swipe.
        for (int f = 0; f < LongHoldFrames; f++)
        {
            var aim = sim.Player.Body.Position + new Vector2(60f, 0f);
            sim.Step(new PlayerInput { Down = true, LeftClick = true, MouseWorldPosition = aim });
        }

        bool sawCrouchSlash = false;
        for (int f = 0; f < 30; f++)
        {
            var aim = sim.Player.Body.Position + new Vector2(60f, 0f);
            sim.Step(new PlayerInput { Down = true, MouseWorldPosition = aim });
            if (sim.Player.CurrentActionName == nameof(CrouchSlash)) sawCrouchSlash = true;
        }

        Assert.True(sawCrouchSlash, "long bare hold released stationary while holding Down should fire CrouchSlash");
    }

    [Theory]
    [InlineData( 60f,   0f, nameof(AirSlash1))]
    [InlineData(-60f,   0f, nameof(AirTurnSlash))]
    [InlineData(  0f,  90f, nameof(DownAirSlash))]
    public void LongBareHold_StationaryRelease_Airborne_TriggersMatchingAirSlash(
        float aimDx, float aimDy, string expectedSlash)
    {
        var sim = new Simulation(FlatGround(airRows: 50), new Vector2(180f, 40f));
        for (int f = 0; f < 2; f++) sim.Step(default);

        // Keep cursor at fixed player-relative offset so fall motion doesn't register as a swipe.
        for (int f = 0; f < LongHoldFrames; f++)
        {
            var aim = sim.Player.Body.Position + new Vector2(aimDx, aimDy);
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aim });
        }

        bool sawExpected = false;
        for (int f = 0; f < 25; f++)
        {
            var aim = sim.Player.Body.Position + new Vector2(aimDx, aimDy);
            sim.Step(new PlayerInput { MouseWorldPosition = aim });
            if (sim.Player.CurrentActionName == expectedSlash) sawExpected = true;
        }

        Assert.True(sawExpected, $"airborne long hold released at ({aimDx},{aimDy}) should fire {expectedSlash}");
    }

    [Fact]
    public void LongBareHold_StationaryRelease_DuringComboWindow_TriggersGroundSlash2()
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        var aim = sim.Player.Body.Position + new Vector2(60f, 0f);
        // Short click → GroundSlash1 (12f duration + 5f combo gap, Slash2Ready lasts 15f after exit).
        sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aim });
        sim.Step(new PlayerInput { MouseWorldPosition = aim });
        Assert.Equal(nameof(GroundSlash1), sim.Player.CurrentActionName);

        // Immediately press & hold LMB for 16f (> ClickMaxHoldSeconds = 12f) across S1 + combo gap,
        // then release stationary while Slash2Ready is still open.
        for (int f = 0; f < 16; f++)
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aim });

        bool sawS2 = false;
        for (int f = 0; f < 20; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = aim });
            if (sim.Player.CurrentActionName == nameof(GroundSlash2)) sawS2 = true;
        }

        Assert.True(sawS2, "long stationary hold released inside the S2 combo window should chain into GroundSlash2");
    }

    // ── 2. Competing Stab & Circle gestures win cleanly with NO trailing slash ──

    [Fact]
    public void LongBareHold_SwipeRelease_TriggersStab_AndNoTrailingSlash()
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        var startAim = sim.Player.Body.Position + new Vector2(20f, 0f);
        var endAim   = sim.Player.Body.Position + new Vector2(90f, 0f);

        sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = startAim });
        for (int f = 1; f < LongHoldFrames; f++)
        {
            var cur = Vector2.Lerp(startAim, endAim, f / (float)(LongHoldFrames - 1));
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = cur });
        }

        bool sawStab = false;
        bool sawAnySlash = false;
        for (int f = 0; f < 90; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = endAim });
            var a = sim.Player.CurrentActionName;
            if (a == nameof(StabAction)) sawStab = true;
            if (IsAnySlash(a)) sawAnySlash = true;
        }

        Assert.True(sawStab, "swiped long hold must trigger StabAction");
        Assert.False(sawAnySlash, "StabAction must neither be stolen by nor followed by a trailing slash");
    }

    [Fact]
    public void LongBareHold_DownSwipeInAir_TriggersAirHammer_NotDownAirSlash()
    {
        var sim = new Simulation(FlatGround(airRows: 55), new Vector2(180f, 40f));
        for (int f = 0; f < 2; f++) sim.Step(default);

        for (int f = 0; f < LongHoldFrames; f++)
        {
            var rel = Vector2.Lerp(new Vector2(0f, 20f), new Vector2(0f, 120f), f / (float)(LongHoldFrames - 1));
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = sim.Player.Body.Position + rel });
        }

        bool sawHammer = false;
        bool sawAnySlash = false;
        for (int f = 0; f < 80; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = sim.Player.Body.Position + new Vector2(0f, 120f) });
            var a = sim.Player.CurrentActionName;
            if (a == nameof(AirHammerAction)) sawHammer = true;
            if (IsAnySlash(a)) sawAnySlash = true;
        }

        Assert.True(sawHammer, "downward air swipe must trigger AirHammerAction");
        Assert.False(sawAnySlash, "AirHammerAction must not be stolen by or followed by DownAirSlash");
    }

    [Fact]
    public void LongBareHold_CircleRelease_TriggersPulse_AndNoTrailingSlash()
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        var body0 = sim.Player.Body.Position;
        float r = 24f;
        for (int i = 0; i <= 20; i++)
        {
            float a = i / 20f * MathF.PI * 2f;
            var offset = new Vector2(MathF.Cos(a) * r, MathF.Sin(a) * r);
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = body0 + offset });
        }

        bool sawPulse = false;
        bool sawAnySlash = false;
        for (int f = 0; f < 90; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = body0 + new Vector2(r, 0f) });
            var a = sim.Player.CurrentActionName;
            if (a == nameof(PulseAction)) sawPulse = true;
            if (IsAnySlash(a)) sawAnySlash = true;
        }

        Assert.True(sawPulse, "circular long hold must trigger PulseAction");
        Assert.False(sawAnySlash, "PulseAction must neither be stolen by nor followed by a trailing slash");
    }

    // ── 3. Held LMB actions NEVER fire a spurious slash on release ──────────────

    [Theory]
    [InlineData(2)]   // release LMB immediately during Burst startup (even while crouching!)
    [InlineData(30)]  // release LMB during Burst EndLag
    [InlineData(55)]  // release LMB well after Burst + EndLag finish
    public void BurstAction_ReleasingLmbAtAnyPoint_NeverTriggersSlash(int releaseAfterBurstFrames)
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        // Hold bare LMB > ClickMaxHoldSeconds (enter RecoveryAction charge).
        for (int f = 0; f < LongHoldFrames; f++)
        {
            var aim = sim.Player.Body.Position + new Vector2(80f, 0f);
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aim });
        }

        // Press RMB while holding LMB -> BurstAction. Hold Down too to stress CrouchSlash P52 lookahead!
        int burstFrames = 0;
        bool sawAnySlash = false;
        for (int f = 0; f < releaseAfterBurstFrames + 40; f++)
        {
            bool lmb = f < releaseAfterBurstFrames;
            bool rmb = f < 3;
            var aim = sim.Player.Body.Position + new Vector2(80f, 0f);
            sim.Step(new PlayerInput { LeftClick = lmb, RightClick = rmb, Down = true, MouseWorldPosition = aim });
            var a = sim.Player.CurrentActionName;
            if (a == nameof(BurstAction)) burstFrames++;
            if (IsAnySlash(a)) sawAnySlash = true;
        }

        output.WriteLine($"releaseAfter={releaseAfterBurstFrames}f -> burstFrames={burstFrames}, sawAnySlash={sawAnySlash}");
        Assert.True(burstFrames >= 20, $"BurstAction should run to full duration (got {burstFrames}f)");
        Assert.False(sawAnySlash, "releasing LMB after BurstAction must never trigger a slash");
    }

    [Fact]
    public void GuardRetaliate_ShiftTapOnParryRefundFrame_StillFires()
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        var aim = sim.Player.Body.Position + new Vector2(60f, 0f);
        // Raise Guard (Shift held).
        for (int f = 0; f < 3; f++)
            sim.Step(new PlayerInput { Shift = true, MouseWorldPosition = aim });
        Assert.Equal(nameof(GuardAction), sim.Player.CurrentActionName);

        // Simulate a clean parry (spends GuardActive, sets GuardBlockRefund + GuardCharged).
        var outcome = sim.Player.Combat.ResolveGuard(new Vector2(-200f, 0f), 0.5f, sim.Player.Facing, sim.Player.Frame, Dt);
        Assert.True(outcome.Absorbed);
        Assert.True(sim.Player.Combat.GuardCharged);

        // Next frame: Shift STILL held (GuardAction re-enters via refund!) AND player taps LMB.
        // ClaimBareActivePress in GuardAction.Enter must NOT swallow this Shift+LMB counter tap.
        sim.Step(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = aim });
        bool sawRetaliate = false;
        for (int f = 0; f < 10; f++)
        {
            sim.Step(new PlayerInput { Shift = true, LeftClick = false, MouseWorldPosition = aim });
            if (sim.Player.CurrentActionName == nameof(GuardRetaliateAction)) sawRetaliate = true;
        }

        Assert.True(sawRetaliate, "Shift+LMB tap on the parry-refund re-guard frame must still fire GuardRetaliateAction");
    }

    [Theory]
    [InlineData(false)]  // Shift held until release
    [InlineData(true)]   // Shift dropped halfway through grab hold
    public void GrabAction_LongHoldStationaryRelease_NeverTriggersSlash(bool dropShiftEarly)
    {
        var sim = new Simulation(FlatGround(), new Vector2(160f, StandY()));
        sim.AddSecondaryPlayer(new Vector2(184f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default, default);

        var aim = sim.Player.Body.Position + new Vector2(40f, 0f);
        bool sawGrab = false;
        for (int f = 0; f < LongHoldFrames + 15; f++)
        {
            bool shift = !dropShiftEarly || f < 10;
            sim.Step(new PlayerInput { Shift = shift, LeftClick = true, MouseWorldPosition = aim }, default);
            if (sim.Player.CurrentActionName == nameof(GrabAction)) sawGrab = true;
        }

        bool sawAnySlash = false;
        for (int f = 0; f < 50; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = aim }, default);
            if (IsAnySlash(sim.Player.CurrentActionName)) sawAnySlash = true;
        }

        Assert.True(sawGrab, "Shift+LMB should enter GrabAction");
        Assert.False(sawAnySlash, "releasing a long GrabAction hold must never trigger a slash");
    }

    [Fact]
    public void BlockGrabAction_LongHoldStationaryRelease_NeverTriggersSlash()
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        // Aim squarely on the solid floor tile right under/in front of the player (within GrabReach).
        var onFloor = new Vector2(sim.Player.Body.Position.X + 16f, 12.5f * Chunk.TileSize);
        bool sawBlockGrab = false;
        for (int f = 0; f < LongHoldFrames + 10; f++)
        {
            // Drop Shift halfway through while keeping LMB held (realistic throw/release ordering).
            bool shift = f < 8;
            sim.Step(new PlayerInput { Shift = shift, LeftClick = true, MouseWorldPosition = onFloor });
            if (sim.Player.CurrentActionName == nameof(BlockGrabAction)) sawBlockGrab = true;
        }

        bool sawAnySlash = false;
        for (int f = 0; f < 40; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = onFloor });
            if (IsAnySlash(sim.Player.CurrentActionName)) sawAnySlash = true;
        }

        Assert.True(sawBlockGrab, "Shift+LMB on solid terrain should enter BlockGrabAction");
        Assert.False(sawAnySlash, "releasing a long BlockGrabAction hold must never trigger a slash");
    }

    [Theory]
    [InlineData(true)]   // Shift pressed on the exact same frame LMB is released
    [InlineData(false)]  // Shift pressed while LMB is still held, then LMB released later
    public void GuardAction_CancellingLongCharge_NeverTriggersSlashOrAutoRetaliate(bool sameFrameRelease)
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        // Hold bare LMB + Down (with stationary player-relative cursor so crouching doesn't
        // synthesize a swipe) to stress CrouchSlash (P52) vs GuardAction (P40)!
        for (int f = 0; f < LongHoldFrames; f++)
        {
            var aim = sim.Player.Body.Position + new Vector2(60f, 0f);
            sim.Step(new PlayerInput { Down = true, LeftClick = true, MouseWorldPosition = aim });
        }

        bool sawGuard = false;
        bool sawAnySlash = false;

        if (!sameFrameRelease)
        {
            // Press Shift while LMB is still down for 4 frames, then drop LMB while still guarding.
            for (int f = 0; f < 4; f++)
            {
                var aim = sim.Player.Body.Position + new Vector2(60f, 0f);
                sim.Step(new PlayerInput { Down = true, Shift = true, LeftClick = true, MouseWorldPosition = aim });
                if (sim.Player.CurrentActionName == nameof(GuardAction)) sawGuard = true;
                if (IsAnySlash(sim.Player.CurrentActionName)) sawAnySlash = true;
            }
        }

        // Release LMB under Shift, simulate a parry arming GuardCharged mid-guard, then drop Shift.
        for (int f = 0; f < 12; f++)
        {
            var aim = sim.Player.Body.Position + new Vector2(60f, 0f);
            sim.Step(new PlayerInput { Down = true, Shift = true, LeftClick = false, MouseWorldPosition = aim });
            if (sim.Player.CurrentActionName == nameof(GuardAction)) sawGuard = true;
            if (IsAnySlash(sim.Player.CurrentActionName)) sawAnySlash = true;
            if (f == 3)
            {
                // Arm GuardCharged (as if a parry landed): a stale charge-cancel must NOT auto-retaliate.
                sim.Player.Combat.GuardCharged = true;
                sim.Player.Combat.GuardChargedExpireFrame = sim.Player.Frame + 30;
            }
        }

        // Release Shift too — no buffered slash should fire on dropping Guard.
        for (int f = 0; f < 25; f++)
        {
            var aim = sim.Player.Body.Position + new Vector2(60f, 0f);
            sim.Step(new PlayerInput { MouseWorldPosition = aim });
            if (IsAnySlash(sim.Player.CurrentActionName)) sawAnySlash = true;
        }

        Assert.True(sawGuard, "Shift cancel out of a bare LMB charge must enter GuardAction");
        Assert.False(sawAnySlash, "cancelling a long LMB hold into Guard must never fire a slash or auto-retaliate");
    }

    [Fact]
    public void TntSummonAction_AutoReleaseWhileLmbHeld_LaterLmbReleaseNeverTriggersSlash()
    {
        var sim = new Simulation(FlatGround(), new Vector2(180f, StandY()));
        for (int f = 0; f < 10; f++) sim.Step(default);

        var aimAir = sim.Player.Body.Position + new Vector2(90f, -30f);
        for (int f = 0; f < 3; f++)
            sim.Step(new PlayerInput { RightClick = true, MouseWorldPosition = aimAir });

        bool sawTnt = false;
        // Hold LMB past MaxCharge (60f) + Release (10f) + EndLag (8f) = 85f, then finally lift LMB.
        for (int f = 0; f < 85; f++)
        {
            sim.Step(new PlayerInput { RightClick = true, LeftClick = true, MouseWorldPosition = aimAir });
            if (sim.Player.CurrentActionName == nameof(TntSummonAction)) sawTnt = true;
        }

        bool sawAnySlash = false;
        for (int f = 0; f < 25; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = aimAir });
            if (IsAnySlash(sim.Player.CurrentActionName)) sawAnySlash = true;
        }

        Assert.True(sawTnt, "RMB -> LMB in open air should enter TntSummonAction");
        Assert.False(sawAnySlash, "lifting LMB after TNT auto-release finished must never fire a phantom slash");
    }

    [Fact]
    public void DashSlash_HoldingLmbPastRecovery_ReleaseNeverTriggersSecondSlash()
    {
        var sim = new Simulation(FlatGround(airRows: 55), new Vector2(180f, 40f));
        var aim = new Vector2(400f, 40f);
        for (int f = 0; f < 3; f++) sim.Step(new PlayerInput { MouseWorldPosition = aim });

        // Shift+Space air dash.
        sim.Step(new PlayerInput { Shift = true, Space = true, MouseWorldPosition = aim });
        sim.Step(new PlayerInput { MouseWorldPosition = aim });
        Assert.Equal(nameof(DashState), sim.Player.CurrentStateName);

        // Press LMB during DashState -> DashSlash fires immediately; keep holding LMB past Total+EndLag (35f).
        bool sawDashSlash = false;
        int otherSlashes = 0;
        for (int f = 0; f < 45; f++)
        {
            sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aim });
            var a = sim.Player.CurrentActionName;
            if (a == nameof(DashSlash)) sawDashSlash = true;
            else if (IsAnySlash(a)) otherSlashes++;
        }

        // Release LMB after holding it past DashSlash recovery: must not trigger another slash.
        for (int f = 0; f < 25; f++)
        {
            sim.Step(new PlayerInput { MouseWorldPosition = aim });
            if (IsAnySlash(sim.Player.CurrentActionName)) otherSlashes++;
        }

        Assert.True(sawDashSlash, "LMB press during DashState must fire DashSlash");
        Assert.Equal(0, otherSlashes);
    }

    [Fact]
    public void RollbackSnapshot_MidLongHoldAndClaimedBurst_MatchesUninterruptedSim()
    {
        var terrain = FlatGround();
        var start   = new Vector2(180f, StandY());

        List<string> Run(bool triggerBurst, bool doRollback)
        {
            var sim = new Simulation(terrain, start);
            for (int f = 0; f < 10; f++) sim.Step(default);
            var aim = sim.Player.Body.Position + new Vector2(60f, 0f);

            SimSnapshot? saved = null;
            var actions = new List<string>();
            int total = LongHoldFrames + 45;
            for (int f = 0; f < total; f++)
            {
                if (doRollback && f == 12)
                    saved = sim.Snapshot();
                if (doRollback && f == 20 && saved != null)
                {
                    sim.Restore(saved);
                    actions.RemoveRange(12, actions.Count - 12);
                    for (int r = 12; r < 20; r++)
                    {
                        bool lmbR = r < LongHoldFrames;
                        bool rmbR = triggerBurst && r == 10;
                        sim.Step(new PlayerInput { LeftClick = lmbR, RightClick = rmbR, MouseWorldPosition = aim });
                        actions.Add(sim.Player.CurrentActionName);
                    }
                }

                bool lmb = f < LongHoldFrames;
                bool rmb = triggerBurst && f == 10;
                sim.Step(new PlayerInput { LeftClick = lmb, RightClick = rmb, MouseWorldPosition = aim });
                actions.Add(sim.Player.CurrentActionName);
            }
            return actions;
        }

        var slashDirect   = Run(triggerBurst: false, doRollback: false);
        var slashRollback = Run(triggerBurst: false, doRollback: true);
        Assert.Equal(slashDirect, slashRollback);
        Assert.Contains(nameof(GroundSlash1), slashRollback);

        var burstDirect   = Run(triggerBurst: true, doRollback: false);
        var burstRollback = Run(triggerBurst: true, doRollback: true);
        Assert.Equal(burstDirect, burstRollback);
        Assert.Contains(nameof(BurstAction), burstRollback);
        Assert.DoesNotContain(burstRollback, IsAnySlash);
    }
}
