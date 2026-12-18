using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;

namespace MTile.Tests;

// Guards the low-priority building animation overlay (BlockPaintAction / plain BlockPlaceAction),
// its authored cyclic clips on both rigs, cursor aim exposure, and yielding to higher-priority
// movement animations, movement overlays, combat actions, and seed planting.
public class BuildAnimationTests
{
    private const float Dt    = Simulation.FixedDt;
    private const float Scale = Game1.SkeletonScale;

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void BuildClips_HaveCleanCyclicSeams_ValidJoints_AndCursorAim(string rig)
    {
        var skel = SkeletonExamples.Load(rig);
        var clips = AnimationStore.LoadAll(StatesDir(rig));

        int kneeL = skel.IndexOf("leg_l_lower");
        int kneeR = skel.IndexOf("leg_r_lower");
        int armRU = skel.IndexOf("arm_r_upper");
        int armRL = skel.IndexOf("arm_r_lower");
        Assert.True(kneeL >= 0 && kneeR >= 0 && armRU >= 0 && armRL >= 0);

        var poseA = skel.CreatePose();
        var poseB = skel.CreatePose();

        foreach (string actionType in new[] { "BlockPaintAction", "BlockPlaceAction" })
        {
            var doc = clips.FirstOrDefault(c => string.Equals(c.Type, actionType, StringComparison.Ordinal));
            Assert.True(doc != null, $"[{rig}] missing authored clip with Type='{actionType}'");
            Assert.True(doc!.Loop, $"[{rig}] {actionType} must have Loop=true");
            Assert.Equal(AnimRegion.UpperBody, doc.Region);
            Assert.Equal(0f, doc.OffRegionWeight, 4);
            Assert.Equal("chest", doc.AimFrom);
            Assert.Equal("arm_r_lower", doc.AimTo);
            Assert.True(doc.Keyframes.Count >= 3, $"[{rig}] {actionType} needs at least 3 keyframes for cyclic playback");
            Assert.False(AnimationSampler.SeamMismatch(doc, out string? seamBone, out float seamDelta),
                $"[{rig}] {actionType}: seam mismatch on '{seamBone}' ({seamDelta:F4} rad)");
            Assert.True(AnimationSampler.IsCyclic(doc),
                $"[{rig}] {actionType}: expected AnimationSampler.IsCyclic == true");

            // Exact loop seam match between keyframe 0 and final keyframe across every rig bone.
            PoseData.Apply(doc.Keyframes[0].Bones, poseA);
            PoseData.Apply(doc.Keyframes[^1].Bones, poseB);
            for (int b = 0; b < skel.Count; b++)
            {
                float d = MathF.Abs(MathHelper.WrapAngle(poseB.Local[b].Rotation - poseA.Local[b].Rotation));
                Assert.True(d < 1e-4f,
                    $"[{rig}] {actionType} seam mismatch on '{skel.Bones[b].Name}': {d:F5} rad");
            }

            float minArmU = float.MaxValue, maxArmU = float.MinValue;
            float minArmL = float.MaxValue, maxArmL = float.MinValue;
            for (int k = 0; k < doc.Keyframes.Count; k++)
            {
                foreach (var entry in doc.Keyframes[k].Bones)
                {
                    Assert.True(skel.IndexOf(entry.Bone) >= 0,
                        $"[{rig}] {actionType} key {k}: unknown bone '{entry.Bone}'");
                    Assert.True(float.IsFinite(entry.Rotation),
                        $"[{rig}] {actionType} key {k}: non-finite rotation on '{entry.Bone}'");
                }

                PoseData.Apply(doc.Keyframes[k].Bones, poseA);
                Assert.InRange(poseA.Local[kneeL].Rotation, 0f, 3.05f);
                Assert.InRange(poseA.Local[kneeR].Rotation, 0f, 3.05f);

                minArmU = MathF.Min(minArmU, poseA.Local[armRU].Rotation);
                maxArmU = MathF.Max(maxArmU, poseA.Local[armRU].Rotation);
                minArmL = MathF.Min(minArmL, poseA.Local[armRL].Rotation);
                maxArmL = MathF.Max(maxArmL, poseA.Local[armRL].Rotation);

                if (k < doc.Keyframes.Count - 1)
                {
                    PoseData.Apply(doc.Keyframes[k + 1].Bones, poseB);
                    for (int b = 0; b < skel.Count; b++)
                    {
                        float jump = MathF.Abs(poseB.Local[b].Rotation - poseA.Local[b].Rotation);
                        Assert.True(jump < MathF.PI,
                            $"[{rig}] {actionType} key {k}->{k + 1} bone '{skel.Bones[b].Name}' rotation jump {jump:F4} rad >= pi");
                    }
                }
            }

            Assert.True((maxArmU - minArmU) > 0.25f || (maxArmL - minArmL) > 0.25f,
                $"[{rig}] {actionType} lead arm must visibly animate across the cycle");
        }
    }

    [Theory]
    [InlineData("biped_rabbit", "BlockPaintAction")]
    [InlineData("biped",        "BlockPaintAction")]
    [InlineData("biped_rabbit", "BlockPlaceAction")]
    [InlineData("biped",        "BlockPlaceAction")]
    public void BuildOverlay_ActivatesOnIdleRunAndFall_AndLeavesLowerBodyUndisturbed(string rig, string action)
    {
        // Idle, Run (past RunStart's 0.25s burst), and Fall should all allow the low-priority build overlay.
        VerifyBuildActiveOnBase(rig, action, AnimClip.Idle,
            vel: Vector2.Zero, grounded: true, moveState: "StandingState", frames: 24);
        VerifyBuildActiveOnBase(rig, action, AnimClip.Run,
            vel: new Vector2(65f, 0f), grounded: true, moveState: "StandingState", frames: 36);
        VerifyBuildActiveOnBase(rig, action, AnimClip.Fall,
            vel: new Vector2(0f, 120f), grounded: false, moveState: "FallingState", frames: 24);
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void BuildOverlay_YieldsToHigherPriorityMovementClips_AndLowRunOverlay(string rig)
    {
        var upAim = Vector2.Normalize(new Vector2(1f, -1f));

        (AnimClip Expected, Vector2 Vel, bool Grounded, string MoveState, AnimTag Tag, int Frames)[] blockedCases =
        {
            (AnimClip.Dash,       new Vector2(220f, 0f),  false, "DashState",         AnimTag.Dash,        12),
            (AnimClip.WallSlide,  new Vector2(0f, 60f),   false, "WallSlideState",    AnimTag.WallSlide,   16),
            (AnimClip.TrunkSlide, new Vector2(0f, 60f),   false, "TrunkSlideState",   AnimTag.ZTrunkSlide, 16),
            (AnimClip.Hang,       Vector2.Zero,           false, "LedgeGrabState",    AnimTag.LedgeGrab,   16),
            (AnimClip.SwimTread,  new Vector2(0f, 2f),    false, "SwimmingState",     AnimTag.Swimming,    16),
            (AnimClip.Stunned,    Vector2.Zero,           true,  "StunnedState",      AnimTag.Stunned,     24),
            (AnimClip.Tumble,     new Vector2(80f, -40f), false, "TumbleState",       AnimTag.Tumble,      16),
        };

        foreach (string action in new[] { "BlockPaintAction", "BlockPlaceAction" })
        {
            foreach (var c in blockedCases)
            {
                var building = CreateAnimator(rig);
                var control  = CreateAnimator(rig);
                var pos = Vector2.Zero;
                float actionTime = 0f;

                for (int f = 0; f < c.Frames; f++)
                {
                    pos += c.Vel * Dt;
                    building.Update(new CharacterAnimSample(
                        pos, c.Vel, +1, c.Grounded, c.MoveState, action, Dt,
                        actionTime: actionTime, hasAim: true, aimDir: upAim, tag: c.Tag));
                    control.Update(new CharacterAnimSample(
                        pos, c.Vel, +1, c.Grounded, c.MoveState, "", Dt,
                        tag: c.Tag));
                    actionTime += Dt;

                    Assert.False(building.BuildOverlayBound,
                        $"[{rig}] {action} must yield to {c.Expected} on frame {f}");
                    AssertFinitePose(building, rig);
                }

                Assert.Equal(c.Expected, building.State.Clip);
                Assert.Equal(0f, building.BuildOverlayWeight);
                Assert.Equal(0f, building.State.ActionWeight);

                // Every bone must remain identical to the non-building control (neither overlay nor aim leaks in).
                float worst = MaxPoseDelta(building, control);
                Assert.True(worst < 1e-3f,
                    $"[{rig}] {action} perturbed {c.Expected} pose by {worst:F4} rad (should yield completely)");
            }
        }

        // Higher-priority movement overlay (LowRun under lowCeiling) also suppresses the build overlay.
        var lowAnim = CreateAnimator(rig);
        var runPos = Vector2.Zero;
        var runVel = new Vector2(60f, 0f);
        for (int f = 0; f < 30; f++)
        {
            runPos += runVel * Dt;
            lowAnim.Update(new CharacterAnimSample(
                runPos, runVel, +1, grounded: true, "StandingState", "BlockPaintAction", Dt,
                actionTime: f * Dt, hasAim: true, aimDir: upAim, lowCeiling: true));
            Assert.False(lowAnim.BuildOverlayBound,
                $"[{rig}] BlockPaintAction must yield while LowRun movement overlay is active");
            AssertFinitePose(lowAnim, rig);
        }
        Assert.Equal(0f, lowAnim.BuildOverlayWeight);
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void BuildOverlay_YieldsToCombatActions_AndSeedPlanting(string rig)
    {
        // 1. Combat action (GroundSlash1) overrides an active low-priority build overlay via Slot 0.
        var anim = CreateAnimator(rig);
        var slashControl = CreateAnimator(rig);

        for (int f = 0; f < 20; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "BlockPaintAction", Dt,
                actionTime: f * Dt));
            slashControl.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "", Dt));
        }
        Assert.True(anim.BuildOverlayBound);
        Assert.Equal(0f, anim.State.ActionWeight);

        for (int f = 0; f < 16; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "GroundSlash1", Dt,
                actionTime: f * Dt, actionProgress: 0.5f));
            slashControl.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "GroundSlash1", Dt,
                actionTime: f * Dt, actionProgress: 0.5f));
            Assert.False(anim.BuildOverlayBound);
            AssertFinitePose(anim, rig);
        }

        Assert.True(anim.OverlayActive);
        Assert.True(anim.State.ActionWeight > 0.9f);
        int armRU = anim.Skeleton.IndexOf("arm_r_upper");
        float armDelta = MathF.Abs(MathHelper.WrapAngle(
            anim.Pose.Local[armRU].Rotation - slashControl.Pose.Local[armRU].Rotation));
        Assert.True(armDelta < 0.05f,
            $"[{rig}] GroundSlash1 should fully override build overlay on arm_r_upper (delta {armDelta:F4} rad)");

        // 2. BlockPlaceAction.Seed binds into Slot 0 and overrides plain BlockPlaceAction.
        var seedAnim = CreateAnimator(rig);
        for (int f = 0; f < 20; f++)
        {
            seedAnim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "BlockPlaceAction", Dt,
                actionTime: f * Dt));
        }
        Assert.True(seedAnim.BuildOverlayBound);
        Assert.Equal(0f, seedAnim.State.ActionWeight);

        for (int f = 0; f < 12; f++)
        {
            seedAnim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, true, "CrouchedState", "BlockPlaceAction", Dt,
                actionTime: f * Dt, actionProgress: 0.4f, tag: AnimTag.Crouch, actionVariant: "Seed"));
            Assert.False(seedAnim.BuildOverlayBound);
            AssertFinitePose(seedAnim, rig);
        }
        Assert.True(seedAnim.OverlayActive);
        Assert.True(seedAnim.State.ActionWeight > 0.85f);
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void BuildActions_ExposeCursorAim_AndAnimatorReaimsLeadHand(string rig)
    {
        // 1. Direct TryAnimationAim contract on both build actions.
        var paint = new BlockPaintAction();
        var place = new BlockPlaceAction();

        var emptyVars = new ActionVars();
        Assert.False(paint.TryAnimationAim(in emptyVars, out _));
        Assert.False(place.TryAnimationAim(in emptyVars, out _));

        var upRightVars = new ActionVars { Facing = +1, AttackDir = Vector2.Normalize(new Vector2(1f, -1f)) };
        Assert.True(paint.TryAnimationAim(in upRightVars, out var paintDir));
        Assert.True(paintDir.X > 0.5f && paintDir.Y < -0.5f);
        Assert.True(place.TryAnimationAim(in upRightVars, out var placeDir));
        Assert.True(placeDir.X > 0.5f && placeDir.Y < -0.5f);

        // Seed mode keeps TryAnimationAim disabled so seed_plant is completely untouched.
        var seedVars = upRightVars;
        seedVars.SeedMode = true;
        Assert.False(place.TryAnimationAim(in seedVars, out _));

        // 2. End-to-end Simulation -> CharacterAnimSample.From aim exposure for plain RMB and Shift+RMB.
        var terrain = SimTerrain.FromAscii(
            "OOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOO\n" +
            "OOOOOOOOOOOOOOOOOOOO\n" +
            "XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        float floorTopY = 3 * Chunk.TileSize;
        var spawn = new Vector2(40f, floorTopY - PlayerCharacter.Radius);
        var sim = new Simulation(terrain, spawn);
        for (int f = 0; f < 3; f++)
            sim.Step(new PlayerInput { MouseWorldPosition = spawn + new Vector2(36f, -36f) });

        // Plain RMB aimed up-right -> BlockPaintAction publishes upward cursor aim.
        for (int f = 0; f < 4; f++)
            sim.Step(new PlayerInput { RightClick = true, MouseWorldPosition = spawn + new Vector2(36f, -36f) });
        Assert.Equal("BlockPaintAction", sim.Player.CurrentActionName);
        var paintSample = CharacterAnimSample.From(sim.Player, Dt);
        Assert.True(paintSample.HasAim, "BlockPaintAction should expose cursor aim to CharacterAnimSample");
        Assert.True(paintSample.AimDir.X > 0.4f && paintSample.AimDir.Y < -0.4f,
            $"expected up-right paint aim, got {paintSample.AimDir}");

        // Release 1 frame, then Shift+RMB aimed down-right -> BlockPlaceAction publishes downward cursor aim.
        sim.Step(new PlayerInput { MouseWorldPosition = spawn + new Vector2(36f, 24f) });
        for (int f = 0; f < 4; f++)
            sim.Step(new PlayerInput { RightClick = true, Shift = true, MouseWorldPosition = spawn + new Vector2(36f, 24f) });
        Assert.Equal("BlockPlaceAction", sim.Player.CurrentActionName);
        var placeSample = CharacterAnimSample.From(sim.Player, Dt);
        Assert.True(placeSample.HasAim, "BlockPlaceAction should expose cursor aim to CharacterAnimSample");
        Assert.True(placeSample.AimDir.X > 0.4f && placeSample.AimDir.Y > 0.2f,
            $"expected down-right place aim, got {placeSample.AimDir}");

        // 3. Animator re-aims the lead hand (arm_r_lower) toward the cursor aim direction.
        var animUp   = CreateAnimator(rig);
        var animDown = CreateAnimator(rig);
        var aimUp    = Vector2.Normalize(new Vector2(1f, -0.9f));
        var aimDown  = Vector2.Normalize(new Vector2(1f,  0.9f));

        for (int f = 0; f < 24; f++)
        {
            animUp.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "BlockPaintAction", Dt,
                actionTime: f * Dt, hasAim: true, aimDir: aimUp));
            animDown.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, +1, true, "StandingState", "BlockPaintAction", Dt,
                actionTime: f * Dt, hasAim: true, aimDir: aimDown));
            AssertFinitePose(animUp, rig);
            AssertFinitePose(animDown, rig);
        }

        Assert.True(animUp.SolvedThisFrame && animDown.SolvedThisFrame,
            $"[{rig}] expected ActionAimConstraint static solve while aiming build overlay");
        Assert.True(animUp.TryBoneOrigin("arm_r_lower", Vector2.Zero, +1, out var handUp));
        Assert.True(animDown.TryBoneOrigin("arm_r_lower", Vector2.Zero, +1, out var handDown));
        Assert.True(handUp.Y < handDown.Y - 3f,
            $"[{rig}] upward cursor aim should raise lead hand above downward aim (upY={handUp.Y:F2}, downY={handDown.Y:F2})");
    }

    // --- helpers -------------------------------------------------------------

    private static void VerifyBuildActiveOnBase(
        string rig, string action, AnimClip expectedClip,
        Vector2 vel, bool grounded, string moveState, int frames)
    {
        var building = CreateAnimator(rig);
        var control  = CreateAnimator(rig);
        var pos = Vector2.Zero;

        for (int f = 0; f < frames; f++)
        {
            pos += vel * Dt;
            building.Update(new CharacterAnimSample(
                pos, vel, +1, grounded, moveState, action, Dt, actionTime: f * Dt));
            control.Update(new CharacterAnimSample(
                pos, vel, +1, grounded, moveState, "", Dt));
            AssertFinitePose(building, rig);
        }

        Assert.Equal(expectedClip, building.State.Clip);
        Assert.Equal(expectedClip, control.State.Clip);
        Assert.True(building.BuildOverlayBound,
            $"[{rig}] {action} should bind low-priority build overlay over {expectedClip}");
        Assert.True(building.BuildOverlayWeight > 0.85f,
            $"[{rig}] {action} overlay weight should saturate over {expectedClip}; got {building.BuildOverlayWeight:F3}");
        Assert.Equal(0f, building.State.ActionWeight);
        Assert.False(building.OverlayActive);

        // Upper-body lead arm measurably differs from the bare base clip.
        int armRU = building.Skeleton.IndexOf("arm_r_upper");
        int armRL = building.Skeleton.IndexOf("arm_r_lower");
        float upperDiff = MathF.Max(
            MathF.Abs(MathHelper.WrapAngle(building.Pose.Local[armRU].Rotation - control.Pose.Local[armRU].Rotation)),
            MathF.Abs(MathHelper.WrapAngle(building.Pose.Local[armRL].Rotation - control.Pose.Local[armRL].Rotation)));
        Assert.True(upperDiff > 0.15f,
            $"[{rig}] {action} over {expectedClip} should visibly move lead arm (delta {upperDiff:F4} rad)");

        // Lower-body bones remain untouched (OffRegionWeight == 0).
        foreach (string bone in new[] { "hip", "leg_l_upper", "leg_l_lower", "leg_r_upper", "leg_r_lower" })
        {
            int b = building.Skeleton.IndexOf(bone);
            Assert.True(b >= 0);
            float d = MathF.Abs(MathHelper.WrapAngle(
                building.Pose.Local[b].Rotation - control.Pose.Local[b].Rotation));
            Assert.True(d < 1e-3f,
                $"[{rig}] {action} over {expectedClip} disturbed lower-body bone '{bone}' by {d:F5} rad");
        }
    }

    private static float MaxPoseDelta(CharacterAnimator a, CharacterAnimator b)
    {
        float worst = 0f;
        for (int i = 0; i < a.Skeleton.Count; i++)
        {
            float d = MathF.Abs(MathHelper.WrapAngle(a.Pose.Local[i].Rotation - b.Pose.Local[i].Rotation));
            if (d > worst) worst = d;
        }
        return worst;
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
