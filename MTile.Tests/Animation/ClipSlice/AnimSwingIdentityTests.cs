using Microsoft.Xna.Framework;
using Xunit.Abstractions;
using static MTile.Tests.ClipSlice.AnimClipSliceTests;

namespace MTile.Tests.ClipSlice;

// Swing readings are gated by observation identity. Each test walks a Terrain observer
// with the obstacle plane pressed against the swinging toe, so a reading is pending at
// the moment of a discontinuity, then asserts that the reading was dropped, not applied.
public class AnimSwingIdentityTests(ITestOutputHelper log)
{
    private const float Scale = Game1.SkeletonScale;

    private sealed class Walk
    {
        public readonly Runner R;
        private readonly CharacterAnimator _control;   // no hook; places the plane
        private readonly ChunkMap _terrain = Terrain();
        public Vector2 Pos = new(700, Floor - 2 * PlayerCharacter.Radius);
        public Vector2 Vel = new(25, 0);
        public bool Grounded = true;
        public string State = "StandingState";
        public int Ticks;

        public Walk(string rig)
        {
            var skel = SkeletonExamples.Load(rig);
            var docs = Load(rig);
            R = new Runner(skel, docs, Response.Terrain);
            _control = new CharacterAnimator(skel, Scale, docs);
        }

        public SwingFeedback F => R.Feedback;
        public int Activation => R.Anim.Gait.Activation;
        public int Epoch => R.Anim.ObservationEpoch;

        public void Step(float dt = Dt, bool plane = false)
        {
            Pos += Vel * dt;
            var s = new CharacterAnimSample(Pos, Vel, 1, Grounded, State, "", dt, chunks: _terrain);
            _control.Update(s);
            SolverSurface[]? surfaces = null;
            if (plane)
            {
                var planner = _control.Planner;
                foreach (var f in planner.Plans.AsSpan(0, planner.FeetCount))
                    if (f.State == FootPlanState.Swing && f.SwingU > .1f && f.SwingU < .6f)
                    {
                        surfaces = new[] { new SolverSurface(f.Target + new Vector2(9, 0), Vector2.UnitX, 0, 1 << f.Bone) };
                        break;
                    }
            }
            R.Update(new CharacterAnimSample(Pos, Vel, 1, Grounded, State, "", dt, surfaces: surfaces, chunks: _terrain));
            Ticks++;
        }

        // Settle, then press the plane until a reading is pending. Readings on continuous
        // ticks are applied, never discarded.
        public void UntilPending()
        {
            for (int t = 0; t < 60; t++) Step();
            for (int t = 0; t < 240 && !(F.HasPending && F.Applied > 0); t++) Step(plane: true);
            Assert.Equal(AnimClip.Walk, R.Anim.State.Clip);
            Assert.True(F.Readings > 0 && F.Applied > 0 && F.HasPending,
                $"readings={F.Readings} applied={F.Applied} pending={F.HasPending}");
            Assert.Equal(0, F.Discarded);
        }
    }

    private void Dropped(Walk w, int applied, string what)
    {
        log.WriteLine($"{what}: readings={w.F.Readings} applied={w.F.Applied} discarded={w.F.Discarded} " +
                      $"activation={w.Activation} epoch={w.Epoch} clip={w.R.Anim.State.Clip}");
        Assert.Equal(1, w.F.Discarded);
        Assert.Equal(applied, w.F.Applied);
    }

    // 1. A Walk -> Run handoff mid-swing: the gait's generation changes.
    [Theory]
    [InlineData("biped")]
    [InlineData("biped_rabbit")]
    public void RunHandoffDropsThePendingWalkReading(string rig)
    {
        var w = new Walk(rig);
        w.UntilPending();
        int applied = w.F.Applied, activation = w.Activation, epoch = w.Epoch;
        w.Vel = new Vector2(120, 0);
        w.Step();
        Assert.Equal(AnimClip.Run, w.R.Anim.State.Clip);
        Assert.NotEqual(activation, w.Activation);
        Assert.Equal(epoch, w.Epoch);
        Dropped(w, applied, $"{rig} walk->run");
    }

    // 2. A teleport and a long frame mid-swing: the epoch changes, the gait's own
    //    identity (same clip, no loop-back) does not.
    [Theory]
    [InlineData("biped", false)]
    [InlineData("biped_rabbit", false)]
    [InlineData("biped", true)]
    [InlineData("biped_rabbit", true)]
    public void TeleportAndLongFrameDropThePendingReading(string rig, bool longFrame)
    {
        var w = new Walk(rig);
        w.UntilPending();
        int applied = w.F.Applied, activation = w.Activation, epoch = w.Epoch;
        if (longFrame) w.Step(dt: .1f);
        else { w.Pos.X += 400; w.Step(); }
        Assert.Equal(AnimClip.Walk, w.R.Anim.State.Clip);
        Assert.Equal(activation, w.Activation);
        Assert.Equal(epoch + 1, w.Epoch);
        Dropped(w, applied, $"{rig} {(longFrame ? "long frame" : "teleport")}");
    }

    // 3. A new revision of the same request (a replan, or the foot's next swing). In the
    //    production order a replan cannot strand a reading: the hook consumes it before this
    //    tick's planner update, and a replan tick is itself not measured (Replan != None).
    //    So the gate is shown by relabelling the pending reading with this foot's real
    //    previous-swing id: same generation and epoch, older revision.
    [Theory]
    [InlineData("biped")]
    [InlineData("biped_rabbit")]
    public void OlderRevisionOfTheSameFootIsDropped(string rig)
    {
        var w = new Walk(rig);
        for (int t = 0; t < 60; t++) w.Step();
        var seen = new Dictionary<int, ObservationId>();     // bone -> first id this activation
        ObservationId older = default;
        for (int t = 0; t < 400 && older.Source == null; t++)
        {
            w.Step(plane: true);
            var planner = w.R.Anim.Planner;
            foreach (var f in planner.Plans.AsSpan(0, planner.FeetCount))
                if (f.State == FootPlanState.Swing)
                    seen.TryAdd(f.Bone, w.R.Anim.GaitRequestId(f.Bone, swing: true));
            if (w.F.HasPending && seen.TryGetValue(w.F.PendingBone, out var first) &&
                first.Revision != w.F.PendingId.Revision && first.Generation == w.F.PendingId.Generation &&
                first.Epoch == w.F.PendingId.Epoch)
                older = first;
        }
        Assert.NotNull(older.Source);
        Assert.True(w.F.PendingId.Continues(w.R.Anim.GaitRequestId(w.F.PendingBone, swing: true)));
        Assert.Equal(0, w.F.Discarded);
        int applied = w.F.Applied;
        w.F.PendingId = older;
        w.Step();
        Assert.Equal(AnimClip.Walk, w.R.Anim.State.Clip);
        Dropped(w, applied, $"{rig} older revision {older.Revision}");
    }

    // With the phase servo off, readings are still taken but never applied.
    [Fact]
    public void PhaseServoOffAppliesNoReading()
    {
        var w = new Walk("biped");
        w.UntilPending();
        int applied = w.F.Applied, readings = w.F.Readings;
        bool prev = AnimSolverConfig.Current.PhaseServoEnabled;
        AnimSolverConfig.Current.PhaseServoEnabled = false;
        try
        {
            for (int t = 0; t < 30; t++) w.Step(plane: true);
        }
        finally { AnimSolverConfig.Current.PhaseServoEnabled = prev; }
        Assert.True(w.F.Readings > readings);
        Assert.Equal(applied, w.F.Applied);
        Assert.Equal(0, w.F.Discarded);
    }

    // 4. Leaving the ground mid-swing suspends the gait: the reading stays pending through
    //    the flight, untouched, and landing back into Walk is a new activation that drops it.
    [Theory]
    [InlineData("biped")]
    [InlineData("biped_rabbit")]
    public void JumpAndLandDropsThePendingReading(string rig)
    {
        var w = new Walk(rig);
        w.UntilPending();
        int applied = w.F.Applied, activation = w.Activation;
        w.Grounded = false;
        w.State = "JumpingState";
        float ground = w.Pos.Y;
        w.Vel = new Vector2(25, -150);
        int air = 0;
        while (air == 0 || w.Pos.Y < ground)
        {
            w.Step();
            air++;
            Assert.NotEqual(AnimClip.Walk, w.R.Anim.State.Clip);
            Assert.True(w.F.HasPending, $"flight tick {air}: reading consumed while the gait was suspended");
            Assert.Equal(0, w.F.Discarded);
            w.Vel.Y += 600 * Dt;
            if (w.Vel.Y > 0) w.State = "FallingState";
        }
        w.Pos.Y = ground;
        w.Vel = new Vector2(25, 0);
        w.Grounded = true;
        w.State = "StandingState";
        for (int t = 0; t < 30 && w.F.Discarded == 0; t++) w.Step();
        Assert.Equal(AnimClip.Walk, w.R.Anim.State.Clip);
        Assert.NotEqual(activation, w.Activation);
        log.WriteLine($"{rig}: {air} flight ticks");
        Dropped(w, applied, $"{rig} jump+land");
    }
}
