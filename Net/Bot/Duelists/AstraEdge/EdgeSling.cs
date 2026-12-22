using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Skim a single exposed course. Two overlapping brush passes near the
// surface pick up a horizontal strip without tethering the row underneath.
// Also converts a spent backstop into a shot at chest height.
internal sealed class EdgeSling(ApexSense sense) : BotManeuver
{
    private const int T = Chunk.TileSize;
    private int _age;
    private Vector2 _start, _end, _origin, _aim;

    public override bool IsAttack => true;
    public override int Cooldown => 10;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || !ApexSense.CanAttack(v, 0) || !ApexSense.CanBlockGrab(v) || v.Previous.LeftClick ||
            v.Self.Combat.GuardCharged || sense.IncomingProj != null ||
            MathF.Abs(v.Dx) is < 65 or > 345 || v.Dy is < -110 or > 130 ||
            sense.PredictedGap(v, 6) < 57) return 0;
        var c = BotView.Cell(v.Me);
        float best = 0;
        for (int i = -3; i <= 4; i++)
        {
            int x = c.X + i * v.Toward;
            int y = BarrierPlanner.GroundRow(v, x, c.Y - 3, 7);
            if (y < 0 || v.Solid(x, y - 1)) continue;
            var material = v.Sim.Chunks.GetCellType(x, y);
            var cell = BotView.CellCenter(new Point(x, y));
            if (!TileTypes.IsGrabbable(material) || Vector2.Distance(v.Me, cell) > 49) continue;
            bool raised = y <= c.Y;
            if (raised && i <= 0) continue;
            // Rip an owned wall out through its middle. The lower launch
            // angle from this height is what makes it useful at a cliff.
            if (raised && material == TileType.Stone &&
                v.Sim.Chunks.Ownership.StrengthFor(x, y, BlockOwnership.OwnerFor(v.Self.Faction), v.Sim.Chunks.TerrainFrame) > 0 &&
                v.Solid(x, y + 1) && !v.Solid(x + v.Toward, y + 1))
            {
                _origin = cell + new Vector2(0, T);
                _start = _end = _origin;
                _aim = Direction(v, _origin, 3, material, -0.28f);
                return 1.96f;
            }
            bool soft = material is TileType.Dirt or TileType.Foam or TileType.Sand;
            int length = 1;
            if (soft && !raised)
                while (length < 6)
                {
                    int col = x + length * v.Toward;
                    if (v.Solid(col, y - 1) || !v.Solid(col, y) || v.Sim.Chunks.GetCellType(col, y) != material ||
                        Vector2.Distance(v.Me, BotView.CellCenter(new Point(col, y))) > 54) break;
                    length++;
                }
            var origin = cell + Vector2.UnitX * (v.Toward * (length - 1) * T * 0.5f);
            float dx = (v.TargetPos.X - origin.X) * v.Toward;
            if (dx < 25 || dx > 307) continue;
            float quality = 10 + (raised ? 32 : length * 3) + (soft ? 4 : 0) + i;
            if (quality <= best) continue;
            var d = Direction(v, origin, Math.Max(3, length), material);
            if (v.Solid(origin + d * 29) || v.Solid(origin + d * 48)) continue;
            best = quality;
            _origin = origin;
            _aim = d;
            float half = Math.Max(0, length - 3) * T * 0.5f * v.Toward;
            _start = origin - new Vector2(half, 4);
            _end = origin + new Vector2(half, -4);
        }
        return best > 0 ? 1.77f : 0;
    }

    private Vector2 Direction(BotView v, Vector2 origin, int count, TileType material, float minimum = 0.26f)
    {
        var cfg = MovementConfig.Current;
        float speed = LobbedAreaProjectile.MaxSpeedForMass(LobbedAreaProjectile.ComputeClodMass(count, material, cfg), cfg);
        float flight = Vector2.Distance(origin, v.TargetPos) / speed;
        Vector2 offset = v.TargetPos - origin;
        offset.X += Math.Clamp(sense.TargetVelSmooth.X, -60, 60) * (flight + 0.16f);
        float dx = Math.Max(15, MathF.Abs(offset.X));
        float g = Simulation.WorldGravityY * cfg.GrabClodGravityScale;
        float s2 = speed * speed;
        float disc = s2 * s2 - g * (g * dx * dx - 2 * offset.Y * s2);
        float slope = (s2 - MathF.Sqrt(MathF.Max(0, disc))) / (g * dx);
        return Vector2.Normalize(new Vector2(v.Toward, -Math.Clamp(slope, minimum, 1.6f)));
    }

    public override void Begin(BotView v) => _age = 0;

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _age++;
        if (_age > 1 && v.Self.CurrentActionName != nameof(BlockGrabAction))
        {
            if (_age <= 4 || _age > 13) return false;
            input.LeftClick = true;
            return true;
        }
        input.Shift = input.LeftClick = true;
        input.MouseWorldPosition = _age switch
        {
            1 or 2 => _start,
            3 or 4 => _end,
            5 => _origin + _aim * 32,
            6 => _origin + _aim * 51,
            _ => _origin + _aim * 63
        };
        return _age < 9;
    }
}
