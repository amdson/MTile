using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The Zeus boss's figure: the code-built stone statue of ZeusArt, drawn through
// DrawContext.FillTriangles. Zeus is a BlueprintEnemy, so it is fed through
// IEnemySpriteSync: every rendered frame Sync reads the running action (ZeusEnemy.Bolt /
// Strike / Sweep / Column), its phase and progress, and the aim the beam leaves along
// (the sweep's CURRENT swept direction), and this eases between poses (PoseBlend) on
// the render clock. Recovery is Idle: the arm settles back over a slow blend. Render-only.
public sealed class ZeusSprite : Sprite, IEnemySpriteSync
{
    private readonly Vector2[] _verts  = new Vector2[ZeusArt.MaxTriangles * 3];
    private readonly Color[]   _colors = new Color[ZeusArt.MaxTriangles];
    // Stateless copy, only for its swept-direction maths (same pattern as PrismEnemy._dash).
    private readonly ZeusSweepAction _sweep = new();
    private PoseBlend _blend;
    private float   _time, _progress;
    private int     _facing = 1;
    private Vector2 _aim;

    public ZeusArtPose Pose => (ZeusArtPose)_blend.Pose;

    public void Sync(EnemyEntity owner)
    {
        Position = owner.Body.Position;
        ref readonly var v = ref owner.CurrentActionVars;
        int   action = owner.CurrentActionIndex;
        float t      = owner.CurrentActionTime;
        bool  windup = t < v.WindupDuration;
        bool  active = !windup && t < v.WindupDuration + v.ActiveDuration;
        float wp = MathHelper.Clamp(t / MathF.Max(v.WindupDuration, 1e-4f), 0f, 1f);
        float ap = MathHelper.Clamp((t - v.WindupDuration) / MathF.Max(v.ActiveDuration, 1e-4f), 0f, 1f);

        var pose = ZeusArtPose.Idle;
        float progress = 0f;
        if (windup || active)
        {
            switch (action)
            {
                case ZeusEnemy.Bolt:   pose = windup ? ZeusArtPose.BoltCharge   : ZeusArtPose.BoltFire;    break;
                case ZeusEnemy.Strike: pose = windup ? ZeusArtPose.StrikeTell   : ZeusArtPose.StrikeFlick; break;
                case ZeusEnemy.Sweep:  pose = windup ? ZeusArtPose.SweepCharge  : ZeusArtPose.SweepRake;   break;
                case ZeusEnemy.Column: pose = windup ? ZeusArtPose.ColumnCharge : ZeusArtPose.ColumnFire;  break;
            }
            if (pose != ZeusArtPose.Idle) progress = windup ? wp : ap;
        }

        if (action >= 0 && action != ZeusEnemy.Column)
            _aim = action == ZeusEnemy.Sweep && active ? _sweep.SweptDir(in v) : ZeusBeam.Dir(in v);
        _facing   = action >= 0 && v.LockedFacing != 0 ? v.LockedFacing : (owner.Facing == 0 ? 1 : owner.Facing);
        _progress = progress;

        // Firing snaps in; a tell eases in; settling back to the statue's rest is slow.
        float seconds = pose switch
        {
            ZeusArtPose.BoltFire or ZeusArtPose.StrikeFlick or ZeusArtPose.SweepRake or ZeusArtPose.ColumnFire => 0.04f,
            ZeusArtPose.StrikeTell => 0.06f,
            ZeusArtPose.Idle       => 0.35f,
            _                      => 0.15f,
        };
        _blend.Set((int)pose, seconds);
    }

    public ZeusArtState State => new()
    {
        Pose     = (ZeusArtPose)_blend.Pose,
        PrevPose = (ZeusArtPose)_blend.Prev,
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
        int n = ZeusArt.Build(in s, Position, _verts, _colors);
        ctx.FillTriangles(new ReadOnlySpan<Vector2>(_verts, 0, n * 3), new ReadOnlySpan<Color>(_colors, 0, n));
    }
}
