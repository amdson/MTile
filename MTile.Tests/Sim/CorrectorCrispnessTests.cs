using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Crispness, kinematic settling, and dt-invariance tests for the corrector:
//   - dt⁴-normalized channel weights (crisp stop-from-walk at 60 Hz & 30 Hz)
//   - critically-damped hover settling inside the ±band dead-zone (zero ping-pong)
//   - Redirect pricing & Progress/ArcSpeed headroom cap (clean walk & jump launches)
public class CorrectorCrispnessTests(ITestOutputHelper output)
{
    private const int Ts = Chunk.TileSize;
    private const float Dt60 = 1f / 60f;
    private const float Dt30 = 1f / 30f;

    private static ChunkMap FlatFloor(int floorRow = 10, int width = 80)
    {
        var rows = new string[floorRow + 2];
        for (int r = 0; r < rows.Length; r++)
            rows[r] = new string(r >= floorRow ? 'X' : 'O', width);
        return SimTerrain.FromAscii(string.Join('\n', rows));
    }

    private static float StandingHoverY(int floorRow)
    {
        float floorTop = floorRow * Ts;
        float hullBot = PlayerCharacter.Radius * (2f * PlayerCharacter.BodyHeightScale - 1f);
        return floorTop - hullBot - MovementConfig.Current.FoldHoverOffset;
    }

    [Fact]
    public void RestSettle_FromSpawn_ReachesExactHoverWithoutBounce()
    {
        float floorTop = 10 * Ts;
        float yHover = StandingHoverY(10);
        var sim = new Simulation(FlatFloor(), new Vector2(100f, floorTop - 2f * PlayerCharacter.Radius));

        int settleFrame = -1;
        float maxAbsVy = 0f;
        for (int f = 0; f < 60; f++)
        {
            sim.Step(default);
            var b = sim.Player.Body;
            maxAbsVy = MathF.Max(maxAbsVy, MathF.Abs(b.Velocity.Y));
            if (settleFrame < 0 && MathF.Abs(b.Position.Y - yHover) < 0.25f && MathF.Abs(b.Velocity.Y) < 1f)
                settleFrame = f;
        }

        var end = sim.Player.Body;
        float endErr = MathF.Abs(end.Position.Y - yHover);
        output.WriteLine($"RestSettle: yHover={yHover:F2} settleFrame={settleFrame} max|vy|={maxAbsVy:F2} endY={end.Position.Y:F2} endErr={endErr:F3} endVy={end.Velocity.Y:F3}");

        Assert.True(settleFrame >= 0 && settleFrame <= 30, $"slow rest settle: frame {settleFrame}");
        Assert.True(endErr < 0.1f, $"did not settle to exact hover: err={endErr:F3} px");
        Assert.True(MathF.Abs(end.Velocity.Y) < 0.5f, $"still moving vertically: vy={end.Velocity.Y:F3}");
    }

    [Theory]
    [InlineData(Dt60)]
    [InlineData(Dt30)]
    public void StopFromWalk_BrakesAtFullDriveAuthority_AcrossStepRates(float dt)
    {
        float yHover = StandingHoverY(10);
        int walkFrames = (int)MathF.Round(0.5f / dt);
        int stopFrames = (int)MathF.Round(0.25f / dt);
        var script = new InputScript()
            .For(walkFrames, new PlayerInput { Right = true })
            .For(stopFrames, default);
        var trace = SimRunner.Run(new SimConfig
        {
            Terrain = FlatFloor(),
            StartPosition = new Vector2(100f, yHover),
            Script = script,
            Frames = walkFrames + stopFrames,
            Dt = dt,
            Gravity = new Vector2(0f, 600f),
        });

        float steadyVx = trace[walkFrames - 1].Vx;
        int framesOver1 = 0;
        for (int i = walkFrames; i < trace.Length; i++)
        {
            if (MathF.Abs(trace[i].Vx) < 1f) break;
            framesOver1++;
        }
        float stopMs = framesOver1 * dt * 1000f;
        float stopDx = trace[^1].X - trace[walkFrames - 1].X;
        var rel = trace.Skip(walkFrames - 1).Take(6).Select(f => $"{f.Vx:F1}");
        output.WriteLine($"Stop dt={dt:F4}: vx=[{string.Join(", ", rel)}] stopMs={stopMs:F1} stopDx={stopDx:F2}px");

        Assert.True(steadyVx >= MovementConfig.Current.MaxWalkSpeed - 0.5f, $"walk speed sagged: {steadyVx:F2}");
        Assert.True(stopMs <= 35f, $"stopping took too long: {stopMs:F1} ms");
        Assert.True(stopDx <= 0.25f, $"excessive stop slide: {stopDx:F2} px");
    }

    [Fact]
    public void LandingWhileWalking_SettlesSmoothlyWithoutDeadBandPingPong()
    {
        var cfg = MovementConfig.Current;
        float floorTop = 10 * Ts;
        float yHover = StandingHoverY(10);
        var sim = new Simulation(FlatFloor(), new Vector2(100f, floorTop - 60f));
        sim.Player.Body.Velocity = new Vector2(cfg.MaxWalkSpeed, 0f);

        int standFrame = -1;
        int signFlips = 0;
        float prevVy = 0f;
        float minVx = float.PositiveInfinity;
        float minYAfter = float.PositiveInfinity, maxYAfter = float.NegativeInfinity;
        int settledAfter = -1, consecutiveCalm = 0;

        for (int f = 0; f < 120; f++)
        {
            sim.Step(new PlayerInput { Right = true });
            var b = sim.Player.Body;
            if (standFrame < 0 && sim.Player.CurrentState is StandingState) standFrame = f;
            if (standFrame >= 0)
            {
                int since = f - standFrame;
                minVx = MathF.Min(minVx, b.Velocity.X);
                if (since >= 30)
                {
                    minYAfter = MathF.Min(minYAfter, b.Position.Y);
                    maxYAfter = MathF.Max(maxYAfter, b.Position.Y);
                    if (prevVy != 0f && MathF.Sign(b.Velocity.Y) != MathF.Sign(prevVy) && MathF.Abs(b.Velocity.Y) > 1f)
                        signFlips++;
                }
                if (MathF.Abs(b.Velocity.Y) < 1f && MathF.Abs(b.Position.Y - yHover) < 0.5f)
                {
                    consecutiveCalm++;
                    if (settledAfter < 0 && consecutiveCalm >= 5) settledAfter = since - 4;
                }
                else consecutiveCalm = 0;
                prevVy = b.Velocity.Y;
            }
        }

        float tailYRange = maxYAfter - minYAfter;
        var end = sim.Player.Body;
        output.WriteLine($"LandingWalk: standFrame={standFrame} settledIn={settledAfter}f tailYRange={tailYRange:F2}px vyFlips={signFlips} minVx={minVx:F2} endY={end.Position.Y:F2}(err={end.Position.Y - yHover:+0.00;-0.00}) endVy={end.Velocity.Y:F2}");

        Assert.True(settledAfter >= 0 && settledAfter <= 35, $"landing never settled crisply: {settledAfter}f");
        Assert.True(tailYRange < 0.15f, $"vertical dead-band oscillation after landing: {tailYRange:F2} px");
        Assert.Equal(0, signFlips);
        Assert.True(MathF.Abs(end.Position.Y - yHover) < 0.1f, $"ended off hover: err={end.Position.Y - yHover:F2}");
        Assert.True(minVx >= cfg.MaxWalkSpeed - 2f, $"landing bled walk speed: minVx={minVx:F2}");
    }

    [Fact]
    public void NeutralAndRunningJump_CrispHoldProgression_AndMinimalLaunchDip()
    {
        float yHover = StandingHoverY(10);
        var rises = new List<float>();
        foreach (int hold in new[] { 1, 2, 4, 7 })
        {
            var sim = new Simulation(FlatFloor(), new Vector2(100f, yHover));
            for (int f = 0; f < 30; f++) sim.Step(default);
            float startY = sim.Player.Body.Position.Y;
            float minY = startY;
            for (int f = 0; f < 50; f++)
            {
                sim.Step(new PlayerInput { Space = f < hold });
                minY = MathF.Min(minY, sim.Player.Body.Position.Y);
            }
            rises.Add(startY - minY);
        }
        output.WriteLine($"NeutralJump rises: 1f={rises[0]:F1} 2f={rises[1]:F1} 4f={rises[2]:F1} 7f={rises[3]:F1}");
        for (int i = 1; i < rises.Count; i++)
            Assert.True(rises[i] > rises[i - 1] + 2f, $"jump hold not strictly progressive: {string.Join(", ", rises)}");

        var rsim = new Simulation(FlatFloor(), new Vector2(60f, yHover));
        for (int f = 0; f < 30; f++) rsim.Step(new PlayerInput { Right = true });
        float takeVx = rsim.Player.Body.Velocity.X;
        float minVx8 = float.PositiveInfinity;
        for (int f = 0; f < 10; f++)
        {
            rsim.Step(new PlayerInput { Right = true, Space = f < 7 });
            if (f < 8) minVx8 = MathF.Min(minVx8, rsim.Player.Body.Velocity.X);
        }
        output.WriteLine($"RunningJump: takeVx={takeVx:F1} minVx(first8)={minVx8:F1}");
        Assert.True(minVx8 >= takeVx - 4f, $"running jump bled too much vx on launch: {takeVx:F1} -> {minVx8:F1}");
    }

    [Fact]
    public void GroundedLowGravityAction_HoldsExactHoverWithoutUpwardSpasm()
    {
        float yHover = StandingHoverY(10);
        // Use Hardened floor tiles so PulseAction's shockwave doesn't excavate a crater under the player.
        var terrain = FlatFloor();
        foreach (var chunk in terrain)
        {
            for (int y = 0; y < Chunk.Size; y++)
                for (int x = 0; x < Chunk.Size; x++)
                    if (chunk.Tiles[x, y].State == TileState.Solid)
                        chunk.Tiles[x, y].Type = TileType.Hardened;
        }
        var sim = new Simulation(terrain, new Vector2(100f, yHover));
        for (int f = 0; f < 30; f++) sim.Step(default);

        // Draw a tight LMB circle around the body to trigger PulseAction (GravityScale = 0.3).
        bool sawPulse = false;
        int pulseFrames = 0;
        int nonStandingDuringPulse = 0;
        float maxDrift = 0f;
        const int circleFrames = 14;
        for (int f = 0; f < 60; f++)
        {
            PlayerInput inp = default;
            if (f < circleFrames)
            {
                float ang = (f / (float)(circleFrames - 1)) * MathF.PI * 2.25f;
                var c = sim.Player.Body.Position;
                inp = new PlayerInput
                {
                    LeftClick = true,
                    MouseWorldPosition = c + new Vector2(MathF.Cos(ang) * 32f, MathF.Sin(ang) * 32f),
                };
            }
            sim.Step(inp);
            if (sim.Player.CurrentAction is PulseAction)
            {
                sawPulse = true;
                pulseFrames++;
                if (sim.Player.CurrentState is not StandingState) nonStandingDuringPulse++;
                maxDrift = MathF.Max(maxDrift, MathF.Abs(sim.Player.Body.Position.Y - yHover));
            }
        }

        output.WriteLine($"GroundedPulse: sawPulse={sawPulse} frames={pulseFrames} nonStanding={nonStandingDuringPulse} maxDrift={maxDrift:F3}px");
        Assert.True(sawPulse && pulseFrames >= 5, $"PulseAction did not trigger cleanly (frames={pulseFrames})");
        Assert.Equal(0, nonStandingDuringPulse);
        Assert.True(maxDrift < 0.15f, $"low-g action caused hover spasm: maxDrift={maxDrift:F3} px");
    }

    [Fact]
    public void AirborneDescent_FreeRolloutMatchesPhysicsStep_WithFallGravityAndFallDrag()
    {
        // High ceilingless shaft so the player falls in free air for 30 frames.
        var sim = new Simulation(FlatFloor(floorRow: 40), new Vector2(100f, 40f));
        sim.Player.CorrectorDebug.CaptureTrajectories = true;
        // Start with downward velocity so FallGravityScale and FallDrag (when charging) are active.
        sim.Player.Body.Velocity = new Vector2(0f, 120f);

        float maxPlainErr = 0f;
        float maxChargeErr = 0f;
        bool sawCharging = false;

        for (int f = 0; f < 24; f++)
        {
            // Hold Right so LatticeTracker runs its planning/capture path, and hold LMB stationary
            // from frame 6 onward to enter charge (sets FallTerminalSpeed -> ExternalAccel FallDrag).
            bool holdCharge = f >= 6;
            var inp = new PlayerInput
            {
                Right = true,
                LeftClick = holdCharge,
                MouseWorldPosition = sim.Player.Body.Position + new Vector2(30f, 0f),
            };
            sim.Step(inp);
            Assert.True(sim.Player.CorrectorDebug.BallisticCount > 0, $"frame {f}: no ballistic trajectory captured");
            // BallisticTrajectory[0] was captured during Update BEFORE StepSwept moved Body.Position.
            // Both integrated from the same tick-start state; the only omitted term is tiny QuadraticAirDrag.
            var pred = sim.Player.CorrectorDebug.BallisticTrajectory[0].Pos;
            float err = Vector2.Distance(pred, sim.Player.Body.Position);
            if (holdCharge && sim.Player.CurrentActionVars.Charging)
            {
                sawCharging = true;
                maxChargeErr = MathF.Max(maxChargeErr, err);
            }
            else if (f >= 1 && !holdCharge)
            {
                maxPlainErr = MathF.Max(maxPlainErr, err);
            }
        }

        output.WriteLine($"AirborneRollout: maxPlainErr={maxPlainErr:F4}px maxChargeErr={maxChargeErr:F4}px sawCharging={sawCharging}");
        Assert.True(maxPlainErr < 0.02f, $"FallGravityScale rollout diverged from step: {maxPlainErr:F4} px");
        Assert.True(sawCharging, "Expected airborne charge action to activate FallTerminalSpeed");
        Assert.True(maxChargeErr < 0.02f, $"FallDrag ExternalAccel rollout diverged from step: {maxChargeErr:F4} px");
    }

    [Fact]
    public void DashOutOfOrdinaryHitstun_RunsFullDuration_UnlessFreshHitInterrupts()
    {
        var sim = new Simulation(FlatFloor(floorRow: 25), new Vector2(100f, 80f));
        // Put player in ordinary airborne hitstun (not stun, not launch/tumble).
        sim.Step(default);
        sim.Player.Combat.OnHitRegistered(sim.Player.Frame, 120f, Dt60, hitstunSecondsOverride: 0.4f);
        Assert.True(sim.Player.Combat.HitstunActive);

        // Press Shift+Space (air dash chord) while hitstun is still active.
        int dashFrames = 0;
        for (int f = 0; f < 16; f++)
        {
            var inp = new PlayerInput
            {
                Shift = f == 0,
                Space = f == 0,
                MouseWorldPosition = sim.Player.Body.Position + new Vector2(80f, 0f),
            };
            sim.Step(inp);
            if (sim.Player.CurrentState is DashState) dashFrames++;
        }
        output.WriteLine($"DashOutOfHitstun: dashFrames={dashFrames}");
        Assert.True(dashFrames >= 8, $"Hitstun escape dash aborted prematurely after {dashFrames} frame(s)");

        // Now verify a FRESH hit landing during an active dash DOES abort it.
        var sim2 = new Simulation(FlatFloor(floorRow: 25), new Vector2(100f, 80f));
        sim2.Step(default);
        int dashFramesInterrupted = 0;
        for (int f = 0; f < 16; f++)
        {
            var inp = new PlayerInput
            {
                Shift = f == 0,
                Space = f == 0,
                MouseWorldPosition = sim2.Player.Body.Position + new Vector2(80f, 0f),
            };
            sim2.Step(inp);
            if (sim2.Player.CurrentState is DashState) dashFramesInterrupted++;
            if (f == 2)
                sim2.Player.Combat.OnHitRegistered(sim2.Player.Frame, 120f, Dt60, hitstunSecondsOverride: 0.4f);
        }
        output.WriteLine($"DashInterruptedByFreshHit: dashFrames={dashFramesInterrupted}");
        Assert.True(dashFramesInterrupted <= 4, $"Fresh hit mid-dash failed to abort dash (ran {dashFramesInterrupted}f)");
    }

    [Fact]
    public void ExactSweeps_CoupledRiseCap_PreventsChannelSumOvershoot()
    {
        const int H = 4;
        const float dt = Dt60;
        const float riseCap = 80f;
        var p = new CorrectionProblem
        {
            H = H, Dt = dt, ChannelCount = 2, RowCount = 1,
            HingeWeight = PathTracker.HingeWeight, DeltaWeight = 0f,
            CoastVel = new Vector2[H],
            Channels = new ChannelDef[2],
            Rows = new ClearanceRow[1],
        };
        // Fast horizontal coast so Redirect's Thales disc has ample vertical rotation capacity.
        for (int k = 0; k < H; k++) p.CoastVel[k] = new Vector2(200f, 0f);
        float wLeg = CorrectorChannels.ForceWeight(CorrectorChannels.LegRelWeight, dt);
        float wRed = CorrectorChannels.ForceWeight(CorrectorChannels.RedirectRelWeight, dt);
        p.Channels[0] = new ChannelDef
        {
            Id = CorrectionChannel.LegServo, Lever = LeverKind.Force, Weight = wLeg,
            AxisOnly = true, Unilateral = true, Axis = new Vector2(0f, -1f),
            Cap = 10000f, RiseCap = riseCap, ActiveFrom = 0, ActiveTo = H,
        };
        p.Channels[1] = new ChannelDef
        {
            Id = CorrectionChannel.Redirect, Lever = LeverKind.Force, Weight = wRed,
            Redirect = true, Cap = 10000f, RiseCap = riseCap, ActiveFrom = 0, ActiveTo = H,
        };
        // Huge upward demand at tick 0 so both channels try to lift as hard as allowed.
        p.Rows[0] = new ClearanceRow { Tick = 0, Normal = new Vector2(0f, -1f), Depth = 50f, HingeScale = 1f };

        var z = new Vector2[2 * H];
        CorrectionSolver.ExactSweeps(p, z, sweeps: 4, ticks: H);
        float totalRiseDv0 = -(z[0].Y + z[H].Y) * dt;
        output.WriteLine($"CoupledRiseCap: ch0DvY={-z[0].Y * dt:F2} ch1DvY={-z[H].Y * dt:F2} total={totalRiseDv0:F2} cap={riseCap:F2}");
        Assert.True(totalRiseDv0 <= riseCap + 0.5f, $"Combined channel rise {totalRiseDv0:F2} exceeded RiseCap {riseCap}");
    }

    [Fact]
    public void AirJumpStates_DoNotClaimLegsResource()
    {
        Assert.False(new DoubleJumpingState().Uses.Has(MovementResource.Legs));
        Assert.False(new WallJumpingState(1).Uses.Has(MovementResource.Legs));
        Assert.False(new WallJumpingState(-1).Uses.Has(MovementResource.Legs));
    }

    [Fact]
    public void ShelfDrop_FlushEdge_DoesNotLevitateInStandingState()
    {
        var shelf = SimTerrain.FromAscii(
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOXXXXXXXXOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "XXXXXXXXXXXXXXXXXXXXXXXXXXXX");
        float shelfLeft = 12 * Ts;
        float shelfBottom = 5 * Ts;
        float halfW = PlayerCharacter.Radius * MathF.Sin(MathF.PI / 3f) * PlayerCharacter.BodyWidthScale;

        // Flush (0.0 px horizontal overlap) beside the shelf's left face, no input.
        var sim = new Simulation(shelf, new Vector2(shelfLeft - halfW, 2 * Ts));
        int standingNearShelf = 0;
        for (int f = 0; f < 30; f++)
        {
            sim.Step(default);
            var b = sim.Player.Body;
            if (b.Position.Y < shelfBottom + 10f && sim.Player.CurrentState is StandingState)
                standingNearShelf++;
        }
        output.WriteLine($"FlushShelfDrop: endY={sim.Player.Body.Position.Y:F1} endVy={sim.Player.Body.Velocity.Y:F1} standingNearShelf={standingNearShelf}");
        Assert.Equal(0, standingNearShelf);
        Assert.True(sim.Player.Body.Position.Y > shelfBottom + 15f,
            $"Body floated beside shelf instead of falling past it: endY={sim.Player.Body.Position.Y:F1}");
    }

    [Fact]
    public void JumpNearFloatingShelf_DoesNotKillRiseOrFloatMidAir()
    {
        var shelf = SimTerrain.FromAscii(
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOXXXXXXXXOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "XXXXXXXXXXXXXXXXXXXXXXXXXXXX");
        var sim = new Simulation(shelf, new Vector2(80f, StandingHoverY(10)));
        for (int f = 0; f < 20; f++) sim.Step(new PlayerInput { Right = true });

        float minY = float.PositiveInfinity;
        float maxMidAirRedirect = 0f;
        for (int f = 0; f < 30; f++)
        {
            sim.Step(new PlayerInput { Right = true, Space = f < 10 });
            var b = sim.Player.Body;
            minY = MathF.Min(minY, b.Position.Y);
            // Before the body gets within CornerPlantReach of the shelf (x < 116), Redirect must stay silent.
            if (b.Position.X < 12 * Ts - CorrectorChannels.CornerPlantReach - 1f && f >= 7)
            {
                var led = sim.Player.ForceLedger;
                for (int i = 0; i < led.ChannelCount; i++)
                    if (led.Channels[i].Channel == CorrectionChannel.Redirect)
                        maxMidAirRedirect = MathF.Max(maxMidAirRedirect, led.Channels[i].Force.Length());
            }
        }
        output.WriteLine($"JumpNearShelf: minY={minY:F1} maxMidAirRedirect={maxMidAirRedirect:F1}");
        Assert.True(maxMidAirRedirect < 1f, $"Redirect fired far from shelf: {maxMidAirRedirect:F1} px/s^2");
        Assert.True(minY < 60f, $"Jump rise was prematurely killed by floating shelf: minY={minY:F1}");
    }

    [Fact]
    public void FastArcOverLedgeLip_StaysAirborneUntilStandingEnvelope()
    {
        var ledge = SimTerrain.FromAscii(
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOXXXXXXXXXXXXXX\n" +
            "OOOOOOOOOOOOOOXXXXXXXXXXXXXX\n" +
            "XXXXXXXXXXXXXXXXXXXXXXXXXXXX");
        float yHover = StandingHoverY(8);
        float ledgeHoverY = StandingHoverY(6); // ~45.8
        var sim = new Simulation(ledge, new Vector2(115f, yHover));
        sim.Player.Body.Velocity = new Vector2(110f, 0f);

        float firstStandY = float.NaN;
        float vxAtY41 = float.NaN;
        for (int f = 0; f < 35; f++)
        {
            sim.Step(new PlayerInput { Right = true, Space = f < 8 });
            var b = sim.Player.Body;
            if (f > 10 && float.IsNaN(firstStandY) && sim.Player.CurrentState is StandingState)
                firstStandY = b.Position.Y;
            if (f > 15 && float.IsNaN(vxAtY41) && b.Position.Y >= ledgeHoverY - 5f)
                vxAtY41 = b.Velocity.X;
        }
        output.WriteLine($"FastLipArc: ledgeHoverY={ledgeHoverY:F1} firstStandY={firstStandY:F1} vxAtHoverMinus5={vxAtY41:F1}");
        Assert.True(float.IsNaN(firstStandY) || firstStandY >= ledgeHoverY - 4.5f,
            $"StandingState hijacked arc too high above lip hover: y={firstStandY:F1} vs hover={ledgeHoverY:F1}");
        Assert.True(vxAtY41 >= 100f,
            $"Horizontal speed was prematurely braked while arcing above lip: vx={vxAtY41:F1}");
    }

    [Fact]
    public void HandProbes_RespectFacingDirection_AndTightReach()
    {
        var shelf = SimTerrain.FromAscii(
            "OOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOXXXXXXXXXX\n" +
            "OOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOO\n" +
            "XXXXXXXXXXXXXXXXXXXX");
        // Shelf lower-left corner is at (10 * Ts = 110, 3 * Ts = 33).
        float cornerX = 10 * Ts;
        float cornerY = 3 * Ts;
        var pos = new Vector2(cornerX - 10f, cornerY - 4f); // 10 px left of corner (dist = 10.8 <= 15)
        var vel = new Vector2(0f, 50f);                     // descending

        // Facing right (toward shelf): corner plant and left-push wall are in reach.
        Assert.True(CorrectorChannels.HasCornerPlant(shelf, pos, vel, grounded: false, risingLips: true, facing: 1));
        CorrectorChannels.CheckContactPush(shelf, new Vector2(cornerX - 9f, cornerY - 5f),
            out bool pushLFront, out _, facing: 1);
        Assert.True(pushLFront, "Wall 9 px in front of facing should be reachable for ContactPush");

        // Facing left (away from shelf): no behind-the-back corner plant or 9 px behind-back ContactPush.
        Assert.False(CorrectorChannels.HasCornerPlant(shelf, pos, vel, grounded: false, risingLips: true, facing: -1));
        CorrectorChannels.CheckContactPush(shelf, new Vector2(cornerX - 9f, cornerY - 5f),
            out bool pushLBack, out _, facing: -1);
        Assert.False(pushLBack, "Wall 9 px behind the player's back should not activate ContactPush");

        // Tight shoulder-brush behind (6 px from center = ~1 px gap) still works for 1-wide shafts.
        CorrectorChannels.CheckContactPush(shelf, new Vector2(cornerX - 6f, cornerY - 5f),
            out bool pushLBrush, out _, facing: -1);
        Assert.True(pushLBrush, "Flush 1-wide shaft wall behind shoulder should still allow ContactPush");
    }
}
