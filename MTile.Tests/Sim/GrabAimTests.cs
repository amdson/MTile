using System;
using Microsoft.Xna.Framework;
using MTile.Net;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests;

// The grab's latch box follows the cursor angle (todo: "make grab box location move with
// mouse angle"): its centre sits a fixed distance along the aim, hemisphere-clamped to the
// facing side like the slash/stab aim. These pin the RULE, not the reach numbers:
//   - a victim up-and-ahead (out of the straight-ahead box) is latched when aimed at,
//     and not when the grab is aimed straight ahead;
//   - straight-ahead aim still latches a level victim;
//   - a cursor behind the grabber never makes the grab reach backwards.
public class GrabAimTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 60f;

    // Floor at row 8; a 2-tile ledge (rows 6-7) from column 8 to 13, so a victim standing
    // on it sits 2 tiles above the attacker (just out of the straight-ahead box) and ahead.
    private static ChunkMap LedgeTerrain() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOXXXXXXOOOOOOOOOOOOOO
        OOOOOOOOXXXXXXOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static ChunkMap FlatGround() => SimTerrain.FromAscii(@"
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        OOOOOOOOOOOOOOOOOOOOOOOOOOOO
        XXXXXXXXXXXXXXXXXXXXXXXXXXXX", originTileX: 0, originTileY: 0);

    private static readonly float FloorRestY = 8f * Chunk.TileSize - PlayerCharacter.Radius;
    private static readonly float LedgeRestY = 6f * Chunk.TileSize - PlayerCharacter.Radius;
    private static readonly Vector2 Attacker   = new(70f, FloorRestY);
    private static readonly Vector2 LedgeVictim = new(95f, LedgeRestY);

    private static InputScript GrabAt(Vector2 cursor) => new InputScript()
        .For(10, new PlayerInput { MouseWorldPosition = cursor })
        .Forever(new PlayerInput { Shift = true, LeftClick = true, MouseWorldPosition = cursor });

    private static bool Latches(ChunkMap terrain, Vector2 attacker, Vector2 victim, Func<Vector2, Vector2> cursorFor)
    {
        bool grabbed = false, grabFired = false;
        var cfg = new SimConfigMulti
        {
            Terrain = terrain, Frames = 50, Dt = Dt, Gravity = new Vector2(0f, 600f),
            Players = new[]
            {
                new SimPlayer { StartPosition = attacker, Script = GrabAt(cursorFor(victim)) },
                new SimPlayer { StartPosition = victim, Script = InputScript.Always(default), Faction = Faction.Neutral },
            },
        };
        SimRunner.RunMulti(cfg, onFrame: (f, ps) =>
        {
            if (ps[0].CurrentActionName == nameof(GrabAction)) grabFired = true;
            if (ps[1].Combat.GrabbedActive) grabbed = true;
        });
        Assert.True(grabFired, "the grab should fire (latch or whiff)");
        return grabbed;
    }

    [Fact]
    public void Grab_AimedAtVictimAbove_Latches()
    {
        bool got = Latches(LedgeTerrain(), Attacker, LedgeVictim, v => v);
        Assert.True(got, "aiming up at a victim above-ahead should latch it");
    }

    [Fact]
    public void Grab_AimedStraightAhead_MissesVictimAbove()
    {
        bool got = Latches(LedgeTerrain(), Attacker, LedgeVictim, _ => new Vector2(240f, FloorRestY));
        Assert.False(got, "a grab aimed straight ahead must not catch a victim a ledge above");
    }

    [Fact]
    public void Grab_AimedStraightAhead_StillLatchesLevelVictim()
    {
        float y = 2f * Chunk.TileSize - PlayerCharacter.Radius;
        bool got = Latches(FlatGround(), new Vector2(70f, y), new Vector2(95f, y), _ => new Vector2(220f, y));
        Assert.True(got, "the straight-ahead grab is unchanged");
    }

    [Fact]
    public void Grab_AimedUpAtLevelVictim_Misses()
    {
        // Same level victim, cursor straight up: the box rides up off the victim.
        float y = 2f * Chunk.TileSize - PlayerCharacter.Radius;
        bool got = Latches(FlatGround(), new Vector2(70f, y), new Vector2(95f, y), _ => new Vector2(70f, y - 200f));
        Assert.False(got, "aiming away from a level victim should whiff");
    }

    [Fact]
    public void Grab_CursorBehind_NeverReachesBackwards()
    {
        // Victim behind (facing defaults right), cursor on it: the hemisphere clamp keeps
        // the box on the facing side, so the grab whiffs instead of catching backwards.
        float y = 2f * Chunk.TileSize - PlayerCharacter.Radius;
        bool got = Latches(FlatGround(), new Vector2(95f, y), new Vector2(70f, y), v => v);
        Assert.False(got, "a cursor behind the grabber must not make the grab reach behind");
    }

    // The latch geometry rule itself: the box centre moves along the clamped aim.
    [Fact]
    public void LatchRegion_FollowsAim_HemisphereClamped()
    {
        var me = new Vector2(100f, 100f);
        var ahead = GrabAction.LatchRegion(me, me + new Vector2(50f, 0f), 1);
        var up    = GrabAction.LatchRegion(me, me + new Vector2(0f, -50f), 1);
        var back  = GrabAction.LatchRegion(me, me + new Vector2(-50f, -50f), 1);
        Assert.True(ahead.CenterX > me.X && MathF.Abs(ahead.CenterY - me.Y) < 1e-3f);
        Assert.True(up.CenterY < me.Y && MathF.Abs(up.CenterX - me.X) < 1e-3f);
        Assert.True(back.CenterX >= me.X - 1e-3f, "an aim behind is clamped to the facing side");
        Assert.Equal(ahead.Width, up.Width, 3);
        Assert.Equal(ahead.Height, up.Height, 3);
    }

    // The bot's aim picker finds an aim that really overlaps a target inside its reach,
    // including diagonal ones that aiming straight at the target would miss.
    [Fact]
    public void GrabManeuver_AimFor_LandsTheBoxOnTheTarget()
    {
        var me = new Vector2(100f, 100f);
        foreach (var off in new[] { new Vector2(32f, 20f), new Vector2(32f, -20f), new Vector2(34f, 0f),
                                    new Vector2(10f, -24f), new Vector2(5f, 22f) })
        {
            var aim = GrabManeuver.AimFor(me, me + off, 1);
            output.WriteLine($"{off} -> {aim}");
            Assert.True(aim.HasValue, $"no aim latches a target at {off}");
            var r  = GrabAction.LatchRegion(me, me + aim.Value * 40f, 1);
            var hb = PlayerCharacter.CreateBodyPolygon().GetBoundingBox(me + off);   // the target's hurtbox
            Assert.True(r.Left < hb.Right && hb.Left < r.Right && r.Top < hb.Bottom && hb.Top < r.Bottom,
                $"the chosen aim's box misses a target at {off}");
        }
    }
}
