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

// Regression guards for causal animation continuity, gait phase liveness at slow/crouch
// speeds, authored loop integrity on biped_rabbit, world-root datum rebating + bone-stretch
// easing across clip switches, Regime A instant frame-0 combat hit cuts, run direction-reversal
// hysteresis, and 1-wide stair-climb knee clearance.
public class AnimSeamlessContinuityTests(ITestOutputHelper output)
{
    private const float Dt = Simulation.FixedDt;
    private const float Scale = Game1.SkeletonScale;
    private const float AnimatorStiffness = 20f;

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void CrouchWalk_AfterSettlingInStillCrouch_ResumesPhaseAdvanceAtCrouchSpeed(string rigName)
    {
        WithLoadedSolverConfig(() =>
        {
            var anim = CreateAnimator(rigName);
            var pos = Vector2.Zero;

            // Settle in a still crouch until the stopping policy parks in SupportedIdle.
            for (int f = 0; f < 40; f++)
            {
                anim.Update(new CharacterAnimSample(
                    pos, Vector2.Zero, +1, true, "CrouchedState", "", Dt, tag: AnimTag.Crouch));
            }

            Assert.Equal(AnimClip.CrouchWalk, anim.State.Clip);
            Assert.Equal(TimingState.SupportedIdle, anim.LastTiming.State);

            // Resume moving crouched at CrouchMaxWalkSpeed (30 px/s) for 60 frames.
            const float crouchSpeed = 30f;
            float totalPhase = 0f;
            for (int f = 0; f < 60; f++)
            {
                pos.X += crouchSpeed * Dt;
                anim.Update(new CharacterAnimSample(
                    pos, new Vector2(crouchSpeed, 0f), +1, true, "CrouchedState", "", Dt, tag: AnimTag.Crouch));
                totalPhase += anim.PhaseStep;
            }

            output.WriteLine($"{rigName}: state={anim.LastTiming.State} unwrappedPhase={totalPhase:F3}");
            Assert.Equal(AnimClip.CrouchWalk, anim.State.Clip);
            Assert.Equal(TimingState.Traveling, anim.LastTiming.State);
            Assert.True(totalPhase > 0.5f,
                $"{rigName} crouch-walk failed to resume phase advance from SupportedIdle (advanced {totalPhase:F3} cycles)");
        });
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void SlowWalk_AtTwentyFourPxPerSec_AdvancesPhaseContinuouslyWithoutStalling(string rigName)
    {
        WithLoadedSolverConfig(() =>
        {
            var floor = FlatFloor(widthTiles: 80, floorRow: 10);
            float groundY = 10f * Chunk.TileSize;
            var pos = new Vector2(64f, groundY - 2f * PlayerCharacter.Radius);
            var anim = CreateAnimator(rigName);
            var surfaces = new SolverSurface[SolveProblem.MaxSurfaces];

            void StepSample(float vx)
            {
                pos.X += vx * Dt;
                int sc = TerrainSurfaces.Extract(floor, anim, pos, +1, Scale, surfaces, out bool near);
                anim.Update(new CharacterAnimSample(
                    pos, new Vector2(vx, 0f), +1, true, "StandingState", "", Dt,
                    surfaces: surfaces, surfaceCount: sc, surfacesNear: near, chunks: floor));
            }

            // Settle at rest, then accelerate smoothly from 0 -> 24 px/s.
            for (int f = 0; f < 12; f++) StepSample(0f);
            Assert.Equal(AnimClip.Idle, anim.State.Clip);

            float[] ramp = { 6f, 12f, 18f, 24f };
            foreach (float vx in ramp) StepSample(vx);

            // Hold steady 24 px/s for 120 frames: must stay in Walk and advance monotonically every frame.
            const float walkSpeed = 24f;
            float prevPhase = anim.State.Phase;
            float totalPhase = 0f;
            int stalls = 0;
            for (int f = 0; f < 120; f++)
            {
                int prevLoopBacks = anim.LoopBackJumps;
                StepSample(walkSpeed);
                Assert.Equal(AnimClip.Walk, anim.State.Clip);
                Assert.Equal(TimingState.Traveling, anim.LastTiming.State);

                float step = anim.LoopBackJumps != prevLoopBacks
                    ? anim.PhaseStep
                    : UnwrapPhaseAdvance(prevPhase, anim.State.Phase);
                if (step <= 1e-4f || anim.PhaseStep <= 1e-4f) stalls++;
                totalPhase += anim.PhaseStep;
                prevPhase = anim.State.Phase;
            }

            output.WriteLine($"{rigName}: walk@24px/s totalPhase={totalPhase:F3} stalls={stalls}");
            Assert.Equal(0, stalls);
            Assert.True(totalPhase > 1.5f,
                $"{rigName} slow walk at 24 px/s under-paced ({totalPhase:F3} cycles over 2.0s)");
        });
    }

    [Theory]
    [InlineData("stairs")]
    [InlineData("walk")]
    [InlineData("walkback")]
    [InlineData("run")]
    [InlineData("crouchwalk")]
    [InlineData("stepup")]
    public void BipedRabbitClips_LoopGaits_HaveNoTwoPiWindups_ValidKneeBounds_AndMatchingStride(string clipName)
    {
        var skel = SkeletonExamples.Load("biped_rabbit");
        var doc = AnimationStore.LoadAll(StatesDir("biped_rabbit"))
            .Single(c => string.Equals(c.Name, clipName, StringComparison.OrdinalIgnoreCase));

        Assert.True(doc.Loop, $"{clipName} should be marked Loop=true");
        Assert.False(AnimationSampler.SeamMismatch(doc, out string? seamBone, out float seamDelta),
            $"{clipName}: seam mismatch on '{seamBone}' ({seamDelta:F4} rad)");

        // Guard against ±2π IK windups across consecutive keyframes (and across closed-seam endpoints).
        var poseA = skel.CreatePose();
        var poseB = skel.CreatePose();
        for (int k = 0; k < doc.Keyframes.Count - 1; k++)
        {
            PoseData.Apply(doc.Keyframes[k].Bones, poseA);
            PoseData.Apply(doc.Keyframes[k + 1].Bones, poseB);
            for (int b = 0; b < skel.Count; b++)
            {
                float rawDelta = MathF.Abs(poseB.Local[b].Rotation - poseA.Local[b].Rotation);
                Assert.True(rawDelta < 1.0f,
                    $"{clipName} key {k}->{k + 1} bone '{skel.Bones[b].Name}' raw rotation jump {rawDelta:F4} rad >= 1.0");
            }
        }

        if (doc.Keyframes[^1].Time >= 1f - 1e-3f)
        {
            PoseData.Apply(doc.Keyframes[0].Bones, poseA);
            PoseData.Apply(doc.Keyframes[^1].Bones, poseB);
            for (int b = 0; b < skel.Count; b++)
            {
                float rawSeam = MathF.Abs(poseB.Local[b].Rotation - poseA.Local[b].Rotation);
                Assert.True(rawSeam < 1e-3f,
                    $"{clipName} closed-seam bone '{skel.Bones[b].Name}' has raw branch offset {rawSeam:F4} rad");
            }
        }

        // Anatomical knee bounds across 32 C1 spline samples.
        int kneeL = skel.IndexOf("leg_l_lower");
        int kneeR = skel.IndexOf("leg_r_lower");
        Assert.True(kneeL >= 0 && kneeR >= 0);

        var sA = skel.CreatePose();
        var sB = skel.CreatePose();
        var sC = skel.CreatePose();
        var sD = skel.CreatePose();
        var sampled = skel.CreatePose();
        for (int s = 0; s < 32; s++)
        {
            float t = s / 32f;
            AnimationSampler.SampleSmooth(doc, t, sA, sB, sC, sD, sampled);
            Assert.InRange(sampled.Local[kneeL].Rotation, -0.02f, 3.06f);
            Assert.InRange(sampled.Local[kneeR].Rotation, -0.02f, 3.06f);
        }

        // Stride track compiles cleanly and agrees with authored BodyPath horizontal cycle displacement.
        Assert.True(ClipStrideTrack.TryCompile(doc, skel, out var gait, out string? compileErr), compileErr);
        Assert.NotNull(gait);
        Assert.True(gait.HasTravel, $"{clipName} compiled stride track has no travel");

        if (BodyPath.TryCycleDisplacement(doc, out var bodyDisp))
        {
            float strideDiff = MathF.Abs(bodyDisp.X - gait.CycleDisplacement.X);
            output.WriteLine($"{clipName}: bodyPath.X={bodyDisp.X:F3} gait.X={gait.CycleDisplacement.X:F3} diff={strideDiff:F4}");
            Assert.True(strideDiff <= 0.25f,
                $"{clipName}: BodyPath displacement X ({bodyDisp.X:F3}) disagrees with gait stride X ({gait.CycleDisplacement.X:F3})");
        }
    }

    [Fact]
    public void ClipSwitch_RebatesWorldRootOffset_AndEasesBoneStretch_WithoutTeleport()
    {
        WithLoadedSolverConfig(() =>
        {
            var clips = AnimationStore.LoadAll(StatesDir("biped_rabbit"));
            var skel = SkeletonExamples.Load("biped_rabbit");
            var anim = new CharacterAnimator(skel, Scale, clips);
            var crouchDoc = clips.Single(c => string.Equals(c.Type, nameof(AnimClip.CrouchWalk), StringComparison.OrdinalIgnoreCase));

            var floor = FlatFloor(widthTiles: 40, floorRow: 10);
            float groundY = 10f * Chunk.TileSize;
            var bodyPos = new Vector2(100f, groundY - 2f * PlayerCharacter.Radius);

            // Settle 20 frames in Idle so _haveEmitted and emitted stretch/angles are established.
            for (int f = 0; f < 20; f++)
            {
                anim.Update(new CharacterAnimSample(
                    bodyPos, Vector2.Zero, +1, true, "StandingState", "", Dt, chunks: floor));
            }
            Assert.Equal(AnimClip.Idle, anim.State.Clip);
            Assert.True(anim.TryComReference(out var comBefore));

            Vector2 rootBefore = AttackGlowSystem.RigRoot(bodyPos, anim.DisplayFacing, anim, Scale);
            var txBefore = new float[anim.Skeleton.Count];
            for (int i = 0; i < txBefore.Length; i++)
                txBefore[i] = anim.Pose.Local[i].Translation.X;

            // Quiet switch to CrouchWalk on the very next frame with bodyPos unchanged.
            anim.Update(new CharacterAnimSample(
                bodyPos, Vector2.Zero, +1, true, "CrouchedState", "", Dt, tag: AnimTag.Crouch, chunks: floor));
            Assert.Equal(AnimClip.CrouchWalk, anim.State.Clip);
            Assert.True(anim.TryComReference(out var comAfter));

            Vector2 rawDatumBefore = BodyPath.RootOffset(comBefore, anim.DisplayFacing, Scale);
            Vector2 rawDatumAfter = BodyPath.RootOffset(comAfter, anim.DisplayFacing, Scale);
            float rawDatumDiff = (rawDatumAfter - rawDatumBefore).Length();

            Vector2 rootAfter = AttackGlowSystem.RigRoot(bodyPos, anim.DisplayFacing, anim, Scale);
            float rootJump = (rootAfter - rootBefore).Length();

            output.WriteLine($"Idle->CrouchWalk rawComDiff={rawDatumDiff:F3}px worldRootJump={rootJump:F3}px");
            Assert.True(rawDatumDiff > 6f, $"expected a substantial standing->crouched raw com datum shift, got {rawDatumDiff:F3}px");
            Assert.True(rootJump < 2.5f && rootJump < 0.4f * rawDatumDiff,
                $"world root teleported {rootJump:F3}px on clip switch (raw com datum diff {rawDatumDiff:F3}px)");

            // Verify per-bone Local[i].Translation.X eases by b = 1 - exp(-Stiffness * dt) instead of snapping to raw keyframe stretch.
            var kfA = anim.Skeleton.CreatePose();
            var kfB = anim.Skeleton.CreatePose();
            var kfC = anim.Skeleton.CreatePose();
            var kfD = anim.Skeleton.CreatePose();
            var rawPose = anim.Skeleton.CreatePose();
            AnimationSampler.SampleSmooth(crouchDoc, anim.State.Phase, kfA, kfB, kfC, kfD, rawPose);

            float expectedEaseB = 1f - MathF.Exp(-AnimatorStiffness * Dt);
            float maxRawStretchGap = 0f;
            for (int i = 0; i < anim.Skeleton.Count; i++)
            {
                float rawGap = rawPose.Local[i].Translation.X - txBefore[i];
                float actualStep = anim.Pose.Local[i].Translation.X - txBefore[i];
                maxRawStretchGap = MathF.Max(maxRawStretchGap, MathF.Abs(rawGap));
                Assert.True(MathF.Abs(actualStep - expectedEaseB * rawGap) < 1e-3f,
                    $"bone '{anim.Skeleton.Bones[i].Name}' Translation.X stepped {actualStep:F4} instead of eased {expectedEaseB * rawGap:F4} (raw gap {rawGap:F4})");
            }
            Assert.True(maxRawStretchGap > 1.0f,
                $"expected Idle->CrouchWalk to exercise a nontrivial bone-stretch gap, max was {maxRawStretchGap:F4}");
        });
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void CombatFreshHit_SnapsToHitstunPoseOnFrameZero_WithZeroSmoothingLag(string rigName)
    {
        WithLoadedSolverConfig(() =>
        {
            var clips = AnimationStore.LoadAll(StatesDir(rigName));
            var baseSkel = SkeletonExamples.Load(rigName);
            var anim = new CharacterAnimator(baseSkel, Scale, clips);
            var hitDoc = clips.Single(c => string.Equals(c.Type, nameof(AnimClip.Hitstun), StringComparison.OrdinalIgnoreCase));

            // Settle in upright Idle so _thetaEmitted holds a distinct standing pose.
            for (int f = 0; f < 20; f++)
            {
                anim.Update(new CharacterAnimSample(
                    Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "", Dt));
            }
            Assert.Equal(AnimClip.Idle, anim.State.Clip);

            // Regime A fresh combat hit on frame 0 (hitstop frozen).
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "", Dt,
                knockback: true, hitRecoil: true, lastHitFrame: 10, hitstopFrozen: true));

            Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
            Assert.Equal(0f, anim.State.ClipTime, 4);

            var kfA = anim.Skeleton.CreatePose();
            var kfB = anim.Skeleton.CreatePose();
            var kfC = anim.Skeleton.CreatePose();
            var kfD = anim.Skeleton.CreatePose();
            var expectedT0 = anim.Skeleton.CreatePose();
            AnimationSampler.SampleSmooth(hitDoc, 0f, kfA, kfB, kfC, kfD, expectedT0);

            float worstErr = 0f;
            for (int i = 0; i < anim.Skeleton.Count; i++)
            {
                if (anim.Skeleton.Bones[i].Driver != null) continue;
                float err = MathF.Abs(MathHelper.WrapAngle(anim.Pose.Local[i].Rotation - expectedT0.Local[i].Rotation));
                worstErr = MathF.Max(worstErr, err);
                Assert.True(err <= 0.02f,
                    $"{rigName} bone '{anim.Skeleton.Bones[i].Name}' lagged on fresh hit frame 0: emitted={anim.Pose.Local[i].Rotation:F4} expected={expectedT0.Local[i].Rotation:F4} err={err:F4} rad");
            }
            output.WriteLine($"{rigName}: fresh hit frame-0 max rotation error = {worstErr:F5} rad");
        });
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void DirectionReversal_FromFullRun_CommitsWithoutRunStopOrWalkChatter(string rigName)
    {
        WithLoadedSolverConfig(() =>
        {
            var terrain = FlatFloor(widthTiles: 140, floorRow: 12);
            var spawn = new Vector2(30f * Chunk.TileSize, 12f * Chunk.TileSize - PlayerCharacter.Radius);
            var sim = new Simulation(terrain, spawn);
            var anim = CreateAnimator(rigName);
            var surfaces = new SolverSurface[SolveProblem.MaxSurfaces];
            var predictor = new LatticePathSampler();

            void StepSim(PlayerInput input)
            {
                sim.Step(input);
                int tc = TerrainSurfaces.Extract(
                    terrain, anim, sim.Player.Body.Position, anim.DisplayFacing, Scale, surfaces, out bool near);
                predictor.Bind(sim.Player);
                anim.Update(CharacterAnimSample.From(
                    sim.Player, Dt, surfaces, tc, near, terrain, predictor.PredictAt));
            }

            // Accelerate into a steady full Run to the right for 120 frames.
            for (int f = 0; f < 120; f++)
                StepSim(new PlayerInput { Right = true });
            Assert.Equal(AnimClip.Run, anim.State.Clip);

            // Reverse input to Left for 90 frames and audit base-clip transitions.
            AnimClip prevClip = anim.State.Clip;
            int transitions = 0;
            var sequence = new List<AnimClip> { prevClip };
            for (int f = 0; f < 90; f++)
            {
                StepSim(new PlayerInput { Left = true });
                AnimClip cur = anim.State.Clip;
                Assert.NotEqual(AnimClip.RunStop, cur);
                if (cur != prevClip)
                {
                    transitions++;
                    sequence.Add(cur);
                    prevClip = cur;
                }
            }

            string seqText = string.Join(" -> ", sequence);
            output.WriteLine($"{rigName} reversal sequence ({transitions} transitions): {seqText}");
            Assert.True(transitions <= 2,
                $"{rigName} chattered across run direction reversal ({transitions} transitions): {seqText}");
            Assert.Equal(AnimClip.Run, anim.State.Clip);
            Assert.Equal(-1, sim.Player.Facing);
        });
    }

    [Fact]
    public void StairAscent_1WideFlight_KeepsKneesOutOfRisers_AndExitsCleanlyToRun()
    {
        WithLoadedSolverConfig(() =>
        {
            var terrain = Staircase1Wide(steps: 10);
            var spawn = new Vector2(1.5f * Chunk.TileSize, 15f * Chunk.TileSize - PlayerCharacter.Radius);
            var sim = new Simulation(terrain, spawn);
            var anim = CreateAnimator("biped_rabbit");
            var surfaces = new SolverSurface[SolveProblem.MaxSurfaces];
            var predictor = new LatticePathSampler();

            int kneeL = anim.Skeleton.IndexOf("leg_l_upper");
            int kneeR = anim.Skeleton.IndexOf("leg_r_upper");
            Assert.True(kneeL >= 0 && kneeR >= 0);

            var prevRot = new float[anim.Skeleton.Count];
            int stairFrames = 0;
            bool sawPlateauRun = false;
            bool reenteredStairsAfterPlateauRun = false;
            float worstRotStep = 0f;
            string worstRotInfo = "";
            float worstKneeDepth = 0f;
            string worstKneeInfo = "";

            for (int f = 0; f < 280; f++)
            {
                sim.Step(new PlayerInput { Right = true });
                Vector2 bodyPos = sim.Player.Body.Position;
                int tc = TerrainSurfaces.Extract(
                    terrain, anim, bodyPos, anim.DisplayFacing, Scale, surfaces, out bool near);
                predictor.Bind(sim.Player);
                var sample = CharacterAnimSample.From(
                    sim.Player, Dt, surfaces, tc, near, terrain, predictor.PredictAt);
                anim.Update(sample);

                if (anim.State.Clip == AnimClip.Stairs)
                    stairFrames++;

                if (stairFrames > 0 && bodyPos.X > 18.5f * Chunk.TileSize && anim.State.Clip == AnimClip.Run)
                    sawPlateauRun = true;
                else if (sawPlateauRun && anim.State.Clip is AnimClip.Stairs or AnimClip.StepUp)
                    reenteredStairsAfterPlateauRun = true;

                if (f > 0)
                {
                    for (int i = 0; i < anim.Skeleton.Count; i++)
                    {
                        float dRot = MathF.Abs(anim.Pose.Local[i].Rotation - prevRot[i]);
                        if (dRot > worstRotStep)
                        {
                            worstRotStep = dRot;
                            worstRotInfo = $"frame {f} bone '{anim.Skeleton.Bones[i].Name}' clip={anim.State.Clip}";
                        }
                    }
                }
                for (int i = 0; i < anim.Skeleton.Count; i++)
                    prevRot[i] = anim.Pose.Local[i].Rotation;

                int dir = anim.DisplayFacing == 0 ? 1 : anim.DisplayFacing;
                Vector2 root = AttackGlowSystem.RigRoot(bodyPos, dir, anim, Scale);
                var world = anim.Pose.ComputeWorld(Affine2.FromTRS(root, 0f, new Vector2(dir * Scale, Scale)));

                float depthL = MinExitDepth2D(terrain, world[kneeL].Translation);
                if (depthL > worstKneeDepth)
                {
                    worstKneeDepth = depthL;
                    worstKneeInfo = $"frame {f} leg_l_upper at {world[kneeL].Translation} clip={anim.State.Clip}";
                }
                float depthR = MinExitDepth2D(terrain, world[kneeR].Translation);
                if (depthR > worstKneeDepth)
                {
                    worstKneeDepth = depthR;
                    worstKneeInfo = $"frame {f} leg_r_upper at {world[kneeR].Translation} clip={anim.State.Clip}";
                }
            }

            output.WriteLine($"stairsFrames={stairFrames} worstRotStep={worstRotStep:F3} ({worstRotInfo}) worstKneeDepth={worstKneeDepth:F3}px ({worstKneeInfo}) finalClip={anim.State.Clip}");
            Assert.True(stairFrames > 15, $"expected AnimClip.Stairs on 10-step 1-wide flight, saw only {stairFrames} frames");
            Assert.True(worstRotStep <= 1.2f,
                $"single-frame bone rotation jump {worstRotStep:F3} rad > 1.2 ({worstRotInfo})");
            Assert.True(worstKneeDepth <= 2.5f,
                $"knee buried {worstKneeDepth:F3}px > 2.5px into solid stair tiles ({worstKneeInfo})");
            Assert.True(sawPlateauRun,
                $"never exited cleanly to AnimClip.Run on the top plateau (final clip {anim.State.Clip}, x={sim.Player.Body.Position.X:F1})");
            Assert.False(reenteredStairsAfterPlateauRun,
                "re-entered stair clip after already reaching Run on the flat top plateau");
        });
    }

    // --- helpers -------------------------------------------------------------

    private static float UnwrapPhaseAdvance(float prevPhase, float curPhase)
    {
        float d = curPhase - prevPhase;
        if (d < -0.5f) d += 1f;
        return d;
    }

    // Exact 2D Euclidean minimum exit distance (px) from `pt` out of the solid-tile union
    // to the nearest open cell (handling flat treads, vertical risers, convex lips, and
    // diagonal concave inner stair corners alike).
    private static float MinExitDepth2D(ChunkMap chunks, Vector2 pt)
    {
        const int ts = Chunk.TileSize;
        int gx = (int)MathF.Floor(pt.X / ts);
        int gy = (int)MathF.Floor(pt.Y / ts);
        if (chunks.GetCellState(gx, gy) != TileState.Solid) return 0f;

        float bestSq = float.MaxValue;
        for (int dy = -4; dy <= 4; dy++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int nx = gx + dx, ny = gy + dy;
                if (chunks.GetCellState(nx, ny) == TileState.Solid) continue;
                float cx = Math.Clamp(pt.X, nx * ts, (nx + 1) * ts);
                float cy = Math.Clamp(pt.Y, ny * ts, (ny + 1) * ts);
                float d2 = (pt.X - cx) * (pt.X - cx) + (pt.Y - cy) * (pt.Y - cy);
                if (d2 < bestSq) bestSq = d2;
            }
        }
        return bestSq < float.MaxValue ? MathF.Sqrt(bestSq) : 4f * ts;
    }

    private static ChunkMap FlatFloor(int widthTiles = 100, int floorRow = 10)
    {
        int heightTiles = floorRow + 6;
        var sb = new StringBuilder();
        for (int r = 0; r < heightTiles; r++)
        {
            sb.Append(new string(r >= floorRow ? 'X' : 'O', widthTiles));
            if (r < heightTiles - 1) sb.Append('\n');
        }
        return SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
    }

    // 10-step 1-wide 45° staircase: 8-tile flat approach runway (x=0..7), risers x=8..17,
    // and a long flat plateau at the top (x=17..59, top row = 5).
    private static ChunkMap Staircase1Wide(int steps = 10)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < 22; r++)
        {
            for (int c = 0; c < 60; c++)
            {
                int top = 15 - Math.Clamp(c - 7, 0, steps);
                sb.Append(r >= top ? 'X' : 'O');
            }
            if (r < 21) sb.Append('\n');
        }
        return SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
    }

    private static CharacterAnimator CreateAnimator(string rigName)
        => new(SkeletonExamples.Load(rigName), Scale, AnimationStore.LoadAll(StatesDir(rigName)));

    private static void WithLoadedSolverConfig(Action body) => body();

    private static string StatesDir(string rigName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string path = Path.Combine(dir.FullName, "SkeletonStates", rigName);
            if (Directory.Exists(path)) return path;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException($"SkeletonStates/{rigName} not found from {AppContext.BaseDirectory}");
    }
}
