using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using MTile.Net;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sim;

// Long, messy fights on the shipped stages and configs, replayed under rollback and compared
// with an untouched run on EVERY frame. The other net tests use a flat floor and simple
// inputs; these are for state that a snapshot misses, or that one sim leaks into another.
//
// The inputs are recorded once from two bots fighting, with stretches of random mashing over
// every button, then replayed as plain data, so any difference is a sim or netcode bug.
// NET_SOAK_FRAMES / NET_SOAK_SEEDS / NET_SOAK_STAGES lengthen the run (default: quick).
[Collection("NetSoak")]
public class NetSoakTests(ITestOutputHelper output) : IDisposable
{
    // Fights() loads the shipped configs, which are process-wide.
    public void Dispose() => ZzzRosterEval.RestoreDefaultConfigs();

    [Fact]
    public void ShippedConfigs_AreUndoneAfterASoak()
    {
        float stone = MaterialStrengths.MaxHPFor(TileType.Stone);
        bool parkour = MovementConfig.Current.ParkourEnabled;
        ZzzRosterEval.LoadShippedConfigs();
        Assert.NotEqual(stone, MaterialStrengths.MaxHPFor(TileType.Stone));
        ZzzRosterEval.RestoreDefaultConfigs();
        Assert.Equal(stone, MaterialStrengths.MaxHPFor(TileType.Stone));
        Assert.Equal(parkour, MovementConfig.Current.ParkourEnabled);
    }

    private static readonly int Frames = int.Parse(Environment.GetEnvironmentVariable("NET_SOAK_FRAMES") ?? "900");
    private static readonly int Seeds  = int.Parse(Environment.GetEnvironmentVariable("NET_SOAK_SEEDS") ?? "1");
    private static readonly string[] StageNames =
        (Environment.GetEnvironmentVariable("NET_SOAK_STAGES") ?? "island,garden,forest+layers").Split(',');

    // A stage name ending in this gets trunks (-1) and leaves (+1) stamped over the
    // terrain it loads (AddLayers), so the soak also covers stacked cells.
    private const string LayersSuffix = "+layers";

    private sealed record Fight(string Stage, int Seed, PlayerInput[] P1, PlayerInput[] P2, ulong[] Sums, string Seen)
    {
        public override string ToString() => $"{Stage}/{Seed}";
    }

    private static string Root()
    {
        for (string d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Levels", "garden.json"))) return d;
        throw new DirectoryNotFoundException("Levels");
    }

    private static Simulation Build(string name)
    {
        bool layers = name.EndsWith(LayersSuffix);
        if (layers) name = name[..^LayersSuffix.Length];
        var reg = Stages.Get(name);
        var stage = new Stage
        {
            Name = reg.Name, Terrain = reg.Terrain, PlayerSpawn = reg.PlayerSpawn, SecondSpawn = reg.SecondSpawn,
            Versus = reg.Versus, VoidY = reg.VoidY, Populate = reg.Populate,
            TerrainConfig = reg.Terrain != null ? null : Path.Combine(Root(), "Levels", reg.TerrainConfig),
        };
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, stage) { Rules = MatchRules.Duel };
        if (layers) AddLayers(sim.Chunks);
        return sim;
    }

    // Over every chunk loaded at build time, in a fixed pattern: a leaf in front of every
    // third surface cell, and on every ninth column a trunk standing on the surface with a
    // leaf canopy over its top. Chunks streamed in later stay bare.
    private static void AddLayers(ChunkMap m)
    {
        var keys = new List<Point>();
        foreach (var c in m) keys.Add(c.ChunkPos);
        keys.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        foreach (var k in keys)
            for (int tx = 0; tx < Chunk.Size; tx++)
                for (int ty = 0; ty < Chunk.Size; ty++)
                {
                    int x = k.X * Chunk.Size + tx, y = k.Y * Chunk.Size + ty;
                    if (!m.IsSolidCell(x, y) || m.GetCellState(x, y - 1) != TileState.Empty) continue;
                    if (Mod(x, 3) == 0) m.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
                    if (Mod(x, 9) != 0) continue;
                    int top = y - 1;
                    for (int h = 1; h <= 5 && m.GetCellState(x, y - h) == TileState.Empty; h++)
                    {
                        m.EditorSetCell(x, y - h, TileState.Solid, TileType.Wood);
                        top = y - h;
                    }
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dy = -1; dy <= 0; dy++) m.EditorSetCell(x + dx, top + dy, TileState.Solid, TileType.Leaves);
                }
    }

    private static int Mod(int a, int n) => ((a % n) + n) % n;

    private static readonly string[] Bots = { "Apex", "Vanguard", "Bulldog", "Rampart", "Pivot", "Citadel", "Riposte", "Ranger" };

    private static Fight Record(string stage, int seed)
    {
        var sim = Build(stage);
        var rng = new Random(seed * 7919 + 13);
        var a = BotRoster.Create(Bots[seed % Bots.Length], -1, seed + 1);
        var b = BotRoster.Create(Bots[(seed * 3 + 1) % Bots.Length], 0, seed + 2);
        var p1 = new PlayerInput[Frames]; var p2 = new PlayerInput[Frames]; var sums = new ulong[Frames];
        var mashA = new Masher(rng.Next()); var mashB = new Masher(rng.Next());
        var actions = new SortedSet<string>(); var states = new SortedSet<string>(); var kinds = new SortedSet<string>();
        for (int f = 0; f < Frames; f++)
        {
            p1[f] = mashA.Next(a.Poll(sim, f), sim, sim.Player);
            p2[f] = mashB.Next(b.Poll(sim, f), sim, sim.SecondaryPlayers[0].Player);
            sim.Step(p1[f], p2[f]);
            sums[f] = sim.Checksum();
            foreach (var p in new[] { sim.Player, sim.SecondaryPlayers[0].Player })
            {
                actions.Add(p.CurrentActionName); states.Add(p.CurrentStateName);
            }
            foreach (var e in sim.Entities) kinds.Add(e.Kind.ToString());
            if (sim.Chunks.Thorns.CellCount > 0) kinds.Add("(thorns)");
            if (sim.Chunks.BlockEater.Count > 0) kinds.Add("(block eater)");
            foreach (var d in sim.Chunks.Damage.Damaged.Keys)
                if (d.z != TileZLayer.Mid) { kinds.Add("(layer damage)"); break; }
        }
        return new Fight(stage, seed, p1, p2, sums,
            $"{actions.Count} actions [{string.Join(' ', actions)}], {states.Count} movement [{string.Join(' ', states)}], entities [{string.Join(' ', kinds)}]");
    }

    // Passes the bot's input through, except for random stretches where it mashes, or stands
    // still and plants a seed (a held channel on a legal cell, which mashing never manages).
    private sealed class Masher(int seed)
    {
        private readonly Random _r = new(seed);
        private int _left; private int _mode; private uint _held; private Vector2 _aim;

        private SeedKind _seed; private Vector2 _cell; private int _t;

        public PlayerInput Next(PlayerInput bot, Simulation sim, PlayerCharacter me)
        {
            var self = me.Body.Position;
            if (_left-- <= 0)
            {
                _mode = _r.Next(6) switch { 0 or 1 => 1, 2 or 3 => 2, _ => 0 }; _left = _r.Next(40, 160); _t = 0;
                if (_mode == 2) { _seed = (SeedKind)_r.Next(5); _left = 170; }
            }
            if (_mode == 2) return Plant(sim, me);
            if (_mode == 0) return bot;
            for (int b = 0; b < 16; b++) if (_r.Next(9) == 0) _held ^= 1u << b;
            if (_r.Next(6) == 0) _aim = new Vector2(_r.Next(-90, 91), _r.Next(-90, 91));
            bool H(int b) => (_held & (1u << b)) != 0;
            // Number keys, F, R and P are taps, or every stretch would end on the same slot.
            bool Tap(int b) => H(b) && _r.Next(8) == 0;
            return new PlayerInput
            {
                Left = H(0) && !H(1), Right = H(1), Up = H(2), Down = H(3), Space = H(4), Shift = H(5) && H(2),
                LeftClick = H(6), RightClick = H(7), F = Tap(8), R = Tap(9), P = Tap(10),
                Num1 = Tap(11), Num2 = Tap(12), Num3 = Tap(13), Num4 = Tap(14), Num5 = Tap(15),
                MouseWorldPosition = self + _aim, MouseGesturePosition = self + _aim * 1.5f,
                MousePosition = new Point(_r.Next(1280), _r.Next(800)),   // never sent: must not matter
            };
        }

        private PlayerInput Plant(Simulation sim, PlayerCharacter me)
        {
            _t++;
            if (_t < 20) return default;                                          // come to rest
            if (_t < 30) return new PlayerInput { F = !me.SeedBarActive && (_t & 1) == 0, MouseWorldPosition = me.Body.Position };
            if (_t < 34) return new PlayerInput
            {
                Num1 = _seed == SeedKind.Spitter, Num2 = _seed == SeedKind.Snapper, Num3 = _seed == SeedKind.Thorns,
                Num4 = _seed == SeedKind.SiegePod, Num5 = _seed == SeedKind.BlockEater, MouseWorldPosition = me.Body.Position,
            };
            if (_left <= 4) return new PlayerInput { F = me.SeedBarActive && (_left & 1) == 0, MouseWorldPosition = me.Body.Position };
            if (_t == 34) _cell = LegalCell(sim, me);
            return new PlayerInput { RightClick = _t > 36, MouseWorldPosition = _cell };
        }

        private Vector2 LegalCell(Simulation sim, PlayerCharacter me)
        {
            int cx = (int)MathF.Floor(me.Body.Position.X / Chunk.TileSize), cy = (int)MathF.Floor(me.Body.Position.Y / Chunk.TileSize);
            var ok = new List<Vector2>();
            for (int x = cx - 6; x <= cx + 6; x++)
                for (int y = cy - 5; y <= cy + 5; y++)
                {
                    var at = new Vector2((x + 0.5f) * Chunk.TileSize, (y + 0.5f) * Chunk.TileSize);
                    var req = SeedPlanting.CrouchRequest(_seed, me.Id, me.Faction, me.Team, me.Body, sim.Chunks, x, y, new Vector2(1f, -1f));
                    if (SeedPlanting.LegalFromCrouch(in req, sim.Chunks, sim.Entities, null)) ok.Add(at);
                }
            return ok.Count > 0 ? ok[_r.Next(ok.Count)] : me.Body.Position;
        }
    }

    private IEnumerable<Fight> Fights()
    {
        ZzzRosterEval.LoadShippedConfigs();
        foreach (var s in StageNames)
            for (int seed = 1; seed <= Seeds; seed++)
            {
                var f = Record(s, seed);
                output.WriteLine($"{f}: {Bots[seed % Bots.Length]} v {Bots[(seed * 3 + 1) % Bots.Length]}, end {f.Sums[^1]:x16}; {f.Seen}");
                yield return f;
            }
    }

    private static int FirstDifference(Fight f, Simulation sim = null)
    {
        sim ??= Build(f.Stage);
        for (int i = 0; i < Frames; i++)
        {
            sim.Step(f.P1[i], f.P2[i]);
            if (sim.Checksum() != f.Sums[i]) return i;
        }
        return -1;
    }

    // Every frame: run ahead on wrong inputs, rewind, then take the true step.
    [Fact]
    public void EveryFrameRolledBack_MatchesTheUntouchedRun()
    {
        var bad = new List<string>();
        foreach (var f in Fights())
        {
            var sim = Build(f.Stage);
            var rng = new Random(f.Seed);
            for (int i = 0; i < Frames; i++)
            {
                var snap = sim.Snapshot();
                int depth = rng.Next(1, 9);
                for (int d = 0; d < depth; d++)
                {
                    // One side's real input, the other side guessed, as in a live match.
                    int k = Math.Min(i + d, Frames - 1), wrong = rng.Next(Frames);
                    if ((i & 1) == 0) sim.Step(f.P1[k], f.P2[wrong]); else sim.Step(f.P1[wrong], f.P2[k]);
                }
                sim.Restore(snap);
                if (snap.Terrain != null) sim.TrimTerrainJournal(snap.Terrain.JournalMark);
                sim.Step(f.P1[i], f.P2[i]);
                if (sim.Checksum() != f.Sums[i]) { bad.Add($"{f} first differs at frame {i}"); break; }
            }
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    // Two peers over a bad link, packets going through the real wire format.
    [Fact]
    public void TwoPeersOnABadLink_MatchTheUntouchedRun()
    {
        var bad = new List<string>();
        foreach (var f in Fights())
            foreach (var link in new[] { NetProfiles.Poor, NetProfiles.Burst })
            {
                const int delay = RollbackSession.InputFrameDelay;
                // The first `delay` frames run on neutral input, so the recording is replayed
                // whole after them: compare with an offline run given the same head start.
                PlayerInput At(PlayerInput[] p, int i) => i >= 0 && i < Frames ? p[i] : default;
                var offline = Build(f.Stage);
                // A quiet last second: a burst can swallow the final packets, and the harness stops
                // sending at the end, so nothing that matters may be in them.
                int total = Frames + 60;
                for (int i = 0; i < total; i++) offline.Step(At(f.P1, i - delay), At(f.P2, i - delay));

                var h = new NetHarness(link, link, f.Seed, i => At(f.P1, i), i => At(f.P2, i),
                                       () => Build(f.Stage), () => Build(f.Stage));
                var st = h.RunTo(total, link.Name);
                output.WriteLine($"{st}  confirmed A {h.A.ConfirmedThrough} B {h.B.ConfirmedThrough} of {total - 1}, verified A {h.A.LastVerifiedFrame} B {h.B.LastVerifiedFrame}");
                ulong want = offline.Checksum(), a = h.A.Sim.Checksum(), b = h.B.Sim.Checksum();
                bool checkedToTheEnd = Math.Min(h.A.LastVerifiedFrame, h.B.LastVerifiedFrame) > total - 60;
                if (st.DesyncA + st.DesyncB > 0 || a != want || b != want || !checkedToTheEnd)
                    bad.Add($"{f} on {link.Name}: desyncs {st.DesyncA + st.DesyncB}, A {a == want}, B {b == want}, confirmed A {h.A.ConfirmedThrough} B {h.B.ConfirmedThrough} of {total - 1}, verified A {h.A.LastVerifiedFrame} B {h.B.LastVerifiedFrame}");
            }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    // Leftovers from earlier matches in the same process (the site no longer reloads between
    // games), and from a second sim running at the same time.
    [Fact]
    public void EarlierAndParallelMatches_LeaveNothingBehind()
    {
        var bad = new List<string>();
        var fights = new List<Fight>(Fights());
        foreach (var f in fights)
        {
            if (FirstDifference(f) is >= 0 and var again) bad.Add($"{f} replayed after other matches differs at frame {again}");
            var other = fights[(fights.IndexOf(f) + 1) % fights.Count];
            var one = Build(f.Stage); var two = Build(other.Stage);
            for (int i = 0; i < Frames; i++)
            {
                two.Step(other.P2[i], other.P1[i]);
                one.Step(f.P1[i], f.P2[i]);
                if (one.Checksum() != f.Sums[i]) { bad.Add($"{f} beside {other} differs at frame {i}"); break; }
            }
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }
}
