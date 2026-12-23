using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;

namespace MTile;

public class PlayerCharacter : IHittable
{
    // CORE GAMEPLAY CONSTANT — do not change without an explicit decision from the project
    // owner. 12 is the original size (restored 2026-07-18 after an unnoticed 9.5 detour in
    // c7e110a): standing head height ≈ R·(1+2·sin60°) ≈ 32.8px, deliberately JUST over two
    // tiles so 2-high corridors force a crouch. Ripple surfaces if this ever moves again:
    // animation COM stamps in SkeletonStates/*.json, checker bands, corridor/mantle config,
    // test fixture geometry.
    public const float Radius = 12f;

    // Body silhouette: a regular hexagon squeezed to 0.485 width and 0.8 height.
    // The slim profile is a core gameplay attribute — it threads 1-tile gaps and
    // reads as a nimble runner; collision, the C-obstacle template, and the
    // corrector's clearance geometry all derive from this one polygon.
    //
    // 2026-09-04 shrink (−3% wide, −20% tall, was 0.5 / 1.0): sized so a CROUCH
    // (extent 19.2px) threads the 11px grid's 2-high/22px corridors. The height
    // trim is anchored at the TOP vertex — the polygon shortens from the bottom,
    // still spanning y ∈ [−Radius, −Radius + 2·Radius·BodyHeightScale] in body
    // space — and FoldHoverOffset grew by the same BodyHeightTrim (4.8px), so the
    // standing center ride height and ground-to-head height are UNCHANGED. Only
    // the crouch envelope dropped.
    public const float BodyWidthScale  = 0.485f;
    public const float BodyHeightScale = 0.8f;
    // How much shorter the polygon got (4.8px) — exactly the amount FoldHoverOffset
    // grew to keep the standing envelope fixed. Because the C-obstacle floor surface
    // tracks the polygon BOTTOM, every "distance from the C-surface" constant that
    // encodes a physical leg length (SupportReach, HoldFullDist, LegReach) grew by
    // this trim too; conversely, subtract it wherever a pre-shrink formula pairs
    // FoldHoverOffset with the old body extent (auto-crouch).
    public const float BodyHeightTrim = 2f * Radius * (1f - BodyHeightScale);

    public static Polygon CreateBodyPolygon()
    {
        var verts = Polygon.CreateRegular(Radius, 6).GetVertices(Vector2.Zero);
        for (int i = 0; i < verts.Length; i++)
        {
            verts[i].X *= BodyWidthScale;
            // Scale about the top vertex (y = −Radius) so the head stays put.
            verts[i].Y = verts[i].Y * BodyHeightScale - Radius * (1f - BodyHeightScale);
        }
        return new Polygon(verts);
    }

    // Standing head height above the floor (legacy envelope constant, ≈32.8px). Kept
    // numerically IDENTICAL through the 2026-09-04 polygon shrink — the hover offset
    // grew by BodyHeightTrim so the physical standing envelope is unchanged, and every
    // climb/mantle/corridor band calibrated against this value still holds. No longer
    // derivable from the current polygon; treat it as pinned.
    public static readonly float StandingHeight = Radius + 2f * Radius * MathF.Sin(MathF.PI / 3f);

    // Stable identity for snapshot/restore (IHittable.Id). Assigned by
    // Simulation from its deterministic id counter, shared with entities.
    public EntityId Id { get; set; }

    public readonly PhysicsBody Body;
    // Owned visual. Game1 syncs Position each frame and calls Update + Draw.
    // Null in headless test contexts where rendering isn't needed.
    public readonly AnimatedSprite Sprite;

    // Global gravity force, set by Game1 (defaults match Game1.Gravity = (0, 600)).
    // Read by Update to apply MovementModifiers.GravityScale as a counter-force on
    // the body's AppliedForce — same trick Entity.PreStep uses, just owned by the
    // player instead of the entity factory.
    public Vector2 Gravity = new(0f, 600f);

    // MovementModifiers.FallTerminalSpeed's drag — the vertical force that settles a
    // fall toward vTerm. Zero while rising or when off. Shared with BallisticPredictor.
    public static float FallDrag(float velY, float gravityY, float vTerm)
    {
        if (velY <= 0f || float.IsPositiveInfinity(vTerm) || vTerm <= 0f) return 0f;
        return -gravityY / vTerm * velY;
    }

    // Combat faction. Default Player; settable so a second PlayerCharacter spawned
    // for two-player combat (Game1.AddSecondaryPlayer / SimRunner.RunMulti) can be
    // re-tagged Enemy/Neutral and become a valid target through CombatSystem's
    // self-damage filter. Real solo play never touches this — the default stands.
    public Faction Faction { get; set; } = MTile.Faction.Player1;
    // Team for enemy targeting (Plans/FIGHTER_DESIGN_PLAN.md §5.3). Fixed at
    // construction like Faction (Simulation.AddSecondaryPlayer sets it from
    // Teams.ForPlayerIndex), so it carries no snapshot slot. Stamped on the entities
    // this player's actions spawn.
    public int Team { get; set; } = Teams.Player;

    // Combat stats. Mass divides incoming knockback impulses (heavier = less yeet).
    //
    // MaxHealth is the pool a hit now comes straight out of (see OnHit): a stock
    // slash is 0.5, so 10 clean connects, a S1→S2→S3 string is 1.5 and a Stalker
    // lunge is 1.0. It was 3 under the escalation model, where direct hits cost no
    // HP at all and the pool only ever drained to crush impacts — 3 was sized for a
    // channel that fired a handful of times per life. A pool that every hit bites
    // has to be deeper to leave room for a fight, hence 5. Then 4 (2026-12-21,
    // Plans/PVP_IDEAS.md): a smaller pool, refilled by absorbing blocks (AbsorbAction).
    public float   MaxHealth = 4f;
    // Real health: what a hit comes off and what a KO is judged on. Any drop, whoever wrote
    // it, breaks off a heal under way (AbsorbAction reads _lastDamageFrame).
    public float   Health
    {
        get => _health;
        set
        {
            if (value < _health) _lastDamageFrame = _frame;
            _health = value;
        }
    }
    private float _health;
    public float   Mass      = 2.5f;
    // Spawn protection only (COMBAT_FEEL_PLAN Phase 1). The old post-HIT invuln is
    // gone — it outlasted hitstun, which made follow-up hits (strings, juggles)
    // mathematically impossible. Single-attack multi-frame is already handled by
    // the (HitId, Target) dedupe in CombatSystem; stacked-attacker burst damage is
    // now a legitimate combo. Respawn still grants this window so a fresh spawn
    // isn't hit on frame one.
    private const float HitInvulnDuration = 0.4f;
    private float _hitInvulnRemaining;

    // Crush-damage tuning. Reads PhysicsBody.LastCrushImpulse — the hard-stop Δv the
    // body absorbed in collision resolution last step, summed over the step's hits and
    // with the share cushioned by tiles the impact broke taken out (see PhysicsWorld.
    // RecordImpulse). Below the threshold normal landings and casual wall-bumps are
    // free; above it the excess scales into HP damage and also routes through
    // Combat.OnHitRegistered so hitstun / stun gates kick in (a hard fall briefly locks
    // jump even though no attack hit). Separate from _hitInvulnRemaining: a slash-then-
    // thrown-into-wall combo should land both the slash damage AND the crush damage,
    // not one or the other. _lastCrushFrame is the cross-event cooldown that prevents
    // the same wall-slam being charged twice.
    //
    // Sized so a plain ~20-tile drop (no fast-fall) onto unbreakable ground bites,
    // and the player's own jumps don't (measured at FixedDt, crush Δv on Hardened):
    //   * Double-jump apex height (~10 tiles) lands at ≈ 367 — free
    //   * 20-tile drop ≈ 430-475 (tile-seam landings read low) → ≈ 0.1-0.2 HP
    //   * 40-tile drop ≈ 650 → ≈ 0.6 HP; terminal (~1000) → ≈ 1.4 HP
    //   * Fast-fall (Down held) 20 tiles ≈ 790 → ≈ 1 HP
    // Breakable ground cushions in proportion to what it loses: sand saturates near
    // 750 however fast you arrive, dirt and stone take a slice off, Hardened none.
    // Was 700 / 0.003, which no pure fall short of ~47 tiles could reach.

    // Armored hits are damped, not no-sold: the body still visibly reacts so a
    // tanked hit reads as armor, not a whiff (HIT_AIRLOCK_PLAN open q. 3 —
    // knockback scaling chosen over the binary no-sell).
    private const float ArmorKnockbackScale = 0.3f;

    private const float CrushImpulseThreshold = 400f;
    private const float CrushDamagePerImpulse = 0.0025f;
    private const float CrushCooldownSeconds  = 0.2f;   // ≈ the original 6 frames at 30 fps
    // Wall-slam stun (todo F/G, 2026-11-05). A crush that follows a HIT - the body is
    // launched or in combat hitstun when it meets the surface - stuns briefly above this
    // absorbed dv, whether or not it crosses the damage line: that is the bounce-punish
    // window after a throw or a stab into a wall. A self-inflicted fall never stuns,
    // however hard (HP + the short hitstun only). Sized under a stab's slam (~279 px/s
    // applied, ~235 absorbed after a screen of drag, ~225 on a grounded victim) and well
    // over a slash's push (75-130 px/s), so launchers earn it and pokes don't.
    private const float CrushStunImpulse  = 200f;
    // A HELD body's slam line (= GrabAction.SlamReleaseImpulse, the body's bounce threshold):
    // the hold releases, the body bounces, and this stuns it for the follow-up.
    private const float HeldSlamImpulse    = 300f;
    private const float CrushStunSeconds  = 0.2f;    // 12f (was 0.33 = ~20f, cut ~40% 2026-12-15): a punish window, not the combat stun
    // Sprout crush (a growing block wedged us against terrain, so physics destroyed it).
    // Flat HP per destroyed cell — one cell costs the same as taking a stock slash,
    // punishing enough that being walled in is a real threat, survivable enough that a
    // single bad sprout is not a death sentence.
    private const float SproutCrushDamage = 0.5f;
    // Impulse magnitude reported to OnHitRegistered for hitstun/stun scaling. A squeeze
    // has no real |vnRel| to report, so this stands in for "how hard that felt" — just
    // over CrushImpulseThreshold, so it reads as a solid hit and nothing more.
    private const float SproutCrushImpulseFeel = 750f;
    private int _lastCrushFrame = int.MinValue / 2;
    public  int LastCrushFrame => _lastCrushFrame;
    // Wall-pin crush (todo #2): an avalanche drove us into a wall/roof — a growing
    // wave sprout pushing on one side, a static surface opposing it (PhysicsBody.
    // WavePinned). The solver usually still resolves it (we squeeze out along the free
    // axis, or the face's velocity flings us up the wall), so neither crush path above
    // ever billed it: measured 0 damage in 35 of 36 wall runs. A pin is binary and
    // brief — typically 1–3 frames — so it is billed as one flat lump per pin, sized as
    // three slashes: being caught between an avalanche and a wall is meant to be a
    // real threat. Own cooldown (not _lastCrushFrame): the slam that precedes a pin
    // routinely bills a small impulse crush a frame earlier and must not mask it.
    // Riders (TerrainCarriedState) are exempt for now — riding is off-limits this pass.
    private const float WavePinDamage          = 1.5f;
    private const float WavePinCooldownSeconds = 0.5f;
    private int _lastWavePinFrame = int.MinValue / 2;
    public  int LastWavePinFrame => _lastWavePinFrame;
    // The last frame this player lost HP from ANY source or was hit. Breaks off a heal under
    // way (AbsorbAction). Separate from _lastCrushFrame, which is the
    // crush path's own re-bill cooldown and must not be pushed forward by an
    // ordinary hit.
    private int _lastDamageFrame = int.MinValue / 2;

    // Lava burn hazard (World/Fluids.cs): lava is swimmable like water, but rapidly
    // damages any immersed player. Applied directly (no shield block, no hitstun/hitstop)
    // so guard cannot cheese lava and the player can always swim or jump out.
    public const int   LavaDamageIntervalFrames = 12;     // 5 ticks/s at 60 Hz
    public const float LavaDamagePerTick        = 0.45f;  // 2.25 HP/s (~1.8 s to KO a 4 HP player)
    public const float LavaSubmersionThreshold  = 0.12f;
    private int _lastLavaFrame = -1000;
    public  int LastLavaFrame => _lastLavaFrame;
    // How long this player has been up in the high wind; runs back down out of it.
    // World/HighWind.cs owns it. Snapshotted.
    public  int WindFrames;

    // Healing is AbsorbAction's gulp and nothing else (2026-12-22; there is no regen). This is
    // Health plus what the gulp under way has built up so far. For the health bar: it protects
    // from nothing, so damage and KOs read Health.
    public float PendingHealth
        => Absorbing ? MathF.Min(MaxHealth, Health + MovementConfig.Current.AbsorbHeal * _abilities.Absorb.Fill) : Health;
    // Roughly how long until that heal lands; infinite when none is on its way.
    public float HealSecondsLeft
        => Absorbing ? MovementConfig.Current.AbsorbSeconds * (1f - _abilities.Absorb.Progress) : float.PositiveInfinity;
    private bool Absorbing
        => IsAlive && _abilities.Absorb is { On: true, Gulped: false, Progress: > 0f };
    // The dt this player is being stepped at, captured at the top of Update.
    // OnHit fires from CombatSystem.Apply (after all updates, same frame), so it
    // reads the current frame's value. Not snapshotted — rewritten every Update.
    private float _dt = Simulation.FixedDt;
    public bool IsAlive => Health > 0f;
    public bool IsSpawnProtected => _hitInvulnRemaining > 0f;

    // Defensive hurtbox region for the player's current movement pose. Movement states
    // may shift or reshape the hurtbox relative to the physics polygon (e.g. extending
    // down to standing legs, dropping to match the airborne com offset on jumps, or
    // shifting forward horizontally during a shift-dash) without perturbing terrain
    // collision. Deterministic and sim-only.
    public BoundingBox HurtboxBounds()
    {
        int facing = _abilities.Facing == 0 ? 1 : _abilities.Facing;
        return _currentState != null
            ? _currentState.HurtboxBounds(Body, facing, in _moveVars)
            : MovementState.DefaultHurtboxBounds(Body);
    }

    // Suppressed when dead or during spawn invuln so CombatSystem doesn't consider
    // hits on a corpse or during the recovery window.
    public void PublishHurtboxes(HurtboxWorld world)
    {
        if (!IsAlive || _hitInvulnRemaining > 0f) return;
        world.Publish(new Hurtbox(HurtboxBounds(), Faction, Id, helpless: _abilities.Combat.Helpless));
    }

    public Vector2 OnHit(in Hitbox hit, in Hurtbox myHurtbox)
    {
        // Dead, spawn-protected, or tech i-frames: no-op incoming hits. Guards late-step
        // systems (spikes/crystals) that walk the frame-start hurtbox list after a mid-step
        // respawn, as well as multi-hit frames after lethal damage.
        if (!IsAlive || _hitInvulnRemaining > 0f || _abilities.Combat.IsInvulnerable(_frame))
            return hit.KnockbackImpulse;

        // Instant-kill hazards (e.g. explosive bird_cliff DiveBirds): bypass block/knockback
        // and KO the player outright (respawn i-frames already suppress PublishHurtboxes,
        // and timed Blade slashes beat the swoop in CombatSystem.ResolveClanks).
        if (hit.InstantKill)
        {
            float lethal = MathF.Max(Health, hit.BodyDamage);
            Health = 0f;
            _abilities.Combat.AddDamage(lethal);
            _lastDamageFrame = _frame;
            return Vector2.Zero;
        }

        // Guard — timing-based (CombatState.ResolveGuard). A hit inside the aimed cone arriving
        // inside the window right after the stance came up is absorbed completely: no
        // damage, no knockback, no hitstun, and a weak one also charges GuardRetaliate.
        // Anything later leaks through — harder the longer the button has been held —
        // and breaks the guard on the way in. `guard` scales the percent and the
        // knockback below; it is (1, 1) when the guard wasn't involved.
        var guard = _abilities.Combat.ResolveGuard(hit.KnockbackImpulse, hit.BodyDamage,
                                                   _abilities.Facing, _frame, _dt, hit.GuardHolds);
        if (guard.Absorbed)
        {
            float parryDv = HitResolver.Resolve(in hit, Mass, Body.Velocity).TargetDeltaV.Length();
            GuardStoppedHit(in hit, CombatState.GuardParryHitstopSeconds,
                            CombatState.GuardParryPushbackVictim, parryDv, isParry: true);
            return hit.KnockbackImpulse;
        }

        // Struggle / grab-break (COMBAT_FEEL_PLAN Phase 6). A grabbed victim's exempt
        // slash erodes THIS player's grab strength instead of dealing knockback/percent/
        // hitstun — so struggling wears the hold down without ever stunning the grabber
        // (a stun would let the victim trade out of every grab, which broke balance).
        // GrabAction.CheckConditions drops the hold once GrabStrength hits 0.
        if (hit.GrabStrengthDamage > 0f)
        {
            _abilities.Combat.ErodeGrab(hit.GrabStrengthDamage);
            return hit.KnockbackImpulse;
        }

        // A landed hit costs HP, directly and immediately — the same rule Entity.OnHit
        // has always applied, so a player and a creature read the same hitbox the same
        // way. BodyDamage is Damage for almost every attack; the handful that have to
        // carve stone to do their job declare a separate, smaller body number (see
        // Hitbox.BodyDamage).
        //
        // This replaced the escalation model (COMBAT_FEEL_PLAN Phase 5), in which a
        // direct hit chipped no HP at all: it raised a monotonic percent, the percent
        // scaled knockback, and HP only came off when the resulting launch slammed you
        // into terrain. The indirection cost more than it bought — a clean hit read as
        // nothing happening, and the knockback multiplier (2.5× at 100%) made the whole
        // game feel like it was made of beach balls. Crush damage survives as its own
        // channel below; it just isn't the only way to lose HP any more.
        float hpLoss = hit.BodyDamage * guard.DamageScale;
        Health -= hpLoss;
        _abilities.Combat.AddDamage(hpLoss);
        _lastDamageFrame = _frame;
        var res = HitResolver.Resolve(in hit, Mass, Body.Velocity);
        // A held block: chip is paid above; a small shove, and nothing else registers -
        // no hitstun, no stun, no flinch, the guard stays up (CombatState.ResolveGuard).
        if (guard.Blocked)
        {
            // Over the ordinary hold line only a Hitbox.GuardHolds hit gets here (Slash 3, a big
            // clod). It spends itself on the shield: nobody is shoved out of the follow-up's
            // reach, and the attacker's jump/dash lock is the long one.
            bool heavyHeld = hit.BodyDamage > CombatState.GuardHoldMaxDamage;
            if (!heavyHeld)
                AddKnockback(res.TargetDeltaV * guard.KnockbackScale * MovementConfig.Current.KnockbackSpeedScale);
            GuardStoppedHit(in hit, CombatState.GuardBlockHitstopSeconds,
                            CombatState.GuardBlockPushbackVictim, res.TargetDeltaV.Length(), isParry: false, heavyHeld);
            return res.Impulse;
        }
        // How hard this hit actually moves us, px/s — what armor, stun and hitstun read.
        // Thresholds read the attack's full dv; only the applied velocity is slowed
        // (MovementConfig.KnockbackSpeedScale, the todo #9 slowdown).
        float dv = res.TargetDeltaV.Length();
        float kbScale = MovementConfig.Current.KnockbackSpeedScale;

        // Superarmor (Plans/HIT_AIRLOCK_PLAN.md §4): the live action may tank
        // hits below its armor threshold. HP still deducted above (armor takes
        // the damage), attacker recoil unchanged, knockback is scaled way down,
        // and the hit never registers hitstun/flinch (LastHitFrame stays untouched).
        // Stamp LastArmorHitFrame/Dir + a brief 2f symmetric micro-freeze so tanked
        // blows give crisp feedback without ever evicting the armored action.
        float armor = _currentAction?.ArmorProfile(in _actionVars) ?? 0f;
        if (armor > 0f && dv < armor)
        {
            AddKnockback(res.TargetDeltaV * ArmorKnockbackScale * guard.KnockbackScale * kbScale);
            _abilities.Combat.LastArmorHitFrame = _frame;
            _abilities.Combat.LastArmorHitDir = res.TargetDeltaV.LengthSquared() > 1e-4f
                ? Vector2.Normalize(res.TargetDeltaV)
                : hit.StrikeDir.LengthSquared() > 1e-4f
                    ? Vector2.Normalize(hit.StrikeDir)
                    : hit.KnockbackImpulse.LengthSquared() > 1e-4f
                        ? Vector2.Normalize(hit.KnockbackImpulse)
                        : Vector2.Zero;
            _abilities.Combat.ApplyHitstop(_frame, CombatState.ArmorHitstopSeconds, _dt);
            _abilities.Condition.ShiftExpiries(_abilities.Combat.TakeHitstopShift());
            CombatSystem?.NotifyArmorHit(in hit, CombatState.ArmorHitstopSeconds);
            return res.Impulse;
        }

        // Scaled here rather than through HitResolver's `scale` because that also feeds
        // Collision mode's MinLaunch floor, which would hand back most of the knockback
        // a leaky guard just ate.
        var applied = res.TargetDeltaV * guard.KnockbackScale * kbScale;
        // No grounded reduction (todo K3 removed 2026-11-13): a standing victim used to
        // take 0.8x horizontally and 0.5x upward, which made a launcher from below barely
        // lift them. A grounded and an airborne victim now take the same velocity.
        if (hit.Stick == StickPhase.Hold)
        {
            // Sticky contact: caught, not knocked away. Everything else about the hit
            // (damage above, hitstun / hitstop below, the armor gate) read the collision
            // as usual; only the velocity differs. OnStuck carries us from here.
            AddKnockback(HitResolver.Stick(in hit, Mass, KnockbackVelocity));
            _abilities.Combat.StuckHitId = hit.HitId;
        }
        else if (hit.LaunchDecay > 0f) Launch(applied, in hit);
        else                           AddKnockback(applied);

        // For render-only cosmetics (directional knockback cue, weapon flash) that
        // want more than LastHitImpulse's magnitude. Falls back to the hit's launch
        // axis when the resolved knockback was ~zero (e.g. a heavy target barely
        // budged) so the cue still has a direction to draw.
        _abilities.Combat.LastHitDir = res.TargetDeltaV.LengthSquared() > 1e-4f
            ? Vector2.Normalize(res.TargetDeltaV)
            : hit.StrikeDir;

        // Register the hit for hitstun (every hit) + the stun-threshold check.
        // HitResult.Strength is the impulse magnitude (Impulse mode) or the closing
        // speed (Collision mode) — pre-mass either way, so strength reads consistently
        // across masses. Hold-slashes still carry an explicit HitstunSecondsOverride.
        // Strength rides the same knockback share: it IS the knockback magnitude
        // (pre-mass), so leaving it whole while halving the actual velocity change
        // would stun the victim as if nothing had been blocked.
        // Stun is declared by the attack (Hitbox.StunSeconds) - player, creature and
        // projectile alike (the creature sites were audited 2026-11-24; the ones whose
        // impulse is spec data ask CombatState.CreatureStunFor at publish). A leaky
        // guard does not cancel a declared stun.
        // Environmental hazard ticks (spikes, crystal shards: Source == EntityId.None)
        // never freeze the player unless an explicit override/sweetSpot is declared.
        float hitstopSeconds = hit.Source.IsNone && hit.HitstopSecondsOverride < 0f && !hit.SweetSpot
            ? 0f
            : CombatState.HitstopSecondsForHit(in hit);
        _abilities.Combat.OnHitRegistered(_frame, dv * guard.KnockbackScale, _dt,
                                          hit.HitstunSecondsOverride,
                                          hitstopStrength: HitResolver.ImpactStrength(res.Impulse),
                                          stunSeconds: hit.StunSeconds,
                                          chains: !hit.Source.IsNone,
                                          hitstopSecondsOverride: hitstopSeconds,
                                          sweetSpot: hit.SweetSpot);
        // Hitstop is frame-neutral: the freeze also pushes this player's own recovery /
        // combo stamps out, as it did the hitstun window inside ApplyHitstop.
        _abilities.Condition.ShiftExpiries(_abilities.Combat.TakeHitstopShift());
        return res.Impulse;
    }

    // A guard stopped this hit (held block or perfect parry): freeze both players for
    // `seconds` (frame-neutral), keep the blocker stable/slightly bumped, and bounce the
    // attacker off the shield along the hit/shield deflection angle via OnGuardStopped.
    // Nothing registers as a hit: no hitstun, no LastHitFrame, so no flinch on either side.
    private void GuardStoppedHit(in Hitbox hit, float seconds, float victimPush,
                                 float hitKnockbackDv, bool isParry, bool heavyHeld = false)
    {
        var incomingHitDir = hit.StrikeDir.LengthSquared() > 1e-6f
            ? hit.StrikeDir
            : hit.KnockbackImpulse;
        var shieldNormal = _abilities.Combat.GuardDir.LengthSquared() > 1e-6f
            ? _abilities.Combat.GuardDir
            : new Vector2(_abilities.Facing == 0 ? 1 : _abilities.Facing, 0f);

        // Defender half: optional push + slide + hitstop, never jump-locked.
        var pushDir = incomingHitDir.LengthSquared() > 1e-6f
            ? Vector2.Normalize(incomingHitDir)
            : -Vector2.Normalize(shieldNormal);
        if (victimPush > 0f) AddKnockback(pushDir * victimPush);
        _abilities.Combat.BeginSlide(_frame, _dt);
        if (seconds > 0f)
        {
            _abilities.Combat.ApplyHitstop(_frame, seconds, _dt);
            _abilities.Condition.ShiftExpiries(_abilities.Combat.TakeHitstopShift());
        }

        // Attacker half: halt momentum into the shield, fast-decay bounce, temporary jump lock.
        CombatSystem?.NotifyAttackerGuardStopped(in hit, incomingHitDir, shieldNormal,
                                                 hitKnockbackDv, seconds, isParry, heavyHeld);
    }

    // A clod this player pulled just left their hand (LobbedAreaProjectile.TellThrower).
    public void OnClodThrown(int hitId)
        => _abilities.Condition.StampClodThrown(
            hitId, SimFrames.FromSeconds(MovementConfig.Current.GrabRepeatSeconds, _dt), _frame);

    // Attacker side of a guarded exchange (IHittable): halt velocity into the shield, apply
    // a fast-decay Launch along the deflection angle (without setting CombatState.Launched so
    // the attacker stays grabbable), lock Jump/Dash for the recoil window without stunning,
    // and match the defender's hitstop freeze.
    public void OnGuardStopped(Vector2 incomingHitDir, Vector2 shieldNormal, float hitKnockbackDv,
                               float hitstopSeconds, bool isParry, bool heavyHeld)
    {
        bool grounded = IsGrounded
                     || (_currentState?.GroundedForActions == true)
                     || (_currentState is FallingState && _actionVars.IsGrounded && MathF.Abs(Body.Velocity.Y) <= 90f);
        var bounceDir = CombatState.ComputeGuardBounceDir(incomingHitDir, shieldNormal, grounded);
        var (speed, decay, lockSeconds) = CombatState.GuardBounceParams(hitKnockbackDv, isParry, grounded, heavyHeld);

        var c = _abilities.Combat;
        ref var vel = ref (c.HoldingBody ? ref c.HeldVelocity : ref Body.Velocity);

        // Guarantee forward/inward momentum into the shield is halted before applying recoil.
        if (grounded)
        {
            if (vel.X * bounceDir.X < 0f) vel.X = 0f;
        }
        else
        {
            var n = shieldNormal.LengthSquared() > 1e-6f ? Vector2.Normalize(shieldNormal) : bounceDir;
            float inward = Vector2.Dot(vel, n);
            if (inward < 0f) vel -= inward * n;
            // Damp leftover tangential entry drift so the shield-deflection trajectory reads cleanly.
            vel *= 0.35f;
        }

        // Fast-decay Launch without setting CombatState.Launched (keeps Helpless = false so
        // shield-grab can still latch on any frame, and keeps attacks/chains unobstructed).
        LaunchSystem.Hit(Body, ref vel, bounceDir * speed, decay, impactMass: 1f, bounce: 0f);

        // The slide mutes friction, so it must not grow with a held heavy's long lock: that would
        // carry the attacker out of the reach the short bounce leaves them in.
        c.BeginSlide(_frame, _dt, heavyHeld ? CombatState.GuardRecoilMinLockSeconds : lockSeconds);
        c.BeginGuardRecoil(_frame, lockSeconds, _dt);
        // Before the freeze below, which pushes the stamp out with everything else.
        if (isParry)
            _abilities.Condition.StampParried(SimFrames.FromSeconds(CombatState.ParriedRecoverySeconds, _dt), _frame);
        if (hitstopSeconds > 0f)
        {
            c.ApplyHitstop(_frame, hitstopSeconds, _dt);
            _abilities.Condition.ShiftExpiries(c.TakeHitstopShift());
        }
    }

    // Called on Health <= 0 (or stage reset) to reset cleanly to a fresh life.
    // Clears all per-life combat disadvantage, active actions/holds, buffered intents,
    // movement contacts, and launch state so nothing from the previous life leaks across a KO.
    public void Respawn(Vector2 position)
    {
        Body.Position               = position;
        Body.Velocity               = Vector2.Zero;
        Body.AppliedForce           = Vector2.Zero;
        Body.Launch                 = default;
        Body.Frozen                 = false;
        Body.HeldBounce             = 0f;
        Body.LastImpulseMagnitude   = 0f;
        Body.LastCrushImpulse       = 0f;
        Body.LastCrushMovingSurface = false;
        Body.SproutCrushCount       = 0;
        Body.WavePinned             = false;
        Body.Constraints.Clear();

        Health              = MaxHealth;
        _hitInvulnRemaining = HitInvulnDuration;
        _lastDamageFrame    = int.MinValue / 2;
        _lastCrushFrame     = int.MinValue / 2;
        _lastWavePinFrame   = int.MinValue / 2;
        _lastLavaFrame      = -1000;
        WindFrames          = 0;

        _abilities.Combat.ResetForNewLife();
        _abilities.Condition.Reset();
        _abilities.TimeInState              = 0f;
        _abilities.HasDoubleJumped          = false;
        _abilities.HasDashed                = false;
        _abilities.WaterDoubleJumpReadyFrame = 0;
        _abilities.WaterDashReadyFrame      = 0;
        _abilities.ZTrunkJumpReadyFrame     = 0;
        _abilities.ZTrunkSlideFrame         = int.MinValue / 2;
        _abilities.IsLedgeGrabbing          = false;
        _abilities.GrabWallDir              = 0;
        _abilities.DropChainDir             = 0;
        _abilities.FailedLipDir             = 0;
        _abilities.Absorb                   = default;
        _abilities.PassiveAirFrames         = int.MaxValue;

        _currentAction = _nullAction;
        _actionVars    = default;
        _currentState  = _fallingState;
        _moveVars      = default;
        foreach (var st in _stateRegistry) st.ResetTransient(Body);

        _intents.Clear();
        _seedCrouchLatched = false;
    }

    // Hitstop body hold, run by the sim right before the physics step (after
    // CombatSystem.Apply and the force fields, so this frame's knockback is already in
    // Body.Velocity). The first held frame stashes the velocity; every held frame
    // parks the body — zero velocity, gravity cancelled — discarding whatever movement
    // or fields wrote this frame. Update releases the stash (see the Tick call there).
    public void PreStep(Vector2 globalGravity)
    {
        var c = _abilities.Combat;
        Body.Frozen = c.HitstopActive;   // LaunchSystem pauses while the body is held
        // A held body slammed into terrain bounces at the throw's restitution (the hold then
        // releases on the slam - GrabAction - so the bounce is not pulled straight back down).
        Body.HeldBounce = c.GrabbedActive ? MovementConfig.Current.ThrowLaunchBounce : 0f;
        if (!c.HitstopActive) return;
        if (!c.HoldingBody) { c.HeldVelocity = Body.Velocity; c.HoldingBody = true; }
        Body.Velocity     = Vector2.Zero;
        Body.AppliedForce = -globalGravity;
    }

    // A gust of the high wind (HighWind): a shove and a token flinch. Applied here rather
    // than as a hitbox so a shield can't block the weather, or parry it into a counter.
    public void OnWindGust(Vector2 dv, float damage)
    {
        var c = _abilities.Combat;
        if (!IsAlive || _hitInvulnRemaining > 0f || c.IsInvulnerable(_frame)) return;
        Health -= damage;
        c.AddDamage(damage);
        c.OnHitRegistered(_frame, dv.Length(), _dt, hitstunSecondsOverride: HighWind.GustHitstunSeconds,
                          muteControl: false, hitstop: false, chains: false);
        c.LastHitDir = Vector2.Normalize(dv);
        AddKnockback(dv);
    }

    // Knockback lands in the hitstop stash while the body is held, so a second hit
    // during the freeze isn't wiped by the next PreStep.
    // IHittable.OnStuck: the sticky attack we are stuck to still covers us.
    public bool OnStuck(in Hitbox hit, in Hurtbox myHurtbox)
    {
        var c = _abilities.Combat;
        if (c.StuckHitId != hit.HitId || !IsAlive) return false;

        if (hit.Stick == StickPhase.Hold)
        {
            AddKnockback(HitResolver.Stick(in hit, Mass, KnockbackVelocity));
            return false;
        }

        // Release: the throw. A registered hit in every way but damage - launch, hitstun,
        // hitstop, and the LastHitFrame stamp the hit cues and sound key off.
        c.StuckHitId = 0;
        var res = HitResolver.Resolve(in hit, Mass, KnockbackVelocity);
        var applied = res.TargetDeltaV * MovementConfig.Current.KnockbackSpeedScale;
        if (hit.LaunchDecay > 0f) Launch(applied, in hit);
        else                      AddKnockback(applied);
        c.LastHitDir = res.TargetDeltaV.LengthSquared() > 1e-4f
            ? Vector2.Normalize(res.TargetDeltaV)
            : hit.StrikeDir;
        c.OnHitRegistered(_frame, res.TargetDeltaV.Length(), _dt,
                          hit.HitstunSecondsOverride,
                          hitstopStrength: HitResolver.ImpactStrength(res.Impulse),
                          stunSeconds: hit.StunSeconds,
                          hitstopSecondsOverride: CombatState.HitstopSecondsForHit(in hit),
                          sweetSpot: hit.SweetSpot);
        _abilities.Condition.ShiftExpiries(c.TakeHitstopShift());
        return true;
    }

    // The velocity a knockback lands on: the parked one while hitstop holds the body.
    private Vector2 KnockbackVelocity
        => _abilities.Combat.HoldingBody ? _abilities.Combat.HeldVelocity : Body.Velocity;

    private void AddKnockback(Vector2 dv)
    {
        if (_abilities.Combat.HoldingBody) _abilities.Combat.HeldVelocity += dv;
        else                               Body.Velocity += dv;
    }

    // Same routing as AddKnockback, as a decaying launch (Physics/Launch.cs). Armored
    // hits stay plain AddKnockback: a shove through armor is a nudge, not a launch.
    private void Launch(Vector2 dv, in Hitbox hit)
    {
        var c = _abilities.Combat;
        float decay = hit.LaunchDecay * MovementConfig.Current.LaunchDecayScale;
        if (c.HoldingBody) LaunchSystem.Hit(Body, ref c.HeldVelocity, dv, decay, hit.LaunchImpactMass, hit.LaunchBounce);
        else               LaunchSystem.Hit(Body, ref Body.Velocity,  dv, decay, hit.LaunchImpactMass, hit.LaunchBounce);
        c.Launched = true;
    }
    
    private readonly PlayerAbilityState _abilities = new();
    // Read-only view for the HUD (build meters, condition flags). Sim code reaches
    // _abilities directly; this exists so rendering doesn't need a back door.
    public PlayerAbilityState Abilities => _abilities;
    private MovementState _currentState;
    // Plain-data per-activation state for the current movement state (see MovementVars).
    // Lives here (not on the flyweight state instances) so it's a single snapshot unit.
    private MovementVars _moveVars;

    private readonly List<MovementState> _stateRegistry = new();

    // Long-lived per-direction corridor scratch for EnvironmentContext.GetCorridor — pure
    // derived data, fully rewritten by every scan (never snapshot state); pooled here only
    // so the per-frame reflex probe doesn't allocate.
    private readonly Corridor _corridorScratch1      = new(1);
    private readonly Corridor _corridorScratchMinus1 = new(-1);

    // Pooled corrector scratch (BALLISTIC_CORRECTOR_PLAN): predict/rows/solve buffers
    // for the corrector-driven maneuver states. Derived data only — never snapshotted.
    private readonly CorrectorScratch _correctorScratch = new();
    // Pooled per-frame sensing context — reset at the start of every Update.
    private readonly EnvironmentContext _ctx = new();
    // Cached fallback states (avoid per-exit LINQ .First allocations).
    private MovementState _fallingState;
    private ActionState   _nullAction;
    // Render-side access to the corrector's captured trajectories (reference /
    // ballistic / solved). The host sets CaptureTrajectories from its draw flags
    // and reads the buffers after stepping; sim logic never reads them.
    public CorrectorScratch CorrectorDebug => _correctorScratch;
    // What the applied corrector solve exerted THIS step, by channel and by
    // contact tile (CorrectorLedger). Same-step derived data: sim consumers
    // (block-breaking reactions) must read it inside the step that wrote it;
    // never snapshot state.
    public CorrectorLedger ForceLedger => _correctorScratch.Ledger;

    private const int HistorySize = 32;
    private readonly MovementState[] _stateHistory = new MovementState[HistorySize];
    private int _historyHead = 0;
    private readonly Func<int, MovementState> _getState;

    private readonly List<ActionState> _actionRegistry = new();
    private ActionState _currentAction;
    // Plain-data per-activation state for the action FSM — action-side analogue of
    // _moveVars. Passed by ref into the current action's lifecycle, by `in` into its
    // read-only hooks (modifiers/forces/draw). See ActionVars.
    private ActionVars _actionVars;
    private readonly ActionState[] _actionHistory = new ActionState[HistorySize];
    private int _actionHistoryHead = 0;
    private readonly Func<int, ActionState> _getAction;

    // Input-parser + intent buffer: edge-triggered gesture detection feeds an
    // intent queue the action FSM reads from. Replaces the old inline release-detection
    // in SlashAction.
    private readonly InputParser _inputParser = new();
    private readonly IntentBuffer _intents    = new();
    // Monotonic frame counter — used for intent age + ConditionState flag expiry.
    // Distinct from _historyHead (which mods to HistorySize).
    private int _frame;
    public int Frame => _frame;

    // Deterministic HitId source. Defaults to a private allocator (sufficient for
    // solo play / single-player tests); Simulation overrides this with one shared
    // across all players + entities so cross-source ids never collide.
    public HitIdAllocator HitIds { get; set; } = new();

    // The sim's CombatSystem, used by actions to read per-frame recoil tallies
    // populated in CombatSystem.Apply (Newton's-third-law back-impulse on hits).
    // Null in headless tests that don't drive combat; ApplyActionForces hooks
    // guard accordingly.
    public CombatSystem CombatSystem { get; set; }

    // Player-local block selection, driven by this player's own input (1-4 keys).
    // Formerly a global static. Read by the placement actions via EnvironmentContext and
    // by the HUD. The P planner-mode toggle that used to live alongside it is gone —
    // placement is ball-based only now, so there is nothing to switch between.
    private TileType _activeBlockType = TileType.Dirt;
    // Settable so Simulation can seed the initial selection from GameConfig;
    // thereafter it's driven by this player's own input each frame. Non-placeable
    // materials are refused here rather than at each placement verb: build, paint,
    // mass deposit and the eruption ball all read this one field, so this is the single
    // choke point that keeps a GameConfig typo ("StartingBlockType": "Hardened") from
    // handing the player bedrock. Snapshot restore writes the field directly, as it must.
    public TileType ActiveBlockType
    {
        get => _activeBlockType;
        set { if (TileTypes.IsPlaceable(value)) _activeBlockType = value; }
    }

    // Spikes are a material (block picker key 5, TileType.Spike): the RMB build gestures
    // lay spike tiles, and a charged release launches the crystal wave.
    public bool SpikesSelected => _activeBlockType == TileType.Spike;

    // The seed bar (Plans/PLANT_SEEDS_PLAN.md §3). F (press edge) flips the number row
    // between the block bar and the seed bar; on the seed bar 1-5 pick a SeedKind and the
    // place gesture plants it (BlockPlaceAction's seed mode). Each bar remembers its own
    // selection across swaps. Player-local, driven by this player's own input, snapshotted
    // beside _activeBlockType.
    private bool     _seedBarActive;
    private SeedKind _selectedSeed = SeedKind.Spitter;
    // The seed crouch (one-input planting): an RMB press on the seed bar, on the feet, latches
    // the cursor cell; while the hold lasts and that cell stays legal from a crouch, this
    // player asks movement to crouch (EnvironmentContext.SeedCrouch) without Down. Any frame
    // the request fails (released, airborne, hit, out of reach, planted — the cell is then
    // occupied) drops the latch for the rest of the hold, so a finished or cancelled channel
    // never leaves the player pinned low. Input interpretation, snapshotted in PlayerData.
    private bool     _seedCrouchLatched;
    private Point    _seedCrouchCell;
    public  bool     SeedCrouchActive { get; private set; }
    public bool SeedBarActive
    {
        get => _seedBarActive;
        set => _seedBarActive = value;
    }
    public SeedKind SelectedSeed
    {
        get => _selectedSeed;
        set { if (value >= SeedKind.Spitter && value <= SeedKind.BlockEater) _selectedSeed = value; }
    }

    public MovementState GetPreviousState(int framesBack)
    {
        if ((uint)framesBack >= HistorySize) return null;
        return _stateHistory[(_historyHead - framesBack + HistorySize) % HistorySize];
    }

    public ActionState GetPreviousAction(int framesBack)
    {
        if ((uint)framesBack >= HistorySize) return null;
        return _actionHistory[(_actionHistoryHead - framesBack + HistorySize) % HistorySize];
    }

    public PlayerCharacter(Vector2 startPosition)
    {
        Body = new PhysicsBody(CreateBodyPolygon(), startPosition);
        // Landing impact damage. PhysicsWorld dispatches this whenever a body
        // hits a surface (chunk OR floating-surface constraint) with vnRel < 0
        // and Impact != null. Tuning rationale:
        //   - Threshold 700: a 5-block fall (v ≈ 310 px/s) reaches impulse 775
        //     and just barely chips tiles; a 1-2 block jump (v ≈ 150-200) sits
        //     well under, so normal play doesn't damage terrain.
        //   - Mass 2.5 matches the combat-knockback Mass, so the player's
        //     "weight" reads consistently between knockback and impact.
        //   - DamagePerUnitImpulse 0.04: a 10-block plunge (v ≈ 440) does
        //     ~16 dmg spread across 2-3 cells under the body → ~5 each, which
        //     breaks Sand (max HP ~1) and cracks Dirt. Diving from very tall
        //     heights cracks Stone.
        // Slamming horizontally into walls at high speed also chips them
        // (running max ~100 px/s stays safe; bouncing > 280 px/s starts chipping).
        // Tuning lives in impact_profiles.json under the "player" key —
        // see Physics/ImpactProfiles.cs for defaults + load semantics.
        Body.Impact = ImpactProfiles.Build(ImpactProfiles.Player);
        Body.FluidResponse = FluidResponse.Character;
        Sprite = Sprites.Player(Radius);
        Health = MaxHealth;
        _getState  = GetPreviousState;
        _getAction = GetPreviousAction;

        // Order in the registry only matters as a tiebreaker between equal-passive
        // candidates; preconditions + ConditionState gates do the real selection work.
        // Listed roughly low-to-high priority for readability.
        _actionRegistry.Add(new NullAction());        // 0/0
        _actionRegistry.Add(new RecoveryAction());    // 10/45  — countdown + wind-up airlock (absorbed ReadyAction)
        _actionRegistry.Add(new GroundSlash1());      // 30/30
        _actionRegistry.Add(new CrouchSlash());       // 30/32  — crouch-only, no combo
        _actionRegistry.Add(new AirSlash1());         // 30/30
        _actionRegistry.Add(new StabAction());        // 30/30
        _actionRegistry.Add(new PulseAction());       // 30/30  — Circle gesture
        _actionRegistry.Add(new BurstAction());       // 30/30  — RMB during a Ready wind-up
        _actionRegistry.Add(new BlockPaintAction());     // 8/10   — plain RMB: paint outside solid, charge inside;
                                                         //          fast release with banked charge erupts (Exit)
        _actionRegistry.Add(new BlockPlaceAction());     // 8/10   — Shift+RMB single-block placement
        _actionRegistry.Add(new GroundSlash2());      // 30/50  — combo (Slash2Ready gated)
        _actionRegistry.Add(new GroundSlash3());      // 30/50  — combo
        _actionRegistry.Add(new AirSlash2());         // 30/50  — combo
        _actionRegistry.Add(new AirTurnSlash());      // 30/35  — air backward-click turnaround
        _actionRegistry.Add(new DownAirSlash());      // 30/52  — air click in the bottom sextant → pogo chop
        _actionRegistry.Add(new AirWhipKick());       // 30/35  — air backward-swipe whip kick
        _actionRegistry.Add(new AirHammerAction());   // 30/36  — air down-swipe → two-fisted hammer
        _actionRegistry.Add(new UpSwipeAction());     // 30/37  — swipe within 30° of up (ground/air) → two-fist up-snap (replaced the up-stab)
        _actionRegistry.Add(new BackSwipeAction());   // 30/36  — ground swipe behind facing → turn-round two-fist snap
        _actionRegistry.Add(new GuardAction());       // 35/40  — Shift held on the ground, parry posture (facing locked, slow walk)
        _actionRegistry.Add(new DashSlash());         // 30/53  — LMB press during a dash (Shift or not) → fast cut, long end-lag
        _actionRegistry.Add(new GuardRetaliateAction()); // 30/55 — click during GuardCharged
        // LobbedAreaAction (Shift+RMB charge) deactivated in COMBAT_FEEL_PLAN Phase 6
        // when Grab took that binding. Grab has since moved to Shift+LMB, so Shift+RMB
        // is free again — re-add the line to restore the ranged eruption. (Its
        // projectile is still live: BlockGrabAction throws one.)
        _actionRegistry.Add(new BlockGrabAction());      // 46/46 — Shift+LMB on terrain → drag-rip → orb → throw
        _actionRegistry.Add(new TntSummonAction());      // 42/46 — RMB held + LMB in open air → charge & toss TNT
        _actionRegistry.Add(new GrabAction());           // 48/48 — Shift+LMB hold on a victim → grab → throw
        _actionRegistry.Add(new GrabbedSlash());         // 36/36 — struggle (exempt while grabbed)
        _actionRegistry.Add(new EnterDoorAction());      // 30/20 — Up pressed standing in a StagePortal → step in, then travel
        _actionRegistry.Add(new AbsorbAction());         // 5/5   — hurt + Down held, still → absorb blocks, heal
        _nullAction    = _actionRegistry[0];
        _currentAction = _nullAction;

        _stateRegistry.Add(new FallingState());
        _stateRegistry.Add(new StunnedState());
        _stateRegistry.Add(new TumbleState());
        _stateRegistry.Add(new GrabbedState());
        _stateRegistry.Add(new StandingState());
        _stateRegistry.Add(new CrouchedState());
        _stateRegistry.Add(new SwimmingState());
        _stateRegistry.Add(new WaterJumpState());
        _stateRegistry.Add(new TerrainCarriedState());
        _stateRegistry.Add(new JumpingState());
        _stateRegistry.Add(new RunningJumpState());
        _stateRegistry.Add(new DoubleJumpingState());
        _stateRegistry.Add(new WallSlidingState(1));
        _stateRegistry.Add(new WallSlidingState(-1));
        _stateRegistry.Add(new WallJumpingState(1));
        _stateRegistry.Add(new WallJumpingState(-1));
        _stateRegistry.Add(new CoveredJumpState());
        // Climb family (ClimbStates.cs): Parkour = at-speed 1-block vault,
        // ArcJump = 2-block band, Mantle = slow/flush 1-block. Gated per frame by
        // MovementConfig.CorrectorClimbEnabled (hot-reloadable A/B), so
        // registration is unconditional.
        // Before the vaults: same band, and the tie at a flight's first riser is
        // decided by registration order (MovementPriorities.StairClimb*).
        _stateRegistry.Add(new StairClimbState(1));
        _stateRegistry.Add(new StairClimbState(-1));
        _stateRegistry.Add(new ParkourState(1));
        _stateRegistry.Add(new ParkourState(-1));
        _stateRegistry.Add(new ArcJumpState(1));
        _stateRegistry.Add(new ArcJumpState(-1));
        _stateRegistry.Add(new MantleState(1));
        _stateRegistry.Add(new MantleState(-1));
        _stateRegistry.Add(new DropdownState());
        _stateRegistry.Add(new LedgeGrabState(1));
        _stateRegistry.Add(new LedgeGrabState(-1));
        _stateRegistry.Add(new LedgePullState(1));
        _stateRegistry.Add(new LedgePullState(-1));
        _stateRegistry.Add(new LedgeJumpState(1));
        _stateRegistry.Add(new LedgeJumpState(-1));
        _stateRegistry.Add(new DashState());   // Shift+Space in the air (or off a jump) → dash toward the cursor
        // Trunks on z = -1 (ZClimbStates.cs). After WallSliding and LedgeJump, so real
        // walls and ledges win equal-Passive ties; last, so older snapshot indices hold.
        _stateRegistry.Add(new ZTrunkSlideState());
        _stateRegistry.Add(new ZTrunkJumpState());
        // Wet wall-slide (SwimmingState.cs): waterfall & submerged-cliff wall-sliding.
        _stateRegistry.Add(new WaterWallSlideState(1));
        _stateRegistry.Add(new WaterWallSlideState(-1));

        _fallingState = _stateRegistry[0];
        _currentState = _fallingState; // falling
    }

    // Corrector stress harness (the "corridor" stage): strip the movement registry
    // down to the two free states, so everything between them — bump hops, head
    // tucks, unsticking — must come from the ambient corrector's applied
    // corrections. No jump, no crouch, no climb family, no ledges. Standing's
    // Update runs the ambient layer (Default policy + Stand fold), so it stays
    // on. Call from a Stage.Populate before the first Step.
    public void RestrictToFallAndStand()
    {
        _stateRegistry.Clear();
        _stateRegistry.Add(new FallingState());
        _stateRegistry.Add(new StandingState());
        _fallingState = _stateRegistry[0];
        _currentState = _fallingState; // falling
    }

    public void Update(Controller controller, ChunkMap chunks, HitboxWorld hitboxes, HurtboxWorld hurtboxes, float dt, IEntitySpawner spawner = null, ForceFieldWorld forceFields = null)
    {
        _frame++;
        _dt = dt;
        if (_hitInvulnRemaining > 0f) _hitInvulnRemaining -= dt;

        // Wall pin — see WavePinDamage. Checked first, on its own cooldown; when it fires
        // it IS the crush for this frame, so it stamps _lastCrushFrame and the smaller
        // impulse/sprout bills below are skipped.
        if (Body.WavePinned && _currentState is not TerrainCarriedState
            && _frame - _lastWavePinFrame >= SimFrames.FromSeconds(WavePinCooldownSeconds, dt))
        {
            Health -= WavePinDamage;
            _abilities.Combat.AddDamage(WavePinDamage);
            _lastDamageFrame = _frame;
            // Terrain that moves INTO you is an attack, not a landing: it stuns (the wave
            // keeps its victim), unlike a self-inflicted fall.
            _abilities.Combat.OnHitRegistered(_frame, SproutCrushImpulseFeel, dt,
                hitstunSecondsOverride: 0.27f, muteControl: false, chains: false,
                stunSeconds: CombatState.DefaultStunSeconds);
            _lastWavePinFrame = _frame;
            _lastCrushFrame   = _frame;
        }

        // Crush damage: turn the previous step's largest |vnRel| into HP loss
        // when it crosses CrushImpulseThreshold. Reads PhysicsBody.LastImpulse
        // Magnitude (written by PhysicsWorld.StepSwept). Routes through
        // OnHitRegistered so a hard fall / wall slam also lights up Hitstun and
        // (if hard enough) Stun — "I just slammed down, give me a sec."
        bool crushBills = Body.LastCrushImpulse > CrushImpulseThreshold;
        // A surface that was MOVING when it hit us (an eruption front, a wave) is terrain
        // attacking us - that crush stuns like a slam after a hit; a stationary floor we
        // fell onto never does. (A snapshotted body flag, not ContactEvents: rollback.)
        // A slam: a body that was flying, in combat hitstun or met by moving terrain, above
        // CrushStunImpulse - or a HELD body driven into the floor hard enough to bill
        // (a hold dragging its victim along the floor presses at ~200 px/s and is not a slam).
        bool slamStuns  = (Body.LastCrushImpulse >= CrushStunImpulse
                           && (_abilities.Combat.Launched || Body.LastCrushMovingSurface
                               || (_abilities.Combat.HitstunActive && _abilities.Combat.HitstunMutesControl)))
                          || (Body.LastCrushImpulse >= HeldSlamImpulse && _abilities.Combat.GrabbedActive);
        // The cooldown is the DAMAGE bill's (a stun-only slam must not eat the bill of the
        // real slam a few frames later - the thrown body's floor hit after a hold's press).
        bool offCooldown = _frame - _lastCrushFrame >= SimFrames.FromSeconds(CrushCooldownSeconds, dt);
        if ((crushBills && offCooldown) || slamStuns)
        {
            if (crushBills && offCooldown)
            {
                float excess = Body.LastCrushImpulse - CrushImpulseThreshold;
                float crushHp = excess * CrushDamagePerImpulse;
                Health -= crushHp;
                _abilities.Combat.AddDamage(crushHp);
                _lastDamageFrame = _frame;
                _lastCrushFrame  = _frame;
            }
            // Short fixed hitstun (the old 8-frames-at-30fps feel) and NO control
            // mute: a hard landing briefly gates jump ("give me a sec") but doesn't
            // turn walking to mush — that treatment is for combat hits. The stun is
            // only for a slam that followed a hit (CrushStunImpulse).
            if (crushBills && offCooldown)
                _abilities.Combat.OnHitRegistered(_frame, Body.LastCrushImpulse, dt,
                    hitstunSecondsOverride: 0.27f, muteControl: false, chains: false);
            // The slam's stun max-merges over the throw's brief one (CombatState.SlamStun).
            if (slamStuns) _abilities.Combat.SlamStun(_frame, CrushStunSeconds, dt);
        }

        // Sprout crush: a block grew into us and the depenetration solver could not push
        // us clear, so PhysicsWorld destroyed it (see CrushOverlappingSprouts). Flat cost
        // per event rather than impulse-scaled — the trigger is binary ("physics gave
        // up"), and a slow squeeze carries almost no |vnRel|, which is exactly why the
        // impulse gate above never fires for it. Shares _lastCrushFrame, so a squeeze and
        // a slam can't both bill you inside the cooldown, and it breaks off a heal under way.
        else if (Body.SproutCrushCount > 0
            && _frame - _lastCrushFrame >= SimFrames.FromSeconds(CrushCooldownSeconds, dt))
        {
            float sproutHp = SproutCrushDamage * Body.SproutCrushCount;
            Health -= sproutHp;
            _abilities.Combat.AddDamage(sproutHp);
            _lastDamageFrame = _frame;
            // Terrain that moves INTO you is an attack, not a landing: it stuns (the wave
            // keeps its victim), unlike a self-inflicted fall.
            _abilities.Combat.OnHitRegistered(_frame, SproutCrushImpulseFeel, dt,
                hitstunSecondsOverride: 0.27f, muteControl: false, chains: false,
                stunSeconds: CombatState.DefaultStunSeconds);
            _lastCrushFrame = _frame;
        }

        // Lava burn: swimmable fluid that rapidly damages immersed players. Applied
        // directly (bypassing shield-guard and without hitstun/hitstop) so the player
        // can never cheese lava with guard and is never stun-locked from swimming out.
        if (IsAlive && chunks != null && _frame - _lastLavaFrame >= LavaDamageIntervalFrames)
        {
            var lavaSample = FluidForces.Sample(Body, chunks);
            if (lavaSample.LavaSubmersion >= LavaSubmersionThreshold)
            {
                Health = MathF.Max(0f, Health - LavaDamagePerTick);
                _abilities.Combat.AddDamage(LavaDamagePerTick);
                _abilities.Combat.LastHitFrame       = _frame;
                _abilities.Combat.LastHitDir         = -Vector2.UnitY;
                _abilities.Combat.LastHitImpulse     = 40f;
                _abilities.Combat.LastHitStopSeconds = 0f;
                _abilities.Combat.LastHitWasSweet    = false;
                _lastDamageFrame = _frame;
                _lastLavaFrame   = _frame;
            }
        }

        var input = controller.Current;
        var prev  = controller.GetPrevious(1);

        // Block-picker selection from this player's own input. Number keys are
        // level-triggered (re-assign harmlessly). Formerly interpreted in
        // Game1/Simulation against a global static — now player-local and
        // rollback-deterministic. (The P planner toggle that lived here is gone.)
        // F (press edge) swaps the number row between the block bar and the seed bar.
        // Edge from the controller ring, like Space: a held F toggles once.
        if (input.F && !prev.F) _seedBarActive = !_seedBarActive;
        if (_seedBarActive)
        {
            if (input.Num1) _selectedSeed = SeedKind.Spitter;
            if (input.Num2) _selectedSeed = SeedKind.Snapper;
            if (input.Num3) _selectedSeed = SeedKind.Thorns;
            if (input.Num4) _selectedSeed = SeedKind.SiegePod;
            if (input.Num5) _selectedSeed = SeedKind.BlockEater;
        }
        else
        {
            if (input.Num1) _activeBlockType = TileType.Stone;
            if (input.Num2) _activeBlockType = TileType.Dirt;
            if (input.Num3) _activeBlockType = TileType.Sand;
            if (input.Num4) _activeBlockType = TileType.Foam;
            if (input.Num5) _activeBlockType = TileType.Spike;
        }

        SeedCrouchActive = SeedCrouchRequested(input, prev, chunks, spawner);

        _abilities.JumpJustPressed  = input.Space && !prev.Space;
        _abilities.UpJustPressed    = input.Up    && !prev.Up;
        _abilities.DownJustPressed  = input.Down  && !prev.Down;
        if (!input.Down) _abilities.Absorb.Spent = false;
        // Doorway handshake (StagePortal / EnterDoorAction): age the door's "you are in me"
        // mark, and drop a completed entry no door claimed last step.
        if (_abilities.DoorwayFrames > 0) _abilities.DoorwayFrames--;
        _abilities.DoorEntered = false;
        // A failed climb's lip stays refused only while the same direction is held.
        if (_abilities.FailedLipDir != 0
            && (_abilities.FailedLipDir == 1 ? !input.Right : !input.Left))
            _abilities.FailedLipDir = 0;

        // Expire combo / recovery flags whose window closed since last frame.
        _abilities.Condition.Tick(_frame);
        // The clod we threw hit somebody last frame: no wait before the next block grab.
        // (A guarded clod isn't in this inbox - CombatSystem doesn't credit stopped hits.)
        if (_abilities.Condition.ThrownClodHitId != 0
            && CombatSystem?.PeekHits(_abilities.Condition.ThrownClodHitId) > 0)
            _abilities.Condition.EndClodWait(_frame);
        // Expire hitstun / stun whose window closed.
        _abilities.Combat.Tick(_frame, guardHeld: input.Shift, dt);
        // A launch is over once the hit's velocity share has bled out (Physics/Launch.cs),
        // airborne or not (2026-11-06: no longer sticky until landing - a long fall after
        // the launch is spent is just a fall: tumble, grab immunity and the slam stun end
        // with it). Not while hitstop holds the body with the launch parked in the stash.
        // A throw has no Body.Launch (the grab field flings it), so a thrown victim stays
        // launched for the throw's hitstun instead - Thrown clears when that lapses.
        if (_abilities.Combat.Launched && !_abilities.Combat.HitstopActive && !Body.Launch.Active
            && !_abilities.Combat.Thrown)
            _abilities.Combat.Launched = false;
        // Re-read every frame so movement_config hot-reload retunes it live.
        Body.QuadraticDrag = MovementConfig.Current.QuadraticAirDrag;
        // Hitstop just ended: hand back the velocity PreStep parked, before movement
        // runs, so this frame's states see the knockback they're about to carry.
        if (_abilities.Combat.HoldingBody && !_abilities.Combat.HitstopActive)
        {
            Body.Velocity += _abilities.Combat.HeldVelocity;
            _abilities.Combat.HeldVelocity = Vector2.Zero;
            _abilities.Combat.HoldingBody  = false;
        }

        // Hitstop (Plans/HIT_FEEL_PLAN.md phase 1): freeze the CURRENT ACTION's
        // progression for a few frames after a landed combat hit — no new hitboxes,
        // no ApplyActionForces recoil/lunge, guarded at those two call sites below.
        // Deliberately NOT a blanket skip of this method:
        //   - Movement state selection/Update (incl. TumbleState's tech-window check,
        //     TumbleTechTests) must keep running every frame regardless — movement
        //     must not read action state (CLAUDE.md), so it can't be affected by an
        //     action-side freeze anyway, and gating it here broke tech resolution
        //     under sustained hits.
        //   - Action FSM SELECTION (incl. RecoveryAction's flinch eviction of a
        //     mid-swing attack, HitEvictionTests) must also keep running every frame,
        //     hitstop or not, or a fresh hit could never interrupt what it just hit —
        //     only the chosen action's Update/ApplyActionForces freeze, not selection.
        // The BODY is frozen separately, by PreStep just before the physics step.
        bool hitstopFrozen = _abilities.Combat.HitstopActive;

        // Edge-detect input gestures and enqueue intents. Done BEFORE the FSMs so
        // freshly-released clicks are visible to action preconditions this frame.
        // Gestures are measured relative to the body so camera follow (player motion)
        // doesn't read as cursor motion.
        _inputParser.Detect(controller, _intents, _frame, dt, Body.Position);

        // Per-tick corrector trajectory captures expire every frame — the overlay
        // only ever shows what THIS timestep computed (see CorrectorScratch).
        _correctorScratch.BeginFrame();

        var ctx = _ctx;
        ctx.ResetCaches();
        ctx.Input                = input;
        ctx.Controller           = controller;
        ctx.PreviousState        = _getState;
        ctx.PreviousAction       = _getAction;
        ctx.Chunks               = chunks;
        ctx.Hitboxes             = hitboxes;
        ctx.Hurtboxes            = hurtboxes;
        ctx.ForceFields          = forceFields;
        ctx.Spawner              = spawner;
        ctx.Faction              = Faction;
        ctx.Team                 = Team;
        ctx.SelfId               = Id;
        ctx.HitIds               = HitIds;
        ctx.CombatSystem         = CombatSystem;
        ctx.ActiveBlockType      = _activeBlockType;
        ctx.SeedBarActive        = _seedBarActive;
        ctx.SelectedSeed         = _selectedSeed;
        ctx.SeedCrouch           = SeedCrouchActive;
        ctx.Hurt                 = IsAlive && Health < MaxHealth;
        ctx.LastDamageFrame      = _lastDamageFrame;
        ctx.Heal                 = 0f;
        ctx.Intents              = _intents;
        ctx.InputParser          = _inputParser;
        ctx.UpHeldFrames         = _inputParser.UpHeldFrames(_frame);
        ctx.UpReleasedHoldFrames = _inputParser.UpReleasedHoldFrames(_frame);
        ctx.ActionRegistry       = _actionRegistry;
        ctx.CurrentActionVars    = _actionVars;
        ctx.Condition            = _abilities.Condition;
        ctx.Combat               = _abilities.Combat;
        ctx.CurrentFrame         = _frame;
        ctx.Dt                   = dt;
        ctx.Body                 = Body;
        ctx.Mass                 = Mass;
        ctx.Intent               = InputIntent.From(controller);
        ctx.Modifiers            = MovementModifiers.Identity;
        ctx.CorridorScratch1      = _corridorScratch1;
        ctx.CorridorScratchMinus1 = _corridorScratchMinus1;
        ctx.Corrector             = _correctorScratch;
        ctx.Gravity               = Gravity;
        ctx.ExternalAccel         = Vector2.Zero;

        // Facing tracks the last non-zero horizontal input so standstill actions
        // (slash from a stop) still have a direction. Movement code doesn't read this.
        // Roadmap §1.6: facing is sticky in air — only ground-state input writes here.
        // Air-direction changes route through AirTurnSlash / AirWhipKick, which flip
        // Facing themselves on Enter. A held player turns freely too: the struggle slash
        // is aimed by facing, and the grabber can be on either side.
        // GuardAction locks facing for its whole duration so the player can walk backwards
        // while shielding forwards without turning around.
        int  preStepFacing = _abilities.Facing;
        bool wasGuarding   = _currentAction is GuardAction;
        if ((IsGrounded || _currentState is GrabbedState or SwimmingState)
            && !wasGuarding
            && ctx.Intent.CurrentHorizontal != 0)
            _abilities.Facing = ctx.Intent.CurrentHorizontal;
        ctx.Facing = _abilities.Facing;

        if (IsGrounded || _currentState is SwimmingState)
        {
            _abilities.HasDoubleJumped = false;
        }
        // The air dash comes back on anything the feet or hands can reset off —
        // ground, water, a wall slide, a ledge hang — the same surfaces that refresh the
        // double jump (those reset it inside the movement states, which must not
        // know about actions, so the dash's refresh lives here).
        // In water the refresh waits out the water dash cooldown (DashState stamps it).
        if (IsGrounded || _currentState is WallSlidingState or WaterWallSlideState or LedgeGrabState or ZTrunkSlideState)
            _abilities.HasDashed = false;
        else if (_currentState is SwimmingState && _frame >= _abilities.WaterDashReadyFrame)
            _abilities.HasDashed = false;

        // The resource layer (Plans/MOVEMENT_RESOURCE_MODEL.md §3.2/§3.3): a
        // state whose Requires is not available can neither enter nor continue.
        var available = MovementResources.Available(ctx);
        if ((available & _currentState.Requires) != _currentState.Requires
            || !_currentState.CheckConditions(ctx, _abilities, ref _moveVars))
        {
            _currentState.Exit(ctx, _abilities, ref _moveVars);
            _currentState = _fallingState;
            if (SimTrace.Enabled) SimTrace.Write($"[move] -> {_currentState.GetType().Name}");
            _currentState.Enter(ctx, _abilities, ref _moveVars);
        }

        MovementState bestChoice = null;
        int currentActivePri = _currentState.ActivePriority;
        int highestPriority = currentActivePri;

        // Cross-cutting capability lock-out (combat hitstun/stun blocks Jump +
        // WallCling + LedgeGrab — see CombatState.BlockedCapabilities). Computed
        // once; candidate states declaring a blocked capability are skipped. Gates
        // entry only — the current state's continuation is governed by its
        // CheckConditions.
        var blockedCaps = ctx.Combat?.BlockedCapabilities ?? MovementCapability.None;

        // The state active at the end of last frame owns one-frame suppression rights —
        // it still points at a maneuver (e.g. LedgePull) for the frame after that maneuver
        // exits to Falling, which is exactly when a bystander would otherwise steal control.
        var owner = ctx.PreviousState(0);

        for (int i = 0; i < _stateRegistry.Count; i++)
        {
            var state = _stateRegistry[i];
            if (state == _currentState) continue;
            int pri = state.PassivePriority;
            if (pri <= highestPriority) continue;
            if ((state.RequiredCapabilities & blockedCaps) != 0) continue;
            if ((available & state.Requires) != state.Requires) continue;
            if (owner != null && owner.Suppresses(state, ctx)) continue;

            if (state.CheckPreConditions(ctx, _abilities))
            {
                highestPriority = pri;
                bestChoice = state;
            }
        }

        if (bestChoice != null)
        {
            _currentState.Exit(ctx, _abilities, ref _moveVars);
            _currentState = bestChoice;
            if (SimTrace.Enabled) SimTrace.Write($"[move] -> {_currentState.GetType().Name}");
            _currentState.Enter(ctx, _abilities, ref _moveVars);
        }

        // Action FSM selection moved BEFORE Movement.Update so the freshly-selected
        // action's modifiers are in effect when movement reads physics knobs this
        // same frame. Action.Update still runs after Movement.Update (below).
        // This frame's movement state is already chosen; actions may read it.
        ctx.CurrentMovement = _currentState;
        // Passive step-off counter for grounded superarmor coyote grace (StabAction,
        // GroundSlash3): walking across a 1-tile lip into FallingState counts up from 0;
        // any intentional or forced airborne transition invalidates it until landing.
        if (_currentState.GroundedForActions)
        {
            _abilities.PassiveAirFrames = 0;
        }
        else if (_currentState is FallingState
            && !_abilities.Combat.Launched
            && !_abilities.Combat.HitstunActive
            && !_abilities.Combat.StunActive
            && !Body.Launch.Active
            && _abilities.PassiveAirFrames < int.MaxValue)
        {
            if (!hitstopFrozen) _abilities.PassiveAirFrames++;
        }
        else
        {
            _abilities.PassiveAirFrames = int.MaxValue;
        }
        ctx.PassiveAirFrames = _abilities.PassiveAirFrames;
        if (!_currentAction.CheckConditions(ctx, _abilities, ref _actionVars))
        {
            _currentAction.Exit(ctx, _abilities, ref _actionVars);
            _currentAction = _nullAction;
            if (SimTrace.Enabled) SimTrace.Write($"[action] -> {_currentAction.GetType().Name}");
            _currentAction.Enter(ctx, _abilities, ref _actionVars);
            // Guard dropped because Shift was released (not a parry-refund re-raise while Shift
            // stays held): unlock ground facing immediately so an action entered this same frame
            // (e.g. Shift release + Left + LMB) reads the new horizontal direction.
            if (wasGuarding && !ctx.Input.Shift
                && (IsGrounded || _currentState is GrabbedState)
                && ctx.Intent.CurrentHorizontal != 0)
                _abilities.Facing = ctx.Intent.CurrentHorizontal;
        }

        // Refresh AFTER the natural-exit handling so RecoveryAction's entry cases
        // see the true live incumbent (Null on an exit frame, not the ghost that
        // PreviousAction(0) still reports) and its current-phase vars.
        ctx.CurrentAction     = _currentAction;
        ctx.CurrentActionVars = _actionVars;

        ActionState bestAction = null;
        int bestActionPriority = _currentAction.ActivePriority;
        // Grab lock-out: while held, only the actions that opt in (the struggle and
        // the neutral/recovery states) are candidates — see ActionState.AllowedWhileGrabbed.
        bool grabbed = _abilities.Combat.BlocksAttack;
        for (int i = 0; i < _actionRegistry.Count; i++)
        {
            var action = _actionRegistry[i];
            if (action == _currentAction) continue;
            if (grabbed && !action.AllowedWhileGrabbed) continue;
            // RecoveryAction computes its PassivePriority (_bid) dynamically inside
            // CheckPreConditions (lookahead / flinch), so only static-priority actions
            // can short-circuit before CheckPreConditions.
            if (action is not RecoveryAction && action.PassivePriority <= bestActionPriority) continue;
            if (action.CheckPreConditions(ctx, _abilities) && action.PassivePriority > bestActionPriority)
            {
                bestActionPriority = action.PassivePriority;
                bestAction = action;
            }
        }
        if (bestAction != null)
        {
            // Entering Guard locks the facing the player already had before this frame's
            // horizontal input, so pressing Shift+Left from a right-facing standstill
            // shields right and walks backward rather than flipping left first.
            if (bestAction is GuardAction && preStepFacing != 0)
                _abilities.Facing = preStepFacing;
            _currentAction.Exit(ctx, _abilities, ref _actionVars);
            _currentAction = bestAction;
            if (SimTrace.Enabled) SimTrace.Write($"[action] -> {_currentAction.GetType().Name}");
            _currentAction.Enter(ctx, _abilities, ref _actionVars);
        }
        if (_currentAction.LocksFacingNow(in _actionVars))
        {
            // Keep facing locked even if a movement state wrote Facing on Enter (e.g. stairs).
            if (_actionVars.Facing != 0) _abilities.Facing = _actionVars.Facing;
        }
        else if (wasGuarding && bestAction == null
            && (IsGrounded || _currentState is GrabbedState)
            && ctx.Intent.CurrentHorizontal != 0)
        {
            // Guard exited to neutral (e.g. broke while Shift stayed held): unlock facing.
            _abilities.Facing = ctx.Intent.CurrentHorizontal;
        }

        // The current action declares its modifier scalars for this frame, then
        // movement reads them through ctx.Modifiers.
        _currentAction.ApplyMovementModifiers(ref ctx.Modifiers, in _actionVars);

        // Hitstun mutes self-control IN THE AIR, after action modifiers so a hit
        // always wins the stack (COMBAT_FEEL_PLAN Phase 1): air accel and drag
        // are scaled so knockback displaces. It does nothing to ground movement
        // (Plans/MOVEMENT_RESOURCE_MODEL.md §9): a hit changes the body's
        // velocity and the feet grip or slip by that speed alone.
        // PreserveExternalVelocity is now read only by the climb probe's coast
        // and the animation layer.
        if ((_abilities.Combat.HitstunActive && _abilities.Combat.HitstunMutesControl)
            || _abilities.Combat.SlideActive(_frame))   // guard pushback slide: the shove carries
        {
            ctx.Modifiers.AirAccel       *= CombatState.HitstunAccelScale;
            ctx.Modifiers.AirDrag        *= CombatState.HitstunDragScale;
            ctx.Modifiers.PreserveExternalVelocity = true;
        }

        // Pre-movement ambient force bucket: compute effective gravity (GravityScale
        // × descent-only FallGravityScale) and continuous non-gravity ambient accel
        // (FallDrag; future wind/buoyancy) BEFORE MovementState.Update so FoldBaseline,
        // DashState, and PathTracker.FreeRollout all roll out under the same field
        // physics will integrate — without giving the solver any knowledge of individual
        // force sources. Kept separate from movement selection above so BallisticPredictor
        // (which models FallGravityScale per-tick) still sees raw Gravity during preconditions.
        //
        // The FallGravityScale gate is physical — airborne, moving down, not surface-
        // attached — matching BallisticPredictor. Surface-attached states (hang, pull,
        // wall slide, terrain ride) keep full gravity since their dynamics are tuned on it.
        float gravityScale = ctx.Modifiers.GravityScale;
        var fluid = ctx.Fluid;
        if (fluid.InWater)
        {
            // Neutral hover from WaterNeutralSubmersion down; gravity ramps back in above
            // it, so an idle swimmer settles head-out at the waterline.
            var wc = MovementConfig.Current;
            float buoyFrac = Math.Clamp(fluid.Submersion / MathF.Max(wc.WaterNeutralSubmersion, 1e-3f), 0f, 1f);
            gravityScale *= MathF.Max(0f, 1f - wc.WaterBuoyancy * buoyFrac);
        }
        if (Body.Velocity.Y > 0f && fluid.Submersion < 0.25f
            && !ctx.TryGetGround(out _) && !SurfaceAttached(_currentState))
            gravityScale *= MovementConfig.Current.FallGravityScale;
        ctx.Facing        = _abilities.Facing;
        ctx.Gravity       = Gravity * gravityScale;
        ctx.ExternalAccel = new Vector2(0f, FallDrag(Body.Velocity.Y, Gravity.Y, ctx.Modifiers.FallTerminalSpeed));

        // The ambient corrector (Character/AmbientCorrector.cs) runs INSIDE the
        // state's Update — every state ends its Update with an ApplyAmbient call
        // (see MovementState.ApplyAmbient), so the active forces (redirect,
        // fold support) are the state's own, not a shell pass over it.
        _currentState.Update(ctx, _abilities, ref _moveVars);

        // Action gets to augment the body's force AFTER movement has written it but
        // BEFORE Action.Update — action lunges, slams, recoil and pogo stack directly
        // on top of the solver's output rather than being fought by Drive/LegServo.
        // Hitstop freezes movement lunges/slams and Action.Update (no hitbox progression),
        // while 1-frame connect feedback (recoil/pogo/hit-confirm) always drains before
        // CombatSystem clears its inboxes, routing velocity into HeldVelocity when frozen.
        if (!hitstopFrozen) _currentAction.ApplyActionForces(ctx, in _actionVars);
        _currentAction.ApplyConnectFeedback(ctx, ref _actionVars);

        // Apply the pre-computed ambient bucket onto AppliedForce (since movement states
        // overwrite AppliedForce with their own baseline + solver tick 0). With
        // gravityScale = 1 and ExternalAccel = 0 this is a no-op; otherwise PhysicsWorld
        // adds raw Gravity on top of these deltas to yield exact effective Gravity + ExternalAccel.
        if (gravityScale != 1f)
            Body.AppliedForce += Gravity * (gravityScale - 1f);
        if (ctx.ExternalAccel != Vector2.Zero)
            Body.AppliedForce += ctx.ExternalAccel;

        if (!hitstopFrozen) _currentAction.Update(ctx, _abilities, ref _actionVars);
        // A frozen action publishes no hitbox, which would otherwise read to CombatSystem
        // as "attack over" and drop its dedupe set — letting the same swing hit the same
        // target again (and pogo again) once the freeze lifts.
        else CombatSystem?.HoldHitId(_actionVars.HitId);
        // The heal runs under the crouch pose and the shield alike, so it is not the action's own.
        if (!hitstopFrozen) AbsorbAction.Tick(ctx, _abilities, _currentAction);
        // Combat.DamageTaken does NOT heal; it's the tally of the whole life.
        if (ctx.Heal > 0f && IsAlive) Health = MathF.Min(MaxHealth, Health + ctx.Heal);

        // Block-economy upkeep, once per frame per player and AFTER the action ran, so a
        // placement action has had its chance to request charging. Runs unconditionally —
        // the reservoir has to regenerate whether or not a build action is live.
        //
        // RMB goes in raw so the meter can retire a charge the moment the button comes
        // up, however the stroke ended — including a preempt, which never runs the paint
        // action's Exit again (see BuildMeters.Step).
        _abilities.Meters.Step(dt, ctx.Input.RightClick);

        // Attacker-side hitstop (symmetric hitlag, 2026-09-01): if this player's live
        // attack connected on the frame just resolved, freeze the attacker for the same
        // window CombatSystem granted the victim. Read AFTER Update/ApplyActionForces so
        // this frame's recoil/pogo has already been applied — the freeze then starts
        // next frame via hitstopFrozen, one frame behind the victim's, and pauses the
        // action clock (TimeInState), which also pauses the overlay clip: the crunch.
        if (CombatSystem != null)
        {
            float stop = CombatSystem.PeekHitstop(_actionVars.HitId);
            if (stop > 0f)
            {
                _abilities.Combat.ApplyHitstop(_frame, stop, dt);
                _abilities.Condition.ShiftExpiries(_abilities.Combat.TakeHitstopShift());
            }
        }

        _historyHead = (_historyHead + 1) % HistorySize;
        _stateHistory[_historyHead] = _currentState;

        _actionHistoryHead = (_actionHistoryHead + 1) % HistorySize;
        _actionHistory[_actionHistoryHead] = _currentAction;

        // Drop consumed + aged-out intents so the buffer stays small. Pruning here
        // (rather than at the top) lets a newly-issued intent be Peeked + Consumed
        // in the same frame it was emitted.
        _intents.Prune(_frame, ctx.JumpBufferFrames, ctx.UpBufferFrames, ctx.DashBufferFrames);
    }

    public bool IsGrounded => _currentState is StandingState || _currentState is CrouchedState;
    public bool IsSwimming => _currentState is SwimmingState;

    // This frame's seed-crouch request: a pure function of this frame's input, the latch
    // (snapshotted) and sim state. Latched at an RMB press edge on the seed bar while on the
    // feet (Standing/Crouched) — the same cell and gate BlockPlaceAction arms its channel on.
    private bool SeedCrouchRequested(PlayerInput input, PlayerInput prev, ChunkMap chunks, IEntitySpawner spawner)
    {
        if (!input.RightClick || !_seedBarActive) { _seedCrouchLatched = false; return false; }
        if (!prev.RightClick && IsGrounded)
        {
            _seedCrouchLatched = true;
            _seedCrouchCell = new Point((int)MathF.Floor(input.MouseWorldPosition.X / Chunk.TileSize),
                                        (int)MathF.Floor(input.MouseWorldPosition.Y / Chunk.TileSize));
        }
        if (!_seedCrouchLatched) return false;
        var c = _abilities.Combat;
        bool ok = IsGrounded && !c.HitstunActive && !c.StunActive && !c.GrabbedActive && !c.Helpless
                  && spawner != null;
        if (ok)
        {
            var req = SeedPlanting.CrouchRequest(_selectedSeed, Id, Faction, Team, Body, chunks,
                                                 _seedCrouchCell.X, _seedCrouchCell.Y,
                                                 SeedPlanting.AimFrom(_seedCrouchCell.X, _seedCrouchCell.Y, input.MouseWorldPosition));
            ok = SeedPlanting.LegalFromCrouch(in req, chunks, spawner.LiveEntities, _abilities.Meters);
        }
        if (!ok) _seedCrouchLatched = false;
        return ok;
    }
    // States where the body hangs on, slides down or rides a surface rather than flying.
    public static bool SurfaceAttached(MovementState s)
        => s is LedgeGrabState or LedgePullState or WallSlidingState or WaterWallSlideState or TerrainCarriedState
             or StairClimbState or GrabbedState or ZTrunkSlideState;
    public string CurrentStateName => _currentState?.GetType().Name ?? "None";
    public MovementState CurrentState => _currentState;
    public ActionState CurrentAction => _currentAction;
    // Per-activation action vars, exposed read-only so the renderer can pass them
    // into CurrentAction.Draw (which now reads its sim state from ActionVars).
    public ActionVars CurrentActionVars => _actionVars;
    public MovementVars CurrentMoveVars => _moveVars;
    public string CurrentActionName => _currentAction?.GetType().Name ?? "None";
    // Read-only exposure of intent-direction for debug overlays. Movement code reads
    // from _abilities directly; this exists so Game1 can render a facing indicator.
    public int Facing => _abilities.Facing;
    // Defensive combat state — exposed for tests / HUD / debug overlays that
    // want to read HitstunActive, StunActive, LastHitImpulse, etc.
    public CombatState Combat => _abilities.Combat;

    // ── Snapshot/restore (Plans/ECS_MIGRATION_PLAN.md, Phases 5-6) ───────────────
    // Serializable player state lives in the World's PlayerData + BodyStateComp stores
    // keyed by this player's Id; these methods sync it to/from the live object at
    // snapshot boundaries. The two FSMs become registry indices; per-activation data is
    // the value-struct blobs; helper objects deep-copy their state. Render-only fields
    // (Sprite) are excluded. The Controller is captured at the sim level, not here.
    public void CaptureState(World world)
    {
        ref var d = ref world.Get<PlayerData>(Id);
        d.Health             = Health;
        d.HitInvulnRemaining = _hitInvulnRemaining;
        d.LastCrushFrame     = _lastCrushFrame;
        d.LastWavePinFrame   = _lastWavePinFrame;
        d.LastLavaFrame      = _lastLavaFrame;
        d.WindFrames         = WindFrames;
        d.LastDamageFrame    = _lastDamageFrame;
        d.Frame              = _frame;
        d.StateIndex         = _stateRegistry.IndexOf(_currentState);
        d.ActionIndex        = _actionRegistry.IndexOf(_currentAction);
        d.StateHistory       = MapRing(_stateHistory, _stateRegistry);
        d.ActionHistory      = MapRing(_actionHistory, _actionRegistry);
        d.HistoryHead        = _historyHead;
        d.ActionHistoryHead  = _actionHistoryHead;
        d.MoveVars           = _moveVars;
        d.ActionVars         = _actionVars;
        d.Abilities          = _abilities.Clone();
        d.Parser             = _inputParser.Capture();
        d.Intents            = _intents.Capture();
        d.ActiveBlockType    = _activeBlockType;
        d.SeedBarActive      = _seedBarActive;
        d.SelectedSeed       = _selectedSeed;
        d.SeedCrouchLatched  = _seedCrouchLatched;
        d.SeedCrouchCell     = _seedCrouchCell;
        world.Get<BodyStateComp>(Id).State = BodyState.Capture(Body);
    }

    public void RestoreState(World world)
    {
        var s = world.Get<PlayerData>(Id);
        Health              = s.Health;
        _hitInvulnRemaining = s.HitInvulnRemaining;
        _lastCrushFrame     = s.LastCrushFrame;
        _lastWavePinFrame   = s.LastWavePinFrame;
        _lastLavaFrame      = s.LastLavaFrame;
        WindFrames          = s.WindFrames;
        _lastDamageFrame    = s.LastDamageFrame;
        _frame              = s.Frame;

        _currentState  = _stateRegistry[s.StateIndex];
        _currentAction = _actionRegistry[s.ActionIndex];
        UnmapRing(s.StateHistory, _stateHistory, _stateRegistry);
        UnmapRing(s.ActionHistory, _actionHistory, _actionRegistry);
        _historyHead       = s.HistoryHead;
        _actionHistoryHead = s.ActionHistoryHead;

        _moveVars   = s.MoveVars;
        _actionVars = s.ActionVars;
        _abilities.CopyFrom(s.Abilities);
        _inputParser.Restore(s.Parser);
        _intents.Restore(s.Intents);

        _activeBlockType = s.ActiveBlockType;
        _seedBarActive   = s.SeedBarActive;
        _selectedSeed    = s.SelectedSeed;
        _seedCrouchLatched = s.SeedCrouchLatched;
        _seedCrouchCell    = s.SeedCrouchCell;

        world.Get<BodyStateComp>(Id).State.RestoreInto(Body);

        // The restored body's contacts are fresh clones, so every movement state's
        // contact-ref cache points at the pre-restore objects. Each re-takes its own
        // clone by Owner tag (see ResetTransient).
        foreach (var st in _stateRegistry) st.ResetTransient(Body);
    }

    private static int[] MapRing<T>(T[] ring, List<T> registry) where T : class
    {
        var idx = new int[ring.Length];
        for (int i = 0; i < ring.Length; i++) idx[i] = ring[i] == null ? -1 : registry.IndexOf(ring[i]);
        return idx;
    }

    private static void UnmapRing<T>(int[] idx, T[] ring, List<T> registry) where T : class
    {
        for (int i = 0; i < ring.Length; i++) ring[i] = (idx == null || idx[i] < 0) ? null : registry[idx[i]];
    }
}
