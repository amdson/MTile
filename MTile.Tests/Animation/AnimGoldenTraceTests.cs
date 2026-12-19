using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;

namespace MTile.Tests;

// GOLDEN TRACES for the render-only CharacterAnimator — a regression fixture for the procedural
// clip refactor (Plans/ANIMATION_CLIP_HANDOFF.md). Each scenario drives ONE production animator,
// host-style (TerrainSurfaces.Extract before every Update, exactly like CosmeticUpdateSystem),
// with scripted synthetic samples, and records per 60 Hz tick everything the host can see:
// clip, clip time, phase, action weight, displayed facing, turn scale, the emitted root offsets
// (HorizontalOffset / VerticalOffset), every bone's emitted local transform (rotation, length =
// Translation.X = the stretch, Translation.Y, Scale) and the accepted point observations (role,
// bone, requested, realized). Floats are written in .NET's shortest round-trip form ("R"), so the
// text is lossless.
//
// Compare (default):   dotnet test MTile.Tests/MTile.Tests.csproj -c Release --filter 'FullyQualifiedName~AnimGoldenTraceTests'
// Regenerate:          MTILE_UPDATE_TRACES=1 dotnet test ... (same filter) — rewrites Traces/*.trace.
//
// The fixtures pin THIS build's arithmetic on THIS machine; comparison is exact (Tolerance = 0).
// The vectorized normal equations (LeastSquaresSolver.VectorizeNormalEquations) use
// Vector<float> lanes, whose width is a property of the CPU — a fixture generated on an AVX-512
// box can differ in the last bits from an AVX2 or NEON one. Regenerate on the machine that runs
// the comparison before starting a refactor step, never in the middle of one.
//
// Process-wide statics are pinned for the run and restored afterwards: AnimSolverConfig.Current
// is the SHIPPED configs/anim_solver_config.json (what the game runs), MovementConfig.Current is
// the code default (only SkidMotion reads it here, and no scenario skids), and the
// LeastSquaresSolver knobs / CaptureResidualBreakdown are forced to their code defaults. A change
// to anim_solver_config.json therefore needs a regeneration, as does any clip edit under
// SkeletonStates/ — the trace is of code + data, deliberately.
//
// Every scenario also asserts, from its own recorded ticks (not the fixture), that it exercised
// what its name says, so a fixture cannot silently degrade into "idle for 300 ticks".
public class AnimGoldenTraceTests
{
    // Optional numeric tolerance for the comparison. 0 = exact token equality. Raise ONLY to
    // diagnose a cross-machine fixture; never commit a non-zero value.
    private const float Tolerance = 0f;

    private const float Dt = Simulation.FixedDt;
    private const float Scale = Game1.SkeletonScale;
    private const int T = Chunk.TileSize;
    private const float StandOffset = 2f * PlayerCharacter.Radius;   // body centre above the floor

    // Frame counts copied in (not read from FrameData, so a gamefeel retune of attack timing
    // does not churn the fixture): active part of the swing / recovery countdown.
    private const int Slash1Frames = 12, Slash1Recovery = 20;
    private const int CrouchSlashFrames = 14, CrouchSlashRecovery = 16;
    private const int AirSlash1Frames = 12, AirSlash1Recovery = 14;
    private const int StabFrames = 36, StabRecovery = 24;

    public static IEnumerable<object[]> Cases()
    {
        foreach (var s in Scenarios.Keys)
            foreach (var rig in new[] { "biped", "biped_rabbit" })
                yield return new object[] { s, rig };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TraceMatchesGolden(string scenario, string rig)
    {
        string actual = WithPinnedStatics(() => Generate(scenario, rig));
        string path = TracePath(scenario, rig);
        if (Environment.GetEnvironmentVariable("MTILE_UPDATE_TRACES") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
            return;
        }
        Assert.True(File.Exists(path),
            $"missing golden trace {path}; generate it with MTILE_UPDATE_TRACES=1");
        string diff = FirstDifference(File.ReadAllText(path), actual, scenario, rig);
        Assert.True(diff == null, diff);
    }

    // ─── harness ─────────────────────────────────────────────────────────────────────────

    private sealed class TickInfo
    {
        public int Tick;
        public AnimClip Clip;
        public float ActionWeight;
        public bool OverlayBound;
        // Read from the private overlay stack by reflection; OverlayReachable is false if a
        // refactor removed it, and the checks that need these then skip themselves.
        public bool OverlayReachable;
        public string ActionKey;
        public float LowRunWeight;
        public float BuildWeight;
        public bool StabBridge;
        public int ChargeSupportBone;
        public List<(PointRole Role, string Bone)> Points = new();
        // inputs
        public string Action;
        public int RecoveryLeft;
        public AnimTag Tag;
        public float MovementProgress;
        public int HostPins;
    }

    private sealed class Host
    {
        public readonly CharacterAnimator Anim;
        public readonly ChunkMap Terrain;
        private readonly SolverSurface[] _surfaces = new SolverSurface[SolveProblem.MaxSurfaces];
        public readonly StringBuilder Text = new();
        public readonly List<TickInfo> Info = new();

        // Current scripted input; scenarios mutate these and call Step.
        public Vector2 Pos, Vel;
        public int Facing = 1;
        public bool Grounded = true;
        public string Move = "StandingState";
        public string Action = "";
        public string Variant;
        public float ActionTime;
        public float ActionProgress = -1f;
        public int RecoveryLeft;
        public AnimTag Tag = AnimTag.None;
        public bool HasGrip;
        public Vector2 Grip;
        public float MovementProgress;
        public ExternalPin[] Pins;
        public bool LowCeiling;
        public bool HasAim;
        public Vector2 Aim;
        public bool Integrate = true;   // Pos += Vel * Dt before each tick

        private int _tick;
        private static readonly FieldInfo OverlaysField =
            typeof(CharacterAnimator).GetField("_overlays", BindingFlags.NonPublic | BindingFlags.Instance);

        public Host(string rig, ChunkMap terrain)
        {
            Anim = new CharacterAnimator(SkeletonExamples.Load(rig), Scale,
                                         AnimationStore.LoadAll(Path.Combine(RepoRoot(), "SkeletonStates", rig)));
            Terrain = terrain;
            var sk = Anim.Skeleton;
            Text.Append("# fields: clip clipTime phase actionWeight dx dy displayFacing turnScale");
            for (int i = 0; i < sk.Count; i++)
            {
                string n = sk.Bones[i].Name;
                Text.Append($" {n}.rot {n}.len {n}.ty {n}.sx {n}.sy");
            }
            Text.Append(" points\n");
        }

        public void ClearAction()
        {
            Action = ""; Variant = null; ActionTime = 0; ActionProgress = -1; RecoveryLeft = 0;
            HasAim = false; Aim = default;
        }

        public void Step(int n = 1)
        {
            for (int k = 0; k < n; k++) StepOnce();
        }

        private void StepOnce()
        {
            if (Integrate) Pos += Vel * Dt;
            int sc = 0; bool near = false;
            if (Terrain != null)
                sc = TerrainSurfaces.Extract(Terrain, Anim, Pos, Anim.DisplayFacing, Scale, _surfaces, out near);
            var s = new CharacterAnimSample(Pos, Vel, Facing, Grounded, Move, Action, Dt,
                actionTime: ActionTime, actionProgress: ActionProgress, movementProgress: MovementProgress,
                pins: Pins, surfaces: Terrain != null ? _surfaces : null, hasGrip: HasGrip, gripTarget: Grip,
                hasAim: HasAim, aimDir: Aim, tag: Tag, surfaceCount: sc, surfacesNear: near,
                lowCeiling: LowCeiling, recoveryFramesLeft: RecoveryLeft, chunks: Terrain,
                actionVariant: Variant, actionAimDir: HasAim ? Aim : default);
            Anim.Update(s);
            Record();
            _tick++;
        }

        private void Record()
        {
            var a = Anim;
            var st = a.State;
            var sb = Text;
            sb.Append(st.Clip).Append(' ').Append(F(st.ClipTime)).Append(' ').Append(F(st.Phase))
              .Append(' ').Append(F(st.ActionWeight)).Append(' ').Append(F(a.HorizontalOffset))
              .Append(' ').Append(F(a.VerticalOffset)).Append(' ').Append(a.DisplayFacing)
              .Append(' ').Append(F(a.TurnScale));
            var local = a.Pose.Local;
            for (int i = 0; i < local.Length; i++)
            {
                var b = local[i];
                sb.Append(' ').Append(F(b.Rotation)).Append(' ').Append(F(b.Translation.X))
                  .Append(' ').Append(F(b.Translation.Y)).Append(' ').Append(F(b.Scale.X))
                  .Append(' ').Append(F(b.Scale.Y));
            }
            var info = new TickInfo
            {
                Tick = _tick, Clip = st.Clip, ActionWeight = st.ActionWeight, OverlayBound = a.OverlayActive,
                BuildWeight = a.BuildOverlayWeight, StabBridge = a.StabBridgeActive,
                ChargeSupportBone = a.ChargeSupportBone, Action = Action, RecoveryLeft = RecoveryLeft,
                Tag = Tag, MovementProgress = MovementProgress, HostPins = Pins?.Length ?? 0,
            };
            if (OverlaysField?.GetValue(a) is OverlayStack os)
            {
                info.OverlayReachable = true;
                info.ActionKey = os.ActionKey;
                info.LowRunWeight = os.KeyWeight("LowRun");
            }
            var pts = a.PointObservations;
            if (pts.IsEmpty) sb.Append(" -");
            else
            {
                sb.Append(' ');
                for (int i = 0; i < pts.Length; i++)
                {
                    var p = pts[i];
                    string bone = a.Skeleton.Bones[p.Bone].Name;
                    info.Points.Add((p.Role, bone));
                    if (i > 0) sb.Append(';');
                    sb.Append(p.Role).Append(':').Append(bone).Append(':')
                      .Append(F(p.Requested.X)).Append(',').Append(F(p.Requested.Y)).Append(':')
                      .Append(F(p.Realized.X)).Append(',').Append(F(p.Realized.Y));
                }
            }
            sb.Append('\n');
            Info.Add(info);
        }
    }

    private static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);

    // Terrain from a predicate over absolute tile coords (cols 0..w-1, rows 0..h-1).
    private static ChunkMap Terrain(int w, int h, Func<int, int, bool> solid)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < h; r++)
        {
            for (int c = 0; c < w; c++) sb.Append(solid(c, r) ? 'X' : '.');
            if (r < h - 1) sb.Append('\n');
        }
        return SimTerrain.FromAscii(sb.ToString());
    }

    private const int FloorRow = 20;
    private static float FloorY => FloorRow * T;
    private static ChunkMap Flat() => Terrain(160, FloorRow + 2, (c, r) => r >= FloorRow);

    // One swing: `frames` progress-driven ticks, then the RecoveryAction countdown.
    private static void Swing(Host h, string action, int frames, int recovery)
    {
        for (int k = 1; k <= frames; k++)
        {
            h.Action = action; h.ActionTime = k * Dt; h.ActionProgress = k / (float)frames;
            h.Step();
        }
        for (int r = recovery; r >= 1; r--)
        {
            h.Action = "RecoveryAction"; h.ActionProgress = -1; h.ActionTime = (recovery - r + 1) * Dt;
            h.RecoveryLeft = r;
            h.Step();
        }
        h.ClearAction();
    }

    // ─── scenarios ───────────────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, Action<Host, List<TickInfo>>> Checks = new();
    private static readonly SortedDictionary<string, Func<string, Host>> Scenarios = new()
    {
        ["walk_slash"] = WalkSlash,
        ["run_crouch_lowrun_slash"] = RunCrouchLowRunSlash,
        ["hang_attack"] = HangAttack,
        ["arcjump_grip"] = ArcJumpGrip,
        ["host_pins"] = HostPins,
        ["charge_stab"] = ChargeStab,
        ["build_overlay"] = BuildOverlay,
        ["locomotion_air"] = LocomotionAir,
    };

    private static string Generate(string scenario, string rig)
    {
        var host = Scenarios[scenario](rig);
        Checks[scenario](host, host.Info);
        return $"# AnimGoldenTrace v1 scenario={scenario} rig={rig} ticks={host.Info.Count}\n" + host.Text;
    }

    private static void Check(bool ok, string what) => Assert.True(ok, "scenario did not exercise: " + what);

    // Walk right then left, GroundSlash1 repeated (progress-driven) with the RecoveryAction
    // countdown after each, and a closing AirSlash1 whose SettleShare keeps the overlay bound
    // through the countdown (ResolveSettle).
    private static Host WalkSlash(string rig)
    {
        var h = new Host(rig, Flat()) { Pos = new Vector2(500, FloorY - StandOffset) };
        h.Step(20);
        h.Vel = new Vector2(25, 0);
        h.Step(20);
        Swing(h, "GroundSlash1", Slash1Frames, Slash1Recovery);
        h.Step(6);
        Swing(h, "GroundSlash1", Slash1Frames, Slash1Recovery);
        h.Step(10);
        h.Facing = -1; h.Vel = new Vector2(-25, 0);
        h.Step(20);
        Swing(h, "GroundSlash1", Slash1Frames, Slash1Recovery);
        Swing(h, "GroundSlash1", Slash1Frames, Slash1Recovery);
        Swing(h, "AirSlash1", AirSlash1Frames, AirSlash1Recovery);
        h.Step(15);
        return h;
    }

    // Run with a slash, then a CrouchWalk under a low ceiling (LowRun tuck) with a CrouchSlash
    // on top: base cadence + driver overlay + action overlay at once. The ceiling is the
    // sample's LowCeiling flag only (no roof tiles), so no-pen rows stay floor-only.
    private static Host RunCrouchLowRunSlash(string rig)
    {
        var h = new Host(rig, Flat()) { Pos = new Vector2(300, FloorY - StandOffset) };
        h.Step(10);
        h.Vel = new Vector2(90, 0);
        h.Step(30);
        Swing(h, "GroundSlash1", Slash1Frames, Slash1Recovery);
        h.Step(10);
        h.Vel = new Vector2(30, 0);
        h.Tag = AnimTag.Crouch; h.Move = "CrouchedState";
        h.Step(15);
        h.LowCeiling = true;
        h.Step(20);
        Swing(h, "CrouchSlash", CrouchSlashFrames, CrouchSlashRecovery);
        Swing(h, "CrouchSlash", CrouchSlashFrames, CrouchSlashRecovery);
        h.LowCeiling = false;
        h.Step(15);
        h.Tag = AnimTag.None; h.Move = "StandingState";
        h.Step(15);
        return h;
    }

    // Ledge hang (2-hand grip on a real corner), an attack starting WHILE hanging, the hang
    // ending (drop to a fall) while the attack overlay is still fading, then landing.
    private const int LedgeCol = 60, LedgeRow = 12;
    private static ChunkMap Ledge() => Terrain(160, FloorRow + 2,
        (c, r) => r >= FloorRow || (c >= LedgeCol && r >= LedgeRow));

    private static Host HangAttack(string rig)
    {
        var corner = new Vector2(LedgeCol * T, LedgeRow * T);
        var hang = corner + new Vector2(-PlayerCharacter.Radius, PlayerCharacter.Radius);
        var h = new Host(rig, Ledge())
        {
            Pos = hang, Grounded = false, Move = "LedgeGrabState", Tag = AnimTag.LedgeGrab,
            HasGrip = true, Grip = corner,
        };
        h.Step(40);
        for (int k = 1; k <= Slash1Frames; k++)
        {
            h.Action = "GroundSlash1"; h.ActionTime = k * Dt; h.ActionProgress = k / (float)Slash1Frames;
            h.Step();
        }
        // Hang ends on the first recovery frame: drop away from the wall.
        h.Tag = AnimTag.None; h.HasGrip = false; h.Move = "FallingState";
        float vy = 0;
        int landed = -1;
        for (int i = 0; i < 70; i++)
        {
            if (i < Slash1Recovery)
            {
                h.Action = "RecoveryAction"; h.ActionProgress = -1; h.ActionTime = (i + 1) * Dt;
                h.RecoveryLeft = Slash1Recovery - i;
            }
            else h.ClearAction();
            if (landed < 0)
            {
                vy += 600 * Dt;
                h.Vel = new Vector2(-20, vy);
                if (h.Pos.Y + vy * Dt >= FloorY - StandOffset)
                {
                    landed = i;
                    h.Integrate = false;
                    h.Pos = new Vector2(h.Pos.X + h.Vel.X * Dt, FloorY - StandOffset);
                    h.Grounded = true; h.Move = "StandingState"; h.Vel = Vector2.Zero;
                }
            }
            else { h.Vel = Vector2.Zero; }
            h.Step();
            h.Integrate = true;
        }
        return h;
    }

    // ArcJump with MovementProgress sweeping 0→1 (left-hand grip window 0.45–0.85 + the
    // ClimbHands overlay). Two steps of the same staircase: pass 1 clean, pass 2 with a
    // GroundSlash1 overlapping the grip window that is cut (action gone, overlay fading) and
    // restarted from τ=0 while the fade is still running — reacquisition.
    private const int Step1Col = 40, Step1Row = FloorRow - 2, Step2Col = 52, Step2Row = Step1Row - 2;
    private static ChunkMap Steps() => Terrain(160, FloorRow + 2,
        (c, r) => r >= FloorRow || (c >= Step1Col && r >= Step1Row) || (c >= Step2Col && r >= Step2Row));

    private const int ArcTicks = 27;   // 0.45 s, the ArcJump clip's duration

    private static void Arc(Host h, Vector2 corner, Action<int> perTick = null)
    {
        var from = h.Pos;
        var to = new Vector2(corner.X + 14, corner.Y - StandOffset);
        h.Grounded = false; h.Tag = AnimTag.ArcJump; h.Move = "ArcJumpState"; h.HasGrip = true; h.Grip = corner;
        h.Integrate = false;
        var prev = from;
        for (int i = 0; i <= ArcTicks; i++)
        {
            float p = i / (float)ArcTicks;
            var pos = Vector2.Lerp(from, to, p) + new Vector2(0, -18f * MathF.Sin(MathF.PI * p));
            h.Pos = pos; h.Vel = (pos - prev) / Dt; prev = pos;
            h.MovementProgress = p;
            perTick?.Invoke(i);
            h.Step();
        }
        h.Tag = AnimTag.None; h.HasGrip = false; h.MovementProgress = 0; h.Grounded = true;
        h.Move = "StandingState"; h.Vel = Vector2.Zero; h.Integrate = true;
    }

    private static Host ArcJumpGrip(string rig)
    {
        var c1 = new Vector2(Step1Col * T, Step1Row * T);
        var c2 = new Vector2(Step2Col * T, Step2Row * T);
        var h = new Host(rig, Steps()) { Pos = new Vector2(c1.X - 60, FloorY - StandOffset) };
        h.Step(15);
        h.Vel = new Vector2(30, 0);
        h.Step(40);
        Arc(h, c1);                       // ends standing on step 1, 14 px past its corner
        h.Step(20);
        h.Vel = new Vector2(30, 0);
        while (h.Pos.X < c2.X - 40) h.Step();
        h.Vel = Vector2.Zero;
        h.Step(4);
        // Pass 2: slash starts at progress ~0.3, is cut at ~0.6 (mid-grip), restarts at ~0.7.
        int start = 8, cut = 16, restart = 19;
        Arc(h, c2, i =>
        {
            if (i >= start && i < cut)
            {
                int k = i - start + 1;
                h.Action = "GroundSlash1"; h.ActionTime = k * Dt; h.ActionProgress = k / (float)Slash1Frames;
            }
            else if (i >= cut && i < restart) h.ClearAction();
            else if (i >= restart)
            {
                int k = i - restart + 1;
                h.Action = "GroundSlash1"; h.ActionTime = k * Dt;
                h.ActionProgress = Math.Min(1f, k / (float)Slash1Frames);
            }
        });
        // finish the restarted swing on top of step 2, then recover
        for (int k = ArcTicks - restart + 2; k <= Slash1Frames; k++)
        {
            h.Action = "GroundSlash1"; h.ActionTime = k * Dt; h.ActionProgress = k / (float)Slash1Frames;
            h.Step();
        }
        for (int r = Slash1Recovery; r >= 1; r--)
        {
            h.Action = "RecoveryAction"; h.ActionProgress = -1; h.ActionTime = (Slash1Recovery - r + 1) * Dt;
            h.RecoveryLeft = r; h.Step();
        }
        h.ClearAction();
        h.Step(15);
        return h;
    }

    // Host pins (sample.Pins) on arm_l_lower / arm_r_lower coming and going during a Hang
    // (a host pin outranks the 2-hand grip, which is then declined whole) and during a
    // grounded slash.
    private static Host HostPins(string rig)
    {
        var corner = new Vector2(LedgeCol * T, LedgeRow * T);
        var hang = corner + new Vector2(-PlayerCharacter.Radius, PlayerCharacter.Radius);
        var h = new Host(rig, Ledge())
        {
            Pos = hang, Grounded = false, Move = "LedgeGrabState", Tag = AnimTag.LedgeGrab,
            HasGrip = true, Grip = corner,
        };
        h.Step(15);
        h.Pins = new[] { new ExternalPin("arm_r_lower", corner + new Vector2(-6, -4)) };
        h.Step(20);
        h.Pins = new[] { new ExternalPin("arm_r_lower", corner + new Vector2(-6, -4)),
                         new ExternalPin("arm_l_lower", hang + new Vector2(-10, 6)) };
        h.Step(15);
        h.Pins = null;
        h.Step(20);
        // Drop to the floor below and slash with pins switching on and off mid-swing.
        h.Tag = AnimTag.None; h.HasGrip = false; h.Grounded = true; h.Move = "StandingState";
        h.Pos = new Vector2(hang.X - 40, FloorY - StandOffset);
        h.Step(20);
        var pos = h.Pos;
        for (int rep = 0; rep < 2; rep++)
        {
            for (int k = 1; k <= Slash1Frames; k++)
            {
                h.Action = "GroundSlash1"; h.ActionTime = k * Dt; h.ActionProgress = k / (float)Slash1Frames;
                h.Pins = k >= 4 && k < 10
                    ? new[] { new ExternalPin(rep == 0 ? "arm_l_lower" : "arm_r_lower", pos + new Vector2(10, -14)) }
                    : null;
                h.Step();
            }
            for (int r = Slash1Recovery; r >= 1; r--)
            {
                h.Action = "RecoveryAction"; h.ActionProgress = -1; h.ActionTime = (Slash1Recovery - r + 1) * Dt;
                h.RecoveryLeft = r;
                h.Pins = r > 12 ? new[] { new ExternalPin("arm_r_lower", pos + new Vector2(14, -6)) } : null;
                h.Step();
            }
            h.ClearAction(); h.Pins = null;
            h.Step(8);
        }
        return h;
    }

    // Standing charge (RecoveryAction + Charge) acquiring charge support on flat ground,
    // moving (ChargeRun), stopping back into the standing charge, then the StabAction release
    // (the charge → stab pose bridge).
    private static Host ChargeStab(string rig)
    {
        var h = new Host(rig, Flat()) { Pos = new Vector2(400, FloorY - StandOffset) };
        h.Step(10);
        float t = 0;
        void Charge(int n) { for (int i = 0; i < n; i++) { t += Dt; h.Action = "RecoveryAction"; h.Variant = "Charge"; h.ActionTime = t; h.Step(); } }
        Charge(70);
        h.Vel = new Vector2(40, 0);
        Charge(30);
        h.Vel = Vector2.Zero;
        Charge(25);
        h.Variant = null;
        h.HasAim = true; h.Aim = new Vector2(1, 0);
        for (int k = 1; k <= StabFrames; k++)
        {
            h.Action = "StabAction"; h.ActionTime = k * Dt; h.ActionProgress = k / (float)StabFrames;
            h.Step();
        }
        h.HasAim = false; h.Aim = default;
        for (int r = StabRecovery; r >= 1; r--)
        {
            h.Action = "RecoveryAction"; h.ActionProgress = -1; h.ActionTime = (StabRecovery - r + 1) * Dt;
            h.RecoveryLeft = r; h.Step();
        }
        h.ClearAction();
        h.Step(15);
        return h;
    }

    // Low-priority build overlay (BlockPaintAction) over Idle and over Walk, interrupted by
    // a combat action, then resumed.
    private static Host BuildOverlay(string rig)
    {
        var h = new Host(rig, Flat()) { Pos = new Vector2(400, FloorY - StandOffset) };
        h.Step(10);
        float t = 0;
        // BlockPaintAction reports an animation aim in game (TryAnimationAim); give it one.
        void Paint(int n)
        {
            for (int i = 0; i < n; i++)
            {
                t += Dt; h.Action = "BlockPaintAction"; h.ActionTime = t;
                h.HasAim = true; h.Aim = Vector2.Normalize(new Vector2(1, 0.6f));
                h.Step();
            }
        }
        Paint(40);
        h.Vel = new Vector2(25, 0);
        Paint(40);
        Swing(h, "GroundSlash1", Slash1Frames, Slash1Recovery);
        Paint(30);
        h.ClearAction();
        h.Vel = Vector2.Zero;
        h.Step(25);
        return h;
    }

    // Idle → Walk → Run → abrupt stop (settle) → Idle, then a jump (rise, apex, fall) and a
    // landing.
    private static Host LocomotionAir(string rig)
    {
        var h = new Host(rig, Flat()) { Pos = new Vector2(300, FloorY - StandOffset) };
        h.Step(30);
        h.Vel = new Vector2(25, 0);
        h.Step(60);
        h.Vel = new Vector2(90, 0);
        h.Step(60);
        h.Vel = Vector2.Zero;
        h.Step(40);
        // Jump: 250 px/s up under 600 px/s² gravity, drifting forward.
        h.Grounded = false; h.Move = "JumpingState";
        float vy = -250f;
        float groundY = FloorY - StandOffset;
        for (int i = 0; i < 200; i++)
        {
            vy += 600 * Dt;
            if (vy > 0) h.Move = "FallingState";
            h.Vel = new Vector2(30, vy);
            if (h.Pos.Y + vy * Dt >= groundY) break;
            h.Step();
        }
        h.Integrate = false;
        h.Pos = new Vector2(h.Pos.X + 30 * Dt, groundY);
        h.Grounded = true; h.Move = "StandingState"; h.Vel = Vector2.Zero;
        h.Step(35);
        return h;
    }

    static AnimGoldenTraceTests()
    {
        Checks["walk_slash"] = (h, t) =>
        {
            Check(t.Any(i => i.Clip == AnimClip.Walk && i.ActionWeight > 0.5f), "walk with slash weight > 0.5");
            Check(t.Any(i => i.Clip == AnimClip.Walk && i.Action == "GroundSlash1")
                  && t.Count(i => i.Action == "GroundSlash1" && i.ActionWeight > 0.5f) > 20, "repeated GroundSlash1");
            Check(t.Any(i => i.Action == "RecoveryAction" && i.RecoveryLeft > 0 && i.OverlayBound),
                  "a settle (overlay bound through the recovery countdown)");
            Check(t.Any(i => i.Action == "RecoveryAction" && i.RecoveryLeft > 0 && !i.OverlayBound),
                  "a recovery without settle (fade)");
        };
        Checks["run_crouch_lowrun_slash"] = (h, t) =>
        {
            Check(t.Any(i => i.Clip == AnimClip.Run && i.ActionWeight > 0.5f), "run + slash");
            Check(t.Any(i => i.Clip == AnimClip.CrouchWalk && i.ActionWeight > 0.5f
                             && (!i.OverlayReachable || i.LowRunWeight > 0.5f)),
                  "CrouchWalk + LowRun + CrouchSlash at once");
            Check(!t[0].OverlayReachable || t.Any(i => i.Clip == AnimClip.CrouchWalk && i.LowRunWeight > 0.5f), "LowRun overlay");
        };
        Checks["hang_attack"] = (h, t) =>
        {
            Check(t.Any(i => i.Clip == AnimClip.Hang && i.Points.Count(p => p.Role == PointRole.Pin) == 2),
                  "Hang with both hands gripped");
            Check(t.Any(i => i.Clip == AnimClip.Hang && i.ActionWeight > 0.5f), "attack while hanging");
            int end = t.FindIndex(i => i.Tag == AnimTag.None);
            Check(end > 0 && t[end].Clip != AnimClip.Hang && t[end].ActionWeight > 0.05f
                  && t[end].ActionWeight < t[end - 1].ActionWeight + 1e-6f && !t[end].OverlayBound,
                  "hang ends while the attack overlay fades");
        };
        Checks["arcjump_grip"] = (h, t) =>
        {
            var arcs = t.Where(i => i.Clip == AnimClip.ArcJump).ToList();
            Check(arcs.Any(i => i.Action == "" && i.ActionWeight == 0 && i.Points.Any(p => p.Role == PointRole.Pin && p.Bone == "arm_l_lower")),
                  "clean ArcJump grip on arm_l_lower");
            Check(arcs.Any(i => i.Action == "GroundSlash1" && i.ActionWeight > 0.5f && i.Points.Any(p => p.Role == PointRole.Pin)),
                  "slash overlapping the grip window");
            int cut = t.FindIndex(i => i.Clip == AnimClip.ArcJump && i.Action == "" && i.ActionWeight > 0);
            Check(cut > 0, "slash cut mid-arc (fading)");
            int re = t.FindIndex(cut, i => i.Action == "GroundSlash1");
            Check(re > 0 && t[re - 1].ActionWeight > 0 && t[re - 1].ActionWeight < 1, "restart during the fade");
        };
        Checks["host_pins"] = (h, t) =>
        {
            Check(t.Any(i => i.Clip == AnimClip.Hang && i.HostPins == 1 && i.Points.Count == 1
                             && i.Points[0].Bone == "arm_r_lower"), "host pin replaces the hang grip");
            Check(t.Any(i => i.Clip == AnimClip.Hang && i.HostPins == 2 && i.Points.Count(p => p.Role == PointRole.Pin) == 2),
                  "two host pins while hanging");
            Check(t.Any(i => i.Clip == AnimClip.Hang && i.HostPins == 0 && i.Tick > 50 && i.Points.Count == 2),
                  "grip reacquired after pins clear");
            Check(t.Any(i => i.Action == "GroundSlash1" && i.HostPins == 1 && i.ActionWeight > 0.5f
                             && i.Points.Any(p => p.Role == PointRole.Pin)), "pin during a slash");
            Check(t.Any(i => i.Action == "GroundSlash1" && i.HostPins == 0 && i.Tick > 100
                             && !i.Points.Any(p => p.Role == PointRole.Pin)), "pin gone during a slash");
        };
        Checks["charge_stab"] = (h, t) =>
        {
            Check(t.Any(i => i.ChargeSupportBone >= 0), "charge support acquired");
            Check(t.Any(i => i.Action == "RecoveryAction" && i.ChargeSupportBone < 0 && i.ActionWeight > 0.5f
                             && (!i.OverlayReachable || i.ActionKey == "RecoveryAction.ChargeRun")), "ChargeRun");
            Check(t.Any(i => i.StabBridge), "stab bridge");
            Check(t.Any(i => i.Action == "StabAction" && i.ActionWeight > 0.5f), "stab overlay");
        };
        Checks["build_overlay"] = (h, t) =>
        {
            Check(t.Any(i => i.Clip == AnimClip.Idle && i.BuildWeight > 0.5f), "paint over Idle");
            Check(t.Any(i => i.Clip == AnimClip.Walk && i.BuildWeight > 0.5f), "paint over Walk");
            Check(t.Any(i => i.Action == "GroundSlash1" && i.ActionWeight > 0.5f && i.BuildWeight < 0.5f),
                  "slash interrupts the paint");
        };
        Checks["locomotion_air"] = (h, t) =>
        {
            foreach (var c in new[] { AnimClip.Idle, AnimClip.Walk, AnimClip.Run, AnimClip.Fall })
                Check(t.Any(i => i.Clip == c), c.ToString());
            Check(t.Any(i => i.Clip is AnimClip.Land or AnimClip.LandHard), "landing");
        };
    }

    // ─── statics, files, comparison ──────────────────────────────────────────────────────

    private static TR WithPinnedStatics<TR>(Func<TR> body)
    {
        var animField = typeof(AnimSolverConfig).GetField("_current", BindingFlags.NonPublic | BindingFlags.Static)!;
        var moveField = typeof(MovementConfig).GetField("_current", BindingFlags.NonPublic | BindingFlags.Static)!;
        object savedAnim = animField.GetValue(null), savedMove = moveField.GetValue(null);
        var lsq = (LeastSquaresSolver.Ftol, LeastSquaresSolver.VectorizeNormalEquations, LeastSquaresSolver.DoubleAccum,
                   LeastSquaresSolver.DoubleAccumRoundToFloat, LeastSquaresSolver.UseQr, LeastSquaresSolver.JacobiScale,
                   LeastSquaresSolver.ActiveSetBounds);
        bool capture = CharacterAnimator.CaptureResidualBreakdown;
        try
        {
            string cfg = Path.Combine(RepoRoot(), "configs", "anim_solver_config.json");
            Assert.True(File.Exists(cfg), cfg);
            AnimSolverConfig.Load(cfg);
            Assert.NotSame(savedAnim, AnimSolverConfig.Current);   // Load really replaced it
            moveField.SetValue(null, new MovementConfig());
            LeastSquaresSolver.Ftol = 0f;
            LeastSquaresSolver.VectorizeNormalEquations = true;
            LeastSquaresSolver.DoubleAccum = false;
            LeastSquaresSolver.DoubleAccumRoundToFloat = false;
            LeastSquaresSolver.UseQr = false;
            LeastSquaresSolver.JacobiScale = false;
            LeastSquaresSolver.ActiveSetBounds = true;
            CharacterAnimator.CaptureResidualBreakdown = false;
            return body();
        }
        finally
        {
            animField.SetValue(null, savedAnim);
            moveField.SetValue(null, savedMove);
            (LeastSquaresSolver.Ftol, LeastSquaresSolver.VectorizeNormalEquations, LeastSquaresSolver.DoubleAccum,
             LeastSquaresSolver.DoubleAccumRoundToFloat, LeastSquaresSolver.UseQr, LeastSquaresSolver.JacobiScale,
             LeastSquaresSolver.ActiveSetBounds) = lsq;
            CharacterAnimator.CaptureResidualBreakdown = capture;
        }
    }

    private static string TracePath(string scenario, string rig)
        => Path.Combine(RepoRoot(), "MTile.Tests", "Animation", "Traces", $"{scenario}.{rig}.trace");

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "MTile.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    // null when equal; otherwise a message naming the first differing tick and field.
    private static string FirstDifference(string expected, string actual, string scenario, string rig)
    {
        var e = expected.Replace("\r\n", "\n").Split('\n');
        var a = actual.Split('\n');
        string where = $"[{scenario} / {rig}]";
        // line 0: summary header, line 1: field names, then one line per tick
        if (e.Length < 2 || e[1] != a[1])
            return $"{where} field header changed (bone set / format).\n expected: {Trunc(e.ElementAtOrDefault(1))}\n actual:   {Trunc(a[1])}";
        var names = e[1].Substring("# fields: ".Length).Split(' ');
        int n = Math.Max(e.Length, a.Length);
        for (int li = 2; li < n; li++)
        {
            string el = li < e.Length ? e[li] : null, al = li < a.Length ? a[li] : null;
            if (el == al) continue;
            int tick = li - 2;
            if (el == null || el.Length == 0 && li == e.Length - 1)
                return $"{where} actual trace is longer: extra tick {tick}: {Trunc(al)}";
            if (al == null || al.Length == 0 && li == a.Length - 1)
                return $"{where} actual trace ended early at tick {tick} (expected {e.Length - 3} ticks)";
            var et = el.Split(' '); var at = al.Split(' ');
            for (int fi = 0; fi < Math.Max(et.Length, at.Length); fi++)
            {
                string ev = fi < et.Length ? et[fi] : "<missing>", av = fi < at.Length ? at[fi] : "<missing>";
                if (TokensEqual(ev, av)) continue;
                string field = fi < names.Length ? names[fi] : $"#{fi}";
                string delta = float.TryParse(ev, NumberStyles.Float, CultureInfo.InvariantCulture, out float ef)
                            && float.TryParse(av, NumberStyles.Float, CultureInfo.InvariantCulture, out float af)
                    ? $" (Δ = {(af - ef).ToString("G9", CultureInfo.InvariantCulture)})" : "";
                return $"{where} first difference at tick {tick}, field '{field}': expected {Trunc(ev)}, actual {Trunc(av)}{delta}";
            }
        }
        return null;
    }

    private static bool TokensEqual(string e, string a)
    {
        if (e == a) return true;
        // Different spellings of the same float (a hand-edited fixture) still compare by value.
        if (!float.TryParse(e, NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
            || !float.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out float y)) return false;
        if (BitConverter.SingleToInt32Bits(x) == BitConverter.SingleToInt32Bits(y)) return true;
        return Tolerance > 0f && MathF.Abs(x - y) <= Tolerance;
    }

    private static string Trunc(string s) => s == null ? "<none>" : s.Length > 400 ? s[..400] + "…" : s;
}
