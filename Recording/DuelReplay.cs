using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile;

// Deterministic playback of an 8 Hz duel log (`p1|p2` per line, as recorded by
// `scripts/duel.py` or `scripts/match.py`). Mirrors `MTile.Bench/DuelSeat.cs` and
// `DuelCli.cs` so `MTile.Desktop -- --duel <file>` reproduces the headless duel
// frame-for-frame.
public sealed class DuelReplay
{
    public string Arena { get; }
    public int TurnCount => _turns.Count;
    public int TotalFrames { get; }
    public bool Finished => _turn >= _turns.Count;

    private readonly List<(string P1, string P2)> _turns;
    private Seat _p1, _p2;
    private int _turn, _sub, _count;

    private DuelReplay(string arena, List<(string P1, string P2)> turns)
    {
        Arena = arena;
        _turns = turns;
        int frames = 0;
        for (int t = 0; t < turns.Count; t++) frames += 8 - t % 2;
        TotalFrames = frames;
    }

    public static DuelReplay Load(string path)
    {
        string arena = "plain_close";
        var turns = new List<(string, string)>();
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                const string prefix = "# arena:";
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    arena = line[prefix.Length..].Trim();
                continue;
            }
            var parts = line.Split('|');
            if (parts.Length != 2)
                throw new InvalidDataException($"Expected 'p1|p2' on turn {turns.Count}: {line}");
            turns.Add((parts[0], parts[1]));
        }
        return new DuelReplay(arena, turns);
    }

    public Stage ResolveStage()
    {
        if (Arena == "island") return Stages.Get("island");
        Stage baseStage = Arena switch
        {
            "hall_close" or "hall_far" => Stages.Get("duel_hall"),
            "plain_close"              => Stages.Get("duel_plain"),
            _                          => Stages.Get(Arena),
        };
        if (!Arena.EndsWith("_close")) return baseStage;
        Vector2 mid = (baseStage.PlayerSpawn + baseStage.SecondSpawn.Value) * 0.5f;
        float half = 12 * Chunk.TileSize;
        var close = new Stage
        {
            Name        = Arena,
            Versus      = true,
            Terrain     = baseStage.Terrain,
            PlayerSpawn = new Vector2(mid.X - half, baseStage.PlayerSpawn.Y),
            SecondSpawn = new Vector2(mid.X + half, baseStage.PlayerSpawn.Y),
            Populate    = _ => { },
        };
        Stages.Register(close);
        return close;
    }

    public void Bind(Simulation sim)
    {
        _p1 = new Seat(sim, -1);
        _p2 = new Seat(sim, 0);
        _turn = 0;
        _sub = 0;
        _count = 0;
    }

    public bool Next(out PlayerInput p1, out PlayerInput p2)
    {
        if (_turn >= _turns.Count)
        {
            p1 = default;
            p2 = default;
            return false;
        }
        if (_sub == 0)
        {
            _count = 8 - _turn % 2;
            _p1.Observe();
            _p2.Observe();
            var (a, b) = _turns[_turn];
            if (!_p1.Parse(a, _count) || !_p2.Parse(b, _count))
                throw new InvalidDataException($"Invalid duel plan on turn {_turn}: {a}|{b}");
        }
        else
        {
            _p1.Observe();
            _p2.Observe();
        }
        p1 = _p1.Input(_sub);
        p2 = _p2.Input(_sub);
        _sub++;
        if (_sub >= _count) { _sub = 0; _turn++; }
        return true;
    }

    private sealed class Seat
    {
        private readonly BotView _view;
        private readonly ApexSense _sense = new();
        private readonly int _side;
        private readonly (string Keys, Vector2 Aim)[] _plan = new (string, Vector2)[8];
        private const string Buttons = "adwsjglrfp12345";
        private readonly int[] _nextPress = new int[Buttons.Length];
        private string _held = "";
        private static readonly Regex Segment = new(
            @"\A(?<keys>[" + Buttons + @"]+|-)(?:@(?<x>-?[0-9]{1,4}),(?<y>-?[0-9]{1,4}))?(?::(?<n>[1-8]))?\z");

        public Seat(Simulation sim, int index)
        {
            _side = index < 0 ? 1 : 2;
            _view = new BotView { Sim = sim, Self = BotDuel.Self(sim, index), Target = BotDuel.Opponent(sim, index) };
        }

        public void Observe()
        {
            _view.Frame = _view.Sim.Frame;
            _view.Me = _view.Self.Body.Position;
            _view.MyVel = _view.Self.Body.Velocity;
            _sense.Record(_view);
        }

        private bool HasHistory => _view.Frame >= ApexSense.ReactionFrames;

        public bool Parse(string text, int count)
        {
            text = text.Trim().ToLowerInvariant();
            if (text.Length is 0 or > 96) return false;
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var target = HasHistory ? _view.TargetPos : _view.Me + new Vector2(_side == 1 ? 60 : -60, 0);
            int at = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                var match = Segment.Match(parts[i]);
                if (!match.Success || at == count) return false;
                var groups = match.Groups;
                string keys = groups["keys"].Value;
                if (keys == "-") keys = "";
                Vector2 aim = groups["x"].Success
                    ? _view.Me + new Vector2(int.Parse(groups["x"].Value), int.Parse(groups["y"].Value))
                    : target;
                int n = groups["n"].Success ? int.Parse(groups["n"].Value) : i == parts.Length - 1 ? count - at : 1;
                if (at + n > count) return false;
                while (n-- > 0) _plan[at++] = (keys, aim);
            }
            while (at < count) _plan[at++] = ("", target);
            return true;
        }

        public PlayerInput Input(int index)
        {
            var (keys, aim) = _plan[index];
            string held = "";
            for (int k = 0; k < Buttons.Length; k++)
            {
                char key = Buttons[k];
                if (!keys.Contains(key)) continue;
                if (!_held.Contains(key))
                {
                    if (_view.Frame < _nextPress[k]) continue;
                    _nextPress[k] = _view.Frame + 5;
                }
                held += key;
            }
            _held = held;
            return new PlayerInput
            {
                Left = held.Contains('a'), Right = held.Contains('d'), Up = held.Contains('w'), Down = held.Contains('s'),
                Space = held.Contains('j'), Shift = held.Contains('g'), F = held.Contains('f'), P = held.Contains('p'),
                LeftClick = held.Contains('l'), RightClick = held.Contains('r'), MouseWorldPosition = aim,
                Num1 = held.Contains('1'), Num2 = held.Contains('2'), Num3 = held.Contains('3'),
                Num4 = held.Contains('4'), Num5 = held.Contains('5')
            };
        }
    }
}
