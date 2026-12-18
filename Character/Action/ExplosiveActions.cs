using System;
using Microsoft.Xna.Framework;

namespace MTile;

// ---------- TNT Summon — RMB held + LMB in open air ------------------------------
//
// Hold plain RMB with the cursor in open air, then press and hold LMB to conjure a
// heavy Minecraft-style timed explosive directly in the player's hands:
//   1. Creation startup (FrameData.TntSummonAction.Startup = 8f): the explosive
//      materializes in the hands; release cannot skip this window (anti-spam).
//   2. Charge hold (up to FrameData.TntSummonAction.Active = 60f / 1.0s): holding LMB
//      visibly swells and charges the explosive, draining build meter to scale blast
//      radius, terrain crater power, body damage, and launch knockback.
//   3. Release (FrameData.TntSummonAction.Release = 10f, dedicated release clip):
//      starts when LMB is released (after startup) OR automatically at max hold time.
//      Spawns the live TntExplosive at ReleaseSpawn (3f into the heave) with a small
//      initial momentum aimed by the player's mouse position, followed by follow-through
//      and EndLag recovery.
//
// Interrupt rule: if the player is flinched/grabbed AFTER completing creation startup
// (while already holding a formed explosive), Exit drops the live TNT at their hands
// with its accumulated charge rather than vanishing it. Early startup interrupts cancel
// cleanly without spawning.
//
// Coexists cleanly with BurstAction:
//   * BurstAction is LMB-held -> RMB press edge (out of RecoveryAction.Charging).
//   * TntSummonAction is RMB-held -> LMB press edge (with cursor in open air).
public class TntSummonAction : ActionState
{
    public const float StartupSeconds    = FrameData.TntSummonAction.Startup;
    public const float MaxChargeSeconds  = FrameData.TntSummonAction.Active;
    public const float ChargeRampSeconds = MaxChargeSeconds - StartupSeconds;
    public const float ReleaseDuration   = FrameData.TntSummonAction.Release;
    public const float ReleaseSpawnTime  = FrameData.TntSummonAction.ReleaseSpawn;
    public const float RecoverySeconds   = FrameData.TntSummonAction.EndLag;

    // Build meter economy (paid from BuildMeters working pool + eruption pool).
    // Base cost prevents rapid tapping; charging draws additional meter proportionally.
    public const float BaseMeterCost     = 24f;
    public const float ChargeMeterCost   = 20f;

    // Small initial toss momentum determined by mouse position relative to the player.
    public const float MinTossSpeed      = 45f;    // cursor right next to body -> gentle drop
    public const float MaxTossSpeed      = 165f;   // cursor at/past MaxAimDist -> modest lob
    public const float MaxAimDist        = 140f;   // px distance at which toss speed saturates
    public const float TossUpBias        = -24f;   // slight upward pop out of the hands
    public const float BodyVelCarry      = 0.25f;  // subtle inheritance of player momentum
    private const float HandOffsetDist   = 14f;
    private const float HandOffsetY      = -4f;

    // Priority: preempts BlockPaintAction (Active 8) and beats RecoveryAction (Passive 45)
    // on the LMB press frame; stays below GuardRetaliate (55) and flinch/grab InterruptBid (60).
    public override int ActivePriority  => 42;
    public override int PassivePriority => 46;
    // Refuse voluntary lookahead eviction so releasing LMB (which emits Click/Stab in
    // InputParser before Action.Update runs) cannot let DownAirSlash/Slash evict the
    // release phase before Update consumes that release intent. Involuntary flinch/grab
    // (RecoveryAction InterruptBid) still runs upstream of CommitProfile and interrupts cleanly.
    public override int CommitProfile(EnvironmentContext ctx, in ActionVars vars) => Blocked;

    // Creation/charge sweeps TntSummonAction [0..1]; release sweeps TntSummonAction.Release [0..1]
    // (its SettleShare tail then eases down the EndLag recovery countdown).
    public override float AnimationProgress(in ActionVars vars)
        => vars.TntReleased
            ? MathHelper.Clamp(vars.TntReleaseTime / ReleaseDuration, 0f, 1f)
            : MathHelper.Clamp(vars.TimeInState / MaxChargeSeconds, 0f, 1f);

    public override string AnimationVariant(in ActionVars vars)
        => vars.TntReleased ? "Release" : null;

    public override bool TryAnimationAim(in ActionVars vars, out Vector2 dir)
    {
        dir = ClampAimToFacing(vars.AttackDir, vars.Facing);
        return dir.LengthSquared() > 1e-6f;
    }

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (ctx.Input.Shift || ctx.SeedBarActive) return false;
        if (!ctx.Input.RightClick || !ctx.Input.LeftClick) return false;
        if (ctx.Controller == null) return false;

        var prev = ctx.Controller.GetPrevious(1);
        // Strictly RMB-then-LMB: RMB must already be held from the previous frame and LMB
        // must be a fresh press edge. Prevents colliding with BurstAction (LMB -> RMB) or
        // auto-retriggering while LMB stays down.
        if (!prev.RightClick || prev.LeftClick) return false;
        if (ctx.CurrentAction is RecoveryAction && ctx.CurrentActionVars.Charging) return false;
        if (!EntryOk(ctx)) return false;
        if (ctx.Combat?.BlocksAttack == true || ctx.Combat?.HitstunActive == true) return false;
        if (ctx.Chunks == null || ctx.Spawner == null) return false;

        // "In air" = cursor is in open air (not over a solid tile).
        if (BlockEruptionHelpers.IsCursorInSolid(ctx)) return false;

        // Require enough build meter to materialize the explosive.
        if (ab?.Meters != null && !ab.Meters.CanAffordUnits(BaseMeterCost)) return false;

        return true;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        if (!vars.TntReleased) return true;
        return vars.TntReleaseTime < ReleaseDuration;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ab.Meters?.TrySpendUnits(BaseMeterCost);

        // Eat the opening PressEdge and claim the active hold so releasing LMB (during
        // TNT or after an auto-release) never emits a phantom slash, stab, or pulse.
        ctx.Intents?.Consume(IntentType.PressEdge, ctx.CurrentFrame);
        ctx.ClaimActivePress();

        var cursor = ctx.Input.MouseWorldPosition;
        int facing = ResolveFacing(ctx.Body.Position, cursor, ab.Facing);
        ab.Facing  = facing;

        vars.TimeInState    = 0f;
        vars.ChargeTime     = 0f;
        vars.IsGrounded     = ctx.GroundedForActions;
        vars.Facing         = facing;
        vars.PrevCursor     = cursor;
        vars.AttackDir      = ComputeAimDir(ctx.Body.Position, cursor, facing);
        vars.TntReleased    = false;
        vars.TntSpawned     = false;
        vars.TntLmbDown     = true;
        vars.TntReleaseTime = 0f;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        // Consume Click/Stab/Circle emitted on the exact frame our originating LMB press
        // comes up so releasing LMB to throw TNT never fires a phantom slash or stab.
        if (vars.TntLmbDown && !ctx.Input.LeftClick)
        {
            vars.TntLmbDown = false;
            ConsumeLmbReleaseIntents(ctx);
        }

        vars.IsGrounded = ctx.GroundedForActions;

        if (!vars.TntSpawned)
        {
            vars.PrevCursor = ctx.Input.MouseWorldPosition;
            if (!vars.TntReleased)
            {
                vars.Facing = ResolveFacing(ctx.Body.Position, vars.PrevCursor, vars.Facing);
                ab.Facing   = vars.Facing;
            }
            vars.AttackDir = ComputeAimDir(ctx.Body.Position, vars.PrevCursor, vars.Facing);
        }

        if (!vars.TntReleased)
        {
            vars.TimeInState += ctx.Dt;

            if (vars.TimeInState > StartupSeconds && ChargeRampSeconds > 1e-4f)
            {
                float wantFrac = ctx.Dt / ChargeRampSeconds;
                float paidFrac;
                if (ab?.Meters != null)
                {
                    float paid = ab.Meters.SpendUpToUnits(wantFrac * ChargeMeterCost);
                    paidFrac   = ChargeMeterCost > 0f ? paid / ChargeMeterCost : wantFrac;
                }
                else
                {
                    paidFrac = wantFrac;
                }
                vars.ChargeTime = MathHelper.Clamp(vars.ChargeTime + paidFrac, 0f, 1f);
            }

            // Transition into the release phase once creation startup is done AND either
            // LMB was released or the preset max hold time was reached.
            if (vars.TimeInState >= StartupSeconds - 1e-5f
                && (!ctx.Input.LeftClick || vars.TimeInState >= MaxChargeSeconds - 1e-5f))
            {
                vars.TntReleased    = true;
                vars.TntReleaseTime = 0f;
            }
            return;
        }

        // Release phase: brief heave push-out, then spawn live TNT, then follow-through.
        vars.TntReleaseTime += ctx.Dt;
        if (!vars.TntSpawned && vars.TntReleaseTime >= ReleaseSpawnTime - 1e-5f)
        {
            SpawnExplosive(ctx, ref vars, ComputeReleaseVelocity(ctx.Body.Position, ctx.Body.Velocity, vars.PrevCursor, vars.Facing));
        }
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        if (vars.TntLmbDown && !ctx.Input.LeftClick)
        {
            vars.TntLmbDown = false;
            ConsumeLmbReleaseIntents(ctx);
        }

        // If involuntarily evicted (hitstun/grab) AFTER finishing creation startup, drop
        // the formed explosive live at the player's hands with its accumulated charge.
        if (!vars.TntSpawned && vars.TimeInState >= StartupSeconds - 1e-5f && ctx.Spawner != null)
        {
            var fumbleVel = ctx.Body.Velocity * 0.35f + new Vector2(vars.Facing * 25f, -35f);
            SpawnExplosive(ctx, ref vars, fumbleVel);
        }

        ab.Condition.StampRecoveryForSeconds(RecoverySeconds, ctx.CurrentFrame, ctx.Dt);
    }

    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        if (!vars.TntReleased)
        {
            // Braced heavy hold while charging the explosive in both hands.
            m.MaxWalkSpeed *= 0.65f;
            m.WalkAccel    *= 0.75f;
            m.MaxAirSpeed  *= 0.75f;
        }
        else
        {
            // Brief planted heave during release follow-through.
            m.MaxWalkSpeed *= 0.55f;
            m.WalkAccel    *= 0.70f;
            m.MaxAirSpeed  *= 0.70f;
        }
    }

    // Render-only helper shared by Telegraph and CosmeticUpdateSystem (charging spores).
    internal static Vector2 HeldExplosivePos(PhysicsBody body, in ActionVars vars)
    {
        var aim = vars.AttackDir.LengthSquared() > 1e-6f
            ? vars.AttackDir
            : new Vector2(vars.Facing == 0 ? 1f : vars.Facing, 0f);
        float pushFrac = vars.TntReleased
            ? MathHelper.Clamp(vars.TntReleaseTime / MathF.Max(ReleaseSpawnTime, 1e-4f), 0f, 1f)
            : 0f;
        return HandWorldPos(body.Position, aim, pushFrac);
    }

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (vars.TntSpawned) return;

        var handPos = HeldExplosivePos(body, in vars);

        float startupFrac = MathHelper.Clamp(vars.TimeInState / MathF.Max(StartupSeconds, 1e-4f), 0f, 1f);
        float charge      = MathHelper.Clamp(vars.ChargeTime, 0f, 1f);

        // Materialize in hands during startup, then swell visibly while charging.
        float sizeScale = startupFrac < 1f
            ? MathHelper.Lerp(0.45f, 0.90f, startupFrac)
            : MathHelper.Lerp(0.90f, 1.15f, charge);
        float size = TntExplosive.HalfSize * 2f * sizeScale;

        // Visible charge pulse while holding LMB (accelerates gently with charge).
        float pulseFreq = MathHelper.Lerp(2.5f, 7.0f, charge);
        float pulseWave = 0.5f + 0.5f * MathF.Sin(vars.TimeInState * MathHelper.TwoPi * pulseFreq);
        float whitePulse = startupFrac < 1f
            ? (1f - startupFrac) * 0.75f
            : pulseWave * (0.18f + 0.48f * charge);

        // Subtle pollen-gold formation flash ring during startup.
        if (startupFrac < 1f)
        {
            float ringR = MathHelper.Lerp(18f, 9f, startupFrac);
            t.Ring(handPos, ringR, new Color(246, 224, 134) * (0.75f * (1f - startupFrac)), segments: 14, thickness: 1.6f);
        }

        // Charge arc around the held pinecone so charge level reads at a glance.
        if (startupFrac >= 1f && !vars.TntReleased)
        {
            float arcR = size * 0.85f;
            t.Ring(handPos, arcR, new Color(46, 30, 22) * 0.48f, segments: 16, thickness: 2.0f);
            if (charge > 0.01f)
            {
                float half = MathHelper.Pi * charge;
                var arcCol = Color.Lerp(new Color(238, 208, 86), new Color(255, 252, 232), charge * 0.65f);
                t.Arc(handPos, arcR, -MathHelper.PiOver2 + half, half, arcCol * 0.92f,
                      Math.Max(3, (int)(20f * charge)), 2.2f);
            }

            // Subtle directional toss aim cue toward mouse position.
            var vel = ComputeReleaseVelocity(body.Position, Vector2.Zero, vars.PrevCursor, vars.Facing);
            var tip = handPos + vel * 0.14f;
            t.Line(handPos, tip, new Color(248, 226, 132) * 0.48f, 1.5f);
            t.RotatedRect(tip, new Vector2(3.0f, 3.0f), MathHelper.PiOver4, new Color(255, 250, 222) * 0.80f);
        }

        TntExplosive.DrawTntBlock(t, handPos, size, whitePulse, charge, vars.TimeInState);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────

    public static Vector2 ComputeReleaseVelocity(Vector2 bodyPos, Vector2 bodyVel, Vector2 cursorWorld, int facing)
    {
        var delta = cursorWorld - bodyPos;
        float dist = delta.Length();
        Vector2 dir = dist > 1e-3f ? delta / dist : new Vector2(facing == 0 ? 1f : facing, 0f);
        float t = MathHelper.Clamp(dist / MaxAimDist, 0f, 1f);
        float speed = MathHelper.Lerp(MinTossSpeed, MaxTossSpeed, t);
        return dir * speed + new Vector2(0f, TossUpBias) + bodyVel * BodyVelCarry;
    }

    private static Vector2 HandWorldPos(Vector2 bodyPos, Vector2 aimDir, float releasePushFrac)
    {
        float dist = HandOffsetDist + 5f * releasePushFrac;
        return bodyPos + aimDir * dist + new Vector2(0f, HandOffsetY);
    }

    private static Vector2 ComputeSpawnPos(EnvironmentContext ctx, in ActionVars vars)
    {
        var aim = vars.AttackDir.LengthSquared() > 1e-6f
            ? vars.AttackDir
            : new Vector2(vars.Facing == 0 ? 1f : vars.Facing, 0f);
        var target = HandWorldPos(ctx.Body.Position, aim, 1f);
        if (ctx.Chunks == null) return target;

        if (!IsPointInSolid(ctx.Chunks, target)) return target;
        var mid = Vector2.Lerp(ctx.Body.Position, target, 0.5f);
        if (!IsPointInSolid(ctx.Chunks, mid)) return mid;
        return ctx.Body.Position;
    }

    private static bool IsPointInSolid(ChunkMap chunks, Vector2 p)
    {
        int gtx = (int)MathF.Floor(p.X / Chunk.TileSize);
        int gty = (int)MathF.Floor(p.Y / Chunk.TileSize);
        return chunks.GetCellState(gtx, gty) == TileState.Solid;
    }

    private static void SpawnExplosive(EnvironmentContext ctx, ref ActionVars vars, Vector2 vel)
    {
        vars.TntSpawned = true;
        if (ctx.Spawner == null) return;
        int hitId = ctx.HitIds != null ? ctx.HitIds.Next() : ctx.Spawner.HitIds.Next();
        var spawnPos = ComputeSpawnPos(ctx, in vars);
        var tnt = new TntExplosive(spawnPos, vel, hitId, vars.ChargeTime, ctx.SelfId)
        {
            Team = ctx.Team,
        };
        ctx.Spawner.SpawnEntity(tnt);
    }

    private static void ConsumeLmbReleaseIntents(EnvironmentContext ctx)
    {
        if (ctx.Intents == null) return;
        ctx.Intents.Consume(IntentType.PressEdge, ctx.CurrentFrame);
        ctx.Intents.Consume(IntentType.Click,     ctx.CurrentFrame);
        ctx.Intents.Consume(IntentType.LongClick, ctx.CurrentFrame);
        ctx.Intents.Consume(IntentType.Stab,      ctx.CurrentFrame);
        ctx.Intents.Consume(IntentType.Circle,    ctx.CurrentFrame);
    }

    private static Vector2 ComputeAimDir(Vector2 bodyPos, Vector2 cursor, int facing)
    {
        var d = cursor - bodyPos;
        if (d.LengthSquared() < 1e-4f) return new Vector2(facing == 0 ? 1f : facing, 0f);
        return Vector2.Normalize(d);
    }

    private static int ResolveFacing(Vector2 bodyPos, Vector2 cursor, int fallbackFacing)
    {
        float dx = cursor.X - bodyPos.X;
        if (dx > 4f)  return 1;
        if (dx < -4f) return -1;
        return fallbackFacing == 0 ? 1 : fallbackFacing;
    }
}
