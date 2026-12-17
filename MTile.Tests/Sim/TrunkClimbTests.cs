using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Z-layer friction and the tree-trunk states (Plans/TODO_GROUP_D_PLAN.md §2.6, D5).
// Behaviour only: no speeds, heights or times are pinned.
public class TrunkClimbTests
{
    private readonly ITestOutputHelper _out;
    public TrunkClimbTests(ITestOutputHelper o) => _out = o;

    private const int T = Chunk.TileSize;
    private const int FloorRow = 38;
    private static float FloorTop => FloorRow * T;

    // An open room 80 columns wide with a floor at FloorRow.
    private static ChunkMap Room(int width = 80)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < FloorRow; y++) sb.Append(new string('.', width)).Append('\n');
        sb.Append(new string('X', width)).Append('\n');
        sb.Append(new string('X', width)).Append('\n');
        return SimTerrain.FromAscii(sb.ToString());
    }

    // A -1 wood trunk `width` columns wide from the floor up `height` rows. With
    // leanEvery > 0 it shifts one column right every leanEvery rows going up.
    private static void Trunk(ChunkMap c, int gx, int width, int height, int leanEvery = 0)
    {
        for (int i = 0; i < height; i++)
        {
            int gy = FloorRow - 1 - i;
            int shift = leanEvery > 0 ? i / leanEvery : 0;
            for (int w = 0; w < width; w++)
                Assert.True(c.EditorSetCell(gx + shift + w, gy, TileState.Solid, TileType.Wood, TileZLayer.Background));
        }
    }

    private static float TrunkCenterX(int gx, int width) => gx * T + width * T * 0.5f;
    // Top row of a trunk `height` rows tall.
    private static float TrunkTopY(int height) => (FloorRow - height) * T;

    private static SimFrame[] Run(ChunkMap c, Vector2 start, InputScript script, int frames, Vector2 v0 = default)
        => SimRunner.Run(new SimConfig
        {
            Terrain = c, StartPosition = start, StartVelocity = v0, Script = script, Frames = frames,
        });

    private static bool IsTrunk(SimFrame f)
        => f.State == nameof(ZTrunkSlideState) || f.State == nameof(ZTrunkJumpState);

    private static readonly PlayerInput Up    = new() { Up = true };
    private static readonly PlayerInput Right = new() { Right = true };

    // Hold Up with Space pressed for `hold` frames every `period` frames (Up never released).
    private static InputScript JumpClimbs(int count, int period = 40, int hold = 8, int clingFirst = 0)
    {
        var s = new InputScript();
        if (clingFirst > 0) s.For(clingFirst, Up);
        for (int i = 0; i < count; i++)
            s.For(hold, new PlayerInput { Up = true, Space = true }).Then(Up).For(period - hold);
        return s;
    }

    // ── Passive z-friction ───────────────────────────────────────────────────

    [Fact]
    public void RunningPastATrunk_OnTheGround_NeitherSnagsNorSlows()
    {
        var start = new Vector2(10 * T, FloorTop - 14f);
        var open = Run(Room(), start, InputScript.Always(Right), 400);
        var withTrunks = Room();
        Trunk(withTrunks, 20, 1, 12);
        Trunk(withTrunks, 30, 2, 12);
        var past = Run(withTrunks, start, InputScript.Always(Right), 400);

        Assert.DoesNotContain(past, IsTrunk);
        float dOpen = open[^1].X - start.X, dPast = past[^1].X - start.X;
        _out.WriteLine($"run 400 f: open {dOpen:F1} px, past trunks {dPast:F1} px, lost {(1 - dPast / dOpen) * 100:F2}%");
        Assert.True(past[^1].X > 32 * T, "never got past the trunks");
        Assert.True(dPast > 0.98f * dOpen, $"trunks slowed the run: {dPast} vs {dOpen}");
    }

    [Fact]
    public void RunningThroughLeaves_DragsALittle()
    {
        var start = new Vector2(10 * T, FloorTop - 14f);
        var open = Run(Room(), start, InputScript.Always(Right), 150);
        var leafy = Room();
        for (int gx = 14; gx < 70; gx++)
            for (int gy = FloorRow - 3; gy < FloorRow; gy++)
                leafy.EditorSetCell(gx, gy, TileState.Solid, TileType.Leaves, TileZLayer.Foreground);
        var through = Run(leafy, start, InputScript.Always(Right), 150);

        Assert.DoesNotContain(through, IsTrunk);
        float dOpen = open[^1].X - start.X, dLeaf = through[^1].X - start.X;
        _out.WriteLine($"run 150 f: open {dOpen:F1} px, through leaves {dLeaf:F1} px, lost {(1 - dLeaf / dOpen) * 100:F2}%");
        Assert.True(dLeaf < dOpen, "leaves did not drag at all");
        Assert.True(dLeaf > 0.6f * dOpen, $"leaves stopped the run: {dLeaf} vs {dOpen}");
    }

    [Fact]
    public void LooseBodies_AreDraggedByLeaves_AndUntouchedElsewhere()
    {
        var c = Room();
        c.EditorSetCell(20, 20, TileState.Solid, TileType.Leaves, TileZLayer.Foreground);
        var inLeaf = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), new Vector2(20 * T + 5f, 20 * T + 5f))
            { Velocity = new Vector2(100f, -37.123f) };
        var clear = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), new Vector2(50 * T, 20 * T))
            { Velocity = new Vector2(100f, -37.123f) };
        var list = new List<PhysicsBody> { inLeaf, clear };
        ZLayerForces.Apply(list, c, Simulation.FixedDt);
        Assert.True(inLeaf.Velocity.X < 100f && inLeaf.Velocity.X > 90f);
        Assert.Equal(new Vector2(100f, -37.123f), clear.Velocity);   // bit for bit
    }

    [Fact]
    public void ProjectileWithIgnoreTiles_ExperiencesScaledLeafDrag()
    {
        var c = Room();
        c.EditorSetCell(20, 20, TileState.Solid, TileType.Leaves, TileZLayer.Foreground);
        var pos = new Vector2(20 * T + 5f, 20 * T + 5f);
        var v0  = new Vector2(100f, -40f);
        var standard = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), pos)
            { Velocity = v0, FluidResponse = FluidResponse.Standard, IgnoreTiles = false };
        // Thrown clods / projectiles set IgnoreTiles = true and FluidResponse = Projectile.
        var clod = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), pos)
            { Velocity = v0, FluidResponse = FluidResponse.Projectile, IgnoreTiles = true };
        var ignoredStandard = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), pos)
            { Velocity = v0, FluidResponse = FluidResponse.Standard, IgnoreTiles = true };
        var immune = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), pos)
            { Velocity = v0, FluidResponse = FluidResponse.None, IgnoreTiles = true };

        ZLayerForces.Apply(new List<PhysicsBody> { standard, clod, ignoredStandard, immune }, c, Simulation.FixedDt);

        Assert.True(clod.Velocity.X < v0.X, "projectile with IgnoreTiles received no leaf drag");
        Assert.True(clod.Velocity.X > standard.Velocity.X,
            $"projectile drag should be scaled by ProjectileScale ({clod.Velocity.X} vs {standard.Velocity.X})");
        Assert.Equal(v0, ignoredStandard.Velocity);
        Assert.Equal(v0, immune.Velocity);
    }

    [Fact]
    public void AMidBlockInFront_HidesTheTrunkBehindIt()
    {
        var c = Room();
        Trunk(c, 20, 1, 10);
        var body = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), new Vector2(TrunkCenterX(20, 1), 32 * T));
        Assert.True(ZLayerForces.Sample(body, c).HasClimbSurface);
        Assert.True(ZLayerForces.Sample(body, c).FrictionDrag > 0f);
        for (int gy = 28; gy < 36; gy++) c.EditorSetCell(20, gy, TileState.Solid, TileType.Dirt);
        Assert.False(ZLayerForces.Sample(body, c).HasClimbSurface);
        Assert.Equal(0f, ZLayerForces.Sample(body, c).FrictionDrag);
    }

    // ── Slide and cling ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void HoldingUp_SlidesDownLikeAWall_WithoutHoldingStaticOrClimbing(int width)
    {
        var c = Room();
        Trunk(c, 30, width, 24);
        var start = new Vector2(TrunkCenterX(30, width), 16 * T);
        var f = Run(c, start, InputScript.Always(Up), 90);
        // Sample free-fall speed while still mid-air (before hitting FloorRow = 38).
        float freeFallVy = Run(Room(), start, InputScript.Always(default), 45)[^1].Vy;

        Assert.Equal(nameof(ZTrunkSlideState), f[^1].State);
        float minY = f.Skip(5).Min(x => x.Y);
        float endY = f[^1].Y;
        Assert.True(minY >= start.Y - 0.5f, $"trunk slide climbed: start {start.Y} min {minY}");
        Assert.True(endY > start.Y + 2f * T, $"trunk slide held static instead of sliding: start {start.Y} end {endY}");
        Assert.True(f[^1].Vy > 20f, $"expected steady downward slide like a wall, got vy={f[^1].Vy:F1}");
        Assert.True(f[^1].Vy < freeFallVy * 0.5f, $"trunk slide did not brake fall: {f[^1].Vy:F1} vs free fall {freeFallVy:F1}");
    }

    [Fact]
    public void Slides_SlowNeutral_FastWithDown()
    {
        var c = Room();
        Trunk(c, 30, 2, 30);
        var start = new Vector2(TrunkCenterX(30, 2), 10 * T);
        // Grab with Up, then let go of Up (neutral), then Down.
        var f = Run(c, start, new InputScript().For(10, Up).Then(default).For(60)
                                               .Then(new PlayerInput { Down = true }).For(40), 110);

        Assert.All(f.Skip(1).Take(109), x => Assert.Equal(nameof(ZTrunkSlideState), x.State));
        float neutral = f[69].Vy, fast = f[109].Vy;
        // Free fall over the same 60 frames from rest, for comparison.
        float freeFall = Run(Room(), start, InputScript.Always(default), 60)[^1].Vy;
        _out.WriteLine($"slide vy: neutral {neutral:F1} px/s, Down {fast:F1} px/s, free fall after 1 s {freeFall:F1} px/s");
        Assert.True(neutral > 5f, "neutral did not slide");
        Assert.True(fast > neutral * 2f, "Down did not slide faster");
        Assert.True(neutral < freeFall * 0.5f, "neutral slide is not slow");
    }

    [Fact]
    public void PressingTowardTheTrunk_KeepsSliding_PressingAway_LetsGo()
    {
        var c = Room();
        Trunk(c, 30, 1, 30);
        // Start left of the trunk's center, so Right is toward it and Left away.
        var start = new Vector2(TrunkCenterX(30, 1) - 7f, 10 * T);
        var toward = Run(c, start, new InputScript().For(3, Up).Then(Right).For(40), 43);
        Assert.Equal(nameof(ZTrunkSlideState), toward[^1].State);

        var away = Run(c, start, new InputScript().For(3, Up).Then(new PlayerInput { Left = true }).For(40), 43);
        Assert.Equal(nameof(ZTrunkSlideState), away[2].State);
        Assert.DoesNotContain(away.Skip(4), IsTrunk);

        // Centered on the trunk, any sideways press lets go.
        var centered = Run(c, new Vector2(TrunkCenterX(30, 1), 10 * T),
                           new InputScript().For(20, Up).Then(Right).For(20), 40);
        Assert.Equal(nameof(ZTrunkSlideState), centered[19].State);
        Assert.DoesNotContain(centered.Skip(21), IsTrunk);
    }

    // ── Engagement: intentional slide entry vs pass-through ──────────────────

    [Fact]
    public void FallingPastATrunk_NeutralOrMovingAway_NeverGrabs()
    {
        var c = Room();
        Trunk(c, 30, 2, 30);
        var centered = new Vector2(TrunkCenterX(30, 2), 6 * T);
        Assert.DoesNotContain(Run(c, centered, InputScript.Always(default), 120), IsTrunk);
        Assert.DoesNotContain(Run(c, centered, InputScript.Always(Right), 120), IsTrunk);
        // Already past the trunk's center while moving away: never snags.
        var pastCenter = new Vector2(TrunkCenterX(30, 2) + 4f, 10 * T);
        Assert.DoesNotContain(Run(c, pastCenter, InputScript.Always(Right), 60, new Vector2(90f, 20f)), IsTrunk);
    }

    [Fact]
    public void FallingPastATrunk_WithDownOrTowardInput_EntersSlideDirectly()
    {
        var c = Room();
        Trunk(c, 30, 1, 30);

        // Holding Down while falling enters fast-slide directly (matching WallSlidingState's
        // FastSlideTerminalSpeed drag curve: slower than free fall, faster than normal slide).
        var centered = new Vector2(TrunkCenterX(30, 1), 10 * T);
        var fast = Run(c, centered, InputScript.Always(new PlayerInput { Down = true }), 30);
        var slow = Run(c, centered, InputScript.Always(Up), 30);
        var freeFall = Run(Room(), centered, InputScript.Always(new PlayerInput { Down = true }), 30);
        Assert.Equal(nameof(ZTrunkSlideState), fast[15].State);
        Assert.Equal(nameof(ZTrunkSlideState), fast[^1].State);
        Assert.True(fast[^1].Vy < freeFall[^1].Vy,
            $"Down slide did not drag fall speed: {fast[^1].Vy:F1} vs free fall {freeFall[^1].Vy:F1}");
        Assert.True(fast[^1].Vy > slow[^1].Vy * 1.5f,
            $"Down fast-slide should outpace normal slide: {fast[^1].Vy:F1} vs {slow[^1].Vy:F1}");

        // Holding toward the trunk while falling enters slow-slide directly without Up first.
        var leftSide = new Vector2(TrunkCenterX(30, 1) - 7f, 10 * T);
        var toward = Run(c, leftSide, InputScript.Always(Right), 40);
        Assert.Equal(nameof(ZTrunkSlideState), toward[10].State);
        Assert.Equal(nameof(ZTrunkSlideState), toward[^1].State);

        // Crouching on the ground in front of a trunk stays grounded, never snagging.
        var groundStart = new Vector2(TrunkCenterX(30, 1), FloorTop - 14f);
        var crouch = Run(c, groundStart, new InputScript().For(15, default)
                                                          .Then(new PlayerInput { Down = true }).For(40), 55);
        Assert.Contains(crouch, x => x.State == nameof(CrouchedState));
        Assert.DoesNotContain(crouch, IsTrunk);
    }

    [Fact]
    public void AnOrdinaryJumpBesideATrunk_IsNotInterrupted()
    {
        var c = Room();
        Trunk(c, 20, 2, 12);
        // Standing in front of the trunk: Space alone is the ground jump, and it runs its course.
        var start = new Vector2(TrunkCenterX(20, 2), FloorTop - 14f);
        var f = Run(c, start, new InputScript().For(20, default)
                                               .Then(new PlayerInput { Space = true }).For(15)
                                               .Then(default).For(60), 95);
        Assert.Contains(f, x => x.State == nameof(JumpingState));
        Assert.DoesNotContain(f, IsTrunk);

        // A double jump pressed in the air in front of the trunk is still a double jump.
        var dj = Run(c, start, new InputScript().For(20, default)
                                                .Then(new PlayerInput { Space = true }).For(12)
                                                .Then(default).For(18)
                                                .Then(new PlayerInput { Space = true }).For(10)
                                                .Then(default).For(40), 100);
        Assert.Contains(dj, x => x.State == nameof(DoubleJumpingState));
        Assert.DoesNotContain(dj, IsTrunk);
    }

    [Fact]
    public void AJumpWithUpHeld_RisesFully_ThenClingsAtTheTop()
    {
        var c = Room();
        Trunk(c, 20, 2, 20);
        var start = new Vector2(TrunkCenterX(20, 2), FloorTop - 14f);
        var plain = Run(c, start, new InputScript().For(20, default)
                                                   .Then(new PlayerInput { Space = true }).For(15)
                                                   .Then(default).For(40), 75);
        var withUp = Run(c, start, new InputScript().For(20, default)
                                                    .Then(new PlayerInput { Space = true, Up = true }).For(15)
                                                    .Then(Up).For(40), 75);
        // The jump is not cut short by the trunk...
        Assert.True(withUp.Min(x => x.Y) <= plain.Min(x => x.Y) + 0.5f,
            $"Up near a trunk cut the jump: {withUp.Min(x => x.Y)} vs {plain.Min(x => x.Y)}");
        // ...and only takes the trunk once falling.
        var firstSlide = Array.FindIndex(withUp, x => x.State == nameof(ZTrunkSlideState));
        Assert.True(firstSlide > 0);
        Assert.True(withUp[firstSlide - 1].Vy >= -1f);
    }

    // ── Jumps off the trunk ──────────────────────────────────────────────────

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Space_WithADirection_KicksSideways(int dir)
    {
        var c = Room();
        Trunk(c, 40, 1, 30);
        var start = new Vector2(TrunkCenterX(40, 1), 15 * T);
        var held = dir > 0 ? new PlayerInput { Right = true } : new PlayerInput { Left = true };
        var kick = dir > 0 ? new PlayerInput { Right = true, Space = true } : new PlayerInput { Left = true, Space = true };
        var f = Run(c, start, new InputScript().For(20, Up).Then(kick).For(8).Then(held).For(40), 68);

        int k = Array.FindIndex(f, x => x.State == nameof(ZTrunkJumpState));
        Assert.True(k >= 20, "no trunk jump");
        Assert.True(f[k].Vy < 0f && dir * f[k].Vx > 0f);
        float dx = (f[^1].X - f[k - 1].X) * dir;
        _out.WriteLine($"kick dir {dir}: {dx:F1} px sideways after 48 frames, peak rise {f[k - 1].Y - f.Skip(k).Min(x => x.Y):F1} px");
        Assert.True(dx > 3 * T, $"kick went {dx} px");
        // One press, one jump: no double jump fires off the same press.
        Assert.DoesNotContain(f, x => x.State == nameof(DoubleJumpingState));
    }

    [Fact]
    public void Space_PressedJustAfterLettingGo_StillKicks()
    {
        var c = Room();
        Trunk(c, 40, 1, 30);
        var start = new Vector2(TrunkCenterX(40, 1) + 3f, 15 * T);   // right of center: Right is away
        var f = Run(c, start, new InputScript().For(20, Up).Then(Right).For(2)
                                               .Then(new PlayerInput { Right = true, Space = true }).For(8)
                                               .Then(Right).For(20), 50);
        Assert.Contains(f, x => x.State == nameof(ZTrunkJumpState));
        Assert.DoesNotContain(f, x => x.State == nameof(DoubleJumpingState));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Clinging_WithUpAndDirection_SpaceKicksSideways(int dir)
    {
        var c = Room();
        Trunk(c, 40, 1, 30);
        var start = new Vector2(TrunkCenterX(40, 1), 15 * T);
        var held = dir > 0 ? new PlayerInput { Right = true } : new PlayerInput { Left = true };
        var kick = dir > 0
            ? new PlayerInput { Up = true, Right = true, Space = true }
            : new PlayerInput { Up = true, Left = true, Space = true };
        var f = Run(c, start, new InputScript().For(20, Up).Then(kick).For(8).Then(held).For(40), 68);

        Assert.Equal(nameof(ZTrunkSlideState), f[19].State);
        int k = Array.FindIndex(f, x => x.State == nameof(ZTrunkJumpState));
        Assert.True(k >= 20, "no lateral trunk jump while Up held");
        Assert.True(f[k].Vy < 0f && dir * f[k].Vx > 0f,
            $"expected lateral kick in dir {dir}, got vx={f[k].Vx:F1}, vy={f[k].Vy:F1}");
        float dx = (f[^1].X - f[k - 1].X) * dir;
        Assert.True(dx > 3 * T, $"Up+dir kick went only {dx:F1} px");
        Assert.DoesNotContain(f, x => x.State == nameof(DoubleJumpingState));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void FallingAcrossATrunk_DirectionPlusSpace_KicksSidewaysWithoutClinging(int dir)
    {
        var c = Room();
        Trunk(c, 40, 2, 30);
        var start = new Vector2(TrunkCenterX(40, 2), 12 * T);
        var held = dir > 0 ? new PlayerInput { Right = true } : new PlayerInput { Left = true };
        var kick = dir > 0 ? new PlayerInput { Right = true, Space = true } : new PlayerInput { Left = true, Space = true };
        var f = Run(c, start, new InputScript().For(15, default).Then(kick).For(8).Then(held).For(40), 63);

        // Fell neutrally without ever clinging, then wall-jumped off the trunk directly.
        Assert.DoesNotContain(f.Take(15), IsTrunk);
        int k = Array.FindIndex(f, x => x.State == nameof(ZTrunkJumpState));
        Assert.True(k >= 15, "no mid-air trunk wall-jump");
        Assert.True(f[k].Vy < 0f && dir * f[k].Vx > 0f);
        float dx = (f[^1].X - f[k - 1].X) * dir;
        Assert.True(dx > 3 * T, $"mid-air trunk kick went only {dx:F1} px");
        Assert.DoesNotContain(f, x => x.State == nameof(DoubleJumpingState));
    }

    [Fact]
    public void VerticalJumpClimb_AllowsHorizontalSteeringOffTheTrunk()
    {
        var c = Room();
        Trunk(c, 30, 2, 30);
        var start = new Vector2(TrunkCenterX(30, 2), 20 * T);
        var climb = new PlayerInput { Up = true, Space = true };
        var steer = new PlayerInput { Right = true, Space = true };

        var straight = Run(c, start, new InputScript().For(15, Up).Then(climb).For(8).Then(Up).For(20), 43);
        var steered  = Run(c, start, new InputScript().For(15, Up).Then(climb).For(2).Then(steer).For(6).Then(Right).For(20), 43);

        int k = Array.FindIndex(steered, x => x.State == nameof(ZTrunkJumpState));
        int end = Array.FindIndex(steered, k, x => x.State != nameof(ZTrunkJumpState));
        Assert.True(k >= 15 && end > k + 2);
        // Steering mid-jump applies AirControl instead of FollowSpeed centering back onto the trunk.
        Assert.True(steered[end - 1].Vx > 40f, $"steered vx at end of jump-climb was only {steered[end - 1].Vx:F1}");
        Assert.True(steered[^1].X - straight[^1].X > 2 * T,
            $"did not peel off trunk: steered x={steered[^1].X:F1} vs straight x={straight[^1].X:F1}");
    }

    [Fact]
    public void RhythmicUpSpace_JumpClimbing_NeverStealsDoubleJump()
    {
        const int height = 34;
        var c = Room();
        Trunk(c, 30, 2, height);
        var start = new Vector2(TrunkCenterX(30, 2), FloorTop - 32f);
        // Hold 6, wait 8 (period 14): every follow-up Space press fires while still rising.
        var f = Run(c, start, JumpClimbs(6, period: 14, hold: 6, clingFirst: 15), 15 + 6 * 14);

        int jumps = 0, midRiseJumps = 0;
        for (int i = 1; i < f.Length; i++)
        {
            if (f[i].State == nameof(ZTrunkJumpState) && f[i - 1].State != nameof(ZTrunkJumpState))
            {
                jumps++;
                if (f[i - 1].Vy < -10f) midRiseJumps++;
            }
        }
        _out.WriteLine($"rhythmic climb: {jumps} trunk jumps ({midRiseJumps} mid-rise), rise {start.Y - f.Min(x => x.Y):F1} px");
        Assert.True(jumps >= 5, $"expected >= 5 trunk jumps, got {jumps}");
        Assert.True(midRiseJumps >= 4, $"expected mid-rise re-entries, got {midRiseJumps}");
        Assert.DoesNotContain(f, x => x.State == nameof(DoubleJumpingState));
        Assert.True(f.Min(x => x.Y) < start.Y - 10 * T, $"barely climbed: minY={f.Min(x => x.Y):F1} vs start={start.Y:F1}");
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(2, 4)]   // leaning: one column right every 4 rows
    public void RepeatedJumpClimbs_WithUpHeld_ScaleATallTrunk(int width, int leanEvery)
    {
        const int height = 12;
        var c = Room();
        Trunk(c, 30, width, height, leanEvery);
        // Start sliding airborne near the lower trunk; press Space about once per hop.
        var start = new Vector2(TrunkCenterX(30, width), FloorTop - 44f);
        float topY = TrunkTopY(height);
        var f = Run(c, start, JumpClimbs(30, period: 24, clingFirst: 10), 10 + 30 * 24);

        int reached = Array.FindIndex(f, x => x.Y < topY + 1.5f * T && IsTrunk(x));
        int jumps = 0;
        for (int i = 1; i < f.Length; i++)
            if (f[i].State == nameof(ZTrunkJumpState) && f[i - 1].State != nameof(ZTrunkJumpState)) jumps++;
        _out.WriteLine($"width {width} lean {leanEvery}: reached near the top at frame {reached} " +
                       $"({(reached - 15) / 60f:F2} s), {jumps} jumps total, min Y {f.Min(x => x.Y):F1}, top {topY}");
        Assert.True(reached > 0, $"never got near the top: min Y {f.Min(x => x.Y)} vs top {topY}");
        if (leanEvery > 0)
        {
            // Followed the lean: ended up over the shifted columns.
            float topCenter = TrunkCenterX(30 + (height - 1) / leanEvery, width);
            Assert.True(MathF.Abs(f[reached].X - topCenter) < 1.5f * T, $"x {f[reached].X} vs top center {topCenter}");
        }
    }

    [Fact]
    public void AJumpClimb_KeepsRising_AfterTheJumpStateEnds()
    {
        var c = Room();
        Trunk(c, 30, 2, 30);
        var start = new Vector2(TrunkCenterX(30, 2), 20 * T);
        var f = Run(c, start, JumpClimbs(1, period: 60, clingFirst: 20), 80);

        int k = Array.FindIndex(f, x => x.State == nameof(ZTrunkJumpState));
        int end = Array.FindIndex(f, k, x => x.State != nameof(ZTrunkJumpState));
        Assert.True(k > 0 && end > k);
        float rise = f[k - 1].Y - f.Skip(k).Min(x => x.Y);
        float riseInState = f[k - 1].Y - f[end - 1].Y;
        _out.WriteLine($"jump-climb rise {rise:F1} px ({rise / T:F2} tiles), {riseInState:F1} px of it inside the jump state");
        // The cling never catches the body while it still rises.
        Assert.All(f.Skip(end), x => Assert.True(x.State != nameof(ZTrunkSlideState) || x.Vy >= -1f,
            $"cling caught a rising body at frame {x.Frame} (vy {x.Vy})"));
        // Without the cling's velocity gate the rise would stop where the state ends.
        Assert.True(rise - riseInState > 0.5f * riseInState, $"rise {rise} vs in-state {riseInState}");
        // And it never climbs continuously: Up alone, after the jump, does not go higher.
        Assert.True(f[^1].Y >= f.Skip(k).Min(x => x.Y) - 0.5f);
    }

    // ── Arbitration ──────────────────────────────────────────────────────────

    [Fact]
    public void ARealWall_WinsOverATrunk()
    {
        var c = Room();
        Trunk(c, 30, 2, 30);
        // A z = 0 wall right beside the trunk's right edge.
        for (int gy = 5; gy < FloorRow; gy++) c.EditorSetCell(32, gy, TileState.Solid, TileType.Stone);
        var start = new Vector2(32 * T - 8f, 15 * T);

        // Pressing into the wall from the start: the wall slide, not the trunk.
        var f = Run(c, start, InputScript.Always(new PlayerInput { Right = true, Up = true }), 40);
        Assert.Contains(f, x => x.State.StartsWith(nameof(WallSlidingState)));
        Assert.DoesNotContain(f.Skip(5), x => x.State == nameof(ZTrunkSlideState));

        // Clinging to the trunk, then pressing into the wall: the wall takes over.
        var g = Run(c, start, new InputScript().For(15, Up).Then(new PlayerInput { Right = true }).For(30), 45);
        Assert.Equal(nameof(ZTrunkSlideState), g[14].State);
        Assert.Contains(g.Skip(15), x => x.State.StartsWith(nameof(WallSlidingState)));

        // And Space pressing into it is the wall jump.
        var j = Run(c, start, new InputScript().For(15, Up).Then(new PlayerInput { Right = true }).For(5)
                                               .Then(new PlayerInput { Right = true, Space = true }).For(8), 28);
        Assert.Contains(j, x => x.State.StartsWith(nameof(WallJumpingState)));
        Assert.DoesNotContain(j, x => x.State == nameof(ZTrunkJumpState));
    }

    [Fact]
    public void SubmergedTrunks_NeverTakeOverFromSwimming()
    {
        // A pool 6 deep over the floor, with a trunk standing in it and rising above.
        var sb = new StringBuilder();
        for (int y = 0; y < FloorRow; y++)
        {
            for (int x = 0; x < 60; x++)
            {
                bool rim = (x == 19 || x == 41) && y >= FloorRow - 6;
                bool water = x > 19 && x < 41 && y >= FloorRow - 6;
                sb.Append(rim ? 'X' : water ? '~' : '.');
            }
            sb.Append('\n');
        }
        sb.Append(new string('X', 60)).Append('\n');
        var c = SimTerrain.FromAscii(sb.ToString());
        Trunk(c, 30, 2, 20);
        var start = new Vector2(TrunkCenterX(30, 2), (FloorRow - 3) * T);
        var f = Run(c, start, new InputScript().For(60, Up).Then(new PlayerInput { Up = true, Space = true }).For(8)
                                               .Then(default).For(60), 128);
        Assert.Contains(f, x => x.State == nameof(SwimmingState));
        // Under water the trunk does nothing (out of the water it is fair game again).
        foreach (var x in f.Where(IsTrunk))
        {
            var probe = new PhysicsBody(PlayerCharacter.CreateBodyPolygon(), new Vector2(x.X, x.Y));
            var fl = FluidForces.Sample(probe, c);
            Assert.True(fl.Submersion < SwimmingState.EntrySubmersion && !fl.HeadSubmerged,
                $"trunk state {x.State} in the water at frame {x.Frame} (submersion {fl.Submersion})");
        }
    }

    // ── Resources and rollback (a real Simulation) ───────────────────────────

    private static Simulation TrunkSim(out Vector2 cling)
    {
        var c = Room();
        Trunk(c, 30, 2, 30);
        cling = new Vector2(TrunkCenterX(30, 2), 12 * T);
        return new Simulation(c, new Vector2(10 * T, FloorTop - 14f));
    }

    [Fact]
    public void TheSlide_RefreshesDoubleJumpAndDash()
    {
        var sim = TrunkSim(out var cling);
        for (int i = 0; i < 10; i++) sim.Step(default(PlayerInput));
        var p = sim.Player;
        p.Body.Position = cling;
        p.Body.Velocity = Vector2.Zero;
        p.Abilities.HasDoubleJumped = true;
        p.Abilities.HasDashed = true;
        for (int i = 0; i < 5; i++) sim.Step(Up);
        Assert.Equal(nameof(ZTrunkSlideState), p.CurrentStateName);
        Assert.False(p.Abilities.HasDoubleJumped);
        Assert.False(p.Abilities.HasDashed);
    }

    private static string Probe(Simulation sim)
    {
        var p = sim.Player; var b = p.Body;
        return $"{BitConverter.SingleToInt32Bits(b.Position.X)},{BitConverter.SingleToInt32Bits(b.Position.Y)};" +
               $"{BitConverter.SingleToInt32Bits(b.Velocity.X)},{BitConverter.SingleToInt32Bits(b.Velocity.Y)}|" +
               $"{p.CurrentStateName}|f{p.Frame}|dj{p.Abilities.HasDoubleJumped}|{sim.Checksum()}";
    }

    [Fact]
    public void RollbackThroughClingSlideAndJumps_ReplaysBitForBit()
    {
        var sim = TrunkSim(out var cling);
        for (int i = 0; i < 10; i++) sim.Step(default(PlayerInput));
        sim.Player.Body.Position = cling;
        sim.Player.Body.Velocity = Vector2.Zero;

        var script = new List<PlayerInput>();
        void Add(int n, PlayerInput inp) { for (int i = 0; i < n; i++) script.Add(inp); }
        Add(12, Up);                                              // cling
        Add(6, new PlayerInput { Up = true, Space = true });      // jump-climb
        Add(30, Up);
        Add(20, default);                                         // slide
        Add(6, new PlayerInput { Left = true, Space = true });    // kick
        Add(40, new PlayerInput { Left = true });

        // Snapshot mid-cling, a few frames in.
        for (int i = 0; i < 5; i++) sim.Step(script[i]);
        Assert.Equal(nameof(ZTrunkSlideState), sim.Player.CurrentStateName);
        var snap = sim.Snapshot();
        var live = new List<string>();
        for (int i = 5; i < script.Count; i++) { sim.Step(script[i]); live.Add(Probe(sim)); }
        Assert.Contains(live, s => s.Contains(nameof(ZTrunkJumpState)));
        Assert.Contains(live, s => s.Contains(nameof(ZTrunkSlideState)));

        sim.Restore(snap);
        for (int i = 5; i < script.Count; i++)
        {
            sim.Step(script[i]);
            Assert.Equal(live[i - 5], Probe(sim));
        }
    }

    [Fact]
    public void RollbackMidVerticalTrunkJump_PreservesAnimationTag()
    {
        var sim = TrunkSim(out var cling);
        for (int i = 0; i < 10; i++) sim.Step(default(PlayerInput));
        sim.Player.Body.Position = cling;
        sim.Player.Body.Velocity = Vector2.Zero;

        for (int i = 0; i < 10; i++) sim.Step(Up);
        Assert.Equal(nameof(ZTrunkSlideState), sim.Player.CurrentStateName);

        var climb = new PlayerInput { Up = true, Space = true };
        sim.Step(climb);
        sim.Step(climb);
        Assert.Equal(nameof(ZTrunkJumpState), sim.Player.CurrentStateName);
        Assert.Equal(AnimTag.WallJumpInward, sim.Player.CurrentState.AnimationTag);

        var snap = sim.Snapshot();
        var live = new List<string>();
        for (int i = 0; i < 4; i++)
        {
            sim.Step(climb);
            Assert.Equal(nameof(ZTrunkJumpState), sim.Player.CurrentStateName);
            Assert.Equal(AnimTag.WallJumpInward, sim.Player.CurrentState.AnimationTag);
            live.Add(Probe(sim));
        }

        sim.Restore(snap);
        for (int i = 0; i < 4; i++)
        {
            sim.Step(climb);
            Assert.Equal(live[i], Probe(sim));
            Assert.Equal(AnimTag.WallJumpInward, sim.Player.CurrentState.AnimationTag);
        }
    }
}
