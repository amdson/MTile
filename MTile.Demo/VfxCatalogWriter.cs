using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using MTile;

namespace MTileDemo;

// Surgical, comment-preserving updater for Assets/AnimationEffects/vfx.json.
// Replaces only the modified top-level `"key": { ... }` spans so comments, ordering,
// and untouched entries stay intact, and validates via VfxPlayer.ParseCatalog before writing.
internal static class VfxCatalogWriter
{
    public static readonly string[] AlignOptions = { "Direction", "AgainstDirection", "None", "Random" };

    public static bool SaveEntries(string catalogPath, IReadOnlyDictionary<string, VfxDefinition> catalog,
                                   IEnumerable<string> dirtyKeys, out string message)
    {
        var updates = new Dictionary<string, VfxDefinition>(StringComparer.OrdinalIgnoreCase);
        if (dirtyKeys != null && catalog != null)
            foreach (var key in dirtyKeys)
                if (!string.IsNullOrEmpty(key) && catalog.TryGetValue(key, out var def) && def != null)
                    updates[key] = def;

        if (updates.Count == 0)
        {
            message = "No VFX changes to save.";
            return true;
        }

        try
        {
            string existing = File.Exists(catalogPath) ? File.ReadAllText(catalogPath) : "{\n}\n";
            string updated = ApplyUpdates(existing, updates);

            // Round-trip verify with the real game catalog parser before touching disk.
            var parsed = VfxPlayer.ParseCatalog(updated);
            foreach (var key in updates.Keys)
                if (!parsed.ContainsKey(key))
                    throw new InvalidDataException($"Saved vfx.json failed validation: missing key '{key}'.");

            File.WriteAllText(catalogPath, updated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            message = $"Saved {updates.Count} entr{(updates.Count == 1 ? "y" : "ies")} to vfx.json";
            Console.WriteLine($"VFX: {message} ({catalogPath})");
            return true;
        }
        catch (Exception e)
        {
            message = $"Save failed: {e.Message}";
            Console.WriteLine($"VFX: {message}");
            return false;
        }
    }

    public static string ApplyUpdates(string existingJson, IReadOnlyDictionary<string, VfxDefinition> updates)
    {
        string text = string.IsNullOrEmpty(existingJson) ? "{\n}\n" : existingJson;
        foreach (var kv in updates)
        {
            string formatted = FormatDefinition(kv.Value);
            if (TryReplaceJsonEntry(text, kv.Key, formatted, out string replaced))
                text = replaced;
            else
                text = InsertJsonEntry(text, kv.Key, formatted);
        }
        return text;
    }

    public static string FormatDefinition(VfxDefinition d)
    {
        var inv = CultureInfo.InvariantCulture;
        var parts = new List<string>
        {
            $"\"Sheet\": {JsonSerializer.Serialize(d.Sheet ?? "")}",
        };
        if (!string.IsNullOrEmpty(d.Tag))
            parts.Add($"\"Tag\": {JsonSerializer.Serialize(d.Tag)}");
        if (d.Seconds.HasValue)
            parts.Add($"\"Seconds\": {FormatFloat(d.Seconds.Value, inv)}");
        parts.Add($"\"PixelSize\": {FormatFloat(d.PixelSize, inv)}");
        if (!string.IsNullOrEmpty(d.Align))
            parts.Add($"\"Align\": {JsonSerializer.Serialize(d.Align)}");
        if (d.RandomMirror)
            parts.Add("\"RandomMirror\": true");
        if (MathF.Abs(d.ScaleJitter) > 1e-6f)
            parts.Add($"\"ScaleJitter\": {FormatFloat(d.ScaleJitter, inv)}");
        if (!string.IsNullOrEmpty(d.Tint))
            parts.Add($"\"Tint\": {JsonSerializer.Serialize(d.Tint)}");
        if (MathF.Abs(d.Glow) > 1e-6f)
            parts.Add($"\"Glow\": {FormatFloat(d.Glow, inv)}");
        if (MathF.Abs(d.ArtForward) > 1e-5f)
            parts.Add($"\"ArtForward\": {FormatFloat(d.ArtForward, inv)}");
        if (MathF.Abs(d.OffsetX) > 1e-5f)
            parts.Add($"\"OffsetX\": {FormatFloat(d.OffsetX, inv)}");
        if (MathF.Abs(d.OffsetY) > 1e-5f)
            parts.Add($"\"OffsetY\": {FormatFloat(d.OffsetY, inv)}");
        return "{ " + string.Join(", ", parts) + " }";
    }

    private static string FormatFloat(float v, CultureInfo inv)
    {
        float rounded = MathF.Round(v, 4);
        if (MathF.Abs(rounded - MathF.Round(rounded)) < 1e-4f)
            return ((int)MathF.Round(rounded)).ToString(inv);
        return rounded.ToString("0.####", inv);
    }

    private static bool TryReplaceJsonEntry(string text, string key, string newValue, out string result)
    {
        result = text;
        int depth = 0, i = 0, n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                i += 2;
                while (i < n && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < n && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < n && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i = Math.Min(n, i + 2);
                continue;
            }
            if (c == '{') { depth++; i++; continue; }
            if (c == '}') { depth--; i++; continue; }
            if (c == '"')
            {
                string str = ReadJsonString(text, ref i);
                if (depth == 1 && string.Equals(str, key, StringComparison.OrdinalIgnoreCase))
                {
                    SkipWhitespaceAndComments(text, ref i);
                    if (i < n && text[i] == ':')
                    {
                        i++;
                        SkipWhitespaceAndComments(text, ref i);
                        if (i < n && text[i] == '{')
                        {
                            int objStart = i;
                            if (SkipJsonObject(text, ref i))
                            {
                                result = text.Substring(0, objStart) + newValue + text.Substring(i);
                                return true;
                            }
                        }
                    }
                }
                continue;
            }
            i++;
        }
        return false;
    }

    private static string InsertJsonEntry(string text, string key, string newValue)
    {
        int close = text.LastIndexOf('}');
        if (close < 0) return "{\n  " + JsonSerializer.Serialize(key) + ": " + newValue + "\n}\n";
        int prev = close - 1;
        while (prev >= 0 && char.IsWhiteSpace(text[prev])) prev--;
        bool needsComma = prev >= 0 && text[prev] != '{' && text[prev] != ',';
        string prefix = text.Substring(0, close).TrimEnd();
        string comma = needsComma ? "," : "";
        return $"{prefix}{comma}\n  {JsonSerializer.Serialize(key)}: {newValue}\n}}\n";
    }

    private static string ReadJsonString(string s, ref int i)
    {
        var sb = new StringBuilder();
        i++;
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '\\' && i < s.Length) { sb.Append(s[i++]); continue; }
            if (c == '"') break;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static void SkipWhitespaceAndComments(string s, ref int i)
    {
        int n = s.Length;
        while (i < n)
        {
            if (char.IsWhiteSpace(s[i])) { i++; continue; }
            if (s[i] == '/' && i + 1 < n && s[i + 1] == '/')
            {
                i += 2;
                while (i < n && s[i] != '\n') i++;
                continue;
            }
            if (s[i] == '/' && i + 1 < n && s[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < n && !(s[i] == '*' && s[i + 1] == '/')) i++;
                i = Math.Min(n, i + 2);
                continue;
            }
            break;
        }
    }

    private static bool SkipJsonObject(string s, ref int i)
    {
        if (i >= s.Length || s[i] != '{') return false;
        int depth = 0, n = s.Length;
        while (i < n)
        {
            char c = s[i];
            if (c == '/' && i + 1 < n && s[i + 1] == '/')
            {
                i += 2;
                while (i < n && s[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < n && s[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < n && !(s[i] == '*' && s[i + 1] == '/')) i++;
                i = Math.Min(n, i + 2);
                continue;
            }
            if (c == '"') { ReadJsonString(s, ref i); continue; }
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                i++;
                if (depth == 0) return true;
                continue;
            }
            i++;
        }
        return false;
    }
}
