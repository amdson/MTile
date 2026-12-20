using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Latch using a short open-air aim. Once caught, aim from our own hand and
// the visible terrain only. The target samples will still show the approach.
internal sealed class EdgeThrow(ApexSense sense) : BotManeuver
{
    private const int T = Chunk.TileSize;
    private int _age, _carry;
    private Vector2 _from, _stroke;
    private int _lift;
    public override bool OwnsLocomotion => true;
    public override bool IsAttack => true;
    public override int Cooldown => 15;

    public bool Holding(BotView v) => v.Self.CurrentActionName == nameof(GrabAction)
        && !v.Self.CurrentActionVars.GrabVictim.IsNone;

    public override float Score(BotView v)
    {
        if (v.Previous.LeftClick || v.Self.Combat.GuardCharged || sense.TargetUngrabbable
            || v.Self.Combat.BlocksAttack || !v.LineOfSight()) return 0;
        if (!ApexSense.CanAttack(v, 0) && v.Self.CurrentActionName != nameof(GuardAction)) return 0;
        var d = sense.Predicted(v, 6) - v.Me;
        float reach = v.Grounded ? 51 : 34;
        if (MathF.Abs(d.Y) > 27 || MathF.Abs(d.X) > reach || MathF.Abs(v.Dx) > reach + 18) return 0;
        if (v.Grounded && (v.Toward > 0 ? sense.RimRight : sense.RimLeft) < T && MathF.Abs(v.Dx) > 34) return 0;
        return sense.TargetAttacking && !sense.TargetRecovering ? 1.52f : 2.07f;
    }

    public override void Begin(BotView v) => _age = _carry = 0;

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (!Holding(v))
        {
            if (_carry > 0 || ++_age > 16) return false;
            bool reaching = v.Self.CurrentActionName == nameof(GrabAction);
            if (!reaching && v.Facing != v.Toward && _age <= 3)
            {
                BotInput.Move(ref input, v.Toward);
                return true;
            }
            if (!reaching && _age > 4) return false;
            var aim = sense.Predicted(v, 3) - v.Me;
            input.MouseWorldPosition = v.Me + new Vector2(v.Toward * 21, Math.Clamp(aim.Y, -22, 10));
            if (v.Solid(input.MouseWorldPosition)) input.MouseWorldPosition = v.Me + new Vector2(v.Toward * 9, 0);
            input.Shift = input.LeftClick = true;
            return true;
        }

        if (_carry++ == 0) Plan(v);
        // Swipe velocity is smoothed over the held frames. Release a frame
        // after the last sample, since GrabAction.Exit reads the previous EMA.
        int swipe = Math.Max(0, _carry - _lift);
        input.MouseWorldPosition = _from + swipe * _stroke;
        input.LeftClick = input.Shift = swipe <= 4;
        return input.LeftClick;
    }

    private void Plan(BotView v)
    {
        var c = BotView.Cell(v.Me);
        int best = 0;
        // For nearly symmetric exits vary the side, never the swipe accuracy.
        int preferred = v.Rng.Next(2) == 0 ? v.Toward : -v.Toward;
        void Offer(int value, Vector2 hand, Vector2 direction, int lift)
        {
            if (value <= best) return;
            best = value;
            _from = v.Me + hand;
            _stroke = Vector2.Normalize(direction) * 21f;
            _lift = lift;
        }

        // Lift before driving down. A horizontal scrape rarely clears the
        // 400 px/s crush threshold. Keep the victim clear of our own body.
        Offer(1, new Vector2(v.Toward * 26, -49), Vector2.UnitY, 7);
        for (int side = -1; side <= 1; side += 2)
        {
            int bias = side == preferred ? 2 : 0;
            for (int k = 2; k <= 12; k++)
            {
                int x = c.X + side * k;
                if (v.Solid(x, c.Y))
                {
                    Offer(30 - k, new Vector2(-side * 13, -6), new Vector2(side, 0), 5);
                    break;
                }
                int y = BarrierPlanner.GroundRow(v, x, c.Y, 5) - 1;
                if (y >= 0 && v.Sim.Chunks.GetCellState(x, y) == TileState.Spike &&
                    v.Sim.Chunks.GetCellTeam(x, y) == v.Self.Team)
                {
                    Vector2 hand = new(side * Math.Min(38, k * T), -40);
                    Offer(60 - k, hand, BotView.CellCenter(new Point(x, y)) - v.Me - hand, 6);
                }
            }
            if (!sense.OnVoidStage) continue;
            // Trace the surface beyond craters. A narrow through-hole wants
            // a vertical drop, a wide channel wants a fast flat launch that
            // passes under the upper satellites and over the lower shelf.
            int gap = 0;

            for (int k = 1; k <= 41; k++)
            {
                int x = c.X + k * side;
                if (VoidGuard.FloorRow(v, x, c.Y - 3) >= 0) { gap = 0; continue; }
                gap++;
                int lip = k - gap;
                if (gap == 3 && lip <= 5)
                {
                    float dx = (x - side + 0.5f) * T - v.Me.X;
                    float reach = MathF.Min(MathF.Abs(dx), 55);
                    Offer(160 - lip + bias, new Vector2(side * reach, -17),
                        new Vector2(side * (MathF.Abs(dx) - reach) / 90, 1), 7);
                }
                // A short seam followed by another slab is not the
                // outer void. Throw over it, keeping the arc above the wing.
                if (gap == 6 && lip <= 15 && VoidGuard.FloorRow(v, x + side * 3, c.Y - 3) >= 0)
                    Offer(120 - lip + bias, new Vector2(side * 38, -26), new Vector2(side, -0.07f), 5);
                if (gap == 8 && lip <= 31)
                {
                    bool blocked = v.FirstSolidAlong(v.Me, v.Me + new Vector2(side * 95, 0)).HasValue;
                    float pitch = blocked ? -0.2f : lip < 10 ? 0.52f : lip < 15 ? 0.31f : lip < 21 ? 0.16f : -0.04f;
                    Offer(128 - lip + bias, new Vector2(side * 23, -48), new Vector2(side, pitch), 6);
                    break;
                }
            }
        }
    }
}
