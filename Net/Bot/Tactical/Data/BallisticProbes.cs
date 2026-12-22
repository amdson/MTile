using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

public readonly struct LaunchOutcome
{
    public readonly bool    WallSlam;
    public readonly bool    VoidRingOut;
    public readonly bool    SpikeHit;
    public readonly float   TravelPx;
    public readonly Vector2 ImpactPos;

    public LaunchOutcome(bool wallSlam, bool voidRingOut, bool spikeHit, float travelPx, Vector2 impactPos)
    {
        WallSlam    = wallSlam;
        VoidRingOut = voidRingOut;
        SpikeHit    = spikeHit;
        TravelPx    = travelPx;
        ImpactPos   = impactPos;
    }
}

// Pure stateless micro-physics launch probes (zero mutable statics, zero sim writes).
// Calibrated against MTile's actual LaunchSystem, HeavyActions, and GrabThrowEntity numbers.
public static class BallisticProbes
{
    public const float Gravity                = 600f;   // Simulation.WorldGravityY
    public const float WallSlamSpeedThreshold = 200f;   // PlayerCharacter.CrushStunImpulse
    public const float QuadraticAirDrag       = 0.0005f;// MovementConfig.QuadraticAirDrag

    // Heavy launcher constants mirroring Character/Action/HeavyActions.cs.
    private const float StabLungeSpeed       = 101f;
    private const float AirWhipKickSpeed     = 340f;
    private const float AirWhipKickRest      = 0.5f;
    private const float AirWhipKickSweetMult = 1.5f;
    private const float AirHammerSpeed       = 340f;
    private const float AirHammerRest        = 0.5f;
    private const float AirHammerMassScale   = 2f;
    private const float AirHammerSweetMult   = 4f;
    private const float AirHammerDecay       = 500f;
    private const float AirHammerForwardLean = 0.2f;

    public static LaunchOutcome SimulateLaunch(
        BotView v,
        Vector2 startPos,
        Vector2 launchVel,
        float launchDecay,
        Point? extraSolidCell = null,
        IReadOnlyList<Point> extraSolidCells = null,
        int maxSteps = 16)
    {
        const float dt = 3f * Simulation.FixedDt; // 3-frame coarse tick (0.05 s)
        float voidY    = v.Sim.VoidY;
        bool  hasVoid  = !float.IsPositiveInfinity(voidY);
        int   team     = v.Self.Team;
        var   ch       = v.Sim.Chunks;
        float ts       = Chunk.TileSize;

        Vector2 pos       = startPos;
        Vector2 vel       = launchVel;
        Vector2 launchRem = launchVel;
        float   travel    = 0f;
        bool    spikeHit  = false;

        for (int step = 0; step < maxSteps; step++)
        {
            // 1. Linear launch decay (Physics/Launch.cs PreStep).
            if (launchDecay > 0f)
            {
                float lSq = launchRem.LengthSquared();
                if (lSq > 1f)
                {
                    float lSpd = MathF.Sqrt(lSq);
                    float nextSpd = MathF.Max(0f, lSpd - launchDecay * dt);
                    var nextRem = launchRem * (nextSpd / lSpd);
                    vel -= launchRem - nextRem;
                    launchRem = nextSpd < 1f ? Vector2.Zero : nextRem;
                }
            }

            // 2. Quadratic air drag + gravity.
            float spdSq = vel.LengthSquared();
            if (spdSq > 1f)
            {
                float spd = MathF.Sqrt(spdSq);
                float drag = QuadraticAirDrag * spd * dt;
                if (drag < 0.9f) vel *= 1f - drag;
                else vel *= 0.1f;
            }
            vel.Y += Gravity * dt;

            Vector2 delta = vel * dt;
            float segLen = delta.Length();
            int subSteps = Math.Clamp((int)MathF.Ceiling(segLen / (ts * 0.75f)), 1, 6);
            Vector2 subDelta = delta / subSteps;

            for (int s = 0; s < subSteps; s++)
            {
                var prevPos  = pos;
                var prevCell = BotView.Cell(prevPos);
                pos += subDelta;
                travel += segLen / subSteps;

                if (hasVoid && pos.Y >= voidY)
                    return new LaunchOutcome(false, true, spikeHit, travel, pos);

                var cell = BotView.Cell(pos);

                // Check direct passage through an open hostile spike cell.
                if (!spikeHit && ch.GetCellState(cell.X, cell.Y) == TileState.Spike
                    && SpikeContactSystem.Opposes(ch.GetCellTeam(cell.X, cell.Y), team))
                {
                    spikeHit = true;
                }

                // Probe leading body edge along velocity so thin 1-tile walls never get missed.
                Point hitCell = cell;
                bool hitSolid = IsSolidWithExtras(v, cell.X, cell.Y, extraSolidCell, extraSolidCells);
                if (!hitSolid && segLen > 1e-3f)
                {
                    var lead = pos + (delta / segLen) * (PlayerCharacter.Radius * 0.65f);
                    var leadCell = BotView.Cell(lead);
                    if (IsSolidWithExtras(v, leadCell.X, leadCell.Y, extraSolidCell, extraSolidCells))
                    {
                        hitSolid = true;
                        hitCell  = leadCell;
                    }
                }

                if (hitSolid)
                {
                    if (!spikeHit && SpikeGuard.Hostile(v, hitCell.X, hitCell.Y))
                        spikeHit = true;

                    // Resolve surface normal so horizontal floor-sliding never reports a false WallSlam,
                    // while high-speed wall hits and downward AirHammer floor slams still trigger WallSlam.
                    bool blockedX = hitCell.X != prevCell.X && IsSolidWithExtras(v, hitCell.X, prevCell.Y, extraSolidCell, extraSolidCells);
                    bool blockedY = hitCell.Y != prevCell.Y && IsSolidWithExtras(v, prevCell.X, hitCell.Y, extraSolidCell, extraSolidCells);
                    bool verticalOnly = blockedY && !blockedX;

                    if (verticalOnly)
                    {
                        if (MathF.Abs(vel.Y) >= WallSlamSpeedThreshold)
                            return new LaunchOutcome(true, false, spikeHit, travel, pos);

                        // Gentle floor/ceiling graze: slide horizontally so a wall or rim ahead is still detected.
                        pos = new Vector2(pos.X, prevPos.Y);
                        vel.Y = 0f;
                        launchRem.Y = 0f;
                        vel.X *= 0.96f;
                        break;
                    }

                    float normalSpeed = (blockedX && blockedY)
                        ? MathF.Max(MathF.Abs(vel.X), MathF.Abs(vel.Y))
                        : (hitCell.X != prevCell.X ? MathF.Abs(vel.X) : vel.Length());
                    bool wallSlam = normalSpeed >= WallSlamSpeedThreshold;
                    return new LaunchOutcome(wallSlam, false, spikeHit, travel, pos);
                }
            }
        }

        // Post-horizon void ring-out check: if already off-stage over open void with no floor under
        // the remaining ballistic coast, report VoidRingOut accurately.
        if (hasVoid && !VoidGuard.OverFloor(v, pos.X, pos.Y))
        {
            Vector2 p = pos;
            Vector2 u = vel;
            for (int k = 0; k < 14; k++)
            {
                u.Y += Gravity * dt;
                p += u * dt;
                if (p.Y >= voidY)
                    return new LaunchOutcome(false, true, spikeHit, travel, p);
                var c = BotView.Cell(p);
                if (IsSolidWithExtras(v, c.X, c.Y, extraSolidCell, extraSolidCells))
                    break;
            }
        }

        return new LaunchOutcome(false, false, spikeHit, travel, pos);
    }

    // StabAction (HeavyActions.cs + MovementConfig.Current).
    public static LaunchOutcome ProbeStab(
        BotView v,
        Vector2 targetPos,
        Vector2 aimDir,
        Point? extraSolidCell = null,
        IReadOnlyList<Point> extraSolidCells = null,
        bool sweetSpot = false)
    {
        var mc = MovementConfig.Current;
        var dir = NormalizeOrDefault(aimDir, new Vector2(v.Toward, 0f));
        float msRatio = mc.StabStrikeMassScale / (mc.StabStrikeMassScale + 1f);
        float strikeSpd = mc.StabSticky ? (mc.StabThrowSpeed + StabLungeSpeed) : mc.StabStrikeSpeed;
        float perfectKb = sweetSpot ? 1.25f : 1f;
        float speed = (1f + mc.StabRestitution) * msRatio * strikeSpd * perfectKb * mc.KnockbackSpeedScale;
        float decay = mc.StabLaunchDecay * mc.LaunchDecayScale;
        return SimulateLaunch(v, targetPos, dir * speed, decay, extraSolidCell, extraSolidCells);
    }

    // AirWhipKick (HeavyActions.cs + MovementConfig.Current).
    public static LaunchOutcome ProbeAirWhipKick(
        BotView v,
        Vector2 targetPos,
        Vector2 aimDir,
        bool sweetSpot = false,
        Point? extraSolidCell = null,
        IReadOnlyList<Point> extraSolidCells = null)
    {
        var mc = MovementConfig.Current;
        var dir = NormalizeOrDefault(aimDir, new Vector2(v.Toward, 0f));
        float mult = sweetSpot ? AirWhipKickSweetMult : 1f;
        // Equal-mass striker: ms / (ms + mt) = 0.5.
        float speed = (1f + AirWhipKickRest) * 0.5f * AirWhipKickSpeed * mult * mc.KnockbackSpeedScale;
        float decay = mc.WhipKickLaunchDecay * mc.LaunchDecayScale;
        return SimulateLaunch(v, targetPos, dir * speed, decay, extraSolidCell, extraSolidCells);
    }

    // GrabAction -> GrabThrowEntity (DefenseAndGrabActions.cs + GrabThrowEntity.cs).
    public static LaunchOutcome ProbeGrabThrow(
        BotView v,
        Vector2 targetPos,
        Vector2 throwDir,
        float speedFrac = 0.85f,
        Point? extraSolidCell = null,
        IReadOnlyList<Point> extraSolidCells = null)
    {
        var mc = MovementConfig.Current;
        var dir = NormalizeOrDefault(throwDir, new Vector2(v.Toward, -0.25f));
        float speed = Math.Clamp(speedFrac, 0.25f, 1f) * mc.PlayerGrabMaxSpeed;
        // Weak when thrown backward (the grabber faces its target and can't turn while holding).
        var vel = GrabAction.ThrowVelocity(dir * speed, v.Toward);
        // GrabThrowEntity claims victim velocity with cfg.ThrowLaunchDecay directly.
        float decay = mc.ThrowLaunchDecay;
        return SimulateLaunch(v, targetPos, vel, decay, extraSolidCell, extraSolidCells);
    }

    // AirHammerAction (HeavyActions.cs + MovementConfig.Current).
    public static LaunchOutcome ProbeAirHammer(
        BotView v,
        Vector2 targetPos,
        int facing,
        bool sweetSpot = false,
        Point? extraSolidCell = null,
        IReadOnlyList<Point> extraSolidCells = null)
    {
        var mc = MovementConfig.Current;
        int f = facing >= 0 ? 1 : -1;
        var dir = Vector2.Normalize(new Vector2(f * AirHammerForwardLean, 1f));
        float msRatio = AirHammerMassScale / (AirHammerMassScale + 1f);
        float mult = sweetSpot ? AirHammerSweetMult : 1f;
        float speed = (1f + AirHammerRest) * msRatio * AirHammerSpeed * mult * mc.KnockbackSpeedScale;
        float decay = AirHammerDecay * mc.LaunchDecayScale;
        return SimulateLaunch(v, targetPos, dir * speed, decay, extraSolidCell, extraSolidCells);
    }

    private static Vector2 NormalizeOrDefault(Vector2 dir, Vector2 fallback)
    {
        float lenSq = dir.LengthSquared();
        if (lenSq > 1e-4f) return dir / MathF.Sqrt(lenSq);
        float fbSq = fallback.LengthSquared();
        return fbSq > 1e-4f ? fallback / MathF.Sqrt(fbSq) : Vector2.UnitX;
    }

    private static bool IsSolidWithExtras(
        BotView v, int gx, int gy, Point? extraCell, IReadOnlyList<Point> extraCells)
    {
        if (v.Solid(gx, gy)) return true;
        if (extraCell.HasValue && extraCell.Value.X == gx && extraCell.Value.Y == gy) return true;
        if (extraCells != null)
        {
            for (int i = 0; i < extraCells.Count; i++)
            {
                var c = extraCells[i];
                if (c.X == gx && c.Y == gy) return true;
            }
        }
        return false;
    }
}
