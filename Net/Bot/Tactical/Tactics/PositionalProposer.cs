using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Spatial locomotion & corner-escape proposer reading LocalGridData, SpaceFieldData, and TacticalNavData.
// Emits soft Move-channel targets (EdgeGuard, Abyss-aware Retreat, Dynamic Footsies Spacing with
// SpaceField Bellman column selection, Anti-Stall Press) and an ActAndMove Cross-Up Center Reclaim
// when pinned near the abyss/wall at disadvantage so the bot jumps OVER the opponent toward center
// instead of backpedaling into the void.
public sealed class PositionalProposer : IProposer
{
    public string Name => "Positional";

    private const float Tile = Chunk.TileSize;
    private int _throwWatchFrames;
    private readonly FissureCrossExecutor _fissureCross = new();

    public void Reset() => _throwWatchFrames = 0;

    public void Propose(BotContext ctx, List<TacticProposal> into)
    {
        var v     = ctx.View;
        var s     = ctx.Sense;
        var grid  = ctx.Get<LocalGridData>();
        var space = ctx.Get<SpaceFieldData>();
        var nav   = ctx.Get<TacticalNavData>();
        var eng   = ctx.Get<EngagementPlanData>();

        if (s.Action == nameof(BlockGrabAction)) _throwWatchFrames = 18;
        else if (_throwWatchFrames > 0) _throwWatchFrames--;

        float adx     = MathF.Abs(v.Dx);
        float predGap = eng != null ? eng.GapAtContact : s.PredictedGap(v, 3f);
        float closing = Math.Clamp(s.Closing(v), -130f, 130f);
        float centerX = grid != null ? grid.StageCenterX : 0.5f * (v.Me.X + v.TargetPos.X);
        bool  onVoid  = (grid != null && grid.OnVoidStage) || s.OnVoidStage;
        bool  oppOff  = (grid != null && grid.OppOffStage) || s.TargetOffStage;

        // ── 1. Edge-Guarding & Satellite Lip-Pressure (Move channel) ─────────
        // Only edge-guard from the lip when opponent is off-stage or stranded on a satellite
        // while WE hold the main deck (never when we ourselves are on a satellite!).
        bool oppOnSatellite = onVoid && grid != null && grid.OppOnSatellite;
        if (oppOff || oppOnSatellite)
        {
            // Walk right up to the facing lip (1.5 tiles inside the rim) so ClodThrow, BlockCharge,
            // and AvalancheEdgePush have unobstructed downward sightlines across the gap!
            // Allow jumping while still >2.2 tiles from the lip so a 2-tile clod crater never traps us
            // back from the rim, then plant feet cleanly at the lip to throw clods without bouncing.
            float rimGoal = ClampToOuterRim(v, grid, ctx.Void, v.TargetPos.X, marginTiles: 1.5f);
            float rimGoalY = v.Me.Y;
            if (grid != null)
            {
                int rimCol = (int)MathF.Floor(rimGoal / Tile);
                int rimRow = grid.GetFloorRow(rimCol);
                if (rimRow >= 0) rimGoalY = (rimRow - 1) * Tile;
            }
            bool marchingToLip = MathF.Abs(rimGoal - v.Me.X) > 2.2f * Tile;
            var edgeState = new TacticalState
            {
                Advantage     = ctx.Advantage,
                OppRimDanger  = oppOff ? 1.0f : 0.85f,
                CenterControl = 0.65f,
                UrgencyBonus  = oppOff ? 1.35f : 1.10f,
            };
            EmitMove(into, "MoveEdgeGuard", new Vector2(rimGoal, rimGoalY), allowJump: marchingToLip, in edgeState);
            return;
        }

        // ── 1b. Planned Fissure Crossing (ActAndMove) ────────────────────────
        // When standing at an internal fissure lip on fractured_island with the opponent across the
        // gap (and no incoming clod/attack), execute a reserved Jump -> DoubleJump -> AirDash crossing
        // so we clear 4-7 tile gaps crisply without VoidGuard fighting mid-air!
        if (onVoid && v.Grounded && ctx.Void != null && !v.Self.Combat.BlocksJump
            && s.IncomingProj == null && !s.TargetAttacking
            && adx > 54f && ctx.Scheduler.CanPressFresh(ButtonMask.Space, v.Frame))
        {
            float feet = v.Self.Body.Bounds.Bottom;
            int d = v.Toward;
            float rimAhead = ctx.Void.RimDistance(v, v.Me.X, feet, d, 5);
            if (rimAhead <= 44f
                && ctx.Void.HasJumpableGap(v, v.Me.X + 6f * d, feet, d, out _, out int landX, out int landY))
            {
                float landing = (landX + 0.5f + d) * Tile;
                if (MathF.Abs(landing - v.Me.X) <= 113f && (v.TargetPos.X - landing) * d >= -24f)
                {
                    _fissureCross.Configure(d, landing, landY * Tile);
                    var crossState = new TacticalState
                    {
                        Advantage     = ctx.Advantage,
                        SelfMobility  = 0.55f,
                        CenterControl = 0.55f,
                        UrgencyBonus  = 0.85f,
                    };
                    var crossProp = new TacticProposal
                    {
                        ProposerName   = Name,
                        Tag            = "FissureCross",
                        Channel        = ResourceChannel.ActAndMove,
                        Executor       = _fissureCross,
                        CooldownFrames = 24,
                        IsAttack       = false,
                    };
                    crossProp.SetUniformOutcome(in crossState);
                    into.Add(crossProp);
                }
            }
        }

        // ── 2. Cross-Up Center Reclaim (ActAndMove) ──────────────────────────
        // Uses OUTER void rim distances so 2-tile fractured_island fissures never trigger panic!
        // Only cross-up over an opponent when guard-broken OR opponent is recovering/helpless
        // (jumping over an alert Pivot/Astra near the rim feeds free anti-airs/grabs!).
        float selfVoidDanger = grid != null ? grid.SelfVoidLaunchDanger : 0f;
        float selfCornered   = space != null ? space.SelfCornered : 0f;
        float backRim        = grid != null ? grid.SelfOuterBackRim : s.MyBack;
        bool  acuteDanger    = (onVoid && selfVoidDanger > 0.70f && backRim < 4.0f * Tile && (s.TargetRecovering || s.TargetHelpless))
                            || (v.Self.Combat.GuardBroken && adx < 95f);
        bool  inDisadvantage = acuteDanger || (ctx.FramesSinceDamageTaken < 24 && selfVoidDanger > 0.45f);
        bool  oppBetweenCenter = (v.Me.X < centerX && v.TargetPos.X > v.Me.X)
                              || (v.Me.X > centerX && v.TargetPos.X < v.Me.X);
        bool  tightBack = backRim < 4.0f * Tile || s.WallBehind(v);

        if (acuteDanger && oppBetweenCenter && tightBack && adx <= 115f && MathF.Abs(v.Dy) <= 44f
            && v.Grounded && !s.TargetHelpless && !v.Self.Combat.BlocksJump
            && !ApexSiegeDodge.IsImminentDanger(v, v.Me)
            && !ApexSense.IsImminentTntDanger(v, v.Me)
            && (s.IncomingProj == null || s.ProjEtaFrames > 10f))
        {
            var meCell = BotView.Cell(v.Me);
            bool headroomClear = !v.Solid(meCell.X, meCell.Y - 3)
                              && !v.Solid(meCell.X, meCell.Y - 4)
                              && !v.Solid(meCell.X + v.Toward * 2, meCell.Y - 3);
            if (headroomClear)
            {
                float destX = v.TargetPos.X + v.Toward * 4.5f * Tile;
                // Prefer landing toward stage center (never past the far rim).
                if (MathF.Abs(centerX - v.Me.X) < MathF.Abs(destX - v.Me.X))
                    destX = centerX;
                if (space != null && nav != null && space.BestRetreatNode >= 0 && space.BestRetreatNode < nav.NodeCount)
                {
                    var retPos = TacticalNavData.NodeWorldPos(nav.Nodes[space.BestRetreatNode]);
                    if ((retPos.X - v.TargetPos.X) * v.Toward > 12f)
                        destX = retPos.X;
                }
                if (ctx.Void != null) destX = ctx.Void.ClampX(v, destX, 4);

                bool safeLanding = !onVoid || VoidGuard.OverFloor(v, destX, v.Me.Y);
                if (safeLanding)
                {
                    var style = (!v.Self.Abilities.HasDashed && (selfVoidDanger > 0.55f || adx < 54f))
                        ? MoveStyle.AirDashEscape
                        : MoveStyle.DoubleJumpCross;
                    var exec = NavMoveExecutor.CreateStyleExecutor(
                        new Vector2(destX, v.Me.Y), style, maxFrames: 34, name: "CrossUpCenterReclaim");

                    float urgency = 0.25f + selfVoidDanger * 0.65f + selfCornered * 0.25f
                                  + (ctx.Advantage < -0.15f ? (-ctx.Advantage) * 0.35f : 0f);
                    float selfValDelta = space != null && nav != null
                        ? Math.Clamp(space.SampleValMe(nav, new Vector2(destX, v.Me.Y)) - space.SampleValMe(nav, v.Me), 0f, 1.2f)
                        : 0.45f;

                    var baseEsc = new TacticalState
                    {
                        Advantage      = ctx.Advantage,
                        SelfSpaceValue = selfValDelta,
                        SelfMobility   = 0.55f,
                        CenterControl  = 0.72f,
                        SelfRimDanger  = 0f,
                        IsDefensive    = true,
                        UrgencyBonus   = urgency,
                    };

                    var rush = baseEsc; rush.ExpectedTaken = 0.08f; rush.ExposurePenalty = 0.12f;
                    var grd  = baseEsc; grd.ExpectedTaken  = 0.00f; grd.ExposurePenalty  = 0.05f;
                    var jmp  = baseEsc; jmp.ExpectedTaken  = 0.16f; jmp.ExposurePenalty  = 0.20f;
                    var bck  = baseEsc; bck.ExpectedTaken  = 0.02f; bck.ExposurePenalty  = 0.06f;

                    into.Add(new TacticProposal
                    {
                        ProposerName   = Name,
                        Tag            = "CrossUpCenterReclaim",
                        Channel        = ResourceChannel.ActAndMove,
                        Executor       = exec,
                        CooldownFrames = 34,
                        IsAttack       = false,
                        HasReplyMatrix = true,
                        OutcomeRush    = rush,
                        OutcomeGuard   = grd,
                        OutcomeJump    = jmp,
                        OutcomeBackoff = bck,
                    });
                }
            }
        }

        // ── 3. Hold footing when opponent is peeling a clod at mid-range ─────
        bool holdForShot = eng != null
            ? eng.HoldForShot
            : (_throwWatchFrames > 0 && ctx.FramesSinceDamageDealt < 180
               && predGap is > 95f and < 260f && v.Grounded
               && !ApexSiegeDodge.IsImminentDanger(v, v.Me)
               && !ApexSense.IsImminentTntDanger(v, v.Me));
        if (holdForShot)
        {
            var holdState = new TacticalState
            {
                Advantage     = ctx.Advantage,
                SelfRimDanger = selfVoidDanger * 0.3f,
                UrgencyBonus  = 0.90f,
            };
            EmitMove(into, "MoveHoldForShot", v.Me, allowJump: false, in holdState);
        }

        // ── 4. Abyss-Aware Disadvantage Retreat / Center Reclaim (Move) ──────
        if (inDisadvantage)
        {
            Vector2 retreatTarget;
            float retSpaceVal = 0.35f;
            bool retreatTowardVoid = false;

            if (space != null && nav != null && space.BestRetreatNode >= 0 && space.BestRetreatNode < nav.NodeCount)
            {
                retreatTarget = TacticalNavData.NodeWorldPos(nav.Nodes[space.BestRetreatNode]);
                retSpaceVal   = Math.Clamp(space.ValMe[space.BestRetreatNode] * 0.45f, -0.5f, 1.2f);
            }
            else
            {
                int safeDir = MathF.Abs(centerX - v.Me.X) > 16f ? Math.Sign(centerX - v.Me.X) : -v.Toward;
                retreatTarget = new Vector2(v.Me.X + safeDir * 5f * Tile, v.Me.Y);
            }

            // Never backpedal closer to the TRUE OUTER void rim!
            if (onVoid)
            {
                int dir = Math.Sign(retreatTarget.X - v.Me.X);
                float rimInDir = dir > 0 ? (grid != null ? grid.SelfOuterRimRight : s.RimRight)
                               : dir < 0 ? (grid != null ? grid.SelfOuterRimLeft  : s.RimLeft)
                               : float.PositiveInfinity;
                if (rimInDir < 7f * Tile && dir == -v.Toward)
                {
                    retreatTowardVoid = true;
                    retreatTarget = new Vector2(centerX, v.Me.Y);
                }
                retreatTarget.X = ClampToOuterRim(v, grid, ctx.Void, retreatTarget.X, marginTiles: 5f);
            }

            float centerImprove = MathF.Abs(v.Me.X - centerX) > MathF.Abs(retreatTarget.X - centerX) ? 0.55f : 0.10f;
            var retState = new TacticalState
            {
                Advantage      = ctx.Advantage,
                SelfSpaceValue = retSpaceVal,
                SelfMobility   = 0.45f,
                CenterControl  = centerImprove,
                SelfRimDanger  = retreatTowardVoid ? 0.5f : 0f,
                UrgencyBonus   = (ctx.Advantage < -0.15f ? (-ctx.Advantage) * 0.45f : 0f) + selfVoidDanger * 0.55f,
            };
            EmitMove(into, "MoveRetreat", retreatTarget, allowJump: true, in retState);
        }

        // ── 5. Dynamic Footsies Spacing + SpaceField Column Selection (Move) ─
        {
            bool wallBehind = s.WallBehind(v) || backRim < 5.5f * Tile;
            bool opening    = s.TargetHelpless || s.TargetRecovering || s.TargetGuarding;
            float threat    = !s.TargetHelpless
                ? ApexSense.ThreatReach(s.Action, s.TargetDashing, s.TargetCharging)
                : 0f;

            float idealX;
            var selfCond = v.Self.Abilities.Condition;
            float chainReach = selfCond.Slash3Ready ? 66f : 54f;
            bool midSlashChain = !s.TargetGuarding && adx <= chainReach
                && (selfCond.Slash2Ready || selfCond.Slash3Ready
                    || v.Self.CurrentActionName is nameof(GroundSlash1) or nameof(GroundSlash2));
            bool dropInFromPerch = predGap < 86f && v.Dy > 26f && s.TargetGrounded;
            bool climbCliff      = v.Dy < -32f && adx < 110f && !v.LineOfSight();

            if (midSlashChain)
            {
                // Keep stepping forward during our own GroundSlash1 -> 2 -> 3 chain so knockback
                // never pushes the opponent past PivotSlash's 53 px GroundSlash2 reach!
                idealX = v.TargetPos.X - v.Toward * 24f;
            }
            else if (dropInFromPerch || climbCliff)
            {
                // Opponent is below us (drop in from perch) or above us behind a cliff wall (close to climb face).
                idealX = v.TargetPos.X - v.Toward * 14f;
            }
            else if (threat > 0f && predGap < threat + 8f)
            {
                // Step cleanly outside active threat reach (unless backed into wall/void).
                idealX = wallBehind
                    ? (MathF.Abs(centerX - v.Me.X) > 24f ? v.Me.X + Math.Sign(centerX - v.Me.X) * 24f : v.Me.X)
                    : v.TargetPos.X - v.Toward * (threat + 14f);
            }
            else if (opening)
            {
                float desired = s.TargetGuarding ? 42f : 48f;
                idealX = v.TargetPos.X - v.Toward * desired;
            }
            else
            {
                bool postSwing = eng != null ? eng.Mode == EngagementMode.Recover : (v.FramesSinceAttack < 14 || !ApexSense.CanAttack(v, early: 1));
                float desired  = eng != null ? eng.DesiredGap : (postSwing ? 64f : 56f);

                if (closing < -20f && !postSwing) desired -= MathF.Min(8f, (-closing - 20f) * 0.10f);

                // Deterministic neutral footsies micro-weave in TipPunish/Neutral when we have space behind us.
                if (!postSwing && (eng == null || eng.Mode is EngagementMode.TipPunish or EngagementMode.Neutral)
                    && !wallBehind && adx <= 8.5f * Tile)
                {
                    int cycle = (v.Frame + v.Self.Team * 19) % 40;
                    if (cycle < 12)      desired -= 5f;
                    else if (cycle < 28) desired += 5f;
                }

                if (wallBehind && desired > 52f) desired = 52f;

                idealX = v.Me.X + v.Toward * (predGap - desired);
                if (predGap < 96f && !v.LineOfSight())
                    idealX = v.TargetPos.X - v.Toward * 22f;
            }

            // Never choose to backpedal into a wall or abyss rim.
            if ((idealX - v.Me.X) * v.Toward < 0f && wallBehind)
                idealX = v.Me.X;

            // Preserve exact continuous footsies spacing in close/mid level exchanges when safely
            // inside the outer rims (keeping feet planted for crisp StandingSlash/Grab/Parry instead
            // of hopping onto crater ledges!), nudged gently by SpaceField's Bellman gradient.
            bool safeFromOuterRims = !onVoid || (grid != null
                && grid.SelfOuterRimLeft > 5.5f * Tile && grid.SelfOuterRimRight > 5.5f * Tile);
            bool dropInFromStep = dropInFromPerch || (onVoid && v.Dy > 18f && adx < 135f && !oppOnSatellite);
            bool useContinuous = v.Grounded
                && ((safeFromOuterRims && !dropInFromStep && predGap < 125f && MathF.Abs(v.Dy) <= 22f)
                    || (onVoid && dropInFromStep));
            Vector2 chosen = useContinuous
                ? SafeContinuousTarget(v, grid, nav, space, idealX)
                : SelectSpaceFieldColumn(v, grid, nav, space, idealX, dropInFromStep, tightMelee: predGap < 90f);
            if (onVoid)
            {
                float margin = (s.TargetPinned || dropInFromStep) ? 2f : 4.5f;
                chosen.X = ClampToOuterRim(v, grid, ctx.Void, chosen.X, margin);
            }

            float spaceVal = space != null && nav != null
                ? Math.Clamp(space.SampleValMe(nav, chosen) * 0.4f, -0.5f, 1.0f)
                : 0.25f;

            var footState = new TacticalState
            {
                Advantage      = ctx.Advantage,
                SelfSpaceValue = spaceVal,
                CenterControl  = Math.Clamp(1f - MathF.Abs(chosen.X - centerX) / 240f, -0.3f, 0.7f),
                OppRimDanger   = grid != null ? grid.OppVoidLaunchDanger * 0.45f : 0f,
                UrgencyBonus   = opening ? 0.55f : dropInFromPerch ? 0.65f : 0.42f,
            };
            bool footAllowJump = eng == null || eng.AllowJump || dropInFromStep;
            EmitMove(into, "MoveFootsies", chosen, allowJump: footAllowJump, in footState);
        }

        // ── 6. Anti-Stall & Island Edge Press (Move channel) ─────────────────
        // Never let MovePress override Recover or HoldForProjectile and walk into Pivot's grab!
        bool canPress = eng == null || (eng.Mode != EngagementMode.Recover && eng.Mode != EngagementMode.HoldForProjectile);
        bool stallTimeout = ctx.FramesSinceDamageDealt >= 90;
        bool oppCamping   = adx > 95f && closing < 15f;
        bool perchedIdle  = v.Dy > 18f && adx < 135f && ctx.FramesSinceDamageDealt >= 45;
        bool oppNearRim   = onVoid && (s.TargetPinned || (grid != null && grid.OppOuterBackRim < 11f * Tile));

        if (canPress && (stallTimeout || oppCamping || perchedIdle || oppNearRim))
        {
            float targetGap = perchedIdle ? 20f : (oppNearRim && !s.TargetGuarding ? 54f : 48f);
            Vector2 pressTarget = new Vector2(v.TargetPos.X - v.Toward * targetGap, v.TargetPos.Y);
            if ((onVoid && !perchedIdle) && space != null && nav != null && space.BestPressNode >= 0 && space.BestPressNode < nav.NodeCount)
            {
                var pNode = TacticalNavData.NodeWorldPos(nav.Nodes[space.BestPressNode]);
                if (Vector2.Distance(pNode, v.TargetPos) + 12f < Vector2.Distance(v.Me, v.TargetPos))
                    pressTarget = pNode;
            }
            if (onVoid)
            {
                float margin = (s.TargetPinned || oppNearRim || perchedIdle) ? 2f : 3.5f;
                pressTarget.X = ClampToOuterRim(v, grid, ctx.Void, pressTarget.X, margin);
            }

            float urgency = 0.40f
                + (stallTimeout ? Math.Clamp((ctx.FramesSinceDamageDealt - 75) / 90f, 0.35f, 1.25f) : 0f)
                + (perchedIdle ? 0.55f : 0f)
                + (oppCamping ? 0.35f : 0f)
                + (oppNearRim ? 0.42f : 0f);

            var pressState = new TacticalState
            {
                Advantage      = ctx.Advantage,
                SelfSpaceValue = space != null && nav != null ? Math.Clamp(space.SampleValMe(nav, pressTarget) * 0.4f, -0.4f, 1.0f) : 0.3f,
                CenterControl  = Math.Clamp(1f - MathF.Abs(pressTarget.X - centerX) / 240f, -0.2f, 0.6f),
                OppRimDanger   = grid != null ? grid.OppVoidLaunchDanger * 0.65f : 0f,
                UrgencyBonus   = urgency,
            };
            bool pressAllowJump = eng == null || eng.AllowJump || perchedIdle;
            EmitMove(into, "MovePress", pressTarget, allowJump: pressAllowJump, in pressState);
        }
    }

    // Clamps desiredX strictly inside TRUE OUTER void rims (never clamping behind narrow
    // 1..5 tile internal fissures on fractured_island so NavMoveExecutor can hop across!).
    private static float ClampToOuterRim(BotView v, LocalGridData grid, VoidGuard vg, float desiredX, float marginTiles)
    {
        if (grid == null || !grid.OnVoidStage)
            return vg != null ? vg.ClampX(v, desiredX, (int)MathF.Ceiling(marginTiles)) : desiredX;

        float marginPx = marginTiles * Tile;
        float minX = float.IsFinite(grid.SelfOuterRimLeft)
            ? v.Me.X - MathF.Max(0f, grid.SelfOuterRimLeft - marginPx)
            : float.NegativeInfinity;
        float maxX = float.IsFinite(grid.SelfOuterRimRight)
            ? v.Me.X + MathF.Max(0f, grid.SelfOuterRimRight - marginPx)
            : float.PositiveInfinity;
        if (minX > maxX) return v.Me.X;
        return Math.Clamp(desiredX, minX, maxX);
    }

    // Keeps exact continuous X for tight footsies while nudging clear of hostile spikes/hazards
    // and applying a bounded (+/- 8 px) SpaceField Bellman gradient nudge so SpaceField guides precision spacing.
    private static Vector2 SafeContinuousTarget(BotView v, LocalGridData grid, TacticalNavData nav, SpaceFieldData space, float idealX)
    {
        if (space != null && nav != null && nav.NodeCount > 0)
        {
            float vL = space.SampleValMe(nav, new Vector2(idealX - Tile, v.Me.Y));
            float vR = space.SampleValMe(nav, new Vector2(idealX + Tile, v.Me.Y));
            float grad = vR - vL;
            if (MathF.Abs(grad) > 0.12f)
                idealX += Math.Clamp(grad * 6f, -8f, 8f);
        }
        if (grid == null) return new Vector2(idealX, v.Me.Y);
        int gx = (int)MathF.Floor(idealX / Tile);
        int gy = (int)MathF.Floor(v.Me.Y / Tile);
        int fl = grid.GetFloorRow(gx);
        bool bad = (fl >= 0 && grid.IsHostileSpike(gx, fl)) || grid.GetHazardDanger(gx, gy) > 0.25f;
        if (!bad) return new Vector2(idealX, v.Me.Y);
        for (int k = 1; k <= 3; k++)
        {
            int c1 = gx - v.Toward * k;
            int f1 = grid.GetFloorRow(c1);
            if (f1 >= 0 && !grid.IsHostileSpike(c1, f1) && grid.GetHazardDanger(c1, gy) <= 0.25f)
                return new Vector2((c1 + 0.5f) * Tile, v.Me.Y);
        }
        return new Vector2(idealX, v.Me.Y);
    }

    private static Vector2 SelectSpaceFieldColumn(
        BotView v, LocalGridData grid, TacticalNavData nav, SpaceFieldData space, float idealX, bool commitDrop, bool tightMelee)
    {
        if (!v.Grounded || nav == null || space == null || nav.NodeCount == 0 || space.NodeCount != nav.NodeCount)
            return new Vector2(idealX, v.Me.Y);

        float maxDeviation = tightMelee ? 1.5f * Tile : 4.5f * Tile;
        float valWeight    = tightMelee ? 0.18f : 0.65f;
        float distWeight   = tightMelee ? 1.45f : 0.85f;

        float wantedX = Math.Clamp(idealX, v.Me.X - 9f * Tile, v.Me.X + 9f * Tile);
        int bestIdx = -1;
        float bestScore = float.NegativeInfinity;

        for (int i = 0; i < nav.NodeCount; i++)
        {
            var wp = TacticalNavData.NodeWorldPos(nav.Nodes[i]);
            float distWanted = MathF.Abs(wp.X - wantedX);
            if (distWanted > maxDeviation) continue;
            if (MathF.Abs(wp.Y - v.Me.Y) > 4.5f * Tile) continue;
            // In tight melee, don't leap up onto a higher ledge unless opponent is actually up there.
            if (tightMelee && wp.Y < v.Me.Y - 2f * Tile && v.TargetPos.Y > v.Me.Y - 1.5f * Tile) continue;

            // Skip cells with active siege/TNT/projectile danger.
            if (grid != null && grid.GetHazardDanger(nav.Nodes[i].X, nav.Nodes[i].Y) > 0.2f) continue;

            float score = space.ValMe[i] * valWeight - (distWanted / maxDeviation) * distWeight;

            // Penalize dipping into craters relative to current elevation unless committing to drop in.
            float dropPx = wp.Y - v.Me.Y;
            if (!commitDrop && dropPx > Tile)
                score -= Math.Clamp(dropPx / (3f * Tile), 0f, 1f) * 0.45f;

            // Slight preference for columns with clear sightline to opponent.
            if (MathF.Abs(v.Dx) < 260f && v.FirstSolidAlong(wp, v.TargetPos).HasValue)
                score -= 0.28f;

            if (score > bestScore)
            {
                bestScore = score;
                bestIdx   = i;
            }
        }

        return bestIdx >= 0 ? TacticalNavData.NodeWorldPos(nav.Nodes[bestIdx]) : new Vector2(idealX, v.Me.Y);
    }

    private void EmitMove(List<TacticProposal> into, string tag, Vector2 target, bool allowJump, in TacticalState state)
    {
        var prop = new TacticProposal
        {
            ProposerName = Name,
            Tag          = tag,
            Channel      = ResourceChannel.Move,
            MoveTarget   = target,
            AllowJump    = allowJump,
        };
        prop.SetUniformOutcome(in state);
        into.Add(prop);
    }

    // Reserved Jump -> DoubleJump -> AirDash crossing across 4-7 tile fissures on fractured_island.
    private sealed class FissureCrossExecutor : IExecutor
    {
        public string Name => "FissureCross";
        public bool IsAttack => false;
        public bool CompletedSuccessfully { get; private set; }

        private int   _pendingDir;
        private float _pendingLanding;
        private float _pendingTop;

        private int   _dir;
        private int   _start;
        private int   _dash;
        private float _landing;
        private float _top;

        public void Configure(int dir, float landing, float top)
        {
            _pendingDir     = dir;
            _pendingLanding = landing;
            _pendingTop     = top;
        }

        public void Begin(BotContext ctx)
        {
            _dir     = _pendingDir;
            _landing = _pendingLanding;
            _top     = _pendingTop;
            _start   = ctx.View.Frame;
            _dash    = _start - 10;
            CompletedSuccessfully = false;
        }

        public bool Step(BotContext ctx, ref PlayerInput input)
        {
            var v = ctx.View;
            int age = v.Frame - _start;
            float left = (_landing - v.Me.X) * _dir;
            if (age > 90 || v.Self.Combat.Helpless || v.Self.Combat.HitstunActive
                || v.Me.Y > _top + 4f * Tile || left < 0f || (age > 4 && v.Grounded))
            {
                CompletedSuccessfully = left < 16f || (age > 4 && v.Grounded);
                return false;
            }
            BotInput.Move(ref input, _dir);
            var ab = v.Self.Abilities;
            bool launch = age < 11;
            bool second = age >= 18 && age <= 28 && left > 28f;
            if (age >= 35 && !ab.HasDashed && left > 33f && !v.Previous.Space && _dash < _start)
                _dash = v.Frame;
            bool dash = _dash >= _start && v.Frame - _dash <= 1;
            input.MouseWorldPosition = v.Me + new Vector2(_dir * 90f, -17f);
            input.Shift = dash;
            input.Space = launch || second || v.Frame == _dash;
            return true;
        }

        public void Abort(BotContext ctx, ref PlayerInput input)
        {
            CompletedSuccessfully = false;
        }
    }
}
