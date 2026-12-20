using System;
using System.Linq;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// UpSwipeAction / BackSwipeAction (Character/Action/SwipeActions.cs) — the stab gesture's
// up and back variants. Behaviour only, no tuning numbers:
//   1. Routing: a swipe straight up picks the up-swipe (ground and air) and no stab fires;
//      a level forward ground swipe still stabs; a grounded swipe behind Facing picks the
//      back-swipe, which turns the character round and keeps them turned while the old
//      direction is still held.
//   2. The up-swipe hits a target above the attacker and launches it upward.
//   3. The back-swipe's close sweet spot takes more HP than its far hit.
public class CombatSwipeStrikeTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;
    private const float R  = PlayerCharacter.Radius;

    private static int FloorRows => (int)MathF.Ceiling(200f / Chunk.TileSize);
    private static float FloorTop => FloorRows * Chunk.TileSize;

    private static ChunkMap FlatGround()
    {
        string open = new string('O', 40), solid = new string('X', 40);
        return SimTerrain.FromAscii(string.Join("\n", Enumerable.Repeat(open, FloorRows).Append(solid)),
                                    originTileX: 0, originTileY: 0);
    }

    private static ChunkMap Shaft()
    {
        string open = new string('O', 28), solid = new string('X', 28);
        int rows = (int)MathF.Ceiling(600f / Chunk.TileSize);
        return SimTerrain.FromAscii(string.Join("\n", Enumerable.Repeat(open, rows).Append(solid)),
                                    originTileX: 0, originTileY: 0);
    }

    private static Vector2 GroundStart(float x = 240f)
        => new(x, FloorTop - R - MovementConfig.Current.FoldHoverOffset);

    // The stab gesture: a long hold with the cursor swiped from `press` to `release`.
    private static InputScript Swipe(Vector2 press, Vector2 release, bool holdRight = false) => new InputScript()
        .For(2,  new PlayerInput { MouseWorldPosition = press })
        .For(1,  new PlayerInput { LeftClick = true, MouseWorldPosition = press, Right = holdRight })
        .For(16, new PlayerInput { LeftClick = true, MouseWorldPosition = release, Right = holdRight })
        .Forever(new PlayerInput { MouseWorldPosition = release, Right = holdRight });

    private static string[] Actions(ChunkMap terrain, Vector2 start, InputScript script, int frames = 60)
    {
        var seen = new System.Collections.Generic.List<string>();
        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = terrain, Frames = frames, Dt = Dt, Gravity = new Vector2(0f, 600f),
            Players = new[] { new SimPlayer { StartPosition = start, Script = script } },
        }, onFrame: (f, ps) => seen.Add(ps[0].CurrentActionName));
        return seen.ToArray();
    }

    [Fact]
    public void GroundUpSwipe_SelectsUpSwipe_NotStab()
    {
        var s = GroundStart();
        var a = Actions(FlatGround(), s, Swipe(s + new Vector2(0f, -40f), s + new Vector2(5f, -400f)));
        Assert.Contains(nameof(UpSwipeAction), a);
        Assert.DoesNotContain(nameof(StabAction), a);
    }

    [Fact]
    public void AirUpSwipe_SelectsUpSwipe_NotStab()
    {
        var s = new Vector2(200f, 300f);
        var a = Actions(Shaft(), s, Swipe(s + new Vector2(0f, -40f), s + new Vector2(5f, -400f)), frames: 45);
        Assert.Contains(nameof(UpSwipeAction), a);
        Assert.DoesNotContain(nameof(StabAction), a);
    }

    [Fact]
    public void GroundForwardSwipe_StillStabs()
    {
        var s = GroundStart();
        var a = Actions(FlatGround(), s, Swipe(s + new Vector2(40f, 0f), s + new Vector2(400f, -10f)));
        Assert.Contains(nameof(StabAction), a);
        Assert.DoesNotContain(nameof(UpSwipeAction), a);
        Assert.DoesNotContain(nameof(BackSwipeAction), a);
    }

    [Fact]
    public void GroundBackSwipe_TurnsAround_AndStaysTurned()
    {
        // Facing defaults right; Right is held the whole time, which on the ground would
        // normally pin Facing right every frame — the back-swipe must still turn and hold.
        var s = GroundStart();
        int facingBefore = 0, facingDuring = 0, framesIn = 0;
        bool sawStab = false;
        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = FlatGround(), Frames = 60, Dt = Dt, Gravity = new Vector2(0f, 600f),
            Players = new[] { new SimPlayer { StartPosition = s,
                Script = Swipe(s + new Vector2(-40f, 0f), s + new Vector2(-400f, -10f), holdRight: true) } },
        }, onFrame: (f, ps) =>
        {
            var p = ps[0];
            if (p.CurrentActionName == nameof(StabAction)) sawStab = true;
            if (p.CurrentActionName != nameof(BackSwipeAction)) { if (framesIn == 0) facingBefore = p.Facing; return; }
            framesIn++;
            if (framesIn == 1) facingDuring = p.Facing;
            Assert.Equal(facingDuring, p.Facing);   // locked for the whole move
        });
        Assert.True(framesIn > 0, "a grounded swipe behind Facing should fire BackSwipeAction");
        Assert.False(sawStab, "the back-swipe replaces the clamped backward ground stab");
        Assert.Equal(1, facingBefore);
        Assert.Equal(-1, facingDuring);
    }

    // Returns (HP lost by the victim, its most negative (upward) velocity seen).
    private (float hpLost, float minVy) Strike(ChunkMap terrain, Vector2 attacker, InputScript script,
                                               Vector2 victimStart, int frames = 70)
    {
        float hp0 = float.NaN, hpMin = float.MaxValue, minVy = 0f;
        string hitBy = null;
        SimRunner.RunMulti(new SimConfigMulti
        {
            Terrain = terrain, Frames = frames, Dt = Dt, Gravity = new Vector2(0f, 600f),
            Players = new[]
            {
                new SimPlayer { StartPosition = attacker, Script = script },
                new SimPlayer { StartPosition = victimStart, Faction = Faction.Neutral,
                                Script = InputScript.Always(default) },
            },
        }, onFrame: (f, ps) =>
        {
            if (float.IsNaN(hp0)) hp0 = ps[1].Health;
            if (ps[1].Health < hpMin && hitBy == null && ps[1].Health < hp0) hitBy = ps[0].CurrentActionName;
            hpMin = MathF.Min(hpMin, ps[1].Health);
            if (hitBy != null) minVy = MathF.Min(minVy, ps[1].Body.Velocity.Y);
        });
        output.WriteLine($"victim {victimStart - attacker}: hpLost={hp0 - hpMin} minVy={minVy} hitBy={hitBy}");
        if (hitBy != null) Assert.True(hitBy is nameof(UpSwipeAction) or nameof(BackSwipeAction), $"hit by {hitBy}");
        return (hp0 - hpMin, minVy);
    }

    [Fact]
    public void UpSwipe_HitsTargetAbove_AndLaunchesItUp()
    {
        // A free-falling victim dropped from well above: the up-swipe snaps ~30 frames after
        // the gesture starts (17f hold + 12f startup), by which time the victim has fallen
        // ~80 px into the box over the attacker's head.
        var s = GroundStart();
        var script = Swipe(s + new Vector2(0f, -40f), s + new Vector2(5f, -400f));
        var (hp, minVy) = Strike(FlatGround(), s, script, s + new Vector2(0f, -(80f + 2.2f * R)));
        Assert.True(hp > 0f, "the up-swipe should hit a target above the attacker");
        Assert.True(minVy < -100f, $"the victim should be launched upward (min vy {minVy})");
    }

    [Fact]
    public void BackSwipe_CloseSweetSpot_HitsHarderThanFarHit()
    {
        var s = GroundStart();
        var script = Swipe(s + new Vector2(-40f, 0f), s + new Vector2(-400f, -10f));
        var close = Strike(FlatGround(), s, script, GroundStart(s.X - 1.2f * R));
        var far   = Strike(FlatGround(), s, script, GroundStart(s.X - 3.3f * R));
        Assert.True(far.hpLost > 0f, "a victim at slash range behind should be hit");
        Assert.True(close.hpLost > far.hpLost,
            $"the close sweet spot ({close.hpLost}) should take more HP than the far hit ({far.hpLost})");
    }
}
