using System;
using System.Collections.Generic;
using System.Linq;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Controlled A/B duel: Apex (with ApexGrab) vs Apex (ApexGrab disabled).
// Run by hand:
//   dotnet test MTile.Tests -c Release --filter FullyQualifiedName~ZzzApexGrabEval --logger "console;verbosity=detailed"
public class ZzzApexGrabEval(ITestOutputHelper output)
{
    [Fact]
    public void ApexWithGrab_Vs_ApexWithoutGrab()
    {
        var grabBots   = new List<ApexBot>();
        var noGrabBots = new List<ApexBot>();

        DuelBot withGrab = (self, seed) =>
        {
            var b = new ApexBot(seed, self);
            grabBots.Add(b);
            return b;
        };
        DuelBot withoutGrab = (self, seed) =>
        {
            var b = new ApexBot(seed, self);
            b.Disabled.Add("ApexGrab");
            noGrabBots.Add(b);
            return b;
        };

        var bots = new List<(string Name, DuelBot Bot)>
        {
            ("Apex_Grab",   withGrab),
            ("Apex_NoGrab", withoutGrab),
        };

        var perArenaPts = new Dictionary<(string Bot, string Arena), float>();
        int[] seeds = { 1, 2, 3, 4 };

        var table = BotDuel.RoundRobin(bots, seeds, log: line =>
        {
            output.WriteLine(line);
            bool grabIsP1 = line.StartsWith("Apex_Grab (P1)");
            string arena  = BotDuel.Arenas.First(a => line.Contains(": " + a + " s"));
            float p1Pts   = line.EndsWith("P1") ? 1f : line.EndsWith("P2") ? 0f : 0.5f;
            float gPts    = grabIsP1 ? p1Pts : 1f - p1Pts;
            perArenaPts[("Apex_Grab", arena)]   = perArenaPts.GetValueOrDefault(("Apex_Grab", arena)) + gPts;
            perArenaPts[("Apex_NoGrab", arena)] = perArenaPts.GetValueOrDefault(("Apex_NoGrab", arena)) + (1f - gPts);
        });

        output.WriteLine("");
        output.WriteLine("=== STANDINGS (24 bouts: 3 arenas x 4 seeds x both sides) ===");
        foreach (var s in table) output.WriteLine(s.ToString());

        output.WriteLine("");
        output.WriteLine("=== POINTS BY ARENA (out of 8 per arena) ===");
        foreach (var name in new[] { "Apex_Grab", "Apex_NoGrab" })
            output.WriteLine($"{name,-12} " + string.Join("  ", BotDuel.Arenas.Select(a => $"{a} {perArenaPts.GetValueOrDefault((name, a)):F1}/8")));

        int grabStarts = grabBots.Sum(b => b.Starts.GetValueOrDefault("ApexGrab"));
        float grabDealt = grabBots.Sum(b => b.Dealt.GetValueOrDefault("ApexGrab"));
        float grabTaken = grabBots.Sum(b => b.Taken.GetValueOrDefault("ApexGrab"));
        int escapeStarts = noGrabBots.Sum(b => b.Starts.GetValueOrDefault("EscapeGrabManeuver"));
        output.WriteLine("");
        output.WriteLine($"Apex_Grab: ApexGrab starts={grabStarts} ({grabStarts / (float)grabBots.Count:F1}/bout), credited dealt={grabDealt:F1}, taken={grabTaken:F1}");
        output.WriteLine($"Apex_NoGrab: EscapeGrabManeuver starts (times grabbed)={escapeStarts} ({escapeStarts / (float)noGrabBots.Count:F1}/bout)");
    }

    [Fact]
    public void ApexWithClodThrow_Vs_ApexWithoutClodThrow()
    {
        var clodBots   = new List<ApexBot>();
        var noClodBots = new List<ApexBot>();

        DuelBot withClod = (self, seed) =>
        {
            var b = new ApexBot(seed, self);
            clodBots.Add(b);
            return b;
        };
        DuelBot withoutClod = (self, seed) =>
        {
            var b = new ApexBot(seed, self);
            b.Disabled.Add("ApexClodThrow");
            noClodBots.Add(b);
            return b;
        };

        var bots = new List<(string Name, DuelBot Bot)>
        {
            ("Apex_Clod",   withClod),
            ("Apex_NoClod", withoutClod),
        };

        var perArenaPts = new Dictionary<(string Bot, string Arena), float>();
        int[] seeds = { 1, 2, 3, 4 };

        var table = BotDuel.RoundRobin(bots, seeds, log: line =>
        {
            output.WriteLine(line);
            bool clodIsP1 = line.StartsWith("Apex_Clod (P1)");
            string arena  = BotDuel.Arenas.First(a => line.Contains(": " + a + " s"));
            float p1Pts   = line.EndsWith("P1") ? 1f : line.EndsWith("P2") ? 0f : 0.5f;
            float cPts    = clodIsP1 ? p1Pts : 1f - p1Pts;
            perArenaPts[("Apex_Clod", arena)]   = perArenaPts.GetValueOrDefault(("Apex_Clod", arena)) + cPts;
            perArenaPts[("Apex_NoClod", arena)] = perArenaPts.GetValueOrDefault(("Apex_NoClod", arena)) + (1f - cPts);
        });

        output.WriteLine("");
        output.WriteLine("=== STANDINGS (24 bouts: 3 arenas x 4 seeds x both sides) ===");
        foreach (var s in table) output.WriteLine(s.ToString());

        output.WriteLine("");
        output.WriteLine("=== POINTS BY ARENA (out of 8 per arena) ===");
        foreach (var name in new[] { "Apex_Clod", "Apex_NoClod" })
            output.WriteLine($"{name,-12} " + string.Join("  ", BotDuel.Arenas.Select(a => $"{a} {perArenaPts.GetValueOrDefault((name, a)):F1}/8")));

        int clodStarts = clodBots.Sum(b => b.Starts.GetValueOrDefault("ApexClodThrow"));
        float clodDealt = clodBots.Sum(b => b.Dealt.GetValueOrDefault("ApexClodThrow"));
        float clodTaken = clodBots.Sum(b => b.Taken.GetValueOrDefault("ApexClodThrow"));
        output.WriteLine("");
        output.WriteLine($"Apex_Clod: ApexClodThrow starts={clodStarts} ({clodStarts / (float)clodBots.Count:F1}/bout), credited dealt={clodDealt:F1}, taken={clodTaken:F1}");
    }

    [Fact]
    public void Apex_Vs_ShippedDuelists()
    {
        var opponents = new (string Name, DuelBot Bot)[]
        {
            ("Rampart", RampartBot.Create),
            ("Riposte", RiposteBot.Create),
            ("Bulldog", BulldogBot.Create),
            ("Citadel", CitadelBot.Create),
            ("Brawler", BotDuel.Brawler),
        };
        int[] seeds = { 1, 2 };
        foreach (var (name, bot) in opponents)
        {
            var table = BotDuel.RoundRobin(
                new List<(string, DuelBot)> { ("Apex", ApexBot.Create), (name, bot) },
                seeds);
            var a = table.Find(s => s.Name == "Apex")!;
            output.WriteLine($"vs {name,-8}: {a}");
        }
    }

    [Fact]
    public void ApexWithBlockCharge_Vs_Without()
    {
        var chargeBots   = new List<ApexBot>();
        var noChargeBots = new List<ApexBot>();

        DuelBot withCharge = (self, seed) => { var b = new ApexBot(seed, self); chargeBots.Add(b); return b; };
        DuelBot noCharge   = (self, seed) => { var b = new ApexBot(seed, self); b.Disabled.Add("ApexBlockCharge"); noChargeBots.Add(b); return b; };

        var table = BotDuel.RoundRobin(
            new List<(string, DuelBot)> { ("Apex_Charge", withCharge), ("Apex_NoCharge", noCharge) },
            seeds: new[] { 1, 2, 3, 4 }, log: output.WriteLine);

        output.WriteLine("");
        foreach (var s in table) output.WriteLine(s.ToString());
        int cStarts  = chargeBots.Sum(b => b.Starts.GetValueOrDefault("ApexBlockCharge"));
        int clStarts = chargeBots.Sum(b => b.Starts.GetValueOrDefault("ApexClodThrow"));
        int ncStarts = noChargeBots.Sum(b => b.Starts.GetValueOrDefault("ApexClodThrow"));
        output.WriteLine($"Apex_Charge: BlockCharge starts={cStarts}, ClodThrow starts={clStarts}, ClodThrow dealt={chargeBots.Sum(b => b.Dealt.GetValueOrDefault("ApexClodThrow")):F1}");
        output.WriteLine($"Apex_NoCharge: ClodThrow starts={ncStarts}, ClodThrow dealt={noChargeBots.Sum(b => b.Dealt.GetValueOrDefault("ApexClodThrow")):F1}");
    }
}
