using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Drawing;

// The code-built Warden figure (Drawing/WardenArt) and its state -> pose mapping
// (Drawing/WardenSprite.PoseFor). Geometry only: no GraphicsDevice needed.
public class WardenArtTests
{
    private static float Area2(Vector2 a, Vector2 b, Vector2 c)
        => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    [Theory]
    [InlineData(15f, 1)]
    [InlineData(8f, -1)]
    [InlineData(24f, 1)]
    public void Build_EmitsNonDegenerateBoundedTriangles_ForEveryPoseAndBlend(float halfHeight, int facing)
    {
        var verts  = new Vector2[WardenArt.MaxTriangles * 3];
        var colors = new Color[WardenArt.MaxTriangles];
        var center = new Vector2(150f, -40f);
        foreach (var pose in Enum.GetValues<WardenPose>())
        foreach (var prev in new[] { WardenPose.Idle, WardenPose.Hop, WardenPose.SmashImpact })
        for (int k = 0; k <= 10; k++)
        {
            float p = k / 10f;
            var s = new WardenArtState
            {
                Pose = pose, Progress = p, PrevPose = prev, PrevProgress = 1f - p, Blend = (k % 4) / 3f,
                Facing = facing, Open = (k % 3) / 2f, Time = 0.41f * k, Flash = k == 5 ? 1f : 0f,
            };
            int n = WardenArt.Build(in s, center, halfHeight, verts, colors);
            Assert.InRange(n, 50, WardenArt.MaxTriangles);
            for (int i = 0; i < n; i++)
            {
                Vector2 a = verts[3 * i], b = verts[3 * i + 1], c = verts[3 * i + 2];
                Assert.True(MathF.Abs(Area2(a, b, c)) > 1e-5f, $"{pose}@{p}: triangle {i} is degenerate");
                foreach (var v in new[] { a, b, c })
                {
                    Assert.True(float.IsFinite(v.X) && float.IsFinite(v.Y));
                    Assert.InRange(v.X - center.X, -2.65f * halfHeight, 2.65f * halfHeight);
                    Assert.InRange(v.Y - center.Y, -2.65f * halfHeight, 2.65f * halfHeight);
                }
            }
        }
    }

    [Fact]
    public void Build_IsDeterministic_AndOpenChangesTheLook()
    {
        var v1 = new Vector2[WardenArt.MaxTriangles * 3]; var c1 = new Color[WardenArt.MaxTriangles];
        var v2 = new Vector2[WardenArt.MaxTriangles * 3]; var c2 = new Color[WardenArt.MaxTriangles];
        var s = new WardenArtState { Pose = WardenPose.SmashWindup, Progress = 0.6f, PrevPose = WardenPose.Walk,
                                     PrevProgress = 0.3f, Blend = 0.5f, Facing = -1, Open = 1f, Time = 1.7f };
        int n1 = WardenArt.Build(in s, Vector2.Zero, 15f, v1, c1);
        int n2 = WardenArt.Build(in s, Vector2.Zero, 15f, v2, c2);
        Assert.Equal(n1, n2);
        for (int i = 0; i < n1 * 3; i++) Assert.Equal(v1[i], v2[i]);
        for (int i = 0; i < n1; i++) Assert.Equal(c1[i], c2[i]);

        // Closed vs open: same pose, different colours (the glowing seams are the read).
        s.Open = 0f;
        int n3 = WardenArt.Build(in s, Vector2.Zero, 15f, v2, c2);
        bool differs = n3 != n1;
        for (int i = 0; !differs && i < n1; i++) differs = c1[i] != c2[i];
        Assert.True(differs);
    }

    [Theory]
    [InlineData(0.30f, WardenPose.SmashWindup)]
    [InlineData(0.80f, WardenPose.SmashImpact)]
    [InlineData(1.20f, WardenPose.SmashRecover)]
    public void PoseFor_FollowsTheSmashPhases(float t, WardenPose expected)
    {
        var v = new EnemyActionVars { TimeInState = t, WindupDuration = 0.75f, ActiveDuration = 0.10f, RecoveryDuration = 0.85f };
        Assert.Equal(expected, WardenSprite.PoseFor(0, in v, false, Vector2.Zero, 0f, out float p));
        Assert.InRange(p, 0f, 1f);
    }

    [Fact]
    public void Warden_GetsItsCodeBuiltFigure_AndSyncSpriteTracksTheBody()
    {
        var warden = new WardenEnemy(new Vector2(-30f, 64f));
        var sprite = Assert.IsType<WardenSprite>(warden.Sprite);
        warden.SyncSprite();
        sprite.Update(1f / 60f);
        Assert.Equal(warden.Body.Position, sprite.Position);
        Assert.Equal(WardenPose.Idle, sprite.State.Pose);
        Assert.Equal(0f, sprite.State.Open);
    }
}
