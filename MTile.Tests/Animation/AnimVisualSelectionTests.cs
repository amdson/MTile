using System;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests;

// Resource arbitration between visual candidates (Plans/ANIMATION_PROCEDURAL_CLIPS.md §5).
public class AnimVisualSelectionTests
{
    private const float Dt = Simulation.FixedDt;
    private const VisualResource Left = VisualResource.LeftHand, Right = VisualResource.RightHand;

    private static CharacterAnimator Animator(string rig)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "MTile.sln"))) d = d.Parent;
        var docs = AnimationStore.LoadAll(Path.Combine(d!.FullName, "SkeletonStates", rig));
        return new CharacterAnimator(SkeletonExamples.Load(rig), Game1.SkeletonScale, docs);
    }

    [Fact]
    public void AdmissionIgnoresTheOrderCandidatesWereProposedIn()
    {
        (string Key, int Priority, VisualResource Claims, bool Optional)[] bids =
        {
            ("two-hand", VisualPriority.Action, Left | Right, false),
            ("climb", VisualPriority.Traversal, Left, false),
            ("wave", VisualPriority.Ambient, Right, false),
            ("aim", VisualPriority.Traversal + 50, Right, true),   // optional loses to any mandatory claim
            ("b-tie", VisualPriority.Ambient, VisualResource.FootSupportPlan, false),
            ("a-tie", VisualPriority.Ambient, VisualResource.FootSupportPlan, false),
        };
        string expected = null;
        var order = Enumerable.Range(0, bids.Length).ToArray();
        var rng = new Random(7);
        for (int trial = 0; trial < 40; trial++)
        {
            var frame = new FrameInputs();   // fresh: no incumbents
            var handles = new int[bids.Length];
            foreach (int i in order)
                handles[i] = frame.Selection.Propose(bids[i].Key, bids[i].Priority, bids[i].Claims, bids[i].Optional);
            frame.Resolve();
            string won = string.Join(",", bids.Where((_, i) => frame.Selection.Admitted(handles[i])).Select(b => b.Key));
            expected ??= won;
            Assert.Equal(expected, won);
            rng.Shuffle(order);
        }
        // The climb takes the left hand, so the pair fails whole and the wave still gets the right.
        Assert.Equal("climb,wave,a-tie", expected);
    }

    [Fact]
    public void AnIncumbentKeepsATiedResourceAndItsGeneration()
    {
        var frame = new FrameInputs();
        int Bid(string key, bool restart = false)
            => frame.Selection.Propose(key, VisualPriority.Action, Right, restart: restart);

        frame.Clear();
        int z = Bid("z");
        frame.Resolve();
        Assert.True(frame.Selection.Admitted(z));
        int first = frame.Selection.Generation("z");
        Assert.NotEqual(0, first);

        frame.Clear();
        Assert.Equal(first, frame.Selection.Generation("z"));   // readable before this tick resolves
        int a = Bid("a");
        z = Bid("z");
        frame.Resolve();
        Assert.True(frame.Selection.Admitted(z));     // "a" sorts first but "z" holds the hand
        Assert.False(frame.Selection.Admitted(a));
        Assert.Equal(first, frame.Selection.Generation("z"));
        Assert.Equal(0, frame.Selection.Generation("a"));

        frame.Clear();
        z = Bid("z", restart: true);                   // same key, new activation
        frame.Resolve();
        int second = frame.Selection.Generation("z");
        Assert.True(frame.Selection.Admitted(z));
        Assert.NotEqual(first, second);

        frame.Clear();                                 // a tick without the behaviour
        frame.Resolve();
        frame.Clear();
        a = Bid("a");
        z = Bid("z");
        frame.Resolve();
        Assert.True(frame.Selection.Admitted(a));     // no incumbent: ordinal key decides
        Assert.False(frame.Selection.Admitted(z));
    }

    [Fact]
    public void ADeclinedCandidateIssuesNoTargets_AndAProposalCannotRepeatOrArriveLate()
    {
        var frame = new FrameInputs();
        int strong = frame.Selection.Propose("strong", VisualPriority.Traversal, Left);
        frame.Selection.Position(strong, 3, Vector2.UnitX);
        int weak = frame.Selection.Propose("weak", VisualPriority.Action, Left | Right);
        frame.Selection.Position(weak, 3, Vector2.UnitY);
        frame.Selection.Position(weak, 4, Vector2.UnitY);
        Assert.Throws<InvalidOperationException>(() => frame.Selection.Propose("weak", VisualPriority.Action, Right));
        Assert.Empty(frame.Pins);
        frame.Resolve();
        Assert.Equal((3, Vector2.UnitX), Assert.Single(frame.Pins));
        Assert.Equal(Left, frame.Claimed);
        Assert.Throws<InvalidOperationException>(() => frame.Selection.Propose("late", VisualPriority.Action, Right));
    }

    // A grip is mandatory and aiming is an optional grant on the same hands. The gesture keeps
    // painting when it loses them; it stops directing the arm, and gets it back afterwards.
    [Theory]
    [InlineData("biped")]
    [InlineData("biped_rabbit")]
    public void AnAimedActionYieldsItsHandsToAGripAndReacquiresThem(string rig)
    {
        var anim = Animator(rig);
        var body = new Vector2(50, 50);
        float actionTime = 0;
        void Tick(AnimTag tag, float progress, bool grip, ExternalPin[] pins = null)
        {
            actionTime += Dt;
            anim.Update(new CharacterAnimSample(body, default, 1, false, "", "GuardAction", Dt,
                actionTime: actionTime, movementProgress: progress, pins: pins, hasGrip: grip,
                gripTarget: body + new Vector2(12, -12), hasAim: true, aimDir: new Vector2(1, -.2f), tag: tag));
        }
        int Pins() => anim.PointObservations.ToArray().Count(p => p.Role == PointRole.Pin);

        // Free air: the guard aims its (left) arm.
        for (int i = 0; i < 6; i++) Tick(AnimTag.None, 0, grip: false);
        Assert.True(anim.AimActive);
        Assert.True(anim.State.ActionWeight > .5f);
        Assert.Equal(0, Pins());

        // Vault before the grab window: no grip yet, still aiming.
        Tick(AnimTag.ArcJump, .3f, grip: true);
        Assert.True(anim.AimActive);
        Assert.Equal(0, Pins());

        // Inside the window the left hand belongs to the corner. One pin, no aim, pose still painted.
        Tick(AnimTag.ArcJump, .5f, grip: true);
        Assert.False(anim.AimActive);
        Assert.Equal(1, Pins());
        Assert.True(anim.State.ActionWeight > .5f);
        int held = anim.GrantGeneration("grip:ArcJump");
        Assert.NotEqual(0, held);
        Tick(AnimTag.ArcJump, .6f, grip: true);
        Assert.Equal(held, anim.GrantGeneration("grip:ArcJump"));

        // A host pin interrupts the grip for a tick. It is declined whole, then admitted as a new activation.
        var host = new[] { new ExternalPin("arm_l_lower", body + new Vector2(5, -20)) };
        Tick(AnimTag.ArcJump, .65f, grip: true, pins: host);
        Assert.Equal(1, Pins());
        Assert.Equal(host[0].Target, anim.PointObservations.ToArray().Single(p => p.Role == PointRole.Pin).Requested);
        Assert.Equal(0, anim.GrantGeneration("grip:ArcJump"));
        Assert.False(anim.AimActive);
        Tick(AnimTag.ArcJump, .7f, grip: true);
        Assert.Equal(1, Pins());
        Assert.NotEqual(0, anim.GrantGeneration("grip:ArcJump"));
        Assert.NotEqual(held, anim.GrantGeneration("grip:ArcJump"));

        // Past the window the hand is free again and the same action resumes aiming.
        Tick(AnimTag.ArcJump, .9f, grip: true);
        Assert.True(anim.AimActive);
        Assert.Equal(0, Pins());

        // A two-hand hang takes both; leaving it returns the aim.
        Tick(AnimTag.LedgeGrab, 0, grip: true);
        Assert.False(anim.AimActive);
        Assert.Equal(2, Pins());
        Tick(AnimTag.None, 0, grip: false);
        Assert.True(anim.AimActive);
        Assert.Equal(0, Pins());
    }

    // A two-armed hold measures both arms from the chest, so each arm is its own grant.
    // The vault takes the left hand; the right keeps aiming.
    [Theory]
    [InlineData("biped")]
    [InlineData("biped_rabbit")]
    public void ATwoArmedAimKeepsTheArmAGripDidNotTake(string rig)
    {
        var anim = Animator(rig);
        var body = new Vector2(50, 50);
        int left = anim.Skeleton.IndexOf("arm_l_lower"), right = anim.Skeleton.IndexOf("arm_r_lower");
        float actionTime = 0;
        void Tick(AnimTag tag, float progress, bool grip)
        {
            actionTime += Dt;
            anim.Update(new CharacterAnimSample(body, default, 1, false, "", "GrabAction", Dt,
                actionTime: actionTime, movementProgress: progress, hasGrip: grip,
                gripTarget: body + new Vector2(12, -12), hasAim: true, aimDir: new Vector2(1, -.2f),
                tag: tag, actionVariant: "Hold"));
        }

        for (int i = 0; i < 4; i++) Tick(AnimTag.None, 0, grip: false);
        Assert.True(anim.AimActive);
        Assert.Equal((right, left), (anim.GrantedAimBones.To, anim.GrantedAimBones.To2));

        Tick(AnimTag.ArcJump, .5f, grip: true);
        Assert.True(anim.AimActive);
        Assert.Equal((right, -1), (anim.GrantedAimBones.To, anim.GrantedAimBones.To2));
        Assert.True(anim.MaxJacobianError() < .05f);

        Tick(AnimTag.LedgeGrab, 0, grip: true);
        Assert.False(anim.AimActive);

        Tick(AnimTag.ArcJump, .9f, grip: true);
        Assert.True(anim.AimActive);
        Assert.Equal((right, left), (anim.GrantedAimBones.To, anim.GrantedAimBones.To2));
    }
}
