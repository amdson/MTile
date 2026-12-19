using System;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

// Verifies movement-state-aware player hurtboxes (matching visual poses during standing,
// crouching, jumps, and shift-dash while leaving the physics polygon untouched) and the
// restored MouseTrail default. Named to match both `combat` and `movement` test groups.
public class CombatJumpDashHurtboxTests
{
    private static Simulation FlatSim(out Vector2 spawn)
    {
        var chunks = new ChunkMap();
        for (int x = -10; x <= 40; x++)
        for (int y = 10; y <= 14; y++)
            chunks.EditorSetCell(x, y, TileState.Solid, TileType.Stone);
        // Spawn comfortably above floor row 10 (y = 110) so the player settles cleanly into StandingState.
        spawn = new Vector2(120f, 80f);
        return new Simulation(chunks, spawn);
    }

    private static BoundingBox SingleHurtbox(PlayerCharacter p)
    {
        var world = new HurtboxWorld();
        p.PublishHurtboxes(world);
        Assert.Single(world.All);
        return world.All[0].Region;
    }

    [Fact]
    public void StandingHurtbox_CoversLegsWithoutChangingPhysicsBox()
    {
        var sim = FlatSim(out _);
        for (int i = 0; i < 40; i++) sim.Step(default);

        var p = sim.Player;
        Assert.Equal("StandingState", p.CurrentStateName);

        var phys = p.Body.Bounds;
        var hurt = SingleHurtbox(p);

        // Physics polygon stays unchanged (~11.6 x 19.2).
        Assert.InRange(phys.Width, 10f, 13f);
        Assert.InRange(phys.Height, 18f, 20.5f);

        // Standing hurtbox stays conservatively inside the visual torso/hips (slightly narrower
        // than Body.Bounds, extending modestly down into the hips).
        Assert.True(hurt.Bottom > phys.Bottom + 1.0f,
            $"Standing hurtbox bottom ({hurt.Bottom:F1}) should reach into the hips below physics bottom ({phys.Bottom:F1}).");
        Assert.InRange(hurt.Width, 10.5f, 11.7f);
        Assert.InRange(hurt.Height, 18.5f, 20.5f);
    }

    [Fact]
    public void CrouchedHurtbox_CompressesVerticallyAndLeansForward()
    {
        var sim = FlatSim(out _);
        for (int i = 0; i < 40; i++) sim.Step(default);
        var standHurt = SingleHurtbox(sim.Player);

        for (int i = 0; i < 30; i++)
            sim.Step(new PlayerInput { Down = true, MouseWorldPosition = sim.Player.Body.Position + new Vector2(50f, 0f) });

        var p = sim.Player;
        Assert.Equal("CrouchedState", p.CurrentStateName);
        var crouchHurt = SingleHurtbox(p);

        Assert.True(crouchHurt.Top > standHurt.Top + 8f,
            $"Crouched hurtbox top ({crouchHurt.Top:F1}) should drop well below standing top ({standHurt.Top:F1}).");
        Assert.InRange(crouchHurt.Width, 10.5f, 11.7f);
        Assert.InRange(crouchHurt.Height, 18.0f, 20.0f);
        Assert.True(crouchHurt.CenterX > p.Body.Position.X,
            $"Right-facing crouch hurtbox center ({crouchHurt.CenterX:F1}) should lean forward of body X ({p.Body.Position.X:F1}).");
    }

    [Fact]
    public void JumpHurtbox_ShiftsDownToMatchAirborneVisualPose()
    {
        var sim = FlatSim(out _);
        for (int i = 0; i < 40; i++) sim.Step(default);

        // Initiate a standing jump.
        for (int i = 0; i < 5; i++)
            sim.Step(new PlayerInput { Space = true, MouseWorldPosition = sim.Player.Body.Position + new Vector2(40f, 0f) });

        var p = sim.Player;
        Assert.Equal("JumpingState", p.CurrentStateName);

        var phys = p.Body.Bounds;
        var hurt = SingleHurtbox(p);

        // Airborne visual pose hangs lower than the physics box (jump.json com anchor)
        // while preserving near-body proportions without stretching.
        Assert.True(hurt.Top > phys.Top + 3f,
            $"Jump hurtbox top ({hurt.Top:F1}) should drop below empty air at physics top ({phys.Top:F1}).");
        Assert.True(hurt.Bottom > phys.Bottom + 4f,
            $"Jump hurtbox bottom ({hurt.Bottom:F1}) should extend down to match airborne torso/hips below physics bottom ({phys.Bottom:F1}).");
        Assert.True(hurt.CenterY > phys.CenterY + 3.5f,
            $"Jump hurtbox center Y ({hurt.CenterY:F1}) should sit below physics center Y ({phys.CenterY:F1}).");
        Assert.InRange(hurt.Width, 10.5f, 11.7f);
        Assert.InRange(hurt.Height, 18.5f, 21.0f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ShiftDashHurtbox_ShiftsForwardAlongDashFacingAndCompressesVertically(int dir)
    {
        var sim = FlatSim(out _);
        for (int i = 0; i < 40; i++) sim.Step(default);

        // Face dir, then trigger a Shift+Space dash toward dir.
        var aim = sim.Player.Body.Position + new Vector2(dir * 100f, -20f);
        sim.Step(new PlayerInput { Right = dir > 0, Left = dir < 0, MouseWorldPosition = aim });
        sim.Step(new PlayerInput { Shift = true, Space = true, MouseWorldPosition = aim });

        bool sawDash = false;
        BoundingBox peakHurt = default, peakPhys = default;
        Vector2 peakPos = default;
        for (int i = 0; i < 12; i++)
        {
            aim = sim.Player.Body.Position + new Vector2(dir * 100f, -10f);
            sim.Step(new PlayerInput { Shift = true, MouseWorldPosition = aim });
            if (sim.Player.CurrentStateName == "DashState")
            {
                sawDash = true;
                if (i == 6)
                {
                    peakHurt = SingleHurtbox(sim.Player);
                    peakPhys = sim.Player.Body.Bounds;
                    peakPos  = sim.Player.Body.Position;
                }
            }
        }

        Assert.True(sawDash, "Player should enter DashState from Shift+Space.");
        // Keep conservative near-body width (no excessive horizontal stretching).
        Assert.InRange(peakHurt.Width, 12.0f, 15.0f);

        float forwardShift = (peakHurt.CenterX - peakPos.X) * dir;
        Assert.True(forwardShift >= 2.5f,
            $"Dash hurtbox center should shift forward along facing ({dir}); got shift {forwardShift:F2} px.");

        float leadExtent = dir > 0 ? peakHurt.Right - peakPos.X : peakPos.X - peakHurt.Left;
        Assert.True(leadExtent >= 9.5f,
            $"Dash leading edge ({leadExtent:F1} px) should reach the forward-lunging torso/head ahead of physics box.");

        // Modestly compacted vertically without over-flattening.
        Assert.InRange(peakHurt.Height, 15.0f, 18.5f);
    }

    [Fact]
    public void ShiftDashHurtbox_ConnectsAtVisualLeadingEdgeAndMissesEmptyAirAbove()
    {
        var sim = FlatSim(out _);
        for (int i = 0; i < 40; i++) sim.Step(default);

        var aim = sim.Player.Body.Position + new Vector2(100f, -15f);
        sim.Step(new PlayerInput { Shift = true, Space = true, MouseWorldPosition = aim });
        for (int i = 0; i < 6; i++)
        {
            aim = sim.Player.Body.Position + new Vector2(100f, -10f);
            sim.Step(new PlayerInput { Shift = true, MouseWorldPosition = aim });
        }

        var p = sim.Player;
        Assert.Equal("DashState", p.CurrentStateName);

        var pos = p.Body.Position;
        var hurt = SingleHurtbox(p);

        // Leading edge of the dash dive (+8.5 px ahead of Body.Position.X, at visual torso Y = +8.5)
        // is OUTSIDE the old physics box (Right = +5.8, Bottom = +7.2) but INSIDE the new hurtbox.
        var leadProbe = new BoundingBox(pos.X + 7.5f, pos.Y + 7.5f, pos.X + 9.5f, pos.Y + 9.5f);
        Assert.False(HitboxWorld.Overlaps(leadProbe, p.Body.Bounds), "Probe sits outside the physics box.");
        Assert.True(HitboxWorld.Overlaps(leadProbe, hurt), "Probe at the visual forward dive must overlap the dash hurtbox.");

        // Empty air above the ducked dive (where physics box top sits at Y = -11..-6) must NOT overlap.
        var highAirProbe = new BoundingBox(pos.X - 3f, pos.Y - 11f, pos.X + 3f, pos.Y - 6f);
        Assert.True(HitboxWorld.Overlaps(highAirProbe, p.Body.Bounds), "High probe sits inside physics top.");
        Assert.False(HitboxWorld.Overlaps(highAirProbe, hurt), "Empty air above the horizontal dash dive must not be hittable.");
    }

    [Fact]
    public void HurtboxBounds_RollbackDeterministicDuringDash()
    {
        var sim = FlatSim(out _);
        for (int i = 0; i < 40; i++) sim.Step(default);

        var aim = sim.Player.Body.Position + new Vector2(100f, -15f);
        sim.Step(new PlayerInput { Shift = true, Space = true, MouseWorldPosition = aim });
        sim.Step(new PlayerInput { Shift = true, MouseWorldPosition = aim });

        var snap = sim.Snapshot();
        var input = new PlayerInput { Shift = true, MouseWorldPosition = aim };
        for (int i = 0; i < 5; i++) sim.Step(input);
        var boxA = sim.Player.HurtboxBounds();

        sim.Restore(snap);
        for (int i = 0; i < 5; i++) sim.Step(input);
        var boxB = sim.Player.HurtboxBounds();

        Assert.Equal(boxA, boxB);
    }

    [Fact]
    public void MouseTrail_DefaultAndShippedConfigEnabled()
    {
        Assert.True(new GameConfig().MouseTrail);
        var cfgPath = Path.Combine(AppContext.BaseDirectory, "configs", "game_config.json");
        if (File.Exists(cfgPath))
        {
            var opts = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            var loaded = JsonSerializer.Deserialize<GameConfig>(File.ReadAllText(cfgPath), opts);
            Assert.NotNull(loaded);
            Assert.True(loaded!.MouseTrail, "Shipped configs/game_config.json should have MouseTrail enabled.");
        }
    }
}
