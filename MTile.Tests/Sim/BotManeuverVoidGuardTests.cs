using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;

namespace MTile.Tests.Sim;

// VoidGuard (Net/Bot/VoidGuard.cs) and the island version of Apex built on it
// (ApexBot.CreateIsland, roster name "ApexIsland"): a bot on a stage with a kill plane
// stops at the rim and recovers from just off it; on a stage without one it is stock Apex.
public class BotManeuverVoidGuardTests
{
    private static Simulation Island()
        => new(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));

    // A slab of stone added to a stage: columns x0..x1 from row y0 down to y1.
    private static void Slab(Simulation sim, int x0, int x1, int y0, int y1)
    {
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                foreach (var c in sim.Chunks)
                    if (c.ChunkPos.X == x / Chunk.Size && c.ChunkPos.Y == y / Chunk.Size)
                    {
                        c.Tiles[x % Chunk.Size, y % Chunk.Size].IsSolid = true;
                        c.Tiles[x % Chunk.Size, y % Chunk.Size].Type    = TileType.Stone;
                    }
    }

    // Drives P2 with `want` every frame, optionally filtered by a VoidGuard; P1 is AFK.
    // Returns P2's void deaths.
    private static int Drive(Simulation sim, PlayerInput want, VoidGuard guard, int frames)
    {
        var p2 = sim.SecondaryPlayers[0].Player;
        var view = new BotView { Sim = sim, Self = p2, Target = sim.Player, Rng = new System.Random(1) };
        int voidKos = 0;
        sim.OnPlayerKo += (idx, pos) => { if (idx == 1 && pos.Y > sim.VoidY) voidKos++; };
        PlayerInput prev = default;
        for (int f = 0; f < frames; f++)
        {
            view.Frame = f; view.Me = p2.Body.Position; view.MyVel = p2.Body.Velocity;
            view.TargetPos = sim.Player.Body.Position; view.Previous = prev;
            var input = want;
            input.MouseWorldPosition = p2.Body.Position + new Vector2(want.Left ? -60f : 60f, 0f);
            guard?.Apply(view, ref input);
            sim.Step(default, input);
            prev = input;
        }
        return voidKos;
    }

    [Theory, InlineData(true), InlineData(false)]
    public void WalkingAtTheRim_StopsInsteadOfFallingOff(bool right)
    {
        var want = new PlayerInput { Left = !right, Right = right };
        // Without the guard the same input walks off and dies — the test has teeth.
        Assert.True(Drive(Island(), want, null, 900) > 0);

        var sim = Island(); var guard = new VoidGuard();
        Assert.Equal(0, Drive(sim, want, guard, 900));
        var p2 = sim.SecondaryPlayers[0].Player;
        Assert.True(p2.IsGrounded);
        Assert.True(guard.Stops > 0);
        Assert.Equal(0, sim.PlayerDeaths);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void JumpingAndDashingAtTheRim_StaysOnStage(bool right)
    {
        // Holding a direction while mashing the jump+dash chord toward the drop.
        var sim = Island(); var guard = new VoidGuard();
        var p2 = sim.SecondaryPlayers[0].Player;
        var view = new BotView { Sim = sim, Self = p2, Target = sim.Player, Rng = new System.Random(1) };
        PlayerInput prev = default;
        for (int f = 0; f < 1200; f++)
        {
            view.Frame = f; view.Me = p2.Body.Position; view.MyVel = p2.Body.Velocity;
            view.TargetPos = sim.Player.Body.Position; view.Previous = prev;
            var input = new PlayerInput { Left = !right, Right = right, Space = f % 20 < 8, Shift = f % 40 < 8,
                                          MouseWorldPosition = p2.Body.Position + new Vector2(right ? 80f : -80f, -20f) };
            guard.Apply(view, ref input);
            sim.Step(default, input);
            prev = input;
        }
        Assert.Equal(0, sim.PlayerDeaths);
    }

    [Theory, InlineData(1), InlineData(-1)]
    public void JustOffTheRim_RecoversToTheIsland(int side)
    {
        var sim = Island(); var guard = new VoidGuard();
        for (int i = 0; i < 30; i++) sim.Step(default, default);
        var p2 = sim.SecondaryPlayers[0].Player;
        // Find the rim on that side at standing height, then hang the body 3 tiles past it.
        int gy = (int)System.MathF.Floor(p2.Body.Position.Y / Chunk.TileSize) + 2;
        int gx = (int)System.MathF.Floor(p2.Body.Position.X / Chunk.TileSize);
        while (sim.Chunks.GetCellState(gx + side, gy) == TileState.Solid) gx += side;
        p2.Body.Position = new Vector2((gx + side * 3) * Chunk.TileSize + Chunk.TileSize * 0.5f, p2.Body.Position.Y);
        p2.Body.Velocity = Vector2.Zero;

        Assert.Equal(0, Drive(sim, default, guard, 420));
        Assert.Equal(0, sim.PlayerDeaths);
        Assert.True(p2.IsGrounded, "should be standing on the island again");
        Assert.True(guard.Recoveries > 0);
    }

    [Fact]
    public void Roster_ResolvesApexIsland_WithAVoidGuard()
    {
        var island = Assert.IsType<ApexBot>(BotRoster.Create("ApexIsland", 0, 42));
        Assert.NotNull(island.Void);
        Assert.Null(Assert.IsType<ApexBot>(BotRoster.Create("Apex", 0, 42)).Void);
    }

    [Fact]
    public void WithoutAVoid_ApexIslandPlaysExactlyLikeApex()
    {
        Simulation Plain() => new(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("duel_plain"));
        var a = Plain(); var b = Plain();
        var stock = BotRoster.Create("Apex", 0, 7); var island = BotRoster.Create("ApexIsland", 0, 7);
        var oppA = BotDuel.Brawler(-1, 3); var oppB = BotDuel.Brawler(-1, 3);
        for (int f = 0; f < 900; f++)
        {
            var ia = stock.Poll(a, f); var ib = island.Poll(b, f);
            Assert.Equal(ia, ib);
            a.Step(oppA.Poll(a, f), ia); b.Step(oppB.Poll(b, f), ib);
        }
        Assert.Equal(a.SecondaryPlayers[0].Player.Body.Position, b.SecondaryPlayers[0].Player.Body.Position);
    }

    [Fact]
    public void InternalFissure_PassiveWalkStops_DeliberateJumpCrossesSafely()
    {
        // Two 14-tile slabs separated by a 3-tile internal fissure over a kill plane.
        const int surfRow = 20;
        const float T = Chunk.TileSize;
        ChunkMap MakeFissured()
        {
            var m = new ChunkMap();
            for (int x = 10; x < 24; x++)
            for (int y = surfRow; y < surfRow + 5; y++)
                m.EditorSetCell(x, y, TileState.Solid, y == surfRow ? TileType.Dirt : TileType.Stone);
            for (int x = 27; x < 41; x++)
            for (int y = surfRow; y < surfRow + 5; y++)
                m.EditorSetCell(x, y, TileState.Solid, y == surfRow ? TileType.Dirt : TileType.Stone);
            return m;
        }
        Stage MakeStage() => new()
        {
            Name = "test_fissure",
            Versus = true,
            Terrain = MakeFissured,
            PlayerSpawn = new Vector2(34f * T, surfRow * T - 21f),
            SecondSpawn = new Vector2(16f * T, surfRow * T - 21f),
            VoidY = 55f * T,
            Populate = _ => { },
        };

        // 1. Passive walk right (no Space): stops at the fissure lip, 0 deaths!
        var simWalk = new Simulation(new GameConfig { SpawnSecondPlayer = true }, MakeStage());
        var gWalk = new VoidGuard();
        Assert.Equal(0, Drive(simWalk, new PlayerInput { Right = true }, gWalk, 360));
        Assert.True(gWalk.Stops > 0);
        Assert.True(simWalk.SecondaryPlayers[0].Player.Body.Position.X < 25f * T);

        // 2. Deliberate jump across the 3-tile fissure when approaching the lip: lands on far slab!
        var simJump = new Simulation(new GameConfig { SpawnSecondPlayer = true }, MakeStage());
        var gJump = new VoidGuard();
        var p2 = simJump.SecondaryPlayers[0].Player;
        var view = new BotView { Sim = simJump, Self = p2, Target = simJump.Player, Rng = new System.Random(1) };
        PlayerInput prev = default;
        int jumpHold = 0;
        for (int f = 0; f < 300; f++)
        {
            view.Frame = f; view.Me = p2.Body.Position; view.MyVel = p2.Body.Velocity;
            view.TargetPos = simJump.Player.Body.Position; view.Previous = prev;
            var input = new PlayerInput { Right = true, MouseWorldPosition = p2.Body.Position + new Vector2(60f, 0f) };
            if (p2.IsGrounded && gJump.HasJumpableGap(view, p2.Body.Bounds.Right, p2.Body.Bounds.Bottom, 1, out _, out _, out _))
                jumpHold = 13;
            if (jumpHold > 0) { input.Space = true; jumpHold--; }
            gJump.Apply(view, ref input);
            simJump.Step(default, input);
            prev = input;
        }
        Assert.Equal(0, simJump.PlayerDeaths);
        Assert.True(p2.IsGrounded && p2.Body.Position.X >= 27f * T,
            $"bot should jump across the 3-tile fissure onto the far slab (x={p2.Body.Position.X / T:F1})");
    }

    [Fact]
    public void MultiIsland_RecoversOntoNearbyReachableSatellite()
    {
        const int surfRow = 24;
        const float T = Chunk.TileSize;
        ChunkMap MakeMulti()
        {
            var m = new ChunkMap();
            // Main island: cols 40..70
            for (int x = 40; x <= 70; x++)
            for (int y = surfRow; y < surfRow + 6; y++)
                m.EditorSetCell(x, y, TileState.Solid, y == surfRow ? TileType.Dirt : TileType.Stone);
            // Satellite island: cols 86..96 (16-tile gap from main rim, 11 tiles wide, 2 rows lower)
            for (int x = 86; x <= 96; x++)
            for (int y = surfRow + 2; y < surfRow + 6; y++)
                m.EditorSetCell(x, y, TileState.Solid, y == surfRow + 2 ? TileType.Dirt : TileType.Stone);
            return m;
        }
        var stage = new Stage
        {
            Name = "test_satellite",
            Versus = true,
            Terrain = MakeMulti,
            PlayerSpawn = new Vector2(55f * T, surfRow * T - 21f),
            SecondSpawn = new Vector2(65f * T, surfRow * T - 21f),
            VoidY = 65f * T,
            Populate = _ => { },
        };

        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, stage);
        for (int i = 0; i < 20; i++) sim.Step(default, default);
        var p2 = sim.SecondaryPlayers[0].Player;
        // Knocked well past main island rim, closer to the satellite island!
        p2.Body.Position = new Vector2(82.5f * T, (surfRow + 1) * T);
        p2.Body.Velocity = new Vector2(45f, -20f);

        var guard = new VoidGuard();
        Assert.Equal(0, Drive(sim, default, guard, 360));
        Assert.Equal(0, sim.PlayerDeaths);
        Assert.True(p2.IsGrounded, "should land safely on the nearby satellite island");
        Assert.InRange(p2.Body.Position.X / T, 85f, 97f);
    }

    [Fact]
    public void RecoversOntoALowerIslet_IgnoringThePerchAboveIt()
    {
        // An upper perch at x=[120..131], y=28 directly above a lower islet at x=[124..139],
        // y=46, both off the island's right rim. Knocked past that rim near x=122, y=42,
        // VoidGuard must recover onto the lower recovery islet instead of stalling under the perch.
        const float T = Chunk.TileSize;
        var sim = Island();
        Slab(sim, 120, 131, 28, 32);
        Slab(sim, 124, 139, 46, 52);
        for (int i = 0; i < 20; i++) sim.Step(default, default);
        var p2 = sim.SecondaryPlayers[0].Player;
        p2.Body.Position = new Vector2(121.5f * T, 42f * T);
        p2.Body.Velocity = new Vector2(55f, 10f);

        var guard = new VoidGuard();
        Assert.Equal(0, Drive(sim, default, guard, 360));
        Assert.Equal(0, sim.PlayerDeaths);
        Assert.True(p2.IsGrounded, "should recover onto the lower islet");
        Assert.InRange(p2.Body.Position.X / T, 123f, 140f);
    }

    [Fact]
    public void RealFracturedIsland_ApexIslandCrossesInnerFissureWithoutSelfDeaths()
    {
        // Real `fractured_island`: P2 starts on Right Spawn Slab [93..111], P1 on Left Spawn Slab [48..66],
        // separated by two 4-tile inner fissures and the elevated Center Keystone [71..88].
        const float T = Chunk.TileSize;
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("fractured_island"));
        var apex = BotRoster.Create("ApexIsland", selfIndex: 0, seed: 7);
        int p2Deaths = 0;
        sim.OnPlayerKo += (idx, _) => { if (idx == 1) p2Deaths++; };

        float minXReached = float.MaxValue;
        for (int f = 0; f < 600; f++)
        {
            sim.Step(default, apex.Poll(sim, f));
            float x = sim.SecondaryPlayers[0].Player.Body.Position.X / T;
            if (x < minXReached) minXReached = x;
        }

        Assert.Equal(0, p2Deaths);
        Assert.True(minXReached < 89f, $"ApexIsland should cross the right inner fissure onto the center keystone (minX={minXReached:F1})");
    }
}
