using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Neutral-start combat & terrain interaction scenarios (real two-player Simulation, raw
// PlayerInput gestures only). Each test plays out a specific neutral matchup, logs the
// measured frame windows / damage / meter costs via ITestOutputHelper, and pins the
// current sim behavior so balance passes (e.g. CrouchSlash hitbox/damage, Foam-vs-Spikes,
// Guard-out-of-recovery, plant channels) immediately show what changed.
//
// Run with detailed output to inspect every scenario's measurements:
//   dotnet test MTile.Tests/MTile.Tests.csproj --filter FullyQualifiedName~CombatNeutralInteractionTests --logger "console;verbosity=detailed"
public class CombatNeutralInteractionTests(ITestOutputHelper output)
{
    private const float Ts = Chunk.TileSize;
    private const float Dt = Simulation.FixedDt;

    // ── Shared flat arena builder ───────────────────────────────────────────────

    private sealed class Rig
    {
        public Simulation Sim;
        public PlayerCharacter P1, P2;
        public int Frame;

        public void Step(PlayerInput p1, PlayerInput p2)
        {
            Sim.Step(p1, p2);
            Frame++;
        }

        public void Settle(int frames = 20)
        {
            var faceRight = new PlayerInput { MouseWorldPosition = P2.Body.Position };
            var faceLeft  = new PlayerInput { MouseWorldPosition = P1.Body.Position };
            for (int i = 0; i < frames; i++) Step(faceRight, faceLeft);
        }
    }

    private static Rig FlatArena(float gapPx, bool dirtFloor = false)
    {
        var chunks = PlantTestArena.Terrain();
        var floorType = dirtFloor ? TileType.Dirt : TileType.Stone;
        for (int x = 0; x < 64; x++)
            chunks.EditorSetCell(x, PlantTestArena.FloorRow, TileState.Solid, floorType);

        float midX   = 32f * Ts;
        float spawnY = PlantTestArena.FloorRow * Ts - 14f;
        var sim = new Simulation(chunks, new Vector2(midX - gapPx * 0.5f, spawnY));
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(midX + gapPx * 0.5f, spawnY));

        var rig = new Rig { Sim = sim, P1 = sim.Player, P2 = p2 };
        // Settle onto the floor first, then face each other cleanly and snap to exact gap.
        rig.Settle(20);
        rig.Step(new PlayerInput { Right = true, MouseWorldPosition = p2.Body.Position },
                 new PlayerInput { Left  = true, MouseWorldPosition = rig.P1.Body.Position });
        rig.P1.Body.Position = new Vector2(midX - gapPx * 0.5f, rig.P1.Body.Position.Y);
        rig.P2.Body.Position = new Vector2(midX + gapPx * 0.5f, rig.P2.Body.Position.Y);
        rig.P1.Body.Velocity = Vector2.Zero;
        rig.P2.Body.Velocity = Vector2.Zero;
        rig.Settle(5);
        return rig;
    }

    // ── 1. CrouchSlash vs GroundSlash1: reach, damage & recovery asymmetry ──────

    [Fact]
    public void CrouchSlash_VsGroundSlash1_AtTipRange_OutrangesAndRecoversFaster()
    {
        var rig = FlatArena(gapPx: 54f);
        float hp1Before = rig.P1.Health, hp2Before = rig.P2.Health;
        int p1FirstFree = -1, p2FirstFree = -1;
        bool p1SawCrouchSlash = false, p2SawS1 = false;

        for (int f = 0; f < 80; f++)
        {
            // P1: crouch on f0..f3, press LMB on f2, release on f3 -> CrouchSlash (active f10..f12,
            // just after P2's whiffed S1 finishes so the two equal-tier pokes don't clank on f8).
            var i1 = new PlayerInput
            {
                Down = f <= 3,
                LeftClick = f == 2,
                MouseWorldPosition = rig.P2.Body.Position,
            };
            // P2: press LMB on f0, release on f1 -> GroundSlash1 (active f5..f8).
            var i2 = new PlayerInput
            {
                LeftClick = f == 0,
                MouseWorldPosition = rig.P1.Body.Position,
            };
            rig.Step(i1, i2);

            if (rig.P1.CurrentActionName == nameof(CrouchSlash))  p1SawCrouchSlash = true;
            if (rig.P2.CurrentActionName == nameof(GroundSlash1)) p2SawS1 = true;

            if (p1SawCrouchSlash && p1FirstFree < 0 && rig.P1.CurrentActionName == nameof(NullAction))
                p1FirstFree = f;
            if (p2SawS1 && p2FirstFree < 0 && rig.P2.CurrentActionName == nameof(NullAction) && !rig.P2.Combat.HitstunActive)
                p2FirstFree = f;
        }

        float dmgByCrouch = hp2Before - rig.P2.Health;
        float dmgByS1     = hp1Before - rig.P1.Health;
        output.WriteLine($"gap=54px: CrouchSlash dealt {dmgByCrouch:F2} HP (free at f{p1FirstFree}) vs GroundSlash1 dealt {dmgByS1:F2} HP (free at f{p2FirstFree})");

        Assert.True(p1SawCrouchSlash && p2SawS1, "both attacks must actually fire");
        Assert.InRange(dmgByCrouch, 0.20f, 0.30f);
        Assert.Equal(0f, dmgByS1, 3);
        Assert.True(p1FirstFree < p2FirstFree, $"CrouchSlash should still be actionable earlier than whiffed S1 (f{p1FirstFree} vs f{p2FirstFree})");
    }

    // ── 2. CrouchSlash vs Short-Hop: does a neutral jump clear the low swing? ──

    [Fact]
    public void CrouchSlash_VsShortHop_MeasuresWhetherJumpClearsHitbox()
    {
        var rig = FlatArena(gapPx: 46f);
        float hp2Before = rig.P2.Health;
        float minDistY  = float.MaxValue;
        bool p1Swung = false;

        for (int f = 0; f < 45; f++)
        {
            // P1 does CrouchSlash; P2 starts a short hop on the same frame (f0..f6).
            var i1 = new PlayerInput
            {
                Down = f <= 2,
                LeftClick = f == 1,
                MouseWorldPosition = rig.P2.Body.Position,
            };
            var i2 = new PlayerInput
            {
                Space = f <= 6,
                MouseWorldPosition = rig.P1.Body.Position,
            };
            rig.Step(i1, i2);
            if (rig.P1.CurrentActionName == nameof(CrouchSlash))
            {
                p1Swung = true;
                minDistY = MathF.Min(minDistY, rig.P2.Body.Position.Y - rig.P1.Body.Position.Y);
            }
        }

        float dmg = hp2Before - rig.P2.Health;
        output.WriteLine($"CrouchSlash vs simultaneous 7f short-hop at 46px: dmg={dmg:F2} HP, P2 min dy={minDistY:F1}px (negative=above P1)");
        Assert.True(p1Swung, "CrouchSlash must fire");
        Assert.Equal(0f, dmg, 3);
    }

    [Fact]
    public void CrouchSlash_FullyCrouched_HitsStandingOpponent()
    {
        var rig = FlatArena(gapPx: 46f);
        // Hold crouch for 25 frames so P1 settles fully into crouch before swinging.
        for (int f = 0; f < 25; f++)
            rig.Step(new PlayerInput { Down = true, MouseWorldPosition = rig.P2.Body.Position },
                     new PlayerInput { MouseWorldPosition = rig.P1.Body.Position });

        float crouchY = rig.P1.Body.Position.Y;
        float standY  = rig.P2.Body.Position.Y;
        float hp2Before = rig.P2.Health;
        bool saw = false;
        for (int f = 0; f < 30; f++)
        {
            rig.Step(new PlayerInput { Down = true, LeftClick = f == 0, MouseWorldPosition = rig.P2.Body.Position },
                     new PlayerInput { MouseWorldPosition = rig.P1.Body.Position });
            if (rig.P1.CurrentActionName == nameof(CrouchSlash)) saw = true;
        }
        float dmg = hp2Before - rig.P2.Health;
        output.WriteLine($"Fully-crouched CrouchSlash at 46px (P1.y={crouchY:F1}, P2.y={standY:F1}, P2.bot={rig.P2.Body.Bounds.Bottom:F1}): dmg={dmg:F2} HP");
        Assert.True(saw, "CrouchSlash must fire from full crouch");
        Assert.InRange(dmg, 0.20f, 0.30f);
    }

    // ── 3. Charged-Stab Walk-In vs Jab Interrupt (Guard-Cancel escape) ─────────

    [Fact]
    public void ChargedStabWalkIn_CanCancelDirectlyIntoGuardToParryInterrupt()
    {
        var rig = FlatArena(gapPx: 64f);
        float hp1Before = rig.P1.Health, hp2Before = rig.P2.Health;
        bool sawCharge = false, sawGuard = false, parried = false, p2Swung = false;
        int p2SwingFrame = -1;

        for (int f = 0; f < 75; f++)
        {
            if (rig.P1.CurrentActionName == nameof(RecoveryAction) && rig.P1.CurrentActionVars.Charging)
                sawCharge = true;

            float gap = rig.P2.Body.Position.X - rig.P1.Body.Position.X;
            // P2 tries to interrupt P1's charge walk with a GroundSlash1 once squarely in S1 reach (36 px).
            bool p2Click = p2SwingFrame < 0 && gap <= 36f;
            if (p2Click) p2SwingFrame = f;
            var i2 = new PlayerInput
            {
                LeftClick = p2Click,
                MouseWorldPosition = rig.P1.Body.Position,
            };

            // P1 holds LMB and walks in; 2 frames after P2 starts swinging, P1 drops LMB+Right
            // and taps Shift to cancel its charge stance straight into GuardAction!
            bool reactGuard = p2SwingFrame >= 0 && f >= p2SwingFrame + 2 && f <= p2SwingFrame + 12;
            var i1 = reactGuard
                ? new PlayerInput { Shift = true, MouseWorldPosition = rig.P2.Body.Position }
                : new PlayerInput { Right = true, LeftClick = true, MouseWorldPosition = rig.P2.Body.Position };

            rig.Step(i1, i2);
            if (rig.P1.Combat.GuardActive) sawGuard = true;
            if (rig.P1.Combat.GuardCharged) parried = true;
            if (rig.P2.CurrentActionName == nameof(GroundSlash1)) p2Swung = true;
        }

        output.WriteLine($"Charge walk-in vs S1 interrupt: sawCharge={sawCharge}, p2Swung={p2Swung}, sawGuard={sawGuard}, parried={parried}, P1 dmg={hp1Before - rig.P1.Health:F2}, P2 dmg={hp2Before - rig.P2.Health:F2}");
        Assert.True(sawCharge, "P1 must enter the stab charge stance while walking");
        Assert.True(p2Swung, "P2 must swing S1 to interrupt");
        Assert.True(sawGuard, "P1 can currently cancel a walking stab charge directly into GuardAction");
        Assert.True(parried, "and cleanly parry P2's interrupt");
        Assert.Equal(0f, hp1Before - rig.P1.Health, 3);
    }

    // ── 4. Whiffed Slash + Immediate Guard-Out-Of-Recovery vs S1 / Grab / Stab ─

    [Theory]
    [InlineData("Slash")]
    [InlineData("Grab")]
    [InlineData("Stab")]
    public void WhiffedSlash_GuardOutOfRecovery_PunishOutcomes(string punish)
    {
        // P1 whiffs GroundSlash1 at 62 px, then immediately holds Shift (Guard enters out of
        // own recovery!). P2 steps in and tries Slash, Grab, or Stab.
        var rig = FlatArena(gapPx: 62f);
        float hp1Before = rig.P1.Health;
        bool p1Guarded = false, p1Parried = false, p1GuardBroken = false, p2Grabbed = false;
        int stabStep = 0;

        for (int f = 0; f < 90; f++)
        {
            var i1 = f == 0
                ? new PlayerInput { LeftClick = true, MouseWorldPosition = rig.P2.Body.Position }
                : new PlayerInput { Shift = f >= 12, MouseWorldPosition = rig.P2.Body.Position };

            var i2 = new PlayerInput { MouseWorldPosition = rig.P1.Body.Position };
            float gap = rig.P2.Body.Position.X - rig.P1.Body.Position.X;

            if (f >= 6)
            {
                if (punish == "Slash")
                {
                    if (gap > 36f) i2.Left = true;
                    else if (f % 8 == 0) i2.LeftClick = true;
                }
                else if (punish == "Grab")
                {
                    if (gap > 28f && !p2Grabbed) i2.Left = true;
                    else if (!p2Grabbed) { i2.Shift = true; i2.LeftClick = true; }
                    else
                    {
                        // Swipe down-left to throw into the floor/wall.
                        i2.Shift = true; i2.LeftClick = true;
                        i2.MouseWorldPosition = rig.P2.Body.Position + new Vector2(-60f, 80f);
                    }
                }
                else if (punish == "Stab")
                {
                    if (gap > 56f && stabStep == 0) i2.Left = true;
                    else if (stabStep <= 14)
                    {
                        i2.LeftClick = stabStep < 14;
                        i2.MouseWorldPosition = stabStep == 0
                            ? rig.P2.Body.Position
                            : rig.P2.Body.Position + new Vector2(-40f, 0f);
                        stabStep++;
                    }
                }
            }

            rig.Step(i1, i2);
            if (rig.P1.Combat.GuardActive) p1Guarded = true;
            if (rig.P1.Combat.GuardCharged) p1Parried = true;
            if (rig.P1.Combat.GuardBroken) p1GuardBroken = true;
            if (rig.P2.CurrentActionName == nameof(GrabAction) && rig.P2.CurrentActionVars.GrabVictim != EntityId.None)
                p2Grabbed = true;
        }

        float dmgToP1 = hp1Before - rig.P1.Health;
        output.WriteLine($"Whiffed S1 + Guard-out-of-recovery vs {punish}: p1Guarded={p1Guarded}, parried={p1Parried}, broken={p1GuardBroken}, grabbed={p2Grabbed}, dmgToP1={dmgToP1:F2}");

        if (punish == "Grab")  Assert.True(p2Grabbed, "Grab should beat Guard-out-of-recovery");
        if (punish == "Stab")  Assert.True(p1GuardBroken && dmgToP1 > 0f, $"Charged Stab should break P1's late guard after S1's 20f EndLag (broken={p1GuardBroken}, dealt {dmgToP1:F2})");
        if (punish == "Slash") Assert.True(p1Guarded, "P1 should be able to raise Guard out of S1's 20f EndLag before P2 walks in");
    }

    // ── 4b. Shield-Grab RPS at 250 ms (15f) human reaction time ────────────────

    [Theory]
    [InlineData("CrouchSlash", 30f, true)]
    [InlineData("GroundSlash1", 30f, false)]
    [InlineData("GroundSlash2", 30f, true)]
    public void MisspacedSlash_OnHeldBlock_GrabbableAt250msReaction(string move, float gapPx, bool mashFollowUp)
    {
        // P1 misspaces into P2's held shield (held 15f so it is cleanly past the 7f
        // perfect-parry window). P2 waits a full 250 ms (15f) AFTER block contact before
        // pressing LMB (Shift already held) to shield-grab.
        // - CrouchSlash slides back ~21 px in CrouchedState (lower ground friction than
        //   standing's ~11 px), so 24 px is point-blank misspaced while 30+ px spaces out
        //   of standing grab reach.
        // - GroundSlash1-and-stop is grabbable at 30 px (if P1 chains S2, S2 frame-traps
        //   a 250 ms grab; tested below).
        // - GroundSlash2 is grabbable at 30 px even when P1 mashes S3 (S3's 7f startup
        //   loses to Grab's 6f startup).
        var rig = FlatArena(gapPx: gapPx);

        // Hold P2's shield for 15 frames so it is a held block (not a perfect parry).
        // For CrouchSlash, P1 crouches during the final frames of setup.
        for (int f = 0; f < 15; f++)
        {
            var i1 = new PlayerInput { Down = move == "CrouchSlash" && f >= 10, MouseWorldPosition = rig.P2.Body.Position };
            var i2 = new PlayerInput { Shift = true, MouseWorldPosition = rig.P1.Body.Position };
            rig.Step(i1, i2);
        }

        int blockFrame = -1;
        int grabFrame = -1;
        bool sawMove = false, sawConnectedOnBlock = false, grabbed = false;
        int s1EndedFrame = -1;
        float gapAtGrabStart = -1f, gapAtLatch = -1f;
        for (int f = 0; f < 90; f++)
        {
            bool p1Click = false;
            if (move == "CrouchSlash")
                p1Click = f == 0;
            else if (move == "GroundSlash1")
                p1Click = f == 0;
            else if (move == "GroundSlash2")
            {
                // Throw S1 on f0, then chain S2 once S1 ends + combo gap.
                if (f == 0) p1Click = true;
                else if (s1EndedFrame >= 0 && f == s1EndedFrame + 5) p1Click = true;
            }

            // Once the target move has been blocked: if mashFollowUp, P1 mashes LMB;
            // otherwise P1 holds Shift to raise guard out of recovery ASAP.
            bool p1Guard = false;
            if (blockFrame >= 0 && f > blockFrame + 4)
            {
                if (mashFollowUp && (f - blockFrame) % 3 == 0) p1Click = true;
                else if (!mashFollowUp) p1Guard = true;
            }

            var i1 = new PlayerInput
            {
                Down = move == "CrouchSlash" && f <= 2,
                Shift = p1Guard,
                LeftClick = p1Click,
                MouseWorldPosition = rig.P2.Body.Position,
            };

            // P2 holds shield until 15 frames (250 ms) after block contact on the target move,
            // then presses Shift+LMB to shield-grab.
            bool p2Grab = blockFrame >= 0 && f >= blockFrame + 15;
            var i2 = new PlayerInput
            {
                Shift = true,
                LeftClick = p2Grab,
                MouseWorldPosition = rig.P1.Body.Position,
            };

            rig.Step(i1, i2);

            if (move == "GroundSlash2" && s1EndedFrame < 0 && f > 6 && rig.P1.CurrentActionName != nameof(GroundSlash1))
                s1EndedFrame = f;

            if (rig.P1.CurrentActionName == move)
            {
                sawMove = true;
                if (rig.P1.CurrentActionVars.AttackConnected) sawConnectedOnBlock = true;
                if (blockFrame < 0 && rig.P2.Combat.LastBlockFrame == rig.Sim.Frame)
                    blockFrame = f;
            }
            if (blockFrame >= 0 && f == blockFrame + 15)
                gapAtGrabStart = MathF.Abs(rig.P2.Body.Position.X - rig.P1.Body.Position.X);
            if (blockFrame >= 0 && f == blockFrame + 21)
                gapAtLatch = MathF.Abs(rig.P2.Body.Position.X - rig.P1.Body.Position.X);
            if (rig.P2.CurrentActionName == nameof(GrabAction) && rig.P2.CurrentActionVars.GrabVictim != EntityId.None)
            {
                grabbed = true;
                grabFrame = f;
                break;
            }
        }

        output.WriteLine($"{move} on held block ({gapPx:F0}px, mash={mashFollowUp}, 250ms/15f reaction): sawMove={sawMove}, blockAt=f{blockFrame}, gapAt+15={gapAtGrabStart:F1}px, gapAt+21={gapAtLatch:F1}px, grabAt=f{grabFrame} (+{(grabFrame >= 0 ? grabFrame - blockFrame : -1)}f), attackConnectedOnBlock={sawConnectedOnBlock}, grabbed={grabbed}");
        Assert.True(sawMove, $"{move} must fire");
        Assert.True(blockFrame >= 0, $"{move} must hit P2's held block");
        Assert.False(sawConnectedOnBlock, "Blocked hit must not latch AttackConnected");
        Assert.True(grabbed, $"P2 should shield-grab misspaced {move} on a 250 ms (15f) reaction");
    }

    [Fact]
    public void GroundSlash1_OnHeldBlock_ChainToS2_FrameTraps250msShieldGrab()
    {
        // RPS mixup on S1-on-block: S1-and-stop loses to a 250 ms shield-grab (above),
        // whereas chaining S1 -> S2 on block hits P2 out of Grab's 6f startup (frame-trap).
        // Holding shield instead blocks S2, where S2 -> S3 loses to a 250 ms shield-grab.
        var rig = FlatArena(gapPx: 30f);

        for (int f = 0; f < 15; f++)
            rig.Step(
                new PlayerInput { MouseWorldPosition = rig.P2.Body.Position },
                new PlayerInput { Shift = true, MouseWorldPosition = rig.P1.Body.Position });

        int blockFrame = -1;
        bool sawS2 = false, p2HitDuringGrab = false, grabbed = false;
        for (int f = 0; f < 60; f++)
        {
            bool p1Click = f == 0 || (blockFrame >= 0 && f > blockFrame + 4 && (f - blockFrame) % 3 == 0);
            bool p2Grab  = blockFrame >= 0 && f >= blockFrame + 15;
            rig.Step(
                new PlayerInput { LeftClick = p1Click, MouseWorldPosition = rig.P2.Body.Position },
                new PlayerInput { Shift = true, LeftClick = p2Grab, MouseWorldPosition = rig.P1.Body.Position });

            if (rig.P1.CurrentActionName == nameof(GroundSlash1)
                && blockFrame < 0 && rig.P2.Combat.LastBlockFrame == rig.Sim.Frame)
                blockFrame = f;

            if (rig.P1.CurrentActionName == nameof(GroundSlash2)) sawS2 = true;
            if (rig.P2.CurrentActionName == nameof(GrabAction) && rig.P2.Combat.DamageTaken > 0f)
                p2HitDuringGrab = true;
            if (rig.P2.CurrentActionName == nameof(GrabAction) && rig.P2.CurrentActionVars.GrabVictim != EntityId.None)
                grabbed = true;
        }

        output.WriteLine($"S1->S2 vs 250ms shield-grab: blockAt=f{blockFrame}, sawS2={sawS2}, p2HitDuringGrab={p2HitDuringGrab}, grabbed={grabbed}, p2Dmg={rig.P2.Combat.DamageTaken:F2}");
        Assert.True(blockFrame >= 0, "S1 must hit P2's held block");
        Assert.True(sawS2, "P1 must chain into GroundSlash2");
        Assert.True(p2HitDuringGrab && !grabbed, "S1->S2 should frame-trap a 250 ms (15f) shield-grab attempt");
    }

    [Fact]
    public void GuardBounce_GroundedBlock_HaltsForwardMomentum_LocksJumpBriefly_KeepsGrabbable()
    {
        // P1 walks forward into P2's held shield and swings S1, then immediately mashes
        // Right + Space (jump) / Shift+Space (dash). Guard recoil must:
        //   1. Halt P1's forward velocity and push P1 slightly back without pushing out of grab range,
        //   2. Lock Jump/Dash during the short fast-decay recoil (~8-9f post-thaw),
        //   3. Never set Helpless or StunActive (so Grab still latches and S1->S2 can still chain),
        //   4. Release Jump cleanly once recoil expires.
        var rig = FlatArena(gapPx: 38f);

        for (int f = 0; f < 15; f++)
            rig.Step(
                new PlayerInput { Right = f >= 9, MouseWorldPosition = rig.P2.Body.Position },
                new PlayerInput { Shift = true, MouseWorldPosition = rig.P1.Body.Position });

        int blockFrame = -1, firstJumpFrame = -1;
        float velXAtThaw = 0f, gapAtBlock = 0f, maxGapPostBlock = 0f;
        bool sawHelpless = false, sawStun = false, sawJumpLocked = false, sawThaw = false;

        for (int f = 0; f < 60; f++)
        {
            bool mashJump = blockFrame >= 0 && f > blockFrame && (f - blockFrame) % 2 == 0;
            rig.Step(
                new PlayerInput
                {
                    Right = true,
                    LeftClick = f == 0,
                    Space = mashJump,
                    MouseWorldPosition = rig.P2.Body.Position,
                },
                new PlayerInput { Shift = true, MouseWorldPosition = rig.P1.Body.Position });

            if (blockFrame < 0 && rig.P2.Combat.LastBlockFrame == rig.Sim.Frame)
            {
                blockFrame = f;
                gapAtBlock = MathF.Abs(rig.P2.Body.Position.X - rig.P1.Body.Position.X);
            }

            if (blockFrame >= 0)
            {
                if (rig.P1.Combat.Helpless) sawHelpless = true;
                if (rig.P1.Combat.StunActive) sawStun = true;
                if (rig.P1.Combat.GuardRecoilJumpLocked) sawJumpLocked = true;
                if (!sawThaw && f > blockFrame && !rig.P1.Combat.HitstopActive)
                {
                    sawThaw = true;
                    velXAtThaw = rig.P1.Body.Velocity.X;
                }
                float gap = MathF.Abs(rig.P2.Body.Position.X - rig.P1.Body.Position.X);
                if (gap > maxGapPostBlock && firstJumpFrame < 0) maxGapPostBlock = gap;
                if (firstJumpFrame < 0 && f > blockFrame && !rig.P1.IsGrounded)
                    firstJumpFrame = f;
            }
        }

        int lockedFramesFromBlock = firstJumpFrame >= 0 ? firstJumpFrame - blockFrame : -1;
        output.WriteLine($"Grounded guard bounce: blockAt=f{blockFrame}, gapAtBlock={gapAtBlock:F1}px, maxGap={maxGapPostBlock:F1}px, velXAtThaw={velXAtThaw:F1}, firstAirAt=f{firstJumpFrame} (+{lockedFramesFromBlock}f), jumpLocked={sawJumpLocked}, helpless={sawHelpless}, stun={sawStun}");
        Assert.True(blockFrame >= 0, "S1 must hit P2's held block");
        Assert.True(sawJumpLocked, "Attacker must receive GuardRecoilJumpLocked");
        Assert.True(velXAtThaw < 0f, $"Forward momentum must be halted & reversed on thaw (got velX={velXAtThaw:F1})");
        Assert.False(sawHelpless, "Guard recoil must NOT set Helpless (breaks shield-grab)");
        Assert.False(sawStun, "Guard recoil must NOT stun the attacker");
        Assert.True(lockedFramesFromBlock >= 11, $"Jump must stay locked through hitstop + recoil (left ground at +{lockedFramesFromBlock}f)");
        Assert.True(firstJumpFrame > 0, "Jump must unlock cleanly once recoil finishes");
        Assert.True(maxGapPostBlock - gapAtBlock <= 14f, $"Grounded recoil pushback should stay compact (delta={maxGapPostBlock - gapAtBlock:F1}px)");
    }

    [Fact]
    public void GuardBounce_AirborneAttack_ReflectsByShieldAngle_AndLocksAirEscape()
    {
        // Pure deflection direction sanity checks:
        var flatHoriz = CombatState.ComputeGuardBounceDir(new Vector2(1f, 0f), new Vector2(-1f, 0f), attackerGrounded: false);
        Assert.True(flatHoriz.X < -0.95f && MathF.Abs(flatHoriz.Y) < 0.05f, $"Flat shield horizontal bounce: {flatHoriz}");

        var upShield = CombatState.ComputeGuardBounceDir(new Vector2(1f, 0f), Vector2.Normalize(new Vector2(-1f, -1f)), attackerGrounded: false);
        Assert.True(upShield.Y < -0.7f && upShield.X < -0.1f, $"45° upward shield should deflect upward-back: {upShield}");

        var downDive = CombatState.ComputeGuardBounceDir(new Vector2(0f, 1f), new Vector2(0f, -1f), attackerGrounded: false);
        Assert.True(downDive.Y < -0.95f, $"Downward dive onto upward shield should bounce straight up: {downDive}");

        var groundFlat = CombatState.ComputeGuardBounceDir(new Vector2(1f, 0.3f), Vector2.Normalize(new Vector2(-1f, -1f)), attackerGrounded: true);
        Assert.Equal(0f, groundFlat.Y);
        Assert.Equal(-1f, groundFlat.X);

        // Full sim: P1 jumps in and air-slashes into P2's upward-angled held shield while
        // trying to air-dash (Shift+Space) / double-jump immediately on contact.
        var rig = FlatArena(gapPx: 42f);
        Vector2 p2UpShieldAim() => rig.P2.Body.Position + new Vector2(-35f, -25f);

        for (int f = 0; f < 15; f++)
            rig.Step(
                new PlayerInput { MouseWorldPosition = rig.P2.Body.Position },
                new PlayerInput { Shift = true, MouseWorldPosition = p2UpShieldAim() });

        int blockFrame = -1;
        bool sawAirSlash = false, sawThaw = false, sawDashDuringRecoil = false, sawDoubleJumpDuringRecoil = false, sawHelpless = false;
        Vector2 velAtThaw = Vector2.Zero;

        for (int f = 0; f < 70; f++)
        {
            // P1 jumps forward at f0..f6, clicks AirSlash1 at f5, then mashes Shift+Space after block.
            bool p1Jump  = f <= 5 || (blockFrame >= 0 && f > blockFrame && (f - blockFrame) % 2 == 0);
            bool p1Shift = blockFrame >= 0 && f > blockFrame;
            rig.Step(
                new PlayerInput
                {
                    Right = f < 12,
                    Space = p1Jump,
                    Shift = p1Shift,
                    LeftClick = f == 5,
                    MouseWorldPosition = rig.P2.Body.Position,
                },
                new PlayerInput { Shift = true, MouseWorldPosition = p2UpShieldAim() });

            if (rig.P1.CurrentActionName == nameof(AirSlash1)) sawAirSlash = true;
            if (blockFrame < 0 && rig.P2.Combat.LastBlockFrame == rig.Sim.Frame)
                blockFrame = f;

            if (blockFrame >= 0)
            {
                if (rig.P1.Combat.Helpless) sawHelpless = true;
                if (!sawThaw && f > blockFrame && !rig.P1.Combat.HitstopActive)
                {
                    sawThaw = true;
                    velAtThaw = rig.P1.Body.Velocity;
                }
                if (rig.P1.Combat.GuardRecoilJumpLocked)
                {
                    if (rig.P1.CurrentStateName == nameof(DashState)) sawDashDuringRecoil = true;
                    if (rig.P1.CurrentStateName == nameof(DoubleJumpingState)) sawDoubleJumpDuringRecoil = true;
                }
            }
        }

        output.WriteLine($"Airborne shield bounce: sawAirSlash={sawAirSlash}, blockAt=f{blockFrame}, velAtThaw=({velAtThaw.X:F1}, {velAtThaw.Y:F1}), dashDuringRecoil={sawDashDuringRecoil}, djDuringRecoil={sawDoubleJumpDuringRecoil}, helpless={sawHelpless}");
        Assert.True(sawAirSlash, "P1 must swing AirSlash1");
        Assert.True(blockFrame >= 0, "AirSlash1 must hit P2's upward-angled held shield");
        Assert.True(velAtThaw.X < -20f && velAtThaw.Y < -20f, $"Upward-angled shield must bounce airborne attacker up-and-back (got {velAtThaw})");
        Assert.False(sawDashDuringRecoil, "Air-dash must stay locked during guard recoil");
        Assert.False(sawDoubleJumpDuringRecoil, "Double-jump must stay locked during guard recoil");
        Assert.False(sawHelpless, "Airborne guard bounce must NOT set Helpless");
    }

    // ── 5. Whiffed Grab (18f end-lag) vs Immediate Guard ───────────────────────

    [Fact]
    public void WhiffedGrab_PunishWindow_BeforeGuardComesUp()
    {
        var rig = FlatArena(gapPx: 44f);   // just outside Grab's ~38 px reach
        int grabWhiffStart = -1, guardUpFrame = -1;

        for (int f = 0; f < 60; f++)
        {
            // P1 tries to grab at f0..f8, misses, then holds Shift to guard ASAP.
            var i1 = f <= 7
                ? new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = rig.P2.Body.Position }
                : new PlayerInput { Shift = true, MouseWorldPosition = rig.P2.Body.Position };
            var i2 = new PlayerInput { MouseWorldPosition = rig.P1.Body.Position };
            rig.Step(i1, i2);

            if (grabWhiffStart < 0 && rig.P1.CurrentActionName == nameof(GrabAction)) grabWhiffStart = f;
            if (grabWhiffStart >= 0 && guardUpFrame < 0 && rig.P1.Combat.GuardActive) guardUpFrame = f;
        }

        int vulnerableFrames = guardUpFrame >= 0 && grabWhiffStart >= 0 ? guardUpFrame - grabWhiffStart : -1;
        output.WriteLine($"Whiffed Grab entered at f{grabWhiffStart}, Guard came up at f{guardUpFrame} -> vulnerable window = {vulnerableFrames}f (respects MaxEntrySeconds=5f of 18f EndLag)");
        Assert.True(grabWhiffStart >= 0, "Grab must enter");
        Assert.True(vulnerableFrames >= 18, $"Whiffed Grab should be vulnerable through recovery until MaxEntrySeconds (got {vulnerableFrames}f)");
    }

    // ── 6. Walk-Forward Slash Mash vs Back-Walk Retreat ────────────────────────

    [Fact]
    public void WalkForwardSlash_VsPureBackWalk_RetreatCannotOutpaceApproach()
    {
        var rig = FlatArena(gapPx: 46f);
        float hp2Before = rig.P2.Health;
        int hits = 0;
        float prevHp2 = hp2Before;

        for (int f = 0; f < 90; f++)
        {
            // P1 holds Right and taps LMB every 10 frames; P2 holds Right to retreat.
            var i1 = new PlayerInput { Right = true, LeftClick = f % 10 == 0, MouseWorldPosition = rig.P2.Body.Position };
            var i2 = new PlayerInput { Right = true, MouseWorldPosition = rig.P1.Body.Position };
            rig.Step(i1, i2);
            if (rig.P2.Health < prevHp2 - 0.01f) hits++;
            prevHp2 = rig.P2.Health;
        }

        float endGap = rig.P2.Body.Position.X - rig.P1.Body.Position.X;
        output.WriteLine($"Walk-forward S1 mash vs pure back-walk (start 46px): hits={hits}, dmg={hp2Before - rig.P2.Health:F2}, endGap={endGap:F1}px");
        // Both share MaxWalkSpeed, so pure back-walking starts inside S1 reach and cannot escape cleanly.
        Assert.True(hits >= 1, "At equal walk speed, back-walking alone should not escape S1 from 46px");
    }

    // ── 7. Jump Cross-Up AirWhipKick vs Directional Guard ──────────────────────

    [Fact]
    public void JumpCrossUp_AirWhipKick_BypassesFrontFacingGuardCone()
    {
        var rig = FlatArena(gapPx: 38f);
        float hp2Before = rig.P2.Health;
        // P2 holds a fixed front-facing guard toward P1's starting side (-X).
        var fixedLeftAim = rig.P1.Body.Position - new Vector2(100f, 0f);
        bool crossedOver = false, sawWhipKick = false, guardBroken = false;
        int kickHold = 0;

        for (int f = 0; f < 85; f++)
        {
            var i2 = new PlayerInput { Shift = true, MouseWorldPosition = fixedLeftAim };
            var i1 = new PlayerInput { Right = true, MouseWorldPosition = rig.P2.Body.Position };

            if (f < 22) i1.Space = true;   // full jump arc over P2
            if (rig.P1.Body.Position.X > rig.P2.Body.Position.X + 2f) crossedOver = true;

            // Start holding LMB early in the jump (f5) so the 14f hold completes right as P1
            // crosses behind P2, then release with a backward (-X) swipe -> AirWhipKick!
            if (f >= 5 && kickHold >= 0)
            {
                bool releaseNow = kickHold >= 14 && crossedOver && !rig.P1.IsGrounded;
                i1.LeftClick = !releaseNow;
                i1.MouseWorldPosition = kickHold == 0
                    ? rig.P1.Body.Position
                    : rig.P1.Body.Position + new Vector2(-45f, 8f);
                if (releaseNow) kickHold = -1;
                else kickHold++;
            }

            rig.Step(i1, i2);
            if (rig.P1.CurrentActionName == nameof(AirWhipKick)) sawWhipKick = true;
            if (rig.P2.Combat.GuardBroken) guardBroken = true;
        }

        float dmg = hp2Before - rig.P2.Health;
        output.WriteLine($"Cross-up AirWhipKick vs fixed-direction Guard: crossed={crossedOver}, sawWhipKick={sawWhipKick}, guardBroken={guardBroken}, dmg={dmg:F2} HP");
        Assert.True(crossedOver, "P1 should jump over P2");
        Assert.True(sawWhipKick, "P1 should execute AirWhipKick after crossing over");
        Assert.True(dmg > 0.4f || guardBroken, "Cross-up behind the ±60° guard cone should break guard / deal full damage");
    }

    // ── 8. Foam Overwrite vs Armed Spikes (Meter Cost Asymmetry) ───────────────

    [Fact]
    public void FoamOverwrite_ErasesArmedSpikes_AtFractionOfSpikeMeterCost()
    {
        var rig = FlatArena(gapPx: 140f);
        int floorY = PlantTestArena.FloorRow;
        int startX = (int)MathF.Floor(rig.P2.Body.Position.X / Ts) - 4;
        var cells  = Enumerable.Range(0, 4).Select(k => new Point(startX + k, floorY - 1)).ToArray();

        // P1 places 4 spikes on the floor ahead of P2 and lets them finish arming (1.25 s).
        foreach (var c in cells)
            Assert.True(rig.Sim.Chunks.TryRequestSpike(c.X, c.Y, rig.P1.Team));
        PlantTestArena.Run2(rig.Sim, 1.5f);

        float spikeCostTotal = cells.Length * MaterialStrengths.SpikeBuildCost;
        float meterBefore    = rig.P2.Abilities.Meters.BuildMove + rig.P2.Abilities.Meters.Build;

        // P2 selects Foam (Num4) and drags Shift+RMB across all 4 spike cells (1 cell/frame).
        rig.Step(default, new PlayerInput { Num4 = true });
        for (int k = 0; k < cells.Length; k++)
            rig.Step(default, new PlayerInput
            {
                Shift = true, RightClick = true,
                MouseWorldPosition = PlantTestArena.CellCenter(cells[k].X, cells[k].Y),
            });
        rig.Step(default, default);

        float meterSpent = meterBefore - (rig.P2.Abilities.Meters.BuildMove + rig.P2.Abilities.Meters.Build);
        int spikesLeft   = cells.Count(c => rig.Sim.Chunks.GetCellState(c.X, c.Y) == TileState.Spike);

        output.WriteLine($"4 armed spikes cost {spikeCostTotal:F2} meter -> P2 erased {cells.Length - spikesLeft}/4 in {cells.Length}f with Foam for {meterSpent:F2} meter (ratio {spikeCostTotal / MathF.Max(meterSpent, 0.01f):F1}x)");
        Assert.Equal(0, spikesLeft);
        Assert.True(meterSpent < spikeCostTotal * 0.25f, "Foam currently erases spikes at a tiny fraction of spike cost");
    }

    // ── 9. Two-Tile Kerb vs Level Crystal Wave ─────────────────────────────────

    [Fact]
    public void TwoTileStoneKerb_StopsLevelCrystalWaveCompletely()
    {
        var rig = FlatArena(gapPx: 13f * Ts);
        var wave = new MTile.Net.RampartCrystalWave();
        var view = new MTile.Net.BotView
        {
            Sim = rig.Sim, Self = rig.P1, Target = rig.P2, Rng = new Random(1),
        };

        int p2Col = (int)MathF.Floor(rig.P2.Body.Position.X / Ts) - 2;
        int floorY = PlantTestArena.FloorRow;
        float hp2Before = rig.P2.Health;
        bool waveStarted = false, kerbBuilt = false;
        int kerbStep = 0;

        for (int f = 0; f < 220; f++)
        {
            view.Frame = f;
            view.Me = rig.P1.Body.Position;
            view.MyVel = rig.P1.Body.Velocity;
            view.TargetPos = rig.P2.Body.Position;

            var i1 = new PlayerInput { MouseWorldPosition = rig.P2.Body.Position };
            if (!waveStarted && wave.Score(view) > 0f) { wave.Begin(view); waveStarted = true; }
            if (waveStarted && !wave.Fired) wave.Step(view, ref i1);

            // Once crystals appear, P2 raises a 2-tile Stone kerb (Num1 + 2 frames of Shift+RMB).
            var i2 = new PlayerInput { MouseWorldPosition = rig.P1.Body.Position };
            if (rig.Sim.Chunks.Crystals.Count > 0 && !kerbBuilt)
            {
                if (kerbStep == 0) i2.Num1 = true;
                else if (kerbStep <= 2)
                {
                    i2.Shift = true; i2.RightClick = true;
                    i2.MouseWorldPosition = PlantTestArena.CellCenter(p2Col, floorY - kerbStep);
                }
                else kerbBuilt = true;
                kerbStep++;
            }

            rig.Step(i1, i2);
        }

        float dmg2 = hp2Before - rig.P2.Health;
        output.WriteLine($"Level CrystalWave (fired={wave.Fired}) vs reactive 2-tile Stone kerb (built={kerbBuilt}): P2 dmg taken={dmg2:F2} HP");
        Assert.True(wave.Fired, "P1 should launch the crystal wave");
        Assert.True(kerbBuilt, "P2 should raise the 2-tile kerb on reaction");
        Assert.Equal(0f, dmg2, 3);
    }

    // ── 10. 0.6s Plant Channel vs Walk-In vs Dash-In Punish at 6 Tiles ─────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlantChannel_AtSixTiles_VsWalkOrDashInterrupt(bool useDash)
    {
        var rig = FlatArena(gapPx: 6f * Ts, dirtFloor: true);
        int floorY = PlantTestArena.FloorRow;
        int plantX = (int)MathF.Floor(rig.P1.Body.Position.X / Ts) + 1;
        var plantCell = new Point(plantX, floorY - 1);

        int plantCountBefore = PlantTestArena.Plants(rig.Sim).Count;
        bool p2Connected = false;
        float hp1Before = rig.P1.Health;

        for (int f = 0; f < 65; f++)
        {
            // P1: F (to seed bar) -> Num4 (SiegePod) -> hold RMB on cell for 36f channel.
            var i1 = new PlayerInput { MouseWorldPosition = PlantTestArena.CellCenter(plantCell.X, plantCell.Y) };
            if (f == 0) i1.F = true;
            else if (f == 1) i1.Num4 = true;
            else if (f >= 2) i1.RightClick = true;

            // P2 reacts after a 6-frame human delay and rushes to interrupt.
            var i2 = new PlayerInput { MouseWorldPosition = rig.P1.Body.Position };
            if (f >= 6)
            {
                float gap = rig.P2.Body.Position.X - rig.P1.Body.Position.X;
                if (useDash && f == 6) { i2.Space = true; i2.Shift = true; }
                else if (useDash && f == 7) { i2.Shift = true; i2.Left = true; }
                else if (gap > 34f) i2.Left = true;
                else if (f % 6 == 0) i2.LeftClick = true;
            }

            rig.Step(i1, i2);
            if (rig.P1.Health < hp1Before - 0.01f) p2Connected = true;
        }

        bool planted = PlantTestArena.Plants(rig.Sim).Count > plantCountBefore;
        output.WriteLine($"0.6s SiegePod channel at 6 tiles (66px) vs {(useDash ? "Dash-in" : "Walk-in")} (6f delay): planted={planted}, P2 hit P1={p2Connected}");
        if (!useDash) Assert.True(planted, "Plain walking (60 px/s) is too slow to stop a 0.6s channel from 6 tiles away");
    }

    // ── 11. Ranged 1-Block Dirt Burial vs Mature Spitter ───────────────────────

    [Fact]
    public void RangedDirtBlock_BuriesOpposingSpitterImmediately()
    {
        var rig = FlatArena(gapPx: 10f * Ts, dirtFloor: true);
        int floorY   = PlantTestArena.FloorRow;
        int spitterX = (int)MathF.Floor(rig.P2.Body.Position.X / Ts) - 4;
        var spitter  = PlantTestArena.Spitter(rig.Sim, spitterX, floorY - 1, rig.P1);
        rig.Sim.SpawnEntity(spitter);
        PlantTestArena.Run2(rig.Sim, PlantTuning.SpitterGrowSeconds);   // mature and active

        float meterBefore = rig.P2.Abilities.Meters.BuildMove + rig.P2.Abilities.Meters.Build;
        // P2 selects Dirt (Num2) and places 1 block on the Spitter's cell (within BuildReach).
        rig.Step(default, new PlayerInput { Num2 = true });
        rig.Step(default, new PlayerInput
        {
            Shift = true, RightClick = true,
            MouseWorldPosition = PlantTestArena.CellCenter(spitterX, floorY - 1),
        });
        for (int f = 0; f < 25; f++) rig.Step(default, default);

        float meterSpent = meterBefore - (rig.P2.Abilities.Meters.BuildMove + rig.P2.Abilities.Meters.Build);
        output.WriteLine($"Ranged 1-block Dirt burial on mature Spitter (cost {PlantTuning.SpitterCost} vs {meterSpent:F1}): Dormant={spitter.Dormant}");
        Assert.True(spitter.Dormant, "Placing 1 Dirt block onto a Spitter immediately buries it (Dormant)");
    }

    // ── 12. Parrying Spitter Shot Arms GuardRetaliate ──────────────────────────

    [Fact]
    public void ParryingSpitterShot_AbsorbsDamageAndArmsGuardRetaliate()
    {
        var rig = FlatArena(gapPx: 10f * Ts, dirtFloor: true);
        int floorY   = PlantTestArena.FloorRow;
        int spitterX = (int)MathF.Floor(rig.P1.Body.Position.X / Ts) + 1;
        var spitter  = PlantTestArena.Spitter(rig.Sim, spitterX, floorY - 1, rig.P1);
        rig.Sim.SpawnEntity(spitter);
        PlantTestArena.Run2(rig.Sim, PlantTuning.SpitterGrowSeconds);
        float hp2Before = rig.P2.Health;
        bool sawShot = false, parriedAndCharged = false;

        for (int f = 0; f < 160; f++)
        {
            var shot = rig.Sim.Entities.OfType<SpitProjectile>().FirstOrDefault(s => !s.IsDead);
            var i2   = new PlayerInput { MouseWorldPosition = rig.P1.Body.Position };
            if (shot != null)
            {
                sawShot = true;
                float dist = Vector2.Distance(shot.Body.Position, rig.P2.Body.Position);
                // Raise guard inside the 7-frame perfect window right before impact!
                if (dist <= 30f)
                {
                    i2.Shift = true;
                    i2.MouseWorldPosition = shot.Body.Position;
                }
            }
            rig.Step(default, i2);
            if (rig.P2.Combat.GuardCharged) { parriedAndCharged = true; break; }
        }

        output.WriteLine($"Parrying Spitter shot: sawShot={sawShot}, GuardCharged={parriedAndCharged}, P2 dmg taken={hp2Before - rig.P2.Health:F2}");
        Assert.True(sawShot, "Spitter should fire a shot");
        Assert.True(parriedAndCharged, "Parrying a Spitter shot currently arms GuardCharged (0.60 HP GuardRetaliate)");
        Assert.Equal(0f, hp2Before - rig.P2.Health, 3);
    }

    // ── 13. SiegePod on 1-Block Dirt Pedestal Pierces Stone Wall & Hits Torso ──

    [Fact]
    public void SiegePod_OnStoneDirtPedestal_PiercesTwoTileWallAndHitsOpponent()
    {
        var rig = FlatArena(gapPx: 14f * Ts, dirtFloor: false);
        int floorY = PlantTestArena.FloorRow;
        int podX   = (int)MathF.Floor(rig.P1.Body.Position.X / Ts) + 2;
        int wallX  = (int)MathF.Floor(rig.P2.Body.Position.X / Ts) - 2;

        // 1-tile Dirt pedestal on stone + horizontal SiegePod on top; P2 hides behind a 2-wide Stone wall + spikes.
        rig.Sim.Chunks.EditorSetCell(podX, floorY - 1, TileState.Solid, TileType.Dirt);
        rig.Sim.Chunks.EditorSetCell(wallX,     floorY - 1, TileState.Solid, TileType.Stone);
        rig.Sim.Chunks.EditorSetCell(wallX,     floorY - 2, TileState.Solid, TileType.Stone);
        rig.Sim.Chunks.EditorSetCell(wallX,     floorY - 3, TileState.Solid, TileType.Stone);
        rig.Sim.Chunks.EditorSetCell(wallX - 1, floorY - 1, TileState.Solid, TileType.Stone);
        rig.Sim.Chunks.EditorSetCell(wallX - 1, floorY - 2, TileState.Solid, TileType.Stone);
        rig.Sim.Chunks.EditorSetCell(wallX - 1, floorY - 3, TileState.Solid, TileType.Stone);

        var site = new PlantSite(podX, floorY - 2, PlantRoot.Below);
        // Drag vector must exceed PlantTuning.SiegePodMinDrag (0.5 tiles) to lock horizontal aim.
        var pod  = new SiegePodPlant(site, rig.P1.Id, rig.P1.Faction, rig.P1.Team, new Vector2(40f, 0f));
        rig.Sim.SpawnEntity(pod);

        // Move P1 safely behind the 55px blast disc and wait 6.2 s for the pod to ripen & fire.
        rig.P1.Body.Position -= new Vector2(8f * Ts, 0f);
        float hp2Before = rig.P2.Health;
        bool p2Stunned = false;

        for (int f = 0; f < 390; f++)
        {
            rig.Step(default, default);
            if (rig.P2.Combat.StunActive) p2Stunned = true;
        }

        float dmg2 = hp2Before - rig.P2.Health;
        bool wallPierced = rig.Sim.Chunks.GetCellState(wallX, floorY - 2) != TileState.Solid
                        && rig.Sim.Chunks.GetCellState(wallX - 1, floorY - 2) != TileState.Solid;
        output.WriteLine($"SiegePod on 1-block dirt pedestal vs 2-thick Stone wall (14 tiles): wallPierced={wallPierced}, P2 dmg={dmg2:F2} HP, stunned={p2Stunned}");

        Assert.True(wallPierced, "2-lane lance should pierce a 2-thick Stone wall");
        Assert.True(dmg2 >= 1.5f, $"Elevated SiegePod lance should hit P2's torso for ~1.6 HP (dealt {dmg2:F2})");
        Assert.True(p2Stunned, "Lance should stun P2");
    }
}
