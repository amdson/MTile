using System;
using System.Numerics;
using Microsoft.Xna.Framework;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace MTile;

// The heal (2026-12-22, replaced the regen; Plans/PVP_IDEAS.md). Hurt, crouched on the Down key
// and still: the ground around the player is claimed, nearest block first, and when the claimed
// blocks add up to a full heal they are all torn out at once and the player gets AbsorbHeal HP.
// Until then no block is touched, so ending it early costs only the time.
//
// How much of the heal a block is worth comes from its PeelWeight, the same number the clod grab
// uses: 15 dirt or 6 stone to a gulp. Light material and the player's own fresh blocks are worth
// less each but go in faster overall, so they make a quicker gulp that needs a bigger pile.
// Numbers: MovementConfig.Absorb*.
//
// THE SHIELD MAY BE UP (user, 2026-12-22). The heal is a state of the player (AbsorbState on
// PlayerAbilityState), not of an action: it runs under AbsorbAction, which is only the pose, and
// just the same under GuardAction. Any HP lost starts it over, and that one rule makes the shield
// play: a perfect parry costs no HP, so the heal carries on through it; a held block costs chip,
// so it does not. The hitstop of a parry pauses it like everything else.
//
// One gulp per Down press (Spent). If the blocks in reach run out first, the wind-up still runs
// its course and the gulp pays for the part it got. With nothing in reach nothing happens.
//
// What it looks like is Drawing/AbsorbRenderer.cs, which reads the state here.
public struct AbsorbState
{
    public bool    On;            // winding up, or the gulp's tail
    public bool    Spent;         // this Down press has paid out; cleared when Down comes up
    public int     StartFrame;
    public Vector2 Origin;        // body centre when it began
    public ulong   Lo, Hi;        // claimed blocks, one bit per cell of an 11x11 square about Origin
    public float   Fill;          // what they are worth, 0..1 of a full heal
    public float   Progress;      // how close the gulp is, 0..1 (runs ahead of Fill once the blocks run out)
    public float   Time, Work;    // seconds since the start; seconds banked on Next
    public int     Next;          // the block being claimed (cell index, -1 = none)...
    public float   NextFrac;      // ...and how much of it is done, 0..1
    public bool    Gulped;        // paid; the rest is the pose's tail
    public float   GulpTime;
}

public class AbsorbAction : ActionState
{
    // Under every other action, and transparent to entrants: any attack, guard, grab or build
    // comes straight out of it.
    public override int  ActivePriority  => 5;
    public override int  PassivePriority => 5;
    public override bool NeutralForEntry => true;

    // The heal's colour: also the pending part of the health bar, so the two read as one thing.
    public static readonly Color Glow = new(224, 198, 68);

    private const float GulpSeconds = 0.28f;   // the pose's tail; holds nothing up
    private const float Full        = 0.999f;  // fifteen fifteenths

    // Cells are indexed in a Span x Span square about the origin's cell (AbsorbState.Lo / Hi).
    private const int   Half     = 5;
    private const int   Span     = 2 * Half + 1;
    private const float MaxReach = (Half + 0.5f) * Chunk.TileSize - 0.5f;

    // ── The pose ────────────────────────────────────────────────────────────────
    public override float AnimationProgress(in ActionVars vars) => vars.AbsorbPose;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
        => !ab.Absorb.Spent && Can(ctx) && EntryOk(ctx);

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => ab.Absorb.Gulped || (!ab.Absorb.Spent && Can(ctx));

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.AbsorbPose = 0.7f * ab.Absorb.Progress;

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.AbsorbPose = ab.Absorb.Gulped ? MathHelper.Lerp(0.7f, 1f, MathHelper.Clamp(ab.Absorb.GulpTime / GulpSeconds, 0f, 1f))
                                              : 0.7f * ab.Absorb.Progress;

    // ── The heal ────────────────────────────────────────────────────────────────
    // The Down KEY, not just the crouched state: a low ceiling or a seed can crouch the player too.
    // Shift is the shield, so it is the one other button allowed.
    private static bool Can(EnvironmentContext ctx)
    {
        var i = ctx.Input;
        if (!ctx.Hurt || ctx.Chunks == null || ctx.CurrentMovement is not CrouchedState) return false;
        if (!i.Down || i.Left || i.Right || i.Up || i.Space || i.LeftClick || i.RightClick) return false;
        var c = ctx.Combat;
        return c == null || !(c.HitstunActive || c.StunActive || c.GrabbedActive);
    }

    // Once a frame from PlayerCharacter.Update, after the current action ran; skipped in hitstop.
    // Asks for HP through ctx.Heal.
    public static void Tick(EnvironmentContext ctx, PlayerAbilityState ab, ActionState current)
    {
        ref var s = ref ab.Absorb;
        if (s.Gulped)
        {
            s.GulpTime += ctx.Dt;
            if (s.GulpTime >= GulpSeconds) s = new AbsorbState { Spent = s.Spent };
            return;
        }
        bool run = !s.Spent && current is AbsorbAction or GuardAction && Can(ctx);
        if (s.On && (!run || ctx.LastDamageFrame >= s.StartFrame)) s = new AbsorbState { Spent = s.Spent };
        if (!run) return;
        if (!s.On) s = new AbsorbState { On = true, StartFrame = ctx.CurrentFrame, Origin = ctx.Body.Position, Next = -1 };
        WindUp(ctx, ref s);
    }

    private static void WindUp(EnvironmentContext ctx, ref AbsorbState s)
    {
        s.Time += ctx.Dt;

        // Re-read the ground every frame: a claimed block someone digs out is lost.
        var   cfg   = MovementConfig.Current;
        float reach = MathF.Min(cfg.AbsorbReach, MaxReach);
        s.Fill = 0f;
        for (int i = 0; i < Span * Span; i++)
        {
            if (!IsTaken(in s, i)) continue;
            if (Food(ctx.Chunks, ctx.Faction, in s, i, reach, out _, out float share, out _)) s.Fill += share;
            else SetTaken(ref s, i, false);
        }

        s.Next     = -1;
        s.Progress = MathF.Min(1f, s.Fill);
        if (s.Time < cfg.AbsorbDelay) return;

        s.Work += ctx.Dt;
        while (s.Fill < Full)
        {
            int next = Nearest(ctx, in s, reach, out float share, out float seconds);
            if (next < 0) break;
            // The last block only has to cover what is missing, so a stone gulp is not late.
            if (share > 1f - s.Fill) { seconds *= (1f - s.Fill) / share; share = 1f - s.Fill; }
            s.Next     = next;
            s.NextFrac = seconds > 0f ? MathHelper.Clamp(s.Work / seconds, 0f, 1f) : 1f;
            s.Progress = MathF.Min(1f, s.Fill + share * s.NextFrac);
            if (s.Work < seconds) return;
            s.Work -= seconds;
            SetTaken(ref s, next, true);
            s.Fill += share;
        }
        s.Next = -1;
        if (s.Fill <= 0f) { s.Work = 0f; return; }   // nothing in reach at all

        // Out of blocks: the missing part takes as long as dirt would have.
        float missing = 0f;
        if (s.Fill < Full) missing = s.Work / MathF.Max(ctx.Dt, cfg.AbsorbSeconds - cfg.AbsorbDelay);
        s.Progress = MathF.Min(1f, s.Fill + missing);
        if (s.Progress >= Full) Gulp(ctx, ref s);
    }

    private static void Gulp(EnvironmentContext ctx, ref AbsorbState s)
    {
        for (int i = 0; i < Span * Span; i++)
        {
            if (!IsTaken(in s, i)) continue;
            var (gtx, gty) = Cell(in s, i);
            ctx.Chunks.BreakCell(gtx, gty, ctx.Body.Position - BlockEruptionHelpers.CellCenter(gtx, gty), 0.5f);
        }
        s.Fill     = MathF.Min(1f, s.Fill);
        s.Progress = 1f;
        s.Gulped   = true;
        s.Spent    = true;
        ctx.Heal  += MovementConfig.Current.AbsorbHeal * s.Fill;
    }

    // Is this cell food, how far away, what part of a heal is it worth, and how long does it take?
    private static bool Food(ChunkMap chunks, Faction faction, in AbsorbState s, int i, float reach,
                             out float dist, out float share, out float seconds)
    {
        var (gtx, gty) = Cell(in s, i);
        share = seconds = 0f;
        dist = (BlockEruptionHelpers.CellCenter(gtx, gty) - s.Origin).Length();
        if (dist > reach || chunks.GetCellState(gtx, gty) != TileState.Solid) return false;
        var type = chunks.GetCellType(gtx, gty);
        if (!TileTypes.IsGrabbable(type)) return false;

        var   cfg  = MovementConfig.Current;
        float dirt = MathF.Max(0.01f, cfg.PeelWeightDirt);
        float w    = MathF.Min(cfg.PeelWeight(type), cfg.PeelWeightStone) / dirt;
        float own  = chunks.Ownership.StrengthFor(gtx, gty, BlockOwnership.OwnerFor(faction), chunks.TerrainFrame);
        share   = w * MathHelper.Lerp(1f, cfg.AbsorbOwnShare, own) / MathF.Max(1f, cfg.AbsorbDirtBlocks);
        seconds = share * MathF.Max(0f, cfg.AbsorbSeconds - cfg.AbsorbDelay)
                * MathHelper.Clamp(w, cfg.AbsorbLightTime, 1f)
                * MathHelper.Lerp(1f, cfg.AbsorbOwnTime, own);
        return true;
    }

    // How much of a full heal the blocks in reach of a body at `at` come to, 0..1 (bots).
    public static float Worth(ChunkMap chunks, Faction faction, Vector2 at)
    {
        var   s     = new AbsorbState { Origin = at };
        float reach = MathF.Min(MovementConfig.Current.AbsorbReach, MaxReach), sum = 0f;
        for (int i = 0; i < Span * Span && sum < 1f; i++)
            if (Food(chunks, faction, in s, i, reach, out _, out float share, out _)) sum += share;
        return MathF.Min(1f, sum);
    }

    private static int Nearest(EnvironmentContext ctx, in AbsorbState s, float reach,
                               out float share, out float seconds)
    {
        int   best = -1;
        float dist = float.MaxValue; share = seconds = 0f;
        for (int i = 0; i < Span * Span; i++)
        {
            if (IsTaken(in s, i) || !Food(ctx.Chunks, ctx.Faction, in s, i, reach, out float d, out float w, out float t)) continue;
            if (d >= dist) continue;
            best = i; dist = d; share = w; seconds = t;
        }
        return best;
    }

    public static (int gtx, int gty) Cell(in AbsorbState s, int i)
        => ((int)MathF.Floor(s.Origin.X / Chunk.TileSize) + i % Span - Half,
            (int)MathF.Floor(s.Origin.Y / Chunk.TileSize) + i / Span - Half);

    public static bool IsTaken(in AbsorbState s, int i)
        => ((i < 64 ? s.Lo >> i : s.Hi >> (i - 64)) & 1UL) != 0;

    private static void SetTaken(ref AbsorbState s, int i, bool on)
    {
        ref ulong word = ref (i < 64 ? ref s.Lo : ref s.Hi);
        ulong bit = 1UL << (i & 63);
        word = on ? word | bit : word & ~bit;
    }

    public static int TakenCount(in AbsorbState s)
        => BitOperations.PopCount(s.Lo) + BitOperations.PopCount(s.Hi);

    public const int CellCount = Span * Span;
}
