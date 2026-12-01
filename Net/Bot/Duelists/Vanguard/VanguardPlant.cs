using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Vanguard's gardener: plants the next thing the fort is missing, through the raw gesture a
// human uses (F to the seed bar, the seed's number key, hold RMB on the cell for the
// crouched channel, F back). The script is PlantSpitterManeuver's, generalised over the
// seed kind and with a short walk to the planting spot in front.
//
// The garden, in build order (each only if it is not already alive near home):
//   Spitter   one cell behind home     — chip at range for the rest of the bout; makes
//                                        the opponent come to the fort instead of waiting.
//   Snapper   one cell in front        — a heavy bite on whoever steps into melee range.
//   Thorns A  seeded a few cells ahead — a self-growing spike carpet over the approach,
//   Thorns B  and one a few behind       ten cells for less than the price of five spikes.
// Everything needs a dirt root in reach, so on a stone arena no job is ever legal and the
// maneuver never scores.
public sealed class VanguardPlant : BotManeuver
{
    private readonly RampartSense _s;
    public VanguardPlant(RampartSense s) => _s = s;

    public float MinRange      = 8f * Chunk.TileSize;    // opponent horizontal gap to start
    public float MaxRange      = 16.5f * Chunk.TileSize; // further than this the fort is going to move (Rampart's AdvanceGap)
    public float AbortRange    = 5f * Chunk.TileSize;    // opponent this close mid-script: give up
    public int   QuietFrames   = 45;                     // frames since we were last hit
    public int   WalkFrames    = 70;                     // budget to reach the planting spot
    public int   TimeoutFrames = 30;                     // ToSeedBar..Press must finish by then
    public int   ChannelSlack  = 20;
    public int   BackFrames    = 20;
    public float NearTiles     = 7f;                     // "alive near home" radius
    public float Utility       = 0.9f;                   // above the spike moat (0.85)
    public int   Spitters = 1;                           // spitters wanted near home
    public float SpitterMaxRange = 17f * Chunk.TileSize;
    public bool  UseSpitter = true, UseSnapper = true, UseThorns = true;

    public override int  Cooldown => 20;
    public override bool OwnsLocomotion => true;

    private enum Phase { Walk, ToSeedBar, Select, Press, Channel, Back }
    private Phase _phase;
    private int   _t, _scriptT, _channelT;
    private Point _cell;
    private float _standX;
    private SeedKind _kind;
    private int   _before;

    // The frame Step last ran on: the brain's seed-bar guard leaves the bar alone only then.
    internal int SteppedFrame = int.MinValue;
    public readonly int[] Planted = new int[5];   // by SeedKind, diagnostics

    private struct Job { public SeedKind Kind; public int StandDx, CellDx; public bool Soil; }

    public override float Score(BotView v) => Applicable(v) && Next(v, out _) ? Utility : 0f;

    private bool Applicable(BotView v)
    {
        float adx = MathF.Abs(v.Dx);
        if (!v.Grounded || adx < MinRange || adx > MaxRange) return false;
        if (MathF.Abs(v.Me.X - _s.HomeX) > 1.5f * Chunk.TileSize) return false;   // only at the fort
        if (Situation.IsAttack(v.TargetAction) || v.FramesSinceHit <= QuietFrames) return false;
        var c = v.Self.Combat;
        if (c.HitstunActive || c.StunActive || c.GrabbedActive) return false;
        string a = v.Self.CurrentActionName;
        return a == "NullAction" || a == "RecoveryAction";
    }

    private bool Threat(BotView v) => MathF.Abs(v.Dx) < AbortRange || (Situation.IsAttack(v.TargetAction) && v.Dist < 8f * Chunk.TileSize);

    private int HomeCell => (int)MathF.Floor(_s.HomeX / Chunk.TileSize);

    private bool PlantNearHome(BotView v, SeedKind kind)
    {
        int n = 0, want = kind == SeedKind.Spitter ? Spitters : 1;
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && !p.IsDead && !p.Spent && p.Owner == v.Self.Id && p.Seed == kind
                && MathF.Abs(p.CellX - HomeCell) <= NearTiles && ++n >= want) return true;
        return false;
    }

    // A live patch of ours seeded on the `side` (+1 toward the opponent, -1 behind) of home.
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

    // The first missing piece that is legal right now (cost, cap, root). Pure query.
    private bool Next(BotView v, out Job job)
    {
        job = default;
        float have = v.Self.Abilities.Meters.BuildMove + v.Self.Abilities.Meters.EruptMove;
        // A spitter only where it will reach: its range is 20 tiles, so not from a spawn
        // the fort is about to walk away from.
        if (UseSpitter && MathF.Abs(v.Dx) <= SpitterMaxRange && !PlantNearHome(v, SeedKind.Spitter))
        {
            // Saving up for it: nothing cheaper jumps the queue.
            if (have < PlantTuning.CostFor(SeedKind.Spitter)) return false;
            // Beside us, else past the back of the spike moat (which takes the cells between).
            if (Try(v, SeedKind.Spitter, 0, -1, ref job) || Try(v, SeedKind.Spitter, 0, -2, ref job)
                || Try(v, SeedKind.Spitter, -3, -1, ref job) || Try(v, SeedKind.Spitter, -4, -1, ref job)) return true;
            // No dirt in reach (a stone arena): lay one dirt block behind us and plant on it.
            if (LaySoil && have >= PlantTuning.CostFor(SeedKind.Spitter) + MaterialStrengths.BuildCostFor(TileType.Dirt))
                foreach (int stand in SoilStands)
                    if (SoilCell(v, _s.HomeX + v.Toward * stand * Chunk.TileSize, -1, false, out _))
                    { job = new Job { Kind = SeedKind.Spitter, StandDx = stand, CellDx = -1, Soil = true }; return true; }
        }
        if (UseThorns && !ThornNearHome(v, +1))
        {
            if (have < PlantTuning.CostFor(SeedKind.Thorns)) return false;
            if (Try(v, SeedKind.Thorns, 2, 1, ref job) || Try(v, SeedKind.Thorns, 1, 1, ref job)
                || Try(v, SeedKind.Thorns, 5, 1, ref job)) return true;
        }
        if (UseSnapper && !PlantNearHome(v, SeedKind.Snapper))
        {
            if (have < PlantTuning.CostFor(SeedKind.Snapper)) return false;
            if (Try(v, SeedKind.Snapper, 0, 1, ref job) || Try(v, SeedKind.Snapper, 0, 2, ref job)) return true;
        }
        if (UseThorns && !ThornNearHome(v, -1))
        {
            if (have < PlantTuning.CostFor(SeedKind.Thorns)) return false;
            if (Try(v, SeedKind.Thorns, -2, -1, ref job) || Try(v, SeedKind.Thorns, -1, -1, ref job)) return true;
        }
        return false;
    }

    // Would `kind` be legal standing standDx cells from home (toward the opponent), in the
    // cell cellDx further on? Judged against the body moved to that spot.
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
        int cx = (int)MathF.Floor(standX / Chunk.TileSize) + dxCells;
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

    private static readonly int[] SoilStands = { 0, -3, -4 };

    // Where a dirt block would go to make a root: on the floor, dxCells (toward the
    // opponent) from the body's edge when it stands at standX, with two open cells above
    // the floor for block + plant. `reach` also asks that we can place it from here.
    private bool SoilCell(BotView v, float standX, int dxCells, bool reach, out Point cell)
    {
        cell = default;
        var me = BarrierPlanner.BodyBox(v, new Vector2(standX, v.Me.Y), 0f);
        if (me.groundRow < 0) return false;
        int dir = dxCells * v.Toward;
        int gx = (dir > 0 ? me.maxX : me.minX) + dir;
        int g = BarrierPlanner.GroundRow(v, gx, me.groundRow - 1, 3);
        if (g < 0 || g != me.groundRow) return false;                      // level floor only
        if (v.Sim.Chunks.GetCellType(gx, g) == TileType.Dirt) return false; // dirt already: the plain path's job
        if (!PlantRules.CellOpen(v.Sim.Chunks, gx, g - 1) || !PlantRules.CellOpen(v.Sim.Chunks, gx, g - 2)) return false;
        cell = new Point(gx, g - 1);
        return !reach || BarrierPlanner.InReach(v.Me, cell);
    }

    // The spitter is wanted and there is somewhere to put it, but the working pool is short:
    // nothing else should drain the pool meanwhile.
    public bool SavingForSpitter(BotView v)
    {
        float adx = MathF.Abs(v.Dx);
        if (!UseSpitter || adx > SpitterMaxRange || adx < MinRange + 2f * Chunk.TileSize || PlantNearHome(v, SeedKind.Spitter)) return false;
        if (MathF.Abs(v.Me.X - _s.HomeX) > 1.5f * Chunk.TileSize) return false;
        float have = v.Self.Abilities.Meters.BuildMove + v.Self.Abilities.Meters.EruptMove;
        if (have >= PlantTuning.CostFor(SeedKind.Spitter) + MaterialStrengths.BuildCostFor(TileType.Dirt)) return false;
        foreach (int stand in SoilStands)
        {
            float x = _s.HomeX + v.Toward * stand * Chunk.TileSize;
            if (FindCell(v, SeedKind.Spitter, x, -v.Toward, out _, cost: false)) return true;
            if (LaySoil && SoilCell(v, x, -1, false, out _)) return true;
        }
        return false;
    }

    private int Count(BotView v) => _kind == SeedKind.Thorns
        ? v.Sim.Chunks.Thorns.LivePatchesOf((byte)v.Self.Team)
        : PlantRules.LiveCount(v.Sim.Entities, v.Self.Id, _kind);

    private static bool Armed(BotView v)
        => v.Self.CurrentAction is BlockPlaceAction && v.Self.CurrentActionVars.SeedMode
           && v.Self.CurrentActionVars.SeedArmed;

    public override void Begin(BotView v)
    {
        _t = 0; _scriptT = 0; _channelT = 0;
        if (!Next(v, out var job)) { _phase = Phase.Back; return; }
        _kind = job.Kind;
        _standX = _s.HomeX + v.Toward * job.StandDx * Chunk.TileSize;
        _cellDx = job.CellDx * v.Toward;
        _before = Count(v);
        _phase = Phase.Walk;
        _soil = job.Soil; _soilT = 0;
        _origType = v.Self.ActiveBlockType;
    }
    private int _cellDx;
    private Point _soilCell;
    private bool _soil;
    private int  _soilT;
    private TileType _origType;
    private readonly BarrierLayer _layer = new();
    public bool LaySoil = true;
    public int  SoilPlanted;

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
            if (MathF.Abs(off) > 3f && _t <= WalkFrames)
            {
                BotInput.Move(ref input, off > 0 ? 1 : -1);
                return true;
            }
            if (MathF.Abs(v.MyVel.X) > 12f && _t <= WalkFrames + 12) return true;   // settle
            if (_soil)
            {
                // Lay the dirt block (Shift+RMB, dirt selected), wait for it to set, put the
                // picker back, then carry on as on any dirt floor.
                _soilT++;
                if (_soilT == 1)
                {
                    if (!SoilCell(v, v.Me.X, _cellDx * v.Toward, true, out var sc)) return false;
                    _layer.Reset(spikes: false, TileType.Dirt);
                    _layer.Cells.Add(sc);
                    _soilCell = sc;
                }
                if (_soilT > 50) return false;
                if (!v.Solid(_soilCell))
                {
                    if (_layer.Step(v, ref input) is BarrierLayer.Status.OutOfReach or BarrierLayer.Status.Stalled) return false;
                    return true;
                }
                BarrierPlanner.PressPicker(ref input, _origType);
                _soil = false;
                return true;
            }
            if (!FindCell(v, _kind, v.Me.X, _cellDx, out _cell)) return false;
            _phase = Phase.ToSeedBar;
        }
        _scriptT++;
        if (_phase < Phase.Channel && _scriptT > TimeoutFrames) _phase = Phase.Back;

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
                        case SeedKind.Spitter: input.Num1 = true; break;
                        case SeedKind.Snapper: input.Num2 = true; break;
                        case SeedKind.Thorns:  input.Num3 = true; break;
                    }
                    return true;
                }
                _phase = Phase.Press;
                goto case Phase.Press;

            case Phase.Press:
                if (v.Previous.RightClick) return true;
                if (!FindCell(v, _kind, v.Me.X, _cellDx, out _cell)) { _phase = Phase.Back; goto case Phase.Back; }
                input.RightClick = true;
                input.MouseWorldPosition = BotView.CellCenter(_cell);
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
                if (!Armed(v) || _channelT > PlantTuning.SeedChannelFrames + ChannelSlack)
                { _phase = Phase.Back; goto case Phase.Back; }
                input.RightClick = true;
                input.MouseWorldPosition = BotView.CellCenter(_cell);
                return true;

            case Phase.Back:
            default:
                _phase = Phase.Back;
                input.RightClick = false;
                if (!v.Self.SeedBarActive) return false;
                input.F = !v.Previous.F;
                return _scriptT <= TimeoutFrames + PlantTuning.SeedChannelFrames + ChannelSlack + BackFrames;
        }
    }

    public override void Abort(BotView v, ref PlayerInput input)
    {
        input.RightClick = false;
        if (v.Self.SeedBarActive && !v.Previous.F) input.F = true;
    }
}
