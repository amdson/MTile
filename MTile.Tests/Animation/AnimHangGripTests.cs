using System;
using System.IO;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// The ledge hang keeps its hands on the gripped corner (HangDriver): LedgeGrabState exposes
// abilities.GrabbedCorner through TryAnimationGrip, and the driver pins both hand bones to it.
// The rule: with a grip, the RENDERED hand tips sit on the corner and stay there while the body
// is displaced a few px (the grab spring's bob); without a grip nothing is pinned and the hands
// stay where the clip puts them.
public class AnimHangGripTests
{
    private const float Scale = 0.6f, Dt = 1f / 60f;
    private readonly ITestOutputHelper _o;
    public AnimHangGripTests(ITestOutputHelper o) => _o = o;

    // Body displacements relative to the hang point the corner spring holds it at.
    private static readonly Vector2[] Bob =
    {
        new(0f, 0f), new(0f, 3f), new(0f, -3f), new(-2f, 2f), new(2f, -1f), new(0f, 0f),
    };

    [Theory]
    [InlineData("biped", 1)]
    [InlineData("biped", -1)]
    [InlineData("biped_rabbit", 1)]
    [InlineData("biped_rabbit", -1)]
    public void Hang_WithGrip_HandsHoldTheCornerAsTheBodyBobs(string rig, int facing)
    {
        var anim = NewAnimator(rig);
        int l = anim.Skeleton.IndexOf("arm_l_lower"), r = anim.Skeleton.IndexOf("arm_r_lower");
        int chest = anim.Skeleton.IndexOf("chest");
        Assert.True(l >= 0 && r >= 0);
        var hang   = new Vector2(100f, 100f);
        var corner = hang + new Vector2(facing * PlayerCharacter.Radius, -PlayerCharacter.Radius);

        float worstL = 0f, worstR = 0f, maxChest = 0f, maxD = 0f;
        foreach (var off in Bob)
        {
            var pos = hang + off;
            for (int i = 0; i < 20; i++)
            {
                anim.Update(Sample(pos, facing, grip: true, corner));
                if (i < 12) continue;   // the in-solve smoothness ease toward a fresh offset
                var w = World(anim, pos, facing);
                worstL   = MathF.Max(worstL, (w[l].Translation - corner).Length());
                worstR   = MathF.Max(worstR, (w[r].Translation - corner).Length());
                maxChest = MathF.Max(maxChest, MathF.Abs(anim.AngleCorrection(chest)));
                maxD     = MathF.Max(maxD, new Vector2(anim.HorizontalOffset, anim.VerticalOffset).Length());
            }
            _o.WriteLine($"  off=({off.X},{off.Y}) d=({anim.HorizontalOffset:0.00},{anim.VerticalOffset:0.00}) armΔθ L={anim.AngleCorrection(l - 1):0.00}/{anim.AngleCorrection(l):0.00} R={anim.AngleCorrection(r - 1):0.00}/{anim.AngleCorrection(r):0.00} chest={anim.AngleCorrection(chest):0.00}");
        }
        _o.WriteLine($"{rig} f={facing}: worst |L-corner|={worstL:0.00}px |R-corner|={worstR:0.00}px chestΔθ={maxChest:0.000} |d|={maxD:0.00}px");
        Assert.True(worstR < 1.0f, $"right hand off the corner by {worstR:0.00}px");
        Assert.True(worstL < 1.0f, $"left hand off the corner by {worstL:0.00}px");
    }

    [Theory]
    [InlineData("biped")]
    [InlineData("biped_rabbit")]
    public void Hang_WithoutGrip_PinsNothing(string rig)
    {
        // Same frames with and without a far-away grip target: no grip → the pose must not
        // move toward the target at all (byte-identical to a run that never saw one).
        var a = NewAnimator(rig);
        var b = NewAnimator(rig);
        int r = a.Skeleton.IndexOf("arm_r_lower");
        var pos = new Vector2(100f, 100f);
        var far = pos + new Vector2(40f, -40f);
        for (int i = 0; i < 30; i++)
        {
            a.Update(Sample(pos, 1, grip: false, far));
            b.Update(Sample(pos, 1, grip: false, default));
        }
        // No pin → no static solve → no rig translation either.
        Assert.Equal(0f, a.HorizontalOffset);
        Assert.Equal(0f, a.VerticalOffset);
        var wa = World(a, pos, 1); var wb = World(b, pos, 1);
        Assert.Equal(wb[r].Translation, wa[r].Translation);
        Assert.True((wa[r].Translation - far).Length() > 20f);
    }

    private static CharacterAnimSample Sample(Vector2 pos, int facing, bool grip, Vector2 target)
        => new(pos, Vector2.Zero, facing, false, "LedgeGrabState", "", Dt,
               tag: AnimTag.LedgeGrab, hasGrip: grip, gripTarget: target);

    // The host's draw root (AttackGlowSystem.RigRoot): body + com anchor + the solved d offsets.
    private static Affine2[] World(CharacterAnimator anim, Vector2 pos, int facing)
    {
        anim.TryComReference(out var com);
        var root = Affine2.FromTRS(
            new Vector2(pos.X - facing * com.X * Scale + anim.HorizontalOffset,
                        pos.Y - com.Y * Scale + anim.VerticalOffset),
            0f, new Vector2(facing * Scale, Scale));
        return anim.Pose.ComputeWorld(root);
    }

    private static CharacterAnimator NewAnimator(string rig)
        => new(SkeletonExamples.Load(rig), Scale, AnimationStore.LoadAll(StatesDir(rig)));

    private static string StatesDir(string rig)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null)
        {
            string c = Path.Combine(d.FullName, "SkeletonStates", rig);
            if (Directory.Exists(c)) return c;
            d = d.Parent;
        }
        return Path.Combine("SkeletonStates", rig);
    }
}
