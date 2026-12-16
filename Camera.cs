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

    // Section 3C (GAMEPLAY_VISUAL_POLISH.md): two-player versus framing camera.
    // 12% horizontal insets on each side -> h = 0.38 * playWidthWorld (~159.6 at 420w).
    // Desired X starts at the midpoint and biases 10% back toward LocalPlayer.X; Y stays
    // anchored to LocalPlayer.Y so opponent jumps never lift the floor. Past 2*h the target
    // glides smoothly back to LocalPlayer.X without ever zooming out.
    public const float DuelHorizontalInset      = 0.12f;
    public const float DuelLocalBias            = 0.10f;
    public const float DuelFarFadeSpanFrac      = 0.24f;
    public const float DuelOffsetSmoothRate     = 10f;
    public const float DuelMaxPanSpeedWorld     = 480f;
    public const float DuelRespawnSmoothRate    = 12f;
    public const float DuelMaxRespawnPanSpeed   = 900f;
    public const float DuelTeleportThreshold    = 64f;

    public readonly struct DuelFrame
    {
        public readonly Vector2 DesiredTarget;
        public readonly float   ClampMinX;
        public readonly float   ClampMaxX;
        public readonly float   InsetHalfWidthWorld;
        public readonly float   PlayHalfWidthWorld;
        public readonly bool    BothFit;
        // -1 when opponent is left of local and !BothFit, +1 when right, 0 when BothFit.
        public readonly int     DistantOpponentDirection;

        public DuelFrame(Vector2 desiredTarget, float clampMinX, float clampMaxX,
                         float insetHalfWidthWorld, float playHalfWidthWorld,
                         bool bothFit, int distantOpponentDirection)
        {
            DesiredTarget            = desiredTarget;
            ClampMinX                = clampMinX;
            ClampMaxX                = clampMaxX;
            InsetHalfWidthWorld      = insetHalfWidthWorld;
            PlayHalfWidthWorld       = playHalfWidthWorld;
            BothFit                  = bothFit;
            DistantOpponentDirection = distantOpponentDirection;
        }
    }

    // Read-only edge-marker descriptor populated whenever the opponent lies outside the
    // visible play area in live 2P versus play (section 3C.4). Direction is strictly -1 or +1.
    public readonly struct OffscreenOpponentIndicator
    {
        public readonly int     Direction;         // -1 = left edge, +1 = right edge
        public readonly Vector2 OpponentWorldPos;
        public readonly float   ScreenYFraction;   // clamped [0.12..0.88] along play-area edge
        public readonly float   DistanceWorld;
        public readonly float   EdgeOffsetWorld;

        public OffscreenOpponentIndicator(int direction, Vector2 opponentWorldPos,
                                          float screenYFraction, float distanceWorld, float edgeOffsetWorld)
        {
            Direction        = direction;
            OpponentWorldPos = opponentWorldPos;
            ScreenYFraction  = screenYFraction;
            DistanceWorld    = distanceWorld;
            EdgeOffsetWorld  = edgeOffsetWorld;
        }
    }

    public static DuelFrame ComputeDuelFrame(Vector2 localPos, Vector2 opponentPos,
                                             float playWidthPx, float zoom,
                                             float horizontalInset = DuelHorizontalInset)
    {
        float safeZoom       = MathF.Max(1e-4f, zoom);
        float safePlayW      = MathF.Max(1f, playWidthPx);
        float playWidthWorld = safePlayW / safeZoom;
        float halfPlayW      = 0.5f * playWidthWorld;
        float inset          = MathHelper.Clamp(horizontalInset, 0f, 0.45f);
        float h              = (0.5f - inset) * playWidthWorld;

        float minX = MathF.Min(localPos.X, opponentPos.X);
        float maxX = MathF.Max(localPos.X, opponentPos.X);
        float lo   = maxX - h;
        float hi   = minX + h;

        bool  bothFit = lo <= hi;
        float desiredX;
        float clampMinX;
        float clampMaxX;
        int   distantDir;

        if (bothFit)
        {
            float midX    = (localPos.X + opponentPos.X) * 0.5f;
            float biasedX = MathHelper.Lerp(midX, localPos.X, DuelLocalBias);
            desiredX      = MathHelper.Clamp(biasedX, lo, hi);
            clampMinX     = lo;
            clampMaxX     = hi;
            distantDir    = 0;
        }
        else
        {
            float deltaX = opponentPos.X - localPos.X;
            distantDir   = deltaX < 0f ? -1 : 1;
            float dist   = MathF.Abs(deltaX);
            float span   = MathF.Max(1e-4f, DuelFarFadeSpanFrac * playWidthWorld);
            float t      = MathHelper.Clamp((dist - 2f * h) / span, 0f, 1f);
            float s      = t * t * (3f - 2f * t);
            float edgeX  = localPos.X + distantDir * h;
            desiredX     = MathHelper.Lerp(edgeX, localPos.X, s);
            clampMinX    = localPos.X - h;
            clampMaxX    = localPos.X + h;
        }

        return new DuelFrame(new Vector2(desiredX, localPos.Y), clampMinX, clampMaxX,
                             h, halfPlayW, bothFit, distantDir);
    }

    public static OffscreenOpponentIndicator? ComputeOffscreenOpponent(
        Vector2 cameraPos, Vector2 localPos, Vector2 opponentPos,
        float playWidthPx, float playHeightPx, float zoom)
    {
        float safeZoom        = MathF.Max(1e-4f, zoom);
        float halfPlayW       = 0.5f * MathF.Max(1f, playWidthPx) / safeZoom;
        float playHeightWorld = MathF.Max(1f, playHeightPx) / safeZoom;

        float dx    = opponentPos.X - cameraPos.X;
        float absDx = MathF.Abs(dx);
        if (absDx <= halfPlayW)
            return null;

        int   dir         = dx < 0f ? -1 : 1;
        float dy          = opponentPos.Y - cameraPos.Y;
        float screenYFrac = MathHelper.Clamp(0.5f + dy / MathF.Max(1e-4f, playHeightWorld), 0.12f, 0.88f);
        float dist        = Vector2.Distance(localPos, opponentPos);
        return new OffscreenOpponentIndicator(dir, opponentPos, screenYFrac, dist, absDx - halfPlayW);
    }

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

    // Live 2P versus framing state (section 3C). Render-only, never read by sim.
    private bool      _duelInitialized;
    private float     _duelOffsetX;
    private Vector2   _duelPrevLocalPos;
    private Vector2   _duelRespawnOffset;
    private bool      _duelArmed;
    private Vector2   _duelLocalPos;
    private Vector2   _duelOpponentPos;
    private Rectangle _duelPlayAreaPx;
    private bool      _duelHoldActive;
    private OffscreenOpponentIndicator? _offscreenOpponent;

    public Vector2 ShakeOffset     => _shakeOffset;
    public float   ZoomPunchAmount => _zoomPunch;
    public OffscreenOpponentIndicator? OffscreenOpponent => _offscreenOpponent;

    public void ResetDuelCamera(Vector2 localPos, Vector2 opponentPos, Rectangle playAreaPx)
    {
        var frame = ComputeDuelFrame(localPos, opponentPos, playAreaPx.Width, Zoom);
        Position           = frame.DesiredTarget;
        _duelOffsetX       = frame.DesiredTarget.X - localPos.X;
        _duelPrevLocalPos  = localPos;
        _duelRespawnOffset = Vector2.Zero;
        _duelInitialized   = true;
        _duelArmed         = false;
        _offscreenOpponent = ComputeOffscreenOpponent(
            Position, localPos, opponentPos, playAreaPx.Width, playAreaPx.Height, Zoom);
    }

    public void ClearDuelFrame()
    {
        _duelArmed         = false;
        _duelInitialized   = false;
        _duelOffsetX       = 0f;
        _duelRespawnOffset = Vector2.Zero;
        _offscreenOpponent = null;
    }

    // Arms live 2P versus framing for the upcoming TrackTarget call this frame,
    // without requiring CosmeticUpdateSystem to know about versus camera policy.
    public void ArmDuelFrame(Vector2 localPos, Vector2 opponentPos, Rectangle playAreaPx, bool gestureHoldActive)
    {
        _duelLocalPos    = localPos;
        _duelOpponentPos = opponentPos;
        _duelPlayAreaPx  = playAreaPx;
        _duelHoldActive  = gestureHoldActive;
        _duelArmed       = true;
    }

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

    private void UpdateShakeAndPunch(float dt)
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
    }

    // Two-player live versus camera step (section 3C): frames both players inside 12%
    // horizontal insets without ever changing Zoom, keeps Y anchored to localPos so
    // opponent jumps never lift the floor, freezes opponent-driven horizontal pans during
    // active mouse holds while preserving local tracking, and smooths target jumps on
    // respawn/teleport.
    public DuelFrame StepDuelCamera(Vector2 localPos, Vector2 opponentPos, Rectangle playAreaPx,
                                    Vector2 screenCenter, float dt, bool gestureHoldActive = false)
    {
        UpdateShakeAndPunch(dt);

        var   frame          = ComputeDuelFrame(localPos, opponentPos, playAreaPx.Width, Zoom);
        float h              = frame.InsetHalfWidthWorld;
        float desiredOffsetX = frame.DesiredTarget.X - localPos.X;
        float basePosY       = _duelInitialized ? Position.Y - _duelRespawnOffset.Y : Position.Y;

        if (!_duelInitialized)
        {
            _duelOffsetX       = MathHelper.Clamp(Position.X - localPos.X, -h, h);
            _duelPrevLocalPos  = localPos;
            _duelRespawnOffset = Vector2.Zero;
            _duelInitialized   = true;
        }
        else if (Vector2.DistanceSquared(localPos, _duelPrevLocalPos)
                 > DuelTeleportThreshold * DuelTeleportThreshold)
        {
            Vector2 oldPos = Position;
            _duelOffsetX       = desiredOffsetX;
            _duelRespawnOffset = oldPos - frame.DesiredTarget;
            basePosY           = frame.DesiredTarget.Y;
            _duelPrevLocalPos  = localPos;
        }
        else
        {
            _duelPrevLocalPos = localPos;
        }

        if (dt > 0f)
        {
            if (!gestureHoldActive)
            {
                float prevOffsetX = _duelOffsetX;
                float alpha       = 1f - MathF.Exp(-DuelOffsetSmoothRate * dt);
                float nextOffsetX = prevOffsetX + (desiredOffsetX - prevOffsetX) * alpha;

                if (frame.BothFit)
                {
                    float minOff = frame.ClampMinX - localPos.X;
                    float maxOff = frame.ClampMaxX - localPos.X;
                    nextOffsetX  = MathHelper.Clamp(nextOffsetX, minOff, maxOff);
                }

                float maxDelta = DuelMaxPanSpeedWorld * dt;
                _duelOffsetX   = prevOffsetX + MathHelper.Clamp(nextOffsetX - prevOffsetX, -maxDelta, maxDelta);
            }

            _duelOffsetX = MathHelper.Clamp(_duelOffsetX, -h, h);

            if (_duelRespawnOffset.LengthSquared() > 0f)
            {
                float   rAlpha    = 1f - MathF.Exp(-DuelRespawnSmoothRate * dt);
                Vector2 step      = -_duelRespawnOffset * rAlpha;
                float   maxStep   = DuelMaxRespawnPanSpeed * dt;
                float   stepLenSq = step.LengthSquared();
                if (stepLenSq > maxStep * maxStep)
                    step *= maxStep / MathF.Sqrt(stepLenSq);
                _duelRespawnOffset += step;
                if (_duelRespawnOffset.LengthSquared() < 0.04f)
                    _duelRespawnOffset = Vector2.Zero;
            }
        }
        else
        {
            _duelOffsetX = MathHelper.Clamp(_duelOffsetX, -h, h);
        }

        float baseTargetX = localPos.X + _duelOffsetX;
        float baseTargetY = localPos.Y;
        float halfH       = screenCenter.Y / MathF.Max(1e-4f, Zoom);

        if (Buffer >= halfH)
        {
            basePosY = baseTargetY;
        }
        else
        {
            if (baseTargetY < basePosY - halfH + Buffer)
                basePosY = baseTargetY + halfH - Buffer;
            else if (baseTargetY > basePosY + halfH - Buffer)
                basePosY = baseTargetY - halfH + Buffer;

            if (dt > 0f && VerticalRelaxRate > 0f)
            {
                float k = MathF.Min(1f, VerticalRelaxRate * dt);
                basePosY += (baseTargetY - basePosY) * k;
            }
        }

        Position.X = baseTargetX + _duelRespawnOffset.X;
        Position.Y = basePosY    + _duelRespawnOffset.Y;

        _offscreenOpponent = ComputeOffscreenOpponent(
            Position, localPos, opponentPos, playAreaPx.Width, playAreaPx.Height, Zoom);
        return frame;
    }

    // Moves the camera only when target crosses inside the buffer boundary,
    // then bleeds Y toward the target so vertical excursions self-recover.
    public void TrackTarget(Vector2 target, Vector2 screenCenter, float dt)
    {
        if (_duelArmed)
        {
            _duelArmed = false;
            StepDuelCamera(_duelLocalPos, _duelOpponentPos, _duelPlayAreaPx, screenCenter, dt, _duelHoldActive);
            return;
        }

        UpdateShakeAndPunch(dt);

        float safeZoom = MathF.Max(1e-4f, Zoom);
        float halfW = screenCenter.X / safeZoom;
        float halfH = screenCenter.Y / safeZoom;
        // Buffer is world-units, but the visible half-extents shrink with zoom; cap the
        // margin so the dead zone can't invert (halfExtent < Buffer would pin the camera
        // OFF-center — vertically it parked above the player at high zoom, horizontally
        // it jittered between the two crossed clamps). At the cap the zone is a point:
        // the camera locks to the target, the right behavior for a tight zoom.
        if (Buffer >= halfW)
            Position.X = target.X;
        else if (target.X < Position.X - halfW + Buffer)
            Position.X = target.X + halfW - Buffer;
        else if (target.X > Position.X + halfW - Buffer)
            Position.X = target.X - halfW + Buffer;

        if (Buffer >= halfH)
        {
            Position.Y = target.Y;
        }
        else
        {
            if (target.Y < Position.Y - halfH + Buffer)
                Position.Y = target.Y + halfH - Buffer;
            else if (target.Y > Position.Y + halfH - Buffer)
                Position.Y = target.Y - halfH + Buffer;

            if (dt > 0f && VerticalRelaxRate > 0f)
            {
                float k = MathF.Min(1f, VerticalRelaxRate * dt);
                Position.Y += (target.Y - Position.Y) * k;
            }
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
