using System;
using Microsoft.Xna.Framework;

namespace MTile;

public enum QuillbackPose { Idle, Run, Crouch, Strike, Ball, Bristle, Dazed }

// The Quillback boss's figure: the code-built armoured dome, quills and spiked ball of
// QuillbackArt, drawn through DrawContext.FillTriangles. QuillbackEnemy.SyncSprite hands
// it the pose its action implies, that phase's progress, the shell fraction (quill
// length) and the storm's open window every rendered frame; this eases between poses
// (PoseBlend) and integrates the ball's roll angle on the render clock. Render-only.
public sealed class QuillbackSprite : Sprite
{
    private readonly Vector2[] _verts  = new Vector2[QuillbackArt.MaxTriangles * 3];
    private readonly Color[]   _colors = new Color[QuillbackArt.MaxTriangles];
    private PoseBlend _blend;
    private float _time, _progress, _shield = 1f, _open, _spin, _velocityX;
    private int   _facing = 1;

    public QuillbackPose Pose => (QuillbackPose)_blend.Pose;

    public void Set(QuillbackPose pose, float progress, int facing, float shield, bool open, float velocityX)
    {
        // Curling up and the swipe are quick; uncurling and settling ease.
        float seconds = pose is QuillbackPose.Ball or QuillbackPose.Bristle or QuillbackPose.Strike ? 0.06f : 0.12f;
        _blend.Set((int)pose, seconds);
        _progress  = progress;
        _facing    = facing < 0 ? -1 : 1;
        _shield    = shield;
        _open      = open ? 1f : 0f;
        _velocityX = velocityX;
    }

    public QuillbackArtState State => new()
    {
        Pose     = (QuillbackPose)_blend.Pose,
        PrevPose = (QuillbackPose)_blend.Prev,
        Blend    = _blend.Blend,
        Progress = _progress,
        Time     = _time,
        Facing   = _facing,
        Shield   = _shield,
        // The open storm curl throbs so the punish window reads as live.
        Open     = _open * (0.7f + 0.3f * MathF.Sin(_time * 18f)),
        Spin     = _spin,
        Flash    = Flash,
    };

    public override void Update(float dt)
    {
        _time += dt;
        _blend.Advance(dt);
        // The ball rolls with its ground speed (a spin in place still turns); the storm
        // curl turns slowly. Wrapped so a long fight never loses float precision.
        var pose = (QuillbackPose)_blend.Pose;
        float rate = 0f;
        if (pose == QuillbackPose.Ball)
            rate = MathF.Abs(_velocityX) > 60f ? _velocityX / QuillbackEnemy.HalfHeight : _facing * 14f;
        else if (pose == QuillbackPose.Bristle)
            rate = _facing * 2f;
        _spin = (_spin + rate * dt) % MathHelper.TwoPi;
    }

    public override void Draw(DrawContext ctx)
    {
        if (!Visible) return;
        var s = State;
        int n = QuillbackArt.Build(in s, Position, _verts, _colors);
        ctx.FillTriangles(new ReadOnlySpan<Vector2>(_verts, 0, n * 3), new ReadOnlySpan<Color>(_colors, 0, n));
    }
}
