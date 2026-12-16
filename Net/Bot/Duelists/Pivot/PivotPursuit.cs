using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// A running opponent is as fast as we are. Spend one grounded dash to cut
// the gap, then give control back for the next throw or defensive reaction.
internal sealed class PivotPursuit(ApexSense sense) : BotManeuver
{
    public bool Enabled = true;
    public int Dashes, Missed;
    private int _age;
    public override int Cooldown => 44;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!Enabled || !v.Grounded || v.Self.Combat.BlocksJump || v.Self.Abilities.HasDashed
            || v.Previous.Space || sense.TargetOffStage || sense.IncomingProj != null
            || sense.EnemyHasSpikesAhead || MathF.Abs(v.Dy) > 45f) return 0f;
        float gap = MathF.Abs(v.Dx);
        if (gap < 300f && (gap < 115f || sense.Closing(v) > -32f)) return 0f;
        if ((v.Toward > 0 ? sense.RimRight : sense.RimLeft) < 9 * Chunk.TileSize) return 0f;
        var end = v.Me + new Vector2(v.Toward * 55f, -12f);
        if (v.FirstSolidAlong(v.Me, end).HasValue || ApexSiegeDodge.IsImminentDanger(v, end)) return 0f;
        return 1.68f;
    }

    public override void Begin(BotView v) => _age = 0;
    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (v.Self.CurrentStateName == nameof(DashState)) { Dashes++; return false; }
        if (_age >= 5) { Missed++; return false; }
        BotInput.Move(ref input, v.Toward);
        input.MouseWorldPosition = v.Me + new Vector2(v.Toward * 90f, -24f);
        input.Shift = _age <= 1;
        input.Space = _age++ == 0;
        return true;
    }
}
