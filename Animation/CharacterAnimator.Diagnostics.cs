using System;
using Microsoft.Xna.Framework;

namespace MTile;

// DIAGNOSTICS — test hooks and tuning instrumentation only; nothing here runs on the
// game's per-frame path. Split out of CharacterAnimator.cs for legibility (the partial
// keeps full private access to the solve state):
//   MaxJacobianError   — the FD-vs-analytic Jacobian oracle (the headline solver test)
//   SolveScaleReport   — gradient/column magnitudes the weight tiers are tuned from
//   SolvedBoneTipWorld — where the solver actually placed a bone tip (incl. the d offset)
//   AimAngleError      — how far off the aim re-target landed
public sealed partial class CharacterAnimator
{
    // TEST HOOK: the largest absolute discrepancy between the analytic cadence Jacobian
    // (CadenceJacobian) and a central finite difference of CadenceResiduals, evaluated at
    // the live solve point of the last frame. ~0 confirms every analytic column. Returns
    // -1 when no cadence solve ran this frame (flight / non-locomotion, no pins).
    internal float MaxJacobianError()
    {
        if (!_haveCorr || _ls == null) return -1f;
        int bones = _skeleton.Count;
        int n = IdxTheta0 + bones;

        // The body may be far from the world origin (it has walked many units), so a residual
        // tip.x − target.x is a tiny difference of large coordinates and a float32 finite
        // difference of tip.x loses it to catastrophic cancellation. The Jacobian is
        // translation-invariant, so shift the whole solve to the origin (zero the root
        // translation; subtract it from each captured target) for the oracle, then restore.
        var p = _problem;
        float ox = p.Body.X, oy = p.Body.Y;
        var savedBody = p.Body;
        var savedRoot = p.Root;
        p.Body = Vector2.Zero;
        p.Root = SolveForward.RootAt(p, p.FrozenT);
        ShiftTargets(p, -ox, -oy);

        var x = new float[n];
        Array.Copy(_solveVars, x, n);
        int m = CompositeRowLayout(x, n, out int npStart, out int npCount, out _);
        var blockRows = BlockRows(x, n);     // row → block, for the per-block attribution (DbgWorstBlock)
        var anal = new float[m * n];
        SolveObjective.Jacobian(_problem, _eval, x, anal, n);

        var rp = new float[m];
        var rm = new float[m];

        var skipRow = new bool[m];
        const float kneeBand = 0.5f;   // > any single-column FD tip displacement (lever × h)
        if (npCount > 0)
            for (int i = 0; i < npCount; i++)
            {
                int b = p.SurfaceBonesFrozen ? p.SurfaceBones[i] : i;
                Vector2 tip = _eval.Pose.WorldOf(b).Translation;
                var q = new Vector2(tip.X + x[IdxDx], tip.Y + x[IdxDy]);
                if (NoPenetrationConstraint.NearKink(p, b, q, kneeBand)) skipRow[npStart + i] = true;
            }

        float worst = 0f;
        const float h = 1e-2f;
        for (int j = 0; j < n; j++)
        {
            float save = x[j];
            x[j] = save + h; SolveObjective.Residuals(_problem, _eval, x, rp);
            x[j] = save - h; SolveObjective.Residuals(_problem, _eval, x, rm);
            x[j] = save;
            for (int i = 0; i < m; i++)
            {
                if (skipRow[i]) continue;   // no-pen row at its activation knee — FD oracle is mute here
                float a  = anal[i * n + j];
                float fd = (rp[i] - rm[i]) / (2f * h);
                float e = MathF.Abs(fd - a) / (1f + MathF.Abs(a));
                if (e > worst) { worst = e; DbgWorstCol = j; DbgWorstRow = i; DbgFd = fd; DbgAnal = a; DbgWorstBlock = BlockNameAt(blockRows, i); }
            }
        }

        p.Body = savedBody;                // restore the shifted problem
        p.Root = savedRoot;
        ShiftTargets(p, ox, oy);
        return worst;
    }
    internal int DbgWorstCol, DbgWorstRow; internal float DbgFd, DbgAnal;
    internal string DbgWorstBlock;   // the block owning DbgWorstRow — the oracle's per-block attribution

    // Translate the frozen problem's world targets (contacts, swing targets, pins, surfaces) by
    // (dx, dy): the oracle's origin shift and its undo.
    private static void ShiftTargets(SolveProblem p, float dx, float dy)
    {
        for (int i = 0; i < p.Contacts.Count; i++)
        { var c = p.Contacts[i]; c.Target = new Vector2(c.Target.X + dx, c.Target.Y + dy); p.Contacts[i] = c; }
        for (int i = 0; i < p.Swings.Count; i++)
        { var s = p.Swings[i]; p.Swings[i] = (s.Bone, new Vector2(s.Target.X + dx, s.Target.Y + dy)); }
        for (int i = 0; i < p.Pins.Count; i++)
        { var pn = p.Pins[i]; p.Pins[i] = (pn.Bone, new Vector2(pn.Target.X + dx, pn.Target.Y + dy)); }
        for (int i = 0; i < p.Surfaces.Count; i++)
        {
            var sf = p.Surfaces[i];
            p.Surfaces[i] = new SolverSurface(new Vector2(sf.Point.X + dx, sf.Point.Y + dy),
                sf.Normal, sf.Margin, sf.BoneMask, sf.HalfLength, sf.ExtLo, sf.ExtHi);
        }
    }

    // DIAGNOSTIC (tests/tuning only): at the last frame's solve point, report the magnitudes
    // that set the weight tiers (§11.4) — the relative gradient/column scales the priors must
    // balance, plus the solved values and the pin reach error. The weights are chosen from
    // THIS, not from first principles. Returns "(no solve)" on a frame where no LM solve ran.
    //
    // For each solve variable v, ‖J[:,v]‖ over the GEOMETRIC rows (contacts + pins) measures how
    // strongly v moves the pinned points — i.e. its natural gradient scale. Δθ is reported as the
    // max over bones (and which bone). Also: the cost gradient g=Jᵀr per block, the solved
    // Δφ/δ/max|Δθ|, and ‖tip − target‖ for each pin (did the hard pin actually reach?).
    internal string SolveScaleReport()
    {
        if (!_haveCorr || _ls == null) return "(no solve)";
        int bones = _skeleton.Count, n = IdxTheta0 + bones;

        var x = new float[n];
        Array.Copy(_solveVars, x, n);
        // geom = rows before the prior tail (contacts + pins + no-pen + aim + contributed).
        int m = CompositeRowLayout(x, n, out int npStart, out int npCount, out int geom);
        var jac = new float[m * n];          // zeroed by fresh alloc; CadenceJacobian fills it
        SolveObjective.Jacobian(_problem, _eval,x, jac, n);          // also leaves _scratch world at the solved x
        var r = new float[m];
        SolveObjective.Residuals(_problem, _eval,x, r);

        // Column L2 norms over the geometric rows only (the FK-coupled sensitivity).
        float ColNorm(int v) { float s = 0f; for (int i = 0; i < geom; i++) { float e = jac[i * n + v]; s += e * e; } return MathF.Sqrt(s); }
        float gradDy = 0f, gradTh = 0f;
        for (int i = 0; i < m; i++) gradDy += jac[i * n + IdxDy] * r[i];
        float colTheMax = 0f; int colTheBone = -1;
        for (int b = 0; b < bones; b++) { float c = ColNorm(IdxTheta0 + b); if (c > colTheMax) { colTheMax = c; colTheBone = b; } float g = 0f; for (int i = 0; i < m; i++) g += jac[i * n + IdxTheta0 + b] * r[i]; gradTh = MathF.Max(gradTh, MathF.Abs(g)); }

        float maxTheta = 0f; int maxThetaBone = -1;
        for (int b = 0; b < bones; b++) { float a = MathF.Abs(_solveVars[IdxTheta0 + b]); if (a > maxTheta) { maxTheta = a; maxThetaBone = b; } }

        var sb = new System.Text.StringBuilder();
        sb.Append($"contacts={_contacts.Count} pins={_frame.Pins.Count} surfaces={_frame.Surfaces.Count}  |  ");
        sb.Append($"colNorm δ={ColNorm(IdxDy),6:0.000} Δθmax={colTheMax,6:0.000}({Name(colTheBone)})  |  ");
        sb.Append($"grad δ={gradDy,7:0.000} Δθ={gradTh,7:0.000}  |  ");
        sb.Append($"solved δ={_solveVars[IdxDy],6:0.00} dx={_solveVars[IdxDx],5:0.00} |Δθ|max={maxTheta,5:0.000}({Name(maxThetaBone)})");
        for (int i = 0; i < _frame.Pins.Count; i++)
        {
            var (bone, target) = _frame.Pins[i];
            Vector2 tip = _eval.Pose.WorldOf(bone).Translation;
            tip.X += _solveVars[IdxDx]; tip.Y += _solveVars[IdxDy];
            sb.Append($"  | pin[{Name(bone)}] reach={(tip - target).Length(),5:0.00}px");
        }
        if (_frame.Surfaces.Count > 0)
        {
            // Largest residual remaining over the no-penetration rows (= worst √w·shaped potential
            // the solve couldn't push out). The rows sit right after contacts+pins in `r`.
            float maxPen = 0f;
            for (int i = npStart; i < npStart + npCount && i < m; i++) maxPen = MathF.Max(maxPen, MathF.Abs(r[i]));
            sb.Append($"  | nopen maxResid={maxPen,5:0.00}");
        }
        if (_aim.Active)
        {
            // The solved aim vector vs the target û* — the angle error left after the solve.
            Vector2 v = _eval.Pose.WorldOf(_problem.AimBoneR).Translation - _eval.Pose.WorldOf(_problem.AimBoneL).Translation;
            float ang = MathF.Atan2(v.X * _problem.AimTarget.Y - v.Y * _problem.AimTarget.X, v.X * _problem.AimTarget.X + v.Y * _problem.AimTarget.Y);
            sb.Append($"  | aim errDeg={ang * 180f / MathF.PI,6:0.0}");
        }
        return sb.ToString();

        string Name(int b) => b >= 0 && b < bones ? _skeleton.Bones[b].Name : "-";
    }

    // DIAGNOSTIC (tests/tuning): the world far-tip of `bone` at the accepted solve point of the
    // last frame, including the body offset d = (d.x, δ) — i.e. where the solver actually placed
    // that tip. Rebuilds the pose at _solveVars under the last solve root. Vector2.Zero if no solve ran.
    internal Vector2 SolvedBoneTipWorld(int bone)
    {
        if (!_haveCorr) return Vector2.Zero;
        SolveForward.Run(_problem, _solveVars.AsSpan(0, IdxTheta0 + _skeleton.Count), _eval);
        Vector2 tip = _eval.Pose.WorldOf(bone).Translation;
        tip.X += _solveVars[IdxDx];
        tip.Y += _solveVars[IdxDy];
        return tip;
    }

    // TEST/DIAGNOSTIC: the signed angle (radians) between the solved aim vector (right hand − left
    // hand at the accepted solve point) and the frozen target û* — i.e. how far off the re-aim
    // landed. ~0 means the aim constraint reached its target. NaN when no aim solve ran this frame.
    internal float AimAngleError()
    {
        if (!_haveCorr || !_aim.Active) return float.NaN;
        Vector2 v = SolvedBoneTipWorld(_problem.AimBoneR) - SolvedBoneTipWorld(_problem.AimBoneL);   // δ cancels in the difference
        Vector2 u = _problem.AimTarget;
        return MathF.Atan2(v.X * u.Y - v.Y * u.X, v.X * u.X + v.Y * u.Y);
    }

    // A per-frame snapshot of the solve for external inspection tools (the offline take
    // viewer draws these as overlays: contact markers scaled by weight, pin targets,
    // no-pen surfaces, the solved offsets). Everything is copied out — safe to hold
    // across frames while the animator keeps running.
    public sealed class AnimFrameDebug
    {
        public struct ContactDbg { public string Bone; public Vector2 Target; public float Weight; }
        public struct PinDbg     { public string Bone; public Vector2 Target; }
        // Planner-owned feet (Rule B's support owner + reason; chunk 6's replan events).
        public struct FootDbg    { public string Bone; public FootPlanState State; public StepReject Reject;
                                   public StepReplan Replan; public int Replans; public Vector2 Target, Landing; public bool HasSupport; }

        public bool         Solved;          // an LM solve ran this frame (offsets/Δθ valid)
        public string       Clip;            // locomotion clip of the solve (null when none)
        public float        Phase;           // entry phase φ of the solve
        public float        DPhi, Dy, Dx;    // solved Δφ, δ (vertical), d.x (horizontal)
        public float        MaxDTheta;       // largest |Δθ| over bones
        public string       MaxDThetaBone;
        public ContactDbg[] Contacts;        // planted contacts with their FROZEN solve weights
        public PinDbg[]     Pins;            // external fixed-point pins
        public FootDbg[]    Feet;            // step-planner plans this frame (empty when not planning)
        public SolverSurface[] Surfaces;     // no-penetration faces
        public bool         AimActive;
        public Vector2      AimTarget;       // frozen û* of the aim row
        public float        AimErrDeg;       // solved aim error, degrees (0 when inactive)
    }

    // Work done by the LAST LM solve this animator ran (0/0/0 if it took a fast path).
    // Exposed for the perf harness: solve cost is driven by how many times the residual
    // function had to rebuild the pose, which is iterations plus trust-region retries —
    // a number nothing else surfaces. See LeastSquaresSolver's counter block.
    public (int Iterations, int ResidualEvals, int JacobianEvals) LastSolveWork
        => (_ls.LastIterations, _ls.LastResidualEvals, _ls.LastJacobianEvals);

    // Where the last solve's time went, in Stopwatch ticks. Requires
    // LeastSquaresSolver.ProfileCallbacks — zero otherwise.
    public (long Residual, long Jacobian, long Algebra) LastSolveTicks
        => (_ls.LastResidualTicks, _ls.LastJacobianTicks, _ls.LastAlgebraTicks);

    // Split the final cost by which constraint block produced it.
    //
    // LastSolveCost is a single number over rows carrying very different weights, so it says
    // "the solve got better" without saying WHAT got better — a numerical change that buys a
    // large cost reduction by satisfying a 4700-weight hard row is a different event from one
    // that buys the same reduction by relaxing a weight-4 pose prior. This re-evaluates the
    // residuals at the solved x and sums the squares per block, which is the only way to tell
    // those apart.
    //
    // Off by default: it costs one extra pose rebuild per frame, and it re-runs the forward pass,
    // so it must be called while the solver's final x is still the live pose state (i.e. from
    // inside the solve, not after Update has moved on). Diagnostics only.
    public static bool CaptureResidualBreakdown;
    public readonly System.Collections.Generic.List<(string Block, int Rows, float SumSq)>
        LastResidualBreakdown = new();

    // The raw solved offsets (world px) at capture time. Read here rather than through
    // VerticalOffset/HorizontalOffset, which gate on _haveCorr and so report zero once the
    // frame's correction has been consumed — that gate made the run scenarios read 0.000px
    // against a plainly nonzero ComOffset residual.
    public float LastSolveDy, LastSolveDx, LastSolveDphi;

    // Per-column diagonal of JᵀJ, decomposed by which constraint block contributed it.
    //
    // The question this exists to settle: is the ill-conditioning DIAGONAL (some columns
    // barely touched by anything, so their diagonal is tiny) or OFF-diagonal (columns
    // genuinely correlated)? Only the first is fixable by weights or by dropping variables.
    // The decomposition matters as much as the totals: a Δθ column whose diagonal comes
    // ENTIRELY from PosePrior + ThetaSmoothness is a bone no geometric constraint reached
    // this frame — a free variable held up by a weight-4 spring, which is exactly the shape
    // that produces a huge diagonal ratio.
    //
    // Filled alongside LastResidualBreakdown, same gate, same cost class (one Jacobian eval).
    public readonly System.Collections.Generic.List<(string Block, float[] ColSq)>
        LastColumnBreakdown = new();
    private float[] _bdJac;

    private void CaptureColumns(int n)
    {
        int nv = _solveVars.Length;
        _bdJac ??= new float[_maxResiduals * nv];
        LastColumnBreakdown.Clear();

        var x = _solveVars.AsSpan(0, n);
        SolveForward.Run(_problem, x, _eval);

        Array.Clear(_bdJac, 0, _maxResiduals * nv);
        int row = 0;
        foreach (var c in _problem.Blocks)
        {
            int k = c.Jacobian(_problem, _eval, x, _bdJac, nv, row);
            var colSq = new float[n];
            for (int i = row; i < row + k; i++)
                for (int a = 0; a < n; a++)
                {
                    float v = _bdJac[i * nv + a];
                    colSq[a] += v * v;
                }
            LastColumnBreakdown.Add((c.Name, colSq));
            row += k;
        }
    }

    private void CaptureBreakdown(int n)
    {
        if (!CaptureResidualBreakdown) return;
        CaptureColumns(n);
        LastResidualBreakdown.Clear();
        LastSolveDy = _solveVars[IdxDy];
        LastSolveDx = _solveVars[IdxDx];
        LastSolveDphi = 0f;
        var x = _solveVars.AsSpan(0, n);
        SolveForward.Run(_problem, x, _eval);
        var r = new float[_maxResiduals];
        int row = 0;
        foreach (var c in _problem.Blocks)
        {
            int k = c.Residuals(_problem, _eval, x, r.AsSpan(row));
            float s = 0f;
            for (int i = 0; i < k; i++) s += r[row + i] * r[row + i];
            LastResidualBreakdown.Add((c.Name, k, s));
            row += k;
        }
    }

    // Residual row count m of the last solve.
    // The active planted contacts after this frame's RefreshContacts (bone index, frozen
    // feathered weight, world target). Diagnostics / tests only.
    internal int ContactCount => _contacts.Count;
    internal (int Bone, float Weight, Vector2 Target) ContactAt(int i)
        => (_contacts[i].Bone, _contacts[i].Weight, _contacts[i].Target);

    public int LastSolveRows => _ls.LastRows;
    public float LastSolveCost => _ls.LastCost;
    public static float LastPivotRatio => LeastSquaresSolver.LastPivotRatio;
    public static float LastDiagRatio  => LeastSquaresSolver.LastDiagRatio;

    // Per-iteration cost of the last solve (index 0 = starting cost). Requires
    // LeastSquaresSolver.ProfileCallbacks.
    public ReadOnlySpan<float> LastSolveCostTrace => _ls.CostTrace.AsSpan(0, _ls.CostTraceCount);

    public AnimFrameDebug CaptureDebug()
    {
        var d = new AnimFrameDebug
        {
            Solved   = _haveCorr,
            Clip     = _problem.Clip?.Name,
            Phase    = _problem.Phi,
            Contacts = new AnimFrameDebug.ContactDbg[_contacts.Count],
            Pins     = new AnimFrameDebug.PinDbg[_frame.Pins.Count],
            Feet     = new AnimFrameDebug.FootDbg[Planner.FeetCount],
            Surfaces = _frame.Surfaces.ToArray(),
        };
        for (int i = 0; i < Planner.FeetCount; i++)
        {
            ref readonly var pl = ref Planner.Plans[i];
            d.Feet[i] = new AnimFrameDebug.FootDbg
            { Bone = BoneName(pl.Bone), State = pl.State, Reject = pl.Reject, Replan = pl.Replan, Replans = pl.Replans,
              Target = pl.Target, Landing = pl.Landing, HasSupport = pl.HasSupport };
        }
        for (int i = 0; i < _contacts.Count; i++)
            d.Contacts[i] = new AnimFrameDebug.ContactDbg
            { Bone = BoneName(_contacts[i].Bone), Target = _contacts[i].Target, Weight = _contacts[i].Weight };
        for (int i = 0; i < _frame.Pins.Count; i++)
            d.Pins[i] = new AnimFrameDebug.PinDbg
            { Bone = BoneName(_frame.Pins[i].Bone), Target = _frame.Pins[i].Target };

        if (_haveCorr)
        {
            d.DPhi = 0f;
            d.Dy   = _solveVars[IdxDy];
            d.Dx   = _solveVars[IdxDx];
            for (int b = 0; b < _skeleton.Count; b++)
            {
                float a = MathF.Abs(_solveVars[IdxTheta0 + b]);
                if (a > d.MaxDTheta) { d.MaxDTheta = a; d.MaxDThetaBone = BoneName(b); }
            }
            d.AimActive = _aim.Active;
            if (_aim.Active)
            {
                d.AimTarget = _problem.AimTarget;
                float err = AimAngleError();
                d.AimErrDeg = float.IsNaN(err) ? 0f : err * 180f / MathF.PI;
            }
        }
        return d;

        string BoneName(int b) => b >= 0 && b < _skeleton.Count ? _skeleton.Bones[b].Name : "?";
    }

    // Per-block row ranges of this frame's objective at x (diagnostics only — allocates): one
    // forward pass, then each block's residual count in list order. Leaves _eval at the pose for x.
    private (string Name, int Start, int Count)[] BlockRows(float[] x, int n)
    {
        var xs = new ReadOnlySpan<float>(x, 0, n);
        SolveForward.Run(_problem, xs, _eval);
        var tmp = new float[_maxResiduals];
        var blocks = _problem.Blocks;
        var rows = new (string, int, int)[blocks.Count];
        int m = 0;
        for (int k = 0; k < blocks.Count; k++)
        {
            int cnt = blocks[k].Residuals(_problem, _eval, xs, tmp.AsSpan(m));
            rows[k] = (blocks[k].Name, m, cnt);
            m += cnt;
        }
        return rows;
    }

    private static string BlockNameAt((string Name, int Start, int Count)[] rows, int row)
    {
        foreach (var b in rows) if (row >= b.Start && row < b.Start + b.Count) return b.Name;
        return "?";
    }

    // Row layout of this frame's composite objective (diagnostics only — allocates): the
    // offsets the oracle/report need, off BlockRows. Replaces the old hand-maintained row
    // arithmetic, which had to be kept in sync in three places and breaks the moment a move
    // driver contributes a constraint block.
    //   npStart/npCount — the NoPenetrationConstraint block (knee-skip + maxResid report)
    //   geomRows        — rows before the prior tail (= offset of ComOffsetConstraint)
    private int CompositeRowLayout(float[] x, int n, out int npStart, out int npCount, out int geomRows)
    {
        var rows = BlockRows(x, n);
        var blocks = _problem.Blocks;
        int m = 0; npStart = 0; npCount = 0; geomRows = -1;
        for (int k = 0; k < rows.Length; k++)
        {
            var c = blocks[k];
            if (c is ComOffsetConstraint && geomRows < 0) geomRows = rows[k].Start;
            if (c is NoPenetrationConstraint) { npStart = rows[k].Start; npCount = rows[k].Count; }
            m = rows[k].Start + rows[k].Count;
        }
        if (geomRows < 0) geomRows = m;
        return m;
    }
}
