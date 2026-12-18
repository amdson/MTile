using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;

namespace MTile.Tests.Sweep;

// Spec-first combat sweep harness (Plans/sweep/COMBAT_REQUIREMENTS.md). Drives a REAL
// Simulation with two players through Step(p0, p1) - not SimRunner.RunMulti, which skips
// respawn and other phases (Sim/MAP.md).
//
// A scenario is written in ROLE terms: A starts on the left, B on the right, on a flat
// floor symmetric about x = 0. The runner can put A in either player slot (P1 / P2) and
// can mirror the whole world in x, so one scenario yields the slot-swap and mirror
// variants for the symmetry invariants. Every trace record is reported back in the
// canonical frame (role A, un-mirrored x).
public static class SweepCombatSpecHarness
{
    public const float Dt = Simulation.FixedDt;

    // 80 tiles wide, symmetric about x = 0 (tile edges at multiples of 11), floor top at y = 132.
    public const int   AirRows   = 12;
    public const float FloorTopY = AirRows * Chunk.TileSize;
    public const int   HalfWidthTiles = 40;
    public const int   SettleFrames = 30;    // scripts start after this many idle frames

    // wallFromTile..wallToTile (global tile x, inclusive) are solid on every air row.
    public static ChunkMap Arena(int ceilingRow = -1, int wallFromTile = int.MaxValue, int wallToTile = int.MinValue)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < AirRows; r++)
        {
            var row = new char[2 * HalfWidthTiles];
            for (int c = 0; c < row.Length; c++)
            {
                int gx = c - HalfWidthTiles;
                row[c] = r == ceilingRow || (gx >= wallFromTile && gx <= wallToTile) ? 'X' : 'O';
            }
            sb.AppendLine(new string(row));
        }
        sb.AppendLine(new string('X', 2 * HalfWidthTiles));
        sb.AppendLine(new string('X', 2 * HalfWidthTiles));
        return SimTerrain.FromAscii(sb.ToString(), originTileX: -HalfWidthTiles, originTileY: 0);
    }

    public static float SpawnY => FloorTopY - SimRunner.StandRest - 2f;

    public static PlayerInput Mirror(PlayerInput i)
    {
        var m = i;
        m.Left = i.Right; m.Right = i.Left;
        m.MouseWorldPosition = new Vector2(-i.MouseWorldPosition.X, i.MouseWorldPosition.Y);
        return m;
    }
}

// Script: (scenario frame, after settle) -> input in the canonical (un-mirrored) frame.
public delegate PlayerInput RoleScript(int frame);

public sealed class SweepScenario
{
    public float AX = -15f, BX = 15f;
    public RoleScript A = _ => default;
    public RoleScript B = _ => default;
    public int Frames = 90;
    public Func<ChunkMap> Terrain = () => SweepCombatSpecHarness.Arena();
    // Optional hook run on the sim right before a given scenario frame is stepped
    // (terrain edits etc). Must be deterministic; it is replayed on restore runs.
    public Action<Simulation, int, bool> BeforeStep;   // (sim, frame, mirrored)
}

public struct RoleFrame
{
    public float X, Y, VX, VY, Health, DamageTaken;
    public string State, Action;
    public bool Hitstun, Stun, Launched, Hitstop, Guard, GuardCharged, Grabbed;
    public int Facing;
    public float ActionTime;   // ActionVars.TimeInState (not part of Key)
    public List<(int HitId, float BodyDamage, float Damage)> Hitboxes;   // published this frame by this role

    public string Key(bool exact)
    {
        string F(float v) => exact ? BitConverter.SingleToInt32Bits(v).ToString() : v.ToString("F2", CultureInfo.InvariantCulture);
        var hb = Hitboxes == null ? "" : string.Join(",", Hitboxes.Select(h => $"{h.BodyDamage:F3}"));
        return $"{F(X)},{F(Y)};{F(VX)},{F(VY)}|hp{F(Health)}|{State}/{Action}|f{Facing}|" +
               $"{(Hitstun ? "H" : "-")}{(Stun ? "S" : "-")}{(Launched ? "L" : "-")}{(Hitstop ? "T" : "-")}" +
               $"{(Guard ? "G" : "-")}{(GuardCharged ? "C" : "-")}{(Grabbed ? "B" : "-")}|hb[{hb}]";
    }
}

public sealed class SweepTrace
{
    public readonly List<RoleFrame> A = new(), B = new();
    public bool AIsP1, Mirrored;
    public int Count => A.Count;

    public string Dump(int from = 0, int to = int.MaxValue)
    {
        var sb = new StringBuilder();
        for (int i = Math.Max(0, from); i < Math.Min(Count, to); i++)
            sb.AppendLine($"{i,3} A {A[i].Key(false)}   B {B[i].Key(false)}");
        return sb.ToString();
    }

    public int FirstFrame(Func<RoleFrame, bool> pred, bool roleA)
    {
        var l = roleA ? A : B;
        for (int i = 0; i < l.Count; i++) if (pred(l[i])) return i;
        return -1;
    }
}

public sealed class SweepRun
{
    public readonly Simulation Sim;
    public readonly PlayerCharacter PA, PB;
    public readonly bool AIsP1, Mirrored;
    private readonly SweepScenario _s;
    public int Frame { get; private set; }

    public SweepRun(SweepScenario s, bool aIsP1 = true, bool mirrored = false)
    {
        _s = s; AIsP1 = aIsP1; Mirrored = mirrored;
        float sx = mirrored ? -1f : 1f;
        var a = new Vector2(sx * s.AX, SweepCombatSpecHarness.SpawnY);
        var b = new Vector2(sx * s.BX, SweepCombatSpecHarness.SpawnY);
        Sim = new Simulation(s.Terrain(), aIsP1 ? a : b);
        var (p2, _) = Sim.AddSecondaryPlayer(aIsP1 ? b : a);
        PA = aIsP1 ? Sim.Player : p2;
        PB = aIsP1 ? p2 : Sim.Player;
        // Settle. Frame 15 (grounded by then) taps each player toward the other so both FACE each other:
        // the default facing is world +1, which would make the mirrored world start
        // asymmetric. Then both stand still.
        for (int i = 0; i < SweepCombatSpecHarness.SettleFrames; i++)
        {
            var ia = Idle(PA); var ib = Idle(PB);
            if (i == 15) { ia.Right = !mirrored; ia.Left = mirrored; ib.Left = !mirrored; ib.Right = mirrored; }
            if (aIsP1) Sim.Step(ia, ib); else Sim.Step(ib, ia);
        }
    }

    private PlayerInput Idle(PlayerCharacter p) => new PlayerInput
    {
        MouseWorldPosition = p.Body.Position + new Vector2(p == PA ? (Mirrored ? -30f : 30f) : (Mirrored ? 30f : -30f), 0f),
    };

    public PlayerInput InputFor(bool roleA, int frame)
    {
        var i = (roleA ? _s.A : _s.B)(frame);
        return Mirrored ? SweepCombatSpecHarness.Mirror(i) : i;
    }

    public void StepOne(SweepTrace trace)
    {
        _s.BeforeStep?.Invoke(Sim, Frame, Mirrored);
        var ia = InputFor(true, Frame);
        var ib = InputFor(false, Frame);
        if (AIsP1) Sim.Step(ia, ib); else Sim.Step(ib, ia);
        Frame++;
        trace?.A.Add(Record(PA));
        trace?.B.Add(Record(PB));
    }

    public void SetFrame(int f) => Frame = f;

    public RoleFrame Record(PlayerCharacter p)
    {
        float sx = Mirrored ? -1f : 1f;
        var c = p.Combat;
        var hbs = new List<(int, float, float)>();
        foreach (var h in Sim.Hitboxes.All)
            if (h.Owner == p.Faction) hbs.Add((h.HitId, h.BodyDamage, h.Damage));
        return new RoleFrame
        {
            X = sx * p.Body.Position.X, Y = p.Body.Position.Y,
            VX = sx * p.Body.Velocity.X, VY = p.Body.Velocity.Y,
            Health = p.Health, DamageTaken = c.DamageTaken,
            State = p.CurrentStateName, Action = p.CurrentActionName,
            Facing = (int)sx * p.Facing,
            Hitstun = c.HitstunActive, Stun = c.StunActive, Launched = c.Launched,
            Hitstop = c.HitstopActive, Guard = c.GuardActive, GuardCharged = c.GuardCharged,
            Grabbed = c.GrabbedActive,
            Hitboxes = hbs,
            ActionTime = p.CurrentActionVars.TimeInState,
        };
    }

    public static SweepTrace Run(SweepScenario s, bool aIsP1 = true, bool mirrored = false)
    {
        var r = new SweepRun(s, aIsP1, mirrored);
        var t = new SweepTrace { AIsP1 = aIsP1, Mirrored = mirrored };
        for (int f = 0; f < s.Frames; f++) r.StepOne(t);
        return t;
    }

    // R40: snapshot at frame k (before stepping it), run on, restore, replay; the replayed
    // tail must be bit-identical to the uninterrupted trace. Returns a failure message or null.
    public static string CheckRollback(SweepScenario s, SweepTrace reference, IEnumerable<int> snapFrames,
                                       bool aIsP1 = true)
    {
        foreach (int k in snapFrames)
        {
            if (k <= 0 || k >= s.Frames) continue;
            var r = new SweepRun(s, aIsP1);
            for (int f = 0; f < k; f++) r.StepOne(null);
            var snap = r.Sim.Snapshot();
            // Diverge a little on purpose (different inputs) so a restore that misses state shows.
            for (int f = k; f < Math.Min(s.Frames, k + 20); f++)
                r.Sim.Step(new PlayerInput { Left = true, LeftClick = f % 3 == 0 }, new PlayerInput { Right = true, Shift = true });
            r.Sim.Restore(snap);
            r.SetFrame(k);
            var t = new SweepTrace();
            for (int f = k; f < s.Frames; f++) r.StepOne(t);
            for (int i = 0; i < t.Count; i++)
            {
                int f = k + i;
                string ea = reference.A[f].Key(true), eb = reference.B[f].Key(true);
                string ga = t.A[i].Key(true), gb = t.B[i].Key(true);
                if (ea != ga || eb != gb)
                    return $"rollback at k={k} diverged at frame {f}:\n  ref A {reference.A[f].Key(false)}\n  got A {t.A[i].Key(false)}\n" +
                           $"  ref B {reference.B[f].Key(false)}\n  got B {t.B[i].Key(false)}";
            }
        }
        return null;
    }

    // R39: two identical runs, bit-identical.
    public static string CheckDeterministic(SweepScenario s, SweepTrace reference, bool aIsP1 = true, bool mirrored = false)
    {
        var t = Run(s, aIsP1, mirrored);
        for (int f = 0; f < s.Frames; f++)
            if (t.A[f].Key(true) != reference.A[f].Key(true) || t.B[f].Key(true) != reference.B[f].Key(true))
                return $"non-deterministic at frame {f}";
        return null;
    }

    // R41: compare two traces in role terms. Discrete fields exact; continuous with tolerance.
    public static string CompareRoles(SweepTrace x, SweepTrace y, float posTol = 0.05f, float hpTol = 1e-4f)
    {
        for (int f = 0; f < Math.Min(x.Count, y.Count); f++)
        {
            foreach (var (rx, ry, name) in new[] { (x.A[f], y.A[f], "A"), (x.B[f], y.B[f], "B") })
            {
                string why = null;
                if (rx.Action != ry.Action) why = $"action {rx.Action} vs {ry.Action}";
                else if (rx.State != ry.State) why = $"state {rx.State} vs {ry.State}";
                else if (MathF.Abs(rx.Health - ry.Health) > hpTol) why = $"health {rx.Health} vs {ry.Health}";
                else if (rx.Hitstun != ry.Hitstun || rx.Stun != ry.Stun || rx.Launched != ry.Launched
                         || rx.Hitstop != ry.Hitstop || rx.Guard != ry.Guard || rx.Grabbed != ry.Grabbed)
                    why = "combat flags";
                else if (MathF.Abs(rx.X - ry.X) > posTol || MathF.Abs(rx.Y - ry.Y) > posTol) why = $"pos ({rx.X:F2},{rx.Y:F2}) vs ({ry.X:F2},{ry.Y:F2})";
                if (why != null)
                    return $"role {name} differs at frame {f}: {why}\n  x: {rx.Key(false)}\n  y: {ry.Key(false)}";
            }
        }
        return null;
    }
}

// Input building blocks, in canonical (A-left, facing right) coordinates.
public static class SweepInputs
{
    public static readonly float Y = SweepCombatSpecHarness.SpawnY;

    // A one-frame LMB press at `at` with the cursor at `cursor` -> a Click (slash).
    public static RoleScript Clicks(Vector2 cursor, params int[] at)
        => f => new PlayerInput { LeftClick = at.Contains(f), MouseWorldPosition = cursor };

    // Stab gesture: press at `at`, hold 16 frames while the cursor sits `swipe` past the
    // press point, release. (Hold > 0.2 s click cap and a >= 12 px swipe; AGENTS gesture sheet.)
    public static RoleScript Stab(Vector2 press, Vector2 release, int at)
        => f => f < at ? new PlayerInput { MouseWorldPosition = press }
              : f == at ? new PlayerInput { LeftClick = true, MouseWorldPosition = press }
              : f <= at + 16 ? new PlayerInput { LeftClick = true, MouseWorldPosition = release }
              : new PlayerInput { MouseWorldPosition = release };

    public static RoleScript Guard(Vector2 aim, int from, int to = int.MaxValue)
        => f => new PlayerInput { Shift = f >= from && f < to, MouseWorldPosition = aim };

    public static RoleScript Idle(Vector2 cursor) => _ => new PlayerInput { MouseWorldPosition = cursor };

    public static RoleScript Then(this RoleScript first, int switchAt, RoleScript second)
        => f => f < switchAt ? first(f) : second(f);
}

// Shared assertions run over every scenario (R13, R39, R40).
public static class SweepChecks
{
    // R13: once a role's action changes away from the one that published HitId h, h must
    // never be published again by that role.
    public static string NoHitboxOutlivesItsAction(SweepTrace t)
    {
        foreach (var (list, name) in new[] { (t.A, "A"), (t.B, "B") })
        {
            var idOwner = new Dictionary<int, (string Action, int LastFrame)>();
            var closed = new HashSet<int>();
            for (int f = 0; f < list.Count; f++)
            {
                var r = list[f];
                foreach (var h in r.Hitboxes)
                {
                    if (closed.Contains(h.HitId))
                        return $"role {name}: HitId {h.HitId} published at frame {f} after its action ended (now {r.Action})";
                    if (idOwner.TryGetValue(h.HitId, out var o) && o.Action != r.Action)
                        return $"role {name}: HitId {h.HitId} published by {r.Action} at {f}, earlier by {o.Action}";
                    idOwner[h.HitId] = (r.Action, f);
                }
                foreach (var kv in idOwner)
                    if (kv.Value.Action != r.Action && !closed.Contains(kv.Key)) closed.Add(kv.Key);
            }
        }
        return null;
    }

    public static void Standard(SweepScenario s, SweepTrace t, Xunit.Abstractions.ITestOutputHelper output)
    {
        Assert.Null(NoHitboxOutlivesItsAction(t));
        Assert.Null(SweepRun.CheckDeterministic(s, t));
        var msg = SweepRun.CheckRollback(s, t, new[] { 1, s.Frames / 4, s.Frames / 3, s.Frames / 2, 2 * s.Frames / 3 });
        if (msg != null) output?.WriteLine(msg);
        Assert.Null(msg);
    }
}
