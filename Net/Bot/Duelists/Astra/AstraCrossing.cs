using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Reserve the movement keys across a known gap. A free-fall prediction made
// mid-jump doesn't account for the second jump and dash still in the plan.
internal sealed class AstraCrossing
{
    private const int T = Chunk.TileSize;
    private int _direction, _start, _dash;
    private float _landing, _top;

    public bool Continue(BotView v, ref PlayerInput input)
    {
        if (_direction == 0) return false;
        int age = v.Frame - _start;
        float left = (_landing - v.Me.X) * _direction;
        if (age > 100 || v.Self.Combat.Helpless || v.Self.Combat.HitstunActive
            || v.Me.Y > _top + 4*T || left < 0 || (age > 4 && v.Grounded))
        {
            _direction = 0;
            return false;
        }
        BotInput.Move(ref input, _direction);
        var abilities = v.Self.Abilities;
        bool launch = age < 11;
        bool second = age >= 18 && age <= 28 && left > 28;
        if (age >= 35 && !abilities.HasDashed && left > 33 && !v.Previous.Space && _dash < _start)
            _dash = v.Frame;
        bool dash = _dash >= _start && v.Frame - _dash <= 1;
        input.MouseWorldPosition = v.Me + new Vector2(_direction * 90, -17);
        input.Shift = dash;
        input.Space = launch || second || v.Frame == _dash;
        return true;
    }

    // Lay an extension from the last supported column toward a distant
    // landing. Only solid cells count as footing, even after a placement.
    public bool Extend(BotView v, ref PlayerInput input)
    {
        int d = v.Toward;
        int x = BotView.Cell(v.Me).X;
        int y = BarrierPlanner.BodyBox(v, v.Me, 0).groundRow;
        if (y < 0 || v.Self.Combat.BlocksAttack || v.Self.Abilities.Condition.RecoveryActive) return false;
        for (int k = 1; k <= 6; k++)
        {
            int nx = x + d * k;
            int step = BarrierPlanner.GroundRow(v, nx, y - 2, 4);
            if (step >= 0) { y = step; continue; }
            var cell = new Point(nx, y);
            if (BarrierPlanner.Requested(v, cell) || !BarrierPlanner.InReach(v.Me, cell, 0)) return false;
            input.Num2 = input.Shift = input.RightClick = true;
            input.MouseWorldPosition = BotView.CellCenter(cell);
            return true;
        }
        return false;
    }

    public bool Start(BotView v, VoidGuard guard, ref PlayerInput input)
    {
        int d = v.Toward;
        float feet = v.Self.Body.Bounds.Bottom;
        if (!guard.HasJumpableGap(v, v.Me.X + 6*d, feet, d, out _, out int x, out int y)) return false;
        float landing = (x + 0.5f + d) * T;
        if (MathF.Abs(landing - v.Me.X) > 113 || (v.TargetPos.X - landing) * d < -24) return false;
        _landing = landing;
        _top = y * T;
        _direction = d;
        _start = v.Frame;
        return Continue(v, ref input);
    }
}
