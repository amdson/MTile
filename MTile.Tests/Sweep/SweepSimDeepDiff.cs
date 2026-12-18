using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace MTile.Tests.Sweep;

// Reflection deep-diff of two object graphs (usually two Simulations). Walks every instance
// field, private ones included, of both graphs in parallel and reports the paths whose values
// differ. Floats compare by bits. Non-array collections compare in ENUMERATION order (which is
// what any sim code enumerating them sees), so a Dictionary whose contents match but whose
// order differs is reported too — tagged "(order)" when the multisets agree.
//
// It is far wider than Simulation.Checksum or SweepFuzzHarness.DeepHash: anything reachable
// from the Simulation object, which is exactly the set of state a rollback must restore.
// Delegates/events, Type/reflection objects and pointers are skipped.
public static class SweepSimDeepDiff
{
    public sealed class Options
    {
        public int MaxDiffs = 40;
        public int MaxDepth = 400;
        // Field-name substrings (matched against "Type.field") to skip.
        public HashSet<string> SkipFields = new();
    }

    private sealed class Path
    {
        public readonly Path Parent; public readonly string Name;
        public Path(Path p, string n) { Parent = p; Name = n; }
        public override string ToString()
        {
            var parts = new List<string>();
            for (var p = this; p != null; p = p.Parent) parts.Add(p.Name);
            parts.Reverse();
            return string.Join("", parts);
        }
    }

    public static List<string> Diff(object a, object b, Options opt = null)
    {
        opt ??= new Options();
        var diffs = new List<string>();
        var seen = new Seen(null);
        Walk(a, b, new Path(null, a?.GetType().Name ?? "root"), 0, diffs, seen, opt);
        return diffs;
    }

    // Object pairings made so far (A-graph object -> B-graph object), layered so a collection
    // compared in the wrong order can be retried without polluting the pairings.
    private sealed class Seen
    {
        private readonly Dictionary<object, object> _map = new(ReferenceEqualityComparer.Instance);
        private readonly Seen _parent;
        public Seen(Seen parent) { _parent = parent; }
        public bool TryGetValue(object a, out object b)
        {
            for (var s = this; s != null; s = s._parent) if (s._map.TryGetValue(a, out b)) return true;
            b = null; return false;
        }
        public void Set(object a, object b) => _map[a] = b;
        public void MergeIntoParent() { foreach (var kv in _map) _parent._map[kv.Key] = kv.Value; }
    }

    private static readonly Dictionary<Type, FieldInfo[]> FieldCache = new();

    private static FieldInfo[] Fields(Type t)
    {
        lock (FieldCache)
        {
            if (FieldCache.TryGetValue(t, out var f)) return f;
            var list = new List<FieldInfo>();
            for (var c = t; c != null && c != typeof(object); c = c.BaseType)
                list.AddRange(c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
            f = list.ToArray();
            FieldCache[t] = f;
            return f;
        }
    }

    private static bool Skip(Type t) =>
        typeof(Delegate).IsAssignableFrom(t) || typeof(Type).IsAssignableFrom(t) || typeof(MemberInfo).IsAssignableFrom(t)
        || t.IsPointer || t == typeof(IntPtr) || t == typeof(UIntPtr) || typeof(System.Threading.Thread).IsAssignableFrom(t)
        || t.FullName?.StartsWith("System.Runtime") == true || t.FullName?.StartsWith("System.Reflection") == true;

    private static bool Leaf(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal);

    private static bool LeafEqual(object a, object b)
    {
        if (a is float fa && b is float fb) return BitConverter.SingleToInt32Bits(fa) == BitConverter.SingleToInt32Bits(fb);
        if (a is double da && b is double db) return BitConverter.DoubleToInt64Bits(da) == BitConverter.DoubleToInt64Bits(db);
        return Equals(a, b);
    }

    private static void Add(List<string> diffs, Options opt, Path p, string what)
    {
        if (diffs.Count < opt.MaxDiffs) diffs.Add($"{p}: {what}");
        else if (diffs.Count == opt.MaxDiffs) diffs.Add("... (more)");
    }

    private static void Walk(object a, object b, Path p, int depth, List<string> diffs, Seen seen, Options opt)
    {
        if (diffs.Count > opt.MaxDiffs) return;
        if (a == null || b == null)
        {
            if (a != null || b != null) Add(diffs, opt, p, $"null mismatch ({Show(a)} vs {Show(b)})");
            return;
        }
        var t = a.GetType();
        if (t != b.GetType()) { Add(diffs, opt, p, $"type {t.Name} vs {b.GetType().Name}"); return; }
        if (Skip(t)) return;
        if (Leaf(t)) { if (!LeafEqual(a, b)) Add(diffs, opt, p, $"{Show(a)} vs {Show(b)}"); return; }
        if (!t.IsValueType)
        {
            if (ReferenceEquals(a, b)) return;          // shared (static / config) object
            if (seen.TryGetValue(a, out var mapped))
            {
                // Already compared. The two graphs must still pair the same objects: a list
                // whose slot k holds object X in one sim and object Y in the other is an
                // order/identity difference even when X and Y compared equal elsewhere.
                if (!ReferenceEquals(mapped, b)) Add(diffs, opt, p, $"aliasing: this slot pairs a {t.Name} already paired with a different object elsewhere (order or identity differs)");
                return;
            }
            seen.Set(a, b);
        }
        if (depth > opt.MaxDepth) { Add(diffs, opt, p, "max depth"); return; }

        if (a is Array arrA)
        {
            var arrB = (Array)b;
            if (arrA.Length != arrB.Length) { Add(diffs, opt, p, $"length {arrA.Length} vs {arrB.Length}"); return; }
            var et = t.GetElementType();
            if (et.IsPrimitive && arrA.Rank == 1)
            {
                // Fast path: bytewise.
                int n = Buffer.ByteLength(arrA);
                var ba = new byte[n]; var bb = new byte[n];
                Buffer.BlockCopy(arrA, 0, ba, 0, n); Buffer.BlockCopy(arrB, 0, bb, 0, n);
                if (!ba.AsSpan().SequenceEqual(bb))
                {
                    int sz = n / Math.Max(1, arrA.Length);
                    int i = 0; while (i < n && ba[i] == bb[i]) i++;
                    int idx = i / Math.Max(1, sz);
                    Add(diffs, opt, new Path(p, $"[{idx}]"), $"{Show(arrA.GetValue(idx))} vs {Show(arrB.GetValue(idx))}");
                }
                return;
            }
            var ea = arrA.Cast<object>().ToArray(); var eb = arrB.Cast<object>().ToArray();
            for (int i = 0; i < ea.Length; i++)
                Walk(ea[i], eb[i], new Path(p, ea[i] != null && !ea[i].GetType().IsValueType ? $"[{i}]<{ea[i].GetType().Name}>" : $"[{i}]"), depth + 1, diffs, seen, opt);
            return;
        }

        // Generic collections (not arrays): compare in enumeration order.
        if (a is IEnumerable ena && IsCollection(t))
        {
            var la = ena.Cast<object>().ToList();
            var lb = ((IEnumerable)b).Cast<object>().ToList();
            if (la.Count != lb.Count) { Add(diffs, opt, p, $"count {la.Count} vs {lb.Count}"); return; }
            var sub = new List<string>();
            var trial = new Seen(seen);
            for (int i = 0; i < la.Count; i++)
                Walk(la[i], lb[i], new Path(p, $"#{i}<{la[i]?.GetType().Name}>"), depth + 1, sub, trial, opt);
            if (sub.Count == 0) trial.MergeIntoParent();
            if (sub.Count > 0)
            {
                // Same multiset in a different order? (only cheap to tell for leaf-ish items)
                bool sameSet = la.Count < 2000 && la.All(x => lb.Any(y => Diff(x, y, new Options { MaxDiffs = 1 }).Count == 0));
                if (sameSet) Add(diffs, opt, p, $"(order) same {la.Count} items in a different enumeration order; first: {sub[0]}");
                else foreach (var s in sub) { if (diffs.Count > opt.MaxDiffs) break; diffs.Add(s); }
            }
            return;
        }

        foreach (var f in Fields(t))
        {
            if (Skip(f.FieldType)) continue;
            string key = $"{f.DeclaringType?.Name}.{f.Name}";
            if (opt.SkipFields.Any(s => key.Contains(s))) continue;
            object va, vb;
            try { va = f.GetValue(a); vb = f.GetValue(b); } catch { continue; }
            Walk(va, vb, new Path(p, "." + CleanName(f.Name)), depth + 1, diffs, seen, opt);
        }
    }

    private static bool IsCollection(Type t)
    {
        if (!t.IsGenericType) return false;
        var g = t.GetGenericTypeDefinition();
        return g == typeof(List<>) || g == typeof(Dictionary<,>) || g == typeof(HashSet<>) || g == typeof(Queue<>)
            || g == typeof(Stack<>) || g == typeof(SortedDictionary<,>) || g == typeof(SortedSet<>) || g == typeof(LinkedList<>)
            || g == typeof(SortedList<,>);
    }

    private static string CleanName(string n) => n.StartsWith("<") && n.Contains(">k__BackingField") ? n[1..n.IndexOf('>')] : n;

    private static string Show(object o) => o switch
    {
        null => "null",
        float f => f.ToString("R"),
        string s => $"\"{s}\"",
        _ => o.ToString(),
    };
}
