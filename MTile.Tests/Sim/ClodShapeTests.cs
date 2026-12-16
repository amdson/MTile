using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Sim;

public class ClodShapeTests
{
    [Fact]
    public void Build_DifferentSourceClusters_ProduceDistinctFairlyCircularShapes()
    {
        var horiz = ClodShape.Build(new[] { (0, 0), (1, 0), (2, 0), (3, 0) });
        var vert  = ClodShape.Build(new[] { (0, 0), (0, 1), (0, 2), (0, 3) });
        var lShp  = ClodShape.Build(new[] { (0, 0), (0, 1), (0, 2), (1, 2), (2, 2) });
        var sq2x2 = ClodShape.Build(new[] { (0, 0), (1, 0), (0, 1), (1, 1) });
        var one   = ClodShape.Build(new[] { (0, 0) });

        Assert.False(horiz.IsEmpty);
        Assert.NotEqual(horiz, vert);
        Assert.NotEqual(horiz, lShp);
        Assert.NotEqual(lShp, sq2x2);
        Assert.NotEqual(one, lShp);

        foreach (var m in new[] { horiz, vert, lShp, sq2x2, one })
        {
            Assert.InRange(m.PopCount(), 50, 100);
            var poly = ClodShape.BuildCollisionPolygon(in m, 10f);
            Assert.InRange(poly.VertexCount, 4, 12);
            var (w, h) = Extents(poly);
            float aspect = MathF.Max(w, h) / MathF.Max(1e-3f, MathF.Min(w, h));
            Assert.True(aspect <= 1.50f, $"clod shape aspect {aspect:0.00} is too elongated");
        }
    }

    [Fact]
    public void CollisionPolygon_ReflectsSourceOrientation()
    {
        var horiz = ClodShape.Build(new[] { (0, 0), (1, 0), (2, 0), (3, 0) });
        var vert  = ClodShape.Build(new[] { (0, 0), (0, 1), (0, 2), (0, 3) });

        var (hW, hH) = Extents(ClodShape.BuildCollisionPolygon(in horiz, 10f));
        var (vW, vH) = Extents(ClodShape.BuildCollisionPolygon(in vert,  10f));

        Assert.True(hW > hH, $"horizontal clod should be wider than tall ({hW:0.0} vs {hH:0.0})");
        Assert.True(vH > vW, $"vertical clod should be taller than wide ({vH:0.0} vs {vW:0.0})");
    }

    private static (float W, float H) Extents(Polygon poly)
    {
        float minX = float.MaxValue, maxX = float.MinValue;
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < poly.VertexCount; i++)
        {
            var v = poly.LocalVertex(i);
            if (v.X < minX) minX = v.X;
            if (v.X > maxX) maxX = v.X;
            if (v.Y < minY) minY = v.Y;
            if (v.Y > maxY) maxY = v.Y;
        }
        return (maxX - minX, maxY - minY);
    }

    [Fact]
    public void LobbedAreaProjectile_SnapshotsAndRestoresShapeMaskAndSpin()
    {
        var mask = ClodShape.Build(new[] { (0, 0), (0, 1), (0, 2), (1, 2), (2, 2) });
        var terrain = SimTerrain.FromAscii("OOOOOOOOOO\nXXXXXXXXXX", originTileX: 0, originTileY: 10);
        var sim = new Simulation(terrain, new Vector2(40f, 80f), _ => { });
        var ball = LobbedAreaProjectile.MakeAutoThrown(
            new Vector2(50f, 50f), new Vector2(180f, -90f), 5, TileType.Dirt, 1, Faction.Player1, shape: mask);
        sim.SpawnEntity(ball);
        sim.Step(new PlayerInput());

        Assert.NotEqual(0f, ball.SpinAngle);
        float savedSpin = ball.SpinAngle;
        var snap = sim.Snapshot();

        sim.Step(new PlayerInput());
        sim.Step(new PlayerInput());
        sim.Restore(snap);

        LobbedAreaProjectile restored = null;
        foreach (var e in sim.Entities)
            if (e is LobbedAreaProjectile b) restored = b;
        Assert.NotNull(restored);
        Assert.Equal(mask, restored.ShapeMask);
        Assert.Equal(savedSpin, restored.SpinAngle);
    }
}
