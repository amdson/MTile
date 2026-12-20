using System;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

public enum EngagementMode : byte
{
    Neutral           = 0,
    Bait              = 1,
    TipPunish         = 2,
    Commit            = 3,
    HoldForProjectile = 4,
    Recover           = 5,
    RimPress          = 6,
    RimEscape         = 7,
}

// Shared per-frame grounded engagement plan produced by EngagementModelSensor BEFORE proposers run.
// Unifies spacing, jump discipline, anti-grab threat estimation, and attack commitment across
// PositionalProposer, CombatProposer, DefenseProposer, and BlockConstrainProposer.
public sealed class EngagementPlanData
{
    public EngagementMode Mode;

    // Predicted horizontal gap (px) at GroundSlash1 / Grab contact horizon (~5f),
    // accounting for BOTH delayed opponent velocity AND Tactician's own velocity.
    public float GapNow;
    public float GapAtContact;
    public float RelClosing;       // Positive when self + opponent are closing together (px/s)

    public float DesiredGap;
    public bool  SelfCanAttack;
    public bool  OppOpening;
    public bool  OppInGrabThreat;  // True if actionable opponent can latch Grab inside our next 6f
    public bool  HoldForShot;
    public bool  Commit;
    public bool  AllowJump;        // False in flat level melee so Nav doesn't feed landing grabs!
    public bool  AllowSetup;
    public int   LastUpdateFrame = -1;
}

public sealed class EngagementModelSensor : ISensor
{
    public string Name => "EngagementModel";
    public int CadenceFrames => 1;

    private const float Tile = Chunk.TileSize;
    private int _throwWatchFrames;

    public void Reset() => _throwWatchFrames = 0;

    public void Update(BotContext ctx)
    {
        var v     = ctx.View;
        var s     = ctx.Sense;
        var grid  = ctx.Get<LocalGridData>();
        var plan  = ctx.Board.GetOrCreate(() => new EngagementPlanData());
        plan.LastUpdateFrame = v.Frame;

        if (s.Action == nameof(BlockGrabAction)) _throwWatchFrames = 18;
        else if (_throwWatchFrames > 0) _throwWatchFrames--;

        // Predict BOTH actors across the 6f perception delay + 5f GroundSlash1/Grab contact window.
        float dt = Simulation.FixedDt;
        float oppVx = Math.Clamp(s.TargetVelSmooth.X, -140f, 140f);
        float oppXNow = v.TargetPos.X + oppVx * (ApexSense.ReactionFrames * dt);
        float oppXContact = oppXNow + oppVx * (5f * dt);
        float selfXContact = v.Me.X + Math.Clamp(v.MyVel.X, -140f, 140f) * (5f * dt);

        float adx = MathF.Abs(v.Dx);
        plan.GapNow       = MathF.Abs(oppXNow - v.Me.X);
        plan.GapAtContact = MathF.Abs(oppXContact - selfXContact);
        plan.RelClosing   = (v.MyVel.X - oppVx) * v.Toward;

        var c = v.Self.Combat;
        var cond = v.Self.Abilities.Condition;
        bool inCombo = cond.Slash2Ready || cond.Slash3Ready;
        float chainReach = cond.Slash3Ready ? 66f : 54f;
        bool midSlashChain = !s.TargetGuarding && adx <= chainReach
            && (inCombo || v.Self.CurrentActionName is nameof(GroundSlash1) or nameof(GroundSlash2));
        bool postSwing = !midSlashChain && (v.FramesSinceAttack < 13 || !ApexSense.CanAttack(v, early: 1));
        plan.SelfCanAttack = !postSwing && !c.BlocksAttack && !c.HitstunActive && !c.StunActive && !c.GrabbedActive;

        bool opening = s.TargetRecovering || s.TargetHelpless || s.TargetGuarding
                    || s.Action == nameof(BlockGrabAction);
        plan.OppOpening = opening;

        // Grab threat: opponent is grounded, actionable, roughly level, and our projected contact gap
        // puts us inside Pivot/Apex's 51 px neutral grab lunge envelope.
        plan.OppInGrabThreat = s.TargetGrounded
            && !s.TargetHelpless && !s.TargetRecovering && !s.TargetAttacking && !s.TargetGuarding
            && MathF.Abs(v.Dy) <= 26f
            && (plan.GapAtContact <= 55f || adx <= 52f);

        bool onVoid = (grid != null && grid.OnVoidStage) || s.OnVoidStage;
        bool oppOff = (grid != null && grid.OppOffStage) || s.TargetOffStage;
        bool oppOnSatellite = onVoid && grid != null && grid.OppAcrossVoidGap;
        float selfVoidDanger = grid != null ? grid.SelfVoidLaunchDanger : 0f;
        float selfBackRim = grid != null ? grid.SelfOuterBackRim : s.MyBack;
        float oppBackRim  = grid != null ? grid.OppOuterBackRim  : s.TargetBack;

        plan.HoldForShot = _throwWatchFrames > 0 && ctx.FramesSinceDamageDealt < 180
                        && plan.GapAtContact is > 95f and < 260f && v.Grounded
                        && !ApexSiegeDodge.IsImminentDanger(v, v.Me)
                        && !ApexSense.IsImminentTntDanger(v, v.Me);

        plan.Commit = ctx.FramesSinceDamageDealt >= 115
                   || s.TargetPinned
                   || (opening && plan.GapAtContact < 100f);

        // Select unified EngagementMode + DesiredGap.
        float threat = !s.TargetHelpless
            ? ApexSense.ThreatReach(s.Action, s.TargetDashing, s.TargetCharging)
            : 0f;

        if (plan.HoldForShot)
        {
            plan.Mode       = EngagementMode.HoldForProjectile;
            plan.DesiredGap = plan.GapNow;
        }
        else if (midSlashChain)
        {
            // Keep pressing forward through GroundSlash1 -> 2 -> 3 BEFORE threat-retreat check
            // so a 6f-delayed opponent attack we just interrupted never makes us backpedal out of our own combo!
            plan.Mode       = EngagementMode.Commit;
            plan.DesiredGap = 34f;
        }
        else if (onVoid && selfVoidDanger > 0.45f && selfBackRim < 6.5f * Tile)
        {
            plan.Mode       = EngagementMode.RimEscape;
            plan.DesiredGap = 52f;
        }
        else if (threat > 0f && plan.GapAtContact < threat + 10f)
        {
            plan.Mode       = EngagementMode.Recover;
            plan.DesiredGap = threat + 14f;
        }
        else if (postSwing)
        {
            // Never walk into Pivot's 51 px grab reach while unactionable!
            plan.Mode       = EngagementMode.Recover;
            plan.DesiredGap = plan.RelClosing > 20f ? 74f : 66f;
        }
        else if (opening)
        {
            plan.Mode       = EngagementMode.Commit;
            plan.DesiredGap = s.TargetGuarding ? 42f : 44f;
        }
        else if (onVoid && !oppOff && !oppOnSatellite && (s.TargetPinned || oppBackRim < 11f * Tile))
        {
            plan.Mode       = EngagementMode.RimPress;
            plan.DesiredGap = plan.SelfCanAttack && plan.GapAtContact < 58f ? 40f : 56f;
        }
        else if (plan.SelfCanAttack && (plan.Commit || plan.GapAtContact < 56f))
        {
            plan.Mode       = EngagementMode.Commit;
            plan.DesiredGap = 38f;
        }
        else if (plan.GapAtContact < 84f)
        {
            // Stay cleanly outside Pivot's 51 px neutral grab envelope while poised to whiff-punish / poke.
            plan.Mode       = EngagementMode.TipPunish;
            plan.DesiredGap = 62f;
        }
        else
        {
            plan.Mode       = EngagementMode.Neutral;
            float closing   = Math.Clamp(s.Closing(v), -120f, 120f);
            plan.DesiredGap = closing > 20f ? 84f : 68f;
        }

        // Disable unprompted mid-melee hopping on flat ground when there is NO fissure directly ahead!
        // Preserves crisp fissure-crossing jumps on fractured_island while stopping island hopping.
        bool hasFissureAhead = false;
        if (onVoid && ctx.Void != null && adx > 2.5f * Tile)
        {
            var b = v.Self.Body.Bounds;
            float lead = v.Toward > 0 ? b.Right : b.Left;
            float rim  = ctx.Void.RimDistance(v, lead, b.Bottom, v.Toward, 6);
            if (rim <= 4.5f * Tile && ctx.Void.HasJumpableGap(v, lead, b.Bottom, v.Toward, out _, out _, out _))
                hasFissureAhead = true;
        }

        bool flatLevelMelee = v.Grounded && MathF.Abs(v.Dy) <= 22f && adx <= 105f
                           && v.LineOfSight() && !oppOff && !oppOnSatellite && !hasFissureAhead;
        plan.AllowJump  = !flatLevelMelee;
        plan.AllowSetup = !plan.HoldForShot && !plan.Commit && !oppOff && !oppOnSatellite
                       && plan.GapAtContact >= 88f && plan.RelClosing < 20f;
    }
}
