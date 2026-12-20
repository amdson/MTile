using System;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Decisions run on the delayed view. A press is a proposal until both terrain guards
// and the per-button clocks agree. Long gestures follow the action actually entered.
public sealed class AstraBot : IRemoteInputSource, IAttackPacedBot
{
    public static readonly DuelBot Create = (self, seed) => new AstraBot(seed, self);
    private readonly int _side;
    private readonly BotView _view;
    private readonly ApexSense _eyes = new() { WaitForHistory = true, Planting = false };
    private readonly SpikeGuard _spikes = new();
    private readonly VoidGuard _ledge = new() { MaxJumpGapTiles = 7 };
    private readonly AstraCrossing _crossing = new();
    private bool _inFlight;
    internal ApexSense Eyes => _eyes;
    private readonly AttackPacing _tempo = new();
    private readonly AstraSling _sling = new();
    private readonly AstraThrow _grip = new();
    private const int Click = 0, Shift = 1, Jump = 2, Place = 7;
    private readonly int[] _next = new int[16];
    private PlayerInput _last;
    private int _jumpUntil, _dashAt = -100, _stuck, _quiet, _guardUntil, _shotUntil;
    private int _lastClick = -100, _swingAt, _peelAt, _gripAt, _spikeAt;
    private Point[] _spikeCells;
    private int _spikeStep;
    private float _hp;
    private bool _tapping, _hauling, _peeling;
    private Vector2 _guardAim;
    public float AttackCooldownScale { get => _tempo.Scale; set => _tempo.Scale = value; }

    public AstraBot(int seed = 1, int selfIndex = 0)
    {
        _side = selfIndex;
        _view = new BotView { Rng = new Random(seed) };
        _eyes.Void = _ledge;
    }

    public PlayerInput Poll(Simulation sim, int frame)
    {
        if (sim.Player == null || sim.SecondaryPlayers.Count <= Math.Max(0, _side)) return default;
        var v = _view;
        v.Sim = sim;
        v.Frame = frame;
        v.Self = BotDuel.Self(sim, _side);
        v.Target = BotDuel.Opponent(sim, _side);
        v.Me = v.Self.Body.Position;
        v.MyVel = v.Self.Body.Velocity;
        v.Previous = _last;
        v.FramesSinceAttack = frame - _lastClick;
        _eyes.Record(v);
        if (!_eyes.Ready) return default;

        _tempo.Tick();
        _quiet = v.TargetHealth != _hp ? 0 : _quiet + 1;
        _hp = v.TargetHealth;
        if (_eyes.Action == nameof(BlockGrabAction)) _shotUntil = frame + 22;
        var input = new PlayerInput { MouseWorldPosition = Forecast(v, 3) };
        _inFlight = _crossing.Continue(v, ref input);
        if (!_inFlight) Decide(v, ref input);
        _spikes.Apply(v, ref input);
        if (!_inFlight && NeedsGuard(v, input)) _ledge.Apply(v, ref input);
        Limit(ref input, frame);
        if (input.LeftClick && !_last.LeftClick) _lastClick = frame;
        return _last = input;
    }

    private bool NeedsGuard(BotView v, PlayerInput input)
    {
        if (!VoidGuard.Active(v)) return false;
        if (v.Grounded || input.Space && input.Shift || v.Self.Combat.Helpless) return true;
        float drift = Math.Clamp(v.MyVel.X * 0.35f, -75, 75);
        return !VoidGuard.OverFloor(v, v.Me.X, v.Me.Y)
            || !VoidGuard.OverFloor(v, v.Me.X + drift, v.Me.Y)
            || !VoidGuard.OverFloor(v, v.Me.X + v.Toward * 30, v.Me.Y);
    }

    private Vector2 Forecast(BotView v, int extra)
    {
        float t = (ApexSense.ReactionFrames + extra) * Simulation.FixedDt;
        var velocity = _eyes.TargetVelSmooth;
        return v.TargetPos + new Vector2(Math.Clamp(velocity.X, -135, 135) * t,
            v.TargetGrounded ? 0f : Math.Clamp(velocity.Y * t + 210f * t * t, -27f, 27f));
    }

    private void Decide(BotView v, ref PlayerInput input)
    {
        int f = v.Frame;
        var c = v.Self.Combat;
        string action = v.Self.CurrentActionName;
        bool grab = action == nameof(GrabAction);
        bool peel = action == nameof(BlockGrabAction);
        if (_hauling && !grab)
        {
            _gripAt = f + _tempo.CooldownOnFinish(12, true);
            _hauling = false;
        }
        if (_peeling && !peel)
        {
            _peelAt = f + _tempo.CooldownOnFinish(_sling.Pulled ? 12 : 28, true);
            _peeling = false;
        }
        if (c.GrabbedActive)
        {
            _tapping = false;
            input.LeftClick = !_last.LeftClick && f >= _next[Click];
            BotInput.Move(ref input, v.Toward);
            return;
        }

        if (grab && _hauling) { _grip.Step(v, Forecast(v, 2), ref input); return; }
        if (peel && _peeling) { _sling.Step(ref input); return; }
        if (_spikeCells != null)
        {
            if (_spikeStep < _spikeCells.Length && v.Grounded && !c.HitstunActive
                && !c.BlocksAttack && _eyes.IncomingProj == null
                && v.Self.Abilities.Meters.CanAfford(TileType.Spike))
            {
                BarrierPlanner.PressPicker(ref input, TileType.Spike);
                input.Shift = input.RightClick = true;
                input.MouseWorldPosition = BotView.CellCenter(_spikeCells[_spikeStep++]);
                if (_spikeStep >= _spikeCells.Length) _spikeCells = null;
                return;
            }
            _spikeCells = null;
        }
        if (_tapping)
        {
            _tapping = false;
            _swingAt = f + _tempo.CooldownOnFinish(5, true);
            BotInput.Move(ref input, v.Toward);
            return;
        }

        var offset = Forecast(v, 5) - v.Me;
        float gap = MathF.Abs(offset.X);
        float height = MathF.Abs(offset.Y);
        bool canTap = !_last.LeftClick && f >= _next[Click] && !_tempo.Blocks(true)
            && !c.HitstopActive && !c.BlocksAttack && !c.HitstunActive;
        bool free = ApexSense.CanAttack(v, 0) || action == nameof(GuardAction);
        bool chord = canTap && free && !c.GuardCharged && (_last.Shift || f >= _next[Shift]);
        bool chain = v.Self.Abilities.Condition.Slash2Ready || v.Self.Abilities.Condition.Slash3Ready;
        bool clear = gap < 100 && v.LineOfSight();
        if (Defend(v, gap, ref input)) return;

        bool diving = v.Self.CurrentStateName == nameof(DashState);
        float advance = diving ? Math.Clamp(v.MyVel.X * v.Toward * 0.13f, 0, 27) : v.Grounded ? 17 : 4;
        bool reachable = gap < 36 + advance && height < 28 && clear;
        if (chord && f >= _gripAt && reachable && !_eyes.TargetUngrabbable
            && !chain && (!_eyes.TargetAttacking || _eyes.Action == nameof(GrabAction)))
        {
            if (v.Facing != v.Toward && gap > 10) { BotInput.Move(ref input, v.Toward); return; }
            _hauling = true;
            _grip.Begin(v, ref input);
            return;
        }

        var condition = v.Self.Abilities.Condition;
        bool ready = chain ? condition.ComboGapExpireFrame <= v.SelfFrame + 3 : ApexSense.CanAttack(v);
        if (canTap && f >= _swingAt && clear && (ready || c.GuardCharged || action == nameof(GuardAction))
            && offset.Length() < (condition.Slash3Ready ? 65 : c.GuardCharged ? 60 : diving ? 72 : 53))
        {
            input.LeftClick = _tapping = true;
            BotInput.Move(ref input, v.Toward);
            if (!v.Grounded && offset.Y > 22 && gap < 22)
                input.MouseWorldPosition = v.Me + new Vector2(offset.X, 85);
            return;
        }

        // A high perch can put the opponent straight under the attack arc.
        // Cut a path through the obstruction when closing has stopped working.
        if (canTap && f >= _swingAt && ready && !clear && _quiet > 95
            && v.FirstSolidAlong(v.Me, v.TargetPos) is { } wall
            && Vector2.DistanceSquared(v.Me, wall) < 48 * 48)
        {
            input.MouseWorldPosition = wall;
            input.LeftClick = _tapping = true;
            input.Down = v.Grounded && wall.Y > v.Me.Y + 8;
            BotInput.Move(ref input, v.Toward);
            return;
        }

        bool expect = f < _shotUntil && _quiet < 200 && gap > 86;
        bool onVoid = VoidGuard.Active(v);
        bool lip = onVoid && v.Grounded && _ledge.RimDistance(v, v.Me.X, v.Self.Body.Bounds.Bottom, v.Toward, 5) <= 44;
        if (lip && gap > 54 && !_last.Space && f >= _next[Jump] && !c.BlocksJump && _crossing.Start(v, _ledge, ref input))
        {
            _inFlight = true;
            return;
        }
        if (lip && gap > 45 && (v.TargetGrounded || _quiet > 140) && f >= _next[Shift]
            && f >= _next[Place] && _crossing.Extend(v, ref input)) return;
        // On a long chase keep the approach intact. A shallow cut directly
        // ahead costs us speed while the opponent can still parry at range.
        bool takeShot = onVoid ? gap < 235 && !lip && _quiet < 230 : _quiet < 175 || gap < 115;
        if (chord && v.Grounded && takeShot && !expect && f >= _peelAt && gap is > 56 and < 302
            && height < 95 && _eyes.IncomingProj == null
            && _sling.Start(v, _eyes, ref input))
        {
            _peeling = true;
            return;
        }
        // Opportunistic forward-rippling crystal spike strip (3–4 cells) at close-mid range
        // when clod sling is on cooldown or the opponent is holding guard/spacing.
        var meters = v.Self.Abilities.Meters;
        if (v.Grounded && !lip && f >= _spikeAt && !expect && _eyes.IncomingProj == null
            && !c.HitstunActive && !c.BlocksAttack && !c.GuardCharged
            && !_last.RightClick && f >= _next[Shift] && f >= _next[Place]
            && gap is > 55 and < 155 && height < 48
            && (f < _peelAt || _eyes.TargetGuarding || _quiet > 45)
            && meters.BuildMove >= MaterialStrengths.SpikeBuildCost * 2f)
        {
            var me = BotView.Cell(v.Me);
            int dir = v.Toward;
            int row = BarrierPlanner.GroundRow(v, me.X, me.Y, 5);
            if (row >= 0)
            {
                int sx = me.X + dir * 2;
                int sy = BarrierPlanner.GroundRow(v, sx, row - 2, 6) - 1;
                if (sy >= 0 && v.Sim.Chunks.GetCellState(sx, sy).IsOpen()
                    && BarrierPlanner.InReach(v.Me, new Point(sx, sy)))
                {
                    int maxLen = Math.Min(4, Math.Max(2, (int)(meters.BuildMove / MaterialStrengths.SpikeBuildCost)));
                    var pts = new System.Collections.Generic.List<Point>(maxLen) { new Point(sx, sy) };
                    int cx = sx, cy = sy;
                    for (int k = 1; k < maxLen; k++)
                    {
                        if (k == maxLen - 1 && (v.Dy < -14f || !v.TargetGrounded)
                            && v.Sim.Chunks.GetCellState(cx, cy - 1).IsOpen())
                        {
                            pts.Add(new Point(cx, cy - 1));
                            break;
                        }
                        int nx = cx + dir;
                        if (!v.Sim.Chunks.GetCellState(nx, cy).IsOpen()) break;
                        pts.Add(new Point(nx, cy));
                        cx = nx;
                    }
                    if (pts.Count >= 2)
                    {
                        _spikeCells = pts.ToArray();
                        _spikeStep = 0;
                        _spikeAt = f + 85;
                        BarrierPlanner.PressPicker(ref input, TileType.Spike);
                        input.Shift = input.RightClick = true;
                        input.MouseWorldPosition = BotView.CellCenter(_spikeCells[_spikeStep++]);
                        return;
                    }
                }
            }
        }
        Travel(v, gap, expect, ref input);
    }

    private bool Defend(BotView v, float gap, ref PlayerInput input)
    {
        var c = v.Self.Combat;
        int f = v.Frame;
        if (!v.Grounded || c.GuardBroken || c.GuardOnCooldown(v.SelfFrame) || c.GuardCharged
            || c.HitstopActive || c.LastParryFrame > 0 && v.SelfFrame - c.LastParryFrame < 3)
        {
            _guardUntil = 0;
            return false;
        }
        if (_eyes.IncomingProj != null && _eyes.ProjEtaFrames <= 4.2f)
        {
            _guardAim = _eyes.ProjOrigin;
            if (_eyes.IncomingProj is LobbedAreaProjectile ball && ball.Body.Velocity.LengthSquared() > 900)
                _guardAim = v.Me - Vector2.Normalize(ball.Body.Velocity) * 60;
            _guardUntil = f + 4;
        }
        else if (_eyes.TargetAttacking && _eyes.Action != nameof(GrabAction)
            && _eyes.ActionAge < (_eyes.Action == nameof(StabAction) ? 10 : 5)
            && gap <= ApexSense.ThreatReach(_eyes.Action, false, false) + 9 && MathF.Abs(v.Dy) < 56)
        {
            _guardAim = v.TargetPos;
            _guardUntil = f + 4;
        }
        else if (_eyes.TargetDashing && _eyes.Closing(v) > 80 && gap < 67)
        {
            _guardAim = v.TargetPos;
            _guardUntil = f + 5;
        }
        if (f >= _guardUntil || _eyes.Action == nameof(GrabAction)) return false;
        input.MouseWorldPosition = _guardAim;
        int turn = Math.Sign(_guardAim.X - v.Me.X);
        if (!c.GuardActive && turn != 0 && turn != v.Facing && _eyes.ProjEtaFrames > 1)
            BotInput.Move(ref input, turn);
        else input.Shift = true;
        return true;
    }

    private void Travel(BotView v, float gap, bool expect, ref PlayerInput input)
    {
        int d = v.Toward, f = v.Frame;
        if (gap < 18 && MathF.Abs(v.Dy) < 18 && v.Facing == d) return;
        BotInput.Move(ref input, d);
        if (f == _dashAt + 1)
        {
            input.MouseWorldPosition = v.Me + new Vector2(100 * d, -27);
            input.Shift = true;
            return;
        }
        if (f < _jumpUntil) { input.Space = true; return; }
        if (v.Self.Combat.BlocksJump) return;
        if (!v.Grounded)
        {
            if (VoidGuard.Active(v) && v.Dy < -40 && gap < 90 && !v.Self.Abilities.HasDoubleJumped
                && v.MyVel.Y > -25 && !_last.Space && f >= _next[Jump] && _quiet > 90)
            {
                input.Space = true;
                _jumpUntil = f + 10;
            }
            return;
        }
        float feet = v.Self.Body.Bounds.Bottom;

        bool room = _ledge.RimDistance(v, v.Me.X, feet, d, 10) > 88;
        if (f - _dashAt > 26 && !expect && !_last.Space && f >= _next[Jump] && f >= _next[Shift]
            && room && !v.Self.Abilities.HasDashed && _eyes.IncomingProj == null
            && (gap > 300 || gap is > 60 and < 87 && ApexSense.CanAttack(v) || _quiet > 160 && gap > 90)
            && !v.FirstSolidAlong(v.Me, v.Me + new Vector2(55 * d, -13)).HasValue)
        {
            input.Shift = input.Space = true;
            input.MouseWorldPosition = v.Me + new Vector2(100 * d, -27);
            _dashAt = f;
            return;
        }
        _stuck = MathF.Abs(v.MyVel.X) < 9 ? _stuck + 1 : 0;
        if (!_last.Space && f >= _next[Jump] && (room && _stuck >= 9
            || room && v.Dy < -30 && gap < 45 || VoidGuard.Active(v) && _stuck > 18))
        {
            _jumpUntil = f + 12;
            input.Space = true;
            _stuck = 0;
        }
    }

    // Count final edges, including recovery, spike clearing and the picker.
    // The poll clock and these timestamps survive changes of player life.
    private void Limit(ref PlayerInput i, int frame)
    {
        void Check(int key, ref bool down, bool held)
        {
            if (held || !down) return;
            if (_next[key] > frame) down = false;
            else _next[key] = frame + 5;
        }
        Check(Click, ref i.LeftClick, _last.LeftClick);
        Check(Shift, ref i.Shift, _last.Shift);
        Check(Jump, ref i.Space, _last.Space);
        Check(3, ref i.Left, _last.Left);
        Check(4, ref i.Right, _last.Right);
        Check(5, ref i.Up, _last.Up);
        Check(6, ref i.Down, _last.Down);
        Check(Place, ref i.RightClick, _last.RightClick);
        Check(8, ref i.F, _last.F);
        Check(9, ref i.R, _last.R);
        Check(10, ref i.P, _last.P);
        Check(11, ref i.Num1, _last.Num1);
        Check(12, ref i.Num2, _last.Num2);
        Check(13, ref i.Num3, _last.Num3);
        Check(14, ref i.Num4, _last.Num4);
        Check(15, ref i.Num5, _last.Num5);
    }
}
