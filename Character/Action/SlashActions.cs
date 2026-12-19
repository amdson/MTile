using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Shared base for slash-shaped moves. Subclasses configure arc shape, color, posture
// requirements, and what combo flag they set on exit. The base handles: trigger via
// Click intent, lifetime, trail buffer, hurtbox publishing, the arc math, and Draw.
//
// Arc parametrization:
//   outwardFactor = sin(π t)                          0 → 1 → 0 (radial out-and-back)
//   angle         = (SweepAngleDeg/2) · (1 - 2t) · SweepDirection
//                                                    +half → 0 → -half through 0 at t=0.5
// The dot rotates `_slashDir` by `angle` and scales by ArcRadius · outwardFactor.
// Apex (max extent) is along `_slashDir` at t=0.5 — that's where the hurtbox sits.
public abstract class SlashLikeAction : ActionState
{
    // Damage window in ABSOLUTE seconds (Lucina-anchored retime, 2026-09-01): startup
    // and active length are authored per variant as frames-at-60 (`5f / 60f`) so the
    // overrides read like frame data. The old shape — fractions of Duration, 20%–70% —
    // put the hitbox ~2 frames after the click on every slash, below the perceptual
    // floor for a wind-up (Smash's fastest jab is frame 5); now each variant declares
    // startup in the 4–10f band and a 3–4f active moment. Defaults keep the legacy
    // fraction shape for variants that don't override (GrabbedSlash — the struggle
    // mash is its own rhythm and wasn't retimed).
    protected virtual float HurtboxStartSeconds  => Duration * 0.20f;
    protected virtual float HurtboxActiveSeconds => Duration * 0.50f;
    // Per-frame damage: with the retime the active window is ~3 frames at 60 fps, so a
    // full pass totals ~1.5 TileMaxHP — sand crumbles, dirt cracks hard, same feel band
    // as before the retime (which totalled ~2).
    internal const float SlashDamagePerFrame  = TileDamage.TileMaxHP / 2f;
    // Hitbox scale bump per roadmap §1.7 (1.75× — was 1.0×). Combat felt
    // unrewarding with apex-only hitboxes that just barely covered the dot's
    // visible reach; widening makes near-misses rarer without changing the
    // arc shape or apex position. Per-variant ArcRadiusScale still stacks on
    // top of this, so AirSlash1 (0.9×) and GroundSlash3 (1.3×) still differ.
    // Internal (not private) so RecoveryAction can publish the hold-field
    // continuation at the same geometry.
    internal const float BaseArcRadius        = PlayerCharacter.Radius * 1.5f * 1.75f;

    // Hold-field tuning (COMBAT_FEEL_PLAN Phase 2). Variants with HoldVictims=true
    // broadcast a ForceField each frame of the slash that servo-pulls enemies
    // toward a focus in front of the attacker — keeping them in range for the next
    // slice instead of knocking them out of it. Stateless: the field is re-published
    // per frame and dies with the action (see ForceField). MaxAccel is the escape
    // valve — strong enough to beat hitstun-muted control, weak enough that a jump
    // or launch tears free.
    private const float HoldFieldTargetSpeed  = 160f;   // px/s toward the focus
    private const float HoldFieldMaxAccel     = 4000f;  // px/s² servo clamp
    private const float HoldFieldFocusDist    = 0.7f;   // focus at this × radius along SlashDir
    private const float HoldFieldRegionScale  = 1.4f;   // region half-size = this × radius
    // Cosmetic trail behind the apex dot. Lifetime ≈ a few frames so the ribbon
    // reads as motion blur, not afterimage.
    private const int   TrailCapacity         = 8;
    private const float TrailLifetime         = 0.12f;


    // Collision-mode strike parameters (HIT_MOMENTUM_PLAN). Slashes deliberately
    // strike LIGHTER than the player's body mass (2.5): they're quick arm arcs,
    // not full-body thrusts like the stab — so equal-or-heavier targets shrug
    // more and light targets still ping. MinLaunch keeps repeat juggle hits
    // alive: a ball already flying away faster than the swing (u ≤ 0) still
    // visibly pops instead of a dead connect.
    internal  const   float    SlashStrikeMass     = 2.5f;   // default for StrikeMass below. internal: the spitter's shot hits like S1 (PlantTuning)
    internal  const   float    SlashRestitution    = 0.5f;
    // Was 180 — half the player's run speed handed out for merely connecting, which
    // is a good part of why the light slashes read as hitting a beach ball. The floor
    // is here so a connect is never a dead touch, not so a poke is a launch.
    internal  const   float    SlashMinLaunch      = 100f;   // default for MinLaunch below
    // Swing speed of the ground pokes (S1/S2), px/s - see GroundSlash1.StrikeSpeed.
    internal  const   float    PokeStrikeSpeed     = 310f;

    // ----- per-variant knobs ------------------------------------------------
    protected abstract float   Duration            { get; }   // seconds
    protected abstract float   ArcRadiusScale      { get; }   // multiplier on BaseArcRadius
    protected abstract float   SweepAngleDeg       { get; }   // total sweep (90, 150, …)
    protected abstract float   SweepDirection      { get; }   // +1 CCW, -1 CW (mirror)
    protected abstract float   KnockbackMagnitude  { get; }
    // Multiplier on SlashDamagePerFrame. Damage is one number on every path — tile
    // HP carved, and HP off a player or entity — so a variant that scales this bites
    // harder in every sense. 1.0 for every stock slash; DownAirSlash
    // raises it because it's the slowest, most committed swing in the air kit.
    protected virtual  float   DamageScale         => 1f;
    // Multiplier on what a connect takes off a BODY only (tile dig stays on DamageScale) -
    // the damage spread (todo F, 2026-11-05): a stock slash is 0.5 HP; pokes 0.5x, mids
    // 0.7-1.0x, the finishers 1.2x.
    protected virtual  float   BodyDamageScale     => 1f;
    // Launch (Physics/Launch.cs) on a connect: 0 = plain knockback. The finishers carry one
    // so a hit pushes the victim past slash reach (todo H).
    protected virtual  float   LaunchDecay         => 0f;
    protected virtual  float   LaunchImpactMass    => 1f;
    // Collision-mode strike speed (px/s), stacked on the attacker's velocity at
    // publish. 0 (default) ⇒ the variant publishes legacy Impulse mode: the
    // hold-slashes (S1/S2) keep their designed tap so the hold field isn't
    // fighting a launch, and GrabbedSlash stays out of momentum entirely.
    // Launcher parity mapping from the old impulse numbers: vs a mass-1 target
    // the impulse Δv was KnockbackMagnitude; collision Δv = (1+e)·μ·u ≈ 0.75·u
    // at strike mass 1 ⇒ StrikeSpeed ≈ 1.33 × old magnitude.
    protected virtual  float   StrikeSpeed         => 1f;
    // Fraction of the attacker's body velocity folded into the published
    // StrikeVelocity. 1.0 (default) is the honest physical reading: you are swinging
    // from a moving frame, so a slash driven into the target by your own momentum
    // closes faster and hits harder.
    //
    // It is a knob because that reading has a blind spot — it assumes body velocity is
    // only ever WEAKLY aligned with the swing. For every horizontal slash that holds:
    // the dot product against a mostly-sideways AttackDir picks up run speed (~200 px/s)
    // at most, and only when you run into your own swing. DownAirSlash breaks it. Its
    // AttackDir points straight down, which is exactly where gravity has been
    // accelerating you, so the term stops being a garnish on StrikeSpeed and starts
    // dominating it: at terminal velocity the fall alone is nearly twice the swing.
    // Knockback then scales linearly and WITHOUT BOUND in how long you fell before
    // connecting, which is not a difficulty curve anyone chose.
    //
    // Damping the share rather than clamping the result keeps "a committed dive hits
    // harder" as a real, readable mechanic — it just stops the height of the fall from
    // being the dominant term in the hit.
    protected virtual  float   StrikeBodyVelocityShare => 1f;
    // Launch floor (px/s): a connect below this still visibly moves a movable target,
    // so a hit never reads as a dead touch. This carries more weight than it looks —
    // StrikeSpeed defaults to 1, so a variant that doesn't override it publishes
    // Collision mode with a near-zero closing speed and this floor IS its knockback.
    // Override to 0 only for a variant whose closing speed is large by construction.
    protected virtual  float   MinLaunch           => SlashMinLaunch;
    // Collision-mode mass of the strike. Against a body of mass m the victim's dv is
    // (1+e)·M/(M+m)·u: 0.75u at the default (equal to the player), 1.0u at 2x, never
    // past 1.5u. The attacker's recoil impulse grows with it.
    protected virtual  float   StrikeMass          => SlashStrikeMass;
    protected abstract Color   SlashColor          { get; }
    protected abstract bool    RequireGround       { get; }
    protected abstract bool    RequireAir          { get; }
    // Optional passive step-off coyote grace (seconds) for grounded armored swings.
    protected virtual  float   GroundCoyoteSeconds => 0f;
    // Override to gate on combo flags (Slash2 → cond.Slash2Ready).
    protected virtual  bool    CombosOk(ConditionState cond) => true;
    // Combo steps may fire from ANY point of the recovery countdown (their combo
    // flag is the real gate); openers must wait for index 0.
    protected virtual  bool    EntryFromAnyRecoveryIndex => false;
    // Time between combo swings, as a fraction of the previous swing's Duration: the
    // next step can start ComboGapFraction × Duration after this one ends (2026-10-18:
    // swing-to-swing raised 40%, from Duration to 1.4 × Duration). A click inside the
    // gap stays buffered and fires when it closes. Combo steps are the
    // EntryFromAnyRecoveryIndex slashes; openers call OpenComboGap from their Exit.
    protected const float ComboGapFraction = 0.4f;
    protected void OpenComboGap(ConditionState c, int currentFrame, float dt)
        => c.ComboGapExpireFrame = currentFrame + SimFrames.FromSeconds(ComboGapFraction * Duration, dt);
    // How old a click a COMBO STEP (EntryFromAnyRecoveryIndex) still accepts. Default is
    // the long DefaultLookbackFrames; the ground string overrides it tighter (see
    // GroundComboClickLookbackFrames).
    protected virtual  int     ComboClickLookbackFrames => IntentBuffer.DefaultLookbackFrames;
    // Ground string S1 -> S2 -> S3 continuation (2026-12-15, designer: "lower groundslash
    // combo click gap combo window"). A stray or early click used to turn into the next
    // slash well after it was meant - the Slash2Ready/Slash3Ready flag lived 1.0 s past
    // the swing and a combo step read clicks up to 20 f old, so a late S3 walked into a
    // parry. Now the continuation needs a click close to the previous swing: the flag
    // lives GroundComboWindowSeconds past its exit (the ComboGap's ~4-5 f inside it), and
    // the click may be at most GroundComboClickLookbackFrames old - the opener's window,
    // so a click from S1's startup onward still carries into S2 (S2 may start ~17 f in).
    protected const float GroundComboWindowSeconds       = 0.25f;   // was 1.0 s
    // Kept at the default 20 f: at 12 f a fast triple click (every 6-8 f) lost S3, because the
    // third click lands before S2 has started and is older than 12 f by the time S2 ends.
    protected const int   GroundComboClickLookbackFrames = IntentBuffer.DefaultLookbackFrames;
    // Override to clear the flag we just used + the recovery flag.
    protected virtual  void    OnEnterClearFlags(ConditionState cond) { }
    // Override to set the next-stage flag + recovery duration. Durations are
    // authored in seconds (SetForSeconds) — `dt` is the step rate to convert at.
    // `connected` is the Phase 3 hit-confirm: true iff this slash landed on an
    // entity. Combo openers gate their follow-up flag on it (whiffed pokes don't
    // chain); finishers/one-shots ignore it and just schedule recovery.
    protected abstract void    OnExitSetFlags(ConditionState cond, int currentFrame, float dt, bool connected);
    // AirTurnSlash overrides this to true so a click behind the player gives a
    // genuine backward slash instead of a perpendicular one (roadmap §1.6).
    protected virtual  bool    AllowBackward       => false;
    // Hitstun override in seconds (< 0 ⇒ derive from impulse). Hold-slashes carry
    // a tiny impulse (they pull, not push) so they declare their hitstun explicitly.
    protected virtual  float   HitstunSecondsOverride => -1f;
    // Stun this slash inflicts (Hitbox.StunSeconds). 0 for every stock slash; the
    // counter declares one.
    protected virtual  float   StunSeconds            => 0f;
    // When true, the slash broadcasts a holding ForceField each frame (see the
    // HoldField* constants above).
    //
    // OFF for every slash today, deliberately: victim retention was cut (2026-08-29)
    // because a slash that pulls its target back in reads as the hit not landing.
    // The machinery below (PublishHoldField + the HoldField* constants) is kept wired
    // but dormant, so re-enabling is flipping an override to true rather than
    // rebuilding it. Note that GroundSlash1 still carries the low KnockbackMagnitude
    // (60, "hold, don't shove") it was given as a holding slash — retune that if the
    // no-hold S1 now feels weightless.
    protected virtual  bool    HoldVictims         => false;
    // When > 0, this slash erodes a grabber's grab strength instead of dealing the
    // usual knockback / hitstun (the struggle channel — see Hitbox.GrabStrengthDamage).
    // Only GrabbedSlash overrides this; every normal slash hits normally.
    protected virtual  float   GrabStrengthDamage  => 0f;
    // Newton's-third-law attacker recoil (Plans/HIT_FEEL_PLAN.md phase 2b). Same
    // mechanism StabAction already uses (Hitbox.RecoilScale + CombatSystem's per-HitId
    // recoil inbox); ApplyActionForces below is the shared consumer for every slash
    // variant. Ballpark of Stab's 0.2f, a touch lighter since slashes are quicker arm
    // arcs rather than a full-body thrust. GrabbedSlash overrides to 0 — a struggle
    // hit must have zero effect on either side, not just zero knockback.
    protected virtual  float   RecoilScale         => 0.15f;
    // Tile-recoil gates (see Hitbox.RecoilBreakProtected / RecoilMinMaterialHP).
    // Defaults reproduce the old behavior — every slash bounced off every cell it
    // touched, which was harmless at RecoilScale 0.15. A variant that turns the
    // recoil up wants these on, so it pogos off hard SURVIVING rock instead of off
    // the dirt it just shattered.
    protected virtual  bool    RecoilBreakProtected => false;
    protected virtual  float   RecoilMinMaterialHP  => 0f;
    // -----------------------------------------------------------------------

    protected float ArcRadius => BaseArcRadius * ArcRadiusScale;

    // The slash's damage volume in local space (+X = swing direction, origin =
    // body centre): a band HalfWidth = ArcRadius/2 either side of the swing
    // axis — roughly head-to-feet on a horizontal swing — running from just
    // inside the body's side edge out to 1.5 × ArcRadius, with a rounded tip
    // centred on the old apex (1 × ArcRadius). Same far reach and band height
    // as the old apex-centred square, but it starts AT the body instead of half
    // a radius out, so there's no gap a point-blank target can stand in.
    //
    // One convex polygon rather than a spray of small boxes on purpose: tile
    // damage isn't deduped per HitId, so overlapping boxes would multiply the
    // carve on every cell they share. Pure function of per-variant constants,
    // so it's built once and cached.
    protected virtual  float   HitHalfWidthScale   => 1f;     // scales capsule half-width (e.g. sleek low band for CrouchSlash)
    protected virtual  float   MinAimY             => -1f;    // floor on AttackDir.Y (Y-down: 0 = horizontal or downward only)

    private Polygon _hitShape;
    protected Polygon HitShape => _hitShape ??= BuildHitShape(ArcRadius, HitHalfWidthScale);

    private static Polygon BuildHitShape(float arcRadius, float halfWidthScale)
    {
        const int CapSegments = 6;
        float h     = arcRadius * 0.5f * halfWidthScale;
        float outer = arcRadius * 1.5f;
        // 1 px of overlap into the body so the seam never opens up.
        float inner = MathF.Min(PlayerCharacter.Radius * PlayerCharacter.BodyWidthScale - 1f, outer - h);

        var verts = new Vector2[CapSegments + 3];
        verts[0] = new Vector2(inner, -h);
        for (int i = 0; i <= CapSegments; i++)
        {
            float a = -MathHelper.PiOver2 + MathF.PI * i / CapSegments;
            verts[i + 1] = new Vector2(outer - h + h * MathF.Cos(a), h * MathF.Sin(a));
        }
        verts[CapSegments + 2] = new Vector2(inner, h);
        return new Polygon(verts);
    }

    private readonly Trail _trail = new(TrailCapacity, TrailLifetime);

    // Render-only accessors so a glow pass (Game1) can render the slash apex as a glowing
    // shape + trail instead of the flat ribbon. The trail is the swept apex history.
    public Trail SlashTrail     => _trail;
    public Color SlashGlowColor => SlashColor;

    public override int ActivePriority  => 30;
    public override int PassivePriority => 30;

    // The slash lives for [0, Duration]; the overlay clip is remapped onto that so it
    // sweeps once over the swing regardless of the authored clip's own timeline length.
    public override float AnimationProgress(in ActionVars vars) => vars.TimeInState / Duration;

    // Lookback window shared by CheckPreConditions and Enter so Peek and Consume
    // always inspect the same Click / LongClick age band.
    protected virtual int SlashClickLookbackFrames => EntryFromAnyRecoveryIndex
        ? ComboClickLookbackFrames
        : IntentBuffer.OpenerLookbackFrames;

    // True for actions allowed to consume a short Click that began with Shift held
    // (GuardRetaliate on a charged parry, DashSlash mid-dash, GrabbedSlash while held).
    // Plain slashes decline Shift-opened clicks so an early Shift+LMB grab tap in recovery
    // does not misfire a combo slash while Shift is held.
    protected virtual bool AcceptShiftOpenedClick => false;

    protected bool PeekSlashClick(EnvironmentContext ctx, int maxAgeFrames)
        => ctx.Intents.Peek(IntentType.Click,     ctx.CurrentFrame, out _, maxAgeFrames, allowShiftOpened: AcceptShiftOpenedClick)
        || ctx.Intents.Peek(IntentType.LongClick, ctx.CurrentFrame, out _, maxAgeFrames, allowShiftOpened: AcceptShiftOpenedClick);

    protected void ConsumeSlashClick(EnvironmentContext ctx, int maxAgeFrames)
    {
        if (!ctx.Intents.Consume(IntentType.Click, ctx.CurrentFrame, maxAgeFrames, allowShiftOpened: AcceptShiftOpenedClick))
            ctx.Intents.Consume(IntentType.LongClick, ctx.CurrentFrame, maxAgeFrames, allowShiftOpened: AcceptShiftOpenedClick);
    }

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        // Openers accept a click only OpenerLookbackFrames old; combo steps keep the
        // long window so a buffered follow-up survives the previous swing.
        if (!PeekSlashClick(ctx, SlashClickLookbackFrames)) return false;
        // Strict from-set: fire only out of neutral/recovery (never over a live
        // action), and openers wait out the full countdown.
        if (!EntryOk(ctx, EntryFromAnyRecoveryIndex ? int.MaxValue : 0)) return false;
        // Grab gate (BlocksAttack is grabbed-only now): hitstun/stun gate through
        // the recovery index inside EntryOk above. Guard's escape from stun is
        // its own 0.2s entry window — see GuardAction.
        if (ctx.Combat?.BlocksAttack == true) return false;
        // GroundedForActions, not the raw probe: a vault lifts the body clear of the
        // floor, and a slash out of it should still be a ground slash. Grounded armored
        // finishers (GroundSlash3) also accept a brief passive step-off coyote window.
        bool grounded = ctx.GroundedWithPassiveCoyote(GroundCoyoteSeconds);
        if (RequireGround && !grounded) return false;
        if (RequireAir    &&  grounded) return false;
        if (!CombosOk(ab.Condition)) return false;
        if (EntryFromAnyRecoveryIndex && ctx.CurrentFrame < ab.Condition.ComboGapExpireFrame) return false;
        return true;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.TimeInState < Duration;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState     = 0f;
        vars.FrameInState    = 0;
        vars.AttackDir        = ComputeSlashDir(ctx, ab);
        vars.HitId           = ctx.HitIds.Next();
        vars.AttackConnected = false;
        vars.StabCharge      = 0f;
        _trail.Clear();
        ConsumeSlashClick(ctx, SlashClickLookbackFrames);
        OnEnterClearFlags(ab.Condition);
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => OnExitSetFlags(ab.Condition, ctx.CurrentFrame, ctx.Dt, vars.AttackConnected);

    // Mouse-to-body direction, hemisphere-clamped so a click behind the player
    // produces a perpendicular slash rather than a backward one.
    private Vector2 ComputeSlashDir(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        var dir = ClampAimToFacing(ctx.Input.MouseWorldPosition - ctx.Body.Position, ab.Facing);
        if (dir.Y < MinAimY)
        {
            dir.Y = MinAimY;
            if (dir.LengthSquared() < 1e-6f) dir = new Vector2(ab.Facing == 0 ? 1f : ab.Facing, MinAimY);
            dir.Normalize();
        }
        return dir;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;
        var dot = ComputeDotPosition(ctx.Body.Position, in vars);
        _trail.Tick(ctx.Dt);
        _trail.Push(dot);

        if (FrameData.IsInWindow(vars.FrameInState, HurtboxStartSeconds, HurtboxActiveSeconds, ctx.Dt) && ctx.Hitboxes != null)
        {
            // Oriented capsule from the body's edge out to the reach (see
            // HitShape), rotated onto the swing direction — so the damage volume
            // hugs the attacker with no dead band, and a diagonal swing no longer
            // inflates into the AABB of a rotated square.
            var shape    = HitShape;
            var pos      = ctx.Body.Position;
            float rot    = MathF.Atan2(vars.AttackDir.Y, vars.AttackDir.X);
            var region   = shape.GetBoundingBox(pos, rot);
            // Launcher variants (StrikeSpeed > 0) publish Collision mode; the
            // strike fields are ignored under Impulse, so one call covers both.
            // KnockbackImpulse stays authored either way — parry cone, bullet
            // deflect, and the OnHit early-outs read it as the swing direction.
            ctx.Hitboxes.Publish(new Hitbox(
                region, vars.HitId, SlashDamagePerFrame * DamageScale,
                vars.AttackDir * KnockbackMagnitude,
                ctx.Faction, ctx.SelfId, SlashColor,
                bodyDamage: SlashDamagePerFrame * DamageScale * BodyDamageScale,
                hitstunSecondsOverride: HitstunSecondsOverride,
                stunSeconds: StunSeconds,
                launchDecay: LaunchDecay,
                launchImpactMass: LaunchImpactMass,
                grabStrengthDamage: GrabStrengthDamage,
                recoilScale: RecoilScale,
                recoilBreakProtected: RecoilBreakProtected,
                recoilMinMaterialHP: RecoilMinMaterialHP,
                mode: StrikeSpeed > 0f ? KnockbackMode.Collision : KnockbackMode.Impulse,
                strikeDir: vars.AttackDir,
                strikeVelocity: ctx.Body.Velocity * StrikeBodyVelocityShare
                                + vars.AttackDir * StrikeSpeed,
                strikeMass: StrikeMass,
                restitution: SlashRestitution,
                minLaunch: MinLaunch,
                shape: shape, shapePos: pos, shapeRotation: rot,
                origin: ctx.Body.Position,
                // The struggle slash erodes a grip — it is not a strike that meets one.
                clank: GrabStrengthDamage > 0f ? ClankKind.None : ClankKind.Blade));
        }

        // Holding slashes broadcast their pull field for the WHOLE slash (not just
        // the damage window) so a victim clipped early in the arc is still held
        // through the follow-through. Re-published every frame; see ForceField.
        if (HoldVictims)
            PublishHoldField(ctx, vars.AttackDir, ArcRadius, strengthScale: 1f);
    }

    // Shared by the slash Update (full strength) and RecoveryAction's combo-gap
    // continuation (weaker). Focus sits in front of the attacker along `dir`;
    // the region is wide enough to cover the arc's reach so anything the slash
    // can touch is also held.
    internal static void PublishHoldField(EnvironmentContext ctx, Vector2 dir, float radius, float strengthScale)
    {
        if (ctx.ForceFields == null) return;
        var focus = ctx.Body.Position + dir * (radius * HoldFieldFocusDist);
        float r = radius * HoldFieldRegionScale;
        ctx.ForceFields.Publish(new ForceField(
            new BoundingBox(focus.X - r, focus.Y - r, focus.X + r, focus.Y + r),
            focus,
            HoldFieldTargetSpeed * strengthScale,
            HoldFieldMaxAccel   * strengthScale,
            ctx.Faction, ctx.SelfId));
    }

    private Vector2 ComputeDotPosition(Vector2 anchor, in ActionVars vars)
    {
        float t = MathHelper.Clamp(vars.TimeInState / Duration, 0f, 1f);
        float outF       = MathF.Sin(MathF.PI * t);
        float halfSweep  = SweepAngleDeg * 0.5f * MathF.PI / 180f;
        float angle      = halfSweep * (1f - 2f * t) * SweepDirection;
        float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
        Vector2 dir = new Vector2(
            vars.AttackDir.X * cos - vars.AttackDir.Y * sin,
            vars.AttackDir.X * sin + vars.AttackDir.Y * cos);
        return anchor + dir * (ArcRadius * outF);
    }

    // The swing is the crescent sheet: a flat white arc centred on the body, bulging along
    // the swing direction and sized to this variant's reach. The sheet is drawn sweeping
    // top-to-bottom; SweepDirection says which way this slash cuts (+1 rises when facing
    // right, and the clip mirrors with facing), so it is flipped across the swing axis to
    // match. With no sheet loaded the glow pass (GlowRenderer, via SlashTrail /
    // SlashGlowColor) still draws the apex streak instead.
    public const string CrescentEffect = "slash_crescent";
    public const string HeavyEffect    = "slash_heavy";
    public const string CrouchEffect   = "crouch_slash";
    public const string DownAirEffect  = "down_air_slash";
    protected const float CrescentSeconds = 8f / 60f;   // the sheet's four frames: 1 + 3 + 2 + 2
    // The arc sits IN FRONT of the body rather than wrapped round it: its circle is 0.7 of
    // the reach (1.5 x ArcRadius - the catalog entry's size) and is pushed forward by the
    // other 0.3, so the outer edge still lands on the reach and the tails stay ahead of the attacker.
    private const float CrescentForward = 1.5f * 0.3f;   // x ArcRadius
    public override string SwingEffect => CrescentEffect;

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (!SwingFxProgress(vars.TimeInState, HurtboxStartSeconds, CrescentSeconds, out float progress)) return;
        if (vars.AttackDir.LengthSquared() < 1e-6f) return;
        float aim  = MathF.Atan2(vars.AttackDir.Y, vars.AttackDir.X);
        bool  flip = SweepDirection * (vars.AttackDir.X < 0f ? -1f : 1f) > 0f;
        // Mirror flips the art along its forward axis; a half turn on top of that is the
        // flip ACROSS the forward axis this needs.
        t.Sprite(SwingEffect, null, progress, body.Position + vars.AttackDir * (ArcRadius * CrescentForward),
                 flip ? aim + MathF.PI : aim,
                 Color.White, mirror: flip, scale: ArcRadiusScale);
    }

    // Grounded forward micro-step target speed (px/s) at this point in the swing; 0 = off.
    // Overridden by GroundSlash1-3 so a standstill ground string steps forward with the
    // combo instead of drifting out of S3 range from pushback and recoil.
    protected virtual float GroundStepSpeed(in ActionVars vars) => 0f;

    // Newton's-third-law recoil from last frame's connecting hit (Plans/HIT_FEEL_PLAN.md
    // phase 2b) — same 1-frame-inbox read StabAction.ApplyActionForces already does.
    // Shared here so every slash variant gets it for free; RecoilScale (0 for
    // GrabbedSlash) gates whether there's ever anything to read.
    public override void ApplyActionForces(EnvironmentContext ctx, in ActionVars vars)
    {
        // Grounded forward micro-step first, then recoil — ordering preserves knockback /
        // pogo impulses (same order as StabAction.ApplyActionForces).
        float stepSpeed = GroundStepSpeed(in vars);
        if (stepSpeed > 0f && ctx.GroundedForActions && MathF.Abs(vars.AttackDir.X) > 0.25f)
        {
            float aimSign = vars.AttackDir.X > 0f ? 1f : -1f;
            if (ctx.Intent.CurrentHorizontal * aimSign >= 0)
            {
                var v = ctx.Body.Velocity;
                if (v.X * aimSign < stepSpeed)
                    ctx.Body.Velocity = new Vector2(aimSign * stepSpeed, v.Y);
            }
        }
    }

    // Consume 1-frame hit-confirm + recoil inboxes even when hitstopFrozen (e.g. an
    // armored S3 trade), routing velocity into HeldVelocity while parked in hitstop.
    public override void ApplyConnectFeedback(EnvironmentContext ctx, ref ActionVars vars)
    {
        if (ctx.CombatSystem == null) return;
        if (!vars.AttackConnected && ctx.CombatSystem.PeekHits(vars.HitId) > 0)
            vars.AttackConnected = true;
        ApplyVelocityFeedback(ctx, ctx.CombatSystem.PeekRecoil(vars.HitId));
    }
}

// ---------- Ground combo: S1 → S2 → S3 -----------------------------------------

// Opening ground slash. Wide CCW sweep, red. Holds rather than launches
// (COMBAT_FEEL_PLAN Phase 2): the knockback is a light tap and the slash
// broadcasts a holding field pulling the victim into S2's reach — the combo
// finisher (S3) is where the launch lives. Real hitstun comes from the
// explicit override, not the (now tiny) impulse.
public class GroundSlash1 : SlashLikeAction
{
    // S1's authored knockback (the direction-carrying impulse) and hitstun, shared with the spitter's shot.
    internal const float KnockbackPx      = 60f;
    internal const float HitstunSeconds   = 22f / 60f;
    // Lucina-anchored retime (2026-09-01): jab-shaped — 5f startup / 3f active /
    // 12f swing + 10f recovery ≈ her Jab 1's 5/2/25. The old 2f startup was below
    // the perceptual floor; a slash needs to READ as swing–hit–follow-through.
    protected override float Duration            => FrameData.GroundSlash1.Total;
    protected override float HurtboxStartSeconds  => FrameData.GroundSlash1.Startup;
    protected override float HurtboxActiveSeconds => FrameData.GroundSlash1.Active;
    protected override float ArcRadiusScale      => 1.0f;
    protected override float SweepAngleDeg       => 100f;
    protected override float SweepDirection      => +1f;
    protected override float KnockbackMagnitude  => KnockbackPx;
    // A real swing (2026-11-18; was the default 1, a leftover from the hold-slash days, so
    // the 100 launch floor was the whole knockback and a victim walking in absorbed it).
    // 310 leaves a walker (-60) at about +150 after KnockbackSpeedScale: above walk speed,
    // so the feet slip (MOVEMENT_RESOURCE_MODEL 9) and the advance is interrupted.
    protected override float StrikeSpeed         => PokeStrikeSpeed;
    protected override Color SlashColor          => Color.Red;
    protected override bool  RequireGround       => true;
    protected override bool  RequireAir          => false;
    protected override float HitstunSecondsOverride => HitstunSeconds;   // 22f (was 18f = 0.30 s; +4f 2026-11-06 pacing pass - S2 lands with 7f to spare, S1-and-stop is -3)
    protected override bool  HoldVictims         => false;
    protected override float BodyDamageScale     => 0.5f;    // poke: 0.25 HP
    // Step into follow-through on connect (strictly after active frames close) so neutral
    // S1 tip range stays shorter than CrouchSlash and whiffed S1 doesn't drift forward,
    // while a landed S1 absorbs recoil and leans cleanly into S2.
    protected override float GroundStepSpeed(in ActionVars vars)
        => vars.AttackConnected && vars.TimeInState >= HurtboxStartSeconds + HurtboxActiveSeconds - 0.25f / 60f ? 85f : 0f;
    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        // Hit-confirm (`connected`) is tracked but intentionally does NOT gate the
        // chain right now — the S2 window opens whether or not S1 landed. To make
        // the combo hit-confirmed (Phase 3 whiff-punish), wrap the Slash2Ready set in
        // `if (connected)`.
        // The Dancing-Blade rhythm: the flag only exists once S1 EXITS (12f in), and
        // OpenComboGap holds S2 off for another 0.4 × Duration, so the earliest S2 is
        // frame ~17.
        ConditionState.SetForSeconds(ref c.Slash2Ready, ref c.Slash2ExpireFrame, GroundComboWindowSeconds, f, dt);
        // Leaving the combo pays the finisher's tail (36f, 2026-10-18); the next combo
        // step ignores the countdown, so continuing stays lag-free.
        c.StampRecoveryForSeconds(FrameData.GroundSlash1.EndLag, f, dt);
        OpenComboGap(c, f, dt);
    }
}

// Combo step 2 — mirror-handedness sweep, slightly faster, slightly harder hit.
public class GroundSlash2 : SlashLikeAction
{
    protected override float Duration            => FrameData.GroundSlash2.Total;   // retime: 4f/3f, quicker mid-combo beat
    protected override float HurtboxStartSeconds  => FrameData.GroundSlash2.Startup;
    protected override float HurtboxActiveSeconds => FrameData.GroundSlash2.Active;
    protected override float ArcRadiusScale      => 1.05f;
    protected override float SweepAngleDeg       => 110f;
    protected override float SweepDirection      => -1f;
    protected override float KnockbackMagnitude  => 40f;  
    protected override float StrikeSpeed         => PokeStrikeSpeed;
    protected override Color SlashColor          => Color.Red;
    protected override bool  RequireGround       => true;
    protected override bool  RequireAir          => false;
    protected override float HitstunSecondsOverride => 0.30f;
    protected override bool  HoldVictims         => false;
    protected override float BodyDamageScale     => 0.6f;    // poke: 0.30 HP
    // Forward micro-step during early windup + follow-through to keep pace with S1/S2 pushback.
    protected override float GroundStepSpeed(in ActionVars vars)
        => (vars.TimeInState < HurtboxStartSeconds - 1.5f / 60f)
        || (vars.TimeInState >= HurtboxStartSeconds + HurtboxActiveSeconds - 0.25f / 60f)
            ? 95f : 0f;

    // Combo moves preempt Recovery via higher passive priority.
    public override int PassivePriority => 50;

    protected override bool EntryFromAnyRecoveryIndex => true;
    protected override bool CombosOk(ConditionState c) => c.Slash2Ready;
    protected override int  ComboClickLookbackFrames  => GroundComboClickLookbackFrames;
    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
        => !CrouchSlash.IsIntentionalCrouch(ctx) && base.CheckPreConditions(ctx, ab);
    protected override void OnEnterClearFlags(ConditionState c)
    {
        c.Slash2Ready    = false;
        c.RecoveryActive = false;
    }
    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        // `connected` tracked but not gating — see GroundSlash1.OnExitSetFlags.
        ConditionState.SetForSeconds(ref c.Slash3Ready, ref c.Slash3ExpireFrame, GroundComboWindowSeconds, f, dt);
        c.StampRecoveryForSeconds(FrameData.GroundSlash2.EndLag, f, dt);   // see GroundSlash1
        OpenComboGap(c, f, dt);
    }
}

// Combo finisher — wide 160° CCW sweep, longer reach, hot color, big knockback.
public class GroundSlash3 : SlashLikeAction
{
    protected override float Duration            => FrameData.GroundSlash3.Total;   // retime: ftilt-shaped finisher — 8f/4f
    protected override float HurtboxStartSeconds  => FrameData.GroundSlash3.Startup;
    protected override float HurtboxActiveSeconds => FrameData.GroundSlash3.Active;
    protected override float ArcRadiusScale      => 1.30f;
    protected override float SweepAngleDeg       => 160f;
    protected override float SweepDirection      => +1f;
    protected override float KnockbackMagnitude  => 140f;
    // Combo launcher (300 → 450 after PokeStrikeSpeed rose to 310): 337.5 px/s dv on a
    // stationary player — cleanly above S1/S2 (232.5) and breaks Stab/AirHammer armor (320).
    protected override float StrikeSpeed         => 450f;
    protected override float BodyDamageScale     => 1.2f;    // finisher: 0.60 HP
    protected override float HitstunSecondsOverride => 0.40f;   // 24f: a little UNDER its ~28f post-hit tail (play-test 2026-11-05) - the 40px launch is what makes the retaliation hard, not the frames
    protected override float LaunchDecay         => 350f;    // ~169 px/s applied -> ~40px carry, past slash reach
    // Committed forward step through S3's windup so standstill S1->S2->S3 connects cleanly.
    protected override float GroundStepSpeed(in ActionVars vars)
        => vars.TimeInState < HurtboxStartSeconds - 0.5f / 60f ? 105f : 0f;
    // Light armor through the wind-up and swing (grounded by RequireGround): tanks S1/S2
    // pokes even head-on during S3's 105 px/s windup step (0.75 * (310 + 105) = 311.25)
    // so the finisher can't be jabbed out of its startup, while losing to finishers/heavies.
    private const float ArmorStrength = 315f;
    public override float ArmorProfile(in ActionVars vars)
        => vars.TimeInState < HurtboxStartSeconds + HurtboxActiveSeconds ? ArmorStrength : 0f;
    protected override Color SlashColor          => Color.OrangeRed;
    protected override bool  RequireGround       => true;
    protected override bool  RequireAir          => false;
    // Passive step-off coyote grace: if GroundSlash2's forward micro-step carries the
    // player briefly off a 1-tile lip into FallingState, clicking for the armored
    // finisher within 5f still fires GroundSlash3 instead of dropping into AirSlash1.
    protected override float GroundCoyoteSeconds => StabAction.ArmorCoyoteSeconds;
    public override string   SwingEffect         => HeavyEffect;

    public override int PassivePriority => 50;

    protected override bool EntryFromAnyRecoveryIndex => true;
    protected override bool CombosOk(ConditionState c) => c.Slash3Ready;
    protected override int  ComboClickLookbackFrames  => GroundComboClickLookbackFrames;
    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
        => !CrouchSlash.IsIntentionalCrouch(ctx) && base.CheckPreConditions(ctx, ab);
    protected override void OnEnterClearFlags(ConditionState c)
    {
        c.Slash3Ready    = false;
        c.RecoveryActive = false;
    }
    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        // End of chain — no further combo flag. The finisher pays the long tail
        // (retime: 18f — the launch is the reward, the lag is the price; doubled to
        // 36f 2026-10-18).
        c.StampRecoveryForSeconds(FrameData.GroundSlash3.EndLag, f, dt);
    }
}

// Crouch slash — fires on a grounded click with Down held (IsIntentionalCrouch). Longer
// reach than a stand slash, no combo chain (deliberately a one-and-done from a low
// stance). Preempts GroundSlash1 via higher passive priority; precondition fails
// without Down so the regular slash takes over.
public class CrouchSlash : SlashLikeAction
{
    protected override float Duration            => FrameData.CrouchSlash.Total;   // retime: dtilt-shaped — 7f/3f, quick tail
    protected override float HurtboxStartSeconds  => FrameData.CrouchSlash.Startup;
    protected override float HurtboxActiveSeconds => FrameData.CrouchSlash.Active;
    protected override float ArcRadiusScale      => 1.15f;
    protected override float HitHalfWidthScale   => 0.55f;
    protected override float MinAimY             => 0f;      // low sweep: horizontal or downward only
    protected override float SweepAngleDeg       => 90f;
    protected override float SweepDirection      => +1f;
    protected override float KnockbackMagnitude  => 150f;
    protected override float StrikeSpeed         => 200f;
    protected override float BodyDamageScale     => 0.5f;    // poke: 0.25 HP
    protected override Color SlashColor          => Color.Goldenrod;
    protected override bool  RequireGround       => true;
    protected override bool  RequireAir          => false;
    public override string   SwingEffect         => CrouchEffect;

    // Low horizontal foreshortened sweep: mirror horizontally when facing left so the
    // ground-skimming underside stays on the bottom instead of flipping upside down.
    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (!SwingFxProgress(vars.TimeInState, HurtboxStartSeconds, CrescentSeconds, out float progress)) return;
        if (vars.AttackDir.LengthSquared() < 1e-6f) return;
        bool  flipX = vars.AttackDir.X < 0f;
        float rot   = flipX ? MathF.Atan2(-vars.AttackDir.Y, -vars.AttackDir.X)
                            : MathF.Atan2(vars.AttackDir.Y, vars.AttackDir.X);
        var origin  = body.Position + new Vector2(0f, PlayerCharacter.Radius * 0.45f);
        t.Sprite(CrouchEffect, null, progress, origin, rot, Color.White, mirror: flipX, scale: ArcRadiusScale);
    }

    // Beats GroundSlash1 (30) AND GroundSlash2/3 (50) — mirrors DownAirSlash (52): holding
    // Down is an explicit request for the low poke, so a lingering
    // Slash2Ready/Slash3Ready flag from an earlier standing swing never steals it. Still
    // under GuardRetaliate (55) and the grab family.
    public override int PassivePriority => 52;

    protected override bool CombosOk(ConditionState c) => true;

    protected override void OnEnterClearFlags(ConditionState c)
    {
        c.Slash2Ready    = false;
        c.Slash3Ready    = false;
        c.RecoveryActive = false;
    }

    // True when a slash click should be the low poke: Down is HELD (2026-12-15, designer:
    // "gate crouch slash on holding down and slashing, not on being in crouch state") -
    // whatever the movement state is this frame, so Down+click out of a run, a landing or
    // the frame before CrouchedState comes up is still the crouch slash. The one non-Down
    // case kept is a crouch forced by a low ceiling, where a standing swing can't happen.
    // The seed-bar RMB crouch (EnvironmentContext.SeedCrouch, no Down) stays a standing
    // slash, as before. Reads input and movement only (actions may read movement).
    internal static bool IsIntentionalCrouch(EnvironmentContext ctx)
    {
        if (ctx.Input.Down) return true;
        var move = ctx.CurrentMovement ?? ctx.PreviousState?.Invoke(0);
        return move is CrouchedState && ctx.TryGetCeiling(out _);
    }

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        // Standard slash gating PLUS Down held (IsIntentionalCrouch). The base
        // class doesn't expose CheckPreConditions in a way we can extend
        // cleanly, so we duplicate its check and add the crouch requirement.
        if (!PeekSlashClick(ctx, SlashClickLookbackFrames)) return false;
        if (!EntryOk(ctx)) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;
        if (!ctx.GroundedForActions) return false;
        if (!IsIntentionalCrouch(ctx)) return false;
        return true;
    }

    // No combo flag set on exit — crouch slash terminates the chain. Short tail
    // (dtilt-like): the low poke is the safest normal in the kit.
    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        c.StampRecoveryForSeconds(FrameData.CrouchSlash.EndLag, f, dt);
    }
}

// ---------- Air combo: AS1 → AS2 -----------------------------------------------

// Opening air slash. Tighter & faster than ground S1, blue.
public class AirSlash1 : SlashLikeAction
{
    protected override float Duration            => FrameData.AirSlash1.Total;   // retime: fair-shaped — 6f/3f
    protected override float HurtboxStartSeconds  => FrameData.AirSlash1.Startup;
    protected override float HurtboxActiveSeconds => FrameData.AirSlash1.Active;
    protected override float ArcRadiusScale      => 0.90f;
    protected override float SweepAngleDeg       => 110f;
    protected override float SweepDirection      => +1f;
    protected override float KnockbackMagnitude  => 110f;
    protected override float StrikeSpeed         => 150f;
    protected override float BodyDamageScale     => 0.7f;    // mid: 0.35 HP
    protected override Color SlashColor          => Color.DeepSkyBlue;
    protected override bool  RequireGround       => false;
    protected override bool  RequireAir          => true;
    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        // `connected` tracked but not gating — see GroundSlash1.OnExitSetFlags.
        ConditionState.SetForSeconds(ref c.AirSlash2Ready, ref c.AirSlash2ExpireFrame, 1.0f, f, dt);
        // Leaving the air combo pays AirSlash2's tail (28f, 2026-10-18); AirSlash2
        // itself ignores the countdown.
        c.StampRecoveryForSeconds(FrameData.AirSlash1.EndLag, f, dt);
        OpenComboGap(c, f, dt);
    }
}

// Air combo finisher — bigger CW sweep, more knockback.
public class AirSlash2 : SlashLikeAction
{
    protected override float Duration            => FrameData.AirSlash2.Total;   // retime: bair-shaped finisher — 7f/4f
    protected override float HurtboxStartSeconds  => FrameData.AirSlash2.Startup;
    protected override float HurtboxActiveSeconds => FrameData.AirSlash2.Active;
    protected override float ArcRadiusScale      => 1.10f;
    protected override float SweepAngleDeg       => 140f;
    protected override float SweepDirection      => -1f;
    protected override float KnockbackMagnitude  => 170f;
    protected override float StrikeSpeed         => 230f;
    protected override Color SlashColor          => Color.DeepSkyBlue;
    protected override bool  RequireGround       => false;
    protected override bool  RequireAir          => true;

    public override int PassivePriority => 50;

    protected override bool EntryFromAnyRecoveryIndex => true;
    protected override bool CombosOk(ConditionState c) => c.AirSlash2Ready;
    protected override void OnEnterClearFlags(ConditionState c)
    {
        c.AirSlash2Ready = false;
        c.RecoveryActive = false;
    }
    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        // Air finisher's tail: 14f, doubled to 28f 2026-10-18.
        c.StampRecoveryForSeconds(FrameData.AirSlash2.EndLag, f, dt);
    }
}

// Air turn-around slash. Roadmap §1.6: clicking on the opposite side of facing
// in air fires a fast, narrow, long-reach slash AND flips Facing in air (the
// only mechanism that does so, since PlayerCharacter.Update no longer writes
// Facing in air). Higher passive priority than AirSlash1 so a backward-click
// in air picks this instead of being clamped to perpendicular AirSlash1.
public class AirTurnSlash : SlashLikeAction
{
    protected override float Duration            => FrameData.AirTurnSlash.Total;   // retime: 7f/3f
    protected override float HurtboxStartSeconds  => FrameData.AirTurnSlash.Startup;
    protected override float HurtboxActiveSeconds => FrameData.AirTurnSlash.Active;
    protected override float ArcRadiusScale      => 0.90f;   // long reach; 0.75x of 1.20 (2026-10-18)
    protected override float SweepAngleDeg       => 60f;     // narrow
    protected override float SweepDirection      => +1f;
    protected override float KnockbackMagnitude  => 150f;
    protected override float StrikeSpeed         => 200f;
    protected override float BodyDamageScale     => 0.8f;    // mid: 0.40 HP
    protected override Color SlashColor          => Color.Violet;
    protected override bool  RequireGround       => false;
    protected override bool  RequireAir          => true;
    protected override bool  AllowBackward       => true;

    // Beat AirSlash1 (30/30) when both could fire; AirSlash2 combo (50) still wins.
    public override int PassivePriority => 35;

    // Mouse must be on the side opposite Facing for the turn-around to make
    // sense. Without this, this state would just steal every air-click.
    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!base.CheckPreConditions(ctx, ab)) return false;
        int facing = ab.Facing == 0 ? 1 : ab.Facing;
        float dx = ctx.Input.MouseWorldPosition.X - ctx.Body.Position.X;
        return dx * facing < 0f;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        // Flip facing FIRST so the base class's ComputeSlashDir reads the new
        // facing when hemisphere-clamping (well, it doesn't clamp since
        // AllowBackward=true, but the fallback (Facing, 0) at degenerate input
        // still points the right way).
        ab.Facing = -(ab.Facing == 0 ? 1 : ab.Facing);
        base.Enter(ctx, ab, ref vars);
    }

    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        // No combo follow-up — turn-around is one-and-done.
        c.StampRecoveryForSeconds(FrameData.AirTurnSlash.EndLag, f, dt);
    }
}

// ---------- Down-air: the pogo chop --------------------------------------------

// Overhead-to-downward chop, fired by an air click aimed into the BOTTOM SEXTANT —
// the 60°-wide wedge centred on straight down. Before this existed, a downward air
// click just produced a normal AirSlash1 with its arc rotated; now the aim reads as
// a distinct move with its own clip, its own (heavier) damage, and a long commitment.
//
// The point of it is the POGO. Every slash already carries Newton's-third-law recoil
// (Plans/HIT_FEEL_PLAN.md phase 2b): CombatSystem negates the impulse it delivered,
// scales it by the hitbox's RecoilScale, and drops it in the attacker's per-HitId
// inbox for ApplyActionForces to read one frame later. At the stock 0.15 that's a
// nudge. Turned up to PogoRecoilScale, a connect below you throws you back UP.
//
// Two things stop the raw recoil from being a usable pogo on its own, and
// ApplyActionForces below fixes both:
//
//   1. It scales with what you hit. Recoil is (1+e)·μ·u·RecoilScale, so a light
//      enemy hands back a fraction of what a heavy one does — the bounce would be
//      unpredictable exactly when the player needs to trust it. Hence PogoSpeed as
//      a floor (and PogoMaxSpeed as a ceiling, so a heavy target doesn't fire you
//      off the top of the screen).
//   2. It's ADDITIVE, and you dive into a pogo with downward velocity. Adding 300
//      px/s up to 400 px/s of fall still leaves you falling. So on an entity connect
//      the vertical component is REPLACED, not added — and only ever in the upward
//      direction (MathF.Min against the current Vy), so a hit can never brake an
//      ascent that was already faster.
//
// Tile contacts deliberately keep the plain additive recoil instead: bouncing off
// terrain is a smaller, more incidental effect than bouncing off a body, and it's
// gated (RecoilBreakProtected + RecoilMinMaterialHP) so you only kick off hard rock
// that SURVIVED the chop, never off the dirt you just carved through.
public class DownAirSlash : SlashLikeAction
{
    // Aim wedge. A sextant is 60° wide, so the click direction must sit within 30°
    // of straight down — i.e. its normalized +y component is at least cos(30°).
    internal const float AimCosThreshold  = 0.8660254f;

    // Pogo tuning, calibrated against the jump: JumpVelocity (-100) plus JumpHoldForce
    // (-1500) over MaxJumpHoldTime (0.12) nets roughly -280 px/s. The band sits BELOW
    // that on purpose — a floor bounce is half a jump and even the ceiling barely
    // matches one, so chaining pogos down a line of enemies is a way to stay up, not a
    // cheaper elevator than jumping. (It ran 300/520 first, which put every connect at
    // or above a full jump and made the down-air the best vertical movement in the kit.)
    private const float PogoSpeed        = 200f;
    private const float PogoMaxSpeed     = 280f;
    // ~3.3× the stock slash recoil. Below PogoSpeed this never shows (the floor wins);
    // it's what makes a heavy, fast-closing connect kick back harder than a light one.
    internal const float PogoRecoilScale  = 0.50f;
    // The hitbox carries ONE RecoilScale, and it feeds the tile path too — so turning
    // it up for the entity pogo would also treble the bounce you get off stone, which
    // is a change to terrain feel nobody asked for (a down-aimed air click used to
    // bounce at the stock 0.15). This trims the tile share back to ≈ that: 0.50 × 0.35
    // ≈ 0.175. Raise it toward 1.0 to make chopping off hard rock a real pogo too.
    private const float TileRecoilShare  = 0.35f;

    protected override float Duration             => FrameData.DownAirSlash.Total;   // the most committed air swing (retime: 10f/4f, dair-shaped)
    protected override float HurtboxStartSeconds  => FrameData.DownAirSlash.Startup;
    protected override float HurtboxActiveSeconds => FrameData.DownAirSlash.Active;
    protected override float ArcRadiusScale       => 0.625f;  // reach below the feet; halved from 1.25 (2026-10-18)
    protected override float SweepAngleDeg        => 70f;     // narrow — a chop, not a fan
    protected override float SweepDirection       => +1f;
    protected override float KnockbackMagnitude   => 210f;
    // 250, under CombatState.BigHitStrength (280): a pogo chop shouldn't freeze or
    // shake. A fast dive's body-velocity share can still push a connect over the line.
    protected override float StrikeSpeed          => 250f;
    // The one slash that swings along gravity, so the only one for which the
    // attacker's velocity is fully collinear with AttackDir — see the base class.
    // Undamped, a terminal-velocity connect closed at ~1300 px/s against the 511 of a
    // hovering one and the 795 of the hardest ground launcher, rising without bound in
    // fall height. At 0.3 a dive still reads as heavier than a hover (511 → ~800) and
    // tops out around that ground launcher instead of running past it.
    protected override float StrikeBodyVelocityShare => 0.3f;
    // No launch floor. The shared 180 exists for variants whose closing speed can be
    // ~0 (StrikeSpeed defaults to 1); this one's is 450 before the dive is counted, so
    // the floor could never bind — and a floor is the wrong shape for a move whose
    // whole point is that the knockback tracks how hard you came down.
    protected override float MinLaunch            => 0f;
    protected override float DamageScale          => 1.4f;
    protected override Color SlashColor           => Color.MediumSpringGreen;
    protected override bool  RequireGround        => false;
    protected override bool  RequireAir           => true;
    public override string   SwingEffect          => DownAirEffect;

    // Downward-scooping pogo chop (art faces +Y via ArtForward: 90 in vfx.json);
    // mirror horizontally with facing so the chop cuts across the same side the body faces.
    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (!SwingFxProgress(vars.TimeInState, HurtboxStartSeconds, CrescentSeconds, out float progress)) return;
        if (vars.AttackDir.LengthSquared() < 1e-6f) return;
        float aim = MathF.Atan2(vars.AttackDir.Y, vars.AttackDir.X);
        var origin = body.Position + vars.AttackDir * (ArcRadius * 0.2f);
        t.Sprite(DownAirEffect, null, progress, origin, aim, Color.White, mirror: vars.Facing < 0, scale: ArcRadiusScale);
    }
    // The wedge is only 30° off vertical, so hemisphere-clamping X would barely
    // change the direction — but it would also flatten a back-aimed chop into a
    // perfectly vertical one, losing the bit of aim the player expressed.
    protected override bool  AllowBackward        => true;

    protected override float RecoilScale          => PogoRecoilScale;
    protected override bool  RecoilBreakProtected => true;
    protected override float RecoilMinMaterialHP  => 0.5f;    // same hardness floor the stab uses

    // Beats AirSlash1 (30), AirTurnSlash (35) AND the AirSlash2 combo (50): aiming
    // into the wedge is an explicit request for this move, and having the air combo
    // silently eat it would make the pogo unreliable in exactly the situation you
    // want it (mid-chain, over an enemy). Still under GuardRetaliate (55) and the
    // grab family. Active stays at the shared slash 30, so nothing about how this
    // gets preempted mid-swing changes.
    public override int PassivePriority => 52;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!base.CheckPreConditions(ctx, ab)) return false;
        // +y is down. Inside the wedge iff the click is below us and within 30° of
        // vertical: dy/|d| >= cos(30°).
        var raw = ctx.Input.MouseWorldPosition - ctx.Body.Position;
        float lenSq = raw.LengthSquared();
        if (lenSq < 1e-4f) return false;
        if (raw.Y <= 0f) return false;
        return raw.Y >= AimCosThreshold * MathF.Sqrt(lenSq);
    }

    // One-and-done: no combo flag. The recovery is the chain pace — a landed pogo can
    // still roll into the next down-air on the enemy below, one readable beat later.
    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        c.StampRecoveryForSeconds(FrameData.DownAirSlash.EndLag, f, dt);
    }

    public override void ApplyActionForces(EnvironmentContext ctx, in ActionVars vars) { }

    // Replaces the base's plain `Velocity += recoil` on an ENTITY connect (see the
    // class comment for why additive can't work there). Terrain-only contacts keep the
    // additive form, scaled by TileRecoilShare. Runs in ApplyConnectFeedback so a
    // simultaneous hitstop freeze never drops the pogo.
    public override void ApplyConnectFeedback(EnvironmentContext ctx, ref ActionVars vars)
    {
        if (ctx.CombatSystem == null) return;

        if (ctx.CombatSystem.PeekHits(vars.HitId) <= 0)
        {
            var tile = ctx.CombatSystem.PeekRecoil(vars.HitId);
            if (tile != Vector2.Zero) ApplyVelocityFeedback(ctx, tile * TileRecoilShare);
            return;
        }

        vars.AttackConnected = true;
        ApplyEntityPogo(ctx, ctx.CombatSystem.PeekRecoil(vars.HitId));
    }

    // The entity-connect bounce, shared with a down-aimed BurstAction so the two pogos
    // can't drift apart. `recoil` is the attack's (already RecoilScale'd) inbox read.
    // `scale` shrinks the whole bounce (band and sideways lean) for a caller that wants
    // a lighter pogo; the down-air uses 1.
    internal static void ApplyEntityPogo(EnvironmentContext ctx, Vector2 recoil, float scale = 1f)
    {
        // Recoil opposes the swing, and the swing points (mostly) down, so -Y is the
        // upward share. Clamp it into the pogo band; the floor is what makes a bounce
        // off a featherweight still feel like a bounce.
        float bounce = scale * MathHelper.Clamp(MathF.Abs(recoil.Y), PogoSpeed, PogoMaxSpeed);
        var v = LiveVelocity(ctx);
        // Min, not assignment: y is down, so this only ever makes the velocity MORE
        // upward. A player already rising faster than the pogo keeps their ascent.
        v.Y = MathF.Min(v.Y, -bounce);
        // Horizontal recoil is small (the chop is near-vertical) and reads fine added
        // straight on — it's just the sideways lean of an off-axis hit.
        v.X += recoil.X * scale;
        SetLiveVelocity(ctx, v);
    }
}

// ---------- DashSlash — click during a dash: a fast cut that rides the momentum -----

// A click while DashState runs throws a quick, wide slice on top of it: 3f
// startup, the fastest in the kit, so a dash through someone can be turned into a hit
// on reaction. The price is the tail — RecoverySeconds of end-lag with no air dash
// left (HasDashed stays spent), so a whiffed dash-slash leaves you drifting and open.
// The dash is a movement state, so the slice never shortens it: the burst keeps
// carrying the body through the swing, and part of that speed goes into the strike.
//
// Fires on the LMB press edge (or a buffered Click), not the release: the cut should
// come out the moment the button goes down, and Shift — usually still held from the
// dash chord — makes that press a Shift+LMB one, whose release can easily land after
// the dash is over. Shift is ignored: mid-dash, the click is this move's, not Grab's
// or BlockGrab's.
//
// P53 beats every other candidate for the press — Grab 48 / BlockGrab 46 on
// the Shift+LMB chord, DownAirSlash 52 and the combo steps 50 on the click; the
// precondition only passes during a dash, so it never competes with the ordinary air
// slashes. Like any opener it fires from neutral / a finished recovery.
public class DashSlash : SlashLikeAction
{
    protected override float Duration            => FrameData.DashSlash.Total;
    protected override float HurtboxStartSeconds  => FrameData.DashSlash.Startup;
    protected override float HurtboxActiveSeconds => FrameData.DashSlash.Active;
    protected override float ArcRadiusScale      => 1.15f;
    protected override float SweepAngleDeg       => 120f;
    protected override float SweepDirection      => +1f;
    protected override float KnockbackMagnitude  => 420f;
    // A space-creating poke (todo I, 2026-11-05): no body-velocity share and a modest
    // strike speed; the lowest damage in the kit; a launch that leaves both players free
    // at the same moment with real space between them. Raised 180 -> 260 (2026-11-08,
    // victim dv ~135 -> ~195, carry ~40 -> ~80 px); stun is per-hitbox (none here), so
    // the higher dv doesn't stun. The reach and the 65px dash burst are what it buys;
    // the whiff tail (EndLag, air dash spent) is what it costs.
    protected override float StrikeSpeed         => 400f;
    protected override float StrikeMass          => 5f;      // 2x the player: dv 1.0u instead of 0.75u (2026-11-19)
    protected override float StrikeBodyVelocityShare => 0f;
    protected override float BodyDamageScale     => 0.4f;    // 0.20 HP
    protected override float HitstunSecondsOverride => 0.24f;   // 12f, == the hit tail: neutral on hit
    protected override float LaunchDecay         => 30f;    // sets the carry (see StrikeSpeed)
    protected override Color SlashColor          => Color.Aquamarine;
    protected override bool  RequireGround       => false;
    protected override bool  RequireAir          => false;
    public override string   SwingEffect         => HeavyEffect;

    public override int PassivePriority => 53;
    protected override bool AcceptShiftOpenedClick => true;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (ctx.CurrentMovement is not DashState) return false;
        if (!EntryOk(ctx)) return false;
        if (!ctx.Intents.Peek(IntentType.PressEdge, ctx.CurrentFrame, out _, IntentBuffer.OpenerLookbackFrames)
            && !PeekSlashClick(ctx, SlashClickLookbackFrames)) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;
        return true;
    }

    // Spend the press too (base.Enter takes the Click/LongClick) and claim the active
    // hold so holding LMB through the dash-slash never re-latches a wind-up or emits a
    // trailing slash/stab on release.
    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        base.Enter(ctx, ab, ref vars);
        ctx.Intents.Consume(IntentType.PressEdge, ctx.CurrentFrame);
        ctx.ClaimActivePress();
    }

    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        c.StampRecoveryForSeconds(FrameData.DashSlash.EndLag, f, dt);
    }
}

// ---------- GuardRetaliate — fast counter from a charged parry ------------------

// Fires when LMB is pressed during the GuardCharged window. A forward slash with
// short duration, narrow sweep, big knockback. Consumes the charge on Enter so
// it doesn't refire while the click is held. Higher passive priority than the
// regular slashes so the click goes here instead of a normal GroundSlash1.
public class GuardRetaliateAction : SlashLikeAction
{
    protected override float Duration            => FrameData.GuardRetaliateAction.Total;   // retime: 4f/3f — counters stay fast (Lucina's is frame 4)
    protected override float HurtboxStartSeconds  => FrameData.GuardRetaliateAction.Startup;
    protected override float HurtboxActiveSeconds => FrameData.GuardRetaliateAction.Active;
    protected override float ArcRadiusScale      => 1.20f;
    protected override float SweepAngleDeg       => 70f;
    protected override float SweepDirection      => +1f;
    protected override float KnockbackMagnitude  => 280f;     // top of the slash kit — counters reward heavily
    protected override float StrikeSpeed         => 480f;     // 360 px/s dv: top of slash kit, breaks all superarmor (320)
    protected override float StunSeconds         => CombatState.PlayerStunSeconds;    // the one slash that stuns (was DefaultStunSeconds 0.6 s; 0.36 s since 2026-12-15)
    protected override float BodyDamageScale     => 1.2f;    // counter reward: 0.60 HP
    protected override Color SlashColor          => Color.Cyan;
    protected override bool  RequireGround       => false;
    protected override bool  RequireAir          => false;

    public override int PassivePriority => 55;
    // Above Guard (passive 40) and the Shift+LMB grab chord (48): the counter commits.
    // Without this a click with Shift still held (the natural input after a parry) started
    // the counter and the lookahead evicted it for Guard, or for a grab the next tap asked
    // for the frame hitstun ended, so it never landed (2026-11-06). Flinch (60) and a grab
    // latch still interrupt it.
    public override int ActivePriority  => 50;
    protected override bool AcceptShiftOpenedClick => true;

    protected override int SlashClickLookbackFrames => IntentBuffer.DefaultLookbackFrames;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        // Must be charged AND have a click intent. Don't gate on GuardActive itself — the
        // charge persists for a window after the parry whether Shift is released or still
        // held, so parry → click works either way (the Shift+LMB press still emits a Click).
        if (ctx.Combat?.GuardCharged != true) return false;
        if (!PeekSlashClick(ctx, SlashClickLookbackFrames)) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;
        return true;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        // Consume the charge — one retaliate per parry. Set GuardCharged = false
        // BEFORE base.Enter so a held-click doesn't immediately re-enter from
        // CheckPreConditions (which would still see the click intent until base
        // consumes it).
        if (ctx.Combat != null) ctx.Combat.GuardCharged = false;
        base.Enter(ctx, ab, ref vars);
    }

    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
    {
        c.StampRecoveryForSeconds(FrameData.GuardRetaliateAction.EndLag, f, dt);
    }
}

// ---------- Struggle: the one attack a grabbed player can throw -------------------
//
// COMBAT_FEEL_PLAN Phase 6. A slash exempt from the BlocksAttack gate that grabs impose
// — it requires GrabbedActive and skips the gate the normal slashes obey. It's
// short-range (the grab holds you adjacent) and does NOT stun or knock back the grabber:
// instead each connecting hit erodes the grabber's GrabStrength (GrabStrengthDamage),
// and the grab releases once that reaches 0. Stunning the grabber would let the victim
// trade out of every grab and unbalanced the exchange, so the struggle just wears the
// hold down. Its startup is the grabber's window to throw first: a prompt throw beats a
// struggle, a greedy hold eats it.
public class GrabbedSlash : SlashLikeAction
{
    protected override float Duration            => FrameData.GrabbedSlash.Total;
    protected override float ArcRadiusScale      => 0.9f;     // short — held adjacent
    protected override float SweepAngleDeg       => 80f;
    protected override float SweepDirection      => +1f;
    protected override float KnockbackMagnitude  => 0f;       // no knockback — erodes grab strength instead
    protected override Color SlashColor          => Color.Yellow;
    protected override bool  RequireGround       => false;
    protected override bool  RequireAir          => false;
    // The struggle channel: each connecting hit removes this much grab strength from
    // the grabber (GrabStrengthMax 3 ⇒ breaks on the 3rd). No hitstun is dealt.
    protected override float GrabStrengthDamage  => 0.5f;
    // A struggle hit must have zero effect on either side, not just zero knockback —
    // wearing a grab down should never also shove the grabber (see CombatState's
    // struggle-channel comment).
    protected override float RecoilScale         => 0f;

    // Beats NullAction; no combo. Normal slashes are gated off while grabbed, so this
    // is the only attack available.
    public override int PassivePriority => 36;
    public override bool AllowedWhileGrabbed => true;
    protected override bool AcceptShiftOpenedClick => true;

    protected override int SlashClickLookbackFrames => IntentBuffer.DefaultLookbackFrames;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        // EXEMPT from the BlocksAttack gate (which a grab raises) — that's the whole
        // point. Requires being grabbed + a click intent. Still pays its own
        // recovery between struggles (EntryOk) — mash cadence is throttled by the
        // 0.15s stamp, same rhythm the old recovery priority enforced. The
        // exemption extends to hit disadvantage: a pummeling grabber's hitstun
        // must not lock the victim out of struggling, so only the SELF stamp
        // gates re-entry (flinch still interrupts a struggle swing mid-arc).
        if (ctx.Combat?.GrabbedActive != true) return false;
        if (!PeekSlashClick(ctx, SlashClickLookbackFrames)) return false;
        if (!EntryOk(ctx, 0, ignoreHitDisadvantage: true)) return false;
        return true;
    }

    protected override void OnExitSetFlags(ConditionState c, int f, float dt, bool connected)
        => c.StampRecoveryForSeconds(FrameData.GrabbedSlash.EndLag, f, dt);
}
