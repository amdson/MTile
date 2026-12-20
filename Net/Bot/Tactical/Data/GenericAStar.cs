using System;
using System.Collections.Generic;

namespace MTile.Net.Tactical;

// Reusable generic A* and bounded Dijkstra over arbitrary IEquatable<TNode> graphs.
// Zero allocations after warmup; deterministic FIFO tie-breaking on equal priority.
public sealed class GraphSearch<TNode, TEdge> where TNode : IEquatable<TNode>
{
    private readonly struct HeapItem
    {
        public readonly TNode Node;
        public readonly float Priority;
        public readonly int   Seq;

        public HeapItem(TNode node, float priority, int seq)
        {
            Node     = node;
            Priority = priority;
            Seq      = seq;
        }
    }

    private readonly List<HeapItem>                        _heap     = new(256);
    private readonly Dictionary<TNode, float>              _g        = new(256);
    private readonly Dictionary<TNode, (TNode, TEdge)>     _cameFrom = new(256);
    private readonly HashSet<TNode>                        _closed   = new(256);
    private readonly List<TEdge>                           _edges    = new(32);

    public bool FindPath(
        TNode start,
        Func<TNode, bool> isGoal,
        Func<TNode, float> heuristic,
        Action<TNode, List<TEdge>> expand,
        Func<TEdge, TNode> targetOf,
        Func<TEdge, float> costOf,
        List<TEdge> outPath,
        int maxExpansions = 256)
    {
        outPath.Clear();
        _heap.Clear();
        _g.Clear();
        _cameFrom.Clear();
        _closed.Clear();

        int seq = 0;
        _g[start] = 0f;
        Push(start, heuristic(start), seq++);

        int expansions = 0;
        while (_heap.Count > 0 && expansions < maxExpansions)
        {
            var cur = Pop().Node;
            if (!_closed.Add(cur)) continue;
            expansions++;

            if (isGoal(cur))
            {
                ReconstructPath(cur, outPath);
                return true;
            }

            float curG = _g[cur];
            _edges.Clear();
            expand(cur, _edges);

            for (int i = 0; i < _edges.Count; i++)
            {
                var edge = _edges[i];
                var next = targetOf(edge);
                if (_closed.Contains(next)) continue;

                float stepCost = costOf(edge);
                if (stepCost < 0f) stepCost = 0f;
                float ng = curG + stepCost;

                if (_g.TryGetValue(next, out float oldG) && oldG <= ng) continue;
                _g[next] = ng;
                _cameFrom[next] = (cur, edge);
                Push(next, ng + heuristic(next), seq++);
            }
        }

        return false;
    }

    public void RunDijkstra(
        TNode start,
        Action<TNode, List<TEdge>> expand,
        Func<TEdge, TNode> targetOf,
        Func<TEdge, float> costOf,
        Dictionary<TNode, float> outDist,
        Dictionary<TNode, (TNode Parent, TEdge Edge)> outParent = null,
        int maxExpansions = 320,
        float maxCost = 180f)
    {
        outDist.Clear();
        outParent?.Clear();
        _heap.Clear();
        _closed.Clear();

        int seq = 0;
        outDist[start] = 0f;
        Push(start, 0f, seq++);

        int expansions = 0;
        while (_heap.Count > 0 && expansions < maxExpansions)
        {
            var top = Pop();
            if (top.Priority > maxCost) break;

            var cur = top.Node;
            if (!_closed.Add(cur)) continue;
            expansions++;

            float curG = outDist[cur];
            _edges.Clear();
            expand(cur, _edges);

            for (int i = 0; i < _edges.Count; i++)
            {
                var edge = _edges[i];
                var next = targetOf(edge);
                if (_closed.Contains(next)) continue;

                float stepCost = costOf(edge);
                if (stepCost < 0f) stepCost = 0f;
                float ng = curG + stepCost;
                if (ng > maxCost) continue;

                if (outDist.TryGetValue(next, out float oldG) && oldG <= ng) continue;
                outDist[next] = ng;
                if (outParent != null) outParent[next] = (cur, edge);
                Push(next, ng, seq++);
            }
        }
    }

    private void ReconstructPath(TNode goal, List<TEdge> outPath)
    {
        var cur = goal;
        while (_cameFrom.TryGetValue(cur, out var prev))
        {
            outPath.Add(prev.Item2);
            cur = prev.Item1;
        }
        outPath.Reverse();
    }

    private void Push(TNode node, float priority, int seq)
    {
        int i = _heap.Count;
        _heap.Add(new HeapItem(node, priority, seq));
        while (i > 0)
        {
            int p = (i - 1) >> 1;
            if (!Less(_heap[i], _heap[p])) break;
            (_heap[i], _heap[p]) = (_heap[p], _heap[i]);
            i = p;
        }
    }

    private HeapItem Pop()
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
                int best = (r < last && Less(_heap[r], _heap[l])) ? r : l;
                if (!Less(_heap[best], _heap[i])) break;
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

    private static bool Less(in HeapItem a, in HeapItem b)
        => a.Priority < b.Priority || (a.Priority == b.Priority && a.Seq < b.Seq);
}
