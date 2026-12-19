using System;
using Microsoft.Xna.Framework;

namespace MTile;

// Lattice path planner (Plans/LATTICE_PATH_PLANNER.md): the spatial DP that
// generates the fold's reference path. Phase 0/1 built it as a freeze-frame
// oracle (Game1, beside the old state-space LatticePlanner); it is now the
// fold's only reference generator, tracked by LatticeTracker.
//
// The solve, per the plan:
//   - a world-aligned cell grid (TileSize / LatticeCellsPerTile) over a
//     radial horizon: nodes within L of the seed (revised 2026-09-30, below);
//   - nodes are candidate BODY-CENTER positions; a node is admissible iff the
//     center lies outside every stamped C-obstacle (§3.1);
//   - edges are primitive lattice offsets filtered by the cone
//     dot(ô, u) ≥ cosθ > 0 — pure geometry, no actuation, no velocity (§3.3);
//     cosθ > 0 is what makes the graph a DAG (projection onto u strictly
//     increases along every edge), so one pass over nodes sorted by p is a
//     valid DP order;
//   - cost: per-edge RISE (px climbed — table-invariant; drops are free),
//     hover toward the surface below per px of path (state-supplied on/off),
//     seed-edge velocity bias (§3.4–3.5);
//   - goal: the reachable node maximizing progress·w_prog − cost; a bonk is
//     a route that is not worth its cost (§3.4, revised): the goal stops
//     short of the horizon's rim.
//
// Radial horizon (2026-09-30). The window was the cone's footprint — L along
// u, the reach of every admitted offset across — and under a near-90° cone
// that box overflowed MaxCells and was trimmed. With the costs near zero (a
// jump: rise free, hover off) the argmax ran to the trimmed box's far
// corner: 4.4·L out, at an angle the trim chose (62° against a 76° u), and
// the extra sideways travel it demanded landed wherever the DP's ties put
// it — at the start, so a directional jump planned a flat run-up the
// tracker followed forever. On a disk the most progress along u is the one
// point seed + L·u: the goal lies along intent, at the lookahead distance.
//
// Output samples carry the plan's §3.6 support fields: FloorY = the C-space
// surface below the node (Pos.Y + floorBelow), Grounded = floorBelow within
// BallisticPredictor.SupportReach — the same test the coast predictor uses.
// No timing: Vel is left zero; the caller time-parameterizes the polyline.
//
// Determinism: pooled fixed-size arrays, no allocation per solve (after the
// instance is built), deterministic orders (float-key sort; equal keys can
// permute but equal-p nodes never share an edge, so any tie order yields the
// same DP result). No statics beyond immutable tables. Scratch only, fully
// rewritten every solve — never snapshot state.
public sealed class LatticePathPlanner
{
    public const int MaxCells = 4096;   // pooled scratch bound; window clamps to fit
    public const int MaxPath  = 256;    // ≥ any monotone path across a MaxCells window
    // The ONE clearance number of the lattice engine (px): the DP stamps every
    // C-obstacle inflated by this, and LatticeTracker's tile rows demand this
    // much room off every face. Deliberately tiny — the tiles are hard rows
    // in the tracker's QP, so inflation here has no safety role; it only
    // keeps the path from riding flush. It is NOT the tracker's band (half a
    // cell around the path): the band is a path-FOLLOWING tolerance, not a
    // clearance. Inflating by the band (the 2026-08-24 "margin = band" rule,
    // adopted before the tracker had tile rows) made the tightest passable
    // corridor unrepresentable. The arithmetic: a 2-high corridor leaves the
    // 19.2 px body 2.8 px of vertical room; at 3 cells per tile the cell
    // centers below a tile-top floor sit 1.83, 5.5, 9.17, 12.83 px under it
    // and the corridor's free band is 7.2–10 px, so the 9.17 center stays
    // free for any inflation ≤ 0.83 px (the grid is world-aligned and divides
    // the tile, so this is arithmetic, not luck). The tracker's floor and
    // ceiling rows need 2·Clearance < 2.8. LatticePathPlannerTests'
    // TwoHighCorridor_* tests guard both. The binding case is HORIZONTAL: a
    // 1-wide hole (11 px) leaves the 10.08 px-wide body 0.92 px of room, so
    // the tracker's wall rows need 2·Clearance < 0.92; the DP's middle cell
    // (odd cells-per-tile) sits exactly on the tile center and stays free for
    // any Clearance < 0.46. At 0.5 every node in a 1-wide hole was blocked:
    // a jump under one planned a Refused dead end and braked into its notch.
    // LatticePathPlannerTests' OneWideHole_* test guards it. Body-relative
    // px, deliberately independent of Chunk.TileSize.
    public const float Clearance = 0.25f;
    private const float LateralTieBreak = 0.05f;   // ray-distance tie-break scale (normalized by L) — an ε, not a knob

    // ── Primitive offset table (§3.3): |dx|,|dy| ≤ Radius, gcd = 1 ───────────
    // Each offset carries the cells its segment crosses (conservative
    // supercover — a segment through a cell corner requires both side cells
    // free, so a body never slips through a checkerboard pinch). Radius 3
    // (decided 2026-08-24): 32 offsets, steepest slope 3 (≈ 72°), 15 forward
    // edges per node under a near-90° cone.
    private const int Radius = 3;
    private struct Offset
    {
        public sbyte Dx, Dy;
        public sbyte[] Cross;              // crossed cells as (x,y) pairs, excluding the ends
        public int    CrossCount;          // number of pairs
        public Vector2 Unit;
        public float  Len;                 // in cells
    }
    private static readonly Offset[] AllOffsets = BuildOffsets();

    private static Offset[] BuildOffsets()
    {
        var list = new System.Collections.Generic.List<Offset>();
        for (int dx = 0; dx <= Radius; dx++)
        for (int dy = 0; dy <= Radius; dy++)
        {
            if (dx == 0 && dy == 0) continue;
            if (Gcd(dx, dy) != 1) continue;            // primitive only
            var cross = Supercover(dx, dy);
            foreach (int sx in dx == 0 ? new[] { 1 } : new[] { 1, -1 })
            foreach (int sy in dy == 0 ? new[] { 1 } : new[] { 1, -1 })
            {
                var o = new Offset { Dx = (sbyte)(dx * sx), Dy = (sbyte)(dy * sy) };
                o.CrossCount = cross.Count;
                o.Cross = new sbyte[2 * cross.Count];
                for (int i = 0; i < cross.Count; i++)
                {
                    o.Cross[2 * i]     = (sbyte)(cross[i].x * sx);
                    o.Cross[2 * i + 1] = (sbyte)(cross[i].y * sy);
                }
                o.Len  = MathF.Sqrt(o.Dx * o.Dx + o.Dy * o.Dy);
                o.Unit = new Vector2(o.Dx / o.Len, o.Dy / o.Len);
                list.Add(o);
            }
        }
        return list.ToArray();
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }

    // Cells the center-to-center segment (0,0) → (dx,dy) passes through,
    // excluding both ends, for dx,dy ≥ 0 with gcd 1. Exact: the segment
    // crosses the x boundary before cell i at t = (2i−1)/(2dx) and the y
    // boundary before cell j at t = (2j−1)/(2dy); compare as integers. A
    // simultaneous crossing is a corner — both side cells are added
    // (conservative), then the diagonal cell.
    private static System.Collections.Generic.List<(int x, int y)> Supercover(int dx, int dy)
    {
        var cells = new System.Collections.Generic.List<(int x, int y)>();
        int cx = 0, cy = 0, i = 1, j = 1;
        while (i <= dx || j <= dy)
        {
            long a = i <= dx ? (long)(2 * i - 1) * dy : long.MaxValue;
            long b = j <= dy ? (long)(2 * j - 1) * dx : long.MaxValue;
            if (a < b)      { cx++; i++; }
            else if (b < a) { cy++; j++; }
            else            { cells.Add((cx + 1, cy)); cells.Add((cx, cy + 1)); cx++; cy++; i++; j++; }
            cells.Add((cx, cy));
        }
        cells.RemoveAt(cells.Count - 1);               // the end cell itself
        return cells;
    }

    // ── Pooled per-solve scratch ─────────────────────────────────────────────
    private readonly bool[]  _blocked    = new bool[MaxCells];
    private readonly bool[]  _reachable  = new bool[MaxCells];
    private readonly float[] _floorBelow = new float[MaxCells];
    private readonly float[] _dp         = new float[MaxCells];
    private readonly int[]   _parent     = new int[MaxCells];
    private readonly int[]   _queue      = new int[MaxCells];
    private readonly int[]   _order      = new int[MaxCells];
    private readonly float[] _orderKey   = new float[MaxCells];
    private readonly Offset[] _admitted  = new Offset[AllOffsets.Length];
    private int _admittedCount;

    // Window in cell coords (world-anchored: cell i covers [i·cell, (i+1)·cell)).
    private float _cell;
    // Radial horizon: nodes whose centers lie within √_horizon2 of _seed.
    private Vector2 _seed;
    private float _horizon2;
    private int _x0, _y0, _w, _h;

    // Seed run (§3.5): nodes seed + j·o for j < _runLen may leave only along
    // admitted offset _runOffset (−1 = no run). Seed in window-cell coords.
    private int _runOffset = -1, _runLen, _seedCx, _seedCy;

    // ── Stamp mask cache ─────────────────────────────────────────────────────
    // The grid is world-aligned and the cell divides the tile exactly, so a
    // cell center's offset from a tile center depends only on
    // (cellIndex − tileIndex·perTile): one (2R+1)² boolean mask per
    // (template, perTile, margin) covers every solid tile. Rebuilt only when
    // the key changes (a hot-reload of the cell count / margin).
    private CObstacleTemplate _maskTemplate;
    private int _maskPerTile = -1;
    private float _maskMargin = float.NaN;
    private bool[] _mask = Array.Empty<bool>();
    private int _maskR;          // mask covers k ∈ [−R, R] on each axis
    private int _maskW;          // 2R + 1

    // ── Debug accessors (freeze-frame overlay; §3.8) ─────────────────────────
    public float DebugCell   => _cell;
    public int   DebugWidth  => _w;
    public int   DebugHeight => _h;
    public Vector2 DebugCellCenter(int cx, int cy) => CellCenter(_x0 + cx, _y0 + cy);
    public bool  DebugBlocked(int cx, int cy)   => _blocked[cy * _w + cx];
    // Last solve's stats; the string is built on demand (nothing allocates
    // per solve on the sim path).
    public int   LastReach { get; private set; }
    public bool  LastBonk  { get; private set; }
    public float LastCost  { get; private set; }
    public string LastDebug => $"cells={_w}x{_h} reach={LastReach} bonk={LastBonk} cost={LastCost:F1}";

    private Vector2 CellCenter(int gx, int gy) => new((gx + 0.5f) * _cell, (gy + 0.5f) * _cell);

    // Solve. u = requested direction (unit not required; zero → no solve).
    // hover on/off and the two climb prices (per px climbed; drops are free)
    // are the state-supplied parameters (§3.4): recoverCost for px climbed up
    // to the hover height, riseCost for px climbed beyond it (and for every px
    // when hover is off or no floor is in the window). Returns the number of
    // path samples written to outPath (body-center positions, seed → goal,
    // FloorY/Grounded filled per §3.6, Vel zero); 0 = no solve (zero u, seed
    // inside an obstacle with no not-behind free neighbour, degenerate window).
    public int Solve(ChunkMap chunks, Polygon body, Vector2 seed, Vector2 vel,
                     Vector2 u, bool hover, float hoverOffset, float riseCost, float recoverCost,
                     CoastSample[] outPath, out float cost, out bool bonk,
                     float lookahead = 0f)
    {
        cost = 0f; bonk = false;
        LastReach = 0; LastBonk = false; LastCost = 0f;
        var cfg = MovementConfig.Current;
        if (u.LengthSquared() < 1e-8f) return 0;
        u.Normalize();

        float cosTheta = Math.Clamp(cfg.LatticeConeCos, 0.05f, 0.99f);
        int   perTile  = Math.Clamp(cfg.LatticeCellsPerTile, 2, 8);
        _cell = (float)Chunk.TileSize / perTile;
        float L = lookahead > 0f ? lookahead : cfg.LatticeLookaheadPx;

        // Admitted offsets under the cone (§3.3). The cone is nearly 90° by
        // default (cosθ 0.05): every forward offset in the table is an edge and
        // steepness is priced by SteepWeight, not filtered. cosθ > 0 stays
        // structural — it is the DAG condition.
        _admittedCount = 0;
        foreach (var o in AllOffsets)
            if (Vector2.Dot(o.Unit, u) >= cosTheta)
                _admitted[_admittedCount++] = o;
        if (_admittedCount == 0) return 0;

        _seed = seed; _horizon2 = L * L;
        BuildWindow(seed, u, L);
        if (_w <= 0 || _h <= 0) return 0;

        // Obstacles inflated by Clearance (see the const): the path is
        // guidance and the tiles are the tracker's hard rows, so the DP need
        // only keep its nodes off the faces — not a band's worth clear of them.
        _margin = Clearance;
        StampObstacles(chunks, body, perTile, _margin);
        SweepFloorBelow();

        // Mirror-symmetric seed cell rounding: on an exact vertical cell boundary
        // (e.g. seed.X = ±132 px), Floor picks the cell in +x while Ceiling-1 picks
        // the mirrored cell in -x (F2-5).
        int seedX = u.X < 0f ? (int)MathF.Ceiling(seed.X / _cell) - 1 : (int)MathF.Floor(seed.X / _cell);
        int seedY = (int)MathF.Floor(seed.Y / _cell);
        if (seedX < _x0 || seedX >= _x0 + _w || seedY < _y0 || seedY >= _y0 + _h) return 0;
        int seedIdx = (seedY - _y0) * _w + (seedX - _x0);
        if (_blocked[seedIdx])
        {
            // The body sits inside the margin (flush with a floor in a squeeze,
            // pressed to a lip). Snap to the nearest free cell that is NOT
            // behind the body along u — a path may start beside the body but
            // never by pulling it back off an obstacle (that would be a planned
            // brake; the wall bonk stays honest via the caller's fallback).
            seedIdx = SnapSeed(seed, u, seedX, seedY);
            if (seedIdx < 0) { bonk = true; LastBonk = true; return 0; }
            seedX = _x0 + seedIdx % _w; seedY = _y0 + seedIdx / _w;
        }

        // Seed run (§3.5): the body's actual direction of travel is fixed for
        // the first SeedRunPx — the current velocity quantized to the nearest
        // admitted offset — so the path starts where the body is GOING, not
        // where the cost surface would like it to be. Only when the body is
        // moving (≥ SeedRunMinSpeed) and that direction is representable in
        // the cone (dot ≥ 0.85 with the best offset — a vertical fall under a
        // horizontal u is not forced into a 45° diagonal); a blocked run is
        // forced as far as it fits. Everything else falls back to the soft
        // seed bias below, so the seed is never stranded.
        _runOffset = -1; _runLen = 0;
        _seedCx = seedX - _x0; _seedCy = seedY - _y0;
        float runPx = cfg.LatticeSeedRunPx, runMin = cfg.LatticeSeedRunMinSpeed;
        if (runPx > 0f && vel.LengthSquared() >= runMin * runMin)
        {
            var vh = Vector2.Normalize(vel);
            int bestA = -1; float bestDot = 0.85f;
            for (int a = 0; a < _admittedCount; a++)
            {
                float d = Vector2.Dot(_admitted[a].Unit, vh);
                if (d > bestDot) { bestDot = d; bestA = a; }
            }
            if (bestA >= 0)
            {
                ref var o = ref _admitted[bestA];
                int want = Math.Max(1, (int)MathF.Ceiling(runPx / (o.Len * _cell)));
                int cx = _seedCx, cy = _seedCy, k = 0;
                while (k < want && EdgeFree(cx, cy, ref o)) { cx += o.Dx; cy += o.Dy; k++; }
                if (k > 0) { _runOffset = bestA; _runLen = k; }
            }
        }

        int reachCount = Flood(seedIdx);
        // Sort reachable nodes by p = dot(center, u). Equal-p nodes never share
        // an edge (every edge strictly increases p), so sort instability among
        // ties cannot change the DP result.
        for (int i = 0; i < reachCount; i++)
        {
            int idx = _order[i];
            _orderKey[i] = Vector2.Dot(CellCenter(_x0 + idx % _w, _y0 + idx / _w), u);
        }
        Array.Sort(_orderKey, _order, 0, reachCount);

        // ── The DP sweep (§3.4) ──────────────────────────────────────────────
        float wRise = riseCost, wRecover = recoverCost;         // the state's prices per px climbed
        var uPerp = new Vector2(-u.Y, u.X);
        // Exact prune from the argmax goal: a node's value is
        // w_prog·(p − p_seed) − dp ≤ w_prog·L − dp, so once dp exceeds
        // w_prog·L the node can never beat the seed (value 0) and nothing
        // reached through it can either — stop relaxing from it. Same
        // result on every solve; the sky above a hover path dies within a
        // few nodes of rise/hover cost instead of being swept to the box.
        float bound = cfg.LatticeProgressWeight * L;
        float wHover = cfg.LatticeHoverWeight, wSeed = cfg.LatticeSeedWeight;
        // Per-px-of-path tie-break on perpendicular distance from the intent
        // ray (seed + t·u), normalized by L so its total over a full horizon
        // stays O(LateralTieBreak·L) — negligible against every priced term
        // (progress w_prog·L, hover, rise). Measuring distance from the ray
        // rather than edge |Δperp| matters whenever an obstacle (e.g. a
        // ceiling under a forward jump) forces the goal off the u-ray:
        // Σ|Δperp| is path-independent for any monotone excursion, so DP
        // p-order tie-breaking placed all sideways (even downward) travel at
        // the start and deferred the rise to the far rim forever. Integrating
        // |perp| along the path hugs u until the obstacle is actually reached.
        float wRay = LateralTieBreak / L;
        Vector2 vHat = vel.LengthSquared() > 1f ? Vector2.Normalize(vel) : Vector2.Zero;
        for (int i = 0; i < reachCount; i++) _dp[_order[i]] = float.PositiveInfinity;
        _dp[seedIdx] = 0f; _parent[seedIdx] = -1;

        for (int i = 0; i < reachCount; i++)
        {
            int n = _order[i];
            float dn = _dp[n];
            if (float.IsPositiveInfinity(dn) || dn > bound) continue;
            int nx = n % _w, ny = n / _w;
            bool atSeed = n == seedIdx;
            int forced = ForcedOffset(nx, ny);
            float perpN = ((nx - _seedCx) * uPerp.X + (ny - _seedCy) * uPerp.Y) * _cell;
            float absPerpN = MathF.Abs(perpN);
            for (int a = 0; a < _admittedCount; a++)
            {
                if (forced >= 0 && a != forced) continue;        // seed run
                ref var o = ref _admitted[a];
                if (!EdgeFree(nx, ny, ref o)) continue;          // blocked / tunneling (§3.3)
                int m = (ny + o.Dy) * _w + (nx + o.Dx);
                // Climb cost = height climbed (px of rise), so a route's price
                // is the geometry's, not the offset table's — a (1,3) edge
                // and three (1,1) edges cost the same 9.6 px. Drops are free:
                // gravity delivers them, and charging them would let the
                // argmax goal refuse to walk off a ledge.
                // Two prices, split at the hover height: the part of the climb
                // that ends above hover pays wRise, the part at or below it
                // pays wRecover. A walk only ever needs the second (standing
                // back up after the floor rose under it — onto a 1-tile step,
                // over a block); anything that needs the first is a climb
                // state's job, so wRise is priced out of reach. Height is
                // measured over BOTH columns the edge touches and the larger
                // counts: a diagonal that leaves the low floor and lands above
                // a wall top is a climb of the wall, not a recovery on it.
                // One cell of slack above hover is still recovery: it lets
                // the path begin its rise a step before the block, and a cell
                // is the height resolution anyway. The split is continuous in
                // the body's height.
                float rise = MathF.Max(0f, -o.Dy) * _cell, over = rise;
                if (hover && !float.IsPositiveInfinity(_floorBelow[m]) && !float.IsPositiveInfinity(_floorBelow[n]))
                    over = Math.Clamp(MathF.Max(_floorBelow[n] + rise, _floorBelow[m]) - hoverOffset - _cell, 0f, rise);
                float perpM = perpN + (o.Dx * uPerp.X + o.Dy * uPerp.Y) * _cell;
                float c = dn
                    + wRise * over + wRecover * (rise - over)
                    + wRay * 0.5f * (absPerpN + MathF.Abs(perpM)) * (o.Len * _cell);
                if (hover && !float.IsPositiveInfinity(_floorBelow[m]))
                {
                    float dev = _floorBelow[m] - hoverOffset;
                    // Linear, like the rise cost: the "rise back to hover" vs
                    // "stay sagged" trade then compares w_rise against
                    // w_hover × distance, independent of how large the sag is
                    // (a quadratic hover against a linear rise crossed at ~7
                    // px — inside the hover band, measured 2026-08-24). Priced
                    // per px of PATH, like rise (per px climbed) and progress
                    // (per px along u). Charged per node it changed price with
                    // the cell size and the offset table — a (3,1) edge paid a
                    // third of three (1,0) edges for the same sag — so the
                    // corridor-entry and climb-back trades that
                    // MovementConfig.LatticeHoverWeight encodes moved whenever
                    // the resolution did.
                    c += wHover * MathF.Abs(dev) * o.Len * _cell;
                }
                if (atSeed && vHat != Vector2.Zero)
                    c += wSeed * (1f - Vector2.Dot(o.Unit, vHat));
                if (c > bound) continue;                          // never worth it: prune
                if (c < _dp[m]) { _dp[m] = c; _parent[m] = n; }
            }
        }

        // ── Goal: progress worth its cost (§3.4, revised 2026-08-24) ────────
        // argmax over every reachable node of  w_prog·(p − p_seed) − dp.  The
        // far-band rule ("cheapest node at p ≥ p_seed + L, else the furthest")
        // is this rule's w_prog → ∞ limit. A bonk is now a decision the costs
        // make — "the rest of the window is not worth its climb" — so the
        // state's intent direction decides what it will and won't climb (a
        // crouch's u tilts down, and a 1-high block stops being worth it),
        // and nothing needs a give-up. Length cost is gone: every edge
        // advances p, so progress reward and length cost were one term.
        //
        // Progress pays only up to pCap, two cells inside the rim. The rim is
        // curved and the grid is not: a line offset from the seed's axis (a
        // hover line above a sagged seed) loses its last node to the rim a
        // cell before the axis does, so an uncapped reward bent every such
        // path's final node back toward the seed's height for one more cell
        // of progress. Two cells is the band every line within ~√(2·L·cell)
        // of the axis still has inside the disk.
        float pSeed = Vector2.Dot(CellCenter(seedX, seedY), u);
        float pCap  = pSeed + L - 2f * _cell;
        float wProg = cfg.LatticeProgressWeight;
        int best = -1; float bestVal = float.NegativeInfinity, bestP = float.NegativeInfinity;
        int bestY = int.MaxValue;
        for (int i = 0; i < reachCount; i++)
        {
            int idx = _order[i];
            if (float.IsPositiveInfinity(_dp[idx])) continue;
            float pI = _orderKey[i];
            int gy = idx / _w;
            float val = wProg * (MathF.Min(pI, pCap) - pSeed) - _dp[idx];
            if (val > bestVal + 1e-5f
                || (MathF.Abs(val - bestVal) <= 1e-5f
                    && (pI > bestP + 1e-5f || (MathF.Abs(pI - bestP) <= 1e-5f && gy < bestY))))
            {
                best = idx; bestVal = val; bestP = pI; bestY = gy;
            }
        }
        if (best < 0) { bonk = true; LastBonk = true; return 0; }
        // Did not find the horizon worth reaching: the goal stopped short of the
        // capped progress AND inside the rim. The rim half is what keeps a
        // detour honest — a route over a wall reaches the rim well off the
        // axis, short of pCap. A cell's grace on each: the last cell before
        // the cap pays only the part of it left (a corridor's sag can
        // outprice that), and the rim's nearest node center can sit up to
        // half a diagonal inside the rim. A route whose edges are worth their
        // cost always gets within a cell of both.
        bonk = bestP < pCap - _cell
            && (CellCenter(_x0 + best % _w, _y0 + best / _w) - seed).Length() < L - _cell;
        cost = _dp[best];
        LastReach = reachCount; LastBonk = bonk; LastCost = cost;

        // Recover seed → goal (parents run goal → seed; reverse in place).
        int count = 0, cur = best;
        while (cur >= 0 && count < outPath.Length)
        {
            float below = _floorBelow[cur];
            var pos = CellCenter(_x0 + cur % _w, _y0 + cur / _w);
            outPath[count++] = new CoastSample
            {
                Pos      = pos,
                Grounded = below <= BallisticPredictor.SupportReach,
                FloorY   = float.IsPositiveInfinity(below) ? float.PositiveInfinity : pos.Y + below,
            };
            cur = _parent[cur];
        }
        for (int i = 0, j = count - 1; i < j; i++, j--)
            (outPath[i], outPath[j]) = (outPath[j], outPath[i]);
        return count;
    }

    // Nearest free cell within a 2-cell Chebyshev radius of the blocked seed
    // cell whose center is not behind the seed along u. Ties break symmetrically
    // by forward progress along u, then higher cell (smaller gy). −1 = none.
    private int SnapSeed(Vector2 seed, Vector2 u, int seedX, int seedY)
    {
        int best = -1; float bestD = float.PositiveInfinity, bestFwd = float.NegativeInfinity;
        int bestGy = int.MaxValue;
        float behind = -0.25f * _cell;
        for (int dy = -2; dy <= 2; dy++)
        for (int dx = -2; dx <= 2; dx++)
        {
            int gx = seedX + dx, gy = seedY + dy;
            if (gx < _x0 || gx >= _x0 + _w || gy < _y0 || gy >= _y0 + _h) continue;
            int idx = (gy - _y0) * _w + (gx - _x0);
            if (_blocked[idx]) continue;
            var rel = CellCenter(gx, gy) - seed;
            float fwd = Vector2.Dot(rel, u);
            if (fwd < behind) continue;
            float d = rel.LengthSquared();
            if (d < bestD - 1e-4f
                || (MathF.Abs(d - bestD) <= 1e-4f
                    && (fwd > bestFwd + 1e-4f || (MathF.Abs(fwd - bestFwd) <= 1e-4f && gy < bestGy))))
            {
                bestD = d; bestFwd = fwd; bestGy = gy; best = idx;
            }
        }
        return best;
    }

    // Window = the horizon disk's bounding box (nodes outside the disk are
    // rejected by EdgeFree). Mirror-symmetric bounds [Floor(min)-2, Ceil(max)+1].
    private void BuildWindow(Vector2 seed, Vector2 u, float L)
    {
        Vector2 min = seed - new Vector2(L), max = seed + new Vector2(L);
        _x0 = (int)MathF.Floor(min.X / _cell) - 2;
        _y0 = (int)MathF.Floor(min.Y / _cell) - 2;
        _w  = (int)MathF.Ceiling(max.X / _cell) + 2 - _x0;
        _h  = (int)MathF.Ceiling(max.Y / _cell) + 2 - _y0;

        int seedX = u.X < 0f ? (int)MathF.Ceiling(seed.X / _cell) - 1 : (int)MathF.Floor(seed.X / _cell);
        int seedY = (int)MathF.Floor(seed.Y / _cell);
        while (_w * _h > MaxCells)
        {
            if (_w >= _h)
            {
                int leftDist  = seedX - _x0;
                int rightDist = _x0 + _w - 1 - seedX;
                if (leftDist > rightDist || (leftDist == rightDist && u.X >= 0f)) _x0++;
                _w--;
            }
            else
            {
                if (seedY - _y0 >= _y0 + _h - 1 - seedY) _y0++;
                _h--;
            }
        }
    }

    // §3.2 item 1: stamp the C-obstacle template at every solid tile whose
    // footprint overlaps the window, inflated by the corrector margin. Tiles
    // buried on all four sides are skipped: their C-obstacle is covered by the
    // neighbours' (the nearest point of a buried tile to any body center lies
    // on a face it shares with a solid neighbour).
    private void StampObstacles(ChunkMap chunks, Polygon body, int perTile, float margin)
    {
        Array.Clear(_blocked, 0, _w * _h);
        var t = CObstacleTemplate.For(body);
        EnsureMask(t, perTile, margin);
        int ts = Chunk.TileSize;
        float half = ts * 0.5f, reach = t.Reach + margin;

        float wx0 = _x0 * _cell, wy0 = _y0 * _cell;
        float wx1 = (_x0 + _w) * _cell, wy1 = (_y0 + _h) * _cell;
        int tMinX = (int)MathF.Floor((wx0 - reach) / ts), tMaxX = (int)MathF.Ceiling((wx1 + reach) / ts) - 1;
        int tMinY = (int)MathF.Floor((wy0 - reach) / ts), tMaxY = (int)MathF.Ceiling((wy1 + reach) / ts) - 1;

        // Mask cell (mx, my) ↔ grid cell gx = gtx·perTile + kBase + mx (see
        // EnsureMask for the offset algebra).
        int kBase = (perTile - 1) / 2 - _maskR;
        for (int gtx = tMinX; gtx <= tMaxX; gtx++)
        for (int gty = tMinY; gty <= tMaxY; gty++)
        {
            float cx = gtx * ts + half, cy = gty * ts + half;
            if (!TileQuery.IsSolidAt(chunks, cx, cy)) continue;
            if (TileQuery.IsSolidAt(chunks, cx - ts, cy) && TileQuery.IsSolidAt(chunks, cx + ts, cy)
                && TileQuery.IsSolidAt(chunks, cx, cy - ts) && TileQuery.IsSolidAt(chunks, cx, cy + ts))
                continue;                                                   // buried

            int gx0 = gtx * perTile + kBase, gy0 = gty * perTile + kBase;
            int mx0 = Math.Max(0, _x0 - gx0), mx1 = Math.Min(_maskW - 1, _x0 + _w - 1 - gx0);
            int my0 = Math.Max(0, _y0 - gy0), my1 = Math.Min(_maskW - 1, _y0 + _h - 1 - gy0);
            for (int my = my0; my <= my1; my++)
            {
                int row = (gy0 + my - _y0) * _w + (gx0 - _x0);
                int mrow = my * _maskW;
                for (int mx = mx0; mx <= mx1; mx++)
                    if (_mask[mrow + mx]) _blocked[row + mx] = true;
            }
        }
    }

    // Build the per-tile stamp mask for (template, perTile, margin). Mask cell
    // (mx, my) is the grid cell gx = gtx·perTile + kBase + mx; its center's
    // offset from the tile center is (gx + 0.5)·cell − (gtx + 0.5)·ts
    // = (kBase + mx + 0.5 − perTile/2)·cell, independent of gtx. kBase puts
    // mask index R on the tile's central cell (odd perTile) or the cell just
    // left/above center (even), so the mask spans ≥ reach both ways.
    private void EnsureMask(CObstacleTemplate t, int perTile, float margin)
    {
        if (ReferenceEquals(t, _maskTemplate) && perTile == _maskPerTile && margin == _maskMargin)
            return;
        _maskTemplate = t; _maskPerTile = perTile; _maskMargin = margin;
        float reach = t.Reach + margin;
        _maskR = (int)MathF.Ceiling(reach / _cell) + 1;
        _maskW = 2 * _maskR + 1;
        if (_mask.Length < _maskW * _maskW) _mask = new bool[_maskW * _maskW];
        int kBase = (perTile - 1) / 2 - _maskR;
        for (int my = 0; my < _maskW; my++)
        for (int mx = 0; mx < _maskW; mx++)
        {
            var rel = new Vector2((kBase + mx + 0.5f - perTile * 0.5f) * _cell,
                                  (kBase + my + 0.5f - perTile * 0.5f) * _cell);
            bool inside = true;
            foreach (var f in t.Facets)
                if (Vector2.Dot(rel, f.Normal) >= f.Offset + margin) { inside = false; break; }
            _mask[my * _maskW + mx] = inside;
        }
    }

    // §3.2 item 2: per x-column bottom-up sweep — distance from each free
    // cell's center down to the C-space floor below it. The bitmap is stamped
    // with a margin, so the first blocked cell's top edge sits one margin
    // above the true C-envelope; the margin is added back so the DP's hover
    // point is the tracker's (measured against the exact envelope). Without
    // it the two floors differed by 1.6 px and every walk from rest began
    // with a one-cell hop: the body rests at the tracker's band bottom and
    // the DP's path stepped up to its own, higher, hover cell.
    private float _margin;
    private void SweepFloorBelow()
    {
        for (int gx = 0; gx < _w; gx++)
        {
            float blockTop = float.PositiveInfinity;
            for (int gy = _h - 1; gy >= 0; gy--)
            {
                int idx = gy * _w + gx;
                float cyC = (_y0 + gy + 0.5f) * _cell;
                if (_blocked[idx]) { blockTop = cyC - 0.5f * _cell + _margin; _floorBelow[idx] = 0f; }
                else _floorBelow[idx] = blockTop - cyC;
            }
        }
    }

    // §3.2 item 3: forward reachability flood over the same edge set as the DP.
    // Fills _order[0..count) with reachable node indices (BFS order; re-sorted
    // by p before the sweep).
    private int Flood(int seedIdx)
    {
        Array.Clear(_reachable, 0, _w * _h);
        int head = 0, tail = 0, count = 0;
        _reachable[seedIdx] = true;
        _queue[tail++] = seedIdx;
        while (head < tail)
        {
            int n = _queue[head++];
            _order[count++] = n;
            int nx = n % _w, ny = n / _w;
            int forced = ForcedOffset(nx, ny);
            for (int a = 0; a < _admittedCount; a++)
            {
                if (forced >= 0 && a != forced) continue;        // seed run
                ref var o = ref _admitted[a];
                if (!EdgeFree(nx, ny, ref o)) continue;
                int m = (ny + o.Dy) * _w + (nx + o.Dx);
                if (_reachable[m]) continue;
                _reachable[m] = true;
                _queue[tail++] = m;
            }
        }
        return count;
    }

    // Edge (nx,ny) → (nx,ny)+o is in the window, lands on a free cell inside
    // the horizon disk and crosses only free cells (the supercover tunneling
    // check, §3.3).
    private bool EdgeFree(int nx, int ny, ref Offset o)
    {
        int mx = nx + o.Dx, my = ny + o.Dy;
        if ((uint)mx >= (uint)_w || (uint)my >= (uint)_h) return false;
        if ((CellCenter(_x0 + mx, _y0 + my) - _seed).LengthSquared() > _horizon2) return false;
        if (_blocked[my * _w + mx]) return false;
        var cross = o.Cross;
        for (int c = 0; c < o.CrossCount; c++)
            if (_blocked[(ny + cross[2 * c + 1]) * _w + (nx + cross[2 * c])]) return false;
        return true;
    }

    // The seed run's constraint at a node: the run offset if (nx,ny) is the
    // j-th node of the run (seed + j·o, j < _runLen), else −1 (free choice).
    private int ForcedOffset(int nx, int ny)
    {
        if (_runOffset < 0) return -1;
        ref var o = ref _admitted[_runOffset];
        int dx = nx - _seedCx, dy = ny - _seedCy, j;
        if (o.Dx != 0)
        {
            if (dx % o.Dx != 0) return -1;
            j = dx / o.Dx;
            if (dy != j * o.Dy) return -1;
        }
        else
        {
            if (dx != 0 || dy % o.Dy != 0) return -1;
            j = dy / o.Dy;
        }
        return j >= 0 && j < _runLen ? _runOffset : -1;
    }
}
