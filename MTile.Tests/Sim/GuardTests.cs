using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// Guard is a TIMED parry (CombatState.ResolveGuard), not a shield you hold: it absorbs
// a hit outright only in the brief window after the stance comes up, leaks progressively
// more the longer the button is held, and breaks on anything that leaks through. Every
// deactivation costs a re-entry cooldown EXCEPT a clean block, which spends the stance
// but refunds the wait — so blocking a flurry is a run of correct reads, and a mash or a
// mistimed guess is not.
//
// These tests pin both halves of that: the penetration curve itself, and the render-side
// cue stamps (LastParryFrame / LastParryDir / LastParryCharged for a perfect block,
// LastBlockFrame / LastBlockDir / LastBlockLeak for a late one) that GameAudio.GuardParry,
// GameAudio.GuardBlock and HitFeelSystem derive the sounds and sparks from. If the stamps stop being
// written, or stop surviving a snapshot restore, the cue silently stops firing (or
// double-fires after a rollback) with nothing else in the suite noticing.
public class GuardTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;
    private const int   GuardFrame = 42;

    // Mirrors the private constants in CombatState — see the comments there.
    private const int PerfectWindowFrames = 7;    // FromSeconds(0.12, 1/60)
    private const int FalloffFrames       = 36;   // FromSeconds(0.60, 1/60)
    private const int BreakRecoveryFrames = 30;   // FromSeconds(0.50, 1/60)
    private const int CooldownFrames      = 9;    // FromSeconds(0.15, 1/60)

    // Weak enough to arm GuardRetaliate (GuardChargeMaxDamage is 1.0) - and, since
    // 2026-11-05, light enough (<= GuardHoldMaxDamage 0.5) to be BLOCKED by a held guard
    // outside the perfect window. LeakDamage is the first weight that gets through a
    // held guard (a finisher / heavy), which is what the leak and break tests need.
    private const float WeakDamage   = 0.5f;
    private const float LeakDamage   = 0.6f;
    private const float StrongDamage = 3.0f;

    private static CombatState Guarding()
    {
        var c = new CombatState();
        c.BeginGuard(GuardFrame);
        return c;
    }

    // Attacker on the right, player facing right: the impulse pushes the player LEFT,
    // so the direction back toward the attacker is +X.
    private static Vector2 ImpulseFromTheRight => new Vector2(-200f, 0f);

    // Default weight is the first that LEAKS through a held guard (the ramp / break tests);
    // the parry tests are weight-blind inside the perfect window.
    private static GuardOutcome HitAt(CombatState c, int frame, float damage = LeakDamage,
                                      int facing = 1)
        => c.ResolveGuard(ImpulseFromTheRight, damage, facing, frame, Dt);

    // ── The perfect window ──────────────────────────────────────────────────────

    [Fact]
    public void HitInsideTheWindowIsAbsorbedCompletely()
    {
        var c = Guarding();

        var g = HitAt(c, GuardFrame + PerfectWindowFrames);

        Assert.True(g.Absorbed);
        Assert.Equal(0f, g.DamageScale);
        Assert.Equal(0f, g.KnockbackScale);
        // The block spends the stance — but not as a break, and not for a price.
        Assert.False(c.GuardActive);
        Assert.False(c.GuardBroken);
        Assert.True(c.GuardBlockRefund);
    }

    // The whole point of the refund: block, come straight back up, block again.
    [Fact]
    public void CleanBlockRefundsTheReEntryCooldown()
    {
        var c = Guarding();
        int blockFrame = GuardFrame + 1;
        HitAt(c, blockFrame);

        c.EndGuard(blockFrame + 1, Dt);          // GuardAction drops out the next frame

        Assert.False(c.GuardOnCooldown(blockFrame + 1));
        Assert.False(c.GuardBlockRefund);        // consumed, not permanent

        // Re-guard immediately and the next hit is blocked just as cleanly.
        c.BeginGuard(blockFrame + 2);
        Assert.True(HitAt(c, blockFrame + 3).Absorbed);
    }

    // ...but only ONE refund per block. A second deactivation pays like any other.
    [Fact]
    public void RefundDoesNotCarryPastTheDeactivationItPaysFor()
    {
        var c = Guarding();
        HitAt(c, GuardFrame + 1);
        c.EndGuard(GuardFrame + 2, Dt);          // free

        c.BeginGuard(GuardFrame + 3);
        c.EndGuard(GuardFrame + 4, Dt);          // released without blocking anything

        Assert.True(c.GuardOnCooldown(GuardFrame + 5));
    }

    // A leak is not a block: breaking never refunds.
    [Fact]
    public void BreakingTheGuardCostsTheCooldownToo()
    {
        var c = Guarding();
        HitAt(c, GuardFrame + 600);              // leaks through, breaks the stance

        Assert.False(c.GuardBlockRefund);
        c.EndGuard(GuardFrame + 601, Dt);
        Assert.True(c.GuardOnCooldown(GuardFrame + 602));
    }

    [Fact]
    public void AbsorbedHitStampsFrameAndIncomingDirection()
    {
        var c = Guarding();

        HitAt(c, GuardFrame + 1);

        Assert.Equal(GuardFrame + 1, c.LastParryFrame);
        Assert.True(c.LastParryDir.X > 0.99f);          // unit vector toward the attacker
        Assert.Equal(1f, c.LastParryDir.Length(), 3);
    }

    [Fact]
    public void ChargedFlagTracksWhetherRetaliateWasArmed()
    {
        var weak = Guarding();
        HitAt(weak, GuardFrame + 1, WeakDamage);
        Assert.True(weak.GuardCharged);
        Assert.True(weak.LastParryCharged);

        var strong = Guarding();
        HitAt(strong, GuardFrame + 1, StrongDamage);
        Assert.False(strong.GuardCharged);
        Assert.False(strong.LastParryCharged);   // still a clean block, just no counter
        Assert.Equal(GuardFrame + 1, strong.LastParryFrame);
    }

    // ── Penetration past the window ─────────────────────────────────────────────

    [Fact]
    public void PenetrationRampsWithHowLongGuardWasHeld()
    {
        // One frame past the window leaks essentially nothing...
        var early = Guarding();
        var gEarly = HitAt(early, GuardFrame + PerfectWindowFrames + 1);
        Assert.False(gEarly.Absorbed);
        Assert.InRange(gEarly.DamageScale, 0f, 0.05f);

        // ...halfway down the ramp, about half the saturated leak...
        var mid = Guarding();
        var gMid = HitAt(mid, GuardFrame + PerfectWindowFrames + FalloffFrames / 2);
        Assert.InRange(gMid.DamageScale,    0.30f, 0.45f);
        Assert.InRange(gMid.KnockbackScale, 0.20f, 0.30f);

        // ...and it is monotonic in between.
        Assert.True(gMid.DamageScale > gEarly.DamageScale);
    }

    [Fact]
    public void HoldingGuardIndefinitelySaturates()
    {
        var c = Guarding();

        // Far beyond the falloff — this is the "just holding Shift forever" case.
        var g = HitAt(c, GuardFrame + 600);

        Assert.False(g.Absorbed);
        Assert.Equal(0.75f, g.DamageScale,    3);
        Assert.Equal(0.50f, g.KnockbackScale, 3);
    }

    // A leaked hit is still a hit that landed: it must not stamp the PARRY cue, or the
    // clean-parry ting would play over a hit that actually got through. It stamps the
    // late-block cue instead, with the leak saturated.
    [Fact]
    public void LeakedHitStampsTheBlockCueNotTheParryCue()
    {
        var c = Guarding();

        HitAt(c, GuardFrame + 600);

        Assert.Equal(0, c.LastParryFrame);
        Assert.Equal(GuardFrame + 600, c.LastBlockFrame);
        Assert.True(c.LastBlockDir.X > 0.99f);         // unit vector toward the attacker
        Assert.Equal(1f, c.LastBlockDir.Length(), 3);
        Assert.Equal(1f, c.LastBlockLeak, 3);
    }

    // Just past the window the guard still stops everything — it just breaks doing it.
    // The block cue carries that: leak ≈ 0, so the sound reads as a solid block and
    // GameAudio.HitConnect mixes the hit clip back by (nearly) nothing.
    [Fact]
    public void JustLateBlockStampsANearZeroLeak()
    {
        var c = Guarding();

        var g = HitAt(c, GuardFrame + PerfectWindowFrames + 1);

        Assert.False(g.Absorbed);
        Assert.Equal(GuardFrame + PerfectWindowFrames + 1, c.LastBlockFrame);
        Assert.Equal(1f / FalloffFrames, c.LastBlockLeak, 3);
        Assert.Equal(g.DamageScale, 0.75f * c.LastBlockLeak, 4);   // the same t the scales use
    }

    // The two cues are exclusive: a perfect block never writes the late-block stamp.
    [Fact]
    public void PerfectBlockLeavesNoLateBlockCue()
    {
        var c = Guarding();

        HitAt(c, GuardFrame + PerfectWindowFrames);

        Assert.Equal(0, c.LastBlockFrame);
        Assert.Equal(GuardFrame + PerfectWindowFrames, c.LastParryFrame);
    }

    // ── Break + recovery ────────────────────────────────────────────────────────

    [Fact]
    public void AnythingThatGetsThroughBreaksTheGuard()
    {
        var c = Guarding();

        HitAt(c, GuardFrame + PerfectWindowFrames + 1);

        Assert.False(c.GuardActive);
        Assert.True(c.GuardBroken);
    }

    // Out of the front cone the guard never met the hit, so it neither filters it nor
    // survives it.
    // A held guard BLOCKS a light hit outside the perfect window (2026-11-05): chip,
    // a small shove, no break, the stance stays up - the answer to slash spam.
    [Fact]
    public void HeldGuardBlocksALightHitLate_WithoutBreaking()
    {
        var c = Guarding();
        var g = HitAt(c, GuardFrame + PerfectWindowFrames + 20, WeakDamage);
        Assert.False(g.Absorbed);
        Assert.True(g.Blocked);
        Assert.InRange(g.DamageScale, 0.05f, 0.30f);
        Assert.InRange(g.KnockbackScale, 0.1f, 0.5f);
        Assert.True(c.GuardActive, "a blocked light hit must not drop the stance");
        Assert.False(c.GuardBroken);
        Assert.Equal(0f, c.LastBlockLeak, 3);
    }

    // A thrown clod hits harder the more blocks it holds, but a raised shield stops it
    // whatever its size: chip, no hitstun, and the stance stays up.
    [Theory]
    [InlineData(2)]
    [InlineData(9)]
    public void HeldGuardBlocksAThrownClodOfAnySize(int blocks)
    {
        float y = 6f * Chunk.TileSize - PlayerCharacter.Radius;
        var terrain = SimTerrain.FromAscii(string.Join("\n",
            System.Linq.Enumerable.Repeat(new string('O', 40), 6).Concat(System.Linq.Enumerable.Repeat(new string('X', 40), 2))));
        var sim = new Simulation(terrain, new Vector2(100f, y));
        var guard = new PlayerInput { Shift = true, MouseWorldPosition = new Vector2(400f, y) };
        for (int f = 0; f < 40; f++) sim.Step(guard);
        var p = sim.Player;
        Assert.True(p.Abilities.Combat.GuardActive, "setup: the guard should be up");
        float before = p.Health;
        sim.SpawnEntity(LobbedAreaProjectile.MakeAutoThrown(p.Body.Position + new Vector2(80f, 0f),
            new Vector2(-400f, -20f), blocks, TileType.Dirt, 9001, Faction.Enemy));
        for (int f = 0; f < 40 && p.Abilities.Combat.LastBlockFrame <= 0; f++) sim.Step(guard);

        var c = p.Abilities.Combat;
        output.WriteLine($"{blocks} blocks: lost {before - p.Health:F3} of {LobbedAreaProjectile.BodyDamage(blocks):F2}");
        Assert.True(c.LastBlockFrame > 0, "setup: the clod should have met the guard");
        Assert.True(c.GuardActive && !c.GuardBroken && !c.HitstunActive, "the shield holds");
        Assert.True(before - p.Health < 0.5f * LobbedAreaProjectile.BodyDamage(blocks), "chip only");
    }

    // ...and the same late hit one weight class up leaks and breaks (the heavies and
    // grabs are what beat a held guard).
    [Fact]
    public void HeldGuardLeaksAndBreaksOnAHeavyHitLate()
    {
        var c = Guarding();
        var g = HitAt(c, GuardFrame + PerfectWindowFrames + 20, LeakDamage);
        Assert.False(g.Blocked);
        Assert.True(g.DamageScale > 0f);
        Assert.False(c.GuardActive);
        Assert.True(c.GuardBroken);
    }

    [Fact]
    public void HitFromBehindIsUnfilteredAndStillBreaksTheGuard()
    {
        var c = Guarding();

        var g = HitAt(c, GuardFrame + 1, WeakDamage, facing: -1);

        Assert.False(g.Absorbed);
        Assert.Equal(1f, g.DamageScale);
        Assert.Equal(1f, g.KnockbackScale);
        Assert.Equal(0, c.LastParryFrame);
        Assert.Equal(0, c.LastBlockFrame);     // the guard never met it: not a block either
        Assert.True(c.GuardBroken);
    }

    // ── Aim ──────────────────────────────────────────────────────────────────────
    // GuardAction points the shield at the cursor (CombatState.GuardDir); the cone is
    // centred on that aim, not on left/right facing.

    [Fact]
    public void AimedGuardBlocksWhereItPointsRegardlessOfFacing()
    {
        var c = Guarding();
        c.GuardDir = new Vector2(0f, -1f);              // shield held overhead

        // Attacker above: the impulse pushes the player DOWN (+Y).
        var g = c.ResolveGuard(new Vector2(0f, 200f), WeakDamage, facing: 1, GuardFrame + 1, Dt);

        Assert.True(g.Absorbed);
        Assert.True(c.LastParryDir.Y < -0.99f);
    }

    [Fact]
    public void AimedGuardLeavesTheFacingSideOpen()
    {
        var c = Guarding();
        c.GuardDir = new Vector2(0f, -1f);              // overhead, while facing right

        var g = HitAt(c, GuardFrame + 1);               // straight in from the right

        Assert.False(g.Absorbed);
        Assert.Equal(1f, g.DamageScale);
        Assert.True(c.GuardBroken);
    }

    [Fact]
    public void GuardAimSurvivesSnapshotRestore()
    {
        var c = Guarding();
        c.GuardDir = new Vector2(0f, -1f);
        var saved = c.Clone();
        c.GuardDir = new Vector2(1f, 0f);

        c.CopyFrom(saved);

        Assert.Equal(new Vector2(0f, -1f), c.GuardDir);
    }

    [Fact]
    public void UnguardedHitIsUnfiltered()
    {
        var c = new CombatState();   // never guarded

        var g = HitAt(c, GuardFrame);

        Assert.False(g.Absorbed);
        Assert.Equal(1f, g.DamageScale);
        Assert.Equal(1f, g.KnockbackScale);
        Assert.False(c.GuardBroken);
    }

    // The recovery lockout needs BOTH halves. Without the release requirement, a player
    // holding Shift through a break would get a fresh perfect window every recovery
    // period, and "held indefinitely" would never actually saturate.
    [Fact]
    public void BreakRecoveryNeedsBothTheCountdownAndAReleasedButton()
    {
        var c = Guarding();
        int breakFrame = GuardFrame + 600;
        HitAt(c, breakFrame);
        Assert.True(c.GuardBroken);

        // Countdown still running, button still down.
        c.Tick(breakFrame + BreakRecoveryFrames - 1, guardHeld: true);
        Assert.True(c.GuardBroken);

        // Countdown expired, but the button is still held.
        c.Tick(breakFrame + BreakRecoveryFrames, guardHeld: true);
        Assert.True(c.GuardBroken);

        // Released.
        c.Tick(breakFrame + BreakRecoveryFrames, guardHeld: false);
        Assert.False(c.GuardBroken);
    }

    [Fact]
    public void ReleasingEarlyDoesNotSkipTheCountdown()
    {
        var c = Guarding();
        int breakFrame = GuardFrame + 600;
        HitAt(c, breakFrame);

        c.Tick(breakFrame + 1, guardHeld: false);

        Assert.True(c.GuardBroken);
    }

    // Re-guarding after a break starts a fresh window — the stance is a new one.
    [Fact]
    public void ReGuardingAfterRecoveryRestoresThePerfectWindow()
    {
        var c = Guarding();
        int breakFrame = GuardFrame + 600;
        HitAt(c, breakFrame);
        c.Tick(breakFrame + BreakRecoveryFrames, guardHeld: false);

        int reGuardFrame = breakFrame + BreakRecoveryFrames + 5;
        c.BeginGuard(reGuardFrame);

        Assert.True(HitAt(c, reGuardFrame + 1).Absorbed);
    }

    // ── Re-entry cooldown ───────────────────────────────────────────────────────

    // Every deactivation, not just a break, locks re-entry briefly — otherwise the
    // timing model is free to game by mashing Shift for a fresh window per press.
    [Fact]
    public void DeactivatingGuardStartsAReEntryCooldown()
    {
        var c = Guarding();
        int releaseFrame = GuardFrame + 20;

        c.EndGuard(releaseFrame, Dt);

        Assert.True(c.GuardOnCooldown(releaseFrame));
        Assert.True(c.GuardOnCooldown(releaseFrame + CooldownFrames - 1));
        Assert.False(c.GuardOnCooldown(releaseFrame + CooldownFrames));
    }

    // ── Snapshot ────────────────────────────────────────────────────────────────

    // The whole timing model reads GuardStartFrame, and the cue dedupes on the parry
    // stamp — a field dropped from CopyFrom would make a rolled-back guard mistime its
    // own window or re-fire its block sound on every re-sim.
    [Fact]
    public void GuardStateSurvivesSnapshotRestore()
    {
        var c = Guarding();
        var savedGuarding = c.Clone();     // mid-stance, window still open

        HitAt(c, GuardFrame + 1);          // absorbed: stamps the cue, spends the stance
        var savedBlocked = c.Clone();

        c.BeginGuard(GuardFrame + 2);
        HitAt(c, GuardFrame + 600);        // leaks + breaks
        var savedBroken = c.Clone();

        c.CopyFrom(savedGuarding);
        Assert.True(c.GuardActive);
        Assert.False(c.GuardBroken);
        Assert.Equal(GuardFrame, c.GuardStartFrame);
        // Restored mid-guard, the window is still measured from the original entry.
        Assert.True(HitAt(c, GuardFrame + 2).Absorbed);

        c.CopyFrom(savedBlocked);
        Assert.Equal(GuardFrame + 1, c.LastParryFrame);
        Assert.True(c.LastParryDir.X > 0.99f);
        Assert.True(c.LastParryCharged);
        Assert.True(c.GuardBlockRefund);   // a rolled-back block keeps its refund

        c.CopyFrom(savedBroken);
        Assert.True(c.GuardBroken);
        Assert.False(c.GuardBlockRefund);
        Assert.Equal(GuardFrame + 600 + BreakRecoveryFrames, c.GuardBreakExpireFrame);
        Assert.Equal(GuardFrame + 600, c.LastBlockFrame);   // the late-block cue rolls back too
        Assert.True(c.LastBlockDir.X > 0.99f);
        Assert.Equal(1f, c.LastBlockLeak, 3);
    }

    [Fact]
    public void CooldownSurvivesSnapshotRestore()
    {
        var c = Guarding();
        c.EndGuard(GuardFrame + 20, Dt);
        var saved = c.Clone();

        c.GuardCooldownExpireFrame = 0;
        c.CopyFrom(saved);

        Assert.True(c.GuardOnCooldown(GuardFrame + 21));
    }

    // ── The cooldown, wired through the action FSM ──────────────────────────────

    // A pure-CombatState test can't catch GuardAction forgetting to read the cooldown,
    // so this runs the real FSM: one player, no attacker, mashing Shift on a 1-frame
    // release. Guard must sit out the lockout between presses instead of re-entering
    // the moment the button comes back down.
    [Fact]
    public void MashingShiftCannotKeepGuardUp()
    {
        // dt is 1/30 here (SimConfigMulti's default), so the cooldown is 4 frames.
        const float SimDt = 1f / 60f;
        int cooldown = SimFrames.FromSeconds(0.15f, SimDt);

        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        // Hold 6, release 1, hold forever — the tightest mash the input allows.
        var script = new InputScript()
            .For   (5, default(PlayerInput))
            .For   (6, new PlayerInput { Shift = true })
            .For   (1, default(PlayerInput))
            .Forever  (new PlayerInput { Shift = true });

        var guarded = new List<bool>();
        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = terrain,
            Frames  = 70,
            Dt      = SimDt,
            Gravity = new Vector2(0f, 600f),
            Players = new[] { new SimPlayer { StartPosition = new Vector2(60f, 2f * Chunk.TileSize - PlayerCharacter.Radius), Script = script } },
        },
        onFrame: (f, ps) => guarded.Add(ps[0].CurrentActionName == "GuardAction"));

        int first = guarded.IndexOf(true);
        Assert.True(first >= 0, "Holding Shift should raise the guard at all.");

        int lastOfFirstRun = first;
        while (lastOfFirstRun + 1 < guarded.Count && guarded[lastOfFirstRun + 1]) lastOfFirstRun++;
        int back = guarded.FindIndex(lastOfFirstRun + 1, g => g);
        output.WriteLine($"guard {first}..{lastOfFirstRun}, back@{back}, cooldown={cooldown}");

        Assert.True(back > 0, "Guard should come back after the cooldown.");
        Assert.True(back - lastOfFirstRun > cooldown,
            $"Re-press must wait out the cooldown (gap {back - lastOfFirstRun}, cooldown {cooldown}).");
    }

    // ── What a perfect parry costs the attacker ─────────────────────────────────

    // A masher throws the ground string into a guard. Blocked, the string keeps coming; its
    // first hit perfectly parried, they may not start anything until the parry's lag is over.
    [Theory]
    [InlineData(18, true)]
    [InlineData(5, false)]
    public void PerfectParry_StopsAMashersString(int guardFrame, bool parries)
    {
        const float SimDt = 1f / 60f;
        float y = 2f * Chunk.TileSize - PlayerCharacter.Radius;
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        var aimRight = new Vector2(220f, y);
        var aimLeft  = new Vector2(0f, y);
        var guard = new InputScript()
            .For(guardFrame, new PlayerInput { MouseWorldPosition = aimRight })
            .Forever(new PlayerInput { MouseWorldPosition = aimRight, Shift = true });
        var masher = new InputScript().For(20, new PlayerInput { MouseWorldPosition = aimLeft, Left = true });
        for (int i = 0; i < 30; i++)
            masher = masher.For(2, new PlayerInput { MouseWorldPosition = aimLeft, LeftClick = true })
                           .For(2, new PlayerInput { MouseWorldPosition = aimLeft });

        int stopped = -1, next = -1;
        bool parried = false, firstOver = false;
        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = terrain, Frames = 140, Dt = SimDt, Gravity = new Vector2(0f, 600f),
            Players = new[]
            {
                new SimPlayer { StartPosition = new Vector2(70f, y),  Script = guard },
                new SimPlayer { StartPosition = new Vector2(125f, y), Script = masher, Faction = Faction.Neutral },
            },
        },
        onFrame: (f, ps) =>
        {
            var c = ps[0].Abilities.Combat;
            if (stopped < 0 && (c.LastParryFrame > 0 || c.LastBlockFrame > 0)) { stopped = f; parried = c.LastParryFrame > 0; }
            if (stopped < 0 || next >= 0) return;
            bool slashing = ps[1].CurrentAction is SlashLikeAction;
            if (!slashing) firstOver = true;
            else if (firstOver || ps[1].CurrentAction is not GroundSlash1) next = f;
        });

        int lag = SimFrames.FromSeconds(CombatState.ParriedRecoverySeconds, SimDt)
                + SimFrames.FromSeconds(CombatState.GuardParryHitstopSeconds, SimDt);
        output.WriteLine($"stopped @{stopped} parried={parried}, next attack @{next}, lag {lag}");
        Assert.True(stopped > 0, "setup: the first slash should have met the guard");
        Assert.Equal(parries, parried);
        Assert.True(next > 0, "the masher should get to attack again eventually");
        if (parries) Assert.True(next - stopped >= lag, $"attacked {next - stopped}f after being parried");
        else         Assert.True(next - stopped <  lag, $"a plain block should not cost this much ({next - stopped}f)");
    }

    // ── Movement & locked facing while guarding ─────────────────────────────────

    [Fact]
    public void GuardAllowsWalkingBackwardsWithLockedFacingAndFrontHemisphereAim()
    {
        const float SimDt = 1f / 60f;
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        // Settle onto the floor facing right, raise guard, walk left (backwards) with
        // cursor in front, then move cursor behind the player while still backpedalling,
        // then release Shift while still holding Left so facing unlocks.
        var cursorRight = new Vector2(300f, 20f);
        var cursorLeft  = new Vector2(-100f, 20f);
        var script = new InputScript()
            .For(20, new PlayerInput { Right = true, MouseWorldPosition = cursorRight })
            .For( 4, new PlayerInput { Shift = true, MouseWorldPosition = cursorRight })
            .For(20, new PlayerInput { Shift = true, Left = true, MouseWorldPosition = cursorRight })
            .For(15, new PlayerInput { Shift = true, Left = true, MouseWorldPosition = cursorLeft })
            .For( 5, new PlayerInput { Left = true, MouseWorldPosition = cursorLeft });

        float xAtBackpedalStart = 0f, xAtBackpedalEnd = 0f;
        int   facingAfterRelease = 0;
        bool  sawWalkBackSample = false;

        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = terrain,
            Frames  = 64,
            Dt      = SimDt,
            Gravity = new Vector2(0f, 600f),
            Players = new[] { new SimPlayer { StartPosition = new Vector2(160f, 20f), Script = script } },
        },
        onFrame: (f, ps) =>
        {
            var p = ps[0];
            if (f == 24) xAtBackpedalStart = p.Body.Position.X;
            if (f >= 24 && f < 59)
            {
                Assert.Equal("GuardAction", p.CurrentActionName);
                Assert.Equal(1, p.Facing);
                Assert.True(p.Combat.GuardDir.X >= -1e-4f,
                    $"frame {f}: shield aim must stay in the locked front hemisphere (got {p.Combat.GuardDir})");
                if (f >= 34 && p.Body.Velocity.X < -GroundLocomotionDriver.WalkSpeedThreshold
                    && System.MathF.Abs(p.Body.Velocity.X) <= GroundLocomotionDriver.RunSpeedThreshold)
                    sawWalkBackSample = true;
            }
            if (f == 58) xAtBackpedalEnd = p.Body.Position.X;
            if (f == 59) facingAfterRelease = p.Facing;
        });

        output.WriteLine($"backpedal x: {xAtBackpedalStart:F1} -> {xAtBackpedalEnd:F1}, releaseFacing={facingAfterRelease}");
        Assert.True(xAtBackpedalEnd < xAtBackpedalStart - 5f,
            $"Player should move left while guarding and holding Left ({xAtBackpedalStart:F1} -> {xAtBackpedalEnd:F1}).");
        Assert.True(sawWalkBackSample,
            "Backpedalling speed under GuardAction should sit in GroundLocomotionDriver's WalkBack band.");
        Assert.Equal(-1, facingAfterRelease);
    }

    [Fact]
    public void PressingShiftAndOppositeDirectionTogether_KeepsOriginalFacing()
    {
        const float SimDt = 1f / 60f;
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        var cursorRight = new Vector2(300f, 20f);
        var script = new InputScript()
            .For(20, new PlayerInput { Right = true, MouseWorldPosition = cursorRight })
            .For( 4, new PlayerInput { MouseWorldPosition = cursorRight })
            .For(15, new PlayerInput { Shift = true, Left = true, MouseWorldPosition = cursorRight });

        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = terrain,
            Frames  = 39,
            Dt      = SimDt,
            Gravity = new Vector2(0f, 600f),
            Players = new[] { new SimPlayer { StartPosition = new Vector2(160f, 20f), Script = script } },
        },
        onFrame: (f, ps) =>
        {
            if (f >= 24)
            {
                Assert.Equal("GuardAction", ps[0].CurrentActionName);
                Assert.Equal(1, ps[0].Facing);
            }
        });
    }

    [Fact]
    public void GuardSurvivesDescendingStepsWithoutDropping()
    {
        const float SimDt = 1f / 60f;
        // Two 1-tile steps descending to the right, then a 2-tile step down.
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXOOOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        float ts = Chunk.TileSize;
        var cursorRight = new Vector2(400f, 3f * ts);
        var script = new InputScript()
            .For(20, new PlayerInput { MouseWorldPosition = cursorRight })
            .Forever(new PlayerInput { Shift = true, Right = true, MouseWorldPosition = cursorRight });

        float startY = 0f, endY = 0f;
        bool sawFallingWhileGuarding = false;

        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = terrain,
            Frames  = 240,
            Dt      = SimDt,
            Gravity = new Vector2(0f, 600f),
            Players = new[] { new SimPlayer { StartPosition = new Vector2(9f * ts, 1.5f * ts), Script = script } },
        },
        onFrame: (f, ps) =>
        {
            var p = ps[0];
            if (f == 20) startY = p.Body.Position.Y;
            if (f >= 20)
            {
                Assert.Equal("GuardAction", p.CurrentActionName);
                if (p.CurrentStateName == "FallingState") sawFallingWhileGuarding = true;
            }
            endY = p.Body.Position.Y;
        });

        output.WriteLine($"step descent Y: {startY:F1} -> {endY:F1}, sawFallingWhileGuarding={sawFallingWhileGuarding}");
        Assert.True(endY > startY + 3f * ts,
            $"Player should have descended all steps ({startY:F1} -> {endY:F1}).");
        Assert.True(sawFallingWhileGuarding,
            "Descending the steps should enter FallingState briefly while keeping GuardAction up.");
    }

    [Fact]
    public void GuardStillDropsAfterFallingOffATallCliff()
    {
        const float SimDt = 1f / 60f;
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXOOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

        float ts = Chunk.TileSize;
        var cursorRight = new Vector2(400f, 2f * ts);
        var script = new InputScript()
            .For(20, new PlayerInput { MouseWorldPosition = cursorRight })
            .Forever(new PlayerInput { Shift = true, Right = true, MouseWorldPosition = cursorRight });

        int firstFall = -1, guardDropped = -1;
        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = terrain,
            Frames  = 160,
            Dt      = SimDt,
            Gravity = new Vector2(0f, 600f),
            Players = new[] { new SimPlayer { StartPosition = new Vector2(8.5f * ts, 0.5f * ts), Script = script } },
        },
        onFrame: (f, ps) =>
        {
            var p = ps[0];
            if (f >= 20 && firstFall < 0 && p.CurrentStateName == "FallingState")
                firstFall = f;
            if (firstFall >= 0 && guardDropped < 0 && p.CurrentActionName != "GuardAction")
                guardDropped = f;
        });

        output.WriteLine($"cliff firstFall@{firstFall}, guardDropped@{guardDropped}");
        Assert.True(firstFall >= 20, "Player should walk off the cliff into FallingState.");
        Assert.True(guardDropped > firstFall + 5,
            $"Guard should survive the initial step-off grace before dropping (fall@{firstFall}, drop@{guardDropped}).");
    }
}
