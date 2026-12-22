using System;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Fast, surgical 5-6 frame terrain clod extractor & ballistic sling:
//   * On Stone: grabs a clean 2-block surface seam in 1 frame (leaving lower footing intact!)
//   * On Dirt: paints inner 2x2 + outer surface pair for a heavy 6-block clod in 2 frames
//   * Computes the exact mass-dependent ballistic launch slope via LobbedAreaProjectile
//   * Checks InputScheduler.CanStartGrabChord before starting so Shift is never emitted naked
public sealed class SurgicalClodExecutor : IExecutor
{
    public string Name => "ClodThrow";
    public bool IsAttack => true;
    public bool CompletedSuccessfully { get; private set; }

    public int Thrown { get; private set; }

    private const int Tile = Chunk.TileSize;

    private Vector2 _pendingSeam, _pendingPull;
    private bool    _pendingSoft, _hasPending;

    private Vector2 _seam;
    private Vector2 _pull;
    private int     _age;
    private bool    _soft;
    private bool    _pulled;
    private bool    _active;
    private bool    _startedAction;

    // Probes whether a clean surface clod shot with unobstructed ballistic arc is available right now.
    // Writes ONLY to _pending* fields (never mutating active execution state if CollectProposals runs mid-throw!).
    public bool TryPlan(BotContext ctx, out bool isHeavyDirt, out float shotDist)
    {
        isHeavyDirt = false;
        shotDist    = 0f;
        _hasPending = false;

        var v = ctx.View;
        var s = ctx.Sense;
        if (!v.Grounded) return false;
        var c = v.Self.Combat;
        if (c.BlocksAttack || c.HitstopActive || c.HitstunActive || c.StunActive || c.GrabbedActive) return false;
        if (c.GuardCharged || !ApexSense.CanBlockGrab(v)) return false;
        if (!ApexSense.CanAttack(v, early: 0) && v.Self.CurrentActionName != nameof(GuardAction)) return false;
        if (!ctx.Scheduler.CanStartGrabChord(v.Frame)) return false;

        int d = v.Toward;
        var me = BotView.Cell(v.Me);
        float adx = MathF.Abs(v.Dx);
        if (adx < 56f || adx > 305f || MathF.Abs(v.Dy) > 100f) return false;

        // Try forward surface tiles first (k = 5..2) so we peel ahead without cratering underfoot.
        if (SearchSide(v, s, me, d, out isHeavyDirt, out shotDist))
            return true;

        // Fallback: if standing near a lip or bare stone ahead, try 2..4 tiles behind us on safe footing.
        var grid = ctx.Get<LocalGridData>();
        float backRim = grid != null ? grid.SelfOuterBackRim : s.MyBack;
        if (backRim > 5.5f * Tile && SearchSide(v, s, me, -d, out isHeavyDirt, out shotDist))
            return true;

        return false;
    }

    private bool SearchSide(BotView v, ApexSense s, Point me, int digDir, out bool isHeavyDirt, out float shotDist)
    {
        isHeavyDirt = false;
        shotDist    = 0f;
        int aimDir  = v.Toward;

        for (int k = 5; k >= 2; --k)
        {
            int x = me.X + k * digDir;
            int y = BarrierPlanner.GroundRow(v, x, me.Y - 2, 6);
            if (y < 0 || !v.Solid(x - digDir, y) || v.Solid(x - digDir, y - 1)) continue;

            var matA = v.Sim.Chunks.GetCellType(x, y);
            var matB = v.Sim.Chunks.GetCellType(x - digDir, y);
            if (!TileTypes.IsGrabbable(matA) || !TileTypes.IsGrabbable(matB)) continue;
            if (SpikeGuard.Hostile(v, x, y) || SpikeGuard.Hostile(v, x - digDir, y)) continue;

            Vector2 end = BotView.CellCenter(new Point(x, y));
            if (Vector2.Distance(end, v.Me) > PullPointEntity.GrabReach - 1f) continue;

            var seam = end - new Vector2(digDir * Tile * 0.5f, Tile * 0.5f - 1f);
            bool soft = matA == TileType.Dirt
                && k >= 4
                && v.Solid(x - 3 * digDir, y)
                && v.Sim.Chunks.GetCellType(x - 2 * digDir, y + 1) == TileType.Dirt;

            var origin = seam + new Vector2(soft ? -Tile * digDir : 0f, soft ? 8f : 4.5f);
            float mass = LobbedAreaProjectile.ComputeClodMass(soft ? 6 : 2, matA, MovementConfig.Current);
            float speed = LobbedAreaProjectile.MaxSpeedForMass(mass, MovementConfig.Current);

            var delta = v.TargetPos - origin;
            float lead = 0.13f + MathF.Abs(delta.X) / MathF.Max(1f, speed);
            delta.X += Math.Clamp(s.TargetVelSmooth.X, -65f, 65f) * lead;
            if (!s.TargetGrounded)
                delta.Y += Math.Clamp(s.TargetVelSmooth.Y * lead * 0.5f, -30f, 30f);

            float g = Simulation.WorldGravityY * MovementConfig.Current.GrabClodGravityScale;
            float run = MathF.Max(12f, MathF.Abs(delta.X));
            float s2 = speed * speed;
            float disc = s2 * s2 - g * (g * run * run - 2f * delta.Y * s2);
            if (disc < 0f) continue;

            float slope = MathF.Max(0.30f, g > 0f ? (s2 - MathF.Sqrt(disc)) / (g * run) : -delta.Y / run);
            int launchDir = MathF.Sign(delta.X);
            if (launchDir == 0) launchDir = aimDir;
            var dir = Vector2.Normalize(new Vector2(launchDir, -slope));

            if (v.Solid(origin + dir * 36f) || v.Solid(origin + dir * 64f)) continue;

            _pendingSeam = seam;
            _pendingSoft = soft;
            _pendingPull = origin + dir * 65f;
            _hasPending  = true;
            isHeavyDirt  = soft;
            shotDist     = delta.Length();
            return true;
        }
        return false;
    }

    public void Begin(BotContext ctx)
    {
        _seam          = _pendingSeam;
        _pull          = _pendingPull;
        _soft          = _pendingSoft;
        _active        = _hasPending;
        _age           = 0;
        _pulled        = false;
        _startedAction = false;
        CompletedSuccessfully = false;
    }

    public bool Step(BotContext ctx, ref PlayerInput input)
    {
        var v = ctx.View;
        var c = v.Self.Combat;
        if (!_active || c.HitstunActive || c.StunActive || c.GrabbedActive)
            return false;

        if (_age == 0)
        {
            if (!ctx.Scheduler.CanStartGrabChord(v.Frame))
                return false;
            input.Shift     = true;
            input.LeftClick = true;
            int digDir = MathF.Sign(_seam.X - v.Me.X);
            if (digDir == 0) digDir = v.Toward;
            input.MouseWorldPosition = _soft
                ? _seam + new Vector2(-2 * Tile * digDir, Tile - 1f)
                : _seam;
            _age = 1;
            return true;
        }

        bool inPeel = v.Self.CurrentActionName == nameof(BlockGrabAction);
        if (inPeel) _startedAction = true;

        // If BlockGrabAction failed to start by frame 2 or ended early, finish cleanly.
        if ((_age >= 2 && !_startedAction) || (_startedAction && !inPeel))
        {
            CompletedSuccessfully = _pulled;
            if (_pulled) Thrown++;
            return false;
        }

        int stepIdx = _age;
        _age++;

        if (stepIdx >= 6)
        {
            input.LeftClick = false;
            input.Shift     = false;
            CompletedSuccessfully = _pulled;
            if (_pulled) Thrown++;
            return false;
        }

        input.LeftClick = true;
        input.Shift     = true;
        input.MouseWorldPosition = (_soft && stepIdx == 1) ? _seam : _pull;
        if (stepIdx >= (_soft ? 2 : 1))
            _pulled = true;
        return true;
    }

    public void Abort(BotContext ctx, ref PlayerInput input)
    {
        input.LeftClick = false;
        input.Shift     = false;
        CompletedSuccessfully = false;
    }
}
