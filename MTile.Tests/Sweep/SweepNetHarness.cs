using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using MTile.Net;

namespace MTile.Tests.Sweep;

// Adversarial two-peer link for RollbackSession: seeded latency + jitter (=> reordering),
// independent loss, burst loss, DUPLICATION (a packet delivered 2-3 times at different
// times), and scheduled BLACKOUTS (a direction drops everything for a window of ticks).
// Every packet goes through InputCodec. Unlike MTile.Tests.Sim.NetHarness the driver can
// also freeze one peer's stepping (a peer whose host hitched), and it exposes the
// sessions' private queues for the unbounded-growth checks.
public sealed class SweepNetLink
{
    public int Latency = 3, Jitter = 0;
    public double Loss, BurstStart, Dup;
    public int BurstLen;
    public readonly List<(long From, long To)> Blackouts = new();
    // Optional per-packet rewrite after decode (for injecting a malformed field).
    public Func<InputPacket, InputPacket> Rewrite;

    private readonly Random _rng;
    private readonly List<(long Due, InputPacket P)> _q = new();
    private int _burstLeft;
    public int Sent, Dropped, Duplicated;

    public SweepNetLink(int seed) { _rng = new Random(seed); }

    public void Send(long now, in InputPacket p)
    {
        Sent++;
        foreach (var (from, to) in Blackouts) if (now >= from && now < to) { Dropped++; return; }
        if (_burstLeft > 0) { _burstLeft--; Dropped++; return; }
        if (BurstLen > 0 && _rng.NextDouble() < BurstStart) { _burstLeft = BurstLen - 1; Dropped++; return; }
        if (_rng.NextDouble() < Loss) { Dropped++; return; }
        if (!InputCodec.TryDecode(InputCodec.Encode(p), out var wire)) throw new InvalidOperationException("codec rejected its own packet");
        if (Rewrite != null) wire = Rewrite(wire);
        int copies = 1;
        if (Dup > 0 && _rng.NextDouble() < Dup) { copies = 2 + _rng.Next(2); Duplicated += copies - 1; }
        for (int c = 0; c < copies; c++)
        {
            int lat = Math.Max(0, Latency + _rng.Next(-Jitter, Jitter + 1) + c * _rng.Next(0, 20));
            _q.Add((now + lat, wire));
        }
    }

    public void DeliverDue(long now, RollbackSession to)
    {
        for (int i = 0; i < _q.Count; i++)
            if (_q[i].Due <= now) { to.Receive(_q[i].P); _q.RemoveAt(i); i--; }
    }
    public void DeliverAll(RollbackSession to) { foreach (var (_, p) in _q) to.Receive(p); _q.Clear(); }
    public bool Idle => _q.Count == 0;
}

public sealed class SweepNetDriver
{
    public readonly RollbackSession A, B;
    public readonly SweepNetLink AB, BA;
    public long Tick;
    public readonly List<(int Peer, int Frame, ulong Ours, ulong Theirs)> Desyncs = new();
    public int MaxPendingClaimsA, MaxPendingClaimsB, MaxInboxA, MaxInboxB;
    // Ticks during which a peer does not step (host hitch); it still receives.
    public readonly List<(long From, long To)> FreezeA = new(), FreezeB = new();

    public SweepNetDriver(Func<Simulation> build, Func<int, PlayerInput> scriptA, Func<int, PlayerInput> scriptB, SweepNetLink ab, SweepNetLink ba)
    {
        AB = ab; BA = ba;
        A = new RollbackSession(build(), 0, scriptA, p => AB.Send(Tick, p));
        B = new RollbackSession(build(), 1, scriptB, p => BA.Send(Tick, p));
        A.OnDesync = (f, o, t) => Desyncs.Add((0, f, o, t));
        B.OnDesync = (f, o, t) => Desyncs.Add((1, f, o, t));
    }

    private static bool In(List<(long From, long To)> w, long t) { foreach (var (a, b) in w) if (t >= a && t < b) return true; return false; }

    public void RunTo(int n, Action onTick = null)
    {
        int guard = 0, max = Math.Max(4000, n * 80);
        while ((A.Frame < n || B.Frame < n) && guard++ < max)
        {
            BA.DeliverDue(Tick, A);
            AB.DeliverDue(Tick, B);
            if (!In(FreezeA, Tick)) { if (A.Frame < n) A.TryStep(); else A.ProcessInbox(); }
            if (!In(FreezeB, Tick)) { if (B.Frame < n) B.TryStep(); else B.ProcessInbox(); }
            Sample();
            onTick?.Invoke();
            Tick++;
        }
        // Flush.
        guard = 0;
        do
        {
            BA.DeliverAll(A); AB.DeliverAll(B);
            A.ProcessInbox(); B.ProcessInbox();
            Sample();
            onTick?.Invoke();
        } while ((!AB.Idle || !BA.Idle || !A.InboxEmpty || !B.InboxEmpty) && guard++ < 10000);
    }

    private void Sample()
    {
        MaxPendingClaimsA = Math.Max(MaxPendingClaimsA, Count(A, "_pendingClaims"));
        MaxPendingClaimsB = Math.Max(MaxPendingClaimsB, Count(B, "_pendingClaims"));
        MaxInboxA = Math.Max(MaxInboxA, Count(A, "_inbox"));
        MaxInboxB = Math.Max(MaxInboxB, Count(B, "_inbox"));
    }

    public static int Count(RollbackSession s, string field)
        => ((ICollection)typeof(RollbackSession).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(s)!).Count;

    public string Stats() =>
        $"A frame {A.Frame} confirmed {A.ConfirmedThrough} verified {A.LastVerifiedFrame} rollbacks {A.RollbackCount} worst {A.WorstRollbackDepth} stalls {A.StallCount} missed {A.MissedRollbacks} desync {A.DesyncCount} | " +
        $"B frame {B.Frame} confirmed {B.ConfirmedThrough} verified {B.LastVerifiedFrame} rollbacks {B.RollbackCount} worst {B.WorstRollbackDepth} stalls {B.StallCount} missed {B.MissedRollbacks} desync {B.DesyncCount} | " +
        $"AB sent {AB.Sent} dropped {AB.Dropped} dup {AB.Duplicated}; BA sent {BA.Sent} dropped {BA.Dropped} dup {BA.Duplicated} | " +
        $"max pending claims A {MaxPendingClaimsA} B {MaxPendingClaimsB}, max inbox A {MaxInboxA} B {MaxInboxB}";

    // Offline ground truth for a session run: step f consumes input sampled at f - delay.
    public static Simulation Offline(Func<Simulation> build, Func<int, PlayerInput> a, Func<int, PlayerInput> b, int frames)
    {
        const int d = RollbackSession.InputFrameDelay;
        var sim = build();
        for (int f = 0; f < frames; f++) sim.Step(f < d ? default : a(f - d), f < d ? default : b(f - d));
        return sim;
    }
}
