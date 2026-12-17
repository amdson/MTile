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

// Integration and authoring-contract guards for the new swimming, terrain-surf, sustained-stun,
// stair-descent, low-ceiling run, and walk-pivot animation clips and drivers on both rigs.
public class NewClipsIntegrationTests(ITestOutputHelper output)
{
    private const float Dt = Simulation.FixedDt;
    private const float Scale = Game1.SkeletonScale;

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void NewClips_HaveCleanLoopSeams_AndValidJointAngles(string rig)
    {
        var skel = SkeletonExamples.Load(rig);
        var allClips = AnimationStore.LoadAll(StatesDir(rig));

        string[] loopingTypes =
        {
            nameof(AnimClip.SwimTread),
            nameof(AnimClip.SwimStroke),
            nameof(AnimClip.TerrainSurf),
            nameof(AnimClip.StairsDown),
            nameof(AnimClip.Stunned),
            nameof(AnimClip.TrunkSlide),
            "LowRun",
        };
        string[] allNewTypes = loopingTypes.Append("WalkPivot").ToArray();

        var byType = new Dictionary<string, AnimationDocument>(StringComparer.OrdinalIgnoreCase);
        foreach (string type in allNewTypes)
        {
            var doc = allClips.FirstOrDefault(c => string.Equals(c.Type, type, StringComparison.OrdinalIgnoreCase));
            Assert.True(doc != null, $"[{rig}] missing authored clip with Type='{type}'");
            byType[type] = doc!;
        }

        foreach (string loopType in loopingTypes)
        {
            var doc = byType[loopType];
            Assert.True(doc.Loop, $"[{rig}] {loopType} must have Loop=true");
            Assert.False(AnimationSampler.SeamMismatch(doc, out string? seamBone, out float seamDelta),
                $"[{rig}] {loopType}: seam mismatch on '{seamBone}' ({seamDelta:F4} rad)");
            Assert.True(AnimationSampler.IsCyclic(doc),
                $"[{rig}] {loopType}: expected AnimationSampler.IsCyclic == true");
        }

        var walkPivot = byType["WalkPivot"];
        Assert.True(walkPivot.FlipAt.HasValue, $"[{rig}] WalkPivot.FlipAt must be authored");
        Assert.InRange(walkPivot.FlipAt!.Value, 0.05f, 0.95f);

        int kneeL = skel.IndexOf("leg_l_lower");
        int kneeR = skel.IndexOf("leg_r_lower");
        Assert.True(kneeL >= 0 && kneeR >= 0);

        var poseA = skel.CreatePose();
        var poseB = skel.CreatePose();
        foreach (string type in allNewTypes)
        {
            var doc = byType[type];
            Assert.True(doc.Keyframes.Count >= 2, $"[{rig}] {type} must have at least 2 keyframes");

            for (int k = 0; k < doc.Keyframes.Count; k++)
            {
                PoseData.Apply(doc.Keyframes[k].Bones, poseA);
                Assert.InRange(poseA.Local[kneeL].Rotation, 0f, 3.05f);
                Assert.InRange(poseA.Local[kneeR].Rotation, 0f, 3.05f);

                if (k < doc.Keyframes.Count - 1)
                {
                    PoseData.Apply(doc.Keyframes[k + 1].Bones, poseB);
                    for (int b = 0; b < skel.Count; b++)
                    {
                        float jump = MathF.Abs(poseB.Local[b].Rotation - poseA.Local[b].Rotation);
                        Assert.True(jump < MathF.PI,
                            $"[{rig}] {type} key {k}->{k + 1} bone '{skel.Bones[b].Name}' rotation jump {jump:F4} rad >= pi");
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void SwimDriver_SelectsTreadAtRest_AndStrokeWhenMoving(string rig)
    {
        var anim = CreateAnimator(rig);
        var pos = Vector2.Zero;

        void StepSwim(Vector2 velocity, int frames = 6)
        {
            for (int f = 0; f < frames; f++)
            {
                pos += velocity * Dt;
                anim.Update(new CharacterAnimSample(
                    pos, velocity, +1, grounded: false, "SwimmingState", "", Dt, tag: AnimTag.Swimming));
                AssertFinitePose(anim, rig);
            }
        }

        float midSpeed = 0.5f * (SwimDriver.StrokeExitSpeed + SwimDriver.StrokeEnterSpeed);
        Assert.True(midSpeed > SwimDriver.StrokeExitSpeed && midSpeed < SwimDriver.StrokeEnterSpeed);

        // Near rest in water (speed < StrokeEnterSpeed) -> SwimTread.
        StepSwim(new Vector2(0f, 2f));
        Assert.Equal(AnimClip.SwimTread, anim.State.Clip);

        // Gentle drift strictly inside hysteresis band (StrokeExitSpeed < midSpeed < StrokeEnterSpeed)
        // from SwimTread -> stays on SwimTread until StrokeEnterSpeed is exceeded.
        StepSwim(new Vector2(midSpeed, 0f));
        Assert.Equal(AnimClip.SwimTread, anim.State.Clip);

        // Active swimming stroke (speed ~ 31 > StrokeEnterSpeed) -> SwimStroke.
        StepSwim(new Vector2(30f, -8f));
        Assert.Equal(AnimClip.SwimStroke, anim.State.Clip);

        // Coasting strictly inside hysteresis band (StrokeExitSpeed < midSpeed < StrokeEnterSpeed)
        // from SwimStroke -> holds SwimStroke.
        StepSwim(new Vector2(midSpeed, 0f));
        Assert.Equal(AnimClip.SwimStroke, anim.State.Clip);

        // Drops below StrokeExitSpeed -> returns cleanly to SwimTread.
        StepSwim(new Vector2(4f, 0f));
        Assert.Equal(AnimClip.SwimTread, anim.State.Clip);
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void TerrainSurf_SelectsSurfClip_OnTerrainCarriedTag(string rig)
    {
        Assert.Equal(AnimTag.TerrainSurf, new TerrainCarriedState().AnimationTag);
        Assert.Equal(AnimTag.Swimming, new SwimmingState().AnimationTag);

        var anim = CreateAnimator(rig);
        var pos = Vector2.Zero;
        var vel = new Vector2(110f, -65f);

        for (int f = 0; f < 12; f++)
        {
            pos += vel * Dt;
            anim.Update(new CharacterAnimSample(
                pos, vel, +1, grounded: false, "TerrainCarriedState", "", Dt, tag: AnimTag.TerrainSurf));
            Assert.Equal(AnimClip.TerrainSurf, anim.State.Clip);
            AssertFinitePose(anim, rig);
        }
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void StunnedDriver_SnapsToHitstunOnImpact_ThenLoopsStunned(string rig)
    {
        var anim = CreateAnimator(rig);

        // Establish normal standing history first so stun entry is an authentic edge.
        for (int f = 0; f < 2; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, grounded: true, "StandingState", "", Dt));
        }
        Assert.Equal(AnimClip.Idle, anim.State.Clip);

        // Opening 6 frames (0.10s < ImpactFlinchWindow = 0.24s) play the crisp Hitstun impact flinch.
        for (int f = 0; f < 6; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, grounded: true, "StunnedState", "", Dt, tag: AnimTag.Stunned));
            Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
            AssertFinitePose(anim, rig);
        }

        // Advance past 0.30s total stunned time (18 more frames -> 24 frames = 0.40s >= 0.24s) -> loops Stunned.
        for (int f = 0; f < 18; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, grounded: true, "StunnedState", "", Dt, tag: AnimTag.Stunned));
            AssertFinitePose(anim, rig);
        }
        Assert.Equal(AnimClip.Stunned, anim.State.Clip);
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void StairsDown_AuthoredCycle_AdvancesDownhill_AndPlaysOnDescent(string rig)
    {
        var stairsDownDoc = AnimationStore.LoadAll(StatesDir(rig))
            .Single(c => string.Equals(c.Type, nameof(AnimClip.StairsDown), StringComparison.OrdinalIgnoreCase));

        Assert.True(BodyPath.TryCycleDisplacement(stairsDownDoc, out var d),
            $"[{rig}] StairsDown must author a body_path cycle displacement");
        output.WriteLine($"{rig} StairsDown cycle displacement: D=({d.X:F2}, {d.Y:F2})");
        Assert.True(d.X > 15f, $"[{rig}] expected forward StairsDown D.X > 15, got {d.X:F3}");
        Assert.True(d.Y > 15f, $"[{rig}] expected downward StairsDown D.Y > 15, got {d.Y:F3}");

        var terrain = StaircaseDescent1Wide(steps: 6);
        var spawn = new Vector2(3.5f * Chunk.TileSize, 5f * Chunk.TileSize - PlayerCharacter.Radius);
        var sim = new Simulation(terrain, spawn);
        var anim = CreateAnimator(rig);
        var surfaces = new SolverSurface[SolveProblem.MaxSurfaces];
        var predictor = new LatticePathSampler();

        int stairsDownFrames = 0;
        float totalDeltaPhase = 0f;
        for (int f = 0; f < 220; f++)
        {
            sim.Step(new PlayerInput { Right = true });
            Vector2 bodyPos = sim.Player.Body.Position;
            int tc = TerrainSurfaces.Extract(
                terrain, anim, bodyPos, anim.DisplayFacing, Scale, surfaces, out bool near);
            predictor.Bind(sim.Player);
            var sample = CharacterAnimSample.From(
                sim.Player, Dt, surfaces, tc, near, terrain, predictor.PredictAt);
            anim.Update(sample);
            AssertFinitePose(anim, rig);

            if (anim.State.Clip == AnimClip.StairsDown)
            {
                stairsDownFrames++;
                Assert.True(anim.LastTiming.DeltaPhase >= 0f,
                    $"[{rig}] frame {f}: negative StairsDown DeltaPhase {anim.LastTiming.DeltaPhase:F5}");
                totalDeltaPhase += anim.LastTiming.DeltaPhase;
            }
        }

        output.WriteLine($"{rig} stair descent: stairsDownFrames={stairsDownFrames} totalDeltaPhase={totalDeltaPhase:F3}");
        Assert.True(stairsDownFrames > 5,
            $"[{rig}] expected AnimClip.StairsDown during 6-step 1-wide descent, saw {stairsDownFrames} frames");
        Assert.True(totalDeltaPhase > 0.15f,
            $"[{rig}] expected positive cumulative phase advance on descent, got {totalDeltaPhase:F4}");
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void LowRun_And_WalkPivot_OverlaysEngageCleanly(string rig)
    {
        // 1. LowRun overlay under lowCeiling: pitches chest forward (closer to 0 than upright ~ -1.57)
        //    and lowers the rendered head tip (+Y is down).
        var animNormal = CreateAnimator(rig);
        var animLow = CreateAnimator(rig);
        var runPos = Vector2.Zero;
        var runVel = new Vector2(55f, 0f);

        for (int f = 0; f < 30; f++)
        {
            runPos += runVel * Dt;
            animNormal.Update(new CharacterAnimSample(
                runPos, runVel, +1, grounded: true, "StandingState", "", Dt, lowCeiling: false));
            animLow.Update(new CharacterAnimSample(
                runPos, runVel, +1, grounded: true, "StandingState", "", Dt, lowCeiling: true));
        }

        int chestIdx = animLow.Skeleton.IndexOf("chest");
        int headIdx = animLow.Skeleton.IndexOf("head");
        Assert.True(chestIdx >= 0 && headIdx >= 0);

        float chestNormal = MathHelper.WrapAngle(animNormal.Pose.Local[chestIdx].Rotation);
        float chestLow = MathHelper.WrapAngle(animLow.Pose.Local[chestIdx].Rotation);

        Vector2 rootNormal = AttackGlowSystem.RigRoot(runPos, +1, animNormal, Scale);
        Vector2 rootLow = AttackGlowSystem.RigRoot(runPos, +1, animLow, Scale);
        var worldNormal = animNormal.Pose.ComputeWorld(Affine2.FromTRS(rootNormal, 0f, new Vector2(Scale, Scale)));
        var worldLow = animLow.Pose.ComputeWorld(Affine2.FromTRS(rootLow, 0f, new Vector2(Scale, Scale)));
        float headYNormal = worldNormal[headIdx].Translation.Y;
        float headYLow = worldLow[headIdx].Translation.Y;

        output.WriteLine($"{rig} LowRun: chest normal={chestNormal:F3} low={chestLow:F3} | headY normal={headYNormal:F2} low={headYLow:F2}");
        Assert.True(chestLow > chestNormal + 0.15f,
            $"[{rig}] expected LowRun chest ({chestLow:F3} rad) pitched forward of normal run ({chestNormal:F3} rad)");
        Assert.True(headYLow > headYNormal + 1.0f,
            $"[{rig}] expected LowRun head tip lower (+Y down: {headYLow:F2} > {headYNormal:F2})");

        // 2. WalkPivot overlay on grounded walk reversal: (22, 0), Facing +1 -> (-22, 0), Facing -1.
        var animWalk = CreateAnimator(rig);
        var walkPos = Vector2.Zero;
        for (int f = 0; f < 20; f++)
        {
            walkPos.X += 22f * Dt;
            animWalk.Update(new CharacterAnimSample(
                walkPos, new Vector2(22f, 0f), +1, grounded: true, "StandingState", "", Dt));
        }
        Assert.Equal(AnimClip.Walk, animWalk.State.Clip);
        Assert.Equal(+1, animWalk.DisplayFacing);
        Assert.Equal(1f, animWalk.TurnScale, 3);

        float minTurnScaleAtNewFacing = 1f;
        for (int f = 0; f < 16; f++)
        {
            walkPos.X -= 22f * Dt;
            animWalk.Update(new CharacterAnimSample(
                walkPos, new Vector2(-22f, 0f), -1, grounded: true, "StandingState", "", Dt));
            AssertFinitePose(animWalk, rig);
            if (animWalk.DisplayFacing == -1)
                minTurnScaleAtNewFacing = MathF.Min(minTurnScaleAtNewFacing, animWalk.TurnScale);
        }

        output.WriteLine($"{rig} WalkPivot: minTurnScale(DisplayFacing=-1)={minTurnScaleAtNewFacing:F3} finalFacing={animWalk.DisplayFacing}");
        Assert.True(minTurnScaleAtNewFacing < 1f,
            $"[{rig}] expected TurnScale < 1 during WalkPivot window with DisplayFacing == -1, min was {minTurnScaleAtNewFacing:F3}");
        Assert.Equal(-1, animWalk.DisplayFacing);
    }

    // --- helpers -------------------------------------------------------------

    // Top plateau x=0..9 (top=5), 6 descending 1-wide 45° steps x=10..15 (top=6..11), bottom runway x=16..47 (top=11).
    private static ChunkMap StaircaseDescent1Wide(int steps = 6)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < 18; r++)
        {
            for (int c = 0; c < 48; c++)
            {
                int top = 5 + Math.Clamp(c - 9, 0, steps);
                sb.Append(r >= top ? 'X' : 'O');
            }
            if (r < 17) sb.Append('\n');
        }
        return SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
    }

    private static void AssertFinitePose(CharacterAnimator anim, string rig)
    {
        Assert.True(float.IsFinite(anim.State.Phase), $"[{rig}] non-finite Phase");
        Assert.True(float.IsFinite(anim.VerticalOffset) && float.IsFinite(anim.HorizontalOffset),
            $"[{rig}] non-finite root offset");
        for (int i = 0; i < anim.Skeleton.Count; i++)
        {
            var tr = anim.Pose.Local[i];
            Assert.True(
                float.IsFinite(tr.Rotation)
                && float.IsFinite(tr.Translation.X) && float.IsFinite(tr.Translation.Y)
                && float.IsFinite(tr.Scale.X) && float.IsFinite(tr.Scale.Y),
                $"[{rig}] non-finite transform on bone '{anim.Skeleton.Bones[i].Name}'");
        }
    }

    private static CharacterAnimator CreateAnimator(string rigName)
        => new(SkeletonExamples.Load(rigName), Scale, AnimationStore.LoadAll(StatesDir(rigName)));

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
