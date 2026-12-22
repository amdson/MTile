using System;
using Microsoft.Xna.Framework;

namespace MTile;

// What a guard did to an incoming hit — the return of CombatState.ResolveGuard.
// Absorbed is the perfect block (skip the hit entirely); otherwise the two scales say
// how much of the hit survived the stance, and are 1 when the guard wasn't involved
// at all. Kept as a value struct so OnHit can hold it across the whole resolution
// without any allocation on the hit path.
public readonly struct GuardOutcome
{
    public readonly bool  Absorbed;
    // A held block (2026-11-05): a light hit met a raised guard outside the perfect
    // window. Chip damage and a small shove at the scales below, NO hitstun / stun /
    // flinch, and the guard stays up. Heavies and grabs are what get through a held guard.
    public readonly bool  Blocked;
    public readonly float DamageScale;
    public readonly float KnockbackScale;

    public GuardOutcome(bool absorbed, float damageScale, float knockbackScale, bool blocked = false)
    {
        Absorbed       = absorbed;
        Blocked        = blocked;
        DamageScale    = damageScale;
        KnockbackScale = knockbackScale;
    }

    // The hit was never filtered — full damage, full knockback.
    public static GuardOutcome None   => new GuardOutcome(false, 1f, 1f);
    // Perfect block. The scales are zero too, so a caller that forgets to branch on
    // Absorbed still applies nothing rather than everything.
    public static GuardOutcome Absorb => new GuardOutcome(true, 0f, 0f);
}

// Defensive combat condition. Sibling of ConditionState (which holds *offensive*
// combo flags like Slash2Ready). Lives on PlayerAbilityState; PlayerCharacter.OnHit
// writes; movement/action FSMs read it via EnvironmentContext.Combat to gate jumps,
// attacks, etc.
//
// Three disadvantage flags, each with its own source and its own escape (2026-11-05,
// todo item G):
//   Hitstun  - every hit. Control mute + jump/cling block + action entry delay. Length
//              authored per move (Hitbox.HitstunSecondsOverride) or derived from the
//              victim's dv. Diminishing by HIT COUNT: the 2nd and 3rd consecutive hits
//              inside one hitstun run get their full window (a three-hit string is a
//              true combo), the 4th and later are halved (a multi-hit stream decays).
//   Launched - the body is flying from a hit or a throw (Physics/Launch.cs put the
//              velocity there). Drives TumbleState while hitstun lasts, lets the grab
//              refuse a flying victim and the crush path tell a wall slam from a fall.
//              Cleared on landing or tech. Does NOT block anything by itself.
//   Stun     - the helpless state. DECLARED by the hitbox (Hitbox.StunSeconds), never
//              inferred from dv. First-wins: a stun already running is not refreshed,
//              and a short immunity follows one, so stunning hits cannot chain.
public class CombatState
{
    public bool    HitstunActive;     public int HitstunExpireFrame;
    // Hits registered in the current unbroken hitstun run (1 = the hit that opened it).
    // Reset when hitstun lapses. See HitstunFullChainHits.
    public int     HitstunChain;
    // Guard pushback slide (GuardPushSlideSeconds): control muted like hitstun until this
    // frame, with no hitstun flag - nothing else (flinch, entry windows, grab) reads it.
    public int     SlideExpireFrame;
    public bool    SlideActive(int currentFrame) => currentFrame < SlideExpireFrame;
    public void    BeginSlide(int currentFrame, float dt, float seconds = GuardPushSlideSeconds)
    {
        int expire = currentFrame + SimFrames.FromSeconds(seconds, dt);
        if (expire > SlideExpireFrame) SlideExpireFrame = expire;
    }

    // Attacker guard-recoil jump/dash lockout: when an attack is fully stopped by a guard
    // (block or parry), the attacker rides a brief fast-decay launch away from the shield
    // and cannot immediately jump or air-dash out of it. Deliberately separate from Hitstun /
    // Stun / Launched so the attacker is not stunned (can still chain attacks) and never
    // becomes Helpless (stays grabbable on every frame).
    public bool    GuardRecoilJumpLocked;
    public int     GuardRecoilExpireFrame;
    public void    BeginGuardRecoil(int currentFrame, float seconds, float dt)
    {
        if (seconds <= 0f) return;
        int expire = currentFrame + SimFrames.FromSeconds(seconds, dt);
        if (!GuardRecoilJumpLocked || expire > GuardRecoilExpireFrame) GuardRecoilExpireFrame = expire;
        GuardRecoilJumpLocked = true;
    }
    // Flying from a launching hit: set on the connect, cleared the frame the launch's
    // velocity share bleeds out (Body.Launch), mid-air included - or, for a throw, when
    // its hitstun lapses. See PlayerCharacter.Update.
    public bool    Launched;
    // The current hitstun run began with a THROW (RegisterThrown); cleared when hitstun
    // lapses. A thrown victim is unlatchable for that whole run (Helpless), which is what
    // makes throw -> regrab impossible, while a victim in ordinary slash hitstun can still
    // be grabbed - the slash-into-grab mixup stays.
    public bool     Thrown;
    public bool    StunActive;        public int StunExpireFrame;
    // No new stun lands before this frame (set when a stun expires).
    public int     StunImmuneExpireFrame;
    // True while the current hitstun window came from a combat hit (vs. a
    // self-inflicted crush/landing). Only combat hitstun mutes self-control —
    // a hard landing locks jump briefly but shouldn't turn walking to mush.
    public bool    HitstunMutesControl;

    // Hitstop (Plans/HIT_FEEL_PLAN.md phase 1): a brief freeze of this player's own
    // agency on a landed combat hit — PlayerCharacter.Update early-returns past FSM/
    // action progression and force application while active (see the early-return
    // right after Tick() below), same "expire-frame, not countdown" shape as
    // HitstunActive so it replays identically across a rollback resimulation.
    // Physics integration (gravity/terrain collision) is deliberately NOT suppressed —
    // that would mean excluding this player's body from the shared per-frame physics
    // batch in Simulation.Step, which is riskier to get right than freezing agency
    // alone. Victim-only for V1 (see the plan's open question on symmetric attacker
    // hitstop). Only set for real combat hits (muteControl == true in
    // OnHitRegistered) — a self-inflicted crush/landing hit stuns Jump but shouldn't
    // also freeze you mid-fall.
    public bool    HitstopActive;     public int HitstopExpireFrame;

    // Body hold for the hitstop window: PlayerCharacter.PreStep parks the body (velocity
    // stashed here, zeroed, gravity cancelled) for every hitstopped frame, and Update
    // hands the stash back the frame the freeze ends — so the knockback plays out AFTER
    // the freeze instead of the victim sliding away during it. A hit landing while
    // held adds its knockback to the stash (PlayerCharacter.AddKnockback).
    public bool    HoldingBody;       public Vector2 HeldVelocity;

    public float   LastHitImpulse;    public int LastHitFrame;
    // Frame RegisterThrown fired — lets render-only audio distinguish a throw from a
    // combat hit even though RegisterThrown routes through OnHitRegistered. Snapshotted.
    public int     LastThrowFrame;
    // Direction the last hit's knockback pushed this player, for render-only cosmetics
    // (directional knockback cue, weapon flash) that need more than the magnitude
    // LastHitImpulse already carries. Set by PlayerCharacter.OnHit from the resolved
    // knockback, not OnHitRegistered — the caller already has it there and this avoids
    // growing OnHitRegistered's parameter list for a value it doesn't otherwise need.
    public Vector2 LastHitDir;
    // Hitstop the last hit earned, in seconds (0 = below BigHitStrength). Stamped by
    // OnHitRegistered alongside LastHitFrame; HitFeelSystem shakes off it.
    public float   LastHitStopSeconds;
    // HitId of the sticky attack (Hitbox.Stick) this player is stuck to; 0 = none. Set when
    // a Hold hit registers in full, cleared by its release. HitIds are never reused, so a
    // value whose attack ended without a release is inert.
    public int     StuckHitId;
    // True when the last landed hit came from a sweet-spot / PerfectCharge hitbox
    // (Hitbox.SweetSpot). Stamped by PlayerCharacter.OnHit alongside LastHitFrame.
    public bool    LastHitWasSweet;

    // Render-only cue stamps for an armored hit (dv < ArmorProfile): armor still
    // avoids hitstun/flinch and leaves LastHitFrame untouched, so these let
    // HitFeelSystem and GameAudio react distinctly to a tanked blow. Snapshotted.
    public int     LastArmorHitFrame;
    public Vector2 LastArmorHitDir;

    // Cumulative HP this player has lost within the current life — every source
    // (a landed hit, a crush impact) adds to it, and only a KO/respawn resets it.
    // Health itself regenerates, so it cannot answer "has this player been hurt,
    // and how badly" a few seconds after the fact; this can. Read by tests and by
    // presentation; nothing in the sim branches on it. Snapshotted (CopyFrom).
    //
    // It replaced DamagePercent, the escalation meter this field's slot used to
    // hold. That model routed every direct hit into a monotonic percent which
    // scaled knockback, so hits pushed you around harder and harder and HP only
    // came off when the resulting launch slammed you into terrain. Two things went
    // wrong with it in play: knockback everywhere ended up enormous (a 100% player
    // eats 2.5x launches from a light poke), and damage became indirect enough that
    // a clean hit read as no consequence. Hits now cost HP directly — the same rule
    // entities have always followed — and this meter is just the tally.
    public float DamageTaken;
    public void AddDamage(float hp) { if (hp > 0f) DamageTaken += hp; }

    // Short i-frame window, currently granted by a successful tech (Phase 4).
    // PlayerCharacter.OnHit early-returns while the current frame is before this.
    // Distinct from PlayerCharacter's respawn invuln (which suppresses the hurtbox
    // outright); this lets the hurtbox keep publishing but no-ops incoming hits.
    public int     InvulnExpireFrame;
    public bool IsInvulnerable(int currentFrame) => currentFrame < InvulnExpireFrame;

    // Grabbed flag (COMBAT_FEEL_PLAN Phase 6). Mirrors HitstunActive: a grab ForceField
    // re-marks the victim every frame it holds them (ForceFieldSystem → MarkGrabbed),
    // and Tick clears it a couple of frames after the field stops. While grabbed,
    // normal attacks and jump are gated (BlocksAttack / BlockedCapabilities) — only
    // the exempt struggle attacks fire. Snapshotted (a bool + an int, like hitstun).
    public bool GrabbedActive;   public int GrabbedExpireFrame;
    // Grace so a 1-frame gap in the field (e.g. broad-phase jitter) doesn't drop the
    // grabbed state — the field re-marks each frame it overlaps.
    private const int GrabbedGraceFrames = 2;
    // Set by the grab field each frame it holds this victim. `frame` is the victim's
    // own frame counter, so IsGrabbed lines up with the gates that read it next step.
    public void MarkGrabbed(int frame)
    {
        GrabbedActive = true;
        int expire = frame + GrabbedGraceFrames;
        if (expire > GrabbedExpireFrame) GrabbedExpireFrame = expire;
    }

    // Grab strength (struggle mechanic). Lives on the GRABBER's combat state: GrabAction
    // sets it to full on Enter, and each connecting struggle slash from the victim erodes
    // it (ErodeGrab, routed through the grab-strength hit path in PlayerCharacter.OnHit).
    // GrabAction.CheckConditions drops the hold once it reaches 0 — that's the grab-break,
    // replacing the old "one struggle hit stuns the grabber → break". The struggle hit
    // deliberately applies no knockback/hitstun, so wearing a grab down never stuns the
    // grabber (which unbalanced trades). Snapshotted (CopyFrom).
    public float GrabStrength;
    // Also the GRABBER's: true while its grab has someone. Written by GrabAction (set each
    // frame it carries, cleared in Exit); the holder is rooted, so it blocks jump and dash.
    public bool  HoldingVictim;
    public void ErodeGrab(float amount)
    {
        GrabStrength -= amount;
        if (GrabStrength < 0f) GrabStrength = 0f;
    }

    // A throw flings the victim (Phase 6): launched + hitstun + a BRIEF stun, so they
    // exit the throw into Tumble - committed, control-muted, able to tech, bouncing off
    // terrain - instead of keeping full control out of the throw. The stun is short on
    // purpose: the launch's hitstun is the ride, the wall slam's crush-stun is the
    // punish window (PlayerCharacter crush path), and a long stun here plus a 6f grab
    // would be a regrab loop. Called by the throw field's onThrown. No hitstop: the
    // field fires every frame it acts, so a freeze would re-arm each frame and the
    // body hold would eat the fling the field is delivering.
    private const float ThrowImpulse     = 340f;   // hitstun scaling only (0.70s cap)
    public  const float ThrowStunSeconds = 0.15f;   // 9f; was 0.25 (15f) before the 2026-12-15 stun cut
    public void RegisterThrown(int frame, float dt)
    {
        OnHitRegistered(frame, ThrowImpulse, dt, hitstop: false, stunSeconds: ThrowStunSeconds);
        LastThrowFrame = frame;
        Launched = true;
        Thrown   = true;
    }

    // Hoisted gates so callers can write `ctx.Combat?.BlocksAttack == true` instead
    // of repeating raw flag checks at every action/movement precondition site.
    //
    // BlocksAttack is GRABBED-ONLY since the hit-airlock unification
    // (Plans/HIT_AIRLOCK_PLAN.md): hitstun/stun now gate actions through the
    // recovery index (EnvironmentContext.HitDisadvantageFrames folds into
    // RecoveryIndex, consumed by each entrant's EntryOk window), so a stun is a
    // countdown every action prices with its own entry window rather than a
    // blanket refusal. Grabbed stays a flag — it's a live external hold
    // re-marked every frame, not a timed window.
    public bool BlocksAttack => GrabbedActive;
    // Hitstun no longer blocks the jump (2026-11-05, play-test: "super annoying to not be
    // able to jump while getting hit"): a lightly hit player keeps the jump as an escape
    // (with muted air control); stun and a grab still take it. A LAUNCHED victim rides
    // TumbleState while the launch lasts (inside its hitstun), which outranks the jump
    // states, so the heavies keep their ride. Wall cling / ledge grab stay blocked for the whole window so knockback
    // near terrain is still pressure.
    public bool BlocksJump   => StunActive || GrabbedActive || GuardRecoilJumpLocked;
    // Unlatchable by a grab: flying from a hit, stunned, or still in a throw's hitstun.
    public bool Helpless     => Launched || StunActive || (HitstunActive && Thrown);

    // Cross-cutting movement-capability lock-out (COMBAT_FEEL_PLAN Phase 4). The
    // whole combat disadvantage window (hitstun OR stun) blocks Jump and the
    // terrain-grab capabilities, so a launched/stunned player can't cancel
    // knockback by jumping, wall-clinging, or grabbing a ledge — knockback becomes
    // juggle/edgeguard pressure. Consumed by PlayerCharacter's selection loop,
    // which drops any candidate movement state whose RequiredCapabilities intersect
    // this mask. Gates ENTRY only — a state already running finishes on its own
    // CheckConditions (a player hit mid-jump still completes the arc).
    public MovementCapability BlockedCapabilities =>
        (StunActive || GrabbedActive)
            ? MovementCapability.Jump | MovementCapability.WallCling | MovementCapability.LedgeGrab
            : (HitstunActive ? MovementCapability.WallCling | MovementCapability.LedgeGrab : MovementCapability.None)
              | (GuardRecoilJumpLocked || HoldingVictim ? MovementCapability.Jump : MovementCapability.None);

    // Guard (parry) — roadmap §1.5. GuardActive is the moment-to-moment ground Shift
    // stance gate, written by GuardAction.Enter/Exit. GuardCharged is the
    // window in which a successful low-damage parry has armed GuardRetaliate.
    public bool    GuardActive;
    public bool    GuardCharged;     public int GuardChargedExpireFrame;
    // The frame the stance went up, written by BeginGuard. The whole timing model
    // is (currentFrame - GuardStartFrame): guard is a parry you time, not a shield
    // you hold.
    public int     GuardStartFrame;
    // Which way the shield points: a unit vector from the body toward the cursor,
    // written every frame by GuardAction. ResolveGuard centres its cone on this, so the
    // guard covers wherever the player aims it rather than just left/right. Zero means
    // "no aim set" and falls back to facing (callers that drive CombatState directly).
    public Vector2 GuardDir;
    // Re-entry cooldown, set every time the stance comes DOWN (EndGuard) — including a
    // clean release, a movement cancel, or a break. Without it the timing model is free
    // to game: tapping Shift over and over hands out a fresh perfect window per press,
    // and mashing covers most frames with perfect blocks. Blocking re-entry for slightly
    // longer than the window itself means a mash is off more often than it is on, so
    // guessing WHEN to guard stays the skill.
    public int     GuardCooldownExpireFrame;
    // Set by a perfect block and consumed by the deactivation it pays for. A clean block
    // spends the stance like any other — but it is the one drop that costs nothing, so
    // reading the attack right lets you come straight back up for the next one, while a
    // mistimed or speculative guard still eats the cooldown.
    public bool    GuardBlockRefund;
    // Break recovery. Set when a hit gets through the guard; the stance can't come
    // back up until the countdown expires AND the button has been released (Tick).
    // The release half matters: without it, holding Shift through a break would hand
    // out a fresh perfect window every recovery period, and "held indefinitely" would
    // never reach the saturated penetration below.
    public bool    GuardBroken;      public int GuardBreakExpireFrame;

    // Render-only cue stamps for a successful parry, written by TryParry. Same "the
    // stamp IS the identity" contract as LastHitFrame/LastHitDir (Audio/GameAudio.cs
    // header): a rollback replays the same parry on the same sim frame, so a
    // presentation system that dedupes on the frame number fires exactly once. No
    // presentation event needed. LastParryDir points from the player TOWARD the
    // attacker, so sparks spray back the way the hit came in.
    public int     LastParryFrame;
    public Vector2 LastParryDir;
    public bool    LastParryCharged;   // that parry also armed GuardRetaliate

    // The same stamps for a LATE block — the hit came in through the front cone after
    // the perfect window had closed (ResolveGuard's falloff branch), so the stance took
    // part of it and broke. Leak is the falloff position, 0 = just missed the window and
    // nothing got through .. 1 = saturated, so a cue can grade from "held it" to
    // "barely slowed it". An out-of-cone hit is not a block and leaves these alone;
    // a perfect block writes the parry stamps instead, never these.
    public int     LastBlockFrame;
    public Vector2 LastBlockDir;
    public float   LastBlockLeak;

    // A parry only "charges" off weak incoming hits — strong attacks parry to
    // zero damage but don't reward a counter. Threshold compares against
    // Hitbox.Damage (HP off the victim), NOT the knockback, so an attack that
    // shoves hard but barely hurts still qualifies. At 1.0 the whole slash kit
    // (0.5), a plain stab (0.75; a dive or charge boosts it past 1.0) and a creature's melee swing (1.0) charge, while the
    // heavy end — a brute's dive (1.6), a rail bolt or a
    // Zeus laser (2.6) — parries clean but hands back no counter.
    private const float GuardChargeMaxDamage = 1.0f;
    private const float GuardChargedSeconds   = 0.8f;
    // Cone half-angle in radians — 60° each side of GuardDir → 120° total coverage.
    // Public because GuardAction's telegraph draws exactly this cone: the arc the
    // player sees and the arc ResolveGuard tests are the same number, so a retune
    // here can't leave the indicator lying about what's covered.
    public  const float GuardConeCos          = 0.5f;   // cos(60°)
    public static readonly float GuardConeHalfAngle = MathF.Acos(GuardConeCos);

    // Guard timing (ResolveGuard). A hit landing within GuardPerfectWindowSeconds of
    // the stance coming up is absorbed completely — no damage, no knockback, no
    // hitstun. Past that the guard leaks, and the leak ramps linearly over
    // GuardFalloffSeconds to the saturation values: at worst three quarters of the
    // percent and half the knockback come through. So a well-timed guard is a parry,
    // and a guard held as a permanent shield decays into a mediocre damage reduction
    // that still breaks on contact.
    //
    // 0.12 s is ~7 frames at 60 Hz — tight enough to be a read, loose enough to hit
    // on reaction to a telegraph.
    private const float GuardPerfectWindowSeconds    = 0.12f;
    // Hitstop a guard hands BOTH players when it stops a hit (2026-11-06): a held block gets
    // the light freeze, a perfect parry the heavy one, so the two outcomes read differently
    // and the parry -> counter beat is something the attacker can see. Frame-neutral like
    // every hitstop (ApplyHitstop pushes the frozen side's expiries out).
    public  const float GuardBlockHitstopSeconds     = MinHitstopSeconds;   // 4f
    public  const float GuardParryHitstopSeconds     = MaxHitstopSeconds;   // 10f
    // End-lag a perfect parry puts on the attacker, from the end of the freeze: no attack,
    // guard or grab, and no next combo step (ConditionState.StampParried). Long enough to
    // walk up and land the counter (8f startup) or a quick stab on someone mashing. A floor,
    // not an addition: a parried heavy already owes about this much of its own.
    public  const float ParriedRecoverySeconds       = 0.75f;   // 45f
    // Pushback & recoil bounce when a guard stops a hit (block or parry):
    // - Defender: on held block, PlayerCharacter.OnHit already applies the hit's proportional
    //   chip shove (res.TargetDeltaV * GuardBlockKnockbackScale * kbScale), so extra victim
    //   pushback stays 0 to keep misspaced grounded attackers inside shield-grab range.
    // - Attacker: forward momentum into the shield is halted, and a fast-decay Launch pushes
    //   them back along the deflection vector (small horizontal recoil on ground so shield-grab
    //   still punishes misspaced slashes; larger 2D shield-angle reflection in air). Jump and
    //   air-dash are locked for the recoil duration without stunning or setting Helpless.
    public  const float GuardBlockPushbackVictim     = 0f;
    public  const float GuardParryPushbackVictim     = 0f;
    public  const float GuardGroundBlockBaseSpeed    = 60f;
    public  const float GuardGroundBlockKbScale      = 0.14f;
    public  const float GuardGroundBlockMinSpeed     = 75f;
    public  const float GuardGroundBlockMaxSpeed     = 115f;
    public  const float GuardGroundBlockDecay        = 750f;
    public  const float GuardGroundParryBaseSpeed    = 110f;
    public  const float GuardGroundParryKbScale      = 0.22f;
    public  const float GuardGroundParryMinSpeed     = 130f;
    public  const float GuardGroundParryMaxSpeed     = 190f;
    public  const float GuardGroundParryDecay        = 850f;
    public  const float GuardAirBlockBaseSpeed       = 110f;
    public  const float GuardAirBlockKbScale         = 0.30f;
    public  const float GuardAirBlockMinSpeed        = 140f;
    public  const float GuardAirBlockMaxSpeed        = 230f;
    public  const float GuardAirBlockDecay           = 950f;
    public  const float GuardAirParryBaseSpeed       = 150f;
    public  const float GuardAirParryKbScale         = 0.35f;
    public  const float GuardAirParryMinSpeed        = 180f;
    public  const float GuardAirParryMaxSpeed        = 280f;
    public  const float GuardAirParryDecay           = 1000f;
    public  const float GuardRecoilMinLockSeconds    = 0.14f;   // ~8–9f post-thaw minimum jump/dash lockout
    public  const float GuardRecoilMaxLockSeconds    = 0.26f;   // ~15–16f cap for heavy aerial bounces
    // How long a pushed body SLIDES: the hitstun control-mute scalars (accel, friction,
    // PreserveExternalVelocity) apply without any hitstun, so the shove carries cleanly.
    public  const float GuardPushSlideSeconds        = 0.12f;

    // Speed, linear decay, and jump-lockout duration for an attacker bounced off a guard.
    // `heavyHeld` (a held shield stopped a Hitbox.GuardHolds hit over the hold line): the
    // smallest bounce and the longest lock, so the blocker's follow-up reaches them.
    public static (float speed, float decay, float lockSeconds) GuardBounceParams(
        float hitKnockbackDv, bool isParry, bool attackerGrounded, bool heavyHeld = false)
    {
        float dv = heavyHeld ? 0f : MathF.Max(0f, hitKnockbackDv);
        float speed, decay;
        if (attackerGrounded)
        {
            if (isParry)
            {
                speed = Math.Clamp(GuardGroundParryBaseSpeed + dv * GuardGroundParryKbScale,
                                   GuardGroundParryMinSpeed, GuardGroundParryMaxSpeed);
                decay = GuardGroundParryDecay;
            }
            else
            {
                speed = Math.Clamp(GuardGroundBlockBaseSpeed + dv * GuardGroundBlockKbScale,
                                   GuardGroundBlockMinSpeed, GuardGroundBlockMaxSpeed);
                decay = GuardGroundBlockDecay;
            }
        }
        else
        {
            if (isParry)
            {
                speed = Math.Clamp(GuardAirParryBaseSpeed + dv * GuardAirParryKbScale,
                                   GuardAirParryMinSpeed, GuardAirParryMaxSpeed);
                decay = GuardAirParryDecay;
            }
            else
            {
                speed = Math.Clamp(GuardAirBlockBaseSpeed + dv * GuardAirBlockKbScale,
                                   GuardAirBlockMinSpeed, GuardAirBlockMaxSpeed);
                decay = GuardAirBlockDecay;
            }
        }
        float lockSeconds = heavyHeld ? GuardRecoilMaxLockSeconds
            : Math.Clamp(speed / decay, GuardRecoilMinLockSeconds, GuardRecoilMaxLockSeconds);
        return (speed, decay, lockSeconds);
    }

    // Physical deflection direction for an attacker bounced off a shield:
    // - Airborne: blends specular reflection of incomingHitDir across shieldNormal (65%) with
    //   the outward shieldNormal (35%), so tilting the shield visibly steers the bounce while
    //   always pushing cleanly away from the defender.
    // - Grounded: projects horizontally away from the shield so grounded pokes stay on the
    //   floor and inside shield-grab reach rather than popping into the air.
    public static Vector2 ComputeGuardBounceDir(Vector2 incomingHitDir, Vector2 shieldNormal, bool attackerGrounded)
    {
        var n = shieldNormal.LengthSquared() > 1e-6f
            ? Vector2.Normalize(shieldNormal)
            : incomingHitDir.LengthSquared() > 1e-6f
                ? -Vector2.Normalize(incomingHitDir)
                : new Vector2(-1f, 0f);
        var d = incomingHitDir.LengthSquared() > 1e-6f
            ? Vector2.Normalize(incomingHitDir)
            : -n;
        // Ensure d points into the shield (opposing outward normal n) for specular reflection.
        if (Vector2.Dot(d, n) > 0f) d = -d;

        var reflected = d - 2f * Vector2.Dot(d, n) * n;
        var blended   = reflected * 0.65f + n * 0.35f;
        var dir = blended.LengthSquared() > 1e-6f ? Vector2.Normalize(blended) : n;

        if (attackerGrounded)
        {
            float sx = MathF.Abs(n.X) > 1e-4f ? n.X : (MathF.Abs(dir.X) > 1e-4f ? dir.X : -d.X);
            return new Vector2(sx >= 0f ? 1f : -1f, 0f);
        }
        return dir;
    }
    private const float GuardFalloffSeconds          = 0.60f;
    private const float GuardMaxDamagePenetration    = 0.75f;
    private const float GuardMaxKnockbackPenetration = 0.50f;
    // Held block (2026-11-05, play-test: "it's optimal to sit in front and spam the slash
    // string"). A hit at or under GuardHoldMaxDamage - the pokes and mids - met by a
    // raised guard outside the perfect window is BLOCKED: chip at GuardChipFraction, a
    // shove at GuardBlockKnockbackScale, no hitstun, no break, the stance stays up for as
    // long as Shift is held. So is a hit that declares Hitbox.GuardHolds, whatever its damage:
    // Slash 3, so the shield outlasts the whole ground string and the defender gets the
    // follow-up in S3's end-lag, and a thrown clod of any size (2026-12-21). Heavies (> the
    // line: the counter, down-air, stab, kick, hammer) and
    // grabs (fields bypass the parry path) are what beat a held guard, and the timed parry
    // (perfect window) is still what arms the counter. Rock-paper-scissors: spam loses to
    // the hold, the hold loses to grab / heavy, grab and heavy lose to the fast poke.
    public  const float GuardHoldMaxDamage           = 0.5f;
    private const float GuardChipFraction            = 0.15f;
    private const float GuardBlockKnockbackScale     = 0.30f;
    // How long the stance stays down after something got through it.
    private const float GuardBreakRecoverySeconds    = 0.50f;
    // ...and after any ordinary deactivation. Deliberately a touch longer than the
    // perfect window (0.12 s), so mashing Shift buys less than half the frames.
    private const float GuardCooldownSeconds         = 0.15f;

    // Hitstun tuning (COMBAT_FEEL_PLAN Phase 1). Hitstun scales with the incoming
    // knockback impulse — strong hits stun longer — instead of the old flat
    // 8-frame window: seconds = impulse × HitstunSecondsPerImpulse, clamped to
    // [Min, Max]. Reference points at the CURRENT strike speeds: Slash3 (u 300)
    // → 0.66 s, GuardRetaliate (380) → cap, Stab (650) → cap, an enemy lunge
    // (~270) → 0.59 s; crush impulses (700+) cap so a hard landing isn't a full
    // second of lockout. Slash1's tiny hold-hit relies on its
    // HitstunSecondsOverride (it would floor at Min).
    //
    // Was 0.00135 when every strike hit ~1.65× harder. Hitstun is the disadvantage
    // window, and nothing about it was wrong — so when the knockback pass below cut
    // the impulses feeding this, the rate went up to keep the WINDOWS where they
    // were. Dropping knockback and shortening hitstun with it would have quietly
    // deleted combo pressure too.
    //
    // Follow-up hits while hitstun is still active: the first HitstunFullChainHits of
    // a run get their full window (so a designed string - S1, S2, S3 - is a true combo);
    // from the next hit on only HitstunExtensionScale × the fresh window is granted —
    // diminishing, so a multi-hit stream (a creature flurry, projectiles, spikes)
    // cannot hold a victim forever (same principle as the old 8+4+4).
    // Per px/s of the victim's dv (2026-11-02: was 0.0022 per unit of authored strength;
    // ÷0.75, the dv an equal-mass e=0.5 collision delivers per unit of closing speed, so
    // every collision-mode player attack keeps its hitstun).
    private const float HitstunSecondsPerDv      = 0.00293f;
    private const float MinHitstunSeconds        = 0.10f;
    private const float MaxHitstunSeconds        = 0.70f;
    private const float HitstunExtensionScale    = 0.5f;
    private const int   HitstunFullChainHits     = 3;

    // Stun tuning. A stun is declared by the attack (Hitbox.StunSeconds), never
    // inferred from the hit's dv (2026-11-05). The dv line this replaced (440 → 280 →
    // 210 through the knockback passes) made every launcher, every creature shove over
    // the line and every billed crush landing a 36f stun, and a second stunning hit
    // refreshed it indefinitely. Now: GuardRetaliate and the AirHammer sweet spot carry
    // PlayerStunSeconds (creatures DefaultStunSeconds), a throw carries ThrowStunSeconds, a wall slam off a launch
    // carries PlayerCharacter.CrushStunSeconds; launchers (Stab, kick, S3) carry none -
    // launch + hitstun is their ride. First-wins while active, then StunImmunitySeconds
    // during which no new stun lands, so the only way to keep someone helpless is to
    // re-launch them.
    public  const float DefaultStunSeconds   = 0.6f;
    // The stun a PLAYER attack declares (2026-12-15, designer: "lower stun lengths across
    // the board"): ~40% under DefaultStunSeconds (0.6 s = 36f -> 0.36 s = ~22f). Matches
    // were running 40-80f stuns, long enough that most damage landed on a player who
    // could not act. Split off DefaultStunSeconds so creature / enemy / tutorial stuns,
    // which share that constant, keep their tuning. Carried by GuardRetaliate and the
    // AirHammer sweet spot; ThrowStunSeconds and PlayerCharacter.CrushStunSeconds were
    // cut by the same ~40%.
    public  const float PlayerStunSeconds    = 0.36f;
    private const float StunImmunitySeconds  = 0.5f;

    // Creature stun line for the publish sites whose impulse is DATA, not a constant: the
    // ActionSpec pool actions (melee / shove / contact / lunge / slam / lash / pounce, and
    // the fighter mine), whose knockback each fighter package may set, and some of which
    // vary per hit (the lash with its aim, the pounce with its fall speed). Until the stun
    // split (2026-11-24) PlayerCharacter.OnHit inferred a stun for every un-audited
    // creature hit that moved the player at least this hard; the constant-impulse sites now
    // declare theirs outright, and these sites ask this, at publish, from the impulse they
    // publish - so every existing kit stuns exactly where it did. Divided by the player's
    // mass (HitResolver.ReferenceMass = PlayerCharacter.Mass), as the old dv was. A spec
    // that wants a declared stun instead of this line is an owner decision (BACKLOG 3.20).
    public  const float CreatureStunDv = 210f;
    public static float CreatureStunFor(Vector2 knockbackImpulse)
        => (knockbackImpulse / HitResolver.ReferenceMass).Length() >= CreatureStunDv ? DefaultStunSeconds : 0f;

    // Hitstop tuning. Deliberately much shorter than hitstun — this is a freeze-frame
    // punch, not a disadvantage window — scaled the same way (impulse-derived, clamped)
    // so a light tap barely pauses and a heavy hit holds noticeably longer.
    // Rate raised with HitstunSecondsPerImpulse and for the same reason — the
    // freeze-frame should read the same after the knockback cut.
    // Floor raised 0.03 → 0.067 (4 frames) and the band steepened with the symmetric-
    // hitlag pass (2026-09-01, Lucina-anchored): Smash freezes BOTH bodies 5–14 frames
    // on every connect, and at the old floor a slash's 2-frame victim-only pause read
    // as nothing. A jab-tier hit now holds 4 frames; the launchers ~10.
    // Per unit of HitResolver.ImpactStrength (2026-11-02: ÷0.75 with the move to it).
    private const float HitstopSecondsPerImpulse = 0.000667f;
    public  const float MinHitstopSeconds        = 0.067f;
    public  const float MaxHitstopSeconds        = 0.167f;

    // "Big hit" line (2026-09-29): below it a hit gets NO hitstop — and, because
    // HitFeelSystem keys screen shake off the same answer, no shake either. Compared
    // against HitResolver.NominalStrength, which both the attacker and the victim can
    // compute from the hitbox, so the two always agree. Set at the stun line (280), so
    // "freezes + shakes" and "stuns" are the same set of moves: Slash3, GuardRetaliate,
    // Stab, Pulse, a fast dive — the light slashes and creature attacks stay unfrozen.
    //
    // 2026-11-02: now compared against HitResolver.ImpactStrength — the delivered
    // impulse in reference-player dv units — rather than the authored strength, so
    // hitting a heavy body hard freezes harder. 280 → 210, same rescale as the stun line.
    public const float BigHitStrength = 210f;

    // THE legacy impulse-keyed hitstop curve — kept for clanks, crushes, and direct
    // OnHitRegistered callers that don't carry a Hitbox. 0 below BigHitStrength.
    public static float HitstopSecondsFor(float strength)
        => strength < BigHitStrength
            ? 0f
            : Math.Clamp(strength * HitstopSecondsPerImpulse, MinHitstopSeconds, MaxHitstopSeconds);

    // Body-damage-keyed hitstop ladder (todo.txt N.1 + O sweet-spot tier).
    // Replaces the impulse >= BigHitStrength cliff on combat hitboxes so hits scale
    // smoothly by weight: pokes (3f), mids (5f), finishers (8f), heavies (12f), and
    // sweet-spot / PerfectCharge blows (15f). Shared by victim paths (PlayerCharacter.OnHit,
    // Entity.OnHit) and attacker inbox (CombatSystem.Apply) via HitstopSecondsForHit.
    public const float PokeHitstopSeconds      =  3f / 60f;
    public const float MidHitstopSeconds       =  5f / 60f;
    public const float FinisherHitstopSeconds  =  8f / 60f;
    public const float HeavyHitstopSeconds     = 12f / 60f;
    public const float SweetSpotHitstopSeconds = 15f / 60f;
    public const float ArmorHitstopSeconds     =  2f / 60f;

    public static float HitstopSecondsForBodyDamage(float bodyDamage, bool sweetSpot = false)
    {
        if (sweetSpot)           return SweetSpotHitstopSeconds;
        if (bodyDamage <= 0f)    return 0f;
        if (bodyDamage <= 0.30f) return PokeHitstopSeconds;
        if (bodyDamage <= 0.55f) return MidHitstopSeconds;
        if (bodyDamage <= 0.75f) return FinisherHitstopSeconds;
        if (bodyDamage <= 1.25f) return HeavyHitstopSeconds;
        return SweetSpotHitstopSeconds;
    }

    public static float HitstopSecondsForHit(in Hitbox hit)
    {
        if (hit.GrabStrengthDamage > 0f) return 0f;
        if (hit.HitstopSecondsOverride >= 0f) return hit.HitstopSecondsOverride;
        return HitstopSecondsForBodyDamage(hit.BodyDamage, hit.SweetSpot);
    }

    // While hitstunned, the victim's self-control is muted so knockback actually
    // displaces (COMBAT_FEEL_PLAN Phase 1). Applied by PlayerCharacter.Update as
    // movement-modifier scalars — the same channel actions use — together with
    // MovementModifiers.PreserveExternalVelocity so the air/walk speed caps don't
    // brake externally-applied velocity back down. The residual accel IS the
    // directional-influence (DI) budget; raise to give victims more say.
    public const float HitstunAccelScale    = 0.15f;
    public const float HitstunDragScale     = 0.2f;

    // `hitstunSecondsOverride` ≥ 0 replaces the impulse-derived window — used by
    // weak multi-hit attacks (hold-slashes) whose tiny impulse should still carry
    // real hitstun. `dt` is the caller's fixed timestep for seconds→frames.
    // `muteControl` = false for self-inflicted registration (crush landings):
    // jump still gates, but movement modifiers are left alone.
    // `chains`: whether this hit counts toward the full-window allowance of a string. An
    // attack with a source entity does; a hazard tick (spikes, crystals: no source) and a
    // self-inflicted crush do not - those are streams, and get the halved extension from
    // their second hit on, as before the hit-count rule.
    public void OnHitRegistered(int currentFrame, float impulse, float dt,
                                float hitstunSecondsOverride = -1f, bool muteControl = true,
                                bool hitstop = true, float hitstopStrength = -1f,
                                float stunSeconds = 0f, bool chains = true,
                                float hitstopSecondsOverride = -1f,
                                bool sweetSpot = false)
    {
        LastHitImpulse   = impulse;
        LastHitFrame     = currentFrame;
        LastHitWasSweet  = sweetSpot;
        // How big this hit was on the hitstop scale (0 = light), stamped whether or not
        // the freeze is actually applied — a crush landing or a throw never freezes the
        // player but can still be big enough to shake the screen.
        LastHitStopSeconds = hitstopSecondsOverride >= 0f
            ? hitstopSecondsOverride
            : HitstopSecondsFor(hitstopStrength >= 0f ? hitstopStrength : impulse);

        float seconds = hitstunSecondsOverride >= 0f
            ? hitstunSecondsOverride
            : Math.Clamp(impulse * HitstunSecondsPerDv, MinHitstunSeconds, MaxHitstunSeconds);
        int frames = SimFrames.FromSeconds(seconds, dt);
        bool wasInHitstun = HitstunActive;
        if (chains)
            HitstunChain = wasInHitstun ? HitstunChain + 1 : 1;
        else if (!wasInHitstun)
            HitstunChain = 0;
        if ((chains && HitstunChain > HitstunFullChainHits) || (!chains && wasInHitstun))
            frames = Math.Max(1, (int)(frames * HitstunExtensionScale));

        int newHitstunExpire = currentFrame + frames;
        if (newHitstunExpire > HitstunExpireFrame) HitstunExpireFrame = newHitstunExpire;
        HitstunActive = true;
        if (muteControl) HitstunMutesControl = true;

        // First-wins: a running stun is never refreshed, and none lands during the
        // immunity that follows one.
        if (stunSeconds > 0f && !StunActive && currentFrame >= StunImmuneExpireFrame)
        {
            StunExpireFrame = currentFrame + SimFrames.FromSeconds(stunSeconds, dt);
            StunActive      = true;
        }

        // Real combat hits only — a self-inflicted crush/landing (muteControl=false)
        // shouldn't also freeze the player mid-fall.
        if (muteControl && hitstop) ApplyHitstop(currentFrame, LastHitStopSeconds, dt);
    }

    // A SLAM's stun - the body was driven into terrain while launched, held or in hitstun
    // (PlayerCharacter's crush path). Unlike a hit's stun it max-merges with whatever is
    // running and ignores the immunity: the throw's own brief stun (ThrowStunSeconds) is
    // still live when the thrown body meets the floor, and first-wins would swallow the
    // slam that the throw was for. Slams can't chain on their own - each needs a fresh
    // launch / hold - so this is not a stun-lock path.
    public void SlamStun(int currentFrame, float seconds, float dt)
    {
        int expire = currentFrame + SimFrames.FromSeconds(seconds, dt);
        if (!StunActive || expire > StunExpireFrame) StunExpireFrame = expire;
        StunActive = true;
    }

    // Max-merge a hitstop window ending `seconds` from now. Two callers: the victim
    // path above, and PlayerCharacter's attacker-side read of CombatSystem.PeekHitstop
    // — the symmetric half, so a landed attack freezes the one who swung it too.
    //
    // Hitstop is cosmetic and must not move frame advantage (2026-11-05): the frozen
    // player's ACTION clock stops (PlayerCharacter skips the action's Update), so every
    // window that is an absolute expiry frame - hitstun, stun, and the caller's
    // ConditionState stamps - is pushed out by the frames the freeze ADDS, or the frozen
    // side would silently lose them. Returns those added frames so the caller can shift
    // the stamps CombatState cannot see.
    public int ApplyHitstop(int currentFrame, float seconds, float dt)
    {
        if (seconds <= 0f) return 0;   // a light hit: no freeze at all
        int expire = currentFrame + SimFrames.FromSeconds(seconds, dt);
        int prev   = HitstopActive ? Math.Max(HitstopExpireFrame, currentFrame) : currentFrame;
        if (expire <= prev) return 0;
        int added = expire - prev;
        HitstopExpireFrame = expire;
        HitstopActive      = true;
        if (HitstunActive) HitstunExpireFrame += added;
        if (StunActive)    StunExpireFrame    += added;
        // A frozen stance neither ages nor loses its counter window (guard hitstop).
        if (GuardActive)   GuardStartFrame         += added;
        if (GuardCharged)  GuardChargedExpireFrame += added;
        if (SlideExpireFrame > currentFrame) SlideExpireFrame += added;
        if (GuardRecoilJumpLocked) GuardRecoilExpireFrame += added;
        _hitstopShift += added;
        return added;
    }

    // Frames the freezes since the last Take added, for the owner to shift its
    // ConditionState stamps by (consumed within the same step; not snapshotted).
    private int _hitstopShift;
    public int TakeHitstopShift() { int s = _hitstopShift; _hitstopShift = 0; return s; }

    // Successful tech (Phase 4): end the launch (hitstun + stun + control-mute) and
    // grant a short i-frame window so the recovery isn't immediately re-punished.
    // No caller today: TumbleState's tech trigger is removed for now (see its comment).
    public void Tech(int currentFrame, float dt, float invulnSeconds)
    {
        HitstunActive       = false;
        HitstunMutesControl = false;
        HitstunChain        = 0;
        Thrown              = false;
        StunActive          = false;
        Launched            = false;
        GuardRecoilJumpLocked = false;
        int expire = currentFrame + SimFrames.FromSeconds(invulnSeconds, dt);
        if (expire > InvulnExpireFrame) InvulnExpireFrame = expire;
    }

    // `dt` is the fixed step (for the stun-immunity window); every sim caller has it.
    public void Tick(int currentFrame, bool guardHeld, float dt = Simulation.FixedDt)
    {
        _tickDt = dt;
        if (HitstunActive && currentFrame >= HitstunExpireFrame)
        {
            HitstunActive       = false;
            HitstunMutesControl = false;
            HitstunChain        = 0;
            Thrown              = false;
        }
        if (StunActive && currentFrame >= StunExpireFrame)
        {
            StunActive            = false;
            StunImmuneExpireFrame = currentFrame + SimFrames.FromSeconds(StunImmunitySeconds, _tickDt);
        }
        if (GrabbedActive && currentFrame >= GrabbedExpireFrame) GrabbedActive = false;
        if (GuardCharged  && currentFrame >= GuardChargedExpireFrame) GuardCharged = false;
        // Break recovery needs BOTH halves: the countdown, and the button back up.
        if (GuardBroken && currentFrame >= GuardBreakExpireFrame && !guardHeld) GuardBroken = false;
        if (HitstopActive && currentFrame >= HitstopExpireFrame) HitstopActive = false;
        if (GuardRecoilJumpLocked && currentFrame >= GuardRecoilExpireFrame) GuardRecoilJumpLocked = false;
    }

    // Bring the stance up, stamping the frame the timing window is measured from.
    // GuardAction owns the calls; nothing else should touch GuardActive directly.
    public void BeginGuard(int currentFrame)
    {
        GuardActive     = true;
        // Raised inside a hitstop freeze: the startup and window count from the thaw, so a
        // guard put up while frozen is neither early nor stale when play resumes.
        GuardStartFrame = HitstopActive ? Math.Max(currentFrame, HitstopExpireFrame) : currentFrame;
    }

    // Drop the stance and start the re-entry cooldown. Called from GuardAction.Exit, so
    // it covers every way guard ends — released, cancelled by movement, or broken.
    public void EndGuard(int currentFrame, float dt)
    {
        GuardActive = false;
        // Earned: a perfect block re-arms immediately.
        if (GuardBlockRefund) { GuardBlockRefund = false; return; }
        int expire = currentFrame + SimFrames.FromSeconds(GuardCooldownSeconds, dt);
        if (expire > GuardCooldownExpireFrame) GuardCooldownExpireFrame = expire;
    }

    public bool GuardOnCooldown(int currentFrame) => currentFrame < GuardCooldownExpireFrame;
    private float _tickDt = 1f / 60f;   // transient: set by Tick before it is read

    // Filter an incoming hit through Guard. Returns how much of the hit survives the
    // stance; the caller applies the scales and, if Absorbed, skips the hit entirely.
    //
    // Three outcomes:
    //   - Not guarding, or the hit came from outside the shield's cone -> nothing filtered
    //     (GuardOutcome.None, full damage and knockback). An out-of-cone hit still
    //     breaks the stance: the guard didn't meet it, so it isn't holding anything.
    //   - Guarding and hit inside the perfect window -> Absorbed. No damage, no
    //     knockback, no hitstun, and a weak hit also charges GuardRetaliate. The stance
    //     drops (it stopped its hit) but pays no re-entry cooldown, so a player who
    //     keeps reading correctly can block a flurry one hit at a time.
    //   - Guarding and hit late -> partial penetration ramping with how long the button
    //     has been held, and the guard BREAKS (see GuardBroken).
    //
    // facing: +1 = facing right, -1 = facing left — the cone's centre only when
    // GuardDir is unset; a live GuardAction always aims it. knockbackImpulse is the attack's
    // directional impulse - the source direction is the opposite (attacker -> player,
    // so the "into the cone" vector is -knockbackImpulse).
    public GuardOutcome ResolveGuard(in Vector2 knockbackImpulse, float hitDamage, int facing,
                                     int currentFrame, float dt, bool guardHolds = false)
    {
        if (!GuardActive) return GuardOutcome.None;
        if (knockbackImpulse.LengthSquared() < 1e-4f) return GuardOutcome.None;
        var fromAttacker = -knockbackImpulse;
        fromAttacker.Normalize();
        var coneDir = GuardDir.LengthSquared() > 1e-6f
            ? GuardDir
            : new Vector2(facing == 0 ? 1f : facing, 0f);
        // dot > GuardConeCos => fromAttacker is within +/-60 deg of the shield's aim.
        if (Vector2.Dot(fromAttacker, coneDir) < GuardConeCos)
        {
            BreakGuard(currentFrame, dt);
            return GuardOutcome.None;
        }

        int age     = currentFrame - GuardStartFrame;
        int perfect = SimFrames.FromSeconds(GuardPerfectWindowSeconds, dt);
        if (age <= perfect)
        {
            // A clean parry. The charge stays gated on weak hits - a perfectly-timed
            // block of a heavy attack is its own reward and doesn't also hand over the
            // counter (the same GuardChargeMaxDamage reasoning as before, now on top
            // of the timing requirement).
            bool charged = hitDamage <= GuardChargeMaxDamage;
            if (charged)
            {
                int newExpire = currentFrame + SimFrames.FromSeconds(GuardChargedSeconds, dt);
                if (newExpire > GuardChargedExpireFrame) GuardChargedExpireFrame = newExpire;
                GuardCharged = true;
            }

            LastParryFrame   = currentFrame;
            LastParryDir     = fromAttacker;
            LastParryCharged = charged;

            // The block spends the stance: GuardAction drops out next frame (its
            // CheckConditions requires GuardActive), and with the refund set it can
            // come straight back up. So a clean block stops ONE hit and hands the
            // player a fresh window for the next, rather than making a held guard
            // an omni-directional shield again.
            GuardActive      = false;
            GuardBlockRefund = true;
            return GuardOutcome.Absorb;
        }

        // Late and LIGHT (or declared Hitbox.GuardHolds): a held block. The stance holds;
        // chip and a shove get through.
        if (guardHolds || hitDamage <= GuardHoldMaxDamage)
        {
            LastBlockFrame = currentFrame;
            LastBlockDir   = fromAttacker;
            LastBlockLeak  = 0f;
            return new GuardOutcome(absorbed: false, damageScale: GuardChipFraction,
                                    knockbackScale: GuardBlockKnockbackScale, blocked: true);
        }

        // Late and heavy. Linear ramp from "just missed the window" (leaks nothing) to the
        // saturation values, reached GuardFalloffSeconds later and held from there on.
        float falloff = MathF.Max(SimFrames.FromSeconds(GuardFalloffSeconds, dt), 1);
        float t       = MathHelper.Clamp((age - perfect) / falloff, 0f, 1f);
        LastBlockFrame = currentFrame;
        LastBlockDir   = fromAttacker;
        LastBlockLeak  = t;
        BreakGuard(currentFrame, dt);
        return new GuardOutcome(absorbed:       false,
                                damageScale:    GuardMaxDamagePenetration    * t,
                                knockbackScale: GuardMaxKnockbackPenetration * t);
    }

    // Something got through the stance. Drops it and starts the recovery countdown -
    // GuardAction refuses to re-enter while GuardBroken, and Tick only clears the flag
    // once the countdown has expired AND the button is back up.
    private void BreakGuard(int currentFrame, float dt)
    {
        GuardActive           = false;
        GuardBlockRefund      = false;   // a break is never free
        GuardBroken           = true;
        GuardBreakExpireFrame = currentFrame + SimFrames.FromSeconds(GuardBreakRecoverySeconds, dt);
    }

    private static readonly CombatState CleanInstance = new();

    // Reset all per-life combat state on respawn so the killing hit's hitstun, hitstop,
    // stun, launch, grab, guard, or sticky catch never leaks into the new life.
    public void ResetForNewLife() => CopyFrom(CleanInstance);

    // Snapshot/restore (roadmap goal 4 §E). All fields are value types — a clone is
    // a flat field-copy with no aliasing back into the live combat state.
    public CombatState Clone() => (CombatState)MemberwiseClone();

    public void CopyFrom(CombatState o)
    {
        HitstunActive = o.HitstunActive; HitstunExpireFrame = o.HitstunExpireFrame;
        HitstunMutesControl = o.HitstunMutesControl; HitstunChain = o.HitstunChain;
        SlideExpireFrame = o.SlideExpireFrame;
        GuardRecoilJumpLocked = o.GuardRecoilJumpLocked; GuardRecoilExpireFrame = o.GuardRecoilExpireFrame;
        Launched = o.Launched; Thrown = o.Thrown;
        StunActive = o.StunActive; StunExpireFrame = o.StunExpireFrame;
        StunImmuneExpireFrame = o.StunImmuneExpireFrame;
        HitstopActive = o.HitstopActive; HitstopExpireFrame = o.HitstopExpireFrame;
        HoldingBody = o.HoldingBody; HeldVelocity = o.HeldVelocity;
        LastHitImpulse = o.LastHitImpulse; LastHitFrame = o.LastHitFrame;
        LastThrowFrame = o.LastThrowFrame;
        LastHitDir = o.LastHitDir; LastHitStopSeconds = o.LastHitStopSeconds;
        LastHitWasSweet = o.LastHitWasSweet;
        StuckHitId = o.StuckHitId;
        LastArmorHitFrame = o.LastArmorHitFrame; LastArmorHitDir = o.LastArmorHitDir;
        DamageTaken = o.DamageTaken;
        InvulnExpireFrame = o.InvulnExpireFrame;
        GrabbedActive = o.GrabbedActive; GrabbedExpireFrame = o.GrabbedExpireFrame;
        GrabStrength = o.GrabStrength; HoldingVictim = o.HoldingVictim;
        GuardActive = o.GuardActive;
        GuardCharged = o.GuardCharged; GuardChargedExpireFrame = o.GuardChargedExpireFrame;
        GuardStartFrame = o.GuardStartFrame;
        GuardDir = o.GuardDir;
        GuardCooldownExpireFrame = o.GuardCooldownExpireFrame;
        GuardBlockRefund = o.GuardBlockRefund;
        GuardBroken = o.GuardBroken; GuardBreakExpireFrame = o.GuardBreakExpireFrame;
        LastParryFrame = o.LastParryFrame; LastParryDir = o.LastParryDir;
        LastParryCharged = o.LastParryCharged;
        LastBlockFrame = o.LastBlockFrame; LastBlockDir = o.LastBlockDir;
        LastBlockLeak = o.LastBlockLeak;
    }
}
