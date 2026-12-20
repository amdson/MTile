using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

public enum TacticalEdgeKind : byte
{
    Walk,
    Jump,
    Climb,
    DoubleJump,
    AirDash,
    Breach,
    StepBlock,
}

public readonly struct TacticalEdge
{
    public readonly int              FromIdx;
    public readonly int              ToIdx;
    public readonly sbyte            Dir;              // -1, 0, +1
    public readonly TacticalEdgeKind Kind;
    public readonly float            CostFrames;
    public readonly JumpTable.Entry  JumpEntry;        // valid when Kind == Jump
    public readonly int              SweptCellsStart;  // slice start in TacticalNavData.SweptCells
    public readonly ushort           SweptCellsCount;  // slice length
    public readonly Point            TargetCell;       // cell to dig (Breach) or place (StepBlock)

    public TacticalEdge(
        int fromIdx,
        int toIdx,
        int dir,
        TacticalEdgeKind kind,
        float costFrames,
        JumpTable.Entry jumpEntry = default,
        int sweptStart = 0,
        int sweptCount = 0,
        Point targetCell = default)
    {
        FromIdx         = fromIdx;
        ToIdx           = toIdx;
        Dir             = (sbyte)dir;
        Kind            = kind;
        CostFrames      = costFrames;
        JumpEntry       = jumpEntry;
        SweptCellsStart = sweptStart;
        SweptCellsCount = (ushort)Math.Clamp(sweptCount, 0, ushort.MaxValue);
        TargetCell      = targetCell;
    }
}

public sealed class TacticalNavData
{
    public int X0, Y0, W, H;
    public int LastUpdateFrame = -1;

    public readonly List<NavGrid.Node> Nodes = new(160);
    public int[]                       NodeIdx = new int[LocalGridData.DefaultW * LocalGridData.DefaultH];
    public List<TacticalEdge>[]        Adj     = new List<TacticalEdge>[160];
    public readonly List<Point>        SweptCells = new(4096);

    // Reusable flat-index A* buffers (zero allocation after warmup).
    private float[]        _gScore    = new float[160];
    private int[]          _cameFrom  = new int[160];
    private TacticalEdge[] _cameEdge  = new TacticalEdge[160];
    private int[]          _stamp     = new int[160];
    private int[]          _closed    = new int[160];
    private int            _searchGen = 1;
    private readonly List<FlatHeapItem> _heap = new(160);

    private readonly struct FlatHeapItem
    {
        public readonly int   Idx;
        public readonly float F;
        public readonly int   Seq;
        public FlatHeapItem(int idx, float f, int seq) { Idx = idx; F = f; Seq = seq; }
    }

    public int NodeCount => Nodes.Count;

    public TacticalNavData()
    {
        Array.Fill(NodeIdx, -1);
        for (int i = 0; i < Adj.Length; i++) Adj[i] = new List<TacticalEdge>(16);
    }

    internal void Prepare(int x0, int y0, int w, int h)
    {
        X0 = x0; Y0 = y0; W = w; H = h;
        int cells = w * h;
        if (NodeIdx.Length < cells) NodeIdx = new int[cells];
        Array.Fill(NodeIdx, -1, 0, cells);
        Nodes.Clear();
        SweptCells.Clear();
    }

    internal void EnsureNodeCapacity(int count)
    {
        if (count <= Adj.Length) return;
        int next = Math.Max(count, Adj.Length * 2);
        int oldLen = Adj.Length;
        Array.Resize(ref Adj, next);
        for (int i = oldLen; i < next; i++) Adj[i] = new List<TacticalEdge>(16);
        Array.Resize(ref _gScore, next);
        Array.Resize(ref _cameFrom, next);
        Array.Resize(ref _cameEdge, next);
        Array.Resize(ref _stamp, next);
        Array.Resize(ref _closed, next);
    }

    public bool InBounds(int gx, int gy)
        => gx >= X0 && gx < X0 + W && gy >= Y0 && gy < Y0 + H;

    public int GetNodeIdx(int gx, int gy)
    {
        if (gx < X0 || gx >= X0 + W || gy < Y0 || gy >= Y0 + H) return -1;
        return NodeIdx[(gy - Y0) * W + (gx - X0)];
    }

    public static Vector2 NodeWorldPos(NavGrid.Node n)
    {
        float ts = Chunk.TileSize;
        // Stand node (X, Y) is the leg cell; body center hovers ~1.5 tiles above the floor row (Y+1).
        return new Vector2((n.X + 0.5f) * ts, (n.Y - 0.5f) * ts);
    }

    public Point GetSweptCell(in TacticalEdge e, int offset) => SweptCells[e.SweptCellsStart + offset];

    public int FindNearestNode(Vector2 worldPos)
    {
        int n = Nodes.Count;
        if (n == 0) return -1;

        float ts = Chunk.TileSize;
        int gx = (int)MathF.Floor(worldPos.X / ts);
        int gy = (int)MathF.Floor(worldPos.Y / ts);

        // Fast exact/foot-column check (body center is ~1.5 tiles above legs).
        for (int dy = 0; dy <= 4; dy++)
        {
            int idx = GetNodeIdx(gx, gy + dy);
            if (idx >= 0) return idx;
        }
        for (int dx = -1; dx <= 1; dx += 2)
        for (int dy = 0; dy <= 4; dy++)
        {
            int idx = GetNodeIdx(gx + dx, gy + dy);
            if (idx >= 0) return idx;
        }

        // Fallback: closest stand node in the window (slightly prefer nodes below body).
        int bestIdx = -1;
        float bestScore = float.PositiveInfinity;
        for (int i = 0; i < n; i++)
        {
            var wp = NodeWorldPos(Nodes[i]);
            float dx = wp.X - worldPos.X;
            float dy = wp.Y - worldPos.Y;
            float score = dx * dx + dy * dy * (dy < 0f ? 1.5f : 1f);
            if (score < bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    // Blazing-fast flat-index A* (zero hashing, zero allocation after warmup).
    public bool FindPath(int startIdx, int goalIdx, List<TacticalEdge> outPath, int maxExpansions = 256)
    {
        outPath.Clear();
        int n = Nodes.Count;
        if (startIdx < 0 || startIdx >= n || goalIdx < 0 || goalIdx >= n) return false;
        if (startIdx == goalIdx) return true;

        EnsureNodeCapacity(n);
        int gen = ++_searchGen;
        if (gen == int.MaxValue)
        {
            Array.Clear(_stamp, 0, _stamp.Length);
            Array.Clear(_closed, 0, _closed.Length);
            _searchGen = gen = 1;
        }

        var goalNode = Nodes[goalIdx];
        _heap.Clear();
        int seq = 0;

        _stamp[startIdx]    = gen;
        _gScore[startIdx]   = 0f;
        _cameFrom[startIdx] = -1;
        HeapPush(startIdx, Heuristic(Nodes[startIdx], goalNode), seq++);

        int expansions = 0;
        while (_heap.Count > 0 && expansions < maxExpansions)
        {
            int cur = HeapPop().Idx;
            if (_closed[cur] == gen) continue;
            _closed[cur] = gen;
            expansions++;

            if (cur == goalIdx)
            {
                int k = goalIdx;
                while (k != startIdx && k >= 0)
                {
                    outPath.Add(_cameEdge[k]);
                    k = _cameFrom[k];
                }
                outPath.Reverse();
                return true;
            }

            float curG = _gScore[cur];
            var edges = Adj[cur];
            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                int next = e.ToIdx;
                if (_closed[next] == gen) continue;

                float ng = curG + e.CostFrames;
                if (_stamp[next] == gen && _gScore[next] <= ng) continue;

                _stamp[next]    = gen;
                _gScore[next]   = ng;
                _cameFrom[next] = cur;
                _cameEdge[next] = e;
                HeapPush(next, ng + Heuristic(Nodes[next], goalNode), seq++);
            }
        }

        return false;
    }

    private static float Heuristic(NavGrid.Node a, NavGrid.Node b)
    {
        int dx = Math.Abs(a.X - b.X);
        int dy = Math.Abs(a.Y - b.Y);
        // Admissible lower bound (~7 frames per tile via air dash / fast movement).
        return (dx + dy * 0.8f) * 6.5f;
    }

    private void HeapPush(int idx, float f, int seq)
    {
        int i = _heap.Count;
        _heap.Add(new FlatHeapItem(idx, f, seq));
        while (i > 0)
        {
            int p = (i - 1) >> 1;
            if (!HeapLess(_heap[i], _heap[p])) break;
            (_heap[i], _heap[p]) = (_heap[p], _heap[i]);
            i = p;
        }
    }

    private FlatHeapItem HeapPop()
    {
        var root = _heap[0];
        int last = _heap.Count - 1;
        if (last > 0)
        {
            _heap[0] = _heap[last];
            _heap.RemoveAt(last);
            int i = 0;
            while (true)
            {
                int l = (i << 1) + 1;
                if (l >= last) break;
                int r = l + 1;
                int best = (r < last && HeapLess(_heap[r], _heap[l])) ? r : l;
                if (!HeapLess(_heap[best], _heap[i])) break;
                (_heap[i], _heap[best]) = (_heap[best], _heap[i]);
                i = best;
            }
        }
        else
        {
            _heap.RemoveAt(0);
        }
        return root;
    }

    private static bool HeapLess(in FlatHeapItem a, in FlatHeapItem b)
        => a.F < b.F || (a.F == b.F && a.Seq < b.Seq);
}

public sealed class TacticalNavSensor : ISensor
{
    public string Name => "TacticalNav";
    public int CadenceFrames => 4;

    // Reusable per-column node index slice bounds for O(local) neighbor scans.
    private int[] _colStart = new int[LocalGridData.DefaultW];
    private int[] _colEnd   = new int[LocalGridData.DefaultW];

    public void Update(BotContext ctx)
    {
        var v = ctx.View;
        var grid = ctx.Get<LocalGridData>();
        var nav  = ctx.Board.GetOrCreate(() => new TacticalNavData());
        nav.LastUpdateFrame = v.Frame;

        int x0, y0, w, h;
        if (grid != null)
        {
            x0 = grid.X0; y0 = grid.Y0; w = grid.W; h = grid.H;
        }
        else
        {
            var me = BotView.Cell(v.Me);
            w = LocalGridData.DefaultW;
            h = LocalGridData.DefaultH;
            x0 = me.X - (w >> 1);
            y0 = me.Y - (h >> 1);
        }

        if (_colStart.Length < w)
        {
            _colStart = new int[w];
            _colEnd   = new int[w];
        }

        nav.Prepare(x0, y0, w, h);

        // 1. Scan standable nodes column-by-column so [colStart[c]..colEnd[c]) is contiguous.
        for (int col = 0; col < w; col++)
        {
            int gx = x0 + col;
            _colStart[col] = nav.Nodes.Count;
            for (int row = 0; row < h; row++)
            {
                int gy = y0 + row;
                if (!IsStand(grid, v, gx, gy)) continue;
                int idx = nav.Nodes.Count;
                nav.Nodes.Add(new NavGrid.Node(gx, gy));
                nav.NodeIdx[row * w + col] = idx;
            }
            _colEnd[col] = nav.Nodes.Count;
        }

        int nodeCount = nav.Nodes.Count;
        nav.EnsureNodeCapacity(nodeCount);
        for (int i = 0; i < nodeCount; i++) nav.Adj[i].Clear();

        var meters = v.Self.Abilities.Meters;
        float availMeter = meters.BuildMove + meters.EruptMove;
        bool canStepBlock = availMeter >= MaterialStrengths.BuildCostFor(TileType.Foam) * 2f;

        // 2. Build edges per node.
        for (int i = 0; i < nodeCount; i++)
        {
            var a = nav.Nodes[i];
            var adj = nav.Adj[i];

            // 2a. Walk edges (flat, step up 1, step down 1).
            for (int dir = -1; dir <= 1; dir += 2)
            {
                int nx = a.X + dir;
                int flatIdx = nav.GetNodeIdx(nx, a.Y);
                if (flatIdx >= 0)
                {
                    int sStart = nav.SweptCells.Count;
                    nav.SweptCells.Add(new Point(nx, a.Y));
                    nav.SweptCells.Add(new Point(nx, a.Y - 1));
                    nav.SweptCells.Add(new Point(nx, a.Y - 2));
                    float haz = HazardPenalty(grid, nx, a.Y);
                    adj.Add(new TacticalEdge(i, flatIdx, dir, TacticalEdgeKind.Walk, 11f + haz,
                        sweptStart: sStart, sweptCount: 3));
                }

                int upIdx = nav.GetNodeIdx(nx, a.Y - 1);
                if (upIdx >= 0 && !IsSolid(grid, v, a.X, a.Y - NavGrid.HeadroomCells))
                {
                    int sStart = nav.SweptCells.Count;
                    nav.SweptCells.Add(new Point(nx, a.Y - 1));
                    nav.SweptCells.Add(new Point(nx, a.Y - 2));
                    nav.SweptCells.Add(new Point(nx, a.Y - 3));
                    float haz = HazardPenalty(grid, nx, a.Y - 1);
                    adj.Add(new TacticalEdge(i, upIdx, dir, TacticalEdgeKind.Walk, 15f + haz,
                        sweptStart: sStart, sweptCount: 3));
                }

                int dnIdx = nav.GetNodeIdx(nx, a.Y + 1);
                if (dnIdx >= 0 && !IsSolid(grid, v, nx, a.Y - 2))
                {
                    int sStart = nav.SweptCells.Count;
                    nav.SweptCells.Add(new Point(nx, a.Y));
                    nav.SweptCells.Add(new Point(nx, a.Y - 1));
                    nav.SweptCells.Add(new Point(nx, a.Y + 1));
                    float haz = HazardPenalty(grid, nx, a.Y + 1);
                    adj.Add(new TacticalEdge(i, dnIdx, dir, TacticalEdgeKind.Walk, 12f + haz,
                        sweptStart: sStart, sweptCount: 3));
                }
            }

            // 2b. Climb edges up adjacent solid faces.
            for (int dir = -1; dir <= 1; dir += 2)
            {
                if (TryClimb(grid, v, nav, a, dir, out int topIdx, out var topNode))
                {
                    int climbH = a.Y - topNode.Y;
                    int sStart = nav.SweptCells.Count;
                    for (int r = topNode.Y; r < a.Y; r++)
                        nav.SweptCells.Add(new Point(a.X, r));
                    int sCount = nav.SweptCells.Count - sStart;
                    float cost = NavGrid.ClimbCost(climbH) + HazardPenalty(grid, topNode.X, topNode.Y);
                    adj.Add(new TacticalEdge(i, topIdx, dir, TacticalEdgeKind.Climb, cost,
                        sweptStart: sStart, sweptCount: sCount));
                }
            }

            // 2c. Breach edges (dig 1-2 soft/rotted tiles blocking horizontal passage).
            for (int dir = -1; dir <= 1; dir += 2)
                TryAddBreach(grid, v, nav, i, a, dir, adj);

            // 2d. Jump, DoubleJump, AirDash, StepBlock over nearby columns [aCol - 10 .. aCol + 10].
            int aCol = a.X - x0;
            int minCol = Math.Max(0, aCol - NavGrid.MaxDx);
            int maxCol = Math.Min(w - 1, aCol + NavGrid.MaxDx);

            for (int col = minCol; col <= maxCol; col++)
            {
                int jStart = _colStart[col];
                int jEnd   = _colEnd[col];
                for (int j = jStart; j < jEnd; j++)
                {
                    if (j == i) continue;
                    var b = nav.Nodes[j];
                    int rawDx = b.X - a.X;
                    int absDx = Math.Abs(rawDx);
                    int dir   = rawDx > 0 ? 1 : rawDx < 0 ? -1 : 0;
                    int dy    = a.Y - b.Y; // positive = b is higher

                    if (absDx == 1 && Math.Abs(dy) <= 1) continue; // handled by Walk

                    bool addedJump = false;
                    float jumpCost = float.PositiveInfinity;

                    // Jump (measured JumpTable + sweep/landing/runup checks).
                    if (absDx >= 1 && absDx <= NavGrid.MaxDx && dy <= NavGrid.MaxRise && dy >= -NavGrid.MaxDrop)
                    {
                        if (JumpTable.TryGet(absDx, dy, out var entry)
                            && SweepClear(grid, v, a, dir, entry)
                            && LandingClear(nav, a, b, dir, entry)
                            && (entry.Takeoff != JumpTable.Takeoff.Walk || WalkOffClear(grid, v, a, dir, entry))
                            && (entry.Takeoff < JumpTable.Takeoff.Edge || RunUpClear(nav, a, dir)))
                        {
                            int sStart = nav.SweptCells.Count;
                            RecordJumpSweep(nav, a, dir, entry);
                            int sCount = nav.SweptCells.Count - sStart;
                            jumpCost = NavGrid.Cost(entry) + HazardPenalty(grid, b.X, b.Y);
                            adj.Add(new TacticalEdge(i, j, dir, TacticalEdgeKind.Jump, jumpCost,
                                jumpEntry: entry, sweptStart: sStart, sweptCount: sCount));
                            addedJump = true;
                        }
                    }

                    // AirDash (fast horizontal gap clear / cross-over, dx 3..8, |dy| <= 3).
                    if (absDx >= 3 && absDx <= 8 && dy >= -3 && dy <= 3)
                    {
                        float dashCost = 24f + absDx * 2.5f + HazardPenalty(grid, b.X, b.Y);
                        if ((!addedJump || dashCost + 6f < jumpCost) && ArcCorridorClear(grid, v, a, b, liftCells: 1))
                        {
                            int sStart = nav.SweptCells.Count;
                            RecordArcSweep(nav, a, b, liftCells: 1);
                            int sCount = nav.SweptCells.Count - sStart;
                            adj.Add(new TacticalEdge(i, j, dir, TacticalEdgeKind.AirDash, dashCost,
                                sweptStart: sStart, sweptCount: sCount));
                        }
                    }

                    // DoubleJump (wide gap up to 8 or high rise up to 8 when clear overhead).
                    if (!addedJump && absDx <= 8 && dy >= -6 && dy <= 8 && (absDx >= 2 || dy >= 4))
                    {
                        int lift = dy >= 4 ? 2 : 3;
                        if (ArcCorridorClear(grid, v, a, b, liftCells: lift))
                        {
                            int sStart = nav.SweptCells.Count;
                            RecordArcSweep(nav, a, b, liftCells: lift);
                            int sCount = nav.SweptCells.Count - sStart;
                            float djCost = 38f + absDx * 4.5f + Math.Max(0, dy) * 6f + HazardPenalty(grid, b.X, b.Y);
                            adj.Add(new TacticalEdge(i, j, dir, TacticalEdgeKind.DoubleJump, djCost,
                                sweptStart: sStart, sweptCount: sCount));
                        }
                    }

                    // StepBlock (place 1-2 Foam/Dirt step blocks to climb 3..5 tiles up when no direct jump).
                    if (canStepBlock && !addedJump && absDx >= 1 && absDx <= 3 && dy >= 3 && dy <= 5)
                    {
                        int stepX = a.X + dir;
                        if (!IsSolid(grid, v, stepX, a.Y)
                            && !IsSolid(grid, v, stepX, a.Y - 1)
                            && !IsSolid(grid, v, stepX, a.Y - 2)
                            && IsSolid(grid, v, stepX, a.Y + 1)
                            && !IsSolid(grid, v, a.X, b.Y - 1)
                            && !IsSolid(grid, v, a.X, b.Y - 2))
                        {
                            int sStart = nav.SweptCells.Count;
                            nav.SweptCells.Add(new Point(stepX, a.Y));
                            nav.SweptCells.Add(new Point(stepX, a.Y - 1));
                            nav.SweptCells.Add(new Point(b.X, b.Y));
                            float sbCost = 46f + dy * 5f + HazardPenalty(grid, b.X, b.Y);
                            adj.Add(new TacticalEdge(i, j, dir, TacticalEdgeKind.StepBlock, sbCost,
                                sweptStart: sStart, sweptCount: 3, targetCell: new Point(stepX, a.Y)));
                        }
                    }
                }
            }
        }
    }

    private static bool IsSolid(LocalGridData g, BotView v, int gx, int gy)
    {
        if (g != null && g.InBounds(gx, gy)) return g.Solid[(gy - g.Y0) * g.W + (gx - g.X0)];
        return v.Solid(gx, gy);
    }

    private static bool IsHostile(LocalGridData g, BotView v, int gx, int gy)
    {
        if (g != null && g.InBounds(gx, gy)) return g.HostileSpike[(gy - g.Y0) * g.W + (gx - g.X0)];
        return SpikeGuard.Hostile(v, gx, gy);
    }

    private static bool IsStand(LocalGridData g, BotView v, int gx, int gy)
    {
        if (g != null && g.InBounds(gx, gy) && g.InBounds(gx, gy + 1) && gy - (NavGrid.HeadroomCells - 1) >= g.Y0)
            return g.IsStandCell(gx, gy);

        if (!IsSolid(g, v, gx, gy + 1) || IsHostile(g, v, gx, gy + 1)) return false;
        for (int k = 0; k < NavGrid.HeadroomCells; k++)
            if (IsSolid(g, v, gx, gy - k)) return false;
        return true;
    }

    private static float HazardPenalty(LocalGridData g, int gx, int gy)
        => g != null ? g.GetHazardDanger(gx, gy) * 65f : 0f;

    private static bool IsBreachable(LocalGridData g, BotView v, int gx, int gy)
    {
        if (!IsSolid(g, v, gx, gy)) return true; // already open
        if (g != null && g.InBounds(gx, gy))
        {
            int idx = g.Index(gx, gy);
            if (g.Rotted[idx]) return true;
            var mat = g.Material[idx];
            return mat is TileType.Dirt or TileType.Foam or TileType.Sand
                or TileType.Mud or TileType.Gravel or TileType.Leaves;
        }
        var ch = v.Sim.Chunks;
        if (ch.Rot.Has(gx, gy) || (ch.GetCellFlags(gx, gy) & CellFlags.Rot) != 0) return true;
        var m = ch.GetCellType(gx, gy);
        return m is TileType.Dirt or TileType.Foam or TileType.Sand
            or TileType.Mud or TileType.Gravel or TileType.Leaves;
    }

    private static void TryAddBreach(
        LocalGridData g, BotView v, TacticalNavData nav,
        int fromIdx, NavGrid.Node a, int dir, List<TacticalEdge> adj)
    {
        // Only propose breach when the immediate adjacent column is actually blocked.
        int bx1 = a.X + dir;
        bool blocked1 = IsSolid(g, v, bx1, a.Y) || IsSolid(g, v, bx1, a.Y - 1) || IsSolid(g, v, bx1, a.Y - 2);
        if (!blocked1) return;

        for (int thickness = 1; thickness <= 2; thickness++)
        {
            int destX = a.X + dir * (thickness + 1);
            int destIdx = nav.GetNodeIdx(destX, a.Y);
            if (destIdx < 0) destIdx = nav.GetNodeIdx(destX, a.Y + 1);
            if (destIdx < 0) destIdx = nav.GetNodeIdx(destX, a.Y - 1);
            if (destIdx < 0) continue;

            int digCount = 0;
            bool ok = true;
            Point firstDig = default;
            for (int c = 1; c <= thickness && ok; c++)
            {
                int cx = a.X + dir * c;
                for (int r = 0; r < 3; r++)
                {
                    int cy = a.Y - r;
                    if (!IsSolid(g, v, cx, cy)) continue;
                    if (!IsBreachable(g, v, cx, cy)) { ok = false; break; }
                    if (digCount == 0) firstDig = new Point(cx, cy);
                    digCount++;
                }
            }
            if (!ok || digCount == 0 || digCount > 4) continue;

            int sStart = nav.SweptCells.Count;
            nav.SweptCells.Add(firstDig);
            nav.SweptCells.Add(new Point(destX, nav.Nodes[destIdx].Y));
            float cost = 22f + 16f * digCount + HazardPenalty(g, destX, nav.Nodes[destIdx].Y);
            adj.Add(new TacticalEdge(fromIdx, destIdx, dir, TacticalEdgeKind.Breach, cost,
                sweptStart: sStart, sweptCount: 2, targetCell: firstDig));
            return;
        }
    }

    private static bool TryClimb(
        LocalGridData g, BotView v, TacticalNavData nav,
        NavGrid.Node a, int dir, out int topIdx, out NavGrid.Node top)
    {
        topIdx = -1;
        top = default;
        int fx = a.X + dir;
        if (!IsSolid(g, v, fx, a.Y)) return false;

        int minY = Math.Max(nav.Y0 + 1, a.Y - NavGrid.MaxClimb);
        int y = a.Y;
        while (y > minY && IsSolid(g, v, fx, y - 1)) y--;
        int h = a.Y - (y - 1);
        if (h < NavGrid.MinClimb || h > NavGrid.MaxClimb) return false;

        top = new NavGrid.Node(fx, y - 1);
        topIdx = nav.GetNodeIdx(top.X, top.Y);
        if (topIdx < 0) return false;

        for (int r = top.Y - NavGrid.HeadroomCells + 1; r <= a.Y; r++)
            if (IsSolid(g, v, a.X, r)) return false;
        return true;
    }

    private static bool SweepClear(LocalGridData g, BotView v, NavGrid.Node a, int dir, JumpTable.Entry e)
    {
        int last = Math.Min(e.SweepColumns - 1, Math.Max((int)e.Dx, (int)e.LandMax));
        for (int c = 0; c <= last; c++)
        {
            int top = e.SweepTop(c), bottom = e.SweepBottom(c);
            if (bottom < top) continue;
            int x = a.X + dir * c;
            for (int r = top; r <= bottom; r++)
                if (IsSolid(g, v, x, a.Y + r)) return false;
        }
        return true;
    }

    private static void RecordJumpSweep(TacticalNavData nav, NavGrid.Node a, int dir, JumpTable.Entry e)
    {
        int last = Math.Min(e.SweepColumns - 1, Math.Max((int)e.Dx, (int)e.LandMax));
        // Skip c == 0 (takeoff body column) so cut scoring focuses on open flight corridor cells.
        for (int c = 1; c <= last; c++)
        {
            int top = e.SweepTop(c), bottom = e.SweepBottom(c);
            if (bottom < top) continue;
            int x = a.X + dir * c;
            // Record representative body-band cells (up to 3 rows per column) to keep swept buffer compact.
            int r0 = top;
            int r1 = Math.Min(bottom, top + 2);
            for (int r = r0; r <= r1; r++)
                nav.SweptCells.Add(new Point(x, a.Y + r));
        }
    }

    private static bool LandingClear(TacticalNavData nav, NavGrid.Node a, NavGrid.Node b, int dir, JumpTable.Entry e)
    {
        int cMin = Math.Min((int)e.LandMin, (int)e.Dx);
        int cMax = Math.Max((int)e.LandMax, (int)e.Dx);
        for (int c = cMin; c <= cMax; c++)
            if (nav.GetNodeIdx(a.X + dir * c, b.Y) < 0) return false;
        return true;
    }

    private static bool WalkOffClear(LocalGridData g, BotView v, NavGrid.Node a, int dir, JumpTable.Entry e)
    {
        if (e.Dy == 0 && e.Dx == 1) return true;
        for (int c = 1; c < e.Dx; c++)
            if (IsSolid(g, v, a.X + dir * c, a.Y + 1)) return false;
        return true;
    }

    private static bool RunUpClear(TacticalNavData nav, NavGrid.Node a, int dir)
    {
        int need = (int)MathF.Ceiling(JumpTable.RunUpCells) - 2;
        for (int k = 1; k <= need; k++)
            if (nav.GetNodeIdx(a.X - dir * k, a.Y) < 0) return false;
        return true;
    }

    private static bool ArcCorridorClear(LocalGridData g, BotView v, NavGrid.Node a, NavGrid.Node b, int liftCells)
    {
        int steps = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        if (steps <= 0) return true;
        float apexLift = liftCells;
        for (int s = 1; s < steps; s++)
        {
            float t = s / (float)steps;
            int gx = (int)MathF.Round(a.X + (b.X - a.X) * t);
            float parabola = 4f * t * (1f - t) * apexLift;
            int gy = (int)MathF.Round(a.Y + (b.Y - a.Y) * t - parabola);
            // Body clearance: 3 cells tall.
            if (IsSolid(g, v, gx, gy) || IsSolid(g, v, gx, gy - 1) || IsSolid(g, v, gx, gy - 2))
                return false;
        }
        return true;
    }

    private static void RecordArcSweep(TacticalNavData nav, NavGrid.Node a, NavGrid.Node b, int liftCells)
    {
        int steps = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        if (steps <= 0) return;
        for (int s = 1; s <= steps; s++)
        {
            float t = s / (float)steps;
            int gx = (int)MathF.Round(a.X + (b.X - a.X) * t);
            float parabola = 4f * t * (1f - t) * liftCells;
            int gy = (int)MathF.Round(a.Y + (b.Y - a.Y) * t - parabola);
            nav.SweptCells.Add(new Point(gx, gy));
            nav.SweptCells.Add(new Point(gx, gy - 1));
        }
    }
}
