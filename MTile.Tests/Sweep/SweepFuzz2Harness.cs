using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Net;
using MTile.Tests.Sim;
using static MTile.Tests.Sweep.SweepFuzzHarness;

namespace MTile.Tests.Sweep;

// Second round of the whole-sim invariant fuzz (Plans/sweep/FUZZ2_FINDINGS.md). Extends the
// pilot (SweepFuzzHarness) with:
//   * input personalities (IDriver): the pilot's uniform fuzzer, the shipped bots, and
//     scripted styles (rusher, builder, planter, turtle, runner, combo, far-walker);
//   * N players (extra players are added BEFORE the stage populates, see Spec.ExtraPlayers);
//   * a stronger checker (body-extent burial, entity tracking by stable id, plant caps);
//   * a coverage tally (actions, movement states, entity kinds, tile types, stage features).
// Everything is recorded once, so replays / rollbacks / the shrinker are plain data.
public static class SweepFuzz2
{
    public static int Seeds  => Env("SWEEP_FUZZ_SEEDS", 1);
    public static int Frames => Env("SWEEP_FUZZ_FRAMES", 1500);
    public static int Env(string k, int d) => int.TryParse(Environment.GetEnvironmentVariable(k), out var v) ? v : d;
    public static string EnvS(string k, string d) => Environment.GetEnvironmentVariable(k) is { Length: > 0 } s ? s : d;

    // Body-extent burial: the body polygon overlaps one committed Solid cell deeper than this
    // (px, SAT depth) for BurialFrames in a row. Resting contact is ~0; a terrain edit can push
    // a body in for a frame or two before the solver ejects it.
    public const float ExtentBurialDepthPx = 3f;

    // ── sim spec ───────────────────────────────────────────────────────────────────────
    public sealed record Spec(string Stage, int ExtraPlayers = 0, bool ShippedGame = false)
    {
        // A code-built sim (metamorphic tests); Stage is then only a label.
        public Func<Simulation> Custom { get; init; }
        public override string ToString() => Stage + (ExtraPlayers > 0 ? $"+{ExtraPlayers}p" : "") + (ShippedGame ? "/gamecfg" : "");
    }

    private static readonly MethodInfo Clone =
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

    // Like SweepFuzzHarness.Build, plus: the shipped game_config's sim-relevant fields
    // (SecondPlayerOffset 96 vs the code default 64), and extra players registered at the top
    // of Populate (before any entity spawns: Sim/MAP.md's restore-order trap) at the stage's
    // spawn, fanned out, then placed through FindSafeRespawn.
    public static Simulation Build(Spec spec)
    {
        if (spec.Custom != null) return spec.Custom();
        var reg = Stages.Get(spec.Stage);
        if (!string.Equals(reg.Name, spec.Stage, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"unknown stage {spec.Stage}");
        var stage = (Stage)Clone.Invoke(reg, null);
        if (stage.Terrain == null && stage.TerrainConfig != null && !System.IO.Path.IsPathRooted(stage.TerrainConfig))
            stage.TerrainConfig = System.IO.Path.Combine(Root(), "Levels", stage.TerrainConfig);
        var extra = new List<PlayerCharacter>();
        if (spec.ExtraPlayers > 0)
        {
            var orig = stage.Populate;
            stage.Populate = g =>
            {
                var a = stage.PlayerSpawn; var b = stage.SecondSpawn ?? a + new Vector2(64, 0);
                for (int i = 0; i < spec.ExtraPlayers; i++)
                    extra.Add(g.AddSecondaryPlayer(Vector2.Lerp(a, b, (i + 1f) / (spec.ExtraPlayers + 1f)) + new Vector2(0, -2 * Chunk.TileSize)).Player);
                orig?.Invoke(g);
            };
        }
        var cfg = new GameConfig { SpawnSecondPlayer = true };
        if (spec.ShippedGame) { cfg.SecondPlayerOffsetX = 96; cfg.SecondPlayerOffsetY = 0; }
        var sim = new Simulation(cfg, stage);
        if (sim.Versus) sim.Rules = MatchRules.Duel;
        foreach (var p in extra) p.Respawn(sim.FindSafeRespawn(p.Body.Position, p.Body));
        return sim;
    }

    public static List<PlayerCharacter> Players(Simulation sim)
    {
        var l = new List<PlayerCharacter> { sim.Player };
        foreach (var (p, _) in sim.SecondaryPlayers) l.Add(p);
        return l;
    }

    // Which player indices the harness drives. Stage-driven secondaries (training's dummy is
    // secondary 1 when the config P2 exists; its ticker injects into its controller) are left
    // alone: a second injection per frame would double-push the controller ring.
    public static int DrivenCount(Simulation sim, Spec spec)
        => Math.Min(Players(sim).Count, 2 + spec.ExtraPlayers);

    // ── drivers ────────────────────────────────────────────────────────────────────────
    public interface IDriver
    {
        string Name { get; }
        PlayerInput Next(Simulation sim, int frame, int self, PlayerCharacter me, PlayerCharacter foe);
    }

    public sealed class IdleDriver : IDriver
    {
        public string Name => "idle";
        public PlayerInput Next(Simulation sim, int frame, int self, PlayerCharacter me, PlayerCharacter foe)
            => new() { MouseWorldPosition = me.Body.Position + new Vector2(30, 0) };
    }

    public sealed class UniformDriver : IDriver
    {
        private readonly Fuzzer _f;
        public UniformDriver(int seed) => _f = new Fuzzer(seed);
        public string Name => "uniform";
        public PlayerInput Next(Simulation sim, int frame, int self, PlayerCharacter me, PlayerCharacter foe) => _f.Next(sim, me, foe);
    }

    public sealed class BotDriver : IDriver
    {
        private readonly IRemoteInputSource _src; private readonly string _name;
        public BotDriver(string name, int self, int seed, bool plants)
        {
            _name = name;
            _src = BotRoster.Create(name, self - 1, seed);   // bot convention: -1 = primary, i = SecondaryPlayers[i]
            if (plants)
            {
                if (_src is ApexBot a) a.Plants = true;
                if (_src is VanguardBot v) v.Plants = true;
            }
        }
        public string Name => "bot:" + _name;
        public PlayerInput Next(Simulation sim, int frame, int self, PlayerCharacter me, PlayerCharacter foe) => _src.Poll(sim, frame);
    }

    public static IDriver MakeDriver(string name, int self, int seed) => name switch
    {
        "uniform" => new UniformDriver(seed * 7919 + 1 + self * 97),
        "idle"    => new IdleDriver(),
        _ when name.StartsWith("bot:") => new BotDriver(name[4..].TrimEnd('+'), self, seed, name.EndsWith("+")),
        _ => new Persona(Enum.Parse<Style>(name, ignoreCase: true), seed * 104729 + 13 * self + 5),
    };

    public enum Style { Rusher, Builder, Planter, Turtle, Runner, Combo, Far, FarLeft }

    // Scripted personality. A macro scheduler: each style draws macros (a few to ~200 frames
    // of hands and/or legs) from its own weight table; legs follow the style's locomotion
    // when the macro leaves them free. All reads are sim state, so a run is reproducible.
    public sealed class Persona : IDriver
    {
        private readonly Random _r; private readonly Style _s;
        private Macro _m; private int _t;
        private Vector2 _aim;            // world cursor
        private int _wanderDir = 1, _wanderLeft;
        private int _comboIx;
        private float _lastX; private int _stuck;
        public readonly Dictionary<string, int> MacroCounts = new();
        public string Name => _s.ToString().ToLowerInvariant();
        public Persona(Style s, int seed) { _s = s; _r = new Random(seed); }

        public delegate void FillFn(int t, ref PlayerInput pi, Persona p, Simulation sim, PlayerCharacter me, PlayerCharacter foe);
        public sealed class Macro
        {
            public string Name; public int Len; public bool OwnsLegs; public FillFn Fill;
            public Macro(string n, int len, bool legs, FillFn f) { Name = n; Len = len; OwnsLegs = legs; Fill = f; }
        }

        public void Aim(Vector2 world) => _aim = world;
        public Random R => _r;

        public PlayerInput Next(Simulation sim, int frame, int self, PlayerCharacter me, PlayerCharacter foe)
        {
            // Turtle: guard the moment the foe starts an attack within reach, so the hit lands
            // in the perfect window (parry) and GuardRetaliate can follow.
            if (_s == Style.Turtle && foe != null && (_m == null || _m.Name != "guard") && !me.Combat.GuardCharged
                && Vector2.Distance(foe.Body.Position, me.Body.Position) < 80 && IsAttack(foe.CurrentActionName) && _r.Next(3) > 0)
            { _m = M.Guard(this, _r.Next(10, 40)); _t = 0; MacroCounts["guard-react"] = MacroCounts.GetValueOrDefault("guard-react") + 1; }
            if (_m == null || _t >= _m.Len)
            {
                _m = Pick(sim, me, foe); _t = 0;
                MacroCounts[_m.Name] = MacroCounts.GetValueOrDefault(_m.Name) + 1;
            }
            var pi = new PlayerInput();
            if (!_m.OwnsLegs) Legs(ref pi, sim, me, foe);
            _m.Fill(_t, ref pi, this, sim, me, foe);
            _t++;
            if (!float.IsFinite(_aim.X)) _aim = me.Body.Position;
            pi.MouseWorldPosition = _aim;
            pi.MouseGesturePosition = _aim;
            // A held player struggles: tap LMB (GrabbedSlash).
            if (me.Combat.GrabbedActive && (frame & 7) < 2) pi.LeftClick = true;
            return pi;
        }

        public static bool IsAttack(string a) => a is not (nameof(NullAction) or nameof(RecoveryAction) or nameof(GuardAction) or "BlockPaintAction" or "BlockPlaceAction" or "BlockGrabAction" or "TntSummonAction");

        // ── locomotion ──
        private static bool SolidAt(Simulation sim, Vector2 w) => sim.Chunks.IsSolidCell((int)MathF.Floor(w.X / Chunk.TileSize), (int)MathF.Floor(w.Y / Chunk.TileSize));
        public static bool WallAhead(Simulation sim, PlayerCharacter me, int dir)
        {
            var p = me.Body.Position; float ts = Chunk.TileSize;
            return SolidAt(sim, p + new Vector2(dir * 1.2f * ts, 0)) || SolidAt(sim, p + new Vector2(dir * 1.2f * ts, -ts));
        }
        private void Legs(ref PlayerInput pi, Simulation sim, PlayerCharacter me, PlayerCharacter foe)
        {
            var p = me.Body.Position;
            switch (_s)
            {
                case Style.Rusher: case Style.Combo:
                    if (foe == null) goto default;
                    {
                        float dx = foe.Body.Position.X - p.X; int d = Math.Sign(dx);
                        pi.Left = dx < -22; pi.Right = dx > 22;
                        if ((foe.Body.Position.Y < p.Y - 30 || (d != 0 && WallAhead(sim, me, d) && MathF.Abs(dx) > 22)) && (me.Frame % 24) < 10) pi.Space = true;
                    }
                    break;
                case Style.Planter:
                    // Stay within a few tiles of the foe: a block-eater needs ENEMY-owned blocks in reach.
                    if (foe == null) goto default;
                    {
                        float dx = foe.Body.Position.X - p.X; int d = Math.Sign(dx);
                        if (MathF.Abs(dx) > 70) { pi.Left = d < 0; pi.Right = d > 0; if (WallAhead(sim, me, d) && (me.Frame % 30) < 12) pi.Space = true; }
                        else if (MathF.Abs(dx) < 25) { pi.Left = d > 0; pi.Right = d < 0; }
                    }
                    break;
                case Style.Turtle:
                    if (foe != null && MathF.Abs(foe.Body.Position.X - p.X) < 50 && _r.Next(3) == 0)
                    { int d = -Math.Sign(foe.Body.Position.X - p.X); pi.Left = d < 0; pi.Right = d > 0; }
                    break;
                case Style.Far: case Style.FarLeft:
                {
                    int d = _s == Style.Far ? 1 : -1;
                    pi.Left = d < 0; pi.Right = d > 0;
                    if (WallAhead(sim, me, d) && (me.Frame % 30) < 12) pi.Space = true;
                    if (MathF.Abs(p.X - _lastX) < 0.5f) _stuck++; else _stuck = 0;
                    _lastX = p.X;
                    break;
                }
                default:
                    if (_wanderLeft-- <= 0) { _wanderDir = _r.Next(3) - 1; _wanderLeft = _r.Next(20, 160); }
                    pi.Left = _wanderDir < 0; pi.Right = _wanderDir > 0;
                    if (_wanderDir != 0 && WallAhead(sim, me, _wanderDir) && (me.Frame % 30) < 12) pi.Space = true;
                    break;
            }
        }

        // ── macro choice ──
        private Macro Pick(Simulation sim, PlayerCharacter me, PlayerCharacter foe)
        {
            var w = new List<(double W, Func<Macro> M)>();
            void A(double wt, Func<Macro> m) => w.Add((wt, m));
            bool near = foe != null && Vector2.Distance(foe.Body.Position, me.Body.Position) < 70;
            switch (_s)
            {
                case Style.Rusher:
                    A(near ? 4 : 1, () => M.SlashString(this, 1 + _r.Next(3), _r.Next(8, 18)));
                    A(near ? 3 : 1, () => M.Stab(this));
                    A(near ? 2 : 0.3, () => M.Grab(this));
                    A(2, () => M.DashSlash(this));
                    A(near ? 1 : 0.2, () => M.CrouchSlash(this));
                    A(3, () => M.JumpAir(this));
                    A(near ? 1 : 0.3, () => M.Circle(this));
                    A(1, () => M.ChargeBurst(this));
                    A(near ? 0.5 : 2, () => M.Idle(_r.Next(4, 20)));
                    break;
                case Style.Turtle:
                    A(6, () => M.Guard(this, _r.Next(20, 150)));
                    A(2, () => M.Idle(_r.Next(5, 40)));
                    A(near ? 1.5 : 0.2, () => M.SlashString(this, 1, 12));
                    A(near ? 1 : 0.1, () => M.CrouchSlash(this));
                    A(0.5, () => M.Stab(this));
                    A(0.3, () => M.Grab(this));
                    break;
                case Style.Builder:
                    A(2, () => M.Select(this, me, 1 + _r.Next(5)));
                    A(3, () => M.Paint(this));
                    A(3, () => M.Place(this));
                    A(3, () => M.PaintCharge(this, sim, me));
                    A(2, () => M.Peel(this, sim, me));
                    A(1, () => M.Tnt(this));
                    A(0.5, () => M.ChargeBurst(this));
                    A(1, () => M.Idle(_r.Next(5, 40)));
                    A(0.5, () => M.SlashString(this, 1, 12));
                    break;
                case Style.Planter:
                    A(5, () => M.Plant(this, (SeedKind)(_comboIx++ % 5)));
                    A(1, () => M.Select(this, me, 1 + _r.Next(5)));
                    A(1, () => M.Paint(this));
                    A(1, () => M.Place(this));
                    A(1, () => M.Idle(_r.Next(5, 40)));
                    break;
                case Style.Runner:
                    A(3, () => M.Walk(this, _r.Next(3) - 1, _r.Next(20, 150), jumpEvery: 0));
                    A(3, () => M.Walk(this, _r.Next(2) * 2 - 1, _r.Next(20, 150), jumpEvery: _r.Next(6, 40)));
                    A(2, () => M.Dash(this, _r.Next(2) * 2 - 1, _r.Next(4) == 0));
                    A(2, () => M.WallJump(this, sim, me));
                    A(1, () => M.Climb(this, _r.Next(3) - 1, _r.Next(30, 120)));
                    A(1, () => M.Drop(this, _r.Next(10, 50)));
                    A(1, () => M.Crouch(this, _r.Next(3) - 1, _r.Next(10, 80)));
                    A(1, () => M.JumpSpam(this, _r.Next(3) - 1, _r.Next(20, 90)));
                    A(1, () => M.Idle(_r.Next(5, 40)));
                    break;
                case Style.Combo:
                {
                    var list = M.Combos;
                    var c = list[_comboIx++ % list.Length];
                    return c(this, sim, me, foe);
                }
                case Style.Far: case Style.FarLeft:
                    if (_stuck > 60) { _stuck = 0; return _r.Next(3) switch { 0 => M.DigAhead(this, _s == Style.Far ? 1 : -1), 1 => M.WallJump(this, sim, me), _ => M.JumpSpam(this, _s == Style.Far ? 1 : -1, 40) }; }
                    return M.Idle(30);
            }
            double tot = w.Sum(x => x.W), roll = _r.NextDouble() * tot;
            foreach (var (wt, m) in w) { roll -= wt; if (roll <= 0) return m(); }
            return w[^1].M();
        }
    }

    // Macro library. Aim is set through Persona.Aim (world coordinates).
    public static class M
    {
        private static Vector2 Dir(Random r, float len) { float a = (float)(r.NextDouble() * MathF.Tau); return new Vector2(MathF.Cos(a), MathF.Sin(a)) * len; }
        private static Vector2 FoeOr(PlayerCharacter me, PlayerCharacter foe, Random r)
            => foe != null ? foe.Body.Position : me.Body.Position + new Vector2(r.Next(2) * 80 - 40, r.Next(-20, 10));
        public static Persona.Macro Idle(int n) => new("idle", n, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) => { });

        public static Persona.Macro SlashString(Persona P, int clicks, int gap) => new("slash", clicks * gap + 2, false,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            { if (t % gap == 0) p.Aim(FoeOr(me, foe, p.R) + new Vector2(0, p.R.Next(-8, 8))); pi.LeftClick = t % gap < 3 && t < clicks * gap; });

        public static Persona.Macro Stab(Persona P)
        {
            Vector2 from = default, to = default; int hold = 14 + P.R.Next(0, 40); bool aimFoe = P.R.Next(3) > 0; Vector2 rnd = Dir(P.R, 60);
            return new("stab", hold + 8, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (t == 0) { from = me.Body.Position + new Vector2(0, -4); to = aimFoe ? FoeOr(me, foe, p.R) : me.Body.Position + rnd; to = from + (to - from) * 1.5f; }
                float u = Math.Clamp((t - hold) / 4f, 0f, 1f);
                p.Aim(Vector2.Lerp(from, to, u));
                pi.LeftClick = t < hold + 5;
            });
        }

        public static Persona.Macro Circle(Persona P)
        {
            int n = P.R.Next(12, 36); float rad = P.R.Next(18, 55), a0 = (float)(P.R.NextDouble() * MathF.Tau), spin = P.R.Next(2) * 2 - 1;
            return new("circle", n + 3, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                float a = a0 + spin * t / (float)n * MathF.Tau * 1.1f;
                p.Aim(me.Body.Position + new Vector2(MathF.Cos(a), MathF.Sin(a)) * rad);
                pi.LeftClick = t < n;
            });
        }

        public static Persona.Macro ChargeBurst(Persona P)
        {
            int n = P.R.Next(25, 140);
            return new("chargeburst", n + 4, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (t == 0) p.Aim(FoeOr(me, foe, p.R));
                pi.LeftClick = t < n; pi.RightClick = t >= n - 6 && t < n - 2;
            });
        }

        // Hold guard; the moment the guard is charged (a parry), release and tap LMB: GuardRetaliate.
        public static Persona.Macro Guard(Persona P, int n)
        {
            int tapAt = -1;
            return new("guard", n + 6, true, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (t == 0) p.Aim(FoeOr(me, foe, p.R));
                if (tapAt < 0 && me.Combat.GuardCharged) tapAt = t;
                pi.Shift = t < n && tapAt < 0;
                pi.LeftClick = tapAt >= 0 && t - tapAt < 3;
            });
        }

        public static Persona.Macro Grab(Persona P)
        {
            int n = P.R.Next(8, 70); float spin = P.R.Next(2) * 2 - 1;
            return new("grab", n + 4, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (t == 0) p.Aim(FoeOr(me, foe, p.R));
                if (t > n - 6) p.Aim(me.Body.Position + new Vector2(spin * 60f, -20f));
                pi.Shift = t < n; pi.LeftClick = t < n;
            });
        }

        public static Persona.Macro Dash(Persona P, int dir, bool slash) => new(slash ? "dashslash" : "dash", 26, true,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (t == 0) p.Aim(me.Body.Position + new Vector2(dir * 80, -10));
                pi.Left = dir < 0; pi.Right = dir > 0;
                pi.Space = t < 4 || (t >= 6 && t < 8);
                pi.Shift = t is >= 6 and < 9;
                if (slash) pi.LeftClick = t is >= 11 and < 14;
            });
        public static Persona.Macro DashSlash(Persona P) => new("dashslash", 26, true,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                int dir = foe != null && foe.Body.Position.X < me.Body.Position.X ? -1 : 1;
                if (t == 0) p.Aim(me.Body.Position + new Vector2(dir * 80, -10));
                pi.Left = dir < 0; pi.Right = dir > 0;
                pi.Space = t < 4 || (t >= 6 && t < 8);
                pi.Shift = t is >= 6 and < 9;
                pi.LeftClick = t is >= 11 and < 14;
            });

        public static Persona.Macro CrouchSlash(Persona P) => new("crouchslash", 22, true,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            { if (t == 0) p.Aim(FoeOr(me, foe, p.R)); pi.Down = t < 18; pi.LeftClick = t is >= 10 and < 13; });

        // Jump, then one air move: 0 click fwd, 1 two clicks, 2 click behind (AirTurnSlash),
        // 3 click straight down (DownAirSlash), 4 swipe backward (AirWhipKick), 5 swipe down (AirHammer).
        public static Persona.Macro JumpAir(Persona P)
        {
            int kind = P.R.Next(6), at = P.R.Next(6, 18);
            return new("air" + kind, at + 40, true, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                int f = foe != null && foe.Body.Position.X < me.Body.Position.X ? -1 : me.Facing;
                var b = me.Body.Position;
                pi.Space = t < 10;
                pi.Left = f < 0 && t < at; pi.Right = f > 0 && t < at;
                int u = t - at;
                switch (kind)
                {
                    case 0: if (u == 0) p.Aim(b + new Vector2(f * 40, -5)); pi.LeftClick = u is >= 0 and < 3; break;
                    case 1: if (u == 0 || u == 12) p.Aim(b + new Vector2(f * 40, -5)); pi.LeftClick = u is >= 0 and < 3 || u is >= 12 and < 15; break;
                    case 2: if (u == 0) p.Aim(b + new Vector2(-me.Facing * 40, -5)); pi.LeftClick = u is >= 0 and < 3; break;
                    case 3: if (u == 0) p.Aim(b + new Vector2(0, 50)); pi.LeftClick = u is >= 0 and < 3; break;
                    case 4: case 5:
                    {
                        var to = kind == 4 ? new Vector2(-me.Facing * 70, 0) : new Vector2(0, 70);
                        if (u < 0) p.Aim(b);
                        else p.Aim(b + to * Math.Clamp((u - 14) / 4f, 0, 1));
                        pi.LeftClick = u >= 0 && u < 19;
                        break;
                    }
                }
            });
        }

        public static Persona.Macro Walk(Persona P, int dir, int n, int jumpEvery) => new(jumpEvery > 0 ? "walkjump" : "walk", n, true,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                pi.Left = dir < 0; pi.Right = dir > 0;
                if (jumpEvery > 0) pi.Space = t % jumpEvery < jumpEvery / 2;
                else if (dir != 0 && Persona.WallAhead(s, me, dir) && t % 30 < 12) pi.Space = true;
            });
        public static Persona.Macro JumpSpam(Persona P, int dir, int n) => new("jumpspam", n, true,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            { pi.Left = dir < 0; pi.Right = dir > 0; pi.Space = (t / 3) % 2 == 0; });
        public static Persona.Macro Climb(Persona P, int dir, int n) => new("climb", n, true,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            { pi.Up = true; pi.Left = dir < 0; pi.Right = dir > 0; pi.Space = t % 40 == 10; });
        public static Persona.Macro Drop(Persona P, int n) => new("drop", n, true,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            { pi.Down = t < n / 2; pi.Space = t == 3; });
        public static Persona.Macro Crouch(Persona P, int dir, int n) => new("crouch", n, true,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            { pi.Down = true; pi.Left = dir < 0; pi.Right = dir > 0; pi.Space = t == n / 2; });
        // Run at the nearest wall, jump at it, then press away + jump (wall-jump attempt).
        public static Persona.Macro WallJump(Persona P, Simulation sim, PlayerCharacter me0)
        {
            int dir = P.R.Next(2) * 2 - 1;
            return new("walljump", 90, true, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (t < 40) { pi.Left = dir < 0; pi.Right = dir > 0; pi.Space = t is >= 10 and < 30; }
                else { pi.Left = dir > 0; pi.Right = dir < 0; pi.Space = t is >= 40 and < 50 || t is >= 60 and < 70; }
            });
        }
        // Slash the wall in front until it gives (far walker stuck behind rock).
        public static Persona.Macro DigAhead(Persona P, int dir) => new("dig", 60, true,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            { p.Aim(me.Body.Position + new Vector2(dir * 30, (t / 12 % 3 - 1) * 10)); pi.LeftClick = t % 12 < 3; pi.Left = dir < 0 && t > 40; pi.Right = dir > 0 && t > 40; });

        // ── build bar ──
        public static Persona.Macro Select(Persona P, PlayerCharacter me0, int k) => new("select" + k, 8, false,
            (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (me.SeedBarActive && t < 4) { pi.F = t == 0; return; }
                if (t < 4) return;
                pi.Num1 = k == 1 && t < 6; pi.Num2 = k == 2 && t < 6; pi.Num3 = k == 3 && t < 6; pi.Num4 = k == 4 && t < 6; pi.Num5 = k == 5 && t < 6;
            });
        public static Persona.Macro Paint(Persona P)
        {
            Vector2 a = Dir(P.R, P.R.Next(10, 80)), b = a + Dir(P.R, P.R.Next(0, 100)); int n = P.R.Next(3, 70);
            return new("paint", n + 3, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (me.SeedBarActive) { pi.F = t == 0; return; }
                p.Aim(me.Body.Position + Vector2.Lerp(a, b, Math.Clamp(t / (float)n, 0, 1))); pi.RightClick = t < n;
            });
        }
        public static Persona.Macro Place(Persona P)
        {
            Vector2 a = Dir(P.R, P.R.Next(14, 60));
            return new("place", 8, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (me.SeedBarActive) { pi.F = t == 0; return; }
                if (t == 0) p.Aim(me.Body.Position + a);
                pi.Shift = t < 4; pi.RightClick = t is >= 1 and < 3;
            });
        }
        public static Vector2? SolidNear(Simulation sim, PlayerCharacter me, Random r, int rad = 5)
        {
            var p = me.Body.Position;
            int cx = (int)MathF.Floor(p.X / Chunk.TileSize), cy = (int)MathF.Floor(p.Y / Chunk.TileSize);
            var ok = new List<Vector2>();
            for (int x = cx - rad; x <= cx + rad; x++)
                for (int y = cy - rad; y <= cy + rad; y++)
                    if (sim.Chunks.IsSolidCell(x, y)) ok.Add(new Vector2((x + 0.5f) * Chunk.TileSize, (y + 0.5f) * Chunk.TileSize));
            return ok.Count > 0 ? ok[r.Next(ok.Count)] : null;
        }
        // Charge with the cursor buried in terrain, then whip it out and release (eruption;
        // with Spike selected this is the crystal wave). Half the time Num5 first.
        public static Persona.Macro PaintCharge(Persona P, Simulation sim0, PlayerCharacter me0)
        {
            int n = P.R.Next(40, 200); bool spikes = P.R.Next(2) == 0; Vector2 cell = default; Vector2 outDir = default; float skimDir = P.R.Next(2) * 2 - 1;
            int pre = spikes ? 8 : 0;
            return new(spikes ? "crystalwave" : "erupt", pre + n + 4, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (me.SeedBarActive && t == 0) { pi.F = true; return; }
                if (spikes && t < pre) { pi.Num5 = t is >= 2 and < 4; return; }
                int u = t - pre;
                if (u == 0)
                {
                    // a floor cell one tile in front (the bot's skim) or any solid near
                    var b = me.Body.Position;
                    var floor = new Vector2(b.X + skimDir * 1.5f * Chunk.TileSize, b.Y + 1.5f * Chunk.TileSize);
                    cell = s.Chunks.IsSolidCell((int)MathF.Floor(floor.X / Chunk.TileSize), (int)MathF.Floor(floor.Y / Chunk.TileSize)) ? floor : (SolidNear(s, me, p.R) ?? floor);
                    outDir = spikes ? new Vector2(skimDir, -0.15f) : Dir(p.R, 1);
                }
                pi.RightClick = u < n;
                if (u < n - 9) p.Aim(cell);
                else if (u < n - 7) p.Aim(cell + new Vector2(0, -Chunk.TileSize * 1.2f * (u - (n - 10))));
                else p.Aim(cell + new Vector2(0, -Chunk.TileSize * 2.4f) + outDir * 22f * (u - (n - 8)));
            });
        }
        public static Persona.Macro Peel(Persona P, Simulation sim0, PlayerCharacter me0)
        {
            int n = P.R.Next(6, 100); Vector2 cell = default, drag = Dir(P.R, P.R.Next(0, 140));
            return new("peel", n + 4, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (t == 0) cell = SolidNear(s, me, p.R) ?? me.Body.Position + new Vector2(0, 20);
                p.Aim(Vector2.Lerp(cell, cell + drag, Math.Clamp((t - 2) / (float)Math.Max(1, n - 2), 0, 1)));
                pi.Shift = t < n; pi.LeftClick = t < n;
            });
        }
        public static Persona.Macro Tnt(Persona P)
        {
            int n = P.R.Next(8, 40);
            return new("tnt", n + 4, false, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (me.SeedBarActive) { pi.F = t == 0; return; }
                if (t == 0) p.Aim(FoeOr(me, foe, p.R));
                pi.RightClick = t < n; pi.LeftClick = t >= n - 5 && t < n - 2;
            });
        }

        // ── seed bar ── F on, pick the seed, pin the cursor on a legal cell (searched wide), hold
        // RMB past the channel, F off. PlantStats tallies attempts vs. verified successes.
        public static readonly Dictionary<SeedKind, (int Tried, int Legal, int Planted)> PlantStats = new();
        public static Persona.Macro Plant(Persona P, SeedKind seed)
        {
            Vector2? cell = null; int before = 0;
            int Count(Simulation s, PlayerCharacter me) => seed switch
            {
                SeedKind.Thorns => s.Chunks.Thorns.PatchCount * 1000 + s.Chunks.Thorns.CellCount,
                SeedKind.BlockEater => s.Chunks.BlockEater.Count,
                _ => s.Entities.Count(e => e is PlantEntity pe && pe.Seed == seed && pe.Owner == me.Id),
            };
            int channel = PlantTuning.SeedChannelFrames + 20;
            return new("plant-" + seed, 12 + channel + 10, true, (int t, ref PlayerInput pi, Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe) =>
            {
                if (t < 6) { pi.F = !me.SeedBarActive && (t & 1) == 0; return; }
                if (t < 9)
                {
                    pi.Num1 = seed == SeedKind.Spitter; pi.Num2 = seed == SeedKind.Snapper; pi.Num3 = seed == SeedKind.Thorns;
                    pi.Num4 = seed == SeedKind.SiegePod; pi.Num5 = seed == SeedKind.BlockEater; return;
                }
                if (t == 9)
                {
                    lock (PlantStats) { var st = PlantStats.GetValueOrDefault(seed); st.Tried++; PlantStats[seed] = st; }
                    cell = LegalCell(s, me, seed, p.R);
                    before = Count(s, me);
                    if (cell != null) lock (PlantStats) { var st = PlantStats[seed]; st.Legal++; PlantStats[seed] = st; }
                }
                if (cell is Vector2 c) p.Aim(c);
                if (t < 12 + channel) { pi.RightClick = t > 11 && cell != null; return; }
                if (t == 12 + channel && cell != null && Count(s, me) != before)
                    lock (PlantStats) { var st = PlantStats[seed]; st.Planted++; PlantStats[seed] = st; }
                pi.F = me.SeedBarActive && (t & 1) == 0;
            });
        }
        public static Vector2? LegalCell(Simulation sim, PlayerCharacter me, SeedKind seed, Random r)
        {
            int cx = (int)MathF.Floor(me.Body.Position.X / Chunk.TileSize), cy = (int)MathF.Floor(me.Body.Position.Y / Chunk.TileSize);
            var ok = new List<Vector2>();
            for (int x = cx - 8; x <= cx + 8; x++)
                for (int y = cy - 6; y <= cy + 6; y++)
                {
                    var req = SeedPlanting.CrouchRequest(seed, me.Id, me.Faction, me.Team, me.Body, sim.Chunks, x, y, new Vector2(1f, -1f));
                    if (SeedPlanting.LegalFromCrouch(in req, sim.Chunks, sim.Entities, me.Abilities.Meters))
                        ok.Add(new Vector2((x + 0.5f) * Chunk.TileSize, (y + 0.5f) * Chunk.TileSize));
                }
            return ok.Count > 0 ? ok[r.Next(ok.Count)] : null;
        }

        // ── the scripted-combo player: every listed sequence, in order, then again ──
        public delegate Persona.Macro ComboFn(Persona p, Simulation s, PlayerCharacter me, PlayerCharacter foe);
        public static readonly ComboFn[] Combos =
        {
            (p, s, me, foe) => SlashString(p, 3, 14),
            (p, s, me, foe) => DashSlash(p),
            (p, s, me, foe) => JumpAir(p),
            (p, s, me, foe) => Stab(p),
            (p, s, me, foe) => CrouchSlash(p),
            (p, s, me, foe) => Circle(p),
            (p, s, me, foe) => Guard(p, 90),
            (p, s, me, foe) => Grab(p),
            (p, s, me, foe) => ChargeBurst(p),
            (p, s, me, foe) => SlashString(p, 2, 10),
            (p, s, me, foe) => JumpAir(p),
            (p, s, me, foe) => Idle(20),
        };
    }

    // ── recording ──────────────────────────────────────────────────────────────────────
    public sealed class Rec
    {
        public Spec Spec; public int Seed; public string[] DriverNames;
        public PlayerInput[][] In;     // [player][frame]
        public ulong[] Sums, Deep;
        public int FuzzFrames;
        public readonly List<Violation> Violations = new();
        public readonly Coverage Cov = new();
        public int Exceptions;
        public string End;
        public override string ToString() => $"{Spec}/seed{Seed}[{string.Join(" v ", DriverNames)}]";
    }

    public sealed class Coverage
    {
        public readonly SortedSet<string> Actions = new(), States = new(), Kinds = new(), Tiles = new(), Features = new(), Broken = new();
        public int MaxEntities, Respawns, MaxChunks; public float MaxTravel;
        public void Merge(Coverage o)
        {
            Actions.UnionWith(o.Actions); States.UnionWith(o.States); Kinds.UnionWith(o.Kinds); Tiles.UnionWith(o.Tiles);
            Features.UnionWith(o.Features); Broken.UnionWith(o.Broken);
            MaxEntities = Math.Max(MaxEntities, o.MaxEntities); MaxChunks = Math.Max(MaxChunks, o.MaxChunks); MaxTravel = Math.Max(MaxTravel, o.MaxTravel);
            Respawns += o.Respawns;
        }
    }

    // Step one frame with per-player inputs (index 0 = primary, 1 = config P2, 2+ = extra
    // players' controllers, injected before the shared step like Step(p0, p1) does for P2).
    public static void StepAll(Simulation sim, PlayerInput[] inputs)
    {
        for (int i = 2; i < inputs.Length; i++) sim.SecondaryPlayers[i - 1].Ctrl.InjectInput(inputs[i]);
        if (inputs.Length >= 2) sim.Step(inputs[0], inputs[1]); else sim.Step(inputs[0]);
    }

    public static PlayerInput Neutral(PlayerInput last) => new() { MouseWorldPosition = last.MouseWorldPosition, MouseGesturePosition = last.MouseGesturePosition };

    public static Rec Record(Spec spec, int seed, string[] drivers, int frames, int neutralTail = 420, int cap = 3, Func<Simulation, int, bool> stop = null)
    {
        var sim = Build(spec);
        int n = DrivenCount(sim, spec);
        var ds = new IDriver[n];
        for (int i = 0; i < n; i++) ds[i] = MakeDriver(drivers[Math.Min(i, drivers.Length - 1)], i, seed);
        var rec = new Rec { Spec = spec, Seed = seed, DriverNames = ds.Select(d => d.Name).ToArray(), FuzzFrames = frames };
        int total = frames + neutralTail;
        rec.In = Enumerable.Range(0, n).Select(_ => new PlayerInput[total]).ToArray();
        rec.Sums = new ulong[total]; rec.Deep = new ulong[total];
        var chk = new Checker(spec.Stage, seed, rec.Violations, rec.Cov, cap);
        var last = new PlayerInput[n];
        int f = 0;
        for (; f < total; f++)
        {
            var ps = Players(sim);
            var inputs = new PlayerInput[n];
            for (int i = 0; i < n; i++)
            {
                if (f < frames)
                {
                    var foe = Nearest(ps, i);
                    try { inputs[i] = ds[i].Next(sim, f, i, ps[i], foe); }
                    catch (Exception ex)
                    {
                        chk.Add(f, "driver-exception", $"{ds[i].Name} P{i + 1}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace?.Split('\n').Take(5).Aggregate((a, b) => a + "\n" + b)}");
                        ds[i] = new IdleDriver(); inputs[i] = Neutral(last[i]);
                    }
                    last[i] = inputs[i];
                }
                else inputs[i] = Neutral(last[i]);
                rec.In[i][f] = inputs[i];
            }
            chk.Before(sim);
            try { StepAll(sim, inputs); }
            catch (Exception ex)
            {
                rec.Exceptions++;
                chk.Add(f, "exception", $"{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace?.Split('\n').Take(8).Aggregate((a, b) => a + "\n" + b)}\n{DescribeAll(sim)}");
                break;
            }
            rec.Sums[f] = sim.Checksum();
            rec.Deep[f] = DeepHash(sim);
            chk.After(sim, f, inNeutralTail: f >= frames);
            if (stop != null && stop(sim, f)) { f++; break; }
        }
        if (f < total)
        {
            for (int i = 0; i < n; i++) Array.Resize(ref rec.In[i], f);
            Array.Resize(ref rec.Sums, f); Array.Resize(ref rec.Deep, f);
        }
        rec.End = string.Join(", ", Players(sim).Select((p, i) => $"P{i + 1} {p.CurrentStateName}/{p.CurrentActionName} hp {p.Health:F2}"));
        return rec;
    }

    public static PlayerCharacter Nearest(List<PlayerCharacter> ps, int i)
    {
        PlayerCharacter best = null; float bd = float.MaxValue;
        for (int j = 0; j < ps.Count; j++)
        {
            if (j == i) continue;
            float d = Vector2.DistanceSquared(ps[i].Body.Position, ps[j].Body.Position);
            if (d < bd) { bd = d; best = ps[j]; }
        }
        return best;
    }

    // Replay a recorded input script into a fresh sim; runs the checker; returns it. Used by the
    // shrinker (predicate) and by repro tests. `frames` <= script length.
    public static (List<Violation> V, Simulation Sim) Run(Spec spec, PlayerInput[][] script, int frames, string stopKind = null, int cap = 3, Action<Simulation, int> after = null)
    {
        var sim = Build(spec);
        var v = new List<Violation>();
        var chk = new Checker(spec.Stage, 0, v, new Coverage(), cap);
        int n = script.Length;
        var inputs = new PlayerInput[n];
        int fuzz = script[0].Length;
        for (int f = 0; f < frames; f++)
        {
            for (int i = 0; i < n; i++) inputs[i] = f < script[i].Length ? script[i][f] : Neutral(script[i][^1]);
            chk.Before(sim);
            try { StepAll(sim, inputs); }
            catch (Exception ex) { chk.Add(f, "exception", $"{ex.GetType().Name}: {ex.Message}"); break; }
            chk.After(sim, f, inNeutralTail: f >= fuzz);
            after?.Invoke(sim, f);
            if (stopKind != null && v.Any(x => x.Kind == stopKind)) break;
        }
        return (v, sim);
    }

    public static string DescribeAll(Simulation sim)
    {
        var sb = new StringBuilder($"  sim frame {sim.Frame}\n");
        var ps = Players(sim);
        for (int i = 0; i < ps.Count; i++)
        {
            var p = ps[i]; var c = p.Combat;
            sb.Append($"  P{i + 1} pos ({p.Body.Position.X:F2},{p.Body.Position.Y:F2}) vel ({p.Body.Velocity.X:F1},{p.Body.Velocity.Y:F1}) hp {p.Health:F3} {p.CurrentStateName}/{p.CurrentActionName} face {p.Facing} hitstun {c.HitstunActive} stun {c.StunActive} launched {c.Launched} grabbed {c.GrabbedActive}\n");
        }
        return sb.ToString();
    }

    // ── the checker (pilot's per-frame invariants, N players, plus new ones) ──────────────
    public sealed class Checker
    {
        private readonly string _stage; private readonly int _seed; private readonly List<Violation> _out; private readonly Coverage _cov; private readonly int _cap;
        private readonly Dictionary<string, int> _perKind = new();
        private int[] _buried = new int[8], _buriedExt = new int[8], _heldFrames = new int[8], _lastDrop = Enumerable.Repeat(int.MinValue / 2, 8).ToArray();
        private Vector2[] _prev = new Vector2[8], _start = new Vector2[8];
        private string[] _held = new string[8];
        private bool[] _respawned = new bool[8], _fellOut = new bool[8];
        private float[] _hpBefore = new float[8], _dmgBefore = new float[8];
        private readonly Dictionary<EntityId, Vector2> _prevEntity = new();
        private readonly HashSet<EntityId> _entityFell = new();
        private Simulation _hooked; private float _outY = float.PositiveInfinity; private int _entityHigh;
        public Checker(string stage, int seed, List<Violation> o, Coverage cov, int cap) { _stage = stage; _seed = seed; _out = o; _cov = cov; _cap = cap; }

        public void Add(int frame, string kind, string detail)
        {
            _perKind.TryGetValue(kind, out int n); _perKind[kind] = n + 1;
            if (n < _cap) _out.Add(new Violation(_stage, _seed, frame, kind, detail));
        }

        public void Before(Simulation sim)
        {
            var ps = Players(sim);
            if (_hooked != sim)
            {
                _hooked = sim;
                sim.OnPlayerRespawn += (i, _) => { if (i < 8) _respawned[i] = true; _cov.Respawns++; };
                sim.Chunks.OnTileBroken += (_, t) => _cov.Broken.Add(t.ToString());
                if (sim.Chunks.Generator == null)
                {
                    int maxCy = int.MinValue;
                    foreach (var c in sim.Chunks) maxCy = Math.Max(maxCy, c.ChunkPos.Y);
                    if (maxCy > int.MinValue) _outY = (maxCy + 1) * Chunk.Size * Chunk.TileSize + 1000f;
                }
                if (float.IsFinite(sim.VoidY)) _outY = MathF.Min(_outY, sim.VoidY + 1000f);
                for (int i = 0; i < ps.Count && i < 8; i++) _prev[i] = _start[i] = ps[i].Body.Position;
            }
            for (int i = 0; i < ps.Count && i < 8; i++) { _respawned[i] = false; _hpBefore[i] = ps[i].Health; _dmgBefore[i] = ps[i].Combat.DamageTaken; }
        }

        public void After(Simulation sim, int f, bool inNeutralTail)
        {
            var ps = Players(sim);
            for (int i = 0; i < ps.Count && i < 8; i++)
            {
                var p = ps[i]; var b = p.Body;
                if (!_respawned[i] && _dmgBefore[i] > 0f && p.Combat.DamageTaken == 0f && p.Health == p.MaxHealth) _respawned[i] = true;
                if (!_respawned[i] && Vector2.Distance(_prev[i], b.Position) > PlayerTeleportPx && p.Health == p.MaxHealth && p.Combat.DamageTaken == 0f) _respawned[i] = true; // ticker respawns (training, plant_show, dummy stages)
                _cov.Actions.Add(p.CurrentActionName); _cov.States.Add(p.CurrentStateName);
                _cov.MaxTravel = MathF.Max(_cov.MaxTravel, MathF.Abs(b.Position.X - _start[i].X));
                if (!float.IsFinite(b.Position.X + b.Position.Y + b.Velocity.X + b.Velocity.Y)) Add(f, "nan-player", $"P{i + 1} pos {b.Position} vel {b.Velocity}\n{DescribeAll(sim)}");
                if (!float.IsFinite(p.Health) || p.Health > p.MaxHealth + 1e-4f) Add(f, "hp-range", $"P{i + 1} hp {p.Health}\n{DescribeAll(sim)}");
                if (p.Health <= 0f) Add(f, "dead-after-step", $"P{i + 1} hp {p.Health}{(_respawned[i] ? " (respawned this frame)" : "")} channel {DeathChannel(sim, p)}\n{DescribeAll(sim)}");
                if (!_respawned[i])
                {
                    float dhp = p.Health - _hpBefore[i];
                    if (dhp < -1e-6f) _lastDrop[i] = f;
                    else if (dhp > 1e-6f)
                    {
                        if (dhp > 0.15f / 60f + 1e-5f) Add(f, "hp-heal-rate", $"P{i + 1} hp {_hpBefore[i]} -> {p.Health}\n{DescribeAll(sim)}");
                        if (f - _lastDrop[i] < 179) Add(f, "hp-regen-delay", $"P{i + 1} hp rose {_hpBefore[i]} -> {p.Health} {f - _lastDrop[i]} frames after a drop\n{DescribeAll(sim)}");
                    }
                }
                else _lastDrop[i] = int.MinValue / 2;
                if (p.Facing != 1 && p.Facing != -1) Add(f, "facing", $"P{i + 1} facing {p.Facing}");
                var m = p.Abilities.Meters;
                if (m.Build < -1e-3f || m.BuildMove < -1e-3f || m.EruptMove < -1e-3f || m.BankedCharge < -1e-3f
                    || m.Build > BuildMeters.BuildMax + 1e-3f || m.BuildMove > BuildMeters.MoveMax + 1e-3f || m.EruptMove > BuildMeters.EruptMax + 1e-3f
                    || !float.IsFinite(m.Build + m.BuildMove + m.EruptMove + m.BankedCharge))
                    Add(f, "meters-range", $"P{i + 1} build {m.Build} move {m.BuildMove} erupt {m.EruptMove} banked {m.BankedCharge}");

                // burial: centre cell (the pilot's), and body extent (SAT depth into any one solid cell)
                int gx = (int)MathF.Floor(b.Position.X / Chunk.TileSize), gy = (int)MathF.Floor(b.Position.Y / Chunk.TileSize);
                bool centre = float.IsFinite(b.Position.X) && sim.Chunks.IsSolidCell(gx, gy);
                _buried[i] = centre ? _buried[i] + 1 : 0;
                // F2-6: a Living Root cell regenerating over the body is its own (filed) kind.
                if (_buried[i] == BurialFrames) Add(f, sim.Chunks.LivingRoots.Has(gx, gy) ? "buried-living-root" : "buried", $"P{i + 1} centre in solid ({gx},{gy}) {BurialFrames} frames\n{DescribeAll(sim)}{Dump(sim.Chunks, b.Position)}");
                float depth = centre ? 99f : ExtentDepth(sim.Chunks, b, out _);
                _buriedExt[i] = depth > ExtentBurialDepthPx ? _buriedExt[i] + 1 : 0;
                if (_buriedExt[i] == BurialFrames && !centre)
                {
                    ExtentDepth(sim.Chunks, b, out var cell);
                    Add(f, "buried-extent", $"P{i + 1} body {depth:F1}px deep in solid cell {cell} for {BurialFrames} frames (centre free)\n{DescribeAll(sim)}{Dump(sim.Chunks, b.Position)}");
                }

                float d = Vector2.Distance(b.Position, _prev[i]);
                if (!_respawned[i] && d > PlayerTeleportPx) Add(f, "teleport-player", $"P{i + 1} moved {d:F0}px {_prev[i]} -> {b.Position}\n{DescribeAll(sim)}");
                _prev[i] = b.Position;
                if (MathF.Abs(b.Position.X) > WorldBoundPx || MathF.Abs(b.Position.Y) > WorldBoundPx) Add(f, "escaped-player", $"P{i + 1} at {b.Position}");
                if (!_fellOut[i] && b.Position.Y > _outY) { _fellOut[i] = true; Add(f, "fell-out-of-world", $"P{i + 1} at {b.Position} vel {b.Velocity} (limit {_outY:F0}, VoidY {sim.VoidY})\n{DescribeAll(sim)}"); }
                else if (_fellOut[i] && b.Position.Y < _outY) _fellOut[i] = false;

                if (inNeutralTail)
                {
                    string a = p.CurrentActionName;
                    if (a == _held[i]) _heldFrames[i]++; else { _held[i] = a; _heldFrames[i] = 1; }
                    if (a != nameof(NullAction) && _heldFrames[i] == LivenessActionFrames) Add(f, "liveness-action", $"P{i + 1} held {a} {LivenessActionFrames} frames of neutral input ({p.CurrentStateName})\n{DescribeAll(sim)}");
                }
                else { _held[i] = null; _heldFrames[i] = 0; }
            }

            // entities, tracked by stable id (index + generation)
            var ents = sim.Entities;
            _cov.MaxEntities = Math.Max(_cov.MaxEntities, ents.Count);
            var plantsByOwner = new Dictionary<EntityId, (int All, int Pods)>();
            foreach (var e in ents)
            {
                _cov.Kinds.Add(e.Kind.ToString());
                if (e is PlantEntity pe)
                {
                    _cov.Features.Add("plant:" + pe.Seed);
                    var c = plantsByOwner.GetValueOrDefault(pe.Owner);
                    plantsByOwner[pe.Owner] = (c.All + 1, c.Pods + (pe.Seed == SeedKind.SiegePod ? 1 : 0));
                }
                if (e.IsDead) Add(f, "dead-entity-survives-sweep", $"{e.Kind}#{e.Id} still listed");
                var bb = e.Body; if (bb == null) continue;
                if (!float.IsFinite(bb.Position.X + bb.Position.Y + bb.Velocity.X + bb.Velocity.Y) || !float.IsFinite(e.Health)) Add(f, "nan-entity", $"{e.Kind}#{e.Id} pos {bb.Position} vel {bb.Velocity} hp {e.Health}");
                if (_prevEntity.TryGetValue(e.Id, out var pp) && Vector2.Distance(pp, bb.Position) > EntityTeleportPx)
                    Add(f, "teleport-entity", $"{e.Kind}#{e.Id} moved {Vector2.Distance(pp, bb.Position):F0}px {pp} -> {bb.Position}");
                _prevEntity[e.Id] = bb.Position;
                if (bb.Position.Y > _outY && _entityFell.Add(e.Id)) Add(f, "entity-fell-out-of-world", $"{e.Kind}#{e.Id} at {bb.Position} vel {bb.Velocity}");
                if (MathF.Abs(bb.Position.X) > WorldBoundPx || MathF.Abs(bb.Position.Y) > WorldBoundPx) Add(f, "escaped-entity", $"{e.Kind}#{e.Id} at {bb.Position}");
            }
            if (ents.Count > 400 && ents.Count > _entityHigh) Add(f, "entity-count", $"{ents.Count} live entities");
            _entityHigh = Math.Max(_entityHigh, ents.Count);
            foreach (var (owner, c) in plantsByOwner)
            {
                if (c.All > PlantTuning.PlantCapPerPlayer) Add(f, "plant-cap", $"owner {owner} has {c.All} live plants (cap {PlantTuning.PlantCapPerPlayer})");
                if (c.Pods > PlantTuning.SiegePodPerPlayer) Add(f, "siegepod-cap", $"owner {owner} has {c.Pods} siege pods (cap {PlantTuning.SiegePodPerPlayer})");
            }
            var th = sim.Chunks.Thorns; var ea = sim.Chunks.BlockEater;
            if (th.CellCount > 0) _cov.Features.Add("thorns");
            if (ea.Count > 0) _cov.Features.Add("blockeater");
            if (sim.Chunks.Crystals.Count > 0) _cov.Features.Add("crystals");
            for (byte t = 0; t < Tile.MaxTeams; t++)
            {
                if (th.CellsOf(t) > ThornPatches.MaxCellsPerTeam) Add(f, "thorn-cap", $"team {t} has {th.CellsOf(t)} thorn cells (cap {ThornPatches.MaxCellsPerTeam})");
                if (th.LivePatchesOf(t) > ThornPatches.MaxPatchesPerTeam) Add(f, "thorn-cap", $"team {t} has {th.LivePatchesOf(t)} thorn patches (cap {ThornPatches.MaxPatchesPerTeam})");
                if (ea.LivePatches(t) > BlockEaterInfection.MaxLivePatchesPerTeam) Add(f, "eater-cap", $"team {t} has {ea.LivePatches(t)} eater patches");
            }
            foreach (var kv in sim.Chunks.Mass.Entries)
                if (!float.IsFinite(kv.Value.Amount) || kv.Value.Amount < -1e-4f) { Add(f, "mass-field", $"cell {kv.Key} amount {kv.Value.Amount}"); break; }

            // tile types near the players (cheap sample every 30 frames) + streamed chunk count
            if (f % 30 == 0)
            {
                int chunks = 0; foreach (var _ in sim.Chunks) chunks++;
                _cov.MaxChunks = Math.Max(_cov.MaxChunks, chunks);
                foreach (var p in ps)
                {
                    int cx = (int)MathF.Floor(p.Body.Position.X / Chunk.TileSize), cy = (int)MathF.Floor(p.Body.Position.Y / Chunk.TileSize);
                    for (int x = cx - 10; x <= cx + 10; x++)
                        for (int y = cy - 8; y <= cy + 8; y++)
                        {
                            var st = sim.Chunks.GetCellState(x, y);
                            if (st == TileState.Solid) _cov.Tiles.Add(sim.Chunks.GetCellType(x, y).ToString());
                            else if (st != TileState.Empty) _cov.Tiles.Add(st.ToString());
                        }
                }
            }
        }

        // Which post-respawn channel left a player dead (FZ-3): spike contact or crystal wave.
        // Read from the spike cooldown table (an entry stamped this frame = a spike hit) and
        // the crystal field's per-victim last-hit frame.
        public static string DeathChannel(Simulation sim, PlayerCharacter p)
        {
            var parts = new List<string>();
            try
            {
                var spikes = typeof(Simulation).GetField("_spikes", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(sim);
                var cds = spikes.GetType().GetProperty("Cooldowns").GetValue(spikes) as System.Collections.IDictionary;
                if (cds != null && cds.Contains(p.Id)) parts.Add($"spike-cooldown {cds[p.Id]}");
            }
            catch (Exception e) { parts.Add("spike?" + e.GetType().Name); }
            try
            {
                var hits = sim.Chunks.Crystals.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    .Where(fi => fi.FieldType.IsGenericType && fi.FieldType.GetGenericTypeDefinition() == typeof(Dictionary<,>));
                foreach (var fi in hits)
                    if (fi.GetValue(sim.Chunks.Crystals) is System.Collections.IDictionary d)
                        foreach (System.Collections.DictionaryEntry de in d)
                            if (de.Key.ToString().Contains(p.Id.ToString())) parts.Add($"crystal {fi.Name}[{de.Key}]");
            }
            catch (Exception e) { parts.Add("crystal?" + e.GetType().Name); }
            return parts.Count == 0 ? "none-found" : string.Join("; ", parts);
        }
    }

    // Deepest SAT overlap of the body polygon into any single committed Solid z0 cell.
    private static readonly Polygon CellPoly = Polygon.CreateRectangle(Chunk.TileSize, Chunk.TileSize);
    public static float ExtentDepth(ChunkMap chunks, PhysicsBody b, out (int, int) cell)
    {
        cell = default; float best = 0f;
        var bb = b.Bounds;
        int x0 = (int)MathF.Floor(bb.Left / Chunk.TileSize), x1 = (int)MathF.Floor(bb.Right / Chunk.TileSize);
        int y0 = (int)MathF.Floor(bb.Top / Chunk.TileSize), y1 = (int)MathF.Floor(bb.Bottom / Chunk.TileSize);
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                if (!chunks.IsSolidCell(x, y)) continue;
                var c = Collision.Check(b.Polygon, b.Position, 0f, CellPoly, new Vector2((x + 0.5f) * Chunk.TileSize, (y + 0.5f) * Chunk.TileSize), 0f);
                if (c.Intersects && c.Depth > best) { best = c.Depth; cell = (x, y); }
            }
        return best;
    }
}
