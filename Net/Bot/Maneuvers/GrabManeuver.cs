using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Entity grab and throw: Shift+LMB with the cursor ON the target's body, hold while the
// victim is carried, then swipe the cursor and release so the swipe velocity becomes the
// throw (GrabAction.Exit hands the victim to a GrabThrowEntity at the cursor's EMA
// velocity). Phases:
//
//   Face   — the latch box sits along the cursor aim, hemisphere-clamped to the facing
//            side (it never reaches behind), so turn to the target first.
//   Press  — Shift+LMB edge, cursor on the target (so the press is never read as a block
//            grab). After the edge the cursor steers to the aim whose latch box best covers
//            the target (AimFor) — usually the target itself; a high/low corner target is
//            caught by aiming flatter. If the windup passes with nobody caught it was a
//            whiff — release and end.
//   Carry  — park the cursor on the throw side so the victim is dragged there.
//   Swipe  — cursor races outward along the throw direction, then LMB comes up mid-swipe.
//
// Throw direction: the nearest wall within WallSearch px of the target (slam into it),
// else straight down if there is floor under the target (crush into it), else away from us.
public sealed class GrabManeuver : BotManeuver
{
    public override bool IsAttack => true;   // AttackPacing (Net/Bot/AttackPacing.cs)
    // Coarse centre-to-centre gate (the straight-ahead latch reach). The real test is
    // AimFor: some aim in the facing hemisphere must put GrabAction.LatchRegion on the
    // target's hurtbox with LatchSlack to spare.
    public float Reach          = 36f;
    public float VerticalReach  = 24f;
    private const float LatchSlack = 1f;
    // A player hurtbox is its Body.Bounds (PlayerCharacter.PublishHurtboxes): the body
    // polygon's box about its position — narrower than Radius and off-centre vertically.
    private static readonly BoundingBox TargetBox =
        PlayerCharacter.CreateBodyPolygon().GetBoundingBox(Vector2.Zero);
    public float WallSearch     = 140f;
    public int   CooldownFrames = 90;

    private const int   FaceFrames   = 4;     // give up turning after this many frames
    private const int   WindupFrames = 22;    // GrabAction startup is 20; slack to latch
    private const int   CarryFrames  = 8;
    private const int   SwipeFrames  = 5;
    private const float SwipeStep    = 14f;   // px per frame ~ 840 px/s, over the 800 px/s throw cap

    private enum Phase { Face, Press, Carry, Swipe }

    private Phase   _phase;
    private int     _t;
    private Vector2 _dir;        // throw direction (unit)
    private Vector2 _swipeFrom;

    public override int Cooldown => CooldownFrames;

    public override float Score(BotView v)
    {
        if (v.Self.Combat.GrabbedActive || v.Self.Combat.BlocksAttack) return 0f;
        if (v.TargetGrabbed) return 0f;
        if (MathF.Abs(v.Dx) > Reach || MathF.Abs(v.Dy) > VerticalReach) return 0f;
        if (AimFor(v.Me, v.TargetPos, v.Toward) == null) return 0f;   // no aim latches it
        // Slightly above a slash: a grab beats a guard, and a thrown body takes crush damage.
        return 1.1f;
    }

    public override void Begin(BotView v) { _phase = Phase.Face; _t = 0; }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _t++;
        if (_phase == Phase.Face)
        {
            if (v.Facing != v.Toward && _t <= FaceFrames)
            {
                BotInput.Move(ref input, v.Toward);
                return true;
            }
            _phase = Phase.Press; _t = 1;
        }

        switch (_phase)
        {
            case Phase.Press:
                // Cursor is already on the target (brain default). Hold Shift+LMB; the
                // first frame of this is the press edge.
                input.Shift = true; input.LeftClick = true;
                // Past the edge, aim the latch box onto the target.
                if (_t > 1 && AimFor(v.Me, v.TargetPos, v.Facing) is { } aim)
                    input.MouseWorldPosition = v.Me + aim * MathF.Max(v.Dist, 1f);
                if (Latched(v))   // my own grab latched (own state, no delay)
                {
                    _dir = ChooseThrow(v);
                    _phase = Phase.Carry; _t = 0;
                    return true;
                }
                return _t <= WindupFrames + 4;   // whiff: buttons up on the frame we give up

            case Phase.Carry:
                input.Shift = true; input.LeftClick = true;
                // Parked on the throw side; the carry tracks the cursor out to hold reach.
                input.MouseWorldPosition = v.Me + _dir * 30f;
                if (_t >= CarryFrames) { _phase = Phase.Swipe; _t = 0; _swipeFrom = input.MouseWorldPosition; }
                // The victim broke free mid-carry: nothing left to throw.
                return Latched(v);

            default: // Swipe
                input.MouseWorldPosition = _swipeFrom + _dir * (SwipeStep * _t);
                if (_t >= SwipeFrames) return false;       // release on this frame (buttons up)
                input.Shift = true; input.LeftClick = true;
                return true;
        }
    }

    // My GrabAction has a victim — read off my own action vars, so it's free (no perception
    // delay); the victim's GrabbedActive would be reading the opponent's live state.
    private static bool Latched(BotView v)
        => v.Self.CurrentActionName == nameof(GrabAction) && !v.Self.CurrentActionVars.GrabVictim.IsNone;

    // The cursor direction whose latch box covers the target's hurtbox with the most room,
    // or null if none clears LatchSlack. Aiming straight at the target is preferred
    // whenever it latches; otherwise 13 directions across the facing hemisphere are tried.
    // Exact against GrabAction.LatchRegion, so the bot's notion of reach is the action's.
    internal static Vector2? AimFor(Vector2 me, Vector2 target, int facing)
    {
        if (facing == 0) facing = 1;
        var toTarget = target - me;
        if (toTarget.LengthSquared() > 1e-4f && Margin(me, target, me + toTarget, facing) >= LatchSlack)
            return GrabAction.LatchDir(me, target, facing);
        Vector2? best = null; float bestM = LatchSlack;
        for (int i = 0; i <= 12; i++)
        {
            float a = -MathF.PI / 2f + MathF.PI * i / 12f;
            var dir = new Vector2(facing * MathF.Cos(a), MathF.Sin(a));
            float m = Margin(me, target, me + dir, facing);
            if (m >= bestM) { bestM = m; best = GrabAction.LatchDir(me, me + dir, facing); }
        }
        return best;
    }

    // Overlap room (px) between the latch box for this aim and the target's hurtbox:
    // > 0 ⇒ they overlap.
    private static float Margin(Vector2 me, Vector2 target, Vector2 cursor, int facing)
    {
        var r = GrabAction.LatchRegion(me, cursor, facing);
        float mx = MathF.Min(r.Right - (target.X + TargetBox.Left), (target.X + TargetBox.Right) - r.Left);
        float my = MathF.Min(r.Bottom - (target.Y + TargetBox.Top), (target.Y + TargetBox.Bottom) - r.Top);
        return MathF.Min(mx, my);
    }

    // Wall slam if one is close, else floor slam, else just shove it away from us.
    private Vector2 ChooseThrow(BotView v)
    {
        var p = v.TargetPos;
        float best = WallSearch + 1f; int side = 0;
        for (int s = -1; s <= 1; s += 2)
        {
            var hit = v.FirstSolidAlong(p, p + new Vector2(s * WallSearch, 0f));
            if (hit.HasValue)
            {
                float d = MathF.Abs(hit.Value.X - p.X);
                if (d < best) { best = d; side = s; }
            }
        }
        if (side != 0) return Vector2.Normalize(new Vector2(side, -0.15f));
        if (v.FirstSolidAlong(p, p + new Vector2(0f, 3 * Chunk.TileSize)).HasValue) return new Vector2(0f, 1f);
        return Vector2.Normalize(new Vector2(v.Toward, -0.15f));
    }
}
