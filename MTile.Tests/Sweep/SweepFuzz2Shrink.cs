using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using static MTile.Tests.Sweep.SweepFuzzHarness;

namespace MTile.Tests.Sweep;

// Delta-debugging shrinker for recorded fuzz input scripts, plus a compact text codec so a
// shrunk script can be pasted into a stand-alone repro test.
//
// A script is PlayerInput[player][frame]; frames past its end replay as neutral input with the
// cursor held. "Neutral" keeps the mouse where it was (buttons off), so the cursor never jumps.
// The predicate is "the target invariant still trips" (kind + player), run on a fresh sim.
public static class SweepFuzz2Shrink
{
    // ── codec ──
    // Player scripts separated by '|'. Each token: count*flagsHex@mx,my[~gx,gy] (floats "R").
    private static int Flags(in PlayerInput p)
    {
        int f = 0; int b = 0;
        void B(bool v) { if (v) f |= 1 << b; b++; }
        B(p.Left); B(p.Right); B(p.Up); B(p.Down); B(p.LeftClick); B(p.RightClick); B(p.Space); B(p.Shift);
        B(p.F); B(p.R); B(p.P); B(p.Num1); B(p.Num2); B(p.Num3); B(p.Num4); B(p.Num5);
        return f;
    }
    private static PlayerInput FromFlags(int f, Vector2 m, Vector2 g)
    {
        bool B(int i) => (f & (1 << i)) != 0;
        return new PlayerInput
        {
            Left = B(0), Right = B(1), Up = B(2), Down = B(3), LeftClick = B(4), RightClick = B(5), Space = B(6), Shift = B(7),
            F = B(8), R = B(9), P = B(10), Num1 = B(11), Num2 = B(12), Num3 = B(13), Num4 = B(14), Num5 = B(15),
            MouseWorldPosition = m, MouseGesturePosition = g,
        };
    }
    public static bool Same(in PlayerInput a, in PlayerInput b)
        => Flags(a) == Flags(b) && a.MouseWorldPosition == b.MouseWorldPosition && a.MouseGesturePosition == b.MouseGesturePosition;
    public static bool IsNeutral(in PlayerInput a) => Flags(a) == 0;

    private static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
    public static string Encode(PlayerInput[][] script)
    {
        var sb = new StringBuilder();
        for (int p = 0; p < script.Length; p++)
        {
            if (p > 0) sb.Append('|');
            var s = script[p];
            int i = 0; bool first = true;
            while (i < s.Length)
            {
                int j = i + 1; while (j < s.Length && Same(s[j], s[i])) j++;
                if (!first) sb.Append(';'); first = false;
                var m = s[i].MouseWorldPosition; var g = s[i].MouseGesturePosition;
                sb.Append(j - i).Append('*').Append(Flags(s[i]).ToString("x")).Append('@').Append(F(m.X)).Append(',').Append(F(m.Y));
                if (g != m) sb.Append('~').Append(F(g.X)).Append(',').Append(F(g.Y));
                i = j;
            }
        }
        return sb.ToString();
    }
    public static PlayerInput[][] Decode(string text)
    {
        var players = text.Split('|');
        var o = new PlayerInput[players.Length][];
        for (int p = 0; p < players.Length; p++)
        {
            var l = new List<PlayerInput>();
            foreach (var tok in players[p].Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int star = tok.IndexOf('*'), at = tok.IndexOf('@'), tl = tok.IndexOf('~');
                int n = int.Parse(tok[..star]);
                int f = int.Parse(tok[(star + 1)..at], NumberStyles.HexNumber);
                string ms = tl < 0 ? tok[(at + 1)..] : tok[(at + 1)..tl];
                var mp = ms.Split(','); var m = new Vector2(float.Parse(mp[0], CultureInfo.InvariantCulture), float.Parse(mp[1], CultureInfo.InvariantCulture));
                var g = m;
                if (tl >= 0) { var gp = tok[(tl + 1)..].Split(','); g = new Vector2(float.Parse(gp[0], CultureInfo.InvariantCulture), float.Parse(gp[1], CultureInfo.InvariantCulture)); }
                var pi = FromFlags(f, m, g);
                for (int k = 0; k < n; k++) l.Add(pi);
            }
            o[p] = l.ToArray();
        }
        return o;
    }

    // ── shrinking ──
    public sealed class Target
    {
        public string Kind; public string PlayerTag;   // e.g. "P1" or null (any)
        public bool Matches(Violation v) => v.Kind == Kind && (PlayerTag == null || v.Detail.StartsWith(PlayerTag + " ") || v.Detail.Contains(" " + PlayerTag + " "));
        public override string ToString() => Kind + (PlayerTag != null ? "/" + PlayerTag : "");
    }

    public static PlayerInput[][] Copy(PlayerInput[][] s) => s.Select(x => (PlayerInput[])x.Clone()).ToArray();

    // Returns the frame the target trips at, or -1. `slack` neutral frames run past the script.
    public static int Trips(SweepFuzz2.Spec spec, PlayerInput[][] script, Target tgt, int slack)
    {
        int frames = script.Max(x => x.Length) + slack;
        var (v, _) = SweepFuzz2.Run(spec, script, frames, stopKind: tgt.Kind, cap: 50);
        var hit = v.FirstOrDefault(tgt.Matches);
        return hit == null ? -1 : hit.Frame;
    }

    public sealed class Result
    {
        public PlayerInput[][] Script; public int TripFrame; public int Evals; public int OrigLength; public int NonNeutral;
        public string Encoded => Encode(Script);
    }

    public static Result Shrink(SweepFuzz2.Spec spec, PlayerInput[][] script, Target tgt, int slack = 120, int budget = 300, Action<string> log = null)
    {
        int evals = 0;
        int Try(PlayerInput[][] s) { evals++; return Trips(spec, s, tgt, slack); }
        var cur = Copy(script);
        int trip = Try(cur);
        if (trip < 0) throw new InvalidOperationException($"target {tgt} does not trip on the original script");
        var res = new Result { OrigLength = cur[0].Length };
        log?.Invoke($"shrink {tgt}: trips at {trip} on the original ({cur[0].Length} frames)");

        // 1. Cut everything after the trip frame.
        var cut = cur.Select(p => p.Take(Math.Min(p.Length, trip + 1)).ToArray()).ToArray();
        int t1 = Try(cut);
        if (t1 >= 0) { cur = cut; trip = t1; }

        // 2. Shortest prefix (binary search; the tail after the prefix is neutral).
        int lo = 0, hi = cur[0].Length;
        while (lo < hi && evals < budget)
        {
            int mid = (lo + hi) / 2;
            var pre = cur.Select(p => p.Take(mid).Concat(Enumerable.Repeat(SweepFuzz2.Neutral(p[Math.Max(0, mid - 1)]), Math.Max(0, trip + 1 - mid))).ToArray()).ToArray();
            int tm = Try(pre);
            if (tm >= 0) { hi = mid; } else lo = mid + 1;
        }
        {
            var pre = cur.Select(p => p.Take(hi).Concat(Enumerable.Repeat(SweepFuzz2.Neutral(p[Math.Max(0, hi - 1)]), Math.Max(0, trip + 1 - hi))).ToArray()).ToArray();
            int tp = Try(pre);
            if (tp >= 0) { cur = pre; trip = tp; log?.Invoke($"  prefix: decisive input ends by frame {hi}"); }
        }

        // 3. Whole players neutral (except the target's)?
        for (int p = 0; p < cur.Length && evals < budget; p++)
        {
            if (cur[p].All(x => IsNeutral(x))) continue;
            var c = Copy(cur);
            for (int f = 0; f < c[p].Length; f++) c[p][f] = SweepFuzz2.Neutral(c[p][f]);
            int tp = Try(c);
            if (tp >= 0) { cur = c; trip = tp; log?.Invoke($"  P{p + 1}'s input is irrelevant"); }
        }

        // 4. ddmin: neutralise chunks, halving the chunk size.
        int len = cur[0].Length;
        for (int size = Math.Max(1, len / 2); size >= 1 && evals < budget; size /= 2)
        {
            bool any = false;
            for (int p = 0; p < cur.Length && evals < budget; p++)
                for (int s = 0; s < cur[p].Length && evals < budget; s += size)
                {
                    int e = Math.Min(cur[p].Length, s + size);
                    bool allNeutral = true; for (int f = s; f < e; f++) if (!IsNeutral(cur[p][f])) { allNeutral = false; break; }
                    if (allNeutral) continue;
                    var c = Copy(cur);
                    for (int f = s; f < e; f++) c[p][f] = SweepFuzz2.Neutral(c[p][f]);
                    int tp = Try(c);
                    if (tp >= 0) { cur = c; trip = tp; any = true; }
                }
            log?.Invoke($"  ddmin size {size}: {(any ? "reduced" : "no change")}, {cur.Sum(p => p.Count(x => !IsNeutral(x)))} non-neutral frames, evals {evals}");
            if (size == 1) break;
        }

        // 5. Cursor: on neutral frames copy the previous frame's cursor (fewer distinct tokens).
        if (evals < budget)
        {
            var c = Copy(cur);
            for (int p = 0; p < c.Length; p++)
                for (int f = 1; f < c[p].Length; f++)
                    if (IsNeutral(c[p][f])) c[p][f] = SweepFuzz2.Neutral(c[p][f - 1]);
            int tp = Try(c);
            if (tp >= 0) { cur = c; trip = tp; }
        }

        // 6. Trim trailing neutral frames.
        int last = 0;
        for (int p = 0; p < cur.Length; p++) for (int f = 0; f < cur[p].Length; f++) if (!IsNeutral(cur[p][f])) last = Math.Max(last, f + 1);
        {
            var c = cur.Select(p => p.Take(Math.Max(1, last)).ToArray()).ToArray();
            int tp = Try(c);
            if (tp >= 0) { cur = c; trip = tp; }
        }
        res.Script = cur; res.TripFrame = trip; res.Evals = evals;
        res.NonNeutral = cur.Sum(p => p.Count(x => !IsNeutral(x)));
        log?.Invoke($"  done: {cur[0].Length} frames, {res.NonNeutral} non-neutral, trips at {trip}, {evals} evals");
        return res;
    }

    // Human-readable summary of a script: runs of non-neutral input.
    public static string Describe(PlayerInput[][] s)
    {
        var sb = new StringBuilder();
        for (int p = 0; p < s.Length; p++)
        {
            int i = 0;
            while (i < s[p].Length)
            {
                if (IsNeutral(s[p][i])) { i++; continue; }
                int j = i + 1; while (j < s[p].Length && Flags(s[p][j]) == Flags(s[p][i])) j++;
                var x = s[p][i];
                var keys = new List<string>();
                if (x.Left) keys.Add("L"); if (x.Right) keys.Add("R"); if (x.Up) keys.Add("U"); if (x.Down) keys.Add("D");
                if (x.LeftClick) keys.Add("LMB"); if (x.RightClick) keys.Add("RMB"); if (x.Space) keys.Add("Space"); if (x.Shift) keys.Add("Shift");
                if (x.F) keys.Add("F"); if (x.R) keys.Add("Rkey"); if (x.P) keys.Add("Pkey");
                if (x.Num1) keys.Add("1"); if (x.Num2) keys.Add("2"); if (x.Num3) keys.Add("3"); if (x.Num4) keys.Add("4"); if (x.Num5) keys.Add("5");
                sb.Append($"  P{p + 1} f{i}-{j - 1}: {string.Join("+", keys)} @({x.MouseWorldPosition.X:F0},{x.MouseWorldPosition.Y:F0})\n");
                i = j;
            }
        }
        return sb.ToString();
    }
}
