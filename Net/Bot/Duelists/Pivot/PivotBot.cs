using System;
using System.Linq;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Uses Apex's delayed eyes, interrupts, action scripts and attack pacing. Replaces the
// fort column and fixed melee band with a moving destination shared by movement and attacks.
public sealed class PivotBot : ApexBot
{
    public new static readonly DuelBot Create = (self, seed) => new PivotBot(seed, self);

    private const int Tile = Chunk.TileSize;
    private readonly ApexClodThrow _clod;
    private readonly ApexGrab _grab;
    private readonly PivotPursuit _pursuit;
    private readonly ApexClodDodge _dodge;
    private readonly ApexParry _parry;
    private readonly PivotSlash _slash;
    private bool _read = true, _repeat = true, _close = true;
    private bool _spacing = true, _terrain = true, _punish = true, _dig = true;
    private int _framesWithoutDamage, _throwWatchFrames;
    private float _lastHp, _predictedGap;
    private bool _commit, _holdForShot;

    public PivotBot(int seed = 1, int selfIndex = 0, bool voidAware = true)
        : base(seed, selfIndex, voidAware)
    {
        Sense.WaitForHistory = true;
        _clod = Maneuvers.OfType<ApexClodThrow>().Single();
        _grab = Maneuvers.OfType<ApexGrab>().Single();
        _parry = Maneuvers.OfType<ApexParry>().Single();
        _dodge = Maneuvers.OfType<ApexClodDodge>().Single();
        _dodge.ParryCharged = true;
        _parry.ProjectileLead = 3.5f;
        _clod.FinishDrag = true;
        _parry.TrackCore = true;
        _pursuit = new PivotPursuit(Sense);
        AddManeuver(_pursuit);
        _slash = new PivotSlash(Sense);
        AddManeuver(_slash);
    }

    public override void Set(string knob, bool on)
    {
        switch (knob)
        {
            case "close": _close = on; break;
            case "core": _parry.TrackCore = on; break;
            case "repeat": _repeat = on; break;
            case "lead": _parry.ProjectileLead = on ? 3.5f : 6.8f; break;
            case "drag": _clod.FinishDrag = on; break;
            case "parry": _dodge.ParryCharged = on; break;
            case "read": _read = on; break;
            case "slash": _slash.Enabled = on; break;
            case "spacing": _spacing = on; break;
            case "terrain": _terrain = on; break;
            case "punish": _punish = on; break;
            case "dig": _dig = on; break;
            case "pursuit": _pursuit.Enabled = on; break;
            default: base.Set(knob, on); break;
        }
    }

    protected override void Plan(BotView v)
    {
        // Estimate separation at the next opening. Bound the lead after launches,
        // wall impacts and respawns (a discontinuity in the delayed samples).
        float closing = Math.Clamp(Sense.Closing(v), -120f, 120f);
        _predictedGap = MathF.Abs(v.Dx) - closing * (ApexSense.ReactionFrames * Simulation.FixedDt + FrameData.GroundSlash1.Startup);
        _framesWithoutDamage = v.TargetHealth < _lastHp ? 0 : _framesWithoutDamage + 1;
        _slash.Observe(v);
        if (_read && Sense.Action == nameof(BlockGrabAction)) _throwWatchFrames = 18;
        else if (_throwWatchFrames > 0) _throwWatchFrames--;
        _lastHp = v.TargetHealth;
        // Don't spend the next parry window in an attack's recovery. Give a
        // feinted throw only a short pause, and never wait out a standoff.
        _holdForShot = _throwWatchFrames > 0 && _framesWithoutDamage < 180 && _predictedGap is > 95f and < 260f;
        bool opening = Sense.TargetRecovering || Sense.TargetHelpless || Sense.TargetGuarding
            || Sense.Action == nameof(BlockGrabAction);
        _commit = _framesWithoutDamage >= 120 || Sense.TargetPinned || opening && _predictedGap < 100f;
        _clod.DigBehind = _dig && (_commit || closing < 15f);
        // Keep the initiative against melee chasers. In a projectile duel
        // leave the full interval free to return a shot from solid footing.
        _clod.RepeatFrames = _repeat && !Sense.OpponentUsesClods ? 18 : 0;
        _grab.NeutralReach = _punish ? 51f : 0f;

        if (!_spacing || v.SiegePods.Count != 0)
        {
            base.Plan(v);
            return;
        }

        Sense.HomeSet = true;
        if (_holdForShot && v.Grounded)
        {
            Sense.HomeX = v.Me.X;
            return;
        }

        // If their feet are a level below us, horizontal tip range leaves
        // every attack out of reach. Walk to the lip and drop in. Also let
        // go of a perch that hasn't produced damage for three seconds.
        if (Sense.TargetOffStage || (_close && _predictedGap < 82f &&
            (v.Dy > 26f && v.TargetGrounded || _framesWithoutDamage >= 180)))
        {
            float goal = Sense.TargetOffStage ? v.TargetPos.X : v.TargetPos.X - v.Toward * 15f;
            Sense.HomeX = Void?.ClampX(v, goal, 3) ?? goal;
            return;
        }

        float reach;
        if (Sense.TargetAttacking && !Sense.TargetHelpless)
            reach = Sense.Action == nameof(StabAction) ? 95f : 72f;
        else if (_commit || _predictedGap < 60f && ApexSense.CanAttack(v))
            reach = 37f;
        else if (_predictedGap < 82f || _clod.CooldownLeft > 12)
            reach = 64f;
        else
            reach = closing > 15f ? 124f : 104f;

        float ideal = v.Me.X + v.Toward * (_predictedGap - reach);
        if (_predictedGap < 95f && !v.LineOfSight()) ideal = v.TargetPos.X - v.Toward * 22f;

        // Never choose to give ground through a wall or into a drop.
        if ((ideal - v.Me.X) * v.Toward < 0f && (Sense.WallBehind(v) || Sense.MyBack < 6 * Tile))
            ideal = v.Me.X;

        if (_terrain && v.Grounded)
            ideal = SelectFloor(v, ideal);
        Sense.HomeX = Void?.ClampX(v, ideal, _close && Sense.TargetPinned ? 3 : 5) ?? ideal;
    }

    // Search a short horizon along our route. Price a crater by the depth we have
    // to climb back out, and look for a clear shot from the new height. Distance
    // still matters so a distant, perfect perch cannot lure us out of the fight.
    private float SelectFloor(BotView v, float ideal)
    {
        int floor = BarrierPlanner.BodyBox(v, v.Me, 0f).groundRow;
        if (floor < 0) return ideal;
        float best = float.PositiveInfinity, goal = ideal;
        int cx = BotView.Cell(v.Me).X;
        float wanted = Math.Clamp(ideal, v.Me.X - 9 * Tile, v.Me.X + 9 * Tile);
        for (int k = -10; k <= 10; k++)
        {
            int col = cx + k;
            float x = (col + 0.5f) * Tile;
            if (MathF.Abs(x - wanted) > 4 * Tile) continue;
            int row = BarrierPlanner.GroundRow(v, col, floor - 3, 7);
            if (row < 0 || v.Solid(col, row - 1) || v.Solid(col, row - 2) || v.Solid(col, row - 3)) continue;
            if (SpikeGuard.Hostile(v, col, row)) continue;
            var stand = new Vector2(x, v.Me.Y + (row - floor) * Tile);
            if (ApexSiegeDodge.IsImminentDanger(v, stand)) continue;
            float cost = MathF.Abs(x - wanted) + 0.1f * MathF.Abs(x - v.Me.X);
            cost += Math.Clamp(row - floor, -1, 3) * (_commit ? 4f : 10f);
            if (MathF.Abs(v.Dx) < _clod.MaxRange && v.FirstSolidAlong(stand, v.TargetPos).HasValue) cost += 18f;
            if (!v.Solid(col - v.Toward, row)) cost += 7f;
            if (cost < best) { best = cost; goal = x; }
        }
        return goal;
    }

    protected override int WalkDirection(BotView v)
    {
        if (!_spacing || v.SiegePods.Count != 0) return base.WalkDirection(v);
        float dx = Sense.HomeX - v.Me.X;
        return MathF.Abs(dx) > 5f ? Math.Sign(dx) : 0;
    }

    protected override float Score(BotManeuver m, BotView v)
    {
        if (_holdForShot && (m.IsAttack || m == _pursuit || IsSetup(m))) return 0f;
        if (IsSetup(m) && (_commit || _predictedGap < 170f || Sense.OpponentUsesClods || Sense.Closing(v) > 15f))
            return 0f;
        if (_spacing && m is ApexRetreat) return 0f;
        if (_punish)
        {
            // The low sweep can't reach uphill. Do not donate its 16f recovery
            // at the old 70px tip, or dash into a throw we could parry on foot.
            if (m is ApexCrouchSlash && !Sense.TargetOffStage && (_predictedGap > 52f || v.Dy < -10f || Sense.TargetGuarding)) return 0f;
            if (m is ApexStab && (_predictedGap > 83f || !v.LineOfSight() || Sense.TargetAttacking)) return 0f;
            if (m is ApexDashPunish && (Sense.Action == nameof(BlockGrabAction) || _predictedGap > 95f)) return 0f;
            if (m is ApexGrab && !v.LineOfSight()) return 0f;
            if (m is PulseManeuver) return 0f;
        }
        return m.Score(v);
    }

    // Guards can themselves emit jumps and clicks. Limit the actual output,
    // including movement and picker keys, after both vetoes.
    private readonly int[] _next = new int[14];
    protected override void FilterInput(BotView v, ref PlayerInput input)
    {
        Spikes.Apply(v, ref input);
        Void?.Apply(v, ref input);
        var prev = v.Previous;
        void Limit(int i, ref bool down, bool held)
        {
            if (!down || held) return;
            if (v.Frame < _next[i]) down = false;
            else _next[i] = v.Frame + 5;
        }
        Limit(0, ref input.Left, prev.Left);
        Limit(1, ref input.Right, prev.Right);
        Limit(2, ref input.Up, prev.Up);
        Limit(3, ref input.Down, prev.Down);
        Limit(4, ref input.Shift, prev.Shift);
        Limit(5, ref input.Space, prev.Space);
        Limit(6, ref input.LeftClick, prev.LeftClick);
        Limit(7, ref input.RightClick, prev.RightClick);
        Limit(8, ref input.F, prev.F);
        Limit(9, ref input.Num1, prev.Num1);
        Limit(10, ref input.Num2, prev.Num2);
        Limit(11, ref input.Num3, prev.Num3);
        Limit(12, ref input.Num4, prev.Num4);
        Limit(13, ref input.Num5, prev.Num5);
    }
}
