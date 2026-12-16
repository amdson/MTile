using System;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests;

public class AnimationPolishTests
{
    private const float Dt = 1f / 60f;

    private static string StatesDir(string rig)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "SkeletonStates", rig))) d = d.Parent;
        Assert.NotNull(d);
        return Path.Combine(d.FullName, "SkeletonStates", rig);
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void NewMovementAndActionClips_SelectAndBindCleanly(string rig)
    {
        var clips = AnimationStore.LoadAll(StatesDir(rig));
        var anim  = new CharacterAnimator(SkeletonExamples.Load(rig), 0.6f, clips);

        // 1. Hang promotes arm_l_upper in front of the head/helmet so it isn't occluded.
        anim.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, +1, false, "LedgeGrabState", "", Dt, tag: AnimTag.LedgeGrab));
        Assert.Equal(AnimClip.Hang, anim.State.Clip);
        Assert.Contains("arm_l_upper", anim.FrontBones);

        // 2. WallJumpInward selects its dedicated clip.
        anim.Update(new CharacterAnimSample(
            Vector2.Zero, new Vector2(-120f, -200f), +1, false, "WallJumpingState", "", Dt, tag: AnimTag.WallJumpInward));
        Assert.Equal(AnimClip.WallJumpInward, anim.State.Clip);

        // 3. Grabbed selects its dedicated silhouette instead of Tumble.
        anim.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, +1, false, "GrabbedState", "", Dt, tag: AnimTag.Grabbed));
        Assert.Equal(AnimClip.Grabbed, anim.State.Clip);

        // 4. BlockPlaceAction.Seed binds during seed channeling.
        anim.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, +1, true, "CrouchedState", "BlockPlaceAction", Dt,
            tag: AnimTag.Crouch, actionTime: 0.1f, actionProgress: 0.4f, actionVariant: "Seed"));
        Assert.True(anim.State.ActionWeight > 0f);

        // 5. BlockGrabAction.Throw is wired as SettleClip on BlockGrabAction.
        var bgDoc = clips.First(c => c.Type == "BlockGrabAction");
        Assert.Equal("BlockGrabAction.Throw", bgDoc.SettleClip);
        Assert.Contains(clips, c => c.Type == "BlockGrabAction.Throw");
    }

    [Theory]
    [InlineData("biped_rabbit")]
    [InlineData("biped")]
    public void ClimbFamily_LedgePullMantleArcJump_AreDistinctClips(string rig)
    {
        var clips = AnimationStore.LoadAll(StatesDir(rig));
        var lp = clips.First(c => c.Type == "LedgePull");
        var mn = clips.First(c => c.Type == "Mantle");
        var aj = clips.First(c => c.Type == "ArcJump");

        static float ChestAt(AnimationDocument d, int kf)
            => d.Keyframes[kf].Bones.First(b => b.Bone == "chest").Rotation;

        Assert.NotEqual(ChestAt(lp, 1), ChestAt(mn, 1));
        Assert.NotEqual(ChestAt(mn, 0), ChestAt(aj, 0));
        Assert.NotEqual(ChestAt(lp, 2), ChestAt(aj, 2));
    }

    [Fact]
    public void TrainingDummySprite_WobblesOnHit_AndDecaysToRest()
    {
        var dummy = TutorialComboDummy.Create(new Vector2(100f, 100f));
        var sprite = Assert.IsType<TrainingDummySprite>(dummy.Sprite);
        dummy.SyncSprite();
        Assert.Equal(0f, sprite.Tilt);

        var hit = new Hitbox(new BoundingBox(90, 90, 110, 110), 1, 1f, new Vector2(300f, 0f), Faction.Player1, EntityId.None, Color.White);
        dummy.OnHit(in hit, new Hurtbox(new BoundingBox(90, 90, 110, 110), Faction.Enemy, EntityId.None));
        dummy.SyncSprite();
        Assert.True(MathF.Abs(sprite.Tilt) > 0.05f, "dummy should visibly lean on hit");
        Assert.True(sprite.Squash > 0.3f, "dummy should visibly squash on hit");

        for (int i = 0; i < 60; i++) sprite.Update(Dt);
        Assert.True(MathF.Abs(sprite.Tilt) < 0.05f, $"wobble should damp out, was {sprite.Tilt}");
    }

    [Fact]
    public void SnapperFigure_BitePose_FollowsAimAngle()
    {
        var overhead = SnapperFigure.Build(
            SnapperFigure.State.Bite, 1f, 1f, 0f, SnapperFigure.RootFace.Floor, Color.Red, 0f, aimAngle: -MathHelper.PiOver2);
        var sideways = SnapperFigure.Build(
            SnapperFigure.State.Bite, 1f, 1f, 0f, SnapperFigure.RootFace.Floor, Color.Red, 0f, aimAngle: -0.25f);

        // Overhead bite reaches higher (-Y) than a low sideways bite; sideways reaches further (+X).
        float overheadMinY = overhead.Shapes.OfType<LineShape>().Min(p => MathF.Min(p.A.Y, p.B.Y));
        float sidewaysMinY = sideways.Shapes.OfType<LineShape>().Min(p => MathF.Min(p.A.Y, p.B.Y));
        float overheadMaxX = overhead.Shapes.OfType<LineShape>().Max(p => MathF.Max(p.A.X, p.B.X));
        float sidewaysMaxX = sideways.Shapes.OfType<LineShape>().Max(p => MathF.Max(p.A.X, p.B.X));

        Assert.True(overheadMinY < sidewaysMinY - 3f, $"overhead bite ({overheadMinY:0.0}) should reach higher than sideways ({sidewaysMinY:0.0})");
        Assert.True(sidewaysMaxX > overheadMaxX + 3f, $"sideways bite ({sidewaysMaxX:0.0}) should reach further right than overhead ({overheadMaxX:0.0})");
    }
}
