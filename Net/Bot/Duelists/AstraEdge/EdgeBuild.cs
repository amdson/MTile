using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Short contiguous Shift+RMB strokes. Start inside the normal build radius,
// then use face-adjacent sprout support to continue the same stroke.
internal sealed class EdgeBuild(ApexSense sense) : BotManeuver
{
    private const int T = Chunk.TileSize;
    private int _wallAt, _spikeAt, _bridgeAt, _step;
    private Point _start, _delta;
    private Point[] _cells;
    private int _count;
    private TileType _material;
    public override int Cooldown => 12;
    public override bool OwnsLocomotion => true;
    public override bool IsAttack => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.Previous.RightClick || v.Previous.LeftClick || sense.IncomingProj != null ||
            v.Self.Combat.BlocksAttack || v.Self.Combat.HitstunActive || v.Self.Combat.GuardCharged ||
            sense.TargetAttacking && v.Dist < 85) return 0;
        return Plan(v);
    }

    private float Plan(BotView v)
    {
        var m = v.Self.Abilities.Meters;
        var me = BotView.Cell(v.Me);
        int dir = v.Toward;
        int row = BarrierPlanner.GroundRow(v, me.X, me.Y, 5);
        if (row < 0) return 0;
        float gap = sense.PredictedGap(v, 4);
        if (sense.OnVoidStage && gap > 115 && v.Frame >= _bridgeAt && !sense.TargetOffStage && m.BuildMove >= 8)
        {
            for (int i = 1; i <= 5; i++)
            {
                int x = me.X + dir * i;
                if (sense.Void.FloorAt(v, (x + 0.5f) * T, row * T)) continue;
                if (!v.Solid(x - dir, row)) break;
                for (int width = 2; width <= 7; width++)
                {
                    int far = BarrierPlanner.GroundRow(v, x + width * dir, row - 3, 7);
                    if (far < 0) continue;
                    return Stroke(new Point(x, row), new Point(dir, 0), width, TileType.Dirt, 1.91f);
                }
                break;
            }
        }

        // Seal the return path as they rise, or shut the inner side of a
        // depression. Leave enough room on our side to jump or swipe.
        if (v.Frame >= _wallAt && gap > 54 && m.BuildMove >= 12 &&
            (sense.TargetOffStage || sense.TargetPinned || v.Dy > 15 || sense.TargetRanged))
        {
            int offset = Math.Clamp((int)(gap / T) - 2, 3, 5);
            for (int i = offset; i >= 3; i--)
            {
                int x = me.X + dir * i;
                int y = BarrierPlanner.GroundRow(v, x, row - 2, 5) - 1;
                if (y < 0 || !v.Sim.Chunks.CanRequestTile(x, y) || !BarrierPlanner.InReach(v.Me, new Point(x, y))) continue;
                if (gap > 135 && !sense.TargetOffStage && !sense.TargetRanged) break;
                return Stroke(new Point(x, y), new Point(0, -1), 4, TileType.Stone,
                    sense.TargetOffStage || v.Dy > 15 || sense.TargetPinned && gap < 105 ? 1.89f : 1.39f);
            }
        }

        // Crystal-wave spike strip (Shift+RMB): place the root near us and chain forward
        // toward the opponent for 3–4 cells (plus a 1-cell upward spire tip when they are
        // elevated or airborne) so the crystal wave ripples straight into them and leaves
        // rooting ground thorns across their approach/retreat path.
        if (v.Frame < _spikeAt || gap > 165 || !m.CanAfford(TileType.Spike)) return 0;
        int startOff = gap < 44 ? 1 : 2;
        int sx = me.X + dir * startOff;
        int sy = BarrierPlanner.GroundRow(v, sx, row - 2, 6) - 1;
        if (sy < 0 || !v.Sim.Chunks.GetCellState(sx, sy).IsOpen() ||
            !BarrierPlanner.InReach(v.Me, new Point(sx, sy))) return 0;

        int maxLen = Math.Min(4, Math.Max(2, (int)(m.BuildMove / MaterialStrengths.SpikeBuildCost)));
        var pts = new System.Collections.Generic.List<Point>(maxLen);
        pts.Add(new Point(sx, sy));
        int curX = sx, curY = sy;
        for (int k = 1; k < maxLen; k++)
        {
            int nx = curX + dir;
            // On the final cell, bend upward into air if the opponent is jumping/elevated
            // so the crystal wave intercepts their aerial arc too.
            if (k == maxLen - 1 && (v.Dy < -14f || !v.TargetGrounded) && v.Sim.Chunks.GetCellState(curX, curY - 1).IsOpen())
            {
                pts.Add(new Point(curX, curY - 1));
                break;
            }
            if (!v.Sim.Chunks.GetCellState(nx, curY).IsOpen()) break;
            pts.Add(new Point(nx, curY));
            curX = nx;
        }
        return StrokeCells(pts.ToArray(), TileType.Spike, 1.76f);
    }

    private float Stroke(Point start, Point delta, int count, TileType type, float value)
    {
        _cells = null;
        _start = start;
        _delta = delta;
        _count = count;
        _material = type;
        return value;
    }

    private float StrokeCells(Point[] cells, TileType type, float value)
    {
        _cells = cells;
        _count = cells.Length;
        _material = type;
        return value;
    }

    public override void Begin(BotView v)
    {
        _step = 0;
        if (_material == TileType.Dirt) _bridgeAt = v.Frame + 75;
        if (_material == TileType.Stone) _wallAt = v.Frame + 140;
        if (_material == TileType.Spike) _spikeAt = v.Frame + 72;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (!v.Self.Abilities.Meters.CanAfford(_material)) return false;
        BarrierPlanner.PressPicker(ref input, _material);
        input.Shift = input.RightClick = true;
        var cell = _cells != null
            ? _cells[_step]
            : new Point(_start.X + _delta.X * _step, _start.Y + _delta.Y * _step);
        input.MouseWorldPosition = BotView.CellCenter(cell);
        return ++_step < _count;
    }
}
