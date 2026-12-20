using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Parameterized reusable block/spike placer wrapping BarrierLayer.
// Places planned cells one per frame via Shift+RMB, restores the original block picker key
// on completion or abort, and reports CompletedSuccessfully when at least one cell was
// placed/solidified and the layer finished without stalling.
public sealed class BuildCellsExecutor : IExecutor
{
    public string Name { get; }
    public bool IsAttack { get; }
    public bool CompletedSuccessfully { get; private set; }

    public int Placed => _layer.Placed;
    public int Skipped => _layer.Skipped;
    public int Remaining => _layer.Remaining;

    private readonly List<Point> _cells;
    private readonly TileType _tile;
    private readonly bool _spikes;
    private readonly int _maxFrames;
    private readonly BarrierLayer _layer = new();

    private int _frames;
    private TileType _origType;
    private bool _origSpikes;
    private bool _done;

    public BuildCellsExecutor(
        IReadOnlyList<Point> cells,
        TileType tile = TileType.Stone,
        bool spikes = false,
        int maxFrames = 32,
        bool isAttack = false,
        string name = null)
    {
        _cells     = cells != null ? new List<Point>(cells) : new List<Point>();
        _tile      = tile;
        _spikes    = spikes;
        _maxFrames = Math.Max(4, maxFrames);
        IsAttack   = isAttack;
        Name       = name ?? (spikes ? "BuildSpikes" : $"Build{tile}");
    }

    public void Begin(BotContext ctx)
    {
        var v = ctx.View;
        _frames = 0;
        _done = false;
        CompletedSuccessfully = false;
        _origType   = v.Self.ActiveBlockType;
        _origSpikes = v.Self.SpikesSelected;

        _layer.Reset(_spikes, _tile);
        _layer.StallFrames = Math.Min(BarrierLayer.DefaultStallFrames, Math.Max(8, _maxFrames - 2));
        _layer.Cells.AddRange(_cells);
    }

    public bool Step(BotContext ctx, ref PlayerInput input)
    {
        if (_done) return false;
        _frames++;

        if (_frames > _maxFrames || _layer.Cells.Count == 0)
        {
            CompletedSuccessfully = false;
            return FinishAndRestore(ref input);
        }

        var status = _layer.Step(ctx.View, ref input);
        switch (status)
        {
            case BarrierLayer.Status.Placing:
                return true;

            case BarrierLayer.Status.Done:
                CompletedSuccessfully = _layer.Placed > 0;
                return FinishAndRestore(ref input);

            case BarrierLayer.Status.OutOfReach:
            case BarrierLayer.Status.Stalled:
            default:
                CompletedSuccessfully = false;
                return FinishAndRestore(ref input);
        }
    }

    public void Abort(BotContext ctx, ref PlayerInput input)
    {
        if (_done) return;
        CompletedSuccessfully = false;
        FinishAndRestore(ref input);
    }

    private bool FinishAndRestore(ref PlayerInput input)
    {
        _done = true;
        input.RightClick = false;
        input.Shift      = false;
        if (_origSpikes) input.Num5 = true;
        else             BarrierPlanner.PressPicker(ref input, _origType);
        return false;
    }
}
