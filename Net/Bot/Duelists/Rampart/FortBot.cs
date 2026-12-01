using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Shared brain for the fortress duelist family (Rampart, Citadel, Vanguard).
//
// Same utility-selector skeleton as BrawlerBotInputSource — raw PlayerInput out — with
// two differences:
//   * Perception goes through DelayedPerception (ReactionFrames stale); the opponent's
//     HP (on the HUD) is the one live read.
//   * Locomotion holds a FORT instead of chasing: a home column ringed with a spiked
//     floor (RampartSpikeMoat), held while crystal waves go out at range and melee
//     answers whoever walks onto the spikes. The fort relocates toward a passive
//     opponent and pushes into melee after QuietFrames without damage.
public abstract class FortBot : IRemoteInputSource, IAttackPacedBot
{
    public int   ReactionFrames = 8;

    private const int   JumpHoldFrames = 14;
    private const int   StuckFrames    = 10;
    private const float StuckSpeed     = 8f;

    public IReadOnlyList<BotManeuver> Maneuvers => _maneuvers;
    public BotManeuver Active => _active;
    public readonly Dictionary<string, int> Starts = new();
    public readonly SpikeGuard Spikes = new();
    // Attack cadence (Net/Bot/AttackPacing.cs): 1 = stock. Set before the first Poll.
    private readonly AttackPacing _pacing = new();
    public float AttackCooldownScale { get => _pacing.Scale; set => _pacing.Scale = value; }
    public readonly RampartSense Sense = new();
    public readonly HashSet<string> Disabled = new();   // ablation (tests)
    // Diagnostics (tests/tuning): opponent HP lost / own HP lost, credited to the
    // maneuver that started most recently (within CreditFrames), else "-".
    public readonly Dictionary<string, float> Dealt = new(), Taken = new(), DealtBySize = new();
    private const int CreditFrames = 90;
    private string _lastName = "-";
    private float _tHp = -1f, _myHp = -1f;

    protected readonly Random Rng;
    private readonly int _selfIndex;
    private List<BotManeuver> _maneuvers = new();
    private readonly BotView _view = new();
    private readonly DelayedPerception _perception = new();

    private BotManeuver _active;
    private int   _jumpFrames, _jumpRelease, _stuck;
    private float _lastDamage;
    private PlayerInput _prev;
    private int   _sinceAttack = int.MaxValue / 2, _sinceManeuver;

    // Fort locomotion parameters.
    public float HomeSlack     = 0.6f * Chunk.TileSize;
    public float AdvanceGap    = 16f * Chunk.TileSize;
    public int   AdvanceFrames = 90;
    public float AdvanceTo     = 10f * Chunk.TileSize;
    public int   QuietFrames   = 300;
    private int  _farFrames, _quiet;
    private bool _pushing;
    private float _hpSum = 10f;

    protected FortBot(int seed, int selfIndex)
    {
        Rng = new Random(seed);
        _selfIndex = selfIndex;
        _view.Rng = Rng;
    }

    protected void SetManeuvers(List<BotManeuver> maneuvers) => _maneuvers = maneuvers;

    // Against a crystal wave, forts raise a 2-tall kerb (shatters the wave without
    // sealing anyone in) and don't wall up proactively on approach.
    protected static WallUpManeuver MakeFortWallUp() => new() { CrystalHeight = 2, ApproachUtility = 0f };

    // Subclass hooks.
    protected virtual bool ShouldSkip(BotManeuver m, BotView v) => false;
    protected virtual bool SuspendsLocomotion(BotManeuver m) => m.OwnsLocomotion;
    protected virtual void AfterStep(BotView v, ref PlayerInput input) { }
    protected virtual void OnFinish() { }
    protected virtual void OnPerceived(BotView v, DelayedPerception.Sample s) { }
    protected virtual bool PreUpdateHome(BotView v, ref int quiet) => false;

    public PlayerInput Poll(Simulation sim, int frame)
    {
        if (sim.Player == null || sim.SecondaryPlayers.Count < 1) return default;
        var v = Perceive(sim, frame);
        var input = new PlayerInput { MouseWorldPosition = v.TargetPos };

        float damage = v.Self.Combat.DamageTaken;
        if (damage < _lastDamage) { _lastDamage = 0f; Sense.HomeSet = false; }   // respawned: new fort at the spawn
        if (damage > _lastDamage && _active != null) { _active.Abort(v, ref input); Finish(); }
        _lastDamage = damage;

        foreach (var m in _maneuvers) if (m.CooldownLeft > 0) m.CooldownLeft--;
        _pacing.Tick();
        Credit(v);

        if (_active == null)
        {
            BotManeuver best = null; float bestScore = 0f;
            foreach (var m in _maneuvers)
            {
                if (m.CooldownLeft > 0 || _pacing.Blocks(m.IsAttack) || Disabled.Contains(m.Name)) continue;
                if (ShouldSkip(m, v)) continue;
                float sc = m.Score(v);
                if (sc > bestScore) { best = m; bestScore = sc; }
            }
            if (best != null)
            {
                _active = best;
                _sinceManeuver = 0; v.FramesSinceManeuver = 0;
                Starts[best.Name] = Starts.GetValueOrDefault(best.Name) + 1;
                _lastName = best.Name;
                best.Begin(v);
            }
        }

        if (_active == null || !SuspendsLocomotion(_active)) Locomote(v, ref input);
        else { _jumpFrames = 0; _stuck = 0; }

        if (_active != null && !_active.Step(v, ref input)) Finish();

        AfterStep(v, ref input);

        Spikes.Apply(v, ref input);   // shared spike sense, last pass (Net/Bot/SpikeGuard.cs)
        bool edge = (input.LeftClick && !_prev.LeftClick) || (input.RightClick && !_prev.RightClick);
        _sinceAttack = edge ? 0 : _sinceAttack + 1;
        _sinceManeuver++;
        _prev = input;
        return input;
    }

    private void Credit(BotView v)
    {
        float th = v.TargetHealth, mh = v.Self.Health;
        string who = _sinceManeuver <= CreditFrames || _active != null ? _lastName : "-";
        if (_tHp >= 0f && th < _tHp) { Dealt[who] = Dealt.GetValueOrDefault(who) + (_tHp - th); string k = $"{_tHp - th:F2}"; DealtBySize[k] = DealtBySize.GetValueOrDefault(k) + 1; }
        if (_myHp >= 0f && mh < _myHp) Taken[who] = Taken.GetValueOrDefault(who) + (_myHp - mh);
        _tHp = th; _myHp = mh;
    }

    private void Finish()
    {
        _active.CooldownLeft = _pacing.CooldownOnFinish(_active.Cooldown, _active.IsAttack);
        _active = null;
        OnFinish();
    }

    private BotView Perceive(Simulation sim, int frame)
    {
        var v = _view;
        v.Sim = sim;
        v.Self = BotDuel.Self(sim, _selfIndex);
        v.Target = BotDuel.Opponent(sim, _selfIndex);   // read only for Health (HUD)
        v.Frame = frame;
        v.Me = v.Self.Body.Position;
        v.MyVel = v.Self.Body.Velocity;
        v.Previous = _prev;
        v.FramesSinceAttack = _sinceAttack;
        v.FramesSinceManeuver = _sinceManeuver;

        var s = _perception.RecordAndPopulate(v, ReactionFrames, out var smoothVel);
        Sense.TargetVelSmooth = smoothVel;
        Sense.TargetGrounded  = s.Grounded;
        Sense.TargetHelpless  = s.Helpless;
        OnPerceived(v, s);
        UpdateHome(v);
        return v;
    }

    private void UpdateHome(BotView v)
    {
        var s = Sense;
        if (!s.HomeSet)
        { s.HomeX = v.Me.X; s.HomeSet = true; }
        float adx = MathF.Abs(v.Dx);
        float closing = -s.TargetVelSmooth.X * v.Toward;   // px/s, + = coming at us
        bool covered = PreUpdateHome(v, ref _quiet);
        // Out of reach and NOT coming: go to them (in a step, re-planting each time).
        _farFrames = !covered && adx > AdvanceGap && closing < 15f ? _farFrames + 1 : 0;
        if (_farFrames > AdvanceFrames && v.Grounded)
        {
            s.HomeX = v.TargetPos.X - v.Toward * AdvanceTo;
            _farFrames = 0;
        }
        // Walking out to them and they started coming: plant the fort right here, so the
        // carpet has time to grow before they arrive.
        if (!_pushing && adx > 9f * Chunk.TileSize && closing > 30f && v.Grounded
            && MathF.Abs(s.HomeX - v.Me.X) > 2f * Chunk.TileSize)
            s.HomeX = v.Me.X;

        // Anti-stall: nobody has lost HP for QuietFrames (two forts staring, waves eaten by
        // kerbs) ⇒ push the fort forward into melee range. A fortress has to keep fighting.
        float hpSum = v.Self.Health + v.TargetHealth;
        if (MathF.Abs(hpSum - _hpSum) > 1e-4f && hpSum < _hpSum) { _quiet = 0; _pushing = false; }
        else _quiet++;
        _hpSum = hpSum;
        if (adx < 5f * Chunk.TileSize) _pushing = false;
        if (_quiet > QuietFrames && adx > 5f * Chunk.TileSize)
        {
            s.HomeX = v.Me.X + v.Toward * MathF.Min(adx - 3f * Chunk.TileSize, 10f * Chunk.TileSize);
            _pushing = true;
            _quiet = QuietFrames / 2;
        }
    }

    private void Locomote(BotView v, ref PlayerInput input)
    {
        float off = Sense.HomeX - v.Me.X;
        int dir = MathF.Abs(off) > HomeSlack ? (off > 0 ? 1 : -1) : 0;
        // Don't walk INTO a target that is standing between us and home: fight it there.
        if (dir == v.Toward && MathF.Abs(v.Dx) < 3f * Chunk.TileSize) dir = 0;
        if (dir != 0) BotInput.Move(ref input, dir);

        if (dir != 0 && MathF.Abs(v.MyVel.X) < StuckSpeed) _stuck++; else _stuck = 0;
        if (_jumpFrames > 0) { input.Space = true; _jumpFrames--; if (_jumpFrames == 0) _jumpRelease = 4; }
        else if (_jumpRelease > 0) _jumpRelease--;
        else if (v.Grounded && _stuck >= StuckFrames)
        {
            input.Space = true; _jumpFrames = JumpHoldFrames - 1; _stuck = 0;
        }
        if (!v.Grounded && dir != 0) BotInput.Move(ref input, dir);
    }
}

// The stale facts about the opponent the brain derives each Poll, shared with the
// fort maneuvers (which must not read the opponent's object for anything but HP).
public sealed class RampartSense
{
    public bool    TargetGrounded;
    public bool    TargetHelpless;
    public Vector2 TargetVelSmooth;
    public float   HomeX;      // the fort's column (world x)
    public bool    HomeSet;
}
