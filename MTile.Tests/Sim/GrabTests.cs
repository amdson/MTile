using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// COMBAT_FEEL_PLAN Phase 6 — grab + struggle + throw (the RPS triangle's new corner).
//
// Grab is Shift+LMB: a strong short-range hold field that flags the victim
// GrabbedActive (gating their normal attacks/jump). It ignores guard (fields bypass
// the parry path). A grabbed victim's one option is the exempt struggle slash, which
// erodes the grabber's GrabStrength (without stunning them) until the grab drops
// (grab-break). Releasing LMB flings the victim.
public class GrabTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;
    private const float Gravity = 600f;

    private static ChunkMap FlatGround() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    // Resting Y: body center sits Radius above the floor top (ground starts at tile row
    // 2 in FlatGround), matching how the body settles once gravity pulls it onto the floor.
    private static readonly float RestY = 2f * Chunk.TileSize - PlayerCharacter.Radius;
    private static readonly Vector2 AttackerStart = new(70f, RestY);
    private static readonly Vector2 VictimStart   = new(95f, RestY);   // ~25px right, inside grab range
    private static readonly Vector2 MouseRight    = new(220f, RestY);

    // Attacker settles, then holds Shift+LMB (aim right) — press-edge at frame 10 fires
    // the grab, which then holds while LMB stays down.
    private static InputScript GrabHold() => new InputScript()
        .For(10, new PlayerInput { MouseWorldPosition = MouseRight })
        .Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = MouseRight });

    private static SimConfigMulti Build(InputScript attacker, InputScript victim, int frames = 70,
                                        Vector2? victimStart = null) => new SimConfigMulti
    {
        Terrain = FlatGround(),
        Frames  = frames,
        Dt      = Dt,
        Gravity = new Vector2(0f, Gravity),
        Players = new[]
        {
            new SimPlayer { StartPosition = AttackerStart, Script = attacker },
            new SimPlayer { StartPosition = victimStart ?? VictimStart, Script = victim, Faction = Faction.Neutral },
        },
    };

    // Shift stays down through a parry, then LMB goes down for `lmbFrames`. A tap is the
    // counter and a hold is a grab; neither may leave the player sitting in guard.
    [Theory]
    [InlineData(1, 4, false)]
    [InlineData(1, 60, true)]
    [InlineData(20, 4, false)]
    [InlineData(20, 60, true)]
    public void AfterAParry_TapCounters_HoldGrabs(int framesAfterParry, int lmbFrames, bool grabs)
    {
        const int GuardFrame = 24;
        var mouseLeft = new Vector2(0f, RestY);
        var slasher = new InputScript()
            .For(20, new PlayerInput { MouseWorldPosition = mouseLeft, Left = true })
            .For(3,  new PlayerInput { MouseWorldPosition = mouseLeft, LeftClick = true })
            .Forever(new PlayerInput { MouseWorldPosition = mouseLeft });

        (HashSet<string> actions, int parry) Run(int pressAt)
        {
            var actions = new HashSet<string>();
            int parry = -1;
            var guard = new PlayerInput { MouseWorldPosition = MouseRight, Shift = true };
            var press = guard; press.LeftClick = true;
            var script = new InputScript().For(GuardFrame, new PlayerInput { MouseWorldPosition = MouseRight });
            script = pressAt < 0 ? script.Forever(guard)
                   : script.For(pressAt - GuardFrame, guard).For(lmbFrames, press).Forever(guard);
            var cfg = Build(script, slasher, frames: 110, victimStart: new Vector2(130f, RestY));
            SimRunner.RunMulti(cfg, onFrame: (f, ps) =>
            {
                if (parry < 0 && ps[0].Abilities.Combat.LastParryFrame > 0) parry = f;
                actions.Add(ps[0].CurrentActionName);
            });
            return (actions, parry);
        }

        int parried = Run(-1).parry;
        Assert.True(parried > 0, "setup: the slash should have been parried");
        var seen = Run(parried + framesAfterParry).actions;
        output.WriteLine($"parry @{parried}: {string.Join(" ", seen)}");
        Assert.Equal(grabs,  seen.Contains(nameof(GrabAction)));
        Assert.Equal(!grabs, seen.Contains(nameof(GuardRetaliateAction)));
    }

    // A held grab flags the victim GrabbedActive.
    [Fact]
    public void Grab_HoldsVictim_SetsGrabbedActive()
    {
        bool sawGrabbed = false;
        SimRunner.RunMulti(Build(GrabHold(), InputScript.Always(default)),
            onFrame: (f, ps) => { if (ps[1].Combat.GrabbedActive) sawGrabbed = true; });
        Assert.True(sawGrabbed, "Victim should be flagged GrabbedActive while held.");
    }

    // A held victim runs GrabbedState — not Standing, whose fold solve would cushion the
    // carry — and leaves it once the hold ends (here: the struggle-free hold cap).
    [Fact]
    public void Grab_PutsVictimInGrabbedState()
    {
        bool sawGrabbedState = false, grabbedFlagWithoutState = false;
        SimRunner.RunMulti(Build(GrabHold(), InputScript.Always(default)),
            onFrame: (f, ps) =>
            {
                bool inState = ps[1].CurrentStateName == nameof(GrabbedState);
                if (inState) sawGrabbedState = true;
                // One frame of lag is the flag landing after the victim's own update.
                if (!inState && ps[1].Combat.GrabbedActive && sawGrabbedState) grabbedFlagWithoutState = true;
            });
        Assert.True(sawGrabbedState, "A held victim should be in GrabbedState.");
        Assert.False(grabbedFlagWithoutState, "Once in GrabbedState the victim stays there while flagged grabbed.");
    }

    // The hold is NOT clamped clear of terrain (unlike a held clod): aim into the floor
    // and the tracker drives the victim into it, so the floor contact takes a real
    // impact — the slam. Clamped, the target sat at standing height and the victim was
    // only ever set down (contact impulse ≈ 0).
    [Fact]
    public void Hold_AimedIntoFloor_DrivesVictimIntoIt()
    {
        var mouseDown = new Vector2(VictimStart.X, RestY + 200f);
        var attacker = new InputScript()
            .For(10, new PlayerInput { MouseWorldPosition = MouseRight })
            .For(10, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = MouseRight })
            .Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = mouseDown });

        float maxImpulse = 0f;
        SimRunner.RunMulti(Build(attacker, InputScript.Always(default)),
            onFrame: (f, ps) =>
            {
                if (f >= 20 && ps[1].Combat.GrabbedActive)
                    maxImpulse = MathF.Max(maxImpulse, ps[1].Body.LastImpulseMagnitude);
            });

        output.WriteLine($"victim max floor impulse while held aimed down = {maxImpulse:F1}");
        Assert.True(maxImpulse > 100f, $"A hold aimed into the floor should slam the victim into it (impulse {maxImpulse:F1}).");
    }

    // The grab leads with a windup: for StartupSeconds (20f = 0.333s) the grab is the live
    // action state but publishes no field, so nobody is flagged, pulled or latched. Measured
    // as the gap between the grab becoming the action and the victim first reading grabbed.
    // 0.333s is 20 updates at this Dt (1/60), and TimeInState advances before the windup
    // check, so the 20th update is the one that publishes: 19 whole frames hold nobody, and the field
    // lands on the frame where elapsed time reaches the startup.
    [Fact]
    public void Grab_HoldsNobody_DuringStartup()
    {
        int grabStartFrame = -1, firstGrabbedFrame = -1;
        SimRunner.RunMulti(Build(GrabHold(), InputScript.Always(default)),
            onFrame: (f, ps) =>
            {
                if (grabStartFrame < 0 && ps[0].CurrentActionName == "GrabAction") grabStartFrame = f;
                if (firstGrabbedFrame < 0 && ps[1].Combat.GrabbedActive) firstGrabbedFrame = f;
            });

        output.WriteLine($"grab active at frame {grabStartFrame}, victim grabbed at frame {firstGrabbedFrame}");
        Assert.True(grabStartFrame >= 0, "Grab should have become the action state.");
        Assert.True(firstGrabbedFrame >= 0, "Grab should still take hold once the startup elapses.");
        Assert.True(firstGrabbedFrame - grabStartFrame >= SimFrames.FromSeconds(FrameData.GrabAction.Startup, Dt) - 1,
            $"Grab must hold nobody through its {FrameData.GrabAction.Startup:F3}s startup; held after " +
            $"{firstGrabbedFrame - grabStartFrame} frames ({(firstGrabbedFrame - grabStartFrame) * Dt:F3}s).");
    }

    // A hold driven into the floor is a slam (2026-11-05): the crush stuns the held victim
    // (it used to, through the old "every crush stuns" rule; the split keeps it for a body
    // that is held, launched or in combat hitstun and drops it for a plain landing).
    [Fact]
    public void Hold_AimedIntoFloor_StunsTheVictim()
    {
        var mouseDown = new Vector2(VictimStart.X, VictimStart.Y + 120f);
        var attacker = new InputScript()
            .For(10, new PlayerInput { MouseWorldPosition = MouseRight })
            .For(20, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = MouseRight })
            .Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = mouseDown });
        bool sawStun = false, sawGrabbed = false;
        SimRunner.RunMulti(Build(attacker, InputScript.Always(default)),
            onFrame: (f, ps) => { if (ps[1].Combat.GrabbedActive) sawGrabbed = true; if (ps[1].Combat.StunActive) sawStun = true; });
        Assert.True(sawGrabbed, "the victim should be held first");
        Assert.True(sawStun, "a hold slammed into the floor should stun the held victim");
    }

    // Anti-regrab (todo G, 2026-11-05): a grab never latches a victim who is launched,
    // stunned or still in a THROW's hitstun - the victim's hurtbox publishes
    // CombatState.Helpless and PickVictim skips it - so a throw cannot be chained into a
    // regrab. Here the victim is re-registered as thrown every frame; the same grab that
    // latches an idle victim (Grab_HoldsVictim_SetsGrabbedActive) must hold nobody.
    [Fact]
    public void Grab_NeverLatchesAThrownVictim()
    {
        bool sawGrabbed = false, sawGrab = false;
        SimRunner.RunMulti(Build(GrabHold(), InputScript.Always(default)),
            onFrame: (f, ps) =>
            {
                ps[1].Combat.RegisterThrown(ps[1].Frame + 1, Dt);
                if (ps[0].CurrentActionName == "GrabAction") sawGrab = true;
                if (ps[1].Combat.GrabbedActive) sawGrabbed = true;
            });
        Assert.True(sawGrab, "The grab itself should still fire (it whiffs).");
        Assert.False(sawGrabbed, "A thrown victim must never be latched by a grab.");
    }

    // ...but ordinary slash hitstun is grabbable: the slash-into-grab mixup stays.
    [Fact]
    public void Grab_LatchesAVictimInSlashHitstun()
    {
        bool sawGrabbed = false;
        SimRunner.RunMulti(Build(GrabHold(), InputScript.Always(default)),
            onFrame: (f, ps) =>
            {
                ps[1].Combat.OnHitRegistered(ps[1].Frame + 1, 100f, Dt, hitstunSecondsOverride: 0.3f, hitstop: false);
                if (ps[1].Combat.GrabbedActive) sawGrabbed = true;
            });
        Assert.True(sawGrabbed, "A victim in slash hitstun should still be grabbable.");
    }

    // A slam BOUNCES the victim back up (2026-11-05): hold and swipe the cursor down fast -
    // the hold drives the victim into the floor; the impact bounces at ThrowLaunchBounce
    // (PhysicsBody.HeldBounce), the slam releases the hold (GrabAction.SlamReleaseImpulse)
    // and the hand-off keeps the bounce, so the victim comes back up for the follow-up.
    [Fact]
    public void Throw_IntoFloor_BouncesTheVictimUp()
    {
        var script = new InputScript()
            .For(10, new PlayerInput { MouseWorldPosition = MouseRight })
            .For(20, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = MouseRight });
        var cur = MouseRight;
        for (int i = 0; i < 6; i++) { cur += new Vector2(0f, 60f); script = script.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = cur }); }
        script = script.Forever(new PlayerInput { MouseWorldPosition = cur });

        float maxDown = 0f, maxUpAfterImpact = 0f; bool impacted = false;
        SimRunner.RunMulti(Build(script, InputScript.Always(default)),
            onFrame: (f, ps) =>
            {
                var v = ps[1].Body.Velocity;
                if (!impacted) { maxDown = MathF.Max(maxDown, v.Y); if (ps[1].Body.LastCrushImpulse > 150f) impacted = true; }
                else maxUpAfterImpact = MathF.Max(maxUpAfterImpact, -v.Y);
            });
        output.WriteLine($"thrown down at {maxDown:F0} px/s, came back up at {maxUpAfterImpact:F0} px/s");
        Assert.True(impacted, "the throw should slam the victim into the floor");
        Assert.True(maxUpAfterImpact > 120f, $"the slam should bounce the victim up (only {maxUpAfterImpact:F0} px/s)");
    }

    // A grab latching on a live attack evicts it (2026-11-05): the victim's slash is mid-
    // swing when the hold lands; it must end within a frame of GrabbedActive rather than
    // run out (a stab would lunge out of the latch box, so the swing here is a slash,
    // aimed away from the grabber so it can't connect with them).
    [Fact]
    public void Grab_EvictsTheVictimsLiveAttack()
    {
        // Attacker grabs late (press f24 -> latch ~f29). Victim clicks at f26: S1 ~f27..f39.
        var attacker = new InputScript()
            .For(24, new PlayerInput { MouseWorldPosition = MouseRight })
            .Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = MouseRight });
        var away = VictimStart + new Vector2(100f, 0f);
        var victim = new InputScript()
            .For(26, new PlayerInput { MouseWorldPosition = away })
            .For(1, new PlayerInput { LeftClick = true, MouseWorldPosition = away })
            .Forever(new PlayerInput { MouseWorldPosition = away });
        int slashFirst = -1, grabbedFirst = -1, slashLastWhileGrabbed = -1;
        SimRunner.RunMulti(Build(attacker, victim),
            onFrame: (f, ps) =>
            {
                string a = ps[1].CurrentActionName;
                if (slashFirst < 0 && a == "GroundSlash1") slashFirst = f;
                if (grabbedFirst < 0 && ps[1].Combat.GrabbedActive) grabbedFirst = f;
                if (grabbedFirst >= 0 && a == "GroundSlash1") slashLastWhileGrabbed = f;
            });
        output.WriteLine($"slash@{slashFirst} grabbed@{grabbedFirst} last slash frame while grabbed@{slashLastWhileGrabbed}");
        Assert.True(slashFirst >= 0, "the victim's slash should fire");
        Assert.True(grabbedFirst > slashFirst && grabbedFirst < slashFirst + 12, "the grab should land while the slash is live");
        Assert.True(slashLastWhileGrabbed <= grabbedFirst + 1,
            $"the hold should evict the slash at once (still live at f{slashLastWhileGrabbed}, grabbed at f{grabbedFirst})");
    }

    // Grab ignores guard: a guarding victim (Shift held) is still grabbed.
    [Fact]
    public void Grab_IgnoresGuard()
    {
        var guard = InputScript.Always(new PlayerInput { Shift = true });
        bool sawGrabbed = false;
        SimRunner.RunMulti(Build(GrabHold(), guard),
            onFrame: (f, ps) => { if (ps[1].Combat.GrabbedActive) sawGrabbed = true; });
        Assert.True(sawGrabbed, "Guard must not prevent a grab (fields bypass the parry path).");
    }

    // While grabbed, a normal slash is gated off (BlocksAttack), but the exempt struggle
    // slash fires and erodes the grabber's GrabStrength — WITHOUT stunning them — until
    // the hold drops and the victim is freed. (Victim holds Left to face the grabber so
    // the struggle arc reaches it.)
    [Fact]
    public void StruggleSlash_ErodesGrabStrength_AndBreaksGrab_WithoutStunningGrabber()
    {
        // Victim: idle until grabbed, then repeatedly tap LMB while facing left
        // (Left held + cursor to the left) so the struggle arc sweeps over the grabber.
        // The idle must outlast the grab's startup (press-edge frame 10 + 6f = frame 16):
        // click during the windup and the victim isn't grabbed yet, so it throws a NORMAL
        // slash that stuns the grabber out of the grab — that's the startup's counterplay,
        // covered by Grab_HoldsNobody_DuringStartup, not the mechanic under test here.
        var mouseLeft = new Vector2(0f, RestY);
        var click   = new PlayerInput { Left = true, LeftClick = true, MouseWorldPosition = mouseLeft };
        var noClick = new PlayerInput { Left = true, MouseWorldPosition = mouseLeft };
        // GrabbedSlash deals 0.5 grab-strength damage per connect (3.0 / 0.5 = 6 struggles to break)
        // with ~10f active + 9f recovery (~19f cycle) at 60 Hz; mash every 3f from frame 20 so all
        // 6 struggles connect before GrabAction's 120f auto-throw cap (frame 136).
        var victim = new InputScript().For(20, default(PlayerInput));
        for (int i = 0; i < 45; i++) victim.For(1, click).For(2, noClick);
        victim.Forever(noClick);

        bool sawStruggle = false;
        bool grabberHitstun = false;
        float minGrabStrength = float.MaxValue;
        bool sawGrabbed = false;
        bool victimFreedAfterGrabbed = false;
        SimRunner.RunMulti(Build(GrabHold(), victim, frames: 180),
            onFrame: (f, ps) =>
            {
                if (ps[1].CurrentActionName == "GrabbedSlash") sawStruggle = true;
                // Only while held: once freed, the script's remaining clicks are NORMAL
                // slashes, which may stun the grabber — that is the escape working.
                if (ps[0].Combat.HitstunActive && !victimFreedAfterGrabbed) grabberHitstun = true;
                if (ps[1].Combat.GrabbedActive) sawGrabbed = true;
                // Track strength from the moment the grab latches (including the frame it
                // drops to 0 and GrabAction exits to RecoveryAction).
                if (ps[0].CurrentActionName == "GrabAction" || sawGrabbed)
                    minGrabStrength = MathF.Min(minGrabStrength, ps[0].Combat.GrabStrength);
                // Grab dropped after the victim had been grabbed → struggle freed them.
                if (sawGrabbed && !ps[1].Combat.GrabbedActive) victimFreedAfterGrabbed = true;
            });

        output.WriteLine($"struggle fired={sawStruggle}, grabber hitstun={grabberHitstun}, " +
                         $"min grab strength={minGrabStrength:F1}, freed={victimFreedAfterGrabbed}");
        Assert.True(sawStruggle, "Grabbed victim should be able to fire the exempt struggle slash.");
        Assert.False(grabberHitstun, "Struggle slash must NOT stun the grabber (it only erodes grab strength).");
        Assert.True(minGrabStrength <= 0f, "Repeated struggles should erode grab strength to 0.");
        Assert.True(victimFreedAfterGrabbed, "Grab should break (victim freed) once grab strength is depleted.");
    }

    // Hold Shift+LMB through frame 24 — the last SwipeFrames of it dragging the cursor
    // right — then release mid-swipe. The throw is the cursor's swipe velocity (a still
    // mouse hands off ≈0), so the swipe IS the throw.
    private const int   SwipeFrames  = 5;
    private const float SwipeStepPx  = 25f;   // per frame at Dt 1/30 ⇒ 750 px/s
    private static InputScript GrabSwipeRightThrow()
    {
        var s = new InputScript()
            .For(10, new PlayerInput { MouseWorldPosition = MouseRight })
            .For(15 - SwipeFrames, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = MouseRight });
        var mouse = MouseRight;
        for (int i = 0; i < SwipeFrames; i++)
        {
            mouse.X += SwipeStepPx;
            s.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = mouse });
        }
        return s.Forever(new PlayerInput { MouseWorldPosition = mouse });
    }

    // Releasing the grab mid-swipe flings the victim along it (the throw).
    [Fact]
    public void Throw_FlingsVictim()
    {
        var attacker = GrabSwipeRightThrow();

        float maxVx = 0f;
        bool sawStun = false;
        SimRunner.RunMulti(Build(attacker, InputScript.Always(default)),
            onFrame: (f, ps) =>
            {
                if (f >= 25) maxVx = MathF.Max(maxVx, ps[1].Body.Velocity.X);
                if (f >= 25 && ps[1].Combat.StunActive) sawStun = true;
            });

        output.WriteLine($"victim max Vx after release = {maxVx:F1}, stunned={sawStun}");
        Assert.True(maxVx > 200f, $"Throw should fling the victim rightward (max Vx {maxVx:F1}).");
        Assert.True(sawStun, "Thrown victim should be stunned on exit (so they tumble/bounce, not act freely).");
    }

    // ---- One grab holds ONE body -------------------------------------------------
    //
    // The hold is a ForceField, and a field is an area effect by default: before the
    // single-target lock, every hurtbox the region covered got flagged GrabbedActive,
    // pulled to the focus, and flung by the throw — one press grabbing a whole crowd.
    // GrabAction now latches one victim (ActionVars.GrabVictim → ForceField.Only).
    // Both stand inside the latch box: near at 95 (~25px right of the grabber, closest
    // to the latch focus at 88) and far at 102 (its hurtbox, from ~96, still overlaps
    // the box, which reaches ~101 — see GrabAction.LatchHalfX).
    private static readonly Vector2 NearVictimStart = new(95f, RestY);
    private static readonly Vector2 FarVictimStart  = new(102f, RestY);

    private static SimConfigMulti BuildTwoVictims(InputScript attacker) => new SimConfigMulti
    {
        Terrain = FlatGround(),
        Frames  = 70,
        Dt      = Dt,
        Gravity = new Vector2(0f, Gravity),
        Players = new[]
        {
            new SimPlayer { StartPosition = AttackerStart,    Script = attacker,                    },
            new SimPlayer { StartPosition = NearVictimStart,  Script = InputScript.Always(default), Faction = Faction.Neutral },
            new SimPlayer { StartPosition = FarVictimStart,   Script = InputScript.Always(default), Faction = Faction.Neutral },
        },
    };

    [Fact]
    public void Grab_HoldsOnlyOneVictim()
    {
        bool nearGrabbed = false, farGrabbed = false;
        SimRunner.RunMulti(BuildTwoVictims(GrabHold()),
            onFrame: (f, ps) =>
            {
                if (ps[1].Combat.GrabbedActive) nearGrabbed = true;
                if (ps[2].Combat.GrabbedActive) farGrabbed  = true;
            });

        output.WriteLine($"near grabbed={nearGrabbed}, far grabbed={farGrabbed}");
        Assert.True(nearGrabbed, "The victim nearest the hold focus should be grabbed.");
        Assert.False(farGrabbed, "A grab must hold exactly one body — the second victim in range must stay free.");
    }

    // The lock carries through the throw: only the body actually held gets flung and
    // stunned. (Same release timing as Throw_FlingsVictim.)
    [Fact]
    public void Throw_FlingsOnlyTheHeldVictim()
    {
        var attacker = GrabSwipeRightThrow();

        float nearVx = 0f, farVx = 0f;
        bool farStunned = false;
        SimRunner.RunMulti(BuildTwoVictims(attacker),
            onFrame: (f, ps) =>
            {
                if (f < 25) return;
                nearVx = MathF.Max(nearVx, ps[1].Body.Velocity.X);
                farVx  = MathF.Max(farVx,  ps[2].Body.Velocity.X);
                if (ps[2].Combat.StunActive) farStunned = true;
            });

        output.WriteLine($"near Vx={nearVx:F1}, far Vx={farVx:F1}, far stunned={farStunned}");
        Assert.True(nearVx > 200f, $"The held victim should be flung (max Vx {nearVx:F1}).");
        Assert.True(farVx < 50f, $"The unheld bystander must not be flung (max Vx {farVx:F1}).");
        Assert.False(farStunned, "The unheld bystander must not be stunned by someone else's throw.");
    }

    // ---- Throw into a wall -----------------------------------------------------------
    //
    // The released point flies through tiles, so a chase still running when the victim
    // hits a wall used to cancel the rebound the next frame and pin them there until
    // the chase timed out — released at rest. The throw now lets go on impact and the
    // physics bounce stands. 60 fps, a 900 px/s swipe into stone (no tiles break at the
    // ~760 px/s it lands with, so the impact is a bounce).
    [Fact]
    public void Throw_IntoWall_Bounces_NotPinned()
    {
        const float dt = 1f / 60f;
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOOOOOOXXXXXX
            OOOOOOOOOOOOOOOOOOOOOOOOXXXXXX
            OOOOOOOOOOOOOOOOOOOOOOOOXXXXXX
            OOOOOOOOOOOOOOOOOOOOOOOOXXXXXX
            OOOOOOOOOOOOOOOOOOOOOOOOXXXXXX
            XXXXXXXXXXXXXXXXXXXXXXXXXXXXXX");
        float restY = 5f * Chunk.TileSize - PlayerCharacter.Radius;
        var mouse = new Vector2(220f, restY - 10f);
        var attacker = new InputScript()
            .For(20, new PlayerInput { MouseWorldPosition = mouse })
            .For(30, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = mouse });
        for (int i = 0; i < 8; i++)
        {
            mouse.X += 15f;
            attacker.For(1, new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = mouse });
        }
        attacker.Forever(new PlayerInput { MouseWorldPosition = mouse });

        var cfg = new SimConfigMulti
        {
            Terrain = terrain, Frames = 100, Dt = dt, Gravity = new Vector2(0f, Gravity),
            Players = new[]
            {
                new SimPlayer { StartPosition = new Vector2(150f, restY), Script = attacker },
                new SimPlayer { StartPosition = new Vector2(175f, restY), Script = InputScript.Always(default), Faction = Faction.Neutral },
            },
        };

        int impactFrame = -1, reboundFrames = 0;
        float impactSpeed = 0f;
        SimRunner.RunMulti(cfg, onFrame: (f, ps) =>
        {
            var b = ps[1].Body;
            if (impactFrame < 0 && b.LastImpulseMagnitude > 300f) { impactFrame = f; impactSpeed = b.LastImpulseMagnitude; }
            if (impactFrame >= 0 && f > impactFrame && f <= impactFrame + 6 && b.Velocity.X < -50f) reboundFrames++;
        });

        output.WriteLine($"impact at frame {impactFrame} ({impactSpeed:F0} px/s), rebounding frames after = {reboundFrames}");
        Assert.True(impactFrame >= 0, "The thrown victim should hit the wall hard.");
        Assert.True(reboundFrames >= 4, $"The victim should keep moving away from the wall after the hit, not be pinned ({reboundFrames}/6 frames).");
    }

    // A whiffed grab runs Startup + LatchWindow (~12f) and exits into recovery even if
    // Shift+LMB stays held — the grab hitbox can no longer be held out indefinitely.
    [Fact]
    public void WhiffedGrab_CannotBeHeldPastLatchWindow()
    {
        var cfg = new SimConfigMulti
        {
            Terrain = FlatGround(),
            Frames  = 60,
            Dt      = Dt,
            Gravity = new Vector2(0f, Gravity),
            Players = new[]
            {
                new SimPlayer { StartPosition = AttackerStart, Script = GrabHold() },
            },
        };

        int grabFrames = 0;
        float startX = 0f, endX = 0f;
        SimRunner.RunMulti(cfg, onFrame: (f, ps) =>
        {
            if (f == 9) startX = ps[0].Body.Position.X;
            if (ps[0].CurrentActionName == nameof(GrabAction)) grabFrames++;
            if (f == 30) endX = ps[0].Body.Position.X;
        });

        int expectedMax = SimFrames.FromSeconds(FrameData.GrabAction.Startup + FrameData.GrabAction.LatchWindow, Dt) + 2;
        output.WriteLine($"whiff grab frames={grabFrames} (max {expectedMax}), lunge dx={endX - startX:F1} px");
        Assert.InRange(grabFrames, 8, expectedMax);
        Assert.True(endX - startX >= 14f && endX - startX <= 30f,
            $"Grab lunge should step forward cleanly (dx={endX - startX:F1} px).");
    }

    // Grounded step-forward lunge catches a target standing ~52 px away (right around
    // Slash 1's tip reach, well outside the ~37 px static latch box).
    [Fact]
    public void Grab_StepsForwardToCatchJustOutsideStaticReach()
    {
        var cfg = new SimConfigMulti
        {
            Terrain = FlatGround(),
            Frames  = 50,
            Dt      = Dt,
            Gravity = new Vector2(0f, Gravity),
            Players = new[]
            {
                new SimPlayer { StartPosition = AttackerStart, Script = GrabHold() },
                new SimPlayer { StartPosition = new Vector2(AttackerStart.X + 52f, RestY),
                                Script = InputScript.Always(default), Faction = Faction.Neutral },
            },
        };

        bool sawGrabbed = false;
        SimRunner.RunMulti(cfg, onFrame: (f, ps) =>
        {
            if (ps[1].Combat.GrabbedActive) sawGrabbed = true;
        });

        Assert.True(sawGrabbed, "Grounded grab's step-forward lunge should catch a target 52 px ahead.");
    }
}
