using System;
using Microsoft.Xna.Framework;

namespace MTile;

public class Camera
{
    public Vector2 Position;
    public float Zoom = 1.55f;
    // The zoom, in screen points, that hand-movement thresholds were tuned at. Gestures are
    // measured as if the camera were always here (ScreenToGesture), so changing Zoom or
    // GameConfig.CameraZoom never changes how far a swipe has to travel. Not a view setting.
    public const float CanonicalZoom = 3.5f;
    // Section 3B (GAMEPLAY_VISUAL_POLISH.md): canonical horizontal world span for versus
    // stages (1470 logical pt / 3.5x = 420 world units) and maximum aspect ratio before
    // pillarbox bars frame a centered 16:9 play area.
    public const float VersusVisibleWorldWidth = 420f;
    public const float MaxVersusAspect         = 16f / 9f;

    public readonly struct VersusViewLayout
    {
        public readonly float     LogicalZoom;
        public readonly float     PixelZoom;
        public readonly Rectangle PlayAreaPx;
        public readonly bool      HasPillarbox;

        public VersusViewLayout(float logicalZoom, float pixelZoom, Rectangle playAreaPx, bool hasPillarbox)
        {
            LogicalZoom  = logicalZoom;
            PixelZoom    = pixelZoom;
            PlayAreaPx   = playAreaPx;
            HasPillarbox = hasPillarbox;
        }
    }

    // Derives the versus-mode zoom and centered <=16:9 play area from the physical viewport
    // size and backing scale so every window width and DPI shows the exact same 420 world
    // units horizontally without cropping jump height on ultrawide monitors.
    public static VersusViewLayout ComputeVersusView(int viewportWidthPx, int viewportHeightPx, float dpiScale)
    {
        float scale = MathF.Max(1f, dpiScale);
        int w = Math.Max(1, viewportWidthPx);
        int h = Math.Max(1, viewportHeightPx);

        float logicalW    = w / scale;
        float logicalH    = h / scale;
        float maxLogicalW = logicalH * MaxVersusAspect;

        bool pillarbox = logicalW > maxLogicalW + 0.5f;
        int playW = pillarbox ? Math.Clamp((int)MathF.Round(h * MaxVersusAspect), 1, w) : w;
        int playX = (w - playW) / 2;

        float playLogicalW = playW / scale;
        float logicalZoom  = playLogicalW / VersusVisibleWorldWidth;
        float pixelZoom    = logicalZoom * scale;
        return new VersusViewLayout(logicalZoom, pixelZoom, new Rectangle(playX, 0, playW, h), pillarbox);
    }
    public float Buffer = 150f;
    // Per-second rate the camera lerps vertically toward the target when not
    // pinned to a dead-zone edge. Without this, a jump apex snaps the camera
    // up — but on landing the player drops back inside the (now-shifted) dead
    // zone, so the camera stays high. The relax pulls Y back down toward the
    // target each frame; slow enough that jumps still feel punchy, fast enough
    // that the screen recenters between platforms.
    public float VerticalRelaxRate = 10f;

    // Screen shake + micro-zoom punch (Plans/HIT_FEEL_PLAN.md phase 4, todo N.3 & O).
    // Combines an initial directional kick along LastHitDir (damped oscillation) with
    // smooth C1 value-noise rumble scaled by trauma², plus a brief micro-zoom punch on
    // heavy/sweet-spot/parry contacts. Decay slows while a local hitstop is active so
    // impact feel holds through the freeze instead of burning out before thaw.
    // Strictly render-only: applied ONLY in GetDrawTransform, NEVER in GetTransform.
    private const float ShakeDecayPerSecond   = 3.4f;
    private const float MaxRumblePx           = 8.5f;
    private const float MaxKickPx             = 6.5f;
    private const float KickDecayRate         = 14f;
    private const float KickOscRadPerSec      = 38f;
    private const float NoiseFrequency        = 24f;
    private const float HitstopDecayScale     = 0.25f;
    private const float ZoomPunchDecayRate    = 11f;
    private const float ZoomPunchHitstopScale = 0.15f;
    private const float MaxZoomPunch          = 0.08f;

    private float   _shakeTrauma;
    private Vector2 _kickVec;
    private float   _kickTime;
    private float   _noiseTime;
    private int     _noiseSeed = 1;
    private Vector2 _shakeOffset;
    private float   _zoomPunch;
    private bool    _hitstopFrozen;

    public Vector2 ShakeOffset     => _shakeOffset;
    public float   ZoomPunchAmount => _zoomPunch;

    public void SetHitstopFrozen(bool frozen) => _hitstopFrozen = frozen;

    public void Shake(float trauma) => Shake(trauma, Vector2.Zero);

    public void Shake(float trauma, Vector2 dir)
    {
        if (trauma <= 0f) return;

        if (_shakeTrauma <= 0.001f && _kickVec.LengthSquared() <= 0.001f)
        {
            _noiseSeed++;
            _noiseTime = 0.35f;
        }

        _shakeTrauma = MathF.Min(1f, _shakeTrauma + trauma);

        if (dir.LengthSquared() > 1e-4f)
        {
            var d = Vector2.Normalize(dir);
            _kickVec += d * (trauma * MaxKickPx);
            float lenSq = _kickVec.LengthSquared();
            if (lenSq > MaxKickPx * MaxKickPx)
                _kickVec *= MaxKickPx / MathF.Sqrt(lenSq);
            _kickTime = 0f;
        }

        // Update immediately so Draw on the impact frame shows frame-0 kick without
        // waiting for next frame's TrackTarget call.
        _shakeOffset = ComputeShakeOffset();
    }

    public void ZoomPunch(float amount)
    {
        if (amount <= 0f) return;
        _zoomPunch = MathF.Min(MaxZoomPunch, _zoomPunch + amount);
    }

    private Vector2 ComputeShakeOffset()
    {
        Vector2 offset = Vector2.Zero;
        bool hasKick = _kickVec.LengthSquared() > 0f;
        if (hasKick)
            offset += _kickVec * MathF.Cos(_kickTime * KickOscRadPerSec);
        if (_shakeTrauma > 0f)
        {
            // When a directional kick is active, let frame 0 land cleanly along `dir`
            // and blend the smooth rumble in over the next ~1-2 frames.
            float rumbleWeight = hasKick ? MathF.Min(1f, _kickTime * 40f) : 1f;
            float mag = _shakeTrauma * _shakeTrauma * MaxRumblePx * rumbleWeight;
            if (mag > 0f)
            {
                offset += new Vector2(
                    ValueNoise1D(_noiseTime, _noiseSeed),
                    ValueNoise1D(_noiseTime, _noiseSeed + 97)) * mag;
            }
        }
        return offset;
    }

    private static float ValueNoise1D(float t, int seed)
    {
        int i0 = (int)MathF.Floor(t);
        float f = t - i0;
        float u = f * f * (3f - 2f * f);
        float a = Hash1D(i0, seed);
        float b = Hash1D(i0 + 1, seed);
        return a + (b - a) * u;
    }

    private static float Hash1D(int x, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + seed * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFu) / 32767.5f - 1f;
        }
    }

    // Moves the camera only when target crosses inside the buffer boundary,
    // then bleeds Y toward the target so vertical excursions self-recover.
    public void TrackTarget(Vector2 target, Vector2 screenCenter, float dt)
    {
        if (dt > 0f)
        {
            float decayMul = _hitstopFrozen ? HitstopDecayScale : 1f;
            float effDt    = dt * decayMul;

            if (_shakeTrauma > 0f || _kickVec.LengthSquared() > 0f)
            {
                _noiseTime += dt * (_hitstopFrozen ? 0.65f : 1f) * NoiseFrequency;
                if (_shakeTrauma > 0f)
                    _shakeTrauma = MathF.Max(0f, _shakeTrauma - ShakeDecayPerSecond * effDt);
                if (_kickVec.LengthSquared() > 0f)
                {
                    _kickTime += dt * (_hitstopFrozen ? 0.45f : 1f);
                    _kickVec  *= MathF.Exp(-KickDecayRate * effDt);
                    if (_kickVec.LengthSquared() < 0.0025f) _kickVec = Vector2.Zero;
                }
                _shakeOffset = ComputeShakeOffset();
            }
            else
            {
                _shakeOffset = Vector2.Zero;
            }

            if (_zoomPunch > 0f)
            {
                float zoomEffDt = dt * (_hitstopFrozen ? ZoomPunchHitstopScale : 1f);
                _zoomPunch *= MathF.Exp(-ZoomPunchDecayRate * zoomEffDt);
                if (_zoomPunch < 0.0005f) _zoomPunch = 0f;
            }
        }
        else if (_shakeTrauma <= 0f && _kickVec.LengthSquared() <= 0f)
        {
            _shakeOffset = Vector2.Zero;
        }

        float halfW = screenCenter.X / Zoom;
        float halfH = screenCenter.Y / Zoom;
        // Buffer is world-units, but the visible half-extents shrink with zoom; cap the
        // margin so the dead zone can't invert (halfExtent < Buffer would pin the camera
        // OFF-center — vertically it parked above the player at high zoom, horizontally
        // it jittered between the two crossed clamps). At the cap the zone is a point:
        // the camera locks to the target, the right behavior for a tight zoom.
        float bufX = MathF.Min(Buffer, halfW);
        float bufY = MathF.Min(Buffer, halfH);

        if (target.X < Position.X - halfW + bufX)
            Position.X = target.X + halfW - bufX;
        else if (target.X > Position.X + halfW - bufX)
            Position.X = target.X - halfW + bufX;

        if (target.Y < Position.Y - halfH + bufY)
            Position.Y = target.Y + halfH - bufY;
        else if (target.Y > Position.Y + halfH - bufY)
            Position.Y = target.Y - halfH + bufY;

        if (dt > 0f && VerticalRelaxRate > 0f)
        {
            float k = MathF.Min(1f, VerticalRelaxRate * dt);
            Position.Y += (target.Y - Position.Y) * k;
        }
    }

    // Unshaken — this is what ScreenToWorld inverts to recover MouseWorldPosition,
    // which feeds PlayerInput and therefore the sim. Screen shake is non-deterministic
    // render jitter (Random, no snapshot); if it leaked into here it would leak into
    // sim-affecting aim input — a determinism hazard, not just a visual one.
    public Matrix GetTransform(Vector2 screenCenter) =>
        Matrix.CreateTranslation(-Position.X, -Position.Y, 0f)
        * Matrix.CreateScale(Zoom, Zoom, 1f)
        * Matrix.CreateTranslation(screenCenter.X, screenCenter.Y, 0f);

    // Shake + micro-zoom punch included — use this one for drawing (SpriteBatch.Begin,
    // primitive passes). Never invert this for input; see GetTransform's note above.
    public Matrix GetDrawTransform(Vector2 screenCenter)
    {
        float drawZoom = Zoom * (1f + _zoomPunch);
        return Matrix.CreateTranslation(-Position.X - _shakeOffset.X, -Position.Y - _shakeOffset.Y, 0f)
             * Matrix.CreateScale(drawZoom, drawZoom, 1f)
             * Matrix.CreateTranslation(screenCenter.X, screenCenter.Y, 0f);
    }

    public Vector2 ScreenToWorld(Vector2 screenPos, Vector2 screenCenter) =>
        Vector2.Transform(screenPos, Matrix.Invert(GetTransform(screenCenter)));

    // PlayerInput.MouseGesturePosition: ScreenToWorld at CanonicalZoom instead of Zoom.
    // screenPos/screenCenter are pixels; dpiScale is pixels per point.
    public Vector2 ScreenToGesture(Vector2 screenPos, Vector2 screenCenter, float dpiScale) =>
        Position + (screenPos - screenCenter) / (CanonicalZoom * dpiScale);
}
