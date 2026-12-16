using System;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using MTile.Net;

namespace MTile.Bench;

// One external player. Only the eight upcoming raw inputs survive a decision.
internal sealed class DuelSeat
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

    public DuelSeat(Simulation sim, int index)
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
    private static string Pair(Vector2 v) => $"{(int)MathF.Round(v.X)},{(int)MathF.Round(v.Y)}";
    private static string Pose(string move, int facing, string action)
        => move.Replace("State", "") + (facing > 0 ? ">" : "<") +
           (action == "NullAction" ? "" : action.Replace("Action", ""));

    public string State(int count, int kills, int deaths)
    {
        var v = _view;
        var me = v.Self;
        var c = me.Combat;
        var cond = me.Abilities.Condition;
        string state = $"P{_side} {v.Frame}+{count} K{kills}/{deaths} " +
            $"M{me.Health:0.##} {Pair(v.Me)} {Pair(v.MyVel)} {Pose(me.CurrentStateName, me.Facing, me.CurrentActionName)}";
        if (c.GrabbedActive) state += " grabbed";
        if (c.HitstunActive || c.StunActive || c.HitstopActive) state += " stun";
        if (cond.RecoveryActive) state += $" rec{Math.Max(0, cond.RecoveryExpireFrame - me.Frame)}";
        if (c.GuardBroken) state += " broken";
        else if (c.GuardOnCooldown(me.Frame)) state += $" cd{c.GuardCooldownExpireFrame - me.Frame}";
        if (c.GuardCharged) state += " counter";
        if (me.Abilities.HasDashed) state += " nodash";
        if (me.Abilities.HasDoubleJumped) state += " nojump";
        if (_held.Length != 0) state += $" held{_held}";
        state += HasHistory
            ? $" E{v.TargetHealth:0.##} {Pair(v.TargetPos - v.Me)} {Pair(_sense.TargetVelSmooth)} " +
              $"{Pose(_sense.Move, _sense.TargetFacing, _sense.Action)}{(v.TargetHelpless ? " stun" : "")}"
            : " E?";
        if (_sense.IncomingProj != null)
            state += $" shot{_sense.ProjEtaFrames:F0}@{Pair(_sense.ProjOrigin - v.Me)}";
        return state + " T" + Terrain();
    }

    private string Terrain()
    {
        var v = _view;
        var centre = BotView.Cell(v.Me);
        // The collision body hovers above the floor. Use the standing envelope.
        float sole = v.Me.Y + PlayerCharacter.StandingHeight - PlayerCharacter.Radius;
        int feet = (int)MathF.Round(sole / Chunk.TileSize);
        Span<char> cells = stackalloc char[17];
        for (int i = 0; i < cells.Length; i++)
        {
            int x = centre.X + i - 8;
            int y = centre.Y;
            while (y <= feet + 4 && !v.Solid(x, y)) y++;
            cells[i] = y > feet + 4 ? '~' : SpikeGuard.Hostile(v, x, y) ? '!' :
                y == centre.Y ? '#' : y < feet ? '^' : y > feet ? 'v' : '.';
        }
        return cells.IndexOfAnyExcept('.') < 0 ? "." : new string(cells);
    }

    // Each segment is a full set of held keys, optional cursor offset, then
    // optional duration. Freeze aim here, never track the target inside a turn.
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
        // Limit rising edges to 12/s per button, including across turns.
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
