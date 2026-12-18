using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Building into a body (TERRAIN_FINDINGS.md). The rule under test is the one
// PhysicsWorld.cs:100-111 states: a block that grew into a body "is the thing that has no
// right to be there, so it loses" — a build may push, pin or crush a body, but a body must
// never end up sustained inside committed Solid terrain because of a build (universal
// no-burial invariant). A seeded search: a lone player standing or crouched on a stone
// floor or in a pit, and a burst of foreign build requests (TryRequestTile with the
// opponent's owner id, Place source, exactly what BlockPlaceAction calls) into a box of
// cells around and inside its body, all at once or staggered. Then neutral input; fail if
// the centre sits in a Solid cell for 30+ consecutive frames.
public class SweepTerrainEntombTests
{
    private readonly ITestOutputHelper _out;
    public SweepTerrainEntombTests(ITestOutputHelper o) { _out = o; }

    private static int Env(string k, int d) => int.TryParse(Environment.GetEnvironmentVariable(k), out var v) ? v : d;

    public sealed record Case(int Seed, int PitW, int PitD, bool Crouch, TileType Type, int Stagger, (int dx, int dy)[] Cells)
    {
        public override string ToString()
            => $"seed={Seed} pit={PitW}x{PitD} crouch={Crouch} type={Type} stagger={Stagger} cells=[{string.Join(" ", Cells.Select(c => $"{c.dx},{c.dy}"))}]";
    }

    public static Case MakeCase(int seed)
    {
        var r = new Random(seed);
        int[] pits = { 0, 0, 2, 3, 4 };
        int pw = pits[r.Next(pits.Length)];
        int pd = pw == 0 ? 0 : r.Next(2, 5);
        var type = new[] { TileType.Stone, TileType.Dirt, TileType.Foam, TileType.Sand }[r.Next(4)];
        int n = r.Next(1, 10);
        var cells = new List<(int, int)>();
        for (int i = 0; i < n; i++)
        {
            var c = (r.Next(-2, 3), r.Next(-3, 2));   // relative to the body's centre cell
            if (!cells.Contains(c)) cells.Add(c);
        }
        // Lowest cells first, so a request lower down supports (as a sprout neighbour) the
        // ones above it, the way a player builds a column up from the floor.
        bool crouch = r.Next(2) == 0;
        int feet = crouch ? 0 : 1;   // the floor-adjacent row relative to the centre cell
        cells.Add((r.Next(-2, 3), feet));
        cells = cells.Distinct().OrderByDescending(c => c.Item2).ThenBy(c => Math.Abs(c.Item1)).ToList();
        return new Case(seed, pw, pd, crouch, type, r.Next(3) == 0 ? r.Next(1, 8) : 0, cells.ToArray());
    }

    // Runs one case. Returns (worst consecutive frames with the centre in Solid, log).
    public static (int run, string log) Run(Case c, bool verbose = false)
    {
        var floor = SweepTerrainRig.Floor(c.PitW, c.PitD);
        float spawnY = (SweepTerrainRig.FloorRow + c.PitD) * SweepTerrainRig.Ts - 14f;
        var rig = SweepTerrainRig.One(new Vector2(SweepTerrainRig.MidX, spawnY), floor, 40);
        var sim = rig.Sim; var p = rig.P0;
        var input = new PlayerInput { MouseWorldPosition = p.Body.Position, Down = c.Crouch };
        for (int i = 0; i < 20; i++) sim.Step(input);
        var (bx, by) = SweepTerrainRig.CellOf(p.Body.Position);
        var log = new StringBuilder();
        log.AppendLine($"{c}  body centre cell {bx},{by} pos {p.Body.Position} state {p.CurrentStateName}");
        log.AppendLine("before:\n" + rig.Dump(p.Body.Position));
        int idx = 0, run = 0, worst = 0, worstAt = -1;
        string worstDump = null;
        for (int f = 0; f < 300; f++)
        {
            // Place: everything on frame 0, or one cell every `Stagger` frames.
            while (idx < c.Cells.Length && (c.Stagger == 0 || f >= idx * c.Stagger))
            {
                var (dx, dy) = c.Cells[idx++];
                sim.Chunks.TryRequestTile(bx + dx, by + dy, c.Type, owner: BlockOwnership.Player2, source: SproutSource.Place);
                if (c.Stagger != 0) break;
            }
            sim.Step(f < 200 ? input : new PlayerInput { MouseWorldPosition = p.Body.Position });
            if (SweepTerrainRig.CentreInSolid(sim.Chunks, p)) { run++; if (run > worst) { worst = run; worstAt = f; worstDump = rig.Dump(p.Body.Position); } }
            else run = 0;
        }
        if (worst > 0) log.AppendLine($"centre in Solid for {worst} consecutive frames (ending frame {worstAt}):\n{worstDump}");
        log.AppendLine($"after: pos {p.Body.Position} state {p.CurrentStateName} hp {p.Health:F2}\n{rig.Dump(p.Body.Position)}");
        return (worst, log.ToString());
    }

    [Fact]
    public void SweepTerrainEntomb_Search_ForeignBuildsNeverBuryABody()
    {
        int n = Env("SWEEP_TERRAIN_ENTOMB_CASES", 120);
        var bad = new List<(Case c, int run, string log)>();
        for (int s = 1; s <= n; s++)
        {
            var c = MakeCase(s);
            var (run, log) = Run(c);
            if (run >= 30) bad.Add((c, run, log));
        }
        foreach (var b in bad.Take(4)) _out.WriteLine(b.log);
        _out.WriteLine($"{bad.Count}/{n} cases buried the body: " + string.Join("; ", bad.Select(b => $"{b.c.Seed}({b.run}f)")));
        Assert.True(bad.Count == 0, $"{bad.Count}/{n} cases left the body's centre in Solid 30+ frames: "
                                    + string.Join("; ", bad.Select(b => $"{b.c}({b.run}f)")));
    }

    // Prints a few cases end to end (passes): evidence the search really builds into the body.
    [Fact]
    public void SweepTerrainEntomb_Probe_PrintSampleCases()
    {
        foreach (int s in new[] { 1, 2, 3, 7 })
        {
            var (run, log) = Run(MakeCase(s));
            _out.WriteLine(log);
        }
    }
}
