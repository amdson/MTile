using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using MTile;
using MTile.Tests.Sim;

namespace MTile.Bench;

// Animator Stress-Test & Causal Continuity Rubric Suite (--anim-stress).
//
//   dotnet MTile.Bench/bin/Release/net8.0/MTile.Bench.dll --anim-stress
//     [--rig <name|both>] [--filter <substring>] [--save <path>] [--compare <path>]
//
// Drives each scenario through the live CosmeticUpdateSystem pipeline (or direct
// CharacterAnimSample stream for synthetic combat/backpedal scenarios), computes the
// rendered Game1 pose via AttackGlowSystem.RigRoot, partitions measured frames into
// Impulse Window vs Quiet frames, and evaluates causal continuity & terrain rubric gates.
internal static class AnimStressSuite
{
    private const int Reps = 2;
    private const float Dt = Simulation.FixedDt;
    private static float Scale => Game1.SkeletonScale;
    private const int TS = Chunk.TileSize;

    // Rubric target thresholds.
    private const double ThrRootAcc = 2.5;
    private const double ThrFootMax = 9.0;
    private const double ThrFootP99 = 4.5;
    private const double ThrRawRotStep = 0.65;
    private const double ThrStretchStep = 2.0;
    private const double ThrPenTrue = 2.0;
    private const double ThrSlipMean = 0.20;
    private const double ThrStalls = 0.0;
    private const double ThrSw6f = 2.0;
    private const double ThrHitErr = 0.02;

    private sealed record Scenario(
        string Name,
        int Frames,
        int MeasureFrom,
        int MeasureTo = -1,
        Func<ChunkMap> Terrain = null,
        Vector2 Spawn = default,
        Func<int, PlayerCharacter, PlayerInput> Input = null,
        Func<int, CharacterAnimSample> SyntheticSample = null,
        Action Setup = null);

    private static readonly string[] MetricCols =
    {
        "q_root_acc", "q_foot_p99", "q_foot_max", "q_jstep_max", "q_raw_rot_step_max",
        "raw_windup_rad", "q_stretch_step", "pen_true_max", "slip_mean", "slip_max",
        "tgt_err_max", "stalls", "rate_jump_max", "sw_6f_max", "clips_total",
        "hit_err_rad", "upd_p95_us",
    };

    private sealed record RowResult(
        string Rig,
        string Scen,
        Dictionary<string, double> M,
        bool Passed,
        string Notes);

    public static int Run(string[] args)
    {
        string rigArg = ArgValue(args, "--rig") ?? "biped_rabbit";
        string filter = ArgValue(args, "--filter");
        string save = ArgValue(args, "--save");
        string compare = ArgValue(args, "--compare");

        SimTrace.Enabled = false;
        ReloadConfigs();

        string[] rigs = string.Equals(rigArg, "both", StringComparison.OrdinalIgnoreCase)
            ? new[] { "biped_rabbit", "biped" }
            : new[] { rigArg };

        var allScenarios = Scenarios().ToList();
        if (!string.IsNullOrEmpty(filter))
            allScenarios = allScenarios
                .Where(s => s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .ToList();

        var rows = new List<RowResult>();
        string root = Program.RepoRoot();

        foreach (string rigName in rigs)
        {
            string clipDir = Path.Combine(root, "SkeletonStates", rigName);
            var clips = AnimationStore.LoadAll(clipDir);
            var baseSkel = SkeletonExamples.Load(rigName);
            foreach (var sc in allScenarios)
            {
                ReloadConfigs();
                sc.Setup?.Invoke();
                var (m, notes) = Measure(sc, baseSkel, clips);
                bool passed = CheckPass(sc.Name, m);
                rows.Add(new RowResult(rigName, sc.Name, m, passed, notes));
            }
        }

        // Restore clean configs from disk after any scenario mutations.
        ReloadConfigs();

        string report = FormatReport(rigs, rows);
        Console.WriteLine(report);

        if (save != null)
        {
            string dir = Path.GetDirectoryName(save);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(save, report);
            Console.WriteLine($"saved {save}");
        }

        if (compare != null) Compare(compare, rows);
        return 0;
    }

    private static void ReloadConfigs()
    {
        string root = Program.RepoRoot();
        MovementConfig.Load(Path.Combine(root, "configs", "movement_config.json"));
        AnimSolverConfig.Load(Path.Combine(root, "configs", "anim_solver_config.json"));
    }

    // ------------------------------------------------------------------ scenarios

    private static PlayerInput None => default;
    private static PlayerInput HoldR => new() { Right = true };
    private static PlayerInput HoldL => new() { Left = true };
    private static PlayerInput PwmR(int f, int on, int period) => new() { Right = (f % period) < on };

    private static IEnumerable<Scenario> Scenarios()
    {
        var flatSpawn = new Vector2(3.5f * TS, 10 * TS - PlayerCharacter.Radius);
        var stairSpawn = new Vector2(1.5f * TS, 15 * TS - PlayerCharacter.Radius);

        // 1. steady_run
        yield return new("steady_run", 420, 180,
            Terrain: () => Flat(), Spawn: flatSpawn, Input: (f, p) => HoldR);

        // 2. pure_walk_25
        yield return new("pure_walk_25", 360, 90,
            Terrain: () => Flat(), Spawn: flatSpawn, Input: (f, p) => HoldR,
            Setup: () => MovementConfig.Current.MaxWalkSpeed = 25f);

        // 3. pure_walk_36
        yield return new("pure_walk_36", 360, 90,
            Terrain: () => Flat(), Spawn: flatSpawn, Input: (f, p) => HoldR,
            Setup: () => MovementConfig.Current.MaxWalkSpeed = 36f);

        // 4. pwm_tap_2_5
        yield return new("pwm_tap_2_5", 420, 120,
            Terrain: () => Flat(), Spawn: flatSpawn, Input: (f, p) => PwmR(f, 2, 5));

        // 5. pwm_microtap_1_4
        yield return new("pwm_microtap_1_4", 360, 90,
            Terrain: () => Flat(), Spawn: flatSpawn, Input: (f, p) => PwmR(f, 1, 4));

        // 6. accel_and_abrupt_stop (rest 40f -> run 200f -> release across 4 offsets + restart while settling at f=250)
        yield return new("accel_and_abrupt_stop", 550, 40,
            Terrain: () => Flat(), Spawn: flatSpawn,
            Input: (f, p) =>
            {
                if (f < 40) return None;
                if (f < 240) return HoldR;
                if (f < 250) return None;   // settling -> restart at f=250
                if (f < 305) return HoldR;
                if (f < 345) return None;   // abrupt stop offset +5
                if (f < 402) return HoldR;
                if (f < 445) return None;   // abrupt stop offset +7
                if (f < 509) return HoldR;
                return None;                // abrupt stop offset +14
            });

        // 7. reversal_single
        yield return new("reversal_single", 320, 140, MeasureTo: 240,
            Terrain: () => Flat(), Spawn: flatSpawn,
            Input: (f, p) => f < 160 ? HoldR : HoldL);

        // 8. reversal_whiplash
        yield return new("reversal_whiplash", 270, 40, MeasureTo: 265,
            Terrain: () => Flat(), Spawn: flatSpawn,
            Input: (f, p) => (f / 45) % 2 == 0 ? HoldR : HoldL);

        // 9. backpedal_walkback (synthetic sample stream)
        yield return new("backpedal_walkback", 180, 20,
            SyntheticSample: f => new CharacterAnimSample(
                position: new Vector2(20f * TS - 24f * f * Dt, 10f * TS - PlayerCharacter.Radius),
                velocity: new Vector2(-24f, 0f),
                facing: 1,
                grounded: true,
                movementState: "StandingState",
                action: "NullAction",
                dt: Dt));

        // 10. crouch_still_to_walk
        yield return new("crouch_still_to_walk", 315, 30,
            Terrain: () => Flat(), Spawn: flatSpawn,
            Input: (f, p) =>
            {
                if (f < 30) return None;
                if (f < 75) return new PlayerInput { Down = true };
                if (f < 235) return new PlayerInput { Down = true, Right = true };
                return HoldR;
            });

        // 11. stairs_1w_full
        yield return new("stairs_1w_full", 280, 20,
            Terrain: () => Stairs1w(), Spawn: stairSpawn, Input: (f, p) => HoldR);

        // 12. stairs_2w_full
        yield return new("stairs_2w_full", 320, 20,
            Terrain: () => Stairs2w(), Spawn: stairSpawn, Input: (f, p) => HoldR);

        // 13. stairs_pwm_stutter
        yield return new("stairs_pwm_stutter", 380, 30,
            Terrain: () => Stairs1w(), Spawn: stairSpawn, Input: (f, p) => PwmR(f, 2, 4));

        // 14. stairs_mid_turnaround
        yield return new("stairs_mid_turnaround", 245, 60,
            Terrain: () => Stairs1w(), Spawn: stairSpawn,
            Input: (f, p) => f < 105 ? HoldR : HoldL);

        // 15. stairs_descent_1w
        yield return new("stairs_descent_1w", 260, 20,
            Terrain: () => StairsDescent1w(),
            Spawn: new Vector2(3.5f * TS, 5 * TS - PlayerCharacter.Radius),
            Input: (f, p) => HoldR);

        // 16a. stepup_fast
        yield return new("stepup_fast", 360, 30,
            Terrain: () => RepeatingStepUps(),
            Spawn: new Vector2(1.5f * TS, 14 * TS - PlayerCharacter.Radius),
            Input: (f, p) => HoldR);

        // 16b. stepup_mantle_slow
        yield return new("stepup_mantle_slow", 420, 30,
            Terrain: () => RepeatingStepUps(),
            Spawn: new Vector2(1.5f * TS, 14 * TS - PlayerCharacter.Radius),
            Input: (f, p) => HoldR,
            Setup: () => MovementConfig.Current.MaxWalkSpeed = 28f);

        // 17. uneven_pedestals
        yield return new("uneven_pedestals", 360, 40,
            Terrain: () => UnevenPedestals(),
            Spawn: new Vector2(1.5f * TS, 12 * TS - PlayerCharacter.Radius),
            Input: (f, p) => HoldR);

        // 18. low_ceiling_corridor
        yield return new("low_ceiling_corridor", 420, 60,
            Terrain: () => Corridor(),
            Spawn: new Vector2(24f, 14 * TS - PlayerCharacter.Radius),
            Input: (f, p) => HoldR);

        // 18b. low_ceiling_2h (clean 2-tile-high tunnel continuously engaging LowCeiling / LowRun)
        yield return new("low_ceiling_2h", 360, 60,
            Terrain: () => Corridor2h(),
            Spawn: new Vector2(2.5f * TS, 14 * TS - PlayerCharacter.Radius),
            Input: (f, p) => HoldR);

        // 19. jump_arc_fast_land
        yield return new("jump_arc_fast_land", 235, 70,
            Terrain: () => Flat(), Spawn: flatSpawn,
            Input: (f, p) => f >= 90 && f < 115 ? new PlayerInput { Right = true, Space = true } : HoldR);

        // 20. slash_while_running (aim slightly above horizontal so slashes don't dig craters into the flat floor)
        yield return new("slash_while_running", 360, 120,
            Terrain: () => Flat(), Spawn: flatSpawn,
            Input: (f, p) => new PlayerInput
            {
                Right = true,
                LeftClick = f >= 120 && (f - 120) % 45 < 1,
                MouseWorldPosition = p.Body.Position + new Vector2(60f * (p.Facing == 0 ? 1 : p.Facing), -28f),
            });

        // 21. combat_hitstun_cut (synthetic sample stream)
        yield return new("combat_hitstun_cut", 86, 25,
            SyntheticSample: f =>
            {
                // 0..29: Idle | 30..35: hit1 hitstop | 36..49: hit1 thaw | 50..55: hit2 re-hit hitstop | 56..85: Idle recovery
                if (f < 30)
                    return new CharacterAnimSample(
                        Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "NullAction", Dt);
                if (f < 36)
                    return new CharacterAnimSample(
                        Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "NullAction", Dt,
                        knockback: true, hitRecoil: true, lastHitFrame: 30, hitstopFrozen: true);
                if (f < 50)
                    return new CharacterAnimSample(
                        Vector2.Zero, new Vector2(-12f, 0f), 1, true, "StandingState", "NullAction", Dt,
                        knockback: true, hitRecoil: true, lastHitFrame: 30, hitstopFrozen: false);
                if (f < 56)
                    return new CharacterAnimSample(
                        Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "NullAction", Dt,
                        knockback: true, hitRecoil: true, lastHitFrame: 50, hitstopFrozen: true);
                return new CharacterAnimSample(
                    Vector2.Zero, Vector2.Zero, 1, true, "StandingState", "NullAction", Dt,
                    knockback: false, hitRecoil: false, lastHitFrame: 50, hitstopFrozen: false);
            });

        // 22. swim_pool_lap (treads at waterline -> swims right -> swims diagonally right+up)
        yield return new("swim_pool_lap", 280, 25,
            Terrain: () => SwimPool(),
            Spawn: new Vector2(8.5f * TS, 6.55f * TS),
            Input: (f, p) =>
            {
                if (f < 75) return new PlayerInput { Space = true };
                if (f < 175) return HoldR;
                return new PlayerInput { Right = true, Space = true };
            });

        // 23. walk_micro_pivots (slow walk <= 35 px/s reversing left/right to exercise WalkPivot + TurnScale)
        yield return new("walk_micro_pivots", 300, 45,
            Terrain: () => Flat(),
            Spawn: new Vector2(20f * TS, 10 * TS - PlayerCharacter.Radius),
            Input: (f, p) => (f / 60) % 2 == 0 ? HoldR : HoldL,
            Setup: () => MovementConfig.Current.MaxWalkSpeed = 28f);
    }

    // ------------------------------------------------------------------ terrains

    private static ChunkMap Flat(int w = 300) => Build(18, w, (r, c) => r >= 10);

    // 10-step 1-tile-wide 45° staircase: 8-tile flat runway (c=0..7), risers c=8..17, 42-tile plateau.
    private static ChunkMap Stairs1w() => Build(24, 60, (r, c) => r >= 15 - Math.Clamp(c - 7, 0, 10));

    // 8-step 2-tile-tread / 1-tile-riser staircase: 8-tile flat runway (c=0..7), steps c=8..23, 36-tile plateau.
    private static ChunkMap Stairs2w() => Build(24, 60, (r, c) =>
        r >= 15 - Math.Clamp(c < 8 ? 0 : 1 + (c - 8) / 2, 0, 8));

    // Top plateau c=0..11 (top=5), descending 10 steps c=12..21 (top=6..15), bottom runway c=22..59 (top=15).
    private static ChunkMap StairsDescent1w() => Build(24, 60, (r, c) =>
        r >= 5 + Math.Clamp(c - 11, 0, 10));

    // Repeating 1-tile step-ups every 10 tiles (4 steps total).
    private static ChunkMap RepeatingStepUps() => Build(20, 80, (r, c) =>
        r >= 14 - (c < 10 ? 0 : Math.Min(4, 1 + (c - 10) / 10)));

    // Alternating +1/-1 tile bumps (3-tile pedestals) across 80 tiles.
    private static ChunkMap UnevenPedestals() => Build(20, 80, (r, c) =>
    {
        int top = c >= 8 && ((c - 8) % 6) < 3 ? 11 : 12;
        return r >= top;
    });

    // AnimBaseline's thick bumpy low-ceiling corridor.
    private static ChunkMap Corridor() => Build(22, 64, (r, c) =>
    {
        bool tunnel = c >= 16;
        return r >= 14 || (r <= 10 && tunnel) || (r == 11 && tunnel && c % 4 == 3) || (r == 13 && tunnel && c % 4 == 1);
    });

    // Clean 3-tile-high (33 px at TileSize=11, 9 px headroom) flat low-ceiling tunnel after a 10-tile open runway.
    private static ChunkMap Corridor2h() => Build(20, 64, (r, c) =>
        r >= 14 || (c >= 10 && r <= 10));

    // Calm 56-tile-wide, 10-tile-deep water basin bounded by solid walls and bed.
    private static ChunkMap SwimPool()
    {
        var sb = new StringBuilder();
        for (int r = 0; r < 20; r++)
        {
            for (int c = 0; c < 64; c++)
            {
                char ch = r < 6 ? 'O'
                        : (r >= 16 || c < 4 || c >= 60) ? 'X'
                        : '~';
                sb.Append(ch);
            }
            if (r < 19) sb.Append('\n');
        }
        var map = SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
        for (int i = 0; i < 20; i++) map.TickSprouts(Dt);
        return map;
    }

    private static ChunkMap Build(int h, int w, Func<int, int, bool> solid)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < h; r++)
        {
            for (int c = 0; c < w; c++) sb.Append(solid(r, c) ? 'X' : 'O');
            if (r < h - 1) sb.Append('\n');
        }
        return SimTerrain.FromAscii(sb.ToString(), originTileX: 0, originTileY: 0);
    }

    // ------------------------------------------------------------------ measurement

    private struct FrameData
    {
        public double Us;
        public Vector2 BodyPos;
        public Vector2 Velocity;
        public Vector2 RelRoot;   // root - bodyPos
        public bool Grounded;
        public AnimTag Tag;
        public string ActiveAction;
        public int InputDir;
        public int DisplayFacing;
        public bool FreshHit;
        public AnimClip Clip;
        public float Phase;
        public float PhaseStep;
        public bool CadenceMode;
        public bool Reentered;
        public bool LoopedBack;
        public float HitErrRad;
        public float[] LocalRot;
        public Vector2[] LocalTrans;
        public Vector2[] Tips;
        public float PenTrue;
        public string PenPointName;
        public (int Bone, Vector2 Target, float Weight)[] Contacts;
        public int Replans;
    }

    private static (Dictionary<string, double>, string) Measure(
        Scenario sc, Skeleton baseSkel, List<AnimationDocument> clips)
    {
        FrameData[] q = null;
        var us = new double[sc.Frames];
        for (int rep = 0; rep < Reps; rep++)
        {
            var fr = RunOnce(sc, baseSkel, clips);
            if (q == null)
            {
                q = fr;
                for (int i = 0; i < fr.Length; i++) us[i] = fr[i].Us;
            }
            else
            {
                for (int i = 0; i < fr.Length; i++) us[i] = Math.Min(us[i], fr[i].Us);
            }
        }

        int a = sc.MeasureFrom;
        int b = sc.MeasureTo > 0 ? Math.Min(sc.MeasureTo, sc.Frames) : sc.Frames;
        int winLen = Math.Max(1, b - a);
        var m = new Dictionary<string, double>();

        // 1. Partition measured frames into Impulse Window vs Quiet.
        var isEvent = new bool[sc.Frames];
        for (int k = 0; k < sc.Frames; k++)
        {
            ref readonly var cur = ref q[k];
            bool ev = cur.FreshHit;
            if (k > 0)
            {
                ref readonly var prev = ref q[k - 1];
                if (cur.ActiveAction != null && prev.ActiveAction == null) ev = true;
                if (cur.Grounded != prev.Grounded) ev = true;
                if (IsManeuverTag(cur.Tag) != IsManeuverTag(prev.Tag)) ev = true;
                if (cur.DisplayFacing != prev.DisplayFacing) ev = true;
                if (cur.InputDir != 0 && prev.InputDir != 0 && cur.InputDir != prev.InputDir) ev = true;
                // True sim velocity impulses (jumps, dashes, wall kicks, knockback launches),
                // excluding ordinary 1-frame ground friction braking (~37.5 px/s at 60Hz).
                if (MathF.Abs(cur.Velocity.Y - prev.Velocity.Y) > 25f || (cur.Velocity - prev.Velocity).Length() > 45f) ev = true;
            }
            isEvent[k] = ev;
        }

        var isImpulse = new bool[sc.Frames];
        for (int f = 0; f < sc.Frames; f++)
        {
            int lo = Math.Max(0, f - 2), hi = Math.Min(sc.Frames - 1, f + 1);
            for (int k = lo; k <= hi; k++)
            {
                if (isEvent[k]) { isImpulse[f] = true; break; }
            }
        }

        // Compose runtime rig once for bone names, rest rotations, and foot indices.
        var rig = SkeletonComposition.WithClipBones(baseSkel, clips);
        var feet = FootBones(baseSkel, clips);

        // 2. Quiet continuity metrics.
        double qRootAccMax = 0; int qRootF = -1;
        var footAccs = new List<double>();
        double qFootMax = 0; int qFootF = -1; int qFootBone = -1;
        double qJstepMax = 0;
        double qRawRotMax = 0; int qRawRotF = -1; int qRawRotBone = -1;
        double rawWindupMax = 0;
        double qStretchMax = 0;

        for (int f = a; f < b; f++)
        {
            for (int bi = 0; bi < rig.Count; bi++)
                rawWindupMax = Math.Max(rawWindupMax, Math.Abs(q[f].LocalRot[bi] - rig.Bones[bi].Rotation));

            if (isImpulse[f]) continue;

            if (f >= Math.Max(a, 1))
            {
                for (int bi = 0; bi < rig.Count; bi++)
                {
                    double wrapD = Math.Abs(MathHelper.WrapAngle(q[f].LocalRot[bi] - q[f - 1].LocalRot[bi]));
                    if (wrapD > qJstepMax) qJstepMax = wrapD;

                    double rawD = Math.Abs(q[f].LocalRot[bi] - q[f - 1].LocalRot[bi]);
                    if (rawD > qRawRotMax) { qRawRotMax = rawD; qRawRotF = f; qRawRotBone = bi; }

                    double strD = (q[f].LocalTrans[bi] - q[f - 1].LocalTrans[bi]).Length();
                    if (strD > qStretchMax) qStretchMax = strD;
                }
            }

            if (f >= Math.Max(a, 2))
            {
                double racc = (q[f].RelRoot - 2f * q[f - 1].RelRoot + q[f - 2].RelRoot).Length();
                if (racc > qRootAccMax) { qRootAccMax = racc; qRootF = f; }

                foreach (int fb in feet)
                {
                    double facc = (q[f].Tips[fb] - 2f * q[f - 1].Tips[fb] + q[f - 2].Tips[fb]).Length();
                    footAccs.Add(facc);
                    if (facc > qFootMax) { qFootMax = facc; qFootF = f; qFootBone = fb; }
                }
            }
        }

        footAccs.Sort();
        m["q_root_acc"] = qRootAccMax;
        m["q_foot_p99"] = footAccs.Count == 0 ? 0 : Pct(footAccs.ToArray(), 0.99);
        m["q_foot_max"] = qFootMax;
        m["q_jstep_max"] = qJstepMax;
        m["q_raw_rot_step_max"] = qRawRotMax;
        m["raw_windup_rad"] = rawWindupMax;
        m["q_stretch_step"] = qStretchMax;

        // 3. Penetration, slip, target error across measurement window.
        double penMax = 0; int penF = -1; string penPt = null;
        var slips = new List<double>();
        var errs = new List<double>();
        int stalls = 0, replans = 0;
        double hitErrMax = 0;

        for (int f = a; f < b; f++)
        {
            if (q[f].PenTrue > penMax) { penMax = q[f].PenTrue; penF = f; penPt = q[f].PenPointName; }
            replans += q[f].Replans;
            if (q[f].FreshHit && q[f].HitErrRad > hitErrMax) hitErrMax = q[f].HitErrRad;

            foreach (var c in q[f].Contacts)
            {
                if (c.Weight >= 0.5f) errs.Add((q[f].Tips[c.Bone] - c.Target).Length());
                if (f == 0 || c.Weight < 0.5f) continue;
                foreach (var pc in q[f - 1].Contacts)
                {
                    if (pc.Bone == c.Bone && pc.Weight >= 0.5f
                        && (pc.Target - c.Target).LengthSquared() < 1e-4f)
                    {
                        slips.Add((q[f].Tips[c.Bone] - q[f - 1].Tips[c.Bone]).Length());
                    }
                }
            }

            if (q[f].CadenceMode && IsCadenceClip(q[f].Clip)
                && (q[f].Grounded || q[f].Tag is AnimTag.Stairs or AnimTag.StairsDown or AnimTag.StepUp))
            {
                float locoSpeed = q[f].Tag is AnimTag.Stairs or AnimTag.StairsDown
                    ? q[f].Velocity.Length()
                    : MathF.Abs(q[f].Velocity.X);
                if (locoSpeed > 15f && MathF.Abs(q[f].PhaseStep) < 1e-4f)
                    stalls++;
            }
        }

        m["pen_true_max"] = penMax;
        m["slip_mean"] = slips.Count == 0 ? 0 : slips.Average();
        m["slip_max"] = slips.Count == 0 ? 0 : slips.Max();
        m["tgt_err_max"] = errs.Count == 0 ? 0 : errs.Max();
        m["stalls"] = stalls;

        // 4. Phase-rate jump max during continuous same-clip cadence frames.
        double rateJumpMax = 0;
        double? prevRate = null;
        for (int f = Math.Max(a, 1); f < b; f++)
        {
            if (q[f].Reentered || q[f].LoopedBack) { prevRate = null; continue; }
            if (!(q[f].CadenceMode && q[f - 1].CadenceMode && q[f].Clip == q[f - 1].Clip))
            {
                prevRate = null;
                continue;
            }
            double d = q[f].Phase - q[f - 1].Phase;
            if (d < 0) d += 1.0;
            double rate = d / Dt;
            if (prevRate.HasValue)
                rateJumpMax = Math.Max(rateJumpMax, Math.Abs(rate - prevRate.Value) / Dt);
            prevRate = rate;
        }
        m["rate_jump_max"] = rateJumpMax;

        // 5. Base-clip transitions & sliding 6-frame window strobe detector.
        var changed = new bool[sc.Frames];
        int clipsTotal = 0;
        for (int f = Math.Max(a + 1, 1); f < b; f++)
        {
            if (q[f].Clip != q[f - 1].Clip)
            {
                changed[f] = true;
                clipsTotal++;
            }
        }
        int sw6Max = 0;
        for (int start = a; start < b; start++)
        {
            int cnt = 0;
            int end = Math.Min(b, start + 6);
            for (int k = start; k < end; k++)
                if (changed[k]) cnt++;
            if (cnt > sw6Max) sw6Max = cnt;
        }
        m["sw_6f_max"] = sw6Max;
        m["clips_total"] = clipsTotal;
        m["hit_err_rad"] = hitErrMax;

        // 6. Update latency p95.
        var sortedUs = Enumerable.Range(a, winLen).Select(i => us[i]).OrderBy(x => x).ToArray();
        m["upd_p95_us"] = Pct(sortedUs, 0.95);

        // 7. Compact diagnostic notes.
        var winIndices = Enumerable.Range(a, winLen).ToArray();
        var clipMix = winIndices.GroupBy(i => q[i].Clip).OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key}:{100.0 * g.Count() / winLen:0}%");
        var noteParts = new List<string> { "clips=" + string.Join(",", clipMix) };
        if (qRootF >= 0 && qRootAccMax > ThrRootAcc)
            noteParts.Add($"root={qRootAccMax:0.00}@{qRootF}({ClipPair(q, qRootF)})");
        if (qFootF >= 0 && qFootMax > ThrFootMax)
            noteParts.Add($"foot={qFootMax:0.0}({rig.Bones[qFootBone].Name})@{qFootF}({ClipPair(q, qFootF)})");
        if (qRawRotF >= 0 && qRawRotMax > ThrRawRotStep)
            noteParts.Add($"rot={qRawRotMax:0.00}({rig.Bones[qRawRotBone].Name})@{qRawRotF}({ClipPair(q, qRawRotF)})");
        if (penF >= 0 && penMax > ThrPenTrue)
            noteParts.Add($"pen={penMax:0.0}({penPt})@{penF}");
        if (sw6Max >= 3) noteParts.Add($"sw6={sw6Max}");
        if (replans > 0) noteParts.Add($"replans={replans}");
        if (stalls > 0) noteParts.Add($"stalls={stalls}");

        return (m, string.Join(" ", noteParts));
    }

    private static string ClipPair(FrameData[] q, int f)
        => f > 0 ? $"{q[f - 1].Clip}->{q[f].Clip}" : $"{q[f].Clip}";

    private static FrameData[] RunOnce(Scenario sc, Skeleton baseSkel, List<AnimationDocument> clips)
    {
        var anim = new CharacterAnimator(baseSkel, Scale, clips);
        var skel = anim.Skeleton;
        var frames = new FrameData[sc.Frames];

        // Pre-sample authored Hitstun t=0 pose for FreshHit frame-0 cut verification.
        SkeletonPose hitT0Pose = null;
        var hitDoc = clips.Find(d =>
            d.Skeleton == baseSkel.Name &&
            string.Equals(d.Type, nameof(AnimClip.Hitstun), StringComparison.OrdinalIgnoreCase));
        if (hitDoc != null)
        {
            hitT0Pose = skel.CreatePose();
            var kfA = skel.CreatePose();
            var kfB = skel.CreatePose();
            var kfC = skel.CreatePose();
            var kfD = skel.CreatePose();
            AnimationSampler.SampleSmooth(hitDoc, 0f, kfA, kfB, kfC, kfD, hitT0Pose);
        }

        // Track lower-limb bone indices for midpoint penetration probes.
        int[] midProbeBones =
        {
            skel.IndexOf("leg_l_lower"),
            skel.IndexOf("leg_r_lower"),
            skel.IndexOf("arm_l_lower"),
            skel.IndexOf("arm_r_lower"),
        };

        ChunkMap chunks = sc.Terrain?.Invoke();
        Simulation sim = chunks != null ? new Simulation(chunks, sc.Spawn) : null;
        var predictor = new LatticePathSampler();
        var surfaces = new SolverSurface[SolveProblem.MaxSurfaces];

        int loopBacksSeen = 0;
        int lastHitStamp = 0;

        for (int f = 0; f < sc.Frames; f++)
        {
            CharacterAnimSample s;
            Vector2 bodyPos;
            int inputDir = 0;

            if (sim != null)
            {
                var p = sim.Player;
                var inp = sc.Input(f, p);
                inputDir = (inp.Right ? 1 : 0) - (inp.Left ? 1 : 0);
                sim.Step(inp);
                p = sim.Player;
                bodyPos = p.Body.Position;

                int tc = TerrainSurfaces.Extract(
                    sim.Chunks, anim, bodyPos, anim.DisplayFacing, Scale, surfaces, out bool near);
                predictor.Bind(p);
                s = CharacterAnimSample.From(p, Dt, surfaces, tc, near, sim.Chunks, predictor.PredictAt);
            }
            else
            {
                s = sc.SyntheticSample(f);
                bodyPos = s.Position;
            }

            bool freshHit = s.HitRecoil && s.LastHitFrame > 0 && s.LastHitFrame != lastHitStamp;
            if (s.HitRecoil && s.LastHitFrame > 0) lastHitStamp = s.LastHitFrame;

            long t0 = Stopwatch.GetTimestamp();
            anim.Update(s);
            long t1 = Stopwatch.GetTimestamp();

            ref var fr = ref frames[f];
            fr.Us = (t1 - t0) * 1e6 / Stopwatch.Frequency;
            fr.BodyPos = bodyPos;
            fr.Velocity = s.Velocity;
            fr.Grounded = s.Grounded;
            fr.Tag = s.Tag;
            fr.ActiveAction = NormalizeActiveAction(s.Action);
            fr.InputDir = inputDir;
            fr.DisplayFacing = anim.DisplayFacing == 0 ? 1 : anim.DisplayFacing;
            fr.FreshHit = freshHit;
            fr.Clip = anim.State.Clip;
            fr.Phase = anim.State.Phase;
            fr.PhaseStep = anim.PhaseStep;
            fr.CadenceMode = anim.BaselineCadenceMode;
            fr.Reentered = anim.LastTiming.Reentered;
            fr.LoopedBack = anim.LoopBackJumps != loopBacksSeen;
            loopBacksSeen = anim.LoopBackJumps;

            // Rendered pose placed identically to Game1.
            int dir = fr.DisplayFacing;
            var root = AttackGlowSystem.RigRoot(bodyPos, dir, anim, Scale);
            fr.RelRoot = root - bodyPos;
            var world = anim.Pose.ComputeWorld(Affine2.FromTRS(root, 0f, new Vector2(dir * Scale, Scale)));

            fr.LocalRot = new float[skel.Count];
            fr.LocalTrans = new Vector2[skel.Count];
            fr.Tips = new Vector2[skel.Count];

            float pen = 0f;
            string penName = null;
            for (int i = 0; i < skel.Count; i++)
            {
                fr.LocalRot[i] = anim.Pose.Local[i].Rotation;
                fr.LocalTrans[i] = anim.Pose.Local[i].Translation;
                fr.Tips[i] = world[i].Translation;
                if (chunks != null)
                {
                    float d = TrueExitDepth4Way(chunks, fr.Tips[i]);
                    if (d > pen) { pen = d; penName = skel.Bones[i].Name; }
                }
            }
            if (chunks != null)
            {
                foreach (int b in midProbeBones)
                {
                    if (b < 0) continue;
                    int par = skel.Bones[b].Parent;
                    if (par < 0) continue;
                    Vector2 mid = 0.5f * (world[par].Translation + world[b].Translation);
                    float d = TrueExitDepth4Way(chunks, mid);
                    if (d > pen) { pen = d; penName = skel.Bones[b].Name + "_mid"; }
                }
            }
            fr.PenTrue = pen;
            fr.PenPointName = penName;

            if (freshHit && hitT0Pose != null)
            {
                float err = 0f;
                for (int i = 0; i < skel.Count; i++)
                    err = MathF.Max(err, MathF.Abs(MathHelper.WrapAngle(fr.LocalRot[i] - hitT0Pose.Local[i].Rotation)));
                fr.HitErrRad = err;
            }

            fr.Contacts = new (int, Vector2, float)[anim.BaselineContactCount];
            for (int i = 0; i < fr.Contacts.Length; i++)
                fr.Contacts[i] = anim.BaselineContact(i);

            int repCount = 0;
            for (int i = 0; i < anim.Planner.FeetCount; i++)
            {
                ref readonly var pl = ref anim.Planner.Plans[i];
                if (pl.SwingU > 0f && pl.State != FootPlanState.Stance && pl.Replan != StepReplan.None)
                    repCount++;
            }
            fr.Replans = repCount;
        }
        return frames;
    }

    // True 2D Euclidean minimum exit depth (px) out of solid terrain to the nearest non-solid cell
    // (including diagonal open cells at concave step/bump corners, searching up to 4 tiles around pt).
    private static float TrueExitDepth4Way(ChunkMap chunks, Vector2 pt)
    {
        int gx = (int)MathF.Floor(pt.X / TS);
        int gy = (int)MathF.Floor(pt.Y / TS);
        if (chunks.GetCellState(gx, gy) != TileState.Solid) return 0f;

        float bestSq = float.MaxValue;
        for (int dy = -4; dy <= 4; dy++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int nx = gx + dx, ny = gy + dy;
                if (chunks.GetCellState(nx, ny) == TileState.Solid) continue;
                float cx = Math.Clamp(pt.X, nx * TS, (nx + 1) * TS);
                float cy = Math.Clamp(pt.Y, ny * TS, (ny + 1) * TS);
                float d2 = (pt.X - cx) * (pt.X - cx) + (pt.Y - cy) * (pt.Y - cy);
                if (d2 < bestSq) bestSq = d2;
            }
        }
        return bestSq < float.MaxValue ? MathF.Sqrt(bestSq) : 4f * TS;
    }

    private static bool IsCadenceClip(AnimClip c)
        => c is AnimClip.Walk or AnimClip.WalkBack or AnimClip.Run or AnimClip.CrouchWalk or AnimClip.StepUp or AnimClip.Stairs or AnimClip.StairsDown;

    private static bool IsManeuverTag(AnimTag t)
        => t is AnimTag.LedgeGrab or AnimTag.Mantle or AnimTag.WallSlide or AnimTag.Parkour or AnimTag.Swimming or AnimTag.TerrainSurf;

    private static string NormalizeActiveAction(string action)
        => !string.IsNullOrEmpty(action)
           && action != "None" && action != "NullAction"
           && action != "ReadyAction" && action != "RecoveryAction"
            ? action
            : null;

    private static int[] FootBones(Skeleton skel, List<AnimationDocument> clips)
    {
        var rig = SkeletonComposition.WithClipBones(skel, clips);
        var set = new SortedSet<int>();
        foreach (var d in clips)
        {
            if (d.Skeleton != rig.Name || d.Contacts == null) continue;
            foreach (var c in d.Contacts) set.Add(EndpointResolver.BoneOf(rig, d, c.Point));
        }
        foreach (var sp in EndpointResolver.WithRole(rig, "support"))
        {
            int idx = rig.IndexOf(sp.Bone);
            if (idx >= 0) set.Add(idx);
        }
        return set.ToArray();
    }

    private static double Pct(double[] sorted, double p)
        => sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)Math.Floor(p * (sorted.Length - 1) + 0.5))];

    // ------------------------------------------------------------------ rubric & formatting

    private static bool CheckPass(string scenName, Dictionary<string, double> m)
    {
        bool ok = m["q_root_acc"] <= ThrRootAcc
               && m["q_foot_max"] <= ThrFootMax
               && m["q_foot_p99"] <= ThrFootP99
               && m["q_raw_rot_step_max"] <= ThrRawRotStep
               && m["q_stretch_step"] <= ThrStretchStep
               && m["pen_true_max"] <= ThrPenTrue
               && m["slip_mean"] <= ThrSlipMean
               && m["stalls"] <= ThrStalls
               && m["sw_6f_max"] <= ThrSw6f;
        if (scenName == "combat_hitstun_cut")
            ok &= m["hit_err_rad"] <= ThrHitErr;
        return ok;
    }

    private static string FormatReport(string[] rigs, List<RowResult> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# MTile anim stress suite  date={DateTime.UtcNow:yyyy-MM-dd HH:mm}Z  rigs={string.Join(",", rigs)}  reps={Reps}  scale={Scale}  dt={Dt:0.#####}");
        sb.AppendLine($"# movement_config: MaxWalkSpeed={MovementConfig.Current.MaxWalkSpeed} CrouchMaxWalkSpeed={MovementConfig.Current.CrouchMaxWalkSpeed} StairClimbEnabled={MovementConfig.Current.StairClimbEnabled}");
        sb.AppendLine($"# anim_solver_config: TierContact={AnimSolverConfig.Current.TierContact} TierNoPen={AnimSolverConfig.Current.TierNoPen} ComWeightY={AnimSolverConfig.Current.ComWeightY} ComWeightX={AnimSolverConfig.Current.ComWeightX} PhaseRateSlew={AnimSolverConfig.Current.PhaseRateSlew} StairsPhaseRateSlew={AnimSolverConfig.Current.StairsPhaseRateSlew}");

        var cols = new (string Header, string Key, int Width, string Format)[]
        {
            ("q_root",  "q_root_acc",         7, "0.000"),
            ("q_fp99",  "q_foot_p99",         7, "0.000"),
            ("q_fmax",  "q_foot_max",         7, "0.000"),
            ("q_jstep", "q_jstep_max",        7, "0.000"),
            ("q_rrot",  "q_raw_rot_step_max", 7, "0.000"),
            ("windup",  "raw_windup_rad",     7, "0.000"),
            ("q_str",   "q_stretch_step",     6, "0.000"),
            ("pen",     "pen_true_max",       6, "0.000"),
            ("slip_m",  "slip_mean",          6, "0.000"),
            ("slip_x",  "slip_max",           6, "0.000"),
            ("tgt_err", "tgt_err_max",        7, "0.000"),
            ("stalls",  "stalls",             6, "0"),
            ("rate_j",  "rate_jump_max",      7, "0.0"),
            ("sw6",     "sw_6f_max",          4, "0"),
            ("clips",   "clips_total",        5, "0"),
            ("hit_err", "hit_err_rad",        7, "0.000"),
            ("p95_us",  "upd_p95_us",         7, "0.0"),
        };

        int rigW = Math.Max(4, rows.Count == 0 ? 12 : rows.Max(r => r.Rig.Length));
        int scenW = Math.Max(8, rows.Count == 0 ? 22 : rows.Max(r => r.Scen.Length));

        var hdr = new StringBuilder();
        hdr.Append($"{"rig".PadRight(rigW)}  {"scenario".PadRight(scenW)}");
        foreach (var c in cols) hdr.Append($"  {c.Header.PadLeft(c.Width)}");
        hdr.Append("  gate  notes");
        string headerLine = hdr.ToString();
        sb.AppendLine(headerLine);
        sb.AppendLine(new string('-', Math.Min(160, headerLine.Length + 12)));

        foreach (var r in rows)
        {
            var line = new StringBuilder();
            line.Append($"{r.Rig.PadRight(rigW)}  {r.Scen.PadRight(scenW)}");
            foreach (var c in cols)
            {
                string val = r.M[c.Key].ToString(c.Format, CultureInfo.InvariantCulture);
                line.Append($"  {val.PadLeft(c.Width)}");
            }
            line.Append($"  {(r.Passed ? "PASS" : "FAIL")}  {r.Notes}");
            sb.AppendLine(line.ToString());
        }

        sb.AppendLine();
        sb.AppendLine("=== Rubric Summary Scorecard ===");
        int total = rows.Count;
        int passedRows = rows.Count(r => r.Passed);

        AppendGate(sb, rows, "Quiet q_root_acc <= 2.5 px/f^2", r => r.M["q_root_acc"] <= ThrRootAcc, r => $"{r.M["q_root_acc"]:0.00}");
        AppendGate(sb, rows, "Quiet q_foot_max <= 9.0 px/f^2", r => r.M["q_foot_max"] <= ThrFootMax, r => $"{r.M["q_foot_max"]:0.00}");
        AppendGate(sb, rows, "Quiet q_foot_p99 <= 4.5 px/f^2", r => r.M["q_foot_p99"] <= ThrFootP99, r => $"{r.M["q_foot_p99"]:0.00}");
        AppendGate(sb, rows, "Quiet q_raw_rot_step_max <= 0.65 rad", r => r.M["q_raw_rot_step_max"] <= ThrRawRotStep, r => $"{r.M["q_raw_rot_step_max"]:0.00}");
        AppendGate(sb, rows, "Quiet q_stretch_step <= 2.0 rig", r => r.M["q_stretch_step"] <= ThrStretchStep, r => $"{r.M["q_stretch_step"]:0.00}");
        AppendGate(sb, rows, "pen_true_max <= 2.0 px", r => r.M["pen_true_max"] <= ThrPenTrue, r => $"{r.M["pen_true_max"]:0.00}");
        AppendGate(sb, rows, "slip_mean <= 0.20 px/f", r => r.M["slip_mean"] <= ThrSlipMean, r => $"{r.M["slip_mean"]:0.000}");
        AppendGate(sb, rows, "stalls == 0", r => r.M["stalls"] <= ThrStalls, r => $"{r.M["stalls"]:0}");
        AppendGate(sb, rows, "sw_6f_max <= 2", r => r.M["sw_6f_max"] <= ThrSw6f, r => $"{r.M["sw_6f_max"]:0}");

        var hitRows = rows.Where(r => r.Scen == "combat_hitstun_cut").ToList();
        if (hitRows.Count > 0)
            AppendGate(sb, hitRows, "hit_err_rad <= 0.02 rad (combat_hitstun_cut)", r => r.M["hit_err_rad"] <= ThrHitErr, r => $"{r.M["hit_err_rad"]:0.000}");

        sb.AppendLine($"TOTAL: {passedRows}/{total} scenario-rig runs passed all rubric gates.");
        return sb.ToString();
    }

    private static void AppendGate(
        StringBuilder sb, List<RowResult> rows, string label,
        Func<RowResult, bool> pred, Func<RowResult, string> valFmt)
    {
        var fails = rows.Where(r => !pred(r)).ToList();
        int pass = rows.Count - fails.Count;
        string failList = fails.Count == 0
            ? "none"
            : string.Join(", ", fails.Select(r => $"{r.Rig}/{r.Scen}={valFmt(r)}"));
        sb.AppendLine($"  {label,-42} {pass,2}/{rows.Count,-2} pass  (fails: {failList})");
    }

    private static void Compare(string path, List<RowResult> cur)
    {
        if (!File.Exists(path)) { Console.WriteLine($"compare: {path} not found"); return; }

        var baseRows = new Dictionary<(string, string), Dictionary<string, double>>();
        string[] colNames =
        {
            "q_root_acc", "q_foot_p99", "q_foot_max", "q_jstep_max", "q_raw_rot_step_max",
            "raw_windup_rad", "q_stretch_step", "pen_true_max", "slip_mean", "slip_max",
            "tgt_err_max", "stalls", "rate_jump_max", "sw_6f_max", "clips_total",
            "hit_err_rad", "upd_p95_us",
        };

        foreach (string rawLine in File.ReadAllLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('-') || line.StartsWith("rig ")
                || line.StartsWith("===") || line.StartsWith("TOTAL:") || line.StartsWith("Quiet ")
                || line.StartsWith("pen_true_max") || line.StartsWith("slip_mean")
                || line.StartsWith("stalls") || line.StartsWith("sw_6f_max") || line.StartsWith("hit_err_rad"))
                continue;

            var parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 + colNames.Length) continue;
            var d = new Dictionary<string, double>();
            for (int i = 0; i < colNames.Length; i++)
            {
                if (double.TryParse(parts[2 + i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    d[colNames[i]] = v;
            }
            baseRows[(parts[0], parts[1])] = d;
        }

        Console.WriteLine($"\n=== compare vs {path} (base -> current, delta) ===");
        foreach (var r in cur)
        {
            if (!baseRows.TryGetValue((r.Rig, r.Scen), out var bm))
            {
                Console.WriteLine($"{r.Rig}/{r.Scen}: (new)");
                continue;
            }
            Console.WriteLine($"{r.Rig} / {r.Scen}");
            foreach (string c in MetricCols)
            {
                if (!bm.TryGetValue(c, out double bv)) continue;
                double cv = r.M[c], delta = cv - bv;
                if (Math.Abs(bv) < 1e-6 && Math.Abs(delta) < 1e-6) continue;
                Console.WriteLine($"  {c,-18} {bv,8:0.000} -> {cv,8:0.000}  ({(delta >= 0 ? "+" : "")}{delta:0.000})");
            }
        }
    }

    private static string ArgValue(string[] args, string flag)
    {
        int i = Array.IndexOf(args, flag);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
