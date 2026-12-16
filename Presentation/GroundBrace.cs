using System;

namespace MTile;

// Read-only detector for "grounded movement shoving back hard against an external force"
// (e.g. walking and eating a stab/knockback without going flying, or guard-slide bracing).
//
// Shared by MotionFxSystem (dirt/gravel particle spray) and GameAudio (GroundBrace loop)
// so visual and audio cues stay locked to the exact same physics signal. Pure read of
// snapshotted sim state + ForceLedger — never writes back into the sim.
public static class GroundBrace
{
    private const float SlipSpeedRatio   = 1.15f; // above walk cap -> feet slipping
    private const float SlipMinForce     = 250f;  // px/s² opposing velocity while slipping
    private const float ShoveMinOpposing = 500f;  // px/s² opposing velocity under recent hit/slide
    private const float ShoveMinDrive    = 900f;  // px/s² Drive fighting a recent hit/block dir
    private const int   RecentShoveFrames = 14;   // ~0.23 s window after a hit or guard block

    // Returns true when the player is grounded and bracing/shoving back against a
    // significant external force.
    //   intensity: 0..1 brace strength (scales gravel density and scrape gain/pitch)
    //   slideDir:  +1 or -1 — direction the shove pushes the feet (gravel sprays this way)
    public static bool TrySample(PlayerCharacter p, out float intensity, out float slideDir)
    {
        intensity = 0f;
        slideDir  = 0f;
        if (p == null || !p.IsGrounded) return false;

        var cfg = MovementConfig.Current;
        float walkCap = p.CurrentState is CrouchedState ? cfg.CrouchMaxWalkSpeed : cfg.MaxWalkSpeed;
        float vx      = p.Body.Velocity.X;
        float absVx   = MathF.Abs(vx);

        // PhysicsWorld zeroes Body.AppliedForce during StepSwept; the solver's applied
        // force survives into render in ForceLedger, and while slipping above walkCap
        // StandingState's FoldBaseline also applies SlipFriction opposing vx.
        float driveX = DriveForceX(p.ForceLedger);
        float slipX  = absVx > cfg.MaxWalkSpeed
            ? -MathF.Sign(vx) * MathF.Min(cfg.SlipFriction, (absVx - cfg.MaxWalkSpeed) / Simulation.FixedDt)
            : 0f;
        float fx       = (p.ForceLedger != null ? p.ForceLedger.TotalForce.X : 0f) + slipX;
        float opposing = (absVx > 5f && fx * vx < 0f) ? MathF.Abs(fx) : 0f;

        // Path 1: feet slipping above walk speed while friction/drive fights back.
        if (absVx > walkCap * SlipSpeedRatio && opposing >= SlipMinForce)
        {
            float speedTerm = Clamp01((absVx - walkCap) / 180f);
            float forceTerm = Clamp01((opposing - SlipMinForce) / 700f);
            intensity = Clamp01(0.35f + 0.65f * MathF.Max(speedTerm, forceTerm));
            slideDir  = MathF.Sign(vx);
            return true;
        }

        // Path 2: grounded shove-back against a recent hit/block/slide even if traction
        // held speed at or below walk speed (e.g. walking into a stab and digging in).
        var c = p.Combat;
        if (c == null) return false;
        bool underShove = c.HitstunActive
                       || c.SlideActive(p.Frame)
                       || (c.LastHitFrame   > 0 && p.Frame - c.LastHitFrame   <= RecentShoveFrames)
                       || (c.LastBlockFrame > 0 && p.Frame - c.LastBlockFrame <= RecentShoveFrames);
        if (!underShove) return false;

        bool driveFightingHit   = MathF.Abs(driveX) >= ShoveMinDrive && c.LastHitDir.X * driveX < -0.05f;
        bool driveFightingBlock = MathF.Abs(driveX) >= ShoveMinDrive && c.LastBlockDir.X * driveX > 0.05f;

        if (opposing >= ShoveMinOpposing || driveFightingHit || driveFightingBlock)
        {
            float shoveForce = MathF.Max(opposing, MathF.Abs(driveX));
            intensity = 0.25f + 0.75f * Clamp01((shoveForce - ShoveMinOpposing) / 2000f);
            if (absVx > 10f && fx * vx < 0f)
                slideDir = MathF.Sign(vx);
            else if (MathF.Abs(driveX) > 1f)
                slideDir = -MathF.Sign(driveX);
            else
                slideDir = fx != 0f ? -MathF.Sign(fx) : (c.LastHitDir.X != 0f ? MathF.Sign(c.LastHitDir.X) : 1f);
            return true;
        }

        return false;
    }

    private static float DriveForceX(CorrectorLedger ledger)
    {
        if (ledger == null) return 0f;
        float sum = 0f;
        for (int i = 0; i < ledger.ChannelCount; i++)
            if (ledger.Channels[i].Channel == CorrectionChannel.Drive)
                sum += ledger.Channels[i].Force.X;
        return sum;
    }

    private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
}
