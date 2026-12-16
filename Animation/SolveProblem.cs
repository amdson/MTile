using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// A planted contact the cadence solver pins this frame: a bone whose tip should stay at
// Target (world). Captured when the label appears, held until it drops (CharacterAnimator.
// RefreshContacts owns the lifecycle; the solve sees a frozen copy in SolveProblem.Contacts).
public struct ActiveContact
{
    public int     Bone;
    public Vector2 Target;
    public float   Weight;
}

// A residual block of the composite solve objective (workplan chunk 1.5 — the functional solve
// core): a PURE function of the frozen problem `p` and the forward pass's evaluation `e` at the
// candidate `x`. Emits its rows into `r`/`jac` (starting at row0) and returns the count. Both
// methods run AFTER the shared forward pass (SolveForward.Run, plus SolveForward.Velocities for
// the Jacobian), so implementations read the composed, corrected world pose in e.Pose. The
// count MUST be stable across a single Minimize call (the LM core's fixed-row contract) — every
// varying input is frozen into `p` before the solve starts. Blocks hold no state of their own:
// the same instance serves every animator, and a move driver can contribute its own block via
// FrameInputs.Constraints. `Name` is the block's printable identity (diagnostics key on it).
public interface ISolveConstraint
{
    string Name { get; }
    int Residuals(SolveProblem p, PoseEval e, ReadOnlySpan<float> x, Span<float> r);
    int Jacobian(SolveProblem p, PoseEval e, ReadOnlySpan<float> x, Span<float> jac, int stride, int row0);
}

// THE FROZEN PROBLEM of one LM solve (Plans/ANIMATION_SOLVER_PLAN §11; workplan chunk 1.5):
// everything a residual or Jacobian evaluation may read besides the candidate x. Filled once per
// solve by CharacterAnimator.FreezeProblem (contacts/targets/weights, swing targets, pins,
// surfaces, the aim, the config snapshot, the placement, the prior anchors) and then treated as
// IMMUTABLE until the solve ends — purity by convention: nothing in SolveForward, SolveObjective
// or a block writes to it. Preallocated and reused (zero per-frame allocation); the arrays
// IsCore / LambdaSmooth / BaseBlend are animator-owned and merely referenced, on the same
// convention (the animator recomputes them per frame, before any solve).
//
// The FD oracle (CharacterAnimator.MaxJacobianError) is the one deliberate exception: it shifts
// Body and the frozen targets to the origin for its evaluation and restores them.
public sealed class SolveProblem
{
    // Variable layout of x (§11.1). d = (d.x, δ≡d.y) is the solved rig-root offset from the
    // host's baseline placement, RESIDUAL-SIDE (tip + d in the geometric rows; the FK never
    // sees it, so its Jacobian columns are constants). Phase is owned by GaitTiming, so the
    // clip time is frozen for the duration of a solve (no Δφ variable).
    public const int IdxDy = 0, IdxDx = 1, IdxTheta0 = 2;

    public const int MaxPins     = 4;   // sizes the residual scratch; excess pins are dropped
    public const int MaxSurfaces = 48;  // caps the frozen face list; excess faces are dropped
                                        // (full-chain limb tips + dense stairs/tunnels + wall plane)
    // How near an upward-facing face must be to a toe to count as SUPPORTING its plant. One
    // meaning, two users that must agree: CharacterAnimator.SnapToSupport captures the target
    // onto such a face, and NoPenetrationConstraint.SkipPair mutes its own row against the
    // same face because the contact now owns it. If they disagreed, a plant could be snapped
    // to a face that still fires a no-pen row against it, or held off a face that stays muted.
    public const float ContactSupportBand = 8f;

    public readonly Skeleton Skeleton;
    public int Vars => IdxTheta0 + Skeleton.Count;   // n: x = [δ, d.x, Δθ_0 … Δθ_{bones−1}]

    // ── The frozen base pose (sampled + overlay-composed once per solve) ──────────────
    public AnimationDocument Clip;        // the base clip sampled at FrozenT = TimeAt(Phi)
    public float             Phi;         // clip phase (or static solve clip time)
    public float             FrozenT;     // TimeAt(Phi), cached when BasePose/Root are frozen
    public bool              WrapPhase;   // Phi is a cycle phase (CadencePhase/IdleBob/Hold) → wraps
    public OverlayStack      Overlays;    // the frozen overlay stack composed onto the base
    public readonly SkeletonPose BasePose; // composed Δθ=0 pose at FrozenT (copied each eval)
    public Affine2           Root;        // rig root at FrozenT (SolveForward.RootAt)

    // ── Placement (BodyPath's one contract) ───────────────────────────────────────────
    public Vector2 Body;     // sim body position the rig root hangs off
    public int     Dir;      // facing sign (never 0)
    public float   Scale;    // rig → world scale

    // ── Geometric rows (frozen copies of the animator's per-frame lists) ─────────────
    public readonly List<ActiveContact>             Contacts = new();   // planted feet (H no-slip + V hold)
    public readonly List<(int Bone, Vector2 Target)> Swings  = new();   // planner-owned swinging feet
    public readonly List<(int Bone, Vector2 Target)> Pins    = new();   // external hard pins
    public readonly List<SolverSurface>             Surfaces = new();   // no-penetration faces
    // Union of Bones masked by any surface in Surfaces (frozen once per solve). Lets
    // NoPenetrationConstraint emit rows ONLY for bones that can actually engage a surface.
    public readonly int[] SurfaceBones;
    public int            SurfaceBoneCount;
    public bool           SurfaceBonesFrozen;
    public bool    AimActive;
    public Vector2 AimTarget;             // û*: frozen target unit vector of the action aim row
    public int     AimBoneL, AimBoneR;    // the L→R hand pair whose vector encodes the aim
    public int     AimBoneR2 = -1;        // optional second tip aimed from the same AimBoneL (a two-armed hold); -1 = none
    public Vector2 AimTarget2;            // its frozen target

    // ── Weights and prior anchors ─────────────────────────────────────────────────────
    public AnimSolverConfig Cfg;          // this frame's EFFECTIVE config (driver overrides applied)
    public float   InvCharLen;            // 1/reach: px rows → dimensionless
    public float   EaseBase;              // b: the base ease factor the com smoothness rows derive λs from
    public float   DyEmitted, DxEmitted;  // last frame's EMITTED root offset — the com smoothness anchor
    public bool[]  IsCore;                // torso bones take CorePosePrior, the rest LimbPosePrior
    public float[] LambdaSmooth;          // per-bone λs_i of the Δθ smoothness row
    public readonly float[] SmoothTarget; // per-bone t_i = wrapAngle(emitted_i − composedEntry_i)
    // Anatomical √m_i stiffness multiplier applied equally to PosePriorConstraint and
    // ThetaSmoothnessConstraint on non-core bones: pseudo-3D pelvis/clavicle struts
    // (hip_l/r, shoulder_l/r: m=15 ⇒ λ_θ=60 at LimbPosePrior=4) and tiny sole stubs
    // (foot_l/r: m=3 ⇒ λ_θ=12) resist IK twist/ankle-flip while m_i cancels in λs/(λp+λs),
    // preserving exact unconstrained ease parity with the closed-form no-solve path.
    public readonly float[] SqrtPriorScale;

    // ── The objective ─────────────────────────────────────────────────────────────────
    // Row order = list order (load-bearing: the LM core and the FD oracle assume a fixed row
    // order). Assembled per frame by the animator (core geometric head + driver contributions
    // + prior tail) and frozen for the frame — both the cadence and the static solve walk it.
    public readonly List<ISolveConstraint> Blocks = new();

    public SolveProblem(Skeleton rig)
    {
        Skeleton       = rig;
        BasePose       = rig.CreatePose();
        SmoothTarget   = new float[rig.Count];
        SurfaceBones   = new int[rig.Count];
        SqrtPriorScale = new float[rig.Count];
        for (int i = 0; i < rig.Count; i++)
        {
            string name = rig.Bones[i].Name;
            float m = name is "hip_l" or "hip_r" or "shoulder_l" or "shoulder_r" ? 15f
                    : name is "foot_l" or "foot_r" ? 3f
                    : 1f;
            SqrtPriorScale[i] = MathF.Sqrt(m);
        }
    }

    public static float Wrap01(float x) => x - MathF.Floor(x);

    public float TimeAt(float t) => WrapPhase ? Wrap01(t) : t;
}

// THE FORWARD PASS'S OUTPUT (workplan chunk 1.5): the world pose SolveForward leaves behind
// for a candidate x, plus the column scratch the point-Jacobian primitive writes into.
// Caller-owned, preallocated once per animator, overwritten by every evaluation.
public sealed class PoseEval
{
    public readonly SkeletonPose Pose;                  // composed, Δθ-corrected pose; world buffer valid after Run
    public float   T;                                   // normalized clip time the pose was built at
    public Affine2 Root;                                // the rig root at T
    public readonly float[] ColX, ColY, ColX2, ColY2;   // ∂p/∂x column scratch (two points for the aim row)

    public PoseEval(Skeleton rig, int maxVars)
    {
        Pose = rig.CreatePose();
        ColX = new float[maxVars]; ColY = new float[maxVars];
        ColX2 = new float[maxVars]; ColY2 = new float[maxVars];
    }
}
