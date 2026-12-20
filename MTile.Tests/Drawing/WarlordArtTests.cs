using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Drawing;

// The code-built Warlord figure (Drawing/WarlordArt) and its state -> pose mapping
// (Drawing/WarlordSprite.PoseFor). Geometry only: no GraphicsDevice needed.
public class WarlordArtTests
{
    private static float Area2(Vector2 a, Vector2 b, Vector2 c)
        => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    [Theory]
    [InlineData(15f, 1)]
    [InlineData(8f, -1)]
    [InlineData(24f, 1)]
    public void Build_EmitsNonDegenerateBoundedTriangles_ForEveryPoseAndBlend(float radius, int facing)
    {
        var verts  = new Vector2[WarlordArt.MaxTriangles * 3];
        var colors = new Color[WarlordArt.MaxTriangles];
        var center = new Vector2(-200f, 96f);
        var poses = Enum.GetValues<WarlordPose>();
        foreach (var pose in poses)
        foreach (var prev in new[] { WarlordPose.Idle, WarlordPose.Airborne, WarlordPose.CleaveGap })
        for (int k = 0; k <= 10; k++)
        {
            float p = k / 10f;
            var s = new WarlordArtState
            {
                Pose = pose, Progress = p, PrevPose = prev, PrevProgress = 1f - p, Blend = (k % 4) / 3f,
                Facing = facing, Stride = p, Time = 0.37f * k, Rage = (k % 3) / 2f, Flash = k == 5 ? 1f : 0f,
            };
            int n = WarlordArt.Build(in s, center, radius, verts, colors);
            Assert.InRange(n, 60, WarlordArt.MaxTriangles);
            for (int i = 0; i < n; i++)
            {
                Vector2 a = verts[3 * i], b = verts[3 * i + 1], c = verts[3 * i + 2];
                Assert.True(MathF.Abs(Area2(a, b, c)) > 1e-5f, $"{pose}@{p}: triangle {i} is degenerate");
                foreach (var v in new[] { a, b, c })
                {
                    Assert.True(float.IsFinite(v.X) && float.IsFinite(v.Y));
                    Assert.InRange(v.X - center.X, -3.45f * radius, 3.45f * radius);
                    Assert.InRange(v.Y - center.Y, -3.05f * radius, 3.05f * radius);
                }
            }
        }
    }

    [Fact]
    public void Build_IsDeterministic_AndSanitizesGarbage()
    {
        var v1 = new Vector2[WarlordArt.MaxTriangles * 3]; var c1 = new Color[WarlordArt.MaxTriangles];
        var v2 = new Vector2[WarlordArt.MaxTriangles * 3]; var c2 = new Color[WarlordArt.MaxTriangles];
        var s = new WarlordArtState { Pose = WarlordPose.CleaveHit2, Progress = 0.4f, PrevPose = WarlordPose.CleaveGap,
                                      PrevProgress = 0.9f, Blend = 0.5f, Facing = -1, Time = 2.3f, Rage = 0.7f };
        int n1 = WarlordArt.Build(in s, Vector2.Zero, 15f, v1, c1);
        int n2 = WarlordArt.Build(in s, Vector2.Zero, 15f, v2, c2);
        Assert.Equal(n1, n2);
        for (int i = 0; i < n1 * 3; i++) Assert.Equal(v1[i], v2[i]);
        for (int i = 0; i < n1; i++) Assert.Equal(c1[i], c2[i]);

        var bad = new WarlordArtState { Pose = (WarlordPose)200, Progress = float.NaN, PrevPose = (WarlordPose)99,
                                        Blend = float.PositiveInfinity, Time = float.NaN, Rage = -3f };
        Assert.InRange(WarlordArt.Build(in bad, Vector2.Zero, 15f, v1, c1), 60, WarlordArt.MaxTriangles);
    }

    // The figure is drawn grounded: in the standing poses the blade never dips under the
    // floor line (centre + R), including blends between poses that swing it front to back.
    [Fact]
    public void GroundedPoses_KeepTheBladeAboveTheFloor()
    {
        var verts = new Vector2[WarlordArt.MaxTriangles * 3]; var colors = new Color[WarlordArt.MaxTriangles];
        foreach (var pose in new[] { WarlordPose.CleaveWindup, WarlordPose.RamWindup, WarlordPose.LeapCrouch, WarlordPose.Idle })
        for (int k = 0; k <= 20; k++)
        {
            var s = new WarlordArtState { Pose = pose, Progress = k / 20f, PrevPose = pose, Blend = 1f, Facing = 1 };
            int n = WarlordArt.Build(in s, Vector2.Zero, 15f, verts, colors);
            for (int i = 0; i < n * 3; i++) Assert.True(verts[i].Y <= 15f * 1.03f, $"{pose}@{k / 20f}: y {verts[i].Y}");
        }
    }

    [Theory]
    [InlineData(0.20f, WarlordPose.CleaveWindup)]
    [InlineData(0.47f, WarlordPose.CleaveHit1)]
    [InlineData(0.65f, WarlordPose.CleaveGap)]
    [InlineData(0.84f, WarlordPose.CleaveHit2)]
    [InlineData(1.20f, WarlordPose.CleaveRecover)]
    public void PoseFor_SplitsTheCleaveAtItsHitBoundaries(float t, WarlordPose expected)
    {
        var v = new EnemyActionVars { TimeInState = t, WindupDuration = 0.42f, ActiveDuration = 0.48f, RecoveryDuration = 0.75f };
        var pose = WarlordSprite.PoseFor(WarlordController.Cleave, in v, false, false, Vector2.Zero, 0f, out float p);
        Assert.Equal(expected, pose);
        Assert.InRange(p, 0f, 1f);
    }

    [Fact]
    public void Warlord_GetsItsCodeBuiltFigure_AndSyncSpriteTracksTheBody()
    {
        var boss = new WarlordEnemy(new Vector2(40f, -12f));
        var sprite = Assert.IsType<WarlordSprite>(boss.Sprite);
        boss.SyncSprite();
        sprite.Update(1f / 60f);
        Assert.Equal(boss.Body.Position, sprite.Position);
        Assert.Equal(WarlordPose.Idle, sprite.State.Pose);
    }
}
