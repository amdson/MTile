using System;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Tactician grab executor combining:
//   1. Frame-1 atomic Shift+LMB chord (aiming 80 px past terrain-grab reach so BlockGrabAction never steals it!)
//   2. BallisticProbes-driven throw selection (outer void ring-out > wall/spike slam > lift-before-slam floor crush!)
//   3. High-velocity lift-before-slam on flat terrain (lifts victim 64 px up then whips straight down at +25 px/f
//      for heavy crush damage + stun into guaranteed GroundSlash1->2->3 follow-ups!)
public sealed class PlannedGrabExecutor : IExecutor
{
    public string Name => "Grab";
    public bool IsAttack => true;
    public bool CompletedSuccessfully { get; private set; }

    private const float LungeReachX = 52f;
    private const float Tile        = Chunk.TileSize;

    private enum Phase : byte { Approach, Face, Press, CarrySwipe }

    private Phase   _phase;
    private int     _t;
    private int     _carry;
    private Vector2 _anchor;
    private Vector2 _swipeStep;
    private bool    _latched;

    // Set by CombatProposer right before StartActive (also refreshed upon latch).
    public Vector2 PlannedThrowDir = new(0f, 1f);

    public void Begin(BotContext ctx)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        float adx = MathF.Abs(s.Predicted(v, 2f).X - v.Me.X);
        if (adx > LungeReachX)
            _phase = Phase.Approach;
        else if (v.Facing != v.Toward && adx > 10f)
            _phase = Phase.Face;
        else
            _phase = Phase.Press;

        _t       = 0;
        _carry   = 0;
        _latched = false;
        CompletedSuccessfully = false;
    }

    public bool Step(BotContext ctx, ref PlayerInput input)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        var c = v.Self.Combat;

        if (c.HitstunActive || c.StunActive || c.GrabbedActive)
            return false;

        _t++;

        bool inGrab = v.Self.CurrentActionName == nameof(GrabAction);
        bool holdingVictim = inGrab && !v.Self.CurrentActionVars.GrabVictim.IsNone;

        if (_phase == Phase.Approach)
        {
            if (s.TargetAttacking || s.TargetUngrabbable || MathF.Abs(v.Dy) > 28f || _t > 12)
                return false;
            float adx = MathF.Abs(s.Predicted(v, 2f).X - v.Me.X);
            if (adx > LungeReachX)
            {
                BotInput.Move(ref input, v.Toward);
                return true;
            }
            _phase = (v.Facing != v.Toward && adx > 10f) ? Phase.Face : Phase.Press;
            _t = 1;
        }

        if (_phase == Phase.Face)
        {
            if (v.Facing != v.Toward && _t <= 2)
            {
                BotInput.Move(ref input, v.Toward);
                return true;
            }
            _phase = Phase.Press;
            _t = 1;
        }

        if (_phase == Phase.Press)
        {
            if (holdingVictim)
            {
                _latched = true;
                _phase   = Phase.CarrySwipe;
                _carry   = 0;
                SelectAnchorAndSwipe(ctx, out _anchor, out _swipeStep);
            }
            else
            {
                // First press frame: verify atomic Shift+LMB chord legality so Shift is never emitted naked.
                if (_t == 1 && !ctx.Scheduler.CanStartGrabChord(v.Frame))
                    return false;

                // Aim 80 px past PullPointEntity.GrabReach so terrain BlockGrabAction NEVER steals Shift+LMB!
                input.Shift     = true;
                input.LeftClick = true;
                input.MouseWorldPosition = _t == 1
                    ? v.Me + new Vector2(80f * v.Toward, Math.Clamp(v.Dy * 1.5f, -50f, 50f))
                    : s.Predicted(v, 2f);

                if (_t >= 3 && !inGrab) return false;
                if (_t > 14) return false;
                return true;
            }
        }

        // Phase.CarrySwipe: 5 frames carry to anchor (lift or rim alignment), then 4 frames high-speed swipe, release on frame 10!
        if (!holdingVictim)
        {
            CompletedSuccessfully = _latched;
            return false;
        }

        _carry++;
        input.MouseWorldPosition = _anchor + _swipeStep * Math.Max(0, _carry - 5);
        bool hold = _carry < 10;
        input.LeftClick = hold;
        input.Shift     = hold;
        if (!hold)
        {
            CompletedSuccessfully = _latched;
            return false;
        }
        return true;
    }

    public void Abort(BotContext ctx, ref PlayerInput input)
    {
        input.LeftClick = false;
        input.Shift     = false;
        CompletedSuccessfully = false;
    }

    // Chooses anchor + per-frame swipe velocity for the latched victim:
    //   1. Through-hole fissure vertical drop (3+ tile void hole within 5 tiles) -> dunk straight down!
    //   2. Outer void exit (8+ tile void channel within 31 tiles) -> distance-calibrated pitch!
    //   3. Own planted Spike tile within 12 tiles -> slam directly onto our spikes!
    //   4. Wall within 12 tiles -> wall-slam crush!
    //   5. Open flat terrain -> LIFT 56 px upward then whip straight down at +25 px/f (floor crush!).
    private static void SelectAnchorAndSwipe(BotContext ctx, out Vector2 anchor, out Vector2 swipeStep)
    {
        var v = ctx.View;
        var c = BotView.Cell(v.Me);
        int best = 0;
        Vector2 bestAnchor = v.Me + new Vector2(30f * v.Toward, -58f);
        Vector2 bestSwipe  = new Vector2(0f, 25f);

        void Offer(int val, Vector2 handOffset, Vector2 dir, float speed = 22f)
        {
            if (val <= best) return;
            best = val;
            bestAnchor = v.Me + handOffset;
            bestSwipe  = Vector2.Normalize(dir) * speed;
        }

        // Baseline: lift-before-slam on flat ground (clears crush threshold + guaranteed combo follow-up).
        Offer(1, new Vector2(30f * v.Toward, -58f), Vector2.UnitY, 25f);

        bool onVoid = VoidGuard.Active(v);
        for (int side = -1; side <= 1; side += 2)
        {
            int bias = side == v.Toward ? 2 : 0;
            for (int k = 2; k <= 12; k++)
            {
                int x = c.X + side * k;
                if (v.Solid(x, c.Y))
                {
                    Offer(30 - k, new Vector2(-side * 13f, -6f), new Vector2(side, 0f), 22f);
                    break;
                }
                int y = BarrierPlanner.GroundRow(v, x, c.Y, 5) - 1;
                if (y >= 0 && v.Sim.Chunks.GetCellState(x, y) == TileState.Spike
                    && v.Sim.Chunks.GetCellTeam(x, y) == v.Self.Team)
                {
                    var hand = new Vector2(side * MathF.Min(38f, k * Tile), -40f);
                    Offer(65 - k, hand, BotView.CellCenter(new Point(x, y)) - v.Me - hand, 22f);
                }
            }

            if (!onVoid) continue;
            int gap = 0;
            for (int k = 1; k <= 36; k++)
            {
                int x = c.X + k * side;
                if (VoidGuard.FloorRow(v, x, c.Y - 3) >= 0) { gap = 0; continue; }
                gap++;
                int lip = k - gap;
                // Narrow fissure through-hole right beside us: vertical drop straight into the abyss!
                if (gap == 3 && lip <= 5)
                {
                    float dx = (x - side + 0.5f) * Tile - v.Me.X;
                    float reach = MathF.Min(MathF.Abs(dx), 55f);
                    Offer(160 - lip + bias, new Vector2(side * reach, -17f),
                        new Vector2(side * (MathF.Abs(dx) - reach) / 90f, 1f), 22f);
                }
                // True outer void channel: distance-calibrated pitch that clears lower shelves / passes under upper satellites!
                if (gap == 8 && lip <= 28)
                {
                    bool blocked = v.FirstSolidAlong(v.Me, v.Me + new Vector2(side * 95f, 0f)).HasValue;
                    float pitch = blocked ? -0.20f : lip < 10 ? 0.50f : lip < 15 ? 0.28f : lip < 21 ? 0.14f : -0.05f;
                    Offer(132 - lip + bias, new Vector2(side * 24f, -46f), new Vector2(side, pitch), 22f);
                    break;
                }
            }
        }

        anchor    = bestAnchor;
        swipeStep = bestSwipe;
    }

    // Evaluates candidate throw vectors using BallisticProbes for CombatProposer scoring & non-rim throws.
    public static Vector2 SelectBestThrowDir(BotContext ctx)
    {
        var v    = ctx.View;
        var grid = ctx.Get<LocalGridData>();

        // On void stages near a true outer rim (not a jumpable internal fissure), throw straight off the void rim!
        if (VoidGuard.Active(v) && v.Grounded && ctx.Void != null)
        {
            float feet  = v.Self.Body.Bounds.Bottom;
            float left  = ctx.Void.RimDistance(v, v.Me.X, feet, -1);
            float right = ctx.Void.RimDistance(v, v.Me.X, feet,  1);
            int side    = left < right ? -1 : 1;
            // Forward only: a backward throw is too weak to ring anyone out (GrabAction.ThrowVelocity).
            if (side == v.Toward
                && MathF.Min(left, right) < 116f && !ctx.Void.HasJumpableGap(v, v.Me.X, feet, side, out _, out _, out _))
                return Vector2.Normalize(new Vector2(side, -0.14f));
        }

        ReadOnlySpan<Vector2> dirs = stackalloc Vector2[]
        {
            new(-1.00f, -0.25f),
            new( 1.00f, -0.25f),
            new(-1.00f, -0.48f),
            new( 1.00f, -0.48f),
            new(-1.00f,  0.00f),
            new( 1.00f,  0.00f),
            new( 0.00f,  1.00f), // Lift-before-slam floor crush
        };

        var origin = v.Me + new Vector2(v.Toward * 14f, -4f);
        float bestScore = float.NegativeInfinity;
        Vector2 bestDir = new Vector2(0f, 1f);
        bool hasFloorBelow = v.FirstSolidAlong(v.Me, v.Me + new Vector2(0f, 3.5f * Tile)).HasValue;

        for (int i = 0; i < dirs.Length; i++)
        {
            var d = Vector2.Normalize(dirs[i]);
            bool isFloorSlam = d.Y > 0.85f;
            if (isFloorSlam && !hasFloorBelow) continue;

            var probe = BallisticProbes.ProbeGrabThrow(v, origin, d);

            float score = 0f;
            if (probe.VoidRingOut) score += 10.0f;
            if (probe.WallSlam)    score += 4.8f;
            if (probe.SpikeHit)    score += 3.6f;
            // Lift-before-slam deals strong guaranteed crush + follow-up on flat ground and near internal fissures!
            if (isFloorSlam)       score += 3.8f;

            if (grid != null && grid.OnVoidStage && !isFloorSlam)
            {
                float rimInDir = d.X < 0f ? grid.SelfOuterRimLeft : grid.SelfOuterRimRight;
                if (float.IsFinite(rimInDir) && rimInDir < 12f * Tile)
                    score += Math.Clamp(3.6f - rimInDir / (4f * Tile), 0f, 3.6f);
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestDir   = d;
            }
        }

        return bestDir;
    }
}
