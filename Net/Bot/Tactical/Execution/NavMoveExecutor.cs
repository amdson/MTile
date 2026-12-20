using System;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

public enum MoveStyle : byte
{
    Walk = 0,
    JumpOver = 1,
    DoubleJumpCross = 2,
    AirDashEscape = 3,
}

// Reusable soft locomotion driver toward a MoveTarget with:
//   * horizontal deadzone (5 px)
//   * internal fissure hops via VoidGuard.HasJumpableGap
//   * outer void rim stand-back (prevents pushing into VoidGuard and falsely triggering stuck-hops)
//   * stuck-jump recovery, elevated-target jump, and air steering
//   * optional MoveStyle (Walk, JumpOver, DoubleJumpCross, AirDashEscape)
public sealed class NavMoveExecutor
{
    public float DeadzonePx     = 5f;
    public float RimStandPx     = 2.5f * Chunk.TileSize;
    public int   StuckThreshold = 10;
    public int   JumpHoldFrames = 13;

    private int  _jumpFrames;
    private int  _jumpRelease;
    private int  _stuck;
    private bool _doubleJumpArmed;
    private bool _airDashDone;

    public void Reset()
    {
        _jumpFrames      = 0;
        _jumpRelease     = 0;
        _stuck           = 0;
        _doubleJumpArmed = false;
        _airDashDone     = false;
    }

    public void Suspend()
    {
        _jumpFrames      = 0;
        _stuck           = 0;
        _doubleJumpArmed = false;
        _airDashDone     = false;
    }

    public void Step(BotContext ctx, Vector2 target, bool allowJump, ref PlayerInput input)
        => Step(ctx, target, allowJump, MoveStyle.Walk, ref input);

    public void Step(BotContext ctx, Vector2 target, bool allowJump, MoveStyle style, ref PlayerInput input)
    {
        var v = ctx.View;
        var s = ctx.Sense;

        float dx = target.X - v.Me.X;
        float dy = target.Y - v.Me.Y;
        int dir  = MathF.Abs(dx) > DeadzonePx ? Math.Sign(dx) : 0;

        // Avoid stepping into an imminent siege blast/lance or pulsing TNT during plain walks.
        if (dir != 0 && style == MoveStyle.Walk)
        {
            var probe = v.Me + new Vector2(dir * 16f, 0f);
            bool nextDanger = ApexSiegeDodge.IsImminentDanger(v, probe)
                           || ApexSense.IsImminentTntDanger(v, probe);
            bool curDanger  = ApexSiegeDodge.IsImminentDanger(v, v.Me)
                           || ApexSense.IsImminentTntDanger(v, v.Me);
            if (nextDanger && !curDanger)
                dir = 0;
        }

        // At an outer void rim, stand back instead of pushing into VoidGuard (which would read as
        // "stuck" and loop hops). Across a jumpable internal fissure, leap decisively across!
        // Measure immediate RimDistance directly via VoidGuard (not outer-bridged Sense.Rim*) so
        // internal fissures on fractured_island trigger crisp leaps right at the crack lip.
        bool fissureHop = false;
        if (dir != 0 && s.OnVoidStage)
        {
            var b = v.Self.Body.Bounds;
            float lead = dir > 0 ? b.Right : b.Left;
            float rimAhead = ctx.Void != null
                ? ctx.Void.RimDistance(v, lead, b.Bottom, dir, 12)
                : (dir > 0 ? s.RimRight : s.RimLeft);
            if (rimAhead < 3.6f * Chunk.TileSize)
            {
                int gapTiles = 0;
                bool canHopGap = ctx.Void != null
                    && ctx.Void.HasJumpableGap(v, lead, b.Bottom, dir, out gapTiles, out _, out _);
                if (canHopGap && allowJump)
                {
                    // Trigger Space as soon as we enter VoidGuard's running lookahead window (<= 3.0 tiles
                    // from leading edge) so VoidGuard sees jumpingFissure==true on the same frame and
                    // engages _crossingDir to carry us cleanly across fractured_island's 4-tile fissures!
                    fissureHop = rimAhead <= 3.0f * Chunk.TileSize;
                    if (fissureHop && v.Grounded && _jumpFrames == 0 && _jumpRelease == 0)
                    {
                        input.Space = true;
                        _jumpFrames = Math.Max(JumpHoldFrames, 15 + gapTiles);
                        _stuck = 0;
                    }
                }
                else if (style == MoveStyle.Walk)
                {
                    // Allow stepping up to 1.4 tiles of the outer rim when edge-guarding / lip-poking
                    // (VoidGuard still hard-stops at the actual last floor column).
                    float standBack = (s.TargetOffStage || v.Dy > 16f || MathF.Abs(dx) > 120f)
                        ? 1.4f * Chunk.TileSize
                        : RimStandPx;
                    if (rimAhead < standBack) dir = 0;
                }
            }
        }

        if (dir != 0)
            BotInput.Move(ref input, dir);

        if (v.Grounded && style == MoveStyle.Walk)
        {
            _doubleJumpArmed = false;
            _airDashDone     = false;
        }

        // Style-specific movement bursts (JumpOver / DoubleJumpCross / AirDashEscape).
        if (style != MoveStyle.Walk)
        {
            StepStyled(v, target, dir, allowJump, style, ref input);
            if (!v.Grounded && dir != 0)
                BotInput.Move(ref input, dir);
            return;
        }

        if (dir != 0 && v.Grounded && MathF.Abs(v.MyVel.X) < 8f) _stuck++;
        else _stuck = 0;

        if (_jumpFrames > 0)
        {
            input.Space = true;
            _jumpFrames--;
            if (_jumpFrames == 0) _jumpRelease = 4;
        }
        else if (_jumpRelease > 0)
        {
            _jumpRelease--;
        }
        else if (allowJump && v.Grounded)
        {
            bool elevated = dir != 0 && dy < -2.2f * Chunk.TileSize && MathF.Abs(dx) < 6f * Chunk.TileSize
                         && (dy > -3.2f * Chunk.TileSize || _stuck >= 4);
            if (fissureHop || _stuck >= StuckThreshold || elevated)
            {
                input.Space = true;
                _jumpFrames = JumpHoldFrames;
                _stuck      = 0;
            }
        }

        if (!v.Grounded && dir != 0)
            BotInput.Move(ref input, dir);
    }

    private void StepStyled(BotView v, Vector2 target, int dir, bool allowJump, MoveStyle style, ref PlayerInput input)
    {
        if (_jumpFrames > 0)
        {
            input.Space = true;
            _jumpFrames--;
            if (_jumpFrames == 0) _jumpRelease = 3;
            return;
        }
        if (_jumpRelease > 0)
        {
            _jumpRelease--;
            return;
        }

        int moveDir = dir != 0 ? dir : -v.Toward;

        switch (style)
        {
            case MoveStyle.JumpOver:
                if (allowJump && v.Grounded)
                {
                    input.Space = true;
                    _jumpFrames = 14;
                }
                break;

            case MoveStyle.DoubleJumpCross:
                if (v.Grounded && allowJump)
                {
                    input.Space      = true;
                    _jumpFrames      = 14;
                    _doubleJumpArmed = true;
                }
                else if (!v.Grounded && _doubleJumpArmed && !v.Self.Abilities.HasDoubleJumped
                         && !v.Previous.Space && (v.MyVel.Y > -35f || v.Me.Y > target.Y - 12f))
                {
                    input.Space      = true;
                    _jumpFrames      = 12;
                    _doubleJumpArmed = false;
                }
                break;

            case MoveStyle.AirDashEscape:
                if (v.Grounded)
                {
                    input.Space  = true;
                    _jumpFrames  = 7;
                    _airDashDone = false;
                }
                else if (!_airDashDone && !v.Self.Abilities.HasDashed && !v.Previous.Space)
                {
                    var aimDir = Vector2.Normalize(new Vector2(moveDir, -0.5f));
                    input.MouseWorldPosition = v.Me + aimDir * 100f;
                    input.Space  = true;
                    input.Shift  = true;
                    _airDashDone = true;
                }
                break;
        }
    }

    // Convenience IExecutor factory for proposers wanting a bounded Move-channel burst
    // (JumpOver, DoubleJumpCross, AirDashEscape) toward a fixed destination.
    public static IExecutor CreateStyleExecutor(Vector2 target, MoveStyle style, int maxFrames = 36, string name = null)
        => new StyledMoveExecutor(target, style, maxFrames, name);

    private sealed class StyledMoveExecutor : IExecutor
    {
        public string Name { get; }
        public bool IsAttack => false;
        public bool CompletedSuccessfully { get; private set; }

        private readonly Vector2 _target;
        private readonly MoveStyle _style;
        private readonly int _maxFrames;
        private readonly NavMoveExecutor _nav = new();
        private int _frames;
        private bool _leftGround;

        public StyledMoveExecutor(Vector2 target, MoveStyle style, int maxFrames, string name)
        {
            _target    = target;
            _style     = style;
            _maxFrames = Math.Max(8, maxFrames);
            Name       = name ?? $"Nav{style}";
        }

        public void Begin(BotContext ctx)
        {
            _frames     = 0;
            _leftGround = !ctx.View.Grounded;
            CompletedSuccessfully = false;
            _nav.Reset();
        }

        public bool Step(BotContext ctx, ref PlayerInput input)
        {
            var v = ctx.View;
            _frames++;
            if (!v.Grounded) _leftGround = true;

            if (MathF.Abs(_target.X - v.Me.X) <= 14f && (_leftGround && v.Grounded || _style == MoveStyle.Walk))
            {
                CompletedSuccessfully = true;
                return false;
            }
            if (_frames > _maxFrames || (_leftGround && v.Grounded && _frames > 10))
            {
                CompletedSuccessfully = MathF.Abs(_target.X - v.Me.X) <= 28f;
                return false;
            }

            _nav.Step(ctx, _target, allowJump: true, _style, ref input);
            return true;
        }

        public void Abort(BotContext ctx, ref PlayerInput input)
        {
            CompletedSuccessfully = false;
            _nav.Reset();
        }
    }
}
