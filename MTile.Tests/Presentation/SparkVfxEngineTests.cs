using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace MTile.Tests.Presentation;

public class SparkVfxEngineTests
{
    private static readonly string[] AllCombatEffects =
    {
        "slash_crescent", "slash_heavy", "crouch_slash", "down_air_slash", "air_hammer",
        "pulse_wave", "burst_wave", "stab_streak", "back_kick",
        "body_hit", "body_hit_heavy", "body_hit_sweet", "armor_hit", "terrain_strike",
        "guard_block", "parry", "guard_break", "clank_blade", "clank_blunt",
    };

    [Fact]
    public void DefaultVfxStyle_IsTriangleSparks_AndToggleFlipsCleanly()
    {
        var original = VfxVariants.Style;
        try
        {
            Assert.Equal(VfxRenderStyle.Sparks, VfxVariants.Style);
            Assert.Equal(VfxRenderStyle.Sprites, VfxVariants.ToggleStyle());
            Assert.Equal(VfxRenderStyle.Clipsheet, VfxVariants.ToggleStyle());
            Assert.Equal(VfxRenderStyle.Sparks, VfxVariants.ToggleStyle());
        }
        finally
        {
            VfxVariants.Style = original;
        }
    }

    [Fact]
    public void All15CombatEffects_HaveMacroRecipes_AndNonMacroArtFallsBack()
    {
        foreach (var name in AllCombatEffects)
            Assert.True(SparkVfxEngine.HasRecipe(name), $"Expected spark macro recipe for '{name}'.");

        Assert.False(SparkVfxEngine.HasRecipe("spearman_spear"));
        Assert.False(SparkVfxEngine.HasRecipe("slash_crescent_orig"));
        Assert.False(SparkVfxEngine.HasRecipe("stab_streak_a"));
    }

    [Theory]
    [InlineData("slash_crescent")]
    [InlineData("slash_heavy")]
    [InlineData("crouch_slash")]
    [InlineData("down_air_slash")]
    [InlineData("air_hammer")]
    [InlineData("pulse_wave")]
    [InlineData("burst_wave")]
    [InlineData("stab_streak")]
    [InlineData("back_kick")]
    [InlineData("body_hit")]
    [InlineData("body_hit_heavy")]
    [InlineData("body_hit_sweet")]
    [InlineData("armor_hit")]
    [InlineData("terrain_strike")]
    [InlineData("guard_block")]
    [InlineData("parry")]
    [InlineData("guard_break")]
    [InlineData("clank_blade")]
    [InlineData("clank_blunt")]
    public void OneShotMacro_BurstsValidTriangles_AndDecaysCleanly(string name)
    {
        var engine = new SparkVfxEngine(seed: 42);
        Assert.True(engine.SpawnOneShot(name, new Vector2(100f, 50f), rotation: 0.25f,
                                        mirrorY: 1f, scale: 1f, durationSeconds: 0f, Color.White));
        Assert.True(engine.ParticleCount > 0, $"'{name}' should burst particles immediately on spawn.");

        int triCount = 0;
        engine.EmitAllTriangles((a, b, c, col) =>
        {
            Assert.True(float.IsFinite(a.X) && float.IsFinite(a.Y));
            Assert.True(float.IsFinite(b.X) && float.IsFinite(b.Y));
            Assert.True(float.IsFinite(c.X) && float.IsFinite(c.Y));
            triCount++;
        });
        Assert.True(triCount > 0, $"'{name}' should emit flat triangles on frame 0.");

        // Advance well past effect lifetime -> all particles, impact frames, and emitters expire.
        for (int f = 0; f < 40; f++)
            engine.Update(1f / 60f);

        Assert.Equal(0, engine.ParticleCount);
        Assert.Equal(0, engine.ActiveEmitterCount);
        Assert.Equal(0, engine.ActiveImpactFrameCount);
        Assert.Equal(0, engine.ActiveWaveShellCount);
    }

    [Fact]
    public void DriveTracked_EmitsAcrossSwingProgress_AndRestartsOnNextSwing()
    {
        var engine = new SparkVfxEngine(seed: 7);

        // First swing across 8 frames
        for (int f = 0; f < 8; f++)
        {
            float p = f / 7f;
            Assert.True(engine.DriveTracked("slash_crescent", p, new Vector2(200f + f * 2f, 100f),
                                            rotation: 0f, mirrorX: false, scale: 1f,
                                            durationSeconds: 0.16f, Color.White));
            engine.Update(1f / 60f);
        }
        Assert.True(engine.ParticleCount > 0);

        // Let first swing completely clear out
        for (int f = 0; f < 30; f++)
            engine.Update(1f / 60f);
        Assert.Equal(0, engine.ParticleCount);
        Assert.Equal(0, engine.ActiveEmitterCount);

        // Second swing starting at progress = 0 fires fresh burst
        Assert.True(engine.DriveTracked("slash_crescent", 0f, new Vector2(220f, 100f),
                                        rotation: MathF.PI, mirrorX: true, scale: 1.2f,
                                        durationSeconds: 0.16f, Color.White));
        Assert.True(engine.ParticleCount > 0);
    }

    [Fact]
    public void DriveTracked_ForceWave_ExpandsShellAndClearsAfterStop()
    {
        var engine = new SparkVfxEngine(seed: 13);

        for (int f = 0; f < 12; f++)
        {
            float p = f / 11f;
            Assert.True(engine.DriveTracked("pulse_wave", p, new Vector2(150f + f, 100f),
                                            rotation: 0f, mirrorX: false, scale: 1f,
                                            durationSeconds: 0f, Color.White));
            Assert.Equal(1, engine.ActiveWaveShellCount);
            engine.Update(1f / 60f);
        }
        Assert.True(engine.ParticleCount > 0);

        for (int f = 0; f < 40; f++)
            engine.Update(1f / 60f);
        Assert.Equal(0, engine.ActiveWaveShellCount);
        Assert.Equal(0, engine.ParticleCount);
        Assert.Equal(0, engine.ActiveEmitterCount);
    }

    [Fact]
    public void DriveTracked_BurstWave_ProjectsForwardInAimDirection_AndMirrorsLeft()
    {
        var rightEngine = new SparkVfxEngine(seed: 31);
        var origin = new Vector2(200f, 100f);
        Assert.True(rightEngine.DriveTracked("burst_wave", 0.45f, origin,
                                             rotation: 0f, mirrorX: false, scale: 1.2f,
                                             durationSeconds: 0f, Color.White));
        Assert.Equal(1, rightEngine.ActiveWaveShellCount);
        float maxRightX = float.NegativeInfinity;
        rightEngine.EmitAllTriangles((a, b, c, _) =>
        {
            maxRightX = MathF.Max(maxRightX, MathF.Max(a.X, MathF.Max(b.X, c.X)));
        });
        Assert.True(maxRightX > origin.X + 20f, "Right-aimed burst_wave should project triangles along +X.");

        var leftEngine = new SparkVfxEngine(seed: 31);
        Assert.True(leftEngine.DriveTracked("burst_wave", 0.45f, origin,
                                            rotation: 0f, mirrorX: true, scale: 1.2f,
                                            durationSeconds: 0f, Color.White));
        float minLeftX = float.PositiveInfinity;
        leftEngine.EmitAllTriangles((a, b, c, _) =>
        {
            minLeftX = MathF.Min(minLeftX, MathF.Min(a.X, MathF.Min(b.X, c.X)));
        });
        Assert.True(minLeftX < origin.X - 20f, "Left-mirrored burst_wave should project triangles along -X.");

        for (int f = 0; f < 40; f++)
        {
            rightEngine.Update(1f / 60f);
            leftEngine.Update(1f / 60f);
        }
        Assert.Equal(0, rightEngine.ActiveWaveShellCount);
        Assert.Equal(0, leftEngine.ActiveWaveShellCount);
    }

    [Fact]
    public void ColorRamps_AreTierDifferentiated_AndNotUniformWhite()
    {
        var allRamps = (SparkRampKind[])Enum.GetValues(typeof(SparkRampKind));
        var tailColors = new HashSet<Color>();

        foreach (var ramp in allRamps)
        {
            var core = SparkVfxEngine.SampleRamp(ramp, 0f);
            var mid  = SparkVfxEngine.SampleRamp(ramp, 0.5f);
            var tail = SparkVfxEngine.SampleRamp(ramp, 1f);

            Assert.NotEqual(Color.White, tail);
            Assert.NotEqual(core, tail);
            Assert.True(tailColors.Add(tail), $"Ramp '{ramp}' shares an identical tail color with another ramp.");
            Assert.True(core.R + core.G + core.B > tail.R + tail.G + tail.B,
                $"Ramp '{ramp}' should transition from a hotter core to a deeper edge color.");
            Assert.NotEqual(Color.Transparent, mid);
        }

        // Heavy and SweetSpot read warm ivory/gold (G stays high, never red/crimson), while Steel and Ice read cool.
        var steelTail = SparkVfxEngine.SampleRamp(SparkRampKind.Steel, 1f);
        var iceTail   = SparkVfxEngine.SampleRamp(SparkRampKind.Ice, 1f);
        var heavyTail = SparkVfxEngine.SampleRamp(SparkRampKind.Heavy, 1f);
        var sweetTail = SparkVfxEngine.SampleRamp(SparkRampKind.SweetSpot, 1f);
        Assert.True(steelTail.B > steelTail.R);
        Assert.True(iceTail.B > iceTail.R);
        Assert.True(heavyTail.R > heavyTail.B + 80 && heavyTail.G >= 180);
        Assert.True(sweetTail.R > sweetTail.B + 120 && sweetTail.G >= 180);
    }

    [Theory]
    [InlineData("body_hit_heavy")]
    [InlineData("body_hit_sweet")]
    [InlineData("parry")]
    [InlineData("clank_blade")]
    [InlineData("guard_break")]
    [InlineData("pulse_wave")]
    [InlineData("burst_wave")]
    public void DarkImpactFrame_DrawsUnderBrightSparks_AndExpiresAfterTwoFrames(string name)
    {
        var engine = new SparkVfxEngine(seed: 19);
        Assert.True(engine.SpawnOneShot(name, new Vector2(120f, 80f), rotation: 0f,
                                        mirrorY: 1f, scale: 1f, durationSeconds: 0f, Color.White));
        Assert.Equal(1, engine.ActiveImpactFrameCount);

        int darkCount = 0;
        int brightCount = 0;
        bool sawBrightBeforeDark = false;
        engine.EmitAllTriangles((_, _, _, col) =>
        {
            if (col == SparkVfxEngine.ImpactInkColor)
            {
                if (brightCount > 0) sawBrightBeforeDark = true;
                darkCount++;
            }
            else
            {
                brightCount++;
            }
        });

        Assert.True(darkCount > 0, $"'{name}' should emit dark ink impact-frame triangles on frame 0.");
        Assert.True(brightCount > 0, $"'{name}' should emit bright spark triangles on frame 0.");
        Assert.False(sawBrightBeforeDark, $"'{name}' dark impact frame must draw UNDER bright sparks.");

        // Frame 1 (16.7ms): dark impact frame is still active (~25-35ms total lifetime).
        engine.Update(1f / 60f);
        Assert.Equal(1, engine.ActiveImpactFrameCount);

        // By frame 3 (50ms): dark impact frame has expired, while bright sparks continue flying.
        engine.Update(1f / 60f);
        engine.Update(1f / 60f);
        Assert.Equal(0, engine.ActiveImpactFrameCount);
        Assert.True(engine.ParticleCount > 0, $"'{name}' bright sparks should outlast the 1-2f dark impact core.");

        int remainingDark = 0;
        engine.EmitAllTriangles((_, _, _, col) =>
        {
            if (col == SparkVfxEngine.ImpactInkColor) remainingDark++;
        });
        Assert.Equal(0, remainingDark);
    }

    [Theory]
    [InlineData("body_hit")]
    [InlineData("armor_hit")]
    [InlineData("guard_block")]
    [InlineData("terrain_strike")]
    public void LightAndGlancingImpacts_DoNotEmitDarkImpactFrame(string name)
    {
        var engine = new SparkVfxEngine(seed: 23);
        Assert.True(engine.SpawnOneShot(name, new Vector2(80f, 60f), rotation: 0f,
                                        mirrorY: 1f, scale: 1f, durationSeconds: 0f, Color.White));
        Assert.Equal(0, engine.ActiveImpactFrameCount);

        int darkCount = 0;
        engine.EmitAllTriangles((_, _, _, col) =>
        {
            if (col == SparkVfxEngine.ImpactInkColor) darkCount++;
        });
        Assert.Equal(0, darkCount);
    }

    [Fact]
    public void SweetSpotAndArmorHit_RouteToSparksInClipsheetStyle_AndMatchTierScale()
    {
        Assert.True(SparkVfxEngine.TryGetRecipe("body_hit_sweet", out var sweet));
        Assert.True(SparkVfxEngine.TryGetRecipe("body_hit_heavy", out var heavy));
        Assert.True(SparkVfxEngine.TryGetRecipe("armor_hit", out var armor));

        Assert.Equal(SparkRampKind.SweetSpot, sweet.Ramp);
        Assert.True(sweet.Count > heavy.Count);
        Assert.True(sweet.Speed > heavy.Speed);
        Assert.True(sweet.ImpactFrameSeconds is >= 0.025f and <= 0.035f);

        Assert.Equal(SparkRampKind.Armor, armor.Ramp);
        Assert.True(armor.DefaultSeconds < heavy.DefaultSeconds);
        Assert.True(armor.Chunky > 0.5f);

        var original = VfxVariants.Style;
        try
        {
            foreach (var style in new[] { VfxRenderStyle.Sparks, VfxRenderStyle.Clipsheet })
            {
                VfxVariants.Style = style;
                Assert.True(VfxVariants.UsesSparksInActiveStyle("body_hit_sweet"),
                    $"Expected 'body_hit_sweet' to use sparks in {style} style.");
                Assert.True(VfxVariants.UsesSparksInActiveStyle("armor_hit"),
                    $"Expected 'armor_hit' to use sparks in {style} style.");
            }
        }
        finally
        {
            VfxVariants.Style = original;
        }
    }
}
