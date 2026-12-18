using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Net;
using MTile.Tests.Sim;

namespace MTile.Tests.Sweep;

// Seeded invariant fuzzing over a REAL Simulation (not SimRunner, which is a partial mirror).
// Two players are driven by "structured random" input: a legs channel (walk / jump / dash /
// crouch / climb holds of random length) and an independent hands channel (clicks, slash
// strings, stab swipes, circles, charged holds + burst, guard, grab, block peel, paint, place,
// number row, F, seed planting). Inputs depend on live positions (aim at the foe, at a solid
// cell), so a run is generated online once and recorded; every replay (determinism, rollback)
// is plain data.
//
// Invariants checked each frame need no design judgment — see SweepFuzzTests and
// Plans/sweep/FUZZ_FINDINGS.md for the list and the thresholds.
public static class SweepFuzzHarness
{
    // ── knobs: raise these for a longer sweep (env vars override) ─────────────────────────
    public static int Seeds  => Env("SWEEP_FUZZ_SEEDS", 2);
    public static int Frames => Env("SWEEP_FUZZ_FRAMES", 2000);
    public static string[] StageNames =>
        (Environment.GetEnvironmentVariable("SWEEP_FUZZ_STAGES") ?? "island,garden,duel_hall,fractured_island")
        .Split(',', StringSplitOptions.RemoveEmptyEntries);

    // Consecutive frames a live player's body centre may sit inside a committed Solid tile
    // before it counts as burial. Half a second: a terrain edit, a sprout commit or a
    // crush can put the centre in a cell for a frame or two while the solver ejects it.
    public const int BurialFrames = 30;
    // Per-frame displacement that counts as a teleport (px). 12 000 px/s — far beyond any
    // launch or projectile speed in the game; respawn frames are exempt.
    public const float PlayerTeleportPx = 200f;
    public const float EntityTeleportPx = 400f;
    // Any body this far from the origin has escaped the world.
    public const float WorldBoundPx = 200_000f;
    // Neutral-input liveness: no action other than NullAction may be held this long.
    public const int LivenessActionFrames = 300;

    private static int Env(string k, int d) => int.TryParse(Environment.GetEnvironmentVariable(k), out var v) ? v : d;

    public static string Root()
    {
        for (string d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Levels", "garden.json"))) return d;
        throw new DirectoryNotFoundException("Levels");
    }

    private static readonly MethodInfo Clone =
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

    // A real match sim: the registered stage, verbatim, with only its level file made
    // absolute (the test host's working directory is not the repo root). Versus stages get
    // the duel rules a lobby match runs.
    public static Simulation Build(string name)
    {
        var reg = Stages.Get(name);
        if (!string.Equals(reg.Name, name, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"unknown stage {name} (Stages.Get fell back to {reg.Name})");
        var stage = (Stage)Clone.Invoke(reg, null);
        if (stage.Terrain == null && stage.TerrainConfig != null && !Path.IsPathRooted(stage.TerrainConfig))
            stage.TerrainConfig = Path.Combine(Root(), "Levels", stage.TerrainConfig);
        var sim = new Simulation(new GameConfig { SpawnSecondPlayer = true }, stage);
        if (sim.Versus) sim.Rules = MatchRules.Duel;
        return sim;
    }

    public static PlayerCharacter P2(Simulation sim) => sim.SecondaryPlayers.Count > 0 ? sim.SecondaryPlayers[0].Player : null;

    // ── structured random input ───────────────────────────────────────────────────────────
    public enum Legs { Idle, Walk, WalkJump, JumpSpam, Dash, Crouch, Climb, Mash, Approach }
    public enum Hands
    {
        None, Click, SlashString, Stab, Circle, ChargeHold, ChargeBurst, Guard, Grab, BlockPeel,
        Paint, PaintCharge, Place, NumberTap, FTap, Plant, Mash, Tnt,
    }

    public sealed class Fuzzer
    {
        private readonly Random _r;
        private readonly float _zoom;   // gesture-space scale vs world aim (non-canonical camera zoom)
        public Fuzzer(int seed) { _r = new Random(seed); _zoom = _r.Next(3) == 0 ? 0.6f + (float)_r.NextDouble() : 1f; }

        public readonly HashSet<Hands> HandsUsed = new();
        public readonly HashSet<Legs>  LegsUsed  = new();
        public Hands CurrentHands => _hands;

        private Legs _legs; private int _legsLeft, _legsT; private int _dir; private int _jumpEvery;
        private Hands _hands; private int _handsLeft, _handsT;
        private Vector2 _aim = new(40, 0), _aimFrom, _aimTo, _worldCursor; private bool _cursorPinned;
        private int _phase; private float _radius, _angle0, _spin;
        private SeedKind _seed; private uint _mash; private bool _struggle;

        public PlayerInput Next(Simulation sim, PlayerCharacter me, PlayerCharacter foe)
        {
            var self = me.Body.Position;
            if (_legsLeft-- <= 0) PickLegs();
            if (_handsLeft-- <= 0) PickHands(sim, me, foe);
            _legsT++; _handsT++;

            var pi = new PlayerInput();
            // Legs.
            switch (_legs)
            {
                case Legs.Walk:     pi.Left = _dir < 0; pi.Right = _dir > 0; break;
                case Legs.WalkJump: pi.Left = _dir < 0; pi.Right = _dir > 0; pi.Space = _legsT % _jumpEvery < _jumpEvery / 2; break;
                case Legs.JumpSpam: pi.Space = (_legsT / 3) % 2 == 0; pi.Left = _dir < 0; pi.Right = _dir > 0; break;
                case Legs.Dash:     pi.Left = _dir < 0; pi.Right = _dir > 0; pi.Space = _legsT < 4; pi.Shift = _legsT is >= 1 and < 4; break;
                case Legs.Crouch:   pi.Down = true; pi.Left = _dir < 0; pi.Right = _dir > 0; pi.Space = _legsT == 20; break;
                case Legs.Climb:    pi.Up = true; pi.Left = _dir < 0; pi.Right = _dir > 0; pi.Space = _legsT % 40 == 10; break;
                case Legs.Approach:
                    if (foe != null)
                    {
                        float dx = foe.Body.Position.X - self.X;
                        pi.Left = dx < -20; pi.Right = dx > 20;
                        pi.Space = foe.Body.Position.Y < self.Y - 40 && _legsT % 20 < 8;
                    }
                    break;
                case Legs.Mash:
                    if (_r.Next(5) == 0) _mash ^= 1u << _r.Next(5);
                    pi.Left = (_mash & 1) != 0; pi.Right = (_mash & 2) != 0; pi.Up = (_mash & 4) != 0;
                    pi.Down = (_mash & 8) != 0; pi.Space = (_mash & 16) != 0; break;
            }

            if (_hands == Hands.Plant) { pi.Left = pi.Right = pi.Up = pi.Down = pi.Space = pi.Shift = false; }

            // Hands.
            switch (_hands)
            {
                case Hands.Click:
                    pi.LeftClick = _handsT <= _phase; break;
                case Hands.SlashString:
                    // three taps, 4 frames down, ~14 apart
                    pi.LeftClick = _handsT % _phase < 4 && _handsT < _phase * 3; break;
                case Hands.Stab:
                {
                    // press at _aimFrom, hold past the click window, then swipe to _aimTo, release
                    int hold = 14, swipe = 4;
                    float u = Math.Clamp((_handsT - hold) / (float)swipe, 0f, 1f);
                    _aim = Vector2.Lerp(_aimFrom, _aimTo, u);
                    pi.LeftClick = _handsT < hold + swipe + 1;
                    break;
                }
                case Hands.Circle:
                {
                    float ang = _angle0 + _spin * _handsT / (float)_phase * MathF.Tau * 1.1f;
                    _aim = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * _radius;
                    pi.LeftClick = _handsT < _phase;
                    break;
                }
                case Hands.ChargeHold:
                    pi.LeftClick = _handsT < _phase; break;
                case Hands.ChargeBurst:
                    pi.LeftClick = _handsT < _phase; pi.RightClick = _handsT >= _phase - 6 && _handsT < _phase - 2; break;
                case Hands.Guard:
                    pi.Shift = _handsT < _phase;
                    if (_dir == 0) { pi.Left = pi.Right = false; }   // guard wants no L/R
                    // a counter tap sometimes, for GuardRetaliate
                    pi.LeftClick = _handsT >= _phase && _handsT < _phase + 3 && _radius > 30;
                    break;
                case Hands.Grab:
                    if (foe != null && _handsT <= 1) _aim = foe.Body.Position - self;
                    pi.Shift = _handsT < _phase;
                    pi.LeftClick = _handsT < _phase;
                    if (_handsT > _phase - 6) _aim += new Vector2(_spin * 12f, -6f);   // throw swipe
                    break;
                case Hands.BlockPeel:
                    pi.Shift = _handsT < _phase;
                    pi.LeftClick = _handsT < _phase;
                    if (_handsT > 2) _aim = Vector2.Lerp(_aimFrom, _aimTo, Math.Clamp((_handsT - 2) / (float)(_phase - 2), 0, 1));
                    break;
                case Hands.Paint:
                    pi.RightClick = _handsT < _phase;
                    _aim = Vector2.Lerp(_aimFrom, _aimTo, Math.Clamp(_handsT / (float)_phase, 0, 1));
                    break;
                case Hands.PaintCharge:
                    // charge with the cursor in terrain, then a fast swipe out and release (eruption)
                    pi.RightClick = _handsT < _phase;
                    if (_handsT < _phase - 10) _aim = _aimFrom;
                    else _aim += _aimTo * 0.1f;
                    break;
                case Hands.Tnt:
                    pi.RightClick = _handsT < _phase; pi.LeftClick = _handsT >= _phase - 5 && _handsT < _phase - 2; break;
                case Hands.Place:
                    pi.Shift = _handsT < 4; pi.RightClick = _handsT is >= 1 and < 3; break;
                case Hands.NumberTap:
                    switch (_phase) { case 1: pi.Num1 = _handsT < 2; break; case 2: pi.Num2 = _handsT < 2; break;
                                      case 3: pi.Num3 = _handsT < 2; break; case 4: pi.Num4 = _handsT < 2; break;
                                      default: pi.Num5 = _handsT < 2; break; }
                    break;
                case Hands.FTap:
                    pi.F = _handsT < 2; break;
                case Hands.Plant:
                    PlantStep(sim, me, ref pi); break;
                case Hands.Mash:
                    for (int b = 0; b < 11; b++) if (_r.Next(10) == 0) _mash ^= 1u << (5 + b);
                    if (_r.Next(5) == 0) _aim = new Vector2(_r.Next(-90, 91), _r.Next(-90, 91));
                    bool H(int b) => (_mash & (1u << (5 + b))) != 0;
                    bool Tap(int b) => H(b) && _r.Next(8) == 0;
                    pi.Shift |= H(0); pi.LeftClick = H(1); pi.RightClick = H(2);
                    pi.F = Tap(3); pi.R = Tap(4); pi.P = Tap(5);
                    pi.Num1 = Tap(6); pi.Num2 = Tap(7); pi.Num3 = Tap(8); pi.Num4 = Tap(9); pi.Num5 = Tap(10);
                    break;
            }

            // A held player struggles (GrabbedSlash) half the time: tap LMB.
            if (me.Combat.GrabbedActive && _struggle) pi.LeftClick = (_handsT & 7) < 2;
            if (_handsT == 1) _struggle = _r.Next(2) == 0;

            // Cursor: aim relative to the body, except while the cursor is pinned to a world
            // point (a seed cell). A real mouse can point anywhere, so both are producible.
            var world = _cursorPinned ? _worldCursor : self + _aim;
            pi.MouseWorldPosition = world;
            pi.MouseGesturePosition = self + (world - self) * _zoom;
            pi.MousePosition = new Point(_r.Next(1280), _r.Next(800));   // never on the wire
            return pi;
        }

        private void PickLegs()
        {
            _legs = (Legs)_r.Next(Enum.GetValues<Legs>().Length);
            LegsUsed.Add(_legs);
            _legsLeft = _r.Next(10, 120); _legsT = 0;
            _dir = _r.Next(3) - 1;
            _jumpEvery = _r.Next(6, 40);
        }

        private void PickHands(Simulation sim, PlayerCharacter me, PlayerCharacter foe)
        {
            _cursorPinned = false;
            _hands = (Hands)_r.Next(Enum.GetValues<Hands>().Length);
            if (_hands == Hands.Plant && _r.Next(2) == 0) _hands = Hands.None;   // planting is long; keep it a minority
            HandsUsed.Add(_hands);
            _handsT = 0;
            float facing = foe != null && foe.Body.Position.X < me.Body.Position.X ? -1 : 1;
            Vector2 RandDir(float len) { float a = (float)(_r.NextDouble() * MathF.Tau); return new Vector2(MathF.Cos(a), MathF.Sin(a)) * len; }
            _aim = RandDir(_r.Next(10, 90));
            if (_r.Next(2) == 0) _aim.X = MathF.Abs(_aim.X) * facing;
            _radius = _r.Next(10, 70); _spin = _r.Next(2) == 0 ? -1 : 1;
            switch (_hands)
            {
                case Hands.None:       _handsLeft = _r.Next(5, 60); break;
                case Hands.Click:      _phase = _r.Next(1, 10); _handsLeft = _phase + _r.Next(2, 20); break;
                case Hands.SlashString:_phase = _r.Next(8, 22); _handsLeft = _phase * 3 + 4; break;
                case Hands.Stab:       _aimFrom = RandDir(_r.Next(5, 30)); _aimTo = _aimFrom + RandDir(_r.Next(20, 90)); _handsLeft = 26; break;
                case Hands.Circle:     _phase = _r.Next(10, 40); _angle0 = (float)(_r.NextDouble() * MathF.Tau); _radius = _r.Next(16, 60); _handsLeft = _phase + 4; break;
                case Hands.ChargeHold: _phase = _r.Next(15, 200); _handsLeft = _phase + 4; break;
                case Hands.ChargeBurst:_phase = _r.Next(20, 140); _handsLeft = _phase + 4; break;
                case Hands.Guard:      _phase = _r.Next(6, 120); _handsLeft = _phase + 6; break;
                case Hands.Grab:       _phase = _r.Next(6, 90); _handsLeft = _phase + 4; break;
                case Hands.BlockPeel:
                    _aimFrom = SolidNear(sim, me) ?? RandDir(40);
                    _aim = _aimFrom; _aimTo = _aimFrom + RandDir(_r.Next(0, 120));
                    _phase = _r.Next(6, 120); _handsLeft = _phase + 4; break;
                case Hands.Paint:
                    _aimFrom = RandDir(_r.Next(10, 80)); _aimTo = _aimFrom + RandDir(_r.Next(0, 100));
                    _phase = _r.Next(3, 60); _handsLeft = _phase + 4; break;
                case Hands.PaintCharge:
                    _aimFrom = SolidNear(sim, me) ?? RandDir(30); _aimTo = RandDir(_r.Next(60, 160));
                    _phase = _r.Next(40, 220); _handsLeft = _phase + 4; break;
                case Hands.Tnt:        _phase = _r.Next(8, 40); _handsLeft = _phase + 4; break;
                case Hands.Place:      _aim = RandDir(_r.Next(14, 60)); _handsLeft = 8; break;
                case Hands.NumberTap:  _phase = _r.Next(1, 6); _handsLeft = 4; break;
                case Hands.FTap:       _handsLeft = 4; break;
                case Hands.Plant:      _seed = (SeedKind)_r.Next(5); _handsLeft = 75; break;
                case Hands.Mash:       _handsLeft = _r.Next(20, 120); break;
            }
        }

        // Plant: F onto the seed bar, pick a seed, aim at a legal cell, hold RMB past the channel,
        // F back off. The NetSoak Masher's routine, inside one hands slot.
        private void PlantStep(Simulation sim, PlayerCharacter me, ref PlayerInput pi)
        {
            int t = _handsT;
            if (t < 6) { pi.F = !me.SeedBarActive && (t & 1) == 0; return; }
            if (t < 9)
            {
                pi.Num1 = _seed == SeedKind.Spitter; pi.Num2 = _seed == SeedKind.Snapper; pi.Num3 = _seed == SeedKind.Thorns;
                pi.Num4 = _seed == SeedKind.SiegePod; pi.Num5 = _seed == SeedKind.BlockEater; return;
            }
            if (t == 9) { var c = LegalCell(sim, me); if (c is Vector2 v) { _worldCursor = v; _cursorPinned = true; } }
            if (t < 64) { pi.RightClick = t > 11; return; }
            _cursorPinned = false;
            pi.F = me.SeedBarActive && (t & 1) == 0;
        }

        private Vector2? LegalCell(Simulation sim, PlayerCharacter me)
        {
            int cx = (int)MathF.Floor(me.Body.Position.X / Chunk.TileSize), cy = (int)MathF.Floor(me.Body.Position.Y / Chunk.TileSize);
            var ok = new List<Vector2>();
            for (int x = cx - 6; x <= cx + 6; x++)
                for (int y = cy - 5; y <= cy + 5; y++)
                {
                    var req = SeedPlanting.CrouchRequest(_seed, me.Id, me.Faction, me.Team, me.Body, sim.Chunks, x, y, new Vector2(1f, -1f));
                    if (SeedPlanting.LegalFromCrouch(in req, sim.Chunks, sim.Entities, null))
                        ok.Add(new Vector2((x + 0.5f) * Chunk.TileSize, (y + 0.5f) * Chunk.TileSize));
                }
            return ok.Count > 0 ? ok[_r.Next(ok.Count)] : null;
        }

        // A solid cell within peel reach (6 tiles), as an offset from the body.
        private Vector2? SolidNear(Simulation sim, PlayerCharacter me)
        {
            var p = me.Body.Position;
            int cx = (int)MathF.Floor(p.X / Chunk.TileSize), cy = (int)MathF.Floor(p.Y / Chunk.TileSize);
            var ok = new List<Vector2>();
            for (int x = cx - 5; x <= cx + 5; x++)
                for (int y = cy - 5; y <= cy + 5; y++)
                    if (sim.Chunks.IsSolidCell(x, y))
                        ok.Add(new Vector2((x + 0.5f) * Chunk.TileSize, (y + 0.5f) * Chunk.TileSize) - p);
            return ok.Count > 0 ? ok[_r.Next(ok.Count)] : null;
        }
    }

    // ── a recorded run ────────────────────────────────────────────────────────────────────
    public sealed class Run
    {
        public string Stage; public int Seed;
        public PlayerInput[] P1, P2;
        public ulong[] Sums, Deep;
        public readonly List<Violation> Violations = new();
        public readonly SortedSet<string> Actions = new(), States = new(), Kinds = new();
        public readonly HashSet<Hands> HandsUsed = new();
        public readonly HashSet<Legs> LegsUsed = new();
        public int MaxEntities, Respawns, Exceptions;
        // Which actions each hands gesture produced (P1 only) — harness self-check.
        public readonly Dictionary<Hands, SortedSet<string>> ByHands = new();
        public string NeutralEnd;
        public override string ToString() => $"{Stage}/seed{Seed}";
    }

    public sealed record Violation(string Stage, int Seed, int Frame, string Kind, string Detail)
    {
        public override string ToString() => $"[{Kind}] {Stage} seed={Seed} frame={Frame}: {Detail}";
    }

    // Generate + check. `neutralTail` frames of neutral input (cursor held still) follow the
    // fuzz frames, for the liveness check.
    public static Run Record(string stage, int seed, int frames, int neutralTail = 0, int maxViolationsPerKind = 3)
    {
        var sim = Build(stage);
        var run = new Run { Stage = stage, Seed = seed, P1 = new PlayerInput[frames + neutralTail], P2 = new PlayerInput[frames + neutralTail],
                            Sums = new ulong[frames + neutralTail], Deep = new ulong[frames + neutralTail] };
        var fa = new Fuzzer(seed * 7919 + 1); var fb = new Fuzzer(seed * 104729 + 2);
        var chk = new InvariantChecker(stage, seed, run, maxViolationsPerKind);
        PlayerInput lastA = default, lastB = default;
        for (int f = 0; f < frames + neutralTail; f++)
        {
            var me = sim.Player; var foe = P2(sim);
            PlayerInput a, b;
            if (f < frames)
            {
                a = fa.Next(sim, me, foe);
                b = foe != null ? fb.Next(sim, foe, me) : default;
                lastA = a; lastB = b;
            }
            else
            {
                a = new PlayerInput { MouseWorldPosition = lastA.MouseWorldPosition, MouseGesturePosition = lastA.MouseGesturePosition };
                b = new PlayerInput { MouseWorldPosition = lastB.MouseWorldPosition, MouseGesturePosition = lastB.MouseGesturePosition };
            }
            run.P1[f] = a; run.P2[f] = b;
            chk.Before(sim);
            try { sim.Step(a, b); }
            catch (Exception ex)
            {
                run.Exceptions++;
                chk.Add(f, "exception", $"{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace?.Split('\n').Take(6).Aggregate((x, y) => x + "\n" + y)}\n{Describe(sim)}");
                break;
            }
            if (f < frames)
            {
                if (!run.ByHands.TryGetValue(fa.CurrentHands, out var set)) run.ByHands[fa.CurrentHands] = set = new SortedSet<string>();
                set.Add(sim.Player.CurrentActionName);
            }
            run.Sums[f] = sim.Checksum();
            run.Deep[f] = DeepHash(sim);
            chk.After(sim, f, inNeutralTail: f >= frames, frames);
        }
        run.NeutralEnd = $"P1 {sim.Player.CurrentStateName}/{sim.Player.CurrentActionName}" + (P2(sim) is { } q ? $", P2 {q.CurrentStateName}/{q.CurrentActionName}" : "");
        foreach (var h in fa.HandsUsed) run.HandsUsed.Add(h);
        foreach (var h in fb.HandsUsed) run.HandsUsed.Add(h);
        foreach (var l in fa.LegsUsed) run.LegsUsed.Add(l);
        foreach (var l in fb.LegsUsed) run.LegsUsed.Add(l);
        return run;
    }

    // Replay recorded inputs into a fresh sim; returns the first frame whose checksum (or deep
    // hash) differs from the recording, or -1. `mutate` rewrites each input first.
    public static (int Frame, bool DeepOnly) Replay(Run run, Func<PlayerInput, PlayerInput> mutate = null)
    {
        var sim = Build(run.Stage);
        for (int f = 0; f < run.P1.Length; f++)
        {
            var a = run.P1[f]; var b = run.P2[f];
            if (mutate != null) { a = mutate(a); b = mutate(b); }
            sim.Step(a, b);
            if (sim.Checksum() != run.Sums[f]) return (f, false);
            if (DeepHash(sim) != run.Deep[f]) return (f, true);
        }
        return (-1, false);
    }

    // A wider fingerprint than Simulation.Checksum: FSM state + action names, action vars
    // that select behaviour, combat flags, build meters, facing, block/seed selection,
    // entity kinds and the mass field. A rollback that restores pose but not, say, the
    // meters shows here frames before it reaches Checksum.
    public static ulong DeepHash(Simulation sim)
    {
        ulong h = sim.Checksum();
        void Mix(ulong v) { h ^= v; h *= 1099511628211UL; }
        void MixS(string s) { foreach (char c in s) Mix(c); Mix(0xFF); }
        void MixF(float f) => Mix((uint)BitConverter.SingleToInt32Bits(f));
        void P(PlayerCharacter p)
        {
            MixS(p.CurrentStateName); MixS(p.CurrentActionName);
            Mix((ulong)(p.Facing + 2));
            var m = p.Abilities.Meters;
            MixF(m.Build); MixF(m.BuildMove); MixF(m.EruptMove); MixF(m.ChargeHeld); MixF(m.BankedCharge); MixF(m.CrystalCooldown);
            var c = p.Combat;
            Mix((ulong)(c.HitstunActive ? 1 : 0) | (ulong)(c.StunActive ? 2 : 0) | (ulong)(c.Launched ? 4 : 0)
                | (ulong)(c.HitstopActive ? 8 : 0) | (ulong)(c.GrabbedActive ? 16 : 0) | (ulong)(c.HoldingBody ? 32 : 0));
            Mix((ulong)c.HitstunExpireFrame); Mix((ulong)c.StunExpireFrame);
            Mix((ulong)(int)p.ActiveBlockType); Mix(p.SeedBarActive ? 1UL : 0UL); Mix((ulong)(int)p.SelectedSeed);
            Mix((ulong)p.Frame);
        }
        P(sim.Player);
        foreach (var (sp, _) in sim.SecondaryPlayers) P(sp);
        foreach (var e in sim.Entities) { Mix((ulong)(int)e.Kind); Mix((ulong)e.Id.Index); }
        var mass = sim.Chunks.Mass.Entries;
        if (mass.Count > 0)
        {
            ulong t = 0;
            foreach (var kv in mass)
                t ^= ((ulong)(uint)kv.Key.gtx * 0x9E3779B97F4A7C15UL) ^ ((ulong)(uint)kv.Key.gty * 0xC2B2AE3D27D4EB4FUL)
                     ^ ((ulong)(uint)BitConverter.SingleToInt32Bits(kv.Value.Amount) * 0x165667B19E3779F9UL);
            Mix(t);
        }
        return h;
    }

    // ── invariants ────────────────────────────────────────────────────────────────────────
    public sealed class InvariantChecker
    {
        private readonly string _stage; private readonly int _seed; private readonly Run _run; private readonly int _cap;
        private readonly Dictionary<string, int> _perKind = new();
        private readonly int[] _buried = new int[2];
        private readonly Vector2[] _prevPlayer = new Vector2[2];
        private readonly Dictionary<int, (int Gen, Vector2 Pos)> _prevEntity = new();
        private readonly string[] _heldAction = new string[2];
        private readonly int[] _heldActionFrames = new int[2];
        private readonly bool[] _respawned = new bool[2];
        private readonly float[] _hpBefore = new float[2];
        private readonly int[] _lastDrop = { int.MinValue / 2, int.MinValue / 2 };
        private readonly float[] _dmgTakenBefore = new float[2];
        private Simulation _hooked;
        // Below this world Y there is no terrain at all on a non-streaming stage (the bottom of
        // the lowest loaded chunk + a margin), or it is the stage's kill plane + a margin.
        private float _outOfWorldY = float.PositiveInfinity;
        private readonly bool[] _fellOut = new bool[2];
        private readonly HashSet<int> _entityFellOut = new();
        private int _entityHigh;

        public InvariantChecker(string stage, int seed, Run run, int cap) { _stage = stage; _seed = seed; _run = run; _cap = cap; }

        public void Add(int frame, string kind, string detail)
        {
            _perKind.TryGetValue(kind, out int n);
            _perKind[kind] = n + 1;
            if (n < _cap) _run.Violations.Add(new Violation(_stage, _seed, frame, kind, detail));
        }

        public void Before(Simulation sim)
        {
            if (_hooked != sim)
            {
                _hooked = sim;
                sim.OnPlayerRespawn += (i, _) => { if (i < 2) _respawned[i] = true; _run.Respawns++; };
                if (sim.Chunks.Generator == null)
                {
                    int maxCy = int.MinValue;
                    foreach (var c in sim.Chunks) maxCy = Math.Max(maxCy, c.ChunkPos.Y);
                    if (maxCy > int.MinValue) _outOfWorldY = (maxCy + 1) * Chunk.Size * Chunk.TileSize + 1000f;
                }
                if (float.IsFinite(sim.VoidY)) _outOfWorldY = MathF.Min(_outOfWorldY, sim.VoidY + 1000f);
                _prevPlayer[0] = sim.Player.Body.Position;
                if (P2(sim) != null) _prevPlayer[1] = P2(sim).Body.Position;
            }
            _respawned[0] = _respawned[1] = false;
            _hpBefore[0] = sim.Player.Health; _dmgTakenBefore[0] = sim.Player.Combat.DamageTaken;
            if (P2(sim) != null) { _hpBefore[1] = P2(sim).Health; _dmgTakenBefore[1] = P2(sim).Combat.DamageTaken; }
        }

        public void After(Simulation sim, int f, bool inNeutralTail, int fuzzFrames)
        {
            var players = P2(sim) != null ? new[] { sim.Player, P2(sim) } : new[] { sim.Player };
            for (int i = 0; i < players.Length; i++)
            {
                var p = players[i]; var b = p.Body;
                // A stage ticker may call PlayerCharacter.Respawn itself (training's void rule,
                // Stage.cs PopulateTraining) without the sim's OnPlayerRespawn: Respawn's
                // signature is full HP with the life's damage tally reset to zero.
                if (!_respawned[i] && _dmgTakenBefore[i] > 0f && p.Combat.DamageTaken == 0f && p.Health == p.MaxHealth)
                    _respawned[i] = true;
                // training's void ticker respawns an undamaged player too (no tally to reset):
                // its spot is Stages.TrainingPlayerSpawn (-120, 60), private in Stage.cs.
                if (!_respawned[i] && _stage == "training" && i == 0 && Vector2.Distance(b.Position, new Vector2(-120f, 60f)) < 8f
                    && Vector2.Distance(_prevPlayer[0], b.Position) > PlayerTeleportPx)
                    _respawned[i] = true;
                _run.Actions.Add(p.CurrentActionName); _run.States.Add(p.CurrentStateName);
                if (!Finite(b.Position) || !Finite(b.Velocity))
                    Add(f, "nan-player", $"P{i + 1} pos {b.Position} vel {b.Velocity}\n{Describe(sim)}");
                if (!float.IsFinite(p.Health) || p.Health > p.MaxHealth + 1e-4f)
                    Add(f, "hp-range", $"P{i + 1} hp {p.Health} max {p.MaxHealth}\n{Describe(sim)}");
                if (p.Health <= 0f)
                    Add(f, "dead-after-step", $"P{i + 1} hp {p.Health} after the step (respawn runs mid-step){(_respawned[i] ? " — respawned this frame" : "")}\n{Describe(sim)}");
                // HP only comes back by the out-of-combat regen (PlayerCharacter: 0.15/s behind a
                // 3 s delay since the last damage) or a respawn.
                if (!_respawned[i])
                {
                    float dhp = p.Health - _hpBefore[i];
                    if (dhp < -1e-6f) _lastDrop[i] = f;
                    else if (dhp > 1e-6f)
                    {
                        if (dhp > 0.15f / 60f + 1e-5f)
                            Add(f, "hp-heal-rate", $"P{i + 1} hp {_hpBefore[i]} -> {p.Health} in one frame (regen is 0.0025/frame)\n{Describe(sim)}");
                        if (f - _lastDrop[i] < 179)
                            Add(f, "hp-regen-delay", $"P{i + 1} hp rose {_hpBefore[i]} -> {p.Health} only {f - _lastDrop[i]} frames after it last dropped (delay is 180)\n{Describe(sim)}");
                    }
                }
                else _lastDrop[i] = int.MinValue / 2;
                if (p.Facing != 1 && p.Facing != -1) Add(f, "facing", $"P{i + 1} facing {p.Facing}");
                var m = p.Abilities.Meters;
                if (m.Build < -1e-3f || m.BuildMove < -1e-3f || m.EruptMove < -1e-3f || m.BankedCharge < -1e-3f
                    || m.Build > BuildMeters.BuildMax + 1e-3f || m.BuildMove > BuildMeters.MoveMax + 1e-3f || m.EruptMove > BuildMeters.EruptMax + 1e-3f
                    || !float.IsFinite(m.Build + m.BuildMove + m.EruptMove + m.BankedCharge))
                    Add(f, "meters-range", $"P{i + 1} build {m.Build} move {m.BuildMove} erupt {m.EruptMove} banked {m.BankedCharge}");

                // burial: centre inside a committed Solid cell
                int gx = (int)MathF.Floor(b.Position.X / Chunk.TileSize), gy = (int)MathF.Floor(b.Position.Y / Chunk.TileSize);
                if (Finite(b.Position) && sim.Chunks.IsSolidCell(gx, gy)) _buried[i]++; else _buried[i] = 0;
                if (_buried[i] == BurialFrames)
                    Add(f, "buried", $"P{i + 1} centre inside solid cell ({gx},{gy}) for {BurialFrames} frames\n{Describe(sim)}\n{Dump(sim.Chunks, b.Position)}");

                // teleport
                var d = Vector2.Distance(b.Position, _prevPlayer[i]);
                if (!_respawned[i] && d > PlayerTeleportPx)
                    Add(f, "teleport-player", $"P{i + 1} moved {d:F0}px in one frame {_prevPlayer[i]} -> {b.Position}\n{Describe(sim)}");
                _prevPlayer[i] = b.Position;
                if (MathF.Abs(b.Position.X) > WorldBoundPx || MathF.Abs(b.Position.Y) > WorldBoundPx)
                    Add(f, "escaped-player", $"P{i + 1} at {b.Position}");
                if (float.IsFinite(sim.VoidY) && b.Position.Y > sim.VoidY + 400f)
                    Add(f, "below-void", $"P{i + 1} at y {b.Position.Y}, void {sim.VoidY}");
                // Fell out of the world: 1000 px below the last row of terrain that exists (or
                // below the kill plane) and still alive — nothing will ever stop the fall or
                // respawn it. Reported once per player per run.
                if (!_fellOut[i] && b.Position.Y > _outOfWorldY)
                {
                    _fellOut[i] = true;
                    Add(f, "fell-out-of-world", $"P{i + 1} at {b.Position} vel {b.Velocity}, below every loaded tile (limit y {_outOfWorldY:F0}); stage has VoidY {sim.VoidY}\n{Describe(sim)}");
                }
                else if (_fellOut[i] && b.Position.Y < _outOfWorldY) _fellOut[i] = false;

                // liveness: under neutral input, no non-null action may persist forever
                if (inNeutralTail)
                {
                    string a = p.CurrentActionName;
                    if (a == _heldAction[i]) _heldActionFrames[i]++; else { _heldAction[i] = a; _heldActionFrames[i] = 1; }
                    if (a != nameof(NullAction) && _heldActionFrames[i] == LivenessActionFrames)
                        Add(f, "liveness-action", $"P{i + 1} held {a} for {LivenessActionFrames} frames of neutral input (state {p.CurrentStateName})\n{Describe(sim)}");
                }
                else { _heldAction[i] = null; _heldActionFrames[i] = 0; }
            }

            // entities
            var ents = sim.Entities;
            _run.MaxEntities = Math.Max(_run.MaxEntities, ents.Count);
            foreach (var e in ents)
            {
                _run.Kinds.Add(e.Kind.ToString());
                if (e.IsDead) Add(f, "dead-entity-survives-sweep", $"{e.Kind}#{e.Id} hp {e.Health} still listed after the step's dead sweep");
                var b = e.Body;
                if (b == null) continue;
                if (!Finite(b.Position) || !Finite(b.Velocity) || !float.IsFinite(e.Health))
                    Add(f, "nan-entity", $"{e.Kind}#{e.Id} pos {b.Position} vel {b.Velocity} hp {e.Health}");
                if (_prevEntity.TryGetValue(e.Id.Index, out var prev) && prev.Gen == e.Id.Generation)
                {
                    float d = Vector2.Distance(prev.Pos, b.Position);
                    if (d > EntityTeleportPx) Add(f, "teleport-entity", $"{e.Kind}#{e.Id} moved {d:F0}px {prev.Pos} -> {b.Position}");
                }
                _prevEntity[e.Id.Index] = (e.Id.Generation, b.Position);
                if (b.Position.Y > _outOfWorldY && _entityFellOut.Add(e.Id.Index))
                    Add(f, "entity-fell-out-of-world", $"{e.Kind}#{e.Id} at {b.Position} vel {b.Velocity} (limit y {_outOfWorldY:F0}, VoidY {sim.VoidY})");
                if (MathF.Abs(b.Position.X) > WorldBoundPx || MathF.Abs(b.Position.Y) > WorldBoundPx)
                    Add(f, "escaped-entity", $"{e.Kind}#{e.Id} at {b.Position} vel {b.Velocity}");
            }
            if (ents.Count > 400 && ents.Count > _entityHigh)
                Add(f, "entity-count", $"{ents.Count} live entities");
            _entityHigh = Math.Max(_entityHigh, ents.Count);

            // terrain mass field: finite, non-negative
            foreach (var kv in sim.Chunks.Mass.Entries)
                if (!float.IsFinite(kv.Value.Amount) || kv.Value.Amount < -1e-4f)
                { Add(f, "mass-field", $"cell {kv.Key} amount {kv.Value.Amount}"); break; }
        }

        private static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
    }

    public static string Describe(Simulation sim)
    {
        var sb = new StringBuilder();
        void P(string tag, PlayerCharacter p)
        {
            if (p == null) return;
            var c = p.Combat;
            sb.Append($"  {tag} pos ({p.Body.Position.X:F2},{p.Body.Position.Y:F2}) vel ({p.Body.Velocity.X:F1},{p.Body.Velocity.Y:F1}) ")
              .Append($"hp {p.Health:F3} {p.CurrentStateName}/{p.CurrentActionName} face {p.Facing} ")
              .Append($"hitstun {c.HitstunActive} stun {c.StunActive} launched {c.Launched} grabbed {c.GrabbedActive}\n");
        }
        sb.Append($"  sim frame {sim.Frame}\n");
        P("P1", sim.Player); P("P2", P2(sim));
        return sb.ToString();
    }

    // '#' solid undamaged, 'd' damaged solid, 's' sprouting, '^' spike, '.' empty; uppercase /
    // '@' = the cell holding the body centre.
    public static string Dump(ChunkMap chunks, Vector2 pos, int rx = 6, int ry = 5)
    {
        int cx = (int)MathF.Floor(pos.X / Chunk.TileSize), cy = (int)MathF.Floor(pos.Y / Chunk.TileSize);
        var sb = new StringBuilder();
        for (int y = cy - ry; y <= cy + ry; y++)
        {
            sb.Append($"  {y,5} ");
            for (int x = cx - rx; x <= cx + rx; x++)
            {
                var st = chunks.GetCellState(x, y);
                char ch = st switch
                {
                    TileState.Solid => chunks.Damage.Get(x, y) > 1e-4f ? 'd' : '#',
                    TileState.Sprouting => 's', TileState.Spike => '^', _ => '.',
                };
                if (x == cx && y == cy) ch = ch == '.' ? '@' : char.ToUpper(ch == '#' ? 'X' : ch);
                sb.Append(ch);
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }
}
