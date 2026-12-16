using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// The recovery-airlock transition graph (commit profiles + eviction lookahead +
// the Ready-merged RecoveryAction). Three scenarios pin the design:
//
//   1. Guard DURING a stab wind-up — the stab's CommitProfile quotes a cheap
//      evict, RecoveryAction preempts the stab, and guard comes out of the short
//      countdown within a few frames. (The old FSM either let guard cancel the
//      stab anywhere via raw priority, or nothing at all — this pins the middle.)
//   2. Guard request during the stab's STRIKE — user intent is always
//      expressible: the eviction (bidding guard's Passive 40 over the stab's
//      Active 30) cuts the strike short, but at the FULL tail price, so the
//      trade is real. A mashed slash (Passive 30) can NOT do the same — the
//      inherited bid loses the priority race (scenario 4).
//   3. LMB pressed during an attack's recovery and HELD — the countdown runs
//      out into the charge posture (index 0 = the merged Ready), and the release
//      gesture fires the buffered attack with no dead frame in between.
//   4. Click mashed during the stab's strike — no eviction (priority race lost);
//      the stab completes and the buffered click fires only out of index 0.
public class RecoveryTransitionTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;

    private static ChunkMap FlatGround() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static readonly float   RestY        = 2f * Chunk.TileSize - PlayerCharacter.Radius;
    private static readonly Vector2 Start        = new(70f, RestY);
    private static readonly Vector2 PressMouse   = new(120f, RestY);
    private static readonly Vector2 ReleaseMouse = new(180f, RestY);   // 60px swipe ⇒ Stab

    private static SimConfigMulti Build(InputScript script, int frames = 70) => new SimConfigMulti
    {
        Terrain = FlatGround(),
        Frames  = frames,
        Dt      = Dt,
        Gravity = new Vector2(0f, 600f),
        Players = new[] { new SimPlayer { StartPosition = Start, Script = script } },
    };

    // Per-frame action-name trace for a single-player run.
    private List<string> Trace(InputScript script, int frames = 70)
    {
        var names = new List<string>(frames);
        SimRunner.RunMulti(Build(script, frames),
            onFrame: (f, ps) => names.Add(ps[0].CurrentActionName));
        return names;
    }

    private static int First(List<string> names, string action, int from = 0)
    {
        for (int f = from; f < names.Count; f++) if (names[f] == action) return f;
        return -1;
    }

    private static int Count(List<string> names, string action)
    {
        int n = 0;
        foreach (var s in names) if (s == action) n++;
        return n;
    }

    // Stab gesture (as in AttackRecoilTests): press (1f) + swiped hold (8f ≈
    // 0.27s > the 0.2s click cap) + release ⇒ Stab intent at the release frame.

    // ── 1. Shift at stab START: cheap wind-up cancel through the airlock ─────
    [Fact]
    public void GuardDuringStabWindup_EvictsThroughRecovery_WithinAFewFrames()
    {
        // 60 Hz stab gesture: 1f press + 16f swipe (> 0.2s click cap) + release at f32.
        // Shift arrives 1f into the 10.8f wind-up: cheap Evict (6f) goes through RecoveryAction
        // into GuardAction well before the strike window opens.
        var script = new InputScript()
            .For   (15, new PlayerInput { MouseWorldPosition = PressMouse })
            .For   ( 1, new PlayerInput { LeftClick = true, MouseWorldPosition = PressMouse })
            .For   (16, new PlayerInput { LeftClick = true, MouseWorldPosition = ReleaseMouse })
            .For   ( 1, new PlayerInput { MouseWorldPosition = ReleaseMouse })
            .Forever   (new PlayerInput { Shift = true, MouseWorldPosition = ReleaseMouse });
        var names = Trace(script, frames: 80);

        int stabFirst  = First(names, "StabAction");
        int guardFirst = First(names, "GuardAction");
        int stabFrames = Count(names, "StabAction");
        output.WriteLine($"stab@{stabFirst} for {stabFrames}f, guard@{guardFirst}");

        Assert.True(stabFirst >= 0, "Stab gesture should fire StabAction.");
        Assert.True(guardFirst > stabFirst, "Guard should follow the stab, not preempt its entry frame.");
        Assert.True(stabFrames <= 6,
            $"Stab should be evicted during its wind-up, but stayed current {stabFrames} frames.");
        Assert.True(guardFirst - stabFirst <= 10,
            $"Guard should arrive within ~10 frames of the stab start (got {guardFirst - stabFirst}).");
        int recoveryFirst = First(names, "RecoveryAction", stabFirst);
        Assert.True(recoveryFirst >= 0 && recoveryFirst < guardFirst,
            "Eviction must pass through RecoveryAction before guard fires.");
    }

    // ── 2. Shift during the STRIKE: evicted at the full tail price ───────────
    [Fact]
    public void GuardDuringStabStrike_EvictsAtFullTailPrice()
    {
        // Shift arrives 14f after release (inside the strike window past 10.8f startup).
        // Eviction quotes full EndLag (24f) and guard enters once countdown reaches <= 12f (0.2s).
        var script = new InputScript()
            .For   (15, new PlayerInput { MouseWorldPosition = PressMouse })
            .For   ( 1, new PlayerInput { LeftClick = true, MouseWorldPosition = PressMouse })
            .For   (16, new PlayerInput { LeftClick = true, MouseWorldPosition = ReleaseMouse })
            .For   (14, new PlayerInput { MouseWorldPosition = ReleaseMouse })
            .Forever   (new PlayerInput { Shift = true, MouseWorldPosition = ReleaseMouse });

        var names = Trace(script, frames: 100);
        int stabFirst  = First(names, "StabAction");
        int guardFirst = First(names, "GuardAction");
        int stabFrames = Count(names, "StabAction");
        output.WriteLine($"stab@{stabFirst} for {stabFrames}f, guard@{guardFirst}");

        Assert.True(stabFirst >= 0, "Stab gesture should fire StabAction.");
        Assert.True(guardFirst >= 0, "Guard should be reachable mid-strike (user intent).");
        Assert.True(stabFrames >= 12 && stabFrames <= 20,
            $"Stab should be evicted mid-strike around the Shift frame (current {stabFrames} frames).");
        Assert.True(guardFirst - stabFirst >= 20 && guardFirst - stabFirst <= 35,
            $"Guard should arrive through the full-tail countdown (Δ {guardFirst - stabFirst} frames).");
        int recoveryFirst = First(names, "RecoveryAction", stabFirst);
        Assert.True(recoveryFirst >= 0 && recoveryFirst < guardFirst,
            "Eviction must pass through RecoveryAction before guard fires.");
    }

    // ── 3. LMB pressed during recovery and held: countdown → charge → attack ─
    [Fact]
    public void PressHeldThroughRecovery_ChargesAtIndexZero_AndFiresOnRelease()
    {
        // Quick click ⇒ GroundSlash1 (12f + 36f whiff recovery = 48f), with LMB re-pressed
        // one frame after the click and held with a swipe past recovery index 0.
        var script = new InputScript()
            .For   (15, new PlayerInput { MouseWorldPosition = PressMouse })
            .For   ( 1, new PlayerInput { LeftClick = true, MouseWorldPosition = PressMouse })
            .For   ( 1, new PlayerInput { MouseWorldPosition = PressMouse })              // release ⇒ Click ⇒ Slash1
            .For   (52, new PlayerInput { LeftClick = true, MouseWorldPosition = PressMouse })   // re-press + hold through recovery
            .For   ( 4, new PlayerInput { LeftClick = true, MouseWorldPosition = ReleaseMouse }) // swipe
            .Forever   (new PlayerInput { MouseWorldPosition = ReleaseMouse });           // release ⇒ Stab

        var names = Trace(script, frames: 100);
        int slashFirst = First(names, "GroundSlash1");
        int stabFirst  = First(names, "StabAction");
        output.WriteLine($"slash@{slashFirst}, stab@{stabFirst}");
        Assert.True(slashFirst >= 0, "Click should fire GroundSlash1.");
        Assert.True(stabFirst  >= 0, "Held press through recovery should still deliver the stab on release.");

        for (int f = slashFirst; f < stabFirst; f++)
            Assert.True(names[f] is "GroundSlash1" or "RecoveryAction",
                $"frame {f}: expected the airlock to hold the buffered press, got {names[f]}.");

        int releaseFrame = 73;
        Assert.True(stabFirst - releaseFrame <= 2,
            $"Stab should fire within ~2 frames of release (release≈f{releaseFrame}, stab@f{stabFirst}).");
    }

    // ── 4. Click mashed mid-strike: the priority race protects the stab ──────
    [Fact]
    public void MashedClickDuringStabStrike_DoesNotEvict()
    {
        // Stab enters at f32 (36f activation -> f68, plus 24f EndLag -> f92).
        // A click mashed mid-strike (f48) must NOT evict the stab (Passive 30 <= Active 30);
        // a buffered click near the end of recovery (f89) fires right at index 0.
        var script = new InputScript()
            .For   (15, new PlayerInput { MouseWorldPosition = PressMouse })
            .For   ( 1, new PlayerInput { LeftClick = true, MouseWorldPosition = PressMouse })
            .For   (16, new PlayerInput { LeftClick = true, MouseWorldPosition = ReleaseMouse })
            .For   (16, new PlayerInput { MouseWorldPosition = ReleaseMouse })
            .For   ( 1, new PlayerInput { LeftClick = true, MouseWorldPosition = ReleaseMouse })  // mid-strike mash
            .For   (40, new PlayerInput { MouseWorldPosition = ReleaseMouse })
            .For   ( 1, new PlayerInput { LeftClick = true, MouseWorldPosition = ReleaseMouse })  // tail buffer click
            .Forever   (new PlayerInput { MouseWorldPosition = ReleaseMouse });

        var names = Trace(script, frames: 120);
        int stabFirst  = First(names, "StabAction");
        int stabFrames = Count(names, "StabAction");
        int slashFirst = First(names, "GroundSlash1");
        if (slashFirst < 0) slashFirst = First(names, "AirSlash1");
        output.WriteLine($"stab@{stabFirst} for {stabFrames}f, slash@{slashFirst}");

        Assert.True(stabFirst >= 0, "Stab gesture should fire StabAction.");
        Assert.True(stabFrames >= 34,
            $"A mashed click must NOT cut the stab short (current only {stabFrames} frames).");
        Assert.True(slashFirst > 0, "The buffered click should still fire after the tail.");
        Assert.True(slashFirst - stabFirst >= 55,
            $"Slash fired early (Δ {slashFirst - stabFirst} frames) — it must wait out the whole tail.");
    }

    // ── 5. The charge curve: ramp → sweet spot → settle ──────────────────────
    [Fact]
    public void ChargeFraction_RampsSpikesAndSettles()
    {
        float ramp  = RecoveryAction.ChargeRampSeconds;
        float sweet = RecoveryAction.SweetSpotSeconds;

        Assert.Equal(0f,   RecoveryAction.ChargeFraction(0f));
        Assert.Equal(0.5f, RecoveryAction.ChargeFraction(ramp * 0.5f), 3);
        // Sweet spot: full charge across the whole window.
        Assert.Equal(1f, RecoveryAction.ChargeFraction(ramp));
        Assert.Equal(1f, RecoveryAction.ChargeFraction(ramp + sweet * 0.5f));
        Assert.Equal(1f, RecoveryAction.ChargeFraction(ramp + sweet));
        // Overheld: settles flat, forever — no decay to zero.
        Assert.Equal(RecoveryAction.SettleFraction, RecoveryAction.ChargeFraction(ramp + sweet + 0.01f));
        Assert.Equal(RecoveryAction.SettleFraction, RecoveryAction.ChargeFraction(10f));
    }

    // ── 6. No more 1s cap: an overheld charge keeps the ready posture ────────
    // The old MaxChargeHold spent the press at 1.0s and dumped the player out of
    // the wind-up — under charge scaling that would read "held longer, got
    // nothing". Now the stance persists as long as LMB is down (past PressEdge's
    // IntentBuffer lifetime too, which the button-latch continuation exists for)
    // and the release still fires the stab.
    [Fact]
    public void OverheldCharge_KeepsReadyPosture_AndStillFiresStabOnRelease()
    {
        const int holdFrames = 75;   // 2.5s at 30fps — well past ramp + sweet spot
        var script = new InputScript()
            .For   (15, new PlayerInput { MouseWorldPosition = PressMouse })
            .For   ( 1, new PlayerInput { LeftClick = true, MouseWorldPosition = PressMouse })
            .For   (holdFrames - 1, new PlayerInput { LeftClick = true, MouseWorldPosition = ReleaseMouse })
            .Forever   (new PlayerInput { MouseWorldPosition = ReleaseMouse });

        var names = Trace(script, frames: 15 + holdFrames + 30);
        int release = 15 + holdFrames;
        // The whole hold (a couple of frames of entry slack aside) sits in the
        // charge posture — never dropping to NullAction mid-hold.
        for (int f = 18; f < release; f++)
            Assert.True(names[f] == "RecoveryAction",
                $"frame {f}: overheld charge should hold the ready posture, got {names[f]}.");
        int stabFirst = First(names, "StabAction", release - 1);
        Assert.True(stabFirst >= 0 && stabFirst - release <= 2,
            $"Release after an overhold should still fire the stab promptly (release≈f{release}, stab@f{stabFirst}).");
    }

    // A grounded charge must stay planted. The charge's 0.3× gravity dip used to apply
    // on the ground too, where the standing spring (tuned against full gravity) lifted
    // the body until the probe lost the floor — Standing↔Falling flicker for the whole
    // ramp. The dip is air-only now.
    [Fact]
    public void GroundedCharge_StaysPlanted_NoStateFlicker()
    {
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        var sim = new Simulation(terrain, new Vector2(10 * Chunk.TileSize, 3 * Chunk.TileSize - PlayerCharacter.Radius));
        var p = sim.Player;
        for (int i = 0; i < 60; i++) sim.Step(default);
        float y0 = p.Body.Position.Y;
        var hold = new PlayerInput { LeftClick = true, MouseWorldPosition = p.Body.Position + new Vector2(80f, 0f) };

        float maxRise = 0f;
        for (int i = 0; i < 90; i++)
        {
            sim.Step(hold);
            if (i < 2) continue;   // the press frame resolves into the charge posture
            Assert.Equal(nameof(RecoveryAction), p.CurrentActionName);
            Assert.True(p.IsGrounded, $"f{i}: charge left the ground ({p.CurrentStateName})");
            maxRise = System.MathF.Max(maxRise, y0 - p.Body.Position.Y);
        }
        output.WriteLine($"max rise {maxRise:F2} px");
        Assert.True(maxRise < 1f, $"grounded charge rose {maxRise:F2} px");
    }

    // A double jump disrupts a charge, and the still-held button does not restart it —
    // a new charge needs a new press.
    [Fact]
    public void DoubleJump_DisruptsCharge_HeldButtonDoesNotRelatch()
    {
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        var sim = new Simulation(terrain, new Vector2(10 * Chunk.TileSize, 5 * Chunk.TileSize - PlayerCharacter.Radius));
        var p = sim.Player;
        for (int i = 0; i < 60; i++) sim.Step(default);
        var mouse = p.Body.Position + new Vector2(80f, 0f);

        sim.Step(new PlayerInput { Space = true });
        for (int i = 0; i < 6; i++) sim.Step(default);
        var hold = new PlayerInput { LeftClick = true, MouseWorldPosition = mouse };
        for (int i = 0; i < 8; i++) sim.Step(hold);
        Assert.Equal(nameof(RecoveryAction), p.CurrentActionName);   // charging in the air

        var holdAndJump = hold; holdAndJump.Space = true;
        sim.Step(holdAndJump);
        int f = 0;
        while (p.CurrentState is not DoubleJumpingState && f++ < 6) sim.Step(hold);
        Assert.IsType<DoubleJumpingState>(p.CurrentState);
        for (int i = 0; i < 20; i++)
        {
            sim.Step(hold);
            Assert.NotEqual(nameof(RecoveryAction), p.CurrentActionName);
        }
    }
}
