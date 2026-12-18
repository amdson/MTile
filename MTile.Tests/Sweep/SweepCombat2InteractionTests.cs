using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Combat round two, item 3: interactions not covered elsewhere
// (Plans/sweep/COMBAT2_FINDINGS.md). Real two-player Simulation via C2Rig, code-default
// tuning. P0 = A (left, faces right), P1 = B (right, faces left).
public class SweepCombat2InteractionTests(ITestOutputHelper output)
{
    // ── Secondary respawn point ─────────────────────────────────────────────────────────
    // Simulation.cs:770-772: "Otherwise a dead secondary comes back at its own start."
    // _secondSpawn is only written on the Stage path (Simulation.cs:557); a secondary added
    // through the public AddSecondaryPlayer(spawn) — every test harness, and Stage.cs:610,
    // ToyDummyStage, WallDummyStage, PlantShowStage, TutorialSurfaceStage, GroupDShowStage
    // when SecondSpawn is unset — keeps _secondSpawn = (0,0) and respawns near the origin.
    [Fact]
    public void SecondaryAddedByApi_RespawnsAtItsOwnStart()
    {
        var rig = C2Rig.Make(-60f, 60f);
        var start = rig.P1.Body.Position;
        C2Rig.SetVoidY(rig.Sim, SweepCombatSpecHarness.FloorTopY + 40f);
        Vector2? at = null;
        rig.Sim.OnPlayerRespawn += (i, pos) => { if (i == 1 && at == null) at = pos; };
        // Drop B through a hole under it.
        int gx = (int)MathF.Floor(start.X / Chunk.TileSize);
        for (int x = gx - 2; x <= gx + 2; x++) for (int y = 12; y <= 13; y++)
            rig.Sim.Chunks.EditorSetCell(x, y, TileState.Empty, TileType.Stone);
        for (int f = 0; f < 200 && at == null; f++) rig.Idle(1);
        Assert.True(at.HasValue, "B never fell out (harness)");
        output.WriteLine($"B started at {start}, respawned at {at}");
        Assert.True(MathF.Abs(at.Value.X - start.X) < 2f * Chunk.TileSize,
            $"B respawned at x={at.Value.X:F1}, not at its own start x={start.X:F1}");
    }

    // ── Perfect-parry window, frame by frame (CC-5) ─────────────────────────────────────
    // B clicks S1 at a fixed frame; A raises guard (Shift, cursor on B) starting at a swept
    // frame. Outcome per guard age at B's connect frame. Documented: "Only the first ~7
    // frames after raising it are a perfect parry" (PLAYER_AGENTS.md), "the 7f
    // perfect-window parry" (CLAUDE.md).
    [Fact]
    [Trait("SweepClass", "probe")]
    public void Probe_PerfectParryWindow_Table()
    {
        const int Click = 20;
        // Dry run: B's connect frame on an idle A.
        int connect = -1;
        {
            var rig = C2Rig.Make(-18f, 18f);
            for (int f = 0; f < 60 && connect < 0; f++)
            {
                rig.Step(C2Rig.Aim(rig.P1), new PlayerInput { LeftClick = f == Click, MouseWorldPosition = rig.P0.Body.Position });
                if (rig.P0.Combat.LastHitFrame == rig.P0.Frame && rig.P0.Combat.DamageTaken > 0f) connect = f;
            }
        }
        Assert.True(connect > 0, "B's S1 never connected (harness)");
        var rows = new List<string>();
        var parryAges = new List<int>();
        for (int g = connect - 16; g <= connect + 1; g++)
        {
            var rig = C2Rig.Make(-18f, 18f);
            string outcome = "hit"; int age = int.MinValue;
            for (int f = 0; f <= connect + 2; f++)
            {
                rig.Step(new PlayerInput { Shift = f >= g, MouseWorldPosition = rig.P1.Body.Position },
                         new PlayerInput { LeftClick = f == Click, MouseWorldPosition = rig.P0.Body.Position });
                var c = rig.P0.Combat;
                if (f == connect)
                {
                    // Guard starts on the Shift frame; read the age from that, because a
                    // block's hitstop pushes GuardStartFrame forward (CombatState.cs:694).
                    age = connect - g;
                    outcome = c.LastParryFrame == rig.P0.Frame ? "PARRY" : c.LastBlockFrame == rig.P0.Frame ? "block" : "hit";
                    if (outcome == "PARRY") parryAges.Add(age);
                    break;
                }
            }
            rows.Add($"Shift from connect{g - connect:+0;-0;0}: guard age at connect {age,3} -> {outcome}");
        }
        foreach (var r in rows) output.WriteLine(r);
        output.WriteLine($"parried at ages: {string.Join(",", parryAges.OrderBy(a => a))} ({parryAges.Count} frames)");
    }

    // ── Struggle maths ──────────────────────────────────────────────────────────────────
    // Character/Action/MAP.md:91: GrabStrengthMax 3 / GrabStrengthDamage 0.5 = 6 struggle
    // hits break a grab (the code comments saying "the 3rd" are stale). Count the connecting
    // GrabbedSlashes B needs, mashing, before A's hold lets go.
    [Fact]
    public void Struggle_BreaksTheGrabOnTheSixthConnect()
    {
        var rig = C2Rig.Make(-15f, 10f);
        int latched = -1, released = -1, connects = 0;
        var log = new List<string>();
        for (int f = 0; f < 200; f++)
        {
            var a = new PlayerInput { Shift = true, LeftClick = f >= 1, MouseWorldPosition = rig.P1.Body.Position };
            bool grabbed = rig.P1.Combat.GrabbedActive;
            var b = new PlayerInput { LeftClick = grabbed && f % 4 == 0, MouseWorldPosition = rig.P0.Body.Position };
            rig.Step(a, b);
            int hid = rig.P1.CurrentActionVars.HitId;
            if (rig.P1.CurrentActionName == nameof(GrabbedSlash) && hid != 0 && rig.P1.CombatSystem.PeekHits(hid) > 0) connects++;
            if (latched < 0 && !rig.P0.CurrentActionVars.GrabVictim.IsNone) latched = f;
            log.Add($"{f,3} A {rig.P0.CurrentActionName} t={rig.P0.CurrentActionVars.TimeInState * 60f:F1}f str={rig.P0.Combat.GrabStrength:F2} | B {rig.P1.CurrentActionName} t={rig.P1.CurrentActionVars.TimeInState * 60f:F1}f gr={rig.P1.Combat.GrabbedActive} connects={connects}");
            if (latched >= 0 && released < 0 && !rig.P1.Combat.GrabbedActive) { released = f; break; }
        }
        foreach (var l in log.Skip(Math.Max(0, latched - 1))) output.WriteLine(l);
        Assert.True(latched >= 0, "never latched (harness)");
        Assert.True(released >= 0, "the hold never let go");
        Assert.Equal(6, connects);
    }

    // ── Throw, then regrab ──────────────────────────────────────────────────────────────
    // MAP.md:91: "GrabAction never latches a Helpless victim (Launched/Stunned/thrown
    // hitstun)". A grabs B, throws (releases), and immediately grabs again while B is in
    // its thrown hitstun.
    [Fact]
    public void Regrab_DuringThrownHitstun_DoesNotLatch()
    {
        var rig = C2Rig.Make(-15f, 10f);
        int latched = -1, thrownAt = -1, relatch = -1;
        var log = new List<string>();
        for (int f = 0; f < 120; f++)
        {
            bool hold = latched < 0 || f < latched + 12 || (thrownAt >= 0 && f > thrownAt);
            var a = new PlayerInput { Shift = hold, LeftClick = hold, MouseWorldPosition = rig.P1.Body.Position };
            rig.Step(a, C2Rig.Aim(rig.P0));
            if (latched < 0 && !rig.P0.CurrentActionVars.GrabVictim.IsNone) latched = f;
            if (thrownAt < 0 && rig.P1.Combat.Thrown) thrownAt = f;
            bool helpless = rig.P1.Combat.Helpless;
            if (thrownAt >= 0 && f > thrownAt && relatch < 0 && rig.P1.Combat.GrabbedActive && helpless) relatch = f;
            log.Add($"{f,3} A {C2Rig.Flags(rig.P0)} | B {C2Rig.Flags(rig.P1)} thrown={rig.P1.Combat.Thrown} helpless={helpless}");
        }
        foreach (var l in log.Skip(Math.Max(0, latched - 1)).Take(70)) output.WriteLine(l);
        Assert.True(thrownAt >= 0, "B was never thrown (harness)");
        Assert.True(relatch < 0, $"B was latched again at f{relatch} while still helpless from the throw");
    }

    // ── Guard from behind ───────────────────────────────────────────────────────────────
    // CombatState.ResolveGuard: a hit from outside the aimed cone is not filtered and
    // breaks the stance. A guards toward +x; B, behind A at -x, slashes.
    [Fact]
    public void GuardAimedAway_TakesTheFullHit_AndBreaks()
    {
        var rig = C2Rig.Make(18f, -18f);    // A at +18 (right), B at -18 (left)
        // A's guard aims right, away from B.
        float hp0 = rig.P0.Health; int connect = -1;
        for (int f = 0; f < 60 && connect < 0; f++)
        {
            // A turns its back on B (a right tap), then raises guard facing right; the
            // guard's facing locks to that entry direction (GuardAction header).
            rig.Step(new PlayerInput { Right = f < 2, Shift = f >= 4, MouseWorldPosition = rig.P0.Body.Position + new Vector2(60f, 0f) },
                     new PlayerInput { LeftClick = f == 14, MouseWorldPosition = rig.P0.Body.Position });
            output.WriteLine($"{f,3} A {C2Rig.Flags(rig.P0)} | B {C2Rig.Flags(rig.P1)}");
            if (rig.P0.Health < hp0) connect = f;
        }
        output.WriteLine($"connect f{connect}: A {C2Rig.Flags(rig.P0)}");
        Assert.True(connect >= 0, "B's slash never landed through A's turned guard");
        Assert.Equal(1, rig.P0.Facing);
        float dealt = hp0 - rig.P0.Health;
        Assert.True(dealt >= FrameData_S1BodyDamage() - 1e-4f, $"A took {dealt:F3}, less than an unguarded S1");
        Assert.False(rig.P0.Combat.GuardActive, "the guard survived a hit from behind");
    }

    // S1's body damage, read from a live hit on an idle player rather than pinned.
    private static float FrameData_S1BodyDamage()
    {
        var rig = C2Rig.Make(-18f, 18f);
        float hp = rig.P0.Health;
        for (int f = 0; f < 40; f++)
            rig.Step(C2Rig.Aim(rig.P1), new PlayerInput { LeftClick = f == 2, MouseWorldPosition = rig.P0.Body.Position });
        return hp - rig.P0.Health;
    }
}
