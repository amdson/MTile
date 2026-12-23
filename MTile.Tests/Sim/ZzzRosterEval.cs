using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Roster evaluation on the league arenas PLUS the dirt arenas plants work on (garden,
// garden_close). Not a regression test; run by hand in Release:
//   ROSTER_OUT=/tmp/x.txt dotnet test MTile.Tests -c Release --filter FullyQualifiedName~ZzzRosterEval
// Env: ROSTER_SEEDS "1-4" | "1,2,7"; ROSTER_ARENAS comma list; ROSTER_BOTS comma list of
// roster names; ROSTER_CHALLENGER comma list — when set, only those play (each vs every
// other listed bot) instead of the full round robin.
public class ZzzRosterEval(ITestOutputHelper output)
{
    public static readonly string[] AllArenas = { "hall_close", "hall_far", "plain_close", "garden", "garden_close" };

    public static readonly (string Name, DuelBot Bot)[] Roster =
    {
        ("Tactician", TacticianBot.Create),
        ("Astra",    AstraBot.Create),
        ("AstraEdge", AstraEdgeBot.Create),
        ("Paragon",   ParagonBot.Create),
        ("Pivot",    PivotBot.Create),
        ("Apex",     ApexBot.Create),
        ("Vanguard", VanguardBot.Create),
        ("Ranger",  RangerBot.Create),
        ("Bulldog", BulldogBot.Create),
        ("Harrier", HarrierBot.Create),
        ("Rampart", RampartBot.Create),
        ("Citadel", CitadelBot.Create),
        ("Riposte", RiposteBot.Create),
        ("Brawler", BotDuel.Brawler),
    };

    private static string LevelsDir()
    {
        for (var d = Directory.GetCurrentDirectory(); d != null; d = Path.GetDirectoryName(d))
        {
            string c = Path.Combine(d, "Levels");
            if (File.Exists(Path.Combine(c, "garden.json"))) return c;
        }
        throw new DirectoryNotFoundException("Levels/garden.json");
    }

    public static Simulation Build(string arena)
    {
        if (!arena.StartsWith("garden")) return BotDuel.BuildArena(arena);
        var reg = Stages.Get("garden");
        float half = arena == "garden_close" ? 12 * Chunk.TileSize : reg.SecondSpawn.Value.X;
        var stage = new Stage
        {
            Name = arena, Versus = true,
            TerrainConfig = Path.Combine(LevelsDir(), "garden.json"),
            PlayerSpawn = new Vector2(-half, 0f), SecondSpawn = new Vector2(half, 0f),
            Populate = _ => { },
        };
        return new Simulation(new GameConfig { SpawnSecondPlayer = true }, stage);
    }

    private static int[] ParseSeeds(string s)
    {
        if (string.IsNullOrEmpty(s)) return new[] { 1, 2, 3, 4 };
        if (s.Contains('-')) { var p = s.Split('-'); int a = int.Parse(p[0]), b = int.Parse(p[1]); return Enumerable.Range(a, b - a + 1).ToArray(); }
        return s.Split(',').Select(int.Parse).ToArray();
    }

    // The shipped tuning, not the code defaults: nothing in the test host loads configs/,
    // and the two differ a lot (stone 12 HP vs 2, dirt 6 vs 1, block prices, movement).
    // Swaps process-wide statics, so this class must be run alone (it is a Zzz harness).
    public static void LoadShippedConfigs()
    {
        string root = Path.GetDirectoryName(LevelsDir());
        MovementConfig.Load(Path.Combine(root, "configs", "movement_config.json"));
        ImpactProfiles.Load(Path.Combine(root, "configs", "impact_profiles.json"));
        MaterialStrengths.Load(Path.Combine(root, "configs", "material_strengths.json"));
    }

    // Back to the code defaults the rest of the suite runs on. Every loader overlays its
    // file on the defaults, so an empty object is a reset.
    public static void RestoreDefaultConfigs()
    {
        string empty = Path.GetTempFileName();
        File.WriteAllText(empty, "{}");
        MovementConfig.Load(empty);
        ImpactProfiles.Load(empty);
        MaterialStrengths.Load(empty);
        File.Delete(empty);
    }

    [Fact]
    public void Run()
    {
        if (Environment.GetEnvironmentVariable("ROSTER_DEFAULT_CONFIGS") != "1") LoadShippedConfigs();
        string Env(string k) => Environment.GetEnvironmentVariable(k);
        int[] seeds = ParseSeeds(Env("ROSTER_SEEDS"));
        string[] arenas = string.IsNullOrEmpty(Env("ROSTER_ARENAS")) ? AllArenas : Env("ROSTER_ARENAS").Split(',');
        var bots = Roster.ToList();
        // ROSTER_VARIANTS "name:key=val;key=val,name2:..." adds Vanguard variants (VanguardBot.Set).
        foreach (var spec in (Env("ROSTER_VARIANTS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = spec.Split(':');
            var kvs = parts.Length > 1 ? parts[1].Split(';', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
            bots.Insert(0, (parts[0], (self, seed) =>
            {
                var b = new VanguardBot(seed, self);
                foreach (var kv in kvs) { var e = kv.Split('='); b.Set(e[0], float.Parse(e[1], System.Globalization.CultureInfo.InvariantCulture)); }
                return b;
            }));
        }
        // Pivot, Paragon and Tactician variants use the same "-knob" notation as ZzzApexEdgeEval.
        string[] chal = string.IsNullOrEmpty(Env("ROSTER_CHALLENGER")) ? null : Env("ROSTER_CHALLENGER").Split(',');
        foreach (var spec in chal ?? Array.Empty<string>())
        {
            if (spec.StartsWith("Pivot-"))
            {
                bots.Add((spec, (self, seed) =>
                {
                    var bot = new PivotBot(seed, self);
                    foreach (var knob in spec.Split('-').Skip(1)) bot.Set(knob, false);
                    return bot;
                }));
            }
            else if (spec.StartsWith("Paragon-"))
            {
                bots.Add((spec, (self, seed) =>
                {
                    var bot = new ParagonBot(seed, self);
                    foreach (var knob in spec.Split('-').Skip(1)) bot.Set(knob, false);
                    return bot;
                }));
            }
            else if (spec.StartsWith("Tactician-"))
            {
                bots.Add((spec, (self, seed) =>
                {
                    var bot = new TacticianBot(seed, self);
                    foreach (var knob in spec.Split('-').Skip(1)) bot.Set(knob, false);
                    return bot;
                }));
            }
        }
        if (!string.IsNullOrEmpty(Env("ROSTER_BOTS"))) { var keep = Env("ROSTER_BOTS").Split(','); bots = bots.Where(b => keep.Contains(b.Name)).ToList(); }

        var jobs = new List<(int X, int Y, string Arena, int Seed)>();   // X is P1
        for (int i = 0; i < bots.Count; i++)
        for (int j = i + 1; j < bots.Count; j++)
        {
            if (chal != null && !chal.Contains(bots[i].Name) && !chal.Contains(bots[j].Name)) continue;
            if (chal != null && chal.Contains(bots[i].Name) && chal.Contains(bots[j].Name) && Env("ROSTER_CHAL_VS_CHAL") != "1") continue;
            foreach (var a in arenas) foreach (int s in seeds)
            { jobs.Add((i, j, a, s)); jobs.Add((j, i, a, s)); }
        }
        int n = bots.Count;
        var pts = new float[n, n]; var games = new int[n, n];
        var dealt = new float[n, n];
        var byArena = new Dictionary<(int, string), (float P, int G)>();
        var lines = new ConcurrentBag<string>();
        var gate = new object();
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, j =>
        {
            var r = BotDuel.Run(Build(j.Arena), j.Arena, bots[j.X].Bot, bots[j.Y].Bot, j.Seed);
            float px = r.Winner > 0 ? 1f : r.Winner == 0 ? 0.5f : 0f;
            lines.Add($"{bots[j.X].Name} (P1) vs {bots[j.Y].Name} (P2): {r}");
            lock (gate)
            {
                pts[j.X, j.Y] += px; pts[j.Y, j.X] += 1f - px; games[j.X, j.Y]++; games[j.Y, j.X]++;
                dealt[j.X, j.Y] += r.DamageToP2; dealt[j.Y, j.X] += r.DamageToP1;
                var kx = (j.X, j.Arena); var ky = (j.Y, j.Arena);
                var ex = byArena.GetValueOrDefault(kx); byArena[kx] = (ex.P + px, ex.G + 1);
                var ey = byArena.GetValueOrDefault(ky); byArena[ky] = (ey.P + 1f - px, ey.G + 1);
            }
        });

        var sb = new StringBuilder();
        sb.AppendLine($"seeds {string.Join(",", seeds)}  arenas {string.Join(",", arenas)}  bouts {jobs.Count}");
        sb.AppendLine("STANDINGS (points share)");
        var order = Enumerable.Range(0, n).Select(i =>
        {
            float p = 0; int g = 0; for (int j = 0; j < n; j++) { p += pts[i, j]; g += games[i, j]; }
            return (i, p, g);
        }).Where(t => t.g > 0).OrderByDescending(t => t.p / t.g).ToList();
        foreach (var (i, p, g) in order) sb.AppendLine($"{bots[i].Name,-10} {p,6:F1}/{g,-4} {100f * p / g,5:F1}%");
        sb.AppendLine().AppendLine("HEAD TO HEAD (row's points vs column / games; then HP dealt-taken)");
        sb.Append($"{"",-10}"); foreach (var b in bots) sb.Append($"{b.Name,12}"); sb.AppendLine();
        for (int i = 0; i < n; i++)
        {
            sb.Append($"{bots[i].Name,-10}");
            for (int j = 0; j < n; j++) sb.Append(games[i, j] == 0 ? $"{"-",12}" : $"{pts[i, j],7:F1}/{games[i, j],-4}");
            sb.AppendLine();
        }
        sb.AppendLine().AppendLine("POINTS SHARE BY ARENA");
        foreach (var (i, _, _) in order)
            sb.AppendLine($"{bots[i].Name,-10}" + string.Join("  ", arenas.Select(a => { var e = byArena.GetValueOrDefault((i, a)); return $"{a} {(e.G == 0 ? 0 : 100f * e.P / e.G),4:F0}%"; })));
        if (chal != null)
        {
            sb.AppendLine().AppendLine("CHALLENGER BY OPPONENT x ARENA (points / games)");
            foreach (var c in chal)
            {
                int ci = bots.FindIndex(b => b.Name == c); if (ci < 0) continue;
                sb.AppendLine(c);
                for (int j = 0; j < n; j++)
                {
                    if (j == ci || games[ci, j] == 0) continue;
                    sb.Append($"  vs {bots[j].Name,-9}");
                    foreach (var a in arenas)
                    {
                        float p = 0; int g = 0;
                        foreach (var l in lines)
                        {
                            bool cP1 = l.StartsWith($"{c} (P1) vs {bots[j].Name} (P2): {a} s");
                            bool cP2 = l.StartsWith($"{bots[j].Name} (P1) vs {c} (P2): {a} s");
                            if (!cP1 && !cP2) continue;
                            g++;
                            if (l.EndsWith("draw")) p += 0.5f; else if (l.EndsWith("P1") == cP1) p += 1f;
                        }
                        sb.Append($"  {a} {p,4:F1}/{g,-3}");
                    }
                    sb.AppendLine($"  dmg {dealt[ci, j]:F0}-{dealt[j, ci]:F0}");
                }
            }
        }
        string text = sb.ToString();
        output.WriteLine(text);
        string outPath = Env("ROSTER_OUT");
        if (!string.IsNullOrEmpty(outPath))
            File.WriteAllText(outPath, text + "\nBOUTS\n" + string.Join("\n", lines.OrderBy(x => x)));
    }
}
