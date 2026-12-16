using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Render-only animated sprite for tutorial training dummies (TutorialComboDummy,
// TutorialShieldDummy, TutorialThrowDummy). Reads the owning entity's snapshotted
// HitGeneration / LastHitDir / LastHitImpulse during SyncSprite and drives a damped
// spring wobble around the dummy's base (or center for the free-body throw dummy)
// with subtle hit squash — zero sim state touched.
public sealed class TrainingDummySprite : Sprite
{
    public enum Style { Combo, Shield, Throw }

    private const float SpringOmega = 26f;   // rad/s (~4 Hz wooden-post snap-back)
    private const float SpringZeta  = 0.26f; // underdamped so it rings 2-3 times
    private const float MaxTiltRad  = 0.52f; // ~30 deg peak lean

    private readonly Style _style;
    private readonly float _w;
    private readonly float _h;

    private int   _lastHitGen;
    private int   _lastClankGen;
    private float _tilt;
    private float _tiltVel;
    private float _squash;   // 0..1 hit compression, decays smoothly

    public float Tilt   => _tilt;
    public float Squash => _squash;

    public TrainingDummySprite(Style style, float width, float height)
    {
        _style = style;
        _w     = width;
        _h     = height;
    }

    public void SyncFrom(Entity owner, int clankGen = 0, Vector2 clankDir = default)
    {
        Position = owner.Body.Position;
        Tint     = owner.Color;
        if (owner.HitGeneration != _lastHitGen)
        {
            _lastHitGen = owner.HitGeneration;
            Kick(owner.LastHitDir, Math.Clamp(owner.LastHitImpulse / 280f, 0.7f, 1.5f));
        }
        if (clankGen != _lastClankGen)
        {
            _lastClankGen = clankGen;
            Kick(clankDir, 0.45f);
        }
    }

    private void Kick(Vector2 dir, float strength)
    {
        float sign = MathF.Abs(dir.X) > 0.15f ? MathF.Sign(dir.X) : (_tilt >= 0f ? -1f : 1f);
        _tilt    = Math.Clamp(_tilt + sign * 0.16f * strength, -MaxTiltRad, MaxTiltRad);
        _tiltVel = Math.Clamp(_tiltVel + sign * 11f * strength, -18f, 18f);
        _squash  = MathF.Min(1f, _squash + 0.65f * strength);
    }

    public override void Update(float dt)
    {
        if (dt <= 0f) return;
        float step = MathF.Min(dt, 1f / 30f);
        // Semi-implicit Euler spring-damper toward 0.
        float acc = -SpringOmega * SpringOmega * _tilt - 2f * SpringZeta * SpringOmega * _tiltVel;
        _tiltVel += acc * step;
        _tilt     = Math.Clamp(_tilt + _tiltVel * step, -MaxTiltRad, MaxTiltRad);
        if (MathF.Abs(_tilt) < 1e-4f && MathF.Abs(_tiltVel) < 1e-3f) { _tilt = 0f; _tiltVel = 0f; }
        _squash = MathF.Max(0f, _squash - step * 4.5f);
    }

    public override void Draw(DrawContext ctx)
    {
        if (!Visible) return;
        Color fill = HitFlashTracker.Whiten(Tint, Flash);
        Color dark = HitFlashTracker.Whiten(Color.Lerp(Tint, Color.Black, 0.45f), Flash);
        Color hi   = HitFlashTracker.Whiten(Color.Lerp(Tint, Color.White, 0.30f), Flash);

        float sx = 1f + 0.16f * _squash;
        float sy = 1f - 0.14f * _squash;

        if (_style == Style.Throw)
        {
            float r = _w * 0.5f;
            float rx = r * sx, ry = r * sy;
            var center = Position;
            ctx.Disc(center, MathF.Max(rx, ry), fill);
            ctx.Ring(center, MathF.Max(rx, ry), dark, segments: 14, thickness: 1.4f);
            // Crossed rope bands that rotate with the hit wobble so the spin/recoil reads.
            float c = MathF.Cos(_tilt), s = MathF.Sin(_tilt);
            Vector2 u = new(c, s), v = new(-s, c);
            ctx.Line(center - u * (r * 0.72f), center + u * (r * 0.72f), dark, 1.4f);
            ctx.Line(center - v * (r * 0.72f), center + v * (r * 0.72f), hi, 1.1f);
            return;
        }

        // Standing post dummy (Combo / Shield): pivot around bottom center so hits rock it on its stand.
        var pivot = Position + new Vector2(0f, _h * 0.5f);
        float cos = MathF.Cos(_tilt), sin = MathF.Sin(_tilt);
        Vector2 Xf(float lx, float ly)
        {
            float x = lx * sx, y = ly * sy;
            return pivot + new Vector2(x * cos - y * sin, x * sin + y * cos);
        }

        // Fixed wooden base pad (stays planted while the post rocks above it).
        ctx.Line(pivot + new Vector2(-_w * 0.65f, 0f), pivot + new Vector2(_w * 0.65f, 0f), dark, 2.5f);

        // Central post + torso body block + crossbar shoulders + head.
        float hw = _w * 0.46f;
        var bl = Xf(-hw, -4f);
        var br = Xf( hw, -4f);
        var tr = Xf( hw, -_h * 0.78f);
        var tl = Xf(-hw, -_h * 0.78f);
        ctx.Line(Xf(0f, 0f), Xf(0f, -_h * 0.92f), dark, 3.2f);
        // Body fill via thick slanted vertical stroke + outline frame.
        ctx.Line(Xf(0f, -5f), Xf(0f, -_h * 0.76f), fill, _w * 0.88f * sx);
        ctx.Line(bl, br, dark, 1.3f);
        ctx.Line(br, tr, dark, 1.3f);
        ctx.Line(tr, tl, dark, 1.3f);
        ctx.Line(tl, bl, dark, 1.3f);
        // Crossed target straps / shield crest on torso.
        if (_style == Style.Shield)
        {
            ctx.Line(Xf(-hw * 0.65f, -_h * 0.56f), Xf(hw * 0.65f, -_h * 0.56f), hi, 1.8f);
            ctx.Line(Xf(0f, -_h * 0.70f), Xf(0f, -_h * 0.25f), hi, 1.8f);
        }
        else
        {
            ctx.Line(Xf(-hw * 0.7f, -_h * 0.62f), Xf(hw * 0.7f, -_h * 0.28f), dark, 1.3f);
            ctx.Line(Xf( hw * 0.7f, -_h * 0.62f), Xf(-hw * 0.7f, -_h * 0.28f), dark, 1.3f);
        }
        // Head ball atop post.
        var head = Xf(0f, -_h * 0.92f);
        ctx.Disc(head, _w * 0.30f, fill);
        ctx.Ring(head, _w * 0.30f, dark, segments: 12, thickness: 1.2f);
    }
}
