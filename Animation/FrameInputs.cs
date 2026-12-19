using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Per-tick visual authority. A mask only determines how much of a pose is painted.
[Flags]
internal enum VisualResource
{
    None = 0, BodyPlacement = 1, FootSupportPlan = 2, LeftHand = 4, RightHand = 8
}

internal delegate SkeletonPose SampleSupportPose(AnimationDocument motion, float time, bool easeStretch);

// Per-character scratch. Contributors write requests before the solve. FreezeGeometry
// copies the point lists so solver trials never consult a planner or live input buffer.
public sealed class FrameInputs
{
    public readonly List<OverlayRequest> Overlays = new();
    public readonly List<(int Bone, Vector2 Target)> Pins = new(SolveProblem.MaxPins);
    public readonly List<ISolveConstraint> Constraints = new();
    // Who asked for each pin, parallel to Pins. A pin added to the list directly is the host's.
    private readonly List<(string Key, int Generation)> _pinSources = new(SolveProblem.MaxPins);
    public const string HostSource = "host";
    internal (string Key, int Generation) PinSource(int index)
        => index < _pinSources.Count ? _pinSources[index] : (HostSource, 0);
    // Refreshed before selection. A driver override lasts until the next tick.
    public readonly AnimSolverConfig Solver = new();

    internal readonly List<(int Bone, Vector2 Target)> Swings = new(StepPlanner.MaxFeet);
    internal readonly List<SolverSurface> Surfaces = new(SolveProblem.MaxSurfaces);
    internal bool SurfacesNear { get; private set; }
    internal bool HasExternalTargets => Pins.Count > 0 || Constraints.Count > 0;

    // Candidates bid here between Begin and Resolve. Incumbents persist across ticks.
    internal readonly VisualSelection Selection = new();
    internal VisualResource Claimed { get; private set; }
    internal bool Available(VisualResource required) => (Claimed & required) == 0;

    // Used by selection and by late optional contributions. A failed request
    // leaves every grant unchanged.
    internal bool TryAcquire(VisualResource required)
    {
        if (!Available(required)) return false;
        Claimed |= required;
        return true;
    }

    // Admit this tick's candidates. Host pins and the placement owner already hold theirs.
    internal void Resolve() => Selection.Resolve(this);

    public void Clear()
    {
        Selection.Begin();
        Claimed = VisualResource.None;
        Overlays.Clear();
        Pins.Clear();
        _pinSources.Clear();
        Swings.Clear();
        Surfaces.Clear();
        SurfacesNear = false;
        Constraints.Clear();
    }

    internal void Begin(Skeleton rig, in CharacterAnimSample sample, VisualResource selected = VisualResource.None)
    {
        Clear();
        Claimed = selected;
        // Host pins have priority over clip requests. Preserve the bounded row budget.
        if (sample.Pins != null)
            foreach (var pin in sample.Pins)
            {
                if (Pins.Count == SolveProblem.MaxPins) break;
                int bone = rig.IndexOf(pin.Bone);
                if (bone < 0) continue;
                Pin(bone, pin.Target);
                Claimed |= pin.Bone switch
                {
                    "arm_l_lower" => VisualResource.LeftHand,
                    "arm_r_lower" => VisualResource.RightHand,
                    _ => VisualResource.None
                };
            }
        if (sample.Surfaces == null) return;
        int count = sample.SurfaceCount < 0 ? sample.Surfaces.Length : sample.SurfaceCount;
        count = Math.Min(count, Math.Min(sample.Surfaces.Length, SolveProblem.MaxSurfaces));
        for (int i = 0; i < count; i++) Surfaces.Add(sample.Surfaces[i]);
        SurfacesNear = sample.SurfacesNear && Surfaces.Count > 0;
    }

    public void Pin(int bone, Vector2 target) => Pin(bone, target, HostSource, 0);

    internal void Pin(int bone, Vector2 target, string source, int generation)
    {
        if (Pins.Count >= SolveProblem.MaxPins) return;
        while (_pinSources.Count < Pins.Count) _pinSources.Add((HostSource, 0));
        Pins.Add((bone, target));
        _pinSources.Add((source, generation));
    }

    internal void Swing(int bone, Vector2 target) => Swings.Add((bone, target));

    // The stateless blocks are shared. Their order defines the residual and Jacobian rows.
    private static readonly ISolveConstraint[] Geometry =
    {
        new PlantedContactsConstraint(), new SwingTargetConstraint(), new FixedPointConstraint(),
        new NoPenetrationConstraint(), new ActionAimConstraint()
    };
    private static readonly ISolveConstraint[] Priors =
    {
        new ComOffsetConstraint(), new PosePriorConstraint(), new ThetaSmoothnessConstraint()
    };

    internal void FreezeGeometry(SolveProblem p, List<ActiveContact> plants, bool aimActive)
    {
        p.Cfg = Solver;
        p.AimActive = aimActive;
        p.Contacts.Clear();
        p.Contacts.AddRange(plants);
        p.Swings.Clear();
        p.Swings.AddRange(Swings);
        p.Pins.Clear();
        for (int i = 0; i < Math.Min(Pins.Count, SolveProblem.MaxPins); i++) p.Pins.Add(Pins[i]);
        p.Surfaces.Clear();
        p.Surfaces.AddRange(Surfaces);
        int mask = 0;
        foreach (var face in Surfaces) mask |= face.BoneMask;
        p.SurfaceBoneCount = 0;
        if (mask != 0)
            for (int b = 0; b < p.Skeleton.Count; b++)
                if (((mask >> b) & 1) != 0) p.SurfaceBones[p.SurfaceBoneCount++] = b;
        p.SurfaceBonesFrozen = true;

        p.Blocks.Clear();
        p.Blocks.AddRange(Geometry);
        p.Blocks.AddRange(Constraints);
        p.Blocks.AddRange(Priors);
    }
}
