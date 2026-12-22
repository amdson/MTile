using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Short surface cuts. A cursor just inside the top edge at a tile seam
// tethers the pair on that row, leaving the lower row as a walking surface.
internal sealed class AstraSling
{
    private const int Tile = Chunk.TileSize;
    private Vector2 _seam, _pull;
    private int _age;
    private bool _soft;
    public bool Pulled { get; private set; }

    public bool Start(BotView v, ApexSense eyes, ref PlayerInput input)
    {
        if (!ApexSense.CanBlockGrab(v)) return false;
        int d = v.Toward;
        var me = BotView.Cell(v.Me);
        for (int k = 5; k >= 2; --k)
        {
            int x = me.X + k * d;
            int y = BarrierPlanner.GroundRow(v, x, me.Y - 2, 6);
            if (y < 0 || !v.Solid(x - d, y) || v.Solid(x - d, y - 1)) continue;
            var material = v.Sim.Chunks.GetCellType(x, y);
            if (!TileTypes.IsGrabbable(material) || !TileTypes.IsGrabbable(v.Sim.Chunks.GetCellType(x - d, y))) continue;
            Vector2 end = BotView.CellCenter(new Point(x, y));
            if (Vector2.Distance(end, v.Me) > PullPointEntity.GrabReach - 1) continue;
            _seam = end - new Vector2(d * Tile * 0.5f, Tile * 0.5f - 1);
            // On dirt paint the inner 2x2 first, then the outer surface
            // pair. Six blocks trigger launch, but stone is too heavy.
            _soft = material == TileType.Dirt && k >= 4 && v.Solid(x - 3 * d, y)
                && v.Sim.Chunks.GetCellType(x - 2 * d, y + 1) == TileType.Dirt;
            var origin = _seam + new Vector2(_soft ? -Tile * d : 0, _soft ? 8 : 4.5f);
            // Low ballistic arc. Lead by perception delay, pull time and
            // estimated flight, limiting extrapolation after knockback.
            float speed = LobbedAreaProjectile.MaxSpeedForMass(
                LobbedAreaProjectile.ComputeClodMass(_soft ? 6 : 2, material, MovementConfig.Current), MovementConfig.Current);
            var delta = v.TargetPos - origin;
            float lead = 0.13f + MathF.Abs(delta.X) / speed;
            delta.X += Math.Clamp(eyes.TargetVelSmooth.X, -60, 60) * lead;
            if (!v.TargetGrounded) delta.Y += Math.Clamp(eyes.TargetVelSmooth.Y * lead * 0.5f, -30, 30);
            float g = Simulation.WorldGravityY * MovementConfig.Current.GrabClodGravityScale;
            float run = MathF.Max(12, MathF.Abs(delta.X));
            float s2 = speed * speed;
            float disc = s2 * s2 - g * (g * run * run - 2 * delta.Y * s2);
            if (disc < 0) continue;
            float slope = MathF.Max(0.3f, g > 0 ? (s2 - MathF.Sqrt(disc)) / (g * run) : -delta.Y / run);
            var dir = Vector2.Normalize(new Vector2(d, -slope));
            if (v.Solid(origin + dir * 36) || v.Solid(origin + dir * 64)) continue;
            // One firm swipe.
            _pull = origin + dir * 65;
            _age = 0;
            Pulled = false;
            input.Shift = input.LeftClick = true;
            input.MouseWorldPosition = _soft ? _seam + new Vector2(-2 * Tile * d, Tile - 1) : _seam;
            return true;
        }
        return false;
    }

    public void Step(ref PlayerInput input)
    {
        _age++;
        input.LeftClick = input.Shift = _age < 6;
        input.MouseWorldPosition = _soft && _age == 1 ? _seam : _pull;
        Pulled = _age >= (_soft ? 2 : 1) && _age < 6;
    }
}
