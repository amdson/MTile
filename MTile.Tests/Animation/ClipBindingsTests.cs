using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;

namespace MTile.Tests;

public class ClipBindingsTests
{
    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "MTile.Core.csproj"))) d = d.Parent;
        return d!.FullName;
    }

    // ── 1. Driven ExtraBone (Driver) & ClipParameterDriver ─────────────────────

    [Fact]
    public void DrivenExtraBone_RoundTripsThroughJsonAndComposition_AndOmitsNull()
    {
        var clip = new AnimationDocument
        {
            Name = "driver_roundtrip",
            Type = "DriverTest",
            Skeleton = "biped",
            ExtraBones = new()
            {
                new SkeletonBoneRecord { Name = "knife", Parent = "arm_r_lower", Rotation = 0, Length = 0 },
                new SkeletonBoneRecord { Name = "aim_pivot", Parent = "hip", Rotation = 0, Length = 0, Driver = "aim" },
                new SkeletonBoneRecord { Name = "level_pivot", Parent = "hip", Rotation = 0, Length = 0, Driver = "upright" },
            },
            Keyframes = { new AnimationKeyframe { Time = 0f } },
        };

        string dir = Path.Combine(Path.GetTempPath(), "mtile-driver-" + Guid.NewGuid());
        try
        {
            AnimationStore.Save(clip, dir);
            string json = File.ReadAllText(Directory.GetFiles(dir, "*.json").Single());
            Assert.DoesNotContain("\"Driver\": null", json);
            Assert.Contains("\"Driver\": \"aim\"", json);
            Assert.Contains("\"Driver\": \"upright\"", json);

            var loaded = Assert.Single(AnimationStore.LoadAll(dir));
            Assert.Null(loaded.ExtraBones[0].Driver);
            Assert.Equal("aim", loaded.ExtraBones[1].Driver);
            Assert.Equal("upright", loaded.ExtraBones[2].Driver);
            Assert.Equal("aim", loaded.ExtraBones[1].Clone().Driver);

            var baseRig = SkeletonExamples.Load("biped");
            var composed = SkeletonComposition.Compose(baseRig, loaded.ExtraBones);
            Assert.Null(composed.Bones[composed.IndexOf("knife")].Driver);
            Assert.Equal("aim", composed.Bones[composed.IndexOf("aim_pivot")].Driver);
            Assert.Equal("upright", composed.Bones[composed.IndexOf("level_pivot")].Driver);

            // SkeletonStore Capture / Save / Load round-trip preserves Driver on Bones too.
            var skelDoc = SkeletonStore.Capture("driven_rig", composed);
            SkeletonStore.Save(skelDoc, dir);
            var reloadedRig = SkeletonStore.Load(dir, "driven_rig");
            Assert.NotNull(reloadedRig);
            Assert.Equal("aim", reloadedRig.Bones[reloadedRig.IndexOf("aim_pivot")].Driver);
            Assert.Equal("upright", reloadedRig.Bones[reloadedRig.IndexOf("level_pivot")].Driver);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(1, 0f)]
    [InlineData(1, -30f)]
    [InlineData(1, 45f)]
    [InlineData(1, -90f)]
    [InlineData(1, 135f)]
    [InlineData(-1, 0f)]
    [InlineData(-1, -30f)]
    [InlineData(-1, 45f)]
    [InlineData(-1, -90f)]
    [InlineData(-1, 150f)]
    [InlineData(-1, 180f)]
    public void ApplyDrivenBones_AimDriver_AlignsWorldForwardForBothFacingsAndTiltedParent(int facing, float aimDeg)
    {
        var b = new SkeletonBuilder("test");
        int hip = b.AddRoot("hip", 0.7f, 0f);
        int spine = b.Add("spine", hip, -0.45f, 10f);
        int pivot = b.Add("aim_pivot", spine, 0f, 0f, driver: "aim");
        int upright = b.Add("upright_pivot", spine, 0f, 0f, driver: "upright");
        var rig = b.Build();
        var pose = rig.CreatePose();

        float rad = MathHelper.ToRadians(aimDeg);
        var aimDir = new Vector2(MathF.Cos(rad), MathF.Sin(rad));

        ClipParameterDriver.ApplyDrivenBones(pose, aimDir, facing);

        var root = Affine2.FromTRS(new Vector2(100f, 50f), 0f, new Vector2(facing * 0.6f, 0.6f));
        var world = pose.ComputeWorld(root);

        var worldForward = Vector2.Normalize(world[pivot].TransformVector(Vector2.UnitX));
        Assert.Equal(aimDir.X, worldForward.X, 4);
        Assert.Equal(aimDir.Y, worldForward.Y, 4);

        var uprightForward = Vector2.Normalize(world[upright].TransformVector(Vector2.UnitX));
        Assert.Equal(facing, uprightForward.X, 4);
        Assert.Equal(0f, uprightForward.Y, 4);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ApplyDrivenBones_NullOrZeroAim_DefaultsToHorizontalFacing(int facing)
    {
        var b = new SkeletonBuilder("test");
        int hip = b.AddRoot("hip", 0.5f, 0f);
        int pivot = b.Add("aim_pivot", hip, 0f, 0f, driver: "aim");
        var rig = b.Build();
        var pose = rig.CreatePose();

        ClipParameterDriver.ApplyDrivenBones(pose, null, facing);
        var root = Affine2.FromTRS(Vector2.Zero, 0f, new Vector2(facing * 0.6f, 0.6f));
        var fwd = Vector2.Normalize(pose.ComputeWorld(root)[pivot].TransformVector(Vector2.UnitX));
        Assert.Equal(facing, fwd.X, 4);
        Assert.Equal(0f, fwd.Y, 4);

        ClipParameterDriver.ApplyDrivenBones(pose, Vector2.Zero, facing);
        fwd = Vector2.Normalize(pose.ComputeWorld(root)[pivot].TransformVector(Vector2.UnitX));
        Assert.Equal(facing, fwd.X, 4);
        Assert.Equal(0f, fwd.Y, 4);
    }

    // ── 2. Windowed multi-node AimSpan & CharacterAnimator integration ─────────

    [Fact]
    public void AimSpan_RoundTripsClonesAndWindowGates()
    {
        var span = new AimSpan
        {
            Param = "aim",
            From = "chest",
            To = new List<string> { "arm_r_lower", "arm_l_lower" },
            Start = 0.25f,
            End = 0.75f,
            Weight = 0.8f,
        };
        Assert.False(span.IsActiveAt(0.24f));
        Assert.True(span.IsActiveAt(0.25f));
        Assert.True(span.IsActiveAt(0.50f));
        Assert.True(span.IsActiveAt(0.75f));
        Assert.False(span.IsActiveAt(0.76f));

        var copy = span.Clone();
        copy.To.Add("head");
        copy.Weight = 0f;
        Assert.Equal(2, span.To.Count);
        Assert.False(copy.IsActiveAt(0.50f));

        var docWithAims = new AnimationDocument
        {
            Name = "aimed_clip",
            Type = "AimTest",
            Aims = new() { span },
            Keyframes = { new AnimationKeyframe { Time = 0f } },
        };
        var docWithoutAims = new AnimationDocument
        {
            Name = "plain_clip",
            Type = "PlainTest",
            Keyframes = { new AnimationKeyframe { Time = 0f } },
        };

        string dir = Path.Combine(Path.GetTempPath(), "mtile-aimspan-" + Guid.NewGuid());
        try
        {
            AnimationStore.Save(docWithAims, dir);
            AnimationStore.Save(docWithoutAims, dir);
            string plainJson = File.ReadAllText(Path.Combine(dir, "plain_clip.json"));
            Assert.DoesNotContain("\"Aims\"", plainJson);

            var loaded = AnimationStore.LoadAll(dir).Single(c => c.Name == "aimed_clip");
            var s = Assert.Single(loaded.Aims);
            Assert.Equal("aim", s.Param);
            Assert.Equal("chest", s.From);
            Assert.Equal(new[] { "arm_r_lower", "arm_l_lower" }, s.To);
            Assert.Equal(0.25f, s.Start, 5);
            Assert.Equal(0.75f, s.End, 5);
            Assert.Equal(0.8f, s.Weight, 5);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void CharacterAnimator_AimSpanWindowGatesAndSupportsMultiTip_AndLegacyFallbackWorks()
    {
        var rig = SkeletonExamples.Load("biped");
        var idle = AnimationStore.LoadAll(Path.Combine(Root(), "SkeletonStates", "biped"))
            .Single(c => c.Type == "Idle");

        // Build a horizontal-arm test clip with a windowed two-tip AimSpan using a NamedPoint + bone name.
        var spanClip = new AnimationDocument
        {
            Name = "span_attack",
            Type = "SpanAttack",
            Skeleton = "biped",
            Duration = 0.5f,
            Loop = false,
            Region = AnimRegion.UpperBody,
            Points = new()
            {
                new NamedPoint { Id = "shoulder_anchor", Bone = "chest", End = BoneEnd.End },
                new NamedPoint { Id = "r_hand", Bone = "arm_r_lower", End = BoneEnd.End },
            },
            Aims = new()
            {
                new AimSpan
                {
                    Param = "aim",
                    From = "shoulder_anchor",
                    To = new() { "r_hand", "arm_l_lower" },
                    Start = 0.3f,
                    End = 0.7f,
                    Weight = 1f,
                },
            },
            Keyframes =
            {
                HorizontalArmsKeyframe(0f),
                HorizontalArmsKeyframe(1f),
            },
        };

        // Legacy AimFrom/AimTo clip (no Aims list).
        var legacyClip = new AnimationDocument
        {
            Name = "legacy_guard",
            Type = "LegacyGuard",
            Skeleton = "biped",
            Duration = 0.5f,
            Loop = false,
            Region = AnimRegion.UpperBody,
            AimFrom = "chest",
            AimTo = "arm_l_lower",
            Keyframes =
            {
                HorizontalArmsKeyframe(0f),
                HorizontalArmsKeyframe(1f),
            },
        };

        var animator = new CharacterAnimator(rig, 0.6f, new[] { idle, spanClip, legacyClip });
        var upAim = Vector2.Normalize(new Vector2(1f, -1f));

        // Outside the AimSpan window (progress 0.1 < 0.3): aim solve must NOT engage.
        animator.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "SpanAttack", 1f / 60f,
            actionProgress: 0.1f, actionAimDir: upAim));
        Assert.False(animator.SolvedThisFrame);

        // Inside the AimSpan window (progress 0.5 in [0.3, 0.7]): aim solve engages using ActionAimDir even with HasAim=false.
        animator.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "SpanAttack", 1f / 60f,
            actionProgress: 0.5f, actionAimDir: upAim));
        Assert.True(animator.SolvedThisFrame);

        // Past the AimSpan window (progress 0.9 > 0.7): aim solve disengages.
        animator.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "SpanAttack", 1f / 60f,
            actionProgress: 0.9f, actionAimDir: upAim));
        Assert.False(animator.SolvedThisFrame);

        // Legacy clip: without HasAim, ActionAimDir alone must NOT trigger legacy hand-IK.
        animator.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "LegacyGuard", 1f / 60f,
            actionProgress: 0.5f, hasAim: false, actionAimDir: upAim));
        Assert.False(animator.SolvedThisFrame);

        // Legacy clip: with HasAim=true, legacy AimFrom/AimTo fallback engages.
        animator.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "LegacyGuard", 1f / 60f,
            actionProgress: 0.5f, hasAim: true, aimDir: upAim));
        Assert.True(animator.SolvedThisFrame);
    }

    private static AnimationKeyframe HorizontalArmsKeyframe(float t) => new()
    {
        Time = t,
        Bones = new()
        {
            new PoseBoneEntry { Bone = "hip", Rotation = 0f },
            new PoseBoneEntry { Bone = "chest", Rotation = -MathF.PI / 2f },
            new PoseBoneEntry { Bone = "arm_l_upper", Rotation = MathF.PI / 2f },
            new PoseBoneEntry { Bone = "arm_l_lower", Rotation = 0f },
            new PoseBoneEntry { Bone = "arm_r_upper", Rotation = MathF.PI / 2f },
            new PoseBoneEntry { Bone = "arm_r_lower", Rotation = 0f },
        },
    };

    // ── 3. AnimAttachment OffsetX/Y/Mirror round-trip & Transform ──────────────

    [Fact]
    public void AnimAttachment_OffsetAndMirror_RoundTripAndTransformCorrectly()
    {
        var plain = new AnimAttachment { Point = "knife", Effect = "knife" };
        var styled = new AnimAttachment
        {
            Point = "aim_pivot",
            Effect = "slash_crescent",
            Start = 0.333f,
            End = 1.0f,
            OffsetX = 23.625f,
            OffsetY = -4.5f,
            Scale = 1.05f,
            Mirror = true,
        };
        var cloned = styled.Clone();
        Assert.Equal(23.625f, cloned.OffsetX);
        Assert.Equal(-4.5f, cloned.OffsetY);
        Assert.True(cloned.Mirror);

        var doc = new AnimationDocument
        {
            Name = "attach_opts",
            Type = "AttachOpts",
            Attachments = new() { plain, styled },
            Keyframes = { new AnimationKeyframe { Time = 0f } },
        };

        string dir = Path.Combine(Path.GetTempPath(), "mtile-attachopts-" + Guid.NewGuid());
        try
        {
            AnimationStore.Save(doc, dir);
            string json = File.ReadAllText(Directory.GetFiles(dir, "*.json").Single());
            // Default fields are omitted (only styled emits OffsetX/OffsetY/Mirror).
            Assert.Equal(1, json.Split("\"OffsetX\"").Length - 1);
            Assert.Equal(1, json.Split("\"OffsetY\"").Length - 1);
            Assert.Equal(1, json.Split("\"Mirror\"").Length - 1);

            var loaded = Assert.Single(AnimationStore.LoadAll(dir));
            Assert.Equal(0f, loaded.Attachments[0].OffsetX);
            Assert.Equal(0f, loaded.Attachments[0].OffsetY);
            Assert.False(loaded.Attachments[0].Mirror);
            Assert.Equal(23.625f, loaded.Attachments[1].OffsetX, 4);
            Assert.Equal(-4.5f, loaded.Attachments[1].OffsetY, 4);
            Assert.True(loaded.Attachments[1].Mirror);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

        // Transform parity: OffsetX pushes forward along aimDir by OffsetX * scale, Mirror flips local +Y.
        var b = new SkeletonBuilder("test");
        int hip = b.AddRoot("hip", 0f, 0f);
        int pivot = b.Add("aim_pivot", hip, 0f, 0f, driver: "aim");
        var rig = b.Build();
        var pose = rig.CreatePose();
        var aimDir = Vector2.Normalize(new Vector2(MathF.Cos(-0.5f), MathF.Sin(-0.5f)));
        var rp = new ResolvedPoint("aim_pivot", pivot, BoneEnd.End, Vector2.Zero);
        var att = new AnimAttachment { Point = "aim_pivot", Effect = "slash_crescent", OffsetX = 23.625f, Scale = 1.0f, Mirror = true };

        foreach (int facing in new[] { 1, -1 })
        {
            var aimVec = new Vector2(facing * aimDir.X, aimDir.Y);
            ClipParameterDriver.ApplyDrivenBones(pose, aimVec, facing);
            var root = Affine2.FromTRS(new Vector2(50f, 20f), 0f, new Vector2(facing * 0.6f, 0.6f));
            var world = pose.ComputeWorld(root);
            var xf = AttachmentSampling.Transform(world, root, rig, rp, att);

            var expectedOrigin = new Vector2(50f, 20f) + aimVec * (23.625f * 0.6f);
            Assert.Equal(expectedOrigin.X, xf.Tx, 3);
            Assert.Equal(expectedOrigin.Y, xf.Ty, 3);

            var localX = Vector2.Normalize(xf.TransformVector(Vector2.UnitX));
            Assert.Equal(aimVec.X, localX.X, 4);
            Assert.Equal(aimVec.Y, localX.Y, 4);

            // Mirror=true + facing=+1 -> negative determinant (flipped across +X); facing=-1 -> double flip -> positive det.
            var localY = Vector2.Normalize(xf.TransformVector(Vector2.UnitY));
            float det = localX.X * localY.Y - localX.Y * localY.X;
            Assert.Equal(facing == 1 ? -1f : 1f, det, 4);
        }
    }

    // ── 4. Telegraph suppression helper ────────────────────────────────────────

    [Fact]
    public void CopyFilteringEffect_SuppressesMatchingSpriteAndFallback_KeepsEverythingElse()
    {
        var src = new TelegraphList();
        // 1. Charge dot (must be kept)
        src.Rect(new Vector2(10, 20), 6f, Color.Yellow);
        // 2. Migrated swing sprite + 2 fallback primitives (all 3 must be suppressed)
        int m1 = src.Sprite("slash_crescent", null, 0.5f, new Vector2(30, 40), 0.2f, Color.White, mirror: true, scale: 1.0f);
        src.Line(Vector2.Zero, Vector2.UnitX, Color.Red);
        src.Ring(Vector2.Zero, 12f, Color.Red);
        src.EndFallback(m1);
        // 3. Guard ring (must be kept)
        src.Ring(new Vector2(50, 60), 18f, Color.Cyan, segments: 12, thickness: 2f);
        // 4. Different sprite + 1 fallback (must be kept with fallback intact)
        int m2 = src.Sprite("spearman_spear", "thrust", 0.3f, new Vector2(70, 80), 1.1f, Color.White, mirror: false, scale: 1.2f);
        src.Box(1, 2, 3, 4, Color.Orange);
        src.EndFallback(m2);

        var dst = new TelegraphList();
        SpriteAttachmentRenderer.CopyFilteringEffect(src, dst, "slash_crescent");

        // Expected: Rect (Box), Ring, Sprite(spearman_spear), Box(fallback) = 4 shapes.
        Assert.Equal(4, dst.Count);
        Assert.Equal(TelegraphKind.Box, dst[0].Kind);
        Assert.Equal(TelegraphKind.Ring, dst[1].Kind);
        Assert.Equal(18f, dst[1].B.X);
        Assert.Equal(TelegraphKind.Sprite, dst[2].Kind);
        Assert.Equal("spearman_spear", dst[2].Art);
        Assert.Equal(1, dst[2].Fallback);
        Assert.Equal(TelegraphKind.Box, dst[3].Kind);
    }

    // ── 5. Seeded biped clips (States & Drafts) ────────────────────────────────

    [Theory]
    [InlineData("GroundSlash1", "slash_crescent", 23.625f, 1.0f, true)]
    [InlineData("GroundSlash2", "slash_crescent", 24.81f, 1.05f, false)]
    [InlineData("GroundSlash3", "slash_heavy", 30.71f, 1.30f, true)]
    public void SeededBipedGroundSlashes_DriveAimPivotAndSampleSwingAttachment(
        string actionType, string expectedEffect, float expectedOffsetX, float expectedScale, bool expectedMirror)
    {
        var clips = AnimationStore.LoadAll(Path.Combine(Root(), "SkeletonStates", "biped"));
        var rig = SkeletonExamples.Load("biped");
        var animator = new CharacterAnimator(rig, 0.6f, clips);

        var aim = Vector2.Normalize(new Vector2(0.866f, -0.5f)); // 30 deg up-right
        animator.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, 1, true, "StandingState", actionType, 1f / 60f,
            actionProgress: 0.5f, hasAim: false, actionAimDir: aim));

        // Driven bone must NOT trigger legacy hand-IK solve.
        Assert.False(animator.SolvedThisFrame);

        // aim_pivot world +X must match the runtime AttackDir.
        int pivot = animator.Skeleton.IndexOf("aim_pivot");
        Assert.True(pivot >= 0);
        var root = Affine2.FromTRS(Vector2.Zero, 0f, new Vector2(0.6f, 0.6f));
        var fwd = Vector2.Normalize(animator.Pose.ComputeWorld(root)[pivot].TransformVector(Vector2.UnitX));
        Assert.Equal(aim.X, fwd.X, 3);
        Assert.Equal(aim.Y, fwd.Y, 3);

        // UpperBody overlay must emit BOTH knife AND the driven-bone swing VFX attachment!
        var samples = new List<AttachmentSample>();
        animator.SampleAttachments(samples);
        var swing = Assert.Single(samples, s => s.Attachment.Effect == expectedEffect);
        Assert.Equal("aim_pivot", swing.Attachment.Point);
        Assert.Equal(expectedOffsetX, swing.Attachment.OffsetX, 3);
        Assert.Equal(expectedScale, swing.Attachment.Scale, 3);
        Assert.Equal(expectedMirror, swing.Attachment.Mirror);
        Assert.True(swing.Attachment.TryProgress(swing.Time, out float t));
        Assert.InRange(t, 0f, 1f);
    }

    [Theory]
    [InlineData("gs1_sharp", "slash_crescent", "aim_pivot")]
    [InlineData("gs2_sharp", "slash_crescent", "aim_pivot")]
    [InlineData("gs3_sharp", "slash_heavy", "aim_pivot")]
    [InlineData("stab_sharp", "stab_streak", "knife_tip")]
    public void SeededDrafts_LoadCleanlyAndResolveAttachments(string clipName, string expectedEffect, string expectedPoint)
    {
        var drafts = AnimationStore.LoadAll(Path.Combine(Root(), "SkeletonDrafts", "biped"));
        var clip = Assert.Single(drafts, d => d.Name == clipName);
        var baseRig = SkeletonExamples.Load("biped");
        var rig = SkeletonComposition.Compose(baseRig, clip.ExtraBones);

        var att = Assert.Single(clip.Attachments, a => a.Effect == expectedEffect);
        Assert.Equal(expectedPoint, att.Point);
        Assert.True(EndpointResolver.TryResolvePoint(rig, clip, att.Point, out _));
        Assert.Contains(clip.Attachments, a => a.Effect == "knife" && a.Point == "knife_tip");
    }
}
