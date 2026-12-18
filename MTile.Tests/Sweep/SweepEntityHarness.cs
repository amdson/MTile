using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;

namespace MTile.Tests.Sweep;

// Shared rig for the entity sweep (Plans/sweep/ENTITY_FINDINGS.md).
//
// A closed, left/right-symmetric box: Hardened walls (cols 0-1, 94-95), a Hardened
// ceiling (rows 0-1), a floor whose top row (40) is Dirt over Stone, Hardened from row 46.
// The mirror line is x = 48 * Ts. Two players: P0 at col 24, P1 at col 72. Nothing can
// leave, so "fell out of the world" cannot happen here; an entity whose position leaves
// the box is a finding in itself.
internal sealed class SweepEntityArena
{
    public const float Ts = Chunk.TileSize;
    public const int   W = 96, H = 48, FloorRow = 40;
    public static readonly float MidX = W * 0.5f * Ts;
    public static readonly float FloorTop = FloorRow * Ts;

    public Simulation Sim;
    public PlayerCharacter P0, P1;

    public static ChunkMap Terrain(Action<ChunkMap> edit = null)
    {
        var rows = new List<string>();
        for (int y = 0; y < H; y++)
        {
            var sb = new StringBuilder();
            for (int x = 0; x < W; x++)
                sb.Append(y < 2 || y >= FloorRow || x < 2 || x >= W - 2 ? 'X' : 'O');
            rows.Add(sb.ToString());
        }
        var chunks = SimTerrain.FromAscii(string.Join("\n", rows), 0, 0);
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                bool wall = y < 2 || y >= H - 2 || x < 2 || x >= W - 2;
                if (wall) chunks.EditorSetCell(x, y, TileState.Solid, TileType.Hardened);
                else if (y == FloorRow) chunks.EditorSetCell(x, y, TileState.Solid, TileType.Dirt);
                else if (y > FloorRow) chunks.EditorSetCell(x, y, TileState.Solid, TileType.Stone);
            }
        edit?.Invoke(chunks);
        return chunks;
    }

    public static Vector2 Ground(float x) => new(x, FloorTop - 14f);
    public static Vector2 Cell(int cx, int cy) => new((cx + 0.5f) * Ts, (cy + 0.5f) * Ts);
    public static float Mx(float x) => 2f * MidX - x;

    public static SweepEntityArena Make(Action<Simulation> populate, bool mirror = false,
                                        Action<ChunkMap> edit = null, bool twoPlayers = true)
    {
        float x0 = 24 * Ts + Ts * 0.5f, x1 = 72 * Ts - Ts * 0.5f;   // mirror images of each other
        if (mirror) (x0, x1) = (Mx(x0), Mx(x1));
        // Built through a Stage so P1 gets a real respawn point (Simulation._secondSpawn is
        // only set on this path; AddSecondaryPlayer alone leaves it at the world origin,
        // which here is inside the corner wall: a P1 death then respawns it above the box).
        var stage = new Stage
        {
            Name = "sweep-entity-arena", Terrain = () => Terrain(edit), PlayerSpawn = Ground(x0),
            SecondSpawn = twoPlayers ? Ground(x1) : null, Solo = !twoPlayers, Populate = populate ?? (_ => { }),
        };
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = twoPlayers }, stage);
        var a = new SweepEntityArena { Sim = sim, P0 = sim.Player };
        if (twoPlayers) a.P1 = sim.SecondaryPlayers[0].Player;
        // Players spawn facing +x whatever side they are on, so a mirrored arena would start
        // with mirrored positions but unmirrored facings. One tap toward the centre line
        // makes both face it; positions and velocities are then put back.
        var p0 = a.P0.Body.Position; var p1 = a.P1?.Body.Position ?? default;
        a.Step(new PlayerInput { Right = p0.X < MidX, Left = p0.X > MidX, MouseWorldPosition = new Vector2(MidX, p0.Y) },
               new PlayerInput { Right = p1.X < MidX, Left = p1.X > MidX, MouseWorldPosition = new Vector2(MidX, p1.Y) });
        a.P0.Body.Position = p0; a.P0.Body.Velocity = Vector2.Zero;
        if (a.P1 != null) { a.P1.Body.Position = p1; a.P1.Body.Velocity = Vector2.Zero; }
        return a;
    }

    public void Step(PlayerInput i0, PlayerInput i1)
    {
        if (P1 != null) Sim.Step(i0, i1); else Sim.Step(i0);
    }

    public static PlayerInput Mirror(PlayerInput i)
    {
        var m = i;
        m.Left = i.Right; m.Right = i.Left;
        m.MouseWorldPosition = new Vector2(Mx(i.MouseWorldPosition.X), i.MouseWorldPosition.Y);
        return m;
    }

    // ASCII picture of the box, players (0/1) and entities (first letter of the kind).
    public string Dump()
    {
        var g = new char[H, W];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                var st = Sim.Chunks.GetCellState(x, y);
                g[y, x] = st == TileState.Solid ? (Sim.Chunks.GetCellType(x, y) switch
                {
                    TileType.Hardened => '#', TileType.Dirt => 'd', TileType.Stone => 'X', _ => 'x',
                }) : st == TileState.Spike ? '^' : '.';
            }
        void Put(Vector2 p, char c)
        {
            int x = (int)MathF.Floor(p.X / Ts), y = (int)MathF.Floor(p.Y / Ts);
            if (x >= 0 && x < W && y >= 0 && y < H) g[y, x] = c;
        }
        foreach (var e in Sim.Entities) Put(e.Body.Position, char.ToLowerInvariant(e.Kind.ToString()[0]) == 'p' ? 'P' : e.Kind.ToString()[0]);
        Put(P0.Body.Position, '0');
        if (P1 != null) Put(P1.Body.Position, '1');
        var sb = new StringBuilder();
        for (int y = 0; y < H; y++) { for (int x = 0; x < W; x++) sb.Append(g[y, x]); sb.Append('\n'); }
        return sb.ToString();
    }
}

// Reflection fingerprints of entities for the rollback checks.
internal static class SweepEntityPrint
{
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    // Types never walked: render objects, the world, other sim objects (named by id instead).
    private static bool Skip(Type t)
        => typeof(Delegate).IsAssignableFrom(t)
        || typeof(Sprite).IsAssignableFrom(t)
        || t.Name.Contains("SpriteAnimation") || t.Name.Contains("AnimatedSprite")
        || t.Namespace != null && t.Namespace.StartsWith("Microsoft.Xna.Framework.Graphics")
        || typeof(ChunkMap).IsAssignableFrom(t)
        || typeof(Simulation).IsAssignableFrom(t)
        || typeof(Polygon).IsAssignableFrom(t)
        || typeof(HitboxWorld).IsAssignableFrom(t) || typeof(HurtboxWorld).IsAssignableFrom(t)
        || typeof(IEntitySpawner).IsAssignableFrom(t)
        || t == typeof(Type) || t.FullName != null && t.FullName.StartsWith("System.Reflection");

    public static Dictionary<string, string> Deep(Entity e)
    {
        var d = new Dictionary<string, string>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance) { e };
        WalkObject(e, "", d, seen, 0);
        return d;
    }

    private static void WalkObject(object o, string path, Dictionary<string, string> d, HashSet<object> seen, int depth)
    {
        for (var t = o.GetType(); t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(F))
            {
                if (f.IsLiteral) continue;
                object v;
                try { v = f.GetValue(o); } catch { continue; }
                Value(v, f.FieldType, path + "." + f.Name, d, seen, depth);
            }
    }

    private static void Value(object v, Type declared, string path, Dictionary<string, string> d, HashSet<object> seen, int depth)
    {
        if (v == null) { d[path] = "null"; return; }
        var t = v.GetType();
        switch (v)
        {
            case float fl: d[path] = BitConverter.SingleToInt32Bits(fl).ToString(); return;
            case double db: d[path] = BitConverter.DoubleToInt64Bits(db).ToString(); return;
            case Vector2 v2: d[path] = $"{BitConverter.SingleToInt32Bits(v2.X)},{BitConverter.SingleToInt32Bits(v2.Y)}"; return;
            case string s: d[path] = s; return;
            case Color c: d[path] = c.PackedValue.ToString(); return;
            case EntityId id: d[path] = $"id{id.Index}g{id.Generation}"; return;
        }
        if (t.IsPrimitive || t.IsEnum) { d[path] = v.ToString(); return; }
        if (Skip(t)) return;
        if (v is Entity ent) { d[path] = $"->ent {ent.Id.Index}"; return; }
        if (v is PlayerCharacter pc) { d[path] = $"->player {pc.Id.Index}"; return; }
        if (depth > 5) { d[path] = "<deep>"; return; }
        if (!t.IsValueType)
        {
            if (!seen.Add(v)) { d[path] = "<seen>"; return; }
        }
        if (v is IDictionary dict)
        {
            int i = 0;
            d[path + "#n"] = dict.Count.ToString();
            foreach (DictionaryEntry kv in dict)
            {
                Value(kv.Key, typeof(object), $"{path}[{i}].k", d, seen, depth + 1);
                Value(kv.Value, typeof(object), $"{path}[{i}].v", d, seen, depth + 1);
                i++;
            }
            return;
        }
        if (v is IEnumerable en && t != typeof(string))
        {
            int i = 0;
            foreach (var x in en)
            {
                if (i >= 256) { d[path + "#trunc"] = "1"; break; }
                Value(x, typeof(object), $"{path}[{i}]", d, seen, depth + 1);
                i++;
            }
            d[path + "#n"] = i.ToString();
            return;
        }
        WalkObject(v, path, d, seen, depth + 1);
    }

    // The sim-visible part: what moves bodies, HP, and the FSM names.
    public static string Coarse(Simulation sim)
    {
        var sb = new StringBuilder();
        sb.Append(sim.Checksum()).Append(" n=").Append(sim.Entities.Count).Append(' ');
        foreach (var e in sim.Entities)
        {
            sb.Append(e.Kind).Append('#').Append(e.Id.Index).Append(' ')
              .Append(Bits(e.Body.Position.X)).Append(',').Append(Bits(e.Body.Position.Y)).Append(' ')
              .Append(Bits(e.Body.Velocity.X)).Append(',').Append(Bits(e.Body.Velocity.Y)).Append(" hp")
              .Append(Bits(e.Health));
            if (e is EnemyEntity en) sb.Append(' ').Append(en.CurrentActionName);
            sb.Append(" | ");
        }
        return sb.ToString();
    }

    private static int Bits(float f) => BitConverter.SingleToInt32Bits(f);

    public static Dictionary<int, Dictionary<string, string>> All(Simulation sim)
    {
        var r = new Dictionary<int, Dictionary<string, string>>();
        foreach (var e in sim.Entities) r[e.Id.Index] = Deep(e);
        return r;
    }

    public static Dictionary<int, string> Kinds(Simulation sim)
        => sim.Entities.ToDictionary(e => e.Id.Index, e => e.Kind + ":" + e.GetType().Name);

    // Field-level difference between two whole-sim deep prints (paths that differ).
    public static List<string> Diff(Dictionary<int, Dictionary<string, string>> a,
                                    Dictionary<int, Dictionary<string, string>> b,
                                    Dictionary<int, string> kinds, int max = 40)
    {
        var o = new List<string>();
        foreach (var id in a.Keys.Union(b.Keys).OrderBy(x => x))
        {
            string k = kinds.TryGetValue(id, out var kk) ? kk : "?";
            if (!a.TryGetValue(id, out var da)) { o.Add($"#{id} {k}: only after restore"); continue; }
            if (!b.TryGetValue(id, out var db)) { o.Add($"#{id} {k}: missing after restore"); continue; }
            foreach (var p in da.Keys.Union(db.Keys))
            {
                da.TryGetValue(p, out var va); db.TryGetValue(p, out var vb);
                if (va != vb) { o.Add($"#{id} {k} {p}: ref={va ?? "<none>"} got={vb ?? "<none>"}"); if (o.Count >= max) return o; }
            }
        }
        return o;
    }
}

// The scripted program every entity scenario runs: idle, P0 approaches and attacks the
// target entity, idle again. P1 stands. `target` resolves the entity to attack each frame.
internal static class SweepEntityProgram
{
    public const int IdleEnd = 240, AttackEnd = 780, Total = 1020;

    public static PlayerInput Input0(int f, SweepEntityArena a, Func<Entity> target)
    {
        var t = target();
        var me = a.P0.Body.Position;
        var aim = t != null && !t.IsDead ? t.Body.Position : me + new Vector2(30f, 0f);
        if (f < IdleEnd || f >= AttackEnd || t == null || t.IsDead) return new PlayerInput { MouseWorldPosition = aim };
        float dx = aim.X - me.X;
        var i = new PlayerInput { MouseWorldPosition = aim };
        if (MathF.Abs(dx) > 22f) { i.Right = dx > 0; i.Left = dx < 0; }
        if (aim.Y < me.Y - 40f && f % 40 < 6) i.Space = true;
        i.LeftClick = f % 12 == 3;
        return i;
    }

    // A different, busy input used as the "wrong" branch before a rollback.
    public static PlayerInput Wrong0(int f, SweepEntityArena a, Func<Entity> target)
    {
        var t = target();
        var me = a.P0.Body.Position;
        var aim = t != null && !t.IsDead ? t.Body.Position : me + new Vector2(-30f, -10f);
        float dx = aim.X - me.X;
        return new PlayerInput
        {
            Right = dx > 0, Left = dx <= 0, Space = f % 25 < 4,
            LeftClick = f % 7 == 1, MouseWorldPosition = aim,
        };
    }

    public static PlayerInput Wrong1(int f, SweepEntityArena a, Func<Entity> target)
    {
        var t = target();
        var me = a.P1.Body.Position;
        var aim = t != null && !t.IsDead ? t.Body.Position : me + new Vector2(-30f, 0f);
        float dx = aim.X - me.X;
        return new PlayerInput { Right = dx > 0, Left = dx <= 0, LeftClick = f % 9 == 2, MouseWorldPosition = aim };
    }
}

// Rollback fidelity runner. Reference run with snapshots at chosen frames, then for each
// snapshot: wrong inputs for W frames, restore, compare the deep print to the reference at
// that frame (restore fidelity), replay the true inputs and compare the coarse print (sim
// divergence) and the deep print (field divergence) frame by frame.
internal sealed class SweepEntityRollback
{
    public readonly List<string> Report = new();
    public int RestoreFieldMismatches, ReplayCoarseDivergences, ReplayDeepDivergences;
    public readonly HashSet<string> MismatchedFields = new();
    public readonly HashSet<string> DeepDivergedFields = new();

    public static string Norm(string p)
    {
        // strip list indices so a field is named once per class.
        var sb = new StringBuilder();
        bool skip = false;
        foreach (char c in p) { if (c == '[') { skip = true; sb.Append("[]"); } else if (c == ']') skip = false; else if (!skip) sb.Append(c); }
        return sb.ToString();
    }

    public void Run(Func<SweepEntityArena> make, Func<SweepEntityArena, Func<Entity>> targetOf,
                    int[] snapFrames, int[] wrongLens, int replay = 60, int total = SweepEntityProgram.Total,
                    Func<string, bool> ignorePath = null)
    {
        var a = make();
        var target = targetOf(a);
        var coarse = new List<string>();
        var deep = new List<Dictionary<int, Dictionary<string, string>>>();
        var kinds = new List<Dictionary<int, string>>();
        var snaps = new Dictionary<int, SimSnapshot>();
        var snapSet = new HashSet<int>(snapFrames);
        // coarse[f] / deep[f] = state BEFORE step f (i.e. the state a snapshot at f holds).
        for (int f = 0; f <= total; f++)
        {
            if (snapSet.Contains(f)) snaps[f] = a.Sim.Snapshot();
            coarse.Add(SweepEntityPrint.Coarse(a.Sim));
            deep.Add(SweepEntityPrint.All(a.Sim));
            kinds.Add(SweepEntityPrint.Kinds(a.Sim));
            if (f == total) break;
            a.Step(SweepEntityProgram.Input0(f, a, target), new PlayerInput { MouseWorldPosition = a.P0.Body.Position });
        }

        // Descending: the terrain journal can only rewind into the CURRENT timeline's past,
        // and each restore keeps the reference prefix up to k, so every earlier snapshot
        // stays valid (restoring an ascending list would jump into a discarded future).
        int wi = 0;
        foreach (var k in snapFrames.OrderByDescending(x => x))
        {
            if (!snaps.ContainsKey(k)) continue;
            int w = wrongLens[wi++ % wrongLens.Length];
            a.Sim.Restore(snaps[k]);
            for (int f = k; f < k + w; f++)
                a.Step(SweepEntityProgram.Wrong0(f, a, target), SweepEntityProgram.Wrong1(f, a, target));
            a.Sim.Restore(snaps[k]);

            var got = SweepEntityPrint.All(a.Sim);
            var diff = SweepEntityPrint.Diff(deep[k], got, kinds[k]).Where(x => ignorePath == null || !ignorePath(x)).ToList();
            if (diff.Count > 0)
            {
                RestoreFieldMismatches++;
                foreach (var x in diff) MismatchedFields.Add(Norm(x.Substring(0, x.IndexOf(": ref=") < 0 ? x.Length : x.IndexOf(": ref="))));
                if (Report.Count < 60)
                {
                    Report.Add($"restore@{k} (wrong {w}f): {diff.Count} field(s) not restored");
                    Report.AddRange(diff.Take(8).Select(x => "   " + x));
                }
            }

            bool coarseBad = false, deepBad = false;
            for (int f = k; f < Math.Min(total, k + replay); f++)
            {
                a.Step(SweepEntityProgram.Input0(f, a, target), new PlayerInput { MouseWorldPosition = a.P0.Body.Position });
                if (!coarseBad && SweepEntityPrint.Coarse(a.Sim) != coarse[f + 1])
                {
                    coarseBad = true; ReplayCoarseDivergences++;
                    if (Report.Count < 80)
                    {
                        Report.Add($"restore@{k} (wrong {w}f): SIM DIVERGES at f{f + 1}");
                        Report.Add("   REF " + coarse[f + 1]);
                        Report.Add("   GOT " + SweepEntityPrint.Coarse(a.Sim));
                    }
                }
                if (!deepBad)
                {
                    var dd = SweepEntityPrint.Diff(deep[f + 1], SweepEntityPrint.All(a.Sim), kinds[f + 1])
                        .Where(x => ignorePath == null || !ignorePath(x)).ToList();
                    if (dd.Count > 0)
                    {
                        deepBad = true; ReplayDeepDivergences++;
                        foreach (var x in dd) DeepDivergedFields.Add(Norm(x.Substring(0, x.IndexOf(": ref=") < 0 ? x.Length : x.IndexOf(": ref="))));
                        if (Report.Count < 80)
                        {
                            Report.Add($"restore@{k} (wrong {w}f): fields diverge at f{f + 1}");
                            Report.AddRange(dd.Take(6).Select(x => "   " + x));
                        }
                    }
                }
                if (coarseBad && deepBad) break;
            }
        }
    }
}
