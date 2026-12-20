using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

public enum BlockConstraintKind : byte
{
    CapLid,
    ChokeWall,
    BackstopWall,
    CoverKerb,
    StepEscape,
}

public sealed class BlockConstraintCandidate
{
    public readonly List<Point> Cells = new(4);
    public TileType             TileType;
    public BlockConstraintKind  Kind;
    public float                MobilityCut;   // 0..1 fraction of opponent escape sweep value severed
    public float                BackstopValue; // 0..1 wall-slam / confinement backstop value
    public float                MeterCost;     // total BuildCost for all cells in this stroke
    public float                Score;         // combined ranking score
}

public sealed class SpaceFieldData
{
    public int LastUpdateFrame = -1;
    public int NodeCount;
    public int SelfNode = -1;
    public int OppNode  = -1;

    // Dual-source Dijkstra distances (in frames; float.PositiveInfinity if unreachable).
    public float[] DistMe      = new float[160];
    public float[] DistOpp     = new float[160];
    public float[] DistOppSafe = new float[160];
    public float[] DistMeSafe  = new float[160];

    // Summary mobility / territorial control metrics (0..1).
    public float VoronoiControl = 0.5f;
    public float SelfMobility   = 0.5f;
    public float OppMobility    = 0.5f;
    public float SelfCornered;
    public float OppCornered;

    // 4-Pass Bellman Value Iteration DP arrays.
    public float[] BaseRewardMe  = new float[160];
    public float[] ValMe         = new float[160];
    public float[] BaseRewardOpp = new float[160];
    public float[] ValOpp        = new float[160];

    // Derived tactical targets.
    public int          BestRetreatNode      = -1;
    public int          BestPressNode        = -1;
    public bool         HasBestEscapeEdge;
    public TacticalEdge BestEscapeEdge;
    public int          PredictedOppGoalNode = -1;

    // Edge-Sweep Cut Index (BlockImpactMap) over the LocalGrid window.
    public int GridX0, GridY0, GridW, GridH;
    public readonly float[] CellCutScore      = new float[LocalGridData.DefaultW * LocalGridData.DefaultH];
    public readonly float[] CellBackstopScore = new float[LocalGridData.DefaultW * LocalGridData.DefaultH];

    // Top 1..6 multi-cell (2-4 tile) constraining block strokes obeying BarrierPlanner support rules.
    public readonly List<BlockConstraintCandidate> Candidates = new(6);

    internal void EnsureNodeCapacity(int count)
    {
        if (count <= DistMe.Length) return;
        int next = Math.Max(count, DistMe.Length * 2);
        Array.Resize(ref DistMe,        next);
        Array.Resize(ref DistOpp,       next);
        Array.Resize(ref DistOppSafe,   next);
        Array.Resize(ref DistMeSafe,    next);
        Array.Resize(ref BaseRewardMe,  next);
        Array.Resize(ref ValMe,         next);
        Array.Resize(ref BaseRewardOpp, next);
        Array.Resize(ref ValOpp,        next);
    }

    public float GetCellCutScore(int gx, int gy)
    {
        if (gx < GridX0 || gx >= GridX0 + GridW || gy < GridY0 || gy >= GridY0 + GridH) return 0f;
        return CellCutScore[(gy - GridY0) * GridW + (gx - GridX0)];
    }

    public float GetCellBackstopScore(int gx, int gy)
    {
        if (gx < GridX0 || gx >= GridX0 + GridW || gy < GridY0 || gy >= GridY0 + GridH) return 0f;
        return CellBackstopScore[(gy - GridY0) * GridW + (gx - GridX0)];
    }

    public float SampleValMe(TacticalNavData nav, Vector2 worldPos)
    {
        if (nav == null || NodeCount == 0) return 0f;
        int idx = nav.FindNearestNode(worldPos);
        return idx >= 0 && idx < NodeCount ? ValMe[idx] : 0f;
    }

    public float SampleValOpp(TacticalNavData nav, Vector2 worldPos)
    {
        if (nav == null || NodeCount == 0) return 0f;
        int idx = nav.FindNearestNode(worldPos);
        return idx >= 0 && idx < NodeCount ? ValOpp[idx] : 0f;
    }
}

public sealed class SpaceFieldSensor : ISensor
{
    public string Name => "SpaceField";
    public int CadenceFrames => 4;

    private const float MaxDijkstraCost   = 220f;
    private const float ReachableHorizon  = 140f;
    private const float FullMobilityNodes = 24f;
    private const float BellmanGamma      = 0.88f;
    private const float BellmanStepCost   = 0.012f;
    private const int   BellmanPasses     = 4;
    private const int   MaxCandidates     = 6;

    // Reusable flat Dijkstra & Bellman scratch buffers (zero GC after warmup).
    private readonly List<HeapItem> _heap = new(160);
    private int[]   _closed     = new int[160];
    private int     _dijkGen    = 1;
    private float[] _valScratch = new float[160];

    // Pooled candidate objects so Candidate generation allocates zero garbage.
    private readonly BlockConstraintCandidate[] _pool = new BlockConstraintCandidate[16];
    private readonly List<Point> _tmpCells = new(8);

    private readonly struct HeapItem
    {
        public readonly int   Idx;
        public readonly float Dist;
        public readonly int   Seq;
        public HeapItem(int idx, float dist, int seq) { Idx = idx; Dist = dist; Seq = seq; }
    }

    public SpaceFieldSensor()
    {
        for (int i = 0; i < _pool.Length; i++)
            _pool[i] = new BlockConstraintCandidate();
    }

    public void Update(BotContext ctx)
    {
        var v    = ctx.View;
        var grid = ctx.Get<LocalGridData>();
        var nav  = ctx.Get<TacticalNavData>();
        var sf   = ctx.Board.GetOrCreate(() => new SpaceFieldData());
        sf.LastUpdateFrame = v.Frame;

        if (nav == null || nav.NodeCount == 0)
        {
            sf.NodeCount = 0;
            sf.SelfNode = sf.OppNode = -1;
            sf.BestRetreatNode = sf.BestPressNode = sf.PredictedOppGoalNode = -1;
            sf.HasBestEscapeEdge = false;
            sf.Candidates.Clear();
            return;
        }

        int n = nav.NodeCount;
        sf.NodeCount = n;
        sf.EnsureNodeCapacity(n);
        EnsureScratchCapacity(n);

        int selfNode = nav.FindNearestNode(v.Me);
        int oppNode  = nav.FindNearestNode(v.TargetPos);
        sf.SelfNode = selfNode;
        sf.OppNode  = oppNode;

        // ── (a) Dual-Source Dijkstra ─────────────────────────────────────────
        RunFlatDijkstra(nav, selfNode, sf.DistMe,      threatPos: null,        threatRadius: 0f);
        RunFlatDijkstra(nav, oppNode,  sf.DistOpp,     threatPos: null,        threatRadius: 0f);
        RunFlatDijkstra(nav, oppNode,  sf.DistOppSafe, threatPos: v.Me,        threatRadius: 72f);

        float oppThreatR = 72f;
        if (ctx.Sense != null)
        {
            float tr = ApexSense.ThreatReach(ctx.Sense.Action, ctx.Sense.TargetDashing, ctx.Sense.TargetCharging);
            if (tr > oppThreatR) oppThreatR = tr;
        }
        RunFlatDijkstra(nav, selfNode, sf.DistMeSafe, threatPos: v.TargetPos, threatRadius: oppThreatR);

        ComputeSummaryMetrics(v, grid, sf, n);

        // ── (b) 4-Pass Bellman Value Iteration DP ────────────────────────────
        ComputeBaseRewards(ctx, grid, nav, sf, n);
        RunBellman(nav, sf.BaseRewardMe,  sf.ValMe,  n);
        RunBellman(nav, sf.BaseRewardOpp, sf.ValOpp, n);
        ExtractTargets(v, grid, nav, sf, n);

        // ── (c) Edge-Sweep Cut Index + Candidate Constraining Strokes ────────
        BuildCutMapAndCandidates(ctx, grid, nav, sf);
    }

    private void EnsureScratchCapacity(int n)
    {
        if (n <= _closed.Length) return;
        int next = Math.Max(n, _closed.Length * 2);
        Array.Resize(ref _closed, next);
        Array.Resize(ref _valScratch, next);
    }

    private void RunFlatDijkstra(
        TacticalNavData nav, int startIdx, float[] outDist, Vector2? threatPos, float threatRadius)
    {
        int n = nav.NodeCount;
        for (int i = 0; i < n; i++) outDist[i] = float.PositiveInfinity;
        if (startIdx < 0 || startIdx >= n) return;

        int gen = ++_dijkGen;
        if (gen == int.MaxValue)
        {
            Array.Clear(_closed, 0, _closed.Length);
            _dijkGen = gen = 1;
        }

        bool checkThreat = threatPos.HasValue && threatRadius > 1f;
        Vector2 tPos = threatPos ?? Vector2.Zero;
        float tRadSq = threatRadius * threatRadius;

        _heap.Clear();
        int seq = 0;
        outDist[startIdx] = 0f;
        HeapPush(startIdx, 0f, seq++);

        while (_heap.Count > 0)
        {
            var top = HeapPop();
            if (top.Dist > MaxDijkstraCost) break;
            int u = top.Idx;
            if (_closed[u] == gen) continue;
            _closed[u] = gen;

            float du = outDist[u];
            var edges = nav.Adj[u];
            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                int nxt = e.ToIdx;
                if (_closed[nxt] == gen) continue;

                float cost = e.CostFrames;
                if (checkThreat)
                {
                    var uPos  = TacticalNavData.NodeWorldPos(nav.Nodes[u]);
                    var wp    = TacticalNavData.NodeWorldPos(nav.Nodes[nxt]);
                    float uSq = Vector2.DistanceSquared(uPos, tPos);
                    float dSq = Vector2.DistanceSquared(wp, tPos);
                    // Only penalize moving INTO or STAYING INSIDE the threat bubble — never penalize
                    // escaping strictly outward away from the threat (exact 4 px radial delta).
                    bool escapingOutward = MathF.Sqrt(dSq) > MathF.Sqrt(uSq) + 4f;
                    if (dSq < tRadSq && !escapingOutward)
                    {
                        float frac = 1f - MathF.Sqrt(dSq) / threatRadius;
                        cost += 25f + 95f * frac;
                    }
                    else if (e.Kind == TacticalEdgeKind.Walk && !escapingOutward)
                    {
                        // Midpoint proximity check prevents walking straight through melee threat.
                        var mid = 0.5f * (uPos + wp);
                        if (Vector2.DistanceSquared(mid, tPos) < tRadSq * 0.64f)
                            cost += 75f;
                    }
                }

                float nd = du + cost;
                if (nd > MaxDijkstraCost || nd >= outDist[nxt]) continue;
                outDist[nxt] = nd;
                HeapPush(nxt, nd, seq++);
            }
        }
    }

    private static void ComputeSummaryMetrics(BotView v, LocalGridData grid, SpaceFieldData sf, int n)
    {
        float myWins = 0f;
        int contested = 0;
        int meSafeReach = 0, oppSafeReach = 0;

        for (int i = 0; i < n; i++)
        {
            float dm = sf.DistMe[i];
            float dO = sf.DistOpp[i];
            if (dm < ReachableHorizon || dO < ReachableHorizon)
            {
                contested++;
                // Soft logistic race (tau = 8f) so equal arrivals receive 0.5 credit instead of 0.
                myWins += 1f / (1f + MathF.Exp((dm - dO) / 8f));
            }
            if (sf.DistMeSafe[i]  < 120f) meSafeReach++;
            if (sf.DistOppSafe[i] < 120f) oppSafeReach++;
        }

        // Normalize mobility against the actual walkable surface in the local window so smaller
        // platforms/islands don't falsely read as "cornered" when the player has full room to move.
        float availNorm = MathF.Min(FullMobilityNodes, MathF.Max(10f, contested * 0.65f));
        sf.VoronoiControl = contested > 0 ? myWins / contested : 0.5f;
        sf.SelfMobility   = Math.Clamp(meSafeReach  / availNorm, 0f, 1f);
        sf.OppMobility    = Math.Clamp(oppSafeReach / availNorm, 0f, 1f);

        float ts = Chunk.TileSize;
        float selfBackTight = 0f;
        float oppBackTight  = 0f;
        if (grid != null)
        {
            float selfWall = Math.Clamp(1f - grid.SelfBackstopDist / (6f * ts), 0f, 1f);
            float oppWall  = Math.Clamp(1f - grid.OppBackstopDist  / (6f * ts), 0f, 1f);
            selfBackTight = MathF.Max(selfWall, grid.SelfVoidLaunchDanger);
            oppBackTight  = MathF.Max(oppWall,  grid.OppVoidLaunchDanger);
        }

        // True cornering requires BOTH restricted safe mobility AND a real backstop/rim constraint.
        float selfMobLack = 1f - sf.SelfMobility;
        float oppMobLack  = 1f - sf.OppMobility;
        sf.SelfCornered = Math.Clamp(selfMobLack * 0.50f + selfBackTight * 0.50f, 0f, 1f);
        sf.OppCornered  = Math.Clamp(oppMobLack  * 0.50f + oppBackTight  * 0.50f, 0f, 1f);
    }

    private static void ComputeBaseRewards(
        BotContext ctx, LocalGridData grid, TacticalNavData nav, SpaceFieldData sf, int n)
    {
        var v = ctx.View;
        float centerX = grid != null ? grid.StageCenterX : 0.5f * (v.Me.X + v.TargetPos.X);
        bool  onVoid  = grid != null && grid.OnVoidStage;
        float adv     = ctx.Advantage;
        float ts      = Chunk.TileSize;

        // Desired fighting range shifts slightly outward when at a disadvantage.
        float idealRangeMe = adv < -0.25f ? 96f : 62f;

        for (int i = 0; i < n; i++)
        {
            var node = nav.Nodes[i];
            var wp   = TacticalNavData.NodeWorldPos(node);

            // 1. Center control.
            float centerDist = MathF.Abs(wp.X - centerX);
            float centerTerm = Math.Clamp(1f - centerDist / 260f, -0.5f, 1f) * 0.45f;

            // 2. Height advantage (Y-down: smaller Y is higher).
            float heightMe  = Math.Clamp((v.TargetPos.Y - wp.Y) / 88f, -0.45f, 0.55f) * 0.28f;
            float heightOpp = Math.Clamp((v.Me.Y        - wp.Y) / 88f, -0.45f, 0.55f) * 0.28f;

            // 3. Rim-launch safety on void stages.
            float rimPenMe  = 0f;
            float rimPenOpp = 0f;
            if (onVoid)
            {
                // Use OUTER void distance so narrow 1..5 tile internal fissures on fractured_island
                // aren't mis-scored as fatal outer cliffs!
                int leftVoid  = grid.LocalOuterVoidDistCols(node.X, -1, 14);
                int rightVoid = grid.LocalOuterVoidDistCols(node.X,  1, 14);
                int nearVoid  = Math.Min(leftVoid, rightVoid);
                if (nearVoid < 10)
                {
                    float rimProx = 1f - nearVoid / 10f;
                    // Heavily negative near void rim when opponent sits between node and stage center.
                    bool oppBetweenCenter = (wp.X < centerX && v.TargetPos.X > wp.X)
                                         || (wp.X > centerX && v.TargetPos.X < wp.X);
                    bool meBetweenCenter  = (wp.X < centerX && v.Me.X        > wp.X)
                                         || (wp.X > centerX && v.Me.X        < wp.X);

                    rimPenMe  = rimProx * (oppBetweenCenter ? 2.1f : 0.85f);
                    rimPenOpp = rimProx * (meBetweenCenter  ? 2.1f : 0.85f);
                }
            }

            // 4. Spike & hazard avoidance.
            float hazardPen = 0f;
            if (grid != null)
            {
                float h = grid.GetHazardDanger(node.X, node.Y);
                if (h > 0f) hazardPen += 1.8f * h;
                if (grid.IsHostileSpike(node.X - 1, node.Y + 1) || grid.IsHostileSpike(node.X + 1, node.Y + 1))
                    hazardPen += 0.35f;
            }

            // 5. Tactical spacing.
            float distToOpp = Vector2.Distance(wp, v.TargetPos);
            float distToMe  = Vector2.Distance(wp, v.Me);
            float spacingMe  = Math.Clamp(1f - MathF.Abs(distToOpp - idealRangeMe) / 140f, -0.3f, 1f) * 0.28f;
            float spacingOpp = Math.Clamp(1f - MathF.Abs(distToMe  - 76f)          / 140f, -0.3f, 1f) * 0.22f;

            // Bonus for standing between opponent and stage center (pinning them out).
            float pinBonusMe = 0f;
            if ((v.TargetPos.X < centerX && wp.X > v.TargetPos.X && wp.X <= centerX + 3f * ts)
             || (v.TargetPos.X > centerX && wp.X < v.TargetPos.X && wp.X >= centerX - 3f * ts))
                pinBonusMe = 0.25f;

            sf.BaseRewardMe[i]  = centerTerm + heightMe  + spacingMe  + pinBonusMe - rimPenMe  - hazardPen;
            sf.BaseRewardOpp[i] = centerTerm + heightOpp + spacingOpp              - rimPenOpp - hazardPen;
        }
    }

    private void RunBellman(TacticalNavData nav, float[] baseReward, float[] val, int n)
    {
        for (int i = 0; i < n; i++) val[i] = baseReward[i];
        // Time-normalized per-frame discount matching ~0.88 over a 12-frame move so multi-frame
        // jumps and short walks are priced on a common temporal scale (and isolated nodes don't self-inflate).
        float gammaPerFrame = MathF.Pow(BellmanGamma, 1f / 12f);

        for (int pass = 0; pass < BellmanPasses; pass++)
        {
            for (int u = 0; u < n; u++)
            {
                var edges = nav.Adj[u];
                int ec = edges.Count;
                if (ec == 0)
                {
                    _valScratch[u] = baseReward[u];
                    continue;
                }

                float bestNext = float.NegativeInfinity;
                for (int k = 0; k < ec; k++)
                {
                    var e = edges[k];
                    float disc = MathF.Pow(gammaPerFrame, MathF.Max(1f, e.CostFrames));
                    float cand = disc * val[e.ToIdx] - BellmanStepCost * e.CostFrames;
                    if (cand > bestNext) bestNext = cand;
                }
                _valScratch[u] = baseReward[u] + bestNext;
            }

            Array.Copy(_valScratch, val, n);
        }
    }

    private static void ExtractTargets(BotView v, LocalGridData grid, TacticalNavData nav, SpaceFieldData sf, int n)
    {
        sf.BestRetreatNode      = -1;
        sf.BestPressNode        = -1;
        sf.HasBestEscapeEdge    = false;
        sf.BestEscapeEdge       = default;
        sf.PredictedOppGoalNode = -1;

        float centerX = grid != null ? grid.StageCenterX : 0.5f * (v.Me.X + v.TargetPos.X);

        // BestEscapeEdge: first TacticalEdge out of SelfNode maximizing ValMe - stepCost.
        if (sf.SelfNode >= 0 && sf.SelfNode < n)
        {
            var edges = nav.Adj[sf.SelfNode];
            float bestEdgeScore = float.NegativeInfinity;
            for (int i = 0; i < edges.Count; i++)
            {
                var e = edges[i];
                float sc = sf.ValMe[e.ToIdx] - BellmanStepCost * e.CostFrames;
                if (sc > bestEdgeScore)
                {
                    bestEdgeScore     = sc;
                    sf.BestEscapeEdge = e;
                    sf.HasBestEscapeEdge = true;
                }
            }
        }

        // BestRetreatNode & BestPressNode & PredictedOppGoalNode.
        float bestRetreat = float.NegativeInfinity;
        float bestPress   = float.NegativeInfinity;
        float bestOppGoal = float.NegativeInfinity;

        for (int i = 0; i < n; i++)
        {
            var wp = TacticalNavData.NodeWorldPos(nav.Nodes[i]);

            float dSafe = sf.DistMeSafe[i];
            if (dSafe < 120f)
            {
                float awayOpp = Math.Clamp(Vector2.Distance(wp, v.TargetPos) / 140f, 0f, 1.2f);
                float rScore  = sf.ValMe[i] + 0.35f * awayOpp - 0.008f * dSafe;
                if (rScore > bestRetreat)
                {
                    bestRetreat = rScore;
                    sf.BestRetreatNode = i;
                }
            }

            float dMe = sf.DistMe[i];
            if (dMe < 120f)
            {
                float dToOpp = Vector2.Distance(wp, v.TargetPos);
                float pressRangeBonus = Math.Clamp(1f - MathF.Abs(dToOpp - 54f) / 85f, -0.4f, 1f) * 0.55f;
                bool holdsCenter = MathF.Abs(wp.X - centerX) < MathF.Abs(v.TargetPos.X - centerX);
                float pScore = sf.ValMe[i] + pressRangeBonus + (holdsCenter ? 0.25f : 0f) - 0.007f * dMe;
                if (pScore > bestPress)
                {
                    bestPress = pScore;
                    sf.BestPressNode = i;
                }
            }

            float dOpp = sf.DistOpp[i];
            if (dOpp < 125f && (i != sf.OppNode || n == 1))
            {
                float oScore = sf.ValOpp[i] - 0.006f * dOpp;
                if (oScore > bestOppGoal)
                {
                    bestOppGoal = oScore;
                    sf.PredictedOppGoalNode = i;
                }
            }
        }
    }

    private void BuildCutMapAndCandidates(BotContext ctx, LocalGridData grid, TacticalNavData nav, SpaceFieldData sf)
    {
        var v = ctx.View;
        sf.Candidates.Clear();
        Array.Clear(sf.CellCutScore,      0, sf.CellCutScore.Length);
        Array.Clear(sf.CellBackstopScore, 0, sf.CellBackstopScore.Length);

        if (grid == null) return;
        sf.GridX0 = grid.X0;
        sf.GridY0 = grid.Y0;
        sf.GridW  = grid.W;
        sf.GridH  = grid.H;

        var meBox  = BarrierPlanner.BodyBox(v, v.Me,        pad: 2f);
        var oppBox = BarrierPlanner.BodyBox(v, v.TargetPos, pad: 2f, padTop: -1f);

        int n = nav.NodeCount;
        float totalEscapeWeight = 0f;

        // 1. Edge-Sweep Cut Index: trace opponent escape edges from OppNode & 1-hop neighbors.
        if (sf.OppNode >= 0 && sf.OppNode < n)
        {
            float oppVal0 = sf.ValOpp[sf.OppNode];
            var oppNodePos = nav.Nodes[sf.OppNode];
            float centerX = grid.StageCenterX;

            TallyEscapeEdges(v, grid, nav, sf, sf.OppNode, 1.0f, oppVal0, oppNodePos, centerX, meBox, oppBox, ref totalEscapeWeight);

            var hops = nav.Adj[sf.OppNode];
            for (int h = 0; h < hops.Count; h++)
            {
                int nb = hops[h].ToIdx;
                if (sf.DistOpp[nb] <= 42f && nb != sf.OppNode)
                    TallyEscapeEdges(v, grid, nav, sf, nb, 0.50f, oppVal0, oppNodePos, centerX, meBox, oppBox, ref totalEscapeWeight);
            }
        }

        // 2. Backstop score behind opponent (+v.Toward from TargetPos).
        int backDir = v.Toward;
        int oppEdgeX = backDir > 0 ? oppBox.maxX : oppBox.minX;
        float existingBackstop = grid.OppBackstopDist;
        float backstopNeed = existingBackstop > 55f ? 1f : Math.Clamp((existingBackstop - 22f) / 33f, 0f, 1f);

        int bestBackCol = -1;
        float bestBackColScore = 0f;
        if (backstopNeed > 0.1f)
        {
            for (int k = 1; k <= 4; k++)
            {
                int gx = oppEdgeX + backDir * k;
                if (gx < grid.X0 || gx >= grid.X0 + grid.W) continue;
                int ground = BarrierPlanner.GroundRow(v, gx, oppBox.maxY, 4);
                if (ground < 0) continue;

                float distScore = k <= 2 ? 1.0f : k == 3 ? 0.85f : 0.6f;
                float colSum = 0f;
                for (int gy = oppBox.minY; gy <= ground - 1; gy++)
                {
                    if (!grid.InBounds(gx, gy)) continue;
                    var c = new Point(gx, gy);
                    if (BarrierPlanner.Requested(v, c) || !BarrierPlanner.InReach(v.Me, c)) continue;
                    if (OverlapsBox(c, meBox) || OverlapsBox(c, oppBox)) continue;
                    float sc = distScore * backstopNeed;
                    sf.CellBackstopScore[grid.Index(gx, gy)] = sc;
                    colSum += sc;
                }
                if (colSum > bestBackColScore)
                {
                    bestBackColScore = colSum;
                    bestBackCol = gx;
                }
            }
        }

        // 3. Build up to 6 multi-cell (2-4 tile) constraining stroke candidates.
        int poolIdx = 0;
        var meters = v.Self.Abilities.Meters;
        float availMeter = meters.BuildMove + meters.EruptMove;
        float normCutDenom = MathF.Max(1.5f, totalEscapeWeight * 0.45f);

        // 3a. BackstopWall behind opponent (wall-slam setup).
        if (bestBackCol >= 0 && poolIdx < _pool.Length)
        {
            _tmpCells.Clear();
            int ground = BarrierPlanner.GroundRow(v, bestBackCol, oppBox.maxY, 4);
            if (ground >= 0)
            {
                int topY = Math.Max(oppBox.minY, ground - 3);
                for (int gy = ground - 1; gy >= topY && _tmpCells.Count < 4; gy--)
                    _tmpCells.Add(new Point(bestBackCol, gy));

                var mat = availMeter >= MaterialStrengths.BuildCostFor(TileType.Stone) * _tmpCells.Count
                    ? TileType.Stone
                    : availMeter >= MaterialStrengths.BuildCostFor(TileType.Dirt) * _tmpCells.Count
                        ? TileType.Dirt
                        : TileType.Foam;

                if (TryEmitCandidate(v, grid, sf, _tmpCells, mat, BlockConstraintKind.BackstopWall,
                        meBox, oppBox, normCutDenom, ref poolIdx, out var cand))
                {
                    // Confirm wall-slam payoff via BallisticProbes, and never build a backstop wall
                    // that would SAVE an opponent who would otherwise ring out into the void!
                    var stabPlain = BallisticProbes.ProbeStab(v, v.TargetPos, new Vector2(v.Toward, 0f));
                    var stabOutcome = BallisticProbes.ProbeStab(
                        v, v.TargetPos, new Vector2(v.Toward, 0f), extraSolidCells: cand.Cells);
                    if (stabPlain.VoidRingOut && !stabOutcome.VoidRingOut)
                    {
                        cand.BackstopValue = 0f;
                        cand.Score = -1f;
                    }
                    else if (stabOutcome.WallSlam)
                    {
                        cand.BackstopValue = MathF.Max(cand.BackstopValue, 0.92f);
                        cand.Score += 0.55f;
                    }
                }
            }
        }

        // 3b. ChokeWall: vertical 2-4 tile wall in the highest CellCutScore column(s).
        int bestCutCol1 = -1, bestCutCol2 = -1;
        float bestCutSum1 = 0f, bestCutSum2 = 0f;
        for (int col = 0; col < grid.W; col++)
        {
            int gx = grid.X0 + col;
            float sum = 0f;
            for (int row = 0; row < grid.H; row++)
                sum += sf.CellCutScore[row * grid.W + col];
            if (sum <= 0.25f) continue;

            if (sum > bestCutSum1)
            {
                if (bestCutCol1 >= 0 && Math.Abs(gx - bestCutCol1) >= 2)
                {
                    bestCutSum2 = bestCutSum1;
                    bestCutCol2 = bestCutCol1;
                }
                bestCutSum1 = sum;
                bestCutCol1 = gx;
            }
            else if (sum > bestCutSum2 && Math.Abs(gx - bestCutCol1) >= 2)
            {
                bestCutSum2 = sum;
                bestCutCol2 = gx;
            }
        }

        EmitChokeWall(v, grid, sf, bestCutCol1, oppBox, meBox, availMeter, normCutDenom, ref poolIdx);
        EmitChokeWall(v, grid, sf, bestCutCol2, oppBox, meBox, availMeter, normCutDenom, ref poolIdx);

        // 3c. CapLid: 2-3 tile roof directly over opponent's head, anchored to adjacent solid wall/ceiling
        // or a bottom-up side post so every cell obeys BarrierPlanner support contiguity.
        EmitCapLid(v, grid, sf, oppBox, meBox, availMeter, normCutDenom, ref poolIdx);

        // 3d. CoverKerb: 2-3 tile defensive kerb in front of self (against ranged/spitter/rush).
        bool wantCover = (ctx.Sense != null && (ctx.Sense.OpposingSpitterHasLos || ctx.Sense.IncomingProj != null || ctx.Sense.OpponentUsesClods))
                      || ctx.Advantage < -0.15f;
        if (wantCover && poolIdx < _pool.Length)
        {
            int frontX = (v.Toward > 0 ? meBox.maxX : meBox.minX) + v.Toward * 2;
            int ground = BarrierPlanner.GroundRow(v, frontX, meBox.maxY, 4);
            if (ground >= 0)
            {
                _tmpCells.Clear();
                int topY = Math.Max(meBox.minY, ground - 3);
                for (int gy = ground - 1; gy >= topY && _tmpCells.Count < 3; gy--)
                    _tmpCells.Add(new Point(frontX, gy));

                var mat = availMeter >= MaterialStrengths.BuildCostFor(TileType.Dirt) * _tmpCells.Count
                    ? TileType.Dirt : TileType.Foam;
                TryEmitCandidate(v, grid, sf, _tmpCells, mat, BlockConstraintKind.CoverKerb,
                    meBox, oppBox, normCutDenom, ref poolIdx, out _);
            }
        }

        // 3e. StepEscape: 2-tile step block beside self when cornered or when BestEscapeEdge is StepBlock.
        bool wantStep = sf.SelfCornered >= 0.45f
                     || (sf.HasBestEscapeEdge && sf.BestEscapeEdge.Kind == TacticalEdgeKind.StepBlock);
        if (wantStep && poolIdx < _pool.Length)
        {
            int stepDir = sf.HasBestEscapeEdge && sf.BestEscapeEdge.Dir != 0
                ? sf.BestEscapeEdge.Dir
                : (grid.StageCenterX >= v.Me.X ? 1 : -1);
            int stepX = (stepDir > 0 ? meBox.maxX : meBox.minX) + stepDir;
            int ground = BarrierPlanner.GroundRow(v, stepX, meBox.maxY, 4);
            if (ground >= 0)
            {
                _tmpCells.Clear();
                _tmpCells.Add(new Point(stepX, ground - 1));
                _tmpCells.Add(new Point(stepX, ground - 2));
                TryEmitCandidate(v, grid, sf, _tmpCells, TileType.Foam, BlockConstraintKind.StepEscape,
                    meBox, oppBox, normCutDenom, ref poolIdx, out var stepCand);
                if (stepCand != null)
                    stepCand.Score += sf.SelfCornered * 0.65f;
            }
        }

        // Sort deterministically descending by Score and keep top MaxCandidates (1..6).
        sf.Candidates.Sort(CompareCandidates);
        if (sf.Candidates.Count > MaxCandidates)
            sf.Candidates.RemoveRange(MaxCandidates, sf.Candidates.Count - MaxCandidates);
    }

    private static int CompareCandidates(BlockConstraintCandidate a, BlockConstraintCandidate b)
    {
        int c = b.Score.CompareTo(a.Score);
        if (c != 0) return c;
        c = a.Kind.CompareTo(b.Kind);
        if (c != 0) return c;
        if (a.Cells.Count > 0 && b.Cells.Count > 0)
        {
            c = a.Cells[0].X.CompareTo(b.Cells[0].X);
            if (c != 0) return c;
            return a.Cells[0].Y.CompareTo(b.Cells[0].Y);
        }
        return a.Cells.Count.CompareTo(b.Cells.Count);
    }

    private static void TallyEscapeEdges(
        BotView v,
        LocalGridData grid,
        TacticalNavData nav,
        SpaceFieldData sf,
        int fromIdx,
        float sourceWeight,
        float oppBaseVal,
        NavGrid.Node oppOrigin,
        float centerX,
        (int minX, int maxX, int minY, int maxY, int groundRow) meBox,
        (int minX, int maxX, int minY, int maxY, int groundRow) oppBox,
        ref float totalEscapeWeight)
    {
        var edges = nav.Adj[fromIdx];
        float oppOriginDistCenter = MathF.Abs(TacticalNavData.NodeWorldPos(oppOrigin).X - centerX);

        for (int i = 0; i < edges.Count; i++)
        {
            var e = edges[i];
            if (e.SweptCellsCount == 0) continue;
            int to = e.ToIdx;
            var toNode = nav.Nodes[to];

            float valGain = sf.ValOpp[to] - oppBaseVal;
            float toDistCenter = MathF.Abs(TacticalNavData.NodeWorldPos(toNode).X - centerX);
            bool movesToCenter = toDistCenter + 8f < oppOriginDistCenter;
            bool climbsOut     = toNode.Y < oppOrigin.Y;

            if (valGain < -0.25f && !movesToCenter && !climbsOut) continue;

            float w = sourceWeight * Math.Clamp(0.45f + valGain * 0.5f + (movesToCenter ? 0.35f : 0f) + (climbsOut ? 0.25f : 0f), 0.15f, 1.6f);
            totalEscapeWeight += w;

            int sStart = e.SweptCellsStart;
            int sCount = e.SweptCellsCount;
            for (int k = 0; k < sCount; k++)
            {
                var c = nav.SweptCells[sStart + k];
                if (!grid.InBounds(c.X, c.Y)) continue;
                if (BarrierPlanner.Requested(v, c) || !BarrierPlanner.InReach(v.Me, c)) continue;
                if (OverlapsBox(c, meBox) || OverlapsBox(c, oppBox)) continue;
                sf.CellCutScore[grid.Index(c.X, c.Y)] += w;
            }
        }
    }

    private void EmitChokeWall(
        BotView v, LocalGridData grid, SpaceFieldData sf, int gx,
        (int minX, int maxX, int minY, int maxY, int groundRow) oppBox,
        (int minX, int maxX, int minY, int maxY, int groundRow) meBox,
        float availMeter, float normCutDenom, ref int poolIdx)
    {
        if (gx < grid.X0 || gx >= grid.X0 + grid.W || poolIdx >= _pool.Length) return;

        // Find highest-cut row in this column to anchor bottom-up from the floor under it.
        int bestRow = oppBox.maxY;
        float bestVal = -1f;
        int col = gx - grid.X0;
        for (int row = 0; row < grid.H; row++)
        {
            float s = sf.CellCutScore[row * grid.W + col];
            if (s > bestVal) { bestVal = s; bestRow = grid.Y0 + row; }
        }

        int ground = BarrierPlanner.GroundRow(v, gx, Math.Max(bestRow, oppBox.maxY), 5);
        if (ground < 0) return;

        _tmpCells.Clear();
        int topY = Math.Max(ground - 4, Math.Min(bestRow - 1, oppBox.minY));
        for (int gy = ground - 1; gy >= topY && _tmpCells.Count < 4; gy--)
            _tmpCells.Add(new Point(gx, gy));

        var mat = availMeter >= MaterialStrengths.BuildCostFor(TileType.Dirt) * _tmpCells.Count
            ? TileType.Dirt : TileType.Foam;
        TryEmitCandidate(v, grid, sf, _tmpCells, mat, BlockConstraintKind.ChokeWall,
            meBox, oppBox, normCutDenom, ref poolIdx, out _);
    }

    private void EmitCapLid(
        BotView v, LocalGridData grid, SpaceFieldData sf,
        (int minX, int maxX, int minY, int maxY, int groundRow) oppBox,
        (int minX, int maxX, int minY, int maxY, int groundRow) meBox,
        float availMeter, float normCutDenom, ref int poolIdx)
    {
        if (poolIdx >= _pool.Length) return;

        int lidY = oppBox.minY - 1;
        // Option 1: horizontal lid directly anchored from an adjacent solid wall on left/right or ceiling above.
        int leftAnchorX  = oppBox.minX - 1;
        int rightAnchorX = oppBox.maxX + 1;
        bool leftSolid   = v.Solid(leftAnchorX,  lidY) || v.Solid(oppBox.minX, lidY - 1);
        bool rightSolid  = v.Solid(rightAnchorX, lidY) || v.Solid(oppBox.maxX, lidY - 1);

        _tmpCells.Clear();
        if (leftSolid)
        {
            for (int x = oppBox.minX; x <= oppBox.maxX + 1 && _tmpCells.Count < 3; x++)
                _tmpCells.Add(new Point(x, lidY));
        }
        else if (rightSolid)
        {
            for (int x = oppBox.maxX; x >= oppBox.minX - 1 && _tmpCells.Count < 3; x--)
                _tmpCells.Add(new Point(x, lidY));
        }
        else
        {
            // Option 2: 2-tile side post rising from ground beside opp + 1-2 tile horizontal cap overhead (4 tiles max).
            int postX = v.Toward > 0 ? oppBox.minX - 1 : oppBox.maxX + 1;
            int stepIn = v.Toward > 0 ? 1 : -1;
            int ground = BarrierPlanner.GroundRow(v, postX, oppBox.maxY, 3);
            if (ground >= 0 && ground - lidY <= 4)
            {
                for (int gy = ground - 1; gy >= lidY && _tmpCells.Count < 3; gy--)
                    _tmpCells.Add(new Point(postX, gy));
                if (_tmpCells.Count > 0 && _tmpCells[_tmpCells.Count - 1].Y == lidY)
                {
                    _tmpCells.Add(new Point(postX + stepIn, lidY));
                    if (_tmpCells.Count < 4)
                        _tmpCells.Add(new Point(postX + stepIn * 2, lidY));
                }
            }
        }

        if (_tmpCells.Count < 2) return;
        var mat = availMeter >= MaterialStrengths.BuildCostFor(TileType.Dirt) * _tmpCells.Count
            ? TileType.Dirt : TileType.Foam;
        TryEmitCandidate(v, grid, sf, _tmpCells, mat, BlockConstraintKind.CapLid,
            meBox, oppBox, normCutDenom, ref poolIdx, out _);
    }

    // Strict BarrierPlanner validation:
    //   1. Every cell open & unrequested (!BarrierPlanner.Requested)
    //   2. Every cell inside BarrierPlanner.InReach(v.Me, c)
    //   3. Zero overlap with self or opponent body boxes
    //   4. Sequential 4-neighbor support: each cell touches existing solid OR an earlier cell in Cells
    //   5. 2..4 cells total
    private bool TryEmitCandidate(
        BotView v,
        LocalGridData grid,
        SpaceFieldData sf,
        List<Point> rawCells,
        TileType tileType,
        BlockConstraintKind kind,
        (int minX, int maxX, int minY, int maxY, int groundRow) meBox,
        (int minX, int maxX, int minY, int maxY, int groundRow) oppBox,
        float normCutDenom,
        ref int poolIdx,
        out BlockConstraintCandidate emitted)
    {
        emitted = null;
        if (poolIdx >= _pool.Length || rawCells.Count < 2) return false;

        var cand = _pool[poolIdx];
        cand.Cells.Clear();

        float cutSum = 0f;
        float backSum = 0f;

        for (int i = 0; i < rawCells.Count && cand.Cells.Count < 4; i++)
        {
            var c = rawCells[i];
            if (BarrierPlanner.Requested(v, c)) continue;
            if (!BarrierPlanner.InReach(v.Me, c)) continue;
            if (OverlapsBox(c, meBox) || OverlapsBox(c, oppBox)) continue;
            if (ContainsCell(cand.Cells, c)) continue;

            if (!HasSupport(v, c, cand.Cells)) continue;

            cand.Cells.Add(c);
            cutSum  += sf.GetCellCutScore(c.X, c.Y);
            backSum += sf.GetCellBackstopScore(c.X, c.Y);
        }

        if (cand.Cells.Count < 2) return false;

        // Avoid emitting duplicate strokes sharing the exact same anchor cells.
        for (int e = 0; e < sf.Candidates.Count; e++)
        {
            var prev = sf.Candidates[e];
            if (prev.Kind == kind && prev.Cells.Count == cand.Cells.Count && prev.Cells[0] == cand.Cells[0])
                return false;
        }

        float unitCost = MaterialStrengths.BuildCostFor(tileType);
        cand.TileType      = tileType;
        cand.Kind          = kind;
        cand.MeterCost     = unitCost * cand.Cells.Count;
        cand.MobilityCut   = Math.Clamp(cutSum / normCutDenom, 0f, 1f);
        cand.BackstopValue = Math.Clamp(backSum / 2.2f, 0f, 1f);

        float meterPenalty = Math.Clamp(cand.MeterCost / 18f, 0f, 0.5f);
        cand.Score = cand.MobilityCut * 1.15f + cand.BackstopValue * 1.05f - meterPenalty * 0.25f;
        if (kind == BlockConstraintKind.CoverKerb) cand.Score += 0.35f;
        if (kind == BlockConstraintKind.StepEscape) cand.Score += 0.30f;

        sf.Candidates.Add(cand);
        poolIdx++;
        emitted = cand;
        return true;
    }

    private static bool OverlapsBox(Point c, (int minX, int maxX, int minY, int maxY, int groundRow) box)
        => c.X >= box.minX && c.X <= box.maxX && c.Y >= box.minY && c.Y <= box.maxY;

    private static bool ContainsCell(List<Point> list, Point c)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i].X == c.X && list[i].Y == c.Y) return true;
        return false;
    }

    private static bool HasSupport(BotView v, Point c, List<Point> earlier)
    {
        if (v.Solid(c.X, c.Y + 1) || v.Solid(c.X, c.Y - 1) || v.Solid(c.X - 1, c.Y) || v.Solid(c.X + 1, c.Y))
            return true;
        for (int i = 0; i < earlier.Count; i++)
        {
            var p = earlier[i];
            int manhattan = Math.Abs(p.X - c.X) + Math.Abs(p.Y - c.Y);
            if (manhattan == 1) return true;
        }
        return false;
    }

    private void HeapPush(int idx, float dist, int seq)
    {
        int i = _heap.Count;
        _heap.Add(new HeapItem(idx, dist, seq));
        while (i > 0)
        {
            int p = (i - 1) >> 1;
            if (!HeapLess(_heap[i], _heap[p])) break;
            (_heap[i], _heap[p]) = (_heap[p], _heap[i]);
            i = p;
        }
    }

    private HeapItem HeapPop()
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

    private static bool HeapLess(in HeapItem a, in HeapItem b)
        => a.Dist < b.Dist || (a.Dist == b.Dist && a.Seq < b.Seq);
}
