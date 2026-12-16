using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// ── ApexGarden: SiegePod + Spitter + Thorns + Snapper ──────────────────────────────────
// Plants via the exact raw human gesture (F -> Num1..4 -> RMB crouch-channel -> F back).
// On stone arenas, lays 1 dirt block (2 meter) to root a SiegePod or Spitter.
public sealed class ApexGarden : BotManeuver
{
    private readonly ApexSense _s;
    public ApexGarden(ApexSense s) => _s = s;

    public float MinRange      = 8f * Chunk.TileSize;
    public float AbortRange    = 4.8f * Chunk.TileSize;
    public float SpitterRange  = 18f * Chunk.TileSize;
    public float SiegeMinRange = 8.5f * Chunk.TileSize;
    public float SiegeMaxRange = 42f * Chunk.TileSize;
    public float NearTiles     = 7f;
    public int   QuietFrames   = 35;

    public override int  Cooldown       => 20;
    public override bool OwnsLocomotion => true;

    private enum Phase { Walk, Soil, ToSeedBar, Select, Press, Channel, Back }
    private Phase    _phase;
    private int      _t, _scriptT, _channelT, _soilT;
    private Point    _cell, _soilCell;
    private float    _standX;
    private int      _cellDx;
    private SeedKind _kind;
    private bool     _soil;
    private int      _before;
    private Vector2  _siegeAim;
    private TileType _origType;
    private readonly BarrierLayer _layer = new();

    internal int SteppedFrame = int.MinValue;
    public readonly int[] Planted = new int[5];
    public int SoilPlanted;

    private struct Job { public SeedKind Kind; public int StandDx, CellDx; public bool Soil; }
    private static readonly int[] SoilStandsBack  = { 0, -2, -3 };
    private static readonly int[] SoilStandsFront = { 0, 1, -1 };

    public override float Score(BotView v) => Applicable(v) && Next(v, out _) ? 1.15f : 0f;

    private bool Applicable(BotView v)
    {
        float adx = MathF.Abs(v.Dx);
        if (!v.Grounded || adx < MinRange) return false;
        if (MathF.Abs(v.Me.X - _s.HomeX) > 2f * Chunk.TileSize) return false;
        if (_s.TargetAttacking && v.Dist < 8f * Chunk.TileSize) return false;
        if (v.FramesSinceHit <= QuietFrames) return false;
        var c = v.Self.Combat;
        if (c.HitstunActive || c.StunActive || c.GrabbedActive) return false;
        string a = v.Self.CurrentActionName;
        return a is "NullAction" or "RecoveryAction" or "None";
    }

    private bool Threat(BotView v)
        => MathF.Abs(v.Dx) < AbortRange
        || (_s.TargetAttacking && v.Dist < 7.5f * Chunk.TileSize)
        || (_s.IncomingProj != null && _s.ProjEtaFrames <= 10f);

    private int HomeCell => (int)MathF.Floor(_s.HomeX / Chunk.TileSize);

    private bool PlantNearHome(BotView v, SeedKind kind)
    {
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && !p.IsDead && !p.Spent && p.Owner == v.Self.Id && p.Seed == kind
                && MathF.Abs(p.CellX - HomeCell) <= NearTiles) return true;
        return false;
    }

    private bool HasLiveSiegePod(BotView v)
        => PlantRules.LiveCount(v.Sim.Entities, v.Self.Id, SeedKind.SiegePod) > 0;

    private bool ThornNearHome(BotView v, int side)
    {
        foreach (var p in v.Sim.Chunks.Thorns.Patches)
        {
            if (p.Team != (byte)v.Self.Team || !p.Spreading) continue;
            int d = (p.SeedGtx - HomeCell) * v.Toward;
            if (MathF.Abs(d) <= NearTiles && (side > 0 ? d > 0 : d <= 0)) return true;
        }
        return false;
    }

    // Should we fire a SiegePod right now? Yes when opponent is in siege band on roughly
    // level ground and either camping, has a plant, or is at mid-long range!
    private bool WantSiegePod(BotView v)
    {
        if (HasLiveSiegePod(v)) return false;
        float adx = MathF.Abs(v.Dx);
        if (adx < SiegeMinRange || adx > SiegeMaxRange || MathF.Abs(v.Dy) > 4.5f * Chunk.TileSize) return false;
        // Ensure >= 8.5 tiles of clear retreat behind us so we NEVER get trapped inside our
        // own 55 px BlastRadius (+ margin) by a wall or garden hill!
        for (int k = 1; k <= 8; k++)
            if (v.Solid(v.Me + new Vector2(-v.Toward * k * Chunk.TileSize, 0f))) return false;
        bool hasEnemyPlant = v.OpposingPlants.Count > 0;
        float closing = _s.Closing(v);
        return hasEnemyPlant || closing < 30f || adx >= 11f * Chunk.TileSize;
    }

    public bool SavingForPriorityPlant(BotView v)
    {
        if (!_s.Planting) return false;
        float adx = MathF.Abs(v.Dx);
        if (adx < MinRange || MathF.Abs(v.Me.X - _s.HomeX) > 2f * Chunk.TileSize) return false;
        float have = v.Self.Abilities.Meters.BuildMove + v.Self.Abilities.Meters.EruptMove;
        if (WantSiegePod(v) && have < PlantTuning.SiegePodCost + MaterialStrengths.BuildCostFor(TileType.Dirt))
            return true;
        if (adx <= SpitterRange && !PlantNearHome(v, SeedKind.Spitter)
            && have < PlantTuning.SpitterCost + MaterialStrengths.BuildCostFor(TileType.Dirt))
            return true;
        return false;
    }

    private bool Next(BotView v, out Job job)
    {
        job = default;
        float have = v.Self.Abilities.Meters.BuildMove + v.Self.Abilities.Meters.EruptMove;
        float adx  = MathF.Abs(v.Dx);
        float dirtCost = MaterialStrengths.BuildCostFor(TileType.Dirt);

        // Priority 1: SiegePod! 6s growth, 120-tile lance piercing 3 stone / 12 dirt, kills
        // enemy spitters/snappers/spikes and blasts opponent for 1.6 HP + stun + launch!
        // Skip slow Soil-laying on stone arenas at close/mid range (< 12.5 tiles) once the
        // opponent is observed using clods (adaptive tempo vs clod-throwers, full garden vs forts!).
        bool allowSoil = !_s.OpponentUsesClods || adx >= 12.5f * Chunk.TileSize;
        if (WantSiegePod(v))
        {
            if (have >= PlantTuning.SiegePodCost)
            {
                if (Try(v, SeedKind.SiegePod, 0, 1, ref job) || Try(v, SeedKind.SiegePod, 0, 2, ref job))
                    return true;
                if (allowSoil && have >= PlantTuning.SiegePodCost + dirtCost)
                    foreach (int stand in SoilStandsFront)
                        if (SoilCell(v, _s.HomeX + v.Toward * stand * Chunk.TileSize, 1, false, out _))
                        { job = new Job { Kind = SeedKind.SiegePod, StandDx = stand, CellDx = 1, Soil = true }; return true; }
            }
            // If we have an enemy spitter or fort in range, save for the SiegePod first!
            if (v.OpposingPlants.Count > 0 || _s.CampScore > 0.45f) return false;
        }

        // Priority 2: Spitter behind home (20-tile range, relentless 0.25 HP + hitstun chip).
        if (adx <= SpitterRange && !PlantNearHome(v, SeedKind.Spitter))
        {
            if (have < PlantTuning.SpitterCost) return false;
            if (Try(v, SeedKind.Spitter, 0, -1, ref job) || Try(v, SeedKind.Spitter, 0, -2, ref job)
                || Try(v, SeedKind.Spitter, -3, -1, ref job)) return true;
            if (allowSoil && have >= PlantTuning.SpitterCost + dirtCost)
                foreach (int stand in SoilStandsBack)
                    if (SoilCell(v, _s.HomeX + v.Toward * stand * Chunk.TileSize, -1, false, out _))
                    { job = new Job { Kind = SeedKind.Spitter, StandDx = stand, CellDx = -1, Soil = true }; return true; }
        }

        // Priority 3: Thorns ahead (dirt arenas).
        if (adx <= 18f * Chunk.TileSize && !ThornNearHome(v, +1) && have >= PlantTuning.ThornsCost)
        {
            if (Try(v, SeedKind.Thorns, 2, 1, ref job) || Try(v, SeedKind.Thorns, 1, 1, ref job))
                return true;
        }

        // Priority 4: Snapper in front (dirt arenas, 0.70 HP heavy bite beats guard!).
        if (adx <= 18f * Chunk.TileSize && !PlantNearHome(v, SeedKind.Snapper) && have >= PlantTuning.SnapperCost)
        {
            if (Try(v, SeedKind.Snapper, 0, 1, ref job) || Try(v, SeedKind.Snapper, 0, 2, ref job))
                return true;
        }

        // Priority 5: Thorns behind (dirt arenas).
        if (adx <= 18f * Chunk.TileSize && !ThornNearHome(v, -1) && have >= PlantTuning.ThornsCost)
        {
            if (Try(v, SeedKind.Thorns, -2, -1, ref job) || Try(v, SeedKind.Thorns, -1, -1, ref job))
                return true;
        }
        return false;
    }

    private bool Try(BotView v, SeedKind kind, int standDx, int cellDx, ref Job job)
    {
        float standX = _s.HomeX + v.Toward * standDx * Chunk.TileSize;
        if (!FindCell(v, kind, standX, cellDx * v.Toward, out _)) return false;
        job = new Job { Kind = kind, StandDx = standDx, CellDx = cellDx };
        return true;
    }

    private static bool FindCell(BotView v, SeedKind kind, float standX, int dxCells, out Point cell, bool cost = true)
    {
        var s = v.Self;
        var body = s.Body.Bounds;
        float shift = standX - s.Body.Position.X;
        var moved = new BoundingBox(body.Left + shift, body.Top, body.Right + shift, body.Bottom);
        int cx  = (int)MathF.Floor(standX / Chunk.TileSize) + dxCells;
        int cy0 = (int)MathF.Floor(s.Body.Position.Y / Chunk.TileSize);
        for (int dy = 0; dy <= 2; dy++)
        foreach (int sy in dy == 0 ? new[] { 0 } : new[] { dy, -dy })
        {
            cell = new Point(cx, cy0 + sy);
            var req = new PlantRequest
            {
                Seed = kind, Owner = s.Id, Faction = s.Faction, Team = s.Team,
                OwnerPos = new Vector2(standX, s.Body.Position.Y),
                OwnerBounds = PlantRules.CrouchedBounds(moved, v.Sim.Chunks),
                CellX = cell.X, CellY = cell.Y,
            };
            if (PlantRules.Evaluate(in req, v.Sim.Chunks, v.Sim.Entities, cost ? s.Abilities.Meters : null, out var site) == PlantVerdict.Ok
                && site.Root == PlantRoot.Below) return true;
        }
        cell = default;
        return false;
    }

    private bool SoilCell(BotView v, float standX, int dxCells, bool reach, out Point cell)
    {
        cell = default;
        var me = BarrierPlanner.BodyBox(v, new Vector2(standX, v.Me.Y), 0f);
        if (me.groundRow < 0) return false;
        int dir = dxCells * v.Toward;
        int gx  = (dir > 0 ? me.maxX : me.minX) + dir;
        int g   = BarrierPlanner.GroundRow(v, gx, me.groundRow - 1, 3);
        if (g < 0 || g != me.groundRow) return false;
        if (v.Sim.Chunks.GetCellType(gx, g) == TileType.Dirt) return false;
        if (!PlantRules.CellOpen(v.Sim.Chunks, gx, g - 1) || !PlantRules.CellOpen(v.Sim.Chunks, gx, g - 2)) return false;
        cell = new Point(gx, g - 1);
        return !reach || BarrierPlanner.InReach(v.Me, cell);
    }

    private int Count(BotView v) => _kind == SeedKind.Thorns
        ? v.Sim.Chunks.Thorns.LivePatchesOf((byte)v.Self.Team)
        : PlantRules.LiveCount(v.Sim.Entities, v.Self.Id, _kind);

    private static bool Armed(BotView v)
        => v.Self.CurrentAction is BlockPlaceAction && v.Self.CurrentActionVars.SeedMode
           && v.Self.CurrentActionVars.SeedArmed;

    public override void Begin(BotView v)
    {
        _t = 0; _scriptT = 0; _channelT = 0; _soilT = 0;
        if (!Next(v, out var job)) { _phase = Phase.Back; return; }
        _kind     = job.Kind;
        _standX   = _s.HomeX + v.Toward * job.StandDx * Chunk.TileSize;
        _cellDx   = job.CellDx * v.Toward;
        _soil     = job.Soil;
        _before   = Count(v);
        _origType = v.Self.ActiveBlockType;
        _phase    = Phase.Walk;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        SteppedFrame = v.Frame;
        _t++;
        input.RightClick = false;
        BotInput.Move(ref input, 0);
        if (_phase < Phase.Back && Threat(v)) _phase = Phase.Back;

        if (_phase == Phase.Walk)
        {
            float off = _standX - v.Me.X;
            if (MathF.Abs(off) > 3f && _t <= 60)
            {
                BotInput.Move(ref input, off > 0 ? 1 : -1);
                return true;
            }
            if (MathF.Abs(v.MyVel.X) > 12f && _t <= 70) return true;
            if (_soil) { _phase = Phase.Soil; _soilT = 0; }
            else
            {
                if (!FindCell(v, _kind, v.Me.X, _cellDx, out _cell)) return false;
                _siegeAim = ComputeSiegeAim(v, _cell);
                _phase = Phase.ToSeedBar;
            }
        }

        if (_phase == Phase.Soil)
        {
            _soilT++;
            if (_soilT == 1)
            {
                if (!SoilCell(v, v.Me.X, _cellDx * v.Toward, true, out var sc)) return false;
                _layer.Reset(spikes: false, TileType.Dirt);
                _layer.Cells.Add(sc);
                _soilCell = sc;
            }
            if (_soilT > 45) return false;
            if (!v.Solid(_soilCell))
            {
                if (_layer.Step(v, ref input) is BarrierLayer.Status.OutOfReach or BarrierLayer.Status.Stalled) return false;
                return true;
            }
            BarrierPlanner.PressPicker(ref input, _origType);
            _soil = false;
            if (!FindCell(v, _kind, v.Me.X, _cellDx, out _cell)) return false;
            _siegeAim = ComputeSiegeAim(v, _cell);
            _phase = Phase.ToSeedBar;
            return true;
        }

        _scriptT++;
        if (_phase < Phase.Channel && _scriptT > 28) _phase = Phase.Back;

        switch (_phase)
        {
            case Phase.ToSeedBar:
                if (!v.Self.SeedBarActive) { input.F = !v.Previous.F; return true; }
                _phase = Phase.Select;
                goto case Phase.Select;

            case Phase.Select:
                if (v.Self.SelectedSeed != _kind)
                {
                    switch (_kind)
                    {
                        case SeedKind.Spitter:  input.Num1 = true; break;
                        case SeedKind.Snapper:  input.Num2 = true; break;
                        case SeedKind.Thorns:   input.Num3 = true; break;
                        case SeedKind.SiegePod: input.Num4 = true; break;
                    }
                    return true;
                }
                _phase = Phase.Press;
                goto case Phase.Press;

            case Phase.Press:
                if (v.Previous.RightClick) return true;
                if (!FindCell(v, _kind, v.Me.X, _cellDx, out _cell)) { _phase = Phase.Back; goto case Phase.Back; }
                _siegeAim = ComputeSiegeAim(v, _cell);
                input.RightClick = true;
                input.MouseWorldPosition = BotView.CellCenter(_cell);   // press frame MUST be on the cell
                _phase = Phase.Channel;
                return true;

            case Phase.Channel:
                _channelT++;
                if (Count(v) > _before)
                {
                    Planted[(int)_kind]++;
                    if (_soilT > 0) SoilPlanted++;
                    _phase = Phase.Back; goto case Phase.Back;
                }
                if (!Armed(v) || _channelT > PlantTuning.SeedChannelFrames + 18)
                { _phase = Phase.Back; goto case Phase.Back; }
                input.RightClick = true;
                // For SiegePod, drag cursor along the horizontal aim vector so aim locks cleanly on completion!
                input.MouseWorldPosition = _kind == SeedKind.SiegePod
                    ? BotView.CellCenter(_cell) + _siegeAim * 44f
                    : BotView.CellCenter(_cell);
                return true;

            case Phase.Back:
            default:
                _phase = Phase.Back;
                input.RightClick = false;
                if (!v.Self.SeedBarActive) return false;
                input.F = !v.Previous.F;
                return _scriptT <= 28 + PlantTuning.SeedChannelFrames + 36;
        }
    }

    // Aim SiegePod horizontally toward opponent (or their Spitter if present!), keeping slope
    // shallow so the 2-lane lance never digs into the floor!
    private Vector2 ComputeSiegeAim(BotView v, Point cell)
    {
        var muzzle = BotView.CellCenter(cell) + new Vector2(0f, -Chunk.TileSize * 0.5f);
        var aimTarget = _s.TargetPos;
        // If opponent has a spitter on the same floor line, aim straight through it & the opponent.
        if (_s.OpposingSpitter != null && MathF.Abs(_s.OpposingSpitter.Body.Position.Y - muzzle.Y) < 3.5f * Chunk.TileSize)
            aimTarget = Vector2.Lerp(_s.TargetPos, _s.OpposingSpitter.Body.Position, 0.35f);
        var d = aimTarget - muzzle;
        if (MathF.Abs(d.X) < 1f) return new Vector2(v.Toward, 0f);
        // Keep vertical slope tiny so horizontal shots sweep the floor/torso cleanly across 30+ tiles.
        float maxSlope = 0.04f;
        float slope = Math.Clamp(d.Y / MathF.Abs(d.X), -maxSlope, maxSlope);
        return Vector2.Normalize(new Vector2(d.X >= 0f ? 1f : -1f, slope));
    }

    public override void Abort(BotView v, ref PlayerInput input)
    {
        input.RightClick = false;
        if (v.Self.SeedBarActive && !v.Previous.F) input.F = true;
    }
}

// ── ApexSpikeMoat: fort floor spikes around HomeX ──────────────────────────────────────
public sealed class ApexSpikeMoat : BotManeuver
{
    private readonly ApexSense _s;
    private readonly ApexGarden _garden;
    public ApexSpikeMoat(ApexSense s, ApexGarden garden) { _s = s; _garden = garden; }

    public int   NearTiles    = 1;
    public int   FarTiles     = 5;
    public int   BackTiles    = 3;
    public float MinGap       = 6.5f * Chunk.TileSize;
    public float ReserveBuild = 55f;

    public override int  Cooldown       => 30;
    public override bool OwnsLocomotion => true;

    private readonly BarrierLayer _layer = new();
    private readonly List<Point>  _cells = new();
    private TileType _origType;
    private bool _origSpikes;
    private int  _frames;

    public override float Score(BotView v)
    {
        if (!v.Grounded) return 0f;
        float adx = MathF.Abs(v.Dx);
        if (adx < MinGap || adx > 55f * Chunk.TileSize || MathF.Abs(v.Dy) > 6f * Chunk.TileSize) return 0f;
        if (_garden.SavingForPriorityPlant(v)) return 0f;
        // Don't spend meter spiking a spot we're about to leave.
        if (adx > 16f * Chunk.TileSize && _s.Closing(v) < 15f && v.OpposingPlants.Count == 0) return 0f;
        var m = v.Self.Abilities.Meters;
        if (m.Build < ReserveBuild || m.BuildMove + m.EruptMove < MaterialStrengths.SpikeBuildCost) return 0f;
        Plan(v, v.Toward);
        return _cells.Count >= 1 ? 0.85f : 0f;
    }

    private void Plan(BotView v, int dir)
    {
        _cells.Clear();
        if (MathF.Abs(v.Me.X - _s.HomeX) > 1.0f * Chunk.TileSize) return;
        var me = BarrierPlanner.BodyBox(v, v.Me, 0f);
        if (me.groundRow < 0) return;
        var them = BarrierPlanner.BodyBox(v, v.TargetPos, 3f);
        Side(v, dir, NearTiles, FarTiles, me, them);
        Side(v, -dir, 1, BackTiles, me, them);
    }

    private void Side(BotView v, int dir, int k0, int k1,
                      (int minX, int maxX, int minY, int maxY, int groundRow) me,
                      (int minX, int maxX, int minY, int maxY, int groundRow) them)
    {
        int edge = dir > 0 ? me.maxX : me.minX;
        for (int k = k0; k <= k1; k++)
        {
            int gx = edge + dir * k;
            if (gx >= them.minX - 1 && gx <= them.maxX + 1) break;
            int g = BarrierPlanner.GroundRow(v, gx, me.groundRow - 2, 4);
            if (g < 0 || v.Solid(gx, g - 1)) continue;
            var c = new Point(gx, g - 1);
            if (v.Sim.Chunks.GetCellState(c.X, c.Y) == TileState.Spike) continue;
            if (!BarrierPlanner.InReach(v.Me, c, 4f)) continue;
            _cells.Add(c);
        }
    }

    public override void Begin(BotView v)
    {
        _frames = 0;
        _origType   = v.Self.ActiveBlockType;
        _origSpikes = v.Self.SpikesSelected;
        Plan(v, v.Toward);
        _layer.Reset(spikes: true, TileType.Stone);
        _layer.Cells.AddRange(_cells);
        _layer.StallFrames = 18;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (++_frames > 55) return Restore(ref input);
        if (_layer.Step(v, ref input) != BarrierLayer.Status.Placing) return Restore(ref input);
        return true;
    }

    public override void Abort(BotView v, ref PlayerInput input) => Restore(ref input);

    private bool Restore(ref PlayerInput input)
    {
        input.RightClick = false; input.Shift = false;
        if (_origSpikes) input.Num5 = true; else BarrierPlanner.PressPicker(ref input, _origType);
        return false;
    }
}

// ── ApexCoverWall: 2-tall kerb vs Crystal Waves AND vs active opposing Spitters ────────
// A 2-tall Dirt/Stone kerb shatters Crystal Waves AND breaks an opposing Spitter's
// TileReach sightline so it cannot even shoot us (while our SiegePod shoots right through
// up to 3 Stone / 12 Dirt cells)!
public sealed class ApexCoverWall : BotManeuver
{
    private readonly ApexSense _s;
    public ApexCoverWall(ApexSense s) => _s = s;

    public override int  Cooldown       => 75;
    public override bool OwnsLocomotion => true;

    private readonly BarrierLayer _layer = new();
    private TileType _origType;
    private bool     _origSpikes;
    private int      _frames;

    public override float Score(BotView v)
    {
        if (!v.Grounded) return 0f;
        var m = v.Self.Abilities.Meters;

        // 1. Crystal wave coming: raise a 2-tall Stone kerb immediately!
        if (WallUpManeuver.CrystalThreat(v, 24f * Chunk.TileSize, 4f * Chunk.TileSize, out int cdir, out float cx))
        {
            if (m.BuildMove + m.EruptMove >= 2f * MaterialStrengths.BuildCostFor(TileType.Stone)
                && PlanColumn(v, cdir, cx, 2, TileType.Stone, out _))
                return 1.72f;
        }

        // 2. Active opposing Spitter has line of sight to us at range: raise a cheap 2-tall
        //    Dirt cover kerb (4 meter!) to shut it down completely!
        if (_s.OpposingSpitterHasLos && _s.OpposingSpitter != null && MathF.Abs(v.Dx) > 5.5f * Chunk.TileSize)
        {
            int sdir = _s.OpposingSpitter.Body.Position.X >= v.Me.X ? 1 : -1;
            if (m.BuildMove + m.EruptMove >= 2f * MaterialStrengths.BuildCostFor(TileType.Dirt)
                && PlanColumn(v, sdir, _s.OpposingSpitter.Body.Position.X, 2, TileType.Dirt, out _))
                return 1.38f;
        }
        return 0f;
    }

    private bool PlanColumn(BotView v, int dir, float beyondX, int height, TileType mat, out List<Point> cells)
    {
        cells = null;
        var me = BarrierPlanner.BodyBox(v, v.Me, 1f);
        if (me.groundRow < 0) return false;
        var them = BarrierPlanner.BodyBox(v, _s.TargetPos, 2f);
        int first = dir > 0 ? me.maxX + 1 : me.minX - 1;
        for (int i = 0; i < 3; i++)
        {
            int gx = first + dir * i;
            if (gx >= them.minX && gx <= them.maxX) return false;
            float colX = (gx + 0.5f) * Chunk.TileSize;
            if (dir > 0 ? colX >= beyondX - Chunk.TileSize : colX <= beyondX + Chunk.TileSize) return false;
            int g = BarrierPlanner.GroundRow(v, gx, me.groundRow - 1, 3);
            if (g < 0) continue;
            var list = new List<Point>();
            BarrierPlanner.AddColumn(v, list, gx, g, g - height);
            if (list.Count == 0) return false;   // already covered!
            if (!BarrierPlanner.InReach(v.Me, list[^1])) continue;
            cells = list;
            return true;
        }
        return false;
    }

    public override void Begin(BotView v)
    {
        _frames = 0;
        _origType   = v.Self.ActiveBlockType;
        _origSpikes = v.Self.SpikesSelected;
        TileType mat = TileType.Stone;
        List<Point> cells = null;
        if (WallUpManeuver.CrystalThreat(v, 24f * Chunk.TileSize, 4f * Chunk.TileSize, out int cdir, out float cx))
            PlanColumn(v, cdir, cx, 2, TileType.Stone, out cells);
        else if (_s.OpposingSpitter != null)
        {
            mat = TileType.Dirt;
            int sdir = _s.OpposingSpitter.Body.Position.X >= v.Me.X ? 1 : -1;
            PlanColumn(v, sdir, _s.OpposingSpitter.Body.Position.X, 2, mat, out cells);
        }
        _layer.Reset(spikes: false, mat);
        if (cells != null) _layer.Cells.AddRange(cells);
        _layer.StallFrames = 14;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (++_frames > 28) return Restore(ref input);
        if (_layer.Step(v, ref input) != BarrierLayer.Status.Placing) return Restore(ref input);
        return true;
    }

    public override void Abort(BotView v, ref PlayerInput input) => Restore(ref input);

    private bool Restore(ref PlayerInput input)
    {
        input.RightClick = false; input.Shift = false;
        if (_origSpikes) input.Num5 = true; else BarrierPlanner.PressPicker(ref input, _origType);
        return false;
    }
}

// ── ApexFoamClear: pave over opposing spikes with ultra-cheap Foam (0.35 meter/tile!) ──
// ChunkMap.TryRequestTile replaces any Spike cell immediately (WriteTile), and Foam
// decays harmlessly after 4 seconds! Clears spikes BOTH directly under our feet (so we
// never get trapped taking spike ticks on hills/valleys) AND ahead of our advance!
public sealed class ApexFoamClear : BotManeuver
{
    private readonly ApexSense _s;
    public ApexFoamClear(ApexSense s) => _s = s;

    public override int  Cooldown       => 25;
    public override bool OwnsLocomotion => true;

    private readonly BarrierLayer _layer = new();
    private readonly List<Point>  _cells = new();
    private TileType _origType;
    private bool     _origSpikes;
    private int      _frames;

    public override float Score(BotView v)
    {
        if (!v.Grounded) return 0f;
        if (_s.TargetAttacking && v.Dist < 6.5f * Chunk.TileSize) return 0f;
        if (v.Self.Abilities.Meters.BuildMove < 0.7f) return 0f;
        Plan(v, out bool underFeet);
        if (underFeet && _cells.Count >= 1) return 1.82f;   // urgent: delete spikes under our own feet!
        float adx = MathF.Abs(v.Dx);
        if (adx < 3.2f * Chunk.TileSize || adx > 16f * Chunk.TileSize) return 0f;
        return _cells.Count >= 2 ? 1.22f : 0f;
    }

    private void Plan(BotView v, out bool underFeet)
    {
        _cells.Clear();
        underFeet = false;
        var me = BarrierPlanner.BodyBox(v, v.Me, 0f);
        if (me.groundRow < 0) return;
        var them = BarrierPlanner.BodyBox(v, _s.TargetPos, 2f);

        // 1. Check directly under & immediately around our own body first (prevents spike trapping!).
        for (int gx = me.minX - 1; gx <= me.maxX + 1; gx++)
        {
            if (gx >= them.minX && gx <= them.maxX) continue;
            int g = BarrierPlanner.GroundRow(v, gx, me.groundRow - 2, 4);
            if (g < 0) continue;
            var c = new Point(gx, g - 1);
            if (v.Sim.Chunks.GetCellState(c.X, c.Y) == TileState.Spike
                && SpikeContactSystem.Opposes(v.Sim.Chunks.GetCellTeam(c.X, c.Y), v.Self.Team)
                && BarrierPlanner.InReach(v.Me, c, 2f))
            {
                _cells.Add(c);
                underFeet = true;
            }
        }

        // 2. Also sweep 1..5 tiles ahead toward the opponent!
        int edge = v.Toward > 0 ? me.maxX : me.minX;
        for (int k = 1; k <= 5; k++)
        {
            int gx = edge + v.Toward * k;
            if (gx >= them.minX && gx <= them.maxX) break;
            int g = BarrierPlanner.GroundRow(v, gx, me.groundRow - 2, 4);
            if (g < 0) continue;
            var c = new Point(gx, g - 1);
            if (_cells.Contains(c)) continue;
            if (v.Sim.Chunks.GetCellState(c.X, c.Y) == TileState.Spike
                && SpikeContactSystem.Opposes(v.Sim.Chunks.GetCellTeam(c.X, c.Y), v.Self.Team)
                && BarrierPlanner.InReach(v.Me, c, 3f))
                _cells.Add(c);
        }
    }

    public override void Begin(BotView v)
    {
        _frames = 0;
        _origType   = v.Self.ActiveBlockType;
        _origSpikes = v.Self.SpikesSelected;
        Plan(v, out _);
        _layer.Reset(spikes: false, TileType.Foam);
        _layer.Cells.AddRange(_cells);
        _layer.StallFrames = 12;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (++_frames > 20 || (MathF.Abs(v.Dx) < 3f * Chunk.TileSize && _s.TargetAttacking))
            return Restore(ref input);
        if (_layer.Step(v, ref input) != BarrierLayer.Status.Placing) return Restore(ref input);
        return true;
    }

    public override void Abort(BotView v, ref PlayerInput input) => Restore(ref input);

    private bool Restore(ref PlayerInput input)
    {
        input.RightClick = false; input.Shift = false;
        if (_origSpikes) input.Num5 = true; else BarrierPlanner.PressPicker(ref input, _origType);
        return false;
    }
}

// ── ApexPlantBury: instantly bury an opposing Spitter/Snapper/SiegePod in reach ────────
// Placing 1 Dirt block (2 meter) directly on an enemy plant's cell makes it Dormant
// immediately (stops shooting / cancels siege pod!) and kills it after 10s buried!
public sealed class ApexPlantBury : BotManeuver
{
    private readonly ApexSense _s;
    public ApexPlantBury(ApexSense s) => _s = s;

    public override int  Cooldown       => 35;
    public override bool OwnsLocomotion => true;

    private readonly BarrierLayer _layer = new();
    private TileType _origType;
    private bool     _origSpikes;
    private int      _frames;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.OpposingPlants.Count == 0) return 0f;
        if (_s.TargetAttacking && v.Dist < 6f * Chunk.TileSize) return 0f;
        if (v.Self.Abilities.Meters.BuildMove < MaterialStrengths.BuildCostFor(TileType.Dirt)) return 0f;
        return FindTarget(v, out _) ? 1.46f : 0f;
    }

    private static bool FindTarget(BotView v, out Point cell)
    {
        cell = default;
        float best = float.MaxValue;
        foreach (var p in v.OpposingPlants)
        {
            if (p.Dormant || p.Spent) continue;
            var c = new Point(p.CellX, p.CellY);
            if (!BarrierPlanner.InReach(v.Me, c, 2f)) continue;
            if (BarrierPlanner.Requested(v, c)) continue;
            float d = Vector2.Distance(v.Me, p.Body.Position);
            if (d < best) { best = d; cell = c; }
        }
        return best < float.MaxValue;
    }

    public override void Begin(BotView v)
    {
        _frames = 0;
        _origType   = v.Self.ActiveBlockType;
        _origSpikes = v.Self.SpikesSelected;
        _layer.Reset(spikes: false, TileType.Dirt);
        if (FindTarget(v, out var c)) _layer.Cells.Add(c);
        _layer.StallFrames = 14;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (++_frames > 20) return Restore(ref input);
        if (_layer.Step(v, ref input) != BarrierLayer.Status.Placing) return Restore(ref input);
        return true;
    }

    public override void Abort(BotView v, ref PlayerInput input) => Restore(ref input);

    private bool Restore(ref PlayerInput input)
    {
        input.RightClick = false; input.Shift = false;
        if (_origSpikes) input.Num5 = true; else BarrierPlanner.PressPicker(ref input, _origType);
        return false;
    }
}

// ── ApexSiegeDodge: exit a firing pod's footprint, then IMMEDIATELY resume fighting ────
// Unlike the stock SiegeDodgeManeuver (which holds motionless for up to 2 s after stepping
// clear, eating melee hits), this exits as soon as v.Me is safe; ApexBot.Locomote uses
// IsImminentDanger so normal movement never steps back into the blast/lance.
public sealed class ApexSiegeDodge : BotManeuver
{
    public const float WindowSeconds = 2.0f;
    public const float Margin        = Chunk.TileSize * 1.6f;
    public const float HopSeconds    = 0.3f;

    public override int  Cooldown       => 0;
    public override bool OwnsLocomotion => true;

    private SiegePodPlant _pod;
    private int _t;

    public static bool IsImminentDanger(BotView v, Vector2 pos, float window = WindowSeconds)
    {
        foreach (var p in v.SiegePods)
            if (InWindow(p, window) && Inside(v, p, pos)) return true;
        return false;
    }

    private static float TimeToFire(SiegePodPlant p) => p.GrowSeconds - p.Growth;
    private static bool InWindow(SiegePodPlant p, float window)
        => !p.Dormant && !p.HasFired && !p.IsDead && TimeToFire(p) <= window;

    private static bool Inside(BotView v, SiegePodPlant p, Vector2 pos)
    {
        var muzzle = p.Muzzle;
        float pad  = Margin + PlayerCharacter.Radius;
        if (Vector2.Distance(pos, muzzle) <= SiegeBlast.BlastRadius + pad) return true;
        var reach = SiegeBlast.Preview(v.Sim.Chunks, muzzle, p.Aim);
        for (int j = 0; j < reach.LaneCount; j++)
        {
            var lane = reach[j];
            var d = lane.End - lane.Start;
            float len = d.Length();
            if (len < 1e-3f) continue;
            var u = d / len;
            var r = pos - lane.Start;
            float along = Vector2.Dot(r, u);
            if (along < -pad || along > len + pad) continue;
            float perp = MathF.Abs(r.X * u.Y - r.Y * u.X);
            if (perp <= Chunk.TileSize * 0.5f + pad) return true;
        }
        return false;
    }

    private static SiegePodPlant Threat(BotView v, Vector2 pos)
    {
        foreach (var p in v.SiegePods)
            if (InWindow(p, WindowSeconds) && Inside(v, p, pos)) return p;
        return null;
    }

    public override float Score(BotView v) => Threat(v, v.Me) != null ? 2.5f : 0f;

    public override void Begin(BotView v) { _pod = Threat(v, v.Me); _t = 0; }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _t++;
        BotInput.Move(ref input, 0);
        input.Space = false;
        input.Down  = false;
        if (_pod == null || _pod.IsDead || _pod.HasFired || _t > 120) return false;
        // Key difference vs stock SiegeDodgeManeuver: once clear, release control immediately!
        if (!IsImminentDanger(v, v.Me)) return false;

        float step = Chunk.TileSize * 0.5f;
        float? escape = null;
        for (int k = 1; k <= 32; k++)
        {
            bool l = !IsImminentDanger(v, v.Me + new Vector2(-k * step, 0f));
            bool r = !IsImminentDanger(v, v.Me + new Vector2(k * step, 0f));
            if (l && r) { escape = (v.Me.X >= _pod.Muzzle.X ? 1f : -1f) * k * step; break; }
            if (l) { escape = -k * step; break; }
            if (r) { escape = k * step; break; }
        }
        if (escape.HasValue)
        {
            if (MathF.Abs(escape.Value) > 2f) BotInput.Move(ref input, escape.Value > 0f ? 1 : -1);
        }
        else if (TimeToFire(_pod) <= HopSeconds) input.Space = true;
        return true;
    }
}

// ── ApexTntReact: avoid live TNT explosions or bat them toward the opponent ────────────
// Reacts strictly after ApexSense.ReactionFrames (6f) of visibility. When a live TNT has
// plenty of fuse left and sits right between us and the opponent, bats it away with a fast
// slash; once the fuse gets short or we're inside its blast radius, sprints / dashes cleanly
// outside BlastRadius + safety margin (respecting walls and void rims) and hands control back.
public sealed class ApexTntReact : BotManeuver
{
    private readonly ApexSense _s;
    public ApexTntReact(ApexSense s) => _s = s;

    public const float EvadeWindowSeconds = 1.50f;
    public const float DashUrgentSeconds  = 0.70f;
    public const float BatMinFuseSeconds  = 1.15f;

    public override int  Cooldown       => _mode == 1 ? 26 : 0;
    public override bool OwnsLocomotion => true;

    private TntExplosive _tnt;
    private int          _mode;   // 0 = evade blast, 1 = bat TNT toward opponent
    private int          _t, _escapeDir;
    private bool         _dashed;

    public int Evades, Bats;

    public override float Score(BotView v)
    {
        var tnt = _s.NearestTnt;
        if (tnt == null || tnt.IsDead || tnt.Detonated) return 0f;
        if (v.Self.Combat.GrabbedActive) return 0f;

        float safeR = tnt.BlastRadius + PlayerCharacter.Radius + 18f;
        float dist  = _s.TntDist;

        // 1. High-urgency evade: inside blast footprint with detonation approaching!
        if (dist <= safeR && (tnt.FuseRemaining <= EvadeWindowSeconds || dist <= tnt.BlastRadius * 0.72f))
            return 2.38f;

        // 2. Tactical bat-away: plenty of fuse left, TNT sitting right in front of us toward
        //    the opponent (or between us and them) — smack it toward them before moving clear!
        if (v.Grounded && tnt.FuseRemaining >= BatMinFuseSeconds
            && dist <= 52f && MathF.Abs(tnt.Body.Position.Y - v.Me.Y) <= 28f
            && ApexSense.CanAttack(v, early: 1)
            && !(_s.TargetAttacking && v.Dist < 66f))
        {
            float tntDx = tnt.Body.Position.X - v.Me.X;
            bool towardTarget = tntDx * v.Toward >= -6f && MathF.Abs(v.Dx) >= 44f;
            if (towardTarget) return 1.84f;
        }
        return 0f;
    }

    public override void Begin(BotView v)
    {
        _t = 0;
        _dashed = false;
        _tnt = _s.NearestTnt;
        if (_tnt == null) { _mode = 0; return; }
        float safeR = _tnt.BlastRadius + PlayerCharacter.Radius + 18f;
        bool urgent = _s.TntDist <= safeR && (_tnt.FuseRemaining <= EvadeWindowSeconds || _s.TntDist <= _tnt.BlastRadius * 0.72f);
        _mode = urgent ? 0 : 1;
        if (_mode == 0) { _escapeDir = PickEscapeDir(v, _tnt); Evades++; }
        else Bats++;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _t++;
        if (_tnt == null || _tnt.IsDead || _tnt.Detonated || _t > 120) return false;

        if (_mode == 1)
        {
            // Quick swing to knock TNT away toward the opponent, then yield immediately.
            var pos = _tnt.Body.Position;
            int dir = pos.X >= v.Me.X ? 1 : -1;
            input.MouseWorldPosition = pos + new Vector2(dir * 20f, -12f);
            if (v.Facing != dir && _t == 1) { BotInput.Move(ref input, dir); return true; }
            if (_t <= 2) { input.LeftClick = true; return true; }
            return false;
        }

        // Evade mode: release control the instant we are safely outside the blast radius!
        if (!ApexSense.IsImminentTntDanger(v, v.Me, EvadeWindowSeconds + 0.25f)) return false;

        int dirEsc = PickEscapeDir(v, _tnt);
        if (dirEsc != 0) _escapeDir = dirEsc;
        BotInput.Move(ref input, _escapeDir);
        input.MouseWorldPosition = v.Me + new Vector2(_escapeDir * 90f, -24f);

        // If detonation is imminent and walking alone won't clear the blast, dash out!
        if (!_dashed && _tnt.FuseRemaining <= DashUrgentSeconds && !v.Self.Abilities.HasDashed)
        {
            bool safeToDash = !VoidGuard.Active(v)
                || (_s.Void?.FloorAt(v, v.Me.X + _escapeDir * 6f * Chunk.TileSize, v.Self.Body.Bounds.Bottom) ?? true);
            if (safeToDash)
            {
                input.Space = true;
                input.Shift = true;
                _dashed = true;
            }
        }
        return true;
    }

    private int PickEscapeDir(BotView v, TntExplosive tnt)
    {
        float step = Chunk.TileSize * 0.5f;
        float safeR = tnt.BlastRadius + PlayerCharacter.Radius + 20f;
        float feet = v.Self.Body.Bounds.Bottom;
        bool voidStage = VoidGuard.Active(v);
        int prefer = v.Me.X >= tnt.Body.Position.X ? 1 : -1;

        for (int k = 1; k <= 28; k++)
        {
            int d1 = prefer, d2 = -prefer;
            bool ok1 = SafeSpot(v, v.Me.X + d1 * k * step, v.Me.Y, feet, tnt.Body.Position, safeR, voidStage);
            bool ok2 = SafeSpot(v, v.Me.X + d2 * k * step, v.Me.Y, feet, tnt.Body.Position, safeR, voidStage);
            if (ok1) return d1;
            if (ok2) return d2;
        }
        // Fallback: prefer side with more room to wall/rim.
        bool wallPref = v.Solid(v.Me + new Vector2(prefer * 2f * Chunk.TileSize, 0f))
                     || (voidStage && _s.Void != null && !_s.Void.FloorAt(v, v.Me.X + prefer * 3f * Chunk.TileSize, feet));
        return wallPref ? -prefer : prefer;
    }

    private bool SafeSpot(BotView v, float x, float y, float feet, Vector2 tntPos, float safeR, bool voidStage)
    {
        if (Vector2.Distance(new Vector2(x, y), tntPos) < safeR) return false;
        if (v.Solid(new Vector2(x, y))) return false;
        if (voidStage && _s.Void != null && !_s.Void.FloorAt(v, x, feet)) return false;
        return true;
    }
}
