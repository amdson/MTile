using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;

namespace MTile.Tests.Sim;

// Swimming controls (Plans/TODO_GROUP_D_PLAN.md §3, D7): Up/Down/Left/Right swim, Space
// is a jump only (WaterJumpState), Shift-dash works in water on its own cooldown.
// Behaviour only: no swim speeds, heights or cooldown lengths are pinned.
public class SwimmingFluidTests
{
    private const float T = Chunk.TileSize;

    // 40 columns: 6 air rows, then a pool of `depth` rows between solid banks, solid bed.
    private static ChunkMap Pool(int depth, int x0 = 14, int width = 12)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < 6; y++) sb.Append(new string('.', 40)).Append('\n');
        for (int y = 6; y < 6 + depth; y++)
        {
            for (int x = 0; x < 40; x++) sb.Append(x >= x0 && x < x0 + width ? '~' : 'X');
            sb.Append('\n');
        }
        sb.Append(new string('X', 40)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());
        for (int i = 0; i < 40; i++) c.TickSprouts(Simulation.FixedDt);
        return c;
    }

    // Headless loop with SimRunner's phase order, keeping the PlayerCharacter reachable.
    private sealed class Swimmer
    {
        public readonly PlayerCharacter P;
        public readonly ChunkMap C;
        private readonly Controller _ctrl = new();
        private readonly HitboxWorld _hit = new();
        private readonly HurtboxWorld _hurt = new();
        private readonly List<PhysicsBody> _bodies;
        public readonly List<string> States = new();

        public Swimmer(ChunkMap c, Vector2 start)
        {
            C = c;
            P = new PlayerCharacter(start);
            _bodies = new List<PhysicsBody> { P.Body };
        }

        public Swimmer Step(PlayerInput input, int frames = 1)
        {
            for (int i = 0; i < frames; i++)
            {
                input.MouseWorldPosition = P.Body.Position + Aim * 60f;   // dash aim
                _ctrl.InjectInput(input);
                C.TickSprouts(Simulation.FixedDt);
                P.Update(_ctrl, C, _hit, _hurt, Simulation.FixedDt);
                FluidForces.Apply(_bodies, C, Simulation.FixedDt, Simulation.Gravity);
                LaunchSystem.StepSwept(_bodies, C, Simulation.FixedDt, Simulation.Gravity);
                States.Add(P.CurrentStateName);
            }
            return this;
        }

        public Vector2 Aim = new(1f, 0f);
        public string State => P.CurrentStateName;
        public FluidSample Fluid => FluidForces.Sample(P.Body, C);
        public int Count(string state, int from = 0)
        {
            int n = 0;
            for (int i = Math.Max(from, 1); i < States.Count; i++)
                if (States[i] == state && States[i - 1] != state) n++;
            if (from == 0 && States.Count > 0 && States[0] == state) n++;
            return n;
        }
    }

    private static readonly PlayerInput Idle = default;
    private static readonly PlayerInput Space = new() { Space = true };
    private static readonly PlayerInput Dash = new() { Space = true, Shift = true };

    private static int Frames(float seconds) => SimFrames.FromSeconds(seconds, Simulation.FixedDt);

    [Fact]
    public void IdleAtTheSurface_FloatsHeadOut_WithoutLeavingTheWater()
    {
        var s = new Swimmer(Pool(6), new Vector2(20 * T + 8f, 9 * T));
        s.Step(new PlayerInput { Up = true }, 250).Step(Idle, 250);
        float y0 = s.P.Body.Position.Y;
        s.Step(Idle, 60);

        Assert.Equal(nameof(SwimmingState), s.State);
        Assert.False(s.Fluid.HeadSubmerged, "an idle surface swimmer should float head-out");
        Assert.True(s.Fluid.Submersion >= SwimmingState.EntrySubmersion, "and stay in the water");
        Assert.True(MathF.Abs(s.P.Body.Position.Y - y0) < 0.5f, "without bobbing");
    }

    // Space pressed on any frame of a fall into the pool: in the air it is the dry double
    // jump, from the frame the body counts as swimming it never is.
    [Fact]
    public void SpaceWhileFallingIn_NeverDryDoubleJumpsInTheWater()
    {
        int waterJumps = 0;
        for (int delay = 0; delay < 40; delay++)
        {
            var s = new Swimmer(Pool(8), new Vector2(20 * T + 8f, 2 * T));
            s.Step(Idle, delay);
            bool inWater = s.Fluid.Submersion >= SwimmingState.EntrySubmersion;
            s.Step(Space, 3);
            if (!inWater) continue;
            Assert.Equal(0, s.Count(nameof(DoubleJumpingState)));
            waterJumps += s.Count(nameof(WaterJumpState));
        }
        Assert.True(waterJumps > 0, "the press should still give the water jump");
    }

    // A dry jump that rises into water hands over to swimming instead of coasting on with
    // air control: under neutral buoyancy its rise would never turn around.
    [Fact]
    public void DryJumpRisingIntoWater_BecomesSwimming()
    {
        var sb = new StringBuilder();
        for (int y = 0; y < 14; y++) sb.Append(new string('.', 40)).Append('\n');
        sb.Append(new string('X', 40)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());
        var s = new Swimmer(c, new Vector2(20 * T, 12 * T));
        s.Step(Idle, 60);
        s.Step(Space, 1).Step(Idle, 2);
        Assert.Equal(nameof(JumpingState), s.State);
        // Flood the air around the rising body.
        int gy = (int)MathF.Floor(s.P.Body.Position.Y / T);
        for (int x = 14; x < 27; x++)
            for (int y = gy - 5; y <= gy + 1; y++) c.SetCellFluid(x, y, Fluid.SourceCell);
        s.Step(Idle, 3);
        Assert.Equal(nameof(SwimmingState), s.State);
    }

    [Fact]
    public void HoldingDown_Dives()
    {
        var s = new Swimmer(Pool(8), new Vector2(20 * T + 8f, 8 * T));
        float y0 = s.P.Body.Position.Y;
        s.Step(new PlayerInput { Down = true }, 60);
        Assert.Equal(nameof(SwimmingState), s.State);
        Assert.True(s.P.Body.Position.Y > y0 + T, $"expected a dive, y0={y0} y={s.P.Body.Position.Y}");
    }

    [Fact]
    public void HoldingSpace_IsOneJump_NeverAContinuousSwimUp()
    {
        var s = new Swimmer(Pool(12), new Vector2(20 * T + 8f, 10 * T));
        s.Step(Idle, 10).Step(Space, 240);

        Assert.Equal(1, s.Count(nameof(WaterJumpState)));
        Assert.DoesNotContain(nameof(JumpingState), s.States);
        Assert.DoesNotContain(nameof(DoubleJumpingState), s.States);
        float y0 = s.P.Body.Position.Y;
        s.Step(Space, 60);
        Assert.True(MathF.Abs(s.P.Body.Position.Y - y0) < 1f, "held Space must not keep swimming up");
    }

    [Fact]
    public void LeftRightOnTheLakebed_SwimsInsteadOfWalking()
    {
        var s = new Swimmer(Pool(6), new Vector2(17 * T + 8f, 10 * T));
        s.Step(new PlayerInput { Down = true }, 90);
        Assert.True(s.P.Body.Bounds.Bottom > 12 * T - 4f, "should have reached the bed");
        float x0 = s.P.Body.Position.X;
        s.Step(new PlayerInput { Right = true }, 90);

        Assert.All(s.States, st => Assert.Equal(nameof(SwimmingState), st));
        Assert.True(s.P.Body.Position.X > x0 + T, "swims along the bed");
    }

    [Fact]
    public void FloorPushOff_LaunchesAndHandsBack_WithoutACooldown()
    {
        float Rise(int hold)
        {
            var s = new Swimmer(Pool(6), new Vector2(20 * T + 8f, 10 * T));
            s.Step(new PlayerInput { Down = true }, 90).Step(Idle, 5);
            float y0 = s.P.Body.Position.Y;
            int before = s.P.Abilities.WaterDoubleJumpReadyFrame;
            s.Step(Space, 1);
            Assert.Equal(nameof(WaterJumpState), s.State);
            Assert.Equal(WaterJumpKind.FloorPush, s.P.CurrentMoveVars.WaterJumpKind);
            Assert.Equal(before, s.P.Abilities.WaterDoubleJumpReadyFrame);   // no cooldown
            s.Step(Space, hold - 1).Step(Idle, 60);

            // Time-bounded: back to swimming, never a dry jump stalled under zero gravity.
            Assert.Equal(nameof(SwimmingState), s.State);
            Assert.DoesNotContain(nameof(JumpingState), s.States);
            return y0 - s.P.Body.Position.Y;
        }
        float tap = Rise(1), held = Rise(30);
        Assert.True(tap > 0f, "a tap pushes off");
        Assert.True(held > tap, $"holding pushes further (tap {tap}, held {held})");

        // No cooldown: a second push right after the first fires too.
        var s2 = new Swimmer(Pool(6), new Vector2(20 * T + 8f, 10 * T));
        s2.Step(new PlayerInput { Down = true }, 90).Step(Space, 1).Step(new PlayerInput { Down = true }, 40)
          .Step(Space, 1);
        Assert.Equal(nameof(WaterJumpState), s2.State);
        Assert.Equal(WaterJumpKind.FloorPush, s2.P.CurrentMoveVars.WaterJumpKind);
    }

    [Fact]
    public void WaterDoubleJump_RefiresOnlyOffItsCooldown_AndKeepsTheAirDoubleJump()
    {
        int cd = Frames(MovementConfig.Current.WaterDoubleJumpCooldown);
        var s = new Swimmer(Pool(14), new Vector2(20 * T + 8f, 12 * T));
        s.Step(Idle, 10).Step(Space, 1);
        Assert.Equal(nameof(WaterJumpState), s.State);
        Assert.Equal(WaterJumpKind.DoubleJump, s.P.CurrentMoveVars.WaterJumpKind);
        Assert.False(s.P.Abilities.HasDoubleJumped);

        s.Step(Idle, cd / 2).Step(Space, 1);
        Assert.NotEqual(nameof(WaterJumpState), s.State);     // still cooling down

        s.Step(Idle, cd).Step(Space, 1);
        Assert.Equal(nameof(WaterJumpState), s.State);         // ready again
        Assert.Equal(2, s.Count(nameof(WaterJumpState)));
    }

    [Fact]
    public void WadingBelowEntrySubmersion_JumpsLikeOnDryLand()
    {
        // A 1-deep channel of still water with one flowing cell on top at its left end:
        // standing at the edge of that cell grazes the water, shallower than swimming.
        var sb = new StringBuilder();
        for (int y = 0; y < 9; y++) sb.Append(new string('.', 40)).Append('\n');
        sb.Append("XXXXXXXXXX").Append(new string('.', 20)).Append("XXXXXXXXXX\n");
        sb.Append("XXXXXXXXXX").Append(new string('~', 20)).Append("XXXXXXXXXX\n");
        sb.Append(new string('X', 40)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());
        c.SetCellFluid(10, 9, Fluid.SourceCell);
        for (int i = 0; i < 400; i++) c.TickSprouts(Simulation.FixedDt);

        var s = new Swimmer(c, new Vector2(12 * T, 11 * T - SimRunner.StandRest));
        s.Step(Idle, 30);
        float sub = s.Fluid.Submersion;
        Assert.True(sub > 0f && sub < SwimmingState.EntrySubmersion, $"fixture must wade, sub={sub}");
        s.Step(Space, 5);
        Assert.Contains(nameof(JumpingState), s.States);
        Assert.DoesNotContain(nameof(WaterJumpState), s.States);
    }

    [Fact]
    public void ShiftDash_RunsItsFullCourseAlongTheLakebed_AndAimsDown()
    {
        int DashFrames(Swimmer s)
        {
            int n = 0;
            for (int i = s.States.Count - 1; i >= 0 && s.States[i] == nameof(DashState); i--) n++;
            return n;
        }

        // Mid-water reference dash.
        var open = new Swimmer(Pool(14), new Vector2(17 * T + 8f, 12 * T));
        open.Step(Idle, 10).Step(Dash, 1);
        Assert.Equal(nameof(DashState), open.State);
        while (open.State == nameof(DashState)) open.Step(Idle);
        int openFrames = CountRun(open.States, nameof(DashState));

        // Along the bed: the dash must not be cut short by the floor.
        var bed = new Swimmer(Pool(6), new Vector2(16 * T + 8f, 10 * T));
        bed.Step(new PlayerInput { Down = true }, 90);
        bed.Aim = new Vector2(1f, 0.2f);
        bed.Step(Dash, 1);
        Assert.Equal(nameof(DashState), bed.State);
        while (bed.State == nameof(DashState)) bed.Step(Idle);
        Assert.Equal(openFrames, CountRun(bed.States, nameof(DashState)));

        // Aimed down from mid-water: the burst goes down (no take-off clamp).
        var down = new Swimmer(Pool(14), new Vector2(20 * T + 8f, 10 * T));
        down.Aim = Vector2.Normalize(new Vector2(0.3f, 1f));
        down.Step(Idle, 10).Step(Dash, 1).Step(Idle, 3);
        Assert.Equal(nameof(DashState), down.State);
        Assert.True(down.P.Body.Velocity.Y > 0f, "a down-aimed water dash goes down");
    }

    private static int CountRun(List<string> states, string state)
    {
        int n = 0;
        foreach (var st in states) if (st == state) n++;
        return n;
    }

    [Fact]
    public void ShiftDash_InWater_WaitsOutItsCooldown()
    {
        int cd = Frames(MovementConfig.Current.WaterDashCooldown);
        var s = new Swimmer(Pool(14), new Vector2(17 * T + 8f, 12 * T));
        s.Step(Idle, 10).Step(Dash, 1);
        Assert.Equal(nameof(DashState), s.State);
        while (s.State == nameof(DashState)) s.Step(Idle);
        Assert.Equal(nameof(SwimmingState), s.State);

        s.Aim = new Vector2(-1f, 0f);
        s.Step(Dash, 1);
        Assert.NotEqual(nameof(DashState), s.State);    // still cooling down

        s.Step(Idle, cd).Step(Dash, 1);
        Assert.Equal(nameof(DashState), s.State);
    }

    [Fact]
    public void Swimming_IsSlowerThanMovingOnLand()
    {
        var water = new Swimmer(Pool(8), new Vector2(15 * T + 8f, 10 * T));
        water.Step(new PlayerInput { Right = true }, 90);

        var land = new Swimmer(Pool(8), new Vector2(3 * T, 6 * T - SimRunner.StandRest));
        land.Step(Idle, 5).Step(new PlayerInput { Right = true }, 60);

        Assert.True(water.P.Body.Velocity.X < land.P.Body.Velocity.X,
            $"swim {water.P.Body.Velocity.X} vs land {land.P.Body.Velocity.X}");
    }

    [Fact]
    public void LooseObjects_StillSinkInWater()
    {
        var c = Pool(8);
        var body = new PhysicsBody(Polygon.CreateRegular(4f, 6), new Vector2(20 * T, 8 * T));
        var list = new List<PhysicsBody> { body };
        float y0 = body.Position.Y;
        for (int i = 0; i < 60; i++)
        {
            FluidForces.Apply(list, c, Simulation.FixedDt, Simulation.Gravity);
            LaunchSystem.StepSwept(list, c, Simulation.FixedDt, Simulation.Gravity);
        }
        Assert.True(body.Position.Y > y0 + T, "a standard body is less buoyant than a swimmer");
    }

    [Fact]
    public void SwimmingWaterJumpsAndDashes_ReplayBitForBit_AcrossASnapshotRestore()
    {
        var sim = new Simulation(Pool(14), new Vector2(20 * T + 8f, 12 * T));
        int cdJump = Frames(MovementConfig.Current.WaterDoubleJumpCooldown);

        // Swim, water-jump, dash; snapshot while both cooldowns run; then press both
        // again before and after they expire, so a cooldown lost on restore diverges.
        PlayerInput At(int f) => new()
        {
            Right  = f % 90 < 40,
            Up     = f % 70 > 50,
            Space  = f % 23 < 2,
            Shift  = f % 46 < 2 && f > 15,
            MouseWorldPosition = sim.Player.Body.Position + new Vector2(50f, 20f),
        };

        const int K = 40, N = 40 + 160;
        for (int f = 0; f < K; f++) sim.Step(At(f));
        Assert.True(sim.Player.Abilities.WaterDoubleJumpReadyFrame > 0, "the script must have water-jumped");
        var snap = sim.Snapshot();

        var live = new List<string>();
        for (int f = K; f < N; f++) { sim.Step(At(f)); live.Add(Probe(sim)); }
        sim.Restore(snap);
        for (int f = K, i = 0; f < N; f++, i++)
        {
            sim.Step(At(f));
            Assert.True(live[i] == Probe(sim), $"diverged at frame {f}: {live[i]} vs {Probe(sim)}");
        }
    }

    private static string Probe(Simulation sim)
    {
        var p = sim.Player;
        return $"{BitConverter.SingleToInt32Bits(p.Body.Position.X)},{BitConverter.SingleToInt32Bits(p.Body.Position.Y)}," +
               $"{BitConverter.SingleToInt32Bits(p.Body.Velocity.X)},{BitConverter.SingleToInt32Bits(p.Body.Velocity.Y)}," +
               $"{p.CurrentStateName},{p.Abilities.WaterDoubleJumpReadyFrame},{p.Abilities.WaterDashReadyFrame},{p.Abilities.HasDashed}";
    }

    [Fact]
    public void FloorPush_DoesNotChainInMidWater_AndShallowSurfaceUsesDoubleJump()
    {
        // Part 1: pushing off the lakebed and pressing Space again 1+ tile off the bed
        // (still inside TryGetGround's ~22 px reach) must use cooldown-gated DoubleJump,
        // never chain a second free FloorPush.
        var s = new Swimmer(Pool(6), new Vector2(20 * T + 8f, 10 * T));
        s.Step(new PlayerInput { Down = true }, 90).Step(Idle, 5);
        s.Step(Space, 1);
        Assert.Equal(nameof(WaterJumpState), s.State);
        Assert.Equal(WaterJumpKind.FloorPush, s.P.CurrentMoveVars.WaterJumpKind);

        s.Step(Space, 4).Step(Idle, 7);
        Assert.Equal(nameof(SwimmingState), s.State);
        float bedGap = 12 * T - s.P.Body.Bounds.Bottom;
        Assert.True(bedGap > T, $"expected body 1+ tile off bed before retry, gap={bedGap}");

        s.Step(Space, 1);
        Assert.Equal(nameof(WaterJumpState), s.State);
        Assert.Equal(WaterJumpKind.DoubleJump, s.P.CurrentMoveVars.WaterJumpKind);
        Assert.True(s.P.Abilities.WaterDoubleJumpReadyFrame > s.P.Frame);

        s.Step(Idle, 10).Step(Space, 1);
        Assert.NotEqual(nameof(WaterJumpState), s.State);

        // Part 2: floating at the surface of a 3-tile pool (bed within TryGetGround reach
        // but well over 5 px below feet) must fire WaterDoubleJump with cooldown, not FloorPush.
        var shallow = new Swimmer(Pool(3), new Vector2(20 * T + 8f, 7 * T));
        shallow.Step(new PlayerInput { Up = true }, 120).Step(Idle, 120);
        Assert.Equal(nameof(SwimmingState), shallow.State);
        Assert.False(shallow.Fluid.HeadSubmerged);

        shallow.Step(Space, 1);
        Assert.Equal(nameof(WaterJumpState), shallow.State);
        Assert.Equal(WaterJumpKind.DoubleJump, shallow.P.CurrentMoveVars.WaterJumpKind);
        Assert.True(shallow.P.Abilities.WaterDoubleJumpReadyFrame > shallow.P.Frame);

        shallow.Step(Idle, 15).Step(Space, 1);
        Assert.NotEqual(nameof(WaterJumpState), shallow.State);
    }

    [Fact]
    public void SurfaceJumpTap_IsNotSlammedDownByIdleSurfaceDamping()
    {
        var s = new Swimmer(Pool(6), new Vector2(20 * T + 8f, 8 * T));
        s.Step(new PlayerInput { Up = true }, 180).Step(Idle, 180);
        Assert.Equal(nameof(SwimmingState), s.State);
        Assert.False(s.Fluid.HeadSubmerged);
        float y0 = s.P.Body.Position.Y;

        // 1-frame Space tap launches upward; on frame 2 SwimmingState resumes while still rising.
        s.Step(Space, 1);
        Assert.Equal(nameof(WaterJumpState), s.State);
        s.Step(Idle, 1);
        float vyBefore = s.P.Body.Velocity.Y;
        Assert.True(vyBefore < -50f, $"expected upward launch after tap, vy={vyBefore}");

        s.Step(Idle, 1);
        Assert.Equal(nameof(SwimmingState), s.State);
        float vyAfter = s.P.Body.Velocity.Y;
        Assert.True(vyAfter <= vyBefore * 0.80f,
            $"idle surface damping must not slam upward coast (vyBefore={vyBefore}, vyAfter={vyAfter})");

        float minY = s.P.Body.Position.Y;
        for (int i = 0; i < 20; i++)
        {
            s.Step(Idle, 1);
            if (s.P.Body.Position.Y < minY) minY = s.P.Body.Position.Y;
        }
        Assert.True(y0 - minY > 6.5f, $"surface tap should coast cleanly upward (rise={y0 - minY})");

        // Downward settling back onto the neutral waterline still damps cleanly.
        s.Step(Idle, 150);
        Assert.Equal(nameof(SwimmingState), s.State);
        Assert.False(s.Fluid.HeadSubmerged);
        Assert.True(MathF.Abs(s.P.Body.Velocity.Y) < 1f, $"expected settled idle float, vy={s.P.Body.Velocity.Y}");
    }

    [Fact]
    public void UnderwaterSteps_StaySwimming_NeverMantleOrStairClimb()
    {
        // 3-tile pool stepping up to 2 tiles deep (x=16..18) and 1 tile deep (x=19..25):
        // two consecutive 1-tile underwater risers with water directly above every tread.
        var sb = new StringBuilder();
        for (int y = 0; y < 6; y++) sb.Append(new string('.', 40)).Append('\n');
        sb.Append(new string('X', 10)).Append(new string('~', 22)).Append(new string('X', 8)).Append('\n');
        sb.Append(new string('X', 10)).Append(new string('~', 9)).Append(new string('X', 7)).Append(new string('~', 6)).Append(new string('X', 8)).Append('\n');
        sb.Append(new string('X', 10)).Append(new string('~', 6)).Append(new string('X', 10)).Append(new string('~', 6)).Append(new string('X', 8)).Append('\n');
        sb.Append(new string('X', 40)).Append('\n');
        var c = AsciiTerrain.FromAscii(sb.ToString());
        for (int i = 0; i < 40; i++) c.TickSprouts(Simulation.FixedDt);

        var s = new Swimmer(c, new Vector2(13 * T, 6.7f * T));
        s.Step(new PlayerInput { Right = true }, 150);

        Assert.All(s.States, st => Assert.Equal(nameof(SwimmingState), st));
        Assert.DoesNotContain(nameof(MantleState), s.States);
        Assert.DoesNotContain(nameof(StairClimbState), s.States);
        Assert.True(s.P.Body.Position.X > 16 * T, $"expected to swim across underwater step 1 into step 2, x={s.P.Body.Position.X}");
    }

    [Fact]
    public void SwimmingIntoDryBank_FromDeepWater_AutoMantlesOutOntoShore()
    {
        // 6-tile-deep pool with a 1-tile dry bank rising above the waterline (row 5 dry bank,
        // rows 6..11 water, row 12 deep lakebed — no ground underfoot at the surface).
        var sb = new StringBuilder();
        for (int y = 0; y < 5; y++) sb.Append(new string('.', 40)).Append('\n');
        sb.Append(new string('X', 14)).Append(new string('.', 12)).Append(new string('X', 14)).Append('\n');
        for (int y = 6; y < 12; y++)
            sb.Append(new string('X', 14)).Append(new string('~', 12)).Append(new string('X', 14)).Append('\n');
        sb.Append(new string('X', 40)).Append('\n');
        var raised = AsciiTerrain.FromAscii(sb.ToString());
        for (int i = 0; i < 40; i++) raised.TickSprouts(Simulation.FixedDt);

        var s = new Swimmer(raised, new Vector2(23 * T, 8 * T));
        s.Step(new PlayerInput { Up = true }, 120).Step(Idle, 120);
        Assert.Equal(nameof(SwimmingState), s.State);
        Assert.False(s.Fluid.HeadSubmerged);
        Assert.False(GroundChecker.TryFind(s.P.Body, s.C, PlayerCharacter.Radius, PlayerCharacter.Radius,
            GroundChecker.StandingProbeSlack, out _), "deep pool must have no ground underfoot");

        s.Step(new PlayerInput { Right = true }, 120).Step(Idle, 15);
        Assert.Contains(nameof(MantleState), s.States);
        Assert.Equal(nameof(StandingState), s.State);
        Assert.True(s.P.Body.Position.X > 26 * T, $"expected swimmer on raised dry bank, x={s.P.Body.Position.X}");
        Assert.True(s.P.Body.Bounds.Bottom <= 5 * T + 1f, $"expected feet atop bank row 5, bottom={s.P.Body.Bounds.Bottom}");

        // Flush-rim 6-tile-deep pool (bank top on water surface row 6) also auto-mantles cleanly.
        var flush = new Swimmer(Pool(6), new Vector2(23 * T, 8 * T));
        flush.Step(new PlayerInput { Up = true }, 120).Step(Idle, 120);
        flush.Step(new PlayerInput { Right = true }, 120).Step(Idle, 15);
        Assert.Contains(nameof(MantleState), flush.States);
        Assert.Equal(nameof(StandingState), flush.State);
        Assert.True(flush.P.Body.Position.X > 26 * T, $"expected swimmer on flush dry bank, x={flush.P.Body.Position.X}");
        Assert.True(flush.P.Body.Bounds.Bottom <= 6 * T + 1f, $"expected feet atop bank row 6, bottom={flush.P.Body.Bounds.Bottom}");
    }

    [Fact]
    public void WaterfallCliff_EntersWaterWallSlide_AndWallJumpsToSummit()
    {
        // Real 14-tile waterfall cliff from group_d_show Station 5 (waterfall column x=185,
        // stone cliff x=186..199 top row 29, catch pool rows 43..49).
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = false }, Stages.Get("group_d_show"));
        sim.Player.Body.Position = new Vector2(183f * T, 43.5f * T);
        sim.Player.Body.Velocity = Vector2.Zero;

        bool sawWaterWallSlide = false;
        int  wallJumps = 0;
        string prev = "";

        // Swim right into the cascade until we grip the wet cliff face in WaterWallSlideState.
        var holdRight = new PlayerInput { Right = true };
        for (int f = 0; f < 100 && !sawWaterWallSlide; f++)
        {
            sim.Step(holdRight);
            if (sim.Player.CurrentStateName == nameof(WaterWallSlideState)) sawWaterWallSlide = true;
        }
        Assert.True(sawWaterWallSlide, $"expected WaterWallSlideState on waterfall cliff, ended in {sim.Player.CurrentStateName}");
        Assert.Equal(AnimTag.WallSlide, sim.Player.CurrentState.AnimationTag);

        // Repeatedly wall-jump while holding Right into the waterfall cliff until cresting the summit (row 29).
        for (int f = 0; f < 300; f++)
        {
            bool pressJump = f % 18 < 6;
            sim.Step(new PlayerInput { Right = true, Space = pressJump });
            string cur = sim.Player.CurrentStateName;
            if (cur == nameof(WallJumpingState) && prev != nameof(WallJumpingState)) wallJumps++;
            prev = cur;
            if (sim.Player.Body.Position.X > 186.5f * T && sim.Player.Body.Bounds.Bottom <= 29f * T + 1f)
                break;
        }

        Assert.True(wallJumps >= 3, $"expected multiple wall-jumps up the 14-tile waterfall, got {wallJumps}");
        Assert.True(sim.Player.Body.Position.X > 186.5f * T && sim.Player.Body.Bounds.Bottom <= 29f * T + 1f,
            $"expected to crest waterfall cliff summit (x>186.5*T, bottom<=29*T), got x={sim.Player.Body.Position.X / T:F2}*T bottom={sim.Player.Body.Bounds.Bottom / T:F2}*T state={sim.Player.CurrentStateName}");
    }

    [Fact]
    public void WaterWallSlideAndWallJump_ReplayBitForBit_AcrossSnapshotRestore()
    {
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = false }, Stages.Get("group_d_show"));
        sim.Player.Body.Position = new Vector2(184.2f * T, 41f * T);
        sim.Player.Body.Velocity = Vector2.Zero;

        PlayerInput At(int f) => new()
        {
            Right = true,
            Space = f >= 20 && ((f - 20) % 20) < 5,
            Down  = f >= 10 && f < 18,
        };

        // Step into WaterWallSlideState, then snapshot mid-wet-wall-slide (holding SoftContactOwner).
        for (int f = 0; f < 16; f++) sim.Step(At(f));
        Assert.Equal(nameof(WaterWallSlideState), sim.Player.CurrentStateName);
        var snap = sim.Snapshot();

        var live = new List<string>();
        for (int f = 16; f < 110; f++)
        {
            sim.Step(At(f));
            live.Add(Probe(sim));
        }

        sim.Restore(snap);
        for (int f = 16, i = 0; f < 110; f++, i++)
        {
            sim.Step(At(f));
            Assert.True(live[i] == Probe(sim), $"diverged at frame {f}: {live[i]} vs {Probe(sim)}");
        }
    }
}
