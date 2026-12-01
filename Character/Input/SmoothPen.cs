using System;
using Microsoft.Xna.Framework;

namespace MTile;

public static class SmoothPen
{
    // Critically-damped follow toward `target`: the point trails the target with real
    // inertia and settles without ever crossing it. Used by the RMB paint gesture, where
    // overshoot would deposit mass on the wrong side of the stroke.
    //
    // State is (pos, vel), both plain Vector2, so callers can keep it in ActionVars
    // and get snapshotting for free.
    public static void CriticallyDampedStep(ref Vector2 pos, ref Vector2 vel,
                                            Vector2 target, float smoothTime, float dt)
    {
        if (dt <= 0f) return;
        smoothTime = MathF.Max(smoothTime, 1e-4f);

        float omega = 2f / smoothTime;
        float x     = omega * dt;
        float decay = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);

        Vector2 change = pos - target;
        Vector2 temp   = (vel + change * omega) * dt;
        vel = (vel - temp * omega) * decay;
        pos = target + (change + temp) * decay;
    }
}
