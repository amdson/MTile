using System;
using Microsoft.Xna.Framework;
using MTile;
using Xunit;

namespace MTile.Tests;

// Drawing the -1 / +1 block layers (Plans/TODO_GROUP_D_PLAN.md §2.7, phase 3b), the parts
// that need no graphics device: same-layer contour flags, the canopy shade in the light
// field and its separation from the back wall's input, and layer fill alpha.
public class TerrainLayerRenderTests
{
    private const int L = ChunkRenderer.EdgeLeft, T = ChunkRenderer.EdgeTop, R = ChunkRenderer.EdgeRight, B = ChunkRenderer.EdgeBottom;

    private static TerrainLightField Light(ChunkMap m, int minX = 0, int minY = 0, int maxX = 47, int maxY = 47)
    {
        var f = new TerrainLightField();
        f.Update(m, minX, minY, maxX, maxY);
        return f;
    }

    // A loaded chunk with nothing in it.
    private static void LoadEmpty(ChunkMap m, int gtx, int gty)
    {
        m.EditorSetCell(gtx, gty, TileState.Solid, TileType.Dirt);
        m.EditorSetCell(gtx, gty, TileState.Empty, TileType.Dirt);
    }

    [Fact]
    public void EdgeFlags_CountOnlySameLayerNeighbours()
    {
        var m = new ChunkMap();
        for (int y = 5; y <= 8; y++) m.EditorSetCell(5, y, TileState.Solid, TileType.Wood);   // trunk, -1
        m.EditorSetCell(6, 6, TileState.Solid, TileType.Dirt);     // z = 0 beside it
        m.EditorSetCell(4, 6, TileState.Solid, TileType.Leaves);   // +1 beside it
        m.EditorSetCell(5, 6, TileState.Solid, TileType.Leaves);   // +1 in the trunk's cell
        var f = Light(m);

        // Dirt on one side and a leaf on the other are other layers: both sides outlined.
        Assert.Equal(L | R, ChunkRenderer.LayerEdgeFlags(f, 5, 6, TileZLayer.Background));
        Assert.Equal(L | T | R, ChunkRenderer.LayerEdgeFlags(f, 5, 5, TileZLayer.Background));
        Assert.Equal(T | B | L, ChunkRenderer.LayerEdgeFlags(f, 4, 6, TileZLayer.Foreground));
        // Two leaves side by side join; the trunk behind them does not.
        Assert.Equal(T | B | R, ChunkRenderer.LayerEdgeFlags(f, 5, 6, TileZLayer.Foreground));
        // A cell with no block on the layer has every neighbour open on it.
        Assert.False(f.IsLayerSolid(6, 6, TileZLayer.Background));
        Assert.True(f.IsLayerSolid(5, 7, TileZLayer.Background));
        Assert.False(f.IsLayerSolid(5, 7, TileZLayer.Foreground));
    }

    [Fact]
    public void EdgeFlags_JoinAcrossChunkBorders()
    {
        var m = new ChunkMap();
        m.EditorSetCell(15, 3, TileState.Solid, TileType.Leaves);   // chunk (0, 0)
        m.EditorSetCell(16, 3, TileState.Solid, TileType.Leaves);   // chunk (1, 0)
        m.EditorSetCell(20, 15, TileState.Solid, TileType.Wood);    // chunk (1, 0)
        m.EditorSetCell(20, 16, TileState.Solid, TileType.Wood);    // chunk (1, 1)
        var f = Light(m);
        Assert.Equal(0, ChunkRenderer.LayerEdgeFlags(f, 15, 3, TileZLayer.Foreground) & R);
        Assert.Equal(0, ChunkRenderer.LayerEdgeFlags(f, 16, 3, TileZLayer.Foreground) & L);
        Assert.Equal(0, ChunkRenderer.LayerEdgeFlags(f, 20, 15, TileZLayer.Background) & B);
        Assert.Equal(0, ChunkRenderer.LayerEdgeFlags(f, 20, 16, TileZLayer.Background) & T);
    }

    [Fact]
    public void EdgeFlags_UnloadedChunkIsNotOutlined_LoadedEmptyChunkIs()
    {
        var m = new ChunkMap();
        m.EditorSetCell(15, 3, TileState.Solid, TileType.Leaves);   // chunk (0, 0); (1, 0) unloaded
        m.EditorSetCell(3, 15, TileState.Solid, TileType.Wood);     // chunk (0, 0); (0, 1) loaded, empty
        LoadEmpty(m, 3, 16);
        var f = Light(m);
        Assert.Equal(0, ChunkRenderer.LayerEdgeFlags(f, 15, 3, TileZLayer.Foreground) & R);
        Assert.NotEqual(0, ChunkRenderer.LayerEdgeFlags(f, 3, 15, TileZLayer.Background) & B);
    }

    [Fact]
    public void ChunkLayerFlags_MarkOnlyChunksHoldingThatLayer()
    {
        var m = new ChunkMap();
        m.EditorSetCell(3, 3, TileState.Solid, TileType.Leaves);   // chunk (0, 0): +1 only
        m.EditorSetCell(20, 3, TileState.Solid, TileType.Dirt);    // chunk (1, 0): z = 0 only
        var f = Light(m);
        Assert.True(f.AnyLayer(TerrainLightField.LayerFront));
        Assert.False(f.AnyLayer(TerrainLightField.LayerBack));
        Assert.True(f.ChunkHasLayer(new Point(0, 0), TerrainLightField.LayerFront));
        Assert.False(f.ChunkHasLayer(new Point(0, 0), TerrainLightField.LayerBack));
        Assert.False(f.ChunkHasLayer(new Point(1, 0), TerrainLightField.LayerFront));
        Assert.False(f.ChunkHasLayer(new Point(40, 40), TerrainLightField.LayerFront));   // outside the window
    }

    // A flat dirt floor at y = 30 across x 0..47, open sky above.
    private static ChunkMap Floor()
    {
        var m = new ChunkMap();
        for (int x = 0; x < 48; x++)
            for (int y = 30; y < 34; y++)
                m.EditorSetCell(x, y, TileState.Solid, TileType.Dirt);
        return m;
    }

    [Fact]
    public void Canopy_ShadesTheGroundBelow_TrunkAlmostNot()
    {
        var bare = Light(Floor());

        var leafy = Floor();
        for (int x = 10; x < 30; x++)
            for (int y = 12; y < 16; y++)
                leafy.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
        // A tall, wide trunk (wide so the sideways blur does not hide its shade).
        var trunk = Floor();
        for (int x = 18; x <= 22; x++)
            for (int y = 2; y < 30; y++)
                trunk.EditorSetCell(x, y, TileState.Solid, TileType.Wood);

        float b = bare.ShadeAt(20, 30), l = Light(leafy).ShadeAt(20, 30), t = Light(trunk).ShadeAt(20, 30);
        Assert.True(l < b, $"leaf shade {l} vs bare {b}");
        Assert.True(t <= b);
        Assert.True(b - t < (b - l) / 3f, $"trunk drop {b - t} vs leaf drop {b - l}");
        // Ground well away from the crown is untouched.
        Assert.Equal(bare.ShadeAt(45, 30), Light(leafy).ShadeAt(45, 30));
        // Below the first z = 0 block the shade ends.
        Assert.Equal(bare.ShadeAt(20, 32), Light(leafy).ShadeAt(20, 32));
    }

    [Fact]
    public void Canopy_ThickCrownNeverDarkensTheBackWallInput()
    {
        var bare = Floor();
        var thick = Floor();
        // 26 cells of leaves, starting above the window so the scan above counts too.
        for (int x = 5; x < 40; x++)
            for (int y = -20; y < 26; y++)
            {
                thick.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
                // Same chunks loaded in both maps, so only the leaves differ.
                bare.EditorSetCell(x, y, TileState.Solid, TileType.Leaves);
                bare.EditorSetCell(x, y, TileState.Empty, TileType.Leaves, TileZLayer.Foreground);
            }
        var a = Light(bare);
        var c = Light(thick);
        for (int x = 0; x < 48; x++)
            for (int y = 0; y < 30; y++)
            {
                // What the back wall reads is the z = 0 field: unchanged by any canopy.
                Assert.Equal(a.KindAt(x, y), c.KindAt(x, y));
                Assert.Equal(a.LightAt(x, y), c.LightAt(x, y));
                Assert.True(c.LightAt(x, y) >= BackWallRenderer.DarkStart, $"light {c.LightAt(x, y)} at ({x},{y})");
                Assert.True(c.CanopyAt(x, y) >= TerrainLayerLook.CanopyFloor - 1e-6f);
            }
        // Under that crown the ground is shaded, but only down to the floor.
        Assert.True(c.ShadeAt(20, 30) < a.ShadeAt(20, 30));
        Assert.True(c.ShadeAt(20, 30) >= a.ShadeAt(20, 30) * TerrainLayerLook.CanopyFloor - 1e-5f);
    }

    // A sealed block of stone with a small pocket in it: no sky reaches the pocket.
    private static ChunkMap SealedPocket()
    {
        var m = new ChunkMap();
        for (int x = 0; x < 48; x++)
            for (int y = 0; y < 48; y++) m.EditorSetCell(x, y, TileState.Solid, TileType.Stone);
        for (int x = 14; x < 34; x++)
            for (int y = 22; y < 26; y++) m.EditorSetCell(x, y, TileState.Empty, TileType.Stone);
        return m;
    }

    [Fact]
    public void Glowstone_LightsASealedPocket_AndFallsOffWithDistance()
    {
        var dark = Light(SealedPocket(), 8, 8, 39, 39);
        Assert.True(dark.LightAt(16, 24) < 0.05f, "a sealed pocket has no light of its own");

        var m = SealedPocket();
        m.EditorSetCell(15, 21, TileState.Solid, TileType.Glowstone);   // in the pocket's ceiling
        var lit = Light(m, 8, 8, 39, 39);
        Assert.Equal(TerrainLightField.EmitLight, lit.LightAt(15, 21));
        Assert.Equal(1f, lit.ShadeAt(15, 21));                          // the block itself is fully bright
        float near = lit.LightAt(15, 22), mid = lit.LightAt(22, 24), far = lit.LightAt(33, 24);
        Assert.True(near > 0.85f, $"air under the lamp should be bright, was {near}");
        Assert.True(near > mid && mid > far && far > 0f, $"light should fall off: {near} {mid} {far}");
        Assert.True(lit.LightAt(16, 24) > dark.LightAt(16, 24) + 0.5f);
    }

    [Fact]
    public void Glowstone_OnABackLayer_AlsoEmits()
    {
        var m = SealedPocket();
        m.EditorSetCell(20, 24, TileState.Solid, TileType.Glowstone, TileZLayer.Background);
        var lit = Light(m, 8, 8, 39, 39);
        Assert.Equal(TerrainLightField.EmitLight, lit.LightAt(20, 24));
        Assert.True(lit.LightAt(24, 24) > 0.5f);
    }

    [Fact]
    public void Ambient_IsAFloorOnLight_NotAnAddition()
    {
        var m = SealedPocket();
        m.EditorSetCell(15, 21, TileState.Solid, TileType.Glowstone);
        var f = Light(m, 8, 8, 39, 39);
        float lamp = f.LightAt(15, 22);
        f.Ambient = 0.6f;
        Assert.Equal(0.6f, f.LightAt(33, 24));        // the dim far end comes up to the floor
        Assert.Equal(lamp, f.LightAt(15, 22));        // already brighter: unchanged
    }

    [Fact]
    public void NoLayerBlocks_ZeroShadingIsThePlainSkyLightFormula()
    {
        var m = Floor();
        // A cave pocket and an overhang so the field is not trivially uniform.
        for (int x = 18; x < 24; x++) m.EditorSetCell(x, 31, TileState.Empty, TileType.Dirt);
        for (int x = 0; x < 12; x++) m.EditorSetCell(x, 20, TileState.Solid, TileType.Stone);
        var withFar = Floor();
        for (int x = 18; x < 24; x++) withFar.EditorSetCell(x, 31, TileState.Empty, TileType.Dirt);
        for (int x = 0; x < 12; x++) withFar.EditorSetCell(x, 20, TileState.Solid, TileType.Stone);
        // Layer blocks far outside the window and its scan.
        withFar.EditorSetCell(400, 400, TileState.Solid, TileType.Leaves);
        withFar.EditorSetCell(401, 400, TileState.Solid, TileType.Wood);

        var f = Light(m);
        var g = Light(withFar);
        for (int x = 0; x < 48; x++)
            for (int y = 0; y < 48; y++)
            {
                float expect = TerrainLightField.Brightness(MathF.Min(1f, f.LightAt(x, y) / TerrainLightField.SolidDecay));
                Assert.Equal(expect, f.ShadeAt(x, y));
                Assert.Equal(f.ShadeAt(x, y), g.ShadeAt(x, y));
                Assert.Equal(1f, f.CanopyAt(x, y));
            }
    }

    [Fact]
    public void LayerShade_OpenAirIsTheAirsLight_NotTheSolidTileFormula()
    {
        // A roofed pocket: open cells in it are dim, so the solid-tile formula (which
        // divides out one SolidDecay step) would light a trunk there too brightly.
        var m = Floor();
        for (int x = 0; x < 48; x++) m.EditorSetCell(x, 10, TileState.Solid, TileType.Stone);
        m.EditorSetCell(24, 25, TileState.Solid, TileType.Wood);
        var f = Light(m);
        Assert.Equal(TerrainLightField.Brightness(f.LightAt(24, 25)), f.LayerShadeAt(24, 25), 5);
        Assert.True(f.LayerShadeAt(24, 25) < f.ShadeAt(24, 25));

        // Over z = 0 rock a layer block takes the rock's own shade: a surface tile is
        // fully lit, not the dimmer raw value inside the rock.
        var h = Floor();
        h.EditorSetCell(20, 30, TileState.Solid, TileType.Leaves);
        var g = Light(h);
        Assert.Equal(g.ShadeAt(20, 30), g.LayerShadeAt(20, 30));
        Assert.True(g.LayerShadeAt(20, 30) > TerrainLightField.Brightness(g.LightAt(20, 30)));
    }

    [Fact]
    public void Damage_NeverMakesALayerTileMoreOpaque()
    {
        var lit = new Color(90, 140, 70);
        foreach (bool own in new[] { false, true })
        {
            var clean = TerrainLayerLook.Fill(lit, 0f, 0.7f, TileZLayer.Foreground, own);
            var hurt  = TerrainLayerLook.Fill(lit, 1f, 0.7f, TileZLayer.Foreground, own);
            Assert.Equal(clean.A, hurt.A);
            Assert.True(hurt.G < clean.G);
        }
        var flat = TerrainLayerLook.Fill(lit, 0.5f, 0.7f, TileZLayer.Foreground, ownAlpha: false);
        Assert.True(flat.A < 255, $"flat +1 alpha {flat.A}");
        // Darkening a translucent colour keeps its alpha (Color.Lerp toward Black would not).
        var leaf = new Color(40, 60, 30, 120);
        Assert.Equal(leaf.A, TerrainLayerLook.Darken(leaf, 0.7f).A);
        // The background stays opaque, darker and greyer.
        var back = TerrainLayerLook.BackTint(new Color(120, 88, 60));
        Assert.Equal(255, back.A);
        Assert.True(back.R < 120);
        Assert.True(back.R - back.B < 60, "background is less saturated");
    }
}
