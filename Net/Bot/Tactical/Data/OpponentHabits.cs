using System;
using MTile.Net;

namespace MTile.Net.Tactical;

public enum HabitSituation : byte
{
    CloseNeutral    = 0,
    MidRange        = 1,
    WhenCornered    = 2,
    AfterWallPlaced = 3,
    OffStage        = 4,
    Count           = 5,
}

// Per-bot adaptive opponent habit model (strictly from 6f-delayed ApexSense stream, zero live target reads).
// Maintains exponentially-decayed response probabilities across the 4 OpponentReply archetypes per HabitSituation.
public sealed class OpponentHabitsData
{
    public const int SituationCount = (int)HabitSituation.Count;
    public const int ReplyCount     = (int)OpponentReply.Count;

    // Flat [SituationCount * ReplyCount] weights; never static-mutable.
    private readonly float[] _weights = new float[SituationCount * ReplyCount];
    private readonly float[] _priors  = new float[SituationCount * ReplyCount];

    public HabitSituation CurrentSituation = HabitSituation.MidRange;
    public int            LastWallPlacedFrame = -1000;
    public int            SamplesObserved;
    public int            LastUpdateFrame = -1;

    public OpponentHabitsData()
    {
        InitPriors();
        Reset();
    }

    private void InitPriors()
    {
        // Game-grounded starting priors (RushAttack, GuardParry, JumpCross, BackoffZone).
        SetRow(_priors, HabitSituation.CloseNeutral,    0.42f, 0.24f, 0.18f, 0.16f);
        SetRow(_priors, HabitSituation.MidRange,        0.30f, 0.14f, 0.24f, 0.32f);
        SetRow(_priors, HabitSituation.WhenCornered,    0.28f, 0.22f, 0.38f, 0.12f);
        SetRow(_priors, HabitSituation.AfterWallPlaced, 0.22f, 0.10f, 0.44f, 0.24f);
        SetRow(_priors, HabitSituation.OffStage,        0.15f, 0.05f, 0.65f, 0.15f);
    }

    public void Reset()
    {
        // Seed working weights at 2.5x prior mass so early observations adapt smoothly without noise spikes.
        for (int i = 0; i < _weights.Length; i++)
            _weights[i] = _priors[i] * 2.5f;
        CurrentSituation    = HabitSituation.MidRange;
        LastWallPlacedFrame = -1000;
        SamplesObserved     = 0;
        LastUpdateFrame     = -1;
    }

    public void NotifyWallPlaced(int frame)
    {
        LastWallPlacedFrame = frame;
    }

    public void GetReplyWeights(
        HabitSituation sit,
        out float wRush,
        out float wGuard,
        out float wJump,
        out float wBackoff)
    {
        int s = Math.Clamp((int)sit, 0, SituationCount - 1);
        int off = s * ReplyCount;
        float r = _weights[off + (int)OpponentReply.RushAttack];
        float g = _weights[off + (int)OpponentReply.GuardParry];
        float j = _weights[off + (int)OpponentReply.JumpCross];
        float b = _weights[off + (int)OpponentReply.BackoffZone];
        float sum = r + g + j + b;
        if (sum <= 1e-6f)
        {
            wRush = 0.25f; wGuard = 0.25f; wJump = 0.25f; wBackoff = 0.25f;
            return;
        }
        float inv = 1f / sum;
        wRush    = r * inv;
        wGuard   = g * inv;
        wJump    = j * inv;
        wBackoff = b * inv;
    }

    public float GetReplyWeight(HabitSituation sit, OpponentReply reply)
    {
        GetReplyWeights(sit, out float r, out float g, out float j, out float b);
        return reply switch
        {
            OpponentReply.RushAttack  => r,
            OpponentReply.GuardParry  => g,
            OpponentReply.JumpCross   => j,
            OpponentReply.BackoffZone => b,
            _                         => 0.25f,
        };
    }

    public HabitSituation ClassifySituation(BotContext ctx)
        => ClassifySituation(ctx, LastWallPlacedFrame);

    public static HabitSituation ClassifySituation(BotContext ctx, int lastWallPlacedFrame = -1000)
    {
        var v     = ctx.View;
        var grid  = ctx.Get<LocalGridData>();
        var space = ctx.Get<SpaceFieldData>();

        // 1. OffStage (strictly from delayed TargetPos / LocalGrid / ApexSense).
        bool oppOffStage = (grid != null && grid.OppOffStage)
                        || (ctx.Sense != null && ctx.Sense.TargetOffStage)
                        || (VoidGuard.Active(v) && !VoidGuard.OverFloor(v, v.TargetPos.X, v.TargetPos.Y));
        if (oppOffStage) return HabitSituation.OffStage;

        // 2. AfterWallPlaced (within ~1.25s of us placing a wall/barrier).
        if (v.Frame - lastWallPlacedFrame <= 75)
            return HabitSituation.AfterWallPlaced;

        // 3. WhenCornered (low safe escape mobility or tight rim/wall behind opponent).
        bool cornered = (space != null && space.OppCornered >= 0.55f)
                     || (grid != null && (grid.OppBackRim < 8f * Chunk.TileSize || grid.OppBackstopDist < 48f));
        if (cornered) return HabitSituation.WhenCornered;

        // 4. CloseNeutral vs MidRange.
        if (MathF.Abs(v.Dx) < 88f && MathF.Abs(v.Dy) < 56f)
            return HabitSituation.CloseNeutral;

        return HabitSituation.MidRange;
    }

    internal void Observe(HabitSituation sit, float eRush, float eGuard, float eJump, float eBackoff, float alpha)
    {
        int s = Math.Clamp((int)sit, 0, SituationCount - 1);
        int off = s * ReplyCount;

        // Exponential decay with small prior floor so probabilities stay well-calibrated over a 60s match
        // and can re-adapt if the opponent switches style mid-round.
        const float decay = 0.994f;
        const float priorAnchor = 0.006f * 0.45f; // keeps gentle regularization toward priors

        _weights[off + 0] = _weights[off + 0] * decay + _priors[off + 0] * priorAnchor + alpha * eRush;
        _weights[off + 1] = _weights[off + 1] * decay + _priors[off + 1] * priorAnchor + alpha * eGuard;
        _weights[off + 2] = _weights[off + 2] * decay + _priors[off + 2] * priorAnchor + alpha * eJump;
        _weights[off + 3] = _weights[off + 3] * decay + _priors[off + 3] * priorAnchor + alpha * eBackoff;

        SamplesObserved++;
    }

    private static void SetRow(float[] arr, HabitSituation sit, float r, float g, float j, float b)
    {
        int off = (int)sit * ReplyCount;
        arr[off + (int)OpponentReply.RushAttack]  = r;
        arr[off + (int)OpponentReply.GuardParry]  = g;
        arr[off + (int)OpponentReply.JumpCross]   = j;
        arr[off + (int)OpponentReply.BackoffZone] = b;
    }
}

public sealed class OpponentHabitsSensor : ISensor
{
    public string Name => "OpponentHabits";
    public int CadenceFrames => 1;

    private bool  _prevAtk;
    private bool  _prevGuard;
    private bool  _prevGrounded = true;
    private bool  _prevRanged;
    private float _prevTotalMeter = -1f;

    public void Reset()
    {
        _prevAtk        = false;
        _prevGuard      = false;
        _prevGrounded   = true;
        _prevRanged     = false;
        _prevTotalMeter = -1f;
    }

    public HabitSituation ClassifySituation(BotContext ctx)
    {
        var data = ctx.Get<OpponentHabitsData>();
        return data != null ? data.ClassifySituation(ctx) : OpponentHabitsData.ClassifySituation(ctx);
    }

    public void Update(BotContext ctx)
    {
        var v     = ctx.View;
        var sense = ctx.Sense;
        var data  = ctx.Board.GetOrCreate(() => new OpponentHabitsData());
        data.LastUpdateFrame = v.Frame;

        // Detect when WE place a wall/block (strictly reading own state v.Self).
        var meters = v.Self.Abilities.Meters;
        float totalMeter = meters.BuildMove + meters.EruptMove;
        string myAct = v.Self.CurrentActionName;
        bool selfBuilding = myAct is "BlockPlaceAction" or "BlockPaintAction";
        if (selfBuilding && _prevTotalMeter >= 0f && totalMeter + 0.15f < _prevTotalMeter)
            data.NotifyWallPlaced(v.Frame);
        _prevTotalMeter = totalMeter;

        var sit = data.ClassifySituation(ctx);
        data.CurrentSituation = sit;

        if (sense == null) return;

        // Ignore helpless/grabbed frames — those are forced states, not chosen opponent replies.
        bool atk      = sense.TargetAttacking;
        bool guard    = sense.TargetGuarding;
        bool grounded = sense.TargetGrounded;
        bool ranged   = sense.TargetRanged;

        if (!sense.TargetHelpless && !sense.TargetGrabbed)
        {
            float closing = sense.Closing(v);
            float adx     = MathF.Abs(v.Dx);

            float eRush    = 0f;
            float eGuard   = 0f;
            float eJump    = 0f;
            float eBackoff = 0f;

            // Discrete onset events carry stronger weight than sustained neutral frames.
            if (atk && !_prevAtk)         eRush    += 1.0f;
            else if (atk)                 eRush    += 0.25f;
            if (sense.TargetCharging)     eRush    += 0.25f;
            if (sense.TargetDashing && closing > 20f) eRush += 0.45f;
            if (closing > 36f && adx < 120f)          eRush += 0.20f;

            if (guard && !_prevGuard)     eGuard   += 1.1f;
            else if (guard)               eGuard   += 0.30f;

            bool jumpState = sense.Move is "JumpingState" or "RunningJumpState"
                                        or "DoubleJumpingState" or "WallJumpingState";
            if (_prevGrounded && !grounded)            eJump += 1.0f;
            else if (!grounded && (jumpState || sense.TargetVelSmooth.Y < -28f)) eJump += 0.28f;

            if (ranged && !_prevRanged)   eBackoff += 0.90f;
            else if (ranged)              eBackoff += 0.25f;
            if (closing < -24f)           eBackoff += 0.30f;
            else if (adx > 96f && closing < 8f && !atk && !guard && grounded) eBackoff += 0.15f;

            float evidenceSum = eRush + eGuard + eJump + eBackoff;
            if (evidenceSum > 1e-4f)
            {
                float inv = 1f / evidenceSum;
                // Slightly faster alpha on discrete events (evidenceSum >= 0.8), gentle on continuous frames.
                float alpha = evidenceSum >= 0.8f ? 0.12f : 0.022f;
                data.Observe(sit, eRush * inv, eGuard * inv, eJump * inv, eBackoff * inv, alpha);
            }
        }

        _prevAtk      = atk;
        _prevGuard    = guard;
        _prevGrounded = grounded;
        _prevRanged   = ranged;
    }
}
