using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Drawing;

// The Quillback boss's code-built figure (Drawing/QuillbackArt) and its pose pick.
public class QuillbackArtTests
{
    private static float _shield = 1f;

    private static int Build(int pose, int prev, float blend, float progress, float time, int facing,
                             Vector2 center, Vector2[] verts, Color[] colors)
    {
        var s = new QuillbackArtState
        {
            Pose = (QuillbackPose)pose, PrevPose = (QuillbackPose)prev, Blend = blend,
            Progress = progress, Time = time, Facing = facing, Shield = _shield,
            Open = progress, Spin = time * 3f, Flash = progress * 0.5f,
        };
        return QuillbackArt.Build(in s, center, verts, colors);
    }

    private static readonly int Poses = Enum.GetValues(typeof(QuillbackPose)).Length;

    [Theory]
    [InlineData(1f)]
    [InlineData(0.5f)]
    [InlineData(0f)]
    public void Build_EveryPoseAndBlend_IsFiniteBoundedAndSolid(float shield)
    {
        _shield = shield;
        try { BossArtCheck.Sweep(Build, Poses, QuillbackArt.MaxTriangles, bound: 34f, minSolid: 40); }
        finally { _shield = 1f; }
    }

    [Fact]
    public void Build_IsDeterministic()
        => BossArtCheck.Deterministic(Build, (int)QuillbackPose.Ball, (int)QuillbackPose.Crouch, QuillbackArt.MaxTriangles);

    [Fact]
    public void Build_SurvivesNonFiniteState()
        => BossArtCheck.Hostile(Build, QuillbackArt.MaxTriangles);

    [Fact]
    public void Sprite_IsTheCodeBuiltFigure_AndIdlesWhenNothingRuns()
    {
        var q = new QuillbackEnemy(new Vector2(100f, 50f));
        q.SyncSprite();
        var sprite = Assert.IsType<QuillbackSprite>(q.Sprite);
        Assert.Equal(QuillbackPose.Idle, sprite.Pose);
        Assert.Equal(1f, sprite.State.Shield);
    }
}
