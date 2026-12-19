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
public class ApexBot : IRemoteInputSource, IAttackPacedBot
{
    public static readonly DuelBot Create = (self, seed) => new ApexBot(seed, self);
    // The island version: the same brain plus VoidGuard (Net/Bot/VoidGuard.cs), so it stops
    // at the rim, keeps its fort column on the stage, and recovers when knocked off.
    public static readonly DuelBot CreateIsland = (self, seed) => new ApexBot(seed, self, voidAware: true);

    public readonly ApexSense  Sense = new();
    public readonly ApexGarden Garden;
    public readonly SpikeGuard Spikes = new();
    public readonly VoidGuard  Void;     // null for stock Apex
    // Island version only: use the rim (ring-outs, centre control, edge-guarding).
    public bool EdgePlay = true;
    public int  HomeRimTiles = 10;       // the fort column stays this far in from either rim
    // Press (island version): an opponent who hangs back gets walked down. After
    // PressPatience frames of them neither closing nor in footsies range, the fort column
    // moves to PressGap in front of them — past the centre-hold margin, right up to the rim
    // — so the fight happens with their back to the drop, where the rim throw, the
    // launching stab and the clod's core launch are ring-outs. They shake it off only by
    // coming forward for about a second.
    public bool  Press = true;
    public bool  Spacing
    {
        get => Sense.SpacingEnabled;
        set => Sense.SpacingEnabled = value;
    }
    public int   PressPatience = 45;
    public float PressRange = 4f * Chunk.TileSize;     // nearer than this is already a fight
    public float PressGap   = 8f * Chunk.TileSize;   // inside the 8.5-tile footsies band, so Locomote closes the rest
    public float RimStandPx   = 2.5f * Chunk.TileSize;  // stop this far in from a rim ahead
    public float PressSpacing = 80f;                    // px: stab tip and clod range, outside the ~56 px grab lunge
    public bool  Pressing => _hangFrames > PressPatience;
    private int  _hangFrames;
    public readonly HashSet<string> Disabled = new();
    // Plant seeds (ApexGarden)? Default BotRoster.PlantsByDefault. Off, the things that
    // waited on a garden (block charging, the long-range clod) stop waiting.
    public bool Plants
    {
        get => Sense.Planting;
        set { Sense.Planting = value; if (value) Disabled.Remove(nameof(ApexGarden)); else Disabled.Add(nameof(ApexGarden)); }
    }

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
    private readonly ApexParry                 _parry;
    private readonly ApexClodDodge             _clodDodge;
    private readonly ApexSiegeDodge            _siegeDodge;
    private readonly ApexTntReact              _tntReact;
    private readonly ApexCoverWall             _coverWall;
    private readonly EscapeGrabManeuver        _escapeGrab;
    private readonly AvalancheEdgePushManeuver _avalanche;
    private readonly ThornRotBreachManeuver    _thornBreach;

    private BotManeuver _active;
    private PlayerInput _prev;
    private float _lastDamage;
    private int   _sinceAttack = int.MaxValue / 2, _sinceManeuver;
    private int   _lastLmbPress = -100, _lastRmbPress = -100, _lastSpacePress = -100;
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

    public ApexBot(int seed = 1, int selfIndex = 0, bool voidAware = false)
    {
        if (voidAware) { Void = new VoidGuard(); Sense.Void = Void; }
        _rng       = new Random(seed);
        _selfIndex = selfIndex;
        _view.Rng  = _rng;

        Garden      = new ApexGarden(Sense);
        Plants      = BotRoster.PlantsByDefault;
        _parry       = new ApexParry(Sense);
        _clodDodge   = new ApexClodDodge(Sense);
        _siegeDodge  = new ApexSiegeDodge();
        _tntReact    = new ApexTntReact(Sense);
        _coverWall   = new ApexCoverWall(Sense);
        _escapeGrab  = new EscapeGrabManeuver();
        _avalanche   = new AvalancheEdgePushManeuver(Sense);
        _thornBreach = new ThornRotBreachManeuver(Sense);

        _maneuvers = new List<BotManeuver>
        {
            _escapeGrab,
            _siegeDodge,
            _tntReact,
            _clodDodge,
            _parry,
            new ApexGrab(Sense),
            new ApexAirCombat(Sense),
            _coverWall,
            new ApexCrouchSlash(Sense),
            new ApexStab(Sense),
            new ApexClodThrow(Sense),
            _avalanche,
            _thornBreach,
            new ApexBlockCharge(Sense, Garden),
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

    // Ablation knobs by name (eval harness): turn a named behaviour on or off.
    public virtual void Set(string knob, bool on)
    {
        switch (knob)
        {
            case "edge": EdgePlay = on; break;
            case "plants": Plants = on; break;
            case "press":  Press = on; break;
            case "spacing": Spacing = on; break;
            case "behind": Sense.CraterBehind = on; break;
            case "throw":  Sense.EdgeThrow = on; break;
            case "pin":    Sense.EdgePin = on; break;
            case "guard":  Sense.EdgeGuard = on; break;
            case "home":   HomeRimTiles = on ? 10 : -1; break;
            case "clod": if (on) Disabled.Remove(nameof(ApexClodThrow)); else Disabled.Add(nameof(ApexClodThrow)); break;
            case "avalanche": if (on) Disabled.Remove(nameof(AvalancheEdgePushManeuver)); else Disabled.Add(nameof(AvalancheEdgePushManeuver)); break;
            case "thornbreach": if (on) Disabled.Remove(nameof(ThornRotBreachManeuver)); else Disabled.Add(nameof(ThornRotBreachManeuver)); break;
            case "tnt": if (on) Disabled.Remove(nameof(ApexTntReact)); else Disabled.Add(nameof(ApexTntReact)); break;
            default: throw new ArgumentException($"unknown Apex knob '{knob}'");
        }
    }

    protected void AddManeuver(BotManeuver maneuver) => _maneuvers.Add(maneuver);

    protected virtual float Score(BotManeuver m, BotView v)
    {
        // Don't let plain BreachManeuver knock off our own still-rooting thorn before it roots!
        if (m is BreachManeuver)
        {
            var hit = v.FirstSolidAlong(v.Me, v.TargetPos);
            if (hit.HasValue)
            {
                var c = BotView.Cell(hit.Value);
                if (!v.Sim.Chunks.Rot.Has(c.X, c.Y) && ThornRotBreachManeuver.HasOwnRootingThornNear(v, c, 2, 2))
                    return 0f;
            }
        }
        return m.Score(v);
    }

    protected static bool IsSetup(BotManeuver m)
        => m is ApexSpikeMoat or RampartCrystalWave or ApexBlockCharge or ApexGarden;

    private bool IsInterruptible(BotManeuver m)
        => m != null && m != _escapeGrab && m != _siegeDodge && m != _tntReact && m != _clodDodge && m != _parry && m != _coverWall;

    public PlayerInput Poll(Simulation sim, int frame)
    {
        if (sim.Player == null || sim.SecondaryPlayers.Count < 1) return default;
        var v = Perceive(sim, frame);
        if (!Sense.Ready) return default;
        Plan(v);
        var input = new PlayerInput { MouseWorldPosition = Sense.Predicted(v, 2f) };

        float damage = v.Self.Combat.DamageTaken;
        if (damage < _lastDamage) { _lastDamage = 0f; Sense.HomeSet = false; _hangFrames = 0; }   // respawned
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
            else if (!Disabled.Contains(_tntReact.Name) && _tntReact.CooldownLeft <= 0 && _tntReact.Score(v) >= 2.2f)
                urgent = _tntReact;
            else if (!Disabled.Contains(_clodDodge.Name) && _clodDodge.CooldownLeft <= 0 && _clodDodge.Score(v) > 0f)
                urgent = _clodDodge;
            else if (!Disabled.Contains(_coverWall.Name) && _coverWall.CooldownLeft <= 0 && _coverWall.Score(v) >= 1.7f)
                urgent = _coverWall;
            else if (!Disabled.Contains(_parry.Name) && _parry.CooldownLeft <= 0 && _parry.Score(v) >= 1.75f
                     && (_parry.Score(v) >= 2.1f || (_active is not ApexCrouchSlash && _active is not ApexGrab)))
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
                // Walking someone down (or guarding the rim they fell past) is not the
                // time to stop and build: setup waits until the pressure is off.
                if ((Pressing || Sense.TargetOffStage) && IsSetup(m)) continue;
                float sc = Score(m, v);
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

        FilterInput(v, ref input);

        bool edge = (input.LeftClick && !_prev.LeftClick) || (input.RightClick && !_prev.RightClick);
        _sinceAttack = edge ? 0 : _sinceAttack + 1;
        _sinceManeuver++;
        _prev = input;
        return input;
    }

    protected virtual void FilterInput(BotView v, ref PlayerInput input)
    {
        int frame = v.Frame;
        // Human input rate cap: <= 12 presses/s per button (>= 5 frames between press edges).
        if (input.LeftClick && !_prev.LeftClick)
        {
            if (frame - _lastLmbPress < 5) input.LeftClick = false; else _lastLmbPress = frame;
        }
        if (input.RightClick && !_prev.RightClick)
        {
            if (frame - _lastRmbPress < 5) input.RightClick = false; else _lastRmbPress = frame;
        }
        if (input.Space && !_prev.Space)
        {
            if (frame - _lastSpacePress < 5) input.Space = false; else _lastSpacePress = frame;
        }

        Spikes.Apply(v, ref input);
        Void?.Apply(v, ref input);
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
        if (Sense.Ready && Void != null) UpdateEdge(v);
        return v;
    }

    protected virtual void Plan(BotView v)
    {
        UpdateHome(v);
        if (Void != null)
        {
            UpdatePress(v);
            Sense.HomeX = Void.ClampX(v, Sense.HomeX, EdgePlay && !Pressing ? HomeRimTiles : -1);
        }
    }

    // Where the rims are relative to both players (void stages only).
    private void UpdateEdge(BotView v)
    {
        var s = Sense;
        s.RimLeft = s.RimRight = s.MyBack = s.TargetBack = float.PositiveInfinity;
        s.TargetOffStage = false; s.OnVoidStage = false;
        if (!EdgePlay || !VoidGuard.Active(v)) return;
        s.OnVoidStage = true;
        float feet = v.Self.Body.Bounds.Bottom, foot = feet - v.Me.Y;
        s.RimLeft  = Void.RimDistance(v, v.Me.X, feet, -1);
        s.RimRight = Void.RimDistance(v, v.Me.X, feet, 1);
        s.MyBack   = v.Toward > 0 ? s.RimLeft : s.RimRight;
        s.TargetOffStage = !VoidGuard.OverFloor(v, v.TargetPos.X, v.TargetPos.Y);
        s.TargetBack = s.TargetOffStage ? 0f : Void.RimDistance(v, v.TargetPos.X, v.TargetPos.Y + foot, v.Toward);
    }

    private void UpdatePress(BotView v)
    {
        if (!EdgePlay || !Press || !VoidGuard.Active(v)) { _hangFrames = 0; return; }
        // Our own siege pod is about to fire: UpdateHome is holding us clear of it.
        foreach (var pod in v.SiegePods) if (pod.Owner == v.Self.Id) { _hangFrames = 0; return; }
        bool hanging = !Sense.TargetOffStage && MathF.Abs(v.Dx) > PressRange && Sense.Closing(v) < 15f;
        _hangFrames = hanging ? Math.Min(_hangFrames + 1, PressPatience + 60) : Math.Max(0, _hangFrames - 1);
        if (Pressing) Sense.HomeX = v.TargetPos.X - v.Toward * PressGap;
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

        // If a visible TNT explosive is ticking near HomeX, nudge HomeX clear of its blast disc.
        if (s.NearestTnt != null && s.NearestTnt.FuseRemaining <= 1.8f)
        {
            float safeR = s.NearestTnt.BlastRadius + PlayerCharacter.Radius + 24f;
            if (MathF.Abs(s.HomeX - s.NearestTnt.Body.Position.X) < safeR)
            {
                int safeSide = v.Me.X >= s.NearestTnt.Body.Position.X ? 1 : -1;
                s.HomeX = SafeHomeX(v, s.NearestTnt.Body.Position.X + safeSide * (safeR + Chunk.TileSize), safeSide);
            }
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

    // Hybrid fort-holding + dynamic velocity-aware footsies spacing.
    protected virtual int WalkDirection(BotView v)
    {
        float adx = MathF.Abs(v.Dx);
        int dir;

        if (Sense.TargetOffStage && Sense.EdgeGuard)
        {
            // Edge-guard: walk to the rim they have to come back over (VoidGuard stops us there).
            dir = adx > 2f * Chunk.TileSize ? v.Toward : 0;
        }
        else if (Spacing && adx <= 9.5f * Chunk.TileSize && MathF.Abs(v.Dy) <= 3.5f * Chunk.TileSize)
        {
            // Dynamic footsies spacing:
            //   * Account for 6-frame perception lag + reaction/startup via velocity-predicted gap.
            //   * Respect each opposing move's actual threat reach (jab 57, crouch 65, stab 80, dash 94).
            //   * Step cleanly outside counter-poke reach right after swinging or while on cooldown.
            //   * In neutral, weave smoothly across the jab/crouch-tip boundary (~55..69 px) to bait
            //     whiffs, then snap in to ~44..48 px on any whiff/guard/hitstun opening.
            float predGap = Sense.PredictedGap(v, 3f);
            float closing = Math.Clamp(Sense.Closing(v), -130f, 130f);
            bool wallBehind = Sense.WallBehind(v) || Sense.MyBack < 4f * Chunk.TileSize;
            bool opening = Sense.TargetHelpless || Sense.TargetRecovering || Sense.TargetGuarding;

            float threat = !Sense.TargetHelpless
                ? ApexSense.ThreatReach(Sense.Action, Sense.TargetDashing, Sense.TargetCharging)
                : 0f;

            if (threat > 0f && predGap < threat + 8f)
            {
                // Opponent is actively swinging, dashing, or holding a charge in range:
                // step out just past their hitbox so they whiff into our punish.
                dir = wallBehind ? 0 : -v.Toward;
            }
            else if (opening)
            {
                // Punish window: step crisply into grab / crouch-slash / stab sweet spot.
                float desired = Sense.TargetGuarding ? 42f : 48f;
                if (predGap > desired + 4f)      dir = v.Toward;
                else if (predGap < desired - 6f) dir = wallBehind ? 0 : -v.Toward;
                else                             dir = 0;
            }
            else
            {
                bool postSwing = _sinceAttack < 18 || !ApexSense.CanAttack(v, early: 1);
                // Neutral footsies pocket: outside opponent's GroundSlash1 (~53 px), right at
                // CrouchSlash tip (~58..60 px) / Stab (~74 px).
                float desired = postSwing ? 68f : 60f;
                if (Pressing && Sense.TargetBack < ApexSense.PinnedPx)
                    desired = MathF.Max(desired, PressSpacing);

                // Velocity compensation: kite aggressive rushdown slightly wider; take ground vs retreat.
                if (closing > 25f)       desired += MathF.Min(10f, (closing - 25f) * 0.12f);
                else if (closing < -20f) desired -= MathF.Min(7f, (-closing - 20f) * 0.10f);

                // Deterministic micro-weave / whiff-bait in quiet neutral when we have room behind us:
                // dip briefly toward ~54 px to tempt a swing, then ease back toward ~68 px.
                if (!postSwing && !wallBehind && adx <= 8.5f * Chunk.TileSize)
                {
                    int cycle = (v.Frame + (_selfIndex == 0 ? 0 : 19)) % 40;
                    if (cycle < 12)      desired -= 6f;   // feint step-in
                    else if (cycle < 28) desired += 6f;   // pull back to bait whiff
                }

                // Never hold outside our own engage band if backed near a wall/rim.
                if (wallBehind && desired > 56f) desired = 56f;

                if (predGap > desired + 4f)      dir = v.Toward;
                else if (predGap < desired - 4f) dir = wallBehind ? 0 : -v.Toward;
                else                             dir = 0;
            }
        }
        else if (!Spacing && adx <= 8.5f * Chunk.TileSize && MathF.Abs(v.Dy) <= 3.5f * Chunk.TileSize)
        {
            // Legacy static close / footsies band (kept behind Spacing=false for A/B ablation).
            float desired = (Sense.TargetHelpless || Sense.TargetRecovering || Sense.TargetGuarding) ? 42f : 58f;
            if (desired > 50f && Pressing && Sense.TargetBack < ApexSense.PinnedPx) desired = PressSpacing;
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

        return dir;
    }

    private void Locomote(BotView v, ref PlayerInput input)
    {
        float adx = MathF.Abs(v.Dx);
        int dir = WalkDirection(v);

        // Don't walk back into an imminent siege pod blast/lance or pulsing TNT!
        if (dir != 0 && (ApexSiegeDodge.IsImminentDanger(v, v.Me + new Vector2(dir * 16f, 0f))
                         || ApexSense.IsImminentTntDanger(v, v.Me + new Vector2(dir * 16f, 0f))))
            dir = 0;

        // At an outer void rim there is nowhere further to walk: stand and guard it. (Pushing on
        // would only be masked by the void guard, read as "stuck", and turn into hopping.)
        // Across a small internal fissure (e.g. fractured_island), hop deliberately instead!
        bool fissureHop = false;
        if (dir != 0)
        {
            float rimAhead = dir > 0 ? Sense.RimRight : Sense.RimLeft;
            if (rimAhead < RimStandPx)
            {
                bool canHopGap = Void != null && !Sense.TargetOffStage && adx > 3f * Chunk.TileSize
                    && Void.HasJumpableGap(v, v.Me.X, v.Self.Body.Bounds.Bottom, dir, out _, out _, out _);
                if (canHopGap) fissureHop = rimAhead <= 2f * Chunk.TileSize;
                else dir = 0;
            }
        }

        if (dir != 0) BotInput.Move(ref input, dir);

        if (dir != 0 && MathF.Abs(v.MyVel.X) < 8f) _stuck++; else _stuck = 0;
        if (_jumpFrames > 0) { input.Space = true; _jumpFrames--; if (_jumpFrames == 0) _jumpRelease = 4; }
        else if (_jumpRelease > 0) _jumpRelease--;
        else if (v.Grounded && (fissureHop || _stuck >= 10 || (v.Dy < -2.2f * Chunk.TileSize && adx < 5f * Chunk.TileSize)))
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
