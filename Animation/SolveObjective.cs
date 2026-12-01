using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The solve's FORWARD PASS (workplan chunk 1.5): apply the candidate Δθ onto the frozen
// composed base pose `p.BasePose` and run forward kinematics under `p.Root`. Clip sampling
// and overlay composition happen ONCE in CharacterAnimator.FreezeProblem because phase is
// fixed for the duration of a solve (GaitTiming owns phase).
public static class SolveForward
{
    public static void Run(SolveProblem p, ReadOnlySpan<float> x, PoseEval e)
    {
        var src = p.BasePose.Local;
        var dst = e.Pose.Local;
        int bones = p.Skeleton.Count;
        // Δθ is applied onto the COMPOSED pose, not the base — so the IK correction survives an
        // overlay that fully owns a bone (a vault hand owned by the ClimbHands overlay).
        for (int i = 0; i < bones; i++)
        {
            var local = src[i];
            local.Rotation += x[SolveProblem.IdxTheta0 + i];
            dst[i] = local;
        }
        e.T    = p.FrozenT;
        e.Root = p.Root;
        e.Pose.ComputeWorld(e.Root);
    }

    // The rig root for this solve at normalized time t — the draw's placement contract
    // (BodyPath.RootOffset: body − facingAndScale(c(t))), minus the solved d the rows add
    // residual-side. A clip with no anchor hangs the root at the bare body position.
    public static Affine2 RootAt(SolveProblem p, float t)
    {
        Vector2 pos = p.Body;
        if (BodyPath.TrySampleAnchor(p.Clip, t, out var c, out _)) pos += BodyPath.RootOffset(c, p.Dir, p.Scale);
        return Affine2.FromTRS(pos, 0f, new Vector2(p.Dir * p.Scale, p.Scale));
    }
}

// The COMPOSITE OBJECTIVE (§11.3) over the problem's block list: one shared forward pass, then
// each block emits its rows in list order. These two are what the LM core is handed (through
// the animator's closures over its problem + eval), and the reusable point-Jacobian primitive
// every geometric block's Jacobian is built from.
public static class SolveObjective
{
    public static int Residuals(SolveProblem p, PoseEval e, ReadOnlySpan<float> x, Span<float> r)
    {
        SolveForward.Run(p, x, e);
        int row = 0;
        foreach (var c in p.Blocks) row += c.Residuals(p, e, x, r.Slice(row));
        return row;
    }

    public static void Jacobian(SolveProblem p, PoseEval e, ReadOnlySpan<float> x, Span<float> jac, int stride)
    {
        SolveForward.Run(p, x, e);
        int row = 0;
        foreach (var c in p.Blocks) row += c.Jacobian(p, e, x, jac, stride, row);
    }

    // The one reusable gradient primitive (§11.2): the sensitivity of a world point `pt` on
    // bone `bone` to the solve variables, written into colX[v]/colY[v] (x/y component of
    // ∂pt/∂x_v). Every geometric block's Jacobian is (∂r/∂pt)·this. Covers the FK-driven channels:
    //   ∂p/∂Δθ_j = Lever(j, p)   for each ancestor j of `bone` (post-compose → unattenuated).
    // d = (d.x, δ) is residual-side (tip + d), so colX/Y[IdxDx/IdxDy] stay 0 and the blocks
    // that use d add those columns themselves.
    public static void PointJacobianColumns(SolveProblem p, PoseEval e, int bone, Vector2 pt,
                                            Span<float> colX, Span<float> colY)
    {
        colX.Clear(); colY.Clear();
        var bones = p.Skeleton.Bones;
        for (int j = bone; j >= 0; j = bones[j].Parent)
        {
            int par = bones[j].Parent;
            // R·T·S: θ_j is the OUTERMOST factor of L_j (world[j] = world[par]·R(θ_j)·T·S), so it
            // pivots about world[par]'s origin (the PARENT's joint) and acts in the parent's
            // linear frame A_p.
            Affine2 wp = par < 0 ? e.Root : e.Pose.WorldOf(par);           // A_p: parent linear frame
            Vector2 lev = Lever(wp, wp.Translation, pt);                  // ∂p/∂θ_j (exact; facing flip + scale)
            colX[SolveProblem.IdxTheta0 + j] = lev.X;
            colY[SolveProblem.IdxTheta0 + j] = lev.Y;
        }
    }

    // The 2D rotation lever arm ∂p/∂θ for a joint whose rotation acts in the linear frame `wp`
    // (its parent's world transform) and pivots about `pivot` (under R·T·S, the parent's joint =
    // wp.Translation), evaluated at world point `p`. Exactly A·J·A⁻¹·(p − pivot) where A is wp's linear part
    // and J the 90° rotation — correct under the facing-flip reflection and any scale/squash
    // (reduces to the bare perp(p − pivot) when A is a pure rotation). Returns 0 if wp is singular.
    public static Vector2 Lever(in Affine2 wp, Vector2 pivot, Vector2 p)
    {
        float dx = p.X - pivot.X, dy = p.Y - pivot.Y;
        float det = wp.M11 * wp.M22 - wp.M12 * wp.M21;
        if (MathF.Abs(det) < 1e-12f) return Vector2.Zero;
        float inv = 1f / det;
        float wx = ( wp.M22 * dx - wp.M12 * dy) * inv;     // A⁻¹·(p − o)
        float wy = (-wp.M21 * dx + wp.M11 * dy) * inv;
        float jx = -wy, jy = wx;                            // J·(…)
        return new Vector2(wp.M11 * jx + wp.M12 * jy, wp.M21 * jx + wp.M22 * jy);   // A·(…)
    }
}
