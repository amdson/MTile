using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// What happens around a block grab's press, in the real Simulation: the wait after a thrown
// clod (and the hit that ends it), a press held through that wait, and a grab pressed in open
// air whose cursor is then swept onto a block. Waits and lags are read from the config and
// FrameData, never written here: they are tuned by feel.
public class BlockGrabFlowTests(ITestOutputHelper output)
{
    private const int FloorRow = 14;
    private static float FloorY => FloorRow * Chunk.TileSize;

    private static ChunkMap Ground() => SimTerrain.FromAscii(string.Join("\n",
        Enumerable.Repeat(new string('O', 60), FloorRow).Concat(Enumerable.Repeat(new string('X', 60), 5))));

    private static Simulation Sim(float? opponentDx = null)
    {
        var start = new Vector2(300f, FloorY - PlayerCharacter.Radius);
        var sim = new Simulation(Ground(), start, s =>
        {
            if (opponentDx is { } dx) s.AddSecondaryPlayer(start + new Vector2(dx, 0f));
        });
        for (int f = 0; f < 60; f++) sim.Step(default(PlayerInput));
        return sim;
    }

    private static PlayerCharacter Me(Simulation sim) => sim.Player;
    private static Vector2 InAir(Simulation sim)   => new(Me(sim).Body.Position.X + 26f, FloorY - 34f);
    private static Vector2 OnBlock(Simulation sim) => new(Me(sim).Body.Position.X + 26f, FloorY + 5f);
    private static PlayerInput Hold(Vector2 at) => new() { Shift = true, LeftClick = true, MouseWorldPosition = at };
    private static int Ready(Simulation sim) => Me(sim).Abilities.Condition.BlockGrabReadyFrame;

    // Press on the ground, yank up, and run until the clod leaves the hand.
    private static void ThrowClod(Simulation sim)
    {
        var site = OnBlock(sim);
        for (int f = 0; f < 12; f++) sim.Step(Hold(site));
        for (int f = 0; f < 60 && Ready(sim) <= Me(sim).Frame; f++) sim.Step(Hold(site - new Vector2(0f, 95f)));
        Assert.True(sim.Entities.Any(e => e is LobbedAreaProjectile), "setup: the yank should have thrown a clod");
        Assert.True(Ready(sim) > Me(sim).Frame, "throwing a clod should start the wait");
    }

    [Fact]
    public void AfterAThrow_TheNextBlockGrabWaits_AndAHeldPressStartsItThen()
    {
        var sim = Sim();
        ThrowClod(sim);
        int thrown = Me(sim).Frame, ready = Ready(sim);
        var fresh = OnBlock(sim) - new Vector2(52f, 0f);      // the other side: the throw dug out the first site
        for (int f = 0; f < 3; f++) sim.Step(new PlayerInput { MouseWorldPosition = fresh });
        int started = -1;
        for (int f = 0; f < 120 && started < 0; f++)
        {
            sim.Step(Hold(fresh));
            Assert.False(Me(sim).CurrentAction is GrabAction, "a press on a block must not turn into a body grab while it waits");
            if (Me(sim).CurrentAction is BlockGrabAction) started = Me(sim).Frame;
        }
        output.WriteLine($"thrown @{thrown}, ready @{ready}, next grab @{started}");
        Assert.InRange(started, ready, ready + 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AClodThatHits_EndsTheWait_OneOnAShieldDoesNot(bool shielded)
    {
        var sim = Sim(opponentDx: 120f);
        var foe = sim.SecondaryPlayers[0].Player;
        var guard = new PlayerInput { Shift = shielded, MouseWorldPosition = Me(sim).Body.Position };
        // Face the thrower, then raise the shield long enough ago that it isn't a parry.
        for (int f = 0; f < 4; f++) sim.Step(default(PlayerInput), new PlayerInput { Left = true, MouseWorldPosition = Me(sim).Body.Position });
        for (int f = 0; f < 30; f++) sim.Step(default(PlayerInput), guard);
        const int hitId = 9001;
        sim.SpawnEntity(LobbedAreaProjectile.MakeAutoThrown(foe.Body.Position - new Vector2(60f, 0f),
            new Vector2(400f, -20f), 3, TileType.Dirt, hitId, Me(sim).Faction, throwerId: Me(sim).Id));
        Me(sim).OnClodThrown(hitId);
        float hp = foe.Health;
        int resolvedAt = -1;
        for (int f = 0; f < 25 && resolvedAt < 0; f++)
        {
            sim.Step(default(PlayerInput), guard);
            if (foe.Health < hp) resolvedAt = Me(sim).Frame;
        }
        Assert.True(resolvedAt > 0, "setup: the clod should have reached them");
        sim.Step(default(PlayerInput), guard);
        output.WriteLine($"shielded={shielded}: met @{resolvedAt}, guard up={foe.Combat.GuardActive}, ready @{Ready(sim)}, now @{Me(sim).Frame}");
        Assert.Equal(shielded, foe.Combat.LastBlockFrame > 0);
        Assert.Equal(!shielded, Ready(sim) <= Me(sim).Frame);
    }

    [Fact]
    public void AGrabPressedInAir_SweptOntoABlock_BecomesABlockGrab()
    {
        var sim = Sim();
        sim.Step(Hold(InAir(sim)));
        Assert.True(Me(sim).CurrentAction is GrabAction, "setup: a press in open air is a body grab");
        sim.Step(Hold(InAir(sim)));
        sim.Step(Hold(OnBlock(sim)));
        Assert.True(Me(sim).CurrentAction is BlockGrabAction, $"was {Me(sim).CurrentActionName}");
        for (int f = 0; f < 10; f++) sim.Step(Hold(OnBlock(sim)));
        for (int f = 0; f < 40; f++) sim.Step(Hold(OnBlock(sim) - new Vector2(0f, 95f)));
        Assert.True(Me(sim).Abilities.Condition.ThrownClodHitId != 0, "and it should throw a clod like any other");
    }

    // Aimed at somebody in reach, with the cursor crossing the floor on the way: still the grab.
    [Fact]
    public void AGrabWithSomeoneInReach_IsStillAGrab_WhenTheCursorCrossesABlock()
    {
        var sim = Sim(opponentDx: 24f);
        var foe = sim.SecondaryPlayers[0].Player;
        var onBlock = new Vector2(foe.Body.Position.X + 4f, FloorY + 3f);
        for (int f = 0; f < 4; f++) sim.Step(new PlayerInput { Right = true, MouseWorldPosition = foe.Body.Position });
        sim.Step(Hold(foe.Body.Position));
        Assert.True(Me(sim).CurrentAction is GrabAction, "setup");
        bool held = false;
        for (int f = 0; f < 14; f++)
        {
            sim.Step(Hold(onBlock));
            Assert.False(Me(sim).CurrentAction is BlockGrabAction, $"frame {f}: turned into a block grab with someone in reach");
            held |= foe.Combat.GrabbedActive;
        }
        Assert.True(held, "the grab should have caught them");
    }

    [Fact]
    public void AMissedGrab_ThatTurnsToABlock_AndTakesNothing_StillOwesTheMissLag()
    {
        var sim = Sim();
        sim.Step(Hold(InAir(sim)));
        sim.Step(Hold(OnBlock(sim)));
        Assert.True(Me(sim).CurrentAction is BlockGrabAction, "setup");
        sim.Step(new PlayerInput { MouseWorldPosition = OnBlock(sim) });
        var c = Me(sim).Abilities.Condition;
        int owed = SimFrames.FromSeconds(FrameData.GrabAction.EndLag, Simulation.FixedDt);
        Assert.True(c.RecoveryActive && c.RecoveryExpireFrame - Me(sim).Frame >= owed - 1,
                    $"owes {c.RecoveryExpireFrame - Me(sim).Frame}f, a missed grab owes {owed}f");
    }
}
