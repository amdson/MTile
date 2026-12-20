using System;
using Microsoft.Xna.Framework;

namespace MTile;

// ---------- Swipe strikes — the stab gesture's up and back variants ----------------
//
// Same long-hold + swipe gesture (IntentType.Stab) as StabAction, routed by direction:
//   • UpSwipeAction   — a swipe within 30° of straight up, grounded or airborne. Replaces
//                       the old upward stab: both fists drive up together and the hit is
//                       the explosive snap at the top of the push, over a wide box.
//   • BackSwipeAction — a GROUNDED swipe pointing behind Facing. Turns the character round
//                       and drives the same firm two-fist snap out the new way, slash range,
//                       with a sweet spot hugging the body. (In the air that swipe is still
//                       AirWhipKick's.)
// Forward/downward ground stabs are untouched (StabAction), and so are the air down-swipe
// (AirHammerAction) and air back-swipe (AirWhipKick).
//
// Both are heavies: they take the stab's hold-charge handoff (RecoveryAction.TakeCharge*),
// beat a held guard by body damage alone (> 0.5), carry the heavy tier's safe-on-hit
// hitstun, launch (Hitbox.LaunchDecay) and share the stab's commitment envelope: a cheap
// cancel out of the wind-up, the full tail from the snap on.
public abstract class SwipeStrikeAction : ActionState
{
    protected abstract float Duration     { get; }
    protected abstract float HitStart     { get; }
    protected abstract float HitActive    { get; }
    protected abstract float EndLag       { get; }
    protected abstract float WindupEvict  { get; }

    // Safe on hit (as the stab / hammer): past the swipe's own ~20f remaining + 24f tail.
    protected const float HitstunSeconds = 0.85f;
    // A little give back through the fists — no pogo, no launch of the attacker.
    protected const float RecoilScale    = 0.03f;
    protected const float MaxRecoilSpeed = 80f;

    public override int ActivePriority => 30;
    public override float AnimationProgress(in ActionVars vars) => vars.TimeInState / Duration;

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.TimeInState < Duration;

    // The shared gate: a Stab intent out of neutral/recovery, not grabbed, not Shift (the
    // Grab family's), with the intent's swipe direction handed to the subclass.
    protected static bool PeekSwipe(EnvironmentContext ctx, out Vector2 dir)
    {
        dir = default;
        if (!ctx.Intents.Peek(IntentType.Stab, ctx.CurrentFrame, out var intent)) return false;
        if (!EntryOk(ctx)) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;
        if (ctx.Input.Shift) return false;
        dir = intent.Direction;
        return dir.LengthSquared() > 1e-4f;
    }

    protected void EnterCommon(EnvironmentContext ctx, ref ActionVars vars)
    {
        vars.TimeInState  = 0f;
        vars.FrameInState = 0;
        vars.HitId        = ctx.HitIds.Next();
        ctx.Intents.Consume(IntentType.Stab, ctx.CurrentFrame);
        vars.ChargeBoost  = RecoveryAction.TakeChargeDamageBoost(ctx, ref vars);
    }

    public override int CommitProfile(EnvironmentContext ctx, in ActionVars vars)
        => vars.TimeInState < HitStart
            ? SimFrames.FromSeconds(WindupEvict, ctx.Dt)
            : SimFrames.FromSeconds(EndLag,      ctx.Dt);

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => ab.Condition.StampRecovery(CommitProfile(ctx, in vars), ctx.CurrentFrame);

    // Heavy stance, the stab's.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        m.MaxWalkSpeed *= 0.35f;
        m.WalkAccel    *= 0.5f;
        m.MaxAirSpeed  *= 0.6f;
        m.AirDrag      *= 1.3f;
    }

    public override void ApplyConnectFeedback(EnvironmentContext ctx, ref ActionVars vars)
    {
        if (ctx.CombatSystem == null) return;
        ApplyVelocityFeedback(ctx, ctx.CombatSystem.PeekRecoil(vars.HitId));
    }

    protected bool InHitWindow(EnvironmentContext ctx, in ActionVars vars)
        => ctx.Hitboxes != null && FrameData.IsInWindow(vars.FrameInState, HitStart, HitActive, ctx.Dt);

    // One axis-aligned Collision-mode box. Body damage is capped at MaxBodyDamageBoost like
    // every charge consumer; perfect-release multipliers ride on top.
    protected static void PublishBox(EnvironmentContext ctx, in ActionVars vars, BoundingBox region,
                                     float tileDamage, float bodyDamage, float damageMult,
                                     Vector2 strikeDir, float strikeSpeed, float strikeMass,
                                     float restitution, float minLaunch, float launchDecay,
                                     float knockbackHint, Color color, bool sweetSpot)
    {
        float pKb = RecoveryAction.PerfectKnockback(vars);
        ctx.Hitboxes.Publish(new Hitbox(
            region, vars.HitId, tileDamage * damageMult * vars.ChargeBoost,
            strikeDir * knockbackHint,
            ctx.Faction, ctx.SelfId, color,
            bodyDamage: bodyDamage * MathF.Min(damageMult * vars.ChargeBoost, RecoveryAction.MaxBodyDamageBoost)
                        * RecoveryAction.PerfectBody(vars),
            hitstunSecondsOverride: HitstunSeconds,
            recoilScale: RecoilScale,
            maxRecoilSpeed: MaxRecoilSpeed,
            mode: KnockbackMode.Collision,
            strikeDir: strikeDir,
            strikeVelocity: ctx.Body.Velocity + strikeDir * (strikeSpeed * pKb),
            strikeMass: strikeMass,
            restitution: restitution,
            minLaunch: minLaunch * pKb,
            origin: ctx.Body.Position,
            launchDecay: launchDecay,
            clank: ClankKind.Blunt,
            tileImpact: RecoveryAction.PerfectImpact(vars),
            sweetSpot: sweetSpot || vars.PerfectCharge));
    }

    protected static BoundingBox Box(float minX, float minY, float maxX, float maxY)
        => new BoundingBox(MathF.Min(minX, maxX), MathF.Min(minY, maxY), MathF.Max(minX, maxX), MathF.Max(minY, maxY));
}

// ---------- Up-swipe — two fists up, explosive snap ---------------------------------

// The upward stab's replacement. A Stab swipe within 30° of straight up (ground or air)
// routes here: both fists drive up from the chest and the motion ends in a snap that
// detonates a WIDE box over the head — the anti-air the thin stab line never was. One
// box, one hit (deduped per HitId), an upward Collision launch a touch below the stab's.
// Grounded, it keeps the stab's superarmor through the wind-up + snap (it took over the
// stab's upward input; planting your feet should still mean the same thing).
public class UpSwipeAction : SwipeStrikeAction
{
    // Top sextant, the mirror of AirHammerAction / DownAirSlash's bottom one.
    public const float AimCosThreshold = 0.8660254f;

    protected override float Duration    => FrameData.UpSwipeAction.Total;
    protected override float HitStart    => FrameData.UpSwipeAction.Startup;
    protected override float HitActive   => FrameData.UpSwipeAction.Active;
    protected override float EndLag      => FrameData.UpSwipeAction.EndLag;
    protected override float WindupEvict => FrameData.UpSwipeAction.Evict;

    // Box: 4R wide (the stab's line is 0.7R either side of its axis), from the shoulders to
    // a little past the stab's reach above the body centre, nudged a little toward Facing.
    public  const float HalfWidth     = PlayerCharacter.Radius * 2.0f;
    public  const float BottomOffset  = PlayerCharacter.Radius * 0.3f;    // above body centre
    public  const float TopOffset     = PlayerCharacter.Radius * 4.5f;    // the stab's 48 px reach + the burst past the fists
    private const float ForwardOffset = PlayerCharacter.Radius * 0.25f;

    // Heavy tier (the stab's upward variant): between the hammer's 0.8 and the stab's 0.9.
    private const float BodyDamage    = 0.85f;
    // 4 active frames × 0.4 ≈ 1.6 TileMaxHP: punches dirt out of a ceiling, chips stone.
    private const float TileDamage    = global::MTile.TileDamage.TileMaxHP * 0.4f;

    // Collision launch: strike 2× the attacker's mass at 380 px/s → ≈380 px/s up on a
    // standing equal-mass player (stab ≈370), breaks 320 superarmor. Slight lean toward
    // Facing so the victim pops up-and-away instead of landing back on the attacker.
    private const float StrikeSpeed     = 380f;
    private const float StrikeMassScale = 2f;
    private const float Restitution     = 0.5f;
    private const float MinLaunch       = 140f;
    private const float ForwardLean     = 0.18f;
    private const float KnockbackHint   = 1000f;   // parry-cone / deflection direction hint

    // Grounded superarmor through wind-up + snap: StabAction's threshold and coyote latch.
    private const float ArmorStrength = 320f;

    private static readonly Color SwipeColor = Color.Gold;

    // Beats StabAction (30), AirWhipKick (35) and BackSwipe (36) on a near-vertical swipe
    // (AirHammer's 36 never overlaps: it wants a swipe DOWN).
    public override int PassivePriority => 37;

    public static bool IsUpSwipe(Vector2 d)
    {
        float lenSq = d.LengthSquared();
        return lenSq > 1e-4f && d.Y < 0f && -d.Y >= AimCosThreshold * MathF.Sqrt(lenSq);
    }

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
        => PeekSwipe(ctx, out var d) && IsUpSwipe(d);

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.IsGrounded = ctx.GroundedWithPassiveCoyote(StabAction.ArmorCoyoteSeconds);
        vars.Facing     = ab.Facing == 0 ? 1 : ab.Facing;
        vars.StabDir    = Vector2.Normalize(new Vector2(vars.Facing * ForwardLean, -1f));
        EnterCommon(ctx, ref vars);
    }

    public override float ArmorProfile(in ActionVars vars)
        => vars.IsGrounded && vars.TimeInState < HitStart + HitActive ? ArmorStrength : 0f;

    public static BoundingBox HitRegion(Vector2 bodyPos, int facing)
    {
        float cx = bodyPos.X + facing * ForwardOffset;
        return Box(cx - HalfWidth, bodyPos.Y - TopOffset, cx + HalfWidth, bodyPos.Y - BottomOffset);
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;
        if (!InHitWindow(ctx, vars)) return;
        PublishBox(ctx, vars, HitRegion(ctx.Body.Position, vars.Facing),
                   TileDamage, BodyDamage, 1f,
                   vars.StabDir, StrikeSpeed, ctx.Mass * StrikeMassScale, Restitution, MinLaunch,
                   MovementConfig.Current.StabLaunchDecay, KnockbackHint, SwipeColor, sweetSpot: false);
    }

    // The explosive snap: a blast of force rising off the fists. Sheets authored blasting
    // toward -Y, pivot at the fists' release point just above the body centre. Alternates
    // in vfx.json: swipe_up_b (bow-wave dome + ground ring), swipe_up_c (clap starburst).
    public const string UpEffect = "swipe_up_a";
    private const float FxSeconds = 18f / 60f;
    public override string SwingEffect => UpEffect;

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (!SwingFxProgress(vars.TimeInState, HitStart, FxSeconds, out float progress)) return;
        int facing = vars.Facing == 0 ? 1 : vars.Facing;
        var pos = body.Position + new Vector2(facing * ForwardOffset, -PlayerCharacter.Radius * 0.85f);
        t.Sprite(UpEffect, null, progress, pos, 0f, Color.White, mirror: facing < 0);
    }
}

// ---------- Back-swipe — turn round, firm hit, explosive snap -----------------------

// A GROUNDED Stab swipe pointing behind Facing turns the character round (Facing flips on
// Enter and stays locked for the move — LocksFacing) and drives a firm two-fist hit out the
// new way that ends in the up-swipe's snap. Reach is a stock slash's (~47 px); a sweet spot
// hugging the body — the first SweetReach out from centre — hits harder: published first
// with the same HitId, so a victim in it takes the sweet hit alone. Strike direction is
// back and a little up, so it pops the victim away rather than driving them into the floor.
// No armor (it is the turn-round answer, not a planted commitment like the stab).
public class BackSwipeAction : SwipeStrikeAction
{
    protected override float Duration    => FrameData.BackSwipeAction.Total;
    protected override float HitStart    => FrameData.BackSwipeAction.Startup;
    protected override float HitActive   => FrameData.BackSwipeAction.Active;
    protected override float EndLag      => FrameData.BackSwipeAction.EndLag;
    protected override float WindupEvict => FrameData.BackSwipeAction.Evict;

    // Slash range: SlashLikeAction's band runs out to 1.5 × BaseArcRadius with a half-height
    // of BaseArcRadius / 2.
    public  const float Reach       = SlashLikeAction.BaseArcRadius * 1.5f;
    public  const float HalfHeight  = SlashLikeAction.BaseArcRadius * 0.5f;
    // Sweet spot: from just behind the body centre to ~1.6R out — "super close".
    public  const float SweetReach  = PlayerCharacter.Radius * 1.6f;
    private const float SweetBack   = PlayerCharacter.Radius * 0.3f;
    private const float SweetHalfH  = PlayerCharacter.Radius * 1.2f;

    // Heavy tier floor (the kick's 0.6); the sweet spot 1.75× (≈1.05).
    private const float BodyDamage      = 0.6f;
    private const float SweetDamageMult = 1.75f;
    private const float TileDamage      = global::MTile.TileDamage.TileMaxHP * 0.3f;

    // Launch: the kick's numbers (strike 340, e 0.5) at 1.5× mass; the sweet spot 1.6×.
    private const float StrikeSpeed        = 320f;
    private const float StrikeMassScale    = 1.5f;
    private const float Restitution        = 0.5f;
    private const float MinLaunch          = 110f;
    private const float SweetKnockbackMult = 1.6f;
    private const float Lift               = 0.35f;   // strike dir = (facing, -Lift), normalized
    private const float KnockbackHint      = 700f;

    private static readonly Color SwipeColor = Color.DarkOrange;

    // Beats StabAction (30) on a backward ground swipe, and AirWhipKick (35) inside the
    // step-off coyote window below (a walk's hover flicker can read as one airborne frame,
    // which used to turn a grounded back-swipe into an air kick). UpSwipe (37) still takes a
    // near-vertical one.
    public override int PassivePriority => 36;
    public override bool LocksFacing => true;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!PeekSwipe(ctx, out var d)) return false;
        // Grounded, with the stab's passive step-off grace; the air back-swipe is AirWhipKick's.
        if (!ctx.GroundedWithPassiveCoyote(StabAction.ArmorCoyoteSeconds)) return false;
        int facing = ab.Facing == 0 ? 1 : ab.Facing;
        return d.X * facing < 0f;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ab.Facing       = -(ab.Facing == 0 ? 1 : ab.Facing);
        vars.Facing     = ab.Facing;
        vars.IsGrounded = true;
        vars.StabDir    = Vector2.Normalize(new Vector2(vars.Facing, -Lift));
        EnterCommon(ctx, ref vars);
    }

    public static BoundingBox SweetRegion(Vector2 p, int facing)
        => Box(p.X - facing * SweetBack, p.Y - SweetHalfH, p.X + facing * SweetReach, p.Y + SweetHalfH);

    public static BoundingBox OuterRegion(Vector2 p, int facing)
        => Box(p.X, p.Y - HalfHeight, p.X + facing * Reach, p.Y + HalfHeight);

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;
        if (!InHitWindow(ctx, vars)) return;
        var   p    = ctx.Body.Position;
        float mass = ctx.Mass * StrikeMassScale;
        float decay = MovementConfig.Current.WhipKickLaunchDecay;
        // Sweet spot first (publish order + per-(HitId, target) dedupe).
        PublishBox(ctx, vars, SweetRegion(p, vars.Facing), TileDamage, BodyDamage, SweetDamageMult,
                   vars.StabDir, StrikeSpeed * SweetKnockbackMult, mass, Restitution,
                   MinLaunch * SweetKnockbackMult, decay, KnockbackHint, Color.White, sweetSpot: true);
        PublishBox(ctx, vars, OuterRegion(p, vars.Facing), TileDamage, BodyDamage, 1f,
                   vars.StabDir, StrikeSpeed, mass, Restitution, MinLaunch, decay, KnockbackHint,
                   SwipeColor, sweetSpot: false);
    }

    // The snap: a dense core burst hugging the fists (the sweet spot) with a shock front
    // running out to full range. Sheets authored blasting toward +X, pivot at the fists.
    // Alternates in vfx.json: swipe_back_a (sonic-boom rings), swipe_back_c (spin-whip),
    // swipe_blast (plain bowed shock front).
    public const string BackEffect = "swipe_back_b";
    private const float FxSeconds = 18f / 60f;
    public override string SwingEffect => BackEffect;

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (!SwingFxProgress(vars.TimeInState, HitStart, FxSeconds, out float progress)) return;
        if (vars.StabDir.LengthSquared() < 1e-6f) return;
        var   aim   = vars.StabDir;
        bool  flipX = aim.X < 0f;   // BurstAction's convention: mirror instead of rotating past ±90°
        float rot   = flipX ? MathF.Atan2(-aim.Y, -aim.X) : MathF.Atan2(aim.Y, aim.X);
        t.Sprite(BackEffect, null, progress, body.Position + aim * (PlayerCharacter.Radius * 0.5f), rot, Color.White, mirror: flipX);
    }
}
