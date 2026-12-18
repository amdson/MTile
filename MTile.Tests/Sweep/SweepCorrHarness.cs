using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;

namespace MTile.Tests.Sweep;

// Corrector sweep harness (Plans/sweep/CORRECTOR_FINDINGS.md). A seeded tile-terrain
// generator, scripted input drivers, a real-Simulation runner that records a per-frame
// trace (state, position, velocity, lattice outcome, ledger channel forces), and the
// judgment-free checks: exceptions, non-finite values, sustained burial, ledger channel
// forces against their configured caps, mirror symmetry, translation invariance,
// determinism, and snapshot/restore mid-traverse.
//
// Every case is reproducible from (kind, seed, script) alone: CorrCase.ToString() prints
// all three and the terrain as ASCII.

// ── Terrain ────────────────────────────────────────────────────────────────────────
public sealed class CorrGrid
{
    public readonly int W, H;
    public readonly bool[,] S;      // [col, row], row 0 at the top
    public string Name = "";

    public CorrGrid(int w, int h) { W = w; H = h; S = new bool[w, h]; }

    public bool this[int c, int r]
    {
        get => c >= 0 && c < W && r >= 0 && r < H && S[c, r];
        set { if (c >= 0 && c < W && r >= 0 && r < H) S[c, r] = value; }
    }

    public CorrGrid Clone()
    {
        var g = new CorrGrid(W, H) { Name = Name };
        Array.Copy(S, g.S, S.Length);
        return g;
    }

    // Columns [c0, c1], rows [r0, r1], with the border cells made solid.
    public CorrGrid Crop(int c0, int c1, int r0, int r1)
    {
        var g = new CorrGrid(c1 - c0 + 1, r1 - r0 + 1) { Name = $"{Name}[{c0}..{c1},{r0}..{r1}]" };
        for (int c = 0; c < g.W; c++) for (int r = 0; r < g.H; r++)
            g.S[c, r] = c == 0 || r == 0 || c == g.W - 1 || r == g.H - 1 || this[c0 + c, r0 + r];
        return g;
    }

    public CorrGrid Mirror()
    {
        var g = new CorrGrid(W, H) { Name = Name + "/mirror" };
        for (int c = 0; c < W; c++) for (int r = 0; r < H; r++) g.S[W - 1 - c, r] = S[c, r];
        return g;
    }

    public string ToAscii()
    {
        var sb = new StringBuilder();
        for (int r = 0; r < H; r++)
        {
            for (int c = 0; c < W; c++) sb.Append(S[c, r] ? 'X' : '.');
            sb.Append('\n');
        }
        return sb.ToString();
    }

    // Same, with the body's tile marked '@' and an optional second mark '*'.
    public string ToAscii(int ox, int oy, Vector2 body, Vector2? mark = null)
    {
        int bc = (int)MathF.Floor(body.X / Chunk.TileSize) - ox, br = (int)MathF.Floor(body.Y / Chunk.TileSize) - oy;
        int mc = -99, mr = -99;
        if (mark is Vector2 m) { mc = (int)MathF.Floor(m.X / Chunk.TileSize) - ox; mr = (int)MathF.Floor(m.Y / Chunk.TileSize) - oy; }
        var sb = new StringBuilder();
        for (int r = 0; r < H; r++)
        {
            for (int c = 0; c < W; c++)
                sb.Append(c == bc && r == br ? '@' : c == mc && r == mr ? '*' : S[c, r] ? 'X' : '.');
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public ChunkMap ToChunkMap(int ox, int oy)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < H; r++)
        {
            for (int c = 0; c < W; c++) sb.Append(S[c, r] ? 'X' : '.');
            sb.Append('\n');
        }
        return AsciiTerrain.FromAscii(sb.ToString(), ox, oy);
    }

    public static CorrGrid FromAscii(string ascii, string name = "")
    {
        var lines = ascii.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        int w = lines.Max(l => l.Length);
        var g = new CorrGrid(w, lines.Length) { Name = name };
        for (int r = 0; r < lines.Length; r++)
            for (int c = 0; c < lines[r].Length; c++) g.S[c, r] = lines[r][c] == 'X';
        return g;
    }

    // Leftmost standing spot (a solid cell with `free` free cells above it in this and
    // both neighbouring columns), searching columns from `fromCol`. Returns the column and
    // the row of the floor tile.
    public bool FindStand(int fromCol, int free, out int col, out int floorRow, int dir = 1)
    {
        for (int c = fromCol; c >= 1 && c < W - 1; c += dir)
            for (int r = 1 + free; r < H; r++)
            {
                if (!S[c, r]) continue;
                bool ok = true;
                for (int dc = -1; dc <= 1 && ok; dc++)
                    for (int k = 1; k <= free && ok; k++)
                        if (this[c + dc, r - k]) ok = false;
                if (!this[c - 1, r] && !this[c + 1, r]) ok = false;
                if (ok) { col = c; floorRow = r; return true; }
                break;   // first solid cell from the top in this column decided
            }
        col = -1; floorRow = -1; return false;
    }
}

public static class CorrGen
{
    public const int W = 48, H = 20, Base = 15;   // floor top row of the baseline

    public static readonly string[] Kinds =
    {
        "steps", "cave", "tunnel", "mouth", "stalac", "pits", "pillars", "slabs",
        "overhang", "stairs", "spikes", "notch", "checker", "descend", "mix",
    };

    public static CorrGrid Make(string kind, int seed)
    {
        var rng = new Random(seed * 7919 + kind.GetHashCode() % 1000);
        // Stable per-kind seed (string.GetHashCode is randomized per process).
        rng = new Random(seed * 7919 + StableHash(kind));
        var g = new CorrGrid(W, H) { Name = $"{kind}#{seed}" };
        // Frame: side walls, a roof, the baseline floor.
        for (int r = 0; r < H; r++) { g[0, r] = true; g[W - 1, r] = true; }
        for (int c = 0; c < W; c++) g[c, 0] = true;
        for (int c = 0; c < W; c++) for (int r = Base; r < H; r++) g[c, r] = true;
        int c0 = 7;   // cols 1..6 stay a flat spawn pad
        switch (kind)
        {
            case "steps":    Steps(g, rng, c0, W - 2, 3); break;
            case "cave":     Cave(g, rng, c0, W - 2); break;
            case "tunnel":   Tunnel(g, rng, c0, W - 2); break;
            case "mouth":    Mouth(g, rng, c0, W - 2); break;
            case "stalac":   Stalac(g, rng, c0, W - 2); break;
            case "pits":     Pits(g, rng, c0, W - 2); break;
            case "pillars":  Pillars(g, rng, c0, W - 2); break;
            case "slabs":    Slabs(g, rng, c0, W - 2); break;
            case "overhang": Overhang(g, rng, c0, W - 2); break;
            case "stairs":   Stairs(g, rng, c0, W - 2); break;
            case "spikes":   Spikes(g, rng, c0, W - 2); break;
            case "notch":    Notch(g, rng, c0, W - 2); break;
            case "checker":  Checker(g, rng, c0, W - 2); break;
            case "descend":  Descend(g, rng, c0, W - 2); break;
            case "mix":
            {
                int c = c0;
                while (c < W - 6)
                {
                    int len = rng.Next(6, 13);
                    int e = Math.Min(W - 2, c + len);
                    string k = Kinds[rng.Next(Kinds.Length - 1)];
                    var sub = Make(k, rng.Next(1, 1 << 20));
                    for (int cc = c; cc < e; cc++) for (int r = 1; r < H; r++) g[cc, r] = sub[cc, r];
                    c = e;
                }
                break;
            }
            default: throw new ArgumentException(kind);
        }
        return g;
    }

    public static int StableHash(string s) { int h = 17; foreach (char ch in s) h = h * 31 + ch; return h & 0xFFFF; }

    static void Fill(CorrGrid g, int c, int r0, int r1, bool v = true) { for (int r = r0; r <= r1; r++) g[c, r] = v; }
    static void SetFloor(CorrGrid g, int c, int top) { Fill(g, c, 1, H - 1, false); Fill(g, c, top, H - 1); g[c, 0] = true; }

    static void Steps(CorrGrid g, Random rng, int a, int b, int maxStep)
    {
        int top = Base;
        for (int c = a; c < b;)
        {
            int len = rng.Next(1, 6);
            top = Math.Clamp(top + rng.Next(-maxStep, maxStep + 1), Base - 7, H - 2);
            for (int k = 0; k < len && c < b; k++, c++) SetFloor(g, c, top);
        }
    }

    static void Cave(CorrGrid g, Random rng, int a, int b)
    {
        int top = Base;
        for (int c = a; c < b;)
        {
            int len = rng.Next(2, 7);
            top = Math.Clamp(top + rng.Next(-1, 2), Base - 3, H - 2);
            int clr = rng.Next(2, 6);   // 2 tiles = 22 px (crouch), 3 = 33 px (stand)
            for (int k = 0; k < len && c < b; k++, c++)
            {
                SetFloor(g, c, top);
                Fill(g, c, 1, top - clr - 1);
            }
        }
    }

    static void Tunnel(CorrGrid g, Random rng, int a, int b)
    {
        int clr = rng.Next(3, 5);
        int ceil = Base - clr - 1;
        for (int c = a; c < b; c++)
        {
            Fill(g, c, 1, ceil);
            double p = rng.NextDouble();
            if (p < 0.18) g[c, Base - 1] = true;            // floor bump
            else if (p < 0.36) g[c, ceil + 1] = true;       // ceiling bump
        }
    }

    static void Mouth(CorrGrid g, Random rng, int a, int b)
    {
        int m = rng.Next(a + 4, a + 16);
        int clr = rng.Next(2, 5);
        int drop = rng.Next(0, 3);
        for (int c = m; c < b; c++)
        {
            SetFloor(g, c, Base + drop);
            Fill(g, c, 1, Base + drop - clr - 1);
        }
        // a lip: one tile below the roof line at the mouth half the time
        if (rng.Next(2) == 0) g[m, Base + drop - clr] = true;
    }

    static void Stalac(CorrGrid g, Random rng, int a, int b)
    {
        int roof = Base - rng.Next(5, 8);
        for (int c = a; c < b; c++)
        {
            Fill(g, c, 1, roof);
            if (rng.NextDouble() < 0.3) Fill(g, c, roof, roof + rng.Next(1, 4));
        }
    }

    static void Pits(CorrGrid g, Random rng, int a, int b)
    {
        for (int c = a; c < b;)
        {
            c += rng.Next(2, 6);
            int w = rng.Next(1, 5), d = rng.Next(1, 5);
            for (int k = 0; k < w && c < b; k++, c++) Fill(g, c, Base, Math.Min(H - 2, Base + d - 1), false);
        }
    }

    static void Pillars(CorrGrid g, Random rng, int a, int b)
    {
        for (int c = a; c < b;)
        {
            c += rng.Next(2, 7);
            int w = rng.Next(1, 3), h = rng.Next(1, 5);
            for (int k = 0; k < w && c < b; k++, c++) Fill(g, c, Base - h, Base);
        }
    }

    static void Slabs(CorrGrid g, Random rng, int a, int b)
    {
        for (int c = a; c < b;)
        {
            c += rng.Next(1, 5);
            int len = rng.Next(2, 7), y = Base - rng.Next(2, 6);
            for (int k = 0; k < len && c < b; k++, c++) g[c, y] = true;
        }
    }

    static void Overhang(CorrGrid g, Random rng, int a, int b)
    {
        for (int c = a; c < b;)
        {
            c += rng.Next(3, 8);
            int h = rng.Next(2, 6), len = rng.Next(2, 5);
            int x = Math.Min(b - 1, c);
            Fill(g, x, Base - h, Base);                       // a wall
            for (int k = 1; k <= len; k++) g[x - k, Base - h] = true;   // overhang back toward the start
            c = x + 1;
        }
    }

    static void Stairs(CorrGrid g, Random rng, int a, int b)
    {
        int top = Base;
        int dir = -1;
        for (int c = a; c < b;)
        {
            int rise = rng.Next(1, 3), run = rng.Next(1, 3);
            int flights = rng.Next(2, 6);
            for (int f = 0; f < flights && c < b; f++)
            {
                top = Math.Clamp(top + dir * rise, Base - 8, H - 2);
                for (int k = 0; k < run && c < b; k++, c++) SetFloor(g, c, top);
            }
            dir = -dir;
        }
    }

    static void Spikes(CorrGrid g, Random rng, int a, int b)
    {
        for (int c = a; c < b; c++) if (rng.NextDouble() < 0.3) g[c, Base - 1] = true;
    }

    static void Notch(CorrGrid g, Random rng, int a, int b)
    {
        for (int c = a; c < b; c++)
            if (rng.NextDouble() < 0.25) Fill(g, c, Base, Base + rng.Next(0, 2), false);
    }

    static void Checker(CorrGrid g, Random rng, int a, int b)
    {
        for (int c = a; c < b;)
        {
            c += rng.Next(2, 6);
            int w = rng.Next(2, 5), h = rng.Next(2, 4), y0 = Base - rng.Next(1, 5);
            for (int dc = 0; dc < w && c + dc < b; dc++)
                for (int dr = 0; dr < h; dr++)
                    if (((c + dc) + (y0 + dr)) % 2 == 0) g[c + dc, y0 + dr] = true;
            c += w;
        }
    }

    static void Descend(CorrGrid g, Random rng, int a, int b)
    {
        int clr = 7;
        for (int c = a; c < b;)
        {
            int len = rng.Next(2, 6);
            for (int k = 0; k < len && c < b; k++, c++) Fill(g, c, 1, Base - clr - 1);
            if (clr > 2) clr--;   // ends at 2 tiles: a crouch-height slot; 3 = standing height
        }
    }

    // Terrain from a shipped level chunk file pair: '.', 'O', 'o' and space are air
    // (FZ-6: legacy files author air as 'O'), everything else solid. 32x16 + a frame.
    public static CorrGrid FromLevels(int seed)
    {
        var files = Directory.GetFiles(LevelsDir(), "*.txt").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        var rng = new Random(seed);
        var g = new CorrGrid(34, 18);
        var a = files[rng.Next(files.Length)]; var b = files[rng.Next(files.Length)];
        g.Name = $"levels#{seed}({Path.GetFileName(a)}+{Path.GetFileName(b)})";
        for (int r = 0; r < 18; r++) { g[0, r] = true; g[33, r] = true; }
        for (int c = 0; c < 34; c++) { g[c, 0] = true; g[c, 17] = true; }
        void Put(string file, int dx)
        {
            var lines = File.ReadAllLines(file);
            for (int r = 0; r < 16 && r < lines.Length; r++)
                for (int c = 0; c < 16 && c < lines[r].Length; c++)
                {
                    char ch = lines[r][c];
                    g[1 + dx + c, 1 + r] = !(ch == '.' || ch == 'O' || ch == 'o' || ch == ' ' || ch == '~' || ch == '%');
                }
        }
        Put(a, 0); Put(b, 16);
        return g;
    }

    public static string LevelsDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "Levels"))) d = d.Parent;
        return Path.Combine(d!.FullName, "Levels");
    }
}

// ── Input scripts ────────────────────────────────────────────────────────────────────
// A script maps a frame to an input in the CANONICAL (unmirrored) frame. MouseWorldPosition
// is an OFFSET from the body; the runner converts it to world (and mirrors it).
public sealed class CorrScript
{
    public string Name;
    public int Frames;
    public Func<int, PlayerInput> At;
    public override string ToString() => Name;

    static PlayerInput Dir(int d) => new() { Left = d < 0, Right = d > 0 };

    public static CorrScript Hold(int d, int n) => new() { Name = $"hold{(d > 0 ? "R" : "L")}({n})", Frames = n, At = f => Dir(d) };
    public static CorrScript Neutral(int n) => new() { Name = $"neutral({n})", Frames = n, At = f => default };
    public static CorrScript Reverse(int k, int n) => new() { Name = $"R-then-L@{k}({n})", Frames = n, At = f => Dir(f < k ? 1 : -1) };
    public static CorrScript HoldThenNeutral(int k, int n) => new() { Name = $"R-then-neutral@{k}({n})", Frames = n, At = f => Dir(f < k ? 1 : 0) };
    public static CorrScript Tap(int on, int off, int n) => new() { Name = $"tapR({on}/{off},{n})", Frames = n, At = f => Dir(f % (on + off) < on ? 1 : 0) };
    public static CorrScript Jump(int j, int hold, int n) => new()
    {
        Name = $"R+jump@{j}x{hold}({n})", Frames = n,
        At = f => { var i = Dir(1); i.Space = f >= j && f < j + hold; return i; },
    };
    public static CorrScript JumpSpam(int period, int n) => new()
    {
        Name = $"R+jumpEvery{period}({n})", Frames = n,
        At = f => { var i = Dir(1); i.Space = f % period < 3; return i; },
    };
    public static CorrScript Crouch(int n) => new() { Name = $"R+down({n})", Frames = n, At = f => { var i = Dir(1); i.Down = true; return i; } };
    public static CorrScript CrouchToggle(int period, int n) => new()
    {
        Name = $"R+downToggle{period}({n})", Frames = n,
        At = f => { var i = Dir(1); i.Down = (f / period) % 2 == 1; return i; },
    };
    public static CorrScript Dash(int j, int n) => new()
    {
        Name = $"R+dash@{j}({n})", Frames = n,
        At = f => { var i = Dir(1); bool chord = f >= j && f < j + 4; i.Space = chord || (f >= j - 12 && f < j - 6); i.Shift = chord; return i; },
    };
    public static CorrScript Slash(int period, int n) => new()
    {
        Name = $"R+click{period}({n})", Frames = n,
        At = f => { var i = Dir(1); i.LeftClick = f % period < 2; i.MouseWorldPosition = new Vector2(30f, -4f); return i; },
    };
    public static CorrScript Up(int n) => new() { Name = $"R+up({n})", Frames = n, At = f => { var i = Dir(1); i.Up = true; return i; } };
    // The same script with Left held instead of Right (for rollback speculation).
    public CorrScript WithLeft()
    {
        var at = At;
        return new CorrScript { Name = Name + "/left", Frames = Frames, At = f => { var i = at(f); bool r = i.Right; i.Right = i.Left; i.Left = r; return i; } };
    }

    public static CorrScript RandomMash(int seed, int n)
    {
        var rng = new Random(seed);
        var seq = new PlayerInput[n];
        var cur = new PlayerInput();
        for (int f = 0; f < n; f++)
        {
            if (f % 6 == 0)
            {
                int d = rng.Next(5); // bias right
                cur = Dir(d == 0 ? -1 : d == 1 ? 0 : 1);
                cur.Space = rng.NextDouble() < 0.2;
                cur.Down = rng.NextDouble() < 0.15;
            }
            seq[f] = cur;
        }
        return new() { Name = $"mash#{seed}({n})", Frames = n, At = f => seq[f] };
    }
}

// ── Runner ───────────────────────────────────────────────────────────────────────────
public struct CorrFrame
{
    public int F;
    public Vector2 P, V;
    public string State, Action;
    public LatticeOutcome Outcome;
    public int PathCount;
    public Vector2 Total;               // ledger total force
    public float Leg, Drive, Tuck, Redirect, Jump, Other;   // ledger magnitudes
    public bool Buried;
    public int Facing;
    public override string ToString() =>
        $"{F,4} p=({P.X,8:F3},{P.Y,8:F3}) v=({V.X,7:F2},{V.Y,7:F2}) {State,-18} {Action,-14} {Outcome,-7} n={PathCount,3} " +
        $"leg={Leg,6:F0} drv={Drive,6:F0} tuck={Tuck,6:F0} rdr={Redirect,6:F0} jmp={Jump,6:F0}{(Buried ? " BURIED" : "")}";
}

public sealed class CorrCase
{
    public CorrGrid Grid;
    public CorrScript Script;
    public int Ox = 0, Oy = 0;          // grid origin (tiles)
    public Vector2 Spawn;               // canonical (unshifted, unmirrored) world spawn
    public bool Mirrored;
    public int ShiftX, ShiftY;          // extra tile shift
    // Mid-run terrain edit (canonical tile coords relative to the grid): at frame `EditFrame`
    // set cell (EditCol, EditRow) to EditSolid.
    public int EditFrame = -1, EditCol, EditRow; public bool EditSolid;
    public Func<Vector2, int, (int col, int row, bool solid)?> DynamicEdit;   // (canonical body pos, frame)   // body-relative edits
    public bool Shipped = true;

    public override string ToString() =>
        $"case {Grid.Name} script={Script}{(Mirrored ? " MIRRORED" : "")}{(ShiftX != 0 || ShiftY != 0 ? $" shift=({ShiftX},{ShiftY})" : "")}" +
        $"{(EditFrame >= 0 ? $" edit@{EditFrame}=({EditCol},{EditRow})->{(EditSolid ? "solid" : "air")}" : "")} spawn=({Spawn.X:F2},{Spawn.Y:F2})";

    public CorrCase With(Action<CorrCase> f)
    {
        var c = (CorrCase)MemberwiseClone();
        f(c);
        return c;
    }

    public static CorrCase Standard(CorrGrid g, CorrScript s, int ox = 0, int oy = 0)
    {
        var c = new CorrCase { Grid = g, Script = s, Ox = ox, Oy = oy };
        if (!g.FindStand(2, 3, out int col, out int row) && !g.FindStand(2, 2, out col, out row))
            throw new InvalidOperationException("no stand spot in " + g.Name);
        float hover = MovementConfig.Current.FoldHoverOffset;
        float bottom = PlayerCharacter.CreateBodyPolygon().GetVertices(Vector2.Zero).Max(v => v.Y);
        c.Spawn = new Vector2((ox + col + 0.5f) * Chunk.TileSize, (oy + row) * Chunk.TileSize - bottom - hover);
        return c;
    }
}

public sealed class CorrRun
{
    public CorrCase Case;
    public List<CorrFrame> Frames = new();
    public Exception Error; public int ErrorFrame = -1;
    public List<string> Violations = new();
    public HashSet<string> States = new(), Outcomes = new(), Channels = new();
    public int Ox, Oy; public float Sx = 1f;   // world transform of the canonical frame

    // Body position in the canonical frame (undo mirror and shift).
    public Vector2 Canon(Vector2 p) =>
        new((Sx < 0 ? -p.X : p.X) - Case.ShiftX * Chunk.TileSize, p.Y - Case.ShiftY * Chunk.TileSize);
    public Vector2 CanonV(Vector2 v) => new(Sx < 0 ? -v.X : v.X, v.Y);

    public string Trace(int from, int to, int every = 1)
    {
        var sb = new StringBuilder();
        for (int i = Math.Max(0, from); i < Math.Min(Frames.Count, to); i += every) sb.AppendLine(Frames[i].ToString());
        return sb.ToString();
    }
}

public static class CorrRunner
{
    public static int BuriedFrames = 8;

    // World placement: canonical tile col c, row r lands at tile (ox + c, oy + r) unmirrored,
    // or (-1 - (ox + c)) mirrored, plus the shift.
    public static CorrRun Run(CorrCase cs, Action<Simulation, int> perFrame = null)
    {
        var run = new CorrRun { Case = cs };
        int ox = cs.Ox + cs.ShiftX, oy = cs.Oy + cs.ShiftY;
        var grid = cs.Grid;
        int gx0 = ox;
        if (cs.Mirrored) { grid = cs.Grid.Mirror(); gx0 = -ox - cs.Grid.W; run.Sx = -1f; }
        run.Ox = gx0; run.Oy = oy;
        var chunks = grid.ToChunkMap(gx0, oy);
        Vector2 spawn = cs.Spawn + new Vector2(cs.ShiftX, cs.ShiftY) * Chunk.TileSize;
        if (cs.Mirrored) spawn.X = -spawn.X;
        var sim = new Simulation(chunks, spawn);
        var p = sim.Player;
        var poly = p.Body.Polygon;
        var cfg = MovementConfig.Current;

        int burialRun = 0;
        for (int f = 0; f < cs.Script.Frames; f++)
        {
            if (cs.EditFrame == f) Edit(sim, run, cs.EditCol, cs.EditRow, cs.EditSolid);
            if (cs.DynamicEdit != null && run.Frames.Count > 0)
            {
                var e = cs.DynamicEdit(run.Canon(run.Frames[^1].P), f);
                if (e is var (ec, er, es)) Edit(sim, run, ec, er, es);
            }
            var inp = Map(cs.Script.At(f), p.Body.Position, cs.Mirrored);
            try { sim.Step(inp); }
            catch (Exception ex) { run.Error = ex; run.ErrorFrame = f; run.Violations.Add($"exception f={f}: {ex.GetType().Name}: {ex.Message}"); break; }
            perFrame?.Invoke(sim, f);
            var fr = Record(sim, f, run);
            run.Frames.Add(fr);

            if (!Finite(p.Body.Position) || !Finite(p.Body.Velocity))
            { run.Violations.Add($"nonfinite f={f}: {fr}"); break; }
            if (fr.Buried) { if (++burialRun == BuriedFrames) run.Violations.Add($"buried f={f - BuriedFrames + 1}..: {fr}"); }
            else burialRun = 0;
            CheckCaps(run, fr, cfg, p);
        }
        return run;
    }

    // Rollback check: straight run vs a run that at frame k snapshots, plays `wrongFrames`
    // frames of `wrong` input, restores and continues with the true input.
    public static (CorrRun straight, CorrRun rolled) RunRollback(CorrCase cs, int k, CorrScript wrong, int wrongFrames)
    {
        var a = Run(cs);
        var run = new CorrRun { Case = cs };
        var chunks = cs.Grid.ToChunkMap(cs.Ox, cs.Oy);
        var sim = new Simulation(chunks, cs.Spawn);
        var p = sim.Player;
        for (int f = 0; f < cs.Script.Frames; f++)
        {
            if (f == k)
            {
                var snap = sim.Snapshot();
                for (int w = 0; w < wrongFrames; w++) sim.Step(Map(wrong.At(f + w), p.Body.Position, false));
                sim.Restore(snap);
            }
            if (cs.EditFrame == f) Edit(sim, run, cs.EditCol, cs.EditRow, cs.EditSolid);
            sim.Step(Map(cs.Script.At(f), p.Body.Position, false));
            run.Frames.Add(Record(sim, f, run));
        }
        return (a, run);
    }

    static void Edit(Simulation sim, CorrRun run, int col, int row, bool solid)
    {
        int gtx = run.Sx < 0 ? run.Ox + (run.Case.Grid.W - 1 - col) : run.Ox + col;
        int gty = run.Oy + row;
        sim.Chunks.EditorSetCell(gtx, gty, solid ? TileState.Solid : TileState.Empty, TileType.Stone);
    }

    public static PlayerInput Map(PlayerInput i, Vector2 body, bool mirror)
    {
        var o = i;
        var off = i.MouseWorldPosition;
        if (mirror) { o.Left = i.Right; o.Right = i.Left; off.X = -off.X; }
        o.MouseWorldPosition = body + off;
        o.MouseGesturePosition = o.MouseWorldPosition;
        return o;
    }

    static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    static CorrFrame Record(Simulation sim, int f, CorrRun run)
    {
        var p = sim.Player;
        var fr = new CorrFrame
        {
            F = f, P = p.Body.Position, V = p.Body.Velocity,
            State = p.CurrentStateName, Action = p.CurrentActionName,
            Outcome = p.CorrectorDebug.LatticeOutcome, PathCount = p.CorrectorDebug.LatticePathCount,
            Total = p.ForceLedger.TotalForce, Facing = p.Facing,
        };
        var L = p.ForceLedger;
        for (int i = 0; i < L.ChannelCount; i++)
        {
            float m = L.Channels[i].Force.Length();
            switch (L.Channels[i].Channel)
            {
                case CorrectionChannel.LegServo: fr.Leg += m; break;
                case CorrectionChannel.Drive: fr.Drive += m; break;
                case CorrectionChannel.Tuck: fr.Tuck += m; break;
                case CorrectionChannel.Redirect: fr.Redirect += m; break;
                case CorrectionChannel.Jump: fr.Jump += m; break;
                default: fr.Other += m; break;
            }
            if (m > 1e-3f) run.Channels.Add(L.Channels[i].Channel.ToString());
        }
        fr.Buried = Buried(sim.Chunks, p.Body);
        run.States.Add(fr.State);
        run.Outcomes.Add(fr.Outcome.ToString());
        return fr;
    }

    // Deep burial: the centre, or any vertex pulled 40% toward the centre, inside a solid cell.
    public static bool Buried(ChunkMap chunks, PhysicsBody b)
    {
        if (TileQuery.IsSolidAt(chunks, b.Position.X, b.Position.Y)) return true;
        foreach (var v in b.Polygon.GetVertices(b.Position))
        {
            var q = b.Position + 0.6f * (v - b.Position);
            if (TileQuery.IsSolidAt(chunks, q.X, q.Y)) return true;
        }
        return false;
    }

    static void CheckCaps(CorrRun run, CorrFrame fr, MovementConfig cfg, PlayerCharacter p)
    {
        var L = p.ForceLedger;
        for (int i = 0; i < L.ChannelCount; i++)
        {
            float m = L.Channels[i].Force.Length();
            float cap = L.Channels[i].Channel switch
            {
                CorrectionChannel.LegServo => cfg.FoldLegForce,
                CorrectionChannel.Drive => MathF.Max(cfg.FoldDriveForce, cfg.SlipDriveForce),
                CorrectionChannel.Tuck => cfg.FoldTuckForce,
                CorrectionChannel.Redirect => cfg.FoldRedirectForce,
                CorrectionChannel.Jump => cfg.JumpPushForce,
                _ => float.PositiveInfinity,
            };
            if (m > cap * 1.01f + 1f)
                run.Violations.Add($"cap f={fr.F} {L.Channels[i].Channel} |F|={m:F0} > cap {cap:F0} in {fr.State}");
        }
    }

    // First frame where two runs (canonical frame) differ by more than tol in position.
    public static int Diverge(CorrRun a, CorrRun b, float tol, out string detail)
    {
        int n = Math.Min(a.Frames.Count, b.Frames.Count);
        for (int i = 0; i < n; i++)
        {
            var pa = a.Canon(a.Frames[i].P); var pb = b.Canon(b.Frames[i].P);
            var va = a.CanonV(a.Frames[i].V); var vb = b.CanonV(b.Frames[i].V);
            if ((pa - pb).Length() > tol || (tol == 0f && va != vb) || a.Frames[i].State != b.Frames[i].State)
            {
                detail = $"frame {i}: A p=({pa.X:F4},{pa.Y:F4}) v=({va.X:F4},{va.Y:F4}) {a.Frames[i].State} {a.Frames[i].Outcome}" +
                         $" | B p=({pb.X:F4},{pb.Y:F4}) v=({vb.X:F4},{vb.Y:F4}) {b.Frames[i].State} {b.Frames[i].Outcome}";
                return i;
            }
        }
        detail = ""; return -1;
    }

    // Per-frame canonical-frame distance between two runs (position + velocity·dt).
    public static float[] Gap(CorrRun a, CorrRun b)
    {
        int n = Math.Min(a.Frames.Count, b.Frames.Count);
        var g = new float[n];
        for (int i = 0; i < n; i++)
            g[i] = (a.Canon(a.Frames[i].P) - b.Canon(b.Frames[i].P)).Length()
                 + (a.CanonV(a.Frames[i].V) - b.CanonV(b.Frames[i].V)).Length() / 60f;
        return g;
    }

    // A one-frame jump of the gap from below `quiet` to above `loud`: a discrete decision
    // that went differently while the two runs were still (nearly) identical. Returns the
    // frame or -1.
    public static int GapJump(float[] g, float quiet = 1e-3f, float loud = 0.05f)
    {
        for (int i = 1; i < g.Length; i++) if (g[i - 1] < quiet && g[i] > loud) return i;
        return -1;
    }

    // Under a steady hold, did the last `window` frames oscillate? Returns a description or null.
    public static string LimitCycle(CorrRun r, int window)
    {
        if (r.Frames.Count < window + 10) return null;
        var fs = r.Frames.Skip(r.Frames.Count - window).ToList();
        float netX = MathF.Abs(fs[^1].P.X - fs[0].P.X), netY = MathF.Abs(fs[^1].P.Y - fs[0].P.Y);
        float pathX = 0f, pathY = 0f; int flips = 0, vflips = 0;
        for (int i = 1; i < fs.Count; i++)
        {
            pathX += MathF.Abs(fs[i].P.X - fs[i - 1].P.X);
            pathY += MathF.Abs(fs[i].P.Y - fs[i - 1].P.Y);
            if (fs[i].Outcome != fs[i - 1].Outcome) flips++;
            if (fs[i].State != fs[i - 1].State) vflips++;
        }
        if (netX < 2f && pathX > 12f) return $"x-oscillation net {netX:F1} path {pathX:F1}";
        if (netX < 2f && netY < 2f && pathY > 12f) return $"y-vibration net {netY:F1} path {pathY:F1}";
        if (netX < 2f && vflips > 6) return $"state flapping {vflips} transitions while stuck";
        return null;
    }
}
