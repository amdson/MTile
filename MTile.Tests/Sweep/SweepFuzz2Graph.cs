using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;

namespace MTile.Tests.Sweep;

// A reflection walk of a live object graph (a PlayerCharacter, an Entity): every instance
// field, private included, through base classes, structs and collections. It sees what the
// pilot's DeepHash names by hand misses — all of ActionVars, ConditionState, CombatState,
// BuildMeters, the controller ring, movement-state fields, entity brains and their Randoms.
// Two modes: a hash (cheap, per frame) and a path → value map (for a field-level diff).
//
// The walk stops at shared world objects (Simulation, ChunkMap, the registries, other
// players/entities: those are named by id only) so a player's graph is the player's own state.
public static class SweepFuzz2Graph
{
    private static readonly Type[] StopTypes =
    {
        typeof(Simulation), typeof(ChunkMap), typeof(HitboxWorld), typeof(HurtboxWorld), typeof(ForceFieldWorld),
        typeof(CombatSystem), typeof(Delegate), typeof(Type), typeof(MemberInfo), typeof(System.Threading.Tasks.Task),
    };

    // Fields whose names say render-only / scratch. Excluded only when the caller asks
    // (FilterRender), so a raw diff still shows them.
    public static readonly string[] RenderOnlyHints = { "_trail", "_tipTrail", "Anim", "anim", "Render", "render", "Telegraph", "Debug", "debug", "Scratch", "scratch", "Cache", "cache" };

    // Subtrees documented as per-frame scratch, rewritten before any read, so a rollback that
    // leaves different garbage in them is not a desync:
    //   _ctx          PlayerCharacter's pooled EnvironmentContext, refilled every Update
    //                 (EnvironmentContext.ResetCaches); its CorrectorScratch is "pure derived
    //                 data, fully rewritten every solve — never snapshot state" (CorrectorScratch.cs:11-15,
    //                 Character/Corrector/MAP.md:90). The persistent objects it points at
    //                 (Intents, Condition, Combat, Controller) are walked through their owners.
    //   _bid          RecoveryAction's bid, "reset and recomputed in every CheckPreConditions"
    //                 (Character/Action/MAP.md, Invariants).
    //   LatticePath, ReferenceTrajectory, _trail, _tipTrail: render-only leftovers (same MAPs).
    //   _hitShape     a slash's lazily built hitbox polygon: "a constant cache (pure function of
    //                 per-variant constants)" (Character/Action/MAP.md, Invariants).
    //   _corridorScratch1/-Minus1  the corridor probe's pooled output, rebuilt per query.
    //   _gripCorner, _hasGrip, _progress: movement-state render hooks (TryAnimationGrip,
    //                 AnimationProgress; ClimbStates.cs:60-65, LedgeStates.cs:36-38,
    //                 LocomotionStates.cs:202-205) zeroed by ResetTransient on restore; _inward,
    //                 WallJumpingState's "render-only flag" (WallStates.cs:145-147).
    public static readonly HashSet<string> ExcludeFields = new() { "_inward", "_gripCorner", "_hasGrip", "_progress", "_ctx", "_correctorScratch", "_bid", "_hitShape", "_corridorScratch1", "_corridorScratchMinus1", "LatticePath", "ReferenceTrajectory", "_trail", "_tipTrail" };

    private static readonly Dictionary<Type, FieldInfo[]> _fields = new();
    private static FieldInfo[] Fields(Type t)
    {
        lock (_fields)
        {
            if (_fields.TryGetValue(t, out var f)) return f;
            var l = new List<FieldInfo>();
            for (var x = t; x != null && x != typeof(object) && x != typeof(ValueType); x = x.BaseType)
                l.AddRange(x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
            return _fields[t] = l.ToArray();
        }
    }

    private sealed class Walker
    {
        public ulong H = 1469598103934665603UL;
        public Dictionary<string, string> Paths;   // null = hash only
        public bool FilterRender;
        public int MaxNodes = 200_000, Nodes;
        private readonly Dictionary<object, string> _seen = new(ReferenceEqualityComparer.Instance);
        private readonly object _root;
        public Walker(object root) => _root = root;

        private void Mix(ulong v) { H ^= v; H *= 1099511628211UL; }
        private void MixS(string s) { foreach (char c in s) Mix(c); Mix(0xFF); }
        private void Leaf(string path, ulong bits, Func<string> text)
        {
            Mix(bits);
            if (Paths != null) Paths[path] = text();
        }

        public void Visit(string path, object o, Type declared, int depth)
        {
            if (++Nodes > MaxNodes) return;
            if (o == null) { Leaf(path, 0xDEAD, () => "null"); return; }
            var t = o.GetType();
            switch (o)
            {
                case float f: Leaf(path, (uint)BitConverter.SingleToInt32Bits(f), () => f.ToString("R")); return;
                case double d: Leaf(path, (ulong)BitConverter.DoubleToInt64Bits(d), () => d.ToString("R")); return;
                case bool b: Leaf(path, b ? 1UL : 2UL, () => b.ToString()); return;
                case string s: { ulong h = 0; foreach (char c in s) h = h * 31 + c; Leaf(path, h, () => s); return; }
                case Enum e: Leaf(path, (ulong)Convert.ToInt64(e), () => e.ToString()); return;
                case EntityId id: Leaf(path, ((ulong)(uint)id.Index << 32) | (uint)id.Generation, () => id.ToString()); return;
            }
            if (t.IsPrimitive)
            {
                ulong bits = o switch { ulong u => u, char c => c, IntPtr ip => (ulong)ip.ToInt64(), UIntPtr up => up.ToUInt64(), _ => unchecked((ulong)Convert.ToInt64(o)) };
                Leaf(path, bits, () => o.ToString()); return;
            }
            if (t == typeof(decimal)) { Leaf(path, (ulong)((decimal)o).GetHashCode(), () => o.ToString()); return; }
            foreach (var st in StopTypes) if (st.IsAssignableFrom(t)) { Leaf(path, 0x57, () => "<" + t.Name + ">"); return; }
            if (!ReferenceEquals(o, _root) && (o is PlayerCharacter || o is Entity))
            {
                var idv = o is PlayerCharacter pc ? pc.Id : ((Entity)o).Id;
                Leaf(path, 0x99 ^ (((ulong)(uint)idv.Index << 32) | (uint)idv.Generation), () => $"<{t.Name} {idv}>");
                return;
            }
            if (!t.IsValueType)
            {
                // A back-reference is named by the path it was first reached at (stable across
                // two graphs whose earlier subtrees differ in size, unlike a visit counter).
                if (_seen.TryGetValue(o, out var first)) { Leaf(path, 0xAB00UL ^ StrHash(first), () => "ref->" + first); return; }
                _seen[o] = path;
            }
            if (depth > 14) { Leaf(path, 0xD0, () => "<deep>"); return; }
            if (o is IDictionary dict)
            {
                // Order-independent: an entry's hash does not depend on insertion history.
                ulong acc = 0; int n = 0;
                var sub = new List<(string K, object V)>();
                foreach (DictionaryEntry de in dict) sub.Add((KeyString(de.Key), de.Value));
                foreach (var (key, v) in sub.OrderBy(x => x.K, StringComparer.Ordinal))
                {
                    var saveH = H; H = 1469598103934665603UL;
                    Visit(path + "[" + key + "]", v, null, depth + 1);
                    ulong eh = H; H = saveH;
                    acc ^= eh * 0x9E3779B97F4A7C15UL ^ StrHash(key);
                    n++;
                }
                Leaf(path + ".#", acc ^ (ulong)n, () => "count " + n);
                return;
            }
            if (o is IEnumerable en && !(o is string))
            {
                bool unordered = IsSet(t);
                if (unordered)
                {
                    var items = new List<string>();
                    foreach (var x in en) items.Add(KeyString(x));
                    items.Sort(StringComparer.Ordinal);
                    ulong acc = 0; foreach (var s in items) acc = acc * 1099511628211UL ^ StrHash(s);
                    Leaf(path + ".{}", acc, () => "{" + string.Join(",", items.Take(20)) + (items.Count > 20 ? ",…" : "") + "} n=" + items.Count);
                    return;
                }
                int i = 0;
                foreach (var x in en)
                {
                    if (i >= 4096) break;
                    Visit(path + "[" + i + "]", x, null, depth + 1);
                    i++;
                }
                Leaf(path + ".n", (ulong)i, () => i.ToString());
                return;
            }
            foreach (var fi in Fields(t))
            {
                if (ExcludeFields.Contains(Clean(fi.Name))) continue;
                if (FilterRender && RenderOnlyHints.Any(h => fi.Name.Contains(h))) continue;
                object v;
                try { v = fi.GetValue(o); } catch { continue; }
                Visit(path + "." + Clean(fi.Name), v, fi.FieldType, depth + 1);
            }
        }

        private static bool IsSet(Type t)
        {
            foreach (var i in t.GetInterfaces())
                if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ISet<>)) return true;
            return false;
        }
        private static string KeyString(object k) => k switch
        {
            null => "null",
            float f => f.ToString("R"),
            _ => k.ToString(),
        };
        private static ulong StrHash(string s) { ulong h = 1469598103934665603UL; foreach (char c in s) { h ^= c; h *= 1099511628211UL; } return h; }
    }

    private static string Clean(string n) => n.StartsWith("<") && n.Contains(">k__BackingField") ? n[1..n.IndexOf('>')] : n;

    public static ulong Hash(object root, bool filterRender = false)
    {
        var w = new Walker(root) { FilterRender = filterRender };
        w.Visit("", root, root.GetType(), 0);
        return w.H;
    }

    public static Dictionary<string, string> Paths(object root, bool filterRender = false)
    {
        var w = new Walker(root) { Paths = new Dictionary<string, string>(), FilterRender = filterRender };
        w.Visit("", root, root.GetType(), 0);
        return w.Paths;
    }

    // Hash of every player and every entity (by id), in canonical order.
    public static ulong SimHash(Simulation sim, bool filterRender = false)
    {
        ulong h = sim.Checksum();
        void Mix(ulong v) { h ^= v; h *= 1099511628211UL; }
        foreach (var p in SweepFuzz2.Players(sim)) Mix(Hash(p, filterRender));
        foreach (var e in sim.Entities) { Mix(((ulong)(uint)e.Id.Index << 32) | (uint)e.Id.Generation); Mix(Hash(e, filterRender)); }
        return h;
    }

    public static Dictionary<string, string> SimPaths(Simulation sim, bool filterRender = false)
    {
        var all = new Dictionary<string, string>();
        var ps = SweepFuzz2.Players(sim);
        for (int i = 0; i < ps.Count; i++) foreach (var kv in Paths(ps[i], filterRender)) all[$"P{i + 1}{kv.Key}"] = kv.Value;
        foreach (var e in sim.Entities) foreach (var kv in Paths(e, filterRender)) all[$"{e.Kind}#{e.Id}{kv.Key}"] = kv.Value;
        return all;
    }

    public static List<string> Diff(Dictionary<string, string> a, Dictionary<string, string> b, int max = 40)
    {
        var o = new List<string>();
        foreach (var k in a.Keys.Union(b.Keys).OrderBy(x => x, StringComparer.Ordinal))
        {
            a.TryGetValue(k, out var va); b.TryGetValue(k, out var vb);
            if (va != vb) { o.Add($"{k}: {va ?? "<absent>"} | {vb ?? "<absent>"}"); if (o.Count >= max) break; }
        }
        return o;
    }
}
