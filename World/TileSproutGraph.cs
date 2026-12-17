using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile;

// Owns every known sprout (Pending or Growing), indexed by global cell so a
// new request can dedupe in O(1) and neighbour lookups are cheap.
// Lifecycle:
//   AddGrowing  — request already had a solid neighbour; node starts in Growing.
//   AddPending  — no solid neighbour; the cell is a ghost waiting for one.
//   TryPromote  — a neighbouring cell went Solid; flip to Growing on all its
//                 solid faces at once (this is what grows a shell, not a chain).
//   Remove      — node finalized (Growing → Solid) or was pruned/cancelled.
//
// There are no parent/child edges: promotion is driven by querying the grid.
// Pushing promotion off the finalize event (ChunkMap.TickSprouts) keeps that a
// 4-neighbour check per completed sprout rather than a scan of every ghost.
public sealed class TileSproutGraph
{
    // Keyed per layer: a cell can hold one sprout on each of -1, 0 and +1.
    private readonly Dictionary<(int, int, TileZLayer), TileSproutNode> _nodes = new();
    private readonly List<TileSproutNode> _growing = new();
    private readonly List<TileSproutNode> _pending = new();

    // The mid-plane sprout at (gtx, gty), as before layers existed.
    public bool TryGet(int gtx, int gty, out TileSproutNode node)
        => _nodes.TryGetValue((gtx, gty, TileZLayer.Mid), out node);

    public bool TryGet(int gtx, int gty, TileZLayer z, out TileSproutNode node)
        => _nodes.TryGetValue((gtx, gty, z), out node);

    // Every layer's nodes, in one deterministic order. Physical consumers must skip
    // nodes whose Layer is not Mid.
    public IReadOnlyList<TileSproutNode> Growing => _growing;
    public IReadOnlyList<TileSproutNode> Pending => _pending;

    public TileSproutNode AddGrowing(Point chunkPos, int tx, int ty, int gtx, int gty,
                                     SproutFaces faces, float lifetime, TileZLayer layer = TileZLayer.Mid)
    {
        var node = new TileSproutNode(chunkPos, tx, ty, gtx, gty, layer);
        node.PromoteToGrowing(faces, lifetime);
        _nodes[(gtx, gty, layer)] = node;
        _growing.Add(node);
        return node;
    }

    public TileSproutNode AddPending(Point chunkPos, int tx, int ty, int gtx, int gty,
                                     TileZLayer layer = TileZLayer.Mid)
    {
        var node = new TileSproutNode(chunkPos, tx, ty, gtx, gty, layer);
        _nodes[(gtx, gty, layer)] = node;
        _pending.Add(node);
        return node;
    }

    // initialAge: the completing neighbour's overshoot (Age - Lifetime) at finalize
    // time, so growth is continuous across the handoff instead of restarting at t=0.
    public bool TryPromote(TileSproutNode node, SproutFaces faces, float lifetime, float initialAge = 0f)
    {
        if (node.Status != TileSproutStatus.Pending) return false;
        if (faces == SproutFaces.None) return false;
        node.PromoteToGrowing(faces, lifetime, initialAge);
        _pending.Remove(node);
        _growing.Add(node);
        return true;
    }

    public void Remove(TileSproutNode node)
    {
        _nodes.Remove((node.Gtx, node.Gty, node.Layer));
        if (node.Status == TileSproutStatus.Growing) _growing.Remove(node);
        else                                         _pending.Remove(node);
    }

    // ── Snapshot/restore (roadmap goal 6) ───────────────────────────────────────
    // The graph is small (only live sprouts) but mutates every frame (ages tick), so
    // it's value-snapshotted rather than journaled. With edges gone a node is pure
    // value data, so Capture/Restore is a straight copy — no re-linking pass.
    // Iteration order of _growing/_pending is preserved (it's the order TickSprouts
    // and the prune walk use), so stepping stays deterministic across a restore.
    public SproutGraphData Capture()
    {
        int total = _growing.Count + _pending.Count;
        if (total == 0) return null;

        var nodes = new SproutNodeData[total];
        int idx = 0;
        for (int i = 0; i < _growing.Count; i++) nodes[idx++] = CaptureNode(_growing[i]);
        for (int i = 0; i < _pending.Count; i++) nodes[idx++] = CaptureNode(_pending[i]);
        return new SproutGraphData { Nodes = nodes };
    }

    private static SproutNodeData CaptureNode(TileSproutNode n) => new()
    {
        ChunkPos    = n.ChunkPos,
        Tx = n.Tx, Ty = n.Ty, Gtx = n.Gtx, Gty = n.Gty,
        Layer       = n.Layer,
        AnchorLayer = n.AnchorLayer,
        Type        = n.Type,
        Status      = n.Status,
        Faces       = n.Faces,
        Lifetime    = n.Lifetime,
        Age         = n.Age,
        WaveId      = n.WaveId,
        RequestTime = n.RequestTime,
        Owner       = n.Owner,
        Source      = n.Source,
        PlaceOrder         = n.PlaceOrder,
        DeferredSolidFaces = n.DeferredSolidFaces,
    };

    public void Restore(SproutGraphData data)
    {
        _nodes.Clear();
        _growing.Clear();
        _pending.Clear();
        if (data?.Nodes == null) return;

        foreach (var d in data.Nodes)
        {
            var n = new TileSproutNode(d.ChunkPos, d.Tx, d.Ty, d.Gtx, d.Gty, d.Layer)
            {
                AnchorLayer = d.AnchorLayer,
                Type     = d.Type,
                Status   = d.Status,
                Faces    = d.Faces,
                Lifetime = d.Lifetime,
                Age      = d.Age,
                WaveId      = d.WaveId,
                RequestTime = d.RequestTime,
                Owner       = d.Owner,
                Source      = d.Source,
                PlaceOrder         = d.PlaceOrder,
                DeferredSolidFaces = d.DeferredSolidFaces,
            };
            _nodes[(d.Gtx, d.Gty, d.Layer)] = n;
            if (d.Status == TileSproutStatus.Growing) _growing.Add(n); else _pending.Add(n);
        }
    }

    // Drop every Pending node whose cell isn't in `keep`. Order-preserving, so the
    // surviving ghosts keep their insertion sequence. Used by ChunkMap's orphan
    // prune (ghosts no longer connected to anything that can support them).
    internal void PrunePending(HashSet<(int, int, TileZLayer)> keep)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var n = _pending[i];
            if (keep.Contains((n.Gtx, n.Gty, n.Layer))) continue;
            _nodes.Remove((n.Gtx, n.Gty, n.Layer));
            _pending.RemoveAt(i);
        }
    }
}
