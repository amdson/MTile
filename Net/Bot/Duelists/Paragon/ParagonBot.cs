using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Paragon: flagship grandmaster bot synthesizing the strongest micro-defense, fissure
// traversal, terrain trapping, crystal/foam avalanches, rim/spike grab-throws, clod
// slings, and coordinated aerials across the roster — with an explicit anti-repetition
// & combo-synergy selector across neutral/setup tools for diverse, expressive play.
//
// 100% fairness-compliant:
//   * 8-frame reaction delay via ApexSense (WaitForHistory = true)
//   * No hidden sim writes — pure PlayerInput output
//   * SpikeGuard + VoidGuard + SeedBar safety + strict 14-button 12 presses/s cap last
public sealed class ParagonBot : IRemoteInputSource, IAttackPacedBot
{
    public static readonly DuelBot Create = (self, seed) => new ParagonBot(seed, self);

    private const int T = Chunk.TileSize;
    private readonly int _side;
    private readonly BotView _view;
    private readonly ApexSense _sense = new()
    {
        WaitForHistory = true,
        Planting       = false,
        Void           = new VoidGuard { DropTiles = 16, MaxJumpGapTiles = 7 },
    };
    private readonly SpikeGuard    _spikes   = new();
    private readonly AstraCrossing _crossing = new();
    private readonly AttackPacing  _pace     = new();
    private readonly ParagonPlan   _plan;

    private readonly BotManeuver[]    _moves;
    private readonly EdgeThrow        _throw;
    private readonly ParagonCrystalStrip _strip;
    private readonly ParagonWallBuild    _wall;
    private readonly ParagonWave         _wave;
    private readonly EdgeSling        _sling;
    private readonly ApexClodThrow    _clod;
    private readonly ParagonAirSpike  _airSpike;
    private readonly ParagonStandoff  _standoff;
    private readonly ParagonParryStab _parryStab;
    private readonly ParagonHeal      _heal;

    private BotManeuver _active;
    private PlayerInput _previous;
    private bool _inCrossing;
    private int  _idle, _quiet, _watch, _stuck, _jump, _dashAt = -100, _sincePress = 999, _sinceMove;
    private float _hp, _enemyHp, _gap;
    private float _taken;   // damage taken this life; it only falls on a respawn (a heal raises HP too)
    private bool _reserveGuard;

    // Diverse-play tracking across the 4 neutral/setup families (CrystalStrip, WallTrap,
    // Wave, Clod) so Paragon naturally rotates its full toolkit without ever throttling
    // close-quarters lethal punishes (Grab, Melee, Aerial) or reflex defense.
    private enum Family { None, Reflex, Melee, Aerial, Grab, CrystalStrip, WallTrap, Wave, Clod, Breach }
    private Family _lastSetup    = Family.None;
    private Family _prevSetup    = Family.None;
    private int    _setupStreak;
    private int    _lastStripFrame = -999;
    private int    _lastWallFrame  = -999;
    private int    _lastWaveFrame  = -999;

    // Read-only telemetry for tests & diversity diagnostics.
    public int UsesMelee, UsesAerial, UsesGrab, UsesCrystalStrip, UsesWallTrap, UsesWave, UsesClod, UsesBreach;

    public float AttackCooldownScale { get => _pace.Scale; set => _pace.Scale = value; }
    internal ApexSense Sense => _sense;
    internal ParagonPlan Plan => _plan;
    internal ParagonHeal Healing => _heal;

    // Ablation: turn one part of the plan layer off (heal / deny / siege / finish).
    public ParagonBot Set(string knob, bool on)
    {
        switch (knob)
        {
            case "heal":   _plan.HealOn   = on; break;
            case "getaway": _plan.GetawayOn = on; break;
            case "deny":   _plan.DenyOn   = on; break;
            case "siege":  _plan.SiegeOn  = on; break;
            case "finish": _plan.FinishOn = on; break;
            case "standoff":  _standoff.Enabled  = on; break;
            case "parrystab": _parryStab.Enabled = on; break;
            default: throw new ArgumentException($"unknown knob '{knob}'");
        }
        return this;
    }
    internal string Active => _active?.Name ?? (_inCrossing ? "AstraCrossing" : "-");

    public ParagonBot(int seed = 1, int selfIndex = 0)
    {
        _side = selfIndex;
        _view = new BotView { Rng = new Random(seed) };
        _plan     = new ParagonPlan(_sense);
        _throw    = new EdgeThrow(_sense);
        _strip    = new ParagonCrystalStrip(_sense);
        _wall     = new ParagonWallBuild(_sense, _plan);
        _wave     = new ParagonWave(_sense);
        _sling    = new EdgeSling(_sense);
        _clod     = new ApexClodThrow(_sense) { FinishDrag = true };
        _airSpike = new ParagonAirSpike(_sense);
        _standoff  = new ParagonStandoff(_sense, _plan) { Enabled = false };
        _parryStab = new ParagonParryStab(_sense);
        _heal      = new ParagonHeal(_sense, _plan);

        _moves = new BotManeuver[]
        {
            // Reflex defense (preempts any non-reflex maneuver cleanly)
            new EscapeGrabManeuver(),
            new ApexClodDodge(_sense),
            new ApexParry(_sense) { ProjectileLead = 3.5f, TrackCore = true },
            new ApexSiegeDodge(),
            new ApexTntReact(_sense),

            // Full diverse offensive & positional kit
            _throw,
            _wall,
            _strip,
            _wave,
            _airSpike,
            _standoff,
            _heal,
            _parryStab,
            new EdgeKick(_sense),
            new PivotSlash(_sense),
            new ApexAirCombat(_sense),
            _sling,
            new ApexStab(_sense),
            _clod,
            new PivotPursuit(_sense),
            new BreachManeuver { StuckNeeded = 20, MaxFrames = 26 },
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
            _inCrossing = false;
        }
        _quiet   = v.TargetHealth < _enemyHp ? 0 : _quiet + 1;
        _enemyHp = v.TargetHealth;
        _hp      = v.MyHealth;
        _taken = v.Self.Combat.DamageTaken;
        ReadField(v);

        // Continue committed fissure crossing unless grabbed or a point-blank DownAir spike opens.
        _inCrossing = !v.Self.Combat.GrabbedActive && _crossing.Continue(v, ref input);
        if (_inCrossing)
        {
            if (_airSpike.CooldownLeft == 0 && _airSpike.Score(v) >= 1.85f)
            {
                _inCrossing = false;
                StartManeuver(v, _airSpike, ref input);
                if (!_active.Step(v, ref input)) Finish();
            }
        }
        else
        {
            Choose(v, ref input);
            if (_active == null || !_active.OwnsLocomotion) Move(v, ref input);
            else _jump = _stuck = 0;
            if (_active != null && !_active.Step(v, ref input)) Finish();
        }

        // Keep seed bar off and apply safety guards + human rate cap LAST.
        if (v.Self.SeedBarActive) input.F = true;
        _spikes.Apply(v, ref input);
        if (!_inCrossing && NeedsVoidGuard(v, input))
            _sense.Void.Apply(v, ref input);
        Limit(frame, ref input);

        _sincePress = (input.LeftClick && !_previous.LeftClick) || (input.RightClick && !_previous.RightClick)
            ? 0 : _sincePress + 1;
        _idle = input.Left || input.Right || input.Shift || input.LeftClick || input.RightClick || input.Space
            ? 0 : _idle + 1;
        _sinceMove++;
        _previous = input;
        return input;
    }

    private bool NeedsVoidGuard(BotView v, PlayerInput input)
    {
        if (!_sense.OnVoidStage) return false;
        if (v.Grounded || (input.Space && input.Shift) || v.Self.Combat.Helpless) return true;
        float drift = Math.Clamp(v.MyVel.X * 0.35f, -75f, 75f);
        return !VoidGuard.OverFloor(v, v.Me.X, v.Me.Y)
            || !VoidGuard.OverFloor(v, v.Me.X + drift, v.Me.Y)
            || !VoidGuard.OverFloor(v, v.Me.X + v.Toward * 30f, v.Me.Y);
    }

    private void ReadField(BotView v)
    {
        var s = _sense;
        float feet = v.Self.Body.Bounds.Bottom;
        s.OnVoidStage    = VoidGuard.Active(v);
        s.RimLeft        = s.Void.RimDistance(v, v.Me.X, feet, -1);
        s.RimRight       = s.Void.RimDistance(v, v.Me.X, feet, 1);
        s.MyBack         = v.Toward == 1 ? s.RimLeft : s.RimRight;
        s.TargetOffStage = !VoidGuard.OverFloor(v, v.TargetPos.X, v.TargetPos.Y);
        s.TargetBack     = s.TargetOffStage ? 0f : s.Void.RimDistance(v, v.TargetPos.X,
            v.TargetPos.Y + feet - v.Me.Y, v.Toward);
        _gap          = s.PredictedGap(v, 5);
        _plan.Update(v, _gap);
        _watch        = s.Action == nameof(BlockGrabAction) ? 18 : Math.Max(0, _watch - 1);
        _reserveGuard = _watch > 0 && _gap is > 85f and < 265f && _quiet < 150;
        _clod.RepeatFrames = s.OpponentUsesClods ? 2 : 14;
        _clod.DigBehind    = s.MyBack > 6 * T && (s.Closing(v) < 20f || s.TargetPinned);
    }

    private Family Classify(BotManeuver m)
    {
        if (m is EscapeGrabManeuver or ApexParry or ApexClodDodge or ApexSiegeDodge or ApexTntReact)
            return Family.Reflex;
        if (m == _throw) return Family.Grab;
        if (m == _strip) return Family.CrystalStrip;
        if (m == _wall)  return Family.WallTrap;
        if (m == _wave)  return Family.Wave;
        if (m == _sling || m == _clod) return Family.Clod;
        if (m == _airSpike || m is EdgeKick or ApexAirCombat) return Family.Aerial;
        if (m is BreachManeuver) return Family.Breach;
        if (m == _heal) return Family.None;
        return Family.Melee;
    }

    private static bool IsSetupFamily(Family fam)
        => fam is Family.CrystalStrip or Family.WallTrap or Family.Wave or Family.Clod;

    private float DiversityDelta(BotView v, BotManeuver m, Family fam, float rawScore)
    {
        if (fam == Family.Reflex) return 0f;

        // Close-range lethal punishes and critical edge seals never get throttled.
        if (fam == Family.Grab && (_sense.TargetBack <= 10 * T || _sense.TargetOffStage)) return 0.14f;
        if (fam == Family.Melee && v.Self.Combat.GuardCharged) return 0.30f;
        if (fam == Family.Aerial && _sense.TargetOffStage) return 0.20f;
        if (fam == Family.WallTrap && _sense.TargetOffStage) return 0.12f;

        float delta = 0f;

        // Rotate neutral/setup families (CrystalStrip, WallTrap, Wave, Clod) so Paragon
        // constantly mixes spikes, waves, walls, and clods rather than spamming one tool.
        if (IsSetupFamily(fam))
        {
            if (fam == _lastSetup)
                delta -= MathF.Min(0.42f, 0.21f * Math.Max(1, _setupStreak));
            else if (fam == _prevSetup)
                delta -= 0.07f;
            else
                delta += 0.14f;
        }

        // Cross-system combo synergies:
        // 1. CrystalStrip -> Grab / Melee / Aerial to drive opponent into the crystal wave & thorns.
        if (v.Frame - _lastStripFrame <= 95 && fam is Family.Grab or Family.Melee or Family.Aerial)
            delta += 0.16f;
        // 2. WallTrap -> EdgeSling wall-rip or Grab wall-slam.
        if (v.Frame - _lastWallFrame <= 110 && (m == _sling || fam == Family.Grab))
            delta += 0.18f;
        // 3. Wave -> Aerial / Melee / Grab punish when they jump or retreat from the wave.
        if (v.Frame - _lastWaveFrame <= 110 && fam is Family.Aerial or Family.Melee or Family.Grab)
            delta += 0.15f;

        return rawScore + delta > 0.1f ? delta : 0f;
    }

    // What the plan makes of this move right now.
    private float PlanDelta(BotView v, BotManeuver m, Family fam)
    {
        if (fam == Family.Reflex) return 0f;
        switch (_plan.Now)
        {
            case ParagonPlan.Goal.Heal:
                // Nothing that walks into reach. What keeps them off, or busy at range, is fine.
                if (m == _standoff) return 0f;
                if (fam == Family.Melee && _gap > 60f || m is PivotPursuit) return -9f;
                if (fam == Family.WallTrap && _gap < 170f) return 0.45f;
                if (fam == Family.CrystalStrip && _gap < 150f) return 0.25f;
                return 0f;
            case ParagonPlan.Goal.Deny when _plan.Urgent:
                // Only what can touch them before the heal is through. Under a shield the chip of
                // a held block is enough (any HP lost starts them over) but a timed parry is not,
                // so what beats the shield outright comes first.
                if (fam is Family.WallTrap || fam == Family.CrystalStrip && _gap > 95f) return -9f;
                if (fam == Family.Clod) return 0.35f;
                if (_sense.TargetGuarding && (fam == Family.Grab || m is ApexStab)) return 0.4f;
                if (fam is Family.Melee or Family.Aerial) return 0.2f;
                return 0f;
            default:
                // Healing too far off to reach on foot: throw something.
                return _plan.DenyOn && _plan.FoeHealing && fam == Family.Clod ? 0.35f : 0f;
        }
    }

    private void Choose(BotView v, ref PlayerInput input)
    {
        BotManeuver best = null;
        float threshold = 0f;
        foreach (var m in _moves)
        {
            if (m.CooldownLeft > 0 || _pace.Blocks(m.IsAttack) || m == _active) continue;
            var fam = Classify(m);
            bool reflex = fam == Family.Reflex;
            if (_active != null && !reflex) continue;
            if (_active == _heal && m is ApexParry) continue;     // it raises the shield itself, still healing
            if (m is not EscapeGrabManeuver)
            {
                if (_active is EscapeGrabManeuver or ApexParry or ApexClodDodge || _throw.Holding(v)) continue;
                if (_reserveGuard && !reflex) continue;
                if ((m == _clod || m == _sling) && _gap < 105f && MathF.Abs(v.Dy) < 24f
                    && _sense.MyBack > 6 * T && !_sense.TargetOffStage && !_sense.TargetAttacking) continue;
                if (m is ApexStab && (_gap > 82f || _gap < 56f || !v.LineOfSight() || _sense.TargetAttacking)) continue;
                if (m == _clod && ((_gap < 92f && MathF.Abs(v.Dy) < 28f) || v.Previous.LeftClick)) continue;
            }

            float raw = m.Score(v);
            if (raw <= 0f) continue;
            float score = raw + DiversityDelta(v, m, fam, raw) + PlanDelta(v, m, fam);
            if (score <= 0f) continue;
            // Reflex defense preempts non-reflex actions cleanly (1.5f catches parry/dodge!).
            if (_active != null && score < 1.5f) continue;
            if (score > threshold) { best = m; threshold = score; }
        }
        if (best == null) return;
        StartManeuver(v, best, ref input);
    }

    private void StartManeuver(BotView v, BotManeuver best, ref PlayerInput input)
    {
        Stop(v, ref input);
        _active = best;
        _sinceMove = v.FramesSinceManeuver = 0;
        best.Begin(v);

        var fam = Classify(best);
        if (IsSetupFamily(fam))
        {
            if (fam == _lastSetup) _setupStreak++;
            else { _prevSetup = _lastSetup; _lastSetup = fam; _setupStreak = 1; }
        }

        switch (fam)
        {
            case Family.Melee:        UsesMelee++; break;
            case Family.Aerial:       UsesAerial++; break;
            case Family.Grab:         UsesGrab++; break;
            case Family.CrystalStrip: UsesCrystalStrip++; _lastStripFrame = v.Frame; break;
            case Family.WallTrap:     UsesWallTrap++; _lastWallFrame = v.Frame; break;
            case Family.Wave:         UsesWave++; _lastWaveFrame = v.Frame; break;
            case Family.Clod:         UsesClod++; break;
            case Family.Breach:       UsesBreach++; break;
        }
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
        int f = v.Frame;

        if (f == _dashAt + 1)
        {
            input.MouseWorldPosition = v.Me + new Vector2(100 * v.Toward, -27);
            input.Shift = true;
            BotInput.Move(ref input, v.Toward);
            return;
        }

        // Safe fissure crossing & dirt bridge extension on void stages.
        if (s.OnVoidStage && v.Grounded && !s.TargetOffStage && !v.Self.Combat.BlocksJump
            && s.IncomingProj == null && !_reserveGuard)
        {
            float rimAhead = s.Void.RimDistance(v, v.Me.X, v.Self.Body.Bounds.Bottom, v.Toward, 5);
            if (rimAhead <= 44f && _gap > 54f)
            {
                if (!_previous.Space && f >= _next[4] && !s.TargetAttacking
                    && _crossing.Start(v, s.Void, ref input))
                {
                    _inCrossing = true;
                    return;
                }
                if (_gap > 45f && (v.TargetGrounded || _quiet > 120)
                    && f >= _next[5] && f >= _next[7] && _crossing.Extend(v, ref input))
                    return;
            }
        }

        bool attack = s.TargetAttacking && !s.TargetHelpless;
        bool chase  = _quiet > 85 || s.TargetPinned || s.TargetGuarding || s.TargetRecovering
                   || s.TargetRanged || !v.LineOfSight() || MathF.Abs(v.Dy) > 23f;
        float pocket = attack ? 74f : chase ? 19f : 32f;
        if (_reserveGuard) pocket = 95f;
        if (MathF.Abs(v.Dy) > 28f && !s.TargetOffStage) pocket = 8f;
        if (s.TargetOffStage) pocket = 20f;
        bool healing = _plan.Now == ParagonPlan.Goal.Heal;
        if (healing) pocket = _plan.HealPocket;
        bool deny = _plan.Now == ParagonPlan.Goal.Deny && !attack;
        if (deny) pocket = 19f;

        int dir = _gap > pocket + 4f ? v.Toward : _gap < pocket - 6f ? -v.Toward : 0;
        if (dir == -v.Toward && (s.MyBack < 7 * T || s.WallBehind(v) || (chase && !attack && !healing))) dir = 0;
        if (dir == 0 && v.Facing != v.Toward && _gap < 80f) dir = v.Toward;

        if (dir != 0 && v.Grounded && (dir > 0 ? s.RimRight : s.RimLeft) <= 3 * T)
            dir = 0;

        // Agile dash-approach when closing mid-range with plenty of rim room.
        float rimRoom = s.OnVoidStage
            ? s.Void.RimDistance(v, v.Me.X, v.Self.Body.Bounds.Bottom, v.Toward, 10)
            : 200f;
        if (v.Grounded && dir == v.Toward && f - _dashAt > 26 && !_reserveGuard
            && !_previous.Space && f >= _next[4] && f >= _next[5]
            && rimRoom > 92f && !v.Self.Abilities.HasDashed && s.IncomingProj == null
            && !v.Self.Combat.BlocksJump
            && (_gap > (deny ? 90f : 250f) || (_gap is > 64f and < 90f && ApexSense.CanAttack(v)) || (_quiet > 135 && _gap > 90f))
            && !v.FirstSolidAlong(v.Me, v.Me + new Vector2(55f * v.Toward, -13f)).HasValue)
        {
            input.Shift = input.Space = true;
            input.MouseWorldPosition = v.Me + new Vector2(100 * v.Toward, -27);
            BotInput.Move(ref input, v.Toward);
            _dashAt = f;
            return;
        }

        _stuck = dir != 0 && MathF.Abs(v.MyVel.X) < 7f ? _stuck + 1 : 0;
        if (_idle >= 55 && v.Grounded && !v.Self.Combat.BlocksJump)
        {
            dir = 0;
            _jump = 18;
        }
        if (v.Grounded && _jump == 0 && !_previous.Space && !v.Self.Combat.BlocksJump &&
            (_stuck >= 11 || (v.Dy < -28f && _gap < 67f && !s.TargetOffStage)))
        {
            _jump = 15;
            _stuck = 0;
        }
        if (_jump > 0) { input.Space = true; _jump--; }
        BotInput.Move(ref input, dir);
    }

    // Strict 14-button 12 presses/s human rate cap — runs LAST after all guards.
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

// Forward-rippling 3–4 cell crystal spike wave (Shift+RMB): root placed near self,
// chaining forward toward the opponent (with a 1-cell upward spire tip when they are
// jumping/elevated) so the crystal wave sweeps into them and leaves rooting thorns.
internal sealed class ParagonCrystalStrip(ApexSense sense) : BotManeuver
{
    private const int T = Chunk.TileSize;
    private Point[] _cells;
    private int _step;
    public override int Cooldown => 65;
    public override bool OwnsLocomotion => true;
    public override bool IsAttack => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.Previous.RightClick || v.Previous.LeftClick || sense.IncomingProj != null ||
            v.Self.Combat.BlocksAttack || v.Self.Combat.HitstunActive || v.Self.Combat.GuardCharged ||
            (sense.TargetAttacking && v.Dist < 85f)) return 0f;

        var m = v.Self.Abilities.Meters;
        float gap = sense.PredictedGap(v, 4);
        if (gap < 48f || gap > 165f || MathF.Abs(v.Dy) > 54f || !m.CanAfford(TileType.Spike)) return 0f;

        var me = BotView.Cell(v.Me);
        int dir = v.Toward;
        int row = BarrierPlanner.GroundRow(v, me.X, me.Y, 5);
        if (row < 0) return 0f;

        int sx = me.X + dir * (gap < 54f ? 1 : 2);
        int sy = BarrierPlanner.GroundRow(v, sx, row - 2, 6) - 1;
        if (sy < 0 || !v.Sim.Chunks.GetCellState(sx, sy).IsOpen() ||
            !BarrierPlanner.InReach(v.Me, new Point(sx, sy))) return 0f;

        int maxLen = Math.Min(4, Math.Max(2, (int)(m.BuildMove / MaterialStrengths.SpikeBuildCost)));
        var pts = new List<Point>(maxLen) { new Point(sx, sy) };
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
        if (pts.Count < 2) return 0f;
        _cells = pts.ToArray();
        return sense.TargetGuarding || sense.TargetPinned ? 1.84f : 1.72f;
    }

    public override void Begin(BotView v) => _step = 0;

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (_cells == null || _step >= _cells.Length || !v.Self.Abilities.Meters.CanAfford(TileType.Spike))
            return false;
        BarrierPlanner.PressPicker(ref input, TileType.Spike);
        input.Shift = input.RightClick = true;
        input.MouseWorldPosition = BotView.CellCenter(_cells[_step++]);
        return _step < _cells.Length;
    }
}

// Terrain constraint walls & fissure bridges (Stone seal walls + Dirt bridges).
internal sealed class ParagonWallBuild(ApexSense sense, ParagonPlan plan) : BotManeuver
{
    private const int T = Chunk.TileSize;
    private int _wallAt, _bridgeAt, _step;
    private Point _start, _delta;
    private int _count;
    private TileType _material;
    public override int Cooldown => 20;
    public override bool OwnsLocomotion => true;
    public override bool IsAttack => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.Previous.RightClick || v.Previous.LeftClick || sense.IncomingProj != null ||
            v.Self.Combat.BlocksAttack || v.Self.Combat.HitstunActive || v.Self.Combat.GuardCharged ||
            (sense.TargetAttacking && v.Dist < 85f)) return 0f;

        var m = v.Self.Abilities.Meters;
        var me = BotView.Cell(v.Me);
        int dir = v.Toward;
        int row = BarrierPlanner.GroundRow(v, me.X, me.Y, 5);
        if (row < 0) return 0f;
        float gap = sense.PredictedGap(v, 4);

        if (sense.OnVoidStage && gap > 115f && v.Frame >= _bridgeAt && !sense.TargetOffStage && m.BuildMove >= 8f)
        {
            for (int i = 1; i <= 5; i++)
            {
                int x = me.X + dir * i;
                if (sense.Void.FloorAt(v, (x + 0.5f) * T, row * T)) continue;
                if (!v.Solid(x - dir, row)) break;
                for (int width = 2; width <= 7; width++)
                {
                    if (BarrierPlanner.GroundRow(v, x + width * dir, row - 3, 7) < 0) continue;
                    return Stroke(new Point(x, row), new Point(dir, 0), width, TileType.Dirt, 1.91f);
                }
                break;
            }
        }

        bool cover = plan.Now == ParagonPlan.Goal.Heal && gap is > 90f and < 260f;   // something to heal behind
        if (v.Frame >= _wallAt && gap > 54f && m.BuildMove >= 12f &&
            (cover || sense.TargetOffStage || sense.TargetPinned || v.Dy > 15f || sense.TargetRanged))
        {
            int offset = Math.Clamp((int)(gap / T) - 2, 3, 5);
            for (int i = offset; i >= (cover ? 4 : 3); i--)
            {
                int x = me.X + dir * i;
                int y = BarrierPlanner.GroundRow(v, x, row - 2, 5) - 1;
                if (y < 0 || !v.Sim.Chunks.CanRequestTile(x, y) || !BarrierPlanner.InReach(v.Me, new Point(x, y))) continue;
                if (gap > 135f && !cover && !sense.TargetOffStage && !sense.TargetRanged) break;
                return Stroke(new Point(x, y), new Point(0, -1), 4, TileType.Stone,
                    sense.TargetOffStage || v.Dy > 15f || (sense.TargetPinned && gap < 105f) ? 1.89f : 1.48f);
            }
        }
        return 0f;
    }

    private float Stroke(Point start, Point delta, int count, TileType type, float value)
    {
        _start = start; _delta = delta; _count = count; _material = type;
        return value;
    }

    public override void Begin(BotView v)
    {
        _step = 0;
        if (_material == TileType.Dirt)  _bridgeAt = v.Frame + 75;
        if (_material == TileType.Stone) _wallAt   = v.Frame + 130;
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (!v.Self.Abilities.Meters.CanAfford(_material)) return false;
        BarrierPlanner.PressPicker(ref input, _material);
        input.Shift = input.RightClick = true;
        input.MouseWorldPosition = BotView.CellCenter(new Point(_start.X + _delta.X * _step, _start.Y + _delta.Y * _step));
        return ++_step < _count;
    }
}

// Dual-mode fast-charged avalanche: launches Spike Crystal Waves against on-stage
// grounded/guarding opponents and Foam Ring-Out Waves against off-stage / rim targets.
internal sealed class ParagonWave(ApexSense sense) : BotManeuver
{
    private readonly AvalancheLauncher _launcher = new() { PreferredMaterial = TileType.Spike, PullSpeed = 13f };
    private const int T = Chunk.TileSize;
    private int _side;
    private TileType _planned = TileType.Spike;
    public override int Cooldown => 75;
    public override bool IsAttack => true;
    public override bool OwnsLocomotion => true;

    public override float Score(BotView v)
    {
        if (!v.Grounded || v.Previous.RightClick || !ApexSense.CanAttack(v) ||
            v.Self.Abilities.Meters.Build < 36f || v.Self.Combat.GuardCharged ||
            sense.IncomingProj != null || MathF.Abs(v.Dx) is < 72f or > 700f ||
            v.Dy is < -220f or > 180f || sense.PredictedGap(v, 22) < 66f) return 0f;
        if (!Find(v, out _, out _)) return 0f;

        bool useCrystal = v.Self.Abilities.Meters.CrystalWaveReady
            && !sense.TargetOffStage
            && sense.TargetBack > 8 * T
            && MathF.Abs(v.Dy) < 55f
            && (sense.TargetGuarding || (v.TargetGrounded && MathF.Abs(v.Dx) <= 290f));
        _planned = useCrystal ? TileType.Spike : TileType.Foam;

        if (sense.TargetOffStage || sense.TargetBack <= 10 * T || sense.TargetGuarding) return 1.85f;
        return v.Dist > 235f || sense.TargetRanged || !v.LineOfSight() || useCrystal ? 1.56f : 0f;
    }

    private static bool Find(BotView v, out Vector2 origin, out Vector2 dir)
    {
        var tc = BotView.Cell(v.TargetPos);
        int lead = Math.Clamp(3 + (int)(-v.Toward * v.TargetVel.X * 0.45f / T), 2, 7);
        dir = Vector2.Normalize(new Vector2(v.Toward, -0.22f));
        for (int i = 0; i <= lead + 10; i++)
        {
            int k = i <= lead ? lead - i : i;
            int x = tc.X - k * v.Toward;
            if ((x - BotView.Cell(v.Me).X) * v.Toward < 3) continue;
            int y = BarrierPlanner.GroundRow(v, x, tc.Y - 5, 15);
            if (y < 0 || v.Solid(x, y - 1)) continue;
            origin = BotView.CellCenter(new Point(x, y - 1));
            for (int angle = 0; angle < 3; angle++)
            {
                dir = Vector2.Normalize(new Vector2(v.Toward, -0.22f - angle * 0.25f));
                if (AvalancheLauncher.FindChargePoint(v, origin, dir, 3 * T, out _)) return true;
            }
        }
        origin = default;
        return false;
    }

    public override void Begin(BotView v)
    {
        _side = v.Toward;
        _launcher.PreferredMaterial = _planned;
        Find(v, out var p, out var d);
        _launcher.Plan(v, p, d, _planned == TileType.Spike ? 22 : 20);
    }

    public override bool Step(BotView v, ref PlayerInput input)
    {
        if (!_launcher.Pulling && (v.Toward != _side || sense.PredictedGap(v, 2) < 54f
            || (sense.IncomingProj != null && sense.ProjEtaFrames <= 10f)))
        {
            _launcher.Cancel(ref input);
            return false;
        }
        return _launcher.Step(v, ref input) == AvalancheLauncher.Status.Running;
    }

    public override void Abort(BotView v, ref PlayerInput input) => _launcher.Cancel(ref input);
}

// Coordinated airborne DownAir spike: when airborne directly above an opponent (especially
// over a void edge or spike patch), drive straight down onto them with a downward slash!
internal sealed class ParagonAirSpike(ApexSense sense) : BotManeuver
{
    private int _age;
    public override int Cooldown => 22;
    public override bool IsAttack => true;
    public override bool OwnsLocomotion => false;

    public override float Score(BotView v)
    {
        if (v.Grounded || v.Previous.LeftClick || !ApexSense.CanAttack(v, 0)
            || v.Self.Combat.BlocksAttack || v.Self.Combat.HitstunActive) return 0f;
        var off = sense.Predicted(v, 3) - v.Me;
        if (off.Y < 16f || off.Y > 64f || MathF.Abs(off.X) > 30f) return 0f;
        if (!v.LineOfSight()) return 0f;
        return sense.TargetOffStage ? 2.15f : 1.84f;
    }

    public override void Begin(BotView v) => _age = 0;

    public override bool Step(BotView v, ref PlayerInput input)
    {
        _age++;
        var off = sense.Predicted(v, 2) - v.Me;
        input.MouseWorldPosition = v.Me + new Vector2(Math.Clamp(off.X, -18f, 18f), 85f);
        if (_age == 1) input.LeftClick = true;
        BotInput.Move(ref input, Math.Sign(off.X));
        return _age < 4 && !v.Grounded;
    }
}
