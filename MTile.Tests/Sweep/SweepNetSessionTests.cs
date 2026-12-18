using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MTile.Net;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// RollbackSession under adversarial links (SweepNetHarness): duplication, heavy reordering,
// burst loss, blackouts and host hitches, on real stages with entities, plants and match
// rules. Ground truth is an offline Simulation fed the same inputs with the session's input
// delay; both peers must end bit-identical to it (Checksum AND the wider DeepHash), with no
// desync report and no uncorrectable misprediction, and the session's queues must stay bounded.
[Collection("SweepSim")]
public class SweepNetSessionTests(ITestOutputHelper output) : IDisposable
{
    public void Dispose() => ZzzRosterEval.RestoreDefaultConfigs();

    private static Func<Simulation> Builder(string stage) => () => SweepFuzzHarness.Build(stage);

    private static (Func<int, PlayerInput> A, Func<int, PlayerInput> B) Scripts(string stage, int seed, int frames)
    {
        var run = SweepFuzzHarness.Record(stage, seed, frames);
        return (f => f >= 0 && f < run.P1.Length ? run.P1[f] : default, f => f >= 0 && f < run.P2.Length ? run.P2[f] : default);
    }

    public static IEnumerable<object[]> Links() => new[]
    {
        new object[] { "dup+reorder" },
        new object[] { "burst" },
        new object[] { "blackout3s" },
        new object[] { "oneway12s" },
        new object[] { "hitchA" },
    };

    private static (SweepNetLink AB, SweepNetLink BA) MakeLink(string name, int seed)
    {
        var ab = new SweepNetLink(seed * 31 + 1); var ba = new SweepNetLink(seed * 31 + 2);
        switch (name)
        {
            case "dup+reorder":
                foreach (var l in new[] { ab, ba }) { l.Latency = 6; l.Jitter = 6; l.Loss = 0.1; l.Dup = 0.3; }
                break;
            case "burst":
                foreach (var l in new[] { ab, ba }) { l.Latency = 4; l.Jitter = 2; l.BurstStart = 0.05; l.BurstLen = 12; }
                break;
            case "blackout3s":
                foreach (var l in new[] { ab, ba }) { l.Latency = 4; l.Jitter = 1; l.Blackouts.Add((300, 480)); }
                break;
            case "oneway12s":
                ab.Latency = ba.Latency = 3; ab.Blackouts.Add((200, 200 + 720));   // past StallTimeoutSteps
                break;
            case "hitchA":
                ab.Latency = ba.Latency = 4; ab.Jitter = ba.Jitter = 2;
                break;
        }
        return (ab, ba);
    }

    [Theory]
    [MemberData(nameof(Links))]
    public void SweepNet_AdversarialLink_PeersMatchTheOfflineRun(string linkName)
    {
        ZzzRosterEval.LoadShippedConfigs();
        var bad = new List<string>();
        foreach (var (stage, seed) in new[] { ("island", 1), ("garden", 2), ("arena", 3) })
        {
            const int frames = 1200;
            var (sa, sb) = Scripts(stage, seed, frames);
            var (ab, ba) = MakeLink(linkName, seed);
            var d = new SweepNetDriver(Builder(stage), sa, sb, ab, ba);
            if (linkName == "hitchA") d.FreezeA.Add((400, 520));
            int timeouts = 0;
            d.A.OnStallTimeout = _ => timeouts++; d.B.OnStallTimeout = _ => timeouts++;
            // A quiet tail: a peer that reaches the target stops stepping and so stops sending
            // (a harness limit, not a protocol one), so a burst over its last packets would
            // strand the other peer. The tail gives the link 2 s to heal before the stop.
            int total = frames + 120;
            d.RunTo(total);
            var off = SweepNetDriver.Offline(Builder(stage), sa, sb, total);
            ulong want = off.Checksum(), wantDeep = SweepFuzzHarness.DeepHash(off);
            bool aOk = d.A.Sim.Checksum() == want && SweepFuzzHarness.DeepHash(d.A.Sim) == wantDeep;
            bool bOk = d.B.Sim.Checksum() == want && SweepFuzzHarness.DeepHash(d.B.Sim) == wantDeep;
            string line = $"{stage}/{seed} on {linkName}: A ok {aOk} B ok {bOk}, stall timeouts {timeouts}; {d.Stats()}";
            output.WriteLine(line);
            if (!aOk || !bOk || d.Desyncs.Count > 0 || d.A.MissedRollbacks + d.B.MissedRollbacks > 0
                || d.MaxPendingClaimsA > 4 * RollbackSession.BufferLen || d.MaxPendingClaimsB > 4 * RollbackSession.BufferLen)
                bad.Add(line + (d.Desyncs.Count > 0 ? $" first desync {d.Desyncs[0]}" : ""));
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // A desync the guard must see: peer B's sim is built 0.5 px off on P1. (Regression: the
    // guard is live through duplication + reordering.)
    [Fact]
    public void SweepNet_DesyncGuard_FiresUnderDuplicationAndReorder()
    {
        var (ab, ba) = MakeLink("dup+reorder", 9);
        bool first = true;
        Simulation Build()
        {
            var s = SweepFuzzHarness.Build("duel_hall");
            if (!first) s.Player.Body.Position += new Vector2(0.5f, 0f);
            first = false;
            return s;
        }
        var d = new SweepNetDriver(Build, _ => default, _ => default, ab, ba);
        d.RunTo(240);
        output.WriteLine(d.Stats());
        Assert.True(d.Desyncs.Count > 0, "a 0.5 px divergence was never reported");
    }

    // A NaN cursor (Camera.ScreenToWorld inverts a singular matrix when Zoom is 0; reachability
    // is not verified) must still play out identically on both peers. InputCompare.Equal uses
    // Vector2 ==, so NaN != NaN: every arrival of a NaN-bearing frame reads as a misprediction,
    // even for frames already confirmed. RollbackSession only re-snapshots replayed frames
    // above _confirmedThrough (RollbackSession.cs:179), so a rollback that lands on a confirmed
    // frame restores the snapshot taken on the MISpredicted timeline.
    [Fact]
    public void SweepNet_NaNCursor_PeersStillMatchTheOfflineRun()
    {
        ZzzRosterEval.LoadShippedConfigs();
        const string stage = "duel_hall";
        const int frames = 600;
        var (sa, sb0) = Scripts(stage, 4, frames);
        // P2 points the cursor at NaN for frames 100-299 (every other 7-frame block), the rest
        // of its input as recorded.
        PlayerInput Sb(int f)
        {
            var i = sb0(f);
            if (f >= 100 && f < 300 && (f / 7) % 2 == 0) { i.MouseWorldPosition = new Vector2(float.NaN, float.NaN); i.MouseGesturePosition = i.MouseWorldPosition; }
            return i;
        }
        var ab = new SweepNetLink(1) { Latency = 5, Jitter = 2 };
        var ba = new SweepNetLink(2) { Latency = 5, Jitter = 2 };
        var d = new SweepNetDriver(Builder(stage), sa, Sb, ab, ba);
        d.RunTo(frames);
        var off = SweepNetDriver.Offline(Builder(stage), sa, Sb, frames);
        ulong want = off.Checksum();
        output.WriteLine($"offline {want:x16} A {d.A.Sim.Checksum():x16} B {d.B.Sim.Checksum():x16}");
        output.WriteLine(d.Stats());
        output.WriteLine($"desyncs: {string.Join(", ", d.Desyncs.Take(5))}");
        Assert.True(d.A.Sim.Checksum() == want && d.B.Sim.Checksum() == want && d.Desyncs.Count == 0,
            $"NaN cursor forks the peers: offline {want:x16}, A {d.A.Sim.Checksum():x16}, B {d.B.Sim.Checksum():x16}, desyncs {d.Desyncs.Count}; {d.Stats()}");
    }

    // Root cause of the above, minimal: the misprediction test is not reflexive.
    [Fact]
    public void SweepNet_InputCompare_IsReflexiveForEveryInput()
    {
        var nan = new PlayerInput { MouseWorldPosition = new Vector2(float.NaN, 0f) };
        Assert.True(InputCompare.Equal(nan, nan), "InputCompare.Equal(x, x) is false when the cursor holds a NaN (Vector2 == is IEEE ==)");
    }

    // Every PlayerInput field except the screen MousePosition must (a) survive InputCodec bit
    // for bit and (b) be seen by InputCompare.Equal. Fields found by reflection, so a field
    // added to PlayerInput without codec/compare support fails here.
    [Fact]
    public void SweepNet_EveryInputField_RoundTripsAndIsCompared()
    {
        var bad = new List<string>();
        foreach (var f in typeof(PlayerInput).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (f.Name == nameof(PlayerInput.MousePosition)) continue;
            object box = new PlayerInput { MouseWorldPosition = new Vector2(3f, 4f) };
            object baseline = box;
            if (f.FieldType == typeof(bool)) f.SetValue(box, true);
            else if (f.FieldType == typeof(Vector2)) f.SetValue(box, new Vector2(-7.25f, 1e30f));
            else if (f.FieldType == typeof(Vector2?)) f.SetValue(box, (Vector2?)new Vector2(11.5f, -2f));
            else { bad.Add($"{f.Name}: unhandled type {f.FieldType}"); continue; }
            var p = (PlayerInput)box;
            var pkt = new InputPacket { FirstFrame = 5, Inputs = new[] { p }, ChecksumFrame = -1 };
            Assert.True(InputCodec.TryDecode(InputCodec.Encode(pkt), out var back));
            var q = back.Inputs[0];
            if (!InputCompare.Equal(p, q)) bad.Add($"{f.Name}: lost by the codec");
            if (InputCompare.Equal(p, (PlayerInput)new PlayerInput { MouseWorldPosition = new Vector2(3f, 4f) }) && f.Name != "_mouseGesture")
                bad.Add($"{f.Name}: ignored by InputCompare.Equal");
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    // All 2^16 button combinations and extreme cursor values, bit-exact through the codec.
    [Fact]
    public void SweepNet_InputCodec_RoundTripsEveryButtonComboAndExtremeFloat()
    {
        float[] xs = { 0f, -0f, float.Epsilon, -float.Epsilon, float.MaxValue, float.MinValue, float.PositiveInfinity,
                       float.NegativeInfinity, float.NaN, BitConverter.Int32BitsToSingle(0x7FC12345), 1e-38f, 123456.789f };
        var inputs = new List<PlayerInput>();
        string[] buttons = { "Left", "Right", "Up", "Down", "LeftClick", "RightClick", "Space", "Shift", "F", "P", "Num1", "Num2", "Num3", "Num4", "R", "Num5" };
        var fields = buttons.Select(n => typeof(PlayerInput).GetField(n)!).ToArray();
        for (int m = 0; m < 1 << 16; m++)
        {
            object box = new PlayerInput();
            for (int b = 0; b < 16; b++) fields[b].SetValue(box, (m & (1 << b)) != 0);
            var p = (PlayerInput)box;
            float x = xs[m % xs.Length], y = xs[(m / xs.Length) % xs.Length];
            p.MouseWorldPosition = new Vector2(x, y);
            p.MouseGesturePosition = new Vector2(y, x);
            inputs.Add(p);
        }
        int bad = 0; string first = null;
        for (int i = 0; i < inputs.Count; i += 60)
        {
            var chunk = inputs.Skip(i).Take(60).ToArray();
            var pkt = new InputPacket { Player = 1, FirstFrame = int.MaxValue - 100, Inputs = chunk, ChecksumFrame = int.MinValue, Checksum = ulong.MaxValue, AckThrough = -1 };
            Assert.True(InputCodec.TryDecode(InputCodec.Encode(pkt), out var back));
            Assert.Equal(pkt.FirstFrame, back.FirstFrame); Assert.Equal(pkt.ChecksumFrame, back.ChecksumFrame);
            Assert.Equal(pkt.Checksum, back.Checksum); Assert.Equal(pkt.AckThrough, back.AckThrough); Assert.Equal(1, back.Player);
            for (int k = 0; k < chunk.Length; k++)
            {
                var a = chunk[k]; var c = back.Inputs[k];
                bool same = fields.All(f => (bool)f.GetValue(a)! == (bool)f.GetValue(c)!)
                    && Bits(a.MouseWorldPosition) == Bits(c.MouseWorldPosition) && Bits(a.MouseGesturePosition) == Bits(c.MouseGesturePosition);
                if (!same) { bad++; first ??= $"input {i + k}"; }
            }
        }
        Assert.True(bad == 0, $"{bad} inputs changed through the codec, first {first}");
    }

    private static (int, int) Bits(Vector2 v) => (BitConverter.SingleToInt32Bits(v.X), BitConverter.SingleToInt32Bits(v.Y));

    // The desync guard fingerprints only body pose/velocity, HP, entity pose/HP, two counters,
    // terrain and match score (Simulation.Checksum, Simulation.cs:873-932). Probe: a one-field
    // divergence in a player's FSM-side state stays invisible to it until it moves a body or a
    // tile. Prints how long. Passes; see SC finding for the classification.
    [Fact]
    public void SweepNet_Probe_ChecksumBlindSpots()
    {
        var mutations = new (string Name, Action<Simulation> Apply)[]
        {
            ("P1 ActiveBlockType Stone->Sand", s => s.Player.ActiveBlockType = s.Player.ActiveBlockType == TileType.Sand ? TileType.Stone : TileType.Sand),
            ("P1 SeedBarActive toggled",      s => typeof(PlayerCharacter).GetField("_seedBarActive", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(s.Player, !s.Player.SeedBarActive)),
            ("P2 Facing flipped",             s => s.SecondaryPlayers[0].Player.Abilities.Facing = -s.SecondaryPlayers[0].Player.Abilities.Facing),
            ("P1 build meter emptied",        s => s.Player.Abilities.Meters.Build = 0f),
        };
        foreach (var (name, apply) in mutations)
        {
            var a = SweepFuzzHarness.Build("duel_hall"); var b = SweepFuzzHarness.Build("duel_hall");
            for (int f = 0; f < 60; f++) { a.Step(default, default); b.Step(default, default); }
            try { apply(b); } catch (Exception ex) { output.WriteLine($"{name}: could not apply ({ex.Message})"); continue; }
            int deepAt = -1, sumAt = -1;
            for (int f = 0; f < 600; f++)
            {
                a.Step(default, default); b.Step(default, default);
                if (deepAt < 0 && SweepFuzzHarness.DeepHash(a) != SweepFuzzHarness.DeepHash(b)) deepAt = f;
                if (sumAt < 0 && a.Checksum() != b.Checksum()) sumAt = f;
            }
            output.WriteLine($"{name}: deep hash differs from frame {deepAt}, Checksum differs from frame {(sumAt < 0 ? "never (600 frames)" : sumAt.ToString())}");
        }
    }
}
