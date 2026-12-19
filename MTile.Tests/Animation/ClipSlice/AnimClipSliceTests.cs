using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit.Abstractions;

namespace MTile.Tests.ClipSlice;

// The swing-feedback experiment, run on the production CharacterAnimator through
// GaitClip.Feedback. See README.md.
public class AnimClipSliceTests(ITestOutputHelper log)
{
    private const float Dt = Simulation.FixedDt, Scale = Game1.SkeletonScale;
    private const int Floor = 10 * Chunk.TileSize;
    private static ChunkMap Terrain() => SimTerrain.FromAscii(new string('X', 160), originTileY: 10);

    private static List<AnimationDocument> Load(string rig)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "MTile.sln"))) d = d.Parent;
        return AnimationStore.LoadAll(Path.Combine(d!.FullName, "SkeletonStates", rig));
    }

    private static CharacterAnimSample Sample(ChunkMap terrain, int tick, float speed = 25,
        SolverSurface[]? surfaces = null)
        => new(new Vector2(700 + tick * speed * Dt, Floor - 2 * PlayerCharacter.Radius),
            new Vector2(speed, 0), Math.Sign(speed), true, "StandingState", "", Dt,
            surfaces: surfaces, chunks: terrain);

    // One animator under test with its feedback and a scratch copy of the emitted pose
    // whose world transforms sit at the drawn rig root.
    private sealed class Runner
    {
        public readonly CharacterAnimator Anim;
        public readonly SwingFeedback Feedback;
        public readonly SkeletonPose World;
        private readonly int _hip;
        public Vector2 Root { get; private set; }
        public int Solves { get; private set; }

        public Runner(Skeleton skel, List<AnimationDocument> docs, Response mode)
        {
            Anim = new CharacterAnimator(skel, Scale, docs);
            Feedback = new SwingFeedback(Anim.Skeleton, mode);
            Anim.Gait.Feedback = Feedback;
            World = Anim.Skeleton.CreatePose();
            _hip = Anim.Skeleton.IndexOf("hip");
        }

        public float Phase => Anim.State.Phase;
        public TimingResult Timing => Anim.LastTiming;
        public SolveProblem Problem => Anim.Problem;

        public void Update(in CharacterAnimSample s)
        {
            Anim.Update(s);
            if (Anim.SolvedThisFrame) Solves++;
            Root = AttackGlowSystem.RigRoot(s.Position, Anim.DisplayFacing, Anim, Scale);
            World.CopyFrom(Anim.Pose);
            World.ComputeWorld(Affine2.FromTRS(Root, 0f, new Vector2(Anim.DisplayFacing * Scale, Scale)));
            Feedback.Observe(Anim.Problem, Anim.Planner, Anim.LastTiming, World, Anim.BaseInfluence(_hip));
        }
    }

    [Fact]
    public void ProjectionHasSignAndRejectsPerpendicularMotion()
    {
        var v = new Vector2(50, 0);
        Assert.True(SwingFeedback.Project(v, Vector2.UnitX) > 0);
        Assert.True(SwingFeedback.Project(v, -Vector2.UnitX) < 0);
        Assert.Equal(0, SwingFeedback.Project(v, Vector2.UnitY));
        Assert.Equal(0, SwingFeedback.Project(Vector2.Zero, v));
    }

    // A settled flat walk from live Simulation input. The guarded observer stays
    // quiet, leaves the pose identical to an animator without a hook, and the
    // animator plus observer allocate nothing once warm.
    [Theory]
    [InlineData("biped")]
    [InlineData("biped_rabbit")]
    public void LiveWalk(string rig)
    {
        var cfg = MovementConfig.Current;
        float saved = cfg.MaxWalkSpeed;
        try
        {
            cfg.MaxWalkSpeed = 25;
            var terrain = Terrain();
            var sim = new Simulation(terrain, new Vector2(3.5f * Chunk.TileSize, Floor - PlayerCharacter.Radius));
            var skel = SkeletonExamples.Load(rig);
            var docs = Load(rig);
            var plain = new CharacterAnimator(skel, Scale, docs);
            var gated = new Runner(skel, docs, Response.Guarded);
            var sampler = new LatticePathSampler();
            var buffer = new SolverSurface[SolveProblem.MaxSurfaces];
            var input = new PlayerInput { Right = true };
            // Start in a settled walk, skipping entry from a fall.
            for (int t = 0; t < 90; t++) sim.Step(input);
            int terrainTicks = 0;
            long bytes = 0;
            for (int t = 0; t < 360; t++)
            {
                sim.Step(input);
                var player = sim.Player;
                int n = TerrainSurfaces.Extract(terrain, plain, player.Body.Position, plain.DisplayFacing,
                    Scale, buffer, out bool near);
                if (n > 0) terrainTicks++;
                sampler.Bind(player);
                var s = CharacterAnimSample.From(player, Dt, buffer, n, near, terrain, sampler.PredictAt);
                plain.Update(s);
                Assert.True(s.Grounded && s.Velocity.X * s.Facing > 0 && plain.State.Clip == AnimClip.Walk,
                    $"tick {t} {s.Position} {s.Velocity} facing {s.Facing} grounded {s.Grounded} {s.MovementState} clip {plain.State.Clip}");
                long before = GC.GetAllocatedBytesForCurrentThread();
                gated.Update(s);
                if (t >= 60) bytes += GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.Equal(plain.State.Phase, gated.Phase);
                Assert.Equal(plain.Pose.Local, gated.Anim.Pose.Local);
            }
            var g = gated.Feedback;
            log.WriteLine($"{rig} live: {terrainTicks} terrain ticks, gated readings={g.Readings} applied={g.Applied}, " +
                $"resets={g.Resets}, {bytes} bytes over 300 warm updates");
            Assert.True(terrainTicks > 300);
            Assert.Equal(0, g.Applied);
            Assert.Equal(0, g.Resets);
            Assert.Equal(0, bytes);
        }
        finally { cfg.MaxWalkSpeed = saved; }
    }

    [Theory]
    [InlineData("biped", 5)]
    [InlineData("biped_rabbit", 5)]
    [InlineData("biped", 0)]
    [InlineData("biped_rabbit", 0)]
    [InlineData("biped", 9)]
    [InlineData("biped_rabbit", 9)]
    [InlineData("biped", 5, .4f)]
    [InlineData("biped_rabbit", 5, .4f)]
    [InlineData("biped", 9, .4f)]
    [InlineData("biped_rabbit", 9, .4f)]
    [InlineData("biped", 5, .65f)]
    [InlineData("biped_rabbit", 5, .65f)]
    [InlineData("biped", 9, .65f)]
    [InlineData("biped_rabbit", 9, .65f)]
    public void ForcedSwing(string rig, int displacement, float onset = .15f)
    {
        var terrain = Terrain();
        var skel = SkeletonExamples.Load(rig);
        var docs = Load(rig);
        var modes = Enum.GetValues<Response>();
        var runners = modes.Select(m => new Runner(skel, docs, m)).ToArray();
        // No hook at all. Drives the disturbance and checks the hook is inert.
        var control = new CharacterAnimator(skel, Scale, docs);
        var stats = modes.Select(_ => new Measurements()).ToArray();
        int start = -1, bone = -1;
        float jacobian = 0;
        for (int t = 0; t < 180; t++)
        {
            control.Update(Sample(terrain, t));
            Assert.Equal(AnimClip.Walk, control.State.Clip);
            var planner = control.Planner;
            if (start < 0 && t > 45)
                foreach (var f in planner.Plans.AsSpan(0, planner.FeetCount))
                    if (f.State == FootPlanState.Swing && f.SwingU > onset && f.SwingU < onset + .07f)
                    { start = t; bone = f.Bone; break; }

            // A reproducible obstacle pulse. This plane affects one toe only.
            // All variants see identical geometry, driven by the undisturbed trace.
            SolverSurface[]? surfaces = null;
            if (displacement > 0 && start >= 0 && t < start + 7)
            {
                var wish = planner.Plans.Take(planner.FeetCount).Single(f => f.Bone == bone).Target;
                surfaces = new[] { new SolverSurface(wish + new Vector2(displacement, 0), Vector2.UnitX, 0, 1 << bone) };
            }
            var s = Sample(terrain, t, surfaces: surfaces);
            for (int j = 0; j < runners.Length; j++)
            {
                var r = runners[j];
                r.Feedback.FeedbackEnabled = start >= 0;
                r.Update(s);
                if (start < 0)
                {
                    // Before the pulse every hook, Reference included, matches no hook.
                    Assert.Equal(control.State.Phase, r.Phase);
                    Assert.Equal(control.Pose.Local, r.Anim.Pose.Local);
                }
                if (start < 0 || t == start)
                {
                    Assert.Equal(0, r.Feedback.Applied);
                    Assert.Equal(runners[0].Phase, r.Phase);
                    Assert.Equal(runners[0].Root, r.Root);
                }
                if (start >= 0 && t <= start + 24)
                    stats[j].Add(r, bone, t - start, runners[0]);
                // The analytic Jacobian stays exact on disturbed frames.
                if (start >= 0 && (t == start + 1 || t == start + 4 || t == start + 10))
                    jacobian = MathF.Max(jacobian, r.Anim.MaxJacobianError());
            }
        }
        Assert.True(start > 0);
        for (int i = 0; i < modes.Length; i++)
        {
            var g = runners[i].Feedback;
            log.WriteLine($"{rig} {displacement}px {onset:F2} {modes[i]} at {start}: readings={g.Readings} applied={g.Applied} resets={g.Resets} {stats[i]}");
            Assert.Equal(180, runners[i].Solves);
        }
        log.WriteLine($"max Jacobian error {jacobian:F5}");
        Assert.InRange(jacobian, 0, .05f);
        Assert.True(runners[(int)Response.StanceFirst].Feedback.Readings > 0);
        Assert.True(runners[(int)Response.Blend].Feedback.Applied > 0);
        var gated = runners[(int)Response.Guarded].Feedback;
        Assert.InRange(gated.Applied, displacement == 0 ? 0 : 1, displacement == 0 ? 0 : 7);
        Assert.InRange(gated.Resets, 0, displacement == 0 ? 0 : 1);
        if (onset == .15f && displacement > 0) Assert.Equal(1, gated.Resets);
        if (onset == .65f)
        {
            Assert.Equal(0, gated.Resets);
            Assert.Equal(stats[(int)Response.Terrain].PlantError, stats[(int)Response.Guarded].PlantError);
        }
    }

    private sealed class Measurements
    {
        private Vector2 _last, _prev;
        private float _lead, _lag, _acc, _error, _slip, _penetration;
        private int _changedError, _changedRate;
        public float PlantError => _slip;
        public void Add(Runner r, int bone, int t, Runner reference)
        {
            var pose = r.World;
            var tip = pose.WorldOf(bone).Translation;
            Assert.True(float.IsFinite(tip.X) && float.IsFinite(tip.Y));
            if (r.Timing.PhaseError != reference.Timing.PhaseError) _changedError++;
            if (r.Timing.ServoRate != reference.Timing.ServoRate) _changedRate++;
            float delta = GaitTiming.WrapHalf(r.Phase - reference.Phase);
            _lead = Math.Max(_lead, delta);
            _lag = Math.Min(_lag, delta);
            if (NoPenetrationConstraint.Potential(r.Problem.Surfaces, r.Problem.Contacts, bone, tip, out var depth, out _))
                _penetration = Math.Max(_penetration, depth);
            if (t >= 2) _acc = Math.Max(_acc, (tip - 2 * _last + _prev).Length());
            _prev = _last; _last = tip;
            foreach (var target in r.Problem.Swings)
                if (target.Bone == bone) _error = Math.Max(_error, Vector2.Distance(tip, target.Target));
            foreach (var c in r.Problem.Contacts)
                _slip = Math.Max(_slip, Vector2.Distance(pose.WorldOf(c.Bone).Translation, c.Target));
        }
        public override string ToString() =>
            $"phase=[{_lag:F4},{_lead:F4}] penetration={_penetration:F3} toe acceleration={_acc:F3} swing miss={_error:F3} plant miss={_slip:F3} changed error/rate={_changedError}/{_changedRate}";
    }
}
