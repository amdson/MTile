using System;
using System.Collections.Generic;
using System.Linq;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Hand-run Apex evaluation on the arenas where position and clods matter (island, garden,
// open plain). Not a regression test.
//   APEX_MODE=diag : per-maneuver usage/credit of one Apex build against roster bots.
//   APEX_MODE=ab   : candidate (APEX_A) vs baseline (APEX_B) head to head, both sides.
// Builds: "Apex", "ApexIsland", "Pivot", or any with "-key" suffixes naming knobs to turn OFF
// (see Make). Run:
//   APEX_MODE=ab dotnet test MTile.Tests -c Release --filter FullyQualifiedName~ZzzApexEdgeEval --logger "console;verbosity=detailed"
public class ZzzApexEdgeEval(ITestOutputHelper output)
{
    private static string Env(string k, string d) => Environment.GetEnvironmentVariable(k) is { Length: > 0 } s ? s : d;

    private static Simulation Build(string arena) => arena switch
    {
        "island"           => new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("island")),
        "fractured_island" => new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get("fractured_island")),
        _                  => ZzzRosterEval.Build(arena),
    };

    private static IRemoteInputSource Make(string spec, int self, int seed)
    {
        var parts = spec.Split('-');
        if (parts[0].EndsWith("+void")) return new VoidAware(BotRoster.Create(parts[0][..^5], self, seed), self);
        if (parts[0] == "Tactician")
        {
            var tb = new TacticianBot(seed, self);
            foreach (var off in parts.Skip(1)) tb.Set(off, false);
            return tb;
        }
        if (parts[0] != "Pivot" && !parts[0].StartsWith("Apex")) return BotRoster.Create(parts[0], self, seed);
        var b = parts[0] == "Pivot" ? new PivotBot(seed, self) : new ApexBot(seed, self, voidAware: parts[0] == "ApexIsland");
        foreach (var off in parts.Skip(1)) b.Set(off, false);
        return b;
    }

    // Any roster bot behind a VoidGuard ("Ranger+void"): an opponent that does not walk off
    // the island by itself, so ring-outs against it have to be earned.
    private sealed class VoidAware(IRemoteInputSource inner, int self) : IRemoteInputSource
    {
        private readonly VoidGuard _guard = new();
        private readonly BotView _view = new() { Rng = new Random(1) };
        private PlayerInput _prev;
        public PlayerInput Poll(Simulation sim, int frame)
        {
            var input = inner.Poll(sim, frame);
            if (sim.SecondaryPlayers.Count < 1) return input;
            var v = _view;
            v.Sim = sim; v.Self = BotDuel.Self(sim, self); v.Target = BotDuel.Opponent(sim, self);
            v.Frame = frame; v.Me = v.Self.Body.Position; v.MyVel = v.Self.Body.Velocity;
            v.TargetPos = v.Target.Body.Position; v.Previous = _prev;
            _guard.Apply(v, ref input);
            _prev = input;
            return input;
        }
    }

    private sealed class Tally
    {
        public int Bouts, W, D, L, Kills, Deaths, VoidKills, VoidDeaths;
        public float Dealt, Taken;
        public readonly Dictionary<string, int> Starts = new();
        public readonly Dictionary<string, float> DealtBy = new(), TakenBy = new();
        public int Dashes, Missed, Taps, Connected, Finishers;
        public int Thrown, BailRush, BailNoGrab, BailPull, BailProj, BailLost;
    }

    private void Bout(string arena, string a, string b, int seed, Tally ta, Tally tb)
    {
        var sim = Build(arena);
        var ba = Make(a, -1, seed * 2 + 1); var bb = Make(b, 0, seed * 2 + 2);
        int[] ko = new int[2], vko = new int[2];
        sim.OnPlayerKo += (idx, pos) => { ko[idx]++; if (pos.Y > sim.VoidY) vko[idx]++; };
        var pa = sim.Player; var pb = sim.SecondaryPlayers[0].Player;
        float da = 0, db = 0, la = pa.Health, lb = pb.Health;
        int frames = int.Parse(Env("APEX_FRAMES", "3600"));
        for (int f = 0; f < frames; f++)
        {
            var ia = ba.Poll(sim, f); var ib = bb.Poll(sim, f);
            sim.Step(ia, ib);
            if (pa.Health < la) da += la - pa.Health; la = pa.Health;
            if (pb.Health < lb) db += lb - pb.Health; lb = pb.Health;
        }
        // Winner: more kills; else >= 0.5 HP more damage dealt; else draw (BotDuel's rule).
        int w = ko[1] != ko[0] ? (ko[1] > ko[0] ? 1 : -1) : db - da >= 0.5f ? 1 : db - da <= -0.5f ? -1 : 0;
        void Add(Tally t, IRemoteInputSource bot, int win, int me)
        {
            if (t == null) return;
            t.Bouts++; if (win > 0) t.W++; else if (win < 0) t.L++; else t.D++;
            t.Kills += ko[1 - me]; t.Deaths += ko[me]; t.VoidKills += vko[1 - me]; t.VoidDeaths += vko[me];
            t.Dealt += me == 0 ? db : da; t.Taken += me == 0 ? da : db;
            if (bot is MTile.Net.Tactical.TacticalBrain tb)
            {
                foreach (var kv in tb.Stats)
                {
                    t.Starts[kv.Key]  = t.Starts.GetValueOrDefault(kv.Key) + kv.Value.Chosen;
                    t.DealtBy[kv.Key] = t.DealtBy.GetValueOrDefault(kv.Key) + kv.Value.Dealt;
                    t.TakenBy[kv.Key] = t.TakenBy.GetValueOrDefault(kv.Key) + kv.Value.Taken;
                }
                var cp = tb.Proposers.OfType<MTile.Net.Tactical.CombatProposer>().FirstOrDefault();
                if (cp != null)
                {
                    var cl = cp.ClodThrowManeuver;
                    t.Thrown += cl.Thrown; t.BailRush += cl.BailRush; t.BailNoGrab += cl.BailNoGrab;
                    t.BailPull += cl.BailPull; t.BailProj += cl.BailProj; t.BailLost += cl.BailLost;
                }
                return;
            }
            if (bot is not ApexBot x) return;
            foreach (var kv in x.Starts) t.Starts[kv.Key] = t.Starts.GetValueOrDefault(kv.Key) + kv.Value;
            foreach (var kv in x.Dealt) t.DealtBy[kv.Key] = t.DealtBy.GetValueOrDefault(kv.Key) + kv.Value;
            foreach (var kv in x.Taken) t.TakenBy[kv.Key] = t.TakenBy.GetValueOrDefault(kv.Key) + kv.Value;
            if (x is PivotBot)
            {
                var dash = x.Maneuvers.OfType<PivotPursuit>().Single();
                var slash = x.Maneuvers.OfType<PivotSlash>().Single();
                t.Dashes += dash.Dashes; t.Missed += dash.Missed;
                t.Taps += slash.Taps; t.Connected += slash.Connected; t.Finishers += slash.Finishers;
            }
            var c = x.Maneuvers.OfType<ApexClodThrow>().First();
            t.Thrown += c.Thrown; t.BailRush += c.BailRush; t.BailNoGrab += c.BailNoGrab; t.BailPull += c.BailPull; t.BailProj += c.BailProj; t.BailLost += c.BailLost;
        }
        Add(ta, ba, w, 0); Add(tb, bb, -w, 1);
        output.WriteLine($"  {arena} s{seed} {a} vs {b}: kills {ko[1]}-{ko[0]} (void {vko[1]}-{vko[0]}) dmg {db:F1}-{da:F1} -> {(w > 0 ? a : w < 0 ? b : "draw")}");
    }

    private void Print(string name, Tally t)
    {
        output.WriteLine($"{name}: {t.W}-{t.D}-{t.L} of {t.Bouts}  K/D {t.Kills}/{t.Deaths} (void {t.VoidKills}/{t.VoidDeaths})  dmg {t.Dealt:F1}/{t.Taken:F1}");
        if (t.Starts.Count == 0) return;
        output.WriteLine($"  clod: starts {t.Starts.GetValueOrDefault("ApexClodThrow")} thrown {t.Thrown} bail rush {t.BailRush} nograb {t.BailNoGrab} pull {t.BailPull} proj {t.BailProj} lost {t.BailLost}");
        if (t.Taps + t.Dashes + t.Missed > 0)
            output.WriteLine($"  pursuit: {t.Dashes} dashes, {t.Missed} missed; slash: {t.Taps} taps, {t.Connected} connected, {t.Finishers} finishers");
        foreach (var k in t.Starts.Keys.OrderByDescending(k => t.DealtBy.GetValueOrDefault(k)))
            output.WriteLine($"  {k,-22} starts {t.Starts[k],5}  dealt {t.DealtBy.GetValueOrDefault(k),6:F1}  taken {t.TakenBy.GetValueOrDefault(k),6:F1}");
        output.WriteLine($"  {"-",-22} {"",12} dealt {t.DealtBy.GetValueOrDefault("-"),6:F1}  taken {t.TakenBy.GetValueOrDefault("-"),6:F1}");
    }

    [Fact]
    public void Run()
    {
        ZzzRosterEval.LoadShippedConfigs();
        string[] arenas = Env("APEX_ARENAS", "island,garden_close,plain_close").Split(',');
        int[] seeds = Env("APEX_SEEDS", "1,2").Split(',').Select(int.Parse).ToArray();
        string a = Env("APEX_A", "ApexIsland");
        if (Env("APEX_MODE", "diag") == "ab")
        {
            string b = Env("APEX_B", "ApexIsland");
            foreach (var arena in arenas)
            {
                var ta = new Tally(); var tb = new Tally();
                foreach (int seed in seeds) { Bout(arena, a, b, seed, ta, tb); Bout(arena, b, a, seed, tb, ta); }
                output.WriteLine($"=== {arena} ===");
                Print("A " + a, ta); Print("B " + b, tb);
            }
            return;
        }
        foreach (var arena in arenas)
        {
            var t = new Tally(); var o = new Tally();
            foreach (var opp in Env("APEX_OPPS", "Ranger,Bulldog,Citadel").Split(','))
                foreach (int seed in seeds) { Bout(arena, a, opp, seed, t, o); Bout(arena, opp, a, seed, o, t); }
            output.WriteLine($"=== {arena} ===");
            Print(a, t);
            output.WriteLine($"SUMMARY {a} @ {arena}: {t.W}-{t.D}-{t.L}  K/D {t.Kills}/{t.Deaths} (void {t.VoidKills}/{t.VoidDeaths})  dmg {t.Dealt:F0}/{t.Taken:F0}");
        }
    }
}
