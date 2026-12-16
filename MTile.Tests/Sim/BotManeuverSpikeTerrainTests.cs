using System;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sim.PlantTestArena;

namespace MTile.Tests.Sim;

// ThornRotBreachManeuver (Net/Bot/Maneuvers/ThornRotBreachManeuver.cs):
// verifies situational spike/thorn terrain destruction via raw PlayerInput:
// close-range rooting spike at wall/tower/void-bridge base, mid-range CrystalWave into
// structure base, clean material picker restoration, duplicate/pebble guards, and Apex integration.
public class BotManeuverSpikeTerrainTests(ITestOutputHelper output)
{
    private const float T = Chunk.TileSize;

    private static void BuildLoose(ChunkMap m, int x0, int y0, int x1, int y1, TileType type = TileType.Stone, byte owner = BlockOwnership.Player1)
    {
        for (int x = x0; x <= x1; x++)
        for (int y = y0; y <= y1; y++)
        {
            m.EditorSetCell(x, y, TileState.Solid, type);
            m.Ownership.Stamp(x, y, owner, m.TerrainFrame);
        }
    }

    private static int CountSolid(ChunkMap m, int x0, int y0, int x1, int y1)
    {
        int n = 0;
        for (int x = x0; x <= x1; x++)
        for (int y = y0; y <= y1; y++)
            if (m.IsSolidCell(x, y)) n++;
        return n;
    }

    [Fact]
    public void CloseRangeBuiltWall_PlacesRootingThornAtFoot_RotsWall_AndRestoresPicker()
    {
        var chunks = Terrain();
        // Player-built 2-thick x 6-tall Stone barricade between P1 (col 10) and P2 (col 22).
        BuildLoose(chunks, 17, FloorRow - 6, 18, FloorRow - 1, TileType.Stone);
        var sim = new Simulation(chunks, Spawn(10));
        var (p2, _) = sim.AddSecondaryPlayer(Spawn(21));
        for (int f = 0; f < 25; f++) sim.Step(default, default);

        var origMat = p2.ActiveBlockType;
        Assert.False(p2.SpikesSelected);

        var m = new ThornRotBreachManeuver { SmashWeakened = false };
        var bot = BotArena.Only(m);
        bool sawRooting = false, sawRot = false;
        int initialWall = CountSolid(sim.Chunks, 17, FloorRow - 6, 18, FloorRow - 1);

        // Run through placement + rooting + rot spread/destruction.
        for (int f = 0; f < 900; f++)
        {
            sim.Step(default, bot.Poll(sim, f));
            if (sim.Chunks.Rot.Roots.Count > 0) sawRooting = true;
            if (sim.Chunks.Rot.Count > 0) sawRot = true;
        }

        int remaining = CountSolid(sim.Chunks, 17, FloorRow - 6, 18, FloorRow - 1);
        output.WriteLine($"CloseWall: target={m.LastTarget} delivery={m.LastDelivery} placed={m.SpikesPlaced} spikeCell={m.LastSpikeCell} sawRooting={sawRooting} sawRot={sawRot} blocks {initialWall}->{remaining} spikesSel={p2.SpikesSelected} mat={p2.ActiveBlockType}");

        Assert.Equal(ThornRotBreachManeuver.TargetKind.Wall, m.LastTarget);
        Assert.True(m.LastDelivery is ThornRotBreachManeuver.Delivery.PlaceSpike or ThornRotBreachManeuver.Delivery.WalkAndPlace);
        Assert.True(m.SpikesPlaced >= 1, "should place a rooting spike at the foot of the wall");
        Assert.Equal(FloorRow - 1, m.LastSpikeCell.Y);   // planted at the foot so rot climbs UP!
        Assert.True(sawRooting && sawRot, "placed spike must root and infect the wall");
        Assert.True(remaining < initialWall - 4, $"rot should eat through the built wall ({remaining}/{initialWall} left)");
        Assert.False(p2.SpikesSelected, "must restore block picker off spikes");
        Assert.Equal(origMat, p2.ActiveBlockType);
    }

    [Fact]
    public void PerchedOpponentOnTower_PlantsAtBase_AndDestroysTower()
    {
        var chunks = Terrain();
        // Player-built 3-wide x 5-tall Dirt tower under P1 (cols 14..16, rows FloorRow-5..FloorRow-1).
        BuildLoose(chunks, 14, FloorRow - 5, 16, FloorRow - 1, TileType.Dirt);
        var sim = new Simulation(chunks, new Vector2(15.5f * T, (FloorRow - 5) * T - 21f));
        var (p2, _) = sim.AddSecondaryPlayer(Spawn(20));
        for (int f = 0; f < 30; f++) sim.Step(default, default);

        var m = new ThornRotBreachManeuver { SmashWeakened = false };
        var bot = BotArena.Only(m);
        int before = CountSolid(sim.Chunks, 14, FloorRow - 5, 16, FloorRow - 1);

        for (int f = 0; f < 650; f++)
            sim.Step(default, bot.Poll(sim, f));

        int after = CountSolid(sim.Chunks, 14, FloorRow - 5, 16, FloorRow - 1);
        output.WriteLine($"Tower: target={m.LastTarget} delivery={m.LastDelivery} placed={m.SpikesPlaced} spikeCell={m.LastSpikeCell} blocks {before}->{after}");

        Assert.Equal(ThornRotBreachManeuver.TargetKind.Tower, m.LastTarget);
        Assert.True(m.SpikesPlaced >= 1);
        Assert.True(after < before / 2, $"rot from the tower foot should collapse the Dirt tower ({after}/{before} left)");
        Assert.False(p2.SpikesSelected);
    }

    [Fact]
    public void MidRangeBuiltWall_LaunchesCrystalWave_CoatsBaseWithRootingThorns()
    {
        var chunks = Terrain();
        // Player-built Dirt wall 10 tiles to P2's left (outside BuildReach = 64 px!).
        BuildLoose(chunks, 14, FloorRow - 5, 15, FloorRow - 1, TileType.Dirt);
        var sim = new Simulation(chunks, Spawn(8));
        var (p2, _) = sim.AddSecondaryPlayer(Spawn(25));
        for (int f = 0; f < 25; f++) sim.Step(default, default);

        var m = new ThornRotBreachManeuver { SmashWeakened = false };
        var bot = BotArena.Only(m);
        bool sawCrystalBall = false, sawRot = false;
        var firstDelivery = ThornRotBreachManeuver.Delivery.None;
        int before = CountSolid(sim.Chunks, 14, FloorRow - 5, 15, FloorRow - 1);

        for (int f = 0; f < 600; f++)
        {
            sim.Step(default, bot.Poll(sim, f));
            if (firstDelivery == ThornRotBreachManeuver.Delivery.None && m.LastDelivery != ThornRotBreachManeuver.Delivery.None)
                firstDelivery = m.LastDelivery;
            if (sim.Entities.OfType<MassBall>().Any(b => b.Crystal)) sawCrystalBall = true;
            if (sim.Chunks.Rot.Count > 0) sawRot = true;
        }

        int after = CountSolid(sim.Chunks, 14, FloorRow - 5, 15, FloorRow - 1);
        output.WriteLine($"MidRangeWave: target={m.LastTarget} first={firstDelivery} last={m.LastDelivery} waves={m.WavesFired} sawBall={sawCrystalBall} sawRot={sawRot} blocks {before}->{after}");

        Assert.Equal(ThornRotBreachManeuver.Delivery.CrystalWave, firstDelivery);
        Assert.True(m.WavesFired >= 1 && sawCrystalBall, "should launch a CrystalWave at a mid-range wall");
        Assert.True(sawRot, "faded crystals at the wall base should plant rooting thorns that infect the wall");
        Assert.True(after < before, $"wall should be eroded by crystal-wave thorns ({after}/{before})");
        Assert.False(p2.SpikesSelected);
    }

    [Fact]
    public void VoidBridge_PlantsRootingThorn_AndEatsFreshBridgeOverVoid()
    {
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island"));
        var p = sim.Player.Body.Position;
        int rimCol = (int)MathF.Floor(p.X / T);
        int surfRow = (int)MathF.Floor(p.Y / T) + 2;
        while (sim.Chunks.GetCellState(rimCol, surfRow) != TileState.Solid) surfRow++;
        while (sim.Chunks.GetCellState(rimCol, surfRow - 1) == TileState.Solid) surfRow--;
        while (sim.Chunks.GetCellState(rimCol + 1, surfRow) == TileState.Solid) rimCol++;

        // Build a 6-tile fresh Dirt bridge extending past the right rim over open void!
        BuildLoose(sim.Chunks, rimCol + 1, surfRow, rimCol + 6, surfRow, TileType.Dirt);
        sim.Player.Body.Position = new Vector2((rimCol + 4.5f) * T, surfRow * T - 21f);
        sim.SecondaryPlayers[0].Player.Body.Position = new Vector2((rimCol - 2.5f) * T, surfRow * T - 21f);
        for (int f = 0; f < 25; f++) sim.Step(default, default);

        var m = new ThornRotBreachManeuver { SmashWeakened = false };
        var bot = BotArena.Only(m);
        int before = CountSolid(sim.Chunks, rimCol + 1, surfRow, rimCol + 6, surfRow);

        for (int f = 0; f < 550; f++)
            sim.Step(default, bot.Poll(sim, f));

        int after = CountSolid(sim.Chunks, rimCol + 1, surfRow, rimCol + 6, surfRow);
        output.WriteLine($"VoidBridge: target={m.LastTarget} delivery={m.LastDelivery} placed={m.SpikesPlaced} blocks {before}->{after}");

        Assert.Equal(ThornRotBreachManeuver.TargetKind.VoidBridge, m.LastTarget);
        Assert.True(m.SpikesPlaced >= 1);
        Assert.True(after < before, $"fresh void bridge should be rotted away ({after}/{before})");
    }

    [Fact]
    public void AlreadyThornedOrTrivialSandBump_DoesNotTrigger()
    {
        // Case 1: trivial 1-tile Sand bump — should not waste spikes!
        var chunks1 = Terrain();
        chunks1.EditorSetCell(18, FloorRow - 1, TileState.Solid, TileType.Sand);
        var sim1 = new Simulation(chunks1, Spawn(10));
        var (p2a, _) = sim1.AddSecondaryPlayer(Spawn(21));
        for (int f = 0; f < 25; f++) sim1.Step(default, default);
        var v1 = new BotView { Sim = sim1, Self = p2a, Target = sim1.Player, Me = p2a.Body.Position, TargetPos = sim1.Player.Body.Position };
        var m1 = new ThornRotBreachManeuver();
        Assert.Equal(0f, m1.Score(v1));

        // Case 2: tall loose wall that ALREADY has a rooting thorn placed at its foot -> Score == 0!
        var chunks2 = Terrain();
        BuildLoose(chunks2, 17, FloorRow - 5, 18, FloorRow - 1, TileType.Stone);
        chunks2.TryRequestSpike(19, FloorRow - 1, Teams.Player2, rooting: true);
        var sim2 = new Simulation(chunks2, Spawn(10));
        var (p2b, _) = sim2.AddSecondaryPlayer(Spawn(21));
        for (int f = 0; f < 25; f++) sim2.Step(default, default);
        var v2 = new BotView { Sim = sim2, Self = p2b, Target = sim2.Player, Me = p2b.Body.Position, TargetPos = sim2.Player.Body.Position };
        var m2 = new ThornRotBreachManeuver();
        Assert.Equal(0f, m2.Score(v2));
    }

    [Fact]
    public void Apex_DetectsBuiltWall_PlacesRootingThorn_AndDoesNotKnockOwnThornOff()
    {
        var chunks = Terrain();
        BuildLoose(chunks, 17, FloorRow - 6, 18, FloorRow - 1, TileType.Stone);
        var sim = new Simulation(chunks, Spawn(10));
        var (p2, _) = sim.AddSecondaryPlayer(Spawn(21));
        for (int f = 0; f < 25; f++) sim.Step(default, default);

        var apex = new ApexBot(seed: 7, selfIndex: 0);
        int before = CountSolid(sim.Chunks, 17, FloorRow - 6, 18, FloorRow - 1);
        bool sawRot = false;
        for (int f = 0; f < 360; f++)
        {
            sim.Step(default, apex.Poll(sim, f));
            if (sim.Chunks.Rot.Count > 0) sawRot = true;
        }
        int after = CountSolid(sim.Chunks, 17, FloorRow - 6, 18, FloorRow - 1);
        var tb = apex.Maneuvers.OfType<ThornRotBreachManeuver>().Single();
        output.WriteLine($"Apex ThornBreach: placed={tb.SpikesPlaced} waves={tb.WavesFired} smashes={tb.Smashes} sawRot={sawRot} wall {before}->{after} spikesSel={p2.SpikesSelected}");

        Assert.True(tb.SpikesPlaced > 0 || tb.WavesFired > 0, "Apex should deploy rooting thorns against the player-built Stone barricade");
        Assert.True(sawRot, "Apex should not knock off its own rooting thorn before it roots");
        Assert.True(after < before, "barricade should be damaged/rotted away");
        Assert.False(p2.SpikesSelected);
    }
}
