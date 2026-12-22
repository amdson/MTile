using System;
using System.Numerics;
using Microsoft.Xna.Framework;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace MTile;

// The heal (2026-12-22, replaced the regen; Plans/PVP_IDEAS.md). Hurt, crouched on the Down key
// and doing nothing else: a ring spreads from the body through the ground, nearest block first.
// Each block it takes lights up and fills part of the ring. When the ring is full every lit
// block is torn out at once and the player gets AbsorbHeal HP. Until then no block is touched,
// so anything that ends the crouch early (moving, another button, any HP lost, a grab) costs
// only the time.
//
// How much of the ring a block fills comes from its PeelWeight, the same number the clod grab
// uses: 15 dirt or 6 stone to a gulp. Light material and the player's own fresh blocks fill
// less each but go in faster overall, so they make a quicker gulp that needs a bigger pile.
// Numbers: MovementConfig.Absorb*.
//
// One gulp per Down press (PlayerAbilityState.AbsorbSpent). If the blocks in reach run out
// before the ring is full, the wind-up still runs its course and the gulp pays for the part
// that was filled (user, 2026-12-22). With nothing at all in reach nothing happens.
//
// What it looks like is Drawing/AbsorbRenderer.cs, which reads the state here.
public class AbsorbAction : ActionState
{
    // Under every other action, and transparent to entrants: any attack, guard, grab or build
    // comes straight out of it.
    public override int  ActivePriority  => 5;
    public override int  PassivePriority => 5;
    public override bool NeutralForEntry => true;

    // The heal's colour: also the pending part of the health bar, so the two read as one thing.
    public static readonly Color Glow = new(238, 248, 172);

    private const float GulpSeconds = 0.28f;   // the blocks flying in; render only, holds nothing up
    private const float Full        = 0.999f;  // fifteen fifteenths

    // Cells are indexed in a Span x Span square about the origin's cell, so the taken set is
    // 121 bits in ActionVars (AbsorbLo / AbsorbHi).
    private const int   Half     = 5;
    private const int   Span     = 2 * Half + 1;
    private const float MaxReach = (Half + 0.5f) * Chunk.TileSize - 0.5f;

    public override float AnimationProgress(in ActionVars vars)
        => vars.AbsorbGulped ? MathHelper.Lerp(0.7f, 1f, MathHelper.Clamp(vars.AbsorbGulpTime / GulpSeconds, 0f, 1f))
                             : 0.7f * vars.AbsorbProgress;

    // The Down KEY, not just the crouched state: a low ceiling or a seed can crouch the player too.
    private static bool Held(EnvironmentContext ctx)
    {
        var i = ctx.Input;
        return i.Down && !i.Left && !i.Right && !i.Up && !i.Space && !i.Shift && !i.LeftClick && !i.RightClick
            && ctx.CurrentMovement is CrouchedState;
    }

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
        => ctx.Hurt && ctx.Chunks != null && !ab.AbsorbSpent && Held(ctx) && EntryOk(ctx);

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        if (vars.AbsorbGulped) return vars.AbsorbGulpTime < GulpSeconds;
        if (!ctx.Hurt || !Held(ctx) || ctx.LastDamageFrame >= vars.AbsorbStartFrame) return false;
        var c = ctx.Combat;
        return c == null || !(c.HitstunActive || c.StunActive || c.GrabbedActive);
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState      = 0f;
        vars.AbsorbStartFrame = ctx.CurrentFrame;
        vars.AbsorbOrigin     = ctx.Body.Position;
        vars.AbsorbLo = vars.AbsorbHi = 0;
        vars.AbsorbFill = vars.AbsorbWork = vars.AbsorbNextFrac = vars.AbsorbRing = vars.AbsorbGulpTime = 0f;
        vars.AbsorbNext    = -1;
        vars.AbsorbProgress = 0f;
        vars.AbsorbGulped   = false;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        if (vars.AbsorbGulped) { vars.AbsorbGulpTime += ctx.Dt; return; }

        // Re-read the ground every frame: a lit block someone digs out leaves the ring.
        var   cfg   = MovementConfig.Current;
        float reach = MathF.Min(cfg.AbsorbReach, MaxReach);
        vars.AbsorbFill = 0f;
        vars.AbsorbRing = 0f;
        for (int i = 0; i < Span * Span; i++)
        {
            bool taken = Taken(in vars, i);
            if (!Food(ctx, in vars, i, reach, out float dist, out float share, out _))
            {
                if (taken) SetTaken(ref vars, i, false);
                continue;
            }
            if (!taken) continue;
            vars.AbsorbFill += share;
            vars.AbsorbRing  = MathF.Max(vars.AbsorbRing, dist);
        }

        vars.AbsorbNext     = -1;
        vars.AbsorbProgress = MathF.Min(1f, vars.AbsorbFill);
        if (vars.TimeInState < cfg.AbsorbDelay) return;

        vars.AbsorbWork += ctx.Dt;
        while (vars.AbsorbFill < Full)
        {
            int next = Nearest(ctx, in vars, reach, out float dist, out float share, out float seconds);
            if (next < 0) break;
            vars.AbsorbNext     = next;
            vars.AbsorbNextFrac = seconds > 0f ? MathHelper.Clamp(vars.AbsorbWork / seconds, 0f, 1f) : 1f;
            vars.AbsorbProgress = MathF.Min(1f, vars.AbsorbFill + share * vars.AbsorbNextFrac);
            if (vars.AbsorbWork < seconds) return;
            vars.AbsorbWork -= seconds;
            SetTaken(ref vars, next, true);
            vars.AbsorbFill += share;
            vars.AbsorbRing  = MathF.Max(vars.AbsorbRing, dist);
        }
        vars.AbsorbNext = -1;
        if (vars.AbsorbFill <= 0f) { vars.AbsorbWork = 0f; return; }   // nothing in reach at all

        // Out of blocks: the missing part takes as long as dirt would have.
        float missing = 0f;
        if (vars.AbsorbFill < Full) missing = vars.AbsorbWork / MathF.Max(ctx.Dt, cfg.AbsorbSeconds - cfg.AbsorbDelay);
        vars.AbsorbProgress = MathF.Min(1f, vars.AbsorbFill + missing);
        if (vars.AbsorbProgress >= Full) Gulp(ctx, ab, ref vars);
    }

    private static void Gulp(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        for (int i = 0; i < Span * Span; i++)
        {
            if (!Taken(in vars, i)) continue;
            var (gtx, gty) = CellOf(in vars, i);
            ctx.Chunks.BreakCell(gtx, gty, ctx.Body.Position - BlockEruptionHelpers.CellCenter(gtx, gty), 0.5f);
        }
        vars.AbsorbFill     = MathF.Min(1f, vars.AbsorbFill);
        vars.AbsorbProgress = 1f;
        vars.AbsorbGulped   = true;
        ctx.Heal           += MovementConfig.Current.AbsorbHeal * vars.AbsorbFill;
        ab.AbsorbSpent      = true;
    }

    // Is this cell food, how far away, what part of the ring does it fill, and how long does it take?
    private static bool Food(EnvironmentContext ctx, in ActionVars vars, int i, float reach,
                             out float dist, out float share, out float seconds)
    {
        var (gtx, gty) = CellOf(in vars, i);
        share = seconds = 0f;
        dist = (BlockEruptionHelpers.CellCenter(gtx, gty) - vars.AbsorbOrigin).Length();
        if (dist > reach || ctx.Chunks.GetCellState(gtx, gty) != TileState.Solid) return false;
        var type = ctx.Chunks.GetCellType(gtx, gty);
        if (!TileTypes.IsGrabbable(type)) return false;

        var   cfg  = MovementConfig.Current;
        float dirt = MathF.Max(0.01f, cfg.PeelWeightDirt);
        float w    = MathF.Min(cfg.PeelWeight(type), cfg.PeelWeightStone) / dirt;
        float own  = ctx.Chunks.Ownership.StrengthFor(gtx, gty, BlockOwnership.OwnerFor(ctx.Faction), ctx.Chunks.TerrainFrame);
        share   = w * MathHelper.Lerp(1f, cfg.AbsorbOwnShare, own) / MathF.Max(1f, cfg.AbsorbDirtBlocks);
        seconds = share * MathF.Max(0f, cfg.AbsorbSeconds - cfg.AbsorbDelay)
                * MathHelper.Clamp(w, cfg.AbsorbLightTime, 1f)
                * MathHelper.Lerp(1f, cfg.AbsorbOwnTime, own);
        return true;
    }

    private static int Nearest(EnvironmentContext ctx, in ActionVars vars, float reach,
                               out float dist, out float share, out float seconds)
    {
        int best = -1;
        dist = float.MaxValue; share = seconds = 0f;
        for (int i = 0; i < Span * Span; i++)
        {
            if (Taken(in vars, i) || !Food(ctx, in vars, i, reach, out float d, out float s, out float t)) continue;
            if (d >= dist) continue;
            best = i; dist = d; share = s; seconds = t;
        }
        return best;
    }

    private static (int gtx, int gty) CellOf(in ActionVars vars, int i)
        => ((int)MathF.Floor(vars.AbsorbOrigin.X / Chunk.TileSize) + i % Span - Half,
            (int)MathF.Floor(vars.AbsorbOrigin.Y / Chunk.TileSize) + i / Span - Half);

    private static bool Taken(in ActionVars vars, int i)
        => ((i < 64 ? vars.AbsorbLo >> i : vars.AbsorbHi >> (i - 64)) & 1UL) != 0;

    private static void SetTaken(ref ActionVars vars, int i, bool on)
    {
        ref ulong word = ref (i < 64 ? ref vars.AbsorbLo : ref vars.AbsorbHi);
        ulong bit = 1UL << (i & 63);
        word = on ? word | bit : word & ~bit;
    }

    public static int TakenCount(in ActionVars vars)
        => BitOperations.PopCount(vars.AbsorbLo) + BitOperations.PopCount(vars.AbsorbHi);

    // ── For Drawing/AbsorbRenderer.cs ────────────────────────────────────────────
    public const int CellCount = Span * Span;
    public static bool IsTaken(in ActionVars vars, int i) => Taken(in vars, i);
    public static (int gtx, int gty) Cell(in ActionVars vars, int i) => CellOf(in vars, i);
    public static float GulpProgress(in ActionVars vars)
        => vars.AbsorbGulped ? MathHelper.Clamp(vars.AbsorbGulpTime / GulpSeconds, 0f, 1f) : 0f;
}
