using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// A vault lifts the body clear of the floor for a few frames, so the raw ground probe
// misses — but it is footwork, and an attack out of it must be the GROUND variant
// (MovementState.GroundedForActions). A slash mid-vault used to come out as AirSlash1.
public class GroundedForActionsTests(ITestOutputHelper output)
{
    [Fact]
    public void SlashDuringVault_IsAGroundSlash()
    {
        // The one-block vault fixture from SimulationTests.
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOXXXXXXXXOOOO
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        var sim = new Simulation(terrain, new Vector2(12f, 3 * Chunk.TileSize - PlayerCharacter.Radius));
        var p = sim.Player;

        PlayerInput Run(bool click = false) => new()
        {
            Right = true, LeftClick = click,
            MouseWorldPosition = p.Body.Position + new Vector2(60f, 0f),
        };

        // Run in until the vault has the body off the probe.
        int f = 0;
        while (!(p.CurrentState is ParkourState && !p.IsGrounded) && f++ < 240) sim.Step(Run());
        Assert.True(p.CurrentState is ParkourState, $"never vaulted (state {p.CurrentStateName})");
        Assert.False(p.IsGrounded);

        // Tap LMB: the click intent is issued on release.
        sim.Step(Run(click: true));
        string action = p.CurrentActionName;
        for (int i = 0; i < 6 && action is "NullAction" or "ReadyAction"; i++)
        {
            sim.Step(Run());
            action = p.CurrentActionName;
        }
        output.WriteLine($"state {p.CurrentStateName}, action {action}");
        Assert.Equal(nameof(GroundSlash1), action);
    }

    [Fact]
    public void SameFrameDownAndClick_FiresCrouchSlash()
    {
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        var sim = new Simulation(terrain, new Vector2(120f, 3 * Chunk.TileSize - PlayerCharacter.Radius));
        var p = sim.Player;

        // Settle standing upright.
        for (int i = 0; i < 15; i++) sim.Step(new PlayerInput());
        Assert.IsType<StandingState>(p.CurrentState);

        // Press LMB while standing, then on the release frame press Down simultaneously:
        // Movement FSM enters CrouchedState on this frame, and CrouchSlash must read
        // CurrentMovement (not stale PreviousState(0)) and fire immediately.
        var aim = p.Body.Position + new Vector2(60f, 0f);
        sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aim });
        sim.Step(new PlayerInput { Down = true, LeftClick = false, MouseWorldPosition = aim });

        Assert.IsType<CrouchedState>(p.CurrentState);
        Assert.Equal(nameof(CrouchSlash), p.CurrentActionName);
    }

    [Fact]
    public void ReleasingDownOnClickFrame_FiresGroundSlashNotCrouchSlash()
    {
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        var sim = new Simulation(terrain, new Vector2(120f, 3 * Chunk.TileSize - PlayerCharacter.Radius));
        var p = sim.Player;

        // Settle into CrouchedState.
        for (int i = 0; i < 15; i++) sim.Step(new PlayerInput { Down = true });
        Assert.IsType<CrouchedState>(p.CurrentState);

        // Press LMB while crouched, then release Down + LMB on the same frame:
        // Movement FSM returns to StandingState, so GroundSlash1 must fire, not stale CrouchSlash.
        var aim = p.Body.Position + new Vector2(60f, 0f);
        sim.Step(new PlayerInput { Down = true, LeftClick = true, MouseWorldPosition = aim });
        sim.Step(new PlayerInput { Down = false, LeftClick = false, MouseWorldPosition = aim });

        Assert.IsType<StandingState>(p.CurrentState);
        Assert.Equal(nameof(GroundSlash1), p.CurrentActionName);
    }

    [Fact]
    public void SlashAtStepLip_WhereLegsHoldStanding_FiresGroundAndCrouchSlash_EvenAimingDown()
    {
        // A 1-tile step (not hangable, so DropdownState does not preempt CrouchedState):
        // standing right near the lip leaves the 2px-inset TryGetGround strip short while
        // C-space FloorEnvelope (ctx.Legs) still maintains StandingState. Floor is 3 tiles
        // thick so downward-aimed test slashes don't dig a pit beneath the step.
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        // Step lip is at x = 10 * TileSize, y = 2 * TileSize. Place body 2px inside the step
        // where the left edge overhangs the 1-tile drop: StandingState and CrouchedState both
        // stay grounded via ctx.Legs, so neutral click must fire GroundSlash1 and Down+click
        // (even aiming straight down!) must fire CrouchSlash.
        float lipX = 10 * Chunk.TileSize;
        float lipY = 2 * Chunk.TileSize - PlayerCharacter.Radius;
        var sim = new Simulation(terrain, new Vector2(lipX + 2f, lipY));
        var p = sim.Player;
        for (int i = 0; i < 10; i++) sim.Step(new PlayerInput());
        Assert.IsType<StandingState>(p.CurrentState);

        var aimDown = p.Body.Position + new Vector2(10f, 80f);
        sim.Step(new PlayerInput { LeftClick = true, MouseWorldPosition = aimDown });
        sim.Step(new PlayerInput { LeftClick = false, MouseWorldPosition = aimDown });
        Assert.Equal(nameof(GroundSlash1), p.CurrentActionName);

        // Let recovery finish, then hold Down + aim straight down + click -> must be CrouchSlash.
        for (int i = 0; i < 55; i++) sim.Step(new PlayerInput { Down = true });
        Assert.IsType<CrouchedState>(p.CurrentState);

        aimDown = p.Body.Position + new Vector2(10f, 80f);
        sim.Step(new PlayerInput { Down = true, LeftClick = true, MouseWorldPosition = aimDown });
        sim.Step(new PlayerInput { Down = true, LeftClick = false, MouseWorldPosition = aimDown });
        Assert.Equal(nameof(CrouchSlash), p.CurrentActionName);
    }

    [Fact]
    public void HoldingDownWhileLandingAndClicking_FiresCrouchSlashImmediately()
    {
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        var sim = new Simulation(terrain, new Vector2(120f, 3 * Chunk.TileSize - PlayerCharacter.Radius - 28f));
        var p = sim.Player;

        // Fall while holding Down until the exact frame CrouchedState engages on landing.
        int f = 0;
        while (p.CurrentState is not CrouchedState && f++ < 60)
            sim.Step(new PlayerInput { Down = true, LeftClick = f > 4 });
        Assert.IsType<CrouchedState>(p.CurrentState);

        // Release LMB while still holding Down -> must fire CrouchSlash, never GroundSlash1/AirSlash1.
        var aim = p.Body.Position + new Vector2(60f, 20f);
        sim.Step(new PlayerInput { Down = true, LeftClick = true, MouseWorldPosition = aim });
        sim.Step(new PlayerInput { Down = true, LeftClick = false, MouseWorldPosition = aim });
        Assert.Equal(nameof(CrouchSlash), p.CurrentActionName);
    }

    [Fact]
    public void SlashDuringJumpTakeoff_IsAirSlashNotGroundSlash()
    {
        var terrain = SimTerrain.FromAscii(@"
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            OOOOOOOOOOOOOOOOOOOO
            XXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);
        var sim = new Simulation(terrain, new Vector2(120f, 3 * Chunk.TileSize - PlayerCharacter.Radius));
        var p = sim.Player;
        for (int i = 0; i < 15; i++) sim.Step(new PlayerInput());
        Assert.IsType<StandingState>(p.CurrentState);

        // Jump + press LMB on frame 1, release LMB on frame 2 while still inside the 21.8px ground slab.
        var aim = p.Body.Position + new Vector2(60f, 0f);
        sim.Step(new PlayerInput { Space = true, LeftClick = true, MouseWorldPosition = aim });
        sim.Step(new PlayerInput { Space = true, LeftClick = false, MouseWorldPosition = aim });
        Assert.True(p.CurrentState is JumpingState or RunningJumpState, $"expected jump state, got {p.CurrentStateName}");
        Assert.Equal(nameof(AirSlash1), p.CurrentActionName);
    }
}
