using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;
using MTile.Tests.Sim;

namespace MTile.Tests.Drawing;

// The Zeus boss's code-built statue (Drawing/ZeusArt), and the BlueprintEnemy →
// IEnemySpriteSync pass-through that feeds it the running action.
public class ZeusArtTests
{
    private static int Build(int pose, int prev, float blend, float progress, float time, int facing,
                             Vector2 center, Vector2[] verts, Color[] colors)
    {
        // Aim swings around the whole facing half-plane as progress runs, incl. straight up/down.
        float a = (progress - 0.5f) * MathF.PI;
        var s = new ZeusArtState
        {
            Pose = (ZeusArtPose)pose, PrevPose = (ZeusArtPose)prev, Blend = blend,
            Progress = progress, Time = time, Facing = facing,
            Aim = new Vector2(facing * MathF.Cos(a), MathF.Sin(a)), Flash = progress * 0.5f,
        };
        return ZeusArt.Build(in s, center, verts, colors);
    }

    private static readonly int Poses = Enum.GetValues(typeof(ZeusArtPose)).Length;

    [Fact]
    public void Build_EveryPoseAndBlend_IsFiniteBoundedAndSolid()
        => BossArtCheck.Sweep(Build, Poses, ZeusArt.MaxTriangles, bound: 40f, minSolid: 60);

    [Fact]
    public void Build_IsDeterministic()
        => BossArtCheck.Deterministic(Build, (int)ZeusArtPose.SweepRake, (int)ZeusArtPose.SweepCharge, ZeusArt.MaxTriangles);

    [Fact]
    public void Build_SurvivesNonFiniteState()
        => BossArtCheck.Hostile(Build, ZeusArt.MaxTriangles);

    // A real Zeus in a real Simulation, with the player in the open: every rendered
    // frame the sprite's pose must follow the action the FSM is running.
    [Fact]
    public void Sprite_FollowsTheRunningAction()
    {
        const int TS = Chunk.TileSize;
        var rows = new List<string>();
        for (int r = 0; r < 7; r++) rows.Add(new string('.', 40));
        rows.Add(new string('X', 40)); rows.Add(new string('X', 40));
        var map = SimTerrain.FromAscii(string.Join('\n', rows), originTileX: 0, originTileY: 0);
        var sim = new Simulation(map, new Vector2(20 * TS + 8f, 6 * TS + 4f),
            g => g.SpawnEntity(EnemyFactory.Create(EntityKind.Zeus, new Vector2(2 * TS + 8f, 5 * TS + 8f))));
        EnemyEntity zeus = null;
        foreach (var e in sim.Entities) if (e is EnemyEntity en && en.Kind == EntityKind.Zeus) zeus = en;
        Assert.NotNull(zeus);
        var sprite = Assert.IsType<ZeusSprite>(zeus.Sprite);

        var seen = new HashSet<ZeusArtPose>();
        for (int f = 0; f < 900; f++)
        {
            sim.Step(default);
            zeus.SyncSprite();
            sprite.Update(Simulation.FixedDt);
            seen.Add(sprite.Pose);
            ref readonly var v = ref zeus.CurrentActionVars;
            float t = zeus.CurrentActionTime;
            if (zeus.CurrentActionIndex == ZeusEnemy.Bolt && t < v.WindupDuration)
                Assert.Equal(ZeusArtPose.BoltCharge, sprite.Pose);
            if (zeus.CurrentActionIndex < 0)
                Assert.Equal(ZeusArtPose.Idle, sprite.Pose);
            Assert.Equal(zeus.Body.Position, sprite.Position);
        }
        Assert.Contains(ZeusArtPose.BoltCharge, seen);
        Assert.True(seen.Count >= 3, $"only saw {string.Join(",", seen)}");
    }
}
