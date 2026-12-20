using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;

namespace MTile.Tests.Sweep;

// Terrain sweep harness (TERRAIN_FINDINGS.md). Works directly on a ChunkMap: no bodies,
// no players, so thousands of edit ops run per second. Three things live here:
//   * DeepState: a canonical, order-independent text dump of EVERY piece of terrain state
//     (dense grid on all three layers, flags/damage, the sprout graph incl. list order,
//     every sparse side table, clocks). Two maps with the same DeepState are the same map.
//   * Orphans: per-tile side-table entries that disagree with the tile they describe.
//   * a seeded random edit-op generator (Op) over a small arena that straddles chunk seams
//     and negative coordinates.
public static class SweepTerrainHarness
{
    // Arena: 24 x 14 cells starting at (-12, -6), so it straddles the chunk seams at
    // gtx = 0 / -16 and gty = 0 and has negative coordinates on both axes.
    public const int OriginX = -12, OriginY = -6;
    public const string Arena =
        "........................\n" +
        "........................\n" +
        "........................\n" +
        "......XX................\n" +
        "......XX..........X.....\n" +
        "..................X.....\n" +
        "........................\n" +
        "...........XXX..........\n" +
        "........................\n" +
        "X......................X\n" +
        "XX....................XX\n" +
        "XXXXXXXXXX....XXXXXXXXXX\n" +
        "XXXXXXXXXXXXXXXXXXXXXXXX\n" +
        "XXXXXXXXXXXXXXXXXXXXXXXX\n";
    public const int W = 24, H = 14;

    public static ChunkMap Build()
    {
        var m = AsciiTerrain.FromAscii(Arena, OriginX, OriginY);
        // Give the arena some materials besides Stone so material-dependent paths run.
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                int gx = OriginX + x, gy = OriginY + y;
                if (m.GetCellState(gx, gy) != TileState.Solid) continue;
                var t = ((x * 7 + y * 3) % 5) switch { 0 => TileType.Dirt, 1 => TileType.Sand, _ => TileType.Stone };
                SetTypeDirect(m, gx, gy, t);
            }
        m.RecomputeTerrainHash();
        return m;
    }

    private static void SetTypeDirect(ChunkMap m, int gx, int gy, TileType t)
    {
        m.TryGet(new Point(gx >> 4, gy >> 4), out var c);
        c.Tiles[gx & 15, gy & 15].Type = t;
    }

    // ── Deep state ───────────────────────────────────────────────────────────────
    public static List<string> DeepState(ChunkMap m, bool includeTerrainHash = true)
    {
        var lines = new List<string>();
        foreach (var c in m.OrderBy(c => c.ChunkPos.X).ThenBy(c => c.ChunkPos.Y))
        {
            var cp = c.ChunkPos;
            lines.Add($"chunk {cp.X},{cp.Y}");
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                {
                    int gx = cp.X * 16 + tx, gy = cp.Y * 16 + ty;
                    var t = c.Tiles[tx, ty];
                    var b = c.BackTiles[tx, ty];
                    var f = c.FrontTiles[tx, ty];
                    bool any = t.State != TileState.Empty || t.Fluid != 0 || t.Team != 0 || t.Sprout != null
                            || b.State != TileState.Empty || f.State != TileState.Empty
                            || c.Flags[tx, ty] != CellFlags.None || c.RegenFrames[tx, ty] != 0
                            || c.DamageMid[tx, ty] != 0 || c.DamageBack[tx, ty] != 0 || c.DamageFront[tx, ty] != 0;
                    if (!any) continue;
                    // An Empty mid cell's Type is a journal artefact (BreakCell keeps it so
                    // RevertTile can restore it); it's not observable, so leave it out.
                    string type = t.State == TileState.Empty ? "-" : t.Type.ToString();
                    lines.Add($"  cell {gx},{gy} mid={t.State}/{type} team={t.Team} fluid={t.Fluid} sproutRef={(t.Sprout != null ? $"{t.Sprout.Gtx},{t.Sprout.Gty}" : "null")}" +
                              $" back={b.State}/{(b.State == TileState.Empty ? "-" : b.Type.ToString())} front={f.State}/{(f.State == TileState.Empty ? "-" : f.Type.ToString())}" +
                              $" flags={c.Flags[tx, ty]} regen={c.RegenType[tx, ty]}/{c.RegenFrames[tx, ty]}" +
                              $" dmg={Bits(c.DamageMid[tx, ty])}/{Bits(c.DamageBack[tx, ty])}/{Bits(c.DamageFront[tx, ty])}");
                }
        }
        int i = 0;
        foreach (var n in m.Graph.Growing) lines.Add($"growing[{i++}] {Node(n)}");
        i = 0;
        foreach (var n in m.Graph.Pending) lines.Add($"pending[{i++}] {Node(n)}");
        Sorted(lines, "foam", m.Foam.Entries.Select(kv => $"{kv.Key} {Bits(kv.Value)}"));
        Sorted(lines, "spikeSeed", m.SpikeSeeds.Entries.Select(kv => $"{kv.Key} {kv.Value}"));
        Sorted(lines, "spikeWear", m.SpikeWear.Entries.Select(kv => $"{kv.Key} {Bits(kv.Value.Wear)} {kv.Value.LastHitId}"));
        Sorted(lines, "crystal", m.Crystals.Entries.Select(kv => $"{kv.Key} {kv.Value.Wave} {kv.Value.SeededFrame} {kv.Value.RequestFrame} {kv.Value.BrokenFrame} {kv.Value.Base}"));
        Sorted(lines, "mass", m.Mass.Entries.Select(kv => $"{kv.Key} {Bits(kv.Value.Amount)} {kv.Value.Wave}"));
        Sorted(lines, "waveCell", m.Waves.CellEntries.Select(kv => $"{kv.Key} {kv.Value}"));
        Sorted(lines, "own", m.Ownership.Entries.Select(kv => $"{kv.Key} {kv.Value.Owner} {kv.Value.PlacedFrame} {kv.Value.FadeFrames}"));
        Sorted(lines, "thornCell", m.Thorns.CellEntries.Select(kv => $"{kv.Key} {kv.Value}"));
        Sorted(lines, "rot", m.Rot.Entries.Select(kv => $"{kv.Key} t{kv.Value.Team} l{kv.Value.Loose} f{kv.Value.InfectedFrame} s{kv.Value.NextSide} u{kv.Value.NextUp} src{kv.Value.SrcGtx},{kv.Value.SrcGty}"));
        Sorted(lines, "rotRoot", m.Rot.Roots.Select(kv => $"{kv.Key} {kv.Value}"));
        Sorted(lines, "eater", m.BlockEater.Entries.Select(kv => $"{kv.Key} {kv.Value.Team} {kv.Value.InfectedFrame}"));
        lines.Add($"clock={Bits(m.SproutClock)} frame={m.TerrainFrame} loaded={m.LoadedChunkCount}");
        lines.Add($"checksumTerrain={m.ChecksumTerrain():X16}");
        if (includeTerrainHash) lines.Add($"terrainHash={m.TerrainHash:X16}");
        return lines;
    }

    private static string Bits(float f) => f == 0f ? "0" : $"{f:R}";
    private static string Node(TileSproutNode n)
        => $"{n.Gtx},{n.Gty} z{n.Layer} {n.Status} {n.Type} faces={n.Faces} def={n.DeferredSolidFaces} anchor={n.AnchorLayer?.ToString() ?? "-"}" +
           $" age={Bits(n.Age)} life={Bits(n.Lifetime)} req={Bits(n.RequestTime)} own={n.Owner} src={n.Source} order={n.PlaceOrder} wave={n.WaveId}";
    private static void Sorted(List<string> lines, string tag, IEnumerable<string> items)
    {
        foreach (var s in items.OrderBy(s => s, StringComparer.Ordinal)) lines.Add($"{tag} {s}");
    }

    public static string FirstDiff(List<string> a, List<string> b, string la = "A", string lb = "B")
    {
        var sa = new HashSet<string>(a);
        var sb = new HashSet<string>(b);
        var onlyA = a.Where(s => !sb.Contains(s)).Take(8).ToList();
        var onlyB = b.Where(s => !sa.Contains(s)).Take(8).ToList();
        if (onlyA.Count == 0 && onlyB.Count == 0)
        {
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
                if (a[i] != b[i]) return $"order differs at line {i}: {la}='{a[i]}' {lb}='{b[i]}'";
            return a.Count == b.Count ? null : $"line count {a.Count} vs {b.Count}";
        }
        var sbd = new StringBuilder();
        foreach (var s in onlyA) sbd.AppendLine($"  only {la}: {s}");
        foreach (var s in onlyB) sbd.AppendLine($"  only {lb}: {s}");
        return sbd.ToString();
    }

    // ── Orphans / consistency ─────────────────────────────────────────────────────
    public static List<string> Orphans(ChunkMap m)
    {
        var o = new List<string>();
        // Graph <-> grid.
        foreach (var n in m.Graph.Growing)
        {
            var st = m.GetCellState(n.Gtx, n.Gty, n.Layer);
            if (st != TileState.Sprouting) o.Add($"growing node {n.Gtx},{n.Gty} z{n.Layer} but cell is {st}");
            if (n.Layer == TileZLayer.Mid && m.TryGet(new Point(n.Gtx >> 4, n.Gty >> 4), out var c)
                && !ReferenceEquals(c.Tiles[n.Gtx & 15, n.Gty & 15].Sprout, n))
                o.Add($"growing node {n.Gtx},{n.Gty}: Tile.Sprout does not point at it");
        }
        foreach (var n in m.Graph.Pending)
        {
            var st = m.GetCellState(n.Gtx, n.Gty, n.Layer);
            if (n.Layer == TileZLayer.Mid ? !st.IsOpen() : st != TileState.Empty)
                o.Add($"pending ghost {n.Gtx},{n.Gty} z{n.Layer} on a {st} cell");
        }
        foreach (var c in m)
            for (int tx = 0; tx < 16; tx++)
                for (int ty = 0; ty < 16; ty++)
                {
                    int gx = c.ChunkPos.X * 16 + tx, gy = c.ChunkPos.Y * 16 + ty;
                    var t = c.Tiles[tx, ty];
                    if (t.State == TileState.Sprouting && !m.Graph.TryGet(gx, gy, out _))
                        o.Add($"Sprouting cell {gx},{gy} has no graph node");
                    if (t.State == TileState.Spike)
                    {
                        bool solidNb = m.IsSolidCell(gx, gy + 1) || m.IsSolidCell(gx - 1, gy)
                                    || m.IsSolidCell(gx + 1, gy) || m.IsSolidCell(gx, gy - 1);
                        if (!solidNb) o.Add($"spike {gx},{gy} clings to nothing (no Solid 4-neighbour)");
                    }
                    if (c.DamageMid[tx, ty] > 0 && t.State != TileState.Solid)
                        o.Add($"damage {c.DamageMid[tx, ty]} on a {t.State} mid cell {gx},{gy}");
                    if ((c.Flags[tx, ty] & CellFlags.Charged) != 0 && t.State != TileState.Solid)
                        o.Add($"charge flag on a {t.State} cell {gx},{gy}");
                }
        foreach (var kv in m.Foam.Entries)
        {
            var (x, y, z) = kv.Key;
            if (m.GetCellState(x, y, z) != TileState.Solid || m.GetCellType(x, y, z) != TileType.Foam)
                o.Add($"foam timer on {x},{y} z{z} which is {m.GetCellState(x, y, z)}/{m.GetCellType(x, y, z)}");
        }
        foreach (var kv in m.SpikeSeeds.Entries)
            if (m.GetCellState(kv.Key.gtx, kv.Key.gty) != TileState.Spike) o.Add($"spike seed on non-spike {kv.Key}");
        foreach (var kv in m.SpikeWear.Entries)
            if (m.GetCellState(kv.Key.gtx, kv.Key.gty) != TileState.Spike) o.Add($"spike wear on non-spike {kv.Key}");
        foreach (var kv in m.Ownership.Entries)
        {
            var (x, y, z) = kv.Key;
            var st = m.GetCellState(x, y, z);
            if (st != TileState.Solid && st != TileState.Sprouting) o.Add($"ownership {kv.Value.Owner} on {st} cell {x},{y} z{z}");
        }
        foreach (var kv in m.Thorns.CellEntries)
            if (m.GetCellState(kv.Key.gtx, kv.Key.gty) != TileState.Spike) o.Add($"thorn-patch cell on non-spike {kv.Key}");
        foreach (var kv in m.Rot.Roots)
            if (m.GetCellState(kv.Key.gtx, kv.Key.gty) != TileState.Spike) o.Add($"rot root on non-spike {kv.Key}");
        return o;
    }

    // TerrainHash maintained incrementally must equal a from-scratch recompute.
    public static (ulong live, ulong fresh) HashCheck(ChunkMap m)
    {
        ulong live = m.TerrainHash;
        m.RecomputeTerrainHash();
        return (live, m.TerrainHash);
    }

    // ── Ops ────────────────────────────────────────────────────────────────────────
    public enum OpKind { Stroke, PaintStroke, Request, Place, Spike, Deposit, Damage, DamageStack, Break, Harvest, Charge, HitSpike, Force, Tick, TickMany }

    public readonly record struct Op(OpKind Kind, int X, int Y, TileType Type, byte Owner, float Amount, int Team, int HitId, int Ticks,
                                     int PathSeed = 0)
    {
        public override string ToString() => $"{Kind}({X},{Y},{Type},o{Owner},a{Amount:0.###},t{Team},h{HitId},n{Ticks})";
    }

    private static readonly TileType[] BuildTypes = { TileType.Stone, TileType.Dirt, TileType.Sand, TileType.Foam };

    public static Op RandomOp(Random r, int hitIdBase)
    {
        int x = OriginX + r.Next(-1, W + 1), y = OriginY + r.Next(-1, H + 1);
        var type = BuildTypes[r.Next(BuildTypes.Length)];
        byte owner = (byte)r.Next(0, 3);
        int roll = r.Next(100);
        if (roll < 12)
            return new Op(roll < 7 ? OpKind.Stroke : OpKind.PaintStroke, x, y, type, (byte)r.Next(1, 3),
                          0.6f + (float)r.NextDouble() * 1.6f, r.Next(0, 2), 0, r.Next(3, 14), r.Next());
        roll = 12 + r.Next(88);
        OpKind k = roll switch
        {
            < 14 => OpKind.Request,
            < 22 => OpKind.Place,
            < 30 => OpKind.Spike,
            < 46 => OpKind.Deposit,
            < 54 => OpKind.Damage,
            < 58 => OpKind.DamageStack,
            < 62 => OpKind.Break,
            < 64 => OpKind.Harvest,
            < 66 => OpKind.Charge,
            < 70 => OpKind.HitSpike,
            < 72 => OpKind.Force,
            < 94 => OpKind.Tick,
            _    => OpKind.TickMany,
        };
        if (k == OpKind.Deposit && r.Next(5) == 0) type = TileType.Spike;
        float amount = k switch
        {
            OpKind.Deposit => 0.1f + (float)r.NextDouble() * 3f,
            OpKind.Damage or OpKind.DamageStack => (float)r.NextDouble() * 8f,
            OpKind.HitSpike => 0.1f + (float)r.NextDouble() * 0.5f,
            _ => 0f,
        };
        return new Op(k, x, y, type, owner, amount, r.Next(0, 2), hitIdBase + r.Next(0, 4), k == OpKind.TickMany ? r.Next(10, 140) : 1);
    }

    public static void Apply(ChunkMap m, in Op op)
    {
        const float dt = 1f / 60f;
        switch (op.Kind)
        {
            case OpKind.Stroke:
            case OpKind.PaintStroke:
                foreach (var (px, py) in Path(op))
                {
                    if (op.Kind == OpKind.Stroke)
                        m.TryRequestTile(px, py, op.Type, owner: op.Owner, source: (op.PathSeed & 1) == 0 ? SproutSource.Paint : SproutSource.Place);
                    else
                        m.Mass.Deposit(m, px, py, op.Amount, op.Type, owner: op.Owner, team: op.Team);
                }
                break;
            case OpKind.Request: m.TryRequestTile(op.X, op.Y, op.Type, owner: op.Owner); break;
            case OpKind.Place:   m.TryRequestTile(op.X, op.Y, op.Type, owner: op.Owner, source: SproutSource.Place); break;
            case OpKind.Spike:   m.TryRequestSpike(op.X, op.Y, op.Team, rooting: op.Owner == 1); break;
            case OpKind.Deposit: m.Mass.Deposit(m, op.X, op.Y, op.Amount, op.Type, owner: op.Owner, team: op.Team); break;
            case OpKind.Damage:  m.DamageCell(op.X, op.Y, op.Amount); break;
            case OpKind.DamageStack: m.DamageCellStack(op.X, op.Y, op.Amount); break;
            case OpKind.Break:   m.BreakCell(op.X, op.Y); break;
            case OpKind.Harvest: m.HarvestCell(op.X, op.Y, out _); break;
            case OpKind.Charge:  if (m.IsSolidCell(op.X, op.Y)) m.Charge.Set(op.X, op.Y); break;
            case OpKind.HitSpike: m.HitSpike(op.X, op.Y, op.HitId, op.Amount); break;
            case OpKind.Force:   m.ForceSprout(op.X, op.Y, op.Type, op.Owner); break;
            case OpKind.Tick:    m.TickSprouts(dt); m.ClearChargedBreaks(); break;
            case OpKind.TickMany:
                for (int i = 0; i < op.Ticks; i++) { m.TickSprouts(dt); m.ClearChargedBreaks(); }
                break;
        }
    }

    // A 4-connected random walk of op.Ticks cells from (X, Y): one build stroke.
    public static IEnumerable<(int x, int y)> Path(Op op)
    {
        var r = new Random(op.PathSeed);
        int x = op.X, y = op.Y, dir = r.Next(4);
        for (int i = 0; i < op.Ticks; i++)
        {
            yield return (x, y);
            if (r.Next(3) == 0) dir = r.Next(4);
            switch (dir) { case 0: x++; break; case 1: x--; break; case 2: y++; break; default: y--; break; }
        }
    }

    public static List<Op> Script(int seed, int count)
    {
        var r = new Random(seed);
        var ops = new List<Op>(count);
        for (int i = 0; i < count; i++) ops.Add(RandomOp(r, 1000 + i / 7));
        return ops;
    }

    // ── ASCII ────────────────────────────────────────────────────────────────────
    // X solid stone, d dirt, s sand, f foam, H hardened, + sprouting, ^ spike (seeding '!'),
    // o pending ghost, ' ' empty; '*' marks cells listed in `mark`.
    public static string Ascii(ChunkMap m, int x0 = OriginX - 1, int y0 = OriginY - 1, int w = W + 2, int h = H + 2,
                               params (int x, int y)[] mark)
    {
        var sb = new StringBuilder();
        sb.Append("      ");
        for (int x = 0; x < w; x++) sb.Append(((x0 + x) % 10 + 10) % 10);
        sb.AppendLine();
        for (int y = 0; y < h; y++)
        {
            int gy = y0 + y;
            sb.Append($"{gy,5} ");
            for (int x = 0; x < w; x++)
            {
                int gx = x0 + x;
                char ch = Glyph(m, gx, gy);
                foreach (var mk in mark) if (mk.x == gx && mk.y == gy) ch = '*';
                sb.Append(ch);
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static char Glyph(ChunkMap m, int gx, int gy)
    {
        var st = m.GetCellState(gx, gy);
        switch (st)
        {
            case TileState.Solid:
                return m.GetCellType(gx, gy) switch
                {
                    TileType.Stone => 'X', TileType.Dirt => 'd', TileType.Sand => 's', TileType.Foam => 'f',
                    TileType.Hardened => 'H', _ => '#',
                };
            case TileState.Sprouting: return '+';
            case TileState.Spike: return m.SpikeSeeds.Has(gx, gy) ? '!' : '^';
        }
        if (m.Graph.TryGet(gx, gy, out _)) return 'o';
        return '.';
    }
}
