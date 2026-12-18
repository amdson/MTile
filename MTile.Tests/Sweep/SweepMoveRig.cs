using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;

namespace MTile.Tests.Sweep;

// Movement sweep harness (Plans/sweep/MOVEMENT_FINDINGS.md). A REAL Simulation on a
// hand-built ASCII piece, one scripted player, an optional second player, per-frame trace
// and invariant checks that need no design judgment.
//
// ASCII legend (one char per Chunk.TileSize cell):
//   X  stone (mid layer)          H  hardened (mid layer)      D  dirt
//   ~  water source               T  background wood trunk (z-climbable, not collision)
//   P  spawn column/row: the body stands on the first solid below P (or hangs in the air
//      at P's cell centre if there is none)
//   p  spawn in the air at this cell's centre
//   Q  second player's spawn, same rule        anything else: empty
// The whole piece is boxed by hardened walls/floor 3 cells thick so nothing falls out.
//
// Mirroring: Make(..., mirror: true) builds the piece reflected about world x = 0 (cell c
// -> cell -1-c, x -> -x). Negation is exact in IEEE floats, so a mirror-symmetric sim
// gives a bit-identical mirrored trace: any divergence is an asymmetric DECISION in code,
// not rounding noise. Scripts are authored
// in the UNMIRRORED frame; the rig flips Left/Right and cursor offsets on the way in and
// all reported positions on the way out, so a mirror-symmetric game gives an identical
// trace.
internal sealed class SweepMoveRig
{
    public const float Ts = Chunk.TileSize;
    public const int Pad = 3, Top = 8, Apron = 12;
    public const int OffX = Apron + Pad, OffY = Top;

    public readonly string[] Rows;      // authored (unmirrored) rows, padded box included
    public readonly int W, H;
    public readonly bool Mirrored;
    public Simulation Sim;
    public PlayerCharacter P;
    public PlayerCharacter P2;
    public int Frame;
    public readonly List<Rec> Trace = new();
    public float PivotX => W * Ts * 0.5f;

    public delegate PlayerInput Script(int f, SweepMoveRig rig);

    public struct Rec
    {
        public int F;
        public string State, Action;
        public Vector2 Pos, Vel;     // in AUTHORED frame
        public float Depth;          // max overlap depth of body bounds into a mid-layer solid cell (px)
        public override string ToString() =>
            $"f{F,4} {State,-20} {Action,-18} pos=({Pos.X,8:F2},{Pos.Y,8:F2}) vel=({Vel.X,8:F2},{Vel.Y,8:F2}){(Depth > 0.05f ? $" depth={Depth:F2}" : "")}";
    }

    private SweepMoveRig(string[] rows, bool mirror)
    {
        Rows = rows; H = rows.Length; W = rows.Max(r => r.Length); Mirrored = mirror;
    }

    public static string[] Parse(string ascii)
    {
        var lines = ascii.Split('\n').Select(l => l.TrimEnd('\r').TrimEnd()).Where(l => l.Length > 0).ToList();
        int indent = lines.Min(l => l.Length - l.TrimStart(' ').Length);
        lines = lines.Select(l => l.Substring(indent)).ToList();
        int w = lines.Max(l => l.Length);
        // Box: Pad hardened cells on the left, right and bottom, walls Top rows taller than
        // the piece (empty above it), and an outer apron floor Apron cells wide beyond each
        // wall so a body that climbs out lands instead of falling forever.
        var outRows = new List<string>();
        string empty = new string('.', w);
        string apron = new string('.', Apron);
        for (int i = 0; i < Top; i++) outRows.Add(apron + new string('H', Pad) + empty + new string('H', Pad) + apron);
        foreach (var l in lines) outRows.Add(apron + new string('H', Pad) + l.PadRight(w, '.') + new string('H', Pad) + apron);
        for (int i = 0; i < Pad; i++) outRows.Add(new string('H', w + 2 * Pad + 2 * Apron));
        return outRows.ToArray();
    }

    public int MX(int col) => Mirrored ? -1 - col : col;                     // authored col -> world col
    public float WX(float x) => Mirrored ? -x : x;                          // authored <-> world x (involution, exact in IEEE)

    public static SweepMoveRig Make(string ascii, bool mirror = false, Action<Simulation> populate = null,
                                    int settle = 30, bool facingAuthoredRight = true)
    {
        var rig = new SweepMoveRig(Parse(ascii), mirror);
        var chunks = new ChunkMap();
        Vector2? spawn = null, spawn2 = null;
        for (int r = 0; r < rig.H; r++)
            for (int c = 0; c < rig.Rows[r].Length; c++)
            {
                char ch = rig.Rows[r][c];
                int x = rig.MX(c);
                switch (ch)
                {
                    case 'X': Set(chunks, x, r, TileState.Solid, TileType.Stone); break;
                    case 'H': Set(chunks, x, r, TileState.Solid, TileType.Hardened); break;
                    case 'D': Set(chunks, x, r, TileState.Solid, TileType.Dirt); break;
                    case 'T': EnsureChunk(chunks, x, r); chunks.EditorSetCell(x, r, TileState.Solid, TileType.Wood, TileZLayer.Background); break;
                    case '~': EnsureChunk(chunks, x, r); chunks.EditorSetFluid(x, r, Fluid.SourceCell); break;
                    case 'P': spawn = rig.SpawnAt(c, r); break;
                    case 'p': spawn = new Vector2((c + 0.5f) * Ts, (r + 0.5f) * Ts); break;   // in the air, at the cell centre
                    case 'Q': spawn2 = rig.SpawnAt(c, r); break;
                }
            }
        chunks.RecomputeTerrainHash();
        var sp = spawn ?? throw new ArgumentException("no P in piece");
        rig.Sim = new Simulation(chunks, new Vector2(rig.WX(sp.X), sp.Y), populate);
        rig.P = rig.Sim.Player;
        if (SymmetricBodyOverride) rig.P.Body.Polygon = SymmetricBody();
        if (spawn2 is Vector2 s2)
            rig.P2 = rig.Sim.AddSecondaryPlayer(new Vector2(rig.WX(s2.X), s2.Y)).Player;
        rig.P.Abilities.Facing = (facingAuthoredRight ? 1 : -1) * (mirror ? -1 : 1);
        if (rig.P2 != null) rig.P2.Abilities.Facing = -rig.P.Abilities.Facing;
        for (int i = 0; i < settle; i++) rig.Step(new PlayerInput());
        rig.Trace.Clear();
        return rig;
    }

    // Diagnostic only: the body hexagon from CreateRegular is mirror-asymmetric at the ulp
    // level (cos of float angles). This builds the exactly-symmetric twin, to tell an
    // ulp-seeded divergence from an asymmetric decision.
    public static Polygon SymmetricBody()
    {
        var v = PlayerCharacter.CreateBodyPolygon().GetVertices(Vector2.Zero);
        int n = v.Length;   // 6: 0 top, 3 bottom, pairs (1,5) (2,4)
        var o = (Vector2[])v.Clone();
        o[0].X = 0f; o[3].X = 0f;
        foreach (var (i, j) in new[] { (1, 5), (2, 4) })
        {
            float x = (MathF.Abs(v[i].X) + MathF.Abs(v[j].X)) * 0.5f, y = (v[i].Y + v[j].Y) * 0.5f;
            o[i] = new Vector2(MathF.Sign(v[i].X) * x, y); o[j] = new Vector2(MathF.Sign(v[j].X) * x, y);
        }
        return new Polygon(o);
    }

    public static bool SymmetricBodyOverride = Environment.GetEnvironmentVariable("SWEEP_MOVE_SYMBODY") == "1";

    private static void EnsureChunk(ChunkMap chunks, int x, int y) => chunks.EnsureChunk(new Point(x >> 4, y >> 4));

    private static void Set(ChunkMap chunks, int x, int y, TileState s, TileType t)
    {
        EnsureChunk(chunks, x, y);
        chunks.EditorSetCell(x, y, s, t);
    }

    // Authored-frame spawn point for a marker at (c, r).
    private Vector2 SpawnAt(int c, int r)
    {
        float x = (c + 0.5f) * Ts;
        for (int rr = r + 1; rr < H; rr++)
        {
            char ch = rr < Rows.Length && c < Rows[rr].Length ? Rows[rr][c] : '.';
            if (ch is 'X' or 'H' or 'D') return new Vector2(x, rr * Ts - SimRunner.StandRest);
        }
        return new Vector2(x, (r + 0.5f) * Ts);
    }

    // ── stepping ──────────────────────────────────────────────────────────────
    public PlayerInput ToWorld(PlayerInput a, PlayerCharacter who)
    {
        // Cursor is authored as an OFFSET from the body; default (0,0) means "at the body"
        // which no action reads as a gesture. Convert to world, mirroring the offset.
        var w = a;
        var off = a.MouseWorldPosition;
        if (Mirrored) { w.Left = a.Right; w.Right = a.Left; off.X = -off.X; }
        w.MouseWorldPosition = who.Body.Position + off;
        return w;
    }

    public PlayerInput Input2;   // authored-frame input for P2 this frame

    public void Step(PlayerInput authored)
    {
        var w = ToWorld(authored, P);
        if (P2 != null) Sim.Step(w, ToWorld(Input2, P2));
        else Sim.Step(w);
        Frame++;
        Trace.Add(Record(P));
    }

    public Rec Record(PlayerCharacter who) => new()
    {
        F = Frame,
        State = who.CurrentStateName,
        Action = who.CurrentActionName,
        Pos = new Vector2(WX(who.Body.Position.X), who.Body.Position.Y),
        Vel = new Vector2(Mirrored ? -who.Body.Velocity.X : who.Body.Velocity.X, who.Body.Velocity.Y),
        Depth = BurialDepth(who),
    };

    public List<Rec> Run(Script s, int frames)
    {
        int start = Trace.Count;
        for (int i = 0; i < frames; i++) Step(s(i, this));
        return Trace.GetRange(start, Trace.Count - start);
    }

    // Authored-frame tile edits (break / place) mid-run.
    public void Break(int col, int row) => Sim.Chunks.BreakCell(MX(col + OffX), row + OffY);
    public void Place(int col, int row, TileType t = TileType.Stone) => Sim.Chunks.EditorSetCell(MX(col + OffX), row + OffY, TileState.Solid, t);
    // A real sprout request (the paint/place path): the cell grows in over SproutLifetime.
    public bool Sprout(int col, int row, TileType t = TileType.Stone) => Sim.Chunks.TryRequestTile(MX(col + OffX), row + OffY, t) != null;
    // Authored piece coordinates (without the pad) -> world cell centre, authored frame.
    public static Vector2 CellCentre(int col, int row) => new((col + OffX + 0.5f) * Ts, (row + OffY + 0.5f) * Ts);

    // ── invariants ───────────────────────────────────────────────────────────
    // Deepest overlap (min of x/y penetration) of the body's polygon bounds into any
    // mid-layer solid cell. Whole body extent, not just the centre tile.
    public float BurialDepth(PlayerCharacter who)
    {
        var b = who.Body.Bounds;
        int x0 = (int)MathF.Floor(b.Left / Ts), x1 = (int)MathF.Floor(b.Right / Ts);
        int y0 = (int)MathF.Floor(b.Top / Ts), y1 = (int)MathF.Floor(b.Bottom / Ts);
        float worst = 0f;
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                if (!Sim.Chunks.IsSolidCell(x, y)) continue;
                float ox = MathF.Min(b.Right, (x + 1) * Ts) - MathF.Max(b.Left, x * Ts);
                float oy = MathF.Min(b.Bottom, (y + 1) * Ts) - MathF.Max(b.Top, y * Ts);
                worst = MathF.Max(worst, MathF.Min(ox, oy));
            }
        return worst;
    }

    public sealed class Violation
    {
        public string Kind; public int Frame; public string Detail;
        public override string ToString() => $"{Kind} @f{Frame}: {Detail}";
    }

    // Universal per-frame checks over a trace.
    public static List<Violation> Check(IReadOnlyList<Rec> t, float burialPx = 1.0f, int burialFrames = 8,
                                        float teleportSlackPx = 6f)
    {
        var v = new List<Violation>();
        int buried = 0;
        for (int i = 0; i < t.Count; i++)
        {
            var r = t[i];
            if (float.IsNaN(r.Pos.X) || float.IsNaN(r.Pos.Y) || float.IsNaN(r.Vel.X) || float.IsNaN(r.Vel.Y)
                || float.IsInfinity(r.Pos.X) || float.IsInfinity(r.Vel.Y))
                v.Add(new Violation { Kind = "nan", Frame = r.F, Detail = r.ToString() });
            buried = r.Depth > burialPx ? buried + 1 : 0;
            if (buried == burialFrames)
                v.Add(new Violation { Kind = "burial", Frame = r.F - burialFrames + 1, Detail = r.ToString() });
            if (i > 0)
            {
                var p = t[i - 1];
                float d = (r.Pos - p.Pos).Length();
                float allow = MathF.Max(p.Vel.Length(), r.Vel.Length()) * Simulation.FixedDt + teleportSlackPx;
                if (d > allow)
                    v.Add(new Violation { Kind = "teleport", Frame = r.F, Detail = $"moved {d:F2}px, allowed {allow:F2}: {p} -> {r}" });
            }
        }
        return v;
    }

    // Stillness: under neutral input on static terrain, after `settle` frames, the body
    // must not keep moving or flicker between states. Returns null when still.
    public static string Stillness(IReadOnlyList<Rec> t, int settle, float driftPx = 0.25f)
    {
        var tail = t.Skip(settle).ToList();
        if (tail.Count < 2) return null;
        var states = tail.Select(r => r.State).Distinct().ToList();
        float minX = tail.Min(r => r.Pos.X), maxX = tail.Max(r => r.Pos.X);
        float minY = tail.Min(r => r.Pos.Y), maxY = tail.Max(r => r.Pos.Y);
        var sb = new StringBuilder();
        if (states.Count > 1) sb.Append($"states flicker [{string.Join(",", states)}]; ");
        if (maxX - minX > driftPx || maxY - minY > driftPx)
            sb.Append($"drift x[{minX:F2},{maxX:F2}] y[{minY:F2},{maxY:F2}]; ");
        return sb.Length == 0 ? null : sb.ToString();
    }

    // First frame two traces (e.g. authored vs mirrored) differ by more than tol.
    public static int FirstDivergence(IReadOnlyList<Rec> a, IReadOnlyList<Rec> b, float posTol = 0.05f, bool states = true)
    {
        int n = Math.Min(a.Count, b.Count);
        for (int i = 0; i < n; i++)
        {
            if (states && (a[i].State != b[i].State || a[i].Action != b[i].Action)) return i;
            if ((a[i].Pos - b[i].Pos).Length() > posTol) return i;
        }
        return -1;
    }

    // ── output ───────────────────────────────────────────────────────────────
    public string Ascii(bool withBody = true)
    {
        var sb = new StringBuilder();
        var bp = P.Body.Position;
        int bc = (int)MathF.Floor(WX(bp.X) / Ts), br = (int)MathF.Floor(bp.Y / Ts);
        for (int r = 0; r < H; r++)
        {
            for (int c = 0; c < W; c++)
            {
                int x = MX(c);
                char ch = Sim.Chunks.IsSolidCell(x, r) ? (Sim.Chunks.GetCellType(x, r) == TileType.Hardened ? 'H' : 'X') : '.';
                if (withBody && c == bc && r == br) ch = ch == '.' ? '@' : '#';
                sb.Append(ch);
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public static string Dump(IReadOnlyList<Rec> t, int from = 0, int to = int.MaxValue)
    {
        var sb = new StringBuilder();
        for (int i = Math.Max(0, from); i < Math.Min(t.Count, to); i++) sb.Append(t[i]).Append('\n');
        return sb.ToString();
    }

    // State-run summary: "Standing x12 -> Jumping x20 -> ...".
    public static string Runs(IReadOnlyList<Rec> t)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < t.Count;)
        {
            int j = i; while (j < t.Count && t[j].State == t[i].State) j++;
            if (sb.Length > 0) sb.Append(" > ");
            sb.Append(t[i].State.Replace("State", "")).Append('x').Append(j - i);
            i = j;
        }
        return sb.ToString();
    }
}

// Temporary MovementConfig.Current overrides ("Key=Value,Key=Value"), restored on Dispose.
internal sealed class SweepMoveCfg : IDisposable
{
    private readonly List<(System.Reflection.PropertyInfo P, object Old)> _undo = new();
    public SweepMoveCfg(string spec)
    {
        if (string.IsNullOrEmpty(spec)) return;
        var cfg = MovementConfig.Current;
        foreach (var kv in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = kv.Split('=');
            var p = typeof(MovementConfig).GetProperty(parts[0]) ?? throw new ArgumentException("no config key " + parts[0]);
            _undo.Add((p, p.GetValue(cfg)));
            p.SetValue(cfg, Convert.ChangeType(parts[1], p.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
        }
    }
    public void Dispose() { foreach (var (p, old) in _undo) p.SetValue(MovementConfig.Current, old); }
}
