using System;
using System.Linq;
using System.Text;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Scratch: a per-half-second trace of one bout (positions, HP, active maneuvers).
// TRACE_A / TRACE_B roster names, TRACE_ARENA, TRACE_SEED, TRACE_OUT file.
public class ZzzVanguardTrace(ITestOutputHelper output)
{
    [Fact]
    public void Trace()
    {
        ZzzRosterEval.LoadShippedConfigs();
        string E(string k, string d) => Environment.GetEnvironmentVariable(k) ?? d;
        string an = E("TRACE_A", "Rampart"), bn = E("TRACE_B", "Rampart"), arena = E("TRACE_ARENA", "plain_close");
        int seed = int.Parse(E("TRACE_SEED", "1"));
        var sim = ZzzRosterEval.Build(arena);
        var a = ZzzRosterEval.Roster.First(r => r.Name == an).Bot(-1, seed * 2 + 1);
        var b = ZzzRosterEval.Roster.First(r => r.Name == bn).Bot(0, seed * 2 + 2);
        var pa = sim.Player; var pb = sim.SecondaryPlayers[0].Player;
        var sb = new StringBuilder();
        string Act(IRemoteInputSource s) => s switch
        {
            RampartBot r => r.Active?.Name ?? "-",
            VanguardBot v => v.Active?.Name ?? "-",
            ApexBot x => x.Active?.Name ?? "-",
            BulldogBot d => d.Active?.Name ?? "-",
            _ => "?",
        };
        float ha = pa.Health, hb = pb.Health;
        for (int f = 0; f < 3600; f++)
        {
            var ia = a.Poll(sim, f); var ib = b.Poll(sim, f);
            sim.Step(ia, ib);
            bool hit = pa.Health < ha - 0.01f || pb.Health < hb - 0.01f;
            if (f % 30 == 0 || hit)
                sb.AppendLine($"{f,4} A x{pa.Body.Position.X,7:F0} y{pa.Body.Position.Y,5:F0} hp{pa.Health,5:F2} {pa.CurrentActionName,-18} [{Act(a),-22}] | B x{pb.Body.Position.X,7:F0} y{pb.Body.Position.Y,5:F0} hp{pb.Health,5:F2} {pb.CurrentActionName,-18} [{Act(b),-22}]{(hit ? $"  HIT dA{pa.Health - ha:F2} dB{pb.Health - hb:F2}" : "")}");
            ha = pa.Health; hb = pb.Health;
            if (f % 150 == 0)
            {
                var pl = sim.Entities.OfType<PlantEntity>().Where(p => !p.IsDead).Select(p => $"{p.Seed}@{p.Body.Position.X:F0} own{(p.Owner == pa.Id ? "A" : "B")} g{p.Growth:F0} hp{p.Health:F1}{(p.Dormant ? " dormant" : "")}");
                sb.AppendLine($"     plants: {string.Join("; ", pl)}  thornsA/B {sim.Chunks.Thorns.CellsOf((byte)pa.Team)}/{sim.Chunks.Thorns.CellsOf((byte)pb.Team)} metersA {pa.Abilities.Meters.BuildMove:F0}/{pa.Abilities.Meters.Build:F0}");
            }
        }
        foreach (var (n, s) in new[] { (an, a), (bn, b) })
        {
            if (s is RampartBot r) sb.AppendLine($"{n} dealt: {string.Join(", ", r.Dealt.Select(k => $"{k.Key} {k.Value:F1}"))}\n{n} taken: {string.Join(", ", r.Taken.Select(k => $"{k.Key} {k.Value:F1}"))}\n{n} starts: {string.Join(", ", r.Starts.Select(k => $"{k.Key} {k.Value}"))}");
            if (s is VanguardBot v) sb.AppendLine($"{n} dealt: {string.Join(", ", v.Dealt.Select(k => $"{k.Key} {k.Value:F1}"))}\n{n} taken: {string.Join(", ", v.Taken.Select(k => $"{k.Key} {k.Value:F1}"))}\n{n} starts: {string.Join(", ", v.Starts.Select(k => $"{k.Key} {k.Value}"))}");
            if (s is ApexBot x) sb.AppendLine($"{n} dealt: {string.Join(", ", x.Dealt.Select(k => $"{k.Key} {k.Value:F1}"))}\n{n} taken: {string.Join(", ", x.Taken.Select(k => $"{k.Key} {k.Value:F1}"))}\n{n} starts: {string.Join(", ", x.Starts.Select(k => $"{k.Key} {k.Value}"))}");
        }
        string path = Environment.GetEnvironmentVariable("TRACE_OUT");
        if (path != null) System.IO.File.WriteAllText(path, sb.ToString());
        output.WriteLine(sb.ToString());
    }
}
