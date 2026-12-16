using System;
using System.IO;
using System.Linq;
using MTile.Net;

namespace MTile.Bench;

// An external referee reads one observation per seat and returns both plans
// together. No wall clock, model API, or conversation state. See DUEL.md.
internal static class DuelCli
{
    private const string Usage =
        "--duel [--arena plain_close|hall_close|hall_far|island] [--seconds 60] [--bot Pivot] [--seed 1]";

    public static int Run(string[] args, TextWriter output)
    {
        string arena = "plain_close", bot = null;
        int seconds = BotDuel.DefaultFrames / 60, seed = 1;
        if (args.Length == 2 && args[1] == "--help") { output.WriteLine(Usage); return 0; }
        for (int i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length) return Error(Usage);
            string value = args[i + 1];
            switch (args[i])
            {
                case "--arena" when value == "island" || BotDuel.Arenas.Contains(value): arena = value; break;
                case "--seconds" when int.TryParse(value, out seconds) && seconds is >= 1 and <= 3600: break;
                case "--seed" when int.TryParse(value, out seed): break;
                case "--bot" when value.Length > 0 && BotRoster.Choices.Any(c => c.Name == value): bot = value; break;
                default: return Error(Usage);
            }
        }

        string config = Path.Combine(Program.RepoRoot(), "configs");
        MovementConfig.Load(Path.Combine(config, "movement_config.json"));
        ImpactProfiles.Load(Path.Combine(config, "impact_profiles.json"));
        MaterialStrengths.Load(Path.Combine(config, "material_strengths.json"));

        var sim = arena == "island"
            ? new Simulation(new GameConfig { SpawnSecondPlayer = true }, Stages.Get(arena))
            : BotDuel.BuildArena(arena);
        if (arena == "island" && bot == "Apex") bot = "ApexIsland";
        var opponent = bot == null ? null : BotRoster.Create(bot, 0, seed * 2 + 2);
        var p1 = new DuelSeat(sim, -1);
        var p2 = opponent == null ? new DuelSeat(sim, 0) : null;
        var score = new BotDuel.Result { Arena = arena, Seed = seed };
        sim.OnPlayerKo += (index, _) =>
        {
            if (index == 0) score.KillsByP2++;
            else score.KillsByP1++;
        };
        float prev1 = 0, prev2 = 0;
        for (int turn = 0; turn < seconds * 8; turn++)
        {
            // 8+7 frames per pair of decisions, exactly 60 steps per second.
            int count = 8 - turn % 2;
            p1.Observe();
            p2?.Observe();
            output.WriteLine(p1.State(count, score.KillsByP1, score.KillsByP2));
            if (p2 != null) output.WriteLine(p2.State(count, score.KillsByP2, score.KillsByP1));
            output.Flush();
            while (true)
            {
                string line = Console.ReadLine();
                if (line == null) return Error($"Incomplete duel at frame {sim.Frame}");
                var plans = line.Split('|');
                if (plans.Length == (p2 == null ? 1 : 2) && p1.Parse(plans[0], count)
                    && (p2 == null || p2.Parse(plans[1], count))) break;
                output.WriteLine($"ERR {sim.Frame} expected " + (p2 == null ? "plan" : "plan|plan"));
                output.Flush();
            }

            for (int i = 0; i < count; i++)
            {
                // The first sample was taken before asking for plans. Invalid
                // lines never advance a sensor, a button clock or the sim.
                if (i > 0) { p1.Observe(); p2?.Observe(); }
                var a = p1.Input(i);
                var b = p2 != null ? p2.Input(i) : opponent.Poll(sim, sim.Frame);
                sim.Step(a, b);
                score.DamageToP1 += Loss(sim.Player, ref prev1);
                score.DamageToP2 += Loss(sim.SecondaryPlayers[0].Player, ref prev2);
            }
        }

        string winner = score.Winner > 0 ? "P1" : score.Winner < 0 ? "P2" : "draw";
        output.WriteLine($"END {sim.Frame} {winner} KO {score.KillsByP1}/{score.KillsByP2} " +
            $"damage {score.DamageToP2:F2}/{score.DamageToP1:F2} hash {sim.Checksum():x16}");
        return 0;
    }

    // BotDuel's damage tiebreak. Count KOs separately so a full-HP fall counts.
    private static float Loss(PlayerCharacter p, ref float previous)
    {
        float damage = p.Combat.DamageTaken;
        float delta = damage < previous ? damage : damage - previous;
        previous = damage;
        return delta;
    }

    private static int Error(string message) { Console.Error.WriteLine(message); return 2; }
}
