using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Draws the Warden as the code-built figure in WardenArt, through
// DrawContext.FillTriangles. Render-only: WardenEnemy.SyncSprite feeds it the enemy's
// public state each rendered frame (PoseFor below is the whole state -> pose mapping);
// it keeps its own render clocks (pose cross-fade, gait, open-glow ease) and writes
// nothing back to the sim.
public sealed class WardenSprite : Sprite
{
    // Cross-fade between poses, so a phase boundary never pops.
    public const float BlendSeconds = 0.08f;
    // World px travelled per full gait cycle (two steps). The walk is 32 px/s.
    private const float StrideLength = 28f;
    // The open glow rises fast (the windup is the read) and cools slower.
    private const float OpenRiseRate = 12f, OpenFallRate = 4f;

    private readonly Vector2[] _verts  = new Vector2[WardenArt.MaxTriangles * 3];
    private readonly Color[]   _colors = new Color[WardenArt.MaxTriangles];
    private readonly float _halfHeight;

    private WardenArtState _s;
    private bool  _primed;
    private float _speedX, _gait;
    private float _openTarget;

    public WardenSprite(float halfHeight)
    {
        _halfHeight = halfHeight;
        _s = new WardenArtState { Pose = WardenPose.Idle, PrevPose = WardenPose.Idle, Blend = 1f, Facing = 1 };
    }

    public WardenArtState State => _s;

    // Called from SyncSprite every rendered frame, before Update.
    public void Sync(WardenPose pose, float progress, int facing, bool open, float speedX)
    {
        if (pose == WardenPose.Walk) progress = _gait;
        if (!_primed || pose != _s.Pose)
        {
            _s.PrevPose     = _primed ? _s.Pose : pose;
            _s.PrevProgress = _primed ? _s.Progress : progress;
            _s.Blend        = _primed ? 0f : 1f;
            _s.Pose         = pose;
            _primed         = true;
        }
        _s.Progress = progress;
        _s.Facing   = facing >= 0 ? 1 : -1;
        _speedX     = speedX;
        _openTarget = open ? 1f : 0f;
    }

    public override void Update(float dt)
    {
        if (!(dt > 0f)) return;
        _s.Time += dt;
        _s.Blend = MathF.Min(1f, _s.Blend + dt / BlendSeconds);
        _gait    = Frac(_gait + MathF.Abs(_speedX) * dt / StrideLength);
        float rate = _openTarget > _s.Open ? OpenRiseRate : OpenFallRate;
        _s.Open = MathHelper.Clamp(_s.Open + MathF.Sign(_openTarget - _s.Open) * MathF.Min(MathF.Abs(_openTarget - _s.Open), rate * dt), 0f, 1f);
    }

    public override void Draw(DrawContext ctx)
    {
        if (!Visible) return;
        _s.Flash = Flash;
        int n = WardenArt.Build(in _s, Position, _halfHeight * Scale, _verts, _colors);
        ctx.FillTriangles(new ReadOnlySpan<Vector2>(_verts, 0, n * 3), new ReadOnlySpan<Color>(_colors, 0, n));
    }

    // ── State -> pose ────────────────────────────────────────────────────────
    // A pure function of the enemy's public, snapshotted state. `action` is
    // CurrentActionIndex (0 = the smash, -1 idle); phases come from the durations the
    // smash stamps into its vars.
    public static WardenPose PoseFor(int action, in EnemyActionVars v, bool airborne, Vector2 velocity,
                                     float time, out float progress)
    {
        if (action >= 0)
        {
            float t = v.TimeInState, w = v.WindupDuration, act = v.ActiveDuration;
            if (t < w)       { progress = Ratio(t, w); return WardenPose.SmashWindup; }
            if (t < w + act) { progress = Ratio(t - w, act); return WardenPose.SmashImpact; }
            progress = Ratio(t - w - act, v.RecoveryDuration);
            return WardenPose.SmashRecover;
        }
        if (airborne) { progress = MathHelper.Clamp(0.5f + velocity.Y / 400f, 0f, 1f); return WardenPose.Hop; }
        if (MathF.Abs(velocity.X) > 6f) { progress = 0f; return WardenPose.Walk; }
        progress = Frac(time * 0.4f);
        return WardenPose.Idle;
    }

    private static float Ratio(float a, float b) => b > 1e-5f ? MathHelper.Clamp(a / b, 0f, 1f) : 1f;

    private static float Frac(float x) => x - MathF.Floor(x);
}
