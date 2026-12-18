using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit.Abstractions;

namespace MTile.Tests.ClipSlice;

public class ClipSliceTests(ITestOutputHelper log)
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
        SolverSurface[]? surfaces = null, bool tuck = false, bool slash = false, ExternalPin[]? pins = null,
        AnimTag tag = AnimTag.None)
        => new(new Vector2(700 + tick * speed * Dt, Floor -
            (tag == AnimTag.Crouch ? PlayerCharacter.Radius - PlayerCharacter.BodyHeightTrim : 2 * PlayerCharacter.Radius)),
            new Vector2(speed, 0), Math.Sign(speed), true, "StandingState", slash ? "GroundSlash1" : "", Dt,
            actionProgress: slash ? (tick % 12) / 12f : -1, pins: pins, surfaces: surfaces, chunks: terrain,
            lowCeiling: tuck, tag: tag);

    [Theory]
    [InlineData("biped", 25)]
    [InlineData("biped", -25)]
    [InlineData("biped_rabbit", 25)]
    [InlineData("biped_rabbit", -25)]
    [InlineData("biped", 25, AnimClip.CrouchWalk)]
    [InlineData("biped_rabbit", 25, AnimClip.CrouchWalk)]
    public void CompareEmittedPoses(string rig, int speed, AnimClip gait = AnimClip.Walk)
    {
        var skel = SkeletonExamples.Load(rig);
        var docs = Load(rig);
        var terrain = Terrain();
        var baseline = new CharacterAnimator(skel, Scale, docs);
        var slice = new ClipAnimator(skel, docs, gait, Response.Reference) { UseEntryClockForTuck = true };
        var current = gait == AnimClip.CrouchWalk ? new ClipAnimator(skel, docs, gait, Response.Reference) : null;
        float peak = 0;
        var buffer = new SolverSurface[SolveProblem.MaxSurfaces];
        int plants = 0, swings = 0;
        for (int t = 0; t < 300; t++)
        {
            var tag = gait == AnimClip.CrouchWalk ? AnimTag.Crouch : AnimTag.None;
            var pos = Sample(terrain, t, speed, tag: tag).Position;
            // Supply the exact same extracted terrain on both sides of the comparison.
            int count = TerrainSurfaces.Extract(terrain, baseline, pos, baseline.DisplayFacing, Scale, buffer, out _);
            var s = Sample(terrain, t, speed, buffer[..count], slash: t % 96 < 12,
                tuck: tag == AnimTag.Crouch, tag: tag);
            baseline.Update(s);
            slice.Update(s);
            current?.Update(s);
            Assert.Equal(gait, baseline.State.Clip);
            Assert.Equal(baseline.State.Phase, slice.Gait.Phase);
            Assert.Equal(baseline.BaselineContactCount, slice.Problem.Contacts.Count);
            for (int c = 0; c < baseline.BaselineContactCount; c++)
            {
                var contact = slice.Problem.Contacts[c];
                Assert.Equal(baseline.BaselineContact(c), (contact.Bone, contact.Target, contact.Weight));
                plants++;
            }
            swings += slice.Problem.Swings.Count;
            var root = AttackGlowSystem.RigRoot(pos, s.Facing, baseline, Scale);
            Assert.True(root == slice.Root, $"tick {t} root {root} vs {slice.Root}");
            for (int i = 0; i < baseline.Pose.Count; i++)
            {
                if (current != null)
                    peak = Math.Max(peak, Vector2.Distance(slice.Pose.WorldOf(i).Translation, current.Pose.WorldOf(i).Translation));
                var a = baseline.Pose.Local[i];
                var b = slice.Pose.Local[i];
                Assert.True(a.Rotation == b.Rotation && a.Translation == b.Translation && a.Scale == b.Scale,
                    $"tick {t} {baseline.Skeleton.Bones[i].Name} {a.Rotation} vs {b.Rotation}");
            }
        }
        log.WriteLine($"{rig} {gait} {speed} px/s: {slice.Solves} solves, {plants} plants, {swings} swings");
        if (current != null) log.WriteLine($"Using current gait phase instead of entry moved a bone tip by up to {peak:F4}px");
        Assert.Equal(300, slice.Solves);
        Assert.True(plants > 100 && swings > 100);
    }

    [Fact]
    public void ClaimsReleaseBeforeFadeAndFollowerUsesPublishedPhase()
    {
        Claim taken = Claim.Right;
        Assert.False(ClipAnimator.Admit(ref taken, Claim.Left | Claim.Right));
        Assert.True(ClipAnimator.Admit(ref taken, Claim.Left));
        var terrain = Terrain();
        var clip = new ClipAnimator(SkeletonExamples.Biped(), Load("biped"), AnimClip.Walk, Response.Reference);
        for (int t = 0; t < 10; t++)
        {
            clip.Update(Sample(terrain, t, tuck: true, slash: true));
            Assert.Equal(clip.Gait.Phase, clip.TuckTime);
            Assert.True(clip.SlashActive);
        }
        var pose = clip.Pose;
        int hand = pose.Skeleton.IndexOf("arm_r_lower");
        var pin = new ExternalPin("arm_r_lower", pose.WorldOf(hand).Translation + new Vector2(2, -1));
        clip.Update(Sample(terrain, 10, tuck: true, slash: true, pins: new[] { pin }));
        Assert.False(clip.SlashActive);
        Assert.True(clip.SlashWeight > 0);
        Assert.Equal((hand, pin.Target), Assert.Single(clip.Problem.Pins));
        Assert.True(Vector2.Distance(pin.Target, pose.WorldOf(hand).Translation) < 1f);
        clip.Update(Sample(terrain, 11, tuck: true, slash: true));
        Assert.Empty(clip.Problem.Pins);
        Assert.True(clip.SlashActive);
    }

    [Fact]
    public void ProjectionHasSignAndRejectsPerpendicularMotion()
    {
        var v = new Vector2(50, 0);
        Assert.True(GaitClip.Project(v, Vector2.UnitX) > 0);
        Assert.True(GaitClip.Project(v, -Vector2.UnitX) < 0);
        Assert.Equal(0, GaitClip.Project(v, Vector2.UnitY));
        Assert.Equal(0, GaitClip.Project(Vector2.Zero, v));
    }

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
            var live = new CharacterAnimator(skel, Scale, docs);
            var slice = new ClipAnimator(skel, docs, AnimClip.Walk, Response.Reference);
            var gated = new ClipAnimator(skel, docs, AnimClip.Walk, Response.Guarded);
            var sampler = new LatticePathSampler();
            var buffer = new SolverSurface[SolveProblem.MaxSurfaces];
            var input = new PlayerInput { Right = true };
            // Start both animators in a settled walk, skipping entry from a fall.
            for (int t = 0; t < 90; t++) sim.Step(input);
            int terrainTicks = 0;
            long bytes = 0;
            for (int t = 0; t < 360; t++)
            {
                sim.Step(input);
                var player = sim.Player;
                int n = TerrainSurfaces.Extract(terrain, live, player.Body.Position, live.DisplayFacing,
                    Scale, buffer, out bool near);
                if (n > 0) terrainTicks++;
                sampler.Bind(player);
                var s = CharacterAnimSample.From(player, Dt, buffer, n, near, terrain, sampler.PredictAt);
                live.Update(s);
                Assert.True(s.Grounded && s.Velocity.X * s.Facing > 0 && live.State.Clip == AnimClip.Walk,
                    $"tick {t} {s.Position} {s.Velocity} facing {s.Facing} grounded {s.Grounded} {s.MovementState} clip {live.State.Clip}");
                slice.Update(s);
                long before = GC.GetAllocatedBytesForCurrentThread();
                gated.Update(s);
                if (t >= 60) bytes += GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.Equal(AnimClip.Walk, live.State.Clip);
                Assert.Equal(live.State.Phase, slice.Gait.Phase);
                Assert.Equal(AttackGlowSystem.RigRoot(player, live, Scale), slice.Root);
                Assert.Equal(live.Pose.Local, slice.Pose.Local);
            }
            log.WriteLine($"{rig} live: {terrainTicks} terrain ticks, gated applied={gated.Gait.Applied}, " +
                $"resets={gated.Gait.Resets}, {bytes} bytes over 300 warm updates");
            Assert.True(terrainTicks > 300);
            Assert.Equal(0, gated.Gait.Applied);
            Assert.Equal(0, gated.Gait.Resets);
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
        var runners = modes.Select(m => new ClipAnimator(skel, docs, AnimClip.Walk, m)).ToArray();
        var control = new ClipAnimator(skel, docs, AnimClip.Walk, Response.Reference);
        var stats = modes.Select(_ => new Measurements()).ToArray();
        int start = -1, bone = -1;
        for (int t = 0; t < 180; t++)
        {
            control.Update(Sample(terrain, t));
            var planner = control.Gait.Planner;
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
                r.Gait.FeedbackEnabled = start >= 0;
                r.Update(s);
                if (start < 0 || t == start)
                {
                    Assert.Equal(0, r.Gait.Applied);
                    Assert.Equal(runners[0].Gait.Phase, r.Gait.Phase);
                    Assert.Equal(runners[0].Root, r.Root);
                }
                if (start >= 0 && t <= start + 24)
                    stats[j].Add(r, bone, t - start, runners[0].Gait);
            }
        }
        Assert.True(start > 0);
        for (int i = 0; i < modes.Length; i++)
        {
            var g = runners[i].Gait;
            log.WriteLine($"{rig} {displacement}px {onset:F2} {modes[i]} at {start}: readings={g.Readings} applied={g.Applied} resets={g.Resets} {stats[i]}");
            Assert.Equal(180, runners[i].Solves);
        }
        Assert.True(runners[(int)Response.StanceFirst].Gait.Readings > 0);
        Assert.True(runners[(int)Response.Blend].Gait.Applied > 0);
        var gated = runners[(int)Response.Guarded].Gait;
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
        public void Add(ClipAnimator r, int bone, int t, GaitClip reference)
        {
            var tip = r.Pose.WorldOf(bone).Translation;
            Assert.True(float.IsFinite(tip.X) && float.IsFinite(tip.Y));
            if (r.Gait.Timing.PhaseError != reference.Timing.PhaseError) _changedError++;
            if (r.Gait.Timing.ServoRate != reference.Timing.ServoRate) _changedRate++;
            float delta = GaitTiming.WrapHalf(r.Gait.Phase - reference.Phase);
            _lead = Math.Max(_lead, delta);
            _lag = Math.Min(_lag, delta);
            if (NoPenetrationConstraint.Potential(r.Problem.Surfaces, r.Problem.Contacts, bone, tip, out var depth, out _))
                _penetration = Math.Max(_penetration, depth);
            if (t >= 2) _acc = Math.Max(_acc, (tip - 2 * _last + _prev).Length());
            _prev = _last; _last = tip;
            foreach (var target in r.Problem.Swings)
                if (target.Bone == bone) _error = Math.Max(_error, Vector2.Distance(tip, target.Target));
            foreach (var c in r.Problem.Contacts)
                _slip = Math.Max(_slip, Vector2.Distance(r.Pose.WorldOf(c.Bone).Translation, c.Target));
        }
        public override string ToString() =>
            $"phase=[{_lag:F4},{_lead:F4}] penetration={_penetration:F3} toe acceleration={_acc:F3} swing miss={_error:F3} plant miss={_slip:F3} changed error/rate={_changedError}/{_changedRate}";
    }
}
