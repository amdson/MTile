using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Proposes synchronized dual-track aerial skills via CoordinatedExecutor + BallisticProbes:
//   * RarAirWhipKick: RAR turnaround hop + overlapping 14f AirWhipKick charge for 1.2 HP tipper / guard-break / launch
//   * DoubleJumpAirHammer: double-jump apex + overlapping 14f AirHammer slam from flat ground or ledges
//   * CrossUpAirWhipKick: cross OVER guarding or corner-pinning opponent toward center + back-kick them outward
//   * DownAirPogo: airborne hover-align pogo or grounded jump-in overhead DownAirSlash
public sealed class CoordinatedAerialProposer : IProposer
{
    public string Name => "CoordinatedAerial";

    private const float Tile = Chunk.TileSize;

    // Pre-allocated CoordinatedExecutors (all tracks reset cleanly in Begin -> zero per-frame alloc).
    private readonly CoordinatedExecutor _rarWhipExec;
    private readonly CoordinatedExecutor _djHammerExec;
    private readonly CoordinatedExecutor _crossUpWhipExec;
    private readonly CoordinatedExecutor _airPogoExec;
    private readonly CoordinatedExecutor _jumpPogoExec;

    public CoordinatedAerialProposer()
    {
        _rarWhipExec     = new CoordinatedExecutor("RarAirWhipKick",      new RarHopMoveTrack(),                                  new AirWhipKickActTrack(), maxFrames: 55);
        _djHammerExec    = new CoordinatedExecutor("DoubleJumpAirHammer", new DoubleJumpApexMoveTrack(),                          new AirHammerActTrack(),   maxFrames: 68);
        _crossUpWhipExec = new CoordinatedExecutor("CrossUpAirWhipKick",  new CrossUpMoveTrack(targetOverhead: false, useAirDash: false), new AirWhipKickActTrack(), maxFrames: 56);
        _airPogoExec     = new CoordinatedExecutor("DownAirPogo",         new AirHoverAlignTrack(),                               new DownAirActTrack(),     maxFrames: 34);
        _jumpPogoExec    = new CoordinatedExecutor("DownAirPogo",         new CrossUpMoveTrack(targetOverhead: true, useAirDash: false), new DownAirActTrack(), maxFrames: 48);
    }

    public void Propose(BotContext ctx, List<TacticProposal> into)
    {
        var v     = ctx.View;
        var s     = ctx.Sense;
        var grid  = ctx.Get<LocalGridData>();
        var space = ctx.Get<SpaceFieldData>();

        var combat = v.Self.Combat;
        if (combat.BlocksAttack || combat.HitstunActive || combat.StunActive || combat.GrabbedActive || combat.GuardCharged)
            return;
        if (v.Self.SeedBarActive) return;
        if (ApexSiegeDodge.IsImminentDanger(v, v.Me)) return;
        if (ApexSense.IsImminentTntDanger(v, v.Me)) return;
        if (s.IncomingProj != null && s.ProjEtaFrames <= 12f) return;

        float adx     = MathF.Abs(v.Dx);
        float absDy   = MathF.Abs(v.Dy);
        bool  onVoid  = (grid != null && grid.OnVoidStage) || s.OnVoidStage;
        var   meCell  = BotView.Cell(v.Me);
        bool  opening = s.TargetGuarding || s.TargetRecovering || s.TargetHelpless;

        // ── 1. RarAirWhipKick ────────────────────────────────────────────────
        // High-EV surgical guard-breaker, rim-launcher, and tipper spacing mix-up (not close-range spam).
        bool canRar = (v.Grounded || (!v.Grounded && v.Facing != v.Toward))
                   && adx >= 54f && adx <= 86f && absDy <= 28f
                   && !s.TargetAttacking && !s.TargetDashing
                   && s.Action != nameof(BlockGrabAction)
                   && s.IncomingProj == null
                   && ApexSense.CanAttack(v, early: 2)
                   && HasHeadroom(v, meCell, tiles: 4);

        if (canRar && onVoid)
        {
            // Check OUTER void rim ahead so 2-tile fractured_island fissures don't block valid RAR kicks.
            float rimAhead = v.Toward > 0 ? (grid != null ? grid.SelfOuterRimRight : s.RimRight)
                                          : (grid != null ? grid.SelfOuterRimLeft  : s.RimLeft);
            if (rimAhead < 5.5f * Tile) canRar = false;
        }

        if (canRar)
        {
            var probe = BallisticProbes.ProbeAirWhipKick(v, v.TargetPos, new Vector2(v.Toward, -0.1f), sweetSpot: true);
            bool launchPayoff = probe.VoidRingOut || probe.WallSlam || probe.SpikeHit;
            // On void stages require a genuine opening (guard/recovery/helpless) OR a clean ring-out
            // against a non-rushing opponent — never jump into an alert rusher who anti-airs/stabs us!
            if (onVoid)
            {
                bool cleanRingOut = probe.VoidRingOut && adx >= 52f && s.Closing(v) <= 10f;
                if (!opening && !cleanRingOut) canRar = false;
            }
            else if (!opening && !launchPayoff && adx < 56f)
            {
                canRar = false;
            }
            if (canRar)
            {
                float launchPot = LaunchPotential(in probe);
                float oppRim    = probe.VoidRingOut ? 0.72f : (grid != null ? grid.OppVoidLaunchDanger * 0.35f : 0f);
                bool  spaced    = adx >= 54f;
                float openBoost = opening ? 0.24f : 0f;

                var baseS = new TacticalState
                {
                    Advantage       = ctx.Advantage,
                    OppRimDanger    = oppRim,
                    HeightAdvantage = 0.15f,
                    BreaksGuard     = true,
                    UrgencyBonus    = probe.VoidRingOut ? 0.42f : 0f,
                };

                var grd = baseS;
                grd.ExpectedDealt     = 0.96f + openBoost;
                grd.WallSlamPotential = launchPot;
                grd.ExposurePenalty   = 0.20f;

                var bck = baseS;
                bck.ExpectedDealt     = (adx <= 78f ? 0.64f : 0.42f) + openBoost;
                bck.WallSlamPotential = launchPot * 0.70f;
                bck.ExposurePenalty   = 0.28f;

                var rush = baseS;
                rush.ExpectedDealt     = (spaced ? 0.62f : 0.42f) + openBoost;
                rush.ExpectedTaken     = spaced ? 0.28f : 0.44f;
                rush.WallSlamPotential = launchPot * 0.60f;
                rush.ExposurePenalty   = spaced ? 0.30f : 0.42f;

                var jmp = baseS;
                jmp.ExpectedDealt     = 0.24f;
                jmp.ExpectedTaken     = 0.30f;
                jmp.WallSlamPotential = launchPot * 0.20f;
                jmp.ExposurePenalty   = 0.36f;

                into.Add(new TacticProposal
                {
                    ProposerName   = Name,
                    Tag            = "RarAirWhipKick",
                    Channel        = ResourceChannel.ActAndMove,
                    Executor       = _rarWhipExec,
                    CooldownFrames = onVoid ? 75 : 68,
                    IsAttack       = true,
                    HasReplyMatrix = true,
                    OutcomeRush    = rush,
                    OutcomeGuard   = grd,
                    OutcomeJump    = jmp,
                    OutcomeBackoff = bck,
                });
            }
        }

        // ── 2. DoubleJumpAirHammer / DropHammer ──────────────────────────────
        // Only commit AirHammer's 15f startup + 24f landing lag when the opponent is genuinely
        // immobile (helpless, guarding, or long recovery) OR tightly aligned below a cliff — never
        // launch blind hammers onto a mobile Pivot walking out from under a 5-block cliff!
        bool safeHammerFloor = !onVoid
            || (VoidGuard.OverFloor(v, v.Me.X, v.Me.Y) && VoidGuard.OverFloor(v, v.TargetPos.X, v.TargetPos.Y));
        bool oppImmobile = s.TargetHelpless || s.TargetGuarding || s.TargetRecovering;
        bool targetTrapped = safeHammerFloor && v.Grounded && s.TargetGrounded && adx <= 36f
                          && (s.TargetHelpless || (s.TargetGuarding && adx <= 32f));
        bool elevatedAbove = v.Grounded && s.TargetGrounded && v.Dy >= 28f && adx <= 34f && oppImmobile;
        bool canHammer = (elevatedAbove || targetTrapped)
                      && adx <= 44f && v.Dy >= -6f && v.Dy <= 88f
                      && !s.TargetDashing && !s.TargetAttacking
                      && (v.Grounded || !v.Self.Abilities.HasDoubleJumped || v.Dy >= 26f)
                      && ApexSense.CanAttack(v, early: 2)
                      && HasHeadroom(v, meCell, tiles: 5)
                      && !v.Solid(meCell.X + v.Toward, meCell.Y - 4);

        if (canHammer && onVoid && !VoidGuard.OverFloor(v, v.TargetPos.X, v.TargetPos.Y))
            canHammer = false;

        if (canHammer)
        {
            var probe = BallisticProbes.ProbeAirHammer(v, v.TargetPos, v.Toward, sweetSpot: true);
            float launchPot = LaunchPotential(in probe);
            float bonus = (targetTrapped ? 0.24f : 0f) + (elevatedAbove ? 0.24f : 0f);

            var baseS = new TacticalState
            {
                Advantage       = ctx.Advantage,
                HeightAdvantage = elevatedAbove ? 0.55f : 0.20f,
                OppRimDanger    = probe.VoidRingOut ? 0.85f : (grid != null ? grid.OppVoidLaunchDanger * 0.35f : 0f),
                BreaksGuard     = true,
            };

            var grd = baseS;
            grd.ExpectedDealt     = 0.94f + bonus;
            grd.WallSlamPotential = launchPot;
            grd.ExposurePenalty   = 0.20f;

            var rush = baseS;
            rush.ExpectedDealt     = 0.72f + bonus;
            rush.ExpectedTaken     = elevatedAbove ? 0.14f : 0.40f;
            rush.WallSlamPotential = launchPot * 0.70f;
            rush.ExposurePenalty   = elevatedAbove ? 0.20f : 0.38f;

            var bck = baseS;
            bck.ExpectedDealt     = (adx <= 52f ? 0.52f : 0.28f) + bonus * 0.5f;
            bck.ExpectedTaken     = 0.20f;
            bck.WallSlamPotential = launchPot * 0.35f;
            bck.ExposurePenalty   = 0.36f;

            var jmp = baseS;
            jmp.ExpectedDealt     = 0.16f;
            jmp.ExpectedTaken     = 0.36f;
            jmp.WallSlamPotential = 0.10f;
            jmp.ExposurePenalty   = 0.44f;

            into.Add(new TacticProposal
            {
                ProposerName   = Name,
                Tag            = "DoubleJumpAirHammer",
                Channel        = ResourceChannel.ActAndMove,
                Executor       = _djHammerExec,
                CooldownFrames = 92,
                IsAttack       = true,
                HasReplyMatrix = true,
                OutcomeRush    = rush,
                OutcomeGuard   = grd,
                OutcomeJump    = jmp,
                OutcomeBackoff = bck,
            });
        }

        // ── 3. CrossUpAirWhipKick ────────────────────────────────────────────
        // Strictly close-range cross-up (<= 46 px) so a single hop clears past them before swipe release.
        bool selfPinned = (grid != null && grid.SelfVoidLaunchDanger > 0.35f)
                       || s.WallBehind(v)
                       || (space != null && space.SelfCornered > 0.55f);
        bool canCrossWhip = v.Grounded && adx >= 18f && adx <= 46f && absDy <= 24f
                         && (s.TargetGuarding || selfPinned)
                         && !s.TargetAttacking
                         && ApexSense.CanAttack(v, early: 2)
                         && HasHeadroom(v, meCell, tiles: 4);

        if (canCrossWhip && onVoid)
        {
            float farSideX = v.TargetPos.X + v.Toward * 36f;
            if (!VoidGuard.OverFloor(v, farSideX, v.Me.Y)) canCrossWhip = false;
        }

        if (canCrossWhip)
        {
            // After crossing over, our back-kick launches them BACK toward the side we came from (-v.Toward).
            var probe = BallisticProbes.ProbeAirWhipKick(v, v.TargetPos, new Vector2(-v.Toward, -0.1f), sweetSpot: true);
            float launchPot = LaunchPotential(in probe);
            float centerGain = selfPinned ? 0.78f : 0.45f;

            var baseS = new TacticalState
            {
                Advantage      = ctx.Advantage,
                CenterControl  = centerGain,
                SelfMobility   = selfPinned ? 0.50f : 0.20f,
                OppRimDanger   = probe.VoidRingOut ? 0.95f : (selfPinned ? 0.35f : 0f),
                BreaksGuard    = true,
            };

            var grd = baseS;
            grd.ExpectedDealt     = 1.12f;
            grd.WallSlamPotential = launchPot;
            grd.ExposurePenalty   = 0.14f;

            var rush = baseS;
            rush.ExpectedDealt     = 0.84f;
            rush.ExpectedTaken     = 0.16f;
            rush.WallSlamPotential = launchPot * 0.75f;
            rush.ExposurePenalty   = 0.20f;

            var bck = baseS;
            bck.ExpectedDealt     = 0.60f;
            bck.WallSlamPotential = launchPot * 0.55f;
            bck.ExposurePenalty   = 0.22f;

            var jmp = baseS;
            jmp.ExpectedDealt     = 0.28f;
            jmp.ExpectedTaken     = 0.22f;
            jmp.ExposurePenalty   = 0.28f;

            into.Add(new TacticProposal
            {
                ProposerName   = Name,
                Tag            = "CrossUpAirWhipKick",
                Channel        = ResourceChannel.ActAndMove,
                Executor       = _crossUpWhipExec,
                CooldownFrames = 38,
                IsAttack       = true,
                HasReplyMatrix = true,
                OutcomeRush    = rush,
                OutcomeGuard   = grd,
                OutcomeJump    = jmp,
                OutcomeBackoff = bck,
            });
        }

        // ── 4. DownAirPogo ───────────────────────────────────────────────────
        // Opportunistic airborne pogo chop ONLY on confirmed openings (helpless/recovering/peeling)
        // so we never fall into Pivot/Astra's grounded parry/anti-air.
        bool airborneAbove = DownAirActTrack.InPredictedDownAirCone(v, s)
                          && v.MyVel.Y >= -45f && adx <= 30f && v.Dy >= 16f && v.Dy <= 52f
                          && (s.TargetHelpless || s.TargetRecovering || s.Action == nameof(BlockGrabAction))
                          && s.TargetGrounded && !s.TargetAttacking && !s.TargetGuarding
                          && (!onVoid || (VoidGuard.OverFloor(v, v.Me.X, v.Me.Y) && VoidGuard.OverFloor(v, v.TargetPos.X, v.TargetPos.Y)))
                          && ApexSense.CanAttack(v, early: 2);

        if (airborneAbove)
        {
            var baseS = new TacticalState
            {
                Advantage       = ctx.Advantage,
                HeightAdvantage = 0.65f,
            };

            var rush = baseS;
            rush.ExpectedDealt   = 0.80f;
            rush.ExpectedTaken   = 0.08f;
            rush.ExposurePenalty = 0.10f;

            var grd = baseS;
            grd.ExpectedDealt   = 0.65f;
            grd.ExpectedTaken   = 0.08f;
            grd.ExposurePenalty = 0.12f;

            var bck = baseS;
            bck.ExpectedDealt   = 0.56f;
            bck.ExposurePenalty = 0.14f;

            var jmp = baseS;
            jmp.ExpectedDealt   = 0.34f;
            jmp.ExpectedTaken   = 0.16f;
            jmp.ExposurePenalty = 0.20f;

            into.Add(new TacticProposal
            {
                ProposerName   = Name,
                Tag            = "DownAirPogo",
                Channel        = ResourceChannel.ActAndMove,
                Executor       = _airPogoExec,
                CooldownFrames = 42,
                IsAttack       = true,
                HasReplyMatrix = true,
                OutcomeRush    = rush,
                OutcomeGuard   = grd,
                OutcomeJump    = jmp,
                OutcomeBackoff = bck,
            });
        }
    }

    private static bool HasHeadroom(BotView v, Point meCell, int tiles)
    {
        for (int k = 2; k <= tiles; k++)
            if (v.Solid(meCell.X, meCell.Y - k)) return false;
        return true;
    }

    private static float LaunchPotential(in LaunchOutcome o)
    {
        float p = 0f;
        if (o.VoidRingOut) p += 1.0f;
        if (o.WallSlam)    p += 0.78f;
        if (o.SpikeHit)    p += 0.45f;
        return Math.Clamp(p, 0f, 1.0f);
    }

    // Minimal hover-align track when already airborne above the opponent for DownAirPogo.
    private sealed class AirHoverAlignTrack : IMoveTrack
    {
        public string Name => nameof(AirHoverAlignTrack);
        private int _t;

        public void Begin(BotContext ctx) => _t = 0;

        public bool InEnvelope(BotContext ctx) => DownAirActTrack.InDownAirCone(ctx.View);

        public int FramesToEnvelope(BotContext ctx)
        {
            var v = ctx.View;
            if (v.Grounded) return -1;
            if (InEnvelope(ctx)) return 0;
            if (v.Dy < 6f || v.Dy > 62f || MathF.Abs(v.Dx) > 48f) return -1;
            return Math.Clamp((int)MathF.Ceiling(MathF.Abs(v.Dx) / 50f * 60f), 1, 14);
        }

        public bool Step(BotContext ctx, ref PlayerInput input)
        {
            var v = ctx.View;
            _t++;
            if (v.Grounded || _t > 28) return false;
            if (MathF.Abs(v.Dx) > 4f) BotInput.Move(ref input, v.Toward);
            return true;
        }
    }
}
