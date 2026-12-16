using System;
using Microsoft.Xna.Framework;

namespace MTile;

// The attack glow cluster: feeds a knife-anchored Trail from the animated blade
// bone and renders the glowing slash/stab effect — either through the reaction–
// diffusion GlowTrailField (primary player) or the lightweight GlowRenderer streak
// (secondary players, and everyone when the field is off). Render-only: reads the
// live animator pose and sim action state, writes nothing back to the sim.
public sealed class AttackGlowSystem
{
    private const string KnifeBone          = "knife";
    private const float   GlowFieldIntensity = 0.9f;

    private readonly CharacterAnimator _animator;
    private readonly GlowRenderer      _glow;
    private readonly GlowTrailField    _glowField;
    private readonly float             _skeletonScale;

    private Trail   _knifeTrail;
    private bool    _knifeTrailActive;   // was an attack feeding the trail last frame?
    // Previous-frame knife world position + whether last frame stamped, so the field
    // can stamp the swept SEGMENT (prev→cur) rather than isolated dabs.
    private Vector2 _knifeFieldPrev;
    private bool    _knifeFieldActive;
    // The host suppresses the legacy slash only when its clip attachment asset loaded.
    public Predicate<PlayerCharacter> ReplacesSlash { get; set; }
    // True for an action whose swing sheet (ActionState.SwingEffect) is loaded: the sheet
    // IS the swing, so the glow streak / tip sphere stands down. A missing sheet keeps the glow.
    public Predicate<ActionState> ReplacedBySwingFx { get; set; }
    private bool SwingFxDraws(ActionState action) => action != null && ReplacedBySwingFx?.Invoke(action) == true;
    // The host's animator for a secondary player (null = none), so the charge glow can
    // sit on that player's hand too.
    public Func<PlayerCharacter, CharacterAnimator> AnimatorFor { get; set; }

    public AttackGlowSystem(CharacterAnimator animator, GlowRenderer glow,
                            GlowTrailField glowField, float skeletonScale)
    {
        _animator      = animator;
        _glow          = glow;
        _glowField     = glowField;
        _skeletonScale = skeletonScale;
    }

    // Feed the primary player's knife-anchored attack trail. While an authored slash or
    // stab overlay is eased in (its clip is playing), push the animated knife bone's world
    // position so the glow sweeps with the blade along the path the animation describes;
    // otherwise let the trail age out. Attacks without an authored clip never raise
    // ActionWeight, so they fall back to the hitbox-driven trail in RenderActionGlow.
    public void Update(PlayerCharacter player, float dt)
    {
        _knifeTrail ??= new Trail(24, 10.0f);
        _knifeTrail.Tick(dt);
        if (TryAttackTipPos(player, out var tip))
        {
            // On the first frame of a new attack, drop any leftover samples from the
            // previous swing — otherwise the ribbon's first frame stretches from this
            // move's start point back to wherever the knife last was. Cleared, the trail
            // grows out from the start point as the move progresses.
            if (!_knifeTrailActive) _knifeTrail.Clear();
            _knifeTrail.Push(tip);
            _knifeTrailActive = true;
        }
        else _knifeTrailActive = false;
    }

    // The glowing-shape pass (world space): the slash apex renders as a glowing triangle +
    // trail here, since the glow renderers need their own pass outside the SpriteBatch.
    public void Draw(Matrix cam, Simulation sim, GameConfig config, float fdt)
    {
        var player = sim.Player;
        if (config.GlowTrailField)
        {
            // Primary player: route the attack glow through the reaction–diffusion
            // accumulation buffer. Always advance the field (so a finished slash keeps
            // decaying/blurring into a lingering world-anchored mark); stamp the swept
            // knife segment while an attack clip is playing.
            _glowField.BeginFrame(cam, fdt);
            if (TryAttackTipPos(player, out var tipNow))
            {
                Vector2 from = _knifeFieldActive ? _knifeFieldPrev : tipNow;
                _glowField.StampSweep(from, tipNow,
                                      AttackGlowColor(player.CurrentAction, player.CurrentActionVars));
                _knifeFieldPrev = tipNow;
                _knifeFieldActive = true;
            }
            else _knifeFieldActive = false;
            _glowField.Composite(GlowFieldIntensity);

            // Secondary players keep the lightweight primitive glow (no per-player field).
            foreach (var (p, _) in sim.SecondaryPlayers)
                if (p.CurrentAction is not SlashLikeAction || ReplacesSlash?.Invoke(p) != true)
                    RenderActionGlow(cam, p.CurrentAction, p.CurrentActionVars);
        }
        else
        {
            if (player.CurrentAction is not SlashLikeAction || ReplacesSlash?.Invoke(player) != true)
                RenderActionGlow(cam, player.CurrentAction, player.CurrentActionVars, _knifeTrail);
            foreach (var (p, _) in sim.SecondaryPlayers)
                if (p.CurrentAction is not SlashLikeAction || ReplacesSlash?.Invoke(p) != true)
                    RenderActionGlow(cam, p.CurrentAction, p.CurrentActionVars);
        }

        // Charge glow rides its own orb pass either way — it's a stationary circle on
        // the body, not a motion streak, so the reaction–diffusion field (built for
        // swept segments that linger) is the wrong tool for it.
        RenderChargeGlow(cam, player, _animator);
        RenderPulseGlow(cam, player);
        RenderBurstGlow(cam, player);
        foreach (var (p, _) in sim.SecondaryPlayers)
        {
            RenderChargeGlow(cam, p, AnimatorFor?.Invoke(p));
            RenderPulseGlow(cam, p);
            RenderBurstGlow(cam, p);
        }
    }

    // PulseAction startup compression orb + expanding wave-of-force additive halo.
    // Startup (0..HitboxStartTime): a contracting energy core pulls inward on the caster
    // and flashes white right before release. Active (HitboxStartTime..+ActiveDuration):
    // a luminous additive shockwave band rides the exact hitbox perimeter to complement
    // the crisp graphic pulse_wave sheet/sparks.
    private void RenderPulseGlow(Matrix cam, PlayerCharacter player)
    {
        if (player.CurrentAction is not PulseAction) return;
        var vars = player.CurrentActionVars;
        float t = vars.TimeInState;
        var pos = player.Body.Position;
        var hue = PulseAction.PulseColorFor(vars.IsGrounded);

        if (t < PulseAction.HitboxStartTime)
        {
            float u = MathHelper.Clamp(t / PulseAction.HitboxStartTime, 0f, 1f);
            // Contracts inward while building pressure, snapping white-hot just before detonation.
            float aura  = PlayerCharacter.Radius * MathHelper.Lerp(2.3f, 0.95f, u * u);
            float core  = PlayerCharacter.Radius * MathHelper.Lerp(0.30f, 0.85f, u);
            float inten = MathHelper.Lerp(0.28f, 0.92f, u);
            bool snap   = u > 0.82f;
            _glow.DrawChargeOrb(cam, pos, aura, core, snap ? Color.White : hue, snap ? 1.0f : inten);
            return;
        }

        float activeEnd = PulseAction.HitboxStartTime + PulseAction.HitboxActiveDuration;
        if (t <= activeEnd + 3f / 60f)
        {
            float u = MathHelper.Clamp((t - PulseAction.HitboxStartTime) / PulseAction.HitboxActiveDuration, 0f, 1f);
            float r = MathHelper.Lerp(PulseAction.StartRadius, PulseAction.EndRadius + 4f, u);
            float fade = t <= activeEnd
                ? MathHelper.Lerp(0.75f, 0.34f, u * u)
                : MathHelper.Lerp(0.34f, 0f, (t - activeEnd) / (3f / 60f));
            float thick = MathHelper.Lerp(15f, 7f, u);
            _glow.DrawPulseWaveRing(cam, pos, r, thick, hue, fade);
            // Brief bright core afterglow on the first 4 frames of detonation.
            if (u < 0.25f)
            {
                float cFade = 1f - u / 0.25f;
                _glow.DrawChargeOrb(cam, pos, PlayerCharacter.Radius * (1.2f + 1.0f * u),
                                    PlayerCharacter.Radius * 0.55f * cFade, Color.White, 0.65f * cFade);
            }
        }
    }

    // BurstAction startup compression flash + expanding directional force-fan additive halo.
    // Startup (0..HitboxStartTime): compact orb compresses at NearCenter ahead of the player
    // and snaps white-hot right before detonation. Active (HitboxStartTime..+Near+Fan):
    // point-blank core flash followed by a tapered directional shockwave arc riding BurstDist.
    private void RenderBurstGlow(Matrix cam, PlayerCharacter player)
    {
        if (player.CurrentAction is not BurstAction) return;
        var vars = player.CurrentActionVars;
        float t = vars.TimeInState;
        var aim = vars.AttackDir.LengthSquared() > 1e-6f ? vars.AttackDir : Vector2.UnitX;
        var origin = BurstAction.NearCenter(player.Body.Position, aim);
        var hue = BurstAction.BurstColorFor(vars.IsGrounded);
        float chargeScale = BurstAction.VisualReachScale(vars.ChargeBoost);

        if (t < BurstAction.HitboxStartTime)
        {
            float u = MathHelper.Clamp(t / BurstAction.HitboxStartTime, 0f, 1f);
            float aura  = PlayerCharacter.Radius * MathHelper.Lerp(1.6f, 0.85f, u * u) * MathHelper.Lerp(1f, 1.25f, vars.ChargeBoost);
            float core  = PlayerCharacter.Radius * MathHelper.Lerp(0.28f, 0.72f, u);
            float inten = MathHelper.Lerp(0.35f, 0.95f, u);
            bool snap   = u > 0.75f;
            _glow.DrawChargeOrb(cam, origin, aura, core, snap ? Color.White : hue, snap ? 1.0f : inten);
            return;
        }

        float activeEnd = BurstAction.FanStartTime + BurstAction.HitboxActiveDuration;
        if (t <= activeEnd + 2f / 60f)
        {
            float totalActive = BurstAction.NearDuration + BurstAction.HitboxActiveDuration;
            float u = MathHelper.Clamp((t - BurstAction.HitboxStartTime) / totalActive, 0f, 1f);
            float r = t < BurstAction.FanStartTime
                ? MathHelper.Lerp(BurstAction.SegmentHalfSize * 0.75f, BurstAction.StartDist + 4f,
                                  (t - BurstAction.HitboxStartTime) / BurstAction.NearDuration) * chargeScale
                : BurstAction.BurstDist(t, vars.ChargeBoost) + BurstAction.SegmentHalfSize * 0.65f;
            float fade = t <= activeEnd
                ? MathHelper.Lerp(0.82f, 0.36f, u * u)
                : MathHelper.Lerp(0.36f, 0f, (t - activeEnd) / (2f / 60f));
            float thick = MathHelper.Lerp(14f, 6.5f, u) * MathHelper.Lerp(1f, 1.2f, vars.ChargeBoost);
            float centerAngle = MathF.Atan2(aim.Y, aim.X);
            _glow.DrawBurstWaveArc(cam, origin, r, centerAngle, BurstAction.FanHalfAngle + 0.28f, thick, hue, fade);

            // Crisp detonation core flash across the point-blank near window.
            if (u < 0.32f)
            {
                float cFade = 1f - u / 0.32f;
                _glow.DrawChargeOrb(cam, origin, PlayerCharacter.Radius * (1.1f + 0.8f * u) * chargeScale,
                                    PlayerCharacter.Radius * 0.58f * cFade, Color.White, 0.75f * cFade);
            }
        }
    }

    // The stab-charge wind-up (RecoveryAction's ready posture): a circle of glow
    // centred on the weapon hand (ChargeCenter) that intensifies and widens along the charge curve, snaps
    // to a white flash through the release sweet spot, and dims to the settle level
    // on an overhold. All inputs are sim state (vars.TimeInState is the charge
    // clock), so the effect is deterministic and rollback-consistent; hue matches
    // the stab the charge becomes (gold grounded / purple airborne).
    private void RenderChargeGlow(Matrix cam, PlayerCharacter player, CharacterAnimator anim)
    {
        if (player.CurrentAction is not RecoveryAction) return;
        var vars = player.CurrentActionVars;
        if (!vars.Charging) return;

        float t = vars.TimeInState;
        float f = RecoveryAction.ChargeFraction(t);
        // Slow breath so the orb reads as building energy rather than a static decal.
        float pulse = 0.92f + 0.08f * MathF.Sin(t * MathF.PI * 4f);
        float aura  = PlayerCharacter.Radius * (1.1f + 1.2f * f) * pulse;
        float core  = PlayerCharacter.Radius * (0.25f + 0.45f * f);
        var   hue   = vars.IsGrounded ? Color.Goldenrod : Color.MediumPurple;
        float inten = 0.25f + 0.55f * f;
        if (RecoveryAction.InSweetSpot(t))
        {
            hue    = Color.White;
            inten  = 1f;
            aura  *= 1.25f;
        }
        _glow.DrawChargeOrb(cam, ChargeCenter(player, anim, _skeletonScale), aura, core, hue, inten);
    }

    // Where the stab charge gathers: the weapon hand — the knife bone's origin on the
    // drawn (live) pose — falling back to the body centre with no animator or no knife.
    internal static Vector2 ChargeCenter(PlayerCharacter player, CharacterAnimator anim, float scale)
    {
        if (anim != null && anim.TryBoneOrigin(KnifeBone, RigRoot(player, anim, scale),
                                               anim.DisplayFacing, out var hand))
            return hand;
        return player.Body.Position;
    }

    // The world position the attack glow chases this frame, or false when no attack clip
    // is easing in. Render-only: reads sim action state + the live pose, writes nothing.
    //   • Stab: the SIM thrust tip (body + StabDir · TipExt) — the SAME point the hurtbox
    //     now extends to — so the glowing sphere leads the spear out PAST the hand. The
    //     knife bone only travels a fraction of the reach, so welding to it (as a slash
    //     does) left the glow stalling short; tracking the tip shoots it to full reach in
    //     lock-step with the dig. Clamped to ≥0 so it never dips behind the body during
    //     the wind-up draw.
    //   • Slash: the animated knife bone, read from the LIVE pose so the streak follows
    //     the authored arc (upper body stiffens during the overlay, so the live rig keeps
    //     most of the sweep). Same rig root the Draw path uses (com-anchored sole drop).
    private bool TryAttackTipPos(PlayerCharacter player, out Vector2 tip)
    {
        tip = default;
        if (SwingFxDraws(player.CurrentAction)) return false;
        if (player.CurrentAction is SlashLikeAction && ReplacesSlash?.Invoke(player) == true) return false;
        return TryAttackTipPos(player, _animator, _skeletonScale, out tip);
    }

    // The same tip, for any player/animator pair and regardless of whether a sprite
    // attachment replaces the slash glow — the blade-spark trail (MotionFxSystem) rides
    // the knife whichever way the slash itself is drawn.
    internal static bool TryAttackTipPos(PlayerCharacter player, CharacterAnimator anim, float scale,
                                         out Vector2 tip)
    {
        tip = default;
        if (!anim.OverlayActive) return false;

        // The whip kick's tip is the same sim construct (body + StabDir · TipExt).
        if (player.CurrentAction is StabAction or AirWhipKick)
        {
            var v = player.CurrentActionVars;
            if (v.StabDir.LengthSquared() < 1e-6f) return false;
            var from = player.CurrentAction is AirWhipKick
                ? AirWhipKick.LineOrigin(player.Body.Position) : player.Body.Position;
            tip = from + v.StabDir * MathF.Max(v.TipExt, 0f);
            return true;
        }
        if (player.CurrentAction is SlashLikeAction)
            return anim.TryBoneOrigin(KnifeBone, RigRoot(player, anim, scale),
                                      anim.DisplayFacing, out tip, fromOverlay: false);
        return false;
    }

    // World position to place a rig's root so the drawn pose lines up with the player's
    // body. Preferred: anchor the clip's bundled center-of-mass reference point (its
    // "com" addition) onto the physics body — the polygon centroid IS the real COM — so
    // the pose's feet land where authored relative to it (a run's flight tuck genuinely
    // leaves the ground). Clips that don't author a COM fall back to the legacy rule:
    // drop the rig until the current pose's lowest point rests on the ground line.
    public static Vector2 RigRoot(PlayerCharacter player, CharacterAnimator anim, float scale)
        => RigRoot(player.Body.Position, anim.DisplayFacing, anim, scale);

    // Overload for hosts without a live PlayerCharacter (the offline take viewer replays
    // recorded samples): same anchoring math from just the body position + facing.
    public static Vector2 RigRoot(Vector2 bodyPos, int facing, CharacterAnimator anim, float scale)
    {
        if (anim.TryComReference(out var com))
            // The com anchor is the baseline (BodyPath.RootOffset — the one placement contract
            // the solve shares); the solver adds its solved root offset on top —
            // VerticalOffset δ (the body's bob that keeps the planted foot grounded during
            // stance, back to baseline in flight) and HorizontalOffset d.x (the slight fore-aft
            // sway that absorbs no-slip at a planted foot's horizontal turning point). Both are
            // 0 on frames with no solve.
            return bodyPos + BodyPath.RootOffset(com, facing, scale)
                 + new Vector2(anim.HorizontalOffset, anim.VerticalOffset);

        float groundY = bodyPos.Y + 2f * PlayerCharacter.Radius;
        return new Vector2(bodyPos.X, groundY - anim.CurrentSoleY() * scale);
    }

    // The glow color for an attack: per-action (slash hue, stab gold/purple by stance).
    internal static Color AttackGlowColor(ActionState action, in ActionVars vars) => action switch
    {
        SlashLikeAction slash => slash.SlashGlowColor,
        StabAction      stab  => stab.StabColorFor(vars.IsGrounded),
        AirWhipKick     kick  => kick.KickGlowColor,
        _                    => Color.White,
    };

    // Render the glowing-shape effect for an attack: a slash sweeps a glowing triangle, a
    // stab drives a glowing sphere, each trailing a colored aura streak. `knifeTrail`
    // (primary player only) anchors the streak to the animated knife bone so it follows
    // the authored motion; when it's empty (an attack with no authored clip) it falls back
    // to the action's own hitbox-driven trail.
    private void RenderActionGlow(Matrix cam, ActionState action, in ActionVars vars, Trail knifeTrail = null)
    {
        if (SwingFxDraws(action)) return;
        if (action is SlashLikeAction slash)
        {
            Trail t = (knifeTrail != null && knifeTrail.Count >= 2) ? knifeTrail : slash.SlashTrail;
            _glow.DrawTrailRibbon(cam, t, slash.SlashGlowColor, headWidth: 24f, intensity: 0.85f);
        }
        else if (action is StabAction stab) 
        {
            // Prefer the animated knife path (so the streak follows the authored thrust);
            // fall back to the sim's hitbox-driven tip when there's no clip / knife trail.
            Trail t = (knifeTrail != null && knifeTrail.Count >= 2) ? knifeTrail : stab.TipTrail;
            _glow.DrawTrailRibbon(cam, t, stab.StabColorFor(vars.IsGrounded),
                                  headWidth: 19f, intensity: 0.85f, widthTaper: 0.9f);
        }
        else if (action is AirWhipKick kick)
        {
            // Thinner head than the stab's: the streak should read as the kick's line.
            Trail t = (knifeTrail != null && knifeTrail.Count >= 2) ? knifeTrail : kick.TipTrail;
            _glow.DrawTrailRibbon(cam, t, kick.KickGlowColor,
                                  headWidth: 10f, intensity: 0.85f, widthTaper: 0.9f);
        }
    }
}
