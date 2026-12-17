using System;
using System.IO;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;

namespace MTile.Tests;

// The trunk slide plays its dedicated skidding clip (TrunkSlide), and trunk jumps play
// the wall-jump clips. Both rigs.
public class AnimTrunkClipTests
{
    private static string StatesDir(string rig)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "SkeletonStates", rig)))
            d = d.Parent;
        Assert.NotNull(d);
        return Path.Combine(d!.FullName, "SkeletonStates", rig);
    }

    private static CharacterAnimator Animator(string rig)
        => new(SkeletonExamples.Load(rig), 0.6f, AnimationStore.LoadAll(StatesDir(rig)));

    private static void Step(CharacterAnimator anim, AnimTag tag, string state, float vy)
        => anim.Update(new CharacterAnimSample(Vector2.Zero, new Vector2(0f, vy), 1, false, state, "",
                                               1f / 60f, tag: tag));

    [Theory]
    [InlineData("biped")]
    [InlineData("biped_rabbit")]
    public void TrunkSlide_PlaysTrunkSlide_AndTrunkJumps_PlayTheWallJumpClips(string rig)
    {
        var anim = Animator(rig);
        for (int i = 0; i < 5; i++) Step(anim, AnimTag.None, nameof(FallingState), 60f);
        for (int i = 0; i < 20; i++) Step(anim, AnimTag.ZTrunkSlide, nameof(ZTrunkSlideState), 60f);
        Assert.Equal(AnimClip.TrunkSlide, anim.State.Clip);

        // ZTrunkJumpState reports WallJump (sideways kick) or WallJumpInward (jump-climb).
        Step(anim, AnimTag.WallJumpInward, nameof(ZTrunkJumpState), -150f);
        Assert.True(anim.State.Clip is AnimClip.WallJumpInward or AnimClip.WallJumpKick, $"{anim.State.Clip}");
        for (int i = 0; i < 20; i++) Step(anim, AnimTag.ZTrunkSlide, nameof(ZTrunkSlideState), 60f);
        Assert.Equal(AnimClip.TrunkSlide, anim.State.Clip);
        Step(anim, AnimTag.WallJump, nameof(ZTrunkJumpState), -130f);
        Assert.Equal(AnimClip.WallJumpKick, anim.State.Clip);
    }
}
