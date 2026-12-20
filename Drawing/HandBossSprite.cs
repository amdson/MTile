using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// The Hand boss's look (Entities/Enemies/Types/HandBossEnemy.cs). Render-only: the entity's
// SyncSprite copies its gesture id / phase / weight / aim / facing / hit stamp in here, and
// Draw blends the open hand toward that gesture's pose (HandBossFigure, triangles through
// DrawContext.FillTriangle). The hurt flinch is purely presentational: a change in the
// entity's HitGeneration starts a short render-clock recoil layered over whatever gesture
// is playing.
public sealed class HandBossSprite : Sprite
{
    public HandGesture Gesture;
    public float       Phase;
    public float       Weight;
    public float       Aim;
    public int         Facing = 1;
    public int         HitGeneration;

    // The figure is ~90 px tall at scale 1 (fingertips -50, wrist +40); at 0.7 the palm and
    // finger roots fill the 34 x 46 hurtbox and the fingertips/wrist reach a little past it.
    public const float FigureScale = 0.7f;
    private const float HurtSeconds = 0.3f;

    private static readonly Color Fill = new(20, 12, 30);
    private static readonly Color Rim  = new(150, 90, 255);

    private readonly List<Vector2> _scratch = new(1024);
    private int   _seenHitGeneration = int.MinValue;
    private float _hurtClock = HurtSeconds;
    private float _clock;

    public override void Update(float dt)
    {
        _clock += dt;
        if (_hurtClock < HurtSeconds) _hurtClock += dt;
    }

    public override void Draw(DrawContext ctx)
    {
        if (!Visible) return;
        if (_seenHitGeneration == int.MinValue) _seenHitGeneration = HitGeneration;
        else if (HitGeneration != _seenHitGeneration) { _seenHitGeneration = HitGeneration; _hurtClock = 0f; }

        float breath = 0.5f + 0.5f * MathF.Sin(_clock * 1.7f);
        var pose = HandBossFigure.Rest(breath);
        if (Gesture != HandGesture.Open && Weight > 0f)
            pose = HandPose.Lerp(pose, HandBossFigure.PoseFor(Gesture, Phase, Aim), Weight);
        if (_hurtClock < HurtSeconds && Gesture != HandGesture.Death)
        {
            float k = _hurtClock / HurtSeconds;
            var hurt = HandBossFigure.PoseFor(HandGesture.Hurt, 0f, Aim);
            pose = HandPose.Lerp(pose, hurt, 1f - k);
        }
        HandBossFigure.Draw(ctx, in pose, Position, FigureScale * Scale, Facing,
                            Fill, Rim, 1.2f, Flash, _scratch);
    }
}
