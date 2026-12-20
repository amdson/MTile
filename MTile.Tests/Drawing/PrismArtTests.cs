using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Drawing;

// The Prism boss's code-built figure (Drawing/PrismArt) and its pose pick.
public class PrismArtTests
{
    private static int Build(int pose, int prev, float blend, float progress, float time, int facing,
                             Vector2 center, Vector2[] verts, Color[] colors)
    {
        var s = new PrismArtState
        {
            Pose = (PrismFigurePose)pose, PrevPose = (PrismFigurePose)prev, Blend = blend,
            Progress = progress, Time = time, Facing = facing,
            Aim = Vector2.Normalize(new Vector2(facing, -0.6f)), Flash = progress * 0.5f,
        };
        return PrismArt.Build(in s, center, verts, colors);
    }

    private static readonly int Poses = Enum.GetValues(typeof(PrismFigurePose)).Length;

    [Fact]
    public void Build_EveryPoseAndBlend_IsFiniteBoundedAndSolid()
        => BossArtCheck.Sweep(Build, Poses, PrismArt.MaxTriangles, bound: 40f, minSolid: 40);

    [Fact]
    public void Build_IsDeterministic()
        => BossArtCheck.Deterministic(Build, (int)PrismFigurePose.Dash, (int)PrismFigurePose.Crouch, PrismArt.MaxTriangles);

    [Fact]
    public void Build_SurvivesNonFiniteState()
        => BossArtCheck.Hostile(Build, PrismArt.MaxTriangles);

    [Fact]
    public void Sprite_IsTheCodeBuiltFigure_AndIdlesWhenNothingRuns()
    {
        var prism = new PrismEnemy(new Vector2(100f, 50f));
        prism.SyncSprite();
        var sprite = Assert.IsType<PrismSprite>(prism.Sprite);
        Assert.Equal(PrismFigurePose.Idle, sprite.Pose);
        Assert.Equal(prism.Body.Position, sprite.Position);
    }
}
