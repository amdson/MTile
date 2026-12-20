using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Proactive & defensive block-constraint proposer consuming SpaceFieldData.Candidates:
//   * CapLid / ChokeWall: severs opponent escape edges (evaluated via 4-reply Intent Matrix)
//   * BackstopWall + TwoStep BackstopLaunch: places stone backstop behind opponent then immediately
//     launches them into it with Stab or Grab for wall-slam crush + stun!
//   * CoverKerb / StepEscape: quick defensive separator or corner-escape step-block at disadvantage.
public sealed class BlockConstrainProposer : IProposer
{
    public string Name => "BlockConstrain";
    private readonly SpikeStripExecutor  _spikeStripExec  = new();
    private readonly CrystalWaveExecutor _crystalWaveExec = new();

    public void Propose(BotContext ctx, List<TacticProposal> into)
    {
        var v     = ctx.View;
        var s     = ctx.Sense;
        var grid  = ctx.Get<LocalGridData>();
        var space = ctx.Get<SpaceFieldData>();

        if (!v.Grounded || v.Self.SeedBarActive) return;

        var combat = v.Self.Combat;
        if (combat.HitstunActive || combat.StunActive || combat.GrabbedActive || combat.GuardCharged) return;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me)) return;
        if (ApexSense.IsImminentTntDanger(v, v.Me)) return;
        if (s.IncomingProj != null && s.ProjEtaFrames <= 14f) return;

        // Never stop to build while edge-guarding an off-stage opponent.
        if (s.TargetOffStage || (grid != null && grid.OppOffStage)) return;

        float adx     = MathF.Abs(v.Dx);
        float closing = s.Closing(v);

        // Never freeze mid-swing when opponent is actively attacking point-blank or helpless in melee.
        if (adx < 65f && s.TargetAttacking) return;
        if (adx < 68f && s.TargetHelpless) return;

        var meters = v.Self.Abilities.Meters;
        float availMeter = meters.BuildMove + meters.EruptMove;
        float selfVoidDanger = grid != null ? grid.SelfVoidLaunchDanger : 0f;
        float oppVoidDanger  = grid != null ? grid.OppVoidLaunchDanger  : 0f;

        // Proactive forward-rippling crystal spike strip (3–4 cells) at close-mid range,
        // and charged sweeping crystal wave avalanche at mid-long range!
        ProposeSpikeStrip(ctx, adx, oppVoidDanger, into);
        ProposeCrystalWave(ctx, adx, oppVoidDanger, into);

        if (space == null || space.Candidates.Count == 0) return;

        for (int i = 0; i < space.Candidates.Count; i++)
        {
            var cand = space.Candidates[i];
            if (cand.Cells.Count < 2 || availMeter < cand.MeterCost) continue;
            // Verify build reach for EVERY cell before entering the Intent Matrix so unreachable
            // backstops / crater lids never waste scoring or execution frames!
            if (!AllCellsInReach(v.Me, cand.Cells)) continue;

            float meterNorm = Math.Clamp(cand.MeterCost / 20f, 0f, 1f);

            switch (cand.Kind)
            {
                case BlockConstraintKind.CapLid:
                case BlockConstraintKind.ChokeWall:
                    ProposeConstraintWall(ctx, cand, adx, closing, meterNorm, selfVoidDanger, oppVoidDanger, into);
                    break;

                case BlockConstraintKind.BackstopWall:
                    ProposeBackstop(ctx, cand, adx, closing, availMeter, meterNorm, selfVoidDanger, oppVoidDanger, into);
                    break;

                case BlockConstraintKind.CoverKerb:
                    ProposeCoverKerb(ctx, cand, adx, meterNorm, into);
                    break;

                case BlockConstraintKind.StepEscape:
                    ProposeStepEscape(ctx, cand, space, selfVoidDanger, meterNorm, into);
                    break;
            }
        }
    }

    private void ProposeConstraintWall(
        BotContext ctx,
        BlockConstraintCandidate cand,
        float adx,
        float closing,
        float meterNorm,
        float selfVoidDanger,
        float oppVoidDanger,
        List<TacticProposal> into)
    {
        var space = ctx.Get<SpaceFieldData>();
        var grid  = ctx.Get<LocalGridData>();
        bool isLid = cand.Kind == BlockConstraintKind.CapLid;

        // Only build constraining walls when they genuinely trap/cut a cornered, cratered, rim-pinned,
        // or passive opponent at safe distance — never stop to build mid-neutral while rushed!
        bool oppTrappedOrPinned = (space != null && space.OppCornered > 0.62f)
                               || (grid != null && grid.OnVoidStage && grid.OppOuterBackRim < 10f * Chunk.TileSize)
                               || (isLid && ctx.View.Dy > 8f);
        bool safeMidConstrain   = adx >= 122f && closing < 10f && cand.MobilityCut >= 0.48f;
        if (!oppTrappedOrPinned && !safeMidConstrain) return;
        // CapLid over a pit/crater needs closer range (36..85 px) so cells actually sit inside build reach!
        float minAdx = (isLid && ctx.View.Dy >= 14f) ? 36f : 82f;
        if (cand.MobilityCut < (isLid ? 0.24f : 0.46f)) return;
        if (adx < minAdx || (!isLid && adx < 120f && closing > 15f)) return;

        string tag = isLid ? "CapLid" : "ChokeWall";
        var exec = new BuildCellsExecutor(cand.Cells, cand.TileType, maxFrames: 24, isAttack: false, name: tag);

        float cut = cand.MobilityCut;

        // Close-range building risks getting rushed during the ~10-14f stroke.
        float rushTaken = adx < 96f ? 0.46f : adx < 125f ? 0.24f : 0.06f;
        float rushExp   = adx < 96f ? 0.65f : adx < 125f ? 0.36f : 0.16f;

        var baseState = new TacticalState
        {
            Advantage      = ctx.Advantage,
            MeterSpent     = meterNorm,
            SelfRimDanger  = selfVoidDanger * 0.70f,
            OppRimDanger   = oppVoidDanger * 0.45f,
            IsSetup        = true,
        };

        // Pure setup walls deal 0 direct HP — value comes honestly from OppMobilityCut & space control.
        var jmp = baseState;
        jmp.OppMobilityCut  = Math.Clamp(cut * (isLid ? 1.40f : 1.15f), 0f, 1f);
        jmp.OppSpaceValue   = -0.45f;
        jmp.CenterControl   = 0.20f;
        jmp.ExposurePenalty = 0.12f;

        var bck = baseState;
        bck.OppMobilityCut  = Math.Clamp(cut * (isLid ? 0.95f : 1.25f), 0f, 1f);
        bck.OppSpaceValue   = -0.40f;
        bck.CenterControl   = 0.25f;
        bck.ExposurePenalty = 0.10f;

        var grd = baseState;
        grd.OppMobilityCut  = cut * 0.90f;
        grd.OppSpaceValue   = -0.30f;
        grd.ExposurePenalty = 0.10f;

        var rush = baseState;
        rush.OppMobilityCut  = cut * 0.45f;
        rush.ExpectedTaken   = rushTaken;
        rush.ExposurePenalty = rushExp;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = tag,
            Channel        = ResourceChannel.ActAndMove,
            Executor       = exec,
            CooldownFrames = 115,
            IsAttack       = false,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeBackstop(
        BotContext ctx,
        BlockConstraintCandidate cand,
        float adx,
        float closing,
        float availMeter,
        float meterNorm,
        float selfVoidDanger,
        float oppVoidDanger,
        List<TacticProposal> into)
    {
        if (cand.BackstopValue < 0.30f) return;

        var v = ctx.View;
        var s = ctx.Sense;

        var probePlain = BallisticProbes.ProbeStab(v, v.TargetPos, new Vector2(v.Toward, 0f));
        var probe = BallisticProbes.ProbeStab(v, v.TargetPos, new Vector2(v.Toward, 0f), extraSolidCells: cand.Cells);
        // Never build a backstop wall that would SAVE an opponent who would otherwise ring out!
        if (probePlain.VoidRingOut && !probe.VoidRingOut) return;
        float slamPot = probe.WallSlam ? 0.88f : cand.BackstopValue * 0.55f;

        // 1. Standalone BackstopWall proposal (only when ballistic probe confirms real wall-slam).
        if (probe.WallSlam && adx >= 60f)
        {
            var exec = new BuildCellsExecutor(cand.Cells, cand.TileType, maxFrames: 24, isAttack: false, name: "BackstopWall");
            float rushTaken = adx < 80f ? 0.38f : adx < 115f ? 0.18f : 0.04f;
            float rushExp   = adx < 80f ? 0.54f : adx < 115f ? 0.30f : 0.12f;

            var baseState = new TacticalState
            {
                Advantage         = ctx.Advantage,
                MeterSpent        = meterNorm,
                SelfRimDanger     = selfVoidDanger * 0.65f,
                OppRimDanger      = oppVoidDanger * 0.35f,
                WallSlamPotential = slamPot * 0.72f,
                IsSetup           = true,
            };

            var bck = baseState;
            bck.OppMobilityCut  = Math.Clamp(cand.MobilityCut + 0.30f, 0f, 1f);
            bck.ExposurePenalty = 0.10f;

            var grd = baseState;
            grd.OppMobilityCut  = Math.Clamp(cand.MobilityCut + 0.25f, 0f, 1f);
            grd.ExposurePenalty = 0.10f;

            var jmp = baseState;
            jmp.WallSlamPotential = slamPot * 0.30f;
            jmp.OppMobilityCut    = cand.MobilityCut * 0.65f;
            jmp.ExposurePenalty   = 0.18f;

            var rush = baseState;
            rush.WallSlamPotential = slamPot * 0.40f;
            rush.ExpectedTaken     = rushTaken;
            rush.ExposurePenalty   = rushExp;

            into.Add(new TacticProposal
            {
                ProposerName   = Name,
                Tag            = "BackstopWall",
                Channel        = ResourceChannel.ActAndMove,
                Executor       = exec,
                CooldownFrames = 110,
                IsAttack       = false,
                HasReplyMatrix = true,
                OutcomeRush    = rush,
                OutcomeGuard   = grd,
                OutcomeJump    = jmp,
                OutcomeBackoff = bck,
            });
        }

        // 2. Two-step BackstopLaunch plan: place Stone backstop -> immediate Stab or Grab launch!
        if (cand.BackstopValue > 0.5f && s.TargetGrounded && adx <= 110f && MathF.Abs(v.Dy) <= 32f
            && ApexSense.CanAttack(v, early: 1) && !(adx < 54f && closing > 35f))
        {
            TileType wallMat = availMeter >= MaterialStrengths.BuildCostFor(TileType.Stone) * cand.Cells.Count
                ? TileType.Stone
                : cand.TileType;
            var setupExec = new BuildCellsExecutor(cand.Cells, wallMat, maxFrames: 22, isAttack: false, name: "BackstopStone");

            bool useGrab = adx <= 56f && !s.TargetUngrabbable && (s.TargetGuarding || adx <= 46f);
            IExecutor payoffExec = useGrab
                ? new ManeuverExecutor(new ApexGrab(s) { NeutralReach = 52f }, "BackstopGrab", isAttack: true)
                : new ManeuverExecutor(new ApexStab(s), "BackstopStab", isAttack: true);

            // Capture starting delayed opponent position for the premise predicate (zero live target reads).
            var originTarget = v.TargetPos;
            Func<BotContext, bool> premise = c =>
            {
                var cv = c.View;
                if (cv.Self.Combat.HitstunActive || cv.Self.Combat.StunActive || cv.Self.Combat.GrabbedActive)
                    return false;
                if (Vector2.Distance(cv.TargetPos, originTarget) > 75f)
                    return false;
                // Bail if opponent jumped high above the backstop wall.
                if (originTarget.Y - cv.TargetPos.Y > 36f)
                    return false;
                return true;
            };

            var twoStep = new TwoStepExecutor("BackstopLaunch", setupExec, payoffExec, premise, maxFrames: 95);
            float comboSlam = probe.WallSlam ? 1.0f : 0.78f;

            var baseCombo = new TacticalState
            {
                Advantage     = ctx.Advantage,
                MeterSpent    = meterNorm,
                SelfRimDanger = selfVoidDanger * 0.65f,
                OppRimDanger  = oppVoidDanger * 0.45f,
                BreaksGuard   = true,
            };

            var grd = baseCombo;
            grd.ExpectedDealt     = 1.05f;
            grd.WallSlamPotential = comboSlam;
            grd.OppMobilityCut    = Math.Clamp(cand.MobilityCut + 0.30f, 0f, 1f);
            grd.ExposurePenalty   = 0.14f;

            var bck = baseCombo;
            bck.ExpectedDealt     = 0.85f;
            bck.WallSlamPotential = comboSlam * 0.90f;
            bck.OppMobilityCut    = Math.Clamp(cand.MobilityCut + 0.35f, 0f, 1f);
            bck.ExposurePenalty   = 0.16f;

            var rush = baseCombo;
            rush.ExpectedDealt     = 0.62f;
            rush.ExpectedTaken     = adx < 68f ? 0.34f : 0.18f;
            rush.WallSlamPotential = comboSlam * 0.60f;
            rush.ExposurePenalty   = adx < 68f ? 0.42f : 0.24f;

            var jmp = baseCombo;
            jmp.ExpectedDealt     = 0.20f;
            jmp.ExpectedTaken     = 0.14f;
            jmp.WallSlamPotential = 0.15f;
            jmp.ExposurePenalty   = 0.32f;

            into.Add(new TacticProposal
            {
                ProposerName   = Name,
                Tag            = "BackstopLaunch",
                Channel        = ResourceChannel.ActAndMove,
                Executor       = twoStep,
                CooldownFrames = 90,
                IsAttack       = true,
                HasReplyMatrix = true,
                OutcomeRush    = rush,
                OutcomeGuard   = grd,
                OutcomeJump    = jmp,
                OutcomeBackoff = bck,
            });
        }
    }

    private void ProposeCoverKerb(
        BotContext ctx,
        BlockConstraintCandidate cand,
        float adx,
        float meterNorm,
        List<TacticProposal> into)
    {
        var s = ctx.Sense;
        bool wantCover = ctx.Advantage < -0.20f || s.OpposingSpitterHasLos;
        if (!wantCover || adx < 115f) return;

        var exec = new BuildCellsExecutor(cand.Cells, cand.TileType, maxFrames: 20, isAttack: false, name: "CoverKerb");
        float defBoost = (ctx.Advantage < -0.20f ? (-ctx.Advantage) * 0.28f : 0f)
                       + (s.OpposingSpitterHasLos ? 0.35f : 0f);

        var baseState = new TacticalState
        {
            Advantage      = ctx.Advantage,
            MeterSpent     = meterNorm,
            SelfSpaceValue = 0.35f,
            CenterControl  = 0.12f,
            IsDefensive    = true,
            IsSetup        = true,
            UrgencyBonus   = 0.12f + defBoost,
        };

        var bck  = baseState; bck.ExposurePenalty  = 0.08f;
        var grd  = baseState; grd.ExposurePenalty  = 0.08f;
        var rush = baseState; rush.ExpectedTaken   = adx < 135f ? 0.18f : 0.04f; rush.ExposurePenalty = 0.20f;
        var jmp  = baseState; jmp.ExpectedTaken    = 0.08f; jmp.ExposurePenalty  = 0.18f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "CoverKerb",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = exec,
            CooldownFrames = 135,
            IsAttack       = false,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeStepEscape(
        BotContext ctx,
        BlockConstraintCandidate cand,
        SpaceFieldData space,
        float selfVoidDanger,
        float meterNorm,
        List<TacticProposal> into)
    {
        // Only build a step-escape block when truly trapped in a pit/behind a wall (never on open
        // flat island floor where placing a block between us and center forces us to Breach it!).
        var v = ctx.View;
        float adx = MathF.Abs(v.Dx);
        bool reallyBlocked = ctx.Sense.WallBehind(v) || (space.SelfCornered > 0.72f && !v.LineOfSight());
        bool wantStep = adx >= 68f && reallyBlocked;
        if (!wantStep) return;

        var exec = new BuildCellsExecutor(cand.Cells, cand.TileType, maxFrames: 18, isAttack: false, name: "StepEscape");
        float urgency = 0.15f + space.SelfCornered * 0.35f + selfVoidDanger * 0.30f;

        var baseState = new TacticalState
        {
            Advantage       = ctx.Advantage,
            MeterSpent      = meterNorm,
            SelfMobility    = 0.55f,
            SelfSpaceValue  = 0.40f,
            HeightAdvantage = 0.35f,
            CenterControl   = 0.25f,
            IsDefensive     = true,
            IsSetup         = true,
            UrgencyBonus    = urgency,
        };

        var bck  = baseState; bck.ExposurePenalty  = 0.08f;
        var grd  = baseState; grd.ExposurePenalty  = 0.08f;
        var jmp  = baseState; jmp.ExpectedTaken    = 0.12f; jmp.ExposurePenalty  = 0.20f;
        var rush = baseState; rush.ExpectedTaken   = 0.28f; rush.ExposurePenalty = 0.32f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "StepEscape",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = exec,
            CooldownFrames = 115,
            IsAttack       = false,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeSpikeStrip(BotContext ctx, float adx, float oppVoidDanger, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        if (adx < 48f || adx > 165f || MathF.Abs(v.Dy) > 52f) return;
        var m = v.Self.Abilities.Meters;
        if (!m.CanAfford(TileType.Spike)) return;
        if (!ctx.Scheduler.CanPressFresh(ButtonMask.RightClick, v.Frame) || !ctx.Scheduler.CanBeDown(ButtonMask.Shift, v.Frame)) return;

        var me = BotView.Cell(v.Me);
        int dir = v.Toward;
        int row = BarrierPlanner.GroundRow(v, me.X, me.Y, 5);
        if (row < 0) return;

        float gap = s.PredictedGap(v, 4f);
        int startOff = gap < 44f ? 1 : 2;
        int sx = me.X + dir * startOff;
        int sy = BarrierPlanner.GroundRow(v, sx, row - 2, 6) - 1;
        if (sy < 0 || !v.Sim.Chunks.GetCellState(sx, sy).IsOpen()) return;
        if (!BarrierPlanner.InReach(v.Me, new Point(sx, sy))) return;

        // Place the root near us and chain forward toward the opponent (3–4 cells, curving
        // 1 cell upward at the tip if they are jumping/elevated) so the crystal wave sweeps
        // straight toward them and leaves rooting ground thorns across their approach/retreat.
        int maxLen = Math.Min(4, Math.Max(2, (int)((m.BuildMove + m.EruptMove) / MaterialStrengths.SpikeBuildCost)));
        var pts = new List<Point>(maxLen) { new Point(sx, sy) };
        int curX = sx, curY = sy;
        for (int k = 1; k < maxLen; k++)
        {
            if (k == maxLen - 1 && (v.Dy < -14f || !v.TargetGrounded) && v.Sim.Chunks.GetCellState(curX, curY - 1).IsOpen())
            {
                pts.Add(new Point(curX, curY - 1));
                break;
            }
            int nx = curX + dir;
            if (!v.Sim.Chunks.GetCellState(nx, curY).IsOpen()) break;
            pts.Add(new Point(nx, curY));
            curX = nx;
        }
        if (pts.Count < 2) return;

        _spikeStripExec.Configure(pts.ToArray());

        var baseState = new TacticalState
        {
            Advantage         = ctx.Advantage,
            ExpectedDealt     = 0.88f + oppVoidDanger * 0.25f + (pts.Count >= 3 ? 0.14f : 0f),
            OppMobilityCut    = 0.44f,
            OppRimDanger      = oppVoidDanger * 0.55f,
            WallSlamPotential = 0.35f,
            MeterSpent        = 0.14f,
            IsSetup           = true,
            UrgencyBonus      = 0.46f,
        };
        var rush = baseState; rush.ExpectedDealt += 0.28f; rush.ExpectedTaken = 0.08f; rush.ExposurePenalty = 0.10f;
        var bck  = baseState; bck.ExposurePenalty = 0.08f;
        var grd  = baseState; grd.ExposurePenalty = 0.05f;
        var jmp  = baseState; jmp.ExpectedDealt  += 0.22f; jmp.ExposurePenalty = 0.08f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "SpikeStrip",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _spikeStripExec,
            CooldownFrames = 75,
            IsAttack       = true,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private void ProposeCrystalWave(BotContext ctx, float adx, float oppVoidDanger, List<TacticProposal> into)
    {
        var v = ctx.View;
        var s = ctx.Sense;
        if (adx < 85f || adx > 270f || MathF.Abs(v.Dy) > 55f) return;
        var m = v.Self.Abilities.Meters;
        if (!m.CrystalWaveReady || m.Build < 40f) return;
        if (s.PredictedGap(v, 18f) < 68f) return;
        if (!ctx.Scheduler.CanPressFresh(ButtonMask.RightClick, v.Frame)) return;
        if (!FindCrystalWaveLine(v, out var origin, out var dir)) return;

        _crystalWaveExec.Configure(origin, dir, v.Toward);

        bool pressureTarget = s.TargetGuarding || s.TargetRanged || s.TargetBack <= 10f * Chunk.TileSize || !v.LineOfSight();
        var baseState = new TacticalState
        {
            Advantage         = ctx.Advantage,
            ExpectedDealt     = (pressureTarget ? 1.18f : 0.92f) + oppVoidDanger * 0.25f,
            OppMobilityCut    = 0.55f,
            OppRimDanger      = oppVoidDanger * 0.50f,
            MeterSpent        = 0.28f,
            IsSetup           = true,
            UrgencyBonus      = pressureTarget ? 0.45f : 0.25f,
        };
        var rush = baseState; rush.ExpectedTaken = 0.28f; rush.ExposurePenalty = 0.22f;
        var bck  = baseState; bck.ExpectedDealt += 0.20f; bck.ExposurePenalty = 0.06f;
        var grd  = baseState; grd.ExpectedDealt += 0.26f; grd.ExposurePenalty = 0.04f;
        var jmp  = baseState; jmp.ExposurePenalty = 0.10f;

        into.Add(new TacticProposal
        {
            ProposerName   = Name,
            Tag            = "CrystalWave",
            Channel        = ResourceChannel.ActAndMove,
            Executor       = _crystalWaveExec,
            CooldownFrames = 95,
            IsAttack       = true,
            HasReplyMatrix = true,
            OutcomeRush    = rush,
            OutcomeGuard   = grd,
            OutcomeJump    = jmp,
            OutcomeBackoff = bck,
        });
    }

    private static bool FindCrystalWaveLine(BotView v, out Vector2 origin, out Vector2 dir)
    {
        const int T = Chunk.TileSize;
        var tc = BotView.Cell(v.TargetPos);
        var me = BotView.Cell(v.Me);
        int lead = Math.Clamp(3 + (int)(-v.Toward * v.TargetVel.X * 0.35f / T), 2, 6);
        for (int i = 0; i <= lead + 6; i++)
        {
            int k = i <= lead ? lead - i : i;
            int x = tc.X - k * v.Toward;
            if ((x - me.X) * v.Toward < 2) continue;
            int y = BarrierPlanner.GroundRow(v, x, tc.Y - 4, 12);
            if (y < 0 || v.Solid(x, y - 1)) continue;
            origin = BotView.CellCenter(new Point(x, y - 1));
            for (int angle = 0; angle < 2; angle++)
            {
                dir = Vector2.Normalize(new Vector2(v.Toward, -0.18f - angle * 0.22f));
                if (AvalancheLauncher.FindChargePoint(v, origin, dir, 3 * T, out _)) return true;
            }
        }
        origin = default;
        dir = default;
        return false;
    }

    private static bool AllCellsInReach(Vector2 me, List<Point> cells)
    {
        for (int i = 0; i < cells.Count; i++)
            if (!BarrierPlanner.InReach(me, cells[i])) return false;
        return true;
    }

    private sealed class SpikeStripExecutor : IExecutor
    {
        public string Name => "SpikeStrip";
        public bool IsAttack => true;
        public bool CompletedSuccessfully { get; private set; }

        private Point[] _pendingCells;
        private Point[] _cells;
        private int     _step;

        public void Configure(Point[] cells) => _pendingCells = cells;

        public void Begin(BotContext ctx)
        {
            _cells = _pendingCells;
            _step  = 0;
            CompletedSuccessfully = false;
        }

        public bool Step(BotContext ctx, ref PlayerInput input)
        {
            var v = ctx.View;
            if (_cells == null || _step >= _cells.Length || !v.Self.Abilities.Meters.CanAfford(TileType.Spike))
                return false;
            BarrierPlanner.PressPicker(ref input, TileType.Spike);
            input.Shift = input.RightClick = true;
            input.MouseWorldPosition = BotView.CellCenter(_cells[_step]);
            _step++;
            if (_step >= _cells.Length)
            {
                CompletedSuccessfully = true;
                return false;
            }
            return true;
        }

        public void Abort(BotContext ctx, ref PlayerInput input)
        {
            input.RightClick = false;
            input.Shift = false;
            CompletedSuccessfully = false;
        }
    }

    private sealed class CrystalWaveExecutor : IExecutor
    {
        public string Name => "CrystalWave";
        public bool IsAttack => true;
        public bool CompletedSuccessfully { get; private set; }

        private readonly AvalancheLauncher _launcher = new()
        {
            PreferredMaterial = TileType.Spike,
            PullSpeed         = 12f,
        };
        private Vector2 _pendingOrigin, _pendingDir;
        private int     _pendingSide, _side;

        public void Configure(Vector2 origin, Vector2 dir, int side)
        {
            _pendingOrigin = origin;
            _pendingDir    = dir;
            _pendingSide   = side;
        }

        public void Begin(BotContext ctx)
        {
            _side = _pendingSide;
            CompletedSuccessfully = false;
            // 22 frames cleanly clears EruptMinToFire under the 30% faster 1.4 s charge ramp.
            _launcher.Plan(ctx.View, _pendingOrigin, _pendingDir, 22);
        }

        public bool Step(BotContext ctx, ref PlayerInput input)
        {
            var v = ctx.View;
            var s = ctx.Sense;
            if (!_launcher.Pulling && (v.Toward != _side || s.PredictedGap(v, 2f) < 52f || s.IncomingProj != null && s.ProjEtaFrames <= 10f))
            {
                _launcher.Cancel(ref input);
                return false;
            }
            var st = _launcher.Step(v, ref input);
            if (st == AvalancheLauncher.Status.Fired)
            {
                CompletedSuccessfully = true;
                return false;
            }
            return st == AvalancheLauncher.Status.Running;
        }

        public void Abort(BotContext ctx, ref PlayerInput input)
        {
            _launcher.Cancel(ref input);
            CompletedSuccessfully = false;
        }
    }
}
