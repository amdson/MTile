using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Drawing;

public class TileFractureTests
{
    [Fact]
    public void FragmentsCoverTileAndShareTheMainCrackEdges()
    {
        foreach (var pattern in TileFracture.Patterns)
        {
            Assert.Equal(6, pattern.Pieces.Length);
            float area = 0;
            foreach (var piece in pattern.Pieces)
            {
                var pts = piece.Triangles;
                foreach (var vertex in pts)
                {
                    Assert.InRange(vertex.X, 0, 100);
                    Assert.InRange(vertex.Y, 0, 100);
                }
                for (int i = 0; i < pts.Length; i += 3)
                {
                    float cross = TileFracture.Cross(pts[i + 1] - pts[i], pts[i + 2] - pts[i]);
                    Assert.True(cross > 0);
                    area += cross * .5f;
                }
            }
            Assert.InRange(area, 9999.98f, 10000.02f);
            for (int i = 0; i < 5; i++)
            {
                var path = pattern.Branches[i].Points;
                for (int j = 1; j < path.Length; j++)
                {
                    int owners = 0;
                    foreach (var piece in pattern.Pieces)
                        if (Array.IndexOf(piece.Triangles, path[j - 1]) >= 0 && Array.IndexOf(piece.Triangles, path[j]) >= 0)
                            owners++;
                    Assert.Equal(2, owners);
                }
            }
        }
    }

    [Fact]
    public void DecayReplacesTheSolidFillOnlyDuringSeparation()
    {
        var map = AsciiTerrain.FromAscii(".....\n.....\n.....\n.....\nXXXXX\n");
        map.RotOverlay.Add(2, 4);
        Assert.NotNull(map.TryRequestTile(2, 3, TileType.Stone, owner: BlockOwnership.Player1));
        for (int i = 0; i < map.RotOverlay.DecayFrames; i++)
        {
            Assert.Equal(i >= 28, CellOverlayRenderer.Splitting(map, 2, 3));
            Assert.False(CellOverlayRenderer.Splitting(map, 2, 4));
            map.TickSprouts(Simulation.FixedDt);
        }
        Assert.False(CellOverlayRenderer.Splitting(map, 2, 3));
    }

    [Theory]
    [InlineData(0, 1, BlockEaterInfection.FromBelow)]
    [InlineData(0, -1, BlockEaterInfection.FromAbove)]
    [InlineData(1, 0, BlockEaterInfection.FromRight)]
    [InlineData(-1, 0, BlockEaterInfection.FromLeft)]
    public void CrackAndBarbsStartOnSupportingFace(int dx, int dy, byte face)
    {
        var map = AsciiTerrain.FromAscii(".....\n.....\n.....\n.....\nXXXXX\n");
        map.EditorSetCell(2 + dx, 2 + dy, TileState.Solid, TileType.Dirt);
        map.RotOverlay.Add(2 + dx, 2 + dy);
        Assert.Equal(face, CellOverlayRenderer.Contact(map, 2, 2));
        Assert.Equal(face, ThornRenderer.Support(map, 2, 2));
        var tile = new OverlayTile(2, 2, face);
        var start = tile.World(tile.Pattern.Branches[0].Points[0]);
        var normal = new Vector2(dx, dy);
        Assert.Equal(Chunk.TileSize * .5f, Vector2.Dot(start - tile.Center, normal), 4);
        Assert.Equal(tile.Center + normal * (Chunk.TileSize * .5f), tile.World(50, 100));
    }
}
