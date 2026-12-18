using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Two-player BUILD fuzz on a real Simulation (TERRAIN_FINDINGS.md). Each player gets
// seeded structured input drawn only from terrain verbs: paint strokes (slow and flicked),
// charge-in-ground + fast release (eruption), Shift+RMB place drags, RMB-then-LMB TNT,
// Shift+LMB peel + swipe, the double-RMB block charge, number-row material swaps
// (spikes included), F bar swaps, plus walking/jumping/crouching so bodies stand in the
// way of builds, and the odd LMB click so edits land in hitstop/hitstun. Checked:
//   * every frame: no orphaned per-tile state (SweepTerrainHarness.Orphans), meters in range,
//     no body centre in Solid for 30+ frames;
//   * determinism: a fresh sim fed the same inputs gives the same Checksum + terrain DeepState;
//   * rollback: Snapshot -> 1..12 frames of wrong input -> Restore -> true inputs must give
//     the same Checksum and terrain DeepState as the straight run on every frame.
// Env: SWEEP_TERRAIN_SIM_SEEDS (default 4), SWEEP_TERRAIN_SIM_FRAMES (default 1200).
public class SweepTerrainSimFuzzTests
{
    private readonly ITestOutputHelper _out;
    public SweepTerrainSimFuzzTests(ITestOutputHelper o) { _out = o; }

    private static int Env(string k, int d) => int.TryParse(Environment.GetEnvironmentVariable(k), out var v) ? v : d;
    private static int Seeds  => Env("SWEEP_TERRAIN_SIM_SEEDS", 4);
    private static int Frames => Env("SWEEP_TERRAIN_SIM_FRAMES", 1200);

    // ── input generator ─────────────────────────────────────────────────────────────
    private enum G { Idle, Walk, Jump, Crouch, Paint, Flick, ChargeErupt, Place, Tnt, Peel, BlockCharge, Material, Bar, Click }

    private sealed class Builder
    {
        private readonly Random _r;
        private G _g; private int _left, _t, _len;
        private Vector2 _a, _b; private int _dir; private int _key;
        public Builder(int seed) { _r = new Random(seed); }

        public PlayerInput Next(PlayerCharacter me, PlayerCharacter foe, ChunkMap m)
        {
            if (_left <= 0) Pick(me, foe);
            _left--; _t++;
            var p = me.Body.Position;
            var i = new PlayerInput { MouseWorldPosition = p + new Vector2(30f * _dir, 0f) };
            float u = _len <= 1 ? 1f : _t / (float)(_len - 1);
            switch (_g)
            {
                case G.Walk: i.Left = _dir < 0; i.Right = _dir > 0; break;
                case G.Jump: i.Space = _t < 12; i.Left = _dir < 0; i.Right = _dir > 0; break;
                case G.Crouch: i.Down = true; break;
                case G.Paint:
                case G.Flick:
                    i.RightClick = _t < _len - 1;
                    i.MouseWorldPosition = p + Vector2.Lerp(_a, _b, MathF.Min(1f, u * (_g == G.Flick ? 3f : 1f)));
                    break;
                case G.ChargeErupt:
                    // Bury the cursor in the floor, hold, then sweep out fast and let go.
                    i.RightClick = _t < _len - 1;
                    i.MouseWorldPosition = _t < _len - 8 ? p + new Vector2(10f * _dir, 26f)
                                                         : p + new Vector2(10f * _dir, 26f) + _b * ((_t - (_len - 8)) / 3f);
                    break;
                case G.Place:
                    i.Shift = true; i.RightClick = _t < _len - 1;
                    i.MouseWorldPosition = p + Vector2.Lerp(_a, _b, u);
                    break;
                case G.Tnt:
                    i.RightClick = true; i.LeftClick = _t >= 3 && _t < _len - 2;
                    i.MouseWorldPosition = p + _a;
                    break;
                case G.Peel:
                    i.Shift = true; i.LeftClick = _t < _len - 1;
                    i.MouseWorldPosition = p + Vector2.Lerp(_a, _a + _b, MathF.Max(0f, u * 2f - 1f));
                    break;
                case G.BlockCharge:
                    // two short RMB clicks on a cell in the floor
                    i.RightClick = _t is 0 or 1 or 2 or 6 or 7 or 8;
                    i.MouseWorldPosition = p + new Vector2(8f * _dir, 24f);
                    break;
                case G.Material:
                    i.Num1 = _key == 1 && _t == 0; i.Num2 = _key == 2 && _t == 0; i.Num3 = _key == 3 && _t == 0;
                    i.Num4 = _key == 4 && _t == 0; i.Num5 = _key == 5 && _t == 0;
                    i.RightClick = _r.Next(3) == 0;   // sometimes mid-hold
                    break;
                case G.Bar: i.F = _t == 0; i.RightClick = _t > 1 && _t < _len - 1; i.MouseWorldPosition = p + _a; break;
                case G.Click: i.LeftClick = _t % 8 < 2; i.MouseWorldPosition = foe != null ? foe.Body.Position : p + new Vector2(30f * _dir, 0f); break;
            }
            return i;
        }

        private void Pick(PlayerCharacter me, PlayerCharacter foe)
        {
            _t = 0;
            _dir = _r.Next(2) == 0 ? -1 : 1;
            int roll = _r.Next(100);
            _g = roll switch
            {
                < 8 => G.Idle, < 16 => G.Walk, < 22 => G.Jump, < 27 => G.Crouch,
                < 43 => G.Paint, < 50 => G.Flick, < 58 => G.ChargeErupt, < 70 => G.Place,
                < 76 => G.Tnt, < 84 => G.Peel, < 87 => G.BlockCharge, < 92 => G.Material,
                < 95 => G.Bar, _ => G.Click,
            };
            _len = _g switch
            {
                G.ChargeErupt => _r.Next(40, 170), G.Tnt => _r.Next(12, 70), G.BlockCharge => 12,
                G.Material => 2, G.Bar => _r.Next(2, 30), G.Flick => _r.Next(8, 20), _ => _r.Next(10, 60),
            };
            _left = _len;
            _key = _r.Next(1, 6);
            Vector2 R(float s) => new((float)(_r.NextDouble() * 2 - 1) * s, (float)(_r.NextDouble() * 2 - 1) * s);
            _a = R(55f);
            _b = R(_g == G.Flick || _g == G.ChargeErupt ? 160f : 60f);
            if (_g == G.Peel) _a = new Vector2(_dir * _r.Next(8, 40), _r.Next(14, 30));   // a floor cell
            if (_g == G.Peel && foe != null && _r.Next(4) == 0) _a = foe.Body.Position - me.Body.Position;
        }
    }

    public sealed class Recording { public PlayerInput[] A, B; }

    public static Recording Record(int seed, int frames)
    {
        var rig = SweepTerrainRig.Two(70f, SweepTerrainRig.Floor(seed % 3 == 0 ? 4 : 0, 3));
        var ba = new Builder(seed * 2 + 1); var bb = new Builder(seed * 2 + 2);
        var rec = new Recording { A = new PlayerInput[frames], B = new PlayerInput[frames] };
        for (int f = 0; f < frames; f++)
        {
            rec.A[f] = ba.Next(rig.P0, rig.P1, rig.Chunks);
            rec.B[f] = bb.Next(rig.P1, rig.P0, rig.Chunks);
            rig.Step(rec.A[f], rec.B[f]);
        }
        return rec;
    }

    private static SweepTerrainRig Fresh(int seed) => SweepTerrainRig.Two(70f, SweepTerrainRig.Floor(seed % 3 == 0 ? 4 : 0, 3));

    private static string State(SweepTerrainRig rig)
        => rig.Sim.Checksum().ToString("X16") + "|" + string.Join("\n", SweepTerrainHarness.DeepState(rig.Chunks, includeTerrainHash: true));

    [Fact]
    public void SweepTerrainSimFuzz_Invariants()
    {
        var failures = new List<string>();
        var stats = new StringBuilder();
        for (int seed = 1; seed <= Seeds; seed++)
        {
            var rec = Record(seed, Frames);
            var rig = Fresh(seed);
            int[] buried = new int[2];
            var acts = new SortedSet<string>();
            int maxOwn = 0, spikes = 0;
            for (int f = 0; f < Frames; f++)
            {
                rig.Step(rec.A[f], rec.B[f]);
                acts.Add(rig.P0.CurrentActionName); acts.Add(rig.P1.CurrentActionName);
                maxOwn = Math.Max(maxOwn, rig.Chunks.Ownership.Count);
                var orph = SweepTerrainHarness.Orphans(rig.Chunks);
                if (orph.Count > 0) { failures.Add($"seed {seed} frame {f}: {string.Join("; ", orph.Take(4))}\n{rig.Dump(rig.P0.Body.Position, 14, 8)}"); break; }
                int k = 0;
                foreach (var p in new[] { rig.P0, rig.P1 })
                {
                    var mt = p.Abilities.Meters;
                    if (!(mt.Build >= -1e-3f && mt.Build <= BuildMeters.BuildMax + 1e-3f && mt.BuildMove >= -1e-3f && mt.BuildMove <= BuildMeters.MoveMax + 1e-3f
                          && mt.EruptMove >= -1e-3f && mt.EruptMove <= BuildMeters.EruptMax + 1e-3f))
                        failures.Add($"seed {seed} frame {f} P{k}: meters out of range B={mt.Build} M={mt.BuildMove} E={mt.EruptMove}");
                    buried[k] = SweepTerrainRig.CentreInSolid(rig.Chunks, p) ? buried[k] + 1 : 0;
                    if (buried[k] == 30) failures.Add($"seed {seed} frame {f} P{k}: centre in Solid 30 frames\n{rig.Dump(p.Body.Position)}");
                    k++;
                }
            }
            for (int x = 0; x < SweepTerrainRig.Width; x++) for (int y = 0; y < 32; y++) if (rig.Chunks.GetCellState(x, y) == TileState.Spike) spikes++;
            stats.AppendLine($"seed {seed}: actions {string.Join(",", acts)}; max owned {maxOwn}; spikes at end {spikes}");
            if (seed == 1) stats.AppendLine(rig.Dump(new Vector2(SweepTerrainRig.MidX, SweepTerrainRig.FloorRow * SweepTerrainRig.Ts), 30, 10));
        }
        _out.WriteLine(stats.ToString());
        foreach (var f in failures) _out.WriteLine(f);
        Assert.True(failures.Count == 0, $"{failures.Count} invariant failure(s):\n" + string.Join("\n", failures.Take(3)));
    }

    [Fact]
    public void SweepTerrainSimFuzz_DeterminismAndRollback()
    {
        var failures = new List<string>();
        for (int seed = 1; seed <= Seeds; seed++)
        {
            var rec = Record(seed, Frames);
            var straight = new string[Frames];
            var a = Fresh(seed);
            for (int f = 0; f < Frames; f++) { a.Step(rec.A[f], rec.B[f]); straight[f] = State(a); }

            // Determinism: a second fresh sim.
            var d = Fresh(seed);
            for (int f = 0; f < Frames; f++)
            {
                d.Step(rec.A[f], rec.B[f]);
                if (State(d) != straight[f]) { failures.Add($"seed {seed} frame {f}: nondeterministic (fresh sim, same inputs)"); break; }
            }

            // Rollback with wrong inputs.
            var r = new Random(seed * 97);
            var b = Fresh(seed);
            var wrongGen = new Random(seed * 131);
            string fail = null;
            for (int f = 0; f < Frames && fail == null; f++)
            {
                if (r.Next(30) == 0 && f + 12 < Frames)
                {
                    var snap = b.Sim.Snapshot();
                    int n = r.Next(1, 13);
                    for (int j = 0; j < n; j++)
                    {
                        var wa = rec.A[Math.Min(Frames - 1, f + j)]; var wb = rec.B[Math.Min(Frames - 1, f + j)];
                        // wrong = the true input with buttons flipped / cursor moved
                        wa.RightClick ^= wrongGen.Next(2) == 0; wa.LeftClick ^= wrongGen.Next(3) == 0; wa.Shift ^= wrongGen.Next(4) == 0;
                        wb.RightClick ^= wrongGen.Next(2) == 0; wb.Space ^= wrongGen.Next(3) == 0;
                        wa.MouseWorldPosition += new Vector2(wrongGen.Next(-30, 30), wrongGen.Next(-30, 30));
                        b.Step(wa, wb);
                    }
                    b.Sim.Restore(snap);
                    var before = f == 0 ? null : straight[f - 1];
                    if (before != null && State(b) != before)
                        fail = $"seed {seed} frame {f}: Restore after {n} wrong frames does not reproduce the snapshot:\n" +
                               SweepTerrainHarness.FirstDiff(before.Split('\n').ToList(), State(b).Split('\n').ToList(), "snapshot", "restored");
                }
                if (fail != null) break;
                b.Step(rec.A[f], rec.B[f]);
                var s = State(b);
                if (s != straight[f])
                    fail = $"seed {seed} frame {f}: replay after rollback diverged:\n" +
                           SweepTerrainHarness.FirstDiff(straight[f].Split('\n').ToList(), s.Split('\n').ToList(), "straight", "replay") +
                           $"\nP0 {b.P0.CurrentActionName} P1 {b.P1.CurrentActionName}\n{b.Dump(b.P0.Body.Position, 14, 8)}";
            }
            if (fail != null) failures.Add(fail);
        }
        foreach (var f in failures) _out.WriteLine(f);
        Assert.True(failures.Count == 0, $"{failures.Count} seed(s) failed determinism/rollback:\n" + string.Join("\n", failures.Take(2)));
    }
}
