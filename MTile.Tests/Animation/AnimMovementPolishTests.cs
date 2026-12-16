using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// Pass 8 (§4 — Make movement feel planted and springy): regression coverage for all 8 edited
// biped_rabbit movement clips, arms-down jump rule, grounded & charged reversals, TurnMinScale
// softening, single-foot takeoff support, descent pre-land reach, hard-drop LandHard detection,
// and contact-gated jump/landing dust (MotionFxSystem + CosmeticUpdateSystem + Effects).
public class AnimMovementPolishTests(ITestOutputHelper output)
{
    private const float Dt = Simulation.FixedDt;
    private const float Scale = Game1.SkeletonScale;

    private static readonly string[] EditedClipNames =
    {
        "runturn", "run_pivot", "walk_pivot", "jump", "leap", "land", "land_run", "land_hard",
    };

    // ── 1. Clip hygiene, knee bounds, arms-down jump rule, handoff & landing shape ──

    [Fact]
    public void EditedMovementClips_HaveNormalizedTimes_ValidKnees_ArmsDownInJumps_AndCleanHandoff()
    {
        var rig = SkeletonExamples.Load("biped_rabbit");
        var byName = AnimationStore.LoadAll(StatesDir("biped_rabbit"))
            .ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);

        int legLLower = rig.IndexOf("leg_l_lower");
        int legRLower = rig.IndexOf("leg_r_lower");
        int shoulderL = rig.IndexOf("shoulder_l");
        int shoulderR = rig.IndexOf("shoulder_r");
        int armLLower = rig.IndexOf("arm_l_lower");
        int armRLower = rig.IndexOf("arm_r_lower");
        int legLUpper = rig.IndexOf("leg_l_upper");
        int legRUpper = rig.IndexOf("leg_r_upper");
        int chestIdx  = rig.IndexOf("chest");
        Assert.True(legLLower >= 0 && legRLower >= 0 && armLLower >= 0 && armRLower >= 0);

        var pose = rig.CreatePose();
        var sA = rig.CreatePose();
        var sB = rig.CreatePose();
        var sC = rig.CreatePose();
        var sD = rig.CreatePose();
        void Sample(AnimationDocument d, float t, SkeletonPose dst)
            => AnimationSampler.SampleSmooth(d, t, sA, sB, sC, sD, dst);
        var root = Affine2.FromTRS(Vector2.Zero, 0f, Vector2.One);

        foreach (string name in EditedClipNames)
        {
            Assert.True(byName.TryGetValue(name, out var doc), $"Missing clip '{name}'");
            Assert.True(doc.Keyframes.Count >= 2, $"Clip '{name}' needs >= 2 keyframes");
            Assert.Equal(0f, doc.Keyframes[0].Time, 4);
            Assert.Equal(1f, doc.Keyframes[^1].Time, 4);

            for (int k = 1; k < doc.Keyframes.Count; k++)
                Assert.True(doc.Keyframes[k].Time > doc.Keyframes[k - 1].Time,
                    $"Clip '{name}' keyframe times not strictly increasing at index {k}");

            for (int s = 0; s <= 24; s++)
            {
                float t = s / 24f;
                Sample(doc, t, pose);
                float kl = pose.Local[legLLower].Rotation;
                float kr = pose.Local[legRLower].Rotation;
                Assert.InRange(kl, -0.02f, 3.05f);
                Assert.InRange(kr, -0.02f, 3.05f);

                if (name is "jump" or "leap")
                {
                    var world = pose.ComputeWorld(root);
                    float shY = MathF.Min(world[shoulderL].Translation.Y, world[shoulderR].Translation.Y);
                    Vector2 handL = world[armLLower].TransformPoint(new Vector2(rig.Bones[armLLower].Length, 0f));
                    Vector2 handR = world[armRLower].TransformPoint(new Vector2(rig.Bones[armRLower].Length, 0f));
                    // +Y is DOWN: both hands must stay well below shoulder height throughout jump & leap.
                    Assert.True(handL.Y > shY + 4f, $"{name} t={t:F2}: arm_l hand raised (handY={handL.Y:F1}, shY={shY:F1})");
                    Assert.True(handR.Y > shY + 4f, $"{name} t={t:F2}: arm_r hand raised (handY={handR.Y:F1}, shY={shY:F1})");
                }
            }
        }

        // Jump -> Leap handoff around 0.12s: leg_l stays trailing, leg_r stays leading (no leg crossover).
        var jump = byName["jump"];
        var leap = byName["leap"];
        float handoffT = MathHelper.Clamp(AirborneDriver.LeapAfterTakeoff / jump.Duration, 0f, 1f);
        var jumpPose = rig.CreatePose();
        var leapPose = rig.CreatePose();
        Sample(jump, handoffT, jumpPose);
        Sample(leap, 0f, leapPose);
        var jw = jumpPose.ComputeWorld(root);
        var lw = leapPose.ComputeWorld(root);
        float jFootLX = jw[legLLower].TransformPoint(new Vector2(rig.Bones[legLLower].Length, 0f)).X;
        float jFootRX = jw[legRLower].TransformPoint(new Vector2(rig.Bones[legRLower].Length, 0f)).X;
        float lFootLX = lw[legLLower].TransformPoint(new Vector2(rig.Bones[legLLower].Length, 0f)).X;
        float lFootRX = lw[legRLower].TransformPoint(new Vector2(rig.Bones[legRLower].Length, 0f)).X;
        Assert.True(jFootRX > jFootLX + 2f, $"jump@{handoffT:F2} should lead with leg_r (L={jFootLX:F1}, R={jFootRX:F1})");
        Assert.True(lFootRX > lFootLX + 2f, $"leap@0 should lead with leg_r (L={lFootLX:F1}, R={lFootRX:F1})");
        Assert.True(MathF.Abs(MathHelper.WrapAngle(jumpPose.Local[legLUpper].Rotation - leapPose.Local[legLUpper].Rotation)) < 0.35f);
        Assert.True(MathF.Abs(MathHelper.WrapAngle(jumpPose.Local[legRUpper].Rotation - leapPose.Local[legRUpper].Rotation)) < 0.35f);

        // Leap bends trailing knee (leg_l_lower) as descent starts compared to apex accent.
        Sample(leap, 0.32f, pose);
        float trailKneeApex = pose.Local[legLLower].Rotation;
        Sample(leap, 0.72f, pose);
        float trailKneeDescent = pose.Local[legLLower].Rotation;
        Assert.True(trailKneeDescent > trailKneeApex + 0.30f,
            $"leap trailing knee should bend into descent ({trailKneeDescent:F2} vs apex {trailKneeApex:F2})");

        // LandHard retains deeper reaction (deeper chest brace AND deeper COM crouch) than normal Land.
        var land = byName["land"];
        var landHard = byName["land_hard"];
        float landMaxChest = -MathF.PI, landMinComY = float.MaxValue;
        float hardMaxChest = -MathF.PI, hardMinComY = float.MaxValue;
        for (int i = 0; i <= 20; i++)
        {
            float t = i / 20f;
            Sample(land, t, pose);
            landMaxChest = MathF.Max(landMaxChest, pose.Local[chestIdx].Rotation);
            if (BodyPath.TrySampleAnchor(land, t, out var cLand, out _))
                landMinComY = MathF.Min(landMinComY, cLand.Y);

            Sample(landHard, t, pose);
            hardMaxChest = MathF.Max(hardMaxChest, pose.Local[chestIdx].Rotation);
            if (BodyPath.TrySampleAnchor(landHard, t, out var cHard, out _))
                hardMinComY = MathF.Min(hardMinComY, cHard.Y);
        }
        Assert.True(hardMaxChest > landMaxChest + 0.10f,
            $"land_hard chest pitch ({hardMaxChest:F2}) should brace deeper than land ({landMaxChest:F2})");
        Assert.True(hardMinComY < landMinComY - 2.5f,
            $"land_hard COM should compress deeper (com.Y {hardMinComY:F1} vs land {landMinComY:F1})");
    }

    // ── 2. Full-run & direct-flip reversals: vertical shoulders over plant, no Idle/Walk detour ──

    [Theory]
    [InlineData(+1)]
    [InlineData(-1)]
    public void FullRunReversal_HoldsShouldersVerticalOverPlant_ThenRedirects_WithNoIdleOrWalkDetour(int startDir)
    {
        WithLoadedConfigs(() =>
        {
            var terrain = FlatFloor(widthTiles: 120, floorRow: 12);
            var start = new Vector2(60f * Chunk.TileSize, 12f * Chunk.TileSize - PlayerCharacter.Radius);
            var sim = new Simulation(terrain, start);
            var anim = CreateAnimator("biped_rabbit");
            var surfaces = new SolverSurface[SolveProblem.MaxSurfaces];
            int chestIdx = anim.Skeleton.IndexOf("chest");

            PlayerInput Move(int dir) => new() { Right = dir > 0, Left = dir < 0 };

            for (int f = 0; f < 90; f++)
            {
                sim.Step(Move(startDir));
                StepAnimator(sim.Player, terrain, anim, surfaces);
            }
            Assert.Equal(AnimClip.Run, anim.State.Clip);
            Assert.Equal(startDir, sim.Player.Facing);

            // Reverse immediately.
            float plantChest = 0f;
            float maxRedirectChest = -MathF.PI;
            for (int f = 0; f < 25; f++)
            {
                sim.Step(Move(-startDir));
                StepAnimator(sim.Player, terrain, anim, surfaces);

                // Immediate facing response and zero detour through Idle, Walk, or RunStop.
                Assert.Equal(-startDir, sim.Player.Facing);
                Assert.True(anim.State.Clip is AnimClip.RunTurn or AnimClip.Run,
                    $"frame {f}: unexpected reversal clip {anim.State.Clip}");

                float chest = MathHelper.WrapAngle(anim.Pose.Local[chestIdx].Rotation);
                if (f == 0) plantChest = chest;
                if (f >= 4 && f <= 18) maxRedirectChest = MathF.Max(maxRedirectChest, chest);
            }

            output.WriteLine($"run reversal ({startDir:+0;-0} -> {-startDir:+0;-0}): plantChest={plantChest:F3}, redirectChest={maxRedirectChest:F3}");
            Assert.True(MathF.Abs(plantChest - (-MathHelper.PiOver2)) < 0.08f,
                $"shoulders should stay near vertical over reversal plant (chest={plantChest:F3})");
            Assert.True(maxRedirectChest > -1.35f,
                $"RunPivot should redirect lean forward into the new direction (max chest={maxRedirectChest:F3})");
        });
    }

    [Fact]
    public void DirectOneTickRunFlip_StillTriggersRunPivotOverlay()
    {
        WithLoadedConfigs(() =>
        {
            var anim = CreateAnimator("biped_rabbit");
            int chestIdx = anim.Skeleton.IndexOf("chest");
            var pos = Vector2.Zero;

            for (int f = 0; f < 20; f++)
            {
                pos.X += 60f * Dt;
                anim.Update(new CharacterAnimSample(pos, new Vector2(60f, 0f), +1, true, "StandingState", "", Dt));
            }
            Assert.Equal(AnimClip.Run, anim.State.Clip);

            // Instant 1-tick flip straight into full opposite-direction run speed (never dropping <= 40).
            float maxChest = -MathF.PI;
            for (int f = 0; f < 16; f++)
            {
                pos.X -= 60f * Dt;
                anim.Update(new CharacterAnimSample(pos, new Vector2(-60f, 0f), -1, true, "StandingState", "", Dt));
                maxChest = MathF.Max(maxChest, MathHelper.WrapAngle(anim.Pose.Local[chestIdx].Rotation));
            }

            Assert.True(maxChest > -1.35f, $"1-tick direct run flip should still fire RunPivot (max chest={maxChest:F3})");
        });
    }

    // ── 3. Charged reversal & softened TurnMinScale (no 0.12 sliver frame) ──

    [Theory]
    [InlineData(+1)]
    [InlineData(-1)]
    public void ChargedReversal_BringsShouldersNearerVertical_SoftensTurnScale_AndKeepsCueAligned(int startDir)
    {
        WithLoadedConfigs(() =>
        {
            var terrain = FlatFloor(widthTiles: 100, floorRow: 12);
            var start = new Vector2(50f * Chunk.TileSize, 12f * Chunk.TileSize - PlayerCharacter.Radius);
            var sim = new Simulation(terrain, start);
            var anim = CreateAnimator("biped_rabbit");
            var surfaces = new SolverSurface[SolveProblem.MaxSurfaces];
            int chestIdx = anim.Skeleton.IndexOf("chest");

            for (int f = 0; f < 90; f++)
            {
                var p = sim.Player.Body.Position;
                sim.Step(new PlayerInput
                {
                    MouseWorldPosition = p + new Vector2(startDir * 30f, -4f),
                    LeftClick = f >= 10,
                    Right = startDir > 0 && f >= 40,
                    Left = startDir < 0 && f >= 40,
                });
                StepAnimator(sim.Player, terrain, anim, surfaces);
            }
            float preTurnChest = MathHelper.WrapAngle(anim.Pose.Local[chestIdx].Rotation);

            float minTurnScale = 1f;
            float mostVerticalChest = preTurnChest;
            float postTurnChest = 0f;
            for (int f = 0; f < 20; f++)
            {
                var p = sim.Player.Body.Position;
                sim.Step(new PlayerInput
                {
                    MouseWorldPosition = p + new Vector2(-startDir * 30f, -4f),
                    LeftClick = true,
                    Right = startDir < 0,
                    Left = startDir > 0,
                });
                StepAnimator(sim.Player, terrain, anim, surfaces);
                Assert.Equal(-startDir, sim.Player.Facing);

                minTurnScale = MathF.Min(minTurnScale, anim.TurnScale);
                float chest = MathHelper.WrapAngle(anim.Pose.Local[chestIdx].Rotation);
                if (f < 8 && MathF.Abs(chest - (-MathHelper.PiOver2)) < MathF.Abs(mostVerticalChest - (-MathHelper.PiOver2)))
                    mostVerticalChest = chest;
                if (f == 15) postTurnChest = chest;

                // Hand charge cue stays aligned with drawn squashed skin throughout the turn.
                Vector2 root = AttackGlowSystem.RigRoot(sim.Player, anim, Scale);
                Assert.True(anim.TryBoneOrigin("knife", root, anim.DisplayFacing, out var unsquashed));
                Vector2 cue = AttackGlowSystem.ChargeCenter(sim.Player, anim, Scale);
                Assert.Equal(root.X + (unsquashed.X - root.X) * anim.TurnScale, cue.X, 3);
                Assert.Equal(unsquashed.Y, cue.Y, 3);
            }

            output.WriteLine($"charged reversal ({startDir:+0;-0}): pre={preTurnChest:F3}, verticalPeak={mostVerticalChest:F3}, post={postTurnChest:F3}, minTurnScale={minTurnScale:F3}");
            Assert.InRange(CharacterAnimator.TurnMinScale, 0.22f, 0.28f);
            Assert.True(minTurnScale >= CharacterAnimator.TurnMinScale - 1e-4f && minTurnScale < 0.9f,
                $"expected softened TurnScale in [{CharacterAnimator.TurnMinScale:F2}, 0.90), got {minTurnScale:F3}");
            Assert.True(mostVerticalChest < preTurnChest - 0.22f,
                $"charged reversal should bring shoulders nearer vertical over plant (pre={preTurnChest:F3}, peak={mostVerticalChest:F3})");
            Assert.True(MathF.Abs(postTurnChest - preTurnChest) < 0.08f,
                $"charged reversal should redirect back into charge lean (post={postTurnChest:F3} vs pre={preTurnChest:F3})");
        });
    }

    // ── 4. Push-off single-foot support constraint & exact Jacobian ──

    [Fact]
    public void TakeoffPushOff_PinsTrailingPushFootOnly_WithExactAnalyticJacobian()
    {
        WithLoadedConfigs(() =>
        {
            var terrain = FlatFloor(widthTiles: 60, floorRow: 12);
            var rig = SkeletonExamples.Load("biped_rabbit");
            var clips = AnimationStore.LoadAll(StatesDir("biped_rabbit"));
            var driver = new AirborneDriver(rig);
            var inputs = new FrameInputs();
            var h = default(AnimHistory);
            var bodyPos = new Vector2(20f * Chunk.TileSize, 12f * Chunk.TileSize - 2f * PlayerCharacter.Radius - 2f);

            var s = new CharacterAnimSample(
                bodyPos, new Vector2(60f, -110f), +1, grounded: false,
                "RunningJumpState", "", Dt, groundGap: 2f, chunks: terrain);
            driver.Contribute(in s, t: 0.06f, in h, inputs);

            var constraint = Assert.Single(inputs.Constraints);
            var soft = Assert.IsType<SoftGroundContactConstraint>(constraint);
            Assert.Equal(1, soft.Count);
            Assert.Equal(rig.IndexOf("foot_l"), soft.Bones[0]);

            // Verify live animator Jacobian accuracy while the single-foot takeoff constraint is active.
            var anim = new CharacterAnimator(rig, Scale, clips);
            var surfaces = new SolverSurface[SolveProblem.MaxSurfaces];
            int tc = TerrainSurfaces.Extract(terrain, anim, bodyPos, +1, Scale, surfaces, out bool near);
            anim.Update(new CharacterAnimSample(
                bodyPos, new Vector2(60f, -110f), +1, grounded: false,
                "RunningJumpState", "", Dt, surfaces: surfaces, surfaceCount: tc, surfacesNear: near,
                groundGap: 2f, chunks: terrain));
            Assert.Equal(AnimClip.Jump, anim.State.Clip);
            Assert.True(anim.MaxJacobianError() < 0.05f, $"takeoff Jacobian error too high: {anim.MaxJacobianError():F4}");
        });
    }

    // ── 5. Descent pre-land reach: engages near valid treads, skips open drops/rising/ledge tuck ──

    [Theory]
    [InlineData(+1)]
    [InlineData(-1)]
    public void DescentPreLandReach_ExtendsLeadBootBeforeContact_AndSkipsOpenVoidAndLedgeTuck(int facing)
    {
        WithLoadedConfigs(() =>
        {
            var floor = FlatFloor(widthTiles: 60, floorRow: 12);
            var empty = new ChunkMap();
            float floorY = 12f * Chunk.TileSize;
            float footToBody = 2f * PlayerCharacter.Radius;

            // 10 px above floor, descending at 180 px/s -> lookDist = 180 * 4.5/60 = 13.5 px (> 10 px).
            var nearPos = new Vector2(30f * Chunk.TileSize, floorY - footToBody - 10f);
            var nearVel = new Vector2(facing * 50f, 180f);

            var nearSample = new CharacterAnimSample(
                nearPos, nearVel, facing, grounded: false, "FallingState", "", Dt, chunks: floor);
            Assert.True(AirborneDriver.TryFindPreLandTread(in nearSample, out float foundY, out float gap, out _));
            Assert.Equal(floorY, foundY, 2);
            Assert.Equal(10f, gap, 2);

            // Open drop (no floor within lookahead): must NOT trigger.
            var voidSample = new CharacterAnimSample(
                nearPos, nearVel, facing, grounded: false, "FallingState", "", Dt, chunks: empty);
            Assert.False(AirborneDriver.TryFindPreLandTread(in voidSample, out _, out _, out _));

            // Rising: must NOT trigger.
            var riseSample = new CharacterAnimSample(
                nearPos, new Vector2(facing * 50f, -120f), facing, grounded: false, "JumpingState", "", Dt, chunks: floor);
            Assert.False(AirborneDriver.TryFindPreLandTread(in riseSample, out _, out _, out _));

            // Ledge tuck (LegSquash > TuckEnter): must NOT trigger pre-land reach and must select LegTuck.
            var tuckSample = new CharacterAnimSample(
                nearPos, nearVel, facing, grounded: false, "FallingState", "", Dt, legSquash: 5f, chunks: floor);
            Assert.False(AirborneDriver.TryFindPreLandTread(in tuckSample, out _, out _, out _));

            // Compare solved leading boot Y over valid tread vs identical pose over open void.
            var animNear = CreateAnimator("biped_rabbit");
            var animVoid = CreateAnimator("biped_rabbit");
            for (int f = 0; f < 10; f++)
            {
                var fallS = new CharacterAnimSample(
                    nearPos + new Vector2(0f, -60f), nearVel, facing, grounded: false, "FallingState", "", Dt, chunks: empty);
                animNear.Update(fallS);
                animVoid.Update(fallS);
            }
            Assert.Equal(AnimClip.Fall, animNear.State.Clip);
            Assert.Equal(AnimClip.Fall, animVoid.State.Clip);

            for (int f = 0; f < 4; f++)
            {
                animNear.Update(nearSample);
                animVoid.Update(voidSample);
            }

            Assert.True(animNear.MaxJacobianError() < 0.05f, $"pre-land reach Jacobian error: {animNear.MaxJacobianError():F4}");

            float leadYNear = LeadFootTipY(animNear, nearPos, facing);
            float leadYVoid = LeadFootTipY(animVoid, nearPos, facing);
            output.WriteLine($"pre-land reach (facing={facing:+0;-0}): leadFootY near={leadYNear:F2} vs void={leadYVoid:F2} (+Y down)");
            Assert.True(leadYNear > leadYVoid + 0.5f,
                $"expected leading boot to reach downward toward nearby floor (near={leadYNear:F2} vs void={leadYVoid:F2})");

            // Ledge tuck still overrides Fall/pre-land when LegSquash > TuckEnter.
            animNear.Update(tuckSample);
            Assert.Equal(AnimClip.LegTuck, animNear.State.Clip);
        });
    }

    // ── 6. Real hard drop triggers LandHard across floor impact bounce & drop-run triggers LandRun ──

    [Fact]
    public void HardDrop_RealSimulation_TriggersLandHard_AndDropRunPreservesMomentumWithLandRun()
    {
        WithLoadedConfigs(() =>
        {
            var terrain = FlatFloor(widthTiles: 80, floorRow: 12);
            var groundSpawn = new Vector2(20f * Chunk.TileSize, 12f * Chunk.TileSize - PlayerCharacter.Radius);
            var surfaces = new SolverSurface[SolveProblem.MaxSurfaces];

            // 180px drop -> impacts > 370 px/s -> must enter LandHard even after 1-frame floor impact bounce.
            var simHard = new Simulation(terrain, groundSpawn + new Vector2(0f, -180f));
            var animHard = CreateAnimator("biped_rabbit");
            bool sawLandHard = false;
            float hardestChest = -MathF.PI;
            int chestIdx = animHard.Skeleton.IndexOf("chest");
            for (int f = 0; f < 85; f++)
            {
                simHard.Step(default);
                StepAnimator(simHard.Player, terrain, animHard, surfaces);
                if (animHard.State.Clip == AnimClip.LandHard)
                {
                    sawLandHard = true;
                    hardestChest = MathF.Max(hardestChest, MathHelper.WrapAngle(animHard.Pose.Local[chestIdx].Rotation));
                }
            }
            Assert.True(sawLandHard, "180px hard drop must trigger AnimClip.LandHard");
            Assert.True(hardestChest > -1.05f, $"LandHard should visibly brace forward (chest={hardestChest:F3})");

            // Running 180px drop -> keeps running legs (AnimClip.Run) and applies LandRun upper-body dip.
            var simRun = new Simulation(terrain, groundSpawn + new Vector2(0f, -180f));
            var animRun = CreateAnimator("biped_rabbit");
            bool sawRunAfterLand = false;
            float runLandMaxChest = -MathF.PI;
            for (int f = 0; f < 85; f++)
            {
                simRun.Step(new PlayerInput { Right = true });
                StepAnimator(simRun.Player, terrain, animRun, surfaces);
                if (f >= 56 && animRun.State.Clip == AnimClip.Run)
                {
                    sawRunAfterLand = true;
                    runLandMaxChest = MathF.Max(runLandMaxChest, MathHelper.WrapAngle(animRun.Pose.Local[chestIdx].Rotation));
                }
            }
            Assert.True(sawRunAfterLand, "drop-run should land straight into AnimClip.Run");
            Assert.True(runLandMaxChest > -1.35f, $"drop-run should engage LandRun forward dip (max chest={runLandMaxChest:F3})");
        });
    }

    // ── 7. Jump & landing dust: scale, push-foot offset, contact gating, missed landing & hard-drop debris ──

    [Fact]
    public void JumpDust_ScalesRunningJumpTo09_ShiftsBehindPushFoot_AndKeepsCentralCloudSmallerThanLateral()
    {
        Assert.Equal(0.9f, MotionFxSystem.RunningJumpDustScale, 4);

        foreach (float vx in new[] { 60f, -60f })
        {
            var ps = new ParticleSystem();
            var feet = new Vector2(100f, 100f);
            Effects.JumpDust(ps, feet, vx, MotionFxSystem.RunningJumpDustScale);
            var list = GetActiveParticles(ps);
            Assert.True(list.Count >= 6, $"expected JumpDust particles, got {list.Count}");

            float dir = MathF.Sign(vx);
            float avgOffsetX = list.Average(p => p.Position.X - feet.X);
            // Emitter shifted ~2.5 units behind push foot (opposite movement direction).
            Assert.True(avgOffsetX * (-dir) > 1.2f && avgOffsetX * (-dir) < 4.5f,
                $"JumpDust mean X offset ({avgOffsetX:F2}) should sit ~2-3 units behind vx={vx}");

            // Central rising cloud stays smaller than the lateral puff spread.
            float lateralSpread = list.Max(p => MathF.Abs(p.Velocity.X));
            float maxRise = list.Max(p => -p.Velocity.Y);
            Assert.True(lateralSpread > maxRise * 1.4f,
                $"lateral puff velocity ({lateralSpread:F1}) should dominate central rise ({maxRise:F1})");
        }
    }

    [Fact]
    public void LandingDust_AndLocalFallbackPuff_NeverFireOnMissedLanding_AndScaleOnHardDrop()
    {
        WithLoadedConfigs(() =>
        {
            // Terrain with a cliff edge: solid columns 0..19 at row 12, open void at columns >= 20.
            var ledge = FlatFloor(widthTiles: 20, floorRow: 12);
            float floorY = 12f * Chunk.TileSize;

            // 1. Missed landing past a ledge: player descends near the cliff lip, slips into permissive
            //    StandingProbeSlack hover or grazes past without physical contact, then drops into void.
            var particlesFx = new ParticleSystem();
            var animFx = CreateAnimator("biped_rabbit");
            var motionFx = new MotionFxSystem(particlesFx, animFx, new List<CharacterAnimator>(), Scale);

            var particlesLocal = new ParticleSystem();
            var animLocal = CreateAnimator("biped_rabbit");
            var cosmetics = new CosmeticUpdateSystem(
                animLocal, new List<CharacterAnimator>(), new List<AnimationDocument>(),
                Scale, new Camera(), particlesLocal, new Trail(16, 0.2f), new AttackGlowSystem(animLocal, null, null, Scale));
            var noMotionCfg = new GameConfig { MotionParticles = false, RunAnimationSolver = false, MouseTrail = false };

            // Spawn airborne past the cliff lip at x = 20.45 tiles (body center over void, feet never touch top tread).
            var simMiss = new Simulation(ledge, new Vector2(20.45f * Chunk.TileSize, floorY - 50f));
            motionFx.Update(simMiss, Dt);
            cosmetics.Update(simMiss, noMotionCfg, Dt, Dt, Vector2.Zero, Vector2.Zero, simMiss.Player);
            Assert.Equal(0, particlesFx.Count);
            Assert.Equal(0, particlesLocal.Count);

            for (int f = 0; f < 45; f++)
            {
                simMiss.Step(new PlayerInput { Right = true });
                motionFx.Update(simMiss, Dt);
                cosmetics.Update(simMiss, noMotionCfg, Dt, Dt, Vector2.Zero, Vector2.Zero, simMiss.Player);
                Assert.False(MotionFxSystem.HasPhysicalGroundContact(simMiss.Player, ledge, Dt));
            }
            // SpeedLines (ParticleKind.Line) may spawn once free-fall exceeds 200 px/s,
            // but ZERO dust puffs (Glow/Square/Disc) may ever emit on a missed landing.
            var fxDustOnMiss = GetActiveParticles(particlesFx)
                .Where(p => p.Kind != ParticleKind.Line).ToList();
            Assert.Empty(fxDustOnMiss);
            Assert.Equal(0, particlesLocal.Count);

            // 2. Permissive hover check: StandingState above PreContactGap (e.g. gap = 6 px) must NOT count as physical contact.
            var flat = FlatFloor(widthTiles: 60, floorRow: 12);
            var simHover = new Simulation(flat, new Vector2(20f * Chunk.TileSize, floorY - PlayerCharacter.Radius));
            for (int f = 0; f < 30; f++) simHover.Step(default);
            Assert.True(simHover.Player.IsGrounded);
            Assert.True(MotionFxSystem.HasPhysicalGroundContact(simHover.Player, flat, Dt));
            simHover.Player.Body.Position = new Vector2(simHover.Player.Body.Position.X,
                floorY - 2f * PlayerCharacter.Radius - (GroundLocomotionDriver.PreContactGap + 4f));
            Assert.False(MotionFxSystem.HasPhysicalGroundContact(simHover.Player, flat, Dt));

            // 3. Real landing: hard 180px drop emits strictly more landing dust than a gentle 28px hop
            //    in BOTH MotionFxSystem AND CosmeticUpdateSystem fallback, and fires exactly once.
            int lightFx    = RunDropDustCount(flat, dropHeight: 28f,  useMotionFx: true,  out int lightBurstsFx);
            int hardFx     = RunDropDustCount(flat, dropHeight: 180f, useMotionFx: true,  out int hardBurstsFx);
            int lightLocal = RunDropDustCount(flat, dropHeight: 28f,  useMotionFx: false, out int lightBurstsLocal);
            int hardLocal  = RunDropDustCount(flat, dropHeight: 180f, useMotionFx: false, out int hardBurstsLocal);

            output.WriteLine($"dust counts: MotionFx light={lightFx} ({lightBurstsFx} bursts) hard={hardFx} ({hardBurstsFx} bursts) | Local light={lightLocal} ({lightBurstsLocal}) hard={hardLocal} ({hardBurstsLocal})");
            Assert.Equal(1, lightBurstsFx);
            Assert.Equal(1, hardBurstsFx);
            Assert.True(hardFx > lightFx, $"hard drop dust ({hardFx}) should exceed light drop ({lightFx})");
            Assert.Equal(1, lightBurstsLocal);
            Assert.Equal(1, hardBurstsLocal);
            Assert.True(hardLocal > lightLocal, $"hard drop local puff ({hardLocal}) should exceed light drop ({lightLocal})");
        });
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private int RunDropDustCount(ChunkMap terrain, float dropHeight, bool useMotionFx, out int burstFrames)
    {
        var spawn = new Vector2(20f * Chunk.TileSize, 12f * Chunk.TileSize - PlayerCharacter.Radius - dropHeight);
        var sim = new Simulation(terrain, spawn);
        var ps = new ParticleSystem();
        var anim = CreateAnimator("biped_rabbit");
        var fx = new MotionFxSystem(ps, anim, new List<CharacterAnimator>(), Scale);
        var cos = new CosmeticUpdateSystem(
            anim, new List<CharacterAnimator>(), new List<AnimationDocument>(),
            Scale, new Camera(), ps, new Trail(16, 0.2f), new AttackGlowSystem(anim, null, null, Scale));
        var cfg = new GameConfig { MotionParticles = false, RunAnimationSolver = false, MouseTrail = false };

        if (useMotionFx) fx.Update(sim, Dt);
        else cos.Update(sim, cfg, Dt, Dt, Vector2.Zero, Vector2.Zero, sim.Player);

        int emitted = 0;
        burstFrames = 0;
        static int DustCount(ParticleSystem s) => s.Active.ToArray().Count(p => p.Kind != ParticleKind.Line);
        int prevCount = DustCount(ps);
        for (int f = 0; f < 90; f++)
        {
            sim.Step(default);
            if (useMotionFx)
            {
                fx.Update(sim, Dt);
                int added = DustCount(ps) - prevCount;
                if (added > 0) { emitted += added; burstFrames++; }
                ps.Update(Dt);
                prevCount = DustCount(ps);
            }
            else
            {
                int before = DustCount(ps);
                cos.Update(sim, cfg, Dt, Dt, Vector2.Zero, Vector2.Zero, sim.Player);
                int added = DustCount(ps) - before;
                if (added > 0) { emitted += added; burstFrames++; }
            }
        }
        return emitted;
    }

    private static float LeadFootTipY(CharacterAnimator anim, Vector2 bodyPos, int facing)
    {
        int bone = anim.Skeleton.IndexOf("leg_r_lower");
        var root = Affine2.FromTRS(
            AttackGlowSystem.RigRoot(bodyPos, facing, anim, Scale), 0f, new Vector2(facing * Scale, Scale));
        var world = anim.Pose.ComputeWorld(root);
        return world[bone].TransformPoint(new Vector2(anim.Skeleton.Bones[bone].Length, 0f)).Y;
    }

    private static void StepAnimator(PlayerCharacter p, ChunkMap terrain, CharacterAnimator anim, SolverSurface[] surfaces)
    {
        int tc = TerrainSurfaces.Extract(terrain, anim, p.Body.Position, anim.DisplayFacing, Scale, surfaces, out bool near);
        anim.Update(CharacterAnimSample.From(p, Dt, surfaces, tc, near, terrain));
    }

    private static List<Particle> GetActiveParticles(ParticleSystem ps)
        => ps.Active.ToArray().ToList();

    private static void WithLoadedConfigs(Action body) => body();

    private static CharacterAnimator CreateAnimator(string rigName)
        => new(SkeletonExamples.Load(rigName), Scale, AnimationStore.LoadAll(StatesDir(rigName)));

    private static string StatesDir(string rig) => Path.Combine(RepoRoot(), "SkeletonStates", rig);

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "SkeletonStates", "biped_rabbit")))
            d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    private static ChunkMap FlatFloor(int widthTiles, int floorRow)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < 4; r++) sb.AppendLine(new string('X', widthTiles));
        return SimTerrain.FromAscii(sb.ToString(), originTileY: floorRow);
    }
}
