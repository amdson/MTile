using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Start from a supported face on the inside of the predicted landing.
// The cursor can charge a distant floor even when a hand placement cannot reach it.
internal sealed class EdgeWave(ApexSense sense) : BotManeuver
{
    private readonly AvalancheLauncher _launcher = new() { PreferredMaterial = TileType.Foam, PullSpeed = 13 };
    private const int T = Chunk.TileSize;
    private int _side;
    private TileType _plannedMaterial = TileType.Foam;
    public override int Cooldown => 85;
    public override bool IsAttack => true;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.Previous.RightClick || !ApexSense.CanAttack(v) ||
            v.Self.Abilities.Meters.Build < 36 || v.Self.Combat.GuardCharged ||
            sense.IncomingProj != null || MathF.Abs(v.Dx) is < 70 or > 740 ||
            v.Dy is < -240 or > 185 || sense.PredictedGap(v, 24) < 64) return 0;
        if (!Find(v, out _, out _)) return 0;

        // Choose spike crystal waves when the opponent is on-stage and grounded/guarding
        // at mid-to-long range (fast 1.4 s charge + sweeping crystal damage + thorn carpet),
        // and keep foam waves for off-stage / rim ring-out shoves.
        bool useCrystal = v.Self.Abilities.Meters.CrystalWaveReady
            && !sense.TargetOffStage
            && sense.TargetBack > 8 * T
            && MathF.Abs(v.Dy) < 55f
            && (sense.TargetGuarding || v.TargetGrounded && MathF.Abs(v.Dx) <= 280f);
        _plannedMaterial = useCrystal ? TileType.Spike : TileType.Foam;

        if (sense.TargetOffStage || sense.TargetBack <= 10 * T || sense.TargetGuarding) return 1.84f;
        return v.Dist > 260 || sense.TargetRanged || !v.LineOfSight() || useCrystal ? 1.44f : 0;
    }

    private static bool Find(BotView v, out Vector2 origin, out Vector2 dir)
    {
        var tc = BotView.Cell(v.TargetPos);
        int lead = Math.Clamp(3 + (int)(-v.Toward * v.TargetVel.X * 0.45f / T), 2, 7);
        dir = Vector2.Normalize(new Vector2(v.Toward, -0.22f));
        for (int i = 0; i <= lead + 10; i++)
        {
            int k = i <= lead ? lead - i : i;
            int x = tc.X - k * v.Toward;
            if ((x - BotView.Cell(v.Me).X) * v.Toward < 3) continue;
            int y = BarrierPlanner.GroundRow(v, x, tc.Y - 5, 15);
            if (y < 0 || v.Solid(x, y - 1)) continue;
            origin = BotView.CellCenter(new Point(x, y - 1));
            for (int angle = 0; angle < 3; angle++)
            {
                dir = Vector2.Normalize(new Vector2(v.Toward, -0.22f - angle * 0.25f));
                if (AvalancheLauncher.FindChargePoint(v, origin, dir, 3 * T, out _)) return true;
            }
        }
        origin = default;
        return false;
    }

    public override void Begin(BotView v)
    {
        _side = v.Toward;
        _launcher.PreferredMaterial = _plannedMaterial;
        Find(v, out var p, out var d);
        // 30% faster avalanche charge (1.4 s ramp): 20 frames cleanly clears EruptMinToFire.
        _launcher.Plan(v, p, d, _plannedMaterial == TileType.Spike ? 22 : 20);
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (!_launcher.Pulling && (v.Toward != _side || sense.PredictedGap(v, 2) < 52))
        {
            _launcher.Cancel(ref input);
            return false;
        }
        return _launcher.Step(v, ref input) == AvalancheLauncher.Status.Running;
    }

    public override void Abort(BotView v, ref PlayerInput input) => _launcher.Cancel(ref input);
}
