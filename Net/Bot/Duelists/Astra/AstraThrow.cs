using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

internal sealed class AstraThrow
{
    private int _carry;
    private Vector2 _anchor, _swipe;
    private readonly VoidGuard _terrain = new();

    public void Begin(BotView v, ref PlayerInput input)
    {
        _carry = 0;
        input.LeftClick = input.Shift = true;
        // Point beyond terrain-grab reach. Only the angle matters to a body grab.
        input.MouseWorldPosition = v.Me + new Vector2(80 * v.Toward, Math.Clamp(v.Dy * 1.5f, -50, 50));
    }

    public void Step(BotView v, Vector2 aim, ref PlayerInput input)
    {
        if (v.Self.CurrentActionVars.GrabVictim.IsNone)
        {
            input.LeftClick = input.Shift = true;
            input.MouseWorldPosition = aim;
            return;
        }
        if (++_carry == 1)
        {
            var feet = v.Self.Body.Bounds.Bottom;
            float left = _terrain.RimDistance(v, v.Me.X, feet, -1);
            float right = _terrain.RimDistance(v, v.Me.X, feet, 1);
            // A narrow fissure usually gives the victim a landing on the
            // far slab. Prefer impact damage there and away from the rim.
            if (MathF.Min(left, right) < 112 && v.Grounded
                && !_terrain.HasJumpableGap(v, v.Me.X, feet, left < right ? -1 : 1, out _, out _, out _))
            {
                int side = left < right ? -1 : 1;
                _anchor = v.Me + new Vector2(42 * side, -13);
                _swipe = new Vector2(19 * side, -2);
            }
            else
            {
                // Lift before the downswing to build impact speed even on flat ground.
                _anchor = v.Me + new Vector2(34 * v.Toward, -64);
                _swipe = new Vector2(0, 25);
            }
        }
        input.MouseWorldPosition = _anchor + _swipe * Math.Max(0, _carry - 5);
        input.LeftClick = input.Shift = _carry < 10;
    }
}
