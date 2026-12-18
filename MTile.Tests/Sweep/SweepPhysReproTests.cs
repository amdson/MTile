using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using MTile.Tests.Sim;
using static MTile.Tests.Sweep.SweepPhysRig;

namespace MTile.Tests.Sweep;

// Minimised repros for Plans/sweep/PHYSICS_FINDINGS.md. Each asserts the CORRECT behaviour
// and fails today. Bare-physics repros run LaunchSystem.StepSwept (what every sim loop
// calls) on a player-shaped body with no movement layer; whole-sim repros build a real
// Simulation (code-default tuning; the finding was re-checked with shipped configs where
// noted in the findings file).
public class SweepPhysReproTests
{
    private readonly ITestOutputHelper _o;
    public SweepPhysReproTests(ITestOutputHelper o) => _o = o;

    // ── PH-1 ───────────────────────────────────────────────────────────────────────────
    // Root: TileQuery's tile range is floor(left/T) .. floor(right/T), so a rect whose
    // RIGHT edge lies exactly on a tile's left edge includes that tile, while a rect whose
    // LEFT edge lies exactly on a tile's right edge excludes it. Mirror images disagree.
    [Fact]
    public void SweepPhysRepro_PH1_TileQueryEdgeInclusionIsOneSided()
    {
        var c = Empty();
        SetSolid(c, -3, 7);   // x ∈ [-33, -22]
        SetSolid(c, 2, 7);    // x ∈ [22, 33]  (mirror of the above about x = 0)
        var left  = WorldQuery.SolidShapesInRect(c, new BoundingBox(-22f, 83f, -11f, 85f)).Select(s => (s.Gtx, s.Gty)).ToList();
        var right = WorldQuery.SolidShapesInRect(c, new BoundingBox( 11f, 83f,  22f, 85f)).Select(s => (s.Gtx, s.Gty)).ToList();
        // Use row 7 (y ∈ [77, 88]) — the strip y range is inside it.
        _o.WriteLine($"rect [-22,-11]: {string.Join(",", left)}   mirrored rect [11,22]: {string.Join(",", right)}");
        Assert.True(left.Count == right.Count,
            $"edge-touching tile included on one side only: rect [-22,-11] → [{string.Join(",", left)}], mirrored rect [11,22] → [{string.Join(",", right)}]");
    }

    // Consequence: a body falling into a 1-tile shaft past a lower lip. In one orientation
    // the lip's corner contact is pruned and the body falls to the bottom; in the mirror it
    // survives TryFindContactSurface (whose broad-phase strip is the integer-rounded
    // GetBounds, landing exactly on tile edges) and the body hangs in mid-shaft for good,
    // held by a contact whose surface it no longer touches.
    [Fact]
    public void SweepPhysRepro_PH1_ShaftFallHangsInMirrorOnly()
    {
        const float x0 = -21.75f, vx = 10f;
        var cA = ShaftForRepro(false); var cB = ShaftForRepro(true);
        var A = PlayerBody(new Vector2(x0, 40f), new Vector2(vx, 0));
        var B = PlayerBody(new Vector2(-x0, 40f), new Vector2(-vx, 0));
        var sb = new StringBuilder();
        for (int f = 0; f < 300; f++)
        {
            Step(A, cA); Step(B, cB);
            if (f >= 18 && f <= 26)
                sb.AppendLine($"  f{f} A {Fmt(A.Position)} v{Fmt(A.Velocity)} contacts {A.Constraints.Count} | B mirrored ({-B.Position.X:F3},{B.Position.Y:F3}) v({-B.Velocity.X:F3},{B.Velocity.Y:F3}) contacts {B.Constraints.Count}");
        }
        float bottom = 30 * T - 20;
        string msg = $"A (lip on the left) ends {Fmt(A.Position)}; B (mirror, lip on the right) ends {Fmt(B.Position)}; shaft bottom ≈ y {30 * T}\n" +
                     $"terrain (A):\n{AsciiShaft(false)}trace:\n{sb}B at end:\n{Dump(cB, B, 3)}";
        _o.WriteLine(msg);
        Assert.True(A.Position.Y > bottom && B.Position.Y > bottom, "a body hung in mid-shaft: " + msg);
        Assert.True(MathF.Abs(A.Position.X + B.Position.X) < 0.05f && MathF.Abs(A.Position.Y - B.Position.Y) < 0.05f, "mirror asymmetric: " + msg);
    }

    private static ChunkMap ShaftForRepro(bool mirror) => SweepPhysShaftProbe.Shaft(mirror);

    private static string AsciiShaft(bool mirror)
    {
        var c = ShaftForRepro(mirror);
        var sb = new StringBuilder();
        for (int y = 4; y < 10; y++)
        {
            sb.Append($"  {y,3} ");
            for (int x = -6; x < 3; x++) sb.Append(c.GetCellState(x, y) == TileState.Solid ? 'X' : '.');
            sb.AppendLine();
        }
        sb.AppendLine("      (columns x = -6..2; body enters column -2 from above, drifting right)");
        return sb.ToString();
    }

    // ── PH-2 ───────────────────────────────────────────────────────────────────────────
    // A body dropping straight down onto a flat floor with its bottom vertex exactly on a
    // tile seam is deflected sideways: the swept loop keeps the LAST shape among equal
    // times of impact (`swept.T > minT`, PhysicsWorld.cs:440), and for the right-hand tile
    // the winning SAT axis is the body's bevel. The setup is mirror-symmetric about the
    // seam; the result is not.
    [Fact]
    public void SweepPhysRepro_PH2_StraightDropOnTileSeamDeflectsSideways()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        int deflected = 0; string first = null;
        for (int k = 0; k < 200; k++)
        {
            float vy = 200f + k * 2.5f;
            float y0 = -ext.bottom - 3f - k * 0.0371f;
            var c = Empty();
            for (int x = -20; x < 20; x++) SetSolid(c, x, 0);
            var b = PlayerBody(new Vector2(5 * T, y0), new Vector2(0, vy));
            Step(b, c, Vector2.Zero);
            if (MathF.Abs(b.Velocity.X) > 1e-3f)
            {
                deflected++;
                first ??= $"k={k}: start (55, {y0:F4}) v (0,{vy}) → v {Fmt(b.Velocity)} pos {Fmt(b.Position)}; contacts: " +
                          string.Join(" ", b.ContactEvents.Select(e => $"n{Fmt(e.Normal)} vn={e.VnBefore:F1} {e.Outcome}")) +
                          "\n  floor: row 0 solid for x ∈ [-20, 20) tiles; body centre exactly on the seam x = 55 between tiles 4 and 5";
            }
        }
        _o.WriteLine($"deflected {deflected}/200. First: {first}");
        Assert.True(deflected == 0, $"{deflected}/200 straight drops onto a flat floor came off it moving sideways. First: {first}");
    }

    // Same thing in the whole sim: a player falling from h = 400 px onto a flat Hardened floor
    // at x = 0 (a seam) first meets a bevel normal, is kicked sideways and is billed only the
    // bevel's share of the stop (crush 376 < CrushImpulseThreshold → no damage), while
    // h = 390 bills 0.23 HP.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SweepPhysRepro_PH2_FallOntoSeamKicksPlayerSideways(bool shippedConfigs)
    {
        if (shippedConfigs) ZzzRosterEval.LoadShippedConfigs();
        try { FallOntoSeam(); } finally { if (shippedConfigs) ZzzRosterEval.RestoreDefaultConfigs(); }
    }

    private void FallOntoSeam()
    {
        var sim = new Simulation(SweepPhysCrushProbeTests.Room(true), new Vector2(0, 40 * T - 400f));
        var sb = new StringBuilder();
        float maxVx = 0;
        for (int f = 0; f < 100; f++)
        {
            var vb = sim.Player.Body.Velocity;
            sim.Step(new PlayerInput { MouseWorldPosition = sim.Player.Body.Position + new Vector2(40, 0) });
            var b = sim.Player.Body;
            if (b.ContactEvents.Count > 0)
                sb.AppendLine($"  f{f} pos {Fmt(b.Position)} v {Fmt(vb)} → {Fmt(b.Velocity)} crush {b.LastCrushImpulse:F1} {sim.Player.CurrentStateName} [{string.Join(" ", b.ContactEvents.Select(e => $"n{Fmt(e.Normal)} vn={e.VnBefore:F1} {e.Outcome}"))}]");
            maxVx = MathF.Max(maxVx, MathF.Abs(b.Velocity.X));
        }
        string msg = $"neutral input, spawn (0, {40 * T - 400}) above a flat floor (top y = {40 * T}); max |vx| {maxVx:F2}; final x {sim.Player.Body.Position.X:F3}; damage {sim.Player.Combat.DamageTaken:F3}\n{sb}";
        _o.WriteLine(msg);
        Assert.True(maxVx < 1f, "a vertical fall onto a flat floor produced sideways motion: " + msg);
    }

    // ── PH-3 ───────────────────────────────────────────────────────────────────────────
    // A committed tile appearing in the head row of a body standing on a flat floor (a
    // build landing on someone) entombs it permanently: the push-out alternates between the
    // new tile (down) and the floor (up), gives up after 12 iterations and, as documented
    // at PhysicsWorld.cs:100-111, leaves committed tiles alone. Free space is 10.5 px away
    // on either side.
    [Fact]
    public void SweepPhysRepro_PH3_TileCommittedAboveHeadEntombsStandingBody()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        var c = Empty();
        for (int x = -20; x < 20; x++) SetSolid(c, x, 0);
        var b = PlayerBody(new Vector2(5.5f, -ext.bottom - 0.5f));
        for (int f = 0; f < 10; f++) Step(b, c);
        SetSolid(c, 0, -2);
        float d0 = MaxOverlap(b, c);
        for (int f = 0; f < 600; f++) Step(b, c);
        float d1 = MaxOverlap(b, c);
        var poly = PlayerCharacter.CreateBodyPolygon();
        float freeLeft = 0, freeRight = 0;
        for (float s = 0; s < 30 && freeRight == 0; s += 0.25f) if (MaxOverlap(poly, b.Position + new Vector2(s, 0), c) == 0) freeRight = s;
        for (float s = 0; s < 30 && freeLeft == 0; s += 0.25f) if (MaxOverlap(poly, b.Position - new Vector2(s, 0), c) == 0) freeLeft = s;
        string msg = $"tile (0,-2) committed over a body standing at {Fmt(new Vector2(5.5f, -ext.bottom - 0.5f))}: depth {d0:F2} → after 600 steps {d1:F2} at {Fmt(b.Position)} v {Fmt(b.Velocity)}; free space {freeLeft:F2}px left / {freeRight:F2}px right\n{Dump(c, b, 3)}";
        _o.WriteLine(msg);
        Assert.True(d1 < 0.01f, "body stayed buried: " + msg);
    }

    // ── PH-4 (push-out map) ────────────────────────────────────────────────────────────
    // A body only a few px into the TOP surface of a 4-row slab, with free space directly
    // above, comes out of the BOTTOM of the slab. Scans the embed depth; FZ-2 covers the
    // deep-start case, this is the shallow one.
    [Fact]
    public void SweepPhysRepro_PH4_ShallowEmbedInSlabExitsThroughTheBottom()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        var poly = PlayerCharacter.CreateBodyPolygon();
        var bad = new List<string>();
        for (float d = 1f; d <= 18f; d += 1f)
        foreach (float x in new[] { 5.87f, 3.2f, 8.9f })
        {
            var c = Empty();
            for (int gx = -20; gx < 20; gx++) for (int gy = 0; gy < 4; gy++) SetSolid(c, gx, gy);
            for (int gx = -20; gx < 20; gx++) SetSolid(c, gx, 40);
            var start = new Vector2(x, -ext.bottom + d);   // body bottom d px below the slab top (y = 0)
            var b = PlayerBody(start);
            for (int f = 0; f < 300; f++) Step(b, c);
            if (b.Position.Y > 4 * T)
                bad.Add($"bottom {d}px into the slab at x {x}: ends {Fmt(b.Position)} (below the slab; free space was {d + 0.5f:F1}px straight up)");
        }
        string msg = string.Join("\n", bad) + "\n  terrain: rows 0..3 solid (slab, top y = 0, bottom y = 44), floor at row 40";
        _o.WriteLine(msg);
        Assert.True(bad.Count == 0, $"{bad.Count} shallow embeddings exited through the far side of the slab:\n{msg}");
    }

    // ── PH-5 ───────────────────────────────────────────────────────────────────────────
    // A MovingRectangle platform carrying a resting body up into a 1-tile ceiling pushes the
    // body THROUGH the committed ceiling tiles (buried ~20 frames, then out on top). No
    // crush is billed (LastCrushImpulse stays ~40–140) and the SproutCrush escape hatch
    // does not apply to committed tiles.
    [Fact]
    public void SweepPhysRepro_PH5_PlatformCarriesBodyThroughCeiling()
    {
        var ext = Extents(PlayerCharacter.CreateBodyPolygon());
        var c = Empty();
        for (int x = -10; x < 10; x++) SetSolid(c, x, -10);   // ceiling row: y ∈ [-110, -99]
        var plat = new MovingRectangle(new Vector2(0, 40), 66, 11);
        c.Providers.Add(plat);
        var b = PlayerBody(new Vector2(0.37f, plat.Top - ext.bottom - 0.5f));
        for (int f = 0; f < 20; f++) { plat.SetPosition(plat.Position, Dt); Step(b, c); }
        var sb = new StringBuilder();
        int buried = 0; float maxCrush = 0; float minY = float.MaxValue;
        for (int f = 0; f < 400 && plat.Top > -200; f++)
        {
            plat.SetPosition(plat.Position + new Vector2(0, -120f * Dt), Dt);
            Step(b, c);
            float d = MaxOverlap(b, c);
            if (d > 0.01f) buried++;
            maxCrush = MathF.Max(maxCrush, b.LastCrushImpulse);
            minY = MathF.Min(minY, b.Position.Y);
            if (f % 5 == 0 && f >= 50 && f <= 75)
                sb.AppendLine($"  f{f} platform top {plat.Top:F1} body {Fmt(b.Position)} overlap {d:F2} crush {b.LastCrushImpulse:F1}");
        }
        string msg = $"platform rising at 120 px/s under a 1-tile ceiling (y ∈ [-110,-99]); body ends {Fmt(b.Position)} (top at {b.Position.Y + ext.top:F1}); frames buried {buried}; max crush {maxCrush:F1}\n{sb}";
        _o.WriteLine(msg);
        Assert.True(b.Position.Y + ext.top > -99f - 0.01f || b.Position.Y + ext.bottom > -99f,
            "body was carried through the committed ceiling: " + msg);
    }

    // ── PH-6 ───────────────────────────────────────────────────────────────────────────
    // FluidForces.cs:129-131 promises "even a 1-tile puddle breaks the fall instead of
    // letting it tunnel to the bed" and :166-167 "landing on a shallow pool bed never bills
    // crush damage". The lookahead tests a single point at the predicted bottom; a fall fast
    // enough to cross the 11 px puddle in one step looks at the bed tile, sees no fluid,
    // and the player hits the bed at full speed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SweepPhysRepro_PH6_FastFallIntoOneTilePuddleBillsCrush(bool shippedConfigs)
    {
        if (shippedConfigs) ZzzRosterEval.LoadShippedConfigs();
        try { Puddle(); } finally { if (shippedConfigs) ZzzRosterEval.RestoreDefaultConfigs(); }
    }

    private void Puddle()
    {
        var sim = new Simulation(SweepPhysFluidProbeTests.PuddleRoom(1), new Vector2(0.37f, 57 * T - 60f - 1.37f));
        for (int f = 0; f < 3; f++) sim.Step(new PlayerInput { MouseWorldPosition = sim.Player.Body.Position + new Vector2(40, 0) });
        sim.Player.Body.Velocity = new Vector2(0, 800f);
        var sb = new StringBuilder();
        for (int f = 0; f < 40; f++)
        {
            var p = sim.Player.Body;
            var s = FluidForces.Sample(p, sim.Chunks);
            var vb = p.Velocity; var pb = p.Position;
            sim.Step(new PlayerInput { MouseWorldPosition = p.Body().Position + new Vector2(40, 0) });
            if (f < 8 || p.LastCrushImpulse > 0)
                sb.AppendLine($"  f{f} bottom {pb.Y + 7.2f:F1}→{p.Position.Y + 7.2f:F1} vy {vb.Y:F1}→{p.Velocity.Y:F1} submersion(before) {s.Submersion:F2} crush {p.LastCrushImpulse:F1} damage {sim.Player.Combat.DamageTaken:F3}");
        }
        string msg = $"puddle: one row of water (y ∈ [{57 * T}, {58 * T}]) on a stone bed at y {58 * T}; player falling at 800 px/s\n{sb}";
        _o.WriteLine(msg);
        Assert.True(sim.Player.Combat.DamageTaken == 0f, "landing through a 1-tile puddle billed crush damage: " + msg);
    }
}

internal static class SweepPhysBodyExt
{
    public static PhysicsBody Body(this PhysicsBody b) => b;
}
