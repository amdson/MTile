using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// configs/*.json against the types their loaders deserialize into. Every loader silently
// keeps defaults for a key it does not recognise (CLAUDE.md "every loader no-ops on a
// missing file"; System.Text.Json drops unknown members), so a renamed or mis-cased key
// is tuning that never reaches the game. MovementConfig.Load and AnimSolverConfig.Load use
// CASE-SENSITIVE options (MovementConfig.cs:723, AnimSolverConfig.cs:234); the other
// loaders set PropertyNameCaseInsensitive.
[Collection("SweepSim")]
public class SweepSimConfigTests(ITestOutputHelper output)
{
    private static string Cfg(string f) => Path.Combine(SweepFuzzHarness.Root(), "configs", f);

    private static JsonDocument Parse(string path) =>
        JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

    private static Dictionary<string, PropertyInfo> Props(Type t) => t
        .GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Where(p => p.CanWrite && p.GetSetMethod() != null && p.GetCustomAttribute<JsonIgnoreAttribute>() == null)
        .ToDictionary(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name, p => p);

    // (key path, "unread" | "case" ) for a JSON object read as type t.
    private static IEnumerable<string> Unread(JsonElement obj, Type t, bool caseInsensitive, string prefix)
    {
        var props = Props(t);
        foreach (var kv in obj.EnumerateObject())
        {
            if (props.ContainsKey(kv.Name)) continue;
            var ci = props.Keys.FirstOrDefault(k => string.Equals(k, kv.Name, StringComparison.OrdinalIgnoreCase));
            if (ci != null && caseInsensitive) continue;
            var ro = t.GetProperty(kv.Name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
            yield return ci != null ? $"{prefix}{kv.Name} (case differs from {t.Name}.{ci}; this loader is case-sensitive)"
                       : ro != null ? $"{prefix}{kv.Name} (read-only/derived on {t.Name}: the file's value is ignored)"
                                    : $"{prefix}{kv.Name} (no such property on {t.Name})";
        }
    }

    private static IEnumerable<string> NeverSet(JsonElement obj, Type t)
    {
        var keys = obj.EnumerateObject().Select(k => k.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Props(t).Keys.Where(k => !keys.Contains(k)).OrderBy(k => k);
    }

    private static List<string> Check(ITestOutputHelper o, string file, Type t, bool ci, bool perEntry = false)
    {
        using var doc = Parse(Cfg(file));
        var bad = new List<string>();
        if (!perEntry)
        {
            bad.AddRange(Unread(doc.RootElement, t, ci, ""));
            o.WriteLine($"{file}: {doc.RootElement.EnumerateObject().Count()} keys; {t.Name} properties the file never sets: {string.Join(", ", NeverSet(doc.RootElement, t))}");
        }
        else
            foreach (var entry in doc.RootElement.EnumerateObject())
                bad.AddRange(Unread(entry.Value, t, ci, entry.Name + "."));
        foreach (var b in bad) o.WriteLine($"  UNREAD {file}: {b}");
        return bad;
    }

    [Fact]
    public void SweepSimConfig_EveryShippedKeyIsReadByItsLoader()
    {
        var bad = new List<string>();
        bad.AddRange(Check(output, "game_config.json", typeof(GameConfig), ci: true));
        bad.AddRange(Check(output, "movement_config.json", typeof(MovementConfig), ci: false));
        bad.AddRange(Check(output, "anim_solver_config.json", typeof(AnimSolverConfig), ci: false));
        bad.AddRange(Check(output, "fighter_costs.json", typeof(FighterCostConfig), ci: true));
        bad.AddRange(Check(output, "impact_profiles.json", typeof(ImpactProfile), ci: true, perEntry: true));
        var patch = typeof(MaterialStrengths).GetNestedType("MaterialPatch", BindingFlags.NonPublic)!;
        bad.AddRange(Check(output, "material_strengths.json", patch, ci: true, perEntry: true));
        using (var m = Parse(Cfg("material_strengths.json")))
            foreach (var e in m.RootElement.EnumerateObject())
                if (!Enum.TryParse<TileType>(e.Name, true, out _)) bad.Add($"material_strengths.json: '{e.Name}' is not a TileType (ignored)");
        using (var g = Parse(Cfg("game_config.json")))
        {
            string stage = g.RootElement.GetProperty("Stage").GetString();
            if (!string.Equals(Stages.Get(stage).Name, stage, StringComparison.OrdinalIgnoreCase))
                bad.Add($"game_config.json Stage '{stage}' is not registered (Stages.Get falls back to start)");
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // game_config.json's header comment advertises stage names for the "Stage" key; every one
    // should be registered, since Stages.Get silently falls back to "start" (Stage.cs:519).
    [Fact]
    public void SweepSimConfig_StageNamesAdvertisedInGameConfigAreRegistered()
    {
        var text = File.ReadAllText(Cfg("game_config.json"));
        var names = new SortedSet<string>();
        // Only the comment block above the "Stage" key (later comments name sprite bindings etc.).
        var head = text[..text.IndexOf("\"Stage\"", StringComparison.Ordinal)];
        foreach (var line in head.Split('\n').Where(l => l.TrimStart().StartsWith("//")))
            foreach (System.Text.RegularExpressions.Match mm in System.Text.RegularExpressions.Regex.Matches(line, "\"([a-z_]+)\""))
                names.Add(mm.Groups[1].Value);
        var missing = names.Where(n => !string.Equals(Stages.Get(n).Name, n, StringComparison.OrdinalIgnoreCase)).ToList();
        output.WriteLine($"advertised: {string.Join(", ", names)}");
        Assert.True(missing.Count == 0, $"game_config.json comments advertise unregistered stages (they load 'start' instead): {string.Join(", ", missing)}");
    }
}
