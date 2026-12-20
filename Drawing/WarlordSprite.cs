using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Draws the Warlord as the code-built figure in WarlordArt, through
// DrawContext.FillTriangles. Render-only: WarlordEnemy.SyncSprite feeds it the boss's
// public state each rendered frame (PoseFor below is the whole state -> pose mapping);
// it keeps its own render clocks (pose cross-fade, stride, rage ease) and writes
// nothing back to the sim.
public sealed class WarlordSprite : Sprite
{
    // Cross-fade between poses, so a phase boundary never pops.
    public const float BlendSeconds = 0.08f;
    // World px travelled per full gait cycle (two steps). The walk is 62 px/s.
    private const float StrideLength = 52f;

    private readonly Vector2[] _verts  = new Vector2[WarlordArt.MaxTriangles * 3];
    private readonly Color[]   _colors = new Color[WarlordArt.MaxTriangles];
    private readonly float _radius;

    private WarlordArtState _s;
    private bool  _primed;
    private float _speedX;
    private float _rageTarget;

    public WarlordSprite(float radius)
    {
        _radius = radius;
        _s = new WarlordArtState { Pose = WarlordPose.Idle, PrevPose = WarlordPose.Idle, Blend = 1f, Facing = 1 };
    }

    public WarlordArtState State => _s;

    // Called from SyncSprite every rendered frame, before Update.
    public void Sync(WarlordPose pose, float progress, int facing, bool enraged, float speedX)
    {
        if (!_primed || pose != _s.Pose)
        {
            _s.PrevPose     = _primed ? _s.Pose : pose;
            _s.PrevProgress = _primed ? _s.Progress : progress;
            _s.Blend        = _primed ? 0f : 1f;
            _s.Pose         = pose;
            _primed         = true;
        }
        _s.Progress  = progress;
        _s.Facing    = facing >= 0 ? 1 : -1;
        _speedX      = speedX;
        _rageTarget  = enraged ? 1f : 0f;
        // Looping poses read the render clocks directly.
        if (pose == WarlordPose.Walk) _s.Progress = _s.Stride;
    }

    public override void Update(float dt)
    {
        if (!(dt > 0f)) return;
        _s.Time  += dt;
        _s.Blend  = MathF.Min(1f, _s.Blend + dt / BlendSeconds);
        _s.Stride = Frac(_s.Stride + MathF.Abs(_speedX) * dt / StrideLength);
        float k = MathF.Min(1f, dt * 3f);
        _s.Rage += (_rageTarget - _s.Rage) * k;
    }

    public override void Draw(DrawContext ctx)
    {
        if (!Visible) return;
        _s.Flash = Flash;
        int n = WarlordArt.Build(in _s, Position, _radius * Scale, _verts, _colors);
        ctx.FillTriangles(new ReadOnlySpan<Vector2>(_verts, 0, n * 3), new ReadOnlySpan<Color>(_colors, 0, n));
    }

    // ── State -> pose ────────────────────────────────────────────────────────
    // A pure function of the boss's public, snapshotted state. `action` is
    // CurrentActionIndex (WarlordController.Cleave/Ram/Leap/Cage, -1 idle); the phase
    // boundaries come from the durations each action stamps into its vars, plus the
    // two in-active splits it exposes as constants (cleave's hit-1/gap, leap's slam).
    public static WarlordPose PoseFor(int action, in EnemyActionVars v, bool airborne, bool exhausted,
                                      Vector2 velocity, float time, out float progress)
    {
        float t = v.TimeInState, w = v.WindupDuration, act = v.ActiveDuration, rec = v.RecoveryDuration;
        switch (action)
        {
            case WarlordController.Cleave:
            {
                if (t < w) { progress = Ratio(t, w); return WarlordPose.CleaveWindup; }
                float a = t - w;
                float hit1 = WarlordCleaveAction.DefaultHit1Active, gap = WarlordCleaveAction.DefaultGap;
                if (a < hit1) { progress = Ratio(a, hit1); return WarlordPose.CleaveHit1; }
                if (a < gap)  { progress = Ratio(a - hit1, gap - hit1); return WarlordPose.CleaveGap; }
                if (a < act)  { progress = Ratio(a - gap, act - gap); return WarlordPose.CleaveHit2; }
                progress = Ratio(a - act, rec); return WarlordPose.CleaveRecover;
            }
            case WarlordController.Ram:
                if (t < w)       { progress = Ratio(t, w); return WarlordPose.RamWindup; }
                if (t < w + act) { progress = Ratio(t - w, act); return WarlordPose.RamCharge; }
                progress = Ratio(t - w - act, rec); return WarlordPose.RamRecover;
            case WarlordController.Leap:
            {
                if (t < w) { progress = Ratio(t, w); return WarlordPose.LeapCrouch; }
                float slamStart = w + act - WarlordLeapAction.DefaultSlam;
                if (t < slamStart) { progress = AirProgress(velocity.Y); return WarlordPose.Airborne; }
                if (t < w + act)   { progress = Ratio(t - slamStart, WarlordLeapAction.DefaultSlam); return WarlordPose.Slam; }
                progress = Ratio(t - w - act, rec); return WarlordPose.LeapRecover;
            }
            case WarlordController.Cage:
                if (t < w) { progress = Ratio(t, w); return WarlordPose.CageCast; }
                progress = Ratio(t - w, act + rec); return WarlordPose.CageRelease;
        }
        if (exhausted) { progress = Frac(time * 0.45f); return WarlordPose.Exhausted; }
        if (airborne)  { progress = AirProgress(velocity.Y); return WarlordPose.Airborne; }
        if (MathF.Abs(velocity.X) > 8f) { progress = 0f; return WarlordPose.Walk; }
        progress = Frac(time * 0.5f);
        return WarlordPose.Idle;
    }

    // Rising (vy << 0) -> 0, apex -> 0.5, dropping fast -> 1.
    private static float AirProgress(float vy) => MathHelper.Clamp(0.5f + vy / 800f, 0f, 1f);

    private static float Ratio(float a, float b) => b > 1e-5f ? MathHelper.Clamp(a / b, 0f, 1f) : 1f;

    private static float Frac(float x) => x - MathF.Floor(x);
}
