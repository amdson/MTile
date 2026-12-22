using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;
using Xunit.Abstractions;

namespace MTile.Tests.Sweep;

// Combat fuzz, round two (Plans/sweep/COMBAT2_FINDINGS.md). Two "fighter personality"
// input generators stay in range and throw real gestures (the PLAYER_AGENTS.md gesture
// sheet) at each other on four left/right-symmetric terrains. Per run it checks universal
// invariants only - no feel numbers:
//   - P0/P1 role swap, mirrored about the arena centre, gives the mirrored run (REPORTED
//     only: contact-frame float asymmetry makes long bouts diverge; see the findings);
//   - rollback: restoring a snapshot and replaying the same inputs reproduces the run
//     (Simulation.Checksum + every player field, bit for bit);
//   - one HitId registers on a victim on at most one frame;
//   - no body-reaching hitbox is published by a player in NullAction / RecoveryAction;
//   - no combat flag is still set two frames after its own expiry frame;
//   - HP never rises except by a finished heal (straight to MaxHealth) or a respawn;
//   - after the fight, 300 frames of neutral input bring both players back to an idle,
//     flag-free state.
// Code-default tuning (no shipped configs loaded).
public class SweepCombat2FuzzTests(ITestOutputHelper output)
{
    const float Ts = Chunk.TileSize;
    const int W = SweepCombatRig.Width, Floor = SweepCombatRig.FloorRow;
    static readonly float MidX = SweepCombatRig.MidX;

    // ── terrains (all symmetric about MidX) ───────────────────────────────────────────
    public static ChunkMap Terrain(string name)
    {
        var c = SweepCombatRig.Floor();
        int mid = W / 2;
        void Solid(int x, int y) => c.EditorSetCell(x, y, TileState.Solid, TileType.Hardened);
        switch (name)
        {
            case "flat": break;
            case "wall":    // a wall 8 tiles either side of centre
                for (int y = 0; y < Floor; y++) { Solid(mid - 9, y); Solid(mid + 8, y); }
                break;
            case "corner":  // a 8-tile box: both fighters spend the bout cornered
                for (int y = 0; y < Floor; y++) { Solid(mid - 5, y); Solid(mid + 4, y); }
                break;
            case "ceiling": // four tiles of headroom across the middle
                for (int x = mid - 14; x < mid + 14; x++) Solid(x, Floor - 5);
                break;
        }
        return c;
    }

    static (Simulation sim, PlayerCharacter p0, PlayerCharacter p1) Make(string terrain, float gap)
    {
        float y = Floor * Ts - 14f;
        var sim = new Simulation(Terrain(terrain), new Vector2(MidX - gap * 0.5f, y));
        var (p1, _) = sim.AddSecondaryPlayer(new Vector2(MidX + gap * 0.5f, y));
        var p0 = sim.Player;
        // AddSecondaryPlayer does not record its spawn as the secondary's respawn point
        // (only the Stage path sets _secondSpawn; finding C2 in COMBAT2_FINDINGS.md), so a
        // KO'd P1 would come back near the world origin. Set it so the arena stays mirrored.
        typeof(Simulation).GetField("_secondSpawn", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(sim, new Vector2(MidX + gap * 0.5f, y));
        for (int i = 0; i < 30; i++) sim.Step(Aim(p1), Aim(p0));
        sim.Step(new PlayerInput { Right = true, MouseWorldPosition = p1.Body.Position },
                 new PlayerInput { Left = true, MouseWorldPosition = p0.Body.Position });
        p0.Body.Position = new Vector2(MidX - gap * 0.5f, p0.Body.Position.Y);
        p1.Body.Position = new Vector2(MidX + gap * 0.5f, p1.Body.Position.Y);
        p0.Body.Velocity = p1.Body.Velocity = Vector2.Zero;
        for (int i = 0; i < 10; i++) sim.Step(Aim(p1), Aim(p0));
        return (sim, p0, p1);
    }

    static PlayerInput Aim(PlayerCharacter at) => new() { MouseWorldPosition = at.Body.Position };

    // ── gestures (authored for an opponent at +x; mirrored about self otherwise) ──────
    // (k = frame inside the gesture, self, opp) -> input; null = gesture over.
    delegate PlayerInput? G(int k, Vector2 s, Vector2 o);

    static PlayerInput In(Vector2 aim, bool lmb = false, bool shift = false, bool space = false,
                          bool right = false, bool left = false, bool down = false)
        => new() { MouseWorldPosition = aim, LeftClick = lmb, Shift = shift, Space = space, Right = right, Left = left, Down = down };

    static PlayerInput? AirSwipe(int k, Vector2 s, Vector2 d)
    {
        if (k >= 30) return null;
        var i = In(s + new Vector2(5f, 0f), space: k < 6);
        if (k >= 8 && k < 24) { i.LeftClick = true; i.MouseWorldPosition = s + new Vector2(5f, 0f) + d * ((k - 8) / 15f); }
        if (k >= 24) i.MouseWorldPosition = s + new Vector2(5f, 0f) + d;
        return i;
    }

    static readonly Dictionary<string, G> Gestures = new()
    {
        ["click"]   = (k, s, o) => k >= 14 ? null : In(o, lmb: k == 0),
        ["click3"]  = (k, s, o) => k >= 44 ? null : In(o, lmb: k == 0 || k == 12 || k == 28),
        ["stab"]    = (k, s, o) =>
        {
            if (k >= 24) return null;
            var press = s + new Vector2(10f, 0f); var rel = s + new Vector2(70f, 0f);
            return k < 1 ? In(press, lmb: true) : k < 17 ? In(Vector2.Lerp(press, rel, k / 16f), lmb: true) : In(rel);
        },
        ["grab"]    = (k, s, o) => k >= 40 ? null : In(o, shift: k < 38, lmb: k >= 1 && k < 38),
        ["guard"]   = (k, s, o) => k >= 24 ? null : In(o, shift: k < 22),
        ["guardtap"]= (k, s, o) => k >= 8 ? null : In(o, shift: k < 6),
        ["crouch"]  = (k, s, o) => k >= 20 ? null : In(o, down: k <= 4, lmb: k == 2),
        ["hop"]     = (k, s, o) => k >= 26 ? null : In(o, space: k < 5, lmb: k == 8),
        ["kick"]    = (k, s, o) => AirSwipe(k, s, new Vector2(-60f, 0f)),
        ["hammer"]  = (k, s, o) => AirSwipe(k, s, new Vector2(0f, 60f)),
        ["pulse"]   = (k, s, o) =>
        {
            if (k >= 30) return null;
            if (k >= 24) return In(s + new Vector2(30f, 0f));
            float a = MathF.PI * 2f * k / 24f;
            return In(s + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 30f, lmb: true);
        },
        ["dashslash"] = (k, s, o) => k >= 24 ? null : In(o, space: k == 0, shift: k == 0, lmb: k == 4),
        ["walkin"]  = (k, s, o) => k >= 12 ? null : In(o, right: true, lmb: k == 9),
        ["jumpin"]  = (k, s, o) => k >= 30 ? null : In(o, space: k < 6, right: k < 20, lmb: k == 14),
        ["backoff"] = (k, s, o) => k >= 10 ? null : In(o, left: true),
        ["wait"]    = (k, s, o) => k >= 6 ? null : In(o),
    };

    static PlayerInput MirrorAbout(PlayerInput i, float x)
    {
        var m = i; m.Left = i.Right; m.Right = i.Left;
        m.MouseWorldPosition = new Vector2(2f * x - i.MouseWorldPosition.X, i.MouseWorldPosition.Y);
        return m;
    }

    // A personality: picks the next gesture from a weighted table given the spacing.
    sealed class Fighter
    {
        readonly Random _rng; readonly string _kind;
        string _g; int _k; int _side;
        public readonly Dictionary<string, int> Thrown = new();
        public Fighter(string kind, int seed) { _kind = kind; _rng = new Random(seed); }

        public PlayerInput Next(Vector2 s, Vector2 o)
        {
            for (int guardRail = 0; guardRail < 3; guardRail++)
            {
                if (_g == null)
                {
                    _g = Pick(MathF.Abs(o.X - s.X)); _k = 0;
                    _side = o.X >= s.X ? 1 : -1;     // a gesture keeps the side it started on
                    Thrown[_g] = Thrown.GetValueOrDefault(_g) + 1;
                }
                // Author in "opponent at +x" coordinates, then mirror about self if needed.
                var so = _side > 0 ? o : new Vector2(2f * s.X - o.X, o.Y);
                var i = Gestures[_g](_k++, s, so);
                if (i == null) { _g = null; continue; }
                return _side > 0 ? i.Value : MirrorAbout(i.Value, s.X);
            }
            return In(o);
        }

        string Pick(float dist)
        {
            (string g, int w)[] table = _kind switch
            {
                // Rusher: closes, then strings, stabs, grabs and goes airborne.
                "rusher" => dist > 60f
                    ? new[] { ("walkin", 6), ("dashslash", 2), ("jumpin", 2), ("stab", 1) }
                    : new[] { ("click", 4), ("click3", 4), ("stab", 2), ("grab", 3), ("crouch", 2), ("hop", 2),
                              ("kick", 2), ("hammer", 1), ("pulse", 1), ("dashslash", 1), ("guardtap", 1), ("walkin", 1) },
                // Turtle: holds ~40-60 px, guards and parries, punishes with fast buttons.
                _ => dist > 80f
                    ? new[] { ("walkin", 3), ("wait", 2), ("guard", 1) }
                    : dist < 30f
                    ? new[] { ("backoff", 3), ("grab", 2), ("click", 2), ("guardtap", 2), ("crouch", 1) }
                    : new[] { ("guard", 3), ("guardtap", 3), ("click", 2), ("stab", 2), ("wait", 2), ("crouch", 1),
                              ("pulse", 1), ("grab", 1), ("backoff", 1) },
            };
            int total = table.Sum(t => t.w), r = _rng.Next(total);
            foreach (var (g, w) in table) { if (r < w) return g; r -= w; }
            return table[0].g;
        }
    }

    // ── one bout ──────────────────────────────────────────────────────────────────────
    sealed class Bout
    {
        public List<(PlayerInput a, PlayerInput b)> Inputs = new();
        public List<string> Fp0 = new(), Fp1 = new();     // mirror-comparable discrete state
        public List<Vector4> K0 = new(), K1 = new();       // mirrored x, y, vx, vy
        public List<string> Violations = new();
        public Dictionary<string, int> Actions = new(), Outcomes = new();
        public Dictionary<string, int> Gestures0 = new(), Gestures1 = new();
    }

    static Bout Play(string terrain, string k0, int s0, string k1, int s1, int frames, bool checks,
                     List<(int frame, SimSnapshot snap)> snaps = null)
    {
        var (sim, p0, p1) = Make(terrain, 40f);
        var f0 = new Fighter(k0, s0); var f1 = new Fighter(k1, s1);
        var bout = new Bout();
        var ps = new[] { p0, p1 };
        int clanks = 0; sim.OnClank += (_, _, _, _) => clanks++;
        var respawned = new bool[2];
        sim.OnPlayerRespawn += (i, _) => { if (i >= 0 && i < 2) respawned[i] = true; };
        var hitIdFrames = new Dictionary<(int victim, int hid), int>();
        var prevHp = ps.Select(p => p.Health).ToArray();
        var prevGrabbed = new bool[2]; var prevThrown = new bool[2]; var prevInv = new bool[2];
        for (int f = 0; f < frames + 300; f++)
        {
            bool neutral = f >= frames;
            if (snaps != null && f % 97 == 13 && !neutral) snaps.Add((f, sim.Snapshot()));
            var a = neutral ? Aim(p1) : f0.Next(p0.Body.Position, p1.Body.Position);
            var b = neutral ? Aim(p0) : f1.Next(p1.Body.Position, p0.Body.Position);
            respawned[0] = respawned[1] = false;
            sim.Step(a, b);
            bout.Inputs.Add((a, b));
            bout.Fp0.Add(Discrete(p0)); bout.Fp1.Add(Discrete(p1));
            bout.K0.Add(Kin(p0, false)); bout.K1.Add(Kin(p1, true));
            if (!checks) continue;

            for (int i = 0; i < 2; i++)
            {
                var p = ps[i]; var opp = ps[1 - i]; var c = p.Combat;
                string who = $"f{f} P{i}";
                bout.Actions[p.CurrentActionName] = bout.Actions.GetValueOrDefault(p.CurrentActionName) + 1;
                // Hit once per HitId per victim: opp's live HitId connected on p this frame.
                int hid = opp.CurrentActionVars.HitId;
                if (hid != 0 && opp.CombatSystem.PeekHits(hid) > 0)
                {
                    if (hitIdFrames.TryGetValue((i, hid), out int first) && first != f)
                        bout.Violations.Add($"{who}: HitId {hid} ({opp.CurrentActionName}) connected again (first f{first})");
                    hitIdFrames.TryAdd((i, hid), f);
                    Count(bout, "hit");
                }
                // Hitboxes outside an action. (On a respawn frame they are the swing of the life
                // that just ended.)
                if (!respawned[i] && p.CurrentActionName is ("NullAction" or "RecoveryAction"))
                {
                    int n = sim.Hitboxes.All.Count(h => h.Source == p.Id && h.Targets != HitTargets.TilesOnly);
                    if (n > 0) bout.Violations.Add($"{who}: {n} body hitbox(es) published in {p.CurrentActionName}");
                }
                // Stale combat flags.
                int fr = p.Frame;
                if (c.HitstunActive && c.HitstunExpireFrame < fr - 1) bout.Violations.Add($"{who}: hitstun set {fr - c.HitstunExpireFrame}f past expiry");
                if (c.StunActive && c.StunExpireFrame < fr - 1) bout.Violations.Add($"{who}: stun set {fr - c.StunExpireFrame}f past expiry");
                if (c.HitstopActive && c.HitstopExpireFrame < fr - 1) bout.Violations.Add($"{who}: hitstop set {fr - c.HitstopExpireFrame}f past expiry");
                if (c.GrabbedActive && c.GrabbedExpireFrame < fr - 1) bout.Violations.Add($"{who}: grabbed set {fr - c.GrabbedExpireFrame}f past expiry");
                // HP rises only by a finished heal or respawn.
                float rise = p.Health - prevHp[i];
                if (rise > 1e-4f && p.Health != p.MaxHealth && !respawned[i]) bout.Violations.Add($"{who}: HP rose {rise:F3} to {p.Health:F3}, neither healed nor respawned");
                if (!p.IsAlive) bout.Violations.Add($"{who}: ended the frame dead (hp {p.Health:F3})");
                prevHp[i] = p.Health;
                // Outcome coverage.
                if (c.LastParryFrame == fr) Count(bout, "parry");
                if (c.LastBlockFrame == fr) Count(bout, rise < -1e-4f ? "block+chip" : "block");
                if (c.GrabbedActive && !prevGrabbed[i]) Count(bout, "grabbed");
                if (c.Thrown && !prevThrown[i]) Count(bout, "thrown");
                bool inv = c.IsInvulnerable(fr);
                if (inv && !prevInv[i]) Count(bout, "tech");
                if (respawned[i]) Count(bout, "KO");
                if (c.Launched && c.LastHitFrame == fr) Count(bout, "launch");
                prevGrabbed[i] = c.GrabbedActive; prevThrown[i] = c.Thrown; prevInv[i] = inv;
            }
            if (p0.Combat.LastHitFrame == p0.Frame && p1.Combat.LastHitFrame == p1.Frame) Count(bout, "trade");
        }
        bout.Outcomes["clank"] = clanks;
        foreach (var (g, n) in f0.Thrown) bout.Gestures0[g] = n;
        foreach (var (g, n) in f1.Thrown) bout.Gestures1[g] = n;
        if (checks)
            for (int i = 0; i < 2; i++)
            {
                var p = ps[i]; var c = p.Combat;
                bool idle = p.CurrentActionName == "NullAction" && !c.HitstunActive && !c.StunActive && !c.HitstopActive
                            && !c.GrabbedActive && !c.GuardActive && !c.Launched;
                if (!idle) bout.Violations.Add($"end P{i}: not idle after 300 neutral frames: {C2Rig.Flags(p)}");
            }
        return bout;
    }

    static void Count(Bout b, string k) => b.Outcomes[k] = b.Outcomes.GetValueOrDefault(k) + 1;

    public static IEnumerable<object[]> Cases()
    {
        foreach (var t in new[] { "flat", "wall", "corner", "ceiling" })
            foreach (var (k0, k1) in new[] { ("rusher", "turtle"), ("rusher", "rusher"), ("turtle", "rusher") })
                foreach (int seed in new[] { 1, 2 })
                    yield return new object[] { t, k0, k1, seed };
    }

    // Invariants above, per bout.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Fuzz_CombatInvariantsHold(string terrain, string k0, string k1, int seed)
    {
        const int Frames = 900;
        var bout = Play(terrain, k0, seed * 1000 + 7, k1, seed * 1000 + 11, Frames, checks: true);
        output.WriteLine($"{terrain} {k0}#{seed} vs {k1}: gestures P0 {string.Join(" ", bout.Gestures0.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))}");
        output.WriteLine($"  gestures P1 {string.Join(" ", bout.Gestures1.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))}");
        output.WriteLine($"  actions {string.Join(" ", bout.Actions.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))}");
        output.WriteLine($"  outcomes {string.Join(" ", bout.Outcomes.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}"))}");

        // Rollback: restore snapshots, replay the recorded inputs for 120 frames.
        var (sim, p0, p1) = Make(terrain, 40f);
        var refRun = new List<string>();
        var snapsRef = new List<(int, SimSnapshot)>();
        for (int f = 0; f < bout.Inputs.Count; f++)
        {
            if (f % 97 == 13 && f < Frames) snapsRef.Add((f, sim.Snapshot()));
            sim.Step(bout.Inputs[f].a, bout.Inputs[f].b);
            refRun.Add(Print(sim, p0, p1));
        }
        // Newest first: the terrain journal only rewinds (RollbackSession never restores
        // forward), so each restore must go back in time from where the sim stands.
        for (int s = snapsRef.Count - 1; s >= 0; s -= 3)
        {
            var (at, snap) = snapsRef[s];
            sim.Restore(snap);
            for (int f = at; f < Math.Min(at + 120, bout.Inputs.Count); f++)
            {
                sim.Step(bout.Inputs[f].a, bout.Inputs[f].b);
                var got = Print(sim, p0, p1);
                if (got != refRun[f])
                {
                    bout.Violations.Add($"rollback: restore @f{at} diverges at f{f}: {FirstDiff(refRun[f], got)}");
                    break;
                }
            }
        }
        // Role swap: P0 plays k1/seed1, P1 plays k0/seed0; compare mirrored.
        var swap = Play(terrain, k1, seed * 1000 + 11, k0, seed * 1000 + 7, Frames, checks: false);
        // Discrete state must match exactly; kinematics within 1 px (float mirror drift is
        // expected - 2*MidX - x is not exact - and is reported, not failed).
        int drift = -1; float maxDrift = 0f;
        for (int f = 0; f < bout.Fp0.Count; f++)
        {
            float d = MathF.Max(Dist(bout.K0[f], swap.K1[f]), Dist(bout.K1[f], swap.K0[f]));
            if (d > 1e-3f && drift < 0) drift = f;
            if (bout.Fp0[f] != swap.Fp1[f] || bout.Fp1[f] != swap.Fp0[f] || d > 1f)
            {
                // Reported, not failed: every divergence seen traces back to a kinematic
                // difference on a ground/wall contact frame (finding C2 "mirror asymmetry");
                // Probe_RoleSwapTrace prints them frame by frame.
                output.WriteLine($"  NOTE role swap diverges at f{f} (float drift first seen f{drift}, max {maxDrift:F4} px before):\n" +
                    $"    A.P0 {bout.Fp0[f]} {bout.K0[f]}\n    B.P1 {swap.Fp1[f]} {swap.K1[f]}\n    A.P1 {bout.Fp1[f]} {bout.K1[f]}\n    B.P0 {swap.Fp0[f]} {swap.K0[f]}");
                break;
            }
            maxDrift = MathF.Max(maxDrift, d);
        }
        output.WriteLine($"  role swap: float drift first at f{drift}, max {maxDrift:F4} px while discrete state agreed");

        foreach (var v in bout.Violations.Take(25)) output.WriteLine("VIOLATION " + v);
        Assert.True(bout.Violations.Count == 0, $"{bout.Violations.Count} invariant violation(s); first: {bout.Violations.FirstOrDefault()}");
    }

    // Frame trace of a role-swap divergence: both runs, actual world coordinates.
    [Theory]
    [Trait("SweepClass", "probe")]
    [InlineData("flat", "turtle", "rusher", 1, 104, 120)]
    [InlineData("corner", "rusher", "rusher", 1, 160, 171)]
    [InlineData("corner", "rusher", "turtle", 2, 320, 331)]
    public void Probe_RoleSwapTrace(string terrain, string k0, string k1, int seed, int from, int to)
    {
        var a = Play(terrain, k0, seed * 1000 + 7, k1, seed * 1000 + 11, 900, checks: false);
        var b = Play(terrain, k1, seed * 1000 + 11, k0, seed * 1000 + 7, 900, checks: false);
        for (int f = from; f <= to; f++)
        {
            output.WriteLine($"f{f} A: P0[{k0}] {a.Fp0[f]} {a.K0[f]} in={Show(a.Inputs[f].a)}");
            output.WriteLine($"     B: P1[{k0}] {b.Fp1[f]} {b.K1[f]} (mirrored) in={Show(b.Inputs[f].b)}");
            output.WriteLine($"     A: P1[{k1}] {a.Fp1[f]} {a.K1[f]} (mirrored) in={Show(a.Inputs[f].b)}");
            output.WriteLine($"     B: P0[{k1}] {b.Fp0[f]} {b.K0[f]} in={Show(b.Inputs[f].a)}");
        }
    }

    // Mirror symmetry of one player's landing: same state mirrored about MidX on the flat
    // floor (tile grid symmetric about MidX), neutral input. Prints the largest velocity
    // difference over the 20 frames after release, per launch.
    [Fact]
    [Trait("SweepClass", "probe")]
    public void Probe_MirroredLanding_VelocityAsymmetry()
    {
        float worst = 0f; string worstAt = "";
        foreach (float d in new[] { 0.5f, 5.5f, 28.13f, 40f })
        foreach (float vx in new[] { 0f, 4.49f, 30f, 120f })
        foreach (float vy in new[] { 40f, 80f, 200f })
        {
            var runs = new List<Vector4>[2];
            for (int m = 0; m < 2; m++)
            {
                float sgn = m == 0 ? -1f : 1f;
                var sim = new Simulation(Terrain("flat"), new Vector2(MidX + sgn * d, Floor * Ts - 30f));
                var p = sim.Player;
                for (int i = 0; i < 20; i++) sim.Step(new PlayerInput { MouseWorldPosition = p.Body.Position + new Vector2(sgn * 40f, 0f) });
                p.Body.Position = new Vector2(MidX + sgn * d, Floor * Ts - 24f);
                p.Body.Velocity = new Vector2(sgn * vx, vy);
                runs[m] = new List<Vector4>();
                for (int i = 0; i < 20; i++)
                {
                    sim.Step(new PlayerInput { MouseWorldPosition = p.Body.Position + new Vector2(sgn * 40f, 0f) });
                    runs[m].Add(new Vector4(MathF.Abs(p.Body.Position.X - MidX), p.Body.Position.Y, sgn * p.Body.Velocity.X, p.Body.Velocity.Y));
                }
            }
            for (int i = 0; i < 20; i++)
            {
                float dv = MathF.Max(MathF.Abs(runs[0][i].Z - runs[1][i].Z), MathF.Abs(runs[0][i].W - runs[1][i].W));
                if (dv > worst) { worst = dv; worstAt = $"d={d} vx={vx} vy={vy} frame {i}: L {runs[0][i]} R {runs[1][i]}"; }
            }
        }
        output.WriteLine($"worst mirrored velocity difference {worst:F4} px/s at {worstAt}");
    }

    static string Show(PlayerInput i)
        => $"{(i.LeftClick ? "L" : "")}{(i.Shift ? "S" : "")}{(i.Space ? "J" : "")}{(i.Left ? "<" : "")}{(i.Right ? ">" : "")}{(i.Down ? "v" : "")}@({i.MouseWorldPosition.X:F2},{i.MouseWorldPosition.Y:F2})";

    static string Discrete(PlayerCharacter p)
    {
        var c = p.Combat;
        return $"hp={p.Health:F2} act={p.CurrentActionName} mv={p.CurrentStateName} hs={c.HitstunActive} st={c.StunActive} " +
               $"stop={c.HitstopActive} la={c.Launched} grab={c.GrabbedActive} guard={c.GuardActive}";
    }
    static Vector4 Kin(PlayerCharacter p, bool mirror)
        => new(mirror ? 2f * MidX - p.Body.Position.X : p.Body.Position.X, p.Body.Position.Y,
               mirror ? -p.Body.Velocity.X : p.Body.Velocity.X, p.Body.Velocity.Y);
    static float Dist(Vector4 a, Vector4 b) => MathF.Max(MathF.Abs(a.X - b.X), MathF.Abs(a.Y - b.Y));

    static string Print(Simulation sim, PlayerCharacter p0, PlayerCharacter p1)
    {
        var t = typeof(Simulation);
        var bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        object hid = t.GetField("_hitIds", bf)?.GetValue(sim);
        object hv = hid?.GetType().GetProperty("Value")?.GetValue(hid) ?? hid?.GetType().GetField("Value")?.GetValue(hid);
        object world = t.GetField("_world", bf)?.GetValue(sim);
        object slots = world?.GetType().GetProperty("SlotCount")?.GetValue(world);
        return $"{sim.Checksum()} terrain={sim.Chunks.ChecksumTerrain()} hid={hv} slots={slots} | {SweepDump.Player(p0)} || {SweepDump.Player(p1)}";
    }

    static string FirstDiff(string a, string b)
    {
        int i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        int s = Math.Max(0, i - 60);
        return $"ref '…{a.Substring(s, Math.Min(140, a.Length - s))}' got '…{b.Substring(s, Math.Min(140, b.Length - s))}'";
    }
}
