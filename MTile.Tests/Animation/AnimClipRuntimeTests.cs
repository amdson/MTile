using Microsoft.Xna.Framework;
using MTile.Tests.Sim;
using Xunit;

namespace MTile.Tests;

public class AnimClipRuntimeTests
{
    private const float Dt = Simulation.FixedDt;
    private static CharacterAnimator Animator(string rig = "biped")
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "MTile.sln"))) d = d.Parent;
        var docs = AnimationStore.LoadAll(Path.Combine(d!.FullName, "SkeletonStates", rig));
        return new CharacterAnimator(SkeletonExamples.Load(rig), Game1.SkeletonScale, docs);
    }

    [Theory]
    [InlineData("biped", 1)]
    [InlineData("biped_rabbit", -1)]
    public void PointFeedbackAccountsForTheActualObjective(string rig, int facing)
    {
        var anim = Animator(rig);
        var terrain = SimTerrain.FromAscii(new string('X', 160), originTileY: 10);
        var pos = new Vector2(700, 10 * Chunk.TileSize - 24);
        var pin = new ExternalPin("arm_r_lower", pos + new Vector2(40 * facing, -15));
        var prior = CharacterAnimator.CaptureResidualBreakdown;
        try
        {
            CharacterAnimator.CaptureResidualBreakdown = true;
            anim.Update(new CharacterAnimSample(pos, new Vector2(25 * facing, 0), facing, true,
                "StandingState", "", Dt, chunks: terrain, pins: new[] { pin }));

            var work = anim.LastSolveWork;
            var points = anim.PointObservations.ToArray();
            Check(PointRole.Plant, nameof(PlantedContactsConstraint));
            Check(PointRole.Swing, nameof(SwingTargetConstraint));
            Check(PointRole.Pin, nameof(FixedPointConstraint));
            Assert.Equal(pin.Target, points.Single(p => p.Role == PointRole.Pin).Requested);
            Assert.Equal(work, anim.LastSolveWork);

            void Check(PointRole role, string block)
            {
                var point = Assert.Single(points, p => p.Role == role);
                Assert.Equal(anim.SolvedBoneTipWorld(point.Bone), point.Realized);
                Assert.Equal(point.Realized - point.Requested, point.Error);
                float cost = anim.LastResidualBreakdown.Single(b => b.Block == block).SumSq;
                Assert.InRange(MathF.Abs(Vector2.Dot(point.Stress, point.Error) - cost), 0, 1e-5f * (1 + cost));
                Assert.InRange(MathF.Abs(point.Cost - cost), 0, 1e-5f * (1 + cost));
                Assert.True(anim.TryGetJointObservation(point.Bone, out var joint));
                Assert.True(joint.Remaining >= -1e-5f);
            }
        }
        finally { CharacterAnimator.CaptureResidualBreakdown = prior; }
    }

    [Fact]
    public void AcceptedPinChangesBetweenTicksAndDisappearsOnFreePose()
    {
        var anim = Animator();
        var pos = new Vector2(150, 80);
        CharacterAnimSample Idle(ExternalPin[]? pins = null)
            => new(pos, Vector2.Zero, 1, true, "StandingState", "", Dt, pins: pins);
        var pin = new ExternalPin("arm_r_lower", pos + new Vector2(90, 0));
        Assert.True(anim.PointObservations.IsEmpty);
        anim.Update(Idle(new[] { pin }));
        var first = anim.PointObservations[0];
        Assert.True(first.Error.Length() > 1);
        Assert.True(first.Stress.X < 0);
        anim.Update(Idle(new[] { new ExternalPin(pin.Bone, pos) }));
        Assert.Equal(pos, anim.PointObservations[0].Requested);
        Assert.Equal(pin.Target, first.Requested);
        anim.Update(Idle());
        Assert.True(anim.PointObservations.IsEmpty);
        Assert.False(anim.TryGetJointObservation(first.Bone, out _));
    }

    [Fact]
    public void FreezeCopiesTargetsAndHonorsTheLogicalTerrainCount()
    {
        var skel = SkeletonExamples.Biped();
        var frame = new FrameInputs();
        var problem = new SolveProblem(skel);
        var plants = new List<ActiveContact> { new() { Bone = 0, Weight = .25f } };
        var surfaces = new[] { new SolverSurface(Vector2.Zero, -Vector2.UnitY, 0, 1),
                               new SolverSurface(Vector2.UnitY, Vector2.UnitX, 0, 2) };
        var sample = new CharacterAnimSample(default, default, 1, true, "", "", Dt,
            surfaces: surfaces, surfaceCount: 1);
        frame.Begin(skel, sample);
        frame.Swing(1, Vector2.UnitY);
        frame.Pin(2, Vector2.UnitX);
        frame.FreezeGeometry(problem, plants, false);
        frame.Clear();
        plants.Clear();
        surfaces[0] = default;
        Assert.Equal(.25f, Assert.Single(problem.Contacts).Weight);
        Assert.Equal((1, Vector2.UnitY), Assert.Single(problem.Swings));
        Assert.Equal((2, Vector2.UnitX), Assert.Single(problem.Pins));
        Assert.Equal(-Vector2.UnitY, Assert.Single(problem.Surfaces).Normal);
        Assert.Equal(1, problem.SurfaceBoneCount);
        Assert.Equal(0, problem.SurfaceBones[0]);
    }

    [Fact]
    public void GripRequestsAreAtomicAndExpireBeforeTheNextTick()
    {
        var skel = SkeletonExamples.Biped();
        var frame = new FrameInputs();
        var hang = new GripClip(skel, "grip:hang", VisualResource.LeftHand | VisualResource.RightHand);
        var reach = new GripClip(skel, "grip:reach", VisualResource.LeftHand, .45f, .85f);
        var hostPin = new ExternalPin("arm_r_lower", new Vector2(8, 3));
        var sample = new CharacterAnimSample(default, default, 1, false, "", "", Dt, pins: new[] { hostPin });
        frame.Begin(skel, sample, VisualResource.BodyPlacement);
        int two = hang.Propose(.5f, Vector2.Zero, frame);
        Assert.Equal(-1, reach.Propose(.44f, Vector2.Zero, frame));
        int one = reach.Propose(.45f, Vector2.Zero, frame);
        Assert.Equal(hostPin.Target, Assert.Single(frame.Pins).Target);   // nothing issued before selection
        frame.Resolve();
        Assert.False(frame.Selection.Admitted(two));    // the host holds the right hand
        Assert.True(frame.Selection.Admitted(one));     // and the failed pair left the other free
        Assert.Equal(2, frame.Pins.Count);

        frame.Clear();
        two = hang.Propose(.5f, Vector2.One, frame);
        frame.Resolve();
        Assert.True(frame.Selection.Admitted(two));
        Assert.Equal(2, frame.Pins.Count);
        frame.Clear();
        for (int i = 0; i < SolveProblem.MaxPins - 1; i++) frame.Pin(i, Vector2.Zero);
        two = hang.Propose(.5f, Vector2.One, frame);
        frame.Resolve();
        Assert.False(frame.Selection.Admitted(two));
        Assert.Equal(VisualResource.None, frame.Claimed);
        Assert.Equal(SolveProblem.MaxPins - 1, frame.Pins.Count);
    }

    [Fact]
    public void TraversalUsesTwoHandAndWindowedGripDefinitions()
    {
        var anim = Animator();
        void Tick(AnimTag tag, float time)
        {
            anim.Update(new CharacterAnimSample(new Vector2(50, 50), default, 1, false, "", "", Dt,
                movementProgress: time, hasGrip: true, gripTarget: new Vector2(62, 38), tag: tag));
        }
        Tick(AnimTag.LedgeGrab, 0);
        Assert.Equal(2, anim.PointObservations.Length);
        Tick(AnimTag.ArcJump, .5f);
        var hand = Assert.Single(anim.PointObservations.ToArray());
        Assert.Equal(PointRole.Pin, hand.Role);
        Assert.Equal(anim.Skeleton.IndexOf("arm_l_lower"), hand.Bone);
        Tick(AnimTag.ArcJump, .9f);
        Assert.True(anim.PointObservations.IsEmpty);
    }

    [Fact]
    public void OneMotionCanUseDifferentNamedMasksAndRetainThemWhileFading()
    {
        var rig = SkeletonExamples.Biped();
        var masks = Enum.GetValues<AnimRegion>().Select(region => BoneMask.Resolve(rig, region)).ToArray();
        var sampler = new ClipSampler(rig);
        var motion = new AnimationDocument { Region = AnimRegion.FullBody, OffRegionWeight = .25f };
        var layer = new PoseLayer(rig);
        int chest = rig.IndexOf("chest"), hip = rig.IndexOf("hip");
        layer.Update(new OverlayRequest("brace", motion, .2f, mask: AnimRegion.UpperBody), Dt, sampler, masks);
        Assert.Equal(layer.Weight, layer.BoneWeight[chest]);
        Assert.Equal(.25f * layer.Weight, layer.BoneWeight[hip]);
        layer.Update(new OverlayRequest("brace", motion, .3f, mask: AnimRegion.LowerBody), Dt, sampler, masks);
        Assert.Equal(AnimRegion.FullBody, motion.Region);
        float peak = layer.Weight;
        layer.Update(new OverlayRequest("brace", null, 0), Dt, sampler, masks);
        Assert.Null(layer.Clip);
        Assert.True(layer.Active && layer.Weight < peak);
        Assert.Equal(.25f * layer.Weight, layer.BoneWeight[chest]);
        Assert.Equal(layer.Weight, layer.BoneWeight[hip]);
        for (int i = 0; i < 60; i++) layer.Update(default, Dt, sampler, masks);
        Assert.False(layer.Active);
        Assert.Null(layer.Key);
    }

    [Fact]
    public void ReadingFeedbackDoesNotChangeTheNextSolve()
    {
        var observed = Animator();
        var control = Animator();
        var terrain = SimTerrain.FromAscii(new string('X', 160), originTileY: 10);
        int readings = 0;
        for (int i = 0; i < 120; i++)
        {
            float speed = i < 40 ? 25 : i < 80 ? 60 : 0;
            float x = 90 + (25 * Math.Min(40, i) + 60 * Math.Clamp(i - 40, 0, 40)) * Dt;
            var sample = new CharacterAnimSample(new Vector2(x, 10 * Chunk.TileSize - 24),
                new Vector2(speed, 0), 1, true, "StandingState", "", Dt, chunks: terrain);
            control.Update(sample);
            observed.Update(sample);
            readings += observed.PointObservations.Length;
            Assert.Equal(control.State.Phase, observed.State.Phase);
            Assert.Equal(control.VerticalOffset, observed.VerticalOffset);
            Assert.Equal(control.HorizontalOffset, observed.HorizontalOffset);
            Assert.Equal(control.Pose.Local, observed.Pose.Local);
        }
        Assert.True(readings > 60);
    }
}
