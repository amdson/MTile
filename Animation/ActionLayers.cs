using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// What the action side asks the layers to show this tick.
internal readonly record struct ActionBinding(
    string Key, AnimationDocument Clip, float Tau,
    AnimationDocument BuildClip, float BuildTau, bool LowPriorityBuild);

// Compatibility adapter for the gameplay action's pose layers. It turns the sample's
// action, variant, progress and recovery countdown into the foreground layer request,
// keeps a finished swing bound through its settle tail, requests the low-priority build
// pose, and applies the two edits made to the foreground pose before composition (the
// charge-to-stab bridge and the charged-reversal upright). The coordinator only sees
// the resulting binding. Every rule here is existing behaviour kept in one place until
// each can become an ordinary clip.
internal sealed class ActionLayers
{
    private readonly IReadOnlyDictionary<string, AnimationDocument> _actionClips;
    private readonly OverlayStack _overlays;
    // Per-tick context, set by Update before any helper reads it.
    private int _facing, _prevFacing;
    private AnimClip _baseClip;
    private List<OverlayRequest> _requests;

    // Standing charge -> grounded StabAction pose bridge (§2C): saves slot 0's outgoing
    // standing-charge local pose once before rebind and blends into the incoming StabAction
    // over StabBridgeDuration (~3 sim ticks) before composition so solver, pose and hand
    // attachments all agree without exposing stab.json's upright keyframe 0.
    private const string StandingChargeKey    = "RecoveryAction.Charge";
    private const string RunningChargeKey     = "RecoveryAction.ChargeRun";
    private const string StabActionKey        = "StabAction";
    public const float StabBridgeDuration   = 0.05f;
    private const float  StabBridgeStartAlpha = 0.15f;
    // §4 charged reversal: while reversing direction under a grounded charge hold
    // (RecoveryAction.Charge / ChargeRun), bring the shoulders nearer vertical over the
    // plant before redirecting the lean so the scarf/head follow a beat later without
    // delaying movement response or uncoiling the weapon arm.
    private const float  ChargeReversalUprightWeight = 0.70f;
    private readonly int _chestBone, _headBone, _shoulderLBone, _shoulderRBone;
    private readonly SkeletonPose _stabBridgeFrom;
    private bool  _stabBridgeActive;
    private float _stabBridgeElapsed;
    private float _stabBridgeLastActionTime;
    private int   _stabBridgeFacing;


    // The settle: the last attack overlay seen, held so its SettleShare tail can play down
    // the recovery countdown after the action itself has exited (the FSM is in
    // RecoveryAction then, which binds nothing of its own). _settleTotal is the longest
    // countdown observed since the swing — the sample carries frames LEFT, not the stamp's
    // length, so progress is measured against the first (largest) reading. Render-only
    // memory, like the rest of the animator; an eviction into recovery jump-cuts to the
    // settle's start, the same rule Grab's throw segment documents.
    private string            _settleKey;
    private AnimationDocument _settleClip;
    private int               _settleTotal;

    public ActionLayers(Skeleton rig, IReadOnlyDictionary<string, AnimationDocument> actionClips, OverlayStack overlays)
    {
        _actionClips = actionClips;
        _overlays = overlays;
        _stabBridgeFrom = rig.CreatePose();
        _chestBone = rig.IndexOf("chest"); _headBone = rig.IndexOf("head");
        _shoulderLBone = rig.IndexOf("shoulder_l"); _shoulderRBone = rig.IndexOf("shoulder_r");
    }

    public bool StabBridgeActive => _stabBridgeActive;
    public const string StandingChargeKeyName = StandingChargeKey;

    // Resolve and sample this tick's layers. `baseClip` is the placement clip already
    // selected and `frame.Overlays` holds the driver's requests. Display facing is the
    // animator's, which lags the sim through a turning clip.
    public ActionBinding Update(in CharacterAnimSample s, AnimClip baseClip, FrameInputs frame,
                                int displayFacing, int prevDisplayFacing, float dt)
    {
        _baseClip = baseClip;
        _requests = frame.Overlays;
        _facing = displayFacing;
        _prevFacing = prevDisplayFacing;

        bool wasStandingCharge = _overlays.ActionBound
            && string.Equals(_overlays.ActionKey, StandingChargeKey, StringComparison.Ordinal);
        if (TryActionOverlay(in s, out string actKey, out AnimationDocument actClip, out float actTau))
        {
            _settleKey = actKey; _settleClip = actClip; _settleTotal = 0;   // arm the settle
        }
        else if (!ResolveSettle(in s, out actKey, out actClip, out actTau))
            _settleClip = null;
        // Low-priority building overlay (holding RMB: BlockPaintAction / plain BlockPlaceAction).
        // Kept outside IsOverlayAction / Slot 0 so it never steals Slot 0 from combat actions,
        // BlockPlaceAction.Seed, or post-attack settle tails, and never spikes UpperBodyStiffness.
        // Yields to any Slot 0 overlay, any driver movement overlay (ClimbHands, LowRun, RunPivot,
        // WalkPivot, LandRun, RunStart), and any non-ambient base clip (Dash, WallSlide, TrunkSlide,
        // Hang, Swim*, Stunned, Tumble, ...).
        bool isLowPriorityBuild = IsLowPriorityBuildAction(s.Action, s.ActionVariant);
        AnimationDocument buildClip = null;
        float buildTau = 0f;
        if (isLowPriorityBuild && actClip == null && _requests.Count == 0
            && IsLowPriorityBuildBaseClip(baseClip)
            && _actionClips.TryGetValue(s.Action, out var candidateBuildClip))
        {
            buildClip = candidateBuildClip;
            buildTau  = AnimationSampler.NormalizedTime(buildClip, s.ActionTime);
            _requests.Add(new OverlayRequest("build:" + s.Action, buildClip, buildTau, lowPriority: true));
        }
        UpdateStabChargeBridge(wasStandingCharge, actKey, actClip, in s, dt);
        _overlays.Update(actKey, actClip, actTau, _requests, dt);
        if (_stabBridgeActive)
            _overlays.BlendActionPoseFrom(_stabBridgeFrom, StabBridgeAlpha());
        ApplyChargeReversalUpright(in s);
        return new ActionBinding(actKey, actClip, actTau, buildClip, buildTau, isLowPriorityBuild);
    }

    // Whether an action name should drive the overlay layer. NullAction/ReadyAction/
    // RecoveryAction read as "no action" — the overlay fades out through them, which
    // is also what bridges the gaps inside a slash combo. This string policy lives
    // here (not in the sample) for the same reason the move drivers own clip policy:
    // the sample stays a dumb snapshot.
    // The current action's overlay clip and its normalized time τ: the progress the action
    // REPORTS (scaled into the swing when the clip has a settle), else the clip's own seconds.
    public bool TryActionOverlay(in CharacterAnimSample s, out string key,
                                  out AnimationDocument clip, out float tau)
    {
        key = IsOverlayAction(s.Action) ? s.Action : null;
        clip = key != null && _actionClips.TryGetValue(key, out var ac) ? ac : null;
        // A phase clip ("<Action>.<Variant>") replaces the base clip when the action names one
        // and it is authored; an unauthored variant falls back to the base clip.
        if (clip != null && !string.IsNullOrEmpty(s.ActionVariant)
            && _actionClips.TryGetValue(VariantKey(key, s.ActionVariant), out var vc))
        { key = VariantKey(key, s.ActionVariant); clip = vc; }
        // A variant-ONLY action: no base clip (it reads as "no action"), but a phase it names is
        // authored — RecoveryAction's charge stance. The settle keeps priority: a press during
        // the end-lag doesn't cut the last swing's follow-through short.
        if (clip == null && !string.IsNullOrEmpty(s.ActionVariant) && !string.IsNullOrEmpty(s.Action)
            && !SettleWanted(in s))
        {
            string vk = VariantKey(s.Action, s.ActionVariant);
            string runKey = vk + "Run";
            // The grounded stance plants both feet, so it is only right standing still; on the
            // move the "<Variant>Run" clip (upper body over the locomotion legs) takes over.
            // Small local speed hysteresis prevents chattering across the threshold.
            bool wasMovingVariant = _overlays.ActionBound
                && string.Equals(_overlays.ActionKey, runKey, StringComparison.Ordinal);
            float movingThresh = wasMovingVariant ? MovingVariantExitSpeed : MovingVariantSpeed;
            if (s.Grounded && MathF.Abs(s.Velocity.X) > movingThresh
                && _actionClips.TryGetValue(runKey, out var rc)) { key = runKey; clip = rc; }
            else if (_actionClips.TryGetValue(vk, out var bc)) { key = vk; clip = bc; }
        }
        tau = 0f;
        if (clip == null) { key = null; return false; }
        tau = s.ActionProgress >= 0f ? MathHelper.Clamp(s.ActionProgress, 0f, 1f)
            : AnimationSampler.NormalizedTime(clip, s.ActionTime);
        if (s.ActionProgress >= 0f) tau *= 1f - SettleShareOf(clip);
        // Standing charge progression (§2B.2): ramp into the deepest brace at tau=0.5 through
        // ChargeRampSeconds, hold taut across the sweet spot, then ease back slightly over 0.12s
        // on overhold with a small breath. Moving and air variants keep their own looping clocks.
        if (string.Equals(key, StandingChargeKey, StringComparison.Ordinal))
            tau = StandingChargeTau(s.ActionTime);
        return true;
    }

    // Ground speed (px/s) above which a variant-only action draws its "<Variant>Run" clip,
    // with a small hysteresis band below it to prevent standing <-> running chatter.
    private const float MovingVariantSpeed     = 25f;
    private const float MovingVariantExitSpeed = 21f;

    // Standing charge pose progression (§2B.2): 0 -> 0.5 during buildup, held at 0.5 through
    // the perfect window, then eased back slightly over 0.12s into a steady coiled overhold.
    private const float OverholdEaseSeconds = 0.12f;
    private const float OverholdTargetTau   = 0.42f;
    private const float OverholdBreathAmp   = 0.012f;
    private const float OverholdBreathHz    = 0.75f;

    internal static float StandingChargeTau(float actionTime)
    {
        float t = MathF.Max(0f, actionTime);
        float ramp = RecoveryAction.ChargeRampSeconds;
        float sweetEnd = ramp + RecoveryAction.SweetSpotSeconds;
        if (t < ramp)
            return 0.5f * MathHelper.Clamp(t / ramp, 0f, 1f);
        if (t <= sweetEnd)
            return 0.5f;
        float over = t - sweetEnd;
        float e = MathHelper.Clamp(over / OverholdEaseSeconds, 0f, 1f);
        float smooth = e * e * (3f - 2f * e);
        float baseTau = MathHelper.Lerp(0.5f, OverholdTargetTau, smooth);
        float breathTime = MathF.Max(0f, over - OverholdEaseSeconds);
        float breath = OverholdBreathAmp * 0.5f * (1f - MathF.Cos(breathTime * MathHelper.TwoPi * OverholdBreathHz));
        return baseTau + breath;
    }

    private static float SmoothStep01(float edge0, float edge1, float x)
    {
        float u = MathHelper.Clamp((x - edge0) / MathF.Max(edge1 - edge0, 1e-5f), 0f, 1f);
        return u * u * (3f - 2f * u);
    }

    // §4: when reversing direction during a grounded charge hold (RecoveryAction.Charge or
    // ChargeRun), slot 0 paints full upper-body lean over WalkPivot/RunPivot. Modulate slot 0's
    // freshly sampled chest (with counter-rotating shoulders so the coiled weapon arm stays
    // aligned) nearer vertical over the plant, then redirect smoothly into the new lean.
    private void ApplyChargeReversalUpright(in CharacterAnimSample s)
    {
        if (!s.Grounded || _chestBone < 0 || !_overlays.ActionBound) return;
        string key = _overlays.ActionKey;
        if (!string.Equals(key, StandingChargeKey, StringComparison.Ordinal)
            && !string.Equals(key, RunningChargeKey, StringComparison.Ordinal))
            return;

        float pulse = 0f;
        if (_baseClip == AnimClip.RunTurn)
        {
            pulse = 1f;
        }
        else
        {
            for (int i = 0; i < _requests.Count; i++)
            {
                var req = _requests[i];
                if (string.Equals(req.Key, "RunPivot", StringComparison.Ordinal))
                {
                    pulse = MathF.Max(pulse, 1f - SmoothStep01(0.15f, 0.75f, req.Tau));
                }
                else if (string.Equals(req.Key, "WalkPivot", StringComparison.Ordinal))
                {
                    float wp = req.Tau < 0.30f
                        ? 0.45f + 0.55f * SmoothStep01(0f, 0.30f, req.Tau)
                        : 1f - SmoothStep01(0.30f, 0.90f, req.Tau);
                    pulse = MathF.Max(pulse, wp);
                }
            }
        }
        if (pulse <= 1e-3f) return;

        float blend = ChargeReversalUprightWeight * pulse;
        var pose = _overlays.ActionPose;
        float oldChest = pose.Local[_chestBone].Rotation;
        float deltaChest = MathHelper.WrapAngle(-MathHelper.PiOver2 - oldChest) * blend;
        pose.Local[_chestBone].Rotation = oldChest + deltaChest;
        if (_shoulderLBone >= 0) pose.Local[_shoulderLBone].Rotation -= deltaChest;
        if (_shoulderRBone >= 0) pose.Local[_shoulderRBone].Rotation -= deltaChest;
        if (_headBone >= 0) pose.Local[_headBone].Rotation -= deltaChest * 0.45f;
    }

    // Track the narrow standing-charge -> grounded-StabAction pose bridge (§2C).
    // Captures slot 0's outgoing local pose once BEFORE slot 0 is rebound, advances strictly
    // per Update step (never per solver iteration), and clears on interrupt/flip/reload/completion.
    private void UpdateStabChargeBridge(bool wasStandingCharge, string actKey, AnimationDocument actClip,
                                        in CharacterAnimSample s, float dt)
    {
        bool groundedStab = actClip != null
            && string.Equals(actKey, StabActionKey, StringComparison.Ordinal)
            && s.Grounded
            && !s.HitRecoil
            && s.Tag == AnimTag.None;
        bool facingContinuous = _facing == _prevFacing;

        if (wasStandingCharge && groundedStab && facingContinuous)
        {
            _stabBridgeFrom.CopyFrom(_overlays.ActionPose);
            _stabBridgeActive = true;
            _stabBridgeElapsed = 0f;
            _stabBridgeFacing = _facing;
            _stabBridgeLastActionTime = s.ActionTime;
            return;
        }

        if (!_stabBridgeActive) return;

        if (!groundedStab || !facingContinuous || _facing != _stabBridgeFacing
            || s.ActionTime < _stabBridgeLastActionTime - 1e-4f)
        {
            _stabBridgeActive = false;
            return;
        }

        if (!s.HitstopFrozen && dt > 0f)
        {
            _stabBridgeElapsed += dt;
            _stabBridgeLastActionTime = s.ActionTime;
        }

        if (_stabBridgeElapsed >= StabBridgeDuration - 1e-4f)
            _stabBridgeActive = false;
    }

    private float StabBridgeAlpha()
    {
        float u = MathHelper.Clamp(_stabBridgeElapsed / StabBridgeDuration, 0f, 1f);
        return MathHelper.Lerp(StabBridgeStartAlpha, 1f, u);
    }

    // The clip Type of an action's phase clip (ActionState.AnimationVariant).
    public static string VariantKey(string action, string variant) => action + "." + variant;

    public static bool IsOverlayAction(string action)
        => !string.IsNullOrEmpty(action)
           && action != "None" && action != "NullAction"
           && action != "ReadyAction" && action != "RecoveryAction"
           // Low-priority build gestures ride a background overlay slot rather than Slot 0,
           // so they never hijack Slot 0 from combat/seed overlays or spike UpperBodyStiffness.
           && action != "BlockPlaceAction" && action != "BlockPaintAction";

    internal static bool IsLowPriorityBuildAction(string action, string variant)
        => action == "BlockPaintAction"
           || (action == "BlockPlaceAction" && string.IsNullOrEmpty(variant));

    internal static bool IsLowPriorityBuildBaseClip(AnimClip clip)
        => clip is AnimClip.Idle or AnimClip.Walk or AnimClip.WalkBack or AnimClip.Run
                or AnimClip.Crouch or AnimClip.CrouchWalk or AnimClip.DuckUnder
                or AnimClip.StepUp or AnimClip.Stairs or AnimClip.StairsDown
                or AnimClip.Land or AnimClip.RunStop
                or AnimClip.Jump or AnimClip.Apex or AnimClip.Fall
                or AnimClip.Leap or AnimClip.LegTuck;

    private static float SettleShareOf(AnimationDocument clip)
        => MathHelper.Clamp(clip.SettleShare, 0f, 0.95f);

    // Is this frame a settle frame: the FSM sits in RecoveryAction with the player's own
    // countdown still running, and the last swing's clip authored a settle tail? Distinct
    // from a settle BEING DRAWN — the ease can still be fading a swing that authored none.
    public bool SettleWanted(in CharacterAnimSample s)
        => s.Action == "RecoveryAction" && s.RecoveryFramesLeft > 0
           && _settleClip != null && (SettleShareOf(_settleClip) > 0f || SettleSuccessor(_settleClip) != null);

    // The clip a SettleClip names (null: none named, or not bound on this rig).
    private AnimationDocument SettleSuccessor(AnimationDocument clip)
        => clip?.SettleClip != null && _actionClips.TryGetValue(clip.SettleClip, out var next) ? next : null;

    // Keep the last swing's overlay bound through the recovery countdown, its τ walking the
    // settle tail [1−share, 1] as the frames run out. False when there's nothing to settle
    // (no countdown, no tail authored, or the FSM moved on) — the caller then unbinds and
    // the ordinary fade-out takes over.
    private bool ResolveSettle(in CharacterAnimSample s, out string key,
                               out AnimationDocument clip, out float tau)
    {
        key = null; clip = null; tau = 0f;
        if (!SettleWanted(in s)) return false;
        _settleTotal = Math.Max(_settleTotal, s.RecoveryFramesLeft);
        float progress = 1f - (float)s.RecoveryFramesLeft / _settleTotal;
        // A successor clip plays WHOLE down the countdown (Grab's throw / whiff).
        var successor = SettleSuccessor(_settleClip);
        if (successor != null)
        {
            key = _settleClip.SettleClip; clip = successor; tau = progress;
            return true;
        }
        float share    = SettleShareOf(_settleClip);
        key  = _settleKey;
        clip = _settleClip;
        tau  = (1f - share) + share * progress;
        return true;
    }
}
