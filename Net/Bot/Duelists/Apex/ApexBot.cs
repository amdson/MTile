using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace MTile.Net;

// Apex — adaptive all-range duelist combining:
//   * 6-frame delayed perception & opponent habit read (ApexSense)
//   * Timed parry + counter against melee, dashes AND aged spitter shots (ApexParry)
//   * Long-reach low-lag CrouchSlash footsies + Sweet-Spot Charged Stab + 6f Grab (ApexCombat)
//   * SiegePod fort-breaker + Dirt-rooted Spitter/Thorns/Snapper + Spike Moat +
//     Cover Kerb + Foam Spike-Clearing + Plant Burying (ApexFort)
//
// Fairness: raw PlayerInput only, 6-frame delayed opponent perception (HUD HP live),
// <= 12 presses/s cap on LMB/Space, seeded System.Random, no mutable statics, no sim edits.
public sealed class ApexBot : IRemoteInputSource, IAttackPacedBot
{
    public static readonly DuelBot Create = (self, seed) => new ApexBot(seed, self);

    public readonly ApexSense  Sense = new();
    public readonly ApexGarden Garden;
    public readonly SpikeGuard Spikes = new();
    public readonly HashSet<string> Disabled = new();

    public readonly Dictionary<string, int>   Starts = new();
    public readonly Dictionary<string, float> Dealt  = new(), Taken = new();

    private readonly AttackPacing _pacing = new();
    public float AttackCooldownScale { get => _pacing.Scale; set => _pacing.Scale = value; }

    public IReadOnlyList<BotManeuver> Maneuvers => _maneuvers;
    public BotManeuver Active => _active;

    private readonly Random            _rng;
    private readonly int               _selfIndex;
    private readonly BotView           _view = new();
    private readonly List<BotManeuver> _maneuvers;
    private readonly ApexParry          _parry;
    private readonly ApexSiegeDodge     _siegeDodge;
    private readonly ApexCoverWall      _coverWall;
    private readonly EscapeGrabManeuver _escapeGrab;

    private BotManeuver _active;
    private PlayerInput _prev;
    private float _lastDamage;
    private int   _sinceAttack = int.MaxValue / 2, _sinceManeuver;
    private int   _lastLmbPress = -100, _lastSpacePress = -100;
    private int   _jumpFrames, _jumpRelease, _stuck;

    // Fort / anti-stall state.
    public float HomeSlack     = 0.6f * Chunk.TileSize;
    public float AdvanceGap    = 16f * Chunk.TileSize;
    public int   AdvanceFrames = 80;
    public float AdvanceTo     = 11f * Chunk.TileSize;
    public int   QuietFrames   = 270;
    public float SpitterCover  = 19f * Chunk.TileSize;
    private int  _farFrames, _quiet;
    private bool _pushing;
    private float _hpSum = 10f;

    // Diagnostics credit.
    private string _lastName = "-";
    private float  _tHp = -1f, _myHp = -1f;

    public ApexBot(int seed = 1, int selfIndex = 0)
    {
        _rng       = new Random(seed);
        _selfIndex = selfIndex;
        _view.Rng  = _rng;

        Garden      = new ApexGarden(Sense);
        _parry      = new ApexParry(Sense);
        _siegeDodge = new ApexSiegeDodge();
        _coverWall  = new ApexCoverWall(Sense);
        _escapeGrab = new EscapeGrabManeuver();

        _maneuvers = new List<BotManeuver>
        {
            _escapeGrab,
            _siegeDodge,
            _parry,
            new ApexGrab(Sense),
            new ApexAirCombat(Sense),
            _coverWall,
            new ApexCrouchSlash(Sense),
            new ApexStab(Sense),
            new ApexDashPunish(Sense),
            new ApexPlantBury(Sense),
            new ApexRetreat(Sense),
            new RampartCrystalWave(),
            new ApexFoamClear(Sense),
            Garden,
            new ApexSpikeMoat(Sense, Garden),
            new PulseManeuver(),
            new BreachManeuver(),
            new WallClimbManeuver(),
        };
    }

    private bool IsInterruptible(BotManeuver m)
        => m != null && m != _escapeGrab && m != _siegeDodge && m != _parry && m != _coverWall;

    public PlayerInput Poll(Simulation sim, int frame)
    {
        if (sim.Player == null || sim.SecondaryPlayers.Count < 1) return default;
        var v = Perceive(sim, frame);
        var input = new PlayerInput { MouseWorldPosition = Sense.Predicted(v, 2f) };

        float damage = v.Self.Combat.DamageTaken;
        if (damage < _lastDamage) { _lastDamage = 0f; Sense.HomeSet = false; }   // respawned
        if (damage > _lastDamage && _active != null && _active != _parry && _active != _escapeGrab)
        {
            _active.Abort(v, ref input);
            Finish();
        }
        _lastDamage = damage;

        foreach (var m in _maneuvers) if (m.CooldownLeft > 0) m.CooldownLeft--;
        _pacing.Tick();
        Credit(v);

        // Reactive interrupts: EscapeGrab, SiegeDodge, Crystal-Wave Kerb, and Parry preempt non-defensive work.
        if (IsInterruptible(_active))
        {
            BotManeuver urgent = null;
            if (!Disabled.Contains(_escapeGrab.Name) && _escapeGrab.CooldownLeft <= 0 && _escapeGrab.Score(v) > 0f)
                urgent = _escapeGrab;
            else if (!Disabled.Contains(_siegeDodge.Name) && _siegeDodge.CooldownLeft <= 0 && _siegeDodge.Score(v) > 0f)
                urgent = _siegeDodge;
            else if (!Disabled.Contains(_coverWall.Name) && _coverWall.CooldownLeft <= 0 && _coverWall.Score(v) >= 1.7f)
                urgent = _coverWall;
            else if (!Disabled.Contains(_parry.Name) && _parry.CooldownLeft <= 0 && _parry.Score(v) >= 1.75f
                     && _active is not ApexCrouchSlash && _active is not ApexGrab)
                urgent = _parry;

            if (urgent != null)
            {
                _active.Abort(v, ref input);
                Finish();
                Start(urgent, v);
            }
        }

        if (_active == null)
        {
            BotManeuver best = null; float bestScore = 0f;
            foreach (var m in _maneuvers)
            {
                if (m.CooldownLeft > 0 || _pacing.Blocks(m.IsAttack) || Disabled.Contains(m.Name)) continue;
                float sc = m.Score(v);
                if (sc > bestScore) { best = m; bestScore = sc; }
            }
            if (best != null) Start(best, v);
        }

        if (_active == null || !(_active.OwnsLocomotion || _active.Move.SuspendsStance))
            Locomote(v, ref input);
        else { _jumpFrames = 0; _stuck = 0; }

        if (_active != null && !_active.Step(v, ref input)) Finish();

        // Seed-bar safety invariant: never leave the seed bar selected outside ApexGarden's script.
        if (v.Self.SeedBarActive && Garden.SteppedFrame != v.Frame)
        {
            input.RightClick = false;
            input.Num1 = input.Num2 = input.Num3 = input.Num4 = input.Num5 = false;
            input.F = !v.Previous.F;
        }

        // Human input rate cap: <= 12 presses/s per button (>= 5 frames between press edges).
        if (input.LeftClick && !_prev.LeftClick)
        {
            if (frame - _lastLmbPress < 5) input.LeftClick = false; else _lastLmbPress = frame;
        }
        if (input.Space && !_prev.Space)
        {
            if (frame - _lastSpacePress < 5) input.Space = false; else _lastSpacePress = frame;
        }

        Spikes.Apply(v, ref input);

        bool edge = (input.LeftClick && !_prev.LeftClick) || (input.RightClick && !_prev.RightClick);
        _sinceAttack = edge ? 0 : _sinceAttack + 1;
        _sinceManeuver++;
        _prev = input;
        return input;
    }

    private void Start(BotManeuver m, BotView v)
    {
        _active = m;
        _sinceManeuver = 0;
        v.FramesSinceManeuver = 0;
        Starts[m.Name] = Starts.GetValueOrDefault(m.Name) + 1;
        _lastName = m.Name;
        m.Begin(v);
    }

    private void Finish()
    {
        _active.CooldownLeft = _pacing.CooldownOnFinish(_active.Cooldown, _active.IsAttack);
        _active = null;
    }

    private void Credit(BotView v)
    {
        float th = v.TargetHealth, mh = v.Self.Health;
        string who = _sinceManeuver <= 90 || _active != null ? _lastName : "-";
        if (_tHp >= 0f && th < _tHp) Dealt[who] = Dealt.GetValueOrDefault(who) + (_tHp - th);
        if (_myHp >= 0f && mh < _myHp) Taken[who] = Taken.GetValueOrDefault(who) + (_myHp - mh);
        _tHp = th; _myHp = mh;
    }

    private BotView Perceive(Simulation sim, int frame)
    {
        var v = _view;
        v.Sim                 = sim;
        v.Self                = BotDuel.Self(sim, _selfIndex);
        v.Target              = BotDuel.Opponent(sim, _selfIndex);
        v.Frame               = frame;
        v.Me                  = v.Self.Body.Position;
        v.MyVel               = v.Self.Body.Velocity;
        v.Previous            = _prev;
        v.FramesSinceAttack   = _sinceAttack;
        v.FramesSinceManeuver = _sinceManeuver;

        Sense.Record(v);
        UpdateHome(v);
        return v;
    }

    private void UpdateHome(BotView v)
    {
        var s = Sense;
        if (!s.HomeSet) { s.HomeX = v.Me.X; s.HomeSet = true; }

        float adx     = MathF.Abs(v.Dx);
        float closing = s.Closing(v);

        // If we have a live SiegePod of ours, step HomeX safely behind its blast disc right away!
        foreach (var pod in v.SiegePods)
        {
            if (pod.Owner != v.Self.Id) continue;
            float safeOffset = SiegeBlast.BlastRadius + PlayerCharacter.Radius + 2.5f * Chunk.TileSize;
            float distToPod  = MathF.Abs(v.Me.X - pod.Muzzle.X);
            if (distToPod < safeOffset)
            {
                int safeSide = pod.Aim.X >= 0f ? -1 : 1;
                s.HomeX = SafeHomeX(v, pod.Muzzle.X + safeSide * (safeOffset + Chunk.TileSize), safeSide);
            }
            _quiet = 0;
            return;
        }

        // Never park HomeX on an opposing spike column!
        if (IsSpikedColumn(v, s.HomeX))
            s.HomeX = SafeHomeX(v, s.HomeX, -v.Toward);

        // Covering spitter near home: hold our ground (and return to it if displaced).
        var cover = CoveringSpitter(v);
        if (cover == null && v.Grounded && adx > 5f * Chunk.TileSize)
        {
            var g = GardenInRange(v);
            if (g != null)
            {
                int side = v.TargetPos.X >= g.Body.Position.X ? 1 : -1;
                s.HomeX = g.Body.Position.X + side * 1.5f * Chunk.TileSize;
                cover = g;
            }
        }
        if (cover != null && cover.Growth < cover.GrowSeconds) _quiet = 0;

        // Relocate toward a passive far opponent.
        _farFrames = cover == null && adx > AdvanceGap && closing < 15f ? _farFrames + 1 : 0;
        if (_farFrames > AdvanceFrames && v.Grounded)
        {
            s.HomeX = v.TargetPos.X - v.Toward * AdvanceTo;
            _farFrames = 0;
        }
        if (!_pushing && adx > 9f * Chunk.TileSize && closing > 30f && v.Grounded
            && MathF.Abs(s.HomeX - v.Me.X) > 2f * Chunk.TileSize)
            s.HomeX = v.Me.X;

        // Anti-stall push: keep fights decisive!
        float hpSum = v.Self.Health + v.TargetHealth;
        if (MathF.Abs(hpSum - _hpSum) > 1e-4f && hpSum < _hpSum) { _quiet = 0; _pushing = false; }
        else _quiet++;
        _hpSum = hpSum;
        if (adx < 5f * Chunk.TileSize) _pushing = false;
        if (_quiet > QuietFrames && adx > 5f * Chunk.TileSize)
        {
            s.HomeX  = v.Me.X + v.Toward * MathF.Min(adx - 3f * Chunk.TileSize, 10f * Chunk.TileSize);
            _pushing = true;
            _quiet   = QuietFrames / 2;
        }
    }

    private PlantEntity GardenInRange(BotView v)
    {
        PlantEntity best = null; float bestD = float.MaxValue;
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && p.Seed == SeedKind.Spitter && !p.IsDead && !p.Spent && !p.Dormant && p.Owner == v.Self.Id)
            {
                float d = Vector2.Distance(p.Body.Position, v.TargetPos);
                if (d <= SpitterCover && d < bestD) { best = p; bestD = d; }
            }
        return best;
    }

    private PlantEntity CoveringSpitter(BotView v)
    {
        int home = (int)MathF.Floor(Sense.HomeX / Chunk.TileSize);
        foreach (var e in v.Sim.Entities)
            if (e is PlantEntity p && p.Seed == SeedKind.Spitter && !p.IsDead && !p.Spent && !p.Dormant && p.Owner == v.Self.Id
                && Math.Abs(p.CellX - home) <= Garden.NearTiles
                && Vector2.Distance(p.Body.Position, v.TargetPos) <= SpitterCover) return p;
        return null;
    }

    // Hybrid fort-holding + CrouchSlash-tip footsies locomotion.
    private void Locomote(BotView v, ref PlayerInput input)
    {
        float adx = MathF.Abs(v.Dx);
        int dir;

        if (adx <= 8.5f * Chunk.TileSize && MathF.Abs(v.Dy) <= 3.5f * Chunk.TileSize)
        {
            // Close / footsies band: hold CrouchSlash tip distance (~56 px), step in on
            // recovery/helpless, never walk into a live opposing swing!
            float desired = (Sense.TargetHelpless || Sense.TargetRecovering) ? 44f : 58f;
            if (Sense.TargetAttacking && adx < 68f)
                dir = Sense.WallBehind(v) ? 0 : -v.Toward;
            else if (adx > desired + 5f)
                dir = v.Toward;
            else if (adx < desired - 6f)
                dir = Sense.WallBehind(v) ? 0 : -v.Toward;
            else
                dir = 0;
        }
        else
        {
            // Mid / long range: hold the fort column (HomeX).
            float off = Sense.HomeX - v.Me.X;
            dir = MathF.Abs(off) > HomeSlack ? (off > 0 ? 1 : -1) : 0;
            if (dir == v.Toward && adx < 3.5f * Chunk.TileSize) dir = 0;
        }

        // Don't walk back into an imminent siege pod blast/lance!
        if (dir != 0 && ApexSiegeDodge.IsImminentDanger(v, v.Me + new Vector2(dir * 16f, 0f)))
            dir = 0;

        if (dir != 0) BotInput.Move(ref input, dir);

        if (dir != 0 && MathF.Abs(v.MyVel.X) < 8f) _stuck++; else _stuck = 0;
        if (_jumpFrames > 0) { input.Space = true; _jumpFrames--; if (_jumpFrames == 0) _jumpRelease = 4; }
        else if (_jumpRelease > 0) _jumpRelease--;
        else if (v.Grounded && (_stuck >= 10 || (v.Dy < -2.2f * Chunk.TileSize && adx < 5f * Chunk.TileSize)))
        {
            input.Space = true; _jumpFrames = 13; _stuck = 0;
        }
        if (!v.Grounded && dir != 0) BotInput.Move(ref input, dir);
    }

    private static bool IsSpikedColumn(BotView v, float worldX)
    {
        int gx = (int)MathF.Floor(worldX / Chunk.TileSize);
        int cy = (int)MathF.Floor(v.Me.Y / Chunk.TileSize);
        int g  = BarrierPlanner.GroundRow(v, gx, cy, 6);
        return g >= 0 && SpikeGuard.Hostile(v, gx, g);
    }

    private static float SafeHomeX(BotView v, float desiredX, int preferDir)
    {
        if (!IsSpikedColumn(v, desiredX)) return desiredX;
        int d = preferDir == 0 ? 1 : preferDir;
        for (int k = 1; k <= 10; k++)
        {
            float x1 = desiredX + d * k * Chunk.TileSize;
            if (!IsSpikedColumn(v, x1) && !v.Solid(new Vector2(x1, v.Me.Y))) return x1;
            float x2 = desiredX - d * k * Chunk.TileSize;
            if (!IsSpikedColumn(v, x2) && !v.Solid(new Vector2(x2, v.Me.Y))) return x2;
        }
        return desiredX;
    }
}
