using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;

namespace MTile.Tests;

public class CharacterAnimatorTests
{
    // Exercises the ACTUAL authored SkeletonStates/walk.json (not a synthetic clip),
    // so a mislabeled/mis-facing real file is caught. Walking forward must advance the
    // cadence; a frozen total means the labeled stance foot sweeps the wrong way.
    [Fact]
    public void RealWalkJson_AdvancesPhase_WhenWalkingForward()
    {
        string dir = FindStatesDir();
        var walk = AnimationStore.LoadAll(dir).Find(d => d.Name == "walk");
        Assert.True(walk != null, $"walk.json not found under {dir}");

        var skel = SkeletonExamples.Biped();
        // 25 px/s sits in the walk band (12 < v < 40) so SelectClip picks the authored
        // walk clip rather than escalating to Run.
        float right = RunRealClip(skel, walk, +1, 25f);
        float left  = RunRealClip(skel, walk, -1, 25f);

        // Threshold targets the "froze" failure mode (Δφ ≈ 0 every frame because the
        // stance foot label is on the wrong foot). Not gating on amplitude — that's
        // a function of authored Tx tuning that drifts as the clip is iterated on.
        Assert.True(right > 0.15f, $"walking RIGHT froze / barely advanced (total phase {right:0.000})");
        Assert.True(left  > 0.15f, $"walking LEFT froze / barely advanced (total phase {left:0.000})");
    }

    // The authored SkeletonStates/run.json must also advance the cadence both ways at a
    // run-band speed (so SelectClip escalates Walk -> Run).
    [Fact]
    public void RealRunJson_AdvancesPhase_BothDirections()
    {
        string dir = FindStatesDir();
        var run = AnimationStore.LoadAll(dir).Find(d => d.Name == "run");
        Assert.True(run != null, $"run.json not found under {dir}");

        var skel = SkeletonExamples.Biped();
        Assert.True(RunRealClip(skel, run, +1, 90f) > 0.5f, "run froze walking right");
        Assert.True(RunRealClip(skel, run, -1, 90f) > 0.5f, "run froze walking left");
    }

    // The authored SkeletonStates/crouchwalk.json: a crouched sample moving in the
    // crouch-walk band (12 < v < CrouchMaxWalkSpeed 50) must select CrouchWalk and
    // advance the cadence both ways, like Walk/Run.
    [Fact]
    public void RealCrouchWalkJson_AdvancesPhase_BothDirections()
    {
        string dir = FindStatesDir();
        var cw = AnimationStore.LoadAll(dir).Find(d => d.Name == "crouchwalk");
        Assert.True(cw != null, $"crouchwalk.json not found under {dir}");

        var skel = SkeletonExamples.Biped();
        Assert.True(RunRealClip(skel, cw, +1, 30f, AnimTag.Crouch) > 0.15f, "crouch-walk froze moving right");
        Assert.True(RunRealClip(skel, cw, -1, 30f, AnimTag.Crouch) > 0.15f, "crouch-walk froze moving left");
    }

    // AnimTag.LedgeGrab must resolve to the authored hang.json. Before it existed the tag
    // fell through to AnimClip.Fall (an explicit placeholder in SelectClip), so this pins
    // the wiring: tag -> Hang -> a clip that is actually bound. An unbound AnimClip throws
    // in SampleClip, so reaching the assert at all is most of the test.
    [Fact]
    public void LedgeGrabTag_SelectsAuthoredHangClip()
    {
        var anim = RealAnimator();
        // Vy oscillates as the hang spring rings down — the pre-Hang failure mode was the
        // generic `Vy < 0 ? Jump : Fall` flipping the clip every frame. Hang must be stable
        // across the sign change.
        for (int i = 0; i < 8; i++)
        {
            float vy = (i % 2 == 0) ? -30f : 20f;
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, new Vector2(0f, vy), 1, false, "LedgeGrabState", "", 1f / 60f,
                tag: AnimTag.LedgeGrab));
            Assert.Equal(AnimClip.Hang, anim.State.Clip);
        }
    }

    // AnimTag.Stunned must resolve to the authored hitstun.json, and must WIN over the
    // grounded speed checks: knockback leaves the body sliding in the walk band while
    // stunned, which would otherwise pick Walk/WalkBack and hide the flinch entirely.
    [Fact]
    public void StunnedTag_SelectsHitstunClip_EvenWhileSlidingAtWalkSpeed()
    {
        var anim = RealAnimator();
        foreach (float vx in new[] { 0f, 25f, -25f })
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, new Vector2(vx, 0f), 1, true, "StunnedState", "", 1f / 60f,
                tag: AnimTag.Stunned));
            Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
        }
    }

    // ─── the landing window (LandingDriver) ─────────────────────────────────────────────
    // These pin CLIP SELECTION, not clip content, so they stand up while the library is
    // stub poses: the driver only needs Land to be BOUND. There was no coverage here at all
    // while the window lived in the core as CharacterAnimState.LandTime.

    // A touchdown that settles into the idle band plays the authored Land one-shot, then
    // hands back to Idle once the window closes. The exact boundary frame is a tuning knob
    // (LandingDriver.LandWindow vs the accumulated dt), so this asserts well inside and well
    // outside it, never the frame it flips.
    [Fact]
    public void Touchdown_IntoTheIdleBand_PlaysLand_ThenReturnsToIdle()
    {
        var anim = RealAnimator();
        Fall(anim, 5);

        for (int i = 0; i < 13; i++)   // ≈0.217s, inside the 0.30s window
        {
            Ground(anim, 0f);
            Assert.Equal(AnimClip.Land, anim.State.Clip);
        }
        for (int i = 0; i < 7; i++) Ground(anim, 0f);   // carry past the window
        Assert.Equal(AnimClip.Idle, anim.State.Clip);
    }

    // ─── the turning attack (AnimationDocument.FlipAt) ─────────────────────────────────
    // AirWhipKick flips the sim's Facing on Enter, but its clip winds up facing the OLD way
    // and turns at FlipAt: the rig is drawn in the opposite facing until then, and in the
    // sim's facing after — on both sides, so a left-facing turn mirrors a right-facing one.
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void TurningClip_DrawsTheOldFacing_UntilFlipAt(int simFacing)
    {
        var anim = RealAnimator();
        Fall(anim, 5);
        float flipAt = anim.ActionClipFlipAt("AirWhipKick")
                       ?? throw new Xunit.Sdk.XunitException("airwhipkick.json has no FlipAt");
        anim.Update(SpinStab(simFacing, flipAt * 0.5f));
        Assert.Equal(-simFacing, anim.DisplayFacing);
        anim.Update(SpinStab(simFacing, MathF.Min(1f, flipAt + 0.1f)));
        Assert.Equal(simFacing, anim.DisplayFacing);
    }

    // A clip without FlipAt never touches the drawn facing.
    [Fact]
    public void NonTurningClip_DrawsTheSimFacing()
    {
        var anim = RealAnimator();
        Fall(anim, 5);
        anim.Update(new CharacterAnimSample(Vector2.Zero, new Vector2(0f, 120f), -1, false,
            "FallingState", "StabAction", 1f / 60f, actionProgress: 0.1f));
        Assert.Equal(-1, anim.DisplayFacing);
    }

    private static CharacterAnimSample SpinStab(int facing, float progress)
        => new(Vector2.Zero, new Vector2(0f, 120f), facing, false, "FallingState", "AirWhipKick",
               1f / 60f, actionProgress: progress);

    // ─── the airborne launches (LaunchClipDriver) ────────────────────────────────────────
    // DoubleJumpingState ends long before its tuck-and-push clip does (a tapped jump lasts a
    // frame or two), so the clip must outlive the tag while the body is still airborne and
    // untagged — and hand back to the generic Jump once it has played out.
    [Fact]
    public void DoubleJump_OutlivesItsState_ThenHandsBackToJump()
    {
        var anim = RealAnimator();
        Fall(anim, 5);
        for (int i = 0; i < 2; i++)   // a tapped double jump: two frames of the state
        {
            Rise(anim, AnimTag.DoubleJump);
            Assert.Equal(AnimClip.DoubleJump, anim.State.Clip);
        }
        for (int i = 0; i < 15; i++)  // ≈0.28s total, inside the 0.36s window
        {
            Rise(anim, AnimTag.None);
            Assert.Equal(AnimClip.DoubleJump, anim.State.Clip);
        }
        for (int i = 0; i < 8; i++) Rise(anim, AnimTag.None);   // carry past the window
        Assert.Equal(AnimClip.Jump, anim.State.Clip);
    }

    // The wall kick holds the same way.
    [Fact]
    public void WallJump_OutlivesItsState_ThenHandsBackToJump()
    {
        var anim = RealAnimator();
        Fall(anim, 5);
        Rise(anim, AnimTag.WallJump);
        for (int i = 0; i < 15; i++)  // inside the 0.35s window
        {
            Rise(anim, AnimTag.None);
            Assert.Equal(AnimClip.WallJumpKick, anim.State.Clip);
        }
        for (int i = 0; i < 8; i++) Rise(anim, AnimTag.None);
        Assert.Equal(AnimClip.Jump, anim.State.Clip);
    }

    // A tagged state cuts the held double jump short: grabbing a wall mid-tuck slides.
    [Fact]
    public void DoubleJump_Hold_YieldsToATaggedState()
    {
        var anim = RealAnimator();
        Fall(anim, 5);
        Rise(anim, AnimTag.DoubleJump);
        Rise(anim, AnimTag.None);
        Rise(anim, AnimTag.WallSlide);
        Assert.Equal(AnimClip.WallSlide, anim.State.Clip);
    }

    private static void Rise(CharacterAnimator anim, AnimTag tag)
        => anim.Update(new CharacterAnimSample(
            Vector2.Zero, new Vector2(0f, -150f), 1, false, "DoubleJumpingState", "", 1f / 60f,
            tag: tag));

    // Landing into a walk keeps the locomotion cycle — the feet are already cycling and a
    // one-shot would stutter them. Same band GroundLocomotionDriver picks Idle for, which is
    // why LandingDriver tests against its threshold rather than a second copy.
    [Fact]
    public void Touchdown_AboveTheIdleBand_KeepsLocomotion()
    {
        var anim = RealAnimator();
        Fall(anim, 5);
        for (int i = 0; i < 5; i++)
        {
            Ground(anim, GroundLocomotionDriver.WalkSpeedThreshold * 2f);
            Assert.Equal(AnimClip.Walk, anim.State.Clip);
        }
    }

    // A character first observed already standing has not "just landed": the animator has no
    // airborne frame behind it, and seeding AnimHistory.GroundedTime large is what keeps a
    // spawn from opening on a landing. (The old LandTime got this by only arming on an
    // observed edge — worth a test now that it is a measurement instead.)
    [Fact]
    public void GroundedSpawn_DoesNotPlayLand()
    {
        var anim = RealAnimator();
        for (int i = 0; i < 4; i++)
        {
            Ground(anim, 0f);
            Assert.Equal(AnimClip.Idle, anim.State.Clip);
        }
    }

    // ─── knockback skids (SkidMotion) ───────────────────────────────────────────────────
    // A grounded shove leaves the FSM in Standing/Crouched; without the skid clips the body's
    // over-cap speed reads as locomotion and the cadence tip-toes. The shove (Knockback flag)
    // plays the skid; it holds past the flag while the body is still faster than the stance can
    // move itself, then hands back to locomotion.
    [Fact]
    public void StandingKnockback_PlaysSkid_HoldsWhileOverWalkCap_ThenReturnsToLocomotion()
    {
        var anim = RealAnimator();
        float cap = MovementConfig.Current.MaxWalkSpeed * SkidMotion.HoldSpeedMargin;
        for (int i = 0; i < 4; i++) Ground(anim, 0f);

        Shoved(anim, -150f, AnimTag.None, knockback: true);
        Assert.Equal(AnimClip.Skid, anim.State.Clip);
        Shoved(anim, -(cap + 10f), AnimTag.None, knockback: false);   // flag gone, still sliding
        Assert.Equal(AnimClip.Skid, anim.State.Clip);
        Shoved(anim, -(cap - 10f), AnimTag.None, knockback: false);   // walkable speed again
        Assert.NotEqual(AnimClip.Skid, anim.State.Clip);
    }

    [Fact]
    public void CrouchedKnockback_PlaysCrouchSkid_ThenCrouchWalk()
    {
        var anim = RealAnimator();
        float cap = MovementConfig.Current.CrouchMaxWalkSpeed * SkidMotion.HoldSpeedMargin;

        Shoved(anim, -150f, AnimTag.Crouch, knockback: true);
        Assert.Equal(AnimClip.CrouchSkid, anim.State.Clip);
        Shoved(anim, -(cap + 10f), AnimTag.Crouch, knockback: false);
        Assert.Equal(AnimClip.CrouchSkid, anim.State.Clip);
        Shoved(anim, -(cap - 10f), AnimTag.Crouch, knockback: false);
        Assert.Equal(AnimClip.CrouchWalk, anim.State.Clip);
    }

    // Speed alone never starts a skid: a fast self-propelled run is still the run.
    [Fact]
    public void FastRun_WithoutKnockback_IsNotASkid()
    {
        var anim = RealAnimator();
        for (int i = 0; i < 6; i++) Ground(anim, 150f);
        Assert.Equal(AnimClip.Run, anim.State.Clip);
    }

    // ─── combat hit recoil (HitRecoilDriver) ────────────────────────────────────────────
    [Fact]
    public void CombatHitRecoil_GroundHitstopAndPostThaw_PlaysHitstunThenTransitionsToSkid()
    {
        var anim = RealAnimator();
        for (int i = 0; i < 4; i++) Ground(anim, 0f);
        Assert.Equal(AnimClip.Idle, anim.State.Clip);

        // During hitstop freeze, body velocity is zeroed by PreStep — victim must still
        // recoil in Hitstun rather than freezing bolt upright in Idle.
        for (int f = 0; f < 8; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "", 1f / 60f,
                knockback: true, hitRecoil: true, lastHitFrame: 10, hitstopFrozen: true));
            Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
        }

        // Immediately after hitstop thaws into a fast ground shove, Hitstun holds through
        // GroundSlideRecoilWindow before handing off to Skid.
        int recoilFrames = (int)(HitRecoilDriver.GroundSlideRecoilWindow * 60f);
        for (int f = 0; f < recoilFrames - 1; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, new Vector2(-180f, 0f), 1, true, "StandingState", "", 1f / 60f,
                knockback: true, hitRecoil: true, lastHitFrame: 10, hitstopFrozen: false));
            Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
        }

        // Past the recoil window while still sliding fast -> transitions smoothly into Skid.
        for (int f = 0; f < 4; f++)
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, new Vector2(-180f, 0f), 1, true, "StandingState", "", 1f / 60f,
                knockback: true, hitRecoil: true, lastHitFrame: 10, hitstopFrozen: false));
        Assert.Equal(AnimClip.Skid, anim.State.Clip);
    }

    [Fact]
    public void CombatHitRecoil_AirborneNonTumbleHit_PlaysHitstunInsteadOfFall()
    {
        var anim = RealAnimator();
        Fall(anim, 4);
        Assert.Equal(AnimClip.Fall, anim.State.Clip);

        // Airborne hit during hitstop and post-thaw (non-tumble juggle) must play Hitstun.
        for (int f = 0; f < 5; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, 1, false, "FallingState", "", 1f / 60f,
                knockback: true, hitRecoil: true, lastHitFrame: 20, hitstopFrozen: true));
            Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
        }
        for (int f = 0; f < 10; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, new Vector2(-90f, 60f), 1, false, "FallingState", "", 1f / 60f,
                knockback: true, hitRecoil: true, lastHitFrame: 20, hitstopFrozen: false));
            Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
        }
    }

    [Fact]
    public void CombatHitRecoil_LauncherTumble_PlaysHitstunDuringHitstopThenYieldsToTumble()
    {
        var anim = RealAnimator();
        for (int f = 0; f < 6; f++)
        {
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, 1, false, "TumbleState", "", 1f / 60f,
                tag: AnimTag.Tumble, knockback: true, hitRecoil: true, lastHitFrame: 30, hitstopFrozen: true));
            Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
        }

        // The moment hitstop thaws, launched victims yield to Tumble.
        anim.Update(new CharacterAnimSample(
            Vector2.Zero, new Vector2(-240f, -160f), 1, false, "TumbleState", "", 1f / 60f,
            tag: AnimTag.Tumble, knockback: true, hitRecoil: true, lastHitFrame: 30, hitstopFrozen: false));
        Assert.Equal(AnimClip.Tumble, anim.State.Clip);
    }

    [Fact]
    public void CombatHitRecoil_ComboRehit_RestartsHitstunClipTime()
    {
        var anim = RealAnimator();
        for (int f = 0; f < 8; f++)
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "", 1f / 60f,
                knockback: true, hitRecoil: true, lastHitFrame: 100, hitstopFrozen: false));
        Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
        Assert.True(anim.State.ClipTime > 0.08f);

        // Second hit lands (new LastHitFrame) -> ClipTime resets to 0 to snap recoil again.
        anim.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "", 1f / 60f,
            knockback: true, hitRecoil: true, lastHitFrame: 108, hitstopFrozen: true));
        Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
        Assert.Equal(0f, anim.State.ClipTime, 4);
    }

    [Fact]
    public void CombatHitRecoil_SnapsToPeakRecoilOnFrame0_AndHoldsDuringHitstopFreeze()
    {
        var anim = RealAnimator();
        // Prime in Idle so the prior emitted pose is upright.
        for (int f = 0; f < 5; f++)
            anim.Update(new CharacterAnimSample(Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "", 1f / 60f));

        int chestIdx = anim.Skeleton.IndexOf("chest");
        int headIdx  = anim.Skeleton.IndexOf("head");
        Assert.True(chestIdx >= 0 && headIdx >= 0);

        // Impact frame (hitstop freeze): must snap immediately to peak backward recoil on frame 0
        // (no multi-frame ease lag, no upright t=0).
        anim.Update(new CharacterAnimSample(
            Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "", 1f / 60f,
            knockback: true, hitRecoil: true, lastHitFrame: 200, hitstopFrozen: true));
        Assert.Equal(AnimClip.Hitstun, anim.State.Clip);
        Assert.Equal(0f, anim.State.ClipTime, 4);
        Assert.True(anim.Pose.Local[chestIdx].Rotation < -2.10f,
                    $"frame-0 impact should snap torso back (< -2.10), got {anim.Pose.Local[chestIdx].Rotation:F3}");
        Assert.True(anim.Pose.Local[headIdx].Rotation < -0.45f,
                    $"frame-0 impact should whip head back (< -0.45), got {anim.Pose.Local[headIdx].Rotation:F3}");

        // While hitstop remains frozen, ClipTime holds at 0 so the impact pose freezes on screen.
        for (int f = 0; f < 4; f++)
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "", 1f / 60f,
                knockback: true, hitRecoil: true, lastHitFrame: 200, hitstopFrozen: true));
        Assert.Equal(0f, anim.State.ClipTime, 4);

        // Once hitstop thaws, ClipTime advances through recovery.
        for (int f = 0; f < 6; f++)
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "", 1f / 60f,
                knockback: true, hitRecoil: true, lastHitFrame: 200, hitstopFrozen: false));
        Assert.True(anim.State.ClipTime > 0.08f, $"ClipTime should advance after hitstop thaws, got {anim.State.ClipTime:F3}");
    }

    [Theory]
    [InlineData(AnimTag.Parkour,  AnimClip.Parkour)]
    [InlineData(AnimTag.Mantle,   AnimClip.Mantle)]
    [InlineData(AnimTag.ArcJump,  AnimClip.ArcJump)]
    [InlineData(AnimTag.Dropdown, AnimClip.Dropdown)]
    public void ProgressDrivenMoves_SampleFromMovementProgress_NotElapsedClock(AnimTag tag, AnimClip expectedClip)
    {
        var anim = RealAnimator();
        int chestIdx = anim.Skeleton.IndexOf("chest");
        // Hold MovementProgress at 0.1 for several frames -> pose settles to t=0.1
        for (int f = 0; f < 20; f++)
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, 1, false, "ClimbState", "", 1f / 60f,
                movementProgress: 0.1f, tag: tag));
        Assert.Equal(expectedClip, anim.State.Clip);
        float rotEarly = anim.Pose.Local[chestIdx].Rotation;

        // Advance MovementProgress to 0.85 -> pose tracks the new spatial progress
        for (int f = 0; f < 20; f++)
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, Vector2.Zero, 1, false, "ClimbState", "", 1f / 60f,
                movementProgress: 0.85f, tag: tag));
        Assert.Equal(expectedClip, anim.State.Clip);
        Assert.NotEqual(rotEarly, anim.Pose.Local[chestIdx].Rotation);
    }

    private static void Shoved(CharacterAnimator anim, float vx, AnimTag tag, bool knockback)
    {
        for (int i = 0; i < 3; i++)
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, new Vector2(vx, 0f), 1, true,
                tag == AnimTag.Crouch ? "CrouchedState" : "StandingState", "", 1f / 60f,
                tag: tag, knockback: knockback));
    }

    private static void Fall(CharacterAnimator anim, int frames)
    {
        for (int i = 0; i < frames; i++)
            anim.Update(new CharacterAnimSample(
                Vector2.Zero, new Vector2(0f, 120f), 1, false, "FallingState", "", 1f / 60f));
    }

    private static void Ground(CharacterAnimator anim, float vx)
        => anim.Update(new CharacterAnimSample(
            Vector2.Zero, new Vector2(vx, 0f), 1, true, "StandingState", "", 1f / 60f));

    // An animator bound to every authored clip, as the game builds it.
    private static CharacterAnimator RealAnimator()
    {
        string dir = FindStatesDir();
        var clips = AnimationStore.LoadAll(dir);
        Assert.NotEmpty(clips);
        return new CharacterAnimator(SkeletonExamples.Biped(), 0.6f, clips);
    }

    // Simulate moving in `facing` direction at `speed` px/s for 40 frames; return the
    // unwrapped phase total. The clip is bound by its Type, so SelectClip must resolve
    // to that clip for the speed used.
    private static float RunRealClip(Skeleton skel, AnimationDocument clip, int facing, float speed,
                                     AnimTag tag = AnimTag.None)
    {
        var anim = new CharacterAnimator(skel, 0.6f, new[] { clip });
        float dt = 1f / 60f, vx = speed * facing, x = 0f, prev = anim.State.Phase, total = 0f;
        for (int i = 0; i < 40; i++)
        {
            x += vx * dt;
            anim.Update(new CharacterAnimSample(
                new Vector2(x, 0f), new Vector2(vx, 0f), facing, true, "WalkState", "", dt, tag: tag));
            float p = anim.State.Phase, d = p - prev;
            if (d < -0.5f) d += 1f;
            total += d;
            prev = p;
        }
        return total;
    }

    private static string FindStatesDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null)
        {
            string c = Path.Combine(d.FullName, "SkeletonStates", "biped");
            if (Directory.Exists(c)) return c;
            d = d.Parent;
        }
        return "SkeletonStates/biped";
    }

    // Walking forward with a contact-labeled walk clip should advance the phase via
    // the cadence solver. Regression guard for the "frozen animation" bug: if the
    // planted foot is the one sweeping *forward* (wrong stance foot), the forward-only
    // solver can't cancel the body's motion and returns Δφ = 0 every frame.
    [Fact]
    public void Cadence_AdvancesPhase_WhenWalkingForward()
    {
        var skel = SkeletonExamples.Biped();
        // vx is in the run band, so bind a Run clip too (escalation has no procedural fallback).
        var anim = new CharacterAnimator(skel, 0.6f, new[] { BuildWalkClip(skel), BuildRunClip(skel) });

        float dt = 1f / 60f, vx = 120f, x = 0f, prev = anim.State.Phase, total = 0f;
        for (int i = 0; i < 30; i++)
        {
            x += vx * dt;
            anim.Update(new CharacterAnimSample(
                new Vector2(x, 0f), new Vector2(vx, 0f), +1, true, "WalkState", "", dt));

            float p = anim.State.Phase;
            float d = p - prev;
            if (d < -0.5f) d += 1f;   // unwrap the cycle boundary
            total += d;
            prev = p;
        }

        Assert.True(total > 1f, $"phase should sweep multiple cycles while walking; advanced only {total}");
    }

    // Cadence is distance-driven: faster movement advances more phase over the same
    // time ("the pace of running matches the player's movement"). The scaling is
    // sub-linear here because the authored stance foot traces an arc (its Y changes),
    // and a 1-DOF phase knob can't cancel both axes — that residual is what IK
    // (Phase 5) removes. So we assert clear responsiveness, not exact linearity.
    [Fact]
    public void Cadence_RateScalesWithSpeed()
    {
        var skel = SkeletonExamples.Biped();
        // Both speeds stay in the walk band (< RunSpeedThreshold) so SelectClip keeps
        // the synthetic Walk clip rather than escalating to Run.
        float slow = WalkPhase(skel, 20f, 30);
        float fast = WalkPhase(skel, 35f, 30);

        Assert.True(slow > 0.2f, $"slow walk barely advanced ({slow})");
        Assert.InRange(fast / slow, 1.25f, 2.3f);
    }

    // Across many foot swaps the phase should keep advancing within the per-frame
    // bound and never stall for more than the initial capture frame — the feathered
    // crossover should not reintroduce the swap freeze.
    [Fact]
    public void Cadence_AdvancesSmoothly_AcrossSwaps()
    {
        var skel = SkeletonExamples.Biped();
        // vx is in the run band, so bind a Run clip too (escalation has no procedural fallback).
        var anim = new CharacterAnimator(skel, 0.6f, new[] { BuildWalkClip(skel), BuildRunClip(skel) });

        float dt = 1f / 60f, vx = 140f, x = 0f, prev = anim.State.Phase, maxStep = 0f;
        int stalls = 0;
        for (int i = 0; i < 60; i++)
        {
            x += vx * dt;
            anim.Update(new CharacterAnimSample(
                new Vector2(x, 0f), new Vector2(vx, 0f), +1, true, "WalkState", "", dt));
            float p = anim.State.Phase, d = p - prev;
            if (d < -0.5f) d += 1f;
            maxStep = MathF.Max(maxStep, d);
            if (d < 1e-4f) stalls++;
            prev = p;
        }

        Assert.True(maxStep <= 0.25f + 1e-3f, $"phase step exceeded the bound: {maxStep}");
        Assert.True(stalls <= 2, $"phase stalled on {stalls} frames (swap freeze regression?)");
    }

    // Regression: in LedgeGrabState the body's velocity is governed by a spring +
    // damper around the hang Y. Vy oscillates between negative and zero each frame
    // as the ring-down settles (e.g. −30, 0, −20, 0, ...). The clip-selector used
    // to pick `Vy < 0 ? Jump : Fall` for any airborne state, so the clip flipped
    // every frame and produced a visible Jump/Fall flicker. The animator must now
    // recognise LedgeGrab and lock to a stable clip independent of Vy sign.
    [Fact]
    public void LedgeGrabState_OscillatingVy_DoesNotFlipClipPerFrame()
    {
        var skel = SkeletonExamples.Biped();
        var anim = new CharacterAnimator(skel, 0.6f, new[] {
            BuildWalkClip(skel),
            BuildDummyClip(skel, "fall", "Fall"),
            BuildDummyClip(skel, "jump", "Jump"),
            BuildDummyClip(skel, "parkour", "Parkour"),
            BuildDummyClip(skel, "hang", "Hang"),
        });

        // 12 frames of the trace from a real grab-settle, alternating Vy < 0 and Vy = 0.
        float[] vyTrace = { -30f, 0f, -23f, 0f, -16f, 0f, -10f, 0f, -7f, 0f, -4f, 0f };
        float dt = 1f / 60f;
        var clips = new System.Collections.Generic.List<AnimClip>();
        foreach (var vy in vyTrace)
        {
            anim.Update(new CharacterAnimSample(
                position: new Vector2(135f, 27.5f),
                velocity: new Vector2(0f, vy),
                facing: +1,
                grounded: false,
                movementState: "LedgeGrabState", tag: AnimTag.LedgeGrab,
                action: "",
                dt: dt));
            clips.Add(anim.State.Clip);
        }

        // The clip must be constant across the whole ring-down — no per-frame flip.
        Assert.True(clips.TrueForAll(c => c == clips[0]),
            $"LedgeGrabState clip flipped during Vy ring-down: {string.Join(",", clips)}");
        // And it must not be the raw airborne Jump/Fall decision (that's the bug we
        // just fixed) — it's the dedicated Hang clip (Fall was the placeholder before
        // hang.json was authored).
        Assert.Equal(AnimClip.Hang, clips[0]);
    }

    // Same regression for the pull-up: LedgePull is the active pull-up after grab and
    // should map to a stable guided-traversal clip, not flip on Vy sign. (It borrowed the
    // shared clip until the climb family was split; it owns LedgePull now.)
    [Fact]
    public void LedgePullState_OscillatingVy_LocksToLedgePullClip()
    {
        var skel = SkeletonExamples.Biped();
        var anim = new CharacterAnimator(skel, 0.6f, new[] {
            BuildWalkClip(skel),
            BuildDummyClip(skel, "fall", "Fall"),
            BuildDummyClip(skel, "jump", "Jump"),
            BuildDummyClip(skel, "ledgepull", "LedgePull"),
        });

        float[] vyTrace = { -100f, 0f, -50f, 0f, -25f, 0f };
        float dt = 1f / 60f;
        var clips = new System.Collections.Generic.List<AnimClip>();
        foreach (var vy in vyTrace)
        {
            anim.Update(new CharacterAnimSample(
                position: new Vector2(135f, 27.5f),
                velocity: new Vector2(0f, vy),
                facing: +1,
                grounded: false,
                movementState: "LedgePullState", tag: AnimTag.LedgePull,
                action: "",
                dt: dt));
            clips.Add(anim.State.Clip);
        }

        Assert.True(clips.TrueForAll(c => c == AnimClip.LedgePull),
            $"LedgePullState should lock to its own LedgePull clip; got {string.Join(",", clips)}");
    }

    // Total (unwrapped) phase advanced after walking forward at `vx` for `frames`.
    private static float WalkPhase(Skeleton skel, float vx, int frames)
    {
        var anim = new CharacterAnimator(skel, 0.6f, new[] { BuildWalkClip(skel) });
        float dt = 1f / 60f, x = 0f, prev = anim.State.Phase, total = 0f;
        for (int i = 0; i < frames; i++)
        {
            x += vx * dt;
            anim.Update(new CharacterAnimSample(
                new Vector2(x, 0f), new Vector2(vx, 0f), +1, true, "WalkState", "", dt));
            float p = anim.State.Phase, d = p - prev;
            if (d < -0.5f) d += 1f;
            total += d;
            prev = p;
        }
        return total;
    }

    // Mirrors SkeletonStates/walk.json: legs scissor ±1.0; the right leg's end is the stance
    // foot over [0, 0.5] (it sweeps backward there), the left's over [0.5, 1].
    private static AnimationDocument BuildWalkClip(Skeleton skel) => BuildLocoClip(skel, "walk", "Walk");
    private static AnimationDocument BuildRunClip(Skeleton skel)  => BuildLocoClip(skel, "run",  "Run");

    // Single-keyframe stub clip — just needs to exist so CharacterAnimator can bind
    // SelectClip's choice without throwing. Pose is the rest pose.
    private static AnimationDocument BuildDummyClip(Skeleton skel, string name, string type)
    {
        var clip = new AnimationDocument { Name = name, Type = type, Duration = 1f, Loop = true };
        var pose = skel.CreatePose();
        clip.Keyframes.Add(new AnimationKeyframe
        {
            Time = 0f,
            Bones = PoseData.Capture(pose),
        });
        return clip;
    }

    private static AnimationDocument BuildLocoClip(Skeleton skel, string name, string type)
    {
        var clip = new AnimationDocument { Name = name, Type = type, Duration = 0.8f, Loop = true };
        clip.Keyframes.Add(Kf(skel, 0f,   legL:  1.0f, legR: -1.0f, plant: "leg_r_lower"));
        clip.Keyframes.Add(Kf(skel, 0.5f, legL: -1.0f, legR:  1.0f, plant: "leg_l_lower"));
        clip.Keyframes.Add(Kf(skel, 1f,   legL:  1.0f, legR: -1.0f, plant: "leg_r_lower"));
        ContactFixture.ApplyPlants(clip, new[] { "leg_r_lower", "leg_l_lower", "leg_r_lower" });
        return clip;
    }

    private static AnimationKeyframe Kf(Skeleton skel, float t, float legL, float legR, string plant)
    {
        var p = skel.CreatePose();
        SetRot(skel, p, "leg_l_upper", legL);
        SetRot(skel, p, "leg_r_upper", legR);
        return new AnimationKeyframe
        {
            Time = t,
            Bones = PoseData.Capture(p),
        };
    }

    private static void SetRot(Skeleton skel, SkeletonPose p, string bone, float rot)
    {
        int i = skel.IndexOf(bone);
        var t = p.Local[i];
        // Bind-relative: `rot` is a swing from the bone's rest orientation. The joint-chain rig
        // gives legs a non-zero bind rotation (≈π/2, pointing down), so a synthetic clip that
        // means "swing the thigh ±rot from vertical" must add it (was absolute under the old rig).
        t.Rotation = skel.Bones[i].Rotation + rot;
        p.SetLocal(i, t);
    }
}
