using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Concurrent second FSM, owned by PlayerCharacter alongside the MovementState FSM.
// Same shape (preconditions, conditions, Enter/Exit/Update, priority-based selection),
// separate registry, separate history.
//
// Coupling rule: actions may read movement (ctx.Body, ctx.TryGet*, ctx.PreviousState)
// but movement code MUST NOT read action state. Enforced by convention.
public abstract class ActionState
{
    public abstract int ActivePriority  { get; }
    public abstract int PassivePriority { get; }

    // Sentinel for CommitProfile: the action refuses voluntary eviction outright.
    // Escape hatch only — nothing returns it today; commitment is normally
    // expressed as a PRICE (a long quote), not a refusal, so user intent stays
    // expressible at any time. Priorities are the guard rail instead: eviction
    // bids with the future candidate's PassivePriority (see RecoveryAction), so
    // a request that couldn't preempt this action directly can't evict it either.
    public const int Blocked = -1;

    // Commitment envelope: the frames of mandatory recovery this action would hand
    // RecoveryAction if evicted at this instant. RecoveryAction's lookahead calls
    // this on the LIVE action to decide whether an early exit pays; an action whose
    // Exit stamps its own recovery should stamp from the same number so eviction
    // pays exactly what was quoted. Default 0: freely evictable (the Exit stamp,
    // if any, is still the actual price).
    public virtual int CommitProfile(EnvironmentContext ctx, in ActionVars vars) => 0;

    // Involuntary-eviction price knob — CommitProfile's twin (HIT_AIRLOCK_PLAN §4).
    // Strength threshold below which an incoming hit does NOT interrupt this
    // action: armored hits still cost their full HP and recoil the attacker, but
    // arrive at heavily scaled knockback and never register hitstun/stun — so no
    // flinch eviction and no disadvantage window. Compared against
    // the victim's dv, px/s (the same units as CombatState's stun threshold;
    // reference points vs a player: Slash1 ~100 floor, Slash3 ~225, Stab ~490).
    // Default 0 = no armor: any hit flinches.
    public virtual float ArmorProfile(in ActionVars vars) => 0f;

    // Hub states (Null, the build holds) that entrants may fire out of directly,
    // as if from neutral: ctx.RecoveryIndex() reads through them to the recovery
    // countdown. Every other action is opaque — entering over a live action needs
    // an explicit chord in the entrant's precondition (GuardRetaliate←GuardCharged,
    // Burst←Recovery-charge, GrabbedSlash←grabbed) or the eviction lookahead.
    public virtual bool NeutralForEntry => false;

    // The grab lock-out (CombatState.BlocksAttack, raised while a grab holds this
    // player). ONE central gate: the action-selection loop (PlayerCharacter) and
    // RecoveryAction's eviction lookahead drop every candidate that doesn't opt in
    // here, so a grabbed player can't start a stab, pulse, guard, build/paint/peel,
    // or anything else — only the struggle (GrabbedSlash) and the neutral/airlock
    // states it cycles through. Per-action BlocksAttack checks used to be the gate,
    // and the actions that forgot one (Pulse, BlockPaint/Place, BlockGrab) were
    // usable mid-grab. Gates ENTRY only — an action already live when the grab
    // latches runs out on its own CheckConditions.
    public virtual bool AllowedWhileGrabbed => false;

    // Standard entry gate for the strict transition graph: fire only from neutral
    // or recovery, and only once the countdown has reached maxEntryIndex frames.
    // 0 (the default) = fully recovered. The countdown includes hit-imposed
    // disadvantage (hitstun/stun — see EnvironmentContext.RecoveryIndex), so a
    // finite window like guard's 0.2s doubles as its stun-escape window.
    //
    // The UNBOUNDED window (int.MaxValue) is the combo-chaining privilege: it
    // spans only the player's own recovery stamp, never hit disadvantage or a parry —
    // being interrupted drops your combo. `ignoreHitDisadvantage` is the
    // struggle channel's exemption (GrabbedSlash).
    protected static bool EntryOk(EnvironmentContext ctx, int maxEntryIndex = 0,
                                  bool ignoreHitDisadvantage = false)
    {
        if (ctx.RecoveryIndex(includeHitDisadvantage: !ignoreHitDisadvantage) is not int i)
            return false;
        if (maxEntryIndex == int.MaxValue && !ignoreHitDisadvantage
            && (ctx.HitDisadvantageFrames() > 0
                || ctx.CurrentFrame < (ctx.Condition?.ParriedExpireFrame ?? 0))) return false;
        return i <= maxEntryIndex;
    }

    // Hemisphere-clamp an aim vector to `facing` (zeroing X when aimed behind the
    // character) and normalize, falling back to (facing, 0) on degenerate inputs.
    public static Vector2 ClampAimToFacing(Vector2 raw, int facing)
    {
        if (facing == 0) facing = 1;
        if (raw.X * facing < 0f) raw.X = 0f;
        if (raw.LengthSquared() < 1e-4f) return new Vector2(facing, 0f);
        return Vector2.Normalize(raw);
    }

    // CheckPreConditions (candidate selection) reads only ctx + abilities, never the
    // current activation's vars — so it keeps the lean signature. The lifecycle methods
    // below run on the active/transitioning action and carry ActionVars, the plain-data
    // per-activation state (see ActionVars). Read-only hooks take it by `in`.
    public abstract bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState abilities);
    public abstract bool CheckConditions  (EnvironmentContext ctx, PlayerAbilityState abilities, ref ActionVars vars);

    public virtual void Enter(EnvironmentContext ctx, PlayerAbilityState abilities, ref ActionVars vars) {}
    public virtual void Exit (EnvironmentContext ctx, PlayerAbilityState abilities, ref ActionVars vars) {}

    public abstract void Update(EnvironmentContext ctx, PlayerAbilityState abilities, ref ActionVars vars);

    // Declare this frame's world-space overlay shapes (shield arcs, rings, cell
    // flashes) into the frame's TelegraphList. Render-only: Game1 calls it once per
    // rendered frame, Drawing/TelegraphRenderer draws the list. Never touches a
    // SpriteBatch — see Presentation/TelegraphList.cs.
    public virtual void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars) {}

    // The effect-catalog sheet (Assets/AnimationEffects/vfx.json) this action draws for its
    // swing through Telegraph, or null. Render-only: the glow pass reads it to stand down
    // for an action whose sheet loaded, so the two never draw the same swing twice.
    public virtual string SwingEffect => null;

    // True while this action owns the facing: PlayerCharacter restores vars.Facing every frame,
    // so held horizontal input cannot turn the character mid-move (guard's backward walk, the
    // back-swipe's turn-round).
    public virtual bool LocksFacing => false;
    // The same, for an action that owns the facing only in one of its phases (a grab once it
    // holds someone). vars.Facing must be the facing to keep whenever this is true.
    public virtual bool LocksFacingNow(in ActionVars vars) => LocksFacing;

    // A swing sheet's frame is picked from the action's own clock, so it rides the body,
    // holds on its current frame through hitstop (the action's Update is frozen) and is
    // identical on every peer. It opens one frame ahead of the hitbox - the sheet's first
    // frame is the thin lead-in, its second (the full shape) lands as the hitbox opens.
    protected const float SwingFxLeadSeconds = 1f / 60f;
    protected static bool SwingFxProgress(float timeInState, float hitboxStart, float seconds, out float progress)
    {
        progress = (timeInState - (hitboxStart - SwingFxLeadSeconds)) / seconds;
        return progress >= 0f && progress < 1f;
    }

    // Debug-only twin of Telegraph: the exact query geometry this action tests that is NOT
    // a published Hitbox (a grab's latch box, a reach radius), so the hitbox overlay can show
    // it. Same contract — declare shapes, never draw — but Game1 only calls it, and only
    // draws the list, when GameConfig.DebugDrawHitboxes is on. Default: nothing.
    public virtual void DebugQueryShapes(TelegraphList t, PhysicsBody body, in ActionVars vars) {}

    // Declare multiplicative scalars on movement knobs (walk speed, friction, …).
    // Called by PlayerCharacter once per frame between action selection and
    // Movement.Update — the values go into ctx.Modifiers, movement reads them
    // at its config sites. Default no-op = identity, no effect on physics.
    public virtual void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars) { }

    // Augment the player body's physics directly: add to AppliedForce for a
    // sustained push, or write Velocity for an impulse / "ensure-at-least" assist.
    // Called by PlayerCharacter AFTER Movement.Update has written its force for
    // the frame and BEFORE Action.Update — so action-driven forces stack on top
    // of, not in competition with, the movement-driven force. Default no-op.
    public virtual void ApplyActionForces(EnvironmentContext ctx, in ActionVars vars) { }

    // Consume the 1-frame CombatSystem connect inboxes (recoil, pogo, hit-confirm).
    // Called every frame even while hitstopFrozen so a simultaneous trade/armor freeze
    // never drops last frame's connect recoil before CombatSystem clears its inboxes.
    public virtual void ApplyConnectFeedback(EnvironmentContext ctx, ref ActionVars vars) { }

    // Route attacker-side velocity feedback (recoil/pogo) into HeldVelocity while the
    // body is parked in hitstop, or directly onto Body.Velocity otherwise.
    protected static void ApplyVelocityFeedback(EnvironmentContext ctx, Vector2 delta)
    {
        if (delta == Vector2.Zero) return;
        var c = ctx.Combat;
        if (c != null && c.HoldingBody) c.HeldVelocity += delta;
        else ctx.Body.Velocity += delta;
    }

    protected static Vector2 LiveVelocity(EnvironmentContext ctx)
    {
        var c = ctx.Combat;
        return (c != null && c.HoldingBody) ? c.HeldVelocity : ctx.Body.Velocity;
    }

    protected static void SetLiveVelocity(EnvironmentContext ctx, Vector2 v)
    {
        var c = ctx.Combat;
        if (c != null && c.HoldingBody) c.HeldVelocity = v;
        else ctx.Body.Velocity = v;
    }

    // How far through this activation we are, normalized [0,1], for the animation layer ONLY
    // (render-only — never read by the sim). The overlay clip is remapped onto it, so the
    // authored pose sweeps once over the action regardless of how long the action actually
    // runs or how long the clip's own timeline is. This is the action-side mirror of
    // MovementState.AnimationProgress.
    //
    // **Return negative to decline.** The animator then plays the clip at its own authored
    // seconds — which is the right answer for a HELD, open-ended action (Guard runs as long as
    // the button is down; its clip loops). Everything with a definite lifetime should report,
    // and a fixed-length action is simply `vars.TimeInState / Duration`. Reporting is what keeps
    // the overlay honest when the action's real length is variable (Grab's early throw) or
    // differs from the clip's (Beam outlives its 0.6s clip).
    public virtual float AnimationProgress(in ActionVars vars) => -1f;

    // The PHASE clip this activation should draw, for actions whose phases are separate clips
    // rather than one timeline (Grab: start → hold). Render-only, same contract as
    // AnimationProgress. Null (default) = the clip whose Type is the class name; "Hold" = the
    // clip typed "<ClassName>.Hold", falling back to the base clip when none is authored.
    // AnimationProgress still drives τ — return negative there to play a looping phase clip on
    // its own clock. What plays AFTER the action exits (its recovery countdown) is the bound
    // clip's own business: AnimationDocument.SettleClip.
    public virtual string AnimationVariant(in ActionVars vars) => null;

    // The world AIM direction of an input-parametrized action (a stab's StabDir), exposed to the
    // animation layer so it can re-aim the authored (horizontal) overlay pose along the actual
    // input direction. Render-only, same contract as AnimationProgress — derived from ActionVars,
    // never read by the sim. Default none. The animator owns WHICH bones re-aim (see CharacterAnimator).
    public virtual bool TryAnimationAim(in ActionVars vars, out Vector2 dir) { dir = default; return false; }
}

// Always-on fallback. Mirrors FallingState's role in the movement FSM.
public class NullAction : ActionState
{
    public override int ActivePriority  => 0;
    public override int PassivePriority => 0;
    public override bool NeutralForEntry => true;
    public override bool AllowedWhileGrabbed => true;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab) => true;
    public override bool CheckConditions  (EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars) => true;
    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars) {}
}

// Post-attack countdown AND pre-attack wind-up — the single airlock state between
// actions. The countdown ("recovery index", ctx.RecoveryIndex()) is the frames
// remaining on Condition.RecoveryActive; index 0 is the READY posture (the old
// ReadyAction, now merged): at zero the state persists only while a pressed-and-
// held LMB is charging, so buffered gestures resolve out of one place.
//
// Three ways in (CheckPreConditions):
//   1. An attack's Exit stamped recovery frames — the normal handoff.
//   2. LMB press-hold from a neutral state — the wind-up role, at index 0. The
//      press FRAME itself is left to press-edge chords (Grab, BlockGrab,
//      all of which outrank or consume the press); the wind-up picks up what
//      they declined one frame later.
//   3. Eviction lookahead: re-running the candidate preconditions under the
//      hypothetical future ("recovery entered now at the live action's
//      CommitProfile index, intents aged accordingly") finds some request that
//      will still be alive when the countdown reaches an index it can fire from.
//      Recovery then bids with THAT CANDIDATE'S PassivePriority — it inherits the
//      priority of the move it is chaining into, so eviction wins exactly when
//      the request could have preempted the live action directly. Guard (P40)
//      evicts a stab (A30); a mashed slash (P30) does not.
//   4. FLINCH — involuntary eviction (HIT_AIRLOCK_PLAN): a hit that registered
//      hitstun on the previous frame evicts any live action at InterruptBid,
//      above every Active. Flinch is universal; exceptions are ArmorProfile's
//      job (armored hits never register, so they never trip this). While
//      hitstun/stun frames remain, Recovery also holds the slot from neutral
//      (case 1) — the victim visibly sits in the airlock through disadvantage.
//
// Active is LOW (10): recovery is a waiting room, and the index gates in each
// entrant's precondition — not this state's priority — decide who may leave it
// and when.
public class RecoveryAction : ActionState
{
    // ── Charge curve (BuildMeters-style ramp → sweet spot → settle) ──────────
    // The wind-up hold is a timing minigame, not a monotonic bank: charge ramps
    // linearly to full over ChargeRampSeconds, holds full through a short sweet
    // spot, then SETTLES at SettleFraction for as long as the button stays down.
    // Releasing inside the sweet spot is the reward for precise timing; over-
    // holding is punished with the flat settle, never a bleed to zero (unlike
    // BuildMeters' EruptDecay — a held stab charge is a stance, not a resource).
    // The fraction is stamped into vars.StabCharge on exit; StabAction maps it
    // to a damage multiplier.
    public const float ChargeRampSeconds = 1.0f;   // linear 0 → 1 (the old MaxChargeHold)
    public const float SweetSpotSeconds  = 0.1f;   // full-charge window after the ramp
    public const float SettleFraction    = 0.6f;   // flat value for an overheld charge
    public const float ChargeFallSpeed   = 120f;   // px/s terminal fall while charging in the air

    // What the charge buys every hold-and-swipe strike (Stab, AirWhipKick, AirHammer):
    // DAMAGE only, on both the body and the tile number — tap ≈ 1×, sweet spot 2×,
    // overheld settle 1.6×. Geometry and launch stay each move's own calibration.
    // Body damage is additionally capped: charge × the move's other multiplier (the
    // stab's dive boost, the kick/hammer sweet spot) never exceeds MaxBodyDamageBoost,
    // so stacking both rewards tops out at 2.5× base rather than 4× (todo F).
    public const float MaxChargeDamageBoost = 2.0f;
    public const float MaxBodyDamageBoost   = 2.5f;

    // PERFECT release — the button comes up inside the sweet spot (the white flash).
    // A step on top of the charge curve, not part of it: the launch jumps ×2.5 and body
    // damage takes ×1.3 AFTER the MaxBodyDamageBoost cap, so the flash is worth far more
    // than the last frame of the ramp beside it. On terrain the strike also lands as an
    // IMPACT (Hitbox.TileImpact): one crater of PerfectTileImpact HP where it first meets
    // rock, reaching past the weapon's tip — ≈34 dirt cells / 15 stone, 4 / 3 deep into a
    // flat face. The direct tile number keeps only its ordinary charge scaling.
    public const float PerfectTileImpact    = 48f;
    public const float PerfectKnockbackMult = 2.5f;
    public const float PerfectBodyMult      = 1.3f;

    public static float PerfectImpact(in ActionVars vars)    => vars.PerfectCharge ? PerfectTileImpact    : 0f;
    public static float PerfectKnockback(in ActionVars vars) => vars.PerfectCharge ? PerfectKnockbackMult : 1f;
    public static float PerfectBody(in ActionVars vars)      => vars.PerfectCharge ? PerfectBodyMult      : 1f;

    // Consume the charge stamp and return it as a damage multiplier (1 = uncharged).
    // Also latches vars.PerfectCharge: ChargeFraction reaches exactly 1 only inside
    // the sweet spot (the ramp is < 1, the settle is SettleFraction).
    public static float TakeChargeDamageBoost(EnvironmentContext ctx, ref ActionVars vars)
    {
        float charge = TakeCharge(ctx, ref vars);
        vars.PerfectCharge = charge >= 1f;
        return MathHelper.Lerp(1f, MaxChargeDamageBoost, charge);
    }

    // Consume the charge stamp and return the fraction [0,1]. Honored only when the
    // stamp is at most a frame old — the direct release path stamps and fires in the
    // SAME frame (Recovery exits → Null bridges → the strike enters), so anything
    // older is a leftover from a hold that resolved into a different move, reached
    // here on a buffered intent. Zeroed either way so it can't feed a second strike.
    public static float TakeCharge(EnvironmentContext ctx, ref ActionVars vars)
    {
        bool fresh = vars.StabCharge > 0f && ctx.CurrentFrame - vars.StabChargeFrame <= 1;
        float charge = fresh ? vars.StabCharge : 0f;
        vars.StabCharge = 0f;
        return charge;
    }

    private const int   PassiveBase   = 45;     // countdown handoff / wind-up entry bid
    // Flinch bid — above every action's Active (Grab is 48), so a registered hit
    // always interrupts. Universality is deliberate: "this move can't be
    // interrupted by light hits" is expressed with ArmorProfile, not priority.
    private const int   InterruptBid  = 60;

    // Set by CheckPreConditions each time it passes, read by the selection loop
    // immediately after. Transient within a Step (recomputed before every read),
    // so it needs no snapshot for rollback.
    private int _bid = PassiveBase;

    public override int ActivePriority  => 10;
    public override int PassivePriority => _bid;
    // The airlock the struggle's own recovery stamp hands off through (and where
    // flinch lands) — a waiting room, not an attack. What it can CHAIN into is
    // still grab-gated: the lookahead below skips grab-blocked candidates.
    public override bool AllowedWhileGrabbed => true;

    public override bool CheckPreConditions(EnvironmentContext ctx, PlayerAbilityState ab)
    {
        _bid = PassiveBase;

        // The LIVE incumbent (falls back to PreviousAction for hand-built test
        // contexts that don't wire ctx.CurrentAction).
        var cur = ctx.CurrentAction ?? ctx.PreviousAction(0);
        bool neutral = cur == null || cur is RecoveryAction || cur.NeutralForEntry;
        if (neutral)
        {
            // (1) Post-attack handoff: an Exit stamped recovery frames. Gated on
            // a NEUTRAL incumbent: a state that legitimately fired mid-countdown
            // (guard's MaxEntry window) owns its activation — the still-ticking
            // stamp must not drag it back into the airlock (that was a 1-frame
            // guard↔recovery oscillation). Reaching over a live action is
            // exclusively the eviction lookahead's business, below. Hit
            // disadvantage (hitstun/stun) holds the slot the same way — a hit
            // taken while neutral parks the victim here for its window.
            if (ab.Condition.RecoveryActive || ctx.HitDisadvantageFrames() > 0) return true;

            // (2) Wind-up role. PressEdge age ≥ 1: the press frame belongs to the
            // press-edge chords; Shift+LMB belongs to Grab/BlockGrab.
            return !ctx.Input.Shift && ctx.Input.LeftClick
                && ctx.Intents.Peek(IntentType.PressEdge, ctx.CurrentFrame, out var pe)
                && ctx.CurrentFrame - pe.IssuedFrame >= 1;
        }

        // (4) FLINCH — involuntary eviction. CombatSystem applies hits after all
        // updates, so a connect on frame N registers with LastHitFrame == N and
        // is seen here on N+1 (crush self-registration happens earlier in the
        // same Update, hence <= 1). Armored, parried, invulnerable, and
        // struggle hits never reach OnHitRegistered, so they never trip this.
        // The evicted action's Exit still stamps its CommitProfile; the recovery
        // index max-merges it with the hitstun window, so a jab can't be used
        // as a cheap self-cancel of a long tail.
        if (ctx.Combat != null && ctx.Combat.HitstunActive
            && ctx.CurrentFrame - ctx.Combat.LastHitFrame <= 1)
        {
            _bid = InterruptBid;
            return true;
        }

        // (4b) GRABBED — a grab latching on a live action evicts it the same way
        // (2026-11-05): the hold is an involuntary state like a hit, and a stab that kept
        // swinging from inside a hold could connect with the grabber and break the hold
        // it never resisted. Only the grab-exempt actions (the struggle, the hubs) ride
        // it out. The evicted action still stamps its CommitProfile.
        if (ctx.Combat != null && ctx.Combat.GrabbedActive && !cur.AllowedWhileGrabbed)
        {
            _bid = InterruptBid;
            return true;
        }

        // (3) Eviction lookahead against the live action, bidding with the found
        // candidate's own PassivePriority.
        if (ctx.ActionRegistry == null) return false;
        int commit = cur.CommitProfile(ctx, in ctx.CurrentActionVars);
        if (commit == Blocked) return false;
        int bid = LookaheadBestBid(ctx, ab, cur, commit);
        if (bid <= cur.ActivePriority) return false;
        _bid = bid;
        return true;
    }

    // Hypothetical re-run of the candidate scan: enter recovery now at index
    // `commitFrames`, tick it down, and at each future frame ask every candidate's
    // REAL precondition whether it would fire — with ctx.CurrentFrame shifted (so
    // intent ages grow and expire honestly) and RecoveryIndex() overlaid. The
    // world is frozen (ctx's geometry caches, input levels, combat flags stay at
    // this frame's values); environment-sensitive preconditions are re-checked
    // for real at fire time, and a lookahead that guessed wrong just leaves the
    // player resting in recovery → Null. Peek-only: nothing is consumed here.
    //
    // Returns the highest PassivePriority among candidates that (a) could NOT
    // fire directly this frame — a chord that already passes (EnergyBall over
    // guard, GuardRetaliate) preempts on its own; routing it through recovery
    // would only add a frame — but (b) would fire at some point of the
    // hypothetical countdown, and (c) outrank the incumbent's Active, so the
    // inherited bid can actually win the selection loop. int.MinValue if none.
    private int LookaheadBestBid(EnvironmentContext ctx, PlayerAbilityState ab,
                                 ActionState cur, int commitFrames)
    {
        var registry = ctx.ActionRegistry;
        int frame0 = ctx.CurrentFrame;
        int best = int.MinValue;
        try
        {
            for (int i = 0; i < registry.Count; i++)
            {
                var a = registry[i];
                if (a is RecoveryAction or NullAction) continue;
                if (ctx.Combat?.BlocksAttack == true && !a.AllowedWhileGrabbed) continue;   // grab lock-out
                if (a == cur) continue;   // evicting an action to re-enter itself is a no-op
                if (a.PassivePriority <= cur.ActivePriority) continue;   // bid couldn't win
                if (a.PassivePriority <= best) continue;                 // can't improve

                // (a) Direct-fire pre-check at the real present, no overlay.
                ctx.CurrentFrame = frame0;
                ctx.LookaheadRecoveryIndex = null;
                if (a.CheckPreConditions(ctx, ab)) continue;

                // (b) The countdown walk.
                for (int k = 0; k <= commitFrames; k++)
                {
                    ctx.CurrentFrame = frame0 + k;
                    ctx.LookaheadRecoveryIndex = commitFrames - k;
                    if (a.CheckPreConditions(ctx, ab)) { best = a.PassivePriority; break; }
                }
            }
            return best;
        }
        finally
        {
            ctx.CurrentFrame = frame0;
            ctx.LookaheadRecoveryIndex = null;
        }
    }

    // Charge fraction at hold-time `t` — the curve documented on the constants
    // above. Public so tests and the HUD/animation layer can read the same shape.
    public static float ChargeFraction(float t)
    {
        if (t <= 0f) return 0f;
        if (t < ChargeRampSeconds) return t / ChargeRampSeconds;
        if (t <= ChargeRampSeconds + SweetSpotSeconds) return 1f;
        return SettleFraction;
    }

    // The charge stance is the one thing this state draws: "Charge" on the ground, "ChargeAir"
    // off it (clips typed "RecoveryAction.Charge…"; the animator swaps in "ChargeRun" while
    // the body is moving — it owns velocity, ActionVars doesn't). Null otherwise, so the
    // countdown and neutral still read as "no action". The clips loop on the charge clock.
    public override string AnimationVariant(in ActionVars vars)
        => !vars.Charging ? null : vars.IsGrounded ? "Charge" : "ChargeAir";

    // Inside the full-charge release window? Shared by the render-side hand charge
    // cue (AttackGlowSystem) and motion FX so the glint and the curve can never
    // disagree about where the sweet spot is.
    public static bool InSweetSpot(float t)
        => t >= ChargeRampSeconds && t <= ChargeRampSeconds + SweetSpotSeconds;

    public override bool CheckConditions(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        // A double jump disrupts the wind-up. Drop the charge BEFORE Exit (so it stamps
        // nothing) and spend the press, or the still-held button re-latches a fresh
        // charge off the same PressEdge next frame — a new charge needs a new press.
        if (vars.Charging && ctx.CurrentMovement is DoubleJumpingState)
        {
            vars.Charging = false;
            ctx.Intents.Consume(IntentType.PressEdge, ctx.CurrentFrame);
        }
        if (ab.Condition.RecoveryActive || ctx.HitDisadvantageFrames() > 0) return true;
        // Index 0 — the READY posture: persist while a held LMB charge lives. No
        // time cap — an overheld charge settles at SettleFraction rather than
        // dumping the player out of the stance (the old MaxChargeHold did, which
        // under charge-scaled stabs would have meant "held longer, got weaker").
        return vars.Charging && ctx.Input.LeftClick;
    }

    public override void Enter(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        // AttackDir is deliberately NOT touched — the combo hold-field
        // continuation in Update re-broadcasts the exiting slash's aim.
        vars.TimeInState = 0f;
        vars.Facing      = ab.Facing == 0 ? 1 : ab.Facing;
        vars.IsGrounded  = ctx.GroundedForActions;
        vars.Charging    = ChargeInputLive(ctx);
    }

    // A live (unconsumed) press with the button still down and no Shift — the
    // wind-up. Latched per frame rather than at Enter so a press issued DURING
    // the countdown still charges once the countdown runs out.
    private static bool ChargeInputLive(EnvironmentContext ctx)
        => !ctx.Input.Shift && ctx.Input.LeftClick
        && ctx.Intents.Peek(IntentType.PressEdge, ctx.CurrentFrame, out _);

    public override void Update(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        vars.TimeInState += ctx.Dt;

        // Latch a charge START off a live PressEdge; once latched, the charge
        // persists on the raw button alone. The distinction matters past ~2 s:
        // the PressEdge intent ages out of the IntentBuffer, but a player deep
        // in the settle is still charging — dropping them there would be the
        // old MaxChargeHold cliff wearing a different hat.
        if (ChargeInputLive(ctx) && !vars.Charging)
        {
            vars.Charging    = true;
            vars.TimeInState = 0f;   // charge clock — drives the curve + hand charge cue
            vars.IsGrounded  = ctx.GroundedForActions;
            vars.Facing      = ab.Facing == 0 ? 1 : ab.Facing;
        }
        else if (!ctx.Input.LeftClick || ctx.Input.Shift) vars.Charging = false;
        // Live, not latched at the charge start: the gravity dip below keys off it, so
        // a charge that walks off a ledge floats and one that lands stops floating.
        // Update runs after movement, so the modifier reads it one frame late — fine.
        if (vars.Charging) vars.IsGrounded = ctx.GroundedForActions;
        // (The hold-field continuation that used to live here is gone — see the
        // HoldVictims note on SlashLikeAction. It ran off Slash2Ready/Slash3Ready
        // rather than off HoldVictims, so it kept pulling victims through the combo
        // gap after a slash that no longer holds during its own active frames. That
        // made S1 retain a victim it had visibly released, which is the behaviour
        // being removed. Restoring the feature means turning HoldVictims back on AND
        // re-adding a continuation gated on the same flag, not on the combo window.)
    }

    // Hand the finished charge to whatever fires off the release. The stamp goes
    // through ActionVars (never the intent — InputParser measures gestures, the
    // state owns what "charging" means), and Exit is the right moment: on the
    // release frame this state fails CheckConditions and exits BEFORE the
    // selection loop picks the stab, with NullAction's no-op Enter bridging in
    // between — so StabAction.Enter reads a stamp that is 0 frames old. The
    // freshness gate on the consumer side is what keeps a charge whose release
    // resolved into something else (a circle → Pulse) from riding a buffered
    // stab intent seconds later.
    public override void Exit(EnvironmentContext ctx, PlayerAbilityState ab, ref ActionVars vars)
    {
        if (!vars.Charging) return;
        vars.StabCharge      = ChargeFraction(vars.TimeInState);
        vars.StabChargeFrame = ctx.CurrentFrame;
        vars.Charging        = false;
    }

    // The old ReadyAction's charge slowdown — applied only while the wind-up hold
    // is live, never during a bare countdown. Slashes flick through the wind-up in
    // 1–2 frames so the dip is imperceptible; a long-held stab charge lingers and
    // feels heavy. The fall cap gives a slow descent while winding up in the air.
    // It used to be a 0.3× GravityScale dip, which stretched a charged jump's
    // ASCENT ~4× (≈200 px over ~1.4 s — the whole hover window spent drifting up)
    // and never capped a fall already in progress; a fall-only drag leaves the
    // rise physical and brakes toward ChargeFallSpeed from any speed. AIR ONLY:
    // grounded, the standing spring is tuned against undisturbed vertical forces —
    // the old 0.3× dip lifted the body ~3.4 px until the probe lost the floor and
    // the state flickered Standing↔Falling (the charge "hover + spasm", fixed
    // 2026-10-18); a drag on the spring's settle would detune it the same way.
    public override void ApplyMovementModifiers(ref MovementModifiers m, in ActionVars vars)
    {
        if (!vars.Charging) return;
        m.MaxWalkSpeed   *= 0.3f;
        m.WalkAccel      *= 0.5f;
        m.MaxAirSpeed    *= 0.7f;
        // Slow fall only through the ramp + sweet spot. The hold is uncapped
        // now, so a settle-length cap would be a free parachute glide for as
        // long as LMB stays down — the charge stance outstays its wind-up, the
        // hover must not.
        if (!vars.IsGrounded && vars.TimeInState < ChargeRampSeconds + SweetSpotSeconds)
            m.FallTerminalSpeed = MathF.Min(m.FallTerminalSpeed, ChargeFallSpeed);
    }

    public override void Telegraph(TelegraphList t, PhysicsBody body, in ActionVars vars)
    {
        // Normal-play charge timing is drawn on the weapon hand by AttackGlowSystem
        // (three-phase glint cue); no body-side rectangle is emitted here.
    }
}
