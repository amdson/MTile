using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Seeded structured-random breadth over composed terrain pieces (SweepMovePieces glued
// side by side, bottoms aligned): a legs channel (walk/reverse/jump at random frames/
// up/down/dash/mash), a sparse hands channel (click, stab, guard, place under feet,
// paint), and terrain edits near the body (break a solid cell, sprout a cell). Universal
// per-frame checks; a neutral tail at the end must settle. Prints state + transition
// coverage and the unreached registered states. Every failing seed is replayable:
// SWEEP_MOVE_SEED=<n> runs one seed with a full trace.
public class SweepMoveFuzzTests(ITestOutputHelper output)
{
    internal static string Compose(Random r, out string[] names)
    {
        var keys = SweepMovePieces.All.Keys.Where(k => k != "water").ToList();
        int n = r.Next(2, 5);
        names = Enumerable.Range(0, n).Select(_ => keys[r.Next(keys.Count)]).ToArray();
        var parts = names.Select(k => SweepMoveRig.Parse(SweepMovePieces.All[k])
            .Skip(SweepMoveRig.Top).Take(SweepMoveRig.Parse(SweepMovePieces.All[k]).Length - SweepMoveRig.Top - SweepMoveRig.Pad)
            .Select(row => row.Substring(SweepMoveRig.OffX, row.Length - 2 * SweepMoveRig.OffX)).ToArray()).ToList();
        int h = parts.Max(p => p.Length);
        var rows = new string[h];
        for (int y = 0; y < h; y++)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                int w = p[0].Length, off = h - p.Length;
                string line = y < off ? new string('.', w) : p[y - off];
                if (i > 0) line = line.Replace('P', '.').Replace('p', '.');
                sb.Append(line);
            }
            rows[y] = sb.ToString();
        }
        return string.Join("\n", rows);
    }

    internal sealed class Driver
    {
        private readonly Random _r;
        private int _legsLeft, _handsLeft, _t, _ht, _kind, _hkind, _dir, _jumpAt, _period;
        public Driver(int seed) { _r = new Random(seed * 7919 + 13); }

        public PlayerInput Next(SweepMoveRig rig, StringBuilder events)
        {
            if (_legsLeft-- <= 0) { _kind = _r.Next(9); _legsLeft = _r.Next(8, 90); _t = 0; _dir = _r.Next(2) == 0 ? 1 : -1; _jumpAt = _r.Next(0, 30); _period = _r.Next(5, 30); }
            if (_handsLeft-- <= 0) { _hkind = _r.Next(10); _handsLeft = _r.Next(10, 60); _ht = 0; }
            _t++; _ht++;
            var p = new PlayerInput();
            bool R = _dir > 0, L = _dir < 0;
            switch (_kind)
            {
                case 0: break;                                                              // idle
                case 1: p.Right = R; p.Left = L; break;                                     // walk
                case 2: p.Right = R; p.Left = L; p.Space = _t >= _jumpAt && _t < _jumpAt + 3; break;   // walk + one jump
                case 3: p.Right = R; p.Left = L; p.Up = true; p.Space = _t % _period < 3; break;       // climb-ish
                case 4: p.Down = true; p.Right = R && _t % 2 == 0; p.Left = L && _t % 2 == 0; break;   // crouch shuffle
                case 5: p.Right = _t < _jumpAt ? R : L; p.Left = _t < _jumpAt ? L : R; p.Space = _t == _jumpAt; break;   // reverse
                case 6: p.Right = R; p.Left = L; p.Space = _t is >= 2 and < 5 || _t == _jumpAt + 8; p.Shift = _t == _jumpAt + 8 || _t == _jumpAt + 9; break;   // jump then dash
                case 7: p.Up = _t % _period < _period / 2; p.Right = R; p.Left = L; break;   // up taps into a wall
                case 8: p.Right = _r.Next(3) == 0; p.Left = _r.Next(4) == 0; p.Up = _r.Next(4) == 0; p.Down = _r.Next(6) == 0; p.Space = _r.Next(5) == 0; break;
            }
            switch (_hkind)
            {
                case 0: p.LeftClick = _ht < 3; p.MouseWorldPosition = new Vector2(30 * _dir, 0); break;
                case 1: p.LeftClick = _ht < 19; p.MouseWorldPosition = new Vector2(_dir * (_ht < 14 ? 10 : 10 + (_ht - 13) * 15), 0); break;
                case 2: p.Shift = _ht < 25; p.MouseWorldPosition = new Vector2(30 * _dir, 0); break;
                case 3: p.Shift = _ht < 4; p.RightClick = _ht is >= 1 and < 3; p.MouseWorldPosition = new Vector2(0, 14); break;   // place under feet
                case 4: p.RightClick = _ht < 20; p.MouseWorldPosition = new Vector2(16 * _dir, -8); break;
                case 5:
                    if (_ht == 1) Edit(rig, events, breakIt: true);
                    break;
                case 6:
                    if (_ht == 1) Edit(rig, events, breakIt: false);
                    break;
            }
            return p;
        }

        private void Edit(SweepMoveRig rig, StringBuilder events, bool breakIt)
        {
            var b = rig.P.Body.Position;
            int bc = (int)MathF.Floor(rig.WX(b.X) / SweepMoveRig.Ts) - SweepMoveRig.OffX, br = (int)MathF.Floor(b.Y / SweepMoveRig.Ts) - SweepMoveRig.OffY;
            for (int tries = 0; tries < 20; tries++)
            {
                int c = bc + _r.Next(-3, 4), r = br + _r.Next(-3, 4);
                int gx = rig.MX(c + SweepMoveRig.OffX), gy = r + SweepMoveRig.OffY;
                if (r < 0 || r >= rig.H - SweepMoveRig.OffY - SweepMoveRig.Pad) continue;
                bool solid = rig.Sim.Chunks.IsSolidCell(gx, gy);
                if (breakIt && solid && rig.Sim.Chunks.GetCellType(gx, gy) != TileType.Hardened)
                { rig.Break(c, r); events.Append($"f{rig.Frame}:break({c},{r}) "); return; }
                if (!breakIt && !solid && rig.Sprout(c, r)) { events.Append($"f{rig.Frame}:sprout({c},{r}) "); return; }
            }
        }
    }

    internal sealed class Outcome
    {
        public int Seed; public string Pieces; public List<SweepMoveRig.Violation> V; public string Still; public SweepMoveRig Rig; public string Events;
    }

    internal static Outcome RunSeed(int seed, int frames)
    {
        var r = new Random(seed);
        string piece = Compose(r, out var names);
        var rig = SweepMoveRig.Make(piece);
        var d = new Driver(seed);
        var ev = new StringBuilder();
        for (int f = 0; f < frames; f++) rig.Step(d.Next(rig, ev));
        for (int f = 0; f < 240; f++) rig.Step(new PlayerInput());
        return new Outcome
        {
            Seed = seed, Pieces = string.Join("+", names), Rig = rig, Events = ev.ToString(),
            V = SweepMoveRig.Check(rig.Trace),
            Still = SweepMoveRig.Stillness(rig.Trace, rig.Trace.Count - 60),
        };
    }

    [Fact]
    public void Fuzz()
    {
        int seeds = int.TryParse(Environment.GetEnvironmentVariable("SWEEP_MOVE_SEEDS"), out var s) ? s : 6;
        int frames = int.TryParse(Environment.GetEnvironmentVariable("SWEEP_MOVE_FRAMES"), out var fr) ? fr : 1200;
        int first = int.TryParse(Environment.GetEnvironmentVariable("SWEEP_MOVE_SEED"), out var one) ? one : -1;
        var sb = new StringBuilder();
        var states = new SortedDictionary<string, int>();
        var trans = new SortedDictionary<string, int>();
        int bad = 0;
        foreach (int seed in first >= 0 ? new[] { first } : Enumerable.Range(1, seeds))
        {
            var o = RunSeed(seed, frames);
            var t = o.Rig.Trace;
            for (int i = 0; i < t.Count; i++)
            {
                states[t[i].State] = states.GetValueOrDefault(t[i].State) + 1;
                if (i > 0 && t[i].State != t[i - 1].State) { var k = $"{t[i - 1].State}->{t[i].State}"; trans[k] = trans.GetValueOrDefault(k) + 1; }
            }
            var flags = o.V.GroupBy(v => v.Kind).Select(g => $"{g.Key}x{g.Count()}@f{g.First().Frame}").ToList();
            if (o.Still != null) flags.Add("still:" + o.Still);
            sb.AppendLine($"seed {seed,4} [{o.Pieces}] {(flags.Count == 0 ? "ok" : string.Join(" | ", flags))}");
            if (flags.Count > 0)
            {
                bad++;
                foreach (var v in o.V.Where(v => v.Kind != "teleport").Take(3)) sb.AppendLine("    " + v);
                foreach (var v in o.V.Where(v => v.Kind == "teleport").Take(2)) sb.AppendLine("    " + v);
                if (o.Still != null) sb.AppendLine("    tail: " + SweepMoveRig.Runs(t.Skip(t.Count - 60).ToList()) + " last " + t[^1]);
            }
            if (first >= 0)
            {
                sb.AppendLine(o.Rig.Ascii());
                sb.AppendLine("events: " + o.Events);
                int from = int.TryParse(Environment.GetEnvironmentVariable("SWEEP_MOVE_FROM"), out var a) ? a : 0;
                int to = int.TryParse(Environment.GetEnvironmentVariable("SWEEP_MOVE_TO"), out var b) ? b : t.Count;
                sb.AppendLine(SweepMoveRig.Dump(t, from, to));
            }
        }
        sb.AppendLine($"{bad} seeds flagged");
        sb.AppendLine("== states ==");
        foreach (var kv in states) sb.AppendLine($"  {kv.Key} {kv.Value}");
        var registered = new[] { "FallingState", "StunnedState", "TumbleState", "GrabbedState", "StandingState", "CrouchedState", "SwimmingState",
            "WaterJumpState", "TerrainCarriedState", "JumpingState", "RunningJumpState", "DoubleJumpingState", "WallSlidingState", "WallJumpingState",
            "CoveredJumpState", "StairClimbState", "ParkourState", "ArcJumpState", "MantleState", "DropdownState", "LedgeGrabState", "LedgePullState",
            "LedgeJumpState", "DashState", "ZTrunkSlideState", "ZTrunkJumpState", "WaterWallSlideState" };
        sb.AppendLine("unreached: " + string.Join(",", registered.Where(x => !states.ContainsKey(x))));
        sb.AppendLine("== transitions ==");
        foreach (var kv in trans) sb.AppendLine($"  {kv.Key} {kv.Value}");
        output.WriteLine(sb.ToString());
        var dir = Environment.GetEnvironmentVariable("SWEEP_MOVE_OUT");
        if (!string.IsNullOrEmpty(dir)) File.WriteAllText(Path.Combine(dir, first >= 0 ? $"fuzz_seed{first}.txt" : "fuzz.txt"), sb.ToString());
    }
}
