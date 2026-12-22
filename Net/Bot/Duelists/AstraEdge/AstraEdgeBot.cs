using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// One selector for the whole fight. The guards run even during scripted gestures.
// All target data enters through Record, including the first six neutral frames.
public sealed class AstraEdgeBot : IRemoteInputSource, IAttackPacedBot
{
    public static readonly DuelBot Create = (self, seed) => new AstraEdgeBot(seed, self);
    private const int T = Chunk.TileSize;
    private readonly int _side;
    private readonly BotView _view;
    private readonly ApexSense _sense = new() { WaitForHistory = true, Planting = false, Void = new VoidGuard { DropTiles = 16, MaxJumpGapTiles = 7 } };
    private readonly SpikeGuard _spikes = new();
    private readonly AttackPacing _pace = new();
    private readonly BotManeuver[] _moves;
    private readonly ApexClodThrow _clod;
    private readonly EdgeThrow _throw;
    private int _idle;
    private BotManeuver _active;
    private PlayerInput _previous;
    private int _quiet, _watch, _stuck, _jump, _sincePress = 999, _sinceMove;
    private float _hp, _enemyHp, _gap;
    private float _taken;   // damage taken this life; it only falls on a respawn (a heal raises HP too)
    private bool _reserveGuard;

    public float AttackCooldownScale { get => _pace.Scale; set => _pace.Scale = value; }
    internal ApexSense Sense => _sense;
    internal string Active => _active?.Name ?? "-";

    public AstraEdgeBot(int seed = 1, int selfIndex = 0)
    {
        _side = selfIndex;
        _view = new BotView { Rng = new Random(seed) };
        _clod = new ApexClodThrow(_sense) { FinishDrag = true };
        _throw = new EdgeThrow(_sense);
        _moves = new BotManeuver[]
        {
            new EscapeGrabManeuver(), new ApexClodDodge(_sense),
            new ApexParry(_sense) { ProjectileLead = 3.5f, TrackCore = true },
            new ApexSiegeDodge(), new ApexTntReact(_sense),
            _throw, new EdgeBuild(_sense), new EdgeWave(_sense), new PivotSlash(_sense), new ApexAirCombat(_sense),
            new EdgeKick(_sense), new EdgeSling(_sense), new ApexStab(_sense), _clod, new PivotPursuit(_sense),
            new BreachManeuver { StuckNeeded = 25, MaxFrames = 30 }
        };
    }

    public PlayerInput Poll(Simulation sim, int frame)
    {
        if (sim.Player == null || sim.SecondaryPlayers.Count == 0) return default;
        var v = _view;
        v.Sim = sim;
        v.Frame = frame;
        v.Self = BotDuel.Self(sim, _side);
        v.Target = BotDuel.Opponent(sim, _side);
        v.Me = v.Self.Body.Position;
        v.MyVel = v.Self.Body.Velocity;
        v.Previous = _previous;
        v.FramesSinceAttack = _sincePress;
        v.FramesSinceManeuver = _sinceMove;
        _sense.Record(v);
        if (!_sense.Ready) return default;

        var input = new PlayerInput { MouseWorldPosition = _sense.Predicted(v, 2) };
        _pace.Tick();
        foreach (var m in _moves) if (m.CooldownLeft > 0) m.CooldownLeft--;
        if (v.MyHealth < _hp && _active is not (EscapeGrabManeuver or ApexParry) && !_throw.Holding(v))
            Stop(v, ref input);
        if (v.Self.Combat.DamageTaken < _taken)
        {
            Stop(v, ref input);
            _jump = _watch = _stuck = 0;
        }
        _quiet = v.TargetHealth < _enemyHp ? 0 : _quiet + 1;
        _enemyHp = v.TargetHealth;
        _hp = v.MyHealth;
        _taken = v.Self.Combat.DamageTaken;
        ReadField(v);
        Choose(v, ref input);
        if (_active == null || !_active.OwnsLocomotion) Move(v, ref input);
        else _jump = _stuck = 0;
        if (_active != null && !_active.Step(v, ref input)) Finish();

        _spikes.Apply(v, ref input);
        _sense.Void.Apply(v, ref input);
        Limit(frame, ref input);
        _sincePress = input.LeftClick && !_previous.LeftClick || input.RightClick && !_previous.RightClick
            ? 0 : _sincePress + 1;
        _idle = input.Left || input.Right || input.Shift || input.LeftClick || input.RightClick || input.Space
            ? 0 : _idle + 1;
        _sinceMove++;
        _previous = input;
        return input;
    }

    private void ReadField(BotView v)
    {
        var s = _sense;
        float feet = v.Self.Body.Bounds.Bottom;
        s.OnVoidStage = VoidGuard.Active(v);
        s.RimLeft = s.Void.RimDistance(v, v.Me.X, feet, -1);
        s.RimRight = s.Void.RimDistance(v, v.Me.X, feet, 1);
        s.MyBack = v.Toward == 1 ? s.RimLeft : s.RimRight;
        s.TargetOffStage = !VoidGuard.OverFloor(v, v.TargetPos.X, v.TargetPos.Y);
        s.TargetBack = s.TargetOffStage ? 0 : s.Void.RimDistance(v, v.TargetPos.X,
            v.TargetPos.Y + feet - v.Me.Y, v.Toward);
        _gap = s.PredictedGap(v, 5);
        _watch = s.Action == nameof(BlockGrabAction) ? 20 : Math.Max(0, _watch - 1);
        _reserveGuard = _watch > 0 && _gap is > 85 and < 275 && _quiet < 175;
        _clod.RepeatFrames = s.OpponentUsesClods ? 0 : 12;
        _clod.DigBehind = s.MyBack > 6 * T && (s.Closing(v) < 20 || s.TargetPinned);
    }

    private void Choose(BotView v, ref PlayerInput input)
    {
        BotManeuver best = null;
        float threshold = 0;
        foreach (var m in _moves)
        {
            if (m.CooldownLeft > 0 || _pace.Blocks(m.IsAttack) || m == _active) continue;
            bool reflex = m is EscapeGrabManeuver or ApexParry or ApexClodDodge or ApexSiegeDodge or ApexTntReact;
            if (_active != null && !reflex) continue;
            if (m is not EscapeGrabManeuver)
            {
                if (_active is EscapeGrabManeuver or ApexParry or ApexClodDodge || _throw.Holding(v)) continue;
                if (_reserveGuard && !reflex) continue;
                if ((m is ApexClodThrow or EdgeSling) && _gap < 110 && MathF.Abs(v.Dy) < 24
                    && _sense.MyBack > 6 * T && !_sense.TargetOffStage && !_sense.TargetAttacking) continue;
                if (m is ApexStab && (_gap > 78 || _gap < 65 || !v.LineOfSight() || _sense.TargetAttacking)) continue;
                if (m == _clod && (_gap < 95 && MathF.Abs(v.Dy) < 28 || v.Previous.LeftClick)) continue;
            }
            float score = m.Score(v);
            if (_active != null && score < 1.8f) continue;
            if (score > threshold) { best = m; threshold = score; }
        }
        if (best == null) return;
        Stop(v, ref input);
        _active = best;
        _sinceMove = v.FramesSinceManeuver = 0;
        best.Begin(v);
    }

    private void Stop(BotView v, ref PlayerInput input)
    {
        if (_active == null) return;
        _active.Abort(v, ref input);
        Finish();
    }

    private void Finish()
    {
        _active.CooldownLeft = _pace.CooldownOnFinish(_active.Cooldown, _active.IsAttack);
        _active = null;
    }

    private void Move(BotView v, ref PlayerInput input)
    {
        var s = _sense;
        bool attack = s.TargetAttacking && !s.TargetHelpless;
        bool chase = _quiet > 100 || s.TargetPinned || s.TargetGuarding || s.TargetRecovering
            || s.TargetRanged || !v.LineOfSight() || MathF.Abs(v.Dy) > 23;
        float pocket = attack ? 76 : chase ? 22 : 36;
        if (_reserveGuard) pocket = 95;
        if (MathF.Abs(v.Dy) > 28 && !s.TargetOffStage) pocket = 8;
        if (s.TargetOffStage) pocket = 20;
        int dir = _gap > pocket + 4 ? v.Toward : _gap < pocket - 6 ? -v.Toward : 0;
        if (dir == -v.Toward && (s.MyBack < 7 * T || s.WallBehind(v) || chase && !attack)) dir = 0;
        if (dir == 0 && v.Facing != v.Toward && _gap < 80) dir = v.Toward;

        bool cross = false;
        if (dir != 0 && v.Grounded && (dir > 0 ? s.RimRight : s.RimLeft) <= 3 * T)
        {
            cross = dir == v.Toward && !s.TargetOffStage && _gap > 55 &&
                s.Void.HasJumpableGap(v, v.Me.X, v.Self.Body.Bounds.Bottom, dir, out _, out _, out _);
            if (!cross) dir = 0;
        }
        _stuck = dir != 0 && MathF.Abs(v.MyVel.X) < 7 ? _stuck + 1 : 0;
        // If a lip or a veto has stopped our feet, take a new sightline
        // with a vertical jump, letting VoidGuard own the landing.
        if (_idle >= 60 && v.Grounded && !v.Self.Combat.BlocksJump)
        {
            dir = 0;
            _jump = 20;
        }
        if (v.Grounded && _jump == 0 && !v.Previous.Space &&
            (cross || _stuck >= 12 || v.Dy < -28 && _gap < 67 && !s.TargetOffStage))
        {
            _jump = cross ? 24 : 15;
            _stuck = 0;
        }
        if (_jump > 0) { input.Space = true; _jump--; }
        BotInput.Move(ref input, dir);
    }

    // Keep the actual edge deadlines across deaths. A guard can add a press or
    // cancel half a chord, so this must be the last operation on raw buttons.
    private readonly int[] _next = new int[16];
    private void Limit(int f, ref PlayerInput p)
    {
        void Cap(int i, ref bool key, bool held)
        {
            if (!key || held) return;
            if (f < _next[i]) key = false;
            else _next[i] = f + 5;
        }
        Cap(0, ref p.Left, _previous.Left);
        Cap(1, ref p.Right, _previous.Right);
        Cap(2, ref p.Up, _previous.Up);
        Cap(3, ref p.Down, _previous.Down);
        Cap(4, ref p.Space, _previous.Space);
        Cap(5, ref p.Shift, _previous.Shift);
        Cap(6, ref p.LeftClick, _previous.LeftClick);
        Cap(7, ref p.RightClick, _previous.RightClick);
        Cap(8, ref p.F, _previous.F);
        Cap(9, ref p.R, _previous.R);
        Cap(10, ref p.P, _previous.P);
        Cap(11, ref p.Num1, _previous.Num1);
        Cap(12, ref p.Num2, _previous.Num2);
        Cap(13, ref p.Num3, _previous.Num3);
        Cap(14, ref p.Num4, _previous.Num4);
        Cap(15, ref p.Num5, _previous.Num5);
    }
}

// Keep our facing across a fly-by. Turning toward the target during the
// backwards swipe would turn the kick into a forward stab.
internal sealed class EdgeKick(ApexSense sense) : BotManeuver
{
    private int _age, _side;
    public override int Cooldown => 25;
    public override bool IsAttack => true;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (v.Grounded || v.Facing == v.Toward || v.MyVel.Y > 30 || v.Previous.LeftClick ||
            !ApexSense.CanAttack(v, 0) || v.Dist > 43 || MathF.Abs(v.Dy) > 24) return 0;
        return sense.TargetPinned ? 1.95f : 1.55f;
    }

    public override void Begin(BotView v) { _age = 0; _side = v.Toward; }
    public override bool Step(BotView v, ref PlayerInput input)
        => !StabGesture.Drive(v, ref input, _age++, new Vector2(_side, 0));
}
