using Microsoft.Xna.Framework;
using static MTile.SolveProblem;

namespace MTile.Tests.ClipSlice;

// Test-side adapter for the existing public solver. Reproduce the cadence
// priors and bounds here so parity compares two independent problem assemblies.
internal sealed class PoseFit
{
    public readonly SolveProblem Problem;
    public readonly SkeletonPose Output;
    public Vector2 Root { get; private set; }
    public int Solves { get; private set; }
    private readonly LeastSquaresSolver _lm;
    private readonly LeastSquaresSolver.ResidualFn _residual;
    private readonly LeastSquaresSolver.JacobianFn _jacobian;
    private readonly float[] _x, _lo, _hi, _prev;
    private bool _started;

    public PoseFit(Skeleton rig)
    {
        var p = Problem = new SolveProblem(rig)
        {
            Scale = Game1.SkeletonScale, Cfg = new AnimSolverConfig(), WrapPhase = true,
            IsCore = new bool[rig.Count], LambdaSmooth = new float[rig.Count]
        };
        var reach = new float[rig.Count];
        for (int i = 0; i < rig.Count; i++)
        {
            var b = rig.Bones[i];
            reach[i] = b.Length + (b.Parent < 0 ? 0 : reach[b.Parent]);
            p.IsCore[i] = b.Name is "hip" or "chest" or "head";
        }
        p.InvCharLen = 1f / (reach.Max() * p.Scale);
        p.Blocks.AddRange(new ISolveConstraint[] {
            new PlantedContactsConstraint(), new SwingTargetConstraint(), new FixedPointConstraint(),
            new NoPenetrationConstraint(), new ComOffsetConstraint(), new PosePriorConstraint(),
            new ThetaSmoothnessConstraint()
        });
        _lm = new LeastSquaresSolver(p.Vars + 2, 3 * rig.Count + 2 * StepPlanner.MaxFeet + 2 * MaxPins + 4);
        var eval = new PoseEval(rig, p.Vars + 2);
        _residual = (x, r) => SolveObjective.Residuals(p, eval, x, r);
        _jacobian = (x, j, stride) => SolveObjective.Jacobian(p, eval, x, j, stride);
        _x = new float[p.Vars]; _lo = new float[p.Vars]; _hi = new float[p.Vars];
        _prev = new float[rig.Count];
        Output = rig.CreatePose();
    }

    public void Solve(in CharacterAnimSample s, SkeletonPose entry, float[] snap)
    {
        var p = Problem;
        var cfg = p.Cfg;
        p.Body = s.Position;
        p.Dir = s.Facing;
        p.Root = SolveForward.RootAt(p, p.FrozenT);
        p.Surfaces.Clear();
        int mask = 0;
        if (s.Surfaces != null)
        {
            int count = s.SurfaceCount < 0 ? s.Surfaces.Length : s.SurfaceCount;
            for (int i = 0; i < Math.Min(MaxSurfaces, count); i++)
            {
                p.Surfaces.Add(s.Surfaces[i]);
                mask |= s.Surfaces[i].BoneMask;
            }
        }
        p.SurfaceBonesFrozen = true;
        p.SurfaceBoneCount = 0;
        Array.Clear(_x);
        _hi[IdxDy] = cfg.VertOffsetLimit; _lo[IdxDy] = -_hi[IdxDy];
        _hi[IdxDx] = cfg.HorizOffsetLimit; _lo[IdxDx] = -_hi[IdxDx];
        p.EaseBase = 1f - MathF.Exp(-20f * s.Dt);
        for (int i = 0; i < Output.Count; i++)
        {
            if (((mask >> i) & 1) != 0) p.SurfaceBones[p.SurfaceBoneCount++] = i;
            float ease = snap[i] > 0 ? 1f - MathF.Exp(-(20f + 70f * snap[i]) * s.Dt) : p.EaseBase;
            float prior = p.IsCore[i] ? cfg.CorePosePrior : cfg.LimbPosePrior;
            p.LambdaSmooth[i] = prior * (1f - ease) / ease;
            var local = p.BasePose.Local[i];
            if (_started)
            {
                float prev = Output.Local[i].Translation.X;
                p.BasePose.Local[i] = new BoneTransform(
                    new Vector2(prev + ease * (local.Translation.X - prev), local.Translation.Y),
                    local.Rotation, local.Scale);
                p.SmoothTarget[i] = MathHelper.WrapAngle(_prev[i] - entry.Local[i].Rotation);
            }
            int v = IdxTheta0 + i;
            _lo[v] = -cfg.AngleCorrLimit; _hi[v] = cfg.AngleCorrLimit;
            if (p.Skeleton.Bones[i].RotationBounds(local.Rotation, out float lo, out float hi))
            {
                float nearest = Math.Clamp(local.Rotation, lo, hi) - local.Rotation;
                _lo[v] = MathF.Max(lo - local.Rotation, MathF.Min(_lo[v], nearest));
                _hi[v] = MathF.Min(hi - local.Rotation, MathF.Max(_hi[v], nearest));
                _x[v] = Math.Clamp(0, _lo[v], _hi[v]);
            }
        }

        // These scenarios always have a supported foot or a swing target.
        if (p.Contacts.Count + p.Swings.Count == 0)
            throw new InvalidOperationException("Unsupported flight in planned gait slice");
        _lm.Minimize(_residual, _jacobian, _x, _lo, _hi,
            ftol: cfg.StaticFtol, vectorize: cfg.CadenceVectorize);
        Solves++;
        p.DxEmitted = _x[IdxDx]; p.DyEmitted = _x[IdxDy];
        Root = p.Root.Translation + new Vector2(p.DxEmitted, p.DyEmitted);
        Output.CopyFrom(p.BasePose);
        for (int i = 0; i < Output.Count; i++)
        {
            float angle = Output.Local[i].Rotation + _x[IdxTheta0 + i];
            if (_started && !p.Skeleton.Bones[i].MinRotation.HasValue)
                angle = _prev[i] + MathHelper.WrapAngle(angle - _prev[i]);
            _prev[i] = Output.Local[i].Rotation = angle;
        }
        ClipParameterDriver.ApplyDrivenBones(Output, null, s.Facing);
        Output.ComputeWorld(Affine2.FromTRS(Root, 0f, new Vector2(s.Facing * p.Scale, p.Scale)));
        _started = true;
    }
}
