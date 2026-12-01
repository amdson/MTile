using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;

namespace MTile.Tests;

// Scratch harness (Zzz: excluded from every test group). Brute-force search for movement
// affordance bugs: enumerate small terrain motifs x a few input scripts, run each headless,
// and flag violations of properties that need no hand-written expected answer:
//
//   CSPACE   two terrains whose body-reachable free space is identical gave different runs
//            (a probe read tiles the body can never touch — the overcrop bug's shape)
//   MIRROR   the left/right mirrored scene gave a different run
//   PHASE    starting 4 px back changed the outcome class
//   DEAD     Up held at a climbable top (rise <= CorridorMaxRise, body fits on it) and
//            nothing ever bid
//   POINTLESS a maneuver state ran and ended where it began
//   LOWGRAB  a ledge hang with the floor in standing reach
//   FLICKER  a state entered 4+ times / 10+ transitions under piecewise-constant input
//   HANGAIR  ended motionless in FallingState
//   EMBED    ended overlapping solid tiles
//
// Run:  MTILE_AFFORD_OUT=<dir> dotnet test --filter FullyQualifiedName~ZzzAffordanceSearch
// Env:  MTILE_AFFORD_LIMIT=<n> caps scenes per family (smoke run).
public class ZzzAffordanceSearch
{
    private const int TS = Chunk.TileSize;
    private const int Cols = 40, Rows = 12, FloorRow = 9;
    private const float Dt = 1f / 60f;
    private const int Frames = 240;
    // Off-grid start: an x exactly on a lattice cell boundary (k * 2.75) is a measure-zero case
    // where floor() snapping is not mirror-symmetric; it swamped MIRROR with artefacts.
    private const float StartJitter = 0.37f;

    private static readonly string[] Maneuvers =
        { "LedgeGrabState", "LedgePullState", "DropdownState", "ArcJumpState", "MantleState", "ParkourState", "StairClimbState" };

    private sealed record Scene(string Family, string Key, bool[,] Solid, float StartX, float StartY, int FeatureCol);
    private sealed record ScriptDef(string Name, Func<bool, InputScript> Build, bool HoldsUp, bool PhaseOk = true);
    private sealed record RunSum(string Seq, float X, float Y, string Final, int Transitions, SimFrame[] Trace);

    private static PlayerInput In(bool mirror, bool right = false, bool left = false, bool up = false, bool down = false)
        => new PlayerInput { Right = mirror ? left : right, Left = mirror ? right : left, Up = up, Down = down };

    private static readonly ScriptDef[] ApproachScripts =
    {
        new("R",          m => InputScript.Always(In(m, right: true)), false),
        new("R+U",        m => InputScript.Always(In(m, right: true, up: true)), true),
        new("R,then+U",   m => new InputScript().For(80, In(m, right: true)).Forever(In(m, right: true, up: true)), true),
        new("R,stop,U",   m => new InputScript().For(80, In(m, right: true)).For(15, In(m)).Forever(In(m, up: true)), true),
        new("R,stop,tapU",m => new InputScript().For(80, In(m, right: true)).For(15, In(m)).For(3, In(m, up: true)).Forever(In(m)), false),
    };

    private static readonly ScriptDef[] DescentScripts =
    {
        new("R",          m => InputScript.Always(In(m, right: true)), false),
        new("D",          m => InputScript.Always(In(m, down: true)), false, PhaseOk: false),
        new("R+D",        m => InputScript.Always(In(m, right: true, down: true)), false),
        new("R,then D",   m => new InputScript().For(20, In(m, right: true)).Forever(In(m, down: true)), false, PhaseOk: false),
        new("R,tapD",     m => new InputScript().For(20, In(m, right: true)).For(12, In(m, down: true)).Forever(In(m)), false, PhaseOk: false),
    };

    // ── scenes ────────────────────────────────────────────────────────────────

    private static bool[,] Blank()
    {
        var s = new bool[Cols, Rows];
        for (int c = 0; c < Cols; c++) for (int r = FloorRow; r < Rows; r++) s[c, r] = true;
        return s;
    }

    // Approach: flat floor, a 2-col x 5-row motif five tiles ahead of the body.
    private static IEnumerable<Scene> ApproachScenes()
    {
        const int wc = 22, wRows = 5, wCols = 2;
        for (int bits = 0; bits < 1 << (wRows * wCols); bits++)
        {
            var s = Blank();
            var key = new StringBuilder();
            for (int r = 0; r < wRows; r++)
            {
                for (int c = 0; c < wCols; c++)
                {
                    bool on = (bits >> (r * wCols + c) & 1) != 0;
                    s[wc + c, FloorRow - wRows + r] = on;
                    key.Append(on ? 'X' : '.');
                }
                if (r < wRows - 1) key.Append('/');
            }
            yield return new Scene("approach", key.ToString(), s, 17 * TS + TS * 0.5f + StartJitter, FloorRow * TS - SimRunner.StandRest, wc);
        }
    }

    // Descent: body on a plateau h tiles high; the three columns past its edge are stacks
    // of height 0..h-1 (a staircase/pit profile), then flat floor.
    private static IEnumerable<Scene> DescentScenes()
    {
        const int edge = 20;
        for (int h = 1; h <= 5; h++)
            for (int a = 0; a < h; a++) for (int b = 0; b <= h; b++) for (int d = 0; d <= h; d++)
            {
                var s = Blank();
                for (int c = 0; c < edge; c++) for (int r = FloorRow - h; r < FloorRow; r++) s[c, r] = true;
                int[] hs = { a, b, d };
                for (int i = 0; i < 3; i++) for (int r = FloorRow - hs[i]; r < FloorRow; r++) s[edge + i, r] = true;
                yield return new Scene("descent", $"h{h}:{a}{b}{d}", s, (edge - 2) * TS + TS * 0.5f + StartJitter,
                    (FloorRow - h) * TS - SimRunner.StandRest, edge);
            }
    }

    private static ChunkMap Build(bool[,] solid, bool mirror)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Cols; c++) sb.Append(solid[mirror ? Cols - 1 - c : c, r] ? 'X' : '.');
            sb.Append('\n');
        }
        return SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
    }

    private static RunSum Run(Scene sc, ScriptDef script, bool mirror, float dx)
    {
        float x = sc.StartX + dx;
        if (mirror) x = Cols * TS - x;
        var tr = SimRunner.Run(new SimConfig
        {
            Terrain = Build(sc.Solid, mirror), StartPosition = new Vector2(x, sc.StartY),
            Script = script.Build(mirror), Frames = Frames, Dt = Dt,
        });
        var seq = new List<string>();
        int trans = 0;
        foreach (var f in tr)
        {
            string st = f.State.Replace("State", "");
            if (seq.Count == 0 || seq[^1] != st) { seq.Add(st); trans++; }
        }
        float fx = mirror ? Cols * TS - tr[^1].X : tr[^1].X;
        return new RunSum(string.Join(">", seq), fx - dx, tr[^1].Y, tr[^1].State, trans, tr);
    }

    // ── body-fit space ────────────────────────────────────────────────────────

    private static readonly (int dx, int dy)[] BodyMask = BuildMask();
    private static (int, int)[] BuildMask()
    {
        var v = PlayerCharacter.CreateBodyPolygon().GetVertices(Vector2.Zero);
        var m = new List<(int, int)>();
        for (int dy = -14; dy <= 14; dy++)
            for (int dx = -8; dx <= 8; dx++)
            {
                // inner ~88% of the hull: a position is infeasible only if the real body overlaps
                var p = new Vector2(dx * 1.14f, dy * 1.14f);
                bool pos = false, neg = false;
                for (int i = 0; i < v.Length; i++)
                {
                    var a = v[i]; var b = v[(i + 1) % v.Length];
                    float cr = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
                    if (cr > 0) pos = true; else if (cr < 0) neg = true;
                }
                if (!(pos && neg)) m.Add((dx, dy));
            }
        return m.ToArray();
    }

    private static bool Fits(bool[,] solid, int px, int py)
    {
        foreach (var (dx, dy) in BodyMask)
        {
            int x = px + dx, y = py + dy;
            if (x < 0 || y < 0) continue;
            int c = x / TS, r = y / TS;
            if (c >= Cols || r >= Rows) continue;
            if (solid[c, r]) return false;
        }
        return true;
    }

    // Flood of body-centre positions reachable from the start (any direction: this is
    // "where could the body ever be", not "what can it reach under gravity").
    private static (ulong hash, HashSet<int> set) Reachable(Scene sc)
    {
        int x0 = (int)sc.StartX - 14, x1 = (sc.FeatureCol + 6) * TS, y0 = 0, y1 = FloorRow * TS;
        int w = x1 - x0 + 1;
        var seen = new HashSet<int>();
        var q = new Queue<(int, int)>();
        void Push(int x, int y)
        {
            if (x < x0 || x > x1 || y < y0 || y > y1) return;
            int id = (y - y0) * w + (x - x0);
            if (!seen.Add(id)) return;
            if (!Fits(sc.Solid, x, y)) { seen.Remove(id); _blocked.Add(id); return; }
            q.Enqueue((x, y));
        }
        _blocked.Clear();
        Push((int)sc.StartX, (int)sc.StartY);
        while (q.Count > 0)
        {
            var (x, y) = q.Dequeue();
            foreach (var (ax, ay) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                int nx = x + ax, ny = y + ay;
                if (nx < x0 || nx > x1 || ny < y0 || ny > y1) continue;
                int id = (ny - y0) * w + (nx - x0);
                if (seen.Contains(id) || _blocked.Contains(id)) continue;
                Push(nx, ny);
            }
        }
        ulong h = 1469598103934665603UL;
        foreach (int id in seen.OrderBy(i => i)) { h ^= (ulong)id; h *= 1099511628211UL; }
        return (h, seen);
    }
    [ThreadStatic] private static HashSet<int> _blockedTs;
    private static HashSet<int> _blocked => _blockedTs ??= new HashSet<int>();

    private static bool ReachableAt(Scene sc, HashSet<int> set, int x, int y)
    {
        int x0 = (int)sc.StartX - 14, x1 = (sc.FeatureCol + 6) * TS, y1 = FloorRow * TS;
        if (x < x0 || x > x1 || y < 0 || y > y1) return false;
        return set.Contains(y * (x1 - x0 + 1) + (x - x0));
    }

    // ── the search ────────────────────────────────────────────────────────────

    [Fact]
    public void Search()
    {
        string outDir = Environment.GetEnvironmentVariable("MTILE_AFFORD_OUT") ?? Path.GetTempPath();
        int limit = int.TryParse(Environment.GetEnvironmentVariable("MTILE_AFFORD_LIMIT"), out var l) ? l : int.MaxValue;
        var viol = new List<(string prop, string family, string script, string key, string sig, string detail)>();
        var sw = Stopwatch.StartNew();
        int runs = 0;

        foreach (var (scenes, scripts) in new[] { (ApproachScenes().Take(limit).ToList(), ApproachScripts),
                                                 (DescentScenes().Take(limit).ToList(), DescentScripts) })
        {
            var classes = new Dictionary<ulong, List<(Scene sc, RunSum[] res)>>();
            int n = 0;
            var gate = new object();
            System.Threading.Tasks.Parallel.ForEach(scenes, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, sc =>
            {
                if (!Fits(sc.Solid, (int)sc.StartX, (int)sc.StartY)) return;   // motif on the start
                var (hash, set) = Reachable(sc);
                var res = new RunSum[scripts.Length];
                for (int si = 0; si < scripts.Length; si++)
                {
                    var s = scripts[si];
                    var b = res[si] = Run(sc, s, false, 0f);
                    var m = Run(sc, s, true, 0f);
                    var p = s.PhaseOk ? Run(sc, s, false, -4f) : b;
                    System.Threading.Interlocked.Add(ref runs, 3);
                    void V(string prop, string sig, string detail) { lock (gate) viol.Add((prop, sc.Family, s.Name, sc.Key, sig, detail)); }

                    if (b.Seq != m.Seq || MathF.Abs(b.X - m.X) > 1.5f || MathF.Abs(b.Y - m.Y) > 1.5f)
                        V("MIRROR", $"{b.Seq} || {m.Seq}", $"end ({b.X:F1},{b.Y:F1}) vs mirrored ({m.X:F1},{m.Y:F1})");

                    string Class(RunSum r) => $"{r.Final}@row{(int)MathF.Floor(r.Y / TS)}{(r.X > (sc.FeatureCol + 3) * TS ? " past" : "")} via {string.Join("+", Maneuvers.Where(k => r.Seq.Contains(k.Replace("State", ""))).Select(k => k.Replace("State", "")))}";
                    if (Class(b) != Class(p)) V("PHASE", $"{Class(b)} || {Class(p)}", $"{b.Seq} || {p.Seq}");

                    Inspect(sc, s, b, set, V);
                }
                lock (gate)
                {
                    if (!classes.TryGetValue(hash, out var list)) classes[hash] = list = new();
                    list.Add((sc, res));
                    if (++n % 50 == 0)
                        File.WriteAllText(Path.Combine(outDir, "afford_progress.txt"), $"{scenes[0].Family} {n}/{scenes.Count} runs={runs} t={sw.Elapsed.TotalSeconds:F0}s\n");
                }
            });

            // Determinism spot-check: the parallel pass must match a sequential re-run.
            foreach (var e in classes.Values.SelectMany(v => v).OrderBy(e => e.sc.Key).Where((_, k) => k % 40 == 0))
                for (int si = 0; si < scripts.Length; si++)
                {
                    var again = Run(e.sc, scripts[si], false, 0f);
                    if (again.Seq != e.res[si].Seq || MathF.Abs(again.X - e.res[si].X) > 0.01f)
                        viol.Add(("NONDETERMINISTIC", e.sc.Family, scripts[si].Name, e.sc.Key, $"{e.res[si].Seq} || {again.Seq}", "parallel vs sequential"));
                }

            // CSPACE: same reachable body-fit space => the run must be the same.
            foreach (var list in classes.Values.Where(v => v.Count > 1))
                for (int si = 0; si < scripts.Length; si++)
                {
                    var groups = list.GroupBy(e => e.res[si].Seq + $" @({MathF.Round(e.res[si].X / 2f) * 2:F0},{MathF.Round(e.res[si].Y / 2f) * 2:F0})").ToList();
                    if (groups.Count < 2) continue;
                    var major = groups.OrderByDescending(g => g.Count()).First();
                    foreach (var g in groups.Where(g => g != major))
                        foreach (var e in g)
                            viol.Add(("CSPACE", e.sc.Family, scripts[si].Name, e.sc.Key,
                                $"{e.res[si].Seq} || {major.First().res[si].Seq}",
                                $"twin {major.First().sc.Key}: end ({e.res[si].X:F0},{e.res[si].Y:F0}) vs ({major.First().res[si].X:F0},{major.First().res[si].Y:F0})"));
                }
        }

        var sbv = new StringBuilder("prop\tfamily\tscript\tkey\tsig\tdetail\n");
        foreach (var v in viol) sbv.AppendLine($"{v.prop}\t{v.family}\t{v.script}\t{v.key}\t{v.sig}\t{v.detail}");
        File.WriteAllText(Path.Combine(outDir, "afford_violations.tsv"), sbv.ToString());

        var rep = new StringBuilder($"runs={runs} time={sw.Elapsed.TotalSeconds:F0}s violations={viol.Count}\n\n");
        foreach (var byProp in viol.GroupBy(v => v.prop).OrderByDescending(g => g.Count()))
        {
            rep.AppendLine($"== {byProp.Key}: {byProp.Count()} violations, {byProp.Select(v => v.family + v.key).Distinct().Count()} scenes ==");
            foreach (var cl in byProp.GroupBy(v => (v.family, v.script, v.sig)).OrderByDescending(g => g.Count()).Take(25))
                rep.AppendLine($"  {cl.Count(),4}  [{cl.Key.family} / {cl.Key.script}]  {cl.Key.sig}\n        e.g. {string.Join("   ", cl.Take(4).Select(v => v.key))}\n        {cl.First().detail}");
            rep.AppendLine();
        }
        File.WriteAllText(Path.Combine(outDir, "afford_report.txt"), rep.ToString());
    }

    // One scene, frame by frame, base vs mirrored (mirrored x reflected back).
    // MTILE_AFFORD_SCENE="descent|h5:141|R+D"
    [Fact]
    public void Trace()
    {
        var spec = (Environment.GetEnvironmentVariable("MTILE_AFFORD_SCENE") ?? "").Split('|');
        if (spec.Length < 3) return;
        string outDir = Environment.GetEnvironmentVariable("MTILE_AFFORD_OUT") ?? Path.GetTempPath();
        bool approach = spec[0] == "approach";
        var sc = (approach ? ApproachScenes() : DescentScenes()).First(x => x.Key == spec[1]);
        var script = (approach ? ApproachScripts : DescentScripts).First(x => x.Name == spec[2]);
        var b = Run(sc, script, false, 0f).Trace; var m = Run(sc, script, true, 0f).Trace;
        var sb = new StringBuilder();
        for (int r = 0; r < Rows; r++) { for (int c = 10; c < 32; c++) sb.Append(sc.Solid[c, r] ? 'X' : '.'); sb.Append('\n'); }
        sb.AppendLine($"start ({sc.StartX},{sc.StartY})");
        for (int i = 0; i < b.Length; i++)
        {
            float mx = Cols * TS - m[i].X;
            bool diff = b[i].State != m[i].State || MathF.Abs(b[i].X - mx) > 0.01f || MathF.Abs(b[i].Y - m[i].Y) > 0.01f;
            sb.AppendLine($"f{i,3} {b[i].State,-16} ({b[i].X,7:F2},{b[i].Y,6:F2}) v({b[i].Vx,6:F1},{b[i].Vy,6:F1}) | {m[i].State,-16} ({mx,7:F2},{m[i].Y,6:F2}) v({-m[i].Vx,6:F1},{m[i].Vy,6:F1}){(diff ? "  <<" : "")}");
        }
        File.WriteAllText(Path.Combine(outDir, "afford_trace.txt"), sb.ToString());
    }

    private static void Inspect(Scene sc, ScriptDef s, RunSum b, HashSet<int> reach, Action<string, string, string> V)
    {
        var tr = b.Trace;
        var last = tr[^1];

        if (b.Transitions > 10 || b.Seq.Split('>').GroupBy(x => x).Any(g => g.Count() >= 4))
            V("FLICKER", b.Seq.Length > 90 ? b.Seq[..90] + "…" : b.Seq, $"{b.Transitions} transitions");

        if (!Fits(sc.Solid, (int)MathF.Round(last.X), (int)MathF.Round(last.Y)))
            V("EMBED", b.Seq, $"ended at ({last.X:F1},{last.Y:F1}) overlapping tiles");

        var tail = tr.Skip(Frames - 40).ToArray();
        if (last.State == "FallingState" && tail.All(f => f.State == "FallingState")
            && tail.Max(f => f.Y) - tail.Min(f => f.Y) < 0.5f && tail.Max(f => f.X) - tail.Min(f => f.X) < 0.5f)
            V("HANGAIR", b.Seq, $"motionless in Falling at ({last.X:F1},{last.Y:F1})");

        // maneuver episodes
        int i = 0;
        while (i < tr.Length)
        {
            int j = i;
            while (j + 1 < tr.Length && tr[j + 1].State == tr[i].State) j++;
            string st = tr[i].State;
            if (Maneuvers.Contains(st) && i > 0)
            {
                var a = tr[i - 1]; var e = tr[j];
                float moved = MathF.Abs(e.X - a.X) + MathF.Abs(e.Y - a.Y);
                if (st != "LedgeGrabState" && j - i >= 1 && j < tr.Length - 1 && moved < 3f)
                    V("POINTLESS", st.Replace("State", "") + " in " + b.Seq, $"{j - i + 1} frames, moved {moved:F1} px at ({a.X:F0},{a.Y:F0})");
                if (st == "LedgeGrabState" && j - i >= 20)
                {
                    int c = (int)MathF.Floor(e.X / TS), r = (int)MathF.Floor((e.Y + SimRunner.StandRest + 3f) / TS);
                    if (c >= 0 && c < Cols && r < Rows && sc.Solid[c, r])
                        V("LOWGRAB", b.Seq, $"hanging at ({e.X:F0},{e.Y:F0}) with the floor in standing reach");
                }
            }
            i = j + 1;
        }

        // DEAD: Up held at a climbable top and nothing bid.
        if (sc.Family == "approach" && s.HoldsUp && last.X < sc.FeatureCol * TS
            && last.State is "StandingState" or "CrouchedState"
            && !Maneuvers.Any(k => b.Seq.Contains(k.Replace("State", ""))) && !b.Seq.Contains("Jump"))
        {
            float maxRise = MovementConfig.Current.CorridorMaxRise;
            for (int r = FloorRow - 1; r >= 0; r--)
            {
                if (!sc.Solid[sc.FeatureCol, r] || (r > 0 && sc.Solid[sc.FeatureCol, r - 1])) continue;
                float rise = (FloorRow - r) * TS;
                if (rise <= TS || rise > maxRise) continue;
                int px = sc.FeatureCol * TS + TS / 2, py = (int)(r * TS - SimRunner.StandRest);
                if (ReachableAt(sc, reach, px, py))
                { V("DEAD", $"rise {rise:F0}px: {b.Seq}", $"stood at ({last.X:F0},{last.Y:F0}); body fits on top at ({px},{py})"); break; }
            }
        }
    }
}
