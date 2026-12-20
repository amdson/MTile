using System;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Net.Tactical;

// Safety invariant: never leave the seed bar selected outside an active planter.
// Mirrors ApexBot's seed-bar guard so RMB/Num1-5 always operate on the block picker
// unless an owning planter explicitly claims the seed bar on the current frame.
public sealed class SeedBarGuard : IInputGuard
{
    public string Name => nameof(SeedBarGuard);

    // Optional predicate returning true when the active executor legitimately owns the seed bar.
    public Func<BotContext, bool> IsSeedBarOwned;

    // Frame stamp a planter executor can write to claim ownership for the current frame.
    public int OwnedFrame = int.MinValue;

    public int Cleanups { get; private set; }

    public SeedBarGuard(Func<BotContext, bool> isSeedBarOwned = null)
    {
        IsSeedBarOwned = isSeedBarOwned;
    }

    public void Apply(BotContext ctx, ref PlayerInput input)
    {
        var v = ctx.View;
        if (!v.Self.SeedBarActive) return;
        if (OwnedFrame == v.Frame) return;
        if (IsSeedBarOwned != null && IsSeedBarOwned(ctx)) return;

        input.RightClick = false;
        input.Num1 = input.Num2 = input.Num3 = input.Num4 = input.Num5 = false;
        input.F = !v.Previous.F;
        Cleanups++;
    }

    public void Reset()
    {
        OwnedFrame = int.MinValue;
    }
}

// Wraps MTile.Net.SpikeGuard as a pluggable IInputGuard.
public sealed class SpikeInputGuard : IInputGuard
{
    public string Name => nameof(SpikeInputGuard);
    public SpikeGuard Inner { get; }

    public SpikeInputGuard(SpikeGuard inner = null)
    {
        Inner = inner ?? new SpikeGuard();
    }

    public void Apply(BotContext ctx, ref PlayerInput input)
    {
        Inner.Apply(ctx.View, ref input);
    }
}

// Wraps MTile.Net.VoidGuard as a pluggable IInputGuard. Inert on non-void stages.
public sealed class VoidInputGuard : IInputGuard
{
    public string Name => nameof(VoidInputGuard);
    public VoidGuard Inner { get; }

    public VoidInputGuard(VoidGuard inner = null)
    {
        Inner = inner ?? new VoidGuard();
    }

    public void Apply(BotContext ctx, ref PlayerInput input)
    {
        Inner.Apply(ctx.View, ref input);
    }
}

// Fairness contract: enforces >= 5 frame spacing between press edges (<= 12 presses/s at 60 Hz)
// across all 14 raw buttons, matching PivotBot.FilterInput. Must run LAST (after SpikeInputGuard
// and VoidInputGuard) because guards can emit their own jumps, moves, and spike-clearing swings.
// Backed by InputScheduler so proposers/executors can check exact legality ahead of time and so
// press timestamps persist across respawns without violating the 5-frame rate cap.
public sealed class HumanRateCapGuard : IInputGuard
{
    public string Name => nameof(HumanRateCapGuard);

    public InputScheduler Scheduler { get; }

    public int MinSpacingFrames
    {
        get => Scheduler.MinSpacingFrames;
        set => Scheduler.MinSpacingFrames = value;
    }

    public int Suppressed { get; private set; }

    public HumanRateCapGuard(InputScheduler scheduler = null)
    {
        Scheduler = scheduler ?? new InputScheduler();
    }

    public void Apply(BotContext ctx, ref PlayerInput input)
    {
        Suppressed += Scheduler.EnforceAndCommit(ref input, ctx.View.Frame);
    }

    // Intentionally preserves Scheduler timestamps across respawns to prevent 5f spacing violations.
    public void Reset() { }
}
