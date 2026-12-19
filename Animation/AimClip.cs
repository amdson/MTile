using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Directs one or two arms along the gameplay aim. It resolves which bones the bound
// gesture aims, asks selection for the hands those bones belong to, and freezes the
// target directions for the solve. The gesture's pose is painted by its layer whether
// or not the aim is granted.
internal sealed class AimClip
{
    public const string CandidateKey = "aim", SecondCandidateKey = "aim2";

    private readonly Skeleton _skeleton;
    private readonly SolveProblem _problem;
    private readonly IReadOnlyDictionary<string, AnimationDocument> _actionClips;
    private readonly ActionLayers _actions;
    // The arm chain each bone belongs to, for deciding which hands a gesture directs.
    private readonly VisualResource[] _handOf;
    private readonly int _aimHandL, _aimHandR;   // the default pair: the L→R hands

    public bool Active { get; private set; }
    private Vector2 _aimDir;       // world input aim direction (unit) this frame
    private int     _aimFacing;    // facing the reference rotation is measured from
    private int _aimBoneL, _aimBoneR;            // this frame's aim pair (the clip's AimFrom → AimTo, else the hands)
    private int _aimBoneR2 = -1;                 // the clip's optional second aimed tip (AimTo2)
    private Vector2 _settleAim;      // the swing's aim, kept so the settle doesn't un-aim
    private bool    _settleHasAim;
    private Vector2 _settleParamAim; // last active action's parameter aim (for driven bones)
    private bool _flipHeld;
    private int _grant = -1, _grant2 = -1;

    public AimClip(Skeleton rig, SolveProblem problem,
                   IReadOnlyDictionary<string, AnimationDocument> actionClips, ActionLayers actions)
    {
        _skeleton = rig;
        _problem = problem;
        _actionClips = actionClips;
        _actions = actions;
        _handOf = new VisualResource[rig.Count];
        for (int b = 0; b < rig.Count; b++)   // parents precede children
        {
            string name = rig.Bones[b].Name;
            int parent = rig.Bones[b].Parent;
            _handOf[b] = name.StartsWith("arm_l", StringComparison.Ordinal) || name == "shoulder_l" ? VisualResource.LeftHand
                       : name.StartsWith("arm_r", StringComparison.Ordinal) || name == "shoulder_r" ? VisualResource.RightHand
                       : parent >= 0 ? _handOf[parent] : VisualResource.None;
        }
        _aimHandL = _aimBoneL = rig.IndexOf("arm_l_lower");   // the stab-aim hand pair
        _aimHandR = _aimBoneR = rig.IndexOf("arm_r_lower");
        problem.AimBoneL = _aimBoneL;
        problem.AimBoneR = _aimBoneR;
    }

    private VisualResource HandOf(int bone) => bone >= 0 ? _handOf[bone] : VisualResource.None;

    // Ask for the hands this tick's aim directs. A two-armed aim asks for each arm
    // separately unless it measures from a hand, in which case it needs them all.
    public void Propose(VisualSelection selection)
    {
        _grant = _grant2 = -1;
        if (!Active) return;
        var from = HandOf(_aimBoneL);
        var first = from | HandOf(_aimBoneR);
        var second = _aimBoneR2 >= 0 ? from | HandOf(_aimBoneR2) : VisualResource.None;
        if (from != VisualResource.None || second == first) { first |= second; second = VisualResource.None; }
        if (first != VisualResource.None)
            _grant = selection.Propose(CandidateKey, VisualPriority.Action, first, optional: true);
        if (second != VisualResource.None)
            _grant2 = selection.Propose(SecondCandidateKey, VisualPriority.Action, second, optional: true);
    }

    // After selection: keep only the granted arms in the problem's aim rows.
    public void Admit(VisualSelection selection)
    {
        if (!Active) return;
        bool firstOk = _grant < 0 || selection.Admitted(_grant);
        bool secondOk = _aimBoneR2 >= 0 && (_grant2 < 0 ? firstOk : selection.Admitted(_grant2));
        if (!firstOk && secondOk) { _problem.AimBoneR = _aimBoneR2; _problem.AimBoneR2 = -1; }
        else if (!secondOk) _problem.AimBoneR2 = -1;
        if (!firstOk && !secondOk) Active = false;
    }

    private int ResolveAimBone(AnimationDocument clip, string id)
    {
        if (string.IsNullOrEmpty(id)) return -1;
        return EndpointResolver.TryResolvePoint(_skeleton, clip, id, out var rp) ? rp.Bone : _skeleton.IndexOf(id);
    }

    public Vector2? DrivenAim(in CharacterAnimSample s)
    {
        if (s.ActionAimDir.LengthSquared() >= 1e-6f)
        {
            _settleParamAim = s.ActionAimDir;
            return s.ActionAimDir;
        }
        if (s.HasAim && s.AimDir.LengthSquared() >= 1e-6f)
        {
            _settleParamAim = s.AimDir;
            return s.AimDir;
        }
        if (_actions.SettleWanted(in s) && _settleParamAim.LengthSquared() >= 1e-6f)
            return _settleParamAim;
        if (!_actions.SettleWanted(in s))
            _settleParamAim = default;
        return null;
    }

    // Resolve this frame's action aim (§STAB_AIM_PLAN). If the active overlay clip declares
    // windowed `AimSpan` entries (`AnimationDocument.Aims`), those govern whether aim is active
    // at the current overlay normalized time and which bones/points are aimed. Otherwise falls
    // back to legacy whole-clip `AimFrom`/`AimTo`/`AimTo2` (or default L→R hands) gated by `s.HasAim`.
    // Decide this tick's aim pair and direction. `activeClip` is the bound gesture (the
    // action, else the build pose). Before a turning clip's flip the aim is held off.
    public void Resolve(in CharacterAnimSample s, AnimationDocument activeClip, float activeTau,
                        bool suppressAim, bool flipHeld)
    {
        _flipHeld = flipHeld;
        Active = false;
        if (suppressAim)
        {
            _problem.AimBoneL = _aimBoneL; _problem.AimBoneR = _aimBoneR; _problem.AimBoneR2 = _aimBoneR2;
            if (!_actions.SettleWanted(in s)) { _settleHasAim = false; _settleAim = default; }
            return;
        }
        // Declarative windowed AimSpan path: takes precedence whenever the clip authors Aims.
        if (activeClip?.Aims is { Count: > 0 })
        {
            AimSpan matched = null;
            foreach (var span in activeClip.Aims)
            {
                if (span == null || !string.Equals(span.Param, "aim", StringComparison.OrdinalIgnoreCase)) continue;
                if (span.IsActiveAt(activeTau)) { matched = span; break; }
            }
            if (matched == null)
            {
                _problem.AimBoneL = _aimBoneL; _problem.AimBoneR = _aimBoneR; _problem.AimBoneR2 = _aimBoneR2;
                return;
            }
            int from = ResolveAimBone(activeClip, matched.From);
            int to0 = matched.To != null && matched.To.Count > 0 ? ResolveAimBone(activeClip, matched.To[0]) : -1;
            int to1 = matched.To != null && matched.To.Count > 1 ? ResolveAimBone(activeClip, matched.To[1]) : -1;
            if (from < 0 || to0 < 0) return;
            _aimBoneL = from; _aimBoneR = to0; _aimBoneR2 = to1;
            _problem.AimBoneL = _aimBoneL; _problem.AimBoneR = _aimBoneR; _problem.AimBoneR2 = _aimBoneR2;
            if (_flipHeld) return;
            bool spanHasAim = false;
            Vector2 spanAim = default;
            if (s.HasAim && s.AimDir.LengthSquared() >= 1e-6f) { spanHasAim = true; spanAim = s.AimDir; }
            else if (s.ActionAimDir.LengthSquared() >= 1e-6f) { spanHasAim = true; spanAim = s.ActionAimDir; }
            else if (_actions.SettleWanted(in s) && _settleHasAim) { spanHasAim = true; spanAim = _settleAim; }
            if (!_actions.SettleWanted(in s)) { _settleHasAim = spanHasAim; _settleAim = spanAim; }
            if (!spanHasAim || spanAim.LengthSquared() < 1e-6f) return;
            _aimDir = Vector2.Normalize(spanAim);
            _aimFacing = s.Facing == 0 ? 1 : s.Facing;
            Active = true;
            return;
        }

        // Legacy whole-clip aim path: AimFrom/AimTo/AimTo2 (or default hands), gated on s.HasAim.
        bool settleAim = !s.HasAim && _actions.SettleWanted(in s) && _settleHasAim;
        if (!settleAim) { _aimBoneL = _aimHandL; _aimBoneR = _aimHandR; _aimBoneR2 = -1; }
        AnimationDocument aimClip = activeClip;
        if (aimClip == null && !settleAim && !string.IsNullOrEmpty(s.Action)
            && !(s.ActionVariant != null && _actionClips.TryGetValue(ActionLayers.VariantKey(s.Action, s.ActionVariant), out aimClip)))
            _actionClips.TryGetValue(s.Action, out aimClip);
        if (aimClip?.AimFrom != null && aimClip.AimTo != null)
        {
            int from = ResolveAimBone(aimClip, aimClip.AimFrom);
            int to = ResolveAimBone(aimClip, aimClip.AimTo);
            if (from >= 0 && to >= 0)
            {
                _aimBoneL = from; _aimBoneR = to;
                if (aimClip.AimTo2 != null) _aimBoneR2 = ResolveAimBone(aimClip, aimClip.AimTo2);
            }
        }
        _problem.AimBoneL = _aimBoneL; _problem.AimBoneR = _aimBoneR; _problem.AimBoneR2 = _aimBoneR2;
        if (_aimBoneL < 0 || _aimBoneR < 0) return;
        // Before a turning clip's FlipAt the rig still faces the OLD way while the aim points
        // the new one — re-aiming would wrench the windup through 180°. The aim engages at
        // the flip, which a turning attack places before its strike.
        if (_flipHeld) return;
        // Through the settle the FSM is in RecoveryAction, which has no aim of its own — the
        // stab's arm would snap back to horizontal for its follow-through. Hold the swing's
        // aim until the settle ends.
        bool hasAim = s.HasAim;
        var  aim    = s.AimDir;
        if (!hasAim && _actions.SettleWanted(in s) && _settleHasAim) { hasAim = true; aim = _settleAim; }
        else if (!_actions.SettleWanted(in s)) { _settleHasAim = hasAim; _settleAim = aim; }
        if (!hasAim) return;
        if (aim.LengthSquared() < 1e-6f) return;
        _aimDir    = Vector2.Normalize(aim);
        _aimFacing = s.Facing == 0 ? 1 : s.Facing;
        Active = true;
    }

    // Freeze the aim targets off the composed Δθ=0 pose. Call after BasePose and Root are set.
    public void CaptureTarget()
    {
        if (!Active) return;
        _problem.BasePose.ComputeWorld(_problem.Root);
        // The problem's bones are this tick's granted subset of the resolved aim.
        Vector2 pL = _problem.BasePose.WorldOf(_problem.AimBoneL).Translation;
        Vector2 pR = _problem.BasePose.WorldOf(_problem.AimBoneR).Translation;
        Vector2 aRef = pR - pL;
        // R takes f=(facing,0) → _aimDir: cosθ = f·d = facing·d.x, sinθ = f×d = facing·d.y (both unit).
        float c = _aimFacing * _aimDir.X, sgn = _aimFacing * _aimDir.Y;
        Vector2 rot = new Vector2(aRef.X * c - aRef.Y * sgn, aRef.X * sgn + aRef.Y * c);
        float len = rot.Length();
        _problem.AimTarget = len > 1e-6f ? rot / len : new Vector2(_aimFacing, 0f);
        if (_problem.AimBoneR2 < 0) return;
        Vector2 aRef2 = _problem.BasePose.WorldOf(_problem.AimBoneR2).Translation - pL;
        Vector2 rot2 = new Vector2(aRef2.X * c - aRef2.Y * sgn, aRef2.X * sgn + aRef2.Y * c);
        float len2 = rot2.Length();
        _problem.AimTarget2 = len2 > 1e-6f ? rot2 / len2 : new Vector2(_aimFacing, 0f);
    }
}
