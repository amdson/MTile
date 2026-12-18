using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;
using static MTile.Tests.Sweep.SweepInputs;

namespace MTile.Tests.Sweep;

// C2-1 (Plans/sweep/COMBAT2_FINDINGS.md): ONE hitbox-window sweep over every attack that
// declares FrameData. Replaces the pilot's SweepCombatSpecFrameDataTests and
// SweepCombatFrameWindowTests (CS-1 / CC-1).
//
// Every expected number is read from FrameData at test time (reflection on the nested
// const class), converted to frames the way FrameData's header defines them:
//   Startup  first frame the hitbox exists (1-based: the Enter frame is frame 1)
//   Active   how long the hitbox stays out (a count of frames)
//   Total    the action's own length (it exits when TimeInState reaches it)
//   EndLag   the recovery stamped on exit (RecoveryExpireFrame - exit frame)
// Decimal frames (10.8f, 16.2f, 7.98f) "still land on the same frame": a time threshold
// t is first reached on frame ceil(t*60).
//
// Measured on the action's OWN clock: a frame counts only if the action's TimeInState
// advanced on it, so attacker hitstop (GuardRetaliate / GrabbedSlash rows connect)
// never inflates a count. Body-reaching boxes only (Targets != TilesOnly).
public class SweepCombat2FrameWindowTests(ITestOutputHelper output)
{
    // ---- FrameData access -------------------------------------------------------------
    internal static float? FD(string cls, string field)
    {
        var t = typeof(FrameData).GetNestedType(cls);
        var f = t?.GetField(field);
        return f == null ? null : (float)f.GetValue(null);
    }
    internal static int? Fr(string cls, string field)
        => FD(cls, field) is float s ? (int)MathF.Ceiling(s * 60f - 1e-3f) : null;

    // ---- Recording ----------------------------------------------------------------------
    internal sealed class Rec
    {
        public string Action;
        public float Tis;
        public int HitId, PFrame, BodyBoxes, SweetBoxes, Entities;
        public bool RecoveryActive, Latched, TntReleased, Hitstop;
        public int RecoveryExpire;
    }

    internal static Rec Record(SweepRun r, PlayerCharacter p)
    {
        var v = p.CurrentActionVars;
        var rec = new Rec
        {
            Action = p.CurrentActionName, Tis = v.TimeInState, HitId = v.HitId, PFrame = p.Frame,
            RecoveryActive = p.Abilities.Condition.RecoveryActive,
            RecoveryExpire = p.Abilities.Condition.RecoveryExpireFrame,
            Latched = !v.GrabVictim.IsNone, TntReleased = v.TntReleased,
            Hitstop = p.Combat.HitstopActive, Entities = r.Sim.Entities.Count,
        };
        foreach (var h in r.Sim.Hitboxes.All)
        {
            if (h.Source != p.Id || h.HitId != v.HitId || h.Targets == HitTargets.TilesOnly) continue;
            rec.BodyBoxes++;
            if (h.SweetSpot) rec.SweetBoxes++;
        }
        return rec;
    }

    internal static List<Rec> RunA(SweepScenario s, Action<SweepRun, int> before = null)
    {
        var r = new SweepRun(s);
        var list = new List<Rec>();
        for (int f = 0; f < s.Frames; f++)
        {
            before?.Invoke(r, f);
            r.StepOne(null);
            list.Add(Record(r, r.PA));
        }
        return list;
    }

    public sealed class Measured
    {
        public int Entry = -1, Exit = -1;          // indices into the record list
        public int? Startup, Active, Total, EndLag, SweetActive;
        public bool RanToEnd;
        public string Next;
        public string Detail;
    }

    // First activation of `action`, measured on its own clock.
    internal static Measured Measure(List<Rec> recs, string action, int occurrence = 0)
    {
        var m = new Measured();
        int seen = 0;
        for (int i = 0; i < recs.Count; i++)
        {
            if (recs[i].Action != action || (i > 0 && recs[i - 1].Action == action)) continue;
            if (seen++ < occurrence) continue;
            m.Entry = i; break;
        }
        if (m.Entry < 0) return m;
        int x = m.Entry;
        while (x < recs.Count && recs[x].Action == action) x++;
        m.Exit = x;
        m.Next = x < recs.Count ? recs[x].Action : "(end of run)";
        int clock = 0, boxFrames = 0, sweetFrames = 0;
        var sb = new StringBuilder();
        float prev = float.NaN;
        for (int i = m.Entry; i < x; i++)
        {
            bool adv = i == m.Entry || recs[i].Tis != prev;
            prev = recs[i].Tis;
            if (adv) clock++;
            if (recs[i].BodyBoxes > 0)
            {
                boxFrames++;
                if (m.Startup == null) m.Startup = clock;
            }
            if (recs[i].SweetBoxes > 0) sweetFrames++;
            sb.Append(recs[i].BodyBoxes > 0 ? 'X' : adv ? '.' : 'z');
        }
        m.Active = m.Startup == null ? null : boxFrames;
        m.SweetActive = sweetFrames;
        m.Total = clock;
        m.RanToEnd = x < recs.Count;
        if (x < recs.Count && recs[x].RecoveryActive)
            m.EndLag = recs[x].RecoveryExpire - recs[x].PFrame;
        m.Detail = sb.ToString();
        return m;
    }

    // ---- Scenarios (A at -15 facing right, B parked 300 px away unless stated) ----------
    private static readonly Vector2 Right = new(60f, Y);

    internal static RoleScript AirSwipe(Vector2 swipe)
        => f =>
        {
            var basePos = new Vector2(-15f, Y - 40f);
            var i = new PlayerInput { Space = f >= 2 && f < 8, MouseWorldPosition = basePos + new Vector2(30f, 0f) };
            if (f >= 6 && f <= 22) { i.LeftClick = true; i.MouseWorldPosition = basePos + (f == 6 ? Vector2.Zero : swipe); }
            if (f > 22) i.MouseWorldPosition = basePos + swipe;
            return i;
        };

    internal static RoleScript Circle(Vector2 centre, int at)
        => f =>
        {
            if (f < at) return new PlayerInput { MouseWorldPosition = centre + new Vector2(30f, 0f) };
            int k = f - at;
            if (k > 26) return new PlayerInput { MouseWorldPosition = centre + new Vector2(30f, 0f) };
            float ang = MathF.Min(k, 24) / 24f * MathF.Tau;
            return new PlayerInput { LeftClick = k <= 25, MouseWorldPosition = centre + 30f * new Vector2(MathF.Cos(ang), MathF.Sin(ang)) };
        };

    // (row name, FrameData class, action class name)
    public static IEnumerable<object[]> Rows() => new[]
    {
        new object[] { "GroundSlash1" }, new object[] { "GroundSlash2" }, new object[] { "GroundSlash3" },
        new object[] { "CrouchSlash" }, new object[] { "AirSlash1" }, new object[] { "AirSlash2" },
        new object[] { "AirTurnSlash" }, new object[] { "DownAirSlash" }, new object[] { "DashSlash" },
        new object[] { "GuardRetaliateAction" }, new object[] { "GrabbedSlash" },
        new object[] { "StabAction" }, new object[] { "StabAction.sticky" }, new object[] { "StabAction.charged" },
        new object[] { "AirWhipKick" }, new object[] { "AirWhipKick.sweet" }, new object[] { "AirHammerAction" },
        new object[] { "PulseAction" }, new object[] { "BurstAction" }, new object[] { "BurstAction.charged" },
        new object[] { "GrabAction.whiff" }, new object[] { "GrabAction.hold" },
        new object[] { "TntSummonAction.tap" }, new object[] { "TntSummonAction.full" },
    };

    // What each row checks: action class, FrameData class, and which fields.
    internal sealed class Row
    {
        public string Action, Fd;
        public SweepScenario S;
        public int Occurrence;
        public bool Startup = true, Active = true, Total = true, EndLag = true, Sweet;
        public Func<List<Rec>, Measured, string> Extra;   // bespoke measurement -> failure text or null
        public Action Setup, Teardown;
    }

    internal static Row Build(string row)
    {
        var s = new SweepScenario { BX = 300f, Frames = 140, B = Idle(new Vector2(0f, Y)) };
        var r = new Row { S = s, Action = row.Split('.')[0], Fd = row.Split('.')[0] };
        switch (row)
        {
            case "GroundSlash1": s.A = Clicks(Right, 5); break;
            case "GroundSlash2": s.A = Clicks(Right, 5, 14); break;
            case "GroundSlash3": s.A = Clicks(Right, 5, 14, 24); break;
            case "CrouchSlash":
                s.A = f => new PlayerInput { Down = f >= 2 && f < 12, LeftClick = f == 10, MouseWorldPosition = Right }; break;
            case "AirSlash1":
                s.A = f => new PlayerInput { Space = f >= 2 && f < 6, LeftClick = f == 10, MouseWorldPosition = Right + new Vector2(0, -30f) }; break;
            case "AirSlash2":
                s.A = f => new PlayerInput { Space = f >= 2 && f < 6, LeftClick = f == 10 || f == 19, MouseWorldPosition = Right + new Vector2(0, -30f) }; break;
            case "AirTurnSlash":
                // Jump, then click behind (to the left) while airborne.
                s.A = f => new PlayerInput { Space = f >= 2 && f < 8, LeftClick = f == 10, MouseWorldPosition = new Vector2(-90f, Y - 40f) }; break;
            case "DownAirSlash":
                // Full jump, click straight down near the apex.
                s.A = f => new PlayerInput { Space = f >= 2 && f < 14, LeftClick = f == 14, MouseWorldPosition = new Vector2(-15f, Y + 200f) }; break;
            case "DashSlash":
                s.A = f => new PlayerInput { Space = f == 5, Shift = f == 5, LeftClick = f == 8, MouseWorldPosition = Right }; break;
            case "GuardRetaliateAction":
                // B (close) swings S1; A raises guard just before it lands (perfect parry,
                // arms the counter), then clicks.
                s.BX = 30f;
                s.B = Clicks(new Vector2(-60f, Y), 5);
                s.A = f => new PlayerInput { Shift = f >= 7 && f < 30, LeftClick = f == 24, MouseWorldPosition = new Vector2(60f, Y) };
                break;
            case "GrabbedSlash":
                // B grabs A and holds; A clicks once (the struggle slash). Startup/Active
                // are not declared for GrabbedSlash (legacy 20%..70% window).
                s.BX = 25f;
                s.B = f => new PlayerInput { Shift = f >= 4 && f < 100, LeftClick = f >= 5 && f < 100, MouseWorldPosition = new Vector2(-15f, Y) };
                s.A = Clicks(new Vector2(60f, Y), 24);
                r.Startup = r.Active = false;
                break;
            case "StabAction":
                s.A = Stab(new Vector2(-10f, Y), new Vector2(50f, Y), 5); break;
            case "StabAction.sticky":
                s.A = Stab(new Vector2(-10f, Y), new Vector2(50f, Y), 5);
                bool was = false;
                r.Setup = () => { was = MovementConfig.Current.StabSticky; MovementConfig.Current.StabSticky = true; };
                r.Teardown = () => MovementConfig.Current.StabSticky = was;
                break;
            case "StabAction.charged":
                // Hold LMB still for 40 frames (the RecoveryAction wind-up charges), then swipe.
                s.A = f => f < 5 ? new PlayerInput { MouseWorldPosition = new Vector2(-10f, Y) }
                         : f < 45 ? new PlayerInput { LeftClick = true, MouseWorldPosition = new Vector2(-10f, Y) }
                         : f < 60 ? new PlayerInput { LeftClick = true, MouseWorldPosition = new Vector2(50f, Y) }
                         : new PlayerInput { MouseWorldPosition = new Vector2(50f, Y) };
                break;
            case "AirWhipKick": s.A = AirSwipe(new Vector2(-60f, 0f)); break;
            case "AirWhipKick.sweet": s.A = AirSwipe(new Vector2(-60f, 0f)); r.Sweet = true; break;
            case "AirHammerAction": s.A = AirSwipe(new Vector2(0f, 60f)); break;
            case "PulseAction": s.A = Circle(new Vector2(-15f, Y), 5); break;
            case "BurstAction":
                // LMB held (wind-up), RMB press edge a few frames later.
                s.A = f => new PlayerInput { LeftClick = f >= 5 && f < 60, RightClick = f >= 9 && f < 60, MouseWorldPosition = Right }; break;
            case "BurstAction.charged":
                s.A = f => new PlayerInput { LeftClick = f >= 5 && f < 120, RightClick = f >= 70 && f < 120, MouseWorldPosition = Right }; break;
            case "GrabAction.whiff":
                // Shift+LMB press at open air, held. Total = Startup + LatchWindow on a whiff.
                s.A = f => new PlayerInput { Shift = f >= 4 && f < 60, LeftClick = f >= 5 && f < 60, MouseWorldPosition = Right };
                r.Startup = r.Active = false;
                r.Extra = (recs, m) =>
                {
                    int want = Fr("GrabAction", "Startup").Value + Fr("GrabAction", "LatchWindow").Value;
                    return m.Total == want ? null : $"whiffed grab lasted {m.Total} frames, FrameData Startup+LatchWindow = {want}";
                };
                r.Total = false;
                break;
            case "GrabAction.hold":
                // Victim 25 px ahead; LMB held for good. The hold auto-throws Active frames after startup.
                s.BX = 25f;
                s.A = f => new PlayerInput { Shift = f >= 4 && f < 300, LeftClick = f >= 5 && f < 300, MouseWorldPosition = new Vector2(15f, Y) };
                s.Frames = 220;
                r.Startup = r.Active = r.Total = false;
                r.Extra = (recs, m) =>
                {
                    int latch = -1, clock = 0;
                    for (int i = m.Entry; i < m.Exit; i++) { clock++; if (recs[i].Latched) { latch = clock; break; } }
                    if (latch < 0) return "never latched the victim";
                    int startup = Fr("GrabAction", "Startup").Value, active = Fr("GrabAction", "Active").Value;
                    int hold = m.Total.Value - startup;
                    return hold == active ? null
                        : $"latched on action-frame {latch}; action lasted {m.Total} frames => hold after startup {hold}, FrameData Active {active}";
                };
                break;
            case "TntSummonAction.tap":
                // RMB held from f3, LMB press edge at f6 released at f7: shortest summon.
                s.A = f => new PlayerInput { RightClick = f >= 3 && f < 100, LeftClick = f == 6, MouseWorldPosition = new Vector2(40f, Y - 60f) };
                r.Startup = r.Active = r.Total = false;
                r.Extra = TntCheck(full: false);
                break;
            case "TntSummonAction.full":
                s.A = f => new PlayerInput { RightClick = f >= 3 && f < 200, LeftClick = f >= 6 && f < 200, MouseWorldPosition = new Vector2(40f, Y - 60f) };
                r.Startup = r.Active = r.Total = false;
                r.Extra = TntCheck(full: true);
                break;
            default: throw new ArgumentException(row);
        }
        return r;
    }

    // TNT: release begins at Startup (tap) or Active (held); the release phase lasts
    // Release frames; the explosive spawns on release-frame ReleaseSpawn.
    private static Func<List<Rec>, Measured, string> TntCheck(bool full)
        => (recs, m) =>
        {
            int clock = 0, releaseAt = -1, spawnAt = -1, releaseLen = 0;
            int ent0 = recs[m.Entry].Entities;
            for (int i = m.Entry; i < m.Exit; i++)
            {
                clock++;
                if (recs[i].TntReleased) { if (releaseAt < 0) releaseAt = clock; releaseLen++; }
                if (spawnAt < 0 && recs[i].Entities > ent0) spawnAt = releaseLen;
            }
            int wantRelease = full ? Fr("TntSummonAction", "Active").Value : Fr("TntSummonAction", "Startup").Value;
            int wantLen = Fr("TntSummonAction", "Release").Value, wantSpawn = Fr("TntSummonAction", "ReleaseSpawn").Value;
            var errs = new List<string>();
            // The flag flips inside the Update of the LAST charge frame (recorded that same
            // frame), so the charge phase is releaseAt frames long and the release phase
            // (TntReleaseTime advancing) is every flagged frame after that one.
            if (releaseAt != wantRelease) errs.Add($"charge phase {releaseAt}f vs FrameData {(full ? "Active" : "Startup")} {wantRelease}");
            if (releaseLen - 1 != wantLen) errs.Add($"release phase {releaseLen - 1}f vs Release {wantLen}");
            if (spawnAt - 1 != wantSpawn) errs.Add($"TNT spawned on release-frame {spawnAt - 1} vs ReleaseSpawn {wantSpawn}");
            return errs.Count == 0 ? null : string.Join("; ", errs);
        };

    internal static (Measured m, string fail, string line) Evaluate(string rowName)
    {
        var row = Build(rowName);
        row.Setup?.Invoke();
        List<Rec> recs;
        try { recs = RunA(row.S); }
        finally { row.Teardown?.Invoke(); }
        var m = Measure(recs, row.Action, row.Occurrence);
        var errs = new List<string>();
        if (m.Entry < 0) return (m, $"{rowName}: action {row.Action} never entered", $"| {rowName} | never entered |");

        string fd = row.Fd;
        int? eS = Fr(fd, "Startup"), eA = Fr(fd, "Active"), eT = Fr(fd, "Total"), eE = Fr(fd, "EndLag");
        bool last = m.RanToEnd && m.Next is "NullAction" or "RecoveryAction";
        if (row.Startup && eS != null && m.Startup != eS) errs.Add($"startup {m.Startup?.ToString() ?? "-"} vs {eS}");
        if (row.Active && eA != null && m.Active != eA) errs.Add($"active {m.Active?.ToString() ?? "-"} vs {eA}");
        if (row.Sweet && eA != null && m.SweetActive != eA) errs.Add($"sweet-spot box active {m.SweetActive} vs {eA}");
        if (row.Total && eT != null && last && m.Total != eT) errs.Add($"total {m.Total} vs {eT}");
        if (row.Total && eT != null && !last) errs.Add($"did not run to its natural end (next {m.Next} after {m.Total}f) - total unmeasured");
        if (row.EndLag && eE != null && m.EndLag != eE) errs.Add($"endlag {m.EndLag?.ToString() ?? "-"} vs {eE}");
        var extra = row.Extra?.Invoke(recs, m);
        if (extra != null) errs.Add(extra);
        string line = $"| {rowName} | {eS?.ToString() ?? "-"} / {(row.Startup ? m.Startup?.ToString() ?? "-" : "n/a")} " +
                      $"| {eA?.ToString() ?? "-"} / {(row.Active ? m.Active?.ToString() ?? "-" : "n/a")}{(row.Sweet ? $" (sweet {m.SweetActive})" : "")} " +
                      $"| {eT?.ToString() ?? "-"} / {m.Total} | {eE?.ToString() ?? "-"} / {m.EndLag?.ToString() ?? "-"} " +
                      $"| {(errs.Count == 0 ? "ok" : string.Join("; ", errs))} | `{m.Detail}` -> {m.Next} |";
        return (m, errs.Count == 0 ? null : $"{rowName}: {string.Join("; ", errs)}", line);
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void EveryAttack_HitboxWindowAndLengths_MatchFrameData(string row)
    {
        var (m, fail, line) = Evaluate(row);
        output.WriteLine("| row | startup fd/measured | active fd/measured | total fd/measured | endlag fd/measured | verdict | timeline (X box, . frame, z frozen) |");
        output.WriteLine(line);
        Assert.True(fail == null, fail);
    }

    // The grab's latch window, frame by frame: a victim teleported into the latch box on
    // action-frame k is caught iff k is a latch frame. FrameData: latch frames are
    // Startup .. Startup + LatchWindow - 1.
    [Fact]
    public void GrabLatchWindow_IsLatchWindowFramesLong()
    {
        int startup = Fr("GrabAction", "Startup").Value, window = Fr("GrabAction", "LatchWindow").Value;
        var caught = new List<int>();
        var sb = new StringBuilder();
        SweepScenario Scn() => new SweepScenario
        {
            BX = 300f, Frames = 40, B = Idle(new Vector2(0f, Y)),
            A = f => new PlayerInput { Shift = f >= 4 && f < 39, LeftClick = f >= 5 && f < 39, MouseWorldPosition = new Vector2(60f, Y) },
        };
        int entryF = Measure(RunA(Scn()), nameof(GrabAction)).Entry;
        Assert.True(entryF >= 0, "grab never entered");
        for (int k = 1; k <= startup + window + 3; k++)
        {
            int kk = k;
            var s = Scn();
            int entry = entryF;
            bool latched = false;
            var r = new SweepRun(s);
            for (int f = 0; f < s.Frames; f++)
            {
                // B sits in the latch box ONLY while A's action-frame kk runs; far away otherwise.
                int next = f - entry + 1;
                if (next == kk)
                {
                    var box = GrabAction.LatchRegion(r.PA.Body.Position, new Vector2(60f, Y), r.PA.Facing);
                    r.PB.Body.Position = new Vector2(box.CenterX, r.PB.Body.Position.Y);
                }
                else r.PB.Body.Position = new Vector2(300f, r.PB.Body.Position.Y);
                r.PB.Body.Velocity = Vector2.Zero;
                r.StepOne(null);
                if (f >= entry && !r.PA.CurrentActionVars.GrabVictim.IsNone) { latched = true; break; }
                if (f >= entry && r.PA.CurrentActionName != nameof(GrabAction)) break;
            }
            sb.Append(latched ? 'L' : '.');
            if (latched) caught.Add(k);
        }
        output.WriteLine($"latch per teleport-frame k=1..: {sb}   FrameData startup {startup}, latch window {window}");
        var want = Enumerable.Range(startup, window).ToList();
        Assert.True(caught.SequenceEqual(want),
            $"latch frames [{string.Join(",", caught)}], FrameData says [{string.Join(",", want)}]");
    }


    // ---- Ported from the pilot's SweepCombatSpecFrameDataTests (R11 / R12) ----------------
    internal record Activation(string Action, int Entry, int Exit);
    internal static List<Activation> Activations(List<RoleFrame> list)
    {
        var res = new List<Activation>();
        for (int f = 0; f < list.Count; f++)
        {
            if (f > 0 && list[f].Action == list[f - 1].Action) continue;
            int x = f;
            while (x < list.Count && list[x].Action == list[f].Action) x++;
            res.Add(new Activation(list[f].Action, f, x));
        }
        return res;
    }

    // R11: after S1's natural end, no opener (a stab) enters before S1's EndLag runs out.
    [Fact]
    public void EndLag_BlocksOpenerUntilItRunsOut()
    {
        int endLag = Fr("GroundSlash1", "EndLag").Value;
        var s = new SweepScenario { BX = 300f, Frames = 90, B = Idle(new Vector2(0f, Y)) };
        var stab = Stab(new Vector2(-10f, Y), new Vector2(50f, Y), 8);
        s.A = f => f == 5 ? new PlayerInput { LeftClick = true, MouseWorldPosition = Right } : stab(f);
        var t = SweepRun.Run(s);
        var acts = Activations(t.A);
        foreach (var a in acts) output.WriteLine($"{a.Action} {a.Entry}..{a.Exit}");
        var s1 = acts.First(a => a.Action == "GroundSlash1");
        var st = acts.FirstOrDefault(a => a.Action == "StabAction");
        Assert.NotNull(st);
        Assert.True(st.Entry >= s1.Exit + endLag, $"stab entered at {st.Entry}, S1 ended at {s1.Exit}, EndLag {endLag}");
    }

    // R12: end-lag never slows movement (FrameData header).
    [Fact]
    public void EndLag_DoesNotSlowWalking()
    {
        var walkOnly = new SweepScenario { BX = 300f, Frames = 60, A = f => new PlayerInput { Right = f >= 20, MouseWorldPosition = Right } };
        var walkAfterSlash = new SweepScenario
        {
            BX = 300f, Frames = 60,
            A = f => new PlayerInput { Right = f >= 20, LeftClick = f == 5, MouseWorldPosition = Right },
        };
        var a = SweepRun.Run(walkOnly);
        var b = SweepRun.Run(walkAfterSlash);
        var recov = Activations(b.A).FirstOrDefault(x => x.Action == "RecoveryAction" && x.Entry < 40);
        Assert.NotNull(recov);
        for (int f = Math.Max(20, recov.Entry); f < recov.Exit; f++)
            Assert.True(b.A[f].VX >= a.A[f].VX - 0.5f, $"frame {f}: speed during recovery {b.A[f].VX:F2} < plain walk {a.A[f].VX:F2}");
    }

    // The whole table in one go, for the findings doc (passes; the theory carries the reds).
    [Fact]
    public void PrintTable()
    {
        output.WriteLine("| row | startup fd/measured | active fd/measured | total fd/measured | endlag fd/measured | verdict | timeline (X box, . frame, z frozen) |");
        output.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var r in Rows())
            output.WriteLine(Evaluate((string)r[0]).line);
    }
}
