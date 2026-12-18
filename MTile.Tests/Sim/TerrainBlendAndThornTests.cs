using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using Xunit;

namespace MTile.Tests.Sim;

// Regression tests for:
//   - Item 6: stylized, boldly spiky surface thorn atlases (Assets/thorns_base.png &
//     Assets/thorns_accent.png — 1408x128 RGBA, 11 slots with clean atlas margins and
//     strong team-tinted spike blade coverage);
//   - Item 7: reworked cohesive island stone texture (Assets/Tiles/moss_stone.png —
//     512x512 seamless tileable RGB) and ChunkRenderer mild material boundary blending
//     (CanBlendBoundary + InteriorSeamScale).
public class TerrainBlendAndThornTests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "MTile.Core.csproj")))
            d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    private readonly record struct PngImage(int Width, int Height, byte ColorType, int Bpp, byte[] Pixels);

    private static PngImage DecodePng(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        Assert.True(data.Length > 33 && data[0] == 0x89 && data[1] == (byte)'P' && data[2] == (byte)'N' && data[3] == (byte)'G',
            $"Invalid PNG header: {path}");

        int pos = 8;
        int w = 0, h = 0;
        byte bd = 0, ct = 0, il = 0;
        using var idat = new MemoryStream();
        while (pos + 12 <= data.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(pos, 4));
            string type = System.Text.Encoding.ASCII.GetString(data, pos + 4, 4);
            var payload = data.AsSpan(pos + 8, len);
            pos += 12 + len;
            if (type == "IHDR")
            {
                w  = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(0, 4));
                h  = BinaryPrimitives.ReadInt32BigEndian(payload.Slice(4, 4));
                bd = payload[8];
                ct = payload[9];
                il = payload[12];
            }
            else if (type == "IDAT")
            {
                idat.Write(payload);
            }
            else if (type == "IEND")
            {
                break;
            }
        }

        Assert.Equal(8, bd);
        Assert.Equal(0, il);
        int bpp = ct switch
        {
            0 => 1,
            2 => 3,
            4 => 2,
            6 => 4,
            _ => throw new InvalidOperationException($"Unsupported PNG color type {ct}"),
        };

        idat.Position = 0;
        using var rawStream = new MemoryStream();
        using (var zlib = new ZLibStream(idat, CompressionMode.Decompress))
            zlib.CopyTo(rawStream);
        byte[] raw = rawStream.ToArray();

        int stride = w * bpp;
        byte[] outPx = new byte[h * stride];
        for (int y = 0; y < h; y++)
        {
            byte filter = raw[y * (stride + 1)];
            int inBase = y * (stride + 1) + 1;
            int curBase = y * stride;
            int prevBase = (y - 1) * stride;
            for (int x = 0; x < stride; x++)
            {
                int v = raw[inBase + x];
                int a = x >= bpp ? outPx[curBase + x - bpp] : 0;
                int b = y > 0 ? outPx[prevBase + x] : 0;
                int c = (y > 0 && x >= bpp) ? outPx[prevBase + x - bpp] : 0;
                int rec = filter switch
                {
                    0 => v,
                    1 => (v + a) & 0xFF,
                    2 => (v + b) & 0xFF,
                    3 => (v + ((a + b) >> 1)) & 0xFF,
                    4 => (v + Paeth(a, b, c)) & 0xFF,
                    _ => throw new InvalidOperationException($"Unsupported PNG filter {filter}"),
                };
                outPx[curBase + x] = (byte)rec;
            }
        }

        return new PngImage(w, h, ct, bpp, outPx);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    // ── Material boundary blending rules ────────────────────────────────────────

    [Fact]
    public void CanBlendBoundary_IsSymmetricAndNeverBlendsSameMaterial()
    {
        var all = Enum.GetValues<TileType>();
        foreach (var a in all)
        {
            Assert.False(ChunkRenderer.CanBlendBoundary(a, a), $"{a} should not blend with itself");
            foreach (var b in all)
            {
                Assert.Equal(
                    ChunkRenderer.CanBlendBoundary(a, b),
                    ChunkRenderer.CanBlendBoundary(b, a));
            }
        }
    }

    [Theory]
    [InlineData(TileType.Stone,       TileType.Dirt)]
    [InlineData(TileType.Dirt,        TileType.Sand)]
    [InlineData(TileType.Stone,       TileType.Sand)]
    [InlineData(TileType.Stone,       TileType.Cobblestone)]
    [InlineData(TileType.Stone,       TileType.Gravel)]
    [InlineData(TileType.Stone,       TileType.Ore)]
    [InlineData(TileType.Stone,       TileType.Obsidian)]
    [InlineData(TileType.Dirt,        TileType.Mud)]
    [InlineData(TileType.Dirt,        TileType.Gravel)]
    [InlineData(TileType.Sand,        TileType.Gravel)]
    [InlineData(TileType.Sand,        TileType.Mud)]
    [InlineData(TileType.Obsidian,    TileType.Magma)]
    [InlineData(TileType.Cobblestone, TileType.Gravel)]
    public void CanBlendBoundary_AllowsNaturalGeologicalTransitions(TileType a, TileType b)
    {
        Assert.True(ChunkRenderer.CanBlendBoundary(a, b));
        Assert.True(ChunkRenderer.CanBlendBoundary(b, a));
    }

    [Theory]
    [InlineData(TileType.Stone,       TileType.Stone)]
    [InlineData(TileType.Dirt,        TileType.Dirt)]
    [InlineData(TileType.Stone,       TileType.Brick)]
    [InlineData(TileType.Stone,       TileType.Planks)]
    [InlineData(TileType.Stone,       TileType.Wood)]
    [InlineData(TileType.Stone,       TileType.Leaves)]
    [InlineData(TileType.Stone,       TileType.Foam)]
    [InlineData(TileType.Stone,       TileType.Hardened)]
    [InlineData(TileType.Stone,       TileType.Root)]
    [InlineData(TileType.Stone,       TileType.Spike)]
    [InlineData(TileType.Dirt,        TileType.Wood)]
    [InlineData(TileType.Dirt,        TileType.Brick)]
    [InlineData(TileType.Dirt,        TileType.Leaves)]
    [InlineData(TileType.Dirt,        TileType.Planks)]
    [InlineData(TileType.Sand,        TileType.Brick)]
    [InlineData(TileType.Sand,        TileType.Hardened)]
    [InlineData(TileType.Wood,        TileType.Planks)]
    [InlineData(TileType.Brick,       TileType.Planks)]
    [InlineData(TileType.Dirt,        TileType.Obsidian)]
    [InlineData(TileType.Sand,        TileType.Magma)]
    public void CanBlendBoundary_RejectsArtificialFoliageAndSameMaterialPairs(TileType a, TileType b)
    {
        Assert.False(ChunkRenderer.CanBlendBoundary(a, b));
        Assert.False(ChunkRenderer.CanBlendBoundary(b, a));
    }

    [Fact]
    public void InteriorSeamScale_SoftensBlendedBoundariesAndCohesiveStoneSeams()
    {
        float blended = ChunkRenderer.InteriorSeamScale(TileType.Stone, TileType.Dirt);
        float stone   = ChunkRenderer.InteriorSeamScale(TileType.Stone, TileType.Stone);
        float crisp   = ChunkRenderer.InteriorSeamScale(TileType.Stone, TileType.Brick);
        float dirt    = ChunkRenderer.InteriorSeamScale(TileType.Dirt, TileType.Dirt);

        Assert.InRange(blended, 0.15f, 0.40f);
        Assert.Equal(blended, ChunkRenderer.InteriorSeamScale(TileType.Dirt, TileType.Sand));
        Assert.InRange(stone, 0.40f, 0.75f);
        Assert.True(blended < stone && stone < crisp);
        Assert.Equal(1f, crisp);
        Assert.Equal(1f, dirt);
    }

    // ── Cohesive island stone texture validation ────────────────────────────────

    [Fact]
    public void MossStoneTexture_Is512SeamlessRgbWithCohesiveCalmContrast()
    {
        string path = Path.Combine(RepoRoot(), "Assets", "Tiles", "moss_stone.png");
        var stone = DecodePng(path);

        Assert.Equal(512, stone.Width);
        Assert.Equal(512, stone.Height);
        Assert.Equal((byte)2, stone.ColorType);

        var lums = new float[stone.Width * stone.Height];
        for (int i = 0; i < lums.Length; i++)
            lums[i] = 0.299f * stone.Pixels[i * 3] + 0.587f * stone.Pixels[i * 3 + 1] + 0.114f * stone.Pixels[i * 3 + 2];
        Array.Sort(lums);
        float p01 = lums[lums.Length / 100];
        float p50 = lums[lums.Length / 2];
        Assert.InRange(p50 - p01, 16f, 35f);

        // Seamless periodic wrap on both horizontal and vertical edges.
        double hDiff = 0, vDiff = 0;
        for (int y = 0; y < stone.Height; y++)
            hDiff += Math.Abs(stone.Pixels[(y * stone.Width) * 3] - stone.Pixels[(y * stone.Width + stone.Width - 1) * 3]);
        for (int x = 0; x < stone.Width; x++)
            vDiff += Math.Abs(stone.Pixels[x * 3] - stone.Pixels[((stone.Height - 1) * stone.Width + x) * 3]);

        Assert.True(hDiff / stone.Height < 6.0, $"Horizontal wrap seam too large: {hDiff / stone.Height:F2}");
        Assert.True(vDiff / stone.Width < 6.0, $"Vertical wrap seam too large: {vDiff / stone.Width:F2}");
    }

    // ── Stylized spiky surface thorn atlas validation ───────────────────────────

    [Fact]
    public void SurfaceThornAtlases_AreValid1408x128RgbaWithBoldSpikesAcrossAll11Slots()
    {
        string root = RepoRoot();
        var baseImg = DecodePng(Path.Combine(root, "Assets", "thorns_base.png"));
        var accImg  = DecodePng(Path.Combine(root, "Assets", "thorns_accent.png"));

        const int slotSize = ThornArt.SurfaceSlot;
        const int numSlots = 11;
        Assert.Equal(slotSize * numSlots, baseImg.Width);
        Assert.Equal(slotSize, baseImg.Height);
        Assert.Equal((byte)6, baseImg.ColorType);

        Assert.Equal(slotSize * numSlots, accImg.Width);
        Assert.Equal(slotSize, accImg.Height);
        Assert.Equal((byte)6, accImg.ColorType);

        const float slotArea = slotSize * slotSize;
        var baseFill = new float[numSlots];
        var accFill  = new float[numSlots];

        for (int s = 0; s < numSlots; s++)
        {
            int xOff = s * slotSize;
            int bCount = 0, aCount = 0;
            for (int y = 0; y < slotSize; y++)
            {
                int row = y * baseImg.Width;
                for (int x = 0; x < slotSize; x++)
                {
                    int idx = (row + xOff + x) * 4;
                    byte ba = baseImg.Pixels[idx + 3];
                    byte aa = accImg.Pixels[idx + 3];

                    // Clean 2px transparent atlas safety margin on left/right/top prevents slot bleed.
                    if (x < 2 || x >= slotSize - 2 || y < 2)
                    {
                        Assert.Equal((byte)0, ba);
                        Assert.Equal((byte)0, aa);
                    }

                    if (ba >= 128) bCount++;
                    if (aa >= 128)
                    {
                        aCount++;
                        // Accent pixels stay bright neutral white/silver so team tinting pops cleanly.
                        Assert.True(accImg.Pixels[idx] >= 180 && accImg.Pixels[idx + 1] >= 180 && accImg.Pixels[idx + 2] >= 180,
                            $"Slot {s} accent at ({x},{y}) expected bright neutral mask, got ({accImg.Pixels[idx]},{accImg.Pixels[idx + 1]},{accImg.Pixels[idx + 2]})");
                    }
                }
            }

            baseFill[s] = bCount / slotArea;
            accFill[s]  = aCount / slotArea;

            // Every slot (0..10) must have non-empty artwork in both Base and Accent.
            Assert.True(bCount > 0, $"Slot {s} has empty thorns_base.png alpha");
            Assert.True(aCount > 0, $"Slot {s} has empty thorns_accent.png alpha");
        }

        // Armed clumps (0..4): bold spiky silhouettes with strong readable accent tips.
        float minClumpBase = 1f, minClumpAcc = 1f;
        for (int s = ThornArt.ClumpStart; s < ThornArt.ClumpStart + ThornArt.ClumpCount; s++)
        {
            Assert.True(baseFill[s] >= 0.25f, $"Clump slot {s} base fill {baseFill[s]:P1} should be bold (>=25%)");
            Assert.True(accFill[s]  >= 0.08f, $"Clump slot {s} accent fill {accFill[s]:P1} should be strongly readable (>=8%)");
            if (baseFill[s] < minClumpBase) minClumpBase = baseFill[s];
            if (accFill[s]  < minClumpAcc)  minClumpAcc  = accFill[s];
        }

        // Runner bridges (5..6): continuous low spiny ridge with readable spikes.
        for (int s = ThornArt.RunnerStart; s < ThornArt.RunnerStart + ThornArt.RunnerCount; s++)
        {
            Assert.True(baseFill[s] >= 0.20f, $"Runner slot {s} base fill {baseFill[s]:P1} too sparse");
            Assert.True(accFill[s]  >= 0.045f, $"Runner slot {s} accent fill {accFill[s]:P1} too sparse");
        }

        // Unarmed sprouts (7..8): compact emerging buds, clearly smaller than armed clumps.
        for (int s = ThornArt.SproutStart; s < ThornArt.SproutStart + ThornArt.SproutCount; s++)
        {
            Assert.True(baseFill[s] < minClumpBase, $"Sprout slot {s} ({baseFill[s]:P1}) should be smaller than armed clumps ({minClumpBase:P1})");
            Assert.True(accFill[s]  < minClumpAcc,  $"Sprout slot {s} accent ({accFill[s]:P1}) should be subtler than armed clumps ({minClumpAcc:P1})");
        }

        // Seed Crowns (9..10): prominent crowned clusters clearly larger than regular clumps.
        for (int s = ThornArt.SeedCrownStart; s < ThornArt.SeedCrownStart + ThornArt.SeedCrownCount; s++)
        {
            Assert.True(baseFill[s] >= 0.40f, $"SeedCrown slot {s} base fill {baseFill[s]:P1} should be prominent (>=40%)");
            Assert.True(accFill[s]  >= 0.10f, $"SeedCrown slot {s} accent fill {accFill[s]:P1} should be prominent (>=10%)");
        }
    }
}
