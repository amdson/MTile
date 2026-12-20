using System;
using Microsoft.Xna.Framework;

namespace MTile;

public enum PrismFigurePose { Idle, Crouch, Dash, Fall, Land, Cast }

// The Prism boss's figure: the code-built crystal core + shard cloak of PrismArt, drawn
// through DrawContext.FillTriangles. PrismEnemy.SyncSprite hands it the pose its action
// implies (PrismDashAction.PoseAt) plus that phase's progress every rendered frame;
// this eases between poses (PoseBlend) on the render clock. Render-only.
public sealed class PrismSprite : Sprite
{
    private readonly Vector2[] _verts  = new Vector2[PrismArt.MaxTriangles * 3];
    private readonly Color[]   _colors = new Color[PrismArt.MaxTriangles];
    private PoseBlend _blend;
    private float     _time;
    private float     _progress;
    private int       _facing = 1;
    private Vector2   _aim;

    public PrismFigurePose Pose => (PrismFigurePose)_blend.Pose;

    public void Set(PrismFigurePose pose, float progress, int facing, Vector2 aim)
    {
        // The burst and the impact are hits: snap into them fast. Everything else eases.
        float seconds = pose is PrismFigurePose.Dash or PrismFigurePose.Land ? 0.05f : 0.12f;
        _blend.Set((int)pose, seconds);
        _progress = progress;
        _facing   = facing < 0 ? -1 : 1;
        if (aim.LengthSquared() > 1e-4f) _aim = Vector2.Normalize(aim);
        else if (pose == PrismFigurePose.Idle) _aim = Vector2.Zero;
    }

    public PrismArtState State => new()
    {
        Pose     = (PrismFigurePose)_blend.Pose,
        PrevPose = (PrismFigurePose)_blend.Prev,
        Blend    = _blend.Blend,
        Progress = _progress,
        Time     = _time,
        Facing   = _facing,
        Aim      = _aim,
        Flash    = Flash,
    };

    public override void Update(float dt)
    {
        _time += dt;
        _blend.Advance(dt);
    }

    public override void Draw(DrawContext ctx)
    {
        if (!Visible) return;
        var s = State;
        int n = PrismArt.Build(in s, Position, _verts, _colors);
        ctx.FillTriangles(new ReadOnlySpan<Vector2>(_verts, 0, n * 3), new ReadOnlySpan<Color>(_colors, 0, n));
    }
}
