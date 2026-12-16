using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// Regression & verification suite for Pass 7 (§2A hand charge cue, §2B weighted standing
// charge stance & support-foot constraint, §2C standing charge -> grounded StabAction pose bridge).
// Named Anim* so it runs automatically in scripts/test-group.py animation (and Pose/Recovery).
public class AnimChargePoseAndCueTests(ITestOutputHelper output)
{
    private const float Dt    = Simulation.FixedDt;
    private const float Scale = Game1.SkeletonScale;

    // ── §2A: Old body rectangle removed; other telegraphs intact ──────────────

    [Fact]
    public void RecoveryActionTelegraph_EmitsNothing_DuringChargingAndCountdown()
    {
        var body = new PhysicsBody(Polygon.CreateRegular(PlayerCharacter.Radius, 6), new Vector2(120f, 200f));
        var recovery = new RecoveryAction();
        var t = new TelegraphList();

        float[] times = { 0f, 0.4f, 0.999f, 1.0f, 1.05f, 1.1f, 1.101f, 3.0f };
        foreach (bool grounded in new[] { true, false })
        foreach (int facing in new[] { -1, 1 })
        foreach (float time in times)
        {
            t.Clear();
            var vars = new ActionVars
            {
                Charging = true,
                IsGrounded = grounded,
                Facing = facing,
                TimeInState = time,
            };
            recovery.Telegraph(t, body, in vars);
            Assert.Equal(0, t.Count);
        }

        // Countdown (not charging) also emits nothing.
        t.Clear();
        var nonCharge = new ActionVars { Charging = false, IsGrounded = true, Facing = 1, TimeInState = 0.2f };
        recovery.Telegraph(t, body, in nonCharge);
        Assert.Equal(0, t.Count);

        // Guard telegraph remains intact.
        t.Clear();
        var guardVars = new ActionVars { Facing = 1 };
        new GuardAction().Telegraph(t, body, in guardVars);
        Assert.True(t.Count > 2, "GuardAction telegraph should remain intact.");
    }

    // ── §2A: Three-phase charge cue boundaries, steady overhold, air tint ─────

    [Fact]
    public void ChargeCue_PhaseAndGeometry_CoverBothTimingBoundaries_AndProlongedOverhold()
    {
        float ramp = RecoveryAction.ChargeRampSeconds;             // 1.0s
        float sweetEnd = ramp + RecoveryAction.SweetSpotSeconds;   // 1.1s

        // Outside charging: absent.
        var none = ChargeCueState.Evaluate(charging: false, timeInState: 1.05f, isGrounded: true);
        Assert.Equal(ChargeCuePhase.None, none.Phase);
        Assert.False(none.Visible);

        // Building: t = 0, mid, and just before 1.0s.
        var b0 = ChargeCueState.Evaluate(true, 0f, isGrounded: true);
        var bMid = ChargeCueState.Evaluate(true, 0.5f, isGrounded: true);
        var bPre = ChargeCueState.Evaluate(true, ramp - 0.001f, isGrounded: true);

        Assert.Equal(ChargeCuePhase.Building, b0.Phase);
        Assert.Equal(ChargeCuePhase.Building, bMid.Phase);
        Assert.Equal(ChargeCuePhase.Building, bPre.Phase);

        Assert.Equal(4, b0.MarkCount);
        Assert.Equal(12f, b0.MarkRadius, 3);
        Assert.Equal(8f, bMid.MarkRadius, 3);
        Assert.True(bPre.MarkRadius > 4f && bPre.MarkRadius < 4.02f, $"expected ~4 at ramp-1ms, got {bPre.MarkRadius}");
        Assert.Equal(1.8f, b0.MarkHalfLength, 3);
        Assert.Equal(0.7f, b0.MarkHalfWidth, 3);
        Assert.Equal(1.45f, b0.CenterHalfHeight, 3);
        Assert.Equal(2.7f, bPre.CenterHalfHeight, 2);
        Assert.True(bPre.MarkAngleOffset < 0.01f, "outer marks should align to cardinal axes at u -> 1");
        Assert.Equal(ChargeCueState.WarmInk, b0.InkColor);

        // Air posture: optional subtle tint on outer marks ONLY; center & perfect stay identical.
        var bMidAir = ChargeCueState.Evaluate(true, 0.5f, isGrounded: false);
        Assert.Equal(bMid.CenterColor, bMidAir.CenterColor);
        Assert.Equal(bMid.CenterHalfHeight, bMidAir.CenterHalfHeight, 4);
        Assert.NotEqual(bMid.OuterColor, bMidAir.OuterColor);

        // Perfect: exactly at 1.0s, mid-window 1.05s, and exactly at 1.1s — held completely steady.
        var pStart = ChargeCueState.Evaluate(true, ramp, isGrounded: true);
        var pMid   = ChargeCueState.Evaluate(true, ramp + 0.05f, isGrounded: true);
        var pEnd   = ChargeCueState.Evaluate(true, sweetEnd, isGrounded: true);
        var pAir   = ChargeCueState.Evaluate(true, ramp + 0.05f, isGrounded: false);

        foreach (var p in new[] { pStart, pMid, pEnd, pAir })
        {
            Assert.Equal(ChargeCuePhase.Perfect, p.Phase);
            Assert.True(p.Visible);
            Assert.Equal(0, p.MarkCount);
            Assert.Equal(9f, p.GlintHalfY, 3);
            Assert.Equal(7f, p.GlintHalfX, 3);
            Assert.Equal(8f, p.AuraRadius, 3);
            Assert.Equal(Color.White, p.CenterColor);
            Assert.Equal(ChargeCueState.WarmInk, p.InkColor);
            Assert.Equal(1f, p.StoredFraction, 4);
        }
        Assert.Equal(pStart, pEnd);
        Assert.Equal(pMid, pAir);

        // Overheld: just after 1.1s, at 2.0s, and prolonged 3.0s — one steady amber diamond.
        var oJust = ChargeCueState.Evaluate(true, sweetEnd + 0.001f, isGrounded: true);
        var o2s   = ChargeCueState.Evaluate(true, 2.0f, isGrounded: true);
        var o3s   = ChargeCueState.Evaluate(true, 3.0f, isGrounded: true);
        var oAir  = ChargeCueState.Evaluate(true, 3.0f, isGrounded: false);

        foreach (var o in new[] { oJust, o2s, o3s, oAir })
        {
            Assert.Equal(ChargeCuePhase.Overheld, o.Phase);
            Assert.True(o.Visible);
            Assert.Equal(0, o.MarkCount);
            Assert.Equal(1.75f, o.CenterHalfHeight, 3);
            Assert.Equal(4f, o.AuraRadius, 3);
            Assert.Equal(0.65f, o.AuraIntensity, 3);
            Assert.Equal(RecoveryAction.SettleFraction, o.StoredFraction, 4);
            Assert.Equal(ChargeCueState.WarmInk, o.InkColor);
        }
        // Strictly steady across a 3-second hold: no orbit, no refill, no repeat flash.
        Assert.Equal(oJust, o2s);
        Assert.Equal(o2s, o3s);
        Assert.Equal(o3s, oAir);
    }

    // ── §2A: Cancellation, interruption, independent players, drawn-hand anchor ─

    [Fact]
    public void ChargeCue_IndependentForBothPlayers_AndClearsOnCancelOrDoubleJump()
    {
        var terrain = FlatFloor(widthTiles: 40, floorRow: 6);
        float restY = 6f * Chunk.TileSize - 2f * PlayerCharacter.Radius;
        var sim = new Simulation(terrain, new Vector2(120f, restY));
        var p1 = sim.Player;
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(220f, restY));

        // Settle both players on the floor.
        for (int i = 0; i < 30; i++) sim.Step(default);

        var p1Mouse = p1.Body.Position + new Vector2(80f, 0f);
        var p2Mouse = p2.Body.Position + new Vector2(-80f, 0f);
        var p1Hold = new PlayerInput { LeftClick = true, MouseWorldPosition = p1Mouse };
        var p2Hold = new PlayerInput { LeftClick = true, MouseWorldPosition = p2Mouse };

        // P1 starts charging while P2 stands idle.
        for (int i = 0; i < 40; i++)
            sim.Step(p1Hold, default(PlayerInput));

        var cue1 = ChargeCueState.Evaluate(p1);
        var cue2 = ChargeCueState.Evaluate(p2);
        Assert.Equal(ChargeCuePhase.Building, cue1.Phase);
        Assert.Equal(ChargeCuePhase.None, cue2.Phase);

        // P2 joins in while P1 crosses into Perfect (~60 frames from charge start).
        bool p1SawPerfectWhileP2Building = false;
        for (int i = 0; i < 30; i++)
        {
            sim.Step(p1Hold, p2Hold);
            var c1 = ChargeCueState.Evaluate(p1);
            var c2 = ChargeCueState.Evaluate(p2);
            if (c1.Phase == ChargeCuePhase.Perfect && c2.Phase == ChargeCuePhase.Building)
                p1SawPerfectWhileP2Building = true;
        }
        Assert.True(p1SawPerfectWhileP2Building,
            "P1 should reach Perfect independently while P2 is still Building.");

        // Hold further so P1 enters Overheld while P2 reaches Perfect/Overheld.
        for (int i = 0; i < 15; i++)
            sim.Step(p1Hold, p2Hold);
        Assert.Equal(ChargeCuePhase.Overheld, ChargeCueState.Evaluate(p1).Phase);

        // Cancel P1 by releasing LMB without swiping (same mouse pos) -> clears immediately.
        sim.Step(new PlayerInput { LeftClick = false, MouseWorldPosition = p1Mouse }, p2Hold);
        Assert.Equal(ChargeCuePhase.None, ChargeCueState.Evaluate(p1).Phase);
        Assert.True(ChargeCueState.Evaluate(p2).Visible, "P2 cue should stay active when P1 cancels.");

        // Double jump disrupts an airborne charge immediately.
        sim.Step(default, new PlayerInput { Space = true, MouseWorldPosition = p2Mouse });
        for (int i = 0; i < 6; i++) sim.Step(default, default(PlayerInput));
        for (int i = 0; i < 10; i++) sim.Step(default, p2Hold);
        Assert.Equal(ChargeCuePhase.Building, ChargeCueState.Evaluate(p2).Phase);

        var p2Jump = p2Hold; p2Jump.Space = true;
        sim.Step(default, p2Jump);
        for (int i = 0; i < 4 && p2.CurrentState is not DoubleJumpingState; i++)
            sim.Step(default, p2Hold);
        Assert.IsType<DoubleJumpingState>(p2.CurrentState);
        Assert.Equal(ChargeCuePhase.None, ChargeCueState.Evaluate(p2).Phase);

        // ChargeCenter fallback when no animator is supplied returns Body.Position.
        Assert.Equal(p1.Body.Position, AttackGlowSystem.ChargeCenter(p1, anim: null, Scale));
    }

    [Fact]
    public void ChargeCenter_TracksDrawnTurnSquash_DuringWalkPivot()
    {
        WithLoadedSolverConfig(() =>
        {
            var terrain = FlatFloor(widthTiles: 40, floorRow: 10);
            float groundY = 10f * Chunk.TileSize;
            var bodyPos = new Vector2(120f, groundY - 2f * PlayerCharacter.Radius);
            var sim = new Simulation(terrain, bodyPos);
            var p = sim.Player;
            var anim = CreateAnimator("biped_rabbit");

            // Settle facing +1 then flip facing to -1 so WalkPivot squashes TurnScale < 1.
            for (int f = 0; f < 10; f++)
                anim.Update(new CharacterAnimSample(
                    p.Body.Position, Vector2.Zero, +1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: f * Dt, actionVariant: "Charge", chunks: terrain));

            bool sawTurnSquash = false;
            for (int f = 0; f < 10; f++)
            {
                anim.Update(new CharacterAnimSample(
                    p.Body.Position, Vector2.Zero, -1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: (10 + f) * Dt, actionVariant: "Charge", chunks: terrain));
                if (anim.TurnScale < 0.99f)
                {
                    sawTurnSquash = true;
                    Vector2 root = AttackGlowSystem.RigRoot(p, anim, Scale);
                    Assert.True(anim.TryBoneOrigin("knife", root, anim.DisplayFacing, out var unsquashed));
                    Vector2 drawn = AttackGlowSystem.ChargeCenter(p, anim, Scale);
                    float expectedX = root.X + (unsquashed.X - root.X) * anim.TurnScale;
                    Assert.Equal(expectedX, drawn.X, 3);
                    Assert.Equal(unsquashed.Y, drawn.Y, 3);
                }
            }
            Assert.True(sawTurnSquash, "Expected WalkPivot flip to exercise TurnScale < 1.");
        });
    }

    // ── §2B: Standing charge tau progression, hysteresis, grounded support ────

    [Fact]
    public void StandingChargeTau_RampsToHalf_HoldsPerfect_AndEasesBackOnOverhold()
    {
        Assert.Equal(0f, CharacterAnimator.StandingChargeTau(0f), 4);
        Assert.Equal(0.25f, CharacterAnimator.StandingChargeTau(0.5f), 4);
        Assert.Equal(0.5f, CharacterAnimator.StandingChargeTau(1.0f), 4);
        Assert.Equal(0.5f, CharacterAnimator.StandingChargeTau(1.05f), 4);
        Assert.Equal(0.5f, CharacterAnimator.StandingChargeTau(1.1f), 4);

        // Overhold eases back slightly over 0.12s, then settles into small breathing.
        float midEase = CharacterAnimator.StandingChargeTau(1.16f);
        float endEase = CharacterAnimator.StandingChargeTau(1.22f);
        float at3s    = CharacterAnimator.StandingChargeTau(3.0f);
        Assert.True(midEase < 0.5f && midEase > endEase, $"expected smooth ease-back: mid={midEase}, end={endEase}");
        Assert.InRange(endEase, 0.40f, 0.44f);
        Assert.InRange(at3s, 0.40f, 0.45f);
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void StationaryGroundedCharge_PlantsSupportFoot_HoldsStableOnLedge_AndReleasesInMotionOrAir(string rigName)
    {
        WithLoadedSolverConfig(() =>
        {
            var floor = FlatFloor(widthTiles: 40, floorRow: 10);
            float floorY = 10f * Chunk.TileSize;
            var bodyPos = new Vector2(160f, floorY - 2f * PlayerCharacter.Radius);

            var groundedAnim = CreateAnimator(rigName);
            var noTerrainAnim = CreateAnimator(rigName);

            for (int f = 0; f < 10; f++)
            {
                groundedAnim.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, +1, true, "StandingState", "", Dt, chunks: floor));
                noTerrainAnim.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, +1, true, "StandingState", "", Dt, chunks: null));
            }

            int lockedBone = -1;
            int flips = 0;
            for (int f = 0; f < 65; f++)
            {
                float actT = f * Dt;
                groundedAnim.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, +1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: actT, actionVariant: "Charge", chunks: floor));
                noTerrainAnim.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, +1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: actT, actionVariant: "Charge", chunks: null));
                if (f >= 5)
                {
                    Assert.True(groundedAnim.ChargeSupportBone >= 0, $"f{f}: expected a grounded support boot");
                    if (lockedBone < 0) lockedBone = groundedAnim.ChargeSupportBone;
                    else if (groundedAnim.ChargeSupportBone != lockedBone) flips++;
                }
            }

            Assert.Equal(0, flips);
            Assert.Equal(floorY, groundedAnim.ChargeSupportFloorY, 3);

            string boneName = groundedAnim.Skeleton.Bones[lockedBone].Name;
            Vector2 groundedRoot = AttackGlowSystem.RigRoot(bodyPos, +1, groundedAnim, Scale);
            Vector2 floatingRoot = AttackGlowSystem.RigRoot(bodyPos, +1, noTerrainAnim, Scale);
            Assert.True(groundedAnim.TryBoneOrigin(boneName, groundedRoot, +1, out var groundedFoot));
            Assert.True(noTerrainAnim.TryBoneOrigin(boneName, floatingRoot, +1, out var floatingFoot));

            float groundedGap = MathF.Abs(floorY - groundedFoot.Y);
            float floatingGap = MathF.Abs(floorY - floatingFoot.Y);
            output.WriteLine($"[{rigName}] bone={boneName} groundedGap={groundedGap:F2}px floatingGap={floatingGap:F2}px dy={groundedAnim.VerticalOffset:F2}px");

            Assert.True(groundedAnim.VerticalOffset > 1.0f,
                $"[{rigName}] expected body root to settle downward into the stance; dy={groundedAnim.VerticalOffset:F2}");
            Assert.True(groundedGap < floatingGap * 0.5f && groundedGap < 2.5f,
                $"[{rigName}] support boot should plant near floorY (groundedGap={groundedGap:F2}px vs floatingGap={floatingGap:F2}px)");

            // Moving above 25 px/s switches to ChargeRun (releasing ground support), and hysteresis
            // keeps ChargeRun through small speed chatter (23 px/s) until below 21 px/s.
            Vector2 movePos = bodyPos;
            for (int f = 0; f < 6; f++)
            {
                movePos.X += 28f * Dt;
                groundedAnim.Update(new CharacterAnimSample(
                    movePos, new Vector2(28f, 0f), +1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: 1.1f + f * Dt, actionVariant: "Charge", chunks: floor));
            }
            Assert.Equal(-1, groundedAnim.ChargeSupportBone);

            // Drop to 23 px/s (inside 21..25 hysteresis band): should stay in ChargeRun (no support pin).
            for (int f = 0; f < 4; f++)
            {
                movePos.X += 23f * Dt;
                groundedAnim.Update(new CharacterAnimSample(
                    movePos, new Vector2(23f, 0f), +1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: 1.2f + f * Dt, actionVariant: "Charge", chunks: floor));
                Assert.Equal(-1, groundedAnim.ChargeSupportBone);
            }

            // Airborne charge never pins the floor.
            groundedAnim.Update(new CharacterAnimSample(
                movePos + new Vector2(0f, -30f), new Vector2(0f, -40f), +1, false, "FallingState", "RecoveryAction", Dt,
                actionTime: 1.3f, actionVariant: "ChargeAir", groundGap: 30f, chunks: floor));
            Assert.Equal(-1, groundedAnim.ChargeSupportBone);
        });
    }

    [Fact]
    public void LedgeCharge_PicksBootWithReliableTerrain_NotDanglingBoot()
    {
        WithLoadedSolverConfig(() =>
        {
            // Floor ends at tile column 10 (world X = 160); column 11+ is open air.
            var ledge = SimTerrain.FromAscii(@"
                OOOOOOOOOOOOOOOOOOOO
                OOOOOOOOOOOOOOOOOOOO
                OOOOOOOOOOOOOOOOOOOO
                OOOOOOOOOOXXXXXXXXXX", originTileX: 0, originTileY: 0);
            // Wait: solid tiles on columns 10..19 (X in [160, 320]), air on X < 160.
            // Facing +1 at X = 162: rear foot_r (~162 - 9 = 153) hangs over air, lead foot_l (~162 + 8.6 = 170.6) sits on solid!
            float floorY = 3f * Chunk.TileSize;
            var bodyPos = new Vector2(162f, floorY - 2f * PlayerCharacter.Radius);
            var anim = CreateAnimator("biped_rabbit");

            for (int f = 0; f < 25; f++)
            {
                anim.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, +1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: f * Dt, actionVariant: "Charge", chunks: ledge));
            }

            int footL = anim.Skeleton.IndexOf("foot_l");
            Assert.Equal(footL, anim.ChargeSupportBone);
            Assert.Equal(floorY, anim.ChargeSupportFloorY, 3);
        });
    }

    // ── §2C: Standing charge -> grounded StabAction pose bridge ───────────────

    [Theory]
    [InlineData(+1)]
    [InlineData(-1)]
    public void StandingChargeToGroundedStab_BridgesSmoothly_MatchesBeforeContact_AndClearsOnInterrupt(int facing)
    {
        WithLoadedSolverConfig(() =>
        {
            var floor = FlatFloor(widthTiles: 40, floorRow: 10);
            float floorY = 10f * Chunk.TileSize;
            var bodyPos = new Vector2(200f, floorY - 2f * PlayerCharacter.Radius);
            var aimDir = new Vector2(facing, 0f);

            var charged = CreateAnimator("biped_rabbit");
            var uncharged = CreateAnimator("biped_rabbit");
            int chestIdx = charged.Skeleton.IndexOf("chest");
            int footLIdx = charged.Skeleton.IndexOf("foot_l");
            int footRIdx = charged.Skeleton.IndexOf("foot_r");

            // 1. Hold standing charge for 60 ticks (1.0s into deep brace) on `charged`;
            //    keep `uncharged` standing in Idle for the same 60 ticks.
            for (int f = 0; f < 60; f++)
            {
                charged.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, facing, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: f * Dt, actionVariant: "Charge", chunks: floor));
                uncharged.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, facing, true, "StandingState", "", Dt, chunks: floor));
            }

            int supportIdx = charged.ChargeSupportBone >= 0 ? charged.ChargeSupportBone : footRIdx;
            string supportName = charged.Skeleton.Bones[supportIdx].Name;

            var holdMetrics = MeasurePose(charged, bodyPos, facing, chestIdx, supportName);
            output.WriteLine($"[facing={facing:+0;-0}] HOLD final: chest={holdMetrics.ChestAngle:F3} hand=({holdMetrics.Hand.X:F1},{holdMetrics.Hand.Y:F1}) foot=({holdMetrics.Foot.X:F1},{holdMetrics.Foot.Y:F1})");

            // 2. Release into grounded StabAction and log first 6 ticks vs uncharged StabAction.
            float stabDur = FrameData.StabAction.Total;
            PoseMetrics chargedTick0 = default, unchargedTick0 = default;
            PoseMetrics chargedTick5 = default, unchargedTick5 = default;
            int bridgeOffTick = -1;

            for (int k = 0; k < 6; k++)
            {
                float stabTime = (k + 1) * Dt;
                float prog = stabTime / stabDur;
                var stabSample = new CharacterAnimSample(
                    bodyPos, Vector2.Zero, facing, true, "StandingState", "StabAction", Dt,
                    actionTime: stabTime, actionProgress: prog,
                    hasAim: true, aimDir: aimDir, actionAimDir: aimDir, chunks: floor);

                charged.Update(stabSample);
                uncharged.Update(stabSample);

                if (k == 0)
                {
                    Assert.True(charged.StabBridgeActive, "Bridge must engage on tick 0 from standing charge -> grounded StabAction.");
                    Assert.False(uncharged.StabBridgeActive, "Direct uncharged StabAction must NOT engage the charge bridge.");
                }
                if (!charged.StabBridgeActive && bridgeOffTick < 0)
                    bridgeOffTick = k;

                var cm = MeasurePose(charged, bodyPos, facing, chestIdx, supportName);
                var um = MeasurePose(uncharged, bodyPos, facing, chestIdx, supportName);
                output.WriteLine($"  tick {k} (t={stabTime:F3}s bridge={charged.StabBridgeActive}): " +
                    $"charged[chest={cm.ChestAngle:F3} hand=({cm.Hand.X:F1},{cm.Hand.Y:F1}) foot=({cm.Foot.X:F1},{cm.Foot.Y:F1})] " +
                    $"uncharged[chest={um.ChestAngle:F3} hand=({um.Hand.X:F1},{um.Hand.Y:F1}) foot=({um.Foot.X:F1},{um.Foot.Y:F1})]");

                if (k == 0) { chargedTick0 = cm; unchargedTick0 = um; }
                if (k == 5) { chargedTick5 = cm; unchargedTick5 = um; }
            }

            // Tick 0 of the charged attack must stay much closer to the outgoing brace than to the
            // uncharged upright keyframe 0 (both hand position and chest pitch).
            float distChargedToHold = (chargedTick0.Hand - holdMetrics.Hand).Length();
            float distUnchargedToHold = (unchargedTick0.Hand - holdMetrics.Hand).Length();
            float chestDeltaCharged = MathF.Abs(MathHelper.WrapAngle(chargedTick0.ChestAngle - holdMetrics.ChestAngle));
            float chestDeltaUncharged = MathF.Abs(MathHelper.WrapAngle(unchargedTick0.ChestAngle - holdMetrics.ChestAngle));

            Assert.True(distChargedToHold < distUnchargedToHold * 0.5f,
                $"Charged tick 0 hand should stay close to outgoing brace ({distChargedToHold:F2}px vs uncharged {distUnchargedToHold:F2}px).");
            Assert.True(chestDeltaCharged < chestDeltaUncharged * 0.6f,
                $"Charged tick 0 chest should stay close to outgoing brace ({chestDeltaCharged:F3} rad vs uncharged {chestDeltaUncharged:F3} rad).");

            // Bridge finishes by ~0.05s (tick 3) — well before FrameData.StabAction.Startup (0.18s / tick 11).
            Assert.True(bridgeOffTick is >= 2 and <= 4,
                $"Expected bridge to complete around 0.05s (tick 3), finished at tick {bridgeOffTick}.");

            // By tick 5 (0.10s, still well before active contact at 0.18s), charged & uncharged
            // converge onto the same authored StabAction thrust.
            float lateHandDiff = (chargedTick5.Hand - unchargedTick5.Hand).Length();
            Assert.True(lateHandDiff < 2.0f,
                $"By tick 5 charged and uncharged StabAction should converge before contact (hand diff {lateHandDiff:F2}px).");

            // Test hit interrupt during the bridge: clears immediately and snaps to Hitstun.
            var interrupted = CreateAnimator("biped_rabbit");
            for (int f = 0; f < 40; f++)
                interrupted.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, facing, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: f * Dt, actionVariant: "Charge", chunks: floor));
            interrupted.Update(new CharacterAnimSample(
                bodyPos, Vector2.Zero, facing, true, "StandingState", "StabAction", Dt,
                actionTime: Dt, actionProgress: Dt / stabDur,
                hasAim: true, aimDir: aimDir, actionAimDir: aimDir, chunks: floor));
            Assert.True(interrupted.StabBridgeActive);

            interrupted.Update(new CharacterAnimSample(
                bodyPos, new Vector2(-facing * 120f, 0f), facing, true, "StandingState", "RecoveryAction", Dt,
                knockback: true, hitRecoil: true, lastHitFrame: 42, hitstopFrozen: true, chunks: floor));
            Assert.False(interrupted.StabBridgeActive, "Fresh hit must clear the charge->stab bridge immediately.");
            Assert.Equal(AnimClip.Hitstun, interrupted.State.Clip);
        });
    }

    [Fact]
    public void ChargeBridge_StaysNarrow_SkipsRunningAirAndFacingFlip()
    {
        WithLoadedSolverConfig(() =>
        {
            var floor = FlatFloor(widthTiles: 40, floorRow: 10);
            float floorY = 10f * Chunk.TileSize;
            var bodyPos = new Vector2(160f, floorY - 2f * PlayerCharacter.Radius);
            float stabDur = FrameData.StabAction.Total;

            // 1. Running charge (ChargeRun) -> StabAction: must NOT bridge.
            var runner = CreateAnimator("biped_rabbit");
            Vector2 p = bodyPos;
            for (int f = 0; f < 25; f++)
            {
                p.X += 30f * Dt;
                runner.Update(new CharacterAnimSample(
                    p, new Vector2(30f, 0f), +1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: f * Dt, actionVariant: "Charge", chunks: floor));
            }
            runner.Update(new CharacterAnimSample(
                p, new Vector2(30f, 0f), +1, true, "StandingState", "StabAction", Dt,
                actionTime: Dt, actionProgress: Dt / stabDur, hasAim: true, aimDir: Vector2.UnitX, chunks: floor));
            Assert.False(runner.StabBridgeActive, "Running charge -> StabAction must retain existing behavior.");

            // 2. Airborne charge (ChargeAir) -> airborne StabAction: must NOT bridge.
            var flyer = CreateAnimator("biped_rabbit");
            for (int f = 0; f < 25; f++)
                flyer.Update(new CharacterAnimSample(
                    bodyPos + new Vector2(0f, -40f), new Vector2(0f, 40f), +1, false, "FallingState", "RecoveryAction", Dt,
                    actionTime: f * Dt, actionVariant: "ChargeAir", groundGap: 40f, chunks: floor));
            flyer.Update(new CharacterAnimSample(
                bodyPos + new Vector2(0f, -40f), new Vector2(0f, 40f), +1, false, "FallingState", "StabAction", Dt,
                actionTime: Dt, actionProgress: Dt / stabDur, hasAim: true, aimDir: Vector2.UnitX, groundGap: 40f, chunks: floor));
            Assert.False(flyer.StabBridgeActive, "Airborne charge -> air StabAction must retain existing behavior.");

            // 3. Facing flip discontinuity on release: must NOT bridge.
            var flipper = CreateAnimator("biped_rabbit");
            for (int f = 0; f < 25; f++)
                flipper.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, +1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: f * Dt, actionVariant: "Charge", chunks: floor));
            flipper.Update(new CharacterAnimSample(
                bodyPos, Vector2.Zero, -1, true, "StandingState", "StabAction", Dt,
                actionTime: Dt, actionProgress: Dt / stabDur, hasAim: true, aimDir: -Vector2.UnitX, chunks: floor));
            Assert.False(flipper.StabBridgeActive, "Facing discontinuity must suppress the bridge.");

            // 4. Angled swipe (45 deg up) from standing charge: bridges cleanly without NaN.
            var angled = CreateAnimator("biped_rabbit");
            var upAim = Vector2.Normalize(new Vector2(1f, -1f));
            for (int f = 0; f < 40; f++)
                angled.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, +1, true, "StandingState", "RecoveryAction", Dt,
                    actionTime: f * Dt, actionVariant: "Charge", chunks: floor));
            for (int k = 0; k < 5; k++)
            {
                angled.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, +1, true, "StandingState", "StabAction", Dt,
                    actionTime: (k + 1) * Dt, actionProgress: (k + 1) * Dt / stabDur,
                    hasAim: true, aimDir: upAim, actionAimDir: upAim, chunks: floor));
                for (int b = 0; b < angled.Skeleton.Count; b++)
                    Assert.False(float.IsNaN(angled.Pose.Local[b].Rotation));
            }
            Assert.False(angled.StabBridgeActive, "Angled swipe bridge should complete within ~0.05s.");
        });
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private readonly record struct PoseMetrics(float ChestAngle, Vector2 Hand, Vector2 Foot);

    private static PoseMetrics MeasurePose(CharacterAnimator anim, Vector2 bodyPos, int facing,
                                           int chestIdx, string supportBone)
    {
        Vector2 root = AttackGlowSystem.RigRoot(bodyPos, facing, anim, Scale);
        Assert.True(anim.TryBoneOrigin("knife", root, facing, out var hand));
        Assert.True(anim.TryBoneOrigin(supportBone, root, facing, out var foot));
        return new PoseMetrics(anim.Pose.Local[chestIdx].Rotation, hand, foot);
    }

    private static CharacterAnimator CreateAnimator(string rigName)
    {
        var skel = SkeletonExamples.Load(rigName);
        var clips = AnimationStore.LoadAll(StatesDir(rigName));
        return new CharacterAnimator(skel, Scale, clips);
    }

    private static ChunkMap FlatFloor(int widthTiles, int floorRow)
    {
        int heightTiles = floorRow + 4;
        var sb = new System.Text.StringBuilder();
        for (int r = 0; r < heightTiles; r++)
        {
            sb.Append(new string(r >= floorRow ? 'X' : 'O', widthTiles));
            if (r < heightTiles - 1) sb.Append('\n');
        }
        return SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
    }

    private static void WithLoadedSolverConfig(Action body)
    {
        var saved = new AnimSolverConfig();
        saved.CopyFrom(AnimSolverConfig.Current);
        try
        {
            AnimSolverConfig.Load(Path.Combine(RepoRoot(), "configs", "anim_solver_config.json"));
            body();
        }
        finally
        {
            AnimSolverConfig.Current.CopyFrom(saved);
        }
    }

    private static string StatesDir(string rig) => Path.Combine(RepoRoot(), "SkeletonStates", rig);

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null)
        {
            if (File.Exists(Path.Combine(d.FullName, "MTile.sln"))) return d.FullName;
            d = d.Parent;
        }
        return ".";
    }
}
