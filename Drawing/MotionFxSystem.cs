using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Render-only movement + attack particles for every player: jump dust, the air-jump
// ring, wall-jump puffs, landing dust, skid and wall-slide friction dust, speed lines,
// the dash burst/afterimage, launch smoke, stab-charge sweet-spot flash, and blade sparks along
// the knife's swept path. Reads sim state, writes nothing back — same contract as
// HitFeelSystem/CosmeticUpdateSystem.
//
// Triggers are rendered-frame edges and levels on final sim state (state type changed,
// HasDoubleJumped flipped, grounded flipped), the same shape as the old landing puff.
// A rollback that rewrites history between two rendered frames can at worst drop or
// double one puff — cosmetic, and far cheaper than routing every movement event through
// the presentation log. Continuous effects use per-player rate accumulators so their
// density doesn't depend on the render frame rate.
public sealed class MotionFxSystem
{
    // Speed lines start above anything locomotion reaches on its own (walk 80, air 120)
    // and saturate at the dash's burst speed.
    private const float SpeedLineMin  = 200f;
    private const float SpeedLineFull = 360f;
    // Skid/voluntary ankle debris thresholds (§5A.4): sit above ordinary forward attack
    // micro-steps (GroundSlash1-3 85–105 px/s, StabAction 101 px/s) so routine forward
    // swings stay clean while intentional fast slides and external shove-backs keep feedback.
    private const float SkidMinSpeed              = 120f;
    private const float SkidDecel                 = 750f;    // px/s² of braking that reads as a skid
    private const float VoluntaryBraceMinSpeed    = 135f;
    private const int   ExternalShoveWindowFrames = 14;
    private const float MaxContinuousTipStep      = 72f;     // discontinuity guard (flip/teleport/respawn)
    private const float LaunchSmokeMin            = 220f;

    // §4: reduced running jump dust scale so the pushing boot stays clear.
    public const float RunningJumpDustScale = 0.9f;

    // Dash lives in the dash action family; matched by name so this file doesn't pin a
    // compile dependency on it.
    private const string DashActionName = "DashAction";
    private static readonly Color DashTint = new(170, 220, 255);

    private sealed class Track
    {
        public Type    State;
        public string  Action;
        public bool    Grounded, Landed, DoubleJumped, Charging, InSweetSpot, Bracing, PulseReleased, BurstReleased, Seen;
        public float   AirTime, PeakFallSpeed, PeakFallAge;
        public Vector2 Vel;
        public Vector2 TipPrev;
        public bool    TipActive;
        public string  TipAction;
        public int     TipFacing;
        public float   TipActionTime;
        public float   SpeedAcc, SkidAcc, BraceAcc, WallAcc, SmokeAcc, DashAcc, PulseAcc, BurstAcc, LeafAcc;
    }

    private readonly ParticleSystem          _particles;
    private readonly CharacterAnimator       _animator;
    private readonly List<CharacterAnimator> _secondaryAnimators;
    private readonly float                   _skeletonScale;
    private readonly List<Track>             _tracks = new();

    // True when the player's current swing already renders a dedicated arc/sheet
    // (clipsheet/sprite swing sheet or clip attachment), suppressing redundant independent
    // Effects.BladeSparks (§5A.2). Null/false or VfxRenderStyle.Sparks preserves the fallback.
    public Func<PlayerCharacter, CharacterAnimator, bool> HasRenderedSwingArc { get; set; }

    // Optional §7F reduced-flashes hook for charge/sweet-spot particle flashes.
    public bool ReducedFlashes { get; set; }

    // §5A.2: suppress independent BladeSparks whenever a dedicated swing arc is already
    // rendered, while keeping a readable fallback when assets are missing or Sparks style is active.
    public static bool ShouldEmitBladeSparks(bool hasRenderedSwingArc, VfxRenderStyle style)
        => style == VfxRenderStyle.Sparks || !hasRenderedSwingArc;

    // §5A.3: a blade tip sample connects to the previous sample only within the same
    // continuous swing, same action, same facing, non-rewinding action clock, and bounded step.
    public static bool IsTipSegmentContinuous(bool wasActive, string prevAction, int prevFacing,
                                              float prevActionTime, Vector2 prevTip,
                                              string curAction, int curFacing,
                                              float curActionTime, Vector2 curTip)
        => wasActive
        && prevAction == curAction
        && prevFacing == curFacing
        && curActionTime >= prevActionTime - 1e-4f
        && Vector2.DistanceSquared(prevTip, curTip) <= MaxContinuousTipStep * MaxContinuousTipStep;

    // §5A.4: Presentation/GroundBrace.cs also drives audio and stays untouched. Filter its
    // visual gravel emitter so genuine combat shove-backs and high-speed slides still spray
    // gravel while ordinary forward attack steps (GroundSlash1-3, StabAction) stay clean.
    public static bool ShouldEmitBraceGravel(PlayerCharacter p, float slideDir, out bool externalShove)
    {
        externalShove = IsUnderExternalShove(p);
        if (externalShove) return true;
        if (p == null) return false;
        float absVx = MathF.Abs(p.Body.Velocity.X);
        if (absVx < VoluntaryBraceMinSpeed) return false;
        if (p.CurrentAction is SlashLikeAction or StabAction
            && slideDir * p.Facing > 0f && absVx < 175f)
            return false;
        return true;
    }

    private static bool IsUnderExternalShove(PlayerCharacter p)
    {
        var c = p?.Combat;
        if (c == null) return false;
        return c.HitstunActive
            || c.SlideActive(p.Frame)
            || (c.LastHitFrame   > 0 && p.Frame - c.LastHitFrame   <= ExternalShoveWindowFrames)
            || (c.LastBlockFrame > 0 && p.Frame - c.LastBlockFrame <= ExternalShoveWindowFrames);
    }

    // §4: StandingState engages permissively up to StandingProbeSlack (~9.8 px) above
    // rest height. Gate landing dust on actual physical floor contact (gap <= PreContactGap)
    // so a pre-contact hover or a missed landing past a ledge never emits an early puff.
    public static bool HasPhysicalGroundContact(PlayerCharacter p, ChunkMap chunks, float dt)
    {
        if (p == null || !p.IsGrounded) return false;
        if (chunks == null) return true;
        bool crouched = p.CurrentState is CrouchedState;
        float floatH = crouched ? 0f : PlayerCharacter.Radius;
        float slack  = crouched
            ? GroundChecker.ProbeSlack + MovementConfig.Current.FoldHoverOffset
            : GroundChecker.StandingProbeSlack;
        if (!GroundChecker.TryFind(p.Body, chunks, PlayerCharacter.Radius, floatH, slack, dt, out var g))
            return false;
        float gap = MathF.Max(0f, (g.Position.Y - p.Body.Position.Y) - g.MinDistance);
        return gap <= GroundLocomotionDriver.PreContactGap;
    }

    public MotionFxSystem(ParticleSystem particles, CharacterAnimator animator,
                          List<CharacterAnimator> secondaryAnimators, float skeletonScale)
    {
        _particles          = particles;
        _animator           = animator;
        _secondaryAnimators = secondaryAnimators;
        _skeletonScale      = skeletonScale;
    }

    // Stage reload: the new sim's players start fresh, so forget the old edges.
    public void Clear() => _tracks.Clear();

    public void Update(Simulation sim, float dt)
    {
        if (dt <= 0f) return;
        Player(sim, sim.Player, 0, _animator, dt);
        var sec = sim.SecondaryPlayers;
        for (int i = 0; i < sec.Count; i++)
            Player(sim, sec[i].Player, i + 1, i < _secondaryAnimators.Count ? _secondaryAnimators[i] : null, dt);
    }

    private void Player(Simulation sim, PlayerCharacter p, int index, CharacterAnimator anim, float dt)
    {
        if (p == null) return;
        while (_tracks.Count <= index) _tracks.Add(new Track());
        var t = _tracks[index];

        var state    = p.CurrentState;
        var stateT   = state?.GetType();
        var action   = p.CurrentAction;
        string actName = action?.GetType().Name;
        var pos      = p.Body.Position;
        var vel      = p.Body.Velocity;
        bool grounded     = p.IsGrounded;
        bool physGrounded = HasPhysicalGroundContact(p, sim?.Chunks, dt);
        bool dj           = p.Abilities.HasDoubleJumped;
        var feet     = new Vector2(pos.X, pos.Y - PlayerCharacter.Radius + PlayerCharacter.StandingHeight);
        float halfW  = PlayerCharacter.Radius * PlayerCharacter.BodyWidthScale;

        if (!t.Seen)
        {
            // First sight: adopt the current state as the baseline, fire nothing.
            bool initCharging = action is RecoveryAction && p.CurrentActionVars.Charging;
            t.Seen = true; t.State = stateT; t.Action = actName; t.Grounded = grounded; t.Landed = physGrounded;
            t.AirTime = 0f; t.PeakFallSpeed = 0f; t.PeakFallAge = 0f;
            t.DoubleJumped = dj; t.Vel = vel; t.Charging = initCharging;
            t.InSweetSpot = initCharging && RecoveryAction.InSweetSpot(p.CurrentActionVars.TimeInState);
            return;
        }

        bool entered = stateT != t.State;

        // ── Take-offs ─────────────────────────────────────────────────────────
        if (entered)
        {
            switch (state)
            {
                case RunningJumpState:    Effects.JumpDust(_particles, feet, vel.X, RunningJumpDustScale); break;
                case JumpingState:        Effects.JumpDust(_particles, feet, vel.X); break;
                case LedgeJumpState:      Effects.JumpDust(_particles, feet, vel.X, 0.6f); break;
                case WallJumpingState wj:
                    Effects.WallJumpPuff(_particles, pos + new Vector2(wj.WallDir * halfW, 4f), wj.WallDir);
                    break;
                case ZTrunkJumpState:
                    Effects.TrunkKickPuff(_particles, pos, vel);
                    break;
                case WaterJumpState:
                    // Pushes kick from the feet; the water double jump from the body.
                    bool fromBody = p.CurrentMoveVars.WaterJumpKind == WaterJumpKind.DoubleJump;
                    var kickPos = fromBody ? pos : new Vector2(pos.X, p.Body.Bounds.Bottom);
                    bool kickLava = sim?.Chunks != null && FluidForces.Sample(p.Body, sim.Chunks).InLava;
                    Effects.WaterKickBurst(_particles, kickPos, vel, lava: kickLava);
                    break;
                case DashState when sim?.Chunks != null:
                {
                    var dashFluid = FluidForces.Sample(p.Body, sim.Chunks);
                    if (dashFluid.Submersion >= SwimmingState.ExitSubmersion)
                        Effects.WaterDashWake(_particles, pos, p.CurrentMoveVars.DashDir, lava: dashFluid.InLava);
                    break;
                }
            }
        }
        if (dj && !t.DoubleJumped)
            Effects.AirJumpRing(_particles, feet, vel.X);

        // ── Landing (contact-gated: never early on pre-contact hover or missed landing) ──
        if (!physGrounded)
        {
            t.AirTime += dt;
            bool launching = state is JumpingState or RunningJumpState or DoubleJumpingState
                                   or WallJumpingState or LedgeJumpState or ZTrunkJumpState
                                   or WaterJumpState;
            if (launching)
            {
                t.PeakFallSpeed = 0f;
                t.PeakFallAge = 0f;
            }
            else if (vel.Y >= t.PeakFallSpeed)
            {
                t.PeakFallSpeed = vel.Y;
                t.PeakFallAge = 0f;
            }
            else
            {
                t.PeakFallAge += dt;
                if (t.PeakFallAge > AnimHistory.PeakVyWindow)
                {
                    t.PeakFallSpeed = MathF.Max(0f, vel.Y);
                    t.PeakFallAge = 0f;
                }
            }
        }
        else
        {
            if (!t.Landed && (t.AirTime >= AnimHistory.BlipSeconds || t.PeakFallSpeed >= 60f))
                Effects.LandingDust(_particles, feet, MathF.Max(t.PeakFallSpeed, MathF.Max(t.Vel.Y, 0f)));
            t.AirTime = 0f;
            t.PeakFallSpeed = 0f;
            t.PeakFallAge = 0f;
        }

        // ── Ground brace: movement shoving back hard against an external force ─
        bool bracing = GroundBrace.TrySample(p, out float braceIntensity, out float slideDir);
        bool externalShove = false;
        bool emitBraceGravel = bracing && ShouldEmitBraceGravel(p, slideDir, out externalShove);
        if (emitBraceGravel)
        {
            var groundCol = GroundTileColor(sim?.Chunks, feet);
            if (!t.Bracing)
            {
                // Immediate entry burst so even a brief 2-3 frame shove-back sprays gravel.
                Effects.BraceGravel(_particles, feet, slideDir, braceIntensity, groundCol,
                                    chunks: externalShove ? 4 : 2);
                t.BraceAcc = 0f;
            }
            float rate = externalShove ? (18f + 30f * braceIntensity) : (12f + 18f * braceIntensity);
            int n = Tick(ref t.BraceAcc, rate, dt);
            for (int i = 0; i < n; i++)
                Effects.BraceGravel(_particles, feet, slideDir, braceIntensity, groundCol,
                                    chunks: externalShove ? 2 : 1);
        }
        else if (grounded && MathF.Abs(t.Vel.X) > SkidMinSpeed
                 && (vel.X - t.Vel.X) * MathF.Sign(t.Vel.X) < -SkidDecel * dt
                 && action is not (SlashLikeAction or StabAction))
        {
            // Voluntary hard reversal/stop at genuine slide speed: lighter dust skid.
            if (Tick(ref t.SkidAcc, 32f, dt) > 0) Effects.SkidDust(_particles, feet, t.Vel.X);
        }

        // ── Wall-slide friction ───────────────────────────────────────────────
        if (state is WallSlidingState ws && vel.Y > 40f)
        {
            int n = Tick(ref t.WallAcc, 12f + vel.Y * 0.1f, dt);
            var contact = n > 0 ? WallHand(p, anim, ws.WallDir, pos + new Vector2(ws.WallDir * halfW, 6f))
                                : default;
            for (int i = 0; i < n; i++)
                Effects.WallSlideDust(_particles, contact, ws.WallDir, vel.Y);
        }
        else if (state is WaterWallSlideState wws && MathF.Abs(vel.Y) > 15f)
        {
            int n = Tick(ref t.WallAcc, 8f + MathF.Abs(vel.Y) * 0.08f, dt);
            var contact = n > 0 ? WallHand(p, anim, wws.WallDir, pos + new Vector2(wws.WallDir * halfW, 6f))
                                : default;
            bool wallLava = n > 0 && sim?.Chunks != null && FluidForces.Sample(p.Body, sim.Chunks).InLava;
            for (int i = 0; i < n; i++)
                Effects.SwimBubble(_particles, contact, new Vector2(-wws.WallDir * 14f, -vel.Y * 0.25f), lava: wallLava);
        }

        // ── Trunk slide bark dust, leaf rustle ────────────────────────────────
        if (state is ZTrunkSlideState && vel.Y > 25f)
        {
            int n = Tick(ref t.WallAcc, 12f + vel.Y * 0.1f, dt);
            for (int i = 0; i < n; i++) Effects.TrunkSlideDust(_particles, pos, vel.Y);
        }
        if (sim?.Chunks != null && vel.LengthSquared() > 45f * 45f
            && ZLayerForces.Sample(p.Body, sim.Chunks).LeafOverlap > 0.1f)
        {
            // About one puff every 0.12 s.
            if (Tick(ref t.LeafAcc, 8f, dt) > 0) Effects.LeafRustle(_particles, pos, vel);
        }
        else t.LeafAcc = 0f;

        // ── Speed lines ───────────────────────────────────────────────────────
        float speed = vel.Length();
        if (speed > SpeedLineMin && !p.Abilities.Absorb.Gulped)   // the drop into its own crater: AbsorbRenderer's moment
        {
            float s = MathHelper.Clamp((speed - SpeedLineMin) / (SpeedLineFull - SpeedLineMin), 0f, 1f);
            int n = Tick(ref t.SpeedAcc, 20f + 60f * s, dt);
            // Centred on the drawn figure (midway head → feet), not Body.Position, which
            // sits a radius below the head — lines spread about it rode above the head.
            var mid = new Vector2(pos.X, (pos.Y - PlayerCharacter.Radius + feet.Y) * 0.5f);
            if (n > 0) Effects.SpeedLines(_particles, mid, vel, PlayerCharacter.Radius, s, n);
        }

        // ── Dash ──────────────────────────────────────────────────────────────
        bool dashing = actName == DashActionName;
        if (dashing && t.Action != DashActionName)
        {
            var dir = speed > 1f ? vel / speed : new Vector2(p.Abilities.Facing, 0f);
            Effects.DashBurst(_particles, pos, dir, grounded, feet);
        }
        if (dashing && Tick(ref t.DashAcc, 50f, dt) > 0)
            Effects.DashTrail(_particles, pos, vel, DashTint);

        // ── Launched: smoke behind a body sent flying ─────────────────────────
        bool launched = state is TumbleState
                     || (p.Combat != null && p.Combat.HitstunActive && !grounded && speed > LaunchSmokeMin);
        if (launched && speed > 60f)
        {
            float s = MathHelper.Clamp((speed - 60f) / 400f, 0f, 1f);
            int n = Tick(ref t.SmokeAcc, 25f + 35f * s, dt);
            for (int i = 0; i < n; i++) Effects.LaunchSmoke(_particles, pos, vel, s);
        }

        // ── Stab charge: subtle edge-triggered sweet-spot flash on the hand ──
        // Continuous ChargeMotes are stopped here: they tracked stale hand positions during
        // movement, and AttackGlowSystem's 3-phase hand glint now carries the timing cue on its own.
        bool charging = action is RecoveryAction && p.CurrentActionVars.Charging;
        bool sweet = false;
        if (charging)
        {
            var v = p.CurrentActionVars;
            sweet = RecoveryAction.InSweetSpot(v.TimeInState);
            if (sweet && !t.InSweetSpot)
            {
                var hand = AttackGlowSystem.ChargeCenter(p, anim, _skeletonScale);
                Effects.Flash(_particles, hand, ReducedFlashes ? 6f : 8f, Color.White, 0.08f,
                              intensity: ReducedFlashes ? 0.50f : 1f);
            }
        }
        else if (t.Charging && action is StabAction or AirWhipKick or AirHammerAction or BurstAction)
        {
            var hand = AttackGlowSystem.ChargeCenter(p, anim, _skeletonScale);
            bool perfect = p.CurrentActionVars.PerfectCharge;
            var sparkleColor = perfect ? Color.White : new Color(255, 215, 120);
            Effects.Flash(_particles, hand, (perfect ? 9f : 6f) * (ReducedFlashes ? 0.70f : 1f),
                          sparkleColor, 0.06f, intensity: ReducedFlashes ? 0.50f : 1f);
        }

        // ── Pulse wave: inward vacuum gather during startup, outward air/dust burst on release ──
        if (action is PulseAction)
        {
            var v = p.CurrentActionVars;
            var hue = PulseAction.PulseColorFor(v.IsGrounded);
            if (t.Action != nameof(PulseAction))
            {
                t.PulseReleased = false;
                t.PulseAcc = 0f;
            }
            if (v.TimeInState < PulseAction.HitboxStartTime)
            {
                float u = MathHelper.Clamp(v.TimeInState / PulseAction.HitboxStartTime, 0f, 1f);
                int n = Tick(ref t.PulseAcc, 38f + 54f * u, dt);
                for (int i = 0; i < n; i++) Effects.PulseGather(_particles, pos, hue, u);
            }
            else if (!t.PulseReleased)
            {
                t.PulseReleased = true;
                Effects.PulseRelease(_particles, pos, feet, grounded, hue);
            }
        }
        else t.PulseReleased = false;

        // ── Force burst: tight forward gather during startup, directional fan blast on detonation ──
        if (action is BurstAction)
        {
            var v = p.CurrentActionVars;
            var aim = v.AttackDir.LengthSquared() > 1e-6f ? v.AttackDir : new Vector2(p.Abilities.Facing == 0 ? 1 : p.Abilities.Facing, 0f);
            var origin = BurstAction.NearCenter(pos, aim);
            var hue = BurstAction.BurstColorFor(v.IsGrounded);
            if (t.Action != nameof(BurstAction))
            {
                t.BurstReleased = false;
                t.BurstAcc = 0f;
            }
            if (v.TimeInState < BurstAction.HitboxStartTime)
            {
                float u = MathHelper.Clamp(v.TimeInState / BurstAction.HitboxStartTime, 0f, 1f);
                int n = Tick(ref t.BurstAcc, 44f + 56f * u, dt);
                for (int i = 0; i < n; i++) Effects.BurstGather(_particles, origin, aim, hue, u, v.ChargeBoost);
            }
            else if (!t.BurstReleased)
            {
                t.BurstReleased = true;
                Effects.BurstRelease(_particles, origin, aim, feet, grounded, hue, v.ChargeBoost);
            }
        }
        else t.BurstReleased = false;

        // ── Blade sparks along the knife's swept segment (§5A.2–3) ───────────
        // Suppressed when the swing already has a rendered crescent/sheet arc; preserved
        // when assets are missing or Sparks VFX style is selected. Always resets tip state
        // cleanly when emission stops, the action changes, facing flips, or clock rewinds.
        int tipFacing = anim != null && anim.DisplayFacing != 0 ? anim.DisplayFacing : p.Facing;
        float tipActionTime = p.CurrentActionVars.TimeInState;
        bool emitBladeSparks = ShouldEmitBladeSparks(HasRenderedSwingArc?.Invoke(p, anim) == true, VfxVariants.Style);
        if (emitBladeSparks && anim != null && AttackGlowSystem.TryAttackTipPos(p, anim, _skeletonScale, out var tip))
        {
            if (IsTipSegmentContinuous(t.TipActive, t.TipAction, t.TipFacing, t.TipActionTime, t.TipPrev,
                                       actName, tipFacing, tipActionTime, tip))
            {
                Effects.BladeSparks(_particles, t.TipPrev, tip,
                                    AttackGlowSystem.AttackGlowColor(action, p.CurrentActionVars), dt);
            }
            t.TipPrev       = tip;
            t.TipActive     = true;
            t.TipAction     = actName;
            t.TipFacing     = tipFacing;
            t.TipActionTime = tipActionTime;
        }
        else
        {
            t.TipActive     = false;
            t.TipAction     = null;
            t.TipFacing     = 0;
            t.TipActionTime = 0f;
        }

        t.State = stateT; t.Action = actName; t.Grounded = grounded; t.Landed = physGrounded; t.DoubleJumped = dj;
        t.Vel = vel; t.Charging = charging; t.InSweetSpot = sweet; t.Bracing = emitBraceGravel;
    }

    private static readonly Color DefaultGravelColor = new(145, 118, 86);

    private static Color GroundTileColor(ChunkMap chunks, Vector2 feet)
    {
        if (chunks == null) return DefaultGravelColor;
        int gtx = (int)MathF.Floor(feet.X / Chunk.TileSize);
        int gty = (int)MathF.Floor((feet.Y + 3f) / Chunk.TileSize);
        if (chunks.GetCellState(gtx, gty) == TileState.Solid)
            return TilePalette.BaseColor(chunks.GetCellType(gtx, gty));
        return DefaultGravelColor;
    }

    // The drawn hand braced on the wall: whichever lower arm's end reaches further toward
    // `wallDir`. Falls back to `fallback` (the body's wall face) with no animator or arms.
    private Vector2 WallHand(PlayerCharacter p, CharacterAnimator anim, int wallDir, Vector2 fallback)
    {
        if (anim == null) return fallback;
        var root = AttackGlowSystem.RigRoot(p, anim, _skeletonScale);
        bool hasL = anim.TryBoneOrigin("arm_l_lower", root, anim.DisplayFacing, out var l);
        bool hasR = anim.TryBoneOrigin("arm_r_lower", root, anim.DisplayFacing, out var r);
        if (hasL && hasR) return l.X * wallDir >= r.X * wallDir ? l : r;
        return hasL ? l : hasR ? r : fallback;
    }

    // Rate accumulator: returns how many emissions `rate`/s owes this frame.
    private static int Tick(ref float acc, float rate, float dt)
    {
        acc += rate * dt;
        int n = (int)acc;
        acc -= n;
        return n;
    }
}
