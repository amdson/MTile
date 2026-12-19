using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Backoff (spacing) and Breach (digging) bot maneuvers.
public class BotManeuverSpacingTests(ITestOutputHelper output)
{
    private static (BotArena.Run run, int overlap) Fight(params BotManeuver[] ms)
    {
        int overlap = 0;
        var sim = new Simulation(BotArena.Flat(), new Vector2(100f, 70f));
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(300f, 70f));
        var bot = BotArena.Only(ms);
        var r = new BotArena.Run { Sim = sim, P1 = sim.Player, P2 = p2, Bot = bot };
        for (int f = 0; f < 600; f++)
        {
            // P1 keeps walking at the bot (a face-hugger), so overlap measures the bot's spacing.
            float toBot = p2.Body.Position.X - sim.Player.Body.Position.X;
            var p1 = new PlayerInput { Right = toBot > 4f, Left = toBot < -4f };
            sim.Step(p1, bot.Poll(sim, f));
            if (MathF.Abs(p2.Body.Position.X - sim.Player.Body.Position.X) < 15f) overlap++;
            if (!r.P2Actions.Contains(p2.CurrentActionName)) r.P2Actions.Add(p2.CurrentActionName);
            if (!r.P2States.Contains(p2.CurrentStateName)) r.P2States.Add(p2.CurrentStateName);
            r.Frames = f + 1;
        }
        r.DamageToP1 = sim.Player.Combat.DamageTaken;
        return (r, overlap);
    }

    [Fact]
    public void BotManeuverBackoff_StillHits_ButOverlapsLess()
    {
        var (a, ovA) = Fight(new SlashManeuver());
        var (b, ovB) = Fight(new SlashManeuver(), new BackoffManeuver());
        output.WriteLine($"slash only: overlap {ovA}, {a.Summary()}");
        output.WriteLine($"slash+backoff: overlap {ovB}, {b.Summary()}");
        Assert.True(b.DamageToP1 > 0f, "Backoff must not stop the bot from landing hits.");
        Assert.True(ovB < ovA, $"Backoff should reduce face-hugging ({ovB} vs {ovA}).");
    }

    // Floor + walls + ceiling row, with a 4-tile-thick wall at columns 14..17.
    private static ChunkMap Walled()
    {
        var rows = new List<string>();
        for (int y = 0; y < 12; y++)
        {
            var sb = new StringBuilder();
            for (int x = 0; x < 40; x++)
                sb.Append(y >= 8 || x == 0 || x == 39 || y == 0 || (x >= 14 && x <= 17) ? 'X' : 'O');
            rows.Add(sb.ToString());
        }
        return BotArena.FromAscii(string.Join("\n", rows));
    }

    [Fact]
    public void BotManeuverBreach_DigsThroughWall_AndHitsP1()
    {
        var r = BotArena.Fight(Walled(), new Vector2(60f, 70f), new Vector2(230f, 70f), 1500,
                               BotArena.Only(new SlashManeuver(), new BreachManeuver()));
        output.WriteLine(r.Summary());
        // Rows 1..7 of the wall columns were solid; digging must have opened some of them.
        int solid = 0;
        for (int tx = 10; tx <= 13; tx++) for (int ty = 1; ty <= 7; ty++) if (r.Sim.Chunks.GetCellState(tx, ty) == TileState.Solid) solid++;
        Assert.True(solid < 28, $"The wall should have been carved ({solid}/28 left).");
        Assert.True(r.FirstHitOnP1 >= 0, "The bot should dig through the wall and hit P1.");
    }

    [Fact]
    public void ApexSpacing_KitesRushdownAndOutspacesJabs()
    {
        var sim = new Simulation(BotArena.Flat(), new Vector2(120f, 70f));
        var (p2, _) = sim.AddSecondaryPlayer(new Vector2(210f, 70f));
        var bot = new ApexBot(seed: 7, selfIndex: 0);
        int closeOverlap = 0;
        int footsiesFrames = 0;
        int retreatStarts = 0;

        for (int f = 0; f < 600; f++)
        {
            float dx = p2.Body.Position.X - sim.Player.Body.Position.X;
            // Relentless face-hugging jabber: walks straight at Apex and clicks every 14 frames.
            var p1 = new PlayerInput
            {
                Right = dx > 10f,
                Left = dx < -10f,
                LeftClick = MathF.Abs(dx) < 62f && (f % 14 == 0),
                MouseWorldPosition = p2.Body.Position,
            };
            sim.Step(p1, bot.Poll(sim, f));
            float gap = MathF.Abs(p2.Body.Position.X - sim.Player.Body.Position.X);
            if (gap < 20f) closeOverlap++;
            if (gap >= 44f && gap <= 86f) footsiesFrames++;
        }

        retreatStarts = bot.Starts.GetValueOrDefault(nameof(ApexRetreat));
        output.WriteLine($"overlap<20: {closeOverlap}, footsies[44..86]: {footsiesFrames}, retreats: {retreatStarts}, dmgToP1: {sim.Player.Combat.DamageTaken:F2}, dmgToP2: {p2.Combat.DamageTaken:F2}");
        Assert.True(sim.Player.Combat.DamageTaken > 0f, "Spaced Apex must still land damage on a rushdown opponent.");
        Assert.True(closeOverlap < 120, $"Spaced Apex should avoid sustained face-hugging (overlap={closeOverlap}).");
        Assert.True(footsiesFrames > 80, $"Spaced Apex should spend significant time in the footsies pocket (frames={footsiesFrames}).");
    }

    [Fact]
    public void ApexSense_ThreatReachOrdersMovesAccurately()
    {
        float jab = ApexSense.ThreatReach("GroundSlash1", false, false);
        float crouch = ApexSense.ThreatReach("CrouchSlash", false, false);
        float s3 = ApexSense.ThreatReach("GroundSlash3", false, false);
        float stab = ApexSense.ThreatReach("StabAction", false, false);
        float dash = ApexSense.ThreatReach("NullAction", true, false);
        float charge = ApexSense.ThreatReach("RecoveryAction", false, true);

        Assert.True(crouch > jab, $"CrouchSlash ({crouch}) should outrange GroundSlash1 ({jab})");
        Assert.True(s3 > crouch, $"GroundSlash3 ({s3}) should outrange CrouchSlash ({crouch})");
        Assert.True(stab > s3, $"StabAction ({stab}) should outrange GroundSlash3 ({s3})");
        Assert.True(charge >= stab, $"Charging ({charge}) should be respected at least as far as Stab ({stab})");
        Assert.True(dash > stab, $"Dashing ({dash}) should carry a wider threat envelope than Stab ({stab})");
    }
}
