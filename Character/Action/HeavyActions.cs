using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// ---------- Stab — long-hold + swipe gesture -----------------------------------

// Linear thrust along the captured swipe direction. Longer duration, longer recovery,
// more knockback than a slash; no combo chain (can't immediately roll into another move).
public class StabAction : ActionState
{
    private const float Duration              = FrameData.StabAction.Total;
    // Active window: opens as the tip whips forward out of the wind-up and now closes
    // just past full extension — a MOMENT, not a smear (Lucina-anchored retime
    // 2026-09-01: 7 active frames, fsmash-shaped, where the old 22-frame window meant
    // the hit could land anywhere in a third of a second and read as mush). The boxes
    // still sweep outward with the live tip (vars.TipExt); DamagePerFrame doubled below
    // to keep the dig — far cells see ~2-3 frames at full reach, so dirt still breaks
    // at the tip while stone survives past mid-reach (a depth gradient, not a loss).
    // Startup 0.18 s (≈11f) unchanged — that number was already fsmash-tier and is what
    // makes the launcher readable.
    private const float HurtboxStartTime      = FrameData.StabAction.Startup;
    private const float HurtboxActiveDuration = FrameData.StabAction.Active;

    // Lunge window: a forward glide that opens early in the wind-up (3f), carries
    // through the active window (0.18–0.30) and ends before the settle (0.55–0.60).
    // During this window the ground-friction modifier dips so the velocity assist
    // below can actually translate the body — outside it, friction is back up to sell
    // the plant. 2026-10-18: start 0.10 → 0.05 and speed 90 → 135 (×1.5), so the lunge
    // is under way before the hit instead of arriving with it.
    private const float LungeStart   = 0.05f;
    private const float LungeEnd     = 0.4f;
    private const float LungeSpeed   = 101f;    // px/s horizontal target during lunge (x0.75 of 135, todo #9)

    // Roadmap §1.7 hitbox bump (1.75×). Reach + half-width both grow so the
    // stab feels longer AND wider, not just longer-thin. BlockReach/HalfWidth
    // below get the same scale.
    private const float Reach                 = PlayerCharacter.Radius * 2.3f  * 1.75f;
    private const float PrimaryHalfWidth      = PlayerCharacter.Radius * 0.4f * 1.75f;
    // Soft mid-attack steering. The captured _stabDir rotates toward the current
    // mouse direction at up to MaxSteerSpeed rad/s, with the total deviation from
    // the initial swipe angle capped at MaxTotalSteer. Lets the player adjust the
    // angle slightly during the wind-up + active window without making stab feel
    // like a homing missile.
    private const float MaxSteerSpeed = 1.8f;     // rad/s
    private const float MaxTotalSteer = 0.55f;    // rad (~31°)
    // Tile-shockwave box — wider than the entity-hitbox (digs a channel rather than a
    // thin slot) and extended past the visible tip by BlockReachFactor, so it ploughs
    // a little deeper than the entity reach. Both boxes' LENGTHS now track the live tip
    // extension (vars.TipExt) per frame rather than springing to a fixed reach, so the
    // dig propagates outward in sync with the thrust instead of detonating at once.
    private const float BlockHalfWidth        = PlayerCharacter.Radius * 0.9f * 1.75f;
    // Block tip overshoot past the primary (entity) tip — "35% deeper". Was an absolute
    // BlockReach ≈ 1.82× Reach; now relative to the live tip so it sweeps in lock-step.
    private const float BlockReachFactor      = 1.35f;
    // Floor on each box's length during the active window so a point-blank stab still
    // connects while the tip is still near the body (vars.TipExt dips slightly negative
    // at the wind-up tail) and the per-frame polygons never go degenerate.
    private const float MinHitLength          = PlayerCharacter.Radius * 2f;
    // Direction-hint magnitude only (HIT_MOMENTUM_PLAN): the stab is the first
    // Collision-mode move, so momentum comes from StrikeSpeed below, not this.
    // KnockbackImpulse stays authored because the parry cone (CombatState.TryParry)
    // and bullet deflection (BulletProjectile.OnHit) read it as the attack's
    // direction, and the parry/invuln early-outs echo it back as recoil.
    private const float KnockbackMagnitude    = 1140f;
    // Doubled with the active-window cut (22f → 7f) so the channel still digs — see
    // the window comment above.
    private const float DamagePerFrame        = TileDamage.TileMaxHP / 2f;
    // What a stab takes off a BODY before the dive/charge boosts. Split from DamagePerFrame
    // so the dig stays tuned on its own — the launcher should hurt more without carving more.
    // 1.3 HP (2026-12-21, Plans/PVP_IDEAS.md; was 0.9): a quick stab out-damages the slash
    // string, an overheld one does 2.1, and a PERFECT release 3.4 of a 4 HP bar (a kill from
    // full with the dive boost on top).
    private const float BodyDamageBase        = 2.6f * SlashLikeAction.SlashDamagePerFrame;
    // Ceiling on dive x charge for BODY damage (todo F); the perfect multiplier rides on top.
    private const float MaxCombinedBoost      = RecoveryAction.MaxBodyDamageBoost;
    // Safe on hit (todo H): past the stab's own ~25f remaining + 24f tail.
    private const float HitstunSeconds        = 0.85f;
    // Sticky stab freezes (see Update): the throw carries the whole heavy tier's 12f, and
    // the sweet spot's 15f at x1.25. It was 4f, which also made a stab's flash, shake and
    // sound read as a poke's (HitFeelSystem tiers on this number).
    private const float StickCatchHitstop    = 0f;        // experiment 2026-12-10: no freeze on the catch (was 8f / 60f)
    private const float StickReleaseHitstop  = CombatState.HeavyHitstopSeconds;
    private const float StickSweetSpotScale  = 1.25f;
    // Collision-mode striker (HitResolver.Resolve): the stab is a virtual body
    // flying at StrikeSpeed along the thrust, on top of the attacker's real
    // velocity — so a dive stab genuinely hits (and pogos) harder than a
    // standing poke. A stationary player target takes (1+e)·u/2 ≈ 488 px/s, and
    // Strength = u clears the stun threshold, so a clean stab launches AND stuns
    // (→ Tumble).
    //
    // Deliberately UNTOUCHED by the knockback pass that cut every slash ~40% and
    // halved the launch floor. The stab is the designated launcher of the kit —
    // slow, committed, single-target, telegraphed by a whole wind-up — and the
    // point of pulling the rest down was to let it read that way instead of being
    // one shove among many. It is now ~2.2× GroundSlash3's launch, where it used
    // to be ~1.3×.
    //
    // 2026-11-02: the striker numbers moved to movement_config.json (Stab*) — a HEAVY,
    // SLOW striker now (speed 380, mass 8× the attacker's, e 0.1). As strike mass grows
    // the target's Δv tends to (1+e)·u, so the stab can't push anyone much faster than it
    // moves itself: strong, reliable "real" velocity with a built-in ceiling, and heavy
    // targets get properly shoved. ≈370 px/s on a standing player (was ≈488).
    // Entity-collision restitution + minimum visible launch: StabRestitution /
    // StabMinLaunch in movement_config.json, with the striker above.
    // Tile recoil (HitResolver.TileRecoil): bounce = (1+e_material)·approach·RecoilScale,
    // fired ONCE PER ATTACK (CombatSystem latches on the dedupe set) against the
    // bounciest surviving surface, floored at MinRecoilSpeed and capped at
    // MaxRecoilSpeed (Hitbox.MaxRecoilSpeed — CombatSystem clamps the per-frame tally,
    // so the cap also covers recoil off a struck body). Both ends are tuned to a
    // jump: a full hop leaves the ground at 100 px/s and gains (1500−600)·0.12 more
    // under the hold, ≈ 54 px of apex, and the one-shot Δv that reaches the same
    // apex is √(2·600·54) ≈ 255 px/s. So a standing stab into stone (1.7·650·0.2 ≈
    // 221) rides the floor up to a jump, and a 400 px/s dive (≈ 357 raw) or a heavy
    // target that barely moved is pulled back DOWN to one — pogo is a movement tool
    // of a known size, not a launch that scales with how fast you arrived. The
    // excess used to read as the attack throwing the player, hence the ceiling.
    // BreakProtected ⇒ cells the stab destroys don't contribute (ploughing
    // through sand / dirt stays thrust-positive); survivors (stone) pogo.
    private const float RecoilScale           = 0.2f;
    private const float MinRecoilSpeed        = 280f;
    private const float MaxRecoilSpeed        = 280f;
    // Ceiling on the upward speed recoil can LEAVE the player with, whatever stacks
    // into it — a body hit and a tile pogo resolving on different frames each clear
    // MaxRecoilSpeed's per-frame cap alone. Just above DownSlash's PogoMaxSpeed (270):
    // a stab off a mob below is the bigger bounce, but stays a jump-sized one.
    private const float MaxRecoilRiseSpeed    = 300f;
    // Hardness floor: sand (MaxHP 0.5) doesn't pogo even on its first contact
    // frame (when BreakProtected can't yet save us — sand takes 2 hits to
    // break). Dirt (1.0) and stone (2.0) still pogo.
    private const float RecoilMinMaterialHP   = 0.5f;

    // Air-stab dive boost. Velocity projected onto _stabDir at the moment of commit
    // maps via clamp + lerp to a scalar in [MinBoost, MaxBoost]. Applied to damage
    // on both hitboxes and to the tile-shockwave box's dimensions (length × boost,
    // width × √boost so the box doesn't grow disproportionately wide). Ground stab
    // always reads 1×.
    private const float MinBoost            = 1.0f;
    private const float MaxBoost            = 2.5f;
    // velAlongStab at which the boost saturates. A clean downward dive easily
    // reaches ~400 px/s (terminal-ish fast-fall); a casual mid-air stab sees
    // 50–100 px/s and stays near baseline.
    private const float BoostReferenceSpeed = 400f;

    // Charge scaling (RecoveryAction's wind-up curve → vars.StabCharge → this).
    // Damage-only, on both boxes: a sweet-spot release doubles what the stab
    // takes off a body AND digs per frame, without inflating the box geometry
    // (that stays the dive boost's job) or the launch — StrikeSpeed keeps its
    // "deliberately untouched" calibration against the parry/recoil/stun stack.
    // The curve makes the effective range: tap ≈ 1×, full ramp + sweet spot 2×,
    // overheld settle 1.6×.


    // Tip ribbon — short lifetime so the trail snaps with the strike rather than
    // lingering past the retract. Render-only; not part of ActionVars.
    private readonly Trail _tipTrail = new(capacity: 10, lifetime: 0.14f);

    // Render-only accessors so Game1's glow pass can render the stab tip as a glowing
    // sphere + trail instead of the flat ribbon. Color depends on grounded-ness.
    public Trail TipTrail => _tipTrail;
    public Color StabColorFor(bool grounded) => ColorFor(grounded);

    public override int ActivePriority  => 30;
    public override int PassivePriority => 30;

    // Remap the overlay clip onto the stab's [0, Duration] so the authored thrust sweeps
    // once over the swing — windup/strike/hold/retract stay synced to the hitbox windows.
    public override float AnimationProgress(in ActionVars vars) => vars.TimeInState / Duration;

    // The stab's live aim (captured at commit, steered toward the cursor within MaxTotalSteer).
    // The animator rotates the authored horizontal thrust onto this so an up/diagonal stab reads.
    public override bool TryAnimationAim(in ActionVars vars, out Vector2 dir)
    { dir = vars.StabDir; return dir.LengthSquared() > 1e-6f; }

    private static Color ColorFor(bool isGrounded) => isGrounded ? Color.Goldenrod : Color.MediumPurple;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!ctx.Intents.Peek(IntentType.Stab, ctx.CurrentFrame, out _)) return false;
        // Strict from-set: only out of neutral/recovery, at a finished countdown.
        if (!EntryOk(ctx)) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;
        // Shift+LMB belongs to the Grab/BlockGrab family (the player beam that
        // also lived there was removed 2026-11-04); a Shift-held press never stabs.
        if (ctx.Input.Shift) return false;
        return true;
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.TimeInState < Duration;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState  = 0f;
        vars.FrameInState = 0;
        // Grounded latch with passive step-off coyote grace (ArmorCoyoteSeconds): stepping
        // off a 1-tile lip into FallingState within the window still commits a grounded stab
        // (superarmor, grounded lunge, Goldenrod cue, Boost = 1x so a step-off never
        // double-dips dive boost and ground armor). Jumps/dashes/knockback invalidate it.
        vars.IsGrounded  = ctx.GroundedWithPassiveCoyote(ArmorCoyoteSeconds);
        vars.HitId       = ctx.HitIds.Next();
        _tipTrail.Clear();

        // Capture swipe direction from the intent; hemisphere-clamp like slash
        // (a backward air swipe routes to AirWhipKick instead).
        int facing = ab.Facing == 0 ? 1 : ab.Facing;
        if (ctx.Intents.Peek(IntentType.Stab, ctx.CurrentFrame, out var intent))
        {
            vars.StabDir = ClampAimToFacing(intent.Direction, facing);
            ctx.Intents.Consume(IntentType.Stab, ctx.CurrentFrame);
        }
        else
        {
            vars.StabDir = new Vector2(facing, 0f);
        }
        vars.InitialStabAngle = MathF.Atan2(vars.StabDir.Y, vars.StabDir.X);

        // Air-stab dive boost: project velocity onto the captured stab direction at the
        // instant of commit. Ground stab + negative projection (velocity opposite to
        // stab) collapse to MinBoost; high-speed aligned dives saturate at MaxBoost.
        // Boost feeds the per-frame publish below: damage × boost on both boxes, and the
        // block box's length × boost / width × √boost so a clean dive digs deeper and a
        // bit wider without ballooning into a giant rectangle.
        if (vars.IsGrounded)
        {
            vars.Boost = 1f;
        }
        else
        {
            float velAlongStab = MathF.Max(0f, Vector2.Dot(vars.StabDir, ctx.Body.Velocity));
            float t = MathHelper.Clamp(velAlongStab / BoostReferenceSpeed, 0f, 1f);
            vars.Boost = MathHelper.Lerp(MinBoost, MaxBoost, t);
        }

        // Wind-up charge → damage multiplier (freshness gate in TakeCharge).
        vars.ChargeBoost = RecoveryAction.TakeChargeDamageBoost(ctx, ref vars);
    }

    // Superarmor through the wind-up + strike (HIT_AIRLOCK_PLAN §4): light pokes
    // (Slash1 strength ~100) can't stuff a committed stab; another stab (~650) or
    // anything stun-tier still breaks it. Armored hits land at scaled-down
    // knockback and full damage (see PlayerCharacter.OnHit) — no flinch, no
    // hitstun. The tail (retract/settle) is unarmored: a whiffed stab is
    // punishable as before.
    //
    // 300 → 190 with the knockback pass, which cut every strength number feeding
    // this comparison by ~40%. Left at 300 the stab would have become unstuffable
    // by anything but another stab — armor that was tuned to lose to the combo
    // finisher (Slash3, now u 300) would silently have started beating it.
    // 190 → 143 (2026-11-02): ×0.75 with the move to comparing the victim's dv.
    // Grounded only (todo K6): plant your feet to not get interrupted; the dive stab is
    // its own reward and can be knocked out of the air. Passive step-offs across a 1-tile
    // lip get ArmorCoyoteSeconds of grace on entry; jumps, dashes, and knockback do not.
    // 143 → 320 after PokeStrikeSpeed rose to 310: tanks S1/S2 pokes both stationary
    // (232.5 px/s dv) and head-on during Stab's 101 px/s lunge (308.25 px/s dv), while
    // still losing to GroundSlash3 (337.5), AirHammer (340), GuardRetaliate (360),
    // Stab (372), and DashSlash (400).
    public  const float ArmorCoyoteSeconds = 5f / 60f;
    private const float ArmorStrength      = 320f;
    public override float ArmorProfile(in ActionVars vars)
        => vars.IsGrounded && vars.TimeInState < HurtboxStartTime + HurtboxActiveDuration ? ArmorStrength : 0f;

    // Larger recovery than slashes — stab can't roll directly into anything.
    // 0.3 → 0.4 (retime): the designated launcher pays the biggest whiff tail.
    private const float RecoverySeconds     = FrameData.StabAction.EndLag;
    // Recovery price of bailing during the wind-up: nothing was swung, so the
    // cancel is nearly free — just enough that guard-flicker can't zero it out.
    private const float WindupEvictSeconds  = FrameData.StabAction.Evict;

    // Commitment envelope: cheap cancel out of the wind-up, the FULL tail price
    // anywhere from the strike on. User intent is always expressible — a guard
    // request mid-strike evicts the stab (guard P40 > stab A30) — but bailing
    // during the swing forfeits the strike AND pays the whole whiff tail, so it
    // is a real trade, not a free cancel. A mashed slash (P30) can't evict at
    // all: recovery's inherited bid loses to the stab's Active 30. Exit stamps
    // recovery from the same number so an eviction pays exactly what was quoted.
    public override int CommitProfile(EnvironmentContext ctx, in ActionVars vars)
        => vars.TimeInState < HurtboxStartTime
            ? SimFrames.FromSeconds(WindupEvictSeconds, ctx.Dt)
            : SimFrames.FromSeconds(RecoverySeconds,    ctx.Dt);

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ab.Condition.StampRecovery(CommitProfile(ctx, in vars), ctx.CurrentFrame);
    }

    // Heavy-stance modifiers throughout the stab; friction dips during the lunge
    // window so the ApplyActionForces velocity assist isn't immediately braked.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        bool inLunge = vars.TimeInState >= LungeStart && vars.TimeInState <= LungeEnd;
        m.MaxWalkSpeed   *= 0.35f;
        m.WalkAccel      *= 0.5f;
        m.MaxAirSpeed    *= 0.6f;
        m.AirDrag        *= 1.3f;
    }

    // Forward glide along the stab direction during the lunge window. Generalized
    // from "Velocity.X" to a full-vector projection so a diagonal or vertical
    // stab carries the player in that direction, not just horizontally (roadmap
    // §1.7). "Ensure-at-least" semantic preserved: project current velocity onto
    // _stabDir, raise to LungeSpeed if below. A player already moving faster
    // along the stab direction isn't nerfed.
    public override void ApplyActionForces(EnvironmentContext ctx, in ActionVars vars)
    {
        // Lunge first (the "ensure ≥ LungeSpeed along stab" assist), then recoil.
        // Order matters: recoil after lunge means a hard surface's back-impulse
        // can actually flip Vx negative (pogo); recoil before lunge would let
        // the lunge re-positivize Vx and erase the pogo entirely.
        if (vars.IsGrounded && vars.TimeInState >= LungeStart && vars.TimeInState <= LungeEnd)
        {
            var v = ctx.Body.Velocity;
            float velAlongStab = Vector2.Dot(v, vars.StabDir);
            if (velAlongStab < LungeSpeed)
                ctx.Body.Velocity = v + vars.StabDir * (LungeSpeed - velAlongStab);
        }
    }

    public override void ApplyConnectFeedback(EnvironmentContext ctx, ref ActionVars vars)
    {
        // Newton's-third-law recoil from last frame's connecting hits. Read once
        // per frame (even while hitstopFrozen, routing into HeldVelocity) so a
        // simultaneous armor/trade freeze never drops the bounce.
        if (ctx.CombatSystem == null) return;
        var recoil = ctx.CombatSystem.PeekRecoil(vars.HitId);
        if (recoil != Vector2.Zero)
        {
            var before = LiveVelocity(ctx);
            var v = before + recoil;
            // y is down. Clamp only the rise the recoil produced: a player already
            // climbing faster than the ceiling keeps that ascent.
            if (recoil.Y < 0f)
                v.Y = MathF.Max(v.Y, MathF.Min(before.Y, -MaxRecoilRiseSpeed));
            SetLiveVelocity(ctx, v);
        }
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;
        _tipTrail.Tick(ctx.Dt);

        // Soft mouse-tracking: rotate _stabDir toward the cursor direction, with
        // both a per-frame angular-velocity cap and a total-deviation cap from
        // the initial angle. Hemisphere-clamp the target like the initial capture
        // so a cursor behind the player doesn't yank the stab backwards.
        int facing = ab.Facing == 0 ? 1 : ab.Facing;
        Vector2 toMouse = ctx.Input.MouseWorldPosition - ctx.Body.Position;
        if (toMouse.X * facing < 0f) toMouse.X = 0f;
        if (toMouse.LengthSquared() > 1e-4f)
        {
            float targetAngle = MathF.Atan2(toMouse.Y, toMouse.X);
            float currentAngle = MathF.Atan2(vars.StabDir.Y, vars.StabDir.X);
            float delta        = WrapAngle(targetAngle - currentAngle);
            float maxStep      = MaxSteerSpeed * ctx.Dt;
            if (delta >  maxStep) delta =  maxStep;
            if (delta < -maxStep) delta = -maxStep;
            float newAngle = currentAngle + delta;
            // Clamp total deviation from initial.
            float dev = WrapAngle(newAngle - vars.InitialStabAngle);
            if (dev >  MaxTotalSteer) newAngle = vars.InitialStabAngle + MaxTotalSteer;
            if (dev < -MaxTotalSteer) newAngle = vars.InitialStabAngle - MaxTotalSteer;
            vars.StabDir = new Vector2(MathF.Cos(newAngle), MathF.Sin(newAngle));
        }

        // Sample the visible tip into the trail so Draw can render a fading ribbon
        // chasing the strike. Cache the extension so Draw doesn't recompute it.
        float prevTipExt = vars.TipExt;
        vars.TipExt = TipExtension(vars.TimeInState / Duration);
        _tipTrail.Push(ctx.Body.Position + vars.StabDir * vars.TipExt);

        if (FrameData.IsInWindow(vars.FrameInState, HurtboxStartTime, HurtboxActiveDuration, ctx.Dt) &&
            ctx.Hitboxes != null)
        {
            // Both stab hitboxes use the actual rotated-rectangle polygon for narrow-phase
            // intersection. Rotation = angle of _stabDir from +X. The broad-phase AABB
            // is computed from the rotated polygon so the cell sweep in CombatSystem
            // still reads correctly.
            float rotation = MathF.Atan2(vars.StabDir.Y, vars.StabDir.X);
            float dmg = DamagePerFrame * vars.Boost * vars.ChargeBoost;
            float bodyDmg = BodyDamageBase * MathF.Min(vars.Boost * vars.ChargeBoost, MaxCombinedBoost)
                          * RecoveryAction.PerfectBody(vars);
            float perfectKb = RecoveryAction.PerfectKnockback(vars);

            // Sticky stab (MovementConfig.StabSticky; Hitbox.Stick): the thrust catches
            // what it hits and carries it at the tip's REAL velocity - the body's plus
            // the extension rate along the thrust - for the rest of the window, then the
            // window's last frame throws it. Two freezes share the heavy tier's budget:
            // the larger on the catch, a short one on the throw. The throw's hitstun is
            // the stab's less the window, so a caught victim is free on the frame an
            // earliest-contact victim of the plain stab was.
            var   mc       = MovementConfig.Current;
            bool  sticky   = mc.StabSticky;
            bool  release  = sticky && FrameData.IsLastWindowFrame(vars.FrameInState, HurtboxStartTime, HurtboxActiveDuration, ctx.Dt);
            var   stick    = !sticky ? StickPhase.None : release ? StickPhase.Release : StickPhase.Hold;
            var   carryVel = ctx.Body.Velocity + vars.StabDir * ((vars.TipExt - prevTipExt) / ctx.Dt);
            float strikeSpeed = release ? mc.StabThrowSpeed : mc.StabStrikeSpeed;
            float hitstun  = release ? HitstunSeconds - HurtboxActiveDuration : HitstunSeconds;
            float hitstop  = !sticky ? -1f
                           : (release ? StickReleaseHitstop : StickCatchHitstop)
                             * (vars.PerfectCharge ? StickSweetSpotScale : 1f);

            // Each box grows from the body out to the LIVE tip (vars.TipExt, the same
            // curve that drives the visible thrust + glow), floored so a point-blank
            // connect still lands and the polygon never degenerates. A box of length L
            // centered at Body + dir*(L/2) spans Body → Body + dir*L, so its leading
            // edge sits exactly on the tip and the dig carves outward in sync with the
            // animation instead of detonating the whole reach at once. Built per frame
            // (varying length) instead of from a cached static polygon.
            float primaryLen = MathHelper.Clamp(vars.TipExt, MinHitLength, Reach);
            float blockLen   = MathF.Max(vars.TipExt * BlockReachFactor, MinHitLength) * vars.Boost;
            float blockHalfW = BlockHalfWidth * MathF.Sqrt(vars.Boost);

            // Primary thrust — entity + tile damage along the thrust line, body → tip.
            var primaryPoly   = Polygon.CreateRectangle(primaryLen, PrimaryHalfWidth * 2f);
            var primaryCenter = ctx.Body.Position + vars.StabDir * (primaryLen * 0.5f);
            var primaryAABB   = primaryPoly.GetBoundingBox(primaryCenter, rotation);
            ctx.Hitboxes.Publish(new Hitbox(
                primaryAABB, vars.HitId, dmg,
                vars.StabDir * KnockbackMagnitude,
                ctx.Faction, ctx.SelfId, ColorFor(vars.IsGrounded),
                bodyDamage: bodyDmg,
                hitstunSecondsOverride: hitstun,
                hitstopSecondsOverride: hitstop,
                stick: stick, carryVelocity: carryVel,
                shape: primaryPoly, shapePos: primaryCenter, shapeRotation: rotation,
                recoilScale: RecoilScale, recoilBreakProtected: true,
                recoilMinMaterialHP: RecoilMinMaterialHP,
                mode: KnockbackMode.Collision,
                strikeDir: vars.StabDir,
                strikeVelocity: ctx.Body.Velocity + vars.StabDir * (strikeSpeed * perfectKb),
                strikeMass: ctx.Mass * MovementConfig.Current.StabStrikeMassScale,
                restitution: MovementConfig.Current.StabRestitution,
                minLaunch: MovementConfig.Current.StabMinLaunch * perfectKb,
                minRecoilSpeed: MinRecoilSpeed,
                maxRecoilSpeed: MaxRecoilSpeed,
                origin: ctx.Body.Position,
                launchDecay: MovementConfig.Current.StabLaunchDecay,
                launchImpactMass: MovementConfig.Current.StabLaunchImpactMass,
                launchBounce: MovementConfig.Current.StabLaunchBounce,
                clank: ClankKind.Blade,
                tileImpact: RecoveryAction.PerfectImpact(vars),
                sweetSpot: vars.PerfectCharge));

            // Block-shockwave — same HitId so entities that overlap both count once. No
            // knockback (knockback comes from the primary box). Tiles only — passes
            // cleanly past entities along the thrust axis. Tracks the tip like the primary
            // box but BlockReachFactor longer and boost-scaled in length×boost / width×√boost,
            // so a well-aligned air dive digs a substantially deeper + slightly wider channel.
            var blockPoly   = Polygon.CreateRectangle(blockLen, blockHalfW * 2f);
            var blockCenter = ctx.Body.Position + vars.StabDir * (blockLen * 0.5f);
            var blockAABB   = blockPoly.GetBoundingBox(blockCenter, rotation);
            // Brighten the debug color in proportion to boost so the bigger box reads
            // visually distinct from a baseline stab when DebugDrawHitboxes is on.
            float boostT = (vars.Boost - MinBoost) / (MaxBoost - MinBoost);
            var blockColor = Color.Lerp(Color.Lerp(ColorFor(vars.IsGrounded), Color.Gray, 0.4f), Color.White, boostT * 0.5f);
            ctx.Hitboxes.Publish(new Hitbox(
                blockAABB, vars.HitId, dmg,
                Vector2.Zero,
                ctx.Faction, ctx.SelfId,
                blockColor,
                HitTargets.TilesOnly,
                shape: blockPoly, shapePos: blockCenter, shapeRotation: rotation,
                strikeDir: vars.StabDir,
                origin: ctx.Body.Position,
                tileImpact: RecoveryAction.PerfectImpact(vars)));
        }
    }

    // Wrap an angle into [-π, π] so steering math doesn't wind up around a full circle.
    private static float WrapAngle(float a)
    {
        while (a >  MathF.PI) a -= MathF.Tau;
        while (a < -MathF.PI) a += MathF.Tau;
        return a;
    }

    // Phase boundaries for the visible extension curve (in normalized state time
    // t = _timeInState / Duration). The strike phase is what the hurtbox active
    // window is timed against — it opens at ~WindupEnd and closes inside Hold.
    private const float WindupEnd      = 0.18f;  // small backward draw of the arm
    private const float StrikeEnd      = 0.42f;  // tip reaches full reach
    private const float HoldEnd        = 0.67f;  // holds at full reach before retracting
    private const float PullbackFrac   = 0.10f;  // how far back the tip pulls, as a fraction of Reach

    // Tip extension along _stabDir at normalized state-time `t`, in pixels.
    // Negative = pulled back behind the body. Built as four piecewise cubic
    // Béziers so each phase keeps a tangent we control: a soft windup, a fast
    // snap, a hold at full reach, and a smooth retract. The control-point
    // biases shape the easing:
    //   • Windup:   P1 near P0 → slow start (the wind-up "settles").
    //   • Strike:   P1 near P0, P2 near P3 → ease-in-out with a steep middle,
    //               reading as anticipation → snap.
    //   • Retract:  P1 near P0, P2 ~ P3 → ease-out, the arm relaxes.
    private static float TipExtension(float t)
    {
        t = MathHelper.Clamp(t, 0f, 1f);
        float pb = -PullbackFrac * Reach;
        if (t < WindupEnd)
        {
            float u = t / WindupEnd;
            return Bezier.Cubic(0f, 0f, pb, pb, u);
        }
        if (t < StrikeEnd)
        {
            float u = (t - WindupEnd) / (StrikeEnd - WindupEnd);
            return Bezier.Cubic(pb, pb, Reach * 1.08f, Reach, u);
        }
        if (t < HoldEnd) return Reach;
        {
            float u = (t - HoldEnd) / (1f - HoldEnd);
            return Bezier.Cubic(Reach, Reach, 0f, 0f, u);
        }
    }

    // The thrust is the streak sheet: a flat white spike out of the weapon hand along the
    // blade. It has to ride the HAND, which only the animated pose knows, so it is a clip
    // attachment on the stab clip's knife point (SkeletonStates/*/stab.json, timed there to
    // open a frame ahead of the hitbox) rather than a Telegraph shape; naming it here is
    // what stands the glow pass's tip sphere down. With no sheet loaded the glow pass
    // (GlowRenderer, via TipTrail / StabColorFor) still draws the sphere instead.
    public const string StreakEffect = "stab_streak";
    public override string SwingEffect => StreakEffect;

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars) { }
}

// ---------- Air whip-kick — the backward air swipe ---------------------------------

// Turn-around whip kick (replaced AirSpinStab 2026-10-20). A Stab swipe pointed
// opposite Facing while airborne flips Facing and snaps the near leg out the new way:
// a thin, fast, long line where the stab is a fat, slow, aimed thrust. Same trigger and
// endlag as the old spin-stab; what changed is the hit shape and the timing:
//   • startup 6f (stab 11f), active 5f — the leg is out before the opponent can react;
//   • one rotated rectangle ~1.3× the stab's reach and about a third of its width,
//     full length for the whole active window (a whip lands at the tip, it doesn't
//     sweep out from the body the way a thrust does);
//   • a sweet spot at the tip (the last SweetLength), 2× damage and 1.5× launch. Both
//     boxes share one HitId and the sweet spot is published FIRST: CombatSystem
//     resolves boxes in publish order and dedupes entities per (HitId, target), so a
//     victim at the tip takes the sweet hit alone, never tip + line stacked (the same
//     arrangement as AirHammerAction's core);
//   • aim is the swipe's, clamped to ±MaxAimAngle of horizontal at commit and fixed
//     after — limited adjustment, no mid-move homing toward the cursor;
//   • launch well below the stab (StabAction stays the kit's launcher), no dive boost,
//     no armor, no pogo — it's a poke for turning a chase around, not a commitment.
// The glow pass chases the same sim tip (body + StabDir · TipExt) the stab's does, so
// the streak runs out along the hitbox line.
public class AirWhipKick : ActionState
{
    private const float Duration              = FrameData.AirWhipKick.Total;
    private const float HurtboxStartTime      = FrameData.AirWhipKick.Startup;
    private const float HurtboxActiveDuration = FrameData.AirWhipKick.Active;
    // 5.2R → 4.16R (2026-10-20, ×0.8 after the first playtest: too long).
    private const float Reach                 = PlayerCharacter.Radius * 4.16f;
    private const float HalfWidth             = PlayerCharacter.Radius * 0.25f;
    // The line starts at the drawn HIP, not the body center: at Game1.SkeletonScale the
    // clip draws the hip 10 px below Body.Position and the kicking leg runs flat at that
    // height through the active window (measured off airwhipkick.json through the real
    // animator + AttackGlowSystem.RigRoot). Centered on the body, the 6 px line sat
    // wholly above the leg.
    private const float HipDrop               = PlayerCharacter.Radius * 0.83f;
    // ±25° of horizontal: up-back and down-back kicks read, a vertical one doesn't
    // (the down-swipe belongs to AirHammerAction anyway).
    private const float MaxAimAngle           = 0.44f;
    // Tile number per active frame — 5 frames ≈ 1.25 TileMaxHP, so the kick slits dirt
    // along its line and bounces off stone. Body damage is the stock slash's 0.5.
    private const float TileDamagePerFrame    = TileDamage.TileMaxHP / 4f;
    private const float BodyDamage            = 0.6f;   // heavy tier (todo F); the tip sweet spot doubles it
    private const float HitstunSeconds        = 0.80f;  // safe on hit (todo H)
    // Collision-mode launch (HIT_MOMENTUM_PLAN): between GroundSlash3 (300) and the
    // counter (380), about half the stab's 650. KnockbackMagnitude is the direction
    // hint the parry cone and bullet deflection read, same as the stab's.
    private const float StrikeSpeed           = 340f;
    private const float KnockbackMagnitude    = 600f;
    private const float Restitution           = 0.5f;
    private const float MinLaunch             = 100f;
    // Sweet spot: the last SweetLength of the line (the foot), a little fatter than the
    // shin so it's hittable, 2× damage (body AND tile) and 1.5× launch. Launch was 3×
    // (2026-12-15, designer: "not instadeath on stages"): 3 × 340 put ~574 px/s on the
    // victim, which at WhipKickLaunchDecay × LaunchDecayScale = 200 px/s² carries ~820 px
    // from launch alone - a ring-out from mid-island on the ~600 px `island`. 1.5× is
    // ~287 px/s, ~200 px of carry from rest: a big shove toward the edge, survivable from
    // the middle. The damage bonus stays the tipper's reward.
    private const float SweetLength           = PlayerCharacter.Radius * 1.04f;   // ×0.8 with Reach
    private const float SweetHalfWidth        = PlayerCharacter.Radius * 0.35f;
    private const float SweetDamageMult       = 2f;
    private const float SweetKnockbackMult    = 1.5f;   // was 3 (2026-12-15)
    // Endlag matches the stab it replaced: the same tail after the active window
    // (≈0.3 s) and the same recovery stamp, with the stab's cheap wind-up cancel.
    private const float RecoverySeconds       = FrameData.AirWhipKick.EndLag;
    private const float WindupEvictSeconds    = FrameData.AirWhipKick.Evict;

    // Tip-extension beats (normalized time): chamber, snap out to full reach by the
    // first active frame, hold through the window, then fold the leg back.
    private const float ChamberEnd = 0.10f;
    private const float SnapEnd    = HurtboxStartTime / Duration;
    private const float HoldEnd    = (HurtboxStartTime + HurtboxActiveDuration) / Duration + 0.05f;

    private static readonly Color KickColor = Color.Orchid;

    // Render-only fallback ribbon, as StabAction.TipTrail.
    private readonly Trail _tipTrail = new(capacity: 10, lifetime: 0.12f);
    public Trail TipTrail => _tipTrail;
    public Color KickGlowColor => KickColor;

    // Where the kick's line (hitboxes, glow tip) starts: the drawn hip.
    public static Vector2 LineOrigin(Vector2 bodyPos) => bodyPos + new Vector2(0f, HipDrop);

    public override int ActivePriority  => 30;
    // Beats StabAction (30) on a backward air swipe; AirHammerAction (36) still takes
    // a swipe near straight down.
    public override int PassivePriority => 35;

    public override float AnimationProgress(in ActionVars vars) => vars.TimeInState / Duration;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!ctx.Intents.Peek(IntentType.Stab, ctx.CurrentFrame, out var intent)) return false;
        if (!EntryOk(ctx)) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;
        if (ctx.Input.Shift) return false;              // Shift+swipe is the Grab family's
        if (ctx.GroundedForActions) return false;        // air-only
        int facing = ab.Facing == 0 ? 1 : ab.Facing;
        return intent.Direction.X * facing < 0f;         // backward swipe
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.TimeInState < Duration;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState  = 0f;
        vars.FrameInState = 0;
        vars.IsGrounded  = false;
        vars.HitId       = ctx.HitIds.Next();
        vars.TipExt      = 0f;
        _tipTrail.Clear();

        ab.Facing = -(ab.Facing == 0 ? 1 : ab.Facing);
        int facing = ab.Facing;

        // Swipe angle measured from the NEW facing's horizontal, clamped to the cone.
        float angle = 0f;
        if (ctx.Intents.Peek(IntentType.Stab, ctx.CurrentFrame, out var intent))
        {
            var d = intent.Direction;
            if (d.LengthSquared() > 1e-4f)
                angle = MathF.Atan2(d.Y, MathF.Abs(d.X));
            ctx.Intents.Consume(IntentType.Stab, ctx.CurrentFrame);
        }
        angle = MathHelper.Clamp(angle, -MaxAimAngle, MaxAimAngle);
        vars.StabDir = new Vector2(facing * MathF.Cos(angle), MathF.Sin(angle));
        vars.InitialStabAngle = MathF.Atan2(vars.StabDir.Y, vars.StabDir.X);

        // Wind-up charge → damage multiplier, the same handoff StabAction reads.
        vars.ChargeBoost = RecoveryAction.TakeChargeDamageBoost(ctx, ref vars);
    }

    public override int CommitProfile(EnvironmentContext ctx, in ActionVars vars)
        => vars.TimeInState < HurtboxStartTime
            ? SimFrames.FromSeconds(WindupEvictSeconds, ctx.Dt)
            : SimFrames.FromSeconds(RecoverySeconds,    ctx.Dt);

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ab.Condition.StampRecovery(CommitProfile(ctx, in vars), ctx.CurrentFrame);
    }

    // Light air stance — the kick holds the body's line rather than braking it.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        m.MaxAirSpeed *= 0.8f;
        m.AirDrag     *= 1.15f;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;
        _tipTrail.Tick(ctx.Dt);
        vars.TipExt = TipExtension(vars.TimeInState / Duration);
        _tipTrail.Push(LineOrigin(ctx.Body.Position) + vars.StabDir * vars.TipExt);

        if (!FrameData.IsInWindow(vars.FrameInState, HurtboxStartTime, HurtboxActiveDuration, ctx.Dt) ||
            ctx.Hitboxes == null) return;

        // Sweet spot first — see the class comment on publish order.
        PublishLine(ctx, vars, Reach - SweetLength, SweetLength, SweetHalfWidth,
                    SweetDamageMult, SweetKnockbackMult, Color.White, sweetSpot: true);
        PublishLine(ctx, vars, 0f, Reach, HalfWidth, 1f, 1f, KickColor, sweetSpot: vars.PerfectCharge);
    }

    // One rotated rectangle along StabDir, spanning [start, start + length] px from the
    // hip (LineOrigin). Damage and launch scale by the given multipliers.
    private static void PublishLine(EnvironmentContext ctx, in ActionVars vars,
                                    float start, float length, float halfWidth,
                                    float damageMult, float knockbackMult, Color color,
                                    bool sweetSpot = false)
    {
        float rotation = MathF.Atan2(vars.StabDir.Y, vars.StabDir.X);
        var poly   = Polygon.CreateRectangle(length, halfWidth * 2f);
        var origin = LineOrigin(ctx.Body.Position);
        var center = origin + vars.StabDir * (start + length * 0.5f);
        ctx.Hitboxes.Publish(new Hitbox(
            poly.GetBoundingBox(center, rotation), vars.HitId,
            TileDamagePerFrame * damageMult * vars.ChargeBoost,
            vars.StabDir * KnockbackMagnitude,
            ctx.Faction, ctx.SelfId, color,
            bodyDamage: BodyDamage * MathF.Min(damageMult * vars.ChargeBoost, RecoveryAction.MaxBodyDamageBoost)
                        * RecoveryAction.PerfectBody(vars),
            hitstunSecondsOverride: HitstunSeconds,
            shape: poly, shapePos: center, shapeRotation: rotation,
            mode: KnockbackMode.Collision,
            strikeDir: vars.StabDir,
            strikeVelocity: ctx.Body.Velocity
                            + vars.StabDir * (StrikeSpeed * knockbackMult * RecoveryAction.PerfectKnockback(vars)),
            strikeMass: ctx.Mass,
            restitution: Restitution,
            minLaunch: MinLaunch * knockbackMult * RecoveryAction.PerfectKnockback(vars),
            origin: origin,
            launchDecay: MovementConfig.Current.WhipKickLaunchDecay,
            clank: ClankKind.Blunt,
            tileImpact: RecoveryAction.PerfectImpact(vars),
            sweetSpot: sweetSpot));
    }

    // Tip extension along StabDir at normalized time t, in px: a short chamber at the
    // body, a snap to full reach timed to the first active frame, a hold through the
    // window, then the fold back in.
    private static float TipExtension(float t)
    {
        t = MathHelper.Clamp(t, 0f, 1f);
        float chamber = PlayerCharacter.Radius * 0.5f;
        if (t < ChamberEnd) return Bezier.Cubic(0f, 0f, chamber, chamber, t / ChamberEnd);
        if (t < SnapEnd)    return Bezier.Cubic(chamber, chamber, Reach * 1.05f, Reach,
                                                (t - ChamberEnd) / (SnapEnd - ChamberEnd));
        if (t < HoldEnd)    return Reach;
        return Bezier.Cubic(Reach, Reach, 0f, 0f, (t - HoldEnd) / (1f - HoldEnd));
    }

    public const string KickEffect = "back_kick";
    private const float KickFxSeconds = 10f / 60f;   // 1f snap-out + 4f peak burst + 3f follow-through + 2f remnant
    public override string SwingEffect => KickEffect;

    // Linear speed-lines from the hip (LineOrigin) detonating at the foot sweet spot.
    // Mirror horizontally when kicking left so the burst stays right-side-up.
    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (!SwingFxProgress(vars.TimeInState, HurtboxStartTime, KickFxSeconds, out float progress)) return;
        if (vars.StabDir.LengthSquared() < 1e-6f) return;
        bool  flipX = vars.StabDir.X < 0f;
        float rot   = flipX ? MathF.Atan2(-vars.StabDir.Y, -vars.StabDir.X)
                            : MathF.Atan2(vars.StabDir.Y, vars.StabDir.X);
        t.Sprite(KickEffect, null, progress, LineOrigin(body.Position), rot, Color.White, mirror: flipX);
    }
}

// ---------- Air hammer — the down-swipe stab, airborne ---------------------------

// Double-fisted overhead hammer. Same long-hold + swipe gesture as the stab, but an
// airborne swipe within 30° of straight down routes here instead of into a downward
// stab (StabAction / AirWhipKick). Slower than the stab to come out, with two small
// square boxes under the player instead of a thrust line:
//   • the outer box — a moderate square just below and slightly ahead of the body;
//   • the sweet spot — a smaller square at its center, 2× damage and 4× launch.
// Both share one HitId and the sweet spot is published FIRST: CombatSystem resolves
// boxes in publish order and dedupes entities per (HitId, target), so a victim inside
// the core takes the sweet-spot hit alone, never core + outer stacked.
//
// "Weighty": the striker is heavier than the player (StrikeMassScale), so more of the
// swing transfers into the victim, and almost none comes back — RecoilScale is tiny
// and MaxRecoilSpeed caps what a heavy victim can kick back. No pogo.
public class AirHammerAction : ActionState
{
    // Bottom sextant, same wedge DownAirSlash uses for the click: the swipe's
    // normalized +y component must be at least cos(30°).
    private const float AimCosThreshold = 0.8660254f;

    private const float Duration              = FrameData.AirHammerAction.Total;
    // Moderate wind-up: 15f, a beat longer than the stab's 11f — the hands have to
    // come up and together overhead before they come down.
    private const float HurtboxStartTime      = FrameData.AirHammerAction.Startup;
    private const float HurtboxActiveDuration = FrameData.AirHammerAction.Active;

    // Outer box: a square one body-diameter wide, centered under the feet and nudged
    // a little toward Facing. Sweet spot: a square ~40% of that, at the same center.
    private const float OuterSide       = PlayerCharacter.Radius * 2.0f;
    private const float SweetSide       = PlayerCharacter.Radius * 0.8f;
    private const float ForwardOffset   = PlayerCharacter.Radius * 0.35f;
    private const float DownOffset      = PlayerCharacter.Radius * 1.9f;

    // Body damage is per connect (deduped), tile damage per active frame. The outer
    // box takes 2× a stock slash off a body; the sweet spot doubles both channels.
    // Over the 4 active frames the outer box digs 1.6 (breaks dirt, chips stone)
    // and the core cell takes another 3.2 on top, so the strike punches a stone hole.
    private const float OuterBodyDamage = 0.8f;   // heavy tier (todo F; was 1.0 / sweet 2.0)
    private const float HitstunSeconds  = 0.80f;  // safe on hit (todo H)
    // Launch (todo H): the outer box carries ~50px, the sweet spot several screens.
    private const float LaunchDecay     = 500f;
    private const float LaunchMass      = 2f;
    private const float OuterTileDamage = TileDamage.TileMaxHP * 0.4f;
    private const float SweetDamageMult = 2f;

    // Collision-mode striker. Launch on an equal-mass target is (1+e)·μ/m_t·u, linear
    // in u, so the sweet spot's 4× is 4× the strike speed. Outer: ≈340 px/s on a
    // standing player (breaks 320 superarmor, between GroundSlash3 and Stab's ≈372);
    // sweet spot ≈1360, a spike that out-launches everything else in the kit, by request.
    private const float StrikeSpeed           = 340f;
    private const float SweetKnockbackMult    = 4f;
    private const float StrikeMassScale       = 2f;       // × attacker mass
    private const float StrikeBodyVelocityShare = 0.3f;   // dive adds a little, as DownAirSlash
    private const float Restitution           = 0.5f;
    private const float MinLaunch             = 120f;
    // Slight lean toward Facing, so the victim is driven down-and-away rather than
    // pinned directly under the attacker.
    private const float StrikeForwardLean     = 0.2f;
    // Direction hint for parry cones / deflection (see StabAction.KnockbackMagnitude).
    private const float KnockbackMagnitude    = 900f;

    // Little recoil: a sweet-spot connect on a player (J ≈ 3000) comes back at ≈60.
    private const float RecoilScale           = 0.02f;
    private const float MaxRecoilSpeed        = 60f;

    // The fists drive the body down with them through the active window — an
    // "ensure at least" on downward speed, never a brake on a faster fall.
    private const float SlamSpeed             = 180f;

    // Armor through wind-up + strike, same threshold and reasoning as the stab.
    private const float ArmorStrength         = 320f;   // dv units, as StabAction's
    private const float RecoverySeconds       = FrameData.AirHammerAction.EndLag;
    private const float WindupEvictSeconds    = FrameData.AirHammerAction.Evict;

    private static readonly Color HammerColor = Color.OrangeRed;

    public override int ActivePriority  => 30;
    // Beats StabAction (30) and AirWhipKick (35): a backward-down swipe is still a
    // hammer, not a spin-stab.
    public override int PassivePriority => 36;

    public override float AnimationProgress(in ActionVars vars) => vars.TimeInState / Duration;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        if (!ctx.Intents.Peek(IntentType.Stab, ctx.CurrentFrame, out var intent)) return false;
        if (!EntryOk(ctx)) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;
        if (ctx.Input.Shift) return false;   // Shift-swipe belongs to the Grab family (see StabAction)
        if (ctx.GroundedForActions) return false;
        var d = intent.Direction;
        float lenSq = d.LengthSquared();
        if (lenSq < 1e-4f || d.Y <= 0f) return false;
        return d.Y >= AimCosThreshold * MathF.Sqrt(lenSq);
    }

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.TimeInState < Duration;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState  = 0f;
        vars.FrameInState = 0;
        vars.IsGrounded  = false;
        vars.HitId       = ctx.HitIds.Next();
        vars.Facing      = ab.Facing == 0 ? 1 : ab.Facing;
        ctx.Intents.Consume(IntentType.Stab, ctx.CurrentFrame);
        // Wind-up charge → damage multiplier, the same handoff StabAction reads.
        vars.ChargeBoost = RecoveryAction.TakeChargeDamageBoost(ctx, ref vars);
    }

    public override float ArmorProfile(in ActionVars vars)
        => vars.TimeInState < HurtboxStartTime + HurtboxActiveDuration ? ArmorStrength : 0f;

    public override int CommitProfile(EnvironmentContext ctx, in ActionVars vars)
        => vars.TimeInState < HurtboxStartTime
            ? SimFrames.FromSeconds(WindupEvictSeconds, ctx.Dt)
            : SimFrames.FromSeconds(RecoverySeconds,    ctx.Dt);

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ab.Condition.StampRecovery(CommitProfile(ctx, in vars), ctx.CurrentFrame);
    }

    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        m.MaxAirSpeed *= 0.6f;
        m.AirDrag     *= 1.3f;
    }

    private static bool InActiveWindow(float t)
        => t >= HurtboxStartTime && t <= HurtboxStartTime + HurtboxActiveDuration;

    public override void ApplyActionForces(EnvironmentContext ctx, in ActionVars vars)
    {
        if (InActiveWindow(vars.TimeInState) && ctx.Body.Velocity.Y < SlamSpeed)
            ctx.Body.Velocity = new Vector2(ctx.Body.Velocity.X, SlamSpeed);
    }

    public override void ApplyConnectFeedback(EnvironmentContext ctx, ref ActionVars vars)
    {
        if (ctx.CombatSystem == null) return;
        ApplyVelocityFeedback(ctx, ctx.CombatSystem.PeekRecoil(vars.HitId));
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;
        if (!FrameData.IsInWindow(vars.FrameInState, HurtboxStartTime, HurtboxActiveDuration, ctx.Dt) || ctx.Hitboxes == null) return;

        var center    = ctx.Body.Position + new Vector2(vars.Facing * ForwardOffset, DownOffset);
        var strikeDir = Vector2.Normalize(new Vector2(vars.Facing * StrikeForwardLean, 1f));
        var bodyVel   = ctx.Body.Velocity * StrikeBodyVelocityShare;
        float mass    = ctx.Mass * StrikeMassScale;

        // Charge scales damage on both boxes; body damage caps at MaxBodyDamageBoost.
        // A perfect release steps tile damage, launch and body damage up again.
        float charge    = vars.ChargeBoost;
        float tile      = OuterTileDamage * charge;
        float impact    = RecoveryAction.PerfectImpact(vars);
        float pBody     = RecoveryAction.PerfectBody(vars);
        float pKb       = RecoveryAction.PerfectKnockback(vars);
        float sweetBody = MathF.Min(SweetDamageMult * charge, RecoveryAction.MaxBodyDamageBoost) * pBody;

        // Sweet spot first — see the class comment on publish order.
        PublishBox(ctx, vars.HitId, center, SweetSide, SweetSide * 1.5f,
                   tile * SweetDamageMult, OuterBodyDamage * sweetBody,
                   strikeDir, bodyVel + strikeDir * (StrikeSpeed * SweetKnockbackMult * pKb),
                   mass, MinLaunch * SweetKnockbackMult * pKb, Color.White, impact,
                   stunSeconds: CombatState.PlayerStunSeconds,    // the spike stuns (0.36 s; was DefaultStunSeconds 0.6 s); the outer box only launches
                   sweetSpot: true);

        PublishBox(ctx, vars.HitId, center, OuterSide, OuterSide * 1.5f, 
                   tile, OuterBodyDamage * charge * pBody,
                   strikeDir, bodyVel + strikeDir * (StrikeSpeed * pKb),
                   mass, MinLaunch * pKb, HammerColor, impact,
                   sweetSpot: vars.PerfectCharge);
    }

    public const string HammerEffect = "air_hammer";
    private const float HammerFxSeconds = 10f / 60f;   // 1f plunge + 4f peak slam + 3f split + 2f remnant
    public override string SwingEffect => HammerEffect;

    // Twin downward plunge ribbons into a bottom impact shock-crescent, anchored at the
    // impact floor of the hammer box.
    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (!SwingFxProgress(vars.TimeInState, HurtboxStartTime, HammerFxSeconds, out float progress)) return;
        var impactPos = body.Position + new Vector2(vars.Facing * ForwardOffset, DownOffset + OuterSide * 1.15f);
        t.Sprite(HammerEffect, null, progress, impactPos, 0f, Color.White, mirror: vars.Facing < 0);
    }

    private static void PublishBox(EnvironmentContext ctx, int hitId, Vector2 center, float side, float height, 
                                   float tileDamage, float bodyDamage,
                                   Vector2 strikeDir, Vector2 strikeVelocity, float strikeMass,
                                   float minLaunch, Color color, float tileImpact, float stunSeconds = 0f,
                                   bool sweetSpot = false)
    {
        float hw = side * 0.5f;
        float hh = height;
        var region = new BoundingBox(center.X - hw, center.Y, center.X + hw, center.Y + hh);
        ctx.Hitboxes.Publish(new Hitbox(
            region, hitId, tileDamage,
            strikeDir * KnockbackMagnitude,
            ctx.Faction, ctx.SelfId, color,
            bodyDamage: bodyDamage,
            recoilScale: RecoilScale,
            mode: KnockbackMode.Collision,
            strikeDir: strikeDir,
            strikeVelocity: strikeVelocity,
            strikeMass: strikeMass,
            restitution: Restitution,
            minLaunch: minLaunch,
            maxRecoilSpeed: MaxRecoilSpeed,
            origin: ctx.Body.Position,
            clank: ClankKind.Blunt,
            stunSeconds: stunSeconds,
            hitstunSecondsOverride: HitstunSeconds,
            launchDecay: LaunchDecay,
            launchImpactMass: LaunchMass,
            tileImpact: tileImpact,
            sweetSpot: sweetSpot));
    }
}

// ---------- Pulse — long-hold + circular drag → expanding ring -------------------

// Wide-area attack: N segment hitboxes arranged at a common radius around a captured
// origin point, the radius lerping from StartRadius → EndRadius across the active
// window. All segments share one HitId so an entity in the ring's path takes a
// single hit; tile damage is per-segment-per-frame (CombatSystem doesn't dedupe
// tiles), so a tile under any segment for a couple of frames breaks reliably.
public class PulseAction : ActionState
{
    private const float Duration             = FrameData.PulseAction.Total;
    // Retime (2026-09-01): startup 9f → 12f (usmash-tier wind-up) and the ring sweep
    // tightened 24f → 18f — an AoE wave earns a wider window than a strike, but the
    // old 0.4s smear had no moment of contact in it at all.
    public const float HitboxStartTime       = FrameData.PulseAction.Startup;
    public const float HitboxActiveDuration  = FrameData.PulseAction.Active;
    private const int   Segments             = 12;
    public const float StartRadius           = PlayerCharacter.Radius * 1.2f;
    public const float EndRadius             = PlayerCharacter.Radius * 5.0f;
    // Segment AABB half-size. Larger → fewer gaps between segments at full radius,
    // but more tile overlap per frame. ~70% of body radius is a clean balance.
    private const float SegmentHalfSize      = PlayerCharacter.Radius * 0.7f;
    // Impulse mode, so this is the raw impulse: 300 / Mass 2.5 = 120 px/s of shove,
    // and it stays just over the 280 stun threshold, so the pulse still stuns.
    private const float KnockbackMagnitude   = 300f;
    // Damage per frame matches SlashLikeAction.SlashDamagePerFrame so a sand tile
    // crumbles in one ring-pass and dirt cracks meaningfully — same feel as a slash.
    private const float DamagePerFrame       = TileDamage.TileMaxHP / 2f;
    private const float BodyDamage           = 0.4f;   // mid tier (todo F); tile dig stays at DamagePerFrame
    private const float HitstunSeconds       = 0.90f;  // safe on hit (todo H): the ring's long tail


    public override int ActivePriority  => 30;
    public override int PassivePriority => 30;

    public override float AnimationProgress(in ActionVars vars) => vars.TimeInState / Duration;

    public static Color PulseColorFor(bool grounded) => grounded ? Color.Gold : Color.Cyan;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
        => ctx.Intents.Peek(IntentType.Circle, ctx.CurrentFrame, out _)
        && EntryOk(ctx);

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.TimeInState < Duration;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState  = 0f;
        vars.FrameInState = 0;
        vars.IsGrounded  = ctx.GroundedForActions;
        vars.HitId       = ctx.HitIds.Next();
        ctx.Intents.Consume(IntentType.Circle, ctx.CurrentFrame);
    }

    // Long recovery — pulse is the biggest single attack, can't roll directly
    // into anything else.
    private const float RecoverySeconds    = FrameData.PulseAction.EndLag;
    private const float WindupEvictSeconds = FrameData.PulseAction.Evict;

    // Same envelope shape as StabAction: near-free cancel before the ring starts,
    // the full recovery price from the expansion on.
    public override int CommitProfile(EnvironmentContext ctx, in ActionVars vars)
        => vars.TimeInState < HitboxStartTime
            ? SimFrames.FromSeconds(WindupEvictSeconds, ctx.Dt)
            : SimFrames.FromSeconds(RecoverySeconds,    ctx.Dt);

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ab.Condition.StampRecovery(CommitProfile(ctx, in vars), ctx.CurrentFrame);
    }

    // Heavy stance throughout the pulse — applies on ground AND in air, unlike
    // Stab which leaves air movement mostly alone. Pairs with the gravity scale
    // to give a hovering "cast" feel mid-air.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        m.MaxWalkSpeed   *= 0.25f;
        m.WalkAccel      *= 0.5f;
        m.MaxAirSpeed    *= 0.25f;
        m.AirAccel       *= 0.5f;
        m.AirDrag        *= 1.5f;
        m.GravityScale   *= 0.3f;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;

        if (!FrameData.IsInWindow(vars.FrameInState, HitboxStartTime, HitboxActiveDuration, ctx.Dt) ||
            ctx.Hitboxes == null) return;

        // Radius lerps from start → end across the active window.
        float u = (vars.TimeInState - HitboxStartTime) / HitboxActiveDuration;
        if (u < 0f) u = 0f; else if (u > 1f) u = 1f;
        float r = MathHelper.Lerp(StartRadius, EndRadius, u);

        // Anchor to the player's CURRENT position each frame — the ring drifts
        // with the caster rather than hanging at the cast point. Each segment's
        // knockback also picks up the body's velocity so a moving caster imparts
        // their momentum to anything the ring sweeps.
        var anchor  = ctx.Body.Position;
        var bodyVel = ctx.Body.Velocity;

        var color = PulseColorFor(vars.IsGrounded);
        for (int i = 0; i < Segments; i++)
        {
            float angle = i * MathHelper.TwoPi / Segments;
            var dir    = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var center = anchor + dir * r;
            var region = new BoundingBox(
                center.X - SegmentHalfSize, center.Y - SegmentHalfSize,
                center.X + SegmentHalfSize, center.Y + SegmentHalfSize);
            ctx.Hitboxes.Publish(new Hitbox(
                region, vars.HitId, DamagePerFrame,
                dir * KnockbackMagnitude + bodyVel,
                ctx.Faction, ctx.SelfId, color,
                bodyDamage: BodyDamage,
                hitstunSecondsOverride: HitstunSeconds,
                hitstopSecondsOverride: CombatState.HeavyHitstopSeconds,
                origin: anchor));
        }
    }

    public const string WaveEffect = "pulse_wave";
    // 1f lead-in + 18f active expansion + 3f shattering dissipation (22f = 366 ms, matches cs_pulse_wave / fx_pulse_wave).
    public const float WaveFxSeconds = HitboxActiveDuration + 4f / 60f;
    public override string SwingEffect => WaveEffect;

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (!SwingFxProgress(vars.TimeInState, HitboxStartTime, WaveFxSeconds, out float progress)) return;
        int mark = t.Sprite(WaveEffect, null, progress, body.Position, 0f, Color.White);
        // Fallback when art is absent: clean concentric ring matching the active hitbox radius.
        if (vars.TimeInState >= HitboxStartTime && vars.TimeInState <= HitboxStartTime + HitboxActiveDuration)
        {
            float u = MathHelper.Clamp((vars.TimeInState - HitboxStartTime) / HitboxActiveDuration, 0f, 1f);
            float r = MathHelper.Lerp(StartRadius, EndRadius, u);
            t.Ring(body.Position, r, PulseColorFor(vars.IsGrounded), segments: 24, thickness: 2f);
        }
        t.EndFallback(mark);
    }
}

// ---------- Force Burst — RMB while holding a Ready wind-up ---------------------

// The "shove" out of a wind-up: hold LMB (→ ReadyAction) and click RMB to detonate a
// burst in front of the body. Design intent is displacement, not damage —
// it clears terrain and throws whatever it touches, but takes very little HP off
// it, so it reads as a movement/space-making tool rather than a kill move.
//
// Two hitboxes per segment, sharing one HitId (same trick as StabAction):
//   • TilesOnly    — full TileMaxHP per frame, so dirt breaks on a single shell pass.
//   • EntitiesOnly — tiny HP contribution, big Impulse knockback.
// One box can't do both: Hitbox.Damage feeds the tile HP pool and the body damage
// pool alike, so "breaks blocks but tickles players" needs the split.
//
// Priority 30/30 matches the other attacks. Passive 30 clears the wind-up's Active 10
// (RecoveryAction's charge role), which is what lets it preempt the wind-up; the
// precondition below is what keeps it from stealing RMB from the build/eruption
// gesture (Passive 10) outside a wind-up.
public class BurstAction : ActionState
{
    private const float Duration             = FrameData.BurstAction.Total;
    // Fast detonation, but readable (retime 2026-09-01): 4f → 6f of arming, and the
    // shell's sweep cut 13f → 8f so the shove is a bang, not a wash.
    public const float HitboxStartTime       = FrameData.BurstAction.Startup;
    public const float HitboxActiveDuration  = FrameData.BurstAction.Active;
    // Point-blank stage: one box hugging the front of the body for the first frames
    // of the active window, THEN the fan goes out. The fan starts 1.5R past the
    // anchor, so without this a body already touching you sat inside the shell's
    // hole and never got hit. It shares the fan's HitId, so a body is hit once either way.
    public const float NearDuration          = 2f / 60f;
    public const float FanStartTime          = HitboxStartTime + NearDuration;
    // A fan of segments toward the cursor (FanHalfAngle either side of AttackDir),
    // not a full ring: the shell breaks terrain where you aim, not all around you.
    private const int  Segments              = 5;
    public const float FanHalfAngle          = 0.07f * MathHelper.TwoPi;   // ≈25°
    public const float StartDist             = PlayerCharacter.Radius * 1.15f;
    public const float EndDist               = PlayerCharacter.Radius * 2.5f;
    public const float SegmentHalfSize       = PlayerCharacter.Radius * 1.0f;
    // Hard shove — kept above GroundSlash3, since knockback is the whole point of
    // the move. Came down 700 → 430 with the rest of the kit, holding that ratio.
    private const float KnockbackMagnitude   = 930f;
    // Full tile HP per frame ⇒ dirt (1.0) breaks on one shell contact, stone (2.0)
    // needs the two frames the shell dwells over a cell.
    private const float TileDamagePerFrame   = TileDamage.TileMaxHP;
    // Body damage, lerped by charge (2026-12-15, designer: "increase the strength of
    // burst, especially charged burst, until it's about 50% the strength of a kick").
    // AirWhipKick's ordinary hit is 0.6 HP / 0.80 s hitstun, so a full-charge burst lands
    // half of both (0.3 HP / 0.40 s) and a tap a little under (0.2 HP / 0.25 s). Was a flat
    // 0.15 HP / 0.20 s at any charge - the shove landed, but the victim had control back
    // before it carried them anywhere. Bodies are HitId-deduped, so this lands once.
    private const float EntityDamage         = 0.20f;   // tap; was 0.15 at any charge
    private const float MaxChargeEntityDamage = 0.30f;  // full charge
    // Declared rather than derived: the impulse is huge but the hit is meant to
    // displace, not to lock the victim down for a follow-up.
    private const float HitstunSeconds       = 0.25f;   // tap; was 0.20 at any charge
    private const float MaxChargeHitstunSeconds = 0.40f; // full charge

    // Charge scaling (RecoveryAction's wind-up curve → vars.StabCharge → vars.ChargeBoost,
    // the same handoff StabAction reads). A burst fired straight out of the press is 1×;
    // a sweet-spot charge throws harder and reaches further, an overheld one settles at
    // SettleFraction of that. Knockback, reach, and (since 2026-12-15) body damage and
    // hitstun - see EntityDamage. The shell already breaks dirt in one pass.
    private const float MaxChargeKnockback   = 1.8f;
    public const float MaxChargeReach        = 1.6f;

    // Pogo: an AIR burst aimed into DownAirSlash's bottom sextant bounces you off
    // whatever body it connects with, exactly as the down-air does — same aim wedge,
    // same recoil scale, but the band scaled down by PogoScale (DownAirSlash.ApplyEntityPogo).
    // Entities only: the down-air's tile bounce is a trimmed additive nudge off rock
    // that survived the chop, and the burst's shell breaks nearly everything it
    // touches, so there's no surviving surface for it to kick off in practice.
    private static bool IsPogo(in ActionVars vars)
        => !vars.IsGrounded && vars.AttackDir.Y >= DownAirSlash.AimCosThreshold;
    // The burst's pogo is a fraction of the down-air's (2026-11-08: the full 200–280 px/s
    // band was far too much lift off a move that already launches its victim). 0.25 ⇒
    // 50–70 px/s — enough to arrest the fall, not a jump.
    private const float PogoScale = 0.25f;

    public override int ActivePriority  => 30;
    public override int PassivePriority => 30;

    public override float AnimationProgress(in ActionVars vars) => vars.TimeInState / Duration;

    public static Color BurstColorFor(bool grounded) => grounded ? Color.Orange : Color.MediumTurquoise;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        // Must be mid-wind-up: the live Recovery with its charge latched. Keyed on the
        // wind-up's own Charging flag rather than on the PressEdge intent — Peek's
        // 20-frame lookback used to make any charge held past ~⅓ s unburstable while
        // the stance itself was still up. The wind-up has to have picked up the press
        // first, so LMB-then-RMB in the same frame charges first and bursts a couple
        // frames later.
        var cur = ctx.CurrentAction ?? ctx.PreviousAction(0);
        if (cur is not RecoveryAction || !ctx.CurrentActionVars.Charging) return false;
        if (ctx.RecoveryIndex() != 0) return false;
        if (!ctx.Input.LeftClick) return false;
        // RMB press-edge only, so a held right button (drag-build) doesn't re-fire.
        if (!ctx.Input.RightClick) return false;
        if (ctx.Controller == null || ctx.Controller.GetPrevious(1).RightClick) return false;
        if (ctx.Combat?.BlocksAttack == true) return false;
        return true;
    }

    private static Vector2 ComputeBurstDir(EnvironmentContext ctx, PlayerAbilityState ab)
        => ClampAimToFacing(ctx.Input.MouseWorldPosition - ctx.Body.Position, ab.Facing);

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
        => vars.TimeInState < Duration;

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState  = 0f;
        vars.FrameInState = 0;
        vars.IsGrounded  = ctx.GroundedForActions;
        vars.HitId       = ctx.HitIds.Next();
        vars.AttackDir   = ComputeBurstDir(ctx, ab);
        // Wind-up charge → knockback/reach scale. Recovery.Exit stamped it this same
        // frame (it was preempted just before this Enter); the freshness gate and the
        // consume mirror StabAction.Enter.
        vars.ChargeBoost = RecoveryAction.TakeCharge(ctx, ref vars);
        // Eat the wind-up's press and claim the active hold so releasing LMB during or
        // after the burst can't also spend the gesture on a slash, stab, or pulse.
        ctx.Intents.Consume(IntentType.PressEdge, ctx.CurrentFrame);
        ctx.ClaimActivePress();
    }

    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        ab.Condition.StampRecoveryForSeconds(FrameData.BurstAction.EndLag, ctx.CurrentFrame, ctx.Dt);
    }

    // Planted stance while the shell goes out — the player is bracing against the
    // shove, not steering through it.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        m.MaxWalkSpeed   *= 0.3f;
        m.WalkAccel      *= 0.5f;
        m.MaxAirSpeed    *= 0.3f;
        m.AirDrag        *= 1.5f;
        m.GravityScale   *= 0.4f;
    }

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;
        vars.FrameInState++;

        if (!FrameData.IsInWindow(vars.FrameInState, HitboxStartTime, HitboxActiveDuration, ctx.Dt) ||
            ctx.Hitboxes == null) return;

        float knockback = KnockbackMagnitude * MathHelper.Lerp(1f, MaxChargeKnockback, vars.ChargeBoost);
        if (vars.FrameInState < FrameData.Frames(FanStartTime, ctx.Dt))
        {
            PublishSegment(ctx, in vars, NearCenter(ctx.Body.Position, vars.AttackDir), vars.AttackDir, knockback);
            return;
        }

        float r = BurstDist(vars.TimeInState, vars.ChargeBoost);
        for (int i = 0; i < Segments; i++)
        {
            var center = SegmentCenter(ctx.Body.Position, vars.AttackDir, r, i, out var dir);
            PublishSegment(ctx, in vars, center, dir, knockback);
        }
    }

    // One shell box: a terrain box and a knockback box over the same square.
    private static void PublishSegment(EnvironmentContext ctx, in ActionVars vars,
                                       Vector2 center, Vector2 dir, float knockback)
    {
        var color     = BurstColorFor(vars.IsGrounded);
        var tileColor = Color.Lerp(color, Color.Gray, 0.4f);
        var region = new BoundingBox(
            center.X - SegmentHalfSize, center.Y - SegmentHalfSize,
            center.X + SegmentHalfSize, center.Y + SegmentHalfSize);
        // Terrain channel — breaks blocks, imparts nothing.
        ctx.Hitboxes.Publish(new Hitbox(
            region, vars.HitId, TileDamagePerFrame,
            Vector2.Zero,
            ctx.Faction, ctx.SelfId, tileColor,
            HitTargets.TilesOnly,
            origin: ctx.Body.Position));

        // Knockback channel — radial shove plus the caster's momentum. Impulse
        // mode (not Collision): this is an AoE field, so every target in the
        // shell should get the same push regardless of closing speed.
        ctx.Hitboxes.Publish(new Hitbox(
            region, vars.HitId, MathHelper.Lerp(EntityDamage, MaxChargeEntityDamage, vars.ChargeBoost),
            dir * knockback + ctx.Body.Velocity,
            ctx.Faction, ctx.SelfId, color,
            HitTargets.EntitiesOnly,
            recoilScale: IsPogo(in vars) ? DownAirSlash.PogoRecoilScale : 0f,
            hitstunSecondsOverride: MathHelper.Lerp(HitstunSeconds, MaxChargeHitstunSeconds, vars.ChargeBoost),
            hitstopSecondsOverride: CombatState.HeavyHitstopSeconds,
            origin: ctx.Body.Position));
    }

    // Same 1-frame inbox read as DownAirSlash: PeekHits is per-victim deduped across
    // all the shell's segments (they share one HitId), so this fires once per body.
    public override void ApplyConnectFeedback(EnvironmentContext ctx, ref ActionVars vars)
    {
        if (ctx.CombatSystem == null || !IsPogo(in vars)) return;
        if (ctx.CombatSystem.PeekHits(vars.HitId) <= 0) return;
        DownAirSlash.ApplyEntityPogo(ctx, ctx.CombatSystem.PeekRecoil(vars.HitId), PogoScale);
    }

    public const string BurstEffect = "burst_wave";
    // 1f lead-in + 2f near detonation + 8f fan expansion + 3f shattering wisps (14f = 233 ms, matches cs_burst_wave / fx_burst_wave).
    public const float BurstFxSeconds = NearDuration + HitboxActiveDuration + 4f / 60f;
    public override string SwingEffect => BurstEffect;

    // Visual scale matching how ChargeBoost expands the outer hitbox edge from NearCenter
    // (uncharged EndDist + SegmentHalfSize = 42 px → full charge EndDist*1.6 + SegmentHalfSize = 60 px).
    public static float VisualReachScale(float charge)
        => MathHelper.Lerp(1f, (EndDist * MaxChargeReach + SegmentHalfSize) / (EndDist + SegmentHalfSize),
                           MathHelper.Clamp(charge, 0f, 1f));

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        if (!SwingFxProgress(vars.TimeInState, HitboxStartTime, BurstFxSeconds, out float progress)) return;
        var aim    = vars.AttackDir.LengthSquared() > 1e-6f ? vars.AttackDir : Vector2.UnitX;
        var origin = NearCenter(body.Position, aim);
        bool  flipX = aim.X < 0f;
        float rot   = flipX ? MathF.Atan2(-aim.Y, -aim.X) : MathF.Atan2(aim.Y, aim.X);
        float scale = VisualReachScale(vars.ChargeBoost);
        int mark = t.Sprite(BurstEffect, null, progress, origin, rot, Color.White, mirror: flipX, scale: scale);
        // Fallback when art is absent: near ring or expanding fan arc matching the live hitbox envelope.
        if (vars.TimeInState >= HitboxStartTime && vars.TimeInState < HitboxStartTime + HitboxActiveDuration)
        {
            var color = BurstColorFor(vars.IsGrounded);
            if (vars.TimeInState < FanStartTime)
            {
                t.Ring(origin, SegmentHalfSize, color, segments: 12, thickness: 2f);
            }
            else
            {
                float r = BurstDist(vars.TimeInState, vars.ChargeBoost);
                t.Arc(origin, r, MathF.Atan2(aim.Y, aim.X), FanHalfAngle, color, segments: 10, thickness: 2f);
            }
        }
        t.EndFallback(mark);
    }

    // Center of fan segment `i` at shell radius `r` — shared by the hitboxes and the
    // telegraph so the overlay can't drift from what actually hits (it once drew a
    // full ring while the boxes went out as a fan). Anchored to the CURRENT body
    // position, like Pulse — the shell rides with the caster instead of hanging at
    // the detonation point — and pushed one radius out along the aim.
    // The point-blank box: one radius out along the aim, so its 2R square runs from
    // the body's center to just past its front edge.
    public static Vector2 NearCenter(Vector2 bodyPos, Vector2 aim)
        => bodyPos + PlayerCharacter.Radius * aim;

    private static Vector2 SegmentCenter(Vector2 bodyPos, Vector2 aim, float r, int i, out Vector2 dir)
    {
        float angle = MathF.Atan2(aim.Y, aim.X) + (2f * i / (Segments - 1) - 1f) * FanHalfAngle;
        dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        return bodyPos + PlayerCharacter.Radius * aim + dir * r;
    }

    // Shell radius at state-time `t`. Eased out (1-(1-u)²) so the burst leaves the
    // body fast and decelerates at the rim — reads as a detonation rather than the
    // linear ring sweep Pulse uses. `charge` (vars.ChargeBoost, 0..1) pushes the rim out.
    public static float BurstDist(float t, float charge)
    {
        float fanDur = MathF.Max(HitboxActiveDuration - NearDuration, Simulation.FixedDt);
        float u = MathHelper.Clamp((t - FanStartTime) / fanDur, 0f, 1f);
        float eased = 1f - (1f - u) * (1f - u);
        return MathHelper.Lerp(StartDist, EndDist * MathHelper.Lerp(1f, MaxChargeReach, charge), eased);
    }
}
