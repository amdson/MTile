using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Avalanche exploitation maneuver (raw PlayerInput only, 6-frame delayed perception).
//
// Exploits the avalanche wave's carry servo (TerrainCarriedState) and wall-pin / crush
// physics across both void stages and standard arenas:
//
//   1. EdgePush (void stages, primary): when the opponent is between us and a drop/rim
//      within EdgeRimMaxTiles, charges safely in solid floor behind the release point and
//      launches a low-angle Foam wave right in front of the opponent sweeping outward over
//      the rim. Foam gives a large, fast-charging wave (~32f charge -> ~150+ tiles of mass)
//      that shoves/carries the opponent off-stage and then dissolves in 4 s instead of
//      leaving a permanent rescue bridge over the void.
//   2. EdgeGuard (void stages): when the opponent is already off-stage trying to recover
//      near or below the rim, sweeps a shallow wave straight out from the rim lip to intercept
//      their recovery arc (TerrainCarriedState catches airborne bodies too) and push them
//      back out over the void.
//   3. WallPin / SpikeShove / Disrupt (non-void or mid-stage): exploits avalanches against
//      wall-backed / roofed pockets (WavePinDamage 1.5 HP + SproutCrushDamage), sweeps
//      opponents across nearby floor spikes, or disrupts mid-range campers/builders without
//      spamming at point-blank melee range where a slash would interrupt the charge.
//
// Reusable: works standalone (sense == null) or integrated with ApexSense.
public sealed class AvalancheEdgePushManeuver : BotManeuver
{
    public override bool IsAttack => true;

    public enum PushMode { None, EdgePush, EdgeGuard, WallPin, SpikeShove, Disrupt }

    private readonly ApexSense _s;
    public AvalancheEdgePushManeuver(ApexSense sense = null) => _s = sense;

    // ── Tuning ────────────────────────────────────────────────────────────────
    public float MinEdgeRange      = 4.5f * Chunk.TileSize;
    public float MinGeneralRange   = 6.5f * Chunk.TileSize;
    public float MaxRange          = 16.5f * Chunk.TileSize;
    public float AbortRange        = 5.2f * Chunk.TileSize;
    public float VerticalReach     = 4.5f * Chunk.TileSize;
    public float EdgeRimMaxPx      = 12f * Chunk.TileSize;   // target back-to-rim distance for EdgePush
    public float EdgeAngleDeg      = 20f;                    // low outward carry over the rim
    public float EdgeGuardAngleDeg = 14f;                    // shallow lip sweep for off-stage recovery
    public float WallPinAngleDeg   = 30f;                    // climbs into corner/roof for pin + crush
    public float ShoveAngleDeg     = 18f;                    // low floor sweep into spikes or campers
    public int   EdgeChargeFrames  = 34;                     // fast charge (~56 EruptMove -> ~160 Foam mass)
    public int   WallChargeFrames  = 48;
    public float MinBuild          = 34f;
    public float LeadTiles         = 2.5f;                   // release this far in front of the target
    public int   MinOriginClear    = 3;                      // tiles ahead of self so we never ride our own push
    public TileType Material       = TileType.Foam;          // fast, cheap, dissolves after 4 s (no void bridge)
    public bool  AllowGeneral      = true;                   // also fire WallPin / SpikeShove / Disrupt off-void

    // Utilities (calibrated to complement ApexClodThrow 1.66/1.80 and ApexStab 1.58 rather
    // than cannibalize them: beats guard at the rim and beats clods against low recoveries,
    // and fills clod cooldowns when the opponent is truly pinned near the drop).
    public float EdgePushGuardUtility = 1.72f;   // guarding/helpless opponent near rim (wave ignores guard!)
    public float EdgePushCloseUtility = 1.55f;   // grounded opponent <= 10 tiles from rim
    public float EdgePushFarUtility   = 1.34f;   // opponent 10..12 tiles from rim
    public float EdgeGuardLowUtility  = 1.82f;   // off-stage opponent recovering below the rim lip
    public float EdgeGuardUtility     = 1.68f;   // off-stage opponent at/above rim level
    public float WallPinUtility       = 1.68f;   // roofed + wall-backed corner pin
    public float SpikeShoveUtility    = 1.52f;   // spikes behind target
    public float DisruptUtility       = 1.08f;   // guarding/building/retreating target when clods/garden busy

    public override int  Cooldown       => _failed ? 95 : _mode is PushMode.EdgePush or PushMode.EdgeGuard ? 110 : 125;
    public override bool OwnsLocomotion => true;
    public override MoveClaim Move      => MoveClaim.Still;

    private readonly AvalancheLauncher _launch = new() { PullSpeed = 9.0f };
    private readonly VoidGuard         _voidFallback = new();

    private PushMode _mode;
    private int      _dir, _t;
    private bool     _failed;
    private Vector2  _aimedTarget;
    private TileType _origType;
    private bool     _origSpikes;

    // Diagnostics / test visibility.
    public bool     Fired;
    public int      FiredFrame = -1;
    public PushMode LastMode;
    public int      FireCount, EdgePushes, EdgeGuards, HazardPushes, Cancelled, Failed;

    private VoidGuard GetVoid() => _s?.Void ?? _voidFallback;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.Self.SeedBarActive) return 0f;
        var c = v.Self.Combat;
        if (c.BlocksAttack || c.HitstunActive || c.StunActive || c.GrabbedActive || c.GuardCharged) return 0f;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me)) return 0f;
        if (ApexSense.IsImminentTntDanger(v, v.Me)) return 0f;
        if (_s != null && _s.IncomingProj != null && _s.ProjEtaFrames <= 12f) return 0f;
        if (v.Self.Abilities.Meters.Build < MinBuild) return 0f;

        if (!TryPlan(v, out _, out _, out _, out _, out _, out float score))
            return 0f;
        return score;
    }

    public override void Begin(BotView v)
    {
        _t = 0;
        _failed = false;
        Fired = false;
        FiredFrame = -1;
        _origType   = v.Self.ActiveBlockType;
        _origSpikes = v.Self.SpikesSelected;
        _aimedTarget = v.TargetPos;

        if (!TryPlan(v, out _mode, out _dir, out var origin, out var waveDir, out int chargeFrames, out _))
        {
            _failed = true;
            _mode = PushMode.None;
            Failed++;
            return;
        }

        LastMode = _mode;
        // Dirt for roofed wall-pocket crushes (proven mass/density against ceilings);
        // Foam for edge ring-outs / shoves (fast charge, huge reach, decays cleanly in 4 s).
        _launch.PreferredMaterial = _mode == PushMode.WallPin ? TileType.Dirt : Material;
        // Use a gentler pull speed against a close wall so the cursor stays in open air at release.
        _launch.PullSpeed = _mode == PushMode.WallPin ? 6.5f : 9.0f;
        if (!_launch.Plan(v, origin, waveDir, chargeFrames))
        {
            _failed = true;
            Failed++;
        }
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (_failed) return Restore(ref input);
        _t++;

        // Safety abort while still charging (before pull): bank the charge safely in solid
        // if the opponent rushes us, switches sides, threatens with a projectile, or drifts away.
        if (!_launch.Pulling)
        {
            float adx = MathF.Abs(v.Dx);
            bool rushed = _mode != PushMode.EdgeGuard && adx < AbortRange && MathF.Abs(v.Dy) < 3f * Chunk.TileSize;
            bool sideFlip = v.Toward != _dir && adx > 2f * Chunk.TileSize;
            bool projThreat = _s != null && _s.IncomingProj != null && _s.ProjEtaFrames <= 10f;
            bool danger = ApexSiegeDodge.IsImminentDanger(v, v.Me);
            bool drifted = _mode != PushMode.EdgeGuard && Vector2.Distance(v.TargetPos, _aimedTarget) > 4.5f * Chunk.TileSize
                        && (v.TargetPos.X - _aimedTarget.X) * _dir < -2f * Chunk.TileSize;
            bool fellDeep = _mode == PushMode.EdgeGuard && VoidGuard.Active(v) && v.TargetPos.Y > v.Sim.VoidY - 10f * Chunk.TileSize;
            if (rushed || sideFlip || projThreat || danger || drifted || fellDeep)
            {
                _launch.Cancel(ref input);
                Cancelled++;
                _failed = true;
                return Restore(ref input, keepCursor: true);
            }
        }

        var st = _launch.Step(v, ref input);
        if (st == AvalancheLauncher.Status.Failed)
        {
            _failed = true;
            Failed++;
            return Restore(ref input);
        }
        if (st == AvalancheLauncher.Status.Fired)
        {
            Fired = true;
            FiredFrame = v.Frame;
            FireCount++;
            if (_mode == PushMode.EdgePush) EdgePushes++;
            else if (_mode == PushMode.EdgeGuard) EdgeGuards++;
            else HazardPushes++;
            return Restore(ref input, keepCursor: true);
        }
        return true;
    }

    public override void Abort(BotView v, ref PlayerInput input)
    {
        if (!_launch.Pulling) _launch.Cancel(ref input);
        else input.RightClick = false;
        Restore(ref input, keepCursor: true);
    }

    private bool Restore(ref PlayerInput input, bool keepCursor = false)
    {
        input.RightClick = false;
        if (_origSpikes) input.Num5 = true;
        else BarrierPlanner.PressPicker(ref input, _origType);
        return false;
    }

    // ── Planning ──────────────────────────────────────────────────────────────
    private bool TryPlan(BotView v, out PushMode mode, out int dir, out Vector2 origin,
                         out Vector2 waveDir, out int chargeFrames, out float score)
    {
        mode = PushMode.None;
        dir = v.Toward;
        origin = default;
        waveDir = default;
        chargeFrames = EdgeChargeFrames;
        score = 0f;

        float adx = MathF.Abs(v.Dx);
        float dy  = v.Dy;
        if (adx > MaxRange) return false;

        bool voidStage = VoidGuard.Active(v);
        if (voidStage)
        {
            var vg = GetVoid();
            float foot = v.Self.Body.Bounds.Bottom - v.Me.Y;
            bool targetOffStage = _s != null ? _s.TargetOffStage : !VoidGuard.OverFloor(v, v.TargetPos.X, v.TargetPos.Y);

            // 1. EdgeGuard: opponent is already off-stage trying to recover!
            if (targetOffStage)
            {
                // Don't waste an avalanche on someone already plunging fast into the void.
                if (v.TargetPos.Y > v.Sim.VoidY - 12f * Chunk.TileSize) return false;
                if (v.TargetVel.Y > 120f && dy > 4f * Chunk.TileSize) return false;
                if (adx < 2f * Chunk.TileSize || dy < -8f * Chunk.TileSize || dy > 9f * Chunk.TileSize) return false;

                float angle = dy < -1.5f * Chunk.TileSize ? 26f : EdgeGuardAngleDeg;
                waveDir = AvalancheRideManeuver.WaveDir(dir, angle);
                if (PlanRimOrigin(v, vg, dir, out origin)
                    && AvalancheLauncher.FindChargePoint(v, origin, waveDir, _launch.RunUp, out _))
                {
                    mode = PushMode.EdgeGuard;
                    chargeFrames = EdgeChargeFrames;
                    score = dy > 1.5f * Chunk.TileSize ? EdgeGuardLowUtility : EdgeGuardUtility;
                    return true;
                }
                return false;
            }

            // 2. EdgePush: grounded opponent on-stage with their back within EdgeRimMaxPx of a drop/rim!
            if (v.TargetGrounded && adx >= MinEdgeRange && MathF.Abs(dy) <= VerticalReach)
            {
                float targetBack = _s != null
                    ? _s.TargetBack
                    : vg.RimDistance(v, v.TargetPos.X, v.TargetPos.Y + foot, dir);
                if (targetBack <= EdgeRimMaxPx && CorridorOpen(v, dir))
                {
                    // Steepen slightly if the target is slightly above us; stay flat-ish to carry horizontally off-stage.
                    float angle = dy < -1.5f * Chunk.TileSize ? Math.Clamp(EdgeAngleDeg + 8f, 16f, 32f) : EdgeAngleDeg;
                    waveDir = AvalancheRideManeuver.WaveDir(dir, angle);
                    if (PlanTargetLeadOrigin(v, dir, out origin, allowRimFallback: true)
                        && AvalancheLauncher.FindChargePoint(v, origin, waveDir, _launch.RunUp, out _)
                        && LaunchClear(v, origin, waveDir, 3.5f))
                    {
                        mode = PushMode.EdgePush;
                        chargeFrames = EdgeChargeFrames;
                        bool guardOrHelpless = _s != null ? (_s.TargetGuarding || _s.TargetHelpless) : (v.TargetAction == "GuardAction" || v.TargetHelpless);
                        if (guardOrHelpless && targetBack <= 10f * Chunk.TileSize) score = EdgePushGuardUtility;
                        else score = targetBack <= 10f * Chunk.TileSize ? EdgePushCloseUtility : EdgePushFarUtility;
                        return true;
                    }
                }
            }
        }

        if (!AllowGeneral) return false;
        if (adx < MinGeneralRange || MathF.Abs(dy) > 3.2f * Chunk.TileSize) return false;
        if (!v.LineOfSight()) return false;

        // When Apex has Plants enabled and has not yet planted its opening garden, yield to
        // ApexGarden (1.15) on non-void stages so setup isn't starved of Build meter.
        bool deferToGarden = _s != null && _s.Planting && !HasOwnPlant(v);

        // 3a. Wall-backed roofed pocket pin & crush (open walls without a roof just lift riders).
        int wallDist = WallDistanceBehindTarget(v, dir, maxTiles: 5);
        int clearance = BotTerrainSense.Clearance(v, v.TargetPos, cap: 8);
        if (wallDist > 0 && clearance >= 3 && clearance <= 6 && v.Self.Abilities.Meters.Build >= 50f)
        {
            waveDir = AvalancheRideManeuver.WaveDir(dir, WallPinAngleDeg);
            if (PlanTargetLeadOrigin(v, dir, out origin, allowRimFallback: false, leadOverride: 3f)
                && AvalancheLauncher.FindChargePoint(v, origin, waveDir, _launch.RunUp, out _)
                && LaunchClear(v, origin, waveDir, 2.2f))
            {
                mode = PushMode.WallPin;
                chargeFrames = WallChargeFrames;
                score = deferToGarden ? 1.02f : WallPinUtility;
                return true;
            }
        }

        // 3b. Shove opponent backward across floor spikes!
        if (HasSpikesBehindTarget(v, dir, maxTiles: 9))
        {
            waveDir = AvalancheRideManeuver.WaveDir(dir, ShoveAngleDeg);
            if (PlanTargetLeadOrigin(v, dir, out origin, allowRimFallback: false)
                && AvalancheLauncher.FindChargePoint(v, origin, waveDir, _launch.RunUp, out _)
                && LaunchClear(v, origin, waveDir, 3.5f))
            {
                mode = PushMode.SpikeShove;
                chargeFrames = EdgeChargeFrames;
                score = deferToGarden ? 1.02f : SpikeShoveUtility;
                return true;
            }
        }

        // 3c. Disrupt an actively guarding / building / peeling / retreating opponent at mid-long range!
        bool activeStandoff = v.TargetAction is "GuardAction" or "BlockPaintAction" or "BlockPlaceAction" or "BlockGrabAction"
                           || (_s != null ? _s.Closing(v) < -15f : v.TargetVel.X * dir >= 15f);
        if (activeStandoff && adx >= 8f * Chunk.TileSize && v.Self.Abilities.Meters.Build >= 75f)
        {
            waveDir = AvalancheRideManeuver.WaveDir(dir, ShoveAngleDeg);
            if (PlanTargetLeadOrigin(v, dir, out origin, allowRimFallback: false)
                && AvalancheLauncher.FindChargePoint(v, origin, waveDir, _launch.RunUp, out _)
                && LaunchClear(v, origin, waveDir, 4.0f))
            {
                mode = PushMode.Disrupt;
                chargeFrames = EdgeChargeFrames;
                score = deferToGarden ? 0.95f : DisruptUtility;
                return true;
            }
        }

        return false;
    }

    private static bool HasOwnPlant(BotView v)
    {
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && !p.IsDead && p.Owner == v.Self.Id) return true;
        return false;
    }

    // Release origin LeadTiles in front of the target on the floor line, always keeping at least
    // MinOriginClear tiles ahead of our own body so we never sweep ourselves toward a rim.
    private bool PlanTargetLeadOrigin(BotView v, int dir, out Vector2 origin, bool allowRimFallback, float? leadOverride = null)
    {
        var meFeet = BotView.Cell(AvalancheRideManeuver.FeetPoint(v));
        var tc     = BotView.Cell(v.TargetPos);
        int floorY = BarrierPlanner.GroundRow(v, tc.X, tc.Y, 5);
        if (floorY < 0) floorY = meFeet.Y + 1;
        int airY = floorY - 1;

        int minX = meFeet.X + dir * MinOriginClear;
        int idealX = tc.X - dir * (int)MathF.Round(leadOverride ?? LeadTiles);
        // Clamp idealX so it never lands behind or under our own feet.
        if ((idealX - minX) * dir < 0) idealX = minX;

        // Try idealX, then step back toward minX if the cell right in front of the target is over a fissure.
        for (int step = 0; step <= 6; step++)
        {
            int x = idealX - dir * step;
            if ((x - minX) * dir < 0) break;
            int g = BarrierPlanner.GroundRow(v, x, airY, 4);
            if (g < 0) continue;
            if (!v.Solid(x, g - 1) && !v.Solid(x, g - 2))
            {
                origin = BotView.CellCenter(new Point(x, g - 1));
                return true;
            }
            if (!allowRimFallback) break;
        }
        origin = default;
        return false;
    }

    // Release origin right near our rim lip facing an off-stage opponent.
    private bool PlanRimOrigin(BotView v, VoidGuard vg, int dir, out Vector2 origin)
    {
        var meFeet = BotView.Cell(AvalancheRideManeuver.FeetPoint(v));
        float feetY = v.Self.Body.Bounds.Bottom;
        float rimDist = vg.RimDistance(v, v.Me.X, feetY, dir, maxTiles: 18);
        if (float.IsPositiveInfinity(rimDist)) { origin = default; return false; }

        int rimSteps = (int)MathF.Floor(rimDist / Chunk.TileSize);
        // Keep at least 2 tiles in front of our body, up to the last floor column before the drop.
        int along = Math.Max(2, Math.Max(1, rimSteps));
        if (along > rimSteps + 1) along = rimSteps;
        if (along < 2)
        {
            // Standing right on the rim lip: erupt 1.5 tiles ahead (just over/at the lip) so it
            // sweeps strictly outward without pulling us off!
            int gx = meFeet.X + dir * 2;
            origin = BotView.CellCenter(new Point(gx, meFeet.Y));
            return !v.Solid(gx, meFeet.Y);
        }

        int col = meFeet.X + dir * along;
        int g = BarrierPlanner.GroundRow(v, col, meFeet.Y, 4);
        if (g < 0)
        {
            col -= dir;
            g = BarrierPlanner.GroundRow(v, col, meFeet.Y, 4);
        }
        if (g < 0 || v.Solid(col, g - 1)) { origin = default; return false; }
        origin = BotView.CellCenter(new Point(col, g - 1));
        return true;
    }

    // Ensure no tall solid barricade between our release origin and the target blocks the wave.
    private static bool CorridorOpen(BotView v, int dir)
    {
        var me = BotView.Cell(AvalancheRideManeuver.FeetPoint(v));
        var tc = BotView.Cell(v.TargetPos);
        int blockedCols = 0;
        for (int x = me.X + dir * 2; (tc.X - x) * dir > 0; x += dir)
        {
            if (v.Solid(x, me.Y) && v.Solid(x, me.Y - 1))
                blockedCols++;
        }
        return blockedCols == 0;
    }

    // Ensure open air just ahead of `origin` along `waveDir` so the cursor exits solid cleanly.
    private static bool LaunchClear(BotView v, Vector2 origin, Vector2 waveDir, float tilesAhead)
    {
        for (float d = Chunk.TileSize; d <= tilesAhead * Chunk.TileSize; d += Chunk.TileSize)
            if (v.Solid(origin + waveDir * d)) return false;
        return true;
    }

    // Distance (in tiles) to a body-height solid wall behind the target, or 0 if none within maxTiles.
    private static int WallDistanceBehindTarget(BotView v, int dir, int maxTiles)
    {
        var tc = BotView.Cell(v.TargetPos);
        for (int i = 1; i <= maxTiles; i++)
            if (v.Solid(tc.X + i * dir, tc.Y) && v.Solid(tc.X + i * dir, tc.Y - 1))
                return i;
        return 0;
    }

    // Are there spikes on the floor behind the target (that hurt the target) within maxTiles?
    private static bool HasSpikesBehindTarget(BotView v, int dir, int maxTiles)
    {
        var ch = v.Sim.Chunks;
        var tc = BotView.Cell(v.TargetPos);
        int floor = BarrierPlanner.GroundRow(v, tc.X, tc.Y, 5);
        if (floor < 0) return false;
        int enemyTeam = v.Target.Team;
        for (int i = 1; i <= maxTiles; i++)
        {
            int gx = tc.X + i * dir;
            int g = BarrierPlanner.GroundRow(v, gx, floor - 2, 4);
            if (g < 0) continue;
            if (ch.GetCellState(gx, g - 1) == TileState.Spike
                && SpikeContactSystem.Opposes(ch.GetCellTeam(gx, g - 1), enemyTeam))
                return true;
        }
        return false;
    }
}
