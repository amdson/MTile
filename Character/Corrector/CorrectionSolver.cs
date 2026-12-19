using System;
using Microsoft.Xna.Framework;

namespace MTile;

// How a channel's per-tick variable enters the dynamics (BALLISTIC_CORRECTOR_PLAN §4).
// VelocityUpdate: z is a velocity delta applied before tick k's position update —
//   it moves position at row tick T by (T − k + 1)·dt along z.
// Force: z is an acceleration held for tick k — Δv = z·dt, moving position at
//   row tick T by (T − k + 1)·dt².
public enum LeverKind { VelocityUpdate, Force }

// A solver channel: per-tick convex admissible set with a closed-form projection,
// a lever kind, and a quadratic cost weight. The solver is one loop over channels
// and knows no physics — anything not expressible as this triple is not a channel.
public struct ChannelDef
{
    // Bookkeeping identity (CorrectorLedger): which physical actuator this
    // channel is. Never read by the solve — attribution only.
    public CorrectionChannel Id;
    public LeverKind Lever;
    public float     Weight;       // quadratic cost on ‖z_k‖² (Redirect: the ε regularizer)
    public float     Cap;          // Force: ‖z_k‖ ≤ Cap. Redirect: ‖z_k‖ ≤ Cap·dt (a
                                   // plant is a bounded push — 0 = the bare disc)
    public bool      Redirect;     // admissible set = Thales disc of the coast velocity v̂ₖ
                                   // (v′·(v̂ₖ−v′) ≥ 0 ⇔ ‖z + v̂ₖ/2‖ ≤ ‖v̂ₖ‖/2): the exact
                                   // reachable set of composed frictionless projections.
    public int       ActiveFrom;   // ticks [ActiveFrom, ActiveTo) may act; z = 0 outside
    public int       ActiveTo;
    // Restricted-channel extensions (the stand-fold channel stack):
    public Vector2   Axis;         // unit direction; used when AxisOnly
    public bool      AxisOnly;     // z = λ·Axis; λ ∈ [0,cap] (Unilateral) or [−cap,cap]
    public bool      Unilateral;
    public float[]   CapPerTick;   // per-tick cap override (velocity-conditioned sets,
                                   // frozen from the last rollout); null = use Cap
    public bool[]    ActiveMask;   // per-tick activation predicate; null = [ActiveFrom, ActiveTo)
    // Redirect forward bound (maneuvers): the disc never ADDS speed, but it
    // can CONVERT vertical into forward. When ForwardCap > 0, the projection
    // clamps the post-deflection forward component (along ForwardAxis) at
    // max(coast forward, ForwardCap) — a maneuver may keep the forward speed
    // it arrived with but the deflector won't grow it past the cap. 0 = off.
    public Vector2   ForwardAxis;
    public float     ForwardCap;
    // Rise bound — ForwardCap's vertical twin, and the SAME ceiling the leg
    // servo's own cap fades out at (FoldLegPushFadeSpeed). A channel may not
    // leave the body rising faster than max(coast rise, RiseCap). The legs
    // obey this by construction (their cap tapers to zero at the ceiling), so
    // without it a corner-served channel outranks the launch it rides on: the
    // disc adds no energy, but it CONVERTS forward speed into rise, and an
    // unbounded conversion at a corner sent a jump up faster than any jump
    // should go. 0 = off.
    public float     RiseCap;
    // Row-class compatibility: a SkipSoftHorizontal channel takes no hinge
    // gradient from soft rows (HingeScale < 1) whose normal is horizontal —
    // the x-progress reference. A free deflector serving a soft x row is an
    // air-brake (autopilot braking along held intent); soft VERTICAL rows
    // (hover/envelope tracking — ducks, catches) are legitimate recruiters
    // and never oppose horizontal intent. The channel's displacement still
    // counts toward EVERY row's slack — physics moves the body regardless of
    // which demand motivated the move; only the response is restricted.
    public bool      SkipSoftHorizontal;
    // When true, the channel ignores synthetic reference rows (band/hover/progress)
    // and responds ONLY to real terrain clearance rows (!row.Reference). Used for
    // airborne Redirect so a corner near a falling body can deflect actual tile
    // collisions without cancelling gravity against FoldProfile.Fall's level band.
    public bool      SkipReference;
}

// One frozen convex subproblem of the sequential-convexification scheme: coast
// velocities (the redirect discs), clearance rows, and channel defs are all fixed;
// Solve runs the fixed-count projected-gradient iterations. The outer passes
// (re-rollout with corrections, rebuild discs/rows, re-solve) live at the
// integration layer where the predictor and constraint builder exist — do NOT
// rebuild sets between individual gradient steps (no descent guarantee there;
// failure would be silent under fixed iteration counts).
//
// Cost: Σ_c w_c Σ_k ‖z‖² + wΔ Σ_c Σ_k ‖z_k − z_{k−1}‖² (anchored at PrevApplied,
// last tick's APPLIED correction) + wH Σ_j max(0, m_j − Σ lever·(z·n̂_j))².
// The hinge gives least-violation best-effort output when infeasible; the
// returned residual is the LINEAR-model violation — the SHIPPED residual must be
// re-measured on a true corrected rollout by the caller (never the surrogate).
//
// Determinism: fixed iteration counts and orderings, cold start at z = 0 (which
// IS warm-starting from the ballistic trajectory — variables are corrections),
// no statics, no allocation (caller owns every array).
public sealed class CorrectionProblem
{
    public int   H;                 // horizon ticks
    public float Dt;
    public Vector2[] CoastVel;      // v̂ₖ, k ∈ [0,H) — redirect disc geometry
    public ClearanceRow[] Rows;
    public int   RowCount;
    public ChannelDef[] Channels;
    public int   ChannelCount;
    public Vector2[] PrevApplied;   // z₋₁ anchor per channel
    public float DeltaWeight;       // wΔ
    public float HingeWeight;       // stiff, fixed — a stiffness constant, not a feel knob
    // Fixed PG iteration count for THIS problem (determinism requires it be fixed
    // per call site, not adaptive). The per-tick budget is DefaultInnerIterations;
    // an entry-feasibility solve over a full arc may afford more (opposed-row
    // schedules need the extra sweeps to unzigzag).
    public int   InnerIterations = CorrectionSolver.DefaultInnerIterations;
    // Optional per-row attribution (length ≥ RowCount, caller-owned): each row's
    // accumulated hinge push into the APPLIED tick-0 variable, summed across
    // iterations/channels — "how hard did this contact shove the correction, and
    // which way". Uniform δv units regardless of lever kind (a Force channel's
    // contribution is scaled by dt), so force-on-the-body = RowPush/dt;
    // projections mean the entries need not sum exactly to z₀. Write-only —
    // null (the default) skips all work, and nothing in the solve reads it back.
    // Feeds the debug overlay's contact arrows and CorrectorLedger's per-contact
    // reaction bookkeeping.
    public Vector2[] RowPush;

    // Deep copy for Diagnostics/QpBench: the live problem is pooled scratch that the next
    // tick overwrites, so a benchmark that wants to replay one frozen subproblem has to own
    // its arrays. Bench-only — the sim never calls this.
    public CorrectionProblem Clone()
    {
        var q = new CorrectionProblem
        {
            H = H, Dt = Dt, RowCount = RowCount, ChannelCount = ChannelCount,
            DeltaWeight = DeltaWeight, HingeWeight = HingeWeight, InnerIterations = InnerIterations,
            CoastVel = (Vector2[])CoastVel.Clone(),
            Rows = (ClearanceRow[])Rows.Clone(),
            PrevApplied = (Vector2[])PrevApplied.Clone(),
            Channels = (ChannelDef[])Channels.Clone(),
            RowPush = RowPush != null ? new Vector2[RowPush.Length] : null,
        };
        for (int c = 0; c < q.ChannelCount; c++)
        {
            if (q.Channels[c].CapPerTick != null) q.Channels[c].CapPerTick = (float[])q.Channels[c].CapPerTick.Clone();
            if (q.Channels[c].ActiveMask != null) q.Channels[c].ActiveMask = (bool[])q.Channels[c].ActiveMask.Clone();
        }
        return q;
    }
}

public static class CorrectionSolver
{
    public const int DefaultInnerIterations = 4;
    public const int MaxChannels = 10;

    // Write-only profiling counters, off by default. Same contract as
    // PlayerCharacter.CorrectorDebug's trajectory capture: nothing in the sim ever READS
    // these, so they cannot influence a step, a replay, or a rollback checksum — the
    // no-sim-affecting-statics rule is about state that feeds back, and this never does.
    // Enabled by MTile.Bench to attribute the corrector's share of a sim tick.
    public static bool Profile;
    public static long Ticks;   // Stopwatch ticks accumulated inside Solve
    public static int  Calls;   // Solve invocations
    public static void ResetProfile() { Ticks = 0; Calls = 0; SumH = SumC = SumR = SumIters = 0; }

    // Per-sweep step magnitude was measured here once (see Plans/PERF_AUDIT.md): the fold
    // path's 16 sweeps decay only ~5x end to end, so there is no converged tail to skip.
    public static long SumH, SumC, SumR, SumIters;   // dimension totals over profiled calls

    // Capture hook for Diagnostics/QpBench (bench-only, never armed by the sim): while
    // armed, each FOLD subproblem is deep-copied out so it can be replayed under one clock
    // pair. Write-only from the sim's point of view — nothing in a step reads it back.
    public static bool ArmCapture;
    public static CorrectionProblem Captured;

    private static bool Active(in ChannelDef ch, int k)
        => ch.ActiveMask != null ? ch.ActiveMask[k] : k >= ch.ActiveFrom && k < ch.ActiveTo;

    private static float CapAt(in ChannelDef ch, int k)
        => ch.CapPerTick != null ? ch.CapPerTick[k] : ch.Cap;

    private static bool Skips(in ChannelDef ch, in ClearanceRow row)
        => (ch.SkipReference && row.Reference)
        || (ch.SkipSoftHorizontal && row.HingeScale < 1f && MathF.Abs(row.Normal.X) > 0.7f);

    // Solves the frozen subproblem into z (layout: z[c*H + k]); zScratch is a
    // same-size buffer for the synchronous gradient step. Returns the linear-model
    // residual: max over rows of the remaining violation (0 = all rows cleared).
    public static float Solve(CorrectionProblem p, Vector2[] z, Vector2[] zScratch)
    {
        if (ArmCapture && p.InnerIterations > DefaultInnerIterations) Captured = p.Clone();
        if (Profile) { Calls++; long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                       float r = SolveCore(p, z, zScratch);
                       Ticks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; return r; }
        return SolveCore(p, z, zScratch);
    }

    private static float SolveCore(CorrectionProblem p, Vector2[] z, Vector2[] zScratch)
    {
        int H = p.H, C = p.ChannelCount, R = p.RowCount;
        if (Profile) { SumH += H; SumC += C; SumR += R; SumIters += p.InnerIterations; }

        // Cold start at z = 0 every tick — the coast is the origin.
        for (int i = 0; i < C * H; i++) z[i] = Vector2.Zero;

        if (p.RowPush != null)
            for (int j = 0; j < R; j++) p.RowPush[j] = Vector2.Zero;

        // ---- Iteration-invariant precompute -------------------------------
        // Everything in this block depends only on the FROZEN subproblem
        // (channels, rows, dt, H) and not on the iterate z, but it used to be
        // rebuilt inside every one of the InnerIterations sweeps — 16 of them on
        // the fold path (MovementConfig.FoldIterations), which is the path that
        // fires on nearly every tick in tight terrain. Hoisting is
        // arithmetically identical: same expressions, same accumulation order,
        // so the solve is bit-for-bit what it was.

        // Lever table. Lever(kind, T, k, dt) depends on the kind and the TICK
        // GAP T − k alone, so 2·H entries cover every (row, tick) pair and
        // replace an O(C·H·R) recompute per sweep. PositionOffset is the gap-0
        // indicator and needs no table.
        Span<float> levV = stackalloc float[BallisticPredictor.MaxHorizon];
        Span<float> levF = stackalloc float[BallisticPredictor.MaxHorizon];
        for (int d = 0; d < BallisticPredictor.MaxHorizon; d++) { levV[d] = (d + 1) * p.Dt; levF[d] = levV[d] * p.Dt; }

        // Row-class compatibility per (channel, row) as a bitmask — R is capped
        // at ClearanceConstraintBuilder.MaxEvents ≤ 64, so one ulong per channel.
        // Bit set = this channel takes no hinge gradient from that row.
        Span<ulong> skip = stackalloc ulong[MaxChannels];
        for (int c = 0; c < C; c++)
        {
            ulong m = 0;
            for (int j = 0; j < R; j++) if (Skips(p.Channels[c], p.Rows[j])) m |= 1ul << j;
            skip[c] = m;
        }

        // Activation and lever kind flattened out of ChannelDef. The sweeps used to
        // re-read the (large, array-carrying) struct and dereference ActiveMask on every
        // (row, channel, tick) triple; H is capped at BallisticPredictor.MaxHorizon = 48,
        // so one ulong per channel holds the whole activation predicate as a bit test.
        Span<ulong> act  = stackalloc ulong[MaxChannels];
        Span<int>   kind = stackalloc int[MaxChannels];
        for (int c = 0; c < C; c++)
        {
            ulong m = 0;
            for (int k = 0; k < H; k++) if (Active(p.Channels[c], k)) m |= 1ul << k;
            act[c] = m;
            kind[c] = (int)p.Channels[c].Lever;
        }

        // Row constants folded to the same grouping the gradient uses:
        // ((2*wH*hs) * slack) * lever * n̂ is left-associative exactly as before.
        Span<float> hs2 = stackalloc float[ClearanceConstraintBuilder.MaxEvents];
        for (int j = 0; j < R; j++) hs2[j] = 2f * p.HingeWeight * p.Rows[j].HingeScale;

        // PER-VARIABLE step sizes eta_ck = 1/L_ck (diagonal preconditioning with
        // a Gershgorin row-sum bound). A single global step is set by the
        // stiffest variable — and the fold mixes VelocityUpdate levers (~dt)
        // with Force levers (~dt^2) and hard rows (HingeScale 1) with soft
        // references (0.02): the curvature disparity is ~10^3–10^4, so a shared
        // step starves the force channels and soft demands to numerical silence
        // under the fixed iteration budget. Per-variable: L_ck = 2w_c + 8wD
        // (delta-chain row sum) + sum_j 2*wH*hs_j*lever_ckj*S_j, where S_j is
        // row j's TOTAL compatible lever mass — the hinge Hessian's (c,k) row
        // sum, so the preconditioned gradient step is a descent step on the
        // quadratic surrogate. Compatibility (HardRowsOnly) shapes both gradient
        // and bound identically.
        // Axis-only channels enter row j's Hessian through |n̂_j · axis| — a
        // vertical row cannot move a horizontal channel — so the bound carries
        // that factor (exact row-sum entries; free 2D channels keep 1). Without
        // it, hard rows a channel cannot serve still shrank its step: measured
        // as the lattice tracker's Drive at 34 of a 3000 cap (2026-08-24).
        Span<float> rowS = stackalloc float[ClearanceConstraintBuilder.MaxEvents];
        for (int j = 0; j < R; j++)
        {
            float sum = 0f;
            int kMax = Math.Min(p.Rows[j].Tick, H - 1);
            for (int c = 0; c < C; c++)
            {
                if ((skip[c] & (1ul << j)) != 0) continue;
                var ch = p.Channels[c];
                int kd = kind[c];
                float ax = AxisFactor(ch, p.Rows[j].Normal);
                for (int k = 0; k <= kMax; k++)
                {
                    if (!Active(ch, k)) continue;
                    sum += Lev(kd, p.Rows[j].Tick, k, levV, levF) * ax;
                }
            }
            rowS[j] = sum;
        }

        // Curvature bound over the SAME (row, k) pairs the gradient uses — the
        // Hessian row sum of the terms this variable actually feels. The bound
        // uses the full hinge set (not just currently-violated rows):
        // conservative when a hinge is inactive, never optimistic. Fixed for the
        // whole solve, so it is built once here rather than per sweep.
        Span<float> Lt = stackalloc float[MaxChannels * BallisticPredictor.MaxHorizon];
        for (int c = 0; c < C; c++)
        {
            var ch = p.Channels[c];
            ulong sk = skip[c];
            int kd = kind[c];
            for (int k = 0; k < H; k++)
            {
                if (!Active(ch, k)) continue;
                float L = 2f * ch.Weight + 8f * p.DeltaWeight;
                for (int j = 0; j < R; j++)
                {
                    if (k > p.Rows[j].Tick) continue;
                    if ((sk & (1ul << j)) != 0) continue;
                    float lever = Lev(kd, p.Rows[j].Tick, k, levV, levF) * AxisFactor(ch, p.Rows[j].Normal);
                    L += 2f * p.HingeWeight * p.Rows[j].HingeScale * lever * rowS[j];
                }
                Lt[c * H + k] = L;
            }
        }
        // -------------------------------------------------------------------

        Span<float> slack = stackalloc float[ClearanceConstraintBuilder.MaxEvents];
        Span<int>   activeRows = stackalloc int[ClearanceConstraintBuilder.MaxEvents];
        Span<double> dvX = stackalloc double[BallisticPredictor.MaxHorizon];
        Span<double> dvY = stackalloc double[BallisticPredictor.MaxHorizon];
        Span<Vector2> disp = stackalloc Vector2[BallisticPredictor.MaxHorizon];
        float dt = p.Dt;

        for (int it = 0; it < p.InnerIterations; it++)
        {
            // O(C·H + R) prefix-sum displacements: dv[k] = Σ_c lever_v(z),
            // disp[T] = Σ_{k≤T} (T − k + 1)·dt·dv[k]. Double accumulators keep channel
            // summation order (e.g. Drive +x slot 1 vs -x slot 4) bit-for-bit mirror-symmetric.
            for (int k = 0; k < H; k++) { dvX[k] = 0.0; dvY[k] = 0.0; }
            for (int c = 0; c < C; c++)
            {
                ulong a = act[c];
                if (a == 0) continue;
                bool isForce = kind[c] == (int)LeverKind.Force;
                int baseIdx = c * H;
                for (int k = 0; k < H; k++)
                {
                    if ((a >> k & 1) == 0) continue;
                    var zk = z[baseIdx + k];
                    dvX[k] += isForce ? (double)zk.X * dt : zk.X;
                    dvY[k] += isForce ? (double)zk.Y * dt : zk.Y;
                }
            }
            Vector2 cumV = Vector2.Zero, cumP = Vector2.Zero;
            for (int T = 0; T < H; T++)
            {
                cumV += new Vector2((float)dvX[T], (float)dvY[T]);
                cumP += cumV * dt;
                disp[T] = cumP;
            }
            int nAct = 0;
            for (int j = 0; j < R; j++)
            {
                var row = p.Rows[j];
                Vector2 d = row.Tick < H ? disp[row.Tick] : disp[H - 1] + cumV * ((row.Tick - (H - 1)) * dt);
                float sl = row.Depth - Vector2.Dot(d, row.Normal);
                slack[j] = sl;
                if (sl > 0f) activeRows[nAct++] = j;
            }

            // Synchronous gradient step into zScratch, then project per channel.
            for (int c = 0; c < C; c++)
            {
                ulong a = act[c];
                int baseIdx = c * H;
                if (a == 0)
                {
                    for (int k = 0; k < H; k++) zScratch[baseIdx + k] = Vector2.Zero;
                    continue;
                }
                var ch = p.Channels[c];
                ulong sk = skip[c];
                int kd = kind[c];
                float rowPushScale = ch.Lever == LeverKind.Force ? dt : 1f;
                for (int k = 0; k < H; k++)
                {
                    int i = baseIdx + k;
                    if ((a >> k & 1) == 0) { zScratch[i] = Vector2.Zero; continue; }

                    double gx = 2.0 * ch.Weight * z[i].X;
                    double gy = 2.0 * ch.Weight * z[i].Y;
                    float L = Lt[i];

                    if (p.DeltaWeight > 0f)
                    {
                        var prev = k == ch.ActiveFrom ? p.PrevApplied[c] : z[i - 1];
                        gx += 2.0 * p.DeltaWeight * (z[i].X - prev.X);
                        gy += 2.0 * p.DeltaWeight * (z[i].Y - prev.Y);
                        if (k + 1 < ch.ActiveTo)
                        {
                            gx -= 2.0 * p.DeltaWeight * (z[i + 1].X - z[i].X);
                            gy -= 2.0 * p.DeltaWeight * (z[i + 1].Y - z[i].Y);
                        }
                    }

                    if (L <= 0f) { zScratch[i] = z[i]; continue; }

                    for (int idx = 0; idx < nAct; idx++)
                    {
                        int j = activeRows[idx];
                        var row = p.Rows[j];
                        if (k > row.Tick) continue;
                        if ((sk & (1ul << j)) != 0) continue;
                        float lever = Lev(kd, row.Tick, k, levV, levF);
                        double scalePush = (double)hs2[j] * slack[j] * lever;
                        gx -= scalePush * row.Normal.X;
                        gy -= scalePush * row.Normal.Y;
                        if (p.RowPush != null && k == 0)
                            p.RowPush[j] += rowPushScale * (float)scalePush * row.Normal / L;
                    }

                    var g = new Vector2((float)gx, (float)gy);
                    zScratch[i] = Project(ch, k, p.CoastVel[k], z[i] - g / L, dt);
                }
            }

            // Swap-free commit: copy the projected step back (arrays are tiny).
            for (int i = 0; i < C * H; i++) z[i] = zScratch[i];
        }

        return ComputeResidual(p, z);
    }

    // Exact coordinate sweeps over ticks [0, ticks) — at least the tick the
    // caller applies — after the gradient sweeps. With the other ticks held, each
    // axis channel's objective in its one scalar λ is a convex piecewise quadratic
    // whose derivative is continuous, piecewise-linear, and monotone increasing;
    // safeguarded Newton finds its minimizer on [lo, cap] in 2–4 iterations.
    public static void ExactSweeps(CorrectionProblem p, Vector2[] z, int sweeps, int ticks)
    {
        if (p.DeltaWeight > 0f || p.H <= 0) return;
        int H = p.H, C = p.ChannelCount, R = p.RowCount;
        ticks = Math.Min(ticks, H);
        Span<float> a = stackalloc float[ClearanceConstraintBuilder.MaxEvents];
        Span<float> b = stackalloc float[ClearanceConstraintBuilder.MaxEvents];
        Span<float> w = stackalloc float[ClearanceConstraintBuilder.MaxEvents];
        Span<int>   rj = stackalloc int[ClearanceConstraintBuilder.MaxEvents];
        // Initial row slacks in O(C·H + R) and cumulative vertical velocity per tick
        // (CoastVel + all channels up to tick k), both maintained incrementally so
        // RiseCap couples across lifting channels and across ticks 0..k.
        Span<float> slack = stackalloc float[ClearanceConstraintBuilder.MaxEvents];
        ComputeRowSlacks(p, z, slack);
        Span<float> cumVy = stackalloc float[BallisticPredictor.MaxHorizon];
        {
            float addVy = 0f;
            for (int t = 0; t < H; t++)
            {
                for (int c = 0; c < C; c++)
                {
                    var ch0 = p.Channels[c];
                    if (!Active(ch0, t)) continue;
                    float sc = ch0.Lever == LeverKind.Force ? p.Dt : 1f;
                    addVy += z[c * H + t].Y * sc;
                }
                cumVy[t] = p.CoastVel[t].Y + addVy;
            }
        }
        // Pre-compute opposing unilateral axis pairs (e.g. Drive +x/-x, LegServo/Tuck,
        // ContactPush L/R) so ExactSweeps solves each pair as ONE signed scalar λ ∈ [-cap2, +cap1].
        // Solving opposing channels jointly eliminates the Gauss-Seidel channel-order bias
        // (CR-1 / MV-2) and cancels opposing actuators in a single sweep instead of fighting
        // across hundreds of iterations.
        Span<int> pairOf = stackalloc int[C];
        for (int c = 0; c < C; c++) pairOf[c] = -1;
        for (int c = 0; c < C; c++)
        {
            if (pairOf[c] >= 0) continue;
            var ch1 = p.Channels[c];
            if (!ch1.AxisOnly || !ch1.Unilateral) continue;
            for (int c2 = c + 1; c2 < C; c2++)
            {
                if (pairOf[c2] >= 0) continue;
                var ch2 = p.Channels[c2];
                if (!ch2.AxisOnly || !ch2.Unilateral) continue;
                if (ch2.Lever != ch1.Lever
                    || ch2.SkipSoftHorizontal != ch1.SkipSoftHorizontal
                    || ch2.SkipReference != ch1.SkipReference) continue;
                if ((ch1.Axis + ch2.Axis).LengthSquared() < 1e-6f)
                {
                    pairOf[c]  = c2;
                    pairOf[c2] = c;
                    break;
                }
            }
        }

        for (int sw = 0; sw < sweeps; sw++)
        for (int k = 0; k < ticks; k++)
        {
            // Axis channels first (exact 1D safeguarded Newton; opposing unilateral pairs
            // solved jointly), then 2D channels (Redirect / CornerPlant) via block-Lipschitz
            // projected gradient so primary actuators always get first crack and Redirect
            // cleanly drops to zero whenever the axis channels already satisfy every row.
            for (int c = 0; c < C; c++)
            {
                var ch = p.Channels[c];
                if (!ch.AxisOnly) continue;
                int c2 = pairOf[c];
                if (c2 >= 0 && c2 < c && Active(p.Channels[c2], k)) continue; // solved with partner c2

                bool act1 = Active(ch, k);
                bool act2 = c2 > c && Active(p.Channels[c2], k);
                if (!act1 && !act2) continue;

                if (act1 && act2)
                {
                    var ch2 = p.Channels[c2];
                    int i1 = c * H + k, i2 = c2 * H + k;
                    float pScale = ch.Lever == LeverKind.Force ? p.Dt : 1f;
                    float oldDvY1 = z[i1].Y * pScale, oldDvY2 = z[i2].Y * pScale;
                    float pOtherVy = cumVy[k] - oldDvY1 - oldDvY2;
                    float cap1 = MathF.Max(0f, MathF.Min(CapAt(ch, k),  RiseHeadroom(ch,  pOtherVy, p.Dt)));
                    float cap2 = MathF.Max(0f, MathF.Min(CapAt(ch2, k), RiseHeadroom(ch2, pOtherVy, p.Dt)));
                    float lamOld1 = Vector2.Dot(z[i1], ch.Axis);
                    float lamOld2 = Vector2.Dot(z[i2], ch2.Axis);
                    float pLamOld = lamOld1 - lamOld2;

                    int pn = 0;
                    for (int j = 0; j < R; j++)
                    {
                        var row = p.Rows[j];
                        if (row.Tick < k) continue;
                        float coef = Lever(ch.Lever, row.Tick, k, p.Dt) * Vector2.Dot(ch.Axis, row.Normal);
                        if (coef == 0f) continue;
                        a[pn] = coef; b[pn] = slack[j] + coef * pLamOld; rj[pn] = j;
                        w[pn] = Skips(ch, row) ? 0f : p.HingeWeight * row.HingeScale;
                        pn++;
                    }
                    float pLo = -cap2, pHi = cap1;
                    float pLam;
                    if (pLo >= pHi) pLam = 0f;
                    else if (DerivPair(pLo, ch.Weight, ch2.Weight, a, b, w, pn) >= 0f) pLam = pLo;
                    else if (DerivPair(pHi, ch.Weight, ch2.Weight, a, b, w, pn) <= 0f) pLam = pHi;
                    else
                    {
                        float l = pLo, h = pHi;
                        pLam = (pLamOld > l && pLamOld < h) ? pLamOld : 0.5f * (l + h);
                        for (int it = 0; it < 16; it++)
                        {
                            DerivAndSlopePair(pLam, ch.Weight, ch2.Weight, a, b, w, pn, out float d, out float dd);
                            if (d == 0f) break;
                            if (d > 0f) h = pLam; else l = pLam;
                            if (h - l <= 1e-6f * MathF.Max(1f, MathF.Abs(h) + MathF.Abs(l)))
                            {
                                pLam = 0.5f * (l + h);
                                break;
                            }
                            float next = dd > 0f ? pLam - d / dd : 0.5f * (l + h);
                            if (!(next > l && next < h)) next = 0.5f * (l + h);
                            if (next == pLam) break;
                            pLam = next;
                        }
                    }
                    float new1 = pLam > 0f ? pLam : 0f;
                    float new2 = pLam < 0f ? -pLam : 0f;
                    z[i1] = new1 * ch.Axis;
                    z[i2] = new2 * ch2.Axis;
                    float pDeltaDvY = (z[i1].Y + z[i2].Y) * pScale - (oldDvY1 + oldDvY2);
                    if (pDeltaDvY != 0f) for (int t = k; t < H; t++) cumVy[t] += pDeltaDvY;
                    for (int q = 0; q < pn; q++) slack[rj[q]] = b[q] - a[q] * pLam;
                    continue;
                }

                if (!act1) continue;
                int i = c * H + k;
                float scale = ch.Lever == LeverKind.Force ? p.Dt : 1f;
                float oldDvY = z[i].Y * scale;
                float otherVy = cumVy[k] - oldDvY;
                float cap = CapAt(ch, k);
                // The rise ceiling is part of the admissible set, coupled against
                // the vertical velocity already committed by other channels and prior ticks.
                cap = MathF.Min(cap, RiseHeadroom(ch, otherVy, p.Dt));
                if (cap <= 0f)
                {
                    if (z[i] != Vector2.Zero)
                    {
                        float oldLam = Vector2.Dot(z[i], ch.Axis);
                        z[i] = Vector2.Zero;
                        if (oldDvY != 0f) for (int t = k; t < H; t++) cumVy[t] -= oldDvY;
                        for (int j = 0; j < R; j++)
                        {
                            var row = p.Rows[j];
                            if (row.Tick < k) continue;
                            float coef = Lever(ch.Lever, row.Tick, k, p.Dt) * Vector2.Dot(ch.Axis, row.Normal);
                            if (coef != 0f) slack[j] += coef * oldLam;
                        }
                    }
                    continue;
                }
                float lo = ch.Unilateral ? 0f : -cap, hi = cap;
                float lamOld = Vector2.Dot(z[i], ch.Axis);
                // slack_j(λ) = b_j − a_j·λ for the rows this channel serves at tick k
                int n = 0;
                for (int j = 0; j < R; j++)
                {
                    var row = p.Rows[j];
                    if (row.Tick < k) continue;
                    float coef = Lever(ch.Lever, row.Tick, k, p.Dt) * Vector2.Dot(ch.Axis, row.Normal);
                    if (coef == 0f) continue;
                    a[n] = coef; b[n] = slack[j] + coef * lamOld; rj[n] = j;
                    w[n] = Skips(ch, row) ? 0f : p.HingeWeight * row.HingeScale;   // touched, but no gradient
                    n++;
                }
                float lam;
                if (Deriv(lo, ch.Weight, a, b, w, n) >= 0f) lam = lo;
                else if (Deriv(hi, ch.Weight, a, b, w, n) <= 0f) lam = hi;
                else
                {
                    float l = lo, h = hi;
                    lam = (lamOld > l && lamOld < h) ? lamOld : 0.5f * (l + h);
                    for (int it = 0; it < 16; it++)
                    {
                        DerivAndSlope(lam, ch.Weight, a, b, w, n, out float d, out float dd);
                        if (d == 0f) break;
                        if (d > 0f) h = lam; else l = lam;
                        if (h - l <= 1e-5f * MathF.Max(1f, MathF.Abs(h) + MathF.Abs(l)))
                        {
                            lam = 0.5f * (l + h);
                            break;
                        }
                        float next = dd > 0f ? lam - d / dd : 0.5f * (l + h);
                        if (!(next > l && next < h)) next = 0.5f * (l + h);
                        if (next == lam) break;
                        lam = next;
                    }
                }
                z[i] = lam * ch.Axis;
                float deltaDvY = z[i].Y * scale - oldDvY;
                if (deltaDvY != 0f) for (int t = k; t < H; t++) cumVy[t] += deltaDvY;
                for (int q = 0; q < n; q++) slack[rj[q]] = b[q] - a[q] * lam;
            }

            // 2D channels (Redirect / CornerPlant): exact single-block projected
            // gradient with active-row Lipschitz step (no cross-channel/cross-tick bloat).
            for (int c = 0; c < C; c++)
            {
                var ch = p.Channels[c];
                if (ch.AxisOnly || !Active(ch, k)) continue;
                int i = c * H + k;
                var zOld = z[i];
                float scale = ch.Lever == LeverKind.Force ? p.Dt : 1f;
                float oldDvY = zOld.Y * scale;
                float otherVy = cumVy[k] - oldDvY;
                int n = 0;
                for (int j = 0; j < R; j++)
                {
                    var row = p.Rows[j];
                    if (row.Tick < k) continue;
                    float lev = Lever(ch.Lever, row.Tick, k, p.Dt);
                    a[n] = lev;
                    b[n] = slack[j] + lev * Vector2.Dot(zOld, row.Normal);
                    rj[n] = j;
                    w[n] = Skips(ch, row) ? 0f : p.HingeWeight * row.HingeScale;
                    n++;
                }
                var zCur = zOld;
                for (int it = 0; it < 16; it++)
                {
                    double gx = 2.0 * ch.Weight * zCur.X;
                    double gy = 2.0 * ch.Weight * zCur.Y;
                    double L  = 2.0 * ch.Weight;
                    for (int q = 0; q < n; q++)
                    {
                        float wq = w[q];
                        if (wq == 0f) continue;
                        var nrm = p.Rows[rj[q]].Normal;
                        float aq = a[q];
                        double s = (double)b[q] - (double)aq * ((double)zCur.X * nrm.X + (double)zCur.Y * nrm.Y);
                        if (s > 0.0)
                        {
                            double w2a = 2.0 * wq * aq;
                            gx -= w2a * s * nrm.X;
                            gy -= w2a * s * nrm.Y;
                            L  += w2a * aq;
                        }
                    }
                    if (L <= 0.0) break;
                    var step = new Vector2((float)(zCur.X - gx / L), (float)(zCur.Y - gy / L));
                    var zNext = Project(ch, k, p.CoastVel[k], otherVy, step, p.Dt);
                    if ((zNext - zCur).LengthSquared() < 1e-12f) { zCur = zNext; break; }
                    zCur = zNext;
                }
                z[i] = zCur;
                float deltaDvY = zCur.Y * scale - oldDvY;
                if (deltaDvY != 0f) for (int t = k; t < H; t++) cumVy[t] += deltaDvY;
                for (int q = 0; q < n; q++)
                    slack[rj[q]] = b[q] - a[q] * Vector2.Dot(zCur, p.Rows[rj[q]].Normal);
            }
        }
    }

    // Paired opposing unilateral derivative: wPos for λ >= 0, wNeg for λ < 0.
    // Continuous and strictly monotone increasing across λ = 0. Double accumulation
    // keeps row summation order bit-for-bit mirror-symmetric.
    private static float DerivPair(float lam, float wPos, float wNeg, ReadOnlySpan<float> a,
                                   ReadOnlySpan<float> b, ReadOnlySpan<float> w, int n)
    {
        double wt = lam >= 0f ? wPos : wNeg;
        double d = 2.0 * wt * lam;
        for (int q = 0; q < n; q++)
        {
            float wq = w[q];
            if (wq == 0f) continue;
            double s = (double)b[q] - (double)a[q] * lam;
            if (s > 0.0) d -= 2.0 * wq * a[q] * s;
        }
        return (float)d;
    }

    private static void DerivAndSlopePair(float lam, float wPos, float wNeg, ReadOnlySpan<float> a,
                                          ReadOnlySpan<float> b, ReadOnlySpan<float> w, int n,
                                          out float d, out float dd)
    {
        double wt = lam >= 0f ? wPos : wNeg;
        double dAcc = 2.0 * wt * lam;
        double ddAcc = 2.0 * wt;
        for (int q = 0; q < n; q++)
        {
            float wq = w[q];
            if (wq == 0f) continue;
            double aq = a[q];
            double s = (double)b[q] - aq * lam;
            if (s > 0.0)
            {
                double wa2 = 2.0 * wq * aq;
                dAcc  -= wa2 * s;
                ddAcc += wa2 * aq;
            }
        }
        d  = (float)dAcc;
        dd = (float)ddAcc;
    }

    // d/dλ of Σ w_j·max(0, b_j − a_j λ)² + weight·λ² — monotone increasing.
    private static float Deriv(float lam, float weight, ReadOnlySpan<float> a, ReadOnlySpan<float> b,
                               ReadOnlySpan<float> w, int n)
    {
        float d = 2f * weight * lam;
        for (int q = 0; q < n; q++)
        {
            float wq = w[q];
            if (wq == 0f) continue;
            float s = b[q] - a[q] * lam;
            if (s > 0f) d -= 2f * wq * a[q] * s;
        }
        return d;
    }

    // Evaluates both f'(lam) and piecewise-constant f''(lam) in one pass for safeguarded Newton.
    private static void DerivAndSlope(float lam, float weight, ReadOnlySpan<float> a, ReadOnlySpan<float> b,
                                      ReadOnlySpan<float> w, int n, out float d, out float dd)
    {
        d = 2f * weight * lam;
        dd = 2f * weight;
        for (int q = 0; q < n; q++)
        {
            float wq = w[q];
            if (wq == 0f) continue;
            float aq = a[q];
            float s = b[q] - aq * lam;
            if (s > 0f)
            {
                float wa2 = 2f * wq * aq;
                d  -= wa2 * s;
                dd += wa2 * aq;
            }
        }
    }

    // |n̂ · axis| for axis-only channels (the row's true coupling to the
    // variable); 1 for free 2D channels (Redirect).
    private static float AxisFactor(in ChannelDef ch, Vector2 normal)
        => ch.AxisOnly ? MathF.Abs(Vector2.Dot(ch.Axis, normal)) : 1f;

    // Table-backed Lever for the solve's hot loops.
    private static float Lev(int kind, int rowTick, int k,
                             ReadOnlySpan<float> levV, ReadOnlySpan<float> levF)
        => kind == (int)LeverKind.VelocityUpdate ? levV[rowTick - k] : levF[rowTick - k];

    private static void ComputeRowSlacks(CorrectionProblem p, Vector2[] z, Span<float> slack)
    {
        int H = p.H, C = p.ChannelCount, R = p.RowCount;
        float dt = p.Dt;
        Span<double> dvX  = stackalloc double[BallisticPredictor.MaxHorizon];
        Span<double> dvY  = stackalloc double[BallisticPredictor.MaxHorizon];
        Span<Vector2> disp = stackalloc Vector2[BallisticPredictor.MaxHorizon];
        for (int k = 0; k < H; k++) { dvX[k] = 0.0; dvY[k] = 0.0; }
        for (int c = 0; c < C; c++)
        {
            var ch = p.Channels[c];
            bool isForce = ch.Lever == LeverKind.Force;
            int baseIdx = c * H;
            for (int k = 0; k < H; k++)
            {
                if (!Active(ch, k)) continue;
                var zk = z[baseIdx + k];
                dvX[k] += isForce ? (double)zk.X * dt : zk.X;
                dvY[k] += isForce ? (double)zk.Y * dt : zk.Y;
            }
        }
        Vector2 cumV = Vector2.Zero, cumP = Vector2.Zero;
        for (int T = 0; T < H; T++)
        {
            cumV += new Vector2((float)dvX[T], (float)dvY[T]);
            cumP += cumV * dt;
            disp[T] = cumP;
        }
        for (int j = 0; j < R; j++)
        {
            var row = p.Rows[j];
            Vector2 d = row.Tick < H ? disp[row.Tick] : disp[H - 1] + cumV * ((row.Tick - (H - 1)) * dt);
            slack[j] = row.Depth - Vector2.Dot(d, row.Normal);
        }
    }

    // Remaining violation of row j under the linear dynamics map.
    public static float RowSlack(CorrectionProblem p, Vector2[] z, int j)
    {
        var row = p.Rows[j];
        float achieved = 0f;
        for (int c = 0; c < p.ChannelCount; c++)
        {
            var ch = p.Channels[c];
            int kMax = Math.Min(row.Tick, p.H - 1);
            for (int k = 0; k <= kMax; k++)
            {
                if (!Active(ch, k)) continue;
                achieved += Lever(ch.Lever, row.Tick, k, p.Dt)
                          * Vector2.Dot(z[c * p.H + k], row.Normal);
            }
        }
        return row.Depth - achieved;
    }

    // Refusal residual counts HARD rows only (HingeScale ≥ 1): soft support rows
    // are intentionally violated during ducks and must not trip the gate.
    public static float ComputeResidual(CorrectionProblem p, Vector2[] z)
    {
        int R = p.RowCount;
        if (R <= 0 || p.H <= 0) return 0f;
        Span<float> slack = stackalloc float[ClearanceConstraintBuilder.MaxEvents];
        ComputeRowSlacks(p, z, slack);
        float r = 0f;
        for (int j = 0; j < R; j++)
        {
            if (p.Rows[j].HingeScale < 1f) continue;
            if (slack[j] > r) r = slack[j];
        }
        return r;
    }

    private static float Lever(LeverKind kind, int rowTick, int k, float dt)
    {
        float steps = (rowTick - k + 1) * dt;
        return kind == LeverKind.VelocityUpdate ? steps : steps * dt;
    }

    // Closed-form projection onto the channel's admissible set.
    private static Vector2 Project(in ChannelDef ch, int k, Vector2 coastVel, Vector2 v, float dt)
        => Project(ch, k, coastVel, coastVel.Y, v, dt);

    private static Vector2 Project(in ChannelDef ch, int k, Vector2 coastVel, float riseRefVy, Vector2 v, float dt)
    {
        if (ch.Redirect)
        {
            // The disc may be parametrized as a VelocityUpdate (z = Δv) or as
            // a Force (z = Δv/dt): the same admissible set, projected in Δv
            // space. The force form keeps the channel's lever commensurate
            // with the force channels' — a Δv lever is 1/dt (60×) larger and
            // inflates every variable's Gershgorin step bound wherever the
            // disc is active (the lattice tracker, where it is active on all
            // near ticks, saw the legs and drive starve to ~1% of their caps).
            bool asForce = ch.Lever == LeverKind.Force;
            if (asForce) v *= dt;
            // Thales disc: ‖z + v̂/2‖ ≤ ‖v̂‖/2 — encodes speed-never-added,
            // positive-dot-product, ≤90°/tick, all for free.
            var center = -coastVel * 0.5f;
            float radius = coastVel.Length() * 0.5f;
            var d = v - center;
            float len = d.Length();
            var z = len <= radius ? v : (len > 0f ? center + d * (radius / len) : center);
            // Forward bound: clamp only engages when v′·axis exceeds both the
            // coast forward speed and the cap, so it moves v′ toward the disc
            // center's forward component — the result stays inside the disc
            // (still speed-non-increasing), just no longer forward-growing.
            if (ch.ForwardCap > 0f)
            {
                float fwd = Vector2.Dot(coastVel + z, ch.ForwardAxis);
                float bound = MathF.Max(Vector2.Dot(coastVel, ch.ForwardAxis), ch.ForwardCap);
                if (fwd > bound) z -= (fwd - bound) * ch.ForwardAxis;
            }
            z = ClampRise(ch, z, riseRefVy, dt: 1f);   // already in Δv space here
            // Bounded plant: ‖z‖ ≤ Cap·dt. The disc is convex and contains 0,
            // so shrinking z toward 0 keeps it admissible — the clipped point
            // is in both sets (not the nearest point of the intersection,
            // which is fine for the projected iteration).
            if (ch.Cap > 0f)
            {
                float zc = ch.Cap * dt, zl = z.Length();
                if (zl > zc) z *= zc / zl;
            }
            return asForce ? z / dt : z;
        }

        float cap = CapAt(ch, k);
        if (ch.AxisOnly)
        {
            float lam = Vector2.Dot(v, ch.Axis);
            lam = ch.Unilateral ? Math.Clamp(lam, 0f, cap) : Math.Clamp(lam, -cap, cap);
            return ClampRise(ch, lam * ch.Axis, riseRefVy, dt);
        }

        float vlen = v.Length();
        if (vlen > cap) v = vlen > 0f ? v * (cap / vlen) : v;
        return ClampRise(ch, v, riseRefVy, dt);
    }

    // ChannelDef.RiseCap: trim whatever part of z would leave the body rising
    // past max(ref rise, cap). Applied in Δv space so a force lever and a
    // velocity lever obey one rule — a lift that would push past the ceiling
    // is shortened, a deflection that would rotate speed up past it is rotated
    // back down. Like the forward bound it is an approximate projection (it
    // can leave the disc's boundary); the projected iteration tolerates that.
    // The largest λ an UPWARD-pointing axis channel may spend at this tick
    // before the body would rise past max(ref rise, RiseCap) — the cap form
    // of ClampRise, for the exact coordinate sweep (which sets λ directly and
    // so must see the ceiling as part of its box, not as a later projection).
    // A channel with no upward component is unbounded by it.
    private static float RiseHeadroom(in ChannelDef ch, float riseRefVy, float dt)
    {
        if (ch.RiseCap <= 0f) return float.MaxValue;
        float up = -ch.Axis.Y;                      // y-down: up is −y
        if (up <= 0f) return float.MaxValue;
        float scale = ch.Lever == LeverKind.Force ? dt : 1f;
        if (scale <= 0f) return float.MaxValue;
        float refRise = -riseRefVy;
        float bound = MathF.Max(refRise, ch.RiseCap);
        return MathF.Max(0f, (bound - refRise) / (scale * up));
    }

    private static Vector2 ClampRise(in ChannelDef ch, Vector2 z, float riseRefVy, float dt)
    {
        if (ch.RiseCap <= 0f) return z;
        float scale = ch.Lever == LeverKind.Force ? dt : 1f;   // z → Δv
        float rise  = -(riseRefVy + z.Y * scale);              // y-down: up is −y
        float bound = MathF.Max(-riseRefVy, ch.RiseCap);
        if (rise > bound && scale > 0f) z.Y += (rise - bound) / scale;
        return z;
    }
}
